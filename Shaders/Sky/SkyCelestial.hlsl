// The clear sky in one direction: air, sun, moon, stars, meteors, twilight band (Scripts/Sky/SKY.md; Image.glsl of the prototype). Radiance before
// exposure. Only needs SkyShared.hlsl and SkySystem's globals; without a SkySystem every table size is 0 and SkyRadiance returns 0.
#ifndef MC_SKY_CELESTIAL_INCLUDED
#define MC_SKY_CELESTIAL_INCLUDED
#include "SkyShared.hlsl"

float4 _SkyStars;   // x brightness, y abundance, z twinkle, w meteor rate
float4 _SkyDiscs;   // how large the sun (x) and the moon (y) are drawn, times the real size; 0 = as they are. z 1: the sky just round the sun a little darker.
                    // w 1: the composite draws the sun (it knows where the land ends), the skybox leaves it out.
                    // Only the picture: the light, its setting, the shadow of the Earth and the haze keep SKY_SUN_RADIUS
static const float SKY_MOON_RADIUS = 0.0045;
float SkySunSeenRadius() { return SKY_SUN_RADIUS * max(1.0, _SkyDiscs.x); }
float SkyMoonSeenRadius() { return SKY_MOON_RADIUS * max(1.0, _SkyDiscs.y); }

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

// The middle of the sun's disc as it is drawn (its length is about 1). A larger disc sinks a little lower near the horizon, so that its last edge goes
// when the real one does: with the light on the land, at the same time. Where the land ends under the horizon (a hill, the edge of the world) it goes there.
static float s_SkySunDrop = 0.0;     // how far under the horizon the land below the sun ends, radians: SkyGlareLook finds it, only the composite sets it
float3 SkySunSeen()
{
    float3 s = _SkySun.xyz; float y = SkyApparent(s.y);
    y -= (SkySunSeenRadius() - SKY_SUN_RADIUS + s_SkySunDrop) * exp(-max(0.0, y - SkyHorizon(_SkyWorld.z) + SKY_SUN_RADIUS) / 0.07);
    return float3(SkyHorizontal(s) * sqrt(max(0.0, 1.0 - y * y)), y).xzy;
}
// 1 for the sun of the evening, 0 from some 20 degrees up, evenly between.
float SkySunLow() { return 1.0 - smoothstep(0.08, 0.34, _SkySun.y); }
// Scene brightness of the drawn disc under the light T that is left of it: always the brightest thing in the picture. The real one is some 20000 times brighter
// than white: this is enough to be white, little enough to be a pale disc through a thin cloud. The film bleaches it: near white by day, light yellow in the
// evening, orange gold when it sets. up: height on the disc, -1..1: in the last degree its lower part is red.
float3 SkySunBright(float3 T, float up)
{
    T = max(T, 1e-9); float3 hue = T / max(T.r, max(T.g, T.b));
    float g = pow(hue.g, lerp(1.75, 0.7, smoothstep(0.0, 0.3, T.g))), b = max(pow(hue.b, lerp(1.3, 0.7, smoothstep(0.3, 0.65, T.g))), 0.45 * g * g);
    g *= 1.0 - 0.8 * saturate(1.0 - T.g / 0.05) * (0.5 - 0.5 * up);
    return float3(1.0, g, b) * min(5.0 + 22.0 * max(0.0, T.g - 0.35), 40000.0 * T.r);
}

