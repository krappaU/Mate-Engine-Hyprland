using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// Hanging by her hands from the bottom edge of a bar along the top of a monitor (WindowManager.GetTopBars), by
/// herself ("Move on her own"): she jumps up to it (or floats there), grabs it, and hangs (the Hang state, one of the
/// Hang_* clips the Animations page has on, per HangIndex), her hands kept on the edge. On her next move she lets go
/// and drops (the jump's air and landing) onto a window or the bottom of the monitor; grabbed, she is carried.
/// Carried up to a bar and let go there (her head an arm's length under its edge, or up in it), she grabs it too.
/// Her thumbs (across, under her curled fingers in the clip) are kept along the edge, under it, and what of her is
/// over the bar is hidden (the sitting occluder's quad): her fingers go over the edge to the far side, as in a grip.
/// With the Steam version's clips (<see cref="PrivateClips"/>) she also hangs upside down, by her feet, also from the top
/// of the screen where there is no bar: she reaches up, jumps and turns over; let go of her up there to put her there.
/// </summary>
public partial class AvatarWindowHandler
{
    static readonly int upsideState = Animator.StringToHash("Base Layer.Screen Hang");
    static readonly int reachState = Animator.StringToHash("Base Layer.Screen ReachStart");
    // the jump up to it: only its start is a clip, she turns over at its top
    static readonly AnimationPrefs.JumpEntry ReachJump = new AnimationPrefs.JumpEntry { name = "Screen Reach", takeOff = 0.52f, airLoops = true };
    // from her ankles down to her model's ground, upside down, in her size; turning over takes this long
    const float UpsideDrop = 1.82f, TurnOverSeconds = 0.6f;
    // put down with her head this near under the edge (in arm lengths: about where the top of her head touches it)
    const float FeetReach = 0.8f;

    /// <summary>This build has the clips for hanging upside down.</summary>
    public static bool UpsideClips => PrivateClips.Has("SCREEN_HANG") && PrivateClips.Has("SCREEN_REACH");

    bool UpsideOn => UpsideClips && SaveLoadHandler.Instance.data.screenHanging && animator.HasState(0, upsideState) && animator.HasState(0, reachState);

    /// <summary>She hangs by her feet (or turns over to).</summary>
    public bool IsUpside => _hanging is { Upside: true } || _trip is { Phase: 50, Target: { Upside: true } };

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

    /// <summary>Between her ankles (desktop px; the higher one's height): what goes on the edge upside down.</summary>
    bool AnklesDesktop(out Vector2 at)
    {
        at = default;
        if (boneLFoot == null || boneRFoot == null || !ComputeDesktopFromWorld(boneLFoot.position, out float lx, out float ly) ||
            !ComputeDesktopFromWorld(boneRFoot.position, out float rx, out float ry)) return false;
        at = new Vector2((lx + rx) / 2f, Mathf.Min(ly, ry));
        return true;
    }

    bool HoldDesktop(bool upside, out Vector2 at) => upside ? AnklesDesktop(out at) : GripDesktop(out at);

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
        public bool Upside;     // by her feet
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

