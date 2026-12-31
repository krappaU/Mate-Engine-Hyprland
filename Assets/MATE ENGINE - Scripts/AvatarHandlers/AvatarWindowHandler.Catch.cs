using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// Playing with the cursor: moved about just above her head while she stands or sits somewhere, she jumps at it now and
/// then: she looks up at it first and crouches (AvatarWindowHandler.Stalk.cs). If it is still there she gets hold of it
/// and hangs from it (the Hang state), swinging, wherever it goes, until it is shaken (quick turns; just moving fast is
/// a ride), held still with her at an edge (she is put down there), brought so low that she is on the floor, or her
/// arms get tired. Then she falls (AvatarWindowHandler.Fall.cs), as when she misses. Phases 89 (crouching, when she had
/// to get up first), 90 (taking off), 91 (in the air) and 92 (holding on) of a trip. Her hands are a little below the
/// cursor's tip, so clicks still go to what is under it. Not where the desktop doesn't tell where the pointer is
/// (niri).
/// </summary>
public partial class AvatarWindowHandler
{
    // MATEENGINE_CATCH=1: always, as soon as it is there
    static readonly bool ForceCatch = Environment.GetEnvironmentVariable("MATEENGINE_CATCH") == "1";
    // it must stay in reach this long; then she tries this often (per look), and only for a cursor that is being moved
    const float CatchDwellSeconds = 0.45f, CatchLookEvery = 0.1f, CatchChance = 0.12f, CatchMovedSeconds = 3f;
    // after this many misses in a row she leaves it for longer
    const int CatchTries = 3;
    // in her size: how far to the side of her it may be; how far over her raised hands (below: she draws up her legs)
    const float CatchSide = 0.6f, CatchHighest = 1.05f, CatchLowest = -0.3f;
    // ... how near her hands must get to it, and how fast it may be (per s)
    const float CatchNearX = 0.32f, CatchNearY = 0.24f, CatchFastest = 6f;
    const float HoldLeast = 12f, HoldMost = 20f;
    // shaking: the cursor's turns within this long add up to this many degrees, at this speed (in her size per s)
    const float ShakeSeconds = 1.1f, ShakeDegrees = 480f, ShakeSpeed = 4.5f;
    // held still this long, she is put down where she is; only once it took her this far (in her size)
    const float PutSeconds = 0.5f, PutAway = 0.5f;
    const float SwingMost = 60f, TuckMost = 0.38f;

    sealed class CursorHold
    {
        public bool Sat;            // she sat when she saw it
        public bool Crouches;       // she has yet to crouch (she sat or leaned)
        public Vector2 Pointer;     // the cursor (desktop px), and how fast it goes (smoothed)
        public Vector2 Velocity;
        public Vector2 CaughtAt;
        public bool Away;           // it took her somewhere
        public float Until, StillSince, SunkSince = -1f, LostSince = -1f, PastTop = -1f;
        public Vector2 StillAt;
        public float Swing, SwingSpeed, LastVelocityX; // degrees, + to the right
        public float Lower;         // it is this far under her raised hands: she takes it on the way up, and draws up her legs
        public Vector2 Offset;      // her hands from where they belong, when she got it: fades out
        public bool OffsetKnown;
        public float Tuck;          // how far her feet are drawn up (px)
        // shaking
        public Vector2 Anchor, LastWay;
        public float AnchorAt, LastWayAt = -10f;
        public readonly Queue<(float At, float Turn)> Turns = new Queue<(float, float)>();
    }

    const string ShakenOff = "shaken off";

    CursorHold _cursor;
    float _nextCatchLook, _nextCatchAt, _catchSince = -1f, _catchPointerMoved = -10f;
    Vector2Int _catchPointer;
    int _catchMisses;

    /// <summary>She hangs from the cursor, or is jumping at it.</summary>
    public bool CatchingCursor => _trip is { Phase: >= 90 and <= 92 };

    /// <summary>The cursor is in her hands (any avatar's): what else reacts to it near her waits.</summary>
    public static bool HoldsCursor => _traveler != null && _traveler.CatchingCursor;

