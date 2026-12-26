using Unity.Burst;
using Unity.Mathematics;
using static Unity.Mathematics.math;

// ErosionNoise.Filter for one point, its height alone: the costly part of the World's ground (WorldData.Plain), 16 cells of noise for each of 7 octaves. Change both together.
// After Rune Skovbo Johansen's erosion filter, (c) 2025, MPL-2.0 (https://mozilla.org/MPL/2.0/): see ErosionNoise.cs.
[BurstCompile]
public static unsafe class ErosionFast
{
    // Laid out as ErosionParams
    struct Params { public float scale, strength, gullyWeight, detail; public float4 rounding, onset; public float2 assumedSlope; public float cellScale; public int octaves; public float gain, lacunarity, normalization; }
    public const int Bytes = 4 * 19;
    // Without Burst the plain C# is faster
    public static readonly bool On = Ask(); static bool Ask() { try { return BurstCompiler.IsEnabled; } catch { return false; } }

    // height, slopeX, slopeZ: the land it works on. What it adds to the height
    public static float Height<T>(float x, float z, float height, float slopeX, float slopeZ, float fadeTarget, ref T p, uint seed, float filterWidth) where T : unmanaged
    {
        if (sizeof(T) != Bytes) throw new System.ArgumentException("not laid out as ErosionParams"); fixed (T* q = &p) return Filter(x, z, height, slopeX, slopeZ, fadeTarget, (Params*)q, seed, filterWidth);
    }

    static float PowInv(float t, float power) => 1f - pow(1f - saturate(t), power);
    static float EaseOut(float t) { float v = 1f - saturate(t); return 1f - v * v; }
    static float SmoothStart(float t, float s) => t >= s ? t - 0.5f * s : 0.5f * t * t / s;
    static float Fade(float width, float size) { if (width <= 0f || size <= 0f) return 1f; float t = saturate((width / size - 0.3f) / 0.9f); return 1f - t * t * (3f - 2f * t); }      // TerrainNoise.DetailFade

    [BurstCompile(CompileSynchronously = true)]
    static float Filter(float wx, float wz, float height, float slopeX, float slopeZ, float fadeTarget, Params* q, uint seed, float filterWidth)
    {
        Params p = *q; float added = 0f, strength = p.strength * p.scale, freq = 1f / (p.scale * p.cellScale), wavelength = p.scale, roundingMult = 1f; fadeTarget = clamp(fadeTarget, -1f, 1f);
        float slope = max(sqrt(slopeX * slopeX + slopeZ * slopeZ), 1e-10f), rounding = lerp(p.rounding.y, p.rounding.x, saturate(fadeTarget + 0.5f)) * p.rounding.z, mask = EaseOut(SmoothStart(slope * p.onset.x, rounding * p.onset.x));
        float gx = lerp(slopeX, slopeX / slope * p.assumedSlope.x, p.assumedSlope.y), gz = lerp(slopeZ, slopeZ / slope * p.assumedSlope.x, p.assumedSlope.y);
        for (int o = 0; o < p.octaves; o++)
        {
            float w = Fade(filterWidth, wavelength); if (w <= 0f) break; float gl = sqrt(gx * gx + gz * gz), nx = gl > 1e-10f ? gx / gl : 0f, nz = gl > 1e-10f ? gz / gl : 0f;
            // ErosionNoise.Phacelle: four cells at a time
            float px = wx * freq, pz = wz * freq, ix = floor(px), iz = floor(pz), fx = px - ix, fz = pz - iz, sideX = -nz * p.cellScale * 6.2831853071795864f, sideY = nx * p.cellScale * 6.2831853071795864f; uint4 cy = (uint4)((int)iz + int4(-1, 0, 1, 2)); float4 c = 0f, s = 0f, all = 0f;
            for (int i = -1; i <= 2; i++)
            {
                uint4 h = (uint)((int)ix + i) * 374761393u + cy * 668265263u + seed * 2246822519u; h = (h ^ (h >> 13)) * 1274126177u; h ^= h >> 16;
                float4 vx = fx - i - ((float4)(h & 0xFFFFu) / 65536f - 0.5f), vy = fz - float4(-1f, 0f, 1f, 2f) - ((float4)(h >> 16) / 65536f - 0.5f), weight = max(0f, exp(-2f * (vx * vx + vy * vy)) - 0.01111f); all += weight;
                sincos(vx * sideX + vy * sideY + 0.25f * 6.2831853071795864f, out float4 sn, out float4 cs); c += cs * weight; s += sn * weight;
            }
            float sum = csum(all), ic = csum(c) / sum, si = csum(s) / sum, m = max(1f - p.normalization, sqrt(ic * ic + si * si)); ic /= m; si /= m;
            sideX *= -freq; sideY *= -freq; float sloping = abs(si), sg = sign(si); gx += sg * sideX * strength * p.gullyWeight; gz += sg * sideY * strength * p.gullyWeight;
            fadeTarget = lerp(fadeTarget, ic * p.gullyWeight, mask); added += fadeTarget * strength * w;
            float round = lerp(p.rounding.y, p.rounding.x, saturate(ic + 0.5f)) * roundingMult; mask = PowInv(mask, p.detail) * EaseOut(SmoothStart(sloping * p.onset.y, round * p.onset.y));
            strength *= p.gain; freq *= p.lacunarity; wavelength /= p.lacunarity; roundingMult *= p.rounding.w;
        }
        return added;
    }
}
