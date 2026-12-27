using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// Following: a window the user drags past her while she stands on the bottom of a monitor. Now and then she runs after
/// it, and once it is held still for a moment she jumps from beside it onto its top edge, also before it is let go of. A drag is a
/// window that keeps its size and moves along with the pointer (no window system tells about other windows' drags).
/// Dropped right over her, it is for pushing (AvatarWindowHandler.Push.cs).
/// </summary>
public partial class AvatarWindowHandler
{
    sealed class Followed
    {
        public IntPtr Window;
        public RectInt Rect;
        public RectInt Monitor;
        public float MovedAt, Since;
        public string Name;
    }

    // how often she goes after one; MATEENGINE_FOLLOW=1: always
    static readonly bool ForceFollow = Environment.GetEnvironmentVariable("MATEENGINE_FOLLOW") == "1";
    const float FollowChance = 0.6f, FollowCooldownSeconds = 12f;
    const float FollowLookEvery = 0.05f, FollowStillSeconds = 0.6f, FollowGiveUpSeconds = 8f;
    // in her size: further than this from where she wants to be she goes after it (again); she runs when it is further than that
    const float FollowSlack = 0.7f, FollowRun = 1.3f;
    // she stops this far beside its nearer side, and lands this far in from it
    const float FollowBeside = 0.4f, FollowLandIn = 0.35f;

    Followed _follow;
    float _nextFollowLook, _nextFollowAt;
    Vector2Int _followPointer;
    float _followPointerMoved = -10f;
    // a drag she doesn't go after: until that window rests
    IntPtr _followNot;
    float _followNotMoved;
    readonly Dictionary<IntPtr, RectInt> _followSeen = new Dictionary<IntPtr, RectInt>(), _followSeenNow = new Dictionary<IntPtr, RectInt>();

    /// <summary>She goes after a window the user drags.</summary>
    public bool Following => _follow != null;

    void UpdateFollow()
    {
        var data = SaveLoadHandler.Instance.data;
        if (!data.windowFollowing || !data.enableWindowSitting || !HasWalk || !AnyWalkOn())
        {
            EndFollow("turned off");
            _followSeen.Clear();
            return;
        }
        float now = Time.unscaledTime;
        if (now >= _nextFollowLook)
        {
            _nextFollowLook = now + FollowLookEvery;
            LookForFollow(now);
            // (its place many times a second; pushing turns this off when it ends)
            if (_follow != null) WindowManager.Instance.WatchWindows(true);
        }
        var f = _follow;
        if (f == null) return;
        var wm = WindowManager.Instance;
        if (controller.isDragging || Pushing || snappedHWND != IntPtr.Zero || _stand != null || _trip != null && _trip.Chase != f.Window) { EndFollow("something else"); return; }
        if (!cachedWindows.Any(w => w.hwnd == f.Window)) { EndFollow("it is gone"); return; }
        if (now - f.MovedAt > FollowGiveUpSeconds || now - f.Since > 60f) { EndFollow("she gives up"); return; }
        if (_trip != null) return;
        if (!FollowSpot(f, out float x, out float to)) { EndFollow("it left her monitor"); return; }
        if (!CanLean(true, true) || !StandsOnBottom(out var monitor) || !monitor.Equals(f.Monitor)) return;
        float unit = PushUnitPx(), away = Mathf.Abs(to - x);
        if (away > FollowSlack * unit)
        {
            Chase(f, x, to, away > FollowRun * unit);
            return;
        }
        if (now - f.MovedAt < FollowStillSeconds) return;
        // beside it (or under it), and it is held still: up onto it
        EndFollow("it is still: she jumps onto it");
        float landIn = Mathf.Min(FollowLandIn * unit, f.Rect.width * 0.3f);
        // (on her monitor: the window may be mostly past its side)
        float least = Mathf.Max(f.Rect.x + landIn, monitor.x + 0.3f * unit), most = Mathf.Min(f.Rect.xMax - landIn, monitor.xMax - 0.3f * unit);
        var spot = Mathf.Clamp(x, least, most);
        if (least > most || wm.IsWindowMaximized(f.Window) || wm.IsWindowFullscreen(f.Window) || f.Rect.y - monitor.y < unit * 0.9f ||
            IsOccludedByHigherWindowsAtPoint(f.Window, Mathf.RoundToInt(spot), f.Rect.y) ||
            IsOccludedByHigherWindowsAtPoint(f.Window, Mathf.RoundToInt(spot), f.Rect.y - 4))
        {
            SitDebug("follow: no room for her on it", false);
            return;
        }
        StartTrip(new MoveTarget
        {
            Window = f.Window, Fraction = (spot - f.Rect.x) / Mathf.Max(1f, f.Rect.width), Spot = new Vector2(spot, f.Rect.y),
            Monitor = monitor, Name = f.Name, Leap = true,
        });
    }

