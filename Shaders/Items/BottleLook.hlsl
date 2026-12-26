// A whole bottle with liquid, worked out for one ray: outside and inside are lathe bodies (Bottle.Profile, Bottle.Inside), the liquid is what lies inside below a plane.
// No light or texture is read here but through BottleSky; Bottle.shader adds the rest. Everything is in the bottle's own space, metres.
#ifndef BOTTLE_LOOK_INCLUDED
#define BOTTLE_LOOK_INCLUDED

#define BOTTLE_AMBER float3(3.4, 12.5, 40.0)    // 1/m taken out of the light by the fuel: 7 cm of it leave 0.79, 0.42, 0.06
#define BOTTLE_GLASS 30.0                       // 1/m of the tint's own colour: the rim, where light runs along the wall, shows the tint in full
#define BOTTLE_BENDS 1.14                       // softer than real glass (1.5), which would turn what lies behind upside down

struct LatheHit { float first, last, inside; float3 n0, n1; };     // along the line o + t d (t may be below 0): where it goes in and out, how much of it is inside, and the outward directions there
LatheHit BottleLathe(int from, int count, float3 o, float3 d)
{
    LatheHit h; h.first = 1e9; h.last = -1e9; h.inside = 0.0; h.n0 = h.n1 = float3(0, 1, 0); float shift = -dot(o, d); o += d * shift;
    float a = dot(d.xz, d.xz), b = dot(o.xz, d.xz), c = dot(o.xz, o.xz), dy = abs(d.y) < 1e-6 ? 1e-6 : d.y;
    [loop] for (int i = from; i < from + count - 1; i++)
    {
        float4 A = _Lathe[i], B = _Lathe[i + 1]; float up = B.y - A.y; float2 t = 1e9; bool2 on = false;
        if (up < 1e-6) { t.x = (A.y - o.y) / dy; float r = length(o.xz + d.xz * t.x); on.x = r >= min(A.x, B.x) && r < max(A.x, B.x); }
        else
        {
            float k = (B.x - A.x) / up, m = A.x + k * (o.y - A.y), qa = a - k * k * d.y * d.y, qb = b - m * k * d.y, qc = c - m * m, disc = qb * qb - qa * qc; if (abs(qa) < 1e-7) qa = 1e-7;
            if (disc > 0.0) { float s = sqrt(disc); t = float2(-qb - s, -qb + s) / qa; float2 y = o.y + d.y * t; on = y >= A.y && y < B.y && m + k * d.y * t >= 0.0; }
        }
        [unroll] for (int j = 0; j < 2; j++) if (on[j])
        {
            float3 p = o + d * t[j]; float r = max(length(p.xz), 1e-6), s = up < 1e-6 ? (r - A.x) / (abs(B.x - A.x) < 1e-6 ? 1e-6 : B.x - A.x) : (p.y - A.y) / up; float2 out2 = p.xz / r; float into = dot(d.xz, out2) * up - d.y * (B.x - A.x);
            float2 q = lerp(A.zw, B.zw, saturate(s)); float3 n = normalize(float3(out2.x * q.x, q.y, out2.y * q.x) + 1e-7); h.inside += into < 0.0 ? -t[j] : t[j]; if (t[j] < h.first) { h.first = t[j]; h.n0 = n; } if (t[j] > h.last) { h.last = t[j]; h.n1 = n; }
        }
    }
    h.first += shift; h.last += shift; h.inside = max(h.inside, 0.0); return h;
}

float BottleHash(float n) { return frac(sin(n * 12.9898) * 43758.5453); }
float BottleMirror(float c, float f0) { float k = 1.0 - saturate(c); return f0 + (1.0 - f0) * k * k * k * k * k; }

struct BottleRay
{
    bool hit; float edge;                   // edge: 0 at the very outline .. 1
    float3 d1, way;                         // the ray inside, and as it leaves
    float near;                             // m from the eye to the glass
    float glass, wet;                       // m of glass and of liquid on the way
    float3 n0, n1, n2, ns;                  // towards the eye: outer front, outer back, inner front, the surface of the liquid
    float f0, f1, f2, fs;                   // how much each throws back
    float3 middle;                          // of the liquid on the way
    float ring, bubble;                     // the surface's edge on the glass; a bubble's rim
    float3 through;                         // what is left of the light from behind
};
float3 BottleEat(float wet) { return exp(-BOTTLE_AMBER * wet); }

