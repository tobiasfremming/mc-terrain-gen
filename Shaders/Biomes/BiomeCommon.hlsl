#ifndef MC_BIOME_COMMON_INCLUDED
#define MC_BIOME_COMMON_INCLUDED

// Shared procedural-noise + anti-tiling helpers used by the per-biome
// shading modules (BiomeSand.hlsl, BiomeCanyon.hlsl, BiomeAlien.hlsl).

float Hash21(float2 p)
{
    p = frac(p * float2(123.34, 345.45));
    p += dot(p, p + 34.345);
    return frac(p.x * p.y);
}

float VNoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = Hash21(i);
    float b = Hash21(i + float2(1, 0));
    float c = Hash21(i + float2(0, 1));
    float d = Hash21(i + float2(1, 1));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

float FbmN(float2 p, int octaves)
{
    float v = 0.0;
    float amp = 0.5;
    float freq = 1.0;
    // [loop]: FXC fully unrolls this at every constant-octave call site and
    // took ~12 min per terrain variant; as a real loop it takes ~2.5 min.
    [loop] for (int k = 0; k < octaves; k++)
    {
        v += amp * VNoise(p * freq);
        freq *= 2.0;
        amp *= 0.5;
    }
    return v;
}

// Footprint band-limited FbmN (distance shading T6). The pixel's footprint in p's units is fpm x scale: fpm metres
// per pixel (TerrainLayers.hlsl MC_NoiseFootprintXZ / MC_NoiseFootprint), scale p's frequency per metre (a
// literal at the call site; kept apart and multiplied inside the loop so the compiler has no per-call-site
// product to hoist and keep live across the shader). Octave k (lattice period 1 / 2^k) fades over
// fp * 2^k in [0.25, 1] (MC_DetailFade's convention) toward its mean 0.5 and is not evaluated past 1: the loop
// stops at the first octave at zero weight, and the dropped ones add their mean, so the sum keeps its mean (the
// normalisation). Up to fp = 0.25 / 2^(octaves-1) it is FbmN bit for bit: the fade term is amp x 0 and the
// dropped-octave mean (amp - 2^-octaves / 2) is exactly 0. Model and far-colour check:
// docs/perf-research/2026-12-19-distance-shading/fbm_bandlimit_model.py.
//
// Fix round 1: a near call, where every octave is at full weight (the finest one's footprint per cell < 0.25), runs
// plain FbmN behind one quad-uniform branch (the footprint is the frame's coarse derivatives), so up close it costs
// FbmN plus a few slots per call, not ~14 slots per octave. Past that point the band-limited loop as before; x * 2
// per octave equals the old fpm * (scale * 2^k) exactly (powers of two).
float FbmNBL(float2 p, int octaves, float fpm, float scale)
{
    float x = fpm * scale;   // footprint per lattice cell of octave k = x * 2^k
    [branch] if (x * exp2((float)(octaves - 1)) < 0.25) return FbmN(p, octaves);
    float v = 0.0;
    float amp = 0.5;
    float freq = 1.0;
    [loop] for (int k = 0; k < octaves; k++)
    {
        if (x >= 1.0) break;
        float nv = VNoise(p * freq);
        v += amp * nv;
        v += amp * (float)smoothstep(0.25, 1.0, x) * (0.5 - nv);   // the fade toward the mean
        freq *= 2.0;
        x *= 2.0;
        amp *= 0.5;
    }
    // the dropped octaves at their mean: 0.5 x (0.5^k - 0.5^octaves), and amp = 0.5^(k + 1) here
    return v + (amp - 0.5 * exp2(-(float)octaves));
}

// One octave of the same (a single VNoise mottle): fades over fp in [0.25, 1] toward 0.5, constant 0.5 past 1,
// exactly VNoise below 0.25.
float VNoiseBL(float2 p, float fpm, float scale)
{
    float x = fpm * scale;
    float r = 0.5;
    [branch] if (x < 1.0)
    {
        r = VNoise(p);
        [branch] if (x > 0.25) r += (float)smoothstep(0.25, 1.0, x) * (0.5 - r);   // the fade: only once it is > 0
    }
    return r;
}

// Anti-tiling: blend two samples of the same texture, the second rotated +
// rescaled, switched by low-frequency noise so the repeat pattern never
// lines up over distance.
#define DETILE_ROT_C 0.7986
#define DETILE_ROT_S 0.6018

float2 DetileUV(float2 uv)
{
    float2 r = float2(DETILE_ROT_C * uv.x - DETILE_ROT_S * uv.y,
                      DETILE_ROT_S * uv.x + DETILE_ROT_C * uv.y);
    return r * 1.37 + float2(7.31, 3.17);
}

half DetileMask(float2 uv)
{
    return (half)smoothstep(0.35, 0.65, VNoise(uv * 0.31 + 11.7));
}

// Remaps a biome's raw partition-of-unity weight so each biome can be given
// its own shading transition sharpness, independent of the terrain field's
// own density-blend sharpness (BiomeDensityField.sharpness), which only
// shapes the ground SURFACE, not how it's SHADED. sharpness = 1 is a no-op.
half BiomeSharpen(half w, half sharpness)
{
    return pow(max(w, 0.0001h), 1.0h / max(sharpness, 0.01h));
}

#endif
