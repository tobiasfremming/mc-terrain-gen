using System;
using System.Collections.Generic;
using UnityEngine;

// The drainage of a terrain region (water Task 13; docs/superpowers/specs/2026-12-16-hydrology.md). Pure and
// deterministic: a height grid in, rivers, lakes and waterfalls out. The editor builder (HydrologyBuilder) samples
// the uncarved ground and stores the result in a HydrologyAsset; the cave carve and the water read the asset.
//
//   fill     Priority-Flood + epsilon (Barnes, Lehman & Mulla 2014): every depression is filled to its spill level
//            and the filled surface drains to the grid edge (or a column without ground) everywhere.
//   flow     D8 on the filled surface (steepest drop / distance; ties to the lower neighbour index); accumulation of
//            catchment area in descending filled-height order.
//   lakes    connected cells (8) filled more than kWet above the ground, kept when at least minLakeDepth deep and
//            minLakeArea large: pit, spill level, area, volume and a fitted ellipse.
//   rivers   cells with catchment >= minCatchment outside the lakes, traced downstream from every source (a river
//            cell no river cell drains into; lake outlets included) until a lake, the grid edge or an earlier river.
//            Chaikin-smoothed. Hydraulic geometry (Leopold & Maddock): width ~ A^0.5, depth ~ A^0.4. The bed is the
//            running minimum of (filled - depth) with a minimum slope, so it falls monotonically, and since the
//            ground never rises above the filled surface the cut below the ground is at most the depth. A natural
//            source tapers in over its first kSourceTaper metres.
//   falls    stretches where the bed drops more than fallDrop over less than fallRun.
//
// Discharge sizing (carve at generation, Task 3; docs/water-research/2026-12-18-carve-proto-findings.md), when
// sizeFromDischarge: Q = runoff * catchment; width w = widthCoef * Q^0.5; the carve depth from the Manning normal
// depth h_n of the channel's own cut profile (CaveNetwork.EvalChannel: d * smootherstep(r / 1.6 hw)), solved
// self-consistently with d = clamp(depthFactor * h_n), then d = max(incise * clamp(depthFactor * h_n), h_n / 0.85) so
// the water stays under 0.85 d on steep incised reaches. Meander and width variation are then functions of world
// position (not of the river's own source or arc), so two overlapping region solves swing a shared river alike.
// With sizeFromDischarge false the solver runs exactly as before (the legacy sizing, meander and width variation).
//
// Regions (Tasks 7/8): a Grid may carry edge inflow (catchment entering from outside, added before accumulation),
// coarse fill seeds and forced sinks (the coarse boundary), and a core (the cells the region owns; see
// RegionHydrology.FromResult). A solve's output does not depend on the core.
public static class HydrologySolver
{
    [Serializable]
    public struct Settings
    {
        public float minCatchment;   // m^2 draining through a cell before it is a river
        public float baseWidth;      // m, at minCatchment
        public float baseDepth;      // m, at minCatchment
        public Vector2 widthRange, depthRange;
        public float minSlope;       // bed fall per metre, at least
        public float minLakeDepth, minLakeArea;
        public float maxLakeDepth, maxLakeArea;   // deeper / larger closed depressions hold a smaller lake (spill-limited)
        public float fallDrop, fallRun;   // a waterfall: the bed falls more than fallDrop within fallRun metres
        public int smoothing;        // Chaikin passes
        public float meander;        // lateral swing on flat ground, in widths (0 = none)
        public float widthVariation; // pools and riffles: +- this fraction of the width along the course
        public float rockSpacing;    // m between rock candidates along a river (0 = no rocks)
        // discharge sizing (Task 3; kw, kd and flat resolution settled by the Task 2 prototypes)
        public float runoff;         // m/s of rain that runs off: Q = runoff * catchment (5e-6: 0.3 m^3/s at minCatchment)
        public float manningN;       // Manning roughness of the bed
        public float widthCoef;      // kw: w = kw * Q^0.5 (m, Q in m^3/s), clamped to widthRange
        public float depthFactor;    // kd: carve depth = kd * the normal depth (1.5: a third of the cut is freeboard)
        public bool sizeFromDischarge;   // false: the legacy sizing by catchment and the legacy meander / width variation
        public bool flatResolution;  // Barnes 2014 flat resolution instead of epsilon: NOT adopted by Task 2, not implemented (Solve throws)

        public static Settings Default => new Settings
        {
            minCatchment = 60000f, baseWidth = 5f, baseDepth = 0.6f, widthRange = new Vector2(3.5f, 40f), depthRange = new Vector2(0.4f, 4f),
            minSlope = 5e-4f, minLakeDepth = 0.5f, minLakeArea = 1500f, maxLakeDepth = 15f, maxLakeArea = 250000f, fallDrop = 2.5f, fallRun = 6f, smoothing = 2,
            meander = 1.2f, widthVariation = 0.3f, rockSpacing = 6f,
            runoff = 5e-6f, manningN = 0.035f, widthCoef = 8.6f, depthFactor = 1.5f, sizeFromDischarge = true, flatResolution = false,
        };
    }

    // The input: heights (world y) at cell centres; NaN = no ground (an outlet).
    public sealed class Grid
    {
        public Vector2 origin;   // world xz of cell (0,0)'s min corner
        public float cell;
        public int nx, nz;
        public float[] h;
        public float[] inflowArea;   // m^2 per cell draining in from outside the grid (null = none), added to the cell's own area before accumulation
        public RectInt core;         // the cells this solve owns (RegionHydrology.FromResult); empty (the default) = the whole grid
        public float[] fillSeed;     // coarse boundary (Tasks 7/8): per cell, the fill starts at max(h, seed) (null or NaN = the ground)
        public bool[] forceSink;     // coarse boundary: a wet component touching a true cell is a closed basin (null = none)
        public Vector3 Centre(int i, float y) => new Vector3(origin.x + (i % nx + 0.5f) * cell, y, origin.y + (i / nx + 0.5f) * cell);
        public RectInt CoreCells => core.width > 0 && core.height > 0 ? core : new RectInt(0, 0, nx, nz);
        public Rect CoreXZ { get { var c = CoreCells; return new Rect(origin.x + c.x * cell, origin.y + c.y * cell, c.width * cell, c.height * cell); } }
    }

    public sealed class River
    {
        public Vector3[] points;   // xz on the smoothed path, y = the bed
        public float[] width, depth, ground, surface;   // surface: bed + 0.85 of the sized depth (the water level)
        public float[] discharge;  // m^3/s = runoff * area
        public float[] area;       // m^2 of catchment (Chaikin-interpolated along the path)
        public float[] slope;      // the local fall of the filled surface per metre that sized the channel
        public bool entersGrid;    // its source is an inflow cell (the river comes from outside the grid)
        public int fromLake = -1;  // the lake it drains (-1: a natural source)
        public int toLake = -1;    // the lake it ends in (-1: none)
        public int toRiver = -1;   // the river it joins (-1: none)
        public bool leavesGrid;    // runs off the edge
    }

