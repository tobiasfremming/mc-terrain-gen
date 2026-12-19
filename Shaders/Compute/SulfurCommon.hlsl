#ifndef MC_SULFUR_COMMON_INCLUDED
#define MC_SULFUR_COMMON_INCLUDED

#include "TerrainNoiseGPU.hlsl"   // MC_Hash

// GPU twin of SulfurMath in Scripts/Terrain/SulfurField.cs (same op order,
// same hash): the Sulfur density leaf (DensitySulfur.hlsl) and the terrain
// shader's ground / region / rock tests (Biomes/SulfurShell.hlsl).
// XT95's terrain (Anatole Duprat 2018, CC BY-NC-SA 3.0, the user's revision)
// as the rock sub-biome.

// Mirrors SulfurGpuParams.
struct SulfurParams
{
    uint seed;
    float baseHeight;
    float hillAmp, invHillScale, bumpAmp, invBumpScale;
    float plateauHeight, invPlateauScale, plateauThreshold, plateauEdge;
    float invRegionScale, invRegionDetailScale, regionThreshold, regionBand;
    float rockLift, noiseFreq, dispAmp, minFwU;
    float clusterCell, invClusterCell, clusterChance, clusterRMin, clusterRMax, clusterLift;
    float smallFreq, smallAmp, minFwS;
    float octaveGain;
    float springCell, invSpringCell, springChance, geyserChance;
    float poolRMin, poolRMax, poolDepth, poolRim;
    float craterHeight, craterRMin, craterRMax;
    float terraceChance, terraceRMin, terraceRMax, terraceHeight, organic;
    float fumaroleCell, invFumaroleCell, fumaroleChance;
};

float MC_SulH2(int ix, int iy, uint seed) { return (float)MC_Hash((uint)ix, (uint)iy, seed) * (1.0 / 4294967296.0); }
float MC_SulH3(int ix, int iy, int iz, uint seed) { return (float)MC_Hash((uint)ix, (uint)(iy + iz * 157), seed) * (1.0 / 4294967296.0); }

float MC_SulFade(float fw, float feat)
{
    float t = saturate((fw / feat - 0.5) / 0.5);
    return 1.0 - t * t * (3.0 - 2.0 * t);
}

float MC_SulVN2(float x, float z, uint seed)
{
    float fx0 = floor(x), fz0 = floor(z);
    int ix = (int)fx0, iz = (int)fz0;
    float fx = x - fx0, fz = z - fz0;
    float ux = fx * fx * (3.0 - 2.0 * fx), uz = fz * fz * (3.0 - 2.0 * fz);
    float a = MC_SulH2(ix, iz, seed), b = MC_SulH2(ix + 1, iz, seed), c = MC_SulH2(ix, iz + 1, seed), d = MC_SulH2(ix + 1, iz + 1, seed);
    return a + (b - a) * ux + (c - a) * uz + (a - b - c + d) * ux * uz;
}

float MC_SulGroundBase(float x, float z, SulfurParams p)
{
    float hills = (MC_SulVN2(x * p.invHillScale, z * p.invHillScale, p.seed + 1u) - 0.5) * p.hillAmp
                + (MC_SulVN2(x * p.invBumpScale, z * p.invBumpScale, p.seed + 2u) - 0.5) * p.bumpAmp;
    float pl = MC_SulVN2(x * p.invPlateauScale, z * p.invPlateauScale, p.seed + 3u);
    float pm = saturate((pl - p.plateauThreshold) / p.plateauEdge);
    pm = pm * pm * (3.0 - 2.0 * pm);
    return hills + pm * p.plateauHeight;
}

// the rock sub-biome's weight, 0..1
float MC_SulRegion(float x, float z, SulfurParams p)
{
    float r = MC_SulVN2(x * p.invRegionScale, z * p.invRegionScale, p.seed + 5u) * 0.65
            + MC_SulVN2(x * p.invRegionDetailScale, z * p.invRegionDetailScale, p.seed + 6u) * 0.35;
    float t = saturate((r - p.regionThreshold) / p.regionBand);
    return t * t * (3.0 - 2.0 * t);
}

// ---- springs (SulfurMath: SpringCell / SpringFlat / SpringPools / PoolHeight / SpringGround / Ground) ----
#define MC_SUL_MAXPOOLS 8
#define MC_SUL_TERRACE_CANDS 16
#define MC_SUL_POOL 0
#define MC_SUL_GEYSER 1
#define MC_SUL_TERRACES 2
#define MC_SUL_CRATERWARP 0.12

