using System;
using System.Collections.Generic;

namespace WorldBuild
{
    // Rivers that wander. Water on a grid only knows eight ways, so on plains it runs dead straight. Here every river becomes a line that does what real ones do:
    // the outer bank of a bend wears away, a little downstream of the bend (Howard and Knutson 1984), so bends grow, move on and cut themselves off.
    // Flat land gives room, slopes and hard rock hold the river. Then it is dug in again with its own water levels, which only ever fall.
    public static class Meanders
    {
        const float kLeast = 3e6f;      // m2 of wet land whose river wanders
        struct Node { public double x, z, level, wide; }        // cells, m, cells
        static float S(float a, float b, float x) => Grid.Smooth(a, b, x);

        sealed class Ground
        {
            public World w; public float[] held, east, north, mood, uneven; public int W, H;
            public float At(float[] a, double x, double z) { x = Math.Min(Math.Max(x, 0), W - 1.001); z = Math.Min(Math.Max(z, 0), H - 1.001); int i = (int)x, j = (int)z, k = j * W + i; float u = (float)(x - i), v = (float)(z - j); return (a[k] * (1f - u) + a[k + 1] * u) * (1f - v) + (a[k + W] * (1f - u) + a[k + W + 1] * u) * v; }
            // How freely a river of this level can move into this place, 0..1
            public float Free(double x, double z, double level) { float over = At(w.height, x, z) - (float)level; return S(45f, 12f, over) * S(-9f, -3f, over) * At(held, x, z); }
        }

