using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// How the laid stones are put together for the graphics card: strips, groups and what is left out (StoneStrips, WorldMasonry.Lists)
public class StoneDrawTests
{
    static (uint, uint, uint) Round(uint a, uint b, uint c) => a < b && a < c ? (a, b, c) : b < c ? (b, c, a) : (c, a, b);

    // Each stone's strip, as the graphics card reads it, gives each of its triangles once, the right way round, and none of another stone
    [Test] public void Strips_GiveEachTriangleOnce()
    {
        foreach (var of in new[] { StoneSet.Of.Field, StoneSet.Of.Slab, StoneSet.Of.Paving }) for (int d = 1; d < StoneSet.Details; d++)
        {
            var l = StoneSet.Get(of).At(d); int most = l.runs[StoneStrips.Sorts - 1]; Assert.AreEqual(StoneSet.Count * most, l.strips.Length); for (int k = 1; k < StoneStrips.Sorts; k++) Assert.GreaterOrEqual(l.runs[k], l.runs[k - 1]); var pattern = StoneStrips.Pattern(most); long drawn = 0;
            for (int i = 0; i < StoneSet.Count; i += 5)
            {
                var want = new List<(uint, uint, uint)>(); for (int k = i * l.each; k < (i + 1) * l.each; k += 3) if (l.tris[k] != l.tris[k + 1] || l.tris[k] != l.tris[k + 2]) want.Add(Round(l.tris[k], l.tris[k + 1], l.tris[k + 2]));
                int run = l.runs[l.sort[i]]; drawn += run; var got = new List<(uint, uint, uint)>(); for (int k = 0; k < 3 * (run - 2); k += 3) { uint a = l.strips[i * most + pattern[k]], b = l.strips[i * most + pattern[k + 1]], c = l.strips[i * most + pattern[k + 2]]; if (a != b && b != c && a != c) got.Add(Round(a, b, c)); } want.Sort(); got.Sort(); Assert.AreEqual(want.Count, got.Count, $"{of} {d}, stone {i}"); for (int k = 0; k < want.Count; k++) Assert.AreEqual(want[k], got[k], $"{of} {d}, stone {i}");
            }
            Assert.Less(drawn / (StoneSet.Count / 5f), 0.8f * l.each, "no gain");
        }
    }

    static WorldMasonry.Lists Ready(WorldMasonry.Saves on)
    {
        var o = new WorldMasonry.Lists { on = on, shadeSeen = 50f, sun = 1f }; for (int k = 0; k < 3; k++) { o.finest[k] = 2; for (int d = 0; d < 3; d++) o.sorts[k * 3 + d] = StoneSet.Get((StoneSet.Of)k).At(d).sort; } for (int i = 0; i < 6; i++) o.view[i] = new Plane { normal = i == 0 ? Vector3.forward : Vector3.up, distance = i == 0 ? 0f : 1e6f }; return o;      // you look along z and see all before you
    }
    static WorldMasonry.Pile Wall(Vector3 at)
    {
        float In(Vector3 q) => Mathf.Min(3f - Mathf.Abs(q.x), Mathf.Min(1f - Mathf.Abs(q.y), 0.3f - Mathf.Abs(q.z))); var l = new List<StoneSet.Stone>(); StoneSet.Get(StoneSet.Of.Field).Fill(l, In, new Bounds(Vector3.zero, new Vector3(6.4f, 2.4f, 1f)), 0, 3u, SiteGround.Dolomite, 0.55f, 0.3f, null, p => p + at); var o = new WorldMasonry.Pile(); o.Add(StoneSet.Of.Field, l); return o;
    }
    static int Seen(WorldMasonry.Lists l) { int n = 0; foreach (var d in l.draws) if (d.group < WorldMasonry.Seen) n += d.n; return n; }

