#ifndef MC_CAVE_CRYSTAL_LIGHT_INCLUDED
#define MC_CAVE_CRYSTAL_LIGHT_INCLUDED

// Crystal cave: the additional-light (lantern) loop of the quartz shader. Include after URP Lighting.hlsl and
// after the shader's CBUFFER (it reads _Wrap, _TransDistort, _TransPower, _TransScale, _Extinction, _Scatter).
// Same loop as MC_CaveLamps (CaveLight.hlsl): _ADDITIONAL_LIGHTS or the Forward+ cluster loop.
//   diffuse: wrap-lit light on the surface the lamp faces
//   trans:   light shining through the crystal toward the viewer, damped by the baked thickness (m)
//   scatter: the lamp lighting the crystal from inside, a soft isotropic milk
void MC_CrystalLamps(float3 positionWS, half3 N, half3 V, half thick, float4 positionCS,
                     out half3 diffuse, out half3 trans, out half3 scatter)
{
    diffuse = 0; trans = 0; scatter = 0;
#if defined(_ADDITIONAL_LIGHTS) || USE_CLUSTER_LIGHT_LOOP
    InputData inputData = (InputData)0;
    inputData.positionWS = positionWS;
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(positionCS);
    half through = exp(-thick * _Extinction);
    half inside = exp(-0.5h * thick * _Extinction) * _Scatter;
    uint pixelLightCount = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(pixelLightCount)
        Light light = GetAdditionalLight(lightIndex, positionWS);
        half3 L = light.direction;
        half3 lc = light.color * (light.distanceAttenuation * light.shadowAttenuation);
        diffuse += lc * saturate((dot(N, L) + _Wrap) / (1.0h + _Wrap));
        trans   += lc * (pow(saturate(dot(V, -(L + N * _TransDistort))), _TransPower) * _TransScale * through);
        scatter += lc * inside;
    LIGHT_LOOP_END
#endif
}

#endif
