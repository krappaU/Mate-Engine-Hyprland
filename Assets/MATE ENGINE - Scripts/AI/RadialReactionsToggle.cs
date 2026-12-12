using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// A radial menu item that pauses and resumes the reactions (Settings > Event based messages): a quick way to stop
/// the chatter, and the Ollama requests that come with it. Added next to Chat at runtime (RadialMenuItems).
/// </summary>
public class RadialReactionsToggle : MonoBehaviour
{
    static Sprite onIcon, offIcon;
    Xamin.Button button;

    static bool On => SaveLoadHandler.Instance == null || SaveLoadHandler.Instance.data.enableRandomMessages;

    void Awake()
    {
        if (onIcon == null) onIcon = Resources.Load<Sprite>("RadialIcons/reactions_on");
        if (offIcon == null) offIcon = Resources.Load<Sprite>("RadialIcons/reactions_off");
        button = GetComponent<Xamin.Button>();
        // (a copy of the Chat item: not its action)
        button.action = new UnityEvent();
        button.action.AddListener(Toggle);
        ShowState();
    }

    void OnEnable() => ShowState();

    void Toggle()
    {
        if (SaveLoadHandler.Instance == null) return;
        bool on = !On;
        SaveLoadHandler.Instance.data.enableRandomMessages = on;
        SaveLoadHandler.Instance.SaveToDisk();
        // the checkbox in the settings
        var toggles = FindFirstObjectByType<SettingsHandlerToggles>(FindObjectsInactive.Include);
        if (toggles != null && toggles.enableRandomMessagesToggle != null) toggles.enableRandomMessagesToggle.SetIsOnWithoutNotify(on);
        Debug.Log($"[Reactions] {(on ? "resumed" : "paused")} from the radial menu");
        ShowState();
    }

    void ShowState()
    {
        if (button == null) return;
        var icon = On ? onIcon : offIcon;
        if (icon != null)
        {
            button.image = icon;
            var image = GetComponent<Image>();
            if (image != null) image.sprite = icon;
        }
    }
}
