/*
 * libMEPreload.so: two changes to Unity's own Wayland backend, preloaded by launch.sh.
 *
 * 1. Monitors that come back.
 *
 * The player (UnityPlayer.so, an SDL-based backend) frees a monitor's record when its wl_output global is
 * removed but leaves the record in its list of outputs. The next wl_output that appears walks that list into
 * freed memory and the player segfaults in wl_display_dispatch_queue_pending. Monitors that drop off
 * DisplayPort in deep sleep and come back when they wake do exactly that.
 *
 * The fix hides the removal of wl_output globals from the player's wl_registry listener, so the record is never
 * freed. The old wl_output stays bound and inert (the compositor sends it nothing more); a monitor that comes
 * back is a new global and is added as usual. Unity's own list of displays keeps the old entries until it
 * restarts; the app takes monitors from Hyprland and the presenter, not from Unity.
 *
 * Unity loads libwayland-client with dlopen and looks its functions up with dlsym, so an ordinary interposed
 * wl_proxy_add_listener is never called: the hook is on dlsym. Only the player's own lookup of
 * wl_proxy_add_listener is answered with the wrapper; every other dlsym call is passed on as a tail call, so
 * glibc still sees the original caller (RTLD_NEXT lookups depend on it).
 *
 * 2. No window (MATEENGINE_WINDOWLESS=1, Vulkan only).
 *
 * The app shows Unity's frames on a surface of its own; Unity's window only has to exist. Hyprland can keep it in a
 * hidden workspace, other desktops have no such place. A Wayland window shows only once something is drawn into it, so
 * the player gets a Vulkan surface without a window (VK_EXT_headless_surface) in place of its window's: it renders and
 * presents as always, and its window never appears. Where the driver can't do that, the player gets its window's surface.
 * An empty window would still have a button in some taskbars (Plasma's, Cinnamon's), so there is none at all: launch.sh
 * has the player make its window with libdecor, and its lookups of libdecor's functions are answered with stand-ins that
 * tell it the window is there.
 * mepreload_windowless() tells the app which of them it was.
 *
 * MATEENGINE_PRELOAD_DEBUG=1 logs what it does to stderr.
 */
#define _GNU_SOURCE
#include <dlfcn.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define API __attribute__((visibility("default")))

struct wl_proxy;
typedef void (*wl_func)(void);

/* the layout of struct wl_registry_listener */
struct registry_listener {
    void (*global)(void *data, struct wl_proxy *registry, uint32_t name, const char *interface, uint32_t version);
    void (*global_remove)(void *data, struct wl_proxy *registry, uint32_t name);
};

#define MAX_REGISTRIES 8
#define MAX_OUTPUTS 64

struct registry {
    struct wl_proxy *proxy;
    const struct registry_listener *listener;
    uint32_t outputs[MAX_OUTPUTS]; /* registry names of the wl_output globals it was told about */
    int output_count;
};

static void *(*real_dlsym)(void *, const char *);
static int (*real_add_listener)(struct wl_proxy *, wl_func *, void *);
static const char *(*real_get_class)(struct wl_proxy *);
static struct registry registries[MAX_REGISTRIES];
static int debug;

#define LOG(...) do { if (debug) { fprintf(stderr, "[MEPreload] " __VA_ARGS__); fputc('\n', stderr); } } while (0)

__attribute__((constructor)) static void init(void)
{
    const char *d = getenv("MATEENGINE_PRELOAD_DEBUG");
    debug = d && *d && strcmp(d, "0") != 0;
    /* glibc 2.34 moved dlsym into libc; older ones only have the 2.2.5 version */
    real_dlsym = (void *(*)(void *, const char *))dlvsym(RTLD_NEXT, "dlsym", "GLIBC_2.34");
    if (!real_dlsym)
        real_dlsym = (void *(*)(void *, const char *))dlvsym(RTLD_NEXT, "dlsym", "GLIBC_2.2.5");
    if (!real_dlsym)
        fprintf(stderr, "[MEPreload] cannot find dlsym; the program will not run\n");
}

