using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using APIs.Wayland;
using UnityEngine;

/// <summary>
/// Hanging by her hands from the bottom edge of a bar along the top of a monitor (WindowManager.GetTopBars), by
/// herself ("Move on her own"): she jumps up to it (or floats there), grabs it, and hangs (the Hang state, one of the
/// Hang_* clips the Animations page has on, per HangIndex), her hands kept on the edge. On her next move she lets go
/// and drops (the jump's air and landing) onto a window or the bottom of the monitor; grabbed, she is carried.
/// Carried up to a bar and let go there (her head an arm's length under its edge, or up in it), she grabs it too.
/// Her thumbs (across, under her curled fingers in the clip) are kept along the edge, under it, and what of her is
/// over the bar is hidden (the sitting occluder's quad): her fingers go over the edge to the far side, as in a grip.
/// With the Steam version's clips (<see cref="PrivateClips"/>) she also hangs upside down, also from the top of the screen
/// where there is no bar: she reaches up, jumps out of sight, and comes down head first, down to her hips, to peek in. Let
/// go of her up there to put her there. The radial menu's pose item switches between the two (and her hang clips), as it does
/// between her sit poses: she pulls herself up out of sight, and comes down again the other way.
/// </summary>
public partial class AvatarWindowHandler
{
    static readonly int upsideState = Animator.StringToHash("Base Layer.Screen Hang");
    static readonly int reachState = Animator.StringToHash("Base Layer.Screen ReachStart");
    // the jump up to it: only its start is a clip, she turns over out of sight
    static readonly AnimationPrefs.JumpEntry ReachJump = new AnimationPrefs.JumpEntry { name = "Screen Reach", takeOff = 0.52f, airLoops = true };
    // in her size: she jumps up until her soles are this far over the edge, waits there upside down this far up (long hair
    // hangs down from her head), and how fast she goes up when put down there
    const float OutAbove = 0.08f, HiddenAbove = 0.6f, UpSpeed = 6f;
    // out of sight, and coming down
    const float HiddenSeconds = 0.5f, PeekSeconds = 0.55f;
    // changing how she hangs: going up out of sight
    const float PullUpSeconds = 0.45f;
    // ... and letting herself down by her hands: faster, her skirt flies up
    const float LetDownSeconds = 0.95f;
    // put down with her head this near under the edge (in arm lengths: the top of her head a little under it)
    const float FeetReach = 1.1f;

    // how far she is lifted inside the window, px. Up and down through the edge she moves in the window, not with it: the
    // picture of her follows the window a few frames late, and what hides her over the edge would be off meanwhile.
    float _lift, _liftApplied;

    /// <summary>This build has the clips for hanging upside down.</summary>
    public static bool UpsideClips => PrivateClips.Has("SCREEN_HANG") && PrivateClips.Has("SCREEN_REACH");

    bool UpsideOn => UpsideClips && SaveLoadHandler.Instance.data.screenHanging && animator.HasState(0, upsideState) && animator.HasState(0, reachState);

    /// <summary>She hangs upside down (or is about to, out of sight).</summary>
    public bool IsUpside => _hanging is { Upside: true } || _trip is { Phase: 52 or 53 or 54 };

    /// <summary>The base layer's state is one she only looks around in: her body stays as the clip has it.</summary>
    public static bool KeepsBody(AnimatorStateInfo state) => IsLeanState(state) || state.fullPathHash == braceState || state.fullPathHash == upsideState;

    /// <summary>The top of <paramref name="monitor"/>, to hang from (no monitor above it, no bar there), as a bar without height.</summary>
    static RectInt? ScreenTop(List<RectInt> monitors, List<RectInt> bars, RectInt monitor, float x)
    {
        if (MonitorAt(monitors, x, monitor.y - 2) != null || bars.Any(b => b.y < monitor.y + 4 && b.yMax > monitor.y && x >= b.x && x <= b.xMax)) return null;
        return new RectInt(monitor.x, monitor.y, monitor.width, 0);
    }

    /// <summary>The bar, or the monitor whose top it is, is where it was.</summary>
    static bool StillThere(RectInt bar) => bar.height > 0 ? WindowManager.Instance.GetTopBars().Any(b => b.Equals(bar))
        : WindowManager.Instance.GetAllMonitors().Values.Any(m => m.x == bar.x && m.y == bar.y && m.width == bar.width);

