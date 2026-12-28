using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// The things some sit poses need: a keyboard on her knees for the one she types in, a cup in her hand for the one she
/// drinks in. Sized and placed by the model's own body (its humanScale), so they fit any avatar.
/// </summary>
public static class SitProps
{
    // the keyboard, in parts of her size: about as wide as her hands are apart in the pose
    const float Width = 0.44f, Depth = 0.15f, Thick = 0.018f;
    // the far edge lower, as on knees; so the keys show from the front too
    const float Slope = 20f;
    // the cup's height, straw included
    const float CupHeight = 0.2f;
    // a piece of cake's longest side
    const float CakeSize = 0.1f;

    static Mesh _keyboard;
    static Material _keyboardMaterial;

    /// <summary>Her size without the chibi effect.</summary>
    public static float FullSize(Animator animator) => animator.humanScale * animator.transform.lossyScale.y;

    /// <summary>Her size, by her arms: the chibi effect makes them shorter.</summary>
    public static float Size(Animator animator) =>
        FullSize(animator) * (animator.TryGetComponent(out ChibiToggle chibi) && chibi.IsChibi ? chibi.chibiArmatureScale.y : 1f);

    /// <summary>A keyboard, 1 being the size of an avatar with a humanScale of 1.</summary>
    public static GameObject MakeKeyboard()
    {
        if (_keyboard == null) _keyboard = KeyboardMesh();
        if (_keyboardMaterial == null)
        {
            // a colour per texel: body, keys, accent keys
            var palette = new Texture2D(4, 1, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "Keyboard" };
            palette.SetPixels(new[] { new Color(0.23f, 0.24f, 0.29f), new Color(0.93f, 0.93f, 0.95f), new Color(0.96f, 0.62f, 0.70f), Color.black });
            palette.Apply();
            _keyboardMaterial = new Material(Shader.Find("VRM/MToon")) { name = "Keyboard" };
            _keyboardMaterial.SetTexture("_MainTex", palette);
            _keyboardMaterial.SetTexture("_ShadeTexture", palette);
            _keyboardMaterial.SetColor("_Color", Color.white);
            _keyboardMaterial.SetColor("_ShadeColor", new Color(0.78f, 0.78f, 0.86f));
        }
        var go = new GameObject("Keyboard");
        go.AddComponent<MeshFilter>().sharedMesh = _keyboard;
        go.AddComponent<MeshRenderer>().sharedMaterial = _keyboardMaterial;
        return go;
    }

    static Mesh KeyboardMesh()
    {
        var vertices = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var triangles = new List<int>();
        // (the top smaller than the bottom by `inset` on each side)
        void Box(float x0, float x1, float y0, float y1, float z0, float z1, float inset, int color)
        {
            var b = new[] { new Vector3(x0, y0, z0), new Vector3(x1, y0, z0), new Vector3(x1, y0, z1), new Vector3(x0, y0, z1) };
            var t = new[] { new Vector3(x0 + inset, y1, z0 + inset), new Vector3(x1 - inset, y1, z0 + inset), new Vector3(x1 - inset, y1, z1 - inset), new Vector3(x0 + inset, y1, z1 - inset) };
            void Quad(Vector3 p, Vector3 q, Vector3 r, Vector3 s)
            {
                int i = vertices.Count;
                var n = Vector3.Cross(q - p, r - p).normalized;
                vertices.AddRange(new[] { p, q, r, s });
                for (int k = 0; k < 4; k++) { normals.Add(n); uvs.Add(new Vector2((color + 0.5f) / 4f, 0.5f)); }
                triangles.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
            }
            Quad(t[0], t[3], t[2], t[1]);
            Quad(b[0], b[1], b[2], b[3]);
            for (int k = 0; k < 4; k++) Quad(b[k], t[k], t[(k + 1) % 4], b[(k + 1) % 4]);
        }
        Box(-Width / 2f, Width / 2f, 0f, Thick, -Depth / 2f, Depth / 2f, 0.004f, 0);
        // the rows from hers outward, each key's width in units; 14 to a row
        var rows = new[]
        {
            new[] { 1.5f, 1f, 1.5f, 6f, 1.5f, 1f, 1.5f },
            new[] { 2f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 2f },
            new[] { 1.5f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 2.5f },
            new[] { 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 1f, 2f },
        };
        const float edge = 0.01f, gap = 0.003f;
        float unit = (Width - 2f * edge) / 14f, deep = (Depth - 2f * edge) / rows.Length;
        for (int r = 0; r < rows.Length; r++)
        {
            float x = -Width / 2f + edge, z = -Depth / 2f + edge + r * deep;
            for (int k = 0; k < rows[r].Length; k++)
            {
                float w = rows[r][k] * unit;
                Box(x + gap / 2f, x + w - gap / 2f, Thick, Thick + 0.009f, z + gap / 2f, z + deep - gap / 2f, 0.003f, rows[r][k] > 1f ? 2 : 1);
                x += w;
            }
        }
        var mesh = new Mesh { name = "Keyboard" };
        mesh.SetVertices(vertices);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(triangles, 0);
        mesh.RecalculateBounds();
        return mesh;
    }

    static Vector3? Tip(Animator animator, HumanBodyBones finger, HumanBodyBones hand)
    {
        var bone = animator.GetBoneTransform(finger) ?? animator.GetBoneTransform(hand);
        return bone != null ? bone.position : null;
    }

