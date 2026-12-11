using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

/// <summary>
/// Takes the jumps of KayKit - Character Animations (Kay Lousberg, CC0, kaylousberg.itch.io/kaykit-character-animations)
/// into "Assets/MATE ENGINE - Animations/Jumps":
/// - Jump_Start (crouch and take-off), Jump_Idle (in the air, a loop) and Jump_Land;
/// - its whole jumps, Jump_Full_Short and Jump_Full_Long, cut where her feet leave the ground and touch it again into
///   JumpShort_Start, JumpShort_Air, JumpShort_Land (and JumpLong_*). Their air part keeps her body at the height it
///   took off at (the window carries her along the arc); it is played faster or slower to fit the time in the air.
/// The FBX is not in the repository: download the pack, then run in batch mode
///   -executeMethod KayKitJumps.Run -fbx &lt;...&gt;/Animations/fbx/Rig_Medium/Rig_Medium_MovementBasic.fbx
/// and AddMoveStates.Run if the set of jumps changed. The FBX is imported as a humanoid in a temporary folder, the clips
/// are copied out (with the IK goal curves Unity makes on import) and the folder is removed. Clips keep their GUIDs when
/// taken again.
/// KayKit's chunky characters jump with their arms out at shoulder height, which looks like a T-pose on a human-shaped
/// avatar: the arms are lowered and brought back a little (ArmOffsets, added to the muscle curves); they still swing.
/// </summary>
public static class KayKitJumps
{
    const string OutDir = "Assets/MATE ENGINE - Animations/Jumps";
    const string TempDir = "Assets/ZzKayKitImport";
    static readonly string[] Clips = { "Jump_Start", "Jump_Idle", "Jump_Land" };
    static readonly (string take, string name)[] Whole = { ("Jump_Full_Short", "JumpShort"), ("Jump_Full_Long", "JumpLong") };
    static readonly (string muscle, float offset)[] ArmOffsets = { ("Arm Down-Up", -0.6f), ("Arm Front-Back", -0.3f) };

    [MenuItem("MateEngine/Take KayKit Jumps")]
    public static void RunFromMenu()
    {
        var fbx = EditorUtility.OpenFilePanel("KayKit Rig_Medium_MovementBasic.fbx", "", "fbx");
        if (!string.IsNullOrEmpty(fbx)) Take(fbx);
    }

    public static void Run()
    {
        var args = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(args, "-fbx");
        var fbx = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        if (string.IsNullOrEmpty(fbx) || !File.Exists(fbx))
        {
            Debug.LogError("[KayKitJumps] pass -fbx <Rig_Medium_MovementBasic.fbx>");
            return;
        }
        Take(fbx);
    }

    /// <summary>A clip of a take that plays in place (the trip moves the window).</summary>
    static ModelImporterClipAnimation Clip(TakeInfo take, string name, float firstFrame, float lastFrame, bool loop, bool bakeHeight) => new()
    {
        name = name,
        takeName = take.name,
        firstFrame = firstFrame,
        lastFrame = lastFrame,
        loopTime = loop,
        // her height comes from the clip (crouch, take-off, landing): baked into the pose; not in the air of a whole
        // jump, where the window makes the arc. Along the ground and her turning are root motion, which the avatars
        // don't apply
        lockRootHeightY = bakeHeight,
        keepOriginalPositionY = true,
        lockRootRotation = true,
        keepOriginalOrientation = true,
        lockRootPositionXZ = false,
    };

    static void Take(string fbx)
    {
        Directory.CreateDirectory(TempDir);
        Directory.CreateDirectory(OutDir);
        string temp = $"{TempDir}/MovementBasic.fbx";
        try
        {
            File.Copy(fbx, temp, true);
            AssetDatabase.ImportAsset(temp, ImportAssetOptions.ForceSynchronousImport);
            var importer = (ModelImporter)AssetImporter.GetAtPath(temp);
            importer.animationType = ModelImporterAnimationType.Human;
            importer.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
            importer.importAnimation = true;
            importer.SaveAndReimport();

            var takes = importer.importedTakeInfos;
            TakeInfo? TakeNamed(string name) => takes.Any(t => t.name == name) ? takes.First(t => t.name == name) : null;
            float First(TakeInfo t) => t.startTime * t.sampleRate;
            float Last(TakeInfo t) => t.stopTime * t.sampleRate;

            // first the whole jumps as they are, to find where they leave the ground and land
            var clips = Clips.Select(TakeNamed).Where(t => t != null).Select(t => t.Value)
                .Select(t => Clip(t, t.name, First(t), Last(t), t.name == "Jump_Idle", true)).ToList();
            foreach (var (takeName, _) in Whole)
                if (TakeNamed(takeName) is { } t) clips.Add(Clip(t, t.name, First(t), Last(t), false, true));
            importer.clipAnimations = clips.ToArray();
            importer.SaveAndReimport();

            var avatar = AssetDatabase.LoadAllAssetsAtPath(temp).OfType<Avatar>().FirstOrDefault();
            if (avatar == null || !avatar.isHuman)
            {
                Debug.LogError("[KayKitJumps] Unity did not make a humanoid of the rig");
                return;
            }
            var names = new List<string>(Clips);
            var cut = clips.Where(c => Clips.Contains(c.name)).ToList();
            foreach (var (takeName, name) in Whole)
            {
                var whole = LoadClip(temp, takeName);
                if (whole == null || TakeNamed(takeName) is not { } t)
                {
                    Debug.LogError($"[KayKitJumps] no {takeName} in the FBX");
                    continue;
                }
                if (!Airborne(temp, whole, out float off, out float on))
                {
                    Debug.LogError($"[KayKitJumps] {takeName}: her feet don't leave the ground");
                    continue;
                }
                float takeOff = First(t) + off * t.sampleRate, landing = First(t) + on * t.sampleRate;
                Debug.Log($"[KayKitJumps] {takeName}: {whole.length:0.00} s, off the ground {off:0.00}-{on:0.00} s");
                cut.Add(Clip(t, $"{name}_Start", First(t), takeOff, false, true));
                cut.Add(Clip(t, $"{name}_Air", takeOff, landing, false, false));
                cut.Add(Clip(t, $"{name}_Land", landing, Last(t), false, true));
                names.AddRange(new[] { $"{name}_Start", $"{name}_Air", $"{name}_Land" });
            }
            importer.clipAnimations = cut.ToArray();
            importer.SaveAndReimport();

            foreach (var name in names)
            {
                var clip = LoadClip(temp, name);
                if (clip == null)
                {
                    Debug.LogError($"[KayKitJumps] no {name} in the FBX");
                    continue;
                }
                var copy = new AnimationClip();
                EditorUtility.CopySerialized(clip, copy);
                copy.name = name;
                LowerArms(copy);
                string path = $"{OutDir}/{name}.anim";
                var existing = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                if (existing != null)
                {
                    EditorUtility.CopySerialized(copy, existing);
                    EditorUtility.SetDirty(existing);
                }
                else
                    AssetDatabase.CreateAsset(copy, path);
                Debug.Log($"[KayKitJumps] {path}: {clip.length:0.00} s, {Describe(temp, clip)}");
            }
            AssetDatabase.SaveAssets();
        }
        finally
        {
            AssetDatabase.DeleteAsset(TempDir);
        }
    }

