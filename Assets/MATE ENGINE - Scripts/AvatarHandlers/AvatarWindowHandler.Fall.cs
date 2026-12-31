using System;
using System.Collections.Generic;
using System.Linq;
using APIs.Wayland;
using UnityEngine;

/// <summary>
/// Falling: what she sat or stood on is gone (closed, maximized, on another workspace), or the window she was jumping to
/// is. She drops onto the next window or bar under her and sits down there, or lands on her feet on the bottom of the
/// monitor. What is under her is looked up all the way down, so windows may come and go meanwhile. She can be caught
/// (a trip ends when she is grabbed). With the Steam version's clips (<see cref="PrivateClips"/>) she flails and lands in
/// her seat; without them she falls as in a jump, lands on her feet and sits down then.
/// </summary>
public partial class AvatarWindowHandler
{
    static readonly int fallState = Animator.StringToHash("Base Layer.Window Fall");
    static readonly int seatLandState = Animator.StringToHash("Base Layer.Window Land");
    static readonly int floorLandState = Animator.StringToHash("Base Layer.Floor Land");

    // in her size: how fast she gets faster (per s²) and how fast she falls at most (per s)
    const float FallGravity = 7f, FallMaxSpeed = 6f;
    // of the clips (s): she sits in the air, arms out; her arms are up; her feet touch the ground
    const float FallSeated = 0.66f, FallArmsUp = 0.4f, FloorTouch = 0.2f;
    // lower than this (of her size) isn't a fall, but a hop this high
    const float FallLeast = 0.12f;
    // from her model's ground up to her seat in the clips that end sitting, in her size: about, until it was measured
    float _seatRise = 0.93f;
    bool _seatRiseMeasured;
    float _nextFallWindows;

    bool? _hasFallClips;
    bool HasFallClips => _hasFallClips ??= PrivateClips.Has("WINDOW_FALL") && PrivateClips.Has("WINDOW_LAND") && PrivateClips.Has("FLOOR_LAND") &&
                                           animator.HasState(0, fallState) && animator.HasState(0, seatLandState) && animator.HasState(0, floorLandState);

    /// <summary>She is in the air, falling.</summary>
    public bool Falling => _trip is { Fall: true };

    /// <summary>She lands in her seat now: the sit pose comes after it.</summary>
    bool LandingInSeat => animator.GetCurrentAnimatorStateInfo(0).fullPathHash == seatLandState;

    struct FallLanding
    {
        public IntPtr Window;   // zero: the bottom of Monitor
        public RectInt Monitor;
        public float Top;
        public float Fraction;
        public bool InSeat;     // she lands sitting (else on her feet)
    }

