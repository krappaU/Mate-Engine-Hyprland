/*
 * MEWayland - native Wayland presenter for Mate Engine. See mewayland.h.
 */
#define _GNU_SOURCE
#include "mewayland.h"

#include <errno.h>
#include <fcntl.h>
#include <linux/input-event-codes.h>
#include <poll.h>
#include <signal.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <time.h>
#include <unistd.h>

#include <wayland-client.h>
#include <xkbcommon/xkbcommon.h>

#include "cursor-shape-v1-client-protocol.h"
#include "viewporter-client-protocol.h"
#include "wlr-layer-shell-unstable-v1-client-protocol.h"
#include "wlr-screencopy-unstable-v1-client-protocol.h"
#include "xdg-output-unstable-v1-client-protocol.h"

#define MAX_OUTPUTS 16
#define BUFFER_COUNT 3
#define EVENT_CAP 1024
#define MAX_CAPTURES 8
#define FRAME_CALLBACK_TIMEOUT_MS 250
#define CLIPBOARD_TIMEOUT_MS 1000 /* how long a paste waits for the clipboard owner */
#define REGION_MIN_INTERVAL_MS 16
/* a hidden view shows a transparent frame this long before it is destroyed (see view_blank) */
#define BLANK_TEARDOWN_MS 500

struct output {
    struct wl_output *wl;
    struct zxdg_output_v1 *xdg;
    uint32_t global_name;
    int x, y, w, h;          /* logical layout coordinates */
    int geom_x, geom_y;      /* wl_output.geometry, used without xdg-output */
    int mode_w, mode_h;      /* current mode, physical pixels */
    int scale;
    int refresh;
    int has_logical;
    char name[64];
};

/* pixel rectangle [x0, x1) x [y0, y1); empty when x1 <= x0 or y1 <= y0 */
struct rect {
    int x0, y0, x1, y1;
};

static int rect_empty(struct rect r)
{
    return r.x1 <= r.x0 || r.y1 <= r.y0;
}

static struct rect rect_union(struct rect a, struct rect b)
{
    if (rect_empty(a))
        return b;
    if (rect_empty(b))
        return a;
    struct rect u = { a.x0 < b.x0 ? a.x0 : b.x0, a.y0 < b.y0 ? a.y0 : b.y0, a.x1 > b.x1 ? a.x1 : b.x1,
                      a.y1 > b.y1 ? a.y1 : b.y1 };
    return u;
}

struct shm_buffer {
    struct wl_buffer *wl;
    void *data;
    size_t size;
    int width, height, stride;
    uint32_t format;
    int busy;
    struct rect content; /* where this buffer may hold non-transparent pixels (all else is zero) */
};

struct capture {
    int id; /* 0: slot free */
    int state; /* 0 pending, 1 done, -1 failed */
    int buffer_ready;
    struct zwlr_screencopy_frame_v1 *frame;
    struct shm_buffer buf;
    float rgb[3];
    float edge; /* see top_edge */
    int y_invert;
};

/*
 * A layer surface only shows on its own output. The avatar gets one surface ("view") per output it overlaps, all
 * at the same global position, so it can span monitors.
 */
struct view {
    int used;
    struct output *output;
    struct wl_surface *wl; /* shows the frames */
    struct zwlr_layer_surface_v1 *layer;
    /* canvas placement: the layer surface is this one, as large as the output, see-through and never moving; wl is a
       subsurface of it. It has the input region, so the pointer's position doesn't depend on where she is. */
    struct wl_surface *base;
    struct wl_subsurface *sub;
    struct wp_viewport *viewport;
    struct wl_callback *frame_cb;
    uint64_t frame_cb_ms;
    int configured;
    int size_pending;
    int mapped;
    int applied_x, applied_y; /* position the compositor's input events for this surface are relative to */
    int kb_mode;              /* keyboard interactivity in effect for this surface */
    int sent_mode;            /* input region last sent: -1 none */
    unsigned sent_serial;     /* mask serial of the last alpha region sent */
    uint64_t region_ms;
    int region_rects;
    struct shm_buffer buffers[BUFFER_COUNT];
    struct shm_buffer *queued; /* filled frame waiting for this surface's frame callback */
    struct rect shown;         /* content of the frame last committed: what the next damage must also cover */
    int full_damage;           /* the next commit damages the whole buffer (new surface, size, or remap) */
    int size_stale;            /* the size changed: send it with the first buffer of that size */
    int margins_stale;         /* the position changed with a resize: send it with the first buffer of the new size */
    int blank;                 /* hidden: shows a transparent frame since blank_ms (see view_blank) */
    uint64_t blank_ms;
};

struct layer_state {
    int exists;              /* mew_surface_create was called and not destroyed */
    struct rect content;     /* bounding box of the non-transparent pixels of the last frame */
    int layer_kind;
    int x, y;                /* requested global position */
    int width, height;       /* requested size */
    int resize_pos_set;      /* the position to take with the next resize (mew_surface_set_position_on_resize) */
    int resize_x, resize_y;
    int visible;
    int keyboard;
    int input_mode;
    int threshold;
    int cell;
    int cursor_shape;
    struct view views[MAX_OUTPUTS];

    /* input mask of the latest frame, in cells */
    uint8_t *mask;           /* scratch */
    uint8_t *cur_mask;       /* latest */
    size_t mask_cap;
    int mask_w, mask_h, mask_cell;
    unsigned mask_serial;    /* bumped whenever cur_mask changes */
    int have_mask;
};

struct offer {
    struct wl_data_offer *wl;
    int score;      /* how good the best text type offered is, 0: no text */
    char mime[64];
};

static struct {
    struct wl_display *display;
    struct wl_registry *registry;
    struct wl_compositor *compositor;
    struct wl_shm *shm;
    struct wl_seat *seat;
    struct wl_data_device_manager *data_device_manager;
    struct wl_data_device *data_device;
    struct offer *selection;     /* the clipboard's current offer (any client's, ours included) */
    struct offer *dnd;           /* a drag-and-drop offer over our surface (never accepted) */
    struct wl_data_source *source; /* our clipboard content, until another client sets one */
    char *source_text;
    uint32_t input_serial;       /* last key or button press: set_selection needs one */
    struct wl_pointer *pointer;
    struct wl_keyboard *keyboard;
    struct zwlr_layer_shell_v1 *layer_shell;
    uint32_t layer_shell_version;
    struct zwlr_screencopy_manager_v1 *screencopy;
    uint32_t screencopy_version;
    struct zxdg_output_manager_v1 *xdg_output_manager;
    struct wl_subcompositor *subcompositor;
    struct wp_viewporter *viewporter;
    struct shm_buffer pixel; /* one see-through pixel: what the canvases are made of */
    struct wp_cursor_shape_manager_v1 *cursor_shape_manager;
    struct wp_cursor_shape_device_v1 *cursor_shape_device;
    int has_abgr8888;

    struct output outputs[MAX_OUTPUTS];
    int output_count;

    char ns[64];
    char error[512];

    struct layer_state s;

    uint32_t pointer_serial;
    struct view *pointer_view; /* view with pointer focus */
    int buttons_down;
    int placement;             /* MEW_PLACE_*, see mew_set_placement */
    float pointer_gx, pointer_gy; /* the pointer's last global position (canvas placement) */
    int layout_changed;        /* an output has moved, perhaps: canvases have to place her again */
    int reconcile;             /* views need to be recomputed (after a release or a closed surface) */

    int pending_v120[2];
    double pending_axis[2];
    int pending_axis_set[2];
    uint32_t pending_axis_time;

    struct xkb_context *xkb_ctx;
    struct xkb_keymap *keymap;
    struct xkb_state *xkb_state;
    int repeat_rate, repeat_delay;
    uint32_t repeat_key;
    uint64_t repeat_next_ms;
    int keyboard_focus;

    mew_event events[EVENT_CAP];
    int ev_head, ev_count;

    struct capture captures[MAX_CAPTURES];
    int next_capture_id;
} g;

/* ------------------------------------------------------------------ helpers */

static void set_error(const char *fmt, ...)
{
    va_list ap;
    va_start(ap, fmt);
    vsnprintf(g.error, sizeof g.error, fmt, ap);
    va_end(ap);
}

static uint64_t now_ms(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (uint64_t)ts.tv_sec * 1000u + (uint64_t)ts.tv_nsec / 1000000u;
}

static mew_event *push_event(int type, int code, int state, float x, float y, uint32_t time)
{
    if (g.ev_count == EVENT_CAP) {
        /* drop the oldest event; motion floods are the usual cause */
        g.ev_head = (g.ev_head + 1) % EVENT_CAP;
        g.ev_count--;
    }
    mew_event *e = &g.events[(g.ev_head + g.ev_count) % EVENT_CAP];
    e->type = type;
    e->code = code;
    e->state = state;
    e->x = x;
    e->y = y;
    e->gx = 0;
    e->gy = 0;
    e->time = time;
    g.ev_count++;
    return e;
}

static int create_shm_fd(size_t size)
{
    int fd = memfd_create("mewayland", MFD_CLOEXEC | MFD_ALLOW_SEALING);
    if (fd < 0)
        return -1;
    int ret;
    do {
        ret = ftruncate(fd, (off_t)size);
    } while (ret < 0 && errno == EINTR);
    if (ret < 0) {
        close(fd);
        return -1;
    }
    return fd;
}

static void buffer_release(void *data, struct wl_buffer *buffer)
{
    (void)buffer;
    struct shm_buffer *b = data;
    b->busy = 0;
}

static const struct wl_buffer_listener buffer_listener = {
    .release = buffer_release,
};

static void shm_buffer_free(struct shm_buffer *b)
{
    if (b->wl)
        wl_buffer_destroy(b->wl);
    if (b->data && b->data != MAP_FAILED)
        munmap(b->data, b->size);
    memset(b, 0, sizeof *b);
}

