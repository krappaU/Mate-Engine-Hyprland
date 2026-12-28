using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The rows of the dance player's list fade out at its ends by their place in the window (FadeByScreenOrWorld.shader),
/// at heights that were set for a panel that never moves in a window that keeps its size. Here both change: this keeps
/// the fade at the ends of the list (on its viewport).
/// </summary>
[DefaultExecutionOrder(20000)]
public class ListEdgeFade : MonoBehaviour
{
    // how much of the list's height a row fades over
    const float Share = 0.1f;

    static readonly int BottomStart = Shader.PropertyToID("_FadeBottomStart"), BottomEnd = Shader.PropertyToID("_FadeBottomEnd");
    static readonly int TopStart = Shader.PropertyToID("_FadeTopStart"), TopEnd = Shader.PropertyToID("_FadeTopEnd");
    static readonly int FromBottom = Shader.PropertyToID("_FadeFromBottom");

    readonly List<(Material material, Vector4 fade)> materials = new();
    readonly Vector3[] corners = new Vector3[4];
    Canvas canvas;

    /// <summary>Keeps the fade of the materials <paramref name="row"/> is drawn with at the ends of <paramref name="viewport"/>.</summary>
    public static void Follow(RectTransform viewport, GameObject row)
    {
        if (viewport == null || row == null || viewport.TryGetComponent<ListEdgeFade>(out _)) return;
        var fade = viewport.gameObject.AddComponent<ListEdgeFade>();
        foreach (var m in row.GetComponentsInChildren<Graphic>(true).Select(g => g.material).Distinct())
            if (m != null && m.HasProperty(TopEnd))
                fade.materials.Add((m, new Vector4(m.GetFloat(BottomStart), m.GetFloat(BottomEnd), m.GetFloat(TopStart), m.GetFloat(TopEnd))));
    }

    void LateUpdate()
    {
        if (canvas == null) canvas = GetComponentInParent<Canvas>();
        var cam = canvas != null ? canvas.rootCanvas.worldCamera : null;
        if (cam == null) return;
        ((RectTransform)transform).GetWorldCorners(corners);
        float bottom = cam.WorldToViewportPoint(corners[0]).y, top = cam.WorldToViewportPoint(corners[1]).y;
        float edge = (top - bottom) * Share;
        var now = new Vector4(bottom, bottom + edge, top - edge, top);
        foreach (var (m, _) in materials) Set(m, now, 1f);
    }

    // (they are assets: in the editor they would stay changed)
    void OnDestroy()
    {
        foreach (var (m, fade) in materials) Set(m, fade, 0f);
    }

    static void Set(Material m, Vector4 fade, float fromBottom)
    {
        m.SetFloat(FromBottom, fromBottom);
        m.SetFloat(BottomStart, fade.x);
        m.SetFloat(BottomEnd, fade.y);
        m.SetFloat(TopStart, fade.z);
        m.SetFloat(TopEnd, fade.w);
    }
}
