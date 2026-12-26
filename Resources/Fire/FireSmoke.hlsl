// The smoke column's picture (Scripts/Fire/SmokeColumn.cs, FireSmoke.cs): one piece of the tube between two puffs, cut off by the planes across it, so the pieces
// fill the tube without a gap or an overlap. The noise belongs to the smoke: along the tube by when it was made, across by its width. So billows ride with it and widen with it.
#ifndef MC_FIRE_SMOKE_INCLUDED
#define MC_FIRE_SMOKE_INCLUDED

struct SmokePuff { float4 at, across, side, colour, lit, lamp, other, from; };     // SmokeColumn.Seen: place, radius | way along, 1/m it hides in the middle | side, m made before it | albedo, age | light of the fire | its place, 16 / its reach squared | light of other lamps near by | the way to them, shorter when they stand all round
Texture3D<float4> _SmokeNoise;      // x heaps 0..1, yzw a whirling flow, 0.5 is still; repeats
SamplerState smoke_linear_repeat_sampler;
float4 _SmokeSun, _SmokeSunTo, _SmokeSky, _SmokeGround;         // light of sun or moon, xyz to it, light from above, from below
float4 _SmokeStep;                  // x steps across a radius, y most steps, z how much of the fine billows is left at 1 m a pixel, w time

#ifdef SMOKE_COUNT
static float smokeLooked, smokeRead;     // for measuring only
#endif
// Where in its first step a ray starts, 0..1: four starts in every 2 x 2 rays. The picture is laid over with weights that give each of the four the same share everywhere, so nothing of that pattern is left (FireSmoke.shader, "laid over").
float SmokeStart(int2 id) { int2 p = id & 1; return 0.125 + 0.25 * (p.x ? (p.y ? 1.0 : 2.0) : (p.y ? 3.0 : 0.0)); }
float SmokePhase(float c) { float g = 0.55, h = 1.0 + g * g - 2.0 * g * c; return 0.72 + 0.28 * (1.0 - g * g) / (h * sqrt(h)); }

// How much smoke at a place in it, 0..about 2: heaps that turn over, bitten off at the edge. q across in radii (side, other side), s metres made before it, r the radius here.
// The whirls that bend the heaps are of a finer flow than the wind; the outer smoke lags behind the inner, so the heaps bow over it like caps.
struct SmokePlace { float3 u0, u1; float f, rho; };
SmokePlace SmokeAt(float2 q, float s, float r, float age)
{
    // along the tube the heaps merge as it widens: two sizes at a time, one passing into the other
    float k = log2(max(r, 0.05) * 1.6), i = floor(k), a = 2.2 * exp2(-i); SmokePlace p; p.f = k - i; p.f = p.f * p.f * (3.0 - 2.0 * p.f); p.rho = length(q);
    float turn = 0.11 * log(1.0 + 1.5 * age), bow = 0.10 * p.rho * p.rho;       // quick when young
    p.u0 = float3(q * 0.27, s * a * 0.27 - bow); p.u1 = float3(q * 0.27, s * a * 0.135 + 0.31 - bow);
    float3 w = lerp(_SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, p.u0 * 0.55 + float3(0.0, turn, 0.4 * turn), 0.0).yzw, _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, p.u1 * 0.55 + float3(0.0, turn, 0.4 * turn), 0.0).yzw, p.f) * 2.0 - 1.0;
    p.u0 += 0.17 * w; p.u1 += 0.17 * w; p.rho = length(q + 0.62 * w.xy); return p;
}
float SmokeDense(SmokePlace p, float rho, float3 off, float fine, out float heap)
{
    heap = lerp(_SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, p.u0 + off, 0.0).x, _SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, p.u1 + off, 0.0).x, p.f);
    [branch] if (fine > 0.02) heap += fine * 0.42 * (_SmokeNoise.SampleLevel(smoke_linear_repeat_sampler, (p.f > 0.5 ? p.u1 : p.u0) * 2.9 + 0.17, 0.0).x - 0.5);
    float body = 1.0 - rho * rho * 0.85;
    return 2.6 * smoothstep(0.0, 0.55, body - 1.7 * (0.74 - heap)) * smoothstep(1.27, 1.05, rho);
}

