// Shading anti-aliasing shared by the lit shaders (Grass, Plant, Plant Impostor, Rock, Creature, Creature Octopus,
// the fur shaders). The image should be clean without TAA too (and in the water's reflection, which has none):
//
//   specular AA     Kaplanyan & Hoffman 2016 / Tokuyoshi & Kaplanyan 2019: the normal's change across the pixel
//                   (ddx / ddy) is a variance that widens the lobe, so a narrow highlight cannot land on one pixel
//                   in one frame and the next pixel in the next (the sparkle). MC_SpecAAAlpha2 for GGX,
//                   MC_SpecAAExponent for Blinn-Phong / Kajiya-Kay exponents (alpha^2 = 2 / (p + 2)).
//   detail fade     procedural detail of a known frequency fades to its mean once a cycle is thinner than about
//                   two pixels (Nyquist): MC_AADetailFade(MC_Footprint(p), cycles per unit of p).
//   pixel floor     thin geometry (blades, strands) narrower than a pixel blinks in and out as it moves:
//                   MC_PixelWidenFactor gives the widening that keeps it at least minPixels wide (the caller thins
//                   the count by the same factor so the coverage stays the same).
//   motion vectors  MC_MotionVector: URP's CalcNdcMotionVectorFromCsPositions without its per-object forceNoMotion
//                   test (procedural draws have no per-object motion data; the pass computes both positions itself).
//
// Plain HLSL; include after URP Core.hlsl in a pixel shader. The derivative helpers are not compiled into compute
// shaders (define MC_AA_NO_DERIVATIVES before including it there; GrassScatter.compute and the probe test do).
#ifndef MC_ANTI_ALIASING_INCLUDED
#define MC_ANTI_ALIASING_INCLUDED

#define MC_SPECAA_SIGMA2 0.15915494   // 1 / (2 pi): screen-space filter variance
#define MC_SPECAA_KAPPA  0.18         // clamp on the added roughness^2

// Variance of the normal across the pixel from its screen derivatives.
float MC_SpecAAVariance(float3 dndx, float3 dndy)
{
    return MC_SPECAA_SIGMA2 * (dot(dndx, dndx) + dot(dndy, dndy));
}

// GGX alpha^2 (roughness^2) widened by that variance.
float MC_SpecAAAlpha2(float alpha2, float variance)
{
    return saturate(max(alpha2, 0.0) + min(2.0 * max(variance, 0.0), MC_SPECAA_KAPPA));
}

// A Blinn-Phong (or Kajiya-Kay) exponent widened the same way. peakScale = new / old normalisation, so the widened
// lobe keeps its energy instead of only getting broader (always <= 1).
float MC_SpecAAExponent(float exponent, float variance, out float peakScale)
{
    float p0 = max(exponent, 0.0);
    float a2 = MC_SpecAAAlpha2(2.0 / (p0 + 2.0), variance);
    float p = max(2.0 / max(a2, 1e-4) - 2.0, 0.0);
    peakScale = (p + 2.0) / (p0 + 2.0);
    return p;
}

// 1 while detail of `cyclesPerUnit` is resolved at this footprint (units per pixel), 0 once a cycle spans less than
// two pixels; lerp the detail toward its mean with it.
float MC_AADetailFade(float footprint, float cyclesPerUnit)
{
    return 1.0 - smoothstep(0.25, 0.5, max(footprint, 0.0) * cyclesPerUnit);
}

// The widening (>= 1, <= maxWiden) that keeps geometry `width` metres wide at `dist` metres at least minPixels wide.
// pixelAngle = 2 tan(fov / 2) / pixel height of the camera (0 disables: returns 1).
float MC_PixelWidenFactor(float width, float dist, float pixelAngle, float minPixels, float maxWiden)
{
    if (pixelAngle <= 0.0 || minPixels <= 0.0 || width <= 0.0) return 1.0;
    float need = minPixels * pixelAngle * max(dist, 0.0) / width;
    return clamp(need, 1.0, max(maxWiden, 1.0));
}

#if !defined(SHADER_STAGE_COMPUTE) && !defined(MC_AA_NO_DERIVATIVES)
float MC_NormalVariance(float3 n)
{
    return MC_SpecAAVariance(ddx(n), ddy(n));
}

// World (or object, uv...) units covered by one pixel at p: the longer screen axis.
float MC_Footprint(float3 p)
{
    float3 dx = ddx(p), dy = ddy(p);
    return sqrt(max(dot(dx, dx), dot(dy, dy)));
}

float MC_Footprint1(float x)
{
    return max(abs(ddx(x)), abs(ddy(x)));
}

// Non-jittered clip positions this frame and last -> URP motion vector (UV-space delta, RG of the motion texture).
float2 MC_MotionVector(float4 positionCS, float4 previousPositionCS)
{
    float2 cur = positionCS.xy / max(positionCS.w, 1e-5);
    float2 prev = previousPositionCS.xy / max(previousPositionCS.w, 1e-5);
    float2 v = cur - prev;
#if UNITY_UV_STARTS_AT_TOP
    v.y = -v.y;
#endif
    return v * 0.5;
}
#endif

#endif // MC_ANTI_ALIASING_INCLUDED
