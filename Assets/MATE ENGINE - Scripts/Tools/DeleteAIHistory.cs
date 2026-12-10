using System.Collections;
using System.IO;
using LLMUnity;
using LLMUnitySamples;
using UnityEngine;
using UnityEngine.UI;

public class DeleteAIHistory : MonoBehaviour
{
    [Header("UI Button to delete AI history")]
    public Button deleteButton;

    [Tooltip("Base filename for AI history. Default is 'ZomeAI'.")]
    public string fileName = "ZomeAI";

    [Tooltip("Longest wait (seconds) for a reply being generated to stop")]
    public float cancelTimeout = 5f;

    bool clearing;

    void Start()
    {
        if (deleteButton != null)
        {
            deleteButton.onClick.AddListener(DeleteHistoryFiles);
        }
        else
        {
            Debug.LogWarning("[DeleteAIHistory] Delete Button is not assigned.");
        }
    }

    // (a coroutine stops with its object)
    void OnDisable() => clearing = false;

    public void DeleteHistoryFiles()
    {
        if (!clearing) StartCoroutine(ClearHistory());
    }

    // The files alone are not the history: the loaded chat stays in the LLMCharacter (and on screen), and the
    // next reply saves all of it again. Stop a reply in progress, clear the chat and its messages, then the files.
    IEnumerator ClearHistory()
    {
        clearing = true;
        var bot = FindFirstObjectByType<ChatBot>(FindObjectsInactive.Include);
        LLMCharacter character = bot != null && bot.llmCharacter != null
            ? bot.llmCharacter
            : FindFirstObjectByType<LLMCharacter>(FindObjectsInactive.Include);

        if (bot != null && bot.Busy)
        {
            bot.CancelRequests();
            float start = Time.unscaledTime;
            while (bot.Busy && Time.unscaledTime - start < cancelTimeout) yield return null;
        }

        if (character != null) character.ClearChat();
        if (bot != null) bot.ClearBubbles();
        // the Ollama chat keeps its own copy of the history (in the same file)
        var ollamaChat = FindFirstObjectByType<ChatOllama>(FindObjectsInactive.Include);
        if (ollamaChat != null) ollamaChat.ClearDialogue();
        else ollama.Ollama.InitChat();
        DeleteFiles(fileName);
        clearing = false;
    }

    /// <summary>Deletes the saved chat history (shared by the LLMUnity and Ollama chats).</summary>
    public static void DeleteFiles(string fileName = "ZomeAI")
    {
        string jsonPath = Path.Combine(Application.persistentDataPath, fileName + ".json");
        string cachePath = Path.Combine(Application.persistentDataPath, fileName + ".cache");

        bool deletedSomething = false;

        if (File.Exists(jsonPath))
        {
            File.Delete(jsonPath);
            Debug.Log("[DeleteAIHistory] Deleted: " + jsonPath);
            deletedSomething = true;
        }

        if (File.Exists(cachePath))
        {
            File.Delete(cachePath);
            Debug.Log("[DeleteAIHistory] Deleted: " + cachePath);
            deletedSomething = true;
        }

        if (!deletedSomething)
        {
            Debug.Log("[DeleteAIHistory] Chat cleared; no AI history files at: " + jsonPath + " or " + cachePath);
        }
        else
        {
            Debug.Log("[DeleteAIHistory] Chat cleared");
        }
    }
}
