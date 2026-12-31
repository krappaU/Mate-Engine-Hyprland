using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using APIs.Wayland;
using UnityEngine;

/// <summary>
/// What every desktop needs that can tell about its windows: her own surface (WaylandLayerHost), which workspace she
/// belongs to, and the queries about a list of windows. The desktop's own class (KWinManager, CinnamonManager, NiriManager) fills in the list with
/// <see cref="Publish"/>, from any thread, and the pointer.
/// </summary>
public abstract class DesktopWindowManager : IWindowManagerImplementation, IDisposable
{
    protected sealed class Window
    {
        public IntPtr Id;
        public string Key;            // the desktop's own name for it
        public string Class = "", Title = "";
        public int Pid;
        public RectInt Rect;          // with its title bar
        public bool Hidden, Fullscreen, Maximized, Floating, Dock;
        public string[] Workspaces;   // null: on all of them
        public DateTime DroppedAt;    // when the user let go of it after dragging it, where the desktop tells (UTC)
    }

    protected sealed class Desktop
    {
        public Window[] Windows = Array.Empty<Window>(); // bottom to top, without the app's own
        public string Workspace = "";                    // the one shown (the focused one)
        public Dictionary<string, string> ShownOn;       // by monitor, where each shows its own; else null
        public string[] Workspaces = Array.Empty<string>(); // all there are, if known
        public string Active = "";                       // key of the window with the keyboard focus
        public Dictionary<string, RectInt> WorkAreas = new(); // by monitor (its name, or "x,y"): what bars leave free
    }

    /// <summary>Stands for the bottom edge of a monitor in the window list ("sit on the screen's bottom").</summary>
    public const string ScreenBottomClass = "hyprland.imaginary";

    protected static readonly int OwnPid = Process.GetCurrentProcess().Id;

    readonly object _lock = new();
    readonly Dictionary<string, IntPtr> _ids = new();
    long _nextId = 0x10000;

    volatile Desktop _desktop = new();
    int _version;
    IntPtr _sitsOn;
    string _home;       // her workspace; null: on all of them
    bool _homeKnown;
    string _homeMonitor; // where each monitor has its own workspace: hers
    volatile bool _dragging;

    protected volatile bool PointerKnown;
    public bool KnowsPointer => PointerKnown || LayerInput.HasGlobalPosition;
    Vector2Int _pointer;

    public bool GetDesktopPointer(out Vector2Int position)
    {
        lock (_lock) position = _pointer;
        return PointerKnown;
    }

    protected static WaylandLayerHost Host => WaylandLayerHost.Active ? WaylandLayerHost.Instance : null;

    protected static bool OnAllWorkspaces => SaveLoadHandler.Instance.data.hyprlandShowOnAllWorkspaces;

    protected static void Log(string message) => Console.WriteLine("[desktop] " + message);

    public abstract void Dispose();

    #region From the desktop

    protected IntPtr IdOf(string key)
    {
        lock (_lock)
        {
            if (!_ids.TryGetValue(key, out var id))
                _ids[key] = id = new IntPtr(_nextId++);
            return id;
        }
    }

    protected string KeyOf(IntPtr id) => _desktop.Windows.FirstOrDefault(w => w.Id == id)?.Key;

    protected void Publish(Desktop desktop)
    {
        var monitor = HerMonitor;
        lock (_lock)
        {
            var keys = new HashSet<string>(desktop.Windows.Select(w => w.Key));
            foreach (var gone in _ids.Keys.Where(k => !keys.Contains(k)).ToList())
                _ids.Remove(gone);
            _desktop = desktop;
            if (!_homeKnown)
            {
                _homeKnown = true;
                _home = ShownAt(monitor);
            }
            // the window she sits on went to another workspace: she goes with it
            if (_sitsOn != IntPtr.Zero && Find(_sitsOn) is { Dock: false } seat)
                _home = HomeOn(seat);
            // hers was removed, or went to another monitor without her
            else if (_home != null && (desktop.Workspaces.Length > 0 && !desktop.Workspaces.Contains(_home) ||
                                       desktop.ShownOn != null && desktop.ShownOn.Any(s => s.Value == _home && s.Key != monitor)))
                _home = ShownAt(monitor);
        }
        Interlocked.Increment(ref _version);
        UpdateVisibility();
    }

