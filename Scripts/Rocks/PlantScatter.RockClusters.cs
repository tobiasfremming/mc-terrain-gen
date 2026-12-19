using System;
using System.Collections.Generic;
using LSystems;
using UnityEngine;

// ROCK CLUSTERS (rocks Task 5b). The half of PlantScatter that places the rocks of a biome whose
// Biome.rockClusters is on: a Neyman-Scott (Thomas) cluster process shared by all of the biome's rock species,
// plus the two things plants take from it (rock affinity for nearRocks species, and rock footprints that keep
// colony plants out of boulders and blocks). Kept in its own file so the plant scatter's other tracks (caves)
// merge mechanically; PlantScatter.cs only calls in at four marked places.
//
// Seams. A cluster belongs to the plot (cell) its centre falls in; its rocks reach at most one cell out. A plot
// plans the clusters of its own cell and its eight neighbours from their cell hashes - the colony "Worley trick" -
// and keeps the rocks that land inside it, so a cluster across a plot edge is the same from both sides. The
// plan is decided in the ground plane only (positions, sizes, intra-cluster spacing); the ground search, the
// biome-weight draw and the slope filters run afterwards for the rocks inside the plot. Every candidate centre has
// its own random stream, so no early-out shifts another's look. A loner is planned from its own cell by every plot that sees the cell.
//
// Cost. A candidate centre costs one ground search plus four cliff probes, and is evaluated by each of the nine
// plots around it; the rocks themselves cost one ground search each, as before.
public partial class PlantScatter
{
    // One rock of a plot's plan.
    internal struct RockPlacement
    {
        public int biome;          // biome slot
        public int sizeClass;      // (int)RockSizeClass
        public Vector3 anchor;     // flat: (x, 0, z); globe: unit direction
        public float scale;        // radius, metres
        public float yaw, leanA, leanB, accept;   // leanA/B in [-1, 1], accept vs the biome weight
        public uint variantDraw, id;              // id seeds the rock's affinity plants
        public bool loner;
        public int cluster;        // index of its cluster in the plan, -1 for a loner
        public Vector3 shade;      // world-space unit direction (tangent) of its shaded / downhill side

        // Boulders and blocks only, decided once in PlanRocks with the same pure checks every plot runs (biome
        // draw, ground search, slope and height window): placed or not, and if placed its species and transform.
        // Affinity plants and footprints read only placed rocks.
        public bool resolved, placed;
        public int placedSpecies, placedVariant;
        public Matrix4x4 placedTrs;
        public Vector3 placedPos;
        public bool Big => sizeClass >= (int)RockSizeClass.Boulder;
    }

    // Per biome with clusters on: its settings (a copy) and its rock species by class.
    sealed class RockClusterContext
    {
        public sealed class Group
        {
            public int biome;
            public RockClusterSettings s;
            public readonly int[][] byClass = new int[4][];      // species indices of each size class
            public readonly float[] classSpacing = new float[4];
            public readonly Vector2[] classScale = new Vector2[4];
            public int[] nearRocks = new int[0];                  // affinity species of this biome
            public float[] nearRocksPerMetre = new float[0];
            public bool Has(int c) => byClass[c] != null && byClass[c].Length > 0;
        }

        public Group[] groups;
        public bool[] clustered;   // per species index: placed by a cluster group, not by its own scatter
        public bool anyAffinity;
        // Per species index: a nearRocks species of a biome without a colony grammar. Its own uniform scatter is
        // drawn exactly as before but goes through the candidate path, so it and its affinity plants keep the
        // spacing rule against each other (and the rock footprints).
        public bool[] uniformAsCandidate;

        // Null when no biome has clusters on (then nothing here runs and placement is as before).
        public static RockClusterContext Capture(Entry[] table, BiomeDensityField biomeField, BuildContext.Species[] species, BuildContext.Source[] sources)
        {
            if (biomeField == null) return null;
            var groups = new List<Group>();
            var clustered = new bool[table.Length];
            int n = biomeField.BiomeCount;
            for (int b = 0; b < n; b++)
            {
                Biome biome = biomeField.biomes[b];
                if (biome == null || biome.rockClusters == null || !biome.rockClusters.enabled) continue;
                var g = new Group { biome = b, s = biome.rockClusters.Clone() };
                g.s.Validate();
                var lists = new List<int>[4];
                var near = new List<int>();
                var nearRate = new List<float>();
                for (int i = 0; i < table.Length; i++)
                {
                    if (table[i].biome != b || !species[i].enabled) continue;
                    if (species[i].rock)
                    {
                        int c = (int)((RockPrototypeSet)table[i].sp.prototypes).sizeClass;
                        if (c < 0 || c > 3) continue;
                        (lists[c] ??= new List<int>()).Add(i);
                    }
                    else if (table[i].sp.nearRocks && table[i].sp.nearRocksPerMetre > 0f) { near.Add(i); nearRate.Add(table[i].sp.nearRocksPerMetre); }
                }
                bool any = false;
                for (int c = 0; c < 4; c++)
                {
                    if (lists[c] == null) continue;
                    any = true;
                    g.byClass[c] = lists[c].ToArray();
                    BuildContext.Species first = species[lists[c][0]];
                    g.classSpacing[c] = first.spacing;
                    g.classScale[c] = new Vector2(first.scaleMin, first.scaleMax);
                    foreach (int i in lists[c]) clustered[i] = true;
                }
                if (!any) continue;   // clusters on but no rock species: nothing to place
                g.nearRocks = near.ToArray();
                g.nearRocksPerMetre = nearRate.ToArray();
                groups.Add(g);
            }
            if (groups.Count == 0) return null;
            var ctx = new RockClusterContext { groups = groups.ToArray(), clustered = clustered, uniformAsCandidate = new bool[table.Length] };
            foreach (var g in ctx.groups)
            {
                if (g.nearRocks.Length > 0) ctx.anyAffinity = true;
                foreach (int i in g.nearRocks) if (sources[1 + g.biome].grammar == null) ctx.uniformAsCandidate[i] = true;
            }
            return ctx;
        }
    }