        public static void Carve(World w, WorldSettings s)
        {
            if (s.riverBends <= 0f) return; int n = w.size.N, W = w.size.W, H = w.size.H, seed = s.seed * 1000; float dx = w.cell; float[] z = w.height; bool River(int i) => !w.outlet[i] && w.flow[i] > kLeast;
            var g = new Ground { w = w, W = W, H = H, east = WorldNoise.Fbm(w.size, 0, 0, dx, 7000f, 3, 61 + seed), north = WorldNoise.Fbm(w.size, 0, 0, dx, 7000f, 3, 62 + seed), mood = WorldNoise.Fbm(w.size, 0, 0, dx, 5000f, 2, 63 + seed), uneven = WorldNoise.Fbm(w.size, 0, 0, dx, 14f * dx, 2, 64 + seed) };
            var still = new bool[n]; for (int i = 0; i < n; i++) still[i] = w.outlet[i] || w.filled[i] - z[i] > s.lakeDepth; var far = Grid.Distance(still, w.size, null); var held = g.held = new float[n];      // the sea, lakes and hard rock hold a river
            for (int i = 0; i < n; i++) held[i] = S(2f, 8f, far[i]) * (1f - 0.9f * Math.Min(w.canyon[i] + w.dolomite[i], 1f));

            // every river from its spring to where it joins a larger one or the sea; the larger first
            var from = new int[n]; for (int i = 0; i < n; i++) from[i] = -1; for (int i = 0; i < n; i++) if (River(i)) { int r = w.receiver[i]; if (r >= 0 && !w.outlet[r] && (from[r] < 0 || w.flow[i] > w.flow[from[r]])) from[r] = i; }
            var ends = new List<int>(); for (int i = 0; i < n; i++) if (River(i)) { int r = w.receiver[i]; if (r >= 0 && (w.outlet[r] || from[r] != i)) ends.Add(i); } ends.Sort((a, b) => w.flow[a] != w.flow[b] ? w.flow[b].CompareTo(w.flow[a]) : a.CompareTo(b));
            var bed = new float[n]; var mine = new int[n]; var paths = new List<List<int>>(); var old = new bool[n];        // mine: which river runs here now, from 1
            foreach (int end in ends)
            {
                Rows.Stop.ThrowIfCancellationRequested(); var cells = new List<int> { w.receiver[end] }; for (int i = end; i >= 0 && River(i); i = from[i]) { cells.Add(i); old[i] = true; } cells.Reverse();
                // its mouth goes along when the larger river has moved
                int join = cells[cells.Count - 1]; bool sea = w.outlet[join]; if (!sea && mine[join] == 0) join = Nearest(mine, join, W, H); float low = sea ? 0.3f : bed[join]; var line = Line(w, cells, join, W);
                if (cells.Count > 5) { Smooth(line, 14); Wander(line, g, s, dx); }
                var path = new List<int>(); var at = new Dictionary<int, int>(); var level = new List<float>(); int id = paths.Count + 1, last = -1;
                for (int k = 0; k < line.Count; k++)
                {
                    int x = Math.Min(Math.Max((int)Math.Round(line[k].x), 0), W - 1), y = Math.Min(Math.Max((int)Math.Round(line[k].z), 0), H - 1), i = y * W + x; if (i == last) continue; last = i;
                    if (k > 0 && (w.outlet[i] || mine[i] != 0)) { if (!w.outlet[i]) low = bed[i]; path.Add(i); level.Add(low); break; }      // the sea, or a river that is there already
                    if (at.TryGetValue(i, out int was)) { for (int d = path.Count - 1; d > was; d--) { at.Remove(path[d]); path.RemoveAt(d); level.RemoveAt(d); } continue; }
                    // no corners: from the cell before the last one straight to this one if they touch
                    while (path.Count > 1 && Math.Abs(path[path.Count - 2] % W - x) <= 1 && Math.Abs(path[path.Count - 2] / W - y) <= 1) { at.Remove(path[path.Count - 1]); path.RemoveAt(path.Count - 1); level.RemoveAt(level.Count - 1); }
                    at[i] = path.Count; path.Add(i); level.Add((float)line[k].level);
                }
                if (path.Count < 2) continue; level[path.Count - 1] = low; for (int k = path.Count - 2; k >= 0; k--) { level[k] = Math.Max(level[k], level[k + 1] + 0.003f); if (mine[path[k]] == 0) { mine[path[k]] = id; bed[path[k]] = level[k]; } } paths.Add(path);
            }

            // the old beds are filled as high as the land beside them, the new ones dug, and no bank is lower than the water beside it
            var z0 = (float[])z.Clone();
            Rows.Run(H, (a, b) =>
            {
                for (int i = a * W; i < b * W; i++)
                {
                    if (still[i]) continue; int x = i % W, y = i / W; if (mine[i] != 0) { z[i] = bed[i]; continue; }
                    if (old[i]) { double sum = 0; int m = 0; for (int v = Math.Max(y - 3, 0); v <= Math.Min(y + 3, H - 1); v++) for (int u = Math.Max(x - 3, 0); u <= Math.Min(x + 3, W - 1); u++) { int j = v * W + u; if (!old[j] && !still[j]) { sum += z0[j]; m++; } } if (m > 0) z[i] = Math.Max(z[i], (float)(sum / m)); }
                    for (int v = Math.Max(y - 1, 0); v <= Math.Min(y + 1, H - 1); v++) for (int u = Math.Max(x - 1, 0); u <= Math.Min(x + 1, W - 1); u++) { int j = v * W + u; if (mine[j] != 0 && !still[j]) z[i] = Math.Max(z[i], bed[j] + 0.6f); }
                }
            });
            Shape.Reroute(w); for (int i = 0; i < n; i++) if (!still[i] && w.filled[i] > z[i]) z[i] = w.filled[i];     // no puddles in the old beds
        }

        static int Nearest(int[] mine, int c, int W, int H) { int x = c % W, y = c / W; for (int r = 1; r < Math.Max(W, H); r++) { int best = -1, d = int.MaxValue; for (int v = Math.Max(y - r, 0); v <= Math.Min(y + r, H - 1); v++) for (int u = Math.Max(x - r, 0); u <= Math.Min(x + r, W - 1); u++) { int e = (u - x) * (u - x) + (v - y) * (v - y); if (mine[v * W + u] != 0 && e < d) { d = e; best = v * W + u; } } if (best >= 0) return best; } return c; }

