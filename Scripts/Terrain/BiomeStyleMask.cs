using System;
using System.Collections.Generic;
using UnityEngine;

// Per-chunk biome STYLE mask: a conservative "may be shaded" bound. Bit s is
// set when some biome of SurfaceStyle s can reach a shading weight above
// SandTerrain's cut-off (Frag: `if (chw > 0.003h)`) anywhere in the chunk's
// box. A style whose bit is clear has zero weight at every pixel of that
// chunk, so the chunk can render with a material that leaves the style's
// module out (MC_STYLE_* keywords). Never a false exclusion: the bound is a
// proof, not a sample.
//
// This is the C# twin of the Python model
// docs/perf-research/2026-12-19-biome-mask-model/biome_mask_model.py; each
// function below names the model function it mirrors. The model found 0
// false exclusions over 14,152 chunks against dense truth. The bound:
//   raw_j(p) in [raw_j(node) - M, raw_j(node) + M],  M = Lip * r / regionScale + RawEpsilon
//     (r = node-cell half-diagonal + PositionEpsilon + displacement)
//   w_b <= 1 / (1 + sum_{j!=b} exp(s (lo_j - hi_b)))            softmax upper bound
//   w_j >= 1 / (1 + sum_{m!=j} exp(s (hi_m - lo_j)))            softmax lower bound
//   sw_b <= f_b(w_b^hi) / (f_b(w_b^hi) + rest_b)                 rest_b: see UbFromWIntervals
//   style(b) in mask  <=>  that bound >= MaskThreshold at some node
// Planets put the nodes on the gnomonic (tangent-plane) image of the box; lab
// tiles bound the smoothstep indicators over each node's Chebyshev cell.
//
// Raw scores are BiomeDensityField.ComputeWeights / ComputeWeights3D's own
// lines (TerrainNoise.Fbm / Fbm3, offsets 13.7, -7.3, 5.1, seed + 191 i, plus
// the bias), so the CPU mask and the CPU weights evaluate the same function.
// Thread-safe: reads only the BiomeStyleMaskParams snapshot, never a Unity
// object, and allocates nothing but stack memory in Compute.

