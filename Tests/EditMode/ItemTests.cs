using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class ItemTests
    {
        static Item Log(float l = 1.2f, float r = 0.06f) => Item.Wood(l, r, r, 0.15f);
        static Item Stick(float l = 0.8f, float r = 0.015f) => Item.Wood(l, r, r, 0.12f);
        static Vector3 End(Item i, Placed p, int which) => p.at + p.turn * (which == 0 ? i.chain[0].a : i.chain[0].b);

        [Test] public void Bag_GivesBackWhatGoes()
        {
            var bag = new Bag(); var gone = new List<Item>(); var stone = Item.Stone(new Vector3(0.05f, 0.04f, 0.05f)); bag.Take(Item.GlassBottle(1u, 0.5f)); bag.Take(Item.GlassBottle(2u, 0.5f)); bag.Take(stone); bag.Take(Stick()); Assert.IsNotNull(bag.InHand.wick);
            bag.TakeOut(i => i.wick != null || i.Burns, gone); Assert.AreEqual(3, gone.Count); Assert.IsNull(bag.InHand, "the bottle in the hand went"); Assert.AreEqual(stone.Mass, bag.Mass, 1e-4f);
            for (int s = 0; s < Bag.Slots; s++) if (bag.Top(s) == stone) bag.Select(s); Assert.AreSame(stone, bag.InHand); gone.Clear(); bag.TakeOut(i => i.wick != null, gone); Assert.AreSame(stone, bag.InHand, "it stays in the hand"); Assert.IsEmpty(gone);
            var log = Log(); bag.Take(log); bag.TakeOut(i => i == bag.Arms, gone); Assert.AreSame(log, gone[0]); Assert.IsNull(bag.Arms);
        }
        [Test] public void Bag_KeepsToItsSlotsAndWeight()
        {
            var bag = new Bag { limit = 20f }; Assert.IsNull(bag.Take(Item.DryGrass(0.1f))); Assert.IsNull(bag.Take(Item.DryGrass(0.1f))); Assert.AreEqual(2, bag.Count(0), "the same kind goes into one slot"); Assert.AreEqual(0, bag.Selected);
            int stones = 0; string why; while ((why = bag.Take(Item.Stone(new Vector3(0.11f, 0.08f, 0.1f)))) == null) stones++; Assert.AreEqual("the bag is too heavy", why); Assert.LessOrEqual(bag.Mass, 20f); Assert.That(stones, Is.InRange(2, 5));
            var log = Log(); Assert.IsNull(bag.Take(log)); Assert.AreSame(log, bag.InHand, "a log goes in the arms"); Assert.AreEqual("your arms are full", bag.Take(Item.DryGrass(0.1f))); Assert.Less(bag.Pace, 0.9f);
            Assert.AreSame(log, bag.Release()); Assert.AreEqual(ItemKind.Tinder, bag.InHand.kind); bag.Release(); bag.Release(); Assert.AreEqual(-1, bag.Selected); Assert.IsNull(bag.InHand);
            Assert.AreEqual("too heavy: chop it", bag.Take(Log(4f, 0.12f))); var hot = Stick(); hot.state.heat = 300f; Assert.AreEqual("too hot to touch", bag.Take(hot));
        }

        [Test] public void Cut_SharesTheWood()
        {
            var log = Item.Wood(2f, 0.08f, 0.05f, 0.4f); log.state.charred = 0.3f; Assert.IsTrue(log.Cut(0.3f, out var a, out var b, out float sa, out float sb));
            Assert.AreEqual(2f, a.length + b.length, 1e-4f); Assert.AreEqual(log.Mass, a.Mass + b.Mass, 1e-3f); Assert.AreEqual(0.3f, sa + 0.5f * a.length, 1e-4f); Assert.AreEqual(0.3f, sb - 0.5f * b.length, 1e-4f); Assert.AreEqual(0.3f, a.state.charred); Assert.IsFalse(Log(0.3f).Cut(0f, out _, out _, out _, out _));
        }

        [Test] public void Lay_FollowsASlopeAndCrossesTwoLogs()
        {
            var place = new Placing { ground = (x, z) => 0.3f * x }; var near = new Things(); var log = Log(); var p = place.Find(log, Vector3.zero, 90f, 0f, near); Assert.IsTrue(p.ok);
            for (int e = 0; e < 2; e++) { Vector3 v = End(log, p, e); Assert.AreEqual(log.radius, (v.y - 0.3f * v.x) / Mathf.Sqrt(1.09f), 0.006f, "both ends lie on the slope"); }
            place.ground = (x, z) => 0f; Item l0 = Log(), l1 = Log(); foreach (var (l, x) in new[] { (l0, -0.3f), (l1, 0.3f) }) near.Add(l, new Vector3(x, 0.06f, 0f), ItemMath.Along(Vector3.forward, 0f, 0f));
            p = place.Find(log, new Vector3(0.02f, 0.05f, 0f), 85f, 0f, near); Assert.IsTrue(p.ok); Vector3 along = p.turn * Vector3.up; Assert.AreEqual(0f, along.z, 1e-3f, "square across them"); Assert.AreEqual(0f, along.y, 0.01f); Assert.AreEqual(0.18f, p.at.y, 0.006f);
            // off to one side it leans from one log to the ground, and does not hang in the air
            near.Clear(); near.Add(l0, new Vector3(-0.3f, 0.06f, 0f), ItemMath.Along(Vector3.forward, 0f, 0f)); p = place.Find(log, Vector3.zero, 90f, 0f, near); Assert.IsTrue(p.ok);
            Assert.AreEqual(0f, Mathf.Min(End(log, p, 0).y, End(log, p, 1).y) - 0.06f, 0.01f); var c = log.Part(0, p.at, p.turn); Assert.That(ItemMath.Gap(c, near.caps[0]), Is.InRange(-0.004f, 0.012f));
        }

        // A crooked piece turns its bend to the side and does not sink in.
        [Test] public void Lay_CrookedWood()
        {
            var it = Log(); it.chain = new[] { new ItemCapsule(new Vector3(0f, -0.54f, -0.05f), new Vector3(0f, 0f, 0.08f), 0.06f, 0.05f), new ItemCapsule(new Vector3(0f, 0f, 0.08f), new Vector3(0f, 0.54f, -0.05f), 0.05f, 0.04f) }; it.roll = ItemMeshes.RollOf(it.chain);
            var p = new Placing().Find(it, Vector3.zero, 30f, 0f, new Things()); Assert.IsTrue(p.ok); float low = 1f, high = -1f; for (int i = 0; i < 2; i++) { var c = it.Part(i, p.at, p.turn); foreach (float y in new[] { c.a.y - c.ra, c.b.y - c.rb }) { low = Mathf.Min(low, y); high = Mathf.Max(high, y); } }
            Assert.That(low, Is.InRange(-0.002f, 0.008f)); Assert.Less(high, 0.03f);
        }

        [Test] public void Tepee_SticksMeetAtTheTop()
        {
            var place = new Placing(); var near = new Things(); Vector3 top = Vector3.zero;
            for (int i = 0; i < 6; i++)
            {
                var s = Stick(0.9f, 0.014f); Vector3 foot = ItemMath.Ahead(60f * i) * 0.4f; var p = place.Find(s, foot, 60f * i + 180f, 60f, near); Assert.IsTrue(p.ok, i + ": " + p.why); Assert.IsTrue(p.stands && p.leans);
                if (i == 0) top = p.apex; else Assert.Less((p.apex - top).magnitude, 1e-4f, "one tepee"); float gap = ItemMath.Gap(s.Part(0, p.at, p.turn), new ItemCapsule(top, top, 0f, 0f)); Assert.Less(gap, 0.12f, "passes the top");
                near.Add(s, p.at, p.turn, p.leans, p.apex);
            }
            var heavy = Log(1.4f, 0.08f); Assert.IsFalse(place.Find(heavy, new Vector3(5f, 0f, 0f), 0f, 60f, near).ok, "a log does not stand alone");
        }

        [Test] public void Stones_LieBesideEachOtherAndNothingGoesInside()
        {
            var place = new Placing(); var near = new Things(); var a = Item.Stone(new Vector3(0.11f, 0.08f, 0.1f)); var p = place.Find(a, Vector3.zero, 0f, 0f, near); Assert.AreEqual(0.08f, p.at.y, 0.01f); near.Add(a, p.at, p.turn);
            var b = Item.Stone(new Vector3(0.11f, 0.08f, 0.1f)); var q = place.Find(b, new Vector3(0.08f, 0.03f, 0f), 0f, 0f, near); Assert.IsTrue(q.ok); Assert.That((q.at - p.at).magnitude, Is.InRange(0.17f, 0.26f)); Assert.Less(q.at.y, 0.1f);
            q = place.Find(b, new Vector3(0f, 0.16f, 0f), 0f, 0f, near); Assert.IsTrue(q.ok); Assert.Greater(q.at.y, 0.2f, "looked at from above: on top");
            var wall = new ItemCapsule(new Vector3(0f, 0.7f, -1f), new Vector3(0f, 0.7f, 1f), 0.4f, 0.4f); near.Clear(); near.Add(wall, 99, ItemKind.Log); Assert.IsFalse(place.Find(Log(1.2f, 0.2f), new Vector3(0f, 0f, 0f), 90f, 0f, near).ok, "no room under it");
        }

        [Test] public void Hull_IsClosedRoundAndCoarse()
        {
            var points = new System.Collections.Generic.List<Vector3>(); for (uint i = 0; i < 900; i++) { float y = 2f * ItemMath.Hash01(i, 1) - 1f, a = 6.2832f * ItemMath.Hash01(i, 2), r = Mathf.Sqrt(1f - y * y); points.Add(new Vector3(0.11f * r * Mathf.Cos(a), Mathf.Max(0.08f * y, -0.05f), 0.1f * r * Mathf.Sin(a))); }
            var c = new System.Collections.Generic.List<Vector3>(); var t = new System.Collections.Generic.List<int>(); Assert.IsTrue(ItemHull.Build(points, c, t)); Assert.LessOrEqual(c.Count, ItemHull.MostCorners); Assert.AreEqual(2 * c.Count - 4, t.Count / 3, "closed");
            float worst = 0f, corner = 0f; for (int k = 0; k < t.Count; k += 3) { Vector3 n = Vector3.Cross(c[t[k + 1]] - c[t[k]], c[t[k + 2]] - c[t[k]]).normalized; foreach (var p in points) worst = Mathf.Max(worst, Vector3.Dot(n, p - c[t[k]])); foreach (var p in c) corner = Mathf.Max(corner, Vector3.Dot(n, p - c[t[k]])); }
            Assert.Less(corner, 1e-4f, "round outwards"); Assert.Less(worst, 0.012f, "close to the stone");
        }

        [Test] public void Flint_NeedsDryFineStuffInStillAir()
        {
            float C(ItemKind k, float water, float wind, float rain, out LightFail w) => Flint.Chance(true, k, water, wind, rain, 1f, out w);
            Assert.AreEqual(0.4f, C(ItemKind.Tinder, 0.1f, 1f, 0f, out var why), 1e-4f); Assert.AreEqual(LightFail.BadLuck, why); Assert.Less(C(ItemKind.Twigs, 0.1f, 1f, 0f, out _), 0.15f);
            Assert.AreEqual(0f, C(ItemKind.Log, 0.1f, 0f, 0f, out why)); Assert.AreEqual(LightFail.TooThick, why); C(ItemKind.Tinder, 0.4f, 1f, 0f, out why); Assert.AreEqual(LightFail.TooWet, why);
            Assert.AreEqual(0f, C(ItemKind.Tinder, 0.1f, 9f, 0f, out why)); Assert.AreEqual(LightFail.TooWindy, why); C(ItemKind.Tinder, 0.1f, 1f, 0.5f, out why); Assert.AreEqual(LightFail.Raining, why);
        }

        // The stand-in fire, from the spark to the log.
        static FirePart Part(int id, float y, float r, float fine, float wood, float water = 0.12f) => new FirePart { id = id, a = new Vector3(-0.15f, y, 0f), b = new Vector3(0.15f, y, 0f), ra = r, rb = r, fineness = fine, wood = wood, water = water, heat = 15f };
        static PracticeFire Heap(float water = 0.12f) { var f = new PracticeFire(); f.Begin(Vector3.zero); f.Put(Part(1, 0.05f, 0.045f, 20f, 0.06f, water)); f.Put(Part(2, 0.10f, 0.045f, 8f, 0.25f, water)); f.Put(Part(3, 0.16f, 0.015f, 1f, 0.3f, water)); f.Put(Part(4, 0.18f, 0.015f, 1f, 0.3f, water)); f.Put(Part(5, 0.25f, 0.06f, 1f, 4f, water)); return f; }
        static bool Lit(PracticeFire f, int id, float seconds) { bool lit = false; for (float t = 0f; t < seconds; t += 0.1f) { f.Step(0.1f); f.Get(id, 0, out var p); lit |= p.stage == CampStage.Flaming; } return lit; }

        [Test] public void PracticeFire_GrassLightsTwigsLightSticksLightLogs()
        {
            var f = Heap(); Assert.Greater(f.Ignite(new Vector3(0f, 0.05f, 0f), Flint.Joules, Flint.Radius), 0.1f); Assert.IsTrue(Lit(f, 5, 400f), "the log burns");
            f = Heap(0.6f); f.Ignite(new Vector3(0f, 0.05f, 0f), Flint.Joules, Flint.Radius); Assert.IsFalse(Lit(f, 2, 120f), "wet"); f = new PracticeFire(); f.Put(Part(5, 0.06f, 0.06f, 1f, 4f)); f.Ignite(new Vector3(0f, 0.06f, 0f), Flint.Joules, Flint.Radius); Assert.IsFalse(Lit(f, 5, 120f), "a log alone");
        }

        [Test] public void PracticeFire_WindPutsItOutStonesSaveIt()
        {
            foreach (bool stones in new[] { false, true })
            {
                var f = Heap(); f.Ignite(new Vector3(0f, 0.05f, 0f), Flint.Joules, Flint.Radius); Assert.IsTrue(Lit(f, 3, 60f)); f.wind = new Vector3(12f, 0f, 0f);
                if (stones) for (int i = -2; i <= 2; i++) f.PutStone(10 + i, new Vector3(-0.4f, 0.1f, 0.17f * i), new Vector3(0.14f, 0.12f, 0.12f), Quaternion.identity);
                for (int i = 0; i < 400; i++) f.Step(0.1f); f.Get(3, 0, out var p); Assert.AreEqual(stones, p.stage == CampStage.Flaming, "stones: " + stones);
            }
        }

        [Test] public void PracticeFire_EmbersComeBackWhenBlownOn()
        {
            foreach (bool blow in new[] { false, true })
            {
                var f = new PracticeFire(); var p = Part(1, 0.02f, 0.015f, 1f, 0.2f, 0f); p.charred = 0.5f; p.heat = 200f; f.Put(p); bool lit = false;
                for (int i = 0; i < 80; i++) { if (blow) f.Blow(new Vector3(0f, 0.02f, -0.7f), Vector3.forward, 1f, 0.1f); f.Step(0.1f); f.Get(1, 0, out p); lit |= p.stage == CampStage.Flaming; } Assert.AreEqual(blow, lit);
            }
        }

        // Bark on wood that came off a tree: goes once round without a jump, runs on along the bends, and stays off the torn wood.
        [Test] public void BarkRunsRoundAndAlongABentStick()
        {
            var chain = new List<ItemCapsule> { new ItemCapsule(new Vector3(0f, -0.5f, 0f), new Vector3(0.05f, 0f, 0f), 0.05f, 0.04f), new ItemCapsule(new Vector3(0.05f, 0f, 0f), new Vector3(0f, 0.5f, 0.04f), 0.04f, 0.03f) };
            var v = new List<Vector3>(); var n = new List<Vector3>(); var c = new List<Color>(); var t = new List<int>(); var u = new List<Vector4>(); const int sides = 9;
            foreach (var k in chain) for (int e = 0; e < 2; e++) for (int j = 0; j <= sides; j++) { Vector3 y = (k.b - k.a).normalized, x = Vector3.Cross(y, Vector3.forward).normalized, z = Vector3.Cross(x, y); float a = j * 6.28319f / sides; Vector3 d = x * Mathf.Cos(a) + z * Mathf.Sin(a); v.Add((e == 0 ? k.a : k.b) + d * (e == 0 ? k.ra : k.rb)); n.Add(d); c.Add(Color.white); }
            for (int r = 0; r < 2; r++) for (int j = 0; j < sides; j++) { int p = 2 * r * (sides + 1) + j, q = p + sides + 1; t.AddRange(new[] { p, q, p + 1, p + 1, q, q + 1 }); }
            int inside = v.Count; v.Add(new Vector3(0.01f, -0.5f, 0f)); n.Add(Vector3.down); c.Add(Color.white);
            BarkMap.Lay(v, n, c, t, u, chain); Assert.AreEqual(v.Count, u.Count); Assert.AreEqual(v.Count, n.Count); Assert.AreEqual(v.Count, c.Count); Assert.AreEqual(0f, u[inside].z);
            float girth = 6.28319f * 0.05f, most = 0f; for (int i = 0; i < t.Count; i++) { Vector4 q = u[t[i]], w = u[t[i - i % 3 + (i + 1) % 3]]; Assert.AreEqual(1f, q.z); Assert.Less(Mathf.Abs(q.x - w.x), girth * 1.6f / sides); most = Mathf.Max(most, q.y); }
            Assert.AreEqual(1.0f, most, 0.03f);
        }

        // Green wood is not wet outside; rain on it shows, and goes again.
        [Test] public void OnlyRainMakesWoodLookWet()
        {
            var it = Item.Wood(0.8f, 0.02f, 0.015f, 0.8f); Assert.AreEqual(0f, it.Wet); it.state.water = 0.3f; Assert.AreEqual(0f, it.Wet); it.state.water = 0.6f; Assert.Greater(it.Wet, 0.5f); it.state.water = 0.3f; Assert.AreEqual(0f, it.Wet);
        }
    }
}
