using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

/// <summary>
/// Shaders of .me avatars and mods. Those files are made on Windows, so the shaders in them only have code for Direct3D,
/// which doesn't run here: such a model is magenta, or flat where Unity finds the shader's fallback (often Unlit/Texture)
/// in the app. Its materials get the app's own shader of the same name instead (MToon, lilToon, ...). Without one, a
/// material that would be magenta gets an unlit shader with its texture and color.
/// </summary>
public static class BundleShaders
{
    // the app's own, by name; kept from before the first bundle is loaded: Shader.Find may return a bundle's after that
    static Dictionary<string, Shader> own;
    static readonly HashSet<Shader> ownSet = new();

    // not in the scene, but always in the build (GraphicsSettings; so is every lilToon shader but the tessellation ones and
    // lilToonMulti, which has far too many variants for that)
    static readonly string[] AlwaysThere =
        { "VRM10/MToon10", "VRM/MToon", "UniGLTF/UniUnlit", "Standard", "Unlit/Texture", "Unlit/Transparent", "Unlit/Transparent Cutout", "Unlit/Color",
          "lilToon", "Hidden/lilToonCutout", "Hidden/lilToonCutoutOutline", "_lil/[Optional] lilToonOutlineOnlyCutout",
          "_lil/[Optional] lilToonFakeShadow", "Hidden/lilToonFur", "Hidden/lilToonFurCutout", "Hidden/lilToonFurTwoPass",
          "_lil/[Optional] lilToonFurOnlyTransparent", "_lil/[Optional] lilToonFurOnlyCutout",
          "_lil/[Optional] lilToonFurOnlyTwoPass", "Hidden/lilToonGem", "Hidden/lilToonOutline",
          "Hidden/lilToonOnePassTransparent", "Hidden/lilToonOnePassTransparentOutline", "_lil/[Optional] lilToonOutlineOnly",
          "_lil/[Optional] lilToonOverlay", "_lil/[Optional] lilToonOverlayOnePass", "Hidden/lilToonRefraction",
          "Hidden/lilToonRefractionBlur", "Hidden/lilToonTransparent", "Hidden/lilToonTransparentOutline",
          "_lil/[Optional] lilToonOutlineOnlyTransparent", "Hidden/lilToonTwoPassTransparent",
          "Hidden/lilToonTwoPassTransparentOutline", "Hidden/lilToonLite", "Hidden/lilToonLiteCutout",
          "Hidden/lilToonLiteCutoutOutline", "Hidden/lilToonLiteOutline", "Hidden/lilToonLiteOnePassTransparent",
          "Hidden/lilToonLiteOnePassTransparentOutline", "_lil/[Optional] lilToonLiteOverlay",
          "_lil/[Optional] lilToonLiteOverlayOnePass", "Hidden/lilToonLiteTransparent", "Hidden/lilToonLiteTransparentOutline",
          "Hidden/lilToonLiteTwoPassTransparent", "Hidden/lilToonLiteTwoPassTransparentOutline" };

    /// <summary>Call before loading a bundle.</summary>
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    public static void Remember()
    {
        if (own != null) return;
        own = new Dictionary<string, Shader>();
        foreach (var name in AlwaysThere) Add(Shader.Find(name));
        foreach (var shader in Resources.FindObjectsOfTypeAll<Shader>()) Add(shader);

        static void Add(Shader shader)
        {
            if (shader == null || !shader.isSupported) return;
            ownSet.Add(shader);
            own.TryAdd(shader.name, shader);
        }
    }

    /// <summary>Call once something of the bundle is loaded, with the materials it uses.</summary>
    public static void Repair(string file)
    {
        Remember();
        int same = 0, plain = 0;
        var missing = new SortedSet<string>();
        foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
        {
            var shader = material.shader;
            if (shader == null || ownSet.Contains(shader)) continue;
            if (material.name == shader.name) continue; // (Unity's own error material)
            // (also if it is "supported": that may only be its fallback)
            if (own.TryGetValue(shader.name, out var mine))
            {
                int queue = material.renderQueue;
                material.shader = mine;
                material.renderQueue = queue;
                same++;
            }
            else if (!shader.isSupported)
            {
                missing.Add(shader.name);
                if (MakeUnlit(material)) plain++;
            }
        }
        if (same + plain + missing.Count == 0) return;
        Debug.Log($"[BundleShaders] {System.IO.Path.GetFileName(file)}: {same} materials use the app's shader, {plain} are unlit" +
                  (missing.Count > 0 ? $" (no Linux version of {string.Join(", ", missing)})" : ""));
    }

    static bool MakeUnlit(Material material)
    {
        if (!own.TryGetValue("UniGLTF/UniUnlit", out var unlit)) return false;
        string name = material.shader.name;
        bool particles = name.Contains("Particle"), additive = name.Contains("Additive");
        string textureName = First(material, "_MainTex", "_BaseMap", "_BaseColorMap");
        var texture = textureName != null ? material.GetTexture(textureName) : null;
        var scale = textureName != null ? material.GetTextureScale(textureName) : Vector2.one;
        var offset = textureName != null ? material.GetTextureOffset(textureName) : Vector2.zero;
        string colorName = First(material, "_Color", "_BaseColor", "_TintColor");
        var color = colorName != null ? material.GetColor(colorName) : Color.white;
        // (Unity's old particle shaders count with half of it)
        if (colorName == "_TintColor") color *= 2f;
        string cullName = First(material, "_Cull", "_CullMode", "_M_CullMode");
        bool bothSides = particles || cullName != null && Mathf.RoundToInt(material.GetFloat(cullName)) == (int)CullMode.Off;
        float cutoff = material.HasProperty("_Cutoff") ? material.GetFloat("_Cutoff") : 0.5f;
        int queue = material.renderQueue;
        bool clear = particles || additive || queue > (int)RenderQueue.GeometryLast;
        bool cut = !clear && (queue >= (int)RenderQueue.AlphaTest || material.GetTag("RenderType", false) == "TransparentCutout");

        material.shader = unlit;
        material.SetTexture("_MainTex", texture);
        material.SetTextureScale("_MainTex", scale);
        material.SetTextureOffset("_MainTex", offset);
        material.SetColor("_Color", color);
        material.SetFloat("_Cutoff", cutoff);
        // (what UniUnlitUtil does, which the app's scripts can't use)
        material.shaderKeywords = null;
        material.SetFloat("_BlendMode", clear ? 2 : cut ? 1 : 0);
        material.SetFloat("_SrcBlend", (float)(clear ? BlendMode.SrcAlpha : BlendMode.One));
        material.SetFloat("_DstBlend", (float)(additive ? BlendMode.One : clear ? BlendMode.OneMinusSrcAlpha : BlendMode.Zero));
        material.SetFloat("_ZWrite", clear ? 0 : 1);
        material.SetFloat("_CullMode", (float)(bothSides ? CullMode.Off : CullMode.Back));
        material.SetOverrideTag("RenderType", clear ? "Transparent" : cut ? "TransparentCutout" : "Opaque");
        if (clear) material.EnableKeyword("_ALPHABLEND_ON");
        else if (cut) material.EnableKeyword("_ALPHATEST_ON");
        if (particles) material.EnableKeyword("_VERTEXCOL_MUL");
        material.renderQueue = queue;
        return true;
    }

    static string First(Material material, params string[] names)
    {
        foreach (var name in names)
            if (material.HasProperty(name)) return name;
        return null;
    }
}
