using System;
using System.Collections.Generic;
using System.Linq;
using APIs.Wayland;
using UnityEngine;

/// <summary>
/// Leaning against a window's side: put down standing next to one, when one's side comes to her (a window moved, resized,
/// opened or retiled), or gone there by herself (AvatarAutoMove), she leans against it with her back, arms crossed. Pulled
/// away (or closed), she stumbles and catches herself. The window is never touched, so tiled ones do too. Head pats don't
/// interrupt it.
/// The two clips are the Steam version's, which may not be published: without them (<see cref="PrivateClips"/>) this is off.
/// </summary>
public partial class AvatarWindowHandler
{
    enum LeanPhase { Wait, Into, Lean, Stumble }

    sealed class LeanedOn
    {
        public LeanPhase Phase;
        public float PhaseStart;    // unscaled time
        public IntPtr Window;
        public int Side;            // the window is to the right (+1) or left (-1) of her on the screen
        public string Name;         // for logs
        public float Unit;          // her size (px)
        public float Edge;          // where the window's side was when she leaned on it, from what she stands on (px)
        public float FromX;         // where she stood (her model's root, desktop x)
        public float Vel;
        public float Reach = float.PositiveInfinity, NextMeasure;   // the least measured so far; when to look again
        public bool OnWindow;       // she stands on a window
    }

    // after the drop: how long she looks for a window beside her (she steps onto an edge first)
    const float LeanLookSeconds = 3.5f;
    // a window's side came near: how long it must stay put, how long she remembers it while she can't lean yet, how near
    // (in her size; further than a slide she walks there)
    const float LeanSettleSeconds = 0.4f, LeanRememberSeconds = 20f, LeanComeNear = 1f;
    const float LeanInSeconds = 0.35f, LeanMeasureEvery = 0.4f, LeanMeasureSeconds = 2.5f;
    // the stumble's end blends into Idle
    const float StumbleEnd = 0.86f;
    // in her size: how high the side must reach at least, and how low; the room she needs beside it
    const float LeanTop = 1.38f, LeanBottom = 0.95f, LeanRoom = 0.64f;

    static readonly int leanLeftParam = Animator.StringToHash("WindowLeanLeft");
    static readonly int leanRightParam = Animator.StringToHash("WindowLeanRight");
    static readonly int stumbleParam = Animator.StringToHash("WindowStumble");
    // her reactions to the pointer (PetVoiceReactionHandler's regions)
    static readonly string[] PointerReactions = { "IntimeRegion", "Headpat" };
    // the window's side: left, right
    static readonly int[] leanStates = { Animator.StringToHash("Base Layer.Window Lean Left"), Animator.StringToHash("Base Layer.Window Lean Right") };
    static readonly int[] stumbleStates = { Animator.StringToHash("Base Layer.Window Stumble Left"), Animator.StringToHash("Base Layer.Window Stumble Right") };
    // what doesn't go with leaning (talking and head pats do)
    static readonly string[] LeanBlockers =
    {
        "isDragging", "isDancing", "isCustomDancing", "isWaitingForDancing", "isSitting", "isWindowSit", "isTaskbarSit", "isBigScreen",
        "isBigScreenAlarm", "isBigScreenSaver", "IsSleeping", "isEating", "isDrinking", "HideLeft", "HideRight", "isWalking",
    };

    LeanedOn _lean;
    float _leanLookFrom = -1f;
    bool _leanWasDragging;
    // from her model's root to what touches the window, in her size: about, until it was measured on this model
    float _leanReach = 0.28f;
    bool _leanMeasured;
    float _nextLeanWindows;
    // the windows' rects at the last look; the sides (of a window to her right: +1) that came or moved since, and when
    readonly Dictionary<IntPtr, RectInt> _leanSeen = new Dictionary<IntPtr, RectInt>(), _leanSeenNow = new Dictionary<IntPtr, RectInt>();
    readonly HashSet<(IntPtr Window, int Side)> _leanMoved = new HashSet<(IntPtr, int)>(), _leanMovedNow = new HashSet<(IntPtr, int)>();
    bool _leanMovedAll;
    float _leanMovedAt, _leanMovedUntil, _nextLeanWatch;
    bool? _hasLean;
    int[] _leanBlockers, _pointerReactions;

