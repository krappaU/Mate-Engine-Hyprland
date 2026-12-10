using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Adds rows to the settings' AI section, under "Ollama model": the chat engine, the reactions' text source and the
/// reactions' model. The section is laid out by hand, so the rows are copies of the Ollama model row and what is
/// below them moves down to make room.
/// </summary>
public static class AIChatSettingsRows
{
    static readonly string[] EngineIds = { ChatEngineSelector.Ask, ChatEngineSelector.LLMUnity, ChatEngineSelector.Ollama };
    static readonly List<string> EngineLabels = new() { "ASK", "LLMUNITY", "OLLAMA" };
    static readonly List<string> ReactionLabels = new() { "PRESET", "OLLAMA" };
    const string SameAsChat = "CHAT MODEL";

    static TMP_Dropdown engineDropdown, reactionsDropdown, reactionModelDropdown;
    static readonly List<string> reactionModels = new();

    public static void Install(SettingsHandlerDropdowns handler, TMP_Dropdown ollamaModelRow)
    {
        if (handler == null || ollamaModelRow == null || engineDropdown != null) return;
        var template = (RectTransform)ollamaModelRow.transform;
        var section = template.parent as RectTransform;
        if (section == null) return;

        // the rows' spacing: from the row above ("Context Length") when it is there
        float step = 238.7f;
        var above = section.Find("Context Length") as RectTransform;
        if (above != null && above.anchoredPosition.y > template.anchoredPosition.y)
            step = above.anchoredPosition.y - template.anchoredPosition.y;

        float templateY = template.localPosition.y;
        var below = new List<RectTransform>();
        foreach (Transform child in section)
            if (child != template && child is RectTransform rt && rt.localPosition.y < templateY)
                below.Add(rt);

        engineDropdown = AddRow(template, 1, step, "CHAT ENGINE", EngineLabels);
        reactionsDropdown = AddRow(template, 2, step, "REACTIONS", ReactionLabels);
        reactionModelDropdown = AddRow(template, 3, step, "REACTION MODEL", new List<string> { SameAsChat });
        const int rows = 3;

        foreach (var rt in below)
            rt.anchoredPosition -= new Vector2(0f, rows * step);

        // under "Delete chat history": the page with the reactions' timings and chances
        float extra = 0f;
        if (section.Find("Delete AI History") is RectTransform delete)
        {
            var button = SettingsMenuLayout.Copy(delete.gameObject, section, "Reaction Settings");
            foreach (var d in button.GetComponents<DeleteAIHistory>()) Object.DestroyImmediate(d);
            extra = delete.rect.height * delete.localScale.y * 1.25f;
            ((RectTransform)button.transform).anchoredPosition = delete.anchoredPosition - new Vector2(0f, extra);
            SettingsMenuLayout.SetLabel(button, "REACTION SETTINGS");
            button.GetComponent<Button>().onClick.AddListener(ReactionSettingsMenu.Open);
            for (Transform t = section; t != null; t = t.parent)
                if (t.name == "SettingsMenuCanvas") { ReactionSettingsMenu.Install(t); break; }
        }
        SettingsMenuLayout.MakeRoom(section.parent, (rows * step + extra) * SettingsMenuLayout.ScaleBetween(section, section.parent.parent));

        engineDropdown.onValueChanged.AddListener(i =>
        {
            if (i >= 0 && i < EngineIds.Length) ChatEngineSelector.SetEngine(EngineIds[i], false);
        });
        reactionsDropdown.onValueChanged.AddListener(i =>
        {
            SaveLoadHandler.Instance.data.llmReactions = i == 1;
            SaveLoadHandler.Instance.SaveToDisk();
        });
        reactionModelDropdown.onValueChanged.AddListener(i =>
        {
            SaveLoadHandler.Instance.data.reactionModel = i > 0 && i - 1 < reactionModels.Count ? reactionModels[i - 1] : "";
            SaveLoadHandler.Instance.SaveToDisk();
        });
        handler.OllamaModelsChanged += () => FillReactionModels(handler);
        FillReactionModels(handler);
        Refresh();
    }

    /// <summary>Shows the saved values (after loading or resetting the settings).</summary>
    public static void Refresh()
    {
        if (engineDropdown == null || SaveLoadHandler.Instance == null) return;
        var data = SaveLoadHandler.Instance.data;
        engineDropdown.SetValueWithoutNotify(Mathf.Max(0, System.Array.IndexOf(EngineIds, ChatEngineSelector.Current)));
        reactionsDropdown.SetValueWithoutNotify(data.llmReactions ? 1 : 0);
        int model = string.IsNullOrEmpty(data.reactionModel) ? 0 : reactionModels.IndexOf(data.reactionModel) + 1;
        reactionModelDropdown.SetValueWithoutNotify(Mathf.Max(0, model));
        engineDropdown.RefreshShownValue();
        reactionsDropdown.RefreshShownValue();
        reactionModelDropdown.RefreshShownValue();
    }

    static void FillReactionModels(SettingsHandlerDropdowns handler)
    {
        if (reactionModelDropdown == null) return;
        reactionModels.Clear();
        reactionModels.AddRange(handler.OllamaModels);
        string saved = SaveLoadHandler.Instance != null ? SaveLoadHandler.Instance.data.reactionModel : "";
        // keep a saved model that Ollama did not list (not running yet)
        if (!string.IsNullOrEmpty(saved) && !reactionModels.Contains(saved)) reactionModels.Add(saved);
        var labels = new List<string> { SameAsChat };
        labels.AddRange(reactionModels);
        reactionModelDropdown.ClearOptions();
        reactionModelDropdown.AddOptions(labels);
        Refresh();
    }

    static TMP_Dropdown AddRow(RectTransform template, int index, float step, string title, List<string> options)
    {
        var go = Object.Instantiate(template.gameObject, template.parent, false);
        go.name = title;
        var rt = (RectTransform)go.transform;
        rt.anchoredPosition = template.anchoredPosition - new Vector2(0f, index * step);
        rt.SetSiblingIndex(template.GetSiblingIndex() + index);

        var titleText = go.transform.Find("Title")?.GetComponent<TMP_Text>();
        if (titleText != null) titleText.text = title;

        var dropdown = go.GetComponent<TMP_Dropdown>();
        dropdown.onValueChanged = new TMP_Dropdown.DropdownEvent();
        dropdown.ClearOptions();
        dropdown.AddOptions(options);
        return dropdown;
    }
}
