using System;
using System.Linq;
using UnityEngine;

/// <summary>
/// Squeezing: two windows close in on her from both sides while she stands. She braces against both, gets narrower (and
/// a little taller) as they come closer, and wobbles back into shape when there is room again. The clips are the Steam
/// version's: without them (<see cref="PrivateClips"/>) this is off. The windows are never touched.
/// </summary>
public partial class AvatarWindowHandler
{
    enum SqueezePhase { Hold, Recover }

    sealed class Squeezed
    {
        public SqueezePhase Phase;
        public float PhaseStart, Unit, FromX;
        public IntPtr LeftWindow, RightWindow;
        public float LeftEdge, RightEdge;
        public float NextMeasure;
    }

    static readonly int braceState = Animator.StringToHash("Base Layer.Window Brace");
    static readonly int recoverState = Animator.StringToHash("Base Layer.Window Recover");
    // in her size: the least room she can still stand in, and how narrow she gets
    const float SqueezeLeast = 0.4f, SqueezeNarrowest = 0.45f;
    const float SqueezeInSeconds = 0.25f;

    Squeezed _squeeze;
    // from her middle to the palm she braces with, in her size: about, until it was measured on this model
    float _braceReach = 0.56f;
    bool _braceMeasured;
    float _nextSqueezeLook;
    // the gap she left by herself: not into it again until it changes
    float _squeezeLeftGap = -1f;
    // her width (1: her own), as a spring that wobbles; the scale she had, and the one she was given for this frame
    float _squish = 1f, _squishVel;
    Vector3 _scaleOwn, _scaleGiven;
    bool _scaled;
    bool? _hasSqueeze;

    /// <summary>This build has the clips for it.</summary>
    public static bool SqueezeClips => PrivateClips.Has("WINDOW_BRACE") && PrivateClips.Has("WINDOW_RECOVER");

    bool HasSqueeze => _hasSqueeze ??= SqueezeClips && animator.HasState(0, braceState) && animator.HasState(0, recoverState);

    /// <summary>She is squeezed between two windows, or gets back into shape.</summary>
    public bool IsSqueezed => _squeeze != null;

    static bool IsBraceOrRecover(AnimatorStateInfo state) => state.fullPathHash == braceState || state.fullPathHash == recoverState;

    public void StopSqueeze()
    {
        if (_squeeze is not { Phase: SqueezePhase.Hold } s) return;
        _squeezeLeftGap = s.RightEdge - s.LeftEdge;
        Recover(s, "she goes on");
    }

    void UpdateSqueeze()
    {
        if (!HasSqueeze || !SaveLoadHandler.Instance.data.windowSqueezing)
        {
            EndSqueeze("turned off");
            return;
        }
        float now = Time.unscaledTime;
        if (_squeeze == null)
        {
            if (now < _nextSqueezeLook) return;
            _nextSqueezeLook = now + 0.1f;
            LookForSqueeze(now);
            return;
        }
        var s = _squeeze;
        var state = animator.GetCurrentAnimatorStateInfo(0);
        if (!CanLean(false, true)) { EndSqueeze("she is busy"); return; }
        if (s.Phase == SqueezePhase.Recover)
        {
            if (state.fullPathHash == idleState && now - s.PhaseStart > 0.4f || now - s.PhaseStart > 3f) EndSqueeze("back in shape");
            return;
        }
        if (SizeDiffers(s.Unit, out bool changed))
        {
            if (changed) EndSqueeze("her size changed");
            return;
        }
        // (another animator controller, as for a custom dance, starts over)
        if (now - s.PhaseStart > 0.6f && state.fullPathHash != braceState) { EndSqueeze("she no longer braces"); return; }
        RefreshLeanWindows(now);
        if (!ComputeDesktopFromWorld(animator.transform.position, out float x, out float ground)) return;
        float span = 2f * _braceReach * s.Unit;
        if (!SideOf(s.LeftWindow, -1, ground, s.Unit, out s.LeftEdge) || !SideOf(s.RightWindow, 1, ground, s.Unit, out s.RightEdge))
        {
            Recover(s, "a window is gone");
            return;
        }
        float gap = s.RightEdge - s.LeftEdge, middle = (s.LeftEdge + s.RightEdge) / 2f;
        if (gap > span * 1.06f) { Recover(s, "there is room again"); return; }
        if (gap < SqueezeLeast * s.Unit * 0.8f) { Recover(s, "no room at all"); return; }
        float u = Mathf.SmoothStep(0f, 1f, (now - s.PhaseStart) / SqueezeInSeconds);
        MoveRootXTo(Mathf.Lerp(s.FromX, middle, u));
        if (!_braceMeasured && now >= s.NextMeasure && state.fullPathHash == braceState && !animator.IsInTransition(0)) MeasureBrace(s, now);
    }

