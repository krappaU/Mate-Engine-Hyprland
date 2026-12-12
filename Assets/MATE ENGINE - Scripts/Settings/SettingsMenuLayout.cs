using System;
using TMPro;
using UnityEngine;
using UnityEngine.Localization.Components;
using UnityEngine.UI;

/// <summary>
/// Helpers for adding rows to the settings menu at runtime. Its sections ("= GENERAL", "= AI", ...) are laid out by
/// hand, so rows are copies of existing ones and what is below them moves down. All in local coordinates: this runs
/// before the settings are first shown, when their canvas still has a scale of 0.
/// </summary>
public static class SettingsMenuLayout
{
    /// <summary>
    /// Moves the sections below <paramref name="header"/> (a "= X" section of the main menu) down by
    /// <paramref name="delta"/> (in the main menu's units; negative moves them up), resizes that section's background
    /// and the scrolled list.
    /// </summary>
    public static void MakeRoom(Transform header, float delta)
    {
        Transform menu = header != null ? header.parent : null; // "Main Menu"
        if (menu == null || Mathf.Approximately(delta, 0f)) return;
        float headerY = header.localPosition.y;

        foreach (Transform child in menu)
        {
            if (child == header || !child.name.StartsWith("=")) continue;
            if (child.localPosition.y < headerY) child.localPosition -= new Vector3(0f, delta, 0f);
        }

        var backgrounds = menu.Find("Category Background");
        if (backgrounds != null)
        {
            float scale = backgrounds.localScale.y;
            float h = scale != 0f ? (headerY - backgrounds.localPosition.y) / scale : headerY;
            float d = scale != 0f ? delta / scale : delta;
            // the background whose top is closest above the header (and which reaches below it)
            RectTransform own = null;
            float best = float.MaxValue;
            foreach (Transform child in backgrounds)
            {
                if (!(child is RectTransform rt)) continue;
                float top = Top(rt);
                float gap = top - h;
                if (gap >= 0f && gap < best && top - rt.rect.height * rt.localScale.y < h)
                {
                    best = gap;
                    own = rt;
                }
            }
            if (own != null)
            {
                float ownTop = Top(own);
                foreach (Transform child in backgrounds)
                    if (child != own && child is RectTransform rt && Top(rt) < ownTop)
                        rt.localPosition -= new Vector3(0f, d, 0f);
                // keep its top where it is (most backgrounds' centre is held at their header by a PositionConstraint: it
                // would pull the grown background back up by half; the backgrounds below move with their headers)
                var constraint = own.GetComponent<UnityEngine.Animations.PositionConstraint>();
                if (constraint != null) constraint.translationAxis &= ~UnityEngine.Animations.Axis.Y;
                float s = own.localScale.y != 0f ? own.localScale.y : 1f;
                own.sizeDelta += new Vector2(0f, d / s);
                own.localPosition -= new Vector3(0f, d * (1f - own.pivot.y), 0f);
            }
        }

        // the scrolled list's length comes from its layout group's bottom padding
        var content = menu.GetComponentInParent<ScrollRect>(true)?.content;
        var layout = content != null ? content.GetComponent<VerticalLayoutGroup>() : null;
        if (layout != null)
        {
            layout.padding.bottom = Mathf.Max(0, layout.padding.bottom + Mathf.CeilToInt(delta * ScaleBetween(menu, content)));
            LayoutRebuilder.MarkLayoutForRebuild(content);
        }
    }

    /// <summary>The top edge of <paramref name="rt"/> in its parent's coordinates.</summary>
    public static float Top(RectTransform rt) => rt.localPosition.y + (1f - rt.pivot.y) * rt.rect.height * rt.localScale.y;

    /// <summary>The vertical scale from <paramref name="t"/>'s coordinates to <paramref name="ancestor"/>'s.</summary>
    public static float ScaleBetween(Transform t, Transform ancestor)
    {
        float scale = 1f;
        for (; t != null && t != ancestor; t = t.parent) scale *= t.localScale.y;
        return scale;
    }

    /// <summary>
    /// A copy of <paramref name="template"/> under <paramref name="parent"/>, without what ties it to the original: the
    /// scene's listeners and the localization that would put the original's text back.
    /// </summary>
    public static GameObject Copy(GameObject template, Transform parent, string name)
    {
        var go = UnityEngine.Object.Instantiate(template, parent, false);
        go.name = name;
        foreach (var l in go.GetComponentsInChildren<LocalizeStringEvent>(true)) UnityEngine.Object.DestroyImmediate(l);
        foreach (var t in go.GetComponentsInChildren<Toggle>(true)) t.onValueChanged = new Toggle.ToggleEvent();
        foreach (var s in go.GetComponentsInChildren<Slider>(true)) s.onValueChanged = new Slider.SliderEvent();
        foreach (var b in go.GetComponentsInChildren<Button>(true)) b.onClick = new Button.ButtonClickedEvent();
        foreach (var d in go.GetComponentsInChildren<TMP_Dropdown>(true)) d.onValueChanged = new TMP_Dropdown.DropdownEvent();
        return go;
    }

