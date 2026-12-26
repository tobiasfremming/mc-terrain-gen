using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The storm's wind goes by the weather that is shown: over a map where it pours, a dry day set by hand is calm.
    public class WindStormByHandTests
    {
        static readonly WindStormSettings S = new WindStormSettings();
        static WeatherMap Pouring()
        {
            var m = new WeatherMap(8, 8);
            for (int i = 0; i < 64; i++) { m.rain[i] = 0.9f; m.cover[i] = 0.95f; m.temperature[i] = 15f; m.thunder[i] = 0f; }
            return m;
        }
        static SkyHandWeather Hand(float cover, float storm, float rain, float snow) => new SkyHandWeather { cover = cover, storm = storm, rain = rain, snow = snow, fog = -1f, dust = -1f };
        static float Share(SkyHandWeather h)
        {
            WindStorm.Clear();
            try { WindStorm.Take(h); return Now(); } finally { WindStorm.Clear(); }
        }
        static float Now() { var m = Pouring(); return WindStorm.Of(m, m.At(new Vector2(0.5f, 0.5f)), 0f, Vector3.zero, S).share; }

        [Test]
        public void ADryDayByHand_IsCalm_TheWorldsOwnIsNot()
        {
            Assert.Greater(Share(Hand(-1f, -1f, -1f, -1f)), 0.9f, "the world's weather: it pours");
            Assert.AreEqual(0f, Share(Hand(0.45f, 0f, -1f, -1f)), 1e-4f, "day clouds: cover and storm by hand, rain left at -1");
            Assert.AreEqual(0f, Share(Hand(0f, 0f, -1f, -1f)), 1e-4f, "clear");
            Assert.Greater(Share(Hand(0.95f, 0f, -1f, -1f)), 0.9f, "a closed cover by hand rains in the picture too");
            Assert.Greater(Share(Hand(0.7f, 1f, -1f, -1f)), 0.9f, "thunder");
            Assert.Greater(Share(Hand(-1f, -1f, 0.9f, -1f)), 0.9f, "rain");
        }

        [Test]
        public void FromTheWorldToADryDay_IsOneTurn()
        {
            WindStorm.Clear();
            try
            {
                int n = WindStorm.Turns; WindStorm.Take(Hand(-1f, -1f, -1f, -1f)); Assert.AreEqual(n, WindStorm.Turns, "the first look is no change"); Assert.Greater(Now(), 0.9f);
                for (int i = 0; i < 3; i++) WindStorm.Take(Hand(0.45f, 0f, -1f, -1f)); Assert.AreEqual(n + 1, WindStorm.Turns); Assert.AreEqual(0f, Now(), 1e-4f);      // how it gets there: WindTurnTests
                var sand = Hand(0.45f, 0f, -1f, -1f); sand.dust = 1f; sand.fog = 0.5f; WindStorm.Take(sand); Assert.AreEqual(n + 1, WindStorm.Turns, "sand and fog are not of it");
            }
            finally { WindStorm.Clear(); }
        }
    }
}
