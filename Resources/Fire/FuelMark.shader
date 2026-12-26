// Spilt fuel and scorched ground (Scripts/Fire/FireGround.cs): a box round a pool; what stands on the screen inside it is darkened where it lies close to one of the pool's places. So it lies on any ground without a mesh
// of its own, and goes with it when that is dug away. Drawn by Scripts/Items/GroundLayer.cs, before the flames.
Shader "Hidden/Marching Cubes/Fuel Mark"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-395" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "GroundLayer" }
            Blend SrcAlpha OneMinusSrcAlpha, Zero One
            Cull Front ZWrite Off ZTest Always
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "../../Shaders/Fire/FireNear.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "../../Shaders/Items/WoodLook.hlsl"
            float _SpotCount; float4 _SpotAt[32], _SpotUp[32], _SpotHow[32];      // place, radius | normal, flame | wet, scorched, 0 stone .. 1 soil
            float4 Vert(float3 p : POSITION) : SV_POSITION { return TransformWorldToHClip(TransformObjectToWorld(p)); }
            half4 Frag(float4 pos : SV_POSITION) : SV_Target
            {
                float2 suv = pos.xy / _ScaledScreenParams.xy; float depth = SampleSceneDepth(suv);
            #if UNITY_REVERSED_Z
                if (depth <= 0.0) discard;
            #else
                if (depth >= 1.0) discard;
            #endif
                float3 at = ComputeWorldSpacePosition(suv, depth, UNITY_MATRIX_I_VP), up = 1e-4 * float3(0, 1, 0); float slack = 1.0 + distance(at, _WorldSpaceCameraPos) / 30.0, wet = 0.0, burnt = 0.0, soft = 0.0, sum = 0.0, hot = 0.0;
                [loop] for (int i = 0; i < (int)_SpotCount; i++)
                {
                    float3 to = at - _SpotAt[i].xyz; float r = 1.7 * _SpotAt[i].w, off = dot(to, _SpotUp[i].xyz); float3 flat_ = to - off * _SpotUp[i].xyz; float d = dot(flat_, flat_) / (r * r);
                    [branch] if (d < 1.0 && abs(off) < 0.12 * slack) { float lies = 1.0 - smoothstep(0.05 * slack, 0.12 * slack, abs(off)), k = (1.0 - d) * (1.0 - d) * lies, f = max(0.0, 1.0 - 1.37 * d); up += k * _SpotUp[i].xyz; sum += k; wet += 1.7 * f * f * lies * _SpotHow[i].x; burnt += 1.6 * k * _SpotHow[i].y; soft += k * _SpotHow[i].z; hot += k * _SpotUp[i].w; }
                }
                if (max(wet, burnt) < 0.02) discard; up = normalize(up); soft /= max(sum, 1e-4);
                float far = saturate(1.5 - 40.0 * length(fwidth(at))), big = WoodNoise(at * 9.0 + 3.0), mid = lerp(0.5, WoodNoise(at * 34.0), far), small = lerp(0.5, WoodNoise(at * 120.0 + 7.0), saturate(1.5 - 130.0 * length(fwidth(at)))), ragged = 0.55 * big + 0.3 * mid + 0.15 * small;
                // the film ends in a clean line, soot and scorched earth fade out in flecks
                float film = smoothstep(0.30, 0.42, wet + 0.35 * (big - 0.5) + 0.12 * (mid - 0.5)), scorch = 0.84 * smoothstep(0.0, 0.85, 1.25 * (1.0 - exp(-1.1 * burnt)) - 0.65 * ragged), a = 1.0 - (1.0 - 0.5 * film) * (1.0 - scorch); if (a < 0.004) discard;
                float3 eye = GetWorldSpaceNormalizeViewDir(at), n = normalize(up + far * lerp(0.05, 0.35, soft) * (1.0 - 0.7 * film) * float3(big - 0.5, 0.0, mid - 0.5));
                InputData d_ = (InputData)0; d_.positionWS = at; d_.positionCS = pos; d_.normalWS = n; d_.viewDirectionWS = eye; d_.shadowCoord = TransformWorldToShadowCoord(at); d_.bakedGI = SampleSH(n); d_.normalizedScreenSpaceUV = suv; d_.shadowMask = half4(1, 1, 1, 1); float4 clip_ = TransformWorldToHClip(at); d_.fogCoord = ComputeFogFactor(clip_.z);
                SurfaceData s = (SurfaceData)0; s.albedo = lerp(float3(0.030, 0.026, 0.020), lerp(float3(0.014, 0.013, 0.013), float3(0.020, 0.015, 0.011), soft) * (0.7 + 0.6 * small), scorch / max(a, 1e-3)); s.smoothness = lerp(0.05, lerp(0.93, 0.6, soft), film * (1.0 - 0.6 * scorch)); s.occlusion = 1.0; s.alpha = 1.0;
                half4 c = UniversalFragmentPBR(d_, s); c.rgb = MixFog(c.rgb, InitializeInputDataFog(float4(at, 1.0), d_.fogCoord)); return half4(c.rgb, a);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
