using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 3 (grass-ghost): the Bezier blade. GrassBladeCpu mirrors GrassBlade.hlsl / GrassBezier.
    // Written offline: UNRUN in Unity so far.
    public class GrassBladeTests
    {
        static GrassBladeCpu.Params Blade(float tilt, float bend, float sideCurve)
        {
            return new GrassBladeCpu.Params
            {
                root = new Vector3(3.5f, 1.25f, -7f),
                up = Vector3.up,
                facingDir = Vector3.forward,
                sideDir = Vector3.right,
                height = 0.6f,
                tilt = tilt,
                bend = bend,
                sideCurve = sideCurve,
            };
        }

        [Test]
        public void Bezier_EndpointsAreRootAndTip()
        {
            var b = Blade(0.4f, 0.6f, 0.5f);
            var wind = new Vector3(0.7f, 0f, 0.2f);
            GrassBladeCpu.ControlPoints(b, wind, 0.03f, out var p0, out var p1, out var p2, out var p3);
            GrassBladeCpu.Bezier(p0, p1, p2, p3, 0f, out var root, out var t0);
            GrassBladeCpu.Bezier(p0, p1, p2, p3, 1f, out var tip, out var t1);
            Assert.Less((root - b.root).magnitude, 1e-6f, "t = 0 is the root");
            Assert.Less((tip - p3).magnitude, 1e-6f, "t = 1 is the tip control point");
            Assert.Less((t0 - 3f * (p1 - p0)).magnitude, 1e-5f, "tangent at the root");
            Assert.Less((t1 - 3f * (p3 - p2)).magnitude, 1e-5f, "tangent at the tip");
        }

        [Test]
        public void ArcLength_NearHeight_WhenBent()
        {
            // tilt 0.8 rad, wind 1.5 blade heights, seed-free: a strongly bent blade keeps its length (15 samples).
            var b = Blade(0.8f, 0.5f, 0f);
            foreach (var wind in new[] { new Vector3(0f, 0f, 1.5f), new Vector3(1.5f, 0f, 0f), new Vector3(0f, 0f, -1.5f) })
            {
                float len = GrassBladeCpu.PolylineLength(b, wind, 0f, 15);
                Assert.AreEqual(b.height, len, b.height * 0.08f, "arc length with wind " + wind);
            }
        }

        [Test]
        public void NoWind_UprightBladeHeightIsH()
        {
            var b = Blade(0f, 0.5f, 0f);
            var tip = GrassBladeCpu.Evaluate(b, Vector3.zero, 0f, 1f);
            Assert.AreEqual(b.height, tip.y - b.root.y, 1e-4f, "tip height");
            Assert.Less(new Vector2(tip.x - b.root.x, tip.z - b.root.z).magnitude, 1e-4f, "tip straight above the root");
        }
    }
}
