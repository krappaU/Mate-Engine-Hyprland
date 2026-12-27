using System;
using System.Collections.Generic;
using APIs.Wayland;
using TMPro;
using UnityEngine;
using UnityEngine.Localization.Settings;
using UnityEngine.UI;

/// <summary>
/// Runtime changes to the settings menu: the options of the old "Linux-specific settings" window (a separate GTK
/// window) move into Window Feature, showing those for the running session; buttons linking to upstream's issue
/// tracker and discussions go; icon-only buttons get a tooltip.
/// </summary>
public static class SettingsMenuTidy
{
    static bool done;

    public static void Install(Transform anyRow)
    {
        if (done || anyRow == null) return;
        done = true;
        Transform canvas = null;
        for (var t = anyRow; t != null; t = t.parent)
            if (t.name == "SettingsMenuCanvas") { canvas = t; break; }
        var mainMenu = SettingsMenuLayout.FindDeep(canvas, "MenuPanel")?.Find("Main Menu");
        if (canvas == null || mainMenu == null)
        {
            Debug.LogWarning("[SettingsMenuTidy] settings layout not as expected");
            return;
        }
        var tipStyle = SettingsMenuLayout.FindDeep(mainMenu, "Discord RPC")?.GetComponent<UiTooltip>();

        RemoveUpstreamButtons(canvas, mainMenu);
        MoveLinuxOptions(mainMenu, tipStyle);
        AddTooltips(canvas, mainMenu, tipStyle);
    }

    static void RemoveUpstreamButtons(Transform canvas, Transform mainMenu)
    {
        var header = canvas.Find("OuterMenu/HeaderToggles");
        // the upstream Linux port's discussions
        Hide(header?.Find("Discussions"));
        // the upstream Linux port's issue tracker; the instances button takes its place next to Close
        var bug = mainMenu.Find("Report Bug") as RectTransform;
        var instances = mainMenu.Find("Multi Instance Window") as RectTransform;
        if (bug != null)
        {
            if (instances != null) instances.anchoredPosition = bug.anchoredPosition;
            Hide(bug);
        }
    }

    /// <summary>Keeps the window size button's tooltip on the size it is at (the button switches it).</summary>
    class WindowSizeTooltip : MonoBehaviour
    {
        UiTooltip tip;
        float next;

        void Update()
        {
            if (Time.unscaledTime < next) return;
            next = Time.unscaledTime + 0.5f;
            if (tip == null) tip = GetComponent<UiTooltip>();
            if (tip != null) tip.tooltipText = WindowSizeTip();
        }
    }

    internal static string WindowSizeTip()
    {
        var state = SaveLoadHandler.Instance != null ? SaveLoadHandler.Instance.data.windowSizeState : SaveLoadHandler.SettingsData.WindowSizeState.Normal;
        string size = state switch
        {
            SaveLoadHandler.SettingsData.WindowSizeState.Big => "Big (2048x1536)",
            SaveLoadHandler.SettingsData.WindowSizeState.Small => "Small (768x512)",
            _ => "Normal (1536x1024)",
        };
        return $"Window size: {size}. Click to switch (Normal, Big, Small): zooms the avatar and the menus. " +
               "The window also grows upwards by itself, without zooming, when she or an open menu needs more room.";
    }

    static void Hide(Transform t)
    {
        if (t != null) t.gameObject.SetActive(false);
    }

    static string Text(string key, string fallback)
    {
        try
        {
            var table = LocalizationSettings.StringDatabase.GetTable("Languages (UI)");
            var text = table?.GetEntry(key)?.GetLocalizedString();
            if (!string.IsNullOrWhiteSpace(text)) return text.Trim().Trim('\'', '"');
        }
        catch { }
        return fallback;
    }

    static void Apply()
    {
        UnityEngine.Object.FindFirstObjectByType<SettingsHandlerToggles>()?.ApplySettings();
        SaveLoadHandler.Instance.SaveToDisk();
    }

    /// <summary>The "Move on her own" checkbox (the radial menu's toggle keeps it in step).</summary>
    public static Toggle AutoMoveToggle;

