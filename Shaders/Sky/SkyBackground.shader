// The clear sky as the scene's skybox (Scripts/Sky/SkySystem.cs sets it): Scene view and reflections have the sky without the composite pass.
// Without a SkySystem it is a plain gradient.
Shader "Marching Cubes/Sky Background"
{
    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "SkyBackground"
            Cull Off ZWrite Off

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "SkyCelestial.hlsl"

            struct Attributes { float4 positionOS : POSITION; UNITY_VERTEX_INPUT_INSTANCE_ID };
            struct Varyings { float4 positionCS : SV_POSITION; float3 dir : TEXCOORD0; UNITY_VERTEX_OUTPUT_STEREO };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.dir = v.positionOS.xyz;
                return o;
            }

            float4 Frag(Varyings i) : SV_Target
            {
                float3 d = normalize(i.dir);
                if (_SkyViewSize.x < 2.0) return float4(lerp(float3(0.42, 0.50, 0.58), float3(0.10, 0.20, 0.42), sqrt(saturate(d.y))), 1.0);
                // the same everywhere on the screen, so stars keep their size when the camera turns
                float pixel = clamp(1.04 / max(1.0, abs(UNITY_MATRIX_P._m11) * _ScaledScreenParams.y), 1e-5, 0.02);
                // the sun's disc is brighter than a half float holds: enough to saturate, little enough for bloom
                // a coarse picture is a reflection: no sun in it (the scene's light has its own glint), no stars
                return float4(min(SkyRadiance(d, pixel, pixel < 0.006) * _SkyExposure.x, 100.0), 1.0);
            }
            ENDHLSL
        }
    }
}
