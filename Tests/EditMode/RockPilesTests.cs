using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class RockPilesTests
    {
        static RockTileParams Loose => new RockTileParams { seed = 5, courses = false, cell = new Vector3(0.6f, 0.5f, 0.6f), perCell = new Vector2Int(1, 3), stretch = 2f };

        [Test]
        public void SameSeed_SameRocks()
        {
            var a = new RockTiles(Loose).Fill(p => 1.2f - p.magnitude, new Bounds(Vector3.zero, Vector3.one * 2.4f), 1); var b = new RockTiles(Loose).Fill(p => 1.2f - p.magnitude, new Bounds(Vector3.zero, Vector3.one * 2.4f), 1);
            Assert.Greater(a.Count, 10); Assert.AreEqual(a.Count, b.Count); for (int i = 0; i < a.Count; i++) { Assert.AreEqual(a[i].id, b[i].id); Assert.AreEqual(a[i].points[7], b[i].points[7]); }
        }

        // A rock ends where its neighbours are nearer: checked in a pile, as shares of all points
        [Test]
        public void Rocks_StayOutOfEachOther()
        {
            var t = new RockTiles(Loose); var c = Loose.cell; int points = 0, over = 0, close = 0, rocks = 0;
            for (int x = -2; x <= 2; x++) for (int y = -2; y <= 2; y++) for (int z = -2; z <= 2; z++) for (int i = 0; i < t.Rocks(x, y, z); i++)
            {
                var round = t.Round(x, y, z, i); var r = t.Make(x, y, z, i, 1); rocks++; bool touches = false;
                foreach (var q in r.points)
                {
                    var w = r.at + q; var p = new Vector3(w.x / c.x, w.y / c.y, w.z / c.z); float own = RockTiles.Far(round[0], p), least = 1e9f; for (int k = 1; k < round.Count; k++) least = Mathf.Min(least, RockTiles.Far(round[k], p));
                    points++; if (own > least * 1.10f) over++; if (own > least * 0.75f) touches = true;
                }
                if (touches) close++;
            }
            Assert.Less(over / (float)points, 0.02f, "points inside a neighbour"); Assert.Greater(close / (float)rocks, 0.95f, "rocks that touch another");
        }

        // The stones of huts and walls: each lies against its neighbours, over the borders of the tiles too, none goes into another, and little is left open between them
        [Test]
        public void LaidStones_Touch_AndLeaveLittleOpen()
        {
            foreach (var kind in new[] { StoneForm.Fieldstone, StoneForm.Slab }) foreach (uint seed in new uint[] { 5, 6 })
            {
                var p = RockTileParams.Of(kind, seed, 0.4f); var t = new RockTiles(p); var all = new List<RockTiles.Rock>(); var mine = new List<RockTiles.Rock>(); for (int x = -2; x < 5; x++) for (int y = -2; y < 5; y++) for (int z = -2; z < 5; z++) { var r = t.Make(x, y, z, 0, 2); all.Add(r); if (Mathf.Min(x, Mathf.Min(y, z)) >= 0 && Mathf.Max(x, Mathf.Max(y, z)) < 3) mine.Add(r); }
                int touches = 0; float worst = 0f; foreach (var r in mine)
                {
                    int n = 0; foreach (var o in all) { if (o == r || (o.at - r.at).magnitude > o.reach + r.reach) continue; float least = 1f; foreach (var q in r.points) least = Mathf.Min(least, RockShape.Out(o.planes, r.at + q - o.at)); worst = Mathf.Min(worst, least); if (least < 0.002f) n++; } Assert.GreaterOrEqual(n, 3, $"{kind} {seed}: a stone with nothing to lie on"); touches += n;
                }
                Assert.Greater(touches / (float)mine.Count, 5f, $"{kind} {seed}: neighbours a stone touches"); Assert.Greater(worst, -0.006f, $"{kind} {seed}: stones in each other");
                int open = 0, points = 0; for (uint k = 0; k < 4000; k++) { float U(uint a) => (TerrainNoise.Hash(k, a, 3u) >> 8) * (1f / 16777216f); var w = Vector3.Scale(p.cell, new Vector3(3f * U(1), 3f * U(2), 3f * U(3))); points++; bool hit = false; foreach (var o in all) if (RockShape.Out(o.planes, w - o.at) < 0f) { hit = true; break; } if (!hit) open++; } Assert.Less(open / (float)points, 0.12f, $"{kind} {seed}: open between them");
            }
        }

        [Test]
        public void Tiles_DoNotRepeatInARow()
        {
            var t = new RockTiles(Loose); var seen = new HashSet<uint>(); int n = 0; for (int x = 0; x < 30; x += RockTiles.Period) { seen.Add(t.Round(x, 1, 1, 0)[0].id * 31u + t.Round(x + 2, 1, 1, 0)[0].id * 7u + t.Round(x, 2, 2, 0)[0].id); n++; } Assert.Greater(seen.Count, 3, $"of {n}");
        }

        // In through the door, over the middle and no way out through the wall, on your feet as in the World scene
        [Test]
        public void Hut_YouCanWalkIn_AndTheWallHolds()
        {
            foreach (uint seed in new uint[] { 3, 8, 21 })
            {
            var plan = new StoneVillage(seed, 7); foreach (var h in plan.houses)
            {
                float Rock(Vector3 p) => Mathf.Max(-p.y, h.hut.Inside(p)); var eye = new Vector3(0f, GemsFooting.Eye, h.hut.room + h.hut.wall + 1.5f); for (int i = 0; i < 400 && eye.z > 0.05f; i++) eye = GemsFooting.Walls(Rock, eye, eye + Vector3.back * 0.05f, false); Assert.Less(eye.z, 0.1f, "in through the door");
                for (int i = 0; i < 200; i++) eye = GemsFooting.Walls(Rock, eye, eye + Vector3.back * 0.05f, false); Assert.Greater(eye.z, -h.hut.room, "the back wall holds"); Assert.Greater(GemsFooting.Over(Rock, 0f, 1.6f, 0f, 9f), 2.2f); Assert.Less(GemsFooting.Over(Rock, 0f, 1.6f, 0f, 9f), h.hut.high, "it has a roof");
            }
            }
        }

        [Test]
        public void Village_HutsStandApart_AndTheGateIsOpen()
        {
            for (uint seed = 1; seed <= 6; seed++) foreach (int huts in new[] { 4, 6, 8 })
            {
            var v = new StoneVillage(seed, huts); Assert.AreEqual(huts, v.houses.Count);
            for (int i = 0; i < huts; i++) for (int j = 0; j < i; j++) { StoneVillage.House a = v.houses[i], b = v.houses[j]; Assert.Greater((a.at - b.at).magnitude, a.hut.room + a.hut.wall + b.hut.room + b.hut.wall + 0.3f); }
            for (float r = 0f; r < v.yard + 12f; r += 0.25f) { var p = v.gate * r; foreach (var h in v.houses) Assert.Greater((p - h.at).magnitude, h.hut.room + h.hut.wall + 0.4f, $"a hut in the way at {r}"); foreach (var w in v.walls) Assert.Less(StoneVillage.Inside(w, p, 0.5f), -0.3f, $"a wall in the way at {r}"); }
            foreach (var h in v.houses) { float a = h.turn * Mathf.Deg2Rad; var d = new Vector2(Mathf.Sin(a), Mathf.Cos(a)); for (float r = h.hut.room + h.hut.wall + 0.3f; r < h.hut.room + h.hut.wall + 2f; r += 0.2f) foreach (var w in v.walls) Assert.Less(StoneVillage.Inside(w, h.at + d * r, 0.5f), -0.2f, "a wall before a door"); }
            }
        }

        // From the room no sky shows between the stones: those that look away from you are not drawn, but for the few that show through the gaps (StoneSight)
        [Test]
        public void Hut_NoSkyThroughTheWall()
        {
            foreach (var of in new[] { StoneSet.Of.Field, StoneSet.Of.Slab })
            {
                var hut = StoneHut.Usual; hut.window = 0f; var l = new List<StoneSet.Stone>(); StoneSet.Get(of).Fill(l, hut.Inside, hut.Box, 0, 77u, SiteGround.Dolomite, 0.6f, 0.34f); var look = StoneSet.Get(of).At(1); var eye = new Vector3(0.2f, 1.3f, -0.1f); float before = Out(), all = l.Count; StoneSight.Mark(l, StoneSet.Get(of), hut, p => p); float after = Out(); int marked = 0; foreach (var s in l) if ((s.what & StoneSight.Through) != 0u) marked++;
                Assert.Greater(before, 0.008f, of + ": the gaps this is about"); Assert.Less(after, 0.002f, of + ": sky through the wall"); Assert.Less(marked, 0.3f * all, of + ": stones drawn for it");
                float Out()
                {
                    int o = 0, n = 0; var seen = new List<(Vector3 at, Vector4 q, int shape)>(); foreach (var s in l) { WorldMasonry.Level(s, eye, out bool hidden); if (hidden) continue; float S(uint v) => (short)(ushort)v / 32767f; seen.Add((s.at - eye, new Vector4(-S(s.turnA), -S(s.turnA >> 16), -S(s.turnB), S(s.turnB >> 16)).normalized, (int)(s.what & 1023u))); }
                    Vector3 Turn(Vector4 q, Vector3 v) { var u = new Vector3(q.x, q.y, q.z); return v + 2f * Vector3.Cross(u, Vector3.Cross(u, v) + q.w * v); } float reach = StoneSet.Get(of).reach;
                    for (uint k = 0; k < 4000; k++)
                    {
                        float a = 0.6f + 5.08f * k / 4000f, up = (5f + 75f * (TerrainNoise.Hash(k, 3u, 5u) >> 8) / 16777216f) * Mathf.Deg2Rad; var d = new Vector3(Mathf.Cos(up) * Mathf.Sin(a), Mathf.Sin(up), Mathf.Cos(up) * Mathf.Cos(a)); n++; bool hit = false; foreach (var s in seen)
                        {
                            float far = Vector3.Dot(s.at, d); if (far < 0f || (s.at - far * d).sqrMagnitude > reach * reach) continue; Vector3 e = Turn(s.q, -s.at), w = Turn(s.q, d); for (int t = s.shape * look.each; t < (s.shape + 1) * look.each && !hit; t += 3)
                            {
                                Vector3 x = look.corners[look.tris[t]].p, y = look.corners[look.tris[t + 1]].p - x, z = look.corners[look.tris[t + 2]].p - x, h = Vector3.Cross(w, z); float v = Vector3.Dot(y, h); if (Mathf.Abs(v) < 1e-12f) continue; var c = e - x; float i = Vector3.Dot(c, h) / v; if (i < 0f || i > 1f) continue; var r = Vector3.Cross(c, y); float j = Vector3.Dot(w, r) / v; hit = j >= 0f && i + j <= 1f && Vector3.Dot(z, r) / v > 0f;
                            } if (hit) break;
                        } if (!hit) o++;
                    } return o / (float)n;
                }
            }
        }

        // The pattern of the laid stones comes again after a set's sides, and still every stone is the one the tiling would have made there
        [Test] public void LaidStonesAreThoseOfTheTiling()
        {
            var p = RockTileParams.Of(StoneForm.Fieldstone, 5u, 0.36f); p.repeat = StoneSet.Side; var t = new RockTiles(p); foreach (var (x, y, z) in new[] { (3, 2, 7), (11, 5, 0), (0, 0, 11) })
            {
                var a = t.Make(x, y, z, 0, 1); var b = t.Make(x - 24, y + 18, z + 36, 0, 1); Assert.AreEqual(a.points.Length, b.points.Length); Assert.AreEqual(a.id, b.id); var way = Vector3.Scale(new Vector3(-24, 18, 36), p.cell); Assert.Less((b.at - a.at - way).magnitude, 1e-3f); for (int i = 0; i < a.points.Length; i++) Assert.Less((a.points[i] - b.points[i]).magnitude, 2e-3f);
            }
            float In(Vector3 q) => Mathf.Min(0.3f - Mathf.Abs(q.x), Mathf.Min(1f - Mathf.Abs(q.y), 3f - Mathf.Abs(q.z))); var box = new Bounds(Vector3.zero, new Vector3(1f, 2.4f, 6.4f)); var had = new RockTiles(p).Fill(In, box, 0, 0.55f, 0.3f); var got = new List<StoneSet.Stone>(); StoneSet.Get(StoneSet.Of.Field).Fill(got, In, box, 0, 0u, SiteGround.Dolomite, 0.55f, 0.3f);
            var look = StoneSet.Get(StoneSet.Of.Field).At(0); Assert.AreEqual(StoneSet.Count * 12, look.corners.Length); for (int i = 0; i < look.tris.Length; i++) Assert.AreEqual(look.tris[i % look.each] + 12u * (uint)(i / look.each), look.tris[i], "the simplest stones share their triangles");
            int seen = 0, front = 0; foreach (var q in got) { WorldMasonry.Level(q, new Vector3(10f, 0f, 0f), out bool hidden); if (hidden) Assert.Less(q.at.x, 0.05f); else seen++; if (q.at.x > 0f) front++; } Assert.Less(seen, 0.8f * got.Count); Assert.GreaterOrEqual(seen, front);
            Assert.Greater(had.Count, 40); Assert.AreEqual(had.Count, got.Count); foreach (var r in had) Assert.IsTrue(got.Exists(q => (q.at - r.at).magnitude < 2e-3f)); foreach (var q in got) Assert.Less(q.what & 1023u, (uint)StoneSet.Count); Assert.Less(StoneSet.Count, 1024);
        }
    }
}
