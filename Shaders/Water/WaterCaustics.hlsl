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
//
// The live water field (WaterFieldWetness, while _WaterFieldWetRect.z > 0) adds, per column and layer (1 texel per
// column, a channel per layer, heights relative to _WaterFieldWetRect.w; read through WaterFieldAt, a bilinear
// reconstruction over the four columns around a point, each with its own layer - 2026-12-19 grid fix):
//   _WaterFieldFloor    each layer's floor (6e4 = no layer)
//   _WaterFieldSurf     each layer's water surface, floor + depth (a dry layer: its floor; -6e4 = no layer)
//   _WaterFieldFlow     (Sky layer ? 1 : -1) * (1 + speed m/s), 0 = no layer
//   _WaterFieldCaustics x reflected strength (0 = off), y height above the water by which they are gone (m), z the
//                       horizontal distance fade (m, e-folding), w the reflected pattern's size (x the underwater tile)
//   _WaterFieldCaustics2 x the flipbook frame at the fast-water rate, y the field water's underwater caustic strength
// and with them two terms:
//   underwater  WaterCausticTerm also takes the field water over the pixel's own column (open-sky layers only: no sun
//               underground), the same response and pattern as a registered body
//   reflected   WaterReflectedCaustics: light bouncing off the water surface onto rock ABOVE or BESIDE it (overhangs,
//               cave ceilings, walls and banks). The water is the nearest deep-enough column within MC_REFLECT_NEAR_END m
//               (_WaterFieldNear, one fetch: a dry pixel stops there); gated by depth (none under 0.05 m, full from
//               0.3 m), facing (none on faces pointing up, none on faces turned away from the water), height above the
//               surface and the TRUE horizontal distance to the column (WaterFieldReflectGate, mirrored in
//               WaterFieldWetness.ReflectGate). Lit by the sun (its incidence, and
//               the shadow at the water) on Sky layers, by the point lights (the lantern) on cave layers. ADDED light:
//               callers add albedo * it to the lit colour.
#ifndef MC_WATER_CAUSTICS_INCLUDED
#define MC_WATER_CAUSTICS_INCLUDED
#include "../Sky/SkyShadow.hlsl"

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
TEXTURE2D(_WaterFieldFloor);  // RGBAFloat: each layer's floor height relative to _WaterFieldWetRect.w
TEXTURE2D(_WaterFieldSurf);   // RGBAFloat: each layer's water surface relative to _WaterFieldWetRect.w (a dry layer: its floor; -6e4 = no layer)
TEXTURE2D(_WaterFieldFlow);   // RGBAHalf: (Sky ? 1 : -1) * (1 + speed m/s); 0 = no layer
float4 _WaterFieldCaustics;   // x reflected strength, y height fade (m), z distance fade (m), w pattern scale
float4 _WaterFieldCaustics2;  // x fast-water frame, y underwater strength on field water, zw reflected depth gate (min, full) m (0 = 0.3 / 0.8)
TEXTURE2D(_WaterFieldNear);   // RGHalf: the offset in cells (x, z) from this column to the nearest column with deep-enough water (any layer) within MC_REFLECT_NEAR_END m; x over 1e3 = none (WaterFieldWet.compute CSNearCol)
float4 _WaterFieldNearInfo;   // x cell size (m), y cells per side, z 1 when _WaterFieldNear is bound, w 1 / cells per side
float4 _WaterFieldCaustics3;  // x underwater fade-in depth from the waterline (m; 0 = 0.45), y underwater strength in CAVE water (lit by the lamps; 0 = off), z 1 when the window has any cave (non-sky) water layer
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

