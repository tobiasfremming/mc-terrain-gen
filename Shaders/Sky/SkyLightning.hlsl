// Lightning of the V10 sky: the flash in the cloud, the air and the bolt below it (ShadertoyV9_9/Image.glsl 1023-1258). Scripts/Sky/SkyLightning.cs
// makes the event and its path once per strike and sets the globals; between strikes everything here is a test and a return.
// Radiance before exposure. World positions: xz world km, y altitude km (as SkyCloudSunT). d: view ray from the camera at _SkyWorld.
//
//   SkyLightningAll(d, maxKm, cloudT, cloudKm, pixel)   for the composite, at full resolution: bolt, lit air, whole-sky flash AND the glow of the clouds.
//   SkyLightningSky(d, maxKm, cloudT)                   the same without the clouds' glow, for who has no cloud distance.
//   SkyLightningGlow(p)                                 light inside the cloud at a point. For a march; the cloud picture is made over several frames,
//                                                       a flash is over in three: use SkyLightningAll's glow there and leave the march dark, not both.
//   SkyLightningGround(p)                               light on a surface at p (multiply by albedo). At the camera: _SkyFlash.rgb.
#ifndef MC_SKY_LIGHTNING_INCLUDED
#define MC_SKY_LIGHTNING_INCLUDED
#include "SkyCloudDensity.hlsl"

#define SKY_BOLT_MAIN 32        // segments of the main channel, then 6 branches of 9
#define SKY_BOLT_BRANCHES 6
#define SKY_BOLT_TWIGS 9
#define SKY_BOLT_POINTS 93      // 33 + 6 * 10
float4 _SkyFlash;               // rgb light on the ground at the camera (radiance x albedo), w power now; 0 between strikes
float4 _SkyFlashA;              // xy strike's place (world km), z cloud base, w core altitude
float4 _SkyFlashB;              // x power, y whole-sky power, z radius of the glow, w 1 when a bolt leaves the cloud
float4 _SkyFlashC;              // xy buried source (world km), zw the upper one
float4 _SkyFlashD;              // x how far the bolt has come 0..1, y its power, z altitude of the upper source, w pixel of the main camera (rad)
float4 _SkyFlashE;              // gains: cloud glow, air glow, whole sky, bolt
float4 _SkyFlashF;              // the part of the view the bolt is in, towards its foot: x, y to the side, z, w up, as tangents
float4 _SkyFlashG;              // x how far the channel has cooled, y 1: F holds, zw the way to its foot
float4 _SkyFlashH;              // x what is left of the branches, y 1 while the leader comes down, z s since this stroke began, w which one it is
float4 _SkyBolt[SKY_BOLT_POINTS];   // xyz km from the point at sea level under the camera, w how far along the strike
// The camera that looks: world x, z and altitude, km. _SkyWorld is the main one, to which the bolt's points belong.
#ifndef SKY_FLASH_EYE
#define SKY_FLASH_EYE _SkyWorld.xyz
#endif

float SkyFlashKernel(float3 p, float3 source, float radius)
{
    float3 q = (p - source) / max(0.2, radius);
    float r2 = dot(q, q);
    return 0.76 * exp(-r2 * 1.70) + 0.24 * exp(-r2 * 0.40) / (1.0 + r2 * 0.65);
}
float3 SkyFlashExit() { return float3(_SkyFlashA.x, max(0.02, _SkyFlashA.z - 0.025), _SkyFlashA.y); }

