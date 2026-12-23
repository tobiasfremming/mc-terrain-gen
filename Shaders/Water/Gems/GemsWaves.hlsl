// GPU Gems 1, chapter 1: the big waves on the GPU. C# mirror and notes: Scripts/Water/Gems/GemsWaves.cs (keep in step).
#ifndef MC_GEMS_WAVES_INCLUDED
#define MC_GEMS_WAVES_INCLUDED

#define GEMS_BIG 12
float4 _GemsWaveA[GEMS_BIG];   // xy direction (world x, z), z k, w phase
float4 _GemsWaveB[GEMS_BIG];   // x height (m), y sideways reach Q A (m), z wavelength (m)
float4 _GemsWaveD[GEMS_BIG];   // xy the phases of its groups

#define GEMS_GROUP_ALONG 0.21
#define GEMS_GROUP_ACROSS 0.13
#define GEMS_GROUP_DEPTH 0.45

float GemsEdgeFilter(float len, float edge) { return saturate((len / max(edge, 1e-4) - 2.0) * 0.5); }

// The waves the wind raises on a lake: a set of their own, shorter. peak (m): the length of those that are there; longer ones have not grown yet (GemsWaves.Raised).
float4 _GemsLakeA[GEMS_BIG], _GemsLakeB[GEMS_BIG], _GemsLakeD[GEMS_BIG];
float4 _GemsBlow;              // xy where the wind goes, z metres of wave per root metre of fetch
float GemsRaised(float peak, float len) { return smoothstep(0.55, 1.2, peak / len); }

// Equations 9 to 12 at rest position p, with wave groups. `calm` is the depth fade 0..1, `edge` the mesh's edge length there.
float3 GemsSum(float4 A[GEMS_BIG], float4 H[GEMS_BIG], float4 D[GEMS_BIG], float2 p, float calm, float edge, float peak, out float3 B, out float3 T)
{
    float3 at = float3(p.x, 0.0, p.y);
    B = float3(1, 0, 0); T = float3(0, 0, 1);
    [unroll] for (int i = 0; i < GEMS_BIG; i++)
    {
        float2 d = A[i].xy; float k = A[i].z, along = dot(d, p);
        float keep = calm * GemsEdgeFilter(H[i].z, edge) * (peak < 0.0 ? 1.0 : GemsRaised(peak, H[i].z)), a = H[i].x * keep, qa = H[i].y * keep, g = 1.0;
        float2 dg, across = float2(-d.y, d.x); float su, cu, sv, cv;
        sincos(k * GEMS_GROUP_ALONG * along + D[i].x, su, cu);
        sincos(k * GEMS_GROUP_ACROSS * dot(across, p) + D[i].y, sv, cv);
        g = 1.0 - GEMS_GROUP_DEPTH + GEMS_GROUP_DEPTH * su * sv;
        dg = GEMS_GROUP_DEPTH * k * (GEMS_GROUP_ALONG * cu * sv * d + GEMS_GROUP_ACROSS * su * cv * across);
        float s, c; sincos(k * along + A[i].w, s, c);
        at += float3(qa * g * d.x * c, a * g * s, qa * g * d.y * c);
        float2 rise = a * (dg * s + g * k * c * d), slide = qa * (dg * c - g * k * s * d);
        B += float3(d.x * slide.x, rise.x, d.y * slide.x);
        T += float3(d.x * slide.y, rise.y, d.y * slide.y);
    }
    return at;
}

float3 GemsDisplace(float2 p, float calm, float edge, out float3 B, out float3 T) { return GemsSum(_GemsWaveA, _GemsWaveB, _GemsWaveD, p, calm, edge, -1.0, B, T); }
float3 GemsDisplaceLake(float2 p, float peak, float edge, out float3 B, out float3 T) { return GemsSum(_GemsLakeA, _GemsLakeB, _GemsLakeD, p, 1.0, edge, peak, B, T); }

// Rings running out from where a fall lands (section 1.2.3's circular waves): height, and slopes along x and z. landing: world x, z, radius (0 = none).
float3 GemsRings(float2 p, float3 landing, float seconds)
{
    float2 r = p - landing.xy; float l = max(length(r), 1e-3), w = landing.z > 0.0 ? smoothstep(0.0, 0.8, l) * exp(-0.55 * l) : 0.0;
    if (w < 0.002) return 0.0;
    float3 k = float3(5.2, 8.1, 12.7), h = float3(0.040, 0.022, 0.011) * w, s, c;   // omega = sqrt(g k), equation 13
    sincos(k * l - sqrt(9.81 * k) * seconds, s, c);
    return float3(dot(h, s), dot(h * k, c) * r / l);
}

float GemsHash(float2 p) { float3 q = frac(p.xyx * 0.1031); q += dot(q, q.yzx + 33.33); return frac((q.x + q.y) * q.z); }
float GemsNoise(float2 p)
{
    float2 i = floor(p), f = p - i, u = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(GemsHash(i), GemsHash(i + float2(1, 0)), u.x), lerp(GemsHash(i + float2(0, 1)), GemsHash(i + 1.0), u.x), u.y);
}

#endif
