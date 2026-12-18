#ifndef MC_CAVE_ROCK_TEXTURE_INCLUDED
#define MC_CAVE_ROCK_TEXTURE_INCLUDED

// Caves feedback 2026-12-18 C2: dripstones (and other instanced cave rock) take the terrain's CC0 layer
// textures instead of the smooth procedural rock colour - the same arrays the cave walls show, so they read as
// one material. Now a thin wrapper over the terrain track's shared include, Biomes/TerrainLayerSurface.hlsl
// (MC_LayerSurfaceFrame / MC_LayerSurfaceAt / MC_LayerSurfaceBlend2): callers pass a frame made at the fragment's
// top level and the geometric normal, and take back albedo and the detailed world normal.
//
// The biome's rock layer through the layer library: sharpened triplanar weights, near/far scales, near-scale
// anti-tiling, origin-relative UVs, macro variation, a whiteout normal blend (as SandTerrain).

#include "Biomes/TerrainLayerSurface.hlsl"

// Call at the top level of the fragment (takes the derivatives).
MC_TriFrame MC_CaveRockFrame(float3 positionWS, float3 n)
{
    return MC_LayerSurfaceFrame(positionWS, n);
}

// The terrain track's shared layer-surface path (Biomes/TerrainLayerSurface.hlsl, 2026-12-18 T1): the ROCK layer
// of the biome the mesh stands in (user: rocks and dripstones colour-match the cave around them), tinted like the
// terrain's rock, with the layer table's normal strength, anti-tiling and macro variation; a touch paler and
// creamier for flowstone.
void MC_CaveRockSurface(MC_TriFrame f, float3 positionWS, float3 nGeo, out half3 albedo, out float3 nDetail)
{
    MC_LayerSurface s = MC_LayerSurfaceBiomeRock(f, positionWS, nGeo, 1.0h);
    albedo = s.albedo * half3(1.03h, 1.01h, 0.97h);
    nDetail = s.normalWS;
}

#endif
