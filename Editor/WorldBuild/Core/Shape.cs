using System;
using System.Collections.Generic;
using System.Linq;

namespace WorldBuild
{
    // What rivers build: flat valley floors, deltas with branching channels, sand (shape2.py).
    public static unsafe class Shape
    {
        static float S(float a, float b, float x) => Grid.Smooth(a, b, x);
        static void Cells(Size s, Action<int> body) => Rows.Run(s.H, (a, b) => { for (int i = a * s.W, e = b * s.W; i < e; i++) body(i); });

        // Rivers widen their valley: a flat floor, then a wall as steep as the rock holds. Only ever lowers the ground.
        public static void Floors(World w, WorldSettings s)
        {
            var z = w.height; var z0 = (float[])z.Clone(); var near = new int[w.size.N]; const float least = 3e6f; float dx = w.cell;
            foreach (float lo in new[] { least, least * 3, least * 10, least * 30, least * 90 })
            {
                var m = new bool[w.size.N]; bool any = false; for (int i = 0; i < m.Length; i++) any |= m[i] = w.flow[i] > lo && w.flow[i] <= lo * 3.2f && !w.outlet[i]; if (!any) continue;
                var dist = Grid.Distance(m, w.size, near);
                Cells(w.size, i =>
                {
                    if (w.outlet[i]) return; int r = near[i]; double d = dist[i] * (double)dx, rock = Math.Min(0.75 * w.canyon[i] + 0.6 * w.dolomite[i], 0.9), rockThere = Math.Min(0.75 * w.canyon[r] + 0.6 * w.dolomite[r], 0.9);
                    double wide = 30 * (Math.Sqrt(Math.Min(w.flow[r], 4e8) / 1e6) - Math.Sqrt(least / 1e6) * 0.9) * (1 - 0.72 * rockThere); if (d >= 6 * wide + 60 + 8 * dx) return;
                    double over = Math.Max(d - wide, 0), wall = z0[r] + 0.004 * d + (0.10 + 2.2 * rock) * over + 0.0006 * (1 - rock) * over * over / (1 + wide / 300); z[i] = Math.Min(z[i], (float)Math.Max(wall, z0[r] + 0.3));
                });
            }
        }

        sealed class Queue      // lowest cost first, then lowest cell
        {
            readonly List<(double c, int i)> a = new List<(double, int)>(); public int Count => a.Count;
            static bool Less((double c, int i) x, (double c, int i) y) => x.c < y.c || (x.c == y.c && x.i < y.i);
            public void Push(double c, int i) { a.Add((c, i)); int k = a.Count - 1; while (k > 0) { int p = (k - 1) / 2; if (!Less(a[k], a[p])) break; (a[k], a[p]) = (a[p], a[k]); k = p; } }
            public (double c, int i) Pop()
            {
                var r = a[0]; a[0] = a[a.Count - 1]; a.RemoveAt(a.Count - 1); int k = 0;
                while (true) { int l = 2 * k + 1; if (l >= a.Count) break; if (l + 1 < a.Count && Less(a[l + 1], a[l])) l++; if (!Less(a[l], a[k])) break; (a[k], a[l]) = (a[l], a[k]); k = l; }
                return r;
            }
        }
        static readonly int[] DX = { 1, 1, 0, -1, -1, -1, 0, 1 }, DZ = { 0, 1, 1, 1, 0, -1, -1, -1 };

        // Cheapest way over allowed cells from one cell; ends at the first cell `end` accepts. All cells reached with their cost in `done`.
        static List<int> Walk(int from, Size s, Func<int, bool> allowed, Func<int, double> price, Func<int, bool> end, int most, List<(double c, int i)> done)
        {
            var q = new Queue(); var cost = new Dictionary<int, double> { [from] = 0 }; var prev = new Dictionary<int, int>(); q.Push(0, from); int reached = 0;
            while (q.Count > 0 && reached < most)
            {
                var (c, i) = q.Pop(); if (c > cost[i]) continue; reached++; done?.Add((c, i));
                if (end != null && end(i)) { var path = new List<int> { i }; while (prev.TryGetValue(i, out int p)) { i = p; path.Add(i); } return path; }
                int x = i % s.W, y = i / s.W;
                for (int k = 0; k < 8; k++)
                {
                    int a = x + DX[k], b = y + DZ[k]; if (a < 1 || b < 1 || a >= s.W - 1 || b >= s.H - 1) continue; int j = b * s.W + a; if (!allowed(j)) continue;
                    double n = c + ((k & 1) == 1 ? 1.4142135623730951 : 1) * price(j); if (!cost.TryGetValue(j, out double had) || n < had) { cost[j] = n; prev[j] = i; q.Push(n, j); }
                }
            }
            return null;
        }

