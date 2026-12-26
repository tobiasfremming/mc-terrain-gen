// What GemsSplash.cs throws: 0 drops, 1 torn clumps of white water, 2 mist, 3 bubbles under water. Each flies on its own from what it was given at birth:
// gravity and the air's drag have an exact answer, so there is nothing to step.
Shader "MarchingCubes/GemsSplash"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-6" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend One OneMinusSrcAlpha ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "GemsWaves.hlsl"
            #include "GemsUnder.hlsl"
            struct Bit { float4 at, go, how; };
            StructuredBuffer<Bit> _GemsBits; float _GemsNow;
            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float4 uv : TEXCOORD1; nointerpolation float4 kind : TEXCOORD2; nointerpolation float sunny : TEXCOORD3; };   // uv: corner, age 0..1, fog; kind: kind, chance, strength, size

            Varyings Vert(float4 v : POSITION)
            {
                Varyings o = (Varyings)0; Bit b = _GemsBits[(uint)(v.z + 0.5)]; float t = _GemsNow - b.at.w, life = b.go.w, kind = b.how.y, chance = b.how.z, level = b.how.w;
                o.positionCS = float4(0, 0, -10, 1);   // nowhere
                if (t < 0.0 || t > life) return o;
                float drag = kind < 0.5 ? 0.35 : kind < 1.5 ? 1.1 : kind < 2.5 ? 2.6 : 4.0, pull = kind < 1.5 ? -9.81 : kind < 2.5 ? -0.5 : 4.0 * lerp(0.35, 0.9, chance);
                float3 g = float3(0, pull / drag, 0), v0 = b.go.xyz; float left = exp(-drag * t);
                float3 at = b.at.xyz + (v0 - g) * ((1.0 - left) / drag) + g * t, now = (v0 - g) * left + g; float age = t / life, size = b.how.x, strength = 1.0;
                if (kind < 1.5 && now.y < 0.0 && at.y < level - 0.5 * size) return o;
                if (kind > 2.5)
                {
                    at.xz += size * 1.5 * float2(sin(t * 9.0 + chance * 40.0), cos(t * 7.5 + chance * 70.0)); if (at.y > level - 0.01) return o;
                }
                float3 toEye = _WorldSpaceCameraPos - at; float far = length(toEye); toEye /= max(far, 1e-4);
                if (kind > 0.5 && kind < 1.5) size *= 0.55 + 1.9 * sqrt(age);
                if (kind > 1.5 && kind < 2.5) size *= 0.5 + 2.2 * sqrt(age);
                float pixel = far * 2.0 / (UNITY_MATRIX_P._m11 * _ScreenParams.y); strength = kind < 0.5 || kind > 2.5 ? min(size / (0.6 * abs(pixel)), 1.0) : 1.0; size = max(size, 0.6 * abs(pixel));
                float3 across = now - toEye * dot(now, toEye); float fast = length(across); float3 y = fast > 0.05 ? across / fast : float3(0, 1, 0);
                if (kind > 1.5) { y = normalize(float3(0, 1, 0) - toEye * toEye.y + 1e-4); fast = 0.0; }
                float3 x = normalize(cross(y, toEye));
                float longer = kind < 0.5 ? size + fast * 0.007 : kind < 1.5 ? size * (1.0 + min(fast * 0.13, 0.9)) : size;   // as a camera's shutter would draw it
                float3 ws = at + x * (v.x * size) + y * (v.y * longer);
                o.positionWS = ws; o.positionCS = TransformWorldToHClip(ws); o.uv = float4(v.xy, age, ComputeFogFactor(o.positionCS.z)); o.kind = float4(kind, chance, strength * smoothstep(0.15, 0.6, far), level);
                // One look for the whole drop: in a cave its water is as dark as the fall it came from
                o.sunny = 1.0;
            #if defined(_MAIN_LIGHT_SHADOWS) || defined(_MAIN_LIGHT_SHADOWS_CASCADE)
                [branch] if (kind < 2.5) o.sunny = lerp(MainLightRealtimeShadow(TransformWorldToShadowCoord(at)), 1.0, GetMainLightShadowFade(at));
            #endif
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float kind = i.kind.x, chance = i.kind.y, age = i.uv.z, r = length(i.uv.xy), a; float3 c; Light sun = GemsSun(); sun.color *= i.sunny;
                float eyeZ = LinearEyeDepth(SampleSceneDepth(GetNormalizedScreenSpaceUV(i.positionCS)), _ZBufferParams), here = -TransformWorldToView(i.positionWS).z;
                float3 V = normalize(_WorldSpaceCameraPos - i.positionWS), sky = GemsSkyLight(float3(0, 1, 0)); float ahead = pow(saturate(dot(-V, sun.direction)), 6.0);   // against the sun water in the air lights up
                if (kind < 0.5)
                {
                    a = smoothstep(1.0, 0.55, r) * 0.75; float spark = smoothstep(0.55, 0.0, length(i.uv.xy - float2(-0.25, 0.3)));
                    c = sky * 0.7 + sun.color * (0.42 + 0.7 * spark + 1.0 * ahead);
                }
                else if (kind < 1.5)
                {
                    // a torn sheet: threads along its flight, coming apart into beads
                    float2 q = i.uv.xy * float2(2.6, 1.3) + chance * float2(91.0, 47.0); float n = GemsNoise(q) * 0.42 + GemsNoise(q * 2.3 + 5.0) * 0.33 + GemsNoise(q * 5.1 + 9.0) * 0.25, bead = GemsNoise(i.uv.xy * 8.5 + chance * 77.0);
                    float body = (1.0 - r) * 0.9 + (n - 0.5) * 2.2, tear = lerp(0.10, 0.80, age); a = smoothstep(tear, tear + 0.55, body) * 0.78;
                    a = max(a, 0.8 * smoothstep(0.70, 0.84, bead - 0.16 * age + 0.10 * (1.0 - r))) * smoothstep(1.0, 0.65, r) * smoothstep(1.0, 0.85, age);   // it is back in the water before it is gone
                    c = 0.85 * (sky * 0.8 + sun.color * (0.62 + 0.35 * n + 0.6 * ahead));
                }
                else if (kind < 2.5)
                {
                    float s = saturate(1.0 - r); a = s * s * (3.0 - 2.0 * s) * 0.17 * smoothstep(0.0, 0.12, age) * (1.0 - age); a *= 0.5 + GemsNoise(i.uv.xy * 1.7 + chance * 60.0 + age);
                    c = 0.85 * (sky + sun.color * (0.55 + 0.8 * ahead));
                }
                else
                {
                    float rim = smoothstep(0.55, 0.92, r) * smoothstep(1.0, 0.95, r), spark = smoothstep(0.32, 0.05, length(i.uv.xy - float2(-0.3, 0.4)));
                    float far = length(_WorldSpaceCameraPos - i.positionWS); a = saturate(0.8 * rim + 0.2 * smoothstep(1.0, 0.95, r) + spark) * smoothstep(1.0, 0.85, age);
                    c = (sky * 0.8 + sun.color * (0.35 + 0.8 * spark)) * lerp(_GemsDeep * 4.0, 1.0, 0.45) * GemsThrough(max(_GemsDim.w - i.positionWS.y, 0.0) * 0.6); float3 T = GemsThrough(far); c = c * T; a *= saturate(dot(T, 0.6));
                }
                a *= i.kind.z * saturate((eyeZ - here) / (kind < 0.5 || kind > 2.5 ? 0.02 : kind < 1.5 ? 0.10 : 0.6));
                if (kind > 0.5 && kind < 2.5) a *= smoothstep(-0.02, kind < 1.5 ? 0.10 : 1.1, i.positionWS.y - i.kind.w) * smoothstep(0.1, 0.9, here);   // no hard edge where it stands in the water, nor in your face
                [branch] if (kind < 2.5 && dot(_GemsEye.xyz, _WorldSpaceCameraPos) < _GemsEye.w) { float3 T = GemsThrough(length(_WorldSpaceCameraPos - i.positionWS) * 1.5); c = c * T + _GemsDeep * (1.0 - T); a *= saturate(dot(T, 0.6)); }   // seen from under water
            #if defined(FOG_LINEAR) || defined(FOG_EXP) || defined(FOG_EXP2)
                c = MixFog(c, i.uv.w);
            #endif
                return half4(c * a, a);
            }
            ENDHLSL
        }
    }
}
