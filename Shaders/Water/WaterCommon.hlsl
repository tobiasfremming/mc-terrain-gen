// Shared water maths (Water.shader; later the ripple and caustics passes). Needs URP Core.hlsl first.
#ifndef MC_WATER_COMMON_INCLUDED
#define MC_WATER_COMMON_INCLUDED

// Tangent (along the body's radii.x) and bitangent of a plane with normal n: the projection of world X.
// Must match WaterSystem.TangentFrame (C#).
void WaterTangentFrame(float3 n, out float3 t, out float3 b)
{
    t = float3(1, 0, 0) - n * n.x;
    if (dot(t, t) < 1e-4) t = float3(0, 0, 1) - n * n.z;
    t = normalize(t);
    b = cross(t, n);
}

// Two scrolling samples of the detail normal map (RGB = n * 0.5 + 0.5), blended in tangent space and taken to
// world space. uv are world metres on the plane; tiling is metres per repeat.
float3 WaterDetailNormal(TEXTURE2D_PARAM(normalTex, normalSampler), float2 uvMetres, float tiling, float flowSpeed,
                         float strength, float time, float3 n, float3 t, float3 b)
{
    float2 uv = uvMetres / tiling;
    float2 flow = flowSpeed / tiling * time;
    float3 n1 = SAMPLE_TEXTURE2D(normalTex, normalSampler, uv + flow * float2(1.0, 0.35)).rgb * 2.0 - 1.0;
    float3 n2 = SAMPLE_TEXTURE2D(normalTex, normalSampler, uv * 1.73 + flow * float2(-0.55, 0.9) + 0.37).rgb * 2.0 - 1.0;
    float2 slope = (n1.xy / max(n1.z, 0.2) + n2.xy / max(n2.z, 0.2)) * strength;
    return normalize(t * slope.x + b * slope.y + n);
}

// Schlick's Fresnel for water (F0 = 0.02, IOR 1.33).
float WaterFresnel(float NdotV)
{
    const float F0 = 0.02;
    float m = 1.0 - saturate(NdotV);
    float m2 = m * m;
    return F0 + (1.0 - F0) * m2 * m2 * m;
}

// Fresnel looking up through the surface from inside the water (n = 1.33 -> 1): total internal reflection
// (1) beyond the critical angle asin(1 / 1.33) = 48.6 deg, else Schlick (F0 0.02) on the air-side angle, which
// rises smoothly to 1 at the critical angle. cosI = cos of the incidence angle in the water.
float WaterFresnelFromBelow(float cosI)
{
    float sinI2 = saturate(1.0 - cosI * cosI);
    float sinT2 = 1.7689 * sinI2;   // (1.33 sin i)^2
    if (sinT2 >= 1.0) return 1.0;
    return WaterFresnel(sqrt(1.0 - sinT2));
}

// Beer-Lambert transmittance through `pathMetres` of water, per channel.
float3 WaterTransmittance(float3 absorption, float pathMetres)
{
    return exp(-absorption * max(pathMetres, 0.0));
}

// Smooth value noise, 0..1 (foam).
float WaterValueNoise(float2 p)
{
    float2 i = floor(p), f = p - i;
    float2 u = f * f * (3.0 - 2.0 * f);
    float4 h = frac(sin(float4(dot(i, float2(127.1, 311.7)), dot(i + float2(1, 0), float2(127.1, 311.7)),
                               dot(i + float2(0, 1), float2(127.1, 311.7)), dot(i + float2(1, 1), float2(127.1, 311.7)))) * 43758.5453);
    return lerp(lerp(h.x, h.y, u.x), lerp(h.z, h.w, u.x), u.y);
}

// 0 at the waterline, 1 once the water is `fade` metres thick: the soft shoreline.
float WaterShore(float thicknessMetres, float fade)
{
    return saturate(thicknessMetres / max(fade, 1e-3));
}

// How much of a normal-perturbing pattern of wavelength `lambda` (m) survives at `fw` metres per pixel:
// all of it at four pixels per wavelength or more, none at two (the swell's rule).
float WaterNormalKeep(float lambda, float fw) { return saturate((lambda / max(fw, 1e-5) - 2.0) * 0.5); }

// Environment BRDF for a dielectric (Karis' mobile approximation of the split-sum integral, after
// Lazarov 2013): the reflectance of a surface of perceptual roughness `rough` under an environment, F0
// = 0.02 for water. Smooth: Schlick-like, ~1 at grazing; rough: the grazing peak falls (~0.55 at 0.2).
float WaterEnvFresnel(float NoV, float rough)
{
    const float4 c0 = float4(-1.0, -0.0275, -0.572, 0.022);
    const float4 c1 = float4(1.0, 0.0425, 1.04, -0.04);
    float4 r = rough * c0 + c1;
    float a004 = min(r.x * r.x, exp2(-9.28 * NoV)) * r.x + r.y;
    float2 AB = float2(-1.04, 1.04) * a004 + r.zw;
    return saturate(0.02 * AB.x + AB.y);
}

#endif