    [ThreadStatic] static List<RockPlacement> _rockPlan;
    [ThreadStatic] static List<RockPlacement> _clusterScratch;
    [ThreadStatic] static List<long> _rockCells;

    const float kRefCoreRadius = 1f;     // counts are per 1 m core radius
    const float kTouch = 0.75f;          // rocks of one cluster may overlap this little: centres >= 0.75 (r1 + r2)
    const float kFootprint = 0.85f;      // a colony plant is not placed within 0.85 r of a placed boulder or block centre
    const int kMaxCore = 8;              // most rocks in a core

    static float Smooth01(float t) { t = Mathf.Clamp01(t); return t * t * (3f - 2f * t); }

    // Real area of cell (face, a, b) over plotSize^2 (1 on a flat world); see BuildPlot.
    static float CellAreaFactor(BuildContext ctx, int face, int a, int b)
    {
        if (face == kFlatFace) return 1f;
        float uc = -1f + (a + 0.5f) * ctx.cellInv, vc = -1f + (b + 0.5f) * ctx.cellInv;
        float s = 1f + uc * uc + vc * vc;
        float edge = ctx.planetRadius * ctx.cellInv;
        return edge * edge / (s * Mathf.Sqrt(s)) / (ctx.size * ctx.size);
    }

    static uint CellHash(BuildContext ctx, int face, int a, int b)
        => TerrainNoise.Hash(unchecked((uint)(face * 73856093 + a)), unchecked((uint)b), unchecked((uint)ctx.seed));

    // Ground height above the planet centre (globe) or y (flat) under `anchor`, and the outward normal.
    // FindGround, as plants: rock the mesher removes as floating is skipped, so no rock rests on a floater
    // that is not drawn.
    static bool RockGround(BuildContext ctx, Vector3 anchor, bool globe, out float h, out Vector3 normal)
    {
        if (globe)
        {
            bool ok = FindGround(ctx, ctx.planetCentre + anchor * ctx.rHi, -anchor, ctx.rHi - ctx.rLo, ctx.filterWidth, out float depth, out normal);
            h = ctx.rHi - depth;
            return ok;
        }
        bool hit = FindGround(ctx, new Vector3(anchor.x, ctx.flatTop, anchor.z), Vector3.down, ctx.flatTop - ctx.flatBottom, ctx.filterWidth, out float d, out normal);
        h = ctx.flatTop - d;
        return hit;
    }

    // RockGround on a flat world over `field`, with `floaters` as the mesher's floater probe (null: off). For tests.
    internal static bool FlatRockGroundForTest(DensityField field, ChunkFloaterProbe floaters, Vector3 anchor, float top, float bottom, float fw, out float h)
    {
        var ctx = new BuildContext { field = field, floaters = floaters, flatTop = top, flatBottom = bottom, filterWidth = fw };
        return RockGround(ctx, anchor, false, out h, out _);
    }

    // The anchor `dx` metres along t1 and `dz` along t2 from `centre` (flat: t1 = +x, t2 = +z).
    static Vector3 Offset(BuildContext ctx, Vector3 centre, bool globe, Vector3 t1, Vector3 t2, float dx, float dz)
        => globe ? (centre * ctx.planetRadius + t1 * dx + t2 * dz).normalized : new Vector3(centre.x + dx, 0f, centre.z + dz);

    static bool InPlot(BuildContext ctx, Vector3 anchor, bool globe, long key)
    {
        if (globe)
        {
            DirToFaceCell(anchor, ctx.cellInv > 0f ? Mathf.RoundToInt(2f / ctx.cellInv) : 1, out int cf, out int cu, out int cv);
            return PackGlobe(cf, cu, cv) == key;
        }
        return PackFlat(Mathf.FloorToInt(anchor.x / ctx.size), Mathf.FloorToInt(anchor.z / ctx.size)) == key;
    }

