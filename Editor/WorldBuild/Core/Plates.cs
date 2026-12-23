using System;
using System.Collections.Generic;
using System.Threading;

namespace WorldBuild
{
    [Serializable]
    public class PlateSettings
    {
        public float landShare = 0.42f;         // of the map
        public float plateSpacing = 47f;        // km between the middles of plates
        public float travel = 28f;              // km a plate slides, about
        public float continentShare = 0.67f;    // of the plates carry land
        public int steps = 30, hotSpots = 6;
        public int tries = 40;                  // worlds tried coarsely; the best one is made
        public PlateSettings Copy() => (PlateSettings)MemberwiseClone();
    }

    // Per cell, km; collision 0..1; plate: which one; distance: km from the last collision front, negative on the side that went under
    public sealed class PlateResult { public Size size; public float cell; public float[] height, volcanism, collision, plate, distance; public int plates; }

    public struct HotSpot { public double z, x, height, phase; public int pulses; }

    // A short simulation of moving plates (psim.py). Every plate is a stiff sheet that carries its own land. Each step the sheets slide a
    // little: where two overlap one goes under (sea floor always under land; two lands crumple and brake each other), where they part there
    // is new sea floor. Hot spots stay where they are while the plates slide over them, and leave chains of islands.
    public sealed class PlateSim
    {
        public readonly Size size; readonly int W, H, N, n, steps, seed; readonly float D;      // D: km per cell
        public readonly double[] vz, vx, turn; public readonly List<HotSpot> hot = new List<HotSpot>();
        readonly double[] cz, cx, th, tz, tx, land; readonly float[] crust, spot, vary; readonly float[][] own, up, melt, age;
        float[] flux, dist; readonly int[] top, under, near; readonly float[] ctop, cunder, lift, rise; readonly bool[] gap, two;     // Step's own, made once

        public PlateSim(int[] plate, int plates, float[] ground, Size s, float km, int steps, int seed, double x0, double z0)
        {
            size = s; W = s.W; H = s.H; N = s.N; n = plates; D = km; this.steps = steps; this.seed = seed;
            vz = new double[n]; vx = new double[n]; turn = new double[n]; cz = new double[n]; cx = new double[n]; th = new double[n]; tz = new double[n]; tx = new double[n]; land = new double[n]; own = new float[n][]; up = new float[n][]; melt = new float[n][]; age = new float[n][];
            crust = Grid.Blur(ground, s, 1f / D); for (int i = 0; i < N; i++) crust[i] = Grid.Smooth(-90f, 40f, crust[i]);
            var cells = new int[n]; for (int i = 0; i < N; i++) { int b = plate[i]; cells[b]++; cz[b] += i / W; cx[b] += i % W; land[b] += crust[i]; }
            for (int b = 0; b < n; b++) { int c = Math.Max(cells[b], 1); cz[b] *= (double)D / c; cx[b] *= (double)D / c; land[b] = land[b] / c + 1e-3 * b; own[b] = new float[N]; up[b] = new float[N]; melt[b] = new float[N]; age[b] = new float[N]; for (int i = 0; i < N; i++) { own[b][i] = plate[i] == b ? 1f : 0f; age[b][i] = -1f; } }
            spot = WorldNoise.Fbm(s, x0, z0, D, 9f, 3, 77 + seed); vary = WorldNoise.Fbm(s, x0, z0, D, 30f, 2, 78 + seed); for (int i = 0; i < N; i++) { spot[i] = Grid.Smooth(0.12f, 0.62f, spot[i]); vary[i] = Math.Min(Math.Max(1f + 0.7f * vary[i], 0.45f), 1.6f); }
            top = new int[N]; under = new int[N]; near = new int[N]; ctop = new float[N]; cunder = new float[N]; lift = new float[N]; rise = new float[N]; gap = new bool[N]; two = new bool[N];
            flux = new float[N]; dist = new float[N]; for (int i = 0; i < N; i++) dist[i] = 99f;
        }