struct MC_SulSpring
{
    int kind;
    bool green;
    float x, z, Rk, Rt, mound;
    uint hash;
};

struct MC_SulPool
{
    bool geyser, terrace;
    float x, z, R, Rc, Rt, L, level, depth, crest, rim, warp;
    uint seed;
};

float MC_SulSH(int cx, int cz, int k, uint seed) { return MC_SulH2(cx * 13 + k, cz, seed); }

bool MC_SulSpringCell(int cx, int cz, SulfurParams p, out MC_SulSpring s)
{
    s = (MC_SulSpring)0;
    uint sd = p.seed + 61u;
    if (p.springChance <= 0.0 || MC_SulSH(cx, cz, 5, sd) >= p.springChance) return false;
    float k = MC_SulSH(cx, cz, 6, sd);
    s.kind = k < p.geyserChance ? MC_SUL_GEYSER : (k < p.geyserChance + p.terraceChance ? MC_SUL_TERRACES : MC_SUL_POOL);
    s.green = MC_SulSH(cx, cz, 7, sd) < 0.5;
    s.hash = MC_Hash((uint)cx, (uint)cz, sd + 1u);
    float u = MC_SulSH(cx, cz, 2, sd);
    if (s.kind == MC_SUL_GEYSER) { s.Rk = p.craterRMin + (p.craterRMax - p.craterRMin) * u; s.Rt = 2.8 * s.Rk * (1.0 + MC_SUL_CRATERWARP); }
    else if (s.kind == MC_SUL_TERRACES) { s.Rk = p.terraceRMin + (p.terraceRMax - p.terraceRMin) * u; s.Rt = s.Rk * (1.0 + p.organic) + 3.0; s.mound = p.terraceHeight * (0.6 + 0.8 * MC_SulSH(cx, cz, 3, sd)); }
    else { s.Rk = p.poolRMin + (p.poolRMax - p.poolRMin) * u; s.Rt = 1.7 * s.Rk * (1.0 + p.organic); }
    float J = max(0.5 * p.springCell - s.Rt - 1.0, 0.0);
    s.x = ((float)cx + 0.5) * p.springCell + (MC_SulSH(cx, cz, 0, sd) * 2.0 - 1.0) * J;
    s.z = ((float)cz + 0.5) * p.springCell + (MC_SulSH(cx, cz, 1, sd) * 2.0 - 1.0) * J;
    return true;
}

bool MC_SulSpringFlat(SulfurParams p, MC_SulSpring s)
{
    if (MC_SulRegion(s.x, s.z, p) > 0.0) return false;
    if (MC_SulRegion(s.x + s.Rt, s.z, p) > 0.0 || MC_SulRegion(s.x - s.Rt, s.z, p) > 0.0) return false;
    if (MC_SulRegion(s.x, s.z + s.Rt, p) > 0.0 || MC_SulRegion(s.x, s.z - s.Rt, p) > 0.0) return false;
    return true;
}

float MC_SulAngNoise(float ux, float uz, uint seed, float o)
{
    return 0.6 * MC_SulVN2(ux * 1.3 + o, uz * 1.3 + o, seed) + 0.4 * MC_SulVN2(ux * 3.1 + o + 7.7, uz * 3.1 + o + 3.3, seed + 1u);
}

float MC_SulWarpedDist(MC_SulPool q, float dx, float dz, out float rimK)
{
    float rr = sqrt(dx * dx + dz * dz);
    rimK = 1.0;
    if (rr < 1e-4) return rr;
    float ux = dx / rr, uz = dz / rr;
    float n = MC_SulAngNoise(ux, uz, q.seed, 0.0);
    rimK = 0.6 + 0.8 * MC_SulAngNoise(ux, uz, q.seed + 7u, 20.0);
    return rr / (1.0 + q.warp * (2.0 * n - 1.0));
}

float MC_SulDomeAt(MC_SulSpring s, float d)
{
    float t = d / s.Rk;
    if (t >= 1.0) return 0.0;
    float b = 1.0 - t * t;
    return s.mound * b * b;
}

float MC_SulMoundDist(SulfurParams p, MC_SulSpring s, float dx, float dz)
{
    float rr = sqrt(dx * dx + dz * dz);
    if (rr < 1e-4) return rr;
    return rr / (1.0 + p.organic * (2.0 * MC_SulAngNoise(dx / rr, dz / rr, s.hash, 40.0) - 1.0));
}

