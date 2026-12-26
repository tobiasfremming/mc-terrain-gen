// Rocks (URP): coloured from the terrain's own biome colouring, varied per instance.
//
// - Body colour: the biome table colours (Biome.colorFlat/colorSteep, weighted by the biome selection) at the
//   rock's PIVOT, computed per vertex; steep colour on faces with dot(n, up) < 0.5, flat on top.
//   The ground blend uses the table colours at the pixel too (ROCK_GROUND_FULL_STYLE 0: no style loop compiled).
// - Per instance, from a hash of the pivot (UNITY_MATRIX_M translation; works with RenderMeshInstanced
//   and with RenderMeshIndirect, whose PROCEDURAL_INSTANCING_ON variant gets the matrix from FloraSetup in
//   FloraIndirect.hlsl -- every pass, the distance fade included):
//   value, hue and saturation jitter, and one mode: plain / two-tone / banded / streaked.
// - Moss, snow or lichen (by chance) on top faces, by the dominant biome's Biome.rockCover (_BiomeShadeA.w).
// - Cavity darkening and edge-wear lightening from the RockMeshBuilder vertex colours
//   (R cavity, 0 = deep; G edge wear; B top-facing; A normalised height above the base).
// - Ground blend: the bottom _GroundBlendHeight of the rock's height (vertex A) fades into the terrain's
//   biome table colour at the PIXEL position (full terrain albedo with ROCK_GROUND_FULL_STYLE 1).
// - Detail noise is in object space, so it does not swim as rocks move. Each octave fades to its mean once it is
//   finer than about two pixels (RockFbm3F, AntiAliasing.hlsl), so far rocks do not sparkle as the camera moves.
// The terrain-style properties (_TexScale ... _DsrtSandSlopeWidth) have the terrain material's names and
// defaults; the Rock Assets builder copies the terrain material's values into Rock.mat.
Shader "MarchingCubes/Rock"
{
    Properties
    {
        [Header(Rock variation)]
        _ValueRange ("Value multiplier (x min, y max)", Vector) = (0.6, 1.35, 0, 0)
        _HueJitter ("Hue jitter (+/-)", Range(0, 0.2)) = 0.04
        _SatRange ("Saturation multiplier (x min, y max)", Vector) = (0.7, 1.2, 0, 0)
        _TwoToneChance ("Two-tone chance", Range(0, 1)) = 0.2
        _BandChance ("Banded chance", Range(0, 1)) = 0.15
        _StreakChance ("Streaked chance", Range(0, 1)) = 0.15
        _LichenAmount ("Lichen chance (biomes with Rock Cover = Lichen)", Range(0, 1)) = 0.3
        _GroundBlendHeight ("Ground blend height (fraction of rock height)", Range(0, 0.5)) = 0.15
        _LichenColor ("Lichen color", Color) = (0.62, 0.62, 0.38, 1)
        _MossColor ("Moss color", Color) = (0.20, 0.30, 0.10, 1)
        _SnowColor ("Snow color", Color) = (0.90, 0.93, 0.97, 1)
        _CavityStrength ("Cavity darkening", Range(0, 1)) = 0.5
        _EdgeWear ("Edge wear lightening", Range(0, 1)) = 0.4
        _DetailScale ("Detail noise scale (object space)", Float) = 6
        _DetailStrength ("Detail noise strength", Range(0, 0.5)) = 0.15
        [Header(Warped rock (a rock type, by place))]
        [NoScaleOffset] _WarpedTex ("Pattern masks (Tools~/RockTextures/bake.py)", 2D) = "gray" {}
        [NoScaleOffset] [Normal] _WarpedNormal ("Warped rock normal", 2D) = "bump" {}
        _WarpedChance ("How much of a fitting biome is this rock (0 = none, 1 = all)", Range(0, 1)) = 0
        _WarpedPatch ("Size of the areas (m)", Range(10, 1000)) = 160
        _WarpedSchemeA ("Scheme 1-4, 0 = none: Sand, Canyon, Alien, Frost", Vector) = (1, 2, 0, 0)
        _WarpedSchemeB ("Scheme: Dolomite, Mountain, Desert Mtn, Pebble Canyon", Vector) = (4, 3, 2, 2)
        _Warped1Light ("1 brown: light", Color) = (1, 1, 1, 1)
        _Warped1Mid ("1 brown: middle", Color) = (0.647, 0.490, 0.349, 1)
        _Warped1Dark ("1 brown: dark", Color) = (0.158, 0.183, 0.180, 1)
        _Warped2Light ("2 red sandstone: light", Color) = (1, 0.86, 0.68, 1)
        _Warped2Mid ("2 red sandstone: middle", Color) = (0.78, 0.43, 0.27, 1)
        _Warped2Dark ("2 red sandstone: dark", Color) = (0.30, 0.13, 0.10, 1)
        _Warped3Light ("3 grey: light", Color) = (0.95, 0.97, 1, 1)
        _Warped3Mid ("3 grey: middle", Color) = (0.53, 0.53, 0.52, 1)
        _Warped3Dark ("3 grey: dark", Color) = (0.17, 0.19, 0.22, 1)
        _Warped4Light ("4 pale limestone: light", Color) = (1, 0.98, 0.93, 1)
        _Warped4Mid ("4 pale limestone: middle", Color) = (0.80, 0.74, 0.65, 1)
        _Warped4Dark ("4 pale limestone: dark", Color) = (0.46, 0.43, 0.41, 1)
        _WarpedTile ("Tile size (m)", Range(0.2, 20)) = 3
        _WarpedNormalStrength ("Bump strength", Range(0, 3)) = 1
        _WarpedBiomeTint ("Colour: 0 = the texture's own, 1 = the biome's rock colour", Range(0, 1)) = 0.25
        [HideInInspector] _RockFadeEye ("Distance fade eye (the scatter's viewer, set per draw by PlantScatter)", Vector) = (0, 0, 0, 0)
        [HideInInspector] _RockFadeEnd ("Distance fade end (m; 0 = no fade, set per draw by PlantScatter)", Float) = 0
        [HideInInspector] _CaveTexture ("Terrain layer texture (caves: dripstones; 1 = on, set per draw)", Float) = 0
        [HideInInspector] _Wetness ("Wetness (caves Task 8A: darker albedo, specular sheen; set per draw for dripstones)", Range(0, 1)) = 0
        [HideInInspector] _CaveV ("Sky visibility (caves Task 7: CaveLight; 1 = open sky, set per draw for cave dripstones)", Float) = 1
        [HideInInspector] _FloraIndirect ("Has the GPU-driven flora path (FloraIndirect.hlsl); PlantScatter checks for it", Float) = 1

        [Header(Terrain style properties copied from the terrain material)]
        _SlopeStart ("Slope tint start (deg)", Range(0, 90)) = 21
        _SlopeEnd   ("Slope tint full (deg)",  Range(0, 90)) = 33
        _ShadowWarmth ("Shadow warmth (bounced sand light)", Range(0, 1)) = 0.55
        _CanyonFloorColor ("Canyon floor sand", Color) = (0.84, 0.58, 0.34, 1)
        _Layer1Color ("Sediment 1 (bottom)", Color) = (0.60, 0.30, 0.20, 1)
        _Layer2Color ("Sediment 2", Color) = (0.70, 0.50, 0.30, 1)
        _Layer3Color ("Sediment 3", Color) = (0.80, 0.60, 0.40, 1)
        _Layer4Color ("Sediment 4 (top)", Color) = (0.90, 0.80, 0.70, 1)
        _LayerScale ("Layer Scale", Range(0.01, 50)) = 0.6
        _LayerDistortion ("Layer Distortion", Range(0, 20)) = 1.5
        _LayerSharpness ("Layer Edge Sharpness", Range(0.1, 10)) = 1.6
        _LayerNoiseScale ("Layer Noise Scale", Range(1, 50)) = 15.0
        _SubLayerScale ("Sub-Layer Scale", Range(0, 100)) = 30.0
        _SubLayerIntensity ("Sub-Layer Intensity", Range(0, 1)) = 0.25
        _RockTex    ("Canyon rock albedo (triplanar)", 2D) = "white" {}
        _RockNormal ("Canyon rock normal", 2D) = "bump" {}
        _RockTexScale ("Rock texture scale (m)", Float) = 6.0
        _RockNormalStrength ("Rock normal strength", Range(0, 3)) = 1.4
        _PebbleTex    ("Alien pebble albedo (triplanar)", 2D) = "white" {}
        _PebbleNormal ("Alien pebble normal", 2D) = "bump" {}
        _PebbleTexScale ("Pebble texture scale (m)", Float) = 1.7
        _FrostCrackColor ("Frost crack color", Color) = (0.14, 0.24, 0.32, 1)
        _FrostGlowColor  ("Frost crack glow color", Color) = (0.35, 0.75, 1.0, 1)
        _FrostGlowStrength ("Frost crack glow strength", Range(0, 2)) = 0.6
        _FrostScale      ("Frost pattern scale (m)", Float) = 9
        _FrostCrackFreq  ("Frost crack density", Range(1, 20)) = 6
        _FrostCrackWidth ("Frost crack width", Range(0.01, 0.5)) = 0.08
        _FrostWarpStrength ("Frost crack warp (organic wiggle)", Range(0, 3)) = 1.2
        _FrostBumpStrength ("Frost bump strength", Range(0, 5)) = 1.5
        _FrostSparkleStrength ("Frost sparkle strength", Range(0, 1)) = 0.35
        _DoloBandColor ("Dolomite band color (alternate stratum)", Color) = (0.86, 0.80, 0.72, 1)
        _DoloScreeColor ("Dolomite scree color", Color) = (0.58, 0.56, 0.53, 1)
        _DoloBandSpacing ("Dolomite band spacing (m)", Range(0.5, 40)) = 6.0
        _DoloBandDistortion ("Dolomite band undulation (m)", Range(0, 20)) = 3.0
        _DoloBandContrast ("Dolomite band contrast", Range(0, 1)) = 0.6
        _DoloScreeStart ("Dolomite scree starts (steep)", Range(0, 1)) = 0.25
        _DoloScreeEnd ("Dolomite scree ends / wall starts (steep)", Range(0, 1)) = 0.75
        _DoloSnowLine ("Dolomite snow line (local height, m; off by default)", Float) = 1000000000
        _DoloSnowBlend ("Dolomite snow blend (m)", Range(1, 100)) = 25
        _MtnRockColor2 ("Mountain rock stratum color", Color) = (0.42, 0.40, 0.38, 1)
        _MtnScreeColor ("Mountain scree color", Color) = (0.50, 0.47, 0.43, 1)
        _MtnSnowColor ("Mountain snow color", Color) = (0.93, 0.95, 0.98, 1)
        _MtnRockSlope ("Mountain rock starts (cos slope)", Range(0, 1)) = 0.80
        _MtnRockSlopeWidth ("Mountain rock slope band", Range(0.01, 0.5)) = 0.14
        _MtnBandSpacing ("Mountain strata spacing (m)", Range(0.5, 60)) = 9
        _MtnBandContrast ("Mountain strata contrast", Range(0, 1)) = 0.35
        _DsrtBandColor ("Desert mountain stratum color", Color) = (0.62, 0.36, 0.22, 1)
        _DsrtVarnishColor ("Desert varnish color", Color) = (0.30, 0.20, 0.16, 1)
        _DsrtBandSpacing ("Desert mountain strata spacing (m)", Range(0.5, 60)) = 7
        _DsrtBandContrast ("Desert mountain strata contrast", Range(0, 1)) = 0.45
        _DsrtVarnish ("Desert varnish strength", Range(0, 1)) = 0.45
        _DsrtSandSlope ("Desert mountain sand holds up to (cos slope)", Range(0, 1)) = 0.86
        _DsrtSandSlopeWidth ("Desert mountain sand slope band", Range(0.01, 0.5)) = 0.12
        _MainTex   ("Sand albedo (triplanar)", 2D) = "white" {}
        _NormalTex ("Sand normal (triplanar)", 2D) = "bump" {}
        _TexScale       ("Texture scale (m per tile)", Float) = 3.5
        _TexBrightness  ("Texture brightness", Range(0.5, 2)) = 1.22
        _NormalStrength ("Normal strength", Range(0, 2)) = 1.0
        _TintScale    ("Large tint variation scale (m)", Float) = 13
        _TintStrength ("Large tint variation strength", Range(0, 0.3)) = 0.06
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
    #include "../FloraIndirect.hlsl"

    CBUFFER_START(UnityPerMaterial)
        float4 _ValueRange;
        half _HueJitter;
        float4 _SatRange;
        half _TwoToneChance;
        half _BandChance;
        half _StreakChance;
        half _LichenAmount;
        half _GroundBlendHeight;
        half4 _LichenColor;
        half4 _MossColor;
        half4 _SnowColor;
        half _CavityStrength;
        half _EdgeWear;
        float _DetailScale;
        half _DetailStrength;
        half _WarpedChance;
        float _WarpedPatch;
        float4 _WarpedSchemeA, _WarpedSchemeB;
        half4 _Warped1Light, _Warped1Mid, _Warped1Dark;
        half4 _Warped2Light, _Warped2Mid, _Warped2Dark;
        half4 _Warped3Light, _Warped3Mid, _Warped3Dark;
        half4 _Warped4Light, _Warped4Mid, _Warped4Dark;
        float _WarpedTile;
        half _WarpedNormalStrength;
        half _WarpedBiomeTint;
        float _RockFadeEnd;
        float4 _RockFadeEye;
        half _CaveV;   // caves Task 7: sky visibility of this draw (CaveDripstones), 1 elsewhere
        half _Wetness; // caves Task 8A: wet dripstones (CaveDripstones), 0 elsewhere
        half _CaveTexture; // caves feedback C2: the terrain layer textures (CaveRockTexture.hlsl), 0 elsewhere
        // terrain style properties: same names as SandTerrain.shader's UnityPerMaterial
        half _SlopeStart;
        half _SlopeEnd;
        half _ShadowWarmth;
        half4 _CanyonFloorColor;
        half4 _Layer1Color;
        half4 _Layer2Color;
        half4 _Layer3Color;
        half4 _Layer4Color;
        float _LayerScale;
        float _LayerDistortion;
        float _LayerSharpness;
        float _LayerNoiseScale;
        float _SubLayerScale;
        half _SubLayerIntensity;
        float _RockTexScale;
        half _RockNormalStrength;
        float _PebbleTexScale;
        half4 _FrostCrackColor;
        half4 _FrostGlowColor;
        half _FrostGlowStrength;
        float _FrostScale;
        float _FrostCrackFreq;
        half _FrostCrackWidth;
        float _FrostWarpStrength;
        half _FrostBumpStrength;
        half _FrostSparkleStrength;
        half4 _DoloBandColor;
        half4 _DoloScreeColor;
        float _DoloBandSpacing;
        float _DoloBandDistortion;
        half _DoloBandContrast;
        half _DoloScreeStart;
        half _DoloScreeEnd;
        float _DoloSnowLine;
        half _DoloSnowBlend;
        half4 _MtnRockColor2;
        half4 _MtnScreeColor;
        half4 _MtnSnowColor;
        half _MtnRockSlope;
        half _MtnRockSlopeWidth;
        float _MtnBandSpacing;
        half _MtnBandContrast;
        half4 _DsrtBandColor;
        half4 _DsrtVarnishColor;
        float _DsrtBandSpacing;
        half _DsrtBandContrast;
        half _DsrtVarnish;
        half _DsrtSandSlope;
        half _DsrtSandSlopeWidth;
        float _TexScale;
        half _TexBrightness;
        half _NormalStrength;
        float _TintScale;
        half _TintStrength;
    CBUFFER_END

    // Distance fade for pebbles and stones (all four passes): the rock's pivot distance to the camera against
    // _RockFadeEnd, fading over its last 15 %, as a screen-door (interleaved-gradient noise) clip. The same pixel
    // pattern in every pass, so the depth, normals and shadow of a fading rock go with its colour. 1 = whole.
    // Every pass computes the fade per vertex (nointerpolation) with the same expression, so the clip is bit-identical
    // across the passes: depth priming draws Forward with ZTest Equal against the DepthNormals prepass, and a pixel
    // the prepass kept but Forward cut would be a hole (Tools~/ShaderParity).
    // _RockFadeEnd and _RockFadeEye are the cull distance and the viewer PlantScatter culls from (set per draw), so
    // the last dithered pixels vanish exactly as the scatter culls, whatever camera renders.
    float RockFadeAt(float3 pivotWS)
    {
        if (_RockFadeEnd <= 0.0) return 1.0;
        return saturate((_RockFadeEnd - distance(pivotWS, _RockFadeEye.xyz)) / (_RockFadeEnd * 0.15));
    }

    void RockFadeClip(float fade, float2 pixel)
    {
        if (fade < 1.0)
            clip(fade - frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715)))) * 0.999 - 0.0005);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:FloraSetup
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../CaveLight.hlsl"

            #define MC_BIOME_EVALUATE_FUNCTIONS 1
            #include "../Biomes/BiomeEvaluate.hlsl"
            #include "../Water/WaterCaustics.hlsl"   // underwater caustics (water Task 12d); no-op without water
            #include "../Sky/SkyShadow.hlsl"
            #include "../Sky/SkyWet.hlsl"
            #include "../AntiAliasing.hlsl"
            #include "../CaveRockTexture.hlsl"

            // Compile weight: by default (0) the full biome style loop (EVALUATE_STYLE, all style modules) is NOT
            // compiled into this shader. The body uses the biome table colours at the pivot (per vertex) and the
            // ground blend the table colours at the pixel. Set to 1 to try the terrain's full albedo for the
            // ground blend (one style-loop expansion per fragment; it made Editor compiles hang).
            #define ROCK_GROUND_FULL_STYLE 0

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float4 color      : COLOR;   // R cavity (0 deep), G edge wear, B top-facing, A height above the base (0..1)
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float3 positionOS : TEXCOORD2;
                nointerpolation float3 pivotWS : TEXCOORD3;
                half   fogFactor  : TEXCOORD4;
                nointerpolation float fade : TEXCOORD11;          // RockFadeAt per vertex, as the depth passes
                // biome table colours at the pivot (constant per instance), from MC_BiomeTableColoursAt
                nointerpolation float4 tabMixFlat  : TEXCOORD5;   // w = dominant biome's Biome.rockCover
                nointerpolation float3 tabMixSteep : TEXCOORD6;
                nointerpolation float3 tabDomFlat  : TEXCOORD7;
                nointerpolation float3 tabDomSteep : TEXCOORD8;
                nointerpolation float3 tabSecFlat  : TEXCOORD9;
                nointerpolation float3 tabSecSteep : TEXCOORD10;
                nointerpolation float4 axisX : TEXCOORD12;        // the rock's x and y axes in the world, length = its scale; w = warped rock scheme
                nointerpolation float3 axisY : TEXCOORD13;
                half4  vcol       : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            // ---- hashes and noise (Rock-prefixed: BiomeCommon owns Hash21/VNoise) ----

            uint3 RockPcg3(uint3 v)
            {
                v = v * 1664525u + 1013904223u;
                v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
                v ^= v >> 16u;
                v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
                return v;
            }

            // Three uniform [0,1) values from a world position (quantised to 1/64 m) and a salt.
            float3 RockHash3(float3 p, uint salt)
            {
                uint3 q = asuint((int3)floor(p * 64.0 + 0.5));
                q ^= uint3(salt, salt * 0x9E3779B9u, salt * 0x85EBCA6Bu);
                return (float3)(RockPcg3(q) >> 8u) * (1.0 / 16777216.0);
            }

            float RockHash13(float3 p)
            {
                p = frac(p * 0.1031);
                p += dot(p, p.zyx + 31.32);
                return frac((p.x + p.y) * p.z);
            }

            float RockVNoise3(float3 p)
            {
                float3 i = floor(p);
                float3 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = RockHash13(i);
                float b = RockHash13(i + float3(1, 0, 0));
                float c = RockHash13(i + float3(0, 1, 0));
                float d = RockHash13(i + float3(1, 1, 0));
                float e = RockHash13(i + float3(0, 0, 1));
                float g = RockHash13(i + float3(1, 0, 1));
                float h = RockHash13(i + float3(0, 1, 1));
                float k = RockHash13(i + float3(1, 1, 1));
                return lerp(lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y),
                            lerp(lerp(e, g, f.x), lerp(h, k, f.x), f.y), f.z);
            }

            float RockFbm3(float3 p)
            {
                return RockVNoise3(p) * 0.5 + RockVNoise3(p * 2.03 + 17.1) * 0.3 + RockVNoise3(p * 4.11 + 41.7) * 0.2;
            }

            // RockFbm3 with each octave faded to its mean (0.5) once it is sub-pixel. footprint: the pixel's size in
            // p's units (object-space footprint x the frequency p was scaled by). Equal to RockFbm3 up close.
            float RockFbm3F(float3 p, float footprint)
            {
                float f0 = MC_AADetailFade(footprint, 1.0), f1 = MC_AADetailFade(footprint, 2.03), f2 = MC_AADetailFade(footprint, 4.11);
                return lerp(0.5, RockVNoise3(p), f0) * 0.5 + lerp(0.5, RockVNoise3(p * 2.03 + 17.1), f1) * 0.3
                     + lerp(0.5, RockVNoise3(p * 4.11 + 41.7), f2) * 0.2;
            }

            float3 RockRgbToHsv(float3 c)
            {
                float4 K = float4(0.0, -1.0 / 3.0, 2.0 / 3.0, -1.0);
                float4 p = lerp(float4(c.bg, K.wz), float4(c.gb, K.xy), step(c.b, c.g));
                float4 q = lerp(float4(p.xyw, c.r), float4(c.r, p.yzx), step(p.x, c.r));
                float d = q.x - min(q.w, q.y);
                float e = 1.0e-10;
                return float3(abs(q.z + (q.w - q.y) / (6.0 * d + e)), d / (q.x + e), q.x);
            }

            float3 RockHsvToRgb(float3 c)
            {
                float3 p = abs(frac(c.xxx + float3(1.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0);
                return c.z * lerp(float3(1, 1, 1), saturate(p - 1.0), c.y);
            }

            // ---- warped rock texture: the user's domain-warp shader, baked still and seamless ----

            TEXTURE2D(_WarpedTex);
            TEXTURE2D(_WarpedNormal);
            SAMPLER(sampler_WarpedTex);
            #define WARPED_MEAN_MASKS half3(0.4526h, 0.7281h, 0.4776h)   // printed by bake.py

            // The rock type of a place: 0 = not this rock, else its colour scheme 1-4. By biome style, in patches of
            // _WarpedPatch metres, so neighbouring rocks are the same rock.
            float RockWarpedScheme(int style, float3 pivot)
            {
                float k = style < 4 ? _WarpedSchemeA[max(style, 0)] : (style < 8 ? _WarpedSchemeB[style - 4] : 0.0);
                float r = RockVNoise3(pivot / max(_WarpedPatch, 1.0)) * 0.7 + RockVNoise3(pivot * 2.7 / max(_WarpedPatch, 1.0) + 31.7) * 0.3;
                // the noise gathers round 0.5: stretch it so the share is about _WarpedChance
                return _WarpedChance > 0.999 || smoothstep(0.2, 0.8, r) < _WarpedChance ? k : 0.0;
            }

            // pattern()'s colour mix, in display space as on Shadertoy
            half3 RockWarpedColour(half3 m, int scheme)
            {
                half3 a = scheme == 1 ? _Warped1Light.rgb : (scheme == 2 ? _Warped2Light.rgb : (scheme == 3 ? _Warped3Light.rgb : _Warped4Light.rgb));
                half3 b = scheme == 1 ? _Warped1Mid.rgb : (scheme == 2 ? _Warped2Mid.rgb : (scheme == 3 ? _Warped3Mid.rgb : _Warped4Mid.rgb));
                half3 c = scheme == 1 ? _Warped1Dark.rgb : (scheme == 2 ? _Warped2Dark.rgb : (scheme == 3 ? _Warped3Dark.rgb : _Warped4Dark.rgb));
                return SRGBToLinear(lerp(lerp(m.r * LinearToSRGB(a), LinearToSRGB(b), m.g), LinearToSRGB(c), m.b));
            }

            // Triplanar in the rock's own axes, in metres, so it neither swims nor stretches with the rock's size.
            // p, dpx, dpy: rock-space metres and their screen derivatives; nR: the normal in the same axes.
            void RockWarpedSurface(float3 p, float3 dpx, float3 dpy, float3 nR, out half3 masks, out float3 nOut)
            {
                float3 w = pow(abs(nR), 4.0);
                w /= max(w.x + w.y + w.z, 1e-4);
                masks = 0;
                float3 d = 0;
                [loop] for (int a = 0; a < 3; a++)
                {
                    float wa = a == 0 ? w.x : (a == 1 ? w.y : w.z);
                    if (wa < 0.02) continue;
                    float2 uv = a == 0 ? p.zy : (a == 1 ? p.xz : p.xy);
                    float2 gx = a == 0 ? dpx.zy : (a == 1 ? dpx.xz : dpx.xy);
                    float2 gy = a == 0 ? dpy.zy : (a == 1 ? dpy.xz : dpy.xy);
                    masks += (half3)(wa * SAMPLE_TEXTURE2D_GRAD(_WarpedTex, sampler_WarpedTex, uv, gx, gy).rgb);
                    float3 t = UnpackNormal(SAMPLE_TEXTURE2D_GRAD(_WarpedNormal, sampler_WarpedTex, uv, gx, gy));
                    float2 s = wa * t.xy / max(t.z, 0.2);
                    d += a == 0 ? float3(0, s.y, s.x) : (a == 1 ? float3(s.x, 0, s.y) : float3(s.xy, 0));
                }
                d -= nR * dot(d, nR);   // bumps tilt the normal, never shorten it
                nOut = normalize(nR + d * _WarpedNormalStrength);
            }

            Varyings Vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                // precise: the same clip position bit for bit in every pass (depth priming)
                precise float3 pws = TransformObjectToWorld(v.positionOS.xyz);
                precise float4 pcs = TransformWorldToHClip(pws);
                o.positionWS = pws;
                o.positionCS = pcs;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.positionOS = v.positionOS.xyz;
                float4x4 m = GetObjectToWorldMatrix();
                o.pivotWS = m._m03_m13_m23;
                o.axisY = m._m01_m11_m21;
                o.fade = RockFadeAt(GetObjectToWorldMatrix()._m03_m13_m23);
                o.fogFactor = ComputeFogFactor(o.positionCS.z);

                // biome weights once per vertex, table colours only (no style loop)
                half3 mixFlat, mixSteep, domFlat, domSteep, secFlat, secSteep;
                int domStyle, domCover;
                MC_BiomeTableColoursAt(o.pivotWS, mixFlat, mixSteep, domFlat, domSteep, domStyle, domCover, secFlat, secSteep);
                o.tabMixFlat = float4((float3)mixFlat, (float)domCover);
                o.axisX = float4(m._m00_m10_m20, RockWarpedScheme(domStyle, o.pivotWS));
                o.tabMixSteep = (float3)mixSteep;
                o.tabDomFlat = (float3)domFlat;
                o.tabDomSteep = (float3)domSteep;
                o.tabSecFlat = (float3)secFlat;
                o.tabSecSteep = (float3)secSteep;
                o.vcol = (half4)v.color;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                RockFadeClip(i.fade, i.positionCS.xy);
                float3 n = normalize(i.normalWS);
                float3 pivot = i.pivotWS;
                float3 pOS = i.positionOS;
                float fp = MC_Footprint(pOS);   // object-space metres per pixel, taken before any branch
                MC_TriFrame caveFrame = MC_CaveRockFrame(i.positionWS, n);   // derivatives at the top level (C2)

                float3 up = float3(0, 1, 0);
                if (_BiomeSelFlags.x > 0.5)
                {
                    float3 rel = pivot - _BiomeSelPlanet.xyz;
                    up = rel / max(length(rel), 1e-4);
                }

                float3 h0 = RockHash3(pivot, 1u);
                float3 h1 = RockHash3(pivot, 2u);
                float3 h2 = RockHash3(pivot, 3u);

                half ndu = (half)dot(n, up);
                half steepR = 1.0h - smoothstep(0.35h, 0.65h, ndu);   // dot(n, up) < 0.5 -> steep colour

                // --- body: the biome table colours at the pivot (from the vertex shader), steep on faces
                // with dot(n, up) < 0.5 ---
                half3 mixFlat = (half3)i.tabMixFlat.xyz, mixSteep = (half3)i.tabMixSteep;
                half3 domFlat = (half3)i.tabDomFlat, domSteep = (half3)i.tabDomSteep;
                half3 secFlat = (half3)i.tabSecFlat, secSteep = (half3)i.tabSecSteep;
                int domCover = (int)round(i.tabMixFlat.w);
                half3 curTab = lerp(mixFlat, mixSteep, steepR);
                half3 body = curTab;

                // --- value / hue / saturation per instance ---
                float3 hsv = RockRgbToHsv(max((float3)body, 0.0));
                hsv.x = frac(hsv.x + (h0.y * 2.0 - 1.0) * _HueJitter);
                hsv.y = saturate(hsv.y * lerp(_SatRange.x, _SatRange.y, h0.z));
                hsv.z *= lerp(_ValueRange.x, _ValueRange.y, h0.x);
                half3 col = (half3)RockHsvToRgb(hsv);

                // object-space detail (does not swim)
                float detail = RockFbm3F(pOS * _DetailScale + h1 * 37.0, fp * _DetailScale);
                col *= 1.0h + (half)(detail - 0.5) * 2.0h * _DetailStrength;

                // --- warped rock, where the place has this rock type ---
                float3 warpDx = ddx(pOS), warpDy = ddy(pOS);   // before the branch
                int scheme = (int)round(i.axisX.w);
                [branch] if (scheme > 0 && _CaveTexture < 0.5h)
                {
                    // rock scales are uniform, so x and y give the whole frame
                    float size = max(length(i.axisX.xyz), 1e-4), k = size / max(_WarpedTile, 0.01);
                    float3 ax = i.axisX.xyz / size, ay = normalize(i.axisY), az = cross(ax, ay);
                    float3 nR = float3(dot(n, ax), dot(n, ay), dot(n, az));
                    half3 masks;
                    float3 nT;
                    RockWarpedSurface(pOS * k + h2 * 7.0, warpDx * k, warpDy * k, nR, masks, nT);
                    half3 tex = RockWarpedColour(masks, scheme);
                    half3 own = tex * (half)lerp(_ValueRange.x, _ValueRange.y, h0.x);
                    col = lerp(own, col * clamp(tex / max(RockWarpedColour(WARPED_MEAN_MASKS, scheme), 0.01h), 0.0h, 3.0h), _WarpedBiomeTint);
                    n = normalize(ax * nT.x + ay * nT.y + az * nT.z);
                }

                // --- mode: two-tone / banded / streaked / plain ---
                float mode = h1.x;
                if (mode < _TwoToneChance)
                {
                    // toward the biome's other colour (flat <-> steep), or the neighbouring biome's
                    half3 other = lerp(domSteep, domFlat, steepR);
                    bool hasNeighbour = dot(abs(secFlat - domFlat) + abs(secSteep - domSteep), half3(1, 1, 1)) > 0.01h;
                    if (h1.y >= 0.5 && hasNeighbour) other = lerp(secFlat, secSteep, steepR);
                    half3 ratio = clamp(other / max(curTab, 0.02h), 0.35h, 2.5h);
                    half mask = (half)smoothstep(0.42, 0.58, RockFbm3(pOS * 1.6 + h1.zxy * 53.0));
                    col = lerp(col, col * ratio, mask * 0.85h);
                }
                else if (mode < _TwoToneChance + _BandChance)
                {
                    // object-space mineral bands, roughly horizontal, on a hashed tilt
                    float3 axis = normalize(float3((h0.z - 0.5) * 1.2, 1.0, (h1.y - 0.5) * 1.2));
                    float freq = lerp(5.0, 14.0, h1.z);
                    float s = dot(pOS, axis) * freq + RockFbm3F(pOS * 2.3 + h0 * 19.0, fp * 2.3) * 3.0;
                    // a sub-pixel band fades to its mean coverage (~0.3) instead of aliasing
                    half band = (half)lerp(0.3, smoothstep(0.55, 0.85, sin(s) * 0.5 + 0.5), MC_AADetailFade(fp, freq * 0.15915494));
                    half3 tone = (h0.y > 0.5) ? col * 1.35h + 0.02h : col * 0.6h;
                    col = lerp(col, tone, band * 0.75h);
                }
                else if (mode < _TwoToneChance + _BandChance + _StreakChance)
                {
                    // dark vertical varnish streaks, strongest on the steep faces
                    float sn = RockFbm3F(float3(pOS.x * 7.0, pOS.y * 0.7, pOS.z * 7.0) + h1 * 41.0, fp * 7.0);
                    half streak = (half)smoothstep(0.5, 0.75, sn) * (0.4h + 0.6h * steepR);
                    col = lerp(col, col * half3(0.42h, 0.36h, 0.32h), streak * 0.85h);
                }

                // --- moss / snow / lichen on the top faces, by the dominant biome's Biome.rockCover ---
                half top = (half)smoothstep(0.55, 0.9, (float)ndu) * lerp(0.6h, 1.0h, i.vcol.b);
                float cover = RockFbm3F(pOS * 3.1 + h2 * 71.0, fp * 3.1);
                if (domCover == 2)          // snow
                {
                    half amt = top * (half)smoothstep(0.3, 0.5, cover + top * 0.3);
                    col = lerp(col, _SnowColor.rgb, amt);
                }
                else if (domCover == 1)     // moss
                {
                    half amt = top * (half)smoothstep(0.4, 0.6, cover);
                    col = lerp(col, _MossColor.rgb * lerp(0.75h, 1.15h, (half)cover), amt);
                }
                else if (h2.x < _LichenAmount)
                {
                    half spots = (half)smoothstep(0.6, 0.72, RockFbm3F(pOS * 9.0 + h2 * 13.0, fp * 9.0));
                    col = lerp(col, _LichenColor.rgb * lerp(0.8h, 1.1h, h2.y), spots * top * 0.85h);
                }

                // --- caves (C2): the terrain's layer texture replaces the body colour and details the normal ---
                if (_CaveTexture > 0.5h)
                {
                    float3 nTex;
                    MC_CaveRockSurface(caveFrame, i.positionWS, n, col, nTex);
                    n = nTex;
                }

                // --- cavity / edge wear from the vertex colours ---
                half cav = i.vcol.r;
                col *= lerp(1.0h - 0.5h * _CavityStrength, 1.0h, cav);
                col = lerp(col, col * 1.3h + 0.04h, saturate(i.vcol.g) * _EdgeWear);

                // --- ground blend: the bottom _GroundBlendHeight of the rock's own height sinks into the
                // terrain at this pixel. Vertex A is the normalised height above the base (RockMeshBuilder);
                // meshes without vertex colours read A = 1 and get no blend. ---
                float bandTop = max((float)_GroundBlendHeight, 1e-4);
                float gNoise = RockFbm3F(pOS * 4.0 + h1 * 13.0, fp * 4.0) - 0.5;
                half g = 1.0h - (half)smoothstep(0.0, bandTop, (float)i.vcol.a + gNoise * bandTop * 0.8);
                if (_CaveTexture > 0.5h) g = 0.0h;   // a dripstone's base meets the cave rock, not the biome table ground
                if (g > 0.001h)
                {
                    half3 ground;
                #if ROCK_GROUND_FULL_STYLE
                    MC_BiomeAlbedoAt(i.positionWS, up, ground);   // the one style-loop expansion
                #else
                    half3 gMixSteep, gDomFlat, gDomSteep, gSecFlat, gSecSteep;
                    int gStyle, gCover;
                    MC_BiomeTableColoursAt(i.positionWS, ground, gMixSteep, gDomFlat, gDomSteep, gStyle, gCover, gSecFlat, gSecSteep);
                #endif
                    col = lerp(col, ground, g);
                }

                // --- underwater caustics on the rock, as on the terrain (exactly no-op without water) ---
                float wetAll;
                WaterApplyCausticsWet(i.positionWS, n, col, wetAll);
                float3 nRain = normalize(i.normalWS);
                SkyWet rain = SkyWetness(i.positionWS, nRain, saturate(4.0 * _CaveV - 3.0) * (1.0 - _Wetness));
                rain.snow *= 1.0 - wetAll;   // no snow under water
                SkyWetAlbedo(rain, 0.7, col);

                // --- lighting: the terrain's model (main light + shadows + SH with the warm shadow pull) ---
                float4 shadowCoord = TransformWorldToShadowCoord(i.positionWS);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light mainLight = GetMainLight(shadowCoord);
            #else
                // URP returns 1.0 beyond the shadow distance only after the soft filter (BEYOND_SHADOW_FAR,
                // same coord): test first, identical output (as SandTerrain.shader)
                Light mainLight = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord)))
                    mainLight.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);   // = GetMainLight(shadowCoord)
            #endif
                mainLight.color *= MC_CaveSun(_CaveV);   // caves: dark underground (CaveLight.hlsl)
                mainLight.color *= SkySunShadow(i.positionWS);
                half ndotl = saturate(dot(n, mainLight.direction));
                ndotl = ndotl * 0.85h + 0.15h * sqrt(ndotl);
                half3 lighting = mainLight.color * (mainLight.shadowAttenuation * ndotl);

                half3 ambient = SampleSH(n) * MC_CaveAmbient(_CaveV);
                half ambLum = dot(ambient, half3(0.299h, 0.587h, 0.114h));
                ambient = lerp(ambient, ambLum * half3(1.30h, 0.80h, 0.52h), _ShadowWarmth);

                half occ = lerp(1.0h, cav, _CavityStrength);
                ambient *= occ;
                lighting *= lerp(1.0h, occ, 0.35h);

                // + the caustic light field water reflects onto rock above and beside it (WaterCaustics.hlsl; 0 without)
                half3 color = max(col, 0.0h) * (1.0h - 0.35h * _Wetness) * (lighting + ambient + MC_CaveLamps(i.positionWS, n, i.positionCS)
                                                                          + WaterReflectedCaustics(i.positionWS, n, i.positionCS));
                if (_Wetness > 0.001h)
                {
                    // wet sheen: a tight highlight from the sun and the lamps (the lantern)
                    half3 Vw = normalize(_WorldSpaceCameraPos - i.positionWS);
                    half3 Hs = normalize(mainLight.direction + Vw);
                    half3 spec = mainLight.color * mainLight.shadowAttenuation * pow(saturate(dot(n, Hs)), 48.0h) * saturate(dot(n, mainLight.direction))
                               + MC_CaveLampsSpec(i.positionWS, n, Vw, i.positionCS, 48.0h);
                    color += spec * (0.6h * _Wetness);
                }
                SkyWetFilm(rain, color, i.positionWS, n, nRain, mainLight.direction, mainLight.color * mainLight.shadowAttenuation, occ, 0.02);
                color = MC_CaveFog(color, i.fogFactor, _CaveV);
                return half4(color, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            Cull Back
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:FloraSetup

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                nointerpolation float fade : TEXCOORD0;
            };

            Varyings ShadowVert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                float3 positionWS = TransformObjectToWorld(v.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(v.normalOS);
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, _LightDirection));
                #if UNITY_REVERSED_Z
                    positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
                o.positionCS = positionCS;
                o.fade = RockFadeAt(GetObjectToWorldMatrix()._m03_m13_m23);
                return o;
            }

            half4 ShadowFrag(Varyings i) : SV_Target { RockFadeClip(i.fade, i.positionCS.xy); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Cull Back
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:FloraSetup

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings { float4 positionCS : SV_POSITION; nointerpolation float fade : TEXCOORD0; };

            Varyings DepthVert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                precise float3 pws = TransformObjectToWorld(v.positionOS.xyz);
                precise float4 pcs = TransformWorldToHClip(pws);
                o.positionCS = pcs;
                o.fade = RockFadeAt(GetObjectToWorldMatrix()._m03_m13_m23);
                return o;
            }

            half4 DepthFrag(Varyings i) : SV_Target { RockFadeClip(i.fade, i.positionCS.xy); return 0; }
            ENDHLSL
        }

        // SSAO runs from depth + normals: URP fills _CameraDepthTexture from this pass (DepthNormalsOut.hlsl).
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthNormalsVert
            #pragma fragment DepthNormalsFrag
            #pragma multi_compile_instancing
            #pragma instancing_options procedural:FloraSetup
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "../DepthNormalsOut.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };
            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; nointerpolation float fade : TEXCOORD1; };

            Varyings DepthNormalsVert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                precise float3 pws = TransformObjectToWorld(v.positionOS.xyz);
                precise float4 pcs = TransformWorldToHClip(pws);
                o.positionCS = pcs;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.fade = RockFadeAt(GetObjectToWorldMatrix()._m03_m13_m23);
                return o;
            }

            half4 DepthNormalsFrag(Varyings i) : SV_Target { RockFadeClip(i.fade, i.positionCS.xy); return MC_DepthNormalsOut(i.normalWS); }
            ENDHLSL
        }
    }
    FallBack Off
}
