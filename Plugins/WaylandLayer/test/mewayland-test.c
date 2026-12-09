/*
 * Standalone test for libMEWayland: shows a dummy RGBA frame (a moving opaque
 * ellipse on a transparent background, plus a faint halo below the alpha
 * threshold) and prints the input events it receives.
 *
 *   mewayland-test [--output NAME] [--x X --y Y] [--size W H] [--layer N]
 *                  [--seconds S] [--move] [--hide-at S] [--layer-at S N]
 *                  [--keyboard N] [--input-mode N] [--screencopy X Y W H]
 *                  [--flip]
 */
#define _POSIX_C_SOURCE 200809L
#include "mewayland.h"

#include <limits.h>
#include <math.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

static double now_s(void)
{
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return ts.tv_sec + ts.tv_nsec / 1e9;
}

static void sleep_ms(int ms)
{
    struct timespec ts = { ms / 1000, (long)(ms % 1000) * 1000000L };
    nanosleep(&ts, NULL);
}

static const char *event_name(int type)
{
    switch (type) {
    case MEW_EV_POINTER_ENTER: return "pointer-enter";
    case MEW_EV_POINTER_LEAVE: return "pointer-leave";
    case MEW_EV_POINTER_MOTION: return "pointer-motion";
    case MEW_EV_POINTER_BUTTON: return "pointer-button";
    case MEW_EV_POINTER_AXIS: return "pointer-axis";
    case MEW_EV_KEY: return "key";
    case MEW_EV_TEXT: return "text";
    case MEW_EV_MODIFIERS: return "modifiers";
    case MEW_EV_KEYBOARD_ENTER: return "keyboard-enter";
    case MEW_EV_KEYBOARD_LEAVE: return "keyboard-leave";
    case MEW_EV_SURFACE_CLOSED: return "surface-closed";
    case MEW_EV_OUTPUTS_CHANGED: return "outputs-changed";
    case MEW_EV_SURFACE_CONFIGURED: return "surface-configured";
    default: return "?";
    }
}

/* RGBA, top row first (or bottom row first with flip, like a GL readback) */
static void draw(uint8_t *px, int w, int h, double t, int flip)
{
    double cx = w * (0.5 + 0.15 * sin(t * 1.3));
    double cy = h * 0.55;
    double rx = w * 0.22, ry = h * 0.35;
    for (int y = 0; y < h; y++) {
        uint8_t *row = px + (size_t)(flip ? h - 1 - y : y) * (size_t)w * 4;
        for (int x = 0; x < w; x++) {
            double dx = (x - cx) / rx, dy = (y - cy) / ry;
            double d = dx * dx + dy * dy;
            uint8_t *p = row + (size_t)x * 4;
            if (d <= 1.0) {
                /* opaque body with a vertical gradient */
                p[0] = (uint8_t)(220 - 120 * y / h);
                p[1] = 90;
                p[2] = (uint8_t)(120 + 120 * y / h);
                p[3] = 255;
            } else if (d <= 1.4) {
                /* faint premultiplied halo below the default threshold of 8 */
                p[0] = p[1] = p[2] = 3;
                p[3] = 5;
            } else {
                p[0] = p[1] = p[2] = p[3] = 0;
            }
        }
    }
    /* a small opaque "menu" box in the top-left corner */
    for (int y = 10; y < 60 && y < h; y++) {
        uint8_t *row = px + (size_t)(flip ? h - 1 - y : y) * (size_t)w * 4;
        for (int x = 10; x < 110 && x < w; x++) {
            uint8_t *p = row + (size_t)x * 4;
            p[0] = 240; p[1] = 240; p[2] = 240; p[3] = 255;
        }
    }
}

