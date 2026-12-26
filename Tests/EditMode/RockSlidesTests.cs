using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class RockSlidesTests
    {
        // A heap 40 m long on level ground at 20 m
        static RockSlides.Slide One() { var s = new RockSlides.Slide { x = 604, z = 640, seed = 77, size = 1.3f, reach = 38f, rock = SiteGround.Granite, line = new Vector2[9], wide = new float[9], deep = new float[9], y = new float[9] }; for (int i = 0; i < 9; i++) { s.line[i] = new Vector2(-20f + 5f * i, 0f); s.wide[i] = 9f; s.deep[i] = 2f; } return s; }
        static RockSlides Slides(out WorldGround g) { g = new WorldGround(WorldGroundTests.Coast(), 600, 640, 0.5f); return new RockSlides(g); }

        [Test]
        public void ShortNumbersAreRight()
        {
            foreach (float v in new[] { 0f, 1f, -1f, 0.03f, 4.97f, -2.345f, 0.3333f, 100.7f }) { ushort h = WorldVillages.Half(v); int e = h >> 10 & 31; float back = e == 0 ? 0f : (1f + (h & 1023) / 1024f) * Mathf.Pow(2f, e - 15) * ((h & 0x8000) != 0 ? -1f : 1f); Assert.AreEqual(v, back, Mathf.Abs(v) * 0.0006f, v.ToString()); }
        }

        [Test]
        public void AHeapIsThickInTheMiddle_AndFillsAHollowLevel()
        {
            var s = One(); float mid = 0f, side = 0f; for (int i = -15; i <= 15; i++) { mid += RockSlides.Deep(s, i, 0f, 0f, out _) / 31f; side += RockSlides.Deep(s, i, 7f, 0f, out _) / 31f; Assert.Less(RockSlides.Deep(s, i, 15f, 0f, out _), 0f); } Assert.That(mid, Is.InRange(1.2f, 2.8f)); Assert.Less(side, mid);
            Assert.Greater(RockSlides.Deep(s, 0f, 3f, -1f, out _), RockSlides.Deep(s, 0f, 3f, 0f, out _), "the hollow"); Assert.Less(RockSlides.Deep(s, 0f, 3f, 4f, out _), 0f, "its side");
        }

        [Test]
        public void SquaresMeet_NoRockTwiceAndNoneLeftOut()
        {
            var o = Slides(out var g); var s = One(); for (int i = 0; i < 9; i++) s.y[i] = g.Height((float)(s.x - g.x) + s.line[i].x, 0f); var a = o.Rocks(s, -10f, -5f, 10f, 0, false); var b = o.Rocks(s, 0f, -5f, 10f, 0, false); var both = o.Rocks(s, -10f, -5f, 20f, 0, false); both.RemoveAll(r => r.at.z >= 5f); var ids = new HashSet<uint>(); foreach (var r in a) Assert.IsTrue(ids.Add(r.id)); foreach (var r in b) Assert.IsTrue(ids.Add(r.id), "twice"); Assert.Greater(ids.Count, 60); int lost = 0; foreach (var r in both) if (!ids.Contains(r.id)) lost++; Assert.LessOrEqual(lost, both.Count / 50, "left out"); Assert.LessOrEqual(ids.Count - both.Count, ids.Count / 50);
        }

        [Test]
        public void AStruckRockIsGone_AndYouStandOnTheRest()
        {
            var o = Slides(out var g); var s = One(); for (int i = 0; i < 9; i++) s.y[i] = g.Height((float)(s.x - g.x) + s.line[i].x, 0f); var m = WorldSlides.Make(o, s, -5f, -5f, 0, null); Assert.Greater(m.rocks.Count, 30); uint out1 = m.rocks[7].id; var n = WorldSlides.Make(o, s, -5f, -5f, 0, id => id == out1); Assert.AreEqual(m.rocks.Count - 1, n.rocks.Count); Assert.AreEqual(m.look.stones - 1, n.look.stones);
            int known = 0; for (int j = 1; j < 10; j++) for (int i = 1; i < 10; i++) { float y = WorldSlides.Top(m.top, i, j); if (y < -1e8f) continue; known++; float ground = g.Height((float)(s.x - g.x) + i - 5f, j - 5f); Assert.That(y - ground, Is.InRange(-0.6f, 5f)); } Assert.Greater(known, 65);
            for (int l = 0; l < 4; l++) { var t = System.Diagnostics.Stopwatch.StartNew(); var q = WorldSlides.Make(o, s, -5f, -5f, l, null); System.Console.WriteLine($"level {l}: {q.look.stones} rocks, {q.look.triangles.Length / 3} triangles, {t.ElapsedMilliseconds} ms"); if (l == 0) Assert.Less(q.look.triangles.Length / 3, 200000); }
        }
    }
}
