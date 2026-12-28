using System;
using System.Collections.Generic;
using Gtk;
using NativeLibraryLoader;
using UnityEngine;
using Debug = UnityEngine.Debug;

public static class EarlyEnvSet
{
    private static readonly string[] Libraries =
    {
        "libwayland-client.so.0", "libxkbcommon.so.0", "libpulse.so.0", "libgdk-3.so.0", "libgtk-3.so.0", "libayatana-appindicator3.so.1"
    };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    private static void InitBeforeAnything()
    {
#if !UNITY_EDITOR
        List<string> missing = new();
        foreach (var name in Libraries)
        {
            var libLoader = LibraryLoader.GetPlatformDefaultLoader();
            try
            {
                var ptr = libLoader.LoadNativeLibrary(name);
                libLoader.FreeNativeLibrary(ptr);
            }
            catch
            {
                Debug.LogError($"Cannot load library {name}. Consider checking if its installed correctly.");
                missing.Add(name);
            }
        }
        string[] argc = { };
        if (!Gtk.Application.InitCheck(string.Empty, ref argc))
        {
            throw new Exception("Gtk initialization failed.");
        }
        GtkHelper.Init();
        if (missing.Count > 0)
        {
            GtkHelper.ShowMessage("Some required native libraries could not be loaded.",
                "This app relies on these dependencies to run:\n\n" + string.Join("\n", missing));
            UnityEngine.Application.Quit(11);
            return;
        }
        if (!APIs.Wayland.NativeWayland.IsSession)
        {
            GtkHelper.ShowMessage("MateEngine runs on Wayland only.",
                "Start it with launch.sh, in a Wayland session. X11 is not supported anymore; the last version that ran on it is 5.0.0-hyprland5.");
            UnityEngine.Application.Quit(12);
        }
#endif
    }
}
