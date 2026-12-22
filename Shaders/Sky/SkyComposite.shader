// The one composite pass of the sky (Scripts/Sky/SkyAir.cs): air on the opaque things, clouds, optics, god rays. All its maths is AirCompose in SkyAir.hlsl.
Shader "Hidden/Marching Cubes/Sky Composite"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "SkyComposite"
            Cull Off ZWrite Off ZTest Always

            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #define SKY_COMPOSE
            #include "SkyAir.hlsl"

            Texture2D<float4> _AirScene;

            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return GetFullScreenTriangleVertexPosition(id); }

            float4 Frag(float4 p : SV_POSITION) : SV_Target
            {
                int2 at = (int2)p.xy;
                float3 x = AirCompose(p.xy / _AirSize.xy, _AirScene[at].rgb, _AirDepth[at]);
                // the camera's picture has 6 bits a colour (blue 5): the prototype's dither, one step of it
                float n = frac(52.9829189 * frac(dot(p.xy, float2(0.06711056, 0.00583715)))) - 0.5;
                return float4(max(0.0, x * (1.0 + _AirParts.w * n * float3(1.0, 1.0, 2.0) / 96.0)), 1.0);
            }
            ENDHLSL
        }
    }
}
