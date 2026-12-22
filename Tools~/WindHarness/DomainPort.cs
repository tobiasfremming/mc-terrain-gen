using System;
using System.Threading.Tasks;
using UnityEngine;

// A CPU stand-in for the World Domain simulation (WorldDomain.compute, Buffers A, B and D), so wind maps can be drawn offline. Same formulas, but
// the noise hash is sin(large) and differs between GPU and CPU, and the climate runs fewer frames: a similar world, not the user's.
public static class DomainPort
{
    const float Sea = 0.67f, Scale = 1.75f;

    static Vector2 Hash(float x, float y)
    {
        float a = x * 128.1f + y * 351.7f, b = x * 269.5f + y * 183.3f;
        float f = MathF.Sin(a) * 43758.5453f, g = MathF.Sin(b) * 43758.5453f;
        return new Vector2(-1f + 2f * (f - MathF.Floor(f)), -1f + 2f * (g - MathF.Floor(g)));
    }

    static float Perlin(float x, float y)
    {
        float fx = MathF.Floor(x), fy = MathF.Floor(y), cx = MathF.Ceiling(x), cy = MathF.Ceiling(y);
        float D(float a, float b) { var h = Hash(a, b); return h.x * (x - a) + h.y * (y - b); }
        float tx = x - fx, ty = y - fy;
        float lo = D(fx, fy) + (D(cx, fy) - D(fx, fy)) * tx, hi = D(fx, cy) + (D(cx, cy) - D(fx, cy)) * tx;
        return lo + (hi - lo) * ty;
    }

    static float Octave(float x, float y, int oct, float freq, float pers)
    {
        float total = 0f, max = 0f, amp = 1f;
        for (int i = 0; i < oct; i++) { total += Perlin(x * freq, y * freq) * amp; max += amp; amp *= pers; freq *= 2.25f; }
        return total / max + 0.63f;
    }

    static float Fbm(float x, float y) => Octave(x, y, 6, 2f, 0.5f);
    static float Fbm(Vector2 p) => Fbm(p.x, p.y);
    static float SS(float a, float b, float x) { float t = Math.Clamp((x - a) / (b - a), 0f, 1f); return t * t * (3f - 2f * t); }

    public static WindMapData Make(int w = 800, int h = 450, int frames = 120)
    {
        int n = w * h; float aspect = (float)w / h;
        var d = new WindMapData { width = w, height = h, seaLevel = Sea, worldScale = Scale, maxCoastDistance = 0.35f,
            elevation = new float[n], coast = new float[n], pressure = new float[n], temperature = new float[n], precipitation = new float[n], vapour = new float[n] };
        var raw = new float[n];
        Parallel.For(0, h, j =>
        {
            for (int i = 0; i < w; i++)
            {
                float sv = (j + 0.5f) / h; var uv = new Vector2((i + 0.5f) / w * Scale * aspect, sv * Scale);
                var hp = new Vector2(Fbm(uv), Fbm(uv + new Vector2(2, 4)));
                var gp = new Vector2(Fbm(uv + hp + new Vector2(2, 6)), Fbm(uv + hp + new Vector2(0.2f, 0.6f)));
                float e = d.elevation[j * w + i] = Fbm(uv + new Vector2(-0.1f, -0.1f) + gp);
                float lat = MathF.Abs(sv * 2f - 1f);
                float land = SS(Sea - 0.025f, Sea + 0.025f, e), contrast = -0.28f + 0.53f * SS(0.15f, 0.78f, lat);
                float regional = Octave(uv.x * 0.75f + 19.5f, uv.y * 0.75f + 81.3f, 2, 1f, 0.4f) - 0.63f;
                raw[j * w + i] = Math.Clamp(0.5f - 0.17f * MathF.Cos(3f * MathF.PI * lat) + (land - 0.5f) * contrast + 0.42f * regional, 0f, 1f);
            }
        });
        var su = 1f / (aspect * Scale); var sv2 = 1f / Scale;
        Parallel.For(0, h, j =>
        {
            for (int i = 0; i < w; i++)
            {
                var uv = new Vector2((i + 0.5f) / w, (j + 0.5f) / h); int c = j * w + i;
                float ps = raw[c], ws = 1f;
                for (int k = 0; k < 32; k++)
                {
                    float a = k * 2.39996323f, r = MathF.Sqrt((k + 0.5f) / 32f), q = MathF.Exp(-2f * r * r);
                    ps += d.Bilinear(raw, uv + new Vector2(MathF.Cos(a) * r * su, MathF.Sin(a) * r * sv2) * 0.2f) * q; ws += q;
                }
                d.pressure[c] = ps / ws;
                bool ocean = d.elevation[c] < Sea; float near = 1f;
                for (int ring = 1; ring <= 10 && near == 1f; ring++)
                {
                    float rad = 0.35f * ring * ring / 100f;
                    for (int k = 0; k < 12; k++)
                    {
                        float a = 2f * MathF.PI * k / 12f + ring * 0.19f; var dir = new Vector2(MathF.Cos(a) * su, MathF.Sin(a) * sv2);
                        var q = uv + dir * rad;
                        if (q.x < 0 || q.y < 0 || q.x > 1 || q.y > 1 || d.Bilinear(d.elevation, q) < Sea == ocean) continue;
                        float lo = 0f, hi = rad;
                        for (int b = 0; b < 4; b++) { float mid = 0.5f * (lo + hi); if (d.Bilinear(d.elevation, uv + dir * mid) < Sea == ocean) lo = mid; else hi = mid; }
                        near = MathF.Min(near, hi / 0.35f);
                    }
                }
                d.coast[c] = near;
                float lat = MathF.Abs(uv.y * 2f - 1f), e = d.elevation[c], px = uv.x / su, py = uv.y / sv2;
                float mount = Math.Clamp(MathF.Max(e - Sea, 0f) / 0.25f, 0f, 1f), depth = Math.Clamp(MathF.Max(Sea - e, 0f) / 0.3f, 0f, 1f);
                d.temperature[c] = Math.Clamp(1f - 0.8f * MathF.Pow(lat, 1.2f) - mount * mount * mount * 0.85f - (ocean ? 0.3f : 0f) - depth * depth * 0.6f
                    + (Fbm(px * 0.45f + 17.2f, py * 0.45f + 83.1f) - 0.63f) * 0.45f, 0f, 1f);
                float G(float x, float s) => MathF.Exp(-(x / s) * (x / s));
                float rain = 0.28f + G(lat, 0.24f) * 0.27f - G(lat - 0.34f, 0.14f) * 0.18f + G(lat - 0.65f, 0.2f) * 0.1f
                    + (ocean ? 1f : MathF.Exp(-near * 3.5f)) * 0.3f + (Fbm(px * 0.65f + 61.2f, py * 0.65f + 19.7f) - 0.63f) * 1.25f;
                d.precipitation[c] = Math.Clamp(rain * (1f - 0.35f * SS(0.75f, 1f, lat)), 0f, 1f);
                d.vapour[c] = ocean ? 0.9f : 0.15f + 0.6f * d.precipitation[c];
            }
        });
        return d;
    }
}