    public sealed class Lake
    {
        public Vector3 pit;        // the lowest ground cell
        public float spill;        // the filled level (the water level when full)
        public float area, volume, maxDepth;
        public Vector2 centre, axis;   // xz centroid and the major axis (unit)
        public Vector2 radii;      // along the major / minor axis (2 sigma)
        public bool full;          // at its spill level (it overflows into its outlet river); false: capped, closed
    }

    public sealed class Fall
    {
        public int river, from, to;   // point range of the river
        public Vector3 top, foot;     // on the bed
        public float drop;
    }

    // A rock on a river's bed or bank (for the water's river rocks): position on the cut surface, size (m), seed.
    public struct Rock { public Vector3 position; public float size; public uint seed; public int river; }

    public sealed class Result
    {
        public readonly List<Rock> rocks = new List<Rock>();
        public float[] filled, accumulation;
        public int[] receiver;   // D8 receiver cell, -1 = outlet
        public int[] lakeOf;     // lake index per cell, -1 none
        public int[] sinkOf;     // a capped (not full) lake's whole depression: water ends there; -1 none
        public readonly List<River> rivers = new List<River>();
        public readonly List<Lake> lakes = new List<Lake>();
        public readonly List<Fall> falls = new List<Fall>();
    }

    const float kEps = 1e-3f;        // fill gradient over flats (m per cell)
    const float kWet = 0.05f;        // filled this far above the ground: lake water
    const float kSourceTaper = 30f;  // m over which a natural source's channel grows to full size
    const int kMinCells = 4;         // a natural river runs at least this many cells
    const float kFallSlope = 1.5f;   // drop per metre of run of a waterfall (steeper than ~56 degrees)
    const float kSteepIncision = 0.25f;   // on slopes of ~0.4 and steeper the channel is cut only this share of its depth
    public const float kSurfaceShare = 0.85f;   // the water surface stays at most this share of the carve depth over the bed
    public const int kSinkNoLake = int.MaxValue;   // sinkOf of a forced closed basin that holds no kept lake
    static readonly int[] kDx = { 0, -1, 1, 0, -1, 1, -1, 1 };
    static readonly int[] kDz = { -1, 0, 0, 1, -1, -1, 1, 1 };
    static readonly float[] kDist = { 1f, 1f, 1f, 1f, 1.41421356f, 1.41421356f, 1.41421356f, 1.41421356f };

    public static Result Solve(Grid g, Settings s)
    {
        if (s.flatResolution) throw new NotSupportedException("HydrologySolver: flatResolution was not adopted (Task 2 findings) and is not implemented");
        int cells = g.nx * g.nz;
        if (g.inflowArea != null && g.inflowArea.Length != cells) throw new ArgumentException("HydrologySolver: inflowArea length != nx * nz");
        if (g.fillSeed != null && g.fillSeed.Length != cells) throw new ArgumentException("HydrologySolver: fillSeed length != nx * nz");
        if (g.forceSink != null && g.forceSink.Length != cells) throw new ArgumentException("HydrologySolver: forceSink length != nx * nz");
        var r = new Result();
        Fill(g, r);
        Receivers(g, r);
        FindLakes(g, s, r);
        Accumulate(g, r);
        FindRivers(g, s, r);
        FindFalls(s, r);
        PlaceRocks(s, r);
        return r;
    }

    // ---- fill: Priority-Flood + epsilon ----

    static void Fill(Grid g, Result r)
    {
        int n = g.nx * g.nz;
        var f = new float[n];
        var closed = new bool[n];
        var heap = new MinHeap(Math.Max(64, 2 * (g.nx + g.nz)));
        for (int i = 0; i < n; i++)
        {
            f[i] = float.IsNaN(g.h[i]) ? float.NegativeInfinity : g.h[i];
            if (g.fillSeed != null && !float.IsNegativeInfinity(f[i]) && g.fillSeed[i] > f[i]) f[i] = g.fillSeed[i];   // NaN seeds compare false
            int x = i % g.nx, z = i / g.nx;
            if (x == 0 || z == 0 || x == g.nx - 1 || z == g.nz - 1 || float.IsNegativeInfinity(f[i]))
            {
                closed[i] = true;
                heap.Push(f[i], i);
            }
        }
        while (heap.Count > 0)
        {
            heap.Pop(out float h, out int c);
            int cx = c % g.nx, cz = c / g.nx;
            for (int k = 0; k < 8; k++)
            {
                int x = cx + kDx[k], z = cz + kDz[k];
                if (x < 0 || z < 0 || x >= g.nx || z >= g.nz) continue;
                int m = z * g.nx + x;
                if (closed[m]) continue;
                closed[m] = true;
                float base_ = float.IsNegativeInfinity(h) ? f[m] : h + kEps;
                if (f[m] < base_) f[m] = base_;
                heap.Push(f[m], m);
            }
        }
        r.filled = f;
    }

    // ---- flow: D8 receivers and accumulation ----

    static void Receivers(Grid g, Result r)
    {
        int n = g.nx * g.nz;
        var f = r.filled;
        var rec = new int[n];
        for (int i = 0; i < n; i++)
        {
            rec[i] = -1;
            if (float.IsNegativeInfinity(f[i])) continue;
            int cx = i % g.nx, cz = i / g.nx;
            float best = 0f;
            for (int k = 0; k < 8; k++)
            {
                int x = cx + kDx[k], z = cz + kDz[k];
                if (x < 0 || z < 0 || x >= g.nx || z >= g.nz) continue;
                int m = z * g.nx + x;
                float s = float.IsNegativeInfinity(f[m]) ? float.MaxValue : (f[i] - f[m]) / kDist[k];
                if (s > best) { best = s; rec[i] = m; }
            }
        }
        r.receiver = rec;
    }

    // Catchment area in descending filled-height order; a capped lake's depression is a sink (an endorheic basin:
    // what drains into it never leaves).
    static void Accumulate(Grid g, Result r)
    {
        int n = g.nx * g.nz;
        var f = r.filled;
        var rec = r.receiver;
        var order = new int[n];
        var keys = new float[n];
        for (int i = 0; i < n; i++) { order[i] = i; keys[i] = -f[i]; }
        Array.Sort(keys, order);   // highest first (Array.Sort is deterministic for the same input)
        var acc = new float[n];
        float a0 = g.cell * g.cell;
        for (int i = 0; i < n; i++) acc[i] = float.IsNegativeInfinity(f[i]) ? 0f : a0;
        if (g.inflowArea != null)
            for (int i = 0; i < n; i++)
                if (!float.IsNegativeInfinity(f[i]) && g.inflowArea[i] > 0f) acc[i] += g.inflowArea[i];
        // process strictly by descending filled height: receivers are always lower (by >= kEps / sqrt 2), so any
        // order with that property gives the same sums
        for (int j = 0; j < n; j++)
        {
            int i = order[j];
            if (rec[i] >= 0 && r.sinkOf[i] < 0) acc[rec[i]] += acc[i];
        }
        r.accumulation = acc;
    }

