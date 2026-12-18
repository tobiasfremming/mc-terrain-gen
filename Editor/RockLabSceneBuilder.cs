using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// The rock look scene (rocks Task 7): the SampleScene's world objects (light, volume, player + camera, target,
// terrain manager, plant scatter, grass) copied into a fresh scene on the lab world - seven biome tiles plus a
// gallery tile (RockLabSetup) - and a RockLab root holding the driver. Derived, not hand-edited: regenerate the
// scene with the menu item; the assets below are created once and then belong to the user.
//
// Creates if missing (never overwrites, they are tuned by hand):
//   Config/Rocks/Styles/*, Rock.mat, Sets/*      RockAssetBuilder.Build (Marching Cubes/Build/Rock Assets)
//   Config/RockLab/<Name>Biome.asset            copies of the seven shared biome assets (same terrain fields),
//                                               flora = the biome's plants + its rock species (RockLabSetup.Table)
//                                               and rockClusters on (RockLabSetup.ClustersFor); delete a copy to
//                                               regenerate it with the current table
//   Config/RockLab/RockLabWorld.asset            flat BiomeDensityField, labTiles on, the seven copies as slots
//   Config/RockLab/RockLabWorldConfig.asset      copy of Config/Test/DesertWorldConfig.asset -> RockLabWorld, plants on
// The shared Config/<Name>Biome.asset files are never modified.
//
// Menu: Marching Cubes / Labs / Build RockLab. Requires the SampleScene to be open as the active scene.
public static class RockLabSceneBuilder
{
    const string kScenesFolder = "Assets/TerrainGen/Scenes";
    const string kScenePath = kScenesFolder + "/RockLab.unity";
    const string kLabFolder = "Assets/TerrainGen/Config/RockLab";
    public const string WorldPath = kLabFolder + "/RockLabWorld.asset";
    const string kConfigPath = kLabFolder + "/RockLabWorldConfig.asset";
    const string kSourceWorld = "Assets/TerrainGen/Config/BiomeWorld.asset";
    const string kSourceConfig = "Assets/TerrainGen/Config/Test/DesertWorldConfig.asset";
    const string kStyleFolder = "Assets/TerrainGen/Config/Rocks/Styles";
    const string kSetFolder = "Assets/TerrainGen/Config/Rocks/Sets";

    static readonly string[] kRoots = { "Directional Light", "Global Volume", "Player", "TargetTransform", "Terrain", "PlantScatter", "TerrainGrass" };

    [MenuItem("Marching Cubes/Labs/Build RockLab")]
    public static void BuildFromMenu()
    {
        Debug.Log(Build());
    }

    public static string Build()
    {
        string err = SampleSceneCopy.FindSources(kRoots, out var sources);
        if (err != null) return err;

        RockAssetBuilder.Build();   // styles, Rock.mat, the 32 prototype sets (existing ones left alone)
        var mat = AssetDatabase.LoadAssetAtPath<Material>(RockAssetBuilder.MaterialPath);
        if (mat == null) return "Missing " + RockAssetBuilder.MaterialPath + " (did MarchingCubes/Rock compile?).";

        var log = new System.Text.StringBuilder();
        err = EnsureWorld(log, out var cfg);
        if (err != null) return err;

        var render = SampleSceneCopy.RenderSnapshot.Capture();
        if (!AssetDatabase.IsValidFolder(kScenesFolder)) AssetDatabase.CreateFolder("Assets/TerrainGen", "Scenes");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        var copies = SampleSceneCopy.CopyRoots(scene, sources, kRoots);
        SampleSceneCopy.SetConfig(copies, cfg);
        Vector2 start = RockLabSetup.TileCentre(0);
        SampleSceneCopy.PlacePlayer(copies, new Vector3(start.x, 160f, start.y));   // PlayerBootstrap drops it onto the Desert tile

        var root = new GameObject("RockLab");
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
        var lab = root.AddComponent<RockLab>();
        lab.rockMaterial = mat;
        int n = RockStylePresets.Names.Length;
        lab.styles = new RockStyle[n];
        lab.sets = new RockPrototypeSet[n * 4];
        for (int s = 0; s < n; s++)
        {
            lab.styles[s] = AssetDatabase.LoadAssetAtPath<RockStyle>(kStyleFolder + "/" + RockStylePresets.Names[s] + ".asset");
            for (int c = 0; c < 4; c++) lab.sets[s * 4 + c] = LoadSet(RockStylePresets.Names[s], (RockSizeClass)c);
        }
        copies.Add(root);

        render.ApplyTo(scene, copies);

        EditorSceneManager.SaveScene(scene, kScenePath);
        EditorSceneManager.CloseScene(scene, true);
        AssetDatabase.SaveAssets();
        return "Built " + kScenePath + " <- " + kConfigPath + " (" + (cfg.defaultDensity != null ? cfg.defaultDensity.name : "null")
             + ", plants " + cfg.enablePlants + ")\n" + log;
    }

    static RockPrototypeSet LoadSet(string style, RockSizeClass c) =>
        AssetDatabase.LoadAssetAtPath<RockPrototypeSet>(kSetFolder + "/" + style + "_" + c + ".asset");

    // The lab biome copies, the lab world and its config, each created on first build only.
    static string EnsureWorld(System.Text.StringBuilder log, out WorldConfig cfg)
    {
        cfg = null;
        if (!AssetDatabase.IsValidFolder(kLabFolder)) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", "RockLab");

        var slots = new Biome[RockLabSetup.Table.Length];
        for (int i = 0; i < slots.Length; i++)
        {
            var row = RockLabSetup.Table[i];
            string src = "Assets/TerrainGen/Config/" + row.biome + "Biome.asset";
            string dst = kLabFolder + "/" + row.biome + "Biome.asset";
            var biome = AssetDatabase.LoadAssetAtPath<Biome>(dst);
            if (biome == null)
            {
                if (!AssetDatabase.CopyAsset(src, dst)) return "Could not copy " + src + " to " + dst;
                biome = AssetDatabase.LoadAssetAtPath<Biome>(dst);
                if (biome == null) return "Missing " + dst + " after the copy.";
                int added = RockLabSetup.AddRocks(biome, row, LoadSet);
                EditorUtility.SetDirty(biome);
                log.AppendLine("  " + dst + ": copied, " + added + " rock species added");
            }
            else log.AppendLine("  " + dst + ": exists, left alone");
            slots[i] = biome;
        }

        var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(WorldPath);
        if (world == null)
        {
            world = ScriptableObject.CreateInstance<BiomeDensityField>();
            RockLabSetup.ConfigureWorld(world, slots, AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kSourceWorld));
            AssetDatabase.CreateAsset(world, WorldPath);
            log.AppendLine("  " + WorldPath + ": created");
        }

        cfg = AssetDatabase.LoadAssetAtPath<WorldConfig>(kConfigPath);
        if (cfg == null)
        {
            if (!AssetDatabase.CopyAsset(kSourceConfig, kConfigPath)) return "Could not copy " + kSourceConfig + " to " + kConfigPath;
            cfg = AssetDatabase.LoadAssetAtPath<WorldConfig>(kConfigPath);
            cfg.defaultDensity = world;   // used directly: a flat world, not wrapped in a PlanetField
            cfg.useGlobe = false;
            cfg.planetField = null;
            cfg.enablePlants = true;
            EditorUtility.SetDirty(cfg);
            log.AppendLine("  " + kConfigPath + ": created");
        }
        AssetDatabase.SaveAssets();
        return cfg != null ? null : "Missing " + kConfigPath;
    }
}