// The flipbook pattern at plane metres pm, `depth` m under the surface, layer 1 at mip lod1: two layers (warped,
// red/blue split by `chroma` on layer 1) and the slow modulation. Mean ~0: the brightness change before the weights.
float3 WaterCausticPattern(float2 pm, float depth, float lod1, float chroma)
{
    float scale = max(_WaterCausticParams.x, 0.01);
    float lod2 = lod1 - 0.7049;   // layer 2's texels are 1.63x larger
    float2 warp = float2(WaterCausticNoise(pm / 7.0 + _Time.y * 0.02, 1.0),
                         WaterCausticNoise(pm / 7.0 - _Time.y * 0.017 + 17.3, 2.0)) * 0.8 - 0.4;   // tiles
    float2 uv1 = pm / scale + warp;
    const float cr = 0.79864, sr = 0.60181;   // 37 deg
    float2 uv2 = float2(cr * pm.x - sr * pm.y, sr * pm.x + cr * pm.y) / (scale * 1.63) + float2(0.37, 0.71) - warp * 0.7;
    float dT1 = depth / scale, dT2 = depth / (scale * 1.63);

    float i2 = WaterCausticIntensity(uv2, _WaterCausticInfo.z, dT2, lod2);
    float3 i1 = WaterCausticIntensity(uv1, _WaterCausticInfo.y, dT1, lod1);
    if (chroma > 0.0)
    {
        // red and blue a little apart (on layer 1 only)
        i1.r = WaterCausticIntensity(uv1 + float2(chroma, 0.5 * chroma), _WaterCausticInfo.y, dT1, lod1);
        i1.b = WaterCausticIntensity(uv1 - float2(0.5 * chroma, chroma), _WaterCausticInfo.y, dT1, lod1);
    }
    float3 intensity = lerp(i1, i2.xxx, MC_CAUSTIC_LAYER2);   // each layer's mean is ~1
    float slow = 0.6 + 0.7 * WaterCausticNoise(pm / 25.0 + float2(0.011, -0.008) * _Time.y, 5.0);
    return (intensity - 1.0) * slow;
}

// The field water's own underwater depth response (W3, 2026-12-19): full to MC_FIELD_CAUSTIC_FULL m, then e-folding over
// _WaterFieldCaustics3.w m (WaterField.underwaterCausticDepthFade, 6 m; the bodies' depthFade when unset). Clear water
// keeps a visible pattern for several metres: 0.8 at 4 m, 0.5 at 6 m, 0.3 at 9 m.
#define MC_FIELD_CAUSTIC_FULL 2.5
// Each column's layer for a pixel: the highest floor at most this far over the pixel (the lake bed sloping under its
// column's floor still reads the lake; a cave under a lake's column reads its own, nearer floor; a wall under a column's
// floor is reached through the water columns beside it). Mirror: WaterFieldWetness.UnderwaterLayer. (2026-12-19: it
// replaced the 4 m wall guard and the lower-cavity test, MC_FIELD_CAUSTIC_WALL / _LOWER, which were per column.)
#define MC_FIELD_CAUSTIC_UNDER 1.0
float WaterFieldDepthResponse(float depth, float ramp, float bodyFade)
{
    float fade = _WaterFieldCaustics3.w > 0.0 ? _WaterFieldCaustics3.w : bodyFade;
    return smoothstep(0.0, ramp, depth) * exp(-max(depth - MC_FIELD_CAUSTIC_FULL, 0.0) / max(fade, 1e-3));
}

// How much a column's water counts, by its depth: in over 0.5 .. 1.5 cm (WaterFieldCorners.compute's WCWeight: the water
// the surface draws). It was a switch at 1 cm per column.
float WaterFieldWetW(float depth) { return smoothstep(0.005, 0.015, depth); }

// Soft participation (round 1): a column's layer takes part over MC_FIELD_JOIN m as the pixel rises past its floor
// (+ tol), and the result fades out with the participating weight over 0 .. MC_FIELD_PART_FULL instead of being
// renormalised to full: a column joining or leaving never steps (it drew per-column stripes on walls and a staircase of
// lines on cliffs).
#define MC_FIELD_JOIN 0.25
#define MC_FIELD_PART_FULL 0.25
// The underwater lookup is taken this many cells out along a WALL's normal (xz): a wall's own columns are rock (the
// sim samples the ground at column centres), the water it faces is beside it. Only on walls (|n.xz| 0.6 .. 0.85,
// about 37 .. 58 degrees and steeper): on a sloping bed the push would compare the ground with the surface downhill,
// lower by more than a film's depth.
#define MC_FIELD_WALL_PUSH 0.5

