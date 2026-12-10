using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Settings > AI > Reaction settings: a page like the lighting page (a copy of it), with the reactions' timings and
/// chances (SaveLoadHandler.SettingsData.reaction*), read by AvatarRandomMessages and OllamaReactions.
/// </summary>
public static class ReactionSettingsMenu
{
    static GameObject page, mainMenu, footer;
    static readonly List<Action> refreshers = new();

    public static bool Installed => page != null;

    /// <summary>Builds the page from the settings canvas (the parent of "Main Menu" and "Color Menu").</summary>
    public static void Install(Transform canvas)
    {
        if (page != null || canvas == null) return;
        var colorMenu = canvas.Find("Color Menu");
        mainMenu = canvas.Find("Main Menu")?.gameObject;
        // the main menu's buttons (Models, VRM/ME, Reset) are under this page's: they would show between them
        footer = canvas.Find("OuterMenu/FooterToggles")?.gameObject;
        var general = SettingsMenuLayout.FindDeep(mainMenu != null ? mainMenu.transform : null, "= GENERAL");
        var toggleTemplate = general?.Find("Discord RPC")?.gameObject;
        var sliderTemplate = general?.Find("FPSLimit")?.gameObject;
        var tipStyle = toggleTemplate != null ? toggleTemplate.GetComponent<UiTooltip>() : null;
        if (colorMenu == null || mainMenu == null || toggleTemplate == null || sliderTemplate == null)
        {
            Debug.LogWarning("[ReactionSettingsMenu] settings layout not as expected; no reaction settings page");
            return;
        }

        // the lighting page is inactive: its copy too, so nothing in it has started yet
        page = UnityEngine.Object.Instantiate(colorMenu.gameObject, canvas, false);
        page.name = "Reaction Settings";
        page.SetActive(false);

        var content = page.transform.Find("Viewport/Content") as RectTransform;
        var section = content != null ? content.Find("Color Section 1") : null;
        var container = section != null ? section.Find("Color Menu") : null;
        var subtitleTemplate = content != null ? content.Find("Color Section 2/Color Menu/TitleText")?.gameObject : null;
        var title = container != null ? container.Find("TitleText")?.gameObject : null;
        if (container == null || title == null || subtitleTemplate == null)
        {
            Debug.LogWarning("[ReactionSettingsMenu] lighting page layout not as expected");
            UnityEngine.Object.Destroy(page);
            page = null;
            return;
        }
        subtitleTemplate.transform.SetParent(page.transform, false);
        subtitleTemplate.SetActive(false);
        foreach (Transform child in content)
            if (child != section) UnityEngine.Object.DestroyImmediate(child.gameObject);
        var old = new List<GameObject>();
        foreach (Transform child in container)
            if (child.gameObject != title) old.Add(child.gameObject);
        foreach (var go in old) UnityEngine.Object.DestroyImmediate(go);
        StripLocalization(title);
        title.GetComponent<TMP_Text>().text = "REACTIONS";

        SetUpButtons(page.transform.Find("Back"));
        // kept on the monitor like the lighting page it is a copy of
        SettingsMenuPosition.Track((RectTransform)page.transform);
        Build(container, ((RectTransform)title.transform).anchoredPosition, subtitleTemplate, toggleTemplate, sliderTemplate, tipStyle,
            out float lowest);
        UnityEngine.Object.DestroyImmediate(subtitleTemplate);

        // the list's length: the section sits this far below the top of the content
        if (section is RectTransform sectionRt)
            content.sizeDelta = new Vector2(content.sizeDelta.x, Mathf.Max(content.sizeDelta.y, -sectionRt.anchoredPosition.y - lowest + 80f));
    }

    public static void Open()
    {
        if (page == null) return;
        foreach (var r in refreshers) r();
        mainMenu.SetActive(false);
        if (footer != null) footer.SetActive(false);
        page.SetActive(true);
    }

    public static void Close()
    {
        if (page == null) return;
        page.SetActive(false);
        mainMenu.SetActive(true);
        if (footer != null) footer.SetActive(true);
    }

    static void StripLocalization(GameObject go)
    {
        foreach (var l in go.GetComponentsInChildren<UnityEngine.Localization.Components.LocalizeStringEvent>(true))
            UnityEngine.Object.DestroyImmediate(l);
    }

