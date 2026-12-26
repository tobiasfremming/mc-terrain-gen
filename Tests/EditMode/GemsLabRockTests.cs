using System;
using NUnit.Framework;
using UnityEngine;

// GemsWaterLab's ground in three dimensions (GemsLabRock), and the bed the water reads out of its voxels (GemsVoxels, GemsBed, GemsRebed).
public class GemsLabRockTests
{
    static GemsLabRock Lab()
    {
        var r = new GemsLabRock(); r.Add(new Vector3(-10f, 2.4f, 12f), Quaternion.identity, new Vector3(3.5f, 0.9f, 3.5f), 34); return r;   // a flat rock hung over the shallows
    }
    static GemsVoxels.Fill Fill(GemsLabRock r, Func<Vector3, float> dug = null) => (o, nx, ny, nz, step, into) =>
    {
        for (int z = 0, k = 0; z < nz; z++) for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++, k++)
        { Vector3 p = o + new Vector3(x, y, z) * step; into[k] = r.Density(p.x, p.y, p.z, GemsLabRock.Height(new Vector2(p.x, p.z))) + (dug != null ? dug(p) : 0f); }
    };
    static void Rows(int n, Action<int> Do) { for (int i = 0; i < n; i++) Do(i); }
    static float Storey(Vector2 p) { var w = GemsLabRock.Water(p); return (p.y > GemsLabGround.Lip.z && w.upper > w.level ? w.upper : w.level) + 0.4f; }

    [Test] public void The_cave_has_water_on_its_floor_air_over_it_and_land_on_top()
    {
        var r = Lab(); Vector2 e = GemsLabRock.CaveEnd; float land = GemsLabRock.Height(e); float D(float y) => r.Density(e.x, y, e.y, land);
        Assert.Greater(land, 8f); Assert.Less(D(GemsLabGround.PlungeLevel - 0.8f), 0f, "water"); Assert.Less(D(GemsLabGround.PlungeLevel + 1.7f), 0f, "air"); Assert.Greater(D(7f), 0f, "roof"); Assert.Greater(D(0.3f), 0f, "floor");
        var w = GemsLabRock.Water(e); Assert.AreEqual(GemsLabGround.PlungeLevel, w.level, 1e-4f); Assert.IsTrue(w.pond);
        for (float t = 0f; t <= 1f; t += 0.05f)   // open all the way from the pool, wide enough to walk
        {
            Vector2 a = new Vector2(-0.6f, 47.6f), b = new Vector2(3.2f, 50.4f), p = t < 0.5f ? Vector2.Lerp(a, b, 2f * t) : Vector2.Lerp(b, e, 2f * t - 1f);
            for (float y = 2.2f; y < 4.2f; y += 0.2f) Assert.Less(r.Density(p.x, y, p.y, GemsLabRock.Height(p)), 0f, $"shut at {p}, {y}");
        }
    }

    [Test] public void The_bed_is_read_on_the_storey_of_the_water()
    {
        var r = Lab(); var bed = new GemsBed(Fill(r), Storey, new Vector2(5f, 35f), 100f, 320, -16f, 22f, 0.5f, Rows); var e = GemsLabRock.CaveEnd;
        Assert.Less(bed.Height(e), GemsLabGround.PlungeLevel - 0.8f, "the cave's floor, not the land over it");
        Assert.Less(bed.Height(new Vector2(-10f, 12f)), GemsLabRock.Height(new Vector2(-10f, 12f)) + 0.1f, "under the hung rock, not on top of it");
        // the steep sides of the rock pools are blunter in voxels of half a metre than in the function
        float worst = 0f; int far = 0, all = 0, dry = 0;
        foreach (var c in GemsLabGround.Courses) for (int i = 8; i < c.at.Length - 8; i++) { if (c.level[i] < 0.2f || r.Near(c.at[i].x, c.at[i].y, 1f)) continue; all++; float d = Mathf.Abs(bed.Height(c.at[i]) - GemsLabRock.Height(c.at[i])); worst = Mathf.Max(worst, d); if (d > 0.12f) far++; if (bed.Height(c.at[i]) > c.level[i] - 0.03f) dry++; }
        Assert.Less(far, all / 5, $"worst {worst}"); Assert.Less(dry, all / 30, "voxels of half a metre fill the stream");
    }

    [Test] public void A_tunnel_dug_under_the_land_becomes_the_bed()
    {
        // a level tunnel from the cave's end on into the hill, a little under the water
        var r = Lab(); var e = GemsLabRock.CaveEnd; float buffer0 = 0f; float Tunnel(Vector3 p) { float d = Mathf.Sqrt((p.x - e.x) * (p.x - e.x) + (p.y - 2.6f) * (p.y - 2.6f)) - 1.3f; return p.z > e.y && p.z < e.y + 9f && d < 0f ? -30f : buffer0; }
        const int n = 128; const float cell = 0.3125f; Vector2 first = e - Vector2.one * (0.5f * n * cell); var bed = new GemsBed(Fill(r), Storey, first + Vector2.one * (0.5f * (n - 1) * cell), n * cell, n, -16f, 22f, 0.5f, Rows);
        var ground = new float[n * n]; var depth = new float[n * n]; for (int q = 0; q < n * n; q++) { var p = first + new Vector2(q % n, q / n) * cell; ground[q] = bed.Height(p); depth[q] = Mathf.Max(0f, (GemsLabRock.Water(p).pond ? GemsLabGround.PlungeLevel : -99f) - ground[q]); }
        var hole = new Bounds(new Vector3(e.x, 2.6f, e.y + 5f), new Vector3(5f, 4f, 10f)); var re = new GemsRebed(ground, depth, n, 48, 60, 32, 40, 12, first, cell, hole); float[] mine = null;
        re.Read(new GemsVoxels(Fill(r, Tunnel), new Vector3(first.x, -16f, first.y), new Vector3(first.x + 40f, 22f, first.y + 40f), 0.5f, ref mine).Sample);
        int k = (int)(n / 2 + 7f / cell - 60) * 32 + n / 2 - 48; float floor = re.floor[k]; Assert.Less(floor, 2f, "the tunnel's floor"); Assert.Greater(floor, 0.8f);
    }

    [Test] public void You_stand_in_the_cave_and_on_top_of_it()
    {
        var r = Lab(); var e = GemsLabRock.CaveEnd; Func<Vector3, float> rock = p => r.Density(p.x, p.y, p.z, GemsLabRock.Height(new Vector2(p.x, p.z)));
        Assert.Less(GemsFooting.Under(rock, e.x, 4f, e.y), 2f); Assert.AreEqual(GemsLabRock.Height(e), GemsFooting.Under(rock, e.x, 30f, e.y), 0.05f);
        float roof = GemsFooting.Over(rock, e.x, 3f, e.y, 6f); Assert.Greater(roof, 4.4f); Assert.Less(roof, 6.5f);
        Assert.Less(GemsFooting.Out(rock, new Vector3(e.x, roof - 0.05f, e.y), out _).y, -0.5f, "the roof pushes down");
    }

    // Walks towards `to` for some seconds as GemsWaterLab does, without the water.
    static Vector3 Walk(GemsLabRock r, Vector3 feet, Vector2 to, float seconds)
    {
        Func<Vector3, float> rock = p => r.Density(p.x, p.y, p.z, GemsLabRock.Height(new Vector2(p.x, p.z))); var s = new GrassLabController.State { pos = feet + Vector3.up * GemsFooting.Eye, grounded = true };
        for (float t = 0f; t < seconds; t += 1f / 60f)
        {
            Vector2 d = to - new Vector2(s.pos.x, s.pos.z); if (d.magnitude < 0.3f) break; Vector3 at = s.pos;
            float Ground(float x, float z) { float f = at.y - GemsFooting.Eye, h = GemsFooting.Under(rock, x, f + GemsFooting.StepUp, z); return h > f + GemsFooting.StepUp + 1.4f ? f : h; }
            s = GrassLabController.Step(s, new GrassLabController.Input { move = Vector2.up, yaw = Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg }, 1f / 60f, Ground, 150f, GrassLabController.Settings.Default, (a, b) => GemsFooting.Walls(rock, a, b, false));
        }
        return s.pos - Vector3.up * GemsFooting.Eye;
    }
    [Test] public void Walking_goes_into_the_cave_but_not_up_the_cliff()
    {
        var r = Lab(); var e = GemsLabRock.CaveEnd; Vector3 In(Vector2 p, float y) => new Vector3(p.x, GemsFooting.Under(q => r.Density(q.x, q.y, q.z, GemsLabRock.Height(new Vector2(q.x, q.z))), p.x, y, p.y), p.y);
        var a = Walk(r, In(new Vector2(-0.6f, 47.6f), 4f), new Vector2(3.2f, 50.4f), 4f); a = Walk(r, a, e, 5f); Assert.Less((new Vector2(a.x, a.z) - e).magnitude, 0.5f, $"got to {a}"); Assert.Less(a.y, 2.2f);
        var on = Walk(r, a, new Vector2(e.x, 75f), 6f); Assert.Less(on.z, 58.5f, "through the end of the cave"); Assert.Less(on.y, 5f);
        var up = Walk(r, In(new Vector2(-9f, 44f), 30f), new Vector2(-9f, 60f), 8f); Assert.Less(up.y, 7f, $"up the cliff to {up}");
        var land = Walk(r, In(new Vector2(20f, 20f), 30f), new Vector2(26f, 40f), 9f); Assert.Less((new Vector2(land.x, land.z) - new Vector2(26f, 40f)).magnitude, 0.5f, $"open land stopped at {land}");
    }

    [Test] public void The_ground_lies_between_its_bounds()
    {
        float lo = 1e9f, hi = -1e9f; for (float z = -400f; z <= 400f; z += 3.1f) for (float x = -400f; x <= 400f; x += 3.1f) { float h = GemsLabRock.Height(new Vector2(x, z)); lo = Mathf.Min(lo, h); hi = Mathf.Max(hi, h); }
        Assert.Greater(lo, -15.5f); Assert.Less(hi, 21f);
    }

    [Test] public void Water_moves_the_voxels_by_as_much_as_it_took()
    {
        var c = new TerrainModificationCache(0.5f); var adds = new float[27]; Array.Fill(adds, -0.25f); c.AddVoxels(new Vector3Int(2, 4, 6), 3, 3, 3, adds, 0f); c.AddVoxels(new Vector3Int(2, 4, 6), 3, 3, 3, adds, 1f);
        Assert.AreEqual(-0.5f, c.SampleDelta(new Vector3(1.5f, 2.5f, 3.5f)), 1e-5f); Assert.AreEqual(-0.5f, c.MinDelta, 1e-5f); c.Flush(1000f); c.AddVoxels(new Vector3Int(2, 4, 6), 3, 3, 3, adds, 1001f); Assert.AreEqual(-0.75f, c.SampleDelta(new Vector3(1.5f, 2.5f, 3.5f)), 1e-5f);
    }
}
