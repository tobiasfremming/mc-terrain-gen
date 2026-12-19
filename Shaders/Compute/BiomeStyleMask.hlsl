#ifndef MC_BIOME_STYLE_MASK_INCLUDED
#define MC_BIOME_STYLE_MASK_INCLUDED

// Per-chunk biome STYLE mask on the GPU: the twin of
// Scripts/Terrain/BiomeStyleMask.cs (read its header for the bound). Bit s is
// set when some biome of SurfaceStyle s can reach a shading weight >= MC_SM_T
// anywhere in the chunk's box, so a chunk can render with a material that
// leaves every other style's module out. A false exclusion is a visible bug;
// over-inclusion only costs registers. Each function names the C# function it
// mirrors.
//
// Included by BiomeStyleMask.compute ONLY (its own asset, so tuning a constant
// here recompiles two small kernels, ~2 s of fxc, not TerrainMesh.compute's
// CSTransition, ~8 min). Never include it from SandTerrain, TerrainMesh.compute
// or anything they include.
// Needs DensityPlanet.hlsl first (_PlanetBuf, _BiomeBlendBuf, _BiomeBias and
// MC_BiomeSelectFromBuffers).
//
// GPU vs CPU. The GPU mask must be a SUPERSET of the C# mask for every box
// (parity rule, Task 1 review). Its nodes sit at float positions that may
// differ from the C# nodes by a few ulps (flat) or by the float error of the
// planet geometry, and MC_Fbm may differ from TerrainNoise.Fbm in the last
// bits. So every interval here is widened past the C# one by the MC_SM_GPU_*
// slack below; a wider interval can only raise the weight bound, so the GPU
// bits contain the C# bits.

#define MC_SM_T 0.0029          // BiomeStyleMask.MaskThreshold (SandTerrain cuts at 0.003h)
#define MC_SM_EPS_POS 0.05      // BiomeStyleMask.PositionEpsilon, m
#define MC_SM_EPS_RAW 1e-5      // BiomeStyleMask.RawEpsilon
#define MC_SM_LIP2 6.0          // BiomeStyleMask.LipschitzFbm2
#define MC_SM_LIP3 1.55         // BiomeStyleMask.LipschitzFbm3
#define MC_SM_G 32              // BiomeStyleMask.NodesPerAxis

// GPU-only slack (see the header). Not in the C# twin.
// Flat nodes: 4 ulp of the largest |coordinate| covers a reciprocal-for-divide
// and a fused or unfused mad in the node position (<= 2 ulp).
#define MC_SM_GPU_POS_ULPS 4.7683716e-7   // 4 * 2^-23, times max |x|, |z|
// MC_Fbm / MC_Fbm3 vs TerrainNoise.Fbm / Fbm3 once both have the SAME noise
// input: gradient trig and interpolation drift (~1e-6), absolute.
#define MC_SM_GPU_RAW 1e-5
// Noise-INPUT rounding (fix round 1; MC_SmInputSlack). The score line feeds
// X = w / rs + i * 13.7 (and - i * 7.3, + i * 5.1 on the sphere) to the noise.
// C# rounds the divide, the product and the add separately; the GPU may use a
// reciprocal for the divide (D3D11: <= 2.5 ulp) and fuse product and add into
// one mad. Per axis, with t = |w| / rs and c = the offset magnitude, the two
// inputs then differ by at most
//     3 ulp(t) (divide) + 1/2 ulp(c) (product) + 1 ulp(X) (both final roundings, |X| <= t + c)
//   <= 2^-23 (4 t + 1.5 c).
// This error is ABSOLUTE in noise units, so near the origin (t ~ 0) it is not
// covered by MC_SM_GPU_POS_ULPS * max|x|.
// The octave-1 input inside the noise, Y = X * f + o (Fbm: f = 2, o = 19.19 /
// -7.77; Fbm3: f = 2.02, o = 13.1 / 7.7 / -5.3), is computed again on both
// sides from their (already different) X: the product, not exact for f = 2.02,
// may be fused (1/2 ulp(f X)), and the two final roundings of DIFFERENT values
// add up to 1 ulp(Y), |Y| <= f (t + c) + |o|. With f <= 2.02 that is, per axis,
//   <= 2^-23 (3.03 (t + c) + |o|),   sum_axes |o| <= 27 (19.19 + 7.77; 26.1).
// Octave 0 is X * 1 + 0, exact on both sides. Both stages go through the full
// noise Lipschitz constant (octave 1's own share is ~1/3 of it: conservative),
// summed over axes (>= the Euclidean norm):
//   raw slack = LIP * 2^-23 * (7.03 sum_axes t + 4.53 sum_axes c + 27).
#define MC_SM_ULP 1.1920929e-7            // 2^-23
#define MC_SM_OFFSETS_FLAT 21.0           // 13.7 + 7.3, per biome index
#define MC_SM_OFFSETS_SPHERE 26.1         // 13.7 + 7.3 + 5.1, per biome index
#define MC_SM_OCTAVE_OFFSETS 27.0         // sum_axes |octave-1 offset|, max of Fbm (26.96) and Fbm3 (26.1)
// Lab tiles: smoothstep and product drift over up to 8 tiles per slot
// (BiomeStyleMask's kTileSlack is 1e-6).
#define MC_SM_GPU_TILE_SLACK 5e-6
// Planet: the float error of a node's selection point, relative to R. Budget
// (worst case, in units of 2^-24 R): corner - centre 1.7, |q|^2 5 / 2, the
// Newton-refined rsqrt 4, R * inv 1, q = T + o 1.7, s = q * f 1.7, plus the
// frame (n refined, t1/t2 1e-7 rad over <= 1 km offsets, ~3 mm) -> ~8e-7 R
// own error; the C# nodes (double frame) sit within ~2e-7 R of ours. 1.5e-6 R
// (0.15 m at 100 km) covers both with margin. Measured offline (float port vs
// the C# twin's double nodes, 3000 boxes, rsq off by 2^-21): 1.8e-7 R.
#define MC_SM_GPU_PLANET_FERR 1.5e-6