float3 SkyLightningGlow(float3 pWorldKm)
{
    float3 c = 0.0;
    [branch] if (_SkyFlashB.x > 0.0001)
    {
        float r = _SkyFlashB.z;
        float broad = SkyFlashKernel(pWorldKm, float3(_SkyFlashC.x, _SkyFlashA.w, _SkyFlashC.y), r * 1.05);
        float upper = SkyFlashKernel(pWorldKm, float3(_SkyFlashC.z, _SkyFlashD.z, _SkyFlashC.w), r * 0.86);
        float leaving = SkyFlashKernel(pWorldKm, SkyFlashExit(), r * 0.65) * _SkyFlashB.w;
        c = _SkyFlashB.x * _SkyFlashE.x * float3(0.69, 0.83, 1.0) * (broad * 0.68 + upper * 0.40 + leaving * 0.18)
            + _SkyFlashB.y * _SkyFlashE.z * float3(0.0015, 0.0019, 0.0026);
    }
    return c;
}
float3 SkyLightningGround(float3 pWorldKm)
{
    float3 c = 0.0;
    [branch] if (_SkyFlashB.x > 0.0001)
    {
        float2 off = pWorldKm.xz - _SkyFlashA.xy;
        float spread = 5.0 + _SkyFlashA.z, k = 1.0 / (1.0 + dot(off, off) / (spread * spread));
        float near = SkyFlashKernel(pWorldKm, SkyFlashExit(), _SkyFlashB.z * 1.8);
        c = _SkyFlashB.x * _SkyFlashE.y * float3(0.66, 0.78, 1.0) * (0.018 * k + 0.072 * near * _SkyFlashB.w)
            + _SkyFlashB.y * _SkyFlashE.z * float3(0.0024, 0.0028, 0.0035);
    }
    return c;
}