// The sky x (radiance) with the glow and the disc of the sun on it. free: how much of the disc nothing hides. By day the haze round the sun is as white as its
// disc in the picture; the eye sees the disc against something darker: the brightest sky within some degrees of it is held back. In the evening the film
// bleaches that sky to a pale yellow as bright as the sun: there it gets deeper, gold, orange, red, and falls off softly into the sky as it is. So the disc
// stands out by its brightness, the glow by its colour.
float3 SkySunOn(float3 x, float3 d, float aa, float free)
{
    float h = _SkyWorld.z, m = SkyHorizon(h), over = d.y - m, sy = SkyApparent(_SkySun.y), exposure = max(1e-6, _SkyExposure.x);
    float open = over >= 0.0 ? 1.0 : saturate(s_SkySunDrop / 0.002);      // the sea's horizon hides it, the strip of sky under it before the land does not
    float3 delta = d - SkySunSeen(); float a2 = dot(delta, delta);
    [branch] if (a2 > 0.36 || open <= 0.0) return x;
    float3 left = SkyLightT(h, max(sy, m + 0.0004));      // of its light
    float3 y = x + SKY_SUN_POWER * left * (0.06 / (1.0 + a2 * 1800.0)) * smoothstep(-0.01, 0.01, sy - SkyDip()) * saturate(1.0 + over / 0.01);
    float there = saturate((sy - m) / (0.5 * SKY_SUN_RADIUS) + 3.0), low = SkySunLow();       // gone when the real one is
    [branch] if (_SkyDiscs.z > 0.0)
    {
        float strip = smoothstep(-0.012, 0.0, over + s_SkySunDrop);
        [branch] if (low < 1.0) y /= 1.0 + _SkyDiscs.z * (1.0 - low) * 2.2 * exp(-a2 / 0.05) * strip * dot(y, float3(0.2126, 0.7152, 0.0722)) * exposure;
        float warm = smoothstep(0.04, 0.35, left.g);
        float3 deep = lerp(float3(0.80, 0.10, 0.10), float3(0.76, 0.20, 0.07), warm);
        float w = _SkyDiscs.z * low * exp(-sqrt(a2 + 0.0004) / 0.11) * smoothstep(0.6, 0.35, sqrt(a2)) * strip * smoothstep(-0.05, 0.0, _SkySun.y - SkyDip());
        y *= pow(deep, w);
    }
    float radius = SkySunSeenRadius(), stretch = 1.0 - 0.2185 * exp(-max(_SkySun.y - SkyDip(), -0.012) * 23.0);
    delta.y /= stretch;
    float r = length(delta), mask = 1.0 - smoothstep(radius - aa, radius + aa, r);
    [branch] if (r < 8.0 * radius && there > 0.0)
    {
        // each height of the disc has the light of its own height in the air
        float up = clamp(delta.y / radius, -1.0, 1.0); float3 T = SkyLightT(h, max(sy + up * radius, m + 0.0004));
        float limb = 0.4 + 0.6 * sqrt(max(0.0, 1.0 - r * r / (radius * radius)));
        // the glow at its edge is as bright as the edge: no rim
        float past = max(0.0, r / radius - 1.0), glow = low * (0.22 * exp(-3.5 * past) + 0.05 * exp(-0.9 * past)) * smoothstep(8.0, 5.0, r / radius);
        y += SkySunBright(T, up) * ((mask * limb * free + (1.0 - mask) * glow) * there / exposure);
    }
    return lerp(x, y, open);
}