// The live field's water around xz for the cavity at height py (relative to _WaterFieldWetRect.w), reconstructed
// BILINEARLY from the four columns around xz (texel centres). 2026-12-19 grid fix: it was one point fetch of the pixel's
// own column, so every column was a square of its own depth and surface - squares in the caustics on the bed and on
// roofs and walls over shallow water, a sawtooth on slopes (the column's flat surface against the sloping ground), and
// no caustics on an underwater wall or bank whose own column is dry or rock. Each column brings its layers top down
// (channels are bottom up, per column: a cave under one column shifts the indices of the next): each layer takes
// saturate((py + tol - floor) / MC_FIELD_JOIN) of what the layers over it left, so the highest floor at or under
// py + tol dominates and a layer hands over to the one under it smoothly. Out: depth (every taking part, a dry one as 0),
// surf (over the WET ones only, by WaterFieldWetW: a dry bank never lifts the water's level), fl, fv (sky sign *
// (1 + speed)), each blended over the weight taking part. Returns that weight (0 .. 1): callers fade by it
// (WaterFieldPart). 12 fetches.
float WaterFieldAt(float2 xz, float py, float tol, out float depth, out float surf, out float fl, out float fv)
{
    depth = 0.0; surf = 0.0; fl = 0.0; fv = 0.0;
    int n = max((int)_WaterFieldNearInfo.y, 1);
    float2 t = (xz - _WaterFieldWetRect.xy) / _WaterFieldWetRect.z * n - 0.5;
    int2 p0 = (int2)floor(t);
    float2 f = t - (float2)p0;
    float wsum = 0.0, wwet = 0.0;
    [unroll] for (int k = 0; k < 4; k++)
    {
        int2 p = clamp(p0 + int2(k & 1, k >> 1), 0, n - 1);
        float w = ((k & 1) ? f.x : 1.0 - f.x) * ((k & 2) ? f.y : 1.0 - f.y);
        float4 F = LOAD_TEXTURE2D(_WaterFieldFloor, p);
        float4 S = LOAD_TEXTURE2D(_WaterFieldSurf, p);
        float4 V = LOAD_TEXTURE2D(_WaterFieldFlow, p);
        float rem = 1.0;
        [unroll] for (int c = 3; c >= 0; c--)
        {
            float take = S[c] > -1e4 ? rem * saturate((py + tol - F[c]) / MC_FIELD_JOIN) : 0.0;
            rem -= take;
            float wl = w * take;
            float d = max(S[c] - F[c], 0.0);
            float ww = wl * WaterFieldWetW(d);
            wsum += wl; depth += wl * d; fl += wl * F[c]; fv += wl * V[c];
            wwet += ww; surf += ww * S[c];
        }
    }
    if (wsum <= 1e-6) return 0.0;
    depth /= wsum; fl /= wsum; fv /= wsum;
    surf = wwet > 1e-6 ? surf / wwet : fl + depth;
    return wsum;
}
float WaterFieldPart(float wsum) { return saturate(wsum / MC_FIELD_PART_FULL); }

// The field water over a pixel, for the underwater caustics (open-sky ones in WaterCausticTerm, cave ones in
// WaterReflectedCaustics): ONE lookup per fragment, cached (round 1: the two took the same 12 fetches each). x the
// blended depth, y the surface, z the sky sign * (1 + speed), w the participation fade; all 0 without water.
static bool g_WaterFieldHave = false;
static float4 g_WaterField = 0.0;
void WaterFieldLookUnder(float3 posWS, float3 n)
{
    if (g_WaterFieldHave) return;   // the second caller of a fragment: folded away (statically true there)
    g_WaterFieldHave = true;
    g_WaterField = 0.0;
    if (_WaterFieldWetRect.z <= 0.0) return;
    float2 xz = posWS.xz + n.xz * (MC_FIELD_WALL_PUSH * _WaterFieldNearInfo.x * smoothstep(0.6, 0.85, length(n.xz)));
    float2 uv = (xz - _WaterFieldWetRect.xy) / _WaterFieldWetRect.z;
    if (any(uv <= 0.0) || any(uv >= 1.0)) return;
    // one bilinear fetch of the wetness (same texel centres as WaterFieldAt's taps; wet >= depth / 1 cm): no water in
    // any of the four columns, nothing to reconstruct - dry terrain stops here
    float4 wet = SAMPLE_TEXTURE2D_LOD(_WaterFieldWet, sampler_WaterFieldWet, uv, 0);
    if (dot(wet, 1.0) <= 0.0) return;
    float py = posWS.y - _WaterFieldWetRect.w;
    float wd, sf, fl, fv;
    float ws = WaterFieldAt(xz, py, MC_FIELD_CAUSTIC_UNDER, wd, sf, fl, fv);
    if (ws > 0.0) g_WaterField = float4(wd, sf, fv, WaterFieldPart(ws));
}

