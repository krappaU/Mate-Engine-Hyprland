using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// Moving by herself ("Move on her own", AvatarAutoMove): she floats in the pose she has when carried to another
/// window's top edge, a bar or the screen's bottom edge and sits down there, or to the bottom of a monitor and stands.
/// Targets are what can be seen: windows on the workspaces shown (the window list has only those), at a spot of their
/// top edge no other window covers, never maximized or fullscreen ones, with room above the edge for her.
/// Standing on a monitor's bottom, she walks to another spot of it (the Walk state, an in-place walk cycle: the window
/// moves at her stride), turned sideways, and turns back to the user when she gets there.
/// </summary>
public partial class AvatarWindowHandler
{
    /// <summary>A place to go: a window's top edge (<see cref="Window"/> set), or standing on a monitor's bottom.</summary>
    public struct MoveTarget
    {
        public IntPtr Window;   // zero: standing on the bottom of Monitor
        public float Fraction;  // where along the window's top edge (it may move meanwhile)
        public Vector2 Spot;    // the spot when found: on the edge, or on the monitor's bottom
        public RectInt Monitor;
        public string Name;     // for logs

        public bool Stands => Window == IntPtr.Zero;
    }

    sealed class Trip
    {
        public MoveTarget Target;
        public int Phase;       // 0 getting into the carried pose, 1 floating, 2 standing: feet onto the bottom;
                                // walking: 10 turning to where she goes, 11 walking, 12 turning back
        public bool Walk;
        public float Dir;       // walking: +1 right, -1 left
        public Quaternion BaseRotation, WalkRotation;
        public float WalkX, WalkToX, SpeedPx;
        // how fast the foot on the ground goes back in the window (the window follows it: no sliding)
        public float FootSum, FootTime, LastFootX, ClipSpeedPx;
        public int LastFoot = -1;
        public float PhaseStart;
        public Vector2 From;
        public float Duration, Arc;
        public float HipHeight; // standing: hips above the soles, px
        public float LandShift; // standing: how far the window still goes down (px) to put the soles on the bottom
        public float LandVel, LandDone;
    }

    Trip _trip;
    static AvatarWindowHandler _traveler;

    /// <summary>She is floating somewhere by herself.</summary>
    public static bool Traveling => _traveler != null && _traveler._trip != null;

    /// <summary>She walks along the bottom of a monitor: the window moves under her, her body doesn't.</summary>
    public static bool Walking => Traveling && _traveler._trip.Walk;

    /// <summary>When she last arrived somewhere by herself (unscaled time).</summary>
    public static float ArrivedAt { get; private set; } = -100f;

    const float LiftSeconds = 0.35f;
    const float TurnSeconds = 0.3f;
    static readonly int isWalkingParam = Animator.StringToHash("isWalking");
    // the Walk state is a blend tree of the controller's Walk_* clips, one per WalkIndex (in the order of their names)
    static readonly int walkIndexParam = Animator.StringToHash("WalkIndex");
    List<string> _walkNames;
    int _lastWalk = -1;
    const float SettleStandSeconds = 0.45f;
    const float SpeedPxPerSecond = 1800f;
    static readonly int isDraggingParam = Animator.StringToHash("isDragging");

