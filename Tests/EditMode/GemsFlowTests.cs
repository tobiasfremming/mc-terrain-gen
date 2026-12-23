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
}
}
