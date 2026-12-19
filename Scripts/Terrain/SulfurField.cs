using UnityEngine;

// Sulfur biome: flat sulfur ground with gentle hills and terraced plateaus,
// and, as a sub-biome in broad regions, the rock terrain of XT95's shader
// (Anatole Duprat 2018, CC BY-NC-SA 3.0) in the user's revision:
//
//   map(p) = p.y * .5 + displacement(p * .1) * 10.3              (positive = air)
//   displacement: 7 octaves of iq's noised, mgn .4 x .35^i, each warping the
//   next by .2 s x its gradient, s x 3 after the third octave
//
// in metres at u = p / rockScale (rockScale .38: XT95's camera height of 4.5
// units is a 1.7 m eye, so the rocks are the size they look in the shader):
//
//   density = (ground - y) + region * (rockLift - 20.6 rockScale * D(u))
//
// region 0..1 is a 2D mask (the sub-biome); at 1 the surface IS XT95's
// terrain laid on the ground. Very large scale (rockScale 8: 40-100 m relief).
//
// Rock clusters on the plain: XT95's ORIGINAL displacement (5 warped octaves,
// mgn .5 halving, s = -1 after octave 2, + his 4 fine octaves) at
// clusterRockScale .25, inside a wobbly disc per hashed cell, unioned (max)
// with the ground:  F = ground - y + lift m - 20.6 S_c m D1.  Its noise peaks
// poke out as separate rocks a metre or three tall; none float (prototype). Exact port apart from the hash (integer, so CPU
// and GPU agree; same statistics). The mesh carries it down to its voxel; the
// terrain shader evaluates the same field per pixel for the normal, crevice
// occlusion and XT95's colours (Shaders/Biomes/BiomeSulfur.hlsl).
// Prototype flood fill: rock sub-biome at rockScale 6-10, 0-2 single-voxel
// specks per 120-200 m site; clusters, none.
//
// GPU twin: Shaders/Compute/SulfurCommon.hlsl (same op order, same hash).
[CreateAssetMenu(fileName = "SulfurField", menuName = "Marching Cubes/Volume (Sulfur)")]
public class SulfurField : DensityField
{
    [Header("World")]
    public int seed = 3;
    public float baseHeight = 0f;

    [Header("Ground (metres)")]
    public float hillAmp = 7f;
    public float hillScale = 90f;
    public float bumpAmp = 2.5f;
    public float bumpScale = 37f;
    [Tooltip("Height of the terraced plateaus above the plain.")]
    public float plateauHeight = 9f;
    public float plateauScale = 260f;
    [Tooltip("Share of the map above which a plateau rises (value noise 0..1; higher = fewer).")]
    public float plateauThreshold = 0.55f;
    [Tooltip("Width of the plateau edge in noise units (small = cliff, large = slope).")]
    public float plateauEdge = 0.06f;

    [Header("Rock sub-biome (XT95)")]
    [Tooltip("Metres per XT95 unit. 8: 80 m base features, 40-100 m relief (very large scale). 0.38 would put XT95's camera at eye height.")]
    public float rockScale = 5f;
    [Tooltip("XT95's octave falloff (mgn *= this per octave). The remix had 0.35; 0.4 keeps more of the fine, wild relief.")]
    [Range(0.25f, 0.55f)] public float octaveGain = 0.4f;
    [Tooltip("Size of the rock regions (metres).")]
    public float regionScale = 600f;
    public float regionDetailScale = 220f;
    [Tooltip("Region noise value where the rocks start (higher = fewer, smaller rock fields).")]
    public float regionThreshold = 0.45f;
    [Tooltip("Width of the transition from sulfur plain to rock (region noise units).")]
    public float regionBand = 0.12f;
    [Tooltip("Raise the rock terrain above the plain (metres) at the heart of a region.")]
    public float rockLift = 0f;
    // 1.5 m: at LOD0's 0.5 m spacing the cluster noise breaks off specks (model, 24 clusters: 19 floaters at 0,
    // 10 at 1 m, 1 single-sample speck at 1.5 m; docs/terrain-research/2026-12-19-floater-diagnosis.md 2.4).
    [Tooltip("Smallest feature (metres) the MESH carries; finer rock is per-pixel shading. 0 = the voxel size, which breaks off floating specks at LOD0; 1.5 keeps the mesh speck-free.")]
    public float meshMinFeature = 1.5f;
    [Header("Rock clusters on the plain (XT95 original)")]
    [Tooltip("Metres per XT95 unit for the clusters. 0.25: rocks 1-3 m tall.")]
    public float clusterRockScale = 0.25f;
    [Tooltip("Cluster cell size (metres): at most one cluster per cell.")]
    public float clusterSpacing = 40f;
    [Range(0f, 1f)] public float clusterChance = 0.55f;
    public float clusterRadiusMin = 4f;
    public float clusterRadiusMax = 9f;
    [Tooltip("Raise a cluster's rocks (metres); 0 = only the noise peaks poke out (separate rocks).")]
    public float clusterLift = 0f;

