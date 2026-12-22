// Narrow waterfalls as many falling STRANDS (water, fall bodies redo 2026-12-18; the spike's industry section: falls
// are layered strands, clumps and spray, never one flat sheet). WaterRivers builds one mesh per fall: each strand a
// camera-facing trail along its own ballistic path (its own launch speed and sideways drift around the fall line),
// widening and breaking up as it falls; a few dark core strands give coherence near the lip and fade out by a quarter
// of the drop. The look is the baked atlas (Tools~/water/fall_atlas.py, Resources/Water/WaterFallAtlas): R one strand's
// streaks, G clumps, B fine crests - scrolled in TIME OF FLIGHT tau(s) = (sqrt(v0^2 + 2 g s) - v0) / g, so the pattern
// accelerates and stretches downwards like falling water. Lit like the foam: the sun and sky above ground only,
// point lights (a lantern) everywhere, saturating softly. Alpha blended, no depth write.
//
// Vertex: position = the strand's centre line, normal = the strand's direction there, uv0 = (side 0/1, metres fallen),
// uv1 = (strand seed 0..1, strand width m), color = (1 core / 0 strand, lip speed v0, drop m, opacity).
Shader "MarchingCubes/WaterFallStrands"
{
    Properties
    {
        _Atlas ("Fall atlas (linear)", 2D) = "black" {}
        _Speed ("Scroll speed (tau per s)", Float) = 1.0
        _CaveDark ("Underground (no sky)", Range(0, 1)) = 0
        _NearFade ("Fade with distance (x from m, y to m; y = 0 off)", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-8" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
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
            #include "WaterCommon.hlsl"
            #include "WaterLight.hlsl"

            TEXTURE2D(_Atlas); SAMPLER(sampler_Atlas);
            float _Speed, _CaveDark;
            float4 _NearFade;

            struct Attributes { float3 positionOS : POSITION; float3 normalOS : NORMAL; float2 uv : TEXCOORD0; float2 uv1 : TEXCOORD1; float4 color : COLOR; };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float4 uv : TEXCOORD1;      // x side, y metres fallen, z seed, w width
                float4 color : TEXCOORD2;
                float fogFactor : TEXCOORD3;
            };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                float3 c = TransformObjectToWorld(v.positionOS);
                float3 dir = normalize(TransformObjectToWorldDir(v.normalOS));
                float3 toCam = _WorldSpaceCameraPos - c;
                float3 side = cross(dir, toCam);
                side = dot(side, side) > 1e-8 ? normalize(side) : float3(1, 0, 0);
                o.positionWS = c + side * (v.uv.x - 0.5) * v.uv1.y;
                o.positionCS = TransformWorldToHClip(o.positionWS);
                o.uv = float4(v.uv, v.uv1);
                o.color = v.color;
                o.fogFactor = ComputeFogFactor(o.positionCS.z);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                float s = max(i.uv.y, 0.0);
                float v0 = max(i.color.g, 0.3), drop = max(i.color.b, 0.5);
                float f01 = saturate(s / drop);
                float tau = (sqrt(v0 * v0 + 19.62 * s) - v0) / 9.81;
                float t = _Time.y * _Speed;
                float seed = i.uv.z;
                bool core = i.color.r > 0.5;
                float vv = (tau - t) * 3.0 + seed * 7.3;
                float strand = SAMPLE_TEXTURE2D(_Atlas, sampler_Atlas, float2(i.uv.x * 0.5 + 0.25, vv)).r;
                float crest = SAMPLE_TEXTURE2D(_Atlas, sampler_Atlas, float2(i.uv.x * 0.3 + seed * 3.1, (tau - t * 1.3) * 2.4 + seed)).b;
                float clump = SAMPLE_TEXTURE2D(_Atlas, sampler_Atlas, float2(seed * 5.7 + i.uv.x * 0.35, (tau - t) * 1.3)).g;
                // breaks into clumps as it falls
                float breakup = lerp(1.0, smoothstep(0.3, 0.6, clump), 0.35 + 0.65 * smoothstep(0.05, 0.6, f01));
                float lip = smoothstep(0.0, 0.5, s);
                float foot = 1.0 - smoothstep(drop + 0.1, drop + 0.4, s);   // on to the landing (it ends under the surface)
                float a = strand * breakup * lip * foot * i.color.a;
                if (_NearFade.y > 0.0) a *= 1.0 - smoothstep(_NearFade.x, _NearFade.y, length(_WorldSpaceCameraPos - i.positionWS));
                if (core) a *= 0.7 * (1.0 - smoothstep(0.12, 0.28, f01));   // the coherent column, near the lip only
                if (a <= 0.003) discard;

                float3 V = normalize(_WorldSpaceCameraPos - i.positionWS);
                float2 suv = GetNormalizedScreenSpaceUV(i.positionCS);
                Light ml = WaterSun(i.positionWS);
                float sky = 1.0 - _CaveDark;
                float3 lit = (ml.color * 0.6 + SampleSH(float3(0, 1, 0))) * sky;
                float3 plSpec = 0.0, plIn = 0.0;
                WaterPointLights(i.positionWS, V, V, V, suv, 0.25, plSpec, plIn);
                float pl = max(plIn.r, max(plIn.g, plIn.b));
                lit += 0.9 * plIn / (1.0 + pl);
                float3 col;
                if (core) col = lit * (0.08 + 0.25 * crest);                              // dark glassy water
                else col = lit * (0.35 + 0.75 * crest * strand + 0.35 * f01);            // bright crests, aerating
                col += plSpec * crest * 0.5 / (1.0 + pl);                                   // a wet glint on the crests
                col = MixFog(col, i.fogFactor);
                return half4(col, saturate(a));
            }
            ENDHLSL
        }
    }
    FallBack Off
}