#define MC_SM_FLOOR 1e-4        // max(w, 1e-4) in the shading step (BiomeSelectGlobals.hlsl)
#define MC_SM_TILE_FLOOR 1e-4   // BiomeDensityField.kLabTileFloor
#define MC_SM_EXP_CLAMP 80.0    // C# clamps at 700 and lets Exp overflow to +inf (1/inf = 0); 1/(1+e^80) is
                                // below every floor here as well, and stays finite

// Per biome slot: x = the style it SHADES as (an empty slot arrives as 0, Sand,
// exactly as _BiomeShadeA: BiomeStyleMaskParams.ShadeVectors), y = the shading
// exponent 1 / max(0.01, blendSharpness). Set by TerrainGpuMesher.
float4 _BiomeMaskShade[MC_MAX_BIOMES];

groupshared uint gSmMask;

// Raw-score slack for the noise-input rounding above. `tSum` = the sum over
// axes of the largest |w| / rs, `offSum` = the per-index offset sum, n biomes.
float MC_SmInputSlack(float lip, float tSum, float offSum, int n)
{
    float cSum = offSum * (float)max(n - 1, 0);
    // stage 1 (call-site input) + stage 2 (octave-1 input), see the derivation above
    return lip * MC_SM_ULP * ((4.0 + 3.03) * tSum + (1.5 + 3.03) * cSum + MC_SM_OCTAVE_OFFSETS);
}

// x^e for x >= 0, e > 0 (0^e = 0). exp2/log2 directly: pow() on a value FXC
// cannot prove non-negative warns (X3571), and log2(0) = -inf gives 0 here.
float MC_SmPow(float x, float e) { return exp2(e * log2(x)); }

// The style bit of slot b (StyleBits: an empty slot is Sand; style >= 32 none).
uint MC_SmStyleBit(int b)
{
    int st = (int)_BiomeMaskShade[b].x;
    st = st < 0 ? 0 : st;
    return st < 32 ? (1u << (uint)st) : 0u;
}

// ub_from_w_intervals + style_bits (UbFromWIntervals, StyleBits): the
// shading-weight upper bound of each slot from the weight intervals, and the
// bits of the slots that reach MC_SM_T. `have` = bits already known (their
// slots are skipped: the result is OR-ed anyway). A NaN bound sets its bit.
uint MC_SmBitsFromW(int n, float wlo[MC_MAX_BIOMES], float whi[MC_MAX_BIOMES], uint have)
{
    uint bits = 0u;
    [loop] for (int b = 0; b < n; b++)
    {
        uint bit = MC_SmStyleBit(b);
        if (((have | bits) & bit) == bit) continue;
        float rest = 0.0, kmax = 1.0;
        bool any = false;
        [loop] for (int j = 0; j < n; j++)
        {
            if (j == b) continue;
            float kj = _BiomeMaskShade[j].y;
            rest += MC_SmPow(max(wlo[j], MC_SM_FLOOR), kj);
            kmax = any ? max(kmax, kj) : kj;
            any = true;
        }
        if (!any) kmax = 1.0;
        float s = saturate(1.0 - whi[b]);
        float unity = kmax <= 1.0 ? s : MC_SmPow((float)(n - 1), 1.0 - kmax) * MC_SmPow(s, kmax);
        float fb = MC_SmPow(max(whi[b], MC_SM_FLOOR), _BiomeMaskShade[b].y);
        float ub = fb / (fb + max(rest, unity));
        if (!(ub < MC_SM_T)) bits |= bit;
    }
    return bits;
}

