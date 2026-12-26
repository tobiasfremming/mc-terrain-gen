// Wood, straw and clay for WorldBuilt.shader: where a corner of a piece lies (BuiltSet.cs says what is in the 32 bytes), and what its surface is like. All patterns are worked out, in metres in the piece's own frame, so they stick to it and no two pieces show the same.
// Nothing of URP in here. Each pattern goes over into its mean before it gets smaller than a few pixels
#ifndef MC_BUILT_INCLUDED
#define MC_BUILT_INCLUDED

#if !defined(_CLAY)
struct BuiltCorner { float3 p; uint n; };
struct BuiltPiece { float3 at; uint2 turn; uint size, tint, what; };
StructuredBuffer<BuiltCorner> _Corners; StructuredBuffer<BuiltPiece> _Pieces; uint _First, _Each, _Kind;
struct Built { float3 p, n, own, facing; float4 turn, tint, what, part; };      // tint: a how much sky it sees. what: kind, its own number, age, finish. part: 0 the piece, 1 a loose straw, 2 the cord; how close it lies to others; half its length; half its thickness
float BuiltSnorm(uint v) { return max((float)((int)(v << 16) >> 16) / 32767.0, -1.0); }
float3 BuiltTurn(float4 q, float3 v) { return v + 2.0 * cross(q.xyz, cross(q.xyz, v) + q.w * v); }
Built BuiltFetch(uint corner, uint piece)
{
    BuiltPiece r = _Pieces[_First + piece]; BuiltCorner c = _Corners[(r.what & 63u) * _Each + corner]; Built o;
    float3 size = float3((r.size & 4095u) * 0.002, (r.size >> 12 & 1023u) * 0.001, (r.size >> 22) * 0.001), n = normalize((float3(c.n & 1023u, c.n >> 10 & 1023u, c.n >> 20 & 1023u) / 511.5 - 1.0) / size);
    o.turn = normalize(float4(BuiltSnorm(r.turn.x), BuiltSnorm(r.turn.x >> 16), BuiltSnorm(r.turn.y), BuiltSnorm(r.turn.y >> 16)));
    precise float x = clamp(c.p.x, -0.5, 0.5); precise float3 own = float3(x * size.x + (c.p.x - x) * 0.5 * (size.y + size.z), c.p.y * size.y, c.p.z * size.z); precise float3 p = r.at + BuiltTurn(o.turn, own); o.p = p; o.own = own; o.facing = n; o.n = normalize(BuiltTurn(o.turn, n));
    float inner = (float)(r.tint >> 24) / 255.0, outer = (float)(r.what >> 28) / 15.0; o.tint = float4(float3(r.tint & 255u, r.tint >> 8 & 255u, r.tint >> 16 & 255u) / 255.0, lerp(inner, outer, smoothstep(-0.45, 0.45, n.y))); o.tint.rgb *= o.tint.rgb;
    o.what = float4(_Kind, (r.what >> 6 & 255u) / 255.0, (r.what >> 14 & 255u) / 255.0, r.what >> 22 & 7u); o.part = float4(c.n >> 30, (r.what >> 25 & 7u) / 7.0, 0.5 * size.x, 0.25 * (size.y + size.z)); return o;
}
#endif

