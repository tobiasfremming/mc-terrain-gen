using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

// Creates the cave settings assets. Never overwrites a hand-tuned asset:
//   Config/CaveSettings.asset            the Design defaults (CaveSettings' field initialisers)
//   Config/WaterLab/WaterLabCaves.asset  lake basins only (Task 4c): tunnels, caverns, ramps and
//                                        skylights off; the basins chosen by SelectWaterLabBasins
// and points Config/WaterLab/WaterLabWorld.asset's `caves` at WaterLabCaves if it has none.
//
// The WaterLab basins are data in WaterLabCaves.asset (lakeBasins), chosen automatically and
// deterministically on the uncarved lab terrain round the player spawn (fix round 1: the hand-picked
// lake and pool sat on hillsides and drained). Menus:
//   Marching Cubes/Build/Cave Assets               creates what is missing; an asset still holding the
//                                                  old hand-picked layout is re-selected (undoable)
//   Marching Cubes/Build/Reselect WaterLab Basins  re-runs the selection on the current terrain (undoable)
public static class CaveAssetBuilder
{
    const string kPath = "Assets/TerrainGen/Config/CaveSettings.asset";
    public const string WaterLabCavesPath = "Assets/TerrainGen/Config/WaterLab/WaterLabCaves.asset";

    // PlayerBootstrap drops the player at (0, ~38, 0) in the flat lab.
    public static readonly Vector2 WaterLabSpawn = Vector2.zero;

    const float kMaxSlopeDeg = 8f;
    const float kPreferredMargin = 0.5f;   // prefer bowls that hold at least half their depth
    // Two ground grids: a fine one for the small basins (all within 250 m), a
    // coarse one out to the sea's search radius (the sea is the big feature:
    // nearer is preferred, but it must exist; WaterLab's keys travel to it).
    const float kGridHalf = 400f, kGridCell = 6f;
    const float kSeaDistance = 1200f, kSeaGridHalf = 1420f, kSeaGridCell = 12f;

    // Size classes, placed in this order, nearest to the spawn first.
    static readonly LakeBasinSiteSelector.SizeClass[] kClasses =
    {
        new LakeBasinSiteSelector.SizeClass { name = "lake", radii = new Vector2(20f, 15f), depth = 4f, flatFloor = 0f, floorNoise = 0.3f, maxDistance = 250f, count = 1 },
        new LakeBasinSiteSelector.SizeClass { name = "pond", radii = new Vector2(7.5f, 7.5f), depth = 2.5f, flatFloor = 0f, floorNoise = 0.2f, maxDistance = 250f, count = 2 },
        new LakeBasinSiteSelector.SizeClass { name = "pool", radii = new Vector2(6f, 6f), depth = 2f, flatFloor = 0f, floorNoise = 0.15f, maxDistance = 250f, count = 1 },
    };

    // The sea: the largest of these that fits within kSeaDistance (aim >= 200 m wide), nearest first.
    static readonly LakeBasinSiteSelector.SizeClass[] kSeaSizes = Sea(
        new Vector2(150f, 110f), new Vector2(130f, 95f), new Vector2(115f, 85f), new Vector2(100f, 75f),
        new Vector2(85f, 62f), new Vector2(70f, 52f));   // smaller seas would shore over 35 deg (8 m on a half-flat bed)

    static LakeBasinSiteSelector.SizeClass[] Sea(params Vector2[] radii)
    {
        var a = new LakeBasinSiteSelector.SizeClass[radii.Length];
        for (int i = 0; i < radii.Length; i++)
            a[i] = new LakeBasinSiteSelector.SizeClass { name = "sea", radii = radii[i], depth = 8f, flatFloor = 0.5f, floorNoise = 0.5f, maxDistance = kSeaDistance, count = 1 };
        return a;
    }

    // The first build's hand-picked layout: an asset still holding exactly this is re-selected.
    static readonly Vector3[] kLegacyPositions = { new Vector3(60f, 0f, 40f), new Vector3(-70f, 0f, -50f), new Vector3(800f, 0f, 0f) };

