using System;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Storms in the wind (WindDevils.cs): plain numbers, no scene.
    public class WindStormTests
    {
        static readonly WindStormSettings S = new WindStormSettings();

        [Test]
        public void WithoutAStorm_TheWindIsExactlyWhatItWas()
        {
            foreach (var q in new[] { StormAt.Of(0f, 0f, 0f, 0f, S), StormAt.Of(0.1f, 0.35f, 0f, 0f, S), StormAt.Of(0f, 0f, 0.3f, 0f, S) })      // nothing; light rain; a quiet snowfall
            {
                Assert.AreEqual(0f, q.share);
                foreach (float u in new[] { 0f, 0.7f, 4f, 9.9f }) Assert.AreEqual(u, q.Raise(u, q.mean, 0.3f));
            }
            Assert.AreEqual(0f, StormAt.Of(1f, 1f, 1f, 1f, new WindStormSettings { amount = 0f }).share, "switched off");
        }

        [Test]
        public void StormsReachTheirWind_AndNeverSlowIt()
        {
            void Is(StormAt q, float mean, float most) { Assert.AreEqual(1f, q.share, 0.1f); Assert.AreEqual(mean, q.Raise(5f, q.mean, 0f), 0.08f * mean); Assert.AreEqual(most, q.most, 0.5f); }
            Is(StormAt.Of(1f, 0.9f, 0f, 0f, S), 16f, 25f); Is(StormAt.Of(0f, 0f, 0.7f, 0f, S), 15f, 25f); Is(StormAt.Of(0f, 0f, 0f, 1f, S), 22f, 35f);
            var sand = StormAt.Of(0f, 0f, 0f, 1f, S); Assert.AreEqual(30f, sand.Raise(30f, sand.mean, 0f)); Assert.Less(sand.Raise(5f, sand.mean, 1f), 0.6f * 22f, "shelter");
            // it grows with the weather, without a step
            float was = 5f; for (int i = 0; i <= 200; i++) { var q = StormAt.Of(0f, 0f, i / 200f, 0f, S); float u = q.Raise(5f, q.mean, 0f); Assert.GreaterOrEqual(u, was - 1e-4f); Assert.Less(u - was, 0.4f); was = u; }
            var half = StormAt.Lerp(default, sand, 0.5f); Assert.AreEqual(0.5f, half.share, 1e-4f); Assert.AreEqual(22f, half.mean, 1e-3f);
        }

        [Test]
        public void Devils_ComeWanderAndGo() { foreach (int fps in new[] { 30, 60, 144 }) Devils(fps); }
        static void Devils(int fps)
        {
            var d = new WindDevils(3); var a = new Vector4[3 * WindDevils.Max]; var b = new Vector4[a.Length]; float dt = 1f / fps; int most = 0, n0 = 0; double seen = 0;
            for (int f = 0; f < 60 * fps; f++)
            {
                float t = f * dt, sand = t < 40f ? 1f : 0f;
                d.Step(dt, Vector2.zero, new Vector2(20f, 0f), sand, S, (x, z) => 3f, 0f); int n = d.Write(a); most = Math.Max(most, n); if (t > 10f && t < 40f) seen += n * dt / 30f;
                for (int i = 0; i < a.Length; i++) { Assert.IsFalse(float.IsNaN(a[i].x + a[i].y + a[i].z + a[i].w)); if (i >= 3 * n) Assert.AreEqual(Vector4.zero, a[i]); }
                for (int i = 0; i < n; i++)
                {
                    Assert.LessOrEqual(Mathf.Abs(a[3 * i].w), S.devilSpin.y + 1e-3f); Assert.AreEqual(3f, a[3 * i + 1].w, 1e-3f, "stands on the ground");
                    for (int k = 0; k < n0; k++)
                        if (b[3 * k + 2].z == a[3 * i + 2].z)
                        {
                            Assert.Less(Mathf.Abs(b[3 * k].w - a[3 * i].w), 30f * dt + 1e-3f, "nothing pops");
                            Assert.Less((new Vector2(b[3 * k].x, b[3 * k].y) - new Vector2(a[3 * i].x, a[3 * i].y)).magnitude, 22f * dt, "nothing jumps");
                        }
                }
                Array.Copy(a, b, a.Length); n0 = n;
            }
            Assert.AreEqual(0, d.Count, "gone after the storm"); Assert.LessOrEqual(most, S.devils); Assert.Greater(seen, 1.5, "some are there most of the time");
        }
    }
}
