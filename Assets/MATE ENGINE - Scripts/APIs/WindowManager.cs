using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using Debug = UnityEngine.Debug;
using APIs.Hyprland;
using APIs.Wayland;

/// <summary>
/// Where the avatar's window is, the monitors, the pointer and other apps' windows, for the rest of the app. The avatar is
/// a layer surface (<see cref="WaylandLayerHost"/>). What ordinary Wayland clients can't know or do (other windows, the
/// pointer outside of her) comes from an <see cref="IWindowManagerImplementation"/> for the desktop she runs on; without
/// one, only her own surface is known and moved.
/// </summary>
public class WindowManager : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, IPointerEnterHandler, IPointerExitHandler
{
    public static WindowManager Instance;

    /// <summary>Stands for the avatar's window in the calls below.</summary>
    public IntPtr UnityWindow => _unityWindow;
    private IntPtr _unityWindow;

    private IWindowManagerImplementation _windowManagerImplementation;
    private Dictionary<IntPtr, RectInt> _monitors;

    private Vector2Int _initialMousePos;
    private Vector2Int _initialWindowPos;
    private volatile bool _isDragging;
    private bool _dontUpdateCursor;
    private bool _closing;

    #region Unity Events

    private void OnEnable()
    {
        // Only one single living instance is allowed
        if (Instance)
        {
            if (Instance != this)
                Destroy(this);
            return;
        }
        Instance = this;
    }

    private Vector2 _lastPos;
    private float _nextDragLog;
    private bool _startSizeSet;

    /// <summary>Dragging moves the window up and down only (she hides at a side edge).</summary>
    public bool HoldDragX { get; set; }

    private void Update()
    {
        UpdateLayerCursor();
#if !UNITY_EDITOR
        if (!_startSizeSet && _windowManagerImplementation is not HyprlandManager) // (that does it itself)
        {
            _startSizeSet = true;
            if (SaveLoadHandler.Instance.data.windowSizeState switch
                {
                    SaveLoadHandler.SettingsData.WindowSizeState.Normal => new Vector2Int(1536, 1024),
                    SaveLoadHandler.SettingsData.WindowSizeState.Big => new Vector2Int(2048, 1536),
                    SaveLoadHandler.SettingsData.WindowSizeState.Small => new Vector2Int(768, 512),
                    _ => Vector2Int.zero,
                } is { x: > 0 } size)
                SetWindowSize(size);
        }
#endif
        if (_isDragging)
        {
            var currentMousePos = GetMousePosition();
            var delta = currentMousePos - _initialMousePos;
            var newPos = _initialWindowPos + delta;
            // sitting on a window: AvatarWindowHandler keeps the seat on its top edge and the drag only slides the
            // avatar along it (it stands up once the cursor moves away vertically). Moving it back to the cursor's
            // height here made it stand up and sit down again over and over, e.g. at the top of the screen.
            if (_sittingOn != IntPtr.Zero)
                newPos.y = GetWindowPosition().y;
            // hiding at a side edge: AvatarHideHandler keeps her hand on it
            if (HoldDragX)
                newPos.x = GetWindowPosition().x;
            if (WaylandLayerHost.DebugLog && Time.unscaledTime >= _nextDragLog)
            {
                _nextDragLog = Time.unscaledTime + 0.1f;
                WaylandLayerHost.Log($"dragging: mouse {currentMousePos} (layer {(LayerInput.HasGlobalPosition ? LayerInput.GlobalPosition.ToString() : "-")}, age {Time.unscaledTime - LayerInput.LastMotionTime:F2}s), window -> {newPos}");
            }
            if (newPos == _lastPos) return;
            SetWindowPosition(newPos);
            _lastPos = newPos;
        }
    }

