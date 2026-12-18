using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// The water look scene (Task 10b): the SampleScene's world objects (light, volume, player + camera, target,
// terrain manager, grass; no plant scatter) copied into a fresh scene on a FLAT world - a copy of
// Config/BiomeWorld.asset used directly as the WorldConfig's defaultDensity (not wrapped in a PlanetField),
// carving only the lake basins of Config/WaterLab/WaterLabCaves.asset (caves Task 4c; no tunnels) - plus a Water root holding the WaterSystem, the WaterRipples sources and the WaterLab, which places the water on the
// generated terrain at Play. Derived, not hand-edited: regenerate with the menu item.
//
// Creates if missing (never overwrites, they are tuned by hand):
//   Config/WaterLab/WaterLabWorld.asset        copy of Config/BiomeWorld.asset
//   Config/WaterLab/WaterLabWorldConfig.asset  copy of Config/Test/WorldConfig_Flat.asset -> WaterLabWorld, flat, no plants
//   Config/Water/SurfaceLake.asset, CaveLake.asset, Ocean.asset (WaterAssetBuilder; Ocean: the sea, Task 12c)
//   Config/WaterLab/WaterLabCaves.asset        CaveAssetBuilder: the lab's lake basins; the world's `caves` is set to it if empty
//
// Poured water (Task 12d): one WaterPourSource child per carved basin of Config/WaterLab/WaterLabCaves.asset
// (CaveSettings.lakeBasins, caves Task 4c), listed in WaterLab.pourSources. Classified by size: sea (Ocean, poured
// twice its capacity so it finds its real rim and spills on), black pool (CaveLake, the smallest small basin),
// lake and ponds (SurfaceLake, 60 % of capacity, flatFloor included). Each source sits inside its basin on the shore
// along the smaller yawed semi-axis and samples only a padded box around the basin. Without basins: three default
// sources, and the water simply finds what it finds (WaterLab logs it).
//
// Menu: Marching Cubes / Labs / Build WaterLab. Requires the SampleScene to be open as the active scene.
public static class WaterLabSceneBuilder
{
    const string kScenesFolder = "Assets/TerrainGen/Scenes";
    const string kScenePath = kScenesFolder + "/WaterLab.unity";
    const string kLabFolder = "Assets/TerrainGen/Config/WaterLab";
    public const string WorldPath = kLabFolder + "/WaterLabWorld.asset";
    const string kConfigPath = kLabFolder + "/WaterLabWorldConfig.asset";
    const string kSourceWorld = "Assets/TerrainGen/Config/BiomeWorld.asset";
    const string kSourceConfig = "Assets/TerrainGen/Config/Test/WorldConfig_Flat.asset";

    static readonly string[] kRoots = { "Directional Light", "Global Volume", "Player", "TargetTransform", "Terrain", "TerrainGrass" };

    [MenuItem("Marching Cubes/Labs/Build WaterLab")]
    public static void BuildFromMenu()
    {
        Debug.Log(Build());
    }

