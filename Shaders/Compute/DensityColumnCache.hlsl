#ifndef MC_DENSITY_COLUMN_CACHE_INCLUDED
#define MC_DENSITY_COLUMN_CACHE_INCLUDED

#include "BiomeSelect.hlsl" // MC_MAX_BIOMES

// Column cache for TerrainDensity.compute (R2 of the 2026-12-16 terrain
// research report). Included ONLY by TerrainDensity.compute, which defines
// MC_COLUMN_CACHE 1 before including it; every other includer of the density
// headers (TerrainMesh.compute, the test probes) compiles the hooks out, so
// their preprocessed source is unchanged.
//
// What is cached: the 2D part of every HEIGHTFIELD leaf (Dune, Frost,
// Dolomite, Eroded -- density = height(x, z) - y), whose height is the same
// for every voxel of a grid line along the leaf's local up. A grid request
// gets "cells", one per such line:
//   flat world: one cell per (x, z) column; it also holds the biome weights
//     and relief factors, which are 2D there too;
//   planet:     each triplanar face projects onto two grid axes, so face 0
//     (local xz = rel.zy) has a cell per (z, y), face 1 (rel.xz) per (x, z),
//     face 2 (rel.xy) per (x, y). The sphere selection is 3D, so the weights
//     stay per voxel.
// Each cell stores the heights of the biomes its line needs plus a bit mask
// of which ones it holds (_ColumnMask). The density pass (CSMain) reads a
// height only when its bit is set and evaluates the leaf itself otherwise, so
// a mask that misses a biome costs time, never correctness. Volume leaves
// (Canyon, Alien, Grove), the cave carve and the crown re-evaluation stay
// per voxel and uncached.
//
// Bit-compatibility: the cache kernels compute the same world coordinates
// with the same expression (origin + index * step), call the same height and
// selection functions, and the density pass subtracts y exactly where
// EvaluateLeafDensity would. Same functions, same order.

#define MC_COLUMN_W 0            // flat: weights [MC_MAX_BIOMES]
#define MC_COLUMN_R 8            // flat: relief  [MC_MAX_BIOMES]
#define MC_COLUMN_H_FLAT 16      // flat: heights [MC_MAX_BIOMES]
#define MC_COLUMN_STRIDE_FLAT 24
#define MC_COLUMN_STRIDE_PLANET 8 // planet: heights only

RWStructuredBuffer<float> _ColumnCache;  // cells * stride
RWStructuredBuffer<uint> _ColumnMask;    // one per cell: bit i = height of biome i present
uint _ColumnCacheOn;                     // 0: CSMain ignores the cache (the uncached reference)

// Per-thread state CSMain sets before evaluating its voxel (MC_ColumnBegin)
// and EvaluateWorldDensity updates per triplanar face (MC_ColumnSelectFace).
static bool g_mcColOn = false;
static uint g_mcColBase = 0u;            // request's first cell
static uint3 g_mcColIdx = uint3(0u, 0u, 0u);
static uint3 g_mcColCount = uint3(1u, 1u, 1u);
static int g_mcCacheCell = -1;           // cell of the face being evaluated, -1 = none
static uint g_mcCacheMask = 0u;
static uint g_mcCacheH = 0u;             // float offset of that cell's heights

bool MC_IsHeightLeafType(int t)
{
    // MC_FIELDTYPE_DUNE 0, FROST 3, DOLOMITE 5, ERODED 6 (DensityBiomeBlend.hlsl)
    return t == 0 || t == 3 || t == 5 || t == 6;
}

// Cell of (x, y, z) for a triplanar face, relative to the request's first
// cell. face 3 = the flat world's (x, z) column. Must match CSColumns' decode.
uint MC_ColumnLocalCell(uint face, uint3 i, uint3 c)
{
    uint f0 = c.z * c.y, f1 = c.x * c.z;
    if (face == 0u) return i.y * c.z + i.z;                 // (z, y)
    if (face == 1u) return f0 + i.z * c.x + i.x;            // (x, z)
    if (face == 2u) return f0 + f1 + i.y * c.x + i.x;       // (x, y)
    return i.z * c.x + i.x;                                 // flat (x, z)
}

uint MC_ColumnCellCount(bool planet, uint3 c)
{
    return planet ? c.z * c.y + c.x * c.z + c.x * c.y : c.x * c.z;
}

void MC_ColumnBegin(uint cellOffset, uint3 idx, uint3 count)
{
    g_mcColOn = _ColumnCacheOn != 0u;
    g_mcColBase = cellOffset;
    g_mcColIdx = idx;
    g_mcColCount = count;
    g_mcCacheCell = -1;
    g_mcCacheMask = 0u;
}

// EvaluateWorldDensity's loop calls this before each face's blend. Only the
// grid point itself (it < 3) is cached; the crown re-evaluation (it >= 3) is
// at an arbitrary point.
void MC_ColumnSelectFace(uint it, uint face, bool planet)
{
    g_mcCacheCell = -1;
    g_mcCacheMask = 0u;
    if (!g_mcColOn || it >= 3u) return;
    uint cell = g_mcColBase + MC_ColumnLocalCell(planet ? face : 3u, g_mcColIdx, g_mcColCount);
    g_mcCacheCell = (int)cell;
    g_mcCacheMask = _ColumnMask[cell];
    g_mcCacheH = planet ? cell * MC_COLUMN_STRIDE_PLANET : cell * MC_COLUMN_STRIDE_FLAT + MC_COLUMN_H_FLAT;
}

// Flat world: the column's selection weights and relief, as CSColumns stored
// them. False when the cache is off for this evaluation.
bool MC_ColumnFlatWeights(inout float w[MC_MAX_BIOMES], inout float r[MC_MAX_BIOMES])
{
    if (!g_mcColOn) return false;
    uint b = (g_mcColBase + MC_ColumnLocalCell(3u, g_mcColIdx, g_mcColCount)) * MC_COLUMN_STRIDE_FLAT;
    [unroll] for (int i = 0; i < MC_MAX_BIOMES; i++)
    {
        w[i] = _ColumnCache[b + MC_COLUMN_W + i];
        r[i] = _ColumnCache[b + MC_COLUMN_R + i];
    }
    return true;
}

// Cached height of biome i for the current face, if the cell holds it.
bool MC_ColumnHeight(int i, out float h)
{
    h = 0.0;
    if (g_mcCacheCell < 0 || ((g_mcCacheMask >> (uint)i) & 1u) == 0u) return false;
    h = _ColumnCache[g_mcCacheH + (uint)i];
    return true;
}

#endif
