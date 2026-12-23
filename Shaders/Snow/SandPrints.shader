// Prints in sand: the generated terrain's chunks that have some, drawn once more (TerrainDrawList.Prints, Scripts/Snow/SandSystem.cs), only where they are. What the eye meets is found in
// the maps (SandPrints.hlsl), and shaded as SandTerrain shades the Sand style: the lines of its fragment, its functions, its material's values, so that there is no seam. SandTerrain
// itself knows nothing of it. Change the light on the sand there: change it here too. SNOW.md.
Shader "MarchingCubes/Sand Prints"
{
    Properties
    {
        // --- Per-biome identity is NOT a material property ---------------------
        // Which biome a pixel belongs to is evaluated from world position
        // (Biomes/BiomeSelectGlobals.hlsl -> Compute/BiomeSelect.hlsl), and each
        // biome's style, palette, blend sharpness and height lines arrive as
        // shader globals published by MCChunkManager. See BIOME_SHADING.md.
        // Below: only the global, style-level tuning shared by whichever
        // biomes use a style.

        // Planet mode: when enabled, "up" for slope tinting and sediment
        // banding is radial from a center point instead of world Y. Pushed
        // automatically by MCChunkManager when the active field is a
        // PlanetField -- see MCChunkManager.ApplyPlanetShaderParams. 0 (flat
        // world) with _PlanetCenter at the origin reduces every formula below
        // to exactly the original flat-world math, so this is fully backward
        // compatible with non-planet materials.
        _UseSphericalUp ("Planet-relative up (0=flat world Y, 1=radial from center)", Range(0, 1)) = 0
        _PlanetCenter ("Planet center (world)", Vector) = (0, 0, 0, 0)
        _SlopeStart ("Slope tint start (deg)", Range(0, 90)) = 21
        _SlopeEnd   ("Slope tint full (deg)",  Range(0, 90)) = 33
        _ShadowWarmth ("Shadow warmth (bounced sand light)", Range(0, 1)) = 0.55
        _SheenColor   ("Grazing sheen color", Color) = (1.0, 0.80, 0.55, 1)
        _SheenStrength ("Grazing sheen strength", Range(0, 1)) = 0.18
        _SheenPower    ("Grazing sheen tightness", Range(1, 8)) = 3.5
        _GlitterStrength ("Sun glitter strength", Range(0, 1)) = 0.25
        // --- Style-specific tuning (shared globally by whichever channel(s)
        // use that style; see Biome.albedo's tooltip for the tradeoff) ------
        // Canyon: sediment layering adapted from the user's MountainLayers shader.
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
        // Rock styles (Canyon, Dolomite, Mountain, Desert Mountain): rock normals
        // get their own strength (sand normals keep _NormalStrength), multiplied
        // by each terrain layer's normalStrength. The far scale comes from the
        // layer table (TerrainLayerTable.farMultiplier, _TerrainLayerFar).
        _RockNormalStrength ("Rock normal strength", Range(0, 3)) = 1.4
        // Alien: pebble textures (flat/steep color comes from the per-channel properties above)
        _PebbleTex    ("Alien pebble albedo (triplanar)", 2D) = "white" {}
        _PebbleNormal ("Alien pebble normal", 2D) = "bump" {}
        _PebbleTexScale ("Pebble texture scale (m)", Float) = 1.7
        // Frost: fully procedural, no textures needed (flat/steep color also
        // comes from the per-channel properties above)
        _FrostCrackColor ("Frost crack color", Color) = (0.14, 0.24, 0.32, 1)
        _FrostGlowColor  ("Frost crack glow color", Color) = (0.35, 0.75, 1.0, 1)
        _FrostGlowStrength ("Frost crack glow strength", Range(0, 2)) = 0.6
        _FrostScale      ("Frost pattern scale (m)", Float) = 9
        _FrostCrackFreq  ("Frost crack density", Range(1, 20)) = 6
        _FrostCrackWidth ("Frost crack width", Range(0.01, 0.5)) = 0.08
        _FrostWarpStrength ("Frost crack warp (organic wiggle)", Range(0, 3)) = 1.2
        _FrostBumpStrength ("Frost bump strength", Range(0, 5)) = 1.5
        _FrostSparkleStrength ("Frost sparkle strength", Range(0, 1)) = 0.35
        // Dolomite: pale banded limestone walls, grey scree aprons, meadow floors
        // (BiomeDolomite.hlsl). Flat/Steep colours of the channel are the
        // meadow and the rock; these are the rest of its palette.
        _DoloBandColor ("Dolomite band color (alternate stratum)", Color) = (0.86, 0.80, 0.72, 1)
        _DoloScreeColor ("Dolomite scree color", Color) = (0.58, 0.56, 0.53, 1)
        _DoloBandSpacing ("Dolomite band spacing (m)", Range(0.5, 40)) = 6.0
        _DoloBandDistortion ("Dolomite band undulation (m)", Range(0, 20)) = 3.0
        _DoloBandContrast ("Dolomite band contrast", Range(0, 1)) = 0.6
        _DoloScreeStart ("Dolomite scree starts (steep)", Range(0, 1)) = 0.25
        _DoloScreeEnd ("Dolomite scree ends / wall starts (steep)", Range(0, 1)) = 0.75
        // NOTE: localHeight is the distance from the planet centre in globe mode (~radius), so this is absolute, not above-nominal.
        // Superseded by the climate snow (material stack Task 9); kept for Rock.shader name parity.
        [HideInInspector] _DoloSnowLine ("Dolomite snow line (local height, m; off by default)", Float) = 1000000000
        [HideInInspector] _DoloSnowBlend ("Dolomite snow blend (m)", Range(1, 100)) = 25
        // Mountain: eroded alpine rock (BiomeMountain.hlsl). The biome's Flat is
        // the grass, Steep the rock; its snow/grass lines come from the globals.
        _MtnRockColor2 ("Mountain rock stratum color", Color) = (0.42, 0.40, 0.38, 1)
        _MtnScreeColor ("Mountain scree color", Color) = (0.50, 0.47, 0.43, 1)
        _MtnSnowColor ("Mountain snow color", Color) = (0.93, 0.95, 0.98, 1)
        _MtnRockSlope ("Mountain rock starts (cos slope)", Range(0, 1)) = 0.80
        _MtnRockSlopeWidth ("Mountain rock slope band", Range(0.01, 0.5)) = 0.14
        _MtnBandSpacing ("Mountain strata spacing (m)", Range(0.5, 60)) = 9
        _MtnBandContrast ("Mountain strata contrast", Range(0, 1)) = 0.35
        // Desert Mountain: eroded sandstone (BiomeDesertMountain.hlsl). The biome's
        // Flat is the sand tint, Steep the rock tint over the canyon rock texture.
        _DsrtBandColor ("Desert mountain stratum color", Color) = (0.62, 0.36, 0.22, 1)
        _DsrtVarnishColor ("Desert varnish color", Color) = (0.30, 0.20, 0.16, 1)
        _DsrtBandSpacing ("Desert mountain strata spacing (m)", Range(0.5, 60)) = 7
        _DsrtBandContrast ("Desert mountain strata contrast", Range(0, 1)) = 0.45
        _DsrtVarnish ("Desert varnish strength", Range(0, 1)) = 0.45
        _DsrtSandSlope ("Desert mountain sand holds up to (cos slope)", Range(0, 1)) = 0.86
        _DsrtSandSlopeWidth ("Desert mountain sand slope band", Range(0.01, 0.5)) = 0.12
        _VertexAO ("Baked vertex AO strength", Range(0, 1)) = 0.75
        _MainTex   ("Sand albedo (triplanar)", 2D) = "white" {}
        _NormalTex ("Sand normal (triplanar)", 2D) = "bump" {}
        _TexScale       ("Texture scale (m per tile)", Float) = 3.5
        _TexBrightness  ("Texture brightness", Range(0.5, 2)) = 1.22
        _NormalStrength ("Normal strength", Range(0, 2)) = 1.0
        _TintScale    ("Large tint variation scale (m)", Float) = 13
        _TintStrength ("Large tint variation strength", Range(0, 0.3)) = 0.06
        _BackfaceDarken ("Backface darken (cave walls seen from wrong side)", Range(0, 1)) = 0.55
    }


    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+470" "IgnoreProjector" = "True" }     // before the snow, which falls on it too

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local_vertex _ MC_TERRAIN_PULLED
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #define MC_STYLE_SAND 1

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "../TerrainVertexFetch.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "../CaveLight.hlsl"

            #include "../Biomes/BiomeSelectGlobals.hlsl"
            #include "../Biomes/BiomeCommon.hlsl"
            #include "../Biomes/BiomeSand.hlsl"
            #include "../Biomes/BiomeCanyon.hlsl"
            #include "../Biomes/BiomeAlien.hlsl"
            #include "../Biomes/BiomeFrost.hlsl"
            #include "../Biomes/BiomeDolomite.hlsl"
            #include "../Biomes/BiomeMountain.hlsl"
            #include "../Biomes/BiomeDesertMountain.hlsl"
            #include "../Biomes/BiomeSulfur.hlsl"
            #include "../Biomes/BiomePebbleCanyon.hlsl"
            #include "../Biomes/TerrainLayers.hlsl"
            #include "../Biomes/TerrainClimate.hlsl"
            #include "../Biomes/TerrainLighting.hlsl"
            #include "../Water/WaterCaustics.hlsl"
            #include "../Sky/SkyShadow.hlsl"
            #include "../TerrainRain.hlsl"

            #include "../Biomes/BiomeEvaluate.hlsl"
            #include "SandPrints.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half _UseSphericalUp;
                float4 _PlanetCenter;
                half4 _SheenColor;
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
                half _VertexAO;
                half _SlopeStart;
                half _SlopeEnd;
                half _ShadowWarmth;
                half _SheenStrength;
                half _SheenPower;
                half _GlitterStrength;
                float _TexScale;
                half _TexBrightness;
                half _NormalStrength;
                float _TintScale;
                half _TintStrength;
                half _BackfaceDarken;
            CBUFFER_END

            float _MC_GlitterReference;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                half   fogFactor  : TEXCOORD2;
                float3 rel        : TEXCOORD3;      // from _SandOrigin
                half4  vcol       : COLOR;          // .a = baked AO
                float3 uvPos      : TEXCOORD5;
            };

            Varyings Vert(MC_TerrainInput i)
            {
                Varyings o; MC_TerrainVertex t = MC_FetchTerrainVertex(i);
                precise float3 positionWS = MC_TerrainPositionWS(t);
                precise float4 pcs = TransformWorldToHClip(positionWS);      // to the bit as in SandTerrain
                o.positionWS = positionWS; o.positionCS = pcs; o.normalWS = MC_TerrainNormalWS(t); o.fogFactor = ComputeFogFactor(pcs.z); o.vcol = (half4)t.color;
                float3 at = MC_TerrainOffsetWS(t), from = MC_TerrainOrigin(); o.uvPos = at + (from - _TerrainUVOrigin.xyz); o.rel = at + (from - _SandOrigin.xyz);
                if (SandNone(o.rel)) o.positionCS = asfloat(0x7fc00000u);
                return o;
            }

            float SandGrain(float2 p, int seed)
            {
                int2 i = (int2)floor(p); float2 f = p - i; f = f * f * (3.0 - 2.0 * f); float4 h;
                [unroll] for (int k = 0; k < 4; k++) { int2 c = i + int2(k & 1, k >> 1); uint a = (uint)c.x * 0x8da6b343u ^ (uint)c.y * 0xd8163841u ^ (uint)seed * 0xcb1ab31fu; a ^= a >> 15; a *= 0x2c1b3c6du; a ^= a >> 12; h[k] = (a & 0xffffffu) * (1.0 / 16777215.0); }
                return lerp(lerp(h.x, h.y, f.x), lerp(h.z, h.w, f.x), f.y) - 0.5;
            }

            half4 Frag(Varyings i, out float depth : SV_Depth) : SV_Target
            {
                float3 n = normalize(i.normalWS);
                SandHere w0 = SandHereAt(i.rel, i.positionWS, normalize(i.normalWS)); clip(w0.amount - 0.001);      // most pixels end here
                SandWorn(w0, i.rel); SandSeen s = SandSee(w0, i.positionWS, i.rel, n); float3 P = i.positionWS + s.off;
                float shade = SandShade(w0, i.rel, n, s, _MainLightPosition.xyz);
                clip(abs(s.height) * 2000.0 + distance(s.normal, n) * 80.0 + s.dug * 100.0 + (1.0 - s.open) * 80.0 + (1.0 - shade) * 80.0 - 1.0);      // as the ground has it: the shading is saved
                // Onto the depth that is there: the ground's, or the wall the prepass has written. Something else before it: neither fits, and the test fails
                float there = LoadSceneDepth((uint2)i.positionCS.xy), wall = SandDepth(i.positionWS, s), eps = 0.002 + 0.0003 * w0.far; bool stands = _SandViewer.w > 0.0 && w0.far < kSandWallFar && s.height > kSandWall && wall > i.positionCS.z;
                depth = stands ? wall : i.positionCS.z * 1.000002;
                // While snow lies: only onto the ground itself, to the bit. The soft snow may lie a hair over it, and what is drawn here with its depth would be sand on the snow
                [branch] if (_SandViewer.w <= 0.0) depth = i.positionCS.z;
                else [branch] if (_SandOrigin.w > 0.0)      // cameras that lay the depth first
                {
                    float eye = LinearEyeDepth(there, _ZBufferParams);
                    if (min(abs(eye - LinearEyeDepth(wall, _ZBufferParams)), abs(eye - LinearEyeDepth(i.positionCS.z, _ZBufferParams))) < eps) depth = there; else clip(eye - LinearEyeDepth(depth, _ZBufferParams) + eps);
                }

                // --- triplanar sampling (mesh has no UVs) ---
                // by the way the sand itself faces: seen from above only, the texture was drawn out into stripes down a wall. Where nothing has moved it is the ground's
                float3 faces = s.normal, w = abs(faces);
                w /= max(w.x + w.y + w.z, 1e-4);
                // sharpened weights for every non-sand style (material stack
                // S2): pow 4 narrows the 45-degree band where two projections
                // ghost over each other. Sand keeps the linear w (golden-pinned).
                float3 wS = pow(abs(faces), 4.0);
                wS /= max(dot(wS, 1.0), 1e-4);
                float camDist = distance(_WorldSpaceCameraPos, P);
                // origin-relative triplanar frame (material stack Task 5): uvs
                // stay precise far from the world origin. Sand: xy plain, zw
                // detile, each plus the origin's frac computed in double on the CPU.
                MC_TriFrame frame = MC_MakeTriFrame(i.uvPos + s.off, n, camDist);
                frame.drx = ddx(i.uvPos); frame.dry = ddy(i.uvPos);      // of the ground: at the edge of a wall the place jumps
                float invS = 1.0 / max(_TexScale, 0.01);
                float4 uvX = float4(MC_OriginUV(frame, 0, invS, _TerrainSandOriginUV[0].xy), MC_OriginDetileUV(frame, 0, invS, _TerrainSandOriginUV[0].zw));
                float4 uvY = float4(MC_OriginUV(frame, 1, invS, _TerrainSandOriginUV[1].xy), MC_OriginDetileUV(frame, 1, invS, _TerrainSandOriginUV[1].zw));
                float4 uvZ = float4(MC_OriginUV(frame, 2, invS, _TerrainSandOriginUV[2].xy), MC_OriginDetileUV(frame, 2, invS, _TerrainSandOriginUV[2].zw));
                half mX = DetileMask(P.zy * invS);   // absolute: the mask noise is not periodic
                half mY = DetileMask(P.xz * invS);
                half mZ = DetileMask(P.xy * invS);

                // "up" for slope tinting / sediment banding: radial from
                // _PlanetCenter when in planet mode, otherwise plain world Y.
                // With _UseSphericalUp=0 and _PlanetCenter=(0,0,0) (the
                // defaults) this reduces to exactly (0,1,0) and localHeight
                // reduces to exactly positionWS.y -- the original flat-world
                // math, unchanged.
                float3 rel = P - _PlanetCenter.xyz;
                float3 up = lerp(float3(0, 1, 0), rel / max(length(rel), 1e-4), (float)_UseSphericalUp);
                float localHeight = dot(rel, up);

                // slope tint from the GEOMETRIC normal: slip faces (near the
                // angle of repose) read darker/warmer than flat windward
                // sand. Shared by every biome module below.
                half cosStart = cos(radians(_SlopeStart));
                half cosEnd = cos(radians(_SlopeEnd));
                half steep = 1.0h - smoothstep(cosEnd, cosStart, (half)saturate(dot(s.normal, up)));      // the walls of a print too: it is much of what makes their shape stand out

                // Biome weights from world position (BiomeSelect.hlsl), sharpened
                // per biome and renormalised. No vertex data involved: the same
                // function the density compute selected the geometry with.
                float bw[MC_MAX_BIOMES];
                int biomeCount;
                MC_BiomeShadeWeights(P, bw, biomeCount);

                // distance shading T8 (sand): the detail normals fade by the normal map's texel footprint (1 up
                // close: exactly as before). The albedo keeps its three implicit taps at every distance, unbranched:
                // skipping its minor projections would put explicit gradients on all six taps, the near ones too,
                // for ~1.3 taps saved at range (fix round 1).
                half sandNrmFade = MC_SandNormalFade(frame, _TexScale);
                half3 sandNX, sandNY, sandNZ;   // at strength 1, before the biome loop (BiomeSand.hlsl MC_SandNormals)
                MC_SandNormals(uvX, uvY, uvZ, mX, mY, mZ, sandNrmFade, sandNX, sandNY, sandNZ);
                half3 texAlb = SandDetailAlbedo(uvX, uvY, uvZ, mX, mY, mZ, w);
                MC_Climate clim = MC_ClimateAt(P, up, localHeight, bw, biomeCount);
                MC_SurfaceProps surf = MC_SurfaceInit();   // consumed by the lighting from Task 7
                half ridge = (half)i.vcol.r;   // erosion ridge signal, -1 crease .. +1 ridge (Task 8/9)
                half vao = i.vcol.a;           // baked AO, for the moss cover

                half3 albedo = 0;
                half3 emissive = 0;
                half3 tnX = 0, tnY = 0, tnZ = 0;

                // Sheen/glitter below is a Sand-style-only effect: `sandy` sums the
                // weight of every Sand-styled biome present at this pixel.
                half sandy = 0.0h;
                // The trip count is uniform (a global), so this is not divergent
                // flow control around the texture samples inside the modules;
                // the per-pixel weight test is an ordinary branch.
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
                        if (style == 0) sandy += chw;
                    }
                }
                sandy = saturate(sandy);
                float wetAll;   // WaterWetness here, once: the albedo darkening below and the wet specular use it
                WaterApplyCausticsWet(P, n, albedo, wetAll);   // underwater caustics; no-op without water
                // rain (TerrainRain.hlsl; none underground, little on snow and ice). Under and beside water the ground is wet already. Snow: Snow/SnowTerrain.shader
                SkyWet rain = SkyWetness(P, n, saturate(4.0 * MC_CaveSkyV(i.vcol.g) - 3.0) * (1.0 - 0.8 * saturate(surf.cold)));
                SkyWetPuddles(rain, P, n);
                rain.puddle *= 1.0 - wetAll;
                rain.soak = max(rain.soak - wetAll, 0.0);
                SkyWetAlbedo(rain, 0.9, albedo);

                // where it has been dug over the ground's own grain goes on and crumbs come on top; rougher than this it hides the shape of what has been pushed up
                [branch] if (s.dug > 0.001)
                {
                    float near = saturate(1.6 - 0.3 * camDist);
                    float2 crumb = float2(SandGrain(P.xz * 130.0, 1), SandGrain(P.xz * 130.0, 2)) + 0.7 * float2(SandGrain(P.xz * 300.0, 3), SandGrain(P.xz * 300.0, 4));
                    half2 dug = (half2)(near * (0.30 + 0.2 * saturate(rain.soak)) * crumb); half k = (half)s.dug;
                    half more = 1.0h - 0.2h * k; tnX.xy = tnX.xy * more + dug * k; tnY.xy = tnY.xy * more + dug * k; tnZ.xy = tnZ.xy * more + dug * k;
                }
                float3 nR = normalize(lerp(s.normal, n, saturate(rain.puddle)));      // water stands level in it
                tnX = half3(tnX.xy + (half2)nR.zy, abs(tnX.z) * (half)nR.x);
                tnY = half3(tnY.xy + (half2)nR.xz, abs(tnY.z) * (half)nR.y);
                tnZ = half3(tnZ.xy + (half2)nR.xy, abs(tnZ.z) * (half)nR.z);
                // sand normals combine with the linear weights, everything else
                // with the sharpened ones its modules sampled with
                float3 wN = lerp(w, wS, 1.0 - (float)sandy);
                float3 nDetail = normalize(tnX.zyx * wN.x + tnY.xzy * wN.y + tnZ.xyz * wN.z);
                sandy *= (half)(1.0 - rain.soak);   // wet sand neither glitters nor sheens

                // large-scale brightness variation to break texture tiling
                float tv = VNoise(P.xz / max(_TintScale, 0.5));
                half tintVar = 1.0h + (half)(tv - 0.5) * 2.0h * _TintStrength;

                albedo *= _TexBrightness * tintVar;

                // lighting with the detail normal: main light + shadows + SH
                float4 shadowCoord = TransformWorldToShadowCoord(SandLitAt(i.positionWS, n, s, _MainLightPosition.xyz));
                // beyond the shadow distance URP's SampleShadowmap still runs the
                // whole soft filter and only then returns 1.0 (its BEYOND_SHADOW_FAR
                // test, on the same coord). Branch on that test first: identical
                // output, and pixels it rejects skip the 16-tap filter. Past the last
                // cascade URP's no-op matrix gives z = world z (reversed Z), so a slab
                // with world z in (0, 1) still filters, as before. Screen-space shadows
                // have no such test (z = 0 would trip it): they keep the plain call.
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light mainLight = GetMainLight(shadowCoord);
            #else
                Light mainLight = GetMainLight();                      // shadowAttenuation 1.0
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord)))
                    mainLight.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);   // = GetMainLight(shadowCoord)
            #endif
                mainLight.color *= MC_CaveSun(MC_CaveSkyV(i.vcol.g));   // caves: dark underground (CaveLight.hlsl)
                mainLight.color *= SkySunShadow(P);
                mainLight.shadowAttenuation *= (half)shade;
                // diffuse by surface (material stack Task 7): the sand wrap that
                // softens the terminator, a wider wrap for snow and ice with a blue
                // shadow-side scatter (both zero-cost identities on pure desert)
                half ndotl = MC_TerrainDiffuse(nDetail, mainLight.direction, surf);
                half3 lighting = mainLight.color * (mainLight.shadowAttenuation * ndotl);
                lighting += mainLight.color * (mainLight.shadowAttenuation * MC_TerrainScatter(nDetail, mainLight.direction, surf));
                float nVariance = MC_NormalVariance(nDetail);   // specular AA, top level (derivatives)

                // desert shadows stay WARM: sand bounces orange light into
                // them, so pull the (usually blue-ish sky) ambient toward a
                // warm tint of the same brightness -- by how warm the surface
                // is (its layers' `warm`); snow and ice get a cool tint. The
                // caves scale the sky ambient first (CaveLight.hlsl).
                half3 ambient = MC_TerrainAmbient(SampleSH(nDetail) * MC_CaveAmbient(MC_CaveSkyV(i.vcol.g)), surf, _ShadowWarmth);

                // baked vertex AO: darkens crevices, strata seams, overhang
                // undersides (the raymarchers' curvature/occlusion analog)
                half occ = lerp(1.0h, i.vcol.a, _VertexAO) * (half)s.open;
                ambient *= occ;
                lighting *= lerp(1.0h, occ, 0.35h);

                // caves: the frost cracks' glow is lit ice (sky light through it): none underground (it lit whole halls
                // under a frost surface blue)
                // + the caustic light field water reflects onto faces above and beside it (WaterCaustics.hlsl; 0 without)
                half3 color = albedo * (lighting + ambient + MC_CaveLamps(P, nDetail, i.positionCS)
                                        + WaterReflectedCaustics(P, n, i.positionCS)) + emissive * MC_CaveSkyV(i.vcol.g);

                // grazing-angle sheen: quartz grains scatter toward the eye at
                // low view angles (bright rims on lit crests)
                float3 V = normalize(_WorldSpaceCameraPos - P);
                half fres = pow(1.0h - (half)saturate(dot(nR, V)), _SheenPower);
                half sunlit = saturate(dot(nDetail, mainLight.direction)) * mainLight.shadowAttenuation;
                color += _SheenColor.rgb * mainLight.color *
                         (fres * _SheenStrength * sandy * (0.25h + 0.75h * sunlit));

                // per-layer GGX specular (Task 7): ice, snow, wet ground; zero on
                // sand. Wet = under or just above a water body.
                half wet = (half)max(wetAll, 0.7 * max(rain.film, rain.puddle));
            #if !defined(MC_STYLE_SULFUR)
                // a no-op (a variance is never this large) that FXC cannot see through: without a use out here it
                // moves nVariance's ddx/ddy into MC_TerrainSpecular's per-pixel branch. Sulfur keeps its program as is.
                if (nVariance > 1e6) wet = 0.0h;
            #endif
                color += MC_TerrainSpecular(nDetail, V, mainLight, surf, wet, nVariance) * lerp(1.0h, occ, 0.35h);
                SkyWetFilm(rain, color, P, nDetail, n, occ);

                // sparse sparkle glints near the sun's mirror direction.
                // TAA-stable (2026-12-18, T3): with TAA on the view cameras, a
                // glint smaller than a pixel lands on a different grain each
                // jittered frame and is averaged away (the "lost" glitter). So a
                // glint cell spans at least ~2.5 pixels: the jitter keeps hitting
                // the same grain and TAA accumulates it. Two power-of-two cell
                // sizes, blended by the fractional level, so nothing pops; up
                // close (cells already > 2.5 px) it is exactly the old 41/m glitter.
                if (_GlitterStrength > 0.001h)
                {
                    half gFade = (half)saturate(1.0 - camDist / 45.0);
                    if (gFade > 0.001h)
                    {
                        float lv = _MC_GlitterReference > 0.5 ? 0.0 : max(0.0, log2(max(MC_Footprint(frame), 1e-6) * 2.5 * 41.0));
                        float l0 = floor(lv);
                        half glintSum = 0.0h;
                        [loop] for (int gl = 0; gl < 2; gl++)
                        {
                            half lw = gl == 0 ? (half)(1.0 - (lv - l0)) : (half)(lv - l0);
                            if (lw <= 0.001h) continue;
                            float level = l0 + gl;
                            float freq = 41.0 / exp2(level);
                            // origin-relative cells plus the origin's whole cells (an
                            // exact integer: 8192 m x 41 / 2^level), precise on planets
                            float3 c3 = floor(frame.rel * freq) + round(_TerrainUVOrigin.xyz * freq);
                            float2 lo = level * float2(17.3, 5.9);
                            half gMask = (half)step(0.88, Hash21(c3.xz + c3.y * 0.731 + lo));
                            float3 jitter = float3(Hash21(c3.xy + 3.1 + lo), Hash21(c3.yz + 7.7 + lo), Hash21(c3.zx + 9.3 + lo)) - 0.5;
                            float3 gN = normalize(nDetail + jitter * 1.1);
                            glintSum += pow(saturate(dot(reflect(-mainLight.direction, gN), V)), 48.0h) * gMask * lw;
                        }
                        color += mainLight.color * (glintSum * gFade * _GlitterStrength * saturate(sandy + surf.glint) * mainLight.shadowAttenuation);
                    }
                }

                color = MC_CaveFog(color, i.fogFactor, MC_CaveSkyV(i.vcol.g));
                return half4(color, 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            Cull Back
            ZWrite On
            ZTest LEqual
            ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local_vertex _ MC_TERRAIN_PULLED
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #define SNOW_TERRAIN_LEAN
            #include "../TerrainVertexFetch.hlsl"
            #include "../DepthNormalsOut.hlsl"
            #include "SandPrints.hlsl"

            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; float3 rel : TEXCOORD2; };
            Varyings Vert(MC_TerrainInput i)
            {
                Varyings o; MC_TerrainVertex t = MC_FetchTerrainVertex(i);
                precise float3 positionWS = MC_TerrainPositionWS(t);
                precise float4 pcs = TransformWorldToHClip(positionWS);      // to the bit as in SandTerrain
                o.positionWS = positionWS; o.positionCS = pcs; o.normalWS = MC_TerrainNormalWS(t); o.rel = MC_TerrainOffsetWS(t) + (MC_TerrainOrigin() - _SandOrigin.xyz);
                if (SandNone(o.rel)) o.positionCS = asfloat(0x7fc00000u);
                return o;
            }
            // Only walls: they stand before the ground
            void Wall(Varyings i, out float depth, out float3 normal)
            {
                SandHere w = SandHereAt(i.rel, i.positionWS, normalize(i.normalWS)); clip(min(w.amount * _SandViewer.w - 0.001, kSandWallFar - w.far));
                SandWorn(w, i.rel); SandSeen s = SandSee(w, i.positionWS, i.rel, normalize(i.normalWS));
                depth = SandDepth(i.positionWS, s); clip(min(s.height - kSandWall, depth - i.positionCS.z)); normal = s.normal;
            }
            half4 Frag(Varyings i, out float depth : SV_Depth) : SV_Target { float3 n; Wall(i, depth, n); return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            Cull Back
            ZWrite On
            ZTest LEqual
            
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local_vertex _ MC_TERRAIN_PULLED
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #define SNOW_TERRAIN_LEAN
            #include "../TerrainVertexFetch.hlsl"
            #include "../DepthNormalsOut.hlsl"
            #include "SandPrints.hlsl"

            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; float3 rel : TEXCOORD2; };
            Varyings Vert(MC_TerrainInput i)
            {
                Varyings o; MC_TerrainVertex t = MC_FetchTerrainVertex(i);
                precise float3 positionWS = MC_TerrainPositionWS(t);
                precise float4 pcs = TransformWorldToHClip(positionWS);      // to the bit as in SandTerrain
                o.positionWS = positionWS; o.positionCS = pcs; o.normalWS = MC_TerrainNormalWS(t); o.rel = MC_TerrainOffsetWS(t) + (MC_TerrainOrigin() - _SandOrigin.xyz);
                if (SandNone(o.rel)) o.positionCS = asfloat(0x7fc00000u);
                return o;
            }
            // Only walls: they stand before the ground
            void Wall(Varyings i, out float depth, out float3 normal)
            {
                SandHere w = SandHereAt(i.rel, i.positionWS, normalize(i.normalWS)); clip(min(w.amount * _SandViewer.w - 0.001, kSandWallFar - w.far));
                SandWorn(w, i.rel); SandSeen s = SandSee(w, i.positionWS, i.rel, normalize(i.normalWS));
                depth = SandDepth(i.positionWS, s); clip(min(s.height - kSandWall, depth - i.positionCS.z)); normal = s.normal;
            }
            half4 Frag(Varyings i, out float depth : SV_Depth) : SV_Target { float3 n; Wall(i, depth, n); return MC_DepthNormalsOut(n); }
            ENDHLSL
        }
    }
    FallBack Off
}
