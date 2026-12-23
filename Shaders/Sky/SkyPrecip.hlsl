// Rain and snow in the distance: curtains and virga under the clouds (ShadertoyV9_9/Image.glsl 2287-2442). Scripts/Sky/SkyPrecip.cs.
// Radiance before exposure, km.
//
//   SkyPrecipAt(uv, distKm, radiance, transmittance, sunOnRain)   FOR THE COMPOSITE: reads the quarter resolution pictures SkyPrecip.compute makes per
//       camera (_SkyPrecipTex, _SkyPrecipSun), keeping the edges of things in front. picture = picture * transmittance + radiance. sunOnRain is the
//       sunlight that liquid drops along the ray received: add sunOnRain * (rainbow(d) - 0.66 * SkyRainPhase(mu) * darkBand) for a rainbow at full resolution.
//   SkyPrecipAlong(d, maxKm, jitter, radiance, transmittance)     the march itself, 20 steps: what the pictures are made of. Too dear per pixel.
// _SkyPrecipSize.x is 0 when nothing falls anywhere in sight: SkyPrecipAt then returns 0 and 1 without a read.
#ifndef MC_SKY_PRECIP_INCLUDED
#define MC_SKY_PRECIP_INCLUDED
#include "SkyCelestial.hlsl"
#include "SkyCloudDensity.hlsl"
#include "SkyLightning.hlsl"

float4 _SkyPrecipSize;              // xy size of the pictures, zw 1 / size; 0 = dry
Texture2D<float4> _SkyPrecipTex;    // rgb radiance, a transmittance
Texture2D<float4> _SkyPrecipSun;    // rgb sunlight on liquid drops, a km the texel was made for
float4 _SkyRain;                    // at the camera: x rain 0..1, y snow 0..1, z wetness of the ground 0..1, w temperature (deg C)

static const float SKY_RAIN_KM = 85.0;
float SkyRainPhase(float mu) { return 0.76 * SkyHG(mu, 0.63) + 0.24 / (4.0 * SKY_PI); }

void SkyPrecipAt(float2 uv, float distKm, out float3 radiance, out float transmittance, out float3 sunOnRain)
{
    float4 a = float4(0.0, 0.0, 0.0, 1.0);
    float3 b = 0.0;
    [branch] if (_SkyPrecipSize.x > 0.0)
    {
        float2 p = uv * _SkyPrecipSize.xy - 0.5, f = frac(p);
        int2 at = (int2)floor(p), last = (int2)_SkyPrecipSize.xy - 1;
        float z = log2(clamp(distKm, 0.001, SKY_RAIN_KM)), sum = 0.0;
        a = 0.0;
        [unroll] for (int i = 0; i < 4; i++)
        {
            int2 o = int2(i & 1, i >> 1), q = clamp(at + o, 0, last);
            float4 sun = _SkyPrecipSun[q];
            float w = (o.x ? f.x : 1.0 - f.x) * (o.y ? f.y : 1.0 - f.y) + 0.001;
            w /= 0.02 + abs(z - log2(clamp(sun.a, 0.001, SKY_RAIN_KM)));
            // a thing nearer than what the texel saw has less lit rain in front of it: a branch before the sky does not get the sky's rainbow
            a += w * _SkyPrecipTex[q]; b += w * min(1.0, clamp(distKm, 0.001, SKY_RAIN_KM) / clamp(sun.a, 0.001, SKY_RAIN_KM)) * sun.rgb; sum += w;
        }
        a /= sum; b /= sum;
    }
    radiance = a.rgb; transmittance = a.a; sunOnRain = b;
}