    /// <summary>Notices the cursor above her, and jumps at it.</summary>
    void UpdateCatch()
    {
        float now = Time.unscaledTime;
        if (now < _nextCatchLook) return;
        _nextCatchLook = now + CatchLookEvery;
        if (!SaveLoadHandler.Instance.data.catchCursor || !WindowManager.Instance.GetDesktopPointer(out var pointer))
        {
            _catchSince = -1f;
            EndStalk("it is gone");
            return;
        }
        if ((pointer - _catchPointer).sqrMagnitude > 9) _catchPointerMoved = now;
        _catchPointer = pointer;
        if (_stalk != null)
        {
            UpdateStalk(pointer, now);
            return;
        }
        if (now < _nextCatchAt && !ForceCatch || !InReach(pointer, out _) || CatchBlocker() is { } blocker && Blocked(blocker))
        {
            _catchSince = -1f;
            return;
        }
        if (_catchSince < 0f) _catchSince = now;
        if (now - _catchSince < CatchDwellSeconds || now - _catchPointerMoved > CatchMovedSeconds) return;
        if (!ForceCatch && UnityEngine.Random.value > CatchChance) return;
        _catchSince = -1f;
        _catchBlocked = null;
        BeginStalk();
    }

    string _catchBlocked;

    /// <summary>(For the log: once per reason.)</summary>
    bool Blocked(string why)
    {
        if (_catchBlocked != why) SitDebug($"the cursor is above her, but: {why}", false);
        _catchBlocked = why;
        return true;
    }

    /// <summary>She stands or sits on something, with nothing else going on: null; else what keeps her from it.</summary>
    string CatchBlocker()
    {
        if (_trip != null || Traveling || _hanging != null || OnBed || controller.isDragging) return "she is on her way, hangs or lies";
        if (_push != null || _lean != null && _lean.Phase != LeanPhase.Lean || _squeeze != null || _follow != null) return "a window";
        if (_preview != null || controller.Performing || Blending || Gesturing || _poseSwitch != null || animator.IsInTransition(0)) return "an animation";
        if (IsEating || IsDrinking || AvatarFoodController.Feeding) return "food";
        if (MEInput.GetMouseButton(0) || MenuActions.IsAnyMenuOpen() || TutorialMenu.IsActive) return "a button or a menu";
        if (!SizeSettled || BigScreen != null && (BigScreen.IsBigScreenActive || BigScreen.HasCamera)) return "her size";
        if (Hide is { Peeking: true } or { ComingOut: true }) return "she hides";
        if (HangsOn().Count == 0 || ReachKind() == null) return "she has no animation for it";
        if (IsSitting) return LandingInSeat || _postSettleRecalib ? "she just sat down" : null;
        if (AnyBool(ref _leanBlockers, LeanBlockers)) return "what she does";
        // (leaning, she stands on something too, but not idle)
        return _lean != null ? _grounded ? null : "she leans" : StandsOnSomething ? null : "she stands on nothing";
    }

    /// <summary>The jump she reaches up with (null: she has none).</summary>
    AnimationPrefs.JumpEntry ReachKind()
    {
        if (UpsideClips && animator.HasState(0, reachState)) return ReachJump;
        var on = JumpsOn();
        return on.Find(j => j.airLoops) ?? on.FirstOrDefault();
    }

    /// <summary>
    /// The cursor is above her where she can jump at it. <paramref name="over"/>: how far it is over her raised hands when
    /// she stands on what she is on (px). <paramref name="slack"/>: this much further (in her size) counts too.
    /// </summary>
    bool InReach(Vector2 pointer, out float over, float slack = 0f)
    {
        over = 0f;
        float unit = PushUnitPx(), hands = HangDropPx();
        if (unit < 12f || hands <= 0f || !ComputeZoneDesktop(out float hx, out _)) return false;
        float ground;
        if (snappedHWND != IntPtr.Zero)
        {
            if (!WindowManager.Instance.GetWindowRect(snappedHWND, out RectInt r)) return false;
            ground = r.y;
        }
        else if (!StandingSoleDesktopY(out ground)) return false;
        over = ground - hands - HoldPoint(pointer, unit).y;
        return Mathf.Abs(pointer.x - hx) <= (CatchSide + slack) * unit && over >= (CatchLowest - slack) * unit && over <= (CatchHighest + slack) * unit;
    }

    /// <summary>Where her hands hold the cursor: below its tip, which stays free.</summary>
    static Vector2 HoldPoint(Vector2 pointer, float unit) => pointer + new Vector2(5f, 8f + 0.1f * unit);

