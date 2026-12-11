using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// Places the reaction bubble beside the avatar: right or left of her (at head height), or above her, wherever it fits on
/// the part of the window that is on the monitor. "Beside" is outside her on-screen bounds (from her renderers), so the
/// bubble covers no part of her in any pose (lying down, a hand at the head, wings); the panel it used to sit in stayed
/// at one height beside her, so at the screen's bottom edge the bubble was off screen.
/// </summary>
public sealed class ReactionBubblePlacer
{
    enum Spot { Right, Left, AboveRight, AboveLeft }

    const float Margin = 14f;
    // how far a placed bubble may stick out of the screen before it changes sides; less is made up by moving it
    // back on screen (her outline grows and shrinks with her gestures while she talks)
    const float Tolerance = 48f;

    readonly RectTransform anchor;
    readonly Canvas canvas;
    Spot? spot;
    // smoothing (her outline moves with every animation frame; a flipping spot or a jittering bubble flickers)
    Rect heldBody;
    bool hasHeldBody;
    Vector2 shownCorner;
    bool hasShownCorner;
    float spotFailingSince = -1f;
    RectTransform placedBubble;
    bool placedBubbleSized;
    CanvasGroup hiddenUntilSized;
    // the size of the whole line (bubble units), known before it is typed out: the spot is picked for it
    Vector2 reservedText;
    bool checkSpotNow;
    float nextMonitorQuery;
    List<RectInt> monitors = new();
    Animator renderersOf;
    Renderer[] renderers = new Renderer[0];
    float nextRendererScan;

    /// <summary>The point the bubbles hang from; use it as their container.</summary>
    public RectTransform Anchor => anchor;

    /// <summary>A zero-size anchor beside <paramref name="panel"/> (the panel the bubbles were in), same scale.</summary>
    public ReactionBubblePlacer(RectTransform panel)
    {
        var go = new GameObject("ReactionBubbleAnchor", typeof(RectTransform));
        anchor = (RectTransform)go.transform;
        anchor.SetParent(panel.parent, false);
        anchor.anchorMin = anchor.anchorMax = new Vector2(0.5f, 0.5f);
        anchor.pivot = new Vector2(0.5f, 0.5f);
        anchor.sizeDelta = Vector2.zero;
        anchor.localScale = new Vector3(panel.localScale.x, panel.localScale.y, 1f);
        anchor.anchoredPosition = panel.anchoredPosition;
        canvas = panel.GetComponentInParent<Canvas>()?.rootCanvas;
    }

    /// <summary>Forget the spot (a new bubble picks again).</summary>
    public void Reset()
    {
        spot = null;
        hasHeldBody = hasShownCorner = false;
        spotFailingSince = -1f;
        placedBubble = null;
        placedBubbleSized = false;
        reservedText = Vector2.zero;
        checkSpotNow = false;
    }

    /// <summary>
    /// The size the bubble's text will have when it is all typed out (its rect, bubble units). The spot is picked
    /// for that size, so the bubble doesn't move to another side halfway through the line.
    /// </summary>
    public void Reserve(Vector2 textSize)
    {
        reservedText = textSize;
        checkSpotNow = true;
    }

    /// <summary>
    /// Moves <paramref name="bubble"/> (its rect, a child of the anchor) beside <paramref name="avatar"/>, to the first
    /// spot where it fits on screen. Call every frame while it shows.
    /// </summary>
    public void Place(RectTransform bubble, Animator avatar)
    {
        var cam = Camera.main;
        if (bubble == null || avatar == null || cam == null || canvas == null) return;
        var root = (RectTransform)canvas.transform;
        var eventCam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var head = avatar.GetBoneTransform(HumanBodyBones.Head);
        var neck = avatar.GetBoneTransform(HumanBodyBones.Neck);
        if (!HeadGeometry.OnScreen(cam, head, neck, out var headScreen, out float headRadius)) return;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(root, headScreen, eventCam, out var headPos)) return;

        // in the root canvas: her bounds, the bubble's size (with its background) and the visible area
        Rect body = HoldBody(BodyRect(cam, avatar, root, eventCam, headScreen, headRadius));
        GetVisual(bubble, root, reservedText, out Vector2 size, out Vector2 padMin, out Vector2 padMax);
        Rect area = VisibleArea(root);

        // a new bubble has no size until its layout ran: hidden until then, so it doesn't show at a wrong spot first
        if (bubble != placedBubble)
        {
            placedBubble = bubble;
            placedBubbleSized = false;
            hiddenUntilSized = bubble.GetComponent<CanvasGroup>() ?? bubble.gameObject.AddComponent<CanvasGroup>();
        }
        // (once laid out it stays placed: its text is empty for a moment when the "..." gives way to the line)
        if (!placedBubbleSized && size.x > 1f && size.y > 1f && bubble.rect.height > 1f)
        {
            placedBubbleSized = true;
            ShowWholeFrames();
        }
        bool sized = placedBubbleSized;
        if (hiddenUntilSized != null)
        {
            hiddenUntilSized.alpha = sized ? 1f : 0f;
            if (sized) hiddenUntilSized = null;
        }
        if (!sized) spot = null;

