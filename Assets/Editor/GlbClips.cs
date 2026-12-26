using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Turns Mesh2Motion's human animations (glTF binary, CC0, github.com/Mesh2Motion/mesh2motion-app,
/// static/assets/human/animations) into humanoid clips in "Assets/MATE ENGINE - Animations/Hang": hanging from an
/// edge by both hands (Hang_Ledge), the Hang state's. (Its rope hang holds the rope's lower end in front of her
/// face: without a rope, it looks wrong under a bar.) The GLB files are not in the repository; download them, then
/// run in batch mode:
///   -executeMethod GlbClips.Run -glbDir &lt;folder with ledge-hang.glb&gt;
/// then AddMoveStates.Run.
///
/// How: the files' skeleton (Unreal-style names: pelvis, spine_01, upperarm_l...) rests in a T-pose, facing +Z. It is
/// built in Unity as it is (glTF is right-handed: X is mirrored), made a humanoid, posed frame by frame with the
/// animation's bone rotations, and read back as humanoid muscles (HumanPoseHandler), fingers included. The clips have
/// no IK goal curves: IKFix must not pin the feet in the states that play them (it skips the Hang states).
/// </summary>
public static class GlbClips
{
    const string OutDir = "Assets/MATE ENGINE - Animations/Hang";
    const float FrameRate = 30f;

    /// <summary>The files taken: the clip made of each, and whether it loops.</summary>
    static readonly (string file, string clip, bool loop)[] Files =
    {
        ("ledge-hang.glb", "Hang_Ledge", true),
    };

    /// <summary>
    /// Changes to a clip's pose (muscle: value -> value). The ledge hang is made for a realistic body: its head, turned
    /// to one side between arms straight up, went through the sleeves of anime models (big heads, hair, ears). So she
    /// looks ahead, her head somewhat forward, her arms a bit further apart and back, her hands turned back by as much.
    /// </summary>
    public static float Adjust(string clip, string muscle, float value) => clip != "Hang_Ledge" ? value : muscle switch
    {
        "Head Turn Left-Right" => 0f,
        "Neck Nod Down-Up" => value - 0.4f,
        "Left Arm Down-Up" or "Right Arm Down-Up" => value - 0.15f,
        "Left Arm Front-Back" or "Right Arm Front-Back" => value + 0.12f,
        "Left Hand In-Out" or "Right Hand In-Out" => value - 0.25f,
        _ => value,
    };

    /// <summary>The skeleton's bones and the humanoid bones they are.</summary>
    static readonly (string node, HumanBodyBones bone)[] Map =
    {
        ("pelvis", HumanBodyBones.Hips), ("spine_01", HumanBodyBones.Spine), ("spine_02", HumanBodyBones.Chest),
        ("spine_03", HumanBodyBones.UpperChest), ("neck_01", HumanBodyBones.Neck), ("head", HumanBodyBones.Head),
        ("clavicle_l", HumanBodyBones.LeftShoulder), ("upperarm_l", HumanBodyBones.LeftUpperArm),
        ("lowerarm_l", HumanBodyBones.LeftLowerArm), ("hand_l", HumanBodyBones.LeftHand),
        ("clavicle_r", HumanBodyBones.RightShoulder), ("upperarm_r", HumanBodyBones.RightUpperArm),
        ("lowerarm_r", HumanBodyBones.RightLowerArm), ("hand_r", HumanBodyBones.RightHand),
        ("thigh_l", HumanBodyBones.LeftUpperLeg), ("calf_l", HumanBodyBones.LeftLowerLeg), ("foot_l", HumanBodyBones.LeftFoot),
        ("ball_l", HumanBodyBones.LeftToes),
        ("thigh_r", HumanBodyBones.RightUpperLeg), ("calf_r", HumanBodyBones.RightLowerLeg), ("foot_r", HumanBodyBones.RightFoot),
        ("ball_r", HumanBodyBones.RightToes),
        ("thumb_01_l", HumanBodyBones.LeftThumbProximal), ("thumb_02_l", HumanBodyBones.LeftThumbIntermediate), ("thumb_03_l", HumanBodyBones.LeftThumbDistal),
        ("index_01_l", HumanBodyBones.LeftIndexProximal), ("index_02_l", HumanBodyBones.LeftIndexIntermediate), ("index_03_l", HumanBodyBones.LeftIndexDistal),
        ("middle_01_l", HumanBodyBones.LeftMiddleProximal), ("middle_02_l", HumanBodyBones.LeftMiddleIntermediate), ("middle_03_l", HumanBodyBones.LeftMiddleDistal),
        ("ring_01_l", HumanBodyBones.LeftRingProximal), ("ring_02_l", HumanBodyBones.LeftRingIntermediate), ("ring_03_l", HumanBodyBones.LeftRingDistal),
        ("pinky_01_l", HumanBodyBones.LeftLittleProximal), ("pinky_02_l", HumanBodyBones.LeftLittleIntermediate), ("pinky_03_l", HumanBodyBones.LeftLittleDistal),
        ("thumb_01_r", HumanBodyBones.RightThumbProximal), ("thumb_02_r", HumanBodyBones.RightThumbIntermediate), ("thumb_03_r", HumanBodyBones.RightThumbDistal),
        ("index_01_r", HumanBodyBones.RightIndexProximal), ("index_02_r", HumanBodyBones.RightIndexIntermediate), ("index_03_r", HumanBodyBones.RightIndexDistal),
        ("middle_01_r", HumanBodyBones.RightMiddleProximal), ("middle_02_r", HumanBodyBones.RightMiddleIntermediate), ("middle_03_r", HumanBodyBones.RightMiddleDistal),
        ("ring_01_r", HumanBodyBones.RightRingProximal), ("ring_02_r", HumanBodyBones.RightRingIntermediate), ("ring_03_r", HumanBodyBones.RightRingDistal),
        ("pinky_01_r", HumanBodyBones.RightLittleProximal), ("pinky_02_r", HumanBodyBones.RightLittleIntermediate), ("pinky_03_r", HumanBodyBones.RightLittleDistal),
    };

