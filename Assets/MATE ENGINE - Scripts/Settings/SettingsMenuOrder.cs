using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.UI;

/// <summary>
/// The settings menu's sections and what is in them, top to bottom. The scene has them laid out by hand, and rows are
/// added at runtime (SettingsMenuTidy, AIChatSettingsRows): once they are all there, this puts each row into its section
/// and lays everything out with the same distances. A new row: name it here (the name of its object), or it ends up last
/// in the section it was added to.
/// </summary>
public static class SettingsMenuOrder
{
    static readonly (string section, string[] rows)[] Order =
    {
        ("= GENERAL", new[] { "Graphics", "FPSLimit", "SystemStart", "Random Avatar", "SAVE MEMORY", "Event Messages", "Discord RPC" }),
        ("= APPEARANCE", new[] { "AvatarSize", "Husbando Mode", "IK Fix" }),
        ("= MOVEMENT", new[] { "IdleSwitchTime", "IdleTransitionTime", "Animations", "EnableHeadTracking", "Head Tracking", "Spine Tracking", "Eye Tracking", "Hand Tracking" }),
        (OnHerOwn, new[] { "MOVE ON HER OWN", "MOVES WHILE SITTING EVERY", "MOVES WHILE STANDING EVERY", "MOVE TO OTHER MONITORS", "PEEK FROM SCREEN SIDES", "REST ON HER BED" }),
        ("= WINDOW FEATURE", new[]
        {
            "EnableAlwaysInFront", "SHOW ON ALL WORKSPACES", "WindowSittingButton", "WindowSittingOffset", "SIT ON THE SCREEN'S BOTTOM", "HANG UPSIDE DOWN",
            "LEAN ON WINDOWS", "GET SQUEEZED", "FALL DOWN", "FOLLOW WINDOWS", "CATCH THE CURSOR", "PUSH WINDOWS OFF HER", "NO TITLE BAR ON 'NOBAR' WINDOWS",
        }),
        ("= DANCING", new[] { "EnableAvatarDancing", "EnableDanceTransitions", "SoundThreshold", "DanceSwitchTime", "DanceTransitionTime" }),
        ("= AUDIO", new[] { "Pet Volumen", "Menu Volumen" }),
        ("= AI", null),
        ("= SCREENSAVER", new[] { "ScreenSaverToggle", "ScreenSaverSlider" }),
        ("= DESIGN", new[] { "Menu Color", "Menu Color Saturation", "Ambient Occlusion" }),
        ("= STEAM DLC", null),
        ("= FOOD SYSTEM", null),
        ("= MINECRAFT", null),
        ("= DEBUG", new[] { "VerboseDiscordRPC", "GC Collect" }),
    };

    public const string OnHerOwn = "= ON HER OWN";

    // beside another row, at the same height (on the right)
    static readonly Dictionary<string, string> Beside = new() { ["Lang"] = "Graphics", ["Effects Volumen"] = "Pet Volumen" };
    // in a section's title line, or not in use
    static readonly HashSet<string> NotRows = new() { "Dance Trail", "Memory Optimizations", "Linux Specific Settings" };

    // px in the menu: a section's title to the top and to the first row, the last row to the bottom, between two sections
    const float TitleAbove = 40f, TitleBelow = 50f, BottomMargin = 8f, SectionGap = 10f;
    const float ToggleX = -117f, WideX = 53f;

    /// <summary>The section for what she does by herself: its title is a copy of another one's.</summary>
    static Transform AddSection(Transform menu, Transform like, Transform likeBackground, string name, string title, out RectTransform background)
    {
        background = null;
        var header = Object.Instantiate(like.gameObject, menu, false);
        header.name = name;
        foreach (var row in header.transform.Cast<Transform>().ToList()) Object.DestroyImmediate(row.gameObject);
        foreach (var l in header.GetComponentsInChildren<UnityEngine.Localization.Components.LocalizeStringEvent>(true)) Object.DestroyImmediate(l);
        var text = header.GetComponent<TMP_Text>();
        if (text != null) text.text = title;
        if (likeBackground != null)
        {
            var copy = Object.Instantiate(likeBackground.gameObject, likeBackground.parent, false);
            copy.name = name;
            background = (RectTransform)copy.transform;
        }
        return header.transform;
    }

    /// <summary>The background held at <paramref name="header"/> by its constraint.</summary>
    static RectTransform BackgroundOf(Transform backgrounds, Transform header)
    {
        foreach (Transform child in backgrounds)
            if (child is RectTransform rt && child.GetComponent<PositionConstraint>() is { } c)
                for (int i = 0; i < c.sourceCount; i++)
                    if (c.GetSource(i).sourceTransform == header) return rt;
        return null;
    }

    static float Bottom(RectTransform rt) => SettingsMenuLayout.Top(rt) - rt.rect.height * rt.localScale.y;