    bool HasLean => _hasLean ??= LeanClips && leanStates.Concat(stumbleStates).All(s => animator.HasState(0, s));

    /// <summary>This build has the clips for it.</summary>
    public static bool LeanClips => PrivateClips.Has("WINDOW_LEAN") && PrivateClips.Has("WINDOW_STUMBLE");

    /// <summary>She leans against a window, is about to, or stumbles because it went away.</summary>
    public bool Leaning => _lean != null;

    /// <summary>The base layer's state is leaning (not stumbling).</summary>
    public static bool IsLeanState(AnimatorStateInfo state) => state.fullPathHash == leanStates[0] || state.fullPathHash == leanStates[1];

    static bool IsLeanOrStumble(AnimatorStateInfo state) =>
        IsLeanState(state) || state.fullPathHash == stumbleStates[0] || state.fullPathHash == stumbleStates[1];

    public void StopLeaning()
    {
        EndLean("goes on");
        _leanMoved.Clear();
    }

    void UpdateLean()
    {
        if (!HasLean || !SaveLoadHandler.Instance.data.windowLeaning)
        {
            EndLean("turned off");
            _leanLookFrom = -1f;
            _leanMoved.Clear();
            _leanSeen.Clear();
            return;
        }
        float now = Time.unscaledTime;
        WatchLeanWindows(now);
        if (_squeeze != null) { _leanLookFrom = -1f; return; }
        if (controller.isDragging != _leanWasDragging)
        {
            _leanWasDragging = controller.isDragging;
            _leanLookFrom = _leanWasDragging ? -1f : now;
        }
        if (_lean == null)
        {
            if (_leanLookFrom < 0f) { LeanOnMoved(now); return; }
            // (the pointer rests where she was grabbed, and she reacts to that: once it is gone)
            if (ReactsToPointer()) _leanLookFrom = now;
            if (now - _leanLookFrom > LeanLookSeconds) { _leanLookFrom = -1f; return; }
            // (once she stands, on an edge if there is one)
            if (_droppedAt >= 0f || !CanLean(true) || !SizeSettled || InTheAir(out _, out _)) return;
            _leanLookFrom = -1f;
            LookForLean();
            return;
        }

        var l = _lean;
        if (!CanLean(false)) { EndLean("she is busy"); return; }
        if (l.Phase == LeanPhase.Wait)
        {
            // (a turn or a jump of her idle first, the walk's end)
            if (now - l.PhaseStart > 2.5f) EndLean("she doesn't get to it");
            else if (CanLean(true) && !controller.Performing && !Blending && SizeSettled) StartLeaning(l, now);
            return;
        }
        if (SizeDiffers(l.Unit, out bool changed))
        {
            if (changed) EndLean("her size changed");
            return;
        }
        var state = animator.GetCurrentAnimatorStateInfo(0);
        int side = l.Side < 0 ? 0 : 1;
        if (l.Phase == LeanPhase.Stumble)
        {
            bool stumbles = state.fullPathHash == stumbleStates[side];
            if (stumbles ? state.normalizedTime >= StumbleEnd : now - l.PhaseStart > 0.6f) EndLean("caught herself");
            return;
        }
        // (another animator controller, as for a custom dance, starts over)
        if (l.Phase == LeanPhase.Lean && !IsLeanState(state) &&
            !(animator.IsInTransition(0) && IsLeanState(animator.GetNextAnimatorStateInfo(0)))) { EndLean("she no longer leans"); return; }
        if (l.OnWindow != (_stand != null)) { EndLean("what she stood on is gone"); return; }
        RefreshLeanWindows(now);
        if (!ComputeDesktopFromWorld(animator.transform.position, out float x, out float ground)) return;
        bool there = SideOf(l.Window, l.Side, ground, l.Unit, out float edge);
        float away = there ? l.Side * (edge - StoodOnX() - l.Edge) : float.PositiveInfinity, slack = Mathf.Max(8f, l.Unit * 0.06f);
        if (away > slack)
        {
            Stumble(l, there ? $"it went {away:F0} px away" : "it is gone");
            return;
        }
        // (shoved over by it: she just stands up)
        if (away < -slack) { EndLean("it moved into her"); return; }

        float to = edge - l.Side * _leanReach * l.Unit;
        if (l.Phase == LeanPhase.Into)
        {
            float t = (now - l.PhaseStart) / LeanInSeconds;
            MoveRootXTo(Mathf.Lerp(l.FromX, to, Mathf.SmoothStep(0f, 1f, t)));
            if (t < 1f) return;
            if (IsLeanState(state) && !animator.IsInTransition(0))
            {
                l.Phase = LeanPhase.Lean;
                l.PhaseStart = now;
            }
            else if (t > 3f) EndLean("she doesn't lean");
            return;
        }
        if (!_leanMeasured && now >= l.NextMeasure) MeasureLeanReach(l, now);
        if (Mathf.Abs(to - x) < 0.6f) { l.Vel = 0f; return; }
        float next = Mathf.SmoothDamp(x, to, ref l.Vel, 0.1f, 2000f, Time.unscaledDeltaTime);
        // (at least a pixel: less would round to none)
        MoveRootXTo(Mathf.Abs(next - x) < 1f ? x + Mathf.Sign(to - x) * Mathf.Min(1f, Mathf.Abs(to - x)) : next);
    }

