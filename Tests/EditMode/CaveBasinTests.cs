using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Caves Task 4c: open-sky lake basins in the carve pipeline. One seed per
    // test (the CaveSettings default, 4242). The CPU tests use an analytic
    // ground (a gently tilted plane) so the bowl is all that shapes the
    // shore; the GPU parity grid uses the WaterLab world at the lab lake.
    public class CaveBasinTests
    {
        const string kWaterLabWorld = "Assets/TerrainGen/Config/WaterLab/WaterLabWorld.asset";

        // y = h0 + sx x, solid below. No height bounds (a tilted plane has
        // none), so rims are searched over +-2 km.
        sealed class TiltedGround : ICaveGround
        {
            public float h0 = 3f, sx = 0.05f;
            public float SampleUncarved(Vector3 p, float fw) => h0 + sx * p.x - p.y;
            public bool TryGetSurfaceAltitudes(out float lo, out float hi) { lo = hi = 0f; return false; }
        }

        // Gentle waves (amplitude `amp`) on plains, with 25 m ridges every
        // 400 m along x and z (40 m flanks, ~32 degrees) for the basins' banks
        // to cut; round y = 0 (flat) or the sphere of radius R about the
        // origin (planet, by world x and z).
        sealed class RidgedGround : ICaveGround
        {
            public bool planet;
            public float radius = 100000f, amp = 0.5f;
            static float Ridge(float u) { float f = u / 400f - Mathf.Floor(u / 400f); return 25f * Mathf.Clamp01((Mathf.Abs(f - 0.5f) - 0.35f) / 0.1f); }
            float H(Vector3 p) => amp * Mathf.Sin(p.x / 90f) * Mathf.Cos(p.z / 70f) + Ridge(p.x) + Ridge(p.z);
            public float SampleUncarved(Vector3 p, float fw) => planet ? radius + H(p) - p.magnitude : H(p) - p.y;
            public bool TryGetSurfaceAltitudes(out float lo, out float hi) { lo = -amp; hi = amp + 50f; return true; }
        }

        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _made.Clear();
        }

        // Basins only (the WaterLab configuration), plus the given basins.
        CaveSettings BasinsOnly(params LakeBasinDesc[] basins)
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            s.tunnels = false;
            s.pCavern = 0f;
            s.pEntrance = 0f;
            s.pSkylight = 0f;
            s.lakeBasins = new List<LakeBasinDesc>(basins);
            return s;
        }

        // The lab lake's size class (CaveAssetBuilder: 20 x 15 m, 4 m deep), here at xz.
        static LakeBasinDesc Lake(float x, float z)
            => new LakeBasinDesc { position = new Vector3(x, 0f, z), radii = new Vector2(20f, 15f), depth = 4f, yaw = 20f, flatFloor = 0f, floorNoise = 0.3f };

        static float Carved(CaveNetwork net, ICaveGround g, Vector3 p)
        {
            Func<Vector3, float> b = q => g.SampleUncarved(q, 0f);
            return net.Carve(p, b(p), 0f, b, 1f);
        }

        // The topmost carved surface on the vertical through xz, scanned down
        // from hi in 0.25 m steps and bisected; NaN if none in [lo, hi].
        static float SurfaceY(CaveNetwork net, ICaveGround g, float x, float z, float lo, float hi)
        {
            if (Carved(net, g, new Vector3(x, hi, z)) > 0f) return float.NaN;
            for (float a = hi; a > lo; a -= 0.25f)
            {
                float c = a - 0.25f;
                if (Carved(net, g, new Vector3(x, c, z)) <= 0f) continue;
                float solid = c, air = a;
                for (int i = 0; i < 30; i++)
                {
                    float m = 0.5f * (solid + air);
                    if (Carved(net, g, new Vector3(x, m, z)) > 0f) solid = m; else air = m;
                }
                return 0.5f * (solid + air);
            }
            return float.NaN;
        }

        [Test]
        public void Basin_IsOpenToSky_AndWalkableShore()
        {
            // far from the origin on purpose: the carve is origin-relative
            var centre = new Vector3(4700f, 0f, -2300f);
            var g = new TiltedGround();
            g.h0 = 3f - g.sx * centre.x;   // ground at y = 3 over the centre, rising 2.9 degrees toward +x
            var s = BasinsOnly(Lake(centre.x, centre.z));
            var net = s.Network(CaveFrame.Flat, g);
            Assert.IsTrue(net.TryGetBasin(0, out Vector3 rim, out Vector3 rd), "the basin was not placed");
            Assert.AreEqual(3f, rim.y, 0.01f, "the rim does not follow the ground at the centre");

            // the bed: about `depth` below the rim (bed noise 0.3 m)
            // the deepest point along the fall line (5c review I3: it sits a
            // little toward the low side, not at the centre)
            float bed = float.MaxValue, bedX = rim.x;
            for (float dx = -10f; dx <= 10f; dx += 0.5f)
            {
                float y = SurfaceY(net, g, rim.x + dx, rim.z, rim.y - 10f, rim.y + 12f);
                if (y < bed) { bed = y; bedX = rim.x + dx; }
            }
            Assert.AreEqual(rim.y - rd.y, bed, 0.5f, "bed depth at the deepest point");

            // open to the sky: nothing solid above the bed up to 600 m
            for (float y = bed + 0.3f; y < 600f; y += 0.5f)
                Assert.LessOrEqual(Carved(net, g, new Vector3(bedX, y, rim.z)), 0f, $"solid above the bed at y = {y}");

            // walkable: the surface along 16 radii (0.5 m steps, out past the
            // bank) never climbs more than 35 degrees
            float worst = 0f;
            Vector3 worstAt = default;
            for (int k = 0; k < 16; k++)
            {
                float ang = k * Mathf.PI / 8f;
                var dir = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang));
                float prev = float.NaN;
                for (float t = 0f; t <= 44f; t += 0.5f)
                {
                    Vector3 xz = rim + dir * t;
                    float h = SurfaceY(net, g, xz.x, xz.z, rim.y - 10f, rim.y + 12f);
                    Assert.IsFalse(float.IsNaN(h), $"no surface at {xz}");
                    if (!float.IsNaN(prev))
                    {
                        float deg = Mathf.Atan(Mathf.Abs(h - prev) / 0.5f) * Mathf.Rad2Deg;
                        if (deg > worst) { worst = deg; worstAt = xz; }
                    }
                    prev = h;
                }
            }
            Debug.Log($"[CaveBasinTests] steepest shore step {worst:F1} deg at {worstAt}");
            Assert.LessOrEqual(worst, 35f, $"shore too steep at {worstAt}");
        }

        // Review I1: hashed basins (pLakeBasin = 1, long semi-axes up to 120 m,
        // so elliptical draws reach far past the isotropic clamp) must stay
        // inside the 3x3x3 neighbourhood. Checked directly (every basin's
        // reach <= the clearance) and through the carve: Carve (the cached
        // radius-1 lists) equals the radius-2 reference round every node. Flat,
        // and on the planet where up is oblique to the lattice ((1,1,1)/sqrt 3:
        // the tightest clearance).
        [Test]
        public void HashedBasins_MatchReference_FlatAndPlanet()
        {
            foreach (bool planet in new[] { false, true })
            {
                string where = planet ? "planet" : "flat";
                var g = new RidgedGround { planet = planet };
                var s = BasinsOnly();
                s.pLakeBasin = 1f;
                s.basinRadius = new Vector2(20f, 120f);
                var frame = planet ? CaveFrame.Planet(Vector3.zero, g.radius) : CaveFrame.Flat;
                var net = s.Network(frame, g);
                Func<Vector3, float> baseAt = q => g.SampleUncarved(q, 0f);
                // the shell layer's cells: flat round the origin; planet round the (1,1,1) diagonal
                Vector3 c0 = planet ? new Vector3(1f, 1f, 1f).normalized * (g.radius - 90f) : new Vector3(0f, -90f, 0f);
                var k0 = new Vector3Int(Mathf.FloorToInt(c0.x / 160f), Mathf.FloorToInt(c0.y / 160f), Mathf.FloorToInt(c0.z / 160f));
                int ry = planet ? 3 : 0;
                var rng = new System.Random(7);
                int carved = 0, nodes = 0, basins = 0;
                for (int cz = -3; cz <= 3; cz++)
                    for (int cx = -3; cx <= 3; cx++)
                        for (int cy = -ry; cy <= ry; cy++)
                        {
                            if (!net.TryGetNode(k0 + new Vector3Int(cx, cy, cz), out var n)) continue;
                            nodes++;
                            if (net.HashedBasinReach(n, out float reach, out float clearance))
                            {
                                basins++;
                                Assert.LessOrEqual(reach, clearance, $"{where}: the basin of cell {n.cell} reaches {reach:F1} m, past the {clearance:F1} m clearance");
                            }
                            for (int k = 0; k < 40; k++)
                            {
                                // round the node's column, out past the largest bank, near the ground
                                float ang = (float)rng.NextDouble() * 2f * Mathf.PI, rad = (float)rng.NextDouble() * 260f;
                                float alt = (float)rng.NextDouble() * 30f - 6f;
                                Vector3 up = planet ? n.pos.normalized : Vector3.up;
                                CaveSdf.Basis(up, out Vector3 e1, out Vector3 e2);
                                Vector3 xz = n.pos + (e1 * Mathf.Cos(ang) + e2 * Mathf.Sin(ang)) * rad;
                                Vector3 p = frame.AtAltitude(xz, alt);
                                float d = baseAt(p);
                                float c = net.Carve(p, d, 0f, baseAt);
                                float r = net.CarveReference(p, d, 0f, baseAt, 2);
                                if (c != d) carved++;
                                Assert.AreEqual(r, c, 1e-5f, $"{where}: Carve differs from the radius-2 reference at {p}");
                            }
                        }
                Assert.Greater(nodes, 0, $"{where}: no shell node");
                Assert.Greater(basins, 0, $"{where}: no hashed basin was placed");
                Assert.Greater(carved, 0, $"{where}: no sample carved by a hashed basin");
            }
        }

        // Task 5c: the lab lake on the 2.9-degree plane. Beyond any rim (1.38
        // x the long radius, + 6 m for the warp) the carved surface is never
        // below both the ground and the rim (no ring trench), and beyond the
        // shore band it is the ground itself.
        [Test]
        public void Basin_NoRingTrench()
        {
            var centre = new Vector3(4700f, 0f, -2300f);
            var g = new TiltedGround();
            g.h0 = 3f - g.sx * centre.x;
            var net = BasinsOnly(Lake(centre.x, centre.z)).Network(CaveFrame.Flat, g);
            Assert.IsTrue(net.TryGetBasin(0, out Vector3 rim, out _));
            float trench = 0f, outside = 0f;
            for (int k = 0; k < 32; k++)
            {
                float a = k * Mathf.PI / 16f;
                var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                for (float t = 20f * 1.38f + 6f; t <= 60f; t += 0.5f)
                {
                    Vector3 p = rim + dir * t;
                    float ground = g.h0 + g.sx * p.x, h = SurfaceY(net, g, p.x, p.z, rim.y - 10f, rim.y + 12f);
                    trench = Mathf.Max(trench, Mathf.Min(ground, rim.y) - h);
                    if (t >= 1.8f * 20f * 1.38f + 8f) outside = Mathf.Max(outside, Mathf.Abs(h - ground));
                }
            }
            Assert.LessOrEqual(trench, 0.05f, "the carve digs below the ground and the rim outside the lake");
            Assert.LessOrEqual(outside, 0.02f, "the ground is changed beyond the shore band");
        }

        // Review I3: on the 2.9-degree plane (rising toward +x) the bed's
        // deepest point moves to the low side (shallow shelves uphill).
        [Test]
        public void Basin_DeeperDownhill()
        {
            var centre = new Vector3(4700f, 0f, -2300f);
            var g = new TiltedGround();
            g.h0 = 3f - g.sx * centre.x;
            var net = BasinsOnly(Lake(centre.x, centre.z)).Network(CaveFrame.Flat, g);
            Assert.IsTrue(net.TryGetBasin(0, out Vector3 rim, out _));
            // the deepest point along the fall line (x) lies on the low side
            float bestX = 0f, best = float.MaxValue;
            for (float dx = -12f; dx <= 12f; dx += 0.5f)
            {
                float y = SurfaceY(net, g, rim.x + dx, rim.z, rim.y - 10f, rim.y + 12f);
                if (y < best) { best = y; bestX = dx; }
            }
            Assert.Less(bestX, -1f, $"the deepest point is not on the low side (at {bestX:F1} m)");
        }

        // Task 5c: on flat ground the shoreline (where the surface comes
        // within 0.2 m of the rim) along 32 directions, divided by the
        // ellipse's radius there, varies by at least 1.3 x: lobes, not an ellipse.
        [Test]
        public void Basin_OutlineIrregular()
        {
            var g = new TiltedGround { h0 = 3f, sx = 0f };
            var net = BasinsOnly(Lake(60f, 40f)).Network(CaveFrame.Flat, g);
            Assert.IsTrue(net.TryGetBasin(0, out Vector3 rim, out _));
            float yaw = 20f * Mathf.Deg2Rad, lo = float.MaxValue, hi = 0f;
            for (int k = 0; k < 32; k++)
            {
                float a = k * Mathf.PI / 16f;
                var dir = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
                float shore = 0f;
                for (float t = 0f; t < 60f; t += 0.25f)
                {
                    Vector3 p = rim + dir * t;
                    if (SurfaceY(net, g, p.x, p.z, rim.y - 10f, rim.y + 5f) >= rim.y - 0.2f) { shore = t; break; }
                }
                float lx = Mathf.Cos(a - yaw), lz = Mathf.Sin(a - yaw);
                float ratio = shore * Mathf.Sqrt(lx * lx / 400f + lz * lz / 225f);
                lo = Mathf.Min(lo, ratio);
                hi = Mathf.Max(hi, ratio);
            }
            Assert.GreaterOrEqual(hi / lo, 1.3f, $"the shoreline follows the ellipse too closely ({lo:F2} .. {hi:F2} of its radius)");
        }

        [Test, Category("GPU")]
        public void Basin_GpuMatchesCpu()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWaterLabWorld);
            Assert.IsNotNull(asset, kWaterLabWorld);
            var world = UnityEngine.Object.Instantiate(asset);   // a copy, so the asset stays clean
            _made.Add(world);
            world.caves = BasinsOnly(Lake(60f, 40f));            // the lab lake
            var net = world.caves.Network(CaveFrame.Flat, world);
            Assert.IsTrue(net.TryGetBasin(0, out Vector3 rim, out _), "the lab lake was not placed (no ground on its axis?)");

            // 33^3 at 1.5 m = 48 m: the bowl, its shore and the bank
            var st = CaveGpuParityTests.Compare(world, net, rim, 1.5f, "lake basin");
            Assert.Greater(st.carved, 0, "the grid around the basin is not carved, so parity proves nothing");
        }

        [Test]
        public void Basin_SkipBoundsIncludeBasins()
        {
            var g = new TiltedGround();
            var s = BasinsOnly(Lake(60f, 40f));
            var net = s.Network(CaveFrame.Flat, g);
            Assert.IsTrue(net.TryGetBasin(0, out Vector3 rim, out _));

            // every 6 m box near the basin whose samples the basin changes
            // must be kept; one far away is skipped
            var rng = new System.Random(11);
            int changed = 0;
            for (int i = 0; i < 300; i++)
            {
                var c = rim + new Vector3(((float)rng.NextDouble() * 2f - 1f) * 60f, ((float)rng.NextDouble() * 2f - 1f) * 12f,
                                          ((float)rng.NextDouble() * 2f - 1f) * 60f);
                Vector3 bmin = c - Vector3.one * 3f, bmax = c + Vector3.one * 3f;
                bool any = false;
                for (int z = 0; z <= 4 && !any; z++)
                    for (int y = 0; y <= 4 && !any; y++)
                        for (int x = 0; x <= 4 && !any; x++)
                        {
                            Vector3 p = bmin + new Vector3(x, y, z) * 1.5f;
                            if (Carved(net, g, p) != g.SampleUncarved(p, 0f)) any = true;
                        }
                if (!any) continue;
                changed++;
                Assert.IsTrue(net.MayCarve(bmin, bmax), $"box at {c} is carved by the basin but MayCarve says no");
            }
            Assert.Greater(changed, 0, "no sampled box touched the basin");

            Vector3 far = rim + new Vector3(1000f, 0f, 0f);
            Assert.IsFalse(net.MayCarve(far - Vector3.one * 3f, far + Vector3.one * 3f), "a box 1 km away is kept");
            // with nothing underground the band is the basins' alone
            Assert.IsFalse(net.MayCarve(rim + new Vector3(-3f, -200f, -3f), rim + new Vector3(3f, -194f, 3f)), "a box 200 m under the basin is kept");
        }

        [Test]
        public void NoBasins_BitIdentical()
        {
            var g = new TiltedGround { h0 = 200f, sx = 0f };   // rock up to y = 200: every cave is buried

            // without basins (and without cliff mouths, which also take the
            // ground) the ground is ignored: one shared network
            var plain = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(plain);
            plain.pEntrance = 0f;
            Assert.AreSame(plain.Network(CaveFrame.Flat), plain.Network(CaveFrame.Flat, g));

            // a basin 5 km away changes no sample around a cavern near the origin
            var withBasin = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(withBasin);
            withBasin.lakeBasins = new List<LakeBasinDesc> { Lake(5000f, 5000f) };
            withBasin.pEntrance = 0f;
            var a = plain.Network(CaveFrame.Flat);
            var b = withBasin.Network(CaveFrame.Flat, g);
            Assert.IsTrue(b.TryGetBasin(0, out _, out _), "the far basin was not placed");

            CaveNode node = default;
            bool found = false;
            for (int x = -10; x <= 10 && !found; x++)
                for (int z = -10; z <= 10 && !found; z++)
                    if (a.TryGetNode(new Vector3Int(x, -1, z), out var n) && n.cavern) { node = n; found = true; }
            Assert.IsTrue(found, "no cavern near the origin");

            Func<Vector3, float> baseAt = q => g.SampleUncarved(q, 0f);
            int carved = 0;
            for (int z = -8; z <= 8; z++)
                for (int y = -8; y <= 8; y++)
                    for (int x = -8; x <= 8; x++)
                    {
                        Vector3 p = node.pos + new Vector3(x, y, z) * 3f;
                        float d = baseAt(p);
                        float va = a.Carve(p, d, 3f, baseAt), vb = b.Carve(p, d, 3f, baseAt);
                        if (va != d) carved++;
                        Assert.AreEqual(va, vb, 0f, $"a far basin changed the carve at {p}");
                    }
            Assert.Greater(carved, 0, "the grid misses the cavern");
        }
    }
}