    /// <summary>
    /// What held her is gone: she falls, if that is turned on and there is something further down. False: she stays where
    /// she is. <paramref name="velocity"/>: how fast she goes already (px/s); <paramref name="front"/>: how she stands facing
    /// the user, if she is turned now; <paramref name="sat"/>: she sat there (another window with its edge there is as good:
    /// a tiled one that took the place of the one that was closed); <paramref name="always"/>: also with falling turned off.
    /// </summary>
    bool BeginFall(string why, Vector2 velocity = default, Quaternion? front = null, bool sat = false, bool always = false)
    {
        if (!SaveLoadHandler.Instance.data.windowFalling && !always || _trip != null || Traveling || animator == null || controller == null ||
            !isActiveAndEnabled || controller.isDragging || _preview != null || OnBed || IsSitBlocked() || BigScreen != null && BigScreen.IsBigScreenActive ||
            Hide is { Peeking: true } or { ComingOut: true }) return false;
        float unit = PushUnitPx();
        if (unit < 12f || !ComputeDesktopFromWorld(animator.transform.position, out float x, out float ground)) return false;
        AnimationPrefs.JumpEntry kind = null;
        if (!HasFallClips)
        {
            // (a jump whose time in the air loops: it may take any time; one that is on for her model, if any is)
            var jumps = JumpsOn();
            if (jumps.Count == 0) jumps = AnimationPrefs.Animations.jumps.Where(HasJumpStates).ToList();
            kind = jumps.Find(j => j.airLoops) ?? jumps.FirstOrDefault();
            if (kind == null) return false;
        }
        UpdateCachedWindows();
        if (sat && SeatHere(x, ground - _seatRise * unit, 0.2f * unit) is { } same)
        {
            SnapTo(same);
            return true;
        }
        // (landing on her feet, they are far below her seat now: what is between the two is under her too, she hops up onto it)
        float from = sat && !HasFallClips ? ground - _seatRise * unit - _soleBelowGround : ground;
        if (NextLanding(x, from, ground, unit) is not { } landing) return false;
        float drop = landing.Top - FallContact(landing, ground, unit);
        if (drop < unit * FallLeast)
        {
            // hardly a fall. There already: nothing to do; else (from a low seat her feet are below the bottom of the screen)
            // a small hop, up over it first
            if (Mathf.Abs(drop) < 3f) return false;
            velocity.y = -Mathf.Sqrt(2f * FallGravity * unit * (Mathf.Max(0f, -drop) + unit * FallLeast));
        }

        EndLean("she falls");
        EndSqueeze("she falls");
        _poseSwitch = null;
        _poseBlendStart = -1f;
        _hanging = null;
        _trip = new Trip
        {
            Fall = true, Jump = true, JumpKind = kind, Phase = 70, PhaseStart = Time.unscaledTime, HipHeight = StandingHipHeightPx(),
            BaseRotation = front ?? animator.transform.rotation, WalkRotation = animator.transform.rotation,
            FallSpeed = velocity, FallAt = new Vector2(x, ground), Target = LandingTarget(landing, x),
        };
        _traveler = this;
        WindowManager.Instance.SetMovedByCode(true);
        animator.SetBool(isWalkingParam, false);
        animator.SetFloat(jumpAirSpeedParam, 1f);
        animator.CrossFadeInFixedTime(HasFallClips ? fallState : JumpState(kind, "Air"), 0.12f, 0, 0f);
        SitDebug($"falls ({why}) towards {_trip.Target.Name} at {landing.Top:F0}", false);
        return true;
    }

    float _airborneSince = -1f, _nextAirborneFall;
    bool _airborneWasDragging, _airborneDropped;
    // in the air for this long, she falls: just put down, and otherwise (something else may be about to take her somewhere)
    const float DroppedInAirSeconds = 0.05f, InAirSeconds = 0.4f;

    /// <summary>
    /// She is on nothing (put down in mid-air, just started, came out from a side edge up there): she falls, until she
    /// lands on something. Near an edge she steps onto it instead. (Leaning on a window's side comes after that.)
    /// </summary>
    void UpdateAirborne()
    {
        bool dragging = controller.isDragging;
        if (_airborneWasDragging && !dragging) _airborneDropped = true;
        _airborneWasDragging = dragging;
        if (dragging || !InTheAir(out float x, out float sole))
        {
            _airborneSince = -1f;
            if (dragging || _trip != null || snappedHWND != IntPtr.Zero || _hanging != null) _airborneDropped = false;
            return;
        }
        float now = Time.unscaledTime;
        if (_airborneSince < 0f) _airborneSince = now;
        if (now - _airborneSince < (_airborneDropped ? DroppedInAirSeconds : InAirSeconds) || now < _nextAirborneFall) return;
        _nextAirborneFall = now + 0.5f;
        if (FindEdge(x, sole) != null)
        {
            // (put down: UpdateStand does it once she stands)
            if (_droppedAt < 0f) FindEdgeToStandOn();
            return;
        }
        _airborneDropped = false;
        BeginFall("nothing under her");
    }

    /// <summary>Nothing holds her, and her soles (where they are when she stands) aren't on the bottom of a monitor.</summary>
    bool InTheAir(out float x, out float sole)
    {
        x = sole = 0f;
        if (!SaveLoadHandler.Instance.data.windowFalling || _trip != null || Traveling || snappedHWND != IntPtr.Zero || _hanging != null || _stand != null ||
            _lean != null || _squeeze != null || _push != null || _preview != null || OnBed || _onBottom || _spawnSettle || !SizeSettled ||
            Hide is { Peeking: true } or { ComingOut: true } || BigScreen != null && (BigScreen.IsBigScreenActive || BigScreen.HasCamera) ||
            MenuActions.IsMovementBlocked() || TutorialMenu.IsActive || WaylandLayerHost.Active && !WaylandLayerHost.Instance.SurfaceCreated) return false;
        // (put down, she goes from the carried pose straight into falling; otherwise only from standing idle)
        if (!_airborneDropped && (animator.IsInTransition(0) || animator.GetCurrentAnimatorStateInfo(0).fullPathHash != idleState)) return false;
        if (!ComputeZoneDesktop(out x, out _) || !StandingSoleDesktopY(out sole)) return false;
        foreach (var m in WindowManager.Instance.GetAllMonitors().Values)
            if (x >= m.x && x < m.xMax && Mathf.Abs(m.yMax - sole) <= GroundReach) return false;
        return true;
    }