    /// <summary>
    /// Where she could go now: spots on window top edges, bars and the screen's bottom edges, and standing places on
    /// the bottom of a monitor; on her monitor only, unless <paramref name="otherMonitors"/>.
    /// </summary>
    public List<MoveTarget> FindMoveTargets(bool otherMonitors)
    {
        var targets = new List<MoveTarget>();
        var wm = WindowManager.Instance;
        if (wm == null || animator == null || !ComputeZoneDesktop(out float hx, out float hy)) return targets;
        var monitors = wm.GetAllMonitors().Values.ToList();
        if (monitors.Count == 0) return targets;
        var here = MonitorAt(monitors, hx, hy) ?? monitors[0];
        bool Allowed(RectInt m) => otherMonitors || m.Equals(here);

        float pxPerUnit = PxPerWorldUnit();
        float headroom = boneHips != null && boneHead != null && pxPerUnit > 0f
            ? Vector3.Distance(boneHips.position, boneHead.position) * 1.35f * pxPerUnit
            : 300f;
        float width = Mathf.Max(120f, headroom * 0.6f);

        // the windows that show, bottom to top: on her workspace (the list for sitting), or on all workspaces shown
        var stacking = otherMonitors ? wm.GetVisibleStackingList() : _currentStackingList;
        var windows = cachedWindows;
        if (otherMonitors)
        {
            windows = new List<WindowEntry>();
            FillWindows(windows, stacking);
        }
        foreach (var w in windows)
        {
            if (w.hwnd == snappedHWND || w.hwnd == unityHWND || IsSameProcessWindow(w.hwnd)) continue;
            if (wm.IsWindowMaximized(w.hwnd) || wm.IsWindowFullscreen(w.hwnd)) continue;
            int left = w.rect.Left, right = w.rect.Right, top = w.rect.Top;
            if (right - left < width * 1.5f) continue;
            var spots = new List<int>();
            for (int k = 1; k <= 7; k++)
            {
                int x = left + (right - left) * k / 8;
                var mon = MonitorAt(monitors, x, top - 1);
                if (mon == null || !Allowed(mon.Value)) continue;
                // room above the edge on that monitor, and nothing on top of the edge there
                if (top - mon.Value.y < headroom) continue;
                if (IsOccludedByHigherWindowsAtPoint(w.hwnd, x, top, stacking) ||
                    IsOccludedByHigherWindowsAtPoint(w.hwnd, x, top - 4, stacking)) continue;
                spots.Add(x);
            }
            if (spots.Count == 0) continue;
            int sx = spots[UnityEngine.Random.Range(0, spots.Count)];
            string cls = wm.GetClassName(w.hwnd);
            targets.Add(new MoveTarget
            {
                Window = w.hwnd,
                Fraction = (sx - left) / (float)Mathf.Max(1, right - left),
                Spot = new Vector2(sx, top),
                Monitor = MonitorAt(monitors, sx, top - 1) ?? here,
                Name = cls == "hyprland.imaginary" ? "the screen's bottom edge" : w.isTaskbar ? "a bar" : cls,
            });
        }

        foreach (var m in monitors)
        {
            if (!Allowed(m)) continue;
            // (on her monitor: somewhere else than where she is, if it has room)
            float x = m.x + m.width * UnityEngine.Random.Range(0.15f, 0.85f);
            for (int i = 0; i < 6 && m.Equals(here) && Mathf.Abs(x - hx) < Mathf.Min(300f, m.width * 0.2f); i++)
                x = m.x + m.width * UnityEngine.Random.Range(0.15f, 0.85f);
            targets.Add(new MoveTarget { Spot = new Vector2(x, m.yMax), Monitor = m, Name = "the bottom of a monitor" });
        }
        SitDebug($"places to go: {string.Join(", ", targets.Select(t => $"{t.Name} {t.Spot.x:F0},{t.Spot.y:F0}"))}", false);
        return targets;
    }

    static RectInt? MonitorAt(List<RectInt> monitors, float x, float y)
    {
        foreach (var m in monitors)
            if (x >= m.x && x < m.xMax && y >= m.y && y < m.yMax) return m;
        return null;
    }

    /// <summary>Desktop pixels per world unit, at her hips.</summary>
    float PxPerWorldUnit()
    {
        if (boneHips == null) return 0f;
        const float step = 0.05f;
        if (!ComputeDesktopFromWorld(boneHips.position, out _, out float y0) ||
            !ComputeDesktopFromWorld(boneHips.position + Vector3.up * step, out _, out float y1)) return 0f;
        return Mathf.Abs(y0 - y1) / step;
    }