static struct registry *registry_for(struct wl_proxy *proxy)
{
    for (int i = 0; i < MAX_REGISTRIES; i++)
        if (registries[i].proxy == proxy)
            return &registries[i];
    return NULL;
}

static void hook_global(void *data, struct wl_proxy *proxy, uint32_t name, const char *interface, uint32_t version)
{
    struct registry *r = registry_for(proxy);
    if (!r)
        return;
    if (interface && strcmp(interface, "wl_output") == 0 && r->output_count < MAX_OUTPUTS)
        r->outputs[r->output_count++] = name;
    if (r->listener->global)
        r->listener->global(data, proxy, name, interface, version);
}

static void hook_global_remove(void *data, struct wl_proxy *proxy, uint32_t name)
{
    struct registry *r = registry_for(proxy);
    if (!r)
        return;
    for (int i = 0; i < r->output_count; i++) {
        if (r->outputs[i] == name) {
            r->outputs[i] = r->outputs[--r->output_count];
            LOG("hid the removal of monitor %u from Unity", name);
            return;
        }
    }
    if (r->listener->global_remove)
        r->listener->global_remove(data, proxy, name);
}

static const struct registry_listener hook_listener = {
    .global = hook_global,
    .global_remove = hook_global_remove,
};

/* handed to the player in place of libwayland-client's wl_proxy_add_listener */
static int hook_add_listener(struct wl_proxy *proxy, wl_func *implementation, void *data)
{
    const char *cls = proxy ? real_get_class(proxy) : NULL;
    if (!cls || strcmp(cls, "wl_registry") != 0 || !implementation)
        return real_add_listener(proxy, implementation, data);

    struct registry *r = registry_for(proxy);
    for (int i = 0; !r && i < MAX_REGISTRIES; i++)
        if (!registries[i].proxy)
            r = &registries[i];
    if (!r) {
        LOG("too many registries; not hiding monitor removals");
        return real_add_listener(proxy, implementation, data);
    }
    /* a registry made at the address of a destroyed one starts over */
    memset(r, 0, sizeof *r);
    int result = real_add_listener(proxy, (wl_func *)&hook_listener, data);
    if (result == 0) {
        r->proxy = proxy;
        r->listener = (const struct registry_listener *)implementation;
        LOG("watching Unity's wl_registry %p", (void *)proxy);
    }
    return result;
}

static int from_unity_player(const void *address)
{
    Dl_info info;
    if (!dladdr(address, &info) || !info.dli_fname)
        return 0;
    const char *base = strrchr(info.dli_fname, '/');
    base = base ? base + 1 : info.dli_fname;
    return strcmp(base, "UnityPlayer.so") == 0;
}

__attribute__((noinline)) static void *lookup_add_listener(void *handle, const void *caller)
{
    void *p = real_dlsym(handle, "wl_proxy_add_listener");
    if (!p || !from_unity_player(caller))
        return p;
    void *get_class = real_dlsym(handle, "wl_proxy_get_class");
    if (!get_class)
        return p;
    real_add_listener = (int (*)(struct wl_proxy *, wl_func *, void *))p;
    real_get_class = (const char *(*)(struct wl_proxy *))get_class;
    LOG("Unity looked up wl_proxy_add_listener");
    return (void *)hook_add_listener;
}

/* --- no window: Unity's Vulkan calls, by hand (no build dependency on the Vulkan headers) --- */

typedef int32_t vk_result;
#define VK_STRUCTURE_TYPE_HEADLESS_SURFACE_CREATE_INFO_EXT 1000256000

struct vk_instance_create_info { /* VkInstanceCreateInfo */
    int32_t type;
    const void *next;
    uint32_t flags;
    const void *application;
    uint32_t layer_count;
    const char *const *layers;
    uint32_t extension_count;
    const char *const *extensions;
};

struct vk_headless_create_info { /* VkHeadlessSurfaceCreateInfoEXT */
    int32_t type;
    const void *next;
    uint32_t flags;
};

struct vk_surface_format { /* VkSurfaceFormatKHR */
    int32_t format;
    int32_t color_space;
};