    [Header("Springs on the plain (pools and geysers)")]
    [Tooltip("Spring cell size (metres): at most one pool or geyser crater per cell, only where the plain is flat (no rock region over its footprint).")]
    public float springSpacing = 90f;
    [Range(0f, 1f)] public float springChance = 0.5f;
    [Tooltip("Share of the springs that are geyser craters (the rest are pools).")]
    [Range(0f, 1f)] public float geyserChance = 0.3f;
    public float poolRadiusMin = 4f;
    public float poolRadiusMax = 11f;
    [Tooltip("Pool depth at the centre (metres).")]
    public float poolDepth = 2f;
    [Tooltip("Height of the sinter lip around a pool (metres); it keeps the water in on sloping ground.")]
    public float poolRim = 0.5f;
    [Tooltip("Height of a geyser crater's rim above the plain (metres).")]
    public float craterHeight = 3f;
    [Tooltip("Crater rim radius range (metres); the vent pool is 0.4 of it, the cone's foot 2.8.")]
    public float craterRadiusMin = 3f;
    public float craterRadiusMax = 6f;
    [Tooltip("Share of the springs that are clusters of terrace pools on a mound the sulfur built up.")]
    [Range(0f, 1f)] public float terraceChance = 0.35f;
    [Tooltip("Terrace mound radius range (metres).")]
    public float terraceRadiusMin = 10f;
    public float terraceRadiusMax = 20f;
    [Tooltip("Height of a terrace mound (metres).")]
    public float terraceHeight = 2.5f;
    [Tooltip("How organic the shores are: the wobble of a pool's radius around it (fraction).")]
    [Range(0f, 0.4f)] public float organic = 0.22f;
    [Tooltip("Fumarole cell size (metres): a cluster of 1-5 steaming vents per cell that has one.")]
    public float fumaroleSpacing = 40f;
    [Range(0f, 1f)] public float fumaroleChance = 0.4f;

    [Tooltip("Size of the areas of each rock colouring (XT95 orange/grey vs black with rainbow sheen).")]
    public float typeScale = 420f;

    [Header("Shading (per pixel, the exact field)")]
    [Tooltip("Strength of the per-pixel rock normal (1 = the field's own).")]
    public float normalDetail = 1f;
    [Tooltip("XT95's ambient occlusion in the crevices.")]
    public float crevice = 1f;
    [Tooltip("Rainbow sheen on the black rock.")]
    public float rainbow = 1f;
    [Tooltip("Beyond this distance (metres) the rock uses the mesh normal (the per-pixel field costs).")]
    public float shadeDistance = 80f;
    public Color groundColor = new Color(0.86f, 0.76f, 0.25f);
    public Color crustColor = new Color(0.88f, 0.85f, 0.70f);
    [Tooltip("XT95's rockColor.")]
    public Color rockColorA = new Color(1f, 0.6f, 0.34f);
    [Tooltip("XT95's topColor (flat tops).")]
    public Color topColorA = new Color(0.7f, 0.7f, 0.7f);
    public Color rockColorB = new Color(0.06f, 0.06f, 0.065f);
    public Color topColorB = new Color(0.3f, 0.3f, 0.31f);

    public SulfurGpuParams Params()
    {
        float S = Mathf.Max(0.02f, rockScale);
        float Sc = Mathf.Max(0.02f, clusterRockScale);
        float freq = 0.1f / S;
        return new SulfurGpuParams
        {
            seed = unchecked((uint)seed),
            baseHeight = baseHeight,
            hillAmp = hillAmp, invHillScale = 1f / Mathf.Max(1f, hillScale),
            bumpAmp = bumpAmp, invBumpScale = 1f / Mathf.Max(1f, bumpScale),
            plateauHeight = plateauHeight, invPlateauScale = 1f / Mathf.Max(1f, plateauScale),
            plateauThreshold = plateauThreshold, plateauEdge = Mathf.Max(1e-3f, plateauEdge),
            invRegionScale = 1f / Mathf.Max(1f, regionScale), invRegionDetailScale = 1f / Mathf.Max(1f, regionDetailScale),
            regionThreshold = regionThreshold, regionBand = Mathf.Max(1e-3f, regionBand),
            rockLift = rockLift,
            noiseFreq = freq,
            dispAmp = 20.6f * S,
            minFwU = Mathf.Max(0f, meshMinFeature) * freq,
            clusterCell = Mathf.Max(4f, clusterSpacing),
            invClusterCell = 1f / Mathf.Max(4f, clusterSpacing),
            clusterChance = clusterChance,
            clusterRMin = Mathf.Max(0.5f, clusterRadiusMin),
            clusterRMax = Mathf.Clamp(clusterRadiusMax, Mathf.Max(0.5f, clusterRadiusMin), 0.39f * Mathf.Max(4f, clusterSpacing)),
            clusterLift = clusterLift,
            smallFreq = 0.1f / Sc,
            smallAmp = 20.6f * Sc,
            minFwS = Mathf.Max(0f, meshMinFeature) * (0.1f / Sc),
            octaveGain = Mathf.Clamp(octaveGain, 0.1f, 0.6f),
            springCell = Mathf.Max(20f, springSpacing),
            invSpringCell = 1f / Mathf.Max(20f, springSpacing),
            springChance = springChance,
            geyserChance = geyserChance,
            poolRMin = Mathf.Max(1f, poolRadiusMin),
            poolRMax = Mathf.Clamp(poolRadiusMax, Mathf.Max(1f, poolRadiusMin), 0.22f * Mathf.Max(20f, springSpacing)),
            poolDepth = Mathf.Max(0.1f, poolDepth),
            poolRim = Mathf.Max(0.05f, poolRim),
            craterHeight = Mathf.Max(0.5f, craterHeight),
            craterRMin = Mathf.Max(1f, craterRadiusMin),
            craterRMax = Mathf.Clamp(craterRadiusMax, Mathf.Max(1f, craterRadiusMin), 0.15f * Mathf.Max(20f, springSpacing)),
            terraceChance = terraceChance,
            terraceRMin = Mathf.Max(5f, terraceRadiusMin),
            terraceRMax = Mathf.Clamp(terraceRadiusMax, Mathf.Max(5f, terraceRadiusMin), 0.5f * Mathf.Max(20f, springSpacing) / (1f + Mathf.Clamp(organic, 0f, 0.4f)) - 5f),
            organic = Mathf.Clamp(organic, 0f, 0.4f),
            fumaroleCell = Mathf.Max(10f, fumaroleSpacing),
            invFumaroleCell = 1f / Mathf.Max(10f, fumaroleSpacing),
            fumaroleChance = fumaroleChance,
        };
    }