    protected void SetPointer(Vector2Int position)
    {
        lock (_lock) _pointer = position;
        PointerKnown = true;
    }

    string HerMonitor => Host is { } host ? MonitorAt(CenterOf(host.Rect)).Name : null;

    /// <summary>The workspace a monitor shows.</summary>
    string ShownAt(string monitor) =>
        _desktop is var d && d.ShownOn != null && monitor != null && d.ShownOn.TryGetValue(monitor, out var workspace) ? workspace : _desktop.Workspace;

    static bool Shows(Desktop desktop, string workspace) =>
        workspace == null || (desktop.ShownOn?.ContainsValue(workspace) ?? workspace == desktop.Workspace);

    string HomeOn(Window window) => window.Workspaces == null ? null :
        window.Workspaces.Contains(_desktop.Workspace) ? _desktop.Workspace : window.Workspaces.FirstOrDefault();

    /// <summary>
    /// A layer surface is on every workspace: she shows only while hers does. Always while she is dragged: she is carried to
    /// the other workspace, and without her surface nobody would hear of the button's release.
    /// </summary>
    void UpdateVisibility()
    {
        bool visible;
        var monitor = _desktop.ShownOn != null ? HerMonitor : null;
        lock (_lock)
        {
            // she went to another monitor by herself, to what that shows
            if (monitor != _homeMonitor && !_dragging && _homeKnown && _sitsOn == IntPtr.Zero)
            {
                if (_homeMonitor != null) _home = ShownAt(monitor);
                _homeMonitor = monitor;
            }
            visible = _dragging || !_homeKnown || OnAllWorkspaces || Shows(_desktop, _home);
        }
        Host?.SetVisible(visible);
    }

    #endregion

    #region Her surface

    public bool IsDragging
    {
        get => _dragging;
        set
        {
            var dropped = _dragging && !value;
            _dragging = value;
            if (!dropped) return;
            if (_sitsOn == IntPtr.Zero) ComeHere();
            else UpdateVisibility();
        }
    }

    void ComeHere()
    {
        var monitor = HerMonitor;
        lock (_lock)
            _home = ShownAt(monitor);
        UpdateVisibility();
    }

    public void BringAvatarToCurrentWorkspace()
    {
        if (_sitsOn == IntPtr.Zero) ComeHere();
        else UpdateVisibility();
    }

    // (AvatarWindowHandler repeats this every frame)
    public void SetSnapedWindow(IntPtr window)
    {
        if (window != _sitsOn)
        {
            var monitor = HerMonitor;
            lock (_lock)
            {
                _sitsOn = window;
                _home = Find(window) is { Dock: false } seat ? HomeOn(seat) : ShownAt(monitor);
            }
        }
        UpdateVisibility(); // (the "show on all workspaces" setting may have changed)
    }

    public void SetWindowPosition(Vector2Int position) => Host?.SetPosition(position);
    public Vector2Int GetWindowPosition() => Host?.Position ?? Vector2Int.zero;
    public void SetWindowSize(Vector2Int size) => Screen.SetResolution(size.x, size.y, false); // (its frames' size, too)
    public void SetTopmost(bool topmost) => Host?.SetTopmost(topmost);
    public void SetUnityWindow(IntPtr unityWindow) { }

    static bool IsHers(IntPtr window) => window == IntPtr.Zero || window == NativeWayland.AvatarHandle;

    public Vector2Int GetMousePosition()
    {
        // the events of her own surface are exact, and go on during a drag wherever the pointer is
        if (LayerInput.HasGlobalPosition && (!_dragging || Time.unscaledTime - LayerInput.LastMotionTime < 0.05f || !PointerKnown))
            return LayerInput.GlobalPosition;
        if (!PointerKnown) return LayerInput.GlobalPosition; // (where it was last seen on her)
        lock (_lock) return _pointer;
    }

    #endregion

    #region Monitors

    public List<(IntPtr Id, RectInt Rect)> GetAllMonitors() =>
        Host?.Outputs.Select((o, i) => (new IntPtr(i + 1), o.Rect)).ToList() ?? new List<(IntPtr, RectInt)>();