float MC_SulH2u(int a, int b, uint sd) { return MC_SulH2(a, b, sd); }

// The lone pool, or a geyser's vent pool.
MC_SulPool MC_SulSinglePool(SulfurParams p, MC_SulSpring s)
{
    uint sd = s.hash;
    MC_SulPool q = (MC_SulPool)0;
    q.x = s.x; q.z = s.z; q.seed = sd; q.L = MC_SulGroundBase(s.x, s.z, p);
    float v = MC_SulH2u((int)(sd & 0xFFFFu), 3, sd);
    if (s.kind == MC_SUL_GEYSER)
    {
        q.geyser = true;
        q.warp = MC_SUL_CRATERWARP;
        q.Rc = s.Rk; q.R = 0.4 * s.Rk; q.Rt = 2.8 * s.Rk;
        float hc = p.craterHeight * (0.6 + 0.8 * v);
        q.crest = q.L + hc;
        q.level = q.L + 0.55 * hc;
        q.depth = 1.2;
        q.rim = 0.0;
    }
    else
    {
        q.warp = p.organic;
        q.R = s.Rk; q.Rt = 1.7 * s.Rk; q.Rc = q.R + 0.25 * (q.Rt - q.R);
        q.level = q.L;
        q.depth = p.poolDepth * (0.7 + 0.6 * v);
        q.rim = p.poolRim;
    }
    return q;
}

// Terrace candidate k: its place and radius (false: no room).
bool MC_SulTerraceCand(SulfurParams p, MC_SulSpring s, int k, out float x, out float z, out float R)
{
    uint sd = s.hash;
    float ang = 6.2831853 * MC_SulH2u(k, 11, sd);
    float rad = sqrt(MC_SulH2u(k, 12, sd)) * 0.8 * s.Rk;
    R = 1.2 + 2.3 * MC_SulH2u(k, 13, sd);
    float rt = 1.7 * R * (1.0 + p.organic);
    x = 0; z = 0;
    if (rad + rt > s.Rk + 2.0) { rad = s.Rk + 2.0 - rt; if (rad < 0.0) return false; }
    x = s.x + rad * cos(ang); z = s.z + rad * sin(ang);
    return true;
}

// Which of the 12 candidates are terrace pools (SulfurMath.SpringPools' greedy
// order, without an array: earlier pools are recomputed from the hash).
uint MC_SulTerraceMask(SulfurParams p, MC_SulSpring s)
{
    // no break / continue: fxc must be able to keep both loops as loops (this
    // runs inside the biome blend's [loop])
    uint mask = 0u;
    int n = 0;
    float a1 = 1.0 + p.organic;
    [loop] for (int k = 0; k < MC_SUL_TERRACE_CANDS; k++)
    {
        float x, z, R;
        bool ok = MC_SulTerraceCand(p, s, k, x, z, R) && n < MC_SUL_MAXPOOLS;
        [loop] for (int j = 0; j < MC_SUL_TERRACE_CANDS; j++)
        {
            float xj, zj, Rj;
            MC_SulTerraceCand(p, s, j, xj, zj, Rj);
            float ex = x - xj, ez = z - zj;
            float need = 1.25 * (R + Rj) * a1 + 0.3;
            bool accepted = j < k && ((mask >> (uint)j) & 1u) != 0u;   // only pools accepted before k
            ok = ok && !(accepted && ex * ex + ez * ez < need * need);
        }
        mask |= ok ? (1u << (uint)k) : 0u;
        n += ok ? 1 : 0;
    }
    return mask;
}

MC_SulPool MC_SulTerracePool(SulfurParams p, MC_SulSpring s, int k, float x, float z, float R)
{
    uint sd = s.hash;
    MC_SulPool q = (MC_SulPool)0;
    q.terrace = true; q.x = x; q.z = z; q.R = R; q.warp = p.organic; q.seed = sd + 101u * (uint)(k + 1);
    q.Rt = 1.7 * R; q.Rc = q.R + 0.25 * (q.Rt - q.R);
    q.L = MC_SulGroundBase(x, z, p) + MC_SulDomeAt(s, MC_SulMoundDist(p, s, x - s.x, z - s.z));
    q.level = q.L;
    q.depth = 0.35 + 0.6 * MC_SulH2u(k, 14, sd);
    q.rim = p.poolRim * (0.6 + 0.6 * MC_SulH2u(k, 15, sd));
    return q;
}

