using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// Moving by herself ("Move on her own", AvatarAutoMove): she floats in the pose she has when carried to another
/// window's top edge, a bar or the screen's bottom edge and sits down there, or to the bottom of a monitor and stands.
/// Targets are what can be seen: windows on the workspaces shown (the window list has only those), at a spot of their
/// top edge no other window covers, never maximized or fullscreen ones, with room above the edge for her.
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
        public int Phase;       // 0 getting into the carried pose, 1 floating, 2 standing: feet onto the bottom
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

    /// <summary>When she last arrived somewhere by herself (unscaled time).</summary>
    public static float ArrivedAt { get; private set; } = -100f;

    const float LiftSeconds = 0.35f;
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
            float x = m.x + m.width * UnityEngine.Random.Range(0.15f, 0.85f);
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

    /// <summary>Starts floating to <paramref name="target"/> (getting up first if she sits). False when she can't now.</summary>
    public bool StartTrip(MoveTarget target)
    {
        if (_trip != null || Traveling || animator == null || controller == null || controller.isDragging) return false;
        float hipHeight = StandingHipHeightPx();
        if (target.Stands && hipHeight <= 0f) return false;
        if (snappedHWND != IntPtr.Zero) ClearSnapAndHide();
        _poseSwitch = null;
        _poseBlendStart = -1f;
        _trip = new Trip { Target = target, PhaseStart = Time.unscaledTime, HipHeight = hipHeight };
        _traveler = this;
        // the pose she has when carried
        animator.SetBool(isDraggingParam, true);
        WindowManager.Instance.SetMovedByCode(true);
        SitDebug($"floats to {target.Name} at {target.Spot.x:F0},{target.Spot.y:F0}", false);
        return true;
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
        // (not grabbed: out of the carried pose)
        if (animator != null && controller != null && !controller.isDragging) animator.SetBool(isDraggingParam, false);
        _trip = null;
        if (_traveler == this) _traveler = null;
        WindowManager.Instance?.SetMovedByCode(false);
        if (arrived) ArrivedAt = Time.unscaledTime;
    }
}
