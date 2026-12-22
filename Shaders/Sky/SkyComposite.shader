// The one composite pass of the sky (Scripts/Sky/SkyAir.cs): air on the opaque things, clouds, optics, god rays: AirCompose in SkyAir.hlsl. Before and after it: SkyGrade.hlsl.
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
            #include "SkyGrade.hlsl"

            Texture2D<float4> _AirScene;

            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return GetFullScreenTriangleVertexPosition(id); }

            float4 Frag(float4 p : SV_POSITION) : SV_Target
            {
                int2 at = (int2)p.xy;
                float2 uv = p.xy / _AirSize.xy;
                float3 x = _AirScene[at].rgb;
                float depth = _AirDepth[at];
                [branch] if (_SkyNightEye.x + _SkyNightEye.y > 0.0 && depth != _AirDepthParams.w) x = SkyNightEye(x);
                [branch] if (_SkyNightEye.w > 0.0 && depth != _AirDepthParams.w) x = SkyDayShade(x);
                x = AirCompose(uv, x, depth);
                [branch] if (_SkyCover.x > 0.0)
                {
                    float3 ray = AirRay(uv);
                    x = SkyCoverBase(x, normalize(ray), depth == _AirDepthParams.w ? 0.0 : 1.0 - smoothstep(0.1, 1.0, 1000.0 * AirKm(depth, ray) / max(1.0, _SkyHaze.w)));
                }
                // the camera's picture has 6 bits a colour (blue 5): the prototype's dither, one step of it
                float n = frac(52.9829189 * frac(dot(p.xy, float2(0.06711056, 0.00583715)))) - 0.5;
                return float4(max(0.0, x * (1.0 + _AirParts.w * n * float3(1.0, 1.0, 2.0) / 96.0)), 1.0);
            }
            ENDHLSL
        }
    }
}