        // The cells as nodes half a cell apart; the last ones lead over to where it joins now
        static List<Node> Line(World w, List<int> cells, int join, int W)
        {
            int last = cells.Count - 1, c = cells[last]; double sx = join % W - c % W, sz = join / W - c / W, reach = Math.Max(3 * Math.Sqrt(sx * sx + sz * sz), 1); var raw = new List<Node>();
            for (int k = 0; k <= last; k++) { int i = cells[k]; double t = Math.Max(0, 1 - (last - k) / reach); t = t * t * (3 - 2 * t); raw.Add(new Node { x = i % W + sx * t, z = i / W + sz * t, level = w.outlet[i] ? 0.3 : w.height[i], wide = Math.Max(9 * Math.Sqrt(Math.Min(w.flow[k == last && k > 0 ? cells[k - 1] : i], 4e8) / 1e6) / w.cell, 1) }); }
            return Spaced(raw);
        }

        static List<Node> Spaced(List<Node> a)
        {
            const double step = 0.5; var o = new List<Node> { a[0] }; double left = step;
            for (int k = 1; k < a.Count; k++)
            {
                Node p = a[k - 1], q = a[k]; double l = Math.Sqrt((q.x - p.x) * (q.x - p.x) + (q.z - p.z) * (q.z - p.z)), at = left;
                for (; at <= l; at += step) { double t = at / l; o.Add(new Node { x = p.x + (q.x - p.x) * t, z = p.z + (q.z - p.z) * t, level = p.level + (q.level - p.level) * t, wide = p.wide + (q.wide - p.wide) * t }); } left = at - l;
            }
            Node e = a[a.Count - 1], y = o[o.Count - 1]; if (o.Count > 1 && Math.Abs(e.x - y.x) + Math.Abs(e.z - y.z) < 0.25) o[o.Count - 1] = e; else o.Add(e); return o;
        }

        static void Smooth(List<Node> a, int times)
        {
            for (int t = 0; t < times; t++) { double px = a[0].x, pz = a[0].z; for (int k = 1; k + 1 < a.Count; k++) { var c = a[k]; double x = c.x, z = c.z; c.x += 0.5 * (0.5 * (px + a[k + 1].x) - x); c.z += 0.5 * (0.5 * (pz + a[k + 1].z) - z); a[k] = c; px = x; pz = z; } }
        }

