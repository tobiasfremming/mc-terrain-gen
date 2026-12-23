using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
public class GemsErosionTests
{
    const int N = 96; const float Cell = 0.3f;

    // A stream 2 m up (x < 8) let out through a trench (to x = 30) over an even slope; the slope's lower end runs into a sea at 0.
    static GemsErosion Slope(out GemsFlow f, out float[] dug, out float[] bare, float softness = 1f)
    {
        var g = new float[N * N]; var s = new float[N * N]; dug = new float[N * N]; var soft = new float[N * N];
        for (int z = 0; z < N; z++)
            for (int x = 0; x < N; x++)
            {
                int q = z * N + x; bool brook = x < 8 && z > 44 && z < 51; g[q] = brook ? 1.5f : 1.95f - 0.03f * x - 0.03f * Mathf.Max(0, x - 30); if (!brook && x < 30 && z > 44 && z < 51) g[q] = 1.4f - 0.01f * x; if (x > 76) g[q] = -0.8f; s[q] = brook ? 2f : x > 76 ? 0f : float.NaN;
                soft[q] = softness * (0.6f + 0.8f * (0.5f + 0.5f * Mathf.Sin(x * 0.31f + 2f * Mathf.Sin(z * 0.23f)) * Mathf.Cos(z * 0.37f)));
            }
        bare = (float[])g.Clone(); f = new GemsFlow(N, Cell, g, s); return new GemsErosion(f, bare, dug, soft);
    }
    static void Run(GemsFlow f, GemsErosion e, float seconds, float strength = 1f)
    {
        f.Changed(0, 0, N - 1, N - 1); for (int i = 0; i < seconds * 30f; i++) { for (int k = 0; k < 4; k++) f.Step(1f / 60f); e.Step(strength); }
    }
    static float Deepest(float[] dug, int x) { float m = 0f; for (int z = 2; z < N - 2; z++) m = Mathf.Max(m, dug[z * N + x]); return m; }

    [Test] public void A_stream_cuts_a_channel_deeper_than_its_sides()
    {
        var e = Slope(out var f, out var dug, out _); Run(f, e, 40f); float deep = Deepest(dug, 40), sum = 0f; for (int z = 2; z < N - 2; z++) sum += Mathf.Max(dug[z * N + 40], 0f);
        Assert.Greater(deep, 0.1f); Assert.Less(sum / deep * Cell, 9f);   // m: as wide as a stream, not the whole slope (28 m)
    }
    [Test] public void It_goes_on_slowly_not_all_at_once()
    {
        var e = Slope(out var f, out var dug, out _); Run(f, e, 8f); float early = Deepest(dug, 40); Run(f, e, 30f); Assert.Greater(Deepest(dug, 40), early); Assert.Less(early, 0.6f);
    }
    [Test] public void It_never_digs_without_end_nor_piles_up()
    {
        var e = Slope(out var f, out var dug, out _); Run(f, e, 60f, 3f);
        foreach (var d in dug) { Assert.IsFalse(float.IsNaN(d)); Assert.Less(d, 3.5f); Assert.Greater(d, -0.8f); }
        foreach (var d in f.depth) Assert.IsFalse(float.IsNaN(d) || d < 0f);
    }
    [Test] public void No_soil_is_made()
    {
        var e = Slope(out var f, out var dug, out _); Run(f, e, 30f); double taken = 0, held = 0; foreach (var d in dug) taken += d; foreach (var l in e.load) held += l; Assert.Greater(taken, held - 0.05);
    }
    [Test] public void Rock_and_strength_nought_stay_as_they_are()
    {
        var e = Slope(out var f, out var dug, out var bare, 0f); Run(f, e, 10f); foreach (var d in dug) Assert.AreEqual(0f, d, 1e-4f);
        e = Slope(out f, out dug, out bare); Run(f, e, 10f, 0f); foreach (var d in dug) Assert.AreEqual(0f, d); for (int q = 0; q < bare.Length; q++) Assert.AreEqual(bare[q], f.ground[q]);
    }
}
}
