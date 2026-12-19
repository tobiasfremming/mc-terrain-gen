using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

public struct CaveNode
{
    public Vector3Int cell;
    public Vector3 pos;      // jittered point projected onto the node's level altitude
    public int level;        // index into CaveSettings.levels
    public bool cavern;
    public Vector3 radii;    // cavern ellipsoid (rx, ry, rz); zero for plain junctions
    public float floorAlt;   // cavern floor altitude (level alt - 0.55 ry); level alt otherwise
    public bool lake;        // cavern only
    public bool entrance;
    public bool skylight;    // cavern only
    public bool absorbed;    // Task 7C: inside a great cavern (no cavern of its own; its tunnels open into it)
    public bool sealedOff;   // feedback C9: inside a terrace cavern's bound: no passages at all (they would drain its pools)
    public bool crystal;     // a crystal cave (CaveNetwork.Crystal.cs; crystals: CaveCrystals)
    public uint hash;
}

// Task 8D: a cave stream for the water track (CaveNetwork.StreamPaths), world space, downhill order.
public struct CaveStream
{
    public Vector3Int a, b;     // the passage's end cells
    public Vector3[] points;    // the channel's water line, source end first (null: no stream)
    public float[] width;       // channel width at the surface (m)
    public float[] surface;     // water surface altitude at each point
    public bool hasFall;
    public CaveFall fall;
}

// Task 8D: a waterfall: where a stream drops (a river's knee K down to its lower node).
public struct CaveFall
{
    public Vector3 top, bottom;
    public float width;
    public Vector3 pool;        // the plunge pool's centre on the floor at the foot (water surface: pool.y - 0.1)
    public float poolRadius;    // its radius at the floor (m)
}

// Task 7C: a great cavern (CaveNetwork.TryGreatCavern), flat worlds only.
public struct GreatCavern
{
    public Vector2Int region;
    public Vector3 centre;      // the ellipsoid centre
    public Vector3 radii;       // (x, y, z) semi-axes, world-axis aligned
    public float floorAlt;      // flat floor
    public float ceilingAlt;    // slab ceiling
    public float lakeLevel;     // water surface (floorAlt - 0.4)
    public Vector2 lakeRadii;   // the water's plan half-axes (x, z) at lakeLevel; zero: no lake
    public float Width => 2f * radii.x;
    public float Depth => 2f * radii.z;
    public float Height => ceilingAlt - floorAlt;
    public float LakeArea => Mathf.PI * lakeRadii.x * lakeRadii.y;
    public int style;           // feedback C7: 0 low hall, 1 fault rift, 2 classic
    public float shear;         // a rift's wall lean (horizontal metres per metre of height)
    public Vector3 lakeCentre;  // the water's centre (moved toward a fall's mouth, feedback C8)
    public bool hasFall;        // feedback C8: a passage high on the wall pours a fall into the lake
    public Vector3 fallDir;     // plan direction from the centre to the fall's mouth
    public Vector3 hallCentre;  // the hall the entries open into (a terrace cavern: its end hall), its radii
    public Vector3 hallRadii;
    public Vector3 terraceTop;  // feedback C9 (style 3): a flat stand on the top landing
    public float chasmDepth;    // round 4: how far the air goes below floorAlt (a rift's chasm, a terrace's deep lake)
    public Vector3 ledge;       // round 4 (style 1, a rift): the walkable ledge's top centre
    public bool cavernic;       // a rift whose abyss drops into a Cavernic hall (CaveNetwork.CavernicPrim)
    public Vector3 cavernicOrigin;   // the hall's water level on the lane under the abyss (centre of the hall along x)
    public Vector3 cavernicHalf;     // the hall's inner half-extent along x, height above the water, half-extent along z (m)
    public float cavernicScale;      // metres per Cavernic unit
    public float cavernicEdge;       // metres past cavernicHalf over which the hall closes in to rock (its air and water reach into it)
}

// Feedback C9: a terrace cavern's rimstone pool (CaveNetwork.TerracesNear), world space.
public struct CaveTerracePool
{
    public Vector3 centre;      // on the water surface
    public float level;         // the water surface altitude (the lip - 0.1)
    public Vector2 radii;       // plan half-axes (x, z) at the surface
    public float lipHeight;     // the lip's altitude: the water spills over it
    public Vector3 lip;         // the point on the lip where it spills (downhill side)
}

// Feedback C9: a terrace cavern: pools top to bottom, a flow from each pool's lip down its step (to the next pool,
// the last one to the end hall's lake), and the end hall.
public struct CaveTerrace
{
    public Vector2Int region;
    public CaveTerracePool[] pools;
    public CaveStream[] flows;
    public GreatCavern endLake;
    public Vector3[] chambers;  // each chamber's floor centre (world), top to bottom
    public Vector2 chamberRadii;// their plan half-axes (along the staircase, across)
    public float downhill;      // +1 / -1: the staircase descends along world x
    public Vector3 island;      // round 4: the end lake's island massif, plan centre (y: the lake bed)
    public Vector3 islandHalf;  // x: its base's half width; y: its peak's height over the lake bed (round 5: not to the roof)
    public Vector3 summit2;     // the lower second summit's top centre
}

// A cliff mouth (caves Task 5): where an entrance node's tunnel breaks out at
// the foot of a cliff in the uncarved ground. The first segment of the mouth
// tunnel runs from `start` (outside the face, over the foot) to `inner`
// (inside the cliff); the rest of the chain winds down to the node.
public struct CaveMouth
{
    public Vector3 face;        // where the mouth axis crosses the cliff face (axis height)
    public Vector3 outward;     // unit tangent pointing out of the cliff, away from the node
    public Vector3 start, inner;// the first segment's axis: outside the face -> inside the cliff
    public float radius;        // mouth radius at `start` (3-6 m)
    public float floorAlt;      // altitude of the mouth floor (just under the foot ground)
    public float cliffHeight;   // rock above the foot over the open stretch (m)
    public float openLength;    // arc length from `start` that is open whatever the gate (then a 6 m fade)
    public float warpShare;     // share of the cave warp on the first segment
    public int segments;        // capsules in the chain: the mouth stretch + 1-6 legs down to the node
    // Task 5c: a grotto (wide, low opening into a large cavern behind the face)
    public bool grotto;
    public float width, height;     // the opening (m)
    public float entryDepth;        // from the face to the cavern's front (m)
    public Vector3 cavernCentre, cavernRadii;   // the grotto cavern (rx along the opening, ry, rz); a show cavern for dripstones (Task 6)
}

// a is the node of the queried cell, b the neighbour. Orientation carries no
// meaning for a river: consumers order the ends by level altitude.
public struct CaveEdge
{
    public CaveNode a, b;
    public bool river;
}

// The lattice part of the cave network: one radial layer of shell cells, one
// hashed node per shell cell, and edges derived per cell with no global state.
// Immutable after construction (settings are copied) and thread-safe.
public sealed partial class CaveNetwork
{
    const float kJitter = 0.35f;

    readonly CaveFrame frame;
    readonly uint seed;
    readonly float cellSize, shellAlt;
    readonly float[] levels;
    readonly float pExtraEdge, pRiver, pCavern, pLake, pEntrance, pSkylight;
    readonly float pStream;   // Task 8D
    readonly float nodeDropout, drainageRelief;   // Task 5d
    readonly float speleoCell, speleoDensity, pStalagmite, pBoulder;   // Task 6
    readonly bool tunnels;          // Task 4c: false = no edges at all
    readonly ICaveGround ground;    // Task 4c/5: what lake basin rims and cliff mouths follow (null without either)
    // carve (Task 2)
    float roofMin, roofBand, gateLift, carveBlend, warpAmp, warpFreq, wallDetailAmp;
    float rockBlocks, rockCell, rockInv, rockBevel; int rockN; uint rockSeed;   // 2026-12-18: rock blocks (RockBlocks)
    float minLevel, maxLevel;

    // The 18 face + edge neighbours (no corners), in a fixed order.
    static readonly Vector3Int[] kNeighbours = BuildNeighbours();

    static Vector3Int[] BuildNeighbours()
    {
        var list = new List<Vector3Int>(18);
        for (int z = -1; z <= 1; z++)
            for (int y = -1; y <= 1; y++)
                for (int x = -1; x <= 1; x++)
                {
                    int n = (x != 0 ? 1 : 0) + (y != 0 ? 1 : 0) + (z != 0 ? 1 : 0);
                    if (n == 1 || n == 2) list.Add(new Vector3Int(x, y, z));
                }
        return list.ToArray();
    }

    public CaveNetwork(CaveSettings s, CaveFrame f) : this(s, f, null) { }

    // ground: the uncarved field lake basins sit on (CaveSettings.Network
    // passes the field that carves). Ignored without basins.
    public CaveNetwork(CaveSettings s, CaveFrame f, ICaveGround ground)
    {
        frame = f;
        tunnels = s.tunnels;
        this.ground = s.NeedsGround ? ground : null;
        seed = unchecked((uint)s.seed);
        cellSize = Mathf.Max(1f, s.cellSize);
        shellAlt = s.shellAlt;
        levels = (s.levels != null && s.levels.Length > 0) ? (float[])s.levels.Clone() : new[] { s.shellAlt };
        pExtraEdge = s.pExtraEdge; pRiver = s.pRiver; pCavern = s.pCavern;
        InitCrystal(s);   // before anything builds a node (TryGetNode reads pCrystal)
        pStream = Mathf.Clamp01(s.pStream);
        nodeDropout = Mathf.Clamp(s.nodeDropout, 0f, 0.6f);
        speleoCell = Mathf.Max(2f, s.speleoCell);
        speleoDensity = Mathf.Clamp01(s.speleoDensity);
        pStalagmite = Mathf.Clamp01(s.pStalagmite);
        pBoulder = Mathf.Clamp(s.pBoulder, 0f, 0.3f);
        drainageRelief = Mathf.Max(0f, s.drainageRelief);
        pLake = s.pLake; pEntrance = s.pEntrance; pSkylight = s.pSkylight;
        InitGreat(s);
        InitCarve(s);
    }

    Vector3 CellCentre(Vector3Int c) => (new Vector3(c.x, c.y, c.z) + new Vector3(0.5f, 0.5f, 0.5f)) * cellSize;

    public bool IsShellCell(Vector3Int cell)
    {
        float a = frame.Altitude(CellCentre(cell));
        return a >= shellAlt - cellSize * 0.5f && a < shellAlt + cellSize * 0.5f;
    }

    // ---- hashing: TerrainNoise.Hash (2D) composed into 3D, then salted per use ----
    static uint H(uint x, uint y, uint z, uint seed)
        => TerrainNoise.Hash(x, TerrainNoise.Hash(y, z, seed ^ 0x9E3779B9u), seed);

    static uint Salt(uint h, uint salt, uint seed) => TerrainNoise.Hash(h, salt, seed);

    static float U01(uint h) => (h >> 8) * (1f / 16777216f);

    static uint CellHash(Vector3Int c, uint seed)
        => H(unchecked((uint)c.x), unchecked((uint)c.y), unchecked((uint)c.z), seed);

    public bool TryGetNode(Vector3Int cell, out CaveNode n)
    {
        n = default;
        if (!IsShellCell(cell)) return false;
        uint h = CellHash(cell, seed);
        if (U01(Salt(h, 12u, seed)) < nodeDropout) return false;   // Task 5d: uneven spacing
        n.cell = cell;
        n.hash = h;

        float jx = (U01(Salt(h, 1u, seed)) * 2f - 1f) * kJitter * cellSize;
        float jy = (U01(Salt(h, 2u, seed)) * 2f - 1f) * kJitter * cellSize;
        float jz = (U01(Salt(h, 3u, seed)) * 2f - 1f) * kJitter * cellSize;
        n.level = (int)(Salt(h, 4u, seed) % (uint)levels.Length);
        float lvlAlt = levels[n.level];
        n.pos = frame.AtAltitude(CellCentre(cell) + new Vector3(jx, jy, jz), lvlAlt);

        n.cavern = U01(Salt(h, 5u, seed)) < pCavern;
        // Task 7C: a node near a great cavern gives up its own cavern (whose
        // floor formations would float in the great cavern's air)
        n.absorbed = NearGreatCavern(n.pos, out bool terrace);
        if (n.absorbed) n.cavern = false;
        n.sealedOff = terrace;
        if (terrace) n.entrance = false;
        // Task 8C: no isolated bubbles: a node with no neighbouring node has no passage, so no cavern
        if (n.cavern && tunnels && !AnyNeighbour(cell)) n.cavern = false;
        n.lake = n.cavern && U01(Salt(h, 6u, seed)) < pLake;
        n.entrance = U01(Salt(h, 7u, seed)) < pEntrance;
        n.skylight = n.cavern && U01(Salt(h, 8u, seed)) < pSkylight;
        if (n.cavern)
        {
            float rx = Mathf.Lerp(18f, 45f, U01(Salt(h, 9u, seed)));
            float rz = rx * Mathf.Lerp(0.45f, 0.85f, U01(Salt(h, 10u, seed)));   // Task 5d: elongated along e1 (a joint)
            float ry = Mathf.Lerp(8f, 20f, U01(Salt(h, 11u, seed)));
            n.radii = new Vector3(rx, ry, rz);
            n.floorAlt = lvlAlt - 0.55f * ry;
        }
        else
        {
            n.radii = Vector3.zero;
            n.floorAlt = lvlAlt;
        }
        if (n.cavern) ApplyCrystal(ref n, h, lvlAlt);
        return true;
    }

    // A neighbouring cell holds a node (TryGetNode's own existence test: shell cell, not dropped).
    bool AnyNeighbour(Vector3Int cell)
    {
        for (int i = 0; i < kNeighbours.Length; i++)
        {
            var c = cell + kNeighbours[i];
            if (IsShellCell(c) && U01(Salt(CellHash(c, seed), 12u, seed)) >= nodeDropout) return true;
        }
        return false;
    }

    // Pair hash, identical from either end.
    uint PairHash(Vector3Int a, Vector3Int b)
    {
        bool aFirst = a.x != b.x ? a.x < b.x : (a.y != b.y ? a.y < b.y : a.z < b.z);
        Vector3Int lo = aFirst ? a : b, hi = aFirst ? b : a;
        return TerrainNoise.Hash(CellHash(lo, seed), CellHash(hi, seed), seed ^ 0x85EBCA6Bu);
    }

    // The neighbour cell this cell's primary link points at; false if no
    // neighbouring shell cell exists.
    // Task 5d: a dendritic network. Every node has a drainage potential: its
    // level's altitude plus large-scale noise (drainageRelief m) plus a
    // little hash. Its primary passage runs to its lowest neighbouring node,
    // so passages join into trunks like a branchwork cave; a node lower than
    // all its neighbours (a sink) also links to its second-lowest one, which
    // joins neighbouring drainage systems. Mean degree ~2, few junctions.
    float Potential(in CaveNode n)
        => levels[n.level] + drainageRelief * (2f * TerrainNoise.VNoise3(n.cell.x * 0.35f, n.cell.y * 0.35f, n.cell.z * 0.35f, seed ^ 0x51ED270Bu) - 1f)
           + 5f * U01(Salt(n.hash, 21u, seed));

    // The neighbour cell this cell's node drains to (and, for a sink, the
    // second-lowest neighbour as well); false if it has no neighbouring node.
    bool TryPrimary(Vector3Int cell, out Vector3Int target) => TryPrimary(cell, out target, out _);

    bool TryPrimary(Vector3Int cell, out Vector3Int target, out Vector3Int second)
    {
        target = second = cell;
        if (!TryGetNode(cell, out var self)) return false;
        float best = float.MaxValue, next = float.MaxValue;
        bool any = false;
        for (int i = 0; i < kNeighbours.Length; i++)
        {
            var nb = cell + kNeighbours[i];
            if (!TryGetNode(nb, out var n)) continue;
            float f = Potential(n);
            if (f < best) { next = best; second = target; best = f; target = nb; }
            else if (f < next) { next = f; second = nb; }
            any = true;
        }
        if (!any) return false;
        if (best < Potential(self) || next == float.MaxValue) second = cell;   // not a sink: one link only
        return true;
    }

    // Appends every edge touching the node in `cell` (none if it holds no node).
    // An edge exists if either endpoint's rule says so; each rule uses only its
    // own cell and the pair hash, so EdgesOf(A) has B iff EdgesOf(B) has A.
    public void EdgesOf(Vector3Int cell, List<CaveEdge> into)
    {
        if (!tunnels || !TryGetNode(cell, out var self) || self.sealedOff) return;
        bool hasPrimary = TryPrimary(cell, out var myPrimary, out var mySecond);
        for (int i = 0; i < kNeighbours.Length; i++)
        {
            var nbCell = cell + kNeighbours[i];
            if (!TryGetNode(nbCell, out var nb) || nb.sealedOff) continue;

            bool link = hasPrimary && (myPrimary == nbCell || mySecond == nbCell);
            if (!link && TryPrimary(nbCell, out var theirPrimary, out var theirSecond) && (theirPrimary == cell || theirSecond == cell)) link = true;
            uint ph = PairHash(cell, nbCell);
            if (!link && U01(Salt(ph, 30u, seed)) < pExtraEdge) link = true;
            if (!link) continue;

            if (CrossesTerrace(self.pos, nb.pos)) continue;   // feedback C9: no passage through a terrace cavern's pools
            bool river = self.level != nb.level && U01(Salt(ph, 31u, seed)) < pRiver;
            into.Add(new CaveEdge { a = self, b = nb, river = river });
        }
    }
    // =====================================================================
    // Carve (Task 2): air primitives, the gate, and the carve step.
    // Plan: Design -> Construction (Primitives, Gate). Mirrored 1:1 by
    // Shaders/Compute/DensityCaves.hlsl (Task 4): keep it plain.
    //
    // Origin-relative (Task 4c): every evaluation runs relative to the
    // sample's neighbourhood key's cell centre O = (key + 0.5) cellSize, an
    // exact float for integer cellSize, so p - O is exact and no float
    // subtraction of two world-sized numbers happens (CPU or GPU). Primitives
    // are stored relative to O per key; the warp and wall-detail noise get
    // each key's lattice offset split into integer + fraction in double
    // (KeyFrame), so the noise is continuous across keys, sampled at full
    // float precision anywhere in the world, and identical on CPU and GPU.
    // =====================================================================

    // Shape constants from the Design (not tunables: the asset carries those).
    const float kFloorFrac = 0.6f;            // tunnel floor at axis - 0.6 r
    const float kRiverRun = 0.85f;            // river knee K at 85 % of the horizontal run
    const float kGrooveR = 1.2f, kGrooveDepth = 0.8f;
    const float kLakeFrac = 0.6f, kLakeDepthMin = 2f, kLakeDepthMax = 6f;
    // The Design's entrance ramp (12 degrees, 140 m, r <= 6). Task 5 replaced
    // the ramps with cliff mouths; these remain only because airCap and
    // bandHi were derived from them, and changing either would change every
    // carved sample.
    const float kRampDeg = 12f, kRampLen = 140f, kRampRMax = 6f;
    const float kSkyRMin = 3f, kSkyRMax = 8f, kSkyTopAlt = 600f, kSkyOffsetFrac = 0.3f;
    const float kCavernRxzMax = 45f, kCavernRyMax = 20f;
    const float kDetailWavelength = 6.5f;     // wall-detail fBm base wavelength (m)
    const float kBandPad = 60f;               // band = [min(levels) - 60, max(levels) + 60]
    // A cavern's tunnels and mouths attach this far above its floor (0.6 x
    // the old 7 m tunnel radius), so a mid-sized tunnel's floor meets the
    // cavern floor; crawlways enter a little above it, galleries a little
    // below.
    const float kCavernAttachLift = kFloorFrac * 7f;
    const float kFar = 1e4f;
    const float kMainBlend = 1.5f;   // Task 6: the smooth union of cavern and tunnel air

    // Kinds >= kSky are evaluated above the main band too: skylights and
    // basins (open to the sky, gate g = 1) and cliff mouths (open at the
    // mouth, crown-gated inside). Kind 2 was the entrance ramp (retired).
    const int kTunnel = 0, kCavern = 1, kSky = 3, kBasin = 4, kMouth = 5, kGrotto = 6, kChannel = 7, kSolid = 8, kGour = 9, kFloorSeg = 10, kCavernic = 11;   // kSolid: rock ADDED (a dam, a ledge, an island; feedback round 4)   // kGrotto: a grotto's cavern (main-gated, evaluated above the band too); kChannel: a river channel (water Task 13)

    // Lake basin column (Task 4c): the air above the cut surface reaches at
    // least 40 m over the rim, and up to the ground's highest point when the
    // ground has height bounds (BasinTop), so nothing is left floating.
    const float kBasinTop = 40f;

    // One air primitive, built once per neighbourhood in world space, and
    // stored per key relative to the key's origin (positions a and b only).
    // Lake basin (kBasin): a = rim centre, radii = (rx, depth, rz), y1 =
    // the open column's top above the rim (BasinTop), floorY = flat-bed
    // fraction rho0, r = bed noise amplitude, s0 = 1 / sqrt(1 + g^2) (g: the
    // steepest gradient of the cut surface), n1 = min(rx, rz) / k (k: the
    // lobed rho's Lipschitz factor), n2 = max(rx, rz) x the largest lobe,
    // len = rhoMax (the shore band's outer edge), lake.yz = lobe amplitudes,
    // b - a = (lobe phase 2, lobe phase 3, shore height) (Task 5c).
    struct Prim
    {
        public int kind;
        public Vector3 a, b;          // tunnel/mouth segment; cavern centre / skylight base / basin rim centre in a
        public Vector3 up, e1, e2;    // local frame (e1, e2 tangent)
        public Vector3 radii;         // cavern semi-axes (local e1, up, e2); basin (rx, depth, rz)
        public Vector3 lake;          // lake basin semi-axes; lake.y == 0: no lake; mouth: lake.x = open arc (0: none)
        public float floorY;          // cavern floor, local y; basin flat-bed fraction
        public float s0, len;         // tunnel/mouth arc length at a, segment length; basin slope normaliser
        public float n1, n2;          // tunnel radius-noise offsets; basin min / max radius; mouth warp share at a / b
        public float r;               // skylight radius, mouth radius at a; basin bed noise amplitude
        public float y1;              // skylight top, local y; basin headroom; mouth radius at b
        public bool groove;           // river segment: stream groove along the floor
        public int count;             // group header: how many members follow
    }

    float bandLo, bandHi, skyHi, warpBound, airCap;
    float lbMain, lbMouth, lbSky, lbAll;  // most negative value each group's air SDF can take
    bool hasSky;      // skylights exist
    bool hasOpen;     // skylights or lake basins exist: something carves above the main band
    uint warpSeed, detailSeed, radiusSeed;

    void InitCarve(CaveSettings s)
    {
        InitTunnels(s);
        roofMin = s.roofMin; roofBand = Mathf.Max(1e-3f, s.roofBand); gateLift = s.gateLift;
        carveBlend = Mathf.Max(0f, s.carveBlend);
        warpAmp = Mathf.Max(0f, s.warpAmp); warpFreq = s.warpFreq; wallDetailAmp = Mathf.Max(0f, s.wallDetailAmp);
        minLevel = float.MaxValue; maxLevel = float.MinValue;
        for (int i = 0; i < levels.Length; i++) { minLevel = Mathf.Min(minLevel, levels[i]); maxLevel = Mathf.Max(maxLevel, levels[i]); }

        float pad = wallDetailAmp + carveBlend + 1f;
        float rampTop = kRampLen * Mathf.Sin(kRampDeg * Mathf.Deg2Rad) + 2f * kRampRMax + pad;
        float below = 0.55f * kCavernRyMax + kLakeDepthMax + pad;
        bool underground = tunnels || pCavern > 0f || pEntrance > 0f;
        // round 4b: a fault rift's chasm goes down to kRiftChasmMax under its ledge (levels[1] - 2)
        if (pGreat > 0f) below = Mathf.Max(below, minLevel - (levels[Mathf.Min(1, levels.Length - 1)] - 2f - kRiftChasmMax) + pad);
        // a Cavernic hall: its water kCavernicDrop under the deepest chasm, its bed and outer box 0.36 units under that
        if (pGreat > 0f && pCavernic > 0f) below = Mathf.Max(below, minLevel - (levels[Mathf.Min(1, levels.Length - 1)] - 2f - kRiftChasmMax - kCavernicDrop - 0.4f * cavS) + pad);
        if (underground)
        {
            bandLo = minLevel - Mathf.Max(kBandPad, below);
            bandHi = maxLevel + Mathf.Max(kBandPad, Mathf.Max(rampTop, kCavernRyMax + pad));
        }
        else
        {
            // nothing underground (a basins-only lab): an empty main band
            bandLo = float.MaxValue;
            bandHi = float.MinValue;
        }
        hasSky = pSkylight > 0f && pCavern > 0f;
        skyHi = hasSky ? Mathf.Max(bandHi, kSkyTopAlt + pad) : bandHi;

        // The tangential warp moves a point by at most |(a, a, a)| = sqrt(3) a.
        warpBound = 1.7320508f * warpAmp;
        // SDF lower bounds: ellipsoid >= -max(r); capsule >= -r; cylinder >= -r.
        lbMain = -Mathf.Max(kCavernRxzMax, Mathf.Max(kTunnelBoundMax, kLakeFrac * kCavernRxzMax)) - 0.25f * kMainBlend;   // caverns clamp at -kCavernRxzMax (EvalCavern)
        lbMouth = -kMouthRMax;
        lbSky = -kSkyRMax;
        lbAll = Mathf.Min(lbMain, Mathf.Min(lbMouth, lbSky)) - wallDetailAmp;

        // Air cut-off: the carve only acts where the gated air SDF is below
        // airCap. Derived (Task 2) from the retired entrance ramp: a ramp
        // aimed at the point from a node >= 1.15 cells away along one axis
        // reached its horizontal run plus radius toward it, and the warp and
        // wall detail pulled it closer. Kept as it was, so the carve is
        // unchanged; cliff mouths are kept inside the clearance it leaves
        // (mouthReach).
        float rampRun = kRampLen * Mathf.Cos(kRampDeg * Mathf.Deg2Rad);
        airCap = Mathf.Max(carveBlend + 1f, 1.15f * cellSize - rampRun - kRampRMax - warpBound - wallDetailAmp);

        warpSeed = seed ^ 0x2C1B3C6Du;
        detailSeed = seed ^ 0x297A2D39u;
        radiusSeed = seed ^ 0x1B873593u;
        rockBlocks = Mathf.Clamp(s.rockBlocks, 0f, 0.6f);
        rockN = Mathf.Max(1, Mathf.RoundToInt(cellSize / Mathf.Max(2f, s.rockCell)));
        rockCell = cellSize / rockN;
        rockInv = rockN / cellSize;
        rockBevel = Mathf.Max(0.5f, s.rockBevel);
        rockSeed = seed ^ 0x5F356495u;

        InitBasins(s);
        InitMouths(s);
        InitRivers(s);
        hasOpen = hasSky || explicitBasins.Length > 0 || pLakeBasin > 0f || mouthsOn || channels.Length > 0;
    }

    // ---- river channels (water Task 13) ----
    //
    // One primitive per segment of a baked river (HydrologyAsset): a = the bed at the upstream point, b = downstream;
    // radii.x / radii.z = half widths at a / b; lake.x / lake.z = depths at a / b, lake.y = the bank slope (m per m);
    // y1 = the open column's height above the cut surface; floorY = the bank profile's width and len its end plus the
    // band (in half widths); s0 = 1 / sqrt(1 + g^2), g the
    // steepest slope of the cut surface. Open to the sky (g = 1), joined like the lake basins (plain min), and
    // evaluated at the UNWARPED point, so the channel matches the water ribbon drawn on it. Flat worlds only.

    const float kChannelProfile = 1.6f;  // the bank slopes from the bed up to the bank top over this many half widths (soft banks)
    const float kChannelBand = 5f;       // then a bank band (in half widths) over which ...
    const float kChannelBankRise = 2f;   // ... the cut surface rises at this slope (m per m): it meets the hillside in a
                                         // bank (<= 63 deg) wherever the ground rises across the channel, before the corridor ends (no slot walls up to ~0.75 cross slope)
    const float kChannelTop = 12f;       // open column above the bank top (m)

    Prim[] channels = new Prim[0];
    readonly Dictionary<long, List<int>> _channelCells = new Dictionary<long, List<int>>();
    HydrologyAsset hydrologyRef;
    int hydrologyVersion;
    bool carveRiversSetting;

    static long ChannelCellKey(int x, int z) => ((long)x << 32) ^ (uint)z;

    void InitRivers(CaveSettings s)
    {
        hydrologyRef = s.hydrology;
        hydrologyVersion = s.hydrology != null ? s.hydrology.version : 0;
        carveRiversSetting = s.carveRivers;
        if (s.hydrology == null || !s.carveRivers || frame.planet || s.hydrology.rivers == null) return;
        var list = new List<Prim>();
        float lo = float.MaxValue, hi = float.MinValue, lb = 0f;
        foreach (var river in s.hydrology.rivers)
        {
            if (river.points == null || river.points.Length < 2) continue;
            // the carve needs far fewer segments than the drawn ribbon: keep the points a straight segment cannot
            // replace within kChannelTol (bed, sideways, width, depth), at most kChannelMaxSeg apart
            var keep = SimplifyChannel(river);
            for (int ki = 0; ki + 1 < keep.Count; ki++)
            {
                int i = keep[ki], j = keep[ki + 1];
                var P = MakeChannel(river.points[i], river.points[j], 0.5f * river.width[i], 0.5f * river.width[j],
                                    river.depth[i], river.depth[j]);
                if (P.radii.x < 0.25f && P.radii.z < 0.25f) continue;
                int idx = list.Count;
                list.Add(P);
                // the columns (keys) whose points it can reach below airCap
                float reach = Mathf.Max(P.radii.x, P.radii.z) * P.len + airCap + 1f;
                float x0 = Mathf.Min(P.a.x, P.b.x) - reach, x1 = Mathf.Max(P.a.x, P.b.x) + reach;
                float z0 = Mathf.Min(P.a.z, P.b.z) - reach, z1 = Mathf.Max(P.a.z, P.b.z) + reach;
                for (int cz = Mathf.FloorToInt(z0 / cellSize); cz <= Mathf.FloorToInt(z1 / cellSize); cz++)
                    for (int cx = Mathf.FloorToInt(x0 / cellSize); cx <= Mathf.FloorToInt(x1 / cellSize); cx++)
                    {
                        long key = ChannelCellKey(cx, cz);
                        if (!_channelCells.TryGetValue(key, out var cell)) _channelCells[key] = cell = new List<int>();
                        cell.Add(idx);
                    }
                float bedLo = Mathf.Min(P.a.y, P.b.y), bedHi = Mathf.Max(P.a.y, P.b.y);
                lo = Mathf.Min(lo, bedLo - airCap - 2f);
                // the highest the cut surface gets (the band's end) plus the column above it
                float cutMax = P.radii.y + P.lake.y * (P.len - P.floorY) * Mathf.Max(P.radii.x, P.radii.z);
                hi = Mathf.Max(hi, bedHi + cutMax + P.y1 + airCap + 2f);
                lb = Mathf.Min(lb, -P.y1);
            }
        }
        // pools (plunge pools, geyser vents): a channel of zero length is a round pool with the same banks
        if (s.hydrology.pools != null)
            foreach (var pool in s.hydrology.pools)
            {
                var P = MakeChannel(pool.floor, pool.floor, pool.radius, pool.radius, pool.depth, pool.depth);
                int idx = list.Count;
                list.Add(P);
                float reach = pool.radius * P.len + airCap + 1f;
                for (int cz = Mathf.FloorToInt((P.a.z - reach) / cellSize); cz <= Mathf.FloorToInt((P.a.z + reach) / cellSize); cz++)
                    for (int cx = Mathf.FloorToInt((P.a.x - reach) / cellSize); cx <= Mathf.FloorToInt((P.a.x + reach) / cellSize); cx++)
                    {
                        long key = ChannelCellKey(cx, cz);
                        if (!_channelCells.TryGetValue(key, out var cell)) _channelCells[key] = cell = new List<int>();
                        cell.Add(idx);
                    }
                lo = Mathf.Min(lo, P.a.y - airCap - 2f);
                hi = Mathf.Max(hi, P.a.y + P.radii.y + P.lake.y * (P.len - P.floorY) * P.radii.x + P.y1 + airCap + 2f);
                lb = Mathf.Min(lb, -P.y1);
            }
        channels = list.ToArray();
        if (channels.Length == 0) return;
        bandLo = Mathf.Min(bandLo, lo);
        skyHi = Mathf.Max(skyHi, hi);
        lbAll = Mathf.Min(lbAll, lb);
    }

    const float kChannelTol = 0.2f;      // m: how far a simplified carve segment may stray from the baked path
    const float kChannelMaxSeg = 16f;    // m: the longest carve segment
    const float kChannelBandMax = 14f;   // m: the bank band never reaches further than this (bounds the corridor)

