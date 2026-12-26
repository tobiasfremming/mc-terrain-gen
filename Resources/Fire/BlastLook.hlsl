// The picture of an explosion's fluid (Blast.compute): marched through its box, in its own units. After FireSmoke.hlsl.
#ifndef MC_BLAST_LOOK_INCLUDED
#define MC_BLAST_LOOK_INCLUDED
Texture3D<float4> _BVel, _BRest0, _BRest1, _BGas, _BLit, _BLamp; Texture3D<float> _BSeen;
SamplerState blast_linear_clamp_sampler;
float4 _BWorld;         // the charge in the world, w m in one unit
float4 _BCorner;        // of the box, in units; w a gas cell
float4 _BSize;          // units; w units of time since the last step
float4 _BLook;          // x hiding in 1 / unit, y how far aside the noise looks, in units, zw weights of the two carried places
float4 _BSoot, _BDust;  // colours; soot w: how bright the fire is shown; dust w: 1 when the eye is in the fire
float4 _BAxisLook[3];   // the box's own x, y, z in the world
float4 _BEnd;           // a steady fire's smoke: x, y the part of the box's length over which it goes over into the far smoke (0: a blast); z as _BGrain.x in Blast.compute, w how much its flames hide
float3 BlastToBox(float3 v) { return float3(dot(v, _BAxisLook[0].xyz), dot(v, _BAxisLook[1].xyz), dot(v, _BAxisLook[2].xyz)); }
float3 BlastToAir(float3 v) { return v.x * _BAxisLook[0].xyz + v.y * _BAxisLook[1].xyz + v.z * _BAxisLook[2].xyz; }
float _BLampOn;         // 1: lamps near by shine on it (_BLamp)
float4 _BlastFlash, _BlastFlashTo;      // light of a stroke of lightning, w 1 when its shadow is in _BLit.w | xyz to it
#ifdef SMOKE_COUNT
static float blastSteps, blastReads;
#endif
// White-yellow, orange, dark red, nothing. h: heat 0..1
float3 BlastGlow(float h) { float k = saturate((h - 0.16) / 0.84); return k * k * (0.35 + 9.0 * k * k) * float3(1.0, 0.10 + 0.62 * k, 0.004 + 0.36 * k * k * k); }
// Flames of wood: orange, yellow where they are hottest.
float3 BlastFlame(float h) { float k = saturate((h - 0.16) / 0.84); return (0.35 * k * k + 5.0 * k * k * k * k) * float3(1.0, 0.08 + 0.56 * k, 0.003 + 0.24 * k * k * k); }
float4 BlastMarch(float3 o, float3 v, float end, float jitter, float pixel, out float where)
{
    float3 e = BlastToBox((o - _BWorld.xyz) / _BWorld.w - _BCorner.xyz), d = BlastToBox(v) / _BWorld.w; d = abs(d) < 1e-6 ? 1e-6 : d; float3 inv = 1.0 / d, t0 = -e * inv, t1 = (_BSize.xyz - e) * inv, lo = min(t0, t1), hi = max(t0, t1);
    float a = max(0.0, max(lo.x, max(lo.y, lo.z))), b = min(end, min(hi.x, min(hi.y, hi.z))), speed = length(d); where = b; if (b <= a) return float4(0.0, 0.0, 0.0, 1.0);
    float cell = _BCorner.w, fine = max(1.5 * cell, 2.0 * pixel * a * speed) / speed, wide = 3.0 * cell / speed, t = a + jitter * fine, last = t - jitter * fine, step_ = fine, left = 1.0, seen = 0.0, sum = 0.0, kWas = 0.0, phase = SmokePhase(dot(v, _SmokeSunTo.xyz) / length(v)); float3 light = 0.0, glowWas = 0.0, grain = 1.0 / _BSize.xyz; int back = 0;
    // from inside the fire: tongues and folds a little way off, one value a ray (along the ray they would even out), for the carried noise is drawn out flat in there
    float inside = 1.0; [branch] if (_BDust.w > 0.0) { float3 at = (e + BlastToBox(_BCorner.xyz) + d * (0.6 / speed)) * 0.62; at.y -= 0.8 * _SmokeStep.w; float3 w = _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, at * 0.6, 0.0).yzw - 0.5; float tongue = _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, at + 0.6 * w, 0.0).x * 0.7 + _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, at * 2.7 + 1.1 * w + 0.3, 0.0).x * 0.3; inside = lerp(1.0, lerp(0.68, 1.06, smoothstep(0.64, 0.95, tongue)), _BDust.w); }
    [loop] for (int i = 0; i < 130 && t < b && left > 0.02; i++)
    {
        float3 u = (e + d * t) * grain;
    #ifdef SMOKE_COUNT
        blastSteps++; blastReads++;
    #endif
        [branch] if (_BSeen.SampleLevel(blast_linear_clamp_sampler, u, 0.0) < 0.004) { last = t; t += max(wide, fine); step_ = fine; kWas = 0.0; glowWas = 0.0; continue; }
        float3 in_ = u; u -= BlastToBox(_BVel.SampleLevel(blast_linear_clamp_sampler, u, 0.0).xyz) * _BSize.w * grain; float4 r0 = _BRest0.SampleLevel(blast_linear_clamp_sampler, u, 0.0), r1 = _BRest1.SampleLevel(blast_linear_clamp_sampler, u, 0.0); float ka = _BLook.z * (1.0 - r0.w), kb = _BLook.w * (1.0 - r1.w);
        // finer whirls than the cells: the cloud is looked up a little aside, so its skin itself is knobbly
        float4 n0 = 0.0, n1 = 0.0; [branch] if (ka > 0.12) n0 = _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, r0.xyz * (0.55 * _BEnd.z), 0.0) - float4(0.55, 0.5, 0.5, 0.5); [branch] if (kb > 0.12) n1 = _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, r1.xyz * (0.55 * _BEnd.z) + 0.4, 0.0) - float4(0.55, 0.5, 0.5, 0.5);
        float4 aside = ka * n0 + kb * n1; float4 g = _BGas.SampleLevel(blast_linear_clamp_sampler, u + aside.yzw * (_BLook.y / _BEnd.z * grain), 0.0); float all = g.y + g.z;
    #ifdef SMOKE_COUNT
        blastReads += 6;
    #endif
        float go = min(t - last, fine), next = fine, k = 0.0; float3 glow = 0.0;
        [branch] if (all + g.x > 0.006)
        {
            float fine_ = 0.0; [branch] if (ka > 0.12) fine_ = ka * (_SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, r0.xyz * (1.45 * _BEnd.z) + 0.35 * n0.yzw, 0.0).x - 0.55); [branch] if (kb > 0.12) fine_ += kb * (_SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, r1.xyz * (1.45 * _BEnd.z) + 0.35 * n1.yzw, 0.0).x - 0.55); float heap = aside.x + 0.6 * fine_;
    #ifdef SMOKE_COUNT
            blastReads += 3;
    #endif
            // billows: the noise cuts into the skin, the inside stays closed
            k = max(0.0, all * (1.0 + 1.2 * heap) + 3.0 * heap * min(all + 0.3 * g.x, 0.4)); float h = g.x * (1.0 + 1.5 * min(heap, 0.12)); h *= inside;
            // a steady fire's smoke ends in billows, well within its box: thin parts go first
            [branch] if (_BEnd.y > 0.0) { float ends = (1.0 - smoothstep(_BEnd.x, _BEnd.y, in_.y + 0.22 * heap)) * (1.0 - smoothstep(0.66, 0.96, 2.0 * length(in_.xz - 0.5) + 0.35 * heap)); k = max(0.0, k * (0.25 + 0.75 * ends) - 0.22 * (1.0 - ends)); h *= ends; }
            float thick = k * _BLook.x * speed;
            // a dense skin all at once: back, and into it by small steps; else each ray meets it at another depth, which shows as dots
            [branch] if (back < 8 && (k - kWas) * _BLook.x * speed * go > 0.10 && go > 0.3 * fine) { back++; step_ = 0.2 * fine; t = t - go + step_; last = t - step_; continue; }
            next = 0.25 / max(thick, 1e-4); float4 lit = _BLit.SampleLevel(blast_linear_clamp_sampler, u, 0.0);
            float share = g.z / max(all, 1e-4), fold = saturate(1.0 + 1.5 * heap), sun = lit.x * (0.55 + 0.45 * fold); sun = 0.8 * sun + 0.2 * sqrt(sqrt(sun)); float3 colour = lerp(_BSoot.rgb, _BDust.rgb, share);
            float3 E = _SmokeSun.rgb * (0.62 * phase * sun) + lerp(_SmokeGround.rgb, _SmokeSky.rgb, 0.2 + 0.6 * lit.y) * ((0.25 + 0.75 * lit.y) * (0.45 + 0.55 * fold)) + float3(1.0, 0.36, 0.09) * (_BSoot.w * 1.6 * lit.z * (0.4 + 0.6 * fold));
            [branch] if (_BlastFlash.b > 0.0) { float f = lerp(lit.y, lit.w, _BlastFlash.w) * (0.55 + 0.45 * fold); E += _BlastFlash.rgb * (0.62 * SmokePhase(dot(v, _BlastFlashTo.xyz) / length(v)) * (0.8 * f + 0.2 * sqrt(sqrt(f)))); }
            [branch] if (_BLampOn > 0.0) E += _BLamp.SampleLevel(blast_linear_clamp_sampler, u, 0.0).rgb * (1.2 * (0.4 + 0.6 * fold));
            // between the last place and this one it changes evenly: else a thin bright skin shows the steps as a pattern
            float fire = _BEnd.w * saturate(4.0 * all) * smoothstep(0.2, 0.5, h); glow = _BEnd.w > 0.0 ? saturate(4.0 * all) * BlastFlame(h) * _BEnd.z : saturate(4.0 * all) * BlastGlow(h) * (1.0 - 0.25 * _BDust.w); float mid = 0.5 * (k + kWas), deep = mid * _BLook.x * go * speed, gone = 1.0 - exp(-deep); light += left * gone * colour * E;
            // the fire itself: hot gas and hot soot, darker where it has cooled in the folds
            light += left * 0.5 * (glow + glowWas) * (_BSoot.w * 1.5 * go * speed * (deep > 0.01 ? gone / deep : 1.0)); seen += left * gone * t; sum += left * gone; left *= 1.0 - gone;
            // thick flames do not get brighter with depth, only thicker: limbs show through thin ones
            left *= exp(-fire * _BLook.x * go * speed);
        }
        kWas = k; glowWas = glow; last = t; step_ = min(clamp(next, 0.12 * fine, fine), 1.6 * step_); t += step_;
    }
    where = sum > 1e-4 ? seen / sum : 0.5 * (a + b); return float4(light, left);
}
#endif
