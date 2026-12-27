using UnityEngine;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Linq;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using Random = System.Random;
using static APIs.Hyprland.HyprlandUtils;
using APIs.Wayland;

namespace APIs.Hyprland
{
    public class HyprlandManager : Singleton<HyprlandManager>, IWindowManagerImplementation, IDisposable
    {
        const int _LayerBackground = 0;
        const int _LayerBottom = 1;
        const int _LayerTop = 2;
        const int _LayerOverlay = 3;

        Vector2Int _LastCursorPosition = Vector2Int.zero;
        bool _CursorOver = false;

        Stopwatch _ImidiateStopWatch;
        TimeSpan _ImidiateStopWatchRuntime = TimeSpan.FromSeconds(1);
        CancellationTokenSource _CancellationTokenSource;

        ConcurrentDictionary<IntPtr, HyprlandClient> _Clients;

        bool _MouseOverWindow;

        int _CurrentWorkspace = 0;

        bool _IsDragging;

        public bool IsDragging
        {
            get => _IsDragging;
            set
            {
                var ended = _IsDragging && !value;
                _IsDragging = value;
                // dropped somewhere: it now belongs to the workspace shown there (unless it sits on something);
                // dropped on an open special workspace, it goes into that one
                if (ended && LayerMode && _SnappedWindow == null && _Monitors != null)
                {
                    _AvatarHome = AvatarMonitorWorkspace(intoSpecial: true) ?? _AvatarHome;
                    _ = RefreshAvatarVisibilityAsync(false);
                }
                //ShowError(value.ToString());
            }
        }

        HyprlandClient _Window = null;
        /// <summary>The size SetWindowSize last asked for (x, y): what the window is kept at. Read on any thread.</summary>
        volatile int[] _RequestedWindowSize;
        /// <summary>The position SetWindowPosition last asked for (x, y), outside layer mode. Read on any thread.</summary>
        volatile int[] _RequestedWindowPos;

        // --- native Wayland ---
        // Unity's own toplevel is kept floating in this hidden special workspace (it only renders, at the avatar
        // window size); what the user sees and clicks is the layer surface of WaylandLayerHost.
        const string _HiddenWorkspace = "special:mateengine";
        static bool LayerMode => WaylandLayerHost.Active;
        readonly int _OwnPid = Process.GetCurrentProcess().Id;
        // workspace the avatar belongs to: it is only shown while this workspace is visible. Follows the window it
        // sits on; otherwise the workspace it was dropped on. null: every workspace (sitting on a pinned window or a bar)
        volatile HyprlandWorkspace _AvatarHome;
        bool _AvatarHomeInitialized;
        volatile bool _PresenterStopped;
        bool _UnityWindowRestored;
        bool? _LastShowOnAllWorkspaces;

        /// <summary>Setting: the avatar is on every workspace instead of having a home workspace.</summary>
        static bool ShowOnAllWorkspaces => SaveLoadHandler.Instance?.data?.hyprlandShowOnAllWorkspaces ?? false;

        HyprlandEventReader _HyprlandEventReader;
        HyprlandDispatcher _HyprlandDispatcher;

        public HyprlandManager()
        {
            _ImidiateStopWatch = new Stopwatch();
            var random = new Random();
            _Clients = new ConcurrentDictionary<IntPtr, HyprlandClient>();
            _Layers = new ConcurrentDictionary<IntPtr, HyprlandClient>();
            _CancellationTokenSource = new CancellationTokenSource();
            _LoopTask = Task.Run(async () => await UpdateAsync(_CancellationTokenSource.Token), _CancellationTokenSource.Token);

            _HyprlandDispatcher = new HyprlandDispatcher();
            _HyprlandDispatcher.Initialize();

            ShowError($"LUA Config: {_HyprlandDispatcher.LUAConfigMode}");

            WaylandLayerHost.Stopped += () => _PresenterStopped = true;
            // Hyprland usually gives the layer surface pointer focus without coordinates; ask for the cursor right then
            // (the polled position can be a second old while nothing happens)
            WaylandLayerHost.CursorPositionFallback = () =>
            {
                TriggerImidiateUpdates();
                var now = _HyprlandDispatcher?.GetCursorPositionNow();
                if (now.HasValue)
                    _LastCursorPosition = now.Value;
                return _LastCursorPosition == Vector2Int.zero ? (Vector2Int?)null : _LastCursorPosition;
            };

            _HyprlandEventReader = new HyprlandEventReader();
            _HyprlandEventReader.HyprlandEvent += HyprlandEvent;
            _HyprlandEventReader.Start(new List<string>
            {
                HyprlandEventNames.ActiveWindow,
                HyprlandEventNames.ActiveWindowV2,
                HyprlandEventNames.WindowTitle,
                HyprlandEventNames.WindowTitleV2
            });
        }

        volatile bool _Disposed;

        /// <summary>
        /// Stops the polling loop and the sockets. Called when the app quits (WindowManager.Dispose): replies that
        /// arrive while the engine shuts down must not be handled anymore.
        /// </summary>
        public void Dispose()
        {
            if (_Disposed)
                return;
            _Disposed = true;
            _CancellationTokenSource?.Cancel();
            _HyprlandEventReader?.Dispose();
            _HyprlandDispatcher?.Dispose();
            if (ReferenceEquals(WaylandLayerHost.CursorPositionFallback?.Target, this))
                WaylandLayerHost.CursorPositionFallback = null;
        }

        // deconstructor
        ~HyprlandManager()
        {
            Dispose();
        }