    static void TangentFrame(Vector3 dir, out Vector3 t1, out Vector3 t2)
    {
        t1 = Vector3.Cross(dir, Vector3.up);
        if (t1.sqrMagnitude < 1e-8f) t1 = Vector3.Cross(dir, Vector3.right);
        t1.Normalize();
        t2 = Vector3.Cross(t1, dir);
    }

    static int RangeInt(ref LRandom r, int lo, int hi) => hi <= lo ? lo : Mathf.Min(hi, lo + (int)(r.NextFloat() * (hi - lo + 1)));

    // Rayleigh-distributed radius (a 2D Gaussian's distance from its centre).
    static float Rayleigh(float u, float sigma) => sigma * Mathf.Sqrt(-2f * Mathf.Log(Mathf.Max(1e-6f, 1f - u)));

    // ---- the plan ----------------------------------------------------------------------------------

    // Plans every cluster and loner of plot `key` and its eight neighbours into _rockPlan.
    static List<RockPlacement> PlanRocks(BuildContext ctx, long key, Span<float> bw)
    {
        if (_rockPlan == null) { _rockPlan = new List<RockPlacement>(256); _clusterScratch = new List<RockPlacement>(64); _rockCells = new List<long>(9); }
        _rockPlan.Clear();
        _rockCells.Clear();
        Unpack(key, out int face, out int a, out int b);
        bool globe = face != kFlatFace;
        for (int da = -1; da <= 1; da++)
            for (int db = -1; db <= 1; db++)
            {
                long nk = globe ? NeighbourStatic(ctx, key, da, db) : PackFlat(a + da, b + db);
                if (!_rockCells.Contains(nk)) _rockCells.Add(nk);
            }
        RockClusterContext rc = ctx.rocks;
        // Each (group, cell) plan is computed once (cached per context) and shared by the nine plots that see the cell.
        // Cluster ids are local to a cell plan; offset them into this plot's numbering. Boulders and blocks arrive
        // already resolved (a pure function of the rock, so all nine plots agree and a rejected rock grows no moss
        // and keeps no plant out).
        RockPlanCache cache = RockPlanCacheEnabled ? RockPlansOf(ctx) : null;
        int offset = 0;
        for (int gi = 0; gi < rc.groups.Length; gi++)
            for (int n = 0; n < _rockCells.Count; n++)
            {
                CellRockPlan cp = cache != null ? cache.GetOrPlan(ctx, gi, _rockCells[n], bw) : PlanCellResolved(ctx, gi, _rockCells[n], bw);
                RockPlacement[] rocks = cp.rocks;
                for (int i = 0; i < rocks.Length; i++)
                {
                    RockPlacement rp = rocks[i];
                    if (rp.cluster >= 0) rp.cluster += offset;
                    _rockPlan.Add(rp);
                }
                offset += cp.clusterCount;
            }
        return _rockPlan;
    }