    void StartCatch(Vector2 pointer)
    {
        IntPtr surface;
        RectInt monitor;
        bool leaned = _lean != null;
        if (leaned)
        {
            surface = _stand?.Window ?? IntPtr.Zero;
            monitor = _groundMonitor;
            EndLean("she sees the cursor");
        }
        else if (!CurrentSurface(out surface, out monitor)) return;
        MeasureStandingSoles();
        bool sat = snappedHWND != IntPtr.Zero;
        if (sat) ClearSnapAndHide();
        _poseSwitch = null;
        _poseBlendStart = -1f;
        _cursor = new CursorHold { Sat = sat, Crouches = sat || leaned, Pointer = pointer };
        _trip = new Trip
        {
            // (Stands: she needs no seat for it)
            Target = new MoveTarget { Monitor = monitor, Spot = pointer, Name = "the cursor" },
            Jump = true, Catch = true, Surface = surface, SurfaceMonitor = monitor, PhaseStart = Time.unscaledTime, HipHeight = StandingHipHeightPx(),
        };
        _traveler = this;
        WindowManager.Instance.SetMovedByCode(true);
        if (sat)
        {
            _trip.Phase = 20;
            SitDebug("gets up to jump at the cursor", false);
        }
        else BeginCatch(_trip);
    }

    /// <summary>She stands: she crouches to jump, if it is still there.</summary>
    void BeginCatch(Trip trip)
    {
        trip.BaseRotation = trip.WalkRotation = animator.transform.rotation;
        if (_cursor.Crouches)
        {
            _cursor.Crouches = false;
            trip.Phase = 89;
            trip.PhaseStart = Time.unscaledTime;
            return;
        }
        trip.JumpKind = ReachKind();
        trip.Phase = 90;
        trip.PhaseStart = Time.unscaledTime;
        if (trip.JumpKind == null || !TrackPointer(_cursor) || !InReach(_cursor.Pointer, out _)) { GiveUpCatch(trip); return; }
        animator.SetFloat(jumpAirSpeedParam, 1f);
        animator.CrossFadeInFixedTime(JumpState(trip.JumpKind, "Start"), 0.12f, 0, 0f);
        SitDebug($"jumps at the cursor at {_cursor.Pointer}", false);
    }

    /// <summary>It went away before she jumped: she stays, or sits down again.</summary>
    void GiveUpCatch(Trip trip)
    {
        CatchAgainIn(UnityEngine.Random.Range(3f, 6f));
        StayBeforeTakeOff(trip, _cursor is { Sat: true });
    }

    void CatchAgainIn(float seconds) => _nextCatchAt = Time.unscaledTime + seconds;

    /// <summary>Where the cursor is now. False: the desktop doesn't tell anymore.</summary>
    bool TrackPointer(CursorHold c)
    {
        if (!WindowManager.Instance.GetDesktopPointer(out var at)) return false;
        float dt = Mathf.Max(0.001f, Time.unscaledDeltaTime);
        c.Velocity = Vector2.Lerp(c.Velocity, (at - c.Pointer) / dt, 1f - Mathf.Exp(-14f * dt));
        c.Pointer = at;
        return true;
    }

