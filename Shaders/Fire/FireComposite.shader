// Lays a marched fire (FireMarch.compute) over the picture: one quad over its box. Near an edge in depth it takes only the rays that saw the same depth.
Shader "Hidden/Marching Cubes/Fire Composite"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "FireComposite"
            Cull Off ZWrite Off ZTest Always
            Blend One SrcAlpha, Zero One

            HLSLPROGRAM
            #pragma target 5.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            Texture2D<float4> _FireTex;
            Texture2D<float> _FireFar, _FireDepth;
            float4 _FireRect;        // first full pixel, size in rays
            float4 _FireScreen;      // size of the picture, pixels a ray
            float4 _DepthParams;     // as in FireMarch.compute

            float4 Vert(uint id : SV_VertexID) : SV_POSITION
            {
                float2 c = float2(id == 1 || id == 2 || id == 4, id == 2 || id == 4 || id == 5);
                float2 p = min(_FireRect.xy + c * _FireRect.zw * _FireScreen.z, _FireScreen.xy) / _FireScreen.xy * 2.0 - 1.0;
            #if UNITY_UV_STARTS_AT_TOP
                p.y = -p.y;
            #endif
                return float4(p, 0.5, 1.0);
            }

            float4 Frag(float4 pos : SV_POSITION) : SV_Target
            {
                int2 at = (int2)pos.xy, size = (int2)_FireRect.zw;
                float2 q = (at - _FireRect.xy + 0.5) / _FireScreen.z - 0.5; int2 b = (int2)floor(q); float2 f = q - b;
                float d = _FireDepth[at], z = d == _DepthParams.w ? 1e6 : 1.0 / max(1e-7, _DepthParams.x * d + _DepthParams.y);
                float4 sum = 0.0; float all = 0.0;
                [unroll] for (int i = 0; i < 4; i++)
                {
                    int2 c = int2(i & 1, i >> 1), k = clamp(b + c, 0, size - 1);
                    float to = _FireFar[k], w = (c.x ? f.x : 1.0 - f.x) * (c.y ? f.y : 1.0 - f.y);
                    // this pixel ends before that ray did: the ray saw flame that is hidden here
                    if (z < 0.98 * to) w *= exp(-20.0 * (to - z) / z) + 1e-3;
                    sum += w * _FireTex[k]; all += w;
                }
                return sum / max(all, 1e-6);
            }
            ENDHLSL
        }
    }
}
