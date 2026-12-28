using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using APIs.Wayland;
using Newtonsoft.Json.Linq;
using Tmds.DBus;
using UnityEngine;

[DBusInterface("org.kde.kwin.Scripting")]
public interface IKWinScripting : IDBusObject
{
    Task<int> loadScriptAsync(string path, string name);
    Task<bool> unloadScriptAsync(string name);
    /// <summary>Runs the scripts that are loaded and don't run yet.</summary>
    Task startAsync();
}

/// <summary>What the script in KWin calls (Resources/KWinScript.txt).</summary>
[DBusInterface("org.mateengine.KWin")]
public interface IKWinReports : IDBusObject
{
    Task WindowsAsync(string json);
    Task PointerAsync(string position);
    /// <summary>Answered once there is something to do, or with "" after a while; the script then asks again.</summary>
    Task<string> NextAsync(string nothing);
}

/// <summary>
/// KDE Plasma 6: a script loaded into KWin reports the windows, the virtual desktops and the pointer whenever they change,
/// and moves windows (KWin has no other interface for that). It is unloaded when the app quits, and stops by itself
/// when nobody answers it.
/// </summary>
public sealed class KWinManager : DesktopWindowManager, IKWinReports
{
    const string ScriptName = "mateengine";
    static readonly TimeSpan AnswerAfter = TimeSpan.FromSeconds(10); // (D-Bus calls time out after 25 s)

    public ObjectPath ObjectPath => new("/org/mateengine/KWin");

    readonly Connection _connection = new(Address.Session);
    readonly object _commandLock = new();
    readonly Dictionary<string, string> _commands = new(); // the last one about each window
    TaskCompletionSource<bool> _commandAdded = new(TaskCreationOptions.RunContinuationsAsynchronously);
    IKWinScripting _scripting;
    volatile bool _connected, _disposed;

    public KWinManager()
    {
        // (Unity API: here, on the main thread)
        var source = Resources.Load<TextAsset>("KWinScript").text;
        var path = Path.Combine(Application.temporaryCachePath, "kwin-script.js");
        WaylandLayerHost.CursorPositionFallback = () => PointerKnown ? GetMousePosition() : null;
        WaylandLayerHost.KeyboardWanted = wanted => Send("focus", wanted ? "keyboard" : "refocus");
        Task.Run(() => LoadScript(source, path));
    }

    async Task LoadScript(string source, string path)
    {
        try
        {
            var info = await _connection.ConnectAsync();
            await _connection.RegisterObjectAsync(this);
            File.WriteAllText(path, source.Replace("@SERVICE@", info.LocalName).Replace("@PID@", OwnPid.ToString()));
            _scripting = _connection.CreateProxy<IKWinScripting>("org.kde.KWin", "/Scripting");
            // one that a crash left behind
            await _scripting.unloadScriptAsync(ScriptName);
            int id = await _scripting.loadScriptAsync(path, ScriptName);
            if (id < 0) throw new Exception("KWin did not load the script");
            // (not /Scripting/Script<id>: ids are used again, that may be another script)
            await _scripting.startAsync();
            if (_disposed) await _scripting.unloadScriptAsync(ScriptName);
            await Task.Delay(3000);
            if (!_connected && !_disposed) Log("KWin's script doesn't answer (Plasma 6 is needed): she doesn't know about windows");
        }
        catch (Exception e)
        {
            Log($"no connection to KWin, she doesn't know about windows: {e.Message}");
        }
    }

    public override void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_scripting != null) Task.Run(() => _scripting.unloadScriptAsync(ScriptName)).Wait(1000);
        }
        catch (Exception e)
        {
            Log($"KWin's script was not unloaded: {e.Message}");
        }
        _connection.Dispose();
    }

    #region Called by the script

    Task IKWinReports.WindowsAsync(string json)
    {
        try
        {
            var state = JObject.Parse(json);
            var desktop = new Desktop { Workspace = (string)state["desktop"] ?? "", Active = (string)state["active"] ?? "" };
            desktop.Workspaces = state["desktops"]?.Select(d => (string)d).ToArray() ?? Array.Empty<string>();
            foreach (var screen in state["screens"])
                desktop.WorkAreas[(string)screen["name"]] = RectOf(screen["work"]);
            desktop.Windows = state["windows"].Select(w => new Window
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
            if (!_connected)
            {
                _connected = true;
                Log($"KWin's script answers: {desktop.Windows.Length} windows, {desktop.WorkAreas.Count} screens");
                Host?.SetInitialMonitor(RectOf(state["screen"]));
            }
            Publish(desktop);
        }
        catch (Exception e)
        {
            Log($"KWin's window list: {e}");
        }
        return Task.CompletedTask;
    }

    static RectInt RectOf(JToken r)
    {
        // (coordinates have fractions on scaled screens; the size must not change while a window moves)
        return new RectInt(Mathf.RoundToInt((float)r[0]), Mathf.RoundToInt((float)r[1]), Mathf.RoundToInt((float)r[2]), Mathf.RoundToInt((float)r[3]));
    }

    Task IKWinReports.PointerAsync(string position)
    {
        var comma = position.IndexOf(',');
        if (comma > 0 && int.TryParse(position[..comma], out int x) && int.TryParse(position[(comma + 1)..], out int y))
            SetPointer(new Vector2Int(x, y));
        return Task.CompletedTask;
    }

    async Task<string> IKWinReports.NextAsync(string nothing)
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

    public override bool CanMoveWindows => _connected;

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
