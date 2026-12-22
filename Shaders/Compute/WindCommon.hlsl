// The wind field (grass-ghost Task 4; Scripts/Wind/WIND.md). Ghost of Tsushima's model (Rockenbeck, GDC 2021 "Blowing
// from the West"): Vector + Noise + Vorticles + Displacement. WindField.cs runs Shaders/Compute/WindField.compute every
// frame into a camera-centred texture and publishes it as shader globals; this file is how shaders read them.
//
//   _WindTex / _WindTexPrev            RGBAHalf  rg horizontal wind (m/s, world x / z), b gust 0..1, a unused
//   _WindOrigin / _WindOriginPrev      xy world x/z of _WindTex's min corner, z texel size (m), w extent (m);
//                                      w = 0 means no WindField is running: every sample is zero
//   _WindInteract / _WindInteractPrev  RGBAHalf  rg the grass spring's tip push (blade heights, world x / z): an
//                                      underdamped spring per texel whose rest point is the wind lean (WindLeanPush of
//                                      the wind texture) + the trample, so gusts overshoot and settle; ba its velocity (/ s)
//   _WindInteractOrigin / ...Prev      the same layout as _WindOrigin for the interaction textures: a finer, smaller
//                                      grid (default 256^2 over 64 m, 0.25 m texels) so a 1 m trample is resolved
//   _WindGlobal                        xy the global vector (m/s, x strengthScale), z globalSpeed (m/s), w wind time (s)
//   _WindGrass                         x leanMax (rad), y 1 / leanU0^2, z 1 / leanU0 (s/m), w unused (WindSettings, Grass response)
//   _WindGrassBob                      x bobHz, y bobAmp, z bobWindAmp (blade heights), w flutterHz
//   _WindGrassFlutter                  x flutterAmp, y flutterGustAmp (blade heights), z flutterTwist (rad / blade height), w 0
//   _WindFine / _WindFinePrev          per-blade fine noise: x 1 / fineNoiseScale (1/m), y fineNoiseAmp (blade heights),
//                                      zw the scroll offset (noise cells, wrapped by the noise's 256-cell period)
//   _WindSwayTime                      x the wind clock mod 256 s (GRASS_SWAY_PERIOD) this frame, y last frame's (same
//                                      wrap; MotionVectors), zw 0: the grass bob/flutter clock (float-exact at any age)
//   _WindVorticles (StructuredBuffer<WindVorticle>, _WindVorticleCount slots; a slot is dead when age >= life;
//                  not declared here: a user declares StructuredBuffer<WindVorticle> _WindVorticles itself)
// Wind samples fade over the last 8 texels (WindEdgeFade) to the global vector; the grass hands over from the spring to
// the direct lean over the interaction texture's last 32 texels (WindGrassPush), so nothing clamps outward past the field.
//
// The Prev variants are last frame's (ping-pong), for the MotionVectors pass.
// Plain HLSL (no URP macros): included by Grass.shader and by compute shaders (WindField.compute, the gust particles).
// With a WindSystem in the scene (Scripts/WindSystem) the global vector is the layered wind at the viewer, and past the
// texture's edge WindSample returns the layered wind there (WindBase.hlsl). Compute shaders that bind their textures by hand
// define WIND_NO_BASE and keep the global vector.
#ifndef MC_WIND_COMMON_INCLUDED
#define MC_WIND_COMMON_INCLUDED

#define WIND_MAX_VORTICLES 256
#define WIND_SPRING_BLEND_TEXELS 32.0   // the grass spring hands over to the direct lean over this many edge texels (8 m of 64)
#define WIND_FINE_PERIOD 256            // WindFineNoise repeats every 256 cells (so its scroll offset can wrap)

#define WIND_KIND_VORTEX 0
#define WIND_KIND_GUST 1
#define WIND_KIND_BLAST 2

// 48 bytes; mirrors WindField.Vorticle (C#).
struct WindVorticle
{
    float3 pos;        // world centre
    float radius;      // m
    float3 axisOrDir;  // vortex: spin axis (up = counter-clockwise seen from above); gust: travel/push direction; blast: unused
    float strength;    // m/s at the strongest point
    float life;        // s
    float age;         // s; dead once age >= life
    int kind;          // WIND_KIND_*
    float pad;
};

#ifndef WIND_NO_GLOBALS
Texture2D<float4> _WindTex;
Texture2D<float4> _WindTexPrev;
Texture2D<float4> _WindInteract;
Texture2D<float4> _WindInteractPrev;
SamplerState s_wind_linear_clamp_sampler;
float4 _WindOrigin;
float4 _WindOriginPrev;
float4 _WindInteractOrigin;
float4 _WindInteractOriginPrev;
float4 _WindGlobal;
float4 _WindGrass;         // x leanMax (rad), y 1 / U0^2, z 1 / U0 (0 when unset: no lean, no motion)
float4 _WindGrassBob;      // x bobHz, y bobAmp, z bobWindAmp, w flutterHz
float4 _WindGrassFlutter;  // x flutterAmp, y flutterGustAmp, z flutterTwist, w unused
float4 _WindFine;          // x 1 / scale, y amp, zw offset (cells)
float4 _WindFinePrev;      // last frame's _WindFine (the MotionVectors pass)
float4 _WindSwayTime;      // x wind time mod GRASS_SWAY_PERIOD now, y last frame's (both wrapped the same way)
#ifndef WIND_NO_BASE
#define WIND_BASE_SAMPLER s_wind_linear_clamp_sampler
#include "WindBase.hlsl"
#endif
#endif