// scene: m from the eye to the nearest solid thing (the cloth), measured along d.
BottleRay BottleTrace(float3 o, float3 d, float scene, float grain)
{
    BottleRay r = (BottleRay)0; r.through = 1.0; r.way = r.d1 = d; LatheHit O = BottleLathe(0, (int)_Counts.x, o, d); r.hit = O.last > O.first && O.first < 1e8; [branch] if (r.hit)
    {
     r.near = O.first; r.edge = smoothstep(0.0, 0.007, O.last - O.first); float3 p = o + d * O.first; bool mouth = p.y > 0.1299 && length(p.xz) < 0.0104;      // through the open mouth there is no front wall
    r.n0 = O.n0; float3 d1 = mouth ? d : normalize(refract(d, O.n0, 1.0 / BOTTLE_BENDS)); r.d1 = d1; r.f0 = mouth ? 0.0 : BottleMirror(-dot(d, O.n0), 0.04);
    LatheHit E = BottleLathe(0, (int)_Counts.x, p, d1), I = BottleLathe(16, (int)_Counts.y, p, d1); float to = max(scene - O.first, 0.0), end = max(E.last, 0.0), a = max(I.first, 0.0), b = I.last; bool room = I.inside > 0.0 && b > a, stopped = to < end; if (stopped) b = min(b, to);
    r.glass = room ? (stopped ? min(a, to) : max(E.inside - I.inside, 0.0)) : min(max(E.inside, 0.0), to);
    float3 N = _Plane.xyz; float h0 = dot(N, p) - _Plane.w, sl = dot(N, d1), air = 1.0;
    if (room && b > a)
    {
        // small waves tilt the picture on the surface only, not its height
        float t = -h0 / (abs(sl) < 1e-5 ? 1e-5 : sl), ha = h0 + sl * a, hb = h0 + sl * b, wa = a, wb = b; bool crossed = ha < 0.0 != hb < 0.0; if (crossed) { if (ha < 0.0) wb = t; else wa = t; } else if (ha >= 0.0) wb = wa;
        r.wet = max(wb - wa, 0.0); r.middle = p + d1 * (0.5 * (wa + wb)); air = saturate(ha / 0.0006); r.n2 = I.n0; r.f2 = air * (mouth ? 0.0 : BottleMirror(-dot(d1, I.n0), 0.035)) * step(a, to);
        if (crossed)
        {
            float3 s = p + d1 * t; float2 w = 0.10 * _Shake.y * float2(sin(210.0 * s.x + 23.0 * _Shake.z + 90.0 * s.z), sin(240.0 * s.z - 27.0 * _Shake.z + 70.0 * s.x)); float3 n = normalize(N + float3(w.x, 0.0, w.y)); r.ns = sl < 0.0 ? n : -n; float c = saturate(-dot(d1, r.ns));
            r.fs = sl < 0.0 ? BottleMirror(c, 0.03) : saturate(BottleMirror(c, 0.03) + 0.9 * smoothstep(0.72, 0.50, c));      // from below it is a mirror at a slant
            float wall = min(t - a, b - t); if (stopped && b - t < t - a) wall = 1.0; r.ring = exp(-wall * wall / 6e-6);
        }
        r.ring = max(r.ring, 0.8 * exp(-ha * ha / 1.0e-6)); if (!stopped) r.ring = max(r.ring, 0.5 * exp(-hb * hb / 1.0e-6));
        [branch] if (_Shake.x > 0.01 && r.wet > 0.0) [loop] for (int i = 0; i < 12; i++)
        {
            float k = i + 17.0 * _Shake.w, big = lerp(0.0007, 0.0021, BottleHash(k + 0.3)) * saturate(_Shake.x * 14.0 - i), turn = 6.2832 * BottleHash(k + 0.1), rise = frac(_Shake.z * lerp(0.5, 1.1, BottleHash(k + 0.7)) + BottleHash(k + 0.9)); if (big < 1e-4) break;
            float3 q = float3(cos(turn), 0.0, sin(turn)) * (0.031 * sqrt(BottleHash(k + 0.5))); q.y = lerp(-0.115, 0.05, BottleHash(k + 0.2)); q += N * (min(_Plane.w - big - dot(N, q), 0.0) + (rise - 1.0) * 0.07); if (length(q.xz) > 0.0335 - big || q.y < -0.119) continue;
            float along = dot(q - p, d1), off = length(q - p - d1 * along) / big; if (along > wa && along < wb && off < 1.0) r.bubble = max(r.bubble, 0.25 + 0.75 * smoothstep(0.45, 0.9, off));
        }
    }
    if (!stopped) { r.n1 = -E.n1; r.f1 = BottleMirror(dot(d1, E.n1), 0.04) * (r.wet > 0.0 ? 0.8 : 1.4); }
    r.way = normalize(d + (d1 - d) * (0.25 + 1.6 * saturate(r.wet / 0.05)));
    // the cloth has drawn the fuel up a finger's breadth above the surface
    float3 cloth = o + d * scene; float dark = stopped && room && to > a && length(cloth.xz) < 0.0345 && cloth.y < 0.129 ? 1.0 - smoothstep(0.004, 0.017, dot(N, cloth) - _Plane.w + 0.010 * (grain - 0.5)) : 0.0; if (_Plane.w < -0.9) dark = 0.0;
    float rim = smoothstep(0.007, 0.016, r.glass); r.through = exp(log(max(_Tint.rgb, 0.02)) * (BOTTLE_GLASS * r.glass)) * BottleEat(r.wet) * lerp(1.0, float3(0.50, 0.46, 0.38), dark) * (1.0 - r.f0) * (1.0 - r.f1) * (1.0 - r.f2) * (1.0 - r.fs) * (1.0 - 0.42 * rim) * (1.0 - 0.38 * r.ring) * (1.0 - 0.45 * r.bubble);
    }
    return r;
}