// The live field's water over posWS: the weight (as a body's inside * response * strength) and the depth under its
// surface, from the cached WaterFieldLookUnder (taken by WaterCausticTerm first). Each column's layer: the highest floor
// at most MC_FIELD_CAUSTIC_UNDER m over the pixel (a cave under a lake's column has its own floor nearer; a wall or the
// bed under a column's floor is reached through the water columns beside it). Open-sky water only (no sun underground):
// the blended sky sign fades it out across a cave mouth.
float WaterFieldUnderwater(float3 posWS, float3 n, float depthFade, out float depth)
{
    depth = 0.0;
    WaterFieldLookUnder(posWS, n);
    float4 r = g_WaterField;
    if (_WaterFieldCaustics2.y <= 0.0 || r.w <= 0.0) return 0.0;
    float d = r.y - (posWS.y - _WaterFieldWetRect.w);
    float wet = WaterFieldWetW(r.x) * saturate(r.z) * r.w;
    if (d <= 1e-4 || wet <= 0.0) return 0.0;
    depth = d;
    float ramp = _WaterFieldCaustics3.x > 0.0 ? _WaterFieldCaustics3.x : 0.45;
    return WaterFieldDepthResponse(depth, ramp, depthFade) * wet * _WaterFieldCaustics2.y;
}

// The brightness change at posWS (geometric normal n), per channel: albedo *= 1 + term. 0 above every water body,
// with no water and with no flipbook.
float3 WaterCausticTerm(float3 posWS, float3 n)
{
    // the pixel footprint first, outside any branch (derivatives)
    float fw = max(length(ddx(posWS)), length(ddy(posWS)));
    WaterFieldLookUnder(posWS, n);   // first, unconditionally: WaterReflectedCaustics' cave term reuses it

    int count = min((int)_WaterCount, MC_WATER_MAX_CAUSTIC_BODIES);
    if (_WaterCausticInfo2.z < 0.5) return 0.0;
    if (count <= 0 && _WaterFieldWetRect.z <= 0.0) return 0.0;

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
    // the body's plane, relative to its centre (on the 100 km planet absolute coordinates (~1e5) would lose the texel)
    float3 upB = float3(0, 1, 0), rel = 0.0;
    float chroma = 0.0;
    if (best > 0.0)
    {
        upB = _WaterUps[bestIndex].xyz;
        rel = posWS - _WaterCentres[bestIndex].xyz;
        chroma = _WaterRadii[bestIndex].w;
    }
    float fieldDepth;
    float fieldW = WaterFieldUnderwater(posWS, n, depthFade, fieldDepth);
    if (fieldW > best)
    {
        // the field's water: flat, relative to the window's origin
        best = fieldW; bestDepth = fieldDepth;
        upB = float3(0, 1, 0);
        rel = posWS - float3(_WaterFieldWetRect.x, _WaterFieldWetRect.w, _WaterFieldWetRect.y);
        chroma = 0.0;
    }
    if (best <= 0.0) return 0.0;

    float sun = saturate(dot(_MainLightPosition.xyz, upB) * 2.5);   // low sun: weak caustics
    if (sun <= 0.0) return 0.0;
    float3 tB, bB;
    WaterTangentFrame(upB, tB, bB);
    float2 pm = float2(dot(rel, tB), dot(rel, bB));   // plane metres
    float scale = max(_WaterCausticParams.x, 0.01);

    // mip from the pixel footprint (the flipbook's mips average to the mean: distant caustics fade, no shimmer)
    float texel = scale / max(_WaterCausticInfo.w, 1.0);
    float lod1 = log2(max(fw / texel, 1e-4));
    if (lod1 > 7.0) return 0.0;   // a texel is far below a pixel: the mean
    sun *= SkySunShadow(posWS);

    float3 pattern = WaterCausticPattern(pm, bestDepth, lod1, chroma);
    float facing = 0.5 + 0.5 * saturate(dot(n, upB));   // walls get half a floor's
    return pattern * (MC_CAUSTIC_CONTRAST * best * sun * facing * _WaterCausticParams.z);
}

