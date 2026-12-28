using System.Collections.Generic;
using APIs.Wayland;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Grows the avatar's window upwards when it needs room, without zooming: when the avatar is taller than the window
/// (a bigger avatar size), and while a menu is open that doesn't fit on the part of the window that is on screen (the
/// avatar sitting at the bottom of the screen). Nothing can be drawn outside the window, so these were cut off.
///
/// The window's size setting (Normal, Big, Small) is a zoom: the camera and the menus scale with the window. The extra
/// height here is not: the camera's view grows with it (same pixels per unit, bottom edge in place) and the menu
/// canvases keep their scale. The window's bottom stays where it is on screen, unless a menu needs the room below it: she
/// hangs from the top of the screen, most of the window is over it. Then the window grows downwards, as far as needed.
/// </summary>
[DefaultExecutionOrder(-500)]
public class WindowRoom : MonoBehaviour
{
    /// <summary>The window's extra height in effect (pixels above the size setting's height). Any thread.</summary>
    public static volatile int ExtraHeight;
    /// <summary>How much of <see cref="ExtraHeight"/> is below the size setting's window. Any thread.</summary>
    public static volatile int Below;
    /// <summary><see cref="Below"/> before it last changed: what the window on screen still has until its new size is there.</summary>
    public static int BelowBefore { get; private set; }

    /// <summary>Room kept above the avatar's top (her bubble, a halo).</summary>
    const int AvatarMargin = 140;
    /// <summary>Room kept around an open menu.</summary>
    const int MenuMargin = 24;
    /// <summary>Sizes change in steps of this many pixels.</summary>
    const int Step = 32;
    const int MaxExtra = 2560;

    int requestedExtra; // all of it, and how much of that is below
    int requestedBelow;
    Vector2Int requestedFor;
    float requestedAt = -10f;
    int expectedBottom = int.MinValue; // the window's bottom after a move of its own (without the presenter), to wait for
    float nextCheck;
    float menusClosedSince = -1f;
    // shrinking waits until the need has stayed lower for a while (her measured top sways with her animation)
    float lowerSince = -1f;
    int lowerMax; // (above)
    static readonly bool Debug = System.Environment.GetEnvironmentVariable("MATEENGINE_LAYER_DEBUG") == "1";

