using System;
using System.Collections.Generic;

namespace WorldBuild
{
    // Extra lake basins along the rivers, for those who want more lakes than the ice left.
    public static class Lakes
    {
        static float S(float a, float b, float x) => Grid.Smooth(a, b, x);

        public static void Carve(World w, WorldSettings s)
        {
            if (s.lakes <= 0) return; int n = w.size.N, W = w.size.W, H = w.size.H; float dx = w.cell; float[] z = w.height; var coast = Grid.Distance(w.outlet, w.size, null); var sites = new List<(float fit, int i)>();
            for (int i = 0; i < n; i++)
            {
                float q = w.flow[i]; if (w.outlet[i] || q < 1.2e6f || q > 6e7f || coast[i] * dx < 3000f) continue; float r = w.ruggedness[i]; if (r < 0.12f || r > 0.9f) continue; int x = i % W, y = i / W;
                sites.Add(((WorldNoise.Hash(x, y, 31 + s.seed) & 0xffff) / 65535f * (0.4f + 0.6f * Math.Max(S(0.5f, 0.3f, w.temperature[i]), S(200f, 900f, z[i]))), i));
            }
            sites.Sort((a, b) => a.fit != b.fit ? b.fit.CompareTo(a.fit) : a.i.CompareTo(b.i)); var shape = WorldNoise.Fbm(w.size, 0, 0, dx, 1300f, 3, 57 + s.seed * 1000); var done = new List<(int x, int z)>();
            foreach (var (_, c) in sites)
            {
                if (done.Count >= s.lakes) break; int cx = c % W, cz = c / W; bool close = false; foreach (var (x, y) in done) close |= Math.Sqrt((x - cx) * (double)(x - cx) + (y - cz) * (double)(y - cz)) * dx < 3800f; if (close) continue;
                uint h = WorldNoise.Hash(cx, cz, 77 + s.seed); float half = 500f + 900f * ((h & 255) / 255f), deep = 12f + 45f * ((h >> 8 & 255) / 255f); int e = c; while (w.receiver[e] >= 0 && Math.Sqrt(Math.Pow(e % W - cx, 2) + Math.Pow(e / W - cz, 2)) * dx < half * 1.15f) e = w.receiver[e];
                if (w.outlet[e] || z[c] - z[e] > 150f) continue; double ux = e % W - cx, uz = e / W - cz, l = Math.Sqrt(ux * ux + uz * uz); if (l < 1) continue; ux /= l; uz /= l; done.Add((cx, cz)); float level = z[e]; int reach = (int)(2 * half / dx) + 2;
                for (int y = Math.Max(cz - reach, 1); y <= Math.Min(cz + reach, H - 2); y++)
                    for (int x = Math.Max(cx - reach, 1); x <= Math.Min(cx + reach, W - 2); x++)
                    {
                        int i = y * W + x; if (w.outlet[i]) continue; double px = (x - cx) * dx, pz = (y - cz) * dx, along = (px * ux + pz * uz) / half, side = (-px * uz + pz * ux) / (half * 0.42); double r = Math.Sqrt(along * along + side * side) * (1 + 0.5 * shape[i]);
                        z[i] = Math.Min(z[i], level + (float)(r < 1 ? -deep * (1 - r * r) : (r - 1) * half * 0.4));
                    }
            }
            Shape.Reroute(w);
        }
    }
}
