// What Cloth.shader and Branch.shader share: noise, a normal bent by a height, the sun with its shadows. Include after URP's Lighting.hlsl and SkyShadow.hlsl
#ifndef MC_CLOTH_COMMON_INCLUDED
#define MC_CLOTH_COMMON_INCLUDED

float ClothHash(float3 p) { p = frac(p * float3(0.1031, 0.1030, 0.0973)); p += dot(p, p.yxz + 33.33); return frac((p.x + p.y) * p.z); }
float ClothNoise(float3 p)
{
    float3 i = floor(p), f = p - i;
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(lerp(ClothHash(i), ClothHash(i + float3(1, 0, 0)), f.x), lerp(ClothHash(i + float3(0, 1, 0)), ClothHash(i + float3(1, 1, 0)), f.x), f.y),
                lerp(lerp(ClothHash(i + float3(0, 0, 1)), ClothHash(i + float3(1, 0, 1)), f.x), lerp(ClothHash(i + float3(0, 1, 1)), ClothHash(i + float3(1, 1, 1)), f.x), f.y), f.z);
}
float ClothHash2(float2 p) { float3 q = frac(p.xyx * float3(0.1031, 0.1030, 0.0973)); q += dot(q, q.yzx + 33.33); return frac((q.x + q.y) * q.z); }
// ClothHash2 at the four corners at once
float ClothNoise2(float2 p)
{
    float2 i = floor(p), f = p - i; f = f * f * (3.0 - 2.0 * f);
    float2 x = frac(float2(i.x, i.x + 1.0) * 0.1031), z = frac(float2(i.x, i.x + 1.0) * 0.0973), y = frac(float2(i.y, i.y + 1.0) * 0.1030), a = x + z; float4 s = (x * z + 33.33 * a).xyxy + y.xxyy * (a.xyxy + 33.33), h = frac((x.xyxy + y.xxyy + 2.0 * s) * (z.xyxy + s));
    h.xy = lerp(h.xz, h.yw, f.x); return lerp(h.x, h.y, f.y);
}
// high: m, over the surface at p. From the screen's own steps (Mikkelsen 2010)
float3 ClothBump(float3 p, float3 n, float high)
{
    float3 dx = ddx(p), dy = ddy(p), a = cross(dy, n), b = cross(n, dx); float d = dot(dx, a);
    return normalize(abs(d) * n - sign(d) * (clamp(ddx(high), -0.01, 0.01) * a + clamp(ddy(high), -0.01, 0.01) * b) + 1e-12 * n);
}
Light ClothSun(float3 p)
{
    float4 shadowCoord = TransformWorldToShadowCoord(p);
    #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
    Light sun = GetMainLight(shadowCoord);
    #else
    Light sun = GetMainLight();
    [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord))) sun.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
    #endif
    sun.color *= (half)(sun.shadowAttenuation * SkySunShadow(p)); return sun;
}
#endif
