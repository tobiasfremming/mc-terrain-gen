// Snow the wind carries along: streamers that snake over the ground, and plumes off the crests (SnowStreams.shader, SnowPlumes.shader; Scripts/Snow/SnowBlow.cs). Also run by the pictures.
#ifndef MC_SNOW_BLOW_INCLUDED
#define MC_SNOW_BLOW_INCLUDED
#include "SnowField.hlsl"

#ifndef MC_SNOW_GRAIN
#define MC_SNOW_GRAIN
Texture2D<float2> _SnowGrain;
#endif
SamplerState sampler_SnowGrain;      // trilinear, repeats

float4 _BlowWind;       // xy the way it blows, z how much snow is in the air over open ground 0..1, w how far one sees it (m)
float4 _BlowAt;         // xy where the pattern is turned round: near the viewer; z m the plumes' snow has come along, w the same for its finer part: both within one repeat
float4 _BlowShift[2];   // how far the four layers have come, in repeats

float SnowBlowTex(float2 uv, float2 dx, float2 dy) { return _SnowGrain.SampleGrad(sampler_SnowGrain, uv, dx, dy).x; }

// x how much of the snow lies at a place near the viewer, y how freely the wind blows there 0..1
float2 SnowOpen(float2 xz)
{
    float2 open = float2(1.0, 0.15);
    [branch] if (_SnowLandAt.w > 0.0)
    {
        float2 q = clamp(xz * _SnowLandAt.z + _SnowLandAt.xy, 0.0, 254.999), f = frac(q); int3 i = int3((int2)q + int2(0, 64), 0);
        open = lerp(lerp(_SnowMap.Load(i), _SnowMap.Load(i, int2(1, 0)), f.x), lerp(_SnowMap.Load(i, int2(0, 1)), _SnowMap.Load(i, int2(1, 1)), f.x), f.y);
    }
    return open;
}
// How much there is for the wind to take 0..1
float SnowLoose(float3 p) { float2 o = SnowOpen(p.xz); return smoothstep(0.02, 0.22, o.y) * smoothstep(0.3, 1.5, _SnowHere.x * clamp(1.0 + (p.y - _SnowHere.y) * _SnowHere.z, 0.0, 2.5) * o.x); }

// How much of the ground at xz is hidden behind streamers. dx, dy: xz over a pixel
float SnowStream(float2 xz, float2 dx, float2 dy)
{
    float2 d = _BlowWind.xy, p = xz - _BlowAt.xy;
    p = float2(dot(p, d), dot(p, float2(-d.y, d.x))); dx = float2(dot(dx, d), dot(dx, float2(-d.y, d.x))); dy = float2(dot(dy, d), dot(dy, float2(-d.y, d.x)));
    const float2 a = 1.0 / float2(190, 120), b = 1.0 / float2(75, 60), c = 1.0 / float2(64, 6.5), e = 1.0 / float2(26, 2.4);
    float front = _SnowGrain.SampleLevel(sampler_SnowGrain, p * a + _BlowShift[0].xy, 2.0).x, bend = _SnowGrain.SampleLevel(sampler_SnowGrain, p * b + _BlowShift[0].zw, 5.0).x - 0.5;
    p.y += 5.0 * bend;       // they snake: softly, a fine pattern here would curl them up
    float wide = SnowBlowTex(p * c + _BlowShift[1].xy, dx * c, dy * c), fine = SnowBlowTex(p * e + _BlowShift[1].zw, dx * e, dy * e);
    float n = 0.62 * wide + 0.38 * fine, gust = smoothstep(0.34, 0.66, front);
    return smoothstep(0.62 - 0.14 * gust, 0.80, n) * (0.25 + 0.75 * gust);
}

// ---- plumes: a flat card each, along the wind and turned to the eye ---------------------------------------------------------
struct SnowPlume { float3 root, along, up; float length, low, high, strength, seed; };
// at: xyz the crest, w how much it carries off 0..1; wind: xy the way (one long), z m/s, w seed
SnowPlume SnowPlumeOf(float4 at, float4 wind, float3 eye)
{
    SnowPlume p; p.length = clamp(30.0 + 13.0 * wind.z, 60.0, 300.0) * (0.6 + 0.7 * wind.w); p.along = normalize(float3(wind.x, 0.12 - 0.30 * frac(wind.w * 7.3), wind.y)); p.root = at.xyz - 10.0 * p.along;
    float3 view = at.xyz + 0.4 * p.length * p.along - eye; float dist = max(length(view), 1e-3); view /= dist;
    float3 side = cross(p.along, view); float across = length(side); p.up = side / max(across, 1e-3); p.up *= p.up.y < 0.0 ? -1.0 : 1.0;
    p.high = 0.30 * p.length; p.low = -0.24 * p.length; p.seed = wind.w;
    p.strength = at.w * smoothstep(0.12, 0.45, across) * smoothstep(20.0, 70.0, dist) * exp(-dist / 2600.0);       // not end on, not inside it, and the haze
    return p;
}
// How high the card is at its beginning, a share of its end
#define SNOW_PLUME_ROOT 0.32
// q: x 0..1 along it, y m up from its axis; dx, dy: of (m along, m up) over a pixel
float SnowPlumeAt(SnowPlume p, float2 q, float2 dx, float2 dy)
{
    float m = q.x * p.length, wide = 0.12 + 0.88 * q.x;
    const float2 a = 1.0 / float2(150, 80), b = 1.0 / float2(52, 34); float2 s = float2(m, q.y);
    float n = SnowBlowTex(s * a + float2(p.seed * 7.13 - _BlowAt.z / 150.0, p.seed * 3.7), dx * a, dy * a), f = SnowBlowTex((s + float2(0, 9.0 * (n - 0.5))) * b + float2(p.seed * 5.3 - _BlowAt.w / 52.0, p.seed), dx * b, dy * b);
    // torn at its edges, and it wavers
    float y = (q.y + 0.16 * p.length * q.x * (n - 0.5)) / (wide * (q.y < 0.0 ? -p.low : p.high)) + 0.7 * (f - 0.5), edge = saturate(1.0 - y * y), v = smoothstep(0.28, 0.72, 0.55 * n + 0.45 * f);
    return p.strength * edge * edge * (0.25 + 0.75 * v) * smoothstep(0.0, 0.10, q.x) * saturate(1.0 - q.x);
}
// The light of snow in the air: from the sun much more toward the eye than back
float SnowBlowSun(float toward) { float g = 0.55, q = 1.0 + g * g - 2.0 * g * toward; return 0.35 + 1.2 * (1.0 - g * g) / (12.566 * q * sqrt(q)); }

#ifdef SNOW_BLOW_LIT
half4 Lit(float3 p, float3 toEye, float shadow, float alpha)
{
    Light sun = GetMainLight();
    float3 light = sun.color * (SkySunShadow(p) * shadow * SnowBlowSun(dot(-toEye, sun.direction))) + SampleSH(half3(0, 1, 0)) * 0.95;
    return half4(light * alpha, alpha);
}
#endif
#endif