// ---- the moon's face ----
// p: place on the disc, -1..1, x right and y to the celestial north. Dark seas where the real ones are, soft and torn; a few young craters with their rays.
float SkyMoonNoise(float2 p)
{
    float2 i = floor(p), f = p - i; f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(SkyHash21(i + 41.0), SkyHash21(i + float2(42.0, 41.0)), f.x), lerp(SkyHash21(i + float2(41.0, 42.0)), SkyHash21(i + 42.0), f.x), f.y);
}
float SkyMoonFace(float2 p)
{
    static const float4 seas[10] = { float4(-0.30, 0.52, 0.31, 1.0), float4(0.26, 0.46, 0.20, 1.0), float4(0.44, 0.15, 0.25, 1.0), float4(0.80, 0.29, 0.10, 1.0), float4(0.70, -0.08, 0.17, 0.8),
        float4(0.52, -0.27, 0.11, 0.8), float4(-0.66, 0.20, 0.36, 0.9), float4(-0.60, -0.38, 0.14, 0.9), float4(-0.22, -0.33, 0.24, 0.8), float4(-0.05, 0.05, 0.16, 0.5) };
    static const float4 craters[4] = { float4(-0.13, -0.67, 0.045, 1.0), float4(-0.33, 0.16, 0.040, 0.7), float4(-0.60, 0.14, 0.022, 0.5), float4(-0.66, 0.40, 0.022, 0.8) };
    float2 q = p + 0.20 * (float2(SkyMoonNoise(p * 5.0), SkyMoonNoise(p * 5.0 + 17.0)) - 0.5) + 0.11 * (float2(SkyMoonNoise(p * 13.0 + 3.0), SkyMoonNoise(p * 13.0 + 29.0)) - 0.5);
    float light = 1.0, dark = 0.0;
    [unroll] for (int i = 0; i < 10; i++) { float r = length(q - seas[i].xy) / seas[i].z; dark = max(dark, seas[i].w * (1.0 - smoothstep(0.60, 1.38, r))); }
    light -= 0.50 * dark * (0.8 + 0.4 * SkyMoonNoise(p * 9.0 + 7.0));
    light += 0.14 * (SkyMoonNoise(p * 11.0 + 5.0) - 0.5) + 0.10 * (SkyMoonNoise(p * 27.0 + 5.0) - 0.5);
    [unroll] for (i = 0; i < 4; i++)
    {
        float2 e = p - craters[i].xy; float r = length(e) / craters[i].z;
        float rays = saturate(SkyMoonNoise(float2(atan2(e.y, e.x) * 3.2, 9.0 * i)) * 1.8 - 0.8) * exp(-r * 0.16) * smoothstep(0.8, 2.0, r);
        light += craters[i].w * (0.22 * exp(-r * r) + 0.30 * rays);
    }
    return light;
}
// Its normal is tilted by craters: they show along the edge of the shadow, as on the real one.
float2 SkyMoonBumps(float2 p, float cells)
{
    float2 at = p * cells, id = floor(at); float h = SkyHash21(id + 71.0);
    float2 e = at - id - (0.32 + 0.36 * float2(SkyHash21(id + 5.0), SkyHash21(id + 31.0))); float r = length(e) / (0.10 + 0.20 * h * h);
    return e / max(1e-4, length(e)) * (h > 0.35 ? r * (1.0 - smoothstep(0.75, 1.0, r)) - 0.7 * smoothstep(0.75, 1.0, r) * (1.0 - smoothstep(1.0, 1.5, r)) : 0.0);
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
        float radius = SkyMoonSeenRadius(), r = length(d - moon), mask = 1.0 - smoothstep(radius - aa, radius + aa, r), disc = 0.0;
        [branch] if (mask > 0.0)
        {
            // as bright as the film shows without burning out; at its real size it is a white point of light as it was
            float size = max(1.0, _SkyDiscs.y), full = min(0.33, 0.25 * lerp(2.6, 1.0, saturate(2.0 * _SkyMoon.w)) * (1.0 + 13.0 / (size * size * size * size)) / max(1e-6, _SkyExposure.x)), face = 1.0;
            float3 u = normalize(cross(float3(0.0, sin(_SkyPlace.x), cos(_SkyPlace.x)) + float3(1e-4, 0.0, 0.0), moon)), v = cross(moon, u);
            float2 p = float2(dot(d - moon, u), dot(d - moon, v)) / radius; float up = sqrt(max(0.0, 1.0 - dot(p, p)));
            float detail = saturate(radius / aa / 12.0 - 0.5);       // nothing finer than the picture shows
            float3 normal = u * p.x + v * p.y - moon * up;
            [branch] if (detail > 0.0)
            {
                float2 bump = 0.13 * SkyMoonBumps(p, 5.0) + 0.09 * SkyMoonBumps(p + 3.0, 9.0);
                normal = normalize(normal + detail * up * (u * bump.x + v * bump.y));
                face = lerp(1.0, SkyMoonFace(p), detail);
            }
            // dust throws the light back: a full moon is even to its edge. The Earth lights the dark side, most when the moon is thin
            float lit = saturate(dot(normal, _SkySun.xyz)); lit = lerp(lit, sqrt(lit), 0.7 * detail);
            disc = mask * full * face * (lit + 0.022 * (1.0 - 0.8 * _SkyMoon.w));
        }
        float3 lunar = float3(0.86, 0.91, 1.0) * (disc + 0.0012 / (1.0 + 900.0 * r * r));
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
        if (disc && _SkyDiscs.w < 0.5) x = SkySunOn(x, dir, aa, 1.0);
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