    public static void Arrange(Transform menu, string onHerOwnTitle)
    {
        var backgrounds = menu.Find("Category Background");
        var movement = menu.Find("= MOVEMENT");
        if (backgrounds == null || movement == null)
        {
            Debug.LogWarning("[SettingsMenuOrder] settings layout not as expected; left as it is");
            return;
        }
        var sections = new List<(Transform header, RectTransform background, string[] rows)>();
        foreach (var (name, rows) in Order)
        {
            var header = menu.Find(name);
            var background = header != null ? BackgroundOf(backgrounds, header) : null;
            if (header == null && name == OnHerOwn) header = AddSection(menu, movement, BackgroundOf(backgrounds, movement), name, onHerOwnTitle, out background);
            if (header == null || background == null)
            {
                Debug.LogWarning($"[SettingsMenuOrder] {name} is not as expected; the menu is left as it is");
                return;
            }
            sections.Add((header, background, rows));
        }
        float scale = backgrounds.localScale.y != 0f ? backgrounds.localScale.y : 1f;
        float LowestBackground() => sections.Min(s => backgrounds.localPosition.y + scale * Bottom(s.background));
        float before = LowestBackground();

        // every row by its name, wherever it is
        var found = new Dictionary<string, RectTransform>();
        void Collect(Transform parent)
        {
            foreach (Transform t in parent)
                if (t is RectTransform rt) found.TryAdd(t.name, rt);
        }
        foreach (var s in sections)
            if (s.rows != null) Collect(s.header);
        var dlc = menu.Find("= STEAM DLC/STEAM_DLC");
        float dlcRows = 0f;
        foreach (var name in new[] { "Event Messages", "Random Avatar" })
            if (dlc != null && dlc.Find(name) is RectTransform rt && rt.gameObject.activeSelf)
            {
                found[name] = rt;
                dlcRows += 60f;
            }

        // into their sections; what isn't named stays in its own, at the end
        var placed = new HashSet<string>(Order.Where(o => o.rows != null).SelectMany(o => o.rows));
        float top = menu.Find("= GENERAL").localPosition.y + TitleAbove;
        foreach (var (header, background, names) in sections)
        {
            header.localPosition = new Vector3(header.localPosition.x, top - TitleAbove, header.localPosition.z);
            float height;
            if (names != null)
            {
                var rows = names.Where(found.ContainsKey).Select(n => found[n]).ToList();
                foreach (Transform t in header)
                    if (t is RectTransform rt && !placed.Contains(t.name) && !Beside.ContainsKey(t.name) && !NotRows.Contains(t.name)) rows.Add(rt);
                float y = -TitleBelow;
                foreach (var row in rows)
                {
                    if (!row.gameObject.activeSelf) continue;
                    if (row.parent != header) row.SetParent(header, false);
                    y = Place(row, y);
                    foreach (var pair in Beside)
                        if (pair.Value == row.name && found.TryGetValue(pair.Key, out var other))
                            other.anchoredPosition = new Vector2(other.anchoredPosition.x, row.anchoredPosition.y);
                }
                height = TitleAbove - y + BottomMargin;
            }
            else if (header.name == "= AI") height = TitleAbove - LowestRow(header) + 30f;
            else height = background.rect.height * background.localScale.y * scale - (header.name == "= STEAM DLC" ? dlcRows : 0f);
            Fit(backgrounds, background, scale, top, height);
            top -= height + SectionGap;
        }

        // the scrolled list's length comes from its layout group's bottom padding
        var content = menu.GetComponentInParent<ScrollRect>(true)?.content;
        if (content != null && content.TryGetComponent<VerticalLayoutGroup>(out var layout))
        {
            float longer = before - LowestBackground();
            layout.padding.bottom = Mathf.Max(0, layout.padding.bottom + Mathf.CeilToInt(longer * SettingsMenuLayout.ScaleBetween(menu, content)));
            LayoutRebuilder.MarkLayoutForRebuild(content);
        }
    }

    /// <summary>Puts a row under <paramref name="y"/> (its section's coordinates) and returns where the next one starts.</summary>
    static float Place(RectTransform row, float y)
    {
        float above, below, x = row.anchoredPosition.x;
        if (row.GetComponent<TMP_Dropdown>() != null) (above, below) = (70f, 35f); // (its title is above it)
        else if (row.GetComponent<Slider>() != null)
        {
            (above, below) = (54f, 24f); // (its title is above it)
            if (row.sizeDelta.x > 400f) x = WideX;
        }
        else if (row.GetComponent<Toggle>() != null)
        {
            (above, below) = (30f, 26f);
            x = ToggleX;
            if (HasNote(row)) below += 36f;
        }
        else
        {
            // a button
            float half = row.rect.height * row.localScale.y / 2f;
            (above, below) = (half + 12f, half + 14f);
            if (HasNote(row)) above += 40f;
            x = WideX;
        }
        row.anchoredPosition = new Vector2(x, y - above);
        return y - above - below;
    }

    /// <summary>It has a small explanation by it: under a checkbox, over a button.</summary>
    static bool HasNote(Transform row) =>
        row.Find("INFO") is { } info && info.gameObject.activeSelf || row.Find("Warn") is { } warn && warn.gameObject.activeSelf;

    /// <summary>The bottom of the lowest row in a section with a layout of its own, in the section's coordinates.</summary>
    static float LowestRow(Transform header)
    {
        float lowest = 0f;
        foreach (Transform block in header)
            foreach (Transform t in block)
                if (t is RectTransform rt && t.gameObject.activeSelf)
                    lowest = Mathf.Min(lowest, block.localPosition.y + block.localScale.y * Bottom(rt));
        return lowest;
    }

    static void Fit(Transform backgrounds, RectTransform background, float scale, float top, float height)
    {
        // (its constraint would hold its middle at the title)
        if (background.TryGetComponent<PositionConstraint>(out var constraint)) constraint.translationAxis &= ~Axis.Y;
        float own = background.localScale.y != 0f ? background.localScale.y : 1f;
        background.sizeDelta += new Vector2(0f, height / (scale * own) - background.rect.height);
        float h = background.rect.height * own;
        background.localPosition = new Vector3(background.localPosition.x,
            (top - backgrounds.localPosition.y) / scale - (1f - background.pivot.y) * h, background.localPosition.z);
    }
}
