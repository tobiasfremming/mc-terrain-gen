#ifndef MC_BIOME_SAND_INCLUDED
#define MC_BIOME_SAND_INCLUDED

#include "BiomeCommon.hlsl"
#include "TerrainLayers.hlsl" // MC_TriFrame, MC_DetailFade, the distance-shading knobs
#include "TerrainLighting.hlsl"

// Base sand shading: procedural triplanar grain (no UVs needed) + slope
// tint. Every biome's detail-normal contribution sits on top of this layer,
// since fine sand grain reads through even where canyon/alien color wins.

TEXTURE2D(_MainTex);   SAMPLER(sampler_MainTex);
TEXTURE2D(_NormalTex); SAMPLER(sampler_NormalTex);

// uv: xy the plain uv, zw the detile uv (DetileUV of the plain one) -- both
// origin-relative (MC_OriginUV / MC_OriginDetileUV, terrain material stack
// Task 5), so they stay precise far from the world origin. The detile uv is
// computed separately rather than as DetileUV(xy): rotating the origin's
// integer tiles does not give integer tiles.
half3 SandSampleAlbedo(float4 uv, half m)
{
    half3 a = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv.xy).rgb;
    half3 b = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv.zw).rgb;
    return lerp(a, b, m);
}

half3 SandSampleNormalTS(float4 uv, half m, half normalStrength)
{
    half3 a = UnpackNormalScale(SAMPLE_TEXTURE2D(_NormalTex, sampler_NormalTex, uv.xy), normalStrength);
    half3 b = UnpackNormalScale(SAMPLE_TEXTURE2D(_NormalTex, sampler_NormalTex, uv.zw), normalStrength);
    // counter-rotate the rotated sample's tangent-plane component
    b.xy = half2(DETILE_ROT_C * b.x + DETILE_ROT_S * b.y,
                 -DETILE_ROT_S * b.x + DETILE_ROT_C * b.y);
    return lerp(a, b, m);
}

// Raw (unweighted) triplanar sand albedo. Also sampled by BiomeCanyon.hlsl
// to tint the canyon floor/plateau tops with the same grain as open desert.
half3 SandDetailAlbedo(float4 uvX, float4 uvY, float4 uvZ, half mX, half mY, half mZ, float3 w)
{
    return SandSampleAlbedo(uvX, mX) * w.x
         + SandSampleAlbedo(uvY, mY) * w.y
         + SandSampleAlbedo(uvZ, mZ) * w.z;
}

// ---- distance shading T8 ----

// Explicit-gradient sand normal taps, for taps inside a per-pixel [branch] (spec 3.2: an implicit-derivative tap
// there has undefined mips at the branch's edges). The gradients are the frame's top-level ddx/ddy of the position
// (MC_TriFrame drx/dry) on the projection's plane x invS -- what the implicit tap differentiates (MC_OriginUV adds a
// constant) -- and for the detile uv the same rotated and x 1.37 (MC_OriginDetileUV is linear in the position). So
// nothing inside the branch takes a derivative, and the mip is the implicit tap's to float rounding.
void MC_SandUVGrad(MC_TriFrame f, int axis, float invS, out float4 gx, out float4 gy)
{
    float2 ax = MC_Plane(f.drx, axis) * invS, ay = MC_Plane(f.dry, axis) * invS;
    gx = float4(ax, float2(DETILE_ROT_C * ax.x - DETILE_ROT_S * ax.y, DETILE_ROT_S * ax.x + DETILE_ROT_C * ax.y) * 1.37);
    gy = float4(ay, float2(DETILE_ROT_C * ay.x - DETILE_ROT_S * ay.y, DETILE_ROT_S * ay.x + DETILE_ROT_C * ay.y) * 1.37);
}

half3 SandSampleNormalTSGrad(float4 uv, half m, half normalStrength, float4 gx, float4 gy)
{
    half3 a = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_NormalTex, sampler_NormalTex, uv.xy, gx.xy, gy.xy), normalStrength);
    half3 b = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_NormalTex, sampler_NormalTex, uv.zw, gx.zw, gy.zw), normalStrength);
    // counter-rotate the rotated sample's tangent-plane component
    b.xy = half2(DETILE_ROT_C * b.x + DETILE_ROT_S * b.y,
                 -DETILE_ROT_S * b.x + DETILE_ROT_C * b.y);
    return lerp(a, b, m);
}

