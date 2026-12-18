using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 2 of the cave plan: the carve step in PlanetField / BiomeDensityField.
    // One seed per test (the CaveSettings defaults, seed 4242).
    public class CaveFieldTests
    {
        const string kWorldPath = "Assets/TerrainGen/Config/BiomeWorld.asset";
        const float kPlanetR = 100000f;

        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        T Make<T>() where T : ScriptableObject
        {
            var o = ScriptableObject.CreateInstance<T>();
            _made.Add(o);
            return o;
        }

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _made.Clear();
        }

        static BiomeDensityField LoadWorld()
        {
            var w = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWorldPath);
            Assert.IsNotNull(w, kWorldPath);
            return w;
        }

        PlanetField Planet(DensityField surface, CaveSettings caves, float radius = kPlanetR)
        {
            var pf = Make<PlanetField>();
            pf.surface = surface;
            pf.radius = radius;
            pf.center = Vector3.zero;
            pf.caves = caves;
            return pf;
        }

        static Vector3 RandomDir(System.Random rng)
        {
            while (true)
            {
                var v = new Vector3((float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f, (float)rng.NextDouble() * 2f - 1f);
                float m = v.magnitude;
                if (m > 0.1f && m <= 1f) return v / m;
            }
        }

        static float Hills(Vector3 p) => -p.y + 30f * Mathf.Sin(p.x / 70f) * Mathf.Cos(p.z / 90f);

        // ------------------------------------------------------------------

        [Test]
        public void Disabled_IsBitIdentical()
        {
            var world = LoadWorld();
            var off = Make<CaveSettings>();
            off.enabled = false;
            var none = Planet(world, null);
            var disabled = Planet(world, off);

            // flat: the world used directly, on a copy so the asset stays clean
            var flatDisabled = UnityEngine.Object.Instantiate(world);
            _made.Add(flatDisabled);
            flatDisabled.caves = off;

            var rng = new System.Random(11);
            for (int i = 0; i < 500; i++)
            {
                float alt = (float)rng.NextDouble() * 500f - 250f;
                Vector3 p = RandomDir(rng) * (kPlanetR + alt);
                float a = none.Sample(p, 0f), b = disabled.Sample(p, 0f), u = none.SampleUncarved(p, 0f);
                Assert.AreEqual(a, b, $"planet {p}");
                Assert.AreEqual(u, a, $"planet uncarved {p}");

                var f = new Vector3((float)rng.NextDouble() * 4000f - 2000f, alt, (float)rng.NextDouble() * 4000f - 2000f);
                Assert.AreEqual(world.Sample(f, 0f), flatDisabled.Sample(f, 0f), $"flat {f}");
            }
        }

        [Test]
        public void OutsideBand_IsBitIdentical()
        {
            var world = LoadWorld();
            var s = Make<CaveSettings>();
            s.pSkylight = 0f; // skylights reach to +600 by design; everything else stays in the band
            s.pEntrance = 0f; // so do cliff mouths (Task 5): they open at the surface
            var on = Planet(world, s);
            var off = Planet(world, null);
            float lo = Mathf.Min(s.levels) - 60f, hi = Mathf.Max(s.levels) + 60f;

            var rng = new System.Random(12);
            int solid = 0;
            for (int i = 0; i < 500; i++)
            {
                bool above = (i & 1) == 0;
                float alt = above ? hi + 0.01f + (float)rng.NextDouble() * 400f : lo - 0.01f - (float)rng.NextDouble() * 300f;
                Vector3 p = RandomDir(rng) * (kPlanetR + alt);
                float a = on.Sample(p, 0f), b = off.Sample(p, 0f);
                Assert.AreEqual(b, a, $"alt {alt} at {p}");
                if (above && b > 0f) solid++;
            }
            Debug.Log($"[CaveFieldTests] OutsideBand: {solid} solid points above the band");
        }

        [Test]
        public void CavernCentre_IsAir()
        {
            var s = Make<CaveSettings>();
            var ground = Make<PlaneField>(); // flat ground at local height 0
            var planet = Planet(ground, s);
            var frame = CaveFrame.Planet(Vector3.zero, kPlanetR);
            var net = s.Network(frame);

            int cy = Mathf.FloorToInt((kPlanetR + s.shellAlt) / s.cellSize);
            int checkedCount = 0;
            for (int y = cy - 1; y <= cy + 1; y++)
                for (int x = -8; x <= 8 && checkedCount < 10; x++)
                    for (int z = -8; z <= 8 && checkedCount < 10; z++)
                    {
                        if (!net.TryGetNode(new Vector3Int(x, y, z), out var n) || !n.cavern) continue;
                        if (s.levels[n.level] > -40f) continue; // 40 m or more below the surface
                        Vector3 p = n.pos + frame.Up(n.pos) * 1f;
                        Assert.Less(planet.Sample(p, 0f), 0f, $"cavern centre {n.pos} radii {n.radii}");
                        checkedCount++;
                    }
            Assert.Greater(checkedCount, 0, "no cavern found near the pole");
        }

        [Test]
        public void Roof_RemainsUnderFlatGround()
        {
            var s = Make<CaveSettings>();
            s.levels = new[] { -8f };
            s.pSkylight = 0f; // skylights open the roof on purpose
            var net = new CaveNetwork(s, CaveFrame.Flat);
            Func<Vector3, float> ground = q => -q.y; // HeightAt = 0

            var rng = new System.Random(13);
            int carvedBelow = 0;
            for (int i = 0; i < 20000; i++)
            {
                var p = new Vector3((float)rng.NextDouble() * 1600f - 800f, (float)rng.NextDouble() * 50f - 30f,
                                    (float)rng.NextDouble() * 1600f - 800f);
                float b = ground(p), c = net.Carve(p, b, 0f, ground);
                if (p.y > -s.roofMin)
                    Assert.GreaterOrEqual(c, b, $"roof broken at {p}");
                else if (c < 0f && b > 0f) carvedBelow++;
            }
            Assert.Greater(carvedBelow, 0, "the caves carved nothing, so the roof check proves nothing");
        }

        [Test]
        public void Roof_ScalesWithDensityPerMetre()
        {
            // Density 2 per metre (like the Mountain biome): with roofScale 2
            // the gate still leaves roofMin metres of real rock.
            var s = Make<CaveSettings>();
            s.levels = new[] { -8f };
            s.pSkylight = 0f;
            var net = new CaveNetwork(s, CaveFrame.Flat);
            Func<Vector3, float> ground = q => 2f * (0f - q.y);

            var rng = new System.Random(16);
            int carvedBelow = 0;
            for (int i = 0; i < 20000; i++)
            {
                var p = new Vector3((float)rng.NextDouble() * 1600f - 800f, (float)rng.NextDouble() * 50f - 30f,
                                    (float)rng.NextDouble() * 1600f - 800f);
                float b = ground(p), c = net.Carve(p, b, 0f, ground, 2f);
                if (p.y < 0f && p.y > -s.roofMin)
                    Assert.Greater(c, 0f, $"roof broken at {p} (base {b})");
                else if (p.y <= -s.roofMin && c < 0f) carvedBelow++;
            }
            Assert.Greater(carvedBelow, 0, "the caves carved nothing, so the roof check proves nothing");
        }

        [Test]
        public void Planet_CaveIdenticalAcrossCubeEdge()
        {
            // A small planet keeps float positions precise enough for 1e-3.
            const float R = 2000f;
            var s = Make<CaveSettings>();
            var frame = CaveFrame.Planet(Vector3.zero, R);
            var net = new CaveNetwork(s, frame);
            Vector3 edge = new Vector3(1f, 1f, 0f).normalized;

            Vector3 c = edge * (R + s.shellAlt) / s.cellSize;
            int cx = Mathf.FloorToInt(c.x), cyy = Mathf.FloorToInt(c.y), cz = Mathf.FloorToInt(c.z);
            CaveNode best = default;
            float bestDot = -2f;
            for (int x = cx - 3; x <= cx + 3; x++)
                for (int y = cyy - 3; y <= cyy + 3; y++)
                    for (int z = cz - 4; z <= cz + 4; z++)
                        if (net.TryGetNode(new Vector3Int(x, y, z), out var n) && n.cavern)
                        {
                            float d = Vector3.Dot(n.pos.normalized, edge);
                            if (d > bestDot) { bestDot = d; best = n; }
                        }
            Assert.Greater(bestDot, 0.99f, "no cavern close to the cube edge");

            // The same hash-derived cavern at a cube-face centre.
            CaveNode face = best;
            face.pos = frame.AtAltitude(new Vector3(0f, R, 0f), frame.Altitude(best.pos));

            net.NodeBasis(best, out var e1, out var up, out var e2);
            net.NodeBasis(face, out var f1, out var fu, out var f2);
            var rng = new System.Random(14);
            float maxDiff = 0f;
            int inside = 0;
            for (int i = 0; i < 300; i++)
            {
                var L = new Vector3(((float)rng.NextDouble() * 2f - 1f) * 1.3f * best.radii.x,
                                    ((float)rng.NextDouble() * 2f - 1f) * 1.3f * best.radii.y,
                                    ((float)rng.NextDouble() * 2f - 1f) * 1.3f * best.radii.z);
                float a = net.CavernSdf(best, best.pos + e1 * L.x + up * L.y + e2 * L.z);
                float b = net.CavernSdf(face, face.pos + f1 * L.x + fu * L.y + f2 * L.z);
                maxDiff = Mathf.Max(maxDiff, Mathf.Abs(a - b));
                if (a < 0f) inside++;
            }
            Assert.LessOrEqual(maxDiff, 1e-3f);
            Assert.Greater(inside, 0);
        }

        [Test]
        public void BruteForce_MatchesNeighbourhood()
        {
            var s = Make<CaveSettings>();
            var rng = new System.Random(15);

            // flat: points around random shell nodes, so most of them are near caves
            var flat = new CaveNetwork(s, CaveFrame.Flat);
            int changed = 0;
            for (int i = 0; i < 300; i++)
            {
                var cell = new Vector3Int(rng.Next(-20, 20), -1, rng.Next(-20, 20));
                Assert.IsTrue(flat.IsShellCell(cell), $"{cell} is not a shell cell");
                if (!flat.TryGetNode(cell, out var n)) continue;   // Task 5d: some shell cells hold no node (nodeDropout)
                var p = n.pos + new Vector3((float)rng.NextDouble() * 160f - 80f, 0f, (float)rng.NextDouble() * 160f - 80f);
                p.y = (float)rng.NextDouble() * 215f - 205f;
                float b = Hills(p);
                float got = flat.Carve(p, b, 0f, Hills), want = flat.CarveReference(p, b, 0f, Hills, 2);
                Assert.AreEqual(want, got, $"flat {p}");
                if (got != b) changed++;
            }
            Assert.Greater(changed, 0, "no point was near a cave");

            // planet: near a cube corner, where the shell crosses lattice layers
            var frame = CaveFrame.Planet(Vector3.zero, kPlanetR);
            var planet = new CaveNetwork(s, frame);
            Func<Vector3, float> sphere = q => -frame.Altitude(q);
            Vector3 corner = new Vector3(1f, 1f, 1f).normalized;
            for (int i = 0; i < 300; i++)
            {
                var off = new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f) * 1500f;
                Vector3 p = (corner * kPlanetR + off).normalized * (kPlanetR + (float)rng.NextDouble() * 215f - 205f);
                float b = sphere(p);
                Assert.AreEqual(planet.CarveReference(p, b, 0f, sphere, 2), planet.Carve(p, b, 0f, sphere), $"planet {p}");
            }
        }

        [Test]
        public void Flat_GradientAndSampleGrid_BitIdentical_FarFromCaves()
        {
            // Caves on, flat world: surface normals and grids where no cave
            // reaches stay exactly the caves-off values (review I2).
            var world = UnityEngine.Object.Instantiate(LoadWorld());
            _made.Add(world);
            var s = Make<CaveSettings>();
            var net = s.Network(CaveFrame.Flat, world);   // the network the world carves with (cliff mouths use its ground)
            float cap = net.AirCap;
            const float eps = 0.5f, fw = 1f, step = 2f;
            const int N = 4;
            float top = 900f, bottom = -500f;
            if (world.TryGetHeightBounds(out float minH, out float maxH)) { top = maxH + 10f; bottom = minH - 10f; }

            var rng = new System.Random(19);
            var pts = new List<Vector3>();
            for (int tries = 0; tries < 3000 && pts.Count < 300; tries++)
            {
                float x = (float)rng.NextDouble() * 6000f - 3000f, z = (float)rng.NextDouble() * 6000f - 3000f;
                world.caves = null;
                if (!SurfaceY(world, x, z, top, bottom, out float y)) continue;
                var p = new Vector3(x, y, z);
                if (y < net.BandLow || y > net.SkyTop) continue; // only where the old code switched paths
                // far from every primitive: the ungated air at p is at the
                // cut-off (>= 24 m), so within the grid's few metres it stays
                // far above the near-surface carve threshold (dBase + blend)
                if (net.AirSdf(p, 0f) < cap) continue;
                pts.Add(p);
            }
            Assert.AreEqual(300, pts.Count, "not enough surface points far from caves");

            var gOff = new Vector3[pts.Count];
            var gridOff = new float[pts.Count][];
            world.caves = null;
            int fastPath = 0; // points where the pre-cave path is not plain central differences
            for (int i = 0; i < pts.Count; i++)
            {
                Vector3 p = pts[i];
                gOff[i] = world.Gradient(p, eps, fw);
                var cd = new Vector3(
                    world.Sample(p + new Vector3(eps, 0, 0), fw) - world.Sample(p - new Vector3(eps, 0, 0), fw),
                    world.Sample(p + new Vector3(0, eps, 0), fw) - world.Sample(p - new Vector3(0, eps, 0), fw),
                    world.Sample(p + new Vector3(0, 0, eps), fw) - world.Sample(p - new Vector3(0, 0, eps), fw)) / (2f * eps);
                if (cd.x != gOff[i].x || cd.y != gOff[i].y || cd.z != gOff[i].z) fastPath++; // exact, not Vector3 ==
                gridOff[i] = new float[N * N * N];
                world.SampleGrid(pts[i] - Vector3.one * step, N, N, N, step, gridOff[i]);
            }
            world.caves = s;
            for (int i = 0; i < pts.Count; i++)
            {
                Vector3 g = world.Gradient(pts[i], eps, fw);
                Assert.IsTrue(g.x == gOff[i].x && g.y == gOff[i].y && g.z == gOff[i].z,
                    $"gradient at {pts[i]}: {g.x:R},{g.y:R},{g.z:R} vs caves off {gOff[i].x:R},{gOff[i].y:R},{gOff[i].z:R}");
                var grid = new float[N * N * N];
                world.SampleGrid(pts[i] - Vector3.one * step, N, N, N, step, grid);
                for (int j = 0; j < grid.Length; j++)
                    Assert.AreEqual(gridOff[i][j], grid[j], $"grid sample {j} near {pts[i]}");
            }
            // teeth: plain central differences everywhere in range (the old
            // caves-on path) would have changed these normals
            Assert.Greater(fastPath, 0, "every point used central differences anyway");
        }

        [Test]
        public void FlatWorld_SampleGridMatchesSample()
        {
            var world = UnityEngine.Object.Instantiate(LoadWorld());
            _made.Add(world);
            var s = Make<CaveSettings>();
            world.caves = s;
            var net = s.Network(CaveFrame.Flat);

            // a cavern with rock above it in this world
            CaveNode node = default;
            bool found = false;
            for (int x = -10; x <= 10 && !found; x++)
                for (int z = -10; z <= 10 && !found; z++)
                    if (net.TryGetNode(new Vector3Int(x, -1, z), out var n) && n.cavern
                        && world.SampleUncarved(n.pos + Vector3.up * 30f, 0f) > 0f)
                    { node = n; found = true; }
            Assert.IsTrue(found, "no buried cavern near the origin");

            const int N = 9;
            const float step = 4f;
            Vector3 origin = node.pos - Vector3.one * (step * (N - 1) * 0.5f);
            var grid = new float[N * N * N];
            world.SampleGrid(origin, N, N, N, step, grid);
            int i = 0, air = 0;
            for (int z = 0; z < N; z++)
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++, i++)
                    {
                        Vector3 p = origin + new Vector3(x, y, z) * step;
                        Assert.AreEqual(world.Sample(p, step), grid[i], 1e-3f, $"{p}");
                        if (grid[i] < 0f) air++;
                    }
            Assert.Greater(air, 0, "the grid around the cavern has no air");
        }

        [Test]
        public void DensityScale_PerBiome()
        {
            // The gate reads dBase / densityPerMetre as metres of rock
            // (roofMin = 6 m). That holds where |gradient| / densityPerMetre
            // ~ 1 under the surface. If a biome fails, set its
            // Biome.densityPerMetre; do not loosen this assert.
            var world = LoadWorld();
            var report = new System.Text.StringBuilder();
            bool ok = true;
            for (int b = 0; b < world.BiomeCount; b++)
            {
                var biome = world.biomes[b];
                if (biome == null || biome.terrain == null) continue;
                DensityField f = biome.terrain;
                float top = 900f, bottom = -500f;
                if (f.TryGetHeightBounds(out float minH, out float maxH)) { top = maxH + 10f; bottom = minH - 10f; }

                var g = new List<float>();
                for (int k = 0; k < 12; k++)
                {
                    float x = k * 211.3f - 1200f, z = k * 157.9f - 900f;
                    if (!SurfaceY(f, x, z, top, bottom, out float ys)) continue;
                    g.Add(f.Gradient(new Vector3(x, ys - 30f, z), 0.5f, 0f).magnitude);
                }
                if (g.Count == 0) { report.Append($"{biome.name}: no surface found; "); ok = false; continue; }
                g.Sort();
                float med = g[g.Count / 2];
                float scaled = med / biome.densityPerMetre;
                report.Append($"{biome.name}: median {med:F3} (min {g[0]:F3}, max {g[g.Count - 1]:F3}), densityPerMetre {biome.densityPerMetre:F2} -> {scaled:F3}; ");
                if (scaled < 0.5f || scaled > 2f) ok = false;
            }
            Debug.Log("[CaveFieldTests] |grad| 30 m below the surface: " + report);
            Assert.IsTrue(ok, report.ToString());
        }

        // Highest density crossing in the column (first solid sample from the top, bisected).
        // Search range: the field's own TryGetHeightBounds +-10 m, widened if it turns out too tight.
        static bool SurfaceY(DensityField f, float x, float z, float top, float bottom, out float y)
        {
            y = 0f;
            // Start in air: if the claimed top is solid, climb until it is not.
            float prevY = top, prev = f.Sample(new Vector3(x, top, z), 0f);
            for (int i = 0; i < 40 && prev > 0f; i++) { prevY += 250f; prev = f.Sample(new Vector3(x, prevY, z), 0f); }
            if (prev > 0f) return false; // solid all the way up
            // 2 m steps; the scan runs 1000 m past the claimed bottom in case it is optimistic.
            float stop = bottom - 1000f;
            for (float yy = prevY - 2f; yy >= stop; yy -= 2f)
            {
                float d = f.Sample(new Vector3(x, yy, z), 0f);
                if (d > 0f)
                {
                    float hiY = prevY, loY = yy;
                    for (int i = 0; i < 24; i++)
                    {
                        float m = 0.5f * (hiY + loY);
                        if (f.Sample(new Vector3(x, m, z), 0f) > 0f) loY = m; else hiY = m;
                    }
                    y = 0.5f * (hiY + loY);
                    return true;
                }
                prevY = yy;
            }
            return false;
        }
    }
}
