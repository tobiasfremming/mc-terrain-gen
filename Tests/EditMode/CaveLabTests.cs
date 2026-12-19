using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class CaveLabTests
    {
        // The carved field of a network over an analytic ground (positive = solid); `solid` makes it rock everywhere.
        sealed class CarvedWorld : DensityField
        {
            public CaveNetwork net; public ICaveGround g; public bool solid;
            public override float Sample(Vector3 p, float fw)
            {
                if (solid) return 1f;
                System.Func<Vector3, float> b = q => g.SampleUncarved(q, 0f);
                return net.Carve(p, b(p), 0f, b, 1f);
            }
        }

        // F6 stands the player outside a cliff mouth, in air (feet and head), in front of the face, on the ground;
        // with no air anywhere near it finds no spot (the lab then skips the site) rather than put the player in rock.
        [Test]
        public void Lab_MouthStandPoint_IsInAir_NeverInRock()
        {
            var s = CaveOpeningTests.AllEntrances();
            var g = new CaveOpeningTests.CliffGround();
            var net = s.Network(CaveFrame.Flat, g);
            Assert.IsTrue(CaveOpeningTests.FirstMouth(net, 6, out _, out var m), "no mouth on the test cliff");
            var w = ScriptableObject.CreateInstance<CarvedWorld>();
            w.net = net; w.g = g;

            Assert.IsTrue(CaveLab.FindMouthStand(w, m, out Vector3 pos, out Vector3 look), "no stand point outside the mouth");
            Assert.IsTrue(CaveLab.IsStandable(w, pos), $"the stand point {pos} is not in air");
            Assert.Greater(Vector3.Dot(pos - m.face, m.outward), m.radius, "not standing outside the face");
            Assert.AreEqual(m.floorAlt + CaveLab.StandClearance, pos.y, 1.5f, "not standing on the foot ground");
            Assert.AreEqual(m.face, look);

            w.solid = true;
            Assert.IsFalse(CaveLab.FindMouthStand(w, m, out _, out _), "found a stand point in solid rock");
            Vector3 p = pos;
            Assert.IsFalse(CaveLab.MakeStandable(w, ref p), "made a point in solid rock standable");
            Object.DestroyImmediate(w);
            Object.DestroyImmediate(s);
        }

        // The lab's entrance list (CaveLab.FindSites on CaveLabWorld with its CaveSettings, within the lab's 1500 m):
        // at least 80 % of the mouths breach - the first segment's warped axis is air from inside the cliff out to its
        // start in the open. Also logs how many of the lab's skylights reach the sky (air on the shaft's warped axis
        // from the cavern up to 5 m above the ground) and how many mouths have a stand point.
        [Test]
        public void Lab_MostEntrancesBreach()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(CaveLabSceneBuilder.WorldPath);
            Assert.IsNotNull(world, CaveLabSceneBuilder.WorldPath + " (run Marching Cubes/Labs/Build CaveLab)");
            Assert.IsNotNull(world.caves, "the lab world has no CaveSettings");
            var net = world.caves.Network(CaveFrame.Flat, world);
            var lists = new List<CaveSite>[5];
            for (int i = 0; i < lists.Length; i++) lists[i] = new List<CaveSite>();
            CaveLab.FindSites(world.caves, net, Vector2.zero, 1500f, lists);

            var entrances = lists[(int)CaveSiteKind.Entrance];
            int breach = 0, standable = 0;
            var report = new System.Text.StringBuilder();
            foreach (var site in entrances)
            {
                var m = site.mouth;
                bool ok = CaveLab.MouthBreaches(net, m, q => world.Sample(q, 0f), q => world.SampleUncarved(q, 0f),
                                                out int inRock, out int outside, out Vector3 rock);
                if (ok) breach++;
                if (CaveLab.FindMouthStand(world, m, out _, out _)) standable++;
                report.Append($"\n  mouth {m.face} r {m.radius:F1} cliff {m.cliffHeight:F0} m: {(ok ? "breaches" : $"SEALED ({inRock} samples in rock, {outside} outside, rock at {rock})")}");
            }

            var sky = lists[(int)CaveSiteKind.Skylight];
            int skyOpen = 0;
            foreach (var site in sky)
            {
                if (!net.TrySkylight(site.node, out Vector3 b, out _, out float top)) continue;
                if (!CaveLab.SurfaceAt(q => world.SampleUncarved(q, 0f), b.x, b.z, top, b.y, out float ground)) { skyOpen++; continue; }   // no ground over it
                bool open = true;
                for (float y = b.y; y <= ground + 5f && open; y += 1f)
                    if (world.Sample(net.Unwarped(new Vector3(b.x, y, b.z), 1f), 0f) >= 0f) open = false;
                if (open) skyOpen++;
            }
            Debug.Log($"[CaveLabTests] lab within 1500 m: {breach} of {entrances.Count} cliff mouths breach, {standable} have a stand point; " +
                      $"{skyOpen} of {sky.Count} skylights reach the sky." + report);

            // the controller's first run found 12; fewer than 8 means the site search lost cliffs (review M4)
            Assert.GreaterOrEqual(entrances.Count, 8, "fewer than 8 cliff mouths within the lab's 1500 m");
            Assert.GreaterOrEqual(breach, Mathf.CeilToInt(0.8f * entrances.Count), "fewer than 80 % of the lab's mouths breach");
        }

        // The Design-default settings (the same ones Config/CaveSettings.asset starts from): the lab finds a cavern
        // near the origin, its list is sorted nearest first, and a second scan gives the same answer.
        [Test]
        public void Lab_FindsCavernNearOrigin()
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            var net = s.Network(CaveFrame.Flat);

            List<CaveSite>[] Scan()
            {
                var lists = new List<CaveSite>[5];
                for (int i = 0; i < lists.Length; i++) lists[i] = new List<CaveSite>();
                CaveLab.FindSites(s, net, Vector2.zero, 1500f, lists);
                return lists;
            }

            var a = Scan();
            var caverns = a[(int)CaveSiteKind.Cavern];
            Assert.Greater(caverns.Count, 0, "no cavern within 1500 m of the origin");
            Assert.IsTrue(caverns[0].node.cavern);
            Assert.Greater(caverns[0].node.radii.y, 0f);
            for (int i = 1; i < caverns.Count; i++) Assert.LessOrEqual(caverns[i - 1].distance, caverns[i].distance);
            Assert.Greater(a[(int)CaveSiteKind.Waterfall].Count, 0, "F9 lists the cave waterfalls (fe9e1d9)");

            var b = Scan();
            Assert.AreEqual(caverns.Count, b[(int)CaveSiteKind.Cavern].Count);
            Assert.AreEqual(caverns[0].node.cell, b[(int)CaveSiteKind.Cavern][0].node.cell);
            Object.DestroyImmediate(s);
        }
    
        // Task 7C: at least 3 great caverns within the lab's 1500 m, each in the spec, with a lake.
        [Test]
        public void Lab_GreatCaverns()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(CaveLabSceneBuilder.WorldPath);
            Assert.IsNotNull(world, CaveLabSceneBuilder.WorldPath + " (run Marching Cubes/Labs/Build CaveLab)");
            var net = world.caves.Network(CaveFrame.Flat, world);
            var greats = new List<GreatCavern>();
            net.GreatCavernsNear(Vector2.zero, 1500f, greats);
            var report = new System.Text.StringBuilder();
            foreach (var g in greats)
                report.Append($"\n  great cavern at {g.centre}: {g.Width:F0} x {g.Depth:F0} m, {g.Height:F0} m high, lake {g.LakeArea:F0} m2");
            Debug.Log($"[CaveLabTests] {greats.Count} great caverns within 1500 m" + report);
            Assert.GreaterOrEqual(greats.Count, 3, "fewer than 3 great caverns within the lab's 1500 m");
            foreach (var g in greats)
            {
                Assert.That(Mathf.Max(g.Width, g.Depth), Is.InRange(120f, 300f), "across");
                // feedback C7: low halls 16-28 m (most), fault rifts up to 90 m, classics 30-70 m
                // (round 4b: fault rifts 70-105 m from the ledge to the apex, terraces up to ~100 m landing to lake: tall is intended)
                Assert.That(g.Height, Is.InRange(14f, g.style == 1 || g.style == 3 ? 120f : 92f), "high");
                if (g.style != 1) Assert.Greater(g.LakeArea, 1000f, "no real lake");
            }
        }

        // Task 7C: the F5 path for the first great cavern (the lab's site listing, then the stand point GoTo
        // searches for) finishes in bounded time and finds a spot (an Editor hang on Play once).
        [Test, Timeout(120000)]
        public void Lab_GreatCavernGoTo_Fast()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(CaveLabSceneBuilder.WorldPath);
            Assert.IsNotNull(world, CaveLabSceneBuilder.WorldPath + " (run Marching Cubes/Labs/Build CaveLab)");
            var net = world.caves.Network(CaveFrame.Flat, world);
            var lists = new List<CaveSite>[5];
            for (int i = 0; i < lists.Length; i++) lists[i] = new List<CaveSite>();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            CaveLab.FindSites(world.caves, net, Vector2.zero, 1500f, lists);
            double listing = sw.Elapsed.TotalSeconds;
            var caverns = lists[(int)CaveSiteKind.Cavern];
            Assert.Greater(caverns.Count, 0);
            Assert.IsTrue(caverns[0].great, "F5 does not list a great cavern first");
            sw.Restart();
            var site = caverns[0];
            bool ok = CaveLab.FindStandPoint(world, site.node, out Vector3 pos) && CaveLab.MakeStandable(world, ref pos);
            double stand = sw.Elapsed.TotalSeconds;
            Debug.Log($"[CaveLabTests] great cavern GoTo: listing {listing:F1} s, stand point {stand:F1} s at {pos} ({site.greatCavern.Width:F0} x {site.greatCavern.Depth:F0} m)");
            Assert.IsTrue(ok, "no stand point in the first great cavern");
            Assert.Less(pos.y, site.greatCavern.ceilingAlt, "the stand point is not inside the great cavern");
            Assert.Greater(pos.y, site.greatCavern.floorAlt - 2f, "the stand point is under the great cavern's floor");
            Assert.Less(stand, 20.0, "the stand point search took too long");
        }

        // F9: the lab lists the cave falls (StreamPaths) as waterfall sites, and the first one has a stand point by
        // its pool, looking up at the fall.
        [Test, Timeout(120000)]
        public void Lab_Waterfalls_Listed_WithStand()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(CaveLabSceneBuilder.WorldPath);
            Assert.IsNotNull(world, CaveLabSceneBuilder.WorldPath + " (run Marching Cubes/Labs/Build CaveLab)");
            var net = world.caves.Network(CaveFrame.Flat, world);
            var lists = new List<CaveSite>[5];
            for (int i = 0; i < lists.Length; i++) lists[i] = new List<CaveSite>();
            CaveLab.FindSites(world.caves, net, Vector2.zero, 1500f, lists);
            var falls = lists[(int)CaveSiteKind.Waterfall];
            Assert.Greater(falls.Count, 0, "no waterfall listed within 1500 m");
            int stood = 0;
            for (int i = 0; i < Mathf.Min(3, falls.Count); i++)
                if (CaveLab.FindFallStand(world, falls[i].fall, out Vector3 pos, out Vector3 look))
                {
                    stood++;
                    // round 4: on ground above the pool's water, never in the passage under its rim
                    var fl = falls[i].fall;
                    float water = fl.poolRadius > 0f ? fl.pool.y - 0.1f : fl.bottom.y - 0.5f;
                    Assert.Greater(pos.y - CaveLab.StandClearance, water + 0.2f, $"fall {i}: the stand {pos} is below the pool's water {water:F2}");
                }
            Debug.Log($"[CaveLabTests] {falls.Count} waterfalls listed; {stood} of the first {Mathf.Min(3, falls.Count)} have a stand point");
            Assert.Greater(stood, 0, "no stand point at any of the first waterfalls");
        }

        // Feedback C9: the nearest terrace cavern of the lab world: every rimstone pool holds water at its level when
        // poured as the lab pours plunge pools (WaterCaveLakes), and its flows come out of StreamPaths.
        [Test, Timeout(300000)]
        public void Lab_TerracePools_HoldWater()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(CaveLabSceneBuilder.WorldPath);
            Assert.IsNotNull(world, CaveLabSceneBuilder.WorldPath + " (run Marching Cubes/Labs/Build CaveLab)");
            var net = world.caves.Network(CaveFrame.Flat, world);
            var terraces = new List<CaveTerrace>();
            net.TerracesNear(Vector2.zero, 6000f, terraces);
            Assert.Greater(terraces.Count, 0, "no terrace cavern within 6 km");
            terraces.Sort((a, b) => a.endLake.centre.sqrMagnitude.CompareTo(b.endLake.centre.sqrMagnitude));
            var t = terraces[0];
            int ok = 0;
            var log = new System.Text.StringBuilder();
            foreach (var p in t.pools)
            {
                var r = WaterCaveLakes.Pour(world, new WaterCaveLakes.Request
                {
                    seed = new Vector3(p.centre.x, p.level, p.centre.z), targetLevel = p.level, depthBelow = 6f,
                    boxSize = 2f * (Mathf.Max(p.radii.x, p.radii.y) + 3f), cell = 0.25f, layer = 0.25f, shoreReach = 1.5f, darkness = 1f,
                });
                if (r.ok) ok++;
                log.Append($"\n  {(r.ok ? "ok " : "DRY")} pool {p.centre} level {p.level:F2} lip {p.lipHeight:F2}{(r.ok ? "" : ": " + r.why)}");
            }
            var streams = new List<CaveStream>();
            var falls = new List<CaveFall>();
            net.StreamPaths(new Vector3(t.endLake.centre.x, 0f, t.endLake.centre.z), 400f, streams, falls);
            int flows = 0;
            foreach (var f in t.flows) foreach (var st in streams) if (st.points != null && st.points[0] == f.points[0]) { flows++; break; }
            Debug.Log($"[CaveLabTests] terrace at {t.endLake.centre}: {ok} of {t.pools.Length} pools hold water; {flows} of {t.flows.Length} flows in StreamPaths{log}");
            Assert.AreEqual(t.pools.Length, ok, "terrace pools that hold no water:" + log);
            Assert.AreEqual(t.flows.Length, flows, "terrace flows missing from StreamPaths");
            foreach (var p in t.pools) Assert.Greater(p.lipHeight, p.level, "a lip under its pool's water");
            // round 4: the end lake - very deep, round the island (the island a hole in the water, attached: rock
            // from under the water up to the ceiling)
            var g = t.endLake;
            var lr = WaterCaveLakes.Pour(world, new WaterCaveLakes.Request
            {
                seed = CaveLab.LakeSeed(g), targetLevel = g.lakeLevel, depthBelow = g.chasmDepth + 4f,
                boxSize = 2f * (Mathf.Max(g.lakeRadii.x, g.lakeRadii.y) + CaveLab.OffCentre(g) + 15f), cell = 1f, layer = 0.5f, darkness = 1f,
            });
            Debug.Log($"[CaveLabTests] terrace end lake: {(lr.ok ? "ok" : "DRY: " + lr.why)}, chasm depth {g.chasmDepth:F0} m");
            Assert.IsTrue(lr.ok, "the terrace's end lake holds no water: " + lr.why);
            Assert.IsFalse(lr.spilled, $"the terrace's end lake spilled to {lr.desc.level:F2} (design {g.lakeLevel:F2})");
            Assert.Greater(g.chasmDepth, 20f, "the end lake is not deep");
            // round 5 (C11): just an island - rock from under the water to a few metres over it, open air from
            // over its peak to the roof (not a pillar into it)
            for (float y = g.lakeLevel - 2f; y < g.lakeLevel + 4f; y += 1f)
                Assert.Greater(world.Sample(new Vector3(t.island.x, y, t.island.z)), 0f, $"the island is not rock at {y:F1}");
            float peak = t.island.y + t.islandHalf.y, roof = g.hallCentre.y + 0.75f * g.hallRadii.y;
            Assert.Less(peak, roof - 5f, "the island reaches the roof");
            for (float y = peak + 3f; y < roof - 3f; y += 1f)
                Assert.Less(world.Sample(new Vector3(t.island.x, y, t.island.z)), 0f, $"rock over the island's peak at {y:F1} (a pillar)");
        }

        // Feedback C9: F5 reaches the nearest terrace cavern though it lies beyond the lab's 1500 m: listed first,
        // with a stand point in its top chamber (found in bounded time), and its pools among the lab's pour jobs.
        [Test, Timeout(180000)]
        public void Lab_TerraceCavern_ListedFirst_WithStand()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(CaveLabSceneBuilder.WorldPath);
            Assert.IsNotNull(world, CaveLabSceneBuilder.WorldPath + " (run Marching Cubes/Labs/Build CaveLab)");
            var net = world.caves.Network(CaveFrame.Flat, world);
            var lists = new List<CaveSite>[5];
            for (int i = 0; i < lists.Length; i++) lists[i] = new List<CaveSite>();
            CaveLab.FindSites(world.caves, net, Vector2.zero, 1500f, lists);
            var first = lists[(int)CaveSiteKind.Cavern][0];
            Assert.IsTrue(first.great && first.greatCavern.style == 3, "F5 does not list a terrace cavern first");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool ok = CaveLab.FindStandPoint(world, first.node, out Vector3 pos) && CaveLab.MakeStandable(world, ref pos);
            Debug.Log($"[CaveLabTests] terrace cavern {first.distance:F0} m out: stand {(ok ? pos.ToString() : "none")} in {sw.Elapsed.TotalSeconds:F1} s");
            Assert.IsTrue(ok, "no stand point in the terrace's top chamber");
            var jobs = CaveLab.LakeJobs(net, lists, null);
            int poolJobs = jobs.FindAll(j => Mathf.Abs(j.q.depthBelow - 6f) < 1e-3f && j.q.cell == 0.25f).Count;
            Assert.Greater(poolJobs, 0, "the terrace's pools are not among the lab's pours");
        }

        // 2026-12-19 "lakes won't fill in" (.superpowers/sdd/water-look-fixes/lake-fill-report.md): a Cavernic hall's water
        // reaches up to ~22 m into the edge the hall closes in over (CavernicMath.HallAir, CaveSettings defaults). The box
        // each lake seed gets (LakeJobs: boxSize = 2 (CavernicLakeReach + 10); FillBasin's square of half boxSize / 2) must
        // hold all of it: water past the box is a leak, and FillBasin then caps the whole hall under its level.
        [Test]
        public void CavernicLakeBox_HoldsTheHallsWater()
        {
            const float S = 30f, W = 40f, top = 90f, hx = 200f, hz = 150f;
            var g = new GreatCavern { cavernic = true, cavernicOrigin = Vector3.zero, cavernicHalf = new Vector3(hx, top, hz), cavernicScale = S, cavernicEdge = W };
            var seeds = new[] { new Vector3(0f, -1f, 0f), new Vector3(-150f, -1f, -100f), new Vector3(180f, -1f, 120f), new Vector3(-190f, -1f, 140f) };
            int water = 0, outside = 0; float worst = 0f;
            foreach (float phase in new[] { 1.3f, 2.7f, 7.9f })
                for (float x = -hx - W; x <= hx + W; x += 2f)
                    for (float z = -hz - W; z <= hz + W; z += 2f)
                    {
                        if (CavernicMath.HallAir(x, -0.3f, z, 1f, S, hx, top, hz, W, phase) >= 0f) continue;   // water 0.3 m under the level
                        water++;
                        foreach (var s in seeds)
                        {
                            float over = Mathf.Max(Mathf.Abs(x - s.x), Mathf.Abs(z - s.z)) - (CaveLab.CavernicLakeReach(s, g) + 10f);
                            if (over > 0f) { outside++; worst = Mathf.Max(worst, over); }
                        }
                    }
            Debug.Log($"[CaveLabTests] Cavernic lake box: {water} water samples, {outside} outside a seed's box (worst {worst:F1} m)");
            Assert.Greater(water, 10000, "the hall holds water");
            Assert.AreEqual(0, outside, $"water up to {worst:F1} m outside a seed's box");
        }
}
}
