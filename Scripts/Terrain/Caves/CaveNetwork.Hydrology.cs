using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// Carve at generation, Task 4 (docs/superpowers/plans/2026-12-18-water-carve-at-generation.md): the network's
// hydrology. Rivers, plunge pools and (optionally) the solver's lakes are carved through the existing kChannel and
// kBasin primitives, which DensityCaves.hlsl already evaluates, so CPU/GPU parity needs no shader change.
//
// The table. Hydrology arrives per region (RegionHydrology). The table maps each region to its immutable primitive
// array plus a per-column-key index, and keeps the merged per-key lists. MergeRegion builds a new table and swaps it
// in (copy-on-write), then bumps ChannelEpoch. The per-thread neighbourhood caches compare the epoch, so a merge is
// seen on every thread's next lookup. Channels join by plain min, which commutes, so the carve does not depend on the
// order regions merge in. Each key's list is ordered by (region.x, region.y, primitive index), so the GPU upload
// order does not either.
//
// Modes (CaveSettings.hydrologyMode):
//   Off      nothing is carved for water.
//   Baked    today's path: the hydrology asset (with carveRivers) is merged as one region at construction, and the
//            band is widened from its real primitives. It stays bit-identical to the code before Task 4 (golden
//            test). carveSolverLakes also carves its lakes.
//   Runtime  regions merge while the world runs (HydrologyRegions, Task 8). The band is set once, at construction,
//            from the caps (the depth cap, the bank band, the open column), so it never changes after the GPU
//            parameters are uploaded. It needs a flat frame and ground height bounds; otherwise it logs once and
//            acts as Off.
//
// Emission (Runtime). Each river point's bed is guarded (GuardBed over the channel's footprint). It is raised so at
// least kRoofKeep of rock stays over cave air, and so it never cuts deeper than 4 m under the uncarved ground. A
// point the guard refuses (NaN: under 0.2 m of cut would be left) splits the river there. Then SimplifyChannel and
// MakeChannel as the baked path. Lakes are basins inscribed in the lake (TryLakeBasin). A primitive whose xz reach
// runs more than kGatePad past the region's core is dropped, with one warning per merge (the chunk gate, Task 9,
// waits only for regions within kGatePad).
public sealed partial class CaveNetwork
{
    public const float kRoofKeep = 1.5f;          // m of rock a river channel keeps over cave air
    public const float kChannelReachMax = 64f;    // m: a channel's corridor ends within this of its axis (40 m wide: 46 m)
    public const float kGatePad = 512f;           // m: no hydrology primitive reaches further past its region's core
    public const float kSolverLakeDeepen = 1.5f;  // m: a solver lake's basin is at most this deep under the spill

    const float kMaxCut = 4f;          // m: no channel cuts deeper under the uncarved ground (the solver's depthRange.y)
    const float kMinCut = 0.2f;        // m: a guarded bed with less cut than this is not carved
    const float kGuardPad = 0.5f;      // m over kRoofKeep: the scan's vertical step, its lateral spacing, the simplification
    const float kGuardStep = 0.25f;    // m: the vertical scan step for cave air
    const float kGuardSpacing = 1f;    // m: the most between footprint columns
    const float kLakeTop = 0.1f;       // m: a solver lake's open column over the spill
    const float kLakeBand = 1.2f;      // its outline's outer edge (rho): >= 1 / 0.85, where the bed is back at the rim
    const float kLakeFlat = 0.6f;
    const float kLakeWet = 0.98f;      // the share of the rim that must lie over lake cells
    const float kLakeMinRadius = 2f;
    const int kLakeRim = 64;
    const float kLakeIslandRho = 0.85f;
    static readonly Vector2Int kBakedRegion = new Vector2Int(int.MinValue, int.MinValue);

    CaveSettings.HydrologyMode hydrologyModeSetting, hydrologyMode;
    bool carveSolverLakesSetting, runtimeHydrology, carveLakes;
    float lakeNoise;
    int _mergeWarned;

    sealed class KeyList
    {
        public Prim[] prims;
        public float[] qa, qb;   // discharge at a and b (NaN: none)
        public bool[] river;     // a river segment (not a pool or a lake)
    }

    sealed class RegionEntry
    {
        public Vector2Int region;
        public Prim[] prims;
        public float[] qa, qb;
        public bool[] river;
        public Dictionary<long, int[]> keys;   // column key -> its primitives, ascending
    }