        async void HyprlandEvent(object sender, HyprlandEventArgs hyprlandEventArgs)
        {
            if (_Disposed)
                return;
            // focus and title changes: the user is at the computer (typing, without moving the pointer)
            if (hyprlandEventArgs.EventName == HyprlandEventNames.ActiveWindowV2 ||
                hyprlandEventArgs.EventName == HyprlandEventNames.WindowTitleV2)
                AvatarReactionEvents.Activity();
            try
            {
                switch (hyprlandEventArgs.EventName)
                {
                    // The v1 "workspace" / "movewindow" events carry the workspace *name*
                    // (e.g. "special:special" or a named workspace), which is not an int.
                    // Use the v2 variants, which carry the numeric id first (negative for special workspaces).
                    case HyprlandEventNames.MoveToWorkspaceV2:
                        {
                            // workspacev2>>WORKSPACEID,WORKSPACENAME
                            if (hyprlandEventArgs.Parameters.Length > 0 && int.TryParse(hyprlandEventArgs.Parameters[0], out var wsId))
                                _CurrentWorkspace = wsId;
                            await RefreshAvatarVisibilityAsync();
                            break;
                        }
                    case HyprlandEventNames.FocusMonitor:
                        {
                            // switching monitor also switches the workspace, but there wont be an workspace event
                            var ws = await _HyprlandDispatcher.GetActiveWorkspace();
                            _CurrentWorkspace = ws.id;
                            await RefreshAvatarVisibilityAsync();
                            break;
                        }
                    case HyprlandEventNames.ActivateSpecialWorkspaceV2:
                        {
                            // a special workspace was shown or hidden on a monitor
                            await RefreshAvatarVisibilityAsync();
                            break;
                        }
                    case HyprlandEventNames.MoveWindowToWorkspaceV2:
                        {
                            // movewindowv2>>WINDOWADDRESS,WORKSPACEID,WORKSPACENAME
                            // (Hyprland 0.57 sends the name in place of a special workspace's id: "special:magic")
                            var p = hyprlandEventArgs.Parameters;
                            if (p.Length < 2)
                                break;

                            var movedWindow = AddressToIntPtr(p[0]);
                            int.TryParse(p[1], out var targetId);
                            // the name itself may contain commas, so the remaining parameters are re-joined
                            var targetName = p.Length > 2 ? string.Join(",", p, 2, p.Length - 2) : p[1];
                            var target = new HyprlandWorkspace { id = targetId, name = targetName };

                            if (LayerMode)
                            {
                                if (_Window != null && movedWindow == _Window.addressIntPtr && targetName != _HiddenWorkspace)
                                {
                                    // something (a keybind, a window rule) brought Unity's window out: it must stay hidden
                                    await HideUnityWindowAsync();
                                }
                                else if (movedWindow == _SnappedWindow)
                                {
                                    // the avatar follows the window it sits on, into special workspaces too
                                    _AvatarHome = target;
                                    await RefreshAvatarVisibilityAsync();
                                }
                                break;
                            }

                            // check if the snapped window move to a different window and move the avatar window to the same workspace
                            if (movedWindow == _SnappedWindow && _Window != null && !SameWorkspace(_Window.workspace, target))
                                await MoveUnityWindowToAsync(target);
                            break;
                        }
                    case HyprlandEventNames.ConfigReloaded:
                        {
                            await UpdateDecorationSettingsAsync();
                            _LastHashCode = 0;
                            TriggerImidiateUpdates();
                            break;
                        }
                    case HyprlandEventNames.CreateWorkspace:
                    case HyprlandEventNames.DestroyWorkspace:
                    case HyprlandEventNames.MoveToWorkspaceToMonitor:
                    case HyprlandEventNames.MoveWindowIntoGroup:
                    case HyprlandEventNames.MoveWindowOutOfGroup:
                    case HyprlandEventNames.CloseWindow:
                    case HyprlandEventNames.OpenWindow:
                        {
                            // layout likely changed
                            TriggerImidiateUpdates();
                            break;
                        }
                    case HyprlandEventNames.PinState:
                        {
                            var ptr = AddressToIntPtr(hyprlandEventArgs.Parameters[0]);
                            if (ptr == _SnappedWindow && LayerMode)
                                SetSnappedWindowLayer(ptr, true);
                            else if (ptr == _SnappedWindow)
                                await SetPinStateAsync();
                            // ShowError(hyprlandEventArgs.EventName);
                            break;
                        }
                    case HyprlandEventNames.MonitorAdded:
                    case HyprlandEventNames.MonitorRemoved:
                        {
                            _Monitors = await _HyprlandDispatcher.GetMonitorsAsync();
                            await RefreshAvatarVisibilityAsync(false);
                            // ShowError(hyprlandEventArgs.EventName);
                            break;
                        }
                    case HyprlandEventNames.LayerAdded:
                    case HyprlandEventNames.LayerRemoved:
                        {
                            // (a bar coming or going changes the monitors' reserved space: where the top bars end)
                            _Monitors = await _HyprlandDispatcher.GetMonitorsAsync();
                            await UpdateLayersAsync();
                            // ShowError(hyprlandEventArgs.EventName);
                            break;
                        }
                }
            }
            catch(Exception ex)
            {
                ShowError(ex.ToString());
            }
        }

        public void HideFromTaskbar(bool reallyHide)
        {
            // not supported
            // has to be configured in the bar/widget application
        }

        public void SetWindowBorderless(bool value)
        {
            // not necessary
        }

        public void SetWindowType(WindowType type)
        {
            // not supported
        }

        Task _LoopTask;

        bool? _DefaultPinState;

        async Task SetInitialWindowPropsAsync()
        {
            // turn the window into a floating window
            if(!_Window.floating)
                await _HyprlandDispatcher.SetFloatingAsync(_Window.address);
            // disable the focus by default
            await _HyprlandDispatcher.SetPropAsync(_Window.address, "no_focus", true);
            // remove all window decorations
            await _HyprlandDispatcher.SetPropAsync(_Window.address, "decorate", false);
            // disable the window background blur
            await _HyprlandDispatcher.SetPropAsync(_Window.address, "no_blur", true);

            // set the initial window size
            var data = SaveLoadHandler.Instance.data;
            Vector2Int size = Vector2Int.zero;
            switch (data.windowSizeState)
            {
                case SaveLoadHandler.SettingsData.WindowSizeState.Normal:
                    size = new Vector2Int(1536, 1024);
                    break;
                case SaveLoadHandler.SettingsData.WindowSizeState.Big:
                    size = new Vector2Int(2048, 1536);
                    break;
                case SaveLoadHandler.SettingsData.WindowSizeState.Small:
                    size = new Vector2Int(768, 512);
                    break;
            }
            if (size != Vector2Int.zero)
                SetWindowSize(size);

            if (LayerMode)
            {
                await _HyprlandDispatcher.SetPropAsync(_Window.address, "no_anim", true);
                await _HyprlandDispatcher.SetPropAsync(_Window.address, "no_shadow", true);
                await HideUnityWindowAsync();
                await PlaceLayerOnFocusedMonitorAsync();
            }
        }

        /// <summary>Moves Unity's own toplevel into the hidden special workspace.</summary>
        async Task HideUnityWindowAsync()
        {
            if (_Window == null)
                return;
            await _HyprlandDispatcher.MoveWindowToWorkspace(_Window.address, _HiddenWorkspace, true);
        }

        /// <summary>Starts the avatar centered on the monitor under the cursor, on that monitor's workspace.</summary>
        async Task PlaceLayerOnFocusedMonitorAsync()
        {
            if (WaylandLayerHost.Instance is not { } host)
                return;
            var cursor = await _HyprlandDispatcher.GetCursorPositionAsync();
            var monitor = _Monitors?.FirstOrDefault(m => new RectInt(m.position, m.size).Contains(cursor)) ?? _Monitors?.FirstOrDefault();
            if (monitor == null)
                return;
            host.SetInitialMonitor(new RectInt(monitor.position, monitor.size));
            if (!_AvatarHomeInitialized)
            {
                _AvatarHomeInitialized = true;
                _AvatarHome = monitor.activeWorkspace;
            }
            await RefreshAvatarVisibilityAsync(false);
        }

        /// <summary>The presenter stopped: show Unity's own window again so the avatar doesn't vanish.</summary>
        async Task RestoreUnityWindowAsync()
        {
            _UnityWindowRestored = true;
            var ws = await _HyprlandDispatcher.GetActiveWorkspace();
            await _HyprlandDispatcher.MoveWindowToWorkspace(_Window.address, ws.id, true);
        }

