// The wind field (grass-ghost Task 4; Scripts/Wind/WIND.md). Ghost of Tsushima's model (Rockenbeck, GDC 2021 "Blowing
// from the West"): Vector + Noise + Vorticles + Displacement. WindField.cs runs Shaders/Compute/WindField.compute every
// frame into a camera-centred texture and publishes it as shader globals; this file is how shaders read them.
//
//   _WindTex / _WindTexPrev            RGBAHalf  rg horizontal wind (m/s, world x / z), b gust 0..1, a unused
//   _WindOrigin / _WindOriginPrev      xy world x/z of _WindTex's min corner, z texel size (m), w extent (m);
//                                      w = 0 means no WindField is running: every sample is zero
//   _WindInteract / _WindInteractPrev  RGBAHalf  rg displacement (blade heights, world x / z), ba its velocity (per s)
//   _WindInteractOrigin / ...Prev      the same layout as _WindOrigin for the interaction textures: a finer, smaller
//                                      grid (default 256^2 over 64 m, 0.25 m texels) so a 1 m trample is resolved
//   _WindGlobal                        xy the global vector (m/s, x strengthScale), z globalSpeed (m/s), w wind time (s)
//   _WindGrassLean                     blade-height lean per unit of global wind speed (WindSettings.grassLeanPerGlobal)
//   _WindVorticles (StructuredBuffer<WindVorticle>, _WindVorticleCount slots; a slot is dead when age >= life;
//                  not declared here: a user declares StructuredBuffer<WindVorticle> _WindVorticles itself)
// Samples fade over the last 8 texels of each texture (WindEdgeFade): to the global vector for the wind, to 0 for the
// interaction, so nothing clamps outward past the field.
//
// The Prev variants are last frame's (ping-pong), for the MotionVectors pass.
// Plain HLSL (no URP macros): included by Grass.shader and by compute shaders (WindField.compute, the gust particles).
// TODO(world-domain): the global vector comes from WorldDomainSimulator.Wind once World Domain drives the world.
#ifndef MC_WIND_COMMON_INCLUDED
#define MC_WIND_COMMON_INCLUDED

#define WIND_LEAN_SOFT_CLAMP_A 1.5   // Horizon Zero Dawn's soft clamp x (a + 1) / (x + a): 1 -> 1, infinity -> 2.5
#define WIND_MAX_VORTICLES 256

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
float _WindGrassLean;   // WindSettings.grassLeanPerGlobal: blade heights of lean per globalSpeed of wind (0 when unset)
#endif

// Soft clamp of a non-negative magnitude (HZD): linear-ish near 0, 1 at 1, never above a + 1.
float WindSoftClamp(float x)
{
    const float a = WIND_LEAN_SOFT_CLAMP_A;
    return x * (a + 1.0) / (x + a);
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
float2 WindUv(float3 worldPos, float4 origin)
{
    return (worldPos.xz - origin.xy) / max(origin.w, 1e-3);
}

float4 WindSampleTex(Texture2D<float4> tex, float4 origin, float3 worldPos)
{
    if (origin.w <= 0.0) return 0.0;
    return tex.SampleLevel(s_wind_linear_clamp_sampler, WindUv(worldPos, origin), 0.0);
}

// 1 inside the texture, 0 from its outermost texel centre outward: a world-space smoothstep over the last 8 texels
// (wind: 10 m of 160; interaction: 2 m of 64), so the field fades out instead of clamping its edge texel outward.
float WindEdgeFade(float3 worldPos, float4 origin)
{
    float2 lo = worldPos.xz - origin.xy;
    float2 d2 = min(lo, origin.w - lo);
    return smoothstep(0.5 * origin.z, 8.0 * origin.z, min(d2.x, d2.y));
}

// xyz wind in world space (m/s, horizontal: y = 0), w gust 0..1. Past the texture's edge: the global vector, no gust.
float4 WindSample(float3 worldPos)
{
    if (_WindOrigin.w <= 0.0) return 0.0;
    float4 w = WindSampleTex(_WindTex, _WindOrigin, worldPos);
    float f = WindEdgeFade(worldPos, _WindOrigin);
    float2 xz = lerp(_WindGlobal.xy, w.rg, f);
    return float4(xz.x, 0.0, xz.y, w.b * f);
}

float4 WindSamplePrev(float3 worldPos)
{
    if (_WindOriginPrev.w <= 0.0) return 0.0;
    float4 w = WindSampleTex(_WindTexPrev, _WindOriginPrev, worldPos);
    float f = WindEdgeFade(worldPos, _WindOriginPrev);
    float2 xz = lerp(_WindGlobal.xy, w.rg, f);   // the global vector barely changes in a frame
    return float4(xz.x, 0.0, xz.y, w.b * f);
}

// xyz interaction displacement in world space (blade heights, horizontal), w unused. Past the edge: 0.
float3 WindInteractSample(float3 worldPos)
{
    if (_WindInteractOrigin.w <= 0.0) return 0.0;
    float4 w = WindSampleTex(_WindInteract, _WindInteractOrigin, worldPos);
    float f = WindEdgeFade(worldPos, _WindInteractOrigin);
    return float3(w.r, 0.0, w.g) * f;
}

float3 WindInteractSamplePrev(float3 worldPos)
{
    if (_WindInteractOriginPrev.w <= 0.0) return 0.0;
    float4 w = WindSampleTex(_WindInteractPrev, _WindInteractOriginPrev, worldPos);
    float f = WindEdgeFade(worldPos, _WindInteractOriginPrev);
    return float3(w.r, 0.0, w.g) * f;
}

// Grass lean from a wind sample: m/s -> tip push (blade heights) = wind / globalSpeed x _WindGrassLean, made
// perpendicular to the blade's up, magnitude soft-clamped (WindSoftClamp). Calm global wind leans grassLeanPerGlobal.
float3 WindGrassLean(float3 windMs, float3 up)
{
    float3 w = windMs - up * dot(windMs, up);
    w *= _WindGrassLean / max(_WindGlobal.z, 1e-3);
    float m = length(w);
    return m > 1e-6 ? w * (WindSoftClamp(m) / m) : float3(0.0, 0.0, 0.0);
}
#endif

#endif
