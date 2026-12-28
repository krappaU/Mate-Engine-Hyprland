using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using APIs.Wayland;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// niri, through its socket: it sends every change of its windows and workspaces. It gives positions of floating windows
/// only, up to 26.04; later also of the tiled ones in view. It tells neither where the pointer is nor about bars.
/// </summary>
public sealed class NiriManager : DesktopWindowManager
{
    static readonly string SocketPath = Environment.GetEnvironmentVariable("NIRI_SOCKET");
    const int ReplyTimeoutMs = 2000;
    const int LeastSeen = 120; // px of a tiled window's width: with less in view it is as good as gone

    // what the events told
    readonly object _stateLock = new();
    readonly Dictionary<long, JObject> _windows = new();
    readonly Dictionary<long, JObject> _workspaces = new();
    bool _windowsKnown;
    readonly Dictionary<long, DateTime> _drops = new();
    readonly HashSet<long> _dragged = new();
    Dictionary<string, RectInt> _outputs = new();

    readonly object _moveLock = new();
    readonly Dictionary<IntPtr, Vector2Int> _moves = new();                     // where windows are to go
    readonly Dictionary<IntPtr, (Vector2Int To, DateTime At)> _moved = new();   // where they were sent last
    bool _moving;

    Socket _events;
    volatile bool _connected, _disposed;

    public NiriManager()
    {
        // (niri sends no event when a monitor moves or changes its scale)
        WaylandLayerHost.OutputsChanged = () => Task.Run(PublishState);
        new Thread(Listen) { IsBackground = true, Name = "niri events" }.Start();
    }

    public override void Dispose()
    {
        _disposed = true;
        WaylandLayerHost.OutputsChanged = null;
        _events?.Dispose();
    }

    #region Its socket

    static Socket Connect()
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            socket.Connect(new UnixDomainSocketEndPoint(SocketPath));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    static void SendLine(Socket socket, string request)
    {
        var bytes = Encoding.UTF8.GetBytes(request + "\n");
        for (int sent = 0; sent < bytes.Length;) sent += socket.Send(bytes, sent, bytes.Length - sent, SocketFlags.None);
    }

    /// <summary>One request, one answer: what is in its "Ok".</summary>
    static JToken Ask(string request)
    {
        using var socket = Connect();
        socket.ReceiveTimeout = socket.SendTimeout = ReplyTimeoutMs;
        SendLine(socket, request);
        using var reader = new StreamReader(new NetworkStream(socket), Encoding.UTF8);
        var reply = JObject.Parse(reader.ReadLine() ?? throw new IOException("no answer"));
        return reply["Ok"] ?? throw new IOException(reply["Err"]?.ToString() ?? "no answer");
    }

    void Listen()
    {
        for (int failures = 0; !_disposed && failures < 5;)
        {
            try
            {
                using var socket = _events = Connect();
                SendLine(socket, "\"EventStream\"");
                var stream = new NetworkStream(socket);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                lock (_stateLock)
                {
                    _windows.Clear();
                    _workspaces.Clear();
                    _windowsKnown = false;
                }
                while (!_disposed && reader.ReadLine() is { } line)
                {
                    var message = JObject.Parse(line);
                    if (message["WorkspacesChanged"] != null) ReadOutputs();
                    bool changed;
                    lock (_stateLock) changed = Handle(message);
                    if (!changed) continue;
                    failures = 0;
                    PublishState();
                }
                failures++;
            }
            catch (Exception e)
            {
                if (_disposed) return;
                failures++;
                Log($"niri: {e.Message}");
            }
            if (!_disposed) Thread.Sleep(1000);
        }
        if (!_disposed) Log("no connection to niri, she doesn't know about windows");
    }

