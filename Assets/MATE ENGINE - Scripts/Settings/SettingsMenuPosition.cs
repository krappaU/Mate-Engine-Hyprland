using UnityEngine;
using UnityEngine.UI;
using System;
using System.Collections.Generic;
using System.Linq;


public class SettingsMenuPosition : MonoBehaviour
{
    [Serializable]
    public class MenuEntry
    {
        public RectTransform settingsMenu;
        [HideInInspector] public float originalX;
        [HideInInspector] public float originalY;
        [HideInInspector] public Vector2 lastApplied;
    }

    [Header("Menus to track")]
    public List<MenuEntry> menus = new();

    [Header("Edge margin in Pixels")]
    public float edgeMargin = 50f;

    [Header("Checks per second")]
    public float checkFPS = 20f;

    [Header("Monitor refresh (sec)")]
    public float monitorRefreshInterval = 2f;

    private List<RectInt> monitorRects = new();
    private float checkTimer;
    private float monitorTimer;
    private bool lastAtRightEdge;
    private bool initedEdge;

    void Start()
    {
        if (WindowManager.Instance == null)
        {
            Debug.LogError("WindowManager.Instance is null. SettingsMenuPosition requires WindowManager to be present.");
            enabled = false;
            return;
        }

        RefreshMonitors();
        foreach (var menu in menus)
        {
            if (!menu.settingsMenu) continue;
            menu.originalX = menu.settingsMenu.anchoredPosition.x;
            menu.originalY = menu.settingsMenu.anchoredPosition.y;
            menu.lastApplied = menu.settingsMenu.anchoredPosition;
        }
        initedEdge = false;
    }

    void Update()
    {
        // (no X11 display under native Wayland: the window manager integration answers the queries below)
        if (WindowManager.Instance == null) return;

        monitorTimer += Time.unscaledDeltaTime;
        if (monitorTimer >= Mathf.Max(0.1f, monitorRefreshInterval))
        {
            monitorTimer = 0f;
            RefreshMonitors();
        }

        checkTimer += Time.unscaledDeltaTime;
        float step = 1f / Mathf.Max(1f, checkFPS);
        if (checkTimer < step) return;
        checkTimer = 0f;

        if (!WindowManager.Instance.GetWindowRect(WindowManager.Instance.UnityWindow, out var winRect)) return;

        RectInt screen = monitorRects.Count > 0 ? GetBestMonitor(winRect) : new RectInt(0, 0, Screen.currentResolution.width, Screen.currentResolution.height);
        screen = UnderBars(screen);

        bool atRightEdge = winRect.x + winRect.width >= (screen.x + screen.width - edgeMargin);
        if (!initedEdge) { lastAtRightEdge = atRightEdge; initedEdge = true; }
        lastAtRightEdge = atRightEdge;

        // menus at their side of the avatar, then each canvas's menus shifted together so that what they show
        // (panels hanging off their side included) stays on screen: inside the window (mirrored to the left of the
        // avatar, the instances panel hung out of its left edge) and on the monitor (sitting on the screen's bottom
        // edge, the window reaches below it)
        // (not a canvas itself, the dance player's is in the list: its position is the middle of the window)
        foreach (var group in menus.Where(m => m.settingsMenu && !IsRootCanvas(m.settingsMenu)).GroupBy(m => m.settingsMenu.GetComponentInParent<Canvas>()?.rootCanvas))
        {
            var entries = group.ToList();
            Vector2 shift = group.Key != null ? ShiftIntoView(group.Key, entries, atRightEdge, winRect, screen) : Vector2.zero;
            foreach (var m in entries)
            {
                Vector2 target = new Vector2((atRightEdge ? -m.originalX : m.originalX) + shift.x, m.originalY + shift.y);
                // (moved by something else since: leave it alone, as before)
                if (m.lastApplied != target && m.settingsMenu.anchoredPosition == m.lastApplied)
                {
                    m.settingsMenu.anchoredPosition = target;
                    m.lastApplied = target;
                }
            }
        }
    }

