using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

/// <summary>
/// The AI's system prompt (the character she plays: the chat, with either engine, and the reactions), one per model
/// like the Animations page's choices (a model is its selectedModelPath, <see cref="AnimationPrefs.ModelKey"/>), kept
/// in the settings. A model without a prompt of its own starts from the shared one in ZomeAI_prompt.txt, the one
/// prompt there was before; editing the prompt gives the current model its own.
/// </summary>
public static class AIPrompt
{
    public static string SharedPath => Path.Combine(Application.persistentDataPath, "ZomeAI_prompt.txt");

    static SaveLoadHandler.ModelPrompt Mine()
    {
        var prompts = SaveLoadHandler.Instance?.data?.modelPrompts;
        if (prompts == null) return null;
        string key = AnimationPrefs.ModelKey;
        return prompts.Find(m => m.model == key);
    }

    /// <summary>The current model's prompt: its own, or the shared one (null: neither).</summary>
    public static string Current => Mine()?.prompt ?? ReadShared();

    public static string ReadShared()
    {
        try
        {
            return File.Exists(SharedPath) ? File.ReadAllText(SharedPath) : null;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AIPrompt] cannot read {SharedPath}: {e.Message}");
            return null;
        }
    }

    /// <summary>Writes the shared prompt if there is none yet (the first time, from the chat character's default).</summary>
    public static void EnsureShared(string text)
    {
        try
        {
            if (File.Exists(SharedPath)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(SharedPath));
            File.WriteAllText(SharedPath, text ?? "");
        }
        catch (Exception e) { Debug.LogError($"[AIPrompt] cannot write {SharedPath}: {e}"); }
    }

    /// <summary>
    /// Sets the current model's prompt; written to disk when <paramref name="persist"/> (typing sets it at every key,
    /// and saves when done).
    /// </summary>
    public static void Set(string prompt, bool persist)
    {
        var handler = SaveLoadHandler.Instance;
        if (handler?.data == null) return;
        handler.data.modelPrompts ??= new List<SaveLoadHandler.ModelPrompt>();
        var mine = Mine();
        if (mine == null)
        {
            if (prompt == ReadShared()) return; // (nothing of its own yet)
            mine = new SaveLoadHandler.ModelPrompt { model = AnimationPrefs.ModelKey };
            handler.data.modelPrompts.Add(mine);
        }
        mine.prompt = prompt ?? "";
        if (persist) handler.SaveToDisk();
    }

    /// <summary>The LLMUnity chat character gets the current model's prompt (and a new chat, if it changed).</summary>
    public static void ApplyTo(LLMUnity.LLMCharacter character)
    {
        if (character == null) return;
        string prompt = Current;
        if (prompt != null && character.prompt != prompt) character.SetPrompt(prompt, true);
    }
}
