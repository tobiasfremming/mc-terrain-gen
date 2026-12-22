// The clear sky in one direction: air, sun, moon, stars, meteors, twilight band (Scripts/Sky/SKY.md; Image.glsl of the prototype). Radiance before
// exposure. Only needs SkyShared.hlsl and SkySystem's globals; without a SkySystem every table size is 0 and SkyRadiance returns 0.
#ifndef MC_SKY_CELESTIAL_INCLUDED
#define MC_SKY_CELESTIAL_INCLUDED
#include "SkyShared.hlsl"

float4 _SkyStars;   // x brightness, y abundance, z twinkle, w meteor rate

// How much lower than at 2 m the horizon lies: the sun's setting is measured from there.
float SkyDip() { return SkyHorizon(_SkyWorld.z) - SkyHorizon(0.002); }
// Refraction over the lowest few degrees.
float SkyApparent(float y)
{
    y -= SkyDip();
    return y + 0.0095 * exp(-max(y, -0.012) * 23.0) * smoothstep(-0.055, -0.018, y) + SkyDip();
}

// Air alone, any direction; below the horizon the sunlit ground through it.
float3 SkyAir(float3 d)
{
    float2 n = _SkyViewSize.xy;
    if (n.x < 2.0) return 0.0;
    float3 s = _SkySun.xyz;
    float e0 = asin(SkyHorizon(_SkyWorld.z)), e = asin(clamp(d.y, -1.0, 1.0)), below = e < e0 ? 1.0 : 0.0;
    float u = acos(clamp(dot(SkyHorizontal(d), SkyHorizontal(s)), -1.0, 1.0)) / SKY_PI;
    float v = sqrt(saturate(below > 0.0 ? (e0 - e) / (e0 + 0.5 * SKY_PI) : (e - e0) / (0.5 * SKY_PI - e0)));
    float2 p = SkyCenters(float2(u, v), n) + float2(0.0, below * n.y);
    float3 r = _SkyView.SampleLevel(sky_linear_clamp_sampler, p / (2.0 * n), 0.0).rgb;
    float3 m = _SkyView.SampleLevel(sky_linear_clamp_sampler, (p + float2(n.x, 0.0)) / (2.0 * n), 0.0).rgb;
    float g = _SkyAirA.z, dist2 = dot(d - s, d - s), pm = SkyPhaseM(d, s);
    // the second moment of a uniform solar disc near the Mie peak
    float variance = 0.5 * SKY_SUN_RADIUS * SKY_SUN_RADIUS, q = (1.0 - g) * (1.0 - g) + g * dist2, k = q / (q + g * variance);
    if (below == 0.0) pm *= sqrt(1.0 + g * variance / ((1.0 - g) * (1.0 - g))) * k * sqrt(k);
    return SKY_SUN_POWER * (r + m * pm);
}

// The disc and the glow round it.
float3 SkySunDisc(float3 d, float aa)
{
    float3 s = _SkySun.xyz;
    float sy = SkyApparent(s.y), y0 = s.y - SkyDip(), h = _SkyWorld.z;
    float stretch = 1.0 - 0.2185 * exp(-max(y0, -0.012) * 23.0);
    float2 flat = SkyHorizontal(s) * sqrt(max(0.0, 1.0 - sy * sy));
    float3 delta = d - float3(flat.x, sy, flat.y);
    delta.y /= stretch;
    float r = length(delta);
    float limb = 0.4 + 0.6 * sqrt(max(0.0, 1.0 - r * r / (SKY_SUN_RADIUS * SKY_SUN_RADIUS)));
    float mask = 1.0 - smoothstep(SKY_SUN_RADIUS - aa, SKY_SUN_RADIUS + aa, r);
    float3 c = SkyLightT(h, d.y) * mask * limb / (0.8 * SKY_PI * SKY_SUN_RADIUS * SKY_SUN_RADIUS);
    c += SkyLightT(h, max(sy, SkyDip())) * (0.06 / (1.0 + r * r * 1800.0)) * smoothstep(-0.01, 0.01, sy - SkyDip());
    return SKY_SUN_POWER * c;
}