    [MenuItem("Marching Cubes/Build/Cave Assets")]
    public static void Build()
    {
        if (AssetDatabase.LoadAssetAtPath<CaveSettings>(kPath) != null)
            Debug.Log("[CaveAssetBuilder] CaveSettings.asset already exists; left untouched.");
        else
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            AssetDatabase.CreateAsset(s, kPath);
            Debug.Log("[CaveAssetBuilder] Created " + kPath);
        }
        EnsureWaterLabBasins();
    }

    // The lab caves asset (created with a fresh selection if missing; the old hand-picked layout
    // re-selected), wired into the WaterLab world. Also run by WaterLabSceneBuilder.
    public static CaveSettings EnsureWaterLabBasins()
    {
        var lab = EnsureWaterLabCaves();
        if (lab != null && IsLegacyLayout(lab))
        {
            Debug.Log("[CaveAssetBuilder] " + WaterLabCavesPath + " still holds the old hand-picked basins; re-selecting (Edit > Undo restores them).");
            Reselect(lab);
        }
        WireWaterLabWorld(lab);
        AssetDatabase.SaveAssets();
        return lab;
    }

    [MenuItem("Marching Cubes/Build/Reselect WaterLab Basins")]
    public static void ReselectFromMenu()
    {
        var lab = EnsureWaterLabCaves();
        if (lab != null) Reselect(lab);
        AssetDatabase.SaveAssets();
    }

    // Replaces lab.lakeBasins with a fresh selection (undoable; the old list is logged).
    static void Reselect(CaveSettings lab)
    {
        var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(WaterLabSceneBuilder.WorldPath);
        if (world == null) { Debug.LogWarning("[CaveAssetBuilder] No " + WaterLabSceneBuilder.WorldPath + ": basins left as they are."); return; }
        var basins = SelectWaterLabBasins(world, lab);
        if (basins.Count == 0) { Debug.LogWarning("[CaveAssetBuilder] No basin site found: lakeBasins left as they are."); return; }
        var old = new System.Text.StringBuilder();
        if (lab.lakeBasins != null)
            foreach (var b in lab.lakeBasins) old.Append($" ({b.position.x:F0}, {b.position.z:F0}) {b.radii} d{b.depth};");
        Debug.Log("[CaveAssetBuilder] Replacing the WaterLab basins:" + old);
        Undo.RecordObject(lab, "Reselect WaterLab basins");
        lab.lakeBasins = basins;
        EditorUtility.SetDirty(lab);
        TerrainTuning.NotifyChanged();
    }

    static bool IsLegacyLayout(CaveSettings s)
    {
        if (s.lakeBasins == null || s.lakeBasins.Count != kLegacyPositions.Length) return false;
        for (int i = 0; i < kLegacyPositions.Length; i++)
            if (s.lakeBasins[i].position != kLegacyPositions[i]) return false;
        return true;
    }

    // The WaterLab basins on the world's UNCARVED terrain round the spawn: a lake, two ponds and a
    // pool within 250 m, and the largest sea that fits within 1200 m. Logs every site (slope, rim drop,
    // closure margin) and warns for a class that found none. Same terrain, same sites.
    public static List<LakeBasinDesc> SelectWaterLabBasins(BiomeDensityField world, CaveSettings caves)
    {
        if (!world.TryGetHeightBounds(out float lo, out float hi)) { lo = -300f; hi = 800f; }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        LakeBasinSiteSelector.HeightGrid grid, seaGrid;
        try
        {
            System.Func<Vector3, float> ground = p => world.SampleUncarved(p, 0f);
            grid = LakeBasinSiteSelector.SampleGround(ground, WaterLabSpawn, kGridHalf, kGridCell, lo - 2f, hi + 2f,
                t => EditorUtility.DisplayProgressBar("WaterLab basins", "Sampling the lab terrain round the spawn", t));
            seaGrid = LakeBasinSiteSelector.SampleGround(ground, WaterLabSpawn, kSeaGridHalf, kSeaGridCell, lo - 2f, hi + 2f,
                t => EditorUtility.DisplayProgressBar("WaterLab basins", "Sampling the lab terrain for the sea", t));
        }
        finally { EditorUtility.ClearProgressBar(); }
        // the closure band: how far the basin warp moves the cut rim sideways
        // (CaveNetwork: basinWarp * warpBound, warpBound = sqrt 3 * warpAmp)
        grid.rimWobble = seaGrid.rimWobble = Mathf.Clamp01(caves.basinWarp) * 1.7320508f * Mathf.Max(0f, caves.warpAmp);
        var log = new List<string>();
        var sites = LakeBasinSiteSelector.Select(grid, WaterLabSpawn, kClasses, kMaxSlopeDeg, kPreferredMargin, log);
        LakeBasinSiteSelector.SelectLargest(seaGrid, WaterLabSpawn, kSeaSizes, "sea", kMaxSlopeDeg, kPreferredMargin, sites, log);
        watch.Stop();
        foreach (var line in log)
        {
            if (line.StartsWith("WARNING")) Debug.LogWarning("[CaveAssetBuilder] " + line);
            else Debug.Log("[CaveAssetBuilder] " + line);
        }
        Debug.Log($"[CaveAssetBuilder] {sites.Count} WaterLab basin(s) selected in {watch.ElapsedMilliseconds} ms " +
                  $"(ground grids {grid.n}^2 at {kGridCell} m and {seaGrid.n}^2 at {kSeaGridCell} m for the sea).");
        var descs = new List<LakeBasinDesc>(sites.Count);
        foreach (var s in sites)
        {
            float shore = ShoreSlopeDeg(s.desc);
            if (shore > kMaxShoreDeg)
                Debug.LogWarning($"[CaveAssetBuilder] {s.name}: the bowl's steepest shore is {shore:F1} deg, over the {kMaxShoreDeg} deg walkability limit " +
                                 "(make it shallower, wider or with less flat bed).");
            descs.Add(s.desc);
        }
        return descs;
    }

    const float kMaxShoreDeg = 35f;

    // The bowl's steepest analytic shore (CaveNetwork.MakeBasin): depth * 15/8
    // / ((1 - flatFloor) * min radius), before the warp and the bed noise.
    public static float ShoreSlopeDeg(in LakeBasinDesc d)
    {
        float rmin = Mathf.Max(0.01f, Mathf.Min(d.radii.x, d.radii.y));
        return Mathf.Atan(d.depth * 1.875f / ((1f - Mathf.Clamp(d.flatFloor, 0f, 0.9f)) * rmin)) * Mathf.Rad2Deg;
    }

    // The WaterLab's basins-only cave settings, created (with a fresh selection) on the first call only.
    public static CaveSettings EnsureWaterLabCaves()
    {
        var s = AssetDatabase.LoadAssetAtPath<CaveSettings>(WaterLabCavesPath);
        if (s != null) return s;
        if (!AssetDatabase.IsValidFolder("Assets/TerrainGen/Config/WaterLab")) AssetDatabase.CreateFolder("Assets/TerrainGen/Config", "WaterLab");
        s = ScriptableObject.CreateInstance<CaveSettings>();
        s.enabled = true;
        s.tunnels = false;
        s.pCavern = 0f;      // no caverns, so no cavern lakes or skylights either
        s.pEntrance = 0f;
        s.pSkylight = 0f;
        s.pLakeBasin = 0f;   // the explicit basins only
        var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(WaterLabSceneBuilder.WorldPath);
        s.lakeBasins = world != null ? SelectWaterLabBasins(world, s) : new List<LakeBasinDesc>();
        AssetDatabase.CreateAsset(s, WaterLabCavesPath);
        AssetDatabase.SaveAssets();
        Debug.Log("[CaveAssetBuilder] Created " + WaterLabCavesPath + " with " + s.lakeBasins.Count + " basin(s).");
        return s;
    }

    // Points the WaterLab world at the lab caves if it has no caves yet (an existing assignment is
    // the user's and stays, with a warning when it is not the lab's).
    public static void WireWaterLabWorld(CaveSettings lab)
    {
        var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(WaterLabSceneBuilder.WorldPath);
        if (world == null || lab == null || world.caves == lab) return;
        if (world.caves != null)
        {
            Debug.LogWarning("[CaveAssetBuilder] " + WaterLabSceneBuilder.WorldPath + " already carves " + AssetDatabase.GetAssetPath(world.caves) +
                             ", not " + WaterLabCavesPath + ": left as it is, so WaterLab does not get the lab basins.");
            return;
        }
        world.caves = lab;
        EditorUtility.SetDirty(world);
        AssetDatabase.SaveAssets();
        Debug.Log("[CaveAssetBuilder] " + WaterLabSceneBuilder.WorldPath + " now carves " + WaterLabCavesPath);
    }
}
