#ifndef MC_BIOME_EVALUATE_INCLUDED
#define MC_BIOME_EVALUATE_INCLUDED

// The biome style loop, shared by the terrain shader (SandTerrain.shader) and
// anything else that wants "the terrain's colour here" (Rocks/Rock.shader).
//
// 1. EVALUATE_STYLE: moved here unchanged from SandTerrain.shader. It expands
//    inside the terrain fragment and reads that fragment's locals (uvX/uvY/uvZ,
//    mX/mY/mZ, texAlb, w, wS, camDist, n, up, steep, localHeight, i.positionWS,
//    albedo, emissive, tnX/tnY/tnZ) and the terrain material's properties.
//    w is the linear triplanar weight (Sand and Alien keep it), wS the
//    sharpened one (pow 4, material stack Task 1 / S2) every other style uses;
//    camDist drives the rock near/far scale blend (S3). Material stack Task 5
//    adds: frame (MC_TriFrame), clim (MC_Climate), surf (MC_SurfaceProps) and
//    the SLOT argument (the biome's slot, for _BiomeShadeLayers[SLOT]); the
//    sand uvs uvX/uvY/uvZ are float4 (xy plain, zw detile, origin-relative).
//    Task 6: layered styles shade in Pick -> shared sample -> Shade, so the
//    whole loop holds ONE inlined MC_SampleLayer (TerrainLayers.hlsl).
//    Task 9: also reads ridge (vertex colour R) and vao (vertex colour A).
//    Distance shading T8: also reads sandNrmFade (the sand detail normals' far fade, BiomeSand.hlsl
//    MC_SandNormalFade; 1 = exactly the full sand normals) and sandNX/sandNY/sandNZ (those normals at strength 1,
//    sampled once per pixel before the loop: MC_SandNormals).
//
// 2. MC_BiomeAlbedoAt / MC_BiomeEvaluateAt / MC_BiomeTableColoursAt: for callers
//    without the terrain's locals. Compiled only when the includer defines
//    MC_BIOME_EVALUATE_FUNCTIONS before including this file, AFTER declaring the
//    terrain material properties the style modules read (the same names as in
//    SandTerrain.shader's UnityPerMaterial block: _TexScale, _TexBrightness,
//    _NormalStrength, _RockNormalStrength, _SlopeStart, _SlopeEnd,
//    _TintScale, _TintStrength, the
//    canyon/alien/frost/dolomite/mountain/desert-mountain style properties and
//    the _MainTex/_NormalTex/_RockTex/_RockNormal/_PebbleTex/_PebbleNormal
//    textures, which the modules declare themselves). SandTerrain.shader does
//    not define it, so for the terrain this file is the macro alone.

// Biome style keywords (2026-12-18): SandTerrain.shader's forward pass has one
// shader_feature per style (MC_STYLE_SAND ... MC_STYLE_SULFUR) and
// MCChunkManager enables, on its runtime copy of the material, only the
// styles the active world uses. A disabled style's branch below is
// "if (0 && ...)", so its module is never compiled into that variant -- the
// uber shader's compile time scales with the world's biomes, not all nine.
// No style keyword at all (Rock.shader, a material nobody synced) = every
// module, exactly as before.
#if defined(MC_STYLE_SAND) || defined(MC_STYLE_CANYON) || defined(MC_STYLE_ALIEN) || defined(MC_STYLE_FROST) || defined(MC_STYLE_DOLOMITE) || defined(MC_STYLE_MOUNTAIN) || defined(MC_STYLE_DESERTMTN) || defined(MC_STYLE_PEBBLE) || defined(MC_STYLE_SULFUR)
    #define MC_STYLE_KEYED 1
#else
    #define MC_STYLE_KEYED 0
#endif
#if !MC_STYLE_KEYED || defined(MC_STYLE_SAND)
    #define MC_HAS_SAND 1
#else
    #define MC_HAS_SAND 0
#endif
#if !MC_STYLE_KEYED || defined(MC_STYLE_CANYON)
    #define MC_HAS_CANYON 1
