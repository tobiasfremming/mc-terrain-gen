// The sky's shared maths and globals (Scripts/Sky/SKY.md; ported from docs/SkyWeather/Reference/ShadertoyV9_9/Common.glsl). Plain HLSL.
// Units: km, linear radiance before exposure (multiply by _SkyExposure.x to get scene brightness). +x east, +y up, +z north.
// A point p is relative to the spot at sea level under the camera: p = (0, camera altitude, 0) + d * t. Its place in the world is p.xz + _SkyWorld.xy.
#ifndef MC_SKY_SHARED_INCLUDED
#define MC_SKY_SHARED_INCLUDED

static const float SKY_PI = 3.14159265359;
static const float SKY_R = 6371.0, SKY_TOP = 100.0;        // km
static const float SKY_SUN_POWER = 20.0, SKY_SUN_RADIUS = 0.004675;
static const float SKY_HR = 8.0;
static const float3 SKY_BETA_R = float3(0.005802, 0.013558, 0.033100);
static const float3 SKY_BETA_M = float3(0.003996, 0.003996, 0.003996);
static const float3 SKY_EXT_M = float3(0.004440, 0.004440, 0.004440);
static const float3 SKY_BETA_O = float3(0.000650, 0.001881, 0.000085);

// ---- globals, set by SkySystem once a frame ----
float4 _SkySun;        // xyz to the sun, w 1 while the sun gives light
float4 _SkyMoon;       // xyz to the moon, w its lit part 0..1 (= 0.5 (1 - dot(sun, moon)))
float4 _SkyWorld;      // xy world x / z of the camera (km), z camera altitude above sea level (km, >= 0.002), w sea level (world y, m)
float4 _SkyExposure;   // x radiance -> scene brightness (the eye's adaptation included), y last frame's, z the adapted meter() without the noon scale (x = z * scale), w unused
float4 _SkyTime;       // x seconds for twinkle, meteors and aurora (real pace, wrapped at 3600), y frame dt, z hour 0..24, w day of the year
float4 _SkyPlace;      // x latitude (rad), y sidereal angle (rad), z longitude (rad), w unused
float4 _SkyAirA;       // x haze (HAZE), y HM (km), z MIE_G, w Rayleigh scale (profile 5: 0.78)
float4 _SkyAirB;       // xyz ground albedo, w ozone scale (profile 1: 1.2)
float4 _SkyLutSize;    // xy transmittance size, zw multiple-scatter size
float4 _SkyViewSize;   // xy size of one of the two sky-view tiles

Texture2D<float4> _SkyTransmittance;   // Buffer A
Texture2D<float4> _SkyMultiScatter;    // Buffer B
Texture2D<float4> _SkyView;            // Buffer C, 2 x 2 tiles of _SkyViewSize.xy: left Rayleigh + indirect, right Mie without its phase; texel rows 0..n above the horizon (the original's), the next n below it, lit ground included. Read it through SkyAir() in SkyCelestial.hlsl
SamplerState sky_linear_clamp_sampler;

// ---- air ----
float3 SkyDensity(float h)
{
    h = max(h, 0.0);
    return float3(_SkyAirA.w * exp(-h / SKY_HR), _SkyAirA.x * exp(-h / _SkyAirA.y), _SkyAirB.w * max(0.0, 1.0 - abs(h - 25.0) / 15.0));
}
float3 SkyTransmission(float3 d) { return exp(-SKY_BETA_R * d.x - SKY_EXT_M * d.y - SKY_BETA_O * d.z); }

// relative to the local surface, to keep metre precision
float SkyShell(float h) { return h * (2.0 * SKY_R + h); }
float SkyHorizon(float h) { return -sqrt(SkyShell(max(h, 0.0))) / (SKY_R + h); }
float SkyExitDist(float h, float mu)
{
    float b = (SKY_R + h) * mu;
    return sqrt(max(0.0, b * b + (SKY_TOP - h) * (2.0 * SKY_R + SKY_TOP + h))) - b;
}
float SkyAltitudeAlong(float h, float mu, float t)
{
    float q = SkyShell(h) + t * (2.0 * (SKY_R + h) * mu + t);
    return max(0.0, q / (sqrt(max(0.0, SKY_R * SKY_R + q)) + SKY_R));
}
// Altitude of a point p (see the top).
float SkyAltitude(float3 p)
{
    float q = 2.0 * SKY_R * p.y + dot(p, p);
    return q / (sqrt(max(0.0, SKY_R * SKY_R + q)) + SKY_R);
}
float3 SkyUp(float3 p) { return normalize(float3(p.x, SKY_R + p.y, p.z)); }
float2 SkyHorizontal(float3 d) { return d.xz / max(1e-7, length(d.xz)); }

// ---- lookups ----
float2 SkyCenters(float2 uv, float2 n) { return 0.5 + saturate(uv) * (n - 1.0); }

// What is left of light arriving at altitude h from direction cosine mu; 0 below the horizon.
float3 SkyLightT(float h, float mu)
{
    h = clamp(h, 0.0, SKY_TOP);
    float m = SkyHorizon(h);
    if (mu < m) return 0.0;
    float2 uv = sqrt(max(0.0, float2((mu - m) / (1.0 - m), h / SKY_TOP)));
    return _SkyTransmittance.SampleLevel(sky_linear_clamp_sampler, SkyCenters(uv, _SkyLutSize.xy) / _SkyLutSize.xy, 0.0).rgb;
}
// Light scattered more than once, per unit of sunlight.
float3 SkyIndirect(float h, float sy)
{
    float2 uv = float2(0.5 + 0.5 * sign(sy) * sqrt(abs(sy)), sqrt(saturate(h / SKY_TOP)));
    return _SkyMultiScatter.SampleLevel(sky_linear_clamp_sampler, SkyCenters(uv, _SkyLutSize.zw) / _SkyLutSize.zw, 0.0).rgb;
}

// ---- phases ----
float SkyPhaseR(float mu) { return 3.0 / (16.0 * SKY_PI) * (1.0 + mu * mu); }
float SkyPhaseM(float3 d, float3 s)   // stable close to the sun
{
    float g = _SkyAirA.z, mu = clamp(dot(d, s), -1.0, 1.0);
    float3 e = d - s;
    float q = (1.0 - g) * (1.0 - g) + g * dot(e, e);
    return 2.0 * SkyPhaseR(mu) * (1.0 - g * g) / ((2.0 + g * g) * q * sqrt(q));
}
float SkyHG(float mu, float g)
{
    float q = max(0.001, 1.0 + g * g - 2.0 * g * mu);
    return (1.0 - g * g) / (4.0 * SKY_PI * q * sqrt(q));
}

// ---- small things from the prototype ----
float SkyMod(float x, float y) { return x - y * floor(x / y); }   // GLSL mod
float2 SkyMod(float2 x, float2 y) { return x - y * floor(x / y); }
float3 SkyMod(float3 x, float3 y) { return x - y * floor(x / y); }
float SkyHash21(float2 p)
{
    float3 q = frac(p.xyx * float3(0.1031, 0.1030, 0.0973));
    q += dot(q, q.yzx + 33.33);
    return frac((q.x + q.y) * q.z);
}
#endif