        // a grid read between its cells, km; outside: its edge, or a value
        float Edge(float[] a, double z, double x) { z /= D; x /= D; return Read(a, z < 0 ? 0 : z > H - 1 ? H - 1 : z, x < 0 ? 0 : x > W - 1 ? W - 1 : x); }
        float Take(float[] a, double z, double x, float outside) { z /= D; x /= D; return z < 0 || x < 0 || z > H - 1 || x > W - 1 ? outside : Read(a, z, x); }
        float Read(float[] a, double z, double x) { int iz = (int)z, ix = (int)x, i = iz * W + ix, r = ix + 1 < W ? 1 : 0, u = iz + 1 < H ? W : 0; double fz = z - iz, fx = x - ix; return (float)((a[i] * (1 - fx) + a[i + r] * fx) * (1 - fz) + (a[i + u] * (1 - fx) + a[i + u + r] * fx) * fz); }

        // The part of the grid, km, where a map is not zero, and a cell more; outside it reading the map gives 0 without looking
        struct Frame
        {
            double z0, x0, z1, x1;
            public Frame(float[] a, Size s, float km)
            {
                int u = s.H, l = s.W, d = -1, r = -1; for (int z = 0, i = 0; z < s.H; z++) for (int x = 0; x < s.W; x++, i++) if (a[i] != 0f) { if (z < u) u = z; d = z; if (x < l) l = x; if (x > r) r = x; }
                bool none = d < 0; z0 = none ? 1e9 : (u - 1.01) * km; x0 = (l - 1.01) * km; z1 = none ? 1e9 : (d + 1.01) * km; x1 = (r + 1.01) * km; if (u == 0) z0 = -1e9; if (l == 0) x0 = -1e9; if (d == s.H - 1) z1 = 1e9; if (r == s.W - 1) x1 = 1e9;     // edges run on
            }
            // the same for each plate's part of a map of plates
            public static Frame[] Of(int[] top, int n, Size s, float km)
            {
                var f = new Frame[n]; var l = new int[n]; var r = new int[n]; var d = new int[n]; var u = new int[n]; for (int b = 0; b < n; b++) { l[b] = s.W; r[b] = d[b] = -1; u[b] = s.H; }
                for (int z = 0, i = 0; z < s.H; z++) for (int x = 0; x < s.W; x++, i++) { int b = top[i]; if (z < u[b]) u[b] = z; d[b] = z; if (x < l[b]) l[b] = x; if (x > r[b]) r[b] = x; }
                for (int b = 0; b < n; b++) { bool none = d[b] < 0; f[b].z0 = none ? 1e9 : (u[b] - 1.01) * km; f[b].z1 = (d[b] + 1.01) * km; f[b].x0 = (l[b] - 1.01) * km; f[b].x1 = (r[b] + 1.01) * km; }
                return f;
            }
            public bool Has(double z, double x) => z >= z0 && z <= z1 && x >= x0 && x <= x1;
        }

        // how much of the place belongs to plate b; outside the map -1
        float Share(int[] top, int b, double z, double x) { z /= D; x /= D; if (z < 0 || x < 0 || z > H - 1 || x > W - 1) return -1f; int iz = (int)z, ix = (int)x, i = iz * W + ix, r = ix + 1 < W ? 1 : 0, u = iz + 1 < H ? W : 0; double fz = z - iz, fx = x - ix; return (float)(((top[i] == b ? 1 - fx : 0) + (top[i + r] == b ? fx : 0)) * (1 - fz) + ((top[i + u] == b ? 1 - fx : 0) + (top[i + u + r] == b ? fx : 0)) * fz); }

        static double Bell(double q, double at, double wide) { q = (q - at) / wide; return Math.Exp(-q * q); }