    // The groups lie one behind the other and hold what they say: the right strip, the right detail; and saving leaves out nothing that is seen
    [Test] public void Groups_HoldTheirStones()
    {
        var piles = new[] { Wall(new Vector3(0f, 0f, 5f)), Wall(new Vector3(0f, 0f, 15f)), Wall(new Vector3(4f, 0f, 40f)), Wall(new Vector3(0f, 0f, -8f)), Wall(new Vector3(0f, 0f, -60f)), Wall(new Vector3(0f, 0f, 120f)) }; float Away(WorldMasonry.Pile p) { var c = p.box.center; var e = p.box.extents; return new Vector3(Mathf.Max(0f, Mathf.Abs(c.x) - e.x), Mathf.Max(0f, Mathf.Abs(c.y) - e.y), Mathf.Max(0f, Mathf.Abs(c.z) - e.z)).magnitude; } var seen = new List<int>(); var cast = new List<int>(); foreach (var on in new[] { WorldMasonry.Saves.None, WorldMasonry.Saves.All })
        {
            var l = Ready(on); foreach (var p in piles) { p.parted = null; l.Add(p, Vector3.zero, Away(p), true); } Assert.IsTrue(l.Done()); int at = 0; foreach (var d in l.draws)
            {
                Assert.AreEqual(at, d.first); at += d.n; int detail = WorldMasonry.Detail(d.group % WorldMasonry.Looks), of = d.group % WorldMasonry.Seen / WorldMasonry.Looks; Assert.AreEqual(0, of); for (int i = d.first; i < d.first + d.n; i++)
                {
                    var s = l.all[i]; var off = s.at - d.box.center; Assert.IsTrue(Mathf.Abs(off.x) <= d.box.extents.x && Mathf.Abs(off.y) <= d.box.extents.y && Mathf.Abs(off.z) <= d.box.extents.z); int level = WorldMasonry.Level(s, Vector3.zero, out _); if (d.group < WorldMasonry.Seen) { if (level > 0) Assert.AreEqual(WorldMasonry.Look(level, l.sorts[level][s.what & 1023u]), d.group); Assert.AreEqual(level, detail); } else { Assert.LessOrEqual(detail, level); if (detail > 0) Assert.AreEqual(l.sorts[detail] != null, true); }
                }
            } Assert.AreEqual(at, l.count); int c = 0; foreach (var d in l.draws) if (d.group >= WorldMasonry.Seen) c += d.n; seen.Add(Seen(l)); cast.Add(c);
        }
        int behind = 0; { var l = Ready(WorldMasonry.Saves.None); l.Add(piles[3], Vector3.zero, Away(piles[3]), false); l.Done(); behind = l.count; } Assert.Greater(behind, 20); Assert.AreEqual(seen[0] - behind, seen[1], "only the wall behind you is not drawn"); int far = piles[5].Count; Assert.AreEqual(cast[0] - far, cast[1], "only the wall at 120 m throws no shadow to where you see it, the one behind you does");
    }

    // Standing still nothing is sent again; a step makes the near piles anew, and a finer detail too
    [Test] public void Nothing_IsSentTwice()
    {
        var l = Ready(WorldMasonry.Saves.All); var p = Wall(new Vector3(3f, 0f, 5f)); bool Go(Vector3 you) { l.sorted = 0; l.Add(p, you, 4.7f, true); return l.Done(); } Assert.IsTrue(Go(Vector3.zero)); Assert.IsFalse(Go(Vector3.zero)); Assert.IsFalse(Go(new Vector3(0.05f, 0f, 0f))); Assert.AreEqual(0, l.sorted); Assert.IsTrue(Go(new Vector3(0.4f, 0f, 0f))); Assert.AreEqual(1, l.sorted); Assert.IsFalse(Go(new Vector3(0.4f, 0f, 0f)));
        l.finest[0] = 1; Assert.IsTrue(Go(new Vector3(0.4f, 0f, 0f))); foreach (var d in l.draws) Assert.Less(WorldMasonry.Detail(d.group % WorldMasonry.Looks), 2); l.on = WorldMasonry.Saves.None; Assert.IsTrue(Go(new Vector3(0.4f, 0f, 0f))); Assert.IsTrue(Go(new Vector3(0.4f, 0f, 0f)));
    }

    // A low sun carries a shadow further
    [Test] public void Shadows_FromAsFarAsTheSunSends()
    {
        var l = Ready(WorldMasonry.Saves.All); var b = new Bounds(new Vector3(0f, 2f, 100f), new Vector3(5f, 4f, 5f)); Assert.IsFalse(l.Shades(b, Vector3.zero, 97f)); Assert.IsTrue(l.Shades(b, Vector3.zero, 60f)); l.sun = 0.1f; Assert.IsTrue(l.Shades(b, Vector3.zero, 97f));
    }
}