    public override float Sample(Vector3 p, float fw)
    {
        var q = Params();
        return SulfurMath.Density(ref q, p.x, p.y, p.z, fw);
    }

    public override void AddDensityColumn(float wx, float wz, float yStart, float yStep, int count,
                                          float weight, float[] dest, int destIndex, int destStride, float fw)
    {
        var q = Params();
        for (int i = 0; i < count; i++)
        {
            dest[destIndex] += weight * SulfurMath.Density(ref q, wx, yStart + i * yStep, wz, fw);
            destIndex += destStride;
        }
    }

    // |D| <= .4 (1 - .35^7) / .65 = .615: the rock terrain stays within
    // ground + lift +- .615 x 20.6 x rockScale.
    public override bool TryGetHeightBounds(out float minH, out float maxH)
    {
        var q = Params();
        float g = 0.5f * (Mathf.Abs(hillAmp) + Mathf.Abs(bumpAmp));
        float gn = q.octaveGain;
        float r = (0.4f * (1f - Mathf.Pow(gn, 7f)) / (1f - gn) + 0.005f) * q.dispAmp;   // |D| <= .4 (1 - g^7) / (1 - g)
        float c = Mathf.Max(0f, clusterLift) + 0.97f * q.smallAmp;   // clusters: |D1| < .97
        float sp = q.springChance > 0f ? 1.6f * q.poolDepth + 1.4f * q.poolRim + 1.4f * q.craterHeight + 1.4f * q.terraceHeight + 3f : 0f;   // pools dig, crater rims rise (both from the local ground)
        minH = baseHeight - g - Mathf.Max(0f, -rockLift) - r - sp - 1f;
        maxH = baseHeight + g + Mathf.Max(0f, plateauHeight) + Mathf.Max(Mathf.Max(0f, rockLift) + r, c) + sp + 1f;
        return true;
    }

    public override GpuFieldType GpuType => GpuFieldType.Sulfur;

    public override LeafGpuParams ToGpuLeafParams()
    {
        var p = new LeafGpuParams();
        p.sulfur = Params();
        return p;
    }

    // ---- shader side (BiomeSulfur.hlsl) --------------------------------------

    public void PublishShaderGlobals()
    {
        var q = Params();
        Shader.SetGlobalVector("_SulP0", new Vector4(q.seed, q.baseHeight, q.hillAmp, q.invHillScale));
        Shader.SetGlobalVector("_SulP1", new Vector4(q.bumpAmp, q.invBumpScale, q.plateauHeight, q.invPlateauScale));
        Shader.SetGlobalVector("_SulP2", new Vector4(q.plateauThreshold, q.plateauEdge, q.invRegionScale, q.invRegionDetailScale));
        Shader.SetGlobalVector("_SulP3", new Vector4(q.regionThreshold, q.regionBand, q.rockLift, q.noiseFreq));
        Shader.SetGlobalVector("_SulP4", new Vector4(q.dispAmp, 1f / Mathf.Max(1f, typeScale), q.clusterCell, q.clusterChance));
        Shader.SetGlobalVector("_SulP5", new Vector4(q.clusterRMin, q.clusterRMax, q.clusterLift, q.smallFreq));
        Shader.SetGlobalVector("_SulP6", new Vector4(q.smallAmp, q.octaveGain, 0f, 0f));
        Shader.SetGlobalVector("_SulP7", new Vector4(q.springCell, q.springChance, q.geyserChance, q.poolRMin));
        Shader.SetGlobalVector("_SulP8", new Vector4(q.poolRMax, q.poolDepth, q.poolRim, q.craterHeight));
        Shader.SetGlobalVector("_SulP9", new Vector4(q.craterRMin, q.craterRMax, q.terraceChance, q.organic));
        Shader.SetGlobalVector("_SulP10", new Vector4(q.terraceRMin, q.terraceRMax, q.terraceHeight, q.fumaroleCell));
        Shader.SetGlobalVector("_SulP11", new Vector4(q.fumaroleChance, 0f, 0f, 0f));
        Shader.SetGlobalVector("_SulShade", new Vector4(normalDetail, crevice, rainbow, Mathf.Max(1f, shadeDistance)));
        Shader.SetGlobalColor("_SulGround", groundColor);
        Shader.SetGlobalColor("_SulCrust", crustColor);
        Shader.SetGlobalColor("_SulRockA", rockColorA);
        Shader.SetGlobalColor("_SulTopA", topColorA);
        Shader.SetGlobalColor("_SulRockB", rockColorB);
        Shader.SetGlobalColor("_SulTopB", topColorB);
    }
}