// --- grass lean from the absolute wind speed (look pass 1, research section 7): drag ~ U^2 at low speed, saturating once
// the plant reconfigures, so calm air barely leans the grass and only strong wind lays it over.
//   lean = leanMax x (1 - exp(-U^2 / U0^2))      (65 deg, U0 = 8 m/s: 2 m/s -> 0.069 rad, 4 -> 0.25, 12 -> 1.02)
float WindLeanRad(float U, float leanMaxRad, float invU0sq)
{
    return leanMaxRad * (1.0 - exp(-U * U * invU0sq));
}

// The horizontal tip push (blade heights, world x / z) that leans an upright blade by WindLeanRad: GrassControlPoints
// adds push x h to the tip control point p3 = root + up h, so the root-to-tip chord turns by atan(push): push = tan(lean).
// (It keeps that angle through the length fix, which scales every point about the root.)
float2 WindLeanPush(float2 windXZ, float leanMaxRad, float invU0sq)
{
    float U = length(windXZ);
    if (U < 1e-4) return float2(0.0, 0.0);
    return windXZ * (tan(WindLeanRad(U, leanMaxRad, invU0sq)) / U);
}

float2 WindUv(float3 worldPos, float4 origin)
{
    return (worldPos.xz - origin.xy) / max(origin.w, 1e-3);
}

// 0 at the outermost texel centre .. 1 from 'texels' texels in: a world-space smoothstep on the distance to the edge.
float WindEdgeFadeTexels(float3 worldPos, float4 origin, float texels)
{
    float2 lo = worldPos.xz - origin.xy;
    float2 d2 = min(lo, origin.w - lo);
    return smoothstep(0.5 * origin.z, texels * origin.z, min(d2.x, d2.y));
}

// 1 inside the texture, 0 from its outermost texel centre outward: a world-space smoothstep over the last 8 texels
// (wind: 10 m of 160; interaction: 2 m of 64), so the field fades out instead of clamping its edge texel outward.
float WindEdgeFade(float3 worldPos, float4 origin)
{
    return WindEdgeFadeTexels(worldPos, origin, 8.0);
}

// 0 .. 1 envelope over a vorticle's life: fades in and out over min(life / 4, 1.5 s).
float WindVorticleEnvelope(WindVorticle v)
{
    if (v.life <= 0.0 || v.age >= v.life || v.age < 0.0) return 0.0;
    float f = min(v.life * 0.25, 1.5);
    return smoothstep(0.0, f, v.age) * smoothstep(0.0, f, v.life - v.age);
}

// One vorticle's horizontal wind (m/s, world x / z) at world x/z. u = distance / radius; the body falloff is (1 - u^2)^2.
//   vortex: tangential, u (1 - u^2)^2 x 3.5 (0 at the eye, peak strength at u = 0.45)
//   gust:   along axisOrDir, (1 - u^2)^2 (peak at the centre)
//   blast:  radial outward, the vortex profile
float2 WindVorticleVelocity(WindVorticle v, float2 xz)
{
    float env = WindVorticleEnvelope(v);
    float2 to = xz - v.pos.xz;
    float d = length(to);
    float r = max(v.radius, 1e-3);
    float u = d / r;
    if (env <= 0.0 || u >= 1.0) return 0.0;
    float body = (1.0 - u * u);
    body *= body;
    float s = v.strength * env;
    float2 dir = d > 1e-4 ? to / d : float2(0.0, 0.0);
    if (v.kind == WIND_KIND_GUST)
    {
        float2 g = v.axisOrDir.xz;
        float gl = length(g);
        return gl > 1e-5 ? g / gl * (s * body) : float2(0.0, 0.0);
    }
    float ring = u * body * 3.5;
    if (v.kind == WIND_KIND_BLAST) return dir * (s * ring);
    // vortex: cross(axis, to) in the horizontal plane; the axis' y sign picks the spin
    float spin = v.axisOrDir.y >= 0.0 ? 1.0 : -1.0;
    return float2(-dir.y, dir.x) * (spin * s * ring);
}

#ifndef WIND_NO_GLOBALS
float4 WindSampleTex(Texture2D<float4> tex, float4 origin, float3 worldPos)
{
    if (origin.w <= 0.0) return 0.0;
    return tex.SampleLevel(s_wind_linear_clamp_sampler, WindUv(worldPos, origin), 0.0);
}

