using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
public class GemsFallsTests
{
    const int N = 96; const float Cell = 0.3f;

    // A pool on a plateau 5 m up, fed by a spring; a trench 1.5 m wide leads from it over a cliff at x = 60 to a sea at 0.
    static GemsFlow Plateau(float gives, bool trench)
    {
        var g = new float[N * N]; var s = new float[N * N];
        for (int z = 0; z < N; z++) for (int x = 0; x < N; x++)
        {
            int q = z * N + x; bool pool = (x - 20) * (x - 20) + (z - 48) * (z - 48) < 144; g[q] = pool ? 4f : 6f; if (trench && x > 20 && z > 45 && z < 51) g[q] = 4.4f - 0.01f * x;
            if (x >= 60) g[q] = Mathf.Max(g[q] - 2f * (x - 59), -1f); s[q] = x > 66 ? 0f : float.NaN;
        }
        var f = new GemsFlow(N, Cell, g, s) { springs = new[] { new GemsFlow.Spring { cell = 48 * N + 14, gives = gives } } };
        for (int z = 0; z < N; z++) for (int x = 0; x < N; x++) if ((x - 20) * (x - 20) + (z - 48) * (z - 48) < 144) f.Begin(z * N + x, 0.8f, Vector2.zero);
        return f;
    }
    static void Run(GemsFlow f, float seconds) { for (int i = 0; i < seconds * 60f; i++) f.Step(1f / 60f); }
    static GemsFalls Look(GemsFlow f) { var e = new GemsFalls(f, Vector2.zero); for (int k = 0; k < f.blocks * f.blocks; k++) e.Look(k); e.Gather(); return e; }

    [Test] public void All_that_the_spring_gives_goes_over_the_cliff()
    {
        var f = Plateau(0.7f, true); f.Changed(0, 0, N - 1, N - 1); Run(f, 90f); float over = 0f; for (int z = 1; z < N - 1; z++) over += f.RunX(z * N + 61) * Cell;
        Assert.AreEqual(0.7f, over, 0.1f);
    }
    [Test] public void A_canal_over_a_cliff_makes_one_fall_with_all_its_water()
    {
        var f = Plateau(0.7f, true); f.Changed(0, 0, N - 1, N - 1); Run(f, 90f); var e = Look(f);
        Assert.AreEqual(1, e.found.Count); var a = e.found[0]; Assert.AreEqual(0.7f, a.gives, 0.25f); Assert.Greater(a.outward.x, 0.9f); Assert.AreEqual(4f, a.drop, 0.8f); Assert.AreEqual(60f * Cell, a.lip.x, 1f); Assert.Less(a.width, 3f);
    }
    [Test] public void The_sheet_leaves_from_the_edge_itself_no_faster_than_the_water_there()
    {
        var f = Plateau(0.7f, true); f.Changed(0, 0, N - 1, N - 1); Run(f, 90f); var a = Look(f).found[0]; Assert.AreEqual(GemsFalls.Columns, a.row.Length); Assert.LessOrEqual(a.speed, 2.6f);
        foreach (var r in a.row)
        {
            if (r.w < 0.2f) continue; int x = Mathf.FloorToInt((a.lip.x + r.x) / Cell), z = Mathf.FloorToInt(a.lip.z / Cell);
            Assert.AreEqual(f.Level(z * N + x), a.lip.y + r.y, 0.25f); Assert.That(a.lip.x + r.x, Is.InRange(58f * Cell, 61f * Cell));
        }
    }
    [Test] public void No_water_no_fall()
    {
        var f = Plateau(0f, false); f.Changed(0, 0, N - 1, N - 1); Run(f, 5f); Assert.AreEqual(0, Look(f).found.Count);
    }
    [Test] public void A_pool_can_be_drained()
    {
        var f = Plateau(0f, true); f.Changed(0, 0, N - 1, N - 1); Run(f, 120f); Assert.Less(f.Level(48 * N + 20), 4.45f);
    }
    [Test] public void Water_from_the_start_sleeps_until_something_changes()
    {
        var f = Plateau(0.7f, false); f.Step(1f / 60f); Assert.IsFalse(f.Moving); f.Changed(30, 46, 34, 50); Assert.IsTrue(f.Moving);
    }
}
}