    /// <summary>A button for the page that turns walks, the jump, sit poses and idles on and off (per model).</summary>
    static void AnimationsButton(Transform mainMenu, Transform window, GameObject toggleTemplate, UiTooltip tipStyle, ref float y)
    {
        var template = SettingsMenuLayout.FindDeep(mainMenu, "Delete AI History");
        Transform canvas = mainMenu;
        while (canvas != null && canvas.name != "SettingsMenuCanvas") canvas = canvas.parent;
        if (template == null || canvas == null) return;
        AnimationSettingsMenu.Install(canvas, toggleTemplate, tipStyle);
        if (!AnimationSettingsMenu.Installed) return;
        var button = SettingsMenuLayout.Copy(template.gameObject, window, "Animations");
        foreach (var d in button.GetComponents<DeleteAIHistory>()) UnityEngine.Object.DestroyImmediate(d);
        var rt = (RectTransform)button.transform;
        // as big as where it comes from (the AI section is scaled otherwise), in the middle of the column (scales from
        // the menu down: lossyScale is still 0 before the canvas is first laid out)
        rt.localScale = Vector3.one * (SettingsMenuLayout.ScaleBetween(template, mainMenu) / SettingsMenuLayout.ScaleBetween(window, mainMenu));
        float height = rt.sizeDelta.y * rt.localScale.y;
        y -= height / 2f - 10f;
        rt.anchoredPosition = new Vector2(((RectTransform)toggleTemplate.transform).anchoredPosition.x + 170f, y); // like the sliders
        SettingsMenuLayout.SetLabel(button, "ANIMATIONS");
        SettingsMenuLayout.SetTooltip(button, Text("LSS_ANIMATIONS_TIP",
            "Which walks, sit poses and idles she uses with this model, and her jump: turn them on or off, and play them."), tipStyle);
        button.GetComponent<UnityEngine.UI.Button>().onClick.AddListener(AnimationSettingsMenu.Open);
        y -= height / 2f + 40f;
    }

