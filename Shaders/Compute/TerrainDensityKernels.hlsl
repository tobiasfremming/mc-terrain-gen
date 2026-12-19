// The kernels of TerrainDensity.compute (its header has the architecture), in an include so a test-only
// build (Tests/EditMode/Shaders/CaveSkyVProbe.compute, MC_TEST_SKY_V) compiles the same code with another output.
#ifndef MC_TERRAIN_DENSITY_KERNELS
#define MC_TERRAIN_DENSITY_KERNELS
#define MC_COLUMN_CACHE 1
#include "DensityColumnCache.hlsl"
#include "DensityPlanet.hlsl"

struct GridRequest
{
    float3 origin;
    float step;
    uint countX, countY, countZ;
    uint outputOffset; // where this request's samples start in _Output
    uint voxelOffset;  // prefix sum of countX*countY*countZ across earlier requests in this dispatch (== outputOffset in practice; kept separate in case output ever needs padding)
    uint cellOffset;   // first column-cache cell of this request (prefix sum of cellCount)
    uint cellCount;    // MC_ColumnCellCount: (x, z) columns flat, three face planes on a planet
};

StructuredBuffer<GridRequest> _Requests;
uint _RequestCount;
uint _TotalVoxels;
// Dispatch's group count is capped at 65535 PER AXIS -- a big batch (e.g. a
// full "Generate All Chunks" regen) can easily need far more than 65535
// thread groups at 64 threads/group, so the C# side spreads the dispatch
// across X and Y instead of using X alone, and passes how many groups wide
// the X axis is so this kernel can flatten (groupID.x, groupID.y) back into
// one linear group index. Do not dispatch with 1 in Y and assume id.x alone
// is the global thread index -- that's exactly what overflowed before this.
uint _GroupsX;
uint _TotalCells; // CSColumns / CSClearMask
RWStructuredBuffer<float> _Output;

uint _RequestLookupLinear; // 1: the old per-voxel linear scan (test reference)

// Largest i with start(i) <= key (start = voxelOffset or cellOffset). A zero-size
// request shares its offset with the next one, so it is never chosen.
uint MC_FindRequest(uint key, bool cells)
{
    uint lo = 0u, hi = _RequestCount - 1u;
    [loop] while (lo < hi)
    {
        uint mid = (lo + hi + 1u) >> 1;
        uint s = cells ? _Requests[mid].cellOffset : _Requests[mid].voxelOffset;
        if (s <= key) lo = mid; else hi = mid - 1u;
    }
    return lo;
}

uint MC_RequestOfVoxel(uint globalIdx)
{
    uint reqIdx = 0;   // one return: fxc warned "potentially uninitialized" on the early-return form
    [branch] if (_RequestLookupLinear == 0u) reqIdx = MC_FindRequest(globalIdx, false);
    else
    {
        for (uint i = 0; i < _RequestCount; i++)
        {
            GridRequest r = _Requests[i];
            uint voxelCount = r.countX * r.countY * r.countZ;
            if (globalIdx >= r.voxelOffset && globalIdx < r.voxelOffset + voxelCount)
            {
                reqIdx = i;
                break;
            }
        }
    }
    return reqIdx;
}

[numthreads(64, 1, 1)]
void CSMain(uint3 groupId : SV_GroupID, uint3 groupThreadId : SV_GroupThreadID)
{
    uint flatGroup = groupId.x + groupId.y * _GroupsX;
    uint globalIdx = flatGroup * 64u + groupThreadId.x;
    if (globalIdx >= _TotalVoxels) return;

    uint reqIdx = MC_RequestOfVoxel(globalIdx);
    GridRequest req = _Requests[reqIdx];
    uint localIdx = globalIdx - req.voxelOffset;

    // Matches ChunkMesher's own indexing convention exactly:
    // (z*countY + y)*countX + x, i.e. x fastest-varying. Do not change this
    // without also changing ChunkMesher's Idx()/FaceSample() -- the C#
    // readback copies request slices straight into job.samples/faceSamples
    // assuming this layout already matches.
    uint x = localIdx % req.countX;
    uint y = (localIdx / req.countX) % req.countY;
    uint z = localIdx / (req.countX * req.countY);

    // req.step doubles as the LOD band-limiting filter width -- it IS this
    // request's sample spacing. The CPU path passes the same value at the
    // same points (DensityField.SampleGrid), which is what keeps GPU-filled
    // and CPU-filled chunks bit-comparable.
    float3 worldPos = req.origin + float3(x, y, z) * req.step;
    MC_ColumnBegin(req.cellOffset, uint3(x, y, z), uint3(req.countX, req.countY, req.countZ));
    float dens = EvaluateWorldDensity(worldPos, req.step);
#if MC_TEST_SKY_V
    // test build only (Tests/EditMode/Shaders/CaveSkyVProbe.compute): the mesher's sky visibility V (CaveLight)
    _Output[req.outputOffset + localIdx] = MC_CaveSkyVisibility(g_MCCaveDepth, g_MCCaveTwilight);
#else
    _Output[req.outputOffset + localIdx] = dens;
#endif
}