#else
    #define MC_HAS_CANYON 0
#endif
#if !MC_STYLE_KEYED || defined(MC_STYLE_ALIEN)
    #define MC_HAS_ALIEN 1
#else
    #define MC_HAS_ALIEN 0
#endif
#if !MC_STYLE_KEYED || defined(MC_STYLE_FROST)
    #define MC_HAS_FROST 1
#else
    #define MC_HAS_FROST 0
#endif
#if !MC_STYLE_KEYED || defined(MC_STYLE_DOLOMITE)
    #define MC_HAS_DOLOMITE 1
#else
    #define MC_HAS_DOLOMITE 0
#endif
#if !MC_STYLE_KEYED || defined(MC_STYLE_MOUNTAIN)
    #define MC_HAS_MOUNTAIN 1
#else
    #define MC_HAS_MOUNTAIN 0
#endif
#if !MC_STYLE_KEYED || defined(MC_STYLE_DESERTMTN)
    #define MC_HAS_DESERTMTN 1
#else
    #define MC_HAS_DESERTMTN 0
#endif
#if !MC_STYLE_KEYED || defined(MC_STYLE_PEBBLE)
    #define MC_HAS_PEBBLE 1
#else
    #define MC_HAS_PEBBLE 0
#endif
#if !MC_STYLE_KEYED || defined(MC_STYLE_SULFUR)
    #define MC_HAS_SULFUR 1
#else
    #define MC_HAS_SULFUR 0
