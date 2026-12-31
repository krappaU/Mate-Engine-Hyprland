using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// Gestures (the Gesture state, motion-captured by BvhWalks), while she stands by herself: a wave when the user comes
/// back (AvatarRandomMessages), and now and then one of the others as an extra idle: bowing, calling out, responding,
/// or guiding the way to where the mouse pointer is. Each can be turned off per model (Settings > Animations).
/// While she sits she waves with her right arm only (the Gesture Layer, masked to it, over the sit pose); not in poses
/// that lean on the arms.
/// </summary>
public partial class AvatarWindowHandler
{
    static readonly int gestureState = Animator.StringToHash("Base Layer.Gesture");
    static readonly int gestureIndexParam = Animator.StringToHash("GestureIndex");
    static readonly int gestureMirrorParam = Animator.StringToHash("GestureMirror");

    static readonly string[] WaveKinds = { "Bye", "ByeBye" };
    static readonly string[] IdleKinds = { "Bow", "Call", "Respond", "Guide" };

    // MATEENGINE_AUTOMOVE_FAST: an idle gesture every 10-20 s (for trying them out)
    static readonly bool _fastGestures = Environment.GetEnvironmentVariable("MATEENGINE_AUTOMOVE_FAST") == "1";
    float _nextIdleGesture = -1f;
    bool? _hasGestureState;

    bool HasGestures => (_hasGestureState ??= animator.HasState(0, gestureState)) && AnimationPrefs.Animations.gestures.Count > 0;

    /// <summary>A gesture plays or is fading in (no trips meanwhile).</summary>
    bool Gesturing => animator != null && (animator.GetCurrentAnimatorStateInfo(0).fullPathHash == gestureState ||
                                           animator.IsInTransition(0) && animator.GetNextAnimatorStateInfo(0).fullPathHash == gestureState);

    /// <summary>
    /// Plays gesture <paramref name="gesture"/> while she stands by herself (false otherwise). With
    /// <paramref name="towardX"/> (desktop px) a one-handed gesture is done toward that side.
    /// </summary>
    public bool PlayGesture(AnimationPrefs.GestureEntry gesture, float towardX = float.NaN)
    {
        if (gesture == null || animator == null || !HasGestures || !CanPreviewStanding) return false;
        bool mirror = false;
        float hx = float.NaN;
        if (!float.IsNaN(towardX) && ComputeZoneDesktop(out hx, out _))
        {
            // facing the user, her right hand is on the screen's left: mirrored, the gesture goes to the other side
            bool towardLeft = towardX < hx;
            mirror = towardLeft == gesture.leftHand;
        }
        animator.SetFloat(gestureIndexParam, gesture.index);
        animator.SetBool(gestureMirrorParam, mirror);
        animator.CrossFadeInFixedTime(gestureState, 0.3f);
        _gestureFrame = Time.frameCount;
        SitDebug($"gesture: {gesture.clip}{(mirror ? " (mirrored)" : "")}" +
                 (float.IsNaN(towardX) ? "" : $", toward x {towardX:F0} (she is at {hx:F0})"), false);
        return true;
    }

    /// <summary>One of the gestures of <paramref name="kinds"/> that are on for this model, at random (null: none).</summary>
    static AnimationPrefs.GestureEntry PickGesture(IEnumerable<string> kinds)
    {
        var on = AnimationPrefs.Animations.gestures.Where(g => kinds.Contains(g.kind) && AnimationPrefs.IsOn(g.clip)).ToList();
        return on.Count > 0 ? on[UnityEngine.Random.Range(0, on.Count)] : null;
    }

    /// <summary>She waves at the user (who just came back): standing, or while she sits with her right arm.</summary>
    public bool WaveAtUser() => IsSitting ? WaveSitting(PickGesture(SittingWaveKinds)) : PlayGesture(PickGesture(WaveKinds));

    // one-handed waves (the right hand) only: the other arm keeps the sit pose
    static readonly string[] SittingWaveKinds = { "Bye" };
    const string GestureLayerName = "Gesture Layer";
    const float LayerFadeSeconds = 0.35f;
    Coroutine _sittingWave;
    int _gestureFrame = -10;

    /// <summary>
    /// Waves with her right arm over the sit pose (false: not sitting, a pose that leans on the arms, no such wave, or
    /// already waving).
    /// </summary>
    public bool WaveSitting(AnimationPrefs.GestureEntry wave)
    {
        if (wave == null || animator == null || _sittingWave != null || !IsSitting || _poseSwitch != null || IsEating) return false;
        int layer = animator.GetLayerIndex(GestureLayerName);
        if (layer < 0) return false;
        // (lying on the side or belly: she leans on her arms)
        string clip = CurrentSitClip();
        if (clip != null && _seatRuleByClip.TryGetValue(clip, out var rule) && rule.Contact.Contains(SeatContact.Arms)) return false;
        _sittingWave = StartCoroutine(SittingWave(layer, wave));
        return true;
    }

    IEnumerator SittingWave(int layer, AnimationPrefs.GestureEntry wave)
    {
        animator.SetFloat(gestureIndexParam, wave.index);
        // (the layer has the right arm: a left-handed wave is mirrored onto it)
        animator.SetBool(gestureMirrorParam, wave.leftHand);
        animator.Play("Gesture", layer, 0f);
        SitDebug($"gesture while sitting: {wave.clip}", false);
        float weight = 0f;
        for (float t = 0f; t < wave.length; t += Time.deltaTime)
        {
            if (!IsSitting) break;
            float target = t < wave.length - LayerFadeSeconds ? 1f : 0f;
            weight = Mathf.MoveTowards(weight, target, Time.deltaTime / LayerFadeSeconds);
            animator.SetLayerWeight(layer, weight);
            yield return null;
        }
        // back down (also when she was grabbed or stood up meanwhile)
        while (weight > 0f)
        {
            weight = Mathf.MoveTowards(weight, 0f, Time.deltaTime / LayerFadeSeconds);
            animator.SetLayerWeight(layer, weight);
            yield return null;
        }
        _sittingWave = null;
    }

    /// <summary>Now and then, while she stands idle: one of the idle gestures (guiding: toward the mouse pointer).</summary>
    void UpdateIdleGestures()
    {
        if (animator == null || !HasGestures) return;
        float now = Time.unscaledTime;
        if (_nextIdleGesture < 0f || !CanPreviewStanding)
        {
            // (counted from when she last stood idle)
            if (_nextIdleGesture < 0f || now > _nextIdleGesture - 5f)
                _nextIdleGesture = now + (_fastGestures ? UnityEngine.Random.Range(10f, 20f) : UnityEngine.Random.Range(60f, 150f));
            return;
        }
        if (now < _nextIdleGesture || controller.Performing || Blending || Stalking) return;
        _nextIdleGesture = -1f;
        var gesture = PickGesture(IdleKinds);
        if (gesture == null) return;
        float toward = float.NaN;
        if (gesture.kind == "Guide" && WindowManager.Instance != null && WindowManager.Instance.GetMousePosition(out Vector2Int pointer))
            toward = pointer.x;
        PlayGesture(gesture, toward);
    }
}