        /// <summary>
        /// Layer surfaces are on every workspace: show the avatar only while its home workspace is visible.
        /// In a special workspace it is shown with it (above its windows). On a regular workspace, a special
        /// workspace opened over it covers it: the avatar goes below all windows until it is closed again.
        /// </summary>
        async Task RefreshAvatarVisibilityAsync(bool refreshMonitors = true)
        {
            if (!LayerMode || WaylandLayerHost.Instance is not { } host)
                return;
            if (refreshMonitors)
                _Monitors = await _HyprlandDispatcher.GetMonitorsAsync();
            var monitors = _Monitors;
            var home = _AvatarHome;
            bool visible, covered = false;
            if (monitors == null)
                visible = true;
            else if (IsSpecial(home))
                visible = monitors.Any(m => SameWorkspace(m.specialWorkspace, home));
            else
            {
                var everywhere = ShowOnAllWorkspaces || home == null;
                var shownOn = everywhere ? AvatarMonitor() : monitors.FirstOrDefault(m => SameWorkspace(m.activeWorkspace, home));
                visible = everywhere || shownOn != null;
                covered = visible && HasSpecialOpen(shownOn);
            }
            host.SetVisible(visible);
            host.SetCovered(covered);
            // (which windows are around her changed)
            Interlocked.Increment(ref _WindowsVersion);
        }

        /// <summary>
        /// Hyprland 0.57 leaves the id out of special workspaces ("special:magic" only has a name), and in events
        /// sends the name in its place: workspaces are told apart by name, which is unique.
        /// </summary>
        static bool SameWorkspace(HyprlandWorkspace a, HyprlandWorkspace b)
        {
            if (a == null || b == null)
                return false;
            if (!string.IsNullOrEmpty(a.name) && !string.IsNullOrEmpty(b.name))
                return a.name == b.name;
            return a.id != 0 && a.id == b.id;
        }

        static bool IsSpecial(HyprlandWorkspace workspace) =>
            workspace != null && (workspace.id < 0 || (workspace.name?.StartsWith("special:") ?? false));

        static bool HasSpecialOpen(HyprlandMonitor monitor) =>
            monitor?.specialWorkspace != null && (!string.IsNullOrEmpty(monitor.specialWorkspace.name) || monitor.specialWorkspace.id != 0);

        /// <summary>
        /// The workspace shown on the avatar's monitor. With <paramref name="intoSpecial"/>, the special workspace
        /// open on top of it, if there is one.
        /// </summary>
        HyprlandWorkspace AvatarMonitorWorkspace(bool intoSpecial = false)
        {
            var monitor = AvatarMonitor();
            if (monitor == null)
                return null;
            return intoSpecial && HasSpecialOpen(monitor) ? monitor.specialWorkspace : monitor.activeWorkspace;
        }

        /// <summary>XWayland mode: moves Unity's window to a workspace (special and named ones go by name).</summary>
        async Task MoveUnityWindowToAsync(HyprlandWorkspace workspace)
        {
            if (_Window == null || workspace == null)
                return;
            if (workspace.id > 0 && !IsSpecial(workspace))
                await _HyprlandDispatcher.MoveWindowToWorkspace(_Window.address, workspace.id, true);
            else if (!string.IsNullOrEmpty(workspace.name))
                await _HyprlandDispatcher.MoveWindowToWorkspace(_Window.address, IsSpecial(workspace) ? workspace.name : "name:" + workspace.name, true);
            _Window.workspace = workspace;
        }

        HyprlandMonitor AvatarMonitor()
        {
            if (_Monitors == null || WaylandLayerHost.Instance is not { } host)
                return null;
            var name = host.OutputName;
            var monitor = string.IsNullOrEmpty(name) ? null : _Monitors.FirstOrDefault(m => m.name == name);
            if (monitor != null)
                return monitor;
            var r = host.Rect;
            var center = new Vector2Int(r.x + r.width / 2, r.y + r.height / 2);
            return _Monitors.FirstOrDefault(m => new RectInt(m.position, m.size).Contains(center)) ?? _Monitors.FirstOrDefault();
        }

        /// <summary>The avatar as a client: Unity's window, or in layer mode the layer surface's geometry.</summary>
        HyprlandClient Avatar
        {
            get
            {
                if (!LayerMode || _Window == null || WaylandLayerHost.Instance is not { } host)
                    return _Window;
                var r = host.Rect;
                var monitor = AvatarMonitor();
                return new HyprlandClient
                {
                    address = _Window.address,
                    at = new[] { r.x, r.y },
                    size = new[] { r.width, r.height },
                    initialClass = _Window.initialClass,
                    title = _Window.title,
                    pid = _OwnPid,
                    floating = true,
                    pinned = ShowOnAllWorkspaces || _AvatarHome == null,
                    hidden = !host.Visible,
                    fullscreen = 0,
                    monitor = monitor?.id ?? _Window.monitor,
                    workspace = _AvatarHome ?? monitor?.activeWorkspace ?? _Window.workspace,
                    focusHistoryID = _Window.focusHistoryID,
                };
            }
        }

        /// <summary>Brings the avatar to the workspace shown on its monitor (tray "raise window").</summary>
        public async void BringAvatarToCurrentWorkspace()
        {
            if (!LayerMode)
                return;
            _Monitors = await _HyprlandDispatcher.GetMonitorsAsync();
            // into the special workspace if one is open there: otherwise it would stay covered by it
            if (_SnappedWindow == null)
                _AvatarHome = AvatarMonitorWorkspace(intoSpecial: true);
            await RefreshAvatarVisibilityAsync(false);
        }

        void TriggerImidiateUpdates()
        {
            // inits high poling rates
            _ImidiateStopWatch.Reset();
            _ImidiateStopWatch.Start();
            _NextCursorPoll = _NextWindowsPoll = 0;
        }

        // polling: the cursor feeds eye tracking, drags and (XWayland) click-through; the window list feeds sitting.
        // Faster for a moment after the layout changed (TriggerImidiateUpdates), while dragging, or with the pointer
        // over the XWayland window. (This used to poll every millisecond and kept a CPU core busy.)
        const int _CursorPollIdleMs = 50;
        const int _CursorPollBusyMs = 16;
        const int _WindowsPollIdleMs = 250;
        const int _WindowsPollBusyMs = 33;
        readonly Stopwatch _PollClock = Stopwatch.StartNew();
        long _NextCursorPoll;
        long _NextWindowsPoll;

