// Caustics after GPU Gems 1, chapter 2 (Juan Guardado, Daniel Sanchez-Crespo, "Rendering Water Caustics"), in texture space with mips (its second method).
// Kept from the chapter: the sun stands straight up, the normal comes from the waves' slopes, Snell's law bends the ray (index 1.33), and the ray is cut
// with a flat floor. Changed: the chapter follows ONE ray back from each point of the floor, which only gives soft spots. Here every ray of a fine grid goes
// down from the surface (the forward tracing it calls too slow for its time), and the light is how much the patch between the rays has shrunk.
// Each colour bends a little differently, so the edges of the lines split into colours: drawn once per colour (R, G, B) and per depth (three slices).
// Pass 1 is the light the surface throws UP, on whatever stands beside or over the water.
// Real water spreads them by about 1 in 100; _GemsSpread makes more of it, to be seen at all. Flat water gives white light, 1.
Shader "Hidden/MarchingCubes/GemsCaustics"
{
    Properties { _Mask ("Colour mask", Float) = 15 }
    SubShader
    {
        Pass
        {
            Name "Map"
            Tags { "LightMode" = "GemsMap" }   // drawn by hand only
            Cull Off ZWrite Off ZTest Always Blend One One ColorMask [_Mask]
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            sampler2D _GemsSlopes;
            float4 _GemsCaustic;   // x depth (m), y metres per repeat, z strength of the slopes, w mip of the slopes
            float _GemsSpread;     // how much further this colour is bent: 1 = as the middle one
            struct V { float4 positionCS : SV_POSITION; float2 from : TEXCOORD0; float2 to : TEXCOORD1; };
            V Vert(float4 v : POSITION)
            {
                V o; o.from = v.xy;
                float2 slope = tex2Dlod(_GemsSlopes, float4(v.xy, 0, _GemsCaustic.w)).xy * _GemsCaustic.z;
                float3 r = refract(float3(0, -1, 0), normalize(float3(-slope.x, 1, -slope.y)), 1.0 / 1.33);
                o.to = v.xy + r.xz / -r.y * _GemsSpread * _GemsCaustic.x / _GemsCaustic.y;
                float2 c = o.to * 2.0 - 1.0;
            #if UNITY_UV_STARTS_AT_TOP
                c.y = -c.y;
            #endif
                o.positionCS = float4(c, 0.5, 1);
                return o;
            }
            float4 Frag(V i) : SV_Target
            {
                float2 a = ddx(i.from), b = ddy(i.from), c = ddx(i.to), d = ddy(i.to);
                return min(abs(a.x * b.y - a.y * b.x) / max(abs(c.x * d.y - c.y * d.x), 1e-12), 12.0);
            }
            ENDHLSL
        }

        // Sunlight off the water. One triangle over the screen, after the solid things and before the water, so it lands on all of them whatever their
        // shader. From each point it goes back down the mirrored sunray to where that left the water. Mirrored light bends 2 x the slope where light going
        // in bends 1/4 of it, so it gathers and blurs 8 times as soon: the deepest slice of the map, larger the further it has come. A mirror does not part
        // the colours, so it is white. Adds what is there (the copy of the solid things)
        // x this light / the light it already has: so the colour of the thing itself comes for free.
        Pass
        {
            Name "Bounce"
            Tags { "LightMode" = "UniversalForward" "RenderPipeline" = "UniversalPipeline" }
            Cull Off ZWrite Off ZTest Always Blend One One ColorMask RGB
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareNormalsTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "GemsWaves.hlsl"
            #include "GemsStill.hlsl"
            TEXTURE2D_ARRAY(_GemsCaustics); SAMPLER(sampler_GemsCaustics);
            TEXTURE2D(_GemsGround);
            float4 _GemsCausticLook;   // x 1 / metres per repeat, y strength, z share of the second sample, w seconds
            float _GemsBounce;         // share of the sunlight thrown back
            #define GEMS_BOUNCE_UP 7.0 // m over the water it still reaches

            float4 Vert(float4 v : POSITION) : SV_POSITION { return float4(v.xy, UNITY_NEAR_CLIP_VALUE, 1); }

            // The pattern at `size` steps of 2.7 in scale.
            float Pattern(float2 uv, float size, float t)
            {
                float k = floor(size), f = size - k, s = pow(2.7, -k);
                float3 w = float3(0.3, 0.5, 0.2); float slice = 2.0, blur = 1.4 + 0.25 * min(t, 4.0); uv *= 1.6;
                return lerp(dot(SAMPLE_TEXTURE2D_ARRAY_LOD(_GemsCaustics, sampler_GemsCaustics, uv * s, slice, blur).rgb, w),
                            dot(SAMPLE_TEXTURE2D_ARRAY_LOD(_GemsCaustics, sampler_GemsCaustics, uv * s / 2.7 + 0.37, slice, blur).rgb, w), f);
            }

            half4 Frag(float4 positionCS : SV_POSITION) : SV_Target
            {
                float2 suv = GetNormalizedScreenSpaceUV(positionCS); float raw = SampleSceneDepth(suv);
                if (raw == UNITY_RAW_FAR_CLIP_VALUE) return 0;
                float3 p = ComputeWorldSpacePosition(suv, raw, UNITY_MATRIX_I_VP);
                float2 inside = abs(GemsUv(p.xz) - 0.5); float near = 1.0 - smoothstep(60.0, 90.0, distance(p, _WorldSpaceCameraPos));
                if (near <= 0.0 || max(inside.x, inside.y) > 0.49) return 0;
                float3 sun = GetMainLight().direction, up = float3(-sun.x, sun.y, -sun.z), N = SampleSceneNormals(suv);
                float facing = saturate(dot(N, -up) * 0.85 + 0.15);
                if (facing <= 0.0 || sun.y < 0.05) return 0;

                // Back down the ray: the first water it meets, unless the ground is in the way.
                float t = 0.0, was = 0.0, reach = GEMS_BOUNCE_UP / up.y, lit = 0.0, level = 0.0, over = 1.0;
                [loop] for (int i = 1; i <= 10; i++)
                {
                    float next = reach * pow(abs(i / 10.0), 1.6); float3 at = p - up * next;
                    float2 levels = GemsLevels(at.xz); float ground = _GemsGround.SampleLevel(gems_linear_clamp_sampler, GemsUv(at.xz), 0).r;
                    float l = GemsTop(at.xz, levels, ground), above = at.y - max(l, ground);
                    if (above < 0.0)
                    {
                        t = lerp(was, next, over / max(over - above, 1e-3)); level = l; lit = 1.0; break;
                    }
                    was = next; over = above;
                }
                if (lit <= 0.0) return 0;
                float3 from = p - up * t; float2 q = from.xz;
                float bed = _GemsGround.SampleLevel(gems_linear_clamp_sampler, GemsUv(q), 0).r;
                lit = smoothstep(0.0, 0.12, level - bed) * smoothstep(0.02, 0.12, p.y - level) * (1.0 - smoothstep(0.55, 1.0, t / reach)) * exp(-0.22 * t);
                if (lit <= 0.0) return 0;

                float open = GemsOpen(level), size = clamp(0.8 * log(max(0.55 * t, 1.0)), 0.0, 1.5);   // chosen by eye: a net that opens up with the distance
                float c = 0.0;
                [branch] if (open > 0.001) c = Pattern((q + 0.5 * t * (float2(GemsNoise(q * 0.21 + 0.3 * _GemsCausticLook.w), GemsNoise(q * 0.21 + 40.0)) - 0.5)) * _GemsCausticLook.x, size, t) * open;
                [branch] if (open < 0.999)
                {
                    float2 a, b; float mixing; GemsCarry(q, GemsFlow(q).xy, _GemsCausticLook.w, a, b, mixing);
                    c += lerp(Pattern(a * 3.0 * _GemsCausticLook.x, min(size + 0.6, 2.0), t), Pattern(b * 3.0 * _GemsCausticLook.x, min(size + 0.6, 2.0), t), mixing) * (1.0 - open);
                }
                c = max(c - 0.6, 0.0); c *= 0.8 + 1.6 * c; c /= 1.0 + 0.16 * c;   // the dim water between the lines gives little

                Light here = GetMainLight(TransformWorldToShadowCoord(p)); 
                float sunny = 0.0;   // is that water in the sun? asked at five places: the waves smear the edge of a shadow
                [unroll] for (int j = 0; j < 5; j++)
                {
                    float2 s = q + 0.13 * t * sqrt(j + 0.5) * float2(cos(2.4 * j), sin(2.4 * j));
                    sunny += GetMainLight(TransformWorldToShadowCoord(float3(s.x, level + 0.05, s.y))).shadowAttenuation / 5.0;
                }
                float3 bounce = here.color * (sunny * _GemsBounce * _GemsCausticLook.y * c * facing * lit * near);
                float3 has = SampleSH(N) + here.color * (here.shadowAttenuation * saturate(dot(N, sun)));
                return half4(SampleSceneColor(suv) * min(bounce / max(has, 0.02), 30.0), 0);
            }
            ENDHLSL
        }
    }
}
