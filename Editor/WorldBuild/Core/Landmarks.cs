using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace WorldBuild
{
    // x, z: shares of the map, east and north; up: m above the ground to look from
    public struct Landmark { public string name; public float x, z, up; }

    // The sights of a world, found by what they are, so every new world has its own list for WorldLab.
    public static class Landmarks
    {
        public static List<Landmark> Find(BuildResult r, Land land)
        {
            var w = r.world; Size s = w.size; int n = s.N, W = s.W, H = s.H; var found = new List<Landmark>(); float[] z = w.height; float cells = 1000f / w.cell;
            void Add(string name, int i, float up) { if (i >= 0) found.Add(new Landmark { name = name, x = (i % W + 0.5f) / W, z = (i / W + 0.5f) / H, up = up }); }
            int Best(Func<int, float> f) { int b = -1; float most = 0f; for (int i = 0; i < n; i++) { float v = f(i); if (v > most) { most = v; b = i; } } return b; }
            float[] volcanic = Grid.Resample(land.volcanism, land.size, land.cell, s, w.cell, false), canyon = Grid.Blur(w.canyon, s, 1.2f * cells), dolomite = new float[n], delta = new float[n]; for (int i = 0; i < n; i++) { dolomite[i] = w.dolomite[i] * w.ruggedness[i]; delta[i] = w.delta[i] ? 1f : 0f; } dolomite = Grid.Blur(dolomite, s, 1.2f * cells); delta = Grid.Blur(delta, s, cells);
            var near = Grid.Distance(w.outlet, s, null); var dry = new bool[n]; for (int i = 0; i < n; i++) dry[i] = !w.outlet[i]; var shore = Grid.Distance(dry, s, null);

            Add("Highest peak", Best(i => z[i]), 700f);
            Add("Volcano", Best(i => z[i] > 100f ? volcanic[i] * Math.Min(z[i] / 1500f, 1f) : 0f), 700f);
            var lake = new bool[n]; for (int i = 0; i < n; i++) lake[i] = r.water.kind[i] == 3; var label = new int[n]; var areas = new List<int>(); Grid.Label(lake, s, label, areas);
            Add("Mountain lake", Best(i => lake[i] ? Math.Min(areas[label[i]] * w.cell * w.cell / 1e6f, 12f) * (0.2f + Math.Min(Math.Max(z[i], 0f) / 800f, 1f)) * (1f + 0.01f * (w.filled[i] - z[i])) : 0f), 900f);
            // deep water with high ground close by, away from the open sea
            var wide = Math.Max(3, (int)(4f * cells) | 1); var walls = Grid.MaxFilter(z, s, wide); Add("Fjord", Best(i => w.outlet[i] && z[i] < -100f && shore[i] < 2.5f * cells ? Math.Min(-z[i], 900f) * Math.Min(walls[i], 1500f) : 0f), 700f);
            Add("Canyon", Best(i => z[i] > 0f ? canyon[i] : 0f), 350f);
            Add("Pale towers", Best(i => z[i] > 0f ? dolomite[i] : 0f), 600f);
            Add("Great river", Best(i => r.water.kind[i] == 4 && near[i] > 4f * cells ? w.flow[i] : 0f), 500f);
            Add("River delta", Best(i => delta[i]), 600f);
            Add("Polar ice", Best(i => z[i] > 0f && Math.Abs(2f * (i / W) / H - 1f) > 0.85f ? z[i] : 0f), 500f);
            return found;
        }

        public static string Write(List<Landmark> l) { var b = new StringBuilder(); foreach (var p in l) b.Append(p.name).Append(';').Append(p.x.ToString("0.00000", CultureInfo.InvariantCulture)).Append(';').Append(p.z.ToString("0.00000", CultureInfo.InvariantCulture)).Append(';').Append(p.up.ToString("0", CultureInfo.InvariantCulture)).Append('\n'); return b.ToString(); }

        public static List<Landmark> Read(string text)
        {
            var l = new List<Landmark>(); bool F(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            foreach (var line in (text ?? "").Split('\n')) { var p = line.Trim().Split(';'); if (p.Length == 4 && p[0].Length > 0 && F(p[1], out float x) && F(p[2], out float z) && F(p[3], out float up)) l.Add(new Landmark { name = p[0], x = x, z = z, up = up }); }
            return l;
        }
    }
}