    // ---- lakes ----

    static void FindLakes(Grid g, Settings s, Result r)
    {
        int n = g.nx * g.nz;
        var lakeOf = new int[n];
        var sinkOf = new int[n];
        for (int i = 0; i < n; i++) { lakeOf[i] = -1; sinkOf[i] = -1; }
        var inComp = new bool[n];
        var below = new List<int>();
        var queue = new Queue<int>();
        var label = new int[n];
        for (int i = 0; i < n; i++) label[i] = -1;
        bool Wet(int i) => !float.IsNaN(g.h[i]) && r.filled[i] - g.h[i] > kWet;
        var stack = new Stack<int>();
        var cells = new List<int>();
        float a0 = g.cell * g.cell;
        int comp = 0;
        for (int i = 0; i < n; i++)
        {
            if (label[i] >= 0 || !Wet(i)) continue;
            cells.Clear();
            label[i] = comp; stack.Push(i);
            while (stack.Count > 0)
            {
                int c = stack.Pop();
                cells.Add(c);
                int cx = c % g.nx, cz = c / g.nx;
                for (int k = 0; k < 8; k++)
                {
                    int x = cx + kDx[k], z = cz + kDz[k];
                    if (x < 0 || z < 0 || x >= g.nx || z >= g.nz) continue;
                    int m = z * g.nx + x;
                    if (label[m] >= 0 || !Wet(m)) continue;
                    label[m] = comp; stack.Push(m);
                }
            }
            comp++;
            int pit = cells[0];
            float spill = float.MinValue, depth = 0f;
            double vol = 0, sx = 0, sz = 0, sw = 0;
            foreach (int c in cells)
            {
                if (g.h[c] < g.h[pit] || (g.h[c] == g.h[pit] && c < pit)) pit = c;
                spill = Mathf.Max(spill, r.filled[c]);
            }
            // a depression deeper than maxLakeDepth or larger than maxLakeArea holds a smaller lake: its level is
            // capped (and lowered further until the area fits); it does not reach the spill, so nothing flows out
            float level = Mathf.Min(spill, g.h[pit] + Mathf.Max(s.minLakeDepth, s.maxLakeDepth));
            foreach (int c in cells) inComp[c] = true;
            BelowLevel(g, pit, level, inComp, below, queue);
            if (s.maxLakeArea > 0f && below.Count * a0 > s.maxLakeArea)
            {
                float lo = g.h[pit], hi = level;
                for (int it = 0; it < 12; it++)
                {
                    float mid = 0.5f * (lo + hi);
                    BelowLevel(g, pit, mid, inComp, below, queue);
                    if (below.Count * a0 > s.maxLakeArea) hi = mid; else lo = mid;
                }
                level = lo;
                BelowLevel(g, pit, level, inComp, below, queue);
            }
            foreach (int c in cells) inComp[c] = false;
            bool full = level >= spill - 1e-4f;
            foreach (int c in below)
            {
                float d = level - g.h[c];
                depth = Mathf.Max(depth, d);
                vol += d * a0;
                Vector3 p = g.Centre(c, 0f);
                sx += p.x; sz += p.z; sw += 1;
            }
            float area = below.Count * a0;
            if (depth < s.minLakeDepth || area < s.minLakeArea || sw == 0) { ForceSink(g, cells, -1, r, sinkOf); continue; }
            double mx = sx / sw, mz = sz / sw, cxx = 0, czz = 0, cxz = 0;
            foreach (int c in below)
            {
                Vector3 p = g.Centre(c, 0f);
                double dx = p.x - mx, dz = p.z - mz;
                cxx += dx * dx; czz += dz * dz; cxz += dx * dz;
            }
            cxx /= sw; czz /= sw; cxz /= sw;
            double tr = cxx + czz, det = cxx * czz - cxz * cxz, disc = Math.Sqrt(Math.Max(0, tr * tr / 4 - det));
            double l1 = tr / 2 + disc, l2 = Math.Max(0, tr / 2 - disc);
            Vector2 axis = Math.Abs(cxz) > 1e-9 ? new Vector2((float)(l1 - czz), (float)cxz).normalized : (cxx >= czz ? Vector2.right : Vector2.up);
            int li = r.lakes.Count;
            r.lakes.Add(new Lake
            {
                pit = g.Centre(pit, g.h[pit]), spill = level, area = area, volume = (float)vol, maxDepth = depth, full = full,
                centre = new Vector2((float)mx, (float)mz), axis = axis,
                radii = new Vector2(2f * (float)Math.Sqrt(l1) + 0.5f * g.cell, 2f * (float)Math.Sqrt(l2) + 0.5f * g.cell),
            });
            foreach (int c in below) lakeOf[c] = li;
            if (!full) foreach (int c in cells) sinkOf[c] = li;
            ForceSink(g, cells, li, r, sinkOf);
        }
        r.lakeOf = lakeOf;
        r.sinkOf = sinkOf;
    }

    // The coarse boundary's forced sinks (hydro_core.find_lakes force_sink): a wet component touching a forced cell is a
    // closed basin; its lake (if one was kept) is no longer full, so it has no outlet river.
    static void ForceSink(Grid g, List<int> cells, int lake, Result r, int[] sinkOf)
    {
        if (g.forceSink == null) return;
        bool touches = false, allSink = true;
        foreach (int c in cells) { if (g.forceSink[c]) touches = true; if (sinkOf[c] < 0) allSink = false; }
        if (!touches || allSink) return;
        if (lake >= 0) r.lakes[lake].full = false;
        foreach (int c in cells) sinkOf[c] = lake >= 0 ? lake : kSinkNoLake;
    }

    // The cells of the marked component under `level`, 8-connected to the pit.
    static void BelowLevel(Grid g, int pit, float level, bool[] inComp, List<int> into, Queue<int> queue)
    {
        into.Clear();
        var seen = new HashSet<int> { pit };
        queue.Clear();
        queue.Enqueue(pit);
        while (queue.Count > 0)
        {
            int c = queue.Dequeue();
            into.Add(c);
            int cx = c % g.nx, cz = c / g.nx;
            for (int k = 0; k < 8; k++)
            {
                int x = cx + kDx[k], z = cz + kDz[k];
                if (x < 0 || z < 0 || x >= g.nx || z >= g.nz) continue;
                int m = z * g.nx + x;
                if (!inComp[m] || seen.Contains(m) || !(g.h[m] < level)) continue;
                seen.Add(m);
                queue.Enqueue(m);
            }
        }
    }

