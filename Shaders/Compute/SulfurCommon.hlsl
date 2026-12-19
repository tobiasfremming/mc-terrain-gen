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

float MC_SulGround(float x, float z, SulfurParams p)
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
    float G = MC_SulGround(wp.x, wp.z, p);
    float yb = wp.y - p.baseHeight;
    float g = G - yb;
    float r = MC_SulRegion(wp.x, wp.z, p);
    float dens = g;
    if (r > 0.0)
    {
        float fwU = fwM * p.noiseFreq;
        float fwE = (meshClamp && fwU < p.minFwU) ? p.minFwU : fwU;
        float D = MC_SulDispE(float3(wp.x * p.noiseFreq, (yb - G) * p.noiseFreq, wp.z * p.noiseFreq), fwE, p.seed, p.octaveGain);
        dens = g + r * (p.rockLift - p.dispAmp * D);
    }
    float m = MC_SulCluster(wp.x, wp.z, r, p);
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