        public static void Deltas(World w, WorldSettings s)
        {
            Size size = w.size; int n = size.N, W = size.W, seed = s.seed * 1000; float dx = w.cell; float[] z = w.height, sand = w.sand; bool[] o = w.outlet, delta = w.delta, channel = w.channel;
            for (int i = 0; i < n; i++) if (o[i]) z[i] = Math.Min(w.seaBed[i], -0.5f);
            var mouths = new List<int>(); for (int i = 0; i < n; i++) if (!o[i] && w.receiver[i] >= 0 && o[w.receiver[i]]) mouths.Add(i);
            mouths.Sort((a, b) => w.flow[a] != w.flow[b] ? w.flow[b].CompareTo(w.flow[a]) : a.CompareTo(b)); if (mouths.Count > s.deltas) mouths.RemoveRange(s.deltas, mouths.Count - s.deltas);
            var shape = WorldNoise.Fbm(size, 0, 0, dx, 1100f, 4, 77 + seed); var bend = WorldNoise.Fbm(size, 0, 0, dx, 500f, 3, 78 + seed); float least = s.deltas <= 60 ? 8e6f : 3.5e6f; double usual = 1;
            if (mouths.Count > 0) { var r = mouths.Select(m => w.sediment[m] / w.flow[m]).OrderBy(v => v).ToArray(); usual = 0.5 * (r[r.Length / 2] + r[(r.Length - 1) / 2]); }

            foreach (int m in mouths)
            {
                Rows.Stop.ThrowIfCancellationRequested(); double flow = w.flow[m]; if (flow < least) break; int mouth = w.receiver[m];
                int area = (int)(Math.Min(s.deltaSize * flow * Math.Min(Math.Max(w.sediment[m] / flow / usual, 0.5), 2.5), 2.6e7) / dx / dx); var cells = new List<(double c, int i)>();
                Walk(mouth, size, j => o[j], j => (1 + Math.Max(0f, -z[j]) / 45.0) * Math.Exp(1.3 * shape[j]), null, area, cells); if (cells.Count < 30) continue;
                double far = cells.Max(c => c.c); var mine = new HashSet<int>(cells.Select(c => c.i)); foreach (var (c, i) in cells) { z[i] = (float)(0.3 + 5 * Math.Pow(1 - c / far, 1.4)); delta[i] = true; sand[i] = 1f; }
                // branching channels: from the mouth to ends spread along the outer edge
                int mx = mouth % W, my = mouth / W; var rim = cells.Where(c => c.c > 0.93 * far).Select(c => c.i).OrderBy(i => Math.Atan2(i / W - my, i % W - mx)).ThenBy(i => i).ToArray(); int arms = Math.Min(Math.Max((int)(3 + Math.Sqrt(area) / 9), 4), 14);
                for (int k = 0; k < arms; k++)
                {
                    int from = (int)((long)rim.Length * k / arms), to = (int)((long)rim.Length * (k + 1) / arms); if (to <= from) continue; int end = rim[from + (int)(WorldNoise.Hash(mouth, k, 5 + seed) % (uint)(to - from))];
                    var path = Walk(mouth, size, mine.Contains, j => Math.Exp(2.2 * bend[j]), i => i == end, int.MaxValue, null); if (path != null) foreach (int i in path) channel[i] = true;
                }
            }
            Connect(size, o, delta, channel, bend);

            // the shallow apron of sand off the deltas, and the sandy plain beside the rivers behind them
            var uneven = WorldNoise.Fbm(size, 0, 0, dx, 2600f, 2, 79 + seed); var d = Grid.Distance(delta, size, null); var big = new bool[n]; for (int i = 0; i < n; i++) big[i] = w.flow[i] > 6e6f && !o[i]; var near = new int[n]; var away = Grid.Distance(big, size, near);
            Cells(size, i =>
            {
                float m = d[i] * dx;
                if (o[i]) { if (!delta[i] && m < 9000f) z[i] = Math.Max(z[i], -Apron(m, 700f * (1f + 0.6f * uneven[i]))); sand[i] = Math.Max(sand[i], S(1100f, 0f, m)); }
                else if (near[i] >= 0) { float wide = 70f * (float)Math.Sqrt(Math.Min(w.flow[near[i]], 3e8f) / 1e6f); sand[i] = Math.Max(sand[i], S(1f, 0.35f, away[i] * dx / wide + 0.35f * bend[i]) * S(45f, 8f, z[i])); }
                if (channel[i]) z[i] = -1.5f;
            });
            Fill(w);
        }

