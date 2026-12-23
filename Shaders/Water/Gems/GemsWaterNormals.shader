// GPU Gems 1, chapter 1, section 1.2.4: the small waves summed into one tiling map each frame (equation 8b, 40 waves, 4 to 32 texels of 256 long).
// Out: RG the slopes along world x and z, BA their squares. The mips average both, so the water knows how much slope a pixel no longer resolves.
Shader "Hidden/MarchingCubes/GemsWaterNormals"
{
    Properties { _MainTex ("Last step", 2D) = "black" {} }
    SubShader
    {
        Pass
        {
            Cull Off ZWrite Off ZTest Always
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"

            #define GEMS_SMALL 40
            float4 _GemsSmall[GEMS_SMALL];   // xy whole cycles over the tile, z phase, w slope height k (2 pi A / L)
            float _GemsSharpness;

            v2f_img Vert(appdata_img v) { return vert_img(v); }

            float4 Frag(v2f_img i) : SV_Target
            {
                float2 slope = 0.0;
                [unroll] for (int n = 0; n < GEMS_SMALL; n++)
                {
                    float2 c = _GemsSmall[n].xy;
                    float s, co; sincos(6.28318531 * dot(c, i.uv) + _GemsSmall[n].z, s, co);
                    slope += c / max(length(c), 1e-4) * (_GemsSmall[n].w * pow(max(s * 0.5 + 0.5, 1e-5), _GemsSharpness - 1.0) * co);
                }
                return float4(slope, slope * slope);
            }
            ENDHLSL
        }
    
        // Pass 1: one step of the water that bodies stir up (R height, G its speed), a square of water round the camera. A wave equation; a body pushes the
        // water out of where it goes and lets it back where it was, so walking makes a bow wave, a hollow behind and rings that run off.
        Pass
        {
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "GemsWaves.hlsl"
            #include "GemsStill.hlsl"
            sampler2D _MainTex; Texture2D _GemsGround; float4 _GemsDepths;
            float4 _GemsStirStep;       // xy how far the square has moved (uv), z (speed x step / cell)^2, w seconds of this step
            float4 _GemsDrips[24]; float _GemsDripCount, _GemsWake, _GemsWalls;   // blows on the surface: xy where, z radius, w how deep
            float4 _GemsWas[16], _GemsIs[16];   // bodies before and after: xyz the lowest point, w radius
            float _GemsTall[16]; float _GemsBodies;
            v2f_img Vert(appdata_img v) { return vert_img(v); }
            float Pushed(float2 p, float4 body, float tall, float level)
            {
                float r = max(body.w * 2.2, 0.18), l = length(p - body.xz) / r; if (l >= 1.0) return 0.0;
                float top = body.y + tall, within = clamp(level - body.y, 0.0, tall) * exp(-3.0 * max(level - top, 0.0));
                l = 1.0 - l * l; return min(within, 0.45) * l * l;
            }
            // A dent with a rim round it that holds as much water as the dent lacks; l = distance / radius.
            float Dent(float l) { float q = l * l; return q > 9.0 ? 0.0 : (1.0 - q) * exp(-q); }
            float4 Frag(v2f_img i) : SV_Target
            {
                float2 uv = i.uv + _GemsStirStep.xy, p = _GemsStirRect.xy + i.uv / _GemsStirRect.z; float e = _GemsStirRect.w;
                float2 levels = GemsLevels(p), ground = _GemsGround.SampleLevel(gems_linear_clamp_sampler, GemsUv(p), 0).rg;
                float level = GemsTop(p, levels, ground.x), deep = level - ground.y;
                float3 all = tex2Dlod(_MainTex, float4(uv, 0, 0)).rgb; float2 s = all.rg; float churn = all.b;
                #define TOP(x, y) _GemsGround.SampleLevel(gems_linear_clamp_sampler, GemsUv(p + float2(x, y) * e / _GemsStirRect.z), 0).g
                #define AT(x, y) tex2Dlod(_MainTex, float4(uv + float2(x, y) * e, 0, 0)).rg
                float2 near = AT(1, 0) + AT(-1, 0) + AT(0, 1) + AT(0, -1), wide = AT(1, 1) + AT(-1, 1) + AT(1, -1) + AT(-1, -1), curve = (4.0 * near + wide - 20.0 * s) / 6.0;
                float dt = _GemsStirStep.w;
                // A wall takes no water: what the sea's waves would push into it piles up in front and runs back out. (On the wall's side the slope of both together is 0.)
                [branch] if (GemsOpen(level) > 0.0 && deep > 0.0)
                {
                    float metres = e / _GemsStirRect.z; float4 top = float4(TOP(1, 0), TOP(-1, 0), TOP(0, 1), TOP(0, -1)), solid = step(level + 0.12, top) * _GemsWalls;
                    [branch] if (dot(solid, 1.0) > 0.0)
                    {
                        float3 B, T; float calm = saturate((GemsWaveDepth(p, level, ground.x) - _GemsDepths.x) / max(_GemsDepths.y - _GemsDepths.x, 1e-4)); GemsDisplace(p, calm, 0.0, B, T);
                        float4 slope = float4(B.y, -B.y, T.y, -T.y);   // of the sea's waves, towards each side
                        curve.r += dot(solid, float4(s.r - AT(1, 0).r, s.r - AT(-1, 0).r, s.r - AT(0, 1).r, s.r - AT(0, -1).r) - clamp(slope, -1.0, 1.0) * metres * 2.2);
                        churn += dt * dot(solid, saturate(-slope * 3.0 - 0.15)) * 2.6 * calm + dt * 1.6 * smoothstep(0.35, 1.2, abs(s.g));
                    }
                }
                // Wind presses on the windward side of every small wave: those that run with it grow, the others die away, and when it drops they run on and out (after
                // Jeffreys). Only short waves: from the slope is taken what it is over a wider stretch. Tuned in a copy of this step: 6 mm high at 6 m/s, 2 cm at 12 m/s.
                float3 wind = GemsWindAt(p); float blows = length(wind.xy), hard = smoothstep(1.0, 11.0, blows) * wind.z * saturate(deep * 3.0);
                [branch] if (hard > 0.0)
                {
                    float metres = e / _GemsStirRect.z, wt = fmod(_WindGlobal.w, 512.0);
                    float2 lean = float2(AT(1, 0).r - AT(-1, 0).r, AT(0, 1).r - AT(0, -1).r) / (2.0 * metres), broad = float2(AT(7, 0).r - AT(-7, 0).r, AT(0, 7).r - AT(0, -7).r) / (14.0 * metres);
                    float grows = -dot(lean - broad, wind.xy / max(blows, 1e-3)) * saturate(1.0 - length(lean) / (0.3 * (0.35 + 0.65 * hard)));
                    s.g += dt * hard * _GemsWindy * (6.0 * grows + 1.5 * (GemsNoise(p * 2.5 + float2(wt * 3.1, -wt * 2.3)) - 0.5));
                }
                s.g += _GemsStirStep.z * saturate(deep * 3.0) * curve.r / dt; s.g = (s.g + 0.03 * curve.g) * exp(-0.40 * dt);
                s.r = (s.r + s.g * dt) * exp(-0.28 * dt);
                [loop] for (int k = 0; k < (int)_GemsBodies; k++)
                {
                    float4 is = _GemsIs[k]; float tall = _GemsTall[k]; if (length(p - is.xz) > max(is.w * 5.0, 1.0)) continue;
                    float a = Pushed(p, is, tall, level), b = Pushed(p, _GemsWas[k], tall, level); s.r += 0.32 * _GemsWake * (a - b);
                    // speed: the water piles up ahead by v^2 / 2g and is missing behind
                    float3 v = (is.xyz - _GemsWas[k].xyz) / dt; float fast = length(v.xz), reach = max(is.w * 2.2, 0.18); float2 way = v.xz / max(fast, 1e-3);
                    float shape = a / 0.45, ahead = clamp(dot(p - is.xz, way) / reach, -1.0, 1.0);
                    s.r += dt * _GemsWake * min(fast * fast * 0.16 + fast * 0.12, 4.0) * shape * ahead * 1.6;
                    churn += dt * shape * smoothstep(0.9, 4.5, fast) * (2.2 + 2.6 * ahead);
                    // going through the surface: a hollow, and a rim that runs off as a ring
                    float cut = step(is.y, level) * step(level, max(is.y, _GemsWas[k].y) + tall), gone = saturate(abs(v.y) * dt / max(tall, 0.1)) * cut, wide = max(is.w * 1.5, 0.2), dent = Dent(length(p - is.xz) / wide);
                    s.r -= sign(-v.y) * _GemsWake * gone * min(0.12 * abs(v.y), 1.0) * saturate(is.w / 0.25) * dent * 1.6;
                    churn += gone * smoothstep(1.0, 5.0, abs(v.y)) * 1.15 * saturate(1.5 - length(p - is.xz) / (wide * 1.6));
                }
                [loop] for (int j = 0; j < (int)_GemsDripCount; j++)
                {
                    float l = length(p - _GemsDrips[j].xy) / _GemsDrips[j].z; if (l > 3.0) continue;
                    s.r -= _GemsDrips[j].w * Dent(l); churn += saturate(1.3 - l) * saturate(_GemsDrips[j].w * 9.0);
                }
                // steep water breaks into foam, which spreads a little and dies away
                float lean = length(float2((AT(1, 0) - AT(-1, 0)).r, (AT(0, 1) - AT(0, -1)).r)) / (2.0 * e / _GemsStirRect.z);
                float round_ = 0.25 * (tex2Dlod(_MainTex, float4(uv + float2(e, 0), 0, 0)).b + tex2Dlod(_MainTex, float4(uv - float2(e, 0), 0, 0)).b + tex2Dlod(_MainTex, float4(uv + float2(0, e), 0, 0)).b + tex2Dlod(_MainTex, float4(uv - float2(0, e), 0, 0)).b);
                churn += dt * 5.0 * smoothstep(0.55, 1.3, lean); churn = (churn + (round_ - all.b) * 0.12) * exp(-0.75 * dt);
                float2 rim = abs(i.uv - 0.5), old = abs(uv - 0.5);
                float in_ = saturate(deep * 12.0) * smoothstep(0.5, 0.46, max(rim.x, rim.y)) * step(max(old.x, old.y), 0.5); s *= in_;
                return float4(clamp(s.r, -min(0.55, 0.8 * max(deep, 0.0)), 0.75), clamp(s.g, -5.0, 5.0), saturate(churn) * in_, 0);
            }
            ENDHLSL
        }

        Pass
        {
            // How much sun comes in through the surface: where the waves gather it, in a few bundles that wander and come and go. Drawn once a frame, read at every step of the shafts.
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment Frag
            #include "UnityCG.cginc"
            #include "GemsWaves.hlsl"
            float4 _GemsShaftRect; float _GemsShaftTime;
            float4 Frag(v2f_img i) : SV_Target
            {
                float2 q = _GemsShaftRect.xy + i.uv / _GemsShaftRect.z; float t = _GemsShaftTime;
                // two patterns that slide through each other: a bundle lights up where both let the sun in, wanders, thins out and is gone after a few seconds
                q += 0.7 * float2(GemsNoise(q * 0.5 + 0.31 * t), GemsNoise(q * 0.5 - 0.27 * t + 9.0));
                float a = GemsNoise(q * 0.36 + float2(0.27, 0.12) * t), b = GemsNoise(float2(q.x * 0.27 - q.y * 0.30, q.x * 0.30 + q.y * 0.27) + float2(-0.17, 0.24) * t + 17.0), fine = GemsNoise(q * 1.5 + float2(0.55, -0.42) * t + 41.0);
                float s = smoothstep(0.38, 0.68, a * b * (0.75 + 0.6 * fine)); return s * 3.4;
            }
            ENDHLSL
        }
}
}
