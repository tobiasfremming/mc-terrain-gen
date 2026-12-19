using System.Collections.Generic;
using UnityEngine;

namespace TerrainGen.Tests
{
    // A frozen copy of the river-channel emission in CaveNetwork before Task 4 (CaveNetwork.InitRivers,
    // SimplifyChannel and MakeChannel at e28f81c~1). Test assembly only: never edit it to follow the live code.
    // CaveRuntimeChannelTests.Baked_MatchesPreTask4Emission compares the Baked path with it bit for bit in the same
    // runtime (floats round differently on Unity's Mono and on .NET, so a stored golden cannot be bit-exact).
    internal static class CaveChannelsPreTask4
    {
        const int kChannel = 7;
        const float kChannelProfile = 1.6f, kChannelBand = 5f, kChannelBankRise = 2f, kChannelTop = 12f;
        const float kChannelTol = 0.2f, kChannelMaxSeg = 16f, kChannelBandMax = 14f;

        internal sealed class Result
        {
            public readonly List<CavePrimGpu> prims = new List<CavePrimGpu>();     // world space
            public readonly Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>();
            public float lo = float.MaxValue, hi = float.MinValue, lb = 0f;
        }

        internal static long CellKey(int x, int z) => ((long)x << 32) ^ (uint)z;

        internal static Result Emit(HydrologyAsset h, float airCap, float cellSize)
        {
            var o = new Result();
            if (h == null || h.rivers == null) return o;
            void Cells(int idx, float x0, float x1, float z0, float z1)
            {
                for (int cz = Mathf.FloorToInt(z0 / cellSize); cz <= Mathf.FloorToInt(z1 / cellSize); cz++)
                    for (int cx = Mathf.FloorToInt(x0 / cellSize); cx <= Mathf.FloorToInt(x1 / cellSize); cx++)
                    {
                        long key = CellKey(cx, cz);
                        if (!o.cells.TryGetValue(key, out var cell)) o.cells[key] = cell = new List<int>();
                        cell.Add(idx);
                    }
            }
            foreach (var river in h.rivers)
            {
                if (river.points == null || river.points.Length < 2) continue;
                var keep = SimplifyChannel(river);
                for (int ki = 0; ki + 1 < keep.Count; ki++)
                {
                    int i = keep[ki], j = keep[ki + 1];
                    var P = MakeChannel(river.points[i], river.points[j], 0.5f * river.width[i], 0.5f * river.width[j],
                                        river.depth[i], river.depth[j]);
                    if (P.radii.x < 0.25f && P.radii.z < 0.25f) continue;
                    int idx = o.prims.Count;
                    o.prims.Add(P);
                    float reach = Mathf.Max(P.radii.x, P.radii.z) * P.len + airCap + 1f;
                    Cells(idx, Mathf.Min(P.a.x, P.b.x) - reach, Mathf.Max(P.a.x, P.b.x) + reach,
                               Mathf.Min(P.a.z, P.b.z) - reach, Mathf.Max(P.a.z, P.b.z) + reach);
                    float bedLo = Mathf.Min(P.a.y, P.b.y), bedHi = Mathf.Max(P.a.y, P.b.y);
                    o.lo = Mathf.Min(o.lo, bedLo - airCap - 2f);
                    float cutMax = P.radii.y + P.lake.y * (P.len - P.floorY) * Mathf.Max(P.radii.x, P.radii.z);
                    o.hi = Mathf.Max(o.hi, bedHi + cutMax + P.y1 + airCap + 2f);
                    o.lb = Mathf.Min(o.lb, -P.y1);
                }
            }
            if (h.pools != null)
                foreach (var pool in h.pools)
                {
                    var P = MakeChannel(pool.floor, pool.floor, pool.radius, pool.radius, pool.depth, pool.depth);
                    int idx = o.prims.Count;
                    o.prims.Add(P);
                    float reach = pool.radius * P.len + airCap + 1f;
                    Cells(idx, P.a.x - reach, P.a.x + reach, P.a.z - reach, P.a.z + reach);
                    o.lo = Mathf.Min(o.lo, P.a.y - airCap - 2f);
                    o.hi = Mathf.Max(o.hi, P.a.y + P.radii.y + P.lake.y * (P.len - P.floorY) * P.radii.x + P.y1 + airCap + 2f);
                    o.lb = Mathf.Min(o.lb, -P.y1);
                }
            return o;
        }

        static List<int> SimplifyChannel(HydrologyAsset.RiverData r)
        {
            int n = r.points.Length;
            var keep = new List<int>();
            var mark = new bool[n];
            mark[0] = mark[n - 1] = true;
            var stack = new Stack<(int, int)>();
            stack.Push((0, n - 1));
            while (stack.Count > 0)
            {
                var (a, b) = stack.Pop();
                if (b - a < 2) continue;
                Vector3 pa = r.points[a], pb = r.points[b];
                float worst = 0f; int at = -1;
                float span = new Vector2(pb.x - pa.x, pb.z - pa.z).magnitude;
                for (int i = a + 1; i < b; i++)
                {
                    float t = (float)(i - a) / (b - a);
                    Vector3 q = Vector3.Lerp(pa, pb, t);
                    float dev = Mathf.Max((r.points[i] - q).magnitude,
                        Mathf.Max(0.5f * Mathf.Abs(r.width[i] - Mathf.Lerp(r.width[a], r.width[b], t)), Mathf.Abs(r.depth[i] - Mathf.Lerp(r.depth[a], r.depth[b], t))));
                    if (dev > worst) { worst = dev; at = i; }
                }
                if (worst > kChannelTol || span > kChannelMaxSeg)
                {
                    if (worst <= kChannelTol) at = (a + b) / 2;
                    mark[at] = true;
                    stack.Push((a, at)); stack.Push((at, b));
                }
            }
            for (int i = 0; i < n; i++) if (mark[i]) keep.Add(i);
            return keep;
        }

        static CavePrimGpu MakeChannel(Vector3 a, Vector3 b, float hwA, float hwB, float dA, float dB)
        {
            hwA = Mathf.Max(0.25f, hwA); hwB = Mathf.Max(0.25f, hwB);
            dA = Mathf.Max(0f, dA); dB = Mathf.Max(0f, dB);
            float hwMin = Mathf.Min(hwA, hwB), dMax = Mathf.Max(dA, dB);
            float bank = kChannelBankRise;
            Vector2 run = new Vector2(b.x - a.x, b.z - a.z);
            float bedSlope = run.sqrMagnitude > 1e-8f ? Mathf.Abs(b.y - a.y) / run.magnitude : 0f;
            float g = Mathf.Max(1.875f * dMax / (kChannelProfile * hwMin), bank) + bedSlope;
            return new CavePrimGpu
            {
                kind = kChannel, groove = 0, a = a, b = b, up = Vector3.up, e1 = Vector3.right, e2 = Vector3.forward,
                radii = new Vector3(hwA, dMax, hwB), lake = new Vector3(dA, bank, dB),
                y1 = kChannelTop, s0 = 1f / Mathf.Sqrt(1f + g * g), floorY = kChannelProfile, len = kChannelProfile + Mathf.Min(kChannelBand, kChannelBandMax / Mathf.Max(hwA, hwB)),
            };
        }
    }
}