        static float[] Box(float[] a, Size s, int k)
        {
            int r = k / 2, w = s.W, h = s.H; int M(int i, int m) => i < 0 ? -1 - i : i >= m ? 2 * m - 1 - i : i; var t = new float[s.N]; var o = new float[s.N];
            for (int z = 0; z < h; z++) for (int x = 0; x < w; x++) { float v = 0; for (int d = -r; d <= r; d++) v += a[z * w + M(x + d, w)]; t[z * w + x] = v; }
            for (int z = 0; z < h; z++) for (int x = 0; x < w; x++) { float v = 0; for (int d = -r; d <= r; d++) v += t[M(z + d, h) * w + x]; o[z * w + x] = v / (k * k); }
            return o;
        }

        public void Step(int it)
        {
            var c = new double[n]; var s = new double[n]; for (int b = 0; b < n; b++) { tz[b] += vz[b]; tx[b] += vx[b]; th[b] += turn[b]; c[b] = Math.Cos(th[b]); s[b] = Math.Sin(th[b]); }
            void Home(int b, int i, out double z, out double x) { double dz = i / W * (double)D - cz[b] - tz[b], dx = i % W * (double)D - cx[b] - tx[b]; z = cz[b] + c[b] * dz - s[b] * dx; x = cx[b] + s[b] * dz + c[b] * dx; }

            // who lies on top at each place, and who under it
            var frames = new Frame[n]; for (int b = 0; b < n; b++) frames[b] = new Frame(own[b], size, D);
            Rows.Run(H, (r0, r1) =>
            {
                for (int i = r0 * W; i < r1 * W; i++)
                {
                    int a = -1, u = -1; double pa = -1, pu = -1; float ca = 0, cu = 0;
                    for (int b = 0; b < n; b++)
                    {
                        Home(b, i, out double z, out double x); if (!frames[b].Has(z, x) || !(Edge(own[b], z, x) > 0.5f)) continue; float k = Edge(crust, z, x); double p = 1 + (k > 0.4f ? 1 : 0) + land[b] * 0.5;
                        if (p > pa) { u = a; pu = pa; cu = ca; a = b; pa = p; ca = k; } else if (p > pu) { u = b; pu = p; cu = k; }
                    }
                    top[i] = a; under[i] = u; ctop[i] = ca; cunder[i] = cu; gap[i] = a >= 0; two[i] = u >= 0;     // gap: for now, where there is no gap
                }
            });
            Grid.Distance(gap, size, near); for (int i = 0; i < N; i++) if (!gap[i] && near[i] >= 0) { int b = top[near[i]]; Home(b, i, out double z, out double x); under[i] = b; ctop[i] = Edge(crust, z, x); }
            for (int i = 0; i < N; i++) if (!gap[i]) { top[i] = Math.Max(under[i], 0); under[i] = -1; }

            // the land that is pushed up and the melt that rises, by the distance from the nearest overlap
            Array.Clear(lift, 0, N); Array.Clear(rise, 0, N); var act = new float[N]; for (int i = 0; i < N; i++) dist[i] = 99f; var pairs = new List<(int a, int b)>(); var hit = new Dictionary<(int, int), double>();
            if (Array.IndexOf(two, true) >= 0)
            {
                var d = Grid.Distance(two, size, near); int k = Math.Max(3, (int)(4 / D) | 1); var wide = new float[N]; for (int i = 0; i < N; i++) wide[i] = two[i] ? 1f : 0f; wide = Box(wide, size, k); var oc = new float[N]; var uc = new float[N];
                for (int i = 0; i < N; i++)
                {
                    int j = near[i], a = top[j], b = under[j]; double z = j / W * (double)D, x = j % W * (double)D;
                    double az = vz[a] - turn[a] * (x - cx[a] - tx[a]), ax = vx[a] + turn[a] * (z - cz[a] - tz[a]), bz = vz[b] - turn[b] * (x - cx[b] - tx[b]), bx = vx[b] + turn[b] * (z - cz[b] - tz[b]);
                    // sliding past each other makes no overlap: speed counts only where the overlap is wide enough
                    act[i] = (float)Math.Min(wide[j] * k * D, Math.Sqrt((az - bz) * (az - bz) + (ax - bx) * (ax - bx)) * 1.15); oc[i] = ctop[j]; uc[i] = cunder[j];
                }
                act = Grid.Blur(act, size, 2.2f / D); uc = Grid.Blur(uc, size, 1.5f / D); oc = Grid.Blur(oc, size, 1.5f / D);
                Rows.Run(H, (r0, r1) =>
                {
                    for (int i = r0 * W; i < r1 * W; i++)
                    {
                        double far = d[i] * D, q = top[i] == top[near[i]] ? far : -far, o = oc[i], u = uc[i]; dist[i] = (float)q; if (far > 60 || act[i] <= 0f) continue;
                        double sub = o * (1 - u) * (95 * Bell(q, 6.5, 4) + 14 * Bell(q, 14, 8)), arc = (1 - o) * (1 - u) * (230 * Bell(q, 6, 2.2) * spot[i] + 12 * Bell(q, 6, 5)), col = o * u * (150 * Bell(q, 0, 4) + 34 * Bell(q, 0, 12));
                        lift[i] = (float)(act[i] * vary[i] * (sub + arc + col) * Math.Exp(-Math.Max(far - 26, 0) / 4)); rise[i] = (float)(act[i] / 9 * (1 - u) * Bell(q, 6.5, 2.8) * (0.35 + 0.65 * spot[i]));
                    }
                });
                for (int i = 0; i < N; i++) if (two[i] && ctop[i] > 0.5f && cunder[i] > 0.5f) { var p = (Math.Min(top[i], under[i]), Math.Max(top[i], under[i])); if (!hit.TryGetValue(p, out double h)) pairs.Add(p); hit[p] = h + D * D; }
            }
            foreach (var h in hot)
            {
                double t = (it + 0.5) / steps, rate = h.height * (0.55 + 0.45 * t) * h.pulses / (steps * 0.1875) * Math.Pow(Math.Max(0, Math.Cos(2 * Math.PI * (h.pulses * t + h.phase))), 4); if (rate <= 0) continue;
                int r = (int)(24 / D) + 1, mz = (int)(h.z / D), mx = (int)(h.x / D);
                for (int z = Math.Max(mz - r, 0); z <= Math.Min(mz + r, H - 1); z++) for (int x = Math.Max(mx - r, 0); x <= Math.Min(mx + r, W - 1); x++) { double a = z * (double)D - h.z, b = x * (double)D - h.x, rr = Math.Sqrt(a * a + b * b); int i = z * W + x; lift[i] += (float)(rate * (Bell(rr, 0, 2.1) + 0.35 * Bell(rr, 0, 4.6)) * (1 - 0.85 * ctop[i])); rise[i] += (float)(rate / 900 * Bell(rr, 0, 3)); }
            }

            // lands that collide brake towards a common motion
            foreach (var (a, b) in pairs)
            {
                double A = Math.Max(land[a] * Sum(own[a]), 1), B = Math.Max(land[b] * Sum(own[b]), 1), mz = (vz[a] * A + vz[b] * B) / (A + B), mx = (vx[a] * A + vx[b] * B) / (A + B), f = 1 - Math.Exp(-hit[(a, b)] / 190);
                vz[a] += (mz - vz[a]) * f; vz[b] += (mz - vz[b]) * f; vx[a] += (mx - vx[a]) * f; vx[b] += (mx - vx[b]) * f; turn[a] *= 1 - f; turn[b] *= 1 - f;
            }

            // each sheet remembers, in its own coordinates, what it still has and what happened to it
            float cool = (float)Math.Exp(-1.4 / steps);
            var parts = Frame.Of(top, n, size, D); double eastEnd = (W - 1) * (double)D, northEnd = (H - 1) * (double)D;
            Rows.Each(n, b =>
            {
                float[] o = own[b], u = up[b], m = melt[b], g = age[b]; var frame = parts[b];
                for (int i = 0; i < N; i++)
                {
                    double dz = i / W * (double)D - cz[b], dx = i % W * (double)D - cx[b], z = cz[b] + tz[b] + c[b] * dz + s[b] * dx, x = cx[b] + tx[b] - s[b] * dz + c[b] * dx;
                    if (z >= 0 && x >= 0 && z <= northEnd && x <= eastEnd && !frame.Has(z, x)) { o[i] = 0f; m[i] *= cool; continue; }
                    float now = Share(top, b, z, x); bool was = o[i] > 0.5f, has = now < 0f ? was : now > 0.5f;
                    if (now >= 0f) o[i] = has ? 1f : 0f; if (has && !was) g[i] = it; m[i] *= cool; if (has) { u[i] += Take(lift, z, x, 0f); m[i] += Take(rise, z, x, 0f); }
                }
            });
            for (int i = 0; i < N; i++) flux[i] = 0.9f * flux[i] + act[i] * (float)Math.Exp(-Math.Abs(dist[i]) / 3);
        }
        static double Sum(float[] a) { double s = 0; foreach (float v in a) s += v; return s; }

