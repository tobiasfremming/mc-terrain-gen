// Under water. "Dim" and "Glow" are drawn over the solid things before the water's own surface: first the light the water takes, then the light it adds, with
// the sun's shafts and drifting specks. Pixels whose point on the near plane is above the surface are left alone, so half in and half out works.
// "Lens" is drawn last of all (GemsWaterLive.cs): the wavering under water, the water's edge across the lens, the bubbles of going in and the drops of coming out.
Shader "MarchingCubes/GemsUnder"
{
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent-20" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
        #include "GemsWaves.hlsl"
        #include "GemsStill.hlsl"
        #include "GemsUnder.hlsl"

        float4 VertScreen(float4 v : POSITION) : SV_POSITION { return float4(v.xy, UNITY_NEAR_CLIP_VALUE, 1); }

        // The stretch of this pixel's ray that lies in the water; 0 = none.
        float Path(float2 suv, out float3 from, out float3 dir, out bool covered)
        {
            float raw = SampleSceneDepth(suv);
        #if !UNITY_REVERSED_Z
            raw = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, raw);
        #endif
            from = ComputeWorldSpacePosition(suv, UNITY_NEAR_CLIP_VALUE, UNITY_MATRIX_I_VP);
            float3 ray = ComputeWorldSpacePosition(suv, raw, UNITY_MATRIX_I_VP) - from;
            float path = length(ray), below = _GemsEye.w + GemsStirred(from.xz).x - dot(_GemsEye.xyz, from); dir = ray / max(path, 1e-5); covered = false;
            if (below <= 0.0) return 0.0;
            // The leaning plane holds for the wave at the eye only; further out the water ends at its still level, and never for a ray that goes down.
            float rise = dot(_GemsEye.xyz, dir); if (rise <= 1e-4 || dir.y <= 1e-4) return path;
            float ends = max(below / rise, (_GemsDim.w - from.y) / dir.y); covered = path > ends * 1.5 + 1.0;   // the surface from below is drawn over this, with shafts of its own
            return min(path, ends + 0.5);
        }
        ENDHLSL

        Pass
        {
            Name "Dim"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend DstColor Zero, Zero One
            HLSLPROGRAM
            #pragma vertex VertScreen
            #pragma fragment Frag
            half4 Frag(float4 positionCS : SV_POSITION) : SV_Target
            {
                float3 from, dir; bool covered; float path = Path(GetNormalizedScreenSpaceUV(positionCS), from, dir, covered);
                return half4(GemsThrough(path), 1);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Glow"
            Tags { "LightMode" = "UniversalForward" }
            Blend One One, Zero One
            HLSLPROGRAM
            #pragma vertex VertScreen
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            float4 _GemsCausticLook;   // x 1 / metres per repeat, y strength, z share of the second sample, w seconds

            float Specks(float3 dir, float seconds)
            {
                float sum = 0.0;
                [unroll] for (int k = 0; k < 3; k++)
                {
                    float far = 0.7 * pow(1.8, k), size = 0.16 * (1.0 + k * 0.6);
                    float3 x = (_WorldSpaceCameraPos + dir * far + float3(0.05, 0.02, 0.03) * seconds * (1.0 + 0.4 * k)) / size, c = floor(x);
                    float h = GemsHash(c.xz + c.y * 17.0 + k * 5.0);
                    float3 at = c + 0.25 + 0.5 * float3(GemsHash(c.xy + 3.0), GemsHash(c.yz + 7.0), GemsHash(c.zx + 11.0));
                    sum += step(0.72, h) * smoothstep(0.03 + 0.03 * h, 0.0, length(cross(x - at, dir))) * smoothstep(0.5, 0.2, abs(dot(x - at, dir)));
                }
                return sum;
            }

            half4 Frag(float4 positionCS : SV_POSITION) : SV_Target
            {
                float2 suv = GetNormalizedScreenSpaceUV(positionCS); float3 from, dir; bool covered; float path = Path(suv, from, dir, covered);
                if (path <= 0.0) return 0;
                float3 glow = GemsDeepColour(from.y + dir.y * min(path, 6.0) * 0.5, dir) * (1.0 - GemsThrough(path));
                glow += GemsLamps(from, dir, path, InterleavedGradientNoise(positionCS.xy, 0), suv);
                Light sun = GemsSun(); [branch] if (!covered) glow += GemsShafts(from, dir, path, InterleavedGradientNoise(positionCS.xy, 0));
                glow += Specks(dir, _GemsCausticLook.w) * step(2.3, path) * 0.10 * (GemsSkyLight(float3(0, 1, 0)) + sun.color * 0.4) * GemsThrough(max(_GemsDim.w - from.y, 0.0));
                return half4(glow, 0);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Lens"
            Tags { "LightMode" = "GemsLens" }   // drawn by hand only
            HLSLPROGRAM
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"
            #pragma vertex Vert
            #pragma fragment Frag
            float4 _GemsLens;    // x drops left on the lens 1..0, y the eye is under water, z bubbles of going in 1..0, w seconds
            float4 _GemsLensMore;   // x the edge of the water may cross the lens, y half the near plane's height (m)

            // The water left on the glass, as a height: beads that stay and shrink, and drops that run down in fits and starts and leave a thinning trail.
            float Beads(float2 at, float cells, float left)
            {
                float2 g = at * cells, c = floor(g), f = g - c - 0.5; float h = GemsHash(c + 3.7 + cells); f -= 0.55 * (float2(GemsHash(c + 9.1), GemsHash(c + 21.3)) - 0.5);
                float r = 0.24 * h * smoothstep(1.0 - left, 1.25 - left, 0.25 + 0.8 * GemsHash(c + 33.0)); float d = length(f * float2(1.0, 0.85)); return r < 0.03 ? 0.0 : sqrt(saturate(1.0 - d * d / (r * r))) * r / cells * step(0.55, h);
            }
            float Runs(float2 at, float columns, float seconds, float left)
            {
                float2 g = float2(at.x * columns, at.y); float c = floor(g.x), h = GemsHash(float2(c, columns)), k = GemsHash(float2(c + 17.0, columns)); if (h > left * 1.15) return 0.0;
                float along = seconds * (0.16 + 0.34 * k) + h * 7.0, turn = along + 0.10 * sin(along * 6.2832 * 2.0 + k * 9.0) + 0.04 * sin(along * 6.2832 * 5.0), head = 1.15 - 1.5 * frac(turn);   // fits and starts
                float wander = 0.16 * sin(at.y * 9.0 + h * 40.0) + 0.07 * sin(at.y * 23.0 + k * 70.0), x = g.x - c - 0.5 - wander, y = at.y - head, wide = 0.16 + 0.10 * k;
                float d = length(float2(x, y * columns * (y > 0.0 ? 0.55 : 1.0))) / wide, drop = sqrt(saturate(1.0 - d * d)) * wide / columns;
                float past = saturate(1.0 - y / 0.55) * step(0.0, y), thin = wide * 0.62 * past, trail = sqrt(saturate(1.0 - x * x / max(thin * thin, 1e-5))) * 0.35 * thin / columns * (0.55 + 0.45 * sin(y * 90.0 + h * 9.0) * (1.0 - past));
                return max(drop, trail);
            }
            // Coming up, the water runs off the glass as a sheet from the top down.
            float Sheet(float2 at, float seconds, float left)
            {
                float gone = (1.0 - left) * 4.0, column = GemsNoise(float2(at.x * 4.0, 3.0)) * 0.6 + GemsNoise(float2(at.x * 13.0, 9.0)) * 0.4, edge = 1.25 - gone * (1.0 + 0.9 * column);
                float in_ = smoothstep(0.0, 0.10, edge - at.y) * saturate(1.6 - gone * 0.8); float2 q = float2(at.x * 7.0, at.y * 1.3 + seconds * 2.4);
                return in_ * (0.010 + 0.020 * GemsNoise(q) + 0.007 * GemsNoise(q * float2(3.0, 2.2)));
            }
            float Wet(float2 at, float seconds, float left) { return Beads(at, 11.0, left) + Beads(at + 0.37, 23.0, left) + max(Runs(at, 6.0, seconds, left), Runs(at + 0.21, 11.0, seconds * 1.2, left)) + Sheet(at, seconds, left); }

            half4 Frag(Varyings i) : SV_Target
            {
                float2 uv = i.texcoord, shape = float2(_ScreenParams.x / _ScreenParams.y, 1.0), at = uv * shape; float t = _GemsLens.w, half_ = max(_GemsLensMore.y, 1e-4);
                float3 near = ComputeWorldSpacePosition(uv, UNITY_NEAR_CLIP_VALUE, UNITY_MATRIX_I_VP);
                bool may = _GemsLensMore.x > 0.5; float below = may ? (_GemsEye.w + GemsStirred(near.xz).x - dot(_GemsEye.xyz, near)) / half_ : 9.0;   // in half heights of the screen
                below += 0.014 * sin(at.x * 7.0 + t * 2.1) + 0.009 * sin(at.x * 19.0 - t * 3.3) + 0.03 * (GemsNoise(float2(at.x * 5.0, t * 1.3)) - 0.5);
                float under = may ? smoothstep(-0.006, 0.006, below) : _GemsLens.y, plunge = _GemsLens.z * under;
                // the skin of the water on the glass: it climbs a little above the line and bends what is behind like a thick lens
                float lip = may ? saturate(1.0 - abs(below - 0.02) / 0.055) : 0.0; lip = lip * lip * (3.0 - 2.0 * lip); float side = below > 0.02 ? 1.0 : -1.0;
                float2 bend = under * (0.0022 + 0.012 * plunge) * float2(sin(at.y * 11.0 + t * 1.7) + 0.6 * sin(at.y * 23.0 - t * 2.3), sin(at.x * 9.0 - t * 1.4)); bend.y += 0.07 * lip * side;

                float left = _GemsLens.x * (1.0 - under), wet = 0.0; float2 lean = 0.0;
                [branch] if (left > 0.0)
                {
                    const float e = 0.0025; wet = Wet(at, t, left); lean = (float2(Wet(at + float2(e, 0), t, left), Wet(at + float2(0, e), t, left)) - wet) / e; bend -= clamp(lean, -1.6, 1.6) * 0.055;
                }
                float3 col = 0.0; float blur = 0.0013 * under + 0.012 * plunge + 0.004 * lip + 0.0035 * saturate(_GemsLens.x * 1.4 - 0.75) * (1.0 - under);
                float2 from = clamp(uv + bend, 0.002, 0.998);
                [branch] if (blur > 0.0002)
                {
                    [unroll] for (int k = 0; k < 8; k++)
                    {
                        float a = k * 2.39996 + 6.2832 * InterleavedGradientNoise(i.positionCS.xy, 0) * saturate(plunge * 2.0); float2 o = float2(cos(a), sin(a)) * blur * sqrt((k + 0.5) / 8.0) / shape;
                        col += SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, from + o, 0).rgb * 0.125;
                    }
                }
                else col = SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, from, 0).rgb;
                float3 light = GemsSkyLight(float3(0, 1, 0)) + GemsSun().color * 0.5;
                col *= 1.0 - 0.45 * lip * smoothstep(0.0, 0.03, below); col += light * 0.30 * smoothstep(0.022, 0.0, abs(below + 0.012)) * (may ? 1.0 : 0.0);   // dark below the line, a thread of light on it
                [branch] if (left > 0.0) { col *= 1.0 + clamp(lean.y, -1.2, 1.2) * 0.16; col += light * 0.22 * pow(saturate(dot(normalize(float3(-lean, 1.1)), normalize(float3(-0.45, 0.7, 0.62)))), 24.0) * saturate(wet * 90.0); }
                [branch] if (plunge > 0.0)
                {
                    // white water rushing past: a cloud of fine bubbles, torn open as it clears; the single bubbles are real ones (GemsSplash)
                    float2 q = at * 1.5 + float2(0.0, -t * 0.9); q += 0.55 * float2(GemsNoise(q * 1.3 + 7.0) - 0.5, GemsNoise(q * 1.3 + 31.0) - 0.5);   // folded over itself: no lattice shows
                    const float2x2 turn = float2x2(0.80, 0.60, -0.60, 0.80); float n = 0.0, w = 0.5; float2 z = q;
                    [unroll] for (int o = 0; o < 5; o++) { n += w * GemsNoise(z); z = mul(turn, z) * 2.07 + float2(3.1, -t * 0.7); w *= 0.5; }
                    float open = 1.0 - _GemsLens.z, tear = 0.10 + 0.95 * sqrt(open), cloud = smoothstep(tear, tear + 0.42, n);
                    float3 body = lerp(_GemsDeep * 3.0, float3(0.62, 0.72, 0.72), 0.45 + 0.35 * n) * light;
                    col = lerp(col, body, cloud * 0.72 * under);
                }
                return half4(col, 1);
            }
            ENDHLSL
        }
    }
}