    /// <summary>
    /// Nothing else is going on; with <paramref name="toStart"/>, she stands idle. <paramref name="whileDragged"/>: also while
    /// a window is dragged over her (to be pushed, maybe).
    /// </summary>
    bool CanLean(bool toStart, bool whileDragged = false)
    {
        if (_trip != null || _preview != null || _hanging != null || _push != null && !(whileDragged && _push.Phase == PushPhase.Drag) || OnBed || snappedHWND != IntPtr.Zero || _spawnSettle ||
            _stand is { Settled: false } || controller.isDragging || BigScreen != null && BigScreen.IsBigScreenActive ||
            Hide is { Peeking: true } or { ComingOut: true }) return false;
        // (her proportions aren't the clips' then)
        if (animator.TryGetComponent(out ChibiToggle chibi) && chibi.IsChibi) return false;
        if (AnyBool(ref _leanBlockers, LeanBlockers)) return false;
        return !toStart || !animator.IsInTransition(0) && animator.GetCurrentAnimatorStateInfo(0).fullPathHash == idleState;
    }

    bool ReactsToPointer() => AnyBool(ref _pointerReactions, PointerReactions);

    /// <summary>One of those animator parameters is on (<paramref name="ids"/>: those the controller has, found once).</summary>
    bool AnyBool(ref int[] ids, string[] names)
    {
        ids ??= animator.parameters.Where(p => p.type == AnimatorControllerParameterType.Bool && names.Contains(p.name))
            .Select(p => p.nameHash).ToArray();
        foreach (int id in ids)
            if (animator.GetBool(id)) return true;
        return false;
    }

    /// <summary>The window list, which is otherwise kept up only while sitting on windows is on.</summary>
    void RefreshLeanWindows(float now)
    {
        if (SaveLoadHandler.Instance.data.enableWindowSitting || now < _nextLeanWindows) return;
        _nextLeanWindows = now + 0.2f;
        UpdateCachedWindows();
    }

    /// <summary>How far to the right the window she stands on is (it takes her along); zero: she stands on none.</summary>
    float StoodOnX() => _stand != null ? _stand.Last.x : 0f;

    /// <summary>
    /// The side of <paramref name="window"/> facing her (desktop x), if it shows and is beside her back when her model's
    /// ground is at <paramref name="ground"/>. <paramref name="side"/>: the window is to the right (+1) or left (-1) of her.
    /// </summary>
    bool SideOf(IntPtr window, int side, float ground, float unit, out float edge, List<WindowEntry> windows = null)
    {
        edge = 0f;
        var wm = WindowManager.Instance;
        if (!(windows ?? cachedWindows).Any(w => w.hwnd == window && !w.isTaskbar) || wm.IsWindowMaximized(window) ||
            wm.IsWindowFullscreen(window) || !wm.GetFullWindowRect(window, out RectInt r)) return false;
        edge = side > 0 ? r.x - wm.WindowBorder : r.xMax + wm.WindowBorder;
        return r.y <= ground - LeanTop * unit && r.yMax >= ground - LeanBottom * unit;
    }

