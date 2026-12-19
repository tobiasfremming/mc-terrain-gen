#ifndef MC_BIOME_DOLOMITE_INCLUDED
#define MC_BIOME_DOLOMITE_INCLUDED

#include "BiomeCommon.hlsl"
#include "TerrainLayers.hlsl"
#include "TerrainClimate.hlsl"
#include "BiomeMountain.hlsl" // MC_PickSnow, MC_ComposeZonesSnow
#include "TerrainLighting.hlsl"

// Dolomite biome: pale banded limestone on the walls, grey scree on the
// steep-but-not-vertical aprons, alpine meadow on flat ground. On the terrain
// layer arrays (material stack Task 6): limestone, scree and turf layers from
// the biome's layer set, height-blended; the bands tint the limestone.
//
//  - Bands: thin horizontal strata by localHeight, distorted by a slow fbm so
//    they undulate like real bedding planes, alternating between two pale
//    rock tones. Only on steep faces (they are the wall's signature).
//  - Scree: a mid-slope grey that takes over between the meadow and the wall
//    and gets pebbly detail from the rock texture.
//  - Meadow: colorFlat on flat ground, with a little value noise so it does
//    not read as a flat fill.
//  - Snow, moss: from the climate (TerrainClimate.hlsl covers, Task 9).

// Zones: 0 wall (rock layer, limestone), 1 scree (scree layer), 2 meadow
// (ground layer, turf); above the rock line the meadow becomes a plateau of
// scree and limestone (half each). Snow from the climate (Task 9).
// data0 = (wallMask, screeMask, snow, snowSlot); data1.x = upness.
MC_LayerPick PickDolomite(float3 n, float3 up, half steep, float localHeight, half screeStart, half screeEnd,
                          float rockLine, float rockLineBlend, float4 layerSet, MC_Climate clim, half ridge)
{
    MC_LayerPick p = MC_PickNone();
    half screeMask = (half)smoothstep(screeStart, screeEnd, steep) * (1.0h - (half)smoothstep(screeEnd, 1.0h, steep));
    half wallMask = (half)smoothstep(screeEnd, 1.0h, steep);
    half above = (half)smoothstep(rockLine, rockLine + max(rockLineBlend, 1.0), localHeight);
    half wWall = wallMask;
    half wScree = (1.0h - wallMask) * screeMask;
    half wMeadow = (1.0h - wallMask) * (1.0h - screeMask);
    wScree += wMeadow * above * 0.5h;
    wWall += wMeadow * above * 0.5h;
    wMeadow *= 1.0h - above;
    MC_PickTop2(p, wWall, wScree, wMeadow, layerSet);
    half upness = (half)saturate(dot(n, up));
    MC_PickSnow(p, MC_SnowCover(clim, upness, ridge, _TerrainClimate.w));
    p.data0.xy = float2(wallMask, screeMask);
    p.data1.x = upness;
    return p;
}