// The wind without noise, past the texture's edge.
float2 WindFar(float3 worldPos)
{
#ifndef WIND_NO_BASE
    // no branch: FXC orders the blade position's maths differently per pass around one, and depth priming (ZTest Equal) needs it
    // identical (Tools~/ShaderParity). x is 0 or 1.
    return lerp(_WindGlobal.xy, WindBaseSample(worldPos.xz).xy, _WindBaseParams.x);
#else
    return _WindGlobal.xy;
#endif
}

// xyz wind in world space (m/s, horizontal: y = 0), w gust 0..1. Past the texture's edge: WindFar, no gust.
float4 WindSample(float3 worldPos)
{
    if (_WindOrigin.w <= 0.0) return 0.0;
    float4 w = WindSampleTex(_WindTex, _WindOrigin, worldPos);
    float f = WindEdgeFade(worldPos, _WindOrigin);
    float2 xz = lerp(WindFar(worldPos), w.rg, f);
    return float4(xz.x, 0.0, xz.y, w.b * f);
}

float4 WindSamplePrev(float3 worldPos)
{
    if (_WindOriginPrev.w <= 0.0) return 0.0;
    float4 w = WindSampleTex(_WindTexPrev, _WindOriginPrev, worldPos);
    float f = WindEdgeFade(worldPos, _WindOriginPrev);
    float2 xz = lerp(WindFar(worldPos), w.rg, f);   // the far wind barely changes in a frame
    return float4(xz.x, 0.0, xz.y, w.b * f);
}

// The grass spring at worldPos: xyz its tip push (blade heights, horizontal: the wind lean + trample, sprung), w how much
// of it to use (1 inside, 0 at the texture's edge, over the last WIND_SPRING_BLEND_TEXELS texels). Past the edge: 0.
float4 WindInteractSample(float3 worldPos)
{
    if (_WindInteractOrigin.w <= 0.0) return 0.0;
    float4 w = WindSampleTex(_WindInteract, _WindInteractOrigin, worldPos);
    float f = WindEdgeFadeTexels(worldPos, _WindInteractOrigin, WIND_SPRING_BLEND_TEXELS);
    return float4(w.r, 0.0, w.g, f);
}

float4 WindInteractSamplePrev(float3 worldPos)
{
    if (_WindInteractOriginPrev.w <= 0.0) return 0.0;
    float4 w = WindSampleTex(_WindInteractPrev, _WindInteractOriginPrev, worldPos);
    float f = WindEdgeFadeTexels(worldPos, _WindInteractOriginPrev, WIND_SPRING_BLEND_TEXELS);
    return float4(w.r, 0.0, w.g, f);
}

// The direct (unsprung) grass lean of a wind sample: m/s -> tip push in blade heights, WindLeanPush of its horizontal
// part (the same mapping the spring's rest point uses), made perpendicular to the blade's up.
float3 WindGrassLean(float3 windMs, float3 up)
{
    float2 p = WindLeanPush(windMs.xz, _WindGrass.x, _WindGrass.y);
    float3 w = float3(p.x, 0.0, p.y);
    return w - up * dot(w, up);
}

// The grass tip push (blade heights, perpendicular to up) at worldPos for the wind sample ws (WindSample or
// WindSamplePrev at the same point): inside the interaction texture the spring (wind lean + trample, underdamped),
// past it the direct lean of ws, blended over the spring texture's last 8 m. prev picks last frame's textures.
float3 WindGrassPush(float3 worldPos, float3 up, float4 ws, bool prev)
{
    precise float3 direct = WindGrassLean(ws.xyz, up);
    precise float4 s = prev ? WindInteractSamplePrev(worldPos) : WindInteractSample(worldPos);
    precise float3 sprung = s.xyz - up * dot(s.xyz, up);
    precise float3 push = lerp(direct, sprung, s.w);
    return push;
}

// --- fine per-blade noise (no texture): 2D value noise periodic over WIND_FINE_PERIOD cells, -1 .. 1, at world x/z
// scrolled by fine.zw cells (WindField accumulates fineNoiseSpeed x the global wind / scale and wraps it by the period).
float WindFineHash(int2 c)
{
    uint2 u = (uint2)(c & (WIND_FINE_PERIOD - 1));
    uint h = u.x * 0x8DA6B343u ^ u.y * 0xD8163841u ^ 0x9E3779B9u;
    h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
    return (float)(h >> 8) * (1.0 / 16777216.0);
}

float WindFineNoise(float2 xz, float4 fine)
{
    float2 p = xz * fine.x - fine.zw;
    float2 i = floor(p);
    float2 f = p - i;
    f = f * f * (3.0 - 2.0 * f);
    int2 c = (int2)i;
    float a = WindFineHash(c), b = WindFineHash(c + int2(1, 0));
    float d = WindFineHash(c + int2(0, 1)), e = WindFineHash(c + int2(1, 1));
    return lerp(lerp(a, b, f.x), lerp(d, e, f.x), f.y) * 2.0 - 1.0;
}
#endif

#endif
