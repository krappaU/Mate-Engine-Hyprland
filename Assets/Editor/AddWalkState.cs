using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Adds the Walk state to the avatars' animator controller (the one the scene's VRM loader uses): in-place walk
/// cycles, entered from Idle while "isWalking" is on, left for Idle when it goes off or for Drag when she is grabbed.
/// Walking moves the window (AvatarWindowHandler.Moves.cs), not the avatar. The state plays the clips in
/// "Assets/MATE ENGINE - Animations/Walks" (made by BvhWalks), one per value of "WalkIndex", in the order of their
/// names. Also Idle -> WindowSit while "isWindowSit" is on: she sits down where she walked to (WindowSit was only
/// reached from Drag, when put on a window). Run from the menu or in batch mode after the clips change:
/// -executeMethod AddWalkState.Run. Running it again changes nothing.
/// </summary>
public static class AddWalkState
{
    const string ControllerPath = "Assets/MATE ENGINE - Animations/AvatarAnimatorControllerV2 1.controller";
    const string WalksDir = "Assets/MATE ENGINE - Animations/Walks";
    const string Parameter = "isWalking";
    const string IndexParameter = "WalkIndex";

    [MenuItem("MateEngine/Add Walk State")]
    public static void Run()
    {
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        var clips = AssetDatabase.FindAssets("t:AnimationClip", new[] { WalksDir })
            .Select(guid => AssetDatabase.LoadAssetAtPath<AnimationClip>(AssetDatabase.GUIDToAssetPath(guid)))
            .Where(c => c != null && c.name.StartsWith("Walk_")).OrderBy(c => c.name, StringComparer.Ordinal).ToArray();
        if (controller == null || clips.Length == 0)
        {
            Debug.LogError($"[AddWalkState] missing {(controller == null ? ControllerPath : "the Walk_* clips in " + WalksDir)}");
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
            Debug.LogError("[AddWalkState] no Idle, Drag or WindowSit state in the base layer");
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

        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        Debug.Log($"[AddWalkState] Walk state in place: {string.Join(", ", clips.Select(c => c.name))}");
    }
}