    void UpdateCatchTrip(Trip trip, float t)
    {
        float unit = PushUnitPx();
        var c = _cursor;
        if (c == null || unit < 12f) { EndTrip(false); return; }
        bool known = TrackPointer(c);
        switch (trip.Phase)
        {
            case 89: // she got up: she crouches (ApplyStalk)
                if (!SurfaceNow(trip, out _, out _)) { LoseGround(trip, "what she stands on is gone"); return; }
                if (t >= CrouchSeconds) BeginCatch(trip);
                return;
            case 90: // the window stays put until her feet leave the ground
            {
                if (!SurfaceNow(trip, out _, out _)) { LoseGround(trip, "what she jumped from is gone"); return; }
                if (t < trip.JumpKind.takeOff) return;
                if (!known || !InReach(c.Pointer, out float over)) { GiveUpCatch(trip); return; }
                if (!ComputeDesktopFromWorld(animator.transform.position, out float x, out float ground)) { EndTrip(false); return; }
                // as high as it takes, a little over it; and across to where it is now (not where it will be)
                float rise = Mathf.Max(0.06f * unit, over + 0.06f * unit), g = FallGravity * unit;
                float up = Mathf.Sqrt(2f * g * rise);
                c.Lower = Mathf.Max(0f, -over);
                trip.FallAt = new Vector2(x, ground);
                trip.FallSpeed = new Vector2((HoldPoint(c.Pointer, unit).x - x) / (up / g), -up);
                PickHang();
                // (its arms are up: she reaches for it)
                animator.CrossFadeInFixedTime(hangState, 0.2f);
                trip.Phase = 91;
                trip.PhaseStart = Time.unscaledTime;
                return;
            }
            case 91: // in the air: hers if it is by her hands
            {
                float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
                trip.FallSpeed.y += FallGravity * unit * dt;
                trip.FallAt += trip.FallSpeed * dt;
                MoveRootTo(trip.FallAt);
                if (known && t > 0.12f && GripDesktop(out var grip))
                {
                    var d = grip - HoldPoint(c.Pointer, unit);
                    if (Mathf.Abs(d.x) < CatchNearX * unit && d.y < CatchNearY * unit && d.y > -CatchNearY * unit - c.Lower && c.Velocity.magnitude < CatchFastest * unit)
                    {
                        Caught(trip, c);
                        return;
                    }
                }
                if (trip.FallSpeed.y <= 0f) return;
                if (c.PastTop < 0f) c.PastTop = Time.unscaledTime;
                if (Time.unscaledTime - c.PastTop < 0.1f) return;
                _catchMisses++;
                bool enough = _catchMisses >= CatchTries;
                if (enough) _catchMisses = 0;
                CatchAgainIn(enough ? UnityEngine.Random.Range(20f, 40f) : UnityEngine.Random.Range(1.5f, 3.5f));
                LetGoOfCursor(trip, "missed it", trip.FallSpeed);
                return;
            }
            default:
                UpdateCursorHold(trip, c, known, unit, t);
                return;
        }
    }

    void Caught(Trip trip, CursorHold c)
    {
        float now = Time.unscaledTime;
        trip.Phase = 92;
        trip.PhaseStart = now;
        c.CaughtAt = c.StillAt = c.Anchor = c.Pointer;
        c.StillSince = c.AnchorAt = now;
        c.Until = now + UnityEngine.Random.Range(HoldLeast, HoldMost);
        // (what she had of her jump goes into the swing)
        c.SwingSpeed = Mathf.Clamp(trip.FallSpeed.x / Mathf.Max(1f, PushUnitPx()) * 60f, -90f, 90f);
        _catchMisses = 0;
        SitDebug($"has the cursor at {c.Pointer}", false);
    }

    /// <summary>Phase 92: she swings under it; what makes her let go. <see cref="HoldCursorGrip"/> keeps her hands on it.</summary>
    void UpdateCursorHold(Trip trip, CursorHold c, bool known, float unit, float t)
    {
        float now = Time.unscaledTime;
        if (!known)
        {
            if (c.LostSince < 0f) c.LostSince = now;
            if (now - c.LostSince > 0.5f) LetGoOfCursor(trip, "it is gone", Vector2.zero);
            return;
        }
        c.LostSince = -1f;
        Swing(c, unit);
        animator.transform.rotation = targetCamera != null
            ? Quaternion.AngleAxis(c.Swing, targetCamera.transform.forward) * trip.BaseRotation : trip.BaseRotation;

        if (BigScreen != null && BigScreen.IsBigScreenActive) { EndTrip(false); return; }
        if (MenuActions.IsAnyMenuOpen()) { LetGoOfCursor(trip, "a menu is open", Vector2.zero); return; }
        if (Shaken(c, unit, now)) { LetGoOfCursor(trip, ShakenOff, Vector2.ClampMagnitude(c.Velocity, 3f * unit)); return; }
        if (now > c.Until) { LetGoOfCursor(trip, "her arms are tired", Vector2.ClampMagnitude(c.Velocity, unit)); return; }

        if (Vector2.Distance(c.Pointer, c.CaughtAt) > PutAway * unit) c.Away = true;
        if (Vector2.Distance(c.Pointer, c.StillAt) > 6f)
        {
            c.StillAt = c.Pointer;
            c.StillSince = now;
        }
        if (!ComputeDesktopFromWorld(animator.transform.position, out float x, out float ground)) return;
        // her feet: drawn up when the floor is that near; lower still, she stands on it
        float sunk = GripDesktop(out var grip) && FloorUnder(trip, c, grip.x, out float floor) ? grip.y + HangDropPx() - floor : 0f;
        c.Tuck = Mathf.Lerp(c.Tuck, Mathf.Clamp(sunk, 0f, TuckMost * unit), 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime));
        if (sunk > (TuckMost + 0.05f) * unit)
        {
            if (c.SunkSince < 0f) c.SunkSince = now;
            if (now - c.SunkSince > 0.15f) { LetGoOfCursor(trip, "put down on the floor", Vector2.zero); return; }
        }
        else c.SunkSince = -1f;

