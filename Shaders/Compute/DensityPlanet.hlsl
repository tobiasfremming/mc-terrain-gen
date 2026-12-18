#ifndef MC_DENSITY_PLANET_INCLUDED
#define MC_DENSITY_PLANET_INCLUDED

#include "DensityBiomeBlend.hlsl"
#include "DensityCaves.hlsl"

struct PlanetParams
{
    float isPlanet;   // 0/1 -- a DISPATCH-TIME switch (see EvaluateWorldDensity), not a per-thread branch. On a planet the column cache (DensityColumnCache.hlsl) caches per triplanar FACE line, not per world column: each face's local (x, z) depends on two grid indices only.
    float3 center;
    float radius;
};

StructuredBuffer<PlanetParams> _PlanetBuf; // [1] -- see DensityBiomeBlend.hlsl's _BiomeBlendBuf comment

// Port of PlanetField.Sample's triplanar blend -- the same technique
// SandTerrain.shader uses for texturing. For a world point, evaluate the
// wrapped (flat-convention) biome blend at up to 3 permuted "local"
// positions -- one per world axis treated as local up -- weighted by how
// aligned the point's radial direction is with each axis. Continuous
// weights (no discrete face-switch) keep this crack-free across chunk/LOD
// boundaries; see PlanetField.cs's header comment for the full rationale.
//
// Biome SELECTION is computed once per point from `rel`
// (MC_ComputeBiomeWeightsRelief3D, sphere-coherent) and reused for all 3
// faces, rather than each face recomputing its own 2D-projected weights --
// see BiomeDensityField.ComputeWeights3D's comment for why per-face weights
// would visibly mismatch at the triplanar transition bands. Only each
// biome's own terrain SHAPE still varies per face.
//
// The flat world (BiomeDensityField.Sample) runs through the same loop as a
// single face of weight 1 at the point itself.

#if MC_RIDGE_SIGNAL
static float g_mcWorldRidge = 0.0;   // the grid point's ridge (crown evaluations excluded)
#endif