    public static string Build()
    {
        string err = SampleSceneCopy.FindSources(kRoots, out var sources);
        if (err != null) return err;

        err = EnsureWorld(out var cfg);
        if (err != null) return err;
        // the drainage (water Task 13): baked once if missing (Marching Cubes/Build/Hydrology (WaterLab) rebakes)
        var hydro = AssetDatabase.LoadAssetAtPath<HydrologyAsset>(HydrologyBuilder.LabAssetPath);
        if (hydro == null) hydro = HydrologyBuilder.BuildLab();
        WaterAssetBuilder.EnsurePresets(out var surfaceLake, out var caveLake);
        var ocean = WaterAssetBuilder.EnsureOcean();
        var shader = Shader.Find("MarchingCubes/Water");
        if (shader == null) return "Shader MarchingCubes/Water not found (Shaders/Water/Water.shader).";

        var render = SampleSceneCopy.RenderSnapshot.Capture();
        if (!AssetDatabase.IsValidFolder(kScenesFolder)) AssetDatabase.CreateFolder("Assets/TerrainGen", "Scenes");
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        var copies = SampleSceneCopy.CopyRoots(scene, sources, kRoots);
        SampleSceneCopy.SetConfig(copies, cfg);
        SampleSceneCopy.PlacePlayer(copies, new Vector3(0f, 160f, 0f));   // WaterLab moves the player to the lake on Play

        var root = new GameObject("Water");
        UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(root, scene);
        var system = root.AddComponent<WaterSystem>();
        system.waterShader = shader;
        system.underwaterShader = Shader.Find("MarchingCubes/WaterUnderwater");   // the fog quad (on demand)
        system.causticTexture = WaterCausticsBuilder.EnsureCaustics();   // the baked flipbook (bakes once if missing)
        root.AddComponent<WaterRipples>();
        var lab = root.AddComponent<WaterLab>();
        lab.surfaceLake = surfaceLake;
        lab.caveLake = caveLake;
        lab.ocean = ocean;   // the sea (key 3)
        // the water field (unified water sim, Phase 1): on by default, the old water stays one toggle away
        lab.useWaterField = true;
        lab.waterFieldSim = AssetDatabase.LoadAssetAtPath<ComputeShader>(WaterFieldDebugRenderer.SimPath);
        lab.waterFieldColumns = AssetDatabase.LoadAssetAtPath<ComputeShader>(WaterFieldDebugRenderer.ColumnsPath);
        lab.waterFieldShader = Shader.Find(WaterFieldDebugRenderer.ShaderName);
        string pours = hydro != null && hydro.lakes.Count > 0 ? AddHydrologyPours(root, lab, hydro, surfaceLake, ocean)
                                                              : AddPours(root, lab, surfaceLake, caveLake, ocean);
        if (hydro != null) pours += "; " + AddRiversAndGeysers(root, lab, hydro, surfaceLake);
        copies.Add(root);

        render.ApplyTo(scene, copies);

        EditorSceneManager.SaveScene(scene, kScenePath);
        EditorSceneManager.CloseScene(scene, true);
        AssetDatabase.SaveAssets();
        return "Built " + kScenePath + " <- " + kConfigPath + " (" + (cfg.defaultDensity != null ? cfg.defaultDensity.name : "null")
             + ", globe " + cfg.useGlobe + ", plants " + cfg.enablePlants + "); " + pours;
    }

    // ---- hydrology (water Task 13): lakes where the terrain holds water, rivers, falls, geysers ---------------

    // One pour source per baked lake, at its pit: twice the lake's volume, so it fills to its real spill level
    // (on the carved terrain) and the rest runs on. Seas (a semi-axis >= kSeaRadius, the largest only) get Ocean.
    static string AddHydrologyPours(GameObject root, WaterLab lab, HydrologyAsset h, WaterPreset lake, WaterPreset sea)
    {
        lab.pourSources.Clear();
        int seaIndex = -1;
        for (int i = 0; i < h.lakes.Count; i++)
            if (h.lakes[i].radii.x >= kSeaRadius && (seaIndex < 0 || h.lakes[i].area > h.lakes[seaIndex].area)) seaIndex = i;
        int ponds = 0;
        for (int i = 0; i < h.lakes.Count; i++)
        {
            var l = h.lakes[i];
            bool isSea = i == seaIndex;
            var go = new GameObject(isSea ? "Pour: Sea" : "Pour: Lake " + (++ponds));
            go.transform.SetParent(root.transform, false);
            go.transform.position = l.pit;
            var src = go.AddComponent<WaterPourSource>();
            src.preset = isSea ? sea : lake;
            src.volume = (l.full ? 2f : 1f) * l.volume;   // a capped lake (deep closed basin) is poured to its capped level only
            float rMax = Mathf.Max(l.radii.x, l.radii.y), rMin = Mathf.Max(1f, Mathf.Min(l.radii.x, l.radii.y));
            src.gridSize = 2f * (Vector2.Distance(new Vector2(l.pit.x, l.pit.z), l.centre) + rMax) + 80f;
            src.gridCellSize = Mathf.Clamp(rMin / 8f, 1f, 4f);
            src.fineCellSize = Mathf.Clamp(rMin / 12f, 0.5f, 2f);
            src.maxLakes = isSea ? 2 : 1;
            lab.pourSources.Add(src);
        }
        foreach (var p in h.pools)
        {
            if (p.kind != "vent") continue;
            var go = new GameObject("Pour: Geyser vent");
            go.transform.SetParent(root.transform, false);
            go.transform.position = p.floor;
            var src = go.AddComponent<WaterPourSource>();
            src.preset = lake;
            src.volume = 0.8f * Mathf.PI * p.radius * p.radius * p.depth;
            src.gridSize = 8f * p.radius + 20f;
            src.gridCellSize = 0.5f;
            src.fineCellSize = 0.4f;
            src.maxLakes = 1;
            lab.pourSources.Add(src);
        }
        return $"{lab.pourSources.Count} pour source(s) from the hydrology ({h.lakes.Count} lakes)";
    }

