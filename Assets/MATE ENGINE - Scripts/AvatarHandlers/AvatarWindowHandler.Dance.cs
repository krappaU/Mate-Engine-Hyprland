using UnityEngine;

/// <summary>Getting ready for a dance of the dance player: it starts from standing, not from her seat, a bar or her bed.</summary>
public partial class AvatarWindowHandler
{
    /// <summary>
    /// She stands, a dance can start; when not, she gets up from what she is on (asked again every frame meanwhile).
    /// <paramref name="now"/>: it took too long, she stops what she does.
    /// </summary>
    public bool ReadyToDance(bool now)
    {
        if (!isActiveAndEnabled || animator == null || controller == null || BigScreen != null && BigScreen.IsBigScreenActive) return true;
        if (now)
        {
            if (_trip != null) EndTrip(false);
            return true;
        }
        if (controller.isDragging || _trip != null) return false;
        if (OnBed)
        {
            LeaveBed();
            return false;
        }
        if (_hanging != null)
        {
            SitDebug("lets go of the bar for a dance", false);
            var was = _hanging;
            _hanging = null;
            if (BeginFall("a dance starts")) return false;
            animator.CrossFadeInFixedTime(idleState, 0.3f);
            if (was.Upside) ComeDownFrom(was.Bar);
            return false;
        }
        if (IsSitting)
        {
            if (!StandUp()) ForceExitWindowSitting();
            return false;
        }
        return true;
    }
}