    /// <summary>How high her hips are above her soles when she stands, px (from the leg bones).</summary>
    float StandingHipHeightPx()
    {
        var upper = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
        var lower = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        if (boneHips == null || upper == null || lower == null || boneLFoot == null) return 0f;
        float legs = Mathf.Abs(boneHips.position.y - upper.position.y) + Vector3.Distance(upper.position, lower.position) +
                     Vector3.Distance(lower.position, boneLFoot.position);
        // (and the ankle above the sole)
        return legs * 1.08f * PxPerWorldUnit();
    }

    bool? _hasWalk;
    bool HasWalk => _hasWalk ??= animator.parameters.Any(p => p.nameHash == isWalkingParam && p.type == AnimatorControllerParameterType.Bool);

    /// <summary>She stands (Idle) with her soles on the bottom of the monitor she is on: she can walk along it.</summary>
    public bool StandsOnBottom(out RectInt monitor)
    {
        monitor = default;
        if (animator == null || snappedHWND != IntPtr.Zero || controller == null || controller.isDragging || !HasWalk) return false;
        if (!animator.GetCurrentAnimatorStateInfo(0).IsName("Idle") || animator.IsInTransition(0)) return false;
        if (!ComputeZoneDesktop(out float hx, out float hy)) return false;
        var m = MonitorAt(WindowManager.Instance.GetAllMonitors().Values.ToList(), hx, hy);
        if (m == null || !LowestContactDesktopY(new[] { SeatContact.Feet }, out float soleY) || Mathf.Abs(soleY - m.Value.yMax) > 10f)
            return false;
        monitor = m.Value;
        return true;
    }

    /// <summary>
    /// Starts going to <paramref name="target"/>: walking along the bottom she stands on, or else floating (getting up
    /// first if she sits). False when she can't now.
    /// </summary>
    public bool StartTrip(MoveTarget target)
    {
        if (_trip != null || Traveling || animator == null || controller == null || controller.isDragging) return false;
        float hipHeight = StandingHipHeightPx();
        if (target.Stands && hipHeight <= 0f) return false;
        bool walk = target.Stands && StandsOnBottom(out var on) && on.Equals(target.Monitor) &&
                    ComputeZoneDesktop(out float hx, out _) && WindowManager.Instance.GetWindowRect(unityHWND, out RectInt win);
        if (snappedHWND != IntPtr.Zero) ClearSnapAndHide();
        _poseSwitch = null;
        _poseBlendStart = -1f;
        _trip = new Trip { Target = target, PhaseStart = Time.unscaledTime, HipHeight = hipHeight };
        _traveler = this;
        WindowManager.Instance.SetMovedByCode(true);
        if (walk)
        {
            ComputeZoneDesktop(out hx, out _);
            WindowManager.Instance.GetWindowRect(unityHWND, out win);
            _trip.Walk = true;
            _trip.Phase = 10;
            _trip.Dir = Mathf.Sign(target.Spot.x - hx);
            _trip.WalkX = win.x;
            _trip.WalkToX = win.x + (target.Spot.x - hx);
            _trip.BaseRotation = animator.transform.rotation;
            _trip.WalkRotation = WalkRotation(_trip.Dir);
            PickWalk();
            animator.SetBool(isWalkingParam, true);
            SitDebug($"walks to {target.Spot.x:F0} ({Mathf.Abs(target.Spot.x - hx):F0} px)", false);
            return true;
        }
        // the pose she has when carried
        animator.SetBool(isDraggingParam, true);
        SitDebug($"floats to {target.Name} at {target.Spot.x:F0},{target.Spot.y:F0}", false);
        return true;
    }

    /// <summary>Her rotation turned sideways, to walk right (+1) or left (-1) on the screen.</summary>
    Quaternion WalkRotation(float dir)
    {
        var cam = targetCamera != null ? targetCamera : Camera.main;
        if (cam == null) return animator.transform.rotation;
        // her front: where her toes point (the model's forward axis isn't the same for every model)
        var toes = animator.GetBoneTransform(HumanBodyBones.LeftToes);
        var front = toes != null && boneLFoot != null ? toes.position - boneLFoot.position : animator.transform.forward;
        front = Vector3.ProjectOnPlane(front, Vector3.up);
        var to = Vector3.ProjectOnPlane(cam.transform.right * dir, Vector3.up);
        if (front.sqrMagnitude < 1e-8f || to.sqrMagnitude < 1e-8f) return animator.transform.rotation;
        return Quaternion.FromToRotation(front.normalized, to.normalized) * animator.transform.rotation;
    }

