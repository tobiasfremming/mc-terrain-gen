// Waterfall mist, spray and droplets (WaterRivers, WaterFallSpray): soft round particles lit like the water's foam -
// the sun and the sky's ambient above ground (none underground: _CaveDark 1), and point lights (a lantern) everywhere -
// so mist is dark in a cave unless something lights it. The disc is computed from the UV (no texture: nothing can come
// out as a hard-edged square), soft against the geometry it meets (scene depth, 1.5 m). Alpha blended, no depth write.
// Per particle: vertex colour (rgb tint, a opacity), uv the billboard's corners.
Shader "MarchingCubes/WaterMist"
{
    Properties
    {
        _CaveDark ("Underground (no sky)", Range(0, 1)) = 0
        _SoftFade ("Soft against geometry (m)", Float) = 1.5
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "WaterLight.hlsl"

            float _CaveDark, _SoftFade;

            struct Attributes { float3 positionOS : POSITION; float4 color : COLOR; float2 uv : TEXCOORD0; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                float4 color : TEXCOORD2;
                float eyeDepth : TEXCOORD3;
                float fogFactor : TEXCOORD4;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.uv = v.uv;
                o.color = v.color;
                o.eyeDepth = -TransformWorldToView(o.positionWS).z;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                // a soft puff: gaussian, forced to 0 at the rim (never a disc's edge)
                float2 q = i.uv * 2.0 - 1.0;
                float r2 = dot(q, q);
                float rim = saturate(1.0 - r2);
                float a = exp(-3.0 * r2) * rim * rim;
                float2 suv = GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(suv), _ZBufferParams);
                a *= saturate((sceneEye - i.eyeDepth) / max(_SoftFade, 1e-3));
                a *= i.color.a;
                a *= saturate((i.eyeDepth - 1.0) / 2.5);   // none in the camera's face: fades in from 1 to 3.5 m
                if (a <= 0.002) discard;
                float3 V = normalize(_WorldSpaceCameraPos - i.positionWS);
                Light ml = WaterSun(i.positionWS);
                float sky = 1.0 - _CaveDark;
                // a cloud scatters light every way: half the sun whatever the side, the sky's ambient around
                float3 light = (ml.color * 0.5 + SampleSH(float3(0, 1, 0))) * sky;
                float3 plSpec = 0.0, plIn = 0.0;
                WaterPointLights(i.positionWS, V, V, V, suv, 1.0, plSpec, plIn);
                // a lamp right next to a puff must not blow it to white: its light saturates softly
                float pl = max(plIn.r, max(plIn.g, plIn.b));
                light += 0.8 * plIn / (1.0 + pl);
                float3 col = i.color.rgb * light;
                col = MixFog(col, i.fogFactor);
                return half4(col, a);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
