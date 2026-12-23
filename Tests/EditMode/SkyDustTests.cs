using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Where a dust storm stands (DustStorm in Scripts/Sky/SkyDust.cs). Plain numbers, no scene.
    public class SkyDustTests
    {
        // A front at 'front' m along x, thick behind it.
        static void Weather(float front, float amount, float gust, float camera, float[] dust, float[] gusts)
        {
            for (int i = 0; i < DustStorm.Looks; i++)
            {
                float x = camera + DustStorm.Ahead - i * DustStorm.Step, k = Mathf.Clamp01((front - x) / 3000f + 0.3f);
                dust[i] = amount * k; gusts[i] = gust * k;
            }
        }

        [Test]
        public void AWallComesOverTheCamera_NeverJumps_AndLeavesHaze()
        {
            var s = new DustStorm(); var d = new float[DustStorm.Looks]; var g = new float[DustStorm.Looks]; const float dt = 0.1f;
            float last = 0f, strength = 0f, inside = 0f, most = 0f; bool wall = false; float seen = 0f;
            for (int k = 0; k < 9000; k++)
            {
                float t = k * dt, amount = t < 500f ? 0.7f : 0f;
                if (k % 3 == 0) { Weather(-18000f + 45f * t, amount, 0.6f, 0f, d, g); s.Read(d, g, Vector2.zero, Vector2.right, false); }
                s.Tick(dt, Vector2.zero);
                if (s.Wall) { if (wall) { Assert.GreaterOrEqual(s.Front, last); Assert.LessOrEqual(s.Front - last, 8.01f, "metres in a picture, " + s.Front + " after " + last + " at " + t); } else seen = s.Front; wall = true; last = s.Front; }
                Assert.LessOrEqual(Mathf.Abs(s.Strength - strength), 0.01f); if (wall && k > 100) Assert.LessOrEqual(Mathf.Abs(s.Inside - inside), 0.05f);
                strength = s.Strength; inside = s.Inside; most = Mathf.Max(most, s.Here);
            }
            Assert.IsTrue(wall); Assert.Less(seen, -5000f, "seen from kilometres off"); Assert.AreEqual(0.7f, most, 0.03f, "over the camera"); Assert.AreEqual(0f, s.Strength); Assert.IsFalse(s.Any, "all gone after some minutes");
        }

        // What falls out of the clouds is cut by 1 - Cover (SkyDust.RainLeft, SkyPrecip): never rain and thick dust at one place, and the rain comes back bit by bit.
        [Test]
        public void NoRainInThickDust_ByHandAndByItself([Values(0, 1)] int hand)
        {
            var s = new DustStorm(); var d = new float[DustStorm.Looks]; var g = new float[DustStorm.Looks]; const float dt = 0.1f; float last = 1f, least = 1f, thickest = 0f;
            for (int k = 0; k < 9000; k++)
            {
                float t = k * dt;
                if (hand == 1) s.ByHand(t < 300f ? 0.6f : 0f, Vector2.zero, Vector2.right);
                else if (k % 3 == 0) { Weather(-18000f + 45f * t, t < 500f ? 0.7f : 0f, 0.6f, 0f, d, g); s.Read(d, g, Vector2.zero, Vector2.right, false); }
                s.Tick(dt, Vector2.zero);
                float rain = 1f - s.Cover, sees = s.Front > 0f ? s.Sigma : 0f;      // it pours all the time
                if (sees > 0.02f) Assert.Less(rain, 0.02f, "rain where one sees less than 150 m, at " + t);
                Assert.LessOrEqual(Mathf.Abs(rain - last), 0.06f, "a jump at " + t); last = rain; least = Mathf.Min(least, rain); thickest = Mathf.Max(thickest, sees);
            }
            Assert.Greater(thickest, 0.05f); Assert.AreEqual(0f, least, 1e-3f); Assert.AreEqual(1f, last, 1e-3f, "it rains again after the storm");
        }

        [Test]
        public void TheVeilGrowsAsTheWallComes_AndNeverJumps()
        {
            var s = new DustStorm(); var d = new float[DustStorm.Looks]; var g = new float[DustStorm.Looks]; const float dt = 0.1f; float last = 0f, most = 0f;
            for (int k = 0; k < 9000; k++)
            {
                float t = k * dt; if (k % 3 == 0) { Weather(-18000f + 45f * t, t < 500f ? 0.7f : 0f, 0.6f, 0f, d, g); s.Read(d, g, Vector2.zero, Vector2.right, false); }
                s.Tick(dt, Vector2.zero); float v = s.Veil * (1f - s.Haze);
                if (s.Front < -4500f) Assert.AreEqual(0f, v, "the sky stays clear"); Assert.LessOrEqual(Mathf.Abs(v - last), 0.02f, "a jump at " + t); last = v; most = Mathf.Max(most, v);
            }
            Assert.Greater(most, 0.8f);
        }

        [Test]
        public void WindAloneMakesNoWall_AndNoDustIsNothing()
        {
            var s = new DustStorm(); var d = new float[DustStorm.Looks]; var g = new float[DustStorm.Looks];
            for (int k = 0; k < 100; k++) { s.Read(d, g, Vector2.zero, Vector2.up, false); s.Tick(0.1f, Vector2.zero); }
            Assert.IsFalse(s.Any); Assert.AreEqual(0f, s.Sigma);
            for (int k = 0; k < 900; k++) { Weather(-9000f + 45f * k * 0.1f + 9000f * Mathf.Min(1f, k / 300f), 0.6f, 0f, 0f, d, g); s.Read(d, g, Vector2.zero, Vector2.right, false); s.Tick(0.1f, Vector2.zero); Assert.IsFalse(s.Wall); }
            Assert.AreEqual(0.6f, s.Here, 0.02f); Assert.AreEqual(1f, s.Inside);
        }

        [Test]
        public void ByHand_TheWallArrives_AndGoesWhenTakenBack()
        {
            var s = new DustStorm(); float arrives = -1f;
            for (int k = 0; k < 3000; k++) { s.ByHand(0.6f, Vector2.zero, Vector2.right); s.Tick(0.05f, Vector2.zero); if (arrives < 0f && s.Inside > 0f) arrives = k * 0.05f; }
            Assert.AreEqual(83f, arrives, 3f); Assert.AreEqual(0.6f, s.Here, 0.01f);
            for (int k = 0; k < 400; k++) { s.ByHand(0f, Vector2.zero, Vector2.right); s.Tick(0.05f, Vector2.zero); }
            Assert.IsFalse(s.Stands); Assert.Greater(s.Haze, 0.3f, "haze stays a while");
            for (int k = 0; k < 4000; k++) { s.ByHand(0f, Vector2.zero, Vector2.right); s.Tick(0.05f, Vector2.zero); }
            Assert.IsFalse(s.Any);
            s.ByHand(0.5f, Vector2.zero, Vector2.up); Assert.IsTrue(s.Wall); Assert.AreEqual(-2500f, s.Front, 1f, "and again");
        }

        // from: 0 a clear sky, 1 a wall 2 km off, 2 in the middle of a storm. The slider of the lab is on or not
        [Test]
        public void Called_ItIsThereInTime_AndNothingJumps([Values(0, 1, 2)] int from, [Values(0f, 350f)] float gap, [Values(false, true)] bool slider)
        {
            var s = new DustStorm(); const float dt = 0.02f;
            if (from > 0) for (int k = 0; k < (from == 1 ? 800 : 6500); k++) { s.ByHand(0.6f, Vector2.zero, Vector2.right); s.Tick(dt, Vector2.zero); }
            s.Call(0.6f, gap, Vector2.zero, Vector2.zero, Vector2.right); float there = -1f, last = s.Strength, front = s.Front; bool wall = s.Wall && from > 0;
            for (int k = 0; k < 3000; k++)
            {
                if (slider) s.ByHand(0.6f, Vector2.zero, Vector2.right); s.Tick(dt, Vector2.zero);
                Assert.LessOrEqual(Mathf.Abs(s.Strength - last), 0.012f, "strength at " + k * dt); last = s.Strength;
                if (wall && s.Wall && s.Strength > 0.05f) Assert.LessOrEqual(Mathf.Abs(s.Front - front), 80f, "front at " + k * dt); front = s.Front; wall = s.Wall;
                if (there < 0f && s.Inside > 0f && s.Strength > 0.55f && (gap <= 0f || s.Wall && s.Front < 200f)) there = k * dt;
            }
            Assert.AreEqual(gap > 0f ? 11.7f : 2f, there, from == 0 ? 1.2f : 3.5f); Assert.AreEqual(0.6f, s.Here, 0.02f, "it stays");
            for (int k = 0; k < 4000; k++) { if (slider) s.ByHand(0f, Vector2.zero, Vector2.right); else s.Call(0f, 0f, Vector2.zero, Vector2.zero, Vector2.right); s.Tick(dt, Vector2.zero); }
            Assert.IsFalse(s.Called); Assert.IsFalse(s.Stands);
        }

        [Test]
        public void Called_ForAWhile_ThenTheWeatherHasItAgain()
        {
            var s = new DustStorm(); s.Call(0.8f, 0f, Vector2.zero, Vector2.zero, Vector2.up, 20f); float most = 0f;
            for (int k = 0; k < 900; k++) { s.Tick(0.05f, Vector2.zero); most = Mathf.Max(most, s.Here); }
            Assert.AreEqual(0.8f, most, 0.01f); Assert.IsFalse(s.Called); Assert.IsFalse(s.Stands);
        }
    }
}