    private void Awake()
    {
        _unityWindow = NativeWayland.AvatarHandle;
#if !UNITY_EDITOR // (in the editor there is no surface, and Hyprland's window of this process is the editor's)
        if (NativeWayland.IsHyprland)
        {
            _windowManagerImplementation = Singleton<HyprlandManager>.Instance;
            _windowManagerImplementation.SetUnityWindow(_unityWindow);
        }
        if (!SaveLoadHandler.Instance.safeMode && WaylandLayerHost.Create() == null)
        {
            ShowError("The layer-shell presenter could not start; Unity's own window stays visible.");
            if (!NativeWayland.IsHyprland)
            {
                GtkHelper.ShowMessage("MateEngine can't run on this desktop yet.",
                    "She is drawn on a Wayland layer surface (wlr-layer-shell), which this desktop doesn't offer. GNOME doesn't have it, for example.");
                Application.Quit(12);
            }
        }
        // (after the presenter: they tell that where to start)
        if (NativeWayland.IsKde) _windowManagerImplementation = new KWinManager();
        else if (NativeWayland.IsCinnamon) _windowManagerImplementation = new CinnamonManager();
        else if (NativeWayland.IsNiri) _windowManagerImplementation = new NiriManager();
#endif
        QueryMonitors();
        print($"{GetType()} initialization completed (presenter {WaylandLayerHost.Active}).");
    }

    private void OnApplicationQuit() => Dispose();
    private void OnDestroy() => Dispose();

    private void Dispose()
    {
        if (_closing || Instance != this) return;
        _closing = true;
        if (_windowManagerImplementation is IDisposable disposable)
            disposable.Dispose();
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        if (WaylandLayerHost.DebugLog) WaylandLayerHost.Log($"drag start at {GetMousePosition()}, window {GetWindowPosition()}");
        _initialMousePos = GetMousePosition();
        _initialWindowPos = GetWindowPosition();
        _isDragging = true;
        if (_windowManagerImplementation != null)
            _windowManagerImplementation.IsDragging = true;
    }

    /// <summary>
    /// The avatar is being moved by code (she floats somewhere by herself): the window manager integration treats it
    /// like a drag, and its end like a drop (on Hyprland she then belongs to the workspace shown where she landed).
    /// </summary>
    public void SetMovedByCode(bool moving)
    {
        if (_windowManagerImplementation != null && !_isDragging)
            _windowManagerImplementation.IsDragging = moving;
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        _isDragging = false;
        if (_windowManagerImplementation != null)
            _windowManagerImplementation.IsDragging = false;
    }

    public void OnPointerEnter(PointerEventData eventData) => _dontUpdateCursor = false;

    public void OnPointerExit(PointerEventData eventData) => _dontUpdateCursor = true;

    /// <summary>Native Wayland: the presenter sets the cursor shape of the layer surface.</summary>
    private void UpdateLayerCursor()
    {
        var host = WaylandLayerHost.Instance;
        if (!host) return;
        if (_isDragging)
            host.SetCursor(MEWayland.CursorGrabbing);
        else if (LayerInput.PointerInside && !_dontUpdateCursor)
            host.SetCursor(MEWayland.CursorGrab);
        else
            host.SetCursor(MEWayland.CursorDefault);
    }

    private void ShowError(string error)
    {
        Console.WriteLine($"\u001b[31m{GetType().Name}: {error}\u001b[0m");
    }

    #endregion

    #region Her window

    public bool GetWindowPosition(out int x, out int y)
    {
        var result = GetWindowPosition();
        x = result.x;
        y = result.y;
        return result != Vector2Int.zero;
    }

    public Vector2Int GetWindowPosition()
    {
        if (_windowManagerImplementation != null)
            return _windowManagerImplementation.GetWindowPosition();
        return WaylandLayerHost.Active ? WaylandLayerHost.Instance.Position : Vector2Int.zero;
    }

    public void SetWindowPosition(int x, int y) => SetWindowPosition(new Vector2Int(x, y));

    public void SetWindowPosition(Vector2Int position)
    {
        if (_windowManagerImplementation != null)
            _windowManagerImplementation.SetWindowPosition(position);
        else if (WaylandLayerHost.Active)
            WaylandLayerHost.Instance.SetPosition(position);
    }

    public void SetWindowPositionMonitorRelative(int monitorIndex, Vector2Int relativePos)
    {
        if (_monitors == null || _monitors.Count == 0)
            QueryMonitors();

        if (monitorIndex < 0 || monitorIndex >= _monitors?.Count)
            return;

        if (_monitors == null) return;
        var monitorRect = _monitors.ElementAt(monitorIndex);

        var absolutePos = new Vector2Int(
            monitorRect.Value.x + relativePos.x,
            monitorRect.Value.y + relativePos.y
        );

        SetWindowPosition(absolutePos);
    }
    
    // the window the avatar sits on (AvatarWindowHandler keeps the avatar "transient for" it while sitting)
    private IntPtr _sittingOn;

