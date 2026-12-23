// The ground under the snow, seen straight from above: world y of the highest thing in each texel (Scripts/Snow/SnowGround.cs).
Shader "Hidden/MarchingCubes/SnowGround"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "Height"
            Cull Off ZTest Always ZWrite Off
            Blend One One
            BlendOp Max
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            float4 _SnowGroundRect;     // xy world xz of its corner, z 1 / its side
            float4x4 _SnowGroundToWorld;
            struct V { float4 positionCS : SV_POSITION; float y : TEXCOORD0; };
            V Vert(float3 positionOS : POSITION)
            {
                V o; float3 p = mul(_SnowGroundToWorld, float4(positionOS, 1.0)).xyz;
                float2 uv = (p.xz - _SnowGroundRect.xy) * _SnowGroundRect.z;
            #if UNITY_UV_STARTS_AT_TOP
                uv.y = 1.0 - uv.y;      // texel row 0 is the corner's
            #endif
                o.positionCS = float4(uv * 2.0 - 1.0, 0.5, 1.0); o.y = p.y;
                return o;
            }
            float4 Frag(V i) : SV_Target { return i.y; }
            ENDHLSL
        }
    }
}
