using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Adds the states "Move on her own" uses to the avatars' animator controller (the one the scene's VRM loader uses).
/// Walking and jumping move the window (AvatarWindowHandler.Moves.cs), not the avatar.
/// - Walk: in-place walk cycles, entered from Idle while "isWalking" is on, left for Idle when it goes off or for Drag
///   when she is grabbed. It plays the clips in "Assets/MATE ENGINE - Animations/Walks" (made by BvhWalks: walks, runs,
///   steps to the side, walking backwards), one per value of "WalkIndex", in the order of their names.
/// - Gesture: one gesture of "Animations/Gestures" (BvhWalks: bowing, waving, guiding...) per "GestureIndex", mirrored
///   with "GestureMirror"; started by AvatarWindowHandler.PlayGesture (CrossFade), back to Idle when it is done.
/// - The "Gesture Layer" (weight 0 but while it plays, masked to the right arm and hand by RightArmMask.mask): the same
///   gestures over any pose, for waving while she sits (AvatarWindowHandler.Gestures.cs).
/// - JumpStart -> JumpAir and JumpLand -> Idle, and the same for JumpShort and JumpLong: the jumps (KayKitJumps). The
///   trip code starts &lt;name&gt;Start and &lt;name&gt;Land itself (CrossFade); the rest follows by exit time. Grabbed in a
///   jump: Drag.
/// - Hang: hanging by the hands under a bar, one clip of "Animations/Hang" (GlbClips) per "HangIndex"; the code starts
///   it and leaves it (CrossFade). Grabbed: Drag.
/// - Idle -> WindowSit while "isWindowSit" is on: she sits down where she walked or jumped to (WindowSit was only
///   reached from Drag, when put on a window).
/// - The upstream sit poses, idles and dances the controller didn't use (SitExtras, IdleExtras, IdleExtrasX5,
///   DanceExtras) at the end of the WindowSit and the female idle and dance blend trees.
/// It also writes Assets/Resources/AnimationCatalog.json, which clip each index of the walk, sit pose, idle and dance
/// blend trees plays (AnimationPrefs: the settings page that turns animations off, and the code that skips them).
/// Run from the menu or in batch mode after the clips change: -executeMethod AddMoveStates.Run. Running it again
/// changes nothing.
/// </summary>
public static class AddMoveStates
{
    /// <summary>The clips a blend tree plays, by their (whole number) threshold.</summary>
    static System.Collections.Generic.List<AnimationPrefs.Entry> Entries(BlendTree tree) => tree == null
        ? new System.Collections.Generic.List<AnimationPrefs.Entry>()
        : tree.children.Where(c => c.motion is AnimationClip)
            .Select(c => new AnimationPrefs.Entry { index = Mathf.RoundToInt(c.threshold), clip = c.motion.name }).ToList();

    /// <summary>The idle and dance trees hold a female and a male tree (husbando mode).</summary>
    static BlendTree SubTree(AnimatorState state, string name) =>
        (state?.motion as BlendTree)?.children.Select(c => c.motion).OfType<BlendTree>().FirstOrDefault(t => t.name == name);

