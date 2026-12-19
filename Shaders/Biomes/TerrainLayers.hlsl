#ifndef MC_TERRAIN_LAYERS_INCLUDED
#define MC_TERRAIN_LAYERS_INCLUDED

#include "BiomeSelectGlobals.hlsl" // MC_MAX_BIOMES, _BiomeSel*
#include "BiomeCommon.hlsl"

// Terrain layer library (terrain material stack plan, Task 5): samples the
// builder-made texture arrays (Config/TerrainLayers, TerrainLayerBuilder) with
// sharpened triplanar weights, a near and a far scale, origin-relative UVs and
// a procedural macro variation. Globals published by TerrainMaterialStack.cs
// (mirror field for field).
//
// COMPILE TIME: MC_SampleLayer is ONE [loop] over the three projections x two
// scales with one sample site per array, explicit gradients from the frame, so
// each caller inlines a single copy and the skips are legal flow control.
// Call it from a [loop] too when a module needs several layers.

// TerrainLayerId row indices (the table's rows are in id order)
#define MC_LAYER_GRANITE 0
#define MC_LAYER_LIMESTONE 1
#define MC_LAYER_SANDSTONE 2
#define MC_LAYER_SCREE 3
#define MC_LAYER_TURF 4
#define MC_LAYER_SNOW 5
#define MC_LAYER_SOIL 6

TEXTURE2D_ARRAY(_TerrainAlbedoArray); SAMPLER(sampler_TerrainAlbedoArray);   // rgb albedo (sRGB), a height
TEXTURE2D_ARRAY(_TerrainNormalArray); SAMPLER(sampler_TerrainNormalArray);   // rg tangent-space normal (BC5)

float4 _TerrainLayerA[16];      // x 1/tileMetres, y roughness, z specular, w normalStrength
float4 _TerrainLayerB[16];      // x heightBlendDepth, y warm
float4 _TerrainLayerTint[16];   // linear tint
float4 _TerrainLayerFar;        // x farMultiplier, y farBlend start, z farBlend end, w macroStrength
float4 _TerrainLayerMacro;      // x 1/macroScale0, y 1/macroScale1, z layer count, w snow layer index
float4 _TerrainUVOrigin;        // xyz snapped origin (TerrainMaterialStack.UVOriginSnap)
float4 _TerrainLayerOriginUV[48]; // [layer * 3 + projection]: xy frac(origin * invS) near, zw far (double-precision on the CPU)
float4 _TerrainLayerHexCell[48];  // [layer * 3 + projection]: the origin's whole tiles in hex-lattice cells, MC_HexSkew(floor(origin * invS)):
                                  // xy near (zw far: published, unused -- the far scale is one plain sample) (its own array: Unity fixes a global array's length at its first set in a session)
// debug view (menu Marching Cubes/Debug/Terrain Tile Grid): the global keyword MC_TERRAIN_TILE_DEBUG
// (SandTerrain's shader_feature) overlays the tile and chunk grids; compiled out otherwise
float _MC_TerrainTileDebugChunk;  // LOD0 chunk size in metres, for that overlay
float4 _TerrainSandOriginUV[3]; // [projection]: xy frac(origin / _TexScale), zw frac(DetileUV(origin / _TexScale))
float4 _BiomeShadeLayers[MC_MAX_BIOMES];  // x rock, y scree, z ground layer index
float4 _BiomeShadeClimate[MC_MAX_BIOMES]; // x sea-level temperature C, y humidity

// The pixel's triplanar frame. rel is the position relative to
// _TerrainUVOrigin, built in the VERTEX stage (translation difference first)
// so the 1e5 m magnitudes cancel before interpolation.
struct MC_TriFrame
{
    float3 rel;
    float3 wLin;     // linear weights (sand)
    float3 wSharp;   // pow 4 weights (every other style)
    float camDist;
    float3 drx;      // ddx(rel)
    float3 dry;      // ddy(rel)
};