        // The world as it now lies, on a grid that may be finer; first: where its first cell lies, km
        public PlateResult Read(float[] ground, Size to, float km, double first)
        {
            int m = to.N; var far = Grid.Blur(ground, to, 5f / km); var g = new float[m]; for (int i = 0; i < m; i++) { float e = ground[i]; g[i] = e > 0f ? Math.Max(0.72f * far[i] + 0.8f * (e - far[i]), Math.Min(e, 6f)) : e; }
            var floor = WorldNoise.Fbm(to, 0, 0, km, 16f, 5, 91 + seed); var mask = new float[n][]; var isNew = new float[n][]; var ages = new float[n][]; var ups = new float[n][]; var glow = new float[n][]; var frames = new Frame[n];     // glow: warmth of young crust
            Rows.Each(n, b => { mask[b] = Grid.Blur(own[b], size, 0.9f); frames[b] = new Frame(mask[b], size, D); ups[b] = Grid.Blur(up[b], size, 0.6f); var k = new float[N]; var a = new float[N]; var w = new float[N]; for (int i = 0; i < N; i++) { bool y = age[b][i] >= 0f; k[i] = y ? 1f : 0f; a[i] = y ? age[b][i] : -60f; w[i] = y ? (float)Math.Exp(-(steps - age[b][i]) / steps * 7) : 0f; } isNew[b] = Grid.Blur(k, size, 0.8f); ages[b] = a; glow[b] = w; });
            float most = 1e-6f; foreach (float f in flux) most = Math.Max(most, f); var c = new double[n]; var s = new double[n]; for (int b = 0; b < n; b++) { c[b] = Math.Cos(th[b]); s[b] = Math.Sin(th[b]); }
            var r = new PlateResult { size = to, cell = km, plates = n, height = new float[m], volcanism = new float[m], collision = new float[m], plate = new float[m], distance = new float[m] };
            Rows.Run(to.H, (r0, r1) =>
            {
                for (int i = r0 * to.W; i < r1 * to.W; i++)
                {
                    double wz = i / to.W * (double)km + first, wx = i % to.W * (double)km + first, num = 0, den = 1e-6, best = -1, oz = 0, ox = 0; int who = 0;
                    for (int b = 0; b < n; b++)
                    {
                        double dz = wz - cz[b] - tz[b], dx = wx - cx[b] - tx[b], z = cz[b] + c[b] * dz - s[b] * dx, x = cx[b] + s[b] * dz + c[b] * dx, w = !frames[b].Has(z, x) ? 0 : Math.Min(Math.Max((Edge(mask[b], z, x) - 0.12) / 0.76, 0), 1); w *= w; if (w > best) { best = w; who = b; oz = z; ox = x; } if (w <= 0) continue;
                        double h = Fine(g, to, (z - first) / km, (x - first) / km), k = Edge(isNew[b], z, x), young = Math.Min(Math.Max(1 - (steps - Edge(ages[b], z, x)) / steps, 0), 1), sea = -760 + 430 * Math.Pow(young, 1.5) + 110 * floor[i];
                        num += w * (h * (1 - k) + (Math.Min(h, 0) * 0.2 + sea) * k + Take(ups[b], z, x, 0f)); den += w;
                    }
                    double y = num / den, f = Edge(flux, wz, wx) / most, q = Edge(dist, wz, wx); if (y < 150) y -= 750 * Bell(q, -2.2, 2) * Math.Min(Math.Max(f * 2, 0), 1);     // the trench
                    double v = Take(melt[who], oz, ox, 0f) + 0.55 * Take(glow[who], oz, ox, 0f);
                    r.height[i] = (float)y; r.collision[i] = (float)f; r.distance[i] = (float)q; r.plate[i] = who; r.volcanism[i] = (float)(1 - Math.Exp(-1.6 * v));
                }
            });
            return r;
        }
        static double Fine(float[] a, Size s, double z, double x)
        {
            z = z < 0 ? 0 : z > s.H - 1 ? s.H - 1 : z; x = x < 0 ? 0 : x > s.W - 1 ? s.W - 1 : x; int iz = (int)z, ix = (int)x, i = iz * s.W + ix, r = ix + 1 < s.W ? 1 : 0, u = iz + 1 < s.H ? s.W : 0; double fz = z - iz, fx = x - ix; return (a[i] * (1 - fx) + a[i + r] * fx) * (1 - fz) + (a[i + u] * (1 - fx) + a[i + u + r] * fx) * fz;
        }
    }