float BuiltHash(float3 p) { p = frac(p * float3(0.1031, 0.1030, 0.0973)); p += dot(p, p.yxz + 33.33); return frac((p.x + p.y) * p.z); }
// x: 0..1, yzw: how it changes
float4 BuiltNoise(float3 p)
{
    float3 i = floor(p), f = p - i, u = f * f * (3.0 - 2.0 * f), d = 6.0 * f * (1.0 - f); float a = BuiltHash(i), b = BuiltHash(i + float3(1, 0, 0)), c = BuiltHash(i + float3(0, 1, 0)), e = BuiltHash(i + float3(1, 1, 0)), g = BuiltHash(i + float3(0, 0, 1)), h = BuiltHash(i + float3(1, 0, 1)), k = BuiltHash(i + float3(0, 1, 1)), l = BuiltHash(i + 1.0);
    float k1 = b - a, k2 = c - a, k3 = g - a, k4 = a - b - c + e, k5 = a - c - g + k, k6 = a - b - g + h, k7 = -a + b + c - e + g - h - k + l;
    return float4(a + k1 * u.x + k2 * u.y + k3 * u.z + k4 * u.x * u.y + k5 * u.y * u.z + k6 * u.z * u.x + k7 * u.x * u.y * u.z, d * float3(k1 + k4 * u.y + k6 * u.z + k7 * u.y * u.z, k2 + k5 * u.z + k4 * u.x + k7 * u.z * u.x, k3 + k6 * u.x + k5 * u.y + k7 * u.x * u.y));
}
// The same stretched by 'often' (1/m); in the mean from where a pixel (m) is too large for it. yzw: per metre
float4 BuiltGrain(float3 p, float3 often, float pixel)
{
    float seen = saturate(0.5 / (pixel * max(often.x, max(often.y, often.z))) - 0.6); [branch] if (seen <= 0.0) return float4(0.5, 0, 0, 0); float4 n = BuiltNoise(p * often); return float4(lerp(0.5, n.x, seen), n.yzw * often * seen);
}
struct BuiltSkin { float3 albedo, n; float open, wet; };       // n: in the frame it was asked in. wet: how much water it soaks up
float3 BuiltLean(float3 n, float3 slope) { return normalize(n - (slope - n * dot(slope, n))); }
float BuiltGrey(float3 c) { return dot(c, float3(0.3, 0.55, 0.15)); }

