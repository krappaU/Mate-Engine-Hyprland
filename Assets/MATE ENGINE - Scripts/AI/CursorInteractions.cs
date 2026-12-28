using UnityEngine;

/// <summary>
/// Cursor gestures on the avatar in any pose (PetVoiceReactionHandler's regions only work standing): a head pat
/// (wiggling over the head), the cursor resting in front of the face, tickling the feet and a quick click (a poke) on
/// the head or the body. Works from the bones' screen positions and the global pointer position, so it needs no
/// colliders. Raises <see cref="AvatarReactionEvents.Interaction"/>.
/// </summary>
public sealed class CursorInteractions
{
    public const string FaceHover = "face";
    public const string FeetTickle = "feet";
    public const string PokeHead = "pokehead";
    public const string PokeBody = "pokebody";

    Animator animator;
    Transform head, neck, chest, hips, leftFoot, rightFoot, leftHand, rightHand;
    float onSince = -1f;

    /// <summary>Seconds the cursor has stayed on her (head, body, hands or feet) without leaving; 0 when it is off.</summary>
    public float OnCharacterSeconds => onSince < 0f ? 0f : Time.unscaledTime - onSince;

    // gesture state
    float headSince = -1f, headPath, feetSince = -1f, feetPath;
    int headTurns;
    float lastDx;
    Vector2 lastMouse;
    bool hasLast;
    bool headFired, faceFired, feetFired;
    float pressAt = -1f;
    Vector2 pressPos;
    string pressRegion;

    float nextBoneLookup;
    float headLastInside = -1f;
    float onLastAt = -1f;

    public void SetAnimator(Animator a)
    {
        // a custom VRM gets its humanoid avatar after the animator is first seen: look the bones up until found
        if (a == animator && (head != null || Time.unscaledTime < nextBoneLookup)) return;
        nextBoneLookup = Time.unscaledTime + 1f;
        animator = a;
        head = neck = chest = hips = leftFoot = rightFoot = leftHand = rightHand = null;
        if (a == null || !a.isHuman) return;
        head = a.GetBoneTransform(HumanBodyBones.Head);
        neck = a.GetBoneTransform(HumanBodyBones.Neck);
        chest = a.GetBoneTransform(HumanBodyBones.Chest) ?? a.GetBoneTransform(HumanBodyBones.Spine);
        hips = a.GetBoneTransform(HumanBodyBones.Hips);
        leftFoot = a.GetBoneTransform(HumanBodyBones.LeftFoot);
        rightFoot = a.GetBoneTransform(HumanBodyBones.RightFoot);
        leftHand = a.GetBoneTransform(HumanBodyBones.LeftHand);
        rightHand = a.GetBoneTransform(HumanBodyBones.RightHand);
    }