    static void WriteCatalog(AnimationClip[] walks, AnimatorState idle, AnimatorState windowSit, AnimatorState dance,
        System.Collections.Generic.List<AnimationPrefs.JumpEntry> jumps, System.Collections.Generic.List<AnimationPrefs.GestureEntry> gestures,
        AnimationClip[] hangs)
    {
        var catalog = new AnimationPrefs.Catalog
        {
            walks = walks.Select(c => c.name).ToList(),
            sitPoses = Entries(windowSit.motion as BlendTree),
            idlesFemale = Entries(SubTree(idle, "Female")),
            idlesMale = Entries(SubTree(idle, "Male")),
            dancesFemale = Entries(SubTree(dance, "Female")),
            dancesMale = Entries(SubTree(dance, "Male")),
            jumps = jumps,
            gestures = gestures,
            hangs = hangs.Select(c => c.name).ToList(),
        };
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(CatalogPath));
        System.IO.File.WriteAllText(CatalogPath, Newtonsoft.Json.JsonConvert.SerializeObject(catalog, Newtonsoft.Json.Formatting.Indented) + "\n");
        AssetDatabase.ImportAsset(CatalogPath);
        Debug.Log($"[AddMoveStates] {CatalogPath}: {catalog.walks.Count} walks, {catalog.sitPoses.Count} sit pose entries, " +
                  $"{catalog.idlesFemale.Count}+{catalog.idlesMale.Count} idle entries, {catalog.dancesFemale.Count}+{catalog.dancesMale.Count} dances, jumps: {string.Join(", ", jumps.Select(j => j.name))}, {gestures.Count} gestures, {catalog.hangs.Count} hangs");
    }
    const string ControllerPath = "Assets/MATE ENGINE - Animations/AvatarAnimatorControllerV2 1.controller";
    const string WalksDir = "Assets/MATE ENGINE - Animations/Walks";
    const string JumpsDir = "Assets/MATE ENGINE - Animations/Jumps";
    const string CatalogPath = "Assets/Resources/AnimationCatalog.json";
    const string AirSpeedParameter = "JumpAirSpeed";
    const string GesturesDir = "Assets/MATE ENGINE - Animations/Gestures";
    const string HangDir = "Assets/MATE ENGINE - Animations/Hang";
    const string HangIndexParameter = "HangIndex";
    static readonly string[] LocomotionPrefixes = { "Walk_", "Run_", "StepLeft_", "StepRight_", "Back_" };

    // upstream clips the controller didn't use: more sit and lying poses, more idles (female)
    static readonly string[] SitExtras =
    {
        "PET_SIT_04", "PET_SIT_SMOOTHIE_01", "suwari1", "suwari3", "WINDOW_LAY_8", "WINDOW_LAY_9", "WINDOW_LAY_10",
        "BETA_PET_WINDOW_LAY_2", "BETA_PET_WINDOW_LAY_3", "BETA_PET_WINDOW_LAY_4", "sit 1",
    };
    // upstream sit poses that came out broken on every model: taken out of the tree if an earlier run added them
    static readonly string[] SitDropped = { "sippose39", "sipposeC06", "BETA_PET_WINDOW_LAY_5", "BETA_PET_WINDOW_LAY_6", "BETA_PET_WINDOW_LAY_7" };
    static readonly string[] IdleExtras = { "PET_IDLE_16", "PET_IDLE_17", "PET_IDLE_19", "PET_IDLE_20", "PET_IDLE_21", "PET_IDLE_22" }; // (the ME_02 ones)
    // upstream X4/X5's idles and dances: UPDATE_03 (05-28), PET_IDLE_16-21 (renamed PET_IDLE_X5_*: ME_02 has other
    // clips of those names, and everything goes by name), PET_DANCING_14-17
    static readonly string[] IdleExtrasX5 = Enumerable.Range(5, 24).Select(i => $"PET_IDLE_UPDATE3_{i:00}")
        .Concat(Enumerable.Range(16, 6).Select(i => $"PET_IDLE_X5_{i}")).ToArray();
    static readonly string[] DanceExtras = { "PET_DANCING_14", "PET_DANCING_15", "PET_DANCING_16", "PET_DANCING_17" };

    static AnimationClip ClipNamed(string name) => AssetDatabase.FindAssets($"{name} t:AnimationClip", new[] { "Assets/MATE ENGINE - Animations" })
        .Select(g => AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(g))).FirstOrDefault(c => c != null && c.name == name);

    /// <summary>Adds <paramref name="names"/> (the ones not in it yet) at the end of a whole-number blend tree.</summary>
    static void Append(BlendTree tree, string[] names)
    {
        if (tree == null) return;
        var children = tree.children.ToList();
        float next = children.Count > 0 ? children.Max(c => c.threshold) + 1f : 0f;
        foreach (var name in names)
        {
            if (children.Any(c => c.motion != null && c.motion.name == name)) continue;
            var clip = ClipNamed(name);
            if (clip == null) { Debug.LogWarning($"[AddMoveStates] no clip {name}"); continue; }
            children.Add(new ChildMotion { motion = clip, threshold = next++, timeScale = 1f });
        }
        tree.useAutomaticThresholds = false;
        tree.children = children.ToArray();
    }

    /// <summary>Takes <paramref name="names"/> out of a whole-number blend tree; the clips after them move up one index each.</summary>
    static void Remove(BlendTree tree, string[] names)
    {
        if (tree == null) return;
        var children = tree.children.Where(c => c.motion == null || !names.Contains(c.motion.name)).OrderBy(c => c.threshold).ToArray();
        if (children.Length == tree.children.Length) return;
        for (int i = 0; i < children.Length; i++) children[i].threshold = i;
        tree.useAutomaticThresholds = false;
        tree.children = children;
    }

    /// <summary>
    /// The jumps, if their clips are in JumpsDir: KayKit's jump (its feet leave the ground 0.36 s into Jump_Start; it is
    /// done landing 0.5 s into Jump_Land), and KayKit's whole jumps cut by KayKitJumps (times from the cuts): the short
    /// one for short distances, the long one for long ones (px on the screen).
    /// </summary>
    static readonly (string name, string label, string start, string air, string land, float takeOff, float landing, float minPx, float maxPx)[] JumpKinds =
    {
        ("Jump", "JUMP", "Jump_Start", "Jump_Idle", "Jump_Land", 0.36f, 0.5f, 0f, 0f),
        ("JumpShort", "SHORT JUMP", "JumpShort_Start", "JumpShort_Air", "JumpShort_Land", 0f, 0f, 0f, 450f),
        ("JumpLong", "LONG JUMP", "JumpLong_Start", "JumpLong_Air", "JumpLong_Land", 0f, 0f, 600f, 0f),
    };
    const string Parameter = "isWalking";
    const string GestureIndexParameter = "GestureIndex", GestureMirrorParameter = "GestureMirror";
    const string GestureLayer = "Gesture Layer";
    const string MaskPath = "Assets/MATE ENGINE - Animations/RightArmMask.mask";
    const string IndexParameter = "WalkIndex";

    /// <summary>
    /// Pushing a window that was dropped over her (AvatarWindowHandler.Push.cs; upstream's x5.0 clips, states and times):
    /// peeking out from behind its left or right side, then pushing it away and waving; one clip each, mirrored for the left.
    /// </summary>
    static void AddPushStates(AnimatorController controller, AnimatorStateMachine machine, AnimatorState idle, AnimatorState drag)
    {
        var peekClip = ClipNamed("PET_WINDOW_PEEK");
        var pushClip = ClipNamed("PET_WINDOW_PUSH_WAVE");
        if (peekClip == null || pushClip == null) { Debug.LogWarning("[AddMoveStates] no window peek or push clip: no push states"); return; }
        foreach (var name in new[] { "WindowPeekLeft", "WindowPeekRight", "WindowPush" })
            if (controller.parameters.All(p => p.name != name)) controller.AddParameter(name, AnimatorControllerParameterType.Bool);
        var at = machine.states.First(s => s.state == idle).position + new Vector3(-240f, 240f, 0f);
        foreach (var side in new[] { "Left", "Right" })
        {
            string bySide = "WindowPeek" + side;
            AnimatorState State(string name, Motion motion, Vector3 offset)
            {
                var state = machine.states.Select(s => s.state).FirstOrDefault(s => s.name == name) ?? machine.AddState(name, at + offset);
                state.motion = motion;
                state.mirror = side == "Left";
                state.writeDefaultValues = idle.writeDefaultValues;
                return state;
            }
            var row = new Vector3(0f, side == "Left" ? 0f : 80f, 0f);
            var peek = State("Window Peek " + side, peekClip, row);
            var push = State("Window Push " + side, pushClip, row + new Vector3(-240f, 0f, 0f));
            // (exitTime < 0: right away. Two ways back to Idle from pushing: at its end, and when it is called off)
            void Go(AnimatorState from, AnimatorState to, float duration, float exitTime, params (AnimatorConditionMode mode, string name)[] conditions)
            {
                bool timed = exitTime >= 0f;
                var t = from.transitions.FirstOrDefault(x => x.destinationState == to && x.hasExitTime == timed) ?? from.AddTransition(to);
                t.hasExitTime = timed;
                t.exitTime = Mathf.Max(0f, exitTime);
                t.hasFixedDuration = true;
                t.duration = duration;
                t.canTransitionToSelf = false;
                t.interruptionSource = timed ? TransitionInterruptionSource.Source : TransitionInterruptionSource.None;
                t.conditions = conditions.Select(c => new AnimatorCondition { mode = c.mode, parameter = c.name }).ToArray();
            }
            const AnimatorConditionMode on = AnimatorConditionMode.If, off = AnimatorConditionMode.IfNot;
            Go(idle, peek, 0.16f, -1f, (on, bySide), (off, "isDragging"), (off, "isDancing"));
            Go(peek, idle, 0.17f, -1f, (off, bySide));
            Go(peek, push, 0.057f, -1f, (on, bySide), (on, "WindowPush"));
            Go(push, drag, 0.25f, -1f, (on, "isDragging"));
            Go(push, idle, 0.22f, -1f, (off, bySide));
            Go(push, idle, 0.8f, 0.8f, (on, bySide), (on, "WindowPush"));
        }
    }

    const string SlotsDir = "Assets/MATE ENGINE - Animations/Slots";

    /// <summary>An empty clip for one that isn't published (<c>PrivateClips</c> puts the real one in its place, if there is one).</summary>
    static AnimationClip SlotClip(string name)
    {
        name = PrivateClips.Slot + name;
        string path = $"{SlotsDir}/{name}.anim";
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (clip != null) return clip;
        if (!AssetDatabase.IsValidFolder(SlotsDir)) AssetDatabase.CreateFolder("Assets/MATE ENGINE - Animations", "Slots");
        clip = new AnimationClip { name = name };
        AssetDatabase.CreateAsset(clip, path);
        return clip;
    }

    /// <summary>
    /// Leaning on a window to her left or right on the screen, and stumbling when it goes away (AvatarWindowHandler.Lean.cs);
    /// one clip each, mirrored for a window on the left.
    /// </summary>
    static void AddLeanStates(AnimatorController controller, AnimatorStateMachine machine, AnimatorState idle, AnimatorState drag)
    {
        var leanClip = SlotClip("WINDOW_LEAN");
        var stumbleClip = SlotClip("WINDOW_STUMBLE");
        foreach (var name in new[] { "WindowLeanLeft", "WindowLeanRight", "WindowStumble" })
            if (controller.parameters.All(p => p.name != name)) controller.AddParameter(name, AnimatorControllerParameterType.Bool);
        var at = machine.states.First(s => s.state == idle).position + new Vector3(-240f, 420f, 0f);
        foreach (var side in new[] { "Left", "Right" })
        {
            string bySide = "WindowLean" + side;
            var row = new Vector3(0f, side == "Left" ? 0f : 80f, 0f);
            AnimatorState State(string name, Motion motion, Vector3 offset)
            {
                var state = machine.states.Select(s => s.state).FirstOrDefault(s => s.name == name) ?? machine.AddState(name, at + offset);
                state.motion = motion;
                state.mirror = side == "Left";
                state.writeDefaultValues = idle.writeDefaultValues;
                return state;
            }
            void Go(AnimatorState from, AnimatorState to, float duration, params (AnimatorConditionMode mode, string name)[] conditions)
            {
                var t = from.transitions.FirstOrDefault(x => x.destinationState == to) ?? from.AddTransition(to);
                t.hasExitTime = false;
                t.hasFixedDuration = true;
                t.duration = duration;
                t.canTransitionToSelf = false;
                t.conditions = conditions.Select(c => new AnimatorCondition { mode = c.mode, parameter = c.name }).ToArray();
            }
            var lean = State("Window Lean " + side, leanClip, row);
            var stumble = State("Window Stumble " + side, stumbleClip, row + new Vector3(-240f, 0f, 0f));
            const AnimatorConditionMode on = AnimatorConditionMode.If, off = AnimatorConditionMode.IfNot;
            Go(idle, lean, 0.35f, (on, bySide), (off, "isDragging"), (off, "isDancing"));
            Go(lean, drag, 0.2f, (on, "isDragging"));
            Go(lean, stumble, 0.06f, (on, "WindowStumble"));
            Go(lean, idle, 0.35f, (off, bySide));
            Go(stumble, drag, 0.2f, (on, "isDragging"));
            Go(stumble, idle, 0.2f, (off, bySide));
        }
    }

    /// <summary>
    /// What the windows around her do to her, and hanging upside down: falling, leaping from window to window, being squeezed
    /// between two (AvatarWindowHandler.Fall.cs, .Leap.cs, .Squeeze.cs, .Hang.cs). Started by the code; most end by
    /// themselves. The clips that go somewhere are mirrored for the left.
    /// </summary>
    static void AddDesktopStates(AnimatorController controller, AnimatorStateMachine machine, AnimatorState idle, AnimatorState drag, AnimatorState windowSit)
    {
        if (controller.parameters.All(p => p.name != AirSpeedParameter))
            controller.AddParameter(new AnimatorControllerParameter { name = AirSpeedParameter, type = AnimatorControllerParameterType.Float, defaultFloat = 1f });
        var at = machine.states.First(s => s.state == idle).position + new Vector3(-240f, 620f, 0f);
        int row = 0;
        // (timed: its speed is JumpAirSpeed, to be where it should when she lands)
        AnimatorState State(string name, string slot, bool timed = false, bool mirror = false)
        {
            var state = machine.states.Select(s => s.state).FirstOrDefault(s => s.name == name) ?? machine.AddState(name, at + new Vector3(-240f * (row / 6), 70f * (row % 6), 0f));
            row++;
            state.motion = SlotClip(slot);
            state.mirror = mirror;
            state.speedParameterActive = timed;
            state.speedParameter = timed ? AirSpeedParameter : "";
            state.writeDefaultValues = idle.writeDefaultValues;
            Go(state, drag, 0.2f, -1f, (AnimatorConditionMode.If, "isDragging"));
            return state;
        }
        void Go(AnimatorState from, AnimatorState to, float duration, float exitTime, params (AnimatorConditionMode mode, string name)[] conditions)
        {
            var t = from.transitions.FirstOrDefault(x => x.destinationState == to) ?? from.AddTransition(to);
            t.hasExitTime = exitTime >= 0f;
            t.exitTime = Mathf.Max(0f, exitTime);
            t.hasFixedDuration = true;
            t.duration = duration;
            t.canTransitionToSelf = false;
            t.conditions = conditions.Select(c => new AnimatorCondition { mode = c.mode, parameter = c.name }).ToArray();
        }
        State("Window Fall", "WINDOW_FALL", timed: true);
        var floor = State("Floor Land", "FLOOR_LAND");
        Go(floor, idle, 0.2f, 0.82f);
        var land = State("Window Land", "WINDOW_LAND");
        Go(land, windowSit, 0.35f, 0.5f, (AnimatorConditionMode.If, "isWindowSit"));
        Go(land, idle, 0.35f, 0.5f, (AnimatorConditionMode.IfNot, "isWindowSit"));
        foreach (var side in new[] { "Left", "Right" })
        {
            State("Window Hop " + side, "WINDOW_HOP", timed: true, mirror: side == "Left");
            State("Window Jump " + side, "WINDOW_JUMP", timed: true, mirror: side == "Left");
        }
        State("Window Brace", "WINDOW_BRACE");
        var recover = State("Window Recover", "WINDOW_RECOVER");
        Go(recover, idle, 0.2f, 0.88f);
        State("Screen ReachStart", "SCREEN_REACH");
        State("Screen Hang", "SCREEN_HANG");
    }

    [MenuItem("MateEngine/Add Move States")]
    public static void Run()
    {
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        var clips = AssetDatabase.FindAssets("t:AnimationClip", new[] { WalksDir })
            .Select(guid => AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(guid)))
            .Where(c => c != null && LocomotionPrefixes.Any(c.name.StartsWith)).OrderBy(c => c.name, StringComparer.Ordinal).ToArray();
        if (controller == null || clips.Length == 0)
        {
            Debug.LogError($"[AddMoveStates] missing {(controller == null ? ControllerPath : "the Walk_* clips in " + WalksDir)}");
            return;
        }
        if (controller.parameters.All(p => p.name != Parameter))
            controller.AddParameter(Parameter, AnimatorControllerParameterType.Bool);
        if (controller.parameters.All(p => p.name != IndexParameter))
            controller.AddParameter(IndexParameter, AnimatorControllerParameterType.Float);

        var machine = controller.layers[0].stateMachine;
        AnimatorState Find(string name) => machine.states.Select(s => s.state).FirstOrDefault(s => s.name == name);
        var idle = Find("Idle");
        var drag = Find("Drag");
        var windowSit = Find("WindowSit");
        if (idle == null || drag == null || windowSit == null)
        {
            Debug.LogError("[AddMoveStates] no Idle, Drag or WindowSit state in the base layer");
            return;
        }
        var walk = Find("Walk");
        if (walk == null)
        {
            var idlePos = machine.states.First(s => s.state == idle).position;
            walk = machine.AddState("Walk", idlePos + new Vector3(0f, 120f, 0f));
        }
        // one clip per WalkIndex (AvatarWindowHandler.PickWalk sets whole numbers: never a mix of two)
        var tree = walk.motion as BlendTree;
        if (tree == null || AssetDatabase.GetAssetPath(tree) != ControllerPath)
        {
            tree = new BlendTree { name = "Walks", hideFlags = HideFlags.HideInHierarchy };
            AssetDatabase.AddObjectToAsset(tree, controller);
        }
        tree.blendType = BlendTreeType.Simple1D;
        tree.blendParameter = IndexParameter;
        tree.useAutomaticThresholds = false;
        tree.children = clips.Select((c, i) => new ChildMotion { motion = c, threshold = i, timeScale = 1f }).ToArray();
        walk.motion = tree;
        walk.writeDefaultValues = idle.writeDefaultValues;

        AnimatorStateTransition Transition(AnimatorState from, AnimatorState to, float duration = 0.2f)
        {
            var t = from.transitions.FirstOrDefault(x => x.destinationState == to) ?? from.AddTransition(to);
            t.hasExitTime = false;
            t.hasFixedDuration = true;
            t.duration = duration;
            t.conditions = new AnimatorCondition[0];
            return t;
        }
        Transition(idle, walk).AddCondition(AnimatorConditionMode.If, 0f, Parameter);
        Transition(walk, idle).AddCondition(AnimatorConditionMode.IfNot, 0f, Parameter);
        Transition(walk, drag).AddCondition(AnimatorConditionMode.If, 0f, "isDragging");
        // sitting down where she stands (after a walk along what she sits on): a slower blend, she lowers herself
        Transition(idle, windowSit, 0.4f).AddCondition(AnimatorConditionMode.If, 0f, "isWindowSit");

        // the jumps: started and landed by the trip code, the air in between by exit time. Each is <name>Start,
        // <name>Air and <name>Land; KayKit's jump has a looping air (any length), the whole jumps cut by KayKitJumps an
        // air that plays faster or slower (JumpAirSpeed) to last as long as she is in the air
        AnimationClip Jump(string name) => AssetDatabase.LoadAssetAtPath<AnimationClip>($"{JumpsDir}/{name}.anim");
        if (controller.parameters.All(p => p.name != AirSpeedParameter))
            controller.AddParameter(new AnimatorControllerParameter { name = AirSpeedParameter, type = AnimatorControllerParameterType.Float, defaultFloat = 1f });
        var jumps = new System.Collections.Generic.List<AnimationPrefs.JumpEntry>();
        var walkPos = machine.states.First(s => s.state == walk).position;
        foreach (var kind in JumpKinds)
        {
            var startClip = Jump(kind.start);
            var airClip = Jump(kind.air);
            var landClip = Jump(kind.land);
            if (startClip == null || airClip == null || landClip == null) continue;
            var row = new Vector3(0f, 80f * jumps.Count, 0f);
            AnimatorState State(string name, Motion motion, Vector3 offset)
            {
                var state = Find(name) ?? machine.AddState(name, walkPos + row + offset);
                state.motion = motion;
                state.writeDefaultValues = idle.writeDefaultValues;
                return state;
            }
            var start = State(kind.name + "Start", startClip, new Vector3(220f, 0f, 0f));
            var air = State(kind.name + "Air", airClip, new Vector3(440f, 0f, 0f));
            var land = State(kind.name + "Land", landClip, new Vector3(660f, 0f, 0f));
            bool loops = airClip.isLooping;
            air.speedParameterActive = !loops;
            air.speedParameter = loops ? "" : AirSpeedParameter;
            AnimatorStateTransition AtEnd(AnimatorState from, AnimatorState to, float duration)
            {
                var t = Transition(from, to, duration);
                t.hasExitTime = true;
                t.exitTime = 1f - duration / Mathf.Max(0.01f, ((AnimationClip)from.motion).length);
                return t;
            }
            const float intoAir = 0.08f, outOfLanding = 0.15f;
            AtEnd(start, air, intoAir);
            AtEnd(land, idle, outOfLanding);
            foreach (var state in new[] { start, air, land })
                Transition(state, drag).AddCondition(AnimatorConditionMode.If, 0f, "isDragging");
            jumps.Add(new AnimationPrefs.JumpEntry
            {
                name = kind.name,
                label = kind.label,
                // the window leaves when her feet do: where the start clip was cut (into the air), or KayKit's own time
                takeOff = kind.takeOff > 0f ? kind.takeOff : startClip.length - intoAir,
                air = airClip.length,
                airLoops = loops,
                landing = kind.landing > 0f ? kind.landing : landClip.length * 0.75f,
                minPx = kind.minPx,
                maxPx = kind.maxPx,
            });
        }
        if (jumps.Count == 0) Debug.LogWarning($"[AddMoveStates] no jump clips in {JumpsDir}: no jump states");

        // gestures: started by the code, back to Idle at the end
        var gestureClips = AssetDatabase.FindAssets("t:AnimationClip", new[] { GesturesDir })
            .Select(guid => AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(guid)))
            .Where(c => c != null).OrderBy(c => c.name, StringComparer.Ordinal).ToArray();
        var gestures = new System.Collections.Generic.List<AnimationPrefs.GestureEntry>();
        AnimatorState gesture = null;
        if (gestureClips.Length > 0)
        {
            foreach (var (name, type) in new[] { (GestureIndexParameter, AnimatorControllerParameterType.Float), (GestureMirrorParameter, AnimatorControllerParameterType.Bool) })
                if (controller.parameters.All(p => p.name != name)) controller.AddParameter(name, type);
            gesture = Find("Gesture") ?? machine.AddState("Gesture", machine.states.First(s => s.state == walk).position + new Vector3(0f, -120f, 0f));
            var gestureTree = gesture.motion as BlendTree;
            if (gestureTree == null || AssetDatabase.GetAssetPath(gestureTree) != ControllerPath)
            {
                gestureTree = new BlendTree { name = "Gestures", hideFlags = HideFlags.HideInHierarchy };
                AssetDatabase.AddObjectToAsset(gestureTree, controller);
            }
            gestureTree.blendType = BlendTreeType.Simple1D;
            gestureTree.blendParameter = GestureIndexParameter;
            gestureTree.useAutomaticThresholds = false;
            gestureTree.children = gestureClips.Select((c, i) => new ChildMotion { motion = c, threshold = i, timeScale = 1f }).ToArray();
            gesture.motion = gestureTree;
            gesture.writeDefaultValues = idle.writeDefaultValues;
            gesture.mirrorParameterActive = true;
            gesture.mirrorParameter = GestureMirrorParameter;
            // (the blend tree's length is the playing clip's: leave near its end, whichever it is)
            var back = Transition(gesture, idle, 0.3f);
            back.hasExitTime = true;
            back.exitTime = 1f - 0.3f / Mathf.Max(0.5f, gestureClips.Min(c => c.length));
            Transition(gesture, drag).AddCondition(AnimatorConditionMode.If, 0f, "isDragging");
            for (int i = 0; i < gestureClips.Length; i++)
            {
                // which hand does it: the arm that moves the most (up and down, back and forth, bending)
                float Moves(string side) => new[] { "Arm Down-Up", "Arm Front-Back", "Forearm Stretch" }.Sum(m =>
                {
                    var curve = AnimationUtility.GetEditorCurve(gestureClips[i], EditorCurveBinding.FloatCurve("", typeof(Animator), $"{side} {m}"));
                    return curve == null || curve.length == 0 ? 0f : curve.keys.Max(k => k.value) - curve.keys.Min(k => k.value);
                });
                var name = gestureClips[i].name;
                gestures.Add(new AnimationPrefs.GestureEntry
                {
                    index = i,
                    clip = name,
                    kind = name.Substring(0, Math.Max(0, name.IndexOf('_'))),
                    leftHand = Moves("Left") > Moves("Right"),
                    length = gestureClips[i].length,
                });
            }
        }

        // the right arm's layer: gestures over the pose she has (waving while she sits)
        if (gesture != null)
        {
            var mask = AssetDatabase.LoadAssetAtPath<AvatarMask>(MaskPath);
            bool newMask = mask == null;
            mask ??= new AvatarMask();
            foreach (AvatarMaskBodyPart part in Enum.GetValues(typeof(AvatarMaskBodyPart)))
                if (part != AvatarMaskBodyPart.LastBodyPart)
                    mask.SetHumanoidBodyPartActive(part, part == AvatarMaskBodyPart.RightArm || part == AvatarMaskBodyPart.RightFingers);
            if (newMask) AssetDatabase.CreateAsset(mask, MaskPath);
            else EditorUtility.SetDirty(mask);
            int li = Array.FindIndex(controller.layers, l => l.name == GestureLayer);
            if (li < 0)
            {
                controller.AddLayer(GestureLayer);
                li = controller.layers.Length - 1;
            }
            var layers = controller.layers;
            layers[li].avatarMask = mask;
            layers[li].defaultWeight = 0f;
            layers[li].blendingMode = AnimatorLayerBlendingMode.Override;
            layers[li].iKPass = false;
            controller.layers = layers;
            var layerMachine = controller.layers[li].stateMachine;
            AnimatorState LayerState(string name, Vector3 at) =>
                layerMachine.states.Select(s => s.state).FirstOrDefault(s => s.name == name) ?? layerMachine.AddState(name, at);
            var empty = LayerState("Empty", new Vector3(300f, 0f, 0f));
            empty.writeDefaultValues = false;
            layerMachine.defaultState = empty;
            var arm = LayerState("Gesture", new Vector3(300f, 120f, 0f));
            arm.motion = gesture.motion;
            arm.writeDefaultValues = false;
            arm.mirrorParameterActive = true;
            arm.mirrorParameter = GestureMirrorParameter;
            var done = arm.transitions.FirstOrDefault(t => t.destinationState == empty) ?? arm.AddTransition(empty);
            done.hasExitTime = true;
            done.exitTime = 1f - 0.3f / Mathf.Max(0.5f, gestureClips.Min(c => c.length));
            done.hasFixedDuration = true;
            done.duration = 0.3f;
            done.conditions = new AnimatorCondition[0];
        }

        // the upstream extras
        Remove(windowSit.motion as BlendTree, SitDropped);
        Append(windowSit.motion as BlendTree, SitExtras);
        Append(SubTree(idle, "Female"), IdleExtras.Concat(IdleExtrasX5).ToArray());
        var dance = Find("Dance");
        if (dance != null) Append(SubTree(dance, "Female"), DanceExtras);
        else Debug.LogWarning("[AddMoveStates] no Dance state: no more dances");

        // custom dances: the player sets where in the clip she is (AvatarDancePlayer: seeking, speed, in step with the music)
        var customDance = Find("Custom Dance");
        if (customDance != null)
        {
            if (controller.parameters.All(p => p.name != "customDanceTime"))
                controller.AddParameter("customDanceTime", AnimatorControllerParameterType.Float);
            customDance.timeParameterActive = true;
            customDance.timeParameter = "customDanceTime";
        }
        else Debug.LogWarning("[AddMoveStates] no Custom Dance state");

        // hanging by the hands from the bottom edge of a bar (GlbClips): started and left by the code, one clip per
        // HangIndex (whole numbers, like the walks)
        var hangClips = AssetDatabase.FindAssets("t:AnimationClip", new[] { HangDir })
            .Select(guid => AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(guid)))
            .Where(c => c != null && c.name.StartsWith("Hang_")).OrderBy(c => c.name, StringComparer.Ordinal).ToArray();
        if (hangClips.Length > 0)
        {
            if (controller.parameters.All(p => p.name != HangIndexParameter))
                controller.AddParameter(HangIndexParameter, AnimatorControllerParameterType.Float);
            var hang = Find("Hang") ?? machine.AddState("Hang", walkPos + new Vector3(-240f, 0f, 0f));
            var hangTree = hang.motion as BlendTree;
            if (hangTree == null || AssetDatabase.GetAssetPath(hangTree) != ControllerPath)
            {
                hangTree = new BlendTree { name = "Hangs", hideFlags = HideFlags.HideInHierarchy };
                AssetDatabase.AddObjectToAsset(hangTree, controller);
            }
            hangTree.blendType = BlendTreeType.Simple1D;
            hangTree.blendParameter = HangIndexParameter;
            hangTree.useAutomaticThresholds = false;
            hangTree.children = hangClips.Select((c, i) => new ChildMotion { motion = c, threshold = i, timeScale = 1f }).ToArray();
            hang.motion = hangTree;
            hang.writeDefaultValues = idle.writeDefaultValues;
            Transition(hang, drag).AddCondition(AnimatorConditionMode.If, 0f, "isDragging");
        }
        else Debug.LogWarning($"[AddMoveStates] no Hang_* clips in {HangDir}: no Hang state");

        // hiding at a side edge: upstream's peeking loop (x5.0; one clip, mirrored for the left side)
        var peek = ClipNamed("PET_HIDE_SHOW_LOOP_RIGHT");
        foreach (var name in new[] { "Hide Left", "Hide Right" })
        {
            var hide = Find(name);
            if (hide == null || peek == null) { Debug.LogWarning($"[AddMoveStates] no {name} state or no clip for it"); continue; }
            hide.motion = peek;
            hide.mirror = name == "Hide Left";
        }

        AddPushStates(controller, machine, idle, drag);
        AddLeanStates(controller, machine, idle, drag);
        AddDesktopStates(controller, machine, idle, drag, windowSit);

        WriteCatalog(clips, idle, windowSit, dance, jumps, gestures, hangClips);

        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        Debug.Log($"[AddMoveStates] states in place; walks: {string.Join(", ", clips.Select(c => c.name))}");
    }
}
