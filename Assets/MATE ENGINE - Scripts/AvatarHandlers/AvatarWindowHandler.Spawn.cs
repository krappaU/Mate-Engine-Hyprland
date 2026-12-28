using System.Linq;
using APIs.Wayland;
using UnityEngine;

/// <summary>
/// Where she starts: standing on the bottom of the screen the app opens on, by one of its sides. A side with no monitor
/// beyond it comes first; with both (a single monitor) or neither (one in the middle) it is either, by chance. She is put
/// there before she is first shown, once per start of the app (not for another model picked later).
/// </summary>
public partial class AvatarWindowHandler
{
    static bool _spawned;
    static bool _spawnSettle; // placed: once she stands (after the intro), her soles go exactly onto the bottom
    // from the side to her middle: at least this (px; the radial menu fits on the screen)
    const float SpawnInset = 200f;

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
        // (any monitor along that side counts, also a lower or shorter one)
        bool DeadEnd(bool atLeft) => !monitors.Any(m => !m.Equals(monitor) && m.y < monitor.yMax && m.yMax > monitor.y &&
            Mathf.Abs(atLeft ? m.xMax - monitor.x : m.x - monitor.xMax) <= 2);
        bool leftEnd = DeadEnd(true), rightEnd = DeadEnd(false);
        bool left = leftEnd != rightEnd ? leftEnd : Random.value < 0.5f;
        float inset = SpawnInset;
        if (boneHips != null && boneHead != null)
            inset = Mathf.Max(inset, Vector3.Distance(boneHips.position, boneHead.position) * PxPerWorldUnit());
        inset = Mathf.Min(inset, monitor.width / 2f);
        float toX = left ? monitor.x + inset : monitor.xMax - inset;
        wm.SetWindowPosition(win.position + Vector2Int.RoundToInt(new Vector2(toX - x, monitor.yMax - ground)));
        _spawned = _spawnSettle = true;
        host?.PlacementDone();
        SitDebug($"starts by the {(left ? "left" : "right")} side of {monitor} (no monitor beyond: left {leftEnd}, right {rightEnd})", false);
    }
}
