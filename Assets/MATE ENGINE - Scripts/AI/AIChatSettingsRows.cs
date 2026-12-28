using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Adds rows to the settings' AI section, under "Ollama model": the chat engine, the reactions' text source and the
/// reactions' model, and below them the field for Ollama's request parameters. The section is laid out by hand, so the
/// rows are copies of the Ollama model row and what is below them moves down to make room. The system prompt's title,
/// which the scene has at the top of the section, moves to its field.
/// </summary>
public static class AIChatSettingsRows
{
    static readonly string[] EngineIds = { ChatEngineSelector.Ask, ChatEngineSelector.LLMUnity, ChatEngineSelector.Ollama };
    static readonly List<string> EngineLabels = new() { "ASK", "LLMUNITY", "OLLAMA" };
    // the reactions: preset lines, or written by the chat's engine (AIReactions)
    const string Preset = "PRESET";
    const string SameAsChat = "CHAT MODEL";

    static TMP_Dropdown engineDropdown, reactionsDropdown, reactionModelDropdown;
    static readonly List<string> reactionModels = new();
    static InputField parametersField;
    static TMP_Text parametersHint;
    const string ParametersHint = "Sent with every request to Ollama, one per line";
    const string ParametersExample = "keep_alive = 30m\nnum_ctx = 8192";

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
        reactionsDropdown = AddRow(template, 2, step, "REACTIONS", new List<string> { Preset });
        reactionModelDropdown = AddRow(template, 3, step, "REACTION MODEL", new List<string> { SameAsChat });
        const int rows = 3;

