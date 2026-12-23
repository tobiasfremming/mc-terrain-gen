using Unity.Burst;
using Unity.Mathematics;
using static Unity.Mathematics.math;

// The two costly patterns of CaveNetwork.cs: its split value noise, summed over octaves, and the rock blocks. One call per point.
[BurstCompile]
public static unsafe class CaveNoiseFast
{
    struct Channel { public int ix, iy, iz; public float fx, fy, fz, k, pad; }   // laid out as CaveNoiseGpu
    static uint4 Hash(uint4 x, uint4 y, uint seed) { uint4 h = x * 374761393u + y * 668265263u + seed * 2246822519u; h = (h ^ (h >> 13)) * 1274126177u; return h ^ (h >> 16); }
    static float Noise(int3 at, float3 f, uint seed)
    {
        float3 fl = floor(f), t = f - fl, u = t * t * (3f - 2f * t); int3 c = at + (int3)fl; uint4 x = (uint4)(c.x + int4(0, 1, 0, 1)), y = (uint4)(c.y + c.z * 157 + int4(0, 0, 1, 1));
        float4 a = (float4)Hash(x, y, seed) * (1f / 4294967296f), b = (float4)Hash(x, y + 157u, seed) * (1f / 4294967296f), e = lerp(a, b, u.z); float2 g = lerp(e.xz, e.yw, u.x); return lerp(g.x, g.y, u.y);
    }
    // weights: of the octaves, their fade included. ridge: the octave with sharp rims, -1 = none.
    public static float Sum<T>(T[] channels, int first, UnityEngine.Vector4 weights, int octaves, UnityEngine.Vector3 p, uint seed, int ridge) where T : unmanaged
    { fixed (T* c = channels) return Sums((Channel*)c + first, (float*)&weights, octaves, p.x, p.y, p.z, seed, ridge); }
    // Three of them, of two octaves each: channels first .. first + 5; the seeds 17 apart.
    public static UnityEngine.Vector3 Warp<T>(T[] channels, int first, float a0, float a1, float b0, float b1, float c0, float c1, UnityEngine.Vector3 p, uint seed) where T : unmanaged
    { float* w = stackalloc float[6] { a0, a1, b0, b1, c0, c1 }; float3 o; fixed (T* c = channels) Warps((Channel*)c + first, w, p.x, p.y, p.z, seed, &o); return new UnityEngine.Vector3(o.x, o.y, o.z); }
    [BurstCompile] static void Warps(Channel* ch, float* w, float x, float y, float z, uint seed, float3* o) { for (int i = 0; i < 3; i++) (*o)[i] = Sums(ch + 2 * i, w + 2 * i, 2, x, y, z, seed + 17u * (uint)i, -1); }
    [BurstCompile] static float Sums(Channel* ch, float* weights, int octaves, float x, float y, float z, uint seed, int ridge)
    {
        float s = 0f; float3 p = float3(x, y, z);
        for (int o = 0; o < octaves; o++)
        {
            if (weights[o] <= 0f) continue; Channel c = ch[o]; float n = 2f * Noise(int3(c.ix, c.iy, c.iz), float3(c.fx, c.fy, c.fz) + p * c.k, seed + (uint)(o * 131)) - 1f;
            if (o == ridge) n = 1.6f - 2f * sqrt(n * n + 0.09f); s += weights[o] * n;
        }
        return s;
    }

    static void Features(int3 k, int3 mid, float3 f, uint seed, float* rx, float* ry, float* rz)
    {
        for (int i = 0; i < 27; i++)
        {
            int cx = mid.x + i % 3 - 1, cy = mid.y + i / 3 % 3 - 1, cz = mid.z + i / 9 - 1; uint h = (uint)(k.x + cx) * 374761393u + (uint)(k.y + cy + (k.z + cz) * 157) * 668265263u + seed * 2246822519u; h = (h ^ (h >> 13)) * 1274126177u; h ^= h >> 16;
            rx[i] = cx + 0.5f + 0.7f * ((h & 1023u) * (1f / 1023f) - 0.5f) - f.x; ry[i] = cy + 0.5f + 0.7f * ((h >> 10 & 1023u) * (1f / 1023f) - 0.5f) - f.y; rz[i] = cz + 0.5f + 0.7f * ((h >> 20 & 1023u) * (1f / 1023f) - 0.5f) - f.z;
        }
    }
    // kx..: the rock cell, fx..: the place in it; edge: rockCell / rockBevel.
    [BurstCompile] public static float Rock(int kx, int ky, int kz, float fx, float fy, float fz, uint seed, float edge)
    {
        float* rx = stackalloc float[28], ry = stackalloc float[28], rz = stackalloc float[28]; int3 k = int3(kx, ky, kz); float3 f = float3(fx, fy, fz); Features(k, 0, f, seed, rx, ry, rz);
        float best = 1e9f; int at = 0; for (int i = 0; i < 27; i++) { float d2 = rx[i] * rx[i] + ry[i] * ry[i] + rz[i] * rz[i]; if (d2 < best) { best = d2; at = i; } }
        int3 mid = int3(at % 3 - 1, at / 3 % 3 - 1, at / 9 - 1); float3 mr = float3(rx[at], ry[at], rz[at]); if (at != 13) Features(k, mid, f, seed, rx, ry, rz);
        float e = 1e9f;
        for (int i = 0; i < 27; i++)
        {
            float dx = rx[i] - mr.x, dy = ry[i] - mr.y, dz = rz[i] - mr.z, l2 = dx * dx + dy * dy + dz * dz;
            float to = (0.5f * (mr.x + rx[i]) * dx + 0.5f * (mr.y + ry[i]) * dy + 0.5f * (mr.z + rz[i]) * dz) / sqrt(max(l2, 1e-6f)); e = min(e, select(1e9f, to, l2 > 1e-6f & i != 13));
        }
        float c = saturate(e * edge); uint h2 = Hash((uint)(k.x + mid.x), (uint)(k.y + mid.y + (k.z + mid.z) * 157), seed + 1u).x; float3 g = float3(h2 & 1023u, h2 >> 10 & 1023u, h2 >> 20 & 1023u) * (1f / 1023f);
        float tilt = clamp(-dot(mr, 2f * g - 1f), -1f, 1f), u = c * (0.6f + 0.4f * ((h2 >> 30) * (1f / 3f)) + 0.3f * tilt); return clamp(u * 1.5384616f - 1f, -1f, 1f);
    }
}
