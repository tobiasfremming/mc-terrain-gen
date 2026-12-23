using System;
using System.Collections.Generic;
using System.Linq;
using WorldBuild;

static class MeanderTests
{
    // Land that falls gently to the sea in the east, with one river along its middle. side: how steeply the ground rises away from the river
    static World Valley(float side)
    {
        var s = new Size(260, 120); int n = s.N; var w = new World { size = s, cell = 75f, height = new float[n], flow = new float[n], sediment = new float[n], rain = new float[n], temperature = new float[n], canyon = new float[n], dolomite = new float[n], ruggedness = new float[n], sand = new float[n], filled = new float[n], seaBed = new float[n], yield = new float[n], receiver = new int[n], order = new int[n], outlet = new bool[n], delta = new bool[n], channel = new bool[n] };
        for (int i = 0; i < n; i++) { int x = i % 260, z = i / 260; bool o = x >= 250 || x == 0 || z == 0 || z == 119; w.outlet[i] = o; w.seaBed[i] = -20f; w.rain[i] = 1f; w.yield[i] = 1f; w.height[i] = o ? 0f : 3f + (250 - x) * 75f * 0.003f + Math.Abs(z - 60) * 75f * side; }
        Shape.Reroute(w); return w;
    }
    static List<int> River(World w) { int at = -1; for (int i = 0; i < w.size.N; i++) if (!w.outlet[i] && w.outlet[Math.Max(w.receiver[i], 0)] && (at < 0 || w.flow[i] > w.flow[at])) at = i; var l = new List<int> { at }; var from = new Dictionary<int, int>(); for (int i = 0; i < w.size.N; i++) { int r = w.receiver[i]; if (r >= 0 && !w.outlet[i] && (!from.TryGetValue(r, out int b) || w.flow[i] > w.flow[b])) from[r] = i; } while (from.TryGetValue(at, out int u) && w.flow[u] > 6e6f) l.Add(at = u); return l; }
    static double Bends(World w, List<int> r) { double d = 0; int W = w.size.W; double Far(int a, int b) => Math.Sqrt(Math.Pow(a % W - b % W, 2) + Math.Pow(a / W - b / W, 2)); for (int k = 1; k < r.Count; k++) d += Far(r[k - 1], r[k]); return d / Far(r[0], r[r.Count - 1]); }
    static WorldSettings S(float bends) => new WorldSettings { riverBends = bends };

    public static void NoneLeavesTheWorldAlone() { var w = Valley(0.004f); var z = (float[])w.height.Clone(); Meanders.Carve(w, S(0f)); Check.True(z.SequenceEqual(w.height), "the ground changed"); }
    public static void APlainRiverRunsInBends()
    {
        var w = Valley(0.004f); double before = Bends(w, River(w)); float q = w.flow[River(w)[0]]; Meanders.Carve(w, S(1f)); var r = River(w); double b = Bends(w, r); Console.WriteLine($"      {before:0.00} -> {b:0.00} times as long as the straight way, {r.Count} cells"); Check.True(b > 1.35 && b < 3.5, "bends " + b); Check.True(w.flow[r[0]] > 0.9f * q, "the water went another way");
        int most = 0; for (int k = 1, run = 0; k + 1 < r.Count; k++) { run = r[k] - r[k - 1] == r[k + 1] - r[k] ? run + 1 : 0; most = Math.Max(most, run); } Check.True(most * 75 <= 1200, $"{most * 75} m dead straight");
        for (int k = 1; k < r.Count; k++) Check.True(w.height[r[k]] >= w.height[r[k - 1]], "it runs uphill"); var m = Water.Make(w, S(1f)); var p = Water.Check(w, m); Check.True(p.Count == 0, p.FirstOrDefault());
    }
    public static void OldBedsLeaveNoPuddles() { var w = Valley(0.004f); Meanders.Carve(w, S(1f)); int wet = Water.Make(w, S(1f)).kind.Count(k => k == 3); Check.Equal(0, wet, "cells of standing water on a plain without lakes"); }
    public static void HillsHoldTheRiver() { var w = Valley(0.5f); Meanders.Carve(w, S(1f)); foreach (int i in River(w)) Check.True(Math.Abs(i / 260 - 60) <= 2, $"the river left its valley: row {i / 260}"); }
    public static void TheSameEveryTime() { var a = Valley(0.004f); var b = Valley(0.004f); int t = Rows.Threads; Meanders.Carve(a, S(1f)); try { Rows.Threads = 1; Meanders.Carve(b, S(1f)); } finally { Rows.Threads = t; } Check.True(a.height.SequenceEqual(b.height) && a.receiver.SequenceEqual(b.receiver), "differs"); }
    public static void ARealWorldStaysWhole()
    {
        var s = ErosionTests.Coarse(); s.riverBends = 1f; var r = WorldBuilder.Build(ErosionTests.Crop(), s, null, default); Check.True(r.problems.Count == 0, r.problems.Count + ": " + r.problems.FirstOrDefault()); Check.True(r.world.height.All(v => !float.IsNaN(v)), "heights");
    }
    // The sand off a delta slopes down to the deep instead of ending in a cliff
    public static void DeltasHaveNoRim()
    {
        var s = new Size(120, 60); int n = s.N; var w = Valley(0.004f); for (int i = 0; i < w.size.N; i++) w.seaBed[i] = -600f; w.size = new Size(260, 120); var set = S(0f); for (int i = 0; i < w.size.N; i++) if (i % 260 >= 150) { w.outlet[i] = true; w.height[i] = 0f; } Shape.Reroute(w); Shape.Deltas(w, set); Check.True(w.delta.Any(d => d), "no delta"); float worst = 0f;
        var far = Grid.Distance(w.delta, w.size, null); for (int i = 0; i < w.size.N - 1; i++) if (w.outlet[i] && w.outlet[i + 1] && !w.delta[i] && !w.delta[i + 1] && i % 260 > 151 && i % 260 < 258 && far[i] * 75f > 300f) worst = Math.Max(worst, Math.Abs(w.height[i + 1] - w.height[i]) / 75f); Console.WriteLine($"      steepest {worst:0.00} m per m"); Check.True(worst <= 0.45f, $"{worst} m per m");
    }
}
