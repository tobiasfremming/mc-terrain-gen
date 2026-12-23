using System;
using System.Linq;
using WorldBuild;

static unsafe class FlowTests
{
    static (float[] z, byte[] outlet) Start(out Size s)
    {
        var z = Check.Golden("land", out s); var o = new byte[s.N];
        for (int i = 0; i < s.N; i++) { int x = i % s.W, y = i / s.W; if (z[i] <= 0f || x == 0 || y == 0 || x == s.W - 1 || y == s.H - 1) { o[i] = 1; z[i] = 0f; } }
        return (z, o);
    }
    static int Flood(float[] z, byte[] outlet, Size s, int step, out float[] f, out int[] r, out int[] o)
    {
        f = new float[s.N]; r = new int[s.N]; o = new int[s.N]; var w = new int[4 * s.N];
        fixed (float* pz = z, pf = f) fixed (byte* po = outlet) fixed (int* pr = r, pq = o, pw = w) return Flow.Flood(pz, po, s.W, s.H, step, pf, pr, pq, pw);
    }
    static void Accumulate(int[] r, int[] o, int n, float[] q) { fixed (int* pr = r, po = o) fixed (float* pq = q) Flow.Accumulate(pr, po, n, pq); }

    public static void FloodMatches()
    {
        var (z, outlet) = Start(out var s); int n = Flood(z, outlet, s, 3, out var f, out var r, out var o); Check.Equal(s.N, n, "cells in the order"); Check.Near("flood_filled", f, 1e-6);
        var gr = Check.Golden("flood_receiver", out _); var go = Check.Golden("flood_order", out _); for (int i = 0; i < s.N; i++) { Check.Equal((int)gr[i], r[i], "receiver of " + i); Check.Equal((int)go[i], o[i], "order " + i); }
    }
    public static void FlowMatches() { var (z, outlet) = Start(out var s); int n = Flood(z, outlet, s, 3, out _, out var r, out var o); var q = Check.Golden("flow_rain", out _); Accumulate(r, o, n, q); Check.Near("flow", q, 1e-6); }
    public static void CutMatches()
    {
        var (z, outlet) = Start(out var s); int n = Flood(z, outlet, s, 3, out _, out var r, out var o); var q = Check.Golden("flow", out _); var u = Check.Golden("cut_uplift", out _); var k = Check.Golden("cut_soft", out _); var l = Check.Golden("cut_slope", out _);
        fixed (float* pz = z, pq = q, pu = u, pk = k, pl = l) fixed (int* pr = r, po = o) Flow.Cut(pz, pr, po, n, pq, pu, pk, pl, s.W, 150f, 1f, 0.45f); Check.Near("cut", z, 1e-5);
    }

    static (float[] z, byte[] outlet) Island(Size s)
    {
        var n = WorldNoise.Fbm(s, 0, 0, 100f, 4000f, 6, 17); var z = new float[s.N]; var o = new byte[s.N];
        for (int i = 0; i < s.N; i++) { double x = (i % s.W - s.W / 2.0) / (s.W * .42), y = (i / s.W - s.H / 2.0) / (s.H * .42); z[i] = (float)(500 * (1 - x * x - y * y) + 600 * n[i]); int cx = i % s.W, cy = i / s.W; if (z[i] <= 0 || cx == 0 || cy == 0 || cx == s.W - 1 || cy == s.H - 1) { z[i] = 0; o[i] = 1; } }
        return (z, o);
    }
    public static void EveryCellDrainsDownhill()
    {
        var s = new Size(200, 150); var (z, outlet) = Island(s); int n = Flood(z, outlet, s, 7, out var f, out var r, out var o); Check.Equal(s.N, n, "cells in the order");
        for (int i = 0; i < s.N; i++)
        {
            if (outlet[i] == 1) { Check.Equal(-1, r[i], "receiver of an outlet"); continue; }
            Check.True(f[i] >= z[i], "filled below the ground"); int c = i, steps = 0; while (outlet[c] == 0) { Check.True(r[c] >= 0 && f[r[c]] < f[c], "water does not fall at " + c); c = r[c]; Check.True(++steps < s.N, "a loop"); }
        }
    }
    public static void NoWaterIsLost()
    {
        var s = new Size(200, 150); var (z, outlet) = Island(s); int n = Flood(z, outlet, s, 7, out _, out var r, out var o); var q = Enumerable.Repeat(1f, s.N).ToArray(); Accumulate(r, o, n, q);
        double end = 0; for (int i = 0; i < s.N; i++) if (outlet[i] == 1) end += q[i]; Check.True(Math.Abs(end - s.N) < 1e-3 * s.N, $"rain {s.N}, arrived {end}");
    }
}
