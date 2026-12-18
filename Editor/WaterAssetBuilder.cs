using UnityEditor;
using UnityEngine;

// Creates the water presets (Config/Water/SurfaceLake.asset, CaveLake.asset, Ocean.asset) if they are missing. Existing
// assets are never overwritten: they are tuned by hand. Also called by the WaterLab scene builder.
//
// Menu: Marching Cubes / Build / Water Assets.
public static class WaterAssetBuilder
{
    public const string Folder = "Assets/TerrainGen/Config/Water";
    public const string SurfaceLakePath = Folder + "/SurfaceLake.asset";
    public const string CaveLakePath = Folder + "/CaveLake.asset";
    public const string OceanPath = Folder + "/Ocean.asset";

    [MenuItem("Marching Cubes/Build/Water Assets")]
    public static void BuildFromMenu()
    {
        EnsurePresets(out var surface, out var cave);
        var ocean = EnsureOcean();
        Debug.Log("[WaterAssetBuilder] " + AssetDatabase.GetAssetPath(surface) + ", " + AssetDatabase.GetAssetPath(cave) + ", " + AssetDatabase.GetAssetPath(ocean));
    }

    public static void EnsurePresets(out WaterPreset surfaceLake, out WaterPreset caveLake)
    {
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", "Water");

        // An open-air lake: clear (the bed and its caustics read at 1-2 m), absorbs red a little first, clear and
        // neutral in the shallows, dark green-teal in depth, lively ripples, full reflection.
        surfaceLake = Ensure(SurfaceLakePath, p =>
        {
            // red absorbed first, but only a little more than green and blue (0.09 vs 0.035 per m): shallow water stays
            // clear and neutral, deep water drifts green-teal rather than blue (user, 2026-12-16: "a little too blue")
            // (2026-12-17 stopgap tune, kept: absorption (0.16, 0.07, 0.06), normals 0.5, reflection 0.85) plus turbidity:
            // suspended particles (0.35 / m) make even 1 m read as water, soft and slightly milky; visibility ~6 m
            p.absorption = new Vector3(0.16f, 0.07f, 0.06f);
            p.turbidity = 0.35f;
            p.turbidityColor = new Color(0.10f, 0.20f, 0.14f, 1f);
            // linear: deep colour = scatter x (ambient SH + sun up-term); WaterLab's light is ~(0.367, 0.436, 0.552),
            // so deep water ~ (0.025, 0.085, 0.07): a dark green-teal from above and the same dim far fog underwater
            // (was (0.054, 0.18, 0.16) -> (0.02, 0.08, 0.09), which read a little too blue)
            p.scatterColor = new Color(0.068f, 0.195f, 0.127f, 1f);
            p.normalStrength = 0.5f;
            p.reflectionStrength = 0.85f;
            p.refractionStrength = 0.025f;
            p.shoreFade = 0.6f;
            p.normalTiling = 6f;
            p.flowSpeed = 0.15f;
            p.causticStrength = 1.4f;
        });

        // Clear, black underground water: strong absorption (clear over the first ~0.3 m at the shore, black
        // by ~3 m), almost no scatter, nearly still.
        caveLake = Ensure(CaveLakePath, p =>
        {
            // clear black-green (caves round): visible a few metres down where the lantern lights it; no sky light
            p.absorption = new Vector3(0.5f, 0.28f, 0.32f);
            p.scatterColor = new Color(0.02f, 0.06f, 0.045f, 1f);
            p.foamStrength = 0.15f;   // still water: a faint line
            p.normalStrength = 0.45f;   // the drip ripples and a slow flow keep it moving: not a black disc
            p.reflectionStrength = 0.8f;
            p.refractionStrength = 0.015f;
            p.shoreFade = 0.3f;
            p.normalTiling = 4f;
            p.flowSpeed = 0.16f;   // as lively as the surface lakes (0.15): still water still drifts
        });
        AssetDatabase.SaveAssets();
    }

    // The sea (Task 12c): the swell of WaterOcean on, absorption and scatter from the original shader's sigma
    // (0.18, 0.06, 0.03) and deepColor (0.02, 0.18, 0.28) divided by WaterLab's in-scatter light per channel (our
    // scatter is multiplied by the light, ~(0.367, 0.436, 0.552)). The swell carries the shape, so the detail normals are
    // weaker and larger than a lake's.
    public static WaterPreset EnsureOcean()
    {
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", "Water");
        var ocean = Ensure(OceanPath, p =>
        {
            p.absorption = new Vector3(0.18f, 0.06f, 0.03f);
            // linear: the original's deepColor (0.02, 0.18, 0.28) IS its deep radiance (no light term); ours is
            // multiplied by the in-scatter light (ambient SH + sun up-term, ~(0.367, 0.436, 0.552) in WaterLab), so the
            // same look is deepColor / light per channel
            p.scatterColor = new Color(0.054f, 0.41f, 0.51f, 1f);
            p.turbidity = 0.03f;   // a trace: stays deep teal
            p.foamStrength = 0.8f;
            p.turbidityColor = new Color(0.05f, 0.30f, 0.36f, 1f);
            p.normalStrength = 0.2f;
            p.reflectionStrength = 1f;
            p.refractionStrength = 0.03f;
            p.shoreFade = 1f;
            p.normalTiling = 9f;
            p.flowSpeed = 0.25f;
            p.causticStrength = 1f;
            p.swellHeight = 1.2f;
            p.swellWavelength = 12f;
            p.swellDrag = 0.36f;
            p.swellSpeed = 1.9f;
            p.swellIterVertex = 12;
            p.swellIterNormal = 36;
        });
        AssetDatabase.SaveAssets();
        return ocean;
    }

    static WaterPreset Ensure(string path, System.Action<WaterPreset> init)
    {
        var existing = AssetDatabase.LoadAssetAtPath<WaterPreset>(path);
        if (existing != null) return existing;
        var p = ScriptableObject.CreateInstance<WaterPreset>();
        init(p);
        AssetDatabase.CreateAsset(p, path);
        return p;
    }
}
