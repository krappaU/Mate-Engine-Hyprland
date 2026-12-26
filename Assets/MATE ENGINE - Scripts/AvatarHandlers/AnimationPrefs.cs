using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

/// <summary>
/// Which animations the current model uses (Settings > Window Feature > Animations): each walk, sit pose, idle and
/// the jump can be turned off, per model (a model is its selectedModelPath; "default" before one is picked). The
/// clips are named as in the controller; which blend tree index plays which clip comes from
/// Resources/AnimationCatalog.json, written by AddMoveStates (the runtime can't look into blend trees).
/// </summary>
public static class AnimationPrefs
{
    [Serializable]
    public class Entry
    {
        public int index;
        public string clip;
    }

    [Serializable]
    public class Catalog
    {
        public List<string> walks = new List<string>();        // WalkIndex order
        public List<Entry> sitPoses = new List<Entry>();       // WindowSitIndex -> clip
        public List<Entry> idlesFemale = new List<Entry>();    // IdleIndex -> clip
        public List<Entry> idlesMale = new List<Entry>();      // the same, in husbando mode
        public List<Entry> dancesFemale = new List<Entry>();   // DanceIndex -> clip
        public List<Entry> dancesMale = new List<Entry>();
        public List<JumpEntry> jumps = new List<JumpEntry>();
        public List<GestureEntry> gestures = new List<GestureEntry>(); // GestureIndex -> clip
        public List<string> hangs = new List<string>();        // HangIndex order
    }

    /// <summary>A gesture of the Gesture state: what it is ("Bow", "Bye", "ByeBye", "Guide", "Call", "Respond").</summary>
    [Serializable]
    public class GestureEntry
    {
        public int index;
        public string clip;
        public string kind;
        public bool leftHand;   // done with the left hand (mirrored: the right)
        public float length;    // s
    }

    /// <summary>A jump: the states &lt;name&gt;Start, &lt;name&gt;Air and &lt;name&gt;Land (its name is also its key in the lists).</summary>
    [Serializable]
    public class JumpEntry
    {
        public string name;
        public string label;
        public float takeOff;   // seconds into <name>Start when her feet leave the ground: the window starts to move
        public float air;       // <name>Air's length (s)
        public bool airLoops;   // a loop (any time in the air), or played faster or slower to fit it (JumpAirSpeed)
        public float landing;   // seconds into <name>Land before she turns back or sits down
        public float minPx;     // the distances it suits (0: any)
        public float maxPx;
    }

    static Catalog _catalog;
    public static Catalog Animations => _catalog ??= LoadCatalog();

    static Catalog LoadCatalog()
    {
        var text = Resources.Load<TextAsset>("AnimationCatalog");
        try
        {
            return text != null ? JsonConvert.DeserializeObject<Catalog>(text.text) ?? new Catalog() : new Catalog();
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AnimationPrefs] AnimationCatalog: {e.Message}");
            return new Catalog();
        }
    }

    /// <summary>Raised when an animation is turned on or off (or another model's choices apply).</summary>
    public static event Action Changed;

    public static string ModelKey
    {
        get
        {
            var path = SaveLoadHandler.Instance?.data?.selectedModelPath;
            return string.IsNullOrEmpty(path) ? "default" : path;
        }
    }

    static SaveLoadHandler.ModelAnimations Mine(bool create)
    {
        var data = SaveLoadHandler.Instance?.data;
        if (data == null) return null;
        data.animationsOff ??= new List<SaveLoadHandler.ModelAnimations>();
        string key = ModelKey;
        var mine = data.animationsOff.Find(m => m.model == key);
        if (mine == null && create)
        {
            mine = new SaveLoadHandler.ModelAnimations { model = key };
            data.animationsOff.Add(mine);
        }
        return mine;
    }

    public static bool IsOn(string clip)
    {
        var mine = Mine(false);
        return mine == null || mine.off == null || !mine.off.Contains(clip);
    }

    public static void Set(string clip, bool on)
    {
        var mine = Mine(true);
        if (mine == null) return;
        mine.off ??= new List<string>();
        if (on) mine.off.Remove(clip);
        else if (!mine.off.Contains(clip)) mine.off.Add(clip);
        if (mine.off.Count == 0) SaveLoadHandler.Instance.data.animationsOff.Remove(mine);
        SaveLoadHandler.Instance.SaveToDisk();
        Changed?.Invoke();
    }

    /// <summary>All on again, for this model.</summary>
    public static void AllOn()
    {
        var mine = Mine(false);
        if (mine == null) return;
        SaveLoadHandler.Instance.data.animationsOff.Remove(mine);
        SaveLoadHandler.Instance.SaveToDisk();
        Changed?.Invoke();
    }

    /// <summary>The clips of a list, each once, in the order they first come.</summary>
    public static List<string> Clips(List<Entry> entries) => entries.Select(e => e.clip).Distinct().ToList();

    /// <summary>
    /// The indices of <paramref name="entries"/> whose clip is on, within 0..<paramref name="total"/>; all of them when
    /// none is on (she has to play something) or the catalog doesn't know the tree.
    /// </summary>
    public static List<int> OnIndices(List<Entry> entries, int total)
    {
        var all = Enumerable.Range(0, Mathf.Max(1, total)).ToList();
        if (entries == null || entries.Count == 0) return all;
        var on = entries.Where(e => e.index >= 0 && e.index < total && IsOn(e.clip)).Select(e => e.index).Distinct().OrderBy(i => i).ToList();
        return on.Count > 0 ? on : all;
    }

    public static List<Entry> Idles(bool male) => male ? Animations.idlesMale : Animations.idlesFemale;

    public static List<Entry> Dances(bool male) => male ? Animations.dancesMale : Animations.dancesFemale;

    /// <summary>
    /// The part of an idle (of its length, 0..1) she shouldn't be interrupted in: turning all the way around, or a small
    /// performance (the UPDATE3 clips stand still before and after it). None: false.
    /// </summary>
    public static bool Performance(string clip, out float from, out float to)
    {
        (from, to) = clip switch
        {
            null => (0f, 0f),
            "PET_IDLE_21" => (0.20f, 0.33f),
            "PET_IDLE_22" => (0.20f, 0.90f),
            _ when clip.StartsWith("PET_IDLE_UPDATE3_") => (0.14f, 0.86f),
            _ => (0f, 0f),
        };
        return to > from;
    }

    /// <summary>The next index of <paramref name="entries"/> after <paramref name="current"/> that is on (around to the first).</summary>
    public static int Next(List<Entry> entries, int current, int total)
    {
        var on = OnIndices(entries, total);
        foreach (int i in on)
            if (i > current) return i;
        return on[0];
    }

    /// <summary>How many indices a blend tree has: as the catalog says, or <paramref name="fallback"/> (the scene's count).</summary>
    public static int Count(List<Entry> entries, int fallback) =>
        entries != null && entries.Count > 0 ? Mathf.Max(fallback, entries.Max(e => e.index) + 1) : fallback;

    /// <summary>The clip at <paramref name="index"/> of a list (null: unknown).</summary>
    public static string ClipAt(List<Entry> entries, int index) => entries?.Find(e => e.index == index)?.clip;
}
