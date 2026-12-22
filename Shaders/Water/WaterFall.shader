// Waterfalls (water Task 13; spike 2026-12-18 piece 3): built by WaterRivers along the fall line - a dark refracting
// CORE and a lit whitewater SHELL a little wider and in front. Both are dithered opaque (clip against an interleaved
// gradient that changes every frame; TAA resolves it), not stacked translucent sheets: no sorting, no overdraw stack,
// and the fall reads as water and foam instead of plastic ribbons (Season's waterfall: masked/opaque parts, foam
// hiding the body's edges). uv.x across (0..1), uv.y the metres fallen from the lip; uv1.x across in metres, uv1.y the
// layer (0 core, 1 shell); color.r a per-layer seed, color.g opacity, color.b the drop (m), color.a the lip speed (m/s).
//
// The pattern is hashed value noise (nothing tiles) laid out in TIME OF FLIGHT tau(s) = (sqrt(v0^2 + 2 g s) - v0) / g,
// so scrolling it at a constant rate makes it accelerate and stretch downwards like falling water; the core tears into
// strands as it falls; aeration grows with the fall; the shell's silhouette is pushed out by advected noise (ragged).
Shader "MarchingCubes/WaterFall"
{
    Properties
    {
        _Tint ("Core tint (linear)", Color) = (0.42, 0.55, 0.55, 1)
        _StreakScale ("Streaks across (per m)", Float) = 4.0
        _Speed ("Scroll speed (tau per s)", Float) = 1.0
        _Breakup ("Breakup at the foot (0..1)", Range(0, 1)) = 0.55
        _Refraction ("Refraction", Range(0, 0.1)) = 0.03
        _ShellRough ("Shell roughening (m)", Range(0, 1.5)) = 0.45
        _Atlas ("Fall atlas (linear: R strands, G clumps, B crests)", 2D) = "black" {}
        _UseAtlas ("Use the atlas", Float) = 0
        _CaveDark ("Underground (no sky)", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-8" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "UniversalForward" }
            Blend Off
            ZWrite On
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
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Random.hlsl"
            #include "WaterCommon.hlsl"
            #include "WaterLight.hlsl"

            float4 _Tint;
            float _StreakScale, _Speed, _Breakup, _Refraction, _ShellRough, _UseAtlas;
            TEXTURE2D(_Atlas); SAMPLER(sampler_Atlas);
            float _CaveDark;   // 1 underground: lit by point lights (a lantern), not the sky

            struct Attributes { float3 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; float2 uv1 : TEXCOORD1; float4 color : COLOR; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 uv : TEXCOORD2;     // xy uv, z across in metres, w the layer (0 core, 1 shell)
                float4 color : TEXCOORD3;
                float fogFactor : TEXCOORD4;
            };

            float Fbm(float2 p)
            {
                float a = 0.5, s = 0.0;
                [unroll] for (int i = 0; i < 4; i++) { s += a * WaterValueNoise(p); p = p * 2.03 + 17.1; a *= 0.5; }
                return s / 0.9375;
            }

            float Tau(float s, float v0) { return (sqrt(v0 * v0 + 19.62 * s) - v0) / 9.81; }

            Varyings Vert(Attributes v)
            {
                Varyings o;
                float3 pos = v.positionOS;
                float3 nrm = normalize(v.normalOS);
                if (v.uv1.y > 0.5)
                {
                    // the shell's ragged silhouette: pushed out (and a little across) by noise moving with the water
                    float drop = max(v.color.b, 0.5), v0 = max(v.color.a, 0.5);
                    float s = max(v.uv.y, 0.0), fall01 = saturate(s / drop);
                    float tau = Tau(s, v0) - _Time.y * _Speed;
                    float n = WaterValueNoise(float2(v.uv1.x * 0.9 + v.color.r * 61.0, tau * 3.0));
                    float amp = _ShellRough * (0.25 + 0.75 * fall01);
                    pos += nrm * (n - 0.35) * amp;
                }
                o.positionWS = TransformObjectToWorld(pos);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.uv = float4(v.uv, v.uv1.x, v.uv1.y);
                o.color = v.color;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float seed = i.color.r * 97.0;
                float drop = max(i.color.b, 0.5);
                float v0 = max(i.color.a, 0.5);
                float s = max(i.uv.y, 0.0);                    // metres fallen
                float fall01 = saturate(s / drop);
                float tau = Tau(s, v0);
                float t = _Time.y * _Speed;
                float xm = i.uv.z;                                // metres across
                bool shell = i.uv.w > 0.5;

                // streaks: long along the fall (tau), fine across; two speeds so they slide past each other
                float st1, st2;
                if (_UseAtlas > 0.5)
                {
                    // the baked streaks (Tools~/water/fall_atlas.py): crests 4 per m across, stretched in time of flight
                    st1 = SAMPLE_TEXTURE2D(_Atlas, sampler_Atlas, float2(xm * 0.25 + seed * 0.13, (tau - t) * 1.2)).b;
                    st2 = SAMPLE_TEXTURE2D(_Atlas, sampler_Atlas, float2(xm * 0.55 + seed * 0.29 + 0.5, (tau - t * 1.37) * 2.1 + 0.3)).b;
                }
                else
                {
                    st1 = Fbm(float2(xm * _StreakScale + seed, (tau - t) * 5.0));
                    st2 = Fbm(float2(xm * _StreakScale * 2.3 + seed * 1.7, (tau - t * 1.37) * 9.0 + 3.1));
                }
                float streak = saturate(st1 * 0.65 + st2 * 0.45);
                // feathered, noisy edges and lip
                float edgeN = Fbm(float2(i.uv.y * 0.7 - t * 2.0 + seed, seed * 3.0)) * 0.25;
                float edge = smoothstep(0.0, 0.12 + edgeN, i.uv.x) * smoothstep(1.0, 0.88 - edgeN, i.uv.x);
                float lip = smoothstep(0.0, 0.4 + 0.5 * WaterValueNoise(float2(xm * 1.7 + seed, t * 0.5)), s);

                float3 n = normalize(i.normalWS);
                float3 V = normalize(_WorldSpaceCameraPos - i.positionWS);
                if (dot(n, V) < 0.0) n = -n;
                float2 suv = GetNormalizedScreenSpaceUV(i.positionCS);
                Light ml = WaterSun(i.positionWS);
                float3 sky = (1.0 - _CaveDark);
                float3 diffuse = ml.color * (0.35 + 0.65 * saturate(dot(n, ml.direction))) * sky;
                float3 ambient = SampleSH(n) * sky;
                float3 plSpec = 0.0, plIn = 0.0;
                WaterPointLights(i.positionWS, n, n, V, suv, 0.5, plSpec, plIn);

                float coverage;
                float3 col;
                // clumps of water: blobs moving down with the fall (the curtain tearing into ragged packets)
                float clump = _UseAtlas > 0.5
                    ? SAMPLE_TEXTURE2D(_Atlas, sampler_Atlas, float2(xm * 0.18 + seed * 0.37, (tau - t) * 0.5 + 0.7)).g
                    : Fbm(float2(xm * 1.1 + seed * 2.3, (tau - t) * 2.2 + 7.0));
                // fraying edges: the edges eaten away by the clumps, more as it falls
                float fray = smoothstep(0.0, 0.2 + 0.25 * fall01, min(i.uv.x, 1.0 - i.uv.x) + (clump - 0.5) * (0.15 + 0.35 * fall01));
                if (!shell)
                {
                    // the core: glassy water in streaks - bright crests, dark gaps between strands (see-through
                    // where it tears), a wet glint from the lamps on the rippled strands
                    float thr = lerp(0.3, 0.3 + _Breakup, fall01 * fall01);
                    coverage = smoothstep(thr, thr + 0.1, streak) * fray * lip * i.color.g;
                    float3 across = normalize(cross(float3(0, 1, 0), n) + 1e-4);
                    float3 nb = normalize(n + across * (st1 - 0.5) * 1.2 + float3(0, 1, 0) * (st2 - 0.5) * 0.4);
                    float3 plSpecB = 0.0, plInB = 0.0;
                    WaterPointLights(i.positionWS, nb, n, V, suv, 0.18, plSpecB, plInB);
                    float crest = pow(saturate(streak), 3.0);
                    float3 behind = SampleSceneColor(suv + (streak - 0.5) * _Refraction * float2(0.3, 1.0));
                    float3 lit = diffuse + ambient + plIn;
                    col = behind * _Tint.rgb * (0.35 + 0.65 * streak) + lit * (0.06 + 0.55 * crest) + plSpecB * 1.5;
                }
                else
                {
                    // the shell: aerated white water in ragged clumps, brighter where it is densest
                    float aer = saturate(streak * (0.15 + 1.0 * fall01) + 0.2 * fall01);
                    float dens = aer * 0.55 + clump * 0.65 - 0.25;
                    coverage = smoothstep(0.35, 0.5, dens) * fray * lip * i.color.g;
                    float3 lit = diffuse * 0.85 + ambient + 0.6 * plIn;
                    col = lit * (0.55 + 0.75 * saturate(dens) + 0.3 * pow(saturate(st2), 2.0));
                }
                // dithered coverage (a new pattern every frame: TAA resolves it to soft edges)
                float dither = InterleavedGradientNoise(i.positionCS.xy, (int)fmod(_Time.y * 60.0, 64.0));
                clip(coverage - dither);
                col = MixFog(col, i.fogFactor);
                return half4(col, 1.0);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
