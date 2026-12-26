// Noise and earth shared by GroundCover, GroundClods and GroundPatch. No textures.
#ifndef GROUND_LOOK_INCLUDED
#define GROUND_LOOK_INCLUDED

float GroundHash(float2 p) { uint2 q = asuint(int2(floor(p))); uint h = q.x * 374761393u + q.y * 668265263u; h = (h ^ (h >> 13)) * 1274126177u; return ((h ^ (h >> 16)) & 0xFFFFFFu) / 16777216.0; }
// value 0..1 and its slope
float3 GroundNoiseD(float2 p)
{
    float2 i = floor(p), f = p - i, w = f * f * (3.0 - 2.0 * f), dw = 6.0 * f * (1.0 - f); float a = GroundHash(i), b = GroundHash(i + float2(1, 0)), c = GroundHash(i + float2(0, 1)), d = GroundHash(i + float2(1, 1));
    return float3(lerp(lerp(a, b, w.x), lerp(c, d, w.x), w.y), dw.x * lerp(b - a, d - c, w.y), dw.y * lerp(c - a, d - b, w.x));
}
float GroundNoise(float2 p) { return GroundNoiseD(p).x; }

// Crumbly earth: a height (m) with its slope; coarse to fine, each size only while a pixel can show it. pixel: metres a pixel covers
float3 GroundCrumbs(float2 p, float pixel)
{
    float3 h = 0; float2 q = p; float size = 0.32, high = 0.022;
    for (int i = 0; i < 4; i++) { float show = saturate(size / max(3.0 * pixel, 1e-5) - 0.6); if (show <= 0.0) break; float3 n = GroundNoiseD(q / size + 13.7 * i); float r = abs(2.0 * n.x - 1.0); h += show * high * float3(1.0 - r, -sign(2.0 * n.x - 1.0) * 2.0 * n.yz / size); size *= 0.42; high *= 0.45; q = float2(0.8 * q.x - 0.6 * q.y, 0.6 * q.x + 0.8 * q.y); h.yz = float2(0.8 * h.y - 0.6 * h.z, 0.6 * h.y + 0.8 * h.z); }
    return h;
}

// Single grains, at most one a cell and never over its edge, so one look is enough. many: how many cells have one, 0..1; away: where shadows fall, for a height of 1. Into g: x a grain is
// here, yz the way it leans, w shadow; mean: what they cover on the whole where they are too small to be seen
void GroundGrains(float2 p, float size, float many, float2 away, float pixel, inout float4 g, inout float mean)
{
    float show = saturate(size / (5.0 * pixel) - 0.6); mean = max(mean, 0.14 * many * (1.0 - show)); [branch] if (show <= 0.0 || many <= 0.0) return;
    float2 q = p / size, c = floor(q); float h = GroundHash(c); [branch] if (h >= many) return;
    float a = GroundHash(c + 37.0), r = lerp(0.11, 0.24, a * a); float2 d = q - c - 0.5 - (0.5 - 2.0 * r) * (2.0 * float2(GroundHash(c + 91.0), GroundHash(c + 53.0)) - 1.0); d += 0.2 * r * sin(q.yx * 19.0 + 40.0 * a); d = float2(d.x * (0.8 + 0.4 * a), d.y * (1.2 - 0.4 * a));
    float l = length(d), in_ = saturate((r - l) * size / pixel + 0.5) * show; float2 e = d - away * r * 0.75; float under = saturate(1.6 - 1.5 * length(e) / r) * show; if (in_ > g.x) g.xyz = float3(in_, -d / r * 0.9); g.w = max(g.w, under);
}

// Pebbles lying in it: x how much of one is here 0..1, y which one, zw the way it leans
float4 GroundPebbles(float2 p, float size)
{
    p /= size; float2 c = floor(p); float4 o = 0; float best = 1.0;
    [unroll] for (int y = -1; y <= 1; y++) [unroll] for (int x = -1; x <= 1; x++) { float2 k = c + float2(x, y), at = k + 0.2 + 0.6 * float2(GroundHash(k), GroundHash(k + 91.0)), d = p - at; float r = lerp(0.18, 0.5, GroundHash(k + 37.0)), l = length(d) / r; if (l < best) { best = l; o = float4(1.0, GroundHash(k + 7.0), d / r); } }
    o.x = saturate((1.0 - best) * 5.0); return o;
}
#endif
