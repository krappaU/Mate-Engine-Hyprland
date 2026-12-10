using System.Linq;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// A radial menu item that pauses and resumes the reactions (Settings > Event based messages): a quick way to stop
/// the chatter, and the Ollama requests that come with it. Added next to Chat at runtime; the menu copies its items
/// each time it opens, and each copy wires itself up here.
/// </summary>
public class RadialReactionsToggle : MonoBehaviour
{
    static Sprite onIcon, offIcon;
    Xamin.Button button;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        // (the food menu is a radial menu too: the main one has Chat)
        var selector = Resources.FindObjectsOfTypeAll<Xamin.CircleSelector>()
            .FirstOrDefault(s => s.gameObject.scene.IsValid() && s.Buttons.Any(b => b != null && b.name == "Chat"));
        var chat = selector != null ? selector.Buttons.First(b => b != null && b.name == "Chat") : null;
        if (chat == null)
        {
            Debug.LogWarning("[RadialReactionsToggle] radial menu not as expected; no reactions item");
            return;
        }
        var item = Instantiate(chat, chat.transform.parent, false);
        item.name = "Reactions";
        var b = item.GetComponent<Xamin.Button>();
        b.id = "reactions";
        b.hideIfAnimatorBool = new string[0];
        b.hideIfStateName = new string[0];
        b.showOnlyIfAnimatorBool = new string[0];
        b.showOnlyIfStateName = new string[0];
        item.AddComponent<RadialReactionsToggle>();
        selector.Buttons.Insert(selector.Buttons.IndexOf(chat) + 1, item);
    }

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
