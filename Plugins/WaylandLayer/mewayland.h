/*
 * MEWayland - native Wayland presenter for Mate Engine.
 *
 * Opens its own connection to the compositor, owns a wlr-layer-shell surface,
 * shows RGBA frames handed over by Unity through wl_shm, derives the input
 * region from the frame's alpha channel and forwards pointer/keyboard input.
 * It also offers wlr-screencopy region averages for the desktop ambient probe.
 *
 * Every function must be called from the same thread (Unity's main thread).
 * Nothing blocks except mew_init(), which does the initial roundtrips.
 */
#ifndef MEWAYLAND_H
#define MEWAYLAND_H

#ifdef __cplusplus
extern "C" {
#endif

#define MEW_API __attribute__((visibility("default")))

/* layers, same values as zwlr_layer_shell_v1.layer */
enum {
    MEW_LAYER_BACKGROUND = 0,
    MEW_LAYER_BOTTOM = 1,
    MEW_LAYER_TOP = 2,
    MEW_LAYER_OVERLAY = 3,
};

/* keyboard interactivity, same values as zwlr_layer_surface_v1.keyboard_interactivity */
enum {
    MEW_KEYBOARD_NONE = 0,
    MEW_KEYBOARD_EXCLUSIVE = 1,
    MEW_KEYBOARD_ON_DEMAND = 2,
};

/* how the input region is chosen */
enum {
    MEW_INPUT_ALPHA = 0, /* pixels with alpha >= threshold */
    MEW_INPUT_FULL = 1,  /* the whole surface */
    MEW_INPUT_NONE = 2,  /* click-through everywhere */
};

enum {
    MEW_EV_POINTER_ENTER = 1,   /* x, y: surface coordinates */
    MEW_EV_POINTER_LEAVE = 2,
    MEW_EV_POINTER_MOTION = 3,  /* x, y */
    MEW_EV_POINTER_BUTTON = 4,  /* code: 0 left, 1 right, 2 middle, 3 back, 4 forward; state: 1 pressed */
    MEW_EV_POINTER_AXIS = 5,    /* code: 0 vertical, 1 horizontal; x: continuous value (positive: down/right);
                                   state: wheel steps in 1/120 units (120 per notch), 0 for touchpads */
    MEW_EV_KEY = 6,             /* code: evdev key code; state: 1 pressed, 2 repeat, 0 released */
    MEW_EV_TEXT = 7,            /* code: unicode code point produced by a key press or repeat */
    MEW_EV_MODIFIERS = 8,       /* state: MEW_MOD_* mask */
    MEW_EV_KEYBOARD_ENTER = 9,
    MEW_EV_KEYBOARD_LEAVE = 10,
    MEW_EV_SURFACE_CLOSED = 11, /* the compositor closed the surface (it is recreated on the next frame) */
    MEW_EV_OUTPUTS_CHANGED = 12,
    MEW_EV_SURFACE_CONFIGURED = 13, /* x, y: configured size */
};

enum {
    MEW_MOD_SHIFT = 1,
    MEW_MOD_CTRL = 2,
    MEW_MOD_ALT = 4,
    MEW_MOD_SUPER = 8,
    MEW_MOD_CAPS = 16,
};

typedef struct {
    int type;
    int code;
    int state;
    float x;          /* surface coordinates (pointer events), or event specific */
    float y;
    float gx;         /* pointer enter/motion: global layout coordinates */
    float gy;
    unsigned int time;
} mew_event;

typedef struct {
    int x, y, width, height; /* logical, global layout coordinates */
    int scale;
    int refresh_mhz;
    char name[64];
} mew_output_info;

/* Connects and binds globals. Returns 0, or a negative MEW_ERR_* value. */
enum {
    MEW_ERR_NO_DISPLAY = -1,
    MEW_ERR_NO_COMPOSITOR = -2,
    MEW_ERR_NO_SHM = -3,
    MEW_ERR_NO_LAYER_SHELL = -4,
    MEW_ERR_NO_OUTPUT = -5,
};
MEW_API int mew_init(const char *layer_namespace);
MEW_API void mew_shutdown(void);
/* Reads and dispatches pending events without blocking. Returns 0, or -1 if the connection is gone. */
MEW_API int mew_dispatch(void);
MEW_API const char *mew_last_error(void);

MEW_API int mew_get_outputs(mew_output_info *outputs, int max);
/* How her surface is put where she is. Set it before creating the surface. */
enum {
    /* a layer surface on each output she is on, moved by its margins (Hyprland) */
    MEW_PLACE_PER_OUTPUT = 0,
    /* one layer surface, moved by its margins, for compositors that show it outside of its own output too (KWin, Muffin) */
    MEW_PLACE_ONE = 1,
    /* a see-through layer surface over each output she is on, which stays put, and she on a subsurface of it. For all
       others: while a button is held, some tell the pointer's position relative to where a surface was when it was
       pressed (Smithay: niri, COSMIC) or was a while ago (Wayfire), which can't be told from here if it moves. */
    MEW_PLACE_CANVAS = 2,
};
MEW_API void mew_set_placement(int placement);
MEW_API int mew_has_screencopy(void);
MEW_API int mew_has_cursor_shape(void);

/* Creates the layer surface at (x, y) in global layout coordinates. Returns 0 on success. */
MEW_API int mew_surface_create(int layer, int x, int y, int width, int height);
MEW_API void mew_surface_destroy(void);
MEW_API int mew_surface_exists(void);
/* Moves the surface; switches output when its center crosses onto another one. */
MEW_API void mew_surface_set_position(int x, int y);
/* The position to take with the resize to width x height (the next frame of another size): it is applied in the same
   commit as the first buffer of the new size, so growing upwards doesn't show the old frame at the new position.
   Positions set before that resize arrives replace it. Already at that size: an ordinary move. */
MEW_API void mew_surface_set_position_on_resize(int x, int y, int width, int height);
MEW_API void mew_surface_get_position(int *x, int *y);
MEW_API void mew_surface_get_size(int *width, int *height);
MEW_API void mew_surface_set_layer(int layer);
MEW_API int mew_surface_get_layer(void);
MEW_API void mew_surface_set_keyboard(int mode);
/* Hidden surfaces are unmapped; they keep their state and come back on the next frame after showing. */
MEW_API void mew_surface_set_visible(int visible);
MEW_API void mew_surface_set_input_mode(int mode);
MEW_API void mew_surface_set_alpha_threshold(int threshold);
/* Input region granularity in pixels (1 = exact). */
MEW_API void mew_surface_set_input_cell(int cell);
/* wp_cursor_shape_device_v1 shape; 0 hides the cursor. */
MEW_API void mew_surface_set_cursor(int shape);
/* Name of the output the surface is on, or "" when there is none. */
MEW_API int mew_surface_get_output(char *name, int len);
/*
 * Hands over a frame: tightly packed or strided RGBA8 rows, top row first unless flip_y.
 * Returns 1 when accepted (shown now, or on the next frame callback), 0 when dropped
 * (hidden, not configured yet, resizing or no free buffer).
 */
MEW_API int mew_surface_submit(const void *rgba, int width, int height, int stride, int flip_y);

/*
 * Like mew_surface_submit, with only part of the frame: rows of rw pixels (stride bytes apart) for the rectangle
 * (rx, ry, rw, rh) of a width x height frame, in surface coordinates (top-left origin); rows bottom-up with flip_y.
 * Everything outside the rectangle is transparent.
 */
MEW_API int mew_surface_submit_rect(const void *rgba, int rx, int ry, int rw, int rh, int stride, int width,
                                    int height, int flip_y);

/* Bounding box of the non-transparent pixels of the last submitted frame (width 0 when it was all transparent). */
MEW_API void mew_surface_get_content(int *x, int *y, int *width, int *height);
/* Whether (x, y) in surface coordinates is inside the current input region. */
MEW_API int mew_surface_hit_test(int x, int y);
/* Number of rectangles in the last input region that was sent. */
MEW_API int mew_surface_region_rects(void);
/* Number of layer surfaces showing the avatar: one per output it overlaps. */
MEW_API int mew_surface_view_count(void);

MEW_API int mew_poll_events(mew_event *events, int max);

/* Clipboard, through the layer surface's keyboard focus (Unity's own window never has it).
 * Copies the clipboard's text (UTF-8, NUL-terminated, cut at len - 1 bytes) into buf; returns its length, 0 if the
 * clipboard holds no text, -1 on error. Waits up to a second for the clipboard's owner. */
MEW_API int mew_clipboard_get(char *buf, int len);
/* Offers utf8 as the clipboard's content (needs a recent key or button press on the surface). 0 on success. */
MEW_API int mew_clipboard_set(const char *utf8);

/* Starts an asynchronous capture of a region (global layout coordinates, one output).
 * Returns an id > 0, or <= 0 if screencopy is unavailable or the region is not on an output. */
MEW_API int mew_screencopy_request(int x, int y, int width, int height);
/* 1: done and rgb[0..2] filled with the average colour (0..1); 0: pending; -1: failed or unknown id. */
MEW_API int mew_screencopy_poll(int id, float *rgb);
/* The same, and for a captured bar: where it begins if it floats a little under the top of the region (a part of the
 * region's height; 0: it doesn't, or that can't be told). */
MEW_API int mew_screencopy_poll_edge(int id, float *rgb, float *edge);

#ifdef __cplusplus
}
#endif

#endif
