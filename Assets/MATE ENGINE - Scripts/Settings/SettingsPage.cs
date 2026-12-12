using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// A settings page of our own, made from the lighting page ("Color Menu", a copy of it): its title, an empty list for
/// rows, and Back and Defaults buttons. It shows in place of the main menu (Open, Close).
/// </summary>
public sealed class SettingsPage
{
    public GameObject Page { get; private set; }
    /// <summary>The rows' parent.</summary>
    public Transform Container { get; private set; }
    /// <summary>Where the title is: rows go below it.</summary>
    public Vector2 TitlePosition { get; private set; }
    /// <summary>A section title to copy (inactive, under the page).</summary>
    public GameObject SubtitleTemplate { get; private set; }
    /// <summary>A button to copy (the Back button).</summary>
    public GameObject ButtonTemplate { get; private set; }
    /// <summary>Raised before the page shows.</summary>
    public event Action Opening;

    RectTransform _content, _section;
    GameObject _mainMenu, _footer;

    /// <summary>The page, from the settings canvas (the parent of "Main Menu" and "Color Menu"); null if the layout is not as expected.</summary>
    public static SettingsPage Create(Transform canvas, string name, string title, Action defaults)
    {
        var colorMenu = canvas != null ? canvas.Find("Color Menu") : null;
        var mainMenu = canvas != null ? canvas.Find("Main Menu")?.gameObject : null;
        if (colorMenu == null || mainMenu == null)
        {
            Debug.LogWarning($"[SettingsPage] settings layout not as expected; no {name} page");
            return null;
        }

        // the lighting page is inactive: its copy too, so nothing in it has started yet
        var page = UnityEngine.Object.Instantiate(colorMenu.gameObject, canvas, false);
        page.name = name;
        page.SetActive(false);

        var content = page.transform.Find("Viewport/Content") as RectTransform;
        var section = content != null ? content.Find("Color Section 1") as RectTransform : null;
        var container = section != null ? section.Find("Color Menu") : null;
        var subtitle = content != null ? content.Find("Color Section 2/Color Menu/TitleText")?.gameObject : null;
        var titleText = container != null ? container.Find("TitleText")?.gameObject : null;
        var back = page.transform.Find("Back");
        if (container == null || titleText == null || subtitle == null || back == null)
        {
            Debug.LogWarning($"[SettingsPage] lighting page layout not as expected; no {name} page");
            UnityEngine.Object.Destroy(page);
            return null;
        }
        subtitle.transform.SetParent(page.transform, false);
        subtitle.SetActive(false);
        var gone = new List<GameObject>();
        foreach (Transform child in content)
            if (child != section) gone.Add(child.gameObject);
        foreach (Transform child in container)
            if (child.gameObject != titleText) gone.Add(child.gameObject);
        foreach (var go in gone) UnityEngine.Object.DestroyImmediate(go);
        foreach (var l in titleText.GetComponentsInChildren<UnityEngine.Localization.Components.LocalizeStringEvent>(true))
            UnityEngine.Object.DestroyImmediate(l);
        titleText.GetComponent<TMP_Text>().text = title;

        var result = new SettingsPage
        {
            Page = page,
            Container = container,
            TitlePosition = ((RectTransform)titleText.transform).anchoredPosition,
            SubtitleTemplate = subtitle,
            _content = content,
            _section = section,
            _mainMenu = mainMenu,
            // the main menu's buttons (Models, VRM/ME, Reset) are under the page's: they would show between them
            _footer = canvas.Find("OuterMenu/FooterToggles")?.gameObject,
        };
        result.SetUpButtons(back, defaults);
        // kept on the monitor like the lighting page it is a copy of
        SettingsMenuPosition.Track((RectTransform)page.transform);
        return result;
    }

    /// <summary>Back, and next to it Defaults.</summary>
    void SetUpButtons(Transform back, Action defaults)
    {
        foreach (var linker in back.GetComponents<ButtonLinker>()) UnityEngine.Object.DestroyImmediate(linker);
        var backButton = back.GetComponent<Button>();
        backButton.onClick = new Button.ButtonClickedEvent();
        backButton.onClick.AddListener(Close);
        ButtonTemplate = back.gameObject;

        var rt = (RectTransform)back;
        float width = rt.sizeDelta.x, gap = 16f;
        var defaultsButton = SettingsMenuLayout.Copy(back.gameObject, back.parent, "Defaults");
        var drt = (RectTransform)defaultsButton.transform;
        rt.sizeDelta = drt.sizeDelta = new Vector2((width - gap) / 2f, rt.sizeDelta.y);
        drt.anchoredPosition = rt.anchoredPosition - new Vector2((width + gap) / 4f, 0f);
        rt.anchoredPosition += new Vector2((width + gap) / 4f, 0f);
        SettingsMenuLayout.SetLabel(defaultsButton, "DEFAULTS");
        if (defaults != null) defaultsButton.GetComponent<Button>().onClick.AddListener(() => defaults());
    }

    /// <summary>A section title at <paramref name="y"/>.</summary>
    public GameObject AddSubtitle(string text, float y)
    {
        var go = SettingsMenuLayout.Copy(SubtitleTemplate, Container, text);
        go.SetActive(true);
        ((RectTransform)go.transform).anchoredPosition = new Vector2(TitlePosition.x, y);
        go.GetComponent<TMP_Text>().text = text;
        return go;
    }

    /// <summary>The list scrolls down to <paramref name="lowest"/> (the last row's y in the container).</summary>
    public void FitContent(float lowest)
    {
        _content.sizeDelta = new Vector2(_content.sizeDelta.x, -_section.anchoredPosition.y - lowest + 80f);
    }

    public void Open()
    {
        Opening?.Invoke();
        _mainMenu.SetActive(false);
        if (_footer != null) _footer.SetActive(false);
        Page.SetActive(true);
    }

    public void Close()
    {
        Page.SetActive(false);
        _mainMenu.SetActive(true);
        if (_footer != null) _footer.SetActive(true);
    }
}