    // ---- rivers ----

    static void FindRivers(Grid g, Settings s, Result r)
    {
        if (s.sizeFromDischarge) { FindRiversWorld(g, s, r); return; }
        int n = g.nx * g.nz;
        var acc = r.accumulation;
        var rec = r.receiver;
        bool IsRiver(int i) => acc[i] >= s.minCatchment && r.lakeOf[i] < 0 && r.sinkOf[i] < 0 && !float.IsNaN(g.h[i]);
        // upstream river count per cell
        var fed = new bool[n];
        for (int i = 0; i < n; i++)
            if (IsRiver(i) && rec[i] >= 0) fed[rec[i]] = true;
        var riverAt = new int[n];      // river index whose path visited the cell (-1 none)
        var indexAt = new int[n];      // position in that river's raw path
        for (int i = 0; i < n; i++) riverAt[i] = -1;

        var path = new List<int>();
        for (int src = 0; src < n; src++)
        {
            if (!IsRiver(src) || fed[src] || riverAt[src] >= 0) continue;
            int ri = r.rivers.Count;
            var river = new River();
            // a lake outlet: the source drains a lake if a lake cell flows into it
            int cx0 = src % g.nx, cz0 = src / g.nx;
            for (int k = 0; k < 8 && river.fromLake < 0; k++)
            {
                int x = cx0 + kDx[k], z = cz0 + kDz[k];
                if (x < 0 || z < 0 || x >= g.nx || z >= g.nz) continue;
                int m = z * g.nx + x;
                if (r.lakeOf[m] >= 0 && rec[m] == src && r.lakes[r.lakeOf[m]].full) river.fromLake = r.lakeOf[m];
            }
            path.Clear();
            int c = src;
            while (true)
            {
                path.Add(c);
                riverAt[c] = ri; indexAt[c] = path.Count - 1;
                int next = rec[c];
                if (next < 0) { river.leavesGrid = true; break; }
                if (r.lakeOf[next] >= 0) { path.Add(next); river.toLake = r.lakeOf[next]; break; }
                if (r.sinkOf[next] >= 0) { river.toLake = r.sinkOf[next] < r.lakes.Count ? r.sinkOf[next] : -1; break; }   // into a closed basin: ends on its rim
                if (riverAt[next] >= 0) { path.Add(next); river.toRiver = riverAt[next]; break; }
                c = next;
            }
            if (path.Count < 2 || (river.fromLake < 0 && path.Count < kMinCells)) continue;   // a cell or two of seep: no river
            BuildRiver(g, s, r, river, path);
            r.rivers.Add(river);
        }
    }

    // The discharge mode's rivers: as FindRivers, but at a confluence the main stem is world data, not trace order:
    // the river donor with the larger catchment continues through the confluence (ties: the lower cell index, which
    // on windows aligned to the world cell lattice is the lower world cell index); every other donor's river ends
    // there and joins it. So two overlapping region solves end the same branch at the same confluence, and the
    // meander's end taper and the running-min bed upstream of it do not depend on where each window found its sources.
    static void FindRiversWorld(Grid g, Settings s, Result r)
    {
        int n = g.nx * g.nz;
        var acc = r.accumulation;
        var rec = r.receiver;
        bool IsRiver(int i) => acc[i] >= s.minCatchment && r.lakeOf[i] < 0 && r.sinkOf[i] < 0 && !float.IsNaN(g.h[i]);
        var fed = new bool[n];
        var main = new int[n];         // the main river donor of each cell (-1 none)
        for (int i = 0; i < n; i++) main[i] = -1;
        for (int i = 0; i < n; i++)
        {
            if (!IsRiver(i) || rec[i] < 0) continue;
            int m = rec[i];
            fed[m] = true;
            int b = main[m];
            if (b < 0 || acc[i] > acc[b] || (acc[i] == acc[b] && i < b)) main[m] = i;
        }
        var ownerPath = new int[n];    // the traced path a cell lies on (not as its end cell), -1 none
        for (int i = 0; i < n; i++) ownerPath[i] = -1;
        var pathRiver = new List<int>();   // traced path -> river index (-1: too short, no river)
        var joins = new List<(int river, int cell)>();
        var path = new List<int>();
        for (int src = 0; src < n; src++)
        {
            if (!IsRiver(src) || fed[src]) continue;
            int pi = pathRiver.Count;
            var river = new River();
            int cx0 = src % g.nx, cz0 = src / g.nx;
            for (int k = 0; k < 8 && river.fromLake < 0; k++)
            {
                int x = cx0 + kDx[k], z = cz0 + kDz[k];
                if (x < 0 || z < 0 || x >= g.nx || z >= g.nz) continue;
                int m = z * g.nx + x;
                if (r.lakeOf[m] >= 0 && rec[m] == src && r.lakes[r.lakeOf[m]].full) river.fromLake = r.lakeOf[m];
            }
            path.Clear();
            int c = src, joinCell = -1;
            while (true)
            {
                path.Add(c);
                ownerPath[c] = pi;
                int next = rec[c];
                if (next < 0) { river.leavesGrid = true; break; }
                if (r.lakeOf[next] >= 0) { path.Add(next); river.toLake = r.lakeOf[next]; break; }
                if (r.sinkOf[next] >= 0) { river.toLake = r.sinkOf[next] < r.lakes.Count ? r.sinkOf[next] : -1; break; }   // into a closed basin: ends on its rim
                if (main[next] >= 0 && main[next] != c) { path.Add(next); joinCell = next; break; }   // a side branch: joins the main stem
                c = next;
            }
            if (path.Count < 2 || (river.fromLake < 0 && path.Count < kMinCells)) { pathRiver.Add(-1); continue; }
            pathRiver.Add(r.rivers.Count);
            if (joinCell >= 0) joins.Add((r.rivers.Count, joinCell));
            BuildRiver(g, s, r, river, path);
            r.rivers.Add(river);
        }
        foreach (var (ri, cell) in joins)
        {
            int op = ownerPath[cell];
            r.rivers[ri].toRiver = op >= 0 ? pathRiver[op] : -1;
        }
    }

