using UnityEngine;

/// <summary>A radial menu item, shown while she sits (RadialMenuItems): switches to her next sit pose.</summary>
public class RadialSitPoseButton : MonoBehaviour
{
    static Sprite icon;

    void Awake()
    {
        if (icon == null) icon = Resources.Load<Sprite>("RadialIcons/sit_pose");
        RadialMenuItems.SetAction(this, () =>
        {
            var handler = AvatarWindowHandler.Active;
            if (handler == null || !handler.SwitchSitPose(random: false)) Debug.Log("[SitPose] she doesn't sit, or is changing pose already");
        });
        RadialMenuItems.SetIcon(this, icon);
    }
}