        static void Wander(List<Node> a, Ground g, WorldSettings s, float dx)
        {
            // first the wide sweep of the land's own unevenness, too low to show on the grid
            double sweep = 1400.0 / dx * Math.Min(s.riverBends, 1.5f) / 12;
            for (int t = 0; t < 12; t++)
            {
                for (int k = 1; k + 1 < a.Count; k++) { var c = a[k]; double ends = Math.Min(Math.Min(k, a.Count - 1 - k) / 24.0, 1), x = g.At(g.east, c.x, c.z) * sweep * ends, z = g.At(g.north, c.x, c.z) * sweep * ends, l = Math.Sqrt(x * x + z * z); if (l < 1e-9) continue; double f = Math.Min(g.Free(c.x + x, c.z + z, c.level), g.Free(c.x + x / l * 1.5, c.z + z / l * 1.5, c.level)); c.x += x * f; c.z += z * f; a[k] = c; }
                Smooth(a, 1); Respace(a);
            }
            // a little unevenness for the bends to grow from
            var was = a.ToArray(); for (int k = 1; k + 1 < a.Count; k++) { var c = a[k]; double x = was[k + 1].x - was[k - 1].x, z = was[k + 1].z - was[k - 1].z, l = Math.Sqrt(x * x + z * z) + 1e-9, by = 1.6 * c.wide * g.At(g.uneven, c.x, c.z) * Math.Min(Math.Min(k, a.Count - 1 - k) / 10.0, 1) * g.Free(c.x, c.z, c.level); c.x += z / l * by; c.z -= x / l * by; a[k] = c; }
            // then the bends
            int times = (int)(220 * s.riverBends);     // the reach of 1.6 widths makes bends about 12 widths long, as in nature
            for (int t = 0; t < times; t++)
            {
                int n = a.Count; if (n < 8) return; var mx = new double[n]; var mz = new double[n]; double late = 0;
                for (int k = 1; k + 1 < n; k++)
                {
                    Node p = a[k - 1], c = a[k], q = a[k + 1]; double ux = 0.5 * (q.x - p.x), uz = 0.5 * (q.z - p.z), vx = q.x - 2 * c.x + p.x, vz = q.z - 2 * c.z + p.z, l = Math.Sqrt(ux * ux + uz * uz) + 1e-9, bend = (ux * vz - uz * vx) / (l * l * l) * c.wide, fade = Math.Exp(-l / (1.6 * c.wide));
                    late = late * fade + bend * (1 - fade); double push = -bend + 2.5 * late; push = Math.Min(Math.Max(push, -0.6), 0.6) * 0.16 * c.wide * Math.Min(Math.Min(k, n - 1 - k) / 10.0, 1) * (0.25 + 0.95 * S(-0.35f, 0.3f, g.At(g.mood, c.x, c.z)));
                    double ox = uz / l * push, oz = -ux / l * push, far = Math.Abs(push) + 1e-9; push = g.Free(c.x + ox / far, c.z + oz / far, c.level); mx[k] = ox * push; mz[k] = oz * push;
                }
                for (int k = 1; k + 1 < n; k++) { var c = a[k]; c.x += mx[k]; c.z += mz[k]; a[k] = c; }
                if (t % 3 == 2) { Respace(a); Cut(a, 2.6); }
            }
            Respace(a); Cut(a, 3.0); Smooth(a, 2);
        }
        // Only where nodes have drifted apart or together, and on a curve: spacing the whole line anew would iron out its bends
        static void Respace(List<Node> a)
        {
            var o = new List<Node>(a.Count + 16) { a[0] };
            for (int k = 1; k < a.Count; k++)
            {
                Node p = o[o.Count - 1], q = a[k]; double l = Math.Sqrt((q.x - p.x) * (q.x - p.x) + (q.z - p.z) * (q.z - p.z)); if (l < 0.28 && k < a.Count - 1) continue;
                if (l > 0.8) { Node b = a[Math.Max(k - 2, 0)], e = a[Math.Min(k + 1, a.Count - 1)]; double x = 0.5625 * (p.x + q.x) - 0.0625 * (b.x + e.x), z = 0.5625 * (p.z + q.z) - 0.0625 * (b.z + e.z); if (l > 1.6) { x = 0.5 * (p.x + q.x); z = 0.5 * (p.z + q.z); } o.Add(new Node { x = x, z = z, level = 0.5 * (p.level + q.level), wide = 0.5 * (p.wide + q.wide) }); }
                o.Add(q);
            }
            a.Clear(); a.AddRange(o);
        }

        // Where two reaches of the river come close, it takes the short way and leaves the loop
        static void Cut(List<Node> a, double least)
        {
            var at = new Dictionary<long, List<int>>(); double cell = 6; long Key(double x, double z) => ((long)Math.Floor(z / cell) << 32) ^ (uint)(int)Math.Floor(x / cell); var o = new List<Node>();
            for (int k = 0; k < a.Count; k++) { long q = Key(a[k].x, a[k].z); if (!at.TryGetValue(q, out var l)) at[q] = l = new List<int>(); l.Add(k); }
            for (int k = 0; k < a.Count;)
            {
                var c = a[k]; o.Add(c); double near = Math.Min(Math.Max(least, 1.3 * c.wide), cell); int gap = (int)(near * 2 * 2.2), to = -1;
                for (int dz = -1; dz <= 1; dz++) for (int x = -1; x <= 1; x++) if (at.TryGetValue(Key(c.x + x * cell, c.z + dz * cell), out var l)) foreach (int j in l) if (j > k + gap && j > to && (a[j].x - c.x) * (a[j].x - c.x) + (a[j].z - c.z) * (a[j].z - c.z) < near * near) to = j;
                k = to > 0 ? to : k + 1;
            }
            if (o.Count < a.Count) { a.Clear(); a.AddRange(o); Respace(a); }
        }
    }
}
