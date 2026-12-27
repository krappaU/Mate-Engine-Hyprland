using System;
using System.Linq;
using UnityEngine;

/// <summary>
/// Leaping to a window with the Steam version's clips (<see cref="PrivateClips"/>): from her seat without getting up, or
/// from where she stands, and landing in her seat. One of her jumps (Settings > Animations, "WindowLeap"); without the
/// clips she has the others (AvatarWindowHandler.Moves.cs). Phases 80 (taking off) and 81 (in the air) of a trip.
/// </summary>
public partial class AvatarWindowHandler
{
    /// <summary>Its name in the lists of animations turned off.</summary>
    public const string LeapName = "WindowLeap";

    // to the left, to the right: from standing, from sitting
    static readonly int[] hopStates = { Animator.StringToHash("Base Layer.Window Hop Left"), Animator.StringToHash("Base Layer.Window Hop Right") };
    static readonly int[] leapStates = { Animator.StringToHash("Base Layer.Window Jump Left"), Animator.StringToHash("Base Layer.Window Jump Right") };
    // of the clips (s): she leaves the ground, or her seat; she sits in the air, about to land
    const float HopTakeOff = 0.42f, LeapTakeOff = 0.55f, LeapLand = 1.15f;
    // how often she leaps where she could also jump
    const float LeapChance = 0.65f;

    /// <summary>This build has the clips for it.</summary>
    public static bool LeapClips => PrivateClips.Has("WINDOW_HOP") && PrivateClips.Has("WINDOW_JUMP") && PrivateClips.Has("WINDOW_LAND");

    bool HasLeap => LeapClips && animator.HasState(0, seatLandState) && hopStates.Concat(leapStates).All(s => animator.HasState(0, s));

    /// <summary>She leaps to <paramref name="target"/> this time, instead of one of her other jumps.</summary>
    bool PicksLeap(MoveTarget target)
    {
        if (target.Window == IntPtr.Zero || !HasLeap || !AnimationPrefs.IsOn(LeapName)) return false;
        var wanted = Environment.GetEnvironmentVariable("MATEENGINE_JUMP");
        if (!string.IsNullOrEmpty(wanted)) return LeapName.IndexOf(wanted, StringComparison.OrdinalIgnoreCase) >= 0;
        return target.Leap || JumpsOn().Count == 0 || UnityEngine.Random.value < LeapChance;
    }

    void BeginLeap(Trip trip, bool sat)
    {
        if (!ComputeZoneDesktop(out float hx, out _)) { EndTrip(false); return; }
        trip.BaseRotation = trip.WalkRotation = animator.transform.rotation;
        trip.TakeOff = sat ? LeapTakeOff : HopTakeOff;
        trip.Phase = 80;
        trip.PhaseStart = Time.unscaledTime;
        float dx = TargetX(trip.Target) - hx;
        animator.SetFloat(jumpAirSpeedParam, 1f);
        // (the clips turn her that way and back by themselves)
        animator.CrossFadeInFixedTime((sat ? leapStates : hopStates)[dx < 0f ? 0 : 1], 0.15f, 0, 0f);
        SitDebug($"leaps {(sat ? "from her seat" : "from where she stands")} to {trip.Target.Name} at {TargetX(trip.Target):F0}", false);
    }

    /// <summary>Where her model's ground is when she sits at the trip's target in the pose she lands in.</summary>
    Vector2? LeapLanding(Trip trip, float unit) =>
        // (the window list only has her own workspace; it may be on another monitor)
        WindowManager.Instance.GetWindowRect(trip.Target.Window, out RectInt r) &&
        (cachedWindows.Any(w => w.hwnd == trip.Target.Window) || WindowManager.Instance.GetVisibleStackingList().Contains(trip.Target.Window))
            ? new Vector2(r.x + trip.Target.Fraction * r.width, r.y + _seatRise * unit) : null;

    void UpdateLeap(Trip trip, float t)
    {
        float unit = PushUnitPx();
        // (what she takes off from may be gone meanwhile)
        if (trip.Phase == 80 && !SurfaceNow(trip, out _, out _)) { LoseGround(trip, "what she took off from is gone"); return; }
        if (LeapLanding(trip, unit) is not { } to)
        {
            if (trip.Phase == 80) StayBeforeTakeOff(trip, trip.TakeOff == LeapTakeOff);
            else LoseGround(trip, "the window she leapt to is gone");
            return;
        }
        if (trip.Phase == 80)
        {
            if (t < trip.TakeOff) return;
            if (!ComputeDesktopFromWorld(animator.transform.position, out float x, out float ground)) { EndTrip(false); return; }
            trip.Root0 = new Vector2(x, ground);
            trip.FirstTo = trip.LastTo = to;
            float dist = Vector2.Distance(trip.Root0, to);
            trip.Duration = Mathf.Clamp(0.35f + dist / 2200f, 0.5f, 1.2f);
            trip.Arc = Mathf.Max(Mathf.Clamp(40f + dist * 0.15f, 50f, 220f), Mathf.Max(40f, (trip.Root0.y - to.y) * 0.35f + 40f));
            // (her head on the screen, if it can be)
            float higher = Mathf.Min(trip.Root0.y, to.y);
            if (MonitorAt(WindowManager.Instance.GetAllMonitors().Values.ToList(), to.x, higher - unit) is { } mon)
                trip.Arc = Mathf.Clamp(trip.Arc, 30f, Mathf.Max(30f, higher - 1.75f * unit - mon.y));
            animator.SetFloat(jumpAirSpeedParam, (LeapLand - trip.TakeOff) / trip.Duration);
            trip.Phase = 81;
            trip.PhaseStart = Time.unscaledTime;
            return;
        }
        if (OutOfReach(trip, to)) { LoseGround(trip, "the window she leapt to went away"); return; }
        trip.LastTo = to;
        float u = Mathf.Clamp01(t / trip.Duration);
        MoveRootTo(ArcAt(trip, to, u));
        if (u > 0.85f) MeasureSeatRise(unit);
        if (u >= 1f) LandInSeat(trip);
    }

    static Vector2 ArcAt(Trip trip, Vector2 to, float u) => new Vector2(Mathf.Lerp(trip.Root0.x, to.x, u),
        Mathf.Lerp(trip.Root0.y, to.y, u) - trip.Arc * 4f * u * (1f - u));

    /// <summary>In the air: where she lands was moved too far from where it was when she took off to still get there.</summary>
    bool OutOfReach(Trip trip, Vector2 to) =>
        SaveLoadHandler.Instance.data.windowFalling && Vector2.Distance(to, trip.FirstTo) > Mathf.Max(250f, 1.3f * PushUnitPx());

    /// <summary>Settings > Animations: the leap, up from where she stands and back.</summary>
    public bool PreviewLeap()
    {
        if (!HasLeap || !CanPreviewStanding) return false;
        _preview = StartCoroutine(LeapPreview());
        return true;
    }

    System.Collections.IEnumerator LeapPreview()
    {
        animator.SetFloat(jumpAirSpeedParam, 1f);
        animator.CrossFadeInFixedTime(hopStates[1], 0.15f, 0, 0f);
        bool held = false;
        for (float t = 0f; t < LeapLand && !(held = controller.isDragging) && _trip == null; t += Time.unscaledDeltaTime) yield return null;
        if (!held && _trip == null) animator.CrossFadeInFixedTime(idleState, 0.25f);
        _preview = null;
    }
}
