using UnityEngine;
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

        bool atRightEdge = winRect.x + winRect.width >= (screen.x + screen.width - edgeMargin);
        if (!initedEdge) { lastAtRightEdge = atRightEdge; initedEdge = true; }
        lastAtRightEdge = atRightEdge;

        // menus at their side of the avatar, then each canvas's menus shifted together so that what they show
        // (panels hanging off their side included) stays inside the window: mirrored to the left of the avatar,
        // the instances panel hung out of the window's left edge and was cut off
        foreach (var group in menus.Where(m => m.settingsMenu).GroupBy(m => m.settingsMenu.GetComponentInParent<Canvas>()?.rootCanvas))
        {
            var entries = group.ToList();
            float shift = group.Key != null ? ShiftIntoCanvas(group.Key, entries, atRightEdge) : 0f;
            foreach (var m in entries)
            {
                Vector2 target = new Vector2((atRightEdge ? -m.originalX : m.originalX) + shift, m.originalY);
                // (moved by something else since: leave it alone, as before)
                if (m.lastApplied != target && m.settingsMenu.anchoredPosition == m.lastApplied)
                {
                    m.settingsMenu.anchoredPosition = target;
                    m.lastApplied = target;
                }
            }
        }
    }

    [Header("Keep inside the window (pixels)")]
    public float windowMargin = 8f;

    /// <summary>Horizontal shift (in the menus' parent units) that keeps the active menus of a canvas inside it.</summary>
    float ShiftIntoCanvas(Canvas canvas, List<MenuEntry> entries, bool atRightEdge)
    {
        var root = (RectTransform)canvas.transform;
        Rect area = root.rect;
        float xMin = float.PositiveInfinity, xMax = float.NegativeInfinity;
        foreach (var m in entries)
        {
            var menu = m.settingsMenu;
            if (!menu.gameObject.activeInHierarchy) continue;
            // the bounds where the menu is, moved to where it goes (unshifted)
            Bounds b = RectTransformUtility.CalculateRelativeRectTransformBounds(root, menu);
            float targetX = atRightEdge ? -m.originalX : m.originalX;
            var parent = menu.parent as RectTransform;
            float offset = targetX - menu.anchoredPosition.x;
            if (parent != null && parent != root)
                offset = root.InverseTransformVector(parent.TransformVector(new Vector3(offset, 0f, 0f))).x;
            xMin = Mathf.Min(xMin, b.min.x + offset);
            xMax = Mathf.Max(xMax, b.max.x + offset);
        }
        if (float.IsInfinity(xMin) || xMax - xMin > area.width - 2f * windowMargin)
            return 0f;
        float shift = 0f;
        if (xMin < area.xMin + windowMargin) shift = area.xMin + windowMargin - xMin;
        else if (xMax > area.xMax - windowMargin) shift = area.xMax - windowMargin - xMax;
        // canvas units to the menus' parent units (the menus of a canvas share a parent scale here)
        var anyParent = entries[0].settingsMenu.parent as RectTransform;
        if (anyParent != null && anyParent != root)
            shift = anyParent.InverseTransformVector(root.TransformVector(new Vector3(shift, 0f, 0f))).x;
        return Mathf.Round(shift);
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