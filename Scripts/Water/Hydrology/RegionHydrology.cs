using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// One hydrology region's drainage (carve at generation, Task 3): what a region owns of a solve, in the baked asset's
// data types, as a plain class (no ScriptableObject), so a worker thread can build it. Consumed by the cave carve
// (CaveNetwork.MergeRegion, Task 4) and the water's inflow (HydrologyInflow, Task 10).
//
// Ownership (FromResult): a region solves its core plus a margin and keeps only what its core owns:
//   rivers  cut into pieces of consecutive points inside the core; each piece keeps one point past its last, so two
//           regions' pieces of a river overlap by exactly one point at their shared border (a piece holding a
//           waterfall's top also keeps the rest of the fall, so the fall stays whole);
//   lakes   by centroid;  falls by top point;  pools (plunge pools, made as HydrologyAsset.Store makes them) by floor point.
// Indices are the region's own: fromLake / toLake name a lake of this region (-1: none, or a lake another region owns),
// toRiver the piece holding the join point (-1: a river another region owns; that piece then has leavesRegion).
// A piece can be a single point: a river whose last point (its lake entry or join) is the only one in this core;
// consumers that need a segment skip pieces shorter than 2 points.
public sealed class RegionHydrology
{
    public Vector2 coreMin;
    public float coreSize;   // the core's larger side (m)
    public Rect coreRect;    // the core exactly
    public int version;      // FromResult: unique per build; FromAsset: the asset's version
    public List<HydrologyAsset.RiverData> rivers = new List<HydrologyAsset.RiverData>();
    public List<HydrologyAsset.LakeData> lakes = new List<HydrologyAsset.LakeData>();
    public List<HydrologyAsset.PoolData> pools = new List<HydrologyAsset.PoolData>();
    public List<HydrologyAsset.FallData> falls = new List<HydrologyAsset.FallData>();

    static int s_version;
    const float kMaxMeander = 15f;   // m: HydrologySolver's largest meander swing

    // The grid's own core (Grid.core; empty = the whole grid).
    public static RegionHydrology FromResult(HydrologySolver.Result r, HydrologySolver.Grid g) => FromResult(r, g, g.CoreXZ);