    static void PlanCell(BuildContext ctx, RockClusterContext.Group g, long cell, Span<float> bw, List<RockPlacement> plan, ref int clusters)
    {
        RockClusterSettings s = g.s;
        Unpack(cell, out int face, out int a, out int b);
        bool globe = face != kFlatFace;
        uint cellHash = CellHash(ctx, face, a, b);
        float area = CellAreaFactor(ctx, face, a, b);
        float localEdge = ctx.size * Mathf.Sqrt(area);
        // The 3 x 3 walk sees every rock of a centre at most one cell away. Cube-sphere cells are rhombi whose
        // shortest height is about 0.84 of sqrt(area) near a face edge, so the globe keeps a wider margin.
        float reach = (globe ? 0.8f : 0.95f) * localEdge;
        uint salt = unchecked((uint)(g.biome + 1) * 0x632BE5ABu);

        var count = new LRandom(cellHash ^ 0x7F4A7C15u, salt);
        float expected = area * ctx.size * ctx.size / (s.clusterCell * s.clusterCell);
        int n = Mathf.FloorToInt(expected);
        if (count.NextFloat() < expected - n) n++;

        float expectedRocks = 0f;   // sum over this cell's candidates of p * cluster size, for the loners
        for (int i = 0; i < n; i++)
        {
            var r = new LRandom(cellHash ^ 0x2C1B3C6Du, unchecked(salt + (uint)(i + 1) * 0x85EBCA6Bu));
            float fa = r.NextFloat(), fb = r.NextFloat(), acceptDraw = r.NextFloat(), probeAngle = r.Range(0f, 90f);
            Vector3 centre = globe ? FaceUVToDir(face, -1f + (a + fa) * ctx.cellInv, -1f + (b + fb) * ctx.cellInv)
                                   : new Vector3((a + fa) * ctx.size, 0f, (b + fb) * ctx.size);

            // The biome must be here at all (rocks thin over the cross-fade by their own draws below).
            if (globe) ctx.biomeField.ComputeWeights3D(centre * ctx.planetRadius, bw, ctx.biomeCount);
            else ctx.biomeField.ComputeWeights(centre.x, centre.z, bw, ctx.biomeCount);
            if (bw[g.biome] < 0.05f) continue;
            if (!RockGround(ctx, centre, globe, out float h0, out Vector3 n0)) continue;

            Vector3 up = globe ? centre : Vector3.up;
            Vector3 t1 = Vector3.right, t2 = Vector3.forward;
            if (globe) TangentFrame(centre, out t1, out t2);
            float upness = Vector3.Dot(n0, up);
            float steep = Mathf.Clamp01((1f - upness) / 0.4f);

            // Rock-source weight: the cheap factors first; the cliff probes only when they can matter.
            uint noiseSeed = unchecked((uint)ctx.seed * 2246822519u + 0x0C7A0Bu + (uint)g.biome * 977u);
            float ov = globe
                ? TerrainNoise.Fbm3(centre.x * ctx.planetRadius / s.outcropScale - 7.1f, centre.y * ctx.planetRadius / s.outcropScale, centre.z * ctx.planetRadius / s.outcropScale + 3.3f, 3, noiseSeed)
                : TerrainNoise.Fbm(centre.x / s.outcropScale - 7.1f, centre.z / s.outcropScale + 3.3f, 3, noiseSeed);
            float outcrop = Smooth01((ov - (s.outcropThreshold - 0.25f)) / 0.5f);
            float cover = CoverMask(ctx, ctx.sources[1 + g.biome], centre, globe);
            float gate = Mathf.Lerp(1f, outcrop, s.outcropWeight) * Mathf.Lerp(1f, cover, s.coverInfluence);
            float cliff = 0f;
            if (s.cliffFootWeight > 0f && gate > 0f)
            {
                float maxRatio = 0f;
                for (int k = 0; k < 4; k++)
                {
                    float ang = (probeAngle + 90f * k) * Mathf.Deg2Rad;
                    Vector3 p = Offset(ctx, centre, globe, t1, t2, Mathf.Cos(ang) * s.cliffProbe, Mathf.Sin(ang) * s.cliffProbe);
                    if (RockGround(ctx, p, globe, out float hk, out _)) maxRatio = Mathf.Max(maxRatio, (hk - h0) / s.cliffProbe);
                }
                cliff = Smooth01((maxRatio - 0.7f) / 0.8f);   // 35 degrees .. 57 degrees of mean rise
            }
            float p01 = Mathf.Clamp01(s.baseWeight + s.steepWeight * steep + s.cliffFootWeight * cliff) * gate;

            // Downhill: the tangential part of the outward normal points downhill.
            Vector3 down = n0 - up * Vector3.Dot(n0, up);
            float dx = Vector3.Dot(down, t1), dz = Vector3.Dot(down, t2);
            float dl = Mathf.Sqrt(dx * dx + dz * dz);
            Vector2 downhill = dl > 1e-4f ? new Vector2(dx / dl, dz / dl) : Vector2.zero;
            float fan = s.downhillBias * Mathf.Clamp01((1f - upness) / 0.5f);
            // The shaded side: downhill on a slope, the local "north" (t2; +z on a flat world) on the flat.
            Vector2 shade2 = downhill * steep + new Vector2(0f, 1f) * (1f - steep);
            shade2 = shade2.sqrMagnitude > 1e-6f ? shade2.normalized : new Vector2(0f, 1f);
            Vector3 shade = (t1 * shade2.x + t2 * shade2.y).normalized;

            _clusterScratch.Clear();
            ComposeCluster(ctx, g, ref r, downhill, fan, reach, _clusterScratch);
            expectedRocks += p01 * _clusterScratch.Count;
            if (acceptDraw >= p01) continue;

            int clusterIndex = clusters++;
            for (int k = 0; k < _clusterScratch.Count; k++)
            {
                RockPlacement rp = _clusterScratch[k];
                rp.anchor = Offset(ctx, centre, globe, t1, t2, rp.anchor.x, rp.anchor.z);
                rp.cluster = clusterIndex;
                rp.biome = g.biome;
                rp.shade = shade;
                rp.id = unchecked(cellHash * 0x9E3779B1u + salt + (uint)(i * 131 + k) * 0x85EBCA6Bu);
                plan.Add(rp);
            }
        }

        if (s.lonerFraction <= 0f) return;

        // Loners: E[loners] / E[all rocks] = lonerFraction, cell by cell. Planned for all nine cells (like clusters; a
        // loner is a pure function of its own cell), so a neighbour cell's loner boulder is in the plan with its
        // moss and footprint whole at the plot border, and InPlot keeps only the plot's own.
        var lr = new LRandom(cellHash ^ 0x5851F42Du, salt);
        float expectedLoners = s.lonerFraction / (1f - s.lonerFraction) * expectedRocks;
        int nl = Mathf.FloorToInt(expectedLoners);
        if (lr.NextFloat() < expectedLoners - nl) nl++;
        float mixSum = s.lonerMix.x + s.lonerMix.y + s.lonerMix.z + s.lonerMix.w;
        for (int i = 0; i < nl; i++)
        {
            float fa = lr.NextFloat(), fb = lr.NextFloat(), pick = lr.NextFloat() * mixSum, scaleT = lr.NextFloat();
            var rp = new RockPlacement
            {
                yaw = lr.Range(0f, 360f), leanA = lr.Range(-1f, 1f), leanB = lr.Range(-1f, 1f), accept = lr.NextFloat(),
                variantDraw = lr.NextUInt(), loner = true, cluster = -1, biome = g.biome,
            };
            int c = pick < s.lonerMix.x ? 0 : pick < s.lonerMix.x + s.lonerMix.y ? 1 : pick < s.lonerMix.x + s.lonerMix.y + s.lonerMix.z ? 2 : 3;
            if (!g.Has(c)) continue;
            rp.sizeClass = c;
            rp.scale = Mathf.Lerp(g.classScale[c].x, g.classScale[c].y, scaleT);
            rp.anchor = globe ? FaceUVToDir(face, -1f + (a + fa) * ctx.cellInv, -1f + (b + fb) * ctx.cellInv)
                              : new Vector3((a + fa) * ctx.size, 0f, (b + fb) * ctx.size);
            Vector3 lt2 = Vector3.forward;
            if (globe) TangentFrame(rp.anchor, out _, out lt2);
            rp.shade = lt2;
            rp.id = unchecked(cellHash * 0x2545F491u + salt + (uint)(i + 1) * 0x9E3779B9u);
            plan.Add(rp);
        }
    }

