// Sun and lamps (fires) as small bright points on glass and water. power: how sharp. f: how much is thrown back towards the eye.
#ifndef BREAK_GLINT_INCLUDED
#define BREAK_GLINT_INCLUDED

float3 BreakGlint(Light l, float3 n, float3 v, float power, float f) { float3 h = normalize(v + l.direction); return l.color * (l.shadowAttenuation * l.distanceAttenuation * pow(saturate(dot(n, h)), power) * step(0.0, dot(n, l.direction)) * (0.012 * power + 1.0) * (f + 0.05)); }
float3 BreakGlints(float3 ws, float4 pos, float3 n, float3 v, float power, float f)
{
    float3 c = BreakGlint(GetMainLight(TransformWorldToShadowCoord(ws)), n, v, power, f);
#if defined(_CLUSTER_LIGHT_LOOP)
    InputData inputData = (InputData)0; inputData.positionWS = ws; inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(pos); uint pixelLightCount = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(pixelLightCount) c += BreakGlint(GetAdditionalLight(lightIndex, ws, half4(1, 1, 1, 1)), n, v, 0.4 * power, f); LIGHT_LOOP_END
#endif
    return c;
}
// Light of near fires that goes into the glass and comes out of it all over.
float3 BreakGlow(float3 ws, float4 pos)
{
    float3 c = 0;
#if defined(_CLUSTER_LIGHT_LOOP)
    InputData inputData = (InputData)0; inputData.positionWS = ws; inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(pos); uint pixelLightCount = GetAdditionalLightsCount();
    LIGHT_LOOP_BEGIN(pixelLightCount) { Light l = GetAdditionalLight(lightIndex, ws, half4(1, 1, 1, 1)); c += l.color * (l.distanceAttenuation * l.shadowAttenuation); } LIGHT_LOOP_END
#endif
    return c;
}
#endif
