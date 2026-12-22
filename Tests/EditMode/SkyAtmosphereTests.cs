using System;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The sky's sun, moon, clock and CPU air (Scripts/Sky/SkyCelestial.cs, SkyAtmosphere.cs). The GPU tables are compared with the prototype by
    // Tools~/SkyHarness.
    public class SkyAtmosphereTests
    {
        [Test]
        public void AFastClock_JumpsOnce()
        {
            int before = 1000;
            Assert.IsFalse(SkyCelestial.Leap(false, ref before));
            Assert.IsTrue(SkyCelestial.Leap(true, ref before), "a jump");
            for (int i = 0; i < 5; i++) Assert.IsFalse(SkyCelestial.Leap(true, ref before), "a clock that runs so fast in every frame");
            Assert.IsFalse(SkyCelestial.Leap(false, ref before));
            Assert.IsFalse(SkyCelestial.Leap(true, ref before), "one slower frame between");
            for (int i = 0; i < 40; i++) Assert.IsFalse(SkyCelestial.Leap(false, ref before));
            Assert.IsTrue(SkyCelestial.Leap(true, ref before));
        }

        static float Height(double day, double hour, double lat) => Mathf.Asin(SkyCelestial.ToSun(SkyCelestial.At(day, hour, lat)).y) * Mathf.Rad2Deg;

        // Noon height = 90 - |latitude - declination|, midnight height = |latitude + declination| - 90; day 172 is midsummer (23.44), 355 midwinter.
        [TestCase(172, 12, 59.9139, 53.5)]
        [TestCase(355, 12, 59.9139, 6.65)]
        [TestCase(79, 12.12, 0, 90)]       // the sundial is 7 minutes late in March
        [TestCase(172, 0, 80, 13.44)]      // midnight sun
        [TestCase(355, 12, 80, -13.44)]    // polar night
        [TestCase(355, 12, -59.9139, 53.5)]
        public void SunHeight(double day, double hour, double lat, double degrees) => Assert.AreEqual(degrees, Height(day, hour, lat), 1.0);

        [Test]
        public void SunRisesInTheEastAndIsSouthAtNoon()
        {
            Assert.Greater(SkyCelestial.ToSun(SkyCelestial.At(79, 7, 50)).x, 0.8f);
            Assert.Less(SkyCelestial.ToSun(SkyCelestial.At(79, 17, 50)).x, -0.8f);
            Assert.Less(SkyCelestial.ToSun(SkyCelestial.At(79, 12, 50)).z, -0.7f);
        }

        // 2026: new moon 19 March (01:23 UTC), full moon 3 March (11:38 UTC, an eclipse).
        [Test]
        public void MoonPhase()
        {
            float Lit(double day, double hour) { var m = SkyCelestial.At(day, hour, 0); return SkyCelestial.MoonLit(SkyCelestial.ToSun(m), SkyCelestial.ToMoon(m)); }
            Assert.Less(Lit(78, 1.4), 0.01f);
            Assert.Greater(Lit(62, 11.6), 0.99f);
            Assert.AreEqual(0.5f, Lit(70, 9.6), 0.06f);   // last quarter, 11 March
        }

        // The world's clock: hour 12 is noon, the year starts at the spring equinox and a quarter of it later the north has midsummer (WindWorldLayer.Season).
        [Test]
        public void WorldClock()
        {
            const double day = 1440, year = 48;
            var noon = SkyCelestial.FromClock(12.5 * day, day, year, 59.9139);
            Assert.AreEqual(12.0, noon.utcHour, 1e-6);
            Assert.AreEqual(53.5f, Mathf.Asin(SkyCelestial.ToSun(noon).y) * Mathf.Rad2Deg, 1f);
            // no step at midnight or at the end of the year
            foreach (double at in new[] { 3.0 * day, year * day })
            {
                Vector3 a = SkyCelestial.ToSun(SkyCelestial.FromClock(at - 0.01, day, year, 40)), b = SkyCelestial.ToSun(SkyCelestial.FromClock(at + 0.01, day, year, 40));
                Assert.Less((a - b).magnitude, 2e-4f);
            }
            Assert.IsFalse(SkyCelestial.ClockJumped(0.016, day));
            Assert.IsTrue(SkyCelestial.ClockJumped(-1, day));
            Assert.IsTrue(SkyCelestial.ClockJumped(100, day));
        }

        // The one light goes from the sun to the moon and back only while it gives nothing.
        [Test]
        public void SunHandsOverToMoonWithoutAStep()
        {
            var s = new SkyAtmosphereSettings();
            var air = new SkyAirTable(SkyAtmosphere.AirA(s), SkyAtmosphere.AirB(s));
            Vector3 last = Vector3.zero; bool lastSun = true; float noon = air.SunT(0.002f, 0.866f).y * 6.366f;
            for (float y = 0.03f; y > -0.15f; y -= 0.0002f)
            {
                bool sun = SkyCelestial.PickLight(air.SunT(0.002f, SkyCelestial.Apparent(y)) * 6.366f, s.moonlight, y, out Vector3 l);
                if (sun != lastSun) Assert.AreEqual(0f, l.magnitude + last.magnitude, 1e-6f);
                else if (y < 0.0298f) Assert.Less((l - last).magnitude, 0.02f * noon);
                last = l; lastSun = sun;
            }
            Assert.IsFalse(lastSun);
            Assert.AreEqual(s.moonlight.y, last.y, 1e-7f);
        }

        // An even sky lights every surface with its own brightness.
        [Test]
        public void AmbientOfAnEvenSky()
        {
            var sh = new Vector3[9];
            const int n = 4000;
            for (int i = 0; i < n; i++)
            {
                float y = 1f - 2f * (i + 0.5f) / n, r = Mathf.Sqrt(1f - y * y), a = 2.39996323f * i;
                SkyAirTable.Add(sh, new Vector3(r * Mathf.Cos(a), y, r * Mathf.Sin(a)), Vector3.one * (4f * Mathf.PI / n));
            }
            foreach (var d in new[] { Vector3.up, Vector3.right, Vector3.back, new Vector3(0.6f, -0.48f, 0.64f) }) Assert.AreEqual(1f, SkyAirTable.Eval(sh, d).x, 0.01f);
        }

        [Test]
        public void NoNaNAnywhere()
        {
            var s = new SkyAtmosphereSettings();
            var air = new SkyAirTable(SkyAtmosphere.AirA(s), SkyAtmosphere.AirB(s)).Finish();
            var sh = new Vector3[9];
            foreach (float h in new[] { 0.002f, 1f, 20f, 100f })
                foreach (float y in new[] { 1f, 0.3f, 0f, SkyAirTable.Horizon(h), -0.1f, -1f })
                {
                    var sun = new Vector3(Mathf.Sqrt(1f - y * y), y, 0f);
                    air.Ambient(h, sun, -sun, 1f, sh);
                    Vector3 t = air.SunT(h, y);
                    Assert.IsTrue(t.x >= 0f && t.x <= 1f, "sun " + h + " " + y);
                    foreach (var c in sh) Assert.IsTrue(!float.IsNaN(c.sqrMagnitude) && !float.IsInfinity(c.sqrMagnitude), "ambient " + h + " " + y);
                    if (h < 4f) Assert.GreaterOrEqual(SkyAirTable.Eval(sh, Vector3.up).y, 0f);   // the scene's light is never taken higher up
                }
            foreach (double lat in new[] { 90.0, -90.0, 0.0 })
                for (int k = 0; k < 24; k++)
                {
                    var m = SkyCelestial.At(172, k, lat);
                    Assert.AreEqual(1f, SkyCelestial.ToSun(m).magnitude, 1e-4f);
                    Assert.AreEqual(1f, SkyCelestial.ToMoon(m).magnitude, 1e-4f);
                }
            Assert.IsFalse(float.IsNaN(SkyAirTable.NoonScale(s)));
        }
    }
}
