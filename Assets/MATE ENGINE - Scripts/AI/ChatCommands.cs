using System;
using System.Linq;
using System.Threading.Tasks;

/// <summary>What the chat commands and the chat toolbar need from a chat (LLMUnity's ChatBot, ChatOllama).</summary>
public interface IChatBackend
{
    /// <summary>"LLMUnity" or "Ollama"</summary>
    string EngineName { get; }
    /// <summary>A reply is being generated.</summary>
    bool Busy { get; }
    /// <summary>Stops the reply being generated (what arrived of it stays).</summary>
    void StopReply();
    /// <summary>Generates the last reply again. Returns false when there is nothing to retry.</summary>
    bool RetryLast();
    /// <summary>Removes the last message and its reply. Returns false when there is nothing to remove.</summary>
    bool UndoLast();
    /// <summary>Starts a new dialogue: clears the chat and its saved history.</summary>
    void ClearDialogue();
    /// <summary>Shows a note in the chat (not part of the dialogue).</summary>
    void ShowNotice(string text);
    /// <summary>Handles a command only this engine has; returns false for unknown ones.</summary>
    bool HandleEngineCommand(string command, string argument);
}

/// <summary>Slash commands typed in the chat input.</summary>
public static class ChatCommands
{
    public const string Help =
        "Commands:\n" +
        "/clear  start a new dialogue (deletes the history)\n" +
        "/retry  generate the last reply again\n" +
        "/undo  remove your last message and its reply\n" +
        "/stop  stop the reply (or press Esc)\n" +
        "/engine [ollama|llmunity|ask]  switch the chat engine\n" +
        "/model [name]  show or pick the Ollama model\n" +
        "Shift+Enter: new line";

    /// <summary>
    /// Runs <paramref name="text"/> if it is a command. Returns false for normal messages (and "//text", sent as
    /// "/text").
    /// </summary>
    public static bool TryHandle(string text, IChatBackend chat)
    {
        if (string.IsNullOrEmpty(text)) return false;
        text = text.Trim();
        if (!text.StartsWith("/") || text.StartsWith("//") || text.Length < 2 || !char.IsLetter(text[1])) return false;

        int space = text.IndexOfAny(new[] { ' ', '\t', '\n' });
        string command = (space < 0 ? text.Substring(1) : text.Substring(1, space - 1)).ToLowerInvariant();
        string argument = space < 0 ? "" : text.Substring(space + 1).Trim();

        switch (command)
        {
            case "help":
            case "?":
                chat.ShowNotice(Help);
                return true;
            case "clear":
            case "new":
            case "reset":
            case "restart":
                chat.ClearDialogue();
                return true;
            case "retry":
            case "regen":
            case "regenerate":
                if (chat.Busy) chat.ShowNotice("Wait for the reply, or /stop it first.");
                else if (!chat.RetryLast()) chat.ShowNotice("Nothing to retry yet.");
                return true;
            case "undo":
                if (chat.Busy) chat.ShowNotice("Wait for the reply, or /stop it first.");
                else if (!chat.UndoLast()) chat.ShowNotice("Nothing to undo.");
                return true;
            case "stop":
            case "cancel":
                if (chat.Busy) chat.StopReply();
                return true;
            case "engine":
            case "backend":
                SwitchEngine(argument, chat);
                return true;
        }
        if (chat.HandleEngineCommand(command, argument))
            return true;
        if (command == "model")
        {
            chat.ShowNotice("/model is for the Ollama chat. Switch with /engine ollama.");
            return true;
        }
        chat.ShowNotice($"Unknown command /{command}. Type /help for the list (start with // to send a message that begins with /).");
        return true;
    }

    /// <summary>A message starting with "//" is sent with one "/".</summary>
    public static string Unescape(string text) => text != null && text.TrimStart().StartsWith("//") ? text.TrimStart().Substring(1) : text;

    static void SwitchEngine(string argument, IChatBackend chat)
    {
        string engine = argument.ToLowerInvariant();
        if (engine == "")
        {
            chat.ShowNotice($"This chat runs on {chat.EngineName}. Use /engine ollama, /engine llmunity or /engine ask " +
                            "(ask shows the choice when the chat opens). The default is in Settings > AI > Chat engine.");
            return;
        }
        if (engine != ChatEngineSelector.Ollama && engine != ChatEngineSelector.LLMUnity && engine != ChatEngineSelector.Ask)
        {
            chat.ShowNotice("Engines: ollama, llmunity, ask.");
            return;
        }
        if (chat.Busy) chat.StopReply();
        if (engine != ChatEngineSelector.Ask)
            chat.ShowNotice($"Chat engine: {(engine == ChatEngineSelector.Ollama ? "Ollama" : "LLMUnity")} (saved)");
        ChatEngineSelector.SetEngine(engine, true);
    }

    /// <summary>Lists Ollama's models for /model.</summary>
    public static async Task<string> DescribeOllamaModels(string current)
    {
        var models = await ollama.Ollama.List();
        if (models == null)
            return ollama.Ollama.LastError ?? "Can't list Ollama's models.";
        if (models.Length == 0)
            return "Ollama has no models yet: run `ollama pull <model>`.";
        return $"Model: {(string.IsNullOrEmpty(current) ? "(none)" : current)}\nInstalled: " +
               string.Join(", ", models.Select(m => m.name)) + "\nPick one with /model <name>.";
    }

    /// <summary>The installed model <paramref name="name"/> means ("bella" for "bella-bartender:latest"), or null.</summary>
    public static async Task<string> ResolveOllamaModel(string name)
    {
        var models = await ollama.Ollama.List();
        if (models == null || string.IsNullOrEmpty(name)) return null;
        string exact = models.FirstOrDefault(m => string.Equals(m.name, name, StringComparison.OrdinalIgnoreCase))?.name
                       ?? models.FirstOrDefault(m => string.Equals(m.name, name + ":latest", StringComparison.OrdinalIgnoreCase))?.name;
        if (exact != null) return exact;
        var starts = models.Where(m => m.name.StartsWith(name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return starts.Length == 1 ? starts[0].name : null;
    }
}