// ---- the bolt ----
float SkyBoltBeam(float2 hit, float pixel, float radius)
{
    float aa = max(0.00025, hit.y * pixel * 0.47), w = radius + aa;
    return exp(-hit.x * hit.x / max(1e-8, 2.0 * w * w)) * min(1.0, radius / max(w, 0.00025));
}
void SkyBoltSegment(float3 ro, float3 d, float3 a, float3 b, float pixel, float limit, float radius, float gain, inout float4 peaks)
{
    float3 v = b - a, w = a - ro;
    float vv = max(1e-8, dot(v, v)), dv = dot(d, v), dw = dot(d, w), vw = dot(v, w);
    float u = saturate((dv * dw - vw) / max(1e-7, vv - dv * dv));
    float t = clamp(dot(d, w + u * v), 0.0, limit);
    u = saturate(dot(v, ro + d * t - a) / vv);
    t = clamp(dot(d, w + u * v), 0.0, limit);
    float2 hit = float2(length(ro + d * t - a - u * v), t);
    float dh = _SkyFlashA.z - SkyAltitude(ro + d * hit.y);
    float clip = hit.y <= 0.001 || hit.y >= limit - 0.001 ? 0.0 : smoothstep(0.0, max(0.005, hit.y * pixel * 0.8), dh);
    float core = SkyBoltBeam(hit, pixel, radius) * gain * clip, glow = SkyBoltBeam(hit, pixel, radius * 5.8 + 0.008) * gain * clip;
    if (core > peaks.x) peaks.xy = float2(core, hit.y);
    if (glow > peaks.z) peaks.zw = float2(glow, hit.y);
}
float SkyBoltVisibility(float3 d, float depth)
{
    float tau = 0.0;
    [loop] for (int k = 0; k < CL_LAYERS; k++)
    {
        ClLayer l = ClGet(k);
        float2 ab = ClActive(l) && _SkyCloudLight.w > 0.5 ? ClInterval(SKY_FLASH_EYE.z, d.y, l.base, l.base + l.thick, min(depth, l.range)) : 0.0;
        float ds = (ab.y - ab.x) / 16.0;
        [loop] for (int j = 0; j < 16 && ds > 0.0 && tau < 14.0; j++)
        {
            float t = ab.x + (j + 0.5) * ds;
            float3 p = float3(0.0, SKY_FLASH_EYE.z, 0.0) + d * t;
            tau += ClField(p.xz + SKY_FLASH_EYE.xy - _SkyWorld.xy, SkyAltitude(p), 0.60, l).x * ds * ClFade(l, t);
        }
    }
    return tau >= 14.0 ? 0.0 : exp(-tau);
}
// Life along the channel: the leader is brightest at its tip; later the light ripples, and breaks up as it cools
float SkyBoltLife(float w, float come)
{
    if (_SkyFlashH.y > 0.5) return 0.30 + 1.9 * exp(-14.0 * max(0.0, come - w));
    float ripple = sin(w * 41.0 + _SkyFlashH.z * 60.0 + _SkyFlashH.w * 2.0) * sin(w * 17.0 - _SkyFlashH.z * 37.0 + _SkyFlashA.x * 9.0);
    return 1.0 + ripple * lerp(0.22, 0.75, _SkyFlashG.x);
}
float3 SkyBolt(float3 d, float pixel, float limit)
{
    float3 c = 0.0, ro = float3(SKY_FLASH_EYE.x - _SkyWorld.x, SKY_FLASH_EYE.z, SKY_FLASH_EYE.y - _SkyWorld.y);
    // the channel glows on for half a second: do not look for it where it is not (another camera than the main one looks everywhere)
    [branch] if (_SkyFlashG.y > 0.5 && dot(abs(SKY_FLASH_EYE - _SkyWorld.xyz), 1.0) < 1e-4)
    {
        float ahead = dot(d.xz, _SkyFlashG.zw); float2 q = float2(d.x * _SkyFlashG.w - d.z * _SkyFlashG.z, d.y);
        if (ahead <= 0.0 || any(q < _SkyFlashF.xz * ahead) || any(q > _SkyFlashF.yw * ahead)) return 0.0;
    }
    float2 at = _SkyFlashA.xy - _SkyWorld.xy;
    float base = _SkyFlashA.z;
    float3 center = float3(at.x, base * 0.5 - dot(at, at) / (2.0 * SKY_R), at.y) - ro;
    float range = length(center), angular = clamp((base * 1.5 + 2.0) / max(range, 1.0), 0.12, 0.85);
    [branch] if (_SkyFlashB.w > 0.5 && _SkyFlashD.y > 0.001 && limit > 0.0 && dot(d, center) >= range * cos(angular))
    {
        float4 peaks = 0.0;
        float come = _SkyFlashD.x;
        int i;
        [loop] for (i = 0; i < SKY_BOLT_MAIN; i++)
        {
            float4 a = _SkyBolt[i], b = _SkyBolt[i + 1];
            if (come <= a.w) break;
            SkyBoltSegment(ro, d, a.xyz, lerp(a.xyz, b.xyz, saturate((come - a.w) / (b.w - a.w))), pixel, limit, 0.0062 * lerp(1.0, 0.68, a.w), SkyBoltLife(a.w, come), peaks);
        }
        [loop] for (i = 0; i < SKY_BOLT_BRANCHES * SKY_BOLT_TWIGS; i++)
        {
            int j = i % SKY_BOLT_TWIGS, n = SKY_BOLT_MAIN + 1 + (i / SKY_BOLT_TWIGS) * (SKY_BOLT_TWIGS + 1) + j;
            float4 a = _SkyBolt[n], b = _SkyBolt[n + 1];
            float t = (j + 1.0) / SKY_BOLT_TWIGS;
            [branch] if (b.w <= come && _SkyFlashH.x > 0.01) SkyBoltSegment(ro, d, a.xyz, b.xyz, pixel, limit, 0.0036 * lerp(1.0, 0.20, t), 0.70 * lerp(1.0, 0.35, t) * _SkyFlashH.x * SkyBoltLife(b.w, come), peaks);
        }
        [branch] if (max(peaks.x, peaks.z) >= 0.00002)
        {
            float seen = SkyBoltVisibility(d, peaks.x > 0.00002 ? peaks.y : peaks.w);
            c = _SkyFlashD.y * _SkyFlashE.w * seen * (peaks.x * lerp(float3(15.0, 19.0, 25.0), float3(24.0, 12.5, 5.5), _SkyFlashG.x) + peaks.z * lerp(float3(0.75, 1.10, 2.0), float3(1.5, 0.75, 0.35), _SkyFlashG.x));
        }
    }
    return c;
}