    /// <summary>
    /// Call every frame. <paramref name="held"/>: the mouse button is down on her (a press starts a drag at once, so a
    /// poke is told apart by its release; the other gestures wait).
    /// </summary>
    public void Update(bool held)
    {
        var cam = Camera.main;
        var wm = WindowManager.Instance;
        if (animator == null || head == null || cam == null || wm == null)
        {
            Reset();
            return;
        }

        // the pointer in the Unity window's screen coordinates (like HandHolder), also outside the avatar's pixels
        // (not known where it is, on some desktops when it left her: nowhere near)
        bool known = wm.GetMousePosition(out var global);
        var win = wm.GetWindowPosition();
        Vector2 mouse = known ? new Vector2(global.x - win.x, Screen.height - global.y + win.y) : new Vector2(-1e5f, -1e5f);
        HeadGeometry.OnScreen(cam, head, neck, out var headPos, out float headRadius);
        float now = Time.unscaledTime;
        Vector2 delta = hasLast && known ? mouse - lastMouse : Vector2.zero;
        lastMouse = mouse;
        hasLast = known;

        // a quick click on her, not moved: a poke
        if (MEInput.GetMouseButtonDown(0))
        {
            string region = Vector2.Distance(mouse, headPos) <= headRadius ? PokeHead
                : Near(cam, chest, mouse, headRadius * 1.6f) || Near(cam, hips, mouse, headRadius * 1.6f) ? PokeBody : null;
            pressAt = region != null ? now : -1f;
            pressPos = mouse;
            pressRegion = region;
        }
        else if (pressAt >= 0f && !MEInput.GetMouseButton(0))
        {
            if (now - pressAt < 0.35f && Vector2.Distance(mouse, pressPos) < 8f)
                AvatarReactionEvents.RaiseInteraction(pressRegion);
            pressAt = -1f;
        }
        if (held)
        {
            headSince = feetSince = -1f;
            headFired = faceFired = feetFired = false;
            return;
        }

        float limb = headRadius * 0.8f;
        bool onHer = Vector2.Distance(mouse, headPos) <= headRadius
                     || Near(cam, chest, mouse, headRadius * 1.6f) || Near(cam, hips, mouse, headRadius * 1.6f)
                     || Near(cam, leftHand, mouse, limb) || Near(cam, rightHand, mouse, limb)
                     || Near(cam, leftFoot, mouse, limb) || Near(cam, rightFoot, mouse, limb);
        // (a short slip off her, or the head moving under the cursor, doesn't restart it)
        if (onHer || now - headLastInside < 0.4f)
        {
            onLastAt = now;
            if (onSince < 0f) onSince = now;
        }
        else if (now - onLastAt > 0.4f) onSince = -1f;

        // the head: wiggling over it is a pat, resting in front of the face a look. The head moves (the pat animation
        // turns it): once on it, a wider circle counts, and a short slip off it doesn't end the gesture
        float headDist = Vector2.Distance(mouse, headPos);
        if (headDist <= (headSince >= 0f ? headRadius * 1.5f : headRadius)) headLastInside = now;
        if (now - headLastInside < 0.4f)
        {
            if (headSince < 0f) { headSince = now; headPath = 0f; headTurns = 0; lastDx = 0f; }
            headPath += delta.magnitude;
            if (Mathf.Abs(delta.x) > 1f)
            {
                if (lastDx != 0f && Mathf.Sign(delta.x) != Mathf.Sign(lastDx)) headTurns++;
                lastDx = delta.x;
            }
            if (!headFired && headTurns >= 3 && headPath > headRadius * 4f)
            {
                headFired = true;
                AvatarReactionEvents.RaiseInteraction(AvatarReactionEvents.HeadPat);
            }
            else if (!faceFired && !headFired && now - headSince > 2.5f && headPath < headRadius * 1.5f)
            {
                faceFired = true;
                AvatarReactionEvents.RaiseInteraction(FaceHover);
            }
        }
        else
        {
            headSince = -1f;
            headFired = faceFired = false;
        }

        // the feet: moving around them for a moment tickles
        float footRadius = headRadius * 0.8f;
        bool nearFeet = Near(cam, leftFoot, mouse, footRadius) || Near(cam, rightFoot, mouse, footRadius);
        if (nearFeet)
        {
            if (feetSince < 0f) { feetSince = now; feetPath = 0f; }
            feetPath += delta.magnitude;
            if (!feetFired && now - feetSince > 1.2f && feetPath > footRadius * 3f)
            {
                feetFired = true;
                AvatarReactionEvents.RaiseInteraction(FeetTickle);
            }
        }
        else
        {
            feetSince = -1f;
            feetFired = false;
        }

    }

    static bool Near(Camera cam, Transform bone, Vector2 mouse, float radius) =>
        bone != null && Vector2.Distance(mouse, cam.WorldToScreenPoint(bone.position)) <= radius;

    void Reset()
    {
        headSince = feetSince = pressAt = -1f;
        headFired = faceFired = feetFired = false;
        hasLast = false;
        onSince = -1f;
    }
}