int main(int argc, char **argv)
{
    const char *output = NULL;
    int x = INT_MIN, y = INT_MIN, w = 400, h = 600, layer = MEW_LAYER_OVERLAY, keyboard = 0, input_mode = 0, move = 0, flip = 0;
    double seconds = 5, hide_at = -1, layer_at = -1, keyboard_at = -1;
    int keyboard_to = 0, keyboard_changed = 0;
    int layer_to = MEW_LAYER_BOTTOM;
    int sc[4] = { 0 }, want_sc = 0;
    for (int i = 1; i < argc; i++) {
        if (!strcmp(argv[i], "--output") && i + 1 < argc) output = argv[++i];
        else if (!strcmp(argv[i], "--x") && i + 1 < argc) x = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--y") && i + 1 < argc) y = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--size") && i + 2 < argc) { w = atoi(argv[++i]); h = atoi(argv[++i]); }
        else if (!strcmp(argv[i], "--layer") && i + 1 < argc) layer = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--seconds") && i + 1 < argc) seconds = atof(argv[++i]);
        else if (!strcmp(argv[i], "--move")) move = 1;
        else if (!strcmp(argv[i], "--flip")) flip = 1;
        else if (!strcmp(argv[i], "--hide-at") && i + 1 < argc) hide_at = atof(argv[++i]);
        else if (!strcmp(argv[i], "--layer-at") && i + 2 < argc) { layer_at = atof(argv[++i]); layer_to = atoi(argv[++i]); }
        else if (!strcmp(argv[i], "--keyboard") && i + 1 < argc) keyboard = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--keyboard-at") && i + 2 < argc) { keyboard_at = atof(argv[++i]); keyboard_to = atoi(argv[++i]); }
        else if (!strcmp(argv[i], "--input-mode") && i + 1 < argc) input_mode = atoi(argv[++i]);
        else if (!strcmp(argv[i], "--screencopy") && i + 4 < argc) {
            for (int k = 0; k < 4; k++) sc[k] = atoi(argv[++i]);
            want_sc = 1;
        } else {
            fprintf(stderr, "unknown argument %s\n", argv[i]);
            return 2;
        }
    }

    int err = mew_init("mateengine-test");
    if (err) {
        fprintf(stderr, "mew_init: %d %s\n", err, mew_last_error());
        return 1;
    }
    mew_output_info outs[16];
    int n = mew_get_outputs(outs, 16);
    const mew_output_info *target = &outs[0];
    for (int i = 0; i < n; i++) {
        printf("output %s %d,%d %dx%d scale %d\n", outs[i].name, outs[i].x, outs[i].y, outs[i].width, outs[i].height,
               outs[i].scale);
        if (output && !strcmp(outs[i].name, output))
            target = &outs[i];
    }
    printf("screencopy %d, cursor-shape %d\n", mew_has_screencopy(), mew_has_cursor_shape());
    if (x == INT_MIN) x = target->x + 100;
    if (y == INT_MIN) y = target->y + 100;

    if (mew_surface_create(layer, x, y, w, h)) {
        fprintf(stderr, "mew_surface_create: %s\n", mew_last_error());
        return 1;
    }
    mew_surface_set_keyboard(keyboard);
    mew_surface_set_input_mode(input_mode);
    mew_surface_set_cursor(16); /* grab */

    uint8_t *px = malloc((size_t)w * (size_t)h * 4);
    double start = now_s(), last_report = start;
    int presented = 0, dropped = 0, hidden = 0, layer_changed = 0, sc_id = 0;
    if (want_sc)
        sc_id = mew_screencopy_request(sc[0], sc[1], sc[2], sc[3]);
    while (now_s() - start < seconds) {
        double t = now_s() - start;
        if (mew_dispatch() < 0) {
            fprintf(stderr, "dispatch failed: %s\n", mew_last_error());
            return 1;
        }
        mew_event ev[64];
        int ne;
        while ((ne = mew_poll_events(ev, 64)) > 0) {
            for (int i = 0; i < ne; i++) {
                if (ev[i].type == MEW_EV_TEXT)
                    printf("[%.2f] text U+%04X\n", t, ev[i].code);
                else
                    printf("[%.2f] %s code=%d state=%d x=%.1f y=%.1f\n", t, event_name(ev[i].type), ev[i].code,
                           ev[i].state, ev[i].x, ev[i].y);
            }
        }
        if (move)
            mew_surface_set_position(x + (int)(200 * sin(t)), y);
        if (hide_at >= 0 && !hidden && t >= hide_at) {
            mew_surface_set_visible(0);
            hidden = 1;
            printf("[%.2f] hidden\n", t);
        }
        if (hidden == 1 && t >= hide_at + 1.0) {
            mew_surface_set_visible(1);
            hidden = 2;
            printf("[%.2f] shown\n", t);
        }
        if (keyboard_at >= 0 && !keyboard_changed && t >= keyboard_at) {
            mew_surface_set_keyboard(keyboard_to);
            keyboard_changed = 1;
            printf("[%.2f] keyboard -> %d\n", t, keyboard_to);
        }
        if (layer_at >= 0 && !layer_changed && t >= layer_at) {
            mew_surface_set_layer(layer_to);
            layer_changed = 1;
            printf("[%.2f] layer -> %d\n", t, layer_to);
        }
        if (sc_id > 0) {
            float rgb[3];
            int r = mew_screencopy_poll(sc_id, rgb);
            if (r == 1) {
                printf("[%.2f] screencopy avg %.3f %.3f %.3f\n", t, rgb[0], rgb[1], rgb[2]);
                sc_id = 0;
            } else if (r < 0) {
                printf("[%.2f] screencopy failed\n", t);
                sc_id = 0;
            }
        }
        draw(px, w, h, t, flip);
        if (mew_surface_submit(px, w, h, w * 4, flip))
            presented++;
        else
            dropped++;
        if (now_s() - last_report >= 1.0) {
            int sx, sy;
            mew_surface_get_position(&sx, &sy);
            char out[64];
            mew_surface_get_output(out, sizeof out);
            printf("[%.2f] presented=%d dropped=%d rects=%d views=%d pos=%d,%d output=%s layer=%d\n", t, presented, dropped,
                   mew_surface_region_rects(), mew_surface_view_count(), sx, sy, out, mew_surface_get_layer());
            fflush(stdout);
            last_report = now_s();
        }
        sleep_ms(16);
    }
    free(px);
    mew_surface_destroy();
    mew_shutdown();
    printf("done\n");
    return 0;
}