// Main-thread snapshot of everything Compute reads. Workers get only this.
public readonly struct BiomeStyleMaskParams
{
    public const int MaxBiomes = BiomeDensityField.MaxBiomes;

    public readonly bool valid;
    public readonly int count;          // biome slots in the softmax (BiomeDensityField.BiomeCount)
    public readonly uint seed;
    public readonly float regionScale, sharpness;
    public readonly bool planet;
    public readonly Vector3 center;
    public readonly float radius;
    public readonly bool tiles;         // lab tiles (flat worlds only)
    public readonly BiomeDensityField.LabTileLayout layout;
    // Per slot: style (Biome.SurfaceStyle, -1 = empty slot), bias (-10 for an
    // empty slot, as PublishBiomeShadingGlobals), shading exponent
    // 1 / max(0.01, blendSharpness) (1 for an empty slot).
    public readonly int s0, s1, s2, s3, s4, s5, s6, s7;
    public readonly float b0, b1, b2, b3, b4, b5, b6, b7;
    public readonly float k0, k1, k2, k3, k4, k5, k6, k7;

    public BiomeStyleMaskParams(int count, uint seed, float regionScale, float sharpness,
                                bool planet, Vector3 center, float radius,
                                bool tiles, BiomeDensityField.LabTileLayout layout,
                                ReadOnlySpan<int> styles, ReadOnlySpan<float> biases, ReadOnlySpan<float> exponents)
    {
        count = Mathf.Clamp(count, 0, MaxBiomes);
        this.count = count;
        this.seed = seed;
        this.regionScale = regionScale;
        this.sharpness = sharpness;
        this.planet = planet;
        this.center = center;
        this.radius = radius;
        this.tiles = tiles && !planet;
        this.layout = layout;
        Span<int> st = stackalloc int[MaxBiomes];
        Span<float> bi = stackalloc float[MaxBiomes];
        Span<float> ex = stackalloc float[MaxBiomes];
        for (int i = 0; i < MaxBiomes; i++)
        {
            st[i] = i < count && i < styles.Length ? styles[i] : -1;
            bi[i] = i < count && i < biases.Length ? biases[i] : -10f;
            ex[i] = i < count && i < exponents.Length ? exponents[i] : 1f;
        }
        s0 = st[0]; s1 = st[1]; s2 = st[2]; s3 = st[3]; s4 = st[4]; s5 = st[5]; s6 = st[6]; s7 = st[7];
        b0 = bi[0]; b1 = bi[1]; b2 = bi[2]; b3 = bi[3]; b4 = bi[4]; b5 = bi[5]; b6 = bi[6]; b7 = bi[7];
        k0 = ex[0]; k1 = ex[1]; k2 = ex[2]; k3 = ex[3]; k4 = ex[4]; k5 = ex[5]; k6 = ex[6]; k7 = ex[7];
        // sharpness < 0 would swap the softmax interval ends; NaN fails the >= too
        bool finite = sharpness >= 0f && !float.IsInfinity(sharpness);
        valid = count > 0 && regionScale > 0f && finite && (!planet || radius > 0f) &&
                (!this.tiles || (layout.count > 0 && layout.tileSize > 0f && layout.columns > 0));
    }

    // The snapshot PublishBiomeShadingGlobals' tables describe: same count,
    // biases, styles and exponents. `planet` non-null selects on the sphere
    // (lab tiles are a flat-world feature and are ignored then).
    public static BiomeStyleMaskParams From(BiomeDensityField world, PlanetField planet)
    {
        if (world == null) return default;
        int n = world.BiomeCount;
        Span<int> st = stackalloc int[MaxBiomes];
        Span<float> bi = stackalloc float[MaxBiomes];
        Span<float> ex = stackalloc float[MaxBiomes];
        for (int i = 0; i < MaxBiomes; i++)
        {
            var b = i < n ? world.biomes[i] : null;
            if (b != null)
            {
                st[i] = (int)b.surfaceStyle;
                bi[i] = b.bias;
                ex[i] = 1f / Mathf.Max(0.01f, b.blendSharpness);
            }
            else { st[i] = -1; bi[i] = -10f; ex[i] = 1f; }
        }
        bool isPlanet = planet != null;
        BiomeDensityField.LabTileLayout lt = default;
        bool tiles = !isPlanet && world.GetLabTileLayout(out lt);
        return new BiomeStyleMaskParams(n, unchecked((uint)world.seed), world.regionScale, world.sharpness,
            isPlanet, isPlanet ? planet.center : Vector3.zero, isPlanet ? planet.radius : 0f,
            tiles, lt, st, bi, ex);
    }

    public int Style(int i)
    {
        switch (i)
        {
            case 0: return s0; case 1: return s1; case 2: return s2; case 3: return s3;
            case 4: return s4; case 5: return s5; case 6: return s6; case 7: return s7;
            default: return -1;
        }
    }

    public float Bias(int i)
    {
        switch (i)
        {
            case 0: return b0; case 1: return b1; case 2: return b2; case 3: return b3;
            case 4: return b4; case 5: return b5; case 6: return b6; case 7: return b7;
            default: return -10f;
        }
    }

    public float Exponent(int i)
    {
        switch (i)
        {
            case 0: return k0; case 1: return k1; case 2: return k2; case 3: return k3;
            case 4: return k4; case 5: return k5; case 6: return k6; case 7: return k7;
            default: return 1f;
        }
    }

    // The style a slot SHADES as: an empty slot (-1) is Sand (0), because
    // PublishBiomeShadingGlobals writes a null slot as _BiomeShadeA = (0, 1, ..)
    // and SandTerrain shades it at its floor weight 1e-4 / sum, which passes
    // 0.003 at a junction of real biomes with blendSharpness below ~0.25.
    public int ShadedStyle(int i) { int s = Style(i); return s < 0 ? 0 : s; }

    // (shaded style, exponent, 0, 0) per slot, for the GPU (_BiomeMaskShade).
    // Empty slots go up as style 0, exactly as _BiomeShadeA.
    public Vector4[] ShadeVectors()
    {
        var v = new Vector4[MaxBiomes];
        for (int i = 0; i < MaxBiomes; i++) v[i] = new Vector4(ShadedStyle(i), Exponent(i), 0f, 0f);
        return v;
    }
}