    sealed class ChannelTable
    {
        public static readonly ChannelTable Empty = new ChannelTable(new Dictionary<Vector2Int, RegionEntry>(), new Dictionary<long, KeyList>(), 0);
        public readonly Dictionary<Vector2Int, RegionEntry> regions;
        public readonly Dictionary<long, KeyList> keys;
        public readonly int primCount;
        public ChannelTable(Dictionary<Vector2Int, RegionEntry> r, Dictionary<long, KeyList> k, int n) { regions = r; keys = k; primCount = n; }
    }

    ChannelTable _channelTable = ChannelTable.Empty;   // never mutated: read with Volatile.Read, replaced under _mergeLock
    readonly object _mergeLock = new object();
    int _channelEpoch;
    [ThreadStatic] static bool t_excludeHydrology;

    // Runtime mode with a flat frame and ground height bounds.
    public bool RuntimeHydrology => runtimeHydrology;

    // +1 per merge.
    public int ChannelEpoch => Volatile.Read(ref _channelEpoch);

    public bool HasRegion(Vector2Int region) => Volatile.Read(ref _channelTable).regions.ContainsKey(region);

    // Under this scope, Carve, AirSdf, MayCarve and GpuPrimsForKey on this thread skip every hydrology primitive:
    // the network as if nothing were merged (hydrology's own ground sampling must not see its carve).
    public struct ExclusionScope : IDisposable
    {
        readonly bool prev;
        internal ExclusionScope(bool prev) { this.prev = prev; }
        public void Dispose() => t_excludeHydrology = prev;
    }

    public static ExclusionScope ExcludeHydrology()
    {
        var s = new ExclusionScope(t_excludeHydrology);
        t_excludeHydrology = true;
        return s;
    }

    // From InitRivers, after the basins (the ground bounds) and before hasOpen.
    void InitHydrology(CaveSettings s)
    {
        hydrologyModeSetting = s.hydrologyMode;
        carveSolverLakesSetting = s.carveSolverLakes;
        hydrologyMode = s.hydrologyMode;
        lakeNoise = Mathf.Max(0f, s.basinFloorNoise);
        if (hydrologyMode == CaveSettings.HydrologyMode.Runtime)
        {
            runtimeHydrology = !frame.planet && ground != null && haveGroundBounds;
            if (!runtimeHydrology)
            {
                Debug.LogWarning("CaveNetwork: hydrologyMode Runtime needs a flat world whose ground has height bounds; no hydrology is carved");
                hydrologyMode = CaveSettings.HydrologyMode.Off;
            }
        }
        carveLakes = ground != null && (runtimeHydrology || (hydrologyMode == CaveSettings.HydrologyMode.Baked && s.carveSolverLakes));
        if (!runtimeHydrology) return;
        // the band from the caps: a bed is never more than kMaxCut under the ground, a cut surface rises at most the
        // bank band (kChannelBankRise x kChannelBandMax) over the bank top, and the column is kChannelTop over that
        bandLo = Mathf.Min(bandLo, groundLo - kMaxCut - airCap - 2f);
        skyHi = Mathf.Max(skyHi, groundHi + kMaxCut + kChannelBankRise * kChannelBandMax + kChannelTop + airCap + 2f);
        lbAll = Mathf.Min(lbAll, -kChannelTop);
        if (lakeNoise > 0f) basinNoise = true;   // fixed before the GPU parameters are uploaded
    }

    // Merge (or re-merge: it replaces the region's entry) a region's hydrology. Thread-safe; the emission (ground
    // sampling, the guard) runs on the calling thread. Returns the world xz rect of the column keys whose lists
    // changed (empty when nothing changed or the network is not in Runtime mode).
    public Rect MergeRegion(Vector2Int region, RegionHydrology data)
    {
        if (data == null) throw new ArgumentNullException(nameof(data));
        if (!runtimeHydrology)
        {
            if (Interlocked.Exchange(ref _mergeWarned, 1) == 0)
                Debug.LogWarning($"CaveNetwork.MergeRegion {region}: the network is not in Runtime hydrology mode; nothing merged");
            return default;
        }
        RegionEntry e;
        using (ExcludeHydrology()) e = Emit(region, data, true, out _, out _, out _, out _);
        return Commit(e);
    }

