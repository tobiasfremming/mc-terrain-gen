using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
public class GemsFlowTests
{
    const int N = 64; const float Cell = 0.3f;

    // A beach: ground 0.5 m, sea at 0 where x < 16; then `dig` lowers some of it.
    static GemsFlow Beach(System.Func<int, int, float> ground)
    {
        var g = new float[N * N]; var s = new float[N * N];
        for (int z = 0; z < N; z++) for (int x = 0; x < N; x++) { g[z * N + x] = x < 16 ? -1f : ground(x, z); s[z * N + x] = x < 16 ? 0f : float.NaN; }
        return new GemsFlow(N, Cell, g, s);
    }
    static void Run(GemsFlow f, float seconds) { for (int i = 0; i < seconds * 60f; i++) f.Step(1f / 60f); }

    [Test] public void A_hole_joined_to_the_sea_fills_to_its_level()
    {
        var f = Beach((x, z) => x < 40 && z > 24 && z < 32 ? -0.6f : 0.5f); f.Changed(0, 0, N - 1, N - 1); Run(f, 30f);
        Assert.AreEqual(0f, f.Level(28 * N + 38), 0.03f); Assert.AreEqual(0f, f.depth[28 * N + 50], 1e-4f);
    }

    [Test] public void A_hole_apart_from_the_water_stays_dry()
    {
        var f = Beach((x, z) => x > 30 && x < 40 && z > 24 && z < 32 ? -0.6f : 0.5f); f.Changed(0, 0, N - 1, N - 1); Run(f, 10f);
        Assert.AreEqual(0f, f.depth[28 * N + 35], 1e-5f);
    }

    [Test] public void Water_is_neither_made_nor_lost()
    {
        var g = new float[N * N]; var s = new float[N * N]; for (int q = 0; q < g.Length; q++) { g[q] = 0.4f * Mathf.Sin(q % N * 0.3f) * Mathf.Cos(q / N * 0.2f); s[q] = float.NaN; }
        var f = new GemsFlow(N, Cell, g, s); double before = 0, after = 0;
        for (int z = 20; z < 40; z++) for (int x = 20; x < 40; x++) f.depth[z * N + x] = 0.8f;
        foreach (var d in f.depth) before += d;
        f.Changed(20, 20, 40, 40); Run(f, 4f); foreach (var d in f.depth) { after += d; Assert.IsFalse(float.IsNaN(d)); Assert.GreaterOrEqual(d, 0f); }
        Assert.AreEqual(before, after, before * 0.02);
    }

    [Test] public void It_comes_to_rest_and_then_costs_nothing()
    {
        var f = Beach((x, z) => x < 40 && z > 24 && z < 32 ? -0.6f : 0.5f); f.Changed(0, 0, N - 1, N - 1); Run(f, 120f);
        Assert.IsFalse(f.Moving); f.Changed(30, 28, 31, 29); Assert.IsTrue(f.Moving);
    }

    [Test] public void A_pool_beside_the_sea_never_rises_above_it()
    {
        var f = Beach((x, z) => x < 40 && z > 24 && z < 32 ? -0.6f : 0.5f); f.Changed(0, 0, N - 1, N - 1); Run(f, 60f);
        for (int i = 0; i < 6; i++) { Run(f, 30f); Assert.AreEqual(0f, f.Level(28 * N + 30), 0.03f); }
    }

    [Test] public void Down_a_slope_it_runs_on_and_stays_calm()
    {
        var f = Beach((x, z) => z > 26 && z < 32 ? -0.2f - 0.05f * (x - 16) : 1f); f.Changed(0, 0, N - 1, N - 1); Run(f, 20f);
        float d = f.depth[29 * N + 40]; Assert.Greater(d, 0.02f); Run(f, 0.5f); Assert.AreEqual(d, f.depth[29 * N + 40], 0.05f);
    }

    // A pool of `size` cells with upright walls, half a metre deep and at rest.
    static GemsFlow Pool(int size)
    {
        var g = new float[N * N]; var s = new float[N * N]; int lo = (N - size) / 2, hi = lo + size;
        for (int z = 0; z < N; z++) for (int x = 0; x < N; x++) { g[z * N + x] = x >= lo && x < hi && z >= lo && z < hi ? 0f : 5f; s[z * N + x] = float.NaN; }
        var f = new GemsFlow(N, Cell, g, s); for (int q = 0; q < g.Length; q++) if (g[q] == 0f) f.Begin(q, 0.5f, Vector2.zero);
        return f;
    }
    static double Water(GemsFlow f) { double sum = 0; foreach (var d in f.depth) sum += d; return sum * Cell * Cell; }

    [Test] public void A_wide_pool_fills_however_slowly()
    {
        var f = Pool(56); f.springs = new[] { new GemsFlow.Spring { cell = 32 * N + 32, gives = 0.05f } }; f.Changed(31, 31, 33, 33);
        double had = Water(f); Run(f, 120f); Assert.AreEqual(6.0, Water(f) - had, 0.6);
        Assert.AreEqual(f.depth[32 * N + 32], f.depth[8 * N + 8], 0.02f);   // and all of it, not just the middle
    }

    [Test] public void A_pond_that_is_led_away_does_not_run_empty()
    {
        // a pond on the left, a channel from it to a low, wide hollow on the right
        var g = new float[N * N]; var s = new float[N * N];
        for (int z = 0; z < N; z++) for (int x = 0; x < N; x++) { g[z * N + x] = x > 2 && x < 24 && z > 20 && z < 44 ? 0f : x > 36 && x < 61 && z > 2 && z < 61 ? -4f : 2f; s[z * N + x] = float.NaN; }
        var f = new GemsFlow(N, Cell, g, s); for (int q = 0; q < g.Length; q++) if (g[q] == 0f) { f.Begin(q, 1f, Vector2.zero); f.hold[q] = 1f; }
        for (int z = 30; z < 34; z++) for (int x = 24; x <= 36; x++) g[z * N + x] = 0f;
        f.Changed(24, 30, 36, 33); Run(f, 60f);
        Assert.Greater(f.Level(32 * N + 10), 0.85f); Assert.Greater(f.depth[32 * N + 50], 0.3f);
    }

    [Test] public void Water_below_the_sea_is_no_sea()
    {
        Assert.AreEqual(1f, GemsWaves.Open(0f), 1e-6f); Assert.AreEqual(1f, GemsWaves.Open(-0.9f), 1e-6f);   // a hole beside the sea
        Assert.AreEqual(0f, GemsWaves.Open(0.45f), 1e-6f); Assert.AreEqual(0f, GemsWaves.Open(-2f), 1e-6f); Assert.AreEqual(0f, GemsWaves.Open(-60f), 1e-6f);
    }

    [Test] public void A_pond_left_alone_sleeps()
    {
        var f = Pool(40); for (int q = 0; q < f.hold.Length; q++) if (f.ground[q] == 0f) f.hold[q] = 0.5f;
        f.Changed(31, 31, 33, 33); Run(f, 10f); Assert.IsFalse(f.Moving); Assert.AreEqual(0.5f, f.depth[32 * N + 32], 1e-3f);
    }
}
}