    // The rocks of one cluster as offsets in its tangent frame (anchor = (dx, 0, dz)), core first. Draws every
    // number from `r` in a fixed order, then keeps a rock only if it clears the ones kept before it.
    static void ComposeCluster(BuildContext ctx, RockClusterContext.Group g, ref LRandom r, Vector2 downhill, float fan, float reach,
                               List<RockPlacement> outList)
    {
        RockClusterSettings s = g.s;
        int B = (int)RockSizeClass.Boulder, K = (int)RockSizeClass.Block, S = (int)RockSizeClass.Stone, P = (int)RockSizeClass.Pebble;

        bool blockCore = g.Has(K) && (r.NextFloat() < s.blockCoreChance || !g.Has(B));
        int coreClass = blockCore ? K : g.Has(B) ? B : -1;
        int nCore = coreClass < 0 ? 0 : blockCore ? RangeInt(ref r, 1, s.blocksMax) : RangeInt(ref r, s.coreBoulders.x, s.coreBoulders.y);
        int nExtra = blockCore && g.Has(B) ? RangeInt(ref r, s.blockBoulders.x, s.blockBoulders.y) : 0;

        // Core sizes first: the cluster's radius depends on them.
        float coreR = 0f;
        float coreScale0 = 0f;
        nCore = Mathf.Min(nCore, kMaxCore);
        Span<float> coreScales = stackalloc float[kMaxCore];
        for (int k = 0; k < nCore; k++)
        {
            coreScales[k] = Mathf.Lerp(g.classScale[coreClass].x, g.classScale[coreClass].y, r.NextFloat());
            coreR = Mathf.Max(coreR, coreScales[k]);
            if (k == 0) coreScale0 = coreScales[k];
        }
        if (nCore == 0) coreR = 0.5f;
        float sizeFactor = Mathf.Clamp(coreR / kRefCoreRadius, 0.6f, 2.5f);
        int nStones = g.Has(S) ? Mathf.RoundToInt(r.Range(s.stones.x, s.stones.y) * sizeFactor) : 0;
        int nPebbles = g.Has(P) ? Mathf.RoundToInt(r.Range(s.pebbles.x, s.pebbles.y) * sizeFactor) : 0;
        // The apron: how far beyond the core's edge the small rocks spread. Grows with the square root of the core
        // radius, so a block's apron is wider than a boulder's but not six times wider.
        float apron = Mathf.Max(s.spreadMin, s.spread * Mathf.Sqrt(coreR / kRefCoreRadius));

        for (int k = 0; k < nCore; k++)
        {
            float ang = r.Range(0f, 2f * Mathf.PI), gap = r.Range(0.85f, 1.15f);
            Vector2 off = Vector2.zero;
            if (k > 0)
            {
                float d = (coreScale0 + coreScales[k]) * gap;
                off = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * d;
                off += downhill * (fan * 0.5f * d);
            }
            AddRock(ref r, g, coreClass, coreScales[k], off, reach, outList);
        }
        AddRing(ref r, g, B, nExtra, coreR, apron * 0.3f, apron, s.sizeFalloff, downhill, fan, reach, outList);
        AddRing(ref r, g, S, nStones, coreR * 0.9f, apron * 0.4f, apron, s.sizeFalloff, downhill, fan, reach, outList);
        AddRing(ref r, g, P, nPebbles, coreR * 0.9f, apron * 0.6f, apron, s.sizeFalloff, downhill, fan, reach, outList);
    }

