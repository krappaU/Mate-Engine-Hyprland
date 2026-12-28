using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Turns motions of the Bandai Namco Research Motion Dataset 1 (BVH motion capture, CC BY-NC 4.0,
/// github.com/BandaiNamcoResearchInc/Bandai-Namco-Research-Motiondataset) into in-place humanoid clips:
/// - walking, running, stepping sideways and walking backwards: looping clips in "Assets/MATE ENGINE -
///   Animations/Walks" (Walk_, Run_, StepLeft_, StepRight_, Back_ + the style), all in the Walk state's blend tree;
/// - gestures (bowing, waving, guiding, calling, responding): one-shot clips facing the viewer in
///   "Animations/Gestures" (Bow_, Bye_, ByeBye_, Guide_, Call_, Respond_ + the style), the Gesture state's.
/// The BVH files are not in the repository; download the dataset, then run in batch mode:
///   -executeMethod BvhWalks.Run -bvhDir &lt;dataset-1/data&gt; [-contents walk,run,...] [-styles feminine,happy,...]
/// (without -styles, each content's own default styles: Contents), then AddMoveStates.Run.
///
/// How: the dataset's skeleton has no usable rest pose (its bones point along their local X), so the motion is taken
/// relative to the actor's standing pose at the start of each take. A T-pose skeleton is built from the take's bone
/// lengths, each bone of it is turned the way the actor's bone turned from that standing pose, and Unity reads the
/// result back as humanoid muscles (HumanPoseHandler). From the steady part of the take, the stretch of two steps that
/// loops best becomes the clip; what is left of the difference between its ends is spread over it. Fingers are not
/// captured: they keep the hand pose of the controller's Idle clip. The clips have no IK goal curves: IKFix must not
/// pin the feet in the states that play them (it skips Walk and Gesture).
/// </summary>
public static class BvhWalks
{
    const string OutDir = "Assets/MATE ENGINE - Animations/Walks";
    const string GestureDir = "Assets/MATE ENGINE - Animations/Gestures";
    const string ControllerPath = "Assets/MATE ENGINE - Animations/AvatarAnimatorControllerV2 1.controller";

    /// <summary>How a content moves: forward, to her left or right, backwards (all looping), or in place once.</summary>
    enum Kind { Forward, Left, Right, Back, Gesture }

    static readonly string[] AllStyles = { "normal", "happy", "sad", "angry", "proud", "not-confident", "masculinity", "feminine",
        "childish", "old", "tired", "active", "musical", "giant", "chimpira" };
    static readonly string[] FewStyles = { "normal", "happy", "feminine", "masculinity" };

    /// <summary>The dataset's contents taken: the clip name's prefix, how it moves, and the styles taken by default.</summary>
    static readonly (string content, string prefix, Kind kind, string[] styles)[] Contents =
    {
        ("walk", "Walk_", Kind.Forward, AllStyles),
        ("run", "Run_", Kind.Forward, new[] { "normal", "happy", "feminine", "childish", "active", "proud", "musical", "masculinity" }),
        ("walk-left", "StepLeft_", Kind.Left, FewStyles),
        ("walk-right", "StepRight_", Kind.Right, FewStyles),
        ("walk-back", "Back_", Kind.Back, FewStyles),
        ("bow", "Bow_", Kind.Gesture, FewStyles),
        ("bye", "Bye_", Kind.Gesture, FewStyles),
        ("byebye", "ByeBye_", Kind.Gesture, FewStyles),
        ("guide", "Guide_", Kind.Gesture, FewStyles),
        ("call", "Call_", Kind.Gesture, new[] { "normal" }),
        ("respond", "Respond_", Kind.Gesture, new[] { "normal" }),
    };

    // two steps take 0.7 to 1.7 seconds
    const float MinCycleSeconds = 0.7f, MaxCycleSeconds = 1.7f;

    [MenuItem("MateEngine/Convert BVH Walks")]
    public static void RunFromMenu()
    {
        var dir = EditorUtility.OpenFolderPanel("Bandai Namco Research Motion Dataset 1 (data folder)", "", "");
        if (!string.IsNullOrEmpty(dir)) Convert(dir, Contents.Select(c => c.content), null);
    }

    public static void Run()
    {
        var args = Environment.GetCommandLineArgs();
        string Arg(string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
        var dir = Arg("-bvhDir");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            Debug.LogError("[BvhWalks] pass -bvhDir <the dataset's data folder>");
            return;
        }
        var contents = Arg("-contents")?.Split(',', StringSplitOptions.RemoveEmptyEntries) ?? new[] { "walk" };
        var styles = Arg("-styles")?.Split(',', StringSplitOptions.RemoveEmptyEntries);
        Convert(dir, contents, styles);
    }

    static void Convert(string dir, IEnumerable<string> contents, string[] styles)
    {
        Directory.CreateDirectory(OutDir);
        Directory.CreateDirectory(GestureDir);
        var fingers = IdleFingerPose();
        foreach (var content in contents)
        {
            var spec = Contents.FirstOrDefault(c => c.content == content);
            if (spec.prefix == null)
            {
                Debug.LogError($"[BvhWalks] unknown content \"{content}\" ({string.Join(", ", Contents.Select(c => c.content))})");
                continue;
            }
            foreach (var style in styles ?? spec.styles)
            {
                Take best = null;
                foreach (var file in Directory.GetFiles(dir, $"dataset-1_{content}_{style}_*.bvh").OrderBy(f => f))
                {
                    try
                    {
                        var take = Take.Load(file, spec.kind);
                        if (take != null && (best == null || take.LoopCost < best.LoopCost)) best = take;
                    }
                    catch (Exception e)
                    {
                        Debug.LogError($"[BvhWalks] {Path.GetFileName(file)}: {e.Message}");
                    }
                }
                if (best == null)
                {
                    Debug.LogError($"[BvhWalks] no usable {content} for \"{style}\"");
                    continue;
                }
                bool gesture = spec.kind == Kind.Gesture;
                var path = $"{(gesture ? GestureDir : OutDir)}/{spec.prefix}{Title(style)}.anim";
                Save(best.MakeClip(Path.GetFileNameWithoutExtension(path), fingers, !gesture), path);
                Debug.Log($"[BvhWalks] {path}: {Path.GetFileName(best.File)} (rest frame {best.RestFrame}) frames {best.LoopStart}-{best.LoopStart + best.LoopFrames} " +
                          $"({best.LoopFrames * best.FrameTime:0.00} s, loop cost {best.LoopCost:0.000}, {best.Speed:0.00} units/s)");
            }
        }
        AssetDatabase.SaveAssets();
    }

    static string Title(string style) =>
        string.Concat(style.Split('-').Select(s => s.Length > 0 ? char.ToUpperInvariant(s[0]) + s.Substring(1) : s));

    /// <summary>Replaces an existing clip in place, so references to it (its GUID) stay valid.</summary>
    static void Save(AnimationClip clip, string path)
    {
        var existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (existing != null)
        {
            EditorUtility.CopySerialized(clip, existing);
            EditorUtility.SetDirty(existing);
        }
        else
            AssetDatabase.CreateAsset(clip, path);
    }

    /// <summary>The finger muscles of the controller's Idle clip (averaged), for a relaxed hand.</summary>
    static Dictionary<string, float> IdleFingerPose()
    {
        var result = new Dictionary<string, float>();
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        var idle = controller?.layers[0].stateMachine.states.Select(s => s.state).FirstOrDefault(s => s.name == "Idle");
        IEnumerable<AnimationClip> Clips(Motion m) => m is AnimationClip c ? new[] { c }
            : m is BlendTree t ? t.children.SelectMany(child => Clips(child.motion)) : Enumerable.Empty<AnimationClip>();
        var clip = Clips(idle?.motion).FirstOrDefault(c => AnimationUtility.GetCurveBindings(c).Any(b => b.propertyName.StartsWith("LeftHand.")));
        if (clip == null)
        {
            Debug.LogWarning("[BvhWalks] no Idle clip with fingers: fingers left at their default");
            return result;
        }
        Debug.Log($"[BvhWalks] fingers from {clip.name}");
        foreach (var binding in AnimationUtility.GetCurveBindings(clip))
        {
            if (binding.type != typeof(Animator) || !(binding.propertyName.StartsWith("LeftHand.") || binding.propertyName.StartsWith("RightHand.")))
                continue;
            var curve = AnimationUtility.GetEditorCurve(clip, binding);
            if (curve != null && curve.length > 0)
                result[binding.propertyName] = curve.keys.Average(k => k.value);
        }
        return result;
    }

    // ------------------------------------------------------------------------------------------------ BVH

    class Joint
    {
        public string Name;
        public int Parent;
        public Vector3 Offset;
        public string[] Channels = new string[0];
        public int FirstChannel;
    }

    class Bvh
    {
        public List<Joint> Joints = new();
        public float[][] Frames;
        public float FrameTime;

        public static Bvh Parse(string path)
        {
            var text = File.ReadAllText(path);
            int m = text.IndexOf("MOTION", StringComparison.Ordinal);
            if (m < 0) throw new FormatException("no MOTION section");
            var bvh = new Bvh();
            var tokens = text.Substring(0, m).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            var stack = new Stack<int>();
            int channels = 0;
            Joint last = null;
            for (int i = 0; i < tokens.Length; i++)
            {
                switch (tokens[i])
                {
                    case "ROOT":
                    case "JOINT":
                        last = new Joint { Name = tokens[++i], Parent = stack.Count > 0 ? stack.Peek() : -1 };
                        bvh.Joints.Add(last);
                        break;
                    case "End":
                        i++; // "Site": no channels, nothing to animate
                        last = new Joint { Name = "End_" + bvh.Joints[stack.Peek()].Name, Parent = stack.Peek() };
                        bvh.Joints.Add(last);
                        break;
                    case "{":
                        stack.Push(bvh.Joints.Count - 1);
                        break;
                    case "}":
                        stack.Pop();
                        break;
                    case "OFFSET":
                        last.Offset = new Vector3(F(tokens[i + 1]), F(tokens[i + 2]), F(tokens[i + 3]));
                        i += 3;
                        break;
                    case "CHANNELS":
                        int n = int.Parse(tokens[++i], CultureInfo.InvariantCulture);
                        last.Channels = tokens.Skip(i + 1).Take(n).ToArray();
                        last.FirstChannel = channels;
                        channels += n;
                        i += n;
                        break;
                }
            }
            var lines = text.Substring(m).Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
            int frames = int.Parse(lines[1].Split(':')[1].Trim(), CultureInfo.InvariantCulture);
            bvh.FrameTime = F(lines[2].Split(':')[1].Trim());
            bvh.Frames = new float[frames][];
            for (int f = 0; f < frames; f++)
            {
                var values = lines[3 + f].Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (values.Length != channels) throw new FormatException($"frame {f} has {values.Length} values, not {channels}");
                bvh.Frames[f] = values.Select(F).ToArray();
            }
            return bvh;
        }

        static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

        public int Index(string name) => Joints.FindIndex(j => j.Name == name);

        /// <summary>Global rotations and positions of every joint in one frame (the file's own right-handed space).</summary>
        public void Pose(int frame, Quaternion[] rotations, Vector3[] positions, Vector3[] locals = null)
        {
            var values = Frames[frame];
            for (int j = 0; j < Joints.Count; j++)
            {
                var joint = Joints[j];
                var r = Quaternion.identity;
                var t = joint.Offset;
                bool hasPosition = false;
                Vector3 p = Vector3.zero;
                for (int c = 0; c < joint.Channels.Length; c++)
                {
                    float v = values[joint.FirstChannel + c];
                    switch (joint.Channels[c])
                    {
                        case "Xposition": p.x = v; hasPosition = true; break;
                        case "Yposition": p.y = v; hasPosition = true; break;
                        case "Zposition": p.z = v; hasPosition = true; break;
                        // (quaternion algebra is the same in either handedness; the axes are the file's)
                        case "Xrotation": r *= Quaternion.AngleAxis(v, Vector3.right); break;
                        case "Yrotation": r *= Quaternion.AngleAxis(v, Vector3.up); break;
                        case "Zrotation": r *= Quaternion.AngleAxis(v, Vector3.forward); break;
                    }
                }
                if (hasPosition) t = p;
                if (locals != null) locals[j] = t;
                if (joint.Parent < 0)
                {
                    rotations[j] = r;
                    positions[j] = t;
                }
                else
                {
                    rotations[j] = rotations[joint.Parent] * r;
                    positions[j] = positions[joint.Parent] + rotations[joint.Parent] * t;
                }
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ retargeting

    /// <summary>The dataset's joints and the humanoid bones they are; and the child each bone points at.</summary>
    static readonly (string Joint, HumanBodyBones Bone, string Child)[] Map =
    {
        ("Hips", HumanBodyBones.Hips, "Spine"),
        ("Spine", HumanBodyBones.Spine, "Chest"),
        ("Chest", HumanBodyBones.Chest, "Neck"),
        ("Neck", HumanBodyBones.Neck, "Head"),
        ("Head", HumanBodyBones.Head, null),
        ("Shoulder_L", HumanBodyBones.LeftShoulder, "UpperArm_L"),
        ("UpperArm_L", HumanBodyBones.LeftUpperArm, "LowerArm_L"),
        ("LowerArm_L", HumanBodyBones.LeftLowerArm, "Hand_L"),
        ("Hand_L", HumanBodyBones.LeftHand, null),
        ("Shoulder_R", HumanBodyBones.RightShoulder, "UpperArm_R"),
        ("UpperArm_R", HumanBodyBones.RightUpperArm, "LowerArm_R"),
        ("LowerArm_R", HumanBodyBones.RightLowerArm, "Hand_R"),
        ("Hand_R", HumanBodyBones.RightHand, null),
        ("UpperLeg_L", HumanBodyBones.LeftUpperLeg, "LowerLeg_L"),
        ("LowerLeg_L", HumanBodyBones.LeftLowerLeg, "Foot_L"),
        ("Foot_L", HumanBodyBones.LeftFoot, "Toes_L"),
        ("Toes_L", HumanBodyBones.LeftToes, null),
        ("UpperLeg_R", HumanBodyBones.RightUpperLeg, "LowerLeg_R"),
        ("LowerLeg_R", HumanBodyBones.RightLowerLeg, "Foot_R"),
        ("Foot_R", HumanBodyBones.RightFoot, "Toes_R"),
        ("Toes_R", HumanBodyBones.RightToes, null),
    };

    // the file's space is right-handed, Y up: an actor facing +Z has her left at +X. Unity's is left-handed.
    static Vector3 ToUnity(Vector3 v) => new(-v.x, v.y, v.z);
    static Quaternion ToUnity(Quaternion q) => new(q.x, -q.y, -q.z, q.w);

    class Take
    {
        public string File;
        public float FrameTime;
        public int LoopStart, LoopFrames;
        public float LoopCost = float.MaxValue;
        public float Speed; // humanoid units per second along the walk
        public int RestFrame;
        public Kind Kind;
        Vector3[] bodyPositions;
        Quaternion[] bodyRotations;
        float[][] muscles;

        public static Take Load(string file, Kind kind)
        {
            var bvh = Bvh.Parse(file);
            int n = bvh.Joints.Count, frames = bvh.Frames.Length;
            if (Map.Any(m => bvh.Index(m.Joint) < 0)) throw new FormatException("not the dataset's skeleton");
            var take = new Take { File = file, FrameTime = bvh.FrameTime, Kind = kind };

            // every frame, in the file's space
            var rot = new Quaternion[frames][];
            var pos = new Vector3[frames][];
            var local0 = new Vector3[n];
            for (int f = 0; f < frames; f++)
            {
                rot[f] = new Quaternion[n];
                pos[f] = new Vector3[n];
                bvh.Pose(f, rot[f], pos[f], f == 0 ? local0 : null); // (the joints' translations don't change)
            }
            int hips = bvh.Index("Hips");
            int footL = bvh.Index("Foot_L"), footR = bvh.Index("Foot_R");

            // the steady part: the hips at least at 3/4 of their top speed, over a second (speed rises and falls with
            // every step; a take may start or end standing)
            var speed = new float[frames];
            int half = Mathf.RoundToInt(0.5f / bvh.FrameTime);
            for (int f = 0; f < frames; f++)
            {
                int a = Mathf.Max(0, f - half), b = Mathf.Min(frames - 1, f + half);
                var d = pos[b][hips] - pos[a][hips];
                d.y = 0f;
                speed[f] = b > a ? d.magnitude / ((b - a) * bvh.FrameTime) : 0f;
            }
            float top = speed.Max();
            int runStart = 0, runLength = 0;
            for (int f = 0; f < frames;)
            {
                if (speed[f] < 0.75f * top) { f++; continue; }
                int s = f;
                while (f < frames && speed[f] >= 0.75f * top) f++;
                if (f - s > runLength) { runStart = s; runLength = f - s; }
            }
            int minP = Mathf.RoundToInt(MinCycleSeconds / bvh.FrameTime), maxP = Mathf.RoundToInt(MaxCycleSeconds / bvh.FrameTime);
            bool gesture = kind == Kind.Gesture;
            if (gesture)
            {
                // a gesture: all of it (trimmed below), done where she stands
                runStart = 0;
                runLength = frames;
            }
            else if (runLength < minP + 3) throw new FormatException($"no steady walking ({runLength} frames)");

            // The takes are walking throughout: no frame is a rest pose. The torso and the limbs' twist come from the
            // frame her feet pass each other (twist is measured against her facing, so a swinging limb doesn't matter);
            // a foot's angle and its toes from the frames it is planted flat; the head and hands from their average.
            Quaternion Facing(int f)
            {
                var l = pos[f][bvh.Index("UpperLeg_L")] - pos[f][bvh.Index("UpperLeg_R")];
                var forward = Vector3.Cross(l, Vector3.up);
                forward.y = 0f;
                return Quaternion.Inverse(Quaternion.LookRotation(forward.normalized, Vector3.up));
            }
            float ankle = Enumerable.Range(0, frames).Min(f => Mathf.Min(pos[f][footL].y, pos[f][footR].y));
            // (in a gesture her feet hardly move: only frames she stands upright in, or a bow's lowest point may be taken
            // for standing, and the upright rest of it leans back)
            float Upright(int f) => (pos[f][bvh.Index("Neck")] - pos[f][hips]).normalized.y;
            float uprightMost = Enumerable.Range(0, frames).Max(Upright);
            int r0 = 0;
            float best = float.MaxValue;
            for (int f = 0; f < frames; f++)
            {
                if (gesture && Upright(f) < uprightMost - 0.005f) continue;
                var apart = Facing(f) * (pos[f][footL] - pos[f][footR]);
                if (Mathf.Abs(apart.z) < best) { best = Mathf.Abs(apart.z); r0 = f; } // one foot ahead of the other
            }
            take.RestFrame = r0;
            int[] Planted(string side)
            {
                int foot = bvh.Index("Foot" + side), toes = bvh.Index("Toes" + side);
                float toesLow = Enumerable.Range(0, frames).Min(f => pos[f][toes].y);
                var planted = Enumerable.Range(0, frames).Where(f => pos[f][foot].y < ankle + 1f && pos[f][toes].y < toesLow + 1f).ToArray();
                return planted.Length > 0 ? planted : Enumerable.Range(0, frames).ToArray();
            }
            var plantedL = Planted("_L");
            var plantedR = Planted("_R");
            Quaternion Average(IEnumerable<Quaternion> qs)
            {
                Vector4 sum = Vector4.zero;
                Quaternion first = default;
                bool any = false;
                foreach (var q in qs)
                {
                    if (!any) { first = q; any = true; }
                    var v = new Vector4(q.x, q.y, q.z, q.w);
                    sum += Quaternion.Dot(q, first) < 0f ? -v : v;
                }
                sum.Normalize();
                return new Quaternion(sum.x, sum.y, sum.z, sum.w);
            }

            // that pose turned to face +Z
            var left = pos[r0][bvh.Index("UpperLeg_L")] - pos[r0][bvh.Index("UpperLeg_R")];
            var facing = Vector3.Cross(left, Vector3.up);
            facing.y = 0f;
            var face0 = Quaternion.Inverse(Quaternion.LookRotation(facing.normalized, Vector3.up));
            // the whole motion turned so she faces +Z: a walk goes along +Z, a step to her left along +X (her left, in the
            // file's space), to her right along -X, backwards along -Z; a gesture by how she stands at its start
            Quaternion heading;
            if (gesture) heading = Facing(0);
            else
            {
                var walk = pos[runStart + runLength - 1][hips] - pos[runStart][hips];
                walk.y = 0f;
                float turn = kind == Kind.Left ? 90f : kind == Kind.Right ? -90f : kind == Kind.Back ? 180f : 0f;
                heading = Quaternion.AngleAxis(turn, Vector3.up) * Quaternion.Inverse(Quaternion.LookRotation(walk.normalized, Vector3.up));
            }

            // the T-pose skeleton: the standing pose's torso, arms out sideways, legs straight down
            var rest = new Dictionary<string, Vector3>();
            foreach (var m in Map)
            {
                var p = face0 * (pos[r0][bvh.Index(m.Joint)] - pos[r0][hips]);
                rest[m.Joint] = p + new Vector3(0f, pos[r0][hips].y, 0f);
            }
            float Length(string a, string b) => (pos[r0][bvh.Index(b)] - pos[r0][bvh.Index(a)]).magnitude;
            foreach (var (side, x) in new[] { ("_L", 1f), ("_R", -1f) })
            {
                rest["LowerArm" + side] = rest["UpperArm" + side] + new Vector3(x, 0f, 0f) * Length("UpperArm" + side, "LowerArm" + side);
                rest["Hand" + side] = rest["LowerArm" + side] + new Vector3(x, 0f, 0f) * Length("LowerArm" + side, "Hand" + side);
                var foot0 = Vector3.zero;
                foreach (int f in side == "_L" ? plantedL : plantedR)
                    foot0 += (Facing(f) * (pos[f][bvh.Index("Toes" + side)] - pos[f][bvh.Index("Foot" + side)])).normalized;
                foot0.Normalize();
                rest["LowerLeg" + side] = rest["UpperLeg" + side] + Vector3.down * Length("UpperLeg" + side, "LowerLeg" + side);
                rest["Foot" + side] = rest["LowerLeg" + side] + Vector3.down * Length("LowerLeg" + side, "Foot" + side);
                rest["Toes" + side] = rest["Foot" + side] + foot0 * Length("Foot" + side, "Toes" + side);
            }
            // (on the floor: the ankles as high as a planted foot's; the take's floor is at 0)
            float lift = ankle - Mathf.Min(rest["Foot_L"].y, rest["Foot_R"].y);
            foreach (var key in rest.Keys.ToList()) rest[key] += new Vector3(0f, lift, 0f);

            // per bone: the rotation from its own axes to the T-pose skeleton's (twist taken from the standing pose)
            var toRest = new Dictionary<string, Quaternion>();
            foreach (var m in Map)
            {
                int j = bvh.Index(m.Joint);
                if (m.Child == null)
                {
                    // no direction of its own (an end joint): as it sits on its parent on average (toes: on a planted foot)
                    var parent = Map.First(p => p.Child == m.Joint).Joint;
                    int pj = bvh.Index(parent);
                    var when = m.Joint == "Toes_L" ? plantedL : m.Joint == "Toes_R" ? plantedR : Enumerable.Range(0, frames).ToArray();
                    toRest[m.Joint] = toRest[parent] * Average(when.Select(f => Quaternion.Inverse(rot[f][pj]) * rot[f][j]));
                    continue;
                }
                var restDir = (rest[m.Child] - rest[m.Joint]).normalized;
                bool foot = m.Joint.StartsWith("Foot");
                var reference = foot ? Vector3.up : Vector3.forward;
                var localDir = local0[bvh.Index(m.Child)].normalized;
                var global0 = face0 * rot[r0][j];
                var localRef = Quaternion.Inverse(global0) * reference;
                toRest[m.Joint] = Quaternion.LookRotation(restDir, reference) * Quaternion.Inverse(Quaternion.LookRotation(localDir, localRef));
            }

            // the T-pose skeleton in Unity, as a humanoid
            var root = new GameObject("BvhWalks skeleton");
            try
            {
                var transforms = new Dictionary<string, Transform>();
                foreach (var m in Map)
                {
                    var t = new GameObject(m.Joint).transform;
                    var parentName = Map.FirstOrDefault(p => p.Child == m.Joint).Joint;
                    if (m.Joint.StartsWith("UpperLeg") || m.Joint == "Spine") parentName = "Hips";
                    if (m.Joint.StartsWith("Shoulder") || m.Joint == "Neck") parentName = "Chest";
                    t.SetParent(parentName != null ? transforms[parentName] : root.transform, false);
                    t.position = ToUnity(rest[m.Joint]) * 0.01f;
                    transforms[m.Joint] = t;
                }
                var description = new HumanDescription
                {
                    human = Map.Select(m => new HumanBone
                    {
                        boneName = m.Joint,
                        humanName = HumanTrait.BoneName[(int)m.Bone],
                        limit = new HumanLimit { useDefaultValues = true },
                    }).ToArray(),
                    skeleton = new[] { root.transform }.Concat(transforms.Values).Select(t => new SkeletonBone
                    {
                        name = t.name,
                        position = t.localPosition,
                        rotation = t.localRotation,
                        scale = Vector3.one,
                    }).ToArray(),
                    upperArmTwist = 0.5f, lowerArmTwist = 0.5f, upperLegTwist = 0.5f, lowerLegTwist = 0.5f,
                    armStretch = 0.05f, legStretch = 0.05f, feetSpacing = 0f, hasTranslationDoF = false,
                };
                var avatar = AvatarBuilder.BuildHumanAvatar(root, description);
                if (!avatar.isValid || !avatar.isHuman) throw new FormatException("Unity did not accept the skeleton as a humanoid");
                var handler = new HumanPoseHandler(avatar, root.transform);
                var pose = new HumanPose();

                take.bodyPositions = new Vector3[frames];
                take.bodyRotations = new Quaternion[frames];
                take.muscles = new float[frames][];
                var start = pos[runStart][hips];
                for (int f = 0; f < frames; f++)
                {
                    foreach (var m in Map) // (parents first)
                    {
                        var global = heading * rot[f][bvh.Index(m.Joint)] * Quaternion.Inverse(toRest[m.Joint]);
                        transforms[m.Joint].rotation = ToUnity(global);
                    }
                    var hp = pos[f][hips] - new Vector3(start.x, 0f, start.z);
                    transforms["Hips"].position = ToUnity(heading * hp) * 0.01f;
                    handler.GetHumanPose(ref pose);
                    take.bodyPositions[f] = pose.bodyPosition;
                    take.bodyRotations[f] = pose.bodyRotation;
                    take.muscles[f] = (float[])pose.muscles.Clone();
                }
                handler.Dispose();
                UnityEngine.Object.DestroyImmediate(avatar);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }

            // the two steps in the steady part whose ends match best (pose and its change, body muscles only)
            var body = Enumerable.Range(0, HumanTrait.MuscleCount).Where(i => !IsFinger(HumanTrait.MuscleName[i])).ToArray();
            if (gesture)
            {
                // from a little before she starts moving to a little after she is done (the takes stand still a while)
                float Moved(int f, int from) => body.Max(i => Mathf.Abs(take.muscles[f][i] - take.muscles[from][i]));
                int first = 0, last = frames - 1;
                while (first < frames - 1 && Moved(first, 0) < 0.04f) first++;
                while (last > first && Moved(last, frames - 1) < 0.04f) last--;
                int margin = Mathf.RoundToInt(0.3f / bvh.FrameTime);
                take.LoopStart = Mathf.Max(0, first - margin);
                take.LoopFrames = Mathf.Min(frames - 1, last + margin) - take.LoopStart;
                take.LoopCost = 0f;
                return take;
            }
            for (int p = minP; p <= Mathf.Min(maxP, runLength - 3); p++)
            {
                for (int s = runStart; s + p + 2 < runStart + runLength; s++)
                {
                    float cost = 0f;
                    for (int k = 0; k < 3; k++)
                        foreach (int i in body)
                        {
                            float d = take.muscles[s + k][i] - take.muscles[s + p + k][i];
                            cost += d * d;
                        }
                    if (cost < take.LoopCost)
                    {
                        take.LoopCost = cost;
                        take.LoopStart = s;
                        take.LoopFrames = p;
                    }
                }
            }
            var stride = take.bodyPositions[take.LoopStart + take.LoopFrames] - take.bodyPositions[take.LoopStart];
            take.Speed = new Vector2(stride.x, stride.z).magnitude / (take.LoopFrames * take.FrameTime);
            return take;
        }

        static bool IsFinger(string muscle) =>
            muscle.Contains("Thumb") || muscle.Contains("Index") || muscle.Contains("Middle") || muscle.Contains("Ring") || muscle.Contains("Little");

        /// <summary>"Left Index 2 Stretched" is "LeftHand.Index.2 Stretched" in a clip.</summary>
        static string CurveName(string muscle)
        {
            if (!IsFinger(muscle)) return muscle;
            var parts = muscle.Split(' ');
            return $"{parts[0]}Hand.{parts[1]}.{string.Join(" ", parts.Skip(2))}";
        }

        public AnimationClip MakeClip(string name, Dictionary<string, float> fingers, bool loop)
        {
            int s = LoopStart, p = LoopFrames;
            var clip = new AnimationClip { name = name, frameRate = 1f / FrameTime };
            void Curve(string property, Func<int, float> value)
            {
                var keys = new Keyframe[p + 1];
                for (int k = 0; k <= p; k++) keys[k] = new Keyframe(k * FrameTime, value(k));
                // (a curve that doesn't change needs its ends only)
                if (keys.All(key => Mathf.Abs(key.value - keys[0].value) < 1e-5f)) keys = new[] { keys[0], keys[p] };
                var curve = new AnimationCurve(keys);
                for (int k = 0; k < keys.Length; k++) AnimationUtility.SetKeyLeftTangentMode(curve, k, AnimationUtility.TangentMode.ClampedAuto);
                for (int k = 0; k < keys.Length; k++) AnimationUtility.SetKeyRightTangentMode(curve, k, AnimationUtility.TangentMode.ClampedAuto);
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), property), curve);
            }
            // what is left of the difference between the loop's ends, spread over it: it loops without a jump (a
            // gesture plays once: as it is)
            float Spread(Func<int, float> value, int k) => loop ? value(s + k) - (value(s + p) - value(s)) * k / p : value(s + k);

            for (int i = 0; i < HumanTrait.MuscleCount; i++)
            {
                var muscle = HumanTrait.MuscleName[i];
                if (IsFinger(muscle))
                {
                    if (fingers.TryGetValue(CurveName(muscle), out var v)) Curve(CurveName(muscle), _ => v);
                    continue;
                }
                int index = i;
                Curve(muscle, k => Spread(f => muscles[f][index], k));
            }
            // the body: drift and height spread like the muscles, the way she goes left as it is (root motion, which
            // gives the clip its speed): along Z, or along X for steps to the side
            bool sideways = Kind == Kind.Left || Kind == Kind.Right;
            Curve("RootT.x", k => sideways ? bodyPositions[s + k].x - bodyPositions[s].x : Spread(f => bodyPositions[f].x, k));
            Curve("RootT.y", k => Spread(f => bodyPositions[f].y, k));
            Curve("RootT.z", k => sideways ? Spread(f => bodyPositions[f].z, k) : bodyPositions[s + k].z - bodyPositions[s].z);
            var correction = loop ? Quaternion.Inverse(bodyRotations[s + p]) * bodyRotations[s] : Quaternion.identity;
            var q = new Quaternion[p + 1];
            for (int k = 0; k <= p; k++)
            {
                q[k] = bodyRotations[s + k] * Quaternion.Slerp(Quaternion.identity, correction, (float)k / p);
                if (k > 0 && Quaternion.Dot(q[k], q[k - 1]) < 0f) q[k] = new Quaternion(-q[k].x, -q[k].y, -q[k].z, -q[k].w);
            }
            Curve("RootQ.x", k => q[k].x);
            Curve("RootQ.y", k => q[k].y);
            Curve("RootQ.z", k => q[k].z);
            Curve("RootQ.w", k => q[k].w);

            // like the walk that came before: loops; the walk and turns are root motion, which the avatars don't apply
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = loop;
            settings.loopBlend = false;
            settings.loopBlendOrientation = false;
            settings.loopBlendPositionY = false;
            settings.loopBlendPositionXZ = false;
            settings.keepOriginalOrientation = true;
            settings.keepOriginalPositionY = true;
            settings.keepOriginalPositionXZ = false;
            settings.heightFromFeet = false;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            return clip;
        }
    }
}
