#ifndef MC_TERRAIN_LAYER_SURFACE_INCLUDED
#define MC_TERRAIN_LAYER_SURFACE_INCLUDED

#include "TerrainLayers.hlsl"

// The terrain layer textures on ANY mesh (user feedback 2026-12-18 T1: all cave
// surfaces -- dripstones, cave blocks, rocks -- take the CC0 layer textures the
// terrain uses). The same arrays, the same triplanar (sharpened weights, near/
// far scale, near-scale anti-tiling), origin-relative UVs and macro variation
// as SandTerrain's layered styles, plus a whiteout normal blend onto the mesh's
// own normal, and the layer's roughness/specular from the layer table. Needs
// the material stack globals (TerrainMaterialStack.Publish, done by the chunk
// manager) and URP Core.hlsl first.
//
// Usage, in a fragment shader:
//     #include ".../Shaders/Biomes/TerrainLayerSurface.hlsl"
//     MC_TriFrame f = MC_LayerSurfaceFrame(positionWS, nGeo);          // TOP LEVEL (derivatives)
//     ...
//     MC_LayerSurface s = MC_LayerSurfaceAt(f, positionWS, nGeo, MC_LAYER_LIMESTONE, 1.0h);
//     albedo = s.albedo; normalWS = s.normalWS; roughness = s.roughness; ...
// Layer ids: MC_LAYER_GRANITE, _LIMESTONE, _SANDSTONE, _SCREE, _TURF, _SNOW, _SOIL
// (TerrainLayers.hlsl; = TerrainLayerId). MC_LayerSurfaceBlend2 height-blends two.
// MC_LayerSurfaceBiomeRock: the rock layer of the biome(s) at the position, so a
// mesh matches the terrain (cave walls) around it.
// Shaders/CaveRockTexture.hlsl (dripstones, cave rock) is built on this.

struct MC_LayerSurface
{
    half3 albedo;      // tinted, macro-varied
    float3 normalWS;   // the layer's detail normal on the mesh normal (whiteout blend)
    half roughness;    // TerrainLayerTable row
    half specular;     // TerrainLayerTable row (0 = no lobe)
    half height;       // 0..1, for height blends
};

// Call at the top level of the fragment (it takes the derivatives).
MC_TriFrame MC_LayerSurfaceFrame(float3 positionWS, float3 nGeo)
{
    return MC_MakeTriFrame(positionWS - _TerrainUVOrigin.xyz, nGeo, length(_WorldSpaceCameraPos - positionWS));
}

// Triplanar tangent normals onto the geometric normal: the whiteout blend
// SandTerrain uses, weighted by the frame's sharpened weights.
float3 MC_LayerWorldNormal(MC_TriFrame f, half3 tX, half3 tY, half3 tZ, float3 nGeo)
{
    half3 nX = half3(tX.xy + (half2)nGeo.zy, abs(tX.z) * (half)nGeo.x);
    half3 nY = half3(tY.xy + (half2)nGeo.xz, abs(tY.z) * (half)nGeo.y);
    half3 nZ = half3(tZ.xy + (half2)nGeo.xy, abs(tZ.z) * (half)nGeo.z);
    float3 w = f.wSharp;
    return normalize(nX.zyx * w.x + nY.xzy * w.y + nZ.xyz * w.z);
}

MC_LayerSurface MC_LayerSurfaceAt(MC_TriFrame f, float3 positionWS, float3 nGeo, int layer, half normalStrength)
{
    layer = clamp(layer, 0, max((int)_TerrainLayerMacro.z - 1, 0));
    MC_LayerSample smp = MC_SampleLayer(f, layer, normalStrength * (half)_TerrainLayerA[layer].w);
    MC_LayerSurface s;
    s.albedo = smp.albedo * MC_LayerMacro(positionWS, layer);
    s.normalWS = MC_LayerWorldNormal(f, smp.tnX, smp.tnY, smp.tnZ, nGeo);
    s.roughness = (half)_TerrainLayerA[layer].y;
    s.specular = (half)_TerrainLayerA[layer].z;
    s.height = smp.height;
    return s;
}

