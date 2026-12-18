#ifndef MC_BIOME_SELECT_INCLUDED
#define MC_BIOME_SELECT_INCLUDED

#include "TerrainNoiseGPU.hlsl"

// Biome SELECTION: which biome is where, as a pure function of world
// position. This is the single GPU copy of BiomeDensityField.ComputeWeights
// (flat worlds) and ComputeWeights3D (planets); the density compute, the
// terrain shader and the grass scatter all call it, so geometry, shading and
// grass can never disagree about a boundary. Read BIOME_SHADING.md.
//
// Nothing here is per-vertex or per-material. Callers fill BiomeSelectParams
// from wherever their parameters live (StructuredBuffers in the density
// pipeline, shader globals in surface shaders -- see BiomeSelectGlobals.hlsl)
// and get the partition-of-unity weights back.

#define MC_MAX_BIOMES 8
#define MC_MAX_LAB_TILES 8       // BiomeDensityField.MaxLabTiles
#define MC_LAB_TILE_FLOOR 1e-4   // BiomeDensityField.kLabTileFloor

struct BiomeSelectParams
{
    float seed;
    float regionScale;
    float sharpness;
    int   count;      // biomes in use, <= MC_MAX_BIOMES
    float isPlanet;   // 1: select on the sphere (normalize(p - center) * radius); 0: on (x, z)
    float3 center;
    float radius;
    float edgeBand;   // relief fade width in score units (BiomeDensityField.edgeBand); 0 = off
    float bias[MC_MAX_BIOMES];
    // BiomeDensityField.labTiles (sanitised by GetLabTileLayout). Flat path
    // only. tileCount 0 = off: the region noise is used, bit-identical.
    float tileCount;
    float tileSize;
    float tileBorder;
    float tileColumns;
    float tileBiome[MC_MAX_LAB_TILES]; // biome slot per tile, -1 = none
};

// Smooth indicator of lab tile k at (wx, wz): a product of smoothsteps
// tileBorder wide centred on its inner edges; an edge with no neighbouring
// tile extends to infinity. Mirrors BiomeDensityField.LabTileIndicator.
float MC_LabTileIndicator(uint k, float wx, float wz, BiomeSelectParams P)
{
    uint count = (uint)P.tileCount;
    uint cols = (uint)P.tileColumns;
    uint col = k % cols, row = k / cols;
    float ts = P.tileSize, h = 0.5 * P.tileBorder;
    float x0 = col * ts, x1 = x0 + ts, z0 = row * ts, z1 = z0 + ts;
    float ix = col == 0 ? 1.0 : MC_Smoothstep(x0 - h, x0 + h, wx);
    if (col + 1 < cols && k + 1 < count) ix *= 1.0 - MC_Smoothstep(x1 - h, x1 + h, wx);
    float iz = row == 0 ? 1.0 : MC_Smoothstep(z0 - h, z0 + h, wz);
    if (k + cols < count) iz *= 1.0 - MC_Smoothstep(z1 - h, z1 + h, wz);
    return ix * iz;
}

// Lab-tile weights: the tile indicators themselves, T_j summed per slot,
// floored at MC_LAB_TILE_FLOOR and normalised; relief is
// smoothstep(0, 1, T1 - T2) for the leader (0 elsewhere), or 1 everywhere
// when edgeBand is 0. Mirrors BiomeDensityField.LabTileWeights.
void MC_LabTileWeights(float wx, float wz, BiomeSelectParams P, out float w[MC_MAX_BIOMES], out float r[MC_MAX_BIOMES])
{
    int n = P.count;
    uint count = (uint)P.tileCount;
    [unroll] for (int z = 0; z < MC_MAX_BIOMES; z++) { w[z] = 0.0; r[z] = 0.0; }
    float ind[MC_MAX_LAB_TILES];
    [unroll] for (int t = 0; t < MC_MAX_LAB_TILES; t++) ind[t] = 0.0;
    [loop] for (uint k = 0; k < count; k++) ind[k] = MC_LabTileIndicator(k, wx, wz, P);
    float maxT = -3.402823e38, secondT = -3.402823e38;
    [loop] for (int j = 0; j < n; j++)
    {
        float T = 0.0;
        [loop] for (uint k2 = 0; k2 < count; k2++)
            if ((int)P.tileBiome[k2] == j) T += ind[k2];
        w[j] = T;
        if (T > maxT) { secondT = maxT; maxT = T; }
        else if (T > secondT) secondT = T;
    }
    float sum = 0.0;
    [loop] for (int i = 0; i < n; i++)
    {
        float T = w[i];
        float lead = T >= maxT ? T - secondT : T - maxT;
        r[i] = P.edgeBand > 0.0 ? MC_Smoothstep(0.0, 1.0, lead) : 1.0;
        w[i] = max(T, MC_LAB_TILE_FLOOR);
        sum += w[i];
    }
    [loop] for (int m = 0; m < n; m++) w[m] /= sum;
}