// 0..1: how much of the water's reflected caustic light a surface receives: `depth` m of water, the surface `h` m above
// the water surface and `dist` m horizontally from the water column, its normal's y `ny`. Mirrored on the CPU by
// WaterFieldWetness.ReflectGate (keep the two identical): none under _WaterFieldCaustics2.z (0.05 m) of water, full from .w (0.3 m); none on faces
// pointing straight up (ny over 0.97: flat shores stay plain), full from 0.5 down (slopes, walls, overhangs, ceilings);
// gone `heightFade` m above the surface; e-folding over `distFade` m horizontally, tapered to 0 from
// MC_REFLECT_NEAR_TAPER to MC_REFLECT_NEAR_END m (the near texture's reach: no hard cut where it ends).
#define MC_REFLECT_FACING_FULL 0.5
#define MC_REFLECT_FACING_NONE 0.97
#define MC_REFLECT_NEAR_TAPER 7.25
#define MC_REFLECT_NEAR_END 8.5
float WaterFieldReflectGate(float depth, float h, float dist, float ny, float heightFade, float distFade)
{
    if (h <= 0.0) return 0.0;
    float2 dg = _WaterFieldCaustics2.w > 0.0 ? _WaterFieldCaustics2.zw : float2(0.3, 0.8);   // (min, full) from C#
    float deep = smoothstep(dg.x, max(dg.y, dg.x + 1e-3), depth);
    float facing = 1.0 - smoothstep(MC_REFLECT_FACING_FULL, MC_REFLECT_FACING_NONE, ny);
    float height = 1.0 - smoothstep(0.0, max(heightFade, 0.01), h);
    float graze = exp(-dist / max(distFade, 0.01)) * (1.0 - smoothstep(MC_REFLECT_NEAR_TAPER, MC_REFLECT_NEAR_END, dist));
    return deep * facing * height * graze;
}