    static readonly int hangState = Animator.StringToHash("Base Layer.Hang");
    static readonly int hangIndexParam = Animator.StringToHash("HangIndex");
    // the top of her thumbs this far under the bar's bottom edge: the fingers above them are over the edge, out of sight
    const float GripBelowPx = 1f;
    // grabbing: the Hang pose blends in this long, while her hands go onto the edge
    const float GrabSeconds = 0.45f;

    sealed class Hanging
    {
        public RectInt Bar;
        public float GripX;     // where along the bar her hands hold (desktop x)
        public bool Upside;     // upside down, her hips at the edge
        public bool OnBigScreen; // the big screen was opened meanwhile
    }

    Hanging _hanging;
    bool _hangWasDragging;

    bool? _hasHang;
    bool HasHangState => _hasHang ??= animator.HasState(0, hangState) && animator.parameters.Any(p => p.nameHash == hangIndexParam);

    /// <summary>The hang clips on for this model (Settings > Animations); none: she doesn't hang.</summary>
    List<string> HangsOn() => HasHangState ? AnimationPrefs.Animations.hangs.Where(AnimationPrefs.IsOn).ToList() : new List<string>();

    /// <summary>She hangs under a bar (holding on: not on a trip, not held).</summary>
    public bool IsHanging => _hanging != null && _trip == null && controller != null && !controller.isDragging;

    /// <summary>She hangs, her soles at <paramref name="soleY"/> (desktop y): where she drops from.</summary>
    bool HangsNow(out float soleY)
    {
        soleY = float.NaN;
        return IsHanging && StandingSoleDesktopY(out soleY);
    }

    /// <summary>Plays one of her hang clips (a random one of those on).</summary>
    void PickHang()
    {
        var on = HangsOn();
        if (on.Count == 0) return;
        animator.SetFloat(hangIndexParam, AnimationPrefs.Animations.hangs.IndexOf(on[UnityEngine.Random.Range(0, on.Count)]));
    }

    /// <summary>The ways she can hang here: her hang clips by their index, and -1 for upside down.</summary>
    List<int> HangPoses()
    {
        var poses = new List<int>();
        if (_hanging == null) return poses;
        // (by her hands she reaches further down)
        var monitors = WindowManager.Instance.GetAllMonitors().Values.ToList();
        var monitor = MonitorAt(monitors, _hanging.GripX, _hanging.Bar.yMax + 1);
        float drop = HangDropPx();
        if (!_hanging.Upside || monitor != null && drop > 0f && _hanging.Bar.yMax + drop <= monitor.Value.yMax)
            poses.AddRange(HangsOn().Select(clip => AnimationPrefs.Animations.hangs.IndexOf(clip)).OrderBy(i => i));
        if (UpsideOn) poses.Add(-1);
        return poses;
    }

    int CurrentHangPose => _hanging.Upside ? -1 : Mathf.RoundToInt(animator.GetFloat(hangIndexParam));

    /// <summary>She hangs, and could hang another way.</summary>
    public bool CanSwitchHangPose => IsHanging && !_hanging.OnBigScreen && !(BigScreen != null && BigScreen.HasCamera) && HangPoses().Any(p => p != CurrentHangPose);