// The picture behind a bent ray. PLACE(w, q): own-space point to a place on the screen, false if it is behind the eye; SCENE(q): m to what is solid there.
// What is seen there may be nearer than what the ray was aimed at (the cloth, mostly): then it is looked up again at its own distance, and if it is not there, the ray goes past it unbent.
#define BOTTLE_BEND(eye, d, r, bend, scene, there, bent, seen) { float3 at_ = eye + d * r.near, go_ = normalize(lerp(d, r.way, bend)); float2 q_; float s_, aim_ = clamp(scene - r.near, 0.01, 0.35); \
    if (PLACE(at_ + go_ * aim_, q_)) { s_ = SCENE(q_); \
        if (s_ < r.near + aim_ - 0.02) { float was_ = s_; if (PLACE(at_ + go_ * max(s_ - r.near, 0.01), q_)) s_ = SCENE(q_); if (abs(s_ - was_) > 0.04) s_ = 0.0; } \
        if (s_ > r.near) { there = q_; bent = true; seen = s_; } } }

// One lamp, sun or fire: sharp points on every face, and its light scattered in the liquid and the glass, most when it stands behind. to: towards it, own space. c: its colour here.
float BottlePoint(float3 n, float3 v, float3 to, float power) { return pow(saturate(dot(n, normalize(v + to))), power) * step(0.0, dot(n, to)) * (0.012 * power + 1.0); }
float3 BottleLamp(BottleRay r, float3 d, float3 to, float3 c)
{
    c /= 1.0 + max(c.r, max(c.g, c.b)) / 8.0; float3 eat = BottleEat(0.6 * r.wet), s = c * (BottlePoint(r.n0, -d, to, 900.0) * (r.f0 + 0.04) * step(1e-4, r.f0)); if (r.f1 > 0.0) s += c * eat * (0.7 * BottlePoint(r.n1, -r.d1, to, 260.0) * (r.f1 + 0.04)); if (r.fs > 0.0) s += c * (BottlePoint(r.ns, -r.d1, to, 500.0) * (r.fs + 0.02));
    float ahead = saturate(dot(r.d1, to)), g = 0.24 + 0.20 * ahead + 0.80 * pow(ahead, 7.0), held = 1.0 - exp(-13.0 * r.wet); s += c * (0.42 * g * held) * exp(-BOTTLE_AMBER * (0.35 * r.wet + 0.012));
    s += c * _Tint.rgb * (0.06 * g + 0.16 * smoothstep(0.004, 0.018, r.glass) * (0.35 + 0.65 * ahead) + 0.10 * r.ring + 0.12 * r.bubble); return s;
}
// Sky on every face; around: light from all sides.
float3 BottleShine(BottleRay r, float3 d, float3 around)
{
    float3 eat = BottleEat(r.wet), s = 0.0; if (r.f0 + r.f2 > 0.0) s += BottleSky(reflect(d, r.n0)) * (r.f0 + 0.6 * r.f2 * step(1e-4, r.f0)); if (r.f1 > 0.0) s += BottleSky(reflect(r.d1, r.n1)) * (r.f1 * 0.7) * eat;
    if (r.fs > 0.0) { float3 e = BottleSky(reflect(r.d1, r.ns)); s += r.fs * (dot(_Plane.xyz, r.d1) < 0.0 ? e : e * eat * BottleEat(0.03) * 0.8); }
    return s + around * (float3(0.62, 0.30, 0.05) * (0.24 * (1.0 - exp(-13.0 * r.wet))) + _Tint.rgb * (0.05 + 0.14 * smoothstep(0.004, 0.018, r.glass) + 0.16 * r.ring + 0.20 * r.bubble));
}
#endif
