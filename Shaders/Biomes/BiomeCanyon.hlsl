#ifndef MC_BIOME_CANYON_INCLUDED
#define MC_BIOME_CANYON_INCLUDED

#include "BiomeCommon.hlsl"
#include "TerrainLayers.hlsl"
#include "TerrainClimate.hlsl"
#include "TerrainLighting.hlsl"

// Canyon biome: warped sediment layers on rock walls, sandy floors/plateau
// tops. Weight comes from vertex color R (BiomeDensityField biome index 1).
// Sediment layering adapted from the user's MountainLayers shader.

TEXTURE2D(_RockTex);    SAMPLER(sampler_RockTex);
TEXTURE2D(_RockNormal); SAMPLER(sampler_RockNormal);

// _RockTex/_RockNormal stay declared for Rock.shader's own sampling; no terrain
// module samples them since the material stack (Task 6): rock comes from the
// terrain layer arrays (TerrainLayers.hlsl).

// Pick: the wall rock layer, only where the wall shows (steep > 0).
MC_LayerPick PickCanyon(half steep, float4 layerSet)
{
    MC_LayerPick p = MC_PickNone();
    p.layer1 = (int)layerSet.x;
    p.count = steep > 0.005h ? 1 : 0;
    return p;
}

void ShadeCanyon(MC_TriFrame f, MC_LayerPick pick, MC_LayerSample s1, float3 positionWS, half3 texAlb, half3 canyonFloorColor,
                 half3 layer1, half3 layer2, half3 layer3, half3 layer4,
                 float layerScale, float layerDistortion, float layerSharpness,
                 float layerNoiseScale, float subLayerScale, half subLayerIntensity,
                 half steep, float localHeight, MC_Climate clim, half ridge,
                 half weight, inout half3 albedo, inout half3 tnX, inout half3 tnY, inout half3 tnZ,
                 inout MC_SurfaceProps surf)
{
    half3 rockTex = pick.count > 0 ? s1.albedo : half3(0.55h, 0.55h, 0.55h);
    if (pick.count > 0)
    {
        tnX += half3(s1.tnX.xy * steep, s1.tnX.z) * weight;
        tnY += half3(s1.tnY.xy * steep, s1.tnY.z) * weight;
        tnZ += half3(s1.tnZ.xy * steep, s1.tnZ.z) * weight;
    }
    else
    {
        tnX += half3(0, 0, 1) * weight;
        tnY += half3(0, 0, 1) * weight;
        tnZ += half3(0, 0, 1) * weight;
    }

    // --- sediment layers (adapted from MountainLayers) ---
    // Uses localHeight (planet-aware "altitude") rather than raw positionWS.y
    // so sediment bands follow the local ground on a sphere instead of
    // cutting flat planes through it. On a flat world localHeight == positionWS.y
    // exactly (see SandTerrain.shader's Frag), so this is a no-op there.
    float height = localHeight;
    // distance shading T6: the noise band-limited by the pixel footprint where it would fade within ~2 m per
    // pixel -- xz noise by the xz footprint, the warped (height, z) domain by the 3D one (no plane's footprint
    // exceeds it). The large warp and the tectonic shift start fading only past 6 m per pixel: FbmN.
    float fxz = MC_NoiseFootprintXZ(f), f3 = MC_NoiseFootprint(f);
    float2 largeUV = positionWS.xz * 0.005;
    float lwx = FbmN(largeUV + float2(100, 200), 4) * 2.0 - 1.0;
    float lwy = FbmN(largeUV + float2(300, 400), 4) * 2.0 - 1.0;
    float2 warpedPos = float2(localHeight, positionWS.z) + float2(lwx, lwy) * layerDistortion * 20.0;
    float tectonic = FbmN(float2(localHeight, positionWS.x) * 0.02, 2) * layerDistortion * 15.0;
    height += tectonic;
    float distortion = FbmNBL(warpedPos * layerNoiseScale * 0.01, 3, f3, layerNoiseScale * 0.01) * 2.0 - 1.0;
    float dh = height + distortion * layerDistortion;

    float cycle = dh * layerScale * 0.1;
    float layerValue = frac(cycle);
    float layerIndex = floor(frac(cycle + 0.00001) * 4.0);
    float edgeNoise = FbmNBL(warpedPos * layerNoiseScale * 0.05, 2, f3, layerNoiseScale * 0.05) * 0.5;
    layerValue = saturate(layerValue + edgeNoise * 0.2);
    layerValue = pow(layerValue, layerSharpness);

    half3 rock;
    if (layerIndex < 1.0)      rock = lerp(layer1, layer2, (half)layerValue);
    else if (layerIndex < 2.0) rock = lerp(layer2, layer3, (half)layerValue);
    else if (layerIndex < 3.0) rock = lerp(layer3, layer4, (half)layerValue);
    else                       rock = lerp(layer4, layer1, (half)layerValue);

    // thin sub-layer striations
    if (subLayerScale > 0.0)
    {
        // distance shading T8: the stripe period is ~2 pi / (0.6 subLayerScale) m (the phase gradient's p90 on a
        // wall, fbm_bandlimit_model.py section 4); over footprint / period in [0.25, 1] the lines turn into their
        // coverage, 0.436 = the share of a period with sin >= 0.2, and past 1 they are not computed. Up close
        // (tc 0) exactly the lines.
        float period = 6.2831853 / (0.6 * subLayerScale);
        half tc = _MC_DistShadeOff.y > 0.5 ? 0.0h : (half)smoothstep(0.25, 1.0, MC_Footprint(f) / period);
        half lines = 0.0h;
        [branch] if (tc < 1.0h)
        {
            float2 subUV = positionWS.xz * subLayerScale * 0.01;
            float sub = subLayerScale * 0.01;
            subUV += float2(FbmNBL(subUV * 0.5 + float2(700, 800), 2, fxz, sub * 0.5),
                            FbmNBL(subUV * 0.5 + float2(900, 1000), 2, fxz, sub * 0.5)) * 0.5;
            float sp = FbmNBL(subUV, 4, fxz, sub);
            sp = sin(sp * 20.0 + dh * subLayerScale * 0.5) * 0.5 + 0.5;
            lines = (half)step(0.6, sp);
        }
        rock = lerp(rock, rock * 0.7h, lerp(lines, 0.436h, tc) * subLayerIntensity);
    }

    // sediment colors modulated by the rock texture on walls; sandy floors &
    // plateau tops keep the sand texture
    rock *= rockTex * 1.7h * MC_LayerMacro(positionWS, pick.layer1); // rock tex mean ~0.55 -> renormalize
    half3 canyonAlb = lerp(canyonFloorColor * texAlb, rock, steep);
    // dust in the erosion creases of dry country (Task 9)
    canyonAlb = lerp(canyonAlb, MC_DUST_COLOR * (half3)_TerrainLayerTint[MC_LAYER_SOIL].rgb, 0.6h * MC_DustCover(clim, ridge));
    albedo += canyonAlb * weight;
    int l = pick.layer1;
    MC_SurfaceAdd(surf, weight, (half)lerp(0.9, _TerrainLayerA[l].y, steep), (half)lerp(0.05, _TerrainLayerA[l].z, steep),
                  (half)lerp(1.0, _TerrainLayerB[l].y, steep), 0.0h);
}

#endif