        // Depth of the sand off a delta: gentle at first, then ever steeper, until it meets the sea's own floor
        static float Apron(float m, float wide) { float over = Math.Max(m - Math.Max(wide, 150f), 0f); return 1f + 0.012f * m + (over < 800f ? over * over / 8000f : 80f + 0.2f * (over - 800f)); }

        // A delta may close off the channels of its neighbour: those are led on to open water
        static void Connect(Size s, bool[] sea, bool[] delta, bool[] channel, float[] bend)
        {
            int W = s.W; var open = new bool[s.N]; for (int i = 0; i < s.N; i++) open[i] = sea[i] && !delta[i]; var label = new int[s.N]; var areas = new List<int>(); Grid.Label(open, s, label, areas);
            bool Open(int i) => open[i] && areas[label[i]] >= Water.Puddle; var seen = new bool[s.N]; var stack = new Stack<int>();
            void Spread() { while (stack.Count > 0) { int i = stack.Pop(), x = i % W, y = i / W; for (int k = 0; k < 8; k++) { int a = x + DX[k], b = y + DZ[k]; if (a < 0 || b < 0 || a >= W || b >= s.H) continue; int j = b * W + a; if (channel[j] && !seen[j]) { seen[j] = true; stack.Push(j); } } } }
            for (int i = 0; i < s.N; i++) if (Open(i) && !channel[i]) stack.Push(i);
            Spread();
            for (int i = 0; i < s.N; i++)
            {
                if (!channel[i] || seen[i]) continue;
                var path = Walk(i, s, j => sea[j], j => Math.Exp(2.2 * bend[j]) * (channel[j] ? 0.2 : 1), j => Open(j) || seen[j], int.MaxValue, null); if (path == null) continue;
                foreach (int j in path) if (!Open(j)) { channel[j] = true; if (!seen[j]) { seen[j] = true; stack.Push(j); } }
                Spread();
            }
        }

        // After ice or lakes: land dug below the sea and joined to it becomes sea, and the rivers find their way again
        public static void Reroute(World w)
        {
            int n = w.size.N, W = w.size.W, H = w.size.H; var stack = new Stack<int>(); for (int i = 0; i < n; i++) if (w.outlet[i]) stack.Push(i);
            while (stack.Count > 0) { int i = stack.Pop(), x = i % W, y = i / W; for (int k = 0; k < 8; k += 2) { int a = x + DX[k], b = y + DZ[k]; if (a < 0 || b < 0 || a >= W || b >= H) continue; int j = b * W + a; if (!w.outlet[j] && w.height[j] < -0.5f) { w.outlet[j] = true; w.seaBed[j] = w.height[j]; stack.Push(j); } } }
            var o = new byte[n]; var up = new float[n]; for (int i = 0; i < n; i++) { bool sea = w.outlet[i]; o[i] = (byte)(sea ? 1 : 0); up[i] = sea ? 0f : w.height[i]; w.flow[i] = (float)(Math.Pow(w.rain[i], 1.3) * w.cell * w.cell); w.sediment[i] = sea ? 0f : w.yield[i]; }
            var work = new int[4 * n]; fixed (float* pz = up, pf = w.filled, pq = w.flow, ps = w.sediment) fixed (byte* po = o) fixed (int* pr = w.receiver, pd = w.order, pw = work) { int c = Flow.Flood(pz, po, W, H, 99, pf, pr, pd, pw); Flow.Accumulate(pr, pd, c, pq); Flow.Accumulate(pr, pd, c, ps); }
        }

        // The finished ground with every hollow filled: lakes are where it lies above the ground
        public static void Fill(World w)
        {
            int n = w.size.N; var up = new float[n]; var o = new byte[n]; for (int i = 0; i < n; i++) { bool sea = w.channel[i] || (w.outlet[i] && w.height[i] <= 0f); up[i] = sea ? 0f : w.height[i]; o[i] = (byte)(sea ? 1 : 0); }
            var r = new int[n]; var order = new int[n]; var work = new int[4 * n]; fixed (float* pz = up, pf = w.filled) fixed (byte* po = o) fixed (int* pr = r, pd = order, pw = work) Flow.Flood(pz, po, w.size.W, w.size.H, 0, pf, pr, pd, pw);
        }
    }
}
