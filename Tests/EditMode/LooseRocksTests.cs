using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class LooseRocksTests
    {
        [Test]
        public void EveryKindIsClosed_Whole_AndNoPyramid()
        {
            for (int k = 0; k < WorldRocks.Kinds; k++) for (uint s = 1; s <= WorldRocks.Shapes; s++) for (int l = 0; l < WorldRocks.Levels; l++)
            {
                var r = LooseRocks.Make((StoneForm)k, s, l); string who = $"{(StoneForm)k} {s} level {l}"; Vector3 low = Vector3.one * 9f, high = -low; foreach (var p in r.points) { Assert.IsFalse(float.IsNaN(p.x + p.y + p.z), who); low = Vector3.Min(low, p); high = Vector3.Max(high, p); } foreach (var n in r.normals) Assert.AreEqual(1f, n.magnitude, 0.01f, who);
                var size = high - low; Assert.That(size.x, Is.InRange(0.55f, 1.35f), who); Assert.That(size.z, Is.InRange(0.3f, 1.3f), who); if (l == 0) continue;
                float volume = 0f; for (int t = 0; t < r.triangles.Length; t += 3) volume += Vector3.Dot(r.points[r.triangles[t]], Vector3.Cross(r.points[r.triangles[t + 1]], r.points[r.triangles[t + 2]])) / 6f; Assert.Greater(volume / (size.x * size.y * size.z), 0.36f, who + ": a pyramid fills a third of its box, and one turned inside out less than nothing");
            }
        }

        [Test]
        public void TheLibraryHoldsEveryShape()
        {
            var lib = WorldRocks.Build(); for (int g = 0; g < lib.first.Length; g++) { Assert.AreEqual(0, lib.each[g] % 3); for (int i = 0; i < lib.each[g] * WorldRocks.Shapes; i++) Assert.Less(lib.tris[lib.first[g] + i], (uint)lib.corners.Length); if (g % WorldRocks.Levels > 0) Assert.Greater(lib.each[g], lib.each[g - 1]); } Assert.Less(lib.corners.Length * 16 + lib.tris.Length * 4, 8 << 20, "bytes on the card");
        }

        [Test]
        public void TheSameRocksWhereverYouComeFrom()
        {
            var m = WorldGroundTests.Coast(); var a = new RockScatter(new WorldGround(m, 600, 640, 0.5f)); var b = new RockScatter(new WorldGround(m, 641.3, 609.1, 0.5f)); int n = 0; for (int c = 0; c < 3; c++)
            {
                var (i, j) = a.TileAt(c, 5f, 5f); Assert.AreEqual((i, j), b.TileAt(c, -35f, 37f)); var p = new List<RockScatter.Stone>(); var q = new List<RockScatter.Stone>(); for (int k = -1; k <= 1; k++) a.Stones(c, i + k, j, p); for (int k = -1; k <= 1; k++) b.Stones(c, i + k, j, q); Assert.AreEqual(p.Count, q.Count); n += p.Count;
                for (int k = 0; k < p.Count; k++) { Assert.AreEqual(p[k].id, q[k].id); Assert.AreEqual(p[k].kind, q[k].kind); Assert.Less((p[k].at - q[k].at - new Vector3(40f, 0f, -32f)).magnitude, 0.03f); }
            } Assert.Greater(n, 20);
        }

        [Test]
        public void TheyLieOnTheGround()
        {
            var g = new WorldGround(WorldGroundTests.Coast(), 600, 640, 0.5f); var s = new RockScatter(g); var l = new List<RockScatter.Stone>(); for (int c = 0; c < 4; c++) { var (i, j) = s.TileAt(c, 0f, 0f); for (int k = 0; k < 9; k++) s.Stones(c, i + k % 3 - 1, j + k / 3 - 1, l); } Assert.Greater(l.Count, 60);
            foreach (var q in l) { Assert.That(q.at.y - g.Height(q.at.x, q.at.z), Is.InRange(-0.75f * q.size - 0.15f, 0.45f * q.size), $"{q.kind} {q.size}"); Assert.AreEqual(1f, Mathf.Sqrt(q.turn.x * q.turn.x + q.turn.y * q.turn.y + q.turn.z * q.turn.z + q.turn.w * q.turn.w), 0.001f); }
        }

        [Test]
        public void ABigRockIsInTheWay()
        {
            var half = new Vector3(1f, 0.5f, 0.7f); Assert.Greater(WorldRocks.Inside(Vector3.zero, Quaternion.identity, half), 0.4f); Assert.Less(WorldRocks.Inside(new Vector3(0f, 0.6f, 0f), Quaternion.identity, half), 0f); Assert.Greater(WorldRocks.Inside(new Vector3(0f, 0.6f, 0f), new Quaternion(0f, 0f, 0.70710678f, 0.70710678f), half), 0f, "on its end");
        }

        [Test]
        public void EveryKindBreaks_ABigOneLater()
        {
            for (int k = 0; k < WorldRocks.Kinds; k++) { int small = Blows((StoneForm)k, 0.7f), big = Blows((StoneForm)k, 4f); Assert.LessOrEqual(small, 6, $"{(StoneForm)k} 0.7 m"); Assert.LessOrEqual(big, 25, $"{(StoneForm)k} 4 m"); if ((StoneForm)k != StoneForm.Slab) Assert.Greater(big, small, $"{(StoneForm)k}"); }
        }
        static int Blows(StoneForm kind, float size)
        {
            var r = LooseRocks.Make(kind, 3, 2); var p = new Vector3[r.points.Length]; float top = -9f; for (int i = 0; i < p.Length; i++) { p[i] = r.points[i] * size; top = Mathf.Max(top, p[i].y); } var g = BreakSets.One(new BreakPartDef { material = BreakMaterial.Make("Granite"), durable = WorldRocks.Lasts(kind), field = BreakField.FromMesh(p, r.triangles, WorldRocks.Steps(kind)) }); g.Prepare(); float y = top; while (y > -top && g.parts[0].CellAt(new Vector3(0.05f * size, y, 0f)) < 0) y -= 0.004f;
            for (int n = 1; n < 40; n++) if (g.Run(new[] { new BreakLoad { kind = BreakLoadKind.Blow, at = new Vector3(0.05f * size, y, 0f), way = Vector3.down, mass = WorldRocks.BlowMass, speed = WorldRocks.BlowSpeed, sharp = 2f } }, null).chunks.Count > 0) return n; return 99;
        }

        [Test]
        public void YouHitTheRockYouLookAt()
        {
            var half = new Vector3(1f, 0.5f, 0.7f); Assert.AreEqual(5f - 0.95f, WorldRocks.Meets(new Vector3(-5f, 0f, 0f), Vector3.right, Quaternion.identity, half), 0.001f); Assert.AreEqual(5f - 0.475f, WorldRocks.Meets(new Vector3(-5f, 0f, 0f), Vector3.right, new Quaternion(0f, 0f, 0.70710678f, 0.70710678f), half), 0.001f, "on its end"); Assert.Less(WorldRocks.Meets(new Vector3(-5f, 0.6f, 0f), Vector3.right, Quaternion.identity, half), 0f, "over it"); Assert.Less(WorldRocks.Meets(new Vector3(5f, 0f, 0f), Vector3.right, Quaternion.identity, half), 0f, "behind you");
        }

        [Test]
        public void ARockLiesUntilTheGroundUnderItIsGone()
        {
            var half = new Vector3(0.5f, 0.25f, 0.4f); var at = new Vector3(0f, 0.15f, 0f); Assert.IsTrue(WorldRocks.Lies(p => -p.y, at, Quaternion.identity, half)); Assert.IsFalse(WorldRocks.Lies(p => -p.y - 0.6f, at, Quaternion.identity, half), "dug away"); Assert.IsTrue(WorldRocks.Lies(p => p.x > -0.1f ? -p.y : -1f, at, Quaternion.identity, half), "on the brink"); Assert.IsFalse(WorldRocks.Lies(p => p.x > 0.35f ? 1f : -1f, at, Quaternion.identity, half), "over the brink");
        }
    }
}