// Top-level entry point: the ONE function the compute kernel calls per
// sample. The uncarved base (planet wrap or flat biome blend), then the cave
// carve (DensityCaves.hlsl), a world-level post-step as in PlanetField.Sample
// / BiomeDensityField.Sample.
//
// COMPILE TIME is what shapes this function. Every call inlines the whole
// leaf tree (every biome type's full evaluation) through
// EvaluateBiomeBlendWithRelief, and TerrainMesh.compute calls this from
// several kernels; FXC time grows with every inlined copy (CSTransition once
// timed out). So there is exactly ONE call of the blend here, in ONE [loop]:
//   - iterations 0..2: the three triplanar faces at worldPos (flat: face 0
//     only, weight 1);
//   - iterations 3..5: the same at the cliff-mouth crown point, only when
//     MC_CavePrepare says a mouth can reach (the crown gate needs the uncarved
//     density there).
// Planet and flat used to be two separate inlined blends, and a second base
// evaluation for the crown would have been a third; a loop around a nested
// base call also compiled ~25% slower than this flat loop. Same accumulation
// order as PlanetField.Sample (x, y, z), so the base is unchanged.
float EvaluateWorldDensity(float3 worldPos, float fw)
{
    MCCavePre cave = MC_CavePrepare(worldPos, fw);

    bool planet = _PlanetBuf[0].isPlanet > 0.5;
    float3 center = _PlanetBuf[0].center;
    float radius = _PlanetBuf[0].radius;
    int n = (int)_BiomeBlendBuf[0].biomeCount;
    const float eps = 0.0005;

    float bw[MC_MAX_BIOMES];
    float br[MC_MAX_BIOMES]; // relief factors (border fade), see BiomeDensityField.ComputeWeights
    [unroll] for (int b = 0; b < MC_MAX_BIOMES; b++) { bw[b] = 0.0; br[b] = 0.0; }

    float d = 0.0, crown = 0.0, roofScale = 1.0;
    float acc = 0.0, rs = 1.0, fixedVal = 0.0, localHeight = 0.0;
    bool fixedPoint = false; // resolved without the blend (planet centre, empty flat world)
    float3 rel = worldPos, w = float3(1.0, 0.0, 0.0);
    uint iters = cave.needCrown ? 6u : 3u;
#if MC_RIDGE_SIGNAL
    float ridgeAcc = 0.0;
    g_mcWorldRidge = 0.0;
#endif

    // fw passes straight through: the triplanar permutation is a rigid
    // relabelling of axes, so the sample spacing survives it unchanged.
    [loop]
    for (uint it = 0u; it < iters; it++)
    {
        uint face = it % 3u;
        if (face == 0u)
        {
            float3 at = it == 0u ? worldPos : cave.crownPos;
            acc = 0.0;
            rs = 1.0;
            fixedPoint = false;
            if (planet)
            {
                rel = at - center;
                float dist = length(rel);
                if (dist < 1e-5)
                {
                    fixedPoint = true; // exact center: degenerate, arbitrary but harmless
                    fixedVal = radius;
                }
                else
                {
                    localHeight = dist - radius;
                    float3 aw = abs(rel);
                    float sum = aw.x + aw.y + aw.z;
                    w = sum > 1e-6 ? aw / sum : float3(1.0, 0.0, 0.0);
                    // normalize(rel)*radius, NOT rel -- biome selection must be a
                    // function of WHERE ON THE SPHERE you are, not how high above it.
                    // See PlanetField.Sample's comment for why feeding `rel` directly
                    // stacks one biome on top of another in the same column at
                    // blendSharpness ~200.
                    MC_ComputeBiomeWeightsRelief3D(normalize(rel) * radius, bw, br, n);
                    rs = MC_CaveRoofScale(bw, n);
                }
            }
            else
            {
                rel = at;
                if (n <= 0)
                {
                    fixedPoint = true;
                    fixedVal = -at.y;
                }
                else
                {
#if MC_COLUMN_CACHE
                    // the grid point's column weights from the column cache
                    if (!(it == 0u && MC_ColumnFlatWeights(bw, br)))
#endif
                    MC_ComputeBiomeWeightsRelief(at.x, at.z, bw, br, n);
                    rs = MC_CaveRoofScale(bw, n);
                }
            }
        }

        if (!fixedPoint)
        {
            float wf = planet ? (face == 0u ? w.x : (face == 1u ? w.y : w.z)) : (face == 0u ? 1.0 : 0.0);
            if (wf > eps)
            {
                float3 lp = !planet ? rel
                          : (face == 0u ? float3(rel.z, localHeight, rel.y)
                          : (face == 1u ? float3(rel.x, localHeight, rel.z)
                                        : float3(rel.x, localHeight, rel.y)));
#if MC_COLUMN_CACHE
                MC_ColumnSelectFace(it, face, planet);
#endif
                float v = EvaluateBiomeBlendWithRelief(lp, bw, br, n, fw);
                acc = planet ? acc + wf * v : v;
#if MC_RIDGE_SIGNAL
                if (it < 3u) ridgeAcc = planet ? ridgeAcc + wf * g_mcBlendRidge : g_mcBlendRidge;
#endif
            }
        }

        if (face == 2u)
        {
            float v = fixedPoint ? fixedVal : acc;
            if (it == 2u) { d = v; roofScale = rs; }
#if MC_RIDGE_SIGNAL
            if (it == 2u) g_mcWorldRidge = fixedPoint ? 0.0 : ridgeAcc;
#endif
            else crown = v;
        }
    }
    g_MCCaveDepth = d / max(roofScale, 1e-6);   // Task 7A: CaveLight side values
    g_MCCaveTwilight = cave.twilight;
    return MC_CaveCarve(d, roofScale, crown, cave);
}

#if MC_RIDGE_SIGNAL
// EvaluateWorldDensity plus the erosion ridge signal at the same point, from
// the SAME evaluation (no second leaf instantiation in the kernel).
float EvaluateWorldDensityR(float3 worldPos, float fw, out float ridge)
{
    float d = EvaluateWorldDensity(worldPos, fw);
    ridge = g_mcWorldRidge;
    return d;
}
#endif

#endif