    static void AddRing(ref LRandom r, RockClusterContext.Group g, int c, int count, float inner, float sigma, float apron, float falloff,
                        Vector2 downhill, float fan, float reach, List<RockPlacement> outList)
    {
        for (int k = 0; k < count; k++)
        {
            float ang = r.Range(0f, 2f * Mathf.PI);
            float dist = inner + Rayleigh(r.NextFloat(), sigma);
            float scaleT = r.NextFloat();
            // Smaller toward the edge: the top of the size range is cut away with distance.
            float edge = Mathf.Clamp01((dist - inner) / Mathf.Max(1e-3f, 1.5f * apron));
            float scale = Mathf.Lerp(g.classScale[c].x, g.classScale[c].y, scaleT * (1f - falloff * edge));
            Vector2 off = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang)) * dist + downhill * (fan * dist);
            AddRock(ref r, g, c, scale, off, reach, outList);
        }
    }

    // Draws the rock's remaining numbers, clamps it within `reach`, and keeps it if it clears the rocks kept so far.
    static void AddRock(ref LRandom r, RockClusterContext.Group g, int c, float scale, Vector2 off, float reach, List<RockPlacement> outList)
    {
        var rp = new RockPlacement
        {
            sizeClass = c, scale = scale,
            yaw = r.Range(0f, 360f), leanA = r.Range(-1f, 1f), leanB = r.Range(-1f, 1f), accept = r.NextFloat(), variantDraw = r.NextUInt(),
        };
        float m = off.magnitude;
        if (m > reach) off *= reach / m;
        rp.anchor = new Vector3(off.x, 0f, off.y);
        for (int j = 0; j < outList.Count; j++)
        {
            RockPlacement o = outList[j];
            float need = Mathf.Max(0.3f * Mathf.Min(g.classSpacing[c], g.classSpacing[o.sizeClass]), kTouch * (scale + o.scale));
            float ddx = o.anchor.x - off.x, ddz = o.anchor.z - off.y;
            if (ddx * ddx + ddz * ddz < need * need) return;
        }
        outList.Add(rp);
    }

    // ---- placing the plan ---------------------------------------------------------------------------

    // The plan's rocks inside plot `key`, grounded and filtered, as instances per species (null: none).
    static List<Instance>[] PlaceRockPlan(BuildContext ctx, long key, List<RockPlacement> plan, Span<float> bw)
    {
        List<Instance>[] perSpecies = null;
        Unpack(key, out int face, out _, out _);
        bool globe = face != kFlatFace;
        RockClusterContext rc = ctx.rocks;
        for (int i = 0; i < plan.Count; i++)
        {
            RockPlacement rp = plan[i];
            if (!InPlot(ctx, rp.anchor, globe, key)) continue;
            int si; Instance inst;
            if (rp.resolved)
            {
                if (!rp.placed) continue;
                si = rp.placedSpecies;
                inst = new Instance { trs = rp.placedTrs, pos = rp.placedPos, variant = rp.placedVariant };
            }
            else if (!TryPlaceRock(ctx, rc, rp, globe, bw, out si, out inst)) continue;
            perSpecies ??= new List<Instance>[ctx.species.Length];
            (perSpecies[si] ??= new List<Instance>(8)).Add(inst);
        }
        return perSpecies;
    }

    static bool TryPlaceRock(BuildContext ctx, RockClusterContext rc, RockPlacement rp, bool globe, Span<float> bw, out int si, out Instance inst)
    {
        si = -1; inst = default;
        if (globe) ctx.biomeField.ComputeWeights3D(rp.anchor * ctx.planetRadius, bw, ctx.biomeCount);
        else ctx.biomeField.ComputeWeights(rp.anchor.x, rp.anchor.z, bw, ctx.biomeCount);
        if (rp.accept > bw[rp.biome]) return false;
        if (!RockGround(ctx, rp.anchor, globe, out float h, out Vector3 normal)) return false;
        Vector3 dir = globe ? rp.anchor : Vector3.up;
        float up = Vector3.Dot(normal, dir);
        float height = globe ? h - ctx.planetRadius : h;

        // The species of this class whose slope window is the tightest one containing the ground.
        RockClusterContext.Group g = null;
        for (int k = 0; k < rc.groups.Length; k++) if (rc.groups[k].biome == rp.biome) { g = rc.groups[k]; break; }
        if (g == null || !g.Has(rp.sizeClass)) return false;
        float best = float.MaxValue;
        foreach (int cand in g.byClass[rp.sizeClass])
        {
            BuildContext.Species cs = ctx.species[cand];
            if (up < cs.minUpness || (cs.maxUpness < 1f && up > cs.maxUpness)) continue;
            if (height < cs.minHeight || height > cs.maxHeight) continue;
            float width = cs.maxUpness - cs.minUpness;
            if (width < best) { best = width; si = cand; }
        }
        if (si < 0) return false;
        BuildContext.Species sp = ctx.species[si];

        float leanX = rp.leanA * sp.lean, leanZ = rp.leanB * sp.lean;
        Quaternion rot; Vector3 pos;
        if (globe)
        {
            rot = FromTo(Vector3.up, dir) * AxisAngle(Vector3.up, rp.yaw);
            if (sp.lean > 0f) rot = rot * AxisAngle(Vector3.right, leanX) * AxisAngle(Vector3.forward, leanZ);
            pos = ctx.planetCentre + dir * (h - sp.sink * rp.scale);
        }
        else
        {
            rot = AxisAngle(Vector3.up, rp.yaw);
            if (sp.lean > 0f) rot = AxisAngle(Vector3.right, leanX) * AxisAngle(Vector3.forward, leanZ) * rot;
            pos = new Vector3(rp.anchor.x, h - sp.sink * rp.scale, rp.anchor.z);
        }
        inst = new Instance { trs = TRS(pos, rot, rp.scale), pos = pos, variant = (int)(rp.variantDraw % (uint)sp.variants) };
        return true;
    }

    // ---- what plants take from the rocks -------------------------------------------------------------

    // Rock affinity: candidates for every nearRocks species of a rock's biome on the shaded / downhill side of
    // each boulder and block of the plan, between 0.9 and 1.5 of its radius out, kept when they land in `key`.
    // They pass the biome-weight draw, the spacing rule and the ground search like colony candidates, but no
    // cover mask (a rock shades its moss in a glade too).
    static void AddRockAffinityCandidates(BuildContext ctx, long key, List<RockPlacement> plan, List<Candidate> outList)
    {
        Unpack(key, out int face, out _, out _);
        bool globe = face != kFlatFace;
        RockClusterContext rc = ctx.rocks;
        for (int i = 0; i < plan.Count; i++)
        {
            RockPlacement rock = plan[i];
            if (!rock.Big || !rock.placed) continue;   // only rocks that are really there shade a plant
            RockClusterContext.Group g = null;
            for (int k = 0; k < rc.groups.Length; k++) if (rc.groups[k].biome == rock.biome) { g = rc.groups[k]; break; }
            if (g == null || g.nearRocks.Length == 0) continue;

            Vector3 up = globe ? rock.anchor : Vector3.up;
            Vector3 side = Vector3.Cross(up, rock.shade);   // tangent, perpendicular to the shade direction
            for (int ni = 0; ni < g.nearRocks.Length; ni++)
            {
                int si = g.nearRocks[ni];
                BuildContext.Species sp = ctx.species[si];
                float perMetre = g.nearRocksPerMetre[ni];
                var r = new LRandom(rock.id ^ 0x68E31DA4u, unchecked((uint)(si + 1) * 0x9E3779B9u));
                float expected = perMetre * rock.scale;
                int n = Mathf.FloorToInt(expected);
                if (r.NextFloat() < expected - n) n++;
                for (int k = 0; k < n; k++)
                {
                    float ang = r.Range(-70f, 70f) * Mathf.Deg2Rad;
                    float dist = rock.scale * r.Range(0.9f, 1.5f);
                    var cand = new Candidate
                    {
                        species = si,
                        scale = sp.scaleMin + (sp.scaleMax - sp.scaleMin) * r.NextFloat(),
                        yaw = r.Range(0f, 360f),
                        leanX = r.Range(-1f, 1f) * sp.lean,
                        leanZ = r.Range(-1f, 1f) * sp.lean,
                        accept = r.NextFloat(),
                        cover = 0f,
                        spacing = sp.spacing,
                        variant = (int)(r.NextUInt() % (uint)sp.variants),
                        order = outList.Count,
                    };
                    Vector3 t = rock.shade * Mathf.Cos(ang) + side * Mathf.Sin(ang);
                    cand.anchor = globe ? (rock.anchor * ctx.planetRadius + t * dist).normalized
                                        : new Vector3(rock.anchor.x + t.x * dist, 0f, rock.anchor.z + t.z * dist);
                    if (!InPlot(ctx, cand.anchor, globe, key)) continue;
                    outList.Add(cand);
                }
            }
        }
    }

    // The uniform scatter of every grammar-less nearRocks species (RockClusterContext.uniformAsCandidate), drawn
    // number for number as BuildPlot's uniform loop draws it, but handed to the candidate path: there it keeps the
    // spacing rule against its own affinity plants (no doubles at a rock's foot) and the rock footprints.
    // Satellites are not placed on this path (plants have none).
    static void AddUniformAsCandidates(BuildContext ctx, long key, uint plotHash, float areaFactor, List<Candidate> outList)
    {
        Unpack(key, out int face, out int a, out int b);
        bool globe = face != kFlatFace;
        bool[] flags = ctx.rocks.uniformAsCandidate;
        for (int si = 0; si < flags.Length; si++)
        {
            if (!flags[si]) continue;
            BuildContext.Species sp = ctx.species[si];
            var rng = new LRandom(plotHash, unchecked((uint)(si * 0x9E3779B9u)));
            if (rng.NextFloat() > sp.plotChance) continue;
            float expected = sp.perPlot * areaFactor;
            int count = Mathf.FloorToInt(expected);
            if (rng.NextFloat() < expected - count) count++;
            for (int i = 0; i < count; i++)
            {
                float fa = rng.NextFloat(), fb = rng.NextFloat();
                var cand = new Candidate
                {
                    species = si,
                    scale = rng.Range(sp.scaleMin, sp.scaleMax),
                    yaw = rng.Range(0f, 360f),
                    leanX = rng.Range(-sp.lean, sp.lean),
                    leanZ = rng.Range(-sp.lean, sp.lean),
                    variant = (int)(rng.NextUInt() % (uint)sp.variants),
                    accept = rng.NextFloat(),
                    cover = rng.NextFloat(),
                    spacing = sp.spacing,
                    order = outList.Count,
                };
                cand.anchor = globe ? FaceUVToDir(face, -1f + (a + fa) * ctx.cellInv, -1f + (b + fb) * ctx.cellInv)
                                    : new Vector3((a + fa) * ctx.size, 0f, (b + fb) * ctx.size);
                outList.Add(cand);
            }
        }
    }

    // True when a colony candidate stands inside a placed boulder or block of the plan.
    static bool InsideRock(BuildContext ctx, List<RockPlacement> plan, Vector3 anchor, bool globe)
    {
        for (int i = 0; i < plan.Count; i++)
        {
            RockPlacement rock = plan[i];
            if (!rock.Big || !rock.placed) continue;
            float d = globe ? (anchor - rock.anchor).magnitude * ctx.planetRadius
                            : Mathf.Sqrt((anchor.x - rock.anchor.x) * (anchor.x - rock.anchor.x) + (anchor.z - rock.anchor.z) * (anchor.z - rock.anchor.z));
            if (d < kFootprint * rock.scale) return true;
        }
        return false;
    }

    // ---- test seams ------------------------------------------------------------------------------------

    static BuildContext TestContext(PlantWorld world, DensityField field, BiomeDensityField biomeField, float filterWidth)
    {
        var entries = new List<Entry>();
        if (world.species != null)
            foreach (PlantSpecies sp in world.species) entries.Add(new Entry { sp = sp, biome = -1 });
        if (biomeField != null)
            for (int b = 0; b < biomeField.BiomeCount; b++)
            {
                Biome biome = biomeField.biomes[b];
                if (biome == null || biome.flora == null) continue;
                foreach (PlantSpecies sp in biome.flora) entries.Add(new Entry { sp = sp, biome = b });
            }
        return BuildContext.Capture(entries.ToArray(), world, field, biomeField, null, 0f, filterWidth, 0);
    }

    // The rock plan of one flat plot (every cluster of it and its neighbours, and its loners), before the ground
    // search and filters. For tests.
    internal static List<RockPlacement> PlanFlatRocksForTest(PlantWorld world, DensityField field, BiomeDensityField biomeField, float filterWidth, int plotX, int plotZ)
    {
        BuildContext ctx = TestContext(world, field, biomeField, filterWidth);
        if (ctx.rocks == null) return new List<RockPlacement>();
        Span<float> bw = stackalloc float[BiomeDensityField.MaxBiomes];
        return new List<RockPlacement>(PlanRocks(ctx, PackFlat(plotX, plotZ), bw));
    }

    // Is this plan rock placed (inside its plot, past the biome draw and the ground filters)? With the species it
    // takes and its instance position. For tests.
    internal static bool PlaceFlatRockForTest(PlantWorld world, DensityField field, BiomeDensityField biomeField, float filterWidth,
                                              RockPlacement rp, out int species, out Vector3 pos)
    {
        BuildContext ctx = TestContext(world, field, biomeField, filterWidth);
        Span<float> bw = stackalloc float[BiomeDensityField.MaxBiomes];
        pos = default; species = -1;
        if (ctx.rocks == null) return false;
        bool ok = TryPlaceRock(ctx, ctx.rocks, rp, false, bw, out species, out Instance inst);
        if (ok) pos = inst.pos;
        return ok;
    }
}
