// Cave Crystal (URP, opaque): large milky translucent quartz for the crystal cave.
//
// Translucency is faked, drawn opaque (no sorting, present in _CameraDepthTexture / SSAO): the mesh bakes
//   uv.x = thickness through the crystal at the vertex (m, 0 at the apex), uv.y = along-axis fraction (0 base .. 1 apex),
//   color.rgb = milk (grey), color.a = per-crystal random (glint phase).
// Wrap diffuse + back-light transmission damped by exp(-thickness * _Extinction) + an isotropic scatter so the lantern
// lights a crystal from inside + a facet glint (MC_CaveLampsSpec) + a very faint glow of its own (_Glow, no Light).
// Normals are flat, from the mesh. Lamps: CaveCrystalLight.hlsl; cave darkness/fog: CaveLight.hlsl.
Shader "MarchingCubes/Cave Crystal"
{
    Properties
    {
        _BaseColor ("Base colour", Color) = (0.86, 0.89, 0.92, 1)
        _MilkBase ("Milk at the base", Range(0, 1.5)) = 0.85
        _MilkTip ("Milk at the tip", Range(0, 1.5)) = 0.45
        _Extinction ("Extinction (per m)", Float) = 0.9
        _Wrap ("Diffuse wrap", Range(0, 1)) = 0.5
        _TransDistort ("Transmission normal distortion", Range(0, 1)) = 0.3
        _TransPower ("Transmission power", Float) = 4
        _TransScale ("Transmission scale", Float) = 1.4
        _ScatterTint ("Scatter tint", Color) = (0.85, 0.92, 1.0, 1)
        _Scatter ("Lantern scatter", Float) = 0.35
        _Rim ("Rim boost of the scatter", Float) = 0.5
        _GlintPower ("Glint power", Float) = 220
        _Glint ("Glint strength", Float) = 0.6
        _Glow ("Own glow (very slight)", Float) = 0.012
        _GlowColor ("Glow colour", Color) = (0.8, 0.88, 1.0, 1)
        [HideInInspector] _CaveV ("Sky visibility (1 open sky, 0 deep cave)", Float) = 0
    }

    HLSLINCLUDE
    #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

    CBUFFER_START(UnityPerMaterial)
        half4 _BaseColor;
        half  _MilkBase;
        half  _MilkTip;
        half  _Extinction;
        half  _Wrap;
        half  _TransDistort;
        half  _TransPower;
        half  _TransScale;
        half4 _ScatterTint;
        half  _Scatter;
        half  _Rim;
        half  _GlintPower;
        half  _Glint;
        half  _Glow;
        half4 _GlowColor;
        half  _CaveV;
    CBUFFER_END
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
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "CaveLight.hlsl"
            #include "CaveCrystalLight.hlsl"
            #include "Sky/SkyShadow.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uv         : TEXCOORD0;   // x thickness (m), y along-axis 0 base .. 1 apex
                half4  color      : COLOR;       // rgb milk, a per-crystal random
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS   : TEXCOORD1;
                float2 uv         : TEXCOORD2;
                half   fogFactor  : TEXCOORD3;
                half4  vcol       : COLOR;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o = (Varyings)0;
                // precise: the same clip position bit for bit in every pass (depth priming, Tools~/ShaderParity)
                precise float3 pws = TransformObjectToWorld(v.positionOS.xyz);
                precise float4 pcs = TransformWorldToHClip(pws);
                o.positionWS = pws;
                o.positionCS = pcs;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.uv = v.uv;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                o.vcol = v.color;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half3 N = (half3)normalize(i.normalWS);
                half3 V = (half3)normalize(_WorldSpaceCameraPos - i.positionWS);
                half thick = (half)i.uv.x;
                half along = (half)saturate(i.uv.y);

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
                half3 sun = mainLight.color * (mainLight.shadowAttenuation * saturate((dot(N, mainLight.direction) + _Wrap) / (1.0h + _Wrap)))
                          * (MC_CaveSun(_CaveV) * (half)SkySunShadow(i.positionWS));

                half3 diffuse, trans, scatter;
                MC_CrystalLamps(i.positionWS, N, V, thick, i.positionCS, diffuse, trans, scatter);

                half rim = pow(1.0h - saturate(dot(N, V)), 3.0h);
                half milk = lerp(_MilkBase, _MilkTip, along) * i.vcol.r;

                half3 color = _BaseColor.rgb * milk * (diffuse + SampleSH(N) * MC_CaveAmbient(_CaveV) + sun)
                            + _ScatterTint.rgb * (trans + scatter * (1.0h + _Rim * rim))
                            + MC_CaveLampsSpec(i.positionWS, N, V, i.positionCS, _GlintPower) * (_Glint * (0.5h + i.vcol.a))
                            + _GlowColor.rgb * (_Glow * (1.0h - 0.5h * along));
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

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            float3 _LightDirection;

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings ShadowVert(Attributes v)
            {
                Varyings o;
                precise float3 positionWS = TransformObjectToWorld(v.positionOS.xyz);
                float3 normalWS = TransformObjectToWorldNormal(v.normalOS);
                precise float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, _LightDirection));
                #if UNITY_REVERSED_Z
                    positionCS.z = min(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #else
                    positionCS.z = max(positionCS.z, UNITY_NEAR_CLIP_VALUE);
                #endif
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
            Cull Back
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex DepthVert
            #pragma fragment DepthFrag

            struct Attributes { float4 positionOS : POSITION; };
            struct Varyings { float4 positionCS : SV_POSITION; };

            Varyings DepthVert(Attributes v)
            {
                Varyings o;
                precise float3 pws = TransformObjectToWorld(v.positionOS.xyz);
                precise float4 pcs = TransformWorldToHClip(pws);
                o.positionCS = pcs;
                return o;
            }

            half4 DepthFrag(Varyings i) : SV_Target { return 0; }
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
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "DepthNormalsOut.hlsl"

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 normalWS : TEXCOORD0; };

            Varyings DepthNormalsVert(Attributes v)
            {
                Varyings o;
                precise float3 pws = TransformObjectToWorld(v.positionOS.xyz);
                precise float4 pcs = TransformWorldToHClip(pws);
                o.positionCS = pcs;
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 DepthNormalsFrag(Varyings i) : SV_Target { return MC_DepthNormalsOut(i.normalWS); }
            ENDHLSL
        }
    }
    FallBack Off
}
