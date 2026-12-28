using UnityEngine;

/// <summary>
/// Opens the chat with the engine picked in the settings (Settings > AI > Chat engine) instead of asking every time.
/// Added at runtime to the chat panel (the parent of ChooseEngine, ChatLLM and ChatOllama), which is closed then:
/// the children are switched while it is closed (not while Unity activates it) or right when the setting changes.
/// </summary>
public class ChatEngineSelector : MonoBehaviour
{
    public const string Ask = "ask";
    public const string LLMUnity = "llmunity";
    public const string Ollama = "ollama";

    static ChatEngineSelector instance;

    GameObject chooser, llmChat, ollamaChat;

    /// <summary>The engine from the settings: <see cref="Ask"/>, <see cref="LLMUnity"/> or <see cref="Ollama"/>.</summary>
    public static string Current => Normalize(SaveLoadHandler.Instance != null ? SaveLoadHandler.Instance.data.chatEngine : null);

    static string Normalize(string engine)
    {
        // (asked for every frame: nothing here may allocate)
        if (string.Equals(engine, Ollama, System.StringComparison.OrdinalIgnoreCase)) return Ollama;
        return string.Equals(engine, LLMUnity, System.StringComparison.OrdinalIgnoreCase) ? LLMUnity : Ask;
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
        {
            if (t.name != "ChooseEngine" || !t.gameObject.scene.IsValid() || t.parent == null) continue;
            var panel = t.parent;
            if (panel.Find("ChatLLM") == null || panel.Find("ChatOllama") == null) continue;
            var selector = panel.GetComponent<ChatEngineSelector>();
            if (selector == null) selector = panel.gameObject.AddComponent<ChatEngineSelector>();
            selector.Bind();
            instance = selector;
            if (Current != Ask) selector.Show(Current);
            return;
        }
        Debug.LogWarning("[ChatEngineSelector] chat panel not found; the chat will ask for the engine");
    }

    void Bind()
    {
        chooser = transform.Find("ChooseEngine")?.gameObject;
        llmChat = transform.Find("ChatLLM")?.gameObject;
        ollamaChat = transform.Find("ChatOllama")?.gameObject;
    }

    void OnDestroy()
    {
        if (instance == this) instance = null;
    }

    void Show(string engine)
    {
        if (chooser != null) chooser.SetActive(false);
        // turn the other one off first: both put their input field on this panel
        var on = engine == Ollama ? ollamaChat : llmChat;
        var off = engine == Ollama ? llmChat : ollamaChat;
        if (off != null && off.activeSelf) off.SetActive(false);
        if (on != null && !on.activeSelf) on.SetActive(true);
    }

    void ShowChooser()
    {
        if (llmChat != null) llmChat.SetActive(false);
        if (ollamaChat != null) ollamaChat.SetActive(false);
        if (chooser != null) chooser.SetActive(true);
    }

    /// <summary>
    /// Saves <paramref name="engine"/> as the chat engine and switches the chat to it. <see cref="Ask"/> keeps the
    /// chat in use (it asks on the next start); with <paramref name="showChoice"/> it shows the choice now.
    /// </summary>
    public static void SetEngine(string engine, bool showChoice)
    {
        engine = Normalize(engine?.Trim());
        if (SaveLoadHandler.Instance != null)
        {
            SaveLoadHandler.Instance.data.chatEngine = engine;
            SaveLoadHandler.Instance.SaveToDisk();
        }
        // (also from the chat's /engine; the reactions follow the engine)
        AIChatSettingsRows.Refresh();
        if (instance == null) return;
        if (engine != Ask) instance.Show(engine);
        else if (showChoice) instance.ShowChooser();
    }
}
