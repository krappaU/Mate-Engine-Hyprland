using UnityEngine;

/// <summary>A radial menu item (RadialMenuItems) that turns "Move on her own" (AvatarAutoMove) on and off.</summary>
public class RadialAutoMoveToggle : MonoBehaviour
{
    static Sprite onIcon, offIcon;

    void Awake()
    {
        if (onIcon == null) onIcon = Resources.Load<Sprite>("RadialIcons/automove_on");
        if (offIcon == null) offIcon = Resources.Load<Sprite>("RadialIcons/automove_off");
        RadialMenuItems.SetAction(this, Toggle);
        ShowState();
    }

    void OnEnable() => ShowState();

    void Toggle()
    {
        if (SaveLoadHandler.Instance == null) return;
        bool on = !AvatarAutoMove.Enabled;
        SaveLoadHandler.Instance.data.enableAutoMove = on;
        SaveLoadHandler.Instance.SaveToDisk();
        // the checkbox in the settings
        if (SettingsMenuTidy.AutoMoveToggle != null) SettingsMenuTidy.AutoMoveToggle.SetIsOnWithoutNotify(on);
        Debug.Log($"[AutoMove] {(on ? "on" : "off")} from the radial menu");
        ShowState();
    }

    void ShowState() => RadialMenuItems.SetIcon(this, AvatarAutoMove.Enabled ? onIcon : offIcon);
}