// The three projections' sand detail normals at strength s (SandSampleNormalTS with explicit gradients).
void SandNormalsGrad(MC_TriFrame f, float invS, float4 uvX, float4 uvY, float4 uvZ, half mX, half mY, half mZ, half s,
                     out half3 nX, out half3 nY, out half3 nZ)
{
    float4 gx, gy;
    MC_SandUVGrad(f, 0, invS, gx, gy); nX = SandSampleNormalTSGrad(uvX, mX, s, gx, gy);
    MC_SandUVGrad(f, 1, invS, gx, gy); nY = SandSampleNormalTSGrad(uvY, mY, s, gx, gy);
    MC_SandUVGrad(f, 2, invS, gx, gy); nZ = SandSampleNormalTSGrad(uvZ, mZ, s, gx, gy);
}

// The pixel's three sand detail normals at strength 1, or (0, 0, 1) where the far fade nrmFade is 0 (not sampled).
// Called ONCE, at the fragment's top level before the biome loop (fix round 1): fxc hoists these loop-invariant
// taps out of the loop and out of any [branch] around them there, so T8's in-loop skip compiled to unconditional
// taps. Its condition is the coarse-derivative footprint (quad-uniform); the taps take explicit gradients all the
// same. A caller scales them to strength s with xy * s: UnpackNormalScale scales only xy, and the detile lerp and
// counter-rotation are linear in it.
void MC_SandNormals(MC_TriFrame f, float invS, float4 uvX, float4 uvY, float4 uvZ, half mX, half mY, half mZ,
                    half nrmFade, out half3 nX, out half3 nY, out half3 nZ)
{
    nX = half3(0, 0, 1); nY = half3(0, 0, 1); nZ = half3(0, 0, 1);
    [branch] if (nrmFade > 0.0h)
        SandNormalsGrad(f, invS, uvX, uvY, uvZ, mX, mY, mZ, 1.0h, nX, nY, nZ);
}

half3 MC_SandNormalAt(half3 n1, half s) { return half3(n1.xy * s, n1.z); }

// The sand detail normals fade out once 32 of the normal map's texels fall in a pixel, over [8, 32] texels per
// pixel (MC_DetailFade's 0.25 lambda .. lambda): with the 1024 px SandNormal on a 3.5 m tile ~26 m .. ~100 m
// head-on. By then the mip chain has averaged the map to ~1/9 of its slope (SandNormal.png: xy sd 0.30 per texel,
// 0.11 over 8, 0.034 over 32). texScale: the material's _TexScale (declared after this include).
half MC_SandNormalFade(MC_TriFrame f, float texScale)
{
    float tw, th;
    _NormalTex.GetDimensions(tw, th);
    half fade = MC_DetailFade(f, 32.0 * max(texScale, 0.01) / max(tw, 1.0));
    return _MC_DistShadeOff.x > 0.5 ? 1.0h : fade;
}

// Adds sand's weighted albedo + detail-normal contribution. Called
// unconditionally (weight may still be near 1 even in "pure" other biomes'
// territory during transitions).
// sandN*: the pixel's sand detail normals at strength 1 (MC_SandNormals). nrmFade (distance shading T8,
// MC_SandNormalFade): their strength at range, (0, 0, 1) at 0; 1 up close, where they are exactly as before.
void EvaluateSand(half3 sandNX, half3 sandNY, half3 sandNZ,
                   half3 texAlb, half3 colorFlat, half3 colorSteep, half steep, half normalStrength, half nrmFade,
                   half weight, inout half3 albedo, inout half3 tnX, inout half3 tnY, inout half3 tnZ,
                   inout MC_SurfaceProps surf)
{
    albedo += lerp(colorFlat, colorSteep, steep) * texAlb * weight;
    MC_SurfaceAdd(surf, weight, 0.9h, 0.0h, 1.0h, 0.0h);   // no specular, full warm ambient: desert unchanged

    half s = normalStrength * nrmFade;
    tnX += MC_SandNormalAt(sandNX, s) * weight;
    tnY += MC_SandNormalAt(sandNY, s) * weight;
    tnZ += MC_SandNormalAt(sandNZ, s) * weight;
}

#endif