public static class BiomeStyleMask
{
    public const float ShadeThreshold = 0.003f;   // SandTerrain.shader Frag: if (chw > 0.003h)
    public const float MaskThreshold = 0.0029f;   // below 0.003h with fp16 rounding to spare
    public const float PositionEpsilon = 0.05f;   // m: float32 interpolation at 1e5 m
    public const float RawEpsilon = 1e-5f;
    public const float LipschitzFbm2 = 6.0f;      // per unit of position/regionScale; model 5.984, empirical 3.618
    public const float LipschitzFbm3 = 1.55f;     // model 1.538
    public const int NodesPerAxis = 32;
    public const int MaxShippedStyles = 2;        // K: masks with more styles round up to the union
    public static readonly string[] StyleKeywords = { "MC_STYLE_SAND", "MC_STYLE_CANYON", "MC_STYLE_ALIEN", "MC_STYLE_FROST",
        "MC_STYLE_DOLOMITE", "MC_STYLE_MOUNTAIN", "MC_STYLE_DESERTMTN", "MC_STYLE_PEBBLE", "MC_STYLE_SULFUR" };

    const int kMax = BiomeStyleMaskParams.MaxBiomes;
    const float kTileFloor = 1e-4f;    // BiomeDensityField.kLabTileFloor
    const float kTileSlack = 1e-6f;    // model: Tlo -= 1e-6; Thi += 1e-6

    // Every style any slot of the world can shade (empty slots: Sand).
    public static uint UnionMask(in BiomeStyleMaskParams p)
    {
        uint m = 0u;
        for (int i = 0; i < p.count; i++)
        {
            int s = p.ShadedStyle(i);
            if (s < 32) m |= 1u << s;
        }
        return m;
    }

    // The style mask of the box [worldMin, worldMax]. The box must contain
    // every FINAL vertex of the chunk (after any secondary offset); a vertex
    // outside it is not covered. `displacement` (m) widens the bound for
    // vertices that may still move after meshing (0 = none).
    public static uint Compute(in BiomeStyleMaskParams p, Vector3 worldMin, Vector3 worldMax, float displacement = 0f)
    {
        if (!p.valid) return 0u;
        uint union = UnionMask(p);
        // One style in the whole world: the bound can only ever say "that one".
        if (union == 0u || BitCount(union) == 1) return union;
        Vector3 lo = Vector3.Min(worldMin, worldMax), hi = Vector3.Max(worldMin, worldMax);
        displacement = Mathf.Max(0f, displacement);
        if (p.planet) return MaskPlanet(p, lo, hi, displacement, union);
        return MaskFlat(p, lo.x, lo.z, hi.x, hi.z, displacement, union);
    }

    // 0, more than K styles, or not a subset of the union -> the union.
    public static uint ShippedMask(uint chunkMask, uint unionMask)
    {
        if (chunkMask == 0u || (chunkMask & ~unionMask) != 0u || BitCount(chunkMask) > MaxShippedStyles)
            return unionMask;
        return chunkMask;
    }

    // Every m in U with 1..K bits, plus U itself; sorted ascending, no duplicates.
    public static List<uint> ShippedMasks(uint unionMask)
    {
        var bits = new List<uint>();
        for (int i = 0; i < 32; i++) if ((unionMask & (1u << i)) != 0u) bits.Add(1u << i);
        var set = new SortedSet<uint>();
        if (unionMask != 0u) set.Add(unionMask);
        for (int a = 0; a < bits.Count; a++)
        {
            set.Add(bits[a]);
            if (MaxShippedStyles >= 2)
                for (int b = a + 1; b < bits.Count; b++) set.Add(bits[a] | bits[b]);
        }
        return new List<uint>(set);
    }

    public static IEnumerable<string> Keywords(uint mask)
    {
        for (int i = 0; i < StyleKeywords.Length; i++)
            if ((mask & (1u << i)) != 0u) yield return StyleKeywords[i];
    }

