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

            half4 Frag(Varyings i) : SV_Target
            {
                half3 n = normalize(i.normalWS);
                float dist = distance(_WorldSpaceCameraPos, i.posWS);
                half w = _GrassCoverage * (half)smoothstep(_GrassFarRange.x * 0.6, max(_GrassFarRange.y, _GrassFarRange.x * 0.6 + 1.0), dist);
                half3 soil = _SoilColor.rgb;
                half3 albedo = soil;
                [branch] if (w > 0.0h)
                    albedo = lerp(soil, GrassFarColor(i.posWS, _GrassFarBase.rgb, _GrassFarTip.rgb) * _FarMul, w);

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