#endif

            // Shades ONE biome slot with whichever module its style selects.
            // Style values must match Biome.SurfaceStyle:
            // 0=Sand,1=Canyon,2=Alien,3=Frost,4=Dolomite,5=Mountain,6=DesertMountain,7=PebbleCanyon,8=Sulfur.
            // FLATCOL/STEEPCOL/LINES are that biome's table entries.
            #define EVALUATE_STYLE(STYLE, FLATCOL, STEEPCOL, LINES, CHW, SLOT) \
                { \
                    int _style = (STYLE); \
                    float4 _layers = _BiomeShadeLayers[SLOT]; \
                    /* 1. pick the (at most two) layers this pixel needs */ \
                    MC_LayerPick _pick = MC_PickNone(); \
                    if (MC_HAS_CANYON && _style == 1) \
                        _pick = PickCanyon(steep, _layers); \
                    else if (MC_HAS_DOLOMITE && _style == 4) \
                        _pick = PickDolomite(n, up, steep, localHeight, _DoloScreeStart, _DoloScreeEnd, (LINES).x, (LINES).y, _layers, clim, ridge); \
                    else if (MC_HAS_MOUNTAIN && _style == 5) \
                        _pick = PickMountain(frame, i.positionWS, n, up, localHeight, _MtnRockSlope, _MtnRockSlopeWidth, _MtnBandSpacing, \
                                             (LINES).z, (LINES).w, (LINES).y, _layers, clim, ridge); \
                    else if (MC_HAS_DESERTMTN && _style == 6) \
                        _pick = PickDesertMountain(frame, i.positionWS, n, up, localHeight, _DsrtSandSlope, _DsrtSandSlopeWidth, \
                                                   (LINES).x, (LINES).y, _layers); \
                    /* 2. the ONE shared layer-sampling site */ \
                    MC_LayerSample _s1 = (MC_LayerSample)0, _s2 = (MC_LayerSample)0; \
                    [loop] for (int _k = 0; _k < _pick.count; _k++) \
                    { \
                        int _l = _k == 0 ? _pick.layer1 : _pick.layer2; \
                        MC_LayerSample _smp = MC_SampleLayer(frame, _l, (half)_TerrainLayerA[_l].w * _RockNormalStrength); \
                        if (_k == 0) _s1 = _smp; else _s2 = _smp; \
                    } \
                    /* 3. shade */ \
                    if (MC_HAS_SAND && _style == 0) \
                        EvaluateSand(sandNX, sandNY, sandNZ, texAlb, FLATCOL, STEEPCOL, steep, _NormalStrength, sandNrmFade, \
                                     CHW, albedo, tnX, tnY, tnZ, surf); \
                    else if (MC_HAS_CANYON && _style == 1) \
                        ShadeCanyon(frame, _pick, _s1, i.positionWS, texAlb, _CanyonFloorColor.rgb, \
                                    _Layer1Color.rgb, _Layer2Color.rgb, _Layer3Color.rgb, _Layer4Color.rgb, \
                                    _LayerScale, _LayerDistortion, _LayerSharpness, _LayerNoiseScale, \
                                    _SubLayerScale, _SubLayerIntensity, steep, localHeight, clim, ridge, \
                                    CHW, albedo, tnX, tnY, tnZ, surf); \
                    else if (MC_HAS_ALIEN && _style == 2) \
                        EvaluateAlien(i.positionWS, w, FLATCOL, STEEPCOL, _PebbleTexScale, steep, _NormalStrength, \
                                      CHW, albedo, tnX, tnY, tnZ); \
                    else if (MC_HAS_DOLOMITE && _style == 4) \
                        ShadeDolomite(frame, _pick, _s1, _s2, i.positionWS, n, up, localHeight, FLATCOL, STEEPCOL, \
                                      _DoloBandColor.rgb, _DoloScreeColor.rgb, \
                                      _DoloBandSpacing, _DoloBandDistortion, _DoloBandContrast, _layers, \
                                      clim, ridge, vao, \
                                      CHW, albedo, tnX, tnY, tnZ, surf); \
                    else if (MC_HAS_MOUNTAIN && _style == 5) \
                        ShadeMountain(frame, _pick, _s1, _s2, i.positionWS, n, up, FLATCOL, STEEPCOL, \
                                      _MtnRockColor2.rgb, _MtnScreeColor.rgb, _MtnSnowColor.rgb, \
                                      _MtnBandContrast, _layers, clim, ridge, vao, \
                                      CHW, albedo, tnX, tnY, tnZ, surf); \
                    else if (MC_HAS_DESERTMTN && _style == 6) \
                        ShadeDesertMountain(frame, _pick, _s1, i.positionWS, localHeight, sandNX, sandNY, sandNZ, texAlb, \
                                            FLATCOL, STEEPCOL, _DsrtBandColor.rgb, _DsrtVarnishColor.rgb, \
                                            _DsrtBandSpacing, _DsrtBandContrast, _DsrtVarnish, (LINES).x, \
                                            _NormalStrength, sandNrmFade, clim, ridge, \
                                            CHW, albedo, tnX, tnY, tnZ, surf); \
                    else if (MC_HAS_PEBBLE && _style == 7) \
                        ShadePebbleCanyon(i.positionWS, n, localHeight, CHW, albedo, tnX, tnY, tnZ); \
                    else if (MC_HAS_SULFUR && _style == 8) \
                        ShadeSulfur(i.positionWS, n, CHW, albedo, tnX, tnY, tnZ); \
                    else if (MC_HAS_FROST && _style == 3) \
                        EvaluateFrost(frame, i.positionWS, wS, steep, FLATCOL, STEEPCOL, _FrostCrackColor.rgb, \
                                      _FrostGlowColor.rgb, _FrostGlowStrength, _FrostScale, _FrostCrackFreq, _FrostCrackWidth, \
                                      _FrostWarpStrength, _FrostBumpStrength, _FrostSparkleStrength, \
                                      CHW, albedo, emissive, tnX, tnY, tnZ, surf); \
                }

#endif // MC_BIOME_EVALUATE_INCLUDED

#if defined(MC_BIOME_EVALUATE_FUNCTIONS) && !defined(MC_BIOME_EVALUATE_FUNCTIONS_INCLUDED)
#define MC_BIOME_EVALUATE_FUNCTIONS_INCLUDED