    public static int BitCount(uint v)
    {
        v -= (v >> 1) & 0x55555555u;
        v = (v & 0x33333333u) + ((v >> 2) & 0x33333333u);
        return (int)((((v + (v >> 4)) & 0x0F0F0F0Fu) * 0x01010101u) >> 24);
    }

    // ------------------------------------------------------------------ flat

    // mask_flat: G x G nodes over the chunk's (x, z) footprint, endpoints
    // included; each node's cell is +-half a node spacing.
    static uint MaskFlat(in BiomeStyleMaskParams p, float x0, float z0, float x1, float z1, float disp, uint union)
    {
        const int G = NodesPerAxis;
        int n = p.count;
        float dx = (x1 - x0) / (G - 1), dz = (z1 - z0) / (G - 1);
        Span<float> k = stackalloc float[kMax];
        for (int i = 0; i < n; i++) k[i] = p.Exponent(i);
        Span<float> wlo = stackalloc float[kMax];
        Span<float> whi = stackalloc float[kMax];
        Span<float> ub = stackalloc float[kMax];
        uint mask = 0u;

        if (p.tiles)
        {
            float rx = 0.5f * dx + PositionEpsilon + disp, rz = 0.5f * dz + PositionEpsilon + disp;
            for (int ix = 0; ix < G; ix++)
            {
                float gx = x0 + (x1 - x0) * (ix / (float)(G - 1));
                for (int iz = 0; iz < G; iz++)
                {
                    float gz = z0 + (z1 - z0) * (iz / (float)(G - 1));
                    TileIntervals(p, gx, gz, rx, rz, wlo, whi);
                    UbFromWIntervals(n, k, wlo, whi, ub);
                    mask |= StyleBits(p, ub);
                    if (mask == union) return mask;
                }
            }
            return mask;
        }

        float r = 0.5f * Mathf.Sqrt(dx * dx + dz * dz) + PositionEpsilon + disp;
        float M = LipschitzFbm2 / p.regionScale * r + RawEpsilon;
        Span<float> a = stackalloc float[kMax];
        Span<float> lo = stackalloc float[kMax];
        Span<float> hi = stackalloc float[kMax];
        for (int ix = 0; ix < G; ix++)
        {
            float gx = x0 + (x1 - x0) * (ix / (float)(G - 1));
            for (int iz = 0; iz < G; iz++)
            {
                float gz = z0 + (z1 - z0) * (iz / (float)(G - 1));
                RawFlat(p, gx, gz, a);
                for (int i = 0; i < n; i++) { lo[i] = a[i] - M; hi[i] = a[i] + M; }
                UbSoftmax(n, p.sharpness, k, lo, hi, wlo, whi, ub);
                mask |= StyleBits(p, ub);
                if (mask == union) return mask;
            }
        }
        return mask;
    }

    // raw_flat: BiomeDensityField.ComputeWeights' raw score lines.
    static void RawFlat(in BiomeStyleMaskParams p, float wx, float wz, Span<float> a)
    {
        uint s = p.seed;
        for (int i = 0; i < p.count; i++)
            a[i] = TerrainNoise.Fbm(wx / p.regionScale + i * 13.7f, wz / p.regionScale - i * 7.3f,
                                    2, s + (uint)(i * 191)) + p.Bias(i);
    }