void ShadeDolomite(MC_TriFrame f, MC_LayerPick p, MC_LayerSample s1, MC_LayerSample s2,
                   float3 positionWS, float3 n, float3 up, float localHeight,
                   half3 meadowColor, half3 rockColor, half3 rockBandColor, half3 screeColor,
                   float bandSpacing, float bandDistortion, half bandContrast, float4 layerSet,
                   MC_Climate clim, half ridge, half ao,
                   half weight, inout half3 albedo, inout half3 tnX, inout half3 tnY, inout half3 tnZ,
                   inout MC_SurfaceProps surf)
{
    bool snowSlot = p.data0.w > 0.5;
    half upness = (half)p.data1.x;
    // --- bedding planes: two-tone strata with soft edges and a thin dark
    // parting line, relative to the base rock colour so the limestone texture
    // keeps its own brightness ---
    float2 slow = positionWS.xz * 0.004;
    float undulate = (FbmN(slow + float2(31.0, 17.0), 3) * 2.0 - 1.0) * bandDistortion;
    float bandCoord = (localHeight + undulate) / max(bandSpacing, 0.1);
    float bandPhase = frac(bandCoord);
    half tone = (half)smoothstep(0.15, 0.5, bandPhase) * (half)(1.0 - smoothstep(0.55, 0.95, bandPhase));
    half parting = 1.0h - (half)smoothstep(0.0, 0.06, min(bandPhase, 1.0 - bandPhase));
    half3 banded = lerp(rockColor, rockBandColor, tone * bandContrast);
    banded *= 1.0h - 0.25h * parting * bandContrast;
    half3 wallTint = banded / max(dot(rockColor, half3(0.299h, 0.587h, 0.114h)), 1e-3h);

    half fine = MC_DetailFade(f, 1.2);    // ~1 m mottles fade below a pixel
    // S6: meadows mottled at two large scales, so they never read as one flat fill
    half meadowMott = lerp(0.85h, 1.15h, (half)FbmN(positionWS.xz / 25.0, 2)) * lerp(0.9h, 1.1h, (half)FbmN(positionWS.xz / 120.0 + 7.7, 2));
    int zl2 = MC_ZoneLayer(p.z2, layerSet), l3 = MC_ZoneLayer(p.z3, layerSet);

    half3 c1 = 0, c2 = 0;
    [unroll] for (int k = 0; k < 2; k++)
    {
        int z = k == 0 ? p.z1 : p.z2;
        int layer = k == 0 ? p.layer1 : zl2;
        half3 c = (k == 0 ? s1.albedo : s2.albedo) * MC_LayerMacro(positionWS, layer);
        if (z == 0) c *= wallTint;
        else if (z == 1)
        {
            // distance shading T5: lerp(1, ., fine) is exactly 1 once faded, so the mottle is not computed then
            half mott = 1.0h;
            [branch] if (fine > 0.0h) mott = lerp(1.0h, lerp(0.85h, 1.15h, (half)VNoise(positionWS.xz * 0.9)), fine);
            c *= mott * lerp(half3(1, 1, 1), MC_HueTint(screeColor), 0.4h);
        }
        else c *= meadowMott * lerp(half3(1, 1, 1), MC_HueTint(meadowColor), 0.5h);
        if (k == 0) c1 = c; else c2 = c;
    }
    half3 c2tint = (half3)_TerrainLayerTint[zl2].rgb * (p.z2 == 0 ? rockColor : (p.z2 == 1 ? screeColor : meadowColor));
    half3 c3 = (half3)_TerrainLayerTint[l3].rgb * (p.z3 == 0 ? rockColor : (p.z3 == 1 ? screeColor : meadowColor));
    half3 snowCol = s2.albedo * MC_LayerMacro(positionWS, p.layer2);

    half3 col, nX, nY, nZ;
    half snowB, b1;
    MC_ComposeZonesSnow(p, s1, s2, c1, c2, c2tint, c3, snowCol, col, nX, nY, nZ, snowB, b1);
    col = MC_ApplyMossDust(col, clim, upness, ridge, ao, n, up, MC_LAYER_SOIL, true, true);

    albedo += col * weight;
    tnX += nX * weight;
    tnY += nY * weight;
    tnZ += nZ * weight;

    int lb = p.layer1, l2 = snowSlot ? p.layer1 : p.layer2;
    int ls = (int)_TerrainLayerMacro.w;
    MC_SurfaceAdd(surf, weight,
                  lerp((half)lerp(_TerrainLayerA[l2].y, _TerrainLayerA[lb].y, b1), (half)_TerrainLayerA[ls].y, snowB),
                  lerp((half)lerp(_TerrainLayerA[l2].z, _TerrainLayerA[lb].z, b1), (half)_TerrainLayerA[ls].z, snowB),
                  (half)lerp(_TerrainLayerB[l2].y, _TerrainLayerB[lb].y, b1) * (1.0h - snowB), snowB);
    MC_SurfaceGlint(surf, weight * snowB);
}

#endif
