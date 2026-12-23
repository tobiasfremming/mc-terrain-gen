using System;
using System.Collections.Generic;

namespace WorldBuild
{
    // kind: 0 land, 1 open sea, 2 inland sea, 3 lake, 4 river, 5 delta channel. level, bed: m above the sea. flow: where it runs, length 1 in
    // rivers and channels. width: m. shore: cells to the nearest land (on sea and lakes) or to the nearest sea or lake (elsewhere).
    public sealed class WaterMap { public byte[] kind; public float[] level, bed, flowX, flowZ, width, shore; }

    public static class Water
    {
        static readonly int[] DX = { 1, 1, 0, -1, -1, -1, 0, 1 }, DZ = { 0, 1, 1, 1, 0, -1, -1, -1 };
        public const int Puddle = 8;    // cells: smaller bits of sea are not water
        const float kRiver = 4e6f;      // m2 of wet land whose water makes a river

        public static WaterMap Make(World w, WorldSettings s)
        {
            int n = w.size.N, W = w.size.W, H = w.size.H; float[] z = w.height; var m = new WaterMap { kind = new byte[n], level = new float[n], bed = new float[n], flowX = new float[n], flowZ = new float[n], width = new float[n] }; var kind = m.kind;
            var sea = new bool[n]; for (int i = 0; i < n; i++) sea[i] = w.outlet[i] && z[i] <= 0f && !w.channel[i];
            var label = new int[n]; var areas = new List<int>(); Grid.Label(sea, w.size, label, areas); var edge = new bool[areas.Count];
            for (int x = 0; x < W; x++) { edge[label[x]] = true; edge[label[(H - 1) * W + x]] = true; } for (int y = 0; y < H; y++) { edge[label[y * W]] = true; edge[label[y * W + W - 1]] = true; }
            for (int i = 0; i < n; i++)
            {
                bool puddle = sea[i] && areas[label[i]] < Puddle; float q = w.outlet[i] ? 0f : w.flow[i];
                if (w.channel[i]) kind[i] = 5; else if (sea[i]) kind[i] = (byte)(puddle ? 0 : edge[label[i]] ? 1 : 2); else if (w.filled[i] - z[i] > s.lakeDepth) kind[i] = 3; else if (q > kRiver) kind[i] = 4;
                m.level[i] = kind[i] == 3 ? w.filled[i] : puddle ? 0.3f : Math.Max(z[i], 0f); if (kind[i] >= 4) m.width[i] = Math.Min(9f * (float)Math.Sqrt(Math.Max(q, kRiver) / 1e6f), 255f);
            }
            // a river's next cell is never higher, except where it enters a lake; one that ends in a hollow ends in a pond
            for (int t = n - 1; t >= 0; t--)
            {
                int i = w.order[t], r = w.receiver[i]; if (kind[i] != 4) continue; if (r < 0) { kind[i] = 3; m.width[i] = 0f; continue; }
                if (kind[r] == 3) continue; if (m.level[r] > m.level[i]) m.level[r] = m.level[i]; if (kind[r] == 0) { kind[r] = 3; m.width[r] = 0f; }
            }
            for (int i = 0; i < n; i++) { float deep = Math.Min(Math.Max(0.05f * m.width[i], 0.6f), 6f); m.bed[i] = kind[i] >= 4 ? m.level[i] - deep : kind[i] == 0 ? m.level[i] : Math.Min(z[i], kind[i] == 3 ? m.level[i] - 1f : 0f); }

            var dx = new float[n]; var dz = new float[n]; var on = new float[n];
            for (int i = 0; i < n; i++) if (kind[i] == 4) { int r = w.receiver[i]; dx[i] = r % W - i % W; dz[i] = r / W - i / W; } else if (kind[i] == 5) on[i] = 1f;
            Channels(kind, w.size, dx, dz); for (int i = 0; i < n; i++) on[i] = kind[i] >= 4 ? 1f : 0f;
            float[] near = Grid.Blur(on, w.size, 1f), ax = Grid.Blur(dx, w.size, 1f), az = Grid.Blur(dz, w.size, 1f);     // bends instead of eight directions
            for (int i = 0; i < n; i++)
            {
                if (kind[i] < 4) continue; float x = ax[i] / near[i], y = az[i] / near[i], l = (float)Math.Sqrt(x * x + y * y); if (l < 0.05f) { x = dx[i]; y = dz[i]; l = (float)Math.Sqrt(x * x + y * y); } if (l > 0f) { m.flowX[i] = x / l; m.flowZ[i] = y / l; }
            }
            var body = new bool[n]; var ground = new bool[n]; for (int i = 0; i < n; i++) ground[i] = !(body[i] = kind[i] >= 1 && kind[i] <= 3); var toLand = Grid.Distance(ground, w.size, null); var toWater = Grid.Distance(body, w.size, null); for (int i = 0; i < n; i++) if (ground[i]) toLand[i] = toWater[i]; m.shore = toLand;
            return m;
        }

        // Delta channels take the shortest way through channels to open water
        static void Channels(byte[] kind, Size s, float[] dx, float[] dz)
        {
            int W = s.W; var dist = new Dictionary<int, double>(); var q = new Queue<int>(); double Of(int i) => kind[i] >= 1 && kind[i] <= 3 ? 0 : kind[i] == 5 && dist.TryGetValue(i, out double d) ? d : double.PositiveInfinity;
            bool Nearer(int i)
            {
                double best = Of(i); bool changed = false; int x = i % W, y = i / W;
                for (int k = 0; k < 8; k++) { int a = x + DX[k], b = y + DZ[k]; if (a < 0 || b < 0 || a >= W || b >= s.H) continue; double d = Of(b * W + a) + ((k & 1) == 1 ? 1.4142135623730951 : 1); if (d < best - 1e-9) { best = d; dist[i] = d; dx[i] = DX[k]; dz[i] = DZ[k]; changed = true; } }
                return changed;
            }
            for (int i = 0; i < s.N; i++) if (kind[i] == 5 && Nearer(i)) q.Enqueue(i);
            while (q.Count > 0)
            {
                int i = q.Dequeue(), x = i % W, y = i / W;
                for (int k = 0; k < 8; k++) { int a = x + DX[k], b = y + DZ[k]; if (a < 0 || b < 0 || a >= W || b >= s.H) continue; int j = b * W + a; if (kind[j] == 5 && Nearer(j)) q.Enqueue(j); }
            }
        }

        // What is wrong with the water, in words; empty when every river runs down to water. rcheck.py
        public static List<string> Check(World w, WaterMap m)
        {
            var p = new List<string>(); int W = w.size.W; string At(int i) => $"{(i % W + 0.5) * w.cell / 1000:0.0} km east, {(i / W + 0.5) * w.cell / 1000:0.0} km north"; var told = new HashSet<int>();
            for (int i = 0; i < w.size.N; i++)
            {
                if (float.IsNaN(w.height[i]) || float.IsInfinity(w.height[i])) { p.Add("The ground has no height at " + At(i)); return p; }
                if (m.kind[i] == 5 && m.flowX[i] == 0f && m.flowZ[i] == 0f) p.Add("A delta channel does not reach open water at " + At(i));
                if (m.kind[i] != 4) continue; int r = w.receiver[i];
                if (r < 0 || m.kind[r] == 0) { if (told.Add(r < 0 ? i : r)) p.Add("A river ends on dry land at " + At(i)); }
                else if (m.kind[r] != 3 && m.level[r] > m.level[i] + 0.1f && told.Add(r)) p.Add($"A river runs {m.level[r] - m.level[i]:0.0} m uphill at " + At(i));
            }
            return p;
        }
    }
}
