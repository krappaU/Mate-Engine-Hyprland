using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Adds rows to the settings' AI section, under the model row: the chat engine, the reactions' text source and the
/// reactions' model, and below them the OpenAI-compatible endpoint and API key (OpenAI, llama-swap) and the active
/// engine's request parameters. The section is laid out by hand, so the rows are copies of the model row and what is
/// below them moves down to make room. The system prompt's title, which the scene has at the top of the section, moves
/// to its field.
/// </summary>
public static class AIChatSettingsRows
{
    static readonly string[] EngineIds =
    {
        ChatEngineSelector.Ask, ChatEngineSelector.LLMUnity, ChatEngineSelector.Ollama,
        ChatEngineSelector.OpenAI, ChatEngineSelector.LlamaSwap
    };
    static readonly List<string> EngineLabels = new() { "ASK", "LLMUNITY", "OLLAMA", "OPENAI", "LLAMA-SWAP" };
    // the reactions: preset lines, or written by the chat's engine (AIReactions)
    const string Preset = "PRESET";
    const string SameAsChat = "CHAT MODEL";

    static TMP_Dropdown engineDropdown, reactionsDropdown, reactionModelDropdown;
    static TMP_Text modelTitle;
    static readonly List<string> reactionModels = new();
    static SettingsHandlerDropdowns dropdowns;
    static string fieldsEngine = ChatEngineSelector.Ollama;
    static InputField baseUrlField, apiKeyField, parametersField;
    static TMP_Text baseUrlHint, apiKeyHint, parametersTitle, parametersHint;
    static Color hintColor;

