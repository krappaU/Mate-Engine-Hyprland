using System;
using System.IO;
using System.Threading.Tasks;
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

/// <summary>KDE Plasma 6: a script loaded into KWin (KWin has no other interface for its windows).</summary>
public sealed class KWinManager : ScriptedWindowManager
{
    const string ScriptName = "mateengine";

    readonly string _path = Path.Combine(Application.temporaryCachePath, "kwin-script.js");
    IKWinScripting _scripting;

    protected override string Name => "KWin";
    protected override string Needs => "Plasma 6";

    public KWinManager() => Start("KWinScript");

    protected override async Task Load(Connection connection, string script)
    {
        File.WriteAllText(_path, script);
        _scripting = connection.CreateProxy<IKWinScripting>("org.kde.KWin", "/Scripting");
        // one that a crash left behind
        await _scripting.unloadScriptAsync(ScriptName);
        int id = await _scripting.loadScriptAsync(_path, ScriptName);
        if (id < 0) throw new Exception("KWin did not load the script");
        // (not /Scripting/Script<id>: ids are used again, that may be another script)
        await _scripting.startAsync();
    }

    protected override Task Unload() => _scripting.unloadScriptAsync(ScriptName);
}