// ---------------------------------------------------------------- columns --

// The request owning cell `c` (as MC_RequestOfVoxel does for voxels).
uint MC_RequestOfCell(uint c)
{
    uint reqIdx = 0;   // one return (see MC_RequestOfVoxel)
    [branch] if (_RequestLookupLinear == 0u) reqIdx = MC_FindRequest(c, true);
    else
    {
        for (uint i = 0; i < _RequestCount; i++)
        {
            GridRequest r = _Requests[i];
            if (c >= r.cellOffset && c < r.cellOffset + r.cellCount)
            {
                reqIdx = i;
                break;
            }
        }
    }
    return reqIdx;
}

// The 2D height of a heightfield leaf at local (x, z): exactly what
// EvaluateLeafDensity adds before subtracting y. One call per leaf type, so
// this kernel holds one copy of each heightfield's code and none of the
// volume leaves'.
float MC_LeafHeight(int fieldType, float x, float z, LeafParams p, float fw)
{
    float h = 0.0;
    [branch]
    if (fieldType == MC_FIELDTYPE_DUNE)
        h = EvaluateDuneHeight(x, z, p.dune, fw);
    else if (fieldType == MC_FIELDTYPE_FROST)
        h = EvaluateFrostHeight(x, z, p.frost, fw);
    else if (fieldType == MC_FIELDTYPE_DOLOMITE)
        h = EvaluateDolomiteHeight(x, z, p.dolomite, fw);
    else if (fieldType == MC_FIELDTYPE_ERODED)
        h = EvaluateErodedHeight(x, z, p.eroded, fw);
    return h;
}

// One thread per cache cell. Flat: the column's selection weights and
// relief, and the height of every heightfield biome the blend will evaluate
// there (weight >= 0.004 and relief > 0, EvaluateBiomeBlendWithRelief's own
// test). Planet: the heights CSColumnMask asked for, at the face's local
// (x, z).
[numthreads(64, 1, 1)]
void CSColumns(uint3 groupId : SV_GroupID, uint3 groupThreadId : SV_GroupThreadID)
{
    uint c = (groupId.x + groupId.y * _GroupsX) * 64u + groupThreadId.x;
    if (c >= _TotalCells) return;
    GridRequest req = _Requests[MC_RequestOfCell(c)];
    uint local = c - req.cellOffset;
    bool planet = _PlanetBuf[0].isPlanet > 0.5;
    int n = (int)_BiomeBlendBuf[0].biomeCount;
    uint cx = req.countX, cy = req.countY, cz = req.countZ;

    if (!planet)
    {
        uint x = local % cx, z = local / cx;
        // the same expression CSMain uses; precise, because CSMain's copy is
        // (the cave carve's precise variables reach it): mul + add, never mad
        precise float3 worldPos = req.origin + float3(x, 0u, z) * req.step;
        float w[MC_MAX_BIOMES];
        float r[MC_MAX_BIOMES];
        [unroll] for (int b = 0; b < MC_MAX_BIOMES; b++) { w[b] = 0.0; r[b] = 0.0; }
        if (n > 0) MC_ComputeBiomeWeightsRelief(worldPos.x, worldPos.z, w, r, n);
        uint base = c * MC_COLUMN_STRIDE_FLAT;
        [unroll] for (int k = 0; k < MC_MAX_BIOMES; k++)
        {
            _ColumnCache[base + MC_COLUMN_W + k] = w[k];
            _ColumnCache[base + MC_COLUMN_R + k] = r[k];
        }
        uint mask = 0u;
        [loop] for (int i = 0; i < n; i++)
        {
            if (w[i] < 0.004 || !(r[i] > 0.0)) continue;
            int t = _BiomeFieldType[i];
            if (!MC_IsHeightLeafType(t)) continue;
            // precise: MC_CachedLeafDensity evaluates the uncached leaf precise too
            precise float h = MC_LeafHeight(t, worldPos.x, worldPos.z, _LeafParams[i], req.step);
            _ColumnCache[base + MC_COLUMN_H_FLAT + i] = h;
            mask |= 1u << (uint)i;
        }
        _ColumnMask[c] = mask;
        return;
    }

    // planet: which face plane, and the grid indices that address it
    uint f0 = cz * cy, f1 = cx * cz;
    uint face, x = 0u, y = 0u, z = 0u;
    if (local < f0) { face = 0u; z = local % cz; y = local / cz; }
    else if (local < f0 + f1) { face = 1u; uint l = local - f0; x = l % cx; z = l / cx; }
    else { face = 2u; uint l = local - f0 - f1; x = l % cx; y = l / cx; }

    uint todo = _ColumnMask[c];
    if (todo == 0u) return;
    precise float3 worldPos = req.origin + float3(x, y, z) * req.step; // see the flat branch
    precise float3 rel = worldPos - _PlanetBuf[0].center;
    // the face's local (x, z), as EvaluateWorldDensity builds lp
    float lx = face == 2u ? rel.x : (face == 0u ? rel.z : rel.x);
    float lz = face == 0u ? rel.y : (face == 1u ? rel.z : rel.y);
    uint base = c * MC_COLUMN_STRIDE_PLANET;
    [loop] for (int i = 0; i < n; i++)
    {
        if (((todo >> (uint)i) & 1u) == 0u) continue;
        precise float h = MC_LeafHeight(_BiomeFieldType[i], lx, lz, _LeafParams[i], req.step);
        _ColumnCache[base + i] = h;
    }
}