    public void SetTransientFor(IntPtr parentWindow)
    {
        _sittingOn = parentWindow;
        if (_closing) return;
        _windowManagerImplementation?.SetSnapedWindow(parentWindow);
    }

    public bool GetWindowSize(out float x, out float y)
    {
        var result = GetWindowSize();
        x = result.x;
        y = result.y;
        return result != Vector2.zero;
    }

    public Vector2 GetWindowSize(IntPtr window = default)
    {
        if (_windowManagerImplementation != null)
            return _windowManagerImplementation.GetWindowSize(window);
        return (window == IntPtr.Zero || window == _unityWindow) && WaylandLayerHost.Active ? WaylandLayerHost.Instance.Size : Vector2.zero;
    }

    public void SetWindowSize(int x, int y) => SetWindowSize(new Vector2Int(x, y));

    public void SetWindowSize(Vector2Int size)
    {
        if (_windowManagerImplementation != null)
            _windowManagerImplementation.SetWindowSize(size);
#if !UNITY_EDITOR
        else
            Screen.SetResolution(size.x, size.y, false); // (Wayland clients size their own windows)
#endif
    }

    public void SetTopmost(bool topmost = true)
    {
#if !UNITY_EDITOR
        if (_windowManagerImplementation != null)
            _windowManagerImplementation.SetTopmost(topmost);
        else if (WaylandLayerHost.Active)
            WaylandLayerHost.Instance.SetTopmost(topmost);
#endif
    }

    /// <summary>Brings her to the workspace being looked at (her surface is always on top of its layer).</summary>
    public void RaiseWindow()
    {
        _windowManagerImplementation?.BringAvatarToCurrentWorkspace();
    }

    #endregion

    #region Pointer and keyboard

    public Vector2Int GetMousePosition()
    {
        GetMousePosition(out var position);
        return position;
    }

    /// <summary>The pointer's position on the desktop; false when it isn't known (it is over another app's window).</summary>
    public bool GetMousePosition(out Vector2Int position)
    {
        if (_windowManagerImplementation != null)
        {
            position = _windowManagerImplementation.GetMousePosition();
            return _windowManagerImplementation.KnowsPointer;
        }
        position = LayerInput.GlobalPosition; // (where it was last, if it isn't known)
        return LayerInput.HasGlobalPosition;
    }

    /// <summary>The pointer as the desktop tells it, wherever it is (false: it doesn't), not from her surface's events.</summary>
    public bool GetDesktopPointer(out Vector2Int position)
    {
        position = default;
        return _windowManagerImplementation != null && _windowManagerImplementation.GetDesktopPointer(out position);
    }

    // Wayland has no global button or keyboard state: these are what her own surface gets.
    public bool GetMouseButton(KeyCode button) => MEInput.GetKey(button);

    public bool IsAnyKeyDown() => MEInput.anyKeyDown;

    #endregion

    #region Monitors

    public void QueryMonitors()
    {
        _monitors ??= new Dictionary<IntPtr, RectInt>();
        _monitors.Clear();

        if (SaveLoadHandler.Instance.safeMode)
        {
            _monitors.Add(IntPtr.Zero, new RectInt(0, 0, Screen.currentResolution.width, Screen.currentResolution.height));
            return;
        }

        if (WaylandLayerHost.Active)
        {
            // the outputs the layer surface can be placed on, in global layout coordinates
            var outputs = WaylandLayerHost.Instance.Outputs;
            for (int i = 0; i < outputs.Count; i++)
                _monitors[new IntPtr(i + 1)] = outputs[i].Rect;
            return;
        }

        if (_windowManagerImplementation == null) return;
        try
        {
            foreach (var m in _windowManagerImplementation.GetAllMonitors())
                _monitors[m.Id] = m.Rect;
        }
        catch (Exception e)
        {
            ShowError($"Monitors are not known yet: {e.Message}");
        }
    }

    public RectInt GetMonitorRectFromPoint(Vector2Int point)
    {
        foreach (var mon in _monitors.Values)
        {
            if (mon.Contains(point)) return mon;
        }
        return RectInt.zero;
    }