    static void BuildRiver(Grid g, Settings s, Result r, River river, List<int> path)
    {
        int m = path.Count;
        var xz = new List<Vector2>(m);
        var fill = new List<float>(m);
        var area = new List<float>(m);
        var gr = new List<float>(m);
        foreach (int c in path)
        {
            Vector3 p = g.Centre(c, 0f);
            xz.Add(new Vector2(p.x, p.z));
            fill.Add(r.filled[c]);
            area.Add(r.accumulation[c]);
            gr.Add(float.IsNaN(g.h[c]) ? r.filled[c] : g.h[c]);
        }
        for (int pass = 0; pass < s.smoothing; pass++) Chaikin(xz, fill, area, gr);
        bool world = s.sizeFromDischarge;
        river.entersGrid = g.inflowArea != null && g.inflowArea[path[0]] > 0f;
        // a natural source tapers in; a river entering from outside the grid (edge inflow) is already full size there
        bool natural = river.fromLake < 0 && !(world && river.entersGrid);
        if (world) MeanderWorld(g, s, xz, fill, area, !river.entersGrid, !river.leavesGrid);
        else Meander(g, s, xz, fill, area);
        int k = xz.Count;
        river.points = new Vector3[k];
        river.width = new float[k];
        river.depth = new float[k];
        river.ground = new float[k];
        river.surface = new float[k];
        river.discharge = new float[k];
        river.area = new float[k];
        river.slope = new float[k];
        float arc = 0f, prevBed = float.MaxValue;
        for (int i = 0; i < k; i++)
        {
            if (i > 0) arc += Vector2.Distance(xz[i], xz[i - 1]);
            // the local slope of the filled surface (over ~4 points): on steep ground the river only incises a little
            int ia = Mathf.Max(0, i - 2), ib = Mathf.Min(k - 1, i + 2);
            float runAB = 0f;
            for (int t = ia; t < ib; t++) runAB += Vector2.Distance(xz[t], xz[t + 1]);
            float slopeHere = runAB > 1e-4f ? Mathf.Max(0f, fill[ia] - fill[ib]) / runAB : 0f;
            float incise = Mathf.Lerp(1f, kSteepIncision, Mathf.Clamp01((slopeHere - 0.05f) / 0.35f));
            float w, d;
            if (world) ChannelSize(s, s.runoff * Mathf.Max(area[i], 1f), slopeHere, incise, out w, out d, out _);
            else
            {
                float q = Mathf.Max(area[i], 1f) / Mathf.Max(1f, s.minCatchment);
                w = Mathf.Clamp(s.baseWidth * Mathf.Pow(q, 0.5f), s.widthRange.x, s.widthRange.y);
                d = Mathf.Clamp(s.baseDepth * Mathf.Pow(q, 0.4f), s.depthRange.x, s.depthRange.y) * incise;
            }
            if (natural)
            {
                float taper = Mathf.Clamp01(arc / kSourceTaper);
                taper = taper * taper * (3f - 2f * taper);
                w = Mathf.Lerp(0.5f * w, w, taper);
                d *= taper;
            }
            // pools and riffles: the width swells and narrows along the course (deterministic: by world position in
            // the discharge mode, by arc length from the source in the legacy mode)
            if (s.widthVariation > 0f)
            {
                if (world) w *= 1f + s.widthVariation * Mathf.Clamp(kWidthNoiseGain * WorldNoise(xz[i], 5f * w, kSeedWidth), -1f, 1f);
                else w *= 1f + s.widthVariation * (Noise1(arc / (5f * w) + path[0] * 0.013f) * 2f - 1f);
            }
            // never narrower than the range (the water field's 1 m cells alias a narrower channel into squares)
            if (world) w = Mathf.Clamp(w, s.widthRange.x, s.widthRange.y);
            float bed = fill[i] - d;
            if (i > 0) bed = Mathf.Min(bed, prevBed - s.minSlope * Vector2.Distance(xz[i], xz[i - 1]));
            prevBed = bed;
            river.points[i] = new Vector3(xz[i].x, bed, xz[i].y);
            river.width[i] = w;
            river.depth[i] = fill[i] - bed;   // the actual depth below the filled surface after the running min
            river.ground[i] = gr[i];
            river.surface[i] = bed + kSurfaceShare * d;   // near the bank top: small streams are not trenches
            river.area[i] = area[i];
            river.discharge[i] = s.runoff * area[i];
            river.slope[i] = slopeHere;
        }
    }

    // ---- discharge sizing: Manning on the carve's own cross-section (channel_section.py, Task 2) ----

    // Width, carve depth and normal depth of the channel carrying Q (m^3/s) on a fall of `slope` per metre, incised by
    // `incise` (BuildRiver's steep-slope share): w = clamp(kw Q^0.5); h_n self-consistent with d = clamp(kd h_n) at
    // S = max(slope, minSlope); d = max(incise clamp(kd h_n), h_n / 0.85).
    public static void ChannelSize(Settings s, float Q, float slope, float incise, out float width, out float depth, out float normalDepth)
    {
        width = Mathf.Clamp(s.widthCoef * Mathf.Sqrt(Mathf.Max(Q, 0f)), s.widthRange.x, s.widthRange.y);
        normalDepth = NormalDepth(s, Q, Mathf.Max(slope, s.minSlope), width);
        depth = Mathf.Max(incise * Mathf.Clamp(s.depthFactor * normalDepth, s.depthRange.x, s.depthRange.y), normalDepth / kSurfaceShare);
    }

    const double kNormalLo = 0.005, kNormalHi = 4.0;   // m: the bisection's bracket (the carve depth is at most 4 m)
    const int kNormalSteps = 12;

    // The self-consistent Manning normal depth (m) of a channel of width w whose carve depth follows the water,
    // d = clamp(kd h): a fixed 12-step bisection on log h (0.08 % at the end). Water above the bank top (h > d) spills
    // onto the floodplain, so h never exceeds d.
    public static float NormalDepth(Settings s, float Q, float slope, float width)
    {
        double lo = Math.Log(kNormalLo), hi = Math.Log(kNormalHi);
        for (int it = 0; it < kNormalSteps; it++)
        {
            double mid = 0.5 * (lo + hi), h = Math.Exp(mid);
            double d = Math.Min(Math.Max(s.depthFactor * h, s.depthRange.x), s.depthRange.y);
            if (ManningQ(h, width, d, slope, s.manningN) > Q) hi = mid; else lo = mid;
        }
        return (float)Math.Exp(0.5 * (lo + hi));
    }