    public Vector2Int GetTotalDisplaySize()
    {
        var all = GetAllMonitors();
        return all.Count == 0 ? Vector2Int.zero
            : new Vector2Int(all.Max(m => m.Rect.xMax) - all.Min(m => m.Rect.xMin), all.Max(m => m.Rect.yMax) - all.Min(m => m.Rect.yMin));
    }

    (string Name, RectInt Rect) MonitorAt(Vector2Int point)
    {
        (string Name, RectInt Rect) best = default;
        long distance = long.MaxValue;
        foreach (var (name, r) in Host?.Outputs ?? Enumerable.Empty<(string Name, RectInt Rect)>())
        {
            long dx = Math.Max(0, Math.Max(r.xMin - point.x, point.x - (r.xMax - 1))), dy = Math.Max(0, Math.Max(r.yMin - point.y, point.y - (r.yMax - 1)));
            if (dx * dx + dy * dy >= distance) continue;
            distance = dx * dx + dy * dy;
            best = (name, r);
        }
        return best;
    }

    RectInt WorkArea(Desktop desktop, (string Name, RectInt Rect) monitor) =>
        monitor.Name != null && (desktop.WorkAreas.TryGetValue(monitor.Name, out var work) ||
                                 desktop.WorkAreas.TryGetValue($"{monitor.Rect.x},{monitor.Rect.y}", out work)) ? work : monitor.Rect;

    static Vector2Int CenterOf(RectInt r) => new(r.x + r.width / 2, r.y + r.height / 2);

    #endregion

    #region Windows

    Window Find(IntPtr window) => Array.Find(_desktop.Windows, w => w.Id == window);

    static bool On(Window window, string workspace) => window.Workspaces == null || workspace == null || window.Workspaces.Contains(workspace);

    static bool Shows(Desktop desktop, Window window) => window.Workspaces == null || window.Workspaces.Any(w => Shows(desktop, w));

    public int GetWindowPid(IntPtr window) => IsHers(window) ? OwnPid : Find(window)?.Pid ?? -1;
    public List<IntPtr> FindWindowsByPid(int targetPid) => _desktop.Windows.Where(w => w.Pid == targetPid).Select(w => w.Id).ToList();
    public List<IntPtr> GetAllWindows() => _desktop.Windows.Select(w => w.Id).ToList();
    public bool IsWindowVisible(IntPtr window) => IsHers(window) ? Host?.Visible ?? false : IsScreenBottom(window) || Find(window) is { Hidden: false };
    public bool IsWindowFullscreen(IntPtr window) => Find(window)?.Fullscreen ?? false;
    public bool IsWindowMaximized(IntPtr window) => Find(window)?.Maximized ?? false;
    public bool IsDesktop(IntPtr window) => false; // (not in the list)
    public bool IsDock(IntPtr window) => IsScreenBottom(window) || (Find(window)?.Dock ?? false);
    public string GetClassName(IntPtr window) => IsScreenBottom(window) ? ScreenBottomClass : Find(window)?.Class ?? "";
    public string GetWindowTitle(IntPtr window) => Find(window)?.Title ?? "";
    public IntPtr GetActiveWindow() => _desktop is var d ? Array.Find(d.Windows, w => w.Key == d.Active)?.Id ?? IntPtr.Zero : IntPtr.Zero;
    public Vector2Int GetWindowSize(IntPtr window) => GetWindowRect(window, out var rect) ? rect.size : Host?.Size ?? Vector2Int.zero;
    public bool GetFullWindowRect(IntPtr window, out RectInt rect) => GetWindowRect(window, out rect);

    public bool GetWindowRect(IntPtr window, out RectInt rect)
    {
        rect = default;
        if (IsHers(window))
        {
            if (Host is not { } host) return false;
            rect = host.Rect;
            return true;
        }
        if (IsScreenBottom(window))
        {
            var outputs = Host?.Outputs;
            int i = (int)(window.ToInt64() - ScreenBottomIds);
            if (outputs == null || i >= outputs.Count) return false;
            var m = outputs[i].Rect;
            rect = new RectInt(m.x, m.yMax - 2, m.width, 100);
            return true;
        }
        if (Find(window) is not { } found) return false;
        rect = found.Rect;
        if (found.Dock)
        {
            // a floating panel's window is taller than the panel shows: it begins where the space for windows ends
            var monitor = MonitorAt(CenterOf(rect));
            var work = WorkArea(_desktop, monitor);
            if (work.yMax < monitor.Rect.yMax && work.yMax > rect.y && work.yMax < rect.yMax)
                rect = new RectInt(rect.x, work.yMax, rect.width, rect.yMax - work.yMax);
        }
        return true;
    }

