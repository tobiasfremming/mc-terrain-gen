using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class GrassSolverTests
    {
        static readonly PlantNeedsBuilder.Row[] R = PlantNeedsBuilder.Grasses;
        static readonly PlantKind[] K = R.Select(r => new PlantKind { asks = r.asks, wind = 70f, form = r.form, leads = r.leads }).ToArray();
        static SiteConditions Land(float summer = 19f, float moisture = 0.55f) => new SiteConditions { summer = summer, winter = summer - 16f, moisture = moisture, soilDepth = 1.2f, richness = 0.6f, degrees = 4f, wind = new LongWind { strong = 6f } };
        static GrassSolver S(uint seed = 1) => new GrassSolver(K, new GrassParams { seed = seed });
        static IEnumerable<Vector2> Spots(int n, float step) { for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) yield return new Vector2(i * step + 0.37f, j * step + 0.61f); }

        [Test] public void AFieldHasOneLeadingKindAndOthersMixedIn()
        {
            var s = S(); var m = Spots(40, 12f).Select(p => s.At(p.x, p.y, Land(), 0f)).ToArray(); Assert.That(m.Average(q => q.shares.x), Is.InRange(0.5f, 0.9f)); Assert.Greater(m.Select(q => q.a).Distinct().Count(), 3, "not the same everywhere");
            foreach (var q in m) { Assert.AreEqual(1f, q.shares.x + q.shares.y + q.shares.z + q.shares.w, 1e-3f); Assert.GreaterOrEqual(q.shares.x, q.shares.y); Assert.AreNotEqual(q.a, q.b); }
        }

        [Test] public void NeighboursAreAlikeAndBordersSoft()
        {
            var s = S(); var land = Land(); float Share(GrassMix m, int k) { for (int i = 0; i < 4; i++) if (m.Kind(i) == k) return m.shares[i]; return 0f; } float jump = 0f; int same = 0; for (int i = 0; i < 2000; i++) { var a = s.At(i * 0.5, 30, land, 0f); var b = s.At(i * 0.5 + 0.5, 30, land, 0f); if (a.a == b.a) same++; jump = Mathf.Max(jump, Mathf.Abs(Share(a, a.a) - Share(b, a.a))); } Assert.Greater(same, 1900); Assert.Less(jump, 0.35f);
        }

        [Test] public void DryGroundHasPatchesAndTheDriestIsBare()
        {
            float Covered(float moisture) { var s = S(); var land = Land(24f, moisture); return Spots(120, 0.7f).Count(p => s.On(p.x, p.y, s.At(p.x, p.y, land, 0f)) >= 0) / 14400f; }
            Assert.Greater(Covered(0.5f), 0.97f); float dry = Covered(0.2f), most = Covered(0.03f); Assert.That(dry, Is.InRange(0.15f, 0.75f)); Assert.AreEqual(0f, most);
        }

        [Test] public void EachPlaceHasItsOwnGrass()
        {
            HashSet<string> Leading(SiteConditions c, float shade = 0f) => Spots(25, 25f).Select(p => S().At(p.x, p.y, c, shade).a).Where(k => k >= 0).Select(k => R[k].name).ToHashSet();
            var bank = Leading(Land(20f, 1f)); Assert.IsTrue(bank.All(n => n == "DryReed" || n == "ReedPlume" || n == "Fern" || n == "Buttercup"), string.Join(" ", bank)); Assert.Contains("DryReed", bank.ToList());
            CollectionAssert.DoesNotContain(Leading(Land(26f, 0.22f)), "DryReed"); var wood = Leading(Land(), 0.7f); Assert.Contains("Fern", wood.ToList()); CollectionAssert.DoesNotContain(wood, "WildWheat"); Assert.AreEqual(0f, S().At(5, 5, Land(-5f), 0f).cover);
        }

        [Test] public void OnGivesTheSharesOfTheMix()
        {
            var s = S(); var m = new GrassMix { cover = 1f, a = 0, b = 3, c = 5, d = 7, shares = new Vector4(0.6f, 0.2f, 0.15f, 0.05f) }; var on = Spots(200, 0.9f).Select(p => s.On(p.x, p.y, m)).ToArray(); Assert.That(on.Count(k => k == 0) / 40000f, Is.InRange(0.52f, 0.68f)); Assert.That(on.Count(k => k == 7) / 40000f, Is.InRange(0.01f, 0.1f)); Assert.AreEqual(0, on.Count(k => k < 0));
        }

        [Test] public void TheSeedDecidesAndNothingElse()
        {
            var land = Land(); var a = Spots(20, 30f).Select(p => S().At(p.x, p.y, land, 0f)).ToArray(); var b = Spots(20, 30f).Reverse().Select(p => S().At(p.x, p.y, land, 0f)).Reverse().ToArray(); CollectionAssert.AreEqual(a, b); Assert.Greater(Spots(20, 30f).Where((p, i) => S(2).At(p.x, p.y, land, 0f).a != a[i].a).Count(), 80);
        }
    }
}
