// URP/Lit for things that stand in the weather: the same light, plus the clouds' shadow (Sky/SkyShadow.hlsl) and rain (Sky/SkyWet.hlsl). In dry weather without
// clouds it looks like URP/Lit. The same property names and keywords, so a material can be switched over. Left out: transparency, the specular workflow, detail and
// height maps, lightmaps, decals, light layers.
Shader "MarchingCubes/Sky Lit"
{
    Properties
    {
        [MainTexture] _BaseMap("Albedo", 2D) = "white" {}
        [MainColor] _BaseColor("Color", Color) = (1, 1, 1, 1)
        _Smoothness("Smoothness", Range(0, 1)) = 0.5
        _Metallic("Metallic", Range(0, 1)) = 0
        [Toggle(_METALLICSPECGLOSSMAP)] _UseMetallicMap("Metallic (r) and smoothness (a) from the map", Float) = 0
        _MetallicGlossMap("Metallic map", 2D) = "white" {}
        [Toggle(_NORMALMAP)] _UseNormalMap("Normal map", Float) = 0
        [Normal] _BumpMap("Normal map", 2D) = "bump" {}
        _BumpScale("Normal scale", Float) = 1
        [Toggle(_OCCLUSIONMAP)] _UseOcclusionMap("Occlusion map", Float) = 0
        _OcclusionMap("Occlusion (g)", 2D) = "white" {}
        _OcclusionStrength("Occlusion strength", Range(0, 1)) = 1
        [Toggle(_EMISSION)] _UseEmission("Emission", Float) = 0
        [HDR] _EmissionColor("Emission color", Color) = (0, 0, 0)
        _EmissionMap("Emission map", 2D) = "white" {}
        [Toggle(_ALPHATEST_ON)] _AlphaClip("Alpha clip", Float) = 0
        _Cutoff("Alpha cutoff", Range(0, 1)) = 0.5
        [Enum(UnityEngine.Rendering.CullMode)] _Cull("Cull", Float) = 2
        [HideInInspector] _MainTex("BaseMap", 2D) = "white" {}
        [HideInInspector] _Color("Base Color", Color) = (1, 1, 1, 1)
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }
        Cull [_Cull]

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex LitPassVertex
            #pragma fragment Frag
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _METALLICSPECGLOSSMAP
            #pragma shader_feature_local_fragment _OCCLUSIONMAP
            #pragma shader_feature_local_fragment _MEADOW      // land with grass on it that nobody draws (WindLab's hills): under snow as white as snowy grass
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_ATLAS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #pragma multi_compile_instancing
            #define REQUIRES_WORLD_SPACE_POS_INTERPOLATOR
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitForwardPass.hlsl"
            #include "Sky/SkyShadow.hlsl"
            #include "Sky/SkyWet.hlsl"

            half4 Frag(Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                SurfaceData s;
                InitializeStandardLitSurfaceData(i.uv, s);
                InputData d;
                InitializeInputData(i, s.normalTS, d);
                InitializeBakedGIData(i, d);

                float3 nGeo = normalize(i.normalWS);
                SkyWet rain = SkyWetness(d.positionWS, nGeo);
                SkyWetPuddles(rain, d.positionWS, nGeo);
            #if defined(_MEADOW)
                SkySnowMeadow(rain, d.positionWS, nGeo, 1.0);
            #endif
                SkyWetAlbedo(rain, 0.85 * (1.0 - s.smoothness) * (1.0 - s.metallic), s.albedo);

                // UniversalFragmentPBR of URP 17.2, with the clouds on the sun
                BRDFData brdf;
                InitializeBRDFData(s, brdf);
                BRDFData coat = (BRDFData)0;
                half4 shadowMask = half4(1.0h, 1.0h, 1.0h, 1.0h);
                AmbientOcclusionFactor ao = CreateAmbientOcclusionFactor(d, s);
                Light sun = GetMainLight(d, shadowMask, ao);
                sun.color *= (half)SkySunShadow(d.positionWS);
                half3 rgb = GlobalIllumination(brdf, coat, 0.0h, d.bakedGI, ao.indirectAmbientOcclusion, d.positionWS, d.normalWS, d.viewDirectionWS, d.normalizedScreenSpaceUV);
                rgb += LightingPhysicallyBased(brdf, sun, d.normalWS, d.viewDirectionWS);
            #if defined(_ADDITIONAL_LIGHTS) || USE_CLUSTER_LIGHT_LOOP
                uint count = GetAdditionalLightsCount();
                #if USE_CLUSTER_LIGHT_LOOP
                [loop] for (uint k = 0; k < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); k++)
                    rgb += LightingPhysicallyBased(brdf, GetAdditionalLight(k, d, shadowMask, ao), d.normalWS, d.viewDirectionWS);
                #endif
                InputData inputData = d;     // the name LIGHT_LOOP_BEGIN reads
                LIGHT_LOOP_BEGIN(count)
                    rgb += LightingPhysicallyBased(brdf, GetAdditionalLight(lightIndex, d, shadowMask, ao), d.normalWS, d.viewDirectionWS);
                LIGHT_LOOP_END
            #endif

                SkyWetFilm(rain, rgb, d.positionWS, d.normalWS, nGeo, sun.direction, sun.color * sun.shadowAttenuation, ao.indirectAmbientOcclusion, 0.02);
                rgb = MixFog(rgb + s.emission, d.fogCoord);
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
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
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
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitDepthNormalsPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG

            HLSLPROGRAM
            #pragma shader_feature_local _ALPHATEST_ON
            #include "Packages/com.unity.render-pipelines.universal/Shaders/LitInput.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ObjectMotionVectors.hlsl"
            ENDHLSL
        }
    }
}