float MC_SulSmooth(float t) { t = saturate(t); return t * t * (3.0 - 2.0 * t); }

float MC_SulPoolHeight(MC_SulPool q, float rw, float G, float rimK)
{
    if (rw < q.R)
    {
        float t = rw / q.R, b = 1.0 - t * t;
        return q.level - q.depth * b * b;
    }
    if (q.geyser)
    {
        if (rw < q.Rc)
        {
            float t = (rw - q.R) / (q.Rc - q.R);
            float k = 1.0 - (1.0 - t) * (1.0 - t);
            return q.level + (q.crest - q.level) * k;
        }
        return q.crest + (G - q.crest) * MC_SulSmooth((rw - q.Rc) / (q.Rt - q.Rc));
    }
    float sb = (rw - q.R) / (q.Rt - q.R);
    float w = sb < 0.25 ? sin(sb * 6.2831853) : 1.0 - MC_SulSmooth((sb - 0.25) / 0.75);
    float h = q.L + (G - q.L) * MC_SulSmooth(sb) + q.rim * rimK * w;
    float lo = q.level + 0.35 * q.rim * w - 100.0 * MC_SulSmooth((sb - 0.25) / 0.5);
    h = max(h, lo);
    if (q.terrace && G > h) h += (G - h) * MC_SulSmooth((sb - 0.05) / 0.24);
    return h;
}

void MC_SulPoolApply(MC_SulPool q, float x, float z, inout float H, inout float shore)
{
    float rimK;
    float rw = MC_SulWarpedDist(q, x - q.x, z - q.z, rimK);
    shore = min(shore, rw - q.R);
    if (rw < q.Rt) H = MC_SulPoolHeight(q, rw, H, rimK);
}

float MC_SulSpringGround(SulfurParams p, MC_SulSpring s, float x, float z, float G, out float shore)
{
    shore = 1e9;
    if (s.kind != MC_SUL_TERRACES)
    {
        float H1 = G;
        MC_SulPoolApply(MC_SulSinglePool(p, s), x, z, H1, shore);
        return H1;
    }
    float H = G + MC_SulDomeAt(s, MC_SulMoundDist(p, s, x - s.x, z - s.z));
    uint mask = MC_SulTerraceMask(p, s);
    [loop] for (int k = 0; k < MC_SUL_TERRACE_CANDS; k++)
    {
        if (((mask >> (uint)k) & 1u) != 0u)
        {
            float px, pz, R;
            MC_SulTerraceCand(p, s, k, px, pz, R);
            MC_SulPoolApply(MC_SulTerracePool(p, s, k, px, pz, R), x, z, H, shore);
        }
    }
    return H;
}

// the ground: the plain's hills faded out under the rock regions, springs built in.
// springNear: 1 on a spring's footprint, fading out a cluster's reach beyond;
// shore: organic distance to the nearest shore (negative under water), 1e9 if none near.
float MC_SulGroundFull(float x, float z, float region, SulfurParams p, out float springNear, out float shore, out MC_SulSpring s)
{
    springNear = 0.0; shore = 1e9;
    float G = MC_SulGroundBase(x, z, p) * (1.0 - region);
    int cx = (int)floor(x * p.invSpringCell), cz = (int)floor(z * p.invSpringCell);
    if (p.springChance <= 0.0 || !MC_SulSpringCell(cx, cz, p, s)) { s = (MC_SulSpring)0; return G; }
    float dx = x - s.x, dz = z - s.z;
    float rr = sqrt(dx * dx + dz * dz);
    float reach = 1.25 * p.clusterRMax + 2.0;
    if (rr >= s.Rt + reach) return G;
    springNear = 1.0 - MC_SulSmooth((rr - s.Rt) / reach);
    if (rr >= s.Rt + 8.0 || !MC_SulSpringFlat(p, s)) return G;
    float H = MC_SulSpringGround(p, s, x, z, G, shore);
    return rr >= s.Rt ? G : H;
}

float MC_SulGround(float x, float z, float region, SulfurParams p, out float springNear)
{
    float shore; MC_SulSpring s;
    return MC_SulGroundFull(x, z, region, p, springNear, shore, s);
}