#include "BiomeSelectGlobals.hlsl"
#include "BiomeCommon.hlsl"
#include "BiomeSand.hlsl"
#include "BiomeCanyon.hlsl"
#include "BiomeAlien.hlsl"
#include "BiomeFrost.hlsl"
#include "BiomeDolomite.hlsl"
#include "BiomeMountain.hlsl"
#include "BiomeDesertMountain.hlsl"
#include "BiomePebbleCanyon.hlsl"
#include "BiomeSulfur.hlsl"
#include "TerrainLayers.hlsl"
#include "TerrainClimate.hlsl"
#include "TerrainLighting.hlsl"

// Stands in for the terrain fragment's Varyings so EVALUATE_STYLE expands
// unchanged (it reads i.positionWS).
struct MC_BiomeEvalPixel
{
    float3 positionWS;
};

// "Up" and the height along it, from the biome globals: radial from the planet
// centre in planet mode, otherwise world +Y with localHeight = y (what the
// terrain gets from its own _UseSphericalUp/_PlanetCenter in the same world).
void MC_BiomeUpAt(float3 posWS, out float3 up, out float localHeight)
{
    if (_BiomeSelFlags.x > 0.5)
    {
        float3 rel = posWS - _BiomeSelPlanet.xyz;
        up = rel / max(length(rel), 1e-4);
        localHeight = dot(rel, up);
    }
    else
    {
        up = float3(0, 1, 0);
        localHeight = posWS.y;
    }
}

// The terrain's albedo (before lighting) at a world position for a surface
// with normal nrmWS: the same triplanar setup, per-pixel biome weights and
// style loop as SandTerrain.shader's fragment, plus its brightness and
// large-scale tint. steepOverride < 0 uses the terrain's own slope tint
// (_SlopeStart/_SlopeEnd); 0..1 forces the flat (0) .. steep (1) colour.
// The detail normals the modules accumulate are discarded.
void MC_BiomeEvaluateAt(float3 posWS, float3 nrmWS, half steepOverride, out half3 albedo, out half3 emissive)
{
    MC_BiomeEvalPixel i;
    i.positionWS = posWS;

    float3 n = normalize(nrmWS);
    float3 w = abs(n);
    w /= max(w.x + w.y + w.z, 1e-4);
    float3 wS = pow(abs(n), 4.0);              // sharpened, for the non-sand styles (as the terrain)
    wS /= max(dot(wS, 1.0), 1e-4);
    float camDist = distance(_WorldSpaceCameraPos, posWS);
    // origin-relative frame and sand uvs, as SandTerrain's fragment (no vertex
    // stage here: the subtraction happens at the pixel)
    MC_TriFrame frame = MC_MakeTriFrame(posWS - _TerrainUVOrigin.xyz, n, camDist);
    float invS = 1.0 / max(_TexScale, 0.01);
    float4 uvX = float4(MC_OriginUV(frame, 0, invS, _TerrainSandOriginUV[0].xy), MC_OriginDetileUV(frame, 0, invS, _TerrainSandOriginUV[0].zw));
    float4 uvY = float4(MC_OriginUV(frame, 1, invS, _TerrainSandOriginUV[1].xy), MC_OriginDetileUV(frame, 1, invS, _TerrainSandOriginUV[1].zw));
    float4 uvZ = float4(MC_OriginUV(frame, 2, invS, _TerrainSandOriginUV[2].xy), MC_OriginDetileUV(frame, 2, invS, _TerrainSandOriginUV[2].zw));
    half mX = DetileMask(i.positionWS.zy * invS);   // absolute: the mask noise is not periodic
    half mY = DetileMask(i.positionWS.xz * invS);
    half mZ = DetileMask(i.positionWS.xy * invS);

    float3 up;
    float localHeight;
    MC_BiomeUpAt(posWS, up, localHeight);

    half steep;
    if (steepOverride < 0.0h)
    {
        half cosStart = cos(radians(_SlopeStart));
        half cosEnd = cos(radians(_SlopeEnd));
        steep = 1.0h - smoothstep(cosEnd, cosStart, (half)saturate(dot(n, up)));
    }
    else
    {
        steep = saturate(steepOverride);
    }

    float bw[MC_MAX_BIOMES];
    int biomeCount;
    MC_BiomeShadeWeights(i.positionWS, bw, biomeCount);

    half3 texAlb = SandDetailAlbedo(uvX, uvY, uvZ, mX, mY, mZ, w);
    MC_Climate clim = MC_ClimateAt(posWS, up, localHeight, bw, biomeCount);
    MC_SurfaceProps surf = MC_SurfaceInit();   // discarded: no lighting here
    half ridge = 0.0h, vao = 1.0h;             // no terrain vertex here: no ridge, unoccluded
    half sandNrmFade = 1.0h;                   // the detail normals are discarded here: no far fade needed
    half3 sandNX, sandNY, sandNZ;
    MC_SandNormals(frame, invS, uvX, uvY, uvZ, mX, mY, mZ, sandNrmFade, sandNX, sandNY, sandNZ);

    albedo = 0;
    emissive = 0;
    half3 tnX = 0, tnY = 0, tnZ = 0;

    [loop] for (int b = 0; b < biomeCount; b++)
    {
        half chw = (half)bw[b];
        if (chw > 0.003h)
        {
            int style = (int)round(_BiomeShadeA[b].x);
            half3 flatCol = (half3)_BiomeShadeFlat[b].rgb;
            half3 steepCol = (half3)_BiomeShadeSteep[b].rgb;
            float4 lines = _BiomeShadeLines[b];
            EVALUATE_STYLE(style, flatCol, steepCol, lines, chw, b)
        }
    }

    float tv = VNoise(i.positionWS.xz / max(_TintScale, 0.5));
    half tintVar = 1.0h + (half)(tv - 0.5) * 2.0h * _TintStrength;
    albedo *= _TexBrightness * tintVar;
}