    /// <summary>The Linux-specific options as rows at the end of Window Feature; the old window's button goes.</summary>
    static void MoveLinuxOptions(Transform mainMenu, UiTooltip tipStyle)
    {
        var window = mainMenu.Find("= WINDOW FEATURE");
        var toggleTemplate = window?.Find("SystemStart")?.gameObject;
        var dropdownTemplate = SettingsMenuLayout.FindDeep(mainMenu, "Graphics")?.gameObject;
        var data = SaveLoadHandler.Instance?.data;
        if (window == null || toggleTemplate == null || data == null) return;

        // below the last row
        float lowest = 0f, toggleX = ((RectTransform)toggleTemplate.transform).anchoredPosition.x;
        foreach (Transform row in window)
            if (row is RectTransform rt && row.gameObject.activeSelf) lowest = Mathf.Min(lowest, rt.anchoredPosition.y);
        float y = lowest - 70f, start = y;
        bool wayland = NativeWayland.IsSession;
        bool kde = (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").IndexOf("KDE", StringComparison.OrdinalIgnoreCase) >= 0;

        UnityEngine.UI.Toggle Toggle(string label, string key, string tip, bool value, Action<bool> set)
        {
            var toggle = SettingsMenuLayout.AddToggle(toggleTemplate, window, new Vector2(toggleX, y), label, Text(key + "_TIP", tip), value,
                v => { set(v); Apply(); }, tipStyle);
            y -= 60f;
            return toggle;
        }

        Toggle("SAVE MEMORY", "LSS_PMO", "Releases memory MateEngine does not use, now and then.",
            data.enableAutoMemoryTrim, v => data.enableAutoMemoryTrim = v);
        AutoMoveToggle = Toggle("MOVE ON HER OWN", "LSS_AUTOMOVE",
            "Now and then she changes pose where she sits, floats over to another window's top, a bar or the screen's " +
            "bottom edge, or gets up and stands on the bottom of the screen. Also in the radial menu.",
            data.enableAutoMove, v => data.enableAutoMove = v);
        var sliderTemplate = SettingsMenuLayout.FindDeep(mainMenu, "FPSLimit")?.gameObject;
        void Minutes(string label, string key, string tip, float value, Action<float> set)
        {
            if (sliderTemplate == null) return;
            y -= 26f; // the label is above the bar
            SettingsMenuLayout.AddSlider(sliderTemplate, window, new Vector2(toggleX + 170f, y), label, Text(key + "_TIP", tip),
                0.5f, 30f, false, value, v => $"{Mathf.Round(v * 2f) / 2f:0.#} MIN", v => { set(Mathf.Round(v * 2f) / 2f); Apply(); }, tipStyle);
            y -= 46f;
        }
        Minutes("MOVES WHILE SITTING EVERY", "LSS_AUTOMOVE_SIT",
            "With Move on her own: about how often she changes pose or goes somewhere else while she sits (minutes).",
            data.autoMoveSittingMinutes, v => data.autoMoveSittingMinutes = v);
        Minutes("MOVES WHILE STANDING EVERY", "LSS_AUTOMOVE_STAND",
            "With Move on her own: about how often she goes to sit somewhere while she stands (minutes).",
            data.autoMoveStandingMinutes, v => data.autoMoveStandingMinutes = v);
        Toggle("MOVE TO OTHER MONITORS", "LSS_AUTOMOVE_MONITORS",
            "With Move on her own: she also goes to other monitors (what they show: nothing on hidden workspaces). " +
            "Otherwise she stays on the monitor she's on.",
            data.autoMoveOtherMonitors, v => data.autoMoveOtherMonitors = v);
        Toggle("PEEK FROM SCREEN SIDES", "LSS_AUTOMOVE_PEEK",
            "With Move on her own: now and then she goes to a side edge of the screen and hides behind it, peeking out, " +
            "then comes out again. Otherwise she only does that when you drag her against the edge.",
            data.autoMovePeek, v => data.autoMovePeek = v);
        Toggle("REST ON HER BED", "LSS_AUTOMOVE_BED",
            "With Move on her own: now and then she lies down on her giant macaron, and it slowly floats somewhere on the " +
            "screen with her. Otherwise she only lies on it when you turn it on in the radial menu.",
            data.autoMoveBed, v => data.autoMoveBed = v);
        if (AvatarWindowHandler.LeanClips)
            Toggle("LEAN ON WINDOWS", "LSS_LEAN",
                "Put her down standing beside a window, or bring a window's side to her: she leans on it. Pull it away and she stumbles. " +
                "With Move on her own she also goes there by herself now and then.",
                data.windowLeaning, v => data.windowLeaning = v);
        if (AvatarWindowHandler.SqueezeClips)
            Toggle("GET SQUEEZED", "LSS_SQUEEZE",
                "Slide two windows together with her standing between them: she braces against both, gets narrower, and wobbles back " +
                "into shape when there is room again.",
                data.windowSqueezing, v => data.windowSqueezing = v);
        if (AvatarWindowHandler.UpsideClips)
            Toggle("HANG UPSIDE DOWN", "LSS_UPSIDE",
                "Drag her to the top of the screen and let go: she jumps out of it and peeks in from above, upside down. With Move on her own she also goes " +
                "there by herself now and then.",
                data.screenHanging, v => data.screenHanging = v);
        Toggle("FALL OFF WINDOWS", "LSS_FALL",
            "Close the window she sits or stands on: she falls onto the next one under her, or lands on her feet at the bottom. " +
            "Catch her on the way if you can. Otherwise she stays where she is, in the air.",
            data.windowFalling, v => data.windowFalling = v);
        Toggle("FOLLOW WINDOWS", "LSS_FOLLOW",
            "Drag a window past her while she stands at the bottom of the screen: now and then she runs after it, and jumps onto it " +
            "when you hold it still. Needs sitting on windows.",
            data.windowFollowing, v => data.windowFollowing = v);
        AnimationsButton(mainMenu, window, toggleTemplate, tipStyle, ref y);
        if (NativeWayland.IsHyprland)
        {
            Toggle("SIT ON THE SCREEN'S BOTTOM", "LSS_HYPR_MS", "Allows the avatar to sit on the bottom of the screen (Hyprland).",
                data.allowHyprlandMonitorSitting, v => data.allowHyprlandMonitorSitting = v);
            if (wayland)
                Toggle("PUSH WINDOWS OFF HER", "LSS_PUSH_WINDOWS",
                    "Drop a floating window over her while she stands: she peeks out from behind it, pushes it a little aside and " +
                    "waves. Tiled windows are never moved.",
                    data.pushWindows, v => data.pushWindows = v);
            APIs.Hyprland.HyprlandManager.NoBarTagEnabled = data.hyprlandNoBarTag;
            Toggle("NO TITLE BAR ON 'NOBAR' WINDOWS", "LSS_HYPR_NOBAR",
                "With hyprbars, she sits on a window's title bar. For windows without one (hyprbars turned off for them by a " +
                "rule), give them the tag nobar (e.g. windowrule tag +nobar for Firefox) and turn this on: she sits on their top edge.",
                data.hyprlandNoBarTag, v =>
                {
                    data.hyprlandNoBarTag = v;
                    APIs.Hyprland.HyprlandManager.NoBarTagEnabled = v;
                });
            Toggle("SHOW ON ALL WORKSPACES", "LSS_HYPR_PIN",
                "Shows the avatar on every workspace. Otherwise it stays on the workspace it was dropped on, or follows the window it sits on.",
                data.hyprlandShowOnAllWorkspaces, v => data.hyprlandShowOnAllWorkspaces = v);
        }
        if (!wayland)
        {
            Toggle("MOVE WITH XMOVEWINDOW", "LSS_XMOVE", "Moves the window directly instead of asking the window manager (X11).",
                data.useLegacyMoveResizeCalls, v => data.useLegacyMoveResizeCalls = v);
            Toggle("OVERRIDE REDIRECT", "LSS_OVRR", "The window manager leaves the avatar's window alone (X11).",
                data.overrideRedirect, v => data.overrideRedirect = v);
            if (kde)
                Toggle("KWIN SCRIPTING API", "LSS_KWIN", "Window management through KWin's scripting interface (KDE).",
                    data.useKWinApi, v => data.useKWinApi = v);
            if (dropdownTemplate != null)
            {
                y -= 30f; // its title is above it
                var row = SettingsMenuLayout.Copy(dropdownTemplate, window, "Window Type");
                var rt = (RectTransform)row.transform;
                rt.anchoredPosition = new Vector2(toggleX + 60f, y);
                var title = row.transform.Find("Text")?.GetComponent<TMP_Text>();
                if (title != null) title.text = "WINDOW TYPE";
                SettingsMenuLayout.SetTooltip(row, Text("LSS_WINTYPE_TIP", "The avatar window's type; some window managers need another one. Restart after changing it."), tipStyle);
                var dropdown = row.GetComponent<TMP_Dropdown>();
                dropdown.ClearOptions();
                dropdown.AddOptions(new List<string> { "NORMAL", "DOCK", "DESKTOP", "BORDERED" });
                dropdown.SetValueWithoutNotify((int)data.windowType);
                dropdown.onValueChanged.AddListener(i => { data.windowType = (WindowType)i; Apply(); });
                y -= 60f;
            }
        }
        SettingsMenuLayout.MakeRoom(window, (start - y) * window.localScale.y);

        // the old window's button (the last row of Debug), and its space
        var debug = mainMenu.Find("= DEBUG");
        var linux = debug?.Find("Linux Specific Settings") as RectTransform;
        if (linux != null)
        {
            float above = float.NegativeInfinity;
            foreach (Transform row in debug)
                if (row != linux && row is RectTransform r && row.gameObject.activeSelf && r.anchoredPosition.y > linux.anchoredPosition.y)
                    above = above == float.NegativeInfinity ? r.anchoredPosition.y : Mathf.Min(above, r.anchoredPosition.y);
            Hide(linux);
            if (above != float.NegativeInfinity)
                SettingsMenuLayout.MakeRoom(debug, -(above - linux.anchoredPosition.y) * debug.localScale.y);
        }
    }

    static void AddTooltips(Transform canvas, Transform mainMenu, UiTooltip tipStyle)
    {
        var header = canvas.Find("OuterMenu/HeaderToggles");
        // at the top of the menu the bubble opens below the pointer (and to the left near the right edge)
        var belowRight = new Vector2(-30f, -110f);
        var belowLeft = new Vector2(-370f, -110f);
        var tips = new List<(Transform, string, Vector2?)>
        {
            (header?.Find("DayNight Toggle"), "Lighting: the avatar's light and ambient colors", belowRight),
            (header?.Find("BloomFX Toggle"), "Bloom: a soft glow on bright parts", belowRight),
            (header?.Find("Trail Toggle"), "Particles: the effects around the avatar", belowRight),
            (mainMenu.Find("Multi Instance Window/Button"), "More avatars: run extra avatars at the same time", belowLeft),
            (mainMenu.Find("Close App/Button"), "Quit Mate Engine", belowLeft),
            (mainMenu.Find("Mods/Button"), "Mods: turn your mods on or off", belowLeft),
            (canvas.Find("OuterMenu/AllowedSoundApps/Viewport/Refresh/Refresh Button"), "Refresh the list of apps", null),
        };
        foreach (var (t, text, offset) in tips)
            if (t != null) SettingsMenuLayout.SetTooltip(t.gameObject, text, tipStyle, offset);

        // the window size button (wired in code, SettingsHandlerButtons): its tooltip says the size it is at
        var resizer = header?.Find("Resize Window/Resizer");
        if (resizer != null)
        {
            SettingsMenuLayout.SetTooltip(resizer.gameObject, WindowSizeTip(), tipStyle, belowRight);
            resizer.gameObject.AddComponent<WindowSizeTooltip>();
        }
    }
}
