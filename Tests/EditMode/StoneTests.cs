using System.Collections.Generic;
using System.Runtime.CompilerServices;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Breaking a small stone by its rules (Scripts/Stone). No Unity objects.
    public class StoneTests
    {
        static RockKind Kind(RockBreaks b) { var k = (RockKind)RuntimeHelpers.GetUninitializedObject(typeof(RockKind)); k.displayName = "Flint"; k.breaks = b; k.hammer = k.sharp = k.lasts = k.tough = 1f; k.density = 2600f; k.rings = 0.0002f; return k; }
        // A slab 10 x 3 x 7 cm, its long sides leaning 25 degrees inwards towards the bottom.
        static StonePiece Slab(RockBreaks b, float y = 0.015f)
        {
            const float x = 0.05f, z = 0.035f, s = 0.014f; var v = new[] { new Vector3(-x + s, -y, -z + s), new Vector3(x - s, -y, -z + s), new Vector3(x - s, -y, z - s), new Vector3(-x + s, -y, z - s), new Vector3(-x, y, -z), new Vector3(x, y, -z), new Vector3(x, y, z), new Vector3(-x, y, z) };
            int[] t = { 0, 1, 2, 0, 2, 3, 4, 7, 6, 4, 6, 5, 0, 4, 5, 0, 5, 1, 1, 5, 6, 1, 6, 2, 2, 6, 7, 2, 7, 3, 3, 7, 4, 3, 4, 0 }; return new StonePiece { kind = Kind(b), field = Knap.Grid(v, 8, t, t.Length) };
        }
        static StonePlan At(StonePiece p, float inset, float force, float x = 0f) { Assert.IsTrue(StoneFast.Ray(p.field, new Vector3(x, 0.1f, 0.035f - inset), Vector3.down, 0.2f, out var hit)); return Knap.Plan(p.field, hit, p.kind, force, p.worn, 3); }
        static int Open(StoneSkin k)
        {
            var id = new Dictionary<Vector3, int>(); var at = new int[k.v.Length]; for (int i = 0; i < at.Length; i++) { if (!id.TryGetValue(k.v[i], out int n)) id[k.v[i]] = n = id.Count; at[i] = n; } var e = new Dictionary<(int, int), int>();
            for (int i = 0; i < k.t.Length; i += 3) for (int j = 0; j < 3; j++) { int a = at[k.t[i + j]], b = at[k.t[i + (j + 1) % 3]]; e.TryGetValue((a, b), out int n); e[(a, b)] = n + 1; } int open = 0; foreach (var x in e) { e.TryGetValue((x.Key.Item2, x.Key.Item1), out int n); if (n != x.Value) open++; } return open;
        }

        [Test] public void Blow_TakesOffASharpFlake_AndNothingIsLost()
        {
            var p = Slab(RockBreaks.Flakes); float before = Knap.Skin(p, false).shape.mass; var plan = At(p, 0.007f, 3f); Assert.AreEqual(StoneTold.Flake, plan.told); var f = Knap.Strike(p, plan, out _); Assert.IsNotNull(f); var a = Knap.Skin(p, false); var b = Knap.Skin(f, true);
            Assert.AreEqual(before, a.shape.mass + b.shape.mass, 0.06f * b.shape.mass + 0.0005f, "stone + flake"); Assert.AreEqual(0, Open(a)); Assert.AreEqual(0, Open(b)); Assert.Greater(b.shape.edge, 0.02f); Assert.Less(b.shape.angle, 60f); Assert.Greater(b.shape.sharp, 0.3f); Assert.LessOrEqual(b.shape.thick, b.shape.width); Assert.LessOrEqual(b.shape.width, b.shape.length);
            Assert.Greater(b.hullTris.Count, 11); Assert.Less(b.hullTris.Count / 3, 255);
        }
        [Test] public void PlaceDecidesTheSize_ForceOnlyHasToBeEnough()
        {
            var p = Slab(RockBreaks.Flakes); var near = At(p, 0.004f, 3f); var strong = At(p, 0.004f, 4.5f); var far = At(p, 0.009f, 3f); Assert.AreEqual(near.length, strong.length); Assert.Greater(far.length, 1.5f * near.length); Assert.AreEqual(StoneTold.TooDeep, At(p, 0.012f, 0.3f).told); Assert.AreEqual(StoneTold.Crumbles, At(Slab(RockBreaks.Crumbles), 0.007f, 3f).told);
        }
        // Along the leaning side the top opens at 65 degrees over 10 cm; after a row of flakes there is an edge to measure, and stone wears it.
        [Test] public void EdgesAreMeasured_AndWear()
        {
            var p = Slab(RockBreaks.Flakes); StonePiece best = null; for (int i = -2; i <= 2; i++) { var plan = At(p, 0.006f, 3f, 0.018f * i); if (plan.told != StoneTold.Flake) continue; var f = Knap.Strike(p, plan, out _); if (f == null) continue; f.shape = Knap.Skin(f, true).shape; if (best == null || f.shape.edge > best.shape.edge) best = f; }
            Assert.IsNotNull(best); float was = best.Sharpness; Knap.Wear(best, 5f, 0.05f); Assert.Greater(best.Sharpness, 0.9f * was, "wood"); Knap.Wear(best, 10f, 1f); Assert.Less(best.Sharpness, 0.6f * was, "stone"); Assert.AreEqual(best.Sharpness, Knap.Skin(best, true).shape.sharp, 0.1f, "measured again");
        }
        // It once got heavier when it was first worked; and a swung stone finds an edge near where it lands, or says why not and leaves a bruise.
        [Test] public void NeverGetsHeavier_AndASwungStoneIsHelped()
        {
            var p = Slab(RockBreaks.Flakes); p.mass = 0.4f; Knap.Weighed(p); float was = Knap.Skin(p, true).shape.mass; Assert.AreEqual(0.4f, was, 0.0005f); var from = new Vector3(0f, 0.05f, 0.012f); Assert.AreNotEqual(StoneTold.Flake, Knap.Plan(p.field, new Vector3(0f, 0.015f, 0.012f), p.kind, 2f, 0f, 1).told);
            var plan = Knap.Near(p.field, from, Vector3.down, p.kind, 2f, 0f, 1, out var told); Assert.AreEqual(StoneTold.Flake, told); var f = Knap.Strike(p, plan, out _); Assert.LessOrEqual(Knap.Skin(p, true).shape.mass + Knap.Skin(f, true).shape.mass, 1.001f * was);
            p = Slab(RockBreaks.Flakes); plan = Knap.Near(p.field, new Vector3(0f, 0.05f, 0f), Vector3.down, p.kind, 0.1f, 0f, 1, out told); Assert.AreEqual(StoneTold.TooDeep, told); Assert.AreEqual(1, plan.crack.pit); Assert.IsNull(Knap.Strike(p, plan, out float gone)); Assert.Greater(gone, 0f);
        }

        // An end knocked off leaves a flat top, a blow on that top a long flake, and light blows only nibble at the flake.
        [Test] public void EndOff_LongFlake_Trim()
        {
            var p = Slab(RockBreaks.Flakes); Assert.IsTrue(StoneFast.Ray(p.field, new Vector3(0.028f, 0.1f, 0f), Vector3.down, 0.2f, out var hit)); var plan = Knap.Plan(p.field, hit, p.kind, 4.5f, 0f, 1, Vector3.down); Assert.AreEqual(StoneBlow.End, plan.blow); Assert.AreEqual(StoneTold.Flake, plan.told); Assert.Greater(Knap.Skin(Knap.Strike(p, plan, out _), true).shape.mass, 0.03f);
            Assert.IsTrue(StoneFast.Ray(p.field, new Vector3(0.1f, 0.009f, 0.026f), Vector3.left, 0.2f, out hit)); plan = Knap.Plan(p.field, hit, p.kind, 3f, 0f, 1, Vector3.left); Assert.AreEqual(StoneTold.Flake, plan.told); Assert.AreEqual(StoneBlow.Long, plan.blow); var f = Knap.Strike(p, plan, out _); var k = Knap.Skin(f, true); Assert.Greater(k.shape.length, 0.04f);
            p = Slab(RockBreaks.Flakes, 0.004f); float was = Knap.Skin(p, true).shape.mass; for (int i = -3; i <= 3; i++) { plan = At(p, 0.008f, 3f, 0.012f * i); Assert.AreEqual(StoneBlow.Trim, plan.blow); Assert.IsNull(Knap.Strike(p, plan, out _)); float now = Knap.Skin(p, true).shape.mass; Assert.Less(now, was); Assert.Less(was - now, 0.05f * was); was = now; }
        }

        [Test] public void AKnifeHasItsOwnSlot()
        {
            var bag = new Bag(); Item S(string n) { var i = Item.Stone(Vector3.one * 0.03f); i.name = n; return i; } bag.Take(S("granite")); bag.Take(S("flint knife")); bag.Take(S("granite")); Assert.AreEqual(2, bag.Count(0)); Assert.AreEqual(1, bag.Count(1)); bag.Select(1); bag.Release(); Assert.IsNull(bag.InHand, "not the granite instead");
        }
    }
}