    /// <summary>Hangs the next way, like <see cref="SwitchSitPose"/>. False when she doesn't hang, or there is no other.</summary>
    public bool SwitchHangPose()
    {
        if (!CanSwitchHangPose || animator.IsInTransition(0)) return false;
        var poses = HangPoses();
        int next = poses[(poses.IndexOf(CurrentHangPose) + 1) % poses.Count];
        if (next >= 0 && !_hanging.Upside)
        {
            animator.SetFloat(hangIndexParam, next);
            return true;
        }
        if (!ComputeDesktopFromWorld(animator.transform.position, out float x, out float y)) return false;
        var was = _hanging;
        _hanging = null;
        _trip = new Trip
        {
            Target = new MoveTarget
            {
                Hang = true, Upside = !was.Upside, Bar = was.Bar, Spot = new Vector2(was.Upside ? x : was.GripX, was.Bar.yMax),
                Name = was.Bar.height > 0 ? "a bar" : "the top of the screen",
            },
            PoseOnly = true, Root0 = new Vector2(x, y), HipHeight = StandingHipHeightPx(), BaseRotation = animator.transform.rotation,
            PhaseStart = Time.unscaledTime, Phase = 54,
        };
        if (was.Upside) _trip.Arc = UpsideHipsPx(out float over) ? over + HiddenAbove * PushUnitPx() : 1.5f * PushUnitPx();
        else
        {
            // (she holds on already: no reaching up)
            LookForGap(was.Bar);
            _trip.Phase = 51;
            _trip.PhaseStart -= ReachJump.takeOff;
        }
        _traveler = this;
        WindowManager.Instance.SetMovedByCode(true);
        SitDebug(was.Upside ? "goes up, to hang by her hands" : "pulls herself up, to hang upside down", false);
        return true;
    }

    /// <summary>
    /// The top of her thumbs (desktop px; the higher hand's height), which goes along the edge, under it: half a
    /// thumb's thickness above its last joint. The knuckles for a model without thumb bones.
    /// </summary>
    bool GripDesktop(out Vector2 grip)
    {
        grip = default;
        float y = float.MaxValue, x = 0f;
        int hands = 0;
        foreach (var (hand, knuckle, thumb, thumbEnd) in new[]
        {
            (HumanBodyBones.LeftHand, HumanBodyBones.LeftMiddleProximal, HumanBodyBones.LeftThumbIntermediate, HumanBodyBones.LeftThumbDistal),
            (HumanBodyBones.RightHand, HumanBodyBones.RightMiddleProximal, HumanBodyBones.RightThumbIntermediate, HumanBodyBones.RightThumbDistal),
        })
        {
            var h = animator.GetBoneTransform(hand);
            if (h == null) continue;
            var t1 = animator.GetBoneTransform(thumb);
            var t2 = animator.GetBoneTransform(thumbEnd);
            var k = animator.GetBoneTransform(knuckle);
            // (a thumb is about a quarter of its middle bone's length thick, each side of its bones)
            var point = t1 != null && t2 != null ? t2.position + Vector3.up * 0.25f * Vector3.Distance(t1.position, t2.position)
                : k != null ? k.position : h.position;
            if (!ComputeDesktopFromWorld(point, out float px, out float py)) continue;
            y = Mathf.Min(y, py);
            x += px;
            hands++;
        }
        if (hands == 0) return false;
        grip = new Vector2(x / hands, y);
        return true;
    }

    /// <summary>Her arm from the shoulder to the wrist, px.</summary>
    float ArmLengthPx()
    {
        var upperArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        var lowerArm = animator.GetBoneTransform(HumanBodyBones.LeftLowerArm);
        var hand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
        float px = PxPerWorldUnit();
        if (upperArm == null || lowerArm == null || hand == null || px <= 0f) return 0f;
        return (Vector3.Distance(upperArm.position, lowerArm.position) + Vector3.Distance(lowerArm.position, hand.position)) * px;
    }

    /// <summary>Where her soles are when she gets to where she hangs (desktop y); upside down: over the edge, out of sight.</summary>
    float HangSolesY(MoveTarget t) => t.Bar.yMax + (t.Upside ? -OutAbove * PushUnitPx() : HangDropPx());

    /// <summary>How far below her hands her soles are when she hangs, px (from the bones: legs, body, arms up).</summary>
    float HangDropPx()
    {
        float legs = StandingHipHeightPx(), arm = ArmLengthPx();
        var upperArm = animator.GetBoneTransform(HumanBodyBones.LeftUpperArm);
        float px = PxPerWorldUnit();
        if (legs <= 0f || arm <= 0f || boneHips == null || upperArm == null || px <= 0f) return 0f;
        return legs + Mathf.Abs(upperArm.position.y - boneHips.position.y) * px + arm;
    }