    void LookForSqueeze(float now)
    {
        // (leaning on one of them: the other one came)
        var lean = _lean;
        if (!CanLean(lean == null, true) || Pushing || lean is { Phase: LeanPhase.Stumble } || Following || ReactsToPointer() && lean == null) return;
        float unit = PushUnitPx();
        if (unit < 12f || !SizeSettled || !ComputeDesktopFromWorld(animator.transform.position, out float x, out float ground) ||
            MonitorAt(WindowManager.Instance.GetAllMonitors().Values.ToList(), x, ground - unit) is not { } monitor) return;
        RefreshLeanWindows(now);
        // the nearest sides to her left and right
        IntPtr left = IntPtr.Zero, right = IntPtr.Zero;
        float leftEdge = float.MinValue, rightEdge = float.MaxValue;
        foreach (var w in cachedWindows)
        {
            if (_stand != null && w.hwnd == _stand.Window) continue;
            if (CanLeanOn(w.hwnd, -1, ground, unit, monitor, out float edge) && edge <= x && edge > leftEdge) { leftEdge = edge; left = w.hwnd; }
            if (CanLeanOn(w.hwnd, 1, ground, unit, monitor, out edge) && edge >= x && edge < rightEdge) { rightEdge = edge; right = w.hwnd; }
        }
        if (left == IntPtr.Zero || right == IntPtr.Zero || left == right) { _squeezeLeftGap = -1f; return; }
        float gap = rightEdge - leftEdge;
        if (gap > 2f * _braceReach * unit || gap < SqueezeLeast * unit) { _squeezeLeftGap = -1f; return; }
        if (_squeezeLeftGap >= 0f && Mathf.Abs(gap - _squeezeLeftGap) < 4f) return;
        _squeezeLeftGap = -1f;
        if (lean != null) EndLean("a window on the other side too");
        _leanMoved.Clear();
        _squeeze = new Squeezed
        {
            PhaseStart = now, Unit = unit, FromX = x, LeftWindow = left, RightWindow = right, LeftEdge = leftEdge, RightEdge = rightEdge,
            NextMeasure = now + 0.4f,
        };
        animator.CrossFadeInFixedTime(braceState, SqueezeInSeconds, 0, 0f);
        SitDebug($"squeezed between {WindowManager.Instance.GetClassName(left)} and {WindowManager.Instance.GetClassName(right)} ({gap:F0} px)", false);
    }

    /// <summary>In the pose: how far her palms are from her middle (without the squeeze).</summary>
    void MeasureBrace(Squeezed s, float now)
    {
        s.NextMeasure = now + 0.5f;
        var hands = new[]
        {
            HumanBodyBones.LeftHand, HumanBodyBones.RightHand, HumanBodyBones.LeftMiddleProximal, HumanBodyBones.RightMiddleProximal,
            HumanBodyBones.LeftIndexProximal, HumanBodyBones.RightIndexProximal, HumanBodyBones.LeftRingProximal, HumanBodyBones.RightRingProximal,
        };
        if (!ContactExtent(hands, out var extent)) return;
        float reach = (extent.Right - extent.Left) / 2f / s.Unit;
        _braceMeasured = true;
        SitDebug($"squeeze: her palms are {reach:F3} of her size from her middle (taken for {_braceReach:F3} before)", false);
        if (reach is > 0.35f and < 0.8f) _braceReach = reach;
    }

    void Recover(Squeezed s, string why)
    {
        SitDebug($"squeeze: {why}; she gets back into shape (she was {_squish:P0} wide)", false);
        s.Phase = SqueezePhase.Recover;
        s.PhaseStart = Time.unscaledTime;
        animator.CrossFadeInFixedTime(recoverState, 0.12f, 0, 0f);
    }

    void EndSqueeze(string why)
    {
        if (_squeeze == null) return;
        SitDebug($"squeeze: ends ({why})", false);
        // (just begun: the animator doesn't know yet)
        bool begun = Time.unscaledTime - _squeeze.PhaseStart < 0.05f;
        _squeeze = null;
        if (animator == null || !animator.isInitialized || controller == null || controller.isDragging) return;
        var state = animator.IsInTransition(0) ? animator.GetNextAnimatorStateInfo(0) : animator.GetCurrentAnimatorStateInfo(0);
        if (begun || IsBraceOrRecover(state)) animator.CrossFadeInFixedTime(idleState, 0.3f);
    }

    /// <summary>Before anything looks at her: the size she has by herself.</summary>
    void RestoreScale()
    {
        if (!_scaled) return;
        _scaled = false;
        // (unless it was set to something else meanwhile: the size setting)
        if (animator != null && animator.transform.localScale == _scaleGiven) animator.transform.localScale = _scaleOwn;
    }

    /// <summary>After everything: as wide as the windows leave her for this frame, around where she stands.</summary>
    void ApplySqueeze()
    {
        float to = 1f, dt = Mathf.Min(Time.unscaledDeltaTime, 0.033f);
        bool held = _squeeze is { Phase: SqueezePhase.Hold };
        if (held) to = Mathf.Clamp((_squeeze.RightEdge - _squeeze.LeftEdge) / (2f * _braceReach * _squeeze.Unit), SqueezeNarrowest, 1f);
        else if (_squeeze == null && Mathf.Abs(_squish - 1f) < 0.003f && Mathf.Abs(_squishVel) < 0.02f)
        {
            _squish = 1f;
            _squishVel = 0f;
            return;
        }
        // pressed she follows the windows; let go she wobbles
        float stiff = held ? 30f : 19f, damp = held ? 1f : 0.22f;
        for (int i = 0; i < 4; i++)
        {
            _squishVel += (stiff * stiff * (to - _squish) - 2f * damp * stiff * _squishVel) * dt / 4f;
            _squish = Mathf.Clamp(_squish + _squishVel * dt / 4f, 0.35f, 1.35f);
        }
        var t = animator.transform;
        _scaleOwn = t.localScale;
        // (what she loses in width she gains in height, partly)
        _scaleGiven = Vector3.Scale(_scaleOwn, new Vector3(_squish, 1f + (1f - _squish) * 0.22f, 1f));
        t.localScale = _scaleGiven;
        _scaled = true;
    }
}
