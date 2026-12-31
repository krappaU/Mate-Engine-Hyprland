using System;
using System.Linq;
using UnityEngine;

/// <summary>
/// Standing on an edge: put down standing (not sitting) with her soles near a window's top edge or the bottom of a
/// monitor, she steps onto it once she stands (the window moves to put her soles on the edge, like sitting down puts
/// her seat on it). On a window she stays on it when it moves, as long as it shows, and it is the surface she walks
/// along or jumps from by herself, like the bottom of a monitor.
/// </summary>
public partial class AvatarWindowHandler
{
    sealed class Stand
    {
        public IntPtr Window;       // zero: the bottom of a monitor
        public float Shift;         // stepping onto it: how far the window goes in all (px, + down)
        public float Pos, Vel;      // how far it has gone so far (smoothed), and how fast
        public int Applied;         // how far it was moved (whole px)
        public float Since;         // when she started stepping onto it (unscaled time)
        public bool Settled;
        public Vector2Int Last;     // on a window: where it was when she last followed it
        public string Name;         // for logs
    }

    Stand _stand;
    float _droppedAt = -1f;         // when she was put down (unscaled time), until she has looked for an edge
    bool _standWasDragging;
    // after the drop: she looks for an edge once she stands, or gives up after this long
    const float StandLookSeconds = 1.5f;

    AvatarBigScreenHandler _bigScreen;
    AvatarBigScreenHandler BigScreen => _bigScreen != null ? _bigScreen : _bigScreen = GetComponent<AvatarBigScreenHandler>();

    /// <summary>How near (px) her soles must be to an edge for her to step onto it.</summary>
    static float StandReach(float hipHeight) => Mathf.Clamp(hipHeight * 0.3f, 24f, 90f);

    /// <summary>She stands on a window's top edge (out of any transition): it is the surface she is on.</summary>
    bool StandsOnWindow(out IntPtr window)
    {
        window = IntPtr.Zero;
        if (_stand == null || !_stand.Settled || _stand.Window == IntPtr.Zero || _trip != null || snappedHWND != IntPtr.Zero ||
            controller == null || controller.isDragging || animator == null) return false;
        if (!animator.GetCurrentAnimatorStateInfo(0).IsName("Idle") || animator.IsInTransition(0)) return false;
        window = _stand.Window;
        return true;
    }

    /// <summary>She stands on the bottom of a monitor or on a window's top edge.</summary>
    public bool StandsOnSomething => StandsOnBottom(out _) || StandsOnWindow(out _);

    void UpdateStand()
    {
        bool dragging = controller.isDragging;
        if (dragging != _standWasDragging)
        {
            _standWasDragging = dragging;
            if (dragging) StopStanding("picked up");
            else _droppedAt = Time.unscaledTime;
        }
        // carried, on her way somewhere, or sitting: no edge to stand on
        if (dragging || _trip != null || snappedHWND != IntPtr.Zero)
        {
            if (_stand != null) StopStanding(_trip != null ? "goes somewhere" : "sits");
            _droppedAt = -1f;
            return;
        }
        if (_droppedAt >= 0f)
        {
            float since = Time.unscaledTime - _droppedAt;
            if (since > StandLookSeconds) _droppedAt = -1f;
            // standing, out of the carried pose
            else if (since >= SettleStandSeconds && animator.GetCurrentAnimatorStateInfo(0).IsName("Idle") && !animator.IsInTransition(0))
            {
                _droppedAt = -1f;
                FindEdgeToStandOn();
            }
        }
        // (big screen mode has the window elsewhere, and puts it back: she catches up with the edge then)
        if (_stand == null || (BigScreen != null && BigScreen.IsBigScreenActive)) return;
        if (!_stand.Settled) StepOntoEdge();
        else if (_stand.Window != IntPtr.Zero) FollowStoodOn();
    }

    /// <summary>
    /// She gets up from her seat and stands on it (the radial menu's button): her soles go onto the edge she sat on, and
    /// she stays on it like when put down there. False when she doesn't sit, or can't now.
    /// </summary>
    public bool StandUp()
    {
        if (_trip != null || Traveling || _preview != null || !IsSitting || !CurrentSurface(out IntPtr surface, out RectInt monitor)) return false;
        ClearSnapAndHide();
        _poseSwitch = null;
        _poseBlendStart = -1f;
        _trip = new Trip { UpOnly = true, Phase = 20, PhaseStart = Time.unscaledTime, Surface = surface, SurfaceMonitor = monitor };
        _traveler = this;
        WindowManager.Instance.SetMovedByCode(true);
        SitDebug("gets up to stand where she sat", false);
        return true;
    }

    /// <summary>She got up: the trip ends, and on a window she stays on it (a monitor's bottom needs no following).</summary>
    void StayStanding(Trip trip)
    {
        EndTrip(false);
        if (trip.Surface != IntPtr.Zero && WindowManager.Instance.GetWindowRect(trip.Surface, out RectInt r))
            _stand = new Stand { Window = trip.Surface, Settled = true, Last = r.position, Name = WindowManager.Instance.GetClassName(trip.Surface) };
        SitDebug($"stands on {(_stand != null ? _stand.Name : "the bottom of a monitor")}", false);
    }

    void StopStanding(string why)
    {
        if (_stand == null) return;
        if (!_stand.Settled) WindowManager.Instance.SetMovedByCode(false);
        if (_stand.Settled) SitDebug($"no longer stands on {_stand.Name} ({why})", false);
        _stand = null;
    }

