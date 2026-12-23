using System;
using System.Threading;

namespace WorldBuild
{
    // A whole new land from one seed (brun.py): plates make the continents and ranges, the world map's noise is laid over them for coasts,
    // islands and inland relief, and World Domain's climate runs on the result.
    public static class Continents
    {
        static float S(float a, float b, float x) => Grid.Smooth(a, b, x);

        public static Land Make(int seed, Size size, float cell, PlateSettings s, Action<float, string> progress, CancellationToken stop)
        {
            void Tell(float f, string t) { stop.ThrowIfCancellationRequested(); progress?.Invoke(f, t); }
            float km = cell / 1000f; int n = size.N, W = size.W, H = size.H, noise = unchecked(seed * 1000); var p = Plates.Make(seed, size, km, s, (f, t) => progress?.Invoke(0.8f * f, t), stop);
            float[] F(float wave, int octaves, int k) => WorldNoise.Fbm(size, 0, 0, km, wave, octaves, k + noise);

            Tell(0.8f, "Coasts and relief"); var map = WorldNoise.WorldMap(size, cell, seed); float[] rough = Without(map, size, 8f / km), fine = Without(map, size, 2.2f / km);
            float[] bx = F(26f, 4, 54), bz = F(26f, 4, 53), cx = F(9f, 3, 56), cz = F(9f, 3, 55), z = new float[n], volcanism = new float[n], front = new float[n], plate = new float[n];
            Rows.Run(H, (a, b) =>       // nothing stays ruler-straight
            {
                for (int i = a * W; i < b * W; i++)
                {
                    float x = i % W + (5.5f * bx[i] + 2.5f * cx[i] - rough[i]) / km, y = i / W + (5.5f * bz[i] + 2.5f * cz[i] + rough[i]) / km; x = Math.Min(Math.Max(x, 0f), W - 1); y = Math.Min(Math.Max(y, 0f), H - 1); int ix = (int)x, iy = (int)y, k = iy * W + ix, r = ix + 1 < W ? 1 : 0, u = iy + 1 < H ? W : 0; float fx = x - ix, fy = y - iy;
                    float At(float[] g) => (g[k] * (1f - fx) + g[k + r] * fx) * (1f - fy) + (g[k + u] * (1f - fx) + g[k + u + r] * fx) * fy; z[i] = At(p.height); volcanism[i] = At(p.volcanism); front[i] = At(p.distance); plate[i] = p.plate[(int)(y + 0.5f) * W + (int)(x + 0.5f)];
                }
            });
            front = Grid.Blur(front, size, 1f); z = Grid.Blur(z, size, 0.8f / km); float[] bend = F(14f, 3, 3), calm = F(38f, 3, 73);
            for (int i = 0; i < n; i++)
            {
                float e = z[i], belt = S(250f, 1100f, e), near = (float)Math.Exp(-Math.Max(Math.Abs(front[i]) - 16f, 0f) / 5f), fold = (0.5f + 0.5f * (float)Math.Cos(2 * Math.PI * (front[i] / 3.7f + 0.42f * rough[i] + 0.5f * bend[i]))) * near + 0.5f * (1f - near);
                // calm lowlands stay calm; full strength on the shelf, so that coasts fray and islands rise
                float detail = (185f * rough[i] + 45f * fine[i]) * (1f - 0.45f * S(-60f, -560f, e)) * (1f + 0.55f * belt) * (1f - 0.68f * S(20f, 120f, e + 60f * rough[i]) * (1f - belt) * S(0.12f, -0.22f, calm[i] - 0.12f)); z[i] = e * (1f - belt * 0.42f * (1f - fold)) + detail;
            }
            var sorted = (float[])z.Clone(); Array.Sort(sorted); float level = Math.Min(Math.Max(sorted[(int)((1f - s.landShare - 0.01f) * (n - 1))], -110f), 70f); for (int i = 0; i < n; i++) z[i] -= level;

            Tell(0.88f, "The new land's climate"); var land = new Land { size = size, cell = cell, height = z, volcanism = volcanism, plate = plate, noiseHeat = new float[n], noiseRain = new float[n], noisePressure = new float[n] };
            WorldNoise.ClimateNoises(size, cell, seed, land.noiseHeat, land.noiseRain, land.noisePressure); var c = Climate.FromHeight(z, land); land.rain = c.rain; land.temperature = c.temperature; Tell(1f, "The new land"); return land;
        }

        // What is left of a map without its wide shapes, with a spread of 1
        static float[] Without(float[] a, Size s, float wide)
        {
            var o = Grid.Blur(a, s, wide); double sum = 0, sq = 0; for (int i = 0; i < o.Length; i++) { o[i] = a[i] - o[i]; sum += o[i]; sq += (double)o[i] * o[i]; }
            double mean = sum / o.Length, k = 1 / Math.Sqrt(Math.Max(sq / o.Length - mean * mean, 1e-12)); for (int i = 0; i < o.Length; i++) o[i] = (float)(o[i] * k); return o;
        }
    }
}
