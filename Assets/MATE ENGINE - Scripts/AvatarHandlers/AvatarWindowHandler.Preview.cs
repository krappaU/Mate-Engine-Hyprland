using System;
using System.Collections;
using System.Linq;
using UnityEngine;

/// <summary>
/// Settings > Animations' previews: a walk (in place, turned sideways), a sit pose (switched to while she sits; while
/// she stands, shown where she is for a few seconds) and the jump (a hop where she stands). Idles are
/// AvatarAnimatorController.PreviewIdle.
/// </summary>
public partial class AvatarWindowHandler
{
    Coroutine _preview;
    // a walk preview: which way she faced
    Quaternion? _previewFront;
    static readonly int windowSitState = Animator.StringToHash("Base Layer.WindowSit");
    const float SitPreviewSeconds = 3.5f;

    /// <summary>She is showing a preview (no trips meanwhile).</summary>
    public bool Previewing => _preview != null;

    /// <summary>She stands by herself (not sitting, held, on a trip or in a preview): a walk or the jump can show.</summary>
    public bool CanPreviewStanding => animator != null && controller != null && _trip == null && _preview == null && _push == null && _lean == null && _squeeze == null && !IsEating &&
                                      snappedHWND == IntPtr.Zero && !controller.isDragging && !animator.IsInTransition(0) &&
                                      animator.GetCurrentAnimatorStateInfo(0).IsName("Idle");

    /// <summary>She sits, and a pose can be switched to.</summary>
    public bool CanPreviewSitPose => IsSitting && !IsEating && _poseSwitch == null && !animator.IsInTransition(0);

    /// <summary>Doing something from the Idle state (or about to: the animator shows it a frame later): not the time for another idle.</summary>
    public bool Occupied => _trip != null || _preview != null || Gesturing || Stalking || Pushing || Leaning || IsSqueezed || IsEating || Time.frameCount - _gestureFrame <= 1;

    /// <summary>The model is switched off: that stops the coroutines without their ends.</summary>
    void EndPreview()
    {
        _sittingWave = null;
        if (_preview == null) return;
        StopCoroutine(_preview);
        _preview = null;
        if (animator == null) return;
        if (_previewFront is { } front) animator.transform.rotation = front;
        _previewFront = null;
        animator.SetBool(isWalkingParam, false);
        if (controller == null || !controller.isDancing) animator.SetBool("isDancing", false);
    }

    public bool PreviewWalk(string clip)
    {
        if (!CanPreviewStanding || !HasWalk) return false;
        int index = WalkNames().IndexOf(clip);
        if (index < 0) return false;
        _preview = StartCoroutine(WalkPreview(index));
        return true;
    }

    IEnumerator WalkPreview(int index)
    {
        var front = animator.transform.rotation;
        _previewFront = front;
        // turned as on a trip to the right (steps to the side: facing the user)
        var side = GaitRotation(GaitOf(WalkNames()[index]), 1f, front);
        animator.SetFloat(walkIndexParam, index);
        animator.SetBool(isWalkingParam, true);
        // turned, a few steps in place, turned back
        const float turn = TurnSeconds, walk = 3f;
        for (float t = 0f; t < walk + turn; t += Time.unscaledDeltaTime)
        {
            if (controller.isDragging || _trip != null) break;
            if (t >= walk) animator.SetBool(isWalkingParam, false);
            float u = t < turn ? t / turn : t > walk ? 1f - (t - walk) / turn : 1f;
            animator.transform.rotation = Quaternion.Slerp(front, side, u * u * (3f - 2f * u));
            yield return null;
        }
        animator.SetBool(isWalkingParam, false);
        animator.transform.rotation = front;
        _previewFront = null;
        _preview = null;
    }

