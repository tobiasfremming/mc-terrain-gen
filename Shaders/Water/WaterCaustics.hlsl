// Underwater caustics on the terrain and rocks (SandTerrain.shader after the biome style loop, Rock.shader after
// its ground blend). Needs URP Core.hlsl and Lighting.hlsl (the main light's direction) first.
//
// WaterSystem publishes the <= 8 water bodies nearest the camera as globals every frame:
//   _WaterCount         how many entries are live (0 when there is no water: the term is then exactly zero and the
//                       surface shades exactly as before)
//   _WaterLevels[i]     the surface plane: dot(up, p) == level on the surface
//   _WaterCentres[i]    xyz = the centre of the body's ellipse (its footprint's bounds)
//   _WaterRadii[i]      x, y = the ellipse half-axes (m); z = the preset's caustic strength; w = its chromatic split
//   _WaterUps[i]        xyz = the surface normal
//   _WaterCausticParams x = metres per caustic tile, y unused, z = global strength, w = depth fade (m)
//   _WaterCausticTex    the baked flipbook (WaterCausticsBake / Editor WaterCausticsBuilder): R8, value = intensity / 8
//                       (mean intensity 1), slice = depthIndex * frames + frame, mipmapped
//   _WaterCausticInfo   x frames, y layer 1's frame (0..frames, fractional), z layer 2's frame, w texels per side
//   _WaterCausticInfo2  x, y the two baked depths (tiles); z 1 = a flipbook is bound (0: no caustics)
//
// The caustics are real light transport, baked: sunlight refracted through a moving wave surface and gathered on a
// plane under it (sharp, curved, bright filaments with dark gaps; the intensity's mean is 1, so they redistribute
// light rather than add it). Here: two layers (the second 1.63x larger, rotated 37 deg, at its own speed, weight
// 0.3), a slowly drifting warp of the lookup (+-0.4 tile over ~7 m: the autocorrelation at the tile period drops
// from 0.77 to 0.01 - no visible repeat), frame interpolation, and the two baked depths blended by the water's
// depth. The brightness change is (intensity - 1) * 0.3 * strength, times a slow ~25 m modulation (0.6..1.3),
// shaped by
//   depth       0 at the waterline, in over 0.45 m, full to 1.5 m, then fading over depthFade (e-folding)
//   the sun     weaker as the sun drops (incidence on the water)
//   distance    the flipbook's mips average to the mean intensity, so far caustics fade out instead of shimmering
//   facing      floors catch more than walls
#ifndef MC_WATER_CAUSTICS_INCLUDED
#define MC_WATER_CAUSTICS_INCLUDED

#include "WaterCommon.hlsl"

#define MC_WATER_MAX_CAUSTIC_BODIES 8

float  _WaterCount;
float  _WaterLevels[MC_WATER_MAX_CAUSTIC_BODIES];
float4 _WaterCentres[MC_WATER_MAX_CAUSTIC_BODIES];
float4 _WaterRadii[MC_WATER_MAX_CAUSTIC_BODIES];
float4 _WaterUps[MC_WATER_MAX_CAUSTIC_BODIES];
float4 _WaterCausticParams;
float4 _WaterCausticInfo;
float4 _WaterCausticInfo2;
float4 _WaterShoreParams;   // x wet band height above the level (m), y albedo multiplier when fully wet
float4 _WaterFieldWetRect;   // the live water field's wetness window (WaterFieldWetness): xy origin xz, z size (0 = no field), w origin y
TEXTURE2D(_WaterFieldWet);    // RGBA8, a channel per layer: how wet the ground is (1 = water over 1 cm, drying slowly)
SAMPLER(sampler_WaterFieldWet);
TEXTURE2D(_WaterFieldFloor);  // RGBAHalf: each layer's floor height relative to _WaterFieldWetRect.w
TEXTURE2D_ARRAY(_WaterCausticTex);
SAMPLER(sampler_WaterCausticTex);

#define MC_CAUSTIC_MAX_INTENSITY 8.0
#define MC_CAUSTIC_CONTRAST 0.3
#define MC_CAUSTIC_LAYER2 0.3

// Smooth value noise, 0..1 (the lookup's low-frequency warp).
float WaterCausticHash(float2 i, float seed)
{
    return frac(sin(dot(i, float2(127.1, 311.7)) + seed * 74.7) * 43758.5453);
}

float WaterCausticNoise(float2 p, float seed)
{
    float2 i = floor(p), f = p - i;
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = WaterCausticHash(i, seed), b = WaterCausticHash(i + float2(1, 0), seed);
    float c = WaterCausticHash(i + float2(0, 1), seed), d = WaterCausticHash(i + float2(1, 1), seed);
    return lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
}

