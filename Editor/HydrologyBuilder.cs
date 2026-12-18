using UnityEditor;
using UnityEngine;

// Bakes the WaterLab's drainage (water Task 13): samples the lab world's ground (with its cave carve - the lake
// basins count - but without the river channels, which come from this bake) on a 6 m grid over a 3 km square on
// worker threads, runs HydrologySolver, and stores the result in Config/WaterLab/WaterLabHydrology.asset. The lab's
// CaveSettings (the world's `caves`) gets it as `hydrology`, so its rivers are carved.
//
// Menu: Marching Cubes / Build / Hydrology (WaterLab). Rebake after the terrain changes (the asset is derived data:
// it is overwritten in place, keeping its GUID).
public static class HydrologyBuilder
{
    public const string LabAssetPath = "Assets/TerrainGen/Config/WaterLab/WaterLabHydrology.asset";
    public const float LabRegionSize = 3000f, LabCell = 6f;

    [MenuItem("Marching Cubes/Build/Hydrology (WaterLab)")]
    public static void BuildFromMenu()
    {
        var a = BuildLab();
        Debug.Log(a != null
            ? $"[HydrologyBuilder] {LabAssetPath}: {a.rivers.Count} rivers, {a.lakes.Count} lakes, {a.falls.Count} waterfalls (bake {a.version})."
            : "[HydrologyBuilder] No WaterLab world (" + WaterLabSceneBuilder.WorldPath + "): build the WaterLab first.");
    }

    public static HydrologyAsset BuildLab()
    {
        var field = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(WaterLabSceneBuilder.WorldPath);
        if (field == null) return null;
        return Bake(field, field.caves, Vector3.zero, LabRegionSize, LabCell, LabAssetPath, HydrologySolver.Settings.Default, true);
    }

    // The lab's geyser: a vent pool 18 m past the largest lake's shore (along its major axis), on that ground.
    static void AddLabGeyser(HydrologyAsset a, HydrologySolver.Grid g)
    {
        // the largest full, moderate lake (not a capped deep basin), then the flattest of 12 spots round it
        HydrologyAsset.LakeData big = null;
        foreach (var l in a.lakes)
            if (l.full && l.maxDepth <= 15f && (big == null || l.area > big.area)) big = l;
        if (big == null) return;
        float H(Vector2 p)
        {
            int x = Mathf.Clamp(Mathf.FloorToInt((p.x - g.origin.x) / g.cell), 0, g.nx - 1), z = Mathf.Clamp(Mathf.FloorToInt((p.y - g.origin.y) / g.cell), 0, g.nz - 1);
            return g.h[z * g.nx + x];
        }
        Vector2 at = default;
        float y = float.NaN, bestSlope = float.MaxValue;
        for (int k = 0; k < 12; k++)
        {
            float ang = k * Mathf.PI / 6f;
            Vector2 dir = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
            Vector2 p = big.centre + dir * (Mathf.Max(big.radii.x, big.radii.y) + 18f);
            float h0 = H(p);
            if (float.IsNaN(h0) || h0 < big.spill + 0.5f) continue;   // dry ground above the lake
            float slope = 0f;
            for (int j = 0; j < 4; j++)
            {
                float hj = H(p + new Vector2(Mathf.Cos(j * 1.5708f), Mathf.Sin(j * 1.5708f)) * 6f);
                if (!float.IsNaN(hj)) slope = Mathf.Max(slope, Mathf.Abs(hj - h0));
            }
            if (slope < bestSlope) { bestSlope = slope; at = p; y = h0; }
        }
        if (float.IsNaN(y)) return;
        const float depth = 1.2f;
        a.pools.Add(new HydrologyAsset.PoolData { floor = new Vector3(at.x, y - depth, at.y), radius = 2.5f, depth = depth, kind = "vent" });
    }

    public static HydrologyAsset Bake(DensityField field, CaveSettings caves, Vector3 centre, float size, float cell, string path,
                                      HydrologySolver.Settings settings, bool labGeyser = false)
    {
        bool savedCarve = caves != null && caves.carveRivers;
        if (caves != null) caves.carveRivers = false;   // sample the terrain without the channels this bake makes
        HydrologySolver.Result result;
        HydrologySolver.Grid grid;
        try
        {
            var g = PourHeightGrid.Create(centre, Vector3.up, size, cell);
            var s = PourSettings.Default(centre);
            s.frameBudgetMs = 50f;
            var it = WaterPour.SampleGroundRoutine(field, g, s, true);   // worker threads; we just wait
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (it.MoveNext())
            {
                if (EditorUtility.DisplayCancelableProgressBar("Hydrology", $"Sampling the ground ({g.nx} x {g.nz} columns)", 0.5f))
                    return null;
                System.Threading.Thread.Sleep(20);
            }
            grid = new HydrologySolver.Grid
            {
                origin = new Vector2(centre.x + g.origin.x, centre.z + g.origin.y), cell = g.cellSize, nx = g.nx, nz = g.nz,
                h = new float[g.Count],
            };
            float baseLevel = g.BaseLevel;
            for (int i = 0; i < g.Count; i++) grid.h[i] = float.IsNaN(g.ground[i]) ? float.NaN : g.ground[i] + baseLevel;
            EditorUtility.DisplayProgressBar("Hydrology", "Fill, flow, rivers", 0.8f);
            result = HydrologySolver.Solve(grid, settings);
            Debug.Log($"[HydrologyBuilder] Ground {watch.ElapsedMilliseconds} ms ({g.windowColumns} windowed + {g.fullColumns} full column scans).");
        }
        finally
        {
            if (caves != null) caves.carveRivers = savedCarve;
            EditorUtility.ClearProgressBar();
        }

        var asset = AssetDatabase.LoadAssetAtPath<HydrologyAsset>(path);
        bool created = asset == null;
        if (created) asset = ScriptableObject.CreateInstance<HydrologyAsset>();
        asset.Store(result, grid, field.name);
        if (labGeyser) AddLabGeyser(asset, grid);
        if (created) AssetDatabase.CreateAsset(asset, path);
        EditorUtility.SetDirty(asset);
        if (caves != null)
        {
            caves.hydrology = asset;
            caves.carveRivers = true;
            EditorUtility.SetDirty(caves);
        }
        AssetDatabase.SaveAssets();
        TerrainTuning.NotifyChanged();   // cave networks and chunks pick up the new channels
        return asset;
    }
}
