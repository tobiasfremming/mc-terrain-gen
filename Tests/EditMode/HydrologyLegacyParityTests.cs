using System;
using System.Collections.Generic;
using UnityEngine;
using NUnit.Framework;

// FROZEN: HydrologySolver as of 6ec67c9~1 (unchanged since 3f1031c), the reference for the legacy mode. Do not edit.
namespace TerrainGen.Tests
{
    internal static class HydrologySolverPre3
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

            public static Settings Default => new Settings
            {
                minCatchment = 60000f, baseWidth = 5f, baseDepth = 0.6f, widthRange = new Vector2(3.5f, 40f), depthRange = new Vector2(0.4f, 4f),
                minSlope = 5e-4f, minLakeDepth = 0.5f, minLakeArea = 1500f, maxLakeDepth = 15f, maxLakeArea = 250000f, fallDrop = 2.5f, fallRun = 6f, smoothing = 2,
                meander = 1.2f, widthVariation = 0.3f, rockSpacing = 6f,
            };
        }

        // The input: heights (world y) at cell centres; NaN = no ground (an outlet).
        public sealed class Grid
        {
            public Vector2 origin;   // world xz of cell (0,0)'s min corner
            public float cell;
            public int nx, nz;
            public float[] h;
            public Vector3 Centre(int i, float y) => new Vector3(origin.x + (i % nx + 0.5f) * cell, y, origin.y + (i / nx + 0.5f) * cell);
        }

        public sealed class River
        {
            public Vector3[] points;   // xz on the smoothed path, y = the bed
            public float[] width, depth, ground, surface;   // surface: bed + 0.75 depth (the water level)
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
        static readonly int[] kDx = { 0, -1, 1, 0, -1, 1, -1, 1 };
        static readonly int[] kDz = { -1, 0, 0, 1, -1, -1, 1, 1 };
        static readonly float[] kDist = { 1f, 1f, 1f, 1f, 1.41421356f, 1.41421356f, 1.41421356f, 1.41421356f };

        public static Result Solve(Grid g, Settings s)
        {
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
                if (depth < s.minLakeDepth || area < s.minLakeArea || sw == 0) continue;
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
            }
            r.lakeOf = lakeOf;
            r.sinkOf = sinkOf;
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
                    if (r.sinkOf[next] >= 0) { river.toLake = r.sinkOf[next]; break; }   // into a closed basin: ends on its rim
                    if (riverAt[next] >= 0) { path.Add(next); river.toRiver = riverAt[next]; break; }
                    c = next;
                }
                if (path.Count < 2 || (river.fromLake < 0 && path.Count < kMinCells)) continue;   // a cell or two of seep: no river
                BuildRiver(g, s, r, river, path);
                r.rivers.Add(river);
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
            Meander(g, s, xz, fill, area);
            int k = xz.Count;
            river.points = new Vector3[k];
            river.width = new float[k];
            river.depth = new float[k];
            river.ground = new float[k];
            river.surface = new float[k];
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
                float q = Mathf.Max(area[i], 1f) / Mathf.Max(1f, s.minCatchment);
                float w = Mathf.Clamp(s.baseWidth * Mathf.Pow(q, 0.5f), s.widthRange.x, s.widthRange.y);
                float d = Mathf.Clamp(s.baseDepth * Mathf.Pow(q, 0.4f), s.depthRange.x, s.depthRange.y) * incise;
                if (river.fromLake < 0)
                {
                    float taper = Mathf.Clamp01(arc / kSourceTaper);
                    taper = taper * taper * (3f - 2f * taper);
                    w = Mathf.Lerp(0.5f * w, w, taper);
                    d *= taper;
                }
                // pools and riffles: the width swells and narrows along the course (deterministic, by arc length)
                if (s.widthVariation > 0f)
                    w *= 1f + s.widthVariation * (Noise1(arc / (5f * w) + path[0] * 0.013f) * 2f - 1f);
                float bed = fill[i] - d;
                if (i > 0) bed = Mathf.Min(bed, prevBed - s.minSlope * Vector2.Distance(xz[i], xz[i - 1]));
                prevBed = bed;
                river.points[i] = new Vector3(xz[i].x, bed, xz[i].y);
                river.width[i] = w;
                river.depth[i] = fill[i] - bed;   // the actual depth below the filled surface after the running min
                river.ground[i] = gr[i];
                river.surface[i] = bed + 0.85f * d;   // near the bank top: small streams are not trenches
            }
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

    // The legacy mode (sizeFromDischarge false) is bit-identical to the solver before Task 3, in this runtime: a frozen
    // copy of that solver (HydrologySolverPre3 above) against the current one, on three grids. Comparing in the same
    // runtime is what makes this exact; a stored bit hash is not portable (Mono and .NET round float expressions
    // differently; see HydrologyTests.LegacyStats).
    public class HydrologyLegacyParityTests
    {
        static void Check(HydrologySolver.Grid g)
        {
            var og = new HydrologySolverPre3.Grid { origin = g.origin, cell = g.cell, nx = g.nx, nz = g.nz, h = (float[])g.h.Clone() };
            var a = HydrologySolverPre3.Solve(og, HydrologySolverPre3.Settings.Default);
            var b = HydrologySolver.Solve(g, HydrologyTests.Mode(false));
            Assert.That(b.filled, Is.EqualTo(a.filled));
            Assert.That(b.accumulation, Is.EqualTo(a.accumulation));
            Assert.That(b.receiver, Is.EqualTo(a.receiver));
            Assert.That(b.lakeOf, Is.EqualTo(a.lakeOf));
            Assert.That(b.sinkOf, Is.EqualTo(a.sinkOf));
            Assert.That(b.rivers.Count, Is.EqualTo(a.rivers.Count));
            for (int i = 0; i < a.rivers.Count; i++)
            {
                var x = a.rivers[i]; var y = b.rivers[i];
                Assert.That(y.points, Is.EqualTo(x.points), $"river {i} points");
                Assert.That(y.width, Is.EqualTo(x.width), $"river {i} width");
                Assert.That(y.depth, Is.EqualTo(x.depth), $"river {i} depth");
                Assert.That(y.ground, Is.EqualTo(x.ground), $"river {i} ground");
                Assert.That(y.surface, Is.EqualTo(x.surface), $"river {i} surface");
                Assert.That(y.fromLake == x.fromLake && y.toLake == x.toLake && y.toRiver == x.toRiver && y.leavesGrid == x.leavesGrid, Is.True, $"river {i} links");
            }
            Assert.That(b.lakes.Count, Is.EqualTo(a.lakes.Count));
            for (int i = 0; i < a.lakes.Count; i++)
            {
                var x = a.lakes[i]; var y = b.lakes[i];
                Assert.That(y.pit == x.pit && y.spill == x.spill && y.area == x.area && y.volume == x.volume && y.maxDepth == x.maxDepth
                            && y.centre == x.centre && y.axis == x.axis && y.radii == x.radii && y.full == x.full, Is.True, $"lake {i}");
            }
            Assert.That(b.falls.Count, Is.EqualTo(a.falls.Count));
            for (int i = 0; i < a.falls.Count; i++)
            {
                var x = a.falls[i]; var y = b.falls[i];
                Assert.That(y.river == x.river && y.from == x.from && y.to == x.to && y.top == x.top && y.foot == x.foot && y.drop == x.drop, Is.True, $"fall {i}");
            }
            Assert.That(b.rocks.Count, Is.EqualTo(a.rocks.Count));
            for (int i = 0; i < a.rocks.Count; i++)
            {
                var x = a.rocks[i]; var y = b.rocks[i];
                Assert.That(y.position == x.position && y.size == x.size && y.seed == x.seed && y.river == x.river, Is.True, $"rock {i}");
            }
        }

        [Test] public void Legacy_Valley_BitIdenticalToPre3() => Check(HydrologyTests.ValleyGrid());
        [Test] public void Legacy_DeepBasin_BitIdenticalToPre3() => Check(HydrologyTests.DeepBasinGrid());

        [Test]
        public void Legacy_SteepFalls_BitIdenticalToPre3()
        {
            // a steep slope with a 18 m step: waterfalls, cascades and rocks
            var g = new HydrologySolver.Grid { origin = new Vector2(-300f, 120f), cell = 4f, nx = 150, nz = 90 };
            g.h = new float[g.nx * g.nz];
            for (int i = 0; i < g.h.Length; i++)
            {
                float x = (i % g.nx + 0.5f) * g.cell, z = (i / g.nx + 0.5f) * g.cell;
                g.h[i] = 200f - 0.3f * x + 0.25f * Mathf.Abs(z - 180f) + (x > 300f && x < 312f ? -(x - 300f) * 1.5f : 0f) + (x >= 312f ? -18f : 0f) + 3f * Mathf.Sin(x * 0.05f) * Mathf.Cos(z * 0.07f);
            }
            Check(g);
        }
    }
}
