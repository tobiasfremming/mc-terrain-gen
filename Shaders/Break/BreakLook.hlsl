// What a breaking thing looks like at a place of the whole part (rest, m; x along the grain). kind: BreakLookKind.
#ifndef BREAK_LOOK_INCLUDED
#define BREAK_LOOK_INCLUDED

float BreakHash(float3 p) { p = frac(p * float3(0.1031, 0.1030, 0.0973)); p += dot(p, p.yzx + 33.33); return frac((p.x + p.y) * p.z); }
float BreakNoise(float3 p)
{
    float3 i = floor(p), f = p - i; f *= f * (3.0 - 2.0 * f);
    return lerp(lerp(lerp(BreakHash(i), BreakHash(i + float3(1, 0, 0)), f.x), lerp(BreakHash(i + float3(0, 1, 0)), BreakHash(i + float3(1, 1, 0)), f.x), f.y),
                lerp(lerp(BreakHash(i + float3(0, 0, 1)), BreakHash(i + float3(1, 0, 1)), f.x), lerp(BreakHash(i + float3(0, 1, 1)), BreakHash(i + float3(1, 1, 1)), f.x), f.y), f.z);
}
// Laid stones: x distance to the edge of the stone (m, below 0 outside), y a number for the stone. wild 0: bricks.
float2 BreakCourses(float2 p, float2 size, float wild)
{
    p += wild * (float2(BreakNoise(float3(p * 3.1, 1)), BreakNoise(float3(p * 3.1, 7))) - 0.5); float row = floor(p.y / size.y), w = size.x * (1.0 + wild * 4.0 * (BreakHash(float3(row, 5, 2)) - 0.5)), x = p.x / w + frac(row * 0.5) + wild * 3.0 * BreakHash(float3(row, 3, 1)), col = floor(x);
    float2 half_ = 0.5 * float2(w, size.y), q = abs(float2(frac(x) * w, frac(p.y / size.y) * size.y) - half_) - half_ + wild; return float2(wild - length(max(q, 0.0)) - min(max(q.x, q.y), 0.0), BreakHash(float3(col, row, 11)));
}
struct BreakSkin { float3 albedo; float smooth, metal, height; };        // height: m, for the bump

