#ifndef MC_CAVE_LIGHT_INCLUDED
#define MC_CAVE_LIGHT_INCLUDED

// Caves Task 7A: darkness underground. V = the terrain's baked sky visibility
// (1 open sky, 0 deep in a cave, a twilight zone inside mouths and under
// skylights), stored as DARKNESS 1 - V in vertex colour G (CaveLight.cs /
// TerrainMesh.compute), so a mesh without that data (G = 0) is lit:
//   half v = MC_CaveSkyV(vcol.g); Nothing occludes
// the sky ambient (SH) or the sun underground otherwise: the sun's shadows end
// at the shadow distance. One call per light term:
//   mainLight.color *= MC_CaveSun(v);           sun and its specular
//   ambient *= MC_CaveAmbient(v);               sky SH (falls off faster)
//   color = MC_CaveFog(color, fogFactor, v);    fog colour (no glowing walls)
//   color += albedo * MC_CaveLamps(posWS, n, positionCS);   point/spot lights (the lab lantern), never darkened
// Requires URP Lighting.hlsl. For MC_CaveLamps the pass declares
//   #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
// (the project renders Forward+, where URP sets only that keyword; a plain
// Forward renderer's _ADDITIONAL_LIGHTS is honoured too if a pass declares it).

half MC_CaveSkyV(half g) { return 1.0h - g; }
half MC_CaveSun(half v) { return v; }
half MC_CaveAmbient(half v) { return v * v; }

half3 MC_CaveFog(half3 color, float fogFactor, half v)
{
    return MixFogColor(color, unity_FogColor.rgb * v, fogFactor);
}

// Specular of the same lights (Blinn-Phong, `power`): the wet sheen of dripstones in the lantern.
half3 MC_CaveLampsSpec(float3 positionWS, half3 normalWS, half3 viewWS, float4 positionCS, half power)
{
    half3 c = 0;
#if defined(_ADDITIONAL_LIGHTS) || USE_CLUSTER_LIGHT_LOOP
    InputData inputData = (InputData)0;
    inputData.positionWS = positionWS;
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(positionCS);
    uint pixelLightCount = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(pixelLightCount)
        Light light = GetAdditionalLight(lightIndex, positionWS);
        half3 h = normalize(light.direction + viewWS);
        c += light.color * (light.distanceAttenuation * light.shadowAttenuation * pow(saturate(dot(normalWS, h)), power) * saturate(dot(normalWS, light.direction)));
    LIGHT_LOOP_END
#endif
    return c;
}

half3 MC_CaveLamps(float3 positionWS, half3 normalWS, float4 positionCS)
{
    half3 c = 0;
#if defined(_ADDITIONAL_LIGHTS) || USE_CLUSTER_LIGHT_LOOP
    InputData inputData = (InputData)0;
    inputData.positionWS = positionWS;
    inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(positionCS);
    uint pixelLightCount = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(pixelLightCount)
        Light light = GetAdditionalLight(lightIndex, positionWS);
        c += light.color * (light.distanceAttenuation * light.shadowAttenuation * saturate(dot(normalWS, light.direction)));
    LIGHT_LOOP_END
#endif
    return c;
}

#endif