// Pure functions of the parameters: the CPU half of SulfurCommon.hlsl, kept
// free of Unity calls so it can be checked against the Python prototype.
public static class SulfurMath
{
    public static uint Hash(uint ix, uint iy, uint seed)
    {
        unchecked
        {
            uint h = ix * 374761393u + iy * 668265263u + seed * 2246822519u;
            h = (h ^ (h >> 13)) * 1274126177u;
            return h ^ (h >> 16);
        }
    }

    static float H2(int ix, int iy, uint seed) => Hash(unchecked((uint)ix), unchecked((uint)iy), seed) * (1f / 4294967296f);
    static float H3(int ix, int iy, int iz, uint seed) => Hash(unchecked((uint)ix), unchecked((uint)(iy + iz * 157)), seed) * (1f / 4294967296f);

    public static float Fade(float fw, float feat)
    {
        float t = (fw / feat - 0.5f) / 0.5f;   // full strength down to 2 samples per noise cell, gone at 1
        t = t < 0f ? 0f : (t > 1f ? 1f : t);
        return 1f - t * t * (3f - 2f * t);
    }

    static float Sat(float x) => x < 0f ? 0f : (x > 1f ? 1f : x);

    public static float VN2(float x, float z, uint seed)
    {
        float fx0 = (float)System.Math.Floor(x), fz0 = (float)System.Math.Floor(z);
        int ix = (int)fx0, iz = (int)fz0;
        float fx = x - fx0, fz = z - fz0;
        float ux = fx * fx * (3f - 2f * fx), uz = fz * fz * (3f - 2f * fz);
        float a = H2(ix, iz, seed), b = H2(ix + 1, iz, seed), c = H2(ix, iz + 1, seed), d = H2(ix + 1, iz + 1, seed);
        return a + (b - a) * ux + (c - a) * uz + (a - b - c + d) * ux * uz;
    }

    public static float GroundBase(ref SulfurGpuParams p, float x, float z)
    {
        float hills = (VN2(x * p.invHillScale, z * p.invHillScale, p.seed + 1u) - 0.5f) * p.hillAmp
                    + (VN2(x * p.invBumpScale, z * p.invBumpScale, p.seed + 2u) - 0.5f) * p.bumpAmp;
        float pl = VN2(x * p.invPlateauScale, z * p.invPlateauScale, p.seed + 3u);
        float pm = Sat((pl - p.plateauThreshold) / p.plateauEdge);
        pm = pm * pm * (3f - 2f * pm);
        return hills + pm * p.plateauHeight;
    }

    // Springs: a lone pool, a geyser crater with a vent pool, or a cluster of
    // terrace pools on a mound the sulfur has built up. Built into the ground,
    // so every basin and its water level are known exactly (no search): inside
    // a pool's shore everything is below its level, and a closed lip around it
    // is above. Shores are organic: the distance is warped by a noise of the
    // ANGLE only, so every level curve is still a closed ring.
    public const int MaxPools = 8, TerraceCandidates = 16;
    public const int KindPool = 0, KindGeyser = 1, KindTerraces = 2;

    public struct Spring
    {
        public int kind;
        public bool green;
        public float x, z;       // centre
        public float Rk;         // terraces: the mound's radius (pool/geyser: the pool's footprint)
        public float Rt;         // footprint: the natural ground beyond
        public float mound;      // terraces: the mound's height
        public uint hash;
    }

    public struct Pool
    {
        public bool geyser, terrace;
        public float x, z;
        public float R;          // the shore
        public float Rc;         // the lip's / crater rim's crest
        public float Rt;         // where the ground is natural again
        public float L;          // the ground at the centre before the pool
        public float level;      // the water surface (relative to baseHeight)
        public float depth;      // at the centre
        public float crest;      // geyser: the rim's height
        public float rim;        // lip height
        public float warp;       // shore wobble amplitude (fraction of the radius)
        public uint seed;
    }

    static float SH(int cx, int cz, int k, uint seed) => H2(cx * 13 + k, cz, seed);

