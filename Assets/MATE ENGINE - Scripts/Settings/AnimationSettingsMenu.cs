using System.Collections.Generic;
using System.IO;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Settings > Movement > Animations: the walks, the jump, the sit poses and the idles, each turned on or off for
/// the current model (AnimationPrefs), with a button that plays it on her now.
/// </summary>
public static class AnimationSettingsMenu
{
    static SettingsPage page;
    static GameObject toggleTemplate;
    static UiTooltip tipStyle;
    static readonly List<GameObject> rows = new();

    public static bool Installed => page != null;

    /// <summary>The page, from the settings canvas; rows are copies of <paramref name="toggle"/> (a checkbox row).</summary>
    public static void Install(Transform canvas, GameObject toggle, UiTooltip tips)
    {
        if (page != null || canvas == null || toggle == null) return;
        page = SettingsPage.Create(canvas, "Animation Settings", "ANIMATIONS", () =>
        {
            AnimationPrefs.AllOn();
            Build();
        });
        if (page == null) return;
        toggleTemplate = toggle;
        tipStyle = tips;
        // (built when it opens: the model, and husbando mode's idles, may have changed)
        page.Opening += Build;
    }

    public static void Open() => page?.Open();

    static string Model()
    {
        var path = SaveLoadHandler.Instance?.data?.selectedModelPath;
        return string.IsNullOrEmpty(path) ? "THE DEFAULT MODEL" : Path.GetFileNameWithoutExtension(path).ToUpperInvariant();
    }

    /// <summary>A clip's name for the list: "PET_SIT_05" is "SIT 05", "Walk_Feminine" is "FEMININE".</summary>
    static string Label(string clip)
    {
        // a style's name ("Masculinity", "Chimpira" are the dataset's words)
        clip = clip.Replace("Masculinity", "Masculine").Replace("Chimpira", "Swagger");
        foreach (var prefix in new[] { "Walk_", "Run_", "Back_", "Hang_", "BETA_", "PET_", "HUS_" })
            if (clip.StartsWith(prefix)) clip = clip.Substring(prefix.Length);
        if (clip.StartsWith("StepLeft_")) clip = "Left, " + clip.Substring(9);
        if (clip.StartsWith("StepRight_")) clip = "Right, " + clip.Substring(10);
        foreach (var (prefix, name) in new[] { ("ByeBye_", "Bye-bye"), ("Bye_", "Wave"), ("Bow_", "Bow"), ("Guide_", "Guide"), ("Call_", "Call"), ("Respond_", "Respond") })
            if (clip.StartsWith(prefix)) clip = name + ", " + clip.Substring(prefix.Length);
        // ("NotConfident": "NOT CONFIDENT")
        return System.Text.RegularExpressions.Regex.Replace(clip, "(?<=[a-z])(?=[A-Z])", " ").Replace('_', ' ').ToUpperInvariant();
    }

