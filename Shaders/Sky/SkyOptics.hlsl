// Halo, sun dogs, corona and rainbow: the wopt* functions of ShadertoyV9_9/Image.glsl (1300-1410), same formulas and constants. They are phase
// lobes: they only show where ice or drops are lit, so they are multiplied by the light and the opacity of a cloud or of rain.
// Set by Scripts/Sky/SkyAir.cs; without it every gain is 0 and nothing is worked out.
// In a cloud march:  once a ray  SkyOptics sun = SkyOpticsCloud(d, _SkySun.xyz, aa), moon = SkyOpticsMoon(d, aa);
//                    a sample    + SKY_SUN_POWER * direct * T * SkyOpticsPhase(sun, ice)   (night: + 0.0036 * moonVisible * direct * T * SkyOpticsPhase(moon, ice))
// In a rain march:   once a ray  float dark; float3 bow = SkyOpticsRainbow(d, _SkySun.xyz, aa, dark);
//                    a sample    light += direct * liquid * (bow - 0.66 * rainPhase * dark)
#ifndef MC_SKY_OPTICS_INCLUDED
#define MC_SKY_OPTICS_INCLUDED
#include "SkyShared.hlsl"

// 1 when the cloud march adds the lobes itself, sample by sample (exact). 0: the composite adds them at the clouds' mean distance.
#define SKY_OPTICS_IN_CLOUDS 0

float4 _SkyOpticsGain;    // halo, sun dogs, corona, rainbow
float4 _SkyOpticsDrop;    // x drop radius (micrometres), y its spread, z the dark band between the bows, w the moon's share

struct SkyOptics { float3 ice, drops; };

float SkyOptGauss(float x, float w) { return exp(-0.5 * x * x / max(1e-8, w * w)); }
float3 SkyOptGauss(float3 x, float w) { return exp(-0.5 * x * x / max(1e-8, w * w)); }
// aa of all of them, degrees: pixel height * 0.48
float SkyOpticsAA(float pixelDegrees) { return max(0.035, pixelDegrees * 0.48); }

float3 SkyOptHalo(float theta, float aa)
{
    float3 delta = theta - float3(21.55, 22.02, 22.68);   // red on the inner edge
    float w = sqrt(0.32 * 0.32 + aa * aa + 0.14 * 0.14);
    float3 z = min(delta, 0.0) / w;
    return exp(-0.5 * z * z) * exp(-max(delta, 0.0) / float3(1.45, 1.65, 1.90));
}
float3 SkyOptDogs(float3 d, float3 light, float aa)
{
    float elevation = degrees(asin(clamp(light.y, -1.0, 1.0)));
    float de = degrees(asin(clamp(d.y, -1.0, 1.0))) - elevation;
    if (elevation < -0.5 || elevation > 48.0 || abs(de) > 8.0) return 0.0;   // level with the light only
    float C = sqrt(max(0.001, 1.0 - light.y * light.y));
    const float3 n = float3(1.306, 1.311, 1.318);
    // skew rays through level hexagonal plates: least deviation in azimuth
    float3 effective = sqrt(max(0.0, n * n - light.y * light.y)) / C;
    float3 az = degrees(2.0 * asin(clamp(0.5 * effective, 0.0, 1.0))) - 60.0;
    float2 a = light.xz / max(0.0001, length(light.xz)), b = d.xz / max(0.0001, length(d.xz));
    float da = degrees(atan2(abs(a.x * b.y - a.y * b.x), clamp(dot(a, b), -1.0, 1.0)));
    float3 x = (da - az) * C;
    float width = sqrt(0.65 * 0.65 + aa * aa);
    float3 core = SkyOptGauss(x, width);
    float3 tail = exp(-max(x, 0.0) / 4.0) * SkyOptGauss(min(x, 0.0), width);
    return (core + 0.25 * tail) * SkyOptGauss(de, 1.05 + 0.014 * max(0.0, elevation)) * (1.0 - smoothstep(28.0, 47.0, elevation));
}
float3 SkyOptCorona(float theta, float aa)
{
    // Airy rings, x = 2 pi r sin(theta) / wavelength
    float radius = clamp(_SkyOpticsDrop.x, 2.0, 25.0), spread = clamp(_SkyOpticsDrop.y, 0.0, 0.45);
    const float3 wave = float3(0.650, 0.550, 0.450);
    float3 u = 2.0 * SKY_PI * radius * sin(radians(theta)) / wave, a = 2.0 * SKY_PI * radius * radians(aa + 0.12) / wave;
    float3 s = float3(5.136, 8.417, 11.62) * spread;
    float3 z1 = (u - 5.136) / sqrt(0.42 * 0.42 + s.x * s.x + a * a), z2 = (u - 8.417) / sqrt(0.50 * 0.50 + s.y * s.y + a * a), z3 = (u - 11.62) / sqrt(0.57 * 0.57 + s.z * s.z + a * a);
    float3 rings = exp(-9.0 * spread * spread) * (0.68 * exp(-0.5 * z1 * z1) + 0.16 * exp(-0.5 * z2 * z2) + 0.048 * exp(-0.5 * z3 * z3));
    return exp(-u * u / 5.5) * 0.16 + lerp(dot(rings, float3(0.2126, 0.7152, 0.0722)), rings, 0.78);
}

