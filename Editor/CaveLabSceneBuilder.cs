using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// The cave look scene (caves Task 4b): the SampleScene's world objects (light, volume, player + camera, target,
// terrain manager, grass; no plants) copied into a fresh scene on a FLAT generated world - a copy of
// Config/BiomeWorld.asset (all its biomes, Dolomite included, for cliffs) used directly as the WorldConfig's
// defaultDensity, with `caves` = Config/CaveSettings.asset - plus a CaveLab root holding the driver. Derived, not
// hand-edited: regenerate the scene with the menu item. The shared world assets are never modified.
//
// Creates if missing (never overwrites, they are tuned by hand):
//   Config/CaveLab/CaveLabWorld.asset        copy of Config/BiomeWorld.asset; `caves` set to CaveSettings.asset
//   Config/CaveLab/CaveLabWorldConfig.asset  copy of Config/Test/WorldConfig_Flat.asset -> CaveLabWorld, flat, no plants
// An existing CaveLabWorld.asset with no `caves` gets CaveSettings.asset.
//
// Menu: Marching Cubes / Labs / Build CaveLab. Requires the SampleScene to be open as the active scene.
public static class CaveLabSceneBuilder
{
    const string kScenesFolder = "Assets/TerrainGen/Scenes";
    const string kScenePath = kScenesFolder + "/CaveLab.unity";
    const string kLabFolder = "Assets/TerrainGen/Config/CaveLab";
    public const string WorldPath = kLabFolder + "/CaveLabWorld.asset";
    const string kConfigPath = kLabFolder + "/CaveLabWorldConfig.asset";
    const string kSourceWorld = "Assets/TerrainGen/Config/BiomeWorld.asset";
    const string kSourceConfig = "Assets/TerrainGen/Config/Test/WorldConfig_Flat.asset";
    const string kCavesPath = "Assets/TerrainGen/Config/CaveSettings.asset";

    static readonly string[] kRoots = { "Directional Light", "Global Volume", "Player", "TargetTransform", "Terrain", "TerrainGrass" };

    [MenuItem("Marching Cubes/Labs/Build CaveLab")]
    public static void BuildFromMenu()
    {
        Debug.Log(Build());
    }

    public static string Build()
    {
        string err = SampleSceneCopy.FindSources(kRoots, out var sources);
        if (err != null) return err;

        err = EnsureWorld(out var cfg, out var caves);
        if (err != null) return err;

        var render = SampleSceneCopy.RenderSnapshot.Capture();
        if (!AssetDatabase.IsValidFolder(kScenesFolder)) AssetDatabase.CreateFolder("Assets/TerrainGen", "Scenes");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        var copies = SampleSceneCopy.CopyRoots(scene, sources, kRoots);
        SampleSceneCopy.SetConfig(copies, cfg);
        SampleSceneCopy.PlacePlayer(copies, new Vector3(0f, 160f, 0f));   // CaveLab moves the player into the nearest cavern on Play

        var root = new GameObject("CaveLab");
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
        var lab = root.AddComponent<CaveLab>();
        lab.caves = caves;
        WaterAssetBuilder.EnsurePresets(out _, out lab.caveLake);   // Task 7C: the cavern lakes' water
        lab.dripstoneMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/TerrainGen/Config/Rocks/Rock.mat");   // Task 7D
        lab.crystalMaterial = AssetDatabase.LoadAssetAtPath<Material>("Assets/TerrainGen/Config/CaveCrystal.mat");   // the crystal cave's tuned quartz
        // the water field (unified water sim, Phase 1): on by default, the old water stays one toggle away
        lab.useWaterField = true;
        lab.waterFieldSim = AssetDatabase.LoadAssetAtPath<ComputeShader>(WaterFieldDebugRenderer.SimPath);
        lab.waterFieldColumns = AssetDatabase.LoadAssetAtPath<ComputeShader>(WaterFieldDebugRenderer.ColumnsPath);
        lab.waterFieldShader = Shader.Find(WaterFieldDebugRenderer.ShaderName);
        copies.Add(root);

        render.ApplyTo(scene, copies);

        EditorSceneManager.SaveScene(scene, kScenePath);
        EditorSceneManager.CloseScene(scene, true);
        AssetDatabase.SaveAssets();
        return "Built " + kScenePath + " <- " + kConfigPath + " (" + (cfg.defaultDensity != null ? cfg.defaultDensity.name : "null")
             + ", globe " + cfg.useGlobe + ", plants " + cfg.enablePlants + ", caves " + (caves != null ? caves.name : "null") + ")";
    }

    static string EnsureWorld(out WorldConfig cfg, out CaveSettings caves)
    {
        cfg = null;
        caves = AssetDatabase.LoadAssetAtPath<CaveSettings>(kCavesPath);
        if (caves == null) { CaveAssetBuilder.Build(); caves = AssetDatabase.LoadAssetAtPath<CaveSettings>(kCavesPath); }
        if (caves == null) return "Missing " + kCavesPath + " (menu Marching Cubes/Build/Cave Assets).";

        if (!AssetDatabase.IsValidFolder(kLabFolder)) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", "CaveLab");
        if (AssetDatabase.LoadAssetAtPath<DensityField>(WorldPath) == null && !AssetDatabase.CopyAsset(kSourceWorld, WorldPath))
            return "Could not copy " + kSourceWorld + " to " + WorldPath;
        var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(WorldPath);
        if (world == null) return WorldPath + " is not a BiomeDensityField (is " + kSourceWorld + "?).";
        if (world.caves == null)
        {
            world.caves = caves;
            EditorUtility.SetDirty(world);
        }

        cfg = AssetDatabase.LoadAssetAtPath<WorldConfig>(kConfigPath);
        if (cfg == null)
        {
            if (!AssetDatabase.CopyAsset(kSourceConfig, kConfigPath)) return "Could not copy " + kSourceConfig + " to " + kConfigPath;
            cfg = AssetDatabase.LoadAssetAtPath<WorldConfig>(kConfigPath);
            cfg.defaultDensity = world;   // used directly: a flat world, not wrapped in a PlanetField
            cfg.useGlobe = false;
            cfg.planetField = null;
            cfg.enablePlants = false;
            EditorUtility.SetDirty(cfg);
        }
        AssetDatabase.SaveAssets();
        return cfg != null ? null : "Missing " + kConfigPath;
    }
}
