using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;

/// <summary>
/// Names of models and dances in Japanese, Chinese or Korean. The fonts the menus' font falls back on have taller lines than
/// it does: a label with such a character didn't fit its one line any more and stayed empty. And they have only some of the
/// characters: a font of the system's is used for the others (drawn as they are needed).
/// </summary>
static class FontFallback
{
    static readonly string[] Families =
    {
        "Noto Sans CJK JP", "Noto Sans JP", "Source Han Sans JP", "Source Han Sans", "IPAexGothic", "IPAGothic", "TakaoPGothic",
        "VL PGothic", "M PLUS 1p", "Noto Sans CJK SC", "WenQuanYi Micro Hei", "WenQuanYi Zen Hei", "Droid Sans Fallback",
    };

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Install()
    {
        // (in the editor this would change the font assets themselves)
        var bundled = TMP_Settings.defaultFontAsset != null ? TMP_Settings.defaultFontAsset.fallbackFontAssetTable : null;
        if (bundled != null && !Application.isEditor)
            foreach (var font in bundled)
                if (font != null) MatchLines(font);

        var installed = new HashSet<string>(Font.GetOSInstalledFontNames());
        foreach (string family in Families.Where(installed.Contains))
        {
            var font = TMP_FontAsset.CreateFontAsset(family, "Regular", 48);
            if (font == null) continue;
            font.name = family + " (fallback)";
            font.hideFlags = HideFlags.DontSave;
            MatchLines(font);
            TMP_Settings.fallbackFontAssets ??= new List<TMP_FontAsset>();
            TMP_Settings.fallbackFontAssets.Add(font);
            return;
        }
        Debug.Log("[FontFallback] No Japanese font found (for example Noto Sans CJK): such names are missing from the menus.");
    }

    /// <summary>Lines as high as those of the menus' font (Liberation Sans).</summary>
    static void MatchLines(TMP_FontAsset font)
    {
        var face = font.faceInfo;
        face.ascentLine = face.pointSize * 0.905f;
        face.descentLine = face.pointSize * -0.212f;
        face.lineHeight = face.pointSize * 1.15f;
        font.faceInfo = face;
    }
}
