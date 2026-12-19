// Task 9 probe: a shader_feature_local_fragment keyword that is off must be UNDEFINED, not defined as 0.
// Red = defined(MC_PROBE_L) ? 1 : 0. The style scheme in BiomeEvaluate.hlsl relies on this.
Shader "Hidden/TerrainGen/KeywordProbe"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Pass
        {
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma shader_feature_local_fragment _ MC_PROBE_L
            #include "UnityCG.cginc"

            struct V { float4 pos : SV_POSITION; };
            V Vert(appdata_base v) { V o; o.pos = UnityObjectToClipPos(v.vertex); return o; }
            fixed4 Frag(V i) : SV_Target
            {
            #if defined(MC_PROBE_L)
                return fixed4(1, 0, 0, 1);
            #else
                return fixed4(0, 0, 0, 1);
            #endif
            }
            ENDCG
        }
    }
}
