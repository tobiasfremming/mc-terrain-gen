using System;
using System.Linq;
using WorldBuild;

static class WaterTests
{
    static WaterMap _m; static WaterMap Map() => _m ??= Water.Make(ShapeTests.Shaped(), ErosionTests.Coarse());
    static WaterMap Copy() => new WaterMap { kind = (byte[])Map().kind.Clone(), level = (float[])Map().level.Clone(), bed = Map().bed, flowX = Map().flowX, flowZ = Map().flowZ, width = Map().width, shore = Map().shore };
    static void Clean(System.Collections.Generic.List<string> p) => Check.True(p.Count == 0, p.Count + " problems, first: " + p.FirstOrDefault());

    public static void EveryRiverEndsInWater() => Clean(Water.Check(ShapeTests.Shaped(), Map()));
    public static void AllKindsOfWaterAreThere() { var k = Map().kind; Check.True(k.All(v => v <= 5) && k.Contains((byte)1) && k.Contains((byte)4) && k.Contains((byte)5), "land, sea, rivers and channels expected"); }
    public static void RunningWaterHasADirection()
    {
        var m = Map(); for (int i = 0; i < m.kind.Length; i++) { double l = Math.Sqrt(m.flowX[i] * m.flowX[i] + m.flowZ[i] * m.flowZ[i]); if (m.kind[i] >= 4) Check.True(Math.Abs(l - 1) <= 0.02, $"kind {m.kind[i]} at {i}: direction of length {l}"); else Check.True(l == 0, "still water flows"); }
    }
    public static void TheBedLiesUnderTheWater() { var m = Map(); for (int i = 0; i < m.kind.Length; i++) Check.True(m.level[i] >= m.bed[i] - 1e-3f, $"bed above the water at {i}, kind {m.kind[i]}: {m.level[i]} {m.bed[i]}"); }
    static int MidRiver() { var w = ShapeTests.Shaped(); var k = Map().kind; return Enumerable.Range(0, k.Length).First(i => k[i] == 4 && k[w.receiver[i]] == 4 && k[w.receiver[w.receiver[i]]] == 4 && Enumerable.Range(0, k.Length).Any(j => k[j] == 4 && w.receiver[j] == i)); }
    public static void ARiseIsFound() { int i = MidRiver(); var m = Copy(); m.level[i] += 50f; var p = Water.Check(ShapeTests.Shaped(), m); Check.Equal(1, p.Count, "messages"); Check.True(p[0].Contains("km"), p[0]); }
    public static void ADryEndIsFound() { var w = ShapeTests.Shaped(); int i = w.receiver[MidRiver()]; var m = Copy(); m.kind[i] = 0; var p = Water.Check(w, m); Check.Equal(1, p.Count, "messages"); Check.True(p[0].Contains("km"), p[0]); }
    public static void RiverAtTheMapEdge() { foreach (int coast in new[] { 72, 77, 79 }) { var w = ShapeTests.Plain(coast); var m = Water.Make(w, ErosionTests.Coarse()); Clean(Water.Check(w, m)); Check.True(m.kind.Contains((byte)4), "no river"); } }
}
