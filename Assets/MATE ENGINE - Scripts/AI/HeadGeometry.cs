using UnityEngine;

/// <summary>
/// Where the avatar's head is on screen, and how big. The head bone sits at the base of the skull, so the head's
/// middle is further along neck -> head. Measured in the world and then projected: on screen the neck foreshortens
/// when she leans towards or away from the camera, and a head measured there came out too small (the speech bubble
/// then overlapped it).
/// </summary>
public static class HeadGeometry
{
    /// <summary>The head's middle and radius (hair included, roughly) in screen pixels. False without the bones.</summary>
    public static bool OnScreen(Camera cam, Transform head, Transform neck, out Vector2 center, out float radius)
    {
        center = default;
        radius = 0f;
        if (cam == null || head == null) return false;
        Vector3 up;
        float length;
        // the skull's own up (the head bone's), not neck -> head: with the head tilted on a hand the neck bends away
        up = head.up;
        if (neck == null || (length = Vector3.Distance(head.position, neck.position)) < 1e-4f)
            length = 0.035f * Mathf.Max(0.01f, head.lossyScale.y);
        // (the neck bone is short: the head is about 7 of its lengths tall, hair included)
        Vector3 middle = head.position + up * (length * 2.2f);
        float worldRadius = length * 3.5f;
        center = cam.WorldToScreenPoint(middle);
        // sideways to the view: no foreshortening
        Vector2 side = cam.WorldToScreenPoint(middle + cam.transform.right * worldRadius);
        radius = Mathf.Max(20f, Vector2.Distance(center, side));
        return true;
    }
}
