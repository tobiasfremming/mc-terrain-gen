using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class ClothTests
    {
        // A cloth of 1.6 x 2 m over two bars, tied to them, with a flap in front
        static ClothSpec Small(uint seed = 3) => new ClothSpec
        {
            outline = new[] { new Vector2(-0.8f, -0.1f), new Vector2(0.8f, -0.1f), new Vector2(0.8f, 1.9f), new Vector2(-0.8f, 1.9f) }, pins = new[] { (new Vector2(-0.7f, 0f), new Vector3(-0.68f, 2.05f, 0f)), (new Vector2(0.7f, 0f), new Vector3(0.68f, 2.05f, 0f)), (new Vector2(-0.7f, 1.6f), new Vector3(-0.68f, 2.05f, 1.45f)), (new Vector2(0.7f, 1.6f), new Vector3(0.68f, 2.05f, 1.45f)) },
            start = q => new Vector3(q.x * 0.97f, 2.2f, q.y * 0.906f), seed = seed, fine = 0.16f, coarse = 0.34f, poles = new[] { new ClothPole { a = new Vector3(-1f, 2f, 0f), b = new Vector3(1f, 2f, 0f), ra = 0.035f, rb = 0.035f }, new ClothPole { a = new Vector3(-1f, 2f, 1.45f), b = new Vector3(1f, 2f, 1.45f), ra = 0.035f, rb = 0.035f } }
        };
        // How deep the cloth is in its poles, m; and how much its threads are drawn out along weft and warp, share
        static float Deep(ClothBody b)
        {
            float worst = -1f; foreach (var l in b.sheet.links) foreach (var p in b.spec.poles) for (int i = 0; i <= 8; i++) { var q = Vector3.Lerp(b.x[l.a], b.x[l.b], i / 8f); var d = p.b - p.a; float t = Mathf.Clamp01(Vector3.Dot(q - p.a, d) / d.sqrMagnitude); worst = Mathf.Max(worst, Mathf.Lerp(p.ra, p.rb, t) - (q - p.a - t * d).magnitude); } return worst;
        }
        static float Drawn(ClothBody b) { float worst = 0f; foreach (var l in b.sheet.links) if (l.give < 1e-5f && l.rest > 0.5f * b.sheet.spacing) worst = Mathf.Max(worst, (b.x[l.a] - b.x[l.b]).magnitude / l.rest - 1f); return worst; }

        [Test]
        public void AnyOutline_IsCoveredByItsTriangles()
        {
            // an L with a round bite
            var o = new List<Vector2> { new Vector2(0f, 0f), new Vector2(3f, 0f), new Vector2(3f, 1f) }; for (int i = 0; i <= 6; i++) { float a = i * 0.2618f; o.Add(new Vector2(2f - Mathf.Sin(a), 2f - Mathf.Cos(a))); } o.Add(new Vector2(1f, 3f)); o.Add(new Vector2(0f, 3f)); var outline = o.ToArray(); float want = 0f; for (int i = 0, j = outline.Length - 1; i < outline.Length; j = i++) want += 0.5f * (outline[j].x * outline[i].y - outline[i].x * outline[j].y);
            foreach (float spacing in new[] { 0.14f, 0.3f }) { var s = ClothSheet.Cut(outline, spacing, new[] { new Vector2(0.5f, 0.5f) }, 4u); float sum = 0f; foreach (float a in s.area) { Assert.Greater(a, 0f, "a point in no triangle"); sum += a; } Assert.AreEqual(want, sum, 0.06f * want); Assert.AreEqual(new Vector2(0.5f, 0.5f), s.points[s.must[0]]); }
        }

        [Test]
        public void ItComesToRest_AndSags()
        {
            var d = new DrapedCloth(Small()); d.SettleAll(); float low = 9f; foreach (var p in d.rest) low = Mathf.Min(low, p.y); Assert.Less(low, 2f, "it hangs between the bars or over them"); Assert.Greater(low, 1.4f); var still = new ClothAir(Vector3.zero); for (int i = 0; i < 90; i++) d.Step(ClothLevel.Fine, 1f / 60f, still);
            float moved = 0f; for (int i = 0; i < d.rest.Length; i++) moved = Mathf.Max(moved, (d.shown[i].p - d.rest[i]).magnitude); Assert.Less(moved, 0.02f, "it goes on moving"); Assert.Less(Drawn(d.fine), 0.05f);
        }

        [Test]
        public void StormAndLongFrames_DoNotTearIt_NorPullItThroughThePoles()
        {
            foreach (var level in new[] { ClothLevel.Fine, ClothLevel.Coarse })
            {
                var d = new DrapedCloth(Small()); d.SettleAll(); var b = level == ClothLevel.Fine ? d.fine : d.coarse; float deep = -1f, drawn = 0f; var times = new[] { 1f / 144f, 1f / 60f, 0.25f, 0f, 1f / 30f, 2f, 1f / 60f }; for (int i = 0; i < 160; i++) { float a = i * 0.13f, u = i % 40 < 20 ? 28f : 8f; d.Step(level, times[i % times.Length], new ClothAir(new Vector3(u * Mathf.Cos(a), 0f, u * Mathf.Sin(a)))); deep = Mathf.Max(deep, Deep(b)); drawn = Mathf.Max(drawn, Drawn(b)); }
                foreach (var c in d.shown) { Assert.IsFalse(float.IsNaN(c.p.x + c.p.y + c.p.z)); Assert.Less((c.p - new Vector3(0f, 2f, 0.7f)).magnitude, 2.2f); } Assert.Less(deep, 0.004f, "in a pole at " + level); Assert.Less(drawn, 0.25f, "drawn out at " + level);
            }
        }

        [Test]
        public void SameSeed_SameCloth()
        {
            Vector3 Run(uint seed) { var d = new DrapedCloth(Small(seed)); d.SettleAll(); for (int i = 0; i < 30; i++) d.Step(i < 20 ? ClothLevel.Fine : ClothLevel.Coarse, 0.013f + 0.001f * (i % 5), new ClothAir(new Vector3(6f, 0f, 3f))); var o = Vector3.zero; foreach (var c in d.shown) o += c.p; return o; } var a = Run(5); Assert.AreEqual(a, Run(5)); Assert.AreNotEqual(a, Run(6));
        }

        [Test]
        public void AnotherLevel_DoesNotJump()
        {
            var d = new DrapedCloth(Small()); d.SettleAll(); var air = new ClothAir(new Vector3(5f, 0f, 5f)); var last = new Vector3[d.shown.Length]; float most = 0f, usual = 0f; ClothLevel was = ClothLevel.Fine; string told = ""; foreach (var level in new[] { ClothLevel.Fine, ClothLevel.Coarse, ClothLevel.Still, ClothLevel.Coarse, ClothLevel.Fine, ClothLevel.Still, ClothLevel.Fine }) for (int i = 0; i < 80; i++) { for (int k = 0; k < last.Length; k++) last[k] = d.shown[k].p; d.Step(level, 1f / 60f, air); float moved = 0f; for (int k = 0; k < last.Length; k++) moved = Mathf.Max(moved, (d.shown[k].p - last[k]).magnitude); if (i == 0 && level != was) { most = Mathf.Max(most, moved); told += $" {was}-{level} {moved:0.000}"; } else usual = Mathf.Max(usual, moved); if (i == 79) was = level; }
            Assert.Less(most, Mathf.Max(0.04f, 1.2f * usual), $"at a change:{told}; {usual:0.000} m a frame else");
        }

        [Test]
        public void OnlyTheNearestAreSimulated()
        {
            var a = new List<(float, ClothLevel)>(); for (int i = 0; i < 40; i++) a.Add((3f + 2f * i, ClothLevel.Still)); a.Add((ClothWorld.Coarse + 60f, ClothLevel.Fine)); var o = new List<ClothLevel>(); ClothWorld.Levels(a, 3, 8, o); for (int i = 0; i < o.Count; i++) Assert.AreEqual(i < 3 ? ClothLevel.Fine : i < 11 ? ClothLevel.Coarse : ClothLevel.Still, o[i]);
            // at the border it stays what it is
            a.Clear(); a.Add((ClothWorld.Fine + 1f, ClothLevel.Fine)); a.Add((ClothWorld.Fine + 1f, ClothLevel.Coarse)); ClothWorld.Levels(a, 3, 8, o); Assert.AreEqual(ClothLevel.Fine, o[0]); Assert.AreEqual(ClothLevel.Coarse, o[1]);
        }
    }

    public class AwningTests
    {
        static float Flat(float x, float z) => 0.06f * x - 0.03f * z;

        [Test]
        public void Shades_StayOffLanesDoorsAndTheFire()
        {
            int all = 0, hamlets = 0, atSquare = 0; var kinds = new HashSet<Awning.Kind>(); for (uint seed = 1; seed <= 24; seed++)
            {
                var plan = StoneVillage.Scattered(seed * 71u, 5 + (int)(seed % 8)); var sites = AwningPlan.Of(plan, seed, false, Flat); hamlets++; all += sites.Count; Assert.LessOrEqual(sites.Count, plan.houses.Count + 6); foreach (var s in sites)
                {
                    kinds.Add(s.kind); if ((s.at - plan.hearth).magnitude < 6f) atSquare++; float t = s.turn * Mathf.Deg2Rad; for (int j = 0; j <= 10; j++) for (int i = 0; i <= 10; i++)
                    {
                        float x = s.half.x * (0.2f * i - 1f), z = s.half.y * (0.2f * j - 1f); var p = s.at + new Vector2(x * Mathf.Cos(t) + z * Mathf.Sin(t), -x * Mathf.Sin(t) + z * Mathf.Cos(t)); Assert.LessOrEqual(AwningPlan.Away(s, p), 0.001f); Assert.Greater((p - plan.hearth).magnitude, 1.5f, "over the fire"); foreach (var l in plan.lanes) Assert.Greater(VillageLanes.Away(l, p) - 0.5f * l.wide, 0.05f, "in a lane");
                        for (int h = 0; h < plan.houses.Count; h++) { var q = plan.houses[h]; Assert.Greater(AwningPlan.ToDoor(q, p), 0f, "before a door"); if (h != s.house) Assert.Greater((p - q.at).magnitude, q.hut.room + q.hut.wall, "in a hut"); }
                    }
                }
                var again = AwningPlan.Of(plan, seed, false, Flat); Assert.AreEqual(sites.Count, again.Count); for (int i = 0; i < sites.Count; i++) { Assert.AreEqual(sites[i].at, again[i].at); Assert.AreEqual(sites[i].seed, again[i].seed); }
            }
            Assert.Greater(all, 2 * hamlets, "some huts have one"); Assert.Greater(atSquare, hamlets / 2, "the square has one"); Assert.AreEqual(5, kinds.Count);
        }

        [Test]
        public void ALeanTo_HangsBeforeItsWall()
        {
            for (uint seed = 1; seed <= 3; seed++)
            {
                var h = StoneHut.Usual; h.window = 0f; var house = new StoneVillage.House { hut = h, turn = 100f, at = new Vector2(0f, -3.4f) }; var a = Awning.Build(new Awning.Site { kind = Awning.Kind.LeanTo, half = new Vector2(1.55f, 1.35f), seed = seed * 23u, house = 0 }, (x, z) => 0f, house, 0f); a.cloth.fine = 0.2f; var d = new DrapedCloth(a.cloth); d.SettleAll(); foreach (var p in d.rest) Assert.Less(h.Inside(WorldVillages.Standing.Into(house, 0f, p)), 0.03f, "in the wall");
            }
        }

        [Test]
        public void EveryKind_IsWhole_AndStandsOnItsGround()
        {
            foreach (Awning.Kind kind in System.Enum.GetValues(typeof(Awning.Kind))) for (uint seed = 1; seed <= 6; seed++)
            {
                StoneVillage.House house = default; var s = new Awning.Site { kind = kind, half = new Vector2(1.7f, 1.4f), turn = 40f * seed, seed = seed, house = -1 }; if (kind == Awning.Kind.LeanTo) { house = new StoneVillage.House { hut = StoneHut.Usual, turn = s.turn + 120f }; float t = s.turn * Mathf.Deg2Rad; house.at = -new Vector2(Mathf.Sin(t), Mathf.Cos(t)) * (house.hut.room + house.hut.wall - 0.25f + s.half.y - 0.3f); s.house = 0; }
                var a = Awning.Build(s, Flat, house, 0f); int feet = 0; foreach (var l in a.wood.limbs) foreach (var p in l.p) { Assert.IsFalse(float.IsNaN(p.x + p.y + p.z)); Assert.Less(AwningPlan.Away(s, new Vector2(p.x, p.z)), 0.45f, kind + ": wood outside its place"); if (l.r[0] > 0.02f && Mathf.Abs(p.y - Flat(p.x, p.z) + 0.3f) < 0.02f) feet++; } Assert.GreaterOrEqual(feet, kind == Awning.Kind.LeanTo ? 2 : kind == Awning.Kind.Sail ? 3 : 4, kind + ": poles in the ground");
                foreach (var (on, at) in a.cloth.pins) { Assert.IsFalse(float.IsNaN(at.x + at.y + at.z)); Assert.Greater(at.y - Flat(at.x, at.z), kind == Awning.Kind.Ridge ? 0.8f : 1.7f, "room to stand under it"); Assert.IsTrue(ClothSheet.Inside(a.cloth.outline, on) || ClothSheet.Edge(a.cloth.outline, on) < 0.02f, "pinned beside the cloth"); } for (int i = 0; i < a.cloth.pins.Length; i++) for (int j = 0; j < i; j++) Assert.LessOrEqual((a.cloth.pins[i].at - a.cloth.pins[j].at).magnitude, 1.03f * (a.cloth.pins[i].on - a.cloth.pins[j].on).magnitude + 0.03f, kind + ": pinned further apart than the cloth is wide");
            }
        }
    }
}
