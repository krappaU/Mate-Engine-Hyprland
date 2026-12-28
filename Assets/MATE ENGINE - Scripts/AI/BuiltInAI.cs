using System;
using System.Threading;
using System.Threading.Tasks;
using LLMUnity;
using LLMUnitySamples;
using UnityEngine;

/// <summary>
/// The built-in engine (LLMUnity) for the reactions (<see cref="AIReactions"/>). Its objects are in the chat panel and
/// start with it; a reaction may come before the chat was ever opened, so they are taken out of the panel and started
/// here then. Chat and reactions share its one slot (a second one would need as much memory for its context again), one
/// request at a time: a reaction doesn't start while the chat is busy, and gives way when the user writes.
/// </summary>
public static class BuiltInAI
{
    static ChatBot bot;
    static bool toldWhy;
    static CancellationTokenSource running;
    static Task<string> reply;

    static LLMCharacter Character
    {
        get
        {
            if (bot == null) bot = UnityEngine.Object.FindFirstObjectByType<ChatBot>(FindObjectsInactive.Include);
            return bot != null ? bot.llmCharacter : null;
        }
    }

    /// <summary>Whether a reaction can be asked for now. Starts the engine if it isn't running yet (main thread).</summary>
    public static bool Ready()
    {
        var character = Character;
        var llm = character != null ? character.llm : null;
        if (llm == null) return false;
        // (the server first: the character registers with it)
        Wake(llm);
        Wake(character);
        if (llm.failed && !toldWhy)
        {
            toldWhy = true;
            Debug.LogWarning($"[BuiltInAI] the built-in engine can't start (is its model there? {LLM.GetLLMManagerAssetRuntime(llm.model)}): " +
                             "only the preset reactions");
        }
        return llm.started && !llm.failed && !bot.Busy && !bot.WarmingUp;
    }

    static void Wake(MonoBehaviour component)
    {
        if (component.didAwake) return;
        component.transform.SetParent(null, false);
        component.gameObject.SetActive(true);
    }

    /// <summary>One reply, without the chat's history. null when it was cancelled or failed (main thread).</summary>
    public static async Task<string> Complete(string system, string user, float temperature, int maxTokens, CancellationToken token)
    {
        var character = Character;
        if (character == null) return null;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        running = cancel;
        try
        {
            reply = character.CompleteOnce(system, user, temperature, maxTokens, cancel.Token);
            return await reply;
        }
        finally
        {
            if (running == cancel) running = null;
        }
    }

    /// <summary>
    /// The user wrote something: a reaction being written makes room. Wait for it before asking for the reply: requests
    /// are cancelled by their slot, so a late one would hit the reply.
    /// </summary>
    public static async Task GiveWay()
    {
        running?.Cancel();
        try
        {
            if (reply != null) await reply;
        }
        catch { } // (the reaction's own business)
    }

    /// <summary>Something she said by herself: into the chat, like <see cref="ChatOllama.AddReaction"/>.</summary>
    public static void AddReaction(string text)
    {
        var character = Character;
        if (character == null || !character.didAwake || string.IsNullOrWhiteSpace(text)) return;
        // (a changed prompt starts the chat over: before the line, not with the user's answer to it)
        AIPrompt.ApplyTo(character);
        character.AddReaction(text);
        bot.ReactionAdded(text);
    }
}