    // --- the bottom edges of the monitors ---
    const long ScreenBottomIds = 0x100;

    static bool IsScreenBottom(IntPtr window) => window.ToInt64() is >= ScreenBottomIds and < ScreenBottomIds + 64;

    /// <summary>The windows of a workspace, or (null) all that show.</summary>
    List<IntPtr> Stacking(string workspace)
    {
        var desktop = _desktop;
        var stacking = new List<IntPtr>();
        foreach (var w in desktop.Windows)
        {
            if (w.Hidden || !(workspace == null ? Shows(desktop, w) : On(w, workspace))) continue;
            // a panel along the top or a side is nothing to sit on
            if (w.Dock && (w.Rect.y <= MonitorAt(CenterOf(w.Rect)).Rect.y || w.Rect.height > w.Rect.width)) continue;
            stacking.Add(w.Id);
        }
        // (last: a window that reaches down to the edge doesn't cover it, she is drawn above windows)
        if (SaveLoadHandler.Instance.data.allowHyprlandMonitorSitting)
            for (int i = 0; i < (Host?.Outputs.Count ?? 0); i++)
                stacking.Add(new IntPtr(ScreenBottomIds + i));
        return stacking;
    }

    /// <summary>The windows around her, bottom to top: those of her workspace.</summary>
    public List<IntPtr> GetClientStackingList()
    {
        string workspace;
        var monitor = HerMonitor;
        lock (_lock)
            workspace = _home == null || (OnAllWorkspaces && _sitsOn == IntPtr.Zero) ? ShownAt(monitor) : _home;
        return Stacking(workspace);
    }

    public List<IntPtr> GetVisibleStackingList() => Stacking(null);

    public RectInt[] GetTopBars()
    {
        var desktop = _desktop;
        var bars = new List<RectInt>();
        foreach (var w in desktop.Windows)
        {
            if (!w.Dock || w.Hidden) continue;
            var monitor = MonitorAt(CenterOf(w.Rect));
            // (one that reserves no space hides by itself, or windows go under it)
            int reserved = WorkArea(desktop, monitor).y - monitor.Rect.y;
            if (reserved <= 0 || !WindowManager.IsTopBar(w.Rect, monitor.Rect)) continue;
            bars.Add(new RectInt(w.Rect.x, w.Rect.y, w.Rect.width, Math.Min(w.Rect.height, reserved)));
        }
        return bars.ToArray();
    }

    public int BorderSize => 0; // (their rectangles are with it)
    public virtual bool WatchWindows { set { } } // (every change comes by itself)
    public int WindowsVersion => Volatile.Read(ref _version);
    public virtual bool CanMoveWindows => false;
    public virtual void MoveFloatingWindow(IntPtr window, Vector2Int position) { }

    public List<WindowManager.FloatingWindow> GetFloatingWindows()
    {
        var found = new List<WindowManager.FloatingWindow>();
        if (Host is not { Visible: true } host) return found;
        var desktop = _desktop;
        var monitor = MonitorAt(CenterOf(host.Rect));
        var area = WorkArea(desktop, monitor);
        foreach (var w in desktop.Windows)
        {
            if (!w.Floating || w.Hidden || w.Dock || w.Fullscreen || w.Maximized || !Shows(desktop, w) ||
                MonitorAt(CenterOf(w.Rect)).Name != monitor.Name) continue;
            found.Add(new WindowManager.FloatingWindow
            {
                Id = w.Id,
                DroppedAt = w.DroppedAt,
                Client = w.Rect,
                Frame = new Rect(w.Rect.x, w.Rect.y, w.Rect.width, w.Rect.height),
                Work = new Rect(area.x, area.y, area.width, area.height),
            });
        }
        return found;
    }

    #endregion
}
