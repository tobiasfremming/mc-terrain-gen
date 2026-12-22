// The light scattered inside a water body, shared by Water.shader (its scatter term and the surface seen from
// below) and WaterUnderwater.shader (the fog). Needs URP Lighting.hlsl first.
//
// Both sides MUST use this one function with the same scatter colour (WaterPreset.scatterColor, passed as a raw
// vector by WaterSystem to both: _ScatterColor and _UnderwaterScatter) and the same SH (both draws use
// LightProbeUsage.Off: the scene's ambient probe). Then the colour the underwater fog converges to at infinity
// and the total-internal-reflection colour of the surface seen from below are the same number, and the
// underside blends seamlessly into the distant water.
#ifndef MC_WATER_LIGHT_INCLUDED
#define MC_WATER_LIGHT_INCLUDED

#include "../Sky/SkyShadow.hlsl"

// The sun with the clouds' shadow at positionWS. Call it once, before any light below: WaterInscatterLight takes the same shadow. The fog and the
// surface seen from below pass the camera's position, so that they stay one colour.
static float g_WaterClouds = 1.0;
Light WaterSun(float3 positionWS)
{
    g_WaterClouds = SkySunShadow(positionWS);
    Light sun = GetMainLight();
    sun.color *= g_WaterClouds;
    return sun;
}

// Ambient (SH along up) plus the sun on a plane facing up: the light reaching the water's scatterers.
float3 WaterInscatterLight(float3 up)
{
    Light sun = GetMainLight();
    return SampleSH(up) + sun.color * (g_WaterClouds * saturate(dot(up, sun.direction)));
}

// The colour of infinitely deep water: what the fog tends to and what TIR shows from below.
float3 WaterDeepColor(float3 scatterColor, float3 up)
{
    return scatterColor * WaterInscatterLight(up);
}

// Turbid water (WaterPreset.turbidity / turbidityColor, passed as float4(colour, turbidity)): particles add
// extinction on top of absorption, and the light they scatter replaces the clear deep colour in the share of
// extinction they cause (per channel). turbidity 0 = exactly the clear-water terms above.
float3 WaterExtinction(float3 absorption, float4 turbidity)
{
    return absorption + turbidity.w;
}

float3 WaterInscatterColor(float3 scatterColor, float3 absorption, float4 turbidity, float3 up)
{
    float3 share = turbidity.w / max(absorption + turbidity.w, 1e-4);
    return lerp(scatterColor, turbidity.rgb, share) * WaterInscatterLight(up);
}

// Additional (point / spot) lights on the water: a GGX highlight on the bent normal, and the light they put into
// the water (wrapped by the geometric normal), attenuated. URP's light loop (clustered or not).
void WaterPointLights(float3 posWS, float3 N, float3 nGeo, float3 V, float2 suv, float rough, inout float3 spec, inout float3 inscatter)
{
#if defined(_ADDITIONAL_LIGHTS) || defined(_CLUSTER_LIGHT_LOOP)
    InputData inputData = (InputData)0;
    inputData.positionWS = posWS;
    inputData.normalizedScreenSpaceUV = suv;
    float a = rough * rough, a2 = a * a;
    uint count = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(count)
        Light l = GetAdditionalLight(lightIndex, posWS);
        float atten = l.distanceAttenuation * l.shadowAttenuation;
        float3 H = normalize(l.direction + V);
        float NoH = saturate(dot(N, H));
        float d = NoH * NoH * (a2 - 1.0) + 1.0;
        float D = a2 / (3.14159265 * d * d);
        float m = 1.0 - saturate(dot(H, V));
        float Fh = 0.02 + 0.98 * m * m * m * m * m;
        spec += l.color * atten * D * Fh * saturate(dot(N, l.direction)) * 0.25;
        inscatter += l.color * atten * (0.5 + 0.5 * dot(nGeo, l.direction));
    LIGHT_LOOP_END
#endif
}


#endif