    // mask_flat's tiles branch, the partition-of-unity form: the indicator
    // sum T_j of each slot over the node's cell [g - r, g + r], then
    // w_j = T_j / sum(T) bounded from the T intervals.
    static void TileIntervals(in BiomeStyleMaskParams p, float gx, float gz, float rx, float rz,
                              Span<float> wlo, Span<float> whi)
    {
        int n = p.count;
        Span<float> tlo = stackalloc float[kMax];
        Span<float> thi = stackalloc float[kMax];
        for (int j = 0; j < n; j++) { tlo[j] = 0f; thi[j] = 0f; }
        var lt = p.layout;
        int cnt = Mathf.Min(lt.count, BiomeDensityField.MaxLabTiles);
        for (int t = 0; t < cnt; t++)
        {
            int sl = lt.Slot(t);
            if (sl < 0 || sl >= n) continue;   // LabTileWeights only matches slots 0..n-1
            // a rising smoothstep is monotone up and a falling factor monotone
            // down: each factor's extremes over the cell are at its ends
            float axLo = TileIndPart(lt, t, gx - rx, true, true), axHi = TileIndPart(lt, t, gx + rx, true, true);
            float bxLo = TileIndPart(lt, t, gx + rx, true, false), bxHi = TileIndPart(lt, t, gx - rx, true, false);
            float azLo = TileIndPart(lt, t, gz - rz, false, true), azHi = TileIndPart(lt, t, gz + rz, false, true);
            float bzLo = TileIndPart(lt, t, gz + rz, false, false), bzHi = TileIndPart(lt, t, gz - rz, false, false);
            tlo[sl] += axLo * bxLo * azLo * bzLo;
            thi[sl] += axHi * bxHi * azHi * bzHi;
        }
        float sumLo = 0f, sumHi = 0f;
        for (int j = 0; j < n; j++)
        {
            tlo[j] = Mathf.Max(tlo[j] - kTileSlack, kTileFloor);
            thi[j] = Mathf.Max(thi[j] + kTileSlack, kTileFloor);
            sumLo += tlo[j]; sumHi += thi[j];
        }
        for (int j = 0; j < n; j++)
        {
            whi[j] = thi[j] / (thi[j] + (sumLo - tlo[j]));
            wlo[j] = tlo[j] / (tlo[j] + (sumHi - thi[j]));
        }
    }

    // tile_ind_part: one factor of BiomeDensityField.LabTileIndicator. `xAxis`
    // picks x (column) or z (row); `rise` the inner-low-edge smoothstep, else
    // the falling factor of the inner-high edge. A missing neighbour = 1.
    static float TileIndPart(in BiomeDensityField.LabTileLayout lt, int k, float v, bool xAxis, bool rise)
    {
        int cols = lt.columns, cnt = lt.count;
        int col = k % cols, row = k / cols;
        float ts = lt.tileSize, h = 0.5f * lt.border;
        if (xAxis)
        {
            float x0 = col * ts, x1 = x0 + ts;
            if (rise) return col == 0 ? 1f : TerrainNoise.Smoothstep(x0 - h, x0 + h, v);
            return col < cols - 1 && k + 1 < cnt ? 1f - TerrainNoise.Smoothstep(x1 - h, x1 + h, v) : 1f;
        }
        float z0 = row * ts, z1 = z0 + ts;
        if (rise) return row == 0 ? 1f : TerrainNoise.Smoothstep(z0 - h, z0 + h, v);
        return k + cols < cnt ? 1f - TerrainNoise.Smoothstep(z1 - h, z1 + h, v) : 1f;
    }

    // ---------------------------------------------------------------- planet