// Call at the top level of the fragment (uniform flow): takes the derivatives.
MC_TriFrame MC_MakeTriFrame(float3 uvPos, float3 n, float camDist)
{
    MC_TriFrame f;
    f.rel = uvPos;
    float3 a = abs(n);
    f.wLin = a / max(a.x + a.y + a.z, 1e-4);
    float3 s = a * a; s *= s;
    f.wSharp = s / max(dot(s, 1.0), 1e-4);
    f.camDist = camDist;
    f.drx = ddx(uvPos);
    f.dry = ddy(uvPos);
    return f;
}

// Plane coordinates of a vector for projection axis 0: zy, 1: xz, 2: xy.
float2 MC_Plane(float3 v, int axis)
{
    return axis == 0 ? v.zy : (axis == 1 ? v.xz : v.xy);
}

// uv of the frame's point for a projection at scale invS: the small
// origin-relative part plus the origin's own frac(origin * invS), which the
// CPU publishes in double (originFrac). Equal to plane(positionWS) * invS
// modulo whole tiles.
float2 MC_OriginUV(MC_TriFrame f, int axis, float invS, float2 originFrac)
{
    return MC_Plane(f.rel, axis) * invS + originFrac;
}

// The detile variant (BiomeCommon.hlsl DetileUV): rotation x 1.37 of the
// relative part plus frac(DetileUV(origin * invS)).
float2 MC_OriginDetileUV(MC_TriFrame f, int axis, float invS, float2 originFrac)
{
    float2 u = MC_Plane(f.rel, axis) * invS;
    return float2(DETILE_ROT_C * u.x - DETILE_ROT_S * u.y, DETILE_ROT_S * u.x + DETILE_ROT_C * u.y) * 1.37 + originFrac;
}

struct MC_LayerSample
{
    half3 albedo;   // tinted, sRGB-decoded by the sampler
    half height;
    half3 tnX, tnY, tnZ;  // tangent-space per projection; flat where skipped
};

// ---- hex-tiling (2026-12-18 T4; after Mikkelsen 2022, "Practical Real-Time Hex-Tiling") ----
//
// A triangle lattice over the tile: every lattice vertex carries its own
// random uv offset; a point blends the three vertices of its triangle by
// barycentric weight^6 x a height contrast, so patches meet along the
// textures' own features instead of a seam. No per-vertex rotation: the
// offsets alone take the tile correlation to ~0 (offline harness), and the
// rotation's sincos and gradient/normal rotations cost ~15 s of the 120 s
// ForwardLit compile budget.
// The lattice is the skewed integer grid sk = (3u - 2v, 4v) of the uv u = (u, v):
// near-equilateral (cell edges 1/3, 0.30, 0.30 tile) and, because the matrix
// is integer, PERIODIC with the tile: a whole-tile shift of the origin is a
// whole-cell shift, published per layer in _TerrainLayerHexCell.xy, so the
// pattern is origin-exact (GlobeOrigin_SnapDoesNotMoveTextures).
float2 MC_HexSkew(float2 u) { return float2(3.0 * u.x - 2.0 * u.y, 4.0 * u.y); }

uint MC_HexHash(int2 v) // murmur3 finalizer on a mixed pair
{
    uint h = uint(v.x) * 1664525u + uint(v.y) * 22695477u + 1013904223u;
    h ^= h >> 16; h *= 2246822519u;
    h ^= h >> 13; h *= 3266489917u;
    h ^= h >> 16;
    return h;
}

// Lines of a debug grid: 1 on the lines of period `period` (metres), ~1.5 px wide.
half MC_GridLine(float2 x, float period, float px)
{
    float2 d = abs(frac(x / period + 0.5) - 0.5) * period;
    return (half)(1.0 - smoothstep(px * 0.75, px * 1.5, min(d.x, d.y)));
}