// ub_softmax (UbSoftmax): weight intervals from raw-score intervals [a - M, a + M].
uint MC_SmBitsFromRaw(int n, float sharp, float raw[MC_MAX_BIOMES], float M, uint have)
{
    float wlo[MC_MAX_BIOMES], whi[MC_MAX_BIOMES];
    [unroll] for (int z = 0; z < MC_MAX_BIOMES; z++) { wlo[z] = 0.0; whi[z] = 0.0; }
    [loop] for (int b = 0; b < n; b++)
    {
        float accHi = 1.0, accLo = 1.0;
        float hib = raw[b] + M, lob = raw[b] - M;
        [loop] for (int j = 0; j < n; j++)
        {
            if (j == b) continue;
            accHi += exp(min(sharp * ((raw[j] - M) - hib), MC_SM_EXP_CLAMP));
            accLo += exp(min(sharp * ((raw[j] + M) - lob), MC_SM_EXP_CLAMP));
        }
        whi[b] = 1.0 / accHi;
        wlo[b] = 1.0 / accLo;
    }
    return MC_SmBitsFromW(n, wlo, whi, have);
}

// ------------------------------------------------------------------ flat

// raw_flat (RawFlat). The score line is BiomeSelect.hlsl MC_BiomeWeightsFlatRelief's:
// keep in lockstep with BiomeSelect.hlsl (not included-and-refactored: that file recompiles SandTerrain)
uint MC_SmNodeFlat(float wx, float wz, BiomeSelectParams P, float M, uint have)
{
    uint s = (uint)(int)P.seed;
    int n = P.count;
    float raw[MC_MAX_BIOMES];
    [unroll] for (int z = 0; z < MC_MAX_BIOMES; z++) raw[z] = -3.402823e38;
    [loop] for (int i = 0; i < n; i++)
        raw[i] = MC_Fbm(wx / P.regionScale + i * 13.7, wz / P.regionScale - i * 7.3,
                        2, s + (uint)(i * 191), 0.0) + P.bias[i];
    return MC_SmBitsFromRaw(n, P.sharpness, raw, M, have);
}

// tile_ind_part (TileIndPart): one monotone factor of MC_LabTileIndicator
// (BiomeSelect.hlsl). `xAxis` picks x (column) or z (row); `rise` the
// inner-low-edge smoothstep, else the falling factor of the inner-high edge.
// A missing neighbour is 1.
float MC_SmTilePart(BiomeSelectParams P, uint k, float v, bool xAxis, bool rise)
{
    uint count = (uint)P.tileCount;
    uint cols = (uint)P.tileColumns;
    uint col = k % cols, row = k / cols;
    float ts = P.tileSize, h = 0.5 * P.tileBorder;
    float r = 1.0;
    [branch] if (xAxis)
    {
        float x0 = col * ts, x1 = x0 + ts;
        if (rise) { if (col != 0u) r = MC_Smoothstep(x0 - h, x0 + h, v); }
        else if (col + 1u < cols && k + 1u < count) r = 1.0 - MC_Smoothstep(x1 - h, x1 + h, v);
    }
    else
    {
        float z0 = row * ts, z1 = z0 + ts;
        if (rise) { if (row != 0u) r = MC_Smoothstep(z0 - h, z0 + h, v); }
        else if (k + cols < count) r = 1.0 - MC_Smoothstep(z1 - h, z1 + h, v);
    }
    return r;
}

