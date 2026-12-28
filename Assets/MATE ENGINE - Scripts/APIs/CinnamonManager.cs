using System.Threading.Tasks;
using Tmds.DBus;

[DBusInterface("org.Cinnamon")]
public interface ICinnamon : IDBusObject
{
    /// <summary>
    /// Runs JavaScript inside Cinnamon. (It returns whether that went well and the result: a Task with two values crashes
    /// the player in Tmds.DBus.)
    /// </summary>
    Task EvalAsync(string script);
}

/// <summary>Cinnamon's Wayland session: a script that runs inside Cinnamon (as its own tools do it).</summary>
public sealed class CinnamonManager : ScriptedWindowManager
{
    ICinnamon _cinnamon;

    protected override string Name => "Cinnamon";
    protected override string Needs => "Cinnamon 6";

    public CinnamonManager() => Start("CinnamonScript");

    protected override async Task Load(Connection connection, string script)
    {
        _cinnamon = connection.CreateProxy<ICinnamon>("org.Cinnamon", "/org/Cinnamon");
        await _cinnamon.EvalAsync(script); // (it stops one that a crash left behind)
    }

    protected override Task Unload() => _cinnamon.EvalAsync("global.mateengine && global.mateengine.stop()");
}