// ---- distance shading T8: far fades with a look cost ----
// (docs/perf-research/2026-12-19-terrain-shader-cost-lod-priming.md R4 / 3.2.) Look-pass compare knobs (menu
// Marching Cubes/Debug/Distance Shading): a GLOBAL (Shader.SetGlobalVector), never a material property and no
// keyword; in its own cbuffer like _MC_DistShadeOffNoise (below). Unset = 0 = every fade on; a component at 1
// turns that fade off (the old look):
//   x  sand detail normals faded by the normal map's texel footprint (BiomeSand.hlsl MC_SandNormalFade)
//   y  Canyon striations turned into their coverage (BiomeCanyon.hlsl)
//   z  Frost crack field on the dominant projection (BiomeFrost.hlsl)
//   w  triplanar projections under 0.15 skipped (MC_SampleLayer: the terrain layers and Rock)
CBUFFER_START(MC_DistanceShadingFar)
    float4 _MC_DistShadeOff;
CBUFFER_END

// Minor-projection skip: t subtracted from the triplanar weights, clamped at 0 and renormalised, so a projection
// drops out smoothly as t passes its weight (no switch, no seam). t = 0: the weights exactly as given.
float3 MC_ProjectionSkip(float3 w, float t)
{
    float3 s = max(w - t, 0.0);
    return t > 0.0 ? s / max(dot(s, 1.0), 1e-6) : w;
}

// t rising to tMax over a footprint of 0.05 .. 0.2 m per pixel (0.25 lambda .. lambda with lambda 0.2 m: ~47 m ..
// ~190 m head-on at 1080p / 60 degrees; grazing views 2-4x nearer). Below 0.05 m: 0.
float MC_ProjectionSkipT(MC_TriFrame f, float tMax)
{
    return tMax * smoothstep(0.05, 0.2, max(length(f.drx), length(f.dry)));
}

// The generic skip: projections under 0.15 at range (fbm_bandlimit_model.py section 6: the sharpened weights then
// sample 1.43 projections on average instead of 2.01, the linear ones 2.34 instead of 3).
float MC_MinorSkipT(MC_TriFrame f)
{
    return _MC_DistShadeOff.w > 0.5 ? 0.0 : MC_ProjectionSkipT(f, 0.15);
}