// Wood that rain and sun have worked on: grain along it, dry cracks, knots; rings and cracks on its ends
void BuiltWood(inout BuiltSkin o, float3 p, float3 q, float3 n, float3 tint, float age, float number, float pixel, float thick, bool log)
{
    [branch] if (abs(n.x) > 0.62)
    {
        float2 c = p.yz - (log ? 0.25 * thick * float2(frac(number * 7.3) - 0.5, frac(number * 3.7) - 0.5) : float2(1.4, 2.6) * thick * (number - 0.3)); float warp = BuiltGrain(q, 9.0, pixel).x + 0.35 * BuiltGrain(q, 40.0, pixel).x, r = length(c) + 0.012 * warp, seen = saturate(0.0026 / pixel - 0.5), wave = 0.5 + 0.5 * sin(6.2832 * r / 0.0062);
        float crack = 0.0; if (log) for (int k = 0; k < 4; k++) { float2 w; float a = 6.2832 * frac(number * 17.0 + k * 0.29 + 0.13 * k * k); sincos(a, w.y, w.x); float along = dot(c, w), off = abs(dot(c, float2(-w.y, w.x)) + 0.010 * (warp - 0.6)); crack = max(crack, saturate(1.5 - off / max(0.0009 + 0.028 * along * frac(number * 5.0 + k * 0.37), pixel)) * step(0.1 * thick, along)); }
        o.albedo = lerp(tint * 1.25, BuiltGrey(tint) * float3(1.12, 1.05, 0.95), 0.55 * age) * (1.0 + 0.45 * seen * (0.42 - wave)) * (0.8 + 0.4 * warp / 1.35) * lerp(1.0, 0.72, smoothstep(0.75, 1.0, r / thick) * (log ? 1.0 : 0.0)); o.albedo *= 1.0 - 0.8 * crack; o.open *= 1.0 - 0.5 * crack; o.n = n; return;
    }
    // knots: one in each half metre, on some side; the grain runs round them
    float cell = floor(p.x / 0.55), h1 = BuiltHash(float3(cell, number * 251.0, 3.0)), h2 = BuiltHash(float3(cell, number * 251.0, 9.0)), ang = 6.2832 * h2; float3 at = float3((cell + 0.25 + 0.5 * h1) * 0.55, thick * cos(ang), thick * sin(ang)), to = p - at; to.x *= 0.55; float size = (log ? 0.11 : 0.30) * thick * (0.6 + 0.7 * h1), knot = h1 > (log ? 0.3 : 0.6) ? saturate(1.0 - length(to) / size) : 0.0, curl = h1 > (log ? 0.3 : 0.6) ? exp(-dot(to, to) / (4.0 * size * size)) : 0.0;
    curl *= smoothstep(0.0, 0.2, min(frac(p.x / 0.55), 1.0 - frac(p.x / 0.55))); float3 g = q + float3(0.0, to.yz) * curl * 0.9; float4 fine = BuiltGrain(g, float3(5.0, 170.0, 170.0), pixel), mid = BuiltGrain(g, float3(2.2, 62.0, 62.0), pixel), wide = BuiltGrain(g, float3(0.8, 20.0, 20.0), pixel), vein = BuiltGrain(g + 5.0, float3(0.28, 10.0, 10.0), pixel);
    float dry = smoothstep(0.50, 0.66, BuiltGrain(g + 11.0, float3(0.9, 5.0, 5.0), pixel).x), far = abs(vein.x - 0.5) / max(length(vein.yzw), 1e-3), open = (0.0008 + 0.0022 * age) * dry * (log ? 1.0 : 0.5), crack = open > 0.0002 ? saturate(1.4 - far / max(open, 0.8 * pixel)) * saturate(open / (0.5 * pixel)) : 0.0;
    float t = 0.42 * mid.x + 0.33 * wide.x + 0.25 * fine.x; float3 c = lerp(tint, BuiltGrey(tint) * float3(1.08, 1.03, 0.95), age * (0.35 + 0.5 * wide.x)); c *= lerp(0.50, 1.50, t); c = lerp(c, c * float3(0.62, 0.50, 0.42), smoothstep(0.05, 0.35, knot) * (0.75 + 0.25 * sin(38.0 * knot))) * (1.0 - 0.85 * crack); o.albedo = c; o.open *= 1.0 - 0.6 * crack;
    o.n = BuiltLean(n, 0.0011 * fine.yzw + 0.0042 * mid.yzw * (0.5 + age) + 0.008 * wide.yzw);
}
// Bark: plates and furrows along the trunk, gone in places
void BuiltBark(inout BuiltSkin o, float3 p, float3 q, float3 n, float3 tint, float age, float number, float pixel, float thick)
{
    float4 bare = BuiltGrain(q + 3.0, float3(1.1, 4.5, 4.5), pixel); float edge = bare.x + 0.22 * age + 0.10 * (BuiltGrain(q, float3(8.0, 40.0, 40.0), pixel).x - 0.5), gone = smoothstep(0.835, 0.855, edge);
    [branch] if (gone > 0.99 || abs(n.x) > 0.62) { BuiltWood(o, p, q, n, abs(n.x) > 0.62 ? float3(0.34, 0.24, 0.145) : float3(0.29, 0.215, 0.145), 0.5 * age, number, pixel, thick, true); return; }
    float4 a = BuiltGrain(q, float3(3.4, 34.0, 34.0), pixel), b = BuiltGrain(q + 7.0, float3(17.0, 75.0, 75.0), pixel), c = BuiltGrain(q, float3(60.0, 210.0, 210.0), pixel); float f = abs(a.x - 0.5) * 2.0, furrow = smoothstep(0.34, 0.05, f + 0.25 * (b.x - 0.5)); float3 lean = 0.020 * a.yzw * sign(a.x - 0.5) * smoothstep(0.5, 0.1, f) + 0.006 * b.yzw + 0.0012 * c.yzw;
    float3 plate = lerp(tint, float3(0.27, 0.245, 0.215), 0.5 * smoothstep(0.45, 0.8, b.x)) * (0.62 + 0.45 * b.x + 0.35 * c.x); o.albedo = plate * lerp(1.0, 0.45, furrow); o.open *= 1.0 - 0.45 * furrow; float lip = smoothstep(0.80, 0.845, edge); o.albedo = lerp(o.albedo * (1.0 - 0.35 * lip), float3(0.29, 0.215, 0.145) * 0.9, gone); o.n = BuiltLean(n, lean * (1.0 - gone));
}
// Straw, stalk by stalk. Sides: lines along it, each with its own colour; ends: cut stalks
void BuiltStraw(inout BuiltSkin o, float3 p, float3 q, float3 n, float3 tint, float age, float number, float pixel, float part, float len)
{
    float3 old = BuiltGrey(tint) * float3(0.88, 0.80, 0.68); [branch] if (part > 1.5) { o.albedo = float3(0.27, 0.20, 0.11) * (0.7 + 0.6 * BuiltGrain(q, float3(150.0, 60.0, 60.0), pixel).x); o.n = n; return; }
    [branch] if (part > 0.5) { float a = BuiltGrain(q, float3(0.9, 120.0, 120.0), 0.0004).x, b = BuiltGrain(q + 9.0, float3(0.6, 45.0, 45.0), 0.0004).x; o.albedo = lerp(tint * float3(1.12, 1.08, 0.95), old, saturate(age * 0.8 + 0.8 * (b - 0.5))) * (0.55 + 1.05 * a); o.n = n; return; }
    const float kStalk = 0.0052; float clump = BuiltGrain(q, float3(2.5, 42.0, 42.0), pixel).x, deep; float3 lean = 0.0;
    [branch] if (n.x > 0.6)
    {
        float2 c = mul(float2x2(0.83, 0.55, -0.55, 0.83), p.yz) / kStalk + 2.5 * BuiltGrain(q, 90.0, 0.0004).x; c.x += 0.5 * floor(c.y); float2 i = floor(c), f = c - i - 0.5; float h = BuiltHash(float3(i, number * 97.0)), g = BuiltHash(float3(i.yx, number * 31.0)); f += 0.55 * (float2(h, g) - 0.5); float r = length(f), seen = saturate(0.4 * kStalk / pixel - 0.5), ring = smoothstep(0.48, 0.38, r) * (1.0 - 0.75 * smoothstep(0.24, 0.16, r)); o.albedo = lerp(tint, old, 0.6 * age) * lerp(0.68, (0.26 + 1.05 * ring) * (0.60 + 0.65 * h), seen) * (0.6 + 0.6 * clump); o.n = n; return;
    }
    float across = abs(n.y) > abs(n.z) ? p.z : p.y; float s = across / kStalk + 7.0 * (BuiltGrain(float3(p.x, across, number * 9.0), float3(2.6, 24.0, 1.0), 0.0004).x - 0.5) + (abs(n.y) > abs(n.z) ? 0.0 : 71.0), id = floor(s), f2 = s - id - 0.5, h2 = BuiltHash(float3(id, number * 211.0, floor(p.x * 1.6 + 5.0 * frac(id * 0.618)))), h3 = BuiltHash(float3(id, number * 57.0, 4.0)), seen2 = saturate(0.45 * kStalk / pixel - 0.6);
    deep = smoothstep(0.30, 0.5, abs(f2)) * 0.75 + 0.6 * step(0.86, h3); float light = lerp(0.74, (0.50 + 0.85 * h2) * (1.0 - 0.8 * saturate(deep)), seen2) * lerp(0.55, 1.25, smoothstep(0.2, 0.75, clump)); o.albedo = lerp(tint, old, saturate(age * 0.75 + 0.7 * (lerp(0.5, h3, seen2) - 0.5) + 0.8 * (clump - 0.5))) * light;
    lean = (abs(n.y) > abs(n.z) ? float3(0, 0, 1) : float3(0, 1, 0)) * (-1.5 * f2 * seen2) - 0.010 * BuiltGrain(q, float3(2.5, 42.0, 42.0), pixel).yzw; o.n = BuiltLean(n, -lean);
    o.open *= lerp(0.45, 1.0, smoothstep(-0.35 * len, 0.45 * len, p.x)) * (1.0 - 0.3 * seen2 * saturate(deep));       // its upper part lies under others
}
// Bits of chopped straw in mud: x how much, y a number of the bit
float2 BuiltChaff(float2 uv, float pixel)
{
    float2 o = 0.0; [branch] if (pixel > 0.0022) return o; for (int k = 0; k < 3; k++) { float2 c = mul(float2x2(0.8 - 0.35 * k, 0.6 + 0.2 * k, -0.6 - 0.2 * k, 0.8 - 0.35 * k), uv) / (0.034 + 0.011 * k) + 3.7 * k, i = floor(c), f = c - i - 0.5; float h = BuiltHash(float3(i, k + 1.0)), g = BuiltHash(float3(i.yx, k + 7.0)); float2 w; sincos(6.2832 * h, w.y, w.x); f -= 0.18 * float2(g - 0.5, frac(h * 7.0) - 0.5); float along = abs(dot(f, w)) - 0.13 - 0.18 * frac(g * 5.0), off = abs(dot(f, float2(-w.y, w.x)) + 0.12 * (g - 0.5) * along); float m = step(0.35, frac(g * 13.0)) * saturate(1.5 - max(along, off) / 0.030); if (m > o.x) o = float2(m, frac(h * 31.0)); }
    o.x *= saturate(0.0028 / pixel - 0.6); return o;
}
// Mud: bricks, and the mortar between them
void BuiltMud(inout BuiltSkin o, float3 q, float2 uv, float3 n, float3 tint, float pixel)
{
    float4 a = BuiltGrain(q, 11.0, pixel), b = BuiltGrain(q + 4.0, 38.0, pixel), c = BuiltGrain(q + 8.0, 130.0, pixel); float pit = smoothstep(0.30, 0.18, b.x) * 0.7; float2 s = BuiltChaff(uv, pixel);
    o.albedo = tint * (0.60 + 0.35 * a.x + 0.25 * b.x + 0.20 * c.x) * (1.0 - 0.5 * pit); o.albedo = lerp(o.albedo, float3(0.50, 0.39, 0.21) * (0.6 + 0.6 * s.y), 0.7 * s.x); o.open *= 1.0 - 0.35 * pit; o.n = BuiltLean(n, 0.012 * a.yzw + 0.005 * b.yzw + 0.0013 * c.yzw);
}

