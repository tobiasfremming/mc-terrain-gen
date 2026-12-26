using System;
using NUnit.Framework;
using UnityEngine;

// The square of GemsWater's maps moves over the land (GemsMove, GemsFlow.Follow, GemsErosion.Follow): what both squares have must go on as if nothing had happened.
public class GemsMoveTests
{
    const int N = 256; const float Cell = 0.3125f;
    // a valley along x that falls one in fifty, with a river 0.5 m deep in it; x, z in cells of the world
    static float Ground(int x, int z) => 20f - 0.02f * Cell * x + 0.15f * Mathf.Max(Mathf.Abs(z - 128) - 6, 0) * Cell * 4f;
    static float Still(int x) => 20f - 0.02f * Cell * x + 0.5f;

    static GemsFlow Lay(int x0, int z0, GemsFlow was, GemsMove m)
    {
        var g = new float[N * N]; var s = new float[N * N]; Array.Fill(s, float.NaN); bool First() => was == null;
        for (int j = 0, q = 0; j < N; j++) for (int i = 0; i < N; i++, q++) { g[q] = Ground(x0 + i, z0 + j); bool edge = i < GemsMove.Held || i >= N - GemsMove.Held; if (edge && Still(x0 + i) > g[q]) s[q] = Still(x0 + i); }
        var f = new GemsFlow(N, Cell, g, s); if (!First()) f.Follow(was, m);
        for (int j = 0, q = 0; j < N; j++) for (int i = 0; i < N; i++, q++) if ((First() || !m.Kept(i, j)) && Still(x0 + i) > g[q]) f.Begin(q, Still(x0 + i) - g[q], new Vector2(1.2f, 0f));
        if (!First()) f.Settle(m); return f;
    }
    static void Run(GemsFlow f, int steps) { for (int k = 0; k < steps; k++) f.Step(1f / 60f); }

    [Test] public void What_both_squares_have_is_carried_over_to_the_last_bit()
    {
        var a = Lay(0, 0, null, default); a.ground[100 * N + 150] = 25f; a.Changed(150, 100, 150, 100); a.Changed(1, 1, N - 2, N - 2); Run(a, 600);
        var m = new GemsMove(N, 64, 0); var b = Lay(64, 0, a, m); int same = 0;
        for (int j = m.z0; j < m.z1; j++) for (int i = m.x0; i < m.x1; i++) { int q = j * N + i, o = m.Was(q); if (b.depth[q] == a.depth[o] && b.Side(q) == a.Side(o) && b.ground[q] == a.ground[o]) same++; }
        Assert.AreEqual((m.x1 - m.x0) * (m.z1 - m.z0), same); Assert.AreEqual(25f, b.ground[100 * N + 86]);
    }

    [Test] public void It_runs_on_as_the_old_square_would_have()
    {
        var a = Lay(0, 0, null, default); a.Changed(1, 1, N - 2, N - 2); Run(a, 1200);
        var m = new GemsMove(N, 64, 0); var b = Lay(64, 0, a, m); Run(a, 120); Run(b, 120); float most = 0f;
        for (int j = m.z0; j < m.z1; j++) for (int i = m.x0 + 32; i < m.x1 - 48; i++) { int q = j * N + i; most = Mathf.Max(most, Mathf.Abs(b.depth[q] - a.depth[m.Was(q)])); }
        Assert.Less(most, 0.02f);
    }

    [Test] public void The_river_is_still_full_after_going_a_long_way_with_it()
    {
        var f = Lay(0, 0, null, default); f.Changed(1, 1, N - 2, N - 2); int x = 0;
        for (int k = 0; k < 8; k++) { Run(f, 300); x += 64; f = Lay(x, 0, f, new GemsMove(N, 64, 0)); } Run(f, 600);
        for (int i = 20; i < N - 20; i += 8) { float d = f.depth[128 * N + i]; Assert.That(d, Is.InRange(0.2f, 0.9f), "at " + i); }
    }

    [Test] public void Water_that_sleeps_stays_asleep()
    {
        var a = Lay(0, 0, null, default); Run(a, 5); Assert.IsFalse(a.Moving);
        var b = Lay(64, 64, a, new GemsMove(N, 64, 64)); Run(b, 60); Assert.IsFalse(b.Moving);
    }

    [Test] public void Farther_than_its_own_size_nothing_is_kept()
    {
        var m = new GemsMove(N, 512, 0); Assert.IsFalse(m.Any); Assert.IsFalse(m.Kept(0, 0)); Assert.IsFalse(m.KeptBlock(0)); Assert.AreEqual(-1, m.NowBlock(40));
        var back = new GemsMove(N, -64, 32); Assert.AreEqual(back.WasBlock(16 * 8 + 8) , 16 * 10 + 4); Assert.AreEqual(16 * 8 + 8, back.NowBlock(16 * 10 + 4));
    }
}