    static string AddRiversAndGeysers(GameObject root, WaterLab lab, HydrologyAsset h, WaterPreset preset)
    {
        var rivers = root.AddComponent<WaterRivers>();
        rivers.hydrology = h;
        rivers.preset = preset;
        rivers.streamShader = Shader.Find("MarchingCubes/WaterStream");
        rivers.fallShader = Shader.Find("MarchingCubes/WaterFall");
        rivers.rockStyle = AssetDatabase.LoadAssetAtPath<RockStyle>("Assets/TerrainGen/Config/Rocks/Styles/WindRounded.asset");   // water-rounded boulders
        rivers.rockMaterial = AssetDatabase.LoadAssetAtPath<Material>(RockPrototypeSet.RockMaterialPath);
        lab.rivers = rivers;
        lab.geysers.Clear();
        int n = 0;
        foreach (var p in h.pools)
        {
            if (p.kind != "vent") continue;
            var go = new GameObject("Geyser " + (++n));
            go.transform.SetParent(root.transform, false);
            go.transform.position = p.floor + Vector3.up * p.depth;
            var g = go.AddComponent<WaterGeyser>();
            g.seed = n;
            g.ventRadius = 0.5f * p.radius;
            lab.geysers.Add(g);
        }
        return $"{h.rivers.Count} rivers, {h.falls.Count} waterfalls, {n} geyser(s)";
    }

    // ---- poured water (Task 12d) ---------------------------------------------------------------------------

    public const string LabCavesPath = CaveAssetBuilder.WaterLabCavesPath;

    // Lakes, ponds and the pool: 60 % of the bowl's capacity (they stay lakes, not brim-full). Sea: twice its
    // capacity - the water finds the basin's real rim (the rim follows the uncarved ground, so it may sit lower on
    // one side), and fill-spill-merge sends the rest on downhill.
    const float kLakeFill = 0.6f, kSeaPour = 2f;
    const float kOnSlope = 0.6f;     // the source: this fraction of the smaller semi-axis out from the centre, along it
    const float kSeaRadius = 40f;    // the largest basin is the sea (Ocean) if a semi-axis is this long (m): 2x the lake's
                                     // 20 m, under the caves selector's smallest fallback sea (55 x 40)
    const float kPoolRadius = 9f;    // the black pool (CaveLake) must be under this (m) ...
    const float kPoolDistinct = 0.75f;   // ... and at most this fraction of the next smallest basin's size (else it is a pond)

    // Without carved basins: the lake from the hillside by the spawn, the pool nearby, the sea at the lowest
    // ground of the old sea square (startAtLowest).
    static readonly Vector3 kDefaultLake = new Vector3(20f, 0f, 10f), kDefaultPool = new Vector3(-90f, 0f, 70f), kDefaultSea = new Vector3(800f, 0f, 0f);
    const float kDefaultLakeVolume = 1500f, kDefaultPoolVolume = 120f, kDefaultSeaVolume = 250000f;