// ---- fumaroles (SulfurMath.Fumarole): steaming vents, clustered per cell ----
#define MC_SUL_MAXVENTS 5
// vent k of cell (cx, cz): false if the cell has no field or k is past its count
bool MC_SulFumarole(int cx, int cz, int k, SulfurParams p, out float2 xz, out float strength)
{
    xz = 0; strength = 0;
    uint sd = p.seed + 71u;
    if (p.fumaroleChance <= 0.0 || MC_SulSH(cx, cz, 0, sd) >= p.fumaroleChance) return false;
    int count = 1 + (int)(MC_SulSH(cx, cz, 1, sd) * MC_SUL_MAXVENTS * 0.999);
    if (k >= count) return false;
    float cxm = ((float)cx + 0.5) * p.fumaroleCell + (MC_SulSH(cx, cz, 2, sd) * 2.0 - 1.0) * 0.2 * p.fumaroleCell;
    float czm = ((float)cz + 0.5) * p.fumaroleCell + (MC_SulSH(cx, cz, 3, sd) * 2.0 - 1.0) * 0.2 * p.fumaroleCell;
    float ang = 6.2831853 * MC_SulSH(cx, cz, 10 + k, sd);
    float rad = sqrt(MC_SulSH(cx, cz, 20 + k, sd)) * 0.18 * p.fumaroleCell;
    xz = float2(cxm + rad * cos(ang), czm + rad * sin(ang));
    strength = 0.3 + 0.7 * MC_SulSH(cx, cz, 30 + k, sd);
    return true;
}

// iq's noised: (dx, dy, dz, value in -1..1)
float4 MC_SulNoised(float3 x, uint seed)
{
    float3 pf = floor(x);
    int ix = (int)pf.x, iy = (int)pf.y, iz = (int)pf.z;
    float3 w = x - pf;
    float3 u = w * w * w * (w * (w * 6.0 - 15.0) + 10.0);
    float3 du = 30.0 * w * w * (w * (w - 2.0) + 1.0);
    float a = MC_SulH3(ix, iy, iz, seed), b = MC_SulH3(ix + 1, iy, iz, seed);
    float c = MC_SulH3(ix, iy + 1, iz, seed), d = MC_SulH3(ix + 1, iy + 1, iz, seed);
    float e = MC_SulH3(ix, iy, iz + 1, seed), f = MC_SulH3(ix + 1, iy, iz + 1, seed);
    float g = MC_SulH3(ix, iy + 1, iz + 1, seed), h = MC_SulH3(ix + 1, iy + 1, iz + 1, seed);
    float k1 = b - a, k2 = c - a, k3 = e - a, k4 = a - b - c + d;
    float k5 = a - c - e + g, k6 = a - b - e + f, k7 = -a + b + c - d + e - f - g + h;
    float v = -1.0 + 2.0 * (a + k1 * u.x + k2 * u.y + k3 * u.z + k4 * u.x * u.y + k5 * u.y * u.z + k6 * u.z * u.x + k7 * u.x * u.y * u.z);
    return float4(2.0 * du.x * (k1 + k4 * u.y + k6 * u.z + k7 * u.y * u.z),
                  2.0 * du.y * (k2 + k5 * u.z + k4 * u.x + k7 * u.z * u.x),
                  2.0 * du.z * (k3 + k6 * u.x + k5 * u.y + k7 * u.x * u.y), v);
}

// XT95's displacement (the user's revision): 7 octaves, mgn .4 x .35^i, warp
// .2 s, s x 3 after octave 2; octaves fade out by fwE (the sample spacing in
// XT95 units). |D| < .615.
float MC_SulDispE(float3 q, float fwE, uint seed, float gain)
{
    float d = 0.0, mgn = 0.4, s = 1.0, freq = 1.0;
    [loop] for (int i = 0; i < 7; i++)
    {
        float f = MC_SulFade(fwE * freq, 1.0);
        if (f <= 0.0) break;
        float4 n = MC_SulNoised(q + 10.0, seed);
        d += n.w * mgn * f;
        float k = 0.2 * s * f;
        q = q * 2.0 + n.xyz * k;
        if (i == 2) s *= 3.0;
        mgn *= gain;
        freq *= 2.0;
    }
    return d;
}

float MC_SulCellHash(int cx, int cz, int k, uint seed) { return MC_SulH2(cx * 7 + k, cz, seed); }