// ---- the air ----
float3 SkyFlashAir(float3 d, float limit, float cloudKm, float cloudT)
{
    float3 light = 0.0, T = 1.0, ro = float3(0.0, SKY_FLASH_EYE.z, 0.0);
    float end = min(limit, 72.0);
    float3 source = float3(_SkyFlashC.x - SKY_FLASH_EYE.x, _SkyFlashA.w, _SkyFlashC.y - SKY_FLASH_EYE.y);
    source.y -= dot(source.xz, source.xz) / (2.0 * SKY_R);
    [loop] for (int i = 0; i < 12 && end > 0.01; i++)
    {
        float a = i / 12.0, b = (i + 1) / 12.0, t0 = end * a * a, t1 = end * b * b, t = 0.5 * (t0 + t1), ds = t1 - t0;
        float3 p = ro + d * t, delta = source - p;
        float h = max(0.0, SkyAltitude(p)), r2 = dot(delta, delta), mu = clamp(dot(d, delta) * rsqrt(max(0.001, r2)), -1.0, 1.0);
        float phaseR = 0.0596831 * (1.0 + mu * mu), phaseM = 0.0795775 * (1.0 - 0.42 * 0.42) / pow(max(0.12, 1.0 + 0.42 * 0.42 - 0.84 * mu), 1.5);
        float rhoR = exp(-h / 8.0), rhoM = exp(-h / 2.0);
        float3 sigma = SKY_BETA_R * rhoR * phaseR + SKY_BETA_M * rhoM * phaseM * 1.5, tr = exp(-(SKY_BETA_R * rhoR + SKY_EXT_M * rhoM * 1.5) * ds);
        float leak = 1.0 / (1.0 + r2 / 48.0), cloudVis = lerp(1.0, cloudT, smoothstep(cloudKm - 1.5, cloudKm + 1.5, t));
        light += T * sigma * float3(0.74, 0.86, 1.0) * (leak * 0.48) * ds * sqrt(tr) * cloudVis;
        T *= tr;
    }
    return _SkyFlashB.x * _SkyFlashE.y * light;
}
// The faint light of the whole hemisphere, also when the storm is behind the camera.
float3 SkyFlashWide(float3 d, float limit)
{
    float3 to = normalize(float3(_SkyFlashC.x - SKY_FLASH_EYE.x, _SkyFlashA.w - SKY_FLASH_EYE.z, _SkyFlashC.y - SKY_FLASH_EYE.y));
    float facing = 0.5 + 0.5 * dot(d, to), skyFactor = 0.70 + 0.22 * (1.0 - max(0.0, d.y)), airPath = 1.0 - exp(-max(0.0, limit) / 7.0);
    return _SkyFlashB.y * _SkyFlashE.z * float3(0.65, 0.79, 1.0) * (0.0032 + 0.0025 * facing * facing) * skyFactor * airPath;
}

// limit: km to what the ray hits (large for the sky). cloudT, cloudKm: _SkyCloudData. pixel: angle between two pixels (rad).
float3 SkyLightningAll(float3 d, float maxKm, float cloudT, float cloudKm, float pixel)
{
    float3 c = 0.0;
    [branch] if (max(_SkyFlashB.x, _SkyFlashD.y) > 0.001)
    {
        c = SkyBolt(d, pixel, maxKm);
        [branch] if (_SkyFlashB.x > 0.0001) c += SkyFlashAir(d, maxKm, cloudKm, cloudT) + SkyFlashWide(d, maxKm);
        [branch] if (cloudT < 0.999 && _SkyFlashB.x > 0.0001)
        {
            // the cloud's own light, at the depth it is seen
            float3 p = float3(0.0, SKY_FLASH_EYE.z, 0.0) + d * cloudKm;
            float h = SkyAltitude(p);
            bool down = d.y < SkyHorizon(SKY_FLASH_EYE.z);
            float mu = ((SKY_R + SKY_FLASH_EYE.z) * d.y + cloudKm) / (SKY_R + h);
            float3 a = SkyLightT(SKY_FLASH_EYE.z, down ? -d.y : d.y), b = SkyLightT(h, down ? -mu : mu);
            c += (1.0 - cloudT) * SkyLightningGlow(float3(p.x + SKY_FLASH_EYE.x, h, p.z + SKY_FLASH_EYE.y)) * (down ? saturate(b / max(1e-7, a)) : saturate(a / max(1e-7, b)));
        }
    }
    return c;
}
float3 SkyLightningSky(float3 d, float maxKm, float cloudT)
{
    float3 c = 0.0;
    [branch] if (max(_SkyFlashB.x, _SkyFlashD.y) > 0.001)
    {
        float cloudKm = max(0.0, ClRoots(SKY_FLASH_EYE.z, d.y, _SkyFlashA.z).y);
        c = SkyBolt(d, _SkyFlashD.w, maxKm) + SkyFlashAir(d, maxKm, cloudKm, cloudT) + SkyFlashWide(d, maxKm);
    }
    return c;
}
#endif