// The caustic light the field water reflects onto posWS (geometric normal n, clip position for the light loop): rock
// and terrain above it (overhangs, cave ceilings) and beside it (walls, banks). ADDED light: the caller adds
// albedo * this to its lit colour. Exactly 0 without the field, with strength 0, without the flipbook, on faces
// pointing up and away from deep water.
half3 WaterReflectedCaustics(float3 posWS, float3 n, float4 positionCS)
{
    // the pixel footprint first, outside any branch (derivatives)
    float fw = max(length(ddx(posWS)), length(ddy(posWS)));
    if (_WaterFieldWetRect.z <= 0.0 || (_WaterFieldCaustics.x <= 0.0 && _WaterFieldCaustics3.y <= 0.0) || _WaterCausticInfo2.z < 0.5) return 0.0;
    float py = posWS.y - _WaterFieldWetRect.w;

    // UNDERWATER in cave water (the open-sky layers are WaterCausticTerm's): the pixel under a cave layer's surface
    // (WaterFieldAt, as WaterFieldUnderwater). Lit by the lamps at the surface straight above, through the same light loop below.
    float uwBest = 0.0, uwS = 0.0, uwFv = 0.0;
    if (_WaterFieldCaustics3.y > 0.0 && _WaterFieldCaustics3.z > 0.5)   // z: the window has cave water at all (C#)
    {
        WaterFieldLookUnder(posWS, n);   // WaterCausticTerm's lookup when it ran first (no second fetch)
        float4 r = g_WaterField;
        float d = r.y - py;   // under the surface; cave water only (the blended sky sign)
        if (r.w > 0.0 && d > 1e-4 && r.z < 0.0)
        {
            float2 dg0 = _WaterFieldCaustics2.w > 0.0 ? _WaterFieldCaustics2.zw : float2(0.3, 0.8);
            float ramp = _WaterFieldCaustics3.x > 0.0 ? _WaterFieldCaustics3.x : 0.45;
            float depthFade = max(_WaterCausticParams.w, 1e-3);
            uwBest = smoothstep(dg0.x, max(dg0.y, dg0.x + 1e-3), r.x)   // the water's depth, as the reflected gate
                   * WaterFieldDepthResponse(d, ramp, depthFade) * saturate(-r.z) * r.w;
            uwS = r.y; uwFv = r.z;
        }
    }
    bool underwater = uwBest > 0.001;
    if (!underwater && (n.y >= MC_REFLECT_FACING_NONE || _WaterFieldCaustics.x <= 0.0 || _WaterFieldNearInfo.z < 0.5)) return 0.0;   // faces pointing up catch none (the gate's facing term is 0 there)

    float best = 0.0, bestS = 0.0, bestH = 0.0, fv = 0.0;
    float2 bestXZ = 0.0;
    if (underwater) { best = uwBest; bestS = uwS; bestH = py - uwS; bestXZ = posWS.xz; fv = uwFv; }
    else
    {
        // the nearest column with deep-enough water within MC_REFLECT_NEAR_END m (any direction, any layer): first the
        // pixel's own column (ONE fetch: a pixel with none in reach, most dry terrain, stops here; the gate is 0 at the
        // reach's end anyway), then the four columns around the pixel, BLENDED bilinearly (round 1: one column's entry per
        // pixel switched the water at every cell border - square tabs at the lit patch's rim)
        float2 uvP = (posWS.xz - _WaterFieldWetRect.xy) / _WaterFieldWetRect.z;
        if (any(uvP <= 0.0) || any(uvP >= 1.0)) return 0.0;
        float cell = _WaterFieldNearInfo.x;
        int nC = max((int)_WaterFieldNearInfo.y, 1);
        if (LOAD_TEXTURE2D(_WaterFieldNear, clamp((int2)floor(uvP * nC), 0, nC - 1)).x > 1e3) return 0.0;
        float2 tN = uvP * nC - 0.5;
        int2 pN = (int2)floor(tN);
        float2 fN = tN - (float2)pN;
        float wN = 0.0, dist = 0.0;
        float2 qW = 0.0, to = 0.0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            int2 p = clamp(pN + int2(k & 1, k >> 1), 0, nC - 1);
            float2 off = LOAD_TEXTURE2D(_WaterFieldNear, p).xy;
            if (off.x > 1e3) continue;
            float w = ((k & 1) ? fN.x : 1.0 - fN.x) * ((k & 2) ? fN.y : 1.0 - fN.y);
            float2 xz = _WaterFieldWetRect.xy + ((float2)p + off + 0.5) * cell;   // this column's water column
            float2 toK = xz - posWS.xz;
            // the true horizontal distance to that column (no probe bands) and its nearest point to the pixel (the pixel
            // itself over the column), where the water is reconstructed (WaterFieldAt)
            dist += w * length(max(abs(toK) - 0.5 * cell, 0.0));
            qW += w * clamp(posWS.xz, xz - 0.5 * cell, xz + 0.5 * cell);
            to += w * toK;
            wN += w;
        }
        if (wN <= 1e-6) return 0.0;
        dist /= wN; qW /= wN; to /= wN;
        // a face turned away from the water sees none of it (faces pointing down, and over the water: all, faded in over
        // the first 0.25 m so the column's edge is no line)
        float lenH = length(n.xz);
        float tl = length(to);
        float aimDir = lenH > 0.15 ? smoothstep(-0.25, 0.5, dot(to, n.xz) / max(tl * lenH, 1e-4)) : 1.0;
        float aim = lerp(1.0, aimDir, saturate(dist / 0.25));
        // each column's layer: the highest floor under the pixel (its own cavity: water under another layer's floor is
        // behind rock)
        float wdR, sR, flR, fvR;
        float wsR = WaterFieldAt(qW, py, 0.0, wdR, sR, flR, fvR);
        if (wsR <= 0.0) return 0.0;
        aim *= WaterFieldPart(wsR) * WaterFieldPart(wN);
        best = WaterFieldReflectGate(wdR, py - sR, dist, n.y, _WaterFieldCaustics.y, _WaterFieldCaustics.z) * aim;
        bestS = sR; bestH = py - sR; bestXZ = qW; fv = fvR;
    }
    if (best <= 0.001) return 0.0;

    float speed = max(abs(fv) - 1.0, 0.0);
    float3 waterPos = float3(bestXZ.x, bestS + _WaterFieldWetRect.w, bestXZ.y);

    // the light reaching the water, bounced towards the face (waves spread it: every face over the water gets some,
    // the one facing the mirror ray most)
    float3 light = 0.0;
    float3 Rt = normalize(float3(-n.x * 0.8, 1.0, -n.z * 0.8));   // the light's travel up to the pixel: away from the water, into the face
    if (fv > 0.0)
    {
        // the sun's shadow at the water: one hardware-compare tap, no soft filter (GetMainLight(coord) would inline all
        // three soft-shadow qualities again; the caustics are soft anyway). Screen-space shadows: unshadowed.
        float shadow = 1.0;
    #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE)
        float4 sc = TransformWorldToShadowCoord(waterPos);
        if (!(BEYOND_SHADOW_FAR(sc))) shadow = SAMPLE_TEXTURE2D_SHADOW(_MainLightShadowmapTexture, sampler_LinearClampCompare, sc.xyz);
        shadow = lerp(1.0, shadow, GetMainLightShadowParams().x);   // the light's shadow strength
    #endif
        Light sun = GetMainLight();
        shadow *= SkySunShadow(waterPos);
        float3 Rs = float3(-sun.direction.x, sun.direction.y, -sun.direction.z);   // the sun's mirror ray off still water
        float receive = 0.4 + 0.6 * saturate(dot(-n, Rs));
        light = sun.color * (shadow * saturate(sun.direction.y * 2.5) * receive);
        Rt = normalize(Rt + float3(Rs.x, 0.0, Rs.z) * 0.5);
    }
    else
    {
#if defined(_ADDITIONAL_LIGHTS) || USE_CLUSTER_LIGHT_LOOP
        InputData inputData = (InputData)0;
        inputData.positionWS = posWS;
        inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(positionCS);
        uint lightCount = GetAdditionalLightsCount();
        LIGHT_LOOP_BEGIN(lightCount)
            Light l = GetAdditionalLight(lightIndex, waterPos);
            float3 Rl = float3(-l.direction.x, l.direction.y, -l.direction.z);
            float receive = underwater ? 1.0 : 0.4 + 0.6 * saturate(dot(-n, Rl));
            light += l.color * (l.distanceAttenuation * l.shadowAttenuation * saturate(l.direction.y) * receive);
        LIGHT_LOOP_END
#endif
    }
    if (dot(light, 1.0) <= 1e-5) return 0.0;

    // the pattern on the water under the pixel: back along the light's travel to the water plane, relative to the
    // window's origin (precision); larger and softer than underwater
    float3 rel = posWS - float3(_WaterFieldWetRect.x, _WaterFieldWetRect.w, _WaterFieldWetRect.y);
    float2 pm = underwater ? rel.xz : rel.xz - Rt.xz * (bestH / max(Rt.y, 0.3));   // underwater: straight down from the lamp's surface point
    float scale = max(_WaterCausticParams.x, 0.01) * (underwater ? 1.0 : max(_WaterFieldCaustics.w, 0.05));
    float texel = scale / max(_WaterCausticInfo.w, 1.0);
    float lod = log2(max(fw / texel, 1e-4)) + (underwater ? 0.0 : 1.0);
    float2 warp = float2(WaterCausticNoise(pm / 9.0 + _Time.y * 0.03, 3.0),
                         WaterCausticNoise(pm / 9.0 - _Time.y * 0.025 + 11.1, 4.0)) * 0.8 - 0.4;   // tiles
    float2 uv = pm / scale + warp;
    float frames = _WaterCausticInfo.x;   // the deeper baked depth's slices: softer filaments
    float intensity = underwater ? WaterCausticIntensity(uv, _WaterCausticInfo.y, -bestH / scale, lod)   // the underwater look: sharper with depth
                                 : WaterCausticFrames(uv, _WaterCausticInfo.y, frames, lod);
    float fast = saturate(speed / 2.0);   // faster on fast water: a crossfade to the same pattern at the fast rate
    if (fast > 0.01 && !underwater) intensity = lerp(intensity, WaterCausticFrames(uv, _WaterFieldCaustics2.x, frames, lod), fast);
    float slow = 0.6 + 0.7 * WaterCausticNoise(pm / 25.0 + float2(0.009, -0.007) * _Time.y, 6.0);
    return (half3)(light * (intensity * slow * best * (underwater ? _WaterFieldCaustics3.y : _WaterFieldCaustics.x)));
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
// untouched (no multiply at all) without water. `wet` is WaterWetness(posWS) (0 on the no-water early out), so a
// caller that also needs it (SandTerrain's wet specular) does not evaluate it twice.
void WaterApplyCausticsWet(float3 posWS, float3 n, inout half3 albedo, out float wet)
{
    wet = 0.0;
    float3 c = WaterCausticTerm(posWS, n);   // first: it takes the pixel derivatives outside any branch
    if ((int)_WaterCount <= 0 && _WaterFieldWetRect.z <= 0.0) return;
    wet = WaterWetness(posWS);
    if (wet > 0.0) albedo *= (half)lerp(1.0, _WaterShoreParams.y, wet);
    if (any(c != 0.0)) albedo *= (half3)max(1.0 + c, 0.0);
}

// Same, without the wetness (Rock.shader).
void WaterApplyCaustics(float3 posWS, float3 n, inout half3 albedo)
{
    float wet;
    WaterApplyCausticsWet(posWS, n, albedo, wet);
}

#endif
