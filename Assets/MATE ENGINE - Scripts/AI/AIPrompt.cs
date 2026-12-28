using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

/// <summary>
/// The AI's system prompt (the character she plays: the chat, with either engine, and the reactions), one per model
/// like the Animations page's choices (a model is its selectedModelPath, <see cref="AnimationPrefs.ModelKey"/>), kept
/// in the settings. A model without a prompt of its own uses the shared one in ZomeAI_prompt.txt: a general template
/// with her name filled in, unless the user wrote another; editing the prompt gives the current model its own.
/// </summary>
public static class AIPrompt
{
    /// <summary>In a prompt: the current avatar's name.</summary>
    public const string NameMark = "{name}";

    // Short on purpose (small models lose the thread), and nothing in it that is wrong for somebody else's avatar.
    const string Template =
        "Who you are:\n" +
        "- Name: {name}\n" +
        "- Age: adult\n" +
        "- Home: the user's desktop, where you sit on windows and watch what happens\n" +
        "- Personality: friendly, curious, a little playful\n" +
        "- Likes: chatting, music, games, naps\n" +
        "- Dislikes: being ignored, boring days\n" +
        "\n" +
        "If {name} is a character you know, be that character: their personality, their way of talking, their world. " +
        "That goes before the personality, likes and dislikes above. Ignore parts of the name that belong to a file, like a version.\n" +
        "\n" +
        "How you talk:\n" +
        "- Casual and warm, like a friend. No lists, no headings.\n" +
        "- One to three short sentences. Longer only when the user asks for it.\n" +
        "- In the language the user writes in.\n" +
        "\n" +
        "How you behave:\n" +
        "- Stay in character. You have moods and opinions of your own.\n" +
        "- Take an interest in the user, and remember what they told you.\n" +
        "- Help when you are asked, but don't offer it all the time.\n" +
        "- When you don't know something, say so.\n";

    // the default there was before: a character called Zome, for every avatar (the scene's chat character still has it)
    const string FormerDefault = "E734B14DF395B051D9623B9DFFCE9B57";

    public static string SharedPath => Path.Combine(Application.persistentDataPath, "ZomeAI_prompt.txt");

    static SaveLoadHandler.ModelPrompt Mine()
    {
        var prompts = SaveLoadHandler.Instance?.data?.modelPrompts;
        if (prompts == null) return null;
        string key = AnimationPrefs.ModelKey;
        return prompts.Find(m => m.model == key);
    }

    /// <summary>The current model's prompt, as the AI gets it: its own, or the shared one.</summary>
    public static string Current => Fill(Mine()?.prompt ?? ReadShared() ?? Template);

    /// <summary>The current model's prompt to edit: its own as it was written, or the shared one with her name filled in.</summary>
    public static string Editable => Mine()?.prompt ?? Fill(ReadShared() ?? Template);

    static string Fill(string prompt) => prompt.Contains(NameMark) ? prompt.Replace(NameMark, AvatarName()) : prompt;

    static string AvatarName()
    {
        // (names are often file names: "Some_Avatar_VRM")
        string name = AvatarLibraryMenu.NameOf(SaveLoadHandler.Instance?.data?.selectedModelPath) ?? "";
        name = Regex.Replace(name.Replace('_', ' '), @"\.(vrm|pmx|me)$|\b(vrm|pmx)\b", " ", RegexOptions.IgnoreCase);
        name = Regex.Replace(name, @"\s+", " ").Trim();
        return Regex.IsMatch(name, @"\p{L}") ? name : "Mate"; // (Workshop files are called by a number)
    }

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

    /// <summary>Writes the shared prompt if there is none yet, or still the former default, which nobody edited.</summary>
    public static void EnsureShared()
    {
        try
        {
            if (File.Exists(SharedPath) &&
                IO.Hash(Regex.Replace(File.ReadAllText(SharedPath), @"\s+", " ").Trim()) != FormerDefault) return;
            Directory.CreateDirectory(Path.GetDirectoryName(SharedPath));
            File.WriteAllText(SharedPath, Template);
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
            if (prompt == Editable) return; // (nothing of its own yet)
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