    static void Build()
    {
        foreach (var row in rows)
            if (row != null) Object.Destroy(row);
        rows.Clear();
        var catalog = AnimationPrefs.Animations;
        var controller = ActiveController();
        bool male = controller != null && controller.enableHusbandoMode;
        // like the reaction page's rows: checkboxes on the left, the buttons on the right
        const float toggleX = -175f, buttonX = 185f;
        float y = page.TitlePosition.y - 56f;

        var note = page.AddSubtitle($"FOR {Model()}", y);
        var noteText = note.GetComponent<TMP_Text>();
        noteText.enableAutoSizing = false;
        noteText.fontSize *= 0.6f;
        var noteRt = (RectTransform)note.transform;
        noteRt.sizeDelta = new Vector2(noteRt.sizeDelta.x, 50f);
        noteText.textWrappingMode = TextWrappingModes.Normal;
        rows.Add(note);
        y -= 56f;

        void Subtitle(string text)
        {
            y -= 14f;
            rows.Add(page.AddSubtitle(text, y));
            y -= 56f;
        }

        // play: plays it, or says why it can't now (shown at the button)
        void Row(string clip, string label, string tip, string playTip, System.Func<string> play)
        {
            var toggle = SettingsMenuLayout.AddToggle(toggleTemplate, page.Container, new Vector2(toggleX, y), label, tip,
                AnimationPrefs.IsOn(clip), v => AnimationPrefs.Set(clip, v), tipStyle);
            rows.Add(toggle.gameObject);
            var button = SettingsMenuLayout.Copy(page.ButtonTemplate, page.Container, "Play " + label);
            var rt = (RectTransform)button.transform;
            rt.sizeDelta = new Vector2(120f, 40f);
            rt.anchoredPosition = new Vector2(buttonX, y);
            SettingsMenuLayout.SetLabel(button, "PLAY");
            var text = button.GetComponentInChildren<TMP_Text>(true);
            if (text != null)
            {
                text.enableAutoSizing = false;
                text.fontSize = Mathf.Min(text.fontSize, 24f);
            }
            SettingsMenuLayout.SetTooltip(button, playTip, tipStyle);
            var buttonTip = button.GetComponent<UiTooltip>();
            button.GetComponent<Button>().onClick.AddListener(() =>
            {
                string why = play();
                if (why != null && buttonTip != null) buttonTip.Say(why);
            });
            rows.Add(button);
            y -= 50f;
        }

        const string onTip = "On: she uses it with this model. Off: she doesn't (with all of a kind off, she uses them all).";
        const string standingTip = "Plays it on her now, where she is (while she stands by herself).";

        // the Walk blend tree's clips, by gait
        foreach (var (gaits, title, tip) in new[]
        {
            (new[] { AvatarWindowHandler.Gait.Walk }, "WALKS", "A walk. " + onTip + " With every walk off she jumps or floats instead of walking."),
            (new[] { AvatarWindowHandler.Gait.Run }, "RUNS", "Running, for going far along an edge. " + onTip + " With every run off she walks."),
            (new[] { AvatarWindowHandler.Gait.StepLeft, AvatarWindowHandler.Gait.StepRight }, "SIDE STEPS",
                "A few steps sideways, facing you, for going a very short way. " + onTip + " With them off she walks (or walks backwards)."),
            (new[] { AvatarWindowHandler.Gait.Back }, "WALKING BACKWARDS",
                "A few steps backwards, for going a very short way. " + onTip + " With them off she walks (or steps sideways)."),
        })
        {
            var clips = catalog.walks.Where(c => gaits.Contains(AvatarWindowHandler.GaitOf(c))).ToList();
            if (clips.Count == 0) continue;
            Subtitle(title);
            foreach (var clip in clips)
                Row(clip, Label(clip), tip, standingTip, () => AvatarWindowHandler.Active is { } h && h.PreviewWalk(clip) ? null : WhyNot(true));
        }
        if (catalog.jumps.Count > 0)
        {
            Subtitle("JUMPS");
            foreach (var jump in catalog.jumps)
            {
                string name = jump.name;
                Row(name, jump.label, "Jumping to another window or edge (each jump she does picks one that suits how far it is). " +
                    "With every jump off she floats there.", standingTip,
                    () => AvatarWindowHandler.Active is { } h && h.PreviewJump(name) ? null : WhyNot(true));
            }
            if (AvatarWindowHandler.LeapClips)
                Row(AvatarWindowHandler.LeapName, "WINDOW LEAP", "Leaping onto a window, straight from her seat if she sits, and landing sitting. " + onTip,
                    standingTip, () => AvatarWindowHandler.Active is { } h && h.PreviewLeap() ? null : WhyNot(true));
        }
        if (catalog.hangs.Count > 0)
        {
            Subtitle("HANGING");
            foreach (var clip in catalog.hangs)
                Row(clip, Label(clip), "Hanging by her hands under a bar at the top of the screen, when she goes there by herself. " +
                    onTip + " With every one off she doesn't hang.",
                    "Plays it on her now: while she hangs she changes to it; while she stands she shows it for a moment.",
                    () => AvatarWindowHandler.Active is { } h && h.PreviewHang(clip) ? null : WhyNot(true));
        }
        if (catalog.sitPoses.Count > 0)
        {
            Subtitle("SIT POSES");
            int poseNumber = 0;
            foreach (var clip in AnimationPrefs.Clips(catalog.sitPoses))
                // (numbered: the clips' names say little)
                Row(clip, clip == AvatarWindowHandler.DrinkingClip ? $"POSE {++poseNumber}, DRINKING" : $"POSE {++poseNumber}",
                    clip == AvatarWindowHandler.DrinkingClip ? "With the Food System on: bring a drink to her mouth while she sits, and she takes it and drinks. Off: she drinks it in the pose she is in."
                        : "A pose for sitting (or lying) on windows and edges. " + onTip,
                    "Plays it on her now: while she sits she changes to it; while she stands she shows it for a moment.",
                    () => AvatarWindowHandler.Active is { } h && h.PreviewSitPose(clip) ? null : WhyNot(false));
        }
        if (catalog.gestures.Count > 0)
        {
            Subtitle("GESTURES");
            foreach (var gesture in catalog.gestures)
            {
                string clip = gesture.clip;
                string when = gesture.kind == "Bye" ? "She waves when you come back to the computer (while she sits too, with her right arm)."
                    : gesture.kind == "ByeBye" ? "She waves when you come back to the computer (while she stands)."
                    : gesture.kind == "Guide" ? "Now and then, while she stands: she shows the way to the mouse pointer."
                    : "Now and then, while she stands, as an extra idle.";
                Row(clip, Label(clip), when + " " + onTip,
                    gesture.kind == "Bye" ? "Plays it on her now (while she sits: with her right arm)." : standingTip,
                    () => AvatarWindowHandler.Active is { } h && h.PreviewGesture(clip) ? null : WhyNot(true));
            }
        }
        var idles = AnimationPrefs.Idles(male);
        if (idles.Count > 0)
        {
            Subtitle(male ? "IDLES (HUSBANDO)" : "IDLES");
            int idleNumber = 0;
            foreach (var clip in AnimationPrefs.Clips(idles))
            {
                int index = idles.Find(e => e.clip == clip).index;
                // (numbered: the clips' names say little)
                Row(clip, $"IDLE {++idleNumber}", "What she does while she stands. " + onTip, standingTip,
                    () => ActiveController() is { } c && c.PreviewIdle(index) ? null : WhyNot(true));
            }
        }
        var dances = AnimationPrefs.Dances(male);
        if (dances.Count > 0)
        {
            Subtitle(male ? "DANCES (HUSBANDO)" : "DANCES");
            int danceNumber = 0;
            foreach (var clip in AnimationPrefs.Clips(dances))
            {
                int index = dances.Find(e => e.clip == clip).index;
                Row(clip, $"DANCE {++danceNumber}", "What she dances to music. " + onTip, "Plays it on her now, for a few seconds (while she stands by herself).",
                    () => AvatarWindowHandler.Active is { } h && h.PreviewDance(index) ? null : WhyNot(true));
            }
        }
        page.FitContent(y);
    }

    /// <summary>Why a preview can't play now.</summary>
    static string WhyNot(bool needsStanding)
    {
        var handler = AvatarWindowHandler.Active;
        if (handler == null) return "There is no avatar to play it on.";
        if (needsStanding && handler.IsSitting) return "She is sitting: this one plays while she stands. Drag her off what she sits on first.";
        return "Not now: she is busy (held, on her way somewhere, or showing another one). Try again in a moment.";
    }

    static AvatarAnimatorController ActiveController()
    {
        foreach (var c in Object.FindObjectsByType<AvatarAnimatorController>(FindObjectsSortMode.None))
            if (c.isActiveAndEnabled && c.animator != null && c.animator.isActiveAndEnabled) return c;
        return null;
    }
}