    /// <summary>A window with its top edge at <paramref name="y"/>, about, that she can sit on at <paramref name="x"/>.</summary>
    WindowEntry? SeatHere(float x, float y, float within)
    {
        var wm = WindowManager.Instance;
        for (int i = cachedWindows.Count - 1; i >= 0; i--)
        {
            var w = cachedWindows[i];
            if (w.hwnd == unityHWND || !wm.GetWindowRect(w.hwnd, out RectInt r) || x < r.x || x > r.xMax || Mathf.Abs(r.y - y) > within ||
                wm.IsWindowMaximized(w.hwnd) || wm.IsWindowFullscreen(w.hwnd) || !wm.IsWindowVisible(w.hwnd) ||
                IsOccludedByHigherWindowsAtPoint(w.hwnd, Mathf.RoundToInt(x), r.y)) continue;
            w.rect = RECT.FromRect(r);
            return w;
        }
        return null;
    }

    /// <summary>
    /// Before she took off: what she wanted to jump to is gone, what she is on isn't. She stays there (sits down again,
    /// if <paramref name="sat"/>).
    /// </summary>
    void StayBeforeTakeOff(Trip trip, bool sat)
    {
        SitDebug($"{trip.Target.Name} is gone: she stays", false);
        if (!float.IsNaN(trip.AirTop))
        {
            if (trip.FromHang) LoseGround(trip, "she let go of the bar already");
            else EndTrip(false);
            return;
        }
        if (!sat) { StayStanding(trip); return; }
        EndTrip(false);
        UpdateCachedWindows();
        foreach (var w in cachedWindows)
        {
            // (no surface: she sat on the bottom of the screen)
            if (!(trip.Surface != IntPtr.Zero ? w.hwnd == trip.Surface : IsBottomEdgeOf(w.hwnd, trip.SurfaceMonitor)) || !WindowManager.Instance.GetWindowRect(w.hwnd, out RectInt r)) continue;
            var seat = w;
            seat.rect = RECT.FromRect(r);
            SnapTo(seat);
            return;
        }
        BeginFall("what she sat on is gone");
    }

    /// <summary>A trip lost what it was on or went to: she falls, or it just ends where she is.</summary>
    void LoseGround(Trip trip, string why)
    {
        var velocity = Vector2.zero;
        if (trip.Phase is 42 or 81 && trip.Duration > 0f)
        {
            // (as fast as the arc has her now)
            float u = Mathf.Clamp01((Time.unscaledTime - trip.PhaseStart) / trip.Duration);
            velocity = new Vector2((trip.LastTo.x - trip.Root0.x) / trip.Duration,
                (trip.LastTo.y - trip.Root0.y - trip.Arc * 4f * (1f - 2f * u)) / trip.Duration);
        }
        var turned = animator.transform.rotation;
        // (before she turned, the trip knows no front of its own yet)
        var front = trip.Phase == 20 || trip.BaseRotation.Equals(default(Quaternion)) ? turned : trip.BaseRotation;
        EndTrip(false);
        if (!BeginFall(why, velocity, front)) return;
        animator.transform.rotation = turned;
        _trip.WalkRotation = turned;
    }

    MoveTarget LandingTarget(FallLanding l, float x) => new MoveTarget
    {
        Window = l.Window, Monitor = l.Monitor, Spot = new Vector2(x, l.Top), Fraction = l.Fraction,
        Name = l.Window == IntPtr.Zero ? "the bottom of a monitor" : WindowManager.Instance.GetClassName(l.Window),
    };

    /// <summary>What of her lands (desktop y), when her model's ground is at <paramref name="ground"/>: her seat or her soles.</summary>
    float FallContact(FallLanding l, float ground, float unit) => l.InSeat ? ground - _seatRise * unit : ground + _soleBelowGround;

