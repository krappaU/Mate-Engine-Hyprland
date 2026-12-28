using System.Collections.Generic;
using System.Linq;
using APIs.Wayland;
using UnityEngine;

/// <summary>
/// Her bed: the giant macaron (the Sitting state, isSitting; AvatarBubbleHandler shows it). By herself ("Move on her
/// own") she lies down on it where she is, then it floats slowly with her to a random place on a monitor, all of it on
/// the screen; later it takes her somewhere else, or she gets off it and goes on. Turned on in the radial menu while
/// she hangs from a bar, hides at a side edge or is on her way somewhere, she lets go or stops, and lies down on it too
/// (the states for those have no way to Sitting of their own, or she would be cut off).
/// </summary>
public partial class AvatarWindowHandler
{
    static readonly int bedState = Animator.StringToHash("Base Layer.Sitting");
    static readonly int isSittingParam = Animator.StringToHash("isSitting");
    // lying down: the pose blends in this long, then it takes a moment to settle
    const float LieDownSeconds = 0.45f, LieDownRestSeconds = 0.35f;
    // the bed floats this many times slower than she jumps as far
    const float BedSlowness = 2.5f;
    // from the screen's edges: px, and the part of its height that it bobs up and down (measured at any point of that)
    const float BedMargin = 12f, BedBob = 0.07f;

    AvatarBubbleHandler _bed;
    AvatarBubbleHandler Bed => _bed != null ? _bed
        : _bed = AvatarBubbleHandler.ActiveHandlers.FirstOrDefault(b => b != null && b.attachTarget != null && b.Animator == animator);

    /// <summary>She lies on her bed.</summary>
    public bool OnBed => animator != null && Bed != null && animator.GetBool(isSittingParam);

    /// <summary>The bed is floating somewhere with her (slowly).</summary>
    public static bool BedFloating => Traveling && _traveler._trip.Phase == 61;

    /// <summary>A place for the bed on each allowed monitor (anywhere: where exactly is settled once she lies on it).</summary>
    void AddBedTargets(List<MoveTarget> targets, List<RectInt> monitors, System.Func<RectInt, bool> allowed)
    {
        if (Bed == null || !SaveLoadHandler.Instance.data.autoMoveBed || !animator.HasState(0, bedState)) return;
        foreach (var m in monitors)
        {
            if (!allowed(m)) continue;
            float u = Random.value, v = Random.value;
            targets.Add(new MoveTarget
            {
                Bed = true, Monitor = m, Fraction = u, FractionY = v, Name = "bed",
                Spot = new Vector2(m.x + m.width * u, m.y + m.height * v),
            });
        }
    }

    /// <summary>
    /// The bed is being turned on in the menu: while she hangs, hides or is on her way, she lies down on it here (moving only as
    /// far as it takes to be on the screen). False: nothing to do for that, the animator gets her there.
    /// </summary>
    public bool LieDownHere()
    {
        if (Bed == null || controller == null || controller.isDragging || !animator.HasState(0, bedState)) return false;
        bool hides = Hide is { Peeking: true } or { ComingOut: true };
        if (_trip == null && !IsHanging && !hides) return false;
        if (!ComputeZoneDesktop(out float hx, out float hy)) return false;
        var monitors = WindowManager.Instance.GetAllMonitors().Values.ToList();
        if (monitors.Count == 0) return false;
        var target = new MoveTarget { Bed = true, Here = true, Monitor = NearestMonitor(monitors, hx, hy), Name = "bed", Spot = new Vector2(hx, hy) };
        if (_trip != null) EndTrip(false);
        if (hides) Hide.LetGo();
        return StartTrip(target);
    }

    /// <summary>Her bed goes away: she falls from where it was (falling turned off: she stands there).</summary>
    public void LeaveBed()
    {
        if (!OnBed) return;
        SitDebug("gets off the bed", false);
        animator.SetBool(isSittingParam, false);
        // (while it floats with her: UpdateBedTrip notices)
        if (_trip == null) BeginFall("her bed is gone");
    }

    /// <summary>A trip on the bed starts: she lies down on it, from whatever she does (phase 60).</summary>
    void BeginBed(Trip trip)
    {
        trip.Phase = 60;
        trip.PhaseStart = Time.unscaledTime;
        if (OnBed && animator.GetCurrentAnimatorStateInfo(0).IsName("Sitting"))
        {
            // (on it already: it leaves right away)
            trip.PhaseStart -= LieDownSeconds + LieDownRestSeconds;
            return;
        }
        SitDebug("lies down on the bed", false);
        _hanging = null;
        animator.SetBool(isDraggingParam, false);
        animator.SetBool(isSittingParam, true);
        animator.CrossFadeInFixedTime(bedState, LieDownSeconds);
    }