BreakSkin BreakLook(int kind, float3 p, float3 n, float fresh, float3 tint, float3 tex, float texMean)
{
    BreakSkin s; s.metal = 0; s.height = 0; s.smooth = 0.12; float big = BreakNoise(p * 2.3), mid = BreakNoise(p * 11.0), fine = BreakNoise(p * 70.0), t = dot(tex, 0.333) / max(texMean, 1e-3); float3 a = abs(n); float2 q = a.z > max(a.x, a.y) ? p.xy : a.x > a.y ? p.zy : p.xz;
    if (kind == 1 || kind == 2)
    {   // stones or bricks in mortar
        float2 c = kind == 1 ? BreakCourses(q, float2(0.34, 0.19), 0.055) : BreakCourses(q, float2(0.25, 0.077), 0.0); float joint = kind == 1 ? 0.010 : 0.006;
        float in_ = smoothstep(joint - 0.004, joint + 0.006, c.x); float3 stone = tint * (0.65 + 0.7 * c.y) * lerp(0.75, 1.2, mid) * lerp(1.0, t, 0.5), mortar = float3(0.36, 0.33, 0.28) * lerp(0.75, 1.1, fine); stone = lerp(stone, stone * 1.35, fresh); s.albedo = lerp(mortar, stone, in_); s.height = 0.007 * in_ + 0.002 * mid; return s;
    }
    if (kind == 3) { float straw = smoothstep(0.72, 0.8, BreakNoise(float3(q * float2(14, 130), 3))); s.albedo = tint * lerp(0.72, 1.15, 0.6 * mid + 0.4 * big) + straw * float3(0.12, 0.09, 0.03); s.albedo *= lerp(1.0, 0.8, fresh); s.height = 0.003 * mid + 0.001 * straw; return s; }
    if (kind == 4)
    {
        float end = a.x > 0.75 ? 1 : 0, ring = frac(length(p.yz + 0.02 * mid) * 90.0); s.albedo = tint * lerp(t, 0.8 + 0.35 * ring, max(end, 0.0)); float fibre = BreakNoise(p * float3(9, 260, 260)); s.albedo = lerp(s.albedo, float3(0.62, 0.44, 0.24) * lerp(0.6, 1.15, fibre), fresh); s.height = 0.0025 * fibre * fresh; return s;
    }
    if (kind == 5) { s.albedo = tint * lerp(0.88, 1.08, big * 0.6 + mid * 0.4); float turns = sin(p.y * 900.0) * 0.5 + 0.5; s.albedo *= 0.96 + 0.04 * turns; s.smooth = lerp(0.42, 0.06, fresh); s.albedo = lerp(s.albedo, tint * 1.25 * lerp(0.85, 1.1, fine), fresh); return s; }
    if (kind == 7) { s.albedo = tint * lerp(0.75, 1.1, mid); s.albedo = lerp(s.albedo, 0.92, 0.55 * fresh); s.smooth = lerp(0.86, 0.45, fresh); s.height = 0.002 * mid; return s; }
    if (kind == 8) { s.albedo = tint * lerp(0.8, 1.1, mid); s.albedo = lerp(s.albedo, float3(0.30, 0.13, 0.05), 0.6 * smoothstep(0.55, 0.8, big)); s.metal = 0.8; s.smooth = 0.45; return s; }
    s.albedo = tint * lerp(0.7, 1.15, 0.5 * big + 0.5 * mid) * lerp(1.0, t, 0.75); float grain = BreakNoise(p * 190.0); s.albedo = lerp(s.albedo * lerp(1.0, float3(0.8, 0.88, 0.7), smoothstep(0.5, 0.8, big)), tint * 1.45 * lerp(0.7, 1.2, grain), fresh); s.smooth = lerp(0.1, 0.2, fresh); s.height = 0.004 * mid; return s;
}
// Where it was struck (BreakThing.Paint), in the part's axes: _Hit xyz the place, w how wide it is crushed; _HitWay the way of the blow, w how far the fine cracks run; _HitPlan across the one long crack, w how far that has run.
// x: crushed, pale. y: a crack.
float2 BreakStruck(float3 p, float pixel)
{
    float2 o = 0; int n = (int)(_HitCount + 0.5); if (n == 0) return o; float wild = BreakNoise(p * 45.0) - 0.5, wide = BreakNoise(p * 9.0) - 0.5;
    [loop] for (int i = 0; i < min(n, 6); i++)
    {
        float3 d = p - _Hit[i].xyz, w = _HitWay[i].xyz; float r = _Hit[i].w, far = length(d), run = _HitWay[i].w, long_ = _HitPlan[i].w; o.x = max(o.x, smoothstep(1.15, 0.45, far / max(r, 1e-4) + 0.5 * wild));
        if (far < run)
        {   // thin ones like a star, each ends somewhere else
            float3 u = normalize(cross(w, abs(w.y) < 0.8 ? float3(0, 1, 0) : float3(1, 0, 0))), v = cross(w, u); float t = atan2(dot(d, v), dot(d, u)) * 1.11408 + 3.5 + 0.55 * wide + 0.12 * wild, one = floor(t), h = BreakHash(float3(one, i, 3)), side = abs(frac(t) - 0.25 - 0.5 * h) * far * 0.8976, last = run * (0.45 + 0.55 * h), thick = 0.0016 * saturate(1.0 - far / last);
            o.y = max(o.y, (1.0 - smoothstep(thick, thick + max(0.0008, pixel), side)) * step(far, last) * saturate(0.0024 / max(pixel, 1e-5) * 2.0));
        }
        if (far < long_) { float side = abs(dot(d, _HitPlan[i].xyz) + 0.05 * min(far, 0.5) * 2.0 * wide + 0.006 * wild), thick = 0.004 * saturate(1.2 - far / long_); o.y = max(o.y, 1.0 - smoothstep(thick, thick + max(0.0015, pixel), side)); }
    }
    return o;
}
// 0 no load .. 1 about to break: blue, green, yellow, red
float3 BreakHeat(float x) { return saturate(float3(x * 3.0 - 1.0, x < 0.66 ? x * 3.0 : 3.0 - x * 3.0, 1.0 - x * 4.0)); }
#endif