// One layer, triplanar with the sharpened weights, near and far scale
// blended over _TerrainLayerFar.yz of camera distance; projections with
// weight < 0.02 skipped (albedo renormalised), near/far fetches skipped at
// blend 0/1. normalStrength scales the normals' xy (UnpackNormalScale rule).
//
// The NEAR scale is hex-tiled (above); it replaces the T2 detile pair, which
// left 35-83 % of the tile repetition (offline harness, 2026-12-18 T4). The
// far scale (6x tile, blended in over 40-150 m) stays one plain sample: its
// repeat is not what shows up close, and the compile budget is tight. Still
// ONE sample site per map: the inner loop runs the three near vertices, then
// the far sample; vertices with barycentric weight < 0.12 (weight^6 < 3e-6)
// are skipped.
MC_LayerSample MC_SampleLayer(MC_TriFrame f, int layer, half normalStrength)
{
    MC_LayerSample o;
    o.albedo = 0;
    o.height = 0;
    o.tnX = half3(0, 0, 1); o.tnY = half3(0, 0, 1); o.tnZ = half3(0, 0, 1);
    layer = clamp(layer, 0, max((int)_TerrainLayerMacro.z - 1, 0));
    float invS = _TerrainLayerA[layer].x;
    float invF = invS / max(_TerrainLayerFar.x, 1.0);
    half farT = (half)smoothstep(_TerrainLayerFar.y, _TerrainLayerFar.z, f.camDist);
    float tSkip = MC_MinorSkipT(f);
    float3 wk = MC_ProjectionSkip(f.wSharp, tSkip);   // T8: minor projections dropped at range
    float wSum = 0.0;
    [loop] for (int p = 0; p < 3; p++)
    {
        float wp = p == 0 ? wk.x : (p == 1 ? wk.y : wk.z);
        if (wp < 0.02) continue;
        float4 org = _TerrainLayerOriginUV[layer * 3 + p];
        float4 cell = _TerrainLayerHexCell[layer * 3 + p];
        float2 pr = MC_Plane(f.rel, p);
        float2 gx = MC_Plane(f.drx, p), gy = MC_Plane(f.dry, p);
        float2 stN = pr * invS + org.xy, stF = pr * invF + org.zw;
        float2 skN = MC_HexSkew(stN);
        float2 bN = floor(skN), fN = skN - bN;
        float up = step(1.0, fN.x + fN.y);   // which triangle of the cell
        float4 aN = 0;   // float: weight^6 is below half's normal range
        float2 nN = 0;
        float sN = 0.0;
        half4 aF = 0;
        half2 nF = 0;
        // distance shading T5: the near taps (j 0..2) only while the near scale still shows (farT < 1), the far
        // tap (j 3) only once it does (farT > 0) -- as the loop's bounds, so a far pixel runs one iteration
        // instead of four and a near one three. The gradients are the frame's (top level), and the taps that run
        // are exactly the ones that ran before.
        int jFirst = farT < 1.0h ? 0 : 3, jEnd = farT > 0.0h ? 4 : 3;
        [loop] for (int j = jFirst; j < jEnd; j++)
        {
            bool isFar = j == 3;
            // vertex j of the triangle and its barycentric weight
            float2 vo = j == 0 ? float2(up, up) : (j == 1 ? float2(1.0 - up, up) : float2(up, 1.0 - up));
            float bw = j == 0 ? abs(1.0 - fN.x - fN.y) : (j == 1 ? lerp(fN.x, 1.0 - fN.x, up) : lerp(fN.y, 1.0 - fN.y, up));
            if (!isFar && bw < 0.12) continue;
            uint h = MC_HexHash(int2(bN + vo + cell.xy) + int2(layer * 7919, 0));
            float2 uv = isFar ? stF : stN + float2(h & 0xffffu, h >> 16) * (1.0 / 65536.0);
            float k = isFar ? invF : invS;
            half4 a = (half4)SAMPLE_TEXTURE2D_ARRAY_GRAD(_TerrainAlbedoArray, sampler_TerrainAlbedoArray, uv, layer, gx * k, gy * k);
            half2 n2 = (half2)(SAMPLE_TEXTURE2D_ARRAY_GRAD(_TerrainNormalArray, sampler_TerrainNormalArray, uv, layer, gx * k, gy * k).rg * 2.0 - 1.0);
            if (isFar) { aF = a; nF = n2; }
            else
            {
                float b2 = bw * bw;
                float ww = b2 * b2 * b2 * (0.4 + 0.6 * a.a);
                aN += a * ww; nN += n2 * ww; sN += ww;
            }
        }
        float iN = (1.0 - farT) / max(sN, 1e-12);
        half4 a = (half4)(aN * iN) + aF * farT;
        half2 nxy = (half2)(nN * iN) + nF * farT;
        // the callers blend the tangent normals with the UNskipped wSharp (SandTerrain's wN, Rock's
        // MC_LayerWorldNormal): fade a skipped projection's detail by wk / wSharp so the normal follows the skip
        // and the cut below (wp < 0.02) is the pre-T8 step again, not a ~17 % one (fix round 1). 1 while t = 0.
        float wSh = p == 0 ? f.wSharp.x : (p == 1 ? f.wSharp.y : f.wSharp.z);
        nxy *= tSkip > 0.0 ? (half)saturate(wp / max(wSh, 1e-4)) : 1.0h;
        half3 tn = half3(nxy * normalStrength, sqrt(saturate(1.0h - dot(nxy, nxy))));
        o.albedo += a.rgb * (half)wp;
        o.height += a.a * (half)wp;
        wSum += wp;
        if (p == 0) o.tnX = tn; else if (p == 1) o.tnY = tn; else o.tnZ = tn;
    }
    half inv = (half)(1.0 / max(wSum, 1e-4));
    o.albedo *= inv * (half3)_TerrainLayerTint[layer].rgb;
    o.height *= inv;
#if defined(MC_TERRAIN_TILE_DEBUG)
    {
        // which grid is the one you see? red: the near tile, blue: the far
        // tile, green: the LOD0 chunks
        int dp = f.wSharp.y >= max(f.wSharp.x, f.wSharp.z) ? 1 : (f.wSharp.x >= f.wSharp.z ? 0 : 2);
        float2 ab = MC_Plane(f.rel + _TerrainUVOrigin.xyz, dp);
        float px = max(length(MC_Plane(f.drx, dp)), length(MC_Plane(f.dry, dp)));
        half nearL = MC_GridLine(ab, 1.0 / invS, px);
        half farL = MC_GridLine(ab, 1.0 / invF, px * 2.0);
        half chunkL = _MC_TerrainTileDebugChunk > 0.0 ? MC_GridLine(ab, _MC_TerrainTileDebugChunk, px * 2.0) : 0.0h;
        o.albedo = lerp(o.albedo, half3(1.0h, 0.1h, 0.1h), nearL);
        o.albedo = lerp(o.albedo, half3(0.1h, 0.3h, 1.0h), farL);
        o.albedo = lerp(o.albedo, half3(0.1h, 1.0h, 0.2h), chunkL);
    }
#endif
    return o;
}

