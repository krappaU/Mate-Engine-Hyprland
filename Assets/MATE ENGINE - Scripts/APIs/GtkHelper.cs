using Gtk;

/// <summary>What GTK dialogs need: a parent (hidden: Unity's window can't be one under Wayland).</summary>
public class GtkHelper
{
    public static GtkHelper Instance;

    public Window DummyParent = new("");

    public static void Init()
    {
        if (Instance != null)
            return;
        Instance = new GtkHelper();
        Instance.DummyParent.SkipTaskbarHint = true;
        Instance.DummyParent.SkipPagerHint = true;
        Instance.DummyParent.Decorated = false;
    }

    /// <summary>Shows a warning and waits until it is closed.</summary>
    public static void ShowMessage(string title, string text)
    {
        UnityEngine.Debug.LogError($"{title} {text}");
        using var dialog = new MessageDialog(Instance?.DummyParent, DialogFlags.DestroyWithParent, MessageType.Warning, ButtonsType.Ok, false, "{0}", title);
        dialog.SecondaryText = text;
        dialog.Run();
        dialog.Hide();
        while (Application.EventsPending())
            Application.RunIteration();
    }
}