// Between which t the ray o + v t (t in eye depth) is in one piece. False: nowhere.
bool SmokeSpan(float3 o, float3 v, SmokePuff A, SmokePuff B, inout float a, inout float b)
{
    float da = dot(o - A.at.xyz, A.across.xyz), va = dot(v, A.across.xyz), db = dot(o - B.at.xyz, B.across.xyz), vb = dot(v, B.across.xyz);
    // behind A's plane and before B's
    if (abs(va) > 1e-6) { float t = -da / va; if (va > 0.0) a = max(a, t); else b = min(b, t); } else if (da < 0.0) return false;
    if (abs(vb) > 1e-6) { float t = -db / vb; if (vb > 0.0) b = min(b, t); else a = max(a, t); } else if (db > 0.0) return false;
    // and in the tube's thickest cylinder
    float3 ab = B.at.xyz - A.at.xyz; float len = max(length(ab), 1e-3); float3 n = ab / len, d = v - n * dot(v, n), e = o - A.at.xyz; e -= n * dot(e, n); float R = 1.32 * max(A.at.w, B.at.w);
    float qa = dot(d, d), qb = dot(d, e), qc = dot(e, e) - R * R, disc = qb * qb - qa * qc;
    if (qa > 1e-9) { if (disc <= 0.0) return false; disc = sqrt(disc); a = max(a, (-qb - disc) / qa); b = min(b, (-qb + disc) / qa); } else if (qc > 0.0) return false;
    return b > a;
}
// The smoke of one piece at p: how much it hides, 1/m (returned), and the light it sends to the eye. dist: m from the eye.
float SmokeIn(float3 p, SmokePuff A, SmokePuff B, float dist, float pixel, float phase, out float3 sends)
{
    sends = 0.0; float pa = max(0.0, dot(p - A.at.xyz, A.across.xyz)), pb = max(0.0, dot(B.at.xyz - p, B.across.xyz)), f = pa / max(1e-4, pa + pb), r = lerp(A.at.w, B.at.w, f), thick = lerp(A.across.w, B.across.w, f); float3 q = (p - lerp(A.at.xyz, B.at.xyz, f)) / r; float rho = length(q);
#ifdef SMOKE_COUNT
    smokeLooked++; if (rho <= 1.27) smokeRead++;
#endif
    float gives = 0.0;
    [branch] if (rho <= 1.27 && thick >= 1e-5)
    {
        float3 way = normalize(lerp(A.across.xyz, B.across.xyz, f)), side = normalize(lerp(A.side.xyz, B.side.xyz, f)), other = cross(way, side); float2 c = float2(dot(q, side), dot(q, other)); float s = lerp(A.side.w, B.side.w, f), age = lerp(A.colour.w, B.colour.w, f);
        float heap, none_, fine = saturate(1.6 - 9.0 * pixel * dist / (0.5 * (A.at.w + B.at.w))); SmokePlace at = SmokeAt(c, s, r, age); float dens = SmokeDense(at, max(at.rho, (rho - 1.0) * 4.7), 0.0, fine, heap);
        [branch] if (dens >= 0.003)
        {
            // towards the sun: the rest of the tube as smooth smoke, and the next billow for its relief
            float3 to = _SmokeSunTo.xyz, flat_ = to - way * dot(to, way); float fa = max(dot(flat_, flat_), 0.06), fb = dot(q, flat_), chord = (-fb + sqrt(max(0.0, fb * fb - fa * (rho * rho - 1.1)))) / fa;
            float3 q2 = q + to * 0.30, on = float3(dot(to, side), dot(to, other), 0.0) * 0.081; float next = SmokeDense(at, length(q2) * at.rho / max(rho, 0.1), on, 0.0, none_), crest = smoothstep(0.60, 0.90, heap);
            // how thick it looks is more than it is: thin smoke would have no shape at all
            float body = thick * r, shows = body + 0.55 * saturate(3.0 * body), tau = shows * (0.75 * (0.25 + 0.75 * next) + 0.8 * max(0.0, chord - 0.3)), sun = 0.75 * exp(-tau) + 0.25 * exp(-0.22 * tau); sun *= lerp(1.0, 0.35 + 0.65 * crest, saturate(4.0 * body));       // the folds between the heaps lie in shade: bright, they looked like a web of cracks
            float deep = shows * max(0.0, 1.0 - rho), up = 0.5 + 0.5 * clamp(q.y, -1.0, 1.0); float3 albedo = lerp(A.colour.rgb, B.colour.rgb, f), lit = lerp(A.lit.rgb, B.lit.rgb, f);
            // the fire's light: lost with distance, and in the smoke between
            float3 fromLamp = p - A.lamp.xyz; float dd = dot(fromLamp, fromLamp), near = saturate(1.0 - dd * A.lamp.w / 16.0); lit *= near * near / (1.6 * dd * A.lamp.w + 2.2) * exp(-1.5 * thick * sqrt(dd));
            // light goes further in pale smoke
            float soft = exp(-0.75 * deep * (1.0 - 0.5 * albedo.g)), relief = lerp(1.0, 0.52 + 0.48 * crest, saturate(4.0 * body));
            float3 E = _SmokeSun.rgb * (0.62 * phase * sun) + lerp(_SmokeGround.rgb, _SmokeSky.rgb, up) * (soft * relief) + lit * (0.06 + 0.18 * (1.0 - up)) * relief;
            float3 lamps = lerp(A.other.rgb, B.other.rgb, f); [branch] if (lamps.r + lamps.g + lamps.b > 0.0) E += lamps * (0.9 * relief * exp(-1.1 * shows * max(0.0, 1.0 - dot(q, lerp(A.from.xyz, B.from.xyz, f)))));
            sends = albedo * E; gives = dens * thick;
        }
    }
    return gives;
}