typedef wl_func (*vk_get_proc)(void *instance, const char *name);
typedef vk_result (*vk_create_instance)(const struct vk_instance_create_info *, const void *, void **);
typedef vk_result (*vk_create_surface)(void *instance, const void *info, const void *allocator, uint64_t *surface);
typedef vk_result (*vk_surface_formats)(void *device, uint64_t surface, uint32_t *count, struct vk_surface_format *formats);

static vk_get_proc real_get_proc;
static vk_create_instance real_create_instance;
static vk_create_surface real_create_wayland_surface;
static vk_surface_formats real_surface_formats;
static void *headless_instance; /* the last instance made with VK_EXT_headless_surface */
static int windowless;

API int mepreload_windowless(void)
{
    return windowless;
}

static vk_result hook_create_instance(const struct vk_instance_create_info *info, const void *allocator, void **instance)
{
    uint32_t n = info->extension_count;
    const char **names = malloc((n + 1) * sizeof *names);
    if (names) {
        struct vk_instance_create_info with = *info;
        if (n)
            memcpy(names, info->extensions, n * sizeof *names);
        names[n] = "VK_EXT_headless_surface";
        with.extensions = names;
        with.extension_count = n + 1;
        vk_result result = real_create_instance(&with, allocator, instance);
        free(names);
        if (result == 0) {
            headless_instance = *instance;
            return result;
        }
        LOG("no instance with VK_EXT_headless_surface (%d): try MATEENGINE_WINDOWLESS=0", result);
    }
    return real_create_instance(info, allocator, instance);
}

static vk_result hook_create_surface(void *instance, const void *info, const void *allocator, uint64_t *surface)
{
    if (instance == headless_instance) {
        vk_create_surface create = (vk_create_surface)real_get_proc(instance, "vkCreateHeadlessSurfaceEXT");
        struct vk_headless_create_info headless = { .type = VK_STRUCTURE_TYPE_HEADLESS_SURFACE_CREATE_INFO_EXT };
        vk_result result = create ? create(instance, &headless, allocator, surface) : -1;
        if (result == 0) {
            windowless = 1;
            LOG("Unity renders without a window");
            return result;
        }
        LOG("cannot make a surface without a window (%d): try MATEENGINE_WINDOWLESS=0", result);
    }
    windowless = 0;
    return real_create_wayland_surface(instance, info, allocator, surface);
}

/*
 * Mesa before 25.3 or so has no sRGB formats for a surface without a window (Ubuntu 24.04 and Mint 22 have 25.2). The
 * player only takes those, and without one makes a swapchain without a format: she'd be invisible. The images are the
 * same ones, only read and written another way, so it is told about the sRGB twins of the formats there are, and the
 * driver makes the swapchain.
 */
static vk_result hook_surface_formats(void *device, uint64_t surface, uint32_t *count, struct vk_surface_format *formats)
{
    enum { MOST = 64, INCOMPLETE = 5 };
    static const int32_t twins[][2] = { { 37, 43 } /* R8G8B8A8_UNORM, _SRGB */, { 44, 50 } /* B8G8R8A8 */ };
    struct vk_surface_format all[MOST + 2];
    uint32_t n = MOST;
    if (!windowless)
        return real_surface_formats(device, surface, count, formats);
    vk_result result = real_surface_formats(device, surface, &n, all);
    if (result != 0)
        return real_surface_formats(device, surface, count, formats);
    uint32_t had = n;
    for (int t = 0; t < 2; t++) {
        const struct vk_surface_format *plain = NULL;
        int there = 0;
        for (uint32_t i = 0; i < had; i++) {
            if (all[i].format == twins[t][0] && !plain)
                plain = &all[i];
            there |= all[i].format == twins[t][1];
        }
        if (plain && !there)
            all[n++] = (struct vk_surface_format){ .format = twins[t][1], .color_space = plain->color_space };
    }
    if (n > had)
        LOG("no sRGB formats without a window: added %u", n - had);
    if (!formats) {
        *count = n;
        return 0;
    }
    if (*count < n)
        n = *count, result = INCOMPLETE;
    memcpy(formats, all, n * sizeof *all);
    *count = n;
    return result;
}

