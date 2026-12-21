// The grass colour the field converges to far away, shared by Grass.shader (the blades' far flatten) and
// GrassLabGround.shader (the colour painted into the ground, Ghost of Tsushima's "grass colour in the far terrain"),
// so blades and ground meet on one colour where the blades thin out.
//
// Include after URP Core.hlsl and after the includer's UnityPerMaterial block, which must declare
//   half _TipYellow;  float _ColorTile;
// and the colour map property _GrassColorTex (2D, sRGB, grey 0.5 = x1). Needs GrassCommon.hlsl and SrgbColor.hlsl
// (included here). The far colour = the blade's mean (biome base -> tip at t = 0.6, with the dry-yellow tip) x the
// world colour map.
// TODO(sandterrain): call GrassFarColor in SandTerrain.shader under grass biomes (7 min compile; user schedules).
#ifndef MC_GRASS_FAR_COLOR_INCLUDED
#define MC_GRASS_FAR_COLOR_INCLUDED

#include "GrassCommon.hlsl"
#include "../SrgbColor.hlsl"

TEXTURE2D(_GrassColorTex); SAMPLER(sampler_GrassColorTex);
// The grass map the scatter reads (GrassSettings.grassMap), for the dryness of the far colour. Global: GrassLab
// publishes it with _GrassFarMapParams.x = 1 / metres per repeat. Linear, wrap repeat; G is dryness.
TEXTURE2D(_GrassFarMap); SAMPLER(sampler_GrassFarMap);
float4 _GrassFarMapParams;

// The colour map is a detail-style multiplier authored around sRGB grey 0.5 ("x 2" in sRGB): imported sRGB, so in a
// Linear project grey 0.5 samples as 0.214 and the double is Unity's unity_ColorSpaceDouble. The map is balanced so
// that its decoded mean x this double is 1 per channel (gen_grass_textures.py).
#ifdef UNITY_COLORSPACE_GAMMA
    #define GRASS_COLOR_DOUBLE 2.0
#else
    #define GRASS_COLOR_DOUBLE 4.59479380
#endif

// The blade's albedo at t before the texture terms (linear base/tip): base -> tip by t^0.8, then toward a dry yellow
// by _TipYellow x t^2.
half3 GrassBladeAlbedo(half3 base, half3 tipC, half t)
{
    half3 c = lerp(base, tipC, (half)pow(max((float)t, 0.0), 0.8));
    half3 dry = (half3)MC_SrgbToLinear(GRASS_DRY_TIP_SRGB);
    return lerp(c, dry, _TipYellow * t * t);
}

// The blade's mean colour (no root/tip or tint contrast): the albedo at t = 0.6. Linear base and tip, the tip
// already carrying the blade's dryness.
half3 GrassFarMeanAlbedo(half3 base, half3 tipC)
{
    return GrassBladeAlbedo(base, tipC, 0.6h);
}

// The world colour map as a multiplier (about 1 on average).
half3 GrassFarColourMul(float3 posWS)
{
    return (half3)SAMPLE_TEXTURE2D(_GrassColorTex, sampler_GrassColorTex, posWS.xz / _ColorTile).rgb
         * (half)GRASS_COLOR_DOUBLE;
}

// What the blades' far flatten converges to: their mean (dryness included per blade) x the colour map.
half3 GrassFarFlattenTarget(float3 posWS, half3 meanAlbedo)
{
    return meanAlbedo * GrassFarColourMul(posWS);
}

// The far ground colour at a world position from the biome's sRGB base and tip: the tip is dried by the same map
// sample and formula as CSScatter (at the mean clump colourVar 0.5), then the blades' mean and the colour map.
// The same as the blades' far target, up to the per-blade clump variation that averages out.
half3 GrassFarColor(float3 posWS, float3 biomeBaseSrgb, float3 biomeTipSrgb)
{
    float dryness = SAMPLE_TEXTURE2D_LOD(_GrassFarMap, sampler_GrassFarMap, posWS.xz * _GrassFarMapParams.x, 0.0).g;
    float3 tip = GrassDryTipSrgb(biomeTipSrgb, dryness, 0.5);
    half3 mean = GrassFarMeanAlbedo((half3)MC_SrgbToLinear(biomeBaseSrgb), (half3)MC_SrgbToLinear(tip));
    return GrassFarFlattenTarget(posWS, mean);
}

#endif
