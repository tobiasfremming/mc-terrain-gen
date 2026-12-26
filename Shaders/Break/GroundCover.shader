// The dirt that lies round a hole, the fresh ground in it, soot, and cracks in rock: painted onto whatever ground is on the screen inside a box (depth texture), so that it follows the
// terrain at every distance and the terrain's own shader stays as it is. Scripts/Break/GroundBreak.cs sets it up and fills the map; nothing is set from frame to frame.
Shader "MarchingCubes/Ground Cover"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-400" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Pass
        {
            Name "Forward"
            Tags { "LightMode" = "GroundLayer" }      // drawn by Scripts/Items/GroundLayer.cs before the sky and the flames, by queue: dirt, then ash. Not in the opaque range: depth priming forces ZTest Equal there
            Cull Back ZWrite Off ZTest GEqual     // the far sides of the box: U x V = -N, so it is drawn mirrored and they count as fronts. With Cull Front only the near sides stay, and then nothing of the cover is seen
            Blend SrcAlpha OneMinusSrcAlpha, Zero One

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "GroundLook.hlsl"

            Texture2D<float4> _GroundMap;       // height over the plane (m), dirt lying (m), depth under the old ground (m), burnt
            Texture2D<float2> _GroundCracks;    // rock only, Scripts/Break/GroundCracks.cs: how far inside a crack, how dark
            float4 _GroundFoot, _GroundU, _GroundV, _GroundN;       // foot: xyz, w half the map's width (m); U: w radius; V: w how far off the height may be (m); N: w born
            float4 _GroundDry, _GroundDamp, _GroundBurnt;           // linear; dry.w 1 rock, damp.w lumpiness, burnt.w seed
            float4 _GroundBox;                                      // lowest, highest, gravity, how far from the middle anything is painted
            float _GroundLayers;                                    // 0..1: how plainly the layers of the ground show in the wall
            float _GroundWashed;                                    // 0..1, for rain: paler, smoother (nobody sets it yet)

            struct V2F { float4 pos : SV_POSITION; };
            V2F Vert(float3 p : POSITION)
            {
                float3 q = float3(p.xy * 2.0 * _GroundBox.w, lerp(_GroundBox.x, _GroundBox.y, p.z + 0.5)); V2F o; o.pos = TransformWorldToHClip(_GroundFoot.xyz + _GroundU.xyz * q.x + _GroundV.xyz * q.y + _GroundN.xyz * q.z);
                #if UNITY_REVERSED_Z
                o.pos.z = max(o.pos.z, 1e-6 * o.pos.w);     // its far side may lie beyond the far plane
                #endif
                return o;
            }

            float Map(float2 uv) { return _GroundMap.SampleLevel(sampler_LinearClamp, uv, 0).x; }

            // Nothing here is worth a gloss: light on matte earth, no more
            half3 Lit(InputData inputData, half3 n, half open)
            {
                half3 sum = SampleSH(n) * open; Light l = GetMainLight(TransformWorldToShadowCoord(inputData.positionWS + 0.02 * _GroundN.xyz)); sum += l.color * (lerp(0.5, 1.0, open) * l.distanceAttenuation * l.shadowAttenuation * saturate(dot(n, l.direction)));
                #if USE_CLUSTER_LIGHT_LOOP
                uint many = GetAdditionalLightsCount(); [loop] for (uint k = 0; k < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); k++) { Light o = GetAdditionalLight(k, inputData.positionWS); sum += o.color * (o.distanceAttenuation * saturate(dot(n, o.direction))); }
                LIGHT_LOOP_BEGIN(many)
                    Light o = GetAdditionalLight(lightIndex, inputData.positionWS, half4(1, 1, 1, 1)); sum += o.color * (o.distanceAttenuation * o.shadowAttenuation * saturate(dot(n, o.direction)));
                LIGHT_LOOP_END
                #endif
                return sum;
            }

            half4 Frag(V2F i) : SV_Target
            {
                float2 suv = i.pos.xy / _ScaledScreenParams.xy; float3 ws = ComputeWorldSpacePosition(suv, SampleSceneDepth(suv), UNITY_MATRIX_I_VP), dx = ddx(ws), dy = ddy(ws), d = ws - _GroundFoot.xyz; float2 p = float2(dot(d, _GroundU.xyz), dot(d, _GroundV.xyz)); float s = dot(d, _GroundN.xyz);
                [branch] if (max(abs(p.x), abs(p.y)) > _GroundBox.w || s < _GroundBox.x || s > _GroundBox.y) return 0;       // most of the box is air or other ground: away before anything is worked out
                float R = _GroundU.w, wide = _GroundFoot.w, rock = _GroundDry.w, pixel = clamp(max(length(dx), length(dy)), 1e-4, 0.5), dist = distance(ws, _WorldSpaceCameraPos), slack = _GroundV.w * (1.0 + dist / 60.0); float2 uv = p / wide * 0.5 + 0.5, crack = 0; float4 m = _GroundMap.SampleLevel(sampler_LinearClamp, uv, 0);
                [branch] if (rock > 0.5) { crack = _GroundCracks.SampleLevel(sampler_LinearClamp, p / (6.8 * R) + 0.5, 0); crack.x = saturate((crack.x - 0.5) * 0.16 * R / pixel + 0.5) * crack.y; }
                float off = s - m.x, r = length(p), falls = sqrt(2.0 * max(r - R, 0.0) / _GroundBox.z), dirt = m.y * (r < 1.15 * R ? 1.0 : smoothstep(0.75 * falls, 1.15 * falls + 0.12, _Time.y - _GroundN.w));      // it lands: the further out, the later
                [branch] if (abs(off) > slack || max(max(dirt - 0.0008, m.w - 0.01), crack.x - 0.01) <= 0.0) return 0;

                const float t = 1.0 / 128.0; float2 slope = float2(Map(uv + float2(t, 0)) - Map(uv - float2(t, 0)), Map(uv + float2(0, t)) - Map(uv - float2(0, t))) / (4.0 * t * wide);
                // Not on what stands or lies there (a boulder, a leg, a trunk): the ground's mesh is hardly ever above the map's height, less than 0.04 m round a hole, a third of a cell in it. What is higher is no ground; the dirt fades
                // out up its foot. By height alone: which way a triangle faces changes from one to the next, and the dirt ended in steps.
                float inside = smoothstep(0.0, 0.05 + 0.10 * R, m.z), cell = max(_GroundV.w - 0.1 - 0.1 * R, 0.0) / 0.7, over = lerp((0.04 + 0.12 * cell + 0.02 * R) * sqrt(1.0 + dot(slope, slope)), 0.10 + 0.45 * cell, inside) * (1.0 + dist / 60.0);
                float gate = (1.0 - smoothstep(0.65 * slack, slack, -off)) * (1.0 - smoothstep(lerp(0.3, 0.6, inside) * over, over, off));
                [branch] if (gate < 0.004) return 0;

                float lumpy = _GroundDamp.w, thick = dirt / 0.03, broad = GroundNoise(p * 1.7 + _GroundBurnt.w), fine = 0.5; [branch] if (pixel < 0.03) fine = lerp(GroundNoise(p * 23.0), 0.5, saturate(pixel / 0.015 - 1.0));
                float3 crumbs = 0; [branch] if (pixel < 0.12 && thick > 0.3) crumbs = GroundCrumbs(p, pixel) * saturate(2.0 * thick - 0.6); float spread = lerp(0.65, saturate(crumbs.x / 0.036), lumpy);
                // thick dirt covers; thin dirt is a breath of dust, and in it one by one the grains and little clods it is made of, each with its shadow
                float clump = 0.6 * GroundNoise(float2(0.8 * p.x - 0.6 * p.y, 0.6 * p.x + 0.8 * p.y) * 6.3) + 0.4 * GroundNoise(float2(0.5 * p.x + 0.87 * p.y, 0.5 * p.y - 0.87 * p.x) * 15.0), full = smoothstep(0.36, 0.48 + 4.0 * pixel, thick + 0.8 * (clump - 0.5) + 0.35 * (broad - 0.5) + 0.12 * (fine - 0.5)), dust = 0.55 * saturate(2.0 * thick), hole = inside, deep = saturate(m.z / (0.5 * R)); float3 sun = float3(dot(_MainLightPosition.xyz, _GroundU.xyz), dot(_MainLightPosition.xyz, _GroundV.xyz), dot(_MainLightPosition.xyz, _GroundN.xyz)); float2 away = -sun.xy / max(sun.z, 0.45);
                float4 grain = 0; float mean = 0.0, many = saturate(1.3 * thick) * lerp(0.75, 0.3, full);
                [branch] if (rock < 0.5 || thick < 3.0) { GroundGrains(p, 0.030, many, away, pixel, grain, mean); GroundGrains(float2(0.8 * p.x - 0.6 * p.y, 0.6 * p.x + 0.8 * p.y), 0.075, 0.75 * many, away, pixel, grain, mean); GroundGrains(float2(0.6 * p.x + 0.8 * p.y, 0.6 * p.y - 0.8 * p.x), 0.13, 0.4 * many * lumpy, away, pixel, grain, mean); }

                float3 dry = _GroundDry.rgb, damp = _GroundDamp.rgb, thrown = lerp(damp, dry, saturate(0.35 + 0.5 * broad + 0.35 * spread - 0.3 * saturate(dirt / (0.12 * R)) + 0.6 * _GroundWashed)), open = lerp(dry, damp, saturate(0.35 + 0.5 * deep + 0.3 * broad - 0.25 * spread));
                float3 albedo = lerp(thrown, open, hole) * lerp(0.86, 1.12, fine) * lerp(0.84, 1.06, spread); // the wall of a big hole: dark topsoil, the earth under it in bands, then paler and stonier
                [branch] if (_GroundLayers > 0.0 && m.z > 0.02) { float z = m.z + 0.3 * (broad - 0.5) + 0.06 * (fine - 0.5), band = GroundNoise(float2(z * 2.6 + 3.0, 0.5)); float3 l = albedo * lerp(0.82, 1.16, band); l = lerp(l, l * 0.58, 1.0 - smoothstep(0.35, 0.55, z)); l = lerp(l, 0.75 * dry + float3(0.058, 0.051, 0.042), 0.6 * smoothstep(1.1, 1.45, z)); albedo = lerp(albedo, l, _GroundLayers * smoothstep(0.02, 0.15, m.z) * smoothstep(0.28, 0.65, length(slope) + 0.3 * (fine - 0.5) + 0.25 * (broad - 0.5))); }
                // the turf is torn off: a dark cut with roots under it, all round, where earth holds together
                float cut = m.z + 0.07 * (clump - 0.5) * saturate(m.z / 0.04); albedo *= 1.0 - 0.6 * smoothstep(0.45, 0.6, lumpy) * (1.0 - rock) * smoothstep(0.012, 0.025, cut) * (1.0 - smoothstep(0.05, 0.13, cut)); albedo *= lerp(1.0, 0.78, hole * deep);
                float burnt = saturate(1.2 * m.w - 0.7 * broad * (1.0 - 0.5 * m.w) - 0.25 * fine) * (1.0 - 0.6 * _GroundWashed); albedo = lerp(albedo, _GroundBurnt.rgb, 0.55 * burnt);
                float cover = max(max(full, hole), max(dust + mean * (1.0 - dust), 0.55 * burnt)), dark = 0.38 * saturate(grain.w) * (1.0 - grain.x);      // a shadow on bare ground is painted as well: black, half there
                albedo *= cover * (1.0 - dark); cover = 1.0 - (1.0 - cover) * (1.0 - dark); albedo /= max(cover, 1e-3); albedo = lerp(albedo, lerp(damp, dry, 0.8 + 0.4 * fine), grain.x); cover = max(cover, grain.x);
                albedo = lerp(albedo, 0.03, 0.92 * crack.x); cover = max(cover, crack.x);

                float2 lean = slope * saturate(4.0 * dirt / R + hole) + crumbs.yz * lerp(0.35, 1.0, lumpy) * 0.8; lean = lerp(lean, slope + grain.yz, grain.x); half3 n = normalize(_GroundN.xyz - _GroundU.xyz * lean.x - _GroundV.xyz * lean.y);
                InputData q = (InputData)0; q.positionWS = ws; q.normalizedScreenSpaceUV = suv; half3 c = albedo * Lit(q, n, lerp(1.0, 0.5, hole * deep) * lerp(0.85, 1.0, spread));
                float fog = ComputeFogFactor(TransformWorldToHClip(ws).z); return half4(MixFog(c, InitializeInputDataFog(float4(ws, 1.0), fog)), cover * gate);
            }
            ENDHLSL
        }
    }
    FallBack Off
}
