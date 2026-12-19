using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using UnityEngine;

// Rock-cluster cell plans, computed once per (cell, group) and shared by the nine plots that see the cell.
// A plan is a pure function of (BuildContext, group, cell): every rock's draws, its cluster, and for boulders and
// blocks its resolved placement (TryPlaceRock). A new BuildContext (new generation) gets a new cache.
public partial class PlantScatter
{
    internal static bool RockPlanCacheEnabled = true;
    internal static int RockCellPlansComputed;   // cache misses (every plan when the cache is off)

    // Cluster ids in `rocks` are local, 0..clusterCount-1; loners keep -1.
    sealed class CellRockPlan
    {
        public RockPlacement[] rocks;
        public int clusterCount;
    }

    sealed class RockPlanCache
    {
        const int kMaxEntries = 16384;
        readonly ConcurrentDictionary<(long cell, int group), CellRockPlan> _plans = new ConcurrentDictionary<(long, int), CellRockPlan>();

        public CellRockPlan GetOrPlan(BuildContext ctx, int group, long cell, Span<float> bw)
        {
            if (_plans.TryGetValue((cell, group), out CellRockPlan hit)) return hit;
            CellRockPlan plan = PlanCellResolved(ctx, group, cell, bw);
            if (_plans.Count > kMaxEntries) _plans.Clear();   // safe: a plan is a pure function of (ctx, group, cell)
            _plans[(cell, group)] = plan;
            return plan;
        }

        // Drops every group's plan of one cell (hook for terrain edits).
        public void Remove(long cell)
        {
            foreach (var k in _plans.Keys)
                if (k.cell == cell) _plans.TryRemove(k, out _);
        }

        // Drops the plans of every flat cell whose rocks can lie within `margin` metres of the XZ rectangle
        // (rocks sit up to ~one cell edge from their cell, so pass margin >= plot size to be safe).
        public void InvalidateFlat(float cellSize, float minX, float minZ, float maxX, float maxZ, float margin)
        {
            int a0 = Mathf.FloorToInt((minX - margin) / cellSize), a1 = Mathf.FloorToInt((maxX + margin) / cellSize);
            int b0 = Mathf.FloorToInt((minZ - margin) / cellSize), b1 = Mathf.FloorToInt((maxZ + margin) / cellSize);
            for (int a = a0; a <= a1; a++)
                for (int b = b0; b <= b1; b++) Remove(PackFlat(a, b));
        }

        public void Clear() => _plans.Clear();
    }

    static readonly ConditionalWeakTable<BuildContext, RockPlanCache> _rockPlanCaches = new ConditionalWeakTable<BuildContext, RockPlanCache>();

    static RockPlanCache RockPlansOf(BuildContext ctx) => _rockPlanCaches.GetValue(ctx, _ => new RockPlanCache());

    // One cell's rocks for one group, ids local, Big rocks resolved exactly as PlanRocks always did.
    static CellRockPlan PlanCellResolved(BuildContext ctx, int group, long cell, Span<float> bw)
    {
        Interlocked.Increment(ref RockCellPlansComputed);
        if (_clusterScratch == null) _clusterScratch = new List<RockPlacement>(64);
        var list = new List<RockPlacement>(32);
        int clusters = 0;
        PlanCell(ctx, ctx.rocks.groups[group], cell, bw, list, ref clusters);
        Unpack(cell, out int face, out _, out _);
        bool globe = face != kFlatFace;
        for (int i = 0; i < list.Count; i++)
        {
            RockPlacement rp = list[i];
            if (!rp.Big) continue;
            rp.resolved = true;
            rp.placed = TryPlaceRock(ctx, ctx.rocks, rp, globe, bw, out rp.placedSpecies, out Instance inst);
            rp.placedTrs = inst.trs; rp.placedPos = inst.pos; rp.placedVariant = inst.variant;
            list[i] = rp;
        }
        return new CellRockPlan { rocks = list.ToArray(), clusterCount = clusters };
    }

    // The rock plans of a w x h block of flat plots from ONE context (so the cache is shared). For tests.
    internal static List<List<RockPlacement>> PlanFlatRockBlockForTest(PlantWorld world, DensityField field, BiomeDensityField biomeField,
                                                                       float filterWidth, int x0, int z0, int w, int h)
    {
        var result = new List<List<RockPlacement>>();
        BuildContext ctx = TestContext(world, field, biomeField, filterWidth);
        Span<float> bw = stackalloc float[BiomeDensityField.MaxBiomes];
        for (int x = 0; x < w; x++)
            for (int z = 0; z < h; z++)
                result.Add(ctx.rocks == null ? new List<RockPlacement>() : new List<RockPlacement>(PlanRocks(ctx, PackFlat(x0 + x, z0 + z), bw)));
        return result;
    }

    // Number of rock groups the context plans per cell (0 when no biome clusters). For tests.
    internal static int RockGroupCountForTest(PlantWorld world, DensityField field, BiomeDensityField biomeField, float filterWidth)
    {
        BuildContext ctx = TestContext(world, field, biomeField, filterWidth);
        return ctx.rocks == null ? 0 : ctx.rocks.groups.Length;
    }
}