    // Douglas-Peucker on the bed polyline (with the half width and depth as extra coordinates).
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
                if (worst <= kChannelTol) at = (a + b) / 2;   // only too long: split in the middle
                mark[at] = true;
                stack.Push((a, at)); stack.Push((at, b));
            }
        }
        for (int i = 0; i < n; i++) if (mark[i]) keep.Add(i);
        return keep;
    }

    static Prim MakeChannel(Vector3 a, Vector3 b, float hwA, float hwB, float dA, float dB)
    {
        hwA = Mathf.Max(0.25f, hwA); hwB = Mathf.Max(0.25f, hwB);
        dA = Mathf.Max(0f, dA); dB = Mathf.Max(0f, dB);
        float hwMin = Mathf.Min(hwA, hwB), dMax = Mathf.Max(dA, dB);
        float bank = kChannelBankRise;
        // steepest slope of the cut surface: the smootherstep bank (<= 15/8 depth / half width), the band's rise
        // (2 bank / (band half width)), plus the bed's fall along the segment
        Vector2 run = new Vector2(b.x - a.x, b.z - a.z);
        float bedSlope = run.sqrMagnitude > 1e-8f ? Mathf.Abs(b.y - a.y) / run.magnitude : 0f;
        float g = Mathf.Max(1.875f * dMax / (kChannelProfile * hwMin), bank) + bedSlope;
        return new Prim
        {
            kind = kChannel, a = a, b = b, up = Vector3.up, e1 = Vector3.right, e2 = Vector3.forward,
            radii = new Vector3(hwA, dMax, hwB), lake = new Vector3(dA, bank, dB),
            y1 = kChannelTop, s0 = 1f / Mathf.Sqrt(1f + g * g), floorY = kChannelProfile, len = kChannelProfile + Mathf.Min(kChannelBand, kChannelBandMax / Mathf.Max(hwA, hwB)),
        };
    }

    // The cut of channel P at q: <= 0 inside the channel's air (above the cut surface, below the column top).
    static float EvalChannel(in Prim P, Vector3 q)
    {
        Vector3 ab = P.b - P.a, d = q - P.a;
        Vector3 abH = ab - P.up * Vector3.Dot(ab, P.up), dH = d - P.up * Vector3.Dot(d, P.up);
        float l2 = Vector3.Dot(abH, abH);
        float t = l2 > 1e-12f ? Mathf.Clamp01(Vector3.Dot(dH, abH) / l2) : 0f;
        Vector3 lat = d - ab * t;
        float y = Vector3.Dot(lat, P.up);
        Vector3 latH = lat - P.up * y;
        float r = latH.magnitude;
        float hw = P.radii.x + (P.radii.z - P.radii.x) * t;
        float dep = P.lake.x + (P.lake.z - P.lake.x) * t;
        float rho = r / hw;
        float u = Mathf.Clamp01(rho / P.floorY);
        float cut = dep * (u * u * u * (u * (u * 6f - 15f) + 10f)) + P.lake.y * Mathf.Max(0f, r - P.floorY * hw);
        // the open column rides on the cut surface (y1 above it, not above the bed): where a steep gully side rises
        // over the bank, it is cut back along the bank instead of being left as a ledge-and-wall at a fixed height
        float v = Mathf.Max(cut - y, y - (cut + P.y1)) * P.s0;
        return Mathf.Max(v, r - hw * P.len);
    }

    // The channels whose air can reach a point with neighbourhood key `key` (flat: a column).
    void AddRiverChannels(Vector3Int key, List<Prim> into)
    {
        if (channels.Length == 0) return;
        if (!_channelCells.TryGetValue(ChannelCellKey(key.x, key.z), out var cell)) return;
        foreach (int i in cell) into.Add(channels[i]);
    }

    internal int ChannelCount => channels.Length;

    // ---- lake basins (Task 4c) ----

    // An explicit basin, resolved: its primitive (world space) and how far
    // its air can reach below airCap (for the per-key lists).
    struct ExplicitBasin
    {
        public int index;           // into CaveSettings.lakeBasins
        public Prim prim;
        public float reachH;        // horizontal reach from the rim centre's axis
        public Vector3 shellCentre; // planet: rim centre projected to shellAlt
        public float reach3;        // planet: reach of that projection
    }

    ExplicitBasin[] explicitBasins = new ExplicitBasin[0];
    LakeBasinDesc[] basinDescs = new LakeBasinDesc[0];   // a copy, for Matches
    float basinWarp;                                     // share of the warp a basin outline gets
    bool basinNoise;                                     // some basin has bed noise
    // hashed placement: active only when the settings, the ground and its bounds allow it
    float pLakeBasin;
    Vector2 basinRadius, basinDepth;
    float basinFlat, basinNoiseAmp, groundLo, groundHi;
    bool haveGroundBounds;
    int groundVersion;   // TerrainTuning.Version when the rims were resolved
    // the raw settings, for Matches
    float pLakeBasinSetting, basinFlatSetting, basinNoiseSetting, basinWarpSetting;
    Vector2 basinRadiusSetting, basinDepthSetting;

    // Natural basins (Task 5c): the outline is the yawed ellipse with lobes
    // round the rim (rho = |u| / L(theta), L = 1 + a2 cos(2 theta + p2) +
    // a3 cos(3 theta + p3) + 0.03 cos(5 theta + p2 + p3), by hash), the bank is
    // gone, and outside the rim a shore surface rises Hs t^2 over a band of
    // kShoreBand x the radius (t = 0 .. 1), Hs from the ground on the band's
    // edge (so the cut meets the ground inside the band: no step, no ring),
    // capped at a 40-degree shore. The bed noise stays inside the rim.
    const float kShoreBand = 0.8f, kLobeWiggle = 0.03f;

    // A basin primitive (world space) at its rim centre. b - a carries the
    // lobe phases and the shore height (both ends move together in Rel).
    Prim MakeBasin(Vector3 centre, float rx, float rz, float depth, float yaw, float flat, float noise, float top, uint lobes, float shore,
                   float tilt = 0f, int fallDeg = 0)
    {
        Vector3 up = frame.Up(centre);
        CaveSdf.Basis(up, out Vector3 t1, out Vector3 t2);
        float c = Mathf.Cos(yaw), sn = Mathf.Sin(yaw);
        float rmin = Mathf.Min(rx, rz), rmax = Mathf.Max(rx, rz);
        float a2 = Mathf.Lerp(0.15f, 0.25f, U01(Salt(lobes, 90u, seed))), a3 = Mathf.Lerp(0.05f, 0.1f, U01(Salt(lobes, 91u, seed)));
        float p2 = U01(Salt(lobes, 92u, seed)) * (2f * Mathf.PI), p3 = U01(Salt(lobes, 93u, seed)) * (2f * Mathf.PI);
        float amp = a2 + a3 + kLobeWiggle, lmin = 1f - amp, lmax = 1f + amp;
        float ld = 2f * a2 + 3f * a3 + 5f * kLobeWiggle;
        // |grad rho| <= k / rmin, k = (1 / Lmin) sqrt(1 + (L'max / Lmin)^2)
        float k = Mathf.Sqrt(1f + (ld / lmin) * (ld / lmin)) / lmin;
        float hs = Mathf.Min(Mathf.Max(0f, shore), 0.71f * kShoreBand * rmin);   // up to a 55-degree shore (review m1: no step at the band's edge)
        // steepest gradient of the cut surface: the bed (smootherstep' <=
        // 15/8 per unit t, dt/drho = 1 / (1 - rho0)) or the shore (2 Hs /
        // band per unit rho), times |grad rho|
        float g = Mathf.Max(depth * 1.875f / (1f - flat), 2f * hs / kShoreBand) * k / rmin
                  ;
        return new Prim
        {
            kind = kBasin, a = centre, b = centre + new Vector3(p2, p3, hs), up = up, e1 = t1 * c + t2 * sn, e2 = t2 * c - t1 * sn,
            radii = new Vector3(rx, depth, rz), y1 = top, floorY = flat, r = noise,
            s0 = 1f / Mathf.Sqrt(1f + g * g), n1 = rmin / k, n2 = rmax * lmax,
            len = 1f + kShoreBand, lake = new Vector3(tilt, a2, a3), count = fallDeg,
        };
    }

    // A basin whose shore height comes from the ground on its band's edge
    // (24 points round the lobed outline at rho = 1 + kShoreBand).
    Prim NaturalBasin(Vector3 centre, float rx, float rz, float depth, float yaw, float flat, float noise, float top, uint lobes, float rim)
    {
        var P = MakeBasin(centre, rx, rz, depth, yaw, flat, noise, top, lobes, 0f);
        float lo = haveGroundBounds ? groundLo - 4f : rim - 200f, hi = haveGroundBounds ? groundHi + 4f : rim + 200f;
        float gmax = rim;
        float fx = 0f, fz = 0f, gsum = 0f;
        int gn = 0;
        var gs = new float[24];
        for (int i = 0; i < 24; i++)
        {
            float th = i * (2f * Mathf.PI / 24f);
            float L = 1f + P.lake.y * Mathf.Cos(2f * th + (P.b.x - P.a.x)) + P.lake.z * Mathf.Cos(3f * th + (P.b.y - P.a.y))
                      + kLobeWiggle * Mathf.Cos(5f * th + (P.b.x - P.a.x) + (P.b.y - P.a.y));
            float rr = P.len * L;
            Vector3 q = P.a + P.e1 * (Mathf.Cos(th) * rr * rx) + P.e2 * (Mathf.Sin(th) * rr * rz);
            gs[i] = float.NaN;
            if (FindGround(q, lo, hi, 2f, out float g)) { gmax = Mathf.Max(gmax, g); gs[i] = g; gsum += g; gn++; }
        }
        // Review I3: the bed is deeper toward the terrain's low side (shallow
        // shelves uphill): the fall direction and slope from the same samples
        int fallDeg = 0;
        float tilt = 0f;
        if (gn >= 12)
        {
            float mean = gsum / gn;
            for (int i = 0; i < 24; i++)
            {
                if (float.IsNaN(gs[i])) continue;
                float th = i * (2f * Mathf.PI / 24f);
                fx += (gs[i] - mean) * Mathf.Cos(th);
                fz += (gs[i] - mean) * Mathf.Sin(th);
            }
            float rise = 2f * Mathf.Sqrt(fx * fx + fz * fz) / gn;             // ~ the ground's rise across the band's radius
            float slope = rise / (P.len * Mathf.Min(rx, rz));
            tilt = Mathf.Clamp(slope * 8f, 0f, 0.4f);
            fallDeg = ((int)Mathf.Round(Mathf.Atan2(-fz, -fx) * Mathf.Rad2Deg) + 360) % 360;   // downhill, in the basin's (e1, e2) frame
        }
        return MakeBasin(centre, rx, rz, depth, yaw, flat, noise, top, lobes, Mathf.Max(0.5f * depth, gmax - rim + 1f), tilt, fallDeg);
    }

    // Where a basin's air can be below airCap: within reachH of its axis
    // horizontally, and between rim - below and rim + above.
    void BasinReach(in Prim P, out float reachH, out float below, out float above)
    {
        float t = airCap + basinWarp * warpBound + P.r + 1f;
        reachH = P.len * P.n2 + t;
        below = P.radii.y + t / P.s0 + 1f;
        above = P.y1 + t / P.s0 + 1f;
    }

    // The open column's top over a rim: 40 m, or up to above the ground's
    // highest point when the ground has height bounds, so ground inside the
    // footprint is never undercut or left floating (review I2).
    float BasinTop(float rim) => haveGroundBounds ? Mathf.Max(kBasinTop, groundHi - rim + 4f) : kBasinTop;

    // The clearance a hashed basin's reach must stay inside: the 3x3x3
    // neighbourhood's, 1.15 cells flat (1.1 kept); on the planet the oblique
    // case leaves less (Task 4: a node outside the box can sit ~146 m away), 0.85 cells kept.
    float HashedClearance => (frame.planet ? 0.85f : 1.1f) * cellSize;

    void InitBasins(CaveSettings s)
    {
        basinWarpSetting = s.basinWarp;
        basinWarp = Mathf.Clamp01(s.basinWarp);
        pLakeBasinSetting = s.pLakeBasin;
        basinRadiusSetting = s.basinRadius; basinDepthSetting = s.basinDepth;
        basinFlatSetting = s.basinFlatFloor; basinNoiseSetting = s.basinFloorNoise;
        if (s.lakeBasins != null) basinDescs = s.lakeBasins.ToArray();
        if (ground == null) return;

        float bw = basinWarp * warpBound;
        float lbBasin = 0f;
        float lo = float.MaxValue, hi = float.MinValue;
        bool haveBounds = haveGroundBounds = ground.TryGetSurfaceAltitudes(out groundLo, out groundHi);
        groundVersion = TerrainTuning.Version;

        var list = new List<ExplicitBasin>();
        for (int i = 0; i < basinDescs.Length; i++)
        {
            var d = basinDescs[i];
            if (d.radii.x < 0.5f || d.radii.y < 0.5f || d.depth < 0.05f) continue;
            float sLo = haveBounds ? groundLo - 4f : -2000f, sHi = haveBounds ? groundHi + 4f : 2000f;
            if (!FindGround(d.position, sLo, sHi, sHi - sLo > 1000f ? 4f : 1f, out float rim)) continue;
            var P = NaturalBasin(frame.AtAltitude(d.position, rim), d.radii.x, d.radii.y, d.depth,
                                 d.yaw * Mathf.Deg2Rad, Mathf.Clamp(d.flatFloor, 0f, 0.9f), Mathf.Max(0f, d.floorNoise), BasinTop(rim),
                                 TerrainNoise.Hash((uint)i, 0x5BA51Eu, seed), rim);
            BasinReach(P, out float reachH, out float below, out float above);
            var e = new ExplicitBasin { index = i, prim = P, reachH = reachH };
            if (frame.planet)
            {
                // a point within reach is within reachH + max(below, above)
                // of the rim centre; the shell projection is Lipschitz with
                // (R + shellAlt) / (R + lowest altitude)
                e.shellCentre = frame.AtAltitude(P.a, shellAlt);
                float lip = Mathf.Max(1f, (frame.radius + shellAlt) / Mathf.Max(1f, frame.radius + rim - below));
                e.reach3 = lip * (reachH + Mathf.Max(below, above)) + 1f;
            }
            list.Add(e);
            lo = Mathf.Min(lo, rim - below - 1f);
            hi = Mathf.Max(hi, rim + above + 1f);
            lbBasin = Mathf.Min(lbBasin, -(P.y1 + P.radii.y) - P.r);
            if (P.r > 0f) basinNoise = true;
        }
        explicitBasins = list.ToArray();

        // Hashed basins: one per lattice cell at most, owned like a node's
        // primitives (3x3x3 neighbourhood), so the reach must stay inside the
        // neighbourhood's clearance: 1.15 cells in the flat world (1.1 kept);
        // on the planet the oblique case leaves less (~146 m, Task 4), 0.85
        // cells is kept.
        if (s.pLakeBasin > 0f && haveBounds)
        {
            basinFlat = Mathf.Clamp(s.basinFlatFloor, 0f, 0.9f);
            basinNoiseAmp = Mathf.Max(0f, s.basinFloorNoise);
            float d0 = Mathf.Max(0.1f, s.basinDepth.x);
            basinDepth = new Vector2(d0, Mathf.Max(d0, s.basinDepth.y));
            // A first clamp: reach = r (1 + shore band) (1 + lobes) + t <=
            // the clearance (lobes at most 0.38). TryHashedBasin checks each
            // basin's real reach and shrinks or rejects it (review I1).
            float rCap = (HashedClearance - (airCap + bw + basinNoiseAmp + 2f)) / ((1f + kShoreBand) * 1.38f);
            float r0 = Mathf.Max(1f, s.basinRadius.x), r1 = Mathf.Max(r0, s.basinRadius.y);
            basinRadius = new Vector2(Mathf.Min(r0, rCap), Mathf.Min(r1, rCap));
            if (rCap >= 1f)
            {
                pLakeBasin = s.pLakeBasin;
                // the worst vertical reach: the deepest bowl on the smallest radius
                // (a rim sits in [groundLo - 4, groundHi + 4]; its column top
                // is at most BasinTop(groundLo - 4) above it)
                var worst = MakeBasin(Vector3.zero, basinRadius.x, basinRadius.x, basinDepth.y, 0f, basinFlat, basinNoiseAmp,
                                      BasinTop(groundLo - 4f), 0u, 0f);
                BasinReach(worst, out _, out float below, out float above);
                lo = Mathf.Min(lo, groundLo - 4f - below - 1f);
                hi = Mathf.Max(hi, groundHi + 4f + above + 1f);
                lbBasin = Mathf.Min(lbBasin, -(worst.y1 + basinDepth.y) - basinNoiseAmp);
                if (basinNoiseAmp > 0f) basinNoise = true;
            }
        }

        if (lo <= hi)
        {
            bandLo = Mathf.Min(bandLo, lo);
            skyHi = Mathf.Max(skyHi, hi);
            lbAll = Mathf.Min(lbAll, lbBasin);
        }
    }

    // The topmost uncarved surface on p's up axis between altitudes lo and
    // hi: the first air -> solid crossing stepping down, bisected (24 steps).
    bool FindGround(Vector3 p, float lo, float hi, float step, out float alt)
    {
        alt = 0f;
        float a = hi;
        if (ground.SampleUncarved(frame.AtAltitude(p, a), 0f) > 0f) return false;   // solid at the top: no open surface
        while (a > lo)
        {
            float b = Mathf.Max(lo, a - step);
            if (ground.SampleUncarved(frame.AtAltitude(p, b), 0f) > 0f)
            {
                float solid = b, air = a;
                for (int i = 0; i < 24; i++)
                {
                    float m = 0.5f * (solid + air);
                    if (ground.SampleUncarved(frame.AtAltitude(p, m), 0f) > 0f) solid = m; else air = m;
                }
                alt = 0.5f * (solid + air);
                return true;
            }
            a = b;
        }
        return false;
    }

    // Hashed basin of a node's cell, resolved once per cell and cached: only
    // where the ground on the rim ellipse stays within half the depth of the
    // centre's height, so the bowl holds at least half its depth of water.
    // A basin whose reach would leave the 3x3x3 clearance is shrunk or
    // rejected (it would be cut off where the neighbourhood key changes).
    readonly Dictionary<Vector3Int, (bool ok, Prim prim)> _hashedBasins = new Dictionary<Vector3Int, (bool, Prim)>();

    bool TryHashedBasin(in CaveNode n, out Prim P)
    {
        P = default;
        if (pLakeBasin <= 0f || n.skylight) return false;
        uint h = n.hash;
        if (U01(Salt(h, 60u, seed)) >= pLakeBasin) return false;
        lock (_hashedBasins)
        {
            if (_hashedBasins.TryGetValue(n.cell, out var hit)) { P = hit.prim; return hit.ok; }
        }
        bool ok = false;
        float rx = Mathf.Lerp(basinRadius.x, basinRadius.y, U01(Salt(h, 61u, seed)));
        float rz = Mathf.Lerp(basinRadius.x, basinRadius.y, U01(Salt(h, 62u, seed)));
        float depth = Mathf.Lerp(basinDepth.x, basinDepth.y, U01(Salt(h, 63u, seed)));
        float yaw = U01(Salt(h, 64u, seed)) * (2f * Mathf.PI);
        if (FindGround(n.pos, groundLo - 4f, groundHi + 4f, 2f, out float rim))
        {
            Vector3 c = frame.AtAltitude(n.pos, rim);
            uint lobes = Salt(h, 65u, seed);
            P = NaturalBasin(c, rx, rz, depth, yaw, basinFlat, basinNoiseAmp, BasinTop(rim), lobes, rim);
            // The real reach (review I1): the bank's width scales with
            // rmax / rmin, so shrink the long axis until the reach fits the
            // neighbourhood clearance, or reject the basin.
            BasinReach(P, out float reachH, out _, out _);
            float clear = HashedClearance;
            if (reachH > clear)
            {
                float t = reachH - P.len * P.n2;                 // airCap + warp + noise + 1
                float lm = P.n2 / Mathf.Max(rx, rz);             // the lobes' largest radius factor
                float rLong = Mathf.Max((clear - t) / (P.len * lm), Mathf.Min(rx, rz));
                if (rx >= rz) rx = Mathf.Min(rx, rLong); else rz = Mathf.Min(rz, rLong);
                P = NaturalBasin(c, rx, rz, depth, yaw, basinFlat, basinNoiseAmp, BasinTop(rim), lobes, rim);
                BasinReach(P, out reachH, out _, out _);
            }
            ok = reachH <= clear;
            for (int i = 0; i < 8 && ok; i++)
            {
                float ang = i * (Mathf.PI / 4f);
                Vector3 q = P.a + P.e1 * (Mathf.Cos(ang) * rx) + P.e2 * (Mathf.Sin(ang) * rz);
                ok = FindGround(q, groundLo - 4f, groundHi + 4f, 2f, out float g) && Mathf.Abs(g - rim) <= 0.5f * depth;
            }
        }
        lock (_hashedBasins)
        {
            if (_hashedBasins.Count > 65536) _hashedBasins.Clear();
            _hashedBasins[n.cell] = (ok, P);
        }
        return ok;
    }

    // Test hook (review I1): a node's hashed basin, if it has one, with its
    // horizontal reach and the neighbourhood clearance it must stay inside.
    internal bool HashedBasinReach(in CaveNode n, out float reachH, out float clearance)
    {
        clearance = HashedClearance;
        reachH = 0f;
        if (!TryHashedBasin(n, out var P)) return false;
        BasinReach(P, out reachH, out _, out _);
        return true;
    }

    // Explicit basins whose air can reach a point with neighbourhood key `key`.
    // ---- great caverns (Task 7C) ----
    //
    // Too big for the 3x3x3 key neighbourhood of cellSize cells (120-300 m
    // across), so they live on their own grid: one chance (pGreatCavern) per
    // region of R x R cells (flat worlds only), from a hash of the region
    // alone, so any key can find the ones near it with no search. The centre
    // keeps 1.1 x its plan radius + 50 m from the region's edges, so a node
    // only checks its own region (NearGreatCavern) and two great caverns never
    // meet. Every key whose column comes within the prim's reach (its bound
    // 1.1 x the largest radius, + the warp, the wall detail and airCap: where
    // its LowerBound can drop under airCap) carries it in its list, like the
    // explicit lake basins (the GPU atlas just sees one more primitive). The
    // floor is the second level's altitude - 2 m, so nodes there open onto it
    // and higher ones become balconies. n2 = 1: it never hosts the SDF
    // speleothems (tunnels cut its floor and ceiling freely; its dripstones
    // are instanced meshes, Task 7D).
    const float kGreatMargin = 50f;
    float pGreat, greatRMax, greatRegionSize;
    float pCavernic, cavS, cavTopU, cavEdge;   // Cavernic halls under fault rifts
    int greatRegion;
    Vector2 greatW, greatH, greatLakeF, greatLakeD;

    void InitGreat(CaveSettings s)
    {
        pGreat = frame.planet ? 0f : Mathf.Clamp01(s.pGreatCavern);
        greatRegion = Mathf.Clamp(s.greatCavernRegion, 3, 8);
        greatRegionSize = greatRegion * cellSize;
        greatW = new Vector2(Mathf.Max(20f, s.greatCavernWidth.x), Mathf.Max(20f, s.greatCavernWidth.y));
        greatH = new Vector2(Mathf.Max(8f, s.greatCavernHeight.x), Mathf.Max(8f, s.greatCavernHeight.y));
        greatLakeF = new Vector2(Mathf.Clamp(s.greatLakeFraction.x, 0f, 0.8f), Mathf.Clamp(s.greatLakeFraction.y, 0f, 0.8f));
        greatLakeD = new Vector2(Mathf.Max(0f, s.greatLakeDepth.x), Mathf.Max(0f, s.greatLakeDepth.y));
        // the plan radius must leave the margin inside the region
        float rMax = 0.5f * greatRegionSize / kCavernShapeBound - kGreatMargin - 1f;
        greatW.y = Mathf.Min(greatW.y, 2f * rMax);
        greatW.x = Mathf.Min(greatW.x, greatW.y);
        greatRMax = pGreat > 0f ? 0.5f * greatW.y : 0f;
        pCavernic = Mathf.Clamp01(s.pCavernic);
        cavS = Mathf.Clamp(s.cavernicScale, 10f, 60f);
        cavTopU = Mathf.Clamp(s.cavernicTop, 1.5f, 4f);
        cavEdge = Mathf.Clamp(s.cavernicEdge, 15f, 80f);
        greatSettings = new[] { s.pGreatCavern, s.greatCavernRegion, s.greatCavernWidth.x, s.greatCavernWidth.y, s.greatCavernHeight.x,
                                s.greatCavernHeight.y, s.greatLakeFraction.x, s.greatLakeFraction.y, s.greatLakeDepth.x, s.greatLakeDepth.y,
                                s.pCavernic, s.cavernicScale, s.cavernicTop, s.cavernicEdge };
    }

    float[] greatSettings;

    bool GreatSettingsMatch(CaveSettings s)
    {
        var t = greatSettings;
        return t[0] == s.pGreatCavern && t[1] == s.greatCavernRegion && t[2] == s.greatCavernWidth.x && t[3] == s.greatCavernWidth.y
            && t[4] == s.greatCavernHeight.x && t[5] == s.greatCavernHeight.y && t[6] == s.greatLakeFraction.x && t[7] == s.greatLakeFraction.y
            && t[8] == s.greatLakeDepth.x && t[9] == s.greatLakeDepth.y
            && t[10] == s.pCavernic && t[11] == s.cavernicScale && t[12] == s.cavernicTop && t[13] == s.cavernicEdge;
    }

    Vector2Int GreatRegionOf(Vector3 p)
        => new Vector2Int(Mathf.FloorToInt(p.x / greatRegionSize), Mathf.FloorToInt(p.z / greatRegionSize));

    // The great cavern of a region, if it has one (a pure hash: no cache, no search).
    public bool TryGreatCavern(Vector2Int region, out GreatCavern g) => TryGreatCavern(region, out g, out _);

    bool TryGreatCavern(Vector2Int region, out GreatCavern g, out Prim prim)
    {
        g = default;
        prim = default;
        if (pGreat <= 0f) return false;
        uint h = H(unchecked((uint)region.x), 0x6A09E667u, unchecked((uint)region.y), seed ^ 0x3C6EF372u);
        if (U01(Salt(h, 1u, seed)) >= pGreat) return false;
        // feedback C7: three styles. 65 %: a low hall (16-28 m: the user's favourite); 25 %: a fault rift - long,
        // narrow and very high (55-90 m), its walls leaning along a fault plane (a shear of the narrow axis by the
        // height); 10 %: the old classic (greatCavernHeight).
        float st = U01(Salt(h, 11u, seed));
        int style = st < 0.6f ? 0 : st < 0.84f ? 1 : st < 0.92f ? 2 : 3;
        if (style == 3) return TerraceCavern(region, h, out g, out prim);   // feedback C9: 8 %
        if (style == 1) return RiftCavern(region, h, out g, out prim);      // round 4: 24 %
        float rx = 0.5f * Mathf.Lerp(greatW.x, greatW.y, U01(Salt(h, 2u, seed)));
        float rz = rx * Mathf.Lerp(0.55f, 0.9f, U01(Salt(h, 3u, seed)));
        float hgt = style == 0 ? Mathf.Lerp(16f, 28f, U01(Salt(h, 4u, seed))) : style == 1 ? Mathf.Lerp(55f, 90f, U01(Salt(h, 4u, seed)))
                  : Mathf.Lerp(greatH.x, greatH.y, U01(Salt(h, 4u, seed)));
        if (U01(Salt(h, 5u, seed)) < 0.5f) { float t = rx; rx = rz; rz = t; }   // long axis along x or z
        // floor - ceiling = H: floor at -0.55 ry, slab ceiling at +0.75 ry
        float ry = hgt / 1.3f;
        float m = kCavernShapeBound * Mathf.Max(rx, rz) + kGreatMargin;
        float span = Mathf.Max(0f, greatRegionSize - 2f * m);
        float cx = (region.x * greatRegionSize) + m + span * U01(Salt(h, 6u, seed));
        float cz = (region.y * greatRegionSize) + m + span * U01(Salt(h, 7u, seed));
        float floorAlt = levels[Mathf.Min(1, levels.Length - 1)] - 2f;
        var c = new Vector3(cx, floorAlt + 0.55f * ry, cz);
        prim = new Prim
        {
            kind = kCavern, a = c, b = c + new Vector3(0.75f * ry, 0f, 0f), up = Vector3.up, e1 = Vector3.right, e2 = Vector3.forward,
            radii = new Vector3(rx, ry, rz), floorY = -0.55f * ry, n1 = Mathf.Floor(U01(Salt(h, 8u, seed)) * 997f),
            n2 = 1f,
        };
        g.style = style;
        g.region = region;
        g.centre = c;
        g.radii = prim.radii;
        g.floorAlt = floorAlt;
        g.ceilingAlt = floorAlt + hgt;
        g.lakeLevel = floorAlt - 0.4f;
        float lf = Mathf.Lerp(greatLakeF.x, greatLakeF.y, U01(Salt(h, 9u, seed)));
        float depth = Mathf.Lerp(greatLakeD.x, greatLakeD.y, U01(Salt(h, 10u, seed)));
        if (lf > 0f && depth > 0f)
        {
            // the cavern lake bowl (EvalCavern): centred 0.375 x its vertical
            // radius above the floor; its plan radius where it cuts the water
            prim.lake = new Vector3(lf * 1.08f * rx, 1.6f * depth, lf * 1.08f * rz);
            float dy = (g.lakeLevel - floorAlt) - 0.375f * prim.lake.y;
            float k = Mathf.Sqrt(Mathf.Max(0f, 1f - dy * dy / (prim.lake.y * prim.lake.y)));
            g.lakeRadii = new Vector2(prim.lake.x * k, prim.lake.z * k);
            // feedback C8: 35 % of the lake halls get a fall from a passage high on the wall; the lake moves over
            // so its water reaches the wall under the mouth (0.97 of the radius there; the mouth is at 0.9)
            if (U01(Salt(h, 14u, seed)) < 0.35f)
            {
                float ang = U01(Salt(h, 15u, seed)) * (2f * Mathf.PI);
                float ex = Mathf.Cos(ang), ez = Mathf.Sin(ang);
                float rdir = 1f / Mathf.Sqrt((ex / rx) * (ex / rx) + (ez / rz) * (ez / rz));
                float sr = 1f / Mathf.Sqrt((ex / g.lakeRadii.x) * (ex / g.lakeRadii.x) + (ez / g.lakeRadii.y) * (ez / g.lakeRadii.y));
                float d = Mathf.Max(0f, 0.97f * rdir - sr);
                prim.s0 = ex * d;
                prim.len = ez * d;
                g.hasFall = true;
                g.fallDir = new Vector3(ex, 0f, ez);
            }
        }
        g.lakeCentre = c + new Vector3(prim.s0, 0f, prim.len);
        g.hallCentre = c;
        g.hallRadii = prim.radii;
        return true;
    }

    // ---- fault rifts (feedback C7; reworked in round 4) ----
    //
    // A tall narrow crack along a fault: one wall vertical, the other leaning over toward it until the two meet at
    // the top (an inverted V, no roof); its ends close in toward the top too. There is no floor: a walkable ledge
    // (added rock, kSolid, 4 m thick, 3 m into the vertical wall and the ends) runs along the vertical wall at floor
    // level, and below it the crack goes on down 30-45 m to a bottom you cannot see from the ledge. The cavern prim
    // (n2 = 2) is that wedge, evaluated as the intersection of its half-spaces (EvalRift); the ledge rides in its
    // entry list (GreatEntries).
    // Round 4b: tall again (70-105 m from the ledge to where the walls meet) and a real abyss (100-170 m under
    // the ledge, narrowing to ~6 m). The leaning wall leans gently over the lower 70 % (still 70 % as wide there) and
    // closes over the top 30 %; below the ledge it closes in toward the vertical wall; the ends close in above
    // (0.25) and below (0.35). The cave band reaches down past the deepest chasm (InitCarve: kRiftChasmMax).
    const float kRiftEndLean = 0.25f, kRiftEndLeanDown = 0.35f, kRiftChasmMax = 170f;

    struct RiftGeom { public float rx, w, H, D, side, ledgeW; public Vector3 c; public float yL, bound; }

    RiftGeom RiftShape(uint h, Vector2Int region)
    {
        var t = new RiftGeom();
        t.rx = 0.5f * greatW.y * Mathf.Lerp(0.7f, 1f, U01(Salt(h, 2u, seed)));
        t.w = 0.5f * Mathf.Lerp(12f, 18f, U01(Salt(h, 3u, seed)));
        t.H = Mathf.Lerp(70f, 105f, U01(Salt(h, 4u, seed)));
        t.D = Mathf.Lerp(100f, kRiftChasmMax, U01(Salt(h, 13u, seed)));
        t.side = U01(Salt(h, 12u, seed)) < 0.5f ? -1f : 1f;   // the vertical wall at z = -side w
        t.ledgeW = Mathf.Min(Mathf.Lerp(4f, 6f, U01(Salt(h, 5u, seed))), 2f * t.w - 5f);
        float m = kCavernShapeBound * t.rx + kGreatMargin;
        float span = Mathf.Max(0f, greatRegionSize - 2f * m);
        float cx = (region.x * greatRegionSize) + m + span * U01(Salt(h, 6u, seed));
        float cz = (region.y * greatRegionSize) + m + span * U01(Salt(h, 7u, seed));
        t.yL = levels[Mathf.Min(1, levels.Length - 1)] - 2f;
        t.c = new Vector3(cx, t.yL + 0.5f * (t.H - t.D), cz);   // the wedge's mid-height
        // the bound sphere about c: the farthest corner of the wedge's hull (the ends' extents at top, ledge, bottom)
        float hy = 0.5f * (t.H + t.D), b = 0f;
        float[] xs = { t.rx - kRiftEndLean * t.H, t.rx, Mathf.Max(0f, t.rx - kRiftEndLeanDown * t.D) };
        float[] ys = { hy, 0.5f * (t.D - t.H), -hy };
        for (int k = 0; k < 3; k++) b = Mathf.Max(b, Mathf.Sqrt(xs[k] * xs[k] + ys[k] * ys[k] + t.w * t.w));
        t.bound = b + 1f;
        return t;
    }

    bool RiftCavern(Vector2Int region, uint h, out GreatCavern g, out Prim prim)
    {
        var t = RiftShape(h, region);
        float ry = 0.5f * (t.H + t.D);
        prim = new Prim
        {
            kind = kCavern, a = t.c, up = Vector3.up, e1 = Vector3.right, e2 = Vector3.forward,
            b = t.c + new Vector3(t.yL - t.c.y, t.H, t.D),   // (b - a): (the ledge level, local; the lean's height; the chasm's depth)
            // radii.y: the bound sphere's radius / 1.1 (the bounds use 1.1 x the largest radius)
            radii = new Vector3(t.rx, t.bound / kCavernShapeBound, t.w), floorY = -ry, n1 = Mathf.Floor(U01(Salt(h, 8u, seed)) * 997f),
            n2 = 2f, r = t.side,
        };
        g = default;
        g.style = 1;
        g.shear = t.side * 2f * t.w / t.H;
        g.region = region;
        g.centre = t.c;
        g.radii = prim.radii;
        g.floorAlt = t.yL;
        g.ceilingAlt = t.yL + t.H;
        g.chasmDepth = t.D;
        g.lakeLevel = t.yL - 0.4f;
        g.lakeCentre = t.c;
        g.hallCentre = t.c;
        g.hallRadii = prim.radii;
        g.ledge = new Vector3(t.c.x, t.yL, t.c.z - t.side * (t.w - 0.5f * t.ledgeW));
        if (CavernicPrim(region, out var hall))
        {
            g.cavernic = true;
            g.cavernicOrigin = hall.a;
            g.cavernicHalf = hall.radii;
            g.cavernicScale = hall.lake.x;
            g.cavernicEdge = hall.lake.y;
        }
        return true;
    }

    // ---- Cavernic halls (Leon Denise's "Cavernic", CavernicMath) ----
    //
    // Under a fault rift (pCavernic of them): its water lies kCavernicDrop (3 m) under the bottom of the abyss,
    // whose 6 m slot runs over the field's lane (his camera path, x = 0, open at y = 0 all along): the fall from the
    // ledge ends just over the water (or on his rock a few metres over it, where his field is solid there). The hall runs along the rift (his z along world x),
    // fills the rift's region (an edge of cavernicEdge inside it) and reaches cavernicTop units up, capped 10 m
    // + its edge under the ledge. Prim: a = the water point on the lane (centre along x), radii = (hx, top, hz),
    // lake = (metres per unit, edge, 0), r = the phase along his z. Joined as open air, unwarped (as a basin).
    const float kCavernicDrop = 3f;
    bool CavernicPrim(Vector2Int region, out Prim P)
    {
        P = default;
        if (pGreat <= 0f || pCavernic <= 0f) return false;
        uint h = TerraceHash(region);
        if (U01(Salt(h, 1u, seed)) >= pGreat) return false;
        float st = U01(Salt(h, 11u, seed));
        if (st < 0.6f || st >= 0.84f) return false;   // rifts only (TryGreatCavern's style 1)
        if (U01(Salt(h, 15u, seed)) >= pCavernic) return false;
        var t = RiftShape(h, region);
        float S = cavS, W = cavEdge;
        float yw = t.yL - t.D - kCavernicDrop;
        float zl = t.c.z - t.side * (t.w - 3f);   // the middle of the abyss's 6 m bottom (EvalRift)
        float x0 = region.x * greatRegionSize, z0 = region.y * greatRegionSize;
        float hx = Mathf.Clamp(Mathf.Min(t.c.x - x0, x0 + greatRegionSize - t.c.x) - W - 5f, 40f, 320f);
        float hz = Mathf.Clamp(Mathf.Min(zl - z0, z0 + greatRegionSize - zl) - W - 5f, 40f, 320f);
        float top = Mathf.Max(S, Mathf.Min(cavTopU * S, t.yL - 10f - W - yw));
        var a = new Vector3(t.c.x, yw, zl);
        P = new Prim
        {
            kind = kCavernic, a = a, b = a, up = Vector3.up, e1 = Vector3.right, e2 = Vector3.forward,
            radii = new Vector3(hx, top, hz), lake = new Vector3(S, W, 0f), r = 12.566371f * U01(Salt(h, 16u, seed)),
        };
        return true;
    }

    static float EvalCavernic(in Prim P, Vector3 q, float fw)
    {
        Vector3 d = q - P.a;
        return CavernicMath.HallAir(Vector3.Dot(d, P.e1), Vector3.Dot(d, P.up), Vector3.Dot(d, P.e2), fw,
                                    P.lake.x, P.radii.x, P.radii.y, P.radii.z, P.lake.y, P.r);
    }

    static float CavernicOuter(in Prim P, Vector3 p)
    {
        Vector3 d = p - P.a;
        return CavernicMath.Outer(Vector3.Dot(d, P.e1), Vector3.Dot(d, P.up), Vector3.Dot(d, P.e2), P.lake.x, P.radii.x, P.radii.y, P.radii.z, P.lake.y);
    }

    // Where to start the hall's lake: one seed per patch of water (connected on a 3 m grid at 1 m under the
    // surface), largest first. The level is g.cavernicOrigin.y.
    public void CavernicLakeSeeds(in GreatCavern g, List<Vector3> into)
    {
        if (!g.cavernic || !CavernicPrim(g.region, out var P)) return;
        const float step = 3f;
        int nx = Mathf.CeilToInt(2f * P.radii.x / step), nz = Mathf.CeilToInt(2f * P.radii.z / step);
        var air = new bool[nx * nz];
        for (int iz = 0; iz < nz; iz++)
            for (int ix = 0; ix < nx; ix++)
            {
                var q = P.a + new Vector3(-P.radii.x + (ix + 0.5f) * step, -1f, -P.radii.z + (iz + 0.5f) * step);
                air[ix + iz * nx] = EvalCavernic(P, q, 1f) < -0.3f;
            }
        var seen = new bool[nx * nz];
        var stack = new Stack<int>();
        var found = new List<(int n, Vector3 seed)>();
        for (int i0 = 0; i0 < air.Length; i0++)
        {
            if (!air[i0] || seen[i0]) continue;
            int count = 0, best = i0;
            float sx = 0f, sz = 0f;
            var cells = new List<int>();
            stack.Push(i0);
            seen[i0] = true;
            while (stack.Count > 0)
            {
                int c = stack.Pop();
                cells.Add(c);
                count++;
                sx += c % nx; sz += c / nx;
                int cx = c % nx, cz = c / nx;
                for (int k = 0; k < 4; k++)
                {
                    int ax = cx + (k == 0 ? 1 : k == 1 ? -1 : 0), az = cz + (k == 2 ? 1 : k == 3 ? -1 : 0);
                    if (ax < 0 || az < 0 || ax >= nx || az >= nz) continue;
                    int j = ax + az * nx;
                    if (air[j] && !seen[j]) { seen[j] = true; stack.Push(j); }
                }
            }
            if (count < 12) continue;   // a pocket under 100 m2
            sx /= count; sz /= count;
            float bd = float.MaxValue;
            foreach (int c in cells)
            {
                float dx = c % nx - sx, dz = c / nx - sz, dd = dx * dx + dz * dz;
                if (dd < bd) { bd = dd; best = c; }
            }
            found.Add((count, P.a + new Vector3(-P.radii.x + (best % nx + 0.5f) * step, -1f, -P.radii.z + (best / nx + 0.5f) * step)));
        }
        found.Sort((u, v) => v.n.CompareTo(u.n));
        foreach (var f in found) into.Add(f.seed);
    }

    Prim RiftLedge(Vector2Int region)
    {
        var t = RiftShape(TerraceHash(region), region);
        float zc = t.c.z - t.side * t.w + t.side * 0.5f * (t.ledgeW - 3f);
        return SolidBox(new Vector3(t.c.x, t.yL - 2f, zc), Vector3.right, Vector3.forward, new Vector3(t.rx + 3f, 2f, 0.5f * (t.ledgeW + 3f)), 0.8f);
    }

    // The rift's wedge (local: x along it, y up, z across): the intersection of the vertical wall, the leaning wall
    // (vertical below the ledge level, leaning above it to meet the vertical one at the top), the ends (closing in
    // above the ledge level) and the bottom - a convex set, so the max of the planes is a distance bound.
    static Vector3 Local(in Prim P, Vector3 q)
    {
        Vector3 d = q - P.a;
        return new Vector3(Vector3.Dot(d, P.e1), Vector3.Dot(d, P.up), Vector3.Dot(d, P.e2));
    }

    static float EvalRift(in Prim P, Vector3 l)
    {
        Vector3 sl = P.b - P.a;
        float yL = sl.x, H = sl.y, D = sl.z, w = P.radii.z, rx = P.radii.x;
        float z = l.z * P.r;   // the vertical wall at z = -w
        float y = l.y - yL;
        float v = Mathf.Max(-(z + w), z - w);
        // the leaning wall: gently over the lower 70 % (to 0.4 w), then closing to the vertical wall at the top
        float k1 = 0.6f * w / (0.7f * H), k2 = 1.4f * w / (0.3f * H);
        v = Mathf.Max(v, (z - w + y * k1) / Mathf.Sqrt(1f + k1 * k1));
        v = Mathf.Max(v, (z - 0.4f * w + (y - 0.7f * H) * k2) / Mathf.Sqrt(1f + k2 * k2));
        // below the ledge: closing in toward the vertical wall, ~6 m wide at the bottom (2 m closed at coarse LODs)
        float kb = (2f * w - 6f) / D;
        v = Mathf.Max(v, (z - w - y * kb) / Mathf.Sqrt(1f + kb * kb));
        float ax = Mathf.Abs(l.x) - rx;
        v = Mathf.Max(v, Mathf.Max((ax + y * kRiftEndLean) / Mathf.Sqrt(1f + kRiftEndLean * kRiftEndLean),
                                   (ax - y * kRiftEndLeanDown) / Mathf.Sqrt(1f + kRiftEndLeanDown * kRiftEndLeanDown)));
        v = Mathf.Max(v, P.floorY - l.y);
        return Mathf.Max(v, l.magnitude - kCavernShapeBound * Mathf.Max(rx, Mathf.Max(P.radii.y, w)));
    }

    // ---- terrace caverns (feedback C9: Coves del Drach; reworked in round 4) ----
    //
    // A hall descending a continuous ~30-degree ramp (no rock steps): a straight run of wide tunnel segments (one
    // custom look: a 30 m wide, ~12 m high gallery, a flat sediment floor following the axis) from a flat landing
    // at the top down to a big lake hall. Only the WATER is stepped: rimstone dams (added rock, kSolid: a chevron of
    // three rounded boxes across the hall, embedded 3 m into the floor and 4 m into the walls) stand on the ramp
    // every 18 m; each holds a pool in the wedge between it and the rising ramp, its water 0.15 m under the crest,
    // and spills over the crest as a fall onto the ramp below, which carries it on to the next pool. The end hall's
    // lake is very deep (22-32 m, steep-sided) round an island: a broad rock massif from the lake bed to the
    // ceiling, with a lower second summit (added rock too, attached at both ends: no floater).
    // Round 5 (user look, C12): a walkable ~23-degree slope (24 m per 10.4 m drop) with no rock steps: a solid slab
    // under the floor keeps the wall detail from digging it out (it only adds bumps on it); small rimstone gours
    // (0.4-1.1 m crescents of flowstone) hold small pools along a meandering stream line, two per station.
    const float kTerraceSpacing = 24f, kTerraceDrop = 10.392305f, kRampR = 11f, kRampLanding = 14f;
    const float kDamHalfW = 16f;   // the hall's half width for the bounds (the gallery floor is ~13.5 m either side)

    struct TerraceGeom
    {
        public int n;            // ramp stations (dams: n - 1)
        public float dir;        // +1 / -1: downhill along world x
        public Vector3 endCentre;
        public Vector3 endRadii;
        public float floorEnd;   // the end hall's floor
        public Vector3 top;      // the ramp's top (floor, at the landing's downhill end)
        public float z;          // the hall's axis line (world z)
        public float lakeDepth;
        public uint h;           // the terrace's hash (its floor profile, round 6)
        public Vector2Int region;
    }

    TerraceGeom TerraceShape(uint h, Vector2Int region)
    {
        var t = new TerraceGeom { h = h, region = region };
        t.n = 6 + (int)(Salt(h, 20u, seed) % 3u);
        t.dir = U01(Salt(h, 21u, seed)) < 0.5f ? 1f : -1f;
        t.endRadii = new Vector3(Mathf.Lerp(45f, 60f, U01(Salt(h, 22u, seed))), Mathf.Lerp(28f, 34f, U01(Salt(h, 23u, seed))), Mathf.Lerp(35f, 45f, U01(Salt(h, 24u, seed))));
        float lowest = float.MaxValue;
        foreach (float lv in levels) lowest = Mathf.Min(lowest, lv);
        t.n = Mathf.Min(t.n, Mathf.Max(3, Mathf.FloorToInt((levels[0] - 20f - lowest) / kTerraceDrop)));
        t.floorEnd = lowest - 2f;
        t.lakeDepth = Mathf.Lerp(22f, 32f, U01(Salt(h, 25u, seed)));
        // the bound along x: from the landing's far end to the end hall's far edge
        float len = kRampLanding + t.n * kTerraceSpacing + 2f * t.endRadii.x;
        float bx = 0.5f * len, bz = Mathf.Max(t.endRadii.z, kDamHalfW);
        float m = kCavernShapeBound * Mathf.Max(bx, bz) + kGreatMargin;
        float span = Mathf.Max(0f, greatRegionSize - 2f * m);
        float cx = (region.x * greatRegionSize) + m + span * U01(Salt(h, 6u, seed));
        float cz = (region.y * greatRegionSize) + m + span * U01(Salt(h, 7u, seed));
        t.endCentre = new Vector3(cx + t.dir * (bx - t.endRadii.x), t.floorEnd + 0.55f * t.endRadii.y, cz);
        float rimX = t.endCentre.x - t.dir * t.endRadii.x;
        t.top = new Vector3(rimX - t.dir * t.n * kTerraceSpacing, t.floorEnd + t.n * kTerraceDrop, cz);
        t.z = cz;
        return t;
    }

    // Round 7 (user look: a natural path, not a tilted plane): the descent's floor is a height field - an along-
    // profile of irregular stretches (flatter ones where gour clusters sit, short steeper drops, small ledges
    // 0.15-0.38 m), plus, off a meandering walking path, shelves and rises on one side and hollows on the other,
    // a gentle undulation, and the stream's own shallow trough on its own line. Evaluated as rock (kFloorSeg prims,
    // one per stretch; CPU and GPU) under the gallery, whose own floor runs 3.5 m lower.
    struct Seg { public float a0, a1, y0, y1; public bool gour; }   // along-distances, profile heights (path line)

    readonly Dictionary<Vector2Int, Seg[]> _terraceProfile = new Dictionary<Vector2Int, Seg[]>();

    const float kDescentSlopeCap = 0.70f, kDescentToe = 10f;   // 35 degrees; the toe over which the cap tapers to 0.2 x

    internal int TerraceProfileForTest(Vector2Int region, List<(float a0, float a1, float y0, float y1, bool gour)> into, out float top, out float floorEnd, out int stations)
    {
        var t = TerraceShape(TerraceHash(region), region);
        top = t.top.y; floorEnd = t.floorEnd; stations = t.n;
        foreach (var sg in Profile(t)) into.Add((sg.a0, sg.a1, sg.y0, sg.y1, sg.gour));
        return t.n;
    }

    Seg[] Profile(in TerraceGeom t)
    {
        lock (_terraceProfile) if (_terraceProfile.TryGetValue(t.region, out var hit)) return hit;
        var segs = new List<Seg>();
        var slopes = new List<float>();
        var steps = new List<float>();
        float L = t.n * kTerraceSpacing, along = 0f;
        for (uint k = 0; along < L - 0.01f; k++)
        {
            uint hk = Salt(t.h, 200u + k, seed);
            bool gour = k > 0 && U01(Salt(hk, 1u, seed)) < 0.4f;
            float len = gour ? Mathf.Lerp(10f, 16f, U01(hk)) : Mathf.Lerp(4f, 10f, U01(hk));
            if (along + len > L - 4f) { len = L - along; gour = false; }
            float step = k > 0 && !gour && U01(Salt(hk, 2u, seed)) < 0.35f ? Mathf.Lerp(0.15f, 0.38f, U01(Salt(hk, 3u, seed))) : 0f;
            float sl = gour ? Mathf.Lerp(0.05f, 0.1f, U01(Salt(hk, 7u, seed))) : Mathf.Lerp(0.25f, 0.7f, U01(Salt(hk, 7u, seed)));
            segs.Add(new Seg { a0 = along, a1 = along + len, gour = gour });
            slopes.Add(sl); steps.Add(step);
            along += len;
        }
        // The drop is delivered by the ordinary stretches (gour slopes stay fixed): their scale sc is solved so that
        // sum(min(raw * sc, cap) * len) = the drop still needed, with cap = kDescentSlopeCap (35 degrees), tapering
        // to 0.2 x over the last 10 m so the walk rolls onto the hall floor. If even an unbounded sc cannot deliver
        // it, the lowest gour stretch is demoted to an ordinary one and the solve repeats: no cliff at the bottom.
        int nS = segs.Count;
        var hks = new uint[nS];
        for (int k = 0; k < nS; k++) hks[k] = Salt(t.h, 200u + (uint)k, seed);
        double CapOf(int k)
        {
            float d = Mathf.Clamp01((L - 0.5f * (segs[k].a0 + segs[k].a1)) / kDescentToe);
            return kDescentSlopeCap * (0.2f + 0.8f * d);
        }
        double Delivered(double sc)
        {
            double sum = 0.0;
            for (int k = 0; k < nS; k++)
                if (!segs[k].gour) sum += System.Math.Min(slopes[k] * sc, CapOf(k)) * (segs[k].a1 - segs[k].a0);
            return sum;
        }
        double need;
        while (true)
        {
            double fixedDrop = 0.0;
            for (int k = 0; k < nS; k++)
            {
                fixedDrop += steps[k];
                if (segs[k].gour) fixedDrop += (segs[k].a1 - segs[k].a0) * slopes[k];
            }
            need = t.n * kTerraceDrop - fixedDrop;
            if (Delivered(1e4) >= need) break;
            int low = -1;
            for (int k = nS - 1; k >= 0; k--) if (segs[k].gour) { low = k; break; }
            if (low < 0) break;
            var dg = segs[low]; dg.gour = false; segs[low] = dg;
            slopes[low] = 0.25f + 0.45f * U01(Salt(hks[low], 7u, seed));
        }
        double lo = 0.0, hi = 1e4;
        for (int it = 0; it < 60; it++) { double mid = 0.5 * (lo + hi); if (Delivered(mid) < need) lo = mid; else hi = mid; }
        float y = t.top.y;
        for (int k = 0; k < nS; k++)
        {
            var sg = segs[k];
            float sl = sg.gour ? slopes[k] : (float)System.Math.Min(slopes[k] * hi, CapOf(k));
            if (k == nS - 1) sl = (y - steps[k] - t.floorEnd) / (sg.a1 - sg.a0);   // lands on the hall floor (within rounding of the solve)
            sg.y0 = y - steps[k];
            sg.y1 = sg.y0 - sl * (sg.a1 - sg.a0);
            y = sg.y1;
            segs[k] = sg;
        }
        var arr = segs.ToArray();
        lock (_terraceProfile)
        {
            if (_terraceProfile.Count > 256) _terraceProfile.Clear();
            _terraceProfile[t.region] = arr;
        }
        return arr;
    }

    float Psi(in TerraceGeom t) => U01(Salt(t.h, 31u, seed)) * 6.2831853f;
    static float PathU(float psi, float a) => 6f * Mathf.Sin(0.07f * a + psi) + 2.5f * Mathf.Sin(0.19f * a + 1.7f * psi);
    static float StreamU(float psi, float a) => 7f * Mathf.Sin(0.05f * a + 2.3f * psi) + 1.5f * Mathf.Sin(0.23f * a + 0.7f * psi);

    // The floor's departure from the profile at along a, lateral u (from the axis line): zero on the path (within
    // 3 m of it), shelves/rises or hollows (+-1.6 m) beyond 9 m, a gentle undulation, the stream's trough.
    // (Mirrored by DensityCaves.hlsl's MC_CaveFloorLateral.)
    static float FloorLateral(float psi, float a, float u)
    {
        float d = u - PathU(psi, a);
        float side = d < 0f ? 1.6f * Mathf.Sin(0.11f * a + 3.1f * psi) : 1.6f * Mathf.Sin(0.13f * a + 4.3f * psi) + 0.4f;
        float ad = Mathf.Abs(d);
        float x = Mathf.Clamp01((ad - 3f) / 6f), w = x * x * (3f - 2f * x);
        float n = 0.22f * Mathf.Sin(0.9f * a + 5.3f * psi) * Mathf.Sin(0.8f * u + 1.1f * psi) + 0.12f * Mathf.Sin(1.7f * a - 2.9f * psi + 1.3f * u);
        float ds = u - StreamU(psi, a);
        return side * w + n * (0.4f + 0.6f * w) - 0.35f * Mathf.Exp(-ds * ds * 0.5f);
    }

    float ProfileY(in TerraceGeom t, float a)
    {
        if (a <= 0f) return t.top.y;
        var segs = Profile(t);
        foreach (var sg in segs)
            if (a < sg.a1) return sg.y0 + (sg.y1 - sg.y0) * (a - sg.a0) / (sg.a1 - sg.a0);
        return t.floorEnd;
    }

    // The descent's floor altitude at world (x, z) (the landing flat above the top, the hall floor past the bottom).
    float RampFloor(in TerraceGeom t, float x, float z)
    {
        float a = (x - t.top.x) * t.dir;
        var segs = Profile(t);
        if (a <= 0f || a >= segs[segs.Length - 1].a1) return ProfileY(t, a);
        return ProfileY(t, a) + FloorLateral(Psi(t), a, z - t.z);
    }

    float RampFloor(in TerraceGeom t, float x) => RampFloor(t, x, t.z);

    // ---- gour clusters (round 7, the user's Saint-Marcel reference): on each flatter stretch, a cluster of
    // lobed pools (3-4 m across, scalloped outlines) on a jittered grid round the stream line - sometimes wall to
    // wall - each held by a thin sinuous flowstone rim whose crest stands 6 cm over its water, with an overflow
    // notch on its downhill side 2 cm under it; neighbours sit 5-40 cm apart in level, so they step into each
    // other. Every rim is a kGour prim (rock, CPU and GPU). ----
    struct GourPool { public Vector3 c; public float R, asp, amp, k, ph, halfT, notch, W, yaw; public int cl; }

    readonly Dictionary<Vector2Int, GourPool[]> _gourPools = new Dictionary<Vector2Int, GourPool[]>();

    GourPool[] GourPools(in TerraceGeom t)
    {
        lock (_gourPools) if (_gourPools.TryGetValue(t.region, out var hit)) return hit;
        var list = new List<GourPool>();
        float psi = Psi(t);
        foreach (var sg in Profile(t))
        {
            if (!sg.gour) continue;
            uint hs = Salt(t.h, 500u + (uint)Mathf.RoundToInt(sg.a0), seed);
            float am = 0.5f * (sg.a0 + sg.a1);
            bool wide = U01(hs) < 0.3f;   // wall to wall
            float uc = wide ? 0f : StreamU(psi, am);
            float halfU = wide ? 11f : Mathf.Lerp(3.5f, 6.5f, U01(Salt(hs, 1u, seed)));
            float cell = Mathf.Lerp(3.6f, 4.4f, U01(Salt(hs, 2u, seed)));
            int na = Mathf.Max(1, Mathf.FloorToInt((sg.a1 - sg.a0 - 1f) / cell)), nu = Mathf.Max(1, Mathf.FloorToInt(2f * halfU / cell));
            for (int ia = 0; ia < na; ia++)
                for (int iu = 0; iu < nu; iu++)
                {
                    uint hp = Salt(hs, 10u + (uint)(ia * 16 + iu), seed);
                    if (U01(hp) < 0.15f) continue;   // gaps: not a full grid
                    float a = sg.a0 + 0.5f + (ia + 0.5f + 0.35f * (U01(Salt(hp, 1u, seed)) - 0.5f)) * cell;
                    float u = uc - halfU + (iu + 0.5f + 0.35f * (U01(Salt(hp, 2u, seed)) - 0.5f)) * cell;
                    if (Mathf.Abs(u) > 11.5f) continue;
                    float x = t.top.x + t.dir * a, z = t.z + u;
                    var gp = new GourPool
                    {
                        cl = (int)(hs & 0x7FFFFFFF),
                        R = Mathf.Lerp(1.3f, 1.9f, U01(Salt(hp, 3u, seed))), asp = Mathf.Lerp(0.75f, 1.25f, U01(Salt(hp, 4u, seed))),
                        amp = Mathf.Lerp(0.06f, 0.14f, U01(Salt(hp, 5u, seed))), k = 4f + Mathf.Floor(U01(Salt(hp, 6u, seed)) * 4f),
                        ph = U01(Salt(hp, 7u, seed)) * 6.2831853f, halfT = Mathf.Lerp(0.4f, 0.5f, U01(Salt(hp, 8u, seed))),   // (round 8: 0.8-1 m thick: rims thinner than the 0.5 m voxels faceted)
                        yaw = U01(Salt(hp, 9u, seed)) * Mathf.PI,
                    };
                    // the notch: toward the floor's fall (along the descent, nudged sideways by the lateral slope)
                    float fl = RampFloor(t, x, z);
                    float gx = RampFloor(t, x + 1f, z) - RampFloor(t, x - 1f, z), gz = RampFloor(t, x, z + 1f) - RampFloor(t, x, z - 1f);
                    var down = new Vector3(-gx, 0f, -gz);
                    if (down.sqrMagnitude < 1e-6f) down = new Vector3(t.dir, 0f, 0f);
                    down.Normalize();
                    var e1 = new Vector3(Mathf.Cos(gp.yaw), 0f, Mathf.Sin(gp.yaw)); var e2 = Vector3.Cross(Vector3.up, e1);
                    gp.notch = Mathf.Atan2(Vector3.Dot(down, e2) / gp.asp, Vector3.Dot(down, e1));
                    float Rn = gp.R * (1f + gp.amp * Mathf.Sin(gp.k * gp.notch + gp.ph));
                    var np = new Vector3(x, 0f, z) + e1 * (Mathf.Cos(gp.notch) * Rn) + e2 * (Mathf.Sin(gp.notch) * Rn * gp.asp);
                    float rimH = Mathf.Lerp(0.2f, 0.4f, U01(Salt(hp, 11u, seed)));
                    // (the floor stands ~0.2 m over the field: the smooth join with the carve; the water 0.25 m over that)
                    gp.W = Mathf.Max(RampFloor(t, np.x, np.z) + rimH, fl + 0.45f);
                    gp.c = new Vector3(x, gp.W, z);
                    list.Add(gp);
                }
        }
        var arr = list.ToArray();
        lock (_gourPools)
        {
            if (_gourPools.Count > 256) _gourPools.Clear();
            _gourPools[t.region] = arr;
        }
        return arr;
    }

    const float kGourLip = 0.06f;

    static Prim GourPrim(in GourPool gp)
    {
        var e1 = new Vector3(Mathf.Cos(gp.yaw), 0f, Mathf.Sin(gp.yaw));
        return new Prim
        {
            kind = kGour, a = gp.c, b = gp.c, up = Vector3.up, e1 = e1, e2 = Vector3.Cross(Vector3.up, e1),
            radii = new Vector3(gp.R, gp.asp, gp.halfT), r = gp.amp, n1 = gp.k, n2 = gp.ph, s0 = gp.notch, len = kGourLip,
            y1 = gp.R * Mathf.Max(1f, gp.asp) * (1f + 1.5f * gp.amp) + gp.halfT + 3.5f,
        };
    }

    // A gour's rim (rock): the band within halfT of its lobed outline, from 3 m under its water up to its crest
    // (lip over the water; at the notch 2 cm under it). Lipschitz-divided (the lobes steepen the outline).
    static float EvalGour(in Prim P, Vector3 q)
    {
        Vector3 d = q - P.a;
        float x = Vector3.Dot(d, P.e1), z = Vector3.Dot(d, P.e2) / P.radii.y, y = Vector3.Dot(d, P.up);
        float th = Mathf.Atan2(z, x), rr = Mathf.Sqrt(x * x + z * z);
        float R = P.radii.x * (1f + P.r * Mathf.Sin(P.n1 * th + P.n2) + 0.5f * P.r * Mathf.Sin((P.n1 + 3f) * th + 2f * P.n2));
        float ht = P.radii.z * (1f + 0.3f * Mathf.Sin(3f * th + P.n2));
        float lip = Mathf.Sqrt(1f + 2.25f * P.r * P.r * P.n1 * P.n1);   // the lobes' slope (with the second harmonic)
        float px = Mathf.Abs(rr - R) / lip * Mathf.Min(1f, P.radii.y);
        float dn = Mathf.Repeat(th - P.s0 + Mathf.PI, 2f * Mathf.PI) - Mathf.PI;
        float top = P.len - (P.len + 0.02f) * Mathf.Exp(-dn * dn * 16f);
        // round 8: a rounded cross-section (crest radius 0.8 x the half thickness), from 3 m under the water to the crest
        float rc = 0.8f * ht, cy = 0.5f * (top - 3f), hy = 0.5f * (top + 3f);
        float dx = px - (ht - rc), dy = Mathf.Abs(y - cy) - (hy - rc);
        float ox = Mathf.Max(dx, 0f), oy = Mathf.Max(dy, 0f);
        return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(dx, dy), 0f) - rc;
    }

    // A stretch of the descent's floor (kFloorSeg, rock): a = its start on the path line (x along e1 = the descent,
    // z across e2), radii = (length, drop, half width), s0 = its along offset, n2 = psi. Below the floor height
    // field (FloorLateral over the stretch's linear profile), divided by its slope bound (2.2), clipped to the
    // stretch's box (6 m thick under its lowest point).
    const float kFloorLip = 2.2f;

    static float EvalFloorSeg(in Prim P, Vector3 q)
    {
        Vector3 d = q - P.a;
        float la = Vector3.Dot(d, P.e1), u = Vector3.Dot(d, P.e2), y = Vector3.Dot(d, P.up);
        float L = P.radii.x, drop = P.radii.y;
        float lac = Mathf.Clamp(la, 0f, L);
        float F = -drop * lac / L + FloorLateral(P.n2, P.s0 + lac, u);
        float v = (y - F) / kFloorLip;
        float box = Mathf.Max(Mathf.Max(-la, la - L), Mathf.Max(Mathf.Abs(u) - P.radii.z, -(drop + 8f) - y));
        return Mathf.Max(v, box);
    }

    TunnelLook RampLook(uint h)
    {
        var L = new TunnelLook { R = kRampR, modAmp = 0.1f, swell = 0f, n1 = U01(Salt(h, 26u, seed)) * 997f, n2 = U01(Salt(h, 27u, seed)) * 997f, section = kSecPhreatic };
        float rw = Mathf.Sqrt(1.8f), rh = 1f / rw;
        L.term1 = L.term2 = new Vector3(0f, rw, rh);
        L.floorRatio = -rh * (1f - 2f * 0.3f);
        L.walk = 3.2f / (rh - L.floorRatio);
        return L;
    }

    bool TerraceCavern(Vector2Int region, uint h, out GreatCavern g, out Prim prim)
    {
        var t = TerraceShape(h, region);
        g = default;
        var r = t.endRadii;
        var c = t.endCentre;
        prim = new Prim
        {
            kind = kCavern, a = c, b = c + new Vector3(0.75f * r.y, 0f, 0f), up = Vector3.up, e1 = Vector3.right, e2 = Vector3.forward,
            radii = r, floorY = -0.55f * r.y, n1 = Mathf.Floor(U01(Salt(h, 8u, seed)) * 997f), n2 = 1f,
        };
        // the end hall's lake: very deep (the bowl only below the floor, steep: 1.6 x the depth tall)
        prim.lake = new Vector3(0.9f * 1.08f * r.x, 1.6f * t.lakeDepth, 0.9f * 1.08f * r.z);   // round 6: wider, round the big island
        g.lakeLevel = t.floorEnd - 0.4f;
        float dy = (g.lakeLevel - t.floorEnd) - 0.375f * prim.lake.y;
        float kk = Mathf.Sqrt(Mathf.Max(0f, 1f - dy * dy / (prim.lake.y * prim.lake.y)));
        g.lakeRadii = new Vector2(prim.lake.x * kk, prim.lake.z * kk);
        g.lakeCentre = c;
        g.style = 3;
        g.region = region;
        float x0 = t.top.x - t.dir * kRampLanding, x1 = c.x + t.dir * r.x;
        g.centre = new Vector3(0.5f * (x0 + x1), c.y, c.z);
        g.radii = new Vector3(0.5f * Mathf.Abs(x1 - x0), r.y, Mathf.Max(r.z, kDamHalfW));
        g.floorAlt = t.floorEnd;
        g.ceilingAlt = t.top.y + 14f;
        g.hallCentre = c;
        g.hallRadii = r;
        g.terraceTop = new Vector3(t.top.x - t.dir * 0.5f * kRampLanding, t.top.y + 0.1f, t.z);
        g.chasmDepth = t.lakeDepth;
        return true;
    }

    readonly Dictionary<Vector2Int, Prim[]> _terracePrims = new Dictionary<Vector2Int, Prim[]>();
    readonly Dictionary<Vector2Int, CaveTerrace> _terraceApi = new Dictionary<Vector2Int, CaveTerrace>();

    uint TerraceHash(Vector2Int region) => H(unchecked((uint)region.x), 0x6A09E667u, unchecked((uint)region.y), seed ^ 0x3C6EF372u);

    // n1: how much of the wall detail roughens it (0: exact, smooth flowstone; the island 0.5)
    static Prim SolidBox(Vector3 c, Vector3 e1, Vector3 e2, Vector3 half, float round, float rough = 0f)
        => SolidBox(c, e1, Vector3.up, e2, half, round, rough);

    static Prim SolidBox(Vector3 c, Vector3 e1, Vector3 up, Vector3 e2, Vector3 half, float round, float rough)
        => new Prim { kind = kSolid, a = c, b = c, up = up, e1 = e1, e2 = e2, radii = half, r = round, n1 = rough, y1 = half.magnitude + 1f };

    // The terrace's prims (the ramp's tunnel segments, the dams, the island), cached per region. No Unwarped here:
    // this runs inside key builds.
    Prim[] TerracePrims(Vector2Int region)
    {
        lock (_terracePrims) if (_terracePrims.TryGetValue(region, out var hit)) return hit;
        var prims = new List<Prim>();
        if (TryGreatCavern(region, out var g) && g.style == 3)
        {
            uint h = TerraceHash(region);
            var t = TerraceShape(h, region);
            var L = RampLook(h);
            // the axis over the path's profile. The gallery's own floor runs 3.5 m under the walking floor (the
            // floor field's shelves and hollows, +-1.6 m, stay above it); round 7: the gallery's axis wanders with
            // the path, half as far.
            float axisUp = -L.floorRatio * kRampR, sunk = axisUp - 3.5f;
            var segs = Profile(t);
            float psi = Psi(t);
            var pts = new List<Vector3> { new Vector3(t.top.x - t.dir * kRampLanding, t.top.y + sunk, t.z), new Vector3(t.top.x, t.top.y + sunk, t.z) };
            foreach (var sg in segs) { float am = 0.5f * (sg.a0 + sg.a1); pts.Add(new Vector3(t.top.x + t.dir * am, 0.5f * (sg.y0 + sg.y1) + sunk, t.z + 0.4f * PathU(psi, am))); }
            float run = segs[segs.Length - 1].a1;
            pts.Add(new Vector3(t.top.x + t.dir * run, t.floorEnd + sunk, t.z));
            pts.Add(new Vector3(t.top.x + t.dir * (run + 12f), t.floorEnd + axisUp, t.z));   // on into the hall (at its floor)
            AddChain(pts, 0f, L, false, prims);
            // the floor: the landing (flat), a floor-field prim per stretch, 10 m flat into the end hall
            const float slabT = 3f;
            prims.Add(SolidBox(new Vector3(t.top.x - t.dir * 0.5f * kRampLanding, t.top.y - slabT, t.z), Vector3.right, Vector3.forward,
                               new Vector3(0.5f * kRampLanding + 1f, slabT, kDamHalfW), 0.5f));
            foreach (var sg in segs)
            {
                var a0 = new Vector3(t.top.x + t.dir * sg.a0, sg.y0, t.z);
                var e1 = new Vector3(t.dir, 0f, 0f);
                prims.Add(new Prim
                {
                    kind = kFloorSeg, a = a0, b = new Vector3(t.top.x + t.dir * sg.a1, sg.y1, t.z), up = Vector3.up, e1 = e1, e2 = Vector3.forward,
                    radii = new Vector3(sg.a1 - sg.a0, sg.y0 - sg.y1, kDamHalfW), s0 = sg.a0, n2 = psi, y1 = kDamHalfW + 2f,
                });
            }
            prims.Add(SolidBox(new Vector3(t.top.x + t.dir * (run + 5f), t.floorEnd - slabT, t.z), Vector3.right, Vector3.forward,
                               new Vector3(5.5f, slabT, kDamHalfW), 0.5f));
            // features along the way (round 7): flowstone mounds and breakdown blocks in irregular groups - some
            // off the path, some right beside it (the path winds round them) - kept off the gour clusters
            {
                var pools = GourPools(t);
                int groups = 4 + t.n;
                for (int gi = 0; gi < groups; gi++)
                {
                    uint hg = Salt(h, 300u + (uint)gi, seed);
                    float ga = U01(hg) * run;
                    float gu = PathU(psi, ga) + (U01(Salt(hg, 1u, seed)) * 2f - 1f) * 10f;
                    int count = 1 + (int)(U01(Salt(hg, 2u, seed)) * 4f);
                    for (int k = 0; k < count; k++)
                    {
                        uint hk = Salt(hg, 10u + (uint)k, seed);
                        float al = Mathf.Clamp(ga + (U01(hk) - 0.5f) * 8f, 1f, run - 1f);
                        float u = Mathf.Clamp(gu + (U01(Salt(hk, 1u, seed)) - 0.5f) * 7f, -11.5f, 11.5f);
                        float x = t.top.x + t.dir * al, z = t.z + u;
                        bool block = U01(Salt(hk, 2u, seed)) < 0.35f;
                        float hh = block ? Mathf.Lerp(0.8f, 2.2f, U01(Salt(hk, 3u, seed))) : Mathf.Lerp(0.6f, 1.8f, U01(Salt(hk, 3u, seed)));
                        float hr = block ? Mathf.Lerp(0.8f, 2.2f, U01(Salt(hk, 4u, seed))) : Mathf.Lerp(2f, 4.5f, U01(Salt(hk, 4u, seed)));
                        bool clear = true;
                        foreach (var gp in pools)
                            if (new Vector2(gp.c.x - x, gp.c.z - z).magnitude < gp.R * 1.4f + hr + 1f) { clear = false; break; }
                        if (!clear) continue;
                        // random yaw and tilt; mounds fully rounded (r = their smallest half size), blocks less so
                        float yaw = U01(Salt(hk, 5u, seed)) * Mathf.PI, tilt = (U01(Salt(hk, 6u, seed)) - 0.5f) * (block ? 0.7f : 0.3f);
                        var he1 = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw));
                        var hup = Vector3.up * Mathf.Cos(tilt) + Vector3.Cross(he1, Vector3.up) * Mathf.Sin(tilt);   // up tipped about he1
                        var he2 = Vector3.Cross(hup, he1).normalized;
                        var half = new Vector3(hr * Mathf.Lerp(0.7f, 1.3f, U01(Salt(hk, 7u, seed))), 0.5f * hh + 1.5f, hr * Mathf.Lerp(0.5f, 0.9f, U01(Salt(hk, 8u, seed))));
                        float round = block ? Mathf.Lerp(0.3f, 0.7f, U01(Salt(hk, 9u, seed))) * Mathf.Min(half.x, half.z) : Mathf.Min(half.x, Mathf.Min(half.y, half.z));
                        prims.Add(SolidBox(new Vector3(x, RampFloor(t, x, z) + 0.5f * hh - 1.5f, z), he1, hup, he2, half, round, block ? 0.35f : 0.55f));
                    }
                }
            }
            // the gour clusters
            foreach (var gp in GourPools(t)) prims.Add(GourPrim(gp));
            // the island in the end lake (round 5: just an island, out of the deep water, not into the roof)
            prims.AddRange(Island(t, h, out _, out _, out _));
        }
        var arr = prims.ToArray();
        lock (_terracePrims)
        {
            if (_terracePrims.Count > 1024) _terracePrims.Clear();
            _terracePrims[region] = arr;
        }
        return arr;
    }

    // The end lake's island (round 5, C11: just an island; round 6: bigger): a rugged massif 30-45 m across rising
    // 20-30 m out of the deep water (8 m under the roof at most) - a broad base from under the lake bed to 3 m over
    // the water, two shoulders, a peak and a lower second summit, each off-centre, roughened by 0.6 of the wall
    // detail so it reads as rock, not boxes.
    Prim[] Island(in TerraceGeom t, uint h, out Vector3 centre, out float peak, out Vector3 summit2)
    {
        var c = t.endCentre;
        float water = t.floorEnd - 0.4f, bed = t.floorEnd - t.lakeDepth - 3f, roof = c.y + 0.75f * t.endRadii.y;
        float ix = c.x + t.dir * 0.08f * t.endRadii.x, iz = c.z + (U01(Salt(h, 28u, seed)) - 0.5f) * 0.15f * t.endRadii.z;
        float yaw = U01(Salt(h, 29u, seed)) * Mathf.PI;
        var ie1 = new Vector3(Mathf.Cos(yaw), 0f, Mathf.Sin(yaw)); var ie2 = Vector3.Cross(Vector3.up, ie1);
        float hw = Mathf.Lerp(15f, 22f, U01(Salt(h, 30u, seed)));
        peak = Mathf.Min(water + Mathf.Lerp(20f, 30f, U01(Salt(h, 33u, seed))), roof - 8f);
        float ph = peak - water;
        float top0 = water + 3f, top1 = water + 0.45f * ph, top2 = water + 0.72f * ph, topS = water + 0.35f * ph;
        centre = new Vector3(ix, bed, iz);
        var b = new Vector3(ix, 0f, iz);
        Vector3 At(Vector3 off, float top) => new Vector3(b.x + off.x, 0.5f * (bed + top), b.z + off.z);
        var o1 = ie1 * (0.12f * hw) + ie2 * (0.08f * hw);
        var o2 = ie1 * (0.22f * hw) - ie2 * (0.06f * hw);
        var oS = -ie1 * (0.55f * hw) + ie2 * (0.25f * hw);
        summit2 = new Vector3(b.x + oS.x, topS, b.z + oS.z);
        // round 8: one rugged warped massif - every piece fully rounded (no flat tops: they read as terraces) and
        // roughened by 0.85 of the wall detail, overlapping so they merge
        Prim Blob(Vector3 c, Vector3 a1, Vector3 a2, Vector3 half) => SolidBox(c, a1, a2, half, 0.95f * Mathf.Min(half.x, half.z), 0.85f);
        return new[]
        {
            Blob(At(Vector3.zero, top0), ie1, ie2, new Vector3(hw, 0.5f * (top0 - bed), 0.8f * hw)),
            Blob(At(o1, top1), ie1, ie2, new Vector3(0.68f * hw, 0.5f * (top1 - bed), 0.55f * hw)),
            Blob(At(o2, top2), ie2, ie1, new Vector3(0.42f * hw, 0.5f * (top2 - bed), 0.38f * hw)),
            Blob(At(o2 + ie2 * (0.05f * hw), peak), ie1, ie2, new Vector3(0.2f * hw, 0.5f * (peak - bed), 0.22f * hw)),
            Blob(At(oS, topS), ie2, ie1, new Vector3(0.3f * hw, 0.5f * (topS - bed), 0.28f * hw)),
        };
    }

    // The carved floor under p (world): from p down to the first point the ungated air (AirSdf, wall detail
    // included) leaves, bisected; p itself if it starts in rock or none within `max` m.
    Vector3 OnFloor(Vector3 p, float max)
    {
        if (AirSdf(p, 0.5f) >= 0f) return p;
        float air = p.y;
        for (float d = 0.5f; d <= max; d += 0.5f)
        {
            var q = new Vector3(p.x, p.y - d, p.z);
            if (AirSdf(q, 0.5f) >= 0f)
            {
                float a = air, b = q.y;
                for (int i = 0; i < 8; i++) { float m = 0.5f * (a + b); if (AirSdf(new Vector3(p.x, m, p.z), 0.5f) >= 0f) b = m; else a = m; }
                return new Vector3(p.x, 0.5f * (a + b), p.z);
            }
            air = q.y;
        }
        return p;
    }

    // The API data (world space, unwarped), cached; built outside key builds (Unwarped reads key lists).
    bool TerraceApi(Vector2Int region, out CaveTerrace api)
    {
        lock (_terraceApi) if (_terraceApi.TryGetValue(region, out api)) return api.pools != null;
        api = default;
        if (TryGreatCavern(region, out var g) && g.style == 3)
        {
            var t = TerraceShape(TerraceHash(region), region);
            uint th = TerraceHash(region);
            var gp = GourPools(t);
            int np = gp.Length;
            float psi = Psi(t);
            var pools = new CaveTerracePool[np];
            var flows = new List<CaveStream>();
            Vector3 Floor(float x, float z) { var p = Unwarped(new Vector3(x, RampFloor(t, x, z), z), 1f); p.y += 0.05f; return p; }
            float AlongOf(Vector3 w) => (w.x - t.top.x) * t.dir;
            Vector3 NotchPt(in GourPool q, float rOff)
            {
                var e1 = new Vector3(Mathf.Cos(q.yaw), 0f, Mathf.Sin(q.yaw)); var e2 = Vector3.Cross(Vector3.up, e1);
                float Rn = q.R * (1f + q.amp * Mathf.Sin(q.k * q.notch + q.ph) + 0.5f * q.amp * Mathf.Sin((q.k + 3f) * q.notch + 2f * q.ph)) + rOff;
                return q.c + e1 * (Mathf.Cos(q.notch) * Rn) + e2 * (Mathf.Sin(q.notch) * Rn * q.asp);
            }
            for (int k = 0; k < np; k++)
            {
                var q = gp[k];
                float rx = q.R * (1f + 1.5f * q.amp);
                pools[k] = new CaveTerracePool
                {
                    centre = Unwarped(q.c, 1f), level = q.W, radii = new Vector2(rx, rx * q.asp),
                    lipHeight = q.W + 0.02f, lip = Unwarped(NotchPt(q, 0f), 1f),
                };
            }
            for (int k = 0; k < np; k++)
            {
                var q = gp[k];
                var lip = NotchPt(q, 0f);
                var outside = NotchPt(q, q.halfT + 0.4f);
                // the next pool down: the nearest lower one of its cluster (only a cluster's lowest pool leaves it)
                int best = -1; float bd = float.MaxValue;
                for (int m = 0; m < np; m++)
                {
                    if (m == k || gp[m].cl != q.cl || gp[m].W > q.W - 0.03f) continue;
                    float d = new Vector2(gp[m].c.x - outside.x, gp[m].c.z - outside.z).magnitude - gp[m].R;
                    if (d < bd) { bd = d; best = m; }
                }
                var pts = new List<Vector3> { Unwarped(new Vector3(lip.x, q.W, lip.z), 1f) };
                if (best >= 0)
                {
                    var o = Floor(outside.x, outside.z); o.y = Mathf.Max(o.y, gp[best].W + 0.02f);
                    pts.Add(o);
                    pts.Add(Unwarped(new Vector3(gp[best].c.x, gp[best].W, gp[best].c.z), 1f));
                }
                else
                {
                    // out of the cluster: down the stream's own line to the next pool further down, or the end lake
                    float a0 = AlongOf(outside);
                    int next = -1; float na = float.MaxValue;
                    for (int m = 0; m < np; m++) { float am = AlongOf(gp[m].c); if (gp[m].W < q.W - 0.05f && am > a0 + 3f && am < na) { na = am; next = m; } }
                    pts.Add(Floor(outside.x, outside.z));
                    float aEnd = next >= 0 ? na - 2f : Profile(t)[Profile(t).Length - 1].a1;
                    // (warped-space points on the stream line, every 10 m: the water track conforms them to the floor;
                    // Unwarped here, hundreds of times on the main thread, stalled the lab's start)
                    for (float a = a0 + 10f; a < aEnd - 3f; a += 10f) { float x = t.top.x + t.dir * a, z = t.z + StreamU(psi, a); pts.Add(new Vector3(x, RampFloor(t, x, z) + 0.05f, z)); }
                    pts.Add(next >= 0 ? Unwarped(new Vector3(gp[next].c.x, gp[next].W, gp[next].c.z), 1f)
                                      : new Vector3(g.lakeCentre.x - t.dir * g.lakeRadii.x, g.lakeLevel, g.lakeCentre.z));
                }
                var arr = pts.ToArray();
                var wd = new float[arr.Length]; var sf = new float[arr.Length];
                for (int m = 0; m < arr.Length; m++) { wd[m] = best >= 0 ? 0.8f : 1.4f; sf[m] = arr[m].y; }
                flows.Add(new CaveStream { points = arr, width = wd, surface = sf, hasFall = false });
            }
            // dripstone sites: points along the path every 6 m (TerraceDecor scatters round them, off the pools)
            float runA = Profile(t)[Profile(t).Length - 1].a1;
            int ns = Mathf.FloorToInt(runA / 6f);
            var stations = new Vector3[ns];
            for (int k = 0; k < ns; k++) { float a = (k + 0.5f) * 6f, x = t.top.x + t.dir * a, z = t.z + PathU(psi, a); stations[k] = Unwarped(new Vector3(x, RampFloor(t, x, z), z), 1f); }
            Island(t, th, out var ic, out float peak, out var sm2);
            api = new CaveTerrace { region = region, pools = pools, flows = flows.ToArray(), endLake = g, chambers = stations,
                                    chamberRadii = new Vector2(3f, 12f), downhill = t.dir,
                                    island = ic, islandHalf = new Vector3(Mathf.Lerp(15f, 22f, U01(Salt(th, 30u, seed))), peak - ic.y, 0f),
                                    summit2 = sm2 };
        }
        lock (_terraceApi)
        {
            if (_terraceApi.Count > 1024) _terraceApi.Clear();
            _terraceApi[region] = api;
        }
        return api.pools != null;
    }

    // Feedback C9: the terrace caverns with their bound centre within `radius` (plan) of `centre`: pools (top to
    // bottom), the flows between them (each with its fall down the step) and the end hall (its lake). Deterministic,
    // thread-safe, cached. Their flows also come out of StreamPaths.
    public void TerracesNear(Vector2 centre, float radius, List<CaveTerrace> into)
    {
        var greats = new List<GreatCavern>();
        GreatCavernsNear(centre, radius, greats);
        foreach (var g in greats)
        {
            if (g.style == 3 && TerraceApi(g.region, out var api)) into.Add(api);
        }
    }

    // Task 7C: within the great cavern of p's region, inflated by the largest
    // ordinary cavern (so no cavern of a node near it reaches into it).
    bool NearGreatCavern(Vector3 p) => NearGreatCavern(p, out _);

    // Feedback C9: the chord a -> b passes through a terrace cavern's bound (+ 50 m) in plan, in its altitude window.
    bool CrossesTerrace(Vector3 a, Vector3 b)
    {
        if (pGreat <= 0f) return false;
        var r0 = GreatRegionOf(Vector3.Min(a, b));
        var r1 = GreatRegionOf(Vector3.Max(a, b));
        for (int z = r0.y; z <= r1.y; z++)
            for (int x = r0.x; x <= r1.x; x++)
            {
                if (!TryGreatCavern(new Vector2Int(x, z), out var g) || g.style != 3) continue;
                for (int i = 0; i <= 16; i++)
                {
                    Vector3 p = Vector3.Lerp(a, b, i / 16f);
                    float ex = (p.x - g.centre.x) / (g.radii.x + kGreatMargin), ez = (p.z - g.centre.z) / (g.radii.z + kGreatMargin);
                    if (ex * ex + ez * ez < 1f && p.y > g.floorAlt - g.chasmDepth - kCavernRyMax - kLakeDepthMax - 10f && p.y < g.ceilingAlt + kCavernRyMax + 10f) return true;
                }
            }
        return false;
    }

    bool NearGreatCavern(Vector3 p, out bool terrace)
    {
        terrace = false;
        if (pGreat <= 0f || !TryGreatCavern(GreatRegionOf(p), out var g)) return false;
        Vector3 d = p - g.centre;
        float ex = d.x / (g.radii.x + kGreatMargin), ez = d.z / (g.radii.z + kGreatMargin);
        if (ex * ex + ez * ez >= 1f) return false;
        bool near = p.y > g.floorAlt - g.chasmDepth - kCavernRyMax - kLakeDepthMax - 10f && p.y < g.ceilingAlt + kCavernRyMax + 10f;
        terrace = near && g.style == 3;
        return near;
    }

    // The great caverns whose centre lies within `radius` (plan) of `centre`.
    public void GreatCavernsNear(Vector2 centre, float radius, List<GreatCavern> into)
    {
        if (pGreat <= 0f) return;
        int r = Mathf.CeilToInt(radius / greatRegionSize) + 1;
        var c = GreatRegionOf(new Vector3(centre.x, 0f, centre.y));
        for (int z = c.y - r; z <= c.y + r; z++)
            for (int x = c.x - r; x <= c.x + r; x++)
                if (TryGreatCavern(new Vector2Int(x, z), out var g) && new Vector2(g.centre.x - centre.x, g.centre.z - centre.y).magnitude <= radius)
                    into.Add(g);
    }

    // Keys (columns) within a great cavern's reach carry its primitive.
    void AddGreatCaverns(Vector3Int key, List<Prim> into)
    {
        if (pGreat <= 0f) return;
        Vector3 lo = new Vector3(key.x, key.y, key.z) * cellSize, hi = lo + Vector3.one * cellSize;
        var r0 = GreatRegionOf(lo);
        var r1 = GreatRegionOf(hi);
        for (int z = r0.y - 1; z <= r1.y + 1; z++)
            for (int x = r0.x - 1; x <= r1.x + 1; x++)
            {
                if (!TryGreatCavern(new Vector2Int(x, z), out _, out var P)) continue;
                if (P.n2 > 1.5f && CavernicPrim(new Vector2Int(x, z), out var CH))
                {
                    // the Cavernic hall under a rift: by its outer box
                    float hx = Mathf.Max(Mathf.Max(lo.x - CH.a.x, 0f), CH.a.x - hi.x) - (CH.radii.x + CH.lake.y);
                    float hz = Mathf.Max(Mathf.Max(lo.z - CH.a.z, 0f), CH.a.z - hi.z) - (CH.radii.z + CH.lake.y);
                    if (Mathf.Max(hx, hz) < airCap + 1f) into.Add(CH);
                }
                float reach = kCavernShapeBound * Mathf.Max(P.radii.x, Mathf.Max(P.radii.y, P.radii.z)) + warpBound + wallDetailAmp + airCap + 1f;
                if (P.lake.y > 0f) reach = Mathf.Max(reach, new Vector2(P.s0, P.len).magnitude + Mathf.Max(P.lake.x, P.lake.z) + warpBound + wallDetailAmp + airCap + 1f);
                float dx = Mathf.Max(Mathf.Max(lo.x - P.a.x, 0f), P.a.x - hi.x);
                float dz = Mathf.Max(Mathf.Max(lo.z - P.a.z, 0f), P.a.z - hi.z);
                if (Mathf.Sqrt(dx * dx + dz * dz) < reach) into.Add(P);
                // its entry passages (feedback C6): each segment by its own reach
                foreach (var T in GreatEntries(new Vector2Int(x, z)))
                {
                    float rr = T.y1 + warpBound + wallDetailAmp + airCap + 1f;
                    Vector3 a = T.a, b = T.b;
                    float sx = Mathf.Max(Mathf.Max(lo.x - Mathf.Max(a.x, b.x), 0f), Mathf.Min(a.x, b.x) - hi.x);
                    float sz = Mathf.Max(Mathf.Max(lo.z - Mathf.Max(a.z, b.z), 0f), Mathf.Min(a.z, b.z) - hi.z);
                    if (Mathf.Sqrt(sx * sx + sz * sz) < rr) into.Add(T);
                }
            }
    }

    // ---- great cavern entries (feedback C6) ----
    //
    // A great cavern used to meet the network only where a node happened to fall inside it. Now 3-5 passages
    // join it, from the nearest junction nodes outside it (not absorbed) to its wall at floor level: each starts on its
    // floor's rim (0.92 of its plan radius toward the node), high enough that the passage's floor (largest radius)
    // runs 0.6 m over the cavern floor, and meanders to the node's attach point. Deterministic per region, cached;
    // their segments ride in the key lists by their own reach (as the cavern's prim does).
    readonly Dictionary<Vector2Int, Prim[]> _greatEntries = new Dictionary<Vector2Int, Prim[]>();
    static readonly Prim[] kNoPrims = new Prim[0];

    internal int GreatEntryCountForTest(Vector2Int region) => GreatEntries(region).Length;
    internal void GreatEntrySegmentsForTest(Vector2Int region, List<(Vector3 a, Vector3 b, float r)> into) { foreach (var P in GreatEntries(region)) if (P.kind == kTunnel) into.Add((Unwarped(P.a, 1f), Unwarped(P.b, 1f), P.r)); }   // (passages only: a rift's ledge rides in the list too, as rock)

    Prim[] GreatEntries(Vector2Int region)
    {
        lock (_greatEntries) if (_greatEntries.TryGetValue(region, out var hit)) return hit;
        var built = BuildGreatEntries(region);
        lock (_greatEntries)
        {
            if (_greatEntries.Count > 4096) _greatEntries.Clear();
            _greatEntries[region] = built;
        }
        return built;
    }

    Prim[] BuildGreatEntries(Vector2Int region)
    {
        if (!TryGreatCavern(region, out var g, out var P)) return kNoPrims;
        var terrace = g.style == 3 ? TerracePrims(region) : null;
        if (!tunnels) return g.style == 1 ? new[] { RiftLedge(region) } : terrace ?? kNoPrims;
        float R = Mathf.Max(g.radii.x, g.radii.z);
        float search = R + 1.5f * cellSize;
        var cand = new List<(float d, CaveNode n)>();
        int cx0 = Mathf.FloorToInt((g.centre.x - search) / cellSize), cx1 = Mathf.FloorToInt((g.centre.x + search) / cellSize);
        int cz0 = Mathf.FloorToInt((g.centre.z - search) / cellSize), cz1 = Mathf.FloorToInt((g.centre.z + search) / cellSize);
        int cy = Mathf.FloorToInt(shellAlt / cellSize);
        for (int z = cz0; z <= cz1; z++)
            for (int y = cy - 1; y <= cy + 1; y++)
                for (int x = cx0; x <= cx1; x++)
                {
                    // junctions only: a passage into a cavern's side would trench its floor under its formations
                    if (!TryGetNode(new Vector3Int(x, y, z), out var n) || n.absorbed || n.cavern) continue;
                    float d = new Vector2(n.pos.x - g.centre.x, n.pos.z - g.centre.z).magnitude;
                    if (d < R || d > search) continue;
                    // a terrace: no entry heading back under its staircase (it would drain the pools); the passages
                    // leave its end hall forward and to the sides, and one enters its top chamber (below)
                    if (g.style == 3 && CrossesTerrace(g.hallCentre + (n.pos - g.hallCentre).normalized * (Mathf.Max(g.hallRadii.x, g.hallRadii.z) + kGreatMargin + 1f), n.pos)) continue;
                    // prefer nodes near the floor's level: their passages run in level, at floor height
                    // a rift: nodes on the ledge's side first (a passage from the far side comes round an end)
                    float sidePen = g.style == 1 && (n.pos.z - g.centre.z) * g.shear > 0f ? 60f : 0f;
                    cand.Add((d + 3f * Mathf.Abs(frame.Altitude(Attach(n)) - (g.floorAlt + 2f)) + sidePen, n));
                }
        cand.Sort((a, b) => a.d != b.d ? a.d.CompareTo(b.d) : (CellLess(a.n.cell, b.n.cell) ? -1 : 1));
        uint h = H(unchecked((uint)region.x), 0x51ED270Bu, unchecked((uint)region.y), seed ^ 0x3C6EF372u);
        int want = 3 + (int)(Salt(h, 30u, seed) % 3u);
        var into = new List<Prim>();
        if (terrace != null) into.AddRange(terrace);   // feedback C9: the chambers and pools (each by its own reach)
        if (g.style == 1) into.Add(RiftLedge(region));   // round 4: the rift's ledge
        var path = new List<Vector3>();
        int made = 0;
        foreach (var c in cand)
        {
            if (made >= want) break;
            var n = c.n;
            uint ph = TerrainNoise.Hash(h, CellHash(n.cell, seed), seed ^ 0x27D4EB2Fu);
            var L = MakeLook(ph, 0);
            float rMax = Mathf.Max(Mathf.Max(L.walk, 0.6f * L.R), L.R * (1f + L.modAmp + L.swell));
            // the rim point toward the node, at a height that puts the passage floor 0.6 m over the cavern floor
            float ex = (n.pos.x - g.hallCentre.x), ez = (n.pos.z - g.hallCentre.z);
            float m = Mathf.Sqrt(ex * ex + ez * ez);
            ex /= m; ez /= m;
            float rdir = 1f / Mathf.Sqrt((ex / g.hallRadii.x) * (ex / g.hallRadii.x) + (ez / g.hallRadii.z) * (ez / g.hallRadii.z));
            // its floor at the start: its radius there (not the largest it can reach, which put some entries 13 m up)
            float r0 = TunnelRadiusAt(L.R, L.modAmp, L.swell, L.n1, L.n2, L.walk, 0f);
            var start = new Vector3(g.hallCentre.x + ex * 0.92f * rdir, g.floorAlt + 0.6f + Mathf.Max(0f, -L.floorRatio) * r0, g.hallCentre.z + ez * 0.92f * rdir);
            if (g.style == 1)
            {
                // a rift: from the ledge. A node on the far side (beyond the chasm) is reached round the rift's end:
                // out along the ledge through the end wall, then on to the node
                start = new Vector3(Mathf.Clamp(n.pos.x, g.centre.x - 0.8f * g.radii.x, g.centre.x + 0.8f * g.radii.x), start.y, g.ledge.z);
                if ((n.pos.z - g.centre.z) * g.shear > 0f)
                {
                    float sx = n.pos.x >= g.centre.x ? 1f : -1f;
                    var end = new Vector3(g.centre.x + sx * (g.radii.x - 2f), start.y, g.ledge.z);
                    var via = new Vector3(g.centre.x + sx * (g.radii.x + 25f), start.y, g.ledge.z + (g.ledge.z - g.centre.z) * 1.5f);
                    MeanderPath(via, Attach(n), ph, 0.5f * meander, true, path);
                    path.Insert(0, end);
                    KeepPoolDry(path, n, L);
                    AddChain(path, 0f, L, false, into);
                    made++;
                    continue;
                }
            }
            MeanderPath(start, Attach(n), ph, 0.5f * meander, true, path);
            KeepPoolDry(path, n, L);   // a node a fall lands at keeps its pool's rim
            AddChain(path, 0f, L, false, into);
            made++;
        }
        // feedback C9: a terrace's top chamber gets a passage too, out of its back wall away from the staircase
        if (g.style == 3)
        {
            var t = TerraceShape(TerraceHash(region), region);
            Vector3 top = new Vector3(t.top.x - t.dir * kRampLanding, t.top.y, t.z);   // the landing's far end
            CaveNode best = default;
            float bd = float.MaxValue;
            int cxa = Mathf.FloorToInt(top.x / cellSize), cza = Mathf.FloorToInt(top.z / cellSize), cya = Mathf.FloorToInt(shellAlt / cellSize);
            for (int z = cza - 2; z <= cza + 2; z++)
                for (int y = cya - 1; y <= cya + 1; y++)
                    for (int x = cxa - 2; x <= cxa + 2; x++)
                    {
                        if (!TryGetNode(new Vector3Int(x, y, z), out var n) || n.sealedOff || n.absorbed || n.cavern) continue;
                        if ((n.pos.x - top.x) * t.dir > -2f) continue;   // beyond the top, uphill
                        if (CrossesTerrace(top - new Vector3(t.dir * (kGreatMargin + 3f), 0f, 0f), n.pos)) continue;
                        float d = (n.pos - top).magnitude;
                        if (d < bd) { bd = d; best = n; }
                    }
            if (bd < float.MaxValue)
            {
                uint ph = TerrainNoise.Hash(h, CellHash(best.cell, seed), seed ^ 0x2545F491u);
                var L = MakeLook(ph, 0);
                float rMax = Mathf.Max(Mathf.Max(L.walk, 0.6f * L.R), L.R * (1f + L.modAmp + L.swell));
                var start = new Vector3(top.x + t.dir * 2f, top.y + 0.6f + Mathf.Max(0f, -L.floorRatio) * TunnelRadiusAt(L.R, L.modAmp, L.swell, L.n1, L.n2, L.walk, 0f), top.z);
                MeanderPath(start, Attach(best), ph, 0.5f * meander, true, path);
                AddChain(path, 0f, L, false, into);
            }
        }
        // feedback C8: the fall - a stream passage from the nearest node above it down to a mouth high on the wall
        // over the (moved) lake: 0.9 of the radius toward fallDir, 0.65 of the height over the floor
        int fallStart = -1;
        if (g.hasFall)
        {
            float ex = g.fallDir.x, ez = g.fallDir.z;
            float rdir = 1f / Mathf.Sqrt((ex / g.radii.x) * (ex / g.radii.x) + (ez / g.radii.z) * (ez / g.radii.z));
            var mouth = new Vector3(g.centre.x + ex * 0.9f * rdir, g.floorAlt + 0.65f * g.Height, g.centre.z + ez * 0.9f * rdir);
            CaveNode best = default;
            float bd = float.MaxValue;
            foreach (var c in cand)
            {
                float alt = frame.Altitude(Attach(c.n));
                if (alt < mouth.y + 8f) continue;   // the source sits above the mouth: the stream runs down to it
                float d = new Vector2(c.n.pos.x - mouth.x, c.n.pos.z - mouth.z).magnitude;
                if (d < bd) { bd = d; best = c.n; }
            }
            if (bd < float.MaxValue)
            {
                uint ph = TerrainNoise.Hash(h, CellHash(best.cell, seed), seed ^ 0x165667B1u);
                var L = MakeLook(ph, 3);   // calm: R <= 7, no swell
                fallStart = into.Count;
                MeanderPath(Attach(best), mouth, ph, 0.5f * meander, true, path);
                AddChain(path, 0f, L, true, into);
            }
        }
        lock (_greatEntries) _greatFallStart[region] = fallStart;
        return into.ToArray();
    }

    readonly Dictionary<Vector2Int, int> _greatFallStart = new Dictionary<Vector2Int, int>();

    // Feedback C8: a great cavern's fall into its lake (the stream passage from its source down to the mouth, and
    // the fall from the mouth onto the water), world space; false if it has none.
    bool GreatFall(in GreatCavern g, out CaveStream st)
    {
        st = default;
        if (!g.hasFall) return false;
        var prims = GreatEntries(g.region);
        int start;
        lock (_greatEntries) if (!_greatFallStart.TryGetValue(g.region, out start)) start = -1;
        if (start < 0) return false;
        float half = Mathf.Sqrt(kGrooveR * kGrooveR - 0.5f * 0.5f);
        var pts = new List<Vector3>(); var widths = new List<float>(); var surf = new List<float>();
        for (int i = start; i < prims.Length; i++)
        {
            var P = prims[i];
            for (int k = i == start ? 0 : 1; k <= 1; k++)
            {
                Vector3 c = k == 0 ? P.a : P.b;
                float rad = TunnelRadiusAt(P.r, P.lake.y, P.lake.z, P.n1, P.n2, P.floorY, P.s0 + k * P.len);
                Vector3 w = Unwarped(c + P.up * (P.lake.x * rad - 0.1f), 1f);
                UpAlt(w, out _, out float wAlt);
                pts.Add(w); widths.Add(2f * half); surf.Add(wAlt);
            }
        }
        if (pts.Count < 2) return false;
        st.points = pts.ToArray(); st.width = widths.ToArray(); st.surface = surf.ToArray();
        Vector3 top = pts[pts.Count - 1];
        Vector3 bottom = new Vector3(top.x, g.lakeLevel, top.z) - g.fallDir * 2f;
        st.hasFall = true;
        st.fall = new CaveFall { top = top, bottom = bottom, width = widths[widths.Count - 1], pool = new Vector3(g.lakeCentre.x, g.lakeLevel + 0.1f, g.lakeCentre.z), poolRadius = 0f };
        return true;
    }

    void AddExplicitBasins(Vector3Int key, List<Prim> into)
    {
        if (explicitBasins.Length == 0) return;
        Vector3 lo = new Vector3(key.x, key.y, key.z) * cellSize, hi = lo + Vector3.one * cellSize;
        for (int i = 0; i < explicitBasins.Length; i++)
        {
            var e = explicitBasins[i];
            if (!frame.planet)
            {
                // flat: a key is a column, and the point's xz lies in it
                float dx = Mathf.Max(Mathf.Max(lo.x - e.prim.a.x, 0f), e.prim.a.x - hi.x);
                float dz = Mathf.Max(Mathf.Max(lo.z - e.prim.a.z, 0f), e.prim.a.z - hi.z);
                if (Mathf.Sqrt(dx * dx + dz * dz) < e.reachH + 1f) into.Add(e.prim);
            }
            else
            {
                Vector3 c = e.shellCentre;
                Vector3 dd = Vector3.Max(Vector3.Max(lo - c, c - hi), Vector3.zero);
                if (dd.magnitude < e.reach3) into.Add(e.prim);
            }
        }
    }

    // Test hook: an explicit basin's bed tilt and fall direction (degrees, basin frame), and its frame.
    internal bool BasinFall(int index, out float tilt, out int fallDeg, out Vector3 e1, out Vector3 e2)
    {
        tilt = 0f; fallDeg = 0; e1 = e2 = default;
        foreach (var b in explicitBasins)
            if (b.index == index) { tilt = b.prim.lake.x; fallDeg = b.prim.count; e1 = b.prim.e1; e2 = b.prim.e2; return true; }
        return false;
    }

    // Explicit basin `index` (into CaveSettings.lakeBasins): its rim centre
    // on the ground and (rx, depth, rz). False if it was not placed (no
    // ground, no surface on its axis, or degenerate radii).
    public bool TryGetBasin(int index, out Vector3 rimCentre, out Vector3 radiiDepth)
    {
        for (int i = 0; i < explicitBasins.Length; i++)
            if (explicitBasins[i].index == index)
            {
                rimCentre = explicitBasins[i].prim.a;
                radiiDepth = explicitBasins[i].prim.radii;
                return true;
            }
        rimCentre = radiiDepth = default;
        return false;
    }

    // ---- cliff mouths (Task 5) ----
    //
    // An entrance node (pEntrance) looks for a cliff foot in the UNCARVED
    // ground within reach: along 12 hashed rays from its radial line it
    // tracks the ground profile at 4 m spacing and takes a spot where the
    // ground drops >= 8 m over two steps onto gentle ground (<= 20 degrees
    // for the next two steps), confirmed by bisecting the face at 1.5 m and
    // 7.5 m above the foot (>= 55 degrees). The mouth tunnel starts just
    // outside the face along the face's normal, runs into the cliff (a
    // capsule chain, flat floor at the foot), then winds down to the node:
    // 1-3 bent legs, or up to 6 switchbacks where the drop is steep. The first
    // segment is open whatever the gate for `open` metres (it breaches the
    // face by construction), fading over 6 m into the crown gate, which keeps
    // the rest of the chain from breaking through thin roofs. Resolved once
    // per cell (cached under a lock, like hashed basins), so Sample never
    // searches.
    const float kMouthRMin = 3f, kMouthRMax = 6f, kMouthInRMax = 4.5f;
    const float kMouthFade = 6f;            // the open stretch fades into the crown gate over this many metres
    const float kMouthStep = 4f;            // ground profile spacing along a search ray
    const int kMouthRays = 12, kMouthTriesPerRay = 3;
    const float kCliffMinDrop = 8f;         // a cliff: at least this much height ...
    const float kCliffTan = 1.4281480f;     // ... at >= 55 degrees
    const float kGentleTan = 0.3639702f;    // the foot: ground <= 20 degrees
    const float kMouthPathTan = 0.7002075f; // the descent from the mouth stretch to the node winds to stay <= 35 degrees (walkable, 5d) ...
    const int kMouthMaxLegs = 6;            // ... in at most this many legs (switchbacks), each swinging
    const float kMouthMaxSwing = 45f;       // ... at most this far to the side; else no mouth
    const float kMouthDip = 0.0874887f;     // tan 5 degrees: the mouth stretch dips into the cliff
    const float kMouthFloorDrop = 0.3f;     // the mouth floor sits this far below the foot ground
    const float kMouthRoofRock = 4.2f;      // rock kept over the mouth stretch: top + detail + blend + 0.7 m

    bool mouthsOn;
    float mouthWarp, mouthWarpSetting;
    float mouthLo, mouthHi;    // altitude range the ground search covers
    float mouthReach;          // max tangential distance of a mouth axis point from its node's radial line
    float pGrotto;
    Vector2 grottoWidth, grottoHeight, grottoCavern, grottoCavernHeight;
    float[] grottoSettings;
    const float kGrottoMinCliff = 15f;

    sealed class MouthEntry
    {
        public bool ok;
        public Prim[] segs;
        public CaveMouth info;
        public float score;
    }

    readonly Dictionary<Vector3Int, MouthEntry> _mouths = new Dictionary<Vector3Int, MouthEntry>();

    void InitMouths(CaveSettings s)
    {
        mouthWarpSetting = s.mouthWarp;
        mouthWarp = Mathf.Clamp01(s.mouthWarp);
        grottoSettings = new[] { s.pGrotto, s.grottoWidth.x, s.grottoWidth.y, s.grottoHeight.x, s.grottoHeight.y,
                                 s.grottoCavern.x, s.grottoCavern.y, s.grottoCavernHeight.x, s.grottoCavernHeight.y };
        pGrotto = Mathf.Clamp01(s.pGrotto);
        grottoWidth = new Vector2(Mathf.Clamp(s.grottoWidth.x, 6f, 40f), Mathf.Clamp(s.grottoWidth.y, Mathf.Clamp(s.grottoWidth.x, 6f, 40f), 40f));
        grottoHeight = new Vector2(Mathf.Clamp(s.grottoHeight.x, 3f, 12f), Mathf.Clamp(s.grottoHeight.y, Mathf.Clamp(s.grottoHeight.x, 3f, 12f), 12f));
        grottoCavern = new Vector2(Mathf.Clamp(s.grottoCavern.x, 20f, 90f), Mathf.Clamp(s.grottoCavern.y, Mathf.Clamp(s.grottoCavern.x, 20f, 90f), 90f));
        grottoCavernHeight = new Vector2(Mathf.Clamp(s.grottoCavernHeight.x, 8f, 30f), Mathf.Clamp(s.grottoCavernHeight.y, Mathf.Clamp(s.grottoCavernHeight.x, 8f, 30f), 30f));
        mouthsOn = pEntrance > 0f && ground != null && bandLo <= bandHi;
        if (!mouthsOn) return;
        // Every point a mouth term can change lies within kMouthRMax + the
        // warp bound + wall detail + airCap of its axis (the cull and
        // LowerBound argument), so an axis point within mouthReach of its
        // node's radial line keeps that within the neighbourhood clearance
        // (the hashed basins' rule): no ring of extra cells is needed.
        mouthReach = HashedClearance - (kMouthRMax + airCap + warpBound + wallDetailAmp + carveBlend + 2f);
        if (mouthReach < 4f * kMouthStep) { mouthsOn = false; return; }
        mouthLo = haveGroundBounds ? groundLo - 4f : bandLo;
        mouthHi = haveGroundBounds ? groundHi + 4f : kSkyTopAlt - 50f;
        // the highest air a mouth can carve: its top over the highest foot, plus the cut-off
        skyHi = Mathf.Max(skyHi, mouthHi + Mathf.Max(1.6f * kMouthRMax, pGrotto > 0f ? grottoCavernHeight.y + 2f : 0f) + airCap + wallDetailAmp + 2f);
    }

    bool GroundSolid(Vector3 column, float alt) => ground.SampleUncarved(frame.AtAltitude(column, alt), 0f) > 0f;

    // The ground on `column` near `guess`: from the guess, up to the first
    // air (if the guess is in rock) or down to the first rock, in doubling
    // steps (1 .. 32 m), then bisected to <= 0.5 m (a profile at 4 m
    // spacing needs no more; most columns take 2-4 samples). False if
    // [lo, hi] holds no crossing on that side.
    bool TrackGround(Vector3 column, float guess, float lo, float hi, out float alt, float tol = 0.5f)
    {
        alt = guess;
        float a = Mathf.Clamp(guess, lo, hi), step = 1f, solid, air;
        if (GroundSolid(column, a))
        {
            while (true)
            {
                float b = a + step;
                if (b > hi) return false;
                if (!GroundSolid(column, b)) { solid = a; air = b; break; }
                a = b;
                step = Mathf.Min(2f * step, 32f);
            }
        }
        else
        {
            while (true)
            {
                float b = a - step;
                if (b < lo) return false;
                if (GroundSolid(column, b)) { solid = b; air = a; break; }
                a = b;
                step = Mathf.Min(2f * step, 32f);
            }
        }
        while (air - solid > tol)
        {
            float m = 0.5f * (solid + air);
            if (GroundSolid(column, m)) solid = m; else air = m;
        }
        alt = 0.5f * (solid + air);
        return true;
    }

    // Where the cliff face crosses altitude `alt` between distances xIn
    // (rock) and xOut (air) along the ray: bisected to ~1 cm.
    bool FaceAt(Vector3 origin, Vector3 dir, float xIn, float xOut, float alt, out float x)
    {
        x = xOut;
        if (!GroundSolid(origin + dir * xIn, alt) || GroundSolid(origin + dir * xOut, alt)) return false;
        for (int i = 0; i < 10; i++)
        {
            float m = 0.5f * (xIn + xOut);
            if (GroundSolid(origin + dir * m, alt)) xIn = m; else xOut = m;
        }
        x = 0.5f * (xIn + xOut);
        return true;
    }

    float Tangential(Vector3 p, in CaveNode n, Vector3 up)
    {
        Vector3 d = p - n.pos;
        return (d - up * Vector3.Dot(d, up)).magnitude;
    }

    // ---- building mouths ahead of time (fix round 1, review I1) ----
    //
    // A site search costs ~1300 uncarved ground samples (15-40 ms on the
    // biome world). Lookup builds a missing one synchronously -- the result
    // is the same whoever builds it, so that fallback is bit-identical -- but
    // the main thread is kept out of it: MayCarve never builds (it is
    // conservative for an unbuilt mouth), the chunk manager prefetches the
    // cells round the viewer (PrefetchMouths), the GPU atlas worker builds
    // the keys its batches wait for, and
    // one shared background worker builds whatever is queued. SyncBuilds and
    // MainThreadSyncBuilds count the fallbacks.

    // One worker for every network (re-review N1): a queue of (network, node)
    // under one static lock. A network stamps _lastWanted whenever it asks
    // for a mouth; the worker drops entries of a network nobody has asked for
    // in kStaleMs (a superseded network, e.g. while a slider is dragged in
    // Play), so live tuning never piles up threads or stale searches.
    const int kStaleMs = 250;
    static readonly object s_qLock = new object();
    static readonly Queue<(CaveNetwork net, CaveNode node)> s_queue = new Queue<(CaveNetwork, CaveNode)>();
    static Thread s_worker;
    static volatile bool s_unloading;   // set on domain unload: the worker stops at its next node
    static int s_unloadHooked;
    static int s_syncBuilds, s_mainSyncBuilds, s_mainThreadId;
    readonly HashSet<Vector3Int> _mouthQueued = new HashSet<Vector3Int>();   // guarded by s_qLock
    volatile int _lastWanted;

    // Site searches that ran on the calling thread because nothing had built
    // them yet (any thread except the GPU atlas worker) ...
    public static int SyncBuilds => s_syncBuilds;
    // ... and those on the main thread, whoever asked (the atlas's blocking
    // commit included); should stay ~0 (re-review N5). Counted once the main
    // thread is known (play mode, from RuntimeInitializeOnLoadMethod).
    public static int MainThreadSyncBuilds => s_mainSyncBuilds;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void CaptureMainThread() => s_mainThreadId = Thread.CurrentThread.ManagedThreadId;

    // True if the mouth of this entrance node's cell has been resolved (built
    // or rejected); never builds.
    bool MouthResolved(Vector3Int cell)
    {
        lock (_mouths) return _mouths.ContainsKey(cell);
    }

    // Queues a node's site search for the shared background worker (no-op
    // if it is resolved or queued already, or the node is not an entrance).
    void QueueMouth(in CaveNode n)
    {
        if (!mouthsOn || !n.entrance || MouthResolved(n.cell)) return;
        _lastWanted = Environment.TickCount;
        lock (s_qLock)
        {
            if (s_unloading || !_mouthQueued.Add(n.cell)) return;
            s_queue.Enqueue((this, n));
            if (Interlocked.Exchange(ref s_unloadHooked, 1) == 0)
                AppDomain.CurrentDomain.DomainUnload += (_, __) => StopMouthWorker();
            if (s_worker == null)
            {
                s_worker = new Thread(MouthWorker) { IsBackground = true, Name = "CaveMouths", Priority = System.Threading.ThreadPriority.BelowNormal };
                s_worker.Start();
            }
            else Monitor.Pulse(s_qLock);
        }
    }

    // The CaveGpuAtlas.StopWorker pattern (re-review N2): flag, wake, join briefly.
    static void StopMouthWorker()
    {
        Thread t;
        lock (s_qLock)
        {
            s_unloading = true;
            s_queue.Clear();
            Monitor.PulseAll(s_qLock);
            t = s_worker;
        }
        if (t != null && t != Thread.CurrentThread) t.Join(50);
    }

    // Drains the queue; exits after 2 s idle (the next QueueMouth restarts it).
    static void MouthWorker()
    {
        while (true)
        {
            CaveNetwork net;
            CaveNode n;
            lock (s_qLock)
            {
                if (s_queue.Count == 0 && !s_unloading) Monitor.Wait(s_qLock, 2000);
                if (s_queue.Count == 0 || s_unloading) { s_worker = null; return; }
                (net, n) = s_queue.Dequeue();
            }
            if (unchecked(Environment.TickCount - net._lastWanted) <= kStaleMs)
            {
                try { net.TryMouth(n, out _, false); }
                catch (ThreadAbortException) { throw; }
                catch (Exception e)
                {
                    // resolve it as "no mouth", so it is never queued again (re-review N3)
                    Debug.LogException(e);
                    lock (net._mouths) net._mouths[n.cell] = new MouthEntry();
                }
            }
            lock (s_qLock) net._mouthQueued.Remove(n.cell);
        }
    }

    // Queues every entrance node a key's list holds (its 3x3x3 cells); true
    // if all of them are resolved already.
    bool KeyMouthsReady(Vector3Int key)
    {
        bool ready = true;
        for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!TryGetNode(new Vector3Int(key.x + dx, key.y + dy, key.z + dz), out var n) || !n.entrance) continue;
                    if (MouthResolved(n.cell)) continue;
                    ready = false;
                    QueueMouth(n);
                }
        return ready;
    }

    // Prefetch: queues the mouths of every key within `radius` cells of p's
    // neighbourhood key (the 3x3x3 cells of each), nearest first. Returns
    // true once all are resolved. Cheap (hashing only) when they are; call it
    // when the viewer moves to a new cell.
    public bool PrefetchMouths(Vector3 p, int radius)
    {
        if (!mouthsOn) return true;
        UpAlt(p, out Vector3 up, out float alt);
        var k = NeighbourhoodKey(p, up, alt);
        bool ready = true;
        int r = radius + 1;
        for (int ring = 0; ring <= r; ring++)
            for (int dz = -ring; dz <= ring; dz++)
                for (int dy = -ring; dy <= ring; dy++)
                    for (int dx = -ring; dx <= ring; dx++)
                    {
                        if (Mathf.Max(Mathf.Abs(dx), Mathf.Max(Mathf.Abs(dy), Mathf.Abs(dz))) != ring) continue;
                        if (!TryGetNode(new Vector3Int(k.x + dx, k.y + dy, k.z + dz), out var n) || !n.entrance) continue;
                        if (MouthResolved(n.cell)) continue;
                        ready = false;
                        QueueMouth(n);
                    }
        return ready;
    }

    // True once the mouth of this node is resolved; queues it otherwise (for
    // callers that wait, e.g. the lab's site list).
    public bool MouthReady(in CaveNode n)
    {
        if (!mouthsOn || !n.entrance || MouthResolved(n.cell)) return true;
        QueueMouth(n);
        return false;
    }

    [ThreadStatic] static bool t_background;   // the atlas worker: its builds are not main-thread fallbacks
    [ThreadStatic] static bool t_peekOnly;     // MayCarve's unready path: take resolved mouths only, never build

    bool TryMouth(in CaveNode n, out MouthEntry m)
    {
        if (t_peekOnly)
        {
            m = null;
            if (!mouthsOn || !n.entrance) return false;
            lock (_mouths) return _mouths.TryGetValue(n.cell, out m) && m.ok;
        }
        return TryMouth(n, out m, !t_background);
    }

    bool TryMouth(in CaveNode n, out MouthEntry m, bool countSync)
    {
        m = null;
        if (!mouthsOn || !n.entrance) return false;
        lock (_mouths)
        {
            if (_mouths.TryGetValue(n.cell, out var hit)) { m = hit; return hit.ok; }
        }
        if (countSync) Interlocked.Increment(ref s_syncBuilds);
        if (s_mainThreadId != 0 && Thread.CurrentThread.ManagedThreadId == s_mainThreadId) Interlocked.Increment(ref s_mainSyncBuilds);
        var e = BuildMouth(n);
        lock (_mouths)
        {
            if (_mouths.Count > 65536) _mouths.Clear();
            _mouths[n.cell] = e;
        }
        m = e;
        return e.ok;
    }

    MouthEntry BuildMouth(in CaveNode n)
    {
        var best = new MouthEntry();
        Vector3 up = frame.Up(n.pos);
        if (!FindGround(n.pos, mouthLo, mouthHi, 4f, out float h0)) return best;
        CaveSdf.Basis(up, out Vector3 t1, out Vector3 t2);
        int steps = Mathf.FloorToInt(mouthReach / kMouthStep) + 2;   // two more: the foot's gentle ground
        var h = new float[steps + 1];
        float rot = U01(Salt(n.hash, 70u, seed)) * (2f * Mathf.PI / kMouthRays);
        for (int k = 0; k < kMouthRays; k++)
        {
            float ang = rot + k * (2f * Mathf.PI / kMouthRays);
            Vector3 dir = t1 * Mathf.Cos(ang) + t2 * Mathf.Sin(ang);
            h[0] = h0;
            int valid = 0;
            for (int i = 1; i <= steps; i++)
            {
                if (!TrackGround(n.pos + dir * (i * kMouthStep), h[i - 1], mouthLo, mouthHi, out h[i])) break;
                valid = i;
            }
            int tries = 0;
            for (int i = 2; i + 2 <= valid && tries < kMouthTriesPerRay; i++)
            {
                float foot = h[i];
                if (h[i - 2] - foot < kCliffMinDrop) continue;
                if (Mathf.Abs(h[i + 1] - foot) > kGentleTan * kMouthStep || Mathf.Abs(h[i + 2] - h[i + 1]) > kGentleTan * kMouthStep) continue;
                tries++;
                var c = CliffMouth(n, up, dir, h, i);
                if (c != null && (!best.ok || c.score > best.score)) best = c;
                if (c != null) break;   // the first cliff foot on this ray
            }
        }
        return best;
    }

    // The mouth at the foot candidate h[i] on the ray `dir` (h: the ground
    // profile from the node's radial line), or null if the face is not
    // steep, faces away from the ray, the roof over the mouth stretch is too
    // thin, the tunnel to the node too steep, or the chain out of reach. The
    // mouth stretch enters along the face's own normal (from the ground's
    // gradient), so it never runs along a face behind a thin wall.
    MouthEntry CliffMouth(in CaveNode n, Vector3 up, Vector3 dir, float[] h, int i)
    {
        float foot = h[i];
        float xOut = i * kMouthStep, xIn = (i - 2) * kMouthStep;
        float zLo = foot + 1.5f, zHi = foot + kCliffMinDrop - 0.5f;
        if (!FaceAt(n.pos, dir, xIn, xOut, zLo, out float xLo) || !FaceAt(n.pos, dir, xIn, xOut, zHi, out float xHi)) return null;
        if (xLo - xHi > (zHi - zLo) / kCliffTan) return null;   // flatter than 55 degrees (along the ray: conservative)

        // the face's outward normal in the tangent plane: minus the uncarved
        // density's horizontal gradient at the face (rock is positive)
        Vector3 side = Vector3.Cross(up, dir).normalized;
        Vector3 fp = n.pos + dir * xLo;
        const float e = 0.5f;
        float gd = ground.SampleUncarved(frame.AtAltitude(fp + dir * e, zLo), 0f) - ground.SampleUncarved(frame.AtAltitude(fp - dir * e, zLo), 0f);
        float gs = ground.SampleUncarved(frame.AtAltitude(fp + side * e, zLo), 0f) - ground.SampleUncarved(frame.AtAltitude(fp - side * e, zLo), 0f);
        Vector3 nrm = -(dir * gd + side * gs);
        if (nrm.sqrMagnitude < 1e-12f) return null;
        nrm.Normalize();
        if (Vector3.Dot(nrm, dir) < 0.5f) return null;            // the face does not face the ray's way

        uint hs = n.hash;
        float rWant = Mathf.Lerp(kMouthRMin, kMouthRMax, U01(Salt(hs, 71u, seed)));
        // The lowest ground inside the face along -nrm, over the open
        // stretch past where a 55-degree face has climbed above the mouth's
        // roof (nearer the face the opening simply cuts the face): the cliff
        // top must not be a thin fin the open stretch breaks through.
        float depthMax = 0.7f * (1.6f * kMouthRMax + roofMin) + 4f + kMouthFade;
        float roof = float.MaxValue, guess = h[i - 2];
        for (float d = 0.7f * (1.6f * rWant + kMouthRoofRock); d <= depthMax; d += kMouthStep)
        {
            if (!TrackGround(fp - nrm * d, guess, mouthLo, mouthHi, out float hr)) return null;
            roof = Mathf.Min(roof, hr);
            guess = hr;
        }
        float cliff = roof - foot;
        float r = Mathf.Min(rWant, (cliff - kMouthRoofRock) / 1.6f);
        if (r < kMouthRMin) return null;

        // the foot ground just in front of the face, to ~5 cm: the mouth floor's reference
        if (!TrackGround(fp + nrm * 2f, foot, mouthLo, mouthHi, out foot, 0.05f)) return null;
        float ext = mouthWarp * warpBound + 2f;                      // start this far outside the face
        float floorAlt = foot - kMouthFloorDrop;
        // Carve, MayCarve and the GPU return dBase below bandLo: a mouth
        // there would be listed but never carved (review M1)
        if (floorAlt - kMouthRMax - wallDetailAmp - carveBlend < bandLo) return null;
        float axisAlt, open, alt1 = 0f, wf = 0f, rad1;
        Vector3 p0, p1 = default;
        Prim cav = default;
        float rG = 0f, wfG = 0f, alt1G = 0f;
        Vector3 p1G = default;
        bool grotto = pGrotto > 0f && cliff >= kGrottoMinCliff && U01(Salt(hs, 94u, seed)) < pGrotto
                      && TryGrotto(n, up, fp, nrm, floorAlt, ext, roof, hs, out cav, out rG, out wfG, out p1G, out alt1G);
        if (grotto) { r = rG; wf = wfG; p1 = p1G; alt1 = alt1G; }   // review C1: only on success
        else wf = 0f;
        if (grotto)
        {
            // the opening: a wide, low flat-floored section from outside the
            // face to the cavern's centre, open (g = 1) all the way in
            axisAlt = floorAlt + kFloorFrac * r;
            p0 = fp + nrm * ext;
            // open (g = 1) only to the cavern's front, the part the roof probe
            // covers (review I1); inside the cavern the crown gate takes over
            open = ext + Mathf.Max(4f, Vector3.Dot(fp - cav.a, nrm) - cav.radii.x);
            // the opening flares toward the cavern's centre, so its roof
            // rises into the cavern before the cavern's underside curves up
            // at its front edge (no thin rock sheet between the two)
            rad1 = Mathf.Max(r, Mathf.Min(0.7f * cav.radii.y, 0.8f * cav.radii.z / wf));
            // and its axis rises with it, so its flat floor (axis - 0.6 r)
            // runs level from the foot to 0.5 m above the cavern floor
            alt1 = (floorAlt - 1f) + kFloorFrac * rad1 + 0.5f;
        }
        else
        {
            axisAlt = floorAlt + kFloorFrac * r;
            open = ext + 0.7f * (1.6f * r + roofMin) + 4f;           // a 55-degree face is rock above the crown from here in
            float l1 = open + kMouthFade;
            alt1 = axisAlt - l1 * kMouthDip;
            p0 = fp + nrm * ext; p1 = fp - nrm * (l1 - ext);         // tangent-plane positions (altitude set below)
            rad1 = -1f;
        }
        float x1 = Tangential(p1, n, up);
        if (x1 < kMouthStep) return null;                            // the node sits under the mouth stretch
        Vector3 nEnd = Attach(n);
        float altN = frame.Altitude(nEnd);

        // The descent from the mouth stretch to the node: 1-3 gently bent
        // legs where the straight run is shallow enough (<= 40 degrees), else
        // switchbacks: legs swinging alternately to either side of the run,
        // so the path is long enough for 40 degrees. Altitudes follow the
        // path's horizontal length, so every leg has the same slope.
        float drop = Mathf.Abs(alt1 - altN), need = drop / kMouthPathTan;
        int legs;
        float swing;
        bool zigzag = need > x1;
        if (!zigzag)
        {
            legs = 1 + (int)(Salt(hs, 72u, seed) % 3u);
            swing = 0.25f * x1;
        }
        else
        {
            float extra = Mathf.Sqrt(need * need - x1 * x1);   // the sideways travel the path needs
            legs = Mathf.Clamp(Mathf.CeilToInt(extra / 60f) + 1, 2, kMouthMaxLegs);
            swing = extra / (2f * (legs - 1));
            if (swing > kMouthMaxSwing) return null;
        }
        int nseg = 1 + legs;
        int np = nseg + 1;
        var pts = new Vector3[np];
        var rad = new float[np];
        var share = new float[np];
        float rIn = Mathf.Min(r, Mathf.Lerp(kMouthRMin, kMouthInRMax, U01(Salt(hs, 76u, seed))));
        pts[0] = frame.AtAltitude(p0, axisAlt);
        rad[0] = r; rad[1] = rad1 > 0f ? rad1 : Mathf.Lerp(r, rIn, 0.5f);
        share[0] = share[1] = mouthWarp;
        Vector3 run = n.pos - p1;
        run -= up * Vector3.Dot(run, up);
        Vector3 bend = Vector3.Cross(up, run).normalized;
        float side0 = (Salt(hs, 77u, seed) & 1u) == 0u ? 1f : -1f;
        // horizontal positions first (pts[1 .. np-1]), then altitudes by path length
        var flat = new Vector3[np];
        flat[1] = p1;
        for (int k = 1; k < legs; k++)
        {
            float f = k / (float)legs;
            float lat = zigzag ? ((k & 1) == 1 ? side0 : -side0) * swing
                               : (U01(Salt(hs, 73u + (uint)k, seed)) * 2f - 1f) * swing;
            flat[1 + k] = p1 + run * f + bend * lat;
        }
        flat[np - 1] = n.pos;
        float total = 0f;
        var cum = new float[np];
        for (int k = 2; k < np; k++)
        {
            Vector3 d = flat[k] - flat[k - 1];
            total += (d - up * Vector3.Dot(d, up)).magnitude;
            cum[k] = total;
        }
        if (drop > kCliffTan * Mathf.Max(total, 1e-3f)) return null;   // still steeper than 55 degrees
        pts[1] = frame.AtAltitude(p1, alt1);
        for (int k = 2; k < np - 1; k++)
        {
            float f = cum[k] / total;
            pts[k] = frame.AtAltitude(flat[k], Mathf.Lerp(alt1, altN, f));
            rad[k] = rIn;
            share[k] = Mathf.Lerp(mouthWarp, 1f, f);
        }
        pts[np - 1] = nEnd;
        rad[np - 1] = rIn;
        share[np - 1] = 1f;
        for (int k = 0; k < np; k++)
            if (Tangential(pts[k], n, up) > mouthReach) return null;
        if (grotto && Tangential(pts[0], n, up) + r * wf - kMouthRMax > mouthReach) return null;
        if (grotto)
        {
            // From the grotto cavern the way on drops through its floor in a
            // vertical shaft first, so the descent meets the flat floor
            // square on: a shallow leg left a thin floor wedge whose tip broke
            // off into a floating speck (Grotto_OpensIntoCavern).
            float cavFloor = cav.a.y + cav.floorY;   // flat frame; on the planet use the altitude
            if (frame.planet) cavFloor = frame.Altitude(cav.a) + cav.floorY;
            Vector3 shaft = frame.AtAltitude(p1, cavFloor - 2f * rIn);
            var pts2 = new Vector3[np + 1]; var rad2 = new float[np + 1]; var sh2 = new float[np + 1];
            for (int k = 0, j = 0; k < np; k++, j++)
            {
                pts2[j] = pts[k]; rad2[j] = rad[k]; sh2[j] = share[k];
                if (k == 1) { j++; pts2[j] = shaft; rad2[j] = rIn; sh2[j] = share[1]; }
            }
            pts = pts2; rad = rad2; share = sh2;
            np++; nseg++;
        }

        var segs = new Prim[nseg + (grotto ? 1 : 0)];
        float arc = 0f;
        for (int k = 0; k < nseg; k++)
        {
            Vector3 a = pts[k], b = pts[k + 1];
            float len = (b - a).magnitude;
            segs[k] = new Prim
            {
                kind = kMouth, a = a, b = b, up = frame.Up((a + b) * 0.5f),
                r = rad[k], y1 = rad[k + 1], n1 = share[k], n2 = share[k + 1], s0 = arc, len = len,
                lake = k == 0 ? new Vector3(open, wf, 0f) : Vector3.zero,
            };
            if (k == 0)
            {
                segs[k].e2 = nrm;
                segs[k].radii = new Vector3(ext, 1f, 0f);
            }
            if (k == 0 && wf > 1f)
            {
                Vector3 dh = b - a;
                dh -= segs[k].up * Vector3.Dot(dh, segs[k].up);
                segs[k].e1 = Vector3.Cross(segs[k].up, dh).normalized;   // the wide section's side axis
            }
            arc += len;
        }
        if (grotto) segs[nseg] = cav;
        return new MouthEntry
        {
            ok = true, segs = segs,
            // a taller cliff, then fewer switchbacks
            score = Mathf.Min(cliff, 40f) - 2f * (legs - 1),
            info = new CaveMouth
            {
                face = frame.AtAltitude(fp, axisAlt), outward = nrm,
                start = pts[0], inner = pts[1], radius = r, floorAlt = floorAlt, cliffHeight = cliff,
                openLength = open, warpShare = mouthWarp, segments = nseg,
                grotto = grotto, width = grotto ? 2f * r * wf : 2f * r, height = grotto ? 1.6f * r : 1.6f * r,
                entryDepth = grotto ? Mathf.Max(0f, Vector3.Dot(fp - cav.a, nrm) - cav.radii.x) : 0f,
                cavernCentre = grotto ? cav.a : Vector3.zero, cavernRadii = grotto ? cav.radii : Vector3.zero,
            },
        };
    }

    // A grotto behind the face (Task 5c): a wide, low opening (rh = its
    // half-height-ish radius, wf = width / height factor) and a large,
    // flattened cavern whose front lies 10-25 m in, floor 1 m below the
    // opening's. The cavern needs roofMin + roofBand + 1 m of rock over its
    // top (8 points round it and the centre), else it is made lower and
    // smaller once, else no grotto. Its whole extent must stay in reach.
    bool TryGrotto(in CaveNode n, Vector3 up, Vector3 fp, Vector3 nrm, float floorAlt, float ext, float cliffTop, uint hs,
                   out Prim cav, out float rh, out float wf, out Vector3 start, out float startAlt)
    {
        cav = default; start = default; startAlt = 0f;
        float H = Mathf.Lerp(grottoHeight.x, grottoHeight.y, U01(Salt(hs, 96u, seed)));
        rh = H / 1.6f;                                              // flat floor at axis - 0.6 rh: height 1.6 rh
        wf = 0.5f * Mathf.Lerp(grottoWidth.x, grottoWidth.y, U01(Salt(hs, 95u, seed))) / rh;
        if (wf < 1.01f) wf = 1.01f;
        float dIn = Mathf.Lerp(10f, 25f, U01(Salt(hs, 97u, seed)));
        float D = Mathf.Lerp(grottoCavern.x, grottoCavern.y, U01(Salt(hs, 98u, seed)));
        float Hc = Mathf.Lerp(grottoCavernHeight.x, grottoCavernHeight.y, U01(Salt(hs, 99u, seed)));
        Vector3 side = Vector3.Cross(up, nrm).normalized;
        // Review I1: the opening is ungated, so its whole footprint needs
        // roofMin + detail of rock over its top: probed every 4 m from where
        // a 55-degree face has climbed over the opening, to the cavern's
        // front, at the centre and +-0.8 of the half-width.
        {
            float need = floorAlt + H + roofMin + wallDetailAmp + 1f, hw = rh * wf, guessO = cliffTop;
            for (float d = 0.7f * (H + roofMin + wallDetailAmp); d <= dIn + 2f; d += 4f)
                for (int k = -1; k <= 1; k++)
                {
                    if (!TrackGround(fp - nrm * d + side * (0.8f * hw * k), guessO, mouthLo, mouthHi, out float g) || g < need) return false;
                    guessO = g;
                }
        }
        for (int attempt = 0; attempt < 2; attempt++)
        {
            float rx = 0.425f * D, rz = 0.5f * D, ry = Hc / 1.55f;
            float cavFloor = floorAlt - 1f, top = cavFloor + Hc;
            Vector3 ch = fp - nrm * (dIn + rx);
            bool ok = Tangential(ch, n, up) + Mathf.Max(rx, rz) - kMouthRMax <= mouthReach;
            float guess = cliffTop;
            for (int k = 0; k < 9 && ok; k++)
            {
                float ang = k * (Mathf.PI / 4f);
                Vector3 q = k == 0 ? ch : ch + (nrm * Mathf.Cos(ang) * rx + side * Mathf.Sin(ang) * rz) * 0.75f;
                ok = TrackGround(q, guess, mouthLo, mouthHi, out float g) && g >= top + roofMin + roofBand + 1f;
                if (ok) guess = g;
            }
            if (ok)
            {
                Vector3 c = frame.AtAltitude(ch, cavFloor + 0.55f * ry);
                Vector3 cu = frame.Up(c);
                Vector3 e1 = -nrm;
                e1 -= cu * Vector3.Dot(e1, cu);
                e1.Normalize();
                cav = new Prim
                {
                    kind = kGrotto, a = c, b = c + new Vector3(0.85f * ry, 0f, 0f), up = cu, e1 = e1, e2 = Vector3.Cross(e1, cu),
                    radii = new Vector3(rx, ry, rz), floorY = -0.55f * ry, lake = Vector3.zero,
                    n1 = Mathf.Floor(U01(Salt(hs, 100u, seed)) * 997f),
                };
                start = ch;
                startAlt = cavFloor + kFloorFrac * rh + 1f;
                return true;
            }
            Hc = grottoCavernHeight.x;
            D = Mathf.Max(grottoCavern.x, 0.7f * D);
        }
        return false;
    }

    // The cliff mouth of an entrance node, if it found a cliff foot in reach
    // (always false without the ground or with pEntrance = 0).
    public bool TryGetMouth(in CaveNode n, out CaveMouth mouth)
    {
        mouth = default;
        if (!TryMouth(n, out var m)) return false;
        mouth = m.info;
        return true;
    }

    // The point x whose warped position, at `share` of the cave warp, is
    // `target` (fixed-point iteration; the warp is a contraction): the axis
    // of a warped primitive as it lies in the world. A skylight's axis has
    // share 1, a mouth's first segment CaveMouth.warpShare. Tests and the lab
    // walk these to check an opening really breaches.
    public Vector3 Unwarped(Vector3 target, float share)
    {
        Vector3 x = target;
        if (warpAmp <= 0f || share <= 0f) return x;
        for (int i = 0; i < 10; i++)
        {
            UpAlt(x, out Vector3 up, out float alt);
            var c = Lookup(NeighbourhoodKey(x, up, alt));
            Vector3 pr = x - c.frame.origin;
            Vector3 w = Warp(pr, up, 0f, c.frame) - pr;
            x = target - w * share;
        }
        return x;
    }

    // True if this network was built from exactly these settings, frame and
    // (with basins or mouths) ground.
    public bool Matches(CaveSettings s, CaveFrame f) => Matches(s, f, ground);

    public bool Matches(CaveSettings s, CaveFrame f, ICaveGround g)
    {
        if (f.planet != frame.planet || f.center != frame.center || f.radius != frame.radius) return false;
        if (unchecked((uint)s.seed) != seed || Mathf.Max(1f, s.cellSize) != cellSize || s.shellAlt != shellAlt) return false;
        if (Mathf.Clamp01(s.pStream) != pStream) return false;
        if (s.pExtraEdge != pExtraEdge || s.pRiver != pRiver || s.pCavern != pCavern || s.pLake != pLake
            || s.pEntrance != pEntrance || s.pSkylight != pSkylight) return false;
        if (!GreatSettingsMatch(s)) return false;
        if (!CrystalSettingsMatch(s)) return false;
        if (s.roofMin != roofMin || Mathf.Max(1e-3f, s.roofBand) != roofBand || s.gateLift != gateLift
            || Mathf.Max(0f, s.carveBlend) != carveBlend || Mathf.Max(0f, s.warpAmp) != warpAmp
            || s.warpFreq != warpFreq || Mathf.Max(0f, s.wallDetailAmp) != wallDetailAmp) return false;
        if (Mathf.Clamp(s.rockBlocks, 0f, 0.6f) != rockBlocks || Mathf.Max(0.5f, s.rockBevel) != rockBevel
            || Mathf.Max(1, Mathf.RoundToInt(cellSize / Mathf.Max(2f, s.rockCell))) != rockN) return false;
        if (s.tunnels != tunnels) return false;
        if (Mathf.Clamp(s.nodeDropout, 0f, 0.6f) != nodeDropout || Mathf.Max(0f, s.drainageRelief) != drainageRelief) return false;
        if (Mathf.Max(2f, s.speleoCell) != speleoCell || Mathf.Clamp01(s.speleoDensity) != speleoDensity
            || Mathf.Clamp01(s.pStalagmite) != pStalagmite || Mathf.Clamp(s.pBoulder, 0f, 0.3f) != pBoulder) return false;
        if (!TunnelSettingsMatch(s)) return false;
        if ((s.NeedsGround ? g : null) != ground) return false;
        if (s.mouthWarp != mouthWarpSetting) return false;
        if (s.pGrotto != grottoSettings[0] || s.grottoWidth.x != grottoSettings[1] || s.grottoWidth.y != grottoSettings[2]
            || s.grottoHeight.x != grottoSettings[3] || s.grottoHeight.y != grottoSettings[4] || s.grottoCavern.x != grottoSettings[5]
            || s.grottoCavern.y != grottoSettings[6] || s.grottoCavernHeight.x != grottoSettings[7] || s.grottoCavernHeight.y != grottoSettings[8]) return false;
        if (ground != null && groundVersion != TerrainTuning.Version) return false;   // the ground may have been edited: re-resolve the rims
        if (s.hydrology != hydrologyRef || s.carveRivers != carveRiversSetting || (s.hydrology != null && s.hydrology.version != hydrologyVersion)) return false;   // water Task 13
        if (s.pLakeBasin != pLakeBasinSetting || s.basinRadius != basinRadiusSetting || s.basinDepth != basinDepthSetting
            || s.basinFlatFloor != basinFlatSetting || s.basinFloorNoise != basinNoiseSetting || s.basinWarp != basinWarpSetting) return false;
        int nb = s.lakeBasins != null ? s.lakeBasins.Count : 0;
        if (nb != basinDescs.Length) return false;
        for (int i = 0; i < nb; i++)
        {
            var a = s.lakeBasins[i]; var b = basinDescs[i];
            if (a.position != b.position || a.radii != b.radii || a.depth != b.depth || a.yaw != b.yaw
                || a.flatFloor != b.flatFloor || a.floorNoise != b.floorNoise) return false;
        }
        if (s.levels == null || s.levels.Length == 0) return levels.Length == 1 && levels[0] == s.shellAlt;
        if (s.levels.Length != levels.Length) return false;
        for (int i = 0; i < levels.Length; i++) if (s.levels[i] != levels[i]) return false;
        return true;
    }

    // Altitude range outside which nothing can carve: [BandLow, SkyTop].
    public float BandLow => bandLo;
    public float BandHigh => bandHi;
    public float ShellAltitude => shellAlt;
    public float SkyTop => skyHi;
    // The carve's air cut-off: AirSdf returns this when no cave is near.
    public float AirCap => airCap;

    // ---- frame helpers ----

    void UpAlt(Vector3 p, out Vector3 up, out float alt)
    {
        if (!frame.planet) { up = Vector3.up; alt = p.y; return; }
        up = frame.Up(p);
        alt = frame.Altitude(p);
    }

    // The lattice cell holding p moved along its up axis to shellAlt: the
    // centre of p's neighbourhood. Flat: one key per cell column.
    Vector3Int NeighbourhoodKey(Vector3 p, Vector3 up, float alt)
    {
        Vector3 q = p + up * (shellAlt - alt);
        float inv = 1f / cellSize;
        return new Vector3Int(Mathf.FloorToInt(q.x * inv), Mathf.FloorToInt(q.y * inv), Mathf.FloorToInt(q.z * inv));
    }

    // ---- key frames (origin-relative evaluation) ----

    // Noise channels per key (CaveNoiseGpu, mirrored by DensityCaves.hlsl):
    // 0..5 the warp (axis j, octave o at 2 j + o), 6..8 the wall-detail
    // octaves, 9 the planet frame (f = O - centre, k = |O - centre|^2 - R^2;
    // zero in the flat world).
    internal const int kNoiseChans = 10;

    internal sealed class KeyFrame
    {
        public Vector3 origin;
        public Vector3Int key;   // rock blocks: world-anchored cells at key * rockN + local cell
        public readonly CaveNoiseGpu[] ch = new CaveNoiseGpu[kNoiseChans];

        public void CopyFrom(KeyFrame o)
        {
            origin = o.origin;
            key = o.key;
            Array.Copy(o.ch, ch, kNoiseChans);
        }
    }

    // The key's cell centre: exact for integer cellSize, and computed the
    // same way (correctly rounded) by DensityCaves.hlsl in any case.
    Vector3 KeyOrigin(Vector3Int key)
        => new Vector3((key.x + 0.5f) * cellSize, (key.y + 0.5f) * cellSize, (key.z + 0.5f) * cellSize);

    static readonly Vector3[] kWarpAxisOffset = { Vector3.zero, new Vector3(31.7f, 0f, 0f), new Vector3(0f, 0f, 47.3f) };

    static Vector3 OctaveOffset(int o) => new Vector3(o * 13.1f, o * 7.7f, -o * 5.3f);

    // The noise input at world point W = O + x is W k + c. Its world part
    // O k + c is split in double into an integer lattice base and a
    // fraction, so the float part (fraction + x k) stays a few units: full
    // float precision anywhere in the world, and neighbouring keys agree to
    // ~1e-7 noise units where they meet (the float part, fraction + x k,
    // still rounds at its own size: up to ~3e-5 noise units, ~1e-4 m on the
    // walls, for flat-world points 600+ m above the shell key).
    static CaveNoiseGpu Chan(Vector3 o, float k, Vector3 c)
    {
        double bx = (double)o.x * k + c.x, by = (double)o.y * k + c.y, bz = (double)o.z * k + c.z;
        double ix = Math.Floor(bx), iy = Math.Floor(by), iz = Math.Floor(bz);
        return new CaveNoiseGpu
        {
            ix = (int)ix, iy = (int)iy, iz = (int)iz,
            fx = (float)(bx - ix), fy = (float)(by - iy), fz = (float)(bz - iz), k = k,
        };
    }

    void BuildFrame(Vector3Int key, KeyFrame f)
    {
        Vector3 o = KeyOrigin(key);
        f.origin = o;
        f.key = key;
        float fo = 1f;
        for (int oct = 0; oct < 2; oct++)
        {
            float k = warpFreq * fo;
            for (int j = 0; j < 3; j++) f.ch[2 * j + oct] = Chan(o, k, kWarpAxisOffset[j] * fo + OctaveOffset(oct));
            fo *= 2.02f;
        }
        const float inv = 1f / kDetailWavelength;
        fo = 1f;
        for (int oct = 0; oct < 3; oct++)
        {
            f.ch[6 + oct] = Chan(o, inv * fo, OctaveOffset(oct));
            fo *= 2.02f;
        }
        var pc = default(CaveNoiseGpu);
        if (frame.planet)
        {
            double x = (double)o.x - frame.center.x, y = (double)o.y - frame.center.y, z = (double)o.z - frame.center.z;
            double r = frame.radius;
            pc.fx = (float)x; pc.fy = (float)y; pc.fz = (float)z;
            pc.k = (float)(x * x + y * y + z * z - r * r);
        }
        f.ch[9] = pc;
    }

    static Prim Rel(Prim P, Vector3 o)
    {
        P.a -= o;
        P.b -= o;
        return P;
    }

    // ---- per-node shape (all hash-derived, so identical wherever the node sits) ----

    // Local frame of a node: up, plus a tangent basis turned by a hashed yaw.
    public void NodeBasis(in CaveNode n, out Vector3 e1, out Vector3 up, out Vector3 e2)
    {
        up = frame.Up(n.pos);
        CaveSdf.Basis(up, out Vector3 t1, out Vector3 t2);
        float yaw = U01(Salt(n.hash, 40u, seed)) * (2f * Mathf.PI);
        // Task 8C: a cavern lies along its trunk passage (the drainage link), +-15 degrees
        if (n.cavern && TryPrimary(n.cell, out var target) && target != n.cell && TryGetNode(target, out var tn))
        {
            Vector3 d = tn.pos - n.pos;
            float dx = Vector3.Dot(d, t1), dz = Vector3.Dot(d, t2);
            if (dx * dx + dz * dz > 1f) yaw = Mathf.Atan2(dz, dx) + (U01(Salt(n.hash, 40u, seed)) - 0.5f) * 0.5235988f;
        }
        float c = Mathf.Cos(yaw), s = Mathf.Sin(yaw);
        e1 = t1 * c + t2 * s;
        e2 = t2 * c - t1 * s;
    }

    // Lake basin depth (m) of a lake cavern; the water level is floorAlt - 0.4.
    public float LakeDepth(in CaveNode n) => Mathf.Lerp(kLakeDepthMin, kLakeDepthMax, U01(Salt(n.hash, 41u, seed)));

    Vector3 Attach(in CaveNode n) => n.cavern ? frame.AtAltitude(n.pos, n.floorAlt + kCavernAttachLift) : n.pos;

    Prim MakeCavern(in CaveNode n)
    {
        NodeBasis(n, out Vector3 e1, out Vector3 up, out Vector3 e2);
        var p = new Prim { kind = kCavern, a = n.pos, up = up, e1 = e1, e2 = e2, radii = n.radii };
        p.floorY = n.floorAlt - levels[n.level];
        // The lake bowl: an ellipsoid centred 0.6 depth above the floor with
        // a 1.6 depth vertical radius (bottom still `depth` under the floor),
        // so its wall meets the floor at ~35 degrees, not vertically at its
        // equator, where the floor's edge overhung the bowl and the wall
        // detail broke specks off it (Task 6 floater rule). Plan radii x
        // 1.08 keep the shoreline where it was.
        p.lake = n.lake ? new Vector3(kLakeFrac * 1.08f * n.radii.x, 1.6f * LakeDepth(n), kLakeFrac * 1.08f * n.radii.z) : Vector3.zero;
        // Task 5d: a slab ceiling along a bedding plane (b - a = (ceiling, 0, 0), local y)
        float slabTop = n.radii.y * Mathf.Lerp(0.5f, 0.9f, U01(Salt(n.hash, 13u, seed)));
        // Task 8B: 40 % of the caverns without a lake get a dipping bedding-plane floor (5-25 degrees), its rise
        // capped at 35 % of the floor-to-ceiling height so the uphill side keeps its headroom
        float sx = 0f, sz = 0f;
        if (!n.lake && U01(Salt(n.hash, 60u, seed)) < 0.4f)
        {
            float dip = Mathf.Tan(Mathf.Lerp(5f, 25f, U01(Salt(n.hash, 61u, seed))) * Mathf.Deg2Rad);
            dip = Mathf.Min(dip, 0.35f * (slabTop + 0.55f * n.radii.y) / Mathf.Max(n.radii.x, n.radii.z));
            float az = U01(Salt(n.hash, 62u, seed)) * (2f * Mathf.PI);
            sx = dip * Mathf.Cos(az); sz = dip * Mathf.Sin(az);
        }
        p.b = p.a + new Vector3(slabTop, sx, sz);
        p.n1 = Mathf.Floor(U01(Salt(n.hash, 16u, seed)) * 997f);   // Task 6: the speleothem seed (an integer, exact as a float)
        FloorSafeSeed(n, ref p);
        if (n.crystal) CrystalPrim(n, ref p);
        return p;
    }

    // n1 >= kBareFloor: the cavern's floor carries no stalagmites or
    // boulders at all (seed n1 - kBareFloor); its stalactites stay.
    const float kBareFloor = 1024f;
    const int kBareCellsMax = 8;   // two 12-bit cell codes in each of s0, len, r, y1

    [ThreadStatic] static List<CaveEdge> t_cavEdges;
    [ThreadStatic] static List<Prim> t_cavPrims;

    // A speleothem cell's code (1 .. 3969; 0: none); cells are within +-31.
    static int BareCellCode(int ix, int iz) => 1 + (ix + 31) + 63 * (iz + 31);

    // True if cell (ix, iz) of cavern P is on its bare list (FloorSafeSeed):
    // up to 8 codes, two per spare field (exact integers < 2^24).
    static bool BareCell(in Prim P, int ix, int iz)
    {
        if (P.s0 == 0f) return false;
        uint c = (uint)BareCellCode(ix, iz);
        uint a = (uint)P.s0, b = (uint)P.len, d = (uint)P.r, e = (uint)P.y1;
        return (a & 4095u) == c || (a >> 12) == c || (b & 4095u) == c || (b >> 12) == c
            || (d & 4095u) == c || (d >> 12) == c || (e & 4095u) == c || (e >> 12) == c;
    }

    // Task 6 floater rule: a tunnel leaving a cavern downward cuts a trench
    // through its floor, and a stalagmite or boulder standing in the trench
    // floated (its base, 2.5 m under the floor, was air). Each stalagmite or
    // boulder whose base comes within 1 m of the air of the node's own
    // tunnels (with the largest wall detail and the cavern/tunnel blend) goes
    // on the cavern's bare list (its stalactite stays); with more than 8 such
    // cells the whole floor stays bare. Only the node's own edges, which
    // every key holding the cavern holds, so all keys agree.
    void FloorSafeSeed(in CaveNode n, ref Prim p)
    {
        if (speleoDensity <= 0f && pBoulder <= 0f) return;
        var edges = t_cavEdges ??= new List<CaveEdge>(8);
        var tun = t_cavPrims ??= new List<Prim>(64);
        edges.Clear();
        EdgesOf(n.cell, edges);
        if (edges.Count == 0) return;
        tun.Clear();
        for (int i = 0; i < edges.Count; i++) AddEdgePrims(edges[i], tun);
        for (int i = tun.Count - 1; i >= 0; i--) if (tun[i].kind != kTunnel && tun[i].kind != kCavern) tun.RemoveAt(i);   // tunnels and plunge pools
        if (tun.Count == 0) return;
        float cs = speleoCell, reach = wallDetailAmp + 0.25f * kMainBlend + 1f;
        int nx = Mathf.Min(31, Mathf.CeilToInt(n.radii.x / cs)), nz = Mathf.Min(31, Mathf.CeilToInt(n.radii.z / cs));
        Span<int> codes = stackalloc int[kBareCellsMax];
        int count = 0;
        for (int ix = -nx; ix <= nx; ix++)
            for (int iz = -nz; iz <= nz; iz++)
            {
                if (!FormationAt(p, ix, iz, 0f, out var f) || !(f.mite || f.boulder)) continue;
                Vector3 b = p.a + p.e1 * f.fx + p.up * (f.floor - wallDetailAmp - 0.5f) + p.e2 * f.fz;
                for (int j = 0; j < tun.Count; j++)
                {
                    if ((tun[j].kind == kTunnel ? EvalTunnel(tun[j], b, out _) : EvalCavern(tun[j], b)) >= reach) continue;
                    if (count == kBareCellsMax) { p.n1 += kBareFloor; return; }
                    codes[count++] = BareCellCode(ix, iz);
                    break;
                }
            }
        for (int k = 0; k < count; k++)
        {
            float v = codes[k] * ((k & 1) == 0 ? 1f : 4096f);
            switch (k >> 1) { case 0: p.s0 += v; break; case 1: p.len += v; break; case 2: p.r += v; break; default: p.y1 += v; break; }
        }
    }

    // Task 5d / 8C: 2-4 lobes, each pushed out along one of the cavern's
    // passages (then to random sides), elongated along it - a chamber grown
    // from its passage junction - with their own slab ceilings and floors
    // stepped up 0-1 m (terraces). Each stays inside the main cavern's bound
    // (1.1 x its largest radius from the node), so the cavern reach argument
    // still holds.
    void AddCavernLobes(in CaveNode n, in Prim main, List<Prim> into)
    {
        int count = 2 + (int)(Salt(n.hash, 14u, seed) % 3u);
        float bound = kCavernShapeBound * Mathf.Max(n.radii.x, Mathf.Max(n.radii.y, n.radii.z));
        var edges = t_cavEdges ??= new List<CaveEdge>(8);
        edges.Clear();
        EdgesOf(n.cell, edges);
        for (int k = 0; k < count; k++)
        {
            uint hk = Salt(n.hash, 15u + (uint)k, seed);
            // the direction: along the k-th passage, else a random side
            float ex, ez;
            Vector3 dir = Vector3.zero;
            if (k < edges.Count)
            {
                Vector3 d = edges[k].b.pos - n.pos;
                ex = Vector3.Dot(d, main.e1); ez = Vector3.Dot(d, main.e2);
            }
            else
            {
                float ang = U01(Salt(hk, 8u, seed)) * (2f * Mathf.PI);
                ex = Mathf.Cos(ang); ez = Mathf.Sin(ang);
            }
            float m = Mathf.Sqrt(ex * ex + ez * ez);
            if (m < 1e-4f) continue;
            ex /= m; ez /= m;
            dir = main.e1 * ex + main.e2 * ez;
            // the main cavern's radius in that direction
            float rdir = 1f / Mathf.Sqrt((ex / n.radii.x) * (ex / n.radii.x) + (ez / n.radii.z) * (ez / n.radii.z));
            Vector3 off = dir * (Mathf.Lerp(0.5f, 0.75f, U01(Salt(hk, 1u, seed))) * rdir);
            var r = new Vector3(rdir * Mathf.Lerp(0.45f, 0.65f, U01(Salt(hk, 3u, seed))),
                                n.radii.y * Mathf.Lerp(0.55f, 0.9f, U01(Salt(hk, 4u, seed))),
                                Mathf.Min(n.radii.x, n.radii.z) * Mathf.Lerp(0.3f, 0.5f, U01(Salt(hk, 5u, seed))));
            float rmax = Mathf.Max(r.x, Mathf.Max(r.y, r.z));
            float fit = (bound - off.magnitude) / (kCavernShapeBound * rmax);
            if (fit < 0.5f) continue;
            if (fit < 1f) r *= fit;
            // the lobe's floor continues the main floor's plane (Task 8B dip), stepped UP 0-1 m (terraces): a lobe
            // floor below the main one would leave the main cavern's floor formations standing over its air
            Vector3 msl = main.b - main.a;
            Vector3 g = main.e1 * msl.y + main.e2 * msl.z;   // the main floor's gradient in the plane
            float step = U01(Salt(hk, 2u, seed));
            Vector3 c = frame.AtAltitude(main.a + off, n.floorAlt + Vector3.Dot(g, off) + step + 0.55f * r.y);
            Vector3 le2 = Vector3.Cross(main.up, dir);
            into.Add(new Prim
            {
                kind = kCavern, a = c,
                b = c + new Vector3(r.y * Mathf.Lerp(0.4f, 0.85f, U01(Salt(hk, 6u, seed))), Vector3.Dot(g, dir), Vector3.Dot(g, le2)),
                up = main.up, e1 = dir, e2 = le2, radii = r, floorY = -0.55f * r.y,
                n1 = Mathf.Floor(U01(Salt(hk, 7u, seed)) * 997f), n2 = 1f,   // n2 = 1: a lobe (never hosts speleothems)
            });
        }
    }

    Prim MakeSkylight(in CaveNode n)
    {
        NodeBasis(n, out Vector3 e1, out Vector3 up, out Vector3 e2);
        float ang = U01(Salt(n.hash, 45u, seed)) * (2f * Mathf.PI);
        float dist = U01(Salt(n.hash, 46u, seed)) * kSkyOffsetFrac * Mathf.Min(n.radii.x, n.radii.z);
        var p = new Prim { kind = kSky, up = up, e1 = e1, e2 = e2 };
        p.a = n.pos + (e1 * Mathf.Cos(ang) + e2 * Mathf.Sin(ang)) * dist;
        p.r = Mathf.Lerp(kSkyRMin, kSkyRMax, U01(Salt(n.hash, 44u, seed)));
        p.y1 = kSkyTopAlt - levels[n.level];
        return p;
    }

    static bool CellLess(Vector3Int a, Vector3Int b)
        => a.x != b.x ? a.x < b.x : (a.y != b.y ? a.y < b.y : a.z < b.z);

    // ---- organic tunnels (Task 5b) ----
    //
    // Every edge is a meandering path: 2 levels of hashed midpoint
    // displacement (the first bend `meander` x the edge length to a hashed
    // side, the second 0.6 x that, a little up/down), smoothed by one round of
    // Chaikin corner cutting into 9 round-cone segments. Per tunnel by hash: a
    // log-normal base radius (crawlway .. gallery), a cross-section type
    // (phreatic tube, vadose canyon, keyhole) with a sediment floor, an
    // along-path radius profile (pinches and bulges; on some tunnels chambers
    // that swell to 1.6-2.2x), and up to two side features (a dead-end
    // pocket, or a short loop that rejoins the path). The segments are
    // preceded by a group header (kind kGroup: the bounding capsule of the
    // whole edge and its member count) the GPU uses to skip a far edge in one
    // test. Every primitive must stay inside the clearance the key lists
    // give an edge (FitsKeys); an edge that does not is rebuilt calmer
    // (half the meander, then straight, then straight with no swell, no
    // pockets and r <= 7).
    const int kGroup = 2;                     // the retired ramp's kind number: < kSky (band only)
    const int kSecPhreatic = 0, kSecCanyon = 1, kSecKeyhole = 2;
    const float kRadNoise1 = 0.05555556f;     // 1 / 18 m: pinches and bulges
    const float kRadNoise2 = 0.01818182f;     // 1 / 55 m: where the chambers are
    const float kSwellLo = 0.65f, kSwellHi = 0.9f;
    const float kRadContrast = 1.6f;          // the radius noise is stretched to [-1, 1] with this gain, then clamped
    const float kCanyonFill = 0.1f, kKeyholeFloor = -1.1f;
    const float kMaxVertical = 12f;           // cap on any one up/down displacement
    const float kTunnelBoundMax = 10f * (1f + 0.75f + 1.2f) * 1.6f + 1.6f;  // max rBound of any tunnel (lbMain)

    float meander, meanderVertical, tunnelRadiusMed, tunnelRadiusSpread, radiusVariation, swellChance, pocketChance, warpGain;
    Vector2 tunnelRadiusRange, swellRange, floorFill;
    Vector3 sectionWeights;

    void InitTunnels(CaveSettings s)
    {
        meander = Mathf.Clamp(s.meander, 0f, 0.45f);
        meanderVertical = Mathf.Clamp(s.meanderVertical, 0f, 0.2f);
        tunnelRadiusRange = new Vector2(Mathf.Clamp(s.tunnelRadiusRange.x, 0.8f, 10f), Mathf.Clamp(s.tunnelRadiusRange.y, Mathf.Clamp(s.tunnelRadiusRange.x, 0.8f, 10f), 10f));
        tunnelRadiusMed = Mathf.Clamp(s.tunnelRadius, tunnelRadiusRange.x, tunnelRadiusRange.y);
        tunnelRadiusSpread = Mathf.Clamp(s.tunnelRadiusSpread, 0f, 1f);
        radiusVariation = Mathf.Clamp(s.radiusVariation, 0f, 0.6f);
        swellChance = Mathf.Clamp01(s.swellChance);
        swellRange = new Vector2(Mathf.Clamp(s.swell.x, 0f, 1.2f), Mathf.Clamp(s.swell.y, Mathf.Clamp(s.swell.x, 0f, 1.2f), 1.2f));
        var w = s.sectionWeights;
        sectionWeights = new Vector3(Mathf.Max(0f, w.x), Mathf.Max(0f, w.y), Mathf.Max(0f, w.z));
        if (sectionWeights.x + sectionWeights.y + sectionWeights.z <= 0f) sectionWeights = new Vector3(1f, 0f, 0f);
        floorFill = new Vector2(Mathf.Clamp(s.floorFill.x, 0f, 0.4f), Mathf.Clamp(s.floorFill.y, Mathf.Clamp(s.floorFill.x, 0f, 0.4f), 0.4f));
        pocketChance = Mathf.Clamp01(s.pocketChance);
        warpGain = Mathf.Clamp(s.warpPersistence, 0.2f, 0.7f);
        tunnelSettings = new float[]
        {
            s.meander, s.meanderVertical, s.tunnelRadius, s.tunnelRadiusSpread, s.tunnelRadiusRange.x, s.tunnelRadiusRange.y,
            s.radiusVariation, s.swellChance, s.swell.x, s.swell.y, s.sectionWeights.x, s.sectionWeights.y, s.sectionWeights.z,
            s.floorFill.x, s.floorFill.y, s.pocketChance, s.warpPersistence,
        };
    }

    float[] tunnelSettings;

    bool TunnelSettingsMatch(CaveSettings s)
    {
        var t = tunnelSettings;
        return t[0] == s.meander && t[1] == s.meanderVertical && t[2] == s.tunnelRadius && t[3] == s.tunnelRadiusSpread
            && t[4] == s.tunnelRadiusRange.x && t[5] == s.tunnelRadiusRange.y && t[6] == s.radiusVariation && t[7] == s.swellChance
            && t[8] == s.swell.x && t[9] == s.swell.y && t[10] == s.sectionWeights.x && t[11] == s.sectionWeights.y
            && t[12] == s.sectionWeights.z && t[13] == s.floorFill.x && t[14] == s.floorFill.y && t[15] == s.pocketChance
            && t[16] == s.warpPersistence;
    }

    // A tunnel's look: everything but the path.
    struct TunnelLook
    {
        public float R, modAmp, swell, n1, n2;
        public int section;
        public Vector3 term1, term2;   // (centre height, half-width, half-height) per section ellipse, x r
        public float floorRatio;       // floor height below the axis, x r
        public float walk;             // Task 5d: the smallest radius that keeps the walkable headroom
    }

    TunnelLook MakeLook(uint ph, int attempt)
    {
        var L = new TunnelLook();
        float u1 = Mathf.Max(U01(Salt(ph, 52u, seed)), 1e-6f), u2 = U01(Salt(ph, 53u, seed));
        float g = Mathf.Sqrt(-2f * Mathf.Log(u1)) * Mathf.Cos(2f * Mathf.PI * u2);
        L.R = Mathf.Clamp(tunnelRadiusMed * Mathf.Exp(tunnelRadiusSpread * g), tunnelRadiusRange.x, tunnelRadiusRange.y);
        L.modAmp = radiusVariation * Mathf.Lerp(0.75f, 1.25f, U01(Salt(ph, 54u, seed)));
        L.swell = U01(Salt(ph, 55u, seed)) < swellChance ? Mathf.Lerp(swellRange.x, swellRange.y, U01(Salt(ph, 56u, seed))) : 0f;
        if (attempt >= 3) { L.R = Mathf.Min(L.R, 7f); L.swell = 0f; }
        if (attempt >= 4) { L.R = Mathf.Min(L.R, 4f); L.modAmp = 0f; }
        L.n1 = U01(Salt(ph, 50u, seed)) * 997f;
        L.n2 = U01(Salt(ph, 51u, seed)) * 997f;
        float sw = sectionWeights.x + sectionWeights.y + sectionWeights.z, pick = U01(Salt(ph, 57u, seed)) * sw;
        L.section = pick < sectionWeights.x ? kSecPhreatic : pick < sectionWeights.x + sectionWeights.y ? kSecCanyon : kSecKeyhole;
        float ua = U01(Salt(ph, 58u, seed));
        if (L.section == kSecKeyhole)
        {
            L.term1 = new Vector3(0.35f, 0.8f, 0.8f);
            L.term2 = new Vector3(-0.6f, 0.35f, 0.9f);
            L.floorRatio = kKeyholeFloor;
        }
        else
        {
            float asp = L.section == kSecPhreatic ? Mathf.Lerp(1.3f, 2f, ua) : Mathf.Lerp(0.4f, 0.7f, ua);
            float rw = Mathf.Sqrt(asp), rh = 1f / rw;
            L.term1 = L.term2 = new Vector3(0f, rw, rh);
            float fill = L.section == kSecPhreatic ? Mathf.Lerp(floorFill.x, floorFill.y, U01(Salt(ph, 59u, seed))) : kCanyonFill;
            L.floorRatio = -rh * (1f - 2f * fill);
        }
        // Task 5d: headroom. The section's height (roof to floor) in units
        // of r; the radius never drops below what gives 3.2 m (2.4 m for the
        // player plus the wall detail), or 2 m for a crawlway (R < 2.2: the
        // log-normal's tail, ~10 % of passages).
        float top = Mathf.Max(L.term1.x + L.term1.z, L.term2.x + L.term2.z);
        float hr = top - L.floorRatio;
        L.walk = (L.R < 2.2f ? 2f : 3.2f) / hr;
        return L;
    }

    // max over the section's parts of |centre| + max(half-axes), and the floor
    static float SectionExtent(in TunnelLook L)
        => Mathf.Max(Mathf.Max(Mathf.Abs(L.term1.x) + Mathf.Max(L.term1.y, L.term1.z), Mathf.Abs(L.term2.x) + Mathf.Max(L.term2.y, L.term2.z)),
                     Mathf.Abs(L.floorRatio));

    // The radius along a tunnel at arc length s (CPU twin of the shader's).
    float TunnelRadiusAt(float R, float modAmp, float swell, float n1, float n2, float walk, float s)
    {
        float v1 = TerrainNoise.VNoise3(s * kRadNoise1, n1, n2, radiusSeed);
        float v2 = TerrainNoise.VNoise3(s * kRadNoise2, n2, n1, radiusSeed + 1u);
        float m = Mathf.Clamp((2f * v1 - 1f) * kRadContrast, -1f, 1f);
        float sm = TerrainNoise.Smoothstep(kSwellLo, kSwellHi, v2);
        return Mathf.Max(Mathf.Max(walk, 0.6f * R), R * (1f + modAmp * m + swell * sm));
    }

    // A path with hashed midpoint displacement (2 levels) and one Chaikin
    // round: 10 points, a -> b. vertical = false keeps it level (river legs).
    void MeanderPath(Vector3 a, Vector3 b, uint ph, float amp, bool vertical, List<Vector3> into)
    {
        var p = t_mid ??= new Vector3[5];
        p[0] = a; p[4] = b;
        Displace(p, 0, 4, ph, amp, vertical, 0);
        Displace(p, 0, 2, ph, amp, vertical, 1);
        Displace(p, 2, 4, ph, amp, vertical, 1);
        into.Clear();
        into.Add(p[0]);
        for (int i = 0; i < 4; i++)
        {
            into.Add(p[i] * 0.75f + p[i + 1] * 0.25f);
            into.Add(p[i] * 0.25f + p[i + 1] * 0.75f);
        }
        into.Add(p[4]);
    }

    [ThreadStatic] static Vector3[] t_mid;

    void Displace(Vector3[] p, int i, int j, uint ph, float amp, bool vertical, int level)
    {
        int m = (i + j) / 2;
        Vector3 pa = p[i], pb = p[j], mid = (pa + pb) * 0.5f;
        Vector3 up = frame.Up(mid);
        Vector3 d = pb - pa;
        float len = d.magnitude;
        Vector3 dh = d - up * Vector3.Dot(d, up);
        Vector3 side = dh.sqrMagnitude > 1e-6f ? Vector3.Cross(up, dh).normalized : Vector3.zero;
        float u = U01(Salt(ph, 60u + (uint)m, seed));
        float lat;
        if (level == 0)
        {
            float sg = (Salt(ph, 66u, seed) & 1u) == 0u ? 1f : -1f;
            lat = sg * (0.5f + 0.5f * u) * amp * len;
        }
        else lat = (2f * u - 1f) * amp * 0.6f * len;
        float vert = vertical ? Mathf.Clamp((2f * U01(Salt(ph, 67u + (uint)m, seed)) - 1f) * meanderVertical * len, -kMaxVertical, kMaxVertical) : 0f;
        p[m] = mid + side * lat + up * vert;
    }

    // One tunnel segment primitive: the section frame (up = section up,
    // e1 = section side) from the segment's direction and the frame's up.
    Prim TunnelSeg(Vector3 a, Vector3 b, float s0, in TunnelLook L, bool groove)
    {
        Vector3 ab = b - a;
        float len = ab.magnitude;
        Vector3 T = len > 1e-6f ? ab / len : Vector3.right;
        Vector3 upF = frame.Up((a + b) * 0.5f);
        Vector3 v = upF - T * Vector3.Dot(T, upF);
        if (v.sqrMagnitude < 1e-4f) { CaveSdf.Basis(upF, out Vector3 t1, out _); v = t1 - T * Vector3.Dot(T, t1); }
        v.Normalize();
        Vector3 w = Vector3.Cross(T, v);
        float rMax = Mathf.Max(Mathf.Max(L.walk, 0.6f * L.R), L.R * (1f + L.modAmp + L.swell));
        return new Prim
        {
            kind = kTunnel, a = a, b = b, up = v, e1 = w, e2 = L.term1, radii = L.term2,
            lake = new Vector3(L.floorRatio, L.modAmp, L.swell),
            s0 = s0, len = len, n1 = L.n1, n2 = L.n2, r = L.R, groove = groove, floorY = L.walk,
            y1 = rMax * SectionExtent(L) + (groove ? 1.6f : 0f),
        };
    }

    // ---- lake caverns hold water ----
    //
    // A passage attached to a lake cavern used to leave it from its centre
    // and, heading for a lower node, cut a trench through the lake bowl: the
    // water drained (the water track's pour found 5 of 48 lab lakes with a
    // bottom open to the outside; the harness 20 of 40 with deep rock). Inside
    // the cavern's reach (its bound + the passage's largest radius) the
    // passage's axis now stays high enough that its floor, with the stream
    // groove and its largest radius, clears the water level + 0.6 m; it
    // descends only outside the cavern. A river falling into a lake cavern
    // lands no lower. Such passages get no dipping side pockets.
    float LakeDryAlt(in CaveNode n, in TunnelLook L)
    {
        float rMax = Mathf.Max(Mathf.Max(L.walk, 0.6f * L.R), L.R * (1f + L.modAmp + L.swell));
        return n.floorAlt - 0.4f + 0.6f + kGrooveDepth + Mathf.Max(0f, -L.floorRatio) * rMax;
    }

    void KeepLakeDry(List<Vector3> path, in CaveNode n, in TunnelLook L)
    {
        if (!n.lake) return;
        KeepDryAbove(path, n, L, n.floorAlt - 0.4f, kCavernShapeBound * Mathf.Max(n.radii.x, Mathf.Max(n.radii.y, n.radii.z)));
    }

    // ---- cave streams (Task 8D) ----
    //
    // A passage carries a stream if it is a river (between levels: the
    // stream runs level to the knee K, then falls to B) or, with chance
    // pStream, a drainage link (a node's passage to its lowest neighbour, so
    // streams join downhill like the network's trunks). The stream is the
    // tunnel's floor groove (kGrooveR, its centre 0.4 m over the floor: a
    // channel ~2.2 m wide and 0.8 m deep), carved by the same primitives on
    // CPU and GPU. StreamPaths hands the water track the polylines.
    bool IsStream(in CaveEdge e)
    {
        if (e.river) return true;
        if (pStream <= 0f) return false;
        uint ph = PairHash(e.a.cell, e.b.cell);
        if (U01(Salt(ph, 33u, seed)) >= pStream) return false;
        return (TryPrimary(e.a.cell, out var ta) && ta == e.b.cell) || (TryPrimary(e.b.cell, out var tb) && tb == e.a.cell);
    }

    readonly Dictionary<long, CaveStream> _streams = new Dictionary<long, CaveStream>();
    static int s_streamBuilds, s_mainStreamBuilds;
    // StreamPaths builds (cache misses), and those on the main thread (call it off the main thread, like the
    // mouths: a build re-emits the edge's tunnel, a few ms).
    public static int StreamBuilds => s_streamBuilds;
    public static int MainThreadStreamBuilds => s_mainStreamBuilds;

    // The streams and falls of every stream passage with an end node within `radius` (plan) of `centre`, in
    // WORLD space (unwarped): deterministic, thread-safe, cached per edge. Each stream runs downhill (points[0]
    // is its source end); surface[i] is the water surface altitude there (0.1 m under the passage floor, in
    // the channel), width[i] the channel's width at that surface. A river's fall is its knee K -> node B.
    public void StreamPaths(Vector3 centre, float radius, List<CaveStream> streams, List<CaveFall> falls)
    {
        if (!tunnels) return;
        // feedback C8: the great caverns' falls into their lakes (poolRadius 0: the water lands in the cavern's lake)
        var greats = new List<GreatCavern>();
        GreatCavernsNear(new Vector2(centre.x, centre.z), radius, greats);
        foreach (var gc in greats)
        {
            if (GreatFall(gc, out var gs)) { streams.Add(gs); falls.Add(gs.fall); }
            if (gc.style == 3)
            {
                // feedback C9: the terrace's flows (each with its fall down a step), as ordinary streams
                if (TerraceApi(gc.region, out var tapi)) foreach (var fl in tapi.flows) { streams.Add(fl); falls.Add(fl.fall); }
            }
        }
        int r = Mathf.CeilToInt(radius / cellSize) + 1;
        UpAlt(centre, out Vector3 up, out float alt);
        var c0 = NeighbourhoodKey(centre, up, alt);
        var edges = new List<CaveEdge>();
        var seen = new HashSet<long>();
        for (int z = -r; z <= r; z++)
            for (int y = -1; y <= 1; y++)
                for (int x = -r; x <= r; x++)
                {
                    var cell = c0 + new Vector3Int(x, y, z);
                    if (!TryGetNode(cell, out var n)) continue;
                    if (new Vector2(n.pos.x - centre.x, n.pos.z - centre.z).magnitude > radius && !frame.planet) continue;
                    edges.Clear();
                    EdgesOf(cell, edges);
                    foreach (var e in edges)
                    {
                        if (!IsStream(e)) continue;
                        long key = EdgeKey(e.a.cell, e.b.cell);
                        if (!seen.Add(key)) continue;
                        var st = Stream(e, key);
                        if (st.points == null) continue;
                        streams.Add(st);
                        if (st.hasFall) falls.Add(st.fall);
                    }
                }
    }

    static long EdgeKey(Vector3Int a, Vector3Int b)
    {
        bool aFirst = a.x != b.x ? a.x < b.x : (a.y != b.y ? a.y < b.y : a.z < b.z);
        Vector3Int lo = aFirst ? a : b, hi = aFirst ? b : a;
        unchecked { long h = lo.x; h = h * 1000003 + lo.y; h = h * 1000003 + lo.z; h = h * 1000003 + hi.x; h = h * 1000003 + hi.y; return h * 1000003 + hi.z; }
    }

    CaveStream Stream(in CaveEdge e, long key)
    {
        lock (_streams) if (_streams.TryGetValue(key, out var hit)) return hit;
        Interlocked.Increment(ref s_streamBuilds);
        if (s_mainThreadId != 0 && Thread.CurrentThread.ManagedThreadId == s_mainThreadId) Interlocked.Increment(ref s_mainStreamBuilds);
        var prims = new List<Prim>();
        AddEdgePrims(e, prims, null);
        var pts = new List<Vector3>();
        var widths = new List<float>();
        var surf = new List<float>();
        var st = new CaveStream { a = e.a.cell, b = e.b.cell };
        float half = Mathf.Sqrt(kGrooveR * kGrooveR - 0.5f * 0.5f);   // the groove's half chord 0.1 m under the floor
        Prim last = default;
        bool any = false;
        foreach (var P in prims)
        {
            if (P.kind != kTunnel || !P.groove) continue;
            if (any && (P.a - last.b).sqrMagnitude > 1e-4f) break;   // the main chain only (side features have no groove)
            for (int k = any ? 1 : 0; k <= 1; k++)
            {
                Vector3 c = k == 0 ? P.a : P.b;
                float rad = TunnelRadiusAt(P.r, P.lake.y, P.lake.z, P.n1, P.n2, P.floorY, P.s0 + k * P.len);
                float floorH = P.lake.x * rad;
                Vector3 w = Unwarped(c + P.up * (floorH - 0.1f), 1f);
                UpAlt(w, out _, out float wAlt);
                pts.Add(w); widths.Add(2f * half); surf.Add(wAlt);
            }
            last = P;
            any = true;
        }
        if (pts.Count >= 2)
        {
            // downhill: the higher end first
            if (surf[0] < surf[surf.Count - 1]) { pts.Reverse(); widths.Reverse(); surf.Reverse(); }
            st.points = pts.ToArray(); st.width = widths.ToArray(); st.surface = surf.ToArray();
            if (e.river)
            {
                // the river's last groove segment is K -> B: its top is the fall
                int iTop = 0;
                float bestDrop = 0f;
                for (int i = 0; i + 1 < st.points.Length; i++)
                {
                    float drop = st.surface[i] - st.surface[i + 1];
                    float run = new Vector2(st.points[i + 1].x - st.points[i].x, st.points[i + 1].z - st.points[i].z).magnitude;
                    if (drop > bestDrop && drop > 1.5f * run) { bestDrop = drop; iTop = i; }
                }
                if (bestDrop > 0f)
                {
                    st.hasFall = true;
                    st.fall = new CaveFall { top = st.points[iTop], bottom = st.points[iTop + 1], width = st.width[iTop] };
                    foreach (var P in prims)
                        if (P.kind == kCavern && P.n2 == 1f && P.radii.x == kPoolR)
                        {
                            st.fall.pool = Unwarped(P.a + P.up * 0.1f, 1f);   // water at pool.y - 0.1 = the pool level
                            st.fall.poolRadius = kPoolR;
                        }
                }
            }
        }
        lock (_streams)
        {
            if (_streams.Count > 16384) _streams.Clear();
            _streams[key] = st;
        }
        return st;
    }

    const float kPoolR = 3.5f, kPoolDepth = 2.5f, kPoolUp = 4f;

    // ---- plunge pools: real basins ----
    //
    // A river falls K -> B into node B, and the pool sits under that foot. It used to be a lens on the passage floor
    // at B, but B's other passages left from there too, and one heading for a lower node carried the floor (and the
    // water) away: no rim (5 of 18 lab pools held water). Now a pool has its own water level W below B: 3 m under
    // a junction's axis, 2 m under a cavern's floor. The lens is carved from W - 2.5 m up to W + 4 m (into the
    // passage air). Every other passage at B keeps its floor (largest radius, stream groove) 0.6 m above W within
    // the pool's reach, as passages do at lake caverns. Its floor is the lip the stream spills over.
    // x receives a fall (it is the lower end of a river); fallR: the largest radius any of those rivers' chutes
    // can reach (their calmest-first look, attempt 0: the largest).
    bool ReceivesFall(in CaveNode x) => ReceivesFall(x, out _);

    bool ReceivesFall(in CaveNode x, out float fallR)
    {
        fallR = 0f;
        var edges = t_poolEdges ??= new List<CaveEdge>(8);
        edges.Clear();
        EdgesOf(x.cell, edges);
        bool any = false;
        foreach (var e in edges)
        {
            if (!e.river || levels[e.b.level] <= levels[x.level]) continue;   // x must be the river's lower end
            var L = MakeLook(PairHash(e.a.cell, e.b.cell), 0);
            fallR = Mathf.Max(fallR, Mathf.Max(Mathf.Max(L.walk, 0.6f * L.R), L.R * (1f + L.modAmp + L.swell)));
            any = true;
        }
        return any;
    }

    [ThreadStatic] static List<CaveEdge> t_poolEdges;

    // The pool's water level at a fall node: below the chutes' lowest air. A steep chute's end cap reaches a radius
    // under its foot, and its underside slopes down toward the foot on the uphill side; with the water a radius
    // + 1 m under the foot, that underside meets the water inside the pool's radius, so the chute cannot drain it.
    float PoolLevel(in CaveNode x)
    {
        ReceivesFall(x, out float fallR);
        float foot = frame.Altitude(Attach(x));
        return Mathf.Min(foot - fallR - 1f, x.cavern ? x.floorAlt - 2f : foot - 3f);
    }

    // A plunge pool at node B's pool level W under the fall's foot pb: flat-bottomed 2.5 m below W, reaching up
    // past the foot into the passage air (a pit the fall drops into).
    Prim PlungePool(in CaveNode B, Vector3 pb)
    {
        Vector3 up = frame.Up(pb);
        float W = PoolLevel(B);
        float rise = frame.Altitude(pb) - W + 2f;
        Vector3 c = frame.AtAltitude(pb, W);
        CaveSdf.Basis(up, out Vector3 t1, out Vector3 t2);
        var r = new Vector3(kPoolR, rise, kPoolR);
        return new Prim
        {
            kind = kCavern, a = c, b = c + new Vector3(rise, 0f, 0f), up = up, e1 = t1, e2 = t2, radii = r,
            floorY = -kPoolDepth, n1 = 0f, n2 = 1f, y1 = kCavernShapeBound * rise,
        };
    }

    // Keep a passage dry above `level` near node n (a lake cavern's water, a pool's): within reach of n its axis
    // stays high enough that its floor with the groove and its largest radius clears level + 0.6 m.
    void KeepDryAbove(List<Vector3> path, in CaveNode n, in TunnelLook L, float level, float reach0)
    {
        float rMax = Mathf.Max(Mathf.Max(L.walk, 0.6f * L.R), L.R * (1f + L.modAmp + L.swell));
        float reach = reach0 + rMax;
        float need = level + 0.6f + kGrooveDepth + Mathf.Max(0f, -L.floorRatio) * rMax;
        Vector3 up = frame.Up(n.pos);
        // a segment leaving the reach gets a vertex where it crosses it (its interior would dip in between)
        for (int i = 0; i + 1 < path.Count; i++)
        {
            float da = PlanDist(path[i], n.pos, up), db = PlanDist(path[i + 1], n.pos, up);
            if ((da < reach) == (db < reach) || Mathf.Abs(da - db) < 1e-3f) continue;
            float t = Mathf.Clamp((reach - da) / (db - da), 0.02f, 0.98f);
            path.Insert(i + 1, Vector3.Lerp(path[i], path[i + 1], t));
            i++;
        }
        for (int i = 0; i < path.Count; i++)
        {
            if (PlanDist(path[i], n.pos, up) > reach + 1e-3f) continue;
            if (frame.Altitude(path[i]) < need) path[i] = frame.AtAltitude(path[i], need);
        }
    }

    static float PlanDist(Vector3 p, Vector3 c, Vector3 up)
    {
        Vector3 d = p - c;
        d -= up * Vector3.Dot(d, up);
        return d.magnitude;
    }

    void KeepPoolDry(List<Vector3> path, in CaveNode n, in TunnelLook L)
    {
        if (!ReceivesFall(n)) return;
        KeepDryAbove(path, n, L, PoolLevel(n), kPoolR + 4f);
    }

    void AddChain(List<Vector3> pts, float s0, in TunnelLook L, bool groove, List<Prim> into)
    {
        float s = s0;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            into.Add(TunnelSeg(pts[i], pts[i + 1], s, L, groove));
            s += (pts[i + 1] - pts[i]).magnitude;
        }
    }

    [ThreadStatic] static List<Vector3> t_path, t_leg, t_feat;

    // The edge's primitives for one attempt (0 full, 1 half meander, 2
    // straight, 3 straight + calm), header first.
    void EmitEdge(in CaveEdge e, int attempt, List<Prim> into, List<Vector3> mainPath)
    {
        uint ph = PairHash(e.a.cell, e.b.cell);
        bool aFirst;
        float la = levels[e.a.level], lb = levels[e.b.level];
        if (e.river && la != lb) aFirst = la > lb;
        else aFirst = CellLess(e.a.cell, e.b.cell);
        CaveNode A = aFirst ? e.a : e.b, B = aFirst ? e.b : e.a;
        Vector3 pa = Attach(A), pb = Attach(B);
        var L = MakeLook(ph, attempt);
        float amp = attempt == 0 ? meander : attempt == 1 ? 0.5f * meander : 0f;

        int header = into.Count;
        into.Add(new Prim { kind = kGroup });
        var path = mainPath ?? (t_path ??= new List<Vector3>(16));
        bool lakeEnd = A.lake || B.lake || ReceivesFall(A) || ReceivesFall(B);   // no dipping pockets by a lake or a pool
        if (!e.river)
        {
            MeanderPath(pa, pb, ph, amp, true, path);
            KeepLakeDry(path, A, L);
            KeepLakeDry(path, B, L);
            KeepPoolDry(path, A, L);
            KeepPoolDry(path, B, L);
            AddChain(path, 0f, L, IsStream(e), into);   // Task 8D: a stream's channel in the floor
            if (attempt < 2 && !lakeEnd) AddSideFeatures(path, ph, L, into);   // (pockets dip: none by a lake)
        }
        else
        {
            // rivers: A -> K (level, meandering: the stream), K -> B (the waterfall, straight)
            Vector3 up = frame.Up(pa);
            Vector3 run = pb - pa;
            Vector3 k = pa + (run - up * Vector3.Dot(run, up)) * kRiverRun;
            MeanderPath(pa, k, ph, amp, false, path);
            KeepLakeDry(path, A, L);
            KeepPoolDry(path, A, L);   // A may be another river's pool node (this river leaves it level)
            if (B.lake) pb = frame.AtAltitude(pb, Mathf.Max(frame.Altitude(pb), LakeDryAlt(B, L)));
            AddChain(path, 0f, L, true, into);
            float arc = 0f;
            for (int i = 0; i + 1 < path.Count; i++) arc += (path[i + 1] - path[i]).magnitude;
            into.Add(TunnelSeg(k, pb, arc, L, true));
            path.Add(pb);
            // Task 8: the plunge pool at the fall's foot, a lens of air carved 1.5 m into the floor there
            if (!B.lake) into.Add(PlungePool(B, pb));   // a fall into a lake cavern lands in its lake (no pool of its own)
        }

        // the header: the members' bounding capsule about the chord, and their count
        Vector3 c0 = pa, c1 = pb;
        float gr = 0f;
        for (int i = header + 1; i < into.Count; i++)
        {
            var P = into[i];
            gr = Mathf.Max(gr, Mathf.Max(CaveSdf.Capsule(P.a, c0, c1, 0f), CaveSdf.Capsule(P.b, c0, c1, 0f)) + P.y1);
        }
        into[header] = new Prim { kind = kGroup, a = c0, b = c1, r = gr, count = into.Count - header - 1 };
    }

    // Up to two side features off the main path: a dead-end pocket (two bent
    // segments, dipping) or a loop that leaves at vertex k and rejoins at
    // k + 3 on one side. Narrower than the tunnel, same section, no swell.
    void AddSideFeatures(List<Vector3> path, uint ph, in TunnelLook L, List<Prim> into)
    {
        var f = t_feat ??= new List<Vector3>(4);
        int n = path.Count;
        for (int i = 0; i < 2; i++)
        {
            uint fi = (uint)i * 8u;
            if (U01(Salt(ph, 80u + fi, seed)) >= pocketChance) continue;
            int k = 2 + (int)(U01(Salt(ph, 81u + fi, seed)) * (n - 5));
            Vector3 up = frame.Up(path[k]);
            Vector3 d = path[k + 1] - path[k - 1];
            d -= up * Vector3.Dot(d, up);
            if (d.sqrMagnitude < 1e-6f) continue;
            d.Normalize();
            Vector3 side = Vector3.Cross(up, d);
            float sg = (Salt(ph, 82u + fi, seed) & 1u) == 0u ? 1f : -1f;
            var Lf = L;
            Lf.R = Mathf.Max(1f, L.R * Mathf.Lerp(0.5f, 0.8f, U01(Salt(ph, 83u + fi, seed))));
            Lf.swell = 0f;
            Lf.n1 = L.n1 + 113f * (i + 1);
            f.Clear();
            if (U01(Salt(ph, 84u + fi, seed)) < 0.6f)
            {
                float len = 8f + 17f * U01(Salt(ph, 85u + fi, seed));
                float ang = (U01(Salt(ph, 86u + fi, seed)) * 2f - 1f) * 0.6f;
                Vector3 dir = side * (sg * Mathf.Cos(ang)) + d * Mathf.Sin(ang);
                f.Add(path[k]);
                f.Add(path[k] + dir * (0.5f * len) - up * (0.08f * len));
                f.Add(path[k] + (dir * Mathf.Cos(0.5f) + d * (Mathf.Sin(0.5f) * sg)) * len - up * (0.15f * len));
            }
            else
            {
                if (k + 3 >= n) continue;
                f.Add(path[k]);
                f.Add((path[k] + path[k + 3]) * 0.5f + side * (sg * (3f * L.R + 6f)));
                f.Add(path[k + 3]);
            }
            AddChain(f, 3000f + 500f * i, Lf, false, into);
        }
    }

    // True if every point any of the edge's primitives can change has a key
    // whose list holds the edge: a key holds it iff one endpoint's cell is in
    // its 3x3x3 box. A primitive's influence lies within y1 + the warp bound
    // + detail + airCap of its axis; its keys are those of the shell
    // projections of that region (flat: the columns; planet: the projection
    // shrinks distances by <= (R + shellAlt) / (R + alt), ~1, so 1 m slack),
    // and it must stay inside the band, where the carve runs.
    bool EdgeFits(List<Prim> prims, int from, Vector3Int ca, Vector3Int cb)
    {
        float inv = 1f / cellSize;
        for (int i = from; i < prims.Count; i++)
        {
            var P = prims[i];
            if (P.kind == kGroup) continue;
            Vector3 sa = ShellPoint(P.a, out float altA), sb = ShellPoint(P.b, out float altB);
            float pad = P.y1 + warpBound + wallDetailAmp + airCap + 2f;
            // review I2: below the shell the projection stretches distances by (R + shellAlt) / (R + alt)
            if (frame.planet) pad *= Mathf.Max(1f, (frame.radius + shellAlt) / Mathf.Max(1f, frame.radius + Mathf.Min(altA, altB) - P.y1 - pad));
            if (Mathf.Min(altA, altB) - P.y1 < bandLo + 1f || Mathf.Max(altA, altB) + P.y1 > bandHi - 1f) return false;
            Vector3 lo = Vector3.Min(sa, sb) - Vector3.one * pad, hi = Vector3.Max(sa, sb) + Vector3.one * pad;
            int x0 = Mathf.FloorToInt(lo.x * inv), x1 = Mathf.FloorToInt(hi.x * inv);
            int y0 = Mathf.FloorToInt(lo.y * inv), y1 = Mathf.FloorToInt(hi.y * inv);
            int z0 = Mathf.FloorToInt(lo.z * inv), z1 = Mathf.FloorToInt(hi.z * inv);
            for (int z = z0; z <= z1; z++)
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        var k = new Vector3Int(x, y, z);
                        if (InBox(ca, k, 1) || InBox(cb, k, 1)) continue;
                        if (KeyTouchesShell(k, 1f)) return false;
                    }
        }
        return true;
    }

    void AddEdgePrims(in CaveEdge e, List<Prim> into) => AddEdgePrims(e, into, null);

    // The calmest attempt that fits; returns it (tests). mainPath: the main
    // centreline (optional).
    int AddEdgePrims(in CaveEdge e, List<Prim> into, List<Vector3> mainPath)
    {
        for (int attempt = 0; ; attempt++)
        {
            int start = into.Count;
            EmitEdge(e, attempt, into, mainPath);
            if (attempt == 4 || EdgeFits(into, start, e.a.cell, e.b.cell)) return attempt;   // 4: R <= 4, no variation (review m3)
            into.RemoveRange(start, into.Count - start);
        }
    }

    // Test hooks: an edge's main centreline (canonical orientation), its
    // look and the radius along it.
    internal int TunnelPath(in CaveEdge e, List<Vector3> path, out float baseRadius, out int section, out float rBound)
    {
        var tmp = new List<Prim>();
        int attempt = AddEdgePrims(e, tmp, path);
        uint ph = PairHash(e.a.cell, e.b.cell);
        var L = MakeLook(ph, attempt);
        baseRadius = L.R;
        section = L.section;
        rBound = tmp.Count > 1 ? tmp[1].y1 : 0f;
        return attempt;
    }

    internal float TunnelRadiusAlong(in CaveEdge e, float s)
    {
        var tmp = new List<Prim>();
        int attempt = AddEdgePrims(e, tmp, null);
        var L = MakeLook(PairHash(e.a.cell, e.b.cell), attempt);
        return TunnelRadiusAt(L.R, L.modAmp, L.swell, L.n1, L.n2, L.walk, s);
    }

    void AddNodePrims(in CaveNode n, List<Prim> into)
    {
        if (n.cavern)
        {
            var cv = MakeCavern(n);
            into.Add(cv);
            if (!n.crystal) AddCavernLobes(n, cv, into);
        }
        if (n.skylight) into.Add(MakeSkylight(n));
        if (TryMouth(n, out var mouth)) into.AddRange(mouth.segs);
        if (TryHashedBasin(n, out var basin)) into.Add(basin);
    }

    static bool InBox(Vector3Int c, Vector3Int k, int r)
        => Mathf.Abs(c.x - k.x) <= r && Mathf.Abs(c.y - k.y) <= r && Mathf.Abs(c.z - k.z) <= r;

    [ThreadStatic] static List<CaveEdge> t_edges;

    // Every primitive owned by the shell cells within `radius` of `key`
    // (radius 1: the 3x3x3 neighbourhood). Each edge is added once.
    void BuildPrims(Vector3Int key, int radius, List<Prim> into)
    {
        var edges = t_edges ??= new List<CaveEdge>(32);
        for (int dz = -radius; dz <= radius; dz++)
            for (int dy = -radius; dy <= radius; dy++)
                for (int dx = -radius; dx <= radius; dx++)
                {
                    var c = new Vector3Int(key.x + dx, key.y + dy, key.z + dz);
                    if (!TryGetNode(c, out var n)) continue;
                    AddNodePrims(n, into);
                    edges.Clear();
                    EdgesOf(c, edges);
                    for (int i = 0; i < edges.Count; i++)
                    {
                        var e = edges[i];
                        if (InBox(e.b.cell, key, radius) && CellLess(e.b.cell, c)) continue; // added from b's side
                        AddEdgePrims(e, into);
                    }
                }
    }

    // The list every point with neighbourhood key `key` sees (world space):
    // the 3x3x3 cells' primitives (cliff mouths included: each stays within
    // its node's clearance, see InitMouths) and the explicit lake basins that
    // reach the key. (Task 4 also gathered the radius-2 ring's entrance
    // ramps, for the planet's oblique case; the ramps are retired.)
    void BuildKeyPrims(Vector3Int key, List<Prim> into)
    {
        BuildPrims(key, 1, into);
        AddGreatCaverns(key, into);
        AddExplicitBasins(key, into);
        AddRiverChannels(key, into);
    }

    // ---- per-thread neighbourhood cache (a few entries: grids that cross a
    // cell boundary every row would thrash a single one). The primitives are
    // stored relative to the key's origin. ----

    sealed class PrimCache
    {
        public CaveNetwork owner;
        public Vector3Int key;
        public Prim[] prims = new Prim[0];
        public int count;
        public readonly KeyFrame frame = new KeyFrame();
    }

    const int kCacheEntries = 4;
    [ThreadStatic] static PrimCache[] t_cache;
    [ThreadStatic] static int t_cacheNext;
    [ThreadStatic] static List<Prim> t_build;

    PrimCache Lookup(Vector3Int key)
    {
        var caches = t_cache;
        if (caches == null)
        {
            caches = t_cache = new PrimCache[kCacheEntries];
            for (int i = 0; i < kCacheEntries; i++) caches[i] = new PrimCache();
        }
        for (int i = 0; i < kCacheEntries; i++)
            if (caches[i].owner == this && caches[i].key == key) return caches[i];

        var build = t_build ??= new List<Prim>(64);
        build.Clear();
        BuildKeyPrims(key, build);
        var slot = caches[t_cacheNext];
        t_cacheNext = (t_cacheNext + 1) % kCacheEntries;
        if (slot.prims.Length < build.Count) slot.prims = new Prim[Mathf.Max(build.Count, 2 * slot.prims.Length)];
        BuildFrame(key, slot.frame);
        for (int i = 0; i < build.Count; i++) slot.prims[i] = Rel(build[i], slot.frame.origin);
        slot.count = build.Count;
        slot.key = key;
        slot.owner = this;
        return slot;
    }

    // Second cache level: the primitives that can matter anywhere in one
    // kBlock-sized cube. Every lower bound used here is 1-Lipschitz in the
    // sample point, so a primitive whose bound at the block centre minus the
    // half-diagonal stays >= airCap can never change a sample in the block:
    // the cull is exact. Most blocks (open air, plain rock) end up empty.
    const float kBlock = 16f;

    sealed class BlockCache
    {
        public CaveNetwork owner;
        public Vector3Int nkey, bkey;   // the block's prims are copies, valid while (owner, nkey, bkey) match
        public Prim[] prims = new Prim[0];
        public int count;
        public readonly KeyFrame frame = new KeyFrame();
    }

    const int kBlockEntries = 8;
    [ThreadStatic] static BlockCache[] t_blocks;
    [ThreadStatic] static int t_blockNext;

    BlockCache LookupBlock(Vector3 p, Vector3 up, float alt)
    {
        var nc = Lookup(NeighbourhoodKey(p, up, alt));
        const float inv = 1f / kBlock;
        var bkey = new Vector3Int(Mathf.FloorToInt(p.x * inv), Mathf.FloorToInt(p.y * inv), Mathf.FloorToInt(p.z * inv));
        var blocks = t_blocks;
        if (blocks == null)
        {
            blocks = t_blocks = new BlockCache[kBlockEntries];
            for (int i = 0; i < kBlockEntries; i++) blocks[i] = new BlockCache();
        }
        for (int i = 0; i < kBlockEntries; i++)
        {
            var b = blocks[i];
            if (b.owner == this && b.nkey == nc.key && b.bkey == bkey) return b;
        }

        var slot = blocks[t_blockNext];
        t_blockNext = (t_blockNext + 1) % kBlockEntries;
        if (slot.prims.Length < nc.count) slot.prims = new Prim[nc.count];
        Vector3 centre = (new Vector3(bkey.x, bkey.y, bkey.z) + new Vector3(0.5f, 0.5f, 0.5f)) * kBlock - nc.frame.origin;
        float reach = airCap + wallDetailAmp + 0.8660254f * kBlock;
        int n = 0;
        for (int i = 0; i < nc.count; i++)
            if (LowerBound(nc.prims[i], centre) < reach) slot.prims[n++] = nc.prims[i];
        slot.count = n;
        slot.frame.CopyFrom(nc.frame);
        slot.owner = this;
        slot.nkey = nc.key;
        slot.bkey = bkey;
        return slot;
    }

    // ---- primitive evaluation (key-relative points and primitives) ----

    // One section ellipse (centre height cy, half-width rw, half-height rh)
    // in the segment's section frame, with an ellipsoidal cap along the axis
    // (da2: the squared axial offset, 0 within the segment's span): IQ's
    // normalised bound (g - 1) min(r), maxed with |d| - max(r). Both are
    // 1-Lipschitz lower bounds of the distance with the same zero set.
    static float SectionEllipse(float dw, float dv, float da2, float cy, float rw, float rh)
    {
        float y = dv - cy;
        float rmn = Mathf.Min(rw, rh), rmx = Mathf.Max(rw, rh);
        float x0 = dw / rw, y0 = y / rh;
        float g = Mathf.Sqrt(x0 * x0 + y0 * y0 + da2 / (rmn * rmn));
        return Mathf.Max((g - 1f) * rmn, Mathf.Sqrt(dw * dw + y * y + da2) - rmx);
    }

    // Tunnel segment (Task 5b): the section (one or two ellipses, scaled by
    // the radius at this arc length) over a sediment floor (a smooth max with
    // the floor plane), plus the river groove. rr: the radius here (the wall
    // detail is scaled by it). Every term is >= |q - c| - y1 (y1 = the
    // largest radius times the section's extent), so Capsule(y1) bounds it.
    float EvalTunnel(in Prim P, Vector3 q, out float rr)
    {
        Vector3 ab = P.b - P.a;
        float len2 = Vector3.Dot(ab, ab);
        float t = len2 > 1e-12f ? Mathf.Clamp01(Vector3.Dot(q - P.a, ab) / len2) : 0f;
        Vector3 c = P.a + ab * t;
        float r = TunnelRadiusAt(P.r, P.lake.y, P.lake.z, P.n1, P.n2, P.floorY, P.s0 + t * P.len);
        rr = r;
        Vector3 d = q - c;
        float dv = Vector3.Dot(d, P.up), dw = Vector3.Dot(d, P.e1);
        float da2 = Mathf.Max(Vector3.Dot(d, d) - dv * dv - dw * dw, 0f);
        float f = Mathf.Min(SectionEllipse(dw, dv, da2, P.e2.x * r, P.e2.y * r, P.e2.z * r),
                            SectionEllipse(dw, dv, da2, P.radii.x * r, P.radii.y * r, P.radii.z * r));
        float floorH = P.lake.x * r;
        f = CaveSdf.SmoothMax(f, floorH - dv, Mathf.Min(1.5f, 0.4f * r));
        if (P.groove)
        {
            Vector3 g = c + P.up * (floorH + 0.4f);   // the groove centre: floor + (1.2 - 0.8)
            f = Mathf.Min(f, (q - g).magnitude - kGrooveR);
        }
        return f;
    }

    // The wall detail on a tunnel is scaled by its local radius (crawlways
    // are not shredded): the factor min(1, r / 6).
    static float TunnelDetailScale(float rr) => Mathf.Min(1f, rr * 0.16666667f);

    // The lake bowl's centre in the cavern's local frame: 0.375 x its vertical radius over the floor, moved
    // (feedback C8, great caverns only: n2 > 0) by (s0, len) along e1, e2 toward a fall's mouth.
    static Vector3 LakeCentreLocal(in Prim P)
        => new Vector3(P.n2 > 0.5f ? P.s0 : 0f, P.floorY + 0.375f * P.lake.y, P.n2 > 0.5f ? P.len : 0f);

    static Vector3 LakeCentreWorld(in Prim P)
    {
        Vector3 l = LakeCentreLocal(P);
        return P.a + P.e1 * l.x + P.up * l.y + P.e2 * l.z;
    }

    // ---- solids (feedback round 4): a rounded box of rock added after the carve: a terrace's dams, a rift's
    // ledge, an end lake's island. a = centre, (e1, up, e2) its axes, radii = half sizes, r = edge radius. ----
    const float kSolidReach = 0.4f;   // the SmoothMax's reach: no effect from further out

    static float EvalRock(in Prim P, Vector3 q, float detail)
        => P.kind == kGour ? EvalGour(P, q) : P.kind == kFloorSeg ? EvalFloorSeg(P, q) : EvalSolid(P, q) - P.n1 * detail;

    static float EvalSolid(in Prim P, Vector3 q)
    {
        Vector3 d = q - P.a;
        float x = Vector3.Dot(d, P.e1), y = Vector3.Dot(d, P.up), z = Vector3.Dot(d, P.e2);
        float rr = Mathf.Min(P.r, Mathf.Min(P.radii.x, Mathf.Min(P.radii.y, P.radii.z)));
        float qx = Mathf.Abs(x) - (P.radii.x - rr), qy = Mathf.Abs(y) - (P.radii.y - rr), qz = Mathf.Abs(z) - (P.radii.z - rr);
        float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f), oz = Mathf.Max(qz, 0f);
        return Mathf.Sqrt(ox * ox + oy * oy + oz * oz) + Mathf.Min(Mathf.Max(qx, Mathf.Max(qy, qz)), 0f) - rr;
    }

    static float EvalCavern(in Prim P, Vector3 q)
    {
        Vector3 d = q - P.a;
        var local = new Vector3(Vector3.Dot(d, P.e1), Vector3.Dot(d, P.up), Vector3.Dot(d, P.e2));
        // round 4: a fault rift (n2 = 2) is a wedge (EvalRift)
        if (P.n2 > 1.5f) return Mathf.Max(EvalRift(P, local), -kCavernRxzMax);
        // Task 5d: not a bubble. Plan between an ellipse and a squircle
        // (the mean of the 2- and 4-norms: steeper walls, more headroom near
        // them), a flat floor, and a slab ceiling at b - a (x).
        // Task 8B: the floor plane may dip (slopes (b - a).yz along e1, e2), as a bedding plane
        Vector3 sl = P.b - P.a;
        float flo = P.floorY + sl.y * local.x + sl.z * local.z;
        float v = Mathf.Max(CavernShape(local, P.radii), (flo - local.y) / Mathf.Sqrt(1f + sl.y * sl.y + sl.z * sl.z));
        v = Mathf.Max(v, local.y - sl.x);
        if (P.lake.y > 0f)
            // a smooth union (k 1.5): the floor and the lake bowl met at a
            // hard rim where the wall detail broke specks off (Task 6 floater check)
            // the bowl clipped 0.3 ry over the floor (at the floor it left a plate under the wall detail): its dome used to reach up through a low hall's ceiling
            v = CaveSdf.SmoothMin(v, Mathf.Max(CaveSdf.Ellipsoid(local - LakeCentreLocal(P), P.lake), local.y - (P.floorY + 0.3f * P.radii.y)), 1.5f);
        // Task 7C: never below -kCavernRxzMax. A great cavern's interior reaches -150; clamped, every cavern stays
        // within lbMain, so the gate's lift still keeps thin roofs closed and the open-air early outs (lbAll) hold.
        // Only values more than 45 m inside the air change: no surface moves.
        return Mathf.Max(v, -kCavernRxzMax);
    }

    // 1.1: the cavern shape's zero set lies within 1.09 x its largest radius
    const float kCavernShapeBound = 1.1f;

    static float CavernShape(Vector3 l, Vector3 r)
    {
        float ux = l.x / r.x, uy = l.y / r.y, uz = l.z / r.z;
        float a2 = ux * ux, c2 = uz * uz;
        float g2 = Mathf.Sqrt(a2 + c2), g4 = Mathf.Sqrt(Mathf.Sqrt(a2 * a2 + c2 * c2));
        float gh = 0.5f * (g2 + g4);
        float G = Mathf.Sqrt(gh * gh + uy * uy);
        float rmx = Mathf.Max(r.x, Mathf.Max(r.y, r.z));
        // First-order distance (G - 1) / |grad G|: a near-unit gradient at the
        // wall. (The old (G - 1) min(r) had a gradient of only rmin / rmax at a
        // long cavern's ends, where the wall detail made floating specks.)
        // Maxed with the bounding sphere, which is all the bounds use.
        float g2s = Mathf.Max(g2, 1e-6f), g4s = Mathf.Max(g4, 1e-6f), g43 = g4s * g4s * g4s;
        float dux = 0.5f * (ux / g2s + ux * a2 / g43), duz = 0.5f * (uz / g2s + uz * c2 / g43);
        float gx = gh * dux / r.x, gy = uy / r.y, gz = gh * duz / r.z;
        float grad = Mathf.Sqrt(gx * gx + gy * gy + gz * gz) / Mathf.Max(G, 1e-6f);
        return Mathf.Max((G - 1f) / Mathf.Max(grad, 1e-6f), l.magnitude - kCavernShapeBound * rmx);
    }

    static float EvalSky(in Prim P, Vector3 q)
    {
        Vector3 d = q - P.a;
        float y = Vector3.Dot(d, P.up);
        float radial = (d - P.up * y).magnitude;
        return CaveSdf.Cylinder(radial, y, 0f, P.y1, P.r);
    }

    // Lake basin: open air above a cut surface B(rho) about the rim plane
    // (rho the lobed normalised radius, Task 5c): inside the rim the bed,
    // B = -depth S(rho) with S = 1 - smootherstep(rho0, 1, rho); outside it
    // the shore, B = Hs t^2 over the band (t = (rho - 1) / kShoreBand), which
    // meets the ground inside the band. Ground above B is removed (open to
    // the sky up to y1), so the carve is min(ground, B): it follows the
    // terrain, with no ring and no step; ground below B is untouched. The vertical distance is scaled by 1 / sqrt(1 + g^2), g the
    // steepest gradient of B, and maxed with two horizontal bounds to the
    // rhoMax ellipse ((rho - rhoMax) min r, |xz| - rhoMax max r). Every term
    // is 1-Lipschitz and none overestimates the distance, so the result is a
    // 1-Lipschitz SDF bound with the exact zero set: what the skip and cull
    // arguments need.
    static float EvalBasin(in Prim P, Vector3 q) => EvalBasin(P, q, out _);

    static float EvalBasin(in Prim P, Vector3 q, out float rho)
    {
        Vector3 d = q - P.a;
        float x = Vector3.Dot(d, P.e1), y = Vector3.Dot(d, P.up), z = Vector3.Dot(d, P.e2);
        float ux = x / P.radii.x, uz = z / P.radii.z;
        Vector3 ph = P.b - P.a;   // (p2, p3, Hs)
        float th = Mathf.Atan2(uz, ux);
        float L = 1f + P.lake.y * Mathf.Cos(2f * th + ph.x) + P.lake.z * Mathf.Cos(3f * th + ph.y) + kLobeWiggle * Mathf.Cos(5f * th + ph.x + ph.y);
        rho = Mathf.Sqrt(ux * ux + uz * uz) / L;
        float ts = Mathf.Clamp01((rho - 1f) * (1f / kShoreBand));
        // review I3: the bowl's deepest point moves toward the low side by
        // lake.x (in units of the radii; a translation, so the Lipschitz bound
        // of rho holds for it too)
        float fa = P.count * 0.0174532924f;
        float bx = ux - P.lake.x * Mathf.Cos(fa), bz = uz - P.lake.x * Mathf.Sin(fa);
        float rhoB = Mathf.Sqrt(bx * bx + bz * bz);   // no lobes: L's angle is undefined at the centre
        // the shallower of the shifted and the centred bowl: deeper toward the
        // low side, shallow shelves uphill, and still 0 at the rim (no step)
        float bed = -P.radii.y * Mathf.Min(1f - CaveSdf.Smootherstep(P.floorY, 1f, rhoB), 1f - CaveSdf.Smootherstep(P.floorY, 1f, rho * 0.85f))
                    + ph.z * ts * ts;
        float v = Mathf.Max(bed - y, y - P.y1) * P.s0;
        float outside = Mathf.Max((rho - P.len) * P.n1, Mathf.Sqrt(x * x + z * z) - P.len * P.n2);
        return Mathf.Max(v, outside);
    }

    // The bed noise only inside the rim (no ring of dents round the shore).
    static float BasinNoise(in Prim P, float rho, float dn) => P.r * dn * (1f - TerrainNoise.Smoothstep(0.85f, 1f, rho));

    // Cliff mouth segment (Task 5): a tapered capsule with a flat floor (as
    // a tunnel's, at axis - 0.6 r), radius P.r at a -> P.y1 at b. Its point
    // gets a share of the warp that runs P.n1 at a -> P.n2 at b (by the
    // unwarped point's projection, so it is continuous across joints): the
    // mouth end stays on the cliff foot, the node end matches the cavern's
    // and tunnels' full warp. pr: unwarped, q: fully warped (key-relative).
    // rr: the radius at the closest axis point (the crown gate's), arc: its
    // arc length from the mouth (P.s0 at a).
    static float EvalMouth(in Prim P, Vector3 pr, Vector3 q, float detail, out float rr, out float arc)
    {
        Vector3 ab = P.b - P.a;
        float len2 = Vector3.Dot(ab, ab);
        float t0 = len2 > 1e-12f ? Mathf.Clamp01(Vector3.Dot(pr - P.a, ab) / len2) : 0f;
        float share = P.n1 + (P.n2 - P.n1) * t0;
        Vector3 qm = pr + (q - pr) * share;
        float t = len2 > 1e-12f ? Mathf.Clamp01(Vector3.Dot(qm - P.a, ab) / len2) : 0f;
        Vector3 c = P.a + ab * t;
        rr = P.r + (P.y1 - P.r) * t;
        arc = P.s0 + t * P.len;
        float f;
        if (P.lake.y > 1f)
        {
            // a grotto's opening (Task 5c): a wide ellipse (rr * wf by rr)
            // over the flat floor
            Vector3 d = qm - c;
            float dv = Vector3.Dot(d, P.up), dw = Vector3.Dot(d, P.e1);
            float da2 = Mathf.Max(Vector3.Dot(d, d) - dv * dv - dw * dw, 0f);
            f = Mathf.Max(SectionEllipse(dw, dv, da2, 0f, rr * P.lake.y, rr), -(kFloorFrac * rr) - dv);
        }
        else f = CaveSdf.FlatCapsule(qm, c, rr, P.up, kFloorFrac * rr);
        // The mouth stretch is cut at the cliff face plane, in the
        // UNwarped point (a fixed world plane): its start, outside the face,
        // would otherwise dig the gentle foot ground in shallow patches (the
        // floor 0.3 m under it plus the wall detail: thin skins and slivers).
        // The warp share moves the tube by less than its 2 m margin, so it
        // still crosses the face. radii.y = 1 marks the plane (e2 = the face
        // normal, radii.x = ext: the plane's offset from a).
        // (minus the wall detail, which the caller adds to the whole term:
        // the plane itself stays put, so the detail cannot seal the face)
        if (P.radii.y > 0f) f = Mathf.Max(f, Vector3.Dot(pr - P.a, P.e2) + P.radii.x - detail);
        return f;
    }

    // A mouth's open term: g = 1 for the first P.lake.x metres of arc, fading
    // to closed (+gateLift) over kMouthFade. kFar on segments with no open stretch.
    float MouthOpen(in Prim P, float v, float arc)
        => P.lake.x > 0f ? v + TerrainNoise.Smoothstep(P.lake.x, P.lake.x + kMouthFade, arc) * gateLift : kFar;

    // Tunnels, caverns and skylights (AirSdf takes basins and mouths
    // separately, at their own warp).
    float Eval(in Prim P, Vector3 q)
    {
        switch (P.kind)
        {
            case kTunnel: return EvalTunnel(P, q, out _);
            case kCavern:
            case kGrotto: return EvalCavern(P, q);
            default: return EvalSky(P, q);
        }
    }

    // A rigorous lower bound of Eval(P, q) for any q within warpBound of p,
    // from the unwarped p. Tunnel, mouth and skylight SDFs are bounded by a
    // 1-Lipschitz shape of the max radius (the groove lies inside the max
    // radius; a mouth's flat capsule is >= the capsule of max(r, y1) at its
    // own point, which moves by at most warpBound); the ellipsoid value is
    // >= |q - centre| - max(r). A basin is 1-Lipschitz itself, its point
    // moves by at most basinWarp * warpBound, and its bed noise adds at
    // least -r.
    float LowerBound(in Prim P, Vector3 p)
    {
        switch (P.kind)
        {
            case kTunnel: return CaveSdf.Capsule(p, P.a, P.b, P.y1) - warpBound;
            case kGroup: return kFar;   // headers carry nothing; their members are bounded one by one
            case kMouth: return CaveSdf.Capsule(p, P.a, P.b, Mathf.Max(P.r, P.y1) * Mathf.Max(1f, P.lake.y)) - warpBound;
            case kSky: return EvalSky(P, p) - warpBound;
            case kBasin: return EvalBasin(P, p) - basinWarp * warpBound - P.r;
            case kChannel: return EvalChannel(P, p);   // unwarped
            case kSolid: return EvalSolid(P, p) - warpBound;   // rock: matters only within kSolidReach of it
            case kGour: return EvalGour(P, p) - warpBound;
            case kFloorSeg: return EvalFloorSeg(P, p) - warpBound;
            case kCavernic: return CavernicOuter(P, p);   // unwarped, exact bound
            default:
            {
                // a rift (round 5): its wedge is itself a distance bound - the sphere round it (r ~140 m) made every
                // chunk in it "may carve", hundreds of empty chunks queued (the ledge's colliders came too late)
                if (P.n2 > 1.5f) return EvalRift(P, Local(P, p)) - warpBound;
                float lo = EllipsoidLowerBound((p - P.a).magnitude - warpBound, P.radii * kCavernShapeBound);
                if (P.lake.y > 0f)
                {
                    Vector3 lc = LakeCentreWorld(P);
                    lo = Mathf.Min(lo, EllipsoidLowerBound((p - lc).magnitude - warpBound, P.lake)) - 0.375f;   // the smooth union dips k / 4
                }
                return lo;
            }
        }
    }

    // Lower bound of a main primitive at the warped point itself.
    static float LowerBoundAt(in Prim P, Vector3 q)
    {
        if (P.kind == kTunnel) return CaveSdf.Capsule(q, P.a, P.b, P.y1);
        if (P.kind == kGroup) return kFar;
        if (P.kind >= kSolid) return EvalRock(P, q, 0f) - (P.kind == kSolid ? P.n1 * 2.5f : 0f);   // (roughness bounded by the detail's 2.5 m)
        if (P.kind == kCavern && P.n2 > 1.5f) return EvalRift(P, Local(P, q));
        float lo = EllipsoidLowerBound((q - P.a).magnitude, P.radii * kCavernShapeBound);
        if (P.lake.y > 0f) lo = Mathf.Min(lo, EllipsoidLowerBound((q - LakeCentreWorld(P)).magnitude, P.lake)) - 0.375f;
        return lo;
    }

    // CaveSdf.Ellipsoid is >= |q| - max(r) (and >= -max(r)).
    static float EllipsoidLowerBound(float dist, Vector3 r)
        => dist - Mathf.Max(r.x, Mathf.Max(r.y, r.z));

    // Signed fBm (CaveSdf.SignedFbm3's octave weights and band-limit fades)
    // over channels ch0 .. ch0 + octaves - 1 at the key-relative point x:
    // octave o samples the value noise at lattice base + (fraction + x k).
    static float FbmSplit(KeyFrame F, int ch0, int octaves, Vector3 x, uint seed, float fw, float gain = 0.5f, int ridgeOctave = -1)
    {
        float s = 0f, amp = 0.5f, norm = 0f;
        for (int o = 0; o < octaves; o++)
        {
            norm += amp;
            var c = F.ch[ch0 + o];
            float w = TerrainNoise.DetailFade(fw * c.k, 1f);
            if (w > 0f)
            {
                float n = 2f * CaveSdf.VNoise3Split(c.ix, c.iy, c.iz, c.fx + x.x * c.k, c.fy + x.y * c.k, c.fz + x.z * c.k,
                                                    seed + (uint)(o * 131)) - 1f;
                // Task 5d: a ridged octave: cupped hollows with sharp rims (dissolution scallops)
                // (a soft |n|: a hard crest made rims thinner than a voxel that
                // broke off as specks; stays in [-1, 1])
                if (o == ridgeOctave) n = 1.6f - 2f * Mathf.Sqrt(n * n + 0.09f);
                s += amp * w * n;
            }
            amp *= gain;
        }
        return s / norm;
    }

    // Domain warp of the key-relative point pr: 2-octave fBm per axis,
    // projected onto the tangent plane so floors and the lake level stay at
    // their true altitude.
    Vector3 Warp(Vector3 pr, Vector3 up, float fw, KeyFrame F)
    {
        if (warpAmp <= 0f) return pr;
        var w = new Vector3(
            FbmSplit(F, 0, 2, pr, warpSeed, fw, warpGain),
            FbmSplit(F, 2, 2, pr, warpSeed + 17u, fw, warpGain),
            FbmSplit(F, 4, 2, pr, warpSeed + 34u, fw, warpGain)) * warpAmp;
        return pr + w - up * Vector3.Dot(w, up);
    }

    // The wall-detail fBm in [-1, 1] at the warped key-relative point (0 when
    // neither the walls nor a basin bed use it).
    float DetailNoise(Vector3 q, float fw, KeyFrame F)
        => wallDetailAmp > 0f || basinNoise ? FbmSplit(F, 6, 3, q, detailSeed, fw, 0.3f, 1) : 0f;

    // Task 5d: the wall detail. Lumps (octave 0) and scallops (the ridged
    // octave, gain 0.4), plus bedding: a sawtooth on the altitude (1.4 m
    // layers, a slow rise then a quicker drop: shelves and small overhangs).
    // The slopes are kept near 1 x wallDetailAmp / 2 so the relief makes no
    // floating chips (the noise-terrain floater rule).
    // whose phase the lumps tilt (dip). In [-1, 1]: |detail| <= wallDetailAmp
    // as before, which is all the skip and cull bounds use.
    // 2026-12-18: rockBlocks of the amplitude goes to RockBlocks (still in
    // [-1, 1], so the bound is unchanged). q: the warped key-relative point.
    float WallDetail(float dn, float alt, Vector3 q, KeyFrame F)
    {
        if (wallDetailAmp <= 0f) return 0f;
        float x = alt * 0.71428573f + 0.3f * dn;
        float t = x - Mathf.Floor(x);
        float st = t < 0.55f ? t * 1.8181819f : (1f - t) * 2.2222223f;
        float n = 0.85f * dn + 0.15f * (2f * st - 1f);
        if (rockBlocks > 0f) n = (1f - rockBlocks) * n + rockBlocks * RockBlocks(q, F.key);
        return wallDetailAmp * n;
    }

    const float kRockJitter = 0.7f;

    static Vector3 RockUnit(uint h)
        => new Vector3((h & 1023u) * (1f / 1023f), ((h >> 10) & 1023u) * (1f / 1023f), ((h >> 20) & 1023u) * (1f / 1023f));

    // Feature point of rock cell (k + c), relative to the point (cell units;
    // f = the point's fraction in cell k).
    Vector3 RockFeature(int kx, int ky, int kz, int cx, int cy, int cz, float fx, float fy, float fz)
    {
        uint h = TerrainNoise.Hash(unchecked((uint)(kx + cx)), unchecked((uint)(ky + cy + (kz + cz) * 157)), rockSeed);
        Vector3 j = RockUnit(h);
        return new Vector3(cx + 0.5f + kRockJitter * (j.x - 0.5f) - fx,
                           cy + 0.5f + kRockJitter * (j.y - 0.5f) - fy,
                           cz + 0.5f + kRockJitter * (j.z - 0.5f) - fz);
    }

    // Rock blocks in [-1, 1] (2026-12-18): Voronoi cells of rockCell metres,
    // anchored to the world through the key (cell = key * rockN + local), so
    // neighbouring keys agree. The distance to the cell's nearest border
    // (planar: iq's two-pass border distance) ramps over rockBevel from a crack
    // (-1, recessed) to the block face; each block gets its own height and a
    // tilt, so the faces are flat and at odd angles. Continuous: the tilt is
    // scaled by the ramp, which is 0 on every border.
    float RockBlocks(Vector3 q, Vector3Int key)
    {
        float half = 0.5f * cellSize;
        float lx = (q.x + half) * rockInv, ly = (q.y + half) * rockInv, lz = (q.z + half) * rockInv;
        float flx = Mathf.Floor(lx), fly = Mathf.Floor(ly), flz = Mathf.Floor(lz);
        float fx = lx - flx, fy = ly - fly, fz = lz - flz;
        int kx = key.x * rockN + (int)flx, ky = key.y * rockN + (int)fly, kz = key.z * rockN + (int)flz;

        float best = 1e9f;
        int nx = 0, ny = 0, nz = 0;
        Vector3 mr = default;
        for (int i = 0; i < 27; i++)
        {
            int cx = i % 3 - 1, cy = (i / 3) % 3 - 1, cz = i / 9 - 1;
            Vector3 r = RockFeature(kx, ky, kz, cx, cy, cz, fx, fy, fz);
            float d2 = r.x * r.x + r.y * r.y + r.z * r.z;
            if (d2 < best) { best = d2; nx = cx; ny = cy; nz = cz; mr = r; }
        }
        float e = 1e9f;
        for (int i = 0; i < 27; i++)
        {
            if (i == 13) continue;
            int cx = nx + i % 3 - 1, cy = ny + (i / 3) % 3 - 1, cz = nz + i / 9 - 1;
            Vector3 r = RockFeature(kx, ky, kz, cx, cy, cz, fx, fy, fz);
            float dx = r.x - mr.x, dy = r.y - mr.y, dz = r.z - mr.z;
            float l2 = dx * dx + dy * dy + dz * dz;
            if (l2 > 1e-6f)
                e = Mathf.Min(e, (0.5f * (mr.x + r.x) * dx + 0.5f * (mr.y + r.y) * dy + 0.5f * (mr.z + r.z) * dz) / Mathf.Sqrt(l2));
        }
        float c = Mathf.Clamp01(e * rockCell / rockBevel);
        uint h2 = TerrainNoise.Hash(unchecked((uint)(kx + nx)), unchecked((uint)(ky + ny + (kz + nz) * 157)), rockSeed + 1u);
        Vector3 g = RockUnit(h2);
        float tilt = Mathf.Clamp(-(mr.x * (2f * g.x - 1f) + mr.y * (2f * g.y - 1f) + mr.z * (2f * g.z - 1f)), -1f, 1f);
        float hv = (h2 >> 30) * (1f / 3f);
        float u = c * (0.6f + 0.4f * hv + 0.3f * tilt);
        return Mathf.Clamp(u * 1.5384616f - 1f, -1f, 1f);
    }

    // ---- public entry points ----

    // The carved density: SmoothMin(dBase, gated air, carveBlend), where the
    // carve only acts if the gated air is below airCap. dBase is the uncarved
    // density at p; baseAt(x) returns the uncarved density at x and is called
    // only when a cliff mouth can affect p. Bit-identical (returns dBase)
    // outside [BandLow, BandHigh] unless a skylight or basin can reach p.
    // roofScale: the blended Biome.densityPerMetre at p (density units per
    // metre of rock). The gate's roofMin and roofBand are multiplied by it so
    // roofs stay roofMin METRES thick whatever the biome's density slope.
    public float Carve(Vector3 p, float dBase, float fw, Func<Vector3, float> baseAt, float roofScale = 1f)
    {
        UpAlt(p, out Vector3 up, out float alt);
        if (alt < bandLo || alt > skyHi) return dBase;
        float thr = Mathf.Min(dBase + carveBlend, airCap);
        if (thr <= lbAll) return dBase;                 // e.g. open air well above the ground
        bool inBand = alt <= bandHi;
        if (!inBand && !hasOpen) return dBase;
        var block = LookupBlock(p, up, alt);
        if (block.count == 0) return dBase;
        return CarveWith(p, up, alt, inBand, dBase, fw, baseAt, roofScale, block.frame, block.prims, block.count, out _, out _, out _);
    }

    // Test hook: the gated air Carve compares with airCap at p (kFar where
    // Carve returns dBase before computing it). The carve has a kink where
    // this equals airCap; parity tests skip points next to it. crownUsed:
    // a cliff mouth reached p, so the crown gate read baseAt at crownPos
    // (parity tests propagate the base field's own error there through the
    // gate's gain).
    internal float CarveAir(Vector3 p, float dBase, float fw, Func<Vector3, float> baseAt, float roofScale, out bool crownUsed)
        => CarveAir(p, dBase, fw, baseAt, roofScale, out crownUsed, out _);

    internal float CarveAir(Vector3 p, float dBase, float fw, Func<Vector3, float> baseAt, float roofScale,
                            out bool crownUsed, out Vector3 crownPos)
    {
        crownUsed = false;
        crownPos = default;
        UpAlt(p, out Vector3 up, out float alt);
        if (alt < bandLo || alt > skyHi) return kFar;
        float thr = Mathf.Min(dBase + carveBlend, airCap);
        if (thr <= lbAll) return kFar;
        bool inBand = alt <= bandHi;
        if (!inBand && !hasOpen) return kFar;
        var block = LookupBlock(p, up, alt);
        if (block.count == 0) return kFar;
        CarveWith(p, up, alt, inBand, dBase, fw, baseAt, roofScale, block.frame, block.prims, block.count, out float air, out crownUsed, out crownPos);
        return air;
    }

    [ThreadStatic] static KeyFrame t_refFrame;

    // Same carve evaluated from a freshly built neighbourhood of the given
    // radius (no cache). radius 2 = the 5x5x5 reference the tests compare to.
    internal float CarveReference(Vector3 p, float dBase, float fw, Func<Vector3, float> baseAt, int radius, float roofScale = 1f)
    {
        UpAlt(p, out Vector3 up, out float alt);
        if (alt < bandLo || alt > skyHi) return dBase;
        float thr = Mathf.Min(dBase + carveBlend, airCap);
        if (thr <= lbAll) return dBase;
        bool inBand = alt <= bandHi;
        if (!inBand && !hasOpen) return dBase;
        var key = NeighbourhoodKey(p, up, alt);
        var list = new List<Prim>(256);
        BuildPrims(key, radius, list);
        AddGreatCaverns(key, list);
        AddExplicitBasins(key, list);
        var f = t_refFrame ??= new KeyFrame();
        BuildFrame(key, f);
        var prims = new Prim[list.Count];
        for (int i = 0; i < prims.Length; i++) prims[i] = Rel(list[i], f.origin);
        return CarveWith(p, up, alt, inBand, dBase, fw, baseAt, roofScale, f, prims, prims.Length, out _, out _, out _);
    }

    float CarveWith(Vector3 p, Vector3 up, float alt, bool inBand, float dBase, float fw, Func<Vector3, float> baseAt,
                    float roofScale, KeyFrame F, Prim[] prims, int count, out float airOut, out bool crownUsed, out Vector3 crownPos)
    {
        airOut = kFar;
        crownUsed = false;
        crownPos = default;
        float k = carveBlend;
        float thr = Mathf.Min(dBase + k, airCap);  // a gated term >= thr cannot change the result
        float gLo = roofMin * roofScale, gHi = (roofMin + roofBand) * roofScale;
        float g = TerrainNoise.Smoothstep(gLo, gHi, dBase);
        float liftMain = (1f - g) * gateLift;
        bool needMain = inBand && lbMain - wallDetailAmp + liftMain < thr;
        // one correctly rounded subtraction, as on the GPU (exact whenever
        // |p| >= |O|, e.g. everywhere on the planet)
        Vector3 pr = p - F.origin;

        // Pass 1, unwarped: can anything reach? (skips the noise for most samples)
        bool any = false;
        for (int i = 0; i < count && !any; i++)
        {
            int kind = prims[i].kind;
            if (kind >= kSky) { any = LowerBound(prims[i], pr) - wallDetailAmp < thr; continue; }
            if (!inBand) continue;
            if (needMain) any = LowerBound(prims[i], pr) - wallDetailAmp + liftMain < thr;
        }
        if (!any) return dBase;

        // Pass 2, warped. (Skipping a term that cannot get below thr never
        // changes the result, so the skips are exact.)
        Vector3 q = Warp(pr, up, fw, F);
        float dn = DetailNoise(q, fw, F);
        float detail = WallDetail(dn, alt, q, F);
        Vector3 qb = pr + (q - pr) * basinWarp;
        float sMain = kFar, sMouth = kFar, mouthR = 0f, sSky = kFar, sBasin = kFar, sGrotto = kFar;
        // Task 6: the main cavern this point lies deepest in hosts the
        // speleothems (lobes never do: a host switch would slice formations
        // into floating pieces), applied wherever any cavern's air is
        float hostV = kFar, anyV = kFar, sCav = kFar, sTun = kFar, sSolid = kFar;
        float twilight = 0f, sSkyLight = kFar;   // Task 7A: CaveLight's twilight near openings
        int host = -1;
        for (int i = 0; i < count; i++)
        {
            int kind = prims[i].kind;
            if (kind == kCavernic) { sBasin = Mathf.Min(sBasin, EvalCavernic(prims[i], pr, fw)); continue; }   // open air, unwarped, a plain min
            if (kind == kSky) { float vs = EvalSky(prims[i], q); sSky = Mathf.Min(sSky, vs); sSkyLight = Mathf.Min(sSkyLight, vs); continue; }
            if (kind == kChannel) { sBasin = Mathf.Min(sBasin, EvalChannel(prims[i], pr)); continue; }
            if (kind == kBasin) { float vb = EvalBasin(prims[i], qb, out float rb); sBasin = Mathf.Min(sBasin, vb + BasinNoise(prims[i], rb, dn)); continue; }
            if (kind == kMouth)
            {
                // crown-gated everywhere (sMouth), and open (g = 1) on the
                // mouth stretch: min over mouths of v + min(crown lift, open
                // lift) splits into these two terms
                float v = EvalMouth(prims[i], pr, q, detail, out float rr, out float arc);
                if (v < sMouth) { sMouth = v; mouthR = rr; }
                sSky = Mathf.Min(sSky, MouthOpen(prims[i], v, arc));
                if (v < CaveLight.MouthNear) twilight = Mathf.Max(twilight, 1f - TerrainNoise.Smoothstep(CaveLight.MouthLo, CaveLight.MouthHi, arc));
                continue;
            }
            if (kind >= kSolid)
            {
                // rock added back: rounded boxes (dams, ledges, islands), gour rims, floor stretches; joined after the
                // carve (SmoothMax 0.4)
                if (inBand) sSolid = Mathf.Min(sSolid, EvalRock(prims[i], q, detail));
                continue;
            }
            if (kind == kGrotto)
            {
                // a grotto's cavern: main-gated like a cavern, but above the band too
                if (LowerBoundAt(prims[i], q) + detail + liftMain >= thr) continue;
                float vg = EvalCavern(prims[i], q);
                sGrotto = Mathf.Min(sGrotto, vg);
                anyV = Mathf.Min(anyV, vg);
                if (vg < hostV) { hostV = vg; host = i; }
                continue;
            }
            if (!inBand) continue;
            if (!needMain) continue;
            // cheap exact-input bound first: a primitive that cannot get
            // below thr is irrelevant (saves the tunnel radius noise)
            // (min(detail, 0): a tunnel's detail is scaled by <= 1, so its
            // term is >= v + min(detail, 0))
            // (the same skip as the GPU's, airCap + the cavern/tunnel blend:
            // both evaluate the same terms, so the smooth union below matches)
            if (kind == kGroup || LowerBoundAt(prims[i], q) + Mathf.Min(detail, 0f) >= airCap + kMainBlend) continue;
            if (kind == kTunnel)
            {
                float v = EvalTunnel(prims[i], q, out float rr);
                sTun = Mathf.Min(sTun, v + detail * (TunnelDetailScale(rr) - 1f));
            }
            else
            {
                float vc = EvalCavern(prims[i], q);
                sCav = Mathf.Min(sCav, vc);
                anyV = Mathf.Min(anyV, vc);
                if (vc < hostV && prims[i].n2 == 0f) { hostV = vc; host = i; }
            }
        }

        // Caverns and tunnels join smoothly: a tunnel running just under a
        // cavern floor left a thin rock sheet that the wall detail broke into
        // floating specks (Task 6 floater rule). >= min - kMainBlend / 4 (lbMain).
        sMain = CaveSdf.SmoothMin(sCav, sTun, kMainBlend);
        CaveLight.SetTwilight(Mathf.Max(twilight, 1f - TerrainNoise.Smoothstep(0f, CaveLight.SkyHi, sSkyLight)));
        float air = sSky + detail;                                   // skylights, mouth stretches: g = 1
        if (needMain) air = Mathf.Min(air, sMain + detail + liftMain);
        if (lbMain - wallDetailAmp + liftMain < thr) air = Mathf.Min(air, sGrotto + detail + liftMain);
        if (sMouth + detail < thr)
        {
            // Crown gate (cliff mouths past their open stretch): rock must
            // stand above the tunnel's crown, so a mouth tunnel never breaks
            // through a thin roof.
            crownUsed = true;
            crownPos = p + up * (mouthR + roofMin);
            float crown = baseAt(crownPos);
            float gR = TerrainNoise.Smoothstep(gLo, gHi, crown);
            air = Mathf.Min(air, sMouth + detail + (1f - gR) * gateLift);
        }
        airOut = Mathf.Min(air, sBasin);
        float d = air < airCap ? CaveSdf.SmoothMin(dBase, air, k) : dBase;
        // Lake basins (g = 1) join with a plain min: the bowl meets the
        // ground tangentially at its rim, where a smooth min would dig a
        // carveBlend-deep trench all round the shore. The smootherstep
        // profile is the soft rim. A basin term >= thr can change nothing.
        if (sBasin < airCap) d = Mathf.Min(d, sBasin);
        // Task 6: speleothems and boulders, solid, unioned onto the carve
        // inside the host cavern's air
        // (any cavern's or tunnel's air: a stalagmite over a tunnel that runs
        // under the floor must not be cut off where the tunnel is)
        if (host >= 0 && Mathf.Min(anyV, sMain) + detail < 0f)
        {
            float fv = Formations(prims[host], q, dn, fw);
            if (fv < kFar) d = CaveSdf.SmoothMax(d, -fv, 0.6f);
        }
        if (sSolid < kSolidReach) d = CaveSdf.SmoothMax(d, -sSolid, 0.4f);
        return d;
    }

    // The ungated union of the air primitives at p (warp, wall detail and
    // basin bed noise included), clipped to airCap: a value >= airCap means
    // "no cave near".
    public float AirSdf(Vector3 p, float fw)
    {
        UpAlt(p, out Vector3 up, out float alt);
        if (alt < bandLo || alt > skyHi) return airCap;
        bool inBand = alt <= bandHi;
        if (!inBand && !hasOpen) return airCap;
        var cache = Lookup(NeighbourhoodKey(p, up, alt));
        Vector3 pr = p - cache.frame.origin;
        Vector3 q = Warp(pr, up, fw, cache.frame);
        float dn = DetailNoise(q, fw, cache.frame);
        float detail = WallDetail(dn, alt, q, cache.frame);
        Vector3 qb = pr + (q - pr) * basinWarp;
        float s = kFar, sb = kFar;
        for (int i = 0; i < cache.count; i++)
        {
            int kind = cache.prims[i].kind;
            if (!inBand && kind < kSky) continue;
            if (kind == kCavernic) { sb = Mathf.Min(sb, EvalCavernic(cache.prims[i], pr, fw)); continue; }
            if (kind == kGroup || kind >= kSolid) continue;   // (solids add rock: no air)
            if (kind == kChannel) sb = Mathf.Min(sb, EvalChannel(cache.prims[i], pr));
            else if (kind == kBasin) { float vb = EvalBasin(cache.prims[i], qb, out float rb); sb = Mathf.Min(sb, vb + BasinNoise(cache.prims[i], rb, dn)); }
            else if (kind == kMouth) s = Mathf.Min(s, EvalMouth(cache.prims[i], pr, q, detail, out _, out _));
            else if (kind == kTunnel)
            {
                float vt = EvalTunnel(cache.prims[i], q, out float rr);
                s = Mathf.Min(s, vt + detail * (TunnelDetailScale(rr) - 1f));
            }
            else s = Mathf.Min(s, Eval(cache.prims[i], q));
        }
        float v = s + detail;
        if (sb < kFar) v = Mathf.Min(v, sb);
        return Mathf.Min(v, airCap);
    }

    // Conservative: false only if no primitive can put air (or change the
    // sign of the density) anywhere in the box. A primitive counts when its
    // padded bounds (radius + warp bound + wallDetailAmp + carveBlend, the
    // gate only ever raises the air, so nothing more is needed) overlap the
    // box. Tunnels, caverns, cavern lakes, cliff mouths, skylights and lake
    // basins are all covered: the primitives come from the same cached
    // neighbourhoods (the radius-1 block and the explicit basins that reach
    // the key) that Carve itself uses.
    public bool MayCarve(Vector3 boxMin, Vector3 boxMax)
    {
        Vector3 c = (boxMin + boxMax) * 0.5f;
        float half = (boxMax - boxMin).magnitude * 0.5f;

        // Altitude range of the box.
        float altLo, altHi;
        if (!frame.planet) { altLo = boxMin.y; altHi = boxMax.y; }
        else
        {
            double dx = Mathf.Max(Mathf.Max(boxMin.x - frame.center.x, 0f), frame.center.x - boxMax.x);
            double dy = Mathf.Max(Mathf.Max(boxMin.y - frame.center.y, 0f), frame.center.y - boxMax.y);
            double dz = Mathf.Max(Mathf.Max(boxMin.z - frame.center.z, 0f), frame.center.z - boxMax.z);
            altLo = (float)(System.Math.Sqrt(dx * dx + dy * dy + dz * dz) - frame.radius);
            double fx = Mathf.Max(Mathf.Abs(frame.center.x - boxMin.x), Mathf.Abs(frame.center.x - boxMax.x));
            double fy = Mathf.Max(Mathf.Abs(frame.center.y - boxMin.y), Mathf.Abs(frame.center.y - boxMax.y));
            double fz = Mathf.Max(Mathf.Abs(frame.center.z - boxMin.z), Mathf.Abs(frame.center.z - boxMax.z));
            altHi = (float)(System.Math.Sqrt(fx * fx + fy * fy + fz * fz) - frame.radius);
        }
        if (altHi < bandLo || altLo > skyHi) return false;
        if (altLo > bandHi && !hasOpen) return false;

        // Neighbourhood keys the box touches (from its corners).
        Vector3Int kmin = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue);
        Vector3Int kmax = new Vector3Int(int.MinValue, int.MinValue, int.MinValue);
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) != 0 ? boxMax.x : boxMin.x,
                                     (i & 2) != 0 ? boxMax.y : boxMin.y,
                                     (i & 4) != 0 ? boxMax.z : boxMin.z);
            UpAlt(corner, out Vector3 up, out float alt);
            var k = NeighbourhoodKey(corner, up, alt);
            kmin = Vector3Int.Min(kmin, k);
            kmax = Vector3Int.Max(kmax, k);
        }
        if ((kmax.x - kmin.x + 1) * (kmax.y - kmin.y + 1) * (kmax.z - kmin.z + 1) > 27) return true;

        bool inBand = altLo <= bandHi;
        float reach = carveBlend + wallDetailAmp + half;
        for (int z = kmin.z; z <= kmax.z; z++)
            for (int y = kmin.y; y <= kmax.y; y++)
                for (int x = kmin.x; x <= kmax.x; x++)
                {
                    var key = new Vector3Int(x, y, z);
                    // Never run a mouth site search here (review I1: the
                    // chunk-skip test runs on the main thread). A key with an
                    // unresolved mouth is judged without building it.
                    if (mouthsOn && !KeyMouthsReady(key))
                    {
                        if (MayCarveUnready(key, c, half, inBand, reach)) return true;
                        continue;
                    }
                    var nc = Lookup(key);
                    Vector3 cr = c - nc.frame.origin;
                    for (int i = 0; i < nc.count; i++)
                    {
                        if (!inBand && nc.prims[i].kind < kSky) continue;
                        if (LowerBound(nc.prims[i], cr) < reach) return true;
                    }
                }
        return false;
    }

    [ThreadStatic] static List<Prim> t_mayBuild;

    // MayCarve for a key whose mouths are not all resolved: conservative for
    // each unresolved entrance node (true if the box lies within the reach any
    // mouth of it could have: mouthReach + the influence pad of its radial
    // line, and below the highest mouth top), exact for everything else (the
    // key's list without the unresolved mouths, built uncached). Only the
    // chunk skip depends on it; carving never does.
    bool MayCarveUnready(Vector3Int key, Vector3 c, float half, bool inBand, float reach)
    {
        float pad = kMouthRMax + warpBound + wallDetailAmp + carveBlend + airCap + half + 1f;
        for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!TryGetNode(new Vector3Int(key.x + dx, key.y + dy, key.z + dz), out var n) || !n.entrance) continue;
                    if (MouthResolved(n.cell)) continue;
                    if (Tangential(c, n, frame.Up(n.pos)) <= mouthReach + pad) return true;
                }
        var list = t_mayBuild ??= new List<Prim>(128);
        list.Clear();
        t_peekOnly = true;
        try { BuildKeyPrims(key, list); }
        finally { t_peekOnly = false; }
        for (int i = 0; i < list.Count; i++)
        {
            if (!inBand && list[i].kind < kSky) continue;
            if (LowerBound(list[i], c) < reach) return true;   // world-space prims and point: LowerBound is translation-invariant
        }
        return false;
    }

    // ---- speleothems (Task 6) ----
    //
    // Per cavern (and lobe and grotto cavern), a grid of speleoCell cells in
    // the cavern's plan (local x, z). A cell holds a formation with chance
    // speleoDensity, x 0.6-1.8 along ceiling cracks (lines along the
    // cavern's long axis every 9 m) and x 1.8 in grotto show caverns: a
    // stalactite hanging from the ceiling (its base embedded wallDetailAmp
    // + 1.5 m into the rock), and with chance pStalagmite a stalagmite under
    // it on the floor; when the two nearly meet they become a column. A cell
    // may instead hold a breakdown boulder (pBoulder) on the floor. Shapes:
    // a concave taper with drip rings and the wall detail on the radius,
    // not cones. Nothing within 3.5 m of the cavern's long axis or 6 m of
    // its centre (the walkway and the tunnels' attach point), nothing over a
    // lake, nothing near the plan's edge. A formation whose base radius is
    // under 1.5 x the sample spacing fades out (coarse LODs). The value is
    // a distance bound (negative inside the rock formation); the carve
    // takes SmoothMax(d, -value, 0.6).
    internal struct Formation
    {
        public float fx, fz, top, floor, Lt, Lm, rb, phase;   // plan position, ceiling and floor (local y), lengths, base radius
        public bool mite, boulder, slab;
        public float rB;                                       // block size class (2-4 m)
        public float hx, hy, hz, cy, cyaw, syaw;               // Task 8B: the block's half sizes, centre height, yaw
    }

    // Formation of cell (ix, iz) of cavern prim P; false if the cell is empty.
    bool FormationAt(in Prim P, int ix, int iz, float fw, out Formation f)
    {
        f = default;
        if (speleoDensity <= 0f && pBoulder <= 0f) return false;
        bool bareAll = P.n1 >= kBareFloor;   // no stalagmites or boulders (FloorSafeSeed)
        uint s0 = detailSeed ^ (uint)(bareAll ? P.n1 - kBareFloor : P.n1);
        bool bare = bareAll || BareCell(P, ix, iz);
        uint h = TerrainNoise.Hash(unchecked((uint)ix), unchecked((uint)iz), s0);
        float cs = speleoCell;
        // two hashes per cell, sliced into fields (fewer hashes inlined on the GPU)
        uint h2 = TerrainNoise.Hash(h, 1u, s0);
        f.fx = (ix + 0.2f + 0.6f * ((h & 1023u) * 0.0009765625f)) * cs;
        f.fz = (iz + 0.2f + 0.6f * (((h >> 10) & 1023u) * 0.0009765625f)) * cs;
        if (Mathf.Abs(f.fz) < 3.5f || f.fx * f.fx + f.fz * f.fz < 36f) return false;
        Vector3 r = P.radii;
        float ux = f.fx / r.x, uz = f.fz / r.z, a2 = ux * ux, c2 = uz * uz;
        float gh = 0.5f * (Mathf.Sqrt(a2 + c2) + Mathf.Sqrt(Mathf.Sqrt(a2 * a2 + c2 * c2)));
        if (gh >= 0.92f) return false;
        if (P.lake.y > 0f)
        {
            float lx = f.fx / P.lake.x, lz = f.fz / P.lake.z;
            if (lx * lx + lz * lz < 1.44f) return false;
        }
        f.top = Mathf.Min(r.y * Mathf.Sqrt(1f - gh * gh), P.b.x - P.a.x);
        f.floor = P.floorY + (P.b.y - P.a.y) * f.fx + (P.b.z - P.a.z) * f.fz;   // Task 8B: the tilted floor
        float H = f.top - f.floor;
        if (H < 4f) return false;
        float u3 = (h >> 20) * 0.00024414062f;
        float x = f.fz * 0.11111111f + 0.37f;
        float crack = 1f - Mathf.Clamp01(Mathf.Abs(x - Mathf.Floor(x) - 0.5f) * 4f);
        float pres = Mathf.Min(0.9f, speleoDensity * (0.6f + 1.2f * crack) * (P.kind == kGrotto ? 1.8f : 1f));
        if (u3 >= pres)
        {
            // no formation: perhaps a breakdown block on the floor, or a slab
            // hanging from the bedding ceiling (Task 8B: rotated rounded boxes)
            if (u3 - pres >= pBoulder) return false;
            f.slab = ((h2 >> 20) & 3u) == 0u;
            if (bare && !f.slab) return false;
            f.boulder = !f.slab;
            f.rB = 2.5f + 2f * ((h2 & 1023u) * 0.0009765625f);   // feedback C3: 2.5-4.5 (blocks to ~8 m; speleoCell 6 covers them)
            if (fw > 0f) f.rB *= Mathf.Clamp01((f.rB - 1.5f * fw) / (1.5f * fw));
            if (f.rB <= 0f) return false;
            float b1 = ((h2 >> 10) & 31u) * 0.032258064f, b2 = ((h2 >> 15) & 31u) * 0.032258064f;
            float yaw = ((h2 >> 22) & 1023u) * 0.0030709952f;   // [0, pi)
            f.cyaw = Mathf.Cos(yaw); f.syaw = Mathf.Sin(yaw);
            f.hx = 0.9f * f.rB;
            f.hz = f.rB * (0.5f + 0.4f * b1);
            if (f.slab)
            {
                // anchored in the ceiling as a stalactite is (embed), hanging 0.6-2.2 m, leaving 3.2 m of headroom
                float embedS = wallDetailAmp + 1.5f;
                float drop = Mathf.Min(0.6f + 1.6f * b2, H - 3.2f);
                if (drop < 0.3f) return false;
                f.hy = 0.5f * (embedS + drop);
                f.cy = f.top + embedS - f.hy;
            }
            else
            {
                // sunk below the floor by the wall detail + 0.5 m (its foot), standing ~1-3 m out of it
                f.hy = f.rB * (0.35f + 0.35f * b2);
                f.cy = f.floor - wallDetailAmp - 0.5f + 0.9f * f.hy;
            }
            return true;
        }
        f.Lt = Mathf.Max(1.5f, (0.15f + 0.45f * ((h2 & 1023u) * 0.0009765625f)) * H);
        f.rb = Mathf.Min(0.4f * cs, 0.12f * f.Lt + 0.5f);
        f.mite = !bare && ((h2 >> 10) & 1023u) * 0.0009765625f < pStalagmite;
        f.Lm = f.mite ? (0.1f + 0.3f * ((h2 >> 20) * 0.00024414062f)) * H : 0f;
        if (f.mite && f.Lt + f.Lm >= H - 1f) { f.Lt = 0.6f * H; f.Lm = 0.5f * H; }   // a column
        // the coarse-LOD fade: a formation thinner than 1.5 x the spacing
        // retracts into the rock (shorter, never thinner: thin parts would
        // fall between samples as specks)
        if (fw > 0f)
        {
            float w = Mathf.Clamp01((f.rb - 1.5f * fw) / (1.5f * fw));
            if (w <= 0f) return false;
            f.Lt *= w;
            f.Lm *= w;
        }
        return true;
    }

    // One spike: radius rb at y0, tapering (concave) over L to a blunt
    // tip (tipR: 0.35 m, or 0.75 x the sample spacing, so a tip never falls
    // between samples as a speck), down (stalactite) or up (stalagmite); a
    // distance bound. The radius only shrinks toward the tip:
    // drip rings and noise on it made non-monotone profiles whose thin parts
    // fell between samples as floating specks.
    static float Spike(float dx, float dz, float y, float y0, float L, float rb, bool down, float tipR)
    {
        float s = Mathf.Clamp01((down ? y0 - y : y - y0) / L);
        float u = 1f - s;
        float r = Mathf.Max(rb * u * (0.6f + 0.4f * u), Mathf.Min(tipR, rb));
        float k = 1.4f * rb / L;
        float v = (Mathf.Sqrt(dx * dx + dz * dz) - r) / Mathf.Sqrt(1f + k * k);
        return down ? Mathf.Max(v, Mathf.Max(y0 - L - y, y - y0)) : Mathf.Max(v, Mathf.Max(y0 - y, y - y0 - L));
    }

    // A rounded box (edge radius 0.35 x its smallest half size), a distance bound.
    static float RoundBox(float x, float y, float z, float hx, float hy, float hz)
    {
        float rr = 0.35f * Mathf.Min(hx, Mathf.Min(hy, hz));
        float qx = Mathf.Abs(x) - (hx - rr), qy = Mathf.Abs(y) - (hy - rr), qz = Mathf.Abs(z) - (hz - rr);
        float ox = Mathf.Max(qx, 0f), oy = Mathf.Max(qy, 0f), oz = Mathf.Max(qz, 0f);
        return Mathf.Sqrt(ox * ox + oy * oy + oz * oz) + Mathf.Min(Mathf.Max(qx, Mathf.Max(qy, qz)), 0f) - rr;
    }

    float Formations(in Prim P, Vector3 q, float dn, float fw)
    {
        Vector3 d = q - P.a;
        float x = Vector3.Dot(d, P.e1), y = Vector3.Dot(d, P.up), z = Vector3.Dot(d, P.e2);
        float inv = 1f / speleoCell;
        int cx = Mathf.FloorToInt(x * inv), cz = Mathf.FloorToInt(z * inv);
        float best = kFar, embed = wallDetailAmp + 1.5f, tipR = Mathf.Max(0.35f, 0.75f * fw);
        for (int k = 0; k < 9; k++)
        {
            if (!FormationAt(P, cx + k % 3 - 1, cz + k / 3 - 1, fw, out var f)) continue;
            float dx = x - f.fx, dz = z - f.fz;
            if (f.boulder || f.slab)
            {
                // Task 8B: a rotated rounded box (a breakdown block sunk into the
                // floor, or a slab hanging from the ceiling)
                float bx = dx * f.cyaw + dz * f.syaw, bz = dz * f.cyaw - dx * f.syaw;
                best = Mathf.Min(best, RoundBox(bx, y - f.cy, bz, f.hx, f.hy, f.hz));
                continue;
            }
            best = Mathf.Min(best, Spike(dx, dz, y, f.top + embed, f.Lt + embed, f.rb, true, tipR));
            if (f.mite) best = Mathf.Min(best, Spike(dx, dz, y, f.floor - wallDetailAmp - 0.5f, f.Lm + wallDetailAmp + 0.5f, 1.1f * f.rb, false, tipR));
        }
        return best;
    }

    // Test hook: the formations of a node's main cavern, in world space
    // (unwarped): stalactite tips (top = its ceiling point), stalagmite tops.
    internal void FormationList(in CaveNode n, List<(Vector3 ceiling, Vector3 tip, bool mite, Vector3 miteTop, bool boulder)> into)
    {
        if (!n.cavern) return;
        var P = MakeCavern(n);
        float cs = speleoCell;
        int nx = Mathf.CeilToInt(1.2f * n.radii.x / cs), nz = Mathf.CeilToInt(1.2f * n.radii.z / cs);
        for (int ix = -nx; ix <= nx; ix++)
            for (int iz = -nz; iz <= nz; iz++)
            {
                if (!FormationAt(P, ix, iz, 0f, out var f)) continue;
                Vector3 pl = P.a + P.e1 * f.fx + P.e2 * f.fz;
                into.Add((pl + P.up * f.top, pl + P.up * (f.top - f.Lt), f.mite, pl + P.up * (f.floor + f.Lm), f.boulder || f.slab));   // blocks and slabs: 'boulder'
            }
    }

    // Test hook: the neighbourhood key of p.
    internal Vector3Int NeighbourhoodKeyOf(Vector3 p)
    {
        UpAlt(p, out Vector3 up, out float alt);
        return NeighbourhoodKey(p, up, alt);
    }

    // Test hook: the world-space box holding a mouth's whole chain, each
    // segment padded by its larger radius.
    internal bool MouthBounds(in CaveNode n, out Vector3 min, out Vector3 max)
    {
        min = max = default;
        if (!TryMouth(n, out var m)) return false;
        min = Vector3.one * float.MaxValue; max = -min;
        foreach (var P in m.segs)
        {
            float r = P.kind == kGrotto ? Mathf.Max(P.radii.x, Mathf.Max(P.radii.y, P.radii.z)) : Mathf.Max(P.r, P.y1) * Mathf.Max(1f, P.lake.y);
            min = Vector3.Min(min, Vector3.Min(P.a, P.b) - Vector3.one * r);
            max = Vector3.Max(max, Vector3.Max(P.a, P.b) + Vector3.one * r);
        }
        return true;
    }

    // Test hook: the width factor of a mouth's first segment (> 1: a wide grotto section).
    internal float MouthWidthFactor(in CaveNode n) => TryMouth(n, out var m) ? m.segs[0].lake.y : 0f;

    // Test hook: a mouth's reach from its node's radial line (the farthest
    // axis point) and the limit it must stay within.
    internal bool MouthReach(in CaveNode n, out float reach, out float limit)
    {
        reach = 0f; limit = mouthReach;
        if (!TryMouth(n, out var m)) return false;
        Vector3 up = frame.Up(n.pos);
        foreach (var P in m.segs) reach = Mathf.Max(reach, Mathf.Max(Tangential(P.a, n, up), Tangential(P.b, n, up)));
        return true;
    }

    // Test hook: a node's skylight shaft (base point on the cavern's axis
    // level, radius, top altitude); false if it has none.
    internal bool TrySkylight(in CaveNode n, out Vector3 basePoint, out float radius, out float topAlt)
    {
        basePoint = default; radius = 0f; topAlt = 0f;
        if (!n.skylight) return false;
        var P = MakeSkylight(n);
        basePoint = P.a; radius = P.r; topAlt = levels[n.level] + P.y1;
        return true;
    }

    // Test hook: a node's cavern primitive (ellipsoid with floor and lake),
    // unwarped and without wall detail, at world point q.
    internal float CavernSdf(in CaveNode n, Vector3 q) => EvalCavern(MakeCavern(n), q);

    // Test hook (Task 8B): a cavern's floor slope along world x and z (0, 0: a level floor).
    internal Vector2 CavernFloorSlope(in CaveNode n)
    {
        var P = MakeCavern(n);
        Vector3 sl = P.b - P.a;
        Vector3 g = P.e1 * sl.y + P.e2 * sl.z;
        return new Vector2(g.x, g.z);
    }

    // ---- GPU export (Task 4): Shaders/Compute/DensityCaves.hlsl mirrors
    // CarveWith over these primitives, fetched per neighbourhood key. ----

    // Carve constants for CaveGpuParams (the biome roofScale table and the
    // hash-table mask are filled by CaveGpuAtlas).
    internal void FillGpuParams(ref CaveGpuParams g)
    {
        g.enabled = 1;
        g.planet = frame.planet ? 1 : 0;
        g.center = frame.center;
        g.radius = frame.radius;
        g.invCell = 1f / cellSize;
        g.shellAlt = shellAlt;
        g.bandLo = bandLo; g.bandHi = bandHi; g.skyHi = skyHi;
        g.hasSky = hasOpen ? 1 : 0;
        g.airCap = airCap; g.lbAll = lbAll; g.lbMain = lbMain; g.warpBound = warpBound;
        g.roofMin = roofMin; g.roofBand = roofBand; g.gateLift = gateLift; g.carveBlend = carveBlend;
        g.warpAmp = warpAmp; g.warpFreq = warpFreq; g.wallDetailAmp = wallDetailAmp;
        g.warpSeed = warpSeed; g.detailSeed = detailSeed; g.radiusSeed = radiusSeed;
        g.cellSize = cellSize;
        g.basinWarp = basinWarp;
        g.basinNoise = basinNoise ? 1 : 0;
        g.warpGain = warpGain;
        g.speleoCell = speleoCell; g.speleoDensity = speleoDensity; g.pStalagmite = pStalagmite; g.pBoulder = pBoulder;
        g.rockBlocks = rockBlocks; g.rockCell = rockCell; g.rockInv = rockInv; g.rockBevel = rockBevel;
        g.rockN = rockN; g.rockSeed = rockSeed;
    }

    [ThreadStatic] static List<Prim> t_gpuBuild;
    [ThreadStatic] static KeyFrame t_gpuFrame;

    // The primitives Carve sees for every point whose neighbourhood key is
    // `key`, relative to the key's origin (before the per-block cull, which
    // is exact and so changes no result), and the key's kNoiseChans noise
    // channels (into frameOut). Thread-safe (the network is immutable apart
    // from the locked hashed-basin cache; the scratch is [ThreadStatic]);
    // CaveGpuAtlas calls it from its worker thread.
    internal CavePrimGpu[] GpuPrimsForKey(Vector3Int key, CaveNoiseGpu[] frameOut)
    {
        var build = t_gpuBuild ??= new List<Prim>(128);
        build.Clear();
        t_background = true;
        try { BuildKeyPrims(key, build); }
        finally { t_background = false; }
        var f = t_gpuFrame ??= new KeyFrame();
        BuildFrame(key, f);
        Array.Copy(f.ch, frameOut, kNoiseChans);
        var into = new CavePrimGpu[build.Count];
        for (int i = 0; i < build.Count; i++)
        {
            var P = Rel(build[i], f.origin);
            into[i] = new CavePrimGpu
            {
                kind = P.kind, groove = P.kind == kGroup || P.kind == kBasin ? P.count : P.groove ? 1 : 0,
                a = P.a, b = P.b, up = P.up, e1 = P.e1, e2 = P.e2, radii = P.radii, lake = P.lake,
                floorY = P.floorY, s0 = P.s0, len = P.len, n1 = P.n1, n2 = P.n2, r = P.r, y1 = P.y1,
            };
        }
        return into;
    }

    // p moved along its up axis to shellAlt (the point NeighbourhoodKey
    // floors), and p's altitude. Used to list the keys a box can touch.
    internal Vector3 ShellPoint(Vector3 p, out float alt)
    {
        UpAlt(p, out Vector3 up, out alt);
        return p + up * (shellAlt - alt);
    }

    internal float CellSize => cellSize;

    // True if some point at altitude shellAlt (+-eps) lies in the lattice
    // cell `key`: only such keys can come out of NeighbourhoodKey.
    internal bool KeyTouchesShell(Vector3Int key, float eps)
    {
        Vector3 lo = new Vector3(key.x, key.y, key.z) * cellSize, hi = lo + Vector3.one * cellSize;
        if (!frame.planet) return shellAlt + eps >= lo.y && shellAlt - eps <= hi.y;
        double dx = Mathf.Max(Mathf.Max(lo.x - frame.center.x, 0f), frame.center.x - hi.x);
        double dy = Mathf.Max(Mathf.Max(lo.y - frame.center.y, 0f), frame.center.y - hi.y);
        double dz = Mathf.Max(Mathf.Max(lo.z - frame.center.z, 0f), frame.center.z - hi.z);
        double near = System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
        double fx = Mathf.Max(Mathf.Abs(frame.center.x - lo.x), Mathf.Abs(frame.center.x - hi.x));
        double fy = Mathf.Max(Mathf.Abs(frame.center.y - lo.y), Mathf.Abs(frame.center.y - hi.y));
        double fz = Mathf.Max(Mathf.Abs(frame.center.z - lo.z), Mathf.Abs(frame.center.z - hi.z));
        double far = System.Math.Sqrt(fx * fx + fy * fy + fz * fz);
        double rs = (double)frame.radius + shellAlt;
        return near <= rs + eps && far >= rs - eps;
    }
}
