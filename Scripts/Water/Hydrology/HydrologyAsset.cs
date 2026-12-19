using System;
using System.Collections.Generic;
using UnityEngine;

// A region's baked drainage (water Task 13): the output of HydrologySolver on the terrain as the lab carves it (cave
// basins included, river channels excluded), written by Editor/HydrologyBuilder. Read by the cave carve
// (CaveSettings.hydrology: the river channels) and by the water (WaterLab: river ribbons, waterfalls, lake pours).
// Derived data: rebake (Marching Cubes/Build/Hydrology) after the terrain changes; `version` changes with every bake,
// so cached cave networks rebuild.
[CreateAssetMenu(fileName = "Hydrology", menuName = "Marching Cubes/Hydrology")]
public class HydrologyAsset : ScriptableObject
{
    [Serializable]
    public class RiverData
    {
        public Vector3[] points;   // xz on the path, y = the bed
        public float[] width, depth, surface;
        [SerializeField] public float[] discharge;   // m^3/s per point (HydrologySolver: runoff * catchment); null or empty on bakes before Task 3
        public int fromLake = -1, toLake = -1, toRiver = -1;
        public bool leavesRegion;
        [System.NonSerialized] public bool endsInWater;   // runtime: known to end in water not (yet) registered (a cave fall into a great-cavern lake)
    }

    [Serializable]
    public class LakeData
    {
        public Vector3 pit;
        public float spill, area, volume, maxDepth;
        public Vector2 centre, axis, radii;
        public bool full = true;   // at its spill level; false: a capped lake in a deep closed basin (no outflow)
    }

    // A boulder on a river's bed or bank (WaterRivers draws them with the rock meshes).
    [Serializable]
    public class RockData { public Vector3 position; public float size; public uint seed; public int river; }
    public List<RockData> rocks = new List<RockData>();

    [Serializable]
    public class FallData
    {
        public int river, from, to;
        public Vector3 top, foot;
        public float drop;
        [System.NonSerialized] public Vector3[] spine;   // runtime: the conformed (ballistic) fall line, WaterRiverConform
    }

    public Vector2 regionMin;
    public float regionSize;
    public float cell;
    public int version;
    public string sourceField;
    public List<RiverData> rivers = new List<RiverData>();
    public List<LakeData> lakes = new List<LakeData>();
    public List<FallData> falls = new List<FallData>();

    // Small carved pools (a geyser's vent, a waterfall's plunge pool): the bed centre (y = the pool floor), radius, depth.
    [Serializable]
    public class PoolData
    {
        public Vector3 floor;
        public float radius, depth;
        public string kind;   // "plunge", "vent"
    }
    public List<PoolData> pools = new List<PoolData>();
    [System.NonSerialized] public List<WaterBodyDesc> terminalPools;   // runtime: pools where streams with no water to reach end (WaterRiverConform)

    public void Store(HydrologySolver.Result r, HydrologySolver.Grid g, string source)
    {
        regionMin = g.origin;
        regionSize = Mathf.Max(g.nx, g.nz) * g.cell;
        cell = g.cell;
        sourceField = source;
        version = unchecked(version + 1);
        rivers.Clear(); lakes.Clear(); falls.Clear(); pools.Clear(); rocks.Clear();
        foreach (var k in r.rocks) rocks.Add(new RockData { position = k.position, size = k.size, seed = k.seed, river = k.river });
        foreach (var v in r.rivers)
            rivers.Add(new RiverData
            {
                points = v.points, width = v.width, depth = v.depth, surface = v.surface, discharge = v.discharge,
                fromLake = v.fromLake, toLake = v.toLake, toRiver = v.toRiver, leavesRegion = v.leavesGrid,
            });
        foreach (var l in r.lakes)
            lakes.Add(new LakeData { pit = l.pit, spill = l.spill, area = l.area, volume = l.volume, maxDepth = l.maxDepth, centre = l.centre, axis = l.axis, radii = l.radii, full = l.full });
        foreach (var f in r.falls)
        {
            falls.Add(new FallData { river = f.river, from = f.from, to = f.to, top = f.top, foot = f.foot, drop = f.drop });
            pools.Add(PlungePool(r, f));
        }
    }

    // A waterfall's plunge pool: as wide as the river, a third of the drop deep (at most 2.5 m), under the foot's bed.
    // Pure (no Unity object): RegionHydrology builds the same pools on a worker.
    public static PoolData PlungePool(HydrologySolver.Result r, HydrologySolver.Fall f)
    {
        var rv = r.rivers[f.river];
        float w = rv.width[Mathf.Clamp(f.to, 0, rv.width.Length - 1)];
        float d = Mathf.Min(2.5f, f.drop / 3f);
        return new PoolData { floor = f.foot - Vector3.up * d, radius = Mathf.Max(1.5f, 0.9f * w), depth = d + rv.depth[Mathf.Clamp(f.to, 0, rv.depth.Length - 1)], kind = "plunge" };
    }
}
