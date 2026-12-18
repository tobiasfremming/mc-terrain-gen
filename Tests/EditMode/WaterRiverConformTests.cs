using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Water feedback 2026-12-18 (W2/W3): ribbons lie on the terrain and falls drop. One seed (an analytic valley).
    public class WaterRiverConformTests
    {
        // A V valley along +z falling 0.05 m/m (ground = -0.05 z + 0.4 |x|), a 20 m cliff at z = 40. Positive = solid.
        class Valley : DensityField
        {
            public static float Ground(float x, float z) => -0.05f * z + 0.4f * Mathf.Abs(x) - (z >= 40f ? 20f : 0f);
            public override float Sample(Vector3 p, float fw) => Ground(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        [Test]
        public void Ribbon_LiesOnTheBed_AndFall_Drops()
        {
            var field = ScriptableObject.CreateInstance<Valley>();
            var h = ScriptableObject.CreateInstance<HydrologyAsset>();
            try
            {
                // a levitating path: 2.5 m over the bed, 1.5 m off the valley's axis, 6 m wide
                int n = 5;
                var r = new HydrologyAsset.RiverData { points = new Vector3[n], width = new float[n], depth = new float[n], surface = new float[n] };
                for (int i = 0; i < n; i++)
                {
                    float z = i * 9f;
                    r.points[i] = new Vector3(1.5f, -0.05f * z, z); r.width[i] = 6f; r.depth[i] = 0.5f; r.surface[i] = -0.05f * z + 2.5f;
                }
                h.rivers = new List<HydrologyAsset.RiverData> { r };
                h.falls = new List<HydrologyAsset.FallData>
                {
                    new HydrologyAsset.FallData { river = 0, from = 4, to = 4, top = new Vector3(0f, -1.84f, 39.8f), foot = new Vector3(0f, -22.9f, 60f) },
                };
                WaterRiverConform.Conform(field, h, WaterRiverConform.Settings.Surface);

                Assert.Greater(r.points.Length, 15, "resampled to <= 2 m");
                for (int i = 0; i < r.points.Length; i++)
                {
                    var p = r.points[i];
                    if (p.z >= 39f) continue;
                    float above = r.surface[i] - Valley.Ground(p.x, p.z);
                    Assert.That(above, Is.InRange(0f, 0.8f), $"point {i}: the water {above:F2} m over the ground under it");
                    foreach (int s in new[] { -1, 1 })
                    {
                        float ex = p.x + s * 0.5f * r.width[i];
                        Assert.Less(r.surface[i] - Valley.Ground(ex, p.z), 1.25f, $"point {i}: an edge over a drop");
                    }
                }
                var sp = h.falls[0].spine;
                Assert.IsNotNull(sp);
                Vector3 mid = System.Array.Find(sp, q => q.y < -11f);
                Assert.Less(mid.z, 43.5f, "half way down the fall it is still near the cliff: it drops, not a slanted plane");
                Assert.That(sp[sp.Length - 1].y, Is.EqualTo(-22.9f).Within(0.3f), "down to the foot");
            }
            finally { Object.DestroyImmediate(field); Object.DestroyImmediate(h); }
        }

        // A slope falling along +z into a bowl (radius 8 m, 2 m deep, centred at z = 30). Positive = solid.
        class Bowl : DensityField
        {
            public static float Ground(float x, float z)
            {
                float r = Mathf.Sqrt(x * x + (z - 30f) * (z - 30f));
                float g = z < 30f ? -0.08f * z : -2.4f;
                if (r < 8f) g -= 2f * (1f - r * r / 64f);
                return g + 0.1f * Mathf.Abs(x);
            }
            public override float Sample(Vector3 p, float fw) => Ground(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // W5/W6: a stream that stops on the slope is led on down to the bowl and ends in a pool poured there; its
        // source gets a pile of rocks, its course stream rocks.
        [Test]
        public void Stream_WithNoWaterAtItsEnd_RunsOnIntoAPool_AndHasRocks()
        {
            var field = ScriptableObject.CreateInstance<Bowl>();
            var h = ScriptableObject.CreateInstance<HydrologyAsset>();
            try
            {
                var r = new HydrologyAsset.RiverData { points = new Vector3[3], width = new[] { 2f, 2f, 2f }, depth = new[] { 0.3f, 0.3f, 0.3f }, surface = new float[3] };
                for (int i = 0; i < 3; i++) { float z = i * 4f; r.points[i] = new Vector3(0f, Bowl.Ground(0f, z), z); r.surface[i] = Bowl.Ground(0f, z) + 0.2f; }
                h.rivers = new List<HydrologyAsset.RiverData> { r };
                var s = WaterRiverConform.Settings.Surface;
                s.bodies = new List<WaterBodyDesc>();
                WaterRiverConform.Conform(field, h, s);
                var end = r.points[r.points.Length - 1];
                Assert.Less(Vector2.Distance(new Vector2(end.x, end.z), new Vector2(0f, 30f)), 3f, "led on down to the bowl's pit");
                Assert.IsNotNull(h.terminalPools);
                Assert.AreEqual(1, h.terminalPools.Count, "a pool where it ends");
                Assert.IsTrue(WaterSystem.InsideBody(h.terminalPools[0], end), "the stream ends in it");
                Assert.Greater(h.rocks.Count, 6, "spring and stream rocks");
            }
            finally { Object.DestroyImmediate(field); Object.DestroyImmediate(h); }
        }

        // Rock for z < Wall(y) (a cliff at z = 40 bulging 2.5 m out at y = -8) and below y = -20. Positive = solid.
        class Bulge : DensityField
        {
            public static float Wall(float y) => 40f + 2.5f * Mathf.Exp(-((y + 8f) / 3f) * ((y + 8f) / 3f));
            public override float Sample(Vector3 p, float fw) => Mathf.Max(Wall(p.y) - p.z, -20f - p.y);
            protected override void OnValidate() { }
        }

        // The floating shard arc (a fall sheet slid down a cave wall inside the rock): a fall that hits a bulge is
        // pushed off it and falls on - its line never runs inside the rock.
        [Test]
        public void Fall_HittingABulge_IsPushedOff_NeverInRock()
        {
            var field = ScriptableObject.CreateInstance<Bulge>();
            try
            {
                var sp = WaterRiverConform.BallisticSpine(field, new Vector3(0f, 0.1f, 40.1f), new Vector3(0f, -19.9f, 60f), Vector3.forward, 1.4f);
                foreach (var q in sp) Assert.LessOrEqual(field.Sample(q, 0f), 0.05f, $"spine point {q} in the rock");
                Assert.That(sp[sp.Length - 1].y, Is.EqualTo(-19.9f).Within(0.1f), "down to the foot");
                Assert.Less(sp[sp.Length - 1].z, 46f, "it fell by the cliff, not slid off to the foot far out");
            }
            finally { Object.DestroyImmediate(field); }
        }

        // A lake basin (down to y = -3) with its outlet sill at z 10..12 (y = 0), then a slope down. Positive = solid.
        class Outlet : DensityField
        {
            public static float Ground(float x, float z) => (z < 10f ? -3f + 0.3f * z : z < 12f ? 0f : -(z - 12f) * 0.1f) + 0.2f * Mathf.Abs(x);
            public override float Sample(Vector3 p, float fw) => Ground(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // W10: a stream out of a lake never climbs: in the basin it is at the lake's level, then it only falls.
        [Test]
        public void StreamOutOfALake_NeverClimbs()
        {
            var field = ScriptableObject.CreateInstance<Outlet>();
            try
            {
                int n = 16;
                var r = new HydrologyAsset.RiverData { points = new Vector3[n], width = new float[n], depth = new float[n], surface = new float[n] };
                for (int i = 0; i < n; i++) { float z = 2f * i; r.points[i] = new Vector3(0f, Outlet.Ground(0f, z), z); r.surface[i] = Outlet.Ground(0f, z) + 0.3f; r.width[i] = 2f; r.depth[i] = 0.3f; }
                WaterRiverConform.ConformRiver(field, r, WaterRiverConform.Settings.Surface, new bool[n], -0.1f);
                for (int i = 1; i < n; i++) Assert.LessOrEqual(r.surface[i], r.surface[i - 1] + 1e-4f, $"climbs at {i}");
                Assert.That(r.surface[0], Is.EqualTo(-0.1f).Within(1e-4f), "starts at the lake's level");
            }
            finally { Object.DestroyImmediate(field); }
        }

        // A cave floor whose groove (0.6 m deep, 2 m wide) wanders 1.5 m either way over 31 m. Positive = solid.
        class Groove : DensityField
        {
            public static float Cx(float z) => 1.5f * Mathf.Sin(z * 0.2f);
            public static float Ground(float x, float z)
            {
                float d = Mathf.Abs(x - Cx(z));
                return -0.05f * z - (d < 1f ? 0.6f * (1f - d) : 0f) + 0.3f * Mathf.Max(0f, d - 1f);
            }
            public override float Sample(Vector3 p, float fw) => Ground(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // W9: a cave stream follows its groove without kinks.
        [Test]
        public void CaveStream_FollowsTheGroove_WithoutKinks()
        {
            var field = ScriptableObject.CreateInstance<Groove>();
            try
            {
                int n = 40;
                var r = new HydrologyAsset.RiverData { points = new Vector3[n], width = new float[n], depth = new float[n], surface = new float[n] };
                for (int i = 0; i < n; i++) { float z = 1.25f * i; r.points[i] = new Vector3(0f, Groove.Ground(0f, z), z); r.surface[i] = Groove.Ground(0f, z) + 0.3f; r.width[i] = 2f; r.depth[i] = 0.3f; }
                WaterRiverConform.ConformRiver(field, r, WaterRiverConform.Settings.Cave, new bool[n]);
                for (int i = 1; i < n - 1; i++)
                {
                    Vector3 a = r.points[i] - r.points[i - 1], b = r.points[i + 1] - r.points[i];
                    a.y = 0f; b.y = 0f;
                    Assert.Less(Vector3.Angle(a, b), 12f, $"a kink at {i}");
                }
                for (int i = 2; i < n - 2; i++) Assert.Less(Mathf.Abs(r.points[i].x - Groove.Cx(r.points[i].z)), 0.5f, $"off the groove at {i}");
            }
            finally { Object.DestroyImmediate(field); }
        }
    }
}
