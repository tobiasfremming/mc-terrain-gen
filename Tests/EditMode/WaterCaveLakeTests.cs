using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // A cavern (air ellipsoid in rock, radii 30 x 8 x 30 about (0, 10, 0)) whose flat floor at y = 4 holds a bowl
    // 3 m deep and 12 m in radius: floor(r) = 1 + 3 r^2 / 144 inside it. Positive = solid.
    public class WaterCaveField : DensityField
    {
        public static float Floor(float x, float z)
        {
            float r2 = x * x + z * z;
            return r2 < 144f ? 1f + 3f * r2 / 144f : 4f;
        }
        public bool tunnel;   // a channel out of the bowl along +x, its floor at y = 3, through the rock and the box side
        public override float Sample(Vector3 p, float filterWidth)
        {
            Vector3 q = new Vector3(p.x / 30f, (p.y - 10f) / 8f, p.z / 30f);
            float outside = (q.magnitude - 1f) * 8f;   // > 0 outside the cavern
            float d = Mathf.Max(outside, Floor(p.x, p.z) - p.y);
            if (tunnel && p.x > 5f && Mathf.Abs(p.z) < 1f && p.y > 3f && p.y < 6f) d = Mathf.Min(d, -0.5f);
            return d;
        }
        protected override void OnValidate() { }
    }

    // Water, caves round: a cave lake poured onto the carved floor fills its basin to the design level, follows the
    // rock, and is fast. One seed.
    public class WaterCaveLakeTests
    {
        [Test]
        public void CaveLake_FillsBasin_ToDesignLevel_InTime()
        {
            var field = ScriptableObject.CreateInstance<WaterCaveField>();
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var r = WaterCaveLakes.Pour(field, new WaterCaveLakes.Request
                {
                    seed = new Vector3(0f, 1f, 0f), targetLevel = 3.6f, airTop = 10f, boxSize = 50f, cell = 0.5f, fineCell = 0.5f, darkness = 1f, rocksPer100m2 = 5f,
                });
                watch.Stop();
                Assert.IsTrue(r.ok, r.why);
                Assert.That(r.desc.level, Is.EqualTo(3.6f).Within(0.12f), "the design level");
                Assert.That(r.desc.darkness, Is.EqualTo(1f));
                var f = r.desc.footprint;
                Assert.IsNotNull(f);
                Assert.IsFalse(f.leaked);
                Assert.IsTrue(f.Contains(new Vector3(0f, 3.6f, 0f)));
                Assert.IsTrue(f.Contains(new Vector3(10.5f, 3.6f, 0f)), "out to the rock (r ~ 11.2 m at 3.6)");
                Assert.IsFalse(f.Contains(new Vector3(12.5f, 3.6f, 0f)), "not over the flat floor");
                Assert.That(watch.ElapsedMilliseconds, Is.LessThan(5000), "time-bounded");
                Assert.IsNotNull(r.rocks);
                Assert.Greater(r.rocks.Count, 3, "rocks in the shallows");
                foreach (var k in r.rocks)
                {
                    Assert.IsTrue(f.Contains((Vector3)k), $"rock {k} in the water");
                    Assert.Less(k.y - 0.4f * k.w, 3.6f, "on the bed, under the surface");
                }
            }
            finally { Object.DestroyImmediate(field); }
        }

        // A tunnel leaves the basin below the design level: the water stands at the tunnel's floor (the spill), not
        // at the design level, and does not run out through it.
        [Test]
        public void CaveLake_Spills_AtTunnelBelowDesignLevel()
        {
            var field = ScriptableObject.CreateInstance<WaterCaveField>();
            field.tunnel = true;
            try
            {
                var r = WaterCaveLakes.Pour(field, new WaterCaveLakes.Request
                {
                    seed = new Vector3(0f, 1f, 0f), targetLevel = 3.6f, boxSize = 50f, cell = 0.5f, layer = 0.5f, darkness = 1f,
                });
                Assert.IsTrue(r.ok, r.why);
                Assert.IsTrue(r.spilled);
                Assert.That(r.desc.level, Is.InRange(2.8f, 3.3f), "at the spill (the tunnel floor, 3)");
                Assert.IsTrue(r.desc.footprint.Contains(new Vector3(0f, 3f, 0f)));
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void CaveStream_EndsInRock_AreTrimmed()
        {
            var field = ScriptableObject.CreateInstance<WaterCaveField>();
            try
            {
                // along x at z = 20 (flat floor at 4): the first point's water is 3 m under the floor (in rock)
                var s = new CaveStream
                {
                    points = new[] { new Vector3(-6f, 1f, 20f), new Vector3(-3f, 4f, 20f), new Vector3(0f, 4f, 20f), new Vector3(3f, 4f, 20f) },
                    width = new[] { 2f, 2f, 2f, 2f }, surface = new[] { 1f, 4.3f, 4.3f, 4.3f },
                };
                var list = new System.Collections.Generic.List<CaveStream> { s };
                WaterCaveStreams.TrimInRock(field, list);
                Assert.AreEqual(3, list[0].points.Length);
                Assert.AreEqual(-3f, list[0].points[0].x);
            }
            finally { Object.DestroyImmediate(field); }
        }
    }
}