// ---- snowfall round the camera ----
// Beyond the flakes (some 30 m) snow is a veil: three layers of it blow past, thicker and thinner, and hide the land by distance. Scene brightness.
float4 _SnowVeil;                   // x what a metre takes (1 / m), 0 = no snow; yz the way the wind goes, w how much it snows, 0..1
float4 _SnowVeilRun;                // x how far that way it has gone, y how far down (m)
float4 _SnowVeilLight;              // rgb
float SnowHash(float3 i) { i = frac(i * 0.1031); i += dot(i, i.zyx + 31.32); return frac((i.x + i.y) * i.z); }
float SnowNoise(float3 p)
{
    float3 i = floor(p), f = p - i; f = f * f * (3.0 - 2.0 * f); float2 o = float2(0.0, 1.0);
    float4 a = float4(SnowHash(i), SnowHash(i + o.yxx), SnowHash(i + o.xyx), SnowHash(i + o.yyx)), b = float4(SnowHash(i + o.xxy), SnowHash(i + o.yxy), SnowHash(i + o.xyy), SnowHash(i + o.yyy));
    a = lerp(a, b, f.z); a.xy = lerp(a.xz, a.yw, f.x); return lerp(a.x, a.y, f.y);
}
// eye: the camera (m); d: the ray; m: how far one sees along it
float3 SkySnowOver(float3 x, float3 eye, float3 d, float m)
{
    static const float4 ends = float4(15.0, 50.0, 150.0, 1200.0); static const float3 at = float3(28.0, 85.0, 230.0);
    m = min(m, 500.0 / max(d.y, 1e-3)); float tau = 0.0;       // up to its cloud
    [unroll] for (int k = 0; k < 3; k++)
    {
        float through = clamp(m, ends[k], ends[k + 1]) - ends[k];
        [branch] if (through > 0.0)
        {
            float3 p = eye + d * at[k]; float size = 0.16 * at[k], a = dot(p.xz, _SnowVeil.yz) - _SnowVeilRun.x, b = dot(p.xz, float2(-_SnowVeil.z, _SnowVeil.y)), h = p.y + _SnowVeilRun.y; h += 0.12 * a;
            float n = 0.65 * SnowNoise(float3(a / (2.5 * size), h / size, b / (1.5 * size)) + 17.0 * k) + 0.35 * SnowNoise(float3(a / size, h / (0.35 * size), b / (0.6 * size)) + 31.0 * k);
            tau += through * lerp(0.55, 1.45, smoothstep(0.2, 0.8, n));
        }
    }
    x = lerp(_SnowVeilLight.rgb, x, exp(-_SnowVeil.x * tau));
    // the flakes of the middle distance, too small to be seen one by one: light streaks along the wind, wide enough that temporal anti-aliasing keeps them
    static const float3 off = float3(70.0, 36.0, 18.0); float much = smoothstep(0.15, 0.9, _SnowVeil.w);
    [unroll] for (int j = 0; j < 3; j++)
    {
        float before = saturate((m - off[j]) / (0.35 * off[j])) * much;
        [branch] if (before > 0.0)
        {
            float3 p = eye + d * off[j]; float size = 0.0085 * off[j], a = dot(p.xz, _SnowVeil.yz) - _SnowVeilRun.x, b = dot(p.xz, float2(-_SnowVeil.z, _SnowVeil.y)), h = p.y + _SnowVeilRun.y + 0.10 * a;
            float n = SnowNoise(float3(a / (2.4 * size), h / size, b / (2.4 * size)) + 53.0 * j), g = SnowNoise(float3(a / (13.0 * size), h / (8.0 * size), b / (13.0 * size)) + 11.0 * j);
            x = lerp(x, 1.7 * _SnowVeilLight.rgb, 0.55 * before * smoothstep(0.50, 0.95, n) * smoothstep(0.15, 0.70, g));
        }
    }
    return x;
}

// ---- the march ----
float4 _SkyRainArea;                // xy world km of the source map's corner, z its size
#define CL_RAINS 4                  // what falls out of the low clouds, the high, the middle ones, the storm
static const int CL_RAIN_OF[CL_LAYERS] = { 0, 0, 0, 2, 2, 3, 1, 1 };
float4 _SkyFallL[CL_LAYERS];        // per deck: x how willing to rain, z extra ice threshold (1 or 0.35), w ice height
float4 _SkyFallG[CL_RAINS];         // per rain: x 1 = there may be some, y virga length (km, 0 = reaches the ground), z base of its clouds (km)
float4 _SkyFallD[CL_RAINS];         // xy km the rain is carried per km it falls, zw axis of the layer's wind (the noise is laid along it)
float4 _SkyFallN[2 * CL_RAINS];     // noise phases, 2 per rain: curtain xy, gust xy; patch xy, wisp xy
float4 _SkyRainFall;                // phases of the falling: over 17, 8.1, 6.5 km; w evaporation
float4 _SkyRainLook;                // x strength, y snow patchiness, z flurry scale, w how readily a cloud rains 0..1 (PRECIP_COVERAGE)
Texture2D<float4> _SkyRainMap;      // how much falls 0..1, per rain
float4 _PrWeatherArea;              // xy world km of the weather grid's corner, z its size
Texture2D<float4> _PrWeather;       // x how much the weather lets a layer rain 0..1, y temperature at sea level (deg C)

struct SkyFalling { float rain, snow, source; };