    public bool PreviewSitPose(string clip)
    {
        var entry = AnimationPrefs.Animations.sitPoses.Find(e => e.clip == clip);
        if (entry == null) return false;
        if (!IsSitting)
        {
            // standing: the pose where she is, then back to standing
            if (!CanPreviewStanding) return false;
            _preview = StartCoroutine(SitPreview(entry.index));
            return true;
        }
        if (!CanPreviewSitPose) return false;
        string from = CurrentSitClip();
        if (from == null || from == clip) return from != null;
        // like a switch to another pose (blended, then settled on the edge)
        _poseSwitch = new PoseSwitch { From = from, Random = true };
        BeginPoseBlend();
        animator.SetFloat(windowSitIndexParam, entry.index);
        _poseSwitch.Steps++;
        _poseSwitch.StepFrame = Time.frameCount;
        return true;
    }

    IEnumerator SitPreview(int index)
    {
        // WindowSit goes to Drag as soon as isWindowSit is off (that's how she gets up when grabbed): it stays on
        // meanwhile; wasSitting too, so the handler doesn't pick a pose of its own for it
        wasSitting = true;
        animator.SetBool("isWindowSit", true);
        animator.SetFloat(windowSitIndexParam, index);
        animator.CrossFadeInFixedTime(windowSitState, 0.3f);
        for (float t = 0f; t < SitPreviewSeconds; t += Time.unscaledDeltaTime)
        {
            if (controller.isDragging || snappedHWND != IntPtr.Zero || _trip != null) break;
            yield return null;
        }
        if (snappedHWND == IntPtr.Zero)
        {
            animator.SetBool("isWindowSit", false);
            wasSitting = false;
            if (!controller.isDragging && _trip == null) animator.CrossFadeInFixedTime(idleState, 0.35f);
        }
        _preview = null;
    }

    /// <summary>Gesture <paramref name="clip"/> where she stands.</summary>
    public bool PreviewGesture(string clip)
    {
        var gesture = AnimationPrefs.Animations.gestures.Find(g => g.clip == clip);
        // (sitting: the one-handed waves, with her right arm)
        return IsSitting ? gesture != null && SittingWaveKinds.Contains(gesture.kind) && WaveSitting(gesture) : PlayGesture(gesture);
    }

    static readonly int danceState = Animator.StringToHash("Base Layer.Dance");
    const float DancePreviewSeconds = 6f;

    /// <summary>Dance <paramref name="index"/> (a DanceIndex) where she stands, for a few seconds.</summary>
    public bool PreviewDance(int index)
    {
        if (!CanPreviewStanding || controller.isDancing) return false;
        _preview = StartCoroutine(DancePreview(index));
        return true;
    }

    IEnumerator DancePreview(int index)
    {
        // (Dance goes back to Idle as soon as isDancing is off)
        animator.SetFloat("DanceIndex", index);
        animator.SetBool("isDancing", true);
        animator.CrossFadeInFixedTime(danceState, 0.3f, 0, 0f);
        for (float t = 0f; t < DancePreviewSeconds && !controller.isDragging && !controller.isDancing && _trip == null; t += Time.unscaledDeltaTime)
            yield return null;
        if (!controller.isDancing) animator.SetBool("isDancing", false);
        _preview = null;
    }

    /// <summary>Jump <paramref name="name"/> (a JumpEntry's name) where she stands.</summary>
    public bool PreviewJump(string name)
    {
        var kind = AnimationPrefs.Animations.jumps.Find(j => j.name == name);
        if (kind == null || !CanPreviewStanding || !HasJumpStates(kind)) return false;
        _preview = StartCoroutine(JumpPreview(kind));
        return true;
    }

    IEnumerator JumpPreview(AnimationPrefs.JumpEntry kind)
    {
        // a hop where she stands: her own time in the air (a looping one a moment)
        animator.SetFloat(jumpAirSpeedParam, 1f);
        animator.CrossFadeInFixedTime(JumpState(kind, "Start"), 0.12f);
        float landAt = kind.takeOff + (kind.airLoops ? 0.4f : kind.air);
        bool held = false;
        for (float t = 0f; t < landAt && !(held = controller.isDragging); t += Time.unscaledDeltaTime) yield return null;
        if (!held)
        {
            animator.CrossFadeInFixedTime(JumpState(kind, "Land"), 0.08f);
            for (float t = 0f; t < kind.landing + 0.3f && !controller.isDragging; t += Time.unscaledDeltaTime) yield return null;
        }
        _preview = null;
    }
}
