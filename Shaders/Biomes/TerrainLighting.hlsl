#ifndef MC_TERRAIN_LIGHTING_INCLUDED
#define MC_TERRAIN_LIGHTING_INCLUDED

#include "../AntiAliasing.hlsl" // MC_NormalVariance, MC_SpecAAAlpha2 (shared with the other lit shaders)

// Per-pixel surface properties the style modules accumulate (terrain material
// stack plan, Task 5); the lighting that consumes them comes in Task 7.
// Every field is weight-summed; divide by `weight` to read an average.

struct MC_SurfaceProps
{
    half weight;
    half roughness;
    half specular;
    half warm;   // share of the warm (sand-bounce) ambient
    half cold;   // share of the cool (snow/ice) ambient
    half glint;  // weight of the sun-glitter path for non-sand surfaces (snow cover, Task 9)
};

MC_SurfaceProps MC_SurfaceInit()
{
    MC_SurfaceProps s;
    s.weight = 0; s.roughness = 0; s.specular = 0; s.warm = 0; s.cold = 0; s.glint = 0;
    return s;
}

void MC_SurfaceAdd(inout MC_SurfaceProps s, half w, half roughness, half specular, half warm, half cold)
{
    s.weight += w;
    s.roughness += w * roughness;
    s.specular += w * specular;
    s.warm += w * warm;
    s.cold += w * cold;
}

void MC_SurfaceGlint(inout MC_SurfaceProps s, half amount)
{
    s.glint += amount;
}

// ---- lighting (Task 7). Needs URP Lighting.hlsl (Light) first. ----
// s fields are weighted sums: divided by s.weight here. A pixel where no
// module added properties (weight 0) gets warm = cold = 0, no specular.

void MC_SurfaceAverages(MC_SurfaceProps s, out half rough, out half spec, out half warm, out half cold)
{
    half inv = s.weight > 1e-4h ? 1.0h / s.weight : 0.0h;
    rough = s.weight > 1e-4h ? s.roughness * inv : 0.8h;
    spec = s.specular * inv;
    warm = saturate(s.warm * inv);
    cold = saturate(s.cold * inv);
}

// Warm (sand bounce) and cool (snow and ice) ambient by surface, replacing
// Task 1's per-style weights. Pure desert (warm 1, cold 0): exactly Task 1.
half3 MC_TerrainAmbient(half3 sh, MC_SurfaceProps s, half shadowWarmth)
{
    half r, sp, warm, cold;
    MC_SurfaceAverages(s, r, sp, warm, cold);
    half lum = dot(sh, half3(0.299h, 0.587h, 0.114h));
    half3 a = lerp(sh, lum * half3(1.30h, 0.80h, 0.52h), shadowWarmth * warm);
    return lerp(a, lum * half3(0.80h, 0.90h, 1.15h), 0.4h * cold);
}

// Diffuse: today's sand wrap, and a wider wrap for snow and ice (cold).
half MC_TerrainDiffuse(float3 n, float3 l, MC_SurfaceProps s)
{
    half r, sp, warm, cold;
    MC_SurfaceAverages(s, r, sp, warm, cold);
    half ndotl = (half)saturate(dot(n, l));
    half dS = ndotl * 0.85h + 0.15h * sqrt(ndotl);
    half dC = (half)saturate((dot(n, l) + 0.3) / 1.3);
    return lerp(dS, dC, cold);
}

// The extra light the snow wrap adds on the shadow side, tinted blue
// (sub-surface scatter in snow); zero without cold.
half3 MC_TerrainScatter(float3 n, float3 l, MC_SurfaceProps s)
{
    half r, sp, warm, cold;
    MC_SurfaceAverages(s, r, sp, warm, cold);
    half ndotl = (half)saturate(dot(n, l));
    half dC = (half)saturate((dot(n, l) + 0.3) / 1.3);
    return max(dC - ndotl, 0.0h) * cold * half3(0.55h, 0.70h, 0.95h);
}

// GGX specular (D: GGX, V: Smith-Schlick, F: Schlick with F0 0.04), times
// the surface's specular weight. Wet ground (0..1) is a water film: roughness
// toward 0.12 and full specular weight, so it glints clearly at the mirror and
// grazing angles (Fresnel) and stays dark off them. normalVariance: the screen-space variance of
// the shading normal (AntiAliasing.hlsl MC_NormalVariance), widening alpha^2
// through MC_SpecAAAlpha2 -- specular anti-aliasing: a highlight cannot get
// narrower than the pixel's spread of normals, so it does not flicker.
half3 MC_TerrainSpecular(float3 n, float3 v, Light light, MC_SurfaceProps s, half wet, float normalVariance)
{
    half rough, spec, warm, cold;
    MC_SurfaceAverages(s, rough, spec, warm, cold);
    rough = lerp(rough, 0.12h, wet);
    spec = max(spec, wet);
    if (spec <= 0.0h) return 0;
    float3 l = light.direction;
    float3 h = normalize(l + v);
    float nh = saturate(dot(n, h)), nl = saturate(dot(n, l)), nv = max(saturate(dot(n, v)), 1e-3), vh = saturate(dot(v, h));
    float a = max((float)rough * (float)rough, 2e-3);
    float a2 = MC_SpecAAAlpha2(a * a, normalVariance);
    float dd = nh * nh * (a2 - 1.0) + 1.0;
    float D = a2 / max(PI * dd * dd, 1e-6);
    float k = sqrt(a2) * 0.5;
    float V = 0.25 / max((nl * (1.0 - k) + k) * (nv * (1.0 - k) + k), 1e-4);
    float F = 0.04 + 0.96 * pow(1.0 - vh, 5.0);
    float r = min(D * V * F * PI * nl, 16.0);   // no fireflies
    return light.color * (half)(light.shadowAttenuation * r * spec);
}

#endif