    // What the core `coreXZ` (world xz, half-open: Rect.Contains) owns of the solve. Pure: safe on any thread.
    public static RegionHydrology FromResult(HydrologySolver.Result r, HydrologySolver.Grid g, Rect coreXZ)
    {
        var reg = new RegionHydrology
        {
            coreMin = coreXZ.min, coreSize = Mathf.Max(coreXZ.width, coreXZ.height), coreRect = coreXZ,
            version = Interlocked.Increment(ref s_version),
        };
        bool In(Vector3 p) => coreXZ.Contains(new Vector2(p.x, p.z));

        // lakes by centroid
        var lakeMap = new int[r.lakes.Count];
        for (int li = 0; li < r.lakes.Count; li++)
        {
            var l = r.lakes[li];
            lakeMap[li] = -1;
            if (!coreXZ.Contains(l.centre)) continue;
            lakeMap[li] = reg.lakes.Count;
            reg.lakes.Add(new HydrologyAsset.LakeData { pit = l.pit, spill = l.spill, area = l.area, volume = l.volume, maxDepth = l.maxDepth, centre = l.centre, axis = l.axis, radii = l.radii, full = l.full });
        }
        int MapLake(int li) => li >= 0 && li < lakeMap.Length ? lakeMap[li] : -1;

        // the falls each river holds, to keep a fall whole inside the piece holding its top
        var fallsOf = new List<HydrologySolver.Fall>[r.rivers.Count];
        foreach (var f in r.falls) (fallsOf[f.river] ??= new List<HydrologySolver.Fall>()).Add(f);

        // river pieces: (river, first point, last point) -> piece index
        var pieces = new List<(int river, int a, int e)>();
        var piecesOf = new List<int>[r.rivers.Count];
        for (int ri = 0; ri < r.rivers.Count; ri++)
        {
            var v = r.rivers[ri];
            int k = v.points.Length;
            int i = 0;
            while (i < k)
            {
                if (!In(v.points[i])) { i++; continue; }
                int a = i;
                while (i + 1 < k && In(v.points[i + 1])) i++;
                int b = i, e = Mathf.Min(b + 1, k - 1);
                if (fallsOf[ri] != null)
                    foreach (var f in fallsOf[ri])
                        if (f.from >= a && f.from <= b && f.to > e) e = Mathf.Min(f.to, k - 1);
                (piecesOf[ri] ??= new List<int>()).Add(pieces.Count);
                pieces.Add((ri, a, e));
                i = b + 1;
            }
        }
        foreach (var (ri, a, e) in pieces)
        {
            var v = r.rivers[ri];
            int k = v.points.Length;
            bool head = a == 0, tail = e == k - 1;
            reg.rivers.Add(new HydrologyAsset.RiverData
            {
                points = Slice(v.points, a, e), width = Slice(v.width, a, e), depth = Slice(v.depth, a, e), surface = Slice(v.surface, a, e),
                discharge = Slice(v.discharge, a, e),
                fromLake = head ? MapLake(v.fromLake) : -1,
                toLake = tail ? MapLake(v.toLake) : -1,
                leavesRegion = !tail || v.leavesGrid,
            });
        }
        // joins: the piece of the receiving river holding the point nearest the join (the tributary's last point)
        for (int pi = 0; pi < pieces.Count; pi++)
        {
            var (ri, a, e) = pieces[pi];
            var v = r.rivers[ri];
            if (e != v.points.Length - 1 || v.toRiver < 0) continue;
            Vector3 join = v.points[v.points.Length - 1];
            int best = -1;
            float bestD = float.MaxValue, reach = kMaxMeander + 2f * g.cell;   // the trunk's point at the join is meandered, the tributary's end is not
            if (In(join) && piecesOf[v.toRiver] != null)
                foreach (int qi in piecesOf[v.toRiver])
                {
                    var (tr, ta, te) = pieces[qi];
                    var tp = r.rivers[tr].points;
                    for (int j = ta; j <= te; j++)
                    {
                        float dd = (new Vector2(tp[j].x, tp[j].z) - new Vector2(join.x, join.z)).sqrMagnitude;
                        if (dd < bestD) { bestD = dd; best = qi; }
                    }
                }
            if (bestD > reach * reach) best = -1;
            reg.rivers[pi].toRiver = best;
            if (best < 0) reg.rivers[pi].leavesRegion = true;   // it joins a river another region owns
        }
        // falls by top point, in the piece holding it
        foreach (var f in r.falls)
        {
            if (!In(f.top) || piecesOf[f.river] == null) continue;
            foreach (int qi in piecesOf[f.river])
            {
                var (_, a, e) = pieces[qi];
                if (f.from < a || f.from > e) continue;
                reg.falls.Add(new HydrologyAsset.FallData { river = qi, from = f.from - a, to = Mathf.Min(f.to, e) - a, top = f.top, foot = f.foot, drop = f.drop });
                break;
            }
        }
        // plunge pools (as HydrologyAsset.Store) by floor point
        foreach (var f in r.falls)
        {
            var pool = HydrologyAsset.PlungePool(r, f);
            if (In(pool.floor)) reg.pools.Add(pool);
        }
        return reg;
    }

    // A baked asset as one region whose core is the whole asset (main thread: it reads a ScriptableObject).
    public static RegionHydrology FromAsset(HydrologyAsset a)
    {
        var reg = new RegionHydrology
        {
            coreMin = a.regionMin, coreSize = a.regionSize, coreRect = new Rect(a.regionMin, new Vector2(a.regionSize, a.regionSize)),
            version = a.version,
        };
        if (a.rivers != null) reg.rivers.AddRange(a.rivers);
        if (a.lakes != null) reg.lakes.AddRange(a.lakes);
        if (a.pools != null) reg.pools.AddRange(a.pools);
        if (a.falls != null) reg.falls.AddRange(a.falls);
        return reg;
    }

    static T[] Slice<T>(T[] src, int a, int e)
    {
        if (src == null) return null;
        var o = new T[e - a + 1];
        System.Array.Copy(src, a, o, 0, o.Length);
        return o;
    }
}
