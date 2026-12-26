using NUnit.Framework;
using UnityEngine;

// Water over other water (GemsStorey): a canal over the roof of a cave with a pond in it.
public class GemsStoreyTests
{
    const int kN = 320; const float kCell = 0.3125f, kBed = 8f, kTop = 9f, kCave = 0.5f, kPond = 2f, kRoof = 5f; const int kX = 160;
    // Land at 9 m, a cliff down to 0.5 m south of row 120. The canal runs along x = 160 from a tank north of row 200 to the edge; the cave lies under it in rows 120..150.
    static bool Canal(int x, int z) => Mathf.Abs(x - kX) <= 3 && z >= 120; static bool Tank(int x, int z) => Mathf.Abs(x - kX) <= 12 && z >= 200 && z < 230; static bool Cave(int x, int z) => Mathf.Abs(x - kX) <= 10 && z >= 120 && z < 150;
    static GemsFlow Run(bool two, out GemsStorey storey, float seconds, out float before)
    {
        var g = new float[kN * kN]; var s = new float[kN * kN]; System.Array.Fill(s, float.NaN); for (int q = 0; q < g.Length; q++) { int x = q % kN, z = q / kN; g[q] = z < 120 || Cave(x, z) ? kCave : Tank(x, z) ? 7f : Canal(x, z) && z < 230 ? kBed : kTop; }
        var f = new GemsFlow(kN, kCell, g, s); storey = null; for (int q = 0; q < g.Length; q++) { int x = q % kN, z = q / kN; if (Cave(x, z)) f.Begin(q, kPond - kCave, Vector2.zero); else if (Tank(x, z)) f.Begin(q, 1.8f, Vector2.zero); }
        before = Sum(f, null);
        if (two)
        {
            float Rock(Vector3 p) { int x = Mathf.RoundToInt(p.x / kCell), z = Mathf.RoundToInt(p.z / kCell); if (Cave(x, z) && p.y < kRoof) return kCave - p.y; return (z < 120 ? kCave : Tank(x, z) ? 7f : Canal(x, z) ? kBed : kTop) - p.y; }
            // dug piece by piece from the tank to the edge, as a player does
            for (int z = 196; z >= 112; z -= 6)
            {
                var hole = new Bounds(new Vector3(kX * kCell, 8.8f, z * kCell), new Vector3(5f, 2.6f, 5f)); var r = new GemsRebed(f.ground, f.depth, kN, kX - 14, z - 9, 29, 19, 12, Vector2.zero, kCell, hole, storey); r.Read(Rock);
                var was = GemsStorey.Before(r, f, ref storey); for (int k = 0; k < r.floor.Length; k++) f.ground[(r.z0 + k / r.w) * kN + r.x0 + k % r.w] = r.floor[k]; if (storey != null && storey.Holds(r)) storey.Take(r, was); f.Changed(r.x0 - 2, r.z0 - 2, r.x0 + r.w + 2, r.z0 + r.h + 2);
            }
        }
        for (int k = 0; k < seconds * 60f; k++) { f.Step(1f / 60f); storey?.Step(1f / 60f); }
        return f;
    }
    static float Sum(GemsFlow f, GemsStorey s) { float m = 0f; for (int q = 0; q < f.depth.Length; q++) m += f.depth[q]; if (s != null) for (int w = 0; w < s.own.Length; w++) if (s.own[w]) m += s.flow.depth[w]; return m; }

    [Test] public void Both_waters_have_their_place_and_the_canal_reaches_the_edge()
    {
        var f = Run(true, out var s, 25f, out _); Assert.NotNull(s); int mid = 135 * kN + kX, w = s.Cell(mid); Assert.GreaterOrEqual(w, 0, "the canal over the cave is on the upper storey");
        Assert.AreEqual(kBed, s.flow.ground[w], 0.1f); Assert.Greater(s.flow.depth[w], 0.03f, "water in the canal"); Assert.AreEqual(kCave, f.ground[mid], 0.1f, "the cave has its bed");
        float past = 0f; for (int z = 90; z < 120; z++) for (int x = kX - 30; x < kX + 30; x++) past += f.depth[z * kN + x]; Assert.Greater(past, 20f, "it falls over the edge");
    }
    [Test] public void The_upper_surface_fades_into_the_big_maps_where_both_show_the_same_water()
    {
        Run(true, out var s, 1f, out _); var both = new byte[s.own.Length * 2]; s.Shares(both); int Share(int x, int z) => both[2 * ((z - s.z0) * GemsStorey.N + x - s.x0) + 1];
        Assert.AreEqual(255, Share(kX, 135), "whole over the cave"); int end = 135; while (s.Cell(end * kN + kX) >= 0) end++;
        Assert.AreEqual(0, Share(kX, end), "nothing where it ends"); int was = 255, most = 0; for (int z = 136; z <= end; z++) { int now = Share(kX, z); Assert.LessOrEqual(now, was); most = Mathf.Max(most, was - now); was = now; }
        Assert.Less(most, 160, "in more than one step"); int lip = 135; while (s.Cell(lip * kN + kX) >= 0) lip--; Assert.AreEqual(255, Share(kX, lip), "whole up to where it falls");
    }
    [Test] public void No_water_is_made_or_lost_between_the_storeys()
    {
        var f = Run(true, out var s, 10f, out float before); Assert.AreEqual(before, Sum(f, s), 0.03f * before);
    }
    [Test] public void Nothing_goes_through_the_rock_into_a_closed_cave()
    {
        // the pond stands lower than the cave's mouth would let out: what is in the cave can only have come through the roof
        var f = Run(true, out var s, 25f, out _); int back = 147 * kN + kX + 8; Assert.Less(f.Level(back), 2.2f, "the cave does not fill");
        for (int z = 121; z < 150; z++) for (int x = kX - 10; x <= kX + 10; x++) Assert.Less(f.Level(z * kN + x), kRoof, "no canal water stands in the cave's map");
    }
    [Test] public void The_drawn_maps_have_no_holes()
    {
        Run(true, out var s, 25f, out _); const int n = GemsStorey.N; var g = new Vector2[n * n]; var l = new Vector2[n * n]; var r = new ushort[n * n * 4]; for (int k = 0; k < 3; k++) s.Draw(g, l, r, 1f);
        for (int w = 0; w < s.own.Length; w++) if (s.own[w]) { Assert.IsFalse(float.IsNaN(l[w].x)); if (s.flow.depth[w] > 0.01f) Assert.AreEqual(s.flow.Level(w), l[w].x, 0.02f); else Assert.Less(l[w].x, g[w].x + 0.01f); }
    }
    [Test] public void The_surface_ends_at_the_edge_it_falls_over()
    {
        Run(true, out var s, 25f, out _); const int n = GemsStorey.N; var g = new Vector2[n * n]; var l = new Vector2[n * n]; var r = new ushort[n * n * 4]; s.Draw(g, l, r, 1f); float least = 1e9f;
        for (int w = n + 1; w < n * n - n - 1; w++) if (s.own[w] || s.own[w - 1] || s.own[w + 1] || s.own[w - n] || s.own[w + n]) least = Mathf.Min(least, l[w].x);
        Assert.Greater(least, 6f, "no sheet of water hangs down to the pool");
    }
}
