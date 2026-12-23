using System;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
public class GemsCaveMapTests
{
    // A channel 2 m wide along z in a passage, 1 in 40, from z = 0 to 30, where it runs out into a round lake with its middle at z = 42.
    const float Lake = -80.75f;
    static float Surface(float z) => -80f - Mathf.Min(z, 30f) / 40f;
    static float Rock(Vector3 p)
    {
        float r = new Vector2(p.x, p.z - 42f).magnitude, x = Mathf.Abs(p.x), roof = Lake + 6f; if (p.y > roof || p.y < -90f) return 1f;
        float floor = r < 13f ? Lake - 3f * Mathf.Clamp01((13f - r) / 4f) + 0.2f : 1e3f; if (x < 4f && p.z < 34f) floor = Mathf.Min(floor, Surface(p.z) + (x < 1f ? -0.4f : 0.15f)); return floor - p.y;
    }
    static GemsCaveMap Read(float lakeLevel = Lake)
    {
        var at = new Vector3[8]; var surface = new float[8]; var width = new float[8]; for (int k = 0; k < 8; k++) { float z = k * 31f / 7f; surface[k] = Surface(z); at[k] = new Vector3(0f, surface[k], z); width[k] = 2f; }
        return new GemsCaveMap(Rock, new Vector3(0f, -80f, 25f), 70f, new[] { new GemsCaveMap.Lake { seed = new Vector3(0f, lakeLevel + 1f, 42f), level = lakeLevel, deep = 5f, size = 40f } }, new[] { new GemsCourse.Run { at = at, surface = surface, width = width } }, Array.Empty<GemsCourse.Pool>(), (n, Do) => { for (int j = 0; j < n; j++) Do(j); });
    }

    [Test] public void Lake_and_stream_are_one_water_without_a_bank_between()
    {
        var m = Read(); Assert.AreEqual(1, m.Lakes); Assert.IsFalse(m.Empty); Assert.IsTrue(m.Still(new Vector2(0f, 42f)).pond); Assert.Greater(m.Still(new Vector2(0f, 10f)).flow.y, 0.3f);
        for (float z = 2f; z < 50f; z += 0.25f) { var p = new Vector2(0f, z); Assert.Less(m.Height(p), m.Still(p).level - 0.1f, "dry at z = " + z); }
        Assert.Less(m.Still(new Vector2(3f, 10f)).level, m.Height(new Vector2(3f, 10f)));
    }

    [Test] public void Beside_the_stream_the_floor_is_the_real_one_and_no_wall()
    {
        var m = Read(); foreach (float x in new[] { 1.6f, 2.6f, 3.4f, -1.6f, -3.4f }) { var p = new Vector2(x, 12f); Assert.AreEqual(Surface(12f) + 0.15f, m.Height(p), 0.06f, "x = " + x); }
        for (float x = -3.6f; x < 3.6f; x += 0.1f) { var p = new Vector2(x, 12f); float level = m.Still(p).level; Assert.AreEqual(Surface(12f), level, 0.1f, "the surface goes on under the bank, x = " + x); if (Mathf.Abs(x) > 1.6f) Assert.Less(level, m.Height(p)); }
    }

    // 40 s of running water: what the spring gives leaves again.
    static float Run(bool drains, out float atMouth)
    {
        var m = Read(); const float cell = 0.4f; int n = 175; var corner = new Vector2(-35f, -10f); var g = new float[n * n]; var source = new float[n * n]; Array.Fill(source, float.NaN); var still = new GemsStill[n * n]; Vector2 At(int q) => corner + new Vector2(q % n + 0.5f, q / n + 0.5f) * cell;
        for (int q = 0; q < g.Length; q++) { g[q] = m.Height(At(q)); still[q] = m.Still(At(q)); if (drains && still[q].level > g[q] && m.Leaves(At(q))) source[q] = still[q].level; }
        var f = new GemsFlow(n, cell, g, source); var s = m.course.springs[0]; var fed = new System.Collections.Generic.List<GemsFlow.Spring>();
        for (int q = 0; q < g.Length; q++) { if (still[q].level <= g[q] || f.IsSource(q)) continue; f.Begin(q, still[q].level - g[q], still[q].flow); f.rough[q] = GemsCourse.Rough; if (still[q].pond) f.hold[q] = still[q].level; if ((At(q) - s.at).magnitude < s.radius) fed.Add(new GemsFlow.Spring { cell = q }); }
        Assert.Greater(fed.Count, 0); for (int k = 0; k < fed.Count; k++) fed[k] = new GemsFlow.Spring { cell = fed[k].cell, gives = s.gives / fed.Count };
        f.springs = fed.ToArray(); f.Changed(0, 0, n - 1, n - 1); for (int k = 0; k < 3200; k++) f.Step(1f / 80f);
        float Level(float z) { int q = Mathf.FloorToInt((z - corner.y) / cell) * n + Mathf.FloorToInt((0f - corner.x) / cell); return g[q] + f.depth[q]; }
        atMouth = Level(42f); return Level(15f);
    }
    [Test] public void What_the_spring_gives_leaves_again()
    {
        float stream = Run(true, out float lake); Assert.AreEqual(Lake, lake, 0.06f); Assert.AreEqual(Surface(15f), stream, 0.25f);
        Run(false, out float dammed); Assert.Greater(dammed, lake + 0.01f, "without a drain it fills up");
    }

