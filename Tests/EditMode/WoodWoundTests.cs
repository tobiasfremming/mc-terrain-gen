using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class WoodWoundTests
    {
        [Test]
        public void ATrunkTornOnOneSide_KeepsItsBarkRoundTheBack_AndTheWoodLiesInIt()
        {
            var seg = new ShrubSegment[6]; for (int i = 0; i < 6; i++) seg[i] = new ShrubSegment { pivotLength = new Vector4(0f, 1.5f * i, 0f, 1.5f), axisRadius0 = new Vector4(0f, 1f, 0f, 0.25f), sideRadius1 = new Vector4(1f, 0f, 0f, 0.25f), wind = new Vector4(0f, 1.5f * i, 0f, 0f), parent = i - 1, axisStart = 0, level = 0 };
            var w = new WoodWorld(new WoodSettings { flaws = 0f, soundness = 1f }); int id = w.Add(new WoodShape(seg, null, null, WoodKind.Oak, w.settings), Vector3.zero, Quaternion.identity, 1f, 1u); var t = w.Wake(id);
            foreach (float hurt in new[] { 0.1f, 0.5f, 0.95f })
            {
                t.breaks.Clear(); var b = t.Crack(0, new WoodBreak(), Vector3.left, 0f, w.settings, 1f, hurt); Assert.That(b.wound); var m = new WoodSkin(); WoodMeshes.Open(m, t, b); Assert.That(m.points, Is.GreaterThan(500));
                int back = 0, bare = 0; float stands = 0f, deepest = 1f; for (int i = 0; i < m.points; i++)
                {
                    Vector3 p = m.arm[i]; Assert.That(!float.IsNaN(p.x + p.y + p.z + m.normal[i].x)); float r = new Vector2(p.x, p.z).magnitude; Assert.That(m.ride[i].x, Is.InRange(0f, 1f)); stands = Mathf.Max(stands, r);
                    if (p.x > 0.05f && Vector3.Dot(p.normalized, Vector3.right) > 0f && Mathf.Abs(p.z) < p.x) { back++; Assert.That(m.skin[i].z > 0.5f || Mathf.Abs(r - 0.25f) < 0.02f, "only bark on the far side"); Assert.That(r, Is.EqualTo(0.25f).Within(0.02f)); } else if (m.skin[i].z < 0.5f) { bare++; deepest = Mathf.Min(deepest, r); }
                }
                Assert.That(back, Is.GreaterThan(50)); Assert.That(bare, Is.GreaterThan(300)); Assert.That(deepest, Is.LessThan(0.245f).And.GreaterThan(0.08f)); Assert.That(stands, Is.LessThan(0.6f));
            }
        }

        // A trunk with five pairs of limbs.
        static ShrubSegment[] Pole()
        {
            var g = new List<ShrubSegment>(); for (int i = 0; i < 8; i++) g.Add(Piece(Vector3.up * i, Vector3.up, 1f, 0.2f - 0.018f * i, 0.182f - 0.018f * i, i - 1, 0, 0, i > 0 ? 1f : 0f)); for (int i = 2; i < 7; i++) for (int k = -1; k <= 1; k += 2) { int at = g.Count; Vector3 a = new Vector3(k, 0.2f, 0.1f * i - 0.4f).normalized; g.Add(Piece(Vector3.up * (i + 0.5f), a, 0.9f, 0.035f, 0.028f, i, 1, at, 0.5f)); g.Add(Piece(Vector3.up * (i + 0.5f) + a * 0.9f, a, 0.9f, 0.028f, 0.015f, at, 1, at, 1f)); }
            return g.ToArray();
        }
        static ShrubSegment Piece(Vector3 p, Vector3 a, float L, float r0, float r1, int parent, int level, int start, float w) { Vector3 e = WoodMath.Side(a); return new ShrubSegment { pivotLength = new Vector4(p.x, p.y, p.z, L), axisRadius0 = new Vector4(a.x, a.y, a.z, r0), sideRadius1 = new Vector4(e.x, e.y, e.z, r1), wind = new Vector4(0f, p.y, 0f, w), parent = parent, axisStart = start, level = level }; }

        // Lightning: one half stays standing on its half of the wood; the other tears off at its foot and comes down, not broken across at every joint on the way.
        [Test]
        public void ASplitTrunk_KeepsOneHalfStanding_AndTheOtherFallsInOnePiece()
        {
            for (uint seed = 1; seed <= 3; seed++)
            {
                var w = new WoodWorld(new WoodSettings { flaws = 0f, soundness = 1f }); int id = w.Add(new WoodShape(Pole(), null, null, seed == 2 ? WoodKind.Pine : WoodKind.Oak, w.settings), Vector3.zero, Quaternion.identity, 1f, seed); var t = w.Wake(id); w.Step(1 / 60f); Assert.That(w.Split(id, new Vector3(0f, 6f, 0f)));
                int own = t.twin[t.count - 1], off = t.count - 1; float tall = t.PointAt(own, 1f).y; float Lean() => Vector3.Angle(t.PointAt(off, 1f) - t.state[t.shape.count].at, t.PointAt(own, 1f) - t.state[t.twin[t.shape.count]].at); for (int f = 0; f < 60; f++) w.Step(1 / 60f); float after1 = Lean(); for (int f = 0; f < 30; f++) w.Step(1 / 60f); Assert.That(Lean(), Is.GreaterThan(after1 + 0.3f), "it is on its way already"); foreach (var b in t.breaks) Assert.That(b.side, Is.Not.EqualTo(Vector2.zero), "a second after the stroke nothing has broken across");
                for (int f = 0; f < 720; f++) w.Step(1 / 60f); Assert.That(t.PointAt(own, 1f).y, Is.GreaterThan(0.95f * tall), $"{seed}: one half stands"); Assert.That(t.PointAt(off, 1f).y, Is.LessThan(0.5f * tall), $"{seed}: the other is down");
            }
        }

        // Its halves are made on another thread: till they are there the trunk is drawn in one piece, afterwards only they are, and no limb's open root shows in the split.
        [Test]
        public void ASplitTrunk_IsDrawnWhole_UntilItsHalvesAreMade()
        {
            var w = new WoodWorld(new WoodSettings { flaws = 0f, soundness = 1f }); int id = w.Add(new WoodShape(Pole(), null, null, WoodKind.Oak, w.settings), Vector3.zero, Quaternion.identity, 1f, 3u); var t = w.Wake(id); w.Step(1 / 60f); Assert.That(w.Split(id, new Vector3(0f, 6f, 0f))); int row = t.shape.segmentOf[t.count - 1 is var last ? t.twin[last] : 0];
            Assert.That(t.whole); Assert.That(t.Drawn(row), Is.EqualTo(0f)); var made = new WoodMeshes.Halves(t); var thread = new System.Threading.Thread(made.Make); thread.Start(); thread.Join(); Assert.That(made.done && made.wrong == null); t.whole = false; Assert.That(t.Drawn(row), Is.EqualTo(2f));
            for (int h = 0; h < 2; h++) { var alone = new WoodSkin(); WoodMeshes.Half(alone, t, t.twin[t.shape.count], WoodMeshes.Across(t), h == 1, t.seed); Assert.That(made.skins[h].points, Is.EqualTo(alone.points)); Assert.That(alone.points, Is.GreaterThan(500)); }
            int limbs = 0; for (int j = 0; j < t.shape.segments.Length; j++) if (t.Rooted(j) is var at && at > 0f) { limbs++; Assert.That(t.Drawn(j), Is.GreaterThanOrEqualTo(at)); } Assert.That(limbs, Is.GreaterThan(4));
        }

        // However it is broken: what still holds on grows out of wood that is drawn, and what has come loose does not hang in the air.
        [Test]
        public void HoweverATreeBreaks_NothingHangsWithoutWoodUnderIt()
        {
            foreach (string way in new[] { "split", "fell", "chop", "blast", "fire" }) for (uint seed = 1; seed <= 3; seed++)
            {
                var w = new WoodWorld(new WoodSettings { flaws = 0f, soundness = 1f }); int id = w.Add(new WoodShape(Pole(), null, null, seed == 2 ? WoodKind.Pine : WoodKind.Oak, w.settings), Vector3.zero, Quaternion.identity, 1f, seed); var t = w.Wake(id); void Run(float s) { for (int i = 0; i < s * 60f; i++) w.Step(1f / 60f); }
                if (way == "split") Assert.That(w.Split(id, new Vector3(0f, 6f, 0f))); else if (way == "fell") Assert.That(w.Fell(id, Vector3.right)); else if (way == "blast") Assert.That(w.Blast(id, new Vector3(-0.4f, 1f, 0f), Vector3.right, 1.5f));
                else if (way == "chop") { w.Fell(id, Vector3.right); Run(12f); int log = -1; for (int i = 0; i < t.count && log < 0; i++) if (t.rods[i].mass > 0f && t.rods[i].free != 0 && t.shape.segments[t.shape.segmentOf[i]].level == 0) log = i; if (log >= 0) w.Chop(id, log, t.PointAt(log, 0.5f)); }
                else { w.Weaken(id, 3, 0.85f); w.Through(id, 3); int limb = t.shape.count - 1; w.Weaken(id, t.shape.segmentOf[limb], 0.85f); w.Through(id, limb); }
                Run(15f); Check(way + " " + seed, t);
            }
        }
        static void Check(string what, WoodTree t)
        {
            var sh = t.shape; int n = sh.segments.Length; if (what.StartsWith("split")) Assert.That(t.count, Is.GreaterThan(sh.count + 2), what);
            // where a rod's wood is drawn from, and whether a torn end of its own fills up what is missing
            bool Seen(int rod, float at)
            {
                if (t.Halved(rod)) { int k = 0; if (rod >= sh.count) k = rod - sh.count; else while (t.twin[sh.count + k] != rod) k++; return t.Drawn(t.HalfRow(k, rod >= sh.count)) == 0f; }
                if (t.Drawn(sh.segmentOf[rod]) <= at + 0.01f) return true; foreach (var b in t.breaks) if (b.side == Vector2.zero && !t.Halved(b.rod)) for (int q = b.rod, o = 0; q >= 0 && o < 4; q = t.Next(q), o++) if (q == rod) return true; return false;
            }
            for (int i = 0; i < t.count; i++)
            {
                if (t.rods[i].mass <= 0f) continue; Assert.That(Seen(i, 1f), $"{what}: rod {i} is not drawn"); int p = t.rods[i].free != 0 ? -1 : t.rods[i].parent; if (p >= 0) Assert.That(Seen(p, i < sh.count ? sh.segments[sh.segmentOf[i]].wind.w : 1f), $"{what}: rod {i} hangs on rod {p}, which is not drawn there");
                if (t.Root(i) != i || i == 0 && t.rods[0].free == 0) continue; if (t.quiet[i] >= 0f && t.state[i].speed.magnitude > 0.3f) continue;      // a loose piece at rest: on the ground, or on another one
                float low = 1e9f, near = 1e9f; for (int a = 0; a < t.count; a++) if (t.rods[a].mass > 0f && t.Root(a) == i) { low = Mathf.Min(low, Mathf.Min(t.PointAt(a, 0f).y, t.PointAt(a, 1f).y) - t.rods[a].radius); for (int c = 0; c < t.count; c++) if (t.rods[c].mass > 0f && t.Root(c) != i) for (int u = 0; u <= 6; u++) for (int v = 0; v <= 6; v++) near = Mathf.Min(near, (t.PointAt(a, u / 6f) - t.PointAt(c, v / 6f)).magnitude - t.rods[a].radius - t.rods[c].radius); }
                Assert.That(Mathf.Min(low, near), Is.LessThan(0.15f), $"{what}: the piece from rod {i} hangs in the air, {low} m up, {near} m from anything");
            }
            if (t.count == sh.count) return;
            // the halves' meshes ride on rows that are there, and stand where the rods are
            var pose = new ShrubSegFrame[WoodTree.Rows(sh)]; t.FillPose(pose, null, 0f, true); var m = new WoodSkin(); for (int h = 0; h < 2; h++)
            {
                m.Clear(); WoodMeshes.Half(m, t, t.twin[sh.count], Vector3.right, h == 1, 5u); m.Pose(sh.segments, pose, t.start, t); int on = 0; for (int i = 0; i < m.points; i++) { int row = (int)m.ride[i].x, rod = t.HalfOf(row); if (row < n) continue; on++; if (rod < 0) continue; Vector3 a = t.foot + t.state[rod].at + t.state[rod].turn * (sh.segments[sh.segmentOf[rod < sh.count ? rod : t.twin[rod]]].Axis * m.ride[i].y - t.shift[rod]); Assert.That((m.at[i] - a).magnitude, Is.LessThan(0.9f), $"{what}: half {h} is drawn away from its rod {rod}, row {row - n}, at {m.ride[i].y}, twins {t.count - sh.count}, {m.at[i]} instead of {a}"); }
                Assert.That(on, Is.GreaterThan(m.points * 8 / 10), what);
            }
        }

        // What is drawn of a broken tree has no ring left hanging, no triangle that reaches from one piece to another, and none that reaches farther than it did on the whole tree.
        [Test]
        public void ATreeSplitCutOrTorn_DrawsNothingThatHangsOut()
        {
            foreach (string way in new[] { "split", "fell", "blast" }) for (uint seed = 1; seed <= 3; seed++)
            {
                var pole = Pole(); for (int i = 1; i < 8; i++) { Vector3 a = new Vector3(0.25f * Mathf.Sin(2f * i), 1f, 0.2f * Mathf.Cos(3f * i)).normalized; pole[i].axisRadius0 = new Vector4(a.x, a.y, a.z, pole[i].axisRadius0.w); Vector3 at = pole[i - 1].End, e = WoodMath.Side(a); pole[i].pivotLength = new Vector4(at.x, at.y, at.z, 1f); pole[i].sideRadius1 = new Vector4(e.x, e.y, e.z, pole[i].sideRadius1.w); }     // a crooked one
                for (int i = 8; i < pole.Length; i++) { Vector3 at = pole[pole[i].parent].PointAt(pole[i].wind.w); pole[i].pivotLength = new Vector4(at.x, at.y, at.z, pole[i].Length); }
                var w = new WoodWorld(new WoodSettings { flaws = 0f, soundness = 1f }); int id = w.Add(new WoodShape(pole, null, null, WoodKind.Oak, w.settings), Vector3.zero, Quaternion.identity, 1f, seed); var t = w.Wake(id);
                if (way == "split") Assert.That(w.Split(id, new Vector3(0f, 6f, 0f))); else if (way == "fell") Assert.That(w.Fell(id, Vector3.right)); else Assert.That(w.Blast(id, new Vector3(-0.4f, 1f, 0f), Vector3.right, 1.5f));
                for (int part = 0; part < 4; part++) { for (int i = 0; i < 240; i++) w.Step(1f / 60f); Drawn($"{way} {seed} after {4 * part + 4} s", t); }
            }
        }
        static void Drawn(string what, WoodTree t)
        {
            var sh = t.shape; var g = sh.segments; int n = g.Length; var pose = new ShrubSegFrame[WoodTree.Rows(sh)]; t.FillPose(pose, null, 0f, true); if (t.breaks.Count > 0) t.Taper(pose);
            var from = new float[n]; for (int i = 0; i < n; i++) from[i] = t.Drawn(i); var m = new WoodSkin(); WoodMeshes.Bark(m, sh, 0f); m.Pose(g, pose, from, t);
            for (int c = 0; c < m.corners; c += 3)
            {
                int s = (int)m.ride[m.tri[c]].x; bool below = true; for (int e = 0; e < 3; e++) { Assert.That((int)m.ride[m.tri[c + e]].x, Is.EqualTo(s), "one row a triangle"); below &= m.ride[m.tri[c + e]].y < from[s]; }
                if (from[s] >= 1f) { Assert.That(Area(m, c), Is.LessThan(1e-6f), $"{what}: a ring of the hidden segment {s} hangs there"); continue; }
                if (below) { Vector3 at = WoodTree.On(pose[s], g[s], from[s]), up = (WoodTree.On(pose[s], g[s], Mathf.Min(1f, from[s] + 0.02f)) - WoodTree.On(pose[s], g[s], from[s] - 0.02f)).normalized; for (int e = 0; e < 3; e++) Assert.That(Mathf.Abs(Vector3.Dot(m.at[m.tri[c + e]] - at, up)), Is.LessThan(0.03f), $"{what}: a ring below the cut of segment {s} stands out of it"); }
                Reaches(m, c, s, $"{what}: bark of segment {s}");
            }
            if (t.count > sh.count) for (int h = 0; h < 2; h++) { m.Clear(); WoodMeshes.Half(m, t, t.twin[sh.count], Vector3.right, h == 1, 5u); m.Pose(g, pose, null, t); for (int c = 0; c < m.corners; c += 3) { int s = (int)m.ride[m.tri[c]].x; for (int e = 0; e < 3; e++) Assert.That((int)m.ride[m.tri[c + e]].x, Is.EqualTo(s), "one row a triangle"); if (s >= n && t.HalfOf(s) < 0) continue; Reaches(m, c, s < n ? s : sh.segmentOf[t.twin[sh.count + (s - n) % WoodTree.Spare]], $"{what}: half {h}"); } }
            foreach (var b in t.breaks)
            {
                if (t.Bare(b)) continue; m.Clear(); WoodMeshes.Open(m, t, b); m.PoseTorn(g, pose, t.SegOf(b.rod), t.StubRow(b), t.OverRow(b));
                if (b.side != Vector2.zero && !b.done && b.left > 0) for (int i = 0; i < m.points; i++) if (m.skin[i].z > 0.5f && m.ride[i].x == 0f) { int p = g[t.SegOf(b.rod)].parent; Assert.That(((Vector3)pose[p].pivot + new Quaternion(pose[p].q1.x, pose[p].q1.y, pose[p].q1.z, pose[p].q1.w) * (m.arm[i] - g[p].Pivot) - m.at[i]).magnitude, Is.LessThan(1e-3f), what + ": the bark of a half that holds on does not run on from the trunk"); }
                for (int c = 0; c < m.corners; c += 3) for (int e = 0; e < 3; e++) { int x = m.tri[c + e], y = m.tri[c + (e + 1) % 3]; if (b.left == 0) Assert.That(m.ride[x].x, Is.EqualTo(m.ride[y].x), $"{what}: a torn end reaches over to the other piece"); if (m.ride[x].x == m.ride[y].x) Assert.That((m.at[x] - m.at[y]).magnitude, Is.EqualTo((m.arm[x] - m.arm[y]).magnitude).Within(0.01f), what + ": a torn end is stretched"); }
            }
            float Area(WoodSkin k, int c) => Vector3.Cross(k.at[k.tri[c + 1]] - k.at[k.tri[c]], k.at[k.tri[c + 2]] - k.at[k.tri[c]]).magnitude;
            void Reaches(WoodSkin k, int c, int s, string where)
            {
                Vector3 Rest(int i) => g[s].Axis * (g[s].Length * k.ride[i].y) + k.arm[i]; for (int e = 0; e < 3; e++) { int x = k.tri[c + e], y = k.tri[c + (e + 1) % 3]; float now = (k.at[x] - k.at[y]).magnitude, was = (Rest(x) - Rest(y)).magnitude; Assert.That(now, Is.LessThan(1.6f * was + 0.1f), $"{where}: an edge of {was} m reaches {now} m"); }
            }
        }

        [Test]
        public void ATornEnd_IsWoodInsideItsBark_RootedInIt_AndTakesAnOutline()
        {
            var w = new WoodWorld(new WoodSettings { flaws = 0f, soundness = 1f }); int id = w.Add(new WoodShape(Pole(), null, null, WoodKind.Oak, w.settings), Vector3.zero, Quaternion.identity, 1f, 1u); var t = w.Wake(id); var b = t.Crack(1, new WoodBreak(), Vector3.left, 0f, w.settings, 0.5f, 2f); b.alive = 0u; b.left = 0; b.done = true; var m = new WoodSkin(); WoodMeshes.Torn(m, t, b); int count = m.points; float r = b.radius, most = 0f;
            for (int i = 0; i < m.points; i++) { Vector3 p = m.arm[i]; Assert.That(!float.IsNaN(p.x + p.y + p.z + m.normal[i].x)); most = Mathf.Max(most, new Vector2(p.x, p.z).magnitude); Assert.That(m.color[i].r, Is.GreaterThanOrEqualTo(m.color[i].b), "no white ends"); } Assert.That(most, Is.LessThan(1.6f * r));
            // an oval trunk, twice as wide as our round one: the bark's ends lie on it
            var loop = new List<Vector3>(); Vector3 x = Vector3.right; Vector3 y = Vector3.Cross(Vector3.up, x); for (int i = 0; i < 90; i++) loop.Add(x * (2f * r * Mathf.Cos(i * 4f * Mathf.Deg2Rad)) + y * (1.5f * r * Mathf.Sin(i * 4f * Mathf.Deg2Rad))); b.rim = WoodMeshes.Rim(loop, Vector3.zero, x, y, r); Assert.That(b.rim[0], Is.EqualTo(2f).Within(0.02f)); Assert.That(b.rim[WoodMeshes.Rims / 4], Is.EqualTo(1.5f).Within(0.02f));
            m.Clear(); WoodMeshes.Torn(m, t, b); Assert.That(m.points, Is.EqualTo(count)); float far = 0f; for (int i = 0; i < m.points; i++) if (m.skin[i].z > 0.5f) far = Mathf.Max(far, new Vector2(m.arm[i].x, m.arm[i].z).magnitude); Assert.That(far, Is.InRange(1.8f * r, 2.3f * r));
        }
    }
}
