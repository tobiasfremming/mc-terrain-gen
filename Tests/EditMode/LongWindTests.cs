using System;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The wind of the years as plants ask for it (WindModel.LongTerm): how strong, from where, how steady, and what small ground makes of it. Unity-free: also Tools~/WindHarness
    public class LongWindTests
    {
        sealed class Terrain : IWindTerrain { public Func<double, double, float> f; public float Height(double mx, double mz, float filter) => f(mx, mz); }

        // All land; the pressure falls from one side to the other, so the wind blows one way. slope 0: no wind but the storms, from everywhere
        static WindMapData Map(float slope)
        {
            const int w = 160, h = 90; float[] All(float v) { var a = new float[w * h]; for (int i = 0; i < a.Length; i++) a[i] = v; return a; }
            var m = new WindMapData { width = w, height = h, seaLevel = 0.67f, worldScale = 1.75f, maxCoastDistance = 0.35f, settingsHash = 7, elevation = All(0.69f), coast = All(1f), pressure = All(0.5f), temperature = All(0.5f), precipitation = All(0.4f), vapour = All(0.5f) };
            for (int c = 0; c < m.pressure.Length; c++) m.pressure[c] += slope * ((c % w) / (float)w - 0.5f); return m;
        }

        static (WindModel m, double x, double z) Model(Func<double, double, float> f, float slope = 0.8f, float relief = 5f)
        {
            var p = new WindParams { reliefWind = relief }; var map = Map(slope); var a = new WindModel(map, p); double s = a.local.Spacing, x = Math.Round(a.frame.WidthM * 0.5 / s) * s, z = Math.Round(a.frame.HeightM * 0.7 / s) * s;
            return (new WindModel(map, p, new Terrain { f = (u, v) => f(u - x, v - z) }), x, z);
        }
        static float Ridge(double a) => 40f * (float)Math.Exp(-a * a / (150.0 * 150.0));

        [Test] public void OnOpenGroundItPushesTheWayTheWindBlows()
        {
            var (m, x, z) = Model((a, b) => 0f); var l = m.LongTerm(x, z); var uv = m.frame.UV(x, z); var w = Vector2.zero; for (int k = 0; k < 4; k++) w += m.SeasonWind(k)[(int)(uv.y * m.world.h) * m.world.w + (int)(uv.x * m.world.w)];
            Assert.Greater(w.magnitude, 1f, "the test's wind"); Assert.Greater(Vector2.Dot(l.toward.normalized, w.normalized), 0.98f, $"{l.toward} / {w}"); Assert.Greater(l.Steady, 0.3f); Assert.LessOrEqual(l.Steady, 1f); Assert.Greater(l.strong, l.mean);
            Assert.AreEqual(Mathf.Atan2(l.toward.y, l.toward.x) * Mathf.Rad2Deg, l.Degrees, 1e-4f);
        }

        [Test] public void WindFromEverywhereHasNoDirection() { var (m, x, z) = Model((a, b) => 0f, 0f); var (n, _, _) = Model((a, b) => 0f); Assert.Less(m.LongTerm(x, z).Steady, 0.5f * n.LongTerm(x, z).Steady); }

        [Test] public void ARidgeCatchesMoreAndAClosedHollowLess()     // a long valley is open to the wind along it
        {
            float At(Func<double, double, float> f) { var (m, x, z) = Model(f); return m.LongTerm(x, z).strong; } float Hill(double a, double b) => Ridge(Math.Sqrt(a * a + b * b));
            float open = At((a, b) => 0f), ridge = At((a, b) => Ridge(a)), hollow = At((a, b) => 40f - Hill(a, b)); Assert.Greater(ridge, 1.1f * open, $"ridge {ridge}, open {open}"); Assert.Less(hollow, 0.75f * open, $"hollow {hollow}, open {open}"); Assert.Greater(ridge, 1.6f * hollow, $"ridge {ridge}, hollow {hollow}");
        }

        [Test] public void TheSideTheWindHitsIsWindierThanTheLee()
        {
            var (m, x, z) = Model((a, b) => Ridge(Math.Sqrt(a * a + b * b))); var d = m.LongTerm(x + 1500.0, z).toward.normalized * 130f; float hit = m.LongTerm(x - d.x, z - d.y).strong, lee = m.LongTerm(x + d.x, z + d.y).strong; Assert.Greater(hit, 1.25f * lee, $"hit {hit}, lee {lee}");
        }

        [Test] public void ACliffStaysWithinTheRange()
        {
            var (m, x, z) = Model((a, b) => a > 0 ? 300f : 0f); var (n, _, _) = Model((a, b) => a > 0 ? 300f : 0f, relief: 0f); for (int i = -6; i <= 6; i++) { float r = m.LongTerm(x + i * 64.0, z).strong / n.LongTerm(x + i * 64.0, z).strong; Assert.IsTrue(r > 0.35f && r < 1.65f, $"{i}: {r}"); }
        }

        static float Blows(WindModel m, double x, double z, Vector2 wind, float up) { var s = m.NewState(); for (int i = 0; i < s.wind.Length; i++) s.wind[i] = wind; return m.Sample(s, x, z, up, true, WindTerms.TerrainFlow | WindTerms.Shelter).Speed; }

        [Test] public void TheWindThatBlowsAgreesWithIt()       // grass, sand and snow feel what the trees grew in
        {
            var wind = new Vector2(8f, 0f); var (flat, x, z) = Model((a, b) => 0f); var ridge = Model((a, b) => Ridge(a)).m; var hollow = Model((a, b) => 40f - Ridge(Math.Sqrt(a * a + b * b))).m; float open = Blows(flat, x, z, wind, 2f), top = Blows(ridge, x, z, wind, 2f), low = Blows(hollow, x, z, wind, 2f);
            Assert.Greater(top, 1.15f * open, $"{top} / {open}"); Assert.Less(low, 0.75f * open, $"{low} / {open}"); Assert.AreEqual(1f, Blows(ridge, x, z, wind, 3000f) / Blows(flat, x, z, wind, 3000f), 0.03f, "high up the ground is not felt");
        }

        [Test] public void Numbers_ForTheRecord()
        {
            var flat = Model((a, b) => 0f); var sb = new System.Text.StringBuilder("NUMBERS\n"); foreach (float h in new[] { 10f, 40f, 100f }) { float k = h / 40f; var ridge = Model((a, b) => k * Ridge(a)).m; var hollow = Model((a, b) => h - k * Ridge(Math.Sqrt(a * a + b * b))).m; var r0 = Model((a, b) => k * Ridge(a), relief: 0f).m; var h0 = Model((a, b) => h - k * Ridge(Math.Sqrt(a * a + b * b)), relief: 0f).m;
                foreach (float v in new[] { 3f, 10f, 25f }) { var w = new Vector2(v, 0f); float o = Blows(flat.m, flat.x, flat.z, w, 2f); sb.AppendLine($"{h} m high, {v} m/s aloft, open {o:0.0}: ridge x{Blows(ridge, flat.x, flat.z, w, 2f) / o:0.00} (was {Blows(r0, flat.x, flat.z, w, 2f) / o:0.00}), hollow x{Blows(hollow, flat.x, flat.z, w, 2f) / o:0.00} (was {Blows(h0, flat.x, flat.z, w, 2f) / o:0.00})"); } }
            Console.WriteLine(sb);
        }

        [Test] public void AStormStaysAStorm()       // a ridge adds a few m/s at most
        {
            var wind = new Vector2(25f, 0f); var on = Model((a, b) => Ridge(a)); var off = Model((a, b) => Ridge(a), relief: 0f); float a1 = Blows(on.m, on.x, on.z, wind, 2f), a0 = Blows(off.m, on.x, on.z, wind, 2f); Assert.Greater(a1, a0); Assert.Less(a1 - a0, 6.01f);
        }

        [Test] public void ShelterIsNotCountedTwice()
        {
            var wind = new Vector2(8f, 0f); var pit = Model((a, b) => a * a + b * b < 120.0 * 120.0 ? 0f : 200f); var flat = Model((a, b) => 0f); float at = Blows(pit.m, pit.x, pit.z, wind, 2f), open = Blows(flat.m, pit.x, pit.z, wind, 2f); Assert.Greater(at, 0.15f * open, $"{at} / {open}"); Assert.Less(at, 0.6f * open);
        }

        [Test] public void TheOldQuestionGetsTheSameAnswer() { var (m, x, z) = Model((a, b) => Ridge(a)); for (int i = 0; i < 5; i++) { var l = m.LongTerm(x + 90 * i, z); var o = m.LongTermWind(x + 90 * i, z); Assert.IsTrue(o.x == l.strong && o.y == l.mean); } }
    }
}
