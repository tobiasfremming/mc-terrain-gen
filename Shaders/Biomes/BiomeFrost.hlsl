#ifndef MC_BIOME_FROST_INCLUDED
#define MC_BIOME_FROST_INCLUDED

#include "BiomeCommon.hlsl"
#include "TerrainLayers.hlsl" // MC_TriFrame, MC_DetailFade
#include "TerrainLighting.hlsl"

// Frost biome: cracked glacier ice. Fully procedural -- no textures needed --
// so it renders correctly with zero extra asset setup. Weight comes from
// vertex color B (BiomeDensityField biome index 3).
//
//  - Crack veins: domain-warped fbm, thresholded into thin lines along its
//    contours (the standard cheap "marble vein" trick) -- looks like a
//    frozen crack network without any texture sampling.
//  - Glow: the crack lines get a faint cold-blue self-illumination, added
//    post-lighting so it reads even in shadow (like light catching inside
//    a crevasse).
//  - Bump: screen-space derivatives (ddx/ddy) of the same crack field fake
//    a groove normal along the cracks -- cheap procedural detail normal.
//  - Sparkle: the terrain's sun glitter on the ice (MC_SurfaceGlint), view- and
//    light-dependent and anti-aliased; strength _FrostSparkleStrength.

// Thin lines along each integer contour of value*freq (the crack veins).
half ContourLines(float value, float freq, half width)
{
    float t = frac(value * freq);
    float d = min(t, 1.0 - t);
    return 1.0h - (half)smoothstep(0.0, width, d);
}

// Anti-aliased contour lines (material stack Task 6, the far-distance
// sparkle): `contoursPerPixel` is how many contour spacings one pixel spans.
// The line widens to at least the pixel and its contrast scales by
// width / (width + footprint), so at range the network fades to its average
// coverage instead of flickering on and off between frames.
half ContourLinesAA(float value, float freq, half width, float contoursPerPixel)
{
    float t = frac(value * freq);
    float d = min(t, 1.0 - t);
    float wEff = width + contoursPerPixel;
    return (1.0h - (half)smoothstep(0.0, wEff, d)) * (half)(width / wEff);
}

// Domain-warped fbm: gives the crack network an organic, non-grid-aligned
// wiggle instead of following raw Perlin contours. fpm, scale: the pixel footprint
// in metres and p's frequency per metre (distance shading T6, BiomeCommon.hlsl
// FbmNBL; fpm 0 = exactly the unlimited field).
float FrostField(float2 p, float warpStrength, float fpm, float scale)
{
    float2 warp = float2(FbmNBL(p * 0.5 + 17.3, 3, fpm, scale * 0.5), FbmNBL(p * 0.5 + 91.7, 3, fpm, scale * 0.5)) - 0.5;
    return FbmNBL(p + warp * warpStrength, 4, fpm, scale);
}

