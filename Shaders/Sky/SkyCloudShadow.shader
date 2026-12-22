// The main light's shadow for every pixel, as URP's ScreenSpaceShadows, times the shadow of the clouds (Scripts/Sky/SkyAir.cs). Beyond the shadow
// distance only the clouds' is left; the fade between them is done here, so the shaders that read this must not fade again (_MainLightShadowParams.zw = 0).
Shader "Hidden/Marching Cubes/Sky Cloud Shadow"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "SkyCloudShadow"
            Cull Off ZWrite Off ZTest Always

            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            #include "SkyAir.hlsl"

            Texture2D<float> _AirDepth;
            float4 _AirRight, _AirUp, _AirForward, _AirSize, _AirDepthParams, _AirLight;   // as in SkyAir.hlsl; xyz to the scene's light

            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return GetFullScreenTriangleVertexPosition(id); }

            float4 Frag(float4 p : SV_POSITION) : SV_Target
            {
                float depth = _AirDepth[(int2)p.xy];
                float shadow = 1.0;
                [branch] if (depth != _AirDepthParams.w)
                {
                    float2 q = p.xy / _AirSize.xy * 2.0 - 1.0;
                    float3 pos = _WorldSpaceCameraPos + (q.x * _AirRight.xyz + q.y * _AirUp.xyz + _AirForward.xyz) / (_AirDepthParams.x * depth + _AirDepthParams.y);
                #if defined(MAIN_LIGHT_CALCULATE_SHADOWS)
                    float4 coord = TransformWorldToShadowCoord(pos);
                    [branch] if (!(BEYOND_SHADOW_FAR(coord))) shadow = lerp(MainLightRealtimeShadow(coord), 1.0, GetMainLightShadowFade(pos));
                #endif
                    [branch] if (shadow > 0.0) shadow *= SkyCloudShadowAt(pos, _AirLight.xyz);
                }
                return shadow;
            }
            ENDHLSL
        }
    }
}
