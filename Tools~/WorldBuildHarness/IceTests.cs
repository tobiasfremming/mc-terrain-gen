using System;
using System.Collections.Generic;
using System.Linq;
using WorldBuild;

static class IceTests
{
    static WorldSettings S() => new WorldSettings { cell = 150f, steps = new[] { 10, 6, 3 }, ice = 1f };
    static World Range(float temperature) { var l = ErosionTests.Crop(); l.temperature = Enumerable.Repeat(temperature, l.size.N).ToArray(); var w = Erosion.Run(l, S(), null, default); Shape.Floors(w, S()); return w; }
    static World _before, _after; static void Cold() { if (_after != null) return; _before = Range(0.1f); _after = Range(0.1f); Ice.Carve(_after, S()); }

    public static void NoIceChangesNothing() { var w = Range(0.1f); var z = (float[])w.height.Clone(); var q = (float[])w.flow.Clone(); var s = S(); s.ice = 0f; Ice.Carve(w, s); Check.True(z.SequenceEqual(w.height) && q.SequenceEqual(w.flow), "something changed"); }
    public static void WarmMountainsStay() { var w = Range(0.8f); var z = (float[])w.height.Clone(); Ice.Carve(w, S()); Check.True(z.SequenceEqual(w.height), "warm land was carved"); }
    public static void IceOnlyLowersTheGround() { Cold(); for (int i = 0; i < _before.size.N; i++) if (!_before.outlet[i]) Check.True(_after.height[i] <= _before.height[i] + 1e-3f, "raised at " + i); }
    public static void FjordsRunInland()
    {
        Cold(); int W = _after.size.W; float[] coast = Grid.Distance(_before.outlet, _before.size, null); var arm = new bool[_after.size.N]; for (int i = 0; i < arm.Length; i++) arm[i] = _after.outlet[i] && !_before.outlet[i];
        var label = new int[arm.Length]; var areas = new List<int>(); int n = Grid.Label(arm, _after.size, label, areas); string best = "none"; bool found = false;
        for (int k = 1; k <= n; k++)
        {
            float far = 0, deep = 0; int end = 0; for (int i = 0; i < arm.Length; i++) if (label[i] == k) { if (coast[i] > far) { far = coast[i]; end = i; } deep = Math.Min(deep, _after.height[i]); } double km = far * 0.15, wide = areas[k] * 0.0225 / Math.Max(km, 0.1); if (km < 3) continue;
            float wall = 0; for (int i = 0; i < arm.Length; i++) if (label[i] == k && coast[i] > far * 0.4f && coast[i] < far * 0.6f) for (int b = -20; b <= 20; b++) for (int a = -20; a <= 20; a++) { int j = i + b * W + a; if (j >= 0 && j < arm.Length) wall = Math.Max(wall, _after.height[j]); }
            best += $" | {km:0.0} km in, {wide:0.0} km wide, {deep:0} m, walls {wall:0} m"; found |= km >= 5 && wide < km / 5 && deep < -200 && wall > 500;
        }
        Console.WriteLine("      fjords: " + best); Check.True(found, best);
    }
    public static void ValleyFloorsBecomeWide()
    {
        // along the great rivers: how far to the side the ground stays within 20 m of the river
        Cold(); double Wide(World w, World rivers) { var l = new List<double>(); int W = w.size.W; for (int i = 0; i < w.size.N; i++) if (rivers.flow[i] > 1.5e6f && rivers.ruggedness[i] > 0.6f && !rivers.outlet[i] && !_after.outlet[i]) { int r = rivers.receiver[i], d = r - i, side = Math.Abs(d) == 1 ? W : 1, c = 1; foreach (int k in new[] { side, -side }) for (int j = i + k, m = 0; m < 30 && j >= 0 && j < w.size.N && Math.Abs(w.filled0(j) - w.filled0(i)) < 20f; j += k, m++) c++; l.Add(c); } l.Sort(); return l[l.Count / 2]; }
        double a = Wide(_before, _before), b = Wide(_after, _before); Check.True(b >= 2 * a, $"median floor {a * 150} m before, {b * 150} m after");
    }
    static float filled0(this World w, int i) => w.height[i];
    public static void SideValleysHang() { Cold(); int n = 0; for (int i = 0; i < _after.size.N; i++) { if (_before.flow[i] < 1e6f || _before.outlet[i]) continue; int c = i; for (int k = 0; k < 14; k++) { int r = _before.receiver[c]; if (r < 0 || _before.outlet[r]) break; if (_before.flow[c] < 0.3f * _before.flow[r]) { if (_after.height[i] - _after.height[r] > 50f + _before.height[i] - _before.height[r]) n++; break; } c = r; } } Check.True(n >= 5, n + " hanging valleys"); }
    public static void ValleyLakesAppear() { Cold(); var s = S(); int Lakes(World w) { Shape.Fill(w); var k = new bool[w.size.N]; for (int i = 0; i < k.Length; i++) k[i] = !w.outlet[i] && w.filled[i] - w.height[i] > 5f; var a = new List<int>(); Grid.Label(k, w.size, new int[w.size.N], a); return a.Skip(1).Count(c => c >= 4); } int x = Lakes(_before), y = Lakes(_after); Check.True(y > x, $"{x} lakes before, {y} after"); }
    public static void DeltasLeaveTheFjordsOpen()
    {
        var w = Range(0.1f); Ice.Carve(w, S()); var arm = new bool[w.size.N]; Cold(); for (int i = 0; i < arm.Length; i++) arm[i] = w.outlet[i] && !_before.outlet[i]; var label = new int[arm.Length]; var areas = new List<int>(); int n = Grid.Label(arm, w.size, label, areas);
        Shape.Deltas(w, S()); var filled = new int[n + 1]; for (int i = 0; i < arm.Length; i++) if (label[i] > 0 && w.height[i] > 0f) filled[label[i]]++;
        for (int k = 1; k <= n; k++) if (areas[k] >= 200) Check.True(filled[k] <= areas[k] / 10, $"arm of {areas[k] * 0.0225:0.0} km2: {filled[k] * 100 / areas[k]} % filled");
    }
    public static void TheWaterStillRuns() { var w = Range(0.1f); Ice.Carve(w, S()); Shape.Deltas(w, S()); var p = Water.Check(w, Water.Make(w, S())); Check.True(p.Count == 0, p.Count + ": " + p.FirstOrDefault()); }
}