    /// <summary>Notes which windows move with the pointer; one that passes her may be the one she goes after.</summary>
    void LookForFollow(float now)
    {
        var wm = WindowManager.Instance;
        var pointer = wm.GetMousePosition();
        if ((pointer - _followPointer).sqrMagnitude > 9) _followPointerMoved = now;
        _followPointer = pointer;
        _followSeenNow.Clear();
        foreach (var w in cachedWindows)
        {
            if (w.isTaskbar || !wm.GetFullWindowRect(w.hwnd, out RectInt r)) continue;
            _followSeenNow[w.hwnd] = r;
            if (!_followSeen.TryGetValue(w.hwnd, out var before) || before.size != r.size)
            {
                if (_follow != null && _follow.Window == w.hwnd && before.size != r.size) EndFollow("it changed its size");
                continue;
            }
            bool moved = before.position != r.position;
            if (_follow != null && _follow.Window == w.hwnd)
            {
                // (its top edge as she would sit on it: with its title bar)
                if (wm.GetWindowRect(w.hwnd, out RectInt edge)) _follow.Rect = edge;
                if (moved) _follow.MovedAt = now;
                continue;
            }
            if (!moved) continue;
            if (_followNot == w.hwnd && now - _followNotMoved < 1f) { _followNotMoved = now; continue; }
            // (its title bar is above it; the list and the pointer aren't of the same moment)
            var near = new RectInt(r.x - 80, r.y - 80, r.width + 160, r.height + 160);
            if (_follow == null && now >= _nextFollowAt && now - _followPointerMoved < 0.4f && near.Contains(pointer)) ConsiderFollow(w.hwnd, before, r, now);
        }
        _followSeen.Clear();
        foreach (var s in _followSeenNow) _followSeen[s.Key] = s.Value;
    }

    void ConsiderFollow(IntPtr window, RectInt before, RectInt r, float now)
    {
        if (!CanLean(true, true) || _lean != null || _squeeze != null || Gesturing || controller.Performing || MenuActions.IsAnyMenuOpen() || !SizeSettled ||
            !StandsOnBottom(out var monitor) || !ComputeZoneDesktop(out float x, out _)) return;
        // it goes past her: over her side of the screen on its way (fast, it isn't seen right over her)
        float left = Mathf.Min(before.x, r.x), right = Mathf.Max(before.xMax, r.xMax);
        if (x < left || x > right) return;
        if (!ForceFollow && UnityEngine.Random.value > FollowChance)
        {
            _followNot = window;
            _followNotMoved = now;
            return;
        }
        _follow = new Followed
        {
            Window = window, Rect = r, Monitor = monitor, MovedAt = now, Since = now, Name = WindowManager.Instance.GetClassName(window),
        };
        SitDebug($"follow: {_follow.Name} is dragged past her", false);
    }

    /// <summary>Where she is, and where she waits for the window: by its nearer side, or where she is under it (desktop x). False: the window isn't on her monitor.</summary>
    bool FollowSpot(Followed f, out float x, out float to)
    {
        to = 0f;
        if (!ComputeZoneDesktop(out x, out _)) return false;
        float unit = PushUnitPx();
        to = x < f.Rect.x ? f.Rect.x - FollowBeside * unit : x > f.Rect.xMax ? f.Rect.xMax + FollowBeside * unit : x;
        if (f.Rect.xMax < f.Monitor.x || f.Rect.x > f.Monitor.xMax) return false;
        to = Mathf.Clamp(to, f.Monitor.x + 0.5f * unit, f.Monitor.xMax - 0.5f * unit);
        return true;
    }

    void Chase(Followed f, float x, float to, bool run)
    {
        MeasureStandingSoles();
        _trip = new Trip
        {
            Walk = true, Chase = f.Window, SurfaceMonitor = f.Monitor, HipHeight = StandingHipHeightPx(), PhaseStart = Time.unscaledTime,
            Target = new MoveTarget { Monitor = f.Monitor, Spot = new Vector2(to, f.Monitor.yMax), Name = "beside " + f.Name },
            FixedGait = run && GaitClipsOn(Gait.Run).Count > 0 ? Gait.Run : Gait.Walk,
        };
        _traveler = this;
        WindowManager.Instance.SetMovedByCode(true);
        BeginWalk(_trip);
    }

    /// <summary>
    /// While she runs after a window: where she goes now. True: she has to turn around first (it went the other way).
    /// </summary>
    bool UpdateChase(Trip trip, RectInt me, float left)
    {
        // (it is gone, or not on this monitor any more: she stops)
        if (_follow == null || _follow.Window != trip.Chase || !FollowSpot(_follow, out float x, out float to))
        {
            trip.WalkToX = trip.WalkX;
            return false;
        }
        // (a little behind her: she stops, she doesn't jump back there)
        trip.WalkToX = (to - x) * trip.Dir > 0f ? me.x + (to - x) - left : trip.WalkX;
        trip.Target.Spot = new Vector2(to, trip.Target.Spot.y);
        if ((to - x) * trip.Dir > -FollowSlack * PushUnitPx()) return false;
        trip.Dir = -trip.Dir;
        trip.TurnFrom = animator.transform.rotation;
        // (the other way around; in the middle of a step her feet don't tell where her front is)
        trip.WalkRotation = Quaternion.AngleAxis(180f, Vector3.up) * trip.WalkRotation;
        trip.Phase = 10;
        trip.PhaseStart = Time.unscaledTime;
        return true;
    }

    void EndFollow(string why)
    {
        if (_follow == null) return;
        SitDebug($"follow: ends ({why})", false);
        // (not after the same drag again at once)
        _followNot = _follow.Window;
        _followNotMoved = Time.unscaledTime;
        _follow = null;
        _nextFollowAt = Time.unscaledTime + (ForceFollow ? 1f : FollowCooldownSeconds);
        if (_push == null) WindowManager.Instance?.WatchWindows(false);
    }
}
