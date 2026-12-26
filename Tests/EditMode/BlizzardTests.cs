using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The snowstorm: the sandstorm's own storm with snow in it (SkyDust.cs), and when the world's weather makes one (BlizzardWeather.cs).
    public class BlizzardTests
    {
        static DustStorm Called(bool snow, float strength = 0.6f, float gap = 0f)
        {
            var s = new DustStorm(); Assert.IsTrue(s.Become(snow, 1f)); s.Call(strength, gap, Vector2.zero, Vector2.zero, Vector2.right); return s;
        }
        static void Run(DustStorm s, float seconds) { for (int i = 0; i < seconds * 60f; i++) s.Tick(1f / 60f, Vector2.zero); }

        [Test]
        public void SandIsWhatAStormIs_UnlessItIsToldOtherwise()
        {
            var s = new DustStorm(); Assert.IsFalse(s.Snow);
            s.Call(0.6f, 0f, Vector2.zero, Vector2.zero, Vector2.right); Run(s, 5f);
            Assert.AreEqual(0.42f * Mathf.Pow(0.6f, 3.2f), s.Sigma, 1e-4f); Assert.IsFalse(s.Snow);
        }

        [Test]
        public void TheOtherKindComesOnlyWhenTheOldOneIsGone([Values(false, true)] bool from)
        {
            var s = Called(from); Run(s, 40f); Assert.Greater(s.Strength, 0.55f); Assert.Greater(s.Haze, 0.1f);
            int n = 0; float last = s.Strength;
            while (!s.Become(!from, 1f / 120f))
            {
                Assert.AreEqual(from, s.Snow, "it turned while there was some of the old one"); Assert.LessOrEqual(s.Strength, last + 1e-5f); last = s.Strength;
                s.Tick(1f / 60f, Vector2.zero); Assert.Less(++n, 130, "it takes some 2 s");
            }
            Assert.AreEqual(!from, s.Snow); Assert.IsFalse(s.Any); Assert.IsFalse(s.Called);
            s.Call(0.6f, 0f, Vector2.zero, Vector2.zero, Vector2.right); Run(s, 4f); Assert.Greater(s.Strength, 0.55f); Assert.AreEqual(!from, s.Snow);
        }

        [Test]
        public void ASnowstormIsThereAsFastAsASandstorm([Values(0f, 350f, 4500f)] float gap)
        {
            var snow = Called(true, 0.6f, gap); var sand = Called(false, 0.6f, gap);
            for (int i = 0; i < 60 * 60; i++) { snow.Tick(1f / 60f, Vector2.zero); sand.Tick(1f / 60f, Vector2.zero); Assert.AreEqual(sand.Front, snow.Front); Assert.AreEqual(sand.Cover, snow.Cover); }
            Assert.Greater(snow.Cover, 0.99f);
        }

        [Test]
        public void OneSeesSomeTensOfMetresInIt()
        {
            var s = Called(true); Run(s, 60f); Assert.That(3f / s.Sigma, Is.InRange(25f, 70f)); s = Called(true, 1f); Run(s, 60f); Assert.That(3f / s.Sigma, Is.InRange(8f, 25f));
        }

        [Test]
        public void AStormBeginsAndEndsWithNothing([Values(false, true)] bool snow, [Values(350f, 4500f)] float gap)
        {
            var s = Called(snow, 0.6f, gap); s.Tick(1f / 60f, Vector2.zero); Assert.Less(s.Sigma, 1e-7f); float last = s.Sigma;
            for (int i = 0; i < 180; i++) { s.Tick(1f / 60f, Vector2.zero); Assert.GreaterOrEqual(s.Sigma, last - 1e-7f); Assert.Less(s.Sigma - last, 0.006f); last = s.Sigma; }
            Run(s, 60f); s.Call(0f, 0f, Vector2.zero, Vector2.zero, Vector2.right); last = s.Sigma; Assert.Greater(last, 0.01f);
            for (int i = 0; i < 3600 && s.Strength > 0f; i++) { s.Tick(1f / 60f, Vector2.zero); if (last > 0f && last < DustStorm.kLeast && s.Sigma == 0f) Assert.Less(last, 1e-6f, "gone in one step"); last = s.Sigma; }
            Assert.AreEqual(0f, s.Strength);
        }

        [Test]
        public void WithoutAStormNothingBlows()
        {
            var at = new Vector3(5f, 0f, 9f); if (SkyDust.AnyStrength > 0f) Assert.Ignore("a storm stands in the open scene");
            Assert.AreEqual(0f, SkyDust.Blizzard); Assert.AreEqual(0f, SkyDust.BlowsAt(at)); Assert.AreEqual(0f, SkyDust.AnyCover); Assert.AreEqual(0f, SkyDust.SnowAt(at)); Assert.AreEqual(1f, SkyDust.RainLeft(at));
        }

        [Test]
        public void ByHand_OnlyTheWorldMakesItsOwn()
        {
            var s = new SkyWeatherSettings(); Assert.Less(SkyHandWeather.Of(s).blizzard, 0f);
            s.choice = SkyWeatherSettings.Choice.Snow; Assert.AreEqual(0f, SkyHandWeather.Of(s).blizzard); Assert.AreEqual(0.7f, SkyHandWeather.Of(s).snow);
            s.overrideBlizzard = 0.8f; Assert.AreEqual(0.8f, SkyHandWeather.Of(s).blizzard);
        }

        [Test]
        public void TheWorldsOwn_NeedsColdSnowAndWind()
        {
            Assert.Greater(BlizzardWeather.Much(0.7f, -8f, 20f, 1f), 0.8f);
            Assert.AreEqual(0f, BlizzardWeather.Much(0.7f, 1f, 20f, 1f)); Assert.AreEqual(0f, BlizzardWeather.Much(0.1f, -8f, 20f, 1f)); Assert.AreEqual(0f, BlizzardWeather.Much(0.7f, -8f, 6f, 1f)); Assert.AreEqual(0f, BlizzardWeather.Much(0.7f, -8f, 20f, 0f));
        }

        [Test]
        public void TheChance_IsRare_NeverJumps_AndIsTheSameAgain()
        {
            int some = 0, all = 0;
            for (int k = 0; k < 40; k++)
            {
                float last = -1f; double x = 13000.0 + 71000.0 * k, z = 9000.0 * k;
                for (double day = 100.0; day < 130.0; day += 0.01)
                {
                    float c = BlizzardWeather.Chance(day, x, z); Assert.That(c, Is.InRange(0f, 1f)); if (last >= 0f) Assert.Less(Mathf.Abs(c - last), 0.35f); last = c; all++; if (c > 0.3f) some++;
                }
                Assert.AreEqual(BlizzardWeather.Chance(111.1, x, z), BlizzardWeather.Chance(111.1, x, z));
            }
            Assert.That(some / (float)all, Is.InRange(0.02f, 0.25f));
        }
    }
}