    /// <summary>The nearest edge to her soles within reach: a monitor's bottom, or a window's top edge she fits on.</summary>
    void FindEdgeToStandOn()
    {
        var wm = WindowManager.Instance;
        if (IsSitBlocked() || !ComputeZoneDesktop(out float hx, out _) ||
            !LowestContactDesktopY(new[] { SeatContact.Feet }, out float soleY) || FindEdge(hx, soleY) is not { } found) return;
        found.Since = Time.unscaledTime;
        _stand = found;
        if (found.Window != IntPtr.Zero && wm.GetWindowRect(found.Window, out RectInt r)) found.Last = r.position;
        wm.SetMovedByCode(true);
        SitDebug($"steps onto {found.Name} ({found.Shift:+0;-0} px)", false);
    }

    /// <summary>The nearest edge to soles at <paramref name="soleY"/> that she can step onto (null: none within reach).</summary>
    Stand FindEdge(float hx, float soleY)
    {
        var wm = WindowManager.Instance;
        float hip = StandingHipHeightPx();
        float best = StandReach(hip);
        Stand found = null;
        var monitors = wm.GetAllMonitors().Values.ToList();
        foreach (var m in monitors)
        {
            float d = Mathf.Abs(m.yMax - soleY);
            if (hx < m.x || hx >= m.xMax || d >= best) continue;
            best = d;
            found = new Stand { Shift = m.yMax - soleY, Name = "the bottom of a monitor" };
        }
        if (SaveLoadHandler.Instance.data.enableWindowSitting)
        {
            foreach (var w in cachedWindows)
            {
                if (w.hwnd == unityHWND || IsSameProcessWindow(w.hwnd)) continue;
                int top = w.rect.Top;
                float d = Mathf.Abs(top - soleY);
                if (d >= best || hx < w.rect.Left || hx > w.rect.Right) continue;
                // (a screen edge is the bottom of its monitor, above)
                string cls = wm.GetClassName(w.hwnd);
                if (cls == "hyprland.imaginary" || wm.IsWindowMaximized(w.hwnd) || wm.IsWindowFullscreen(w.hwnd)) continue;
                // room for her above the edge, and nothing on top of it where she stands
                var mon = MonitorAt(monitors, hx, top - 1);
                if (mon == null || top - mon.Value.y < hip) continue;
                int x = Mathf.RoundToInt(hx);
                if (IsOccludedByHigherWindowsAtPoint(w.hwnd, x, top) || IsOccludedByHigherWindowsAtPoint(w.hwnd, x, top - 4)) continue;
                best = d;
                found = new Stand { Window = w.hwnd, Shift = top - soleY, Name = w.isTaskbar ? "a bar" : cls };
            }
        }
        return found;
    }

    /// <summary>The window moves until her soles are on the edge.</summary>
    void StepOntoEdge()
    {
        var wm = WindowManager.Instance;
        var s = _stand;
        // (a window she steps onto may move meanwhile: so does she)
        if (s.Window != IntPtr.Zero && wm.GetWindowRect(s.Window, out RectInt target))
        {
            s.Shift += target.y - s.Last.y;
            s.Last = target.position;
        }
        s.Pos = Mathf.SmoothDamp(s.Pos, s.Shift, ref s.Vel, 0.1f, 3000f, Time.unscaledDeltaTime);
        if (Mathf.Abs(s.Shift - s.Pos) < 0.5f || Time.unscaledTime - s.Since > 1f) s.Pos = s.Shift;
        int dy = Mathf.RoundToInt(s.Pos) - s.Applied;
        if (dy != 0 && wm.GetWindowRect(unityHWND, out RectInt me))
        {
            wm.SetWindowPosition(new Vector2Int(me.x, me.y + dy));
            s.Applied += dy;
        }
        if (s.Pos != s.Shift || s.Applied != Mathf.RoundToInt(s.Shift)) return;
        s.Settled = true;
        wm.SetMovedByCode(false);
        SitDebug($"stands on {s.Name}", false);
        // (on the bottom of a monitor there is nothing to follow; StandsOnBottom sees her there)
        if (s.Window == IntPtr.Zero) _stand = null;
    }

    /// <summary>On a window: she goes where it goes, and falls once it is gone or she is off its edge.</summary>
    void FollowStoodOn()
    {
        var wm = WindowManager.Instance;
        var s = _stand;
        bool shows = cachedWindows.Any(w => w.hwnd == s.Window) && !wm.IsWindowMaximized(s.Window) &&
                     !wm.IsWindowFullscreen(s.Window) && wm.IsWindowVisible(s.Window);
        if (!shows || !wm.GetWindowRect(s.Window, out RectInt r))
        {
            StopStanding("the window is gone");
            BeginFall("what she stood on is gone");
            return;
        }
        if (r.position != s.Last)
        {
            if (wm.GetWindowRect(unityHWND, out RectInt me))
                wm.SetWindowPosition(new Vector2Int(me.x + r.x - s.Last.x, me.y + r.y - s.Last.y));
            s.Last = r.position;
            return;
        }
        // (the window got narrower under her; checked when it stays put, once she is where it took her)
        if (ComputeZoneDesktop(out float hx, out _) && (hx < r.x || hx > r.xMax))
        {
            StopStanding("off its edge");
            BeginFall("the window got narrower");
        }
    }
}