// Height blend of two layers (spec R1.2, Mishkinis): mask weights a1, a2
// (sum 1), heights 0..1, band `depth`. Returns b1; b2 = 1 - b1.
half MC_HeightBlend2(half h1, half a1, half h2, half a2, half depth)
{
    half ma = max(h1 + a1, h2 + a2) - depth;
    half b1 = max(h1 + a1 - ma, 0.0h);
    half b2 = max(h2 + a2 - ma, 0.0h);
    return b1 / max(b1 + b2, 1e-4h);
}

// Brightness variation 1 +- macroStrength at the two macro scales, on the
// ABSOLUTE position (value noise is not periodic; its frequency is low enough
// for float at planet scale). Per layer phase so layers do not vary together.
half MC_LayerMacro(float3 positionWS, int layer)
{
    float2 q = positionWS.xz;
    float n0 = VNoise(q * _TerrainLayerMacro.x + layer * 17.13);
    float n1 = VNoise(q * _TerrainLayerMacro.y - layer * 9.71);
    return (half)(1.0 + _TerrainLayerFar.w * ((n0 - 0.5) + 0.6 * (n1 - 0.5)));
}

// ---- shared layer picking (Task 6) ----
//
// Every layered style shades in two steps around ONE shared sampling site
// (EVALUATE_STYLE): Pick* works out from cheap masks which (at most two)
// layers this pixel needs and caches its masks in data0/data1; the macro
// samples them in one [loop]; Shade* composes. One inlined MC_SampleLayer for
// the whole style loop instead of one per style keeps the fragment's FXC time
// in budget.
struct MC_LayerPick
{
    int count;          // 0, 1 or 2 layers to sample
    int layer1, layer2;
    half w1, w2, w3;    // zone weights of the two sampled zones and the tint-only third
    int z1, z2, z3;     // zone ids (style-defined)
    float4 data0, data1; // style-specific cached masks
};

MC_LayerPick MC_PickNone()
{
    MC_LayerPick p;
    p.count = 0; p.layer1 = 0; p.layer2 = 0;
    p.w1 = 1; p.w2 = 0; p.w3 = 0;
    p.z1 = 0; p.z2 = 0; p.z3 = 0;
    p.data0 = 0; p.data1 = 0;
    return p;
}

