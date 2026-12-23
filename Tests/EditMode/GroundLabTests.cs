using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Where the Ground Lab puts you (Scripts/Ground/GroundSpot.cs), on the lands themselves
    public class GroundLabTests
    {
        static LandType[] Lands() => GroundAssetBuilder.Lands.Select(l => GroundAssetBuilder.LoadLand(l.name)).ToArray();
        static IEnumerable<(LandType l, GroundType g)> Pairs() { foreach (var l in Lands()) foreach (var g in new[] { l.steep, l.middle, l.flat }.Distinct()) yield return (l, g); }
        static bool Quick(LandType l) => l.displayName != "Pebble canyon";      // reads a texture the engine has to load; the Editor run covers it
#if GROUND_OFFLINE
        const bool kAll = false;
#else
        const bool kAll = true;
#endif

        [Test] public void TheSpotIsOnItsGround()
        {
            int seen = 0; foreach (var (l, g) in Pairs()) if (kAll || Quick(l))
            {
                seen++; var f = l.world.defaultDensity; var s = GroundSpot.Find(f, l, g, 1); string at = $"{l.displayName}, {g.displayName}: share {s.share:0.00} at {s.at}, stand {s.stand}"; System.Console.WriteLine(at);
                Assert.IsTrue(s.found, at); Assert.Greater(s.share, 0.05f, at);     // little of it is possible, the panel says how much
                Assert.AreEqual(s.share, GroundSpot.Share(f, l, g, s.at), 1e-4f, at); Assert.Greater(f.Sample(s.at + Vector3.down * 0.5f), 0f, at + ": under it is ground"); Assert.Less(f.Sample(s.at + Vector3.up * 0.5f), 0f, at + ": over it is air");
            }
            Assert.AreEqual(kAll ? 14 : 13, seen, "every ground of every land");
        }

        [Test] public void YouStandWhereAFootHolds_FacingTheGround()
        {
            foreach (var (l, g) in Pairs()) if (kAll || Quick(l))
            {
                var f = l.world.defaultDensity; var s = GroundSpot.Find(f, l, g, 1); string at = l.displayName + ", " + g.displayName; Assert.IsTrue(GroundSpot.Surface(f, s.stand.x, s.stand.z, out var p, out var n), at); Assert.AreEqual(p.y, s.stand.y, 0.05f, at);
                Assert.Greater(n.y, Mathf.Cos(45f * Mathf.Deg2Rad), at + ": too steep to stand on"); Vector3 d = s.at - s.stand; d.y = 0f; Assert.Less(d.magnitude, 60f, at + ": too far to see it"); Assert.IsTrue(d.magnitude < 0.1f || d.magnitude > 9f, at + ": nose against it"); if (d.magnitude > 2f) Assert.Greater(Vector3.Dot(new Vector3(Mathf.Sin(s.yaw * Mathf.Deg2Rad), 0f, Mathf.Cos(s.yaw * Mathf.Deg2Rad)), d.normalized), 0.99f, at + ": looks away");
            }
        }

        [Test] public void SameSeedSameSpot() { var l = Lands()[1]; var a = GroundSpot.Find(l.world.defaultDensity, l, l.steep, 5); var b = GroundSpot.Find(l.world.defaultDensity, l, l.steep, 5); Assert.AreEqual(a.at, b.at); Assert.AreNotEqual(a.at, GroundSpot.Find(l.world.defaultDensity, l, l.steep, 6).at); }

        [Test] public void LandsAreFoundFromTheGround() { string[] Of(string g) => GroundSpot.LandsOf(GroundAssetBuilder.LoadGround(g), Lands()).Select(l => l.name).ToArray(); CollectionAssert.AreEqual(new[] { "Dunes", "Canyon", "DesertMountains" }, Of("Sand")); CollectionAssert.AreEqual(new[] { "Dolomites", "Mountains" }, Of("Scree")); Assert.AreEqual(0, Of("Soil").Length); }

        [Test] public void AGroundThatIsNotThereIsNotFound() { var l = Lands()[0]; Assert.IsFalse(GroundSpot.Find(l.world.defaultDensity, l, GroundAssetBuilder.LoadGround("Ice"), 1).found); Assert.IsFalse(GroundSpot.Find(null, l, l.flat, 1).found); }

        [Test] public void AGroundOpensWhereThereIsMostOfIt()
        {
            var lands = Lands().Where(l => kAll || Quick(l)).ToArray(); LandType Best(string g, out GroundSpot.Spot s) => GroundSpot.Best(GroundAssetBuilder.LoadGround(g), lands, 1, out s);
            foreach (var g in GroundAssetBuilder.Grounds) { var l = Best(g.name, out var s); if (g.name == "Soil" || !kAll && g.name == "PebbleRock") { Assert.IsNull(l, g.name); continue; } Assert.IsNotNull(l, g.name); Assert.GreaterOrEqual(s.share, 0.6f, g.name + " on " + l.name); }
            Assert.AreEqual("Mountains", Best("Scree", out _).name, "the Dolomites have next to none"); Assert.AreEqual("Dolomites", Best("Turf", out _).name);
        }

        class Sample : ScriptableObject { [UnityEngine.Range(2f, 5f)] public float ranged = 3f; public float free = 10f, wideScale = 800f, megaWavelength = 10f, canyonSpacing = 10f, none = 0f, below = -4f; public int count = 6; public bool on = true; public Inner inner; [System.Serializable] public struct Inner { [UnityEngine.Range(0f, 1f)] public float deep; } }

        [Test] public void KeySettingsBecomeSliders()
        {
            var o = ScriptableObject.CreateInstance<Sample>(); void Is(string f, LandSlider.Kind k, float lo, float hi) { Assert.IsTrue(LandSlider.For(o, f, out var s), f); Assert.AreEqual(k, s.kind, f); Assert.AreEqual(lo, s.min, 1e-5f, f); Assert.AreEqual(hi, s.max, 1e-5f, f); }
            Is("ranged", LandSlider.Kind.Number, 2f, 5f); Is("free", LandSlider.Kind.Number, 0f, 40f); Is("wideScale", LandSlider.Kind.Number, 80f, 3200f); Is("megaWavelength", LandSlider.Kind.Number, 1f, 40f); Is("canyonSpacing", LandSlider.Kind.Number, 1f, 40f); Is("none", LandSlider.Kind.Number, 0f, 1f); Is("below", LandSlider.Kind.Number, -16f, 0f); Is("count", LandSlider.Kind.Whole, 0f, 24f); Is("on", LandSlider.Kind.Switch, 0f, 1f); Is("inner.deep", LandSlider.Kind.Number, 0f, 1f);
            Assert.IsFalse(LandSlider.For(o, "nothing", out _)); foreach (var l in Lands()) foreach (var k in l.keySettings) Assert.IsTrue(LandSlider.For(l.Generator, k, out _), l.name + "." + k);
        }

        [Test] public void ASliderGivesTheFieldsOwnType() { var o = ScriptableObject.CreateInstance<Sample>(); foreach (var f in new[] { "free", "count", "on" }) { Assert.IsTrue(LandSlider.For(o, f, out var s)); GroundEditing.Put(o, f, s.Value(1f)); } Assert.AreEqual(1f, o.free); Assert.AreEqual(1, o.count); Assert.IsTrue(o.on); }

        [Test] public void TheMapShowsTheShares()
        {
            var l = Lands().First(x => x.name == "Mountains"); Color up = LandMap.Colour(l, 0.94f, -1000f, LandMap.Kind.Ground), wall = LandMap.Colour(l, 0.1f, -1000f, LandMap.Kind.Ground); Assert.AreEqual(l.middle.mapColour.r, up.r, 1e-3f); Assert.AreEqual(l.steep.mapColour.r, wall.r, 1e-3f);
            Color soft = LandMap.Colour(Lands()[0], 1f, 0f, LandMap.Kind.Hardness), hard = LandMap.Colour(l, 0.1f, 0f, LandMap.Kind.Hardness); Assert.Greater(soft.b, soft.r, "soft is blue"); Assert.Greater(hard.r, hard.b, "hard is red");
        }

        [Test] public void EveryGroundHasAColourOfItsOwn() { var g = GroundAssetBuilder.Grounds.Select(x => GroundAssetBuilder.LoadGround(x.name)).ToArray(); for (int i = 0; i < g.Length; i++) for (int j = 0; j < i; j++) { Vector4 d = (Vector4)g[i].mapColour - (Vector4)g[j].mapColour; Assert.Greater(d.magnitude, 0.25f, g[i].name + " and " + g[j].name); } }

        [Test] public void SettingsAreCalledInWords() { Assert.AreEqual("erosion: gully weight", LandSlider.Words("erosion.gullyWeight")); Assert.AreEqual("path amp a", LandSlider.Words("pathAmpA")); }

        [Test] public void TheTilesOfTheMapMeetItsGround()       // the texture the shader reads: across upness -1..1, up the land's heights
        {
            var l = Lands().First(x => x.name == "Dolomites"); LandMap.Heights(l, out float lo, out float hi); Assert.Less(lo, hi); var px = LandMap.Pixels(l, LandMap.Kind.Ground, lo, hi); Assert.AreEqual(LandMap.W * LandMap.H, px.Length);
            foreach (var (i, j) in new[] { (0, 0), (LandMap.W - 1, 3), (LandMap.W * 9 / 10, LandMap.H - 1) }) { var want = LandMap.Colour(l, -1f + 2f * (i + 0.5f) / LandMap.W, lo + (hi - lo) * (j + 0.5f) / LandMap.H, LandMap.Kind.Ground); Assert.AreEqual(want.r, px[j * LandMap.W + i].r, 1e-4f); Assert.AreEqual(want.g, px[j * LandMap.W + i].g, 1e-4f); }
        }

        [Test] public void WithoutPlantsNoneOfTheWorldsStand()
        {
            var w = ScriptableObject.CreateInstance<PlantWorld>(); var own = w.species = new[] { new PlantSpecies() }; Assert.AreEqual(0, GroundLab.WorldPlants(own, false).Length); Assert.AreSame(own, GroundLab.WorldPlants(own, true)); Assert.AreEqual(0, GroundLab.WorldPlants(null, true).Length); Assert.AreEqual(1, w.species.Length, "the file's own list stays");
        }

        [Test] public void NextStepsOverALandThatIsNotWhole()
        {
            var l = Lands(); var bad = ScriptableObject.CreateInstance<LandType>(); var all = new[] { l[0], bad, null, l[1] }; Assert.AreSame(l[1], GroundLab.Next(all, l[0], 1)); Assert.AreSame(l[0], GroundLab.Next(all, l[1], -1)); Assert.AreSame(l[0], GroundLab.Next(all, l[1], 1)); Assert.IsNull(GroundLab.Next(new[] { bad }, bad, 1));
        }

        [Test] public void BackGoesTheWayYouCame()
        {
            var l = Lands(); GroundLab.View V(int i, bool above, int seed) => new GroundLab.View { ground = l[i].flat, land = l[i], above = above, seed = seed };
            var t = new GroundLab.Trail(); Assert.IsFalse(t.Back(out _), "nowhere to go at first"); t.Left(V(0, false, 1)); t.Left(V(0, true, 1)); t.Left(V(1, true, 2)); Assert.AreEqual(3, t.Count);
            Assert.IsTrue(t.Back(out var v)); Assert.AreSame(l[1], v.land); Assert.AreEqual(2, v.seed, "the same place, not only the same land"); Assert.IsTrue(t.Back(out v)); Assert.IsTrue(v.above); Assert.IsTrue(t.Back(out v)); Assert.IsFalse(v.above, "down on the ground again"); Assert.AreSame(l[0].flat, v.ground); Assert.IsFalse(t.Back(out _));
            for (int i = 0; i < 500; i++) t.Left(V(0, false, i)); Assert.LessOrEqual(t.Count, 100); Assert.IsTrue(t.Back(out v)); Assert.AreEqual(499, v.seed, "the oldest are dropped, not the newest");
        }

        [Test] public void EveryLandWithRocksHasItsCounts() { foreach (var l in Lands()) { var g = GroundLab.RockGround(l, null); bool rocks = l.name != "Sulfur"; Assert.AreEqual(rocks, g != null && g.rocks != null, l.name); if (rocks) Assert.AreEqual(g.rocks.name, GroundLab.RocksOf(l, g).style, l.name); } }
    }
}
