using UnityEngine;

/// <summary>
/// A radial menu item (RadialMenuItems), shown while she sits, or hangs and could hang another way: switches to her next
/// pose there.
/// </summary>
public class RadialSitPoseButton : MonoBehaviour, Xamin.IButtonCondition
{
    static Sprite icon;

    public bool Shown
    {
        get
        {
            var handler = AvatarWindowHandler.Active;
            return handler != null && (handler.IsSitting || handler.CanSwitchHangPose);
        }
    }

    void Awake()
    {
        if (icon == null) icon = Resources.Load<Sprite>("RadialIcons/sit_pose");
        RadialMenuItems.SetAction(this, () =>
        {
            var handler = AvatarWindowHandler.Active;
            if (handler == null || !handler.SwitchSitPose(random: false) && !handler.SwitchHangPose())
                Debug.Log("[SitPose] she neither sits nor hangs, or is changing pose already");
        });
        RadialMenuItems.SetIcon(this, icon);
    }
}