        // the side with more room first, beside her before above her
        bool rightFirst = area.xMax - body.xMax >= body.xMin - area.xMin;
        var order = rightFirst
            ? new[] { Spot.Right, Spot.Left, Spot.AboveRight, Spot.AboveLeft }
            : new[] { Spot.Left, Spot.Right, Spot.AboveLeft, Spot.AboveRight };
        // the spot changes only when it has not fitted for a moment (not for a frame of hair sway), and not for a few
        // pixels (a line about to be typed out must fit all of it)
        float overflow = spot != null ? Overflow(RectAt(spot.Value, body, headPos, size), area) : 0f;
        bool failing = spot != null && overflow > (checkSpotNow ? 0f : Tolerance);
        if (failing && spotFailingSince < 0f) spotFailingSince = Time.unscaledTime;
        if (!failing) spotFailingSince = -1f;
        // (a line about to be typed out: at once, before the bubble grows)
        if (spot == null || (failing && (checkSpotNow || Time.unscaledTime - spotFailingSince > 0.3f)))
        {
            spotFailingSince = -1f;
            hasShownCorner = false;
            Spot? pick = null;
            foreach (var s in order)
                if (Fits(RectAt(s, body, headPos, size), area)) { pick = s; break; }
            var before = spot;
            spot = pick ?? spot ?? order[0];
            if (sized && spot != before)
            {
                ShowWholeFrames();
                if (APIs.Wayland.WaylandLayerHost.DebugLog)
                    Debug.Log($"[Bubble] {(before == null ? "placed" : $"moved from {before} ({overflow:0} off screen)")} {spot} " +
                              $"({size.x:0}x{size.y:0}, \"{bubble.GetComponent<UnityEngine.UI.Text>()?.text}\")");
            }
        }
        if (sized) checkSpotNow = false;

        // keep it on screen when nothing fits
        Rect r = RectAt(spot.Value, body, headPos, size);
        Vector2 shift = Vector2.zero;
        if (r.xMin < area.xMin) shift.x = area.xMin - r.xMin;
        else if (r.xMax > area.xMax) shift.x = area.xMax - r.xMax;
        if (r.yMin < area.yMin) shift.y = area.yMin - r.yMin;
        else if (r.yMax > area.yMax) shift.y = area.yMax - r.yMax;
        r.position += shift;