    /// <summary>
    /// The first thing under her at <paramref name="x"/>, not above what of her lands on it was when her model's ground
    /// was at <paramref name="from"/>; it is at <paramref name="ground"/> now.
    /// </summary>
    FallLanding? NextLanding(float x, float from, float ground, float unit)
    {
        var wm = WindowManager.Instance;
        var monitors = wm.GetAllMonitors().Values.ToList();
        if (monitors.Count == 0) return null;
        // (the monitor her body is on: her feet may be under its bottom while she sits near it)
        var monitor = MonitorAt(monitors, x, ground - unit) ?? NearestMonitor(monitors, x, ground - unit);
        var best = new FallLanding { Monitor = monitor, Top = monitor.yMax };
        if (!SaveLoadHandler.Instance.data.enableWindowSitting) return best;
        bool found = false;
        foreach (var w in cachedWindows)
        {
            if (!wm.GetWindowRect(w.hwnd, out RectInt r) || x < r.x || x > r.xMax || wm.IsWindowMaximized(w.hwnd) || wm.IsWindowFullscreen(w.hwnd)) continue;
            var l = new FallLanding { Window = w.hwnd, Monitor = monitor, Top = r.y, InSeat = HasFallClips, Fraction = (x - r.x) / Mathf.Max(1f, r.width) };
            // (a pixel or two: where she stood on it may be that much off)
            // (the monitor's bottom is in the list too where she may sit on it: she lands on her feet there)
            if (r.y > monitor.yMax - 4 || r.y < FallContact(l, from, unit) - 2f || found && r.y >= best.Top) continue;
            // room for her above it, and nothing over it there
            if (r.y - monitor.y < unit * 0.9f) continue;
            int px = Mathf.RoundToInt(x);
            if (IsOccludedByHigherWindowsAtPoint(w.hwnd, px, r.y) || IsOccludedByHigherWindowsAtPoint(w.hwnd, px, r.y - 4)) continue;
            best = l;
            found = true;
        }
        return best;
    }

    /// <summary>Phase 70: falling; 71: landing on her feet with the Steam version's clip.</summary>
    void UpdateFall(Trip trip, float t)
    {
        float unit = PushUnitPx();
        if (!ComputeDesktopFromWorld(animator.transform.position, out float x, out float ground) || unit < 12f) { EndTrip(false); return; }
        if (trip.Phase == 71)
        {
            // (the clip goes back to Idle by itself)
            var state = animator.GetCurrentAnimatorStateInfo(0);
            if (t > 0.3f && state.fullPathHash == idleState && !animator.IsInTransition(0) || t > 2f) EndTrip(true);
            return;
        }
        if (Time.unscaledTime >= _nextFallWindows)
        {
            _nextFallWindows = Time.unscaledTime + 0.05f;
            UpdateCachedWindows();
        }
        // turned back to the user on the way
        animator.transform.rotation = Quaternion.Slerp(trip.WalkRotation, trip.BaseRotation, Mathf.SmoothStep(0f, 1f, t / 0.3f));
        // (a long frame: not through something)
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        var from = trip.FallAt;
        trip.FallSpeed.y = Mathf.Min(trip.FallSpeed.y + FallGravity * unit * dt, FallMaxSpeed * unit);
        trip.FallSpeed.x *= Mathf.Exp(-1.5f * dt);
        trip.FallAt += trip.FallSpeed * dt;
        var landing = NextLanding(trip.FallAt.x, from.y, trip.FallAt.y, unit);
        if (landing is not { } l) { EndTrip(false); return; }
        // (not off the side of the screen)
        trip.FallAt.x = Mathf.Clamp(trip.FallAt.x, l.Monitor.x + 0.3f * unit, l.Monitor.xMax - 0.3f * unit);
        float left = l.Top - FallContact(l, trip.FallAt.y, unit);
        bool lands = left <= 0f && trip.FallSpeed.y > 0f;
        if (lands) trip.FallAt.y += left;
        MoveRootTo(trip.FallAt);

        if (HasFallClips)
        {
            var state = animator.GetCurrentAnimatorStateInfo(0);
            bool falls = state.fullPathHash == fallState;
            // how long until she lands, about; the clip gets to its landing pose by then
            float v = trip.FallSpeed.y, g = FallGravity * unit;
            float remains = (Mathf.Sqrt(Mathf.Max(0f, v * v + 2f * g * left)) - v) / g;
            if (falls && !trip.Touching)
            {
                float at = state.normalizedTime * state.length, to = l.InSeat ? FallSeated : FallArmsUp;
                animator.SetFloat(jumpAirSpeedParam, Mathf.Clamp((to - at) / Mathf.Max(0.05f, remains), 0.05f, 2f));
                if (l.InSeat && at > 0.55f) MeasureSeatRise(unit);
            }
            if (!l.InSeat && !trip.Touching && (remains < FloorTouch || lands))
            {
                // her feet reach for the ground a moment before
                trip.Touching = true;
                animator.CrossFadeInFixedTime(floorLandState, 0.08f, 0, Mathf.Max(0f, FloorTouch - remains));
            }
        }
        if (!lands) return;

        trip.Target = LandingTarget(l, trip.FallAt.x);
        animator.transform.rotation = trip.WalkRotation = trip.BaseRotation;
        SitDebug($"landed on {trip.Target.Name} at {l.Top:F0}{(l.InSeat ? ", sitting" : "")}", false);
        if (l.InSeat)
        {
            LandInSeat(trip);
            return;
        }
        trip.PhaseStart = Time.unscaledTime;
        if (HasFallClips)
        {
            trip.Phase = 71;
            return;
        }
        // like at the end of a jump: she catches herself, and sits down if it is a seat
        animator.CrossFadeInFixedTime(JumpState(trip.JumpKind, "Land"), 0.08f);
        SetLandingSurface(trip);
        if (SurfaceNow(trip, out float edge, out float top) && WindowManager.Instance.GetWindowRect(unityHWND, out RectInt me))
        {
            trip.WalkX = me.x - edge;
            trip.SoleOffset = me.y - top;
        }
        trip.LandVel = trip.LandDone = 0f;
        trip.Phase = 43;
    }