// The lobes of one view ray round a light (the sun, or the moon through SkyOpticsMoon).
SkyOptics SkyOpticsCloud(float3 d, float3 light, float aa)
{
    SkyOptics p;
    p.ice = 0.0; p.drops = 0.0;
    float c = dot(d, light);
    [branch] if (light.y >= -0.04 && c > 0.42 && d.y >= SkyHorizon(_SkyWorld.z) && dot(_SkyOpticsGain.xyz, 1.0) > 0.0)   // 0.42: 65 degrees
    {
        float theta = degrees(acos(clamp(c, -1.0, 1.0)));
        if (theta > 19.0 && theta < 37.0) p.ice += SkyOptHalo(theta, aa) * 0.42 * _SkyOpticsGain.x;
        if (theta > 17.0 && theta < 65.0) p.ice += SkyOptDogs(d, light, aa) * 0.82 * _SkyOpticsGain.y;
        if (theta < 20.0) p.drops += SkyOptCorona(theta, aa) * 1.45 * _SkyOpticsGain.z;
    }
    return p;
}
SkyOptics SkyOpticsMoon(float3 d, float aa)
{
    float3 s = _SkySun.xyz, m = _SkyMoon.xyz;
    SkyOptics p;
    p.ice = 0.0; p.drops = 0.0;
    [branch] if (_SkyOpticsDrop.w > 0.0 && m.y > -0.025 && s.y < -0.055 && dot(s, m) < 0.45)
    {
        p = SkyOpticsCloud(d, m, aa);
        p.ice *= _SkyOpticsDrop.w; p.drops *= _SkyOpticsDrop.w;
    }
    return p;
}
// ice: how much of the cloud is ice, 0..1
float3 SkyOpticsPhase(SkyOptics p, float ice) { return lerp(p.drops, p.ice, saturate(ice)); }

// Both bows. darkBand: how much of the rain's ordinary light is missing between them.
float3 SkyOpticsRainbow(float3 d, float3 light, float aa, out float darkBand)
{
    float3 bow = 0.0;
    darkBand = 0.0;
    float c = -dot(d, light);
    [branch] if (light.y > 0.0 && _SkyOpticsGain.w > 0.0 && c > 0.5299 && c < 0.8192)   // 35..58 degrees from the point opposite the sun
    {
        float theta = degrees(acos(c)), w = sqrt(0.39 * 0.39 + 0.15 * 0.15 + max(0.04, aa) * max(0.04, aa));
        float3 q = theta - float3(42.35, 41.30, 40.35);   // red outside
        bow = 0.15 * (SkyOptGauss(q, w) + 0.24 * SkyOptGauss(q + 0.40, w * 1.65));
        q = theta - float3(50.45, 52.0, 53.50);           // red inside
        bow += 0.039 * (SkyOptGauss(q, w * 1.45) + 0.20 * SkyOptGauss(q - 0.55, w * 2.2));
        darkBand = smoothstep(42.9, 44.8, theta) * (1.0 - smoothstep(48.6, 50.2, theta)) * saturate(_SkyOpticsDrop.z);
        bow = _SkyOpticsGain.w * lerp(dot(bow, float3(0.2126, 0.7152, 0.0722)), bow, 0.82);
    }
    return bow;
}
#endif
