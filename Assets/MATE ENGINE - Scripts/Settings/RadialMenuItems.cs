using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// Items added to the radial menu at runtime, after Chat: copies of the Chat item, each with a component that does
/// what it is for (the menu copies its items each time it opens, and each copy wires itself up in its Awake).
/// </summary>
public static class RadialMenuItems
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        // (the food menu is a radial menu too: the main one has Chat)
        var selector = Resources.FindObjectsOfTypeAll<Xamin.CircleSelector>()
            .FirstOrDefault(s => s.gameObject.scene.IsValid() && s.Buttons.Any(b => b != null && b.name == "Chat"));
        var chat = selector != null ? selector.Buttons.First(b => b != null && b.name == "Chat") : null;
        if (chat == null)
        {
            Debug.LogWarning("[RadialMenuItems] radial menu not as expected; no items added");
            return;
        }
        var after = Add(selector, chat, chat, "Reactions", "reactions", typeof(RadialReactionsToggle));
        after = Add(selector, chat, after, "Move On Her Own", "automove", typeof(RadialAutoMoveToggle));
        // only while she sits
        Add(selector, chat, after, "Sit Pose", "sitpose", typeof(RadialSitPoseButton), "isWindowSit");

        // she gets up from her seat or her bed for a dance (AvatarWindowHandler.ReadyToDance)
        var dances = selector.Buttons.FirstOrDefault(b => b != null && b.name == "Dances")?.GetComponent<Xamin.Button>();
        if (dances == null) return;
        dances.hideIfAnimatorBool = dances.hideIfAnimatorBool.Where(b => b != "isSitting").ToArray();
        dances.hideIfStateName = dances.hideIfStateName.Where(b => b != "Sitting" && b != "WindowSit").ToArray();
    }

    static GameObject Add(Xamin.CircleSelector selector, GameObject chat, GameObject after, string name, string id,
        Type component, params string[] showOnlyIfBool)
    {
        var item = UnityEngine.Object.Instantiate(chat, chat.transform.parent, false);
        item.name = name;
        var b = item.GetComponent<Xamin.Button>();
        b.id = id;
        b.hideIfAnimatorBool = new string[0];
        b.hideIfStateName = new string[0];
        b.showOnlyIfAnimatorBool = showOnlyIfBool;
        b.showOnlyIfStateName = new string[0];
        item.AddComponent(component);
        selector.Buttons.Insert(selector.Buttons.IndexOf(after) + 1, item);
        return item;
    }

    /// <summary>The item's action is <paramref name="onClick"/> (not the Chat item's it was copied from).</summary>
    public static Xamin.Button SetAction(Component item, UnityAction onClick)
    {
        var button = item.GetComponent<Xamin.Button>();
        button.action = new UnityEvent();
        button.action.AddListener(onClick);
        return button;
    }

    public static void SetIcon(Component item, Sprite icon)
    {
        if (icon == null) return;
        item.GetComponent<Xamin.Button>().image = icon;
        var image = item.GetComponent<Image>();
        if (image != null) image.sprite = icon;
    }
}