    // Manning discharge (m^3/s) at axis depth h in the cut d * smootherstep(r / 1.6 hw) of width w: area exact, wetted
    // perimeter by 16-point Gauss-Legendre over the bank (channel_section.section). h > d: +infinity (bank full).
    public static double ManningQ(double h, double width, double d, double slope, double n)
    {
        if (h <= 0.0) return 0.0;
        if (h > d) return double.PositiveInfinity;
        double L = 0.8 * width;                 // 1.6 hw
        double us = InvSmootherstep(h / d);     // the waterline, in units of L
        double A = 2.0 * L * (h * us - d * IntSmootherstep(us));
        double P = 0.0, half = 0.5 * us;
        for (int q = 0; q < kGLx.Length; q++)
        {
            double u = half * (kGLx[q] + 1.0);
            double ds = d * DSmootherstep(u) / L;
            P += kGLw[q] * Math.Sqrt(1.0 + ds * ds);
        }
        P *= 2.0 * L * half;
        if (A <= 0.0 || P <= 0.0) return 0.0;
        double R = A / P;
        return A * Math.Pow(R, 2.0 / 3.0) * Math.Sqrt(Math.Max(slope, 0.0)) / n;
    }

    static double Smootherstep(double u) => u * u * u * (u * (u * 6.0 - 15.0) + 10.0);
    static double DSmootherstep(double u) => 30.0 * u * u * (1.0 - u) * (1.0 - u);
    static double IntSmootherstep(double u) => u * u * u * u * (u * (u - 3.0) + 2.5);   // the integral of smootherstep over [0, u]

    static double InvSmootherstep(double y)
    {
        if (y <= 0.0) return 0.0;
        if (y >= 1.0) return 1.0;
        double lo = 0.0, hi = 1.0;
        for (int it = 0; it < 40; it++) { double mid = 0.5 * (lo + hi); if (Smootherstep(mid) < y) lo = mid; else hi = mid; }
        return 0.5 * (lo + hi);
    }

    static readonly double[] kGLx, kGLw;   // 16-point Gauss-Legendre on [-1, 1]

    static HydrologySolver()
    {
        const int N = 16;
        kGLx = new double[N]; kGLw = new double[N];
        for (int i = 0; i < N; i++)
        {
            double x = Math.Cos(Math.PI * (i + 0.75) / (N + 0.5)), dp = 0.0;
            for (int it = 0; it < 100; it++)
            {
                double p0 = 1.0, p1 = x;
                for (int k = 2; k <= N; k++) { double p2 = ((2 * k - 1) * x * p1 - (k - 1) * p0) / k; p0 = p1; p1 = p2; }
                dp = N * (x * p1 - p0) / (x * x - 1.0);
                double dx = p1 / dp;
                x -= dx;
                if (Math.Abs(dx) < 1e-15) break;
            }
            kGLx[i] = x; kGLw[i] = 2.0 / ((1.0 - x * x) * dp * dp);
        }
    }

    // ---- world-anchored noise (meander and width variation in the discharge mode) ----

    const float kMeanderGain = 1.64f;    // the world noise's RMS (0.43) to today's two sines' (0.75) (world_meander.py)
    const float kWidthNoiseGain = 1.17f; // to the RMS of the legacy 1-D noise (0.50)
    const uint kSeedMeander1 = 101u, kSeedMeander2 = 202u, kSeedWidth = 303u;

    // Zero-mean value noise of world xz at lattice `spacing` (m), two octaves blended by log2(spacing) so it changes
    // continuously with the spacing (a river's width, hence its meander wavelength, differs a little between two
    // region solves). Managed and pure: safe on any thread.
    public static float WorldNoise(Vector2 p, float spacing, uint seed)
    {
        double lg = Math.Log(Math.Max(spacing, 1e-3f), 2.0), k = Math.Floor(lg), t = lg - k;
        double sa = Math.Pow(2.0, k), sb = 2.0 * sa;
        uint ko = unchecked((uint)(int)k);
        double na = 2.0 * ValueNoise2(p.x / sa, p.y / sa, unchecked(seed + ko)) - 1.0;
        double nb = 2.0 * ValueNoise2(p.x / sb, p.y / sb, unchecked(seed + ko + 1u)) - 1.0;
        return (float)(((1.0 - t) * na + t * nb) / Math.Sqrt((1.0 - t) * (1.0 - t) + t * t));
    }

    static double ValueNoise2(double x, double z, uint seed)
    {
        double fx = Math.Floor(x), fz = Math.Floor(z);
        long ix = (long)fx, iz = (long)fz;
        double tx = x - fx, tz = z - fz;
        double u = tx * tx * (3.0 - 2.0 * tx), v = tz * tz * (3.0 - 2.0 * tz);
        double a = Lattice(ix, iz, seed), b = Lattice(ix + 1, iz, seed), c = Lattice(ix, iz + 1, seed), dd = Lattice(ix + 1, iz + 1, seed);
        return (a + (b - a) * u) * (1.0 - v) + (c + (dd - c) * u) * v;
    }

    static double Lattice(long ix, long iz, uint seed) => (Hash(Hash(unchecked((uint)ix), unchecked((uint)iz)), seed) & 0xFFFF) / 65535.0;

    // The discharge mode's meander: as Meander, but the swing is world noise sampled at the unmeandered point (so it
    // does not depend on where the solve found the river's source), and the ends taper only at true ends: not where
    // the river enters from outside the grid (taperStart false) nor where it leaves it (taperEnd false).
    static void MeanderWorld(Grid g, Settings s, List<Vector2> xz, List<float> fill, List<float> area, bool taperStart, bool taperEnd)
    {
        int n = xz.Count;
        if (s.meander <= 0f || n < 6) return;
        var arcs = new float[n];
        for (int i = 1; i < n; i++) arcs[i] = arcs[i - 1] + Vector2.Distance(xz[i], xz[i - 1]);
        float total = arcs[n - 1];
        var outp = new Vector2[n];
        for (int i = 0; i < n; i++)
        {
            int a = Mathf.Max(0, i - 2), b = Mathf.Min(n - 1, i + 2);
            Vector2 dir = (xz[b] - xz[a]);
            dir = dir.sqrMagnitude > 1e-8f ? dir.normalized : Vector2.right;
            Vector2 side = new Vector2(-dir.y, dir.x);
            float run = arcs[b] - arcs[a];
            float slope = run > 1e-4f ? Mathf.Max(0f, fill[a] - fill[b]) / run : 0f;
            float flat = 1f - Mathf.Clamp01((slope - 0.004f) / 0.03f);
            float w = Mathf.Clamp(s.widthCoef * Mathf.Sqrt(s.runoff * Mathf.Max(area[i], 1f)), s.widthRange.x, s.widthRange.y);
            float lambda = 11f * w;
            float ends = (taperStart ? Mathf.Clamp01(arcs[i] / lambda) : 1f) * (taperEnd ? Mathf.Clamp01((total - arcs[i]) / lambda) : 1f);
            float amp = Mathf.Min(s.meander * w, 15f) * flat * ends;
            float o = amp * kMeanderGain * (WorldNoise(xz[i], 0.25f * lambda, kSeedMeander1) + 0.35f * WorldNoise(xz[i], 0.25f * 0.43f * lambda, kSeedMeander2));
            for (int k = 0; k < 4 && o != 0f; k++)
            {
                float hg = SampleH(g, xz[i] + side * o);
                if (float.IsNaN(hg) || hg <= fill[i] + 0.25f) break;
                o *= 0.5f;
                if (k == 3) o = 0f;
            }
            outp[i] = xz[i] + side * o;
        }
        for (int i = 0; i < n; i++) xz[i] = outp[i];
    }