    // The site of spring cell (cx, cz), without the flatness test.
    public static bool SpringCell(ref SulfurGpuParams p, int cx, int cz, out Spring s)
    {
        s = default;
        uint sd = p.seed + 61u;
        if (p.springChance <= 0f || SH(cx, cz, 5, sd) >= p.springChance) return false;
        float k = SH(cx, cz, 6, sd);
        s.kind = k < p.geyserChance ? KindGeyser : (k < p.geyserChance + p.terraceChance ? KindTerraces : KindPool);
        s.green = SH(cx, cz, 7, sd) < 0.5f;
        s.hash = Hash(unchecked((uint)cx), unchecked((uint)cz), sd + 1u);
        float u = SH(cx, cz, 2, sd);
        if (s.kind == KindGeyser) { s.Rk = p.craterRMin + (p.craterRMax - p.craterRMin) * u; s.Rt = 2.8f * s.Rk * (1f + kCraterWarp); }
        else if (s.kind == KindTerraces) { s.Rk = p.terraceRMin + (p.terraceRMax - p.terraceRMin) * u; s.Rt = s.Rk * (1f + p.organic) + 3f; s.mound = p.terraceHeight * (0.6f + 0.8f * SH(cx, cz, 3, sd)); }
        else { s.Rk = p.poolRMin + (p.poolRMax - p.poolRMin) * u; s.Rt = 1.7f * s.Rk * (1f + p.organic); }
        float J = 0.5f * p.springCell - s.Rt - 1f;
        J = J > 0f ? J : 0f;
        s.x = (cx + 0.5f) * p.springCell + (SH(cx, cz, 0, sd) * 2f - 1f) * J;
        s.z = (cz + 0.5f) * p.springCell + (SH(cx, cz, 1, sd) * 2f - 1f) * J;
        return true;
    }

    const float kCraterWarp = 0.12f;

    // Only on flat plain: no rock region at the centre or on the footprint's edge.
    public static bool SpringFlat(ref SulfurGpuParams p, in Spring s)
    {
        if (Region(ref p, s.x, s.z) > 0f) return false;
        if (Region(ref p, s.x + s.Rt, s.z) > 0f || Region(ref p, s.x - s.Rt, s.z) > 0f) return false;
        if (Region(ref p, s.x, s.z + s.Rt) > 0f || Region(ref p, s.x, s.z - s.Rt) > 0f) return false;
        return true;
    }

    // Angle-only noise in 0..1 (two lobes scales), from the unit direction.
    static float AngNoise(float ux, float uz, uint seed, float o)
        => 0.6f * VN2(ux * 1.3f + o, uz * 1.3f + o, seed) + 0.4f * VN2(ux * 3.1f + o + 7.7f, uz * 3.1f + o + 3.3f, seed + 1u);

    // The organic distance: rr divided by the shore's wobble in this direction.
    public static float WarpedDist(in Pool q, float dx, float dz, out float rimK)
    {
        float rr = (float)System.Math.Sqrt(dx * dx + dz * dz);
        if (rr < 1e-4f) { rimK = 1f; return rr; }
        float ux = dx / rr, uz = dz / rr;
        float n = AngNoise(ux, uz, q.seed, 0f);
        rimK = 0.6f + 0.8f * AngNoise(ux, uz, q.seed + 7u, 20f);
        return rr / (1f + q.warp * (2f * n - 1f));
    }

    static float DomeAt(in Spring s, float d)
    {
        float t = d / s.Rk;
        if (t >= 1f) return 0f;
        float b = 1f - t * t;
        return s.mound * b * b;
    }

    // The mound's warped distance (terraces): the same angle-only wobble.
    static float MoundDist(ref SulfurGpuParams p, in Spring s, float dx, float dz)
    {
        float rr = (float)System.Math.Sqrt(dx * dx + dz * dz);
        if (rr < 1e-4f) return rr;
        return rr / (1f + p.organic * (2f * AngNoise(dx / rr, dz / rr, s.hash, 40f) - 1f));
    }

