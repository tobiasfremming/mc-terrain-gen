// The height of the saved world at a place, in map metres (x east, z north, from the south-west corner), with the valleys that are finer than its 75 m cells.
// Mirrored by WorldData.Height (Scripts/WorldLab/WorldData.cs): change both.
#ifndef MC_WORLD_HEIGHT_INCLUDED
#define MC_WORLD_HEIGHT_INCLUDED
#include "../Compute/ErosionNoiseGPU.hlsl"

Texture2D<float> _WorldHeight;      // 0..1 of _WorldRange
Texture2D<float4> _WorldA;          // rain, temperature, volcanism, sand
Texture2D<float4> _WorldB;          // water, canyon, dolomite, river flow
SamplerState sampler_LinearClamp;
float4 _WorldSize;                  // cells x, z, metres a cell, -
float4 _WorldRange;                 // lowest, highest (m)
float4 _WorldDetail;                // x strength of the fine valleys, y of the bumps

// height and its slope; a cubic B-spline, so slopes have no edges at the cells
float3 WorldBase(float2 m)
{
    float2 t = m / _WorldSize.z - 0.5, i = floor(t), f = t - i, f2 = f * f, f3 = f2 * f, g = 1.0 - f;
    float2 w[4] = { g * g * g / 6.0, (3.0 * f3 - 6.0 * f2 + 4.0) / 6.0, (-3.0 * f3 + 3.0 * f2 + 3.0 * f + 1.0) / 6.0, f3 / 6.0 };
    float2 d[4] = { -0.5 * g * g, 1.5 * f2 - 2.0 * f, -1.5 * f2 + f + 0.5, 0.5 * f2 };
    float3 s = 0.0; int2 last = (int2)_WorldSize.xy - 1;
    for (int b = 0; b < 4; b++)
        for (int a = 0; a < 4; a++)
        {
            float h = _WorldHeight.Load(int3(clamp((int2)i + int2(a - 1, b - 1), 0, last), 0));
            s += h * float3(w[a].x * w[b].y, d[a].x * w[b].y, w[a].x * d[b].y);
        }
    s *= _WorldRange.y - _WorldRange.x; s.x += _WorldRange.x; s.yz /= _WorldSize.z;
    return s;
}

float2 WorldUV(float2 m) { return m / (_WorldSize.xy * _WorldSize.z); }

float WorldHeight(float2 m, int octaves, out float ridge)
{
    float3 b = WorldBase(m); ridge = 0.0;
    float dry = smoothstep(1.0, 15.0, b.x) * (1.0 - saturate(2.0 * _WorldB.SampleLevel(sampler_LinearClamp, WorldUV(m), 0).x)), steep = length(b.yz), h = b.x;
    [branch] if (dry > 0.0)
    {
        MC_ErosionParams p; p.scale = 320.0; p.strength = 0.13; p.gullyWeight = 0.5; p.detail = 1.5; p.rounding = float4(0.1, 0.0, 0.1, 2.0); p.onset = float4(1.25, 1.25, 2.8, 1.5);
        p.assumedSlope = float2(0.7, 0.6); p.cellScale = 0.7; p.octaves = octaves; p.gain = 0.5; p.lacunarity = 2.0; p.normalization = 0.5;
        float4 e = MC_ErosionFilter(m, b, 0.0, p, 7u, 0.0, ridge);
        float k = dry * smoothstep(0.03, 0.35, steep); ridge *= k;
        h += e.x * k * _WorldDetail.x + MC_Fbm(m.x / 60.0, m.y / 60.0, max(octaves - 1, 1), 11u, 0.0) * dry * (0.8 + 2.5 * smoothstep(0.1, 0.5, steep)) * _WorldDetail.y * saturate(octaves - 2.0);
    }
    return h - saturate(-h);      // the sea's floor starts a step below the water
}
#endif