    /// <summary>She can lean on that side of the window: <see cref="SideOf"/>, not covered, and with room for her on the monitor.</summary>
    bool CanLeanOn(IntPtr window, int side, float ground, float unit, RectInt monitor, out float edge,
        List<WindowEntry> windows = null, List<IntPtr> stacking = null)
    {
        if (!SideOf(window, side, ground, unit, out edge, windows) || WindowManager.Instance.GetClassName(window) == "hyprland.imaginary") return false;
        if (edge < monitor.x || edge > monitor.xMax || (side > 0 ? edge - monitor.x : monitor.xMax - edge) < LeanRoom * unit) return false;
        int inside = Mathf.RoundToInt(edge + side * 8f);
        return !IsOccludedByHigherWindowsAtPoint(window, inside, Mathf.RoundToInt(ground - LeanTop * unit) + 1, stacking) &&
               !IsOccludedByHigherWindowsAtPoint(window, inside, Mathf.RoundToInt(ground - LeanBottom * unit) - 1, stacking);
    }

    /// <summary>
    /// Notes the window sides that may have come to her: moved, new, or now reaching beside her. Not what happened while
    /// she was carried, sat, went somewhere or wasn't shown.
    /// </summary>
    void WatchLeanWindows(float now)
    {
        if (now < _nextLeanWatch) return;
        _nextLeanWatch = now + 0.1f;
        RefreshLeanWindows(now);
        float unit = PushUnitPx();
        if (unit < 12f || !ComputeDesktopFromWorld(animator.transform.position, out _, out float ground)) return;
        bool Beside(RectInt r) => r.y <= ground - LeanTop * unit && r.yMax >= ground - LeanBottom * unit;
        _leanSeenNow.Clear();
        _leanMovedNow.Clear();
        bool known = false;
        int fresh = 0;
        foreach (var w in cachedWindows)
        {
            if (w.isTaskbar || !WindowManager.Instance.GetFullWindowRect(w.hwnd, out RectInt r)) continue;
            _leanSeenNow[w.hwnd] = r;
            bool seen = _leanSeen.TryGetValue(w.hwnd, out var before);
            known |= seen;
            if (!seen) fresh++;
            bool reaches = !seen || Beside(r) && !Beside(before);
            if (reaches || r.xMin != before.xMin) _leanMovedNow.Add((w.hwnd, 1));
            if (reaches || r.xMax != before.xMax) _leanMovedNow.Add((w.hwnd, -1));
        }
        _leanSeen.Clear();
        foreach (var s in _leanSeenNow) _leanSeen[s.Key] = s.Value;

        var host = WaylandLayerHost.Active ? WaylandLayerHost.Instance : null;
        if (controller.isDragging || snappedHWND != IntPtr.Zero || _hanging != null || OnBed || Pushing || Following || IsSqueezed ||
            _trip != null && _trip.Target.LeanOn == IntPtr.Zero || host != null && (!host.Visible || host.Covered))
        {
            _leanMoved.Clear();
            return;
        }
        if (_leanMovedNow.Count == 0) return;
        // (all of them at once: she was just started, or another workspace is shown. She only leans on what is right beside her)
        bool all = !known || fresh > 1;
        if (all || _leanMovedAll) _leanMoved.Clear();
        _leanMovedAll = all;
        _leanMoved.UnionWith(_leanMovedNow);
        _leanMovedAt = now;
        _leanMovedUntil = now + LeanRememberSeconds;
    }

