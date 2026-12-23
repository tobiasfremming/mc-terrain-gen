using System;
using System.Linq;
using System.Threading;
using WorldBuild;

static class ErosionTests
{
    public static Land Crop()
    {
        var h = Check.Golden("e_land", out var s); return new Land { size = s, cell = 149333f / 672f, height = h, rain = Check.Golden("e_rain", out _), temperature = Check.Golden("e_temperature", out _), volcanism = new float[s.N], noiseHeat = new float[s.N], noiseRain = new float[s.N], noisePressure = new float[s.N] };
    }
    public static WorldSettings Coarse() => new WorldSettings { cell = 300f, steps = new[] { 10, 4 } };
    static World _w; public static World Small() => _w ??= Erosion.Run(Crop(), Coarse(), null, default);

    static void Within(string golden, float[] got, float limit) { var g = Check.Golden(golden, out _); Check.Equal(g.Length, got.Length, golden + " length"); for (int i = 0; i < g.Length; i++) Check.True(Math.Abs(g[i] - got[i]) <= limit, $"{golden} at {i}: want {g[i]}, got {got[i]}"); }
    public static void RuggednessMatches() => Within("e_rug", Small().ruggedness, 0.01f);
    public static void CanyonsMatch() => Within("e_can", Small().canyon, 0.01f);
    public static void DolomiteMatches()
    {
        var g = Check.Golden("e_dol", out _); var d = Small().dolomite; int off = 0; for (int i = 0; i < g.Length; i++) if (Math.Abs(g[i] - d[i]) > 0.01f) off++; Check.True(off < g.Length / 100, $"{off} of {g.Length} cells differ");
    }
    public static void HeightsMatch()
    {
        var g = Check.Golden("e_z", out _); var d = g.Zip(Small().height, (a, b) => Math.Abs(a - b)).OrderBy(v => v).ToArray(); Check.True(d[d.Length / 2] <= 0.5f && d[d.Length * 99 / 100] <= 10f, $"median {d[d.Length / 2]} m, 99% {d[d.Length * 99 / 100]} m, worst {d[d.Length - 1]} m");
    }
    public static void SameWorldTwiceOnAnyThreadCount()
    {
        int t = Rows.Threads; try { Rows.Threads = 3; var b = Erosion.Run(Crop(), Coarse(), null, default); Check.True(Small().height.SequenceEqual(b.height) && Small().flow.SequenceEqual(b.flow), "the world changed"); } finally { Rows.Threads = t; }
    }
    public static void AnotherSeedIsAnotherWorld() { var s = Coarse(); s.seed = 5; Check.True(!Erosion.Run(Crop(), s, null, default).height.SequenceEqual(Small().height), "the seed changes nothing"); }
    public static void CancelStopsWithinAStep()
    {
        using var c = new CancellationTokenSource(); int calls = 0;
        try { Erosion.Run(Crop(), Coarse(), (f, t) => { if (++calls == 3) c.Cancel(); }, c.Token); } catch (OperationCanceledException) { Check.True(calls <= 4, $"{calls} steps ran"); return; }
        throw new Failed("it ran to the end");
    }
}