    public static void Install(SettingsHandlerDropdowns handler, TMP_Dropdown ollamaModelRow)
    {
        if (handler == null || ollamaModelRow == null || engineDropdown != null) return;
        dropdowns = handler;
        modelTitle = ollamaModelRow.transform.Find("Title")?.GetComponent<TMP_Text>();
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
            string engine = ChatEngineSelector.Current;
            if (!RemoteAI.IsRemote(engine)) return;
            string model = i > 0 && i - 1 < reactionModels.Count ? reactionModels[i - 1] : "";
            RemoteAI.SetReactionModel(engine, model);
            SaveLoadHandler.Instance.SaveToDisk();
        });
        if (baseUrlField != null)
        {
            // (only once it is complete: a reaction meanwhile would send the key to half an address)
            baseUrlField.onEndEdit.AddListener(text =>
            {
                if (!RemoteAI.IsOpenAICompatible(fieldsEngine)) return;
                RemoteAI.SetBaseUrl(fieldsEngine, text);
                SaveLoadHandler.Instance.SaveToDisk();
                if (dropdowns != null) _ = dropdowns.RefreshModels();
                ChatOllama.EndpointChanged();
            });
        }
        if (apiKeyField != null)
        {
            apiKeyField.onValueChanged.AddListener(text =>
            {
                if (!RemoteAI.IsOpenAICompatible(fieldsEngine)) return;
                RemoteAI.SetApiKey(fieldsEngine, text);
            });
            apiKeyField.onEndEdit.AddListener(text =>
            {
                if (!RemoteAI.IsOpenAICompatible(fieldsEngine)) return;
                SaveLoadHandler.Instance.SaveToDisk();
                if (dropdowns != null) _ = dropdowns.RefreshModels();
                ChatOllama.EndpointChanged();
            });
        }
        if (parametersField != null)
        {
            parametersField.onValueChanged.AddListener(text =>
            {
                RemoteAI.SetParameters(fieldsEngine, text);
                ShowParametersHint();
            });
            parametersField.onEndEdit.AddListener(_ => SaveLoadHandler.Instance.SaveToDisk());
        }
        handler.ModelsChanged += () => FillReactionModels(handler);
        FillReactionModels(handler);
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

        RefreshReactionModelsDropdown();
        bool remote = RemoteAI.IsRemote(engine);
        reactionModelDropdown.interactable = remote;
        string savedReaction = remote ? RemoteAI.GetReactionModel(engine) : "";
        int model = string.IsNullOrEmpty(savedReaction) ? 0 : reactionModels.IndexOf(savedReaction) + 1;
        reactionModelDropdown.SetValueWithoutNotify(Mathf.Max(0, model));
        engineDropdown.RefreshShownValue();
        reactionsDropdown.RefreshShownValue();
        reactionModelDropdown.RefreshShownValue();

        string active = RemoteAI.ActiveEngine;
        fieldsEngine = active;
        bool compatible = RemoteAI.IsOpenAICompatible(active);
        if (modelTitle != null)
            modelTitle.text = active == ChatEngineSelector.OpenAI ? "OPENAI MODEL" :
                active == ChatEngineSelector.LlamaSwap ? "LLAMA-SWAP MODEL" : "OLLAMA MODEL";

        if (baseUrlField != null)
        {
            string saved = active == ChatEngineSelector.OpenAI ? data.openAiBaseUrl :
                active == ChatEngineSelector.LlamaSwap ? data.llamaSwapBaseUrl : "";
            baseUrlField.lineType = InputField.LineType.SingleLine;
            baseUrlField.contentType = InputField.ContentType.Standard;
            baseUrlField.interactable = compatible;
            baseUrlField.SetTextWithoutNotify(saved ?? "");
            if (baseUrlField.placeholder is Text placeholder)
                placeholder.text = compatible ? RemoteAI.DefaultBaseUrl(active) : "";
        }
        if (apiKeyField != null)
        {
            string saved = active == ChatEngineSelector.OpenAI ? data.openAiApiKey :
                active == ChatEngineSelector.LlamaSwap ? data.llamaSwapApiKey : "";
            apiKeyField.lineType = InputField.LineType.SingleLine;
            apiKeyField.contentType = compatible ? InputField.ContentType.Password : InputField.ContentType.Standard;
            apiKeyField.interactable = compatible;
            apiKeyField.SetTextWithoutNotify(saved ?? "");
            if (apiKeyField.placeholder is Text placeholder)
                placeholder.text = active == ChatEngineSelector.OpenAI ? "sk-..." : compatible ? "(optional)" : "";
        }
        if (apiKeyHint != null)
            apiKeyHint.text = !compatible ? "Used by OpenAI and llama-swap." :
                active == ChatEngineSelector.OpenAI ? "Stored in settings.json. The chat and reactions go to OpenAI." :
                "Sent as a Bearer token if llama-swap needs one; may be left empty.";
        ShowBaseUrlHint();

        if (parametersTitle != null) parametersTitle.text = RemoteAI.ParametersTitle(active);
        if (parametersField != null)
        {
            if (parametersField.placeholder is Text placeholder) placeholder.text = RemoteAI.ParametersExample(active);
            parametersField.SetTextWithoutNotify(RemoteAI.GetParameters(active) ?? "");
            ShowParametersHint();
        }
        dropdowns?.RefreshModelsIfEngineChanged();
    }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void ProvideParameters() =>
        ollama.Ollama.UserParameters = () => SaveLoadHandler.Instance?.data?.ollamaParameters;

    /// <summary>The line under the base URL's title.</summary>
    static void ShowBaseUrlHint()
    {
        if (baseUrlHint == null) return;
        bool compatible = RemoteAI.IsOpenAICompatible(fieldsEngine);
        baseUrlHint.text = compatible
            ? $"Empty: {RemoteAI.DefaultBaseUrl(fieldsEngine)}"
            : "Used by OpenAI and llama-swap. Ollama uses OLLAMA_HOST.";
        baseUrlHint.color = hintColor;
    }

    /// <summary>The line under the parameters' title: what the field is for, or what is wrong with its text.</summary>
    static void ShowParametersHint()
    {
        if (parametersHint == null) return;
        string error = RemoteAI.ParameterError(fieldsEngine, RemoteAI.GetParameters(fieldsEngine));
        parametersHint.text = error ?? RemoteAI.ParametersHint(fieldsEngine);
        parametersHint.color = error != null ? new Color(1f, 0.55f, 0.5f) : hintColor;
    }

    /// <summary>
    /// Moves the system prompt's title and note from the top of the section to its field, the dropdown rows up into
    /// their place, and adds the endpoint, API key and request parameter fields between the rows and the prompt.
    /// Returns how much further down the prompt field went.
    /// </summary>
    static float ArrangePrompt(RectTransform section)
    {
        var title = section.Find("Text") as RectTransform;
        var note = section.Find("Text (1)") as RectTransform;
        var field = section.Find("AiSystemPrompt") as RectTransform;
        var firstRow = section.Find("Context Length") as RectTransform;
        if (title == null || note == null || field == null || firstRow == null)
        {
            Debug.LogWarning("[AIChatSettingsRows] AI section not as expected; no parameter fields");
            return 0f;
        }

        const float gap = 60f;
        float titleTop = SettingsMenuLayout.Top(title);
        // the title and its note, down to the first row
        float heading = titleTop - SettingsMenuLayout.Top(firstRow);
        float noteBelowTitle = titleTop - SettingsMenuLayout.Top(note);
        hintColor = note.GetComponent<TMP_Text>().color;
        var added = new List<RectTransform>();

        foreach (Transform child in section)
            if (child is RectTransform rt && child.GetComponent<TMP_Dropdown>() != null)
                rt.anchoredPosition += new Vector2(0f, heading);
        float y = float.MaxValue; // the lowest row's bottom
        foreach (Transform child in section)
            if (child is RectTransform rt && rt.GetComponent<TMP_Dropdown>() != null)
                y = Mathf.Min(y, SettingsMenuLayout.Top(rt) - rt.rect.height * rt.localScale.y);

        // copies of the prompt's: title, a one-line hint, and a field
        AddField(section, title, note, field, noteBelowTitle, gap, ref y, "API Base URL",
            "API BASE URL", "", "https://api.openai.com/v1", 60f, out baseUrlHint, out baseUrlField, added);
        baseUrlField.lineType = InputField.LineType.SingleLine;
        baseUrlField.contentType = InputField.ContentType.Standard;

        AddField(section, title, note, field, noteBelowTitle, gap, ref y, "API Key",
            "API KEY", "", "sk-...", 60f, out apiKeyHint, out apiKeyField, added);
        apiKeyField.lineType = InputField.LineType.SingleLine;
        apiKeyField.contentType = InputField.ContentType.Password;

        AddField(section, title, note, field, noteBelowTitle, gap, ref y, "Ollama Parameters",
            "OLLAMA PARAMETERS", "Sent with every request, one per line", "temperature = 0.7\nmax_tokens = 512",
            96f, out parametersHint, out parametersField, added);
        parametersTitle = section.Find("Ollama Parameters Title")?.GetComponent<TMP_Text>();

        SetTop(title, y);
        SetTop(note, y - noteBelowTitle);
        y -= heading;

        float down = SettingsMenuLayout.Top(field) - y;
        float fieldTop = SettingsMenuLayout.Top(field);
        foreach (Transform child in section)
            if (child is RectTransform rt && !added.Contains(rt) && child != title && child != note &&
                rt.GetComponent<TMP_Dropdown>() == null && SettingsMenuLayout.Top(rt) <= fieldTop + 1f)
                rt.anchoredPosition -= new Vector2(0f, down);
        return down;
    }

    static RectTransform AddField(RectTransform section, RectTransform titleTemplate, RectTransform noteTemplate,
        RectTransform fieldTemplate, float noteBelowTitle, float gap, ref float y, string name, string label, string hint,
        string placeholder, float height, out TMP_Text hintText, out InputField inputField, List<RectTransform> added)
    {
        y -= gap;
        var titleGo = SettingsMenuLayout.Copy(titleTemplate.gameObject, section, name + " Title");
        var titleRect = (RectTransform)titleGo.transform;
        titleGo.GetComponent<TMP_Text>().text = label;
        SetTop(titleRect, y);
        added.Add(titleRect);

        var hintGo = SettingsMenuLayout.Copy(noteTemplate.gameObject, section, name + " Hint");
        var hintRect = (RectTransform)hintGo.transform;
        hintText = hintGo.GetComponent<TMP_Text>();
        hintText.text = hint;
        hintText.margin = Vector4.zero; // (the note's makes room for three lines)
        SetTop(hintRect, y - noteBelowTitle);
        added.Add(hintRect);
        y -= noteBelowTitle + 115f;

        var inputGo = SettingsMenuLayout.Copy(fieldTemplate.gameObject, section, name);
        var inputRect = (RectTransform)inputGo.transform;
        inputRect.sizeDelta = new Vector2(inputRect.sizeDelta.x, height);
        inputField = inputGo.GetComponent<InputField>();
        inputField.onValueChanged = new InputField.OnChangeEvent();
        inputField.onEndEdit = new InputField.EndEditEvent();
        if (inputField.placeholder is Text placeholderText) placeholderText.text = placeholder;
        SetTop(inputRect, y);
        added.Add(inputRect);
        y -= inputRect.rect.height * inputRect.localScale.y + gap;
        return inputRect;
    }

    static void SetTop(RectTransform rt, float top) =>
        rt.localPosition += new Vector3(0f, top - SettingsMenuLayout.Top(rt), 0f);

    static void FillReactionModels(SettingsHandlerDropdowns handler)
    {
        dropdowns = handler;
        Refresh();
    }

    static void RefreshReactionModelsDropdown()
    {
        if (reactionModelDropdown == null) return;
        reactionModels.Clear();
        string engine = ChatEngineSelector.Current;
        if (RemoteAI.IsRemote(engine))
        {
            if (dropdowns != null && dropdowns.OllamaModels != null)
                reactionModels.AddRange(dropdowns.OllamaModels);
            string saved = SaveLoadHandler.Instance != null ? RemoteAI.GetReactionModel(engine) : "";
            // keep a saved model that the server did not list (not running yet)
            if (!string.IsNullOrEmpty(saved) && !reactionModels.Contains(saved)) reactionModels.Add(saved);
        }
        var labels = new List<string> { SameAsChat };
        labels.AddRange(reactionModels);
        reactionModelDropdown.ClearOptions();
        reactionModelDropdown.AddOptions(labels);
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
