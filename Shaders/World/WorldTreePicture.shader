// Lays one picture of a tree into the album (WorldTreePictures.cs): the mean of the film's points that show it, premultiplied, and in alpha how many did
Shader "Hidden/MarchingCubes/World Tree Picture"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            ZTest Always ZWrite Off Cull Off Blend Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            Texture2D<float4> _Colour; Texture2D<float> _Deep; float4 _Cell;
            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return float4(id == 1 ? 3.0 : -1.0, id == 2 ? 3.0 : -1.0, 0.5, 1.0); }
            float4 Frag(float4 at : SV_POSITION) : SV_Target
            {
                int2 p = (int2)at.xy - (int2)_Cell.xy;
                if (any(p < 0) || any(p >= (int2)_Cell.zw)) discard;
                float4 sum = 0.0;
                [loop] for (int j = 0; j < 4; j++)
                    [loop] for (int i = 0; i < 4; i++)
                    {
                        int3 q = int3(p * 4 + int2(i, j), 0); float d = _Deep.Load(q);
                        #if UNITY_REVERSED_Z
                        bool there = d > 0.0;
                        #else
                        bool there = d < 1.0;
                        #endif
                        if (there) sum += float4(min(_Colour.Load(q).rgb, 1.0), 1.0);
                    }
                return sum / 16.0;
            }
            ENDHLSL
        }
    }
}