    // One pour source per carved basin of WaterLabCaves.asset (CaveSettings.lakeBasins, caves Task 4c), classified by
    // size (Classify): at most one sea (the largest basin, if a semi-axis is >= kSeaRadius; Ocean), the next largest
    // is the lake, the black pool (CaveLake) is the smallest basin only if it is explicitly small and distinctly
    // smaller than the rest, and everything else is a pond (SurfaceLake). Each source's ground grid is a box
    // padded around its basin - the basins are known, so there is no need to sample a big square. Without basins
    // the three default sources. Logs each basin.
    static string AddPours(GameObject root, WaterLab lab, WaterPreset lake, WaterPreset pool, WaterPreset sea)
    {
        lab.pourSources.Clear();
        WaterPourSource Make(string name, WaterPreset preset)
        {
            var go = new GameObject(name);
            go.transform.SetParent(root.transform, false);
            var src = go.AddComponent<WaterPourSource>();
            src.preset = preset;
            lab.pourSources.Add(src);
            return src;
        }

        var caves = AssetDatabase.LoadAssetAtPath<CaveSettings>(LabCavesPath);
        var basins = new List<LakeBasinDesc>();
        if (caves != null && caves.lakeBasins != null)
            foreach (var d in caves.lakeBasins)
                if (d.radii.x >= 0.5f && d.radii.y >= 0.5f && d.depth >= 0.05f) basins.Add(d);   // CaveNetwork's own skip rule
        if (basins.Count == 0)
        {
            var l = Make("Pour: Lake", lake); Set(l, kDefaultLake, kDefaultLakeVolume); l.gridSize = 400f; l.gridCellSize = 2f;
            var p = Make("Pour: Pool", pool); Set(p, kDefaultPool, kDefaultPoolVolume); p.gridSize = 300f; p.gridCellSize = 1.5f; p.fineCellSize = 0.5f;
            var s = Make("Pour: Sea", sea); Set(s, kDefaultSea, kDefaultSeaVolume); s.fineCellSize = 2f; s.maxLakes = 2;
            s.startAtLowest = true; s.lowestSearchRadius = 300f;
            return "3 pour sources at the default spots (" + (caves == null ? "no " + LabCavesPath : "no lake basins in " + LabCavesPath) + ")";
        }

        var roles = Classify(basins);   // sorts largest first
        int ponds = 0;
        for (int i = 0; i < basins.Count; i++)
        {
            var b = basins[i];
            float rMax = Mathf.Max(b.radii.x, b.radii.y), rMin = Mathf.Min(b.radii.x, b.radii.y);
            var r = roles[i];
            bool isSea = r == BasinRole.Sea, isPool = r == BasinRole.Pool;
            string role = r == BasinRole.Pond ? "Pond " + (++ponds) : r.ToString();
            var src = Make("Pour: " + role, isSea ? sea : isPool ? pool : lake);
            float cap = Capacity(b), factor = isSea ? kSeaPour : kLakeFill;
            Set(src, SourcePoint(b), factor * cap);
            // the ground grid: the basin plus a margin for the shore and the first spill (the sea's overflow drains
            // off its box), cells ~1/8 of the smaller semi-axis
            float pad = Mathf.Max(25f, 0.5f * rMax);
            src.gridSize = 2f * (rMax + pad);
            src.gridCellSize = Mathf.Clamp(rMin / 8f, 0.75f, 4f);
            src.fineCellSize = Mathf.Clamp(rMin / 12f, 0.5f, 2f);
            src.maxLakes = isSea ? 2 : 1;
            Debug.Log($"[WaterLabSceneBuilder] {role} basin at {b.position}: radii {b.radii}, depth {b.depth}, yaw {b.yaw}, flatFloor {b.flatFloor} " +
                      $"-> capacity ~{cap:F0} m3; pour {src.volume:F0} m3 ({factor:0.#}x) at {src.transform.position}; own ground box {src.gridSize:F0} m " +
                      $"at {src.gridCellSize:F2} m ({src.OwnColumns} columns), fine cell {src.fineCellSize:F2} m.");
        }

        // the ground grids Play will sample (the same plan WaterLab makes), so the column counts here are the real ones
        long total = 0;
        foreach (var g in WaterPourSource.PlanGrids(lab.pourSources, lab.sharedGridMaxCells))
        {
            total += g.Columns;
            if (g.grid != null)
                Debug.Log($"[WaterLabSceneBuilder] Shared ground grid: {string.Join(", ", g.members.ConvertAll(m => m.name))} - {g.Columns} columns " +
                          $"at {g.grid.cellSize:F2} m (apart they would be {g.ownColumns}).");
        }
        Debug.Log($"[WaterLabSceneBuilder] Basins: {string.Join(", ", lab.pourSources.ConvertAll(m => m.name.Substring(6)))}; " +
                  $"{total} ground columns to sample on Play.");
        return $"{basins.Count} pour source(s), one per carved basin of {LabCavesPath}";
    }

    public enum BasinRole { Sea, Lake, Pond, Pool }

