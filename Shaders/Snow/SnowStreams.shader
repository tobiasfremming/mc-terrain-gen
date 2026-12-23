// Streamers of loose snow over the ground: the whole picture, laid on what the depth texture shows. Drawn by Scripts/Snow/SnowBlow.cs, only while it blows. SNOW.md.
Shader "MarchingCubes/SnowStreams"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+4" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Streamers"
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha
            ZWrite Off
            Cull Off
            ZTest Always
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "../Sky/SkyShadow.hlsl"
            #define SNOW_BLOW_LIT
            #include "SnowBlow.hlsl"
            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return float4((id == 1u ? 3.0 : -1.0), (id == 2u ? 3.0 : -1.0), UNITY_NEAR_CLIP_VALUE, 1.0); }
            half4 Frag(float4 at : SV_POSITION) : SV_Target
            {
                float depth = LoadSceneDepth((uint2)at.xy);
                float3 p = ComputeWorldSpacePosition(at.xy / _ScaledScreenParams.xy, depth, UNITY_MATRIX_I_VP), dx = ddx(p), dy = ddy(p), eye = _WorldSpaceCameraPos - p;
                float dist = length(eye), far = 1.0 - smoothstep(0.55, 1.0, dist / _BlowWind.w); half4 c = 0;
                [branch] if (far > 0.0)
                {
                    float up = abs(normalize(cross(dy, dx) + float3(0, 1e-9, 0)).y), on = smoothstep(0.55, 0.85, up);
                    // near by it is known how high above the snow something is: over the knee there is little
                    float near = SnowFieldNear(p.xz);
                    [branch] if (near > 0.0)
                    {
                        float h = p.y - _SnowTop.Load(int3(SnowWrap((int2)floor(p.xz / _SnowField.x), (int)_SnowField.y), 0));
                        on = lerp(on, exp(-max(h - 0.03, 0.0) / 0.18), near);
                    }
                    float a = far * on * _BlowWind.z * SnowLoose(p) * smoothstep(0.5, 2.5, dist);
                    [branch] if (a > 0.004)
                    {
                        a *= SnowStream(p.xz, dx.xz, dy.xz);
                        // seen flat along the ground there is more of it in the way
                        a = 1.0 - exp(-a * clamp(0.35 / max(abs(eye.y) / dist, 0.08), 0.7, 2.6));
                        c = Lit(p, eye / dist, MainLightRealtimeShadow(TransformWorldToShadowCoord(p)), 0.75 * a);
                    }
                }
                return c;
            }
            ENDHLSL
        }
    }
}