void EvaluateFrost(MC_TriFrame frame, float3 positionWS, float3 w, half steep,
                    half3 colorFlat, half3 colorSteep, half3 crackColor,
                    half3 glowColor, half glowStrength,
                    float scale, float crackFreq, half crackWidth, float warpStrength,
                    half bumpStrength, half sparkleStrength,
                    half weight, inout half3 albedo, inout half3 emissive,
                    inout half3 tnX, inout half3 tnY, inout half3 tnZ,
                    inout MC_SurfaceProps surf)
{
    float invS = 1.0 / max(scale, 0.01);
    float2 uvX = positionWS.zy * invS;
    float2 uvY = positionWS.xz * invS;
    float2 uvZ = positionWS.xy * invS;

    // one FrostField body for the three projections (a loop, not three inlined copies)
    float2 uvs[3] = { uvX, uvY, uvZ };
    float f[3];
    float nb = _MC_DistShadeOffNoise > 0.5 ? 0.0 : 1.0;   // distance shading T6: each projection's plane footprint
    // distance shading T8: at range the field runs only on the projections that still matter -- the minor ones
    // drop out (weights renormalised) as t rises to 0.3 over 0.05 .. 0.2 m per pixel, which leaves the dominant
    // projection alone except in a narrow two-plane band around 45 degrees (no seam); knob z off: the generic
    // 0.15 skip. Up close (t 0) all three, as before.
    float tF = _MC_DistShadeOff.z > 0.5 ? MC_MinorSkipT(frame) : MC_ProjectionSkipT(frame, 0.3);
    float3 wk = MC_ProjectionSkip(w, tF);
    // a projection is evaluated 2 px past its weight's support (fix round 1), so the ddx/ddy below never difference
    // a pixel's field against a neighbour's placeholder 0
    float3 wReach = w - tF + 2.0 * fwidth(w);
    [loop] for (int k = 0; k < 3; k++)
    {
        float wkk = k == 0 ? wReach.x : (k == 1 ? wReach.y : wReach.z);
        f[k] = 0.0;
        [branch] if (wkk > 0.0 || tF <= 0.0)
            f[k] = FrostField(uvs[k], warpStrength, max(length(MC_Plane(frame.drx, k)), length(MC_Plane(frame.dry, k))) * nb, invS);
    }
    float fX = f[0], fY = f[1], fZ = f[2];

    // contour spacings per pixel, per projection (screen-space derivatives of
    // the field; also what the bump below is built from)
    float2 dX = float2(ddx(fX), ddy(fX)), dY = float2(ddx(fY), ddy(fY)), dZ = float2(ddx(fZ), ddy(fZ));
    float cpX = (abs(dX.x) + abs(dX.y)) * crackFreq;
    float cpY = (abs(dY.x) + abs(dY.y)) * crackFreq;
    float cpZ = (abs(dZ.x) + abs(dZ.y)) * crackFreq;
    half crackX = ContourLinesAA(fX, crackFreq, crackWidth, cpX);
    half crackY = ContourLinesAA(fY, crackFreq, crackWidth, cpY);
    half crackZ = ContourLinesAA(fZ, crackFreq, crackWidth, cpZ);
    half crack = crackX * (half)wk.x + crackY * (half)wk.y + crackZ * (half)wk.z;

    half3 ice = lerp(colorFlat, colorSteep, steep);
    half3 iceAlb = lerp(ice, crackColor, crack);

    // sparkle: the ice joins the terrain's sun glitter (SandTerrain, the T3
    // TAA-stable glints: footprint-adaptive cells of >= 2.5 px, view- and
    // light-dependent, faded by 45 m) instead of painting albedo flecks -- those
    // were hard-edged 1/3 m squares (and blocky far from 0: their cell id was
    // half precision), read as floating particles (2026-12-18). The glints ride
    // the main light, which is already dark underground (MC_CaveSun(V)), so caves
    // under frost do not sparkle. None inside the cracks.
    MC_SurfaceGlint(surf, sparkleStrength * (1.0h - crack) * weight);

    albedo += iceAlb * weight;
    // ice: glossy and specular, more so in the cracks; full cool ambient and snow wrap
    MC_SurfaceAdd(surf, weight, lerp(0.6h, 0.15h, crack), lerp(0.4h, 0.6h, crack), 0.0h, 1.0h);
    emissive += glowColor * (crack * glowStrength) * weight;

    // fake bump from the crack field's screen-space slope: grooves along the
    // cracks, flat elsewhere. Same accumulation convention as the texture-
    // sampled biomes (small xy tilt, ~1 z), so it combines identically.
    // faded out as the contours go sub-pixel (the slope is then noise)
    half2 gX = (half2)dX * bumpStrength * (half)(1.0 - smoothstep(0.2, 0.6, cpX));
    half2 gY = (half2)dY * bumpStrength * (half)(1.0 - smoothstep(0.2, 0.6, cpY));
    half2 gZ = (half2)dZ * bumpStrength * (half)(1.0 - smoothstep(0.2, 0.6, cpZ));
    // the bump is blended downstream with the unskipped weights: fade it with the skip, like the crack (1 at t = 0)
    half3 bk = tF > 0.0 ? (half3)saturate(wk / max(w, 1e-4)) : 1.0h;
    gX *= bk.x; gY *= bk.y; gZ *= bk.z;
    tnX += half3(gX, 1.0h) * weight;
    tnY += half3(gY, 1.0h) * weight;
    tnZ += half3(gZ, 1.0h) * weight;
}

#endif