// mask_flat's tiles branch (TileIntervals): the indicator sum T_j of each slot
// over the node's cell [g - r, g + r] (each factor's extremes are at the cell
// ends), then w_j = T_j / sum(T) bounded from the T intervals.
uint MC_SmNodeTiles(float gx, float gz, float rx, float rz, BiomeSelectParams P, uint have)
{
    int n = P.count;
    float tlo[MC_MAX_BIOMES], thi[MC_MAX_BIOMES];
    [unroll] for (int z = 0; z < MC_MAX_BIOMES; z++) { tlo[z] = 0.0; thi[z] = 0.0; }
    uint cnt = min((uint)P.tileCount, (uint)MC_MAX_LAB_TILES);
    [loop] for (uint t = 0u; t < cnt; t++)
    {
        int sl = (int)P.tileBiome[t];
        if (sl < 0 || sl >= n) continue;   // MC_LabTileWeights only matches slots 0..n-1
        float axLo = MC_SmTilePart(P, t, gx - rx, true, true), axHi = MC_SmTilePart(P, t, gx + rx, true, true);
        float bxLo = MC_SmTilePart(P, t, gx + rx, true, false), bxHi = MC_SmTilePart(P, t, gx - rx, true, false);
        float azLo = MC_SmTilePart(P, t, gz - rz, false, true), azHi = MC_SmTilePart(P, t, gz + rz, false, true);
        float bzLo = MC_SmTilePart(P, t, gz + rz, false, false), bzHi = MC_SmTilePart(P, t, gz - rz, false, false);
        tlo[sl] += axLo * bxLo * azLo * bzLo;
        thi[sl] += axHi * bxHi * azHi * bzHi;
    }
    float sumLo = 0.0, sumHi = 0.0;
    [loop] for (int j = 0; j < n; j++)
    {
        tlo[j] = max(tlo[j] - MC_SM_GPU_TILE_SLACK, MC_SM_TILE_FLOOR);
        thi[j] = max(thi[j] + MC_SM_GPU_TILE_SLACK, MC_SM_TILE_FLOOR);
        sumLo += tlo[j];
        sumHi += thi[j];
    }
    float wlo[MC_MAX_BIOMES], whi[MC_MAX_BIOMES];
    [unroll] for (int y = 0; y < MC_MAX_BIOMES; y++) { wlo[y] = 0.0; whi[y] = 0.0; }
    [loop] for (int m = 0; m < n; m++)
    {
        whi[m] = thi[m] / (thi[m] + (sumLo - tlo[m]));
        wlo[m] = tlo[m] / (tlo[m] + (sumHi - thi[m]));
    }
    return MC_SmBitsFromW(n, wlo, whi, have);
}

// ---------------------------------------------------------------- planet

// raw_sphere (RawSphere). `pos` is the selection point on the sphere. The
// score line is BiomeSelect.hlsl MC_BiomeWeightsSphereRelief's:
// keep in lockstep with BiomeSelect.hlsl (not included-and-refactored: that file recompiles SandTerrain)
uint MC_SmNodeSphere(float3 pos, BiomeSelectParams P, float M, uint have)
{
    uint s = (uint)(int)P.seed;
    int n = P.count;
    float3 q = pos / P.regionScale;
    float raw[MC_MAX_BIOMES];
    [unroll] for (int z = 0; z < MC_MAX_BIOMES; z++) raw[z] = -3.402823e38;
    [loop] for (int i = 0; i < n; i++)
        raw[i] = MC_Fbm3(q.x + i * 13.7, q.y - i * 7.3, q.z + i * 5.1, 2, s + (uint)(i * 191), 0.0) + P.bias[i];
    return MC_SmBitsFromRaw(n, P.sharpness, raw, M, have);
}

// 1 / |v| to a few float ulps whatever the hardware rsq precision: one Newton
// step (relative error 1.5 e^2 + rounding).
float MC_SmInvLen(float3 v)
{
    float Q = dot(v, v);
    float inv = rsqrt(Q);
    return inv * (1.5 - 0.5 * Q * inv * inv);
}

// ------------------------------------------------------------------ setup

// Everything about the box that every node shares; group-uniform.
struct MCSmBox
{
    uint unionMask;
    uint fixedMask;     // the answer when mode == 0
    uint mode;          // 0 fixed, 1 flat noise, 2 lab tiles, 3 planet
    float x0, z0, x1, z1;
    float M;            // raw-score margin (modes 1, 3)
    float rx, rz;       // tile cell half-widths (mode 2)
    float3 T, t1, t2;   // planet: tangent point n R and the plane's axes
    float u0, u1, v0, v1;
};