        async Task UpdateAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    // check if the avatar window has been identified
                    if (_Window == null)
                    {
                        // initial setup
                        var workspace = await _HyprlandDispatcher.GetActiveWorkspace();
                        _CurrentWorkspace = workspace.id;
                        _Monitors = await _HyprlandDispatcher.GetMonitorsAsync();
                        if (!_DecorationsKnown)
                            await UpdateDecorationSettingsAsync();
                        await UpdateLayersAsync();
                        await UpdateWindowsAsync();
                        if (_Window != null)
                            await SetInitialWindowPropsAsync();
                        else
                            await Task.Delay(100, cancellationToken);
                    }
                    else
                    {
                        if (_PresenterStopped && !_UnityWindowRestored)
                            await RestoreUnityWindowAsync();
                        // the "show on all workspaces" setting was changed
                        if (LayerMode && _LastShowOnAllWorkspaces != ShowOnAllWorkspaces)
                        {
                            _LastShowOnAllWorkspaces = ShowOnAllWorkspaces;
                            await RefreshAvatarVisibilityAsync();
                        }
                        var busy = _ImidiateStopWatch.IsRunning || _MouseOverWindow || WatchWindows;
                        if (_PollClock.ElapsedMilliseconds >= _NextCursorPoll)
                        {
                            _LastCursorPosition = await _HyprlandDispatcher.GetCursorPositionAsync();
                            _NextCursorPoll = _PollClock.ElapsedMilliseconds + (busy || (LayerMode && IsDragging) ? _CursorPollBusyMs : _CursorPollIdleMs);
                            // with the layer surface the input region comes from the frame's alpha
                            if (!LayerMode)
                                await UpdateFocusableAsync();
                        }
                        if (_PollClock.ElapsedMilliseconds >= _NextWindowsPoll)
                        {
                            await UpdateWindowsAsync();
                            _NextWindowsPoll = _PollClock.ElapsedMilliseconds + (busy ? _WindowsPollBusyMs : _WindowsPollIdleMs);
                        }
                        // stop high polling rates after _ImidiateStopWatchRuntime elapsed
                        if (_ImidiateStopWatch.IsRunning && _ImidiateStopWatch.Elapsed >= _ImidiateStopWatchRuntime)
                            _ImidiateStopWatch.Stop();
                        var wait = Math.Min(_NextCursorPoll, _NextWindowsPoll) - _PollClock.ElapsedMilliseconds;
                        await Task.Delay((int)Math.Clamp(wait, 4, _CursorPollIdleMs), cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    ShowError(ex.ToString());
                    await Task.Delay(100);
                }
            }
        }

        async Task UpdateLayersAsync()
        {
            // sync layers 
            var layersPerMonitor = await _HyprlandDispatcher.GetLayersAsync();
            var topBars = new List<RectInt>();
            foreach (var monitorName in layersPerMonitor.Keys)
            {
                var levels = layersPerMonitor[monitorName];
                var onMonitor = _Monitors?.FirstOrDefault(a => a.name == monitorName);
                foreach (var levelKey in levels.levels.Keys)
                {
                    var level = int.Parse(levelKey);
                    if (level == _LayerTop || level == _LayerBottom)
                    {
                        var layers = levels.levels[levelKey];
                        foreach (var layer in layers)
                        {
                            // a bar along the top of the monitor: to hang from (not in the window list). One that reserves no
                            // space hides by itself (its layer stays as it is then, only see-through): nothing to hang from
                            int reservedTop = onMonitor?.reserved is { Length: >= 2 } reserved ? reserved[1] : 0;
                            if (onMonitor != null && reservedTop > 0 && layer.pid != _OwnPid &&
                                WindowManager.IsTopBar(new RectInt(layer.posVector, layer.sizeVector), new RectInt(onMonitor.position, onMonitor.size)))
                            {
                                // a layer taller than the space it reserves is see-through below it (a margin, a
                                // shadow, room for popups): the bar ends where its space does
                                var bar = new RectInt(layer.posVector, layer.sizeVector);
                                if (reservedTop < bar.height) bar.height = reservedTop;
                                topBars.Add(bar);
                            }
                            if(layer.posVector.y == 0)
                                continue;
                            // the avatar's own layer surface
                            if (layer.pid == _OwnPid)
                                continue;
                            _Layers[layer.addressIntPtr] = new HyprlandClient
                            {
                                address = layer.address,
                                at = new int[] { layer.posVector.x, layer.posVector.y },
                                floating = false,
                                size = new int[] { layer.sizeVector.x, layer.sizeVector.y },
                                pinned = true,
                                initialClass = layer.name,
                                pid = layer.pid,
                                monitor = _Monitors.FirstOrDefault(a => a.name == monitorName)?.id ?? 0
                            };
                        }
                    }
                }
            }

            _TopBars = topBars.ToArray();

            foreach (var address in _Layers.Keys)
            {
                if(_Layers[address].initialClass == "hyprland.imaginary")
                    continue;
                if (!layersPerMonitor.Any(a => a.Value.levels.Any(b => b.Value.Any(c => c.addressIntPtr == address))))
                {
                    // ShowError($"Remove Layer: {_Layers[address].initialClass} {address}");
                    _Layers.TryRemove(address, out _);
                }
            }

            // create imaginary layers on each monitor when allowHyprlandMonitorSitting is enabled
            if (_Monitors != null && _Monitors.Length > 0)
            {
                foreach (var monitor in _Monitors)
                {
                    var pointer = new IntPtr(monitor.name.GetHashCode());
                    if(!SaveLoadHandler.Instance.data.allowHyprlandMonitorSitting)
                    {
                        if(_Layers.ContainsKey(pointer))
                        {
                            // ShowError($"Remove imaginary layer: {monitor.name}");
                            _Layers.TryRemove(pointer, out _);
                        }
                        continue;
                    }
                    
                    if (!_Layers.ContainsKey(pointer))
                    {
                        _Layers[pointer] = new HyprlandClient
                        {
                            address = IntPtrToHex(pointer),
                            at = new int[] { monitor.position.x, monitor.position.y + monitor.size.y - 2 },
                            floating = false,
                            size = new int[] { monitor.size.x, 100 },
                            pinned = true,
                            initialClass = "hyprland.imaginary",
                            title = monitor.name,
                            pid = 0,
                            monitor = monitor.id
                        };
                        //ShowError($"Create imaginary layer: {monitor.name}, pos:{_Layers[pointer].atVector}, size:{_Layers[pointer].sizeVector}");
                    }
                }
            }
            // ShowError("------");
            // foreach(var layers in _Layers.Values)
            //     ShowError($"{layers.address}: {layers.monitor} {layers.title} {layers.atVector} {layers.sizeVector}");
            // ShowError("------");
        }

        ConcurrentDictionary<IntPtr, HyprlandClient> _Layers;
        volatile RectInt[] _TopBars = Array.Empty<RectInt>();

        /// <summary>The layers along the top of a monitor (bars), as last seen.</summary>
        public RectInt[] GetTopBars() => _TopBars;

        int _LastHashCode = 0;

