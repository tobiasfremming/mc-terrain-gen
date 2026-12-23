// The Ground Lab's map of grounds or hardness, laid over the terrain's chunks after they are drawn, with their vertices (TerrainDrawList.Map, TerrainOver.Map). Scripts/Ground/LandMap.cs fills the texture.
Shader "MarchingCubes/Land Map"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+481" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha, Zero One

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_local_vertex _ MC_TERRAIN_PULLED

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "../TerrainVertexFetch.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            Texture2D _LandMap; float4 _LandMapAt;      // lowest height, 1 / heights
            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; };

            Varyings Vert(MC_TerrainInput i)
            {
                Varyings o; MC_TerrainVertex t = MC_FetchTerrainVertex(i);
                precise float3 positionWS = MC_TerrainPositionWS(t); precise float4 pcs = TransformWorldToHClip(positionWS);      // to the bit as in SandTerrain
                o.positionWS = positionWS; o.positionCS = pcs; o.normalWS = MC_TerrainNormalWS(t); return o;
            }

            half4 Frag(Varyings i, bool isFront : SV_IsFrontFace) : SV_Target
            {
                float3 n = normalize(i.normalWS); if (!isFront) n = -n;
                float3 c = _LandMap.SampleLevel(sampler_LinearClamp, float2(0.5 * n.y + 0.5, (i.positionWS.y - _LandMapAt.x) * _LandMapAt.y), 0).rgb;
                return half4(c * (0.35 + 0.65 * saturate(dot(n, GetMainLight().direction))), 0.8);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