static class LakesTests
{
    static World Fresh() { var w = Erosion.Run(ErosionTests.Crop(), new WorldSettings { cell = 150f, steps = new[] { 10, 6, 3 } }, null, default); Shape.Floors(w, new WorldSettings()); return w; }
    public static void NoneChangesNothing() { var w = Fresh(); var z = (float[])w.height.Clone(); Lakes.Carve(w, new WorldSettings { lakes = 0 }); Check.True(z.SequenceEqual(w.height), "changed"); }
    public static void FiveLakesApartFromEachOther()
    {
        var s = new WorldSettings { cell = 150f, lakes = 5 }; List<(int size, int x, int z)> Find(World w) { Shape.Deltas(w, s); var m = Water.Make(w, s); Check.True(Water.Check(w, m).Count == 0, "water runs wrong: " + Water.Check(w, m).FirstOrDefault()); var l = new int[w.size.N]; var a = new List<int>(); Grid.Label(m.kind.Select(k => k == 3).ToArray(), w.size, l, a); return Enumerable.Range(1, a.Count - 1).Select(k => { int i = Array.IndexOf(l, k); return (a[k], i % w.size.W, i / w.size.W); }).Where(q => q.Item1 >= 4).ToList(); }
        var plain = Find(Fresh()); var wet = Fresh(); Lakes.Carve(wet, s); var got = Find(wet); Check.True(got.Count >= plain.Count + 4 && got.Count <= plain.Count + 6, $"{plain.Count} lakes before, {got.Count} after"); Check.True(got.All(q => q.size * 0.0225 <= Math.Max(6.5, plain.Count > 0 ? plain.Max(p => p.size) * 0.0225 * 1.1 : 0)), "a lake is too big: " + got.Max(q => q.size) * 0.0225);
    }
}