// Meteors out of a radiant in the northern sky.
float3 SkyMeteors(float3 d, float aa)
{
    if (_SkyStars.w <= 0.0) return 0.0;
    float3 axis = normalize(float3(0.12, 0.9, 1.0)), u = normalize(cross(float3(0.0, 1.0, 0.0), axis)), v = cross(axis, u);
    float f = dot(d, axis);
    if (f < 0.36) return 0.0;
    float2 uv = float2(dot(d, u), dot(d, v)) / f;
    float3 energy = 0.0;
    for (int j = 0; j < 5; j++)
    {
        float t = _SkyTime.x * 0.48 * _SkyStars.w + j * 0.2 + 0.12;
        float id = floor(t) * 5.0 + j, age = frac(t) * 3.4;
        if (age >= 1.0) continue;
        float a = 6.283185 * SkyHash21(float2(id, 21.0));
        float2 path = float2(cos(a), sin(a));
        float head = 0.08 + 0.53 * SkyHash21(float2(id, 7.0)) + age * 0.46;
        float behind = head - dot(uv, path), w = max(0.00053, aa / f), side = dot(uv, float2(-path.y, path.x));
        float beam = exp(-abs(side) / w - abs(behind) * 15.0) * smoothstep(-w, 0.0, behind);
        energy += lerp(float3(0.45, 0.72, 1.0), float3(1.0, 0.77, 0.47), SkyHash21(float2(id, 3.0))) * beam * sin(SKY_PI * age) * 0.12;
    }
    return energy;
}

// Local direction -> the stars' own frame (x to the spring point, z to the celestial north pole).
float3 SkyToStars(float3 d)
{
    float sa, ca, sb, cb;
    sincos(_SkyPlace.y, sa, ca); sincos(_SkyPlace.x, sb, cb);
    return float3(-sa * d.x + cb * ca * d.y - sb * ca * d.z, ca * d.x + cb * sa * d.y - sb * sa * d.z, sb * d.y + cb * d.z);
}

// Stars live in cells of a catalogue fixed to the sky; a star never gets smaller than a pixel but keeps its light, so nothing crawls or flickers
// when the camera turns, at any resolution.
float3 SkyStarField(float3 d, float aa, float3 tr)
{
    float3 eq = SkyToStars(d);
    const float bands = 252.0, spacing = SKY_PI / 252.0;
    float latitude = asin(clamp(eq.z, -1.0, 1.0)), longitude = atan2(eq.y, eq.x + 1e-9) + SKY_PI;
    float band = clamp(floor((latitude + 0.5 * SKY_PI) / spacing), 0.0, bands - 1.0);
    float centre = (band + 0.5) * spacing - 0.5 * SKY_PI;
    float columns = max(3.0, floor(2.0 * SKY_PI * cos(centre) / spacing)), dx = 2.0 * SKY_PI / columns;
    float cell = floor(longitude / dx);
    float2 id = float2(SkyMod(cell, columns), band);
    if (SkyHash21(id + float2(1301.0, 55.0)) > clamp(0.29 * _SkyStars.y, 0.0, 0.9)) return 0.0;
    float2 offset = 0.19 + 0.62 * float2(SkyHash21(id + 12.0), SkyHash21(id + 24.0));
    float lon = (cell + offset.x) * dx, lat = (band + offset.y) * spacing - 0.5 * SKY_PI;
    float2 delta = float2((longitude - lon) * cos(lat), latitude - lat);
    float r2 = dot(delta, delta), mag = SkyHash21(id + 54.0);
    // many dim stars, a few bright ones, now and then a very bright one
    float power = lerp(1.1e-10, 2.1e-8, pow(mag, 10.0)) * (1.0 + 7.0 * smoothstep(0.988, 1.0, mag));
    float sigma = max(0.00041, aa * 0.76), wide = 2.6 * sigma;
    float flux = power * (0.91 * exp(-r2 / (2.0 * sigma * sigma)) / (sigma * sigma) + 0.09 * exp(-r2 / (2.0 * wide * wide)) / (wide * wide));
    float temp = SkyHash21(id + 44.0);
    float3 tint = temp < 0.24 ? lerp(float3(1.0, 0.55, 0.30), float3(1.0, 0.84, 0.67), temp / 0.24)
                              : lerp(float3(1.0, 0.94, 0.84), float3(0.61, 0.77, 1.0), smoothstep(0.25, 1.0, temp));
    float phase = SkyHash21(id + 24.5) * 2.0 * SKY_PI, freq = lerp(2.1, 8.1, SkyHash21(id + 99.0)), time = _SkyTime.x;
    float amp = saturate(_SkyStars.z) * (0.20 + 0.8 * exp(-max(d.y, 0.0) * 5.0));
    float twinkle = 1.0 + amp * (0.53 * sin(time * freq + phase) + 0.25 * sin(time * freq * 1.731 + phase * 5.0));
    float hue = amp * 0.12 * sin(time * freq * 1.22 + phase);
    return tr * tint * float3(1.0 + hue, 1.0, 1.0 - hue) * flux * twinkle * _SkyStars.x;
}

