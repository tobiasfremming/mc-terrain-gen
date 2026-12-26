using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Scripts/Site: what a place is like for plants. The rules by themselves, then whole small worlds
    public class SiteTests
    {
        static readonly SiteParams P = new SiteParams();
        static SiteRules.Place Mild(float degrees = 2f, float damp = 0.7f, float summer = 16f) => new SiteRules.Place { degrees = degrees, damp = damp, summer = summer };

        [Test] public void WhereARealIslandSaysTheIceWentThereWasIce()
        {
            Assert.AreEqual(0f, RaisedLand.At(500, 500, 10f, 15f, 0f, 3f, P).washed); Assert.Greater(RaisedLand.At(500, 500, 10f, 15f, 0f, 3f, P, new Vector2(0f, -1f)).washed, 0.9f);
        }

        [Test] public void GroundSharesAddUpToOne()
        {
            var r = new System.Random(4); float R() => (float)r.NextDouble();
            for (int n = 0; n < 4000; n++)
            {
                var q = new SiteRules.Place { degrees = 80f * R(), damp = R(), summer = -10f + 40f * R(), sand = R(), canyon = R(), dolomite = R(), volcanism = R(), patch = 2f * R() - 1f }; var m = SiteRules.Grounds(q, P); float sum = 0f;
                for (int i = 0; i < GroundMix.Count; i++) { Assert.GreaterOrEqual(m[i], -1e-5f, ((SiteGround)i).ToString()); sum += m[i]; } Assert.AreEqual(1f, sum, 1e-4f);
            }
        }

        [Test] public void ABogIsPoorerThanAMeadow() { float R(float moist) => SiteRules.Richness(0.8f, moist, 10f, 0f, 0f); Assert.Greater(R(0.65f), R(0.2f)); Assert.Greater(R(0.65f), R(1f) + 0.1f); }

        [Test] public void EachClimateHasItsGround()
        {
            SiteGround Main(SiteRules.Place q) => SiteRules.Grounds(q, P).Main; SiteRules.Place With(Action<SiteRules.Place[]> f) { var a = new[] { Mild() }; f(a); return a[0]; }
            Assert.AreEqual(SiteGround.Turf, Main(Mild())); Assert.AreEqual(SiteGround.Soil, Main(Mild(damp: 0.41f)), "half dry"); Assert.AreEqual(SiteGround.Granite, Main(Mild(60f))); Assert.AreEqual(SiteGround.DesertRock, Main(Mild(60f, 0.05f)));
            Assert.AreEqual(SiteGround.Sand, Main(With(a => { a[0].damp = 0.05f; a[0].patch = 0.6f; }))); Assert.AreEqual(SiteGround.DesertRock, Main(With(a => { a[0].damp = 0.05f; a[0].patch = -0.9f; }))); Assert.AreEqual(SiteGround.Sand, Main(With(a => a[0].sand = 1f)), "a beach");
            Assert.AreEqual(SiteGround.Ice, Main(Mild(summer: -8f))); Assert.AreEqual(SiteGround.Scree, Main(Mild(31f, 0.7f, 2f)), "a cold slope"); Assert.AreEqual(SiteGround.Soil, Main(Mild(29f)), "a mild slope");
            Assert.AreEqual(SiteGround.Dolomite, Main(With(a => { a[0].degrees = 60f; a[0].dolomite = 1f; }))); Assert.AreEqual(SiteGround.Sandstone, Main(With(a => { a[0].degrees = 60f; a[0].canyon = 1f; })));
        }

        [Test] public void DepthIsThinOnRidgesAndSlopesAndDeepInHollows()
        {
            var d = new Vector2(0.8f, 2.5f); float D(float hollow, float deg, float floor = 0f) => SiteRules.Depth(d, hollow, deg, 40f, floor, 0f, P);
            Assert.AreEqual(0.8f, D(0f, 0f), 1e-4f); Assert.Less(D(-1f, 0f), 0.2f); Assert.AreEqual(2.5f, D(1f, 0f), 1e-4f); Assert.Less(D(0f, 30f), D(0f, 10f)); Assert.AreEqual(0f, D(0f, 41f), 1e-4f, "too steep to lie"); Assert.AreEqual(2.5f, D(0f, 0f, 1f), 1e-4f, "a river's floor");
        }

        [Test] public void MoistureFollowsRainWaterAndGround()
        {
            float M(float rain, float near, float holds, float hollow = 0f) => SiteRules.Moisture(rain, near, hollow, 2f, holds, 1f);
            Assert.Greater(M(0.6f, 0f, 0.8f), M(0.3f, 0f, 0.8f)); Assert.Less(M(0.6f, 0f, 0.15f), 0.7f * M(0.6f, 0f, 0.8f), "sand lets it through"); Assert.Greater(M(0.05f, 1f, 0.5f), 0.6f, "an oasis"); Assert.Greater(M(0.5f, 0f, 0.8f, 1f), M(0.5f, 0f, 0.8f, -1f)); Assert.LessOrEqual(M(1f, 1f, 1f, 1f), 1f);
        }

        [Test] public void WarmSunnyAndWindyPlacesDryFaster()
        {
            Assert.Greater(SiteRules.Drying(25f, 3f, 1f, 5f), 2f * SiteRules.Drying(8f, 10f, 1f, 5f)); Assert.Greater(SiteRules.Drying(10f, 8f, 1.4f, 5f), SiteRules.Drying(10f, 8f, 0.5f, 5f)); Assert.Greater(SiteRules.Drying(10f, 8f, 1f, 12f), SiteRules.Drying(10f, 8f, 1f, 2f)); Assert.Greater(SiteRules.Drying(-30f, 2f, 1f, 5f), 0f, "nothing divides by 0");
        }

        [Test] public void TheSunnySideFacesTheEquator()
        {
            Assert.AreEqual(1f, SiteRules.Sun(0f, 0f, 0.5f), 1e-4f); Assert.Greater(SiteRules.Sun(0f, 0.5f, 0.5f), 1.1f, "north of the equator the slope that faces south"); Assert.Less(SiteRules.Sun(0f, -0.5f, 0.5f), 0.9f); Assert.Greater(SiteRules.Sun(0f, -0.5f, -0.5f), 1.1f, "and the other way round south of it");
        }

        [Test] public void SandStaysPoorAndRiverSiltIsRich()
        {
            var s = SoilTraits.FirstGuesses(); float R(SiteGround g, float moist = 0.6f, float mean = 12f, float floor = 0f, float volc = 0f) => SiteRules.Richness(s[(int)g].rich, moist, mean, floor, volc);
            Assert.Less(R(SiteGround.Sand), 0.15f); Assert.Greater(R(SiteGround.Turf), 0.6f); Assert.Greater(R(SiteGround.Turf), R(SiteGround.Turf, 0.6f, -5f) + 0.2f, "the cold makes no humus"); Assert.Greater(R(SiteGround.Soil, floor: 1f), R(SiteGround.Soil) + 0.2f); Assert.Greater(R(SiteGround.Soil, volc: 0.5f), R(SiteGround.Soil) + 0.1f); Assert.Less(R(SiteGround.Sulfur), 0.1f);
        }

        // ---- a small world: 40 x 30 cells of 75 m; height, rain by a function; a river down the middle when asked
        internal sealed class Climate : ISiteClimate
        {
            public float atSea = 12f, swing = 8f, latitude = 0.4f; public LongWind wind = new LongWind { strong = 9f, mean = 5f, toward = Vector2.right };
            public void Temperature(double x, double z, out float m, out float s) { m = atSea; s = swing; } public float Latitude(double z) => latitude; public LongWind Wind(double x, double z) => wind;
        }
        const int W = 40, H = 30; const float C = 75f, Low = -100f, High = 3000f;
        internal static WorldData World(Func<int, int, float> height, float rain, byte volcanism = 0)
        {
            int n = W * H; var m = new MemoryStream(); var b = new BinaryWriter(m); b.Write(new[] { (byte)'W', (byte)'L', (byte)'D', (byte)'1' }); b.Write(W); b.Write(H); b.Write(C); b.Write(Low); b.Write(High); b.Write(0);
            for (int z = 0; z < H; z++) for (int x = 0; x < W; x++) b.Write((ushort)((height(x, z) - Low) / (High - Low) * 65535f)); for (int i = 0; i < n; i++) { b.Write((byte)(rain * 255f)); b.Write((byte)128); b.Write((ushort)volcanism); } for (int i = 0; i < n; i++) b.Write(0); b.Flush(); return WorldData.Load(m.ToArray(), true);
        }
        internal static SiteWater Water(Func<int, int, float> height, Func<int, int, byte> kind)
        {
            var k = new byte[W * H]; var l = new ushort[W * H]; for (int z = 0; z < H; z++) for (int x = 0; x < W; x++) { k[z * W + x] = kind(x, z); l[z * W + x] = (ushort)((height(x, z) - Low) / (High - Low) * 65535f); } var wide = new byte[W * H]; for (int i = 0; i < wide.Length; i++) if (k[i] > 3) wide[i] = 24; return new SiteWater(W, H, C, Low, High, k, l, wide);
        }
        static SiteModel Model(Func<int, int, float> height, float rain, Func<int, int, byte> kind = null, Climate c = null)
        {
            var steepest = new float[GroundMix.Count]; for (int i = 0; i < steepest.Length; i++) steepest[i] = 60f; return new SiteModel(World(height, rain), Water(height, kind ?? ((x, z) => (byte)0)), c ?? new Climate(), SoilTraits.FirstGuesses(), steepest, P);
        }
        internal static SiteModel Small() => Model((x, z) => 60f + 3f * x + 20f * Mathf.Sin(z * 0.6f), 0.35f, (x, z) => (byte)(x == 20 ? 4 : 0));
        static double At(int cell) => (cell + 0.5) * C;

        [Test] public void DistancesToWaterAreRight()
        {
            var w = Water((x, z) => 50f, (x, z) => (byte)(x == 20 ? 4 : x == 0 ? 1 : 0)); var s = w.At(At(24), At(12)); Assert.AreEqual(4 * C, w.FreshMetres(s), 1f); Assert.AreEqual(24 * C, w.SaltMetres(s), 1f); Assert.AreEqual(0f, w.FreshMetres(w.At(At(20), At(3))), 0.01f); Assert.AreEqual(4, w.KindAt(w.At(At(20), At(3)))); Assert.AreEqual(0, w.KindAt(s));
            var none = Water((x, z) => 50f, (x, z) => (byte)0); Assert.Greater(none.FreshMetres(none.At(At(5), At(5))), 100000f); Assert.AreEqual(0f, none.Seep(none.At(At(5), At(5)), i => 50f, 0f, 130f, 9f));
        }

        [Test] public void ARiverIsALineAsWideAsItIs()      // also where it runs aslant, from corner to corner
        {
            var w = Water((x, z) => 50f, (x, z) => (byte)(x == z ? 4 : 0)); double a = 0.70710678;
            for (double t = At(5); t < At(15); t += 3.0) foreach (double off in new[] { -30.0, -10.0, 0.0, 10.0, 30.0 }) Assert.AreEqual(Math.Abs(off) < 12.0 ? 4 : 0, w.KindAt(w.At(t + a * off, t - a * off)), $"{t}, {off} m beside");
        }

        [Test] public void TheSeaEndsWhereTheGroundRisesOutOfIt()      // not at the edge of a cell
        {
            float H(int x, int z) => 8f * (x + 0.4f * z) - 100f; var m = Model(H, 0.4f, (x, z) => (byte)(H(x, z) < 0f ? 1 : 0)); int wet = 0, dry = 0;
            for (double x = At(5); x < At(15); x += 17.0) for (double z = At(5); z < At(15); z += 41.0) { var c = m.At(x, z); Assert.AreEqual(c.height < 0f, c.water, $"{x}, {z}: {c.height} m"); Assert.AreEqual(c.water, m.WaterAt(x, z) != 0); if (c.water) wet++; else dry++; } Assert.Greater(wet, 50); Assert.Greater(dry, 50);
        }

        [Test] public void ALakeHasNoSquareShore()      // a slanting row of cells: the shore is a line along it
        {
            var w = Water((x, z) => 50f, (x, z) => (byte)(x + z < 20 ? 3 : 0)); double a = 0.70710678; for (double t = -4 * C; t < 4 * C; t += 9.0) { double x = At(10) + t, z = At(10) - t; Assert.AreEqual(3, w.KindAt(w.At(x - a * 85.0, z - a * 85.0)), $"{t}: 85 m out"); Assert.AreEqual(0, w.KindAt(w.At(x + a * 35.0, z + a * 35.0)), $"{t}: ashore"); }
            var one = Water((x, z) => 50f, (x, z) => (byte)(x == 10 && z == 10 ? 3 : 0)); Assert.AreEqual(3, one.KindAt(one.At(At(10), At(10))), "a small lake stays");
        }

        [Test] public void AWarmOasisIsMildInTheIce()
        {
            float Hills(int x, int z) => 200f + 40f * Mathf.Sin(x * 0.5f) * Mathf.Cos(z * 0.45f); var p = P.Copy(); p.oases = 1f; var steepest = new float[GroundMix.Count]; for (int i = 0; i < steepest.Length; i++) steepest[i] = 60f;
            SiteModel M(byte v) => new SiteModel(World(Hills, 0.35f, v), Water(Hills, (x, z) => 0), new Climate { atSea = -18f, swing = 8f }, SoilTraits.FirstGuesses(), steepest, p); var none = M(0); var hot = M(140);
            Assert.AreEqual(0, none.warmth.Within(0, 0, W * C, H * C).Count); var all = hot.warmth.Within(0, 0, W * C, H * C); Assert.Greater(all.Count, 0); var big = all[0]; foreach (var o in all) if (o.size > big.size) big = o; float best = -99f, moist = 0f, last = 0f; bool ice = false, first = true;
            for (double x = big.x - 1.7 * big.size; x < big.x + 1.7 * big.size; x += 4.0) { if (x < 0 || x > W * C) continue; var s = hot.At(x, big.z); if (!first) Assert.Less(Mathf.Abs(s.summer - last), 4f, "no jump"); first = false; last = s.summer; if (s.summer > best) { best = s.summer; moist = s.moisture; } Assert.LessOrEqual(s.summer, p.oasisSummer + 0.01f); if (s.warm == 0f) { Assert.AreEqual(SiteGround.Ice, s.ground); ice = true; } }
            Assert.Greater(best, 14f); Assert.Greater(moist, 0.3f, "melt water"); Assert.IsTrue(ice || big.size > 700f);
        }

        [Test] public void ARiverInADesertHasAGreenBank()
        {
            var c = new Climate { atSea = 26f, swing = 4f }; var m = Model((x, z) => 50f, 0.1f, (x, z) => (byte)(x == 20 ? 4 : 0), c); var bank = m.At(At(20) + 55.0, At(15)); var far = m.At(At(32), At(15));
            Assert.Greater(bank.moisture, 0.45f, "bank"); Assert.Less(far.moisture, 0.15f, "desert"); Assert.Greater(bank.richness, far.richness + 0.3f); Assert.IsTrue(far.ground == SiteGround.Sand || far.ground == SiteGround.DesertRock, far.ground.ToString()); Assert.IsTrue(m.At(At(20), At(15)).water); Assert.IsFalse(bank.water);
        }

        [Test] public void ACliffAboveARiverIsNotWetFromIt()
        {
            float H1(int x, int z) => x < 21 ? 50f : 110f; var m = Model(H1, 0.1f, (x, z) => (byte)(x == 20 ? 4 : 0), new Climate { atSea = 26f, swing = 4f }); Assert.Less(m.At(At(23), At(15)).moisture, 0.2f);
        }

        [Test] public void ItGetsColderUphillAsInTheWeather()
        {
            var a = Model((x, z) => 100f, 0.3f).At(At(20), At(15)); var b = Model((x, z) => 2100f, 0.3f).At(At(20), At(15)); Assert.AreEqual(13f, a.mean - b.mean, 0.3f); Assert.AreEqual(16f, a.summer - a.winter, 0.01f);
        }

        [Test] public void ARidgeIsShallowerAndDrierThanTheValley()
        {
            float Wave(int x, int z) => 300f + 60f * Mathf.Cos(x * Mathf.PI / 6f); var m = Model(Wave, 0.35f); var top = m.At(At(24), At(15)); var low = m.At(At(18), At(15)); Assert.Less(top.hollow, -0.1f); Assert.Greater(low.hollow, 0.1f); Assert.Less(top.moisture, low.moisture); Assert.Less(top.soilDepth, low.soilDepth);
        }

        static SiteModel Shore(float atSea, float raised = 130f, bool sea = true)      // rises out of the sea to the east, 4 m in every cell, hills on it
        {
            float Rise(int x, int z) => -10f + 6f * x + 6f * Mathf.Sin(x * 0.9f) * Mathf.Cos(z * 0.8f); var steepest = new float[GroundMix.Count]; for (int i = 0; i < steepest.Length; i++) steepest[i] = 60f; var p = P.Copy(); p.raised = raised; return new SiteModel(World(Rise, 0.4f), Water(Rise, (x, z) => (byte)(sea && x == 0 ? 1 : 0)), new Climate { atSea = atSea }, SoilTraits.FirstGuesses(), steepest, p);
        }
        [Test] public void ColdCoastsAreWashedToTheRockWithSoilInTheCracks()
        {
            (float bare, float soil, float crack, float rock) Look(SiteModel m, double x0, double x1) { float bare = 0f; int n = 0, c = 0, r = 0; float inCrack = 0f, onRock = 0f; for (double x = x0; x < x1; x += 5.3) for (double z = 300; z < 1900; z += 11.7) { var s = m.At(x, z); bare += s.raised.bare; n++; if (s.raised.crack > 0.8f) { inCrack += s.soilDepth; c++; } if (s.raised.bare > 0.8f) { onRock += s.soilDepth; r++; Assert.AreEqual(SiteGround.Granite, s.ground); } } return (bare / n, 0f, c > 0 ? inCrack / c : 0f, r > 0 ? onRock / r : 0f); }
            var cold = Shore(5f); Assert.AreEqual(0f, Look(Shore(5f, 130f, false), 300, 900).bare, 0.01f, "far from any sea the clay stayed"); var low = Look(cold, 300, 900); var high = Look(cold, 2500, 2900); Assert.That(low.bare, Is.InRange(0.4f, 0.85f), "very much rock"); Assert.Greater(low.crack, 0.2f); Assert.Less(low.rock, 0.12f); Assert.Less(high.bare, 0.1f * low.bare, "above the old sea");
            Assert.AreEqual(0f, Look(Shore(13f), 300, 900).bare, "never had ice"); Assert.AreEqual(0f, Look(Shore(5f, 0f), 300, 900).bare, "turned off");
        }
        [Test] public void TheOldSeaFloorsClayLiesInHollows()
        {
            var hollow = RaisedLand.At(500, 500, 20f, 4f, 0.8f, 1f, P); var top = RaisedLand.At(500, 500, 20f, 4f, -0.5f, 1f, P); Assert.Greater(hollow.clay, 0.9f); Assert.Less(hollow.bare, 0.1f); Assert.AreEqual(0f, top.clay);
        }
        static Svaberg.Place Rock(float height = 20f, float degrees = 5f, float washed = 1f, float clay = 0f) => new Svaberg.Place { height = height, degrees = degrees, washed = washed, clay = clay, spacing = 36f };
        [Test] public void SvabergIsMostlyRockAndItsSoilLiesLow()
        {
            int n = 0, bare = 0; float soilAt = 0f, rockAt = 0f, low = 1e9f, high = -1e9f; for (int j = 0; j < 200; j++) for (int i = 0; i < 200; i++) { var s = Svaberg.At(75000 + i * 1.3, 120000 + j * 1.3, Rock()); n++; low = Mathf.Min(low, s.surface); high = Mathf.Max(high, s.surface); if (s.soil < 0.03f) { bare++; rockAt += s.surface; } else soilAt += s.Rock; Assert.GreaterOrEqual(s.soil, 0f); }
            Assert.That(bare / (float)n, Is.InRange(0.6f, 0.95f)); Assert.Less(soilAt / (n - bare), rockAt / bare - 0.5f, "soil lies in what is low"); Assert.Greater(low, -5f); Assert.Less(high, 8f);
        }
        [Test] public void SvabergEndsWhereTheSeaNeverWasAndWavesTakeTheSoil()
        {
            float dry = 0f, wet = 0f; for (int i = 0; i < 4000; i++) { double x = 75000 + i % 64 * 3.1, z = 120000 + i / 64 * 3.1; var none = Svaberg.At(x, z, Rock(washed: 0f)); Assert.AreEqual(0f, none.surface); Assert.AreEqual(0f, none.soil); dry += Svaberg.At(x, z, Rock()).soil; var s = Svaberg.At(x, z, Rock(height: -1f)); wet += s.soil * (1f - s.gravel); Assert.Greater(Svaberg.At(x, z, Rock(clay: 1f)).soil, Svaberg.At(x, z, Rock()).soil - 1e-4f); }
            Assert.Less(wet, 0.25f * dry);
        }
        [Test] public void SvabergKeepsItsFormEdgeToEdge()      // the same where two patches meet, whatever the size of their cells
        {
            var m = Shore(5f); float Land(double x, double z) => m.world.Height(x, z); Color32 Grey(SiteConditions c) => new Color32(90, 90, 90, 255); var a = new SvabergPatch(m, Land, Grey, 400, 400, 32f, 0.5f); var b = new SvabergPatch(m, Land, Grey, 432, 400, 32f, 0.25f); Assert.Greater(a.Most, 0.5f); for (int j = 0; j < a.n; j++) Assert.AreEqual(a.height[j * a.n + a.n - 1], b.height[2 * j * b.n], 2e-3f); foreach (float h in a.height) Assert.IsFalse(float.IsNaN(h));
        }
        // ---- coasts and islands: land in the east, sea in the west
        static void Coast(float atSea, float behind, out WorldData world, out SiteWater water, out Climate climate, float islands = 0f, IslandStamp stamp = null, byte volcanism = 0)
        {
            float H(int x, int z) => x < 20 ? -2f - 3f * (20 - x) : 1f + behind * (x - 19) / 20f; world = World(H, 0.4f, volcanism); water = Water(H, (x, z) => (byte)(x < 20 ? 1 : 0)); climate = new Climate { atSea = atSea }; var p = new SiteParams { shores = 1f, islands = islands }; Shores.Add(ref world, water, climate, p); Islands.Add(ref world, ref water, climate, p, stamp == null ? null : new[] { stamp });
        }
        static Vector4 Kinds(WorldData w) => w.ShoreAt(20 * C + 10, 15 * C).kinds;
        [Test] public void EachCoastHasTheShoreThatSuitsIt()
        {
            Coast(16f, 8f, out var w, out _, out _); var k = Kinds(w); Assert.Greater(k.x, 0.5f, "low land, mild: a beach"); Assert.AreEqual(0f, k.y, 0.05f); Coast(16f, 400f, out w, out _, out _); Assert.Greater(Kinds(w).y, 0.5f, "high land: a cliff");
            Coast(3f, 8f, out w, out _, out _); k = Kinds(w); Assert.AreEqual(0f, k.x + k.y + k.z + k.w, 1e-4f, "where the ice was it is svaberg");
        }
        [Test] public void AShoreHasNoHolesAndEndsInTheGroundOfTheWorld()
        {
            foreach (float behind in new[] { 8f, 400f })
            {
                Coast(16f, behind, out var w, out _, out _); var plain = World((x, z) => x < 20 ? -2f - 3f * (20 - x) : 1f + behind * (x - 19) / 20f, 0.4f); double z0 = 15 * C; Assert.AreEqual(plain.Height(38 * C, z0), w.Height(38 * C, z0), 0.01f, "far inland"); int sea = 0, land = 0;
                for (double x = 10 * C; x < 38 * C; x += 0.5) { float h = w.Height(x, z0); Assert.IsFalse(float.IsNaN(h) || h < -80f || h > 470f, $"{x}: {h}"); if (h < 0f) sea++; else land++; } Assert.Greater(sea, 500); Assert.Greater(land, 500);
            }
        }
        [Test] public void WhereAShoreFadesOutTheGroundIsStillThere()      // between ice and shore there is a trace of every kind
        {
            foreach (float t in new[] { 7.05f, 7.1f, 7.15f, 7.2f, 7.3f, 7.5f, 8f }) { Coast(t, 40f, out var w, out _, out _, volcanism: 110); for (double x = 14 * C; x < 26 * C; x += 11.0) for (double z = 2 * C; z < 28 * C; z += 95.0) Assert.IsFalse(float.IsNaN(w.Height(x, z)) || float.IsInfinity(w.Height(x, z)), $"{t} deg, {x}, {z}"); }
        }
        [Test] public void AShoreIsTheSameAtAnyDetailOfTheGround() { Coast(16f, 8f, out var w, out _, out _); for (double x = 17 * C; x < 23 * C; x += 7.3) { var a = w.ShoreAt(x, 900); Assert.AreEqual(a.offshore, w.ShoreAt(x, 900).offshore); Assert.That(a.sand + a.rock + a.coral, Is.InRange(0f, 1.001f)); } }

        static byte[] Dome(int n)      // a round island 20 m high
        {
            var m = new MemoryStream(); var b = new BinaryWriter(m); b.Write(new[] { (byte)'I', (byte)'S', (byte)'L', (byte)'1' }); b.Write(n); b.Write(n); b.Write(10f); for (int z = 0; z < n; z++) for (int x = 0; x < n; x++) { float d = 10f * Mathf.Sqrt((x - n / 2) * (x - n / 2) + (z - n / 2) * (z - n / 2)); b.Write((ushort)((Mathf.Max(-650f, 20f - 0.1f * d) + 700f) * 50f)); } b.Flush(); return m.ToArray();
        }
        [Test] public void ARealIslandStandsInTheSea()
        {
            Assert.IsNull(IslandStamp.Load(null)); Assert.IsNull(IslandStamp.Load(new byte[40])); var s = IslandStamp.Load(Dome(101)); s.at = new Vector2(0.25f, 0.5f); s.size = 1f; s.tall = 1f; s.ice = Vector2.up; Coast(3f, 8f, out var w, out var water, out var climate, 0f, s); double cx = 10 * C, cz = 15 * C;
            Assert.AreEqual(20f, w.Height(cx, cz), 1f); Assert.Less(w.Height(cx, cz + 300), 0f); var steepest = new float[GroundMix.Count]; for (int i = 0; i < steepest.Length; i++) steepest[i] = 60f; var m = new SiteModel(w, water, climate, SoilTraits.FirstGuesses(), steepest, P);
            var c = m.At(cx, cz); Assert.IsFalse(c.water); Assert.Greater(c.toSea, 60f); Assert.Greater(c.raised.washed, 0.5f); Assert.AreEqual(Vector2.up, c.raised.ice); Assert.IsTrue(m.At(cx, cz + 300).water);
        }
        [Test] public void SkerriesLieOffColdCoastsOnly()
        {
            int Dry(float atSea) { Coast(atSea, 8f, out var w, out _, out _, 1f); int n = 0; for (double x = 2 * C; x < 18 * C; x += 20) for (double z = C; z < 29 * C; z += 20) if (w.Height(x, z) > 0f) n++; return n; } Assert.Greater(Dry(3f), 20); Assert.AreEqual(0, Dry(18f));
        }

        [Test] public void CracksCoverLittleAndHaveSoftEdges()
        {
            int n = 0; float last = RaisedLand.Crack(100000, 50000, 36f); for (int i = 1; i < 40000; i++) { float c = RaisedLand.Crack(100000 + i * 0.5, 50000 + i * 0.31, 36f); Assert.Less(Mathf.Abs(c - last), 0.6f); last = c; if (c > 0.5f) n++; } Assert.That(n / 40000f, Is.InRange(0.08f, 0.35f));
        }

        [Test] public void NothingJumps()       // plants are placed by these numbers: a jump is a line in the forest
        {
            float Hills(int x, int z) => 60f + 40f * Mathf.Sin(x * 0.5f) * Mathf.Cos(z * 0.4f) - 1.5f * x; var m = Model(Hills, 0.3f, (x, z) => (byte)(x == 20 ? 4 : z == 2 ? 4 : 0)); var a = m.At(600.0, 1000.0);
            for (double x = 600.0; x < 2600.0; x += 1.0) { var b = m.At(x, 1000.0 + 0.3 * (x - 600.0)); Assert.Less(Mathf.Abs(b.moisture - a.moisture), 0.06f, "moisture at " + x); Assert.Less(Mathf.Abs(b.richness - a.richness), 0.06f, "richness at " + x); Assert.Less(Mathf.Abs(b.soilDepth - a.soilDepth), 0.25f, "depth at " + x); a = b; }
        }

        [Test] public void TheSamePlaceAlwaysAnswersTheSame()
        {
            var m = Model((x, z) => 60f + x, 0.4f); var a = m.At(1234.5, 987.6); m.At(300.0, 300.0); Assert.AreEqual(a, m.At(1234.5, 987.6)); Assert.AreEqual(a, Model((x, z) => 60f + x, 0.4f).At(1234.5, 987.6));
        }

        [Test] public void AWrongWaterFileIsRefused()
        {
            Assert.IsNull(SiteWater.Load(null)); Assert.IsNull(SiteWater.Load(new byte[40])); Assert.IsNull(WorldData.Load(new byte[10], true)); Assert.Throws<ArgumentException>(() => new SiteModel(World((x, z) => 1f, 0.3f), new SiteWater(10, 10, C, Low, High, new byte[100], new ushort[100], new byte[100]), new Climate(), SoilTraits.FirstGuesses(), new float[GroundMix.Count], P));
        }
    }
}
