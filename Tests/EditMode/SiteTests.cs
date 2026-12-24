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
        sealed class Climate : ISiteClimate
        {
            public float atSea = 12f, swing = 8f, latitude = 0.4f; public LongWind wind = new LongWind { strong = 9f, mean = 5f, toward = Vector2.right };
            public void Temperature(double x, double z, out float m, out float s) { m = atSea; s = swing; } public float Latitude(double z) => latitude; public LongWind Wind(double x, double z) => wind;
        }
        const int W = 40, H = 30; const float C = 75f, Low = -100f, High = 3000f;
        static WorldData World(Func<int, int, float> height, float rain)
        {
            int n = W * H; var m = new MemoryStream(); var b = new BinaryWriter(m); b.Write(new[] { (byte)'W', (byte)'L', (byte)'D', (byte)'1' }); b.Write(W); b.Write(H); b.Write(C); b.Write(Low); b.Write(High); b.Write(0);
            for (int z = 0; z < H; z++) for (int x = 0; x < W; x++) b.Write((ushort)((height(x, z) - Low) / (High - Low) * 65535f)); for (int i = 0; i < n; i++) { b.Write((byte)(rain * 255f)); b.Write((byte)128); b.Write((ushort)0); } for (int i = 0; i < n; i++) b.Write(0); b.Flush(); return WorldData.Load(m.ToArray(), true);
        }
        static SiteWater Water(Func<int, int, float> height, Func<int, int, byte> kind)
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