// Planet only, one thread per voxel: the biomes this voxel's blend will ask
// a heightfield height of, OR-ed into the cell of every triplanar face it
// evaluates (face weight > eps). Mirrors EvaluateWorldDensity's planet branch.
[numthreads(64, 1, 1)]
void CSColumnMask(uint3 groupId : SV_GroupID, uint3 groupThreadId : SV_GroupThreadID)
{
    uint globalIdx = (groupId.x + groupId.y * _GroupsX) * 64u + groupThreadId.x;
    if (globalIdx >= _TotalVoxels) return;
    uint reqIdx = MC_RequestOfVoxel(globalIdx);
    GridRequest req = _Requests[reqIdx];
    uint localIdx = globalIdx - req.voxelOffset;
    uint x = localIdx % req.countX;
    uint y = (localIdx / req.countX) % req.countY;
    uint z = localIdx / (req.countX * req.countY);

    int n = (int)_BiomeBlendBuf[0].biomeCount;
    if (n <= 0) return;
    float3 worldPos = req.origin + float3(x, y, z) * req.step;
    float3 rel = worldPos - _PlanetBuf[0].center;
    float dist = length(rel);
    if (dist < 1e-5) return;
    float3 aw = abs(rel);
    float sum = aw.x + aw.y + aw.z;
    float3 w = sum > 1e-6 ? aw / sum : float3(1.0, 0.0, 0.0);
    float bw[MC_MAX_BIOMES];
    float br[MC_MAX_BIOMES];
    MC_ComputeBiomeWeightsRelief3D(normalize(rel) * _PlanetBuf[0].radius, bw, br, n);
    uint bits = 0u;
    [loop] for (int i = 0; i < n; i++)
        if (bw[i] >= 0.004 && br[i] > 0.0 && MC_IsHeightLeafType(_BiomeFieldType[i])) bits |= 1u << (uint)i;
    if (bits == 0u) return;
    uint3 idx = uint3(x, y, z), cnt = uint3(req.countX, req.countY, req.countZ);
    const float eps = 0.0005; // EvaluateWorldDensity's face-weight threshold
    if (w.x > eps) InterlockedOr(_ColumnMask[req.cellOffset + MC_ColumnLocalCell(0u, idx, cnt)], bits);
    if (w.y > eps) InterlockedOr(_ColumnMask[req.cellOffset + MC_ColumnLocalCell(1u, idx, cnt)], bits);
    if (w.z > eps) InterlockedOr(_ColumnMask[req.cellOffset + MC_ColumnLocalCell(2u, idx, cnt)], bits);
}

[numthreads(64, 1, 1)]
void CSClearMask(uint3 groupId : SV_GroupID, uint3 groupThreadId : SV_GroupThreadID)
{
    uint c = (groupId.x + groupId.y * _GroupsX) * 64u + groupThreadId.x;
    if (c < _TotalCells) _ColumnMask[c] = 0u;
}

#endif
