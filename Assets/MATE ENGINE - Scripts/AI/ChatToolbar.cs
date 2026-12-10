using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// A row of small buttons under the chat input: Stop (while a reply is generated), Retry, Undo, Clear (click twice)
/// and help. Built at runtime by the chat components.
/// </summary>
public class ChatToolbar : MonoBehaviour
{
    IChatBackend chat;
    Button stopButton, retryButton, undoButton, clearButton;
    Text clearLabel;
    float clearArmedUntil = -1f;

    const float Height = 30f;
    const float Spacing = 8f;
    const float TextPadding = 14f;

    /// <summary>
    /// Creates the toolbar under <paramref name="input"/> (the input bubble's outer rect, which must be a child of
    /// <paramref name="parent"/>).
    /// </summary>
    public static ChatToolbar Create(IChatBackend chat, RectTransform parent, RectTransform input, Font font, int fontSize,
        Sprite sprite, Color buttonColor, Color textColor)
    {
        var go = new GameObject("ChatToolbar", typeof(RectTransform));
        var rt = (RectTransform)go.transform;
        rt.SetParent(parent, false);
        var bar = go.AddComponent<ChatToolbar>();
        bar.chat = chat;

        // under the input bubble, right-aligned with it
        Vector3[] c = new Vector3[4];
        input.GetWorldCorners(c);
        Vector2 min = parent.InverseTransformPoint(c[0]);
        Vector2 max = parent.InverseTransformPoint(c[2]);
        rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.pivot = new Vector2(1f, 1f);
        rt.sizeDelta = new Vector2(max.x - min.x, Height);
        rt.anchoredPosition = new Vector2(max.x, min.y - 6f) - parent.rect.center;

        float x = 0f;
        bar.clearButton = bar.AddButton("Clear", ref x, font, fontSize, sprite, buttonColor, textColor, bar.OnClear, out bar.clearLabel,
            "Sure?");
        bar.undoButton = bar.AddButton("Undo", ref x, font, fontSize, sprite, buttonColor, textColor, () => bar.Run(() =>
        {
            if (!chat.UndoLast()) chat.ShowNotice("Nothing to undo.");
        }), out _);
        bar.retryButton = bar.AddButton("Retry", ref x, font, fontSize, sprite, buttonColor, textColor, () => bar.Run(() =>
        {
            if (!chat.RetryLast()) chat.ShowNotice("Nothing to retry yet.");
        }), out _);
        bar.AddButton("?", ref x, font, fontSize, sprite, buttonColor, textColor, () => chat.ShowNotice(ChatCommands.Help), out _);
        bar.stopButton = bar.AddButton("Stop", ref x, font, fontSize, sprite, buttonColor, textColor, () => { if (chat.Busy) chat.StopReply(); }, out _);
        bar.Refresh();
        return bar;
    }

    Button AddButton(string label, ref float right, Font font, int fontSize, Sprite sprite, Color color, Color textColor,
        UnityEngine.Events.UnityAction onClick, out Text text, string widestLabel = null)
    {
        var go = new GameObject("Button " + label, typeof(RectTransform), typeof(Image), typeof(Button));
        var rt = (RectTransform)go.transform;
        rt.SetParent(transform, false);

        var image = go.GetComponent<Image>();
        image.sprite = sprite;
        image.type = Image.Type.Sliced;
        image.pixelsPerUnitMultiplier = 2f;
        image.color = color;

        var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
        var trt = (RectTransform)textGo.transform;
        trt.SetParent(rt, false);
        trt.anchorMin = Vector2.zero;
        trt.anchorMax = Vector2.one;
        trt.offsetMin = trt.offsetMax = Vector2.zero;
        text = textGo.GetComponent<Text>();
        text.font = font;
        text.fontSize = fontSize;
        text.color = textColor;
        text.alignment = TextAnchor.MiddleCenter;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.raycastTarget = false;
        text.text = widestLabel ?? label;
        float width = Mathf.Ceil(text.preferredWidth) + 2 * TextPadding;
        text.text = label;

        rt.anchorMin = rt.anchorMax = new Vector2(1f, 0.5f);
        rt.pivot = new Vector2(1f, 0.5f);
        rt.sizeDelta = new Vector2(width, Height);
        rt.anchoredPosition = new Vector2(-right, 0f);
        right += width + Spacing;

        var button = go.GetComponent<Button>();
        button.targetGraphic = image;
        var colors = button.colors;
        colors.highlightedColor = new Color(1.25f, 1.25f, 1.25f, 1f);
        colors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
        colors.disabledColor = new Color(1f, 1f, 1f, 0.35f);
        button.colors = colors;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(onClick);
        return button;
    }

    void Run(System.Action action)
    {
        if (chat.Busy)
        {
            chat.ShowNotice("Wait for the reply, or stop it first.");
            return;
        }
        action();
    }

    void OnClear()
    {
        if (Time.unscaledTime > clearArmedUntil)
        {
            clearArmedUntil = Time.unscaledTime + 3f;
            clearLabel.text = "Sure?";
            return;
        }
        clearArmedUntil = -1f;
        clearLabel.text = "Clear";
        chat.ClearDialogue();
    }

    void Update() => Refresh();

    void Refresh()
    {
        if (chat == null) return;
        bool busy = chat.Busy;
        if (stopButton.gameObject.activeSelf != busy) stopButton.gameObject.SetActive(busy);
        retryButton.interactable = !busy;
        undoButton.interactable = !busy;
        if (clearArmedUntil > 0f && Time.unscaledTime > clearArmedUntil)
        {
            clearArmedUntil = -1f;
            clearLabel.text = "Clear";
        }
    }
}