    // The pools of a spring (1 for a pool or a geyser's vent, up to MaxPools for
    // terraces), with their levels. Deterministic: candidates are drawn from the
    // spring's hash and kept when they clear the ones before them.
    public static int SpringPools(ref SulfurGpuParams p, in Spring s, System.Span<Pool> pools)
    {
        uint sd = s.hash;
        if (s.kind != KindTerraces)
        {
            var q = new Pool { x = s.x, z = s.z, seed = sd, L = GroundBase(ref p, s.x, s.z) };
            float v = H2((int)(sd & 0xFFFF), 3, sd);
            if (s.kind == KindGeyser)
            {
                q.geyser = true;
                q.warp = kCraterWarp;
                q.Rc = s.Rk; q.R = 0.4f * s.Rk; q.Rt = 2.8f * s.Rk;
                float hc = p.craterHeight * (0.6f + 0.8f * v);
                q.crest = q.L + hc;
                q.level = q.L + 0.55f * hc;
                q.depth = 1.2f;
                q.rim = 0f;
            }
            else
            {
                q.warp = p.organic;
                q.R = s.Rk; q.Rt = 1.7f * s.Rk; q.Rc = q.R + 0.25f * (q.Rt - q.R);
                q.level = q.L;
                q.depth = p.poolDepth * (0.7f + 0.6f * v);
                q.rim = p.poolRim;
            }
            pools[0] = q;
            return 1;
        }
        int n = 0;
        float a1 = 1f + p.organic;
        for (int k = 0; k < TerraceCandidates && n < MaxPools; k++)
        {
            float ang = 6.2831853f * H2(k, 11, sd);
            float rad = (float)System.Math.Sqrt(H2(k, 12, sd)) * 0.8f * s.Rk;
            float R = 1.2f + 2.3f * H2(k, 13, sd);
            float rt = 1.7f * R * a1;
            if (rad + rt > s.Rk + 2f) { rad = s.Rk + 2f - rt; if (rad < 0f) continue; }
            float x = s.x + rad * (float)System.Math.Cos(ang), z = s.z + rad * (float)System.Math.Sin(ang);
            bool ok = true;
            for (int j = 0; j < n && ok; j++)
            {
                float ex = x - pools[j].x, ez = z - pools[j].z;
                float need = 1.25f * (R + pools[j].R) * a1 + 0.3f;
                if (ex * ex + ez * ez < need * need) ok = false;
            }
            if (!ok) continue;
            var q = new Pool { terrace = true, x = x, z = z, R = R, warp = p.organic, seed = sd + 101u * (uint)(k + 1) };
            q.Rt = 1.7f * R; q.Rc = q.R + 0.25f * (q.Rt - q.R);
            q.L = GroundBase(ref p, x, z) + DomeAt(s, MoundDist(ref p, s, x - s.x, z - s.z));
            q.level = q.L;
            q.depth = 0.35f + 0.6f * H2(k, 14, sd);
            q.rim = p.poolRim * (0.6f + 0.6f * H2(k, 15, sd));
            pools[n++] = q;
        }
        return n;
    }

    static float Smooth(float t) { t = Sat(t); return t * t * (3f - 2f * t); }

    // A pool built into the ground G at organic distance rw (rw < Rt).
    public static float PoolHeight(in Pool q, float rw, float G, float rimK)
    {
        if (rw < q.R)
        {
            float t = rw / q.R, b = 1f - t * t;
            return q.level - q.depth * b * b;
        }
        if (q.geyser)
        {
            if (rw < q.Rc)
            {
                float t = (rw - q.R) / (q.Rc - q.R);
                float k = 1f - (1f - t) * (1f - t);        // the inner wall steepens toward the vent
                return q.level + (q.crest - q.level) * k;
            }
            return q.crest + (G - q.crest) * Smooth((rw - q.Rc) / (q.Rt - q.Rc));
        }
        float sb = (rw - q.R) / (q.Rt - q.R);
        float w = sb < 0.25f ? (float)System.Math.Sin(sb * 6.2831853f) : 1f - Smooth((sb - 0.25f) / 0.75f);
        float h = q.L + (G - q.L) * Smooth(sb) + q.rim * rimK * w;
        // a closed ring above the water (the crest, sb = 0.25), then free to meet lower ground
        float lo = q.level + 0.35f * q.rim * w - 100f * Smooth((sb - 0.25f) / 0.5f);
        h = h > lo ? h : lo;
        // terraces: past the shore, a neighbour's lip or the mound is never cut down
        if (q.terrace && G > h) h += (G - h) * Smooth((sb - 0.05f) / 0.24f);   // a riser up to the higher ground, whole by sb 0.29 (a neighbour's crest is never nearer)
        return h;
    }

    // The ground with a spring built in; shore = the organic distance to the
    // nearest shore (negative under water), for the shading.
    public static float SpringGround(ref SulfurGpuParams p, in Spring s, float x, float z, float G, out float shore)
    {
        System.Span<Pool> pools = stackalloc Pool[MaxPools];
        int n = SpringPools(ref p, s, pools);
        float H = G;
        if (s.kind == KindTerraces) H = G + DomeAt(s, MoundDist(ref p, s, x - s.x, z - s.z));
        shore = 1e9f;
        for (int i = 0; i < n; i++)
        {
            float rw = WarpedDist(pools[i], x - pools[i].x, z - pools[i].z, out float rimK);
            float sd = rw - pools[i].R;
            if (sd < shore) shore = sd;
            if (rw < pools[i].Rt) H = PoolHeight(pools[i], rw, H, rimK);
        }
        return H;
    }

    // The ground: the plain's hills (faded out under the rock regions, so the
    // XT95 terrain keeps its own reference) with the springs built in.
    // springNear: 1 on a spring's footprint, fading to 0 a cluster's reach
    // beyond it (keeps cluster rocks out of the pools and craters).
    public static float Ground(ref SulfurGpuParams p, float x, float z, float region, out float springNear, out float shore)
    {
        springNear = 0f; shore = 1e9f;
        float G = GroundBase(ref p, x, z) * (1f - region);
        if (p.springChance <= 0f) return G;
        int cx = (int)System.Math.Floor(x * p.invSpringCell), cz = (int)System.Math.Floor(z * p.invSpringCell);
        if (!SpringCell(ref p, cx, cz, out Spring s)) return G;
        float dx = x - s.x, dz = z - s.z;
        float rr = (float)System.Math.Sqrt(dx * dx + dz * dz);
        float reach = 1.25f * p.clusterRMax + 2f;
        if (rr >= s.Rt + reach) return G;
        springNear = 1f - Smooth((rr - s.Rt) / reach);
        if (rr >= s.Rt + 8f || !SpringFlat(ref p, s)) return G;
        if (rr >= s.Rt) { SpringGround(ref p, s, x, z, G, out shore); return G; }   // shading reach only
        return SpringGround(ref p, s, x, z, G, out shore);
    }