    /// <summary>
    /// Just put down: with her head an arm's length or less under a top bar's bottom edge (or up in the bar), she
    /// grabs it where she is (with a hang clip on, and not sitting).
    /// </summary>
    void GrabBarIfNear()
    {
        if (snappedHWND != IntPtr.Zero || _trip != null || Traveling || _preview != null || OnBed || IsSitBlocked() ||
            Hide is { Peeking: true } or { ComingOut: true }) return;
        bool byHands = HangsOn().Count > 0, upside = UpsideOn;
        if (!byHands && !upside) return;
        var head = animator.GetBoneTransform(HumanBodyBones.Head);
        float arm = ArmLengthPx();
        if (head == null || arm <= 0f || !ComputeDesktopFromWorld(head.position, out float hx, out float hy)) return;
        RectInt? best = null;
        float nearest = float.MaxValue;
        var monitors = WindowManager.Instance.GetAllMonitors().Values.ToList();
        var bars = WindowManager.Instance.GetTopBars();
        // (the top of the screen itself only by her feet)
        var edges = bars.ToList();
        if (upside)
            foreach (var m in monitors)
                if (hx >= m.x && hx < m.xMax && ScreenTop(monitors, bars, m, hx) is { } top) edges.Add(top);
        foreach (var bar in edges)
        {
            float below = hy - bar.yMax;
            if (hx < bar.x || hx > bar.xMax || below > arm * (byHands && bar.height > 0 ? 1.3f : FeetReach) || below < -arm * 2f || Mathf.Abs(below) >= nearest) continue;
            nearest = Mathf.Abs(below);
            best = bar;
        }
        if (best is not { } found) return;
        var monitor = MonitorAt(monitors, hx, found.y + 1);
        if (monitor == null) return;
        // (both: either, by chance)
        bool feet = upside && (!byHands || found.height == 0 || hy - found.yMax <= arm * FeetReach && UnityEngine.Random.value < 0.5f);
        var target = new MoveTarget
        {
            Hang = true, Upside = feet, Bar = found, Monitor = monitor.Value, Name = found.height > 0 ? "a bar" : "the top of the screen",
            Spot = new Vector2(Mathf.Clamp(hx, found.x + 20f, found.xMax - 20f), found.yMax),
        };
        // a trip of its own: just the grab (phase 50), or up and out of the screen (51)
        _trip = new Trip { Target = target, PhaseStart = Time.unscaledTime, HipHeight = StandingHipHeightPx(), BaseRotation = animator.transform.rotation };
        _traveler = this;
        WindowManager.Instance.SetMovedByCode(true);
        SitDebug($"put down under {target.Name} ({hy - found.yMax:F0} px under its edge)", false);
        if (feet)
        {
            LookForGap(found);
            animator.SetBool(isDraggingParam, false);
            animator.CrossFadeInFixedTime(reachState, 0.15f, 0, 0f);
            _trip.Phase = 51;
            return;
        }
        BeginHang(_trip);
    }

    /// <summary>Places to hang: spots under the top bars, on her monitor only unless <paramref name="otherMonitors"/>.</summary>
    void AddHangTargets(List<MoveTarget> targets, List<RectInt> monitors, Func<RectInt, bool> allowed, float hx)
    {
        bool byHands = HangsOn().Count > 0, upside = UpsideOn;
        if (!byHands && !upside) return;
        var bars = WindowManager.Instance.GetTopBars();
        var edges = bars.ToList();
        if (upside)
            foreach (var m in monitors)
                if (ScreenTop(monitors, bars, m, m.center.x) is { } top) edges.Add(top);
        foreach (var bar in edges)
        {
            var mon = MonitorAt(monitors, bar.center.x, bar.y + 1);
            bool feet = upside && (!byHands || bar.height == 0 || UnityEngine.Random.value < 0.5f);
            if (mon == null || !allowed(mon.Value)) continue;
            float drop = feet ? 0f : HangDropPx();
            if (!feet && (drop <= 0f || bar.yMax + drop > mon.Value.yMax)) continue;
            // (under the bar she hangs from: somewhere else along it)
            bool mine = _hanging != null && _hanging.Bar.Equals(bar);
            var spots = Enumerable.Range(1, 7).Select(k => bar.x + bar.width * k / 8f)
                .Where(x => !mine || Mathf.Abs(x - hx) > 300f).ToList();
            if (spots.Count == 0) continue;
            float sx = spots[UnityEngine.Random.Range(0, spots.Count)];
            targets.Add(new MoveTarget
            {
                Hang = true, Upside = feet, Bar = bar, Monitor = mon.Value, Spot = new Vector2(sx, bar.yMax),
                Name = (bar.height > 0 ? "under a bar" : "the top of the screen") + (feet ? ", upside down" : ""),
            });
        }
    }