        if (!c.Away || now - c.StillSince < PutSeconds || Mathf.Abs(c.Swing) > 12f) return;
        UpdateCachedWindows();
        if (SaveLoadHandler.Instance.data.enableWindowSitting && SeatHere(x, ground - _seatRise * unit, 0.2f * unit) != null)
            LetGoOfCursor(trip, "put down on a seat", Vector2.zero, true);
        else if (FindEdge(x, ground + _soleBelowGround) != null || sunk > 0f)
            LetGoOfCursor(trip, "put down", Vector2.zero);
    }

    /// <summary>What her feet would go through: the bottom of the screen, or what she jumped from, until it took her away.</summary>
    bool FloorUnder(Trip trip, CursorHold c, float x, out float floor)
    {
        floor = 0f;
        if (!c.Away && SurfaceNow(trip, out _, out floor)) return true;
        var monitors = WindowManager.Instance.GetAllMonitors().Values.ToList();
        if (MonitorAt(monitors, c.Pointer.x, c.Pointer.y) is not { } m || MonitorAt(monitors, x, m.yMax + 2) != null) return false;
        floor = m.yMax;
        return true;
    }

    /// <summary>A pendulum under the cursor.</summary>
    static void Swing(CursorHold c, float unit)
    {
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f);
        if (dt <= 0f) return;
        // (its speed is known, smoothed; how that changes pulls her along: she trails behind it)
        float pull = Mathf.Clamp((c.Velocity.x - c.LastVelocityX) / dt / unit, -60f, 60f);
        c.LastVelocityX = c.Velocity.x;
        float a = c.Swing * Mathf.Deg2Rad;
        const float length = 1.3f;
        float speed = -(9f * Mathf.Sin(a) + 0.6f * pull * Mathf.Cos(a)) / length * Mathf.Rad2Deg;
        c.SwingSpeed = (c.SwingSpeed + speed * dt) * Mathf.Exp(-1.6f * dt);
        c.Swing += c.SwingSpeed * dt;
        if (Mathf.Abs(c.Swing) <= SwingMost) return;
        c.Swing = Mathf.Sign(c.Swing) * SwingMost;
        c.SwingSpeed *= -0.2f;
    }

    /// <summary>Its turns at speed, back and forth or in circles, add up; going straight doesn't, however fast.</summary>
    static bool Shaken(CursorHold c, float unit, float now)
    {
        var way = c.Pointer - c.Anchor;
        float least = Mathf.Max(16f, 0.08f * unit), dt = now - c.AnchorAt;
        if (way.magnitude >= least)
        {
            if (way.magnitude / Mathf.Max(0.001f, dt) >= ShakeSpeed * unit)
            {
                if (now - c.LastWayAt < 0.25f) c.Turns.Enqueue((now, Vector2.Angle(c.LastWay, way)));
                c.LastWay = way;
                c.LastWayAt = now;
            }
            c.Anchor = c.Pointer;
            c.AnchorAt = now;
        }
        else if (dt > 0.08f)
        {
            c.Anchor = c.Pointer;
            c.AnchorAt = now;
        }
        while (c.Turns.Count > 0 && c.Turns.Peek().At < now - ShakeSeconds) c.Turns.Dequeue();
        float sum = 0f;
        foreach (var turn in c.Turns) sum += turn.Turn;
        return sum >= ShakeDegrees;
    }

    /// <summary>She lets go (or didn't get it), and falls, also with falling turned off: she can't stay up there.</summary>
    void LetGoOfCursor(Trip trip, string why, Vector2 velocity, bool sat = false)
    {
        SitDebug($"lets go of the cursor: {why}", false);
        // (shaken off: she takes the hint for a while)
        if (trip.Phase == 92) CatchAgainIn(why == ShakenOff ? UnityEngine.Random.Range(60f, 120f) : UnityEngine.Random.Range(25f, 45f));
        var turned = animator.transform.rotation;
        var front = trip.BaseRotation;
        EndTrip(false);
        if (!BeginFall(why, velocity, front, sat, always: true) || _trip == null) return;
        animator.transform.rotation = turned;
        _trip.WalkRotation = turned;
    }

    /// <summary>
    /// After the animation, while she holds the cursor: her hands go where it is (the window by whole pixels, the rest
    /// inside it, like <see cref="HoldGrip"/>), and her legs are drawn up from the floor.
    /// </summary>
    bool HoldCursorGrip()
    {
        if (_trip is not { Phase: 92 } || _cursor is not { } c) return false;
        TuckLegs(c.Tuck);
        JoinHands(Mathf.SmoothStep(0f, 1f, (Time.unscaledTime - _trip.PhaseStart) / 0.2f));
        float px = PxPerWorldUnit();
        if (px <= 0f || !GripDesktop(out var grip) || !WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r)) return false;
        var to = HoldPoint(c.Pointer, PushUnitPx());
        if (!c.OffsetKnown)
        {
            c.OffsetKnown = true;
            c.Offset = grip - to;
        }
        c.Offset *= Mathf.Exp(-14f * Time.unscaledDeltaTime);
        var d = to + c.Offset - grip;
        var whole = Vector2Int.RoundToInt(d);
        if (whole != Vector2Int.zero) WindowManager.Instance.SetWindowPosition(r.position + whole);
        d -= whole;
        var cam = targetCamera.transform;
        _gripShift = (cam.right * d.x - cam.up * d.y) / px;
        return true;
    }

    /// <summary>
    /// The clip holds a bar, her hands as far apart as her shoulders: her forearms lean in until both are on the cursor. Her
    /// elbows stay where they are, beside her head.
    /// </summary>
    void JoinHands(float weight)
    {
        var elbows = new[] { animator.GetBoneTransform(HumanBodyBones.LeftLowerArm), animator.GetBoneTransform(HumanBodyBones.RightLowerArm) };
        var hands = new[] { animator.GetBoneTransform(HumanBodyBones.LeftHand), animator.GetBoneTransform(HumanBodyBones.RightHand) };
        if (weight <= 0f || elbows[0] == null || elbows[1] == null || hands[0] == null || hands[1] == null) return;
        var across = elbows[1].position - elbows[0].position;
        var middle = (elbows[0].position + elbows[1].position) / 2f;
        float apart = across.magnitude;
        if (apart < 1e-4f) return;
        across /= apart;
        for (int i = 0; i < 2; i++)
        {
            var arm = hands[i].position - elbows[i].position;
            float length = arm.magnitude;
            // (half a palm from the middle, each on its side)
            float to = Vector3.Dot(middle - elbows[i].position, across) + (i == 0 ? -0.12f : 0.12f) * length;
            var along = Vector3.ProjectOnPlane(arm, across);
            if (along.sqrMagnitude < 1e-8f) continue;
            to = Mathf.Clamp(to, -0.8f * length, 0.8f * length);
            var way = across * to + along.normalized * Mathf.Sqrt(length * length - to * to);
            var turn = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(arm, way), weight);
            var palm = hands[i].rotation;
            elbows[i].rotation = turn * elbows[i].rotation;
            // (her palms stay about upright)
            hands[i].rotation = Quaternion.Slerp(hands[i].rotation, palm, 0.5f);
        }
    }

    /// <summary>Thighs forward, shins back: her feet come up by <paramref name="by"/> px.</summary>
    void TuckLegs(float by)
    {
        if (by < 1f) return;
        var left = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        var right = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
        var leftShin = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        var rightShin = animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
        float px = PxPerWorldUnit();
        if (left == null || right == null || leftShin == null || rightShin == null || boneLFoot == null || px <= 0f) return;
        float leg = (Vector3.Distance(left.position, leftShin.position) + Vector3.Distance(leftShin.position, boneLFoot.position)) * px;
        var axis = (right.position - left.position).normalized;
        float a = Mathf.Acos(Mathf.Clamp(1f - by / Mathf.Max(1f, leg), 0.35f, 1f)) * Mathf.Rad2Deg;
        foreach (var (thigh, shin) in new[] { (left, leftShin), (right, rightShin) })
        {
            thigh.rotation = Quaternion.AngleAxis(-a, axis) * thigh.rotation;
            shin.rotation = Quaternion.AngleAxis(2f * a, axis) * shin.rotation;
        }
    }
}
