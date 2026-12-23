// Prints in the sand (Scripts/Snow/SandField.cs) for the snow that lies on them: SnowField.compute and SnowTerrain.shader. The wide map only: snow rounds off what is finer. No sampler.
#ifndef MC_SAND_UNDER_SNOW_INCLUDED
#define MC_SAND_UNDER_SNOW_INCLUDED

Texture2D<float> _SandWide, _SandWears;
float4 _SandOrigin, _SandViewer, _SandWideAt;       // SandPrints.hlsl; _SandWideAt.z 0: no prints anywhere

// Of the ground's height there: x how much higher the sand is (m), yz how it rises. far 0: as far as the map is done; 1: fading out with the distance, as the sand does
float3 SandUnderSnow(float2 xz, float far)
{
    float3 a = 0.0; float2 p = xz - _SandOrigin.xz; float away = distance(p, _SandViewer.xz), much = saturate((_SandWideAt.z - away) / max(lerp(0.5, _SandWideAt.w, far), 0.01));
    [branch] if (_SandWideAt.z > 0.0 && much > 0.0)
    {
        float2 t = p / _SandWideAt.x - 0.5, f = frac(t), g = 1.0 - f; int2 i = (int2)floor(t); int last = (int)_SandWideAt.y - 1;
        float2 w0 = g * g * g / 6.0, w3 = f * f * f / 6.0, w1 = 2.0 / 3.0 - f * f * (1.0 - 0.5 * f), w2 = 1.0 - w0 - w1 - w3, d0 = -0.5 * g * g, d3 = 0.5 * f * f, d1 = f * (1.5 * f - 2.0), d2 = -d0 - d1 - d3;
        float4 wx = float4(w0.x, w1.x, w2.x, w3.x), wy = float4(w0.y, w1.y, w2.y, w3.y), dx = float4(d0.x, d1.x, d2.x, d3.x), dy = float4(d0.y, d1.y, d2.y, d3.y);
        [unroll] for (int y = 0; y < 4; y++) [unroll] for (int x = 0; x < 4; x++) a += float3(wx[x] * wy[y], dx[x] * wy[y], wx[x] * dy[y]) * _SandWide.Load(int3((i + int2(x, y) - 1) & last, 0));
        // what the wind has left of it: a value every 2 m, 32 of them, repeating
        float2 q = 0.5 * p, c = floor(q); q -= c; int2 u = (int2)c & 31, v = (u + 1) & 31;
        float wears = lerp(lerp(_SandWears.Load(int3(u, 0)), _SandWears.Load(int3(v.x, u.y, 0)), q.x), lerp(_SandWears.Load(int3(u.x, v.y, 0)), _SandWears.Load(int3(v, 0)), q.x), q.y);
        a = float3(a.x, a.yz / _SandWideAt.x) * (much * exp(-wears * _SandViewer.y));
    }
    return a;
}
// How much of that shape so much snow (m) still has: it lies deeper in a hollow and thinner on a wall by the rest
float SandThrough(float deep) { return 0.8 / (1.0 + 20.0 * max(deep, 0.0)); }
#endif
