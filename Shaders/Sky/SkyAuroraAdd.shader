// Adds the aurora to the sky's pixels (Scripts/Sky/SkyFeature.cs), only while there is no SkyAir to composite it.
Shader "Hidden/Marching Cubes/Sky Aurora Add"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "SkyAuroraAdd"
            Cull Off ZWrite Off ZTest LEqual Blend One One, Zero One

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "SkyAurora.hlsl"

            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return GetFullScreenTriangleVertexPosition(id, UNITY_RAW_FAR_CLIP_VALUE); }
            float4 Frag(float4 p : SV_POSITION) : SV_Target { return float4(SkyAurora(GetNormalizedScreenSpaceUV(p)) * _SkyExposure.x, 0.0); }
            ENDHLSL
        }
    }
}