    // compensation in effect
    int appliedExtra;
    int appliedBelow;
    float appliedOrthoDelta;
    float appliedCameraShift;
    int canvasExtra; // the extra height the canvases are scaled for
    float appliedWide = 1f; // big screen mode's window: how many times wider than the size setting's
    readonly Dictionary<CanvasScaler, Vector2> baseReferences = new();
    float nextScalerScan;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        var go = new GameObject("WindowRoom");
        DontDestroyOnLoad(go);
        go.AddComponent<WindowRoom>();
    }

    /// <summary>The window size of the size setting.</summary>
    static Vector2Int BaseSize()
    {
        var state = SaveLoadHandler.Instance != null ? SaveLoadHandler.Instance.data.windowSizeState : SaveLoadHandler.SettingsData.WindowSizeState.Normal;
        return state switch
        {
            SaveLoadHandler.SettingsData.WindowSizeState.Big => new Vector2Int(2048, 1536),
            SaveLoadHandler.SettingsData.WindowSizeState.Small => new Vector2Int(768, 512),
            _ => new Vector2Int(1536, 1024),
        };
    }

    static bool BigScreenActive()
    {
        foreach (var h in AvatarBigScreenHandler.ActiveHandlers)
            if (h != null && h.HasCamera) return true;
        return false;
    }

    void Update()
    {
        // big screen mode sizes the window and moves the camera itself: leave it all as it is meanwhile, except that the
        // menus don't grow with its wider window
        if (BigScreenActive())
        {
            float wide = Mathf.Max(1f, Screen.width / (float)BaseSize().x);
            int tall = Mathf.Max(0, Screen.height - BaseSize().y);
            if (!Mathf.Approximately(wide, appliedWide) || tall != canvasExtra) ScaleCanvases(tall, wide);
            return;
        }
        Compensate();
        if (Time.unscaledTime >= nextCheck)
        {
            nextCheck = Time.unscaledTime + 0.25f;
            Decide();
        }
    }

    /// <summary>
    /// The camera and the menu canvases for the window's actual size: its extra height is room, not zoom. Runs every
    /// frame (early), so the first frame at a new size already looks right.
    /// </summary>
    void Compensate()
    {
        var b = BaseSize();
        int w = Screen.width, h = Screen.height;
        // (another width: the size setting is changing, a zoom; no extra room then)
        int extra = w == b.x && h > b.y ? h - b.y : 0;
        bool rescan = Time.unscaledTime >= nextScalerScan;
        // (each request is another height: at that height, it is there)
        int below = extra == requestedExtra && requestedFor == b ? requestedBelow : Mathf.Min(appliedBelow, extra);
        if (extra == appliedExtra && below == appliedBelow && appliedWide == 1f && canvasExtra == extra && !rescan) return;

        var cam = Camera.main;
        if (cam != null && cam.orthographic)
        {
            // same pixels per unit: the view grows by the extra height, upwards (its bottom stays) and by what is below downwards
            float orthoBase = cam.orthographicSize - appliedOrthoDelta;
            float delta = orthoBase * extra / b.y;
            cam.orthographicSize = orthoBase + delta;
            float shift = delta - 2f * orthoBase * below / b.y;
            cam.transform.position += cam.transform.up * (shift - appliedCameraShift);
            appliedOrthoDelta = delta;
            appliedCameraShift = shift;
        }

        if (rescan)
        {
            nextScalerScan = Time.unscaledTime + 1f;
            foreach (var scaler in FindObjectsByType<CanvasScaler>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (scaler.uiScaleMode != CanvasScaler.ScaleMode.ScaleWithScreenSize || baseReferences.ContainsKey(scaler)) continue;
                // (a new one has its own reference: only those here get the extra height in theirs)
                baseReferences[scaler] = scaler.referenceResolution;
            }
        }
        ScaleCanvases(extra, 1f);

        if (below != appliedBelow || extra != appliedExtra) BelowBefore = appliedBelow;
        appliedExtra = extra;
        appliedBelow = below;
        ExtraHeight = extra;
        Below = below;
    }

    /// <summary>
    /// The canvases scale with the window: a taller (or wider) reference by the same factor keeps their scale.
    /// </summary>
    void ScaleCanvases(int extra, float wide)
    {
        int height = BaseSize().y;
        float tall = (height + extra) / (float)height;
        foreach (var kv in baseReferences)
            if (kv.Key != null) kv.Key.referenceResolution = new Vector2(kv.Value.x * wide, kv.Value.y * tall);
        appliedWide = wide;
        canvasExtra = extra;
    }

    void Decide()
    {
        var wm = WindowManager.Instance;
        if (wm == null) return;
        // where the window is, as SetWindowPosition places it (no title bar), and Unity's size of it
        var win = new RectInt(wm.GetWindowPosition(), new Vector2Int(Screen.width, Screen.height));
        var b = BaseSize();
        // not before the window is set up: Unity starts at another size, the window manager integration then sets
        // the size setting's, and on Hyprland the layer surface comes with the first frame
        if (Time.realtimeSinceStartup < 5f || Screen.width != b.x || win.width != b.x) return;
        if (LayerInput.Active && (WaylandLayerHost.Instance == null || !WaylandLayerHost.Instance.SurfaceCreated)) return;
        // the size setting changed (its button sets the plain size): start over from there
        if (requestedFor != b)
        {
            requestedFor = b;
            requestedExtra = requestedBelow = 0;
        }
        // not while she is being moved (the drag keeps the window's top-left under the pointer)
        if (MEInput.GetMouseButton(0) || IsDragging()) return;
        // the last resize (and move) is not there yet: wait for it (a few seconds at most, then take the window as it
        // is), or the next one starts from where the window was
        bool pending = win.height != b.y + requestedExtra ||
                       (expectedBottom != int.MinValue && win.y + win.height != expectedBottom);
        if (pending && Time.unscaledTime - requestedAt < 3f) return;
        expectedBottom = int.MinValue;
        if (win.width == b.x)
        {
            requestedExtra = Mathf.Max(0, win.height - b.y);
            requestedBelow = Mathf.Min(appliedBelow, requestedExtra); // (as it is shown: the last request may be lost)
        }

        int above = requestedExtra - requestedBelow;
        var (menuAbove, menuBelow) = MenuNeed(win, b);
        int target = Mathf.Max(AvatarNeed(b), menuAbove);
        target = Mathf.Clamp((target + Step - 1) / Step * Step, 0, MaxExtra);
        int targetBelow = Mathf.Clamp((menuBelow + Step - 1) / Step * Step, 0, MaxExtra);

        if (target > above || targetBelow > requestedBelow)
        {
            lowerSince = -1f;
            Request(b, Mathf.Max(target, above), Mathf.Max(targetBelow, requestedBelow), win);
        }
        // shrinking: once the need has stayed lower for a few seconds (to the most it was meanwhile), and the menus
        // have been closed for a moment (they open and close often)
        else if (target < above - Step || targetBelow < requestedBelow)
        {
            if (lowerSince < 0f)
            {
                lowerSince = Time.unscaledTime;
                lowerMax = target;
            }
            lowerMax = Mathf.Max(lowerMax, target);
            // (with a step to spare: her top sways by about that much)
            int to = Mathf.Min(above, lowerMax + Step);
            if (Time.unscaledTime - lowerSince > 4f && menusClosedSince >= 0f && Time.unscaledTime - menusClosedSince > 1.5f)
            {
                lowerSince = -1f;
                if (to < above || targetBelow < requestedBelow) Request(b, to, targetBelow, win);
            }
        }
        else
            lowerSince = -1f;
    }

    static bool IsDragging()
    {
        // (floating somewhere by herself moves the window like a drag)
        if (AvatarWindowHandler.Traveling || AvatarWindowHandler.BehindWindow) return true;
        foreach (var c in FindObjectsByType<AvatarAnimatorController>(FindObjectsSortMode.None))
            if (c.isDragging) return true;
        return false;
    }

    /// <summary>
    /// Resizes the window to the size setting plus <paramref name="above"/> and <paramref name="below"/>, the size setting's
    /// part staying where it is on screen.
    /// </summary>
    void Request(Vector2Int b, int above, int below, RectInt win)
    {
        int extra = above + below;
        int grow = above - (win.height - b.y - requestedBelow); // (upwards)
        var size = new Vector2Int(b.x, b.y + extra);
        if (WaylandLayerHost.Instance is { } host && LayerInput.Active)
        {
            // the surface moves up with the first frame of the new size (same commit)
            host.MoveOnResize(size, new Vector2Int(0, -grow));
            WindowManager.Instance.SetWindowSize(size);
        }
        else
        {
            // (two requests: the window may show its new size at the old position for a frame)
            WindowManager.Instance.SetWindowSize(size);
            WindowManager.Instance.SetWindowPosition(new Vector2Int(win.x, win.y - grow));
            expectedBottom = win.y - grow + size.y;
        }
        if (Debug)
            UnityEngine.Debug.Log($"WindowRoom: {win.height - b.y} -> {extra} px more than the size setting's {b}, {below} of them below");
        requestedExtra = extra;
        requestedBelow = below;
        requestedAt = Time.unscaledTime;
    }

    /// <summary>Extra height for the avatar: her top (and some room above it) inside the window.</summary>
    int AvatarNeed(Vector2Int b)
    {
        var cam = Camera.main;
        Animator avatar = null;
        foreach (var r in FindObjectsByType<AvatarAnimatorReceiver>(FindObjectsSortMode.None))
            if (r != null && r.isActiveAndEnabled && r.avatarAnimator != null && r.avatarAnimator.isActiveAndEnabled)
            {
                avatar = r.avatarAnimator;
                break;
            }
        if (cam == null || avatar == null) return 0;
        float top = float.NegativeInfinity;
        foreach (var r in avatar.GetComponentsInChildren<Renderer>())
        {
            if (!(r is SkinnedMeshRenderer || r is MeshRenderer) || !r.enabled) continue;
            var bounds = r.bounds;
            for (int i = 0; i < 8; i++)
            {
                var c = new Vector3((i & 1) == 0 ? bounds.min.x : bounds.max.x, (i & 2) == 0 ? bounds.min.y : bounds.max.y,
                    (i & 4) == 0 ? bounds.min.z : bounds.max.z);
                top = Mathf.Max(top, cam.WorldToScreenPoint(c).y);
            }
        }
        // (screen y counts from the window's bottom: without what is below, the same with any extra height)
        return float.IsInfinity(top) ? 0 : Mathf.Max(0, Mathf.CeilToInt(top) - appliedBelow + AvatarMargin - b.y);
    }

    /// <summary>
    /// Extra height for open menus: the part of the window on screen must be as tall as the tallest one. Growing helps
    /// until the window's top reaches the monitor's (or the bar's there); what is still missing then goes below, down to the
    /// monitor's bottom.
    /// </summary>
    (int above, int below) MenuNeed(RectInt win, Vector2Int b)
    {
        float tallest = 0f;
        foreach (var menu in MenuActions.OpenMenus())
        {
            var canvas = menu.GetComponentInParent<Canvas>()?.rootCanvas;
            if (canvas == null || !(menu.transform is RectTransform rt)) continue;
            if (SettingsMenuPosition.VisibleBounds((RectTransform)canvas.transform, rt, out Rect bounds))
                tallest = Mathf.Max(tallest, bounds.height * canvas.scaleFactor);
        }
        if (tallest <= 0f)
        {
            if (menusClosedSince < 0f) menusClosedSince = Time.unscaledTime;
            return (0, 0);
        }
        menusClosedSince = -1f;
        int extraNow = requestedExtra - requestedBelow;
        if (!SettingsMenuPosition.MonitorOf(win, out var monitor)) return (extraNow, requestedBelow);
        // in pixels from the window's bottom (without what is below): what of it is on the monitor
        int winBottom = win.y + win.height - requestedBelow;
        int visibleFrom = Mathf.Max(0, winBottom - (monitor.y + monitor.height));
        int topLimit = winBottom - SettingsMenuPosition.UnderBars(monitor).y; // the window's top at the monitor's top
        int needTop = visibleFrom + Mathf.CeilToInt(tallest) + 2 * MenuMargin;
        int below = Mathf.Min(needTop - topLimit, monitor.y + monitor.height - winBottom);
        // (what there is stays while it is open)
        return (Mathf.Max(extraNow, Mathf.Min(needTop, topLimit) - b.y), Mathf.Max(requestedBelow, below));
    }
}
