using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // A snowstorm of the sandstorm's kind (SkyDust.Blizzard) blows as a sandstorm does. Plain numbers, no scene.
    public class WindBlizzardTests
    {
        static readonly WindStormSettings S = new WindStormSettings();
        static WeatherMap Falling(float falls)
        {
            var m = new WeatherMap(8, 8);
            for (int i = 0; i < 64; i++) { m.rain[i] = falls; m.cover[i] = 0.95f; m.temperature[i] = -8f; m.thunder[i] = 0f; }
            return m;
        }
        static StormAt At(float falls, float sand, float white) { var m = Falling(falls); return WindStorm.Of(m, m.At(new Vector2(0.5f, 0.5f)), 0f, sand, white, S); }
        static void Same(StormAt a, StormAt b, string why)
        {
            Assert.AreEqual(a.share, b.share, 1e-4f, why); Assert.AreEqual(a.sand, b.sand, 1e-4f, why); Assert.AreEqual(a.mean, b.mean, 1e-3f, why); Assert.AreEqual(a.most, b.most, 1e-3f, why);
        }
        [SetUp] public void Start() => WindStorm.Clear();
        [TearDown] public void End() => WindStorm.Clear();

        [Test]
        public void ASnowstormBlowsAsASandstorm()
        {
            foreach (float k in new[] { 0f, 0.1f, 0.4f, 0.7f, 1f }) Same(At(0f, k, 0f), At(0f, k, 1f), "no snow falls, " + k);
            Same(At(0f, 1f, 0f), At(0.9f, 1f, 1f), "at full strength, in heavy snow");
            foreach (float k in new[] { 0.2f, 0.5f, 0.8f }) Assert.GreaterOrEqual(Blows(At(0.9f, k, 1f)), Blows(At(0f, k, 0f)) - 1e-3f, "heavy snow takes nothing off it, " + k);
        }
        static float Blows(StormAt q) => q.Raise(5f, q.mean, 0f);

        [Test]
        public void WithoutASnowstorm_NothingIsOtherThanItWas()
        {
            // the numbers of before: each part weighed by the sixth power of what it drives at
            foreach (float falls in new[] { 0f, 0.5f, 0.9f })
                foreach (float sand in new[] { 0f, 0.3f, 1f })
                {
                    float a = StormAt.Smooth(0.35f, 0.7f, falls > 0.3f ? falls * WeatherRules.SnowShare(-8f) : 0f), ka = Mathf.Pow(a * S.snow, 6f), kb = Mathf.Pow(sand * S.sand, 6f); var q = At(falls, sand, 0f);
                    Assert.AreEqual(Mathf.Max(a, sand), q.share, 1e-4f); if (q.share <= 0f) continue;
                    Assert.AreEqual((ka * S.snow + kb * S.sand) / (ka + kb), q.mean, 1e-2f); Assert.AreEqual((ka * S.gusts + kb * S.sandGusts) / (ka + kb), q.most, 1e-2f);
                }
            Same(At(0.9f, 0f, 0f), At(0.9f, 0f, 1f), "white means nothing where no such storm stands");
        }

        [Test]
        public void FromOneKindToTheOther_NothingJumps()
        {
            var plain = new Color(0.85f, 0.88f, 0.80f); const int n = 150;      // 3 s at 50 a second
            for (int way = 0; way < 2; way++)
                for (int dip = 0; dip < 2; dip++)      // it stands while it changes; it goes and the other comes
                {
                    float last = -1f; Color was = default;
                    for (int i = 0; i <= n; i++)
                    {
                        float t = (float)i / n, white = way == 0 ? t : 1f - t, sand = dip == 0 ? 1f : Mathf.Abs(2f * t - 1f);
                        var q = At(0.9f * white, sand, white); float u = Blows(q); var c = WindGustParticles.StormTint(plain, sand, white);
                        Assert.IsFalse(float.IsNaN(u + q.most));
                        if (i > 0)
                        {
                            Assert.Less(Mathf.Abs(u - last), 1f, "m/s in one frame, " + way + dip + " at " + t);
                            Assert.Less(Mathf.Abs(c.r - was.r) + Mathf.Abs(c.g - was.g) + Mathf.Abs(c.b - was.b), 0.12f, "colour");
                            if (dip == 0) Assert.AreEqual(22f, u, 0.7f, "the storm stands: it blows on");
                        }
                        last = u; was = c;
                    }
                }
var sandy = WindGustParticles.StormTint(plain, 1f, 0f); Assert.AreEqual(0.50f, sandy.r, 1e-4f); Assert.AreEqual(0.32f, sandy.g, 1e-4f); Assert.AreEqual(0.16f, sandy.b, 1e-4f); Assert.AreEqual(plain, WindGustParticles.StormTint(plain, 0f, 1f));
        }
    }
}
