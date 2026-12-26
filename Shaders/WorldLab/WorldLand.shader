// The land of WorldLab: rings of a grid round the camera (WorldTiles.compute made their heights), coloured by the world's own maps, lit, wet and snowed on as
// every ground here (Sky/SkyWet.hlsl: rain, puddles and the snow system's snow; Sky/SkyShadow.hlsl: the clouds' shadow).
Shader "MarchingCubes/World Land"
{
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" }

        HLSLINCLUDE
        #pragma target 4.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        Texture2DArray<float2> _Heights;
        Texture2DArray<float2> _Normals;
        float4 _Rings[12];      // map metres of vertex (0, 0), metres a cell, 1 = drawn
        float4 _WorldOrigin;    // map metres of the scene's origin; z what lies at y 0 (m above the sea)
        int _Ring, _FirstRing, _LastRing;
        #define CELLS 256

        struct Attributes { float4 positionOS : POSITION; };

        float RingHeight(int2 v, int ring) { return _Heights.Load(int4(1 + 2 * clamp(v, 0, CELLS), ring, 0)).x; }
        // 0 inside .. 1 at the ring's edge, where it has become the next ring
        float RingBlend(float2 v) { float2 d = abs(v / (0.5 * CELLS) - 1.0); return _Ring < _LastRing ? saturate((max(d.x, d.y) - 0.72) * 4.0) : 0.0; }

        // The place of a vertex; the same in every pass, to the bit
        float3 LandPosition(float2 v, out float blend, out float hole)
        {
            float4 r = _Rings[_Ring]; float2 m = r.xy + v * r.z; float h = RingHeight((int2)v, _Ring);
            blend = RingBlend(v); hole = 0.0;
            [branch] if (blend > 0.0)
            {
                float4 o = _Rings[_Ring + 1]; float2 c = (m - o.xy) / o.z, i = floor(c), f = c - i; int2 k = (int2)i;
                float far = lerp(lerp(RingHeight(k, _Ring + 1), RingHeight(k + int2(1, 0), _Ring + 1), f.x), lerp(RingHeight(k + int2(0, 1), _Ring + 1), RingHeight(k + 1, _Ring + 1), f.x), f.y);
                h = lerp(h, far, blend);
            }
            [branch] if (_Ring > _FirstRing)
            {
                float4 o = _Rings[_Ring - 1]; float2 a = o.xy, b = o.xy + CELLS * o.z;
                hole = all(m > a + 0.01) && all(m < b - 0.01) ? 1.0 : 0.0;
            }
            return float3(m.x - _WorldOrigin.x, h - _WorldOrigin.z, m.y - _WorldOrigin.y);
        }
        float2 LandSlope(float2 v, float blend)
        {
            float2 uv = (1.5 + 2.0 * v) / (2.0 * CELLS + 3.0); float2 s = _Normals.SampleLevel(sampler_LinearClamp, float3(uv, _Ring), 0);
            [branch] if (blend > 0.0)
            {
                float4 r = _Rings[_Ring], o = _Rings[_Ring + 1]; float2 c = (r.xy + v * r.z - o.xy) / o.z;
                s = lerp(s, _Normals.SampleLevel(sampler_LinearClamp, float3((1.5 + 2.0 * c) / (2.0 * CELLS + 3.0), _Ring + 1), 0), blend);
            }
            return s;
        }
        float3 LandNormal(float2 v, float blend) { float2 s = LandSlope(v, blend); return normalize(float3(-s.x, 1.0, -s.y)); }
        float4 Cut(float4 positionCS, float hole) { return hole > 0.0 ? asfloat(0x7FC00000u).xxxx : positionCS; }    // no triangle where a finer ring lies
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "../Sky/SkyShadow.hlsl"
            #include "../Sky/SkyWet.hlsl"
            Texture2D<float4> _WorldA;      // rain, temperature, volcanism, sand
            Texture2D<float4> _WorldB;      // water, canyon, dolomite, river flow
            float4 _WorldSize;              // cells x, z, metres a cell
            float _WorldIce;                // 1: ice that never melts where the climate is that cold

            struct Varyings { float4 positionCS : SV_POSITION; float3 positionWS : TEXCOORD0; float3 cell : TEXCOORD1; };

            Varyings Vert(Attributes a)
            {
                Varyings o; float blend, hole; precise float3 p = LandPosition(a.positionOS.xz, blend, hole);
                precise float4 cs = TransformWorldToHClip(p);
                o.positionWS = p; o.positionCS = Cut(cs, hole); o.cell = float3(a.positionOS.xz, blend);
                return o;
            }

            float Grain(float2 p) { return SkyWetNoise(float3(p.x, 3.7, p.y)); }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 p = i.positionWS; float3 n = LandNormal(i.cell.xy, i.cell.z);
                float2 m = p.xz + _WorldOrigin.xy, uv = m / (_WorldSize.xy * _WorldSize.z); float high = p.y + _WorldOrigin.z, away = distance(_WorldSpaceCameraPos, p);
                float4 a = _WorldA.SampleLevel(sampler_LinearClamp, uv, 0), b = _WorldB.SampleLevel(sampler_LinearClamp, uv, 0);
                float wide = Grain(p.xz * 0.004), mid = Grain(p.xz * 0.035), fine = lerp(Grain(p.xz * 0.9), 0.5, saturate(away * 0.004)), tiny = lerp(Grain(p.xz * 7.0), 0.5, saturate(away * 0.03));
                float rough = 0.5 * mid + 0.3 * fine + 0.2 * tiny - 0.5, steep = 1.0 - n.y;

                // soil and plants, by rain and warmth
                float rain = saturate(a.r + 0.10 * (wide - 0.5) + 0.10 * rough), warm = a.g;
                float3 dry = lerp(float3(0.42, 0.30, 0.17), float3(0.30, 0.25, 0.17), saturate(2.0 - 4.0 * warm)), meadow = float3(0.16, 0.19, 0.06), forest = float3(0.055, 0.095, 0.03), tundra = float3(0.17, 0.15, 0.095);
                float3 c = lerp(dry, meadow, smoothstep(0.18, 0.42, rain)); c = lerp(c, forest, smoothstep(0.42, 0.75, rain) * smoothstep(0.3, 0.5, warm)); c = lerp(c, tundra, smoothstep(0.42, 0.24, warm) * smoothstep(0.15, 0.3, rain));
                c *= 0.80 + 0.40 * (0.4 * wide + 0.6 * (rough + 0.5));
                // rock where it is steep, by what stands there
                float band = SkyWetNoise(float3(m.x * 0.0012, high * 0.055 + 0.8 * wide, m.y * 0.0012)), thin = SkyWetNoise(float3(m.x * 0.004, high * 0.33 + mid, m.y * 0.004)); thin = lerp(thin, 0.5, saturate(away * 0.0004));
                float3 rock = lerp(float3(0.17, 0.16, 0.15), float3(0.27, 0.25, 0.22), 0.6 * band + 0.4 * thin);
                rock = lerp(rock, lerp(float3(0.33, 0.13, 0.065), float3(0.52, 0.27, 0.14), band * 0.7 + thin * 0.3), smoothstep(0.2, 0.6, b.g));
                rock = lerp(rock, lerp(float3(0.36, 0.33, 0.29), float3(0.52, 0.48, 0.42), band * 0.5 + thin * 0.5), smoothstep(0.2, 0.6, b.b) * (1.0 - b.g));
                float lava = smoothstep(0.35, 0.75, a.b + 0.25 * rough) * smoothstep(20.0, 150.0, high); float3 basalt = lerp(float3(0.035, 0.032, 0.033), float3(0.10, 0.055, 0.045), smoothstep(0.4, 0.8, 0.5 * band + 0.5 * mid));
                rock = lerp(rock, basalt, lava);
                rock *= 0.72 + 0.56 * (rough + 0.5);
                float bare = smoothstep(0.10, 0.24, steep + 0.12 * rough); bare = max(bare, lava * 0.85); bare = max(bare, smoothstep(0.30, 0.16, warm) * 0.7);
                c = lerp(c, rock, bare);
                float sand = saturate(a.a * 1.3 + 0.5 * rough * a.a) * (1.0 - smoothstep(0.08, 0.25, steep)); sand = max(sand, smoothstep(5.0, 1.0, high + 3.0 * rough) * (1.0 - smoothstep(0.05, 0.2, steep)) * (1.0 - b.r));
                c = lerp(c, float3(0.60, 0.49, 0.32) * (0.85 + 0.3 * (rough + 0.5)), sand);

                // a finer surface near by
                float near = saturate(1.0 - away / 220.0);
                float3 bump = n;
                [branch] if (near > 0.0)
                {
                    float e = 0.12, h0 = Grain(p.xz * 2.3), hx = Grain((p.xz + float2(e, 0.0)) * 2.3), hz = Grain((p.xz + float2(0.0, e)) * 2.3);
                    bump = normalize(n - float3(hx - h0, 0.0, hz - h0) * (near * lerp(0.35, 0.9, bare)));
                }

                // rivers and lakes lie still and shine; real water comes later
                float water = smoothstep(0.35, 0.65, b.r + 0.12 * rough); half3 albedo = (half3)lerp(c, float3(0.022, 0.050, 0.055), water);
                bump = normalize(lerp(bump, float3(0.03 * (fine - 0.5), 1.0, 0.03 * (tiny - 0.5)), water));

                SkyWet rain01 = SkyWetness(p, n, 1.0); SkyWetPuddles(rain01, p, n);
                float ice = _WorldIce * smoothstep(0.13, 0.05, warm + 0.03 * (mid - 0.5)) * smoothstep(0.62, 0.82, n.y);
                rain01.snow = max(rain01.snow, ice); rain01.puddle *= 1.0 - max(water, ice);
                [flatten] if (_SnowHere.w > 0.0 && warm < 0.16) rain01.lit = max(rain01.lit, ice);
                rain01.snow *= 1.0 - water * (1.0 - smoothstep(0.30, 0.22, warm));     // open water carries none, a frozen lake does
                SkyWetAlbedo(rain01, 0.8, albedo);

                float4 shadowCoord = TransformWorldToShadowCoord(p);
            #if defined(_MAIN_LIGHT_SHADOWS_SCREEN)
                Light sun = GetMainLight(shadowCoord);
            #else
                Light sun = GetMainLight();
                [branch] if (!(BEYOND_SHADOW_FAR(shadowCoord))) sun.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
            #endif
                sun.color *= SkySunShadow(p);
                half3 light = sun.color * sun.shadowAttenuation;
                float hollow = saturate(0.82 + 0.18 * n.y);
                half3 color = albedo * (light * saturate(dot((half3)bump, sun.direction)) + SampleSH((half3)bump) * hollow);
                SkySnowLight(rain01, color, p, bump, n, sun.direction, light, hollow);
                SkyWetFilm(rain01, color, p, bump, n, sun.direction, light, hollow, 0.02);
                [branch] if (water > 0.0)
                {
                    float3 v = normalize(_WorldSpaceCameraPos - p), r = reflect(-v, bump), hv = normalize(v + sun.direction); r.y = abs(r.y);
                    float f = 0.02 + 0.98 * pow(1.0 - saturate(dot(bump, v)), 5.0), nh = saturate(dot(bump, hv)), a2 = 0.0016 + 0.004 * saturate(away * 0.0005), d = nh * nh * (a2 - 1.0) + 1.0;
                    half3 shine = (half3)(SkyWetSky(r) * f + light * min(a2 / (d * d) * 0.02, 4.0) * saturate(sun.direction.y * 8.0));
                    color = lerp(color, color * (1.0 - f) + shine, water * (1.0 - rain01.snow));
                }
                return half4(color, 1.0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            float3 _LightDirection;
            float4 Vert(Attributes a) : SV_POSITION
            {
                float blend, hole; float3 p = LandPosition(a.positionOS.xz, blend, hole); float4 cs = TransformWorldToHClip(ApplyShadowBias(p, LandNormal(a.positionOS.xz, blend), _LightDirection));
            #if UNITY_REVERSED_Z
                cs.z = min(cs.z, UNITY_NEAR_CLIP_VALUE);
            #else
                cs.z = max(cs.z, UNITY_NEAR_CLIP_VALUE);
            #endif
                return Cut(cs, hole);
            }
            half4 Frag() : SV_Target { return 0; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            float4 Vert(Attributes a) : SV_POSITION { float blend, hole; precise float3 p = LandPosition(a.positionOS.xz, blend, hole); precise float4 cs = TransformWorldToHClip(p); return Cut(cs, hole); }
            half Frag(float4 p : SV_POSITION) : SV_Target { return p.z; }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "../DepthNormalsOut.hlsl"
            struct Varyings { float4 positionCS : SV_POSITION; float3 cell : TEXCOORD0; };
            Varyings Vert(Attributes a) { Varyings o; float blend, hole; precise float3 p = LandPosition(a.positionOS.xz, blend, hole); precise float4 cs = TransformWorldToHClip(p); o.positionCS = Cut(cs, hole); o.cell = float3(a.positionOS.xz, blend); return o; }
            half4 Frag(Varyings i) : SV_Target { return MC_DepthNormalsOut(LandNormal(i.cell.xy, i.cell.z)); }
            ENDHLSL
        }
    }
    FallBack Off
}