        foreach (var rt in below)
            rt.anchoredPosition -= new Vector2(0f, rows * step);
        float added = rows * step + ArrangePrompt(section);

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
        SettingsMenuLayout.MakeRoom(section.parent, (added + extra) * SettingsMenuLayout.ScaleBetween(section, section.parent.parent));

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
        if (parametersField != null)
        {
            parametersField.onValueChanged.AddListener(text =>
            {
                SaveLoadHandler.Instance.data.ollamaParameters = text;
                ShowParametersHint();
            });
            parametersField.onEndEdit.AddListener(_ => SaveLoadHandler.Instance.SaveToDisk());
        }
        handler.OllamaModelsChanged += () => FillReactionModels(handler);
        FillReactionModels(handler);
        Refresh();
    }

    /// <summary>Shows the saved values (after loading or resetting the settings).</summary>
    public static void Refresh()
    {
        if (engineDropdown == null || SaveLoadHandler.Instance == null) return;
        var data = SaveLoadHandler.Instance.data;
        string engine = ChatEngineSelector.Current;
        int engineIndex = Mathf.Max(0, System.Array.IndexOf(EngineIds, engine));
        engineDropdown.SetValueWithoutNotify(engineIndex);
        // the chat's engine writes them too; while it asks for one, there are only the preset lines
        // (the choice stays saved, for when an engine is picked again)
        bool ask = engine == ChatEngineSelector.Ask;
        var labels = new List<string> { Preset };
        if (!ask) labels.Add(EngineLabels[engineIndex]);
        reactionsDropdown.ClearOptions();
        reactionsDropdown.AddOptions(labels);
        reactionsDropdown.SetValueWithoutNotify(data.llmReactions && !ask ? 1 : 0);
        reactionsDropdown.interactable = !ask;
        // (the built-in engine has one model)
        reactionModelDropdown.interactable = engine == ChatEngineSelector.Ollama;
        int model = string.IsNullOrEmpty(data.reactionModel) ? 0 : reactionModels.IndexOf(data.reactionModel) + 1;
        reactionModelDropdown.SetValueWithoutNotify(Mathf.Max(0, model));
        engineDropdown.RefreshShownValue();
        reactionsDropdown.RefreshShownValue();
        reactionModelDropdown.RefreshShownValue();
        if (parametersField != null) parametersField.SetTextWithoutNotify(data.ollamaParameters ?? "");
        ShowParametersHint();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void ProvideParameters() =>
        ollama.Ollama.UserParameters = () => SaveLoadHandler.Instance?.data?.ollamaParameters;

    /// <summary>The line under the parameters' title: what the field is for, or what is wrong with its text.</summary>
    static void ShowParametersHint()
    {
        if (parametersHint == null) return;
        ollama.Ollama.ParseParameters(SaveLoadHandler.Instance.data.ollamaParameters, out string error);
        parametersHint.text = error ?? ParametersHint;
        parametersHint.color = error != null ? new Color(1f, 0.55f, 0.5f) : hintColor;
    }

    static Color hintColor;

    /// <summary>
    /// Moves the system prompt's title and note from the top of the section to its field, the dropdown rows up into
    /// their place, and adds the Ollama parameters (title, hint, field) between the rows and the prompt. Returns how
    /// much further down the prompt field went.
    /// </summary>
    static float ArrangePrompt(RectTransform section)
    {
        var title = section.Find("Text") as RectTransform;
        var note = section.Find("Text (1)") as RectTransform;
        var field = section.Find("AiSystemPrompt") as RectTransform;
        var firstRow = section.Find("Context Length") as RectTransform;
        if (title == null || note == null || field == null || firstRow == null)
        {
            Debug.LogWarning("[AIChatSettingsRows] AI section not as expected; no Ollama parameters field");
            return 0f;
        }

        const float gap = 60f;
        float titleTop = SettingsMenuLayout.Top(title);
        // the title and its note, down to the first row
        float heading = titleTop - SettingsMenuLayout.Top(firstRow);
        float noteBelowTitle = titleTop - SettingsMenuLayout.Top(note);

        foreach (Transform child in section)
            if (child is RectTransform rt && child.GetComponent<TMP_Dropdown>() != null)
                rt.anchoredPosition += new Vector2(0f, heading);
        float y = float.MaxValue; // the lowest row's bottom
        foreach (Transform child in section)
            if (child is RectTransform rt && child.GetComponent<TMP_Dropdown>() != null)
                y = Mathf.Min(y, SettingsMenuLayout.Top(rt) - rt.rect.height * rt.localScale.y);

        // copies of the prompt's: title, a one-line hint, and a lower field
        y -= gap;
        var parametersTitle = SettingsMenuLayout.Copy(title.gameObject, section, "Ollama Parameters Title");
        parametersTitle.GetComponent<TMP_Text>().text = "OLLAMA PARAMETERS";
        SetTop((RectTransform)parametersTitle.transform, y);
        var hint = SettingsMenuLayout.Copy(note.gameObject, section, "Ollama Parameters Hint");
        parametersHint = hint.GetComponent<TMP_Text>();
        hintColor = parametersHint.color;
        parametersHint.margin = Vector4.zero; // (the note's makes room for three lines)
        SetTop((RectTransform)hint.transform, y - noteBelowTitle);
        y -= noteBelowTitle + 115f;

        var input = SettingsMenuLayout.Copy(field.gameObject, section, "Ollama Parameters");
        var inputRect = (RectTransform)input.transform;
        inputRect.sizeDelta = new Vector2(inputRect.sizeDelta.x, 96f);
        parametersField = input.GetComponent<InputField>();
        parametersField.onValueChanged = new InputField.OnChangeEvent();
        parametersField.onEndEdit = new InputField.EndEditEvent();
        if (parametersField.placeholder is Text placeholder) placeholder.text = ParametersExample;
        SetTop(inputRect, y);
        y -= inputRect.rect.height * inputRect.localScale.y + gap;

        SetTop(title, y);
        SetTop(note, y - noteBelowTitle);
        y -= heading;

        float down = SettingsMenuLayout.Top(field) - y;
        float fieldTop = SettingsMenuLayout.Top(field);
        foreach (Transform child in section)
            if (child is RectTransform rt && child != title && child != note && child != inputRect &&
                child != parametersTitle.transform && child != hint.transform &&
                child.GetComponent<TMP_Dropdown>() == null && SettingsMenuLayout.Top(rt) <= fieldTop + 1f)
                rt.anchoredPosition -= new Vector2(0f, down);
        return down;
    }

    static void SetTop(RectTransform rt, float top) =>
        rt.localPosition += new Vector3(0f, top - SettingsMenuLayout.Top(rt), 0f);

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
