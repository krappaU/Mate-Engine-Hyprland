using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using TMPro;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace APIs.Wayland
{
    /// <summary>
    /// Shows the app through a wlr-layer-shell surface instead of Unity's own window when running as a native
    /// Wayland client. Every frame Unity's back buffer is copied into a render texture, read back asynchronously and
    /// handed to libMEWayland, which presents it and derives the input region from its alpha. Pointer and keyboard
    /// input of that surface is fed to <see cref="LayerInput"/> (and through it to uGUI and <see cref="MEInput"/>).
    ///
    /// Position, layer and visibility can be set from any thread (the Hyprland integration runs on worker threads);
    /// they are applied on the main thread.
    /// </summary>
    [DefaultExecutionOrder(-10000)]
    public class WaylandLayerHost : MonoBehaviour
    {
        public static WaylandLayerHost Instance { get; private set; }

        /// <summary>The presenter is running: Unity's own window should stay hidden.</summary>
        public static bool Active => _active;
        static volatile bool _active;

        /// <summary>
        /// Raised on the main thread when the presenter stops: it could not connect to the compositor again, or its
        /// connection kept failing.
        /// </summary>
        public static event Action Stopped;

        /// <summary>
        /// The window manager's idea of the cursor position (global layout coordinates), used when the compositor
        /// gave the layer surface focus without coordinates. Set by the window manager integration.
        /// </summary>
        public static Func<Vector2Int?> CursorPositionFallback;
        /// <summary>KWin, Cinnamon: she wants the keyboard (a text field is focused), or not anymore.</summary>
        public static Action<bool> KeyboardWanted;
        /// <summary>A monitor came, went, moved or changed its size (<see cref="Outputs"/>).</summary>
        public static Action OutputsChanged;
        const float KeyboardKeptSeconds = 0.25f, KeyboardBackSeconds = 0.5f;
        float _keyboardUntil = -1;

        /// <summary>MATEENGINE_LAYER_DEBUG=1: log the layer surface's input events (except motion).</summary>
        public static readonly bool DebugLog = Environment.GetEnvironmentVariable("MATEENGINE_LAYER_DEBUG") == "1";
        int _debugMotions = 40;

        const string Namespace = "mateengine";
        const int MaxReadbacksInFlight = 3;

        // Only the area around the avatar comes back from the GPU (most of the window is transparent): the content's
        // bounding box of the last frame plus a margin. A full frame every few frames, when the content reaches the
        // edge of the area, and for a moment after input (menus can open anywhere in the window).
        const int ReadMargin = 64;
        const int FullReadEveryFrames = 15;
        const float FullReadAfterInputSeconds = 0.5f;
        static readonly bool PartialReadback = Environment.GetEnvironmentVariable("MATEENGINE_LAYER_FULL_READBACK") != "1";
        RectInt _readRect;
        Vector2Int _readRectFor; // the frame size it is in
        int _framesSinceFullRead = int.MaxValue;
        float _fullReadUntil;
        const float InitialPlacementTimeout = 3f;

        int _mainThread;
        bool _surfaceCreated;
        bool _flip;
        RenderTexture _captureTexture;
        int _readbacksInFlight;
        float _minFrameInterval;
        float _lastCapture;
        readonly MEWayland.Event[] _events = new MEWayland.Event[256];

        LayerBaseInput _baseInput;
        FieldInfo _eventSystemFocus;
        float _nextModuleScan;

        // desired state, written from any thread
        readonly object _lock = new();
        Vector2Int _position;
        bool _positionKnown;
        bool _positionDirty;
        int _layer = MEWayland.LayerOverlay;
        bool _layerDirty;
        bool _topmost = true;
        bool _covered;
        bool _visible = true;
        bool _visibleDirty;
        Vector2Int _size;
        Vector2Int _screenSize; // Screen.width/height, cached for other threads
        float _waitForPlacementUntil;

        // main-thread state
        int _keyboardMode = -1;
        int _inputMode = -1;
        int _cursor = -1;
        string _outputName = string.Empty;
        List<(string Name, RectInt Rect)> _outputs = new();

        // A Wayland protocol error ends the plugin's whole connection: Hyprland sends one for a screen capture of a
        // monitor that was just unplugged (monitors dropping off in deep sleep do that). The presenter then connects
        // again and makes a new surface; it only stops when that keeps failing.
        const int MaxFailures = 5; // within FailureWindow seconds
        const float FailureWindow = 120f;
        static readonly float[] ReconnectDelays = { 0f, 1f, 3f, 10f };
        readonly List<float> _failures = new();
        bool _connected;
        bool _hasScreencopy;
        int _reconnectAttempt;
        float _reconnectAt;

        /// <summary>Starts the presenter. Returns null if it can't run (no plugin, no layer-shell, ...).</summary>
        public static WaylandLayerHost Create()
        {
            if (Instance)
                return Instance;
            var go = new GameObject(nameof(WaylandLayerHost));
            DontDestroyOnLoad(go);
            var host = go.AddComponent<WaylandLayerHost>();
            if (!_active)
            {
                Destroy(go);
                return null;
            }
            return host;
        }

        void Awake()
        {
            _mainThread = Thread.CurrentThread.ManagedThreadId;
            int err;
            try
            {
                err = Connect();
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                Log($"libMEWayland is not available: {e.Message}");
                return;
            }
            if (err != 0)
            {
                Log($"cannot start the layer-shell presenter ({err}): {MEWayland.LastError}");
                return;
            }

            Instance = this;
            _active = true;
            LayerInput.Reset();
            LayerInput.Active = true;
            Application.runInBackground = true;

            // GL reads back bottom-up; MATEENGINE_LAYER_FLIP=0/1 overrides it for other graphics APIs
            var flip = Environment.GetEnvironmentVariable("MATEENGINE_LAYER_FLIP");
            _flip = string.IsNullOrEmpty(flip) ? !SystemInfo.graphicsUVStartsAtTop : flip != "0";
            if (int.TryParse(Environment.GetEnvironmentVariable("MATEENGINE_LAYER_FPS"), out var fps) && fps > 0)
                _minFrameInterval = 1f / fps;

            _baseInput = gameObject.AddComponent<LayerBaseInput>();
            _eventSystemFocus = typeof(EventSystem).GetField("m_HasFocus", BindingFlags.Instance | BindingFlags.NonPublic);
            RefreshOutputs();
            _waitForPlacementUntil = Time.realtimeSinceStartup + InitialPlacementTimeout;
            _screenSize = new Vector2Int(Screen.width, Screen.height);
            Log($"layer-shell presenter started (flip {_flip}, screencopy {MEWayland.mew_has_screencopy() != 0}, " +
                $"cursor-shape {MEWayland.mew_has_cursor_shape() != 0}, outputs {string.Join(", ", _outputs.ConvertAll(o => $"{o.Name} {o.Rect}"))})");
            StartCoroutine(CaptureLoop());
        }

        void OnDestroy()
        {
            if (Instance != this)
                return;
            Shutdown();
            Instance = null;
        }

        void OnApplicationQuit() => Shutdown();

        void Shutdown()
        {
            if (!_active)
                return;
            _active = false;
            LayerInput.Active = false;
            Disconnect();
            if (_captureTexture)
            {
                _captureTexture.Release();
                Destroy(_captureTexture);
            }
        }

        /// <summary>Opens the plugin's connection to the compositor and sets it up. 0, or the plugin's error code.</summary>
        int Connect()
        {
            var err = MEWayland.mew_init(Namespace);
            if (err != 0)
                return err;
            _connected = true;
            _hasScreencopy = MEWayland.mew_has_screencopy() != 0;
            MEWayland.mew_set_placement(int.TryParse(Environment.GetEnvironmentVariable("MATEENGINE_LAYER_PLACEMENT"), out var placement) ? placement
                : NativeWayland.IsHyprland ? MEWayland.PlacePerOutput
                : NativeWayland.IsKde || NativeWayland.IsCinnamon ? MEWayland.PlaceOne : MEWayland.PlaceCanvas);
            if (int.TryParse(Environment.GetEnvironmentVariable("MATEENGINE_LAYER_ALPHA_THRESHOLD"), out var threshold))
                MEWayland.mew_surface_set_alpha_threshold(threshold);
            return 0;
        }

        void Disconnect()
        {
            if (!_connected)
                return;
            _connected = false;
            _surfaceCreated = false;
            LayerInput.Reset();
            MEWayland.mew_surface_destroy();
            MEWayland.mew_shutdown();
        }

        /// <summary>The connection failed: connect again in the next frame, unless it failed too often lately.</summary>
        void Fail(string reason)
        {
            Log($"presenter lost its connection: {reason}");
            Disconnect();
            var now = Time.realtimeSinceStartup;
            _failures.RemoveAll(t => now - t > FailureWindow);
            _failures.Add(now);
            if (_failures.Count > MaxFailures)
            {
                Stop($"it failed {_failures.Count} times in {FailureWindow:0} s");
                return;
            }
            _reconnectAttempt = 0;
            _reconnectAt = now + ReconnectDelays[0];
        }

        void Reconnect()
        {
            var err = Connect();
            if (err != 0)
            {
                if (++_reconnectAttempt >= ReconnectDelays.Length)
                    Stop($"cannot connect again ({err}): {MEWayland.LastError}");
                else
                    _reconnectAt = Time.realtimeSinceStartup + ReconnectDelays[_reconnectAttempt];
                return;
            }
            // the next frame makes the surface, with the current position, layer, visibility and cursor
            _keyboardMode = -1;
            _inputMode = -1;
            lock (_lock)
                _positionDirty = _layerDirty = _visibleDirty = false;
            RefreshOutputs();
            Log($"presenter connected again (outputs {string.Join(", ", _outputs.ConvertAll(o => $"{o.Name} {o.Rect}"))})");
        }

        void Stop(string reason)
        {
            Log($"presenter stopped: {reason}");
            Shutdown();
            Stopped?.Invoke();
        }

        #region Public API (any thread unless noted)

        public Vector2Int Position
        {
            get { lock (_lock) return _position; }
        }

        /// <summary>The layer surface exists (it is made with the first frame).</summary>
        public bool SurfaceCreated => _surfaceCreated;

        /// <summary>Size of the surface: the size of Unity's back buffer (before the first frame: Unity's window size).</summary>
        public Vector2Int Size
        {
            get { lock (_lock) return SizeLocked; }
        }

        public RectInt Rect
        {
            get { lock (_lock) return new RectInt(_position, SizeLocked); }
        }

        // (never 0x0: positions and sizes on screen are scaled by it)
        Vector2Int SizeLocked => _size != Vector2Int.zero ? _size : _screenSize;

        public bool Visible
        {
            get { lock (_lock) return _visible; }
        }

        /// <summary>A special workspace is open over her.</summary>
        public bool Covered
        {
            get { lock (_lock) return _covered; }
        }

        public bool Topmost
        {
            get { lock (_lock) return _topmost; }
        }

        /// <summary>Name of the output the surface is on (empty before the first frame).</summary>
        public string OutputName => _outputName;

        /// <summary>Logical rectangles of the outputs, in global layout coordinates.</summary>
        public List<(string Name, RectInt Rect)> Outputs => _outputs;

        public void SetPosition(Vector2Int position)
        {
            lock (_lock)
            {
                _position = position;
                _positionKnown = true;
                _positionDirty = true;
            }
            if (OnMainThread)
                ApplyPending();
        }

        /// <summary>
        /// Moves the surface by <paramref name="move"/> when Unity's window gets to <paramref name="size"/> (it is being
        /// resized): the first frame of the new size shows there, in the same commit, so a window growing upwards
        /// doesn't show its old frame moved up first. The move adds to wherever the surface is then; if the resize
        /// doesn't come within a few seconds (or another size does), it is dropped.
        /// </summary>
        public void MoveOnResize(Vector2Int size, Vector2Int move)
        {
            lock (_lock)
                _resizeMove = (size, move, Time.realtimeSinceStartup);
        }

        (Vector2Int size, Vector2Int move, float at)? _resizeMove;

        /// <summary>It is known where the surface goes (at first: which monitor it starts on).</summary>
        public bool PositionKnown
        {
            get { lock (_lock) return _positionKnown; }
        }

        bool _placementDone;

        /// <summary>She is where she starts (AvatarWindowHandler.Spawn.cs): the surface may show.</summary>
        public void PlacementDone() => _placementDone = true;

        /// <summary>Places the surface centered on a monitor unless something already chose a position.</summary>
        public void SetInitialMonitor(RectInt monitor)
        {
            lock (_lock)
            {
                if (_positionKnown)
                    return;
                var size = SizeLocked;
                _position = new Vector2Int(monitor.x + (monitor.width - size.x) / 2, monitor.y + (monitor.height - size.y) / 2);
                _positionKnown = true;
                _positionDirty = true;
            }
        }

        /// <summary>true: overlay layer (above windows, even fullscreen ones); false: bottom layer (below windows).</summary>
        public void SetTopmost(bool topmost)
        {
            lock (_lock)
            {
                _topmost = topmost;
                if (!UpdateLayerLocked())
                    return;
            }
            if (OnMainThread)
                ApplyPending();
        }

        /// <summary>
        /// true: something covers the avatar's workspace (a special workspace opened over it): it goes below all
        /// windows whatever the topmost setting says, until this is set back to false.
        /// </summary>
        public void SetCovered(bool covered)
        {
            lock (_lock)
            {
                _covered = covered;
                if (!UpdateLayerLocked())
                    return;
            }
            if (OnMainThread)
                ApplyPending();
        }

        bool UpdateLayerLocked()
        {
            var layer = _topmost && !_covered ? MEWayland.LayerOverlay : MEWayland.LayerBottom;
            if (layer == _layer)
                return false;
            _layer = layer;
            _layerDirty = true;
            return true;
        }

        /// <summary>Hidden surfaces are unmapped (used when the avatar's workspace is not shown).</summary>
        public void SetVisible(bool visible)
        {
            lock (_lock)
            {
                if (visible == _visible)
                    return;
                _visible = visible;
                _visibleDirty = true;
            }
            if (OnMainThread)
                ApplyPending();
        }

        /// <summary>
        /// Main thread: read whole frames back for a moment. For UI that appears or jumps away from the last frame's
        /// content without input (input already does this), which a partial readback would cut off for a frame.
        /// </summary>
        public static void RequestFullReadback(float seconds = 0.25f)
        {
            if (_active && Instance)
                Instance._fullReadUntil = Mathf.Max(Instance._fullReadUntil, Time.unscaledTime + seconds);
        }

        /// <summary>Main thread: starts averaging a screen region with wlr-screencopy. Returns an id, or 0.</summary>
        public int RequestRegionAverage(RectInt region)
        {
            if (!_active || !_connected || !OnMainThread || !_hasScreencopy)
                return 0;
            return Math.Max(0, MEWayland.mew_screencopy_request(region.x, region.y, region.width, region.height));
        }

        readonly float[] _rgb = new float[3];

        /// <summary>Main thread: 1 done (colour set), 0 pending, -1 failed.</summary>
        public int PollRegionAverage(int id, out Color color) => PollRegion(id, out color, out _);

        /// <summary>The same, and where a bar floating under the region's top begins (part of its height; 0: none).</summary>
        public int PollRegion(int id, out Color color, out float edge)
        {
            color = Color.black;
            edge = 0f;
            if (!_active || id <= 0)
                return -1;
            var result = MEWayland.mew_screencopy_poll_edge(id, _rgb, out edge);
            if (result == 1)
                color = new Color(_rgb[0], _rgb[1], _rgb[2], 1f);
            return result;
        }

        /// <summary>The compositor offers wlr-screencopy (also while the presenter connects again).</summary>
        public bool HasScreencopy => _active && _hasScreencopy;

        /// <summary>Main thread: is the surface point (top-left origin) inside the current input region.</summary>
        public bool HitTest(Vector2 surfacePoint) => _active && MEWayland.mew_surface_hit_test((int)surfacePoint.x, (int)surfacePoint.y) != 0;

        /// <summary>Main thread: cursor shape while over the surface (wp_cursor_shape_device_v1.shape).</summary>
        public void SetCursor(int shape)
        {
            if (!_active || shape == _cursor)
                return;
            _cursor = shape;
            MEWayland.mew_surface_set_cursor(shape);
        }

        #endregion

        bool OnMainThread => Thread.CurrentThread.ManagedThreadId == _mainThread;

        void ApplyPending()
        {
            if (!_active || !_surfaceCreated)
                return;
            Vector2Int? position = null;
            int? layer = null;
            bool? visible = null;
            lock (_lock)
            {
                if (_positionDirty)
                {
                    position = _position;
                    _positionDirty = false;
                }
                if (_layerDirty)
                {
                    layer = _layer;
                    _layerDirty = false;
                }
                if (_visibleDirty)
                {
                    visible = _visible;
                    _visibleDirty = false;
                }
            }
            if (position.HasValue)
                MEWayland.mew_surface_set_position(position.Value.x, position.Value.y);
            if (layer.HasValue)
                MEWayland.mew_surface_set_layer(layer.Value);
            if (visible.HasValue)
                MEWayland.mew_surface_set_visible(visible.Value ? 1 : 0);
        }

        void Update()
        {
            if (!_active)
                return;
            LayerInput.BeginFrame();
            lock (_lock)
                _screenSize = new Vector2Int(Screen.width, Screen.height);
            if (!_connected)
            {
                if (Time.realtimeSinceStartup >= _reconnectAt)
                    Reconnect();
                if (!_connected)
                    return;
            }
            ApplyPending();
            if (MEWayland.mew_dispatch() < 0)
            {
                Fail(MEWayland.LastError);
                return;
            }
            int count;
            while ((count = MEWayland.mew_poll_events(_events, _events.Length)) > 0)
            {
                for (int i = 0; i < count; i++)
                {
                    if (DebugLog && (_events[i].type != MEWayland.EvPointerMotion || _debugMotions-- > 0))
                        Log($"event {_events[i].type} code {_events[i].code} state {_events[i].state} at {_events[i].x},{_events[i].y} (global {_events[i].gx},{_events[i].gy})");
                    LayerInput.OnEvent(_events[i]);
                    if (_events[i].type == MEWayland.EvPointerButton || _events[i].type == MEWayland.EvKey || _events[i].type == MEWayland.EvPointerAxis)
                        _fullReadUntil = Time.unscaledTime + FullReadAfterInputSeconds;
                    if (_events[i].type == MEWayland.EvOutputsChanged)
                    {
                        RefreshOutputs();
                        OutputsChanged?.Invoke();
                    }
                }
            }
            if (LayerInput.PointerInside && !LayerInput.PositionKnown && CursorPositionFallback?.Invoke() is Vector2Int cursor)
            {
                LayerInput.SetFromGlobal(cursor, Position);
                if (DebugLog) Log($"pointer position from the window manager: {cursor}");
            }
            if (_surfaceCreated)
                _outputName = MEWayland.SurfaceOutput;

            HookEventSystem();
            UpdateSurfaceModes();
            InjectTyping();
        }

        void RefreshOutputs()
        {
            var infos = new MEWayland.OutputInfo[16];
            var n = MEWayland.mew_get_outputs(infos, infos.Length);
            var list = new List<(string, RectInt)>(n);
            for (int i = 0; i < n; i++)
                list.Add((infos[i].name, new RectInt(infos[i].x, infos[i].y, infos[i].width, infos[i].height)));
            _outputs = list;
        }

        /// <summary>uGUI reads the layer surface's pointer, and never ignores it for lack of window focus.</summary>
        void HookEventSystem()
        {
            if (Time.unscaledTime >= _nextModuleScan)
            {
                _nextModuleScan = Time.unscaledTime + 0.5f;
                foreach (var module in FindObjectsByType<BaseInputModule>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                    if (module.inputOverride != _baseInput)
                        module.inputOverride = _baseInput;
            }
            // Unity's window is hidden and never focused; StandaloneInputModule drops all input without focus
            var es = EventSystem.current;
            if (es && !es.isFocused && _eventSystemFocus != null)
                _eventSystemFocus.SetValue(es, true);
        }

        bool _typing;

        void UpdateSurfaceModes()
        {
            if (!_surfaceCreated)
                return;
            // The avatar takes the keyboard on demand (click, or hover with follow_mouse), like a window: text fields
            // get typing, and Hyprland only keeps a drag going across monitors while some surface has keyboard
            // focus. (The plugin keeps new surfaces unfocusable until they show their first frame.)
            // KWin gives a surface the keyboard as soon as it may have it, not when it is clicked: only while there is
            // something to type into there.
            // (A field lets go for a moment when what is in it is sent: not that.)
            // Cinnamon and niri give it to her when she is clicked, and leave it there: without anything to type into she
            // doesn't want it for a moment, and it goes back to the window that had it.
            bool typing = TextFieldFocused();
            bool may = NativeWayland.IsKde ? typing
                : !(NativeWayland.IsCinnamon || NativeWayland.IsNiri) || typing || !LayerInput.KeyboardFocus || LayerInput.AnyButtonHeld;
            if (may) _keyboardUntil = Time.unscaledTime + (NativeWayland.IsKde ? KeyboardKeptSeconds : KeyboardBackSeconds);
            var keyboard = Time.unscaledTime < _keyboardUntil ? MEWayland.KeyboardOnDemand : MEWayland.KeyboardNone;
            if (keyboard != _keyboardMode)
            {
                bool had = _keyboardMode > MEWayland.KeyboardNone;
                _keyboardMode = keyboard;
                MEWayland.mew_surface_set_keyboard(keyboard);
                if (keyboard == MEWayland.KeyboardNone && had) KeyboardWanted?.Invoke(false);
            }
            // (she may have it already, or be allowed to: what gives it back has to know)
            if (typing && !_typing) KeyboardWanted?.Invoke(true);
            _typing = typing;
            // exact input region from alpha (in big screen mode too: its window is about as wide as the monitor, and
            // would keep clicks from the windows next to her)
            var input = MEWayland.InputAlpha;
            if (input != _inputMode)
            {
                _inputMode = input;
                MEWayland.mew_surface_set_input_mode(input);
            }
        }

        IEnumerator CaptureLoop()
        {
            var endOfFrame = new WaitForEndOfFrame();
            while (_active)
            {
                yield return endOfFrame;
                if (!_active)
                    yield break;
                if (_readbacksInFlight >= MaxReadbacksInFlight || !Visible || !_connected)
                    continue;
                if (_minFrameInterval > 0 && Time.unscaledTime - _lastCapture < _minFrameInterval)
                    continue;
                int w = Screen.width, h = Screen.height;
                if (w <= 0 || h <= 0)
                    continue;
                if (!_captureTexture || _captureTexture.width != w || _captureTexture.height != h)
                {
                    if (_captureTexture)
                    {
                        _captureTexture.Release();
                        Destroy(_captureTexture);
                    }
                    // the back buffer holds sRGB-encoded values in a linear project; keep them as they are
                    _captureTexture = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
                    {
                        name = "WaylandLayerCapture"
                    };
                    _captureTexture.Create();
                }
                ScreenCapture.CaptureScreenshotIntoRenderTexture(_captureTexture);
                _readbacksInFlight++;
                _lastCapture = Time.unscaledTime;

                var region = new RectInt(0, 0, w, h);
                if (PartialReadback && _surfaceCreated && _framesSinceFullRead < FullReadEveryFrames &&
                    Time.unscaledTime >= _fullReadUntil && _readRect.width > 0 && _readRect.height > 0 &&
                    _readRectFor == new Vector2Int(w, h))
                    region = _readRect;
                bool full = region.width == w && region.height == h;
                _framesSinceFullRead = full ? 0 : _framesSinceFullRead + 1;
                // readback rows count from the bottom where textures start there (flipped frames)
                int texY = _flip ? h - region.yMax : region.y;
                var requested = region;
                AsyncGPUReadback.Request(_captureTexture, 0, region.x, region.width, texY, region.height, 0, 1,
                    TextureFormat.RGBA32, request => OnReadback(request, requested, w, h));
            }
        }

        unsafe void OnReadback(AsyncGPUReadbackRequest request, RectInt region, int w, int h)
        {
            _readbacksInFlight--;
            if (!_active || !_connected || request.hasError)
                return;
            Vector2Int? moved = null;
            lock (_lock)
            {
                if (_resizeMove is { } rm && new Vector2Int(w, h) != _size)
                {
                    // the resize MoveOnResize waits for: the surface moves with this frame (another size drops it)
                    _resizeMove = null;
                    if (rm.size == new Vector2Int(w, h) && _surfaceCreated)
                    {
                        _position += rm.move;
                        moved = _position;
                    }
                }
                else if (_resizeMove is { } old && Time.realtimeSinceStartup - old.at > 3f)
                    _resizeMove = null;
                _size = new Vector2Int(w, h);
            }
            if (!_surfaceCreated && !CreateSurface(w, h))
                return;
            if (moved is { } p)
                MEWayland.mew_surface_set_position_on_resize(p.x, p.y, w, h);
            var data = request.GetData<byte>();
            MEWayland.mew_surface_submit_rect(NativeArrayUnsafeUtility.GetUnsafeReadOnlyPtr(data), region.x, region.y,
                region.width, region.height, region.width * 4, w, h, _flip ? 1 : 0);
            MEWayland.mew_surface_get_content(out int cx, out int cy, out int cw, out int ch);
            Content = new RectInt(cx, cy, cw, ch);
            UpdateReadRect(new RectInt(cx, cy, cw, ch), region, w, h);
        }

        /// <summary>Where the last frame shows something (px from the window's top left).</summary>
        public RectInt Content { get; private set; }

        /// <summary>The area to read back next: around this frame's content.</summary>
        void UpdateReadRect(RectInt content, RectInt region, int w, int h)
        {
            _readRectFor = new Vector2Int(w, h);
            if (content.width <= 0 || content.height <= 0)
            {
                // nothing visible: she may come back anywhere, so read whole frames until she does (a small area here
                // blinks when she does: several readbacks are in flight, and those that still miss her alternate with
                // those that don't)
                _readRect = new RectInt(0, 0, w, h);
                return;
            }
            bool full = region.width == w && region.height == h;
            // the content reaches an edge of a partial area (not the window's own): it may go on outside of it
            if (!full && ((content.x <= region.x && region.x > 0) || (content.y <= region.y && region.y > 0) ||
                          (content.xMax >= region.xMax && region.xMax < w) || (content.yMax >= region.yMax && region.yMax < h)))
            {
                _framesSinceFullRead = FullReadEveryFrames;
                // this frame showed only part of it (what flickers when UI jumps away from the avatar)
                if (DebugLog) Log($"partial readback cut the content: read {region}, content {content}");
            }
            int x0 = Math.Max(0, content.x - ReadMargin), y0 = Math.Max(0, content.y - ReadMargin);
            int x1 = Math.Min(w, content.xMax + ReadMargin), y1 = Math.Min(h, content.yMax + ReadMargin);
            _readRect = new RectInt(x0, y0, x1 - x0, y1 - y0);
        }

        bool CreateSurface(int w, int h)
        {
            Vector2Int position;
            int layer;
            bool visible;
            lock (_lock)
            {
                // give the window manager integration a moment to say which monitor to start on
                // (and the avatar to go to where she starts on it)
                if ((!_positionKnown || !_placementDone) && Time.realtimeSinceStartup < _waitForPlacementUntil)
                    return false;
                if (!_positionKnown && _outputs.Count > 0)
                {
                    var o = _outputs[0].Rect;
                    _position = new Vector2Int(o.x + (o.width - w) / 2, o.y + (o.height - h) / 2);
                    _positionKnown = true;
                }
                position = _position;
                layer = _layer;
                visible = _visible;
                _positionDirty = _layerDirty = _visibleDirty = false;
            }
            if (MEWayland.mew_surface_create(layer, position.x, position.y, w, h) != 0)
            {
                Fail($"cannot create the layer surface: {MEWayland.LastError}");
                return false;
            }
            if (!visible)
                MEWayland.mew_surface_set_visible(0);
            if (_cursor >= 0)
                MEWayland.mew_surface_set_cursor(_cursor);
            _surfaceCreated = true;
            _keyboardMode = -1;
            _inputMode = -1;
            UpdateSurfaceModes();
            Log($"layer surface created at {position} ({w}x{h}) on layer {layer}");
            return true;
        }

        #region Text input

        static bool TextFieldFocused()
        {
            var selected = EventSystem.current ? EventSystem.current.currentSelectedGameObject : null;
            if (!selected) return false;
            return (selected.TryGetComponent<TMP_InputField>(out var tmp) && tmp.isFocused) ||
                   (selected.TryGetComponent<InputField>(out var legacy) && legacy.isFocused);
        }

        /// <summary>
        /// Unity's text fields read keyboard events from the (hidden) Unity window. Hand them the layer surface's
        /// key presses instead.
        /// </summary>
        void InjectTyping()
        {
            if (LayerInput.Typed.Count == 0)
                return;
            var es = EventSystem.current;
            var selected = es ? es.currentSelectedGameObject : null;
            if (!selected)
                return;
            var tmp = selected.GetComponent<TMP_InputField>();
            var legacy = tmp ? null : selected.GetComponent<InputField>();
            if (!(tmp && tmp.isFocused) && !(legacy && legacy.isFocused))
                return;

            foreach (var (key, codePoint, mods) in LayerInput.Typed)
            {
                var modifiers = EventModifiers.None;
                if ((mods & MEWayland.ModShift) != 0) modifiers |= EventModifiers.Shift;
                if ((mods & MEWayland.ModCtrl) != 0) modifiers |= EventModifiers.Control;
                if ((mods & MEWayland.ModAlt) != 0) modifiers |= EventModifiers.Alt;
                if ((mods & MEWayland.ModSuper) != 0) modifiers |= EventModifiers.Command;
                if ((mods & MEWayland.ModCaps) != 0) modifiers |= EventModifiers.CapsLock;

                if (key == KeyCode.Return || key == KeyCode.KeypadEnter)
                {
                    bool multiLine = tmp ? tmp.lineType == TMP_InputField.LineType.MultiLineNewline
                                         : legacy.lineType == InputField.LineType.MultiLineNewline;
                    bool submitsOnEnter = tmp ? tmp.lineType == TMP_InputField.LineType.MultiLineSubmit
                                              : legacy.lineType == InputField.LineType.MultiLineSubmit;
                    if (submitsOnEnter && (modifiers & EventModifiers.Shift) != 0)
                    {
                        // Shift+Enter in a field that submits on Enter (the chat): a new line. As a character, not
                        // the Return key, which these fields take as "submit".
                        Send(tmp, legacy, new Event { type = EventType.KeyDown, character = '\n' });
                        continue;
                    }
                    if (!multiLine)
                    {
                        if (tmp)
                        {
                            tmp.onSubmit?.Invoke(tmp.text);
                            tmp.DeactivateInputField();
                        }
                        else
                        {
                            legacy.onSubmit?.Invoke(legacy.text);
                            legacy.DeactivateInputField();
                        }
                        return;
                    }
                    Send(tmp, legacy, new Event { type = EventType.KeyDown, keyCode = key, character = '\n', modifiers = modifiers });
                    continue;
                }
                if (key == KeyCode.Escape)
                {
                    if (tmp) tmp.DeactivateInputField();
                    else legacy.DeactivateInputField();
                    return;
                }

                bool commandChord = (modifiers & (EventModifiers.Control | EventModifiers.Command)) != 0;

                // Unity's copy and paste use its own window's clipboard, which never has the keyboard focus: use the
                // layer surface's instead
                bool ctrlOnly = (modifiers & EventModifiers.Control) != 0 && (modifiers & EventModifiers.Alt) == 0;
                if ((ctrlOnly && key == KeyCode.V) || (key == KeyCode.Insert && (modifiers & EventModifiers.Shift) != 0))
                {
                    Paste(tmp, legacy, MEWayland.ClipboardGet());
                    continue;
                }
                if (ctrlOnly && (key == KeyCode.C || key == KeyCode.X))
                {
                    string selection = SelectedText(tmp, legacy);
                    if (!string.IsNullOrEmpty(selection))
                        MEWayland.ClipboardSet(selection);
                    // still handed to the field: Unity's own copy is harmless, and cut deletes the selection
                }

                if (codePoint != 0 && !commandChord)
                {
                    // characters outside the BMP become a surrogate pair
                    foreach (var ch in char.ConvertFromUtf32(codePoint))
                        Send(tmp, legacy, new Event { type = EventType.KeyDown, character = ch, modifiers = modifiers & ~EventModifiers.Shift });
                }
                else if (key != KeyCode.None)
                {
                    Send(tmp, legacy, new Event { type = EventType.KeyDown, keyCode = key, modifiers = modifiers });
                }
            }
        }

        static void Paste(TMP_InputField tmp, InputField legacy, string text)
        {
            if (string.IsNullOrEmpty(text))
                return;
            text = text.Replace("\r\n", "\n").Replace('\r', '\n');
            bool multiLine = tmp ? tmp.lineType == TMP_InputField.LineType.MultiLineNewline
                                 : legacy.lineType == InputField.LineType.MultiLineNewline;
            if (!multiLine)
                text = text.Replace('\n', ' ');

            if (tmp && !tmp.readOnly && tmp.characterValidation == TMP_InputField.CharacterValidation.None &&
                tmp.inputValidator == null)
            {
                // replace the selection in one go (typing it character by character relayouts the text each time)
                string current = tmp.text ?? "";
                int a = Mathf.Clamp(Mathf.Min(tmp.selectionStringAnchorPosition, tmp.selectionStringFocusPosition), 0, current.Length);
                int b = Mathf.Clamp(Mathf.Max(tmp.selectionStringAnchorPosition, tmp.selectionStringFocusPosition), a, current.Length);
                if (tmp.characterLimit > 0)
                {
                    int room = tmp.characterLimit - (current.Length - (b - a));
                    if (room <= 0)
                        return;
                    if (text.Length > room)
                        text = text.Substring(0, room);
                }
                tmp.text = current.Substring(0, a) + text + current.Substring(b);
                int caret = a + text.Length;
                tmp.stringPosition = caret;
                tmp.selectionStringAnchorPosition = caret;
                tmp.selectionStringFocusPosition = caret;
                tmp.ForceLabelUpdate();
                return;
            }
            // fields that validate what is typed: type it
            foreach (char ch in text)
            {
                var e = new Event { type = EventType.KeyDown, character = ch };
                if (tmp) tmp.ProcessEvent(e);
                else legacy.ProcessEvent(e);
            }
            if (tmp) tmp.ForceLabelUpdate();
            else legacy.ForceLabelUpdate();
        }

        static string SelectedText(TMP_InputField tmp, InputField legacy)
        {
            string text;
            int a, b;
            if (tmp)
            {
                if (tmp.inputType == TMP_InputField.InputType.Password)
                    return null;
                text = tmp.text;
                a = tmp.selectionStringAnchorPosition;
                b = tmp.selectionStringFocusPosition;
            }
            else
            {
                if (legacy.inputType == InputField.InputType.Password)
                    return null;
                text = legacy.text;
                a = legacy.selectionAnchorPosition;
                b = legacy.selectionFocusPosition;
            }
            if (string.IsNullOrEmpty(text))
                return null;
            int start = Mathf.Clamp(Mathf.Min(a, b), 0, text.Length);
            int end = Mathf.Clamp(Mathf.Max(a, b), start, text.Length);
            return end > start ? text.Substring(start, end - start) : null;
        }

        static void Send(TMP_InputField tmp, InputField legacy, Event e)
        {
            if (tmp)
            {
                tmp.ProcessEvent(e);
                tmp.ForceLabelUpdate();
            }
            else
            {
                legacy.ProcessEvent(e);
                legacy.ForceLabelUpdate();
            }
        }

        #endregion

        internal static void Log(string message) => Console.WriteLine($"\u001b[36m{nameof(WaylandLayerHost)}: {message}\u001b[0m");
    }
}