    /// <summary>Takes in one event; true when it changed something.</summary>
    bool Handle(JObject message)
    {
        if (message.Properties().FirstOrDefault() is not { Value: JObject data } property) return false;
        switch (property.Name)
        {
            case "WorkspacesChanged":
                _workspaces.Clear();
                foreach (var w in data["workspaces"].OfType<JObject>()) _workspaces[(long)w["id"]] = w;
                return true;
            case "WorkspaceActivated":
            {
                if (!_workspaces.TryGetValue((long)data["id"], out var activated)) return false;
                bool focused = (bool)data["focused"];
                foreach (var w in _workspaces.Values)
                {
                    if ((string)w["output"] == (string)activated["output"]) w["is_active"] = w == activated;
                    if (focused) w["is_focused"] = w == activated;
                }
                return true;
            }
            case "WindowsChanged":
                _windows.Clear();
                _windowsKnown = true;
                foreach (var w in data["windows"].OfType<JObject>()) Note((long)w["id"], w);
                return true;
            case "WindowOpenedOrChanged":
            {
                var window = (JObject)data["window"];
                Note((long)window["id"], window);
                if ((bool)window["is_focused"]) Focus((long)window["id"]);
                return true;
            }
            case "WindowClosed":
            {
                long id = (long)data["id"];
                _dragged.Remove(id);
                _drops.Remove(id);
                return _windows.Remove(id);
            }
            case "WindowFocusChanged":
                Focus(data["id"].Type == JTokenType.Null ? -1 : (long)data["id"]);
                return true;
            case "WindowFocusTimestampChanged":
                if (!_windows.TryGetValue((long)data["id"], out var stamped)) return false;
                stamped["focus_timestamp"] = data["focus_timestamp"];
                return true;
            case "WindowLayoutsChanged":
                foreach (var change in data["changes"])
                    if (_windows.TryGetValue((long)change[0], out var window))
                    {
                        window["layout"] = change[1];
                        Note((long)change[0], window);
                    }
                return true;
            default:
                return false;
        }
    }

    void Focus(long id)
    {
        foreach (var w in _windows) w.Value["is_focused"] = w.Key == id;
    }

    /// <summary>While a window is dragged it is on no workspace and has no position; then it has both again.</summary>
    void Note(long id, JObject window)
    {
        _windows[id] = window;
        if (window["workspace_id"].Type == JTokenType.Null) _dragged.Add(id);
        else if (_dragged.Remove(id)) _drops[id] = DateTime.UtcNow;
    }

    void ReadOutputs()
    {
        var outputs = new Dictionary<string, RectInt>();
        foreach (var o in ((JObject)Ask("\"Outputs\"")["Outputs"]).Properties())
            if (o.Value["logical"] is JObject l)
                outputs[o.Name] = new RectInt((int)l["x"], (int)l["y"], (int)l["width"], (int)l["height"]);
        _outputs = outputs;
    }

    /// <summary>Where a monitor is. The presenter hears of every change; niri's answer is for before it has connected.</summary>
    bool TryGetOutput(string name, out RectInt screen)
    {
        foreach (var (n, rect) in Host?.Outputs ?? new List<(string Name, RectInt Rect)>())
            if (n == name)
            {
                screen = rect;
                return true;
            }
        return _outputs.TryGetValue(name, out screen);
    }

    #endregion

    void PublishState()
    {
        lock (_stateLock) PublishLocked();
    }

    void PublishLocked()
    {
        var focused = _workspaces.Values.FirstOrDefault(w => (bool)w["is_focused"]);
        if (focused == null || !_windowsKnown) return; // (the first events: windows and workspaces come one after the other)
        var desktop = new Desktop
        {
            Workspace = (string)focused["id"],
            Workspaces = _workspaces.Values.Select(w => (string)w["id"]).ToArray(),
            ShownOn = _workspaces.Values.Where(w => (bool)w["is_active"] && (string)w["output"] != null)
                .GroupBy(w => (string)w["output"]).ToDictionary(g => g.Key, g => (string)g.First()["id"]),
            Active = _windows.Where(w => (bool)w.Value["is_focused"]).Select(w => w.Key.ToString()).FirstOrDefault() ?? "",
        };
        // Tiled windows, then the floating ones above them; of each, the one used last is on top (of tabs, the one shown).
        desktop.Windows = _windows.OrderBy(w => (bool)w.Value["is_floating"]).ThenBy(w => FocusedAt(w.Value)).ThenBy(w => w.Key)
            .Select(w => Describe(w.Key, w.Value)).Where(w => w != null && w.Pid != OwnPid).ToArray();
        if (!_connected)
        {
            _connected = true;
            Log($"niri answers: {_windows.Count} windows, {_outputs.Count} screens");
            if ((string)focused["output"] is { } name && TryGetOutput(name, out var screen)) Host?.SetInitialMonitor(screen);
        }
        Publish(desktop);
    }