    // New plates from a seed (bigw.py): many are thrown, slid and judged on a coarse grid, and the best is made in full.
    public static class Plates
    {
        const int kFinal = 8;                   // tries that are moved in full
        const float kMargin = 36f;              // km around the map, so nothing slides in from an empty edge

        struct Chance { int seed, salt, i; public Chance(int seed, int salt) { this.seed = seed; this.salt = salt; i = 0; } public double Next() => WorldNoise.Hash(i++, salt, seed) / 4294967296.0; public double Between(double a, double b) => a + (b - a) * Next(); }

        public static PlateResult Make(int seed, Size size, float cellKm, PlateSettings s, Action<float, string> progress, CancellationToken stop)
        {
            int done = 0, tries = Math.Max(s.tries, 1), last = Math.Min(kFinal, tries), factor = Math.Max(1, (int)Math.Round(2f / 3f / cellKm)); var score = new double[tries]; float coarse = 2f, full = cellKm * factor;
            Size Cells(float km) => new Size((int)Math.Ceiling(size.W * cellKm / km - 1e-3), (int)Math.Ceiling(size.H * cellKm / km - 1e-3)); Size small = Cells(coarse), whole = Cells(full);
            Rows.Each(tries, t => { stop.ThrowIfCancellationRequested(); score[t] = Score(One(seed, t, small, coarse, 1, 14, s, null, stop), s); progress?.Invoke(0.3f * Interlocked.Increment(ref done) / tries, "Plates: trying worlds"); });

            // a coarse try is only a hint of the world it becomes: the best few move in full and are judged again
            var order = new int[tries]; for (int t = 0; t < tries; t++) order[t] = t; Array.Sort(order, (a, b) => score[a] != score[b] ? score[b].CompareTo(score[a]) : a.CompareTo(b)); var again = new double[last]; done = 0;
            Rows.Each(last, k => { again[k] = Score(One(seed, order[k], whole, full, 1, s.steps, s, null, stop), s); progress?.Invoke(0.3f + 0.4f * Interlocked.Increment(ref done) / last, "Plates: the best of them"); });
            int best = 0; for (int k = 1; k < last; k++) if (again[k] > again[best]) best = k;
            return One(seed, order[best], size, cellKm, factor, s.steps, s, progress, stop);
        }