static int shm_buffer_alloc(struct shm_buffer *b, int width, int height, int stride, uint32_t format)
{
    shm_buffer_free(b);
    size_t size = (size_t)stride * (size_t)height;
    int fd = create_shm_fd(size);
    if (fd < 0) {
        set_error("memfd_create/ftruncate failed: %s", strerror(errno));
        return -1;
    }
    void *data = mmap(NULL, size, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    if (data == MAP_FAILED) {
        set_error("mmap failed: %s", strerror(errno));
        close(fd);
        return -1;
    }
    struct wl_shm_pool *pool = wl_shm_create_pool(g.shm, fd, (int32_t)size);
    b->wl = wl_shm_pool_create_buffer(pool, 0, width, height, stride, format);
    wl_shm_pool_destroy(pool);
    close(fd);
    wl_buffer_add_listener(b->wl, &buffer_listener, b);
    b->data = data;
    b->size = size;
    b->width = width;
    b->height = height;
    b->stride = stride;
    b->format = format;
    b->busy = 0;
    b->content = (struct rect){ 0, 0, 0, 0 }; /* a new memfd is all zeros */
    return 0;
}

/* ------------------------------------------------------------------ outputs */

static void output_logical(const struct output *o, int *x, int *y, int *w, int *h)
{
    if (o->has_logical) {
        *x = o->x;
        *y = o->y;
        *w = o->w;
        *h = o->h;
    } else {
        int scale = o->scale > 0 ? o->scale : 1;
        *x = o->geom_x;
        *y = o->geom_y;
        *w = o->mode_w / scale;
        *h = o->mode_h / scale;
    }
}

/* the output containing the point, or the nearest one */
static struct output *output_at(int px, int py)
{
    struct output *best = NULL;
    long best_dist = -1;
    for (int i = 0; i < g.output_count; i++) {
        int x, y, w, h;
        output_logical(&g.outputs[i], &x, &y, &w, &h);
        if (w <= 0 || h <= 0)
            continue;
        if (px >= x && px < x + w && py >= y && py < y + h)
            return &g.outputs[i];
        long dx = px < x ? x - px : (px >= x + w ? px - (x + w - 1) : 0);
        long dy = py < y ? y - py : (py >= y + h ? py - (y + h - 1) : 0);
        long d = dx * dx + dy * dy;
        if (best_dist < 0 || d < best_dist) {
            best_dist = d;
            best = &g.outputs[i];
        }
    }
    return best;
}

static void wl_output_geometry(void *data, struct wl_output *wl, int32_t x, int32_t y, int32_t pw, int32_t ph,
                               int32_t subpixel, const char *make, const char *model, int32_t transform)
{
    (void)wl; (void)pw; (void)ph; (void)subpixel; (void)make; (void)model; (void)transform;
    struct output *o = data;
    o->geom_x = x;
    o->geom_y = y;
}

static void wl_output_mode(void *data, struct wl_output *wl, uint32_t flags, int32_t w, int32_t h, int32_t refresh)
{
    (void)wl;
    struct output *o = data;
    if (flags & WL_OUTPUT_MODE_CURRENT) {
        o->mode_w = w;
        o->mode_h = h;
        o->refresh = refresh;
    }
}

static void wl_output_done(void *data, struct wl_output *wl)
{
    (void)data; (void)wl;
    g.layout_changed = 1;
    push_event(MEW_EV_OUTPUTS_CHANGED, 0, 0, 0, 0, 0);
}

static void wl_output_scale(void *data, struct wl_output *wl, int32_t factor)
{
    (void)wl;
    struct output *o = data;
    o->scale = factor;
}

static void wl_output_name(void *data, struct wl_output *wl, const char *name)
{
    (void)wl;
    struct output *o = data;
    snprintf(o->name, sizeof o->name, "%s", name);
}

static void wl_output_description(void *data, struct wl_output *wl, const char *description)
{
    (void)data; (void)wl; (void)description;
}

static const struct wl_output_listener output_listener = {
    .geometry = wl_output_geometry,
    .mode = wl_output_mode,
    .done = wl_output_done,
    .scale = wl_output_scale,
    .name = wl_output_name,
    .description = wl_output_description,
};

static void xdg_output_logical_position(void *data, struct zxdg_output_v1 *xdg, int32_t x, int32_t y)
{
    (void)xdg;
    struct output *o = data;
    o->x = x;
    o->y = y;
    o->has_logical = 1;
}

static void xdg_output_logical_size(void *data, struct zxdg_output_v1 *xdg, int32_t w, int32_t h)
{
    (void)xdg;
    struct output *o = data;
    o->w = w;
    o->h = h;
    o->has_logical = 1;
}

static void xdg_output_done(void *data, struct zxdg_output_v1 *xdg)
{
    (void)data; (void)xdg;
}

static void xdg_output_name(void *data, struct zxdg_output_v1 *xdg, const char *name)
{
    (void)xdg;
    struct output *o = data;
    if (!o->name[0])
        snprintf(o->name, sizeof o->name, "%s", name);
}

static void xdg_output_description(void *data, struct zxdg_output_v1 *xdg, const char *description)
{
    (void)data; (void)xdg; (void)description;
}

static const struct zxdg_output_v1_listener xdg_output_listener = {
    .logical_position = xdg_output_logical_position,
    .logical_size = xdg_output_logical_size,
    .done = xdg_output_done,
    .name = xdg_output_name,
    .description = xdg_output_description,
};

static void output_attach_xdg(struct output *o)
{
    if (!g.xdg_output_manager || o->xdg)
        return;
    o->xdg = zxdg_output_manager_v1_get_xdg_output(g.xdg_output_manager, o->wl);
    zxdg_output_v1_add_listener(o->xdg, &xdg_output_listener, o);
}

static void view_teardown(struct view *v);

static void output_remove(int index)
{
    struct output *o = &g.outputs[index];
    for (int v = 0; v < MAX_OUTPUTS; v++)
        if (g.s.views[v].used && g.s.views[v].output == o)
            view_teardown(&g.s.views[v]);
    g.reconcile = 1;
    if (o->xdg)
        zxdg_output_v1_destroy(o->xdg);
    if (wl_output_get_version(o->wl) >= WL_OUTPUT_RELEASE_SINCE_VERSION)
        wl_output_release(o->wl);
    else
        wl_output_destroy(o->wl);
    /* keep the array dense; fix the surface's output pointer if it moved */
    for (int i = index; i < g.output_count - 1; i++) {
        g.outputs[i] = g.outputs[i + 1];
        for (int v = 0; v < MAX_OUTPUTS; v++)
            if (g.s.views[v].output == &g.outputs[i + 1])
                g.s.views[v].output = &g.outputs[i];
        wl_output_set_user_data(g.outputs[i].wl, &g.outputs[i]);
        if (g.outputs[i].xdg)
            zxdg_output_v1_set_user_data(g.outputs[i].xdg, &g.outputs[i]);
    }
    g.output_count--;
    memset(&g.outputs[g.output_count], 0, sizeof g.outputs[0]);
    push_event(MEW_EV_OUTPUTS_CHANGED, 0, 0, 0, 0, 0);
}

/* ------------------------------------------------------------------ seat: pointer */

static void apply_cursor(void)
{
    if (!g.pointer || !g.pointer_view)
        return;
    if (g.s.cursor_shape <= 0) {
        wl_pointer_set_cursor(g.pointer, g.pointer_serial, NULL, 0, 0);
        return;
    }
    if (g.cursor_shape_device)
        wp_cursor_shape_device_v1_set_shape(g.cursor_shape_device, g.pointer_serial, (uint32_t)g.s.cursor_shape);
}

static struct view *view_for_surface(struct wl_surface *surface);

/* the surface that gets the input */
static struct wl_surface *input_surface(const struct view *v)
{
    return v->base ? v->base : v->wl;
}

/* everything that is pending for a view, at once (the subsurface's state and place come with its parent's commit) */
static void view_commit(struct view *v)
{
    wl_surface_commit(v->wl);
    if (v->base)
        wl_surface_commit(v->base);
}

/* canvas placement: the pointer relative to where she is now */
static void push_canvas_pointer(int type, uint32_t time)
{
    mew_event *e = push_event(type, 0, 0, g.pointer_gx - (float)g.s.x, g.pointer_gy - (float)g.s.y, time);
    e->gx = g.pointer_gx;
    e->gy = g.pointer_gy;
}

static void push_pointer(int type, struct view *v, wl_fixed_t sx, wl_fixed_t sy, uint32_t time)
{
    float x = (float)wl_fixed_to_double(sx), y = (float)wl_fixed_to_double(sy);
    if (v->base) {
        int ox = 0, oy = 0, ow, oh;
        if (v->output)
            output_logical(v->output, &ox, &oy, &ow, &oh);
        g.pointer_gx = (float)ox + x;
        g.pointer_gy = (float)oy + y;
        push_canvas_pointer(type, time);
        return;
    }
    mew_event *e = push_event(type, 0, 0, x, y, time);
    /* global = where the compositor had this surface when it sent the event + surface coordinates */
    e->gx = (float)v->applied_x + x;
    e->gy = (float)v->applied_y + y;
}

static void pointer_enter(void *data, struct wl_pointer *p, uint32_t serial, struct wl_surface *surface,
                          wl_fixed_t sx, wl_fixed_t sy)
{
    (void)data; (void)p;
    struct view *v = view_for_surface(surface);
    if (!v)
        return;
    g.pointer_serial = serial;
    g.pointer_view = v;
    apply_cursor();
    push_pointer(MEW_EV_POINTER_ENTER, v, sx, sy, 0);
}

static void pointer_leave(void *data, struct wl_pointer *p, uint32_t serial, struct wl_surface *surface)
{
    (void)data; (void)p; (void)serial;
    if (!g.pointer_view || (surface && input_surface(g.pointer_view) != surface))
        return;
    g.pointer_view = NULL;
    push_event(MEW_EV_POINTER_LEAVE, 0, 0, 0, 0, 0);
}

static void pointer_motion(void *data, struct wl_pointer *p, uint32_t time, wl_fixed_t sx, wl_fixed_t sy)
{
    (void)data; (void)p;
    if (g.pointer_view)
        push_pointer(MEW_EV_POINTER_MOTION, g.pointer_view, sx, sy, time);
}

static void pointer_button(void *data, struct wl_pointer *p, uint32_t serial, uint32_t time, uint32_t button,
                           uint32_t state)
{
    (void)data; (void)p; (void)serial;
    int code;
    switch (button) {
    case BTN_LEFT: code = 0; break;
    case BTN_RIGHT: code = 1; break;
    case BTN_MIDDLE: code = 2; break;
    case BTN_SIDE: code = 3; break;
    case BTN_EXTRA: code = 4; break;
    default: return;
    }
    int pressed = state == WL_POINTER_BUTTON_STATE_PRESSED;
    if (pressed) {
        g.input_serial = serial;
        g.buttons_down++;
    } else if (g.buttons_down > 0 && --g.buttons_down == 0) {
        /* a drag may have ended with the avatar on another output */
        g.reconcile = 1;
    }
    push_event(MEW_EV_POINTER_BUTTON, code, pressed, 0, 0, time);
}

static void flush_axis(void)
{
    for (int a = 0; a < 2; a++) {
        if (!g.pending_axis_set[a] && !g.pending_v120[a])
            continue;
        /* state: wheel steps in 1/120 units when the device has them (0 for touchpads) */
        push_event(MEW_EV_POINTER_AXIS, a, g.pending_v120[a], (float)g.pending_axis[a], 0, g.pending_axis_time);
        g.pending_axis[a] = 0;
        g.pending_axis_set[a] = 0;
        g.pending_v120[a] = 0;
    }
}

static void pointer_axis(void *data, struct wl_pointer *p, uint32_t time, uint32_t axis, wl_fixed_t value)
{
    (void)data;
    int a = axis == WL_POINTER_AXIS_HORIZONTAL_SCROLL ? 1 : 0;
    g.pending_axis[a] += wl_fixed_to_double(value);
    g.pending_axis_set[a] = 1;
    g.pending_axis_time = time;
    /* before version 5 there are no frame events to group axis events */
    if (wl_pointer_get_version(p) < WL_POINTER_FRAME_SINCE_VERSION)
        flush_axis();
}

static void pointer_frame(void *data, struct wl_pointer *p)
{
    (void)data; (void)p;
    flush_axis();
}
static void pointer_axis_source(void *data, struct wl_pointer *p, uint32_t source) { (void)data; (void)p; (void)source; }
static void pointer_axis_stop(void *data, struct wl_pointer *p, uint32_t time, uint32_t axis) { (void)data; (void)p; (void)time; (void)axis; }
static void pointer_axis_discrete(void *data, struct wl_pointer *p, uint32_t axis, int32_t discrete)
{
    (void)data; (void)p;
    g.pending_v120[axis == WL_POINTER_AXIS_HORIZONTAL_SCROLL ? 1 : 0] += discrete * 120;
}

static void pointer_axis_value120(void *data, struct wl_pointer *p, uint32_t axis, int32_t value120)
{
    (void)data; (void)p;
    g.pending_v120[axis == WL_POINTER_AXIS_HORIZONTAL_SCROLL ? 1 : 0] += value120;
}

static void pointer_axis_relative_direction(void *data, struct wl_pointer *p, uint32_t axis, uint32_t direction)
{
    (void)data; (void)p; (void)axis; (void)direction;
}

static const struct wl_pointer_listener pointer_listener = {
    .enter = pointer_enter,
    .leave = pointer_leave,
    .motion = pointer_motion,
    .button = pointer_button,
    .axis = pointer_axis,
    .frame = pointer_frame,
    .axis_source = pointer_axis_source,
    .axis_stop = pointer_axis_stop,
    .axis_discrete = pointer_axis_discrete,
    .axis_value120 = pointer_axis_value120,
    .axis_relative_direction = pointer_axis_relative_direction,
};

/* ------------------------------------------------------------------ seat: keyboard */

static int current_mods(void)
{
    if (!g.xkb_state)
        return 0;
    int m = 0;
    if (xkb_state_mod_name_is_active(g.xkb_state, XKB_MOD_NAME_SHIFT, XKB_STATE_MODS_EFFECTIVE) > 0) m |= MEW_MOD_SHIFT;
    if (xkb_state_mod_name_is_active(g.xkb_state, XKB_MOD_NAME_CTRL, XKB_STATE_MODS_EFFECTIVE) > 0) m |= MEW_MOD_CTRL;
    if (xkb_state_mod_name_is_active(g.xkb_state, XKB_MOD_NAME_ALT, XKB_STATE_MODS_EFFECTIVE) > 0) m |= MEW_MOD_ALT;
    if (xkb_state_mod_name_is_active(g.xkb_state, XKB_MOD_NAME_LOGO, XKB_STATE_MODS_EFFECTIVE) > 0) m |= MEW_MOD_SUPER;
    if (xkb_state_mod_name_is_active(g.xkb_state, XKB_MOD_NAME_CAPS, XKB_STATE_MODS_EFFECTIVE) > 0) m |= MEW_MOD_CAPS;
    return m;
}

static void push_text_for_key(uint32_t key, uint32_t time)
{
    if (!g.xkb_state)
        return;
    uint32_t cp = xkb_state_key_get_utf32(g.xkb_state, key + 8);
    if (cp >= 0x20 && cp != 0x7f)
        push_event(MEW_EV_TEXT, (int)cp, 0, 0, 0, time);
}

static void keyboard_keymap(void *data, struct wl_keyboard *k, uint32_t format, int32_t fd, uint32_t size)
{
    (void)data; (void)k;
    if (format != WL_KEYBOARD_KEYMAP_FORMAT_XKB_V1 || !g.xkb_ctx) {
        close(fd);
        return;
    }
    char *map = mmap(NULL, size, PROT_READ, MAP_PRIVATE, fd, 0);
    close(fd);
    if (map == MAP_FAILED)
        return;
    struct xkb_keymap *keymap = xkb_keymap_new_from_buffer(g.xkb_ctx, map, strnlen(map, size), XKB_KEYMAP_FORMAT_TEXT_V1,
                                                           XKB_KEYMAP_COMPILE_NO_FLAGS);
    munmap(map, size);
    if (!keymap)
        return;
    struct xkb_state *state = xkb_state_new(keymap);
    if (!state) {
        xkb_keymap_unref(keymap);
        return;
    }
    if (g.xkb_state)
        xkb_state_unref(g.xkb_state);
    if (g.keymap)
        xkb_keymap_unref(g.keymap);
    g.keymap = keymap;
    g.xkb_state = state;
}

static void keyboard_enter(void *data, struct wl_keyboard *k, uint32_t serial, struct wl_surface *surface,
                           struct wl_array *keys)
{
    (void)data; (void)k; (void)serial; (void)surface; (void)keys;
    g.keyboard_focus = 1;
    push_event(MEW_EV_KEYBOARD_ENTER, 0, 0, 0, 0, 0);
}

static void keyboard_leave(void *data, struct wl_keyboard *k, uint32_t serial, struct wl_surface *surface)
{
    (void)data; (void)k; (void)serial; (void)surface;
    g.keyboard_focus = 0;
    g.repeat_key = 0;
    push_event(MEW_EV_KEYBOARD_LEAVE, 0, 0, 0, 0, 0);
}

static void keyboard_key(void *data, struct wl_keyboard *k, uint32_t serial, uint32_t time, uint32_t key,
                         uint32_t state)
{
    (void)data; (void)k;
    int pressed = state == WL_KEYBOARD_KEY_STATE_PRESSED;
    if (pressed)
        g.input_serial = serial;
    push_event(MEW_EV_KEY, (int)key, pressed, 0, 0, time);
    if (pressed) {
        push_text_for_key(key, time);
        if (g.keymap && g.repeat_rate > 0 && xkb_keymap_key_repeats(g.keymap, key + 8)) {
            g.repeat_key = key;
            g.repeat_next_ms = now_ms() + (uint64_t)g.repeat_delay;
        }
    } else if (key == g.repeat_key) {
        g.repeat_key = 0;
    }
}

static void keyboard_modifiers(void *data, struct wl_keyboard *k, uint32_t serial, uint32_t depressed,
                               uint32_t latched, uint32_t locked, uint32_t group)
{
    (void)data; (void)k; (void)serial;
    if (!g.xkb_state)
        return;
    xkb_state_update_mask(g.xkb_state, depressed, latched, locked, 0, 0, group);
    push_event(MEW_EV_MODIFIERS, 0, current_mods(), 0, 0, 0);
}

static void keyboard_repeat_info(void *data, struct wl_keyboard *k, int32_t rate, int32_t delay)
{
    (void)data; (void)k;
    g.repeat_rate = rate;
    g.repeat_delay = delay;
}

static const struct wl_keyboard_listener keyboard_listener = {
    .keymap = keyboard_keymap,
    .enter = keyboard_enter,
    .leave = keyboard_leave,
    .key = keyboard_key,
    .modifiers = keyboard_modifiers,
    .repeat_info = keyboard_repeat_info,
};

static void key_repeat_tick(void)
{
    if (!g.repeat_key || g.repeat_rate <= 0 || !g.keyboard_focus)
        return;
    uint64_t now = now_ms();
    uint64_t interval = 1000u / (uint64_t)g.repeat_rate;
    if (interval == 0)
        interval = 1;
    int guard = 0;
    while (now >= g.repeat_next_ms && guard++ < 8) {
        push_event(MEW_EV_KEY, (int)g.repeat_key, 2, 0, 0, (uint32_t)now);
        push_text_for_key(g.repeat_key, (uint32_t)now);
        g.repeat_next_ms += interval;
    }
    if (now >= g.repeat_next_ms)
        g.repeat_next_ms = now + interval;
}

/* ------------------------------------------------------------------ seat */

static void seat_capabilities(void *data, struct wl_seat *seat, uint32_t caps)
{
    (void)data;
    if ((caps & WL_SEAT_CAPABILITY_POINTER) && !g.pointer) {
        g.pointer = wl_seat_get_pointer(seat);
        wl_pointer_add_listener(g.pointer, &pointer_listener, NULL);
        if (g.cursor_shape_manager)
            g.cursor_shape_device = wp_cursor_shape_manager_v1_get_pointer(g.cursor_shape_manager, g.pointer);
    } else if (!(caps & WL_SEAT_CAPABILITY_POINTER) && g.pointer) {
        if (g.cursor_shape_device) {
            wp_cursor_shape_device_v1_destroy(g.cursor_shape_device);
            g.cursor_shape_device = NULL;
        }
        wl_pointer_release(g.pointer);
        g.pointer = NULL;
        /* the last mouse is gone: no leave or release comes for what it was doing */
        for (int b = 0; g.buttons_down > 0 && b < 3; b++)
            push_event(MEW_EV_POINTER_BUTTON, b, 0, 0, 0, (uint32_t)now_ms());
        if (g.pointer_view)
            push_event(MEW_EV_POINTER_LEAVE, 0, 0, 0, 0, 0);
        g.pointer_view = NULL;
        if (g.buttons_down)
            g.reconcile = 1;
        g.buttons_down = 0;
    }
    if ((caps & WL_SEAT_CAPABILITY_KEYBOARD) && !g.keyboard) {
        g.keyboard = wl_seat_get_keyboard(seat);
        wl_keyboard_add_listener(g.keyboard, &keyboard_listener, NULL);
    } else if (!(caps & WL_SEAT_CAPABILITY_KEYBOARD) && g.keyboard) {
        wl_keyboard_release(g.keyboard);
        g.keyboard = NULL;
        if (g.keyboard_focus)
            push_event(MEW_EV_KEYBOARD_LEAVE, 0, 0, 0, 0, 0);
        g.keyboard_focus = 0;
        g.repeat_key = 0;
    }
}

static void seat_name(void *data, struct wl_seat *seat, const char *name)
{
    (void)data; (void)seat; (void)name;
}

static const struct wl_seat_listener seat_listener = {
    .capabilities = seat_capabilities,
    .name = seat_name,
};

/* ------------------------------------------------------------------ registry */

static void shm_format(void *data, struct wl_shm *shm, uint32_t format)
{
    (void)data; (void)shm;
    if (format == WL_SHM_FORMAT_ABGR8888)
        g.has_abgr8888 = 1;
}

static const struct wl_shm_listener shm_listener = {
    .format = shm_format,
};

static uint32_t min_u32(uint32_t a, uint32_t b) { return a < b ? a : b; }

/* ------------------------------------------------------------------ clipboard */
/* The selection is sent to the client with keyboard focus: our layer surface while a text field is in use. */

static void offer_offer(void *data, struct wl_data_offer *o, const char *mime)
{
    (void)o;
    struct offer *of = data;
    int score = !strcmp(mime, "text/plain;charset=utf-8") ? 4
              : !strcmp(mime, "UTF8_STRING") ? 3
              : !strcmp(mime, "text/plain") ? 2
              : (!strcmp(mime, "STRING") || !strcmp(mime, "TEXT")) ? 1 : 0;
    if (score > of->score && strlen(mime) < sizeof of->mime) {
        of->score = score;
        snprintf(of->mime, sizeof of->mime, "%s", mime);
    }
}
static void offer_source_actions(void *data, struct wl_data_offer *o, uint32_t actions) { (void)data; (void)o; (void)actions; }
static void offer_action(void *data, struct wl_data_offer *o, uint32_t action) { (void)data; (void)o; (void)action; }
static const struct wl_data_offer_listener offer_listener = {
    .offer = offer_offer,
    .source_actions = offer_source_actions,
    .action = offer_action,
};

static void offer_free(struct offer *of)
{
    if (!of)
        return;
    wl_data_offer_destroy(of->wl);
    free(of);
}

static void device_data_offer(void *data, struct wl_data_device *d, struct wl_data_offer *o)
{
    (void)data; (void)d;
    struct offer *of = calloc(1, sizeof *of);
    if (!of) {
        wl_data_offer_destroy(o);
        return;
    }
    of->wl = o;
    wl_data_offer_add_listener(o, &offer_listener, of);
}
static void device_enter(void *data, struct wl_data_device *d, uint32_t serial, struct wl_surface *surface,
                         wl_fixed_t x, wl_fixed_t y, struct wl_data_offer *o)
{
    (void)data; (void)d; (void)serial; (void)surface; (void)x; (void)y;
    offer_free(g.dnd);
    g.dnd = o ? wl_data_offer_get_user_data(o) : NULL;
}
static void device_leave(void *data, struct wl_data_device *d)
{
    (void)data; (void)d;
    offer_free(g.dnd);
    g.dnd = NULL;
}
static void device_motion(void *data, struct wl_data_device *d, uint32_t time, wl_fixed_t x, wl_fixed_t y)
{
    (void)data; (void)d; (void)time; (void)x; (void)y;
}
static void device_drop(void *data, struct wl_data_device *d)
{
    device_leave(data, d);
}
static void device_selection(void *data, struct wl_data_device *d, struct wl_data_offer *o)
{
    (void)data; (void)d;
    offer_free(g.selection);
    g.selection = o ? wl_data_offer_get_user_data(o) : NULL;
}
static const struct wl_data_device_listener device_listener = {
    .data_offer = device_data_offer,
    .enter = device_enter,
    .leave = device_leave,
    .motion = device_motion,
    .drop = device_drop,
    .selection = device_selection,
};

static void source_clear(void)
{
    if (g.source)
        wl_data_source_destroy(g.source);
    g.source = NULL;
    free(g.source_text);
    g.source_text = NULL;
}
static void source_target(void *data, struct wl_data_source *src, const char *mime) { (void)data; (void)src; (void)mime; }
static void source_send(void *data, struct wl_data_source *src, const char *mime, int32_t fd)
{
    (void)data; (void)mime;
    if (src == g.source && g.source_text) {
        /* a reader that closes early must not kill the process with SIGPIPE */
        sigset_t pipe_set, old;
        sigemptyset(&pipe_set);
        sigaddset(&pipe_set, SIGPIPE);
        pthread_sigmask(SIG_BLOCK, &pipe_set, &old);
        int flags = fcntl(fd, F_GETFL);
        if (flags >= 0)
            fcntl(fd, F_SETFL, flags & ~O_NONBLOCK);
        size_t len = strlen(g.source_text), off = 0;
        while (off < len) {
            ssize_t n = write(fd, g.source_text + off, len - off);
            if (n < 0 && errno == EINTR)
                continue;
            if (n <= 0)
                break;
            off += (size_t)n;
        }
        struct timespec zero = { 0, 0 };
        while (sigtimedwait(&pipe_set, NULL, &zero) > 0) {
        }
        pthread_sigmask(SIG_SETMASK, &old, NULL);
    }
    close(fd);
}
static void source_cancelled(void *data, struct wl_data_source *src)
{
    (void)data;
    if (src == g.source) {
        g.source = NULL;
        free(g.source_text);
        g.source_text = NULL;
    }
    wl_data_source_destroy(src);
}
static void source_dnd_drop_performed(void *data, struct wl_data_source *src) { (void)data; (void)src; }
static void source_dnd_finished(void *data, struct wl_data_source *src) { (void)data; (void)src; }
static void source_action(void *data, struct wl_data_source *src, uint32_t action) { (void)data; (void)src; (void)action; }
static const struct wl_data_source_listener source_listener = {
    .target = source_target,
    .send = source_send,
    .cancelled = source_cancelled,
    .dnd_drop_performed = source_dnd_drop_performed,
    .dnd_finished = source_dnd_finished,
    .action = source_action,
};

static void ensure_data_device(void)
{
    if (g.data_device || !g.data_device_manager || !g.seat)
        return;
    g.data_device = wl_data_device_manager_get_data_device(g.data_device_manager, g.seat);
    wl_data_device_add_listener(g.data_device, &device_listener, NULL);
}

MEW_API int mew_clipboard_get(char *buf, int len)
{
    if (!buf || len <= 0)
        return -1;
    buf[0] = 0;
    if (!g.display)
        return -1;
    if (g.source && g.source_text) {
        /* our own selection: reading it through the compositor would wait for ourselves */
        int n = (int)strlen(g.source_text);
        if (n > len - 1)
            n = len - 1;
        memcpy(buf, g.source_text, (size_t)n);
        buf[n] = 0;
        return n;
    }
    if (!g.selection || g.selection->score == 0)
        return 0;
    int fds[2];
    if (pipe2(fds, O_CLOEXEC) < 0)
        return -1;
    wl_data_offer_receive(g.selection->wl, g.selection->mime, fds[1]);
    close(fds[1]);
    wl_display_flush(g.display);

    int total = 0;
    uint64_t deadline = now_ms() + CLIPBOARD_TIMEOUT_MS;
    for (;;) {
        uint64_t now = now_ms();
        if (now >= deadline)
            break;
        struct pollfd pfd = { .fd = fds[0], .events = POLLIN };
        int r = poll(&pfd, 1, (int)(deadline - now));
        if (r < 0 && errno == EINTR)
            continue;
        if (r <= 0)
            break;
        char chunk[4096];
        ssize_t n = read(fds[0], chunk, sizeof chunk);
        if (n < 0 && errno == EINTR)
            continue;
        if (n <= 0)
            break;
        int room = len - 1 - total;
        if (room > 0) {
            int c = (int)n < room ? (int)n : room;
            memcpy(buf + total, chunk, (size_t)c);
            total += c;
        }
    }
    close(fds[0]);
    buf[total] = 0;
    return total;
}

MEW_API int mew_clipboard_set(const char *utf8)
{
    if (!g.display || !g.data_device || !utf8)
        return -1;
    source_clear();
    g.source_text = strdup(utf8);
    if (!g.source_text)
        return -1;
    g.source = wl_data_device_manager_create_data_source(g.data_device_manager);
    wl_data_source_add_listener(g.source, &source_listener, NULL);
    static const char *const types[] = { "text/plain;charset=utf-8", "text/plain", "UTF8_STRING", "STRING", "TEXT" };
    for (size_t i = 0; i < sizeof types / sizeof *types; i++)
        wl_data_source_offer(g.source, types[i]);
    wl_data_device_set_selection(g.data_device, g.source, g.input_serial);
    wl_display_flush(g.display);
    return 0;
}

static void registry_global(void *data, struct wl_registry *reg, uint32_t name, const char *iface, uint32_t version)
{
    (void)data;
    if (strcmp(iface, wl_compositor_interface.name) == 0) {
        g.compositor = wl_registry_bind(reg, name, &wl_compositor_interface, min_u32(version, 4));
    } else if (strcmp(iface, wl_shm_interface.name) == 0) {
        g.shm = wl_registry_bind(reg, name, &wl_shm_interface, 1);
        wl_shm_add_listener(g.shm, &shm_listener, NULL);
    } else if (strcmp(iface, wl_seat_interface.name) == 0 && !g.seat) {
        g.seat = wl_registry_bind(reg, name, &wl_seat_interface, min_u32(version, 9));
        wl_seat_add_listener(g.seat, &seat_listener, NULL);
        ensure_data_device();
    } else if (strcmp(iface, wl_data_device_manager_interface.name) == 0 && !g.data_device_manager) {
        g.data_device_manager = wl_registry_bind(reg, name, &wl_data_device_manager_interface, min_u32(version, 3));
        ensure_data_device();
    } else if (strcmp(iface, wl_output_interface.name) == 0) {
        if (g.output_count >= MAX_OUTPUTS)
            return;
        struct output *o = &g.outputs[g.output_count++];
        memset(o, 0, sizeof *o);
        o->global_name = name;
        o->scale = 1;
        o->wl = wl_registry_bind(reg, name, &wl_output_interface, min_u32(version, 4));
        wl_output_add_listener(o->wl, &output_listener, o);
        output_attach_xdg(o);
    } else if (strcmp(iface, wl_subcompositor_interface.name) == 0) {
        g.subcompositor = wl_registry_bind(reg, name, &wl_subcompositor_interface, 1);
    } else if (strcmp(iface, wp_viewporter_interface.name) == 0) {
        g.viewporter = wl_registry_bind(reg, name, &wp_viewporter_interface, 1);
    } else if (strcmp(iface, zwlr_layer_shell_v1_interface.name) == 0) {
        g.layer_shell_version = min_u32(version, 4);
        g.layer_shell = wl_registry_bind(reg, name, &zwlr_layer_shell_v1_interface, g.layer_shell_version);
    } else if (strcmp(iface, zwlr_screencopy_manager_v1_interface.name) == 0) {
        g.screencopy_version = min_u32(version, 3);
        g.screencopy = wl_registry_bind(reg, name, &zwlr_screencopy_manager_v1_interface, g.screencopy_version);
    } else if (strcmp(iface, zxdg_output_manager_v1_interface.name) == 0) {
        g.xdg_output_manager = wl_registry_bind(reg, name, &zxdg_output_manager_v1_interface, min_u32(version, 3));
        for (int i = 0; i < g.output_count; i++)
            output_attach_xdg(&g.outputs[i]);
    } else if (strcmp(iface, wp_cursor_shape_manager_v1_interface.name) == 0) {
        g.cursor_shape_manager = wl_registry_bind(reg, name, &wp_cursor_shape_manager_v1_interface, 1);
        if (g.pointer && !g.cursor_shape_device)
            g.cursor_shape_device = wp_cursor_shape_manager_v1_get_pointer(g.cursor_shape_manager, g.pointer);
    }
}

static void registry_global_remove(void *data, struct wl_registry *reg, uint32_t name)
{
    (void)data; (void)reg;
    for (int i = 0; i < g.output_count; i++) {
        if (g.outputs[i].global_name == name) {
            output_remove(i);
            return;
        }
    }
}

static const struct wl_registry_listener registry_listener = {
    .global = registry_global,
    .global_remove = registry_global_remove,
};

/* ------------------------------------------------------------------ layer surface */

static void view_teardown(struct view *v);
static void present(struct view *v, struct shm_buffer *b);

static struct view *view_for_surface(struct wl_surface *surface)
{
    if (!surface)
        return NULL;
    for (int i = 0; i < MAX_OUTPUTS; i++)
        if (g.s.views[i].used && input_surface(&g.s.views[i]) == surface)
            return &g.s.views[i];
    return NULL;
}

static struct view *view_for_output(struct output *o)
{
    for (int i = 0; i < MAX_OUTPUTS; i++)
        if (g.s.views[i].used && g.s.views[i].wl && g.s.views[i].output == o)
            return &g.s.views[i];
    return NULL;
}

static void layer_configure(void *data, struct zwlr_layer_surface_v1 *layer, uint32_t serial, uint32_t w, uint32_t h)
{
    struct view *v = data;
    zwlr_layer_surface_v1_ack_configure(layer, serial);
    if (!v->configured) {
        v->applied_x = g.s.x;
        v->applied_y = g.s.y;
    }
    v->configured = 1;
    v->size_pending = 0;
    if (v->base) {
        /* the output's size: the canvas covers it */
        if (w > 0 && h > 0)
            wp_viewport_set_destination(v->viewport, (int32_t)w, (int32_t)h);
        wl_surface_attach(v->base, g.pixel.wl, 0, 0);
        wl_surface_damage_buffer(v->base, 0, 0, 1, 1);
        wl_surface_commit(v->base);
        return;
    }
    push_event(MEW_EV_SURFACE_CONFIGURED, 0, 0, (float)(w ? (int)w : g.s.width), (float)(h ? (int)h : g.s.height), 0);
}

static void layer_closed(void *data, struct zwlr_layer_surface_v1 *layer)
{
    (void)layer;
    /* the compositor gave up on this surface (e.g. its output went away); views are rebuilt as needed */
    view_teardown(data);
    g.reconcile = 1;
    push_event(MEW_EV_SURFACE_CLOSED, 0, 0, 0, 0, 0);
}

static const struct zwlr_layer_surface_v1_listener layer_listener = {
    .configure = layer_configure,
    .closed = layer_closed,
};

static void set_empty_input_region(struct view *v)
{
    struct wl_region *r = wl_compositor_create_region(g.compositor);
    wl_surface_set_input_region(input_surface(v), r);
    wl_region_destroy(r);
    v->sent_mode = -1;
    v->region_rects = 0;
}

static void view_apply_margins(struct view *v)
{
    if (!v->layer || !v->output)
        return;
    int ox, oy, ow, oh;
    output_logical(v->output, &ox, &oy, &ow, &oh);
    /* every view sits at the same global position; each output only shows its own part */
    if (v->sub) {
        wl_subsurface_set_position(v->sub, g.s.x - ox, g.s.y - oy);
        return;
    }
    zwlr_layer_surface_v1_set_margin(v->layer, g.s.y - oy, 0, 0, g.s.x - ox);
}

static uint32_t keyboard_mode_supported(int mode)
{
    if (mode == MEW_KEYBOARD_ON_DEMAND && g.layer_shell_version < 4)
        return ZWLR_LAYER_SURFACE_V1_KEYBOARD_INTERACTIVITY_NONE;
    return (uint32_t)mode;
}

static void view_teardown(struct view *v)
{
    if (!v->used)
        return;
    if (v->frame_cb) {
        wl_callback_destroy(v->frame_cb);
        v->frame_cb = NULL;
    }
    if (v->layer) {
        zwlr_layer_surface_v1_destroy(v->layer);
        v->layer = NULL;
    }
    if (v->sub) {
        wl_subsurface_destroy(v->sub);
        v->sub = NULL;
    }
    if (v->wl) {
        wl_surface_destroy(v->wl);
        v->wl = NULL;
    }
    if (v->viewport) {
        wp_viewport_destroy(v->viewport);
        v->viewport = NULL;
    }
    if (v->base) {
        wl_surface_destroy(v->base);
        v->base = NULL;
    }
    if (g.pointer_view == v) {
        g.pointer_view = NULL;
        push_event(MEW_EV_POINTER_LEAVE, 0, 0, 0, 0, 0);
    }
    /* the buffers stay with the slot: the compositor releases them, and the next view reuses them */
    v->output = NULL;
    v->queued = NULL;
    v->configured = 0;
    v->size_pending = 0;
    v->size_stale = 0;
    v->mapped = 0;
    v->sent_mode = -1;
    v->blank = 0;
    v->used = 0;
}

static void teardown_all_views(void)
{
    for (int i = 0; i < MAX_OUTPUTS; i++)
        view_teardown(&g.s.views[i]);
}

static struct view *view_build(struct output *o)
{
    struct view *v = NULL;
    for (int i = 0; i < MAX_OUTPUTS && !v; i++)
        if (!g.s.views[i].used)
            v = &g.s.views[i];
    if (!v)
        return NULL;
    v->used = 1;
    v->output = o;
    v->wl = wl_compositor_create_surface(g.compositor);
    int canvas = g.placement == MEW_PLACE_CANVAS && g.subcompositor && g.viewporter && g.pixel.wl;
    if (canvas) {
        v->base = wl_compositor_create_surface(g.compositor);
        v->viewport = wp_viewporter_get_viewport(g.viewporter, v->base);
        v->sub = wl_subcompositor_get_subsurface(g.subcompositor, v->wl, v->base);
        /* (never in the pointer's way) */
        struct wl_region *none = wl_compositor_create_region(g.compositor);
        wl_surface_set_input_region(v->wl, none);
        wl_region_destroy(none);
    }
    v->layer = zwlr_layer_shell_v1_get_layer_surface(g.layer_shell, input_surface(v), o->wl, (uint32_t)g.s.layer_kind, g.ns);
    zwlr_layer_surface_v1_add_listener(v->layer, &layer_listener, v);
    zwlr_layer_surface_v1_set_size(v->layer, canvas ? 0 : (uint32_t)g.s.width, canvas ? 0 : (uint32_t)g.s.height);
    zwlr_layer_surface_v1_set_anchor(v->layer, ZWLR_LAYER_SURFACE_V1_ANCHOR_TOP | ZWLR_LAYER_SURFACE_V1_ANCHOR_LEFT |
        (canvas ? ZWLR_LAYER_SURFACE_V1_ANCHOR_BOTTOM | ZWLR_LAYER_SURFACE_V1_ANCHOR_RIGHT : 0));
    /* -1: do not get pushed around by panels; margins are relative to the output's full area */
    zwlr_layer_surface_v1_set_exclusive_zone(v->layer, -1);
    /* never focusable when it appears (on demand would take the keyboard right away); see present() */
    zwlr_layer_surface_v1_set_keyboard_interactivity(v->layer, ZWLR_LAYER_SURFACE_V1_KEYBOARD_INTERACTIVITY_NONE);
    v->kb_mode = MEW_KEYBOARD_NONE;
    view_apply_margins(v);
    set_empty_input_region(v);
    view_commit(v);
    v->configured = 0;
    v->size_pending = 0;
    v->size_stale = 0;
    v->margins_stale = 0;
    v->mapped = 0;
    v->queued = NULL;
    v->sent_serial = 0;
    v->shown = (struct rect){ 0, 0, 0, 0 };
    v->full_damage = 1;
    v->blank = 0;
    return v;
}

static int rect_overlaps_output(const struct output *o)
{
    int ox, oy, ow, oh;
    output_logical(o, &ox, &oy, &ow, &oh);
    return ow > 0 && oh > 0 && g.s.x < ox + ow && g.s.x + g.s.width > ox && g.s.y < oy + oh && g.s.y + g.s.height > oy;
}

static struct shm_buffer *free_buffer(struct view *v, int width, int height);

/*
 * Hides a view at once: a transparent frame and no input; the surface stays mapped for now. Destroying it right
 * away lets the compositor animate it out: Hyprland fades out a snapshot of a closed layer surface, which lingers
 * over a workspace switch. Once the transparent frame is in, the surface goes (hide_views); then the fade-out shows
 * nothing. 0: nothing to do or no buffer (the caller destroys the view instead).
 */
static int view_blank(struct view *v)
{
    if (v->blank)
        return 1;
    if (!v->wl || !v->configured || !v->mapped)
        return 0;
    struct shm_buffer *b = free_buffer(v, g.s.width, g.s.height);
    if (!b)
        return 0;
    memset(b->data, 0, b->size);
    b->content = (struct rect){ 0, 0, 0, 0 };
    v->queued = NULL;
    set_empty_input_region(v);
    if (v->kb_mode != MEW_KEYBOARD_NONE) {
        zwlr_layer_surface_v1_set_keyboard_interactivity(v->layer, ZWLR_LAYER_SURFACE_V1_KEYBOARD_INTERACTIVITY_NONE);
        v->kb_mode = MEW_KEYBOARD_NONE;
    }
    wl_surface_attach(v->wl, b->wl, 0, 0);
    wl_surface_damage_buffer(v->wl, 0, 0, b->width, b->height);
    view_commit(v);
    b->busy = 1;
    v->shown = (struct rect){ 0, 0, 0, 0 };
    v->full_damage = 1;
    v->blank = 1;
    v->blank_ms = now_ms();
    return 1;
}

/* Hidden: blank every view now, destroy them a little later (mew_dispatch comes back while some are left). */
static void hide_views(void)
{
    uint64_t now = now_ms();
    int left = 0;
    for (int i = 0; i < MAX_OUTPUTS; i++) {
        struct view *v = &g.s.views[i];
        if (!v->used)
            continue;
        if (!view_blank(v) || now - v->blank_ms >= BLANK_TEARDOWN_MS)
            view_teardown(v);
        else
            left = 1;
    }
    g.reconcile = left;
}

/*
 * One view per output the avatar overlaps (at least the nearest one). The view under a held pointer button is
 * kept even when the avatar has left its output: destroying it would end the drag's implicit grab.
 */
static void reconcile_views(void)
{
    g.reconcile = 0;
    if (!g.s.exists) {
        teardown_all_views();
        return;
    }
    if (!g.s.visible) {
        hide_views();
        return;
    }
    struct output *nearest = output_at(g.s.x + g.s.width / 2, g.s.y + g.s.height / 2);
    if (g.placement == MEW_PLACE_ONE) {
        /* it shows wherever it is placed: it stays with the output it was made for while that is there */
        int have = 0;
        for (int i = 0; i < MAX_OUTPUTS; i++) {
            struct view *v = &g.s.views[i];
            if (v->used && (!v->output || have))
                view_teardown(v);
            have |= v->used;
        }
        if (!have && nearest)
            view_build(nearest);
        return;
    }
    for (int i = 0; i < MAX_OUTPUTS; i++) {
        struct view *v = &g.s.views[i];
        if (!v->used)
            continue;
        int held = v == g.pointer_view && g.buttons_down > 0;
        if (!v->output || (!rect_overlaps_output(v->output) && v->output != nearest && !held))
            view_teardown(v);
    }
    for (int i = 0; i < g.output_count; i++) {
        struct output *o = &g.outputs[i];
        if ((rect_overlaps_output(o) || o == nearest) && !view_for_output(o))
            view_build(o);
    }
}

static void frame_done(void *data, struct wl_callback *cb, uint32_t time)
{
    (void)time;
    struct view *v = data;
    wl_callback_destroy(cb);
    if (v->frame_cb == cb)
        v->frame_cb = NULL;
    if (!v->frame_cb && v->queued)
        present(v, v->queued);
}

static const struct wl_callback_listener frame_listener = {
    .done = frame_done,
};

/* ------------------------------------------------------------------ input region */

static int ensure_mask(int mw, int mh)
{
    size_t need = (size_t)mw * (size_t)mh;
    if (need > g.s.mask_cap) {
        uint8_t *m = realloc(g.s.mask, need);
        if (!m)
            return -1;
        g.s.mask = m;
        uint8_t *c = realloc(g.s.cur_mask, need);
        if (!c)
            return -1;
        g.s.cur_mask = c;
        g.s.mask_cap = need;
        g.s.have_mask = 0;
    }
    return 0;
}

/* builds the cell mask from the frame's alpha and bumps the serial when it changed */
/*
 * Part of a frame handed over by the caller: rows of rw pixels for the surface rectangle (rx, ry, rw, rh), in
 * readback order (bottom-up with flip_y). The rest of the frame is transparent.
 */
struct frame {
    const uint8_t *data;
    int stride;
    int rx, ry, rw, rh;
    int flip_y;
};

/* row of the frame data holding surface row y (which must be inside the rectangle) */
static const uint32_t *frame_row(const struct frame *f, int y)
{
    int r = f->flip_y ? f->ry + f->rh - 1 - y : y - f->ry;
    return (const uint32_t *)(f->data + (size_t)r * (size_t)f->stride);
}

/*
 * One pass over the frame: the bounding box of its pixels that show (in surface coordinates) and, with want_mask, the
 * input mask of the whole surface. Additive effects (the chibi hearts and their glow) have color but no alpha: they
 * show, so they count for the box (what is outside of it is neither copied nor cleared later), but not for the input.
 * The empty background isn't exactly zero, though: Unity's dithering leaves colors of 1 all over it (SHOWS leaves them
 * out, or the box would always be the whole window).
 * Empty rows are skipped after a cheap OR over the row: most of the avatar window is transparent.
 */
#define SHOWS 0xFFFEFEFEu /* any alpha, or a color channel of 2 or more */

static struct rect scan_frame(const struct frame *f, int w, int h, int want_mask)
{
    int cell = g.s.cell > 0 ? g.s.cell : 1;
    int mw = (w + cell - 1) / cell;
    int mh = (h + cell - 1) / cell;
    if (want_mask && ensure_mask(mw, mh) < 0)
        want_mask = 0;
    size_t n = (size_t)mw * (size_t)mh;
    if (want_mask)
        memset(g.s.mask, 0, n);
    const uint32_t threshold = (uint32_t)(g.s.threshold < 1 ? 1 : (g.s.threshold > 255 ? 255 : g.s.threshold));
    struct rect bb = { w, h, 0, 0 };
    for (int y = f->ry; y < f->ry + f->rh; y++) {
        /* RGBA32 bytes read as little-endian 32-bit words: alpha is the top byte */
        const uint32_t *p = frame_row(f, y);
        uint32_t any = 0;
        for (int x = 0; x < f->rw; x++)
            any |= p[x];
        if (!(any & SHOWS))
            continue;
        int x0 = 0, x1 = f->rw;
        while (!(p[x0] & SHOWS))
            x0++;
        while (!(p[x1 - 1] & SHOWS))
            x1--;
        if (f->rx + x0 < bb.x0) bb.x0 = f->rx + x0;
        if (f->rx + x1 > bb.x1) bb.x1 = f->rx + x1;
        if (y < bb.y0) bb.y0 = y;
        if (y + 1 > bb.y1) bb.y1 = y + 1;
        if (want_mask && (any & 0xFF000000u)) {
            uint8_t *mrow = g.s.mask + (size_t)(y / cell) * (size_t)mw;
            for (int x = x0; x < x1; x++)
                if ((p[x] >> 24) >= threshold)
                    mrow[(f->rx + x) / cell] = 1;
        }
    }
    if (want_mask) {
        if (!(g.s.have_mask && g.s.mask_w == mw && g.s.mask_h == mh && g.s.mask_cell == cell &&
              memcmp(g.s.mask, g.s.cur_mask, n) == 0)) {
            memcpy(g.s.cur_mask, g.s.mask, n);
            g.s.mask_w = mw;
            g.s.mask_h = mh;
            g.s.mask_cell = cell;
            g.s.have_mask = 1;
            g.s.mask_serial++;
        }
    }
    return bb;
}

static void view_offset(const struct view *v, int *x, int *y)
{
    *x = *y = 0;
    if (!v->base || !v->output)
        return;
    int ox, oy, ow, oh;
    output_logical(v->output, &ox, &oy, &ow, &oh);
    *x = g.s.x - ox;
    *y = g.s.y - oy;
}

/* sends the latest mask as a region; identical consecutive rows are merged into one band */
static void send_mask_region(struct view *v, int surface_w, int surface_h)
{
    int cell = g.s.mask_cell > 0 ? g.s.mask_cell : 1;
    int mw = g.s.mask_w, mh = g.s.mask_h;
    const uint8_t *mask = g.s.cur_mask;
    struct wl_region *region = wl_compositor_create_region(g.compositor);
    int ox = 0, oy = 0; /* where she is on the surface the region is for */
    view_offset(v, &ox, &oy);
    int rects = 0;
    int band_start = 0;
    for (int y = 1; y <= mh; y++) {
        const uint8_t *prev = mask + (size_t)(y - 1) * (size_t)mw;
        if (y < mh && memcmp(prev, mask + (size_t)y * (size_t)mw, (size_t)mw) == 0)
            continue;
        /* emit spans of rows [band_start, y) */
        int py = band_start * cell;
        int ph = y * cell > surface_h ? surface_h - py : (y - band_start) * cell;
        for (int x = 0; x < mw;) {
            if (!prev[x]) {
                x++;
                continue;
            }
            int x0 = x;
            while (x < mw && prev[x])
                x++;
            int px = x0 * cell;
            int pw = x * cell > surface_w ? surface_w - px : (x - x0) * cell;
            if (pw > 0 && ph > 0) {
                wl_region_add(region, ox + px, oy + py, pw, ph);
                rects++;
            }
        }
        band_start = y;
    }
    wl_surface_set_input_region(input_surface(v), region);
    wl_region_destroy(region);
    v->sent_serial = g.s.mask_serial;
    v->sent_mode = MEW_INPUT_ALPHA;
    v->region_rects = rects;
    v->region_ms = now_ms();
}

static void send_simple_region(struct view *v, int mode)
{
    if (v->sent_mode == mode)
        return;
    if (mode == MEW_INPUT_FULL && v->base) {
        int ox, oy;
        view_offset(v, &ox, &oy);
        struct wl_region *r = wl_compositor_create_region(g.compositor);
        wl_region_add(r, ox, oy, g.s.width, g.s.height);
        wl_surface_set_input_region(v->base, r);
        wl_region_destroy(r);
        v->region_rects = 1;
    } else if (mode == MEW_INPUT_FULL) {
        /* a NULL region means the whole surface */
        wl_surface_set_input_region(v->wl, NULL);
        v->region_rects = 1;
    } else {
        struct wl_region *r = wl_compositor_create_region(g.compositor);
        wl_surface_set_input_region(input_surface(v), r);
        wl_region_destroy(r);
        v->region_rects = 0;
    }
    v->sent_mode = mode;
    v->region_ms = now_ms();
}

/* ------------------------------------------------------------------ public: lifecycle */

MEW_API const char *mew_last_error(void)
{
    return g.error;
}

MEW_API int mew_init(const char *layer_namespace)
{
    if (g.display)
        return 0;
    memset(&g, 0, sizeof g);
    snprintf(g.ns, sizeof g.ns, "%s", layer_namespace && *layer_namespace ? layer_namespace : "mateengine");
    g.s.threshold = 8;
    g.s.cell = 2;
    g.s.cursor_shape = WP_CURSOR_SHAPE_DEVICE_V1_SHAPE_DEFAULT;
    g.s.visible = 1;
    g.next_capture_id = 1;
    g.repeat_rate = 25;
    g.repeat_delay = 600;

    g.display = wl_display_connect(NULL);
    if (!g.display) {
        set_error("wl_display_connect failed (WAYLAND_DISPLAY=%s)", getenv("WAYLAND_DISPLAY") ? getenv("WAYLAND_DISPLAY") : "");
        return MEW_ERR_NO_DISPLAY;
    }
    g.xkb_ctx = xkb_context_new(XKB_CONTEXT_NO_FLAGS);
    g.registry = wl_display_get_registry(g.display);
    wl_registry_add_listener(g.registry, &registry_listener, NULL);
    /* globals, then output/seat/shm details */
    wl_display_roundtrip(g.display);
    wl_display_roundtrip(g.display);

    int err = 0;
    if (!g.compositor) {
        set_error("compositor does not offer wl_compositor");
        err = MEW_ERR_NO_COMPOSITOR;
    } else if (!g.shm) {
        set_error("compositor does not offer wl_shm");
        err = MEW_ERR_NO_SHM;
    } else if (!g.layer_shell) {
        set_error("compositor does not offer zwlr_layer_shell_v1");
        err = MEW_ERR_NO_LAYER_SHELL;
    } else if (g.output_count == 0) {
        set_error("compositor has no outputs");
        err = MEW_ERR_NO_OUTPUT;
    }
    if (!err)
        shm_buffer_alloc(&g.pixel, 1, 1, 4, WL_SHM_FORMAT_ARGB8888); /* (without it: no canvas) */
    if (err) {
        mew_shutdown();
        return err;
    }
    return 0;
}

static void capture_free(struct capture *c)
{
    if (c->frame)
        zwlr_screencopy_frame_v1_destroy(c->frame);
    shm_buffer_free(&c->buf);
    memset(c, 0, sizeof *c);
}

MEW_API void mew_shutdown(void)
{
    if (!g.display)
        return;
    teardown_all_views();
    for (int v = 0; v < MAX_OUTPUTS; v++)
        for (int i = 0; i < BUFFER_COUNT; i++)
            shm_buffer_free(&g.s.views[v].buffers[i]);
    for (int i = 0; i < MAX_CAPTURES; i++)
        capture_free(&g.captures[i]);
    free(g.s.mask);
    free(g.s.cur_mask);
    while (g.output_count > 0)
        output_remove(g.output_count - 1);
    if (g.cursor_shape_device)
        wp_cursor_shape_device_v1_destroy(g.cursor_shape_device);
    if (g.cursor_shape_manager)
        wp_cursor_shape_manager_v1_destroy(g.cursor_shape_manager);
    shm_buffer_free(&g.pixel);
    if (g.viewporter)
        wp_viewporter_destroy(g.viewporter);
    if (g.subcompositor)
        wl_subcompositor_destroy(g.subcompositor);
    offer_free(g.selection);
    g.selection = NULL;
    offer_free(g.dnd);
    g.dnd = NULL;
    source_clear();
    if (g.data_device) {
        if (wl_data_device_get_version(g.data_device) >= WL_DATA_DEVICE_RELEASE_SINCE_VERSION)
            wl_data_device_release(g.data_device);
        else
            wl_data_device_destroy(g.data_device);
    }
    if (g.data_device_manager)
        wl_data_device_manager_destroy(g.data_device_manager);
    if (g.pointer)
        wl_pointer_release(g.pointer);
    if (g.keyboard)
        wl_keyboard_release(g.keyboard);
    if (g.seat)
        wl_seat_destroy(g.seat);
    if (g.xkb_state)
        xkb_state_unref(g.xkb_state);
    if (g.keymap)
        xkb_keymap_unref(g.keymap);
    if (g.xkb_ctx)
        xkb_context_unref(g.xkb_ctx);
    if (g.screencopy)
        zwlr_screencopy_manager_v1_destroy(g.screencopy);
    if (g.xdg_output_manager)
        zxdg_output_manager_v1_destroy(g.xdg_output_manager);
    if (g.layer_shell) {
        if (g.layer_shell_version >= 3)
            zwlr_layer_shell_v1_destroy(g.layer_shell);
        else
            wl_proxy_destroy((struct wl_proxy *)g.layer_shell);
    }
    if (g.shm)
        wl_shm_destroy(g.shm);
    if (g.compositor)
        wl_compositor_destroy(g.compositor);
    if (g.registry)
        wl_registry_destroy(g.registry);
    wl_display_flush(g.display);
    wl_display_disconnect(g.display);
    char error[sizeof g.error];
    memcpy(error, g.error, sizeof error);
    memset(&g, 0, sizeof g);
    memcpy(g.error, error, sizeof error);
}

static void check_display_error(void)
{
    int err = wl_display_get_error(g.display);
    if (!err)
        return;
    const struct wl_interface *iface = NULL;
    uint32_t id = 0;
    uint32_t code = wl_display_get_protocol_error(g.display, &iface, &id);
    if (err == EPROTO)
        set_error("protocol error %u on %s@%u", code, iface ? iface->name : "?", id);
    else
        set_error("display error: %s", strerror(err));
}

/* Reads and handles what the compositor has sent so far, without waiting. -1: the connection is gone. */
static int read_events(void)
{
    while (wl_display_prepare_read(g.display) != 0) {
        if (wl_display_dispatch_pending(g.display) < 0) {
            check_display_error();
            return -1;
        }
    }
    if (wl_display_flush(g.display) < 0 && errno != EAGAIN) {
        wl_display_cancel_read(g.display);
        check_display_error();
        return -1;
    }
    struct pollfd pfd = { .fd = wl_display_get_fd(g.display), .events = POLLIN };
    if (poll(&pfd, 1, 0) > 0) {
        if (wl_display_read_events(g.display) < 0) {
            check_display_error();
            return -1;
        }
    } else {
        wl_display_cancel_read(g.display);
    }
    if (wl_display_dispatch_pending(g.display) < 0) {
        check_display_error();
        return -1;
    }
    return 0;
}

static void move_region(struct view *v);

MEW_API int mew_dispatch(void)
{
    if (!g.display || read_events() < 0)
        return -1;
    key_repeat_tick();

    /* the compositor may skip frame callbacks (e.g. output asleep); don't stall forever */
    uint64_t now = now_ms();
    for (int i = 0; i < MAX_OUTPUTS; i++) {
        struct view *v = &g.s.views[i];
        if (v->used && v->frame_cb && now - v->frame_cb_ms > FRAME_CALLBACK_TIMEOUT_MS) {
            wl_callback_destroy(v->frame_cb);
            v->frame_cb = NULL;
            if (v->queued)
                present(v, v->queued);
        }
    }
    if (g.layout_changed) {
        g.layout_changed = 0;
        for (int i = 0; i < MAX_OUTPUTS; i++) {
            struct view *v = &g.s.views[i];
            /* (the only view of MEW_PLACE_ONE keeps its output: its margins count from where that is now) */
            if (!v->used || (!v->base && g.placement != MEW_PLACE_ONE))
                continue;
            g.reconcile = 1;
            if (!v->base && (!v->mapped || v->size_pending || v->size_stale))
                v->margins_stale = 1;
            if (!v->mapped || v->margins_stale)
                continue; /* (placed with its next frame) */
            view_apply_margins(v);
            move_region(v);
            view_commit(v);
        }
    }
    /* views after a drag ended, a surface was closed or an output came or went */
    if (g.reconcile && g.s.exists)
        reconcile_views();

    wl_display_flush(g.display);
    return 0;
}

MEW_API int mew_get_outputs(mew_output_info *outputs, int max)
{
    int n = 0;
    for (int i = 0; i < g.output_count && n < max; i++) {
        mew_output_info *info = &outputs[n++];
        output_logical(&g.outputs[i], &info->x, &info->y, &info->width, &info->height);
        info->scale = g.outputs[i].scale;
        info->refresh_mhz = g.outputs[i].refresh;
        snprintf(info->name, sizeof info->name, "%s", g.outputs[i].name);
    }
    return n;
}

MEW_API void mew_set_placement(int placement) { g.placement = placement; }

MEW_API int mew_has_screencopy(void) { return g.screencopy != NULL; }
MEW_API int mew_has_cursor_shape(void) { return g.cursor_shape_manager != NULL; }

MEW_API int mew_poll_events(mew_event *events, int max)
{
    int n = 0;
    while (g.ev_count > 0 && n < max) {
        events[n++] = g.events[g.ev_head];
        g.ev_head = (g.ev_head + 1) % EVENT_CAP;
        g.ev_count--;
    }
    return n;
}

/* ------------------------------------------------------------------ public: surface */

MEW_API int mew_surface_create(int layer, int x, int y, int width, int height)
{
    if (!g.display || !g.layer_shell)
        return -1;
    if (g.s.exists)
        mew_surface_destroy();
    if (width <= 0 || height <= 0) {
        set_error("invalid surface size %dx%d", width, height);
        return -1;
    }
    if (g.output_count == 0) {
        set_error("no output to put the surface on");
        return -1;
    }
    g.s.exists = 1;
    g.s.layer_kind = layer < 0 ? 0 : (layer > 3 ? 3 : layer);
    g.s.x = x;
    g.s.y = y;
    g.s.width = width;
    g.s.height = height;
    g.s.visible = 1;
    reconcile_views();
    wl_display_flush(g.display);
    return 0;
}

MEW_API void mew_surface_destroy(void)
{
    if (!g.s.exists)
        return;
    teardown_all_views();
    g.s.exists = 0;
    if (g.display)
        wl_display_flush(g.display);
}

MEW_API int mew_surface_exists(void) { return g.s.exists; }

struct pos_sync {
    struct view *view;
    struct wl_surface *surface;
    int x, y;
};

static void pos_sync_done(void *data, struct wl_callback *cb, uint32_t serial)
{
    (void)serial;
    struct pos_sync *ps = data;
    /* the compositor has processed the move: later events of this surface are relative to it */
    if (ps->view->used && ps->view->wl == ps->surface) {
        ps->view->applied_x = ps->x;
        ps->view->applied_y = ps->y;
    }
    wl_callback_destroy(cb);
    free(ps);
}

static const struct wl_callback_listener pos_sync_listener = {
    .done = pos_sync_done,
};

static void track_position(struct view *v)
{
    struct pos_sync *ps = malloc(sizeof *ps);
    if (!ps) {
        v->applied_x = g.s.x;
        v->applied_y = g.s.y;
        return;
    }
    ps->view = v;
    ps->surface = v->wl;
    ps->x = g.s.x;
    ps->y = g.s.y;
    struct wl_callback *cb = wl_display_sync(g.display);
    wl_callback_add_listener(cb, &pos_sync_listener, ps);
}

MEW_API void mew_surface_set_position_on_resize(int x, int y, int width, int height)
{
    if (!g.s.exists)
        return;
    /* already that size (or no resize coming): an ordinary move */
    if (width == g.s.width && height == g.s.height) {
        g.s.resize_pos_set = 0;
        mew_surface_set_position(x, y);
        return;
    }
    g.s.resize_pos_set = 1;
    g.s.resize_x = x;
    g.s.resize_y = y;
}

/* canvas placement: she moved, and with her where the canvas takes input */
static void move_region(struct view *v)
{
    if (!v->base || v->sent_mode < 0)
        return;
    int mode = v->sent_mode;
    v->sent_mode = -1;
    if (mode == MEW_INPUT_ALPHA && g.s.have_mask)
        send_mask_region(v, g.s.width, g.s.height);
    else
        send_simple_region(v, mode);
}

MEW_API void mew_surface_set_position(int x, int y)
{
    if (!g.s.exists)
        return;
    /* a resize is on its way: the position goes with its first buffer (see mew_surface_set_position_on_resize) */
    if (g.s.resize_pos_set) {
        g.s.resize_x = x;
        g.s.resize_y = y;
        return;
    }
    if (g.s.x == x && g.s.y == y)
        return;
    g.s.x = x;
    g.s.y = y;
    for (int i = 0; i < MAX_OUTPUTS; i++) {
        struct view *v = &g.s.views[i];
        if (!v->used || !v->wl)
            continue;
        /* waiting for the buffer of a new size: the new position goes with it */
        if (v->margins_stale || v->size_pending || v->size_stale) {
            v->margins_stale = 1;
            continue;
        }
        view_apply_margins(v);
        move_region(v);
        view_commit(v);
        if (!v->base)
            track_position(v);
    }
    if (g.pointer_view && g.pointer_view->base)
        push_canvas_pointer(MEW_EV_POINTER_MOTION, (uint32_t)now_ms()); /* she moved under it */
    /* the avatar may now reach onto other outputs (or have left one) */
    if (g.s.visible)
        reconcile_views();
    wl_display_flush(g.display);
}

MEW_API void mew_surface_get_position(int *x, int *y)
{
    *x = g.s.x;
    *y = g.s.y;
}

MEW_API void mew_surface_get_size(int *width, int *height)
{
    *width = g.s.width;
    *height = g.s.height;
}

MEW_API void mew_surface_set_layer(int layer)
{
    layer = layer < 0 ? 0 : (layer > 3 ? 3 : layer);
    if (g.s.layer_kind == layer)
        return;
    g.s.layer_kind = layer;
    if (g.layer_shell_version < 2) {
        teardown_all_views();
        reconcile_views();
    } else {
        for (int i = 0; i < MAX_OUTPUTS; i++) {
            struct view *v = &g.s.views[i];
            if (!v->used || !v->layer)
                continue;
            zwlr_layer_surface_v1_set_layer(v->layer, (uint32_t)layer);
            view_commit(v);
        }
    }
    if (g.display)
        wl_display_flush(g.display);
}

MEW_API int mew_surface_get_layer(void) { return g.s.layer_kind; }

MEW_API void mew_surface_set_keyboard(int mode)
{
    if (mode < 0 || mode > 2 || g.s.keyboard == mode)
        return;
    g.s.keyboard = mode;
    for (int i = 0; i < MAX_OUTPUTS; i++) {
        struct view *v = &g.s.views[i];
        /* surfaces that are not shown yet get it after their first frame */
        if (!v->used || !v->layer || !v->mapped)
            continue;
        zwlr_layer_surface_v1_set_keyboard_interactivity(v->layer, keyboard_mode_supported(mode));
        v->kb_mode = mode;
        view_commit(v);
    }
    if (g.display)
        wl_display_flush(g.display);
}

MEW_API void mew_surface_set_visible(int visible)
{
    visible = visible != 0;
    if (g.s.visible == visible)
        return;
    g.s.visible = visible;
    if (!g.s.exists)
        return;
    reconcile_views();
    wl_display_flush(g.display);
}

MEW_API void mew_surface_set_input_mode(int mode)
{
    if (mode < 0 || mode > 2)
        return;
    g.s.input_mode = mode;
    if (mode == MEW_INPUT_ALPHA)
        return; /* sent with the next frame */
    for (int i = 0; i < MAX_OUTPUTS; i++) {
        struct view *v = &g.s.views[i];
        if (!v->used || !v->configured)
            continue;
        send_simple_region(v, mode);
        view_commit(v);
    }
    if (g.display)
        wl_display_flush(g.display);
}

MEW_API void mew_surface_set_alpha_threshold(int threshold) { g.s.threshold = threshold; }

MEW_API void mew_surface_set_input_cell(int cell) { g.s.cell = cell < 1 ? 1 : (cell > 64 ? 64 : cell); }

MEW_API void mew_surface_set_cursor(int shape)
{
    if (g.s.cursor_shape == shape)
        return;
    g.s.cursor_shape = shape;
    apply_cursor();
    if (g.display)
        wl_display_flush(g.display);
}

MEW_API int mew_surface_get_output(char *name, int len)
{
    if (len <= 0)
        return 0;
    name[0] = 0;
    if (!g.s.exists)
        return 0;
    /* the output holding the avatar's center */
    struct output *o = output_at(g.s.x + g.s.width / 2, g.s.y + g.s.height / 2);
    if (!o)
        return 0;
    snprintf(name, (size_t)len, "%s", o->name);
    return 1;
}

static struct shm_buffer *free_buffer(struct view *v, int width, int height)
{
    uint32_t format = g.has_abgr8888 ? WL_SHM_FORMAT_ABGR8888 : WL_SHM_FORMAT_ARGB8888;
    for (int pass = 0; pass < 2; pass++) {
        for (int i = 0; i < BUFFER_COUNT; i++) {
            struct shm_buffer *b = &v->buffers[i];
            /* first pass: overwrite a frame that is still waiting; second: any idle buffer */
            if (b->busy || (pass == 0 && b != v->queued))
                continue;
            if (!b->wl || b->width != width || b->height != height || b->format != format) {
                if (shm_buffer_alloc(b, width, height, width * 4, format) < 0)
                    return NULL;
            }
            return b;
        }
    }
    return NULL;
}

static void put_pixels(struct shm_buffer *b, uint8_t *d, const uint8_t *s, int count)
{
    if (b->format == WL_SHM_FORMAT_ABGR8888) {
        /* ABGR8888 is R, G, B, A in memory: same as Unity's RGBA32 */
        memcpy(d, s, (size_t)count * 4);
        return;
    }
    /* ARGB8888 is B, G, R, A in memory */
    for (int x = 0; x < count; x++) {
        d[x * 4 + 0] = s[x * 4 + 2];
        d[x * 4 + 1] = s[x * 4 + 1];
        d[x * 4 + 2] = s[x * 4 + 0];
        d[x * 4 + 3] = s[x * 4 + 3];
    }
}

/* writes `area` (surface coordinates) of the frame into the buffer; outside the frame's rectangle: transparent */
static void copy_pixels(struct shm_buffer *b, const struct frame *f, struct rect area)
{
    if (rect_empty(area))
        return;
    for (int y = area.y0; y < area.y1; y++) {
        uint8_t *row = (uint8_t *)b->data + (size_t)y * (size_t)b->stride;
        if (y < f->ry || y >= f->ry + f->rh) {
            memset(row + (size_t)area.x0 * 4, 0, (size_t)(area.x1 - area.x0) * 4);
            continue;
        }
        int x0 = area.x0 > f->rx ? area.x0 : f->rx;
        int x1 = area.x1 < f->rx + f->rw ? area.x1 : f->rx + f->rw;
        if (x0 >= x1) {
            memset(row + (size_t)area.x0 * 4, 0, (size_t)(area.x1 - area.x0) * 4);
            continue;
        }
        if (area.x0 < x0)
            memset(row + (size_t)area.x0 * 4, 0, (size_t)(x0 - area.x0) * 4);
        put_pixels(b, row + (size_t)x0 * 4, (const uint8_t *)frame_row(f, y) + (size_t)(x0 - f->rx) * 4, x1 - x0);
        if (x1 < area.x1)
            memset(row + (size_t)x1 * 4, 0, (size_t)(area.x1 - x1) * 4);
    }
}

MEW_API int mew_surface_submit(const void *rgba, int width, int height, int stride, int flip_y)
{
    return mew_surface_submit_rect(rgba, 0, 0, width, height, stride, width, height, flip_y);
}

MEW_API void mew_surface_get_content(int *x, int *y, int *width, int *height)
{
    struct rect c = g.s.content;
    *x = c.x0;
    *y = c.y0;
    *width = rect_empty(c) ? 0 : c.x1 - c.x0;
    *height = rect_empty(c) ? 0 : c.y1 - c.y0;
}

MEW_API int mew_surface_submit_rect(const void *rgba, int rx, int ry, int rw, int rh, int stride, int width,
                                    int height, int flip_y)
{
    if (!g.display || !g.s.exists || !rgba || width <= 0 || height <= 0)
        return 0;
    if (rx < 0 || ry < 0 || rw <= 0 || rh <= 0 || rx + rw > width || ry + rh > height)
        return 0;
    if (stride < rw * 4)
        stride = rw * 4;
    if (!g.s.visible)
        return 0;
    if (width != g.s.width || height != g.s.height) {
        /* resize: the new size goes with the first buffer of it, in the same commit (on its own, the compositor stretches
           the old frame to it until that buffer comes) */
        g.s.width = width;
        g.s.height = height;
        /* a position that comes with the resize (e.g. growing upwards): applied with the first buffer of the new size,
           in the same commit, so the old frame never shows at the new position */
        int moved = 0;
        if (g.s.resize_pos_set) {
            g.s.resize_pos_set = 0;
            moved = g.s.x != g.s.resize_x || g.s.y != g.s.resize_y;
            g.s.x = g.s.resize_x;
            g.s.y = g.s.resize_y;
            if (moved && g.pointer_view && g.pointer_view->base)
                push_canvas_pointer(MEW_EV_POINTER_MOTION, (uint32_t)now_ms()); /* she moved under it */
        }
        for (int i = 0; i < MAX_OUTPUTS; i++) {
            struct view *v = &g.s.views[i];
            if (!v->used || !v->layer)
                continue;
            if (moved)
                v->margins_stale = 1;
            v->full_damage = 1;
            if (v->base)
                continue; /* (the canvas keeps its size) */
            if (v->configured && v->mapped) {
                v->size_stale = 1;
                continue;
            }
            /* nothing of it on screen yet: wait for the configure before attaching */
            zwlr_layer_surface_v1_set_size(v->layer, (uint32_t)width, (uint32_t)height);
            v->size_pending = 1;
            view_commit(v);
        }
        reconcile_views();
    }

    struct frame f = { (const uint8_t *)rgba, stride, rx, ry, rw, rh, flip_y };
    struct rect content = scan_frame(&f, width, height, g.s.input_mode == MEW_INPUT_ALPHA);
    g.s.content = content;

    int accepted = 0;
    for (int i = 0; i < MAX_OUTPUTS; i++) {
        struct view *v = &g.s.views[i];
        if (!v->used || !v->wl || !v->configured || v->size_pending)
            continue;
        /* nothing on screen and nothing to show: no commit at all */
        if (rect_empty(content) && rect_empty(v->shown) && !v->queued && v->mapped && !v->full_damage) {
            accepted = 1;
            continue;
        }
        struct shm_buffer *b = free_buffer(v, width, height);
        if (!b)
            continue;
        /* the buffer is right everywhere once what it held before and the new content are rewritten */
        copy_pixels(b, &f, rect_union(content, b->content));
        b->content = content;
        v->queued = b;
        /* the compositor has not shown the last frame yet: keep this one for the frame callback */
        if (!v->frame_cb)
            present(v, b);
        accepted = 1;
    }
    wl_display_flush(g.display);
    return accepted;
}

static void present(struct view *v, struct shm_buffer *b)
{
    if (!v->wl || !v->configured || b->busy)
        return;
    if (g.s.input_mode == MEW_INPUT_ALPHA) {
        if (g.s.have_mask && (v->sent_mode != MEW_INPUT_ALPHA ||
                              (v->sent_serial != g.s.mask_serial && now_ms() - v->region_ms >= REGION_MIN_INTERVAL_MS)))
            send_mask_region(v, b->width, b->height);
    } else {
        send_simple_region(v, g.s.input_mode);
    }
    /* once the surface is on screen it may take the keyboard (on demand: when clicked or hovered) */
    if (v->mapped && v->kb_mode != g.s.keyboard) {
        zwlr_layer_surface_v1_set_keyboard_interactivity(v->layer, keyboard_mode_supported(g.s.keyboard));
        v->kb_mode = g.s.keyboard;
    }
    /* a position that waited for this size (see mew_surface_set_position_on_resize): in this commit */
    int right_size = b->width == g.s.width && b->height == g.s.height;
    if (v->size_stale && right_size) {
        zwlr_layer_surface_v1_set_size(v->layer, (uint32_t)b->width, (uint32_t)b->height);
        v->size_stale = 0;
    }
    int moved = v->margins_stale && right_size;
    if (moved) {
        view_apply_margins(v);
        move_region(v);
        v->margins_stale = 0;
    }
    wl_surface_attach(v->wl, b->wl, 0, 0);
    /* only what changed: the new content and where the last frame had content (the compositor uploads the damage) */
    struct rect damage = rect_union(b->content, v->shown);
    if (v->full_damage || !v->mapped) {
        damage = (struct rect){ 0, 0, b->width, b->height };
        v->full_damage = 0;
    }
    if (!rect_empty(damage))
        wl_surface_damage_buffer(v->wl, damage.x0, damage.y0, damage.x1 - damage.x0, damage.y1 - damage.y0);
    v->shown = b->content;
    v->frame_cb = wl_surface_frame(v->wl);
    v->frame_cb_ms = now_ms();
    wl_callback_add_listener(v->frame_cb, &frame_listener, v);
    view_commit(v);
    if (moved && !v->base)
        track_position(v);
    b->busy = 1;
    v->queued = NULL;
    v->mapped = 1;
    v->blank = 0;
}

MEW_API int mew_surface_hit_test(int x, int y)
{
    if (!g.s.exists || x < 0 || y < 0 || x >= g.s.width || y >= g.s.height)
        return 0;
    switch (g.s.input_mode) {
    case MEW_INPUT_FULL:
        return 1;
    case MEW_INPUT_ALPHA: {
        if (!g.s.have_mask)
            return 0;
        int cell = g.s.mask_cell > 0 ? g.s.mask_cell : 1;
        int cx = x / cell, cy = y / cell;
        if (cx >= g.s.mask_w || cy >= g.s.mask_h)
            return 0;
        return g.s.cur_mask[(size_t)cy * (size_t)g.s.mask_w + (size_t)cx] != 0;
    }
    default:
        return 0;
    }
}

MEW_API int mew_surface_region_rects(void)
{
    int rects = 0;
    for (int i = 0; i < MAX_OUTPUTS; i++)
        if (g.s.views[i].used && g.s.views[i].region_rects > rects)
            rects = g.s.views[i].region_rects;
    return rects;
}

/* Number of layer surfaces currently showing the avatar (one per output it overlaps). */
MEW_API int mew_surface_view_count(void)
{
    int n = 0;
    for (int i = 0; i < MAX_OUTPUTS; i++)
        if (g.s.views[i].used)
            n++;
    return n;
}

/* ------------------------------------------------------------------ screencopy */

static int read_pixel(const struct shm_buffer *b, int x, int y, double *r, double *gr, double *bl)
{
    const uint8_t *row = (const uint8_t *)b->data + (size_t)y * (size_t)b->stride;
    uint32_t px;
    switch (b->format) {
    case WL_SHM_FORMAT_ARGB8888:
    case WL_SHM_FORMAT_XRGB8888:
        memcpy(&px, row + (size_t)x * 4, 4);
        *r = ((px >> 16) & 0xff) / 255.0; *gr = ((px >> 8) & 0xff) / 255.0; *bl = (px & 0xff) / 255.0;
        return 0;
    case WL_SHM_FORMAT_ABGR8888:
    case WL_SHM_FORMAT_XBGR8888:
        memcpy(&px, row + (size_t)x * 4, 4);
        *r = (px & 0xff) / 255.0; *gr = ((px >> 8) & 0xff) / 255.0; *bl = ((px >> 16) & 0xff) / 255.0;
        return 0;
    case WL_SHM_FORMAT_XRGB2101010:
    case WL_SHM_FORMAT_ARGB2101010:
        memcpy(&px, row + (size_t)x * 4, 4);
        *r = ((px >> 20) & 0x3ff) / 1023.0; *gr = ((px >> 10) & 0x3ff) / 1023.0; *bl = (px & 0x3ff) / 1023.0;
        return 0;
    case WL_SHM_FORMAT_XBGR2101010:
    case WL_SHM_FORMAT_ABGR2101010:
        memcpy(&px, row + (size_t)x * 4, 4);
        *r = (px & 0x3ff) / 1023.0; *gr = ((px >> 10) & 0x3ff) / 1023.0; *bl = ((px >> 20) & 0x3ff) / 1023.0;
        return 0;
    case WL_SHM_FORMAT_BGR888: /* R, G, B in memory */
        *r = row[x * 3] / 255.0; *gr = row[x * 3 + 1] / 255.0; *bl = row[x * 3 + 2] / 255.0;
        return 0;
    case WL_SHM_FORMAT_RGB888: /* B, G, R in memory */
        *r = row[x * 3 + 2] / 255.0; *gr = row[x * 3 + 1] / 255.0; *bl = row[x * 3] / 255.0;
        return 0;
    default:
        return -1;
    }
}

static int average_pixels(struct capture *c)
{
    struct shm_buffer *b = &c->buf;
    double r = 0, gr = 0, bl = 0;
    long count = 0;
    const int step = 2; /* every other pixel in each direction is plenty for an average */
    for (int y = 0; y < b->height; y += step) {
        for (int x = 0; x < b->width; x += step) {
            double pr, pg, pb;
            if (read_pixel(b, x, y, &pr, &pg, &pb) < 0)
                return -1;
            r += pr;
            gr += pg;
            bl += pb;
            count++;
        }
    }
    if (count == 0)
        return -1;
    c->rgb[0] = (float)(r / count);
    c->rgb[1] = (float)(gr / count);
    c->rgb[2] = (float)(bl / count);
    return 0;
}

/*
 * Where a bar begins that floats a little under the top of what was captured: the first row in the upper part where
 * the colour changes nearly all along it (the bar's ends may be rounded, and something may stand in front of it).
 * As a part of the height; 0 if there is no such row.
 */
static float top_edge(const struct capture *c)
{
    const struct shm_buffer *b = &c->buf;
    const int step = 4;
    if (b->width < 4 * b->height) /* no bar, or a turned monitor's, whose rows are columns here */
        return 0;
    for (int y = 2; y < b->height * 45 / 100; y++) {
        int row = c->y_invert ? b->height - 1 - y : y, above = c->y_invert ? row + 2 : row - 2;
        int changed = 0, count = 0;
        for (int x = 0; x < b->width; x += step, count++) {
            double r0, g0, b0, r1, g1, b1;
            if (read_pixel(b, x, above, &r0, &g0, &b0) < 0 || read_pixel(b, x, row, &r1, &g1, &b1) < 0)
                return 0;
            double dr = r1 - r0, dg = g1 - g0, db = b1 - b0;
            if ((dr < 0 ? -dr : dr) + (dg < 0 ? -dg : dg) + (db < 0 ? -db : db) > 0.08)
                changed++;
        }
        if (changed * 100 >= count * 80)
            return (float)y / b->height;
    }
    return 0;
}

static void capture_finish(struct capture *c, int ok)
{
    c->state = ok ? 1 : -1;
    if (c->frame) {
        zwlr_screencopy_frame_v1_destroy(c->frame);
        c->frame = NULL;
    }
    shm_buffer_free(&c->buf);
}

static void sc_buffer(void *data, struct zwlr_screencopy_frame_v1 *frame, uint32_t format, uint32_t w, uint32_t h,
                      uint32_t stride)
{
    struct capture *c = data;
    if (c->buf.wl || c->state != 0)
        return;
    if (shm_buffer_alloc(&c->buf, (int)w, (int)h, (int)stride, format) < 0) {
        capture_finish(c, 0);
        return;
    }
    c->buffer_ready = 1;
    /* before version 3 there is no buffer_done: copy right away */
    if (g.screencopy_version < 3)
        zwlr_screencopy_frame_v1_copy(frame, c->buf.wl);
}

static void sc_flags(void *data, struct zwlr_screencopy_frame_v1 *frame, uint32_t flags)
{
    (void)frame;
    struct capture *c = data;
    c->y_invert = (flags & ZWLR_SCREENCOPY_FRAME_V1_FLAGS_Y_INVERT) != 0;
}

static void sc_ready(void *data, struct zwlr_screencopy_frame_v1 *frame, uint32_t a, uint32_t b, uint32_t ns)
{
    (void)frame; (void)a; (void)b; (void)ns;
    struct capture *c = data;
    int ok = average_pixels(c) == 0;
    c->edge = ok ? top_edge(c) : 0;
    capture_finish(c, ok);
}

static void sc_failed(void *data, struct zwlr_screencopy_frame_v1 *frame)
{
    (void)frame;
    capture_finish(data, 0);
}

static void sc_damage(void *data, struct zwlr_screencopy_frame_v1 *frame, uint32_t x, uint32_t y, uint32_t w, uint32_t h)
{
    (void)data; (void)frame; (void)x; (void)y; (void)w; (void)h;
}

static void sc_linux_dmabuf(void *data, struct zwlr_screencopy_frame_v1 *frame, uint32_t format, uint32_t w, uint32_t h)
{
    (void)data; (void)frame; (void)format; (void)w; (void)h;
}

static void sc_buffer_done(void *data, struct zwlr_screencopy_frame_v1 *frame)
{
    struct capture *c = data;
    if (c->state != 0)
        return;
    if (!c->buffer_ready) {
        capture_finish(c, 0); /* only dmabuf offered */
        return;
    }
    zwlr_screencopy_frame_v1_copy(frame, c->buf.wl);
}

static const struct zwlr_screencopy_frame_v1_listener screencopy_listener = {
    .buffer = sc_buffer,
    .flags = sc_flags,
    .ready = sc_ready,
    .failed = sc_failed,
    .damage = sc_damage,
    .linux_dmabuf = sc_linux_dmabuf,
    .buffer_done = sc_buffer_done,
};

MEW_API int mew_screencopy_request(int x, int y, int width, int height)
{
    if (!g.display || !g.screencopy || width <= 0 || height <= 0)
        return 0;
    /* Hyprland ends the connection with a protocol error when a capture names a monitor that has gone away:
     * take in a removal that has already arrived before choosing the output (mew_dispatch reports errors) */
    if (read_events() < 0)
        return 0;
    struct output *o = output_at(x + width / 2, y + height / 2);
    if (!o)
        return 0;
    int ox, oy, ow, oh;
    output_logical(o, &ox, &oy, &ow, &oh);
    /* clamp to the output */
    int x0 = x - ox, y0 = y - oy, x1 = x0 + width, y1 = y0 + height;
    if (x0 < 0) x0 = 0;
    if (y0 < 0) y0 = 0;
    if (x1 > ow) x1 = ow;
    if (y1 > oh) y1 = oh;
    if (x1 <= x0 || y1 <= y0)
        return 0;

    struct capture *c = NULL;
    for (int i = 0; i < MAX_CAPTURES; i++) {
        if (g.captures[i].id == 0) {
            c = &g.captures[i];
            break;
        }
    }
    if (!c) {
        /* recycle the oldest finished slot */
        for (int i = 0; i < MAX_CAPTURES; i++) {
            if (g.captures[i].state != 0) {
                c = &g.captures[i];
                capture_free(c);
                break;
            }
        }
    }
    if (!c)
        return 0;
    memset(c, 0, sizeof *c);
    c->id = g.next_capture_id++;
    if (g.next_capture_id <= 0)
        g.next_capture_id = 1;
    c->frame = zwlr_screencopy_manager_v1_capture_output_region(g.screencopy, 0, o->wl, x0, y0, x1 - x0, y1 - y0);
    zwlr_screencopy_frame_v1_add_listener(c->frame, &screencopy_listener, c);
    wl_display_flush(g.display);
    return c->id;
}

MEW_API int mew_screencopy_poll(int id, float *rgb)
{
    return mew_screencopy_poll_edge(id, rgb, NULL);
}

MEW_API int mew_screencopy_poll_edge(int id, float *rgb, float *edge)
{
    for (int i = 0; i < MAX_CAPTURES; i++) {
        struct capture *c = &g.captures[i];
        if (c->id != id)
            continue;
        if (c->state == 0)
            return 0;
        int result = c->state;
        if (result == 1 && rgb) {
            rgb[0] = c->rgb[0];
            rgb[1] = c->rgb[1];
            rgb[2] = c->rgb[2];
        }
        if (result == 1 && edge)
            *edge = c->edge;
        capture_free(c); /* results are handed out once */
        return result;
    }
    return -1;
}