    static bool IsRootCanvas(RectTransform menu) => menu.TryGetComponent<Canvas>(out var canvas) && canvas.isRootCanvas;

    [Header("Keep inside the window (pixels)")]
    public float windowMargin = 8f;

    /// <summary>
    /// The shift (in the menus' parent units) that keeps the active menus of a canvas inside the part of the window
    /// that is on its monitor.
    /// </summary>
    Vector2 ShiftIntoView(Canvas canvas, List<MenuEntry> entries, bool atRightEdge, RectInt win, RectInt screen)
    {
        var root = (RectTransform)canvas.transform;
        Rect area = VisibleArea(root.rect, win, screen);
        float xMin = float.PositiveInfinity, xMax = float.NegativeInfinity;
        float yMin = float.PositiveInfinity, yMax = float.NegativeInfinity;
        foreach (var m in entries)
        {
            var menu = m.settingsMenu;
            if (!menu.gameObject.activeInHierarchy) continue;
            // what the menu shows where it is, moved to where it goes (unshifted)
            if (!VisibleBounds(root, menu, out Rect b)) continue;
            float targetX = atRightEdge ? -m.originalX : m.originalX;
            var parent = menu.parent as RectTransform;
            Vector3 offset = new Vector3(targetX - menu.anchoredPosition.x, m.originalY - menu.anchoredPosition.y, 0f);
            if (parent != null && parent != root)
                offset = root.InverseTransformVector(parent.TransformVector(offset));
            xMin = Mathf.Min(xMin, b.xMin + offset.x);
            xMax = Mathf.Max(xMax, b.xMax + offset.x);
            yMin = Mathf.Min(yMin, b.yMin + offset.y);
            yMax = Mathf.Max(yMax, b.yMax + offset.y);
        }
        if (float.IsInfinity(xMin))
            return Vector2.zero;
        Vector3 shift = new Vector3(Shift1D(xMin, xMax, area.xMin, area.xMax, false), Shift1D(yMin, yMax, area.yMin, area.yMax, true), 0f);
        // canvas units to the menus' parent units (the menus of a canvas share a parent scale here)
        var anyParent = entries[0].settingsMenu.parent as RectTransform;
        if (anyParent != null && anyParent != root)
            shift = anyParent.InverseTransformVector(root.TransformVector(shift));
        return new Vector2(Mathf.Round(shift.x), Mathf.Round(shift.y));
    }

    static readonly List<Graphic> graphics = new();
    static readonly Vector3[] corners = new Vector3[4];

    /// <summary>
    /// The bounds (root units) of what a menu draws: its graphics, clipped by the masks they are under. Not the
    /// whole of its RectTransforms: a scroll view's content reaches far beyond its viewport and moves as it scrolls.
    /// </summary>
    /// <summary>What <paramref name="menu"/> shows (graphics, clipped by masks), in <paramref name="root"/>'s units.</summary>
    public static bool VisibleBounds(RectTransform root, RectTransform menu, out Rect bounds)
    {
        bounds = default;
        bool any = false;
        menu.GetComponentsInChildren(false, graphics);
        foreach (var g in graphics)
        {
            if (!g.enabled || g.canvasRenderer.cull || g.color.a <= 0f) continue;
            Rect r = RectIn(root, g.rectTransform);
            for (Transform t = g.transform.parent; t != null && r.width > 0f && r.height > 0f; t = t.parent)
            {
                if ((t.TryGetComponent<RectMask2D>(out var rm) && rm.enabled) || (t.TryGetComponent<Mask>(out var mk) && mk.enabled))
                {
                    Rect c = RectIn(root, (RectTransform)t);
                    r = Rect.MinMaxRect(Mathf.Max(r.xMin, c.xMin), Mathf.Max(r.yMin, c.yMin), Mathf.Min(r.xMax, c.xMax), Mathf.Min(r.yMax, c.yMax));
                }
                if (t == menu) break;
            }
            if (r.width <= 0f || r.height <= 0f) continue;
            bounds = any ? Rect.MinMaxRect(Mathf.Min(bounds.xMin, r.xMin), Mathf.Min(bounds.yMin, r.yMin), Mathf.Max(bounds.xMax, r.xMax), Mathf.Max(bounds.yMax, r.yMax)) : r;
            any = true;
        }
        graphics.Clear();
        return any;
    }

