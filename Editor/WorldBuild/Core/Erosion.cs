using System;
using System.Collections.Generic;
using System.Threading;

namespace WorldBuild
{
    // The land worn down by its rivers, coarse to fine (large9.py). Every level starts from the one before it.
    public static unsafe class Erosion
    {
        const double kOX = -44444.0, kOZ = -24667.0;    // where the noise is read: the chosen world was made with these

        static float Clamp(float v, float a, float b) => v < a ? a : v > b ? b : v;
        static float S(float a, float b, float x) => Grid.Smooth(a, b, x);
        static void Cells(Size s, Action<int> body) => Rows.Run(s.H, (a, b) => { for (int i = a * s.W, e = b * s.W; i < e; i++) body(i); });

        // Closed areas under water, smaller than the limit and away from the map's edge
        static bool[] Pits(bool[] under, Size s, float cell, float km2)
        {
            var l = new int[s.N]; var areas = new List<int>(); Grid.Label(under, s, l, areas); var edge = new bool[areas.Count];
            for (int x = 0; x < s.W; x++) { edge[l[x]] = true; edge[l[(s.H - 1) * s.W + x]] = true; }
            for (int z = 0; z < s.H; z++) { edge[l[z * s.W]] = true; edge[l[z * s.W + s.W - 1]] = true; }
            double k = cell / 1000.0 * (cell / 1000.0); var pit = new bool[s.N]; for (int i = 0; i < s.N; i++) pit[i] = under[i] && !edge[l[i]] && areas[l[i]] * k < km2; return pit;
        }

        static float[] Slope(float[] a, Size s, float cell)
        {
            var o = new float[s.N]; int w = s.W, h = s.H;
            Rows.Run(h, (z0, z1) =>
            {
                for (int z = z0; z < z1; z++)
                    for (int x = 0; x < w; x++)
                    {
                        int l = x > 0 ? 1 : 0, r = x < w - 1 ? 1 : 0, d = z > 0 ? 1 : 0, u = z < h - 1 ? 1 : 0, i = z * w + x;
                        double gx = (a[i + r] - a[i - l]) / ((l + r) * (double)cell), gz = (a[i + u * w] - a[i - d * w]) / ((d + u) * (double)cell); o[i] = (float)Math.Sqrt(gx * gx + gz * gz);
                    }
            });
            return o;
        }