    /// <summary>The page's Back button, and next to it Defaults.</summary>
    static void SetUpButtons(Transform back)
    {
        if (back == null) return;
        foreach (var linker in back.GetComponents<ButtonLinker>()) UnityEngine.Object.DestroyImmediate(linker);
        var backButton = back.GetComponent<Button>();
        backButton.onClick = new Button.ButtonClickedEvent();
        backButton.onClick.AddListener(Close);

        var rt = (RectTransform)back;
        float width = rt.sizeDelta.x, gap = 16f;
        var defaults = SettingsMenuLayout.Copy(back.gameObject, back.parent, "Defaults");
        var drt = (RectTransform)defaults.transform;
        rt.sizeDelta = drt.sizeDelta = new Vector2((width - gap) / 2f, rt.sizeDelta.y);
        drt.anchoredPosition = rt.anchoredPosition - new Vector2((width + gap) / 4f, 0f);
        rt.anchoredPosition += new Vector2((width + gap) / 4f, 0f);
        SettingsMenuLayout.SetLabel(defaults, "DEFAULTS");
        defaults.GetComponent<Button>().onClick.AddListener(ResetToDefaults);
    }

    static SaveLoadHandler.SettingsData Data => SaveLoadHandler.Instance.data;

    static void Save() => SaveLoadHandler.Instance.SaveToDisk();

    static string Seconds(float v) => v < 10f && !Mathf.Approximately(v, Mathf.Round(v)) ? $"{v:0.0} S" : $"{Mathf.RoundToInt(v)} S";
    static string Percent(float v) => $"{Mathf.RoundToInt(v)}%";
    static string Minutes(float v) => $"{Mathf.RoundToInt(v)} MIN";

