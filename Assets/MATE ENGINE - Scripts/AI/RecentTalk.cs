using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// What was said in the chat lately (with either engine), for the reactions (<see cref="OllamaReactions"/>): she
/// can come back to it. The other way round, reactions go into the Ollama chat (<see cref="ChatOllama.AddReaction"/>).
/// </summary>
public static class RecentTalk
{
    const int MaxExchanges = 3;
    const int MaxLength = 240;
    static readonly TimeSpan Recent = TimeSpan.FromMinutes(30);

    static readonly List<(DateTime at, string prompt, string user, string reply)> exchanges = new();
    static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    public static void AddExchange(string user, string reply)
    {
        if (string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(reply)) return;
        exchanges.Add((DateTime.UtcNow, AIPrompt.Current, Short(user), Short(reply)));
        if (exchanges.Count > MaxExchanges) exchanges.RemoveAt(0);
    }

    /// <summary>The last exchange was taken back (undo, retry).</summary>
    public static void RemoveLast()
    {
        if (exchanges.Count > 0) exchanges.RemoveAt(exchanges.Count - 1);
    }

    public static void Clear() => exchanges.Clear();

    /// <summary>For a reaction's prompt, or null. What was said with another system prompt is left out: that was somebody else.</summary>
    public static string Describe()
    {
        string prompt = AIPrompt.Current;
        var text = new StringBuilder();
        foreach (var e in exchanges)
            if (DateTime.UtcNow - e.at < Recent && e.prompt == prompt)
                text.Append("User: ").Append(e.user).Append("\nYou: ").Append(e.reply).Append('\n');
        return text.Length == 0 ? null : "You and the user chatted a while ago (mention it if it fits, don't answer it again):\n" + text;
    }

    static string Short(string text)
    {
        text = Spaces.Replace(text, " ").Trim();
        return text.Length > MaxLength ? text.Substring(0, MaxLength - 3) + "..." : text;
    }
}
