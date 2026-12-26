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

        // Sunlight off the water. Worked out at half resolution, after the solid things and before the water, so it lands on all of them whatever their
        // shader. From each point it goes back down the mirrored sunray to where that left the water. Mirrored light bends 2 x the slope where light going
        // in bends 1/4 of it, so it gathers and blurs 8 times as soon: the deepest slice of the map, larger the further it has come. A mirror does not part
        // the colours, so it is white. Adds what is there (the copy of the solid things)
        // x this light / the light it already has: so the colour of the thing itself comes for free.
        Pass
        {
            Name "GemsBounce"
            Tags { "LightMode" = "GemsBounce" "RenderPipeline" = "UniversalPipeline" }   // drawn by hand only (GemsWaterSight.cs)
            Cull Off ZWrite Off ZTest Always Blend Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #define _SURFACE_TYPE_TRANSPARENT 1   // shadows of other places than the pixel's own: from the shadow map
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

            float4 _GemsHalfSize;      // the screen, and the half of it (pixels)

            float4 Vert(uint k : SV_VertexID) : SV_POSITION { return float4(k == 2 ? 3.0 : -1.0, k == 1 ? 3.0 : -1.0, UNITY_NEAR_CLIP_VALUE, 1); }
            float Facing(float3 N, float3 sun) { return saturate(dot(N, float3(sun.x, -sun.y, sun.z)) * 0.85 + 0.15); }

            // The pattern at `size` steps of 2.7 in scale.
            float Pattern(float2 uv, float size, float t)
            {
                float k = floor(size), f = size - k, s = pow(2.7, -k);
                float3 w = float3(0.3, 0.5, 0.2); float slice = 2.0, blur = 1.4 + 0.25 * min(t, 4.0); uv *= 1.6;
                return lerp(dot(SAMPLE_TEXTURE2D_ARRAY_LOD(_GemsCaustics, sampler_GemsCaustics, uv * s, slice, blur).rgb, w),
                            dot(SAMPLE_TEXTURE2D_ARRAY_LOD(_GemsCaustics, sampler_GemsCaustics, uv * s / 2.7 + 0.37, slice, blur).rgb, w), f);
            }

            float2 Frag(float4 positionCS : SV_POSITION) : SV_Target
            {
                int2 at0 = min(int2(positionCS.xy) * 2, int2(_GemsHalfSize.xy) - 1); float2 suv = (at0 + 0.5) / _GemsHalfSize.xy; float raw = LoadSceneDepth(at0);
                if (raw == UNITY_RAW_FAR_CLIP_VALUE) return 0; float z = LinearEyeDepth(raw, _ZBufferParams);   // the depth goes along: the full-size pass only takes light from its own surface
                float3 p = ComputeWorldSpacePosition(suv, raw, UNITY_MATRIX_I_VP);
                float2 inside = abs(GemsUv(p.xz) - 0.5); float near = 1.0 - smoothstep(60.0, 90.0, distance(p, _WorldSpaceCameraPos));
                near *= smoothstep(0.49, 0.45, max(inside.x, inside.y)); if (near <= 0.0) return float2(0, z);
                float3 sun = GetMainLight().direction, up = float3(-sun.x, sun.y, -sun.z);
                // up = towards where the light comes from, mirrored. Any of the four pixels that take their light from here will do
                float facing = 0.0; [unroll] for (int m = 0; m < 4; m++) facing = max(facing, Facing(LoadSceneNormals(min(at0 + int2(m & 1, m >> 1), int2(_GemsHalfSize.xy) - 1)), sun));
                if (facing <= 0.0 || sun.y < 0.05) return float2(0, z);

                // Back down the ray: the first water it meets, less for as much ground as is in the way. Ground close to the pixel does not count: at a wall the map's cells
                // stand out in front of the rock itself, and would cut their shape out of the light.
                float t = 0.0, was = 0.0, reach = GEMS_BOUNCE_UP / up.y, lit = 0.0, level = 0.0, over = 1.0, rock = 0.0;
                [loop] for (int i = 1; i <= 10; i++)
                {
                    float next = reach * pow(abs(i / 10.0), 1.6); float3 at = p - up * next;
                    float2 levels = GemsLevels(at.xz); float ground = _GemsGround.SampleLevel(gems_linear_clamp_sampler, GemsUv(at.xz), 0).r;
                    float l = GemsTop(at.xz, levels, ground), above = at.y - l;
                    rock = max(rock, (ground - at.y) * smoothstep(0.3, 1.1, next)); if (rock > 0.9) break;
                    if (above < 0.0 && l > ground)
                    {
                        t = lerp(was, next, over / max(over - above, 1e-3)); level = l; lit = 1.0; break;
                    }
                    was = next; over = max(above, 1e-3);
                }
                if (lit <= 0.0) return float2(0, z);
                float3 from = p - up * t; float2 q = from.xz;
                float bed = _GemsGround.SampleLevel(gems_linear_clamp_sampler, GemsUv(q), 0).r;
                lit = smoothstep(0.0, 0.12, level - bed) * smoothstep(0.02, 0.12, p.y - level) * (1.0 - smoothstep(0.55, 1.0, t / reach)) * exp(-0.22 * t) * smoothstep(0.9, 0.1, rock);
                if (lit <= 0.0) return float2(0, z);

                float open = GemsOpen(level), size = clamp(0.8 * log(max(0.55 * t, 1.0)), 0.0, 1.5);   // chosen by eye: a net that opens up with the distance
                float c = 0.0;
                [branch] if (open > 0.001) c = Pattern((q + 0.5 * t * (float2(GemsNoise(q * 0.21 + 0.3 * _GemsCausticLook.w), GemsNoise(q * 0.21 + 40.0)) - 0.5)) * _GemsCausticLook.x, size, t) * open;
                [branch] if (open < 0.999)
                {
                    float2 a, b; float mixing; GemsCarry(q, GemsFlow(q).xy, _GemsCausticLook.w, a, b, mixing);
                    c += lerp(Pattern(a * 3.0 * _GemsCausticLook.x, min(size + 0.6, 2.0), t), Pattern(b * 3.0 * _GemsCausticLook.x, min(size + 0.6, 2.0), t), mixing) * (1.0 - open);
                }
                c = max(c - 0.6, 0.0); c *= 0.8 + 1.6 * c; c /= 1.0 + 0.16 * c;   // the dim water between the lines gives little

                float sunny = 0.0;   // is that water in the sun? asked at five places: the waves smear the edge of a shadow
                [unroll] for (int j = 0; j < 5; j++)
                {
                    float2 s = q + 0.13 * t * sqrt(j + 0.5) * float2(cos(2.4 * j), sin(2.4 * j));
                    sunny += GetMainLight(TransformWorldToShadowCoord(float3(s.x, level + 0.05, s.y))).shadowAttenuation / 5.0;
                }
                return float2(sunny * c * lit * near, z);
            }
            ENDHLSL
        }

        // Laid on at full resolution, with each pixel's own normal and light.
        Pass
        {
            Name "GemsBounceLay"
            Tags { "LightMode" = "GemsBounceLay" "RenderPipeline" = "UniversalPipeline" }   // drawn by hand only (GemsWaterSight.cs)
            Cull Off ZWrite Off ZTest Always Blend One One ColorMask RGB
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #define _SURFACE_TYPE_TRANSPARENT 1   // shadows of other places than the pixel's own: from the shadow map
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

            float4 _GemsHalfSize;      // the screen, and the half of it (pixels)

            float4 Vert(uint k : SV_VertexID) : SV_POSITION { return float4(k == 2 ? 3.0 : -1.0, k == 1 ? 3.0 : -1.0, UNITY_NEAR_CLIP_VALUE, 1); }
            float Facing(float3 N, float3 sun) { return saturate(dot(N, float3(sun.x, -sun.y, sun.z)) * 0.85 + 0.15); }

            // The pattern at `size` steps of 2.7 in scale.
            float Pattern(float2 uv, float size, float t)
            {
                float k = floor(size), f = size - k, s = pow(2.7, -k);
                float3 w = float3(0.3, 0.5, 0.2); float slice = 2.0, blur = 1.4 + 0.25 * min(t, 4.0); uv *= 1.6;
                return lerp(dot(SAMPLE_TEXTURE2D_ARRAY_LOD(_GemsCaustics, sampler_GemsCaustics, uv * s, slice, blur).rgb, w),
                            dot(SAMPLE_TEXTURE2D_ARRAY_LOD(_GemsCaustics, sampler_GemsCaustics, uv * s / 2.7 + 0.37, slice, blur).rgb, w), f);
            }

            TEXTURE2D(_GemsHalf);
            float4 _GemsAround[6];   // the light from the sky and all round, towards +x -x +y -y +z -z: what is drawn by hand gets no SampleSH
            float3 Around(float3 N) { float3 q = N * N; return q.x * _GemsAround[N.x < 0.0 ? 1 : 0].rgb + q.y * _GemsAround[N.y < 0.0 ? 3 : 2].rgb + q.z * _GemsAround[N.z < 0.0 ? 5 : 4].rgb; }
            half4 Frag(float4 positionCS : SV_POSITION) : SV_Target
            {
                // the four half pixels round this one, by how near they are and whether they lie on the same surface
                int2 at = int2(positionCS.xy); float raw = LoadSceneDepth(at); if (raw == UNITY_RAW_FAR_CLIP_VALUE) return 0;
                float z = LinearEyeDepth(raw, _ZBufferParams), sum = 0.0, of = 1e-5, best = 1e9, light = 0.0; float2 h = at * 0.5; int2 a = int2(floor(h)); float2 f = h - a;
                [unroll] for (int k = 0; k < 4; k++)
                {
                    int2 o = int2(k & 1, k >> 1); float2 v = _GemsHalf.Load(int3(min(a + o, int2(_GemsHalfSize.zw) - 1), 0)).rg;
                    if (v.g <= 0.0) v.g = 1e6;   // sky
                    float off = abs(v.g - z) / z, w = (o.x ? f.x : 1.0 - f.x) * (o.y ? f.y : 1.0 - f.y) * saturate(1.0 - off * 25.0); sum += v.r * w; of += w;
                }
                if (of > 0.01) light = sum / of;
                else   // the edge of a thing: none of the four is on it. Look one further out; light from what lies behind it would draw a line round it
                {
                    [loop] for (int m = 0; m < 16; m++)
                    {
                        float2 v = _GemsHalf.Load(int3(clamp(a + int2(m & 3, m >> 2) - 1, 0, int2(_GemsHalfSize.zw) - 1), 0)).rg; float off = v.g <= 0.0 ? 1.0 : abs(v.g - z) / z;
                        if (off < best) { best = off; light = v.r; }
                    }
                    light *= saturate(2.0 - best * 25.0);
                }
                if (light <= 0.0) return 0;
                float2 suv = (at + 0.5) / _GemsHalfSize.xy; float3 p = ComputeWorldSpacePosition(suv, raw, UNITY_MATRIX_I_VP), N = LoadSceneNormals(at);
                Light here = GetMainLight(TransformWorldToShadowCoord(p));
                float3 bounce = here.color * (light * _GemsBounce * _GemsCausticLook.y * Facing(N, here.direction));
                float3 has = Around(N) + here.color * (here.shadowAttenuation * saturate(dot(N, here.direction)));
                return half4(SampleSceneColor(suv) * min(bounce / max(has, 0.02), 30.0), 0);
            }
            ENDHLSL
        }
    }
}