    /// <summary>
    /// Under her fingertips, over her knees. <paramref name="height"/> is what is kept between frames (start with NaN): the
    /// lowest her fingers came, over her knees, so that it lies still while they go up and down.
    /// </summary>
    public static bool PlaceKeyboard(Animator animator, Transform keyboard, ref float height, float scale)
    {
        var left = Tip(animator, HumanBodyBones.LeftMiddleDistal, HumanBodyBones.LeftHand);
        var right = Tip(animator, HumanBodyBones.RightMiddleDistal, HumanBodyBones.RightHand);
        var knee1 = animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg);
        var knee2 = animator.GetBoneTransform(HumanBodyBones.RightLowerLeg);
        if (left == null || right == null || knee1 == null || knee2 == null) return false;
        var body = animator.transform;
        float size = Size(animator);
        var knees = (knee1.position + knee2.position) / 2f;
        float low = Mathf.Min(Vector3.Dot(left.Value - knees, body.up), Vector3.Dot(right.Value - knees, body.up)) / size;
        height = float.IsNaN(height) ? low : Mathf.Min(height, low);
        // (across: the hands' middle; along: their tips over its middle row)
        var hands = (left.Value + right.Value) / 2f - knees;
        var at = knees + body.right * Vector3.Dot(hands, body.right) + body.forward * Vector3.Dot(hands, body.forward);
        keyboard.rotation = body.rotation * Quaternion.Euler(Slope, 0f, 0f);
        keyboard.position = at + body.up * ((height - 0.006f) * size) - keyboard.up * ((Thick + 0.009f) * size);
        keyboard.localScale = Vector3.one * (size * scale);
        return true;
    }

    /// <summary>
    /// In her left hand, leaning to <paramref name="mouth"/>; when her hand is close to it the cup slides in her hand so that the
    /// straw ends there. <paramref name="cup"/> holds the model around its own middle.
    /// </summary>
    public static bool PlaceCup(Animator animator, Transform cup, Vector3 mouth, float scale)
    {
        var hand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
        if (hand == null) return false;
        var finger = animator.GetBoneTransform(HumanBodyBones.LeftMiddleIntermediate);
        var thumb = animator.GetBoneTransform(HumanBodyBones.LeftThumbDistal);
        var body = animator.transform;
        float size = Size(animator);
        var grip = finger != null && thumb != null ? (finger.position + thumb.position) / 2f : hand.position;
        // (half way from upright to where her mouth is)
        var up = Vector3.Slerp(body.up, (mouth - grip).normalized, 0.5f);
        float near = 1f - Mathf.SmoothStep(0f, 1f, (Vector3.Distance(grip, mouth) / size - 0.16f) / 0.1f);
        var slide = Vector3.ClampMagnitude(mouth - up * (CupHeight / 2f * size) - grip, 0.09f * size) * near;
        cup.position = grip + slide;
        cup.rotation = Quaternion.FromToRotation(body.up, up) * body.rotation;
        cup.localScale = Vector3.one * (size * scale);
        return true;
    }

    /// <summary>A copy of a drink's model, <see cref="CupHeight"/> tall, around its own middle.</summary>
    public static GameObject MakeCup(GameObject drink) => MakeCup(drink, out _);

    /// <summary>
    /// A copy of a cake's model for her hand, around its own middle, its tip to her. <paramref name="extents"/>: half its
    /// size.
    /// </summary>
    public static GameObject MakeCake(GameObject cake, out Vector3 extents) =>
        Copy(cake, "Cake", s => CakeSize / Mathf.Max(s.x, s.y, s.z), true, out extents);

    public static GameObject MakeCup(GameObject drink, out Vector3 extents) => Copy(drink, "Cup", s => CupHeight / s.y, false, out extents);

    static GameObject Copy(GameObject food, string name, System.Func<Vector3, float> scale, bool cake, out Vector3 extents)
    {
        extents = Vector3.zero;
        var source = food != null ? food.GetComponentInChildren<MeshRenderer>(true) : null;
        var mesh = source != null ? source.GetComponent<MeshFilter>()?.sharedMesh : null;
        if (mesh == null || mesh.bounds.size.y < 1e-6f) return null;
        var copy = new GameObject(name);
        var model = new GameObject("Model");
        model.transform.SetParent(copy.transform, false);
        model.AddComponent<MeshFilter>().sharedMesh = mesh;
        model.AddComponent<MeshRenderer>().sharedMaterials = source.sharedMaterials;
        float k = scale(mesh.bounds.size);
        extents = mesh.bounds.extents * k;
        var rotation = Quaternion.identity;
        if (cake)
        {
            // (the pieces' tips are at a corner of their bounds: at +z, on the left for the blueberry one)
            float side = source.name.Contains("Blueberry") ? -1f : 1f;
            rotation = Quaternion.Euler(0f, 180f - Mathf.Atan2(side * extents.x, extents.z) * Mathf.Rad2Deg, 0f);
            extents = new Vector3(extents.x * 0.8f, extents.y, new Vector2(extents.x, extents.z).magnitude);
        }
        model.transform.localScale = Vector3.one * k;
        model.transform.localRotation = rotation;
        model.transform.localPosition = rotation * -mesh.bounds.center * k;
        return copy;
    }
}