    static Rect RectIn(RectTransform root, RectTransform rt)
    {
        rt.GetWorldCorners(corners);
        Vector3 a = root.InverseTransformPoint(corners[0]), b = a;
        for (int i = 1; i < 4; i++)
        {
            Vector3 p = root.InverseTransformPoint(corners[i]);
            a = Vector3.Min(a, p);
            b = Vector3.Max(b, p);
        }
        return Rect.MinMaxRect(a.x, a.y, b.x, b.y);
    }

    /// <summary>
    /// Moves [min, max] inside [lo, hi] (with the margin). If it doesn't fit: its high end to hi (vertically: the
    /// top, with the menu's title and close button, stays visible and as little as possible of the bottom is cut),
    /// or no shift.
    /// </summary>
    float Shift1D(float min, float max, float lo, float hi, bool alignHighIfTooBig)
    {
        if (max - min > hi - lo - 2f * windowMargin)
            return alignHighIfTooBig ? hi - max : 0f;
        if (min < lo + windowMargin) return lo + windowMargin - min;
        if (max > hi - windowMargin) return hi - windowMargin - max;
        return 0f;
    }

    /// <summary>The canvas area (canvas y up) showing the part of the window that is on its monitor.</summary>
    public static Rect VisibleArea(Rect area, RectInt win, RectInt screen)
    {
        if (win.width <= 0 || win.height <= 0) return area;
        int x1 = Mathf.Max(win.x, screen.x), x2 = Mathf.Min(win.x + win.width, screen.x + screen.width);
        int y1 = Mathf.Max(win.y, screen.y), y2 = Mathf.Min(win.y + win.height, screen.y + screen.height);
        if (x2 <= x1 || y2 <= y1) return area;
        float sx = area.width / win.width, sy = area.height / win.height;
        // window y grows downwards, canvas y upwards
        return Rect.MinMaxRect(area.xMin + (x1 - win.x) * sx, area.yMax - (y2 - win.y) * sy,
                               area.xMin + (x2 - win.x) * sx, area.yMax - (y1 - win.y) * sy);
    }

    static List<RectInt> sharedMonitors = new();
    static float sharedMonitorsAt = -10f;
    static readonly Dictionary<RectTransform, (float at, Vector2 shift)> shiftCache = new();

    /// <summary>
    /// The shift (in <paramref name="menu"/>'s parent units) that puts what <paramref name="menu"/> shows on the part
    /// of the window that is on its monitor: for menus another script positions every frame (the chat panels follow
    /// the head). Measured ten times a second.
    /// </summary>
    public static Vector2 ShiftOnScreen(RectTransform menu, bool fresh = false)
    {
        var wm = WindowManager.Instance;
        var canvas = menu != null ? menu.GetComponentInParent<Canvas>()?.rootCanvas : null;
        if (wm == null || canvas == null || !wm.GetWindowRect(wm.UnityWindow, out var win)) return Vector2.zero;
        float now = Time.unscaledTime;
        if (!fresh && shiftCache.TryGetValue(menu, out var cached) && now - cached.at < 0.1f) return cached.shift;
        if (now - sharedMonitorsAt > 2f)
        {
            sharedMonitorsAt = now;
            wm.QueryMonitors();
            sharedMonitors = wm.GetAllMonitors().Values.ToList();
        }
        Vector2 shift = Vector2.zero;
        var root = (RectTransform)canvas.transform;
        if (sharedMonitors.Count > 0 && VisibleBounds(root, menu, out Rect b))
        {
            RectInt screen = UnderBars(sharedMonitors.OrderByDescending(m => Overlap(win, m)).First());
            Rect area = VisibleArea(root.rect, win, screen);
            const float margin = 8f;
            float Fit(float min, float max, float lo, float hi, bool high) =>
                max - min > hi - lo - 2f * margin ? (high ? hi - margin - max : 0f)
                : min < lo + margin ? lo + margin - min : max > hi - margin ? hi - margin - max : 0f;
            Vector3 s = new Vector3(Fit(b.xMin, b.xMax, area.xMin, area.xMax, false), Fit(b.yMin, b.yMax, area.yMin, area.yMax, true), 0f);
            var parent = menu.parent as RectTransform;
            if (parent != null && parent != root) s = parent.InverseTransformVector(root.TransformVector(s));
            shift = new Vector2(Mathf.Round(s.x), Mathf.Round(s.y));
        }
        if (!fresh) shiftCache[menu] = (now, shift);
        return shift;
    }

