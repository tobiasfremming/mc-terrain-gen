// The outline of the flake that would come off (StoneWork): full where it lies on the side one sees, faint through the stone.
Shader "MarchingCubes/StoneLine"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+50" "RenderPipeline" = "UniversalPipeline" }
        Blend SrcAlpha OneMinusSrcAlpha ZWrite Off Cull Off
        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        struct V { float4 pos : SV_POSITION; half4 c : COLOR; };
        V Vert(float3 p : POSITION, half4 c : COLOR) { V o; o.pos = TransformObjectToHClip(p); o.c = c; return o; }
        ENDHLSL
        Pass
        {
            Name "Seen" Tags { "LightMode" = "UniversalForward" } ZTest LEqual
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(V i) : SV_Target { return i.c; }
            ENDHLSL
        }
        Pass
        {
            Name "Behind" Tags { "LightMode" = "SRPDefaultUnlit" } ZTest Greater
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            half4 Frag(V i) : SV_Target { return half4(i.c.rgb, 0.3 * i.c.a); }
            ENDHLSL
        }
    }
}
