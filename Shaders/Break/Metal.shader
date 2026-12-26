// Metal that has been bent and dented (Scripts/Break/Metal*.cs): paint, rust and scratches stay on the place where they were, whatever its shape is now.
// TEXCOORD0: the place in the whole thing before it was hit (m). COLOR: r bare metal where something struck, g worked (creases: the paint cracks there), b glow, 0 cold .. 1 at 1200 C.
Shader "MarchingCubes/Metal"
{
    Properties
    {
        _Tint("Metal (linear)", Vector) = (0.36, 0.36, 0.37, 1)
        _Paint("Paint (linear), w 1 painted", Vector) = (0, 0, 0, 0)
        _Rust("Rust", Range(0, 1)) = 0.25
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _Tint, _Paint; float _Rust;
        CBUFFER_END
        struct A { float3 p : POSITION; float3 n : NORMAL; half4 c : COLOR; float3 rest : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #define _HitCount 0
            static const float4 _Hit[1] = { float4(0, 0, 0, 0) }, _HitWay[1] = { float4(0, 0, 0, 0) }, _HitPlan[1] = { float4(0, 0, 0, 0) };
            #include "BreakLook.hlsl"

            struct V { float4 pos : SV_POSITION; float3 ws : TEXCOORD0; float3 n : TEXCOORD1; half4 c : TEXCOORD2; float3 rest : TEXCOORD3; float fog : TEXCOORD4; };
            V Vert(A i) { UNITY_SETUP_INSTANCE_ID(i); V o; o.ws = TransformObjectToWorld(i.p); o.pos = TransformWorldToHClip(o.ws); o.n = TransformObjectToWorldNormal(i.n); o.c = i.c; o.rest = i.rest; o.fog = ComputeFogFactor(o.pos.z); return o; }

            half4 Frag(V i, bool front : SV_IsFrontFace) : SV_Target
            {
                float3 n = normalize(i.n), p = i.rest; if (!front) n = -n; float pixel = length(fwidth(p)), fine = saturate(1.5 - 350.0 * pixel), big = BreakNoise(p * 5.0), mid = BreakNoise(p * 24.0), small = lerp(0.5, BreakNoise(p * 260.0), fine);
                float struck = smoothstep(0.35, 0.6, i.c.r + 0.35 * (mid - 0.5) + 0.25 * (small - 0.5)), worked = smoothstep(0.45, 0.75, i.c.g + 0.5 * (small - 0.5) + 0.3 * (mid - 0.5));
                float rust = _Rust * smoothstep(0.75 - 0.5 * _Rust, 0.95 - 0.35 * _Rust, 0.55 * big + 0.45 * mid), paint = _Paint.w * (1.0 - max(struck, 0.85 * worked)) * (1.0 - smoothstep(0.0, 0.25, rust - 0.1 * small));
                float3 bare = _Tint.rgb * lerp(0.8, 1.1, mid), bright = saturate(_Tint.rgb * 1.7 + 0.04), rusty = lerp(float3(0.17, 0.065, 0.025), float3(0.30, 0.13, 0.045), small) * lerp(0.7, 1.1, mid);
                float3 albedo = lerp(lerp(bare, bright, struck), rusty, rust * (1.0 - struck)); float metal = lerp(1.0, 0.1, rust * (1.0 - struck)), smooth = lerp(lerp(0.42, 0.68, struck) - 0.12 * small, 0.12, rust * (1.0 - struck));
                albedo = lerp(albedo, _Paint.rgb * lerp(0.85, 1.1, big), paint); metal *= 1.0 - paint; smooth = lerp(smooth, 0.48 - 0.15 * big, paint);

                InputData d = (InputData)0; d.positionWS = i.ws; d.positionCS = i.pos; d.normalWS = n; d.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.ws); d.shadowCoord = TransformWorldToShadowCoord(i.ws);
                d.fogCoord = i.fog; d.bakedGI = SampleSH(n); d.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.pos); d.shadowMask = half4(1, 1, 1, 1);
                SurfaceData o = (SurfaceData)0; o.albedo = albedo; o.smoothness = smooth; o.metallic = metal; o.occlusion = 1.0; o.alpha = 1.0; float hot = saturate((i.c.b * 1200.0 - 520.0) / 680.0); o.emission = float3(1.0, 0.09 + 0.45 * hot * hot, 0.01 + 0.12 * hot * hot * hot) * (3.0 * hot * hot);
                half4 c = UniversalFragmentPBR(d, o); c.rgb = MixFog(c.rgb, InitializeInputDataFog(float4(i.ws, 1.0), i.fog)); return half4(c.rgb, 1.0);
            }
            ENDHLSL
        }
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ColorMask 0
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            float3 _LightDirection, _LightPosition;
            float4 Vert(A i) : SV_POSITION
            {
                UNITY_SETUP_INSTANCE_ID(i);
                float3 ws = TransformObjectToWorld(i.p), n = TransformObjectToWorldNormal(i.n);
            #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                float3 l = normalize(_LightPosition - ws);
            #else
                float3 l = _LightDirection;
            #endif
                return ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(ws, n, l)));
            }
            half4 Frag() : SV_Target { return 0; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            float4 Vert(A i) : SV_POSITION { UNITY_SETUP_INSTANCE_ID(i); return TransformObjectToHClip(i.p); }
            half Frag(float4 pos : SV_POSITION) : SV_Target { return pos.z; }
            ENDHLSL
        }
        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "../DepthNormalsOut.hlsl"
            struct V { float4 pos : SV_POSITION; float3 n : TEXCOORD0; };
            V Vert(A i) { UNITY_SETUP_INSTANCE_ID(i); V o; o.pos = TransformObjectToHClip(i.p); o.n = TransformObjectToWorldNormal(i.n); return o; }
            half4 Frag(V i, bool front : SV_IsFrontFace) : SV_Target { return MC_DepthNormalsOut(front ? i.n : -i.n); }
            ENDHLSL
        }
        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }
            ColorMask RG
            HLSLPROGRAM
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ObjectMotionVectors.hlsl"
            ENDHLSL
        }
    }
}