/* handed to the player in place of the Vulkan loader's vkGetInstanceProcAddr */
static wl_func hook_get_proc(void *instance, const char *name)
{
    wl_func f = real_get_proc(instance, name);
    if (!f || !name)
        return f;
    if (strcmp(name, "vkGetInstanceProcAddr") == 0)
        return (wl_func)hook_get_proc;
    if (strcmp(name, "vkCreateInstance") == 0) {
        real_create_instance = (vk_create_instance)f;
        return (wl_func)hook_create_instance;
    }
    if (strcmp(name, "vkCreateWaylandSurfaceKHR") == 0) {
        real_create_wayland_surface = (vk_create_surface)f;
        return (wl_func)hook_create_surface;
    }
    if (strcmp(name, "vkGetPhysicalDeviceSurfaceFormatsKHR") == 0) {
        real_surface_formats = (vk_surface_formats)f;
        return (wl_func)hook_surface_formats;
    }
    return f;
}

/* --- no window: libdecor's functions, as the player uses them --- */

struct frame_interface { /* struct libdecor_frame_interface */
    void (*configure)(void *frame, void *configuration, void *user_data);
    void (*close)(void *frame, void *user_data);
    void (*commit)(void *frame, void *user_data);
    void (*dismiss_popup)(void *frame, const char *seat, void *user_data);
};

struct frame {
    const struct frame_interface *interface;
    void *user_data;
};

static char some_object; /* the context, the configurations and states: only ever handed back to these functions */

static void *decor_new(void *display, void *interface)
{
    (void)display; (void)interface;
    return &some_object;
}

static void *decor_decorate(void *context, void *surface, const struct frame_interface *interface, void *user_data)
{
    (void)context; (void)surface;
    struct frame *f = calloc(1, sizeof *f);
    if (f) {
        f->interface = interface;
        f->user_data = user_data;
    }
    return f;
}

/* the player waits for its window's first configure event: here it is, with the size left to the player */
static void decor_map(struct frame *f)
{
    LOG("Unity's window is not made");
    f->interface->configure(f, &some_object, f->user_data);
}

static void decor_unref(struct frame *f) { free(f); }
static void *decor_state_new(int width, int height) { (void)width; (void)height; return &some_object; }
static void decor_nothing(void) { }       /* any function without a result */
static void *decor_null(void) { return NULL; } /* no such object */
static _Bool decor_no(void) { return 0; }
static _Bool decor_yes(void) { return 1; }

static const struct { const char *name; void *function; } decor[] = {
    { "libdecor_new", (void *)decor_new },
    { "libdecor_decorate", (void *)decor_decorate },
    { "libdecor_frame_map", (void *)decor_map },
    { "libdecor_frame_unref", (void *)decor_unref },
    { "libdecor_state_new", (void *)decor_state_new },
    { "libdecor_dispatch", (void *)decor_no }, /* (0 events) */
    { "libdecor_configuration_get_content_size", (void *)decor_no },
    { "libdecor_configuration_get_window_state", (void *)decor_no },
    { "libdecor_frame_get_xdg_surface", (void *)decor_null },
    { "libdecor_frame_get_xdg_toplevel", (void *)decor_null },
    { "libdecor_frame_has_capability", (void *)decor_yes },
    { "libdecor_frame_is_floating", (void *)decor_yes },
    { "libdecor_frame_is_visible", (void *)decor_yes },
};

struct vk_extension { /* VkExtensionProperties */
    char name[256];
    uint32_t version;
};