    // Fumaroles: steaming vents in the ground, 1-5 clustered per cell (anywhere in
    // the biome: the spawner finds the surface). Vent k of cell (cx, cz).
    public const int MaxVents = 5;
    public static bool Fumarole(ref SulfurGpuParams p, int cx, int cz, int k, out float x, out float z, out float strength)
    {
        x = z = strength = 0f;
        uint sd = p.seed + 71u;
        if (p.fumaroleChance <= 0f || SH(cx, cz, 0, sd) >= p.fumaroleChance) return false;
        int count = 1 + (int)(SH(cx, cz, 1, sd) * MaxVents * 0.999f);
        if (k >= count) return false;
        float cxm = (cx + 0.5f) * p.fumaroleCell + (SH(cx, cz, 2, sd) * 2f - 1f) * 0.2f * p.fumaroleCell;
        float czm = (cz + 0.5f) * p.fumaroleCell + (SH(cx, cz, 3, sd) * 2f - 1f) * 0.2f * p.fumaroleCell;
        float ang = 6.2831853f * SH(cx, cz, 10 + k, sd);
        float rad = (float)System.Math.Sqrt(SH(cx, cz, 20 + k, sd)) * 0.18f * p.fumaroleCell;
        x = cxm + rad * (float)System.Math.Cos(ang);
        z = czm + rad * (float)System.Math.Sin(ang);
        strength = 0.3f + 0.7f * SH(cx, cz, 30 + k, sd);
        return true;
    }

    public static float Ground(ref SulfurGpuParams p, float x, float z, float region, out float springNear) => Ground(ref p, x, z, region, out springNear, out _);

    public static float Ground(ref SulfurGpuParams p, float x, float z) => Ground(ref p, x, z, Region(ref p, x, z), out _);

    // the rock sub-biome's weight, 0..1
    public static float Region(ref SulfurGpuParams p, float x, float z)
    {
        float r = VN2(x * p.invRegionScale, z * p.invRegionScale, p.seed + 5u) * 0.65f
                + VN2(x * p.invRegionDetailScale, z * p.invRegionDetailScale, p.seed + 6u) * 0.35f;
        float t = Sat((r - p.regionThreshold) / p.regionBand);
        return t * t * (3f - 2f * t);
    }

    // iq's noised: value noise with quintic weights; (dx, dy, dz, value in -1..1)
    static void Noised(float x, float y, float z, uint seed, out float gx, out float gy, out float gz, out float v)
    {
        float px = (float)System.Math.Floor(x), py = (float)System.Math.Floor(y), pz = (float)System.Math.Floor(z);
        int ix = (int)px, iy = (int)py, iz = (int)pz;
        float wx = x - px, wy = y - py, wz = z - pz;
        float ux = wx * wx * wx * (wx * (wx * 6f - 15f) + 10f);
        float uy = wy * wy * wy * (wy * (wy * 6f - 15f) + 10f);
        float uz = wz * wz * wz * (wz * (wz * 6f - 15f) + 10f);
        float dux = 30f * wx * wx * (wx * (wx - 2f) + 1f);
        float duy = 30f * wy * wy * (wy * (wy - 2f) + 1f);
        float duz = 30f * wz * wz * (wz * (wz - 2f) + 1f);
        float a = H3(ix, iy, iz, seed), b = H3(ix + 1, iy, iz, seed);
        float c = H3(ix, iy + 1, iz, seed), d = H3(ix + 1, iy + 1, iz, seed);
        float e = H3(ix, iy, iz + 1, seed), f = H3(ix + 1, iy, iz + 1, seed);
        float g = H3(ix, iy + 1, iz + 1, seed), h = H3(ix + 1, iy + 1, iz + 1, seed);
        float k1 = b - a, k2 = c - a, k3 = e - a, k4 = a - b - c + d;
        float k5 = a - c - e + g, k6 = a - b - e + f, k7 = -a + b + c - d + e - f - g + h;
        v = -1f + 2f * (a + k1 * ux + k2 * uy + k3 * uz + k4 * ux * uy + k5 * uy * uz + k6 * uz * ux + k7 * ux * uy * uz);
        gx = 2f * dux * (k1 + k4 * uy + k6 * uz + k7 * uy * uz);
        gy = 2f * duy * (k2 + k5 * uz + k4 * ux + k7 * uz * ux);
        gz = 2f * duz * (k3 + k6 * ux + k5 * uy + k7 * ux * uy);
    }