        async Task UpdateWindowsAsync()
        {
            var clients = await _HyprlandDispatcher.GetClientsAsync(_LastHashCode);
            // layout has not changed => skip (not even parsed)
            if (clients.hashCode == _LastHashCode || clients.clients == null)
                return;
            _LastHashCode = clients.hashCode;

            var lastWindowSize = _Window?.sizeVector;
            var lastWindowPos = _Window?.atVector;
            var lastMonitor = _Window?.monitor;
            var lastWorkSpace = _Window?.workspace;
            // detect avatar window
            if (_Window == null)
                _Window = clients.clients.FirstOrDefault(a => a.pid == Process.GetCurrentProcess().Id);
            else
                _Window = clients.clients.FirstOrDefault(a => a.address == _Window.address);
            if (_Window == null)
                return;
            
            // hyprland does not immidiatly update the monitor and workspace of the avatar window
            // (in layer mode the window is hidden and the layer surface tells where the avatar is)
            if(!LayerMode && _Monitors?.Any() == true)
            {
                var centerX = _Window.atVector.x + (_Window.sizeVector.x / 2);
                var centerY = _Window.atVector.y + (_Window.sizeVector.y / 2);
                var center = new Vector2Int(centerX,centerY);
                var monitor = _Monitors.FirstOrDefault(a => new RectInt(a.position,a.size).Contains(center));
                if(monitor != null)
                {
                    
                    if(monitor.id != _Window.monitor)
                    {
                        // ShowError($"Monitor does not match, remapped: {_Window.monitor} > {monitor.id}");
                        _Window.monitor = monitor.id;
                        _Window.workspace = monitor.activeWorkspace;
                    }
                }
                else if(lastMonitor != null)
                {
                    if(lastMonitor.Value != _Window.monitor)
                    {
                        // ShowError($"Last Monitor does not match, remapped: {_Window.monitor} > {lastMonitor.Value}");
                        _Window.monitor = lastMonitor.Value;
                        _Window.workspace = lastWorkSpace;
                    }
                }
            }

            // window change outside, fix it (to the size asked for: a resize of ours may land between two updates)
            var keepSize = _RequestedWindowSize is { } req ? new Vector2Int(req[0], req[1]) : lastWindowSize;
            if(keepSize != null && _Window.sizeVector != keepSize)
                SetWindowSize(keepSize.Value);

            var keepPos = _RequestedWindowPos is { } reqPos ? new Vector2Int(reqPos[0], reqPos[1]) : lastWindowPos;
            if(!LayerMode && keepPos != null && _Window.atVector != keepPos)
                SetWindowPosition(keepPos.Value);

            if (LayerMode && _Window.workspace?.name != _HiddenWorkspace)
                await HideUnityWindowAsync();

            //ShowError($"Size: {_Window.sizeVector}, Postion: {_Window.atVector}");
            // sync other windows
            var closedWindows = _Clients.Where(existing => !clients.clients.Any(found => found.address == existing.Value.address)).Select(a => a.Key).ToList();
            foreach (var closedWindow in closedWindows)
                _Clients.TryRemove(closedWindow, out _);

            foreach (var client in clients.clients)
                client.topDecoration = TopDecoration(client, clients.clients);

            foreach (var client in clients.clients)
            {
                // workspace changed of the snapped window before the event caught it
                if (LayerMode)
                {
                    if (client.addressIntPtr == _SnappedWindow && _AvatarHome != null && !SameWorkspace(client.workspace, _AvatarHome) && !client.pinned)
                    {
                        _AvatarHome = client.workspace;
                        await RefreshAvatarVisibilityAsync(false);
                    }
                }
                else if(client.addressIntPtr == _SnappedWindow && !SameWorkspace(client.workspace, _Window.workspace))
                {
                    await MoveUnityWindowToAsync(client.workspace);
                }
                _Clients[client.addressIntPtr] = client;
            }

            Interlocked.Increment(ref _WindowsVersion);
            // layout changed so trigger high polling rates
            TriggerImidiateUpdates();
            // foreach(var client in _Clients)
            //     ShowError($"{client.Key}: {client.Value.address}, {client.Value.title}, {client.Value.atVector}, {client.Value.sizeVector}");
        }

        // --- window decorations ---
        // hyprctl reports a window's client area. Its visible top edge is higher: above it are the border and, with
        // the hyprbars plugin, a title bar (unless a rule turns it off for that window, which can't be queried).
        volatile bool _DecorationsKnown;
        int _BorderSize;
        public int BorderSize => _BorderSize;
        int _BarHeight;

        /// <summary>
        /// Settings > Window Feature: windows tagged <see cref="NoBarTag"/> have no hyprbars title bar (a rule turned it
        /// off for them, which hyprctl can't tell). Set from the main thread, read by the polling loop.
        /// </summary>
        public static volatile bool NoBarTagEnabled;
        public const string NoBarTag = "nobar";

