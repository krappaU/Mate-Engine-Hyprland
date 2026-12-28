using System;
using System.Runtime.InteropServices;

namespace APIs.Wayland
{
    /// <summary>
    /// P/Invoke bindings for libMEWayland (Plugins/WaylandLayer). All calls must come from the main thread.
    /// </summary>
    public static class MEWayland
    {
        const string Lib = "MEWayland";

        // how her surface follows her (mewayland.h)
        public const int PlacePerOutput = 0;
        public const int PlaceOne = 1;
        public const int PlaceCanvas = 2;

        public const int LayerBackground = 0;
        public const int LayerBottom = 1;
        public const int LayerTop = 2;
        public const int LayerOverlay = 3;

        public const int KeyboardNone = 0;
        public const int KeyboardExclusive = 1;
        public const int KeyboardOnDemand = 2;

        public const int InputAlpha = 0;
        public const int InputFull = 1;
        public const int InputNone = 2;

        public const int EvPointerEnter = 1;
        public const int EvPointerLeave = 2;
        public const int EvPointerMotion = 3;
        public const int EvPointerButton = 4;
        public const int EvPointerAxis = 5;
        public const int EvKey = 6;
        public const int EvText = 7;
        public const int EvModifiers = 8;
        public const int EvKeyboardEnter = 9;
        public const int EvKeyboardLeave = 10;
        public const int EvSurfaceClosed = 11;
        public const int EvOutputsChanged = 12;
        public const int EvSurfaceConfigured = 13;

        public const int ModShift = 1;
        public const int ModCtrl = 2;
        public const int ModAlt = 4;
        public const int ModSuper = 8;
        public const int ModCaps = 16;

        // wp_cursor_shape_device_v1.shape
        public const int CursorHidden = 0;
        public const int CursorDefault = 1;
        public const int CursorPointer = 4;
        public const int CursorText = 9;
        public const int CursorGrab = 16;
        public const int CursorGrabbing = 17;

        [StructLayout(LayoutKind.Sequential)]
        public struct Event
        {
            public int type;
            public int code;
            public int state;
            public float x;   // surface coordinates for pointer events
            public float y;
            public float gx;  // global layout coordinates for pointer enter/motion
            public float gy;
            public uint time;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        public struct OutputInfo
        {
            public int x, y, width, height;
            public int scale;
            public int refreshMhz;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
            public string name;
        }

        [DllImport(Lib)] public static extern int mew_init(string layerNamespace);
        [DllImport(Lib)] public static extern void mew_shutdown();
        [DllImport(Lib)] public static extern int mew_dispatch();
        [DllImport(Lib)] static extern IntPtr mew_last_error();
        public static string LastError => Marshal.PtrToStringAnsi(mew_last_error()) ?? string.Empty;

        [DllImport(Lib)] public static extern int mew_get_outputs([Out] OutputInfo[] outputs, int max);
        [DllImport(Lib)] public static extern void mew_set_placement(int placement);
        [DllImport(Lib)] public static extern int mew_has_screencopy();
        [DllImport(Lib)] public static extern int mew_has_cursor_shape();

        [DllImport(Lib)] public static extern int mew_surface_create(int layer, int x, int y, int width, int height);
        [DllImport(Lib)] public static extern void mew_surface_destroy();
        [DllImport(Lib)] public static extern int mew_surface_exists();
        [DllImport(Lib)] public static extern void mew_surface_set_position(int x, int y);
        [DllImport(Lib)] public static extern void mew_surface_set_position_on_resize(int x, int y, int width, int height);
        [DllImport(Lib)] public static extern void mew_surface_get_position(out int x, out int y);
        [DllImport(Lib)] public static extern void mew_surface_get_size(out int width, out int height);
        [DllImport(Lib)] public static extern void mew_surface_set_layer(int layer);
        [DllImport(Lib)] public static extern int mew_surface_get_layer();
        [DllImport(Lib)] public static extern void mew_surface_set_keyboard(int mode);
        [DllImport(Lib)] public static extern void mew_surface_set_visible(int visible);
        [DllImport(Lib)] public static extern void mew_surface_set_input_mode(int mode);
        [DllImport(Lib)] public static extern void mew_surface_set_alpha_threshold(int threshold);
        [DllImport(Lib)] public static extern void mew_surface_set_input_cell(int cell);
        [DllImport(Lib)] public static extern void mew_surface_set_cursor(int shape);
        [DllImport(Lib)] static extern int mew_surface_get_output(byte[] name, int len);
        [DllImport(Lib)] public static extern unsafe int mew_surface_submit(void* rgba, int width, int height, int stride, int flipY);
        [DllImport(Lib)] public static extern unsafe int mew_surface_submit_rect(void* rgba, int rx, int ry, int rw, int rh, int stride, int width, int height, int flipY);
        [DllImport(Lib)] public static extern void mew_surface_get_content(out int x, out int y, out int width, out int height);
        [DllImport(Lib)] public static extern int mew_surface_hit_test(int x, int y);
        [DllImport(Lib)] public static extern int mew_surface_region_rects();

        [DllImport(Lib)] public static extern int mew_poll_events([Out] Event[] events, int max);


        [DllImport(Lib)] static extern int mew_clipboard_get([Out] byte[] buf, int len);

        [DllImport(Lib)] static extern int mew_clipboard_set(byte[] utf8);


        /// <summary>The clipboard's text (read through the layer surface, which has the keyboard focus), or null.</summary>

        public static string ClipboardGet()

        {

            var buf = new byte[1 << 20];

            int n = mew_clipboard_get(buf, buf.Length);

            return n < 0 ? null : System.Text.Encoding.UTF8.GetString(buf, 0, n);

        }


        /// <summary>Puts text on the clipboard. Call it while handling a key press on the layer surface.</summary>

        public static bool ClipboardSet(string text)

        {

            var bytes = System.Text.Encoding.UTF8.GetBytes((text ?? "") + "\0");

            return mew_clipboard_set(bytes) == 0;

        }

        [DllImport(Lib)] public static extern int mew_screencopy_request(int x, int y, int width, int height);
        [DllImport(Lib)] public static extern int mew_screencopy_poll(int id, [Out] float[] rgb);
        [DllImport(Lib)] public static extern int mew_screencopy_poll_edge(int id, [Out] float[] rgb, out float edge);

        public static string SurfaceOutput
        {
            get
            {
                var buffer = new byte[64];
                if (mew_surface_get_output(buffer, buffer.Length) == 0)
                    return string.Empty;
                var len = Array.IndexOf(buffer, (byte)0);
                return System.Text.Encoding.UTF8.GetString(buffer, 0, len < 0 ? buffer.Length : len);
            }
        }
    }
}