    // XT95's displacement (the user's revision): 7 octaves, mgn .4 x .35^i,
    // warp .2 s, s x 3 after octave 2; band-limited by the sample spacing
    // (never finer than minFwU). |D| < .615.
    public static float Disp(ref SulfurGpuParams p, float x, float y, float z, float fwU)
    {
        float fwE = fwU > p.minFwU ? fwU : p.minFwU;
        float d = 0f, mgn = 0.4f, s = 1f, freq = 1f;
        for (int i = 0; i < 7; i++)
        {
            float f = Fade(fwE * freq, 1f);
            if (f <= 0f) break;
            Noised(x + 10f, y + 10f, z + 10f, p.seed, out float gx, out float gy, out float gz, out float w);
            d += w * mgn * f;
            float k = 0.2f * s * f;
            x = x * 2f + gx * k;
            y = y * 2f + gy * k;
            z = z * 2f + gz * k;
            if (i == 2) s *= 3f;
            mgn *= p.octaveGain;
            freq *= 2f;
        }
        return d;
    }

    static float CellHash(int cx, int cz, int k, uint seed) => H2(cx * 7 + k, cz, seed);

    // The rock cluster of this point's cell, 0..1 (a wobbly disc; one cell only:
    // the radius and jitter keep it inside), faded out in the rock sub-biome.
    public static float Cluster(ref SulfurGpuParams p, float x, float z, float region)
    {
        float fcx = (float)System.Math.Floor(x * p.invClusterCell), fcz = (float)System.Math.Floor(z * p.invClusterCell);
        int cx = (int)fcx, cz = (int)fcz;
        uint sd = p.seed + 11u;
        if (CellHash(cx, cz, 4, sd) >= p.clusterChance) return 0f;
        float R = p.clusterRMin + (p.clusterRMax - p.clusterRMin) * CellHash(cx, cz, 2, sd);
        float J = 0.5f * p.clusterCell - 1.25f * R - 1f;
        J = J > 0f ? J : 0f;
        float ox = (fcx + 0.5f) * p.clusterCell + (CellHash(cx, cz, 0, sd) * 2f - 1f) * J;
        float oz = (fcz + 0.5f) * p.clusterCell + (CellHash(cx, cz, 1, sd) * 2f - 1f) * J;
        float dx = x - ox, dz = z - oz;
        float rr = (float)System.Math.Sqrt(dx * dx + dz * dz);
        if (rr >= 1.25f * R) return 0f;
        float wob = (VN2(x * (1f / 3f) + 50f, z * (1f / 3f) + 50f, p.seed + 41u) - 0.5f) * 0.5f * R;
        float m = Sat((R + wob - rr) / (0.45f * R));
        return m * m * (3f - 2f * m) * (1f - region);
    }

    // XT95's ORIGINAL displacement: 5 warped octaves (mgn .5 halving, s = -1
    // after octave 2) + his 4 fine octaves at 32x; band-limited. |D1| < .97.
    public static float Disp1(ref SulfurGpuParams p, float x, float y, float z, float fwU)
    {
        float fwE = fwU > p.minFwS ? fwU : p.minFwS;
        float px = x, py = y, pz = z;
        float d = 0f, mgn = 0.5f, s = 1f, freq = 1f;
        uint sd = p.seed + 40u;
        for (int i = 0; i < 5; i++)
        {
            float f = Fade(fwE * freq, 1f);
            if (f <= 0f) return d;
            Noised(x + 10f, y + 10f, z + 10f, sd, out float gx, out float gy, out float gz, out float w);
            d += w * mgn * f;
            float k = 0.2f * s * f;
            x = x * 2f + gx * k;
            y = y * 2f + gy * k;
            z = z * 2f + gz * k;
            if (i == 2) s = -s;
            mgn *= 0.5f;
            freq *= 2f;
        }
        x = px * 32f; y = py * 32f; z = pz * 32f;
        for (int i = 0; i < 4; i++)
        {
            float f = Fade(fwE * freq, 1f);
            if (f <= 0f) return d;
            Noised(x, y, z, sd, out float gx, out float gy, out float gz, out float w);
            d += w * mgn * f;
            x *= 2f; y *= 2f; z *= 2f;
            mgn *= 0.5f;
            freq *= 2f;
        }
        return d;
    }

    public static float Density(ref SulfurGpuParams p, float x, float y, float z, float fw)
    {
        float r = Region(ref p, x, z);
        float G = Ground(ref p, x, z, r, out float sn);
        float yb = y - p.baseHeight;
        float g = G - yb;
        float dens = g;
        if (r > 0f)
        {
            float D = Disp(ref p, x * p.noiseFreq, (yb - G) * p.noiseFreq, z * p.noiseFreq, fw * p.noiseFreq);
            dens = g + r * (p.rockLift - p.dispAmp * D);
        }
        float m = Cluster(ref p, x, z, r) * (1f - sn);
        if (m > 0f && g + p.clusterLift * m + p.smallAmp * m * 0.97f > dens)
        {
            float D1 = Disp1(ref p, x * p.smallFreq, (yb - G) * p.smallFreq, z * p.smallFreq, fw * p.smallFreq);
            float F = g + m * (p.clusterLift - p.smallAmp * D1);
            if (F > dens) dens = F;
        }
        return dens;
    }
}