void MC_BiomeAlbedoAt(float3 posWS, float3 nrmWS, out half3 albedo)
{
    half3 emissive;
    MC_BiomeEvaluateAt(posWS, nrmWS, -1.0h, albedo, emissive);
}

// The biome table colours at a position, without textures: the weighted
// flat/steep colours of every biome present, plus the dominant and runner-up
// biomes' own colours and style (runner-up = dominant when only one is present).
// domCover is the dominant biome's Biome.RockCover (0 lichen, 1 moss, 2 snow), from _BiomeShadeA.w.
// Cheap: no texture samples.
void MC_BiomeTableColoursAt(float3 posWS,
                            out half3 mixFlat, out half3 mixSteep,
                            out half3 domFlat, out half3 domSteep, out int domStyle, out int domCover,
                            out half3 secFlat, out half3 secSteep)
{
    float bw[MC_MAX_BIOMES];
    int biomeCount;
    MC_BiomeShadeWeights(posWS, bw, biomeCount);

    mixFlat = 0; mixSteep = 0;
    int dom = 0, sec = -1;
    float domW = -1.0, secW = -1.0;
    [loop] for (int b = 0; b < biomeCount; b++)
    {
        mixFlat += (half3)_BiomeShadeFlat[b].rgb * (half)bw[b];
        mixSteep += (half3)_BiomeShadeSteep[b].rgb * (half)bw[b];
        if (bw[b] > domW) { sec = dom; secW = domW; dom = b; domW = bw[b]; }
        else if (bw[b] > secW) { sec = b; secW = bw[b]; }
    }
    if (sec < 0 || secW < 0.02) sec = dom;
    domFlat = (half3)_BiomeShadeFlat[dom].rgb;
    domSteep = (half3)_BiomeShadeSteep[dom].rgb;
    domStyle = (int)round(_BiomeShadeA[dom].x);
    domCover = (int)round(_BiomeShadeA[dom].w);
    secFlat = (half3)_BiomeShadeFlat[sec].rgb;
    secSteep = (half3)_BiomeShadeSteep[sec].rgb;
}

#endif // MC_BIOME_EVALUATE_FUNCTIONS
