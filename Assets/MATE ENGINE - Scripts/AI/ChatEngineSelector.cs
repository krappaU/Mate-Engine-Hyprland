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
    public const string OpenAI = "openai";
    public const string LlamaSwap = "llamaswap";

    static ChatEngineSelector instance;

    GameObject chooser, llmChat, ollamaChat;

    /// <summary>
    /// The engine from the settings: <see cref="Ask"/>, <see cref="LLMUnity"/>, <see cref="Ollama"/>,
    /// <see cref="OpenAI"/> or <see cref="LlamaSwap"/>.
    /// </summary>
    public static string Current => Normalize(SaveLoadHandler.Instance != null ? SaveLoadHandler.Instance.data.chatEngine : null);

    public static bool IsRemote(string engine) => engine == Ollama || engine == OpenAI || engine == LlamaSwap;

    /// <summary>The saved name of an engine typed by the user ("llama-swap", "LLMUnity", ...), or <see cref="Ask"/>.</summary>
    public static string Normalize(string engine)
    {
        if (string.IsNullOrEmpty(engine)) return Ask;
        engine = engine.Trim();
        // (asked for every frame: no allocation unless it can be a name with punctuation)
        if (engine.IndexOf('-') >= 0 || engine.IndexOf('_') >= 0 || engine.IndexOf(' ') >= 0)
            engine = engine.Replace("-", "").Replace("_", "").Replace(" ", "");
        if (string.Equals(engine, Ollama, System.StringComparison.OrdinalIgnoreCase)) return Ollama;
        if (string.Equals(engine, OpenAI, System.StringComparison.OrdinalIgnoreCase)) return OpenAI;
        if (string.Equals(engine, LlamaSwap, System.StringComparison.OrdinalIgnoreCase)) return LlamaSwap;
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
        bool remote = IsRemote(engine);
        var on = remote ? ollamaChat : llmChat;
        var off = remote ? llmChat : ollamaChat;
        if (off != null && off.activeSelf) off.SetActive(false);
        if (on != null && !on.activeSelf) on.SetActive(true);
        // the remote chat serves Ollama, OpenAI and llama-swap: tell it when the engine changed
        if (remote && on != null) on.GetComponentInChildren<ChatOllama>(true)?.SyncEngine();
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
        if (engine == Ask && showChoice) RemoteAI.ForgetLast();
        // (also from the chat's /engine; the reactions follow the engine)
        AIChatSettingsRows.Refresh();
        if (instance == null) return;
        if (engine != Ask) instance.Show(engine);
        else if (showChoice) instance.ShowChooser();
    }
}