        static PlateResult One(int seed, int attempt, Size size, float km, int factor, int steps, PlateSettings set, Action<float, string> progress, CancellationToken stop)
        {
            float D = km * factor; int pad = (int)Math.Round(kMargin / D), noise = unchecked(seed * 1000 + attempt * 17); var s = new Size((size.W + factor - 1) / factor + 2 * pad, (size.H + factor - 1) / factor + 2 * pad); double wide = s.W * (double)D, high = s.H * (double)D; var r = new Chance(seed, 9000 + attempt);
            var at = new List<(double z, double x)>(); for (int t = 0; t < 6000; t++) { double z = r.Between(0, high), x = r.Between(0, wide); bool free = true; foreach (var p in at) free &= (p.z - z) * (p.z - z) + (p.x - x) * (p.x - x) > set.plateSpacing * set.plateSpacing; if (free) at.Add((z, x)); }
            int n = at.Count; var carries = new bool[n]; for (int b = 0; b < n; b++) carries[b] = r.Next() < set.continentShare;

            // each place belongs to the nearest plate; land lies in the middle of the plates that carry it
            var plate = new int[s.N]; Rows.Run(s.H, (a, e) => { for (int i = a * s.W; i < e * s.W; i++) { double z = i / s.W * (double)D, x = i % s.W * (double)D, d = double.MaxValue; for (int b = 0; b < n; b++) { double q = (at[b].z - z) * (at[b].z - z) + (at[b].x - x) * (at[b].x - x); if (q < d) { d = q; plate[i] = b; } } } });
            var edge = new bool[s.N]; for (int i = 0; i < s.N; i++) for (int dz = -1; dz <= 1; dz++) for (int dx = -1; dx <= 1; dx++) { int z = i / s.W + dz, x = i % s.W + dx; if (z >= 0 && x >= 0 && z < s.H && x < s.W) edge[i] |= plate[z * s.W + x] != plate[i]; }
            var de = Grid.Distance(edge, s, null); float[] side = WorldNoise.Fbm(s, 0, 0, D, 60f, 2, 3 + noise), bays = WorldNoise.Fbm(s, 0, 0, D, 34f, 3, 9 + noise), v = new float[s.N];
            for (int i = 0; i < s.N; i++) v[i] = carries[plate[i]] ? Math.Min(Math.Max((de[i] * D - 4.5f - 9f * Math.Min(Math.Max(0.35f + 1.2f * side[i], 0f), 1f)) / 9f + 0.35f * bays[i], -1f), 1f) : -1f;
            v = Grid.Blur(v, s, 2.6f / D); var ground = new float[s.N]; var sea = new bool[s.N]; for (int i = 0; i < s.N; i++) { ground[i] = v[i] > 0f ? 170f * v[i] : 680f * v[i]; sea[i] = !(v[i] < -0.2f); }
            var sim = new PlateSim(plate, n, ground, s, D, steps, noise, 0, 0); for (int b = 0; b < n; b++) { double a = r.Between(0, 2 * Math.PI), speed = r.Between(0.45, 1) * set.travel / steps; sim.vz[b] = Math.Sin(a) * speed; sim.vx[b] = Math.Cos(a) * speed; sim.turn[b] = r.Between(-1, 1) * 0.16 / steps; }

            // hot spots in open sea, well apart
            var open = Grid.Distance(sea, s, null); for (int i = 0; i < s.N; i++) { double z = i / s.W * D, x = i % s.W * D; open[i] = z < kMargin + 12 || x < kMargin + 8 || z > high - kMargin - 12 || x > wide - kMargin - 8 ? 0f : Math.Min(open[i] * D, 15f) + 5f * (WorldNoise.Hash((int)(z / 2), (int)(x / 2), 61 + noise) / 4294967296f); }
            for (int t = 0; t < set.hotSpots; t++) { int j = 0; for (int i = 1; i < s.N; i++) if (open[i] > open[j]) j = i; if (open[j] < 9f) break; double z = j / s.W * (double)D, x = j % s.W * (double)D; sim.hot.Add(new HotSpot { z = z, x = x, height = r.Between(1350, 1900), phase = r.Next(), pulses = 3 + (int)(r.Next() * 2) }); for (int i = 0; i < s.N; i++) { double a = i / s.W * (double)D - z, b = i % s.W * (double)D - x; if (a * a + b * b < 42 * 42) open[i] = 0f; } }

            for (int i = 0; i < steps; i++) { stop.ThrowIfCancellationRequested(); progress?.Invoke(0.7f + 0.25f * i / steps, "Plates: moving"); sim.Step(i); }
            var full = new Size(s.W * factor, s.H * factor); var fine = factor == 1 ? ground : Grid.Resample(ground, s, D, full, km, true); var all = sim.Read(fine, full, km, (1 - factor) * 0.5 * km);
            float[] Cut(float[] a) { var o = new float[size.N]; for (int z = 0; z < size.H; z++) Array.Copy(a, (z + pad * factor) * full.W + pad * factor, o, z * size.W, size.W); return o; }
            var w = new PlateResult { size = size, cell = km, plates = n, height = Cut(all.height), volcanism = Cut(Grid.Blur(all.volcanism, full, 1.5f * 2f / 9f / km)), collision = Cut(all.collision), plate = Cut(all.plate), distance = Cut(all.distance) }; Pole(w.height, size, km, noise); return w;
        }

