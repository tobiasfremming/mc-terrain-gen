// Glass that breaks: see-through, with bright edges where it is broken.
Shader "MarchingCubes/BreakGlass"
{
    Properties { _Tint("Tint", Color) = (0.75, 0.88, 0.85, 1) _Kind("", Float) = 6 }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _Tint; float _Kind; float4 _Hit[6], _HitWay[6], _HitPlan[6]; float _HitCount;
        CBUFFER_END
        struct A { float3 p : POSITION; float3 n : NORMAL; float4 rest : TEXCOORD0; UNITY_VERTEX_INPUT_INSTANCE_ID };
        ENDHLSL
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha ZWrite Off Cull Back
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "BreakLook.hlsl"
            #include "BreakGlint.hlsl"
            struct V { float4 pos : SV_POSITION; float3 ws : TEXCOORD0; float3 n : TEXCOORD1; float4 fresh : TEXCOORD2; float fog : TEXCOORD3; };
            V Vert(A i) { UNITY_SETUP_INSTANCE_ID(i); V o; o.ws = TransformObjectToWorld(i.p); o.pos = TransformWorldToHClip(o.ws); o.n = TransformObjectToWorldNormal(i.n); o.fresh = i.rest; o.fog = ComputeFogFactor(o.pos.z); return o; }
            half4 Frag(V i) : SV_Target
            {
                float2 struck = BreakStruck(i.fresh.xyz, length(fwidth(i.fresh.xyz))); float broken = saturate(i.fresh.w + 0.9 * max(struck.x, struck.y)); float3 n = normalize(i.n), v = GetWorldSpaceNormalizeViewDir(i.ws); Light l = GetMainLight(TransformWorldToShadowCoord(i.ws)); float f = 0.04 + 0.96 * pow(1.0 - saturate(dot(n, v)), 5.0);
                float3 sky = GlossyEnvironmentReflection(reflect(-v, n), 0.05, 1.0), c = sky * f + BreakGlints(i.ws, i.pos, n, v, 900.0, f); float alpha = 0.10 + f; float3 body = _Tint.rgb * (SampleSH(n) + l.color * 0.25 * l.shadowAttenuation + 0.3 * BreakGlow(i.ws, i.pos)); c += body * 0.10; c = lerp(c, body * 0.75 + sky * 0.1, 0.8 * broken); alpha = saturate(lerp(alpha, 0.85, broken));
                float3 fogged = MixFog(c, InitializeInputDataFog(float4(i.ws, 1.0), i.fog)); return half4(lerp(c, fogged, alpha), alpha);
            }
            ENDHLSL
        }
    }
}