// One depth slice set: frame-interpolated intensity at uv (tiles).
float WaterCausticFrames(float2 uv, float frame, float sliceBase, float lod)
{
    float frames = _WaterCausticInfo.x;
    float f0 = floor(frame);
    float ft = frame - f0;
    float f1 = f0 + 1.0 >= frames ? 0.0 : f0 + 1.0;
    float a = SAMPLE_TEXTURE2D_ARRAY_LOD(_WaterCausticTex, sampler_WaterCausticTex, uv, sliceBase + f0, lod).r;
    float b = SAMPLE_TEXTURE2D_ARRAY_LOD(_WaterCausticTex, sampler_WaterCausticTex, uv, sliceBase + f1, lod).r;
    return lerp(a, b, ft) * MC_CAUSTIC_MAX_INTENSITY;
}

// Intensity (mean 1) of one layer at uv (tiles), `depthTiles` below the surface: the two baked depths blended
// (one of them skipped when the blend is all the other).
float WaterCausticIntensity(float2 uv, float frame, float depthTiles, float lod)
{
    float d0 = _WaterCausticInfo2.x, d1 = _WaterCausticInfo2.y;
    float w = saturate((depthTiles - d0) / max(d1 - d0, 1e-3));
    float frames = _WaterCausticInfo.x;
    float i0 = 0.0, i1 = 0.0;
    if (w < 0.99) i0 = WaterCausticFrames(uv, frame, 0.0, lod);
    if (w > 0.01) i1 = WaterCausticFrames(uv, frame, frames, lod);
    return lerp(i0, i1, w);
}

// The brightness change at posWS (geometric normal n), per channel: albedo *= 1 + term. 0 above every water body,
// with no water and with no flipbook.
float3 WaterCausticTerm(float3 posWS, float3 n)
{
    // the pixel footprint first, outside any branch (derivatives)
    float fw = max(length(ddx(posWS)), length(ddy(posWS)));

    int count = min((int)_WaterCount, MC_WATER_MAX_CAUSTIC_BODIES);
    if (count <= 0 || _WaterCausticInfo2.z < 0.5) return 0.0;

    float best = 0.0, bestDepth = 0.0;
    int bestIndex = 0;
    float depthFade = max(_WaterCausticParams.w, 1e-3);
    [loop] for (int i = 0; i < count; i++)
    {
        float3 up = _WaterUps[i].xyz;
        float depth = _WaterLevels[i] - dot(up, posWS);
        if (depth <= 0.0) continue;

        float3 t, b;
        WaterTangentFrame(up, t, b);
        float3 d = posWS - _WaterCentres[i].xyz;
        float2 e = float2(dot(d, t) / max(_WaterRadii[i].x, 1e-3), dot(d, b) / max(_WaterRadii[i].y, 1e-3));
        float inside = 1.0 - smoothstep(0.85, 1.0, length(e));
        // in from the waterline over 0.45 m (none at the edge), full to 1.5 m, then out with depth
        float response = smoothstep(0.0, 0.45, depth) * exp(-max(depth - 1.5, 0.0) / depthFade);
        float wgt = inside * response * _WaterRadii[i].z;
        if (wgt > best) { best = wgt; bestIndex = i; bestDepth = depth; }
    }
    if (best <= 0.0) return 0.0;

    float3 upB = _WaterUps[bestIndex].xyz;
    float sun = saturate(dot(_MainLightPosition.xyz, upB) * 2.5);   // low sun: weak caustics
    if (sun <= 0.0) return 0.0;
    float3 tB, bB;
    WaterTangentFrame(upB, tB, bB);
    // relative to the body centre: on the 100 km planet absolute coordinates (~1e5) would lose the texel
    float3 rel = posWS - _WaterCentres[bestIndex].xyz;
    float2 pm = float2(dot(rel, tB), dot(rel, bB));   // plane metres
    float scale = max(_WaterCausticParams.x, 0.01);

    // mip from the pixel footprint (the flipbook's mips average to the mean: distant caustics fade, no shimmer)
    float texel = scale / max(_WaterCausticInfo.w, 1.0);
    float lod1 = log2(max(fw / texel, 1e-4));
    if (lod1 > 7.0) return 0.0;   // a texel is far below a pixel: the mean
    float lod2 = lod1 - 0.7049;   // layer 2's texels are 1.63x larger

    float2 warp = float2(WaterCausticNoise(pm / 7.0 + _Time.y * 0.02, 1.0),
                         WaterCausticNoise(pm / 7.0 - _Time.y * 0.017 + 17.3, 2.0)) * 0.8 - 0.4;   // tiles
    float2 uv1 = pm / scale + warp;
    const float cr = 0.79864, sr = 0.60181;   // 37 deg
    float2 uv2 = float2(cr * pm.x - sr * pm.y, sr * pm.x + cr * pm.y) / (scale * 1.63) + float2(0.37, 0.71) - warp * 0.7;
    float dT1 = bestDepth / scale, dT2 = bestDepth / (scale * 1.63);

    float i2 = WaterCausticIntensity(uv2, _WaterCausticInfo.z, dT2, lod2);
    float3 i1 = WaterCausticIntensity(uv1, _WaterCausticInfo.y, dT1, lod1);
    float chroma = _WaterRadii[bestIndex].w;
    if (chroma > 0.0)
    {
        // red and blue a little apart (on layer 1 only)
        i1.r = WaterCausticIntensity(uv1 + float2(chroma, 0.5 * chroma), _WaterCausticInfo.y, dT1, lod1);
        i1.b = WaterCausticIntensity(uv1 - float2(0.5 * chroma, chroma), _WaterCausticInfo.y, dT1, lod1);
    }
    float3 intensity = lerp(i1, i2.xxx, MC_CAUSTIC_LAYER2);   // each layer's mean is ~1
    float slow = 0.6 + 0.7 * WaterCausticNoise(pm / 25.0 + float2(0.011, -0.008) * _Time.y, 5.0);
    float facing = 0.35 + 0.65 * saturate(dot(n, upB));
    return (intensity - 1.0) * (MC_CAUSTIC_CONTRAST * slow * best * sun * facing * _WaterCausticParams.z);
}

