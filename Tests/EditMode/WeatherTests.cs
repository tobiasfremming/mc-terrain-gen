using System;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The world's weather (Scripts/WindSystem/Weather*.cs). Unity-free: also runs offline, Tools~/WindHarness. One seed.
    public class WeatherTests
    {
        // Land everywhere, dry in the west and wet in the east, flat, warm in the middle.
        static WindModel Model()
        {
            const int w = 160, h = 90;
            var m = new WindMapData
            {
                width = w, height = h, seaLevel = 0.67f, worldScale = 1.75f, maxCoastDistance = 0.35f, settingsHash = 7,
                elevation = new float[w * h], coast = new float[w * h], pressure = new float[w * h],
                temperature = new float[w * h], precipitation = new float[w * h], vapour = new float[w * h],
            };
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    float wet = WeatherRules.Smooth(0.35f, 0.65f, (i + 0.5f) / w), v = (j + 0.5f) / h; int c = j * w + i;
                    m.elevation[c] = 0.69f; m.coast[c] = 0.5f; m.pressure[c] = 0.5f + 0.2f * Mathf.Cos(9f * v);
                    m.temperature[c] = 0.85f - 1.2f * Mathf.Abs(v - 0.5f); m.precipitation[c] = Mathf.Lerp(0.06f, 0.55f, wet); m.vapour[c] = Mathf.Lerp(0.15f, 0.75f, wet);
                }
            return new WindModel(m, new WindParams());
        }

        [Test]
        public void DryLandStaysClear_WetLandGetsRainAndDryHours()
        {
            var m = Model(); var sim = new WeatherSim(m); var o = new WeatherMap(m.world.w, m.world.h);
            sim.Start(20 * m.p.DaySeconds, o);
            double dryRain = 0, wetRain = 0, dryClear = 0, wetClear = 0; int n = 0, steps = (int)(10 * m.p.DaySeconds / sim.step);
            for (int s = 0; s < steps; s++)
            {
                while (!sim.Work(o)) { }
                if (s % 5 != 0) continue;
                for (int j = o.h / 3; j < 2 * o.h / 3; j += 3)
                    for (int i = o.w / 20; i < o.w / 4; i += 3)
                    {
                        int a = j * o.w + i, b = j * o.w + o.w - 1 - i; n++;
                        if (o.rain[a] > 0.1f) dryRain++; if (o.rain[b] > 0.1f) wetRain++;
                        if (o.cover[a] < 0.45f) dryClear++; if (o.cover[b] < 0.45f) wetClear++;
                    }
            }
            Assert.Less(dryRain / n, 0.06, "hours of rain in the desert"); Assert.Greater(dryClear / n, 0.80, "clear hours in the desert");
            Assert.Greater(wetRain / n, 0.12, "hours of rain in the wet land"); Assert.Less(wetRain / n, 0.55, "it does not rain all the time");
            Assert.Greater(wetClear / n, 0.05, "clear hours in the wet land");
        }

        [Test]
        public void AfterAJumpOfTheClock_WeatherAtOnce_InRange_AndTheSameEveryTime()
        {
            var m = Model(); var a = new WeatherMap(m.world.w, m.world.h); var b = new WeatherMap(m.world.w, m.world.h);
            var run = new WeatherRun(m);
            foreach (double day in new[] { 3.3, 40.6, 11.5 })
            {
                double t = day * m.p.DaySeconds;
                run.Advance(t, a); new WeatherRun(m).Advance(t, b);
                float clear = 1f, thick = 0f;
                for (int c = 0; c < a.cover.Length; c++)
                {
                    Assert.AreEqual(b.cover[c], a.cover[c], "the same whatever was before"); Assert.AreEqual(b.temperature[c], a.temperature[c]);
                    foreach (var f in new[] { a.cover, a.rain, a.thunder, a.fog, a.wet, a.humidity, a.instability, a.dust, a.gust }) Assert.IsTrue(f[c] >= 0f && f[c] <= 1f, "0..1: " + f[c]);
                    Assert.IsTrue(a.temperature[c] > -80f && a.temperature[c] < 60f); Assert.IsTrue(a.snow[c] >= 0f);
                    clear = Mathf.Min(clear, a.cover[c]); thick = Mathf.Max(thick, a.cover[c]);
                }
                Assert.Less(clear, 0.1f); Assert.Greater(thick, 0.8f, "weather in the first moment");
            }
        }

        [Test]
        public void TheForecastComesTrue_AndNothingJumps()
        {
            var m = Model(); var now = new WeatherMap(m.world.w, m.world.h); var before = new WeatherMap(m.world.w, m.world.h); var run = new WeatherRun(m);
            double t = 5.2 * m.p.DaySeconds, x = 0.8 * m.frame.WidthM, z = 0.5 * m.frame.HeightM;
            run.Advance(t, now, 2000);
            var ahead = new WeatherPoint[6]; Assert.AreEqual(6, run.forecast.Read(x, z, t, ahead));
            int next = 0; float worst = 0f, off = 0f;
            for (; next < ahead.Length; t += 2.0)
            {
                before.CopyFrom(now); run.Advance(t, now);
                for (int c = 0; c < now.cover.Length; c += 7) worst = Mathf.Max(worst, Mathf.Abs(now.cover[c] - before.cover[c]));
                if (t < ahead[next].time) continue;
                var p = WeatherRules.Point(now, m.frame.UV(x, z), m.MapElevation(x, z), 0f, 5f);
                off = Mathf.Max(off, Mathf.Abs(p.cover - ahead[next].cover)); Assert.AreEqual(p.temperature, ahead[next].temperature, 2.5f); next++;
            }
            Assert.Less(off, 0.25f, "cover foretold and come"); Assert.Less(worst, 0.12f, "largest change of cover in two seconds");
        }

        [Test]
        public void Dust_OnlyFromDryLand_AndSwitchesOff_AndLeavesTheRestAsItWas()
        {
            WindModel With(float wind, float haboobs) { var from = Model(); var p = from.p.Clone(); p.dustWind = wind; p.haboobs = haboobs; return new WindModel(from.map, p); }
            var m = With(5f, 1f); var sim = new WeatherSim(m); var o = new WeatherMap(m.world.w, m.world.h); var none = new WeatherSim(With(500f, 0f)); var q = new WeatherMap(o.w, o.h);
            sim.Start(20 * m.p.DaySeconds, o); none.Start(20 * m.p.DaySeconds, q); float dry = 0f, off = 0f, wet = 0f; bool same = true;
            for (int s = 0; s < 150; s++)
            {
                while (!sim.Work(o)) { } while (!none.Work(q)) { }
                for (int c = 0; c < o.dust.Length; c++)
                {
                    if (m.weather.cells[c].dusty > 0.9f) dry = Mathf.Max(dry, o.dust[c]); if (c % o.w > 0.9f * o.w) wet = Mathf.Max(wet, o.dust[c]);
                    off = Mathf.Max(off, q.dust[c]); same &= o.thunder[c] == q.thunder[c] && o.rain[c] == q.rain[c] && o.cover[c] == q.cover[c] && o.gust[c] == q.gust[c];
                }
            }
            Assert.Greater(dry, 0.4f, "a storm over the desert"); Assert.Less(wet, 0.05f, "none over the wet land"); Assert.AreEqual(0f, off, "switched off"); Assert.IsTrue(same, "dust changes no rain and no thunder");
        }

        // Mild wood of the World scene, 20 January: little rain, but cool enough for an oak wood, two km from a desert. The wind brought a dust of 0.21 over it (one saw 350 m); under 0.1 nothing is drawn.
        [Test]
        public void Dust_IsNotRaisedOverAWood_AndSettlesThere()
        {
            Assert.Greater(WeatherClimate.Grown(0.19f, 7.1f, 12.3f), 0.9f, "Mild wood"); Assert.Less(WeatherClimate.Grown(0.14f, 7.5f, 12f), 0.05f, "the desert south of it"); Assert.Less(WeatherClimate.Grown(0.19f, 24f, 4f), 0.05f, "as much rain in the heat is a desert");
            // the west a desert, the east half with a little more rain, all of it cool
            const int w = 256, h = 143; float[] Of(Func<int, float> v) { var a = new float[w * h]; for (int c = 0; c < a.Length; c++) a[c] = v(c % w); return a; }
            var map = new WindMapData { width = w, height = h, seaLevel = 0.67f, worldScale = 1.75f, maxCoastDistance = 0.35f, settingsHash = 9, elevation = Of(x => 0.69f), coast = Of(x => 1f), pressure = Of(x => 0.5f + 0.1f * Mathf.Sin(x * 0.05f)),
                temperature = Of(x => 0.6f), precipitation = Of(x => x < w / 2 ? 0.10f : 0.21f), vapour = Of(x => 0.4f) };
            var p = new WindParams { dustWind = 4f }; var m = new WindModel(map, p); var sim = new WeatherSim(m); var o = new WeatherMap(m.world.w, m.world.h); sim.Start(10 * p.DaySeconds, o); float desert = 0f, wood = 0f, border = 0f; int woods = 0;
            for (int s = 0; s < 200; s++)
            {
                while (!sim.Work(o)) { }
                for (int c = 0; c < o.dust.Length; c++)
                {
                    int x = c % o.w; if (m.weather.cells[c].dusty > 0.95f) desert = Mathf.Max(desert, o.dust[c]); if (m.weather.cells[c].grown < 0.95f) continue;
                    if (x < o.w / 2 + 16) border = Mathf.Max(border, o.dust[c]); else { wood = Mathf.Max(wood, o.dust[c]); woods++; }
                }
            }
            Assert.Greater(desert, 0.6f, "the desert has its storms"); Assert.Greater(woods, 0); Assert.Greater(border, 0f, "a little drifts over the edge"); Assert.Less(wood, 0.1f, "8 km into the wood");
        }

        [Test]
        public void Dust_AHaboobNeedsThunder()
        {
            var from = Model(); var p = from.p.Clone(); p.dustWind = 500f; var m = new WindModel(from.map, p); var sim = new WeatherSim(m); var o = new WeatherMap(m.world.w, m.world.h);
            sim.Start(100 * m.p.DaySeconds, o); float dust = 0f, gust = 0f; bool before = true;
            for (int s = 0; s < 500; s++)
            {
                while (!sim.Work(o)) { }
                float now = 0f, storm = 0f; for (int c = 0; c < o.dust.Length; c++) { now = Mathf.Max(now, o.dust[c]); storm = Mathf.Max(storm, o.gust[c]); }
                gust = Mathf.Max(gust, storm); before &= now <= dust || gust > 0f; dust = Mathf.Max(dust, now);
            }
            Assert.IsTrue(before, "no dust before the first gust"); Assert.Greater(gust, 0.3f); Assert.Greater(dust, 0.05f, "a storm at the desert's edge raises some");
        }

        [Test]
        public void StormGust_BoundedAndGoneWithoutThunder()
        {
            var m = Model(); var s = m.NewState(); for (int i = 0; i < s.wind.Length; i++) s.wind[i] = new Vector2(8f, 3f); double x = 0.5 * m.frame.WidthM, z = 0.5 * m.frame.HeightM;
            float Speed(float height) => m.Sample(s, x, z, height).Speed;
            float bare = Speed(2f), high = Speed(3000f); s.weather = s.NewWeather(); Assert.AreEqual(bare, Speed(2f), "no thunder: the wind as it was");
            for (int i = 0; i < s.weather.gust.Length; i++) s.weather.gust[i] = 1f;
            float gusty = Speed(2f); Assert.Greater(gusty, bare + 0.5f * m.p.stormGust); Assert.LessOrEqual(gusty, bare + m.p.stormGust + 0.01f); Assert.AreEqual(high, Speed(3000f), 0.05f, "nothing high up");
        }

        [Test]
        public void HumidityDewPointCloudBaseAndSnow()
        {
            Assert.AreEqual(20f, WeatherRules.DewPoint(20f, 1f), 0.05f, "full air: fog");
            Assert.AreEqual(9.3f, WeatherRules.DewPoint(20f, 0.5f), 0.2f);
            Assert.AreEqual(1f, WeatherRules.SnowShare(-3f)); Assert.AreEqual(0f, WeatherRules.SnowShare(4f));
            Assert.AreEqual(WeatherKind.Storm, WeatherRules.Kind(0.8f, 0.8f, 0f, 0.8f, 0f)); Assert.AreEqual(WeatherKind.Snow, WeatherRules.Kind(0.9f, 0.5f, 1f, 0f, 0f));
            Assert.AreEqual(WeatherKind.Fog, WeatherRules.Kind(0.1f, 0f, 0f, 0f, 0.8f)); Assert.AreEqual(WeatherKind.Clear, WeatherRules.Kind(0.1f, 0f, 0f, 0f, 0f));
        }
    }
}