    static double FocusedAt(JObject window) =>
        window["focus_timestamp"] is JObject t ? (double)t["secs"] + (double)t["nanos"] * 1e-9 : 0;

    /// <summary>Null when niri doesn't tell where it is: out of view, being dragged, or tiled (up to 26.04).</summary>
    Window Describe(long id, JObject window)
    {
        if (window["layout"]?["tile_pos_in_workspace_view"] is not JArray at || window["workspace_id"].Type == JTokenType.Null ||
            !_workspaces.TryGetValue((long)window["workspace_id"], out var workspace) ||
            (string)workspace["output"] is not { } output || !TryGetOutput(output, out var screen)) return null;
        // (with its border)
        var size = window["layout"]["tile_size"];
        var rect = new RectInt(screen.x + Mathf.RoundToInt((float)at[0]), screen.y + Mathf.RoundToInt((float)at[1]),
            Mathf.RoundToInt((float)size[0]), Mathf.RoundToInt((float)size[1]));
        bool floating = (bool)window["is_floating"];
        // Columns scroll out of view, and never show on another monitor: only what is seen of them counts. (She stays on
        // that part, or falls.)
        if (!floating)
        {
            rect.SetMinMax(Vector2Int.Max(rect.min, screen.min), Vector2Int.Min(rect.max, screen.max));
            if (rect.width < LeastSeen || rect.height <= 0) return null;
        }
        var key = id.ToString();
        return new Window
        {
            Key = key,
            Id = new IntPtr(0x10000 + id), // (not IdOf: it has to be the same after a drag)
            Class = (string)window["app_id"] ?? "",
            Title = (string)window["title"] ?? "",
            Pid = (int?)window["pid"] ?? 0,
            Rect = rect,
            Fullscreen = !floating && rect.width >= screen.width && rect.height >= screen.height,
            Floating = floating,
            Workspaces = new[] { (string)window["workspace_id"] },
            DroppedAt = _drops.GetValueOrDefault(id),
        };
    }

    #region Moving windows

    public override bool CanMoveWindows => _connected;

    public override void MoveFloatingWindow(IntPtr window, Vector2Int position)
    {
        lock (_moveLock)
        {
            _moves[window] = position;
            if (_moving) return;
            _moving = true;
        }
        Task.Run(SendMoves);
    }

    void SendMoves()
    {
        while (true)
        {
            IntPtr window;
            Vector2Int to, from;
            lock (_moveLock)
            {
                if (_moves.Count == 0)
                {
                    _moving = false;
                    return;
                }
                (window, to) = _moves.First();
                _moves.Remove(window);
                // A position is relative to the space bars leave, which niri doesn't tell: so it is moved by a distance.
                // (From where it was sent a moment ago: the event about that may not be here yet.)
                if (_moved.TryGetValue(window, out var last) && (DateTime.UtcNow - last.At).TotalSeconds < 0.5) from = last.To;
                else if (GetWindowRect(window, out var rect)) from = rect.position;
                else continue;
                _moved[window] = (to, DateTime.UtcNow);
            }
            if (KeyOf(window) is not { } key || to == from) continue;
            try
            {
                Ask($"{{\"Action\":{{\"MoveFloatingWindow\":{{\"id\":{key},\"x\":{{\"AdjustFixed\":{to.x - from.x}}},\"y\":{{\"AdjustFixed\":{to.y - from.y}}}}}}}}}");
            }
            catch (Exception e)
            {
                Log($"niri didn't move a window: {e.Message}");
            }
        }
    }

    #endregion
}
