// The GrassLab ground: soil colour near, the grass colour painted into the ground far away (Ghost of Tsushima:
// where the blades thin out, the terrain itself carries the grass colour, so the field still reads as grass).
//
//   albedo = lerp(soil, GrassFarColor x 0.85, coverage x smoothstep(thinStart x 0.6, fadeEnd, camera distance))
//
// GrassFarColor (Compute/GrassFarColor.hlsl) is the same colour map, base/tip mix and dryness the blades flatten to
// (Grass.shader), so blades and ground converge. Globals set by GrassLab: _GrassFarBase / _GrassFarTip (sRGB rgb),
// _GrassFarRange (x thinStart, y fadeEnd), _GrassFarMap / _GrassFarMapParams (the scatter's grass map).
// World-space sampling only: the lab's tiles carry position, normal and colour (a = AO), no UVs. Lit as a simple
// diffuse: main light + shadows + SH ambient + fog.
// coverage = 1 in the lab (a material property); a terrain would feed its grass-biome mask there.
//
// Grass ground pass Task 1: near the camera the ground follows the grass. GrassGroundCoverage (GrassCommon.hlsl) is
// the blades' expected cover from the same clump field and type map CSScatter uses (published by
// GrassSystem.PublishGroundGlobals as _GrassGround*), so a bald patch on the ground is where blades are really missing:
//   dense (coverage >= _CoverageRange.y): soil -> dark green-brown, darkened x _UnderDarken (the blades shade it);
//   bald  (coverage <= _CoverageRange.x): damp soil + dead-grass litter streaks + small pebbles + moss patches.
// All procedural (value noise + a one-cell Voronoi), on top of _SoilColor (the biome tint stays the base), with a
// micro-normal from finite differences of the same height (pebble domes, litter). The detail fades to its mean colour
// (GroundPlain: the bald / dense means at the typical cover GROUND_MEAN_DENSE) over _DetailFade x 0.5 .. _DetailFade, so
// the luminance stays continuous; the fine litter / pebbles also fade by pixel footprint. Beyond it that mean replaces
// plain _SoilColor in the soil -> far grass colour lerp (Task 2 review fix: ~0.6x darker than _SoilColor before).
// DepthNormals keeps the geometric normal (SSAO).
// TODO(sandterrain): call GrassFarColor in SandTerrain.shader under grass biomes (7 min compile; user schedules).
Shader "MarchingCubes/GrassLabGround"
{
    Properties
    {
        _SoilColor ("Soil colour", Color) = (0.14, 0.19, 0.09, 1)
        _GrassCoverage ("Grass coverage (1 in the lab)", Range(0, 1)) = 1
        _FarMul ("Far colour multiplier", Range(0.5, 1.2)) = 0.85
        _TipYellow ("Tip yellow (copied from the Grass material)", Range(0, 1)) = 0.35
        _GrassColorTex ("Colour map (sRGB, grey 0.5 = x1)", 2D) = "grey" {}
        _ColorTile ("Colour map tile (m)", Float) = 25
        [Header(Ground under the grass (near detail))]
        _LitterAmount ("Litter amount: dead-grass streaks, mostly in bald spots", Range(0, 1)) = 0.6
        _PebbleDensity ("Pebble density: fraction of 8 cm cells with a 2-4 cm pebble (bald spots)", Range(0, 1)) = 0.12
        _MossAmount ("Moss amount: green patches, more under dense grass", Range(0, 1)) = 0.35
        _UnderDarken ("Under-grass darkening: albedo x this where the grass is dense (AO-like)", Range(0.3, 1)) = 0.6
        _DetailFade ("Detail fade distance (m): detail gone by here, half faded at 75%", Float) = 22
        _CoverageRange ("Coverage range: x bald at or below, y dense at or above (GrassGroundCoverage)", Vector) = (0.45, 0.9, 0, 0)
        _DetailNormal ("Micro-normal strength (pebble / litter relief)", Range(0, 2)) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
        half4 _SoilColor;
        half _GrassCoverage;
        half _FarMul;
        half _TipYellow;
        float _ColorTile;
        float4 _GrassColorTex_ST;
        half _LitterAmount;
        half _PebbleDensity;
        half _MossAmount;
        half _UnderDarken;
        float _DetailFade;
        float4 _CoverageRange;
        half _DetailNormal;
        CBUFFER_END

        #include "Compute/GrassFarColor.hlsl"

        float4 _GrassFarBase;    // sRGB rgb
        float4 _GrassFarTip;     // sRGB rgb
        float4 _GrassFarRange;   // x far thinning start, y fade end

        struct Attributes
        {
            float3 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 color : COLOR;   // a = baked AO
        };
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            // The scatter's clump field and type map (GrassSystem.PublishGroundGlobals). Unpublished (x = 0): coverage 1.
            float4 _GrassGroundClumpParams;            // = _GrassClumpParams: x cell size (m), z root pull
            float4 _GrassGroundClumpParams2;           // = _GrassClumpParams2: x warp, y outskirts height, w outskirts band
            float4 _GrassGroundTypeParams2[GRASS_MAX_TYPES];   // = _GrassTypeParams2: y clump cell scale, z density
            float4 _GrassGroundTypeMapParams;          // = _GrassTypeMapParams: x 1 / tile, yz size, w types on the map
            Texture2D<float4> _GrassGroundTypeMap;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                half2 aoFog : TEXCOORD2;
            };

            Varyings Vert(Attributes a)
            {
                Varyings o;
                o.posWS = TransformObjectToWorld(a.positionOS);
                o.positionCS = TransformWorldToHClip(o.posWS);
                o.normalWS = (half3)TransformObjectToWorldNormal(a.normalOS);
                o.aoFog = half2(a.color.a, ComputeFogFactor(o.positionCS.z));
                return o;
            }

            // The grass's expected cover here (flat world: up = Y, the lab's scatter up).
            float GroundCoverage(float3 posWS)
            {
                if (!(_GrassGroundClumpParams.x > 0.0)) return 1.0;
                float4 w = GrassTypeWeightsLoad(_GrassGroundTypeMap, _GrassGroundTypeMapParams, posWS.xz);
                float4 dens = float4(_GrassGroundTypeParams2[0].z, _GrassGroundTypeParams2[1].z, _GrassGroundTypeParams2[2].z, _GrassGroundTypeParams2[3].z);
                float4 cells = float4(_GrassGroundTypeParams2[0].y, _GrassGroundTypeParams2[1].y, _GrassGroundTypeParams2[2].y, _GrassGroundTypeParams2[3].y);
                return GrassGroundCoverage(posWS, float3(0.0, 1.0, 0.0), _GrassGroundClumpParams, _GrassGroundClumpParams2,
                                           w, dens, cells, (uint)_GrassGroundTypeMapParams.w);
            }

            // Dead-grass litter, 0..1: two layers of stretched value noise (lattice 15-17 cm along x 1.7-1.9 cm across,
            // so short straws) at two crossing directions, the cross coordinate bent by a slow noise so the straws curve
            // and the direction wanders. Thresholded by amount (more straws as it rises).
            // bendN = GrassValueNoise(xz * 1.7, 0x4A01), passed in: it is slow, so the micro-normal's offset samples
            // reuse the centre's.
            float Litter(float2 xz, float bendN, float amount)
            {
                const float2 d1 = float2(0.8191520, 0.5735764);    // 35 deg
                const float2 d2 = float2(-0.2588190, 0.9659258);   // 105 deg
                float2 r1 = float2(dot(xz, d1), dot(xz, float2(-d1.y, d1.x)) + 0.06 * bendN);
                float2 r2 = float2(dot(xz, d2), dot(xz, float2(-d2.y, d2.x)) - 0.05 * bendN);
                float a = GrassValueNoise(r1 * float2(6.0, 58.0), 0x4A02);
                float b = GrassValueNoise(r2 * float2(6.8, 52.0), 0x4A03);
                float lo = lerp(0.85, 0.2, amount);
                return max(smoothstep(lo, lo + 0.3, a), 0.8 * smoothstep(lo + 0.05, lo + 0.35, b));
            }

            // One pebble per 8 cm cell (where its hash < density): the point jittered inside the inner half so a
            // 2-4 cm pebble never crosses into a neighbour (one cell, no 3x3). xy: mask 0..1 (soft rim), height (m).
            // z: the pebble's brightness hash.
            float3 Pebble(float2 xz, float density)
            {
                const float cell = 0.08;
                float2 c = floor(xz / cell);
                uint h = GrassHashInt3(int3((int)c.x, (int)c.y, 0x4A04));
                if (GrassHash01(h) >= density) return 0.0;
                uint h2 = GrassHash(h);
                float2 centre = (c + 0.25 + 0.5 * float2(h2 & 0xFFFFu, h2 >> 16) * (1.0 / 65536.0)) * cell;
                float rad = lerp(0.01, 0.02, GrassHash01(h ^ 0x5F3759DFu));
                float ang = GrassHash01(h ^ 0x2C1B3C6Du) * GRASS_TWO_PI;
                float2 d = xz - centre;
                float2 e = float2(dot(d, float2(cos(ang), sin(ang))), dot(d, float2(-sin(ang), cos(ang)))) * float2(1.0, 1.35);
                float k = 1.0 - dot(e, e) / (rad * rad);
                if (k <= 0.0) return 0.0;
                // k (2 - k): a dome with a finite slope at the rim (sqrt(k) is vertical there and spikes the micro-normal)
                return float3(saturate(k * 5.0), k * (2.0 - k) * rad * 0.55, GrassHash01(h ^ 0x68E31DA4u));
            }

            // The relief the micro-normal comes from (m): pebble domes and litter straws.
            float GroundHeight(float2 xz, float bendN, float litterAmt, float pebbleDen)
            {
                return Pebble(xz, pebbleDen).y + Litter(xz, bendN, litterAmt) * 0.003;
            }

            // Near albedo and the micro-normal. fine: 1 where a pixel resolves the detail, 0 when it is too coarse.
            void GroundDetail(float3 posWS, half3 soil, half3 n, half fine, out half3 albedo, out half3 nOut, out half denseOut)
            {
                float2 xz = posWS.xz;
                half dense = (half)smoothstep(_CoverageRange.x, max(_CoverageRange.y, _CoverageRange.x + 1e-3), GroundCoverage(posWS));
                denseOut = dense;
                half bald = 1.0h - dense;

                // Damp soil: browner than the biome tint, mottled dark/light.
                float m1 = GrassValueNoise(xz * 3.1, 0x4A06), m2 = GrassValueNoise(xz * 11.0, 0x4A07);
                half3 bareSoil = soil * half3(1.35h, 1.0h, 0.72h) * (half)(0.85 + 0.15 * m1 + 0.08 * m2);
                // Moss: slow patches, more of them under the dense grass.
                float mn = GrassValueNoise(xz * 0.9, 0x4A08) * 0.65 + GrassValueNoise(xz * 2.7, 0x4A09) * 0.35;
                half mossAmt = _MossAmount * lerp(0.7h, 1.3h, dense);
                half moss = (half)smoothstep(1.0 - mossAmt * 1.4, 1.15 - mossAmt * 1.4, mn * 0.5 + 0.5);
                half3 mossCol = soil * half3(0.78h, 1.3h, 0.6h) * (half)(0.9 + 0.15 * m2);
                // Litter (dry yellow-brown straws): mostly in bald spots.
                half litterAmt = _LitterAmount * lerp(0.35h, 1.0h, bald);
                float bendN = GrassValueNoise(xz * 1.7, 0x4A01);
                float litterRaw = Litter(xz, bendN, litterAmt);
                half litter = (half)litterRaw * fine;
                half3 straw = (half3)MC_SrgbToLinear(GRASS_DRY_TIP_SRGB) * (half)(0.42 + 0.1 * m2);
                // Pebbles: slightly lighter, greyed soil; bald spots only (thinned under dense grass).
                half pebDen = _PebbleDensity * lerp(0.25h, 1.0h, bald);
                float3 peb = Pebble(xz, pebDen);
                half pebble = (half)peb.x * fine;
                half3 pebbleCol = lerp(bareSoil, (half3)dot(bareSoil, half3(0.333h, 0.334h, 0.333h)), 0.6h) * (half)(1.45 + 0.35 * peb.z) + 0.01h;

                half3 baldCol = lerp(bareSoil, mossCol, moss * 0.8h);
                baldCol = lerp(baldCol, straw, litter);
                baldCol = lerp(baldCol, pebbleCol, pebble);
                // Under dense grass: dark green-brown (soil, moss, old thatch), shaded by the blades.
                half3 denseCol = lerp(bareSoil, mossCol, 0.35h + 0.5h * moss);
                denseCol = lerp(denseCol, straw * 0.6h, litter * 0.5h) * _UnderDarken;
                albedo = lerp(baldCol, denseCol, dense);

                // Micro-normal: forward differences of the same height, 3 mm steps (flat-world tangent plane).
                const float e = 0.003;
                float h0 = (float)peb.y + litterRaw * 0.003;
                float hx = GroundHeight(xz + float2(e, 0.0), bendN, litterAmt, pebDen);
                float hz = GroundHeight(xz + float2(0.0, e), bendN, litterAmt, pebDen);
                float2 grad = float2(hx - h0, hz - h0) * (1.0 / e) * (_DetailNormal * fine);
                nOut = (half3)normalize((float3)n + float3(-grad.x, 0.0, -grad.y));
            }

            // The detail's mean colours (GroundDetail without its noise: mottling mean 0.85, moss 35 % under dense
            // grass, litter / pebbles / moss patches left out, they are small and sparse) mixed by the dense weight.
            #define GROUND_MEAN_DENSE 0.85h   // dense weight of a typical lab pixel (coverage ~0.8 over (0.45, 0.9))
            half3 GroundPlain(half3 soil, half dense)
            {
                half3 bareMean = soil * half3(1.35h, 1.0h, 0.72h) * 0.85h;
                half3 mossMean = soil * half3(0.78h, 1.3h, 0.6h) * 0.9h;
                half3 denseMean = lerp(bareMean, mossMean, 0.35h) * _UnderDarken;
                return lerp(bareMean, denseMean, dense);
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half3 n = normalize(i.normalWS);
                float dist = distance(_WorldSpaceCameraPos, i.posWS);
                // Pixel footprint (m) outside the branch (derivatives): straws are ~1.7 cm, pebbles 2-4 cm.
                float foot = length(fwidth(i.posWS.xz));
                half fine = (half)(1.0 - smoothstep(0.003, 0.012, foot));
                half w = _GrassCoverage * (half)smoothstep(_GrassFarRange.x * 0.6, max(_GrassFarRange.y, _GrassFarRange.x * 0.6 + 1.0), dist);
                half3 soil = _SoilColor.rgb;
                half detailW = (half)(1.0 - smoothstep(_DetailFade * 0.5, max(_DetailFade, 1e-3), dist));
                // The detail fades to its own mean, not to plain soil: the dense mean is ~_UnderDarken x the bald one, so
                // fading to _SoilColor would brighten the ground ~1.6x over the fade band. Plain = the bald / dense means
                // mixed by the pixel's dense weight, which itself slides to GROUND_MEAN_DENSE (the field's typical cover)
                // as the detail fades, so beyond _DetailFade (no coverage lookup) the colour is that same constant.
                half3 near = GroundPlain(soil, GROUND_MEAN_DENSE);
                [branch] if (detailW > 0.0h)
                {
                    half3 dAlb, dN;
                    half dense;
                    GroundDetail(i.posWS, soil, n, fine, dAlb, dN, dense);
                    near = lerp(GroundPlain(soil, lerp(GROUND_MEAN_DENSE, dense, detailW)), dAlb, detailW);
                    n = normalize(lerp(n, dN, detailW));
                }
                half3 albedo = near;
                [branch] if (w > 0.0h)
                    albedo = lerp(near, GrassFarColor(i.posWS, _GrassFarBase.rgb, _GrassFarTip.rgb) * _FarMul, w);

                float4 shadowCoord = TransformWorldToShadowCoord(i.posWS);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light L = GetMainLight(shadowCoord);
            #else
                // as Grass.shader: URP returns 1.0 beyond the shadow distance only after the soft filter
                Light L = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord)))
                    L.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
            #endif
                half ao = lerp(0.6h, 1.0h, i.aoFog.x);
                half3 rgb = albedo * (L.color * (L.shadowAttenuation * saturate(dot(n, L.direction))) + SampleSH(n)) * ao;
                rgb = MixFog(rgb, i.aoFog.y);
                return half4(rgb, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;
            float3 _LightPosition;

            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings ShadowVert(Attributes a)
            {
                float3 posWS = TransformObjectToWorld(a.positionOS);
                float3 nWS = TransformObjectToWorldNormal(a.normalOS);
            #if _CASTING_PUNCTUAL_LIGHT_SHADOW
                float3 lightDir = normalize(_LightPosition - posWS);
            #else
                float3 lightDir = _LightDirection;
            #endif
                float4 positionCS = TransformWorldToHClip(ApplyShadowBias(posWS, nWS, lightDir));
            #if UNITY_REVERSED_Z
                positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #else
                positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                Varyings o;
                o.positionCS = positionCS;
                return o;
            }

            half4 ShadowFrag(Varyings i) : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag

            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings DepthVert(Attributes a)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(a.positionOS);
                return o;
            }

            half DepthFrag(Varyings i) : SV_Target { return i.positionCS.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex NormVert
            #pragma fragment NormFrag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "DepthNormalsOut.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 normalWS : TEXCOORD0;
            };

            Varyings NormVert(Attributes a)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(a.positionOS);
                o.normalWS = (half3)TransformObjectToWorldNormal(a.normalOS);
                return o;
            }

            half4 NormFrag(Varyings i) : SV_Target { return MC_DepthNormalsOut(i.normalWS); }
            ENDHLSL
        }
    }
}
