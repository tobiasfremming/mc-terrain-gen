// The foam's two maps. Pass 0: a tiling web of bubbles (R). Pass 1, every frame: how much foam (R) and how much of it is breaking right now (G).
// Foam is made where the surface bunches up (the crests about to break), where thin water runs up the shore, in rapids, round rocks and where a fall lands.
// Then it fades while the water carries it: a breaking crest pushes it along, the wind drives it, a current takes it down the stream and out to sea.
// It is kept at the rest positions, so the waves also carry it to and fro.
Shader "Hidden/MarchingCubes/GemsFoam"
{
    Properties { _MainTex ("Last frame", 2D) = "black" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        CGINCLUDE
        #pragma target 3.5
        #include "UnityCG.cginc"
        #include "GemsWaves.hlsl"
        #include "GemsStill.hlsl"
        v2f_img Vert(appdata_img v) { return vert_img(v); }
        ENDCG

        Pass
        {
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            // distance to the nearest wall between cells, on n x n cells that wrap
            float Web(float2 uv, float n, float seed)
            {
                float2 p = uv * n, c = floor(p); float a = 9.0, b = 9.0;
                [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++)
                {
                    float2 q = c + float2(x, y), w = q - n * floor(q / n);
                    float d = distance(p, q + float2(GemsHash(w + seed), GemsHash(w + seed + 57.3)));
                    if (d < a) { b = a; a = d; } else b = min(b, d);
                }
                return b - a;
            }
            float4 Frag(v2f_img i) : SV_Target
            {
                float2 uv = i.uv + 0.012 * float2(sin(6.2831853 * (3.0 * i.uv.y + i.uv.x)), sin(6.2831853 * (2.0 * i.uv.x - i.uv.y)));
                float v = 0.50 * (1.0 - smoothstep(0.0, 0.35, Web(uv, 7.0, 3.0))) + 0.38 * (1.0 - smoothstep(0.0, 0.35, Web(uv, 17.0, 11.0)))
                        + 0.27 * (1.0 - smoothstep(0.0, 0.45, Web(uv, 41.0, 29.0)));
                return saturate(v).xxxx;
            }
            ENDCG
        }

        Pass
        {
            CGPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            sampler2D _MainTex, _GemsGround;
            float4 _GemsDepths, _GemsWind, _GemsFoamRect;
            float4 _GemsFoamStep;     // x what stays after this frame at sea, y seconds of this frame, z bunching where crests start to foam, w 1 / its range
            float4 _GemsFoamMake;     // x crests, y shore, z speed of a breaking crest (m/s), w drift with the wind (m/s)
            float4 _GemsFoamAt;       // xy where a fall lands (world x, z), z its radius (0 = none)
            float _GemsWalls;         // how hard the sea beats on what stands in it
            float _GemsFoamStay;      // as _GemsFoamStep.x, inland
            float4 Frag(v2f_img i) : SV_Target
            {
                float2 p = _GemsFoamRect.xy + i.uv / _GemsFoamRect.z, ground = tex2D(_GemsGround, GemsUv(p)).rg, levels = GemsLevels(p);
                float upper = GemsUpper(p, levels, ground.x) ? 1.0 : 0.0, level = upper > 0.5 ? levels.y : levels.x;
                if (level - ground.x < -0.9) return 0.0;   // dry land, beyond the reach of the waves
                float open = GemsOpen(level); float4 current = GemsFlow(p);
                float dug = current.w; float calm = saturate((level - ground.x - dug - _GemsDepths.x) / max(_GemsDepths.y - _GemsDepths.x, 1e-4)) * open;
                float3 B = float3(1, 0, 0), T = float3(0, 0, 1), at = float3(p.x, 0, p.y);
                [branch] if (calm > 0.001) at = GemsDisplace(p, calm, 0.0, B, T);
                float bunch = 1.0 - (B.x * T.z - B.z * T.x);   // how much narrower the patch of water has become
                float2 ride = p - _GemsWind.xy * (_GemsWind.z * _GemsFoamMake.z);
                float rag = GemsNoise(ride * 0.8) * 0.5 + GemsNoise(ride * 2.7 + 19.0) * 0.5;   // torn from the start
                float fresh = _GemsFoamMake.x * saturate((bunch - _GemsFoamStep.z) * _GemsFoamStep.w) * calm * smoothstep(0.15, 0.7, rag);

                // the backwash round rocks and cliffs: white when a wave has just gone up them
                const float w = 0.7; float4 top = float4(tex2D(_GemsGround, GemsUv(p + float2(w, 0))).g, tex2D(_GemsGround, GemsUv(p - float2(w, 0))).g, tex2D(_GemsGround, GemsUv(p + float2(0, w))).g, tex2D(_GemsGround, GemsUv(p - float2(0, w))).g);
                float wall = dot(step(level + 0.45, top), 0.4) * calm * _GemsWalls;
                float2 under = tex2D(_GemsGround, GemsUv(at.xz)).rg;
                float depth = level + at.y - under.g, n = GemsNoise(p * 0.55) * 0.6 + GemsNoise(p * 1.9 + 7.0) * 0.4;
                float make = _GemsFoamMake.y * open * smoothstep(0.42, 0.04, depth) * smoothstep(-0.12, 0.0, depth) * smoothstep(0.2, 0.75, n + 0.35 * saturate(at.y * 4.0)) * (1.0 - 0.9 * smoothstep(0.02, 0.25, dug));   // no surf runs up the side of a hole
                make = max(make, saturate(wall) * smoothstep(0.02, 0.30, at.y) * smoothstep(0.30, 0.72, n + 0.25 * GemsNoise(p * 4.3)));
                [branch] if (open < 0.999)
                {
                    float speed = length(current.xy), churn = GemsNoise(p * 1.7 - current.xy * _GemsWind.z * 0.35);
                    float rapid = 0.75 * current.z * smoothstep(0.42, 0.85, churn);   // in patches, or the whole stream turns white
                    float rock = saturate((under.g - under.r) * 6.0) * smoothstep(0.16, 0.02, depth) * smoothstep(-0.25, -0.05, depth) * saturate(speed - 0.5);
                    make = max(make, max(rapid, rock) * smoothstep(0.0, 0.08, depth + 0.2 * rock) * (1.0 - open));
                }
                if (_GemsFoamAt.z > 0.0 && upper < 0.5)
                {
                    float l = length(p - _GemsFoamAt.xy);
                    make = max(make, smoothstep(1.3, 0.4, l / _GemsFoamAt.z + 0.7 * (GemsNoise(p * 2.3 + float2(0, 3.0 * _GemsWind.z)) - 0.5)));
                }
                make = max(make, 0.8 * GemsChurned(p) * smoothstep(0.25, 0.7, GemsNoise(p * 6.0) * 0.6 + GemsNoise(p * 2.1) * 0.4));   // what bodies beat up
                float2 last = p - _GemsFoamStep.y * (current.xy + _GemsWind.xy * (open * calm * _GemsFoamMake.w + 0.55 * _GemsFoamMake.z * fresh));
                float had = tex2D(_MainTex, (last - _GemsFoamRect.xy) * _GemsFoamRect.z).r;
                return float4(max(had * lerp(_GemsFoamStay, _GemsFoamStep.x, open), saturate(max(make, fresh))), fresh, 0, 0);
            }
            ENDCG
        }
    }
}
