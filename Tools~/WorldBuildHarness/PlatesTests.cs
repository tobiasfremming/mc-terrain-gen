using System;
using System.Collections.Generic;
using System.Linq;
using WorldBuild;

static class PlatesTests
{
    static readonly Size Map = new Size(400, 224); const float Km = 2f / 3f;
    static readonly Dictionary<int, PlateResult> _made = new Dictionary<int, PlateResult>();
    static PlateResult Made(int seed) { if (!_made.TryGetValue(seed, out var p)) _made[seed] = p = Plates.Make(seed, Map, Km, new PlateSettings(), null, default); return p; }
    static void Seeds(Action<int, PlateResult> test) { for (int s = 1; s <= 4; s++) test(s, Made(s)); }

    public static void HeadOnCollisionMatches()
    {
        var e = Check.Golden("p_land", out var s); var plate = Check.Golden("p_plate", out _).Select(v => (int)v).ToArray(); var sim = new PlateSim(plate, 2, e, s, 1f, 6, 0, 0, 0);
        sim.vz[0] = 0.4; sim.vx[0] = 2.4; sim.vz[1] = -0.3; sim.vx[1] = -2.1; sim.turn[0] = 0.01; sim.turn[1] = -0.015; sim.hot.Add(new HotSpot { z = 14, x = 22, height = 1500, phase = 0.1, pulses = 3 });
        for (int i = 0; i < 6; i++) sim.Step(i); var r = sim.Read(e, s, 1f, 0);
        Check.Near("p_height", r.height, 0.02); Check.Near("p_collision", r.collision, 0.02); Check.Near("p_volcanism", r.volcanism, 0.02); Check.Near("p_own", r.plate, 0.0);
    }
    public static void OneSeedOneWorld() { var a = Made(1); var b = Plates.Make(1, Map, Km, new PlateSettings(), null, default); Check.True(a.height.SequenceEqual(b.height) && a.volcanism.SequenceEqual(b.volcanism) && a.plate.SequenceEqual(b.plate), "a second run differs"); }
    public static void ThreadsDoNotMatter() { int t = Rows.Threads; try { Rows.Threads = 3; var b = Plates.Make(2, Map, Km, new PlateSettings { tries = 2 }, null, default); Rows.Threads = 1; var c = Plates.Make(2, Map, Km, new PlateSettings { tries = 2 }, null, default); Check.True(b.height.SequenceEqual(c.height), "3 threads and 1 differ"); } finally { Rows.Threads = t; } }
    public static void SeedsDiffer()
    {
        for (int a = 1; a <= 4; a++) for (int b = a + 1; b <= 4; b++) { float[] x = Made(a).height, y = Made(b).height; double mx = x.Average(), my = y.Average(), xy = 0, xx = 0, yy = 0; for (int i = 0; i < x.Length; i++) { xy += (x[i] - mx) * (y[i] - my); xx += (x[i] - mx) * (x[i] - mx); yy += (y[i] - my) * (y[i] - my); } double c = xy / Math.Sqrt(xx * yy); Check.True(c < 0.5, $"seeds {a} and {b}: correlation {c:0.00}"); }
    }
    public static void LandShareIsAsAsked() => Seeds((s, p) => { double land = p.height.Count(h => h > 0) / (double)Map.N; Check.True(Math.Abs(land - 0.42) <= 0.05, $"seed {s}: {land:0.000}"); });
    public static void ContinentsAndVolcanicIslands() => Seeds((s, p) =>
    {
        var l = new int[Map.N]; var areas = new List<int>(); int n = Grid.Label(p.height.Select(h => h > 0).ToArray(), Map, l, areas); var top = new float[n + 1]; var glow = new float[n + 1]; for (int i = 0; i < l.Length; i++) { top[l[i]] = Math.Max(top[l[i]], p.height[i]); glow[l[i]] = Math.Max(glow[l[i]], p.volcanism[i]); }
        double km2 = Km * Km; int big = areas.Skip(1).Count(a => a * km2 > 600), isles = Enumerable.Range(1, n).Count(k => areas[k] * km2 > 8 && areas[k] * km2 < 300 && top[k] > 250 && glow[k] > 0.2f);
        Console.WriteLine($"      seed {s}: {p.plates} plates, {big} continents, {isles} volcanic islands, land {p.height.Count(h => h > 0) * 100 / Map.N} %, highest {p.height.Max():0} m"); Check.True(big >= 4 && isles >= 2, $"seed {s}: {big} continents, {isles} volcanic islands");
    });
    public static void RangesLieAtCollisions() => Seeds((s, p) =>
    {
        var near = Grid.Distance(p.collision.Select(c => c > 0.25f).ToArray(), Map, null); int high = 0, at = 0; for (int i = 0; i < near.Length; i++) if (p.height[i] > 1500) { high++; if (near[i] * Km < 20) at++; } Check.True(high > 0 && at >= 0.7 * high, $"seed {s}: {at} of {high} high cells near a collision");
    });
    public static void NoRulerStraightBorders() => Seeds((s, p) =>
    {
        var border = new Dictionary<(int, int), List<(double x, double z)>>(); for (int z = 0; z < Map.H - 1; z++) for (int x = 0; x < Map.W - 1; x++) foreach (int d in new[] { 1, Map.W }) { int a = (int)p.plate[z * Map.W + x], b = (int)p.plate[z * Map.W + x + d]; if (a == b) continue; var k = (Math.Min(a, b), Math.Max(a, b)); if (!border.TryGetValue(k, out var l)) border[k] = l = new List<(double, double)>(); l.Add(((x + (d == 1 ? 0.5 : 0)) * Km, (z + (d == 1 ? 0 : 0.5)) * Km)); }
        foreach (var kv in border)
        {
            var l = kv.Value; double mx = l.Average(q => q.x), mz = l.Average(q => q.z), xx = l.Sum(q => (q.x - mx) * (q.x - mx)), zz = l.Sum(q => (q.z - mz) * (q.z - mz)), xz = l.Sum(q => (q.x - mx) * (q.z - mz)), t = 0.5 * Math.Atan2(2 * xz, xx - zz), c = Math.Cos(t), n = Math.Sin(t);
            double length = l.Max(q => (q.x - mx) * c + (q.z - mz) * n) - l.Min(q => (q.x - mx) * c + (q.z - mz) * n), off = l.Max(q => Math.Abs(-(q.x - mx) * n + (q.z - mz) * c)); Check.True(length < 120 || off > 0.5, $"seed {s}: plates {kv.Key} share a straight border of {length:0} km");
        }
    });
    public static void StopStops() { var c = new System.Threading.CancellationTokenSource(); c.Cancel(); try { Plates.Make(1, Map, Km, new PlateSettings(), null, c.Token); } catch (OperationCanceledException) { return; } Check.True(false, "it went on"); }
}