/* the loader lists what any driver has: see whether it works, there is no way back once the player has no window */
static int try_headless(void *vulkan)
{
    vk_get_proc get = (vk_get_proc)real_dlsym(vulkan, "vkGetInstanceProcAddr");
    vk_create_instance create = get ? (vk_create_instance)get(NULL, "vkCreateInstance") : NULL;
    if (!create)
        return 0;
    const char *names[] = { "VK_KHR_surface", "VK_EXT_headless_surface" };
    struct vk_instance_create_info info = { .type = 1 /* VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO */, .extension_count = 2, .extensions = names };
    void *instance = NULL;
    if (create(&info, NULL, &instance) != 0)
        return 0;
    vk_create_surface make = (vk_create_surface)get(instance, "vkCreateHeadlessSurfaceEXT");
    void (*destroy_surface)(void *, uint64_t, const void *) = (void (*)(void *, uint64_t, const void *))get(instance, "vkDestroySurfaceKHR");
    void (*destroy)(void *, const void *) = (void (*)(void *, const void *))get(instance, "vkDestroyInstance");
    struct vk_headless_create_info headless = { .type = VK_STRUCTURE_TYPE_HEADLESS_SURFACE_CREATE_INFO_EXT };
    uint64_t surface = 0;
    int works = make && make(instance, &headless, NULL, &surface) == 0;
    if (works && destroy_surface)
        destroy_surface(instance, surface, NULL);
    if (destroy)
        destroy(instance, NULL);
    return works;
}

/* asked before there is a Vulkan instance: without this extension the player needs its window */
static int can_be_windowless(void)
{
    static int known; /* 1 yes, -1 no */
    if (known)
        return known > 0;
    known = -1;
    const char *on = getenv("MATEENGINE_WINDOWLESS");
    if (!on || strcmp(on, "1") != 0)
        return 0;
    void *vulkan = dlopen("libvulkan.so.1", RTLD_NOW | RTLD_LOCAL);
    vk_result (*list)(const char *, uint32_t *, struct vk_extension *) = vulkan
        ? (vk_result (*)(const char *, uint32_t *, struct vk_extension *))real_dlsym(vulkan, "vkEnumerateInstanceExtensionProperties")
        : NULL;
    uint32_t n = 0;
    if (list && list(NULL, &n, NULL) == 0 && n) {
        struct vk_extension *e = calloc(n, sizeof *e);
        if (e && list(NULL, &n, e) >= 0)
            for (uint32_t i = 0; i < n; i++)
                if (strcmp(e[i].name, "VK_EXT_headless_surface") == 0)
                    known = 1;
        free(e);
    }
    if (known > 0 && !try_headless(vulkan))
        known = -1;
    if (known < 0)
        LOG("no VK_EXT_headless_surface: Unity gets its window");
    return known > 0;
}

__attribute__((noinline)) static void *lookup_decor(void *handle, const char *symbol, const void *caller)
{
    void *p = real_dlsym(handle, symbol);
    if (!p || !from_unity_player(caller) || !can_be_windowless())
        return p;
    for (size_t i = 0; i < sizeof decor / sizeof *decor; i++)
        if (strcmp(symbol, decor[i].name) == 0)
            return decor[i].function;
    return (void *)decor_nothing;
}

__attribute__((noinline)) static void *lookup_get_proc(void *handle, const void *caller)
{
    void *p = real_dlsym(handle, "vkGetInstanceProcAddr");
    if (!p || !from_unity_player(caller) || !can_be_windowless())
        return p;
    real_get_proc = (vk_get_proc)p;
    return (void *)hook_get_proc;
}

API void *dlsym(void *handle, const char *symbol)
{
    if (!real_dlsym)
        init();
    if (handle != RTLD_NEXT && handle != RTLD_DEFAULT && strcmp(symbol, "wl_proxy_add_listener") == 0)
        return lookup_add_listener(handle, __builtin_return_address(0));
    if (handle != RTLD_NEXT && handle != RTLD_DEFAULT && strcmp(symbol, "vkGetInstanceProcAddr") == 0)
        return lookup_get_proc(handle, __builtin_return_address(0));
    if (handle != RTLD_NEXT && handle != RTLD_DEFAULT && strncmp(symbol, "libdecor_", 9) == 0)
        return lookup_decor(handle, symbol, __builtin_return_address(0));
    /* a tail call: glibc takes the caller from its return address, which must stay the original one */
    __attribute__((musttail)) return real_dlsym(handle, symbol);
}
