#ifndef MC_ROCK_LAYERS_GPU_INCLUDED
#define MC_ROCK_LAYERS_GPU_INCLUDED
// The same as Scripts/Terrain/RockLayers.cs, line by line: change both. RockLayersGpuTests compares them.
#include "TerrainNoiseGPU.hlsl"
struct RockLook { uint seed; float big, push, tall, thick, vary, reach, soft, block, crack, deep, bend; float2 dip; float chip; };

float RL_S(float a, float b, float v) { v = saturate((v - a) / (b - a)); return v * v * (3.0 - 2.0 * v); }
float RL_U(int a, int b, uint c) { return float(MC_Hash((uint)a, (uint)b, c) >> 8) * (1.0 / 16777216.0); }

float4 RL_Corner(int3 i, int3 o, float3 q, uint seed, out uint h)
{
    int3 c = i + o; h = MC_Hash((uint)c.x, (uint)c.y * 7919u + (uint)c.z, seed);
    float3 d = q - (float3)i - (float3)o - 0.1 - 0.8 * float3(h & 255u, (h >> 8) & 255u, (h >> 16) & 255u) / 255.0; return float4(d, dot(d, d));
}
// Worley cells (F2 - F1), each a flat face of its own height and slant
float RL_Cells(float3 q, uint seed, float soft, float groove)
{
    int3 i = (int3)floor(q); float f1 = 9.0, f2 = 9.0; int n; uint h;
    [loop] for (n = 0; n < 27; n++) { float d = RL_Corner(i, int3(n % 3, (n / 3) % 3, n / 9) - 1, q, seed, h).w; f2 = d < f1 ? f1 : min(f2, d); f1 = min(f1, d); }
    f1 = sqrt(f1); float sum = 0.0, all = 0.0, reach = f1 + 2.0 * soft, r2 = min(reach * reach, 2.5);
    [loop] for (n = 0; n < 27; n++)
    {
        float4 d = RL_Corner(i, int3(n % 3, (n / 3) % 3, n / 9) - 1, q, seed, h);
        [branch] if (d.w < r2)
        {
            uint g = h * 2654435769u; float v = 0.7 * (float(h >> 24) / 255.0 - 0.5) + 0.9 * dot(d.xyz, float3(g & 255u, (g >> 8) & 255u, (g >> 16) & 255u) / 255.0 - 0.5);
            float w = 1.0 - (sqrt(d.w) - f1) / (2.0 * soft); w *= w; sum += w * v; all += w;
        }
    }
    float t = saturate(0.5 * (sqrt(f2) - f1) / soft); return (all > 0.0 ? sum / all : 0.0) - groove * (1.0 - t) * (1.0 - t);
}

// The shape from great to small: see RockLayers.Blocks
float RL_Blocks(float3 p, float size, float push, float tall, int levels, uint seed, float spacing)
{
    float broken = RL_S(-0.12, 0.28, MC_Fbm3(p.x / (1.3 * size), p.y / (1.8 * size), p.z / (1.3 * size), 2, seed + 9u, 0.0)), o = 0.0;
    [loop] for (int n = 0; n < levels; n++)
    {
        float fade = RL_S(size, 0.35 * size, spacing) * (n < 2 ? 1.0 : lerp(0.12, 1.0, broken)); if (fade <= 0.0) break;
        float c = cos(1.1 * n), v = sin(1.1 * n), warp = 0.12 * size * MC_Fbm(p.x / size + p.y / (size * tall), p.z / size, 2, seed + 7u, 0.0);
        o += fade * push * RL_Cells(float3((c * p.x + v * p.z + warp) / size, p.y / (size * tall), (c * p.z - v * p.x - warp) / size), seed + (uint)n * 101u, 0.12, n == 0 ? 0.3 : 0.14);
        size *= 0.37; push *= 0.42; tall = lerp(tall, 1.0, 0.35);
    }
    return o;
}