// How much falls out of layer k above rel, from the cloud itself.
float SkyRainSource(float2 rel, int k)
{
    float s = 0.0;
    ClLayer l = ClGet(k);
    [branch] if (_SkyFallL[k].x > 0.0 && ClActive(l) && _SkyCloudLight.w > 0.5)
    {
        bool ice = _SkyFallL[k].z < 1.0;
        float rho = ClField(rel, l.base + l.thick * _SkyFallL[k].w, 0.0, l).x;
        float threshold = lerp(0.90, 0.06, _SkyRainLook.w) * _SkyFallL[k].z;
        s = _SkyFallL[k].x * smoothstep(threshold, threshold + (ice ? 0.36 : 0.85), rho);
    }
    return s;
}
// outside 0..1: seen by someone who stands in the dry, where shafts stand out one by one
SkyFalling SkyFallingAt(float2 rel, float h, float outside = 0.0)
{
    SkyFalling o = (SkyFalling)0;
    float2 corner = _SkyRainArea.xy - _SkyWorld.xy;
    float snow = 1.0 - smoothstep(-1.0, 2.0, _PrWeather.SampleLevel(sky_linear_clamp_sampler, (rel + _SkyWorld.xy - _PrWeatherArea.xy) / _PrWeatherArea.z, 0.0).y - 6.5 * h);
    [loop] for (int k = 0; k < CL_RAINS; k++)
    {
        float4 L = _SkyFallG[k], D = _SkyFallD[k];
        float base = L.z, depth = base - h;
        [branch] if (L.x > 0.0 && depth > 0.0 && h >= 0.002)
        {
            float survival = exp(-depth * (0.035 + 0.24 * _SkyRainFall.w));
            if (L.y > 0.0) { float len = min(max(0.10, L.y), base * 0.88); survival *= 1.0 - smoothstep(len * 0.12, len, depth); }
            float2 from = rel - D.xy * depth;
#ifdef SKY_PRECIP_REFERENCE
            float anchor = 0.0;
            [loop] for (int j = 0; j < CL_LAYERS; j++) if (CL_RAIN_OF[j] == k) anchor = max(anchor, SkyRainSource(from, j));
#else
            float anchor = _SkyRainMap.SampleLevel(sky_linear_clamp_sampler, (from - corner) / _SkyRainArea.z, 0.0)[k];
#endif
            [branch] if (anchor * survival >= 0.001)
            {
                float attach = smoothstep(0.0, min(0.18, base * 0.32), depth), amount = anchor * survival * _SkyRainLook.x;
                float2 flow = float2(dot(rel, D.zw), dot(rel, float2(-D.w, D.z)));
                float4 n0 = _SkyFallN[k * 2], n1 = _SkyFallN[k * 2 + 1];
                float2 q = flow / 4.8 + n0.xy;
                float shaft = ClNoise(float3(q.x, h / 17.0 + _SkyRainFall.x, q.y)).r;
                float curtain = lerp(lerp(0.36, 1.35, smoothstep(0.20, 0.84, shaft)), lerp(0.10, 2.10, smoothstep(0.34, 0.66, shaft)), outside);
                o.rain += amount * attach * curtain * (1.0 - snow) * 0.32;
                [branch] if (snow > 0.001)
                {
                    // showers apart from each other, with gusts and tilted filaments
                    float inv = 1.0 / max(0.2, _SkyRainLook.z);
                    q = flow * inv / 14.0 + n0.zw;
                    float2 bend = (ClNoise(float3(q.x, h / 8.0, q.y)).rg - 0.5) * (1.7 + depth * 0.85);
                    q = (flow * inv + bend) / 6.8 + n1.xy;
                    float patches = ClNoise(float3(q.x, (h + 0.15 * depth) / 8.1 + _SkyRainFall.y, q.y)).r;
                    q = (flow * inv + bend) / 2.2 + n1.zw;
                    float wisps = ClNoise(float3(q.x, h / 6.5 + _SkyRainFall.z, q.y)).g;
                    float broken = lerp(1.0, smoothstep(0.36, 0.65, patches) * (0.35 + 0.65 * smoothstep(0.22, 0.80, wisps)), _SkyRainLook.y);
                    o.snow += amount * smoothstep(0.0, min(0.70, base * 0.5), depth) * snow * broken * 0.205;
                }
                o.source = max(o.source, anchor);
            }
        }
    }
    return o;
}

float3 SkyRainFill(float3 s)
{
    float2 h = length(s.xz) > 0.001 ? normalize(s.xz) : float2(0.0, 1.0);
    return 0.42 * SkyAir(normalize(float3(-h.x, 0.82, -h.y))) + 0.29 * SkyAir(normalize(float3(-h.y, 1.28, h.x))) + 0.29 * SkyAir(normalize(float3(h.y, 1.28, -h.x)));
}