    // Roles for `basins`, which it sorts largest first (by rx * rz): the largest is the Sea if a semi-axis is at least
    // kSeaRadius (one sea at most); the largest of the rest is the Lake; the smallest is the Pool only if it is under
    // kPoolRadius, at most kPoolDistinct of the next smallest basin's size, and not the lake (so when the selector
    // placed no pool, the smallest pond stays a pond); the rest are Ponds.
    public static BasinRole[] Classify(List<LakeBasinDesc> basins)
    {
        basins.Sort((a, b) => (b.radii.x * b.radii.y).CompareTo(a.radii.x * a.radii.y));
        int n = basins.Count;
        var roles = new BasinRole[n];
        if (n == 0) return roles;
        float RMax(int i) => Mathf.Max(basins[i].radii.x, basins[i].radii.y);
        int k = 0;
        if (RMax(0) >= kSeaRadius) roles[k++] = BasinRole.Sea;
        if (k < n) roles[k++] = BasinRole.Lake;
        for (int i = k; i < n; i++) roles[i] = BasinRole.Pond;
        int last = n - 1;
        if (last >= k && RMax(last) < kPoolRadius && RMax(last) <= kPoolDistinct * RMax(last - 1))
            roles[last] = BasinRole.Pool;
        return roles;
    }

    static void Set(WaterPourSource s, Vector3 at, float volume)
    {
        s.transform.position = at;
        s.volume = volume;
    }

    // Where a basin's source goes: inside the bowl on its shore, kOnSlope of the smaller semi-axis out from the
    // centre along that (yawed) axis - the axes as CaveNetwork.MakeBasin builds them (CaveSdf.Basis of up, turned by
    // yaw). The lab is flat: up = +Y.
    public static Vector3 SourcePoint(in LakeBasinDesc b)
    {
        CaveSdf.Basis(Vector3.up, out Vector3 t1, out Vector3 t2);
        float yaw = b.yaw * Mathf.Deg2Rad, c = Mathf.Cos(yaw), sn = Mathf.Sin(yaw);
        Vector3 e1 = t1 * c + t2 * sn, e2 = t2 * c - t1 * sn;   // local x (radii.x), local z (radii.y)
        Vector3 axis = b.radii.y < b.radii.x ? e2 : e1;
        return b.position + axis * (kOnSlope * Mathf.Min(b.radii.x, b.radii.y));
    }

    // The bowl's volume below its rim: depth(t) = depth for t < flatFloor, then depth * (1 - smootherstep) from the
    // flat bed to the rim (t = the elliptic radius, 0..1). V = 2 pi rx rz depth * integral of f(t) t dt (midpoint
    // rule). flatFloor 0: 0.898 rx rz d; 0.5: ~1.8 rx rz d. Floor noise and the rim's tilt are ignored: the pour
    // finds the real rim.
    public static float Capacity(in LakeBasinDesc b)
    {
        float ff = Mathf.Clamp(b.flatFloor, 0f, 0.9f);
        const int n = 512;
        double sum = 0;
        for (int i = 0; i < n; i++)
        {
            float t = (i + 0.5f) / n;
            float f = 1f;
            if (t > ff)
            {
                float u = (t - ff) / (1f - ff);
                f = 1f - u * u * u * (u * (u * 6f - 15f) + 10f);
            }
            sum += f * t / n;
        }
        return (float)(2.0 * System.Math.PI * b.radii.x * b.radii.y * b.depth * sum);
    }

    // The flat lab world and its config, created on first build only.
    static string EnsureWorld(out WorldConfig cfg)
    {
        cfg = null;
        if (!AssetDatabase.IsValidFolder(kLabFolder)) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", "WaterLab");

        if (AssetDatabase.LoadAssetAtPath<DensityField>(WorldPath) == null && !AssetDatabase.CopyAsset(kSourceWorld, WorldPath))
            return "Could not copy " + kSourceWorld + " to " + WorldPath;
        var world = AssetDatabase.LoadAssetAtPath<DensityField>(WorldPath);
        CaveAssetBuilder.EnsureWaterLabBasins();   // carved basins (caves Task 4c)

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
            AssetDatabase.SaveAssets();
        }
        return cfg != null ? null : "Missing " + kConfigPath;
    }
}
