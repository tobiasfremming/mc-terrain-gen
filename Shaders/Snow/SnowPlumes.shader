// Plumes of snow off the crests, a quad each. Drawn by Scripts/Snow/SnowBlow.cs, only while it blows. SNOW.md.
Shader "MarchingCubes/SnowPlumes"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+5" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Plumes"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "../Sky/SkyShadow.hlsl"
            #define SNOW_BLOW_LIT
            #include "SnowBlow.hlsl"
            float4 _Plumes[48], _PlumeWinds[48];
            struct Varyings { float4 at : SV_POSITION; float2 q : TEXCOORD0; float3 p : TEXCOORD1; nointerpolation float4 c : TEXCOORD2; nointerpolation float s : TEXCOORD3; };
            Varyings Vert(uint id : SV_VertexID, uint n : SV_InstanceID)
            {
                SnowPlume c = SnowPlumeOf(_Plumes[n], _PlumeWinds[n], _WorldSpaceCameraPos); uint k = id < 3u ? id : id == 3u ? 2u : id == 4u ? 1u : 3u; Varyings o;
                o.q = float2(k & 1u, ((k & 2u) ? c.high : c.low) * ((k & 1u) ? 1.0 : SNOW_PLUME_ROOT)); o.p = c.root + c.along * (o.q.x * c.length) + c.up * o.q.y; o.c = float4(c.length, c.low, c.high, c.strength); o.s = c.seed;
                o.at = c.strength > 0.003 ? TransformWorldToHClip(o.p) : float4(2, 2, 2, 1); return o;
            }
            half4 Frag(Varyings i) : SV_Target
            {
                SnowPlume c = (SnowPlume)0; c.length = i.c.x; c.low = i.c.y; c.high = i.c.z; c.strength = i.c.w; c.seed = i.s; float2 s = float2(i.q.x * c.length, i.q.y);
                float a = SnowPlumeAt(c, i.q, ddx(s), ddy(s)); float3 eye = _WorldSpaceCameraPos - i.p;
                a *= saturate((LinearEyeDepth(LoadSceneDepth((uint2)i.at.xy), _ZBufferParams) - i.at.w) / 6.0);
                return Lit(i.p, normalize(eye), 1.0, 0.8 * a);
            }
            ENDHLSL
        }
    }
}
