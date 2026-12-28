using System;
using System.Linq;

namespace APIs.Wayland
{
    public static class NativeWayland
    {
        /// <summary>
        /// The player runs as a native Wayland client (launch.sh passes -force-wayland).
        /// </summary>
        public static bool IsSession { get; } = Detect();

        /// <summary>Handle that stands for the avatar window in WindowManager calls.</summary>
        public static readonly IntPtr AvatarHandle = new(0x4D45);

        /// <summary>Running on Hyprland, where the hyprctl integration is used.</summary>
        public static bool IsHyprland =>
            (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty).Contains("Hyprland", StringComparison.OrdinalIgnoreCase) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE"));

        /// <summary>Running on KDE Plasma, where KWin is asked about the windows (KWinManager).</summary>
        public static bool IsKde { get; } = !IsHyprland &&
            (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty).Contains("KDE", StringComparison.OrdinalIgnoreCase);

        public static bool IsCinnamon { get; } = !IsHyprland &&
            (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? string.Empty).Contains("Cinnamon", StringComparison.OrdinalIgnoreCase);

        public static bool IsNiri { get; } = !IsHyprland && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NIRI_SOCKET")) &&
            (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "niri").Contains("niri", StringComparison.OrdinalIgnoreCase);

        /// <summary>A desktop that tells about the user's windows.</summary>
        public static bool KnowsWindows => IsHyprland || IsKde || IsCinnamon || IsNiri;

        static bool Detect()
        {
#if UNITY_EDITOR
            return false;
#else
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
                return false;
            if (Environment.GetCommandLineArgs().Any(a => a.Equals("-force-wayland", StringComparison.OrdinalIgnoreCase)))
                return true;
            return string.Equals(Environment.GetEnvironmentVariable("SDL_VIDEODRIVER"), "wayland", StringComparison.OrdinalIgnoreCase);
#endif
        }
    }
}