#if !defined(_CLAY)
// What a place on a piece is like. p, n: in the piece's own frame; pixel: metres a pixel covers there
BuiltSkin BuiltLook(float3 p, float3 n, float4 tint, float4 what, float4 part, float pixel)
{
    BuiltSkin o; o.albedo = tint.rgb; o.n = n; o.open = tint.a; o.wet = 0.7; float3 q = p + what.y * float3(13.0, 41.0, 71.0); float thick = max(part.w, 1e-3);
    o.open *= 1.0 - part.y * 0.8 * smoothstep(0.55, 1.0, abs(n.z));        // dark where it touches the next
    [branch] if (what.x < 0.5)
    {
        [branch] if (what.w > 1.5) { float a = atan2(p.y, p.z), s = frac(p.x / (2.6 * thick) + a / 3.1416); o.albedo = tint.rgb * (0.45 + 0.9 * sin(3.1416 * s)) * (0.8 + 0.4 * BuiltGrain(q, float3(60, 250, 250), pixel).x); }
        else if (what.w > 0.5) BuiltBark(o, p, q, n, tint.rgb, what.z, what.y, pixel, thick); else BuiltWood(o, p, q, n, tint.rgb, what.z, what.y, pixel, thick, true);
    }
    else [branch] if (what.x < 1.5) BuiltWood(o, p, q, n, tint.rgb, what.z, what.y, pixel, thick, false);
    else [branch] if (what.x < 2.5) { BuiltStraw(o, p, q, n, tint.rgb, what.z, what.y, pixel, part.x, 2.0 * part.z); o.wet = 0.5; }
    else { BuiltMud(o, q, (abs(n.y) > 0.6 ? p.xz : abs(n.x) > 0.6 ? p.yz : p.xy) + 9.0 * what.y, n, tint.rgb, pixel); o.wet = 1.0; }
    return o;
}
#else
// The plaster of a clay house. p, n: in the house's frame; how: light, where it has come off (0.5 the edge), where water runs down, damp from the ground
BuiltSkin BuiltPlaster(float3 p, float3 n, float4 how, float3 tint, float pixel)
{
    BuiltSkin o; o.open = how.x; o.wet = 1.0; o.n = n; o.albedo = tint; float2 uv = n.y > 0.7 || n.y < -0.7 ? p.xz : abs(n.x) > abs(n.z) ? p.zy : p.xy;
    float4 a = BuiltGrain(p, 21.0, pixel), b = BuiltGrain(p + 3.0, 64.0, pixel); float edge = how.y + 0.13 * (a.x - 0.5) + 0.07 * (b.x - 0.5), gone = smoothstep(0.485, 0.515, edge);
    [branch] if (gone > 0.99) { BuiltMud(o, p, uv, n, tint * float3(0.60, 0.57, 0.55), pixel); o.open *= lerp(0.45, 0.85, smoothstep(0.50, 0.66, edge)); }
    else
    {
        float4 wide = BuiltGrain(p + 1.0, 1.1, pixel), blot = BuiltGrain(p + 5.0, 4.2, pixel), hand = BuiltGrain(p + float3(0.0, 0.35 * p.x, 0.0), float3(5.0, 13.0, 5.0), pixel), grit = BuiltGrain(p, 150.0, pixel); float2 s = BuiltChaff(uv, pixel);
        float3 c = tint * (0.60 + 0.38 * wide.x + 0.26 * blot.x + 0.10 * a.x + 0.10 * grit.x); c = lerp(c, c * float3(1.06, 1.0, 0.90), blot.x); c = lerp(c, float3(0.52, 0.42, 0.25) * (0.6 + 0.6 * s.y), 0.55 * s.x);
        // cracks: borders of cells half a metre wide, bent, only here and there
        float2 v = uv * 1.7 + 0.55 * (float2(BuiltGrain(p, 3.1, pixel).x, BuiltGrain(p + 31.0, 3.1, pixel).x) - 0.5) + 0.045 * (float2(a.x, b.x) - 0.5), i = floor(v), f = v - i, mr = 0.0; float m1 = 9.0, m2 = 9.0; float2 best = 0.0; int x, y;
        [unroll] for (y = -1; y <= 1; y++) [unroll] for (x = -1; x <= 1; x++) { float2 g = float2(x, y), h = float2(BuiltHash(float3(i + g, 1.0)), BuiltHash(float3(i + g, 2.0))), r = g + h - f; float d = dot(r, r); if (d < m1) { m1 = d; mr = r; best = g; } }
        [unroll] for (y = -1; y <= 1; y++) [unroll] for (x = -1; x <= 1; x++) { float2 g = best + float2(x, y), h = float2(BuiltHash(float3(i + g, 1.0)), BuiltHash(float3(i + g, 2.0))), r = g + h - f, e = r - mr; if (dot(e, e) > 1e-4) m2 = min(m2, dot(0.5 * (mr + r), normalize(e))); }
        float wideC = 0.0030 * smoothstep(0.54, 0.80, BuiltGrain(p + 17.0, 1.9, pixel).x + 0.25 * saturate(4.0 * (how.y - 0.25))), crack = wideC > 0.0003 ? saturate(1.4 - m2 / 1.7 / max(wideC, 0.7 * pixel)) * saturate(wideC / (0.6 * pixel)) : 0.0;
        float run = BuiltGrain(float3(p.x, p.y * 0.05, p.z), 17.0, pixel).x * 0.65 + 0.35 * BuiltGrain(float3(p.x, p.y * 0.08, p.z) + 5.0, 46.0, pixel).x, stain = how.z * smoothstep(0.62, 0.30, run - 0.32 * how.z); c *= lerp(1.0, float3(0.50, 0.46, 0.44), stain); c = lerp(c, c * float3(0.62, 0.58, 0.55), how.w * smoothstep(0.30, 0.62, blot.x * 0.6 + 0.6 * how.w));
        c *= 1.0 - 0.75 * crack; float lip = smoothstep(0.40, 0.485, edge); c *= 1.0 + 0.16 * lip * (1.0 - gone); o.open *= 1.0 - 0.4 * crack; o.albedo = lerp(c, tint * 0.42, gone); o.n = BuiltLean(n, 0.0065 * hand.yzw + 0.006 * a.yzw * 0.6 + 0.0008 * grit.yzw + 0.0035 * b.yzw * 0.4);
    }
    return o;
}
#endif
#endif
