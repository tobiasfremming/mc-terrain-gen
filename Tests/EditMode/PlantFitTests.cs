using System;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Scripts/Site: how well a species suits a place, with the first guesses of PlantNeedsBuilder
    public class PlantFitTests
    {
        static PlantAsks Asks(string n) => PlantNeedsBuilder.Rows.First(r => r.name == n).asks;
        static float Stands(string n) { var w = PlantWind.Of(n); return PlantFit.Stands(w.roots, w.limbs); }
        static SiteConditions Mild(float summer = 19f, float moisture = 0.55f) => new SiteConditions { summer = summer, winter = summer - 16f, moisture = moisture, soilDepth = 1.2f, richness = 0.6f, degrees = 4f, wind = new LongWind { strong = 6f } };
        static float Fit(string n, SiteConditions s) => PlantFit.Of(Asks(n), Stands(n), s, out _);
        static PlantLimit Why(string n, SiteConditions s) { PlantFit.Of(Asks(n), Stands(n), s, out var l); return l; }
        static string Leads(SiteConditions s) { var t = PlantNeedsBuilder.Rows.Where(r => r.tree).ToArray(); int i = PlantFit.Leads(t.Select(r => r.asks).ToArray(), t.Select(r => Stands(r.name)).ToArray(), s, out _); return i < 0 ? "none" : t[i].name; }

        [Test] public void AMildPlaceSuitsTheOak() { Assert.Greater(Fit("Oak", Mild()), 0.95f); Assert.AreEqual(PlantLimit.Nothing, Why("Oak", Mild())); Assert.Greater(Fit("Hazel", Mild()), 0.9f); }

        [Test] public void OneThingItCannotStandRulesItOut()
        {
            void Out(PlantLimit why, Func<SiteConditions, SiteConditions> f) { var s = f(Mild()); Assert.AreEqual(0f, Fit("Oak", s), 1e-6f, why.ToString()); Assert.AreEqual(why, Why("Oak", s)); }
            Out(PlantLimit.Water, s => { s.water = true; return s; }); Out(PlantLimit.SummerCold, s => { s.summer = 9f; return s; }); Out(PlantLimit.SummerHeat, s => { s.summer = 34f; return s; }); Out(PlantLimit.Frost, s => { s.winter = -30f; return s; }); Out(PlantLimit.WarmWinter, s => { s.winter = 25f; return s; });
            Out(PlantLimit.Drought, s => { s.moisture = 0.1f; return s; }); Out(PlantLimit.WetGround, s => { s.moisture = 1f; return s; }); Out(PlantLimit.ThinSoil, s => { s.soilDepth = 0.05f; return s; }); Out(PlantLimit.PoorSoil, s => { s.richness = 0.03f; return s; });
            Out(PlantLimit.Wind, s => { s.wind.strong = 24f; return s; }); Out(PlantLimit.Salt, s => { s.salt = 0.7f; return s; }); Out(PlantLimit.Slope, s => { s.degrees = 55f; return s; });
        }

        [Test] public void ThePineGoesHigherThanTheOakAndThenNoneDoes()
        {
            float Top(string n) { for (float h = 0f; h < 4000f; h += 10f) { float t = 20f - 0.0065f * h; if (Fit(n, Mild(t)) < PlantFit.kGrows) return h; } return 4000f; }
            float oak = Top("Oak"), pine = Top("Pine"); Assert.Greater(pine, oak + 300f); Assert.Less(pine, 1900f);
        }

        [Test] public void EachTreeLeadsWhereItBelongs()
        {
            Assert.AreEqual("Oak", Leads(Mild())); Assert.AreEqual("Pine", Leads(Mild(11.5f)), "cold"); var poor = Mild(18f, 0.35f); poor.richness = 0.12f; poor.soilDepth = 0.25f; Assert.AreEqual("Pine", Leads(poor), "poor, thin soil"); Assert.AreEqual("Olive", Leads(Mild(27f, 0.25f)), "hot and dry"); Assert.AreEqual("none", Leads(Mild(4f)), "above the tree line"); Assert.AreEqual("none", Leads(Mild(28f, 0.03f)), "desert");
        }

        [Test] public void ShrubsStandMoreWindThanTrees() { var s = Mild(); s.wind.strong = 15f; Assert.Greater(Fit("Bramble", s), 0.9f); Assert.Less(Fit("Oak", s), 0.8f); Assert.Greater(Fit("Oak", s), 0f); }

        [Test] public void FitIsBetweenNoneAndFullAndNeverJumps()
        {
            foreach (var r in PlantNeedsBuilder.Rows) for (float t = -20f, was = -1f; t < 45f; t += 0.05f) { float f = Fit(r.name, Mild(t)); Assert.IsTrue(f >= 0f && f <= 1f); if (was >= 0f) Assert.Less(Mathf.Abs(f - was), 0.05f, r.name + " at " + t); was = f; }
        }

        [Test] public void GrassesGrowWhereTheyBelong()
        {
            float G(string n, SiteConditions s) => PlantFit.Of(PlantNeedsBuilder.Grasses.First(r => r.name == n).asks, 70f, s, out _); var bank = Mild(20f, 0.95f); var dry = Mild(26f, 0.25f); var alp = Mild(9f, 0.5f);
            Assert.Greater(G("Meadow", Mild()), 0.9f); Assert.Greater(G("DryReed", bank), 0.8f); Assert.AreEqual(0f, G("DryReed", Mild())); Assert.Less(G("Meadow", dry), G("ShortDry", dry)); Assert.Greater(G("Poppy", dry), 0.8f); Assert.AreEqual(0f, G("Poppy", bank)); Assert.Greater(G("Yarrow", alp), 0.2f); Assert.AreEqual(0f, G("WildWheat", alp));
        }

        [Test] public void HealthFollowsTheFit() { Assert.AreEqual(0f, PlantFit.Health(0f)); Assert.AreEqual(1f, PlantFit.Health(1f)); Assert.Greater(PlantFit.Health(0.5f), PlantFit.Health(0.2f)); }

        [Test] public void NeedsAreInOrder()     // the first guesses, and whatever the files are tuned to
        {
            void Check(string n, PlantAsks a) { foreach (var v in new[] { a.summer, a.winter, a.moisture }) Assert.IsTrue(v.x <= v.y && v.y <= v.z && v.z <= v.w, n + " " + v); foreach (var v in new[] { a.depth, a.rich, a.salt, a.slope }) Assert.LessOrEqual(v.x, v.y, n); }
            foreach (var r in PlantNeedsBuilder.Rows.Concat(PlantNeedsBuilder.Grasses)) Check(r.name, r.asks); foreach (var p in PlantNeedsBuilder.All().Concat(PlantNeedsBuilder.All(PlantNeedsBuilder.kGrasses))) Check(p.name, p.asks);
        }
    }
}
