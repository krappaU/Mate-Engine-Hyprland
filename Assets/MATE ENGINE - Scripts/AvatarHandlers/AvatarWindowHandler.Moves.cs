using APIs.Wayland;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// Moving by herself ("Move on her own", AvatarAutoMove): she floats in the pose she has when carried to another
/// window's top edge, a bar or the screen's bottom edge and sits down there, or to the bottom of a monitor and stands.
/// Targets are what can be seen: windows on the workspaces shown (the window list has only those), at a spot of their
/// top edge no other window covers, never maximized or fullscreen ones, with room above the edge for her.
/// Along the surface she is on (the window, bar or screen edge she sits on; the bottom of the monitor she stands on,
/// which is also where its screen edge is; the window she stands on, AvatarWindowHandler.Stand.cs) she walks instead: she gets up onto it, turns sideways, walks (the Walk
/// state, an in-place walk cycle: the window moves at her stride), turns back to the user, and sits down there.
/// To anywhere else from a surface she jumps (the Jump states): she gets up, turns that way, takes off, the window
/// carries her along an arc, she lands standing on the edge, turns back and sits down; standing in mid-air, she jumps
/// from where she is the same way. Under a bar along the top of a monitor she hangs by her hands, and drops from it
/// (AvatarWindowHandler.Hang.cs). Her bed floats with her to any place on the screen (AvatarWindowHandler.Bed.cs). By a screen's outer side edge she hides behind it, peeking out (AvatarHideHandler),
/// until her next move. Floating is left for models without the jump, and for when she is neither on
/// anything nor standing (a pose she was left in somewhere).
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
        public bool Along;      // on the surface she is on: she walks there
        public bool Hang;       // hanging under Bar (a bar along the top of Monitor), at Spot (on its bottom edge)
        public bool Leap;       // leaping there, if she can, not another jump (Window)
        public bool Upside;     // ... upside down; Bar may be the top of the screen then (no height)
        public RectInt Bar;
        public bool Peek;       // standing on the bottom of Monitor by its side edge, then hiding behind that edge
        public bool PeekLeft;

        public IntPtr LeanOn;   // standing on the bottom of Monitor beside this window, then leaning on it (zero: not)
        public int LeanSide;    // ... which is to her right (+1) or left (-1) on the screen
        public bool Bed;        // on her bed (AvatarWindowHandler.Bed.cs), anywhere on Monitor: Fraction and FractionY of the room it has
        public float FractionY;
        public bool Here;       // the bed: where she is, only moved onto the screen

        public bool Stands => Window == IntPtr.Zero && !Hang && !Bed;
    }

    sealed class Trip
    {
        public MoveTarget Target;
        public int Phase;       // 0 getting into the carried pose, 1 floating, 2 standing: feet onto the bottom;
                                // walking: 20 getting up onto the surface (from sitting), 10 turning to where she goes,
                                // 11 walking, 12 turning back, 13 sitting down (for a seat)
        public bool UpOnly;     // getting up from her seat (20) and staying there, standing on it
        public bool Walk;
        public bool Jump;       // jumping: 40 turning to where she jumps, 41 taking off, 42 in the air, 43 landing (then
                                // 12 and 13 like a walk); getting up first like a walk (20)
        public AnimationPrefs.JumpEntry JumpKind; // jumping: which of her jumps
        public Vector2 FirstTo, LastTo; // in the air: where she lands as it was at the take-off, and now
        public float TakeOff;   // leaping (AvatarWindowHandler.Leap.cs; 80 taking off, 81 in the air): when, in the clip
        public bool Fall;       // falling (AvatarWindowHandler.Fall.cs; 70 in the air, 71 on her feet): speed, where her
        public Vector2 FallSpeed, FallAt; // model's ground is (desktop px), and her feet reach for the ground already
        public bool Touching;
        public bool Catch;      // jumping at the cursor and hanging from it (AvatarWindowHandler.Catch.cs; 89-92)
        public IntPtr Chase;    // walking after this window (AvatarWindowHandler.Follow.cs)
        public Gait? FixedGait;
        public Quaternion? TurnFrom; // turning around on the way
        public Vector2 Root0;   // jumping: where her soles were at the take-off (desktop px)
        public Vector2Int Window0;
        public bool PoseOnly;   // hanging: only another pose, where she is
        // walking: the surface, a window's top edge (Surface) or a monitor's bottom; where along it she goes and how
        // high the window is above it (both follow the window if it moves meanwhile)
        public IntPtr Surface;
        public RectInt SurfaceMonitor;
        public float AirTop = float.NaN; // jumping from where she stands in mid-air: her soles' height (desktop y)
        public bool FromHang;   // jumping: she lets go of a bar and drops (no turning, no take-off)
        public float SoleOffset;
        public float SitFromY;  // sitting down: where the window was (desktop y)
        public SeatContact[] SitContact; // sitting down: what the sit pose rests on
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

    AvatarHideHandler _hide;
    /// <summary>Her hiding at screen side edges (null: none).</summary>
    public AvatarHideHandler Hide => _hide != null ? _hide : _hide = GetComponent<AvatarHideHandler>() ?? FindFirstObjectByType<AvatarHideHandler>();

    /// <summary>She is floating somewhere by herself.</summary>
    public static bool Traveling => _traveler != null && _traveler._trip != null;

    /// <summary>She walks along a surface (or gets up onto it): the window moves under her, her body doesn't.</summary>
    public static bool Walking => Traveling && _traveler._trip.Walk;

    /// <summary>When she last arrived somewhere by herself (unscaled time).</summary>
    public static float ArrivedAt { get; private set; } = -100f;

    /// <summary>How she got where she last arrived: "walked", "jumped", "fell" or "floated".</summary>
    public static string ArrivedBy { get; private set; } = "floated";

    const float LiftSeconds = 0.35f;
    const float TurnSeconds = 0.3f;
    // sitting down after a walk: as long as the Idle -> WindowSit blend (AddMoveStates), a little more
    const float SitDownSeconds = 0.45f;
    // the jump (AddMoveStates, KayKitJumps): her feet leave the ground this far into JumpStart; JumpLand is back up by
    static readonly int idleState = Animator.StringToHash("Base Layer.Idle");
    static readonly int jumpAirSpeedParam = Animator.StringToHash("JumpAirSpeed");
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
        // not shown yet (just started): where she is and how big isn't settled
        if (WaylandLayerHost.Active && !WaylandLayerHost.Instance.SurfaceCreated) return targets;
        var monitors = wm.GetAllMonitors().Values.ToList();
        if (monitors.Count == 0) return targets;
        var here = NearestMonitor(monitors, hx, hy);
        bool Allowed(RectInt m) => otherMonitors || m.Equals(here);

        float pxPerUnit = PxPerWorldUnit();
        float headroom = boneHips != null && boneHead != null && pxPerUnit > 0f
            ? Vector3.Distance(boneHips.position, boneHead.position) * 1.35f * pxPerUnit
            : 300f;
        float width = Mathf.Max(120f, headroom * 0.6f);

        // (kept up every frame only while sitting on windows is on)
        if (!otherMonitors && !SaveLoadHandler.Instance.data.enableWindowSitting) UpdateCachedWindows();
        // the windows that show, bottom to top: on her workspace (the list for sitting), or on all workspaces shown
        var stacking = otherMonitors ? wm.GetVisibleStackingList() : _currentStackingList;
        var windows = cachedWindows;
        if (otherMonitors)
        {
            windows = new List<WindowEntry>();
            FillWindows(windows, stacking);
        }
        // along the surface she is on: somewhere else than where she is
        float away = Mathf.Max(200f, width * 1.5f);
        RectInt? standingOn = StandsOnBottom(out var bottom) ? bottom : null;
        StandsOnWindow(out IntPtr stoodOn);
        foreach (var w in windows)
        {
            if (w.hwnd == unityHWND || IsSameProcessWindow(w.hwnd)) continue;
            bool mine = w.hwnd == snappedHWND || w.hwnd == stoodOn || IsBottomEdgeOf(w.hwnd, standingOn);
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
                if (mine && Mathf.Abs(x - hx) < away) continue;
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
            // by an outer side edge (no monitor beyond it), to hide behind it and peek out
            if (Hide != null && SaveLoadHandler.Instance.data.autoMovePeek)
                foreach (bool left in new[] { true, false })
                    // (an outer edge, and not the one she just came out from)
                    if (AvatarHideHandler.IsOuterSide(m, left) && Mathf.Abs((left ? m.x + width : m.xMax - width) - hx) >= away)
                        targets.Add(new MoveTarget
                        {
                            Spot = new Vector2(left ? m.x + width : m.xMax - width, m.yMax), Monitor = m, Peek = true, PeekLeft = left,
                            Name = left ? "the left side of the screen" : "the right side of the screen",
                        });
        }
        AddHangTargets(targets, monitors, m => Allowed(m), hx);
        AddBedTargets(targets, monitors, Allowed);
        AddLeanTargets(targets, windows, stacking, monitors, Allowed, hx, away);
        for (int i = 0; i < targets.Count; i++)
        {
            var t = targets[i];
            t.Along = OnMySurface(t, out _, out _);
            targets[i] = t;
        }
        SitDebug($"places to go: {string.Join(", ", targets.Select(t => $"{(t.Along ? "along to " : "")}{t.Name} {t.Spot.x:F0},{t.Spot.y:F0}"))}", false);
        return targets;
    }

    /// <summary>The monitor she is on, or the nearest one when her hips are off the screen (carried partly below its bottom).</summary>
    static RectInt NearestMonitor(List<RectInt> monitors, float x, float y) =>
        monitors.OrderBy(m => new Vector2(x - Mathf.Clamp(x, m.x, m.xMax - 1), y - Mathf.Clamp(y, m.y, m.yMax - 1)).sqrMagnitude).First();

    static RectInt? MonitorAt(List<RectInt> monitors, float x, float y)
    {
        foreach (var m in monitors)
            if (x >= m.x && x < m.xMax && y >= m.y && y < m.yMax) return m;
        return null;
    }

    /// <summary>Desktop pixels per world unit, at her hips.</summary>
    float PxPerWorldUnit()
    {
        const float step = 0.05f;
        return boneHips != null && HeightPx(boneHips.position, boneHips.position + Vector3.up * step, out float px) ? Mathf.Abs(px) / step : 0f;
    }

    /// <summary>How far <paramref name="b"/> is above <paramref name="a"/> on screen, px; also outside her window, where
    /// <see cref="ComputeDesktopFromWorld"/> stops at its edge.</summary>
    bool HeightPx(Vector3 a, Vector3 b, out float px)
    {
        px = 0f;
        if (targetCamera == null || !DrawnWindowRect(out RectInt r)) return false;
        Vector3 pa = targetCamera.WorldToScreenPoint(a), pb = targetCamera.WorldToScreenPoint(b);
        if (pa.z < 0.01f || pb.z < 0.01f) return false;
        px = (pb.y - pa.y) * r.height / Mathf.Max(1, targetCamera.pixelHeight);
        return true;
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

    /// <summary>
    /// Where her soles are when she stands (desktop y), whatever pose she is in now: her model's ground (its root), as far
    /// below it as her soles were the last time she stood (Idle).
    /// </summary>
    bool StandingSoleDesktopY(out float soleY)
    {
        soleY = float.NaN;
        if (animator == null || !ComputeDesktopFromWorld(animator.transform.position, out _, out float ground)) return false;
        soleY = ground + _soleBelowGround;
        return true;
    }

    float _soleBelowGround;

    /// <summary>She stands (Idle): how far under her model's ground her soles are, for <see cref="StandingSoleDesktopY"/>.</summary>
    void MeasureStandingSoles()
    {
        if (animator == null || !animator.GetCurrentAnimatorStateInfo(0).IsName("Idle") || animator.IsInTransition(0)) return;
        if (LowestContactDesktopY(new[] { SeatContact.Feet }, out float soleY) &&
            ComputeDesktopFromWorld(animator.transform.position, out _, out float ground))
            _soleBelowGround = soleY - ground;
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

    /// <summary>The screen's bottom edge of <paramref name="monitor"/> (on Hyprland a window of its own, to sit on).</summary>
    static bool IsBottomEdgeOf(IntPtr hwnd, RectInt? monitor)
    {
        if (monitor is not { } m || hwnd == IntPtr.Zero || WindowManager.Instance.GetClassName(hwnd) != "hyprland.imaginary") return false;
        return WindowManager.Instance.GetWindowRect(hwnd, out RectInt r) && r.x == m.x && Mathf.Abs(r.y - m.yMax) <= 4;
    }

    /// <summary>The monitor whose screen edge <paramref name="hwnd"/> is (null: it is a window).</summary>
    static RectInt? BottomEdgeMonitor(IntPtr hwnd)
    {
        foreach (var m in WindowManager.Instance.GetAllMonitors().Values)
            if (IsBottomEdgeOf(hwnd, m)) return m;
        return null;
    }

    /// <summary>
    /// <paramref name="target"/> is on the surface she is on now, so she can walk there: the window (or bar, or screen
    /// edge) she sits on, the window she stands on, or the bottom of the monitor she stands on; a monitor's bottom and its screen edge are the
    /// same surface. <paramref name="surface"/>: the window to walk on, or zero for the bottom of <paramref name="monitor"/>.
    /// </summary>
    bool OnMySurface(MoveTarget target, out IntPtr surface, out RectInt monitor)
    {
        surface = IntPtr.Zero;
        monitor = default;
        if (animator == null || controller == null || controller.isDragging || !HasWalk || !AnyWalkOn()) return false;
        if (snappedHWND != IntPtr.Zero)
        {
            if (!IsSitting) return false;
            if (BottomEdgeMonitor(snappedHWND) is { } edge)
            {
                monitor = edge;
                return target.Window == snappedHWND || target.Stands && target.Monitor.Equals(edge);
            }
            surface = snappedHWND;
            return target.Window == snappedHWND;
        }
        if (StandsOnWindow(out var stoodOn))
        {
            surface = stoodOn;
            return target.Window == stoodOn;
        }
        if (!StandsOnBottom(out var on)) return false;
        monitor = on;
        return target.Stands ? target.Monitor.Equals(on) : IsBottomEdgeOf(target.Window, on);
    }

    /// <summary>Where the walking surface is now: its left end and its top (desktop px). False when it is gone.</summary>
    bool SurfaceNow(Trip trip, out float left, out float top)
    {
        left = trip.SurfaceMonitor.x;
        top = trip.SurfaceMonitor.yMax;
        if (!float.IsNaN(trip.AirTop))
        {
            top = trip.AirTop;
            return true;
        }
        if (trip.Surface == IntPtr.Zero) return true;
        if (!WindowManager.Instance.GetWindowRect(trip.Surface, out RectInt r)) return false;
        left = r.x;
        top = r.y;
        return true;
    }

    /// <summary>Where on the desktop she walks to (a window's spot follows the window).</summary>
    float TargetX(MoveTarget t) =>
        !t.Stands && WindowManager.Instance.GetWindowRect(t.Window, out RectInt r) ? r.x + t.Fraction * r.width : t.Spot.x;

    /// <summary>A jump's state: part "Start", "Air" or "Land".</summary>
    static int JumpState(AnimationPrefs.JumpEntry kind, string part) => Animator.StringToHash($"Base Layer.{kind.name}{part}");

    readonly Dictionary<string, bool> _jumpStates = new Dictionary<string, bool>();

    /// <summary>The controller has the jump's states.</summary>
    bool HasJumpStates(AnimationPrefs.JumpEntry kind)
    {
        if (!_jumpStates.TryGetValue(kind.name, out bool has))
            _jumpStates[kind.name] = has = animator.HasState(0, JumpState(kind, "Start")) && animator.HasState(0, JumpState(kind, "Air")) &&
                                           animator.HasState(0, JumpState(kind, "Land"));
        return has;
    }

    /// <summary>The jumps she has that are on for this model (Settings > Animations); with none she floats.</summary>
    List<AnimationPrefs.JumpEntry> JumpsOn() => AnimationPrefs.Animations.jumps.Where(j => HasJumpStates(j) && AnimationPrefs.IsOn(j.name)).ToList();

    bool HasJump => JumpsOn().Count > 0;

    /// <summary>
    /// One of her jumps for <paramref name="distance"/> px: one that suits it if there is one
    /// (MATEENGINE_JUMP=&lt;part of a name&gt;: that one).
    /// </summary>
    AnimationPrefs.JumpEntry PickJump(float distance)
    {
        var on = JumpsOn();
        if (on.Count == 0) return null;
        var wanted = Environment.GetEnvironmentVariable("MATEENGINE_JUMP");
        if (!string.IsNullOrEmpty(wanted) && on.Find(j => j.name.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0) is { } forced)
            return forced;
        var fit = on.Where(j => (j.minPx <= 0f || distance >= j.minPx) && (j.maxPx <= 0f || distance <= j.maxPx)).ToList();
        if (fit.Count == 0) fit = on;
        return fit[UnityEngine.Random.Range(0, fit.Count)];
    }

    /// <summary>
    /// The surface she is on now, to jump from: the window or bar she sits on (a screen edge is the bottom of its
    /// monitor), or the bottom of the monitor she stands on. <paramref name="surface"/> zero: the monitor's bottom.
    /// </summary>
    bool CurrentSurface(out IntPtr surface, out RectInt monitor)
    {
        surface = IntPtr.Zero;
        monitor = default;
        if (snappedHWND != IntPtr.Zero)
        {
            if (!IsSitting) return false;
            if (BottomEdgeMonitor(snappedHWND) is { } edge) monitor = edge;
            else surface = snappedHWND;
            return true;
        }
        if (StandsOnWindow(out var stoodOn))
        {
            surface = stoodOn;
            return true;
        }
        if (!StandsOnBottom(out var on)) return false;
        monitor = on;
        return true;
    }

    /// <summary>
    /// She stands (Idle), but on nothing: left in mid-air. She jumps from there as if from a floor at her soles
    /// (<paramref name="soleY"/>, desktop y), instead of floating off in the pose she has when carried.
    /// </summary>
    bool StandsInMidAir(out float soleY)
    {
        soleY = float.NaN;
        if (animator == null || controller == null || controller.isDragging || snappedHWND != IntPtr.Zero) return false;
        if (!animator.GetCurrentAnimatorStateInfo(0).IsName("Idle") || animator.IsInTransition(0)) return false;
        return LowestContactDesktopY(new[] { SeatContact.Feet }, out soleY);
    }

    /// <summary>Where her soles land (desktop px): the target's spot on its edge, or on the monitor's bottom.</summary>
    Vector2? JumpLanding(Trip trip)
    {
        var t = trip.Target;
        if (t.Hang) return new Vector2(t.Spot.x, HangSolesY(t));
        if (t.Stands) return new Vector2(t.Spot.x, t.Monitor.yMax);
        if (!WindowManager.Instance.GetWindowRect(t.Window, out RectInt r)) return null;
        return new Vector2(r.x + t.Fraction * r.width, r.y);
    }

    /// <summary>Landed: the target's surface is the one she is on now (for turning back and sitting down).</summary>
    void SetLandingSurface(Trip trip)
    {
        var t = trip.Target;
        trip.Surface = IntPtr.Zero;
        trip.AirTop = float.NaN;
        if (t.Stands) trip.SurfaceMonitor = t.Monitor;
        else if (BottomEdgeMonitor(t.Window) is { } edge) trip.SurfaceMonitor = edge;
        else trip.Surface = t.Window;
    }

    /// <summary>
    /// Starts going to <paramref name="target"/>: walking along the surface she is on, jumping from it to anywhere else
    /// (getting up onto it first if she sits), or else floating. False when she can't now.
    /// </summary>
    public bool StartTrip(MoveTarget target)
    {
        if (_trip != null || Traveling || animator == null || controller == null || controller.isDragging || _preview != null || Gesturing || Pushing || Leaning || IsSqueezed) return false;
        float hipHeight = StandingHipHeightPx();
        if (target.Stands && hipHeight <= 0f) return false;
        // (off the bed first: LeaveBed)
        if (OnBed && !target.Bed) return false;
        MeasureStandingSoles();
        float airTop = float.NaN;
        bool walk = OnMySurface(target, out IntPtr surface, out RectInt surfaceMonitor) && ComputeZoneDesktop(out _, out _);
        bool leap = !walk && !IsHanging && PicksLeap(target);
        bool jump = !walk && (HasJump || leap) && ComputeZoneDesktop(out _, out _) &&
                    (CurrentSurface(out surface, out surfaceMonitor) || StandsInMidAir(out airTop) || HangsNow(out airTop));
        bool fromHang = IsHanging;
        bool sat = snappedHWND != IntPtr.Zero;
        if (sat) ClearSnapAndHide();
        _poseSwitch = null;
        _poseBlendStart = -1f;
        _trip = new Trip { Target = target, PhaseStart = Time.unscaledTime, HipHeight = hipHeight };
        _traveler = this;
        WindowManager.Instance.SetMovedByCode(true);
        if (target.Bed)
        {
            BeginBed(_trip);
            return true;
        }
        if (walk)
        {
            _trip.Walk = true;
            _trip.Surface = surface;
            _trip.SurfaceMonitor = surfaceMonitor;
            if (sat)
            {
                // up onto the surface first (the sit pose gives way to standing)
                _trip.Phase = 20;
                SitDebug($"gets up to walk to {target.Name} at {TargetX(target):F0}", false);
            }
            else BeginWalk(_trip);
            return true;
        }
        if (jump)
        {
            _trip.Jump = true;
            _trip.Surface = surface;
            _trip.SurfaceMonitor = surfaceMonitor;
            _trip.AirTop = airTop;
            _trip.FromHang = fromHang;
            if (leap) BeginLeap(_trip, sat);
            else if (sat)
            {
                _trip.Phase = 20;
                SitDebug($"gets up to jump to {target.Name} at {TargetX(target):F0}", false);
            }
            else BeginJump(_trip);
            return true;
        }
        // the pose she has when carried
        animator.SetBool(isDraggingParam, true);
        SitDebug($"floats to {target.Name} at {target.Spot.x:F0},{target.Spot.y:F0}", false);
        return true;
    }

    /// <summary>She stands on the trip's surface: she turns to where she jumps (unless it is about straight up or down).</summary>
    void BeginJump(Trip trip)
    {
        MeasureStandingSoles();
        if (!ComputeZoneDesktop(out float hx, out _))
        {
            EndTrip(false);
            return;
        }
        float dx = TargetX(trip.Target) - hx;
        trip.Dir = Mathf.Abs(dx) > 60f ? Mathf.Sign(dx) : 0f;
        trip.BaseRotation = animator.transform.rotation;
        trip.WalkRotation = trip.Dir != 0f ? WalkRotation(trip.Dir) : trip.BaseRotation;
        // which jump: one that suits how far it is
        var to = JumpLanding(trip);
        float distance = to != null && SurfaceNow(trip, out _, out float top) ? Vector2.Distance(new Vector2(hx, top), to.Value) : Mathf.Abs(dx);
        trip.JumpKind = trip.Target.Hang && trip.Target.Upside && !trip.FromHang ? ReachJump : PickJump(distance);
        // (she reaches up facing the user)
        if (trip.JumpKind == ReachJump)
        {
            trip.Dir = 0f;
            trip.WalkRotation = trip.BaseRotation;
        }
        if (trip.JumpKind == null)
        {
            EndTrip(false);
            return;
        }
        trip.Phase = 40;
        trip.PhaseStart = Time.unscaledTime;
        // letting go of a bar: she drops straight into the air (facing the user), no take-off
        if (trip.FromHang)
        {
            trip.Dir = 0f;
            trip.WalkRotation = trip.BaseRotation;
            animator.SetFloat(jumpAirSpeedParam, 1f);
            animator.CrossFadeInFixedTime(JumpState(trip.JumpKind, "Air"), 0.15f);
            trip.Phase = 41;
        }
        SitDebug($"{(trip.FromHang ? "lets go of the bar and drops" : float.IsNaN(trip.AirTop) ? "jumps" : "jumps from mid-air")} ({trip.JumpKind.name}, {distance:F0} px) to {trip.Target.Name} at {TargetX(trip.Target):F0}", false);
    }

    /// <summary>She stands on the trip's surface: she turns to where she goes and starts walking.</summary>
    void BeginWalk(Trip trip)
    {
        if (!SurfaceNow(trip, out float left, out float top) || !ComputeZoneDesktop(out float hx, out _) ||
            !WindowManager.Instance.GetWindowRect(unityHWND, out RectInt win))
        {
            EndTrip(false);
            return;
        }
        float to = TargetX(trip.Target);
        trip.Phase = 10;
        trip.PhaseStart = Time.unscaledTime;
        trip.Dir = Mathf.Sign(to - hx);
        // (the window's x along the surface: it follows the surface if it moves)
        trip.WalkX = win.x - left;
        trip.WalkToX = win.x + (to - hx) - left;
        trip.SoleOffset = win.y - top;
        trip.BaseRotation = animator.transform.rotation;
        // (very near: a few steps sideways or backwards; far: running)
        var gait = trip.FixedGait ?? PickGait(Mathf.Abs(to - hx), trip.Dir);
        trip.WalkRotation = GaitRotation(gait, trip.Dir, trip.BaseRotation);
        PickWalk(gait);
        animator.SetBool(isWalkingParam, true);
        string how = gait == Gait.Run ? "runs" : gait == Gait.Back ? "walks backwards" : gait == Gait.Walk ? "walks" : "steps sideways";
        SitDebug($"{how} to {to:F0} ({Mathf.Abs(to - hx):F0} px){(trip.Target.Stands ? "" : " to sit on " + trip.Target.Name)}", false);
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

    /// <summary>The Walk blend tree's clips, in its order (walks, runs, steps to the side, walking backwards).</summary>
    List<string> WalkNames() => _walkNames ??= AnimationPrefs.Animations.walks.Count > 0
        ? AnimationPrefs.Animations.walks
        : animator.runtimeAnimatorController.animationClips.Select(c => c.name).Where(n => n.StartsWith("Walk_")).Distinct()
            .OrderBy(n => n, StringComparer.Ordinal).ToList();

    /// <summary>How she goes along a surface: the clips' name prefix in the Walk blend tree.</summary>
    public enum Gait { Walk, Run, StepLeft, StepRight, Back }

    public static string GaitPrefix(Gait gait) => gait + "_";

    /// <summary>The gait of a Walk blend tree clip.</summary>
    public static Gait GaitOf(string clip)
    {
        foreach (Gait g in Enum.GetValues(typeof(Gait)))
            if (clip.StartsWith(GaitPrefix(g))) return g;
        return Gait.Walk;
    }

    /// <summary>The clips of <paramref name="gait"/> that are on for this model (Settings > Animations).</summary>
    List<int> GaitClipsOn(Gait gait)
    {
        var names = WalkNames();
        return Enumerable.Range(0, names.Count).Where(i => GaitOf(names[i]) == gait && AnimationPrefs.IsOn(names[i])).ToList();
    }

    /// <summary>Some walk is turned on for this model (Settings > Animations); without one she jumps instead.</summary>
    bool AnyWalkOn() => !animator.parameters.Any(p => p.nameHash == walkIndexParam) || WalkNames().Count == 0 ||
                        GaitClipsOn(Gait.Walk).Count > 0;

    /// <summary>
    /// How she goes <paramref name="distance"/> px along a surface: a few steps sideways or backwards when it is very
    /// near, running when it is far, else walking (as far as those are on).
    /// </summary>
    Gait PickGait(float distance, float dir)
    {
        // MATEENGINE_WALK=<part of a clip's name>: its gait (a step sideways: to the side she goes)
        var wanted = Environment.GetEnvironmentVariable("MATEENGINE_WALK");
        if (!string.IsNullOrEmpty(wanted) && WalkNames().Find(n => n.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0) is { } forced)
        {
            var g = GaitOf(forced);
            return g == Gait.StepLeft || g == Gait.StepRight ? (dir > 0f ? Gait.StepLeft : Gait.StepRight) : g;
        }
        if (distance < ShortTripPx)
        {
            var near = new List<Gait>();
            if (GaitClipsOn(dir > 0f ? Gait.StepLeft : Gait.StepRight).Count > 0) near.Add(dir > 0f ? Gait.StepLeft : Gait.StepRight);
            if (GaitClipsOn(Gait.Back).Count > 0) near.Add(Gait.Back);
            if (near.Count > 0) return near[UnityEngine.Random.Range(0, near.Count)];
        }
        if (distance > LongTripPx && GaitClipsOn(Gait.Run).Count > 0) return Gait.Run;
        return Gait.Walk;
    }

    const float ShortTripPx = 160f, LongTripPx = 700f;

    /// <summary>
    /// One of her clips of <paramref name="gait"/> that are on, not the one she had last time (MATEENGINE_WALK=&lt;part of
    /// a name&gt;: that one).
    /// </summary>
    void PickWalk(Gait gait)
    {
        if (!animator.parameters.Any(p => p.nameHash == walkIndexParam)) return;
        var names = WalkNames();
        if (names.Count == 0) return;
        var wanted = Environment.GetEnvironmentVariable("MATEENGINE_WALK");
        // (a side step's name names its side: the other side's clip of the same style)
        if (!string.IsNullOrEmpty(wanted) && (gait == Gait.StepLeft || gait == Gait.StepRight))
            wanted = wanted.Replace("StepLeft_", "").Replace("StepRight_", "").Replace("Step", "");
        int pick = string.IsNullOrEmpty(wanted) ? -1
            : names.FindIndex(n => GaitOf(n) == gait && n.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0);
        if (pick < 0)
        {
            var on = GaitClipsOn(gait);
            if (on.Count == 0) on = Enumerable.Range(0, names.Count).Where(i => GaitOf(names[i]) == gait).ToList();
            if (on.Count == 0) on = Enumerable.Range(0, names.Count).ToList();
            if (on.Count > 1) on.Remove(_lastWalk);
            pick = on[UnityEngine.Random.Range(0, on.Count)];
        }
        _lastWalk = pick;
        animator.SetFloat(walkIndexParam, pick);
        SitDebug($"walk: {names[pick]}", false);
    }

    /// <summary>Her rotation for <paramref name="gait"/> going right (+1) or left (-1) on the screen.</summary>
    Quaternion GaitRotation(Gait gait, float dir, Quaternion front) =>
        gait == Gait.StepLeft || gait == Gait.StepRight ? front : WalkRotation(gait == Gait.Back ? -dir : dir);

    // clips made in place, with no speed of their own: how fast the foot on the ground goes back in them (units/s)
    static readonly Dictionary<string, float> InPlaceSpeeds = new Dictionary<string, float> { ["Walk_Bouncy"] = 1.18f };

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
            else if (InPlaceSpeeds.TryGetValue(clip.name, out float known)) units = known;
            SitDebug($"walk: {clip.name} goes {speed:F3} units/s", false);
        }
        return units * animator.humanScale * animator.transform.lossyScale.y * PxPerWorldUnit();
    }

    /// <summary>Where her hips go now (the window may have moved), or null when the target is gone.</summary>
    Vector2? TripDestination(Trip trip)
    {
        var t = trip.Target;
        if (t.Hang) return new Vector2(t.Spot.x, HangSolesY(t) - trip.HipHeight);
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
        if (controller.isDragging || !SaveLoadHandler.Instance.data.enableWindowSitting && !trip.Target.Stands && !trip.Target.Hang && !trip.Target.Bed)
        {
            EndTrip(false);
            return;
        }
        float t = Time.unscaledTime - trip.PhaseStart;
        // (in a jump, or out of the screen and back, she moves in the window faster than a partial readback allows for)
        if (trip.Jump && trip.Phase >= 41 || trip.Phase is >= 51 and <= 55) APIs.Wayland.WaylandLayerHost.RequestFullReadback();
        switch (trip.Phase)
        {
            case 20: // getting up onto the surface: her soles stay on it while the sit pose gives way to standing
            {
                if (!SurfaceNow(trip, out _, out float top)) { LoseGround(trip, "what she got up on is gone"); return; }
                bool onIt = false;
                if (LowestContactDesktopY(new[] { SeatContact.Feet }, out float soleY) && WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r))
                {
                    float error = top - soleY;
                    float step = t >= SettleStandSeconds ? error
                        : Mathf.SmoothDamp(0f, error, ref trip.LandVel, 0.08f, 4000f, Time.unscaledDeltaTime);
                    int dy = Mathf.RoundToInt(step);
                    if (dy != 0) WindowManager.Instance.SetWindowPosition(new Vector2Int(r.x, r.y + dy));
                    onIt = Mathf.Abs(error - dy) <= 2f;
                }
                // (standing, out of the transition, on it; or long enough)
                if (t < SettleStandSeconds || (animator.IsInTransition(0) || !onIt) && t < 1.5f) return;
                if (trip.UpOnly) StayStanding(trip);
                else if (trip.Catch) BeginCatch(trip);
                else if (trip.Jump) BeginJump(trip);
                else BeginWalk(trip);
                return;
            }
            case 70: // falling (AvatarWindowHandler.Fall.cs)
            case 71:
                UpdateFall(trip, t);
                return;
            case 80: // leaping (AvatarWindowHandler.Leap.cs)
            case 81:
                UpdateLeap(trip, t);
                return;
            case 89:
            case 90: // jumping at the cursor, and hanging from it (AvatarWindowHandler.Catch.cs)
            case 91:
            case 92:
                UpdateCatchTrip(trip, t);
                return;
            case 60: // her bed (AvatarWindowHandler.Bed.cs)
            case 61:
                UpdateBedTrip(trip, t);
                return;
            case 50: // grabbing a bar (AvatarWindowHandler.Hang.cs)
                UpdateGrab(trip, t);
                return;
            case 51: // up and out of the screen, to hang upside down
            case 52:
            case 53:
            case 54: // ... and back to hanging by her hands
            case 55:
                UpdateUpside(trip, t);
                return;
            case 40: // turning to where she jumps
            {
                float u = trip.Dir == 0f ? 1f : Mathf.Clamp01(t / TurnSeconds);
                animator.transform.rotation = Quaternion.Slerp(trip.BaseRotation, trip.WalkRotation, u * u * (3f - 2f * u));
                if (u < 1f) return;
                animator.CrossFadeInFixedTime(JumpState(trip.JumpKind, "Start"), 0.12f);
                trip.Phase = 41;
                trip.PhaseStart = Time.unscaledTime;
                return;
            }
            case 41: // taking off: the window stays put until her feet leave the ground
            {
                var kind = trip.JumpKind;
                if (t < (trip.FromHang ? 0f : kind.takeOff)) return;
                var to = JumpLanding(trip);
                if (!SurfaceNow(trip, out _, out float top)) { LoseGround(trip, "what she jumped from is gone"); return; }
                if (to == null) { StayBeforeTakeOff(trip, false); return; }
                if (!ComputeZoneDesktop(out float hx, out _) || !WindowManager.Instance.GetWindowRect(unityHWND, out RectInt w))
                {
                    EndTrip(false);
                    return;
                }
                trip.FirstTo = trip.LastTo = to.Value;
                trip.Root0 = new Vector2(hx, top);
                trip.Window0 = w.position;
                float dist = Vector2.Distance(trip.Root0, to.Value);
                trip.Duration = Mathf.Clamp(0.35f + dist / 2200f, 0.45f, 1.2f);
                // a whole jump's air: not much faster or slower than it was made, and played to last as long
                if (!kind.airLoops && kind.air > 0f)
                {
                    trip.Duration = Mathf.Clamp(trip.Duration, kind.air * 0.5f, kind.air * 1.6f);
                    animator.SetFloat(jumpAirSpeedParam, kind.air / trip.Duration);
                }
                // high enough to come down onto a higher edge, not just reach it
                float least = Mathf.Max(40f, (trip.Root0.y - to.Value.y) * 0.35f + 50f);
                trip.Arc = Mathf.Max(Mathf.Clamp(50f + dist * 0.15f, 60f, 240f), least);
                // and if it can be, not so high that her head goes off the top of the screen
                float higher = Mathf.Min(trip.Root0.y, to.Value.y);
                var mon = MonitorAt(WindowManager.Instance.GetAllMonitors().Values.ToList(), (trip.Root0.x + to.Value.x) / 2f, higher - 1f);
                if (mon != null && trip.HipHeight > 0f)
                    trip.Arc = Mathf.Max(Mathf.Min(trip.Arc, higher - trip.HipHeight * 1.9f - mon.Value.y - 20f), least);
                // up to a bar: just enough to come up under it; dropping from one: hardly any
                if (trip.Target.Hang) trip.Arc = trip.Target.Upside ? 0f : 30f;
                if (trip.FromHang) trip.Arc = 15f;
                trip.Phase = 42;
                trip.PhaseStart = Time.unscaledTime;
                return;
            }
            case 42: // in the air: the window carries her along an arc to where she lands (it follows a moving window)
            {
                var to = JumpLanding(trip);
                if (to == null || OutOfReach(trip, to.Value)) { LoseGround(trip, "where she jumped to is gone"); return; }
                if (!WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r)) { EndTrip(false); return; }
                trip.LastTo = to.Value;
                float u = Mathf.Clamp01(t / trip.Duration);
                var p = new Vector2(Mathf.Lerp(trip.Root0.x, to.Value.x, u),
                    Mathf.Lerp(trip.Root0.y, to.Value.y, u) - trip.Arc * 4f * u * (1f - u));
                var at = trip.Window0 + Vector2Int.RoundToInt(p - trip.Root0);
                if (at != r.position) WindowManager.Instance.SetWindowPosition(at);
                if (u < 1f) return;
                // (up to a bar: she grabs it instead of landing)
                if (trip.Target.Hang)
                {
                    BeginHang(trip);
                    return;
                }
                animator.CrossFadeInFixedTime(JumpState(trip.JumpKind, "Land"), 0.08f);
                SetLandingSurface(trip);
                if (SurfaceNow(trip, out float left, out float top))
                {
                    trip.WalkX = at.x - left;
                    trip.SoleOffset = at.y - top;
                }
                trip.LandVel = 0f;
                trip.LandDone = 0f;
                trip.Phase = 43;
                trip.PhaseStart = Time.unscaledTime;
                return;
            }
            case 43: // landing (down into a crouch and up again; the window stays on the surface if it moves)
            {
                if (!SurfaceNow(trip, out float left, out float top)) { LoseGround(trip, "what she landed on is gone"); return; }
                if (WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r))
                {
                    var at = new Vector2Int(Mathf.RoundToInt(left + trip.WalkX), Mathf.RoundToInt(top + trip.SoleOffset));
                    if (at != r.position) WindowManager.Instance.SetWindowPosition(at);
                }
                if (t < trip.JumpKind.landing) return;
                // then like at the end of a walk: turning back, and sitting down for a seat
                trip.Phase = 12;
                trip.PhaseStart = Time.unscaledTime;
                return;
            }
            case 10: // turning to where she goes (the walk starts meanwhile)
            {
                float u = Mathf.Clamp01(t / TurnSeconds);
                animator.transform.rotation = Quaternion.Slerp(trip.TurnFrom ?? trip.BaseRotation, trip.WalkRotation, u * u * (3f - 2f * u));
                if (u < 1f) return;
                trip.SpeedPx = trip.ClipSpeedPx = WalkSpeedPx();
                trip.Phase = 11;
                trip.PhaseStart = Time.unscaledTime;
                return;
            }
            case 11: // walking: the window goes along at her stride
            {
                if (!SurfaceNow(trip, out float left, out float top)) { LoseGround(trip, "what she walked on is gone"); return; }
                if (!WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r)) { EndTrip(false); return; }
                if (trip.Chase != IntPtr.Zero && UpdateChase(trip, r, left)) return;
                // (the animation's time: her stride)
                trip.WalkX += trip.Dir * trip.SpeedPx * Time.deltaTime;
                bool there = trip.Dir > 0f ? trip.WalkX >= trip.WalkToX : trip.WalkX <= trip.WalkToX;
                if (there) trip.WalkX = trip.WalkToX;
                int x = Mathf.RoundToInt(left + trip.WalkX), y = Mathf.RoundToInt(top + trip.SoleOffset);
                if (x != r.x || y != r.y) WindowManager.Instance.SetWindowPosition(new Vector2Int(x, y));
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
                bool settled = !trip.Jump || SettleLanding(trip, t);
                if (u < 1f || !settled) return;
                SitDebug($"{(trip.Jump ? "jumped" : "walked")} to {TargetX(trip.Target):F0}", false);
                if (trip.Target.Stands)
                {
                    EndTrip(true);
                    return;
                }
                // a seat: she sits down where she stands (the sit pose blends in from Idle)
                trip.SitFromY = float.NaN;
                trip.SitContact = null;
                animator.SetBool("isWindowSit", true);
                trip.Phase = 13;
                trip.PhaseStart = Time.unscaledTime;
                return;
            }
            case 13: // sitting down: while the sit pose blends in, what it rests on goes down onto the edge (no drop after)
            {
                if (!SurfaceNow(trip, out _, out float top)) { LoseGround(trip, "what she sat down on is gone"); return; }
                if (!WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r)) { EndTrip(false); return; }
                // what the sit pose rests on (its seat rule), once its clip plays
                if (trip.SitContact == null)
                {
                    string clip = IncomingSitClip();
                    trip.SitContact = clip != null && _seatRuleByClip.TryGetValue(clip, out var rule) ? rule.Contact : null;
                    if (trip.SitContact == null && t < 0.2f) return;
                    trip.SitContact ??= new[] { SeatContact.Pelvis };
                    trip.PhaseStart = Time.unscaledTime;
                }
                float u = Mathf.Clamp01((Time.unscaledTime - trip.PhaseStart) / SitDownSeconds);
                if (LowestContactDesktopY(trip.SitContact, out float contactY))
                {
                    // the window goes (gradually, as far as the pose has blended in) to where the contact is on the edge;
                    // the pose moves the contact too, so this is measured again every frame
                    if (float.IsNaN(trip.SitFromY)) trip.SitFromY = r.y;
                    float needed = r.y - trip.SitFromY + (top + seatOffsetPx - contactY);
                    int y = Mathf.RoundToInt(trip.SitFromY + needed * (u * u * (3f - 2f * u)));
                    if (y != r.y) WindowManager.Instance.SetWindowPosition(new Vector2Int(r.x, y));
                }
                if (u < 1f) return;
                // (what rests on the edge now becomes the seat)
                SitAtTarget(trip);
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

    /// <summary>
    /// After a jump, once she stands: her soles onto the surface. The arc puts them about there, but the landing clip's
    /// pose doesn't end exactly where the one she took off in had them. True when done.
    /// </summary>
    bool SettleLanding(Trip trip, float t)
    {
        if (trip.LandDone >= 2f) return true;
        if (t > 1.5f) return true;
        if (!animator.GetCurrentAnimatorStateInfo(0).IsName("Idle") || animator.IsInTransition(0)) return false;
        if (!SurfaceNow(trip, out _, out float top) || !WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r)) return true;
        if (trip.LandDone == 0f)
        {
            if (!LowestContactDesktopY(new[] { SeatContact.Feet }, out float soleY)) return true;
            trip.LandDone = 1f;
            trip.LandShift = top - soleY;
            SitDebug($"landed: soles {Mathf.Abs(top - soleY):F0} px {(soleY > top ? "below" : "above")} the surface", false);
        }
        float step = Mathf.SmoothDamp(0f, trip.LandShift, ref trip.LandVel, 0.08f, 3000f, Time.unscaledDeltaTime);
        // (at least a pixel a frame: a few pixels left would round to none)
        int dy = Mathf.Abs(trip.LandShift) <= 1f ? Mathf.RoundToInt(trip.LandShift)
            : Mathf.Abs(step) < 1f ? (int)Mathf.Sign(trip.LandShift) : Mathf.RoundToInt(step);
        if (dy != 0)
        {
            WindowManager.Instance.SetWindowPosition(new Vector2Int(r.x, r.y + dy));
            trip.LandShift -= dy;
        }
        if (Mathf.Abs(trip.LandShift) >= 1f) return false;
        trip.LandDone = 2f;
        return true;
    }

    void Land(Trip trip)
    {
        if (trip.Target.Hang)
        {
            BeginHang(trip);
            return;
        }
        animator.SetBool(isDraggingParam, false);
        if (trip.Target.Stands)
        {
            trip.Phase = 2;
            trip.PhaseStart = Time.unscaledTime;
            return;
        }
        SitAtTarget(trip);
    }

    /// <summary>The sit clip she is blending into, or plays (null: none).</summary>
    string IncomingSitClip()
    {
        if (!animator.IsInTransition(0)) return CurrentSitClip();
        string best = null;
        float weight = 0f;
        foreach (var info in animator.GetNextAnimatorClipInfo(0))
            if (info.clip != null && IsSitClip(info.clip.name) && info.weight > weight)
            {
                weight = info.weight;
                best = info.clip.name;
            }
        return best;
    }

    /// <summary>She is at the trip's seat (floated or walked there): she sits down on it, and the trip ends.</summary>
    void SitAtTarget(Trip trip)
    {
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
        SitDebug($"{trip.Target.Name} is gone or covered", false);
        EndTrip(false);
        // (she falls, if she can; else she stays where she is)
        BeginFall("nothing to sit on");
    }

    void EndTrip(bool arrived)
    {
        if (_trip == null) return;
        string by = _trip.Fall ? "fell" : _trip.Walk ? "walked" : _trip.Jump ? "jumped" : "floated";
        // (stopped while sitting down, and not sat on anything: out of the sit pose)
        if (_trip.Phase == 13 && snappedHWND == IntPtr.Zero && animator != null) animator.SetBool("isWindowSit", false);
        if ((_trip.Walk || _trip.Jump) && animator != null)
        {
            animator.SetBool(isWalkingParam, false);
            // (getting up: not turned yet)
            if (_trip.Phase != 20) animator.transform.rotation = _trip.BaseRotation;
            // (stopped in a jump, not grabbed: back to standing; the air state would loop)
            if (_trip.Jump && !arrived && (_trip.Phase >= 41 && _trip.Phase <= 43 || _trip.Phase >= 70) && controller != null && !controller.isDragging)
                animator.CrossFadeInFixedTime(idleState, 0.2f);
        }
        // (not grabbed: out of the carried pose)
        else if (animator != null && controller != null && !controller.isDragging) animator.SetBool(isDraggingParam, false);
        // (stopped while grabbing a bar, not grabbed: back to standing)
        if (_trip.Phase is >= 50 and <= 55 && !arrived && animator != null && controller != null && !controller.isDragging)
            animator.CrossFadeInFixedTime(idleState, 0.3f);
        var target = _trip.Target;
        bool chased = _trip.Chase != IntPtr.Zero || _trip.PoseOnly;
        _trip = null;
        _cursor = null;
        if (_traveler == this) _traveler = null;
        WindowManager.Instance?.SetMovedByCode(false);
        if (arrived)
        {
            // (running after a window isn't getting somewhere, nor is hanging another way)
            if (!chased)
            {
                ArrivedAt = Time.unscaledTime;
                ArrivedBy = by;
            }
            // by a side edge: she hides behind it, peeking out
            if (target.Peek && Hide != null && Hide.PeekFrom(target.PeekLeft)) SitDebug($"peeks out from {target.Name}", false);
            if (target.LeanOn != IntPtr.Zero) BeginLean(target.LeanOn, target.LeanSide);
        }
    }
}