    // mask_planet / _mask_planet: nodes on the gnomonic image of the box on
    // the tangent plane p.n = R at the box centre's direction. The selection
    // point s(x) = R x/|x| is 1-Lipschitz on that plane (|x| >= R), so the
    // node-cell half-diagonal bounds the selection-point distance. The
    // geometry is done in double: positions are ~1e5 m, where float32 error
    // would eat most of PositionEpsilon before the noise is even sampled.
    static uint MaskPlanet(in BiomeStyleMaskParams p, Vector3 bmin, Vector3 bmax, float disp, uint union)
    {
        const int G = NodesPerAxis;
        int n = p.count;
        double R = p.radius;
        double cx = 0.5 * ((double)bmin.x + bmax.x) - p.center.x;
        double cy = 0.5 * ((double)bmin.y + bmax.y) - p.center.y;
        double cz = 0.5 * ((double)bmin.z + bmax.z) - p.center.z;
        if (!TangentFrame(cx, cy, cz, out D3 nrm, out D3 t1, out D3 t2)) return union;

        double u0 = double.MaxValue, u1 = double.MinValue, v0 = double.MaxValue, v1 = double.MinValue, dnMin = double.MaxValue;
        for (int c = 0; c < 8; c++)
        {
            double px = ((c & 1) != 0 ? bmax.x : bmin.x) - (double)p.center.x;
            double py = ((c & 2) != 0 ? bmax.y : bmin.y) - (double)p.center.y;
            double pz = ((c & 4) != 0 ? bmax.z : bmin.z) - (double)p.center.z;
            double dn = px * nrm.x + py * nrm.y + pz * nrm.z;
            dnMin = Math.Min(dnMin, dn);
            if (!(dn > 0.01 * R)) return union;   // box reaches far round the sphere (or through the centre)
            double sc = R / dn;
            double gx = px * sc, gy = py * sc, gz = pz * sc;
            double u = gx * t1.x + gy * t1.y + gz * t1.z;
            double v = gx * t2.x + gy * t2.y + gz * t2.z;
            u0 = Math.Min(u0, u); u1 = Math.Max(u1, u);
            v0 = Math.Min(v0, v); v1 = Math.Max(v1, v);
        }
        double du = (u1 - u0) / (G - 1), dv = (v1 - v0) / (G - 1);
        // a point moved by d moves its SELECTION point R x/|x| by at most
        // d R / |x| <= d R / dnMin (its gnomonic image may move further; only
        // the selection point matters here)
        double r = 0.5 * Math.Sqrt(du * du + dv * dv) + (PositionEpsilon + disp) * R / dnMin;
        float M = (float)(LipschitzFbm3 / p.regionScale * r) + RawEpsilon;

        Span<float> k = stackalloc float[kMax];
        for (int i = 0; i < n; i++) k[i] = p.Exponent(i);
        Span<float> a = stackalloc float[kMax];
        Span<float> lo = stackalloc float[kMax];
        Span<float> hi = stackalloc float[kMax];
        Span<float> wlo = stackalloc float[kMax];
        Span<float> whi = stackalloc float[kMax];
        Span<float> ub = stackalloc float[kMax];
        uint mask = 0u;
        for (int iu = 0; iu < G; iu++)
        {
            double uu = u0 + (u1 - u0) * (iu / (double)(G - 1));
            for (int iv = 0; iv < G; iv++)
            {
                double vv = v0 + (v1 - v0) * (iv / (double)(G - 1));
                double qx = nrm.x * R + uu * t1.x + vv * t2.x;
                double qy = nrm.y * R + uu * t1.y + vv * t2.y;
                double qz = nrm.z * R + uu * t1.z + vv * t2.z;
                double sc = R / Math.Sqrt(qx * qx + qy * qy + qz * qz);
                // the point on the sphere, as ComputeWeights3D receives it
                var pos = new Vector3((float)(qx * sc), (float)(qy * sc), (float)(qz * sc));
                RawSphere(p, pos, a);
                for (int i = 0; i < n; i++) { lo[i] = a[i] - M; hi[i] = a[i] + M; }
                UbSoftmax(n, p.sharpness, k, lo, hi, wlo, whi, ub);
                mask |= StyleBits(p, ub);
                if (mask == union) return mask;
            }
        }
        return mask;
    }

    // raw_sphere: BiomeDensityField.ComputeWeights3D's raw score lines; `pos`
    // is the selection point normalize(worldPos - center) * radius.
    static void RawSphere(in BiomeStyleMaskParams p, Vector3 pos, Span<float> a)
    {
        uint s = p.seed;
        Vector3 q = pos / p.regionScale;
        for (int i = 0; i < p.count; i++)
            a[i] = TerrainNoise.Fbm3(q.x + i * 13.7f, q.y - i * 7.3f, q.z + i * 5.1f,
                                     2, s + (uint)(i * 191)) + p.Bias(i);
    }

    struct D3 { public double x, y, z; public D3(double x, double y, double z) { this.x = x; this.y = y; this.z = z; } }

