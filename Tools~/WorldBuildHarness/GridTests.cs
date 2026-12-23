using System;
using System.Collections.Generic;
using System.Linq;
using WorldBuild;

static class GridTests
{
    const float C = 149333f / 672f;
    static float[] Land(out Size s) => Check.Golden("land", out s);

    public static void CubicResampleMatches() { var a = Land(out var s); Check.Near("resample", Grid.Resample(a, s, C, new Size(180, 140), 150f, true)); }
    public static void LinearResampleMatches() { var a = Land(out var s); Check.Near("resample_linear", Grid.Resample(a, s, C, new Size(180, 140), 150f, false)); }
    public static void SmallBlurMatches() { var a = Land(out var s); Check.Near("blur_1.6", Grid.Blur(a, s, 1.6f)); }
    public static void WideBlurMatches() { var a = Land(out var s); Check.Near("blur_20", Grid.Blur(a, s, 20f)); }
    public static void MaxFilterMatches() { var a = Land(out var s); Check.Near("max_9", Grid.MaxFilter(a, s, 9), 0); }
    public static void DistanceMatches()
    {
        var a = Land(out var s); var sea = a.Select(v => v <= 0f).ToArray(); var near = new int[s.N]; var d = Grid.Distance(sea, s, near); var g = Check.Golden("distance", out _);
        for (int i = 0; i < s.N; i++)
        {
            Check.True(Math.Abs(d[i] - g[i]) <= 1e-4 * Math.Max(1f, g[i]), $"distance at {i}: want {g[i]}, got {d[i]}"); int n = near[i]; Check.True(sea[n], "nearest is not a target");
            Check.True(Math.Abs(Math.Sqrt(Math.Pow(n % s.W - i % s.W, 2) + Math.Pow(n / s.W - i / s.W, 2)) - d[i]) < 1e-3, "nearest is not at the distance");
        }
    }
    public static void DistanceWithoutTargets() { var s = new Size(5, 4); var near = new int[s.N]; var d = Grid.Distance(new bool[s.N], s, near); Check.True(d.All(v => v >= 1e6f && !float.IsInfinity(v)) && near.All(n => n == -1), "no target: far away, nearest -1"); }
    public static void LabelsMatch()
    {
        var a = Land(out var s); var l = new int[s.N]; var areas = new List<int>(); int n = Grid.Label(a.Select(v => v <= 0f).ToArray(), s, l, areas); var g = Check.Golden("label", out _);
        Check.Equal((int)g.Max(), n, "bodies"); for (int k = 1; k <= n; k++) Check.Equal(g.Count(v => v == k), areas[k], "area of " + k); for (int i = 0; i < s.N; i++) Check.Equal((int)g[i], l[i], "label at " + i);
    }
    public static void NoiseMatches() { Check.Near("fbm_15000_5_7", WorldNoise.Fbm(new Size(128, 96), -44444.0 + 75, -24667.0 + 75, 150f, 15000f, 5, 7)); }
}