// the rock cluster of this point's cell, 0..1 (SulfurMath.Cluster)
float MC_SulCluster(float x, float z, float region, SulfurParams p)
{
    float fcx = floor(x * p.invClusterCell), fcz = floor(z * p.invClusterCell);
    int cx = (int)fcx, cz = (int)fcz;
    uint sd = p.seed + 11u;
    if (MC_SulCellHash(cx, cz, 4, sd) >= p.clusterChance) return 0.0;
    float R = p.clusterRMin + (p.clusterRMax - p.clusterRMin) * MC_SulCellHash(cx, cz, 2, sd);
    float J = max(0.5 * p.clusterCell - 1.25 * R - 1.0, 0.0);
    float ox = (fcx + 0.5) * p.clusterCell + (MC_SulCellHash(cx, cz, 0, sd) * 2.0 - 1.0) * J;
    float oz = (fcz + 0.5) * p.clusterCell + (MC_SulCellHash(cx, cz, 1, sd) * 2.0 - 1.0) * J;
    float dx = x - ox, dz = z - oz;
    float rr = sqrt(dx * dx + dz * dz);
    if (rr >= 1.25 * R) return 0.0;
    float wob = (MC_SulVN2(x * (1.0 / 3.0) + 50.0, z * (1.0 / 3.0) + 50.0, p.seed + 41u) - 0.5) * 0.5 * R;
    float m = saturate((R + wob - rr) / (0.45 * R));
    return m * m * (3.0 - 2.0 * m) * (1.0 - region);
}

// XT95's ORIGINAL displacement (SulfurMath.Disp1): 5 warped octaves + 4 fine
float MC_SulDisp1E(float3 q, float fwE, uint seed)
{
    float3 q0 = q;
    float d = 0.0, mgn = 0.5, s = 1.0, freq = 1.0;
    [loop] for (int i = 0; i < 5; i++)
    {
        float f = MC_SulFade(fwE * freq, 1.0);
        if (f <= 0.0) return d;
        float4 n = MC_SulNoised(q + 10.0, seed);
        d += n.w * mgn * f;
        float k = 0.2 * s * f;
        q = q * 2.0 + n.xyz * k;
        if (i == 2) s = -s;
        mgn *= 0.5;
        freq *= 2.0;
    }
    q = q0 * 32.0;
    [loop] for (int j = 0; j < 4; j++)
    {
        float f = MC_SulFade(fwE * freq, 1.0);
        if (f <= 0.0) return d;
        d += MC_SulNoised(q, seed).w * mgn * f;
        q *= 2.0;
        mgn *= 0.5;
        freq *= 2.0;
    }
    return d;
}

// the density with the octaves faded by fwM (metres): the mesh passes its
// sample spacing (never finer than minFwU), the shader its pixel footprint
float MC_SulDensityAt(float3 wp, SulfurParams p, float fwM, bool meshClamp)
{
    float r = MC_SulRegion(wp.x, wp.z, p);
    float sn;
    float G = MC_SulGround(wp.x, wp.z, r, p, sn);
    float yb = wp.y - p.baseHeight;
    float g = G - yb;
    float dens = g;
    if (r > 0.0)
    {
        float fwU = fwM * p.noiseFreq;
        float fwE = (meshClamp && fwU < p.minFwU) ? p.minFwU : fwU;
        float D = MC_SulDispE(float3(wp.x * p.noiseFreq, (yb - G) * p.noiseFreq, wp.z * p.noiseFreq), fwE, p.seed, p.octaveGain);
        dens = g + r * (p.rockLift - p.dispAmp * D);
    }
    float m = MC_SulCluster(wp.x, wp.z, r, p) * (1.0 - sn);
    if (m > 0.0 && g + p.clusterLift * m + p.smallAmp * m * 0.97 > dens)
    {
        float fwS = fwM * p.smallFreq;
        float fwE1 = (meshClamp && fwS < p.minFwS) ? p.minFwS : fwS;
        float D1 = MC_SulDisp1E(float3(wp.x * p.smallFreq, (yb - G) * p.smallFreq, wp.z * p.smallFreq), fwE1, p.seed + 40u);
        float F = g + m * (p.clusterLift - p.smallAmp * D1);
        if (F > dens) dens = F;
    }
    return dens;
}

float MC_SulDensity(float3 wp, SulfurParams p, float fw)
{
    return MC_SulDensityAt(wp, p, fw, true);
}

#endif