    // Level water in a basin, 10 m square; a tunnel is dug from it into the rock at x > 5, with its floor 0.6 m under the water and its roof over it, or wholly under water.
    static void Tunnel(float middle, out float inTunnel, out float inRock, out float bed)
    {
        const float cell = 0.25f; const int n = 120; var g = new float[n * n]; var none = new float[n * n]; Array.Fill(none, float.NaN); Vector2 At(int q) => new Vector2(q % n * cell - 10f, q / n * cell - 15f); bool Basin(Vector2 p) => Mathf.Abs(p.x) < 5f && Mathf.Abs(p.y) < 5f;
        for (int q = 0; q < g.Length; q++) g[q] = Basin(At(q)) ? -2f : 25f; var f = new GemsFlow(n, cell, g, none); for (int q = 0; q < g.Length; q++) if (Basin(At(q))) { f.Begin(q, 2f, Vector2.zero); f.hold[q] = 0f; }
        float Rock(Vector3 p) => p.y > 8f ? 1f : Basin(new Vector2(p.x, p.z)) ? -2f - p.y : p.x > 4.5f && p.x < 9f && Mathf.Abs(p.z) < 1f && Mathf.Abs(p.y - middle) < 1f ? -1f : 1f;
        var r = new GemsRebed(f.ground, f.depth, n, 56, 50, 24, 20, 12, At(0), cell, new Bounds(new Vector3(6.75f, middle, 0f), new Vector3(4.5f, 2f, 2f))); r.Read(Rock); for (int k = 0; k < r.floor.Length; k++) g[(r.z0 + k / r.w) * n + r.x0 + k % r.w] = r.floor[k];
        for (int q = 0; q < g.Length; q++) f.ground[q] = g[q]; f.Changed(50, 44, 85, 75); for (int k = 0; k < 1600; k++) f.Step(1f / 80f);
        int Cell(float x, float z) => Mathf.RoundToInt((z + 15f) / cell) * n + Mathf.RoundToInt((x + 10f) / cell); int c = Cell(8f, 0f), d = Cell(8f, 2f); inTunnel = f.ground[c] + f.depth[c]; bed = f.ground[c]; inRock = f.depth[d];
    }
    [Test] public void Water_runs_into_a_tunnel_dug_from_the_lake()
    {
        Tunnel(0.4f, out float level, out float beside, out float bed); Assert.AreEqual(-0.6f, bed, 0.05f); Assert.AreEqual(0f, level, 0.08f); Assert.AreEqual(0f, beside);
        Tunnel(-1.2f, out level, out beside, out bed); Assert.AreEqual(-2.2f, bed, 0.05f, "a tunnel under water"); Assert.AreEqual(0f, level, 0.08f); Assert.AreEqual(0f, beside);
    }
    [Test] public void A_heap_built_up_in_the_water_is_read_as_ground()   // 3 m wide in water 2 m deep: its top under the water, then over it
    {
        foreach (float top in new[] { -0.8f, 0.2f, 1.1f })
        {
            const int n = 60; var g = new float[n * n]; var d = new float[n * n]; Array.Fill(g, -2f); Array.Fill(d, 2f); float Rock(Vector3 p) => Mathf.Max(-2f - p.y, Mathf.Min(1.5f - new Vector2(p.x, p.z).magnitude, top - p.y));
            var r = new GemsRebed(g, d, n, 20, 20, 20, 20, 12, new Vector2(-7.5f, -7.5f), 0.25f, new Bounds(new Vector3(0f, top, 0f), Vector3.one * 3f)); r.Read(Rock); Assert.AreEqual(top, r.floor[10 * 20 + 10], 0.15f); Assert.AreEqual(-2f, r.floor[0], 0.05f);
        }
    }

    // A stream on a ledge 4 m over a lake; its course goes on over the edge at z = 20, through the air, as the caves give it.
    [Test] public void A_stream_that_leaves_its_ledge_does_not_stand_in_the_air()
    {
        float Hall(Vector3 p) => p.y > 6f || Mathf.Abs(p.x) > 9f || p.z > 45f || p.z < -4f ? 1f : (p.z < 20f ? (Mathf.Abs(p.x) < 1f ? -0.4f : 0.15f) : -7f) - p.y;
        var at = new Vector3[7]; var surface = new float[7]; var width = new float[7]; for (int k = 0; k < 7; k++) { surface[k] = -0.01f * k; at[k] = new Vector3(0f, surface[k], k * 5f); width[k] = 2f; }
        var m = new GemsCaveMap(Hall, new Vector3(0f, 0f, 20f), 60f, new[] { new GemsCaveMap.Lake { seed = new Vector3(0f, -3f, 32f), level = -4f, deep = 6f, size = 44f } }, new[] { new GemsCourse.Run { at = at, surface = surface, width = width } }, Array.Empty<GemsCourse.Pool>(), (n, Do) => { for (int j = 0; j < n; j++) Do(j); });
        Assert.AreEqual(0f, m.Still(new Vector2(0f, 12f)).level, 0.06f); for (float z = 21f; z < 40f; z += 0.5f) Assert.AreEqual(-4f, m.Still(new Vector2(0f, z)).level, 0.01f, "z = " + z);
        for (float x = -1f; x <= 1f; x += 0.25f) Assert.IsFalse(m.Leaves(new Vector2(x, 19.4f)), "it goes on over the edge"); int drains = 0; for (float z = 21f; z < 44f; z += 0.4f) for (float x = -8f; x < 8f; x += 0.4f) if (m.Leaves(new Vector2(x, z))) drains++; Assert.Greater(drains, 3, "and leaves by the lake");
    }
}
}