        // A frozen continent along the south edge
        static void Pole(float[] h, Size s, float km, int noise)
        {
            var f = WorldNoise.Fbm(s, 0, 0, km, 45f, 4, 811 + noise); for (int i = 0; i < s.N; i++) { float d = (i / s.W + 0.5f) * km - 8.5f - 9f * f[i]; h[i] = Math.Max(h[i], d < 0f ? Math.Min(-d * 45f, 330f) : -d * 75f); }
        }

        // The right amount of land, not too much of it high, several continents, none too large, and volcanic islands
        static double Score(PlateResult p, PlateSettings set)
        {
            var h = Grid.Blur(p.height, p.size, 0.5f); int n = p.size.N, land = 0, high = 0, top = 0; var m = new bool[n]; for (int i = 0; i < n; i++) if (h[i] > 0f) { m[i] = true; land++; if (h[i] > 650f) high++; if (h[i] > 2800f) top++; } if (land == 0) return -100;
            var label = new int[n]; var areas = new List<int>(); int count = Grid.Label(m, p.size, label, areas); double km2 = p.cell * (double)p.cell; int big = 0, isles = 0, most = 0; var main = new bool[n]; for (int i = 0; i < n; i++) main[i] = m[i] && areas[label[i]] * km2 > 600; var away = Grid.Distance(main, p.size, null); var peak = new float[count + 1]; var near = new float[count + 1]; for (int k = 0; k <= count; k++) near[k] = 1e9f;
            for (int i = 0; i < n; i++) { int k = label[i]; peak[k] = Math.Max(peak[k], h[i]); near[k] = Math.Min(near[k], away[i] * p.cell); }
            for (int k = 1; k <= count; k++) { double a = areas[k] * km2; most = Math.Max(most, areas[k]); if (a > 600) big++; else if (a > 8 && a < 300 && peak[k] > 250f && near[k] > 4f) isles++; }
            float summit = 0; foreach (float v in peak) summit = Math.Max(summit, v); double off = Math.Abs(land / (double)n - set.landShare);
            return -6 * off - 40 * Math.Max(0, off - 0.025) - Math.Max(0, (2500 - summit) / 300) - 25 * Math.Abs(high / (double)land - 0.12) - 12 * Math.Max(0, top / (double)land - 0.015) - 4 * Math.Max(0, most / (double)land - 0.30) + 0.3 * Math.Min(big, 8) + 0.1 * Math.Min(isles, 10) - Math.Max(0, 5 - big) - 0.5 * Math.Max(0, 3 - isles);
        }
    }
}
