using System.Linq;
using APIs.Wayland;
using UnityEngine;

/// <summary>
/// Where she starts: standing on the bottom of the screen the app opens on, in the middle of it. She is put there before
/// she is first shown, once per start of the app (not for another model picked later).
/// </summary>
public partial class AvatarWindowHandler
{
    static bool _spawned;
    static bool _spawnSettle; // placed: once she stands (after the intro), her soles go exactly onto the bottom

    void UpdateSpawn()
    {
        if (_spawnSettle)
        {
            if (controller.isDragging || _trip != null || snappedHWND != System.IntPtr.Zero) _spawnSettle = false;
            else if (animator.GetCurrentAnimatorStateInfo(0).IsName("Idle") && !animator.IsInTransition(0))
            {
                _spawnSettle = false;
                _onBottom = true;
                FindEdgeToStandOn();
            }
        }
        if (_spawned) return;
        var wm = WindowManager.Instance;
        var host = WaylandLayerHost.Active ? WaylandLayerHost.Instance : null;
        // (native Wayland: not before it is known which monitor she starts on)
        if (host != null && !host.PositionKnown) return;
        if (controller.isDragging)
        {
            _spawned = true;
            host?.PlacementDone();
            return;
        }
        var monitors = wm.GetAllMonitors().Values.ToList();
        if (monitors.Count == 0 || !wm.GetWindowRect(unityHWND, out RectInt win) || win.width <= 0 ||
            !ComputeDesktopFromWorld(animator.transform.position, out float x, out float ground)) return;
        // (her soles are a little below her model's ground)
        if (LowestContactDesktopY(new[] { SeatContact.Feet }, out float soleY) && Mathf.Abs(soleY - ground) < 40f) ground = soleY;
        var monitor = NearestMonitor(monitors, win.center.x, win.center.y);
        wm.SetWindowPosition(win.position + Vector2Int.RoundToInt(new Vector2(monitor.center.x - x, monitor.yMax - ground)));
        _spawned = _spawnSettle = true;
        host?.PlacementDone();
        SitDebug($"starts at the bottom of {monitor}", false);
    }
}
