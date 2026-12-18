using UnityEditor;
using UnityEngine;

// Bakes the caustics flipbook (WaterCausticsBake) into Config/Water/WaterCaustics.asset: a Texture2DArray, R8 linear,
// mipmapped (the mips average intensity, so distant caustics fade to the mean instead of shimmering), repeat-wrapped,
// trilinear. Slice = depthIndex * frames + frame. WaterSystem publishes it as _WaterCausticTex.
//
// Menu: Marching Cubes / Build / Water Caustics (rebakes and overwrites: the asset is derived data, nobody edits it).
// EnsureCaustics() (the WaterLab builder) bakes only when the asset is missing.
public static class WaterCausticsBuilder
{
    public const string AssetPath = WaterSystem.CausticTexturePath;

    [MenuItem("Marching Cubes/Build/Water Caustics")]
    public static void BuildFromMenu()
    {
        var tex = Bake(WaterCausticsBake.Settings.Default);
        Debug.Log(tex != null ? $"[WaterCausticsBuilder] Baked {AssetPath}: {tex.width}^2 x {tex.depth} slices." : "[WaterCausticsBuilder] Bake cancelled.");
    }

    public static Texture2DArray EnsureCaustics()
    {
        var tex = AssetDatabase.LoadAssetAtPath<Texture2DArray>(AssetPath);
        return tex != null ? tex : Bake(WaterCausticsBake.Settings.Default);
    }

    public static Texture2DArray Bake(WaterCausticsBake.Settings s)
    {
        var waves = WaterCausticsBake.MakeWaves(s);
        int res = s.resolution, nd = s.depths.Length, slices = nd * s.frames;
        var tex = new Texture2DArray(res, res, slices, TextureFormat.R8, true, true)
        {
            name = "WaterCaustics", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4,
        };
        var bytes = new byte[res * res];
        try
        {
            for (int f = 0; f < s.frames; f++)
            {
                if (EditorUtility.DisplayCancelableProgressBar("Water caustics", $"Frame {f + 1}/{s.frames}", (float)f / s.frames)) return null;
                var planes = WaterCausticsBake.BakeFrame(s, waves, f);
                for (int d = 0; d < nd; d++)
                {
                    var src = planes[d];
                    for (int i = 0; i < bytes.Length; i++) bytes[i] = WaterCausticsBake.Encode(src[i]);
                    tex.SetPixelData(bytes, 0, d * s.frames + f);
                }
            }
        }
        finally { EditorUtility.ClearProgressBar(); }
        tex.Apply(true, false);

        if (!AssetDatabase.IsValidFolder("Assets/TerrainGen/Config/Water")) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", "Water");
        var existing = AssetDatabase.LoadAssetAtPath<Texture2DArray>(AssetPath);
        if (existing != null)
        {
            EditorUtility.CopySerialized(tex, existing);   // keep the asset's GUID: scenes keep their reference
            Object.DestroyImmediate(tex);
            tex = existing;
            EditorUtility.SetDirty(tex);
        }
        else AssetDatabase.CreateAsset(tex, AssetPath);
        AssetDatabase.SaveAssets();
        return tex;
    }
}
