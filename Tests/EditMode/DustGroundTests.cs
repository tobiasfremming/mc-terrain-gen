using System;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class DustGroundTests
    {
        const float dt = 1f / 60f, All = 1e6f;
        static float Hills(float x, float z) => 20f * Mathf.Sin(x / 60f) + 0.1f * z;
        static void Run(DustGround g, Func<float, float, float> f, Vector2 at, int frames, float budget = All, int version = 0, double origin = 0.0) { for (int i = 0; i < frames; i++) g.Tick(f, null, origin, 0.0, version, at, dt, budget); }
        // nothing that counts as known may be wrong, anywhere in reach
        static int Right(DustGround g, Func<float, float, float> f, Vector2 at)
        {
            int n = 0;
            for (float z = -190f; z <= 190f; z += 7.3f) for (float x = -190f; x <= 190f; x += 7.3f)
            {
                var r = g.Read(at.x + x, at.y + z); if (r.y <= 0.001f) continue; n++;
                Assert.AreEqual(f(at.x + x, at.y + z), r.x, r.y > 0.99f ? 0.05f : 3f, "at " + x + ", " + z + " from the camera, known " + r.y);
            }
            return n;
        }

        [Test]
        public void WalkingWraps_AndKnownHeightsAreAlwaysThoseOfThePlace()
        {
            var g = new DustGround(); var at = new Vector2(-1000f, 777f); Run(g, Hills, at, 120); Assert.AreEqual(0, g.Left); Assert.AreEqual(1f, g.Read(at.x + 160f, at.y - 160f).y, 0.01f);
            for (int k = 0; k < 1500; k++)
            {
                var way = new Vector2(Mathf.Cos(k / 200f), Mathf.Sin(k / 90f)); Vector2 near = at + 30f * way; float before = g.Read(near.x, near.y).x;
                at += 0.6f * way; Run(g, Hills, at, 1);
                Assert.AreEqual(before, g.Read(near.x, near.y).x, 1e-3f, "a place that stays in reach keeps its height"); Assert.AreEqual(1f, g.Read(near.x, near.y).y, 0.01f, "and does not fade");
                if (k % 25 == 0) Right(g, Hills, at);
            }
            Run(g, Hills, at, 120); Assert.AreEqual(0, g.Left); Assert.Greater(Right(g, Hills, at), 1800);
        }

        [Test]
        public void ATeleportForgetsEverything([Values(400f, 345.6f, 172.8f, -5000f)] float far, [Values(0f, All)] float budget)
        {
            var g = new DustGround(); Run(g, Hills, Vector2.zero, 120); var at = new Vector2(far, 0f);
            for (int k = 0; k < 200; k++) { Run(g, Hills, at, 1, budget); Right(g, Hills, at); }
            Assert.Greater(g.Read(at.x, at.y).y, 0.9f, "the place under the camera comes first");
        }

        [Test]
        public void OtherLandIsNeverShown()
        {
            Func<float, float, float> other = (x, z) => 500f + 0.3f * x; var g = new DustGround(); Run(g, Hills, Vector2.zero, 120);
            Run(g, other, Vector2.zero, 1); Assert.AreEqual(0, Right(g, other, Vector2.zero)); Run(g, other, Vector2.zero, 120); Assert.Greater(Right(g, other, Vector2.zero), 1800);
            float lift = 0f; Func<float, float, float> same = (x, z) => Hills(x, z) + lift; Run(g, same, Vector2.zero, 120); lift = 40f; Run(g, same, Vector2.zero, 20); Right(g, same, Vector2.zero);      // set on other land without a word
            Run(g, same, Vector2.zero, 120); lift = 40.5f; Run(g, same, Vector2.zero, 1, All, 1); Assert.AreEqual(1f, g.Read(50f, 50f).y, 0.01f, "dug: it does not fade out"); Run(g, same, Vector2.zero, 20, All, 1); Right(g, same, Vector2.zero);
            Run(g, same, Vector2.zero, 5, All, 1, 100.0); Assert.AreEqual(0f, g.Read(0f, 0f).y, "the scene lies elsewhere on the map");
        }

        [Test]
        public void WithoutLandThereIsNone()
        {
            var g = new DustGround(); Run(g, null, Vector2.zero, 5); Assert.AreEqual(0f, g.At.z); Assert.AreEqual(0f, g.Read(0f, 0f).y);
            Run(g, (x, z) => x > 0f ? float.NaN : 3f, Vector2.zero, 120); Assert.AreEqual(0, g.Left); Assert.AreEqual(0f, g.Read(40f, 0f).y); Assert.AreEqual(3f, g.Read(-40f, 0f).x, 1e-4f);
            Run(g, null, Vector2.zero, 1); Assert.AreEqual(0f, g.Read(-40f, 0f).y);
        }

        [Test]
        public void ItFillsFromTheCameraOutwards_InItsTime()
        {
            int asked = 0; var g = new DustGround(); Func<float, float, float> slow = (x, z) => { asked++; var end = System.Diagnostics.Stopwatch.StartNew(); while (end.Elapsed.TotalMilliseconds < 0.05) { } return 1f; };
            for (int k = 0; k < 500; k++) { int was = asked; Run(g, slow, Vector2.zero, 1, DustGround.Budget); Assert.LessOrEqual(asked - was, 2); }      // one, and now and then the look at the camera's cell
            Run(g, slow, Vector2.zero, 100, DustGround.Budget); Assert.Greater(g.Read(20f, 20f).y, 0.9f); Assert.AreEqual(0f, g.Read(100f, 100f).y);
        }
    }
}