        // hang it from the corner next to her, so that while the text grows it grows away from her (and upwards)
        bool fromLeft = spot == Spot.Right || spot == Spot.AboveRight;
        Vector2 corner = fromLeft ? new Vector2(r.xMin, r.yMin) : new Vector2(r.xMax, r.yMin);
        // glide there (a new spot: jump)
        if (!hasShownCorner || !sized) shownCorner = corner;
        else shownCorner = Vector2.Lerp(shownCorner, corner, 1f - Mathf.Exp(-12f * Time.unscaledDeltaTime));
        hasShownCorner = sized;
        anchor.position = root.TransformPoint(shownCorner);
        var pivot = new Vector2(fromLeft ? 0f : 1f, 0f);
        bubble.pivot = pivot;
        bubble.anchorMin = bubble.anchorMax = pivot;
        // (the bubble's rect is its text; the background reaches past it by the padding)
        Vector2 pad = (Vector2)bubble.InverseTransformVector(root.TransformVector(fromLeft ? -padMin : new Vector2(padMax.x, -padMin.y)));
        bubble.anchoredPosition = fromLeft ? new Vector2(Mathf.Abs(pad.x), Mathf.Abs(pad.y)) : new Vector2(-Mathf.Abs(pad.x), Mathf.Abs(pad.y));
    }

    /// <summary>Her outline, grown at once but shrunk slowly: animations (hair, arms) don't push the bubble around.</summary>
    Rect HoldBody(Rect body)
    {
        if (!hasHeldBody)
        {
            heldBody = body;
            hasHeldBody = true;
            return body;
        }
        float shrink = 60f * Time.unscaledDeltaTime;
        heldBody = Rect.MinMaxRect(
            Mathf.Min(body.xMin, heldBody.xMin + shrink), Mathf.Min(body.yMin, heldBody.yMin + shrink),
            Mathf.Max(body.xMax, heldBody.xMax - shrink), Mathf.Max(body.yMax, heldBody.yMax - shrink));
        return heldBody;
    }

    static Rect RectAt(Spot s, Rect body, Vector2 head, Vector2 size)
    {
        // beside her: its bottom a little below the head's middle; above her: over the head, leaning to that side
        float sideY = head.y - Mathf.Min(size.y * 0.35f, 30f);
        switch (s)
        {
            case Spot.Right: return new Rect(body.xMax + Margin, sideY, size.x, size.y);
            case Spot.Left: return new Rect(body.xMin - Margin - size.x, sideY, size.x, size.y);
            case Spot.AboveRight: return new Rect(head.x - size.x * 0.2f, body.yMax + Margin, size.x, size.y);
            default: return new Rect(head.x - size.x * 0.8f, body.yMax + Margin, size.x, size.y);
        }
    }

    static bool Fits(Rect r, Rect area) =>
        r.xMin >= area.xMin && r.xMax <= area.xMax && r.yMin >= area.yMin && r.yMax <= area.yMax;

    /// <summary>How far <paramref name="r"/> sticks out of <paramref name="area"/> (0: it fits).</summary>
    static float Overflow(Rect r, Rect area) =>
        Mathf.Max(0f, Mathf.Max(Mathf.Max(area.xMin - r.xMin, r.xMax - area.xMax), Mathf.Max(area.yMin - r.yMin, r.yMax - area.yMax)));

    /// <summary>
    /// The presenter reads back only the area around the last frame's content; the bubble jumping to a new spot
    /// would show cut off for a frame (a flicker). Whole frames for a moment instead.
    /// </summary>
    static void ShowWholeFrames() => APIs.Wayland.WaylandLayerHost.RequestFullReadback();

    /// <summary>
    /// The bubble's size with its background (its text at least <paramref name="minText"/>), and how far the
    /// background reaches past its rect (root units).
    /// </summary>
    static void GetVisual(RectTransform bubble, RectTransform root, Vector2 minText, out Vector2 size, out Vector2 padMin, out Vector2 padMax)
    {
        Vector2 text = Vector2.Max(bubble.rect.size, minText);
        padMin = padMax = Vector2.zero;
        if (bubble.childCount > 0 && bubble.GetChild(0) is RectTransform image)
        {
            padMin = -image.offsetMin;
            padMax = image.offsetMax;
        }
        Vector2 ToRoot(Vector2 v)
        {
            Vector2 w = root.InverseTransformVector(bubble.TransformVector(v));
            return new Vector2(Mathf.Abs(w.x), Mathf.Abs(w.y));
        }
        size = ToRoot(text + padMin + padMax);
        padMin = ToRoot(padMin);
        padMax = ToRoot(padMax);
    }

    /// <summary>Her bounds on screen (root units), from her renderers; the head alone when that fails.</summary>
    Rect BodyRect(Camera cam, Animator avatar, RectTransform root, Camera eventCam, Vector2 headScreen, float headRadius)
    {
        if (avatar != renderersOf || Time.unscaledTime >= nextRendererScan)
        {
            renderersOf = avatar;
            nextRendererScan = Time.unscaledTime + 2f;
            renderers = avatar.GetComponentsInChildren<Renderer>()
                .Where(r => r is SkinnedMeshRenderer || r is MeshRenderer).ToArray();
        }
        float xMin = headScreen.x - headRadius, xMax = headScreen.x + headRadius;
        float yMin = headScreen.y - headRadius, yMax = headScreen.y + headRadius;
        var corners = new Vector3[8];
        foreach (var r in renderers)
        {
            if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
            var b = r.bounds;
            Vector3 min = b.min, max = b.max;
            int i = 0;
            for (int x = 0; x < 2; x++)
            for (int y = 0; y < 2; y++)
            for (int z = 0; z < 2; z++)
                corners[i++] = new Vector3(x == 0 ? min.x : max.x, y == 0 ? min.y : max.y, z == 0 ? min.z : max.z);
            foreach (var c in corners)
            {
                Vector3 s = cam.WorldToScreenPoint(c);
                if (s.z <= 0f) continue;
                xMin = Mathf.Min(xMin, s.x); xMax = Mathf.Max(xMax, s.x);
                yMin = Mathf.Min(yMin, s.y); yMax = Mathf.Max(yMax, s.y);
            }
        }
        RectTransformUtility.ScreenPointToLocalPointInRectangle(root, new Vector2(xMin, yMin), eventCam, out var a);
        RectTransformUtility.ScreenPointToLocalPointInRectangle(root, new Vector2(xMax, yMax), eventCam, out var b2);
        return Rect.MinMaxRect(Mathf.Min(a.x, b2.x), Mathf.Min(a.y, b2.y), Mathf.Max(a.x, b2.x), Mathf.Max(a.y, b2.y));
    }

    Rect VisibleArea(RectTransform root)
    {
        var wm = WindowManager.Instance;
        if (wm == null || !wm.GetWindowRect(wm.UnityWindow, out var win)) return root.rect;
        if (Time.unscaledTime >= nextMonitorQuery)
        {
            nextMonitorQuery = Time.unscaledTime + 2f;
            wm.QueryMonitors();
            monitors = wm.GetAllMonitors().Values.ToList();
        }
        if (monitors.Count == 0) return root.rect;
        // the monitor with most of the window
        RectInt best = monitors[0];
        int bestArea = -1;
        foreach (var m in monitors)
        {
            int w = Mathf.Min(win.x + win.width, m.x + m.width) - Mathf.Max(win.x, m.x);
            int h = Mathf.Min(win.y + win.height, m.y + m.height) - Mathf.Max(win.y, m.y);
            int a = w > 0 && h > 0 ? w * h : 0;
            if (a > bestArea) { bestArea = a; best = m; }
        }
        Rect area = SettingsMenuPosition.VisibleArea(root.rect, win, best);
        // a small margin from the screen edges
        return Rect.MinMaxRect(area.xMin + 8f, area.yMin + 8f, area.xMax - 8f, area.yMax - 8f);
    }
}