// Night above the horizon. points: stars, meteors and the moon's disc.
float3 SkyNight(float3 d, float aa, bool points)
{
    float dark = 1.0 - smoothstep(-0.19, -0.055, _SkySun.y);
    if (dark <= 0.0) return 0.0;
    float3 c = float3(0.00017, 0.00034, 0.00052) * (1.4 - d.y);
    if (points)
    {
        float3 moon = _SkyMoon.xyz, tr = SkyLightT(_SkyWorld.z, d.y);
        float r = length(d - moon), mask = 1.0 - smoothstep(0.0045 - aa, 0.0045 + aa, r);
        float3 normal = normalize((d - moon) / 0.0045 - moon * sqrt(max(0.0, 1.0 - r * r / 0.00002025)));
        float3 lunar = float3(0.86, 0.91, 1.0) * (mask * (0.002 + 0.33 * max(dot(normal, _SkySun.xyz), 0.0)) + 0.0012 / (1.0 + 900.0 * r * r));
        c += tr * (SkyMeteors(d, aa) + lunar) + SkyStarField(d, aa, tr) * (1.0 - mask);
    }
    return dark * c;
}

// Atmosphere + sun + moon + stars + meteors + twilight band. No clouds, no aurora. pixelAngle: half a pixel, radians (0.52 x the angle of one).
// disc false: only what is smooth (no sun, moon, stars or meteors), for fills and reflections.
float3 SkyRadiance(float3 dir, float pixelAngle, bool disc)
{
    if (_SkyViewSize.x < 2.0) return 0.0;
    float aa = max(pixelAngle, 1e-5);
    float3 s = _SkySun.xyz, moon = _SkyMoon.xyz, x = SkyAir(dir);
    float3 lunar = max(0.0, moon.y) * _SkyMoon.w * float3(0.00085, 0.0012, 0.0019);
    if (dir.y >= SkyHorizon(_SkyWorld.z))
    {
        if (disc) x += SkySunDisc(dir, aa);
        x += SkyNight(dir, aa, disc);
        x += lunar * (0.35 + 0.65 * (1.0 - dir.y)) / (1.1 - 0.78 * dot(dir, moon));
        // the pink band above the Earth's own shadow, opposite the sun
        float h = dir.y + s.y - 0.028;
        float band = exp(-h * h / 0.0016) * smoothstep(0.0, 0.05, -s.y) * (1.0 - smoothstep(0.065, 0.16, -s.y));
        float away = max(0.0, -dot(s, dir)), away2 = away * away;
        x += band * away2 * away2 * away * float3(0.028, 0.009, 0.012);
    }
    return x + lunar * _SkyAirB.xyz * (1.0 - smoothstep(-0.04, 0.045, dir.y));
}
#endif
