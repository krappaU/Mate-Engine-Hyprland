/*
 * libMEPreload.so: a workaround for a crash in Unity's own Wayland backend, preloaded by launch.sh in native
 * Wayland mode.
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

API void *dlsym(void *handle, const char *symbol)
{
    if (!real_dlsym)
        init();
    if (handle != RTLD_NEXT && handle != RTLD_DEFAULT && strcmp(symbol, "wl_proxy_add_listener") == 0)
        return lookup_add_listener(handle, __builtin_return_address(0));
    /* a tail call: glibc takes the caller from its return address, which must stay the original one */
    __attribute__((musttail)) return real_dlsym(handle, symbol);
}