    /// <summary>Sets a row's label (its first text that is not a value or the INFO marker).</summary>
    public static void SetLabel(GameObject row, string text)
    {
        var label = row.transform.Find("Text")?.GetComponent<TMP_Text>() ?? row.GetComponentInChildren<TMP_Text>(true);
        if (label != null) label.text = text;
    }

    /// <summary>A hover explanation on <paramref name="target"/>, looking like the menu's other tooltips.</summary>
    public static void SetTooltip(GameObject target, string text, UiTooltip style, Vector2? offset = null)
    {
        if (target == null || string.IsNullOrEmpty(text)) return;
        var tip = target.GetComponent<UiTooltip>();
        if (tip == null)
        {
            if (style == null) return;
            // added while inactive (or copied from the style) so Awake sees the fields
            bool wasActive = target.activeSelf;
            if (wasActive) target.SetActive(false);
            tip = target.AddComponent<UiTooltip>();
            CopyStyle(style, tip);
            if (wasActive) target.SetActive(true);
        }
        tip.locKey = "";
        tip.tooltipText = text;
        if (offset.HasValue) tip.mouseOffset = offset.Value;
    }

    static void CopyStyle(UiTooltip from, UiTooltip to)
    {
        to.container = from.container;
        to.localizationTable = from.localizationTable;
        to.bubbleMaterial = from.bubbleMaterial;
        to.bubbleSprite = from.bubbleSprite;
        to.bubbleColor = from.bubbleColor;
        to.fontColor = from.fontColor;
        to.font = from.font;
        to.fontSize = from.fontSize;
        to.bubbleWidth = from.bubbleWidth;
        to.textPadding = from.textPadding;
        to.bubbleSpacing = from.bubbleSpacing;
        to.mouseOffset = from.mouseOffset;
        to.ShowTooltextIn = from.ShowTooltextIn;
        to.drawHoverGizmos = false;
    }

    /// <summary>A checkbox row from <paramref name="template"/> (a row with a Toggle, its label in "Text").</summary>
    public static Toggle AddToggle(GameObject template, Transform parent, Vector2 position, string label, string tip,
        bool value, Action<bool> onChange, UiTooltip tipStyle)
    {
        var row = Copy(template, parent, label);
        ((RectTransform)row.transform).anchoredPosition = position;
        SetLabel(row, label);
        SetTooltip(row, tip, tipStyle);
        var toggle = row.GetComponent<Toggle>();
        toggle.SetIsOnWithoutNotify(value);
        toggle.onValueChanged.AddListener(v => onChange(v));
        return toggle;
    }

    /// <summary>
    /// A slider row from <paramref name="template"/> (a Slider with its label in "Text" and its value in another text),
    /// showing the value with <paramref name="format"/>.
    /// </summary>
    public static Slider AddSlider(GameObject template, Transform parent, Vector2 position, string label, string tip,
        float min, float max, bool whole, float value, Func<float, string> format, Action<float> onChange, UiTooltip tipStyle)
    {
        var row = Copy(template, parent, label);
        ((RectTransform)row.transform).anchoredPosition = position;
        SetLabel(row, label);
        SetTooltip(row, tip, tipStyle);
        TMP_Text valueText = null;
        foreach (var t in row.GetComponentsInChildren<TMP_Text>(true))
            if (t.transform.parent == row.transform && t.name != "Text") valueText = t;
        var slider = row.GetComponent<Slider>();
        slider.minValue = min;
        slider.maxValue = max;
        slider.wholeNumbers = whole;
        slider.SetValueWithoutNotify(Mathf.Clamp(value, min, max));
        if (valueText != null) valueText.text = format(slider.value);
        slider.onValueChanged.AddListener(v =>
        {
            if (valueText != null) valueText.text = format(v);
            onChange(v);
        });
        return slider;
    }

    /// <summary>Finds a descendant by name, inactive ones included.</summary>
    public static Transform FindDeep(Transform root, string name)
    {
        if (root == null) return null;
        foreach (var t in root.GetComponentsInChildren<Transform>(true))
            if (t.name == name) return t;
        return null;
    }
}