    // tangent_frame: n = normalize(c); a = |n.y| < 0.9 ? (0,1,0) : (1,0,0);
    // t1 = normalize(cross(a, n)); t2 = cross(n, t1).
    static bool TangentFrame(double cx, double cy, double cz, out D3 n, out D3 t1, out D3 t2)
    {
        n = t1 = t2 = default;
        double len = Math.Sqrt(cx * cx + cy * cy + cz * cz);
        if (!(len > 1e-6)) return false;
        n = new D3(cx / len, cy / len, cz / len);
        D3 a = Math.Abs(n.y) < 0.9 ? new D3(0, 1, 0) : new D3(1, 0, 0);
        D3 c1 = Cross(a, n);
        double l1 = Math.Sqrt(c1.x * c1.x + c1.y * c1.y + c1.z * c1.z);
        t1 = new D3(c1.x / l1, c1.y / l1, c1.z / l1);
        t2 = Cross(n, t1);
        return true;
    }

    static D3 Cross(D3 a, D3 b) => new D3(a.y * b.z - a.z * b.y, a.z * b.x - a.x * b.z, a.x * b.y - a.y * b.x);

    // ----------------------------------------------------------------- bound

    // ub_softmax: per-biome weight intervals from raw-score intervals, then
    // the shading-weight upper bound.
    static void UbSoftmax(int n, float sharp, ReadOnlySpan<float> k, ReadOnlySpan<float> lo, ReadOnlySpan<float> hi,
                          Span<float> wlo, Span<float> whi, Span<float> ub)
    {
        for (int b = 0; b < n; b++)
        {
            float accHi = 1f, accLo = 1f;
            for (int j = 0; j < n; j++)
            {
                if (j == b) continue;
                accHi += Mathf.Exp(Mathf.Min(sharp * (lo[j] - hi[b]), 700f));
                accLo += Mathf.Exp(Mathf.Min(sharp * (hi[j] - lo[b]), 700f));
            }
            // 700 is the model's clamp; in float Exp overflows to +inf above
            // ~88.7, and 1/inf = 0 sits under the 1e-4 floor, so it is harmless
            whi[b] = 1f / accHi;
            wlo[b] = 1f / accLo;
        }
        UbFromWIntervals(n, k, wlo, whi, ub);
    }

    // ub_from_w_intervals: sw_b = f_b(w_b) / (f_b(w_b) + sum_{j!=b} f_j(w_j)),
    // f_j(x) = max(x, 1e-4)^k_j. The rest-sum takes the larger of two lower
    // bounds: (a) sum_{j!=b} f_j(w_j^lo); (b) the partition of unity,
    // sum_{j!=b} w_j = 1 - w_b >= 1 - w_b^hi, with x^k >= x for k <= 1 and
    // Jensen, sum x_j^kmax >= (n-1)^(1-kmax) (sum x_j)^kmax, for kmax > 1.
    static void UbFromWIntervals(int n, ReadOnlySpan<float> k, ReadOnlySpan<float> wlo, ReadOnlySpan<float> whi, Span<float> ub)
    {
        for (int b = 0; b < n; b++)
        {
            float rest = 0f, kmax = 1f;
            bool any = false;
            for (int j = 0; j < n; j++)
            {
                if (j == b) continue;
                rest += Mathf.Pow(Mathf.Max(wlo[j], 1e-4f), k[j]);
                kmax = any ? Mathf.Max(kmax, k[j]) : k[j];
                any = true;
            }
            if (!any) kmax = 1f;
            float s = Mathf.Clamp01(1f - whi[b]);
            float unity = kmax <= 1f ? s : Mathf.Pow(n - 1, 1f - kmax) * Mathf.Pow(s, kmax);
            float fb = Mathf.Pow(Mathf.Max(whi[b], 1e-4f), k[b]);
            ub[b] = fb / (fb + Mathf.Max(rest, unity));
        }
    }

    // style_bits: styles of the slots whose bound reaches MaskThreshold. An
    // empty slot sets Sand, the style the shader gives it (ShadedStyle).
    static uint StyleBits(in BiomeStyleMaskParams p, ReadOnlySpan<float> ub)
    {
        uint m = 0u;
        for (int i = 0; i < p.count; i++)
        {
            int s = p.ShadedStyle(i);
            if (s < 32 && ub[i] >= MaskThreshold) m |= 1u << s;
        }
        return m;
    }
}