    /// <summary>Phases 60 (lying down, where she is) and 61 (floating there).</summary>
    void UpdateBedTrip(Trip trip, float t)
    {
        // (turned off in the menu meanwhile)
        if (!OnBed || !WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r))
        {
            bool gone = !OnBed;
            EndTrip(false);
            if (gone) BeginFall("her bed is gone");
            return;
        }
        if (trip.Phase == 60)
        {
            if (t < LieDownSeconds + LieDownRestSeconds || animator.IsInTransition(0) && t < 2f) return;
            var to = BedDestination(trip.Target, r);
            float dist = Vector2.Distance(r.position, to);
            if (dist < 1f)
            {
                EndTrip(true);
                return;
            }
            trip.Window0 = r.position;
            trip.From = to; // (where the window goes)
            trip.Duration = BedSlowness * (0.35f + dist / 2200f);
            trip.Phase = 61;
            trip.PhaseStart = Time.unscaledTime;
            SitDebug($"the bed floats {dist:F0} px in {trip.Duration:F1} s", false);
            return;
        }
        float u = Mathf.Clamp01(t / trip.Duration);
        var at = Vector2Int.RoundToInt(Vector2.Lerp(trip.Window0, trip.From, u * u * (3f - 2f * u)));
        if (at != r.position) WindowManager.Instance.SetWindowPosition(at);
        if (u < 1f) return;
        SitDebug($"lies on the bed at {BedArea(new RectInt(at, r.size))}", false);
        EndTrip(true);
    }

    /// <summary>Where the window goes so that all of the bed, with her on it, is on the target's monitor.</summary>
    Vector2 BedDestination(MoveTarget target, RectInt window)
    {
        var area = BedArea(window);
        var m = target.Monitor;
        // (under a bar along the top, not over it)
        float top = m.y;
        foreach (var bar in WindowManager.Instance.GetTopBars())
            if (bar.center.x >= m.x && bar.center.x < m.xMax && bar.y >= m.y && bar.yMax < m.center.y) top = Mathf.Max(top, bar.yMax);
        float minX = m.x + BedMargin, maxX = m.xMax - BedMargin - area.width;
        float bob = area.height * BedBob;
        float minY = top + BedMargin + bob, maxY = m.yMax - BedMargin - bob - area.height;
        float Within(float v, float min, float max) => max < min ? (min + max) / 2f : Mathf.Clamp(v, min, max);
        float x = area.x, y = area.y;
        if (!target.Here)
        {
            x = Mathf.Lerp(minX, maxX, target.Fraction);
            y = Mathf.Lerp(minY, maxY, target.FractionY);
            // (somewhere else than here)
            for (int i = 0; i < 8 && Vector2.Distance(new Vector2(x, y), area.position) < m.width * 0.15f; i++)
            {
                x = Mathf.Lerp(minX, maxX, Random.value);
                y = Mathf.Lerp(minY, maxY, Random.value);
            }
        }
        return window.position + new Vector2(Within(x, minX, maxX), Within(y, minY, maxY)) - area.position;
    }

    /// <summary>
    /// What shows of the bed and her (desktop px): what was drawn in the window (native Wayland), and in any case the
    /// macaron and her bones, with room for her head and hands.
    /// </summary>
    Rect BedArea(RectInt window)
    {
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        void Add(Vector3 world, float room)
        {
            if (!ComputeDesktopFromWorld(world, out float x, out float y)) return;
            x0 = Mathf.Min(x0, x - room); x1 = Mathf.Max(x1, x + room);
            y0 = Mathf.Min(y0, y - room); y1 = Mathf.Max(y1, y + room);
        }
        foreach (var renderer in Bed.attachTarget.GetComponentsInChildren<Renderer>())
        {
            var b = renderer.bounds;
            for (int i = 0; i < 8; i++)
                Add(b.center + Vector3.Scale(b.extents, new Vector3((i & 1) * 2 - 1, (i >> 1 & 1) * 2 - 1, (i >> 2 & 1) * 2 - 1)), 0f);
        }
        float head = boneHead != null && boneHips != null ? Vector3.Distance(boneHead.position, boneHips.position) * PxPerWorldUnit() : 0f;
        for (var bone = HumanBodyBones.Hips; bone < HumanBodyBones.LastBone; bone++)
            if (animator.GetBoneTransform(bone) is { } tr) Add(tr.position, bone == HumanBodyBones.Head ? head * 0.6f : head * 0.1f);
        if (WaylandLayerHost.Active && WaylandLayerHost.Instance.Content is { width: > 0, height: > 0 } drawn)
        {
            x0 = Mathf.Min(x0, window.x + drawn.x); x1 = Mathf.Max(x1, window.x + drawn.xMax);
            y0 = Mathf.Min(y0, window.y + drawn.y); y1 = Mathf.Max(y1, window.y + drawn.yMax);
        }
        return x1 > x0 ? Rect.MinMaxRect(x0, y0, x1, y1) : new Rect(window.x, window.y, window.width, window.height);
    }
}