// One exit, no early returns: FXC's flow analysis otherwise warns "potentially
// uninitialized" on a struct returned from several places (X4000).
MCSmBox MC_SmSetup(float3 bminIn, float3 bmaxIn, BiomeSelectParams P)
{
    MCSmBox B;
    B.unionMask = 0u; B.fixedMask = 0u; B.mode = 0u;
    B.x0 = 0.0; B.z0 = 0.0; B.x1 = 0.0; B.z1 = 0.0;
    B.M = 0.0; B.rx = 0.0; B.rz = 0.0;
    B.T = float3(0.0, 0.0, 0.0); B.t1 = B.T; B.t2 = B.T;
    B.u0 = 0.0; B.u1 = 0.0; B.v0 = 0.0; B.v1 = 0.0;

    int n = P.count;
    [loop] for (int i = 0; i < n; i++) B.unionMask |= MC_SmStyleBit(i);   // UnionMask

    bool planet = _PlanetBuf[0].isPlanet > 0.5;
    float R = _PlanetBuf[0].radius;
    // BiomeStyleMaskParams.valid (lab tiles are already sanitised: tileCount 0 = off)
    bool valid = n > 0 && P.regionScale > 0.0 && P.sharpness >= 0.0 && P.sharpness < 3.402823e38 &&
                 (!planet || R > 0.0);
    // invalid: 0, the union material. One style in the world: only ever that one.
    B.fixedMask = valid ? B.unionMask : 0u;
    bool bound = valid && B.unionMask != 0u && countbits(B.unionMask) > 1u;

    float3 lo = min(bminIn, bmaxIn), hi = max(bminIn, bmaxIn);
    const float g1 = (float)(MC_SM_G - 1);

    [branch] if (bound && planet)
    {
        // mask_planet (MaskPlanet), in float and in offsets from the tangent
        // point T = n R so that nothing but the node position itself carries
        // 1e5 m magnitudes; MC_SM_GPU_PLANET_FERR bounds what float still costs.
        // Any failure leaves mode 0 with fixedMask = the union.
        float3 C = _PlanetBuf[0].center;
        float3 c = 0.5 * (lo + hi) - C;
        // tangent_frame: n = normalize(c); a = |n.y| < 0.9 ? (0,1,0) : (1,0,0);
        // t1 = normalize(cross(a, n)); t2 = cross(n, t1).
        bool ok = dot(c, c) > 1e-12;
        float3 nrm = c * MC_SmInvLen(ok ? c : float3(1.0, 0.0, 0.0));
        float3 a = abs(nrm.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
        float3 c1 = cross(a, nrm);
        float3 t1 = c1 * MC_SmInvLen(c1);
        float3 t2 = cross(nrm, t1);
        float3 T = nrm * R;
        float u0 = 3.402823e38, u1 = -3.402823e38, v0 = 3.402823e38, v1 = -3.402823e38, dnMin = 3.402823e38;
        [unroll] for (uint k = 0u; k < 8u; k++)
        {
            float3 corner = float3((k & 1u) != 0u ? hi.x : lo.x, (k & 2u) != 0u ? hi.y : lo.y, (k & 4u) != 0u ? hi.z : lo.z);
            float3 d = (corner - C) - T;            // offset from the tangent point
            float dn = R + dot(d, nrm);             // (corner - C) . n
            dnMin = min(dnMin, dn);
            if (!(dn > 0.01 * R)) ok = false;       // box reaches far round the sphere (or through the centre)
            // gnomonic image g = p R / dn; (g - T) . t = (d . t) R / dn + (R / dn - 1) (T . t).
            // T . t ~ R * 1e-7 and |R / dn - 1| ~ |d . n| / R, so the dropped term is
            // ~1e-7 |d . n|: millimetres for chunk-sized boxes near the surface (inside
            // MC_SM_GPU_PLANET_FERR), NOT for boxes large against R (R / dn reaches 100
            // at the 0.01 R cut-off), which no chunk is
            float sc = R / dn;
            float u = dot(d, t1) * sc, v = dot(d, t2) * sc;
            u0 = min(u0, u); u1 = max(u1, u);
            v0 = min(v0, v); v1 = max(v1, v);
        }
        if (ok)
        {
            float du = (u1 - u0) / g1, dv = (v1 - v0) / g1;
            // a point moved by d moves its selection point by at most d R / dnMin
            // (MaskPlanet); the float error is on the node's selection point
            float r = 0.5 * sqrt(du * du + dv * dv) + MC_SM_EPS_POS * R / dnMin + MC_SM_GPU_PLANET_FERR * R;
            // selection points have |pos| = R, so sum_axes |pos_i| / rs <= sqrt(3) R / rs
            B.M = MC_SM_LIP3 / P.regionScale * r + MC_SM_EPS_RAW + MC_SM_GPU_RAW +
                  MC_SmInputSlack(MC_SM_LIP3, 1.7320508 * R / P.regionScale, MC_SM_OFFSETS_SPHERE, n);
            B.T = T; B.t1 = t1; B.t2 = t2;
            B.u0 = u0; B.u1 = u1; B.v0 = v0; B.v1 = v1;
            B.mode = 3u;
        }
    }
    else if (bound)
    {
        // mask_flat (MaskFlat): the chunk's (x, z) footprint
        B.x0 = lo.x; B.z0 = lo.z; B.x1 = hi.x; B.z1 = hi.z;
        float dx = (B.x1 - B.x0) / g1, dz = (B.z1 - B.z0) / g1;
        float big = max(max(abs(B.x0), abs(B.x1)), max(abs(B.z0), abs(B.z1)));
        float slack = MC_SM_GPU_POS_ULPS * big;
        if (P.tileCount > 0.5)
        {
            B.rx = 0.5 * dx + MC_SM_EPS_POS + slack;
            B.rz = 0.5 * dz + MC_SM_EPS_POS + slack;
            B.mode = 2u;
        }
        else
        {
            float r = 0.5 * sqrt(dx * dx + dz * dz) + MC_SM_EPS_POS + slack;
            B.M = MC_SM_LIP2 / P.regionScale * r + MC_SM_EPS_RAW + MC_SM_GPU_RAW +
                  MC_SmInputSlack(MC_SM_LIP2, 2.0 * big / P.regionScale, MC_SM_OFFSETS_FLAT, n);
            B.mode = 1u;
        }
    }
    return B;
}

// The bits of node i (0 .. G*G-1; ix = i / G outer, iz = i % G, as the C# loops).
uint MC_SmNode(MCSmBox B, BiomeSelectParams P, uint i, uint have)
{
    uint ix = i / (uint)MC_SM_G, iz = i % (uint)MC_SM_G;
    const float g1 = (float)(MC_SM_G - 1);
    uint bits = 0u;
    [branch] if (B.mode == 3u)
    {
        float uu = B.u0 + (B.u1 - B.u0) * ((float)ix / g1);
        float vv = B.v0 + (B.v1 - B.v0) * ((float)iz / g1);
        float3 q = B.T + (uu * B.t1 + vv * B.t2);
        // the point on the sphere, as MC_BiomeWeightsSphereRelief receives it
        float3 pos = q * (_PlanetBuf[0].radius * MC_SmInvLen(q));
        bits = MC_SmNodeSphere(pos, P, B.M, have);
    }
    else
    {
        float gx = B.x0 + (B.x1 - B.x0) * ((float)ix / g1);
        float gz = B.z0 + (B.z1 - B.z0) * ((float)iz / g1);
        [branch] if (B.mode == 2u) bits = MC_SmNodeTiles(gx, gz, B.rx, B.rz, P, have);
        else bits = MC_SmNodeFlat(gx, gz, P, B.M, have);
    }
    return bits;
}

// The style mask of the world box [bmin, bmax] (BiomeStyleMask.Compute with
// displacement 0). The box must contain every FINAL vertex of the chunk,
// after the secondary offset. Group-cooperative over 64 threads: thread gti
// takes nodes gti, gti + 64, ... of the G x G grid. Call it from uniform
// control flow with the same box on every thread of the group; `mask` is valid
// on every thread on return. 0 = the params are unusable (union material).
void MC_StyleMaskGroup(float3 bmin, float3 bmax, uint gti, out uint mask)
{
    int n = min((int)_BiomeBlendBuf[0].biomeCount, MC_MAX_BIOMES);
    BiomeSelectParams P = MC_BiomeSelectFromBuffers(n);
    MCSmBox B = MC_SmSetup(bmin, bmax, P);
    if (gti == 0u) gSmMask = B.mode == 0u ? B.fixedMask : 0u;
    GroupMemoryBarrierWithGroupSync();
    uint nodes = B.mode == 0u ? 0u : (uint)(MC_SM_G * MC_SM_G);
    [loop] for (uint i = gti; i < nodes; i += 64u)
    {
        uint have = gSmMask;                     // a stale read only skips less work
        if (have == B.unionMask) break;          // the bound can say no more
        uint bits = MC_SmNode(B, P, i, have);
        if ((bits & ~have) != 0u) InterlockedOr(gSmMask, bits);
    }
    GroupMemoryBarrierWithGroupSync();
    mask = gSmMask;
}

#endif
