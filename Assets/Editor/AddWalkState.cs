using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Adds the Walk state to the avatars' animator controller (the one the scene's VRM loader uses): an in-place walk
/// cycle, entered from Idle while "isWalking" is on, left for Idle when it goes off or for Drag when she is grabbed.
/// Walking moves the window (AvatarWindowHandler.Moves.cs), not the avatar. Run once from the menu or in batch mode:
/// -executeMethod AddWalkState.Run. Running it again changes nothing.
/// </summary>
public static class AddWalkState
{
    const string ControllerPath = "Assets/MATE ENGINE - Animations/AvatarAnimatorControllerV2 1.controller";
    const string ClipPath = "Assets/UMotionExamples/Exported Animations/WalkRM.anim";
    const string Parameter = "isWalking";

    [MenuItem("MateEngine/Add Walk State")]
    public static void Run()
    {
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(ClipPath);
        if (controller == null || clip == null)
        {
            Debug.LogError($"[AddWalkState] missing {(controller == null ? ControllerPath : ClipPath)}");
            return;
        }
        if (controller.parameters.All(p => p.name != Parameter))
            controller.AddParameter(Parameter, AnimatorControllerParameterType.Bool);

        var machine = controller.layers[0].stateMachine;
        AnimatorState Find(string name) => machine.states.Select(s => s.state).FirstOrDefault(s => s.name == name);
        var idle = Find("Idle");
        var drag = Find("Drag");
        if (idle == null || drag == null)
        {
            Debug.LogError("[AddWalkState] no Idle or Drag state in the base layer");
            return;
        }
        var walk = Find("Walk");
        if (walk == null)
        {
            var idlePos = machine.states.First(s => s.state == idle).position;
            walk = machine.AddState("Walk", idlePos + new Vector3(0f, 120f, 0f));
        }
        walk.motion = clip;
        walk.writeDefaultValues = idle.writeDefaultValues;

        AnimatorStateTransition Transition(AnimatorState from, AnimatorState to)
        {
            var t = from.transitions.FirstOrDefault(x => x.destinationState == to) ?? from.AddTransition(to);
            t.hasExitTime = false;
            t.hasFixedDuration = true;
            t.duration = 0.2f;
            t.conditions = new AnimatorCondition[0];
            return t;
        }
        Transition(idle, walk).AddCondition(AnimatorConditionMode.If, 0f, Parameter);
        Transition(walk, idle).AddCondition(AnimatorConditionMode.IfNot, 0f, Parameter);
        Transition(walk, drag).AddCondition(AnimatorConditionMode.If, 0f, "isDragging");

        EditorUtility.SetDirty(controller);
        AssetDatabase.SaveAssets();
        Debug.Log("[AddWalkState] Walk state in place");
    }
}