    /// <summary>A trip got her to the bar (the jump's top, or floated there): she grabs it, or is out of sight over it.</summary>
    void BeginHang(Trip trip)
    {
        animator.SetBool(isDraggingParam, false);
        // (turned back to the user meanwhile)
        if (trip.Walk || trip.Jump) animator.transform.rotation = trip.BaseRotation;
        trip.PhaseStart = Time.unscaledTime;
        trip.LandVel = 0f;
        if (trip.Target.Upside)
        {
            trip.Phase = 52;
            LookForGap(trip.Target.Bar);
            _lift = 3f * PushUnitPx();
            animator.Play(upsideState, 0, 0f);
            SitDebug($"out of the screen at {trip.Target.Spot.x:F0},{trip.Target.Bar.yMax}: turns over", false);
            return;
        }
        PickHang();
        animator.CrossFadeInFixedTime(hangState, 0.15f);
        trip.Phase = 50;
        SitDebug($"grabs the bar at {trip.Target.Spot.x:F0},{trip.Target.Bar.yMax}", false);
    }

    /// <summary>Phase 50: while the Hang pose blends in, the window takes her hands to the bar's edge; then she hangs.</summary>
    void UpdateGrab(Trip trip, float t)
    {
        var target = new Vector2(trip.Target.Spot.x, trip.Target.Bar.yMax + GripBelowPx);
        if (GripDesktop(out var grip) && WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r))
        {
            // (gradually at first: the pose and the window move together)
            float u = Mathf.Clamp01(t / GrabSeconds);
            var step = (target - grip) * (t >= GrabSeconds ? 1f : Mathf.Lerp(0.25f, 1f, u));
            var d = Vector2Int.RoundToInt(step);
            if (d != Vector2Int.zero) WindowManager.Instance.SetWindowPosition(r.position + d);
        }
        if (t < GrabSeconds + 0.15f) return;
        _hanging = new Hanging { Bar = trip.Target.Bar, GripX = target.x };
        SitDebug($"hangs under the bar at {target.x:F0}", false);
        EndTrip(true);
    }

    /// <summary>
    /// Going upside down: 51 reaching up and jumping out of the screen (put down at its top; else the trip's jump or flight
    /// brought her there), 52 turned over out of sight, 53 coming down head first until her hips are at the edge. Back
    /// from it: 54 up out of the screen again, 55 coming down by her hands.
    /// </summary>
    void UpdateUpside(Trip trip, float t)
    {
        // (the big screen has the window now: she hangs there after it, see UpdateHanging)
        if (BigScreen != null && BigScreen.IsBigScreenActive)
        {
            if (!trip.Target.Upside && trip.Phase == 54) PickHang();
            _hanging = new Hanging { Bar = trip.Target.Bar, GripX = trip.Target.Spot.x, Upside = trip.Target.Upside };
            EndTrip(true);
            return;
        }
        float unit = PushUnitPx(), edge = trip.Target.Bar.yMax, x = trip.Target.Spot.x;
        if (unit <= 0f || !ComputeDesktopFromWorld(animator.transform.position, out float rootX, out float rootY)) return;
        switch (trip.Phase)
        {
            case 51:
            {
                if (t < ReachJump.takeOff)
                {
                    trip.Root0 = new Vector2(rootX, rootY);
                    return;
                }
                float up = trip.Root0.y + Mathf.Max(0f, _soleBelowGround) - edge + OutAbove * unit;
                float u = Mathf.Clamp01((t - ReachJump.takeOff) / Mathf.Max(trip.PoseOnly ? PullUpSeconds : 0.2f, up / (UpSpeed * unit)));
                _lift = Mathf.Max(0f, up) * u * (0.5f + 0.5f * u);
                if (u >= 1f) BeginHang(trip);
                return;
            }
            case 52:
                // (her window goes where it will stay, once she is in the pose)
                if (t < 0.1f || !UpsideHipsPx(out float over)) return;
                MoveRootTo(new Vector2(x, edge + over));
                _lift = over + HiddenAbove * unit;
                trip.Arc = _lift;
                if (t < HiddenSeconds) return;
                trip.Phase = 53;
                trip.PhaseStart = Time.unscaledTime;
                return;
            case 54:
            {
                // (from hanging upside down: up out of sight, and into the other pose there)
                float u = Mathf.Clamp01(t / PullUpSeconds);
                _lift = trip.Arc * u * u;
                if (u < 1f) return;
                PickHang();
                animator.Play(hangState, 0, 0f);
                _lift = trip.Arc = Mathf.Max(trip.Arc, HangDropPx() + 2f * OutAbove * unit);
                trip.Phase = 55;
                trip.PhaseStart = Time.unscaledTime;
                return;
            }
            case 55:
            {
                // (the pose first; then down, until her hands are at the edge)
                if (t < 0.1f) return;
                if (GripDesktop(out var grip) && WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r))
                {
                    var d = Vector2Int.RoundToInt(new Vector2(x, edge + GripBelowPx) - new Vector2(grip.x, grip.y + _liftApplied));
                    if (d != Vector2Int.zero) WindowManager.Instance.SetWindowPosition(r.position + d);
                }
                float v = Mathf.Clamp01((t - HiddenSeconds) / LetDownSeconds);
                _lift = trip.Arc * (1f - Mathf.SmoothStep(0f, 1f, v));
                if (v < 1f) return;
                _hanging = new Hanging { Bar = trip.Target.Bar, GripX = x };
                SitDebug($"hangs by her hands at {x:F0}", false);
                EndTrip(true);
                return;
            }
            default:
            {
                float v = 1f - Mathf.Clamp01(t / PeekSeconds);
                _lift = trip.Arc * v * v * v;
                if (t < PeekSeconds) return;
                _hanging = new Hanging { Bar = trip.Target.Bar, GripX = x, Upside = true };
                SitDebug($"hangs upside down at {x:F0}", false);
                EndTrip(true);
                return;
            }
        }
    }

    /// <summary>How far her hips are above her model's ground on screen, in the pose she is in, px.</summary>
    bool UpsideHipsPx(out float px)
    {
        px = 0f;
        if (boneHips == null || !HeightPx(animator.transform.position, boneHips.position, out px)) return false;
        px -= _liftApplied;
        return px > 0f;
    }

    // How far under the screen's top a bar begins (it floats): her legs show in the strip over it. The desktop only tells
    // the bar's layer, margins included, so it is looked up in a picture of it, whenever she comes to hang there.
    static readonly Dictionary<RectInt, float> _barGaps = new Dictionary<RectInt, float>();
    static int _gapCapture;
    static RectInt _gapBar;

    void LookForGap(RectInt bar)
    {
        if (bar.height <= 0 || _gapCapture > 0 || !WaylandLayerHost.Active) return;
        _gapCapture = WaylandLayerHost.Instance.RequestRegionAverage(bar);
        _gapBar = bar;
    }

    void PollGap()
    {
        if (_gapCapture <= 0) return;
        float edge = 0f;
        int result = WaylandLayerHost.Active ? WaylandLayerHost.Instance.PollRegion(_gapCapture, out _, out edge) : -1;
        if (result == 0) return;
        _gapCapture = 0;
        if (result < 0) return;
        float gap = Mathf.Round(edge * _gapBar.height);
        _barGaps[_gapBar] = gap >= 3f ? gap : 0f;
        SitDebug($"the bar begins {gap} px under the screen's top", false);
    }

    /// <summary>While she hangs: notices what ends it (<see cref="HoldGrip"/> keeps her hands on the edge).</summary>
    void UpdateHanging()
    {
        PollGap();
        bool dragging = controller.isDragging;
        if (_hangWasDragging && !dragging) GrabBarIfNear();
        _hangWasDragging = dragging;
        if (_hanging == null) return;
        if (controller.isDragging || _trip != null || snappedHWND != IntPtr.Zero)
        {
            SitDebug($"lets go of the bar ({(controller.isDragging ? "picked up" : _trip != null ? "goes somewhere" : "sits")})", false);
            _hanging = null;
            return;
        }
        // (the bar went away: she drops where she is, like at the end of a drag)
        if (Time.frameCount % 30 == 0 && !StillThere(_hanging.Bar))
        {
            SitDebug("the bar is gone: she lets go", false);
            var was = _hanging;
            _hanging = null;
            if (BeginFall("the bar is gone")) return;
            animator.CrossFadeInFixedTime(idleState, 0.3f);
            if (was.Upside) ComeDownFrom(was.Bar);
            return;
        }
        // (the big screen has the window now, and gives it back where it was; she stands for it, and hangs again after it)
        if (BigScreen != null && BigScreen.IsBigScreenActive)
        {
            if (!_hanging.OnBigScreen) animator.CrossFadeInFixedTime(idleState, 0.3f);
            _hanging.OnBigScreen = true;
            return;
        }
        if (_hanging.OnBigScreen)
        {
            _hanging.OnBigScreen = false;
            animator.Play(_hanging.Upside ? upsideState : hangState, 0, 0f);
            return;
        }
        // (the camera still glides back from the big screen: where she is on the desktop can't be measured until it is there)
        if (BigScreen != null && BigScreen.HasCamera) return;
        // (upside down she sways as the clip has it; only when her size changes is she put back at the edge)
        if (_hanging.Upside && !animator.IsInTransition(0) && UpsideHipsPx(out float hips) &&
            ComputeDesktopFromWorld(animator.transform.position, out float rx, out float ry) && Mathf.Abs(ry - hips - _hanging.Bar.yMax) > 0.25f * PushUnitPx())
            MoveRootTo(new Vector2(rx, _hanging.Bar.yMax + hips));
    }

    /// <summary>Upside down her model's ground is just under the edge: standing there, she'd be out of the screen from her hips up.</summary>
    void ComeDownFrom(RectInt bar)
    {
        if (!(BigScreen != null && BigScreen.IsBigScreenActive) && ComputeDesktopFromWorld(animator.transform.position, out float x, out _))
            MoveRootTo(new Vector2(x, bar.yMax + 1.9f * StandingHipHeightPx()));
    }

    /// <summary>Her model is switched off or replaced while she hangs: it (or the next one) stands when it is back.</summary>
    void EndHanging()
    {
        var was = _hanging;
        _hanging = null;
        _hangWasDragging = false;
        _gripShift = Vector3.zero;
        if (was is { Upside: true } && WindowManager.Instance != null && animator != null && targetCamera != null) ComeDownFrom(was.Bar);
    }

    // how far she is shifted inside the window (world units) so that her hands stay on the edge
    Vector3 _gripShift;

    /// <summary>
    /// After the animation: her hands stay on the bar's edge while the clip sways her body under them. She is shifted
    /// inside the window (her hips, which the animation places again each frame), by fractions of a pixel: the window
    /// only moves by whole ones, which made her sway shake. It moves only when she would get far from its middle.
    /// Let go, the shift fades out.
    /// </summary>
    void HoldGrip()
    {
        if (boneHips == null || targetCamera == null) return;
        bool cursor = HoldCursorGrip();
        var state = animator.GetCurrentAnimatorStateInfo(0);
        bool holds = IsHanging && !_hanging.Upside && state.IsName("Hang") && !animator.IsInTransition(0) &&
                     !(BigScreen != null && BigScreen.HasCamera);
        float px = holds ? PxPerWorldUnit() : 0f;
        if (px > 0f && GripDesktop(out var grip) && WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r))
        {
            var d = new Vector2(_hanging.GripX, _hanging.Bar.yMax + GripBelowPx) - grip;
            if (d.magnitude > Mathf.Max(20f, 0.35f * ArmLengthPx()))
            {
                var whole = Vector2Int.RoundToInt(d);
                WindowManager.Instance.SetWindowPosition(r.position + whole);
                d -= whole;
            }
            var cam = targetCamera.transform;
            _gripShift = (cam.right * d.x - cam.up * d.y) / px;
        }
        else if (!cursor && _gripShift != Vector3.zero)
        {
            _gripShift *= Mathf.Exp(-12f * Time.unscaledDeltaTime);
            if (_gripShift.sqrMagnitude < 1e-8f) _gripShift = Vector3.zero;
        }
        if (_gripShift != Vector3.zero) boneHips.position += _gripShift;
        if (_trip is not { Phase: >= 51 and <= 55 }) _lift = 0f;
        float scale = _lift != 0f ? PxPerWorldUnit() : 0f;
        _liftApplied = scale > 0f ? _lift : 0f;
        if (scale > 0f) boneHips.position += targetCamera.transform.up * (_lift / scale);
    }

    /// <summary>The strip over the bar she hangs from, px (0: the bar is at the screen's top), and where it ends.</summary>
    float CoverGap(out float barTop)
    {
        barTop = 0f;
        if (_push != null || (_hanging?.Bar ?? _trip?.Target.Bar) is not { height: > 0 } bar) return 0f;
        if (MonitorAt(WindowManager.Instance.GetAllMonitors().Values.ToList(), bar.center.x, bar.yMax + 1) is not { } monitor) return 0f;
        // (what the desktop tells: a bar placed with a margin; what the picture tells: one drawn with a margin)
        barTop = bar.y + (_barGaps.TryGetValue(bar, out float drawn) ? drawn : 0f);
        return Mathf.Max(0f, barTop - monitor.y);
    }

    /// <summary>
    /// While she hangs or grabs a bar, or a window is dropped over her: the occluder quad covers it, so what of her is
    /// over it (her fingers) is hidden at any depth. False when there is none (the sitting occluder is in charge).
    /// </summary>
    bool UpdateCoverOccluder()
    {
        if (CoverRect() is not { } cover) return false;
        if (_occluderSharedMat == null || targetCamera == null || !DrawnWindowRect(out RectInt u)) return false;
        var unityClient = new Rect(u.x, u.y, u.width, u.height);
        // (upside down, her legs go up behind the bar: over one that floats they show, up to the screen's top)
        float barTop = 0f, gap = _hanging is { Upside: true } || _trip is { Phase: 51 or 52 or 53 or 54 } ? CoverGap(out barTop) : 0f;
        int others = 0;
        if (gap > 0f)
        {
            // (nothing of her on a monitor above)
            float top = barTop - gap;
            var over = Intersect(new Rect(cover.x, cover.y, cover.width, top - cover.y), unityClient);
            if (over.width > 0f && over.height > 0f)
            {
                EnsureOtherQuad(0);
                UpdateQuadLocalFast(over, unityClient, 0.001f, otherMeshes[0], otherQuadGOs[0], verts4Other);
                others = 1;
            }
            cover = new Rect(cover.x, barTop, cover.width, cover.yMax - barTop);
        }
        SetOtherQuadsActive(others);
        var inter = Intersect(cover, unityClient);
        if (inter.width <= 0f || inter.height <= 0f)
        {
            SetTargetQuadActive(false);
            return true;
        }
        EnsureTargetQuad();
        UpdateQuadLocalFast(inter, unityClient, 0.001f, targetMesh, targetQuadGO, verts4);
        SetTargetQuadActive(true);
        return true;
    }

    /// <summary>Settings > Animations: hang clip <paramref name="clip"/> (switched to while she hangs; a moment in place while she stands).</summary>
    public bool PreviewHang(string clip)
    {
        int index = AnimationPrefs.Animations.hangs.IndexOf(clip);
        if (index < 0 || !HasHangState) return false;
        if (IsHanging && !IsUpside)
        {
            animator.SetFloat(hangIndexParam, index);
            return true;
        }
        if (!CanPreviewStanding) return false;
        _preview = StartCoroutine(HangPreview(index));
        return true;
    }

    IEnumerator HangPreview(int index)
    {
        animator.SetFloat(hangIndexParam, index);
        animator.CrossFadeInFixedTime(hangState, 0.25f);
        bool held = false;
        for (float t = 0f; t < 3.5f && !(held = controller.isDragging) && _trip == null; t += Time.unscaledDeltaTime) yield return null;
        if (!held) animator.CrossFadeInFixedTime(idleState, 0.3f);
        _preview = null;
    }
}