    [MenuItem("MateEngine/Convert Mesh2Motion GLB Clips")]
    public static void RunFromMenu()
    {
        var dir = EditorUtility.OpenFolderPanel("Folder with Mesh2Motion's GLB animations", "", "");
        if (!string.IsNullOrEmpty(dir)) Convert(dir);
    }

    public static void Run()
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "-glbDir");
        var dir = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
        {
            Debug.LogError("[GlbClips] pass -glbDir <folder with the GLB files>");
            return;
        }
        Convert(dir);
    }

    static void Convert(string dir)
    {
        Directory.CreateDirectory(OutDir);
        foreach (var (file, clipName, loop) in Files)
        {
            var path = Path.Combine(dir, file);
            if (!File.Exists(path))
            {
                Debug.LogWarning($"[GlbClips] no {path}");
                continue;
            }
            try
            {
                var glb = Glb.Load(path);
                var clip = MakeClip(glb, clipName, loop);
                var asset = $"{OutDir}/{clipName}.anim";
                Save(clip, asset);
                Debug.Log($"[GlbClips] {asset}: {file} ({clip.length:0.00} s)");
            }
            catch (Exception e)
            {
                Debug.LogError($"[GlbClips] {file}: {e}");
            }
        }
        AssetDatabase.SaveAssets();
    }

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

    // glTF is right-handed, Y up, a character facing +Z has her left at +X; Unity is left-handed
    static Vector3 ToUnity(Vector3 v) => new(-v.x, v.y, v.z);
    static Quaternion ToUnity(Quaternion q) => new(q.x, -q.y, -q.z, q.w);

    // ------------------------------------------------------------------------------------------------ GLB

    class Node
    {
        public string Name;
        public Vector3 T;
        public Quaternion R = Quaternion.identity;
        public int[] Children = Array.Empty<int>();
    }

    class Channel
    {
        public int Node;
        public string Path;     // "translation" or "rotation"
        public float[] Times;
        public float[] Values;  // 3 or 4 per time
        public bool Step;
    }

    class Glb
    {
        public Node[] Nodes;
        public List<Channel> Channels = new();
        public float Length;

        public static Glb Load(string path)
        {
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length < 20 || BitConverter.ToUInt32(bytes, 0) != 0x46546C67) throw new FormatException("not a glTF binary");
            int jsonLength = BitConverter.ToInt32(bytes, 12);
            var json = JObject.Parse(Encoding.UTF8.GetString(bytes, 20, jsonLength));
            int binStart = 20 + jsonLength + 8;
            var accessors = (JArray)json["accessors"];
            var views = (JArray)json["bufferViews"];

            // each buffer view's bytes: from the binary chunk, or decompressed (EXT_meshopt_compression)
            var viewBytes = new Dictionary<int, (byte[] data, int offset, int stride)>();
            (byte[] data, int offset, int stride) View(int index)
            {
                if (viewBytes.TryGetValue(index, out var known)) return known;
                var view = views[index];
                var meshopt = view["extensions"]?["EXT_meshopt_compression"];
                if (meshopt != null)
                {
                    if ((string)meshopt["mode"] != "ATTRIBUTES") throw new FormatException($"meshopt mode {meshopt["mode"]}");
                    int stride = (int)meshopt["byteStride"], count = (int)meshopt["count"];
                    var data = Meshopt.DecodeVertexBuffer(bytes, binStart + ((int?)meshopt["byteOffset"] ?? 0), (int)meshopt["byteLength"], count, stride);
                    switch ((string)meshopt["filter"])
                    {
                        case "QUATERNION": Meshopt.FilterQuaternion(data, count); break;
                        case "EXPONENTIAL": Meshopt.FilterExponential(data, count * stride / 4); break;
                        case null: break;
                        case var f: throw new FormatException($"meshopt filter {f}");
                    }
                    return viewBytes[index] = (data, 0, stride);
                }
                return viewBytes[index] = (bytes, binStart + ((int?)view["byteOffset"] ?? 0), (int?)view["byteStride"] ?? 0);
            }

            float[] Floats(int index)
            {
                var a = accessors[index];
                int component = (int)a["componentType"];
                int componentSize = component switch { 5126 => 4, 5122 => 2, 5120 => 1, _ => throw new FormatException($"component type {component}") };
                bool normalized = (bool?)a["normalized"] ?? false;
                if (component != 5126 && !normalized) throw new FormatException("integer accessors are read only normalized");
                int size = (string)a["type"] switch { "SCALAR" => 1, "VEC3" => 3, "VEC4" => 4, var t => throw new FormatException($"accessor type {t}") };
                int count = (int)a["count"];
                var (data, viewOffset, viewStride) = View((int)a["bufferView"]);
                int offset = viewOffset + ((int?)a["byteOffset"] ?? 0);
                int stride = viewStride > 0 ? viewStride : size * componentSize;
                var result = new float[count * size];
                for (int i = 0; i < count; i++)
                    for (int k = 0; k < size; k++)
                    {
                        int at = offset + i * stride + k * componentSize;
                        result[i * size + k] = component switch
                        {
                            5126 => BitConverter.ToSingle(data, at),
                            5122 => Mathf.Max(BitConverter.ToInt16(data, at) / 32767f, -1f),
                            _ => Mathf.Max((sbyte)data[at] / 127f, -1f),
                        };
                    }
                return result;
            }

            var glb = new Glb();
            glb.Nodes = ((JArray)json["nodes"]).Select(n =>
            {
                var t = n["translation"]?.Select(v => (float)v).ToArray();
                var r = n["rotation"]?.Select(v => (float)v).ToArray();
                return new Node
                {
                    Name = (string)n["name"],
                    T = t != null ? new Vector3(t[0], t[1], t[2]) : Vector3.zero,
                    R = r != null ? new Quaternion(r[0], r[1], r[2], r[3]) : Quaternion.identity,
                    Children = n["children"]?.Select(c => (int)c).ToArray() ?? Array.Empty<int>(),
                };
            }).ToArray();
            var animation = json["animations"]?[0] ?? throw new FormatException("no animation");
            var samplers = (JArray)animation["samplers"];
            foreach (var c in (JArray)animation["channels"])
            {
                string p = (string)c["target"]["path"];
                if (p != "translation" && p != "rotation") continue;
                var s = samplers[(int)c["sampler"]];
                var channel = new Channel
                {
                    Node = (int)c["target"]["node"],
                    Path = p,
                    Times = Floats((int)s["input"]),
                    Values = Floats((int)s["output"]),
                    Step = (string)s["interpolation"] == "STEP",
                };
                int size = p == "rotation" ? 4 : 3;
                // (a cubic spline keeps an in-tangent, the value and an out-tangent per time: the value is the middle)
                if ((string)s["interpolation"] == "CUBICSPLINE")
                    channel.Values = Enumerable.Range(0, channel.Times.Length)
                        .SelectMany(i => Enumerable.Range(0, size).Select(k => channel.Values[(i * 3 + 1) * size + k])).ToArray();
                glb.Channels.Add(channel);
                glb.Length = Mathf.Max(glb.Length, channel.Times.Last());
            }
            return glb;
        }
    }

    /// <summary>
    /// meshoptimizer's vertex codec (version 0) and its filters, as glTF's EXT_meshopt_compression uses them
    /// (github.com/zeux/meshoptimizer, vertexcodec.cpp and vertexfilter.cpp): the files keep their animations so.
    /// </summary>
    static class Meshopt
    {
        public static byte[] DecodeVertexBuffer(byte[] src, int start, int length, int count, int stride)
        {
            if (length < 1 + stride || src[start] != 0xA0) throw new FormatException("not meshopt vertex data (version 0)");
            int end = start + length;
            var last = new byte[stride];
            Array.Copy(src, end - stride, last, 0, stride);
            var output = new byte[count * stride];
            int blockSize = Math.Min((8192 / stride) & ~15, 256);
            int pos = start + 1;
            var group = new byte[256];
            for (int first = 0; first < count; first += blockSize)
            {
                int n = Math.Min(blockSize, count - first);
                int aligned = (n + 15) & ~15;
                for (int k = 0; k < stride; k++)
                {
                    pos = DecodeBytes(src, pos, group, aligned);
                    byte p = last[k];
                    for (int i = 0; i < n; i++)
                    {
                        int v = group[i];
                        p = (byte)(((v >> 1) ^ -(v & 1)) + p); // zigzag delta from the vertex before
                        output[(first + i) * stride + k] = p;
                    }
                    last[k] = p;
                }
            }
            if (end - pos != Math.Max(32, stride)) throw new FormatException("meshopt vertex data has a bad length");
            return output;
        }

        /// <summary>Bytes in groups of 16: a 2-bit header per group says 0, 2 or 4 bits each (all ones: a byte follows), or raw.</summary>
        static int DecodeBytes(byte[] src, int pos, byte[] output, int size)
        {
            int headerSize = (size / 16 + 3) / 4;
            int header = pos;
            pos += headerSize;
            for (int i = 0; i < size; i += 16)
            {
                int g = i / 16;
                int mode = (src[header + g / 4] >> (g % 4 * 2)) & 3;
                if (mode == 0)
                {
                    Array.Clear(output, i, 16);
                    continue;
                }
                if (mode == 3)
                {
                    Array.Copy(src, pos, output, i, 16);
                    pos += 16;
                    continue;
                }
                int bits = mode == 1 ? 2 : 4, packed = 16 * bits / 8, extra = pos + packed, k = 0, max = (1 << bits) - 1;
                for (int j = 0; j < packed; j++)
                {
                    int b = src[pos + j];
                    for (int m = 0; m < 8 / bits; m++, k++)
                    {
                        int enc = (b >> (8 - bits * (m + 1))) & max;
                        output[i + k] = enc == max ? src[extra++] : (byte)enc;
                    }
                }
                pos = extra;
            }
            return pos;
        }

        /// <summary>Quaternions as 4 shorts: three components and the index of the largest one, which is rebuilt.</summary>
        public static void FilterQuaternion(byte[] data, int count)
        {
            float scale = 1f / Mathf.Sqrt(2f);
            var q = new short[4];
            for (int i = 0; i < count; i++)
            {
                for (int c = 0; c < 4; c++) q[c] = BitConverter.ToInt16(data, i * 8 + c * 2);
                float ss = scale / (q[3] | 3);
                float x = q[0] * ss, y = q[1] * ss, z = q[2] * ss;
                float w = Mathf.Sqrt(Mathf.Max(0f, 1f - x * x - y * y - z * z));
                short R(float f) => (short)(int)(f * 32767f + (f >= 0f ? 0.5f : -0.5f));
                int qc = q[3] & 3;
                var o = new short[4];
                o[(qc + 1) & 3] = R(x);
                o[(qc + 2) & 3] = R(y);
                o[(qc + 3) & 3] = R(z);
                o[qc] = R(w);
                for (int c = 0; c < 4; c++) BitConverter.GetBytes(o[c]).CopyTo(data, i * 8 + c * 2);
            }
        }

        /// <summary>Floats as a signed 24-bit mantissa and an 8-bit exponent.</summary>
        public static void FilterExponential(byte[] data, int values)
        {
            for (int i = 0; i < values; i++)
            {
                uint v = BitConverter.ToUInt32(data, i * 4);
                int e = (sbyte)(v >> 24);
                int m = (int)(v << 8) >> 8;
                BitConverter.GetBytes((float)(m * Math.Pow(2, e))).CopyTo(data, i * 4);
            }
        }
    }

    /// <summary>A channel's value at <paramref name="time"/> (in glTF space).</summary>
    static Vector4 Sample(Channel c, float time)
    {
        int size = c.Path == "rotation" ? 4 : 3;
        Vector4 At(int i) => new(c.Values[i * size], c.Values[i * size + 1], c.Values[i * size + 2], size == 4 ? c.Values[i * size + 3] : 0f);
        int n = c.Times.Length;
        if (time <= c.Times[0] || n == 1) return At(0);
        if (time >= c.Times[n - 1]) return At(n - 1);
        int k = Array.FindIndex(c.Times, t => t > time) - 1;
        if (c.Step) return At(k);
        float u = (time - c.Times[k]) / Mathf.Max(1e-6f, c.Times[k + 1] - c.Times[k]);
        if (size == 3) return Vector4.Lerp(At(k), At(k + 1), u);
        var a = At(k);
        var b = At(k + 1);
        var q = Quaternion.Slerp(new Quaternion(a.x, a.y, a.z, a.w), new Quaternion(b.x, b.y, b.z, b.w), u);
        return new Vector4(q.x, q.y, q.z, q.w);
    }

    // ------------------------------------------------------------------------------------------------ the clip

    static bool IsFinger(string muscle) =>
        muscle.Contains("Thumb") || muscle.Contains("Index") || muscle.Contains("Middle") || muscle.Contains("Ring") || muscle.Contains("Little");

    /// <summary>"Left Index 2 Stretched" is "LeftHand.Index.2 Stretched" in a clip.</summary>
    static string CurveName(string muscle)
    {
        if (!IsFinger(muscle)) return muscle;
        var parts = muscle.Split(' ');
        return $"{parts[0]}Hand.{parts[1]}.{string.Join(" ", parts.Skip(2))}";
    }

    static AnimationClip MakeClip(Glb glb, string name, bool loop)
    {
        // the skeleton as it rests (a T-pose), mirrored into Unity's space, as a humanoid
        var root = new GameObject("GlbClips skeleton");
        try
        {
            var transforms = glb.Nodes.Select(n => new GameObject(n.Name).transform).ToArray();
            var parented = new bool[glb.Nodes.Length];
            for (int i = 0; i < glb.Nodes.Length; i++)
                foreach (int c in glb.Nodes[i].Children)
                {
                    transforms[c].SetParent(transforms[i], false);
                    parented[c] = true;
                }
            for (int i = 0; i < glb.Nodes.Length; i++)
            {
                if (!parented[i]) transforms[i].SetParent(root.transform, false);
                transforms[i].localPosition = ToUnity(glb.Nodes[i].T);
                transforms[i].localRotation = ToUnity(glb.Nodes[i].R);
            }
            var byName = new Dictionary<string, Transform>();
            foreach (var t in transforms) byName.TryAdd(t.name, t);
            var missing = Map.Where(m => !byName.ContainsKey(m.node)).Select(m => m.node).ToList();
            if (missing.Count > 0) throw new FormatException($"no bones {string.Join(", ", missing)}");

            var description = new HumanDescription
            {
                human = Map.Select(m => new HumanBone
                {
                    boneName = m.node,
                    humanName = HumanTrait.BoneName[(int)m.bone],
                    limit = new HumanLimit { useDefaultValues = true },
                }).ToArray(),
                skeleton = new[] { root.transform }.Concat(transforms).Select(t => new SkeletonBone
                {
                    name = t.name,
                    position = t.localPosition,
                    rotation = t.localRotation,
                    scale = t.localScale,
                }).ToArray(),
                upperArmTwist = 0.5f, lowerArmTwist = 0.5f, upperLegTwist = 0.5f, lowerLegTwist = 0.5f,
                armStretch = 0.05f, legStretch = 0.05f, feetSpacing = 0f, hasTranslationDoF = false,
            };
            var avatar = AvatarBuilder.BuildHumanAvatar(root, description);
            if (!avatar.isValid || !avatar.isHuman) throw new FormatException("Unity did not accept the skeleton as a humanoid");
            var handler = new HumanPoseHandler(avatar, root.transform);
            var pose = new HumanPose();
            // the toes' ends: how far below the floor (y 0) they reach (hanging, her toes point down)
            var toeEnds = new[] { "ball_leaf_l", "ball_leaf_r", "ball_l", "ball_r", "foot_l", "foot_r" }
                .Where(byName.ContainsKey).Select(n => byName[n]).ToArray();
            float lowest = float.MaxValue;

            int frames = Mathf.Max(2, Mathf.RoundToInt(glb.Length * FrameRate) + 1);
            var positions = new Vector3[frames];
            var rotations = new Quaternion[frames];
            var muscles = new float[frames][];
            for (int f = 0; f < frames; f++)
            {
                float time = Mathf.Min(glb.Length, f / FrameRate);
                foreach (var c in glb.Channels)
                {
                    var v = Sample(c, time);
                    if (c.Path == "rotation") transforms[c.Node].localRotation = ToUnity(new Quaternion(v.x, v.y, v.z, v.w));
                    else transforms[c.Node].localPosition = ToUnity(new Vector3(v.x, v.y, v.z));
                }
                foreach (var toe in toeEnds) lowest = Mathf.Min(lowest, toe.position.y);
                handler.GetHumanPose(ref pose);
                positions[f] = pose.bodyPosition;
                rotations[f] = pose.bodyRotation;
                muscles[f] = (float[])pose.muscles.Clone();
                if (f > 0 && Quaternion.Dot(rotations[f], rotations[f - 1]) < 0f)
                    rotations[f] = new Quaternion(-rotations[f].x, -rotations[f].y, -rotations[f].z, -rotations[f].w);
            }
            handler.Dispose();
            // feet lower than the floor would be cut off by the window's bottom, which is just under her soles when she
            // stands: the body goes up until her lowest toe is on the floor (body positions are in units of her height
            // scale, which an animator with the avatar knows)
            if (lowest < 0f)
            {
                var animator = root.AddComponent<Animator>();
                animator.avatar = avatar;
                animator.Rebind();
                float scale = animator.humanScale > 0f ? animator.humanScale : byName["pelvis"].position.y;
                for (int f = 0; f < frames; f++) positions[f].y += -lowest / scale;
                Debug.Log($"[GlbClips] {name}: toes {-lowest:0.000} m under the floor: body raised by {-lowest / scale:0.000} (human scale {scale:0.000})");
                UnityEngine.Object.DestroyImmediate(animator);
            }
            UnityEngine.Object.DestroyImmediate(avatar);

            var clip = new AnimationClip { name = name, frameRate = FrameRate };
            int last = frames - 1;
            void Curve(string property, Func<int, float> value)
            {
                var keys = new Keyframe[frames];
                // (a loop: what is left of the difference between its ends is spread over it, so it has no jump)
                for (int k = 0; k < frames; k++)
                    keys[k] = new Keyframe(k / FrameRate, loop ? value(k) - (value(last) - value(0)) * k / last : value(k));
                if (keys.All(key => Mathf.Abs(key.value - keys[0].value) < 1e-5f)) keys = new[] { keys[0], keys[last] };
                var curve = new AnimationCurve(keys);
                for (int k = 0; k < keys.Length; k++)
                {
                    AnimationUtility.SetKeyLeftTangentMode(curve, k, AnimationUtility.TangentMode.ClampedAuto);
                    AnimationUtility.SetKeyRightTangentMode(curve, k, AnimationUtility.TangentMode.ClampedAuto);
                }
                AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), property), curve);
            }
            for (int i = 0; i < HumanTrait.MuscleCount; i++)
            {
                int index = i;
                Curve(CurveName(HumanTrait.MuscleName[i]), f => Adjust(name, HumanTrait.MuscleName[index], muscles[f][index]));
            }
            Curve("RootT.x", f => positions[f].x);
            Curve("RootT.y", f => positions[f].y);
            Curve("RootT.z", f => positions[f].z);
            Curve("RootQ.x", f => rotations[f].x);
            Curve("RootQ.y", f => rotations[f].y);
            Curve("RootQ.z", f => rotations[f].z);
            Curve("RootQ.w", f => rotations[f].w);

            // the height is in the pose (the window places her by her hands), and nothing is root motion
            var settings = AnimationUtility.GetAnimationClipSettings(clip);
            settings.loopTime = loop;
            settings.loopBlend = false;
            settings.keepOriginalOrientation = true;
            settings.keepOriginalPositionY = true;
            settings.keepOriginalPositionXZ = true;
            settings.loopBlendOrientation = true;
            settings.loopBlendPositionY = true;
            settings.loopBlendPositionXZ = true;
            settings.heightFromFeet = false;
            AnimationUtility.SetAnimationClipSettings(clip, settings);
            return clip;
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(root);
        }
    }
}