    /// <summary>
    /// The point on the ground (of the lower foot: its heel end or its toes, whichever is lower) and how far it went
    /// in the window since the last frame; after the first step the window's speed follows it, so her feet don't
    /// slide whatever the model's proportions.
    /// </summary>
    void MeasureStride(Trip trip, int windowX)
    {
        bool Ground(Transform foot, HumanBodyBones toesBone, out float x, out float y)
        {
            x = y = 0f;
            if (foot == null || !ComputeDesktopFromWorld(foot.position, out x, out y)) return false;
            var toes = animator.GetBoneTransform(toesBone);
            if (toes != null && ComputeDesktopFromWorld(toes.position, out float tx, out float ty) && ty > y) { x = tx; y = ty; }
            return true;
        }
        if (!Ground(boneLFoot, HumanBodyBones.LeftToes, out float lx, out float ly) ||
            !Ground(boneRFoot, HumanBodyBones.RightToes, out float rx, out float ry)) return;
        int foot = ly >= ry ? 0 : 1;
        float fx = (foot == 0 ? lx : rx) - windowX;
        float dt = Time.deltaTime;
        if (foot == trip.LastFoot && dt > 0f)
        {
            trip.FootSum += Mathf.Abs(fx - trip.LastFootX);
            trip.FootTime += dt;
            // (from the second step on; within a sensible range of the clip's speed)
            if (trip.FootTime > 0.4f)
            {
                float measured = Mathf.Clamp(trip.FootSum / trip.FootTime, trip.ClipSpeedPx * 0.6f, trip.ClipSpeedPx * 1.4f);
                trip.SpeedPx = Mathf.Lerp(trip.SpeedPx, measured, Mathf.Clamp01(dt * 3f));
            }
        }
        trip.LastFoot = foot;
        trip.LastFootX = fx;
    }

    /// <summary>One of her walks, not the one she had last time (MATEENGINE_WALK=&lt;part of a name&gt;: that one).</summary>
    void PickWalk()
    {
        if (!animator.parameters.Any(p => p.nameHash == walkIndexParam)) return;
        _walkNames ??= animator.runtimeAnimatorController.animationClips.Select(c => c.name).Where(n => n.StartsWith("Walk_"))
            .Distinct().OrderBy(n => n, StringComparer.Ordinal).ToList();
        if (_walkNames.Count == 0) return;
        var wanted = Environment.GetEnvironmentVariable("MATEENGINE_WALK");
        int pick = string.IsNullOrEmpty(wanted) ? -1 : _walkNames.FindIndex(n => n.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0);
        if (pick < 0)
        {
            pick = UnityEngine.Random.Range(0, _walkNames.Count);
            if (pick == _lastWalk && _walkNames.Count > 1) pick = (pick + 1) % _walkNames.Count;
        }
        _lastWalk = pick;
        animator.SetFloat(walkIndexParam, pick);
        SitDebug($"walk: {_walkNames[pick]}", false);
    }

    /// <summary>How fast her walk goes, in desktop px per second (her stride: the walk clip's root speed at her scale).</summary>
    float WalkSpeedPx()
    {
        float units = 1.5f;
        var clips = animator.IsInTransition(0) ? animator.GetNextAnimatorClipInfo(0) : animator.GetCurrentAnimatorClipInfo(0);
        AnimationClip clip = null;
        float weight = 0f;
        foreach (var c in clips)
            if (c.clip != null && c.weight > weight) { weight = c.weight; clip = c.clip; }
        if (clip != null)
        {
            var v = clip.averageSpeed;
            float speed = new Vector2(v.x, v.z).magnitude;
            if (speed > 0.05f) units = speed;
            SitDebug($"walk: {clip.name} goes {speed:F3} units/s", false);
        }
        return units * animator.humanScale * animator.transform.lossyScale.y * PxPerWorldUnit();
    }

