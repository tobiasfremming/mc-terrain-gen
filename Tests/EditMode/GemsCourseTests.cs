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
    // 40 m of passage that dips 0.6 m at z = 10, climbs 3 m to a crest at 25 and goes down again: water does not climb.
    [Test] public void A_course_that_climbs_becomes_streams_that_run_downhill()
    {
        float Line(float z) => z < 10f ? -0.06f * z : z < 14f ? -0.6f + 0.1f * (z - 10f) : z < 18f ? -0.2f - 0.45f * (z - 14f) : z < 25f ? -2f + 3f / 7f * (z - 18f) : 1f - 0.05f * (z - 25f);
        var r = new GemsCourse.Run { at = new Vector3[41], surface = new float[41], width = new float[41] }; for (int k = 0; k < 41; k++) { r.surface[k] = Line(k); r.at[k] = new Vector3(0f, Line(k), k); r.width[k] = 2f; }
        var made = new System.Collections.Generic.List<GemsCourse.Run>(); GemsCourse.Downhill(r, made); Assert.AreEqual(3, made.Count, "down to the dip at 18, back from the crest to it, and on from the crest");
        foreach (var m in made) for (int k = 1; k < m.surface.Length; k++) Assert.LessOrEqual(m.surface[k], m.surface[k - 1] + 1e-4f);
        Assert.AreEqual(-0.2f, made[0].surface[10], 1e-3f, "the hollow stands full to its lip"); Assert.AreEqual(18f, made[0].at[18].z); Assert.AreEqual(18f, made[1].at[made[1].at.Length - 1].z); Assert.AreEqual(25f, made[2].at[0].z);
    }
    // A pit 3 m deep across the whole passage: it stands full of water. The same pit open to a hall beside it: no water in the air.
    [Test] public void A_pit_in_the_bed_stands_full_only_if_it_holds_water() { Pit_(false); Pit_(true); }
    static void Pit_(bool open)
    {
        float Pit(Vector3 p) { float x = Mathf.Abs(p.x - 100f); if (x > (open && p.z > 10f && p.z < 13f ? 30f : 3f) || p.y > -76f) return 1f; float floor = Surface(0f) + (p.z > 10f && p.z < 13f ? -3f : x < 1f ? -0.4f : 0.1f); return floor - p.y; }
        var run = new GemsCourse.Run { at = new[] { new Vector3(100f, -80f, 0f), new Vector3(100f, -80f, 30f) }, surface = new[] { -80f, -80.01f }, width = new[] { 2f, 2f } }; var c = new GemsCourse(Pit, Middle, 60f, new[] { run }, new GemsCourse.Pool[0], (n, Do) => { for (int j = 0; j < n; j++) Do(j); });
        var at = new Vector2(100f, 11.5f); if (open) Assert.IsFalse(c.Near(at)); else { Assert.AreEqual(-80f, c.Still(at).level, 0.12f); Assert.AreEqual(-83f, c.Height(at), 0.1f); }
    }
    // A passage 14 m wide whose floor lies 0.3 m under the water beside its channel: it is wet up to the rock, and no wall is made up on the way. With a way out at one side it runs off there, and only the channel holds water.
    [Test] public void Water_wider_than_its_channel_reaches_the_rock() { Wide(false); Wide(true); }
    static void Wide(bool open)
    {
        float Hall(Vector3 p) { float x = p.x - 100f; if (p.y > -76f || x < -7f || x > (open ? 25f : 7f) || p.z < 0f || p.z > 40f) return 1f; float floor = Mathf.Abs(x) < 1f ? -80.6f : x > 7f ? -84f : -80.3f; return floor - p.y; }
        var run = new GemsCourse.Run { at = new[] { new Vector3(100f, -80f, 1f), new Vector3(100f, -80f, 39f) }, surface = new[] { -80f, -80.01f }, width = new[] { 2f, 2f } }; var c = new GemsCourse(Hall, Middle, 60f, new[] { run }, new GemsCourse.Pool[0], (n, Do) => { for (int j = 0; j < n; j++) Do(j); });
        foreach (float x in new[] { 95f, 104f, 106f }) { var p = new Vector2(x, 20f); Assert.AreEqual(-80.3f, c.Height(p), 0.05f, "x = " + x); if (open) Assert.IsFalse(c.Near(p) && c.Still(p).level > c.Height(p) + 0.03f, "x = " + x); else Assert.AreEqual(-80f, c.Still(p).level, 0.05f, "x = " + x); }
        Assert.AreEqual(open ? -80.35f : -80f, c.Still(new Vector2(100f, 20f)).level, 0.05f); if (!open) Assert.Greater(c.Height(new Vector2(107.6f, 20f)), -79.5f);
    }
    // A dip 0.6 m deep in the course, in a passage closed on both sides, or open on one to a hall that lies lower: only the first holds the water.
    [Test] public void A_dip_fills_only_as_high_as_the_rock_holds()
    {
        foreach (bool open in new[] { false, true })
        {
            float Line(float z) => -80f - 0.6f * Mathf.Clamp01(1f - Mathf.Abs(z - 20f) / 8f) - 0.002f * z;
            float Dip(Vector3 p) { float x = p.x - 100f; if (p.y > -76f || x < -4f || x > (open ? 30f : 4f) || p.z < 0f || p.z > 40f) return 1f; return (Mathf.Abs(x) < 1f ? Line(p.z) - 0.5f : x > 4f ? -83f : Line(p.z) + 0.1f) - p.y; }
            var r = new GemsCourse.Run { at = new Vector3[41], surface = new float[41], width = new float[41] }; for (int k = 0; k < 41; k++) { r.surface[k] = Line(k); r.at[k] = new Vector3(100f, Line(k), k); r.width[k] = 2f; }
            var made = new System.Collections.Generic.List<GemsCourse.Run>(); GemsCourse.Downhill(r, made); Assert.AreEqual(1, made.Count); var c = new GemsCourse(Dip, Middle, 60f, made, new GemsCourse.Pool[0], (n, Do) => { for (int j = 0; j < n; j++) Do(j); });
            Assert.AreEqual(open ? Line(20f) : Line(28f), c.Still(new Vector2(100f, 20f)).level, 0.12f, open ? "open" : "closed"); var side = new Vector2(102.5f, 20f); Assert.AreEqual(!open, c.Still(side).level > c.Height(side) + 0.1f);
        }
    }
    // The course's line lies 0.6 m over the floor on one side of the channel, and the passage ends in a drop: the water stands in the channel, not over it.
    [Test] public void No_stream_stands_higher_than_its_lower_bank()
    {
        float Low(Vector3 p) { float x = p.x - 100f; if (p.y > -76f || Mathf.Abs(x) > 9f || p.z < 0f || p.z > 40f) return 1f; return (p.z > 34f ? -90f : Mathf.Abs(x) < 1f ? -81.4f : x > 0f ? -80.6f : -79.9f) - 0.01f * p.z - p.y; }
        var run = new GemsCourse.Run { at = new[] { new Vector3(100f, -80f, 1f), new Vector3(100f, -80.39f, 39f) }, surface = new[] { -80.01f, -80.39f }, width = new[] { 2f, 2f } }; var c = new GemsCourse(Low, Middle, 60f, new[] { run }, new GemsCourse.Pool[0], (n, Do) => { for (int j = 0; j < n; j++) Do(j); });
        var at = new Vector2(100f, 15f); Assert.AreEqual(-80.8f, c.Still(at).level, 0.1f); Assert.Greater(c.Still(at).level, c.Height(at) + 0.5f); var beside = new Vector2(104f, 15f); Assert.IsFalse(c.Near(beside) && c.Still(beside).level > c.Height(beside) + 0.03f); Assert.GreaterOrEqual(c.springs.Count, 1);
    }
    // Its banks go up and down along the way (0.4 m): the water between them only goes down.
    [Test] public void Uneven_banks_do_not_make_a_stream_climb()
    {
        float Rough(Vector3 p) { float x = p.x - 100f; if (p.y > -74f || Mathf.Abs(x) > 9f || p.z < 0f || p.z > 40f) return 1f; return (p.z > 34f ? -90f : Mathf.Abs(x) < 1f ? -81.4f - 0.03f * p.z : -80.6f - 0.03f * p.z + 0.4f * Mathf.Sin(p.z * 0.9f)) - p.y; }
        var run = new GemsCourse.Run { at = new[] { new Vector3(100f, -80f, 1f), new Vector3(100f, -81.1f, 39f) }, surface = new[] { -80f, -81.1f }, width = new[] { 2f, 2f } }; var c = new GemsCourse(Rough, Middle, 60f, new[] { run }, new GemsCourse.Pool[0], (n, Do) => { for (int j = 0; j < n; j++) Do(j); });
        float last = float.MaxValue; for (float z = 4f; z < 32f; z += 0.5f) { var at = new Vector2(100f, z); float level = c.Still(at).level; Assert.Less(level, last + 0.03f, "z = " + z); Assert.Greater(level, c.Height(at) + 0.03f); last = Mathf.Min(last, level); }
    }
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