    /// <summary>A window's side came near her and stays there: she leans on it, a few steps away she goes there first.</summary>
    void LeanOnMoved(float now)
    {
        if (_leanMoved.Count == 0 || now - _leanMovedAt < LeanSettleSeconds) return;
        // (the pointer that resized it may be on her: once it is gone)
        if (ReactsToPointer()) _leanMovedUntil = Mathf.Max(_leanMovedUntil, now + 2f);
        if (now > _leanMovedUntil) { _leanMoved.Clear(); return; }
        if (_droppedAt >= 0f || !CanLean(true) || !SizeSettled || InTheAir(out _, out _) || controller.Performing || Blending || Gesturing || MenuActions.IsAnyMenuOpen()) return;
        float unit = PushUnitPx();
        var found = NearestLean(_leanMovedAll ? LeanSlide(unit) : unit * LeanComeNear, _leanMoved, out float distance);
        _leanMoved.Clear();
        if (found is not { } target) return;
        if (distance < LeanSlide(unit)) BeginLean(target.LeanOn, target.LeanSide);
        else if (OnMySurface(target, out _, out _)) StartTrip(target);
    }

    /// <summary>Put down: the nearest window side within reach.</summary>
    void LookForLean()
    {
        if (!SaveLoadHandler.Instance.data.enableWindowSitting) UpdateCachedWindows();
        if (NearestLean(LeanSlide(PushUnitPx()), null, out _) is { } target) BeginLean(target.LeanOn, target.LeanSide);
    }

    /// <summary>How far she slides over to lean, without walking (px).</summary>
    static float LeanSlide(float unit) => Mathf.Clamp(unit * 0.35f, 24f, 90f);

    /// <summary>
    /// The window side nearest to her, less than <paramref name="best"/> px from where she would lean on it (of
    /// <paramref name="only"/>, or null: any).
    /// </summary>
    MoveTarget? NearestLean(float best, HashSet<(IntPtr, int)> only, out float distance)
    {
        distance = best;
        if (!ComputeDesktopFromWorld(animator.transform.position, out float x, out float ground)) return null;
        float unit = PushUnitPx();
        if (unit < 12f || MonitorAt(WindowManager.Instance.GetAllMonitors().Values.ToList(), x, ground - unit) is not { } monitor) return null;
        IntPtr found = IntPtr.Zero;
        int foundSide = 0;
        float foundX = 0f;
        foreach (var w in cachedWindows)
        {
            if (_stand != null && w.hwnd == _stand.Window) continue;
            foreach (int side in new[] { -1, 1 })
            {
                if (only != null && !only.Contains((w.hwnd, side)) || !CanLeanOn(w.hwnd, side, ground, unit, monitor, out float edge)) continue;
                float to = edge - side * _leanReach * unit, d = Mathf.Abs(to - x);
                if (d >= distance || !StaysOn(to)) continue;
                distance = d;
                found = w.hwnd;
                foundSide = side;
                foundX = to;
            }
        }
        return found == IntPtr.Zero ? null : LeanTarget(found, foundSide, foundX, monitor);
    }

    static MoveTarget LeanTarget(IntPtr window, int side, float x, RectInt monitor) => new MoveTarget
    {
        Spot = new Vector2(x, monitor.yMax), Monitor = monitor, LeanOn = window, LeanSide = side,
        Name = $"the {(side > 0 ? "left" : "right")} side of {WindowManager.Instance.GetClassName(window)}, to lean on it",
    };

    /// <summary>At that x she is still on the window she stands on (if she does).</summary>
    bool StaysOn(float x) => _stand == null || !WindowManager.Instance.GetWindowRect(_stand.Window, out RectInt r) || x >= r.x && x <= r.xMax;

    /// <summary>She stands next to the window, about: she leans on it once she stands idle.</summary>
    void BeginLean(IntPtr window, int side) => _lean = new LeanedOn
    {
        Window = window, Side = side, PhaseStart = Time.unscaledTime, Name = WindowManager.Instance.GetClassName(window),
    };