// The two strongest of three zone weights (zones 0, 1, 2) into the pick, the
// third as tint-only; layers from the biome's layer set (x rock, y scree,
// z ground) indexed by zone. Scalar picks, no indexed local arrays.
void MC_PickTop2(inout MC_LayerPick p, half wa, half wb, half wc, float4 layerSet)
{
    int z1 = wa >= wb ? (wa >= wc ? 0 : 2) : (wb >= wc ? 1 : 2);
    half w1 = z1 == 0 ? wa : (z1 == 1 ? wb : wc);
    half oA = z1 == 0 ? wb : wa;           // the other two, in zone order
    half oB = z1 == 2 ? wb : wc;
    int zA = z1 == 0 ? 1 : 0;
    int zB = z1 == 2 ? 1 : 2;
    int z2 = oA >= oB ? zA : zB;
    half w2 = oA >= oB ? oA : oB;
    p.z1 = z1; p.z2 = z2; p.z3 = 3 - z1 - z2;
    p.w1 = w1; p.w2 = w2; p.w3 = max(1.0h - w1 - w2, 0.0h);
    p.layer1 = (int)(z1 == 0 ? layerSet.x : (z1 == 1 ? layerSet.y : layerSet.z));
    p.layer2 = (int)(z2 == 0 ? layerSet.x : (z2 == 1 ? layerSet.y : layerSet.z));
    p.count = w2 > 0.002h ? 2 : 1;
}

int MC_ZoneLayer(int zone, float4 layerSet)
{
    return (int)(zone == 0 ? layerSet.x : (zone == 1 ? layerSet.y : layerSet.z));
}

// ---- anti-aliasing of procedural detail (Task 6) ----

// World metres covered by one pixel (from the frame's top-level derivatives).
float MC_Footprint(MC_TriFrame f)
{
    return max(length(f.drx), length(f.dry));
}

// 1 while a feature of `metres` spans several pixels, fading to 0 as it
// shrinks below one: sub-pixel procedural detail averages out instead of
// sparkling as the camera moves.
half MC_DetailFade(MC_TriFrame f, float metres)
{
    return (half)(1.0 - smoothstep(0.25, 1.0, MC_Footprint(f) / max(metres, 1e-4)));
}

// ---- distance shading T6 (docs/perf-research/2026-12-19-terrain-shader-cost-lod-priming.md R3) ----

// Compare knob for the look pass (menu Marching Cubes/Debug/Distance Shading): a GLOBAL (Shader.SetGlobalFloat),
// never a material property and no keyword. Unset = 0 = the band limit on; 1 = every FbmNBL/VNoiseBL gets
// footprint 0, which is exactly FbmN/VNoise. In its own cbuffer, not $Globals: a variant that never reads it (Sulfur)
// drops the whole buffer, and the $Globals layout (every other global's offset) stays as it was.
CBUFFER_START(MC_DistanceShading)
    float _MC_DistShadeOffNoise;
CBUFFER_END

// Metres per pixel for noise over the horizontal plane (positionWS.xz): the xz part of the frame's top-level
// derivatives (smaller than the 3D footprint on walls, where xz noise is stretched along y).
float MC_NoiseFootprintXZ(MC_TriFrame f)
{
    return max(length(f.drx.xz), length(f.dry.xz)) * (_MC_DistShadeOffNoise > 0.5 ? 0.0 : 1.0);
}

// For noise over other or warped domains: the 3D footprint, which no plane's footprint exceeds.
float MC_NoiseFootprint(MC_TriFrame f)
{
    return MC_Footprint(f) * (_MC_DistShadeOffNoise > 0.5 ? 0.0 : 1.0);
}

// Chroma of a colour at unit luminance: biome palette colours tint layer
// textures without changing their brightness.
half3 MC_HueTint(half3 c)
{
    return c / max(dot(c, half3(0.299h, 0.587h, 0.114h)), 1e-3h);
}

#endif