// Two layers, b's mask weight wB in 0..1, height-blended (MC_HeightBlend2).
// Two samples in a [loop]: one inlined MC_SampleLayer.
MC_LayerSurface MC_LayerSurfaceBlend2(MC_TriFrame f, float3 positionWS, float3 nGeo, int layerA, int layerB, half wB, half normalStrength)
{
    MC_LayerSurface s0 = (MC_LayerSurface)0, s1 = (MC_LayerSurface)0;
    int count = wB > 0.002h && wB < 0.998h ? 2 : 1;
    int first = wB >= 0.998h ? layerB : layerA;
    [loop] for (int k = 0; k < count; k++)
    {
        MC_LayerSurface s = MC_LayerSurfaceAt(f, positionWS, nGeo, k == 0 ? first : layerB, normalStrength);
        if (k == 0) s0 = s; else s1 = s;
    }
    if (count == 1) return s0;
    int la = clamp(layerA, 0, max((int)_TerrainLayerMacro.z - 1, 0)), lb = clamp(layerB, 0, max((int)_TerrainLayerMacro.z - 1, 0));
    half b0 = MC_HeightBlend2(s0.height, 1.0h - wB, s1.height, wB, (half)(0.5 * (_TerrainLayerB[la].x + _TerrainLayerB[lb].x)));
    MC_LayerSurface o;
    o.albedo = lerp(s1.albedo, s0.albedo, b0);
    o.normalWS = normalize(lerp(s1.normalWS, s0.normalWS, b0));
    o.roughness = lerp(s1.roughness, s0.roughness, b0);
    o.specular = lerp(s1.specular, s0.specular, b0);
    o.height = lerp(s1.height, s0.height, b0);
    return o;
}

// The rock of whatever biome the mesh stands in (user 2026-12-18: cave rocks
// and dripstones must colour-match the cave around them): the biome selection
// the terrain shades with (MC_BiomeShadeWeights, from world position), the two
// strongest biomes' ROCK layers (_BiomeShadeLayers[b].x) height-blended by
// their weights, tinted by their steep (rock) colour's chroma like the
// terrain's layered styles. Inside one biome it is that biome's rock layer.
MC_LayerSurface MC_LayerSurfaceBiomeRock(MC_TriFrame f, float3 positionWS, float3 nGeo, half normalStrength)
{
    float bw[MC_MAX_BIOMES];
    int count;
    MC_BiomeShadeWeights(positionWS, bw, count);
    int b1 = 0, b2 = 0;
    float w1 = -1.0, w2 = -1.0;
    [loop] for (int b = 0; b < count; b++)
    {
        if (bw[b] > w1) { b2 = b1; w2 = w1; b1 = b; w1 = bw[b]; }
        else if (bw[b] > w2) { b2 = b; w2 = bw[b]; }
    }
    w2 = max(w2, 0.0);
    int lA = (int)_BiomeShadeLayers[b1].x, lB = (int)_BiomeShadeLayers[b2].x;
    half wB = (half)(w2 / max(w1 + w2, 1e-4));
    half3 tint = lerp(MC_HueTint((half3)_BiomeShadeSteep[b1].rgb), MC_HueTint((half3)_BiomeShadeSteep[b2].rgb), wB);
    // No biome table published (a lab or test scene without a world): limestone, untinted.
    bool none = count <= 0;
    lA = none ? MC_LAYER_LIMESTONE : lA;
    lB = none ? MC_LAYER_LIMESTONE : lB;
    tint = none ? half3(1, 1, 1) : tint;
    MC_LayerSurface s = MC_LayerSurfaceBlend2(f, positionWS, nGeo, lA, lB, lA == lB ? 0.0h : wB, normalStrength);
    s.albedo *= lerp(half3(1, 1, 1), tint, 0.35h);
    return s;
}

#endif
