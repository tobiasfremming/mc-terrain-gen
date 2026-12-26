// A whole bottle with what is in it (Scripts/Items/BottleMeshes.cs draws it). One closed shell; for each pixel the ray is followed through front wall, air or liquid, cloth and back wall (BottleLook.hlsl), so their order is right from every side.
// Drawn twice: _Shine 0 multiplies the picture by what comes through, _Shine 1 adds reflections and glow. Bending uses the picture before the transparent things (_Has.x), which has the flames in it.
//   _Plane  the liquid's surface in the bottle's space (normal, height)    _Shake  bubbles, waves, s, seed    _Show  how much of a ghost is there, how much is bent
Shader "MarchingCubes/Bottle"
{
    Properties
    {
        _Tint("Glass", Color) = (0.52, 0.50, 0.30, 1)
        [HideInInspector] _Shine("", Float) = 0
        [HideInInspector] _Src("", Float) = 0
        [HideInInspector] _Dst("", Float) = 3
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        HLSLINCLUDE
        #pragma target 4.5
        #pragma editor_sync_compilation
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        CBUFFER_START(UnityPerMaterial)
            float4 _Lathe[32]; float4 _Counts, _Tint, _Has, _Plane, _Shake, _Show; float _Shine, _Src, _Dst;
        CBUFFER_END
        struct A { float3 p : POSITION; float3 n : NORMAL; };
        ENDHLSL
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend [_Src] [_Dst], Zero One
            ZWrite Off Cull Back
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "BottlePass.hlsl"
            ENDHLSL
        }
        Pass
        {
            Name "BehindFlames"
            Tags { "LightMode" = "BottleLayer" }
            Blend [_Src] [_Dst], Zero One
            ZWrite Off Cull Back
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "BottlePass.hlsl"
            ENDHLSL
        }
        // The liquid throws a shadow, the glass a thin one.
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On ZTest LEqual ColorMask 0 Cull Back
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection, _LightPosition;
            struct V { float4 pos : SV_POSITION; float3 os : TEXCOORD0; };
            V Vert(A i)
            {
                V o; float3 ws = TransformObjectToWorld(i.p), n = TransformObjectToWorldNormal(i.n);
            #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                float3 l = normalize(_LightPosition - ws);
            #else
                float3 l = _LightDirection;
            #endif
                o.pos = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(ws, n, l))); o.os = i.p; return o;
            }
            half4 Frag(V i) : SV_Target { float full = dot(_Plane.xyz, i.os) < _Plane.w ? 0.7 : 0.3; clip(full - frac(52.9829189 * frac(dot(floor(i.pos.xy), float2(0.06711056, 0.00583715))))); return 0; }
            ENDHLSL
        }
    }
}