// Softmax over raw scores plus each biome's RELIEF factor: 1 where it leads
// the runner-up by edgeBand or more, 0 at and beyond the border (only the
// leader can be non-zero). Mirrors BiomeDensityField.FinishWeights.
void MC_BiomeFinishWeights(float raw[MC_MAX_BIOMES], BiomeSelectParams P, out float w[MC_MAX_BIOMES], out float r[MC_MAX_BIOMES])
{
    int n = P.count;
    // Fully initialise the out arrays up front: the loops below are bounded
    // by a runtime count, and FXC otherwise reports "potentially
    // uninitialized" all the way up the call chain.
    [unroll] for (int z = 0; z < MC_MAX_BIOMES; z++) { w[z] = 0.0; r[z] = 0.0; }
    float maxA = -3.402823e38, secondA = -3.402823e38;
    [loop] for (int i = 0; i < n; i++)
    {
        float a = raw[i];
        if (a > maxA) { secondA = maxA; maxA = a; }
        else if (a > secondA) secondA = a;
    }
    float sum = 0.0;
    [loop] for (int j = 0; j < n; j++)
    {
        float a = raw[j];
        float lead = a >= maxA ? a - secondA : a - maxA;
        r[j] = P.edgeBand > 0.0 ? MC_Smoothstep(0.0, P.edgeBand, lead) : 1.0;
        w[j] = exp(P.sharpness * (a - maxA));
        sum += w[j];
    }
    [loop] for (int k = 0; k < n; k++) w[k] /= sum;
}

// Flat worlds. Mirrors BiomeDensityField.ComputeWeights exactly (lab tiles
// included, see MC_LabTileWeights): per-biome
// two-octave fbm on (x, z) with per-index offsets, plus bias, softmax with
// the max subtracted first. The selection is deliberately NOT band-limited
// (see the C# comment): regionScale is kilometres and a fade would move the
// boundaries themselves with LOD.
void MC_BiomeWeightsFlatRelief(float wx, float wz, BiomeSelectParams P, out float w[MC_MAX_BIOMES], out float r[MC_MAX_BIOMES])
{
    uint s = (uint)(int)P.seed;
    int n = P.count;
    [branch] if (P.tileCount > 0.5)
    {
        MC_LabTileWeights(wx, wz, P, w, r);
    }
    else
    {
        float raw[MC_MAX_BIOMES];
        [unroll] for (int z = 0; z < MC_MAX_BIOMES; z++) raw[z] = -3.402823e38;
        [loop] for (int i = 0; i < n; i++)
            raw[i] = MC_Fbm(wx / P.regionScale + i * 13.7, wz / P.regionScale - i * 7.3,
                            2, s + (uint)(i * 191), 0.0) + P.bias[i];
        MC_BiomeFinishWeights(raw, P, w, r);
    }
}

void MC_BiomeWeightsFlat(float wx, float wz, BiomeSelectParams P, out float w[MC_MAX_BIOMES])
{
    float r[MC_MAX_BIOMES];
    MC_BiomeWeightsFlatRelief(wx, wz, P, w, r);
}

// Planets. `pos` is the point on the sphere: normalize(worldPos - center) *
// radius, NOT the raw offset -- every triplanar face and every consumer must
// select from the same point or the biome map differs between them. Mirrors
// BiomeDensityField.ComputeWeights3D. Lab tiles are never applied here.
void MC_BiomeWeightsSphereRelief(float3 pos, BiomeSelectParams P, out float w[MC_MAX_BIOMES], out float r[MC_MAX_BIOMES])
{
    uint s = (uint)(int)P.seed;
    int n = P.count;
    float3 q = pos / P.regionScale;
    float raw[MC_MAX_BIOMES];
    [unroll] for (int z = 0; z < MC_MAX_BIOMES; z++) raw[z] = -3.402823e38;
    [loop] for (int i = 0; i < n; i++)
        raw[i] = MC_Fbm3(q.x + i * 13.7, q.y - i * 7.3, q.z + i * 5.1, 2, s + (uint)(i * 191), 0.0) + P.bias[i];
    MC_BiomeFinishWeights(raw, P, w, r);
}

void MC_BiomeWeightsSphere(float3 pos, BiomeSelectParams P, out float w[MC_MAX_BIOMES])
{
    float r[MC_MAX_BIOMES];
    MC_BiomeWeightsSphereRelief(pos, P, w, r);
}

// The one entry point most callers want: weights at an absolute world
// position, in whichever mode the world is in.
void MC_BiomeWeights(float3 worldPos, BiomeSelectParams P, out float w[MC_MAX_BIOMES])
{
    if (P.isPlanet > 0.5)
    {
        float3 rel = worldPos - P.center;
        MC_BiomeWeightsSphere(normalize(rel) * P.radius, P, w);
    }
    else
    {
        MC_BiomeWeightsFlat(worldPos.x, worldPos.z, P, w);
    }
}

#endif
