// The picture of the second fluid over a near fire (Shaders/Fire/FireRise.hlsl): marched through its box, with finer curls than its cells from noise that the air carries. After FireSmoke.hlsl.
#ifndef MC_FIRE_RISE_LOOK_INCLUDED
#define MC_FIRE_RISE_LOOK_INCLUDED
Texture3D<float4> _RiseVel, _RiseRest0, _RiseRest1; Texture3D<float2> _RiseGas, _RiseLit; Texture3D<float> _RiseSeen;
SamplerState rise_linear_clamp_sampler;
float4 _RiseAt, _RiseX, _RiseY, _RiseZ, _RiseBox;       // corner and axes in the world; box: size, w the size of a gas cell (m)
float4 _RiseLook;       // x smoke's hiding 1/m, y how deep the noise bites, zw weights of the two carried places
float4 _RiseLate;       // x s since the last step
float4 _RiseColour, _RiseLamp, _RiseLampLight;      // what the smoke is of; the fire's lamp in the world, its light
#ifdef SMOKE_COUNT
static float riseSteps, riseReads;
#endif
float3 RiseTo(float3 v) { return float3(dot(v, _RiseX.xyz), dot(v, _RiseY.xyz), dot(v, _RiseZ.xyz)); }
float RiseHeaps(float3 at) { float4 a = _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, at * 0.33, 0.0); return a.x + 0.55 * (_SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, at * 0.89 + 0.12 * (a.yzw - 0.5), 0.0).x - 0.55); }
// o + v t in the world. Light before haze, and what is left of what is behind.
float4 RiseMarch(float3 o, float3 v, float end, float jitter, float pixel, out float where)
{
    float4 none = float4(0.0, 0.0, 0.0, 1.0); float3 e = RiseTo(o - _RiseAt.xyz), d = RiseTo(v); d = abs(d) < 1e-5 ? 1e-5 : d; float3 inv = 1.0 / d, t0 = -e * inv, t1 = (_RiseBox.xyz - e) * inv, lo = min(t0, t1), hi = max(t0, t1);
    float a = max(0.0, max(lo.x, max(lo.y, lo.z))), b = min(end, min(hi.x, min(hi.y, hi.z))), speed = length(v); where = b; if (b <= a) return none;
    float cell = _RiseBox.w, fine = max(1.7 * cell, 2.0 * pixel * a * speed) / speed, wide = 3.0 * cell / speed, t = a + jitter * fine, left = 1.0, seen = 0.0, sum = 0.0, phase = SmokePhase(dot(v, _SmokeSunTo.xyz) / speed); float3 light = 0.0, grain = 1.0 / _RiseBox.xyz;
    [loop] for (int i = 0; i < 110 && t < b && left > 0.02; i++)
    {
        float3 u = (e + d * t) * grain;
    #ifdef SMOKE_COUNT
        riseSteps++; riseReads++;
    #endif
        [branch] if (_RiseSeen.SampleLevel(rise_linear_clamp_sampler, u, 0.0) < 0.003) { t += max(wide, fine); continue; }
        // the fluid steps less often than the picture: the smoke has gone on since
        u -= RiseTo(_RiseVel.SampleLevel(rise_linear_clamp_sampler, u, 0.0).xyz) * _RiseLate.x * grain;
        float g = _RiseGas.SampleLevel(rise_linear_clamp_sampler, u, 0.0).x;
    #ifdef SMOKE_COUNT
        riseReads += 2;
    #endif
        [branch] if (g > 0.002)
        {
            float4 r0 = _RiseRest0.SampleLevel(rise_linear_clamp_sampler, u, 0.0), r1 = _RiseRest1.SampleLevel(rise_linear_clamp_sampler, u, 0.0);
            float heap = 0.0, ka = _RiseLook.z * (1.0 - r0.w), kb = _RiseLook.w * (1.0 - r1.w); [branch] if (ka > 0.12) heap = ka * (RiseHeaps(r0.xyz) - 0.55); [branch] if (kb > 0.12) heap += kb * (RiseHeaps(r1.xyz + 0.7) - 0.55);
    #ifdef SMOKE_COUNT
            riseReads += 7;
    #endif
            // the noise bites into the thin edges, and only ripples what is thick
            float thin = saturate(1.0 - 0.8 * g * _RiseLook.x), k = max(0.0, g * (1.0 + 1.6 * heap) + _RiseLook.y * heap * (0.35 + thin) * min(g, 0.08) * 6.0);
            // it thins out before the sides of its box, in billows: cut off there it had a straight edge
            k *= 1.0 - smoothstep(0.7, 0.98, 2.0 * length(u.xz - 0.5) + 0.4 * heap);
            [branch] if (k > 0.001)
            {
                float2 lit = _RiseLit.SampleLevel(rise_linear_clamp_sampler, u, 0.0); float fold = saturate(1.0 + 1.5 * heap), sun = lit.x * (0.55 + 0.45 * fold); sun = 0.8 * sun + 0.2 * sqrt(sqrt(sun));
                float3 to = _RiseLamp.xyz - (o + v * t); float dd = dot(to, to), near = saturate(1.0 - dd / 16.0);
                float3 E = _SmokeSun.rgb * (0.62 * phase * sun) + lerp(_SmokeGround.rgb, _SmokeSky.rgb, 0.2 + 0.6 * lit.y) * ((0.30 + 0.70 * lit.y) * (0.5 + 0.5 * fold)) + _RiseLampLight.rgb * (0.23 * near * near / (1.6 * dd + 2.2) * (0.4 + 0.6 * fold));
                float gone = 1.0 - exp(-k * _RiseLook.x * fine * speed); light += left * gone * _RiseColour.rgb * E; seen += left * gone * t; sum += left * gone; left *= 1.0 - gone;
            }
        }
        t += fine;
    }
    where = sum > 1e-5 ? seen / sum : 0.5 * (a + b); return float4(light, left);
}
#endif