    /// <summary>She comes down on the trip's seat in a sitting pose: she sits there, first in the landing's pose.</summary>
    void LandInSeat(Trip trip)
    {
        SitAtTarget(trip);
        if (snappedHWND == IntPtr.Zero)
        {
            // (it went away or was covered in the same moment: she falls on)
            return;
        }
        animator.CrossFadeInFixedTime(seatLandState, 0.06f, 0, 0f);
    }

    // of the landing: how far the bottom of her seat is below her hips bone (px), and when to measure it on the mesh again
    float _seatUnderHips = float.NaN, _nextSeatUnderHips;

    /// <summary>
    /// While she lands in her seat: the clip straightens her up from the crouch she came down in, so her hips rise over her
    /// model's ground, the more the longer her legs are. Her seat stays on the edge meanwhile.
    /// </summary>
    void KeepLandingSeat()
    {
        bool landing = snappedHWND != IntPtr.Zero && !controller.isDragging && _trip == null &&
                       (LandingInSeat || animator.IsInTransition(0) && animator.GetNextAnimatorStateInfo(0).fullPathHash == seatLandState);
        if (!landing)
        {
            _seatUnderHips = float.NaN;
            return;
        }
        if (_postSettleRecalib || !SizeSettled || boneHips == null || !WindowManager.Instance.GetWindowRect(snappedHWND, out RectInt r) ||
            !ComputeDesktopFromWorld(boneHips.position, out _, out float hips)) return;
        if (float.IsNaN(_seatUnderHips) || Time.unscaledTime >= _nextSeatUnderHips)
        {
            if (!LowestContactDesktopY(new[] { SeatContact.Pelvis }, out float seat)) return;
            _seatUnderHips = seat - hips;
            _nextSeatUnderHips = Time.unscaledTime + 0.12f;
        }
        CalibrateSeatAnchorToDesktopY(hips + _seatUnderHips);
        _snapSmoothingActive = false;
        PinToTarget(RECT.FromRect(r));
    }

    /// <summary>In a sitting pose in the air: how high her seat is above her model's ground, for landing on it.</summary>
    void MeasureSeatRise(float unit)
    {
        if (_seatRiseMeasured || !LowestContactDesktopY(new[] { SeatContact.Pelvis }, out float seat) ||
            !ComputeDesktopFromWorld(animator.transform.position, out _, out float ground)) return;
        _seatRiseMeasured = true;
        float rise = (ground - seat) / unit;
        SitDebug($"her seat is {rise:F3} of her size above her ground when she lands (taken for {_seatRise:F3} before)", false);
        if (rise is > 0.6f and < 1.2f) _seatRise = rise;
    }
}