        static bool HasTag(HyprlandClient window, string tag)
        {
            if (window.tags == null) return false;
            foreach (var t in window.tags)
                if (t != null && string.Equals(t.TrimEnd('*'), tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>The hyprbars title bar height of <paramref name="window"/>.</summary>
        int BarHeightOf(HyprlandClient window) => NoBarTagEnabled && HasTag(window, NoBarTag) ? 0 : _BarHeight;
        int _GapsOutTop;
        int _GapsIn;

        async Task UpdateDecorationSettingsAsync()
        {
            _BorderSize = await _HyprlandDispatcher.GetOptionIntAsync("general:border_size") ?? 0;
            // null while the plugin isn't loaded
            var barsEnabled = await _HyprlandDispatcher.GetOptionIntAsync("plugin:hyprbars:enabled");
            var barHeight = await _HyprlandDispatcher.GetOptionIntAsync("plugin:hyprbars:bar_height");
            _BarHeight = barsEnabled == 0 ? 0 : barHeight ?? 0;
            var gapsOut = await _HyprlandDispatcher.GetOptionIntsAsync("general:gaps_out");
            var gapsIn = await _HyprlandDispatcher.GetOptionIntsAsync("general:gaps_in");
            _GapsOutTop = gapsOut is { Length: > 0 } ? gapsOut[0] : 0;
            // gaps_in is top, right, bottom, left: between two windows lie one's bottom and the other's top gap
            _GapsIn = gapsIn is { Length: > 2 } ? gapsIn[0] + gapsIn[2] : gapsIn is { Length: > 0 } ? gapsIn[0] * 2 : 0;
            _DecorationsKnown = true;
        }

        /// <summary>Pixels between a window's visible top edge and its client area.</summary>
        int TopDecoration(HyprlandClient window, HyprlandClient[] all)
        {
            if (window.at == null || window.size == null || window.fullscreen != 0 || window.pid == _OwnPid)
                return 0;
            // floating windows: border plus a title bar if hyprbars is loaded
            var bar = BarHeightOf(window);
            var guess = _BorderSize + bar;
            if (window.floating)
                return guess;
            // tiled windows: their tile starts gaps_out below the monitor's bars, or gaps_in below the tile above; what
            // lies between that edge and the client area is decoration (border, title bar, group bar)
            var top = window.at[1];
            var edge = int.MinValue;
            var monitor = _Monitors?.FirstOrDefault(m => m.id == window.monitor);
            if (monitor != null)
            {
                var candidate = monitor.y + (monitor.reserved is { Length: > 1 } ? monitor.reserved[1] : 0) + _GapsOutTop;
                if (candidate <= top)
                    edge = candidate;
            }
            foreach (var other in all)
            {
                if (other == window || other.floating || other.at == null || other.size == null || other.fullscreen != 0 ||
                    !SameWorkspace(other.workspace, window.workspace))
                    continue;
                // only tiles that overlap horizontally can be above this one
                if (other.at[0] >= window.at[0] + window.size[0] || other.at[0] + other.size[0] <= window.at[0])
                    continue;
                var candidate = other.at[1] + other.size[1] + _BorderSize + _GapsIn;
                if (candidate <= top && candidate > edge)
                    edge = candidate;
            }
            var decoration = top - edge;
            // no edge found, or one far off (e.g. special workspaces are scaled down): guess
            return edge != int.MinValue && decoration <= _BorderSize + bar + 40 ? decoration : guess;
        }

        async Task UpdateFocusableAsync()
        {   
            // check if user is on an inactive workspace
            if(_Window.workspace.id != _CurrentWorkspace)
            {
                _MouseOverWindow = false;
                _CursorOver = false;
                return;
            }
            var isBigScreen = AvatarBigScreenHandler.ActiveHandlers.FirstOrDefault()?.IsBigScreenActive ?? false;
            // if the window is being dragged, in bigscreen or a menu is open the window is always focusable
            var forceFocus = MenuActions.IsAnyMenuOpen() || IsDragging || isBigScreen;
            if (forceFocus)
            {
                await SetFocusableAsync(true);
                _MouseOverWindow = true;
            }
            else
            {
                // check if the mouse is over the window before making more complicated checks
                var windowRect = new Rect(_Window.atVector.x, _Window.atVector.y, _Window.sizeVector.x, _Window.sizeVector.y);
                //ShowError($"windowRect: {windowRect}");
                //ShowError($"cursorPos: {_LastCursorPosition}");
                _MouseOverWindow = windowRect.Contains(_LastCursorPosition);
                //ShowError($"MoveOverWindow: {_MouseOverWindow}");
                if (_MouseOverWindow)
                {
                    // check if the mouse is roughly over the avatar
                    var correction = SaveLoadHandler.Instance.data.avatarSize - 0.10F;
                    var avatarScale = SaveLoadHandler.Instance.data.avatarSize - (0.28F * correction);
                    // (the window's extra height, WindowRoom, is room above and below the avatar: not part of her size)
                    var avatarHeight = (_Window.sizeVector.y - WindowRoom.ExtraHeight) * avatarScale;
                    var avatarWidth = avatarHeight / 4.5625F;
                    var verticalOffset = _Window.sizeVector.y - WindowRoom.Below - avatarHeight;
                    var horizontalOffset = (_Window.sizeVector.x - avatarWidth) / 2;

                    var avatarRectX = _Window.atVector.x + horizontalOffset;
                    var avatarRectY = _Window.atVector.y + verticalOffset;
                    var avatarRectWidth =  _Window.sizeVector.x - horizontalOffset * 2;
                    var avatarRectHeight = avatarHeight;

                    var monitor = _Monitors[_Window.monitor];
                    if(avatarRectX < monitor.position.x)
                        avatarRectX = monitor.position.x;
                    if(avatarRectX + avatarWidth > monitor.position.x + monitor.width)
                        avatarRectX = (monitor.width + monitor.position.x) - avatarWidth;

                    var avatarRect = new Rect(avatarRectX, avatarRectY,avatarRectWidth, avatarRectHeight);
                    //ShowError($"avatarRect: {avatarRect}");
                    var cursorOver = avatarRect.Contains(_LastCursorPosition);
                    if (_CursorOver != cursorOver)
                    {
                        await SetFocusableAsync(cursorOver);
                        _CursorOver = cursorOver;
                    }
                }
                //ShowError($"CursorOver: {_CursorOver}");
            }
        }

        HyprlandMonitor[] _Monitors;

        public Vector2Int GetMousePosition()
        {
            // main thread: while the pointer is over the layer surface its events are exact. During a drag Hyprland
            // stops sending them once the pointer is on another monitor; then hyprctl's position (polled fast while
            // dragging) takes over.
            if (LayerMode && LayerInput.HasGlobalPosition &&
                (!IsDragging || Time.unscaledTime - LayerInput.LastMotionTime < 0.05f))
                return ClampToMonitors(LayerInput.GlobalPosition);
            //ShowError(_LastCursorPosition);
            return _LastCursorPosition;
        }

        /// <summary>
        /// The pointer is always on a monitor, but at the bottom/right edge Hyprland reports the edge itself
        /// (y = 1080 on a 1080 px high monitor), which lies outside it.
        /// </summary>
        Vector2Int ClampToMonitors(Vector2Int point)
        {
            var monitors = _Monitors;
            if (monitors == null || monitors.Length == 0)
                return point;
            var best = point;
            var bestDistance = long.MaxValue;
            foreach (var m in monitors)
            {
                var clamped = new Vector2Int(Math.Clamp(point.x, m.x, m.x + m.width - 1), Math.Clamp(point.y, m.y, m.y + m.height - 1));
                if (clamped == point)
                    return point;
                long dx = clamped.x - point.x, dy = clamped.y - point.y;
                if (dx * dx + dy * dy < bestDistance)
                {
                    bestDistance = dx * dx + dy * dy;
                    best = clamped;
                }
            }
            return best;
        }

        private bool _CurrentFocusState;

        async Task SetFocusableAsync(bool focusable)
        {
            if(focusable != _CurrentFocusState)
            {
                _CurrentFocusState = focusable;
                // ShowError(focusable);
                await _HyprlandDispatcher.SetPropAsync(_Window.address, "no_focus", !focusable);
            }
        }

        public async void SetWindowPosition(Vector2Int position)
        {
            if (LayerMode)
            {
                WaylandLayerHost.Instance?.SetPosition(position);
                return;
            }
            //ShowError(position);
            _RequestedWindowPos = new[] { position.x, position.y };
            await _HyprlandDispatcher.MoveWindowPixelExactAsync(_Window.address, position);
            _Window.at = new int[] { position.x, position.y };
            TriggerImidiateUpdates();
        }

        public async void SetWindowSize(Vector2Int size)
        {
            //ShowError(size);
            _RequestedWindowSize = new[] { size.x, size.y };
            await _HyprlandDispatcher.ResizewindowpixelExactWindowSizeAsync(_Window.address, size);
            _Window.size = new int[] { size.x, size.y };
            TriggerImidiateUpdates();
        }

        public Vector2Int GetWindowPosition()
        {
            if (LayerMode && WaylandLayerHost.Instance is { } host)
                return host.Position;
            return _Window.atVector;
        }

        private static void ShowError(object messageObject, [CallerMemberName] string callsource = "")
        {
            Console.WriteLine($"\u001b[31m{nameof(HyprlandManager)}.{callsource}: {messageObject}\u001b[0m");
        }

        public int GetWindowPid(IntPtr window)
        {
            var pid = -1;
            if (window == _XUnityWindow)
            {
                if (_Window == null)
                    return _OwnPid;
                window = _Window.addressIntPtr;
            }
            if (_Clients.ContainsKey(window))
                pid = _Clients[window].pid;
            // ShowError($"{IntPtrToHex(window)} {pid}");
            return pid;
        }

        public List<IntPtr> FindWindowsByPid(int targetPid)
        {
            var windows = _Clients.Where(a => a.Value.pid == targetPid).Select(a => a.Key).ToList();
            // ShowError($"{targetPid} {string.Join(",",windows.Select(a => IntPtrToHex(a)))}");
            return windows;
        }

        public List<IntPtr> GetAllWindows()
        {
            var windows = _Clients.Keys.ToList();
            // ShowError(string.Join(",",windows));
            return windows;
        }

        public bool IsWindowVisible(IntPtr window)
        {
            var client = FindClientByWindowId(window);
            var hidden = !client?.hidden ?? true;
            //ShowError($"{IntPtrToHex(window)} {hidden}");
            return hidden;
        }

        public void SetTopmost(bool topmost)
        {
            // native Wayland: overlay layer = above everything, bottom layer = below all windows
            if (LayerMode)
            {
                WaylandLayerHost.Instance?.SetTopmost(topmost);
                return;
            }
            // an XWayland window can't be kept on top by Hyprland
        }

        public bool IsWindowFullscreen(IntPtr window)
        {
            var client = FindClientByWindowId(window);
            var fullscreen = client?.fullscreen == 2;
            //ShowError($"{IntPtrToHex(window)} {fullscreen}");
            return fullscreen;
        }

        public bool IsWindowMaximized(IntPtr window)
        {
            var client = FindClientByWindowId(window);
            var maximixed = client?.fullscreen == 1;
            //ShowError($"{IntPtrToHex(window)} {maximixed}");
            return maximixed;
        }

        public Vector2Int GetWindowSize(IntPtr window)
        {
            var w = FindClientByWindowId(window);
            if (w == null)
                w = Avatar;
            return w?.sizeVector ?? Vector2Int.zero;
        }

        public Vector2Int GetTotalDisplaySize()
        {
            var rects = GetAllMonitors();
            var minX = Math.Abs(rects.Min(a => a.Rect.x));
            var minY = Math.Abs(rects.Min(a => a.Rect.y));
            var maxX = rects.Max(a => a.Rect.x);
            var maxY = rects.Max(a => a.Rect.y);
            var rightMost = rects.OrderByDescending(a => a.Rect.x).FirstOrDefault().Rect;
            var bottomMost = rects.OrderByDescending(a => a.Rect.y).FirstOrDefault().Rect;

            var width = minX + maxX + rightMost.width;
            var height = minY + maxY + bottomMost.height;
            var display = new Vector2Int(width, height);
            // ShowError(display);
            return display;
        }

        public bool GetWindowRect(IntPtr window, out RectInt rect) => GetWindowRect(window, out rect, false);

        /// <summary>The whole window, including the tiled windows GetWindowRect cuts down to their top strip.</summary>
        public bool GetFullWindowRect(IntPtr window, out RectInt rect) => GetWindowRect(window, out rect, true);

        bool GetWindowRect(IntPtr window, out RectInt rect, bool full)
        {
            var w = FindClientByWindowId(window);
            if (w == null)
            {
                ShowError($"{IntPtrToHex(window)}");
                rect = RectInt.zero;
                return false;
            }
            var pos = w.atVector;
            var size = w.sizeVector;
            // the visible top edge: the avatar sits on the border / title bar, not on the client area below them
            if (w.topDecoration > 0)
            {
                pos.y -= w.topDecoration;
                size.y += w.topDecoration;
            }
            // tiled windows returned  with reduced height to enable snapping
            if (!full && w.address != _Window?.address && !w.floating)
                size = new Vector2Int(w.sizeVector.x, 100); 
            rect = new RectInt(pos, size);
            // ShowError($"{IntPtrToHex(window)} {rect} {w.initialClass}");
            return true;
        }

        HyprlandClient FindClientByWindowId(IntPtr window)
        {
            if (_Window == null)
                return null;
            if (window == _XUnityWindow || window == _Window.addressIntPtr)
                return Avatar;
            if (_Clients.ContainsKey(window))
                return _Clients[window];
            if (_Layers.ContainsKey(window))
                return _Layers[window];
            return null;
        }

        Dictionary<IntPtr, HyprlandClient> GetAllClientsOnWorkspace()
        {
            if (_Window == null)
                return null;
            var windows = new Dictionary<IntPtr, HyprlandClient>();
            // (shown on all workspaces and not sitting on a window: the windows around her are those of the workspace shown,
            // not of the one she was put down on)
            var workspace = (LayerMode && ShowOnAllWorkspaces && _SnappedWindow == null && !IsSpecial(_AvatarHome)
                ? AvatarMonitorWorkspace() : null) ?? Avatar.workspace;
            foreach (var client in _Clients.ToList())
            {
                if (SameWorkspace(client.Value.workspace, workspace) || client.Value.pinned)
                    windows.Add(client.Key, client.Value);
            }
            return windows;
        }

        public List<IntPtr> GetClientStackingList()
        {
            var windowsOnWorkspace = GetAllClientsOnWorkspace();
            var stacking = new List<IntPtr>();

            if (_Window != null)
            {
                // remove the avatar window
                windowsOnWorkspace.Remove(_Window.addressIntPtr);
                // add surfaces in selected layers
                var monitor = Avatar.monitor;
                stacking.AddRange(_Layers.Where(a => a.Value.monitor == monitor).Select(a => a.Key));
            }
            // add the tiled windows
            stacking.AddRange(windowsOnWorkspace.Where(a => !a.Value.floating).Select(a => a.Key));
            // add floating windows
            stacking.AddRange(windowsOnWorkspace.Where(a => a.Value.floating).OrderBy(a => a.Value.focusHistoryID).Select(a => a.Key));
            // ShowError(string.Join(",", stackingPointers));
            return stacking;
        }

        /// <summary>
        /// Like GetClientStackingList, over every monitor: the windows of the workspaces shown (an open special
        /// workspace covering its monitor's), and the layers of all monitors. Hidden workspaces are left out.
        /// </summary>
        public List<IntPtr> GetVisibleStackingList()
        {
            var stacking = new List<IntPtr>();
            if (_Window == null || _Monitors == null)
                return stacking;
            var monitors = _Monitors.ToList();
            bool Shown(HyprlandWorkspace ws) => monitors.Any(m =>
                HasSpecialOpen(m) ? SameWorkspace(ws, m.specialWorkspace) : SameWorkspace(ws, m.activeWorkspace));
            var windows = _Clients.ToList().Where(a => a.Key != _Window.addressIntPtr && !a.Value.hidden &&
                                                       (a.Value.pinned || Shown(a.Value.workspace))).ToList();
            stacking.AddRange(_Layers.Select(a => a.Key));
            stacking.AddRange(windows.Where(a => !a.Value.floating).Select(a => a.Key));
            stacking.AddRange(windows.Where(a => a.Value.floating).OrderBy(a => a.Value.focusHistoryID).Select(a => a.Key));
            return stacking;
        }

        /// <summary>Poll the windows fast, whether or not they change. Set on the main thread.</summary>
        public volatile bool WatchWindows;

        int _WindowsVersion;
        /// <summary>Counts the changes of the window list.</summary>
        public int WindowsVersion => Volatile.Read(ref _WindowsVersion);

        /// <summary>
        /// The floating windows shown on the avatar's monitor that she may move: not fullscreen or maximized ones, and none
        /// while she isn't shown or a special workspace covers her.
        /// </summary>
        public List<WindowManager.FloatingWindow> GetFloatingWindows()
        {
            var found = new List<WindowManager.FloatingWindow>();
            var avatar = Avatar;
            var monitor = avatar == null ? null : _Monitors?.FirstOrDefault(m => m.id == avatar.monitor);
            if (monitor == null || avatar.hidden)
                return found;
            var special = HasSpecialOpen(monitor);
            if (special && !SameWorkspace(monitor.specialWorkspace, _AvatarHome))
                return found;
            var shown = special ? monitor.specialWorkspace : monitor.activeWorkspace;
            var reserved = monitor.reserved is { Length: >= 4 } r ? r : new int[4];
            // (width and height are the mode's: turned and scaled, they are what windows are placed in)
            bool turned = monitor.transform % 2 != 0;
            float scale = monitor.scale > 0f ? monitor.scale : 1f;
            var work = Rect.MinMaxRect(monitor.x + reserved[0], monitor.y + reserved[1],
                monitor.x + (turned ? monitor.height : monitor.width) / scale - reserved[2],
                monitor.y + (turned ? monitor.width : monitor.height) / scale - reserved[3]);
            foreach (var client in _Clients.Values)
            {
                if (!client.floating || client.fullscreen != 0 || client.hidden || client.pid == _OwnPid || client.at == null ||
                    client.size == null || client.monitor != monitor.id || !(client.pinned || SameWorkspace(client.workspace, shown)))
                    continue;
                int top = Math.Max(0, client.topDecoration), x = client.at[0], y = client.at[1];
                found.Add(new WindowManager.FloatingWindow
                {
                    Id = client.addressIntPtr,
                    Client = new RectInt(client.atVector, client.sizeVector),
                    Frame = Rect.MinMaxRect(x - _BorderSize, y - top, x + client.size[0] + _BorderSize, y + client.size[1] + _BorderSize),
                    Work = work,
                });
            }
            return found;
        }

        /// <summary>Moves another app's window, if it still floats. Where it went shows in the next window list.</summary>
        public async void MoveFloatingWindow(IntPtr window, Vector2Int position)
        {
            if (!_Clients.TryGetValue(window, out var client) || !client.floating || client.fullscreen != 0 || client.pid == _OwnPid)
                return;
            try
            {
                await _HyprlandDispatcher.MoveWindowPixelExactAsync(client.address, position);
                TriggerImidiateUpdates();
            }
            catch (Exception ex)
            {
                ShowError(ex.ToString());
            }
        }

        public List<(IntPtr Id, RectInt Rect)> GetAllMonitors()
        {
            if (_Monitors == null)
                return new List<(IntPtr Id, RectInt Rect)>();
            var monitors = _Monitors.Select(a => (new IntPtr(a.id), new RectInt(a.position, a.size))).ToList();
            // ShowError(string.Join(";", monitors.Select(a => $"{a.Item1}:({a.Item2})")));
            return monitors;
        }

        public bool IsDesktop(IntPtr window)
        {
            // wayland handles such things via surfaces in the background layers,
            // surfaces in the background layer are already filtered out
            return false;
        }

        public bool IsDock(IntPtr window)
        {
            // if the window is on a layer its a surface
            return _Layers.ContainsKey(window);
        }

        public string GetWindowTitle(IntPtr window) => FindClientByWindowId(window)?.title ?? string.Empty;

        /// <summary>The window with the keyboard focus, as of the last client list (zero: none).</summary>
        public IntPtr GetActiveWindow()
        {
            foreach (var client in _Clients)
                if (client.Value.focusHistoryID == 0) return client.Key;
            return IntPtr.Zero;
        }

        public string GetClassName(IntPtr window)
        {
            var className = FindClientByWindowId(window)?.initialClass ?? string.Empty;
            // ShowError($"{IntPtrToHex(window)} : {className}");
            return className;
        }

        IntPtr? _XUnityWindow;

        public void SetXUnityWindow(IntPtr unityWindow)
        {
            // store the XWindow so that the hyprland manager recognizes it as the avatarwindow
            // ShowError(IntPtrToHex(unityWindow));
            _XUnityWindow = unityWindow;
        }

        IntPtr? _SnappedWindow;

        public async void SetSnapedWindow(IntPtr window)
        {
            if (LayerMode)
            {
                SetSnappedWindowLayer(window);
                return;
            }
            // set the snapped window and sync the pin state
            if (window != IntPtr.Zero)
            {
                _SnappedWindow = window;
                await SetPinStateAsync();
            }
            else
            {
                _SnappedWindow = null;
                await RestorePinStateAsync();
            }
            //ShowError($"SnappedWindow: {IntPtrToHex(window)}");
        }

        async void SetSnappedWindowLayer(IntPtr window, bool force = false)
        {
            try
            {
                // AvatarWindowHandler repeats this every frame (e.g. "not sitting" while sitting is off): only changes count
                var current = _SnappedWindow ?? IntPtr.Zero;
                if (!force && window == current)
                    return;
                if (window != IntPtr.Zero)
                {
                    _SnappedWindow = window;
                    // sitting on a pinned window: shown everywhere; on a window: shown with its workspace
                    if (_Layers.ContainsKey(window))
                    {
                        // a bar or the screen's bottom edge is on every workspace, but the avatar keeps the workspace
                        // it was put down on (unless "show on all workspaces" is on); put there in a special
                        // workspace, it stays in that (on every workspace, the special one would cover it)
                        var monitor = AvatarMonitor();
                        if (HasSpecialOpen(monitor) && (IsSpecial(_AvatarHome) || IsDragging))
                            _AvatarHome = monitor.specialWorkspace;
                        else if (!IsSpecial(_AvatarHome))
                            _AvatarHome = ShowOnAllWorkspaces ? null : AvatarMonitorWorkspace() ?? _AvatarHome;
                    }
                    else if (_Clients.TryGetValue(window, out var client))
                        _AvatarHome = client.pinned ? null : client.workspace;
                }
                else
                {
                    _SnappedWindow = null;
                    // stays where it is: on the monitor's workspace, or in its special workspace (shown or not)
                    if (!IsSpecial(_AvatarHome))
                        _AvatarHome = AvatarMonitorWorkspace();
                    else if (AvatarMonitor() is { } monitor && HasSpecialOpen(monitor))
                        _AvatarHome = monitor.specialWorkspace;
                }
                await RefreshAvatarVisibilityAsync(false);
            }
            catch (Exception ex)
            {
                ShowError(ex.ToString());
            }
        }

        async Task RestorePinStateAsync()
        {
            // restore the pin state after unsnapping the window
            if (_DefaultPinState.HasValue && _Window.pinned != _DefaultPinState.Value)
            {
                await _HyprlandDispatcher.TogglePinAsync(_Window.address);
                _DefaultPinState = null;
            }
        }

        async Task SetPinStateAsync()
        {
            // get the default pin state
            if (_DefaultPinState == null)
                _DefaultPinState = _Window.pinned;
            // set the pin state to that of the window (a bar or the screen's edge is on every workspace, but the
            // avatar sitting on it keeps its workspace: no pin for those)
            if (_Clients.ContainsKey(_SnappedWindow.Value) && _Window.pinned != _Clients[_SnappedWindow.Value].pinned)
                await _HyprlandDispatcher.TogglePinAsync(_Window.address);
        }
    }
}