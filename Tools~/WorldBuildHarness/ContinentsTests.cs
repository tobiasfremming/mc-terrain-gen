using System;
using System.Collections.Generic;
using System.Linq;
using WorldBuild;

static class ContinentsTests
{
    static readonly Size Map = new Size(1200, 672); const float C = WorldBuilder.kLandCell; static readonly Dictionary<int, Land> _made = new Dictionary<int, Land>();
    public static Land Made(int seed) { if (!_made.TryGetValue(seed, out var l)) _made[seed] = l = Continents.Make(seed, Map, C, new PlateSettings(), null, default); return l; }

    public static void TheMapsDetailIsAsRough()
    {
        var g = Check.Golden("m_detail", out _); for (int seed = 1; seed <= 3; seed++) { var e = WorldNoise.WorldMap(Map, C, seed); for (int k = 0; k < 2; k++) { var far = Grid.Blur(e, Map, k == 0 ? 36f : 9.9f); var d = e.Zip(far, (a, b) => (double)a - b).ToArray(); double v = d.Sum(q => q * q) / d.Length, like = 0; int n = 0; int lag = new[] { 9, 4 }[k]; for (int i = 0; i < d.Length; i++) if (i % Map.W + lag < Map.W) { like += d[i] * d[i + lag]; n++; } like /= n * v; double want = g[k * 4 + (k == 0 ? 2 : 1)]; Check.True(Math.Abs(Math.Sqrt(v) / g[k * 4] - 1) < 0.15, $"seed {seed}, {k}: spread {Math.Sqrt(v):0.0}, want {g[k * 4]:0.0}"); Check.True(Math.Abs(like - want) < 0.1, $"seed {seed}, {k}: likeness {like:0.00}, want {want:0.00}"); } }
    }
    public static void LandShareAndHeights() { for (int s = 1; s <= 3; s++) { var h = Made(s).height; double land = h.Count(v => v > 0) / (double)h.Length; float top = h.Max(); Console.WriteLine($"      seed {s}: land {land:P0}, highest {top:0} m, lowest {h.Min():0} m"); Check.True(land >= 0.38 && land <= 0.48, $"seed {s}: land {land:0.000}"); Check.True(top >= 2300 && top <= 4500, $"seed {s}: highest {top}"); } }
    public static void PolesAreColdAndTheSouthIsLand()
    {
        for (int s = 1; s <= 3; s++) { var l = Made(s); int W = Map.W; double south = Enumerable.Range(0, W * 12).Count(i => l.height[i] > 0) / (W * 12.0), north = Enumerable.Range(Map.N - W * 12, W * 12).Count(i => l.height[i] <= 0) / (W * 12.0); float cold = Enumerable.Range(0, W * 12).Max(i => l.temperature[i]); double warm = Enumerable.Range(Map.N / 2 - W * 20, W * 40).Average(i => l.temperature[i]); Check.True(south > 0.8 && north > 0.3 && cold < 0.35f && warm > 0.5, $"seed {s}: land in the south {south:0.00}, sea in the north {north:0.00}, warmest at the pole {cold:0.00}, middle {warm:0.00}"); }
    }
    public static void VolcanoesAreRareButThere() { for (int s = 1; s <= 3; s++) { var l = Made(s); int land = 0, hot = 0; for (int i = 0; i < Map.N; i++) if (l.height[i] > 0) { land++; if (l.volcanism[i] > 0.4f) hot++; } double q = hot / (double)land; Console.WriteLine($"      seed {s}: volcanic {q:P1} of the land"); Check.True(q >= 0.04 && q <= 0.12, $"seed {s}: {q:0.000}"); } }
    public static void ASecondRunIsTheSame() { var a = Made(1); var b = Continents.Make(1, Map, C, new PlateSettings(), null, default); Check.True(a.height.SequenceEqual(b.height) && a.rain.SequenceEqual(b.rain) && a.temperature.SequenceEqual(b.temperature) && a.volcanism.SequenceEqual(b.volcanism), "differs"); }
    public static void TheWholeChainRuns() { for (int seed = 1; seed <= 3; seed++) { var s = WorldTests.Quick(); s.seed = seed; var r = WorldBuilder.Build(Made(seed), s, null, default); Console.WriteLine($"      seed {seed}: plains {r.plains:P0}, hills {r.hills:P0}, mountains {r.mountains:P0}"); Check.True(r.problems.Count == 0, $"seed {seed}: {r.problems.Count} problems: {r.problems.FirstOrDefault()}"); Check.True(r.plains >= 0.12f, $"seed {seed}: plains {r.plains:0.00}"); } }
    public static void SeedZeroIsTheChosenWorld() { var c = WorldTests.Chosen(); Check.True(ReferenceEquals(c, WorldBuilder.MakeLand(new WorldSettings(), c, new PlateSettings(), null, default)), "not the saved land"); try { WorldBuilder.MakeLand(new WorldSettings(), null, new PlateSettings(), null, default); } catch (ArgumentException) { return; } Check.True(false, "no word about the missing land"); }
}
