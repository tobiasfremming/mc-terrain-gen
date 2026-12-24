using System;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The site conditions' files, and the maps of them in the Editor
    public class SiteAssetTests
    {
        static SiteGround[] All => (SiteGround[])Enum.GetValues(typeof(SiteGround));

        [Test] public void EveryGroundOfTheMapHasItsFile() { Assert.AreEqual(GroundMix.Count, All.Length); foreach (var g in All) Assert.IsNotNull(GroundAssetBuilder.LoadGround(g.ToString()), g.ToString()); }

        [Test] public void SoilsMakeSense()      // whatever they are tuned to
        {
            foreach (var g in GroundAssetBuilder.Grounds) { var s = GroundAssetBuilder.LoadGround(g.name).soil; Assert.GreaterOrEqual(s.depth.x, 0f, g.name); Assert.GreaterOrEqual(s.depth.y, s.depth.x, g.name + ": the most is less than the usual"); Assert.IsTrue(s.holds >= 0f && s.holds <= 1f && s.rich >= 0f && s.rich <= 1f, g.name); }
        }

        [Test] public void TheFirstGuessesAreTheSameInBothPlaces() { var s = SoilTraits.FirstGuesses(); foreach (var g in All) Assert.AreEqual(s[(int)g], GroundAssetBuilder.Soils[g.ToString()], g.ToString()); foreach (var g in GroundAssetBuilder.Grounds) Assert.IsTrue(GroundAssetBuilder.Soils.ContainsKey(g.name), g.name); }

        [Test] public void SettingsReadTheGroundsAndForgiveAMissingOne()
        {
            var g = ScriptableObject.CreateInstance<GroundType>(); g.steepest = 21f; g.soil = new SoilTraits(1f, 2f, 0.3f, 0.4f); var s = ScriptableObject.CreateInstance<SiteSettings>(); s.grounds = new[] { g };
            s.Read(out var soils, out var steepest, out _); Assert.AreEqual(GroundMix.Count, soils.Length); Assert.AreEqual(g.soil, soils[0]); Assert.AreEqual(21f, steepest[0]); Assert.AreEqual(SoilTraits.FirstGuesses()[7], soils[7]); Assert.AreEqual(60f, steepest[7]);
        }

        [Test] public void EveryLayerHasColoursAndWords()
        {
            var s = new SiteConditions { moisture = 0.5f, summer = 15f }; s.grounds[SiteGround.Turf] = 1f; s.ground = SiteGround.Turf; var g = new Color32[GroundMix.Count];
            foreach (SiteMapView.Layer l in Enum.GetValues(typeof(SiteMapView.Layer))) { Assert.IsNotEmpty(SiteMapView.Name(l)); Assert.AreEqual(255, SiteMapView.Colour(l, s, g, 0f).a, l.ToString()); if (l != SiteMapView.Layer.Ground) { Assert.IsNotEmpty(SiteMapView.Ends(l).high, l.ToString()); Assert.AreNotEqual(SiteMapView.Ramp(l, 0f), SiteMapView.Ramp(l, 1f), l.ToString()); } }
            StringAssert.Contains("Turf", SiteMapView.Words(s));
        }

        [Test] public void AMapIsThePlacesOneByOneAndCanBeStopped()
        {
            var m = SiteTests.Small(); var j = new SiteMapJob(m, 300.0, 300.0, 40.0, 24, 18, 3); while (!j.Ended) System.Threading.Thread.Sleep(1); Assert.IsNull(j.Fault); Assert.IsTrue(j.Whole); Assert.AreEqual(1f, j.Progress);
            for (int k = 0; k < 24 * 18; k += 37) Assert.AreEqual(m.At(300.0 + (k % 24 + 0.5) * 40.0, 300.0 + (k / 24 + 0.5) * 40.0), j.sites[k]); var long_ = new SiteMapJob(m, 0.0, 0.0, 1.0, 1000, 1000, 2); long_.Stop(); Assert.IsTrue(long_.Ended); Assert.IsFalse(long_.Whole);
        }
    }
}
