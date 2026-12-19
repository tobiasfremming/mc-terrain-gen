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

// Explicit-gradient sand normal taps, for taps inside a [branch] (spec 3.2: an implicit-derivative tap there has
// undefined mips wherever the branch diverges). gx / gy: the uv's ddx / ddy, taken outside the branch.
half3 SandSampleNormalTSGrad(float4 uv, half m, half normalStrength, float4 gx, float4 gy)
{
    half3 a = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_NormalTex, sampler_NormalTex, uv.xy, gx.xy, gy.xy), normalStrength);
    half3 b = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_NormalTex, sampler_NormalTex, uv.zw, gx.zw, gy.zw), normalStrength);
    // counter-rotate the rotated sample's tangent-plane component
    b.xy = half2(DETILE_ROT_C * b.x + DETILE_ROT_S * b.y,
                 -DETILE_ROT_S * b.x + DETILE_ROT_C * b.y);
    return lerp(a, b, m);
}

// The pixel's three sand detail normals at strength 1; where the far fade nrmFade is 0 they are not sampled (z = 1,
// and an xy the callers scale by nrmFade = 0).
// Called ONCE, at the fragment's top level before the biome loop (fix round 1): fxc hoists these loop-invariant
// taps out of the loop and out of any [branch] around them there, so T8's in-loop skip compiled to unconditional
// taps. The taps take explicit gradients: the uvs' own ddx / ddy, taken here before the branch (round 2: 6 deriv
// instructions, the implicit tap's own coarse gradients), so nothing inside the branch differentiates. A caller
// scales them to strength s with xy * s: UnpackNormalScale scales only xy, and the detile lerp and counter-rotation
// are linear in it (to float rounding).
void MC_SandNormals(float4 uvX, float4 uvY, float4 uvZ, half mX, half mY, half mZ,
                    half nrmFade, out half3 nX, out half3 nY, out half3 nZ)
{
    float4 gxX = ddx(uvX), gyX = ddy(uvX), gxY = ddx(uvY), gyY = ddy(uvY), gxZ = ddx(uvZ), gyZ = ddy(uvZ);
    [branch] if (nrmFade > 0.0h)
    {
        nX = SandSampleNormalTSGrad(uvX, mX, 1.0h, gxX, gyX);
        nY = SandSampleNormalTSGrad(uvY, mY, 1.0h, gxY, gyY);
        nZ = SandSampleNormalTSGrad(uvZ, mZ, 1.0h, gxZ, gyZ);
    }
    else
    {
        // z = 1 and an xy the caller scales by strength x nrmFade = 0. The xy reads every gradient only so that fxc
        // keeps the derivatives above the branch: used in the taps alone, it sinks them into it (round 2, asm check).
        nX = half3((half)dot(gxX, gyX), 0.0h, 1.0h);
        nY = half3((half)dot(gxY, gyY), 0.0h, 1.0h);
        nZ = half3((half)dot(gxZ, gyZ), 0.0h, 1.0h);
    }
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
