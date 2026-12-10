using UnityEngine;

/// <summary>
/// Lets a speech bubble go: it stops following the head, drifts by <c>drift</c> and fades out, then is destroyed.
/// Lives on the bubble itself, so it finishes even when the avatar that showed it is switched off.
/// </summary>
public class BubbleFadeOut : MonoBehaviour
{
    Vector3 from, drift;
    float duration, elapsed;
    CanvasGroup group;

    /// <summary>Starts letting <paramref name="bubble"/> go; <paramref name="drift"/> is in its parent's units.</summary>
    public static void Begin(GameObject bubble, Vector2 drift, float duration)
    {
        if (bubble == null) return;
        // detach from the anchor that follows the head (keeping where it is on screen)
        var anchor = bubble.transform.parent;
        if (anchor != null && anchor.parent != null) bubble.transform.SetParent(anchor.parent, true);
        var fade = bubble.GetComponent<BubbleFadeOut>() ?? bubble.AddComponent<BubbleFadeOut>();
        fade.group = bubble.GetComponent<CanvasGroup>() ?? bubble.AddComponent<CanvasGroup>();
        fade.group.blocksRaycasts = false;
        fade.from = bubble.transform.localPosition;
        fade.drift = drift;
        fade.duration = Mathf.Max(0.05f, duration);
        fade.elapsed = 0f;
    }

    void Update()
    {
        elapsed += Time.unscaledDeltaTime;
        float k = Mathf.Clamp01(elapsed / duration);
        float ease = 1f - (1f - k) * (1f - k); // fast at first, then slower
        transform.localPosition = from + drift * ease;
        group.alpha = 1f - k;
        if (k >= 1f) Destroy(gameObject);
    }
}
