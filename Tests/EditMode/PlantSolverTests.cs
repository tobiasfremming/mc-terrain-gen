using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Scripts/Site/PlantSolver: where every tree and shrub stands
    public class PlantSolverTests
    {
        sealed class Land : ISites
        {
            public Func<double, double, SiteConditions> at = (x, z) => Good(); public Func<double, double, bool> wet = (x, z) => false;
            public SiteConditions At(double x, double z) => at(x, z); public bool Wet(double x, double z) => wet(x, z);
        }
        static SiteConditions Good() => new SiteConditions { summer = 19f, winter = 3f, moisture = 0.55f, soilDepth = 1.2f, richness = 0.6f, degrees = 4f, wind = new LongWind { strong = 6f, toward = new Vector2(0f, 0.8f) } };
        static PlantKind[] Kinds => PlantNeedsBuilder.Rows.Select(r => { var w = PlantWind.Of(r.name); return new PlantKind { asks = r.asks, wind = PlantFit.Stands(w.roots, w.limbs), form = r.form, tree = r.tree }; }).ToArray();
        static int Kind(string n) => Array.FindIndex(PlantNeedsBuilder.Rows, r => r.name == n);
        static PlantSolver Solver(Land l = null, Action<PlantSolverParams> f = null) { var p = new PlantSolverParams(); f?.Invoke(p); return new PlantSolver(Kinds, l ?? new Land(), p); }
        static void Dense(PlantSolverParams p) { Quiet(p); p.thickets = 1f; }
        static void Quiet(PlantSolverParams p) { p.fires = p.storms = p.grazing = 0f; }
        static List<PlantSpot> Sorted(IEnumerable<PlantSpot> l) => l.OrderBy(p => p.x).ThenBy(p => p.z).ToList();

        [Test] public void TilesAreTheSameHoweverYouGetThere()
        {
            var a = Solver(null, Dense); var one = Sorted(a.At(2, -1)); Assert.Greater(one.Count, 50); var b = Solver(null, Dense); b.At(5, 5); b.At(3, -1); b.At(2, 0); CollectionAssert.AreEqual(one, Sorted(b.At(2, -1)));
            var whole = Sorted(Solver(null, Dense).Within(0, 0, 256, 128)); var parts = new List<PlantSpot>(); for (int x = 0; x < 2; x++) parts.AddRange(a.At(x, 0)); CollectionAssert.AreEqual(whole, Sorted(parts), "two tiles are one piece of land");
        }

        [Test] public void CrownsKeepTheirRoomAlsoAcrossTiles()
        {
            var k = Kinds; var all = Solver(null, Dense).Within(-100, -100, 160, 160);
            foreach (bool tree in new[] { true, false }) { var l = all.Where(p => k[p.kind].tree == tree).ToArray(); Assert.Greater(l.Length, 100); double least = 1e9; for (int i = 0; i < l.Length; i++) for (int j = 0; j < i; j++) { double dx = l[i].x - l[j].x, dz = l[i].z - l[j].z; least = Math.Min(least, Math.Sqrt(dx * dx + dz * dz) / (l[i].crown + l[j].crown)); } Assert.GreaterOrEqual(least, 0.849); }
        }

        [Test] public void AFullWoodHasNoHoles()       // the rounds of Settle are enough
        {
            var l = Solver(null, Dense).Within(0, 0, 256, 256).Where(p => Kinds[p.kind].tree).ToArray(); int far = 0, n = 0; for (double z = 20; z < 236; z += 4) for (double x = 20; x < 236; x += 4) { n++; if (!l.Any(p => Math.Sqrt((p.x - x) * (p.x - x) + (p.z - z) * (p.z - z)) < p.crown + 4f)) far++; } Assert.Less(far, 0.02 * n, far + " of " + n);
        }

        [Test] public void TheWoodsFromAfarAreAsDenseAsWhatIsPlanted()
        {
            foreach (float good in new[] { 0.55f, 0.2f })
            {
                var land = new Land { at = (x, z) => { var c = Good(); c.moisture = good; return c; } }; var s = Solver(land, Quiet); var share = new float[Kinds.Length]; var t = s.Within(0, 0, 384, 384).Where(p => Kinds[p.kind].tree).ToArray(); int n = 0, under = 0; float near = 0f, mean = 0f;
                for (double z = 10; z < 374; z += 9) for (double x = 10; x < 374; x += 9) { n++; if (t.Any(p => (p.x - x) * (p.x - x) + (p.z - z) * (p.z - z) < p.crown * p.crown)) under++; near += s.Woods(x, z, land.at(x, z), true, share); mean += s.Woods(x, z, land.at(x, z), false, share); Assert.AreEqual(1f, share.Sum(), 1e-3f); }
                float planted = under / (float)n; Assert.AreEqual(planted, near / n, 0.12f, "moisture " + good); Assert.AreEqual(planted, mean / n, 0.12f);
            }
            var none = new float[Kinds.Length]; var wet = Good(); wet.water = true; Assert.AreEqual(0f, Solver().Woods(5, 5, wet, true, none)); var cold = Good(); cold.summer = 1f; Assert.AreEqual(0f, Solver().Woods(5, 5, cold, false, none));
        }

        [Test] public void NothingInWaterOrWhereNothingGrows()
        {
            var l = new Land { wet = (x, z) => Math.Abs(x - 60) < 12, at = (x, z) => { var s = Good(); if (z > 64) s.summer = 2f; return s; } }; var p = Solver(l, Dense).At(0, 0); Assert.Greater(p.Count, 20); foreach (var q in p) { Assert.IsFalse(Math.Abs(q.x - 60) < 12); Assert.Less(q.z, 73.0, "above the tree line"); }
        }

        [Test] public void AStandHasOneLeadingKind()
        {
            var l = new Land { at = (x, z) => { var s = Good(); s.summer = 17.5f; s.richness = 0.3f; return s; } }; var trees = Solver(l, p => { Dense(p); p.strays = 0.1f; }).Within(0, 0, 512, 512).Where(p => Kinds[p.kind].tree).ToArray(); int same = 0, all = 0; var kinds = trees.GroupBy(p => p.kind).Select(g => g.Count()).ToArray(); Assert.Greater(kinds.Length, 1, "both oak and pine");
            foreach (var t in trees.Take(600)) { var near = trees.Where(q => q.seed != t.seed).OrderBy(q => (q.x - t.x) * (q.x - t.x) + (q.z - t.z) * (q.z - t.z)).First(); all++; if (near.kind == t.kind) same++; } double mixed = kinds.Sum(c => (double)c * c) / Math.Pow(trees.Length, 2); Assert.Greater((double)same / all, mixed + 0.15, "neighbours are more alike than chance");
        }

        [Test] public void APoorPlaceHasFewerAndSmallerTrees()
        {
            Land Cold(bool poor) => new Land { at = (x, z) => { var s = Good(); s.summer = 12f; if (poor) { s.soilDepth = 0.15f; s.moisture = 0.18f; } return s; } }; int pine = Kind("Pine");       // one kind, so that only the place differs
            var a = Solver(Cold(false)).Within(0, 0, 384, 384).Where(p => p.kind == pine).ToArray(); var b = Solver(Cold(true)).Within(0, 0, 384, 384).Where(p => p.kind == pine).ToArray();
            Assert.Greater(b.Length, 0); Assert.Less(b.Length, 0.7 * a.Length); Assert.Less(b.Average(p => p.crown), 0.85 * a.Average(p => p.crown)); foreach (var p in a.Concat(b)) Assert.That(p.height, Is.InRange(8f, 24f), "never a big tree shrunk to a bush");
        }

        // Share of spots without a tree within 14 m, and how many of those have a reason
        static (float open, float reason) Open(PlantSolver s, double size, float moisture = 0.55f)
        {
            var at = new Dictionary<(int, int), List<PlantSpot>>(); foreach (var p in s.Within(0, 0, size, size)) if (Kinds[p.kind].tree) { var k = ((int)(p.x / 14), (int)(p.z / 14)); if (!at.TryGetValue(k, out var l)) at[k] = l = new List<PlantSpot>(); l.Add(p); }
            int n = 0, open = 0, why = 0; for (double z = 14; z < size - 14; z += 13) for (double x = 14; x < size - 14; x += 13) { n++; bool tree = false; for (int j = -1; j < 2; j++) for (int i = -1; i < 2; i++) if (at.TryGetValue(((int)(x / 14) + i, (int)(z / 14) + j), out var l) && l.Any(p => (p.x - x) * (p.x - x) + (p.z - z) * (p.z - z) < 196)) tree = true; if (tree) continue; open++; if (s.past.At(x, z, moisture, out float g) < 31f || g > 0.1f) why++; }
            return (open / (float)n, open == 0 ? 1f : why / (float)open);
        }
        [Test] public void GoodLandIsAllWoodAndEveryOpeningHasAReason()
        {
            Assert.Less(Open(Solver(null, Quiet), 500).open, 0.02f); var (open, reason) = Open(Solver(null, p => p.fires = p.storms = p.grazing = 1f), 1000); Assert.That(open, Is.InRange(0.03f, 0.6f)); Assert.Greater(reason, 0.93f);
        }
        [Test] public void DryLandBurnsMore()
        {
            float Burnt(float moisture) { var l = new Land { at = (x, z) => { var s = Good(); s.moisture = moisture; return s; } }; var past = new PlantPast(l, new PlantSolverParams { storms = 0f, grazing = 0f }); int n = 0; for (int z = 0; z < 100; z++) for (int x = 0; x < 100; x++) if (past.At(x * 97.0, z * 97.0, moisture, out _) < PlantPast.kLong) n++; return n / 10000f; }
            Assert.Greater(Burnt(0.3f), 3f * Burnt(0.6f) + 0.02f);
        }
        [Test] public void BurntLandComesBackWithYoungTreesAndShrubs()
        {
            var k = Kinds; const float dry = 0.36f; var l = new Land { at = (x, z) => { var c = Good(); c.moisture = dry; return c; } }; var s = Solver(l, p => { p.storms = p.grazing = 0f; p.fires = 1f; }); int young = 0, shrubs = 0, trees = 0, others = 0; double youngAge = 0, oldAge = 0; int bx = 0, bz = 0; bool Burnt(int x, int z) { float y = s.past.At(x * 50.0, z * 50.0, dry, out _); return y > 12f && y < 32f; }
            for (int q = 0; q < 40000 && !(Burnt(bx, bz) && Burnt(bx + 2, bz) && Burnt(bx, bz + 2)); q++) { bx = q % 200; bz = q / 200; } foreach (var p in s.Within(bx * 50.0 - 250.0, bz * 50.0 - 250.0, bx * 50.0 + 350.0, bz * 50.0 + 350.0)) { float y = s.past.At(p.x, p.z, dry, out _); if (k[p.kind].tree) { if (y < 60f) { young++; youngAge += p.age; } else if (y >= PlantPast.kLong) { trees++; oldAge += p.age; } } else if (y > 5f && y < 40f) shrubs++; else if (y >= PlantPast.kLong) others++; }
            Assert.Greater(young, 20); Assert.Greater(shrubs, 20); Assert.Less(youngAge / young, 0.75 * oldAge / trees);
        }

        [Test] public void AWoodSheltersItself()        // on windy land the first trees make room for more behind them
        {
            Land Windy(float strong) => new Land { at = (x, z) => { var s = Good(); s.wind.strong = strong; if (z < 60) s.summer = 2f; return s; } }; var k = Kinds; const float open = 15.5f; var t = Solver(Windy(open), Quiet).Within(0, 0, 384, 384).Where(p => k[p.kind].tree).ToArray(); Assert.Greater(t.Length, 60);
            foreach (var p in t) Assert.LessOrEqual(p.strong, open + 1e-3f); int lee = t.Count(p => PlantFit.Of(k[p.kind].asks, k[p.kind].wind, Windy(open).at(0, 100), out _) + 0.02f < p.fit); Assert.Greater(lee, 0.15 * t.Length, "stand better than they would alone");
            float mean = t.Average(p => p.strong); Assert.Less(mean, 0.85f * open); Assert.Greater(t.Where(p => p.z < 85).Average(p => p.strong), 0.9f * open, "the edge takes it");
        }

        [Test] public void OakShadeKeepsBramblesOut()
        {
            var k = Kinds; int b = Kind("Bramble"), o = Kind("Oak"); var all = Solver(null, p => { p.thickets = 1f; }).Within(0, 0, 384, 384); var oaks = all.Where(p => p.kind == o).ToArray(); var br = all.Where(p => p.kind == b).ToArray(); Assert.Greater(br.Length, 50); int under = br.Count(p => oaks.Any(q => (p.x - q.x) * (p.x - q.x) + (p.z - q.z) * (p.z - q.z) < 0.4 * q.crown * q.crown)); Assert.Less(under, 0.02 * br.Length);
        }

        [Test] public void TheWindComesAlongAndTheSeedChangesTheWood()
        {
            var a = Solver().Within(0, 0, 256, 256); foreach (var p in a) { Assert.AreEqual(90f, p.toward, 0.01f); Assert.That(p.strong, Is.InRange(2.3f, 6.001f)); Assert.IsTrue(p.height > 0f && p.age >= 0f && p.age <= 1f); } CollectionAssert.AreNotEqual(Sorted(a), Sorted(Solver(null, p => p.seed = 2).Within(0, 0, 256, 256)));
        }
    }
}
