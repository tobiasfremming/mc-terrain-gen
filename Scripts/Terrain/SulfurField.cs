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
    [Tooltip("Smallest feature (metres) the MESH carries; finer rock is per-pixel shading. 0 = the voxel size.")]
    public float meshMinFeature = 0f;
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
        minH = baseHeight - g - Mathf.Max(0f, -rockLift) - r - 1f;
        maxH = baseHeight + g + Mathf.Max(0f, plateauHeight) + Mathf.Max(Mathf.Max(0f, rockLift) + r, c) + 1f;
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

    public static float Ground(ref SulfurGpuParams p, float x, float z)
    {
        float hills = (VN2(x * p.invHillScale, z * p.invHillScale, p.seed + 1u) - 0.5f) * p.hillAmp
                    + (VN2(x * p.invBumpScale, z * p.invBumpScale, p.seed + 2u) - 0.5f) * p.bumpAmp;
        float pl = VN2(x * p.invPlateauScale, z * p.invPlateauScale, p.seed + 3u);
        float pm = Sat((pl - p.plateauThreshold) / p.plateauEdge);
        pm = pm * pm * (3f - 2f * pm);
        return hills + pm * p.plateauHeight;
    }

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
        float G = Ground(ref p, x, z);
        float yb = y - p.baseHeight;
        float g = G - yb;
        float r = Region(ref p, x, z);
        float dens = g;
        if (r > 0f)
        {
            float D = Disp(ref p, x * p.noiseFreq, (yb - G) * p.noiseFreq, z * p.noiseFreq, fw * p.noiseFreq);
            dens = g + r * (p.rockLift - p.dispAmp * D);
        }
        float m = Cluster(ref p, x, z, r);
        if (m > 0f && g + p.clusterLift * m + p.smallAmp * m * 0.97f > dens)
        {
            float D1 = Disp1(ref p, x * p.smallFreq, (yb - G) * p.smallFreq, z * p.smallFreq, fw * p.smallFreq);
            float F = g + m * (p.clusterLift - p.smallAmp * D1);
            if (F > dens) dens = F;
        }
        return dens;
    }
}
