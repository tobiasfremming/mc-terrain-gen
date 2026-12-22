// Underwater fog (URP): drawn by WaterUnderwater.cs over the whole screen just past the near plane while the
// camera is under a water body (WaterSystem picks it and publishes the globals below). Two draws of this
// shader, after the transparents (queue Transparent+100 / +101) so the surface seen from below is fogged too:
//
//   _UnderwaterPass 0   Blend DstColor Zero   multiplies the frame by T = exp(-absorption * path) per channel
//   _UnderwaterPass 1   Blend One One         adds scatterColor * (ambient + sun) * (1 - T)
//
// path = the view ray's length in the water: from the pixel's near-plane point to the opaque scene
// (_CameraDepthTexture), or to the surface plane if the ray leaves the water through it first. A pixel whose
// near-plane point is above the plane is left alone, so a camera straddling the waterline shows a clean split.
//
// Globals (WaterSystem): _UnderwaterActive (0/1), _UnderwaterPlane (xyz = up, w = level: dot(up, p) == level on
// the surface), _UnderwaterAbsorption (rgb per metre), _UnderwaterScatter (rgb).
Shader "MarchingCubes/WaterUnderwater"
{
    Properties
    {
        [Enum(UnityEngine.Rendering.BlendMode)] _SrcBlend ("Src blend", Float) = 2   // DstColor
        [Enum(UnityEngine.Rendering.BlendMode)] _DstBlend ("Dst blend", Float) = 0   // Zero
        _UnderwaterPass ("Pass (0 = transmittance, 1 = scatter)", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent+100" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite Off
            ZTest Always
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "WaterLight.hlsl"

            float _UnderwaterPass;
            float _UnderwaterActive;
            float4 _UnderwaterPlane;
            float4 _UnderwaterAbsorption;
            float4 _UnderwaterScatter;
            float4 _UnderwaterTurbidity;   // rgb particle colour, w extinction per metre (WaterLight.hlsl)

            struct Attributes { float3 positionOS : POSITION; float2 uv : TEXCOORD0; };
            struct Varyings { float4 positionCS : SV_POSITION; };

            // The quad's uv straight to clip space, just inside the near plane: it covers the screen whatever
            // the camera (WaterUnderwater gives it huge bounds so it is never culled).
            Varyings Vert(Attributes input)
            {
                Varyings o;
                o.positionCS = float4(input.uv * 2.0 - 1.0, UNITY_NEAR_CLIP_VALUE * 0.999, 1.0);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half4 none = _UnderwaterPass < 0.5 ? half4(1, 1, 1, 1) : half4(0, 0, 0, 0);
                if (_UnderwaterActive < 0.5) return none;

                float2 uv = GetNormalizedScreenSpaceUV(i.positionCS);
                float raw = SampleSceneDepth(uv);
            #if UNITY_REVERSED_Z
                float nearDevice = 1.0;
                float sceneDevice = raw;
            #else
                float nearDevice = UNITY_NEAR_CLIP_VALUE;
                float sceneDevice = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, raw);
            #endif
                float3 p0 = ComputeWorldSpacePosition(uv, nearDevice, UNITY_MATRIX_I_VP);
                float3 ps = ComputeWorldSpacePosition(uv, sceneDevice, UNITY_MATRIX_I_VP);

                float3 up = _UnderwaterPlane.xyz;
                float below0 = _UnderwaterPlane.w - dot(up, p0);   // > 0: the near-plane point is in the water
                if (below0 <= 0.0) return none;

                float3 ray = ps - p0;
                float path = length(ray);
                float3 dir = ray / max(path, 1e-5);
                float rise = dot(up, dir);
                if (rise > 1e-4) path = min(path, below0 / rise);   // leaves the water through the surface

                float3 T = exp(-WaterExtinction(_UnderwaterAbsorption.rgb, _UnderwaterTurbidity) * path);
                if (_UnderwaterPass < 0.5) return half4(T, 1.0);

                WaterSun(_WorldSpaceCameraPos);
                // tends to WaterDeepColor at infinity: the same colour the surface shows from below beyond the
                // Snell window (Water.shader FragBelow)
                return half4(WaterInscatterColor(_UnderwaterScatter.rgb, _UnderwaterAbsorption.rgb, _UnderwaterTurbidity, up) * (1.0 - T), 0.0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
