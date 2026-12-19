// Editor batch 2026-12-19 follow-up: the keyword facts in a GRAPHICS shader, where they matter.
//   r  defined(MC_PROBE_M)                  multi_compile_local_vertex (the pragma of D1's MC_TERRAIN_PULLED):
//                                           expected 0 off, 1 on
//   g  defined(MC_PROBE_M_KEYWORD_DECLARED) expected 1 (Unity manual: "for each keyword in a set")
//   b  defined(MC_PROBE_G_KEYWORD_DECLARED) dynamic_branch_local: expected 1. URP's fog code is gated on
//                                           exactly this (FOG_LINEAR_KEYWORD_DECLARED), and every project
//                                           shader declares fog as dynamic_branch.
//   a  if (MC_PROBE_G), under that guard    expected to follow the keyword (the URP fog pattern)
Shader "Hidden/TerrainGen/KeywordProbeDynamic"
{
    SubShader
    {
        Cull Off ZWrite Off ZTest Always Blend Off
        Pass
        {
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local_vertex _ MC_PROBE_M
            #pragma dynamic_branch_local _ MC_PROBE_G
            #include "UnityCG.cginc"

            struct V { float4 pos : SV_POSITION; float2 rg : TEXCOORD0; };
            V Vert(appdata_base v)
            {
                V o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.rg = 0;
            #if defined(MC_PROBE_M)
                o.rg.x = 1;
            #endif
            #if defined(MC_PROBE_M_KEYWORD_DECLARED)
                o.rg.y = 1;
            #endif
                return o;
            }
            float4 Frag(V i) : SV_Target
            {
                float b = 0, a = 0;
            #if defined(MC_PROBE_G_KEYWORD_DECLARED)
                b = 1;
                if (MC_PROBE_G) a = 1;
            #endif
                return float4(i.rg, b, a);
            }
            ENDCG
        }
    }
}