    /// <summary>Where her hips go now (the window may have moved), or null when the target is gone.</summary>
    Vector2? TripDestination(Trip trip)
    {
        var t = trip.Target;
        if (t.Stands) return new Vector2(t.Spot.x, t.Monitor.yMax - trip.HipHeight);
        if (!WindowManager.Instance.GetWindowRect(t.Window, out RectInt r)) return null;
        return new Vector2(r.x + t.Fraction * r.width, r.y + seatOffsetPx);
    }

    /// <summary>Moves the window so that her hips (the probe) are at <paramref name="p"/> (desktop px).</summary>
    void MoveHipsTo(Vector2 p)
    {
        if (!ComputeZoneDesktop(out float px, out float py) || !WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r)) return;
        // (the hips relative to the window, from the bones: not from where the window was asked to go last)
        var target = new Vector2Int(Mathf.RoundToInt(p.x - (px - r.x)), Mathf.RoundToInt(p.y - (py - r.y)));
        if (target != r.position) WindowManager.Instance.SetWindowPosition(target);
    }

    void UpdateTrip()
    {
        var trip = _trip;
        if (trip == null) return;
        // grabbed by the user (or something else took over): the trip ends where she is
        if (controller.isDragging || !SaveLoadHandler.Instance.data.enableWindowSitting && !trip.Target.Stands)
        {
            EndTrip(false);
            return;
        }
        float t = Time.unscaledTime - trip.PhaseStart;
        switch (trip.Phase)
        {
            case 10: // turning to where she goes (the walk starts meanwhile)
            {
                float u = Mathf.Clamp01(t / TurnSeconds);
                animator.transform.rotation = Quaternion.Slerp(trip.BaseRotation, trip.WalkRotation, u * u * (3f - 2f * u));
                if (u < 1f) return;
                trip.SpeedPx = trip.ClipSpeedPx = WalkSpeedPx();
                trip.Phase = 11;
                trip.PhaseStart = Time.unscaledTime;
                return;
            }
            case 11: // walking: the window goes along at her stride
            {
                if (!WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r)) { EndTrip(false); return; }
                // (the animation's time: her stride)
                trip.WalkX += trip.Dir * trip.SpeedPx * Time.deltaTime;
                bool there = trip.Dir > 0f ? trip.WalkX >= trip.WalkToX : trip.WalkX <= trip.WalkToX;
                if (there) trip.WalkX = trip.WalkToX;
                int x = Mathf.RoundToInt(trip.WalkX);
                if (x != r.x) WindowManager.Instance.SetWindowPosition(new Vector2Int(x, r.y));
                MeasureStride(trip, r.x);
                if (!there) return;
                if (trip.FootTime > 0f)
                    SitDebug($"walk: the clip's stride {trip.ClipSpeedPx:F0} px/s, the foot on the ground {trip.FootSum / trip.FootTime:F0} px/s back in the window, the window {trip.SpeedPx:F0} px/s", false);
                animator.SetBool(isWalkingParam, false);
                trip.Phase = 12;
                trip.PhaseStart = Time.unscaledTime;
                return;
            }
            case 12: // turning back to the user
            {
                float u = Mathf.Clamp01(t / TurnSeconds);
                animator.transform.rotation = Quaternion.Slerp(trip.WalkRotation, trip.BaseRotation, u * u * (3f - 2f * u));
                if (u < 1f) return;
                SitDebug($"walked to {trip.Target.Spot.x:F0}", false);
                EndTrip(true);
                return;
            }
            case 0: // getting into the carried pose, where she is
            {
                if (t < LiftSeconds) return;
                var to = TripDestination(trip);
                if (to == null || !ComputeZoneDesktop(out float fx, out float fy)) { EndTrip(false); return; }
                trip.From = new Vector2(fx, fy);
                float dist = Vector2.Distance(trip.From, to.Value);
                trip.Duration = Mathf.Clamp(dist / SpeedPxPerSecond, 0.7f, 2.5f);
                trip.Arc = Mathf.Clamp(dist * 0.2f, 40f, 260f);
                trip.Phase = 1;
                trip.PhaseStart = Time.unscaledTime;
                return;
            }
            case 1: // floating: the hips along an arc to the spot
            {
                var to = TripDestination(trip);
                if (to == null) { EndTrip(false); return; }
                float u = Mathf.Clamp01(t / trip.Duration);
                float e = u * u * (3f - 2f * u);
                // (desktop y grows downwards: the arc goes up)
                var p = Vector2.Lerp(trip.From, to.Value, e) + Vector2.down * (trip.Arc * 4f * u * (1f - u));
                MoveHipsTo(p);
                if (u >= 1f) Land(trip);
                return;
            }
            case 2: // standing: once the idle pose is in, the soles go onto the bottom
            {
                if (t < SettleStandSeconds) return;
                if (trip.LandDone == 0f)
                {
                    trip.LandDone = 1f;
                    trip.LandShift = LowestContactDesktopY(new[] { SeatContact.Feet }, out float soleY)
                        ? trip.Target.Monitor.yMax - soleY : 0f;
                }
                float step = Mathf.SmoothDamp(0f, trip.LandShift, ref trip.LandVel, 0.12f, 3000f, Time.unscaledDeltaTime);
                int dy = Mathf.RoundToInt(step);
                if (Mathf.Abs(trip.LandShift) <= 1f || t > SettleStandSeconds + 1f)
                    dy = Mathf.RoundToInt(trip.LandShift);
                if (dy != 0 && WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r))
                {
                    WindowManager.Instance.SetWindowPosition(new Vector2Int(r.x, r.y + dy));
                    trip.LandShift -= dy;
                }
                if (Mathf.Abs(trip.LandShift) < 1f)
                {
                    SitDebug($"stands on the bottom at {trip.Target.Spot.x:F0}", false);
                    EndTrip(true);
                }
                return;
            }
        }
    }

    void Land(Trip trip)
    {
        animator.SetBool(isDraggingParam, false);
        if (trip.Target.Stands)
        {
            trip.Phase = 2;
            trip.PhaseStart = Time.unscaledTime;
            return;
        }
        // put down where she is now, like at the end of a drag (on Hyprland she then belongs to the workspace shown
        // there), so the windows to sit on are that workspace's
        WindowManager.Instance.SetMovedByCode(false);
        UpdateCachedWindows();
        // the window as it is now (it may have moved, or be covered now)
        WindowEntry? entry = null;
        foreach (var w in cachedWindows)
            if (w.hwnd == trip.Target.Window) { entry = w; break; }
        if (entry is { } e && WindowManager.Instance.GetWindowRect(e.hwnd, out RectInt r) && !IsSitBlocked())
        {
            e.rect = RECT.FromRect(r);
            int x = Mathf.RoundToInt(r.x + trip.Target.Fraction * r.width);
            if (!IsOccludedByHigherWindowsAtPoint(e.hwnd, x, r.y))
            {
                SnapTo(e);
                EndTrip(true);
                return;
            }
        }
        SitDebug($"{trip.Target.Name} is gone or covered: she stays where she is", false);
        EndTrip(false);
    }

    void EndTrip(bool arrived)
    {
        if (_trip == null) return;
        if (_trip.Walk && animator != null)
        {
            animator.SetBool(isWalkingParam, false);
            animator.transform.rotation = _trip.BaseRotation;
        }
        // (not grabbed: out of the carried pose)
        else if (animator != null && controller != null && !controller.isDragging) animator.SetBool(isDraggingParam, false);
        _trip = null;
        if (_traveler == this) _traveler = null;
        WindowManager.Instance?.SetMovedByCode(false);
        if (arrived) ArrivedAt = Time.unscaledTime;
    }
}
