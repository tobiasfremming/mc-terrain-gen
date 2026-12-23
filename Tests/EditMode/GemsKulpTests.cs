using System;
using NUnit.Framework;
using UnityEngine;

// The rock pools (kulper) in the streams of GemsLabGround.
public class GemsKulpTests
{
    static GemsLabGround.Kulp[] Pools(string stream) => Array.Find(GemsLabGround.Courses, c => c.name == stream).kulper;

    [Test]
    public void BothLowerStreamsHavePools()
    {
        Assert.GreaterOrEqual(Pools("Lower stream").Length, 1); Assert.GreaterOrEqual(Pools("Brook").Length, 2); Assert.AreEqual(0, Pools("Upper stream").Length);
    }

    [Test]
    public void PoolsAreDeepAndTheStreamNeverClimbs()
    {
        foreach (var c in GemsLabGround.Courses)
        {
            for (int i = 1; i < c.level.Length; i++) Assert.LessOrEqual(c.level[i], c.level[i - 1] + 1e-4f, $"{c.name} climbs at {i}");
            foreach (var k in c.kulper)
            {
                Assert.Greater(k.level - GemsLabGround.Height(k.at), 2f * c.deep, $"{c.name}: shallow pool at {k.at}");
                Assert.IsTrue(GemsLabGround.Water(k.at).pond); Assert.AreEqual(k.level, GemsLabGround.Water(k.at).level, 0.01f);
            }
        }
    }

    [Test]
    public void RockHoldsEveryPool()   // all round, except where the stream comes in and leaves
    {
        foreach (var c in GemsLabGround.Courses) foreach (var k in c.kulper)
            for (int a = 0; a < 72; a++)
            {
                var d = new Vector2(Mathf.Cos(a * Mathf.PI / 36f), Mathf.Sin(a * Mathf.PI / 36f)); float top = -100f, stream = 1e9f;
                for (float r = k.r; r < k.r + 1.4f; r += 0.1f) top = Mathf.Max(top, GemsLabGround.Height(k.at + d * r));
                for (int i = 0; i < c.at.Length; i++) stream = Mathf.Min(stream, (k.at + d * (k.r + 0.7f) - c.at[i]).magnitude - c.half[i]);
                if (stream > 0.6f) Assert.Greater(top, k.level + 0.05f, $"{c.name}: the pool at {k.at} leaks at {a * 5} degrees");
            }
    }

    [Test]
    public void PoolsStayFullAndCalm()   // 20 s of running water
    {
        const int n = 288; const float cell = 0.2f;
        foreach (var name in new[] { "Lower stream", "Brook" })
        {
            var c = Array.Find(GemsLabGround.Courses, x => x.name == name); var lo = c.box.center - Vector2.one * (n * cell * 0.5f);
            Vector2 At(int q) => lo + new Vector2(q % n + 0.5f, q / n + 0.5f) * cell;
            var ground = new float[n * n]; var sea = new float[n * n];
            for (int q = 0; q < n * n; q++) { ground[q] = GemsLabGround.Height(At(q)); sea[q] = Mathf.Abs(GemsLabGround.Water(At(q)).level) <= 0.02f ? 0f : float.NaN; }
            var f = new GemsFlow(n, cell, ground, sea); int spring = 0;
            for (int q = 0; q < n * n; q++)
            {
                var w = GemsLabGround.Water(At(q)); f.rough[q] = GemsLabGround.Rough(At(q)); if (w.level > ground[q] && float.IsNaN(sea[q])) f.Begin(q, w.level - ground[q], w.flow);
                if (w.pond && w.level > ground[q]) f.hold[q] = w.level;
                if ((At(q) - c.at[3]).sqrMagnitude < (At(spring) - c.at[3]).sqrMagnitude) spring = q;
            }
            f.springs = new[] { new GemsFlow.Spring { cell = spring, gives = name == "Brook" ? GemsLabGround.BrookGives : GemsLabGround.PoolGives } };
            f.Changed(0, 0, n - 1, n - 1);
            for (int i = 0; i < 1600; i++) f.Step(1f / 80f);
            foreach (var k in c.kulper)
            {
                Vector2 g = (k.at - lo) / cell; int q = (int)g.y * n + (int)g.x;
                Assert.AreEqual(k.level, f.Level(q), 0.15f, $"{name}: level of the pool at {k.at}"); Assert.Less(f.Current(q).magnitude, 0.6f, $"{name}: current in the pool at {k.at}");
            }
        }
    }
}