    // Meanders: the centreline swings sideways on flat ground (amplitude ~ meander widths, wavelength ~ 11
    // widths, as natural meanders), tapered to zero at both ends and wherever the swing would put the channel on
    // ground above the filled surface (it may not climb a valley side). The bed stays the path's (monotone).
    static void Meander(Grid g, Settings s, List<Vector2> xz, List<float> fill, List<float> area)
    {
        int n = xz.Count;
        if (s.meander <= 0f || n < 6) return;
        var arcs = new float[n];
        for (int i = 1; i < n; i++) arcs[i] = arcs[i - 1] + Vector2.Distance(xz[i], xz[i - 1]);
        float total = arcs[n - 1];
        var outp = new Vector2[n];
        uint h = (uint)(xz[0].x * 73.0f) ^ (uint)(xz[0].y * 19.0f);
        float phase = (h % 1000u) / 1000f * 6.2831853f;
        for (int i = 0; i < n; i++)
        {
            int a = Mathf.Max(0, i - 2), b = Mathf.Min(n - 1, i + 2);
            Vector2 dir = (xz[b] - xz[a]);
            dir = dir.sqrMagnitude > 1e-8f ? dir.normalized : Vector2.right;
            Vector2 side = new Vector2(-dir.y, dir.x);
            float run = arcs[b] - arcs[a];
            float slope = run > 1e-4f ? Mathf.Max(0f, fill[a] - fill[b]) / run : 0f;
            float flat = 1f - Mathf.Clamp01((slope - 0.004f) / 0.03f);
            float q = Mathf.Max(area[i], 1f) / Mathf.Max(1f, s.minCatchment);
            float w = Mathf.Clamp(s.baseWidth * Mathf.Pow(q, 0.5f), s.widthRange.x, s.widthRange.y);
            float lambda = 11f * w;
            float ends = Mathf.Clamp01(arcs[i] / lambda) * Mathf.Clamp01((total - arcs[i]) / lambda);
            float amp = Mathf.Min(s.meander * w, 15f) * flat * ends;
            float o = amp * (Mathf.Sin(6.2831853f * arcs[i] / lambda + phase) + 0.35f * Mathf.Sin(6.2831853f * arcs[i] / (0.43f * lambda) + 2f * phase));
            // never onto ground above the water's filled surface: halve the swing until it is not
            for (int k = 0; k < 4 && o != 0f; k++)
            {
                float hg = SampleH(g, xz[i] + side * o);
                if (float.IsNaN(hg) || hg <= fill[i] + 0.25f) break;
                o *= 0.5f;
                if (k == 3) o = 0f;
            }
            outp[i] = xz[i] + side * o;
        }
        for (int i = 0; i < n; i++) xz[i] = outp[i];
    }

    // Bilinear ground height at xz (NaN outside or without ground).
    static float SampleH(Grid g, Vector2 p)
    {
        float fx = (p.x - g.origin.x) / g.cell - 0.5f, fz = (p.y - g.origin.y) / g.cell - 0.5f;
        int x0 = Mathf.FloorToInt(fx), z0 = Mathf.FloorToInt(fz);
        if (x0 < 0 || z0 < 0 || x0 + 1 >= g.nx || z0 + 1 >= g.nz) return float.NaN;
        float tx = fx - x0, tz = fz - z0;
        float a = g.h[z0 * g.nx + x0], b = g.h[z0 * g.nx + x0 + 1], c = g.h[(z0 + 1) * g.nx + x0], d = g.h[(z0 + 1) * g.nx + x0 + 1];
        return Mathf.Lerp(Mathf.Lerp(a, b, tx), Mathf.Lerp(c, d, tx), tz);
    }

    // ---- river rocks: boulders on the bed and banks, more on steep riffles and at waterfall feet ----

    static void PlaceRocks(Settings s, Result r)
    {
        if (s.rockSpacing <= 0f) return;
        for (int ri = 0; ri < r.rivers.Count; ri++)
        {
            var v = r.rivers[ri];
            float next = 0f, nextStep = 0f, arc = 0f;
            for (int i = 1; i < v.points.Length; i++)
            {
                Vector3 a = v.points[i - 1], b = v.points[i];
                float run = new Vector2(b.x - a.x, b.z - a.z).magnitude;
                arc += run;
                float slope = run > 1e-4f ? Mathf.Max(0f, a.y - b.y) / run : 0f;
                Vector2 dir = new Vector2(b.x - a.x, b.z - a.z);
                dir = dir.sqrMagnitude > 1e-8f ? dir.normalized : Vector2.right;
                Vector2 side = new Vector2(-dir.y, dir.x);
                float hw = 0.5f * v.width[i];
                uint h = Hash((uint)ri, (uint)i);
                if (slope >= 0.2f)
                {
                    // a cascade: every 9..14 m a step of 3..5 big boulders across the channel (the white water forms on
                    // them), their base 15 % of their size under the water (the drawn rock's pivot is its base), so most
                    // of each boulder stands out of the whitewater
                    if (arc < nextStep) continue;
                    nextStep = arc + 9f + 5f * ((h >> 4) & 0xFF) / 255f;
                    int count = 3 + (int)(h % 3u);
                    for (int k = 0; k < count; k++)
                    {
                        uint hk = Hash(h, (uint)k + 1u);
                        float lat = ((k + 0.5f) / count * 2f - 1f) * 0.8f * hw + (((hk >> 8) & 0xFF) / 255f - 0.5f) * 0.25f * hw;
                        float size = Mathf.Lerp(1.5f, 4f, (hk >> 24) / 255f) * Mathf.Lerp(0.85f, 1.15f, 1f - Mathf.Abs(lat) / Mathf.Max(0.5f, hw));
                        float along = (((hk >> 16) & 0xFF) / 255f - 0.5f) * 1.5f;
                        Vector2 p = new Vector2(b.x, b.z) + side * lat + dir * along;
                        r.rocks.Add(new Rock { position = new Vector3(p.x, v.surface[i] - 0.15f * size, p.y), size = size, seed = hk, river = ri });
                    }
                    continue;
                }
                // calm reaches: a few boulders on the banks
                if (arc < next) continue;
                next = arc + s.rockSpacing;
                float u0 = (h & 0xFF) / 255f, u1 = ((h >> 8) & 0xFF) / 255f, u2 = ((h >> 16) & 0xFF) / 255f;
                if (u0 > 0.25f) continue;
                float latC = (0.8f + 0.35f * u2) * (u1 > 0.5f ? 1f : -1f) * hw;
                float sizeC = Mathf.Lerp(0.9f, 2f, (h >> 24) / 255f);
                float uC = Mathf.Clamp01(Mathf.Abs(latC) / Mathf.Max(0.5f, hw) / 1.6f);
                float onCut = b.y + v.depth[i] * (uC * uC * uC * (uC * (uC * 6f - 15f) + 10f));
                r.rocks.Add(new Rock { position = new Vector3(b.x + side.x * latC, Mathf.Max(onCut, v.surface[i] - 0.35f * sizeC), b.z + side.y * latC), size = sizeC, seed = h, river = ri });
            }
        }
        // a heap of boulders at every waterfall's foot
        foreach (var f in r.falls)
            for (int k = 0; k < 6; k++)
            {
                uint h = Hash((uint)f.river + 7919u, (uint)(f.to * 8 + k));
                float ang = (h & 0xFFF) / 4095f * 6.2831853f, rad = 1f + ((h >> 12) & 0xFF) / 255f * 4f;
                r.rocks.Add(new Rock { position = f.foot + new Vector3(Mathf.Cos(ang) * rad, 0.2f, Mathf.Sin(ang) * rad), size = 1.2f + (h >> 24) / 255f * 1.8f, seed = h, river = f.river });
            }
    }