    void StartLeaning(LeanedOn l, float now)
    {
        // (after a trip to another monitor she belongs to the workspace there only now)
        UpdateCachedWindows();
        l.Unit = PushUnitPx();
        // (the window may have moved while she walked there)
        if (!ComputeDesktopFromWorld(animator.transform.position, out float x, out float ground) ||
            MonitorAt(WindowManager.Instance.GetAllMonitors().Values.ToList(), x, ground - l.Unit) is not { } monitor ||
            !CanLeanOn(l.Window, l.Side, ground, l.Unit, monitor, out float edge) ||
            Mathf.Abs(edge - l.Side * _leanReach * l.Unit - x) > l.Unit * 0.5f)
        {
            EndLean("it isn't beside her");
            return;
        }
        l.OnWindow = _stand != null;
        l.Edge = edge - StoodOnX();
        l.FromX = x;
        l.Phase = LeanPhase.Into;
        l.PhaseStart = now;
        animator.SetBool(stumbleParam, false);
        animator.SetBool(leanLeftParam, l.Side < 0);
        animator.SetBool(leanRightParam, l.Side > 0);
        SitDebug($"leans on {l.Name}, to her {(l.Side < 0 ? "left" : "right")} on the screen at {edge:F0}", false);
    }

    /// <summary>
    /// In the pose: how far from her model's root what touches the window is (her shoulders, back and arms). The least of
    /// a few looks: her elbow may stick out for a moment after she was dropped.
    /// </summary>
    void MeasureLeanReach(LeanedOn l, float now)
    {
        l.NextMeasure = now + LeanMeasureEvery;
        // (both from where the window is now: it was just moved)
        if (!ContactExtent(LeanContact, out var extent) ||
            !ComputeDesktopFromWorld(animator.transform.position, out float rootX, out _)) return;
        float reach = (l.Side > 0 ? extent.Right - rootX : rootX - extent.Left) / l.Unit;
        // (out of that: something odd on the model)
        if (reach is > 0.05f and < 0.5f) l.Reach = Mathf.Min(l.Reach, reach);
        if (now - l.PhaseStart < LeanMeasureSeconds) return;
        _leanMeasured = true;
        if (float.IsPositiveInfinity(l.Reach)) return;
        SitDebug($"lean: what touches the window is {l.Reach:F3} of her size from her middle (taken for {_leanReach:F3} before, now {reach:F3})", false);
        _leanReach = l.Reach;
    }

    void Stumble(LeanedOn l, string why)
    {
        SitDebug($"lean: {l.Name}: {why}; she stumbles", false);
        l.Phase = LeanPhase.Stumble;
        l.PhaseStart = Time.unscaledTime;
        animator.SetBool(stumbleParam, true);
    }

    void EndLean(string why)
    {
        if (_lean == null) return;
        SitDebug($"lean: ends ({why})", false);
        _lean = null;
        if (animator == null || !animator.isInitialized) return;
        animator.SetBool(leanLeftParam, false);
        animator.SetBool(leanRightParam, false);
        animator.SetBool(stumbleParam, false);
    }

    /// <summary>Moves the window sideways so that her model's root is at <paramref name="x"/> (desktop px).</summary>
    void MoveRootXTo(float x)
    {
        if (!ComputeDesktopFromWorld(animator.transform.position, out float at, out _) ||
            !WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r)) return;
        int by = Mathf.RoundToInt(x - at);
        if (by != 0) WindowManager.Instance.SetWindowPosition(new Vector2Int(r.x + by, r.y));
    }

    /// <summary>Window sides to lean on, standing on the bottom of their monitor.</summary>
    void AddLeanTargets(List<MoveTarget> targets, List<WindowEntry> windows, List<IntPtr> stacking, List<RectInt> monitors,
        Func<RectInt, bool> allowed, float hx, float away)
    {
        if (!HasLean || !SaveLoadHandler.Instance.data.windowLeaning || animator.TryGetComponent(out ChibiToggle chibi) && chibi.IsChibi) return;
        float unit = PushUnitPx();
        if (unit < 12f) return;
        foreach (var m in monitors)
        {
            if (!allowed(m)) continue;
            foreach (var w in windows)
                foreach (int side in new[] { -1, 1 })
                {
                    if (!CanLeanOn(w.hwnd, side, m.yMax, unit, m, out float edge, windows, stacking)) continue;
                    float x = edge - side * _leanReach * unit;
                    if (Mathf.Abs(x - hx) < away) continue;
                    targets.Add(LeanTarget(w.hwnd, side, x, m));
                }
        }
    }
}
