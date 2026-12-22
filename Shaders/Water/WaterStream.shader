// Flowing water: river ribbons and waterfall sheets (water Task 13; WaterRivers builds the meshes from a
// HydrologyAsset). uv.x runs across the ribbon (0..1), uv.y along the flow in metres. Per vertex: color.r the flow
// speed (m/s), color.g the whitewater coverage (0..1, from the bed's slope: ~full by 25 degrees), color.b the
// ribbon's width (m), color.a the edge / end fade.
//
// Whitewater (cascades, rapids): advected fBm turbulence (hashed noise, nothing tiles) at 1.6 m, standing waves
// fixed in space, their slopes bending the normal, white aerated foam covering the surface by the coverage and
// the turbulence. Calm water keeps the detail normal flow and thin foam streaks.
//
//   flow     the detail normal map advected along +uv.y with two phases half a period apart, cross-faded (Vlachos,
//            "Water Flow in Portal 2", 2010): the normals move with the water and never stretch, at any speed.
//   foam     streaks advected the same way, by the vertex foam: white water on rapids and falls.
//   colour   refraction (opaque texture) through absorption + turbidity in-scatter over the water's thickness
//            (scene depth), roughness-aware Fresnel to the reflection probe - the lake shader's terms, cheaper.
Shader "MarchingCubes/WaterStream"
{
    Properties
    {
        _Absorption ("Absorption per metre (RGB)", Vector) = (0.16, 0.07, 0.06, 0)
        _ScatterColor ("Scatter colour", Color) = (0.068, 0.195, 0.127, 1)
        _Turbidity ("Turbidity (rgb colour, w per metre)", Vector) = (0.1, 0.2, 0.14, 0.35)
        _NormalStrength ("Normal strength", Range(0, 2)) = 0.6
        _NormalTiling ("Normal tiling (m)", Range(0.5, 20)) = 3
        _FoamStrength ("Foam strength", Range(0, 2)) = 1
        _Roughness ("Perceptual roughness", Range(0.02, 0.6)) = 0.12
        _CaveDark ("Underground (no sky)", Range(0, 1)) = 0
        _LanternScatter ("Scatter lit by point lights", Vector) = (0.02, 0.06, 0.045, 0)
        _WaterDetailNormal ("Detail normal", 2D) = "bump" {}
        _FlowTex ("Flow field (per ribbon)", 2D) = "black" {}
        _HasFlow ("Has a flow field", Float) = 0
        _FlowAtlas ("Flow atlas (linear: R streaks, G foam lines, B riffles, A edge noise)", 2D) = "black" {}
        _UseFlowAtlas ("Use the flow atlas", Float) = 0
        _NearFade ("Small streams fade (x from m, y to m, z below width m; y = 0 off)", Vector) = (0, 0, 0, 0)
        _RibbonLength ("Ribbon length (m)", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-9" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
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
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "WaterCommon.hlsl"
            #include "WaterLight.hlsl"

            float4 _Absorption, _ScatterColor, _Turbidity;
            TEXTURE2D(_FlowTex);      // per ribbon (WaterRivers.BakeFlow): R across velocity (+-2), G along (-1..2), B foam source; u across, v = metres / _RibbonLength
            float _HasFlow;           // 0 (no field: the lip pieces): flow straight along at the vertex speed
            TEXTURE2D(_FlowAtlas); SAMPLER(sampler_FlowAtlas);   // Tools~/water/flow_atlas.py: 1 tile = 4 m across, 8 m along
            float _UseFlowAtlas;
            float4 _NearFade;   // caves: small ribbons fade out before the terrain's LOD0 edge (their gour rims are not resolved beyond)
            float4 FlowAtlas2(float2 a0, float2 a1, float w0)   // two advected phases, cross-faded
            {
                float4 s0 = SAMPLE_TEXTURE2D(_FlowAtlas, sampler_FlowAtlas, a0 / float2(4.0, 8.0));
                float4 s1 = SAMPLE_TEXTURE2D(_FlowAtlas, sampler_FlowAtlas, a1 / float2(4.0, 8.0) + float2(0.37, 0.53));
                return lerp(s1, s0, w0);
            }
            float _RibbonLength;

            float Fbm3(float2 p)
            {
                float a = 0.5, s = 0.0;
                [unroll] for (int k = 0; k < 3; k++) { s += a * WaterValueNoise(p); p = p * 2.07 + 13.7; a *= 0.5; }
                return s / 0.875;
            }
            float _NormalStrength, _NormalTiling, _FoamStrength, _Roughness;
            float _CaveDark;          // 1 underground: no sky (probe, ambient-lit foam); point lights (a lantern) light it instead
            float4 _LanternScatter;   // the scatter colour point lights light the water with
            TEXTURE2D(_WaterDetailNormal);

            struct Attributes { float3 positionOS : POSITION; float3 normalOS : NORMAL; float4 tangentOS : TANGENT; float2 uv : TEXCOORD0; float4 color : COLOR; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float3 tangentWS : TEXCOORD2;   // along the flow
                float2 uv : TEXCOORD3;
                float4 color : TEXCOORD4;
                float eyeDepth : TEXCOORD5;
                float fogFactor : TEXCOORD6;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionWS = TransformObjectToWorld(v.positionOS);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.tangentWS = TransformObjectToWorldDir(v.tangentOS.xyz);
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.uv = v.uv;
                o.color = v.color;
                o.eyeDepth = -TransformWorldToView(o.positionWS).z;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            // Two-phase advected sample (period 1 s of phase): weights (1 - |2 frac - 1|) cross-fade the phases.
            // vel: the flow here in m/s (x across, y along). Two phases of the detail normal advected along it, half a
            // period apart and cross-faded (Vlachos 2010), each texel's phase offset by noise so the cross-fade never
            // pulses in unison.
            float3 FlowNormal(float2 uvM, float2 vel, float tiling, out float foamTex)
            {
                float t = _Time.y * 0.5 + 0.6 * WaterValueNoise(uvM * 0.35);
                float p0 = frac(t), p1 = frac(t + 0.5);
                float w0 = 1.0 - abs(2.0 * p0 - 1.0), w1 = 1.0 - w0;
                float2 travel = vel * 2.0;   // metres moved over one phase (2 s)
                float2 uv0 = (uvM - travel * p0) / tiling;
                float2 uv1 = (uvM - travel * p1 + float2(0.37, 0.19)) / tiling;
                float3 n0 = SAMPLE_TEXTURE2D(_WaterDetailNormal, sampler_LinearRepeat, uv0).rgb * 2.0 - 1.0;
                float3 n1 = SAMPLE_TEXTURE2D(_WaterDetailNormal, sampler_LinearRepeat, uv1).rgb * 2.0 - 1.0;
                float2 slope = n0.xy / max(n0.z, 0.2) * w0 + n1.xy / max(n1.z, 0.2) * w1;
                // foam streaks: the normal map's slope magnitude, stretched along the flow
                float2 a0 = uvM - travel * p0, a1 = uvM - travel * p1;
                float2 fu0 = float2(a0.x * 2.3, a0.y * 0.6) / tiling;
                float2 fu1 = float2(a1.x * 2.3 + 0.5, a1.y * 0.6 + 0.3) / tiling;
                float f0 = length(SAMPLE_TEXTURE2D(_WaterDetailNormal, sampler_LinearRepeat, fu0).rg * 2.0 - 1.0);
                float f1 = length(SAMPLE_TEXTURE2D(_WaterDetailNormal, sampler_LinearRepeat, fu1).rg * 2.0 - 1.0);
                foamTex = f0 * w0 + f1 * w1;
                return float3(slope, 1.0);
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float3 nGeo = normalize(i.normalWS);
                float3 tFlow = normalize(i.tangentWS - nGeo * dot(i.tangentWS, nGeo));
                float3 bAcross = cross(nGeo, tFlow);
                float speed = i.color.r;
                float widthM = max(i.color.b, 1.0);
                float xm = (i.uv.x - 0.5) * widthM;               // metres across
                float2 uvM = float2(xm, i.uv.y);
                // the ribbon's flow field: slow banks, water split around rocks, eddies in their lee, foam sources
                float2 velRel = float2(0.0, 1.0);
                float foamSrc = 0.0;
                if (_HasFlow > 0.5)
                {
                    float4 fl = SAMPLE_TEXTURE2D(_FlowTex, sampler_LinearClamp, float2(i.uv.x, i.uv.y / max(_RibbonLength, 1.0)));
                    velRel = float2((fl.r - 0.5) * 4.0, fl.g * 3.0 - 1.0);
                    foamSrc = fl.b;
                }
                float2 vel = velRel * speed;
                float foamTex;
                float3 s = FlowNormal(uvM, vel, _NormalTiling, foamTex);
                float white = saturate(i.color.g);

                // whitewater (tuned against an offline render of a 35-degree cascade, see the report): turbulence
                // advected along the flow in two phases, its streaks stretched along it (1.8 m across, 5 m along)
                float tt = _Time.y * 0.5;
                float ph0 = frac(tt), ph1 = frac(tt + 0.5), wph = 1.0 - abs(2.0 * ph0 - 1.0);
                float2 travel = vel * 2.0;
                float2 c0 = uvM - travel * ph0, c1 = uvM - travel * ph1;
                float2 q0 = float2(c0.x / 1.8, c0.y / 5.0);
                float2 q1 = float2(c1.x / 1.8 + 3.7, c1.y / 5.0 + 1.9);
                float n0 = Fbm3(q0), n1 = Fbm3(q1);
                float turb = lerp(n1, n0, wph);
                float fine = 0.5, wake = 0.0, steps = 0.0, turbGx = 0.0, turbGy = 0.0;
                if (white > 0.01)
                {
                    const float e = 0.15;
                    turbGx = (Fbm3(q0 + float2(e, 0)) - n0) / (e * 1.8);
                    turbGy = (Fbm3(q0 + float2(0, e)) - n0) / (e * 5.0);
                    fine = Fbm3(float2(c0.x / 0.5, c0.y / 1.6) + 7.3);
                    wake = foamSrc;   // pillows, wake shear lines, convergence (the flow field's foam source)
                    // steps: standing white bands across the flow, fixed in space, broken up
                    steps = pow(saturate(sin(i.uv.y * 0.9 + turb * 5.0) * 0.5 + 0.5), 6.0)
                          * saturate((WaterValueNoise(float2(xm, i.uv.y) / 3.0) - 0.4) / 0.2);
                }
                float3 N = normalize(nGeo + (tFlow * s.y + bAcross * s.x) * _NormalStrength
                                     + (tFlow * (turbGy * 0.5 + steps * 0.6) + bAcross * turbGx * 0.5) * white);

                float3 toCam = _WorldSpaceCameraPos - i.positionWS;
                float viewDist = length(toCam);
                float3 V = toCam / max(viewDist, 1e-4);
                float2 suv = GetNormalizedScreenSpaceUV(i.positionCS);
                float sceneEye = LinearEyeDepth(SampleSceneDepth(suv), _ZBufferParams);
                float thick = max(sceneEye - i.eyeDepth, 0.0) * viewDist / max(i.eyeDepth, 1e-4);
                float2 ruv = suv + float2(dot(N, bAcross), dot(N, tFlow)) * 0.02 * saturate(thick);
                if (LinearEyeDepth(SampleSceneDepth(ruv), _ZBufferParams) < i.eyeDepth) ruv = suv;
                float3 refracted = SampleSceneColor(ruv);
                float3 T = WaterTransmittance(WaterExtinction(_Absorption.rgb, _Turbidity), thick);
                WaterSun(i.positionWS);
                float3 water = refracted * T + WaterInscatterColor(_ScatterColor.rgb, _Absorption.rgb, _Turbidity, nGeo) * (1.0 - T) * (1.0 - _CaveDark);
                float3 plSpec = 0.0, plIn = 0.0;
                WaterPointLights(i.positionWS, N, nGeo, V, suv, max(_Roughness, 0.05), plSpec, plIn);
                water += _LanternScatter.rgb * plIn * (1.0 - T);

                float3 R = reflect(-V, N);
                float rUp = dot(R, nGeo);
                if (rUp < 0.02) R = normalize(R + nGeo * (0.02 - rUp));
                float3 refl = GlossyEnvironmentReflection(R, i.positionWS, _Roughness, 1.0, suv) * (1.0 - _CaveDark);
                float NoV = saturate(dot(normalize(lerp(nGeo, N, 0.3)), V));
                float m = 1.0 - NoV;
                float F = 0.02 + 0.98 * m * m * m * m * m * (1.0 - _Roughness);   // Schlick, damped by roughness
                float3 col = lerp(water, refl, F) + plSpec;

                // the baked flow atlas, advected along the flow field like the normals: streaks (sheen), foam lines,
                // riffles over the shallows and rapids, and a slow field for an irregular bank line
                float4 fa = float4(0.5, 0.0, 0.0, 0.5);
                if (_UseFlowAtlas > 0.5)
                {
                    fa = FlowAtlas2(c0, c1, wph);
                    col *= 0.9 + 0.22 * fa.r;                          // moving sheen: no flat, segment-coloured surface
                    turb = lerp(turb, 0.55 * fa.r + 0.45 * fa.g + 0.25 * fa.b, 0.6);
                }

                // foam: rapids and falls (vertex foam) shaped by the advected streaks, lit like the surface
                // calm water: thin streaks; whitewater: aerated white over most of the surface, churning with the turbulence
                float streaks = _UseFlowAtlas > 0.5
                    ? saturate(fa.g * (0.6 + 0.8 * saturate(speed / 2.0)) - 0.35) * 0.55 + fa.b * saturate(white * 2.0) * 0.35
                    : saturate((foamTex - 0.55) * 2.5) * 0.35;
                // aerated white in patches and streaks along the flow, strongest in rock wakes and on steps, clear
                // dark water between them
                float whitewater = white * saturate(1.9 * (turb - 0.42) + 0.9 * wake + 0.7 * steps + 0.35 * (fine - 0.5));
                whitewater = pow(saturate(whitewater), 1.3);
                // calm water too gathers foam where the flow converges and in the rocks' wakes, broken by the turbulence
                float calmFoam = (1.0 - white) * saturate(foamSrc * (0.35 + 0.9 * turb) - 0.15) * 0.8;
                float foam = saturate(max(max(streaks * (1.0 - white), whitewater), calmFoam)) * _FoamStrength;
                float3 foamCol = 0.88 * (WaterInscatterLight(nGeo) * (1.0 - _CaveDark) + 0.5 * plIn) * (0.75 + 0.25 * fine);
                col = lerp(col, foamCol, saturate(foam));

                // the bank line: thin water over the rock reads as wet, dark rock (no bright rim, no outline)
                float thin = 1.0 - smoothstep(0.03, 0.25, thick * saturate(dot(V, nGeo)));
                col = lerp(col, refracted * 0.55, thin * (1.0 - saturate(foam)) * 0.8);
                col = MixFog(col, i.fogFactor);
                float shore = WaterShore(thick * saturate(dot(V, nGeo)) + foam, 0.15);
                // edges: soft and irregular (a slow noise field moves the bank line by +-0.5 m), never a straight side
                float edgeN = SAMPLE_TEXTURE2D(_FlowAtlas, sampler_FlowAtlas, float2(xm * 0.06, i.uv.y * 0.035)).a;
                float bankIn = _UseFlowAtlas > 0.5 ? (edgeN - 0.5) * 2.0 * min(0.5, 0.1 * widthM) : 0.0;   // +-10 % of the width, <= 0.5 m
                float edge = saturate((0.5 * widthM - abs(xm) - bankIn) / min(1.6, 0.3 * widthM));
                edge = edge * edge * (3.0 - 2.0 * edge);
                float wetBank = thin * 0.35;   // the wet line holds where the water thins out
                float nearFade = (_NearFade.y > 0.0 && widthM < _NearFade.z) ? 1.0 - smoothstep(_NearFade.x, _NearFade.y, viewDist) : 1.0;
                return half4(col, saturate(max(max(shore, foam), wetBank)) * i.color.a * lerp(edge, 1.0, 0.5 * foam) * nearFade);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
