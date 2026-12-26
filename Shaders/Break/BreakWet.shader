// A wet mark: darker and shining, gone from its rim inwards as it dries (_Dry 0 .. 1). Vertex alpha: how wet.
Shader "MarchingCubes/BreakWet"
{
    Properties { _Dry("Dry", Range(0, 1)) = 0 _Dark("Darker by", Range(0, 1)) = 0.5 }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-20" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha ZWrite Off Cull Off Offset -1, -1
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            CBUFFER_START(UnityPerMaterial)
                float _Dry, _Dark; float4 _Hit[6], _HitWay[6], _HitPlan[6]; float _HitCount;      // the last four only because BreakLook.hlsl names them
            CBUFFER_END
            #include "BreakLook.hlsl"
            #include "BreakGlint.hlsl"
            struct A { float3 p : POSITION; float3 n : NORMAL; float4 c : COLOR; };
            struct V { float4 pos : SV_POSITION; float3 ws : TEXCOORD0; float3 n : TEXCOORD1; float wet : TEXCOORD2; float fog : TEXCOORD3; };
            V Vert(A i) { V o; o.ws = TransformObjectToWorld(i.p); o.pos = TransformWorldToHClip(o.ws); o.n = TransformObjectToWorldNormal(i.n); o.wet = i.c.a; o.fog = ComputeFogFactor(o.pos.z); return o; }
            half4 Frag(V i) : SV_Target
            {
                float rough = BreakNoise(i.ws * 23.0) - 0.5, fine = BreakNoise(i.ws * 90.0) - 0.5, edge = i.wet - 0.25 + 0.35 * rough + 0.12 * fine - 1.15 * _Dry, wet = smoothstep(0.0, 0.08, edge); clip(wet - 0.01);
                float film = smoothstep(0.1, 0.5, edge); float3 n = normalize(i.n + 0.05 * float3(rough, fine, -rough)), v = GetWorldSpaceNormalizeViewDir(i.ws); float f = 0.02 + 0.98 * pow(1.0 - saturate(dot(n, v)), 5.0);
                float3 shine = film * (GlossyEnvironmentReflection(reflect(-v, n), 0.12, 1.0) * f + BreakGlints(i.ws, i.pos, n, v, 260.0, f)); float a = wet * lerp(0.55 * _Dark, _Dark, film); float3 fogged = MixFog(shine, InitializeInputDataFog(float4(i.ws, 1.0), i.fog)); return half4(lerp(shine, fogged, a), a);
            }
            ENDHLSL
        }
    }
}
