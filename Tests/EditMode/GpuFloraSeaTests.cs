using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // GpuFloraLab's sea side: the ground, the stands, the plant shapes and the swimmer's step. All pure.
    public class GpuFloraSeaTests
    {
        static float Ground(float x, float z)
        {
            const float s = 1f / 55f;
            float h = Mathf.PerlinNoise(x * s + 11.3f, z * s + 7.1f) * 2f - 1f;
            h += (Mathf.PerlinNoise(x * s * 2.7f + 3.3f, z * s * 2.7f + 1.9f) * 2f - 1f) * 0.35f;
            return GpuFloraLayout.Shore(x, z, h * 1.2f);
        }

        [Test]
        public void Ground_HasNoSteps_AndGoesDeep()
        {
            for (float x = -100f; x <= 100f; x += 4f)
            {
                float a = Ground(x, -30f), b = Ground(x, -30.25f);
                for (float z = -30.5f; z >= -140f; z -= 0.25f)
                {
                    float c = Ground(x, z);
                    Assert.Less(Mathf.Abs(c - b), 0.25f, $"too steep at ({x}, {z})");
                    Assert.Less(Mathf.Abs(c - 2f * b + a), 0.05f, $"a step at ({x}, {z})");
                    a = b; b = c;
                }
            }
            Assert.Less(Ground(0f, -130f), GpuFloraLayout.SeaLevel - 10f);
        }

        [Test]
        public void Spawn_IsDry()
        {
            var p = GpuFloraLayout.Build();
            Vector2 s = p.overviewFrom;
            Assert.Greater(Ground(s.x, s.y), GpuFloraLayout.SeaLevel + 1f);
            Assert.IsFalse(GpuFloraLayout.InPond(s.x, s.y));
        }

        [Test]
        public void Stands_ApartAndInTheirDepth()
        {
            var p = GpuFloraLayout.Build();
            for (int i = 0; i < p.water.Count; i++)
            {
                var w = p.water[i];
                float level = w.pond ? GpuFloraLayout.PondLevel : GpuFloraLayout.SeaLevel;
                float deep = level - Ground(w.centre.x, w.centre.y);
                Assert.That(deep, Is.InRange(w.depthMin, w.depthMax), w.name);
                for (float x = w.centre.x - w.halfX; x <= w.centre.x + w.halfX; x += 0.25f)
                    for (float z = w.centre.y - w.halfZ; z <= w.centre.y + w.halfZ; z += 0.25f)
                    {
                        if (!GpuFloraLayout.InEllipse(w.centre, w.halfX, w.halfZ, x, z)) continue;
                        for (int j = i + 1; j < p.water.Count; j++) Assert.IsFalse(GpuFloraLayout.InEllipse(p.water[j].centre, p.water[j].halfX, p.water[j].halfZ, x, z), $"{w.name} and {p.water[j].name}");
                        foreach (var q in p.places) Assert.IsFalse(GpuFloraLayout.InEllipse(q.centre, q.halfX, q.halfZ, x, z), $"{w.name} and {q.name}");
                    }
            }
        }

        [Test]
        public void Shapes_AreSound()
        {
            for (int k = 0; k < GpuFloraLayout.WaterKindCount; k++)
            {
                int before = int.MaxValue;
                for (int l = 0; l < WaterPlantMeshes.Lods; l++)
                {
                    var s = WaterPlantMeshes.Build((GpuFloraLayout.WaterKind)k, l);
                    Assert.Greater(s.t.Count, 0);
                    Assert.AreEqual(0, s.t.Count % 3);
                    Assert.Less(s.t.Count, before, $"{(GpuFloraLayout.WaterKind)k} level {l} is not lighter");
                    before = s.t.Count;
                    foreach (int i in s.t) Assert.That(i, Is.InRange(0, s.v.Count - 1));
                    foreach (var v in s.v)
                    {
                        Assert.AreEqual(1f, v.normal.magnitude, 0.01f);
                        // a forked frond bends as one ribbon: about the way across it, square to the way it grows
                        if (v.axis != Vector3.zero) { Assert.AreEqual(1f, v.axis.magnitude, 0.01f); Assert.Greater(Vector3.Cross(v.axis, v.foot).magnitude, 0.8f); }
                    }
                }
            }
            Assert.AreEqual(GpuFloraLayout.WaterKindCount, WaterPlantSettings.Defaults().Length);
            Assert.AreEqual(WaterPlantMeshes.Stride, System.Runtime.InteropServices.Marshal.SizeOf<WaterPlantMeshes.Vertex>());
        }

        static readonly GpuFloraLayout.WaterKind[] Large = { GpuFloraLayout.WaterKind.BullKelp, GpuFloraLayout.WaterKind.ForestKelp, GpuFloraLayout.WaterKind.BarrelSponge, GpuFloraLayout.WaterKind.TableCoral, GpuFloraLayout.WaterKind.BlackCoral, GpuFloraLayout.WaterKind.GiantPad };

        // Every mesh of the large kinds: its triangles fall sharply with the distance, and no vertex lies outside the box the cull gives it.
        [Test]
        public void LargeKinds_KeepTheirBudget_AndTheirBounds()
        {
            int[] most = { 4400, 1250, 400 };
            var kinds = WaterPlantSettings.Defaults();
            foreach (var kind in Large)
            {
                var k = kinds[(int)kind];
                Assert.That(WaterPlantMeshes.Variants(kind), Is.InRange(1, WaterPlantMeshes.MostVariants));
                Assert.That(k.size.y, Is.LessThanOrEqualTo(4f));       // the record holds no more
                Assert.IsTrue(k.fullTo < k.middleTo && k.middleTo < k.thinFrom && k.thinFrom < k.fadeEnd && k.shadowTo <= k.thinFrom, k.name);
                for (int q = 0; q < WaterPlantMeshes.Variants(kind); q++)
                {
                    int before = int.MaxValue;
                    for (int l = 0; l < WaterPlantMeshes.Lods; l++)
                    {
                        var o = WaterPlantMeshes.Build(kind, l, q);
                        int tris = o.t.Count / 3;
                        Assert.LessOrEqual(tris, most[l], $"{kind} {q} level {l}");
                        Assert.LessOrEqual(tris, 0.45f * before, $"{kind} {q} level {l} is hardly lighter");
                        before = tris;
                        foreach (var v in o.v)
                        {
                            Assert.AreEqual(1f, v.normal.magnitude, 0.01f, $"{kind} {q} level {l}");
                            Vector3 p = v.pos + v.side;
                            Assert.LessOrEqual(p.magnitude + v.flex, k.reach, $"{kind} {q} level {l} reaches past its bound");
                            if (v.at <= 0f && kind != GpuFloraLayout.WaterKind.GiantPad) Assert.GreaterOrEqual(p.y, -0.2f, $"{kind} {q} level {l} under its box");
                        }
                    }
                }
            }
        }

        // The large plants that are set one by one: some of each, apart, covered by the water, the pads clear of the pond's other plants.
        [Test]
        public void LargePlants_StandFree()
        {
            var p = GpuFloraLayout.Build();
            var kinds = WaterPlantSettings.Defaults();
            for (int s = 0; s < p.water.Count; s++)
            {
                var w = p.water[s];
                if (!w.onRocks || w.kinds[0] < GpuFloraLayout.WaterKind.BullKelp) continue;
                var k = kinds[(int)w.kinds[0]];
                var all = GpuFloraLayout.LargeOnRocks(p, s, w.kinds[0], k.size, k.perM2, k.lean, Ground);
                Assert.GreaterOrEqual(all.Count, 6, w.name);
                foreach (var a in all)
                {
                    Assert.Greater(a.depth, 2f, w.name);
                    if (w.kinds[0] == GpuFloraLayout.WaterKind.TableCoral) Assert.Greater(a.up.y, 0.9999f, "plates lie level on any slope");
                    Assert.That(a.size, Is.InRange(k.size.x, k.size.y), w.name);
                    foreach (var b in all) if (a.id != b.id) Assert.Greater((a.pos - b.pos).magnitude, 0.45f * (a.size + b.size), w.name);
                }
            }
            var pads = GpuFloraLayout.GiantPads(p, kinds[(int)GpuFloraLayout.WaterKind.GiantPad].size, 9, Ground);
            Assert.GreaterOrEqual(pads.Count, 5);
            foreach (var a in pads)
            {
                Assert.IsTrue(GpuFloraLayout.InPond(a.pos.x, a.pos.z));
                foreach (var b in pads) if (a.id != b.id) Assert.Greater((a.pos - b.pos).magnitude, a.size + b.size);
                foreach (var w in p.water) if (w.pond && w.kinds[0] != GpuFloraLayout.WaterKind.GiantPad) Assert.IsFalse(GpuFloraLayout.InEllipse(w.centre, w.halfX, w.halfZ, a.pos.x, a.pos.z, a.size), w.name);
            }
            var flowers = GpuFloraLayout.GiantFlowers(p, pads, 4, Ground);
            Assert.GreaterOrEqual(flowers.Count, 2);
            foreach (var f in flowers) Assert.That(1.7f * f.size, Is.InRange(0.25f, 0.4f));
            foreach (var f in flowers) foreach (var a in pads) Assert.Greater(new Vector2(f.pos.x - a.pos.x, f.pos.z - a.pos.z).magnitude, a.size);
        }

        // What CSPose works out per strand must fit what the vertices ask of it.
        [Test]
        public void Strands_FitTheirVertices()
        {
            for (int i = 1; i < 50; i++) Assert.Greater(WaterPlantMeshes.StemAt(i / 49f), WaterPlantMeshes.StemAt((i - 1) / 49f));
            Assert.AreEqual(1f, WaterPlantMeshes.StemAt(1f), 1e-5f);
            for (int k = 0; k < GpuFloraLayout.WaterKindCount; k++)
            {
                var kind = (GpuFloraLayout.WaterKind)k;
                for (int q = 0; q < WaterPlantMeshes.Variants(kind); q++)
                {
                var lods = new WaterPlantMeshes.Shape[WaterPlantMeshes.Lods];
                for (int l = 0; l < lods.Length; l++) lods[l] = WaterPlantMeshes.Build(kind, l, q);
                var strands = WaterPlantMeshes.Strands(kind, lods);
                Assert.LessOrEqual(strands.Length, WaterPlantMeshes.MostStrands);
                if (strands.Length == 0) continue;
                foreach (var o in lods)
                    foreach (var v in o.v)
                    {
                        Assert.That((int)v.stem, Is.InRange(0, strands.Length - 1));
                        var s = strands[(int)v.stem];
                        if (s.off != null) { Assert.LessOrEqual(v.at, s.top + 1e-4f); if (v.at <= 0f) Assert.Less((v.foot - s.off[0]).magnitude, 0.01f); }
                        else { Assert.AreEqual(0f, (v.axis - s.axis).magnitude, 1e-4f); Assert.AreEqual(0f, (v.foot - s.across).magnitude, 1e-4f); Assert.LessOrEqual(Vector3.Dot(v.pos, v.axis), s.longest + 1e-4f); }
                    }
                }
            }
        }

        // Corals and sponges stand still; what grows on a boulder is rooted deeper the bigger the waves get there.
        [Test]
        public void Corals_StandStill_AndRootsStayCovered()
        {
            var kinds = WaterPlantSettings.Defaults();
            foreach (var k in new[] { GpuFloraLayout.WaterKind.TubeSponge, GpuFloraLayout.WaterKind.SeaFan, GpuFloraLayout.WaterKind.StagCoral, GpuFloraLayout.WaterKind.SoftCoral, GpuFloraLayout.WaterKind.BarrelSponge, GpuFloraLayout.WaterKind.TableCoral, GpuFloraLayout.WaterKind.BlackCoral })
            {
                Assert.AreEqual(0f, kinds[(int)k].sway);
                Assert.AreEqual(0f, kinds[(int)k].flutter);
            }
            for (float d = 0f; d < 6f; d += 0.25f) Assert.GreaterOrEqual(GpuFloraLayout.LeastCover(d + 0.25f), GpuFloraLayout.LeastCover(d));
            Assert.Less(GpuFloraLayout.LeastCover(0.3f), 0.2f);
            Assert.Greater(GpuFloraLayout.LeastCover(3f), 0.8f);
        }

        // GemsWater's sea lies at one level everywhere: the land must stand over it and end in a beach on every side.
        [Test]
        public void Land_IsAnIsland()
        {
            for (int side = 0; side < 3; side++)
                for (float a = -60f; a <= 60f; a += 4f)
                {
                    // out over the west, east and north edges
                    float At(float u) => side == 2 ? Ground(a, GpuFloraLayout.FieldNorth + u) : Ground((side == 0 ? -1f : 1f) * (GpuFloraLayout.FieldHalf + u), a + 50f);
                    Assert.Greater(At(-1f), GpuFloraLayout.SeaLevel + 0.4f, $"side {side} at {a}");
                    Assert.Less(At(36f), GpuFloraLayout.SeaLevel - 2f, $"side {side} at {a}");
                    for (float u = -4f; u < 36f; u += 0.25f) Assert.Less(Mathf.Abs(At(u + 0.25f) - At(u)), 0.25f, $"too steep, side {side} at {a}, {u} m out");
                }
            for (float x = -64f; x <= 64f; x += 1f)
                for (float z = -50f; z <= GpuFloraLayout.FieldNorth; z += 1f)
                    if (!GpuFloraLayout.InPond(x, z) && GpuFloraLayout.PondE(x, z) > 1.3f) Assert.Greater(Ground(x, z), GpuFloraLayout.StillLevel(x, z) + 0.05f, $"water over the garden at ({x}, {z})");
        }

        // The swell's clock runs evenly and comes round once a period.
        [Test]
        public void Surge_KeepsItsPeriod()
        {
            double a = 0, sum = 0;
            for (int i = 0; i < 600; i++)
            {
                float dt = i % 3 == 0 ? 0.03f : 0.01f;
                double b = SeaSurge.Turn(a, dt, 6f), d = b - a;
                if (d < 0) d += 2.0 * System.Math.PI;
                Assert.AreEqual(2.0 * System.Math.PI * dt / 6f, d, 1e-5);
                sum += d; a = b;
            }
            Assert.AreEqual(10.0 / 6.0, sum / (2.0 * System.Math.PI), 1e-3);
        }

        // Let go near the surface one floats up and rides the waves.
        [Test]
        public void Swimmer_RidesTheSwell()
        {
            var k = LabSwimmer.Settings.Default;
            var s = new LabSwimmer.State { pos = new Vector3(0f, GpuFloraLayout.SeaLevel - 0.4f, -100f), swimming = true };
            const float dt = 1f / 60f;
            float t = 0f, worst = 0f;
            for (int i = 0; i < 60 * 12; i++, t += dt)
            {
                float lift = 0.25f * Mathf.Sin(2f * Mathf.PI * t / 3.5f), was = s.pos.y;
                s = LabSwimmer.Step(s, default, dt, Ground, GpuFloraLayout.FlatWater, null, GpuFloraLayout.KeepIn, k, (x, z) => lift);
                Assert.IsTrue(s.swimming);
                Assert.Less(Mathf.Abs(s.pos.y - was), 0.05f);
                if (t > 4f) worst = Mathf.Max(worst, Mathf.Abs(s.pos.y - (GpuFloraLayout.SeaLevel + lift + k.floatAbove)));
            }
            Assert.Less(worst, 0.25f);
        }

        // Walks in from the beach, swims down to the kelp and back out: never through the floor, no jump, no flicker.
        [Test]
        public void Swimmer_InDownAndOut()
        {
            var k = LabSwimmer.Settings.Default;
            var s = new LabSwimmer.State { pos = new Vector3(0f, 0f, -60f) };
            const float dt = 1f / 60f;
            int changes = 0;
            float last = Ground(0f, -60f) + k.eyeHeight;
            s.pos.y = last;
            for (int i = 0; i < 60 * 80; i++)
            {
                bool back = i > 60 * 36, was = s.swimming;
                if (!s.swimming)
                {
                    s.pos.z += (back ? 4f : -4f) * dt;
                    s.pos.y = Ground(s.pos.x, s.pos.z) + k.eyeHeight;
                    s.swimming = LabSwimmer.ShouldSwim(s.pos, Ground(s.pos.x, s.pos.z), GpuFloraLayout.FlatWater(s.pos.x, s.pos.z), k);
                }
                else
                    s = LabSwimmer.Step(s, new LabSwimmer.Wish { move = Vector2.up, yaw = back ? 0f : 180f, pitch = back ? -10f : 25f }, dt, Ground, GpuFloraLayout.FlatWater, null, GpuFloraLayout.KeepIn, k);
                if (s.swimming != was) changes++;
                Assert.GreaterOrEqual(s.pos.y, Ground(s.pos.x, s.pos.z) + k.floorGap - 1e-3f);
                Assert.Less(Mathf.Abs(s.pos.y - last), 0.12f, $"a jump at z {s.pos.z:F1}");
                last = s.pos.y;
                if (back && s.pos.z > -58f) break;
            }
            Assert.AreEqual(2, changes, "in once, out once");
            Assert.Greater(s.pos.z, -60f);
        }
    }
}