int RL_Bed(float t, RockLook l, out float low, out float high)
{
    int g = (int)floor(t / 5.0), i = 0; float at = t - g * 5, a = RL_U(g, 7, l.seed), from = 0.0, to = 5.0; int n = a < 0.28 * l.vary ? 1 : 2 + (int)(a * a * l.vary * 5.9);
    [loop] for (i = 0; i < 8; i++) { to = i == n - 1 ? 5.0 : (i + 1 + 0.75 * l.vary * (RL_U(g * 8 + i, 8, l.seed) - 0.5)) * 5.0 / n; if (at < to || i == n - 1) break; from = to; }
    low = g * 5 + from; high = g * 5 + to; return g * 8 + i;
}
float RL_One(int k, float x, float y, float z, RockLook l, float spacing, out float gap)
{
    float a = RL_U(k, 1, l.seed), b = RL_U(k, 2, l.seed); bool soft = a < l.soft; float o = soft ? -l.reach * (0.45 + 0.55 * b) : l.reach * (0.75 * b - 0.05), size = l.block * (0.7 + 0.7 * RL_U(k, 3, l.seed)), shape = 0.0;
    [branch] if (l.push > 0.0 && spacing < l.big) { float sx = 0.16 * l.big * (RL_U(k, 31, l.seed) - 0.5), sz = 0.16 * l.big * (RL_U(k, 32, l.seed) - 0.5); shape = l.push * RL_S(l.big, 0.35 * l.big, spacing) * RL_Cells(float3((x + sx) / l.big, y / (l.big * l.tall), (z + sz) / l.big), l.seed + 61u, 0.16, 0.35); }
    gap = 9.0; [branch] if (spacing > 3.0 * l.thick) return shape;
    int g = RL_U(k, 4, l.seed) < 0.55 ? k - (k & 1) : k; float2 u = float2(x, z) / size + 9.7 * float2(RL_U(g, 5, l.seed), RL_U(g, 6, l.seed)); int2 i = (int2)floor(u), p1 = 0, p2 = 0; float f1 = 9.0, f2 = 9.0;
    [loop] for (int n = 0; n < 9; n++) { int2 c = i + int2(n % 3, n / 3) - 1; uint h = MC_Hash((uint)c.x, (uint)c.y, l.seed * 31u + (uint)g); float2 e = (float2)c + 0.12 + 0.76 * float2(h & 1023u, (h >> 10) & 1023u) / 1023.0 - u; float d = dot(e, e); if (d < f1) { f2 = f1; p2 = p1; f1 = d; p1 = c; } else if (d < f2) { f2 = d; p2 = c; } }
    float open = saturate(2.2 * RL_U(p2.x + p1.x, p2.y + p1.y, l.seed + 77u) - 0.95); gap = 0.55 * size * (sqrt(f2) - sqrt(f1)); float near = gap; gap += 3.0 * (1.0 - saturate(4.0 * open)); float wide = max(l.crack, 0.9 * spacing), fade = RL_S(1.2 * l.block, 0.4 * l.block, spacing);
    return shape + o + fade * (0.28 * l.reach * (RL_U(p1.x, p1.y, l.seed + (uint)g * 7u) - 0.5) * 2.0 * RL_S(0.0, 1.6 * wide, near) - l.deep * open * (soft ? 0.4 : 1.0) * RL_S(wide, 0.0, near));
}
// How far the rock stands out in layers and blocks: see RockLayers.Out
float RL_Out(float3 p, RockLook l, float spacing)
{
    float bx = 0.0, bz = 0.0, by = 0.0; [branch] if (l.bend > 0.0) { float f = 0.11; bx = l.bend * MC_Fbm(p.y * f + 31.0, p.z * f + p.x * 0.03, 2, l.seed + 11u, 0.0); bz = l.bend * MC_Fbm(p.x * f + p.y * 0.05, p.y * f - 17.0, 2, l.seed + 12u, 0.0); by = 0.6 * l.bend * MC_Fbm(p.x * 0.07, p.z * 0.07, 2, l.seed + 13u, 0.0); }
    float t = (p.y + by - p.x * l.dip.x - p.z * l.dip.y) / l.thick, low, high, lo, hi, gap, g2; int k = RL_Bed(t, l, low, high);
    float down = (t - low) * l.thick, up = (high - t) * l.thick, soften = max(0.12, 0.8 * spacing), x = p.x + bx, z = p.z + bz, own = RL_One(k, x, p.y, z, l, spacing, gap), o = own, side = min(down, up);
    [branch] if (side < soften) o = lerp(0.5 * (own + RL_One(RL_Bed(down < up ? low - 0.01 : high + 0.01, l, lo, hi), x, p.y, z, l, spacing, g2)), own, side / soften);
    float edge = min(gap, side), rough = spacing < 0.9 ? MC_Fbm(p.x * 1.3 + p.y * 0.9, p.z * 1.3 - p.y * 0.8, 3, l.seed + 14u, 0.0) : 0.0, chip = l.chip * (1.0 + 1.6 * rough);
    [branch] if (chip > 0.05 && chip > 0.5 * spacing) o -= 0.8 * max(0.0, chip * (1.3 + 1.4 * RL_Cells(p / 0.8, l.seed + 15u, 0.1, 0.0)) - edge);
    return o + 0.16 * l.chip * rough;
}
// Fallen blocks lying on the ground: RockForm.Stones
float RL_Stones(float3 p, float g, float size, float share, uint s0)
{
    if (g > 0.6 * size || share <= 0.0) return g; float o = g; int i = (int)floor(p.x / size), j = (int)floor(p.z / size);
    [loop] for (int n = 0; n < 9; n++)
    {
        int a = i + n % 3 - 1, b = j + n / 3 - 1; uint h = MC_Hash((uint)a, (uint)b, s0), k = h * 2654435769u;
        [branch] if (float(k >> 24) / 255.0 <= share)
        {
            float r0 = float((h >> 16) & 255u) / 255.0, r = size * (0.10 + 0.26 * r0 * r0 * r0), dx = p.x - (a + 0.2 + 0.6 * float(h & 255u) / 255.0) * size, dz = p.z - (b + 0.2 + 0.6 * float((h >> 8) & 255u) / 255.0) * size, dy = g - 0.25 * r;
            float an = 6.28 * float(k & 255u) / 255.0, c = cos(an), v = sin(an), x = c * dx + v * dz, z = c * dz - v * dx, t = 0.9 * (float((k >> 8) & 255u) / 255.0 - 0.5), y = dy - t * x; x += t * dy;
            float q = max(max(abs(x) - r, abs(y) - 0.62 * r), max(abs(z) - 0.8 * r, (abs(x) + abs(y) + abs(z)) * 0.62 - r * 0.98)); o = min(o, 0.8 * q);
        }
    }
    return o;
}
#endif