    /// <summary>How far below her hands her soles are when she hangs, px (from the bones: legs, body, arms up).</summary>
    float HangDropPx(bool upside = false)
    {
        if (upside) return UpsideDrop * PushUnitPx() + _soleBelowGround;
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
        // a trip of its own: just the grab (phase 50)
        _trip = new Trip { Target = target, PhaseStart = Time.unscaledTime, HipHeight = StandingHipHeightPx(), BaseRotation = animator.transform.rotation };
        _traveler = this;
        WindowManager.Instance.SetMovedByCode(true);
        SitDebug($"put down under {target.Name} ({hy - found.yMax:F0} px under its edge)", false);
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
            float drop = HangDropPx(feet);
            if (mon == null || drop <= 0f || !allowed(mon.Value) || bar.yMax + drop > mon.Value.yMax) continue;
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

    /// <summary>A trip got her to the bar (the jump's top, or floated there): she grabs it.</summary>
    void BeginHang(Trip trip)
    {
        animator.SetBool(isDraggingParam, false);
        if (trip.Target.Upside) animator.CrossFadeInFixedTime(upsideState, TurnOverSeconds * 0.8f, 0, 0f);
        else
        {
            PickHang();
            animator.CrossFadeInFixedTime(hangState, 0.15f);
        }
        // (turned back to the user while she grabs)
        if (trip.Walk || trip.Jump) animator.transform.rotation = trip.BaseRotation;
        trip.Phase = 50;
        trip.PhaseStart = Time.unscaledTime;
        trip.LandVel = 0f;
        SitDebug($"{(trip.Target.Upside ? "turns over at" : "grabs the bar at")} {trip.Target.Spot.x:F0},{trip.Target.Bar.yMax}", false);
    }

    /// <summary>Phase 50: while the Hang pose blends in, the window takes her hands to the bar's edge; then she hangs.</summary>
    void UpdateGrab(Trip trip, float t)
    {
        bool feet = trip.Target.Upside;
        float seconds = feet ? TurnOverSeconds : GrabSeconds;
        var target = new Vector2(trip.Target.Spot.x, trip.Target.Bar.yMax + (feet ? 0f : GripBelowPx));
        // (turning over, her feet come up only at the end: before that they would take the window with them)
        if ((!feet || t > seconds * 0.8f) && HoldDesktop(feet, out var grip) && WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r))
        {
            // (gradually at first: the pose and the window move together)
            float u = Mathf.Clamp01(t / seconds);
            var step = (target - grip) * (feet ? 1f - Mathf.Exp(-14f * Time.unscaledDeltaTime) : t >= seconds ? 1f : Mathf.Lerp(0.25f, 1f, u));
            var d = Vector2Int.RoundToInt(step);
            if (d != Vector2Int.zero) WindowManager.Instance.SetWindowPosition(r.position + d);
        }
        if (t < seconds + (feet ? 0.35f : 0.15f)) return;
        _hanging = new Hanging { Bar = trip.Target.Bar, GripX = target.x, Upside = feet };
        SitDebug($"hangs {(feet ? "upside down" : "under the bar")} at {target.x:F0}", false);
        EndTrip(true);
    }

    /// <summary>While she hangs: notices what ends it (<see cref="HoldGrip"/> keeps her hands on the edge).</summary>
    void UpdateHanging()
    {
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
            _hanging = null;
            if (!BeginFall("the bar is gone")) animator.CrossFadeInFixedTime(idleState, 0.3f);
            return;
        }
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
        var state = animator.GetCurrentAnimatorStateInfo(0);
        bool holds = IsHanging && (_hanging.Upside ? state.fullPathHash == upsideState : state.IsName("Hang")) && !animator.IsInTransition(0);
        float px = holds ? PxPerWorldUnit() : 0f;
        if (px > 0f && HoldDesktop(_hanging.Upside, out var grip) && WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r))
        {
            var d = new Vector2(_hanging.GripX, _hanging.Bar.yMax + (_hanging.Upside ? 0f : GripBelowPx)) - grip;
            if (d.magnitude > Mathf.Max(20f, 0.35f * ArmLengthPx()))
            {
                var whole = Vector2Int.RoundToInt(d);
                WindowManager.Instance.SetWindowPosition(r.position + whole);
                d -= whole;
            }
            var cam = targetCamera.transform;
            _gripShift = (cam.right * d.x - cam.up * d.y) / px;
        }
        else if (_gripShift != Vector3.zero)
        {
            _gripShift *= Mathf.Exp(-12f * Time.unscaledDeltaTime);
            if (_gripShift.sqrMagnitude < 1e-8f) _gripShift = Vector3.zero;
        }
        if (_gripShift != Vector3.zero) boneHips.position += _gripShift;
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
        var inter = Intersect(cover, unityClient);
        SetOtherQuadsActive(0);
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