// eye: altitude of the camera; origin: the camera minus the main camera (km). jitter 0..1. cloudT, cloudKm: the clouds on this ray.
void SkyPrecipMarch(float3 d, float eye, float2 origin, float maxKm, float jitter, float cloudT, float cloudKm, out float3 radiance, out float transmittance, out float3 sunOnRain)
{
    const int N = 20;
    float3 L = 0.0, W = 0.0;
    float T = 1.0, top = 0.0;
    [unroll] for (int k = 0; k < CL_RAINS; k++) if (_SkyFallG[k].x > 0.0) top = max(top, _SkyFallG[k].z);
    float2 ab = top > 0.0 ? ClInterval(eye, d.y, 0.0, top, min(maxKm, SKY_RAIN_KM)) : 0.0;
    float len = ab.y - ab.x;
    [branch] if (len > 0.001)
    {
        float3 s = _SkySun.xyz, moon = _SkyMoon.xyz, ro = float3(0.0, eye, 0.0);
        float mu = clamp(dot(d, s), -1.0, 1.0), rainPhase = SkyRainPhase(mu), snowPhase = 0.58 * SkyHG(mu, 0.30) + 0.42 / (4.0 * SKY_PI);
        bool down = d.y < SkyHorizon(eye);
        float3 totalT = SkyLightT(eye, d.y), skyFill = SkyRainFill(s), air = SkyAir(normalize(float3(d.x, max(d.y, 0.0), d.z)));
        float jit = (jitter - 0.5) * 0.18, edge = (frac(jitter * 7.0 + 0.37) - 0.5) * 0.84;
        float3 p = ro + d * ab.x;
        float outside = 1.0 - saturate(4.0 * (_SkyRain.x + _SkyRain.y));
        SkyFalling prev = SkyFallingAt(p.xz + origin, SkyAltitude(p), outside);
        [loop] for (int i = 0; i < N && T >= 0.008; i++)
        {
            float a = i == 0 ? 0.0 : (i + edge) / N, b = i == N - 1 ? 1.0 : (i + 1 + edge) / N;
            float t0 = ab.x + len * (0.45 * a + 0.55 * a * a), t1 = ab.x + len * (0.45 * b + 0.55 * b * b), ds = t1 - t0;
            p = ro + d * t1;
            SkyFalling next = SkyFallingAt(p.xz + origin, SkyAltitude(p), outside);
            float rain = 0.5 * (prev.rain + next.rain), snow = 0.5 * (prev.snow + next.snow), source = 0.5 * (prev.source + next.source);
            prev = next;
            float mid = lerp(t0, t1, 0.5 + jit);
            float sigma = (rain + snow) * lerp(1.0, cloudT, smoothstep(cloudKm - 0.5, cloudKm + 0.5, mid)) * (1.0 - smoothstep(SKY_RAIN_KM * 0.75, SKY_RAIN_KM, mid));
            [branch] if (sigma > 0.0001)
            {
                float tr = exp(-sigma * ds), w = T * (1.0 - tr);
                p = ro + d * mid;
                float3 up = SkyUp(p);
                float h = max(0.002, SkyAltitude(p)), sy = dot(up, s), frozen = snow / max(rain + snow, 1e-6);
                float3 direct = SKY_SUN_POWER * SkyLightT(h, sy) * lerp(0.72, 0.12, source);
                float3 light = direct * lerp(rainPhase, snowPhase, frozen) * lerp(0.66, 0.55, frozen)
                    + SKY_SUN_POWER * SkyIndirect(h, sy) * lerp(0.35, 0.20, frozen) + skyFill * lerp(0.12, 0.09, frozen);
                float under = outside * smoothstep(0.05, 0.6, source);      // under its cloud a shaft, and the air in front of it, is darker than the sky beside it
                light *= 1.0 - 0.72 * under;
                float3 world = float3(p.x + origin.x + _SkyWorld.x, h, p.z + origin.y + _SkyWorld.y);
                light += SkyLightningGlow(world) * 0.20 + SkyLightningGround(world) * 0.65;
                light += float3(0.000035, 0.000060, 0.00010) * (1.0 + 4.0 * max(0.0, dot(up, moon)) * _SkyMoon.w);
                float localMu = ((SKY_R + eye) * d.y + mid) / (SKY_R + h);
                float3 viewT = down ? 1.0 : saturate(totalT / max(1e-7, SkyLightT(h, localMu)));
                L += w * (light * viewT + air * (1.0 - 0.5 * under) * saturate((1.0 - viewT) / max(1e-5, 1.0 - totalT)));
                W += w * (1.0 - frozen) * direct * viewT;
                T *= tr;
            }
        }
    }
    // the whole-sky flash lies in front of the rain: SkyLightningAll has added it behind
    radiance = L + (1.0 - T) * (_SkyFlashB.y > 0.0005 ? SkyFlashWide(d, maxKm) : 0.0); transmittance = T; sunOnRain = W;
}
void SkyPrecipAlong(float3 d, float maxKm, float jitter, out float3 radiance, out float3 transmittance)
{
    float T; float3 sun;
    SkyPrecipMarch(d, _SkyWorld.z, 0.0, maxKm, jitter, 1.0, 1e4, radiance, T, sun);
    transmittance = T;
}
#endif
