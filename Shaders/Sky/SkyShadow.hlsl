// The clouds' shadow for any lit shader, in any stage, without a keyword (made by Scripts/Sky/SkyShadow.cs). Self-contained, own names only.
//     #include "Assets/TerrainGen/Shaders/Sky/SkyShadow.hlsl"
//     light.color *= SkySunShadow(positionWS);
// The colour and not shadowAttenuation: light through leaves, bounced off the ground or left unshadowed by a shader comes from the same sun.
// Every terrain and rock variant compiles this file: a change here costs minutes.
#ifndef MC_SKY_SHADOW_INCLUDED
#define MC_SKY_SHADOW_INCLUDED

Texture2D<float> _SkyShadowMap;     // light that comes through, seen along the light; its edge holds the mean of the region
float4 _SkyShadowX, _SkyShadowY;    // dot(float4(positionWS, 1), .) = texel, whole numbers at the centres
float4 _SkyShadowOn;                // x world y where the clouds begin, y 1 / their height (m), z last texel, w 1 = on. No sky in the scene: 0

// 0..1, what the clouds let through of the main light. 1 without this sky.
float SkySunShadow(float3 positionWS)
{
    float light = 1.0;
    [branch] if (_SkyShadowOn.w > 0.0)
    {
        float4 p = float4(positionWS, 1.0);
        float2 q = clamp(float2(dot(p, _SkyShadowX), dot(p, _SkyShadowY)), 0.0, _SkyShadowOn.z), f = frac(q);
        int3 i = int3((int2)q, 0);
        // four loads and no sampler: SandTerrain already has the 16 that D3D11 allows. Past the last texel f is 0
        light = lerp(lerp(_SkyShadowMap.Load(i), _SkyShadowMap.Load(i, int2(1, 0)), f.x),
                     lerp(_SkyShadowMap.Load(i, int2(0, 1)), _SkyShadowMap.Load(i, int2(1, 1)), f.x), f.y);
        light = lerp(light, 1.0, saturate((positionWS.y - _SkyShadowOn.x) * _SkyShadowOn.y));
    }
    return light;
}
#endif
