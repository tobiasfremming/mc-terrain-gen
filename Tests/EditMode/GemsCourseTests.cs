using System;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
public class GemsCourseTests
{
    // A passage along z from 0 to 40 with a channel 2 m wide in its floor: it runs down 1 in 40, falls 4 m at z = 20 into a pool, and goes on. Another passage crosses 15 m under it.
    static readonly Vector3 Middle = new Vector3(100f, -80f, 20f);
    static float Surface(float z) => -80f - z / 40f - (z > 20f ? 4f : 0f);
    static float Rock(Vector3 p)
    {
        if (p.y < -92f) return p.y < -99f ? 1f : -1f;
        float x = Mathf.Abs(p.x - 100f), r = new Vector2(p.x - 100f, p.z - 22f).magnitude, floor = Surface(p.z) + 0.1f; if (x > 4f || p.y > floor + 6f) return 1f;
        if (x < 1f) floor -= 0.5f; if (r < 2.5f) floor = Mathf.Min(floor, Surface(21f) - 1.2f); return floor - p.y;
    }
    static GemsCourse.Run Stream()
    {
        var z = new[] { 0f, 10f, 19.9f, 20.1f, 30f, 40f }; var r = new GemsCourse.Run { at = new Vector3[6], surface = new float[6], width = new float[6] };
        for (int k = 0; k < 6; k++) { r.surface[k] = Surface(z[k]); r.at[k] = new Vector3(100f, r.surface[k], z[k]); r.width[k] = 2f; } return r;
    }
    static GemsCourse Read() => new GemsCourse(Rock, Middle, 60f, new[] { Stream(), new GemsCourse.Run { at = new[] { new Vector3(80f, -98f, 10f), new Vector3(120f, -98.5f, 10f) }, surface = new[] { -98f, -98.5f }, width = new[] { 2f, 2f } } },
        new[] { new GemsCourse.Pool { at = new Vector3(100f, Surface(21f), 22f), radius = 2.5f } }, (n, Do) => { for (int j = 0; j < n; j++) Do(j); });

    [Test] public void Water_stands_in_the_channel_and_not_beside_it()
    {
        var c = Read(); foreach (float z in new[] { 5f, 12f, 28f, 35f })
        {
            var w = c.Still(new Vector2(100f, z)); Assert.AreEqual(Surface(z), w.level, 0.05f); Assert.AreEqual(Surface(z) - 0.4f, c.Height(new Vector2(100f, z)), 0.06f); Assert.Greater(w.flow.y, 0.3f);
            Assert.Less(c.Still(new Vector2(102.5f, z)).level, c.Height(new Vector2(102.5f, z)));
        }
    }
    [Test] public void It_falls_in_one_place_into_a_level_pool()
    {
        var c = Read(); Assert.Greater(c.Still(new Vector2(100f, 19.2f)).level, -81f); var p = c.Still(new Vector2(100f, 22.5f)); Assert.IsTrue(p.pond); Assert.AreEqual(Surface(21f), p.level, 0.05f); Assert.Greater(p.level - c.Height(new Vector2(100f, 22.5f)), 1f);
    }
    [Test] public void Of_two_storeys_the_one_at_the_middle_is_kept() => Assert.AreEqual(Surface(10f), Read().Still(new Vector2(100f, 10f)).level, 0.05f);
    [Test] public void Every_stream_has_its_spring_at_its_upper_end() { var c = Read(); Assert.AreEqual(3, c.springs.Count); Assert.AreEqual(3, c.drains.Count);   // (the lower stream goes under the upper one: two stretches of it are seen)
        Assert.Less((c.springs[0].at - new Vector2(100f, 0f)).magnitude, 0.5f); }
    [Test] public void The_fall_is_found_and_the_channel_keeps_its_water()   // 10 s of running water
    {
        var c = Read(); int n = c.n; var none = new float[n * n]; Array.Fill(none, float.NaN); var f = new GemsFlow(n, c.step, (float[])c.ground.Clone(), none); int spring = 0;
        for (int q = 0; q < n * n; q++)
        {
            var at = c.corner + new Vector2(q % n, q / n) * c.step; var w = c.Still(at); if (w.level > c.ground[q]) { f.Begin(q, w.level - c.ground[q], w.flow); f.rough[q] = 0.05f; if (w.pond) f.hold[q] = w.level; }
            if ((at - c.springs[0].at).sqrMagnitude < (c.corner + new Vector2(spring % n, spring / n) * c.step - c.springs[0].at).sqrMagnitude) spring = q;
        }
        f.springs = new[] { new GemsFlow.Spring { cell = spring, gives = 0.35f } }; f.Changed(0, 0, n - 1, n - 1); for (int k = 0; k < 800; k++) f.Step(1f / 80f);
        var falls = new GemsFalls(f, c.corner); for (int k = 0; k < f.blocks * f.blocks; k++) falls.Look(k); falls.Gather(); int over = 0; foreach (var e in falls.found) if (Mathf.Abs(e.lip.z - 20f) < 1.5f && e.drop > 2f) over++; Assert.AreEqual(1, over, "falls at the edge, of " + falls.found.Count);
        int m = Mathf.RoundToInt((12f - c.corner.y) / c.step) * n + Mathf.RoundToInt((100f - c.corner.x) / c.step); Assert.Greater(f.depth[m], 0.1f); Assert.Less(f.depth[m], 0.8f);
    }
}
}