    static List<RectInt> bars = new();
    static float barsAt = -10f;

    /// <summary><paramref name="monitor"/> without the bars along its top: they cover what is behind them.</summary>
    public static RectInt UnderBars(RectInt monitor)
    {
        if (Time.unscaledTime - barsAt > 2f)
        {
            barsAt = Time.unscaledTime;
            bars = WindowManager.Instance.GetTopBars();
        }
        int top = monitor.y;
        foreach (var bar in bars)
            if (bar.y < monitor.y + 4 && bar.yMax > top && bar.yMax < monitor.center.y && bar.center.x >= monitor.x && bar.center.x < monitor.xMax)
                top = bar.yMax;
        return new RectInt(monitor.x, top, monitor.width, monitor.yMax - top);
    }

    /// <summary>The monitor with most of <paramref name="win"/> (false: none known).</summary>
    public static bool MonitorOf(RectInt win, out RectInt monitor)
    {
        monitor = default;
        var wm = WindowManager.Instance;
        if (wm == null) return false;
        float now = Time.unscaledTime;
        if (now - sharedMonitorsAt > 2f)
        {
            sharedMonitorsAt = now;
            wm.QueryMonitors();
            sharedMonitors = wm.GetAllMonitors().Values.ToList();
        }
        if (sharedMonitors.Count == 0) return false;
        monitor = sharedMonitors.OrderByDescending(m => Overlap(win, m)).First();
        return true;
    }

    static int Overlap(RectInt a, RectInt b)
    {
        int w = Mathf.Min(a.x + a.width, b.x + b.width) - Mathf.Max(a.x, b.x);
        int h = Mathf.Min(a.y + a.height, b.y + b.height) - Mathf.Max(a.y, b.y);
        return w > 0 && h > 0 ? w * h : 0;
    }

    /// <summary>Keeps <paramref name="menu"/> on screen too (menus made at runtime, like a copy of a tracked one).</summary>
    public static void Track(RectTransform menu)
    {
        if (menu == null) return;
        foreach (var p in FindObjectsByType<SettingsMenuPosition>(FindObjectsInactive.Include, FindObjectsSortMode.None))
        {
            if (p.menus.Any(m => m.settingsMenu == menu)) continue;
            p.menus.Add(new MenuEntry { settingsMenu = menu, originalX = menu.anchoredPosition.x, originalY = menu.anchoredPosition.y, lastApplied = menu.anchoredPosition });
            return;
        }
    }

    void RefreshMonitors()
    {
        WindowManager.Instance.QueryMonitors();
        monitorRects = WindowManager.Instance.GetAllMonitors().Values.ToList();
    }

    RectInt GetBestMonitor(RectInt win)
    {
        int idx = 0;
        float maxArea = 0;
        for (int i = 0; i < monitorRects.Count; i++)
        {
            float a = OverlapArea(win, monitorRects[i]);
            if (a > maxArea) { maxArea = a; idx = i; }
        }
        return monitorRects[idx];
    }

    int OverlapArea(RectInt a, RectInt b)
    {
        int x1 = Mathf.Max(a.x, b.x);
        int x2 = Mathf.Min(a.x + a.width, b.x + b.width);
        int y1 = Mathf.Max(a.y, b.y);
        int y2 = Mathf.Min(a.y + a.height, b.y + b.height);
        int w = x2 - x1;
        int h = y2 - y1;
        return (w > 0 && h > 0) ? w * h : 0;
    }
}