    // Smooth 1-D value noise, 0..1 (managed: safe on any thread).
    static float Noise1(float x)
    {
        float i = Mathf.Floor(x), f = x - i;
        float u = f * f * (3f - 2f * f);
        float a = (Hash((uint)(int)i, 17u) & 0xFFFF) / 65535f, b = (Hash((uint)(int)(i + 1f), 17u) & 0xFFFF) / 65535f;
        return Mathf.Lerp(a, b, u);
    }

    static uint Hash(uint a, uint b)
    {
        uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u) * 0x85EBCA6Bu;
        h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
        return h;
    }

    static void Chaikin(List<Vector2> p, List<float> a, List<float> b, List<float> c)
    {
        int n = p.Count;
        if (n < 3) return;
        var p2 = new List<Vector2>(2 * n); var a2 = new List<float>(2 * n); var b2 = new List<float>(2 * n); var c2 = new List<float>(2 * n);
        p2.Add(p[0]); a2.Add(a[0]); b2.Add(b[0]); c2.Add(c[0]);
        for (int i = 0; i < n - 1; i++)
        {
            p2.Add(Vector2.Lerp(p[i], p[i + 1], 0.25f)); a2.Add(Mathf.Lerp(a[i], a[i + 1], 0.25f)); b2.Add(Mathf.Lerp(b[i], b[i + 1], 0.25f)); c2.Add(Mathf.Lerp(c[i], c[i + 1], 0.25f));
            p2.Add(Vector2.Lerp(p[i], p[i + 1], 0.75f)); a2.Add(Mathf.Lerp(a[i], a[i + 1], 0.75f)); b2.Add(Mathf.Lerp(b[i], b[i + 1], 0.75f)); c2.Add(Mathf.Lerp(c[i], c[i + 1], 0.75f));
        }
        p2.Add(p[n - 1]); a2.Add(a[n - 1]); b2.Add(b[n - 1]); c2.Add(c[n - 1]);
        p.Clear(); p.AddRange(p2); a.Clear(); a.AddRange(a2); b.Clear(); b.AddRange(b2); c.Clear(); c.AddRange(c2);
    }

    // ---- waterfalls ----

    static void FindFalls(Settings s, Result r)
    {
        for (int ri = 0; ri < r.rivers.Count; ri++)
        {
            var pts = r.rivers[ri].points;
            int i = 0;
            while (i < pts.Length - 1)
            {
                // the farthest j within fallRun of i
                int j = i;
                float run = 0f;
                while (j + 1 < pts.Length)
                {
                    float step = Vector2.Distance(new Vector2(pts[j].x, pts[j].z), new Vector2(pts[j + 1].x, pts[j + 1].z));
                    if (run + step > s.fallRun) break;
                    run += step; j++;
                }
                // a free fall, not a steep cascade: more than fallDrop down AND steeper than kFallSlope (~56 deg)
                if (j > i && pts[i].y - pts[j].y > s.fallDrop && pts[i].y - pts[j].y > kFallSlope * Mathf.Max(run, 0.1f))
                {
                    // grow it while each step stays that steep (a 45-degree slope below is a cascade: the ribbon)
                    int end = j;
                    while (end + 1 < pts.Length)
                    {
                        float stepRun = Vector2.Distance(new Vector2(pts[end].x, pts[end].z), new Vector2(pts[end + 1].x, pts[end + 1].z));
                        float stepDrop = pts[end].y - pts[end + 1].y;
                        if (stepDrop <= kFallSlope * 0.8f * Mathf.Max(stepRun, 0.05f)) break;
                        end++;
                    }
                    r.falls.Add(new Fall { river = ri, from = i, to = end, top = pts[i], foot = pts[end], drop = pts[i].y - pts[end].y });
                    i = end + 1;
                }
                else i++;
            }
        }
    }

    // ---- a small deterministic min-heap on (height, index) ----

    sealed class MinHeap
    {
        float[] _k; int[] _v; int _n;
        public MinHeap(int cap) { _k = new float[cap]; _v = new int[cap]; }
        public int Count => _n;
        static bool Less(float ka, int va, float kb, int vb) => ka < kb || (ka == kb && va < vb);
        public void Push(float k, int v)
        {
            if (_n == _k.Length) { Array.Resize(ref _k, _n * 2); Array.Resize(ref _v, _n * 2); }
            int i = _n++;
            while (i > 0)
            {
                int p = (i - 1) >> 1;
                if (!Less(k, v, _k[p], _v[p])) break;
                _k[i] = _k[p]; _v[i] = _v[p]; i = p;
            }
            _k[i] = k; _v[i] = v;
        }
        public void Pop(out float k, out int v)
        {
            k = _k[0]; v = _v[0];
            float lk = _k[--_n]; int lv = _v[_n];
            int i = 0;
            while (true)
            {
                int c = 2 * i + 1;
                if (c >= _n) break;
                if (c + 1 < _n && Less(_k[c + 1], _v[c + 1], _k[c], _v[c])) c++;
                if (!Less(_k[c], _v[c], lk, lv)) break;
                _k[i] = _k[c]; _v[i] = _v[c]; i = c;
            }
            _k[i] = lk; _v[i] = lv;
        }
    }
}
