using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The breaking tool (Scripts/Wood) against sums one can do by hand. Plain numbers, no graphics; runs offline too.
    public class WoodTests
    {
        // A straight stick of n segments from the origin along axis, thick r, each piece L long; branch: starts on a stout post, sideways.
        static ShrubSegment[] Stick(int n, float L, float r, bool branch)
        {
            var s = new ShrubSegment[n + (branch ? 1 : 0)]; int o = 0; Vector3 at = Vector3.zero, axis = Vector3.up;
            if (branch) { s[0] = Seg(Vector3.zero, Vector3.up, 2f, 0.4f, 0.4f, -1, 0, 0, 0); at = Vector3.up * 2f; axis = Vector3.right; o = 1; }
            for (int i = 0; i < n; i++) { int k = i + o; s[k] = Seg(at, axis, L, r, r, k - 1, branch ? 1 : 0, k, branch ? 1 : 0); at += axis * L; }
            return s;
        }
        static ShrubSegment Seg(Vector3 p, Vector3 a, float L, float r0, float r1, int parent, int level, int depth, int start)
        {
            Vector3 x = Vector3.Cross(a, Mathf.Abs(a.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            return new ShrubSegment { pivotLength = new Vector4(p.x, p.y, p.z, L), axisRadius0 = new Vector4(a.x, a.y, a.z, r0), sideRadius1 = new Vector4(x.x, x.y, x.z, r1), wind = new Vector4(1f, p.y, 0.5f, 1f), parent = parent, level = level, chainDepth = depth, axisStart = start };
        }
        static WoodSettings Plain() => new WoodSettings { flaws = 0f, soundness = 1f };
        static PlantWind Still(float deadLimbs = 0f) => new PlantWind { roots = 1000f, dead = 1000f, deadLimbs = deadLimbs, folds = 0.55f };   // no wind matters to it
        static WoodWorld World(WoodSettings s, ShrubSegment[] segs, WoodKind k, out int id, uint seed = 1u, WoodCondition c = default, PlantWind? plant = null)
        {
            var w = new WoodWorld(s); id = w.Add(new WoodShape(segs, null, null, k, s), Vector3.zero, Quaternion.identity, 1f, seed, c, plant ?? Still()); return w;
        }

        [Test]
        public void Check_IsTheStressOfALoadedBeam()
        {
            const float L = 3f, r = 0.05f; var set = Plain(); var kind = WoodKind.Oak; var w = World(set, Stick(6, L / 6f, r, true), kind, out int id);
            float weight = kind.density * Mathf.PI * r * r * L * 9.81f, want = 4f * (weight * L * 0.5f) / (Mathf.PI * r * r * r) / (kind.strength * 0.8f);   // 0.8: the joint is a fork
            Assert.That(w.Look(id), Is.EqualTo(want).Within(0.01f * want), "weight x half the length on a round beam, 4 M / (pi r^3)");
        }

        [Test]
        public void Rods_SagAsABeamDoes()
        {
            const float L = 3f, r = 0.03f, F = 60f; var set = Plain(); var kind = WoodKind.Oak; kind.density = 1f; var w = World(set, Stick(12, L / 12f, r, true), kind, out int id); var t = w.Wake(id);
            Vector3 rest = t.PointAt(12, 1f); for (int i = 0; i < 1500; i++) { w.PullTip(id, 12, t.PointAt(12, 1f) - Vector3.up * 10f, F); w.Step(1f / 100f); }
            float sag = rest.y - t.PointAt(12, 1f).y, I = 0.25f * Mathf.PI * r * r * r * r, want = F * L * L * L / (3f * kind.stiffness * I); Assert.That(t.breaks.Count, Is.EqualTo(0));
            Assert.That(sag, Is.EqualTo(want).Within(0.05f * want), "F L^3 / (3 E I)");
        }

        [Test]
        public void Branch_BreaksAtItsLoad()
        {
            const float L = 2f, r = 0.03f; var set = Plain(); var kind = WoodKind.Oak; float want = kind.strength * 0.8f * Mathf.PI * r * r * r / 4f / L;   // N at the tip
            foreach (bool dead in new[] { false, true })
            {
                var w = World(set, Stick(4, L / 4f, r, true), kind, out int id, 1u, new WoodCondition { dead = dead ? 1f : 0f }, Still(dead ? 1000f : 0f)); var t = w.Wake(id); t.jolted = 1e9f; float f = 0f, load = dead ? want * 0.28f : want;
                float own = kind.density * (dead ? 0.6f : 1f) * Mathf.PI * r * r * L * 9.81f * 0.5f; load -= own;
                for (; t.breaks.Count == 0 && f < 3f * load; f += load / 1200f) { w.PullTip(id, 4, t.PointAt(4, 1f) - Vector3.up * 10f, f); w.Step(1f / 60f); }
                Assert.That(f, Is.EqualTo(load).Within(0.12f * load), dead ? "dead" : "green"); Assert.That(t.breaks[0].rod, Is.EqualTo(1), "at the collar, where the moment is largest");
                w.PullTip(id, 4, t.PointAt(4, 1f) - Vector3.up * 10f, 1.15f * f); for (int i = 0; i < 90; i++) w.Step(1f / 60f); w.Pull(id, -1, default, default, 0f); for (int i = 0; i < 120; i++) w.Step(1f / 60f);
                if (dead) Assert.That(t.breaks[0].left, Is.EqualTo(0), "dead wood snaps through"); else Assert.That(t.breaks[0].left, Is.InRange(1, 24), "green wood hangs on by a strip");
            }
        }

        [Test]
        public void BurntBranch_BreaksAtLess()
        {
            const float L = 2f, r = 0.03f, burnt = 0.3f, left = 0.7f * 0.7f * 0.7f * 0.73f; var set = Plain(); var kind = WoodKind.Oak; float want = kind.strength * 0.8f * left * Mathf.PI * r * r * r / 4f / L - kind.density * Mathf.PI * r * r * L * 9.81f * 0.5f;
            for (int when = 0; when < 3; when++)
            {
                var w = World(set, Stick(4, L / 4f, r, true), kind, out int id); float sound = w.Look(id); if (when > 0) w.Wake(id); w.Weaken(id, 1, burnt); if (when == 2) w.Sleep(id);
                if (when != 1) Assert.That(w.Look(id), Is.EqualTo(sound / left).Within(0.02f * sound / left), "the check at rest");
                var t = w.Wake(id); float f = 0f; for (; t.breaks.Count == 0 && f < 3f * want; f += want / 1200f) { w.PullTip(id, 4, t.PointAt(4, 1f) - Vector3.up * 10f, f); w.Step(1f / 60f); }
                Assert.That(f, Is.EqualTo(want).Within(0.12f * want), "case " + when); Assert.That(t.breaks[0].rod, Is.EqualTo(1), "where it burnt");
            }
        }

        // Every bit of every segment is shown by exactly one instance, but for the torn zones, which their own mesh fills. Wood below a break that was carried away is missing. Null: so it is.
        public static string Fit(WoodTree t, IEnumerable<uint[]> ranges)
        {
            var sh = t.shape; for (int j = 0; j < sh.segments.Length; j++)
            {
                int r = sh.rodOf[j]; bool rod = sh.segmentOf[r] == j; if (!t.Has(r) || t.start[j] > 1f || Array.IndexOf(t.twin, r, sh.count, t.count - sh.count) >= 0) continue; var torn = new List<Vector2>(); float L = sh.segments[j].Length * t.scale;
                if (rod) foreach (var b in t.breaks)
                {
                    if (b.side != Vector2.zero || b.rod >= sh.count) continue; float o = 0f; int k = b.rod; while (k >= 0 && k != r && o < b.cut + b.half) { o += sh.segments[sh.segmentOf[k]].Length * t.scale; k = sh.next[k]; } if (k != r || b.pending && !b.parted) continue;
                    torn.Add(new Vector2(b.stubGone || !b.parted && !b.pending ? 0f : Mathf.Clamp01(((b.pending ? b.cut : b.Below) - o) / L), Mathf.Clamp01((b.cut + (b.pending ? 0f : b.half) - o) / L)));
                }
                if (!t.whole && t.Rooted(j) is var root && root > 0f) torn.Add(new Vector2(0f, root));     // inside the split trunk, left out
                var seen = new List<Vector2>(); foreach (var g in ranges) { Vector2 v = WoodParts.Unpack(g[j]); if (v.x < v.y) seen.Add(v); } seen.Sort((x, y) => x.x.CompareTo(y.x));
                const float e = 0.002f; for (int i = 1; i < seen.Count; i++) if (seen[i].x < seen[i - 1].y - 1e-6f) return $"segment {j}: shown twice";
                foreach (var z in torn) foreach (var v in seen) if (Mathf.Min(z.y, v.y) - Mathf.Max(z.x, v.x) > e) return $"segment {j}: {v} shown in the torn zone {z}";
                seen.AddRange(torn); seen.Sort((x, y) => x.x.CompareTo(y.x)); float to = 0f; foreach (var v in seen) { if (v.x > to + e) break; to = Mathf.Max(to, v.y); } if (to < 1f - e) return $"segment {j} rod {r}: nothing at {to:F4}";
            }
            return null;
        }

        // A dead limb snaps off: the tree goes back to the wind without it, the limb lies as an instance of its own, and the two fit together.
        [Test]
        public void BrokenLimb_IsAnInstanceThatFits()
        {
            const float L = 2f, r = 0.03f; var set = Plain(); var segs = new List<ShrubSegment>(Stick(4, L / 4f, r, true)); foreach (float at in new[] { 0.01f, 0.9f }) { var twig = Seg(segs[1].PointAt(at), Vector3.up, 0.3f, 0.004f, 0.002f, 1, 2, 2, segs.Count); twig.wind.w = at; segs.Add(twig); }
            var w = new WoodWorld(set); var pool = new DrivenShrubsStub(); var s = new WoodShrubs(w, pool); int a = s.Add(7, new WoodShape(segs.ToArray(), null, null, WoodKind.Oak, set), Vector3.zero, Quaternion.identity, 1f, 1u, new WoodCondition { dead = 1f }, Still(1000f)); var t = w.Wake(a); t.jolted = 1e9f;
            for (int i = 0; i < 90; i++) { if (t.Has(4) && t.breaks.Count == 0) w.PullTip(a, 4, t.PointAt(4, 1f) - Vector3.up * 10f, 2500f); else w.Pull(a, -1, default, default, 0f); w.Step(1f / 60f); s.Step(1f / 60f); if (pool.ranges.Count > 0) Assert.That(Fit(t, pool.ranges.Values), Is.Null, "frame " + i); }
            for (int i = 0; i < 1200 && t.Awake; i++) { w.Step(1f / 60f); s.Step(1f / 60f); } for (int i = 0; i < 5; i++) s.Step(1f / 60f);
            Assert.That(pool.pieces.Count, Is.EqualTo(1)); Assert.That(pool.driven, Is.EquivalentTo(pool.pieces), "the tree sways, the limb lies"); Assert.That(pool.cut, Is.EquivalentTo(new[] { 7, 1000 }));
            Vector2 stub = WoodParts.Unpack(pool.ranges[7][1]), limb = WoodParts.Unpack(pool.ranges[1000][1]); var b = t.breaks[0]; Assert.That(stub.x, Is.EqualTo(0f)); Assert.That(limb.y, Is.EqualTo(1f)); Assert.That(limb.x - stub.y, Is.EqualTo((b.cut + b.half - b.Below) / (L / 4f)).Within(0.001f));
            Assert.That(pool.ranges[7][5], Is.EqualTo(WoodParts.All), "the twig below the break stays"); Assert.That(pool.ranges[1000][6], Is.EqualTo(WoodParts.All), "the one above goes");
        }

        // A storm takes thin twigs without waking the tree, and its instance no longer shows them. In a breeze none go.
        [Test]
        public void Storm_TakesTwigsFromASleepingTree()
        {
            var set = Plain(); var segs = new List<ShrubSegment>(Stick(4, 0.5f, 0.03f, true)); for (int i = 0; i < 24; i++) { var twig = Seg(segs[1 + i % 4].PointAt(0.5f), Vector3.up, 0.3f, 0.004f, 0.002f, 1 + i % 4, 2, 2, segs.Count); twig.wind.w = 0.5f; segs.Add(twig); }
            var w = new WoodWorld(set); float speed = 15f; w.wind = p => Vector3.right * speed; var pool = new DrivenShrubsStub(); var s = new WoodShrubs(w, pool); int told = 0, a = s.Add(7, new WoodShape(segs.ToArray(), null, null, WoodKind.Oak, set), Vector3.zero, Quaternion.identity, 1f, 1u, default, new PlantWind { roots = 1000f, twigs = 17f, folds = 0.55f }); w.OnTwig += t => told++;
            void Run() { for (int i = 0; i < 1200; i++) { w.Step(1f / 60f); s.Step(1f / 60f); } }
            Run(); Assert.That(told, Is.EqualTo(0)); speed = 31f; Run(); Assert.That(told, Is.InRange(1, 4)); Assert.That(w.Lost(a).Count, Is.EqualTo(told)); Assert.That(w.Tree(a), Is.Null, "asleep"); Assert.That(pool.driven, Is.Empty);
            for (int j = 0; j < segs.Count; j++) Assert.That(pool.ranges[7][j], Is.EqualTo(new List<int>(w.Lost(a)).Contains(j) ? WoodParts.Hidden : WoodParts.All));
        }

        // An ordinary storm leaves the roots alone; an extreme one turns the tree out of the ground and it lies. Wet ground holds less. The tree does not straighten up afterwards.
        [Test]
        public void Sweep_FindsWhatTheHandWouldHit_AndABlowSnapsOnlyThinWood()
        {
            const float r = 0.03f; var w = World(Plain(), Stick(4, 0.5f, r, true), WoodKind.Oak, out int id);
            Assert.That(w.Sweep(new Vector3(1.25f, 2.1f, -0.4f), new Vector3(1.25f, 2.1f, 0.4f), 0.12f, out int tree, out int rod, out Vector3 at, out Vector3 n)); Assert.That(tree, Is.EqualTo(id)); Assert.That(w.Tree(id), Is.Null, "asking wakes nothing");
            Assert.That((at - new Vector3(1.25f, 2f + r, 0f)).magnitude, Is.LessThan(1e-3f)); Assert.That(n.y, Is.GreaterThan(0.999f)); Assert.That(w.Sweep(new Vector3(1.25f, 2.1f, -0.4f), new Vector3(1.25f, 2.1f, 0.4f), 0.05f, out _, out _, out _, out _), Is.False, "too far");
            Assert.That(w.Strike(id, at, Vector3.down * 40f), Is.EqualTo(rod)); w.Step(1f / 60f); Assert.That(w.Tree(id).breaks.Count, Is.EqualTo(0)); w.Strike(id, at, Vector3.down * 220f); Assert.That(w.Tree(id).breaks.Count, Is.EqualTo(1));
            for (int i = 0; i < 300; i++) w.Step(1f / 60f); Vector3 tip = w.Tree(id).PointAt(4, 1f); Assert.That(tip.y, Is.LessThan(1.8f)); Assert.That(w.Sweep(tip + Vector3.up * 0.1f, tip + Vector3.up * 0.3f, 0.2f, out _, out rod, out _, out _), "and where it is now");
            w.Strike(id, new Vector3(0f, 1f, -0.4f), Vector3.forward * 220f); w.Step(1f / 60f); Assert.That(w.Tree(id).BreakOf(0), Is.Null, "a trunk does not care");
        }

        [Test]
        public void ExtremeWind_TurnsTheTreeOutOfTheGround()
        {
            var set = Plain(); var w = new WoodWorld(set); var pool = new DrivenShrubsStub(); var s = new WoodShrubs(w, pool); float speed = 25f, wet = 0f; w.wind = p => Vector3.right * speed; w.wetness = p => wet;
            var segs = Stick(6, 1.5f, 0.2f, false); for (int i = 0; i < segs.Length; i++) segs[i].level = 0; int a = s.Add(7, new WoodShape(segs, null, null, WoodKind.Oak, set), Vector3.zero, Quaternion.identity, 1f, 1u, default, new PlantWind { roots = 45f, trunk = 1000f, folds = 0.55f }); int told = 0; w.OnBreak += e => { if (e.kind == WoodEventKind.Uproot) told++; };
            float dry = w.Look(a) * 0f + w.Rooting(a); wet = 1f; w.Look(a); Assert.That(w.Rooting(a), Is.GreaterThan(1.3f * dry)); wet = 0.35f;
            void Run(float seconds) { for (int i = 0; i < seconds * 60f; i++) { w.Step(1f / 60f); s.Step(1f / 60f); } }
            Run(10f); Assert.That(told, Is.EqualTo(0)); Assert.That(w.Uprooted(a), Is.False);
            speed = 130f; Run(20f); Assert.That(told, Is.EqualTo(1)); Assert.That(w.Tree(a).roots.angle, Is.GreaterThan(1.2f)); Assert.That(w.Tree(a).breaks.Count, Is.EqualTo(0));
            speed = 0f; Run(20f); int sent = pool.uploads; Run(1f); Assert.That(pool.uploads, Is.EqualTo(sent), "it lies still: nothing to upload"); pool.lost.Add(7); Run(0.1f); Assert.That(pool.uploads, Is.GreaterThan(sent), "but again when the pools were built anew"); Assert.That(pool.lost, Is.Empty); Assert.That(w.Tree(a).Awake, Is.False); Assert.That(w.Tree(a).roots.angle, Is.GreaterThan(1.2f)); Assert.That(pool.driven, Is.EquivalentTo(new[] { 7 }), "it lies in its own slot"); Assert.That(pool.cut, Is.Empty);
        }

        // Room for one cut tree only: the second tree holds until the first lies still out of sight, then the first makes way.
        // Fire takes the radius, so a branch burnt by b holds (1 - b)^3 of its load: at rest, when it is burnt while awake, and after it has slept.
        [Test]
        public void NoRoomForTheCut_TheBreakWaits()
        {
            const float L = 2f, r = 0.03f; var w = new WoodWorld(Plain()); var pool = new DrivenShrubsStub(4, 1); bool seen = true; var s = new WoodShrubs(w, pool) { inSight = b => seen }; var shape = new WoodShape(Stick(4, L / 4f, r, true), null, null, WoodKind.Oak, w.settings);
            int a = s.Add(7, shape, Vector3.zero, Quaternion.identity, 1f, 1u), b = s.Add(8, shape, new Vector3(50f, 0f, 0f), Quaternion.identity, 1f, 1u);
            void Haul(int tree, int frames) { for (int i = 0; i < frames; i++) { var t = w.Wake(tree); w.PullTip(tree, 4, t.PointAt(4, 1f) - Vector3.up * 10f, 2500f); w.Step(1f / 60f); s.Step(1f / 60f); } w.Pull(tree, -1, default, default, 0f); }
            Haul(a, 60); Assert.That(w.Tree(a).breaks.Count, Is.GreaterThan(0)); Assert.That(pool.cut, Is.EquivalentTo(new[] { 7 })); Vector3 tip = w.Tree(a).PointAt(4, 1f), far = tip - pool.bounds[7].center, half = pool.bounds[7].extents; Assert.That(Mathf.Abs(far.x) <= half.x && Mathf.Abs(far.y) <= half.y && Mathf.Abs(far.z) <= half.z, "the box holds the broken limb");
            for (int i = 0; i < 1200 && w.Tree(a).Awake; i++) { w.Step(1f / 60f); s.Step(1f / 60f); } Assert.That(w.Tree(a).Awake, Is.False);
            Haul(b, 30); Assert.That(w.Tree(b).breaks.Count, Is.EqualTo(0), "the first is in sight"); seen = false; Haul(b, 30); Assert.That(w.Tree(b).breaks.Count, Is.GreaterThan(0), "out of sight"); Assert.That(pool.cut, Is.EquivalentTo(new[] { 8 })); Assert.That(pool.driven.Contains(7), Is.False); Assert.That(w.Tree(a), Is.Null);
        }

        [Test]
        public void Swing_GainsNoEnergy()
        {
            var set = Plain(); set.soundness = 1000f; var kind = WoodKind.Oak; var w = World(set, Stick(10, 0.4f, 0.04f, true), kind, out int id); var t = w.Wake(id); w.Strike(id, t.PointAt(8, 1f), new Vector3(20f, 60f, 90f)); w.Step(1f / 60f);
            float first = Energy(t), last = first; for (int i = 0; i < 600; i++) { w.Step(1f / 60f); if (!t.Awake) break; float e = Energy(t); Assert.That(e, Is.LessThan(last + 0.004f * first), "step " + i); last = e; }
            Assert.That(last, Is.LessThan(0.2f * first));
        }
        static float Energy(WoodTree t) => t.Energy(new Vector3(0f, -9.81f, 0f));

        [Test]
        public void SameSeed_SameBreak()
        {
            var heard = new List<string>[3]; for (int k = 0; k < 3; k++)
            {
                var set = new WoodSettings(); var w = World(set, Stick(8, 0.8f, 0.10f, false), WoodKind.Pine, out int id, k == 2 ? 9u : 4u); var log = heard[k] = new List<string>(); w.OnBreak += e => log.Add(e.kind + " " + e.segment + " " + e.point.ToString("F4"));
                w.Fell(id, new Vector3(1f, 0f, 0.2f)); for (int i = 0; i < 500; i++) w.Step(1f / 60f); log.Add(w.Tree(id).PointAt(7, 1f).ToString("F4")); Assert.That(w.Tree(id).PointAt(7, 1f).y, Is.LessThan(1f), "it lies");
                if (w.Tree(id).breaks.Count > 0) log.Add(w.Tree(id).breaks[0].torn[5].ToString("F5"));
            }
            Assert.That(heard[1], Is.EqualTo(heard[0])); Assert.That(heard[2], Is.Not.EqualTo(heard[0]), "another seed tears otherwise");
        }

        [Test]
        public void DeadTree_FallsAsATree()
        {
            int Breaks(float deadBlow) { var set = Plain(); set.soundness = 0.3f; set.deadBlow = deadBlow; var w = World(set, Stick(9, 0.9f, 0.12f, false), WoodKind.Oak, out int id, 3u, new WoodCondition { dead = 1f, dry = 1f }, PlantWind.Oak); w.Fell(id, Vector3.right); for (int i = 0; i < 500; i++) w.Step(1f / 60f); Assert.That(w.Tree(id).PointAt(8, 1f).y, Is.LessThan(1f)); return w.Tree(id).breaks.Count - 1; }
            int firm = Breaks(new WoodSettings().deadBlow), soft = Breaks(0.2f); Assert.That(firm, Is.LessThanOrEqualTo(2), "a trunk in three parts at most"); Assert.That(soft, Is.GreaterThan(firm), "without a sound core it goes to pieces");
            Assert.That(new WoodCondition { dead = 1f }.Bare, Is.InRange(0.5f, 0.9f), "some brown leaves stay");
        }

        [Test]
        public void ChopTakeAndSaw_LoseNoWood()
        {
            var set = Plain(); var w = World(set, Stick(8, 0.6f, 0.08f, false), WoodKind.Oak, out int id); w.Fell(id, Vector3.right); for (int i = 0; i < 700; i++) w.Step(1f / 60f); var t = w.Tree(id);
            Assert.That(w.Aim(new Ray(t.PointAt(5, 0.5f) + Vector3.up * 3f, Vector3.down), 5f, out int tree, out int piece, out Vector3 at), "the fallen stick is found"); Assert.That(w.Chop(tree, piece, at)); for (int i = 0; i < 300; i++) w.Step(1f / 60f);
            Assert.That(w.Aim(new Ray(t.PointAt(7, 0.5f) + Vector3.up * 3f, Vector3.down), 5f, out tree, out piece, out at)); Assert.That(w.Peek(tree, piece, out float length, out _, out float mass)); Assert.That(w.Lift(tree, piece, mass * 0.5f, out _), Is.False, "too heavy");
            Assert.That(w.Lift(tree, piece, 1000f, out WoodPiece p)); Assert.That(p.mass, Is.EqualTo(1000f * Mathf.PI * 0.08f * 0.08f * length).Within(0.02f * mass), "density x volume"); Assert.That(w.Peek(tree, piece, out _, out _, out _), Is.False, "it is gone from the world");
            Assert.That(WoodMeshes.Halve(p, 0.4f * length, out WoodPiece a, out WoodPiece b)); Assert.That(a.mass + b.mass, Is.EqualTo(mass).Within(0.001f * mass)); Assert.That(a.length, Is.EqualTo(0.4f * length).Within(1e-3f)); Assert.That(a.skin.corners, Is.GreaterThan(0)); Assert.That(b.skin.corners, Is.GreaterThan(0));
        }

        [Test]
        public void Fell_MovesATreeThatLiesFrozenAfterLosingALimb()
        {
            var w = World(Plain(), Stick(9, 0.9f, 0.12f, false), WoodKind.Oak, out int id, 3u); var t = w.Wake(id); t.harmed = true; for (int i = 0; i < 400; i++) w.Step(1f / 60f);
            Assert.That(t.Awake, Is.False, "it came to rest"); Assert.That(w.Fell(id, Vector3.right)); for (int i = 0; i < 700; i++) w.Step(1f / 60f); Assert.That(t.PointAt(8, 1f).y, Is.LessThan(1f));
        }

        sealed class Plants : IPlantState { public float dry; public PlantLife life; public float Dryness(int tree) => dry; public PlantLife PlantLife(int tree) => life; public float Flammability(int tree) => 0.4f; }
        // A fire of so many W/m^2 beside the foot, for some minutes. How much of the wood there has gone, 0 .. 1.
        static float Burnt(float dry, float rain, float heat, float minutes, out TreeFire f)
        {
            var w = World(Plain(), Stick(6, 0.5f, 0.05f, false), WoodKind.Oak, out int id); f = new TreeFire(w, new Plants { dry = dry }) { heat = p => p.y < 0.8f ? heat : 0f, rain = p => rain }; f.hearths.Add(new Vector3(0.4f, 0.2f, 0f));
            for (int i = 0; i < minutes * 600f; i++) f.Step(0.1f); var part = f.Of(id).wood[0]; return 1f - part.log.wood / part.wood0;
        }

        [Test]
        public void Fire_TakesADryTree_NotAGreenOne_NorASoakedOne()
        {
            Assert.That(Burnt(0.9f, 0f, 14e3f, 6f, out var f), Is.GreaterThan(0.02f), "drought"); Assert.That(f.burns[0].wood[3].log.charred, Is.GreaterThan(0.2f), "and it climbs"); Assert.That(f.world.Tree(0) != null && f.world.Tree(0).rods[0].radius < 0.05f, "what is burnt is thinner");
            Assert.That(Burnt(0.35f, 0f, 5e3f, 6f, out _), Is.LessThan(0.005f), "a green one by a small fire"); Assert.That(Burnt(0f, 0.6f, 14e3f, 6f, out _), Is.LessThan(0.005f), "a soaked one in the rain");
        }

        [Test]
        public void DeadTree_GoesAsAWhole_AndEarlierThanALivingOne()
        {
            // a trunk with six side limbs in a rising wind: the plant's block says when
            ShrubSegment[] Tree() { var l = new List<ShrubSegment>(Stick(6, 1.5f, 0.2f, false)); for (int i = 0; i < 6; i++) { var s = l[i]; s.level = 0; l[i] = s; } for (int i = 0; i < 6; i++) l.Add(Seg(l[2 + i % 4].PointAt(0.6f), i % 2 == 0 ? Vector3.forward : Vector3.back, 1.8f, 0.05f, 0.02f, 2 + i % 4, 1, 1, l.Count)); return l.ToArray(); }
            foreach (float dead in new[] { 0f, 1f })
            {
                var w = World(new WoodSettings(), Tree(), WoodKind.Oak, out int id, 1u, new WoodCondition { dead = dead }, PlantWind.Oak); float wind = 40f; int limbs = 0; bool gone = false; w.wind = p => Vector3.right * (wind * 1.6f);
                w.OnBreak += e => { if (e.kind == WoodEventKind.Uproot) gone = true; if (e.kind == WoodEventKind.Break && !gone && w.Tree(id).shape.segments[e.segment].level > 0) limbs++; };
                for (int i = 0; i < 900; i++) w.Step(1f / 60f); bool down = w.Tree(id) != null && w.Tree(id).fallen;
                Assert.That(down, Is.EqualTo(dead > 0f), "40 m/s: " + dead); if (dead > 0f) Assert.That(limbs, Is.EqualTo(0));
            }
        }

        [Test]
        public void Explosion_WindGoesOutAndComesBack_OneChargeWounds_MoreFell()
        {
            var one = BlastWind.Of(Vector3.zero, 3f * Explosion.Stick, 0f, 0f); Vector3 at = new Vector3(12f, 0f, 0f); Assert.That(one.At(at, 0f, 0.03f), Is.EqualTo(Vector3.zero), "sound takes 35 ms"); Assert.That(one.At(at, 0.036f, 0.036f).x, Is.GreaterThan(12f)); Assert.That(one.At(at, 1.5f, 1.5f).x, Is.LessThan(-0.5f), "suction");
            float went = 0f, most = 0f; for (int i = 0; i < 600; i++) { float v = one.At(at, i / 60f, (i + 1) / 60f).x; went += v / 60f; most = Mathf.Max(most, went); } Assert.That(Mathf.Abs(went), Is.LessThan(0.05f * most), "the air is back where it was");
            var rings = new float[BlastWind.Rings.Length]; foreach (float t in new[] { 0.1f, 0.3f, 0.8f }) { BlastWind.Strengths(one, t - 0.016f, t, rings); foreach (float r in new[] { 3f, 10f, 25f }) { float sum = 0f; for (int k = 0; k < rings.Length; k++) { float u = r / BlastWind.Rings[k]; if (u < 1f) sum += 3.5f * u * (1f - u * u) * (1f - u * u) * rings[k]; } float want = one.At(new Vector3(r, 0f, 0f), t - 0.016f, t).x; if (one.Speed(r) < BlastWind.Calm) Assert.That(sum, Is.EqualTo(want).Within(2f), $"the wind texture's sum, {r} m, {t} s"); } }

            var l = new List<ShrubSegment>(Stick(9, 0.6f, 0.15f, false)); var w = World(new WoodSettings(), l.ToArray(), WoodKind.Oak, out int id); Vector3 lies = new Vector3(-0.25f, 0.4f, 0f); float need = WoodWorld.Fells(0.3f, 0.1f, 0f) * Explosion.Stick;
            w.Boom(lies, 0.6f * need); for (int i = 0; i < 300; i++) w.Step(1f / 60f); var tree = w.Tree(id); Assert.That(tree.breaks.Count, Is.EqualTo(1)); Assert.That(tree.breaks[0].wound); Assert.That(tree.breaks[0].left, Is.InRange(10, 28)); Assert.That(tree.PointAt(8, 1f).y, Is.GreaterThan(5f), "it stands on the rest");
            w.Boom(lies, 0.6f * need); for (int i = 0; i < 500; i++) w.Step(1f / 60f); Assert.That(tree.PointAt(8, 1f).y, Is.LessThan(1f), "the second one fells it"); Assert.That(tree.PointAt(8, 1f).x, Is.GreaterThan(0f), "away from the charge");
        }

        [Test]
        public void Explosion_SwaysASoundTree_WithoutBreakingIt()
        {
            foreach (bool slow in new[] { false, true })      // slow: frames of 30 to 100 ms
            {
            var w = World(Plain(), Stick(9, 0.6f, 0.15f, false), WoodKind.Oak, out int id); float time = 0f; Vector3 from = new Vector3(-12f, 0.1f, 0f); var one = BlastWind.Of(from, 3f * Explosion.Stick, 0f, 0f); w.blow = (p, dt) => one.At(p, time, time + dt); w.Boom(from, 3f * Explosion.Stick);
            var t = w.Tree(id); float rest = t.ShownAt(8, 1f).x, over = 0f, back = 0f, late = 0f; for (int i = 0; time < 10f; i++) { float dt = slow ? 0.03f + 0.07f * WoodMath.Hash01(3u, (uint)i) : 1f / 60f; w.Step(dt); time += dt; if (w.Tree(id) == null) break; float x = t.ShownAt(8, 1f).x - rest; over = Mathf.Max(over, x); back = Mathf.Min(back, x); if (time > 5.5f) late = Mathf.Max(late, Mathf.Abs(x)); }
            Assert.That(over, Is.GreaterThan(0.15f), "leans away"); Assert.That(back, Is.LessThan(-0.08f), "and swings back"); Assert.That(late, Is.LessThan(0.03f), "over after 5.5 s"); Assert.That(t.breaks.Count, Is.EqualTo(0));
            }
        }

        // The ground is dug away while wood lies or stands on it. A round hole, straight down.
        static WoodWorld Land(out System.Action<Vector3, float, float> dig, ShrubSegment[] segs, out int id, PlantWind plant)
        {
            var holes = new List<Vector4>(); var w = World(new WoodSettings(), segs, WoodKind.Oak, out id, 5u, default, plant); w.ground = (x, z) => { float y = 0f; foreach (var h in holes) if ((x - h.x) * (x - h.x) + (z - h.z) * (z - h.z) < h.y * h.y) y = Mathf.Min(y, -h.w); return y; };
            dig = (at, r, deep) => { holes.Add(new Vector4(at.x, r, at.z, deep)); w.Moved(new Bounds(at, new Vector3(2f * r, 2f * deep, 2f * r))); }; return w;
        }

        [Test]
        public void Ground_DugAway_ALogFallsIn_AStumpGoesDown_FarOffNothingWakes()
        {
            var w = Land(out var dig, Stick(9, 0.9f, 0.12f, false), out int id, Still()); Assert.That(w.Fell(id, Vector3.right)); for (int i = 0; i < 1500; i++) w.Step(1f / 60f);
            var t = w.Tree(id); Assert.That(t.Awake, Is.False, "it lies"); Vector3 tip = t.PointAt(8, 1f); Assert.That(tip.y, Is.GreaterThan(-0.1f));
            dig(new Vector3(0f, 0f, 40f), 2f, 1.5f); dig(new Vector3(3f, 0f, 5f), 2f, 1.5f); Assert.That(t.Awake, Is.False, "a hole elsewhere");
            dig(new Vector3(5f, 0f, tip.z), 7f, 1.5f); Assert.That(t.Awake); for (int i = 0; i < 900; i++) w.Step(1f / 60f);
            Assert.That(t.Awake, Is.False, "it lies again"); for (int i = 0; i < 9; i++) Assert.That(t.PointAt(i, 1f).y, Is.LessThan(-0.9f), "rod " + i); Assert.That(t.PointAt(0, 0f).y, Is.InRange(-1.7f, -1.3f), "the stump went down");
        }

        [Test]
        public void Ground_DugAway_UnderHalfTheRoots_TheTreeGoesOverIntoTheHole_ASpadefulDoesNothing()
        {
            var w = Land(out var dig, Stick(9, 0.9f, 0.3f, false), out int id, PlantWind.Oak); float r = WoodRoots.PlateRadius(w.Shape(id), 1f);
            dig(new Vector3(0.9f * r, 0f, 0f), 0.15f * r, 0.3f); for (int i = 0; i < 300; i++) w.Step(1f / 60f); Assert.That(w.Tree(id) == null || !w.Uprooted(id), "a spadeful");
            dig(new Vector3(6f, 0f, 0f), 6f, 1.5f); Assert.That(w.Undercut(id), Is.InRange(0.35f, 0.6f)); for (int i = 0; i < 1500; i++) w.Step(1f / 60f);
            Assert.That(w.Uprooted(id)); Assert.That((w.Tree(id).state[0].turn * Vector3.up).x, Is.GreaterThan(0.1f), "towards the hole");
        }

        // Roots that a far blast shifted a little, and a limb gone: the tree is still there to be felled. (Lost a limb and moved: it once stood for ever.)
        [Test]
        public void ShiftedRoots_AndALimbGone_TheTreeCanStillBeFelled()
        {
            foreach (string how in new[] { "axe", "blast", "tear" })
            {
                var l = new List<ShrubSegment>(Stick(9, 0.6f, 0.2f, false)); for (int i = 0; i < 9; i++) { var s = l[i]; s.level = 0; l[i] = s; } var w = World(Plain(), l.ToArray(), WoodKind.Oak, out int id, 1u, default, PlantWind.Oak); var t = w.Wake(id); t.roots.hold *= 0.05f; bool gust = true; w.wind = p => Vector3.right * (gust ? 9f : 0f);
                for (int i = 0; i < 600 && !t.roots.moved; i++) w.Step(1f / 60f); gust = false; for (int i = 0; i < 200; i++) w.Step(1f / 60f); t.harmed = true; Assert.That(t.roots.moved, "the roots shifted"); Assert.That(t.roots.angle, Is.LessThan(0.2f), "it stands"); Assert.That(t.PointAt(8, 1f).y, Is.GreaterThan(4f));
                if (how == "axe") Assert.That(w.Fell(id, Vector3.right), how); else if (how == "blast") Assert.That(w.Blast(id, new Vector3(-0.5f, 0.5f, 0f), Vector3.right, 3f), how); else w.Boom(new Vector3(-0.7f, 0.2f, 0f), 10f * Explosion.Stick);
                for (int i = 0; i < 900; i++) w.Step(1f / 60f); Assert.That(t.PointAt(8, 1f).y, Is.LessThan(1.2f), how + ": it lies");
            }
        }

        [Test]
        public void Ground_DugAway_UnderAStumpThatWasCutWithinItsLowestRod_ItGoesDown()
        {
            var w = Land(out var dig, Stick(5, 1.6f, 0.15f, false), out int id, Still()); Assert.That(w.Fell(id, Vector3.right)); for (int i = 0; i < 1500; i++) w.Step(1f / 60f); var t = w.Tree(id); Assert.That(t.rods[0].free, Is.EqualTo(1), "the lowest rod went with the trunk"); Assert.That(t.Awake, Is.False);
            var poses = new ShrubSegFrame[t.shape.segments.Length + WoodTree.Spare]; t.FillPose(poses, null, 0f, true); Assert.That(poses[poses.Length - 1].pivot.y, Is.EqualTo(0f));
            dig(Vector3.zero, 1.2f, 1.5f); for (int i = 0; i < 200; i++) w.Step(1f / 60f); t.FillPose(poses, null, 0f, true); Assert.That(poses[poses.Length - 1].pivot.y, Is.EqualTo(-1.5f).Within(0.02f), "the place its torn end is drawn with");
        }

        [Test]
        public void Explosion_ThrowsAndBreaksALogThatLiesThere_ASmallOneFarOffLeavesItAsleep()
        {
            var l = Stick(8, 0.8f, 0.2f, false); for (int i = 0; i < l.Length; i++) l[i].level = 0; var w = World(new WoodSettings(), l, WoodKind.Oak, out int id, 1u, default, PlantWind.Oak); Assert.That(w.Fell(id, Vector3.right)); for (int i = 0; i < 1500; i++) w.Step(1f / 60f);
            var t = w.Tree(id); Assert.That(t.Awake, Is.False); Vector3 mid = t.PointAt(4, 0.5f); int had = t.breaks.Count; w.Boom(mid + new Vector3(0f, 0f, 14f), 0.2f * Explosion.Stick); Assert.That(t.Awake, Is.False, "a small one far off");
            w.Boom(new Vector3(mid.x, 0.05f, mid.z + 0.1f), 10f * Explosion.Stick); float high = 0f, fast = 0f; for (int i = 0; i < 1500; i++) { w.Step(1f / 60f); for (int k = 1; k < t.count; k++) { high = Mathf.Max(high, t.PointAt(k, 0.5f).y); fast = Mathf.Max(fast, t.state[k].speed.magnitude); } }
            Assert.That(high, Is.InRange(1f, 6f), "thrown up"); Assert.That(fast, Is.LessThan(20f)); Assert.That(t.breaks.Count, Is.GreaterThan(had), "and through"); Assert.That(t.Awake, Is.False, "it lies again");
        }

        [Test]
        public void Snow_BendsALimbWithoutWakingIt_SlidesOffWhenItIsStruck_AndBreaksItWhenItIsTooMuch()
        {
            var set = Plain(); var w = new WoodWorld(set); float lies = 0f; w.snow = p => lies; var laden = new PlantSnow { bends = 0.5f, holds = 30f, breaks = 20f }; int id = w.Add(new WoodShape(Stick(4, 0.5f, 0.03f, true), null, null, WoodKind.Oak, set), Vector3.zero, Quaternion.identity, 1f, 1u, default, PlantWind.Oak, laden);
            var hang = new Quaternion[5]; float[] load = null; Assert.That(w.Hangs(id, hang, ref load), Is.False, "none yet"); var sh = Stick(4, 0.5f, 0.03f, true); float Tip() { Assert.That(w.Hangs(id, hang, ref load)); return (hang[4] * sh[4].Axis).y; }
            lies = 5f; float a = Tip(); lies = 15f; float b = Tip(); Assert.That(a, Is.LessThan(-0.01f)); Assert.That(b, Is.LessThan(2f * a), "more bends it more"); for (int i = 0; i < 300; i++) w.Step(1f / 60f); Assert.That(w.Tree(id), Is.Null, "it only hangs"); lies = 7f;
            var t = w.Wake(id); w.Step(1f / 60f); float low = t.ShownAt(4, 1f).y; float kg = 0f; w.OnSnow += e => kg += e.kg; w.Strike(id, t.PointAt(3, 0.5f), Vector3.down * 40f); float high = low; for (int i = 0; i < 90; i++) { w.Step(1f / 60f); high = Mathf.Max(high, t.ShownAt(4, 1f).y); }
            Assert.That(kg, Is.GreaterThan(0.05f), "it slid off"); Assert.That(high, Is.GreaterThan(low + 0.05f), "and the limb sprang up"); Assert.That(t.breaks.Count, Is.EqualTo(0));
            for (int i = 0; i < 900 && w.Tree(id) != null; i++) w.Step(1f / 60f); Assert.That(w.Tree(id), Is.Null); lies = 0f; for (int i = 0; i < 5; i++) w.Step(1f / 60f); lies = 29f; for (int i = 0; i < 120; i++) w.Step(1f / 60f); Assert.That(w.Tree(id), Is.Not.Null); Assert.That(w.Tree(id).breaks.Count, Is.GreaterThan(0), "too much for it");
            float cold = 0f, wet = 0f; for (int i = 0; i < 10; i++) { cold = SnowLoad.Next(cold, 2f, -10f, 2f, 0.5f); wet = SnowLoad.Next(wet, 2f, -0.5f, 2f, 0.5f); } Assert.That(wet, Is.GreaterThan(1.2f * cold)); Assert.That(SnowLoad.Next(cold, 0f, -10f, 18f, 1f), Is.LessThan(0.3f * cold), "a gale takes dry snow"); Assert.That(SnowLoad.Next(wet, 0f, 6f, 2f, 24f), Is.LessThan(0.2f * wet), "a thaw");
        }

        [Test]
        public void Snow_AsMuchAsItHolds_BreaksNoSoundTree()
        {
            foreach (var snow in new[] { PlantSnow.Oak, PlantSnow.Pine, PlantSnow.Olive })
            {
                float lies = 0f; var w = new WoodWorld(Plain()) { snow = p => lies }; int id = w.Add(new WoodShape(Stick(4, 0.5f, 0.03f, true), null, null, WoodKind.Oak, w.settings), Vector3.zero, Quaternion.identity, 1f, 1u, default, PlantWind.Oak, snow);
                int cracks = 0; w.OnBreak += e => cracks++; lies = snow.holds; for (int i = 0; i < 300; i++) w.Step(1f / 60f); Assert.That(cracks, Is.EqualTo(0), "all at once, " + snow.holds); Assert.That(snow.breaks * 0.86f, Is.GreaterThan(snow.holds));
            }
        }

        [Test]
        public void TwoSystems_AsOne_EachMovesAndCutsItsOwnTree()
        {
            var a = new DrivenShrubsStub(); var b = new DrivenShrubsStub(); var many = new DrivenMany(); Assert.That(many.Add(a), Is.EqualTo(0)); Assert.That(many.Add(b), Is.EqualTo(1)); Assert.That(DrivenMany.Number(1, -1), Is.EqualTo(-1), "no room stays no room");
            var w = new WoodWorld(Plain()); var s = new WoodShrubs(w, many); int one = s.Add(DrivenMany.Number(0, 7), new WoodShape(Stick(4, 0.5f, 0.05f, true), null, null, WoodKind.Oak, w.settings), Vector3.zero, Quaternion.identity, 1f, 1u, default, Still()), two = s.Add(DrivenMany.Number(1, 7), new WoodShape(Stick(6, 0.5f, 0.03f, true), null, null, WoodKind.Pine, w.settings), Vector3.right * 40f, Quaternion.identity, 1f, 2u, new WoodCondition { dead = 1f }, Still());     // dead wood: a green limb would hang on its fibres
            w.Wake(two); for (int i = 0; i < 5; i++) { w.Step(1f / 60f); s.Step(1f / 60f); } Assert.That(a.driven.Count, Is.EqualTo(0)); Assert.That(b.driven.Contains(7)); Assert.That(b.uploads, Is.GreaterThan(0));
            w.Strike(two, w.Tree(two).ShownAt(2, 0.5f), Vector3.down * 400f); for (int i = 0; i < 300; i++) { w.Step(1f / 60f); s.Step(1f / 60f); } Assert.That(b.cut.Contains(7)); Assert.That(b.pieces.Count, Is.InRange(1, 2)); Assert.That(a.cut.Count + a.pieces.Count + a.uploads, Is.EqualTo(0));
            w.Wake(one); for (int i = 0; i < 5; i++) { w.Step(1f / 60f); s.Step(1f / 60f); } Assert.That(a.driven.Contains(7)); s.Remove(two); Assert.That(b.driven.Count + b.cut.Count + b.pieces.Count, Is.EqualTo(0)); Assert.That(a.driven.Contains(7)); s.Remove(one); Assert.That(a.driven.Count, Is.EqualTo(0));
        }

        [Test]
        public void Snow_KnockedOff_FallsWhileItsWhiteGoes_AndTakesNoGreenTwigsAlong()
        {
            foreach (float load in new[] { 0f, 12f })
            {
                var segs = new List<ShrubSegment>(Boughs(2f, 8f)); int bough = segs.Count - 1; for (int k = 0; k < 5; k++) segs.Add(Seg(segs[bough].Pivot + segs[bough].Axis * 0.3f, Vector3.forward, 0.3f, 0.004f, 0.003f, bough, 2, segs[bough].chainDepth + 1, segs.Count));
                float lies = load; var w = World(Plain(), segs.ToArray(), WoodKind.Pine, out int id, 1u, default, Still()); w.snow = p => lies; var t = w.Wake(id); var sh = t.shape; for (int i = 0; i < 20; i++) w.Step(1f / 60f); int rod = -1; foreach (int j in sh.twigs) if (sh.Limbs.of[sh.rodOf[j]] > 0) { rod = sh.rodOf[j]; break; } Assert.That(rod, Is.GreaterThan(0)); int limb = sh.Limbs.of[rod];
                float now = 0f, first = 9f, last = 0f, kg = 0f, white = 0f, drawn = 0f; var pose = new ShrubSegFrame[sh.segments.Length + WoodTree.Spare]; void See() { t.FillPose(pose, null, 0f, true); t.Whiten(pose); drawn = 0f; for (int j = 0; j < sh.segments.Length; j++) if (sh.Limbs.of[sh.rodOf[j]] == limb) drawn += pose[j].pivotPrev.w; }
                See(); white = drawn; w.OnSnow += e => { kg += e.kg; first = Mathf.Min(first, now); last = now; }; w.Strike(id, t.ShownAt(rod, 0.6f), Vector3.down * 150f); int lost = w.Lost(id).Count;
                if (load == 0f) { Assert.That(lost, Is.GreaterThan(0), "a blow does knock twigs off a bare one"); continue; }
                Assert.That(lost, Is.EqualTo(0)); float was = white; w.LetGo(id, limb); for (int i = 0; i < 90; i++) { w.Step(1f / 60f); now += 1f / 60f; See(); Assert.That(drawn, Is.LessThan(was + 0.05f), "it only goes"); if (now < 0.05f) Assert.That(drawn, Is.GreaterThan(0.3f * white), "not all at once"); was = drawn; }
                Assert.That(kg, Is.GreaterThan(0.05f)); Assert.That(drawn, Is.LessThan(0.6f * white)); Assert.That(last, Is.LessThan(1.2f)); Assert.That(w.Lost(id).Count, Is.EqualTo(0)); Assert.That(w.Shaken(id, rod), Is.LessThan(1e-4f));
            }
        }

        [Test]
        public void Snow_Lumps_GrowWithTheLoad_WithoutAJump_AndTheBankRunsOnFromLimbToLimb()
        {
            for (float own = 0.02f; own <= 1f; own += 0.14f)
            {
                Vector2 was = WoodMeshes.LumpGrow(0f, own); Assert.That(was.magnitude, Is.LessThan(1e-4f));
                for (float l = 0.1f; l < 30f; l += 0.1f) { var g = WoodMeshes.LumpGrow(l, own); Assert.That(g.x, Is.GreaterThanOrEqualTo(was.x - 1e-5f)); Assert.That(g.y, Is.GreaterThanOrEqualTo(was.y - 1e-5f)); Assert.That((g - was).magnitude, Is.LessThan(0.06f), "load " + l); was = g; }
                Assert.That(was.x, Is.GreaterThan(0.9f)); Assert.That(was.y, Is.GreaterThan(0.15f), "deep");
            }
            var sh = new WoodShape(Stick(4, 0.5f, 0.03f, false), null, null, WoodKind.Oak, Plain()); var m = new WoodSkin(); WoodMeshes.Bark(m, sh, 0.001f); int joins = 0;
            for (int i = 0; i < m.points; i++) for (int j = 0; j < i; j++) if (m.ride[i].x == m.ride[j].x + 1f && m.ride[i].y == 0f && m.ride[j].y == 1f) { joins++; Assert.That(Mathf.Abs(((Color)m.color[i]).a - ((Color)m.color[j]).a), Is.LessThan(0.01f)); }
            Assert.That(joins, Is.GreaterThan(0));
        }

        [Test]
        public void Snow_ARayAndABlow_MeetTheLimbAsDrawn_AsleepAndAwake()
        {
            var set = Plain(); var w = new WoodWorld(set) { snow = p => 15f }; int id = w.Add(new WoodShape(Stick(4, 0.5f, 0.03f, true), null, null, WoodKind.Oak, set), new Vector3(3f, 0f, 1f), Quaternion.identity, 1.2f, 1u, default, PlantWind.Oak, new PlantSnow { bends = 0.5f, holds = 30f, breaks = 20f });
            for (int round = 0; round < 2; round++)
            {
                w.Rod(id, 4, out Vector3 a, out Vector3 b, out _); Vector3 p = Vector3.Lerp(a, b, 0.7f), from = p + new Vector3(0f, 0f, -3f); if (round == 1) Assert.That((w.Tree(id).PointAt(4, 0.7f) - p).magnitude, Is.GreaterThan(0.05f), "it hangs");
                Assert.That(w.Point(new Ray(from, Vector3.forward), 9f, 0.001f, out _, out int rod, out float at, out _)); Assert.That(rod, Is.EqualTo(4)); Assert.That(at, Is.EqualTo(0.7f).Within(0.1f));
                Assert.That(w.Sweep(p + new Vector3(0f, 0f, -0.2f), p + new Vector3(0f, 0f, -0.04f), 0.05f, out _, out rod, out Vector3 on, out _)); Assert.That(rod, Is.EqualTo(4)); Assert.That((on - p).magnitude, Is.LessThan(0.06f)); if (round == 0) { Assert.That(w.Tree(id), Is.Null, "asking wakes nothing"); w.Wake(id); }
            }
            var t = w.Tree(id); w.Rod(id, 4, out Vector3 a1, out Vector3 b1, out _); Vector3 q = Vector3.Lerp(a1, b1, 0.5f); Assert.That((t.Held(4, q) - t.PointAt(4, 0.5f)).magnitude, Is.LessThan(1e-3f)); Assert.That((t.Drawn(4, t.PointAt(4, 0.5f)) - q).magnitude, Is.LessThan(1e-3f)); Assert.That(w.Strike(id, q, Vector3.back * 5f), Is.EqualTo(4));
        }

        [Test]
        public void DeadLimb_OnALivingTree_IsNotInDangerInStillAir()
        {
            var set = Plain(); set.soundness = 1e-4f; var sh = new WoodShape(Stick(4, 0.5f, 0.03f, true), null, null, WoodKind.Oak, set); sh.deadRod[4] = true; var w = new WoodWorld(set); int id = w.Add(sh, Vector3.zero, Quaternion.identity, 1f, 1u, default, new PlantWind()); Assert.That(w.Look(id), Is.LessThan(0.7f));
        }

        [Test]
        public void Fire_MeltsTheSnowOffATree_WhichBurnsLaterForIt()
        {
            float First(float lies, out float left, out float slid) { var w = World(Plain(), Stick(6, 0.5f, 0.05f, true), WoodKind.Oak, out int id); w.snow = p => lies; float kg = 0f; w.OnSnow += e => kg += e.kg; var f = new TreeFire(w, new Plants { dry = 0.9f }) { heat = p => 14e3f }; f.hearths.Add(new Vector3(0.4f, 0.2f, 0f)); float t = 0f, lit = 1e9f; for (; t < 400f; t += 0.1f) { f.Step(0.1f); w.Step(0.1f); if (f.Of(id) != null && f.Of(id).kw > 1f && lit > 1e8f) lit = t; } left = w.SnowOn(id); slid = kg; return lit; }
            float dry = First(0f, out _, out _), snowy = First(20f, out float left, out float slid); Assert.That(dry, Is.LessThan(390f)); Assert.That(snowy, Is.GreaterThan(dry + 5f)); Assert.That(snowy, Is.LessThan(395f), "but it burns"); Assert.That(left, Is.LessThan(1f)); Assert.That(slid, Is.GreaterThan(0.05f));
        }

        // A trunk with five boughs, one above the other, by turns to either side; twigs with leaves at their ends.
        static ShrubSegment[] Boughs(float low, float high)
        {
            var l = new List<ShrubSegment>(); for (int i = 0; i < 12; i++) l.Add(Seg(Vector3.up * (high / 12f * i), Vector3.up, high / 12f, 0.14f, 0.13f, i - 1, 0, i, 0));
            for (int b = 0; b < 5; b++) { float y = Mathf.Lerp(low, high, b / 4f); int on = Mathf.Min(11, (int)(y / high * 12f)); Vector3 d = b % 2 == 0 ? Vector3.right : Vector3.left; int start = l.Count; for (int i = 0; i < 5; i++) l.Add(Seg(Vector3.up * y + d * (0.4f * i), d, 0.4f, 0.03f - 0.004f * i, 0.026f - 0.004f * i, i == 0 ? on : l.Count - 1, 1, on + 1 + i, start)); }
            return l.ToArray();
        }

        [Test]
        public void Snow_ABlowTakesItOffOneLimb_AndWhatIsDrawnDoesNotBlink()
        {
            var w = World(Plain(), Boughs(2f, 8f), WoodKind.Oak, out int id, 1u, default, Still()); w.snow = p => 12f; var t = w.Wake(id); w.Step(1f / 60f); var sh = t.shape; int limbs = sh.Limbs.first.Length; float before = w.SnowOn(id); Assert.That(limbs, Is.GreaterThanOrEqualTo(6), "every bough is a limb of its own");
            var pose = new ShrubSegFrame[sh.segments.Length + WoodTree.Spare]; var was = new bool[limbs]; var turns = new int[limbs]; w.Strike(id, new Vector3(1.4f, 5f, 0f), Vector3.down * 60f);
            for (int f = 0; f < 300; f++)
            {
                w.Step(1f / 60f); t.FillPose(pose, null, 0f, true); t.Whiten(pose); for (int k = 0; k < limbs; k++) { bool on = pose[sh.segmentOf[sh.Limbs.first[k]]].pivotPrev.w > 0.05f; if (f > 0 && on != was[k]) turns[k]++; was[k] = on; }
            }
            for (int k = 0; k < limbs; k++) Assert.That(turns[k], Is.LessThanOrEqualTo(1), "limb " + k); Assert.That(w.SnowOn(id), Is.LessThan(before - 0.1f)); Assert.That(w.SnowOn(id), Is.GreaterThan(0.45f * before), "the others keep most of theirs");
        }

        [Test]
        public void Fire_UnderATree_MeltsTheSnowOffTheLimbsAboveIt()
        {
            var w = World(Plain(), Boughs(4f, 9f), WoodKind.Oak, out int id, 1u, default, Still()); w.snow = p => 12f; var f = new TreeFire(w, new Plants { dry = 0.35f }) { heat = p => p.y < 1.5f ? 8e3f : 0f }; f.hearths.Add(new Vector3(1.2f, 0.2f, 0f)); float before = 0f, first = -1f, y = 0f, t = 0f; w.OnSnow += e => { if (first < 0f) { first = t; y = e.point.y; } };
            for (; t < 40f; t += 1f / 30f) { w.Step(1f / 30f); f.Step(1f / 30f); if (before == 0f) before = w.SnowOn(id); }
            Assert.That(first, Is.InRange(0.5f, 25f)); Assert.That(w.SnowOn(id), Is.LessThan(0.95f * before)); Assert.That(y, Is.LessThan(6f), "the low ones first");
        }

        [Test]
        public void Blast_TearsTheTrunk_AndItFallsAwayFromIt()
        {
            foreach (float over in new[] { 1f, 8f })
            {
                var l = new List<ShrubSegment>(Stick(6, 1.5f, 0.15f, false)); for (int i = 0; i < 6; i++) { var s = l[i]; s.level = 0; l[i] = s; }
                var w = World(new WoodSettings(), l.ToArray(), WoodKind.Oak, out int id); Assert.That(w.Blast(id, new Vector3(-0.4f, 1f, 0f), Vector3.right, over), Is.True); var t = w.Tree(id); var b = t.breaks[0];
                Assert.That(b.flat, Is.False); Assert.That(t.state[b.rod].at.y, Is.EqualTo(1f).Within(0.4f)); Assert.That(b.half, Is.GreaterThan(over * 0.04f + 0.1f)); Assert.That(w.Blast(id, new Vector3(-0.4f, 1f, 0f), Vector3.right, over), Is.False);
                for (int i = 0; i < 900; i++) w.Step(1f / 60f); Assert.That(t.fallen, Is.True, "over " + over); Assert.That(b.done, Is.True); Assert.That((t.state[b.rod].turn * Vector3.up).x, Is.GreaterThan(0.8f));
            }
        }

        [Test]
        public void Leaves_WitherSecondsBeforeTheyBurn_AndLast()
        {
            var seg = Stick(6, 0.5f, 0.08f, false); Array.Resize(ref seg, 12); for (int i = 6; i < 12; i++) seg[i] = Seg(new Vector3(0f, 0.5f * (i - 6) + 0.4f, 0f), Vector3.right, 0.5f, 0.008f, 0.006f, i - 6, 2, 1, i);
            var w = World(Plain(), seg, WoodKind.Oak, out int id); var f = new TreeFire(w, new Plants { dry = 0.85f }); f.hearths.Add(new Vector3(0.6f, 0.2f, 0f)); f.heat = p => 25e3f; int seen = 0; float t = 0f; var hot = new float[12]; var brown = new float[12]; var half = new float[12];
            for (; t < 240f; t += 1f / 60f)
            {
                f.Step(1f / 60f); var b = f.Of(0); if (b == null) continue; for (int i = 0; i < b.tuft.Length; i++) { var q = b.tuft[i]; if (q == null) continue; if (b.wither[i] < 1f) Assert.That(q.flame == 0f && q.log.wood == q.wood0, "green leaves do not burn"); if (hot[i] == 0f && b.wither[i] > 0.1f) hot[i] = t; if (brown[i] == 0f && b.wither[i] >= 1f) brown[i] = t; if (half[i] == 0f && q.log.wood < 0.5f * q.wood0) { half[i] = t; seen++; Assert.That(brown[i] - hot[i], Is.GreaterThan(1.5f), "withers first"); Assert.That(t - brown[i], Is.GreaterThan(8f), "and burns for a while"); } }
            }
            Assert.That(seen, Is.GreaterThan(0), "some burnt");
        }

        [Test]
        public void ANewTree_DoesNotInheritTheFireOfTheOneThatStoodThere()
        {
            var set = Plain(); var w = World(set, Stick(6, 0.5f, 0.05f, false), WoodKind.Oak, out int id); var f = new TreeFire(w, new Plants { dry = 0.85f }); f.Force(id); for (int i = 0; i < 90; i++) f.Step(1f / 30f); Assert.That(f.Of(id).kw, Is.GreaterThan(5f));
            var shape = w.Shape(id); w.Remove(id); Assert.That(w.Add(shape, Vector3.zero, Quaternion.identity, 1f, 1u), Is.EqualTo(id), "the same number, the same shape"); Assert.That(f.Of(id), Is.Null); for (int i = 0; i < 300; i++) f.Step(1f / 30f); Assert.That(f.burns.Count, Is.Zero); Assert.That(f.HeatAt(Vector3.up), Is.Zero);
        }

        // A pole of 6 m with twigs, struck in its top. Kilowatts after a second and the most of the minute after; how much its trunk is charred.
        static float Struck(float dry, PlantLife life, float rain, out float later, out float scar)
        {
            var seg = Stick(6, 1f, 0.08f, false); Array.Resize(ref seg, 12); for (int i = 0; i < 6; i++) seg[i].level = 0; for (int i = 6; i < 12; i++) seg[i] = Seg(new Vector3(0f, i - 6 + 0.8f, 0f), Vector3.right, 0.5f, 0.008f, 0.006f, i - 6, 2, 1, i);
            var w = World(Plain(), seg, WoodKind.Oak, out int id); var f = new TreeFire(w, new Plants { dry = dry, life = life }) { rain = p => rain }; var s = new TreeStrikes(f); Assert.That(s.Aim(id, out var top), Is.True); Assert.That(s.Draw(7f, new Vector3(9f, 0f, 0f), new Vector3(0f, 2f, -30f)), Is.EqualTo((Vector3?)top)); Assert.That(top.y, Is.GreaterThan(5.7f), "the highest tip");
            s.Hit(top + Vector3.right * 900f, 1f); Assert.That(f.Of(id), Is.Null, "another strike"); s.Draw(7f, top, default); s.Aim(id, out top); s.Draw(7f, top, default); s.Hit(top, 1f); float first = 0f; later = 0f;
            for (int i = 0; i < 1800; i++) { f.Step(1f / 30f); float kw = f.Of(id).kw; if (i == 30) first = kw; if (i > 1500) later = Mathf.Max(later, kw); } scar = f.Of(id).wood[0].log.charred; return first;
        }
        [Test]
        public void Lightning_LightsADryTree_AndOnlyScarsAWetGreenOne()
        {
            Assert.That(Struck(0.85f, PlantLife.Alive, 0f, out float on, out _), Is.GreaterThan(5f), "dry"); Assert.That(on, Is.GreaterThan(5f), "and it burns on"); Assert.That(Struck(0.35f, PlantLife.Dead, 0f, out _, out _), Is.GreaterThan(5f), "dead");
            Assert.That(Struck(0.1f, PlantLife.Alive, 0.6f, out on, out float scar), Is.LessThan(1f), "wet and green"); Assert.That(on, Is.LessThan(1f)); Assert.That(scar, Is.GreaterThan(0.3f)); Assert.That(Struck(0.35f, PlantLife.Alive, 0f, out on, out _), Is.LessThan(1f), "a green summer"); Assert.That(on, Is.LessThan(1f));
            Struck(0.85f, PlantLife.Alive, 1f, out on, out _); Assert.That(on, Is.LessThan(1f), "heavy rain puts it out");
        }
        [Test]
        public void Lightning_GoesForTheTallTreeCloseBy_NotEveryTime_AndNeverForWhatIsNotThere()
        {
            var w = World(Plain(), Stick(6, 0.5f, 0.05f, false), WoodKind.Oak, out int low); var set = Plain(); int tall = w.Add(new WoodShape(Stick(12, 1f, 0.2f, false), null, null, WoodKind.Oak, set), new Vector3(6f, 0f, 0f), Quaternion.identity, 1f, 3u); var f = new TreeFire(w, new Plants { dry = 0.35f }); var s = new TreeStrikes(f); Vector3 eye = new Vector3(0f, 2f, -40f);
            int Hits(Vector3 foot, Vector3 from, out int small) { int big = 0; small = 0; for (int i = 0; i < 400; i++) { var to = s.Draw(91f + 7.13f * i, foot, from); Assert.That(to.HasValue, Is.EqualTo(s.Chosen >= 0)); if (!to.HasValue) continue; if (s.Chosen == tall) { big++; Assert.That((to.Value - new Vector3(6f, 12f, 0f)).magnitude, Is.LessThan(0.3f), "the bolt ends in its top"); } else small++; } return big; }
            int near = Hits(new Vector3(8f, 0f, 0f), eye, out int little), far = Hits(new Vector3(28f, 0f, 0f), eye, out _); Assert.That(near, Is.InRange(240, 385), "mostly, not always"); Assert.That(little, Is.LessThan(near / 4)); Assert.That(far, Is.InRange(140, near - 1), "a tall one 22 m off still gets more than a third"); Assert.That(Hits(new Vector3(50f, 0f, 0f), eye, out _), Is.InRange(40, 200), "less from 44 m");
            Assert.That(Hits(new Vector3(60f, 0f, 0f), eye, out little) + little, Is.Zero, "open ground"); Assert.That(Hits(new Vector3(8f, 0f, 0f), new Vector3(5f, 2f, 0f), out little) + little, Is.Zero, "not beside the camera");
            w.Remove(low); w.Remove(tall); Assert.That(s.Aim(tall, out _), Is.False); Assert.That(s.Draw(5f, default, eye), Is.Null); s.Hit(default, 1f); f.Lightning(tall, default); Assert.That(f.burns.Count, Is.Zero, "no trees");
        }

        // A button's strike is there to show a tree being hit: 8 in 10, whichever way the dice send it. The weather's stay as rare as they were.
        [Test]
        public void AStrikeThatWasAskedFor_MostlyFindsATree_AndNotAlwaysTheSame()
        {
            var set = Plain(); var w = World(set, Stick(12, 1f, 0.2f, false), WoodKind.Oak, out int one); var sh = w.Shape(one); int two = w.Add(sh, new Vector3(25f, 0f, 10f), Quaternion.identity, 0.8f, 2u), behind = w.Add(sh, new Vector3(0f, 0f, -90f), Quaternion.identity, 1f, 3u), beside = w.Add(sh, new Vector3(4f, 0f, -44f), Quaternion.identity, 1f, 4u), off = w.Add(sh, new Vector3(0f, 0f, 200f), Quaternion.identity, 1f, 5u);
            var s = new TreeStrikes(new TreeFire(w, new Plants { dry = 0.35f })); Vector3 eye = new Vector3(0f, 2f, -45f), foot = new Vector3(10f, 0f, 60f); var hits = new int[5]; int all = 0; for (int i = 0; i < 400; i++) if (s.Draw(91f + 7.13f * i, foot, eye, true) is Vector3 to) { all++; hits[s.Chosen]++; Assert.That(to.y, Is.GreaterThan(9f)); }
            Assert.That(all, Is.InRange(290, 350)); Assert.That(hits[one], Is.GreaterThan(60)); Assert.That(hits[two], Is.GreaterThan(25)); Assert.That(hits[behind], Is.LessThan(30), "the camera looks the other way"); Assert.That(hits[beside] + hits[off], Is.Zero, "beside the camera, or too far off");
            int own = 0; for (int i = 0; i < 400; i++) if (s.Draw(91f + 7.13f * i, foot, eye).HasValue) own++; Assert.That(own, Is.Zero, "the weather's, that far from them"); foreach (int t in new[] { one, two, behind }) w.Remove(t); for (int i = 0; i < 20; i++) Assert.That(s.Draw(91f + i, foot, eye, true), Is.Null);
        }

        // Once split, a trunk has more rods than its shape: whatever is done to it next must not look those up there.
        [Test]
        public void ASplitTree_StandsMoreLightning_TheAxeAndABlast()
        {
            var seg = Stick(8, 0.6f, 0.2f, false); for (int i = 0; i < 8; i++) seg[i].level = 0; Array.Resize(ref seg, 16); for (int i = 8; i < 16; i++) seg[i] = Seg(new Vector3(0f, 0.6f * (i - 8) + 0.5f, 0f), i % 2 == 0 ? Vector3.right : Vector3.left, 1f, 0.05f, 0.03f, i - 8, 1, 1, i);
            for (int then = 0; then < 4; then++)
            {
                var w = World(Plain(), seg, WoodKind.Oak, out int id); int splits = 0; w.OnBreak += e => { if (e.kind == WoodEventKind.Split) splits++; }; var f = new TreeFire(w, new Plants { dry = 0.35f, life = PlantLife.Dead }); f.Lightning(id, new Vector3(0f, 4.8f, 0f)); w.Step(1f / 60f); var t = w.Tree(id); int n = t.count; Assert.That(splits, Is.EqualTo(1)); Assert.That(n, Is.GreaterThan(t.shape.count));
                if (then == 1) Assert.That(w.Fell(id, Vector3.right), Is.True); if (then == 2) w.Blast(id, new Vector3(0.5f, 2.2f, 0f), Vector3.left, 2f); if (then == 3) for (int i = 0; i < 600; i++) w.Step(1f / 60f);
                for (int k = 0; k < n; k++) { if (!t.Has(k)) continue; Vector3 at = t.ShownAt(k, 0.5f); f.Lightning(id, at); w.Strike(id, at, Vector3.right * 30f); f.Step(1f / 30f); w.Step(1f / 60f); } Assert.That(splits, Is.EqualTo(1), "once"); Assert.That(f.Of(id).kw, Is.GreaterThan(1f), "but it burns");
            }
        }

        // FireSmoke takes 250 kW for a big fire, with flames. More than that comes out of green wood as steam.
        [Test]
        public void SteamIsNoFire() { Assert.That(TreeFire.Smokes(0f, 290f), Is.False); Assert.That(TreeFire.Smokes(60f, 20f), Is.False); Assert.That(TreeFire.Smokes(900f, 200f), Is.True); }

        // Green wood that was struck: one burst of steam, then wisps, and cold within half a minute.
        [Test]
        public void AStruckGreenTree_SteamsInABurst_AndStops()
        {
            var w = World(Plain(), Stick(12, 1f, 0.2f, false), WoodKind.Oak, out int id); var f = new TreeFire(w, new Plants { dry = 0.35f }); f.Lightning(id, new Vector3(0f, 12f, 0f)); var b = f.Of(id); float Wet() { float sum = 0f; for (int i = 0; i < b.wood.Length; i++) { sum += TreeFire.Steam(b, i, b.wood[i]); if (b.tuft[i] != null) sum += TreeFire.Steam(b, i + b.wood.Length, b.tuft[i]); } return sum; }
            float first = Wet(); Assert.That(first, Is.GreaterThan(5f)); void Run(float s) { for (int i = 0; i < s * 30f; i++) f.Step(1f / 30f); } Run(6f); Assert.That(Wet(), Is.InRange(0.03f * first, 0.35f * first)); Run(24f); Assert.That(Wet(), Is.Zero); foreach (var p in b.wood) Assert.That(p.log.heat, Is.LessThan(95f)); Assert.That(b.hot, Is.False);
        }

        [Test]
        public void HotAir_IsThatOfFireHeat()
        {
            var at = new Vector3(0f, 1f, 0f); var heap = new[] { new WoodHeap { at = at, kw = 60f, from = 0, count = 1 } }; var flame = new[] { WoodFlame.Of(at, 60f, 180f, 7L) };
            foreach (var wind in new[] { Vector3.zero, new Vector3(3f, 0f, 1f) }) foreach (var to in new[] { new Vector3(0f, 1.5f, 0f), new Vector3(0.6f, 2.5f, 0.2f), new Vector3(2f, 0.5f, 0f), new Vector3(5f, 1f, 0f) })
            {
                float want = (to.x < 2f ? FireHeat.Plume(to, 180f, wind) : 0f) + FireHeat.Glow(to.sqrMagnitude, 60f), got = WoodFast.Warm(heap, 1, flame, at + to, wind, 0L, 0f, false, 1f, 0f);
                if (to.x < 2f || wind == Vector3.zero) Assert.That(got, Is.EqualTo(want).Within(0.02f * want + 1f), to + " wind " + wind);
            }
        }

        [Test]
        public void Flash_TakesDryLeaves_AndOnlyScorchesTheTrunk()
        {
            TreeFire Blast(float dry, PlantLife life)
            {
                var seg = Stick(6, 0.5f, 0.08f, false); Array.Resize(ref seg, 12); for (int i = 6; i < 12; i++) seg[i] = Seg(new Vector3(0f, 0.5f * (i - 6) + 0.4f, 0f), Vector3.right, 0.5f, 0.008f, 0.006f, i - 6, 2, 1, i);
                var w = World(Plain(), seg, WoodKind.Oak, out int id); var f = new TreeFire(w, new Plants { dry = dry, life = life }); float t = 0f; f.bath = p => t > 1f && t < 1.25f ? 5e5f : 0f; for (; t < 40f; t += 1f / 60f) f.Step(1f / 60f); return f;
            }
            var dryOne = Blast(0.8f, PlantLife.Alive); var b = dryOne.Of(0); Assert.That(b.Burnt, Is.GreaterThan(0.5f), "its twigs burn"); Assert.That(b.wood[0].flame, Is.LessThan(0.05f), "the trunk does not"); Assert.That(b.wood[0].log.wood / b.wood[0].wood0, Is.GreaterThan(0.95f));
            Assert.That(Blast(0f, PlantLife.Alive).Of(0).Burnt, Is.LessThan(0.05f), "soaked");
        }

        [Test]
        public void CharredTwigs_BendUpwards_AndSoundOnesDoNot()
        {
            var seg = Stick(1, 1f, 0.05f, true); Array.Resize(ref seg, 5); for (int i = 2; i < 5; i++) seg[i] = Seg(new Vector3(1f + 0.2f * (i - 2), 2f, 0f), Vector3.right, 0.2f, 0.004f, 0.003f, i - 1, 2, i, 2);
            var w = World(Plain(), seg, WoodKind.Oak, out int id); var t = w.Wake(id); int n = seg.Length + WoodTree.Spare; var a = new ShrubSegFrame[n]; var b = new ShrubSegFrame[n]; t.FillPose(a, null, 0.02f, true); t.char01 = new Vector4[n]; for (int i = 2; i < 5; i++) t.char01[i] = new Vector4(1f, 0f, 0f, 1f); t.FillPose(b, null, 0.02f, true);
            Vector3 end = WoodTree.On(b[4], seg[4], 1f); Assert.That(end.y - WoodTree.On(a[4], seg[4], 1f).y, Is.GreaterThan(0.05f)); Assert.That((end - (Vector3)b[2].pivot).magnitude, Is.LessThan(0.601f), "no longer than it was");
        }
    }
}