        public static World Run(Land land, WorldSettings s, Action<float, string> progress, CancellationToken stop)
        {
            int seed = s.seed * 1000; float far = land.scale, tall = land.tall, pits = s.pitArea * far * far;      // the land's wide shapes follow the size of the world; streams and slopes keep their own
            float[] E = (float[])land.height.Clone(), heat = (float[])land.temperature.Clone();
            // rivers run on to the open sea instead of ending in small pits below it
            var under = new bool[land.size.N]; for (int i = 0; i < under.Length; i++) under[i] = E[i] <= 0f; var pit = Pits(under, land.size, land.cell, pits);
            var dry = new float[E.Length]; var warm = new float[E.Length];
            for (int i = 0; i < E.Length; i++) { bool ground = !pit[i] && E[i] > 0f; dry[i] = ground ? 1f : 0f; warm[i] = ground ? heat[i] : 0f; if (pit[i]) E[i] = 1f + 0.03f * Math.Max(E[i], -600f) / 600f; }
            dry = Grid.Blur(dry, land.size, 4f); warm = Grid.Blur(warm, land.size, 4f); for (int i = 0; i < E.Length; i++) if (pit[i]) heat[i] = warm[i] / Math.Max(dry[i], 1e-3f);

            double all = 0, done = 0; for (int k = 0; k < s.steps.Length; k++) all += s.steps[k] * Math.Pow(4, k);
            World w = null; float[] z = null, gain = null; Size before = default; float beforeCell = 0f;
            for (int level = 0; level < s.steps.Length; level++)
            {
                float dx = s.cell * (1 << (s.steps.Length - 1 - level)); var size = new Size((int)((double)land.cell * land.size.W / dx), (int)((double)land.cell * land.size.H / dx)); int n = size.N, W = size.W, H = size.H; double ox = kOX + dx / 2 / far, oz = kOZ + dx / 2 / far;
                float[] Read(float[] a) => Grid.Resample(a, land.size, land.cell, size, dx, land.size.N < 1000000);
                float[] Noise(float wave, int octaves, int number) => WorldNoise.Fbm(size, ox, oz, dx / far, wave, octaves, number + seed);
                var ground = Read(E); var rain = Read(land.rain); var temp = Read(heat); Cells(size, i => { rain[i] = Clamp(rain[i], 0.03f, 1f); temp[i] = Clamp(temp[i], 0f, 1f); });
                var hills = Noise(15000f, 5, 7); var outlet = new byte[n]; under = new bool[n]; for (int i = 0; i < n; i++) under[i] = ground[i] < 0f;
                pit = Pits(under, size, dx, pits); for (int i = 0; i < n; i++) { if (pit[i]) ground[i] = 1f; int x = i % W, y = i / W; outlet[i] = (byte)((under[i] && !pit[i]) || x == 0 || y == 0 || x == W - 1 || y == H - 1 ? 1 : 0); }

                // how rugged the land is, from its own slope; canyons where it is dry, warm, rather rugged and not high
                var slope = Grid.Blur(Slope(Grid.Blur(ground, size, 1500f * far / dx), size, dx), size, 2500f * far / dx); float even = far / tall; var wander = Noise(22000f, 3, 66); var rug = new float[n]; var can = new float[n]; var patches = Noise(14000f, 3, 55); var hard = Noise(45000f, 1, 91); var target = new float[n];
                Cells(size, i =>
                {
                    float r = rug[i] = S(s.calmSlope, s.ruggedSlope, slope[i] * even + 0.035f * wander[i]), b = ground[i], full = b / tall;
                    can[i] = S(0.35f, 0.65f, S(0.32f, 0.2f, rain[i]) * S(0.35f, 0.55f, temp[i]) * S(20f, 90f, full) * S(560f, 420f, full) + 0.25f * patches[i]) * S(0.12f, 0.4f, r);
                    hard[i] = tall * (s.dolomiteHeight + 130f * hard[i]);      // the hard layer's height drifts slowly
                    float low = Math.Max(b, 0f); low *= 0.35f + 0.65f * S(100f, 700f, low / tall); target[i] = Math.Max(low * (1f + 0.55f * hills[i] * r) * (0.55f + 0.45f * r) + (8f + 32f * r) * hills[i] * S(0f, 60f, b) + 4f, 2f);
                });

                if (z == null) { z = new float[n]; gain = new float[n]; for (int i = 0; i < n; i++) { gain[i] = 1f; z[i] = outlet[i] != 0 ? 0f : 0.1f * target[i] + 3f * hills[i]; } }
                else
                {
                    var fine = Noise(dx / far * 4f, 2, 20 + level); z = Grid.Resample(z, before, beforeCell, size, dx, before.N < 1000000); gain = Grid.Resample(gain, before, beforeCell, size, dx, before.N < 1000000);
                    Cells(size, i => z[i] = outlet[i] != 0 ? 0f : Math.Max(z[i] + dx * 0.05f * fine[i] * S(5f, 60f, ground[i]), 0.5f));
                }

                var dol = new float[n]; var soft = new float[n]; var steep = new float[n]; var up = new float[n]; var q = new float[n]; var own = new float[n]; var filled = new float[n]; var receiver = new int[n]; var order = new int[n]; var work = new int[4 * n]; var land01 = new float[n]; var wet = new float[n];
                Cells(size, i => { own[i] = (float)(Math.Pow(rain[i], 1.3) * dx * dx); land01[i] = outlet[i] != 0 ? 0f : 1f; });
                var near = Grid.Blur(land01, size, 1.6f); int count = 0;
                void Route(int step) { Array.Copy(own, q, n); fixed (float* pz = z, pf = filled, pq = q) fixed (byte* po = outlet) fixed (int* pr = receiver, pd = order, pw = work) { count = Flow.Flood(pz, po, W, H, step, pf, pr, pd, pw); Flow.Accumulate(pr, pd, count, pq); } }

                for (int it = 0; it < s.steps[level]; it++)
                {
                    stop.ThrowIfCancellationRequested(); progress?.Invoke((float)(done / all), $"Erosion at {dx:0} m, step {it + 1} of {s.steps[level]}"); done += Math.Pow(4, level);
                    Cells(size, i =>
                    {
                        float r = rug[i], d = dol[i] = S(hard[i] - 30f, hard[i] + 40f, z[i]) * S(0.2f, 0.34f, rain[i]);
                        soft[i] = (1f - s.canyonHardness * can[i]) * (1f - s.dolomiteHardness * d); steep[i] = s.plainSlope + s.hillSlope * S(0f, 0.35f, r) + s.mountainSlope * S(0.25f, 0.9f, r) + 1.3f * can[i] + 1.6f * d * r; up[i] = 0.25f * target[i] * gain[i];
                    });
                    Route(it); fixed (float* pz = z, pq = q, pu = up, pk = soft, pl = steep) fixed (int* pr = receiver, pd = order) Flow.Cut(pz, pr, pd, count, pq, pu, pk, pl, W, dx, 1f, 0.45f);
                    if (s.smallStreams > 0f)    // small streams do not cut: slopes creep smooth, so valleys lie further apart
                    {
                        Cells(size, i => wet[i] = z[i] * land01[i]); var smooth = Grid.Blur(wet, size, 1.6f);
                        Cells(size, i => { if (outlet[i] != 0) { z[i] = 0f; return; } float a = 0.55f * Clamp(1f - q[i] / s.smallStreams, 0f, 1f) * (1f - 0.8f * can[i]); z[i] = z[i] * (1f - a) + smooth[i] / Math.Max(near[i], 0.05f) * a; });
                    }
                    if (it % 6 == 5)            // the uplift follows until the ranges are as high as the land asks
                    {
                        int window = Math.Max(3, (int)(7000f * far / dx) | 1); float soften = 2500f * far / dx; var hi = Grid.Blur(Grid.MaxFilter(z, size, window), size, soften); var ti = Grid.Blur(Grid.MaxFilter(target, size, window), size, soften);
                        Cells(size, i => gain[i] = Clamp(gain[i] * (float)Math.Sqrt(Clamp(ti[i] / Math.Max(hi[i], 5f), 0.4f, 2.5f)), 0.01f, 60f));
                    }
                }
                before = size; beforeCell = dx; if (level < s.steps.Length - 1) continue;

                Route(99); var sediment = new float[n]; var yield = new float[n]; Cells(size, i => sediment[i] = yield[i] = outlet[i] != 0 ? 0f : 0.25f * target[i] * gain[i] * (1f + 2f * (1f - can[i])) * dx * dx); fixed (float* ps = sediment) fixed (int* pr = receiver, pd = order) Flow.Accumulate(pr, pd, count, ps);
                w = new World { size = size, cell = dx, height = z, flow = q, sediment = sediment, rain = rain, temperature = temp, canyon = can, dolomite = dol, ruggedness = rug, sand = new float[n], filled = filled, seaBed = ground, yield = yield, receiver = receiver, order = order, outlet = new bool[n], delta = new bool[n], channel = new bool[n] };
                for (int i = 0; i < n; i++) w.outlet[i] = outlet[i] != 0;
            }
            return w;
        }
    }
}