    /// <summary>The monitor containing the point, or the one closest to it (RectInt.zero only without monitors).</summary>
    public RectInt GetNearestMonitorRect(Vector2Int point)
    {
        var best = RectInt.zero;
        var bestDistance = long.MaxValue;
        foreach (var mon in _monitors.Values)
        {
            if (mon.Contains(point)) return mon;
            long dx = Math.Max(0, Math.Max(mon.xMin - point.x, point.x - (mon.xMax - 1)));
            long dy = Math.Max(0, Math.Max(mon.yMin - point.y, point.y - (mon.yMax - 1)));
            var distance = dx * dx + dy * dy;
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = mon;
            }
        }
        return best;
    }

    public IntPtr GetMonitorFromWindow(IntPtr window = default)
    {
        var monRect = GetMonitorRectFromWindow(window);
        foreach (var kvp in _monitors.Where(kvp => kvp.Value == monRect))
        {
            return kvp.Key;
        }
        
        throw new KeyNotFoundException($"No such monitor includes the center point of that window.");
    }

    public RectInt GetMonitorRectFromWindow(IntPtr window = default)
    {
        if (!GetWindowRect(window, out var winRect)) return new RectInt();
    
        var center = new Vector2Int(winRect.x + winRect.width / 2, winRect.y + winRect.height / 2);
        var resultBasedOnWindowCenterPnt = GetMonitorRectFromPoint(center);
    
        if (resultBasedOnWindowCenterPnt == RectInt.zero)
        {
            Dictionary<float, RectInt> overlapMonitors = new();
            foreach (var mon in _monitors.Values)
            {
                if (mon.Overlaps(winRect))
                {
                    float xMin = Mathf.Max(mon.xMin, winRect.xMin);
                    float yMin = Mathf.Max(mon.yMin, winRect.yMin);
                    float xMax = Mathf.Min(mon.xMax, winRect.xMax);
                    float yMax = Mathf.Min(mon.yMax, winRect.yMax);

                    float overlapWidth = Mathf.Max(0f, xMax - xMin);
                    float overlapHeight = Mathf.Max(0f, yMax - yMin);
                    overlapMonitors.TryAdd(overlapWidth * overlapHeight, mon);
                }
            }

            if (overlapMonitors.Count > 0)
            {
                return overlapMonitors[overlapMonitors.Keys.Max()];
            }
        
            return RectInt.zero; 
        }
        return resultBasedOnWindowCenterPnt;
    }

    public RectInt GetMonitorFromHandle(IntPtr monitor)
    {
        foreach (var kvp in _monitors.Where(kvp => kvp.Key == monitor))
        {
            return kvp.Value;
        }

        throw new KeyNotFoundException($"No such monitor with that handle.");
    }

    public Vector2 GetTotalDisplaySize()
    {
        if (_windowManagerImplementation != null)
            return _windowManagerImplementation.GetTotalDisplaySize();
        if (_monitors == null || _monitors.Count == 0) return Vector2.zero;
        return new Vector2(_monitors.Values.Max(m => m.xMax) - _monitors.Values.Min(m => m.xMin),
            _monitors.Values.Max(m => m.yMax) - _monitors.Values.Min(m => m.yMin));
    }

    public Dictionary<IntPtr, RectInt> GetAllMonitors() => new(_monitors); // Copy to prevent external modification

    #endregion

    #region Windows

    public int GetWindowPid(IntPtr window)
    {
        if (_windowManagerImplementation != null)
            return _windowManagerImplementation.GetWindowPid(window);
        return window == _unityWindow ? Process.GetCurrentProcess().Id : -1;
    }

    private List<IntPtr> GetAllWindows() => _windowManagerImplementation?.GetAllWindows() ?? new List<IntPtr>();

    public bool GetWindowRect(out RectInt rect) => GetWindowRect(_unityWindow, out rect);

    /// <summary>The whole window (GetWindowRect reports tiled Hyprland windows as just their top strip).</summary>
    public bool GetFullWindowRect(IntPtr window, out RectInt rect)
    {
        if (_windowManagerImplementation != null)
            return _windowManagerImplementation.GetFullWindowRect(window, out rect);
        return GetWindowRect(window, out rect);
    }

    public bool GetWindowRect(IntPtr window, out RectInt rect)
    {
        rect = new RectInt();
        if (_windowManagerImplementation != null)
            return _windowManagerImplementation.GetWindowRect(window, out rect);
        if (window != _unityWindow || !WaylandLayerHost.Active) return false;
        rect = WaylandLayerHost.Instance.Rect;
        return true;
    }

    /// <summary>A window's title ("" when unknown).</summary>
    public string GetWindowTitle(IntPtr window) =>
        _windowManagerImplementation?.GetWindowTitle(window) ?? "";

    /// <summary>
    /// The bars along the top of a monitor (desktop px): on Hyprland its layers there (a panel, not covering the
    /// monitor). The window list leaves Hyprland's top layers out (they can't be sat on).
    /// </summary>
    public List<RectInt> GetTopBars() =>
        _windowManagerImplementation?.GetTopBars().ToList() ?? new List<RectInt>();

    /// <summary>A floating window of another app that is shown on the avatar's monitor (desktop px).</summary>
    public struct FloatingWindow
    {
        public IntPtr Id;
        public RectInt Client;  // what MoveOtherWindow places
        public Rect Frame;      // with its border and title bar
        public Rect Work;       // its monitor without the space bars reserve
        public DateTime DroppedAt; // when the user let go of it after dragging it, on desktops that tell (UTC)
    }

    /// <summary>How wide the border around windows is (Hyprland; their rectangles are without it).</summary>
    public int WindowBorder => _windowManagerImplementation?.BorderSize ?? 0;

    /// <summary>Other apps' floating windows can be told apart and moved.</summary>
    public bool CanMoveOtherWindows => _windowManagerImplementation?.CanMoveWindows ?? false;

    /// <summary>Keeps the window list fresh (asked for many times a second) while <paramref name="on"/>.</summary>
    public void WatchWindows(bool on)
    {
        if (_windowManagerImplementation != null) _windowManagerImplementation.WatchWindows = on;
    }

    /// <summary>Changes whenever the window list did.</summary>
    public int WindowsVersion => _windowManagerImplementation?.WindowsVersion ?? 0;

    public List<FloatingWindow> GetFloatingWindows() =>
        _windowManagerImplementation?.GetFloatingWindows() ?? new List<FloatingWindow>();

    /// <summary>Moves another app's floating window (its client area) to <paramref name="position"/>.</summary>
    public void MoveOtherWindow(IntPtr window, Vector2Int position)
    {
        _windowManagerImplementation?.MoveFloatingWindow(window, position);
    }

    /// <summary>A panel along the top of <paramref name="monitor"/>: at its top, most of its width, not much of its height.</summary>
    public static bool IsTopBar(RectInt bar, RectInt monitor) =>
        Mathf.Abs(bar.y - monitor.y) <= 2 && bar.height > 0 && bar.height < monitor.height / 4 && bar.width >= monitor.width / 2 &&
        bar.x >= monitor.x - 2 && bar.xMax <= monitor.xMax + 2;

    /// <summary>The window the user works in: the one with the keyboard focus (zero when unknown or none).</summary>
    public IntPtr GetActiveWindow() =>
        _windowManagerImplementation?.GetActiveWindow() ?? IntPtr.Zero;

    public string GetClassName(IntPtr window) => _windowManagerImplementation?.GetClassName(window) ?? "";

    public bool IsDesktop(IntPtr window) => _windowManagerImplementation?.IsDesktop(window) ?? false;

    public bool IsDock(IntPtr window) => _windowManagerImplementation?.IsDock(window) ?? false;

    private IntPtr _dock;

    public IntPtr GetDock
    {
        get
        {
            if (_dock == IntPtr.Zero)
                _dock = GetAllWindows().FirstOrDefault(IsDock);
            return _dock;
        }
    }

    public bool IsWindowMaximized(IntPtr window) => _windowManagerImplementation?.IsWindowMaximized(window) ?? false;

    public bool IsWindowFullscreen(IntPtr window) => _windowManagerImplementation?.IsWindowFullscreen(window) ?? false;

    public bool IsWindowVisible(IntPtr window) => _windowManagerImplementation?.IsWindowVisible(window) ?? false;

    /// <summary>
    /// The windows that show anywhere, bottom to top: on Hyprland those of every workspace shown (GetClientStackingList
    /// has the avatar's only); elsewhere the same list.
    /// </summary>
    public List<IntPtr> GetVisibleStackingList() =>
        _windowManagerImplementation?.GetVisibleStackingList() ?? new List<IntPtr>();

    public List<IntPtr> GetClientStackingList() => _windowManagerImplementation?.GetClientStackingList() ?? new List<IntPtr>();

    #endregion
}