    static AnimationClip LoadClip(string fbxPath, string name) =>
        AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<AnimationClip>().FirstOrDefault(c => c.name == name);

    static void LowerArms(AnimationClip clip)
    {
        foreach (var binding in AnimationUtility.GetCurveBindings(clip))
        {
            if (binding.type != typeof(Animator)) continue;
            foreach (var (muscle, offset) in ArmOffsets)
            {
                if (binding.propertyName != "Left " + muscle && binding.propertyName != "Right " + muscle) continue;
                var curve = AnimationUtility.GetEditorCurve(clip, binding);
                var keys = curve.keys;
                for (int k = 0; k < keys.Length; k++) keys[k].value += offset;
                curve.keys = keys;
                AnimationUtility.SetEditorCurve(clip, binding, curve);
            }
        }
    }

    /// <summary>Plays <paramref name="clip"/> on the FBX's own model, calling <paramref name="sample"/> every 1/60 s.</summary>
    static void Sample(string fbxPath, AnimationClip clip, Action<float, Animator> sample)
    {
        var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
        var go = UnityEngine.Object.Instantiate(model);
        var graph = PlayableGraph.Create("KayKitJumps");
        try
        {
            var animator = go.GetComponent<Animator>() ?? go.AddComponent<Animator>();
            animator.applyRootMotion = false;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            var output = AnimationPlayableOutput.Create(graph, "out", animator);
            var playable = AnimationClipPlayable.Create(graph, clip);
            playable.SetApplyFootIK(false);
            output.SetSourcePlayable(playable);
            graph.Play();
            animator.Rebind();
            playable.SetTime(0);
            graph.Evaluate(0f);
            const float step = 1f / 60f;
            for (float t = 0f; ; t += step)
            {
                sample(t, animator);
                if (t + step > clip.length) break;
                graph.Evaluate(step);
            }
        }
        finally
        {
            graph.Destroy();
            UnityEngine.Object.DestroyImmediate(go);
        }
    }

    /// <summary>When both feet leave the ground (<paramref name="off"/>) and one touches it again (<paramref name="on"/>).</summary>
    static bool Airborne(string fbxPath, AnimationClip clip, out float off, out float on)
    {
        float ground = float.NaN, a = -1f, b = -1f;
        Sample(fbxPath, clip, (t, animator) =>
        {
            float lowest = Mathf.Min(animator.GetBoneTransform(HumanBodyBones.LeftFoot).position.y,
                animator.GetBoneTransform(HumanBodyBones.RightFoot).position.y);
            if (float.IsNaN(ground)) ground = lowest;
            // (a few centimetres on the medium rig: its hips are 0.39 m up)
            const float clear = 0.04f;
            if (a < 0f && lowest > ground + clear) a = t;
            else if (a >= 0f && b < 0f && lowest <= ground + clear) b = t;
        });
        off = a;
        on = b;
        return a > 0f && b > a;
    }

    /// <summary>How high her hips are through the clip (on the FBX's own model), for checking the take-off and landing.</summary>
    static string Describe(string fbxPath, AnimationClip clip)
    {
        var line = "hips/foot height:";
        int n = 0;
        int every = Mathf.Max(1, Mathf.RoundToInt(clip.length * 60f / 8f));
        Sample(fbxPath, clip, (t, animator) =>
        {
            if (n++ % every != 0) return;
            line += $" {animator.GetBoneTransform(HumanBodyBones.Hips).position.y:0.00}/" +
                    $"{animator.GetBoneTransform(HumanBodyBones.LeftFoot).position.y:0.00}";
        });
        return line;
    }
}