    // Baked mode, at construction: the asset as one region, the band widened from its primitives (as before Task 4).
    void MergeRegionAtInit(RegionHydrology data)
    {
        var e = Emit(kBakedRegion, data, false, out float lo, out float hi, out float lb, out bool noise);
        Commit(e);
        if (e.prims.Length == 0) return;
        bandLo = Mathf.Min(bandLo, lo);
        skyHi = Mathf.Max(skyHi, hi);
        lbAll = Mathf.Min(lbAll, lb);
        if (noise) basinNoise = true;
    }

    Rect Commit(RegionEntry e)
    {
        var affected = new HashSet<long>(e.keys.Keys);
        lock (_mergeLock)
        {
            var old = _channelTable;
            var regions = new Dictionary<Vector2Int, RegionEntry>(old.regions);
            old.regions.TryGetValue(e.region, out var prev);
            regions[e.region] = e;
            if (prev != null) affected.UnionWith(prev.keys.Keys);
            var order = new List<RegionEntry>(regions.Values);
            order.Sort((p, q) => p.region.x != q.region.x ? p.region.x.CompareTo(q.region.x) : p.region.y.CompareTo(q.region.y));
            var keys = new Dictionary<long, KeyList>(old.keys);
            foreach (long k in affected)
            {
                int n = 0;
                foreach (var r in order) if (r.keys.TryGetValue(k, out var ix)) n += ix.Length;
                if (n == 0) { keys.Remove(k); continue; }
                var kl = new KeyList { prims = new Prim[n], qa = new float[n], qb = new float[n], river = new bool[n] };
                int m = 0;
                foreach (var r in order)
                    if (r.keys.TryGetValue(k, out var ix))
                        foreach (int i in ix) { kl.prims[m] = r.prims[i]; kl.qa[m] = r.qa[i]; kl.qb[m] = r.qb[i]; kl.river[m] = r.river[i]; m++; }
                keys[k] = kl;
            }
            int count = old.primCount - (prev != null ? prev.prims.Length : 0) + e.prims.Length;
            Volatile.Write(ref _channelTable, new ChannelTable(regions, keys, count));
            Interlocked.Increment(ref _channelEpoch);   // after the swap: a reader that saw the old epoch rebuilds later
        }
        if (affected.Count == 0) return default;
        int x0 = int.MaxValue, x1 = int.MinValue, z0 = int.MaxValue, z1 = int.MinValue;
        foreach (long k in affected)
        {
            int x = (int)(k >> 32), z = unchecked((int)(uint)(k & 0xFFFFFFFFL));
            x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x); z0 = Mathf.Min(z0, z); z1 = Mathf.Max(z1, z);
        }
        return new Rect(x0 * cellSize, z0 * cellSize, (x1 - x0 + 1) * cellSize, (z1 - z0 + 1) * cellSize);
    }

    // ---- emission ----

    RegionEntry Emit(Vector2Int region, RegionHydrology data, bool runtime, out float lo, out float hi, out float lb, out bool noise)
    {
        var prims = new List<Prim>();
        var qa = new List<float>();
        var qb = new List<float>();
        var isRiver = new List<bool>();
        var keys = new Dictionary<long, List<int>>();
        float vLo = float.MaxValue, vHi = float.MinValue, vLb = 0f;
        bool vNoise = false;
        int padDrops = 0, bandDrops = 0, islands = 0;
        Rect core = data.coreRect;

        // geoLo / geoHi: the air's own vertical extent (Runtime: it must lie in the fixed band)
        void Add(in Prim P, float x0, float x1, float z0, float z1, float pLo, float pHi, float pLb, float geoLo, float geoHi, float a, float b, bool river)
        {
            if (x0 < core.xMin - kGatePad || x1 > core.xMax + kGatePad || z0 < core.yMin - kGatePad || z1 > core.yMax + kGatePad) { padDrops++; return; }
            if (runtime && (geoLo < bandLo || geoHi > skyHi)) { bandDrops++; return; }
            int idx = prims.Count;
            prims.Add(P); qa.Add(a); qb.Add(b); isRiver.Add(river);
            for (int cz = Mathf.FloorToInt(z0 / cellSize); cz <= Mathf.FloorToInt(z1 / cellSize); cz++)
                for (int cx = Mathf.FloorToInt(x0 / cellSize); cx <= Mathf.FloorToInt(x1 / cellSize); cx++)
                {
                    long key = ChannelCellKey(cx, cz);
                    if (!keys.TryGetValue(key, out var cell)) keys[key] = cell = new List<int>();
                    cell.Add(idx);
                }
            vLo = Mathf.Min(vLo, pLo);
            vHi = Mathf.Max(vHi, pHi);
            vLb = Mathf.Min(vLb, pLb);
        }

        void EmitRiver(HydrologyAsset.RiverData river)
        {
            bool hasQ = river.discharge != null && river.discharge.Length == river.points.Length;
            // the carve needs far fewer segments than the drawn ribbon: keep the points a straight segment cannot
            // replace within kChannelTol (bed, sideways, width, depth), at most kChannelMaxSeg apart
            var keep = SimplifyChannel(river);
            for (int ki = 0; ki + 1 < keep.Count; ki++)
            {
                int i = keep[ki], j = keep[ki + 1];
                var P = MakeChannel(river.points[i], river.points[j], 0.5f * river.width[i], 0.5f * river.width[j],
                                    river.depth[i], river.depth[j]);
                if (P.radii.x < 0.25f && P.radii.z < 0.25f) continue;
                // the columns (keys) whose points it can reach below airCap
                float reach = Mathf.Max(P.radii.x, P.radii.z) * P.len + airCap + 1f;
                float x0 = Mathf.Min(P.a.x, P.b.x) - reach, x1 = Mathf.Max(P.a.x, P.b.x) + reach;
                float z0 = Mathf.Min(P.a.z, P.b.z) - reach, z1 = Mathf.Max(P.a.z, P.b.z) + reach;
                float bedLo = Mathf.Min(P.a.y, P.b.y), bedHi = Mathf.Max(P.a.y, P.b.y);
                // the highest the cut surface gets (the band's end) plus the column above it
                float cutMax = P.radii.y + P.lake.y * (P.len - P.floorY) * Mathf.Max(P.radii.x, P.radii.z);
                float pLo = bedLo - airCap - 2f, pHi = bedHi + cutMax + P.y1 + airCap + 2f;
                Add(P, x0, x1, z0, z1, pLo, pHi, -P.y1, pLo, pHi,
                    hasQ ? river.discharge[i] : float.NaN, hasQ ? river.discharge[j] : float.NaN, true);
            }
        }

        if (data.rivers != null)
            foreach (var river in data.rivers)
            {
                if (river == null || river.points == null || river.points.Length < 2) continue;
                if (!runtime) { EmitRiver(river); continue; }
                foreach (var run in GuardRiver(river)) EmitRiver(run);
            }

        // pools (plunge pools, geyser vents): a channel of zero length is a round pool with the same banks
        if (data.pools != null)
            foreach (var pool in data.pools)
            {
                if (pool == null) continue;
                Vector3 floor = pool.floor;
                float depth = pool.depth;
                if (runtime)
                {
                    float g = GroundNear(floor.x, floor.z, floor.y + depth);
                    float b = GuardFootprint(floor, g, pool.radius, Vector2.right, kChannelProfile * pool.radius);
                    if (float.IsNaN(b)) continue;
                    depth = Mathf.Clamp(depth - (b - floor.y), 0f, g - b);
                    floor.y = b;
                }
                var P = MakeChannel(floor, floor, pool.radius, pool.radius, depth, depth);
                float reach = pool.radius * P.len + airCap + 1f;
                float pLo = P.a.y - airCap - 2f;
                float pHi = P.a.y + P.radii.y + P.lake.y * (P.len - P.floorY) * P.radii.x + P.y1 + airCap + 2f;
                Add(P, P.a.x - reach, P.a.x + reach, P.a.z - reach, P.a.z + reach, pLo, pHi, -P.y1, pLo, pHi, float.NaN, float.NaN, false);
            }

        // the solver's lakes: shallow basins inscribed in the lake
        if (carveLakes && data.lakes != null)
            for (int li = 0; li < data.lakes.Count; li++)
            {
                var lake = data.lakes[li];
                if (lake == null) continue;
                if (!TryLakeBasin(region, li, lake, out var P, out bool island)) { if (island) islands++; continue; }
                BasinReach(P, out float reachH, out float below, out float above);
                float rim = P.a.y;
                int before = prims.Count;
                Add(P, P.a.x - reachH, P.a.x + reachH, P.a.z - reachH, P.a.z + reachH,
                    rim - below - 1f, rim + above + 1f, -(P.y1 + P.radii.y) - P.r,
                    rim - P.radii.y - P.r - 2f, rim + P.y1 + 2f, float.NaN, float.NaN, false);
                if (prims.Count > before && P.r > 0f) vNoise = true;
            }

        string name = region == kBakedRegion ? "baked" : region.ToString();
        if (padDrops + bandDrops > 0)
            Debug.LogWarning($"CaveNetwork: hydrology region {name}: dropped {padDrops + bandDrops} primitive(s) " +
                             $"({padDrops} reaching more than {kGatePad} m past the core, {bandDrops} outside the carve band)");
        if (islands > 0)
            Debug.LogWarning($"CaveNetwork: hydrology region {name}: {islands} solver lake(s) not carved: an island stands in the basin and would be left floating");

        var e = new RegionEntry
        {
            region = region, prims = prims.ToArray(), qa = qa.ToArray(), qb = qb.ToArray(), river = isRiver.ToArray(),
            keys = new Dictionary<long, int[]>(keys.Count),
        };
        foreach (var kv in keys) e.keys[kv.Key] = kv.Value.ToArray();
        lo = vLo; hi = vHi; lb = vLb; noise = vNoise;
        return e;
    }

    // The river's runs of guarded points (beds raised by the guard, depths cut back to match); a refused point
    // splits the river. Runs shorter than 2 points are left out.
    List<HydrologyAsset.RiverData> GuardRiver(HydrologyAsset.RiverData river)
    {
        var runs = new List<HydrologyAsset.RiverData>();
        int n = river.points.Length;
        var bed = new float[n];
        var dep = new float[n];
        var ok = new bool[n];
        for (int i = 0; i < n; i++)
        {
            Vector3 p = river.points[i];
            float d = river.depth != null && i < river.depth.Length ? river.depth[i] : 0f;
            float hw = river.width != null && i < river.width.Length ? 0.5f * river.width[i] : 0f;
            Vector3 pa = river.points[Mathf.Max(0, i - 1)], pb = river.points[Mathf.Min(n - 1, i + 1)];
            Vector2 dir = new Vector2(pb.x - pa.x, pb.z - pa.z);
            dir = dir.sqrMagnitude > 1e-10f ? dir.normalized : Vector2.right;
            float along = 0.5f * Mathf.Max(i > 0 ? Vector2.Distance(new Vector2(pa.x, pa.z), new Vector2(p.x, p.z)) : 0f,
                                           i + 1 < n ? Vector2.Distance(new Vector2(pb.x, pb.z), new Vector2(p.x, p.z)) : 0f);
            float g = GroundNear(p.x, p.z, p.y + d);
            float b = GuardFootprint(p, g, hw, dir, along);
            if (float.IsNaN(b)) continue;
            ok[i] = true;
            bed[i] = b;
            dep[i] = Mathf.Clamp(d - (b - p.y), 0f, g - b);
        }
        bool hasQ = river.discharge != null && river.discharge.Length == n;
        bool hasS = river.surface != null && river.surface.Length == n;
        for (int a = 0; a < n;)
        {
            if (!ok[a]) { a++; continue; }
            int e = a;
            while (e + 1 < n && ok[e + 1]) e++;
            int m = e - a + 1;
            if (m >= 2)
            {
                var r = new HydrologyAsset.RiverData { points = new Vector3[m], width = new float[m], depth = new float[m], surface = new float[m], discharge = hasQ ? new float[m] : null };
                for (int k = 0; k < m; k++)
                {
                    Vector3 p = river.points[a + k];
                    r.points[k] = new Vector3(p.x, bed[a + k], p.z);
                    r.width[k] = river.width[a + k];
                    r.depth[k] = dep[a + k];
                    r.surface[k] = hasS ? Mathf.Max(river.surface[a + k], bed[a + k]) : bed[a + k];
                    if (hasQ) r.discharge[k] = river.discharge[a + k];
                }
                runs.Add(r);
            }
            a = e + 1;
        }
        return runs;
    }

    // The bed y raised so that >= kRoofKeep of rock stays over cave air under it, and so it never cuts more than 4 m
    // under the uncarved ground at groundY. NaN: do not carve here (under 0.2 m of cut would be left, or no ground).
    // One column; the river emission checks the channel's whole footprint. Shared with Phase 5 erosion.
    public float GuardBed(Vector3 bed, float groundY)
    {
        using (ExcludeHydrology()) return GuardFootprint(bed, groundY, 0f, Vector2.right, 0f);
    }

    // GuardBed over a channel's footprint: across 1.6 half widths (the bank profile: beyond it the cut surface is
    // above the bank top) and `along` either way. The air test is the ungated air SDF under carveBlend / 4: the
    // carve's smooth min can open rock only there, and the gate only ever raises the air, so it is conservative.
    float GuardFootprint(Vector3 p, float g, float hw, Vector2 dir, float along)
    {
        if (float.IsNaN(g)) return float.NaN;
        float b = Mathf.Max(p.y, g - kMaxCut);
        if (g - b < kMinCut) return float.NaN;
        float yLo = b - kRoofKeep - kGuardPad - kGuardStep, yHi = g + 0.5f;
        float across = kChannelProfile * hw;
        Vector2 c = new Vector2(p.x, p.z), side = new Vector2(-dir.y, dir.x);
        float ex = Mathf.Abs(dir.x) * along + Mathf.Abs(side.x) * across + 0.5f, ez = Mathf.Abs(dir.y) * along + Mathf.Abs(side.y) * across + 0.5f;
        if (!MayCarve(new Vector3(c.x - ex, yLo, c.y - ez), new Vector3(c.x + ex, yHi, c.y + ez))) return b;
        int na = along > 0f ? Mathf.Max(1, Mathf.CeilToInt(2f * along / kGuardSpacing)) : 0;
        int nc = across > 0f ? Mathf.Max(1, Mathf.CeilToInt(2f * across / kGuardSpacing)) : 0;
        float top = float.MinValue;
        for (int ia = 0; ia <= na; ia++)
            for (int ic = 0; ic <= nc; ic++)
            {
                Vector2 q = c + dir * (na > 0 ? -along + 2f * along * ia / na : 0f) + side * (nc > 0 ? -across + 2f * across * ic / nc : 0f);
                top = Mathf.Max(top, CaveAirTop(q, yHi, yLo));
            }
        if (top > float.MinValue) b = Mathf.Max(b, top + kRoofKeep + kGuardPad);
        return g - b < kMinCut ? float.NaN : b;
    }

    // The highest scan point in [yLo, yHi] (stepping down kGuardStep) where cave air can be; float.MinValue if none.
    float CaveAirTop(Vector2 q, float yHi, float yLo)
    {
        float thr = 0.25f * carveBlend;
        for (float y = yHi; y >= yLo; y -= kGuardStep)
            if (AirSdf(new Vector3(q.x, y, q.y), 0f) < thr) return y;
        return float.MinValue;
    }

    // The uncarved ground on the column (x, z) near `guess`: stepping 0.5 m up or down (at most 24 m), then
    // bisected. NaN if none is found.
    float GroundNear(float x, float z, float guess)
    {
        if (ground == null || float.IsNaN(guess)) return float.NaN;
        const float step = 0.5f;
        const int steps = 48;
        float S(float y) => ground.SampleUncarved(new Vector3(x, y, z), 0f);
        float air, solid;
        if (S(guess) > 0f)
        {
            solid = guess; air = float.NaN;
            for (int k = 1; k <= steps; k++) { float y = guess + k * step; if (S(y) <= 0f) { air = y; break; } solid = y; }
            if (float.IsNaN(air)) return float.NaN;
        }
        else
        {
            air = guess; solid = float.NaN;
            for (int k = 1; k <= steps; k++) { float y = guess - k * step; if (S(y) > 0f) { solid = y; break; } air = y; }
            if (float.IsNaN(solid)) return float.NaN;
        }
        for (int i = 0; i < 16; i++)
        {
            float m = 0.5f * (air + solid);
            if (S(m) > 0f) solid = m; else air = m;
        }
        return 0.5f * (air + solid);
    }

    // A solver lake as a basin: the rim at the spill on (centre.x, spill, centre.y), at most kSolverLakeDeepen deep.
    // The radii shrink in 5 % steps until >= 98 % of 64 samples round the lobed rim lie over lake cells (the ground
    // under the spill), so the basin is inscribed and never cuts the banks above the water. Its outline ends at
    // rho 1.2 (no shore band), its open column 0.1 m over the spill. A lake with ground over that column inside
    // the basin (an island) is not carved: the island would be cut loose.
    // yaw: CaveSdf.Basis(up) gives t2 = -z on the flat frame, so e1 lies along the axis at atan2(-axis.y, axis.x).
    bool TryLakeBasin(Vector2Int region, int index, HydrologyAsset.LakeData lake, out Prim P, out bool island)
    {
        P = default;
        island = false;
        if (!(lake.radii.x >= kLakeMinRadius) || !(lake.radii.y >= kLakeMinRadius)) return false;
        float depth = Mathf.Min(kSolverLakeDeepen, lake.maxDepth);
        if (!(depth >= 0.05f)) return false;
        Vector3 c = new Vector3(lake.centre.x, lake.spill, lake.centre.y);
        Vector2 ax = lake.axis.sqrMagnitude > 1e-8f ? lake.axis.normalized : Vector2.right;
        float yaw = Mathf.Atan2(-ax.y, ax.x);
        uint lobes = TerrainNoise.Hash(unchecked((uint)index), TerrainNoise.Hash(unchecked((uint)region.x), unchecked((uint)region.y), seed ^ 0x4C414B45u), seed);
        float rx = lake.radii.x, rz = lake.radii.y;
        int need = Mathf.CeilToInt(kLakeWet * kLakeRim);
        while (true)
        {
            var Q = MakeBasin(c, rx, rz, depth, yaw, kLakeFlat, lakeNoise, kLakeTop, lobes, 0f);
            int wet = 0;
            for (int i = 0; i < kLakeRim; i++)
            {
                float th = i * (2f * Mathf.PI / kLakeRim);
                float L = LobeL(Q, th);
                Vector3 q = Q.a + Q.e1 * (Mathf.Cos(th) * L * rx) + Q.e2 * (Mathf.Sin(th) * L * rz);
                if (ground.SampleUncarved(q, 0f) <= 0f) wet++;
            }
            if (wet >= need) { P = Q; break; }
            rx *= 0.95f; rz *= 0.95f;
            if (Mathf.Min(rx, rz) < kLakeMinRadius) return false;
        }
        // islands: ground over the open column anywhere in the inner basin
        for (int iz = -8; iz <= 8; iz++)
            for (int ix = -8; ix <= 8; ix++)
            {
                float ux = ix / 8f, uz = iz / 8f;
                float rr = Mathf.Sqrt(ux * ux + uz * uz);
                if (rr > 1e-6f && rr / LobeL(P, Mathf.Atan2(uz, ux)) > kLakeIslandRho) continue;
                Vector3 q = P.a + P.e1 * (ux * rx) + P.e2 * (uz * rz) + P.up * kLakeTop;
                if (ground.SampleUncarved(q, 0f) > 0f) { island = true; return false; }
            }
        P.len = kLakeBand;
        return true;
    }

    // The lobed outline's radius factor at angle th (EvalBasin's L).
    static float LobeL(in Prim P, float th)
        => 1f + P.lake.y * Mathf.Cos(2f * th + (P.b.x - P.a.x)) + P.lake.z * Mathf.Cos(3f * th + (P.b.y - P.a.y))
           + kLobeWiggle * Mathf.Cos(5f * th + (P.b.x - P.a.x) + (P.b.y - P.a.y));

    // The bed under xz of the nearest river channel segment whose corridor holds xz (Phase 5): its bed altitude,
    // half width and discharge (NaN when the river carried none). Pools and lakes are not channels here.
    public bool TryGetBed(Vector2 xz, out float bedY, out float halfWidth, out float discharge)
    {
        bedY = halfWidth = discharge = float.NaN;
        var t = Volatile.Read(ref _channelTable);
        if (!t.keys.TryGetValue(ChannelCellKey(Mathf.FloorToInt(xz.x / cellSize), Mathf.FloorToInt(xz.y / cellSize)), out var kl)) return false;
        float best = float.MaxValue;
        bool found = false;
        for (int i = 0; i < kl.prims.Length; i++)
        {
            if (!kl.river[i]) continue;
            var P = kl.prims[i];
            Vector2 a = new Vector2(P.a.x, P.a.z), ab = new Vector2(P.b.x - P.a.x, P.b.z - P.a.z);
            float l2 = ab.sqrMagnitude;
            float u = l2 > 1e-12f ? Mathf.Clamp01(Vector2.Dot(xz - a, ab) / l2) : 0f;
            float r = (xz - (a + ab * u)).magnitude;
            float hw = P.radii.x + (P.radii.z - P.radii.x) * u;
            if (r > hw * P.len || r >= best) continue;
            best = r;
            found = true;
            bedY = P.a.y + (P.b.y - P.a.y) * u;
            halfWidth = hw;
            discharge = kl.qa[i] + (kl.qb[i] - kl.qa[i]) * u;
        }
        return found;
    }
}