StructuredBuffer<SmokePuff> _Puffs; StructuredBuffer<uint> _Order;
// All pieces a ray meets at once, from t = from to end: where columns pass through each other their smoke adds up, place by place. So there is no order of pieces that could flip.
// layer: smoke of the fluids on this ray (light, what is left behind it) and its depth: it is met there. Returns the columns' light without haze, w what is left behind all; laid: what is seen of the layer; hides, where: of the columns.
float4 SmokeAll(float3 o, float3 v, float from, float end, float jitter, float pixel, uint first, uint count, float4 layer, float layerAt, out float3 laid, out float hides, out float where)
{
    float as[32], bs[32], rs[32]; uint ks[32], n = 0u; float speed = length(v), lo = 1e9, hi = 0.0; uint i;
    [loop] for (i = 0u; i < count; i++) { uint k = _Order[first + i]; float a = from, b = end; [branch] if (SmokeSpan(o, v, _Puffs[k], _Puffs[k + 1u], a, b)) { uint to = n; if (n < 32u) n++; else { to = 0u; for (uint j = 1u; j < 32u; j++) if (as[j] > as[to]) to = j; if (as[to] <= a) continue; } as[to] = a; bs[to] = b; rs[to] = 0.5 * (_Puffs[k].at.w + _Puffs[k + 1u].at.w); ks[to] = k; lo = min(lo, a); hi = max(hi, b); } }      // more than 32: the nearest
    float phase = SmokePhase(dot(v, _SmokeSunTo.xyz) / speed), left = 1.0, t = lo, next = lo, h = 0.0, step_ = 1e9, seen = 0.0, least = (hi - lo) / 64.0; float3 light = 0.0; uint in_ = 0u; int back = 0; bool open = layer.a < 1.0 || layer.r + layer.g + layer.b > 0.0; laid = 0.0; hides = 0.0; layerAt = max(layerAt, from);
    [branch] if (n > 0u) [loop] for (i = 0u; i < 200u && left > 0.02; i++)
    {
        [branch] if (t >= next)
        {
            // a piece begins or ends here, or the layer is met
            if (open && t >= layerAt) { laid = left * layer.rgb; left *= layer.a; open = false; }
            in_ = 0u; next = 1e9; h = 1e9; [loop] for (uint j = 0u; j < n; j++) { if (bs[j] <= t) continue; if (as[j] <= t) { in_ |= 1u << j; next = min(next, bs[j]); h = min(h, rs[j] / (_SmokeStep.x * speed)); } else next = min(next, as[j]); }
            if (next > 1e8) break; if (open && layerAt > t) next = min(next, layerAt); if (in_ == 0u) { t = next; continue; } h = max(h, least); step_ = min(step_, h);
        }
        float go = min(step_, next - t), at = t + jitter * go, thick = 0.0; float3 p = o + v * at, sum = 0.0; uint m = in_;
        [loop] while (m != 0u) { uint j = firstbitlow(m); m &= m - 1u; float3 sends; float d = SmokeIn(p, _Puffs[ks[j]], _Puffs[ks[j] + 1u], at * speed, pixel, phase, sends); thick += d; sum += d * sends; }
        // into dense smoke by smaller steps: else its skin shows the four starts of the rays as stripes
        [branch] if (back < 10 && thick * go * speed > 0.4 && go > 0.1 * h) { back++; step_ = 0.35 * go; continue; }
        [branch] if (thick > 0.0) { float gone = 1.0 - exp(-thick * go * speed); light += (left * gone / thick) * sum; seen += left * gone * at; hides += left * gone; left *= 1.0 - gone; step_ = min(h, 1.5 * step_); } else step_ = h;
        t = go < next - t ? t + go : next;
    }
    if (open) { laid = left * layer.rgb; left *= layer.a; } where = hides > 1e-5 ? seen / hides : lo; return float4(light, left);
}
#endif
