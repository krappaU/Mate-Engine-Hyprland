using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using APIs.Wayland;
using Newtonsoft.Json.Linq;
using Tmds.DBus;
using UnityEngine;

/// <summary>What the script in the desktop calls (Resources/KWinScript.txt, CinnamonScript.txt).</summary>
[DBusInterface("org.mateengine.Desktop")]
public interface IDesktopReports : IDBusObject
{
    Task WindowsAsync(string json);
    Task PointerAsync(string position);
    /// <summary>Answered once there is something to do, or with "" after a while; the script then asks again.</summary>
    Task<string> NextAsync(string nothing);
}

/// <summary>
/// A desktop that runs our script inside it: the script reports the windows, the workspaces and the pointer over D-Bus
/// whenever they change, and moves windows. It is stopped when the app quits, and stops by itself when the app is gone.
/// </summary>
public abstract class ScriptedWindowManager : DesktopWindowManager, IDesktopReports
{
    static readonly TimeSpan AnswerAfter = TimeSpan.FromSeconds(10); // (D-Bus calls time out after 25 s)

    public ObjectPath ObjectPath => new("/org/mateengine/Desktop");

    readonly Connection _connection = new(Address.Session);
    readonly object _commandLock = new();
    readonly Dictionary<string, string> _commands = new(); // the last one about each window
    TaskCompletionSource<bool> _commandAdded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool _answers, _loaded, _disposed;

    /// <summary>The desktop's name, for the log.</summary>
    protected abstract string Name { get; }
    /// <summary>What the desktop has to be for the script to work, for the log.</summary>
    protected abstract string Needs { get; }
    /// <summary>Starts the script (its @SERVICE@ and @PID@ are filled in). Not on the main thread.</summary>
    protected abstract Task Load(Connection connection, string script);
    protected abstract Task Unload();

    /// <summary>Call it from the main thread.</summary>
    protected void Start(string resource)
    {
        var source = Resources.Load<TextAsset>(resource).text;
        WaylandLayerHost.CursorPositionFallback = () => PointerKnown ? GetMousePosition() : null;
        WaylandLayerHost.KeyboardWanted = wanted => Send("focus", wanted ? "keyboard" : "refocus");
        Task.Run(() => Connect(source));
    }

    async Task Connect(string source)
    {
        try
        {
            var info = await _connection.ConnectAsync();
            await _connection.RegisterObjectAsync(this);
            await Load(_connection, source.Replace("@SERVICE@", info.LocalName).Replace("@PID@", OwnPid.ToString()));
            _loaded = true;
            if (_disposed) await Unload();
            await Task.Delay(3000);
            if (!_answers && !_disposed) Log($"{Name}'s script doesn't answer ({Needs} is needed): she doesn't know about windows");
        }
        catch (Exception e)
        {
            Log($"no connection to {Name}, she doesn't know about windows: {e.Message}");
        }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_loaded) Task.Run(Unload).Wait(1000);
        }
        catch (Exception e)
        {
            Log($"{Name}'s script was not stopped: {e.Message}");
        }
        _connection.Dispose();
    }

    #region Called by the script

    Task IDesktopReports.WindowsAsync(string json)
    {
        try
        {
            var state = JObject.Parse(json);
            var desktop = new Desktop { Workspace = (string)state["desktop"] ?? "", Active = (string)state["active"] ?? "" };
            desktop.Workspaces = state["desktops"]?.Select(d => (string)d).ToArray() ?? Array.Empty<string>();
            foreach (var screen in state["screens"])
                desktop.WorkAreas[(string)screen["name"]] = RectOf(screen["work"]);
            desktop.Windows = state["windows"].Where(w => !IsAvatar((int)w["pid"])).Select(w => new Window
            {
                Key = (string)w["id"],
                Id = IdOf((string)w["id"]),
                Class = (string)w["class"] ?? "",
                Title = (string)w["title"] ?? "",
                Pid = (int)w["pid"],
                Rect = RectOf(w["rect"]),
                Hidden = (bool)w["hidden"],
                Fullscreen = (bool)w["full"],
                Maximized = (bool)w["max"],
                Floating = (bool)w["float"],
                Dock = (bool)w["dock"],
                Workspaces = w["desktops"] is JArray { Count: > 0 } on ? on.Select(d => (string)d).ToArray() : null,
            }).ToArray();
            if (!_answers)
            {
                _answers = true;
                Log($"{Name}'s script answers: {desktop.Windows.Length} windows, {desktop.WorkAreas.Count} screens");
                Host?.SetInitialMonitor(RectOf(state["screen"]));
            }
            Publish(desktop);
        }
        catch (Exception e)
        {
            Log($"{Name}'s window list: {e}");
        }
        return Task.CompletedTask;
    }

    static readonly string OwnComm = CommOf(OwnPid);
    readonly ConcurrentDictionary<int, bool> _avatars = new();

    /// <summary>Another avatar ("More avatars"): KWin and Cinnamon list the surface she shows on, it is no window to sit on.</summary>
    bool IsAvatar(int pid) => pid > 0 && _avatars.GetOrAdd(pid, p => OwnComm != "" && CommOf(p) == OwnComm);

    /// <summary>The name of a process, "" when it can't be read.</summary>
    static string CommOf(int pid)
    {
        try
        {
            return File.ReadAllText($"/proc/{pid}/comm").Trim();
        }
        catch (Exception)
        {
            return "";
        }
    }

    static RectInt RectOf(JToken r)
    {
        // (coordinates have fractions on scaled screens; the size must not change while a window moves)
        return new RectInt(Mathf.RoundToInt((float)r[0]), Mathf.RoundToInt((float)r[1]), Mathf.RoundToInt((float)r[2]), Mathf.RoundToInt((float)r[3]));
    }

    Task IDesktopReports.PointerAsync(string position)
    {
        var comma = position.IndexOf(',');
        if (comma > 0 && int.TryParse(position[..comma], out int x) && int.TryParse(position[(comma + 1)..], out int y))
            SetPointer(new Vector2Int(x, y));
        return Task.CompletedTask;
    }

    async Task<string> IDesktopReports.NextAsync(string nothing)
    {
        Task added;
        lock (_commandLock) added = _commandAdded.Task;
        await Task.WhenAny(added, Task.Delay(AnswerAfter));
        lock (_commandLock)
        {
            var commands = string.Join("\n", _commands.Values);
            _commands.Clear();
            if (_commandAdded.Task.IsCompleted) _commandAdded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return commands;
        }
    }

    #endregion

    public override bool CanMoveWindows => _answers;

    public override void MoveFloatingWindow(IntPtr window, Vector2Int position)
    {
        if (KeyOf(window) is { } key) Send(key, $"move {key} {position.x} {position.y}");
    }

    void Send(string about, string command)
    {
        lock (_commandLock)
        {
            _commands[about] = command;
            _commandAdded.TrySetResult(true);
        }
    }
}