// How wet the ground at posWS is (max with the live field's wetness texture while _WaterFieldWetRect.z > 0): 1 under any body's surface and in a band _WaterShoreParams.x above its level,
// fading over the band and outside the body's (slightly widened) ellipse. 0 with no water.
float WaterWetness(float3 posWS)
{
    int count = min((int)_WaterCount, MC_WATER_MAX_CAUSTIC_BODIES);
    float wet = 0.0;
    float band = max(_WaterShoreParams.x, 0.01);
    [loop] for (int i = 0; i < count; i++)
    {
        float3 up = _WaterUps[i].xyz;
        float h = dot(up, posWS) - _WaterLevels[i];   // height above the water
        if (h > band) continue;
        float3 t, b;
        WaterTangentFrame(up, t, b);
        float3 d = posWS - _WaterCentres[i].xyz;
        float2 e = float2(dot(d, t) / max(_WaterRadii[i].x, 1e-3), dot(d, b) / max(_WaterRadii[i].y, 1e-3));
        float inside = 1.0 - smoothstep(1.0, 1.3, length(e));
        wet = max(wet, inside * (1.0 - smoothstep(0.0, band, h)));
    }
    if (_WaterFieldWetRect.z > 0.0)
    {
        // the layer whose floor is nearest the pixel (cave floors and the surface above them each have their own wetness)
        float2 uv = (posWS.xz - _WaterFieldWetRect.xy) / _WaterFieldWetRect.z;
        if (all(uv > 0.0) && all(uv < 1.0))
        {
            float4 fl = SAMPLE_TEXTURE2D_LOD(_WaterFieldFloor, sampler_PointClamp, uv, 0);
            float4 dist = abs(fl - (posWS.y - _WaterFieldWetRect.w));
            float m = min(min(dist.x, dist.y), min(dist.z, dist.w));
            int ch = m == dist.x ? 0 : (m == dist.y ? 1 : (m == dist.z ? 2 : 3));
            float4 w = SAMPLE_TEXTURE2D_LOD(_WaterFieldWet, sampler_WaterFieldWet, uv, 0);
            wet = max(wet, w[ch] * (1.0 - smoothstep(0.5, 1.5, m)));
        }
    }
    return wet;
}

// The water's marks on the ground under and around it: the wet band (darker), then the caustics. Leaves the albedo
// untouched (no multiply at all) without water.
void WaterApplyCaustics(float3 posWS, float3 n, inout half3 albedo)
{
    float3 c = WaterCausticTerm(posWS, n);   // first: it takes the pixel derivatives outside any branch
    if ((int)_WaterCount <= 0 && _WaterFieldWetRect.z <= 0.0) return;
    float wet = WaterWetness(posWS);
    if (wet > 0.0) albedo *= (half)lerp(1.0, _WaterShoreParams.y, wet);
    if (any(c != 0.0)) albedo *= (half3)max(1.0 + c, 0.0);
}

#endif