    static void Build(Transform container, Vector2 titlePos, GameObject subtitleTemplate, GameObject toggleTemplate,
        GameObject sliderTemplate, UiTooltip tipStyle, out float lowest)
    {
        // positions like the main menu's rows (checkboxes and sliders keep their x from there)
        const float toggleX = -175f, sliderX = -5f;
        float y = titlePos.y - 70f;

        void Subtitle(string text)
        {
            y -= 14f;
            var go = SettingsMenuLayout.Copy(subtitleTemplate, container, text);
            go.SetActive(true);
            ((RectTransform)go.transform).anchoredPosition = new Vector2(titlePos.x, y);
            go.GetComponent<TMP_Text>().text = text;
            y -= 56f;
        }

        void Toggle(string label, string tip, Func<bool> get, Action<bool> set)
        {
            var t = SettingsMenuLayout.AddToggle(toggleTemplate, container, new Vector2(toggleX, y), label, tip, get(),
                v => { set(v); Save(); }, tipStyle);
            refreshers.Add(() => t.SetIsOnWithoutNotify(get()));
            y -= 50f;
        }

        void Slider(string label, string tip, float min, float max, bool whole, Func<float> get, Action<float> set, Func<float, string> format)
        {
            y -= 26f; // the label is above the bar
            TMP_Text valueText = null;
            var s = SettingsMenuLayout.AddSlider(sliderTemplate, container, new Vector2(sliderX, y), label, tip, min, max, whole, get(),
                format, v => { set(whole ? Mathf.Round(v) : Mathf.Round(v * 10f) / 10f); Save(); }, tipStyle);
            foreach (var t in s.GetComponentsInChildren<TMP_Text>(true))
                if (t.transform.parent == s.transform && t.name != "Text") valueText = t;
            refreshers.Add(() =>
            {
                s.SetValueWithoutNotify(Mathf.Clamp(get(), min, max));
                if (valueText != null) valueText.text = format(s.value);
            });
            y -= 46f;
        }

        Subtitle("IDLE LINES");
        Toggle("IDLE LINES", "Now and then she says something on her own (with the time of day, her pose and the window she sits on).",
            () => Data.reactionIdleLines, v => Data.reactionIdleLines = v);
        Slider("CHANCE EVERY", "How often she may say something: the time between two chances.", 10f, 300f, true,
            () => Data.reactionIdleInterval, v => Data.reactionIdleInterval = v, Seconds);
        Slider("CHANCE", "The chance that she says something each time.", 0f, 100f, true,
            () => Data.reactionIdleChance, v => Data.reactionIdleChance = Mathf.RoundToInt(v), Percent);

        Subtitle("AWAY");
        Toggle("WELCOME BACK", "A line when you come back after being away (no idle lines while you are away).",
            () => Data.reactionWelcomeBack, v => Data.reactionWelcomeBack = v);
        Slider("AWAY AFTER", "No pointer movement, typing or window changes for this long counts as away.", 1f, 60f, true,
            () => Data.reactionAwayMinutes, v => Data.reactionAwayMinutes = v, Minutes);

        Subtitle("POSES");
        Slider("CHANCE OF A LINE", "The chance of a line when she starts a pose: dragged, dancing, sitting on a window, napping, eating.", 0f, 100f, true,
            () => Data.reactionPoseChance, v => Data.reactionPoseChance = Mathf.RoundToInt(v), Percent);
        Slider("SAME POSE AGAIN AFTER", "Ollama writes a new line for the same pose only after this long (a preset line is used meanwhile).", 0f, 120f, true,
            () => Data.reactionPoseCooldown, v => Data.reactionPoseCooldown = v, Seconds);
        Slider("PAUSE BETWEEN BUBBLES", "After a bubble, poses get no line for this long.", 0f, 30f, true,
            () => Data.reactionSpacing, v => Data.reactionSpacing = v, Seconds);

        Subtitle("CURSOR");
        Toggle("CURSOR GESTURES", "Lines for head pats, pokes, holding hands, tickling her feet and the cursor in front of her face.",
            () => Data.reactionTouch, v => Data.reactionTouch = v);
        Slider("CURSOR ON HER FOR", "A gesture gets a line only when the cursor stayed on her this long (a poke, a quick click, needs none).", 0.3f, 5f, false,
            () => Data.reactionTouchDwell, v => Data.reactionTouchDwell = v, Seconds);
        Slider("TIME BETWEEN LINES", "The shortest time between two lines for cursor gestures.", 5f, 300f, true,
            () => Data.reactionTouchCooldown, v => Data.reactionTouchCooldown = v, Seconds);

        Subtitle("BUBBLE AND OLLAMA");
        Slider("BUBBLE SHOWS FOR", "How long a line stays on screen once written.", 3f, 30f, true,
            () => Data.reactionBubbleSeconds, v => Data.reactionBubbleSeconds = v, Seconds);
        Slider("TIME BETWEEN REQUESTS", "The shortest time between two requests to Ollama (of any kind).", 0f, 30f, true,
            () => Data.reactionOllamaInterval, v => Data.reactionOllamaInterval = v, Seconds);
        Slider("LINES TO REMEMBER", "Her last lines go with each request so she doesn't repeat herself (bigger models handle more). " +
            "After she mentions the time, it is left out for this many lines.", 0f, 20f, true,
            () => Data.reactionRecentLines, v => Data.reactionRecentLines = Mathf.RoundToInt(v), v => $"{Mathf.RoundToInt(v)}");
        Slider("GIVE UP AFTER", "When Ollama takes longer than this, the preset line is shown (or nothing).", 5f, 60f, true,
            () => Data.reactionOllamaTimeout, v => Data.reactionOllamaTimeout = v, Seconds);

        lowest = y;
    }

    static void ResetToDefaults()
    {
        var d = new SaveLoadHandler.SettingsData();
        var data = Data;
        data.reactionIdleLines = d.reactionIdleLines;
        data.reactionIdleInterval = d.reactionIdleInterval;
        data.reactionIdleChance = d.reactionIdleChance;
        data.reactionWelcomeBack = d.reactionWelcomeBack;
        data.reactionAwayMinutes = d.reactionAwayMinutes;
        data.reactionPoseChance = d.reactionPoseChance;
        data.reactionPoseCooldown = d.reactionPoseCooldown;
        data.reactionSpacing = d.reactionSpacing;
        data.reactionTouch = d.reactionTouch;
        data.reactionTouchDwell = d.reactionTouchDwell;
        data.reactionTouchCooldown = d.reactionTouchCooldown;
        data.reactionBubbleSeconds = d.reactionBubbleSeconds;
        data.reactionOllamaInterval = d.reactionOllamaInterval;
        data.reactionOllamaTimeout = d.reactionOllamaTimeout;
        data.reactionRecentLines = d.reactionRecentLines;
        Save();
        foreach (var r in refreshers) r();
    }
}
