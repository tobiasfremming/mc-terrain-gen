// Test-only probe for Shaders/Biomes/TerrainLayerSurface.hlsl (terrain feedback 2026-12-18 T1):
// unlit, outputs MC_LayerSurfaceAt's albedo for layer _ProbeLayer, lit by the detail normal's
// up component (so a broken normal shows as black/NaN). Its pass is named ForwardLit so
// TerrainShadeHarness can draw it like the terrain material.
Shader "Hidden/TerrainGen/LayerSurfaceProbe"
{
    Properties
    {
        _ProbeLayer ("Layer", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "../../../Shaders/Biomes/TerrainLayerSurface.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _ProbeLayer;
            CBUFFER_END

            struct Attributes { float4 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 normalWS : TEXCOORD1; };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 n = normalize(i.normalWS);
                MC_TriFrame f = MC_LayerSurfaceFrame(i.positionWS, n);
                MC_LayerSurface s = MC_LayerSurfaceAt(f, i.positionWS, n, (int)_ProbeLayer, 1.0h);
                half lit = (half)(0.5 + 0.5 * saturate(dot(s.normalWS, n)));
                return half4(s.albedo * lit, 1);
            }
            ENDHLSL
        }
    }
}
