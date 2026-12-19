using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Crystal cave (docs/superpowers/specs/2026-12-19-crystal-cave-design.md). Task 4: the quartz shader and
    // material. Task 1: the chamber (CaveNetwork.Crystal.cs), a rare node cavern 30 x 15 m in plan and 9.1 m floor
    // to ceiling, bare and lobeless. Later tasks (crystal placement, mesh, runtime) add their tests here.
    public class CaveCrystalTests
    {
        // Mirrors CaveCrystalMesh.ShaderName (Task 3's class); kept literal here so this file stands alone.
        const string kShaderName = "MarchingCubes/Cave Crystal";
        const string kMatPath = "Assets/TerrainGen/Config/CaveCrystal.mat";
        const string kGpuWorldPath = "Assets/TerrainGen/Config/BiomeWorld.asset";

        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _made.Clear();
        }

        // ---- Task 4: shader and material ----

        [Test]
        public void Shader_CompilesWithAllPasses()
        {
            var sh = Shader.Find(kShaderName);
            Assert.IsNotNull(sh, "shader not found");
            Assert.IsFalse(ShaderUtil.ShaderHasError(sh), "shader has compile errors");
            var m = AssetDatabase.LoadAssetAtPath<Material>(kMatPath);
            Assert.IsNotNull(m, "material missing");
            Assert.AreEqual(sh, m.shader);
            foreach (string pass in new[] { "ForwardLit", "ShadowCaster", "DepthOnly", "DepthNormals" })
                Assert.GreaterOrEqual(m.FindPass(pass), 0, "missing pass " + pass);
            Assert.LessOrEqual(m.GetFloat("_Glow"), 0.03f, "spec: very slight glow, none that lights the cave");
        }

        [Test]
        public void Material_HasSpecDefaults()
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(kMatPath);
            Assert.IsNotNull(m);
            Assert.AreEqual(0.85f, m.GetFloat("_MilkBase"), 1e-4f);
            Assert.AreEqual(0.45f, m.GetFloat("_MilkTip"), 1e-4f);
            Assert.AreEqual(0.9f, m.GetFloat("_Extinction"), 1e-4f);
            Assert.AreEqual(220f, m.GetFloat("_GlintPower"), 1e-4f);
            Assert.AreEqual(0f, m.GetFloat("_CaveV"), 1e-4f);
        }

        // ---- Task 1: the chamber ----

        static BiomeDensityField LabWorld()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(CaveLabSceneBuilder.WorldPath);
            Assert.IsNotNull(world, CaveLabSceneBuilder.WorldPath + " (run Marching Cubes/Labs/Build CaveLab)");
            Assert.IsNotNull(world.caves, "the lab world has no CaveSettings");
            return world;
        }

        // A copy of the lab world carving with a copy of its CaveSettings (pCrystal set), so the assets stay clean.
        BiomeDensityField LabWorldCopy(float pCrystal, out CaveNetwork net)
        {
            var asset = LabWorld();
            var world = UnityEngine.Object.Instantiate(asset);
            var s = UnityEngine.Object.Instantiate(asset.caves);
            _made.Add(world); _made.Add(s);
            s.pCrystal = pCrystal;
            world.caves = s;
            net = s.Network(CaveFrame.Flat, world);
            return world;
        }

        // The first crystal node (nearest the origin first) with rock 30 m above it.
        static bool FirstBuriedCrystal(BiomeDensityField world, CaveNetwork net, int r, out CaveNode node)
        {
            foreach (var n in CaveOpeningTests.Nodes(net, r))
                if (n.crystal && world.SampleUncarved(n.pos + Vector3.up * 30f, 0f) > 0f) { node = n; return true; }
            node = default;
            return false;
        }

        // Distance (`step` m steps, at most max) from p along d to the first solid sample of f.
        static float ToRock(Func<Vector3, float> f, Vector3 p, Vector3 d, float max = 80f, float step = 0.1f)
        {
            for (int i = 0; i * step <= max; i++) if (f(p + d * (i * step)) >= 0f) return i * step;
            return max;
        }

        static float Median(List<float> v)
        {
            v.Sort();
            return v[v.Count / 2];
        }

        // The lab world's settings (pCrystal 0.03): crystal caves are caverns, never lakes, skylights, mouths or
        // absorbed nodes, and rare (offline model: 33 of 1024 caverns within 30 cells, 4 within the lab's 1500 m).
        [Test]
        public void CrystalCavern_RareAndOnlyFromCaverns()
        {
            var world = LabWorld();
            var net = world.caves.Network(CaveFrame.Flat, world);
            int caverns = 0, crystals = 0;
            foreach (var n in CaveOpeningTests.Nodes(net, 30))
            {
                if (n.cavern) caverns++;
                if (!n.crystal) continue;
                crystals++;
                Assert.IsTrue(n.cavern && !n.lake && !n.skylight && !n.entrance && !n.absorbed,
                    $"crystal node {n.cell}: cavern {n.cavern} lake {n.lake} skylight {n.skylight} entrance {n.entrance} absorbed {n.absorbed}");
            }
            float share = caverns > 0 ? (float)crystals / caverns : 0f;
            Debug.Log($"[CaveCrystalTests] {crystals} crystal caves of {caverns} caverns within 30 cells ({share:P1}), pCrystal {world.caves.pCrystal}");
            Assert.GreaterOrEqual(crystals, 1, "no crystal cave within 30 cells");
            Assert.That(share, Is.InRange(0.005f, 0.08f), "crystal caves per cavern");

            // CrystalCavernsNear: exactly the crystal nodes within the radius, nearest first
            var near = new List<CaveNode>();
            net.CrystalCavernsNear(Vector2.zero, 1500f, near);
            var want = new HashSet<Vector3Int>();
            foreach (var n in CaveOpeningTests.Nodes(net, 12))
                if (n.crystal && new Vector2(n.pos.x, n.pos.z).magnitude <= 1500f) want.Add(n.cell);
            Assert.AreEqual(want.Count, near.Count, "CrystalCavernsNear found another set than a scan of the nodes");
            float last = 0f;
            foreach (var n in near)
            {
                Assert.IsTrue(n.crystal && want.Contains(n.cell), $"{n.cell} listed but not a crystal node within 1500 m");
                float d = new Vector2(n.pos.x, n.pos.z).magnitude;
                Assert.GreaterOrEqual(d, last, "not nearest first");
                last = d;
            }
            Debug.Log($"[CaveCrystalTests] {near.Count} crystal caves within the lab's 1500 m");
        }

        // pCrystal 0 (the code default, what tests that build their own settings get): no crystal cave at all; and
        // turning crystals on changes no other node (the roll uses its own salt, after the cavern's shape).
        [Test]
        public void CrystalCavern_DefaultSettings_NoneAndOtherCavernsUnchanged()
        {
            var a = ScriptableObject.CreateInstance<CaveSettings>();
            var b = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(a); _made.Add(b);
            Assert.AreEqual(0f, a.pCrystal, "the code default must be 0");
            b.pCrystal = 0.03f;
            var na = new CaveNetwork(a, CaveFrame.Flat);
            var nb = new CaveNetwork(b, CaveFrame.Flat);
            foreach (var n in CaveOpeningTests.Nodes(na, 20)) Assert.IsFalse(n.crystal, $"{n.cell} is a crystal cave with pCrystal 0");
            int crystals = 0, compared = 0;
            foreach (var n in CaveOpeningTests.Nodes(nb, 20))
            {
                if (n.crystal) { crystals++; continue; }
                Assert.IsTrue(na.TryGetNode(n.cell, out var m), $"{n.cell} has no node without crystals");
                compared++;
                Assert.AreEqual(m.cavern, n.cavern, $"{n.cell} cavern");
                Assert.AreEqual(m.radii, n.radii, $"{n.cell} radii");
                Assert.AreEqual(m.floorAlt, n.floorAlt, $"{n.cell} floorAlt");
                Assert.AreEqual(m.lake, n.lake, $"{n.cell} lake");
                Assert.AreEqual(m.skylight, n.skylight, $"{n.cell} skylight");
                Assert.AreEqual(m.entrance, n.entrance, $"{n.cell} entrance");
                Assert.AreEqual(m.level, n.level, $"{n.cell} level");
            }
            Debug.Log($"[CaveCrystalTests] pCrystal 0.03 on the defaults: {crystals} crystal caves, {compared} other nodes unchanged");
            Assert.Greater(crystals, 0, "pCrystal 0.03 made no crystal cave within 20 cells");
        }

        // The designed chamber, exactly on its primitive (no warp, no wall detail): radii (15, 7, 7.5), the floor
        // 0.55 ry under the level, a flat slab 0.75 ry over it (9.1 m), no lake, lobes or speleothem host. Then the
        // carved field (world.Sample at LOD0's 0.5 m): the chamber's inside is air, and its size, measured so that a
        // passage leaving it does not count (off-centre columns, the narrowest of four parallel chords), matches.
        // The field adds the wall detail (|detail| <= wallDetailAmp = 3 m on every surface: offline model 9.5-12.4 m
        // floor to ceiling at the centre over 8 chambers) and passages, which all attach at the centre.
        [Test]
        public void CrystalCavern_ShapeAndProfile()
        {
            var world = LabWorldCopy(1f, out var net);
            Assert.IsTrue(FirstBuriedCrystal(world, net, 20, out var n), "no buried crystal cave within 20 cells");
            var s = world.caves;
            Assert.AreEqual(new Vector3(15f, 7f, 7.5f), CaveNetwork.CrystalRadii);
            Assert.AreEqual(CaveNetwork.CrystalRadii, n.radii, "radii");
            Assert.AreEqual(s.levels[n.level] - 0.55f * 7f, n.floorAlt, 1e-4f, "floorAlt");
            net.CrystalPrimForTest(n, out float n2, out Vector3 lake, out Vector3 slab, out int lobes);
            Assert.AreEqual(1f, n2, "n2 (1: never a speleothem host)");
            Assert.AreEqual(Vector3.zero, lake, "lake");
            Assert.AreEqual(new Vector3(0.75f * 7f, 0f, 0f), slab, "slab ceiling (b - a): flat, no dip");
            Assert.AreEqual(0, lobes, "lobes");

            net.NodeBasis(n, out Vector3 e1, out Vector3 up, out Vector3 e2);
            // the primitive, in its own (warped) space
            Func<Vector3, float> prim = q => net.CavernSdf(n, q);
            Vector3 pp = n.pos + up * (n.floorAlt + 4f - n.pos.y);
            float pH = ToRock(prim, pp, up, 40f, 0.05f) + ToRock(prim, pp, -up, 40f, 0.05f);
            float pE1 = ToRock(prim, pp, e1, 40f, 0.05f) + ToRock(prim, pp, -e1, 40f, 0.05f);
            float pE2 = ToRock(prim, pp, e2, 40f, 0.05f) + ToRock(prim, pp, -e2, 40f, 0.05f);
            Debug.Log($"[CaveCrystalTests] crystal cave {n.cell} at {n.pos}: primitive {pE1:F1} x {pE2:F1} m, {pH:F2} m floor to ceiling");
            Assert.AreEqual(9.1f, pH, 0.15f, "primitive floor to ceiling");
            Assert.That(pE1, Is.InRange(29f, 31f), "primitive length along e1");
            Assert.That(pE2, Is.InRange(14.5f, 15.5f), "primitive width along e2");

            // the carved field (the CPU field the crystal placer marches)
            Func<Vector3, float> f = q => world.Sample(q, 0.5f);
            int inside = 0, solid = 0;
            float deep = -(s.wallDetailAmp + 0.5f);
            for (float u = -15f; u <= 15f; u += 1.5f)
                for (float v = -7.5f; v <= 7.5f; v += 1.5f)
                    for (float w = -4f; w <= 5.5f; w += 1.5f)
                    {
                        Vector3 q = n.pos + e1 * u + e2 * v + up * w;
                        if (net.CavernSdf(n, q) >= deep) continue;
                        inside++;
                        if (f(net.Unwarped(q, 1f)) >= 0f) solid++;
                    }
            Assert.Greater(inside, 20, "too few points deep inside the primitive");
            Assert.AreEqual(0, solid, $"{solid} of {inside} points deep inside the chamber are rock");

            Vector3 c = net.Unwarped(n.pos, 1f);
            Vector3 p0 = new Vector3(c.x, n.floorAlt + 4f, c.z);
            var heights = new List<float>();
            foreach (float u in new[] { -6f, -3f, 3f, 6f })
                foreach (float v in new[] { -3f, 3f })
                {
                    Vector3 q = p0 + e1 * u + e2 * v;
                    heights.Add(ToRock(f, q, Vector3.up) + ToRock(f, q, Vector3.down));
                }
            float height = Median(heights);
            float len = float.MaxValue, wid = float.MaxValue;
            foreach (float o in new[] { -3f, -1.5f, 1.5f, 3f }) { Vector3 q = p0 + e2 * o; len = Mathf.Min(len, ToRock(f, q, e1) + ToRock(f, q, -e1)); }
            foreach (float o in new[] { -6f, -3f, 3f, 6f }) { Vector3 q = p0 + e1 * o; wid = Mathf.Min(wid, ToRock(f, q, e2) + ToRock(f, q, -e2)); }
            Debug.Log($"[CaveCrystalTests] carved: {len:F1} x {wid:F1} m (narrowest chords), {height:F1} m floor to ceiling (median of 8 columns)");
            Assert.That(height, Is.InRange(7.5f, 13f), "carved floor to ceiling");
            Assert.That(len, Is.InRange(24f, 36f), "carved length along e1");
            Assert.That(wid, Is.InRange(11f, 19f), "carved width along e2");
        }

        // The chamber is part of the network: it has passages, and each one is open air just outside the chamber
        // (its centreline's first point farther than 1.15 x the long radius from the centre, in plan).
        [Test]
        public void CrystalCavern_JoinedToTunnels()
        {
            var world = LabWorldCopy(1f, out var net);
            Assert.IsTrue(FirstBuriedCrystal(world, net, 20, out var n), "no buried crystal cave within 20 cells");
            var edges = new List<CaveEdge>();
            net.EdgesOf(n.cell, edges);
            Assert.GreaterOrEqual(edges.Count, 1, "the crystal cave has no passage");
            Vector3 c = net.Unwarped(n.pos, 1f);
            float reach = 1.15f * CaveNetwork.CrystalRadii.x;
            var path = new List<Vector3>();
            foreach (var e in edges)
            {
                path.Clear();
                net.TunnelPath(e, path, out _, out _, out _);
                Assert.Greater(path.Count, 1, $"passage to {e.b.cell}: no centreline");
                bool fromStart = (path[0] - n.pos).sqrMagnitude <= (path[path.Count - 1] - n.pos).sqrMagnitude;
                // walk the centreline from the chamber's end in 0.5 m steps: the first point past `reach`
                if (!fromStart) path.Reverse();
                bool found = false;
                for (int i = 0; i + 1 < path.Count && !found; i++)
                {
                    float len = (path[i + 1] - path[i]).magnitude;
                    for (float t = 0f; t < len && !found; t += 0.5f)
                    {
                        Vector3 q = net.Unwarped(Vector3.Lerp(path[i], path[i + 1], t / len), 1f);
                        if (new Vector2(q.x - c.x, q.z - c.z).magnitude <= reach) continue;
                        found = true;
                        float d = world.Sample(q, 0.5f);
                        Assert.Less(d, 0f, $"passage to {e.b.cell}: rock at {q} just outside the chamber (density {d})");
                    }
                }
                Assert.IsTrue(found, $"passage to {e.b.cell} never leaves the chamber");
            }
        }

        // Fix round 1: CaveDripstones' gallery sites (clusters along a passage's centreline) keep out of a crystal
        // chamber: no cluster centre comes within 4 m (the clusters' largest spread) of the chamber's primitive.
        // Every passage of the lab's crystal caves, every centreline sample (galleryDensity 1). The same passages
        // with the crystal flags cleared put centres inside the chamber, so the keep-out is what holds them off.
        [Test]
        public void Dripstones_GalleriesStayOutOfCrystalChambers()
        {
            var world = LabWorld();
            var net = world.caves.Network(CaveFrame.Flat, world);
            var chambers = new List<CaveNode>();
            net.CrystalCavernsNear(Vector2.zero, 1500f, chambers);
            Assert.Greater(chambers.Count, 0, "no crystal cave within the lab's 1500 m");
            var edges = new List<CaveEdge>();
            var path = new List<Vector3>();
            var centres = new List<(Vector3 at, uint h, Vector3 along)>();
            int kept = 0, insideWithout = 0;
            foreach (var n in chambers)
            {
                edges.Clear();
                net.EdgesOf(n.cell, edges);
                foreach (var e in edges)
                {
                    uint seed = CaveDripstones.GallerySeed(e);
                    centres.Clear();
                    CaveDripstones.GalleryCentres(net, e, seed, 7f, 1f, path, centres);
                    foreach (var g in centres)
                    {
                        kept++;
                        foreach (var end in new[] { e.a, e.b })
                            if (end.crystal)
                                Assert.GreaterOrEqual(net.CavernSdf(end, g.at), 4f, $"a gallery cluster of {e.a.cell}-{e.b.cell} at {g.at} reaches into crystal cave {end.cell}");
                    }
                    var plain = e;
                    plain.a.crystal = plain.b.crystal = false;
                    centres.Clear();
                    CaveDripstones.GalleryCentres(net, plain, seed, 7f, 1f, path, centres);
                    foreach (var g in centres) if (net.CavernSdf(n, g.at) < 0f) insideWithout++;
                }
            }
            Debug.Log($"[CaveCrystalTests] gallery clusters round {chambers.Count} crystal caves: {kept} kept outside; {insideWithout} would lie inside without the keep-out");
            Assert.Greater(kept, 0, "no gallery cluster at all: the test proves nothing");
            Assert.Greater(insideWithout, 0, "no cluster would enter a chamber without the keep-out: the test proves nothing");
        }

        // Ruling 2026-12-19: no crystal caves on a planet (the crystal fill scans the flat world only), even with
        // pCrystal 1; the flat frame with the same settings has them.
        [Test]
        public void CrystalCavern_PlanetFrame_None()
        {
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            s.pCrystal = 1f;
            const float R = 100000f;
            var planet = new CaveNetwork(s, CaveFrame.Planet(Vector3.zero, R));
            int cx = Mathf.RoundToInt((R + s.shellAlt) / s.cellSize), caverns = 0;
            for (int dx = -2; dx <= 2; dx++)
                for (int y = -8; y <= 8; y++)
                    for (int z = -8; z <= 8; z++)
                        if (planet.TryGetNode(new Vector3Int(cx + dx, y, z), out var n))
                        {
                            if (n.cavern) caverns++;
                            Assert.IsFalse(n.crystal, $"planet node {n.cell} is a crystal cave");
                        }
            Assert.Greater(caverns, 0, "no planet cavern scanned: the test proves nothing");
            var near = new List<CaveNode>();
            planet.CrystalCavernsNear(new Vector2(R, 0f), 3000f, near);
            planet.CrystalCavernsNear(Vector2.zero, 3000f, near);
            Assert.AreEqual(0, near.Count, "CrystalCavernsNear found crystal caves on a planet");

            var flat = new CaveNetwork(s, CaveFrame.Flat);
            int crystals = 0;
            foreach (var n in CaveOpeningTests.Nodes(flat, 6)) if (n.crystal) crystals++;
            Assert.Greater(crystals, 0, "the flat frame with the same settings has no crystal cave");
        }

        // GPU-leaf parity: the chamber's primitive (an ordinary kCavern with n2 = 1, a flat slab, no lake) carves
        // the same on DensityCaves.hlsl as on the CPU. The CaveGpuParityTests world (BiomeWorld, defaults) with
        // every cavern a crystal cave; 33^3 at 1 m on the first buried one.
        [Test, Category("GPU")]
        public void Gpu_MatchesCpu_CrystalCavern()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kGpuWorldPath);
            Assert.IsNotNull(asset, kGpuWorldPath);
            var world = UnityEngine.Object.Instantiate(asset);
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(world); _made.Add(s);
            s.pCrystal = 1f;
            world.caves = s;
            var net = s.Network(CaveFrame.Flat, world);
            CaveNode node = default;
            bool found = false;
            for (int x = -10; x <= 10 && !found; x++)
                for (int z = -10; z <= 10 && !found; z++)
                    if (net.TryGetNode(new Vector3Int(x, -1, z), out var n) && n.crystal
                        && world.SampleUncarved(n.pos + Vector3.up * 30f, 0f) > 0f)
                    { node = n; found = true; }
            Assert.IsTrue(found, "no buried crystal cave near the origin");
            var st = CaveGpuParityTests.Compare(world, net, net.Unwarped(node.pos, 1f), 1f, "crystal cavern");
            Assert.Greater(st.carved, 0, "the grid around the crystal cave is not carved, so parity proves nothing");
        }

        // ---- Task 2: crystal placement (CaveCrystalPlacer) ----
        // Each test: the lab world with pCrystal 1, its first buried crystal node n, CaveCrystalPlacer.Place on it;
        // F(q) = world.Sample(q, 0.5f), the CPU field the placer marches.

        // The lab world with every cavern a crystal cave, its first buried crystal node and that node's crystals.
        BiomeDensityField CrystalSite(out CaveNetwork net, out CaveNode n, List<CaveCrystal> crystals)
        {
            var world = LabWorldCopy(1f, out net);
            Assert.IsTrue(FirstBuriedCrystal(world, net, 20, out n), "no buried crystal cave within 20 cells");
            CaveCrystalPlacer.Place(world, net, n, crystals);
            Assert.Greater(crystals.Count, 0, $"no crystal placed in crystal cave {n.cell}");
            return world;
        }

        // The chamber's centre in field space, floorAlt + 4.5 m (where the placer's rays start).
        static Vector3 ChamberCentre(CaveNetwork net, in CaveNode n)
        {
            Vector3 c = net.Unwarped(n.pos, 1f);
            return new Vector3(c.x, n.floorAlt + 4.5f, c.z);
        }

        // The local rock normal (out of the rock): -grad F by central differences, h 0.35 m.
        static Vector3 RockNormal(Func<Vector3, float> f, Vector3 p)
        {
            const float h = 0.35f;
            var g = new Vector3(f(p + Vector3.right * h) - f(p - Vector3.right * h),
                                f(p + Vector3.up * h) - f(p - Vector3.up * h),
                                f(p + Vector3.forward * h) - f(p - Vector3.forward * h));
            return -g.normalized;
        }

        static bool OnPolyline(List<Vector3> pts, Vector3 p)
        {
            for (int i = 0; i + 1 < pts.Count; i++)
                if (CaveCrystalPlacer.SegmentDistance(pts[i], pts[i + 1], p, p) < 1e-3f) return true;
            return false;
        }

        static bool SameCrystal(in CaveCrystal a, in CaveCrystal b)
            => a.surface.Equals(b.surface) && a.axis.Equals(b.axis) && a.length.Equals(b.length) && a.radius.Equals(b.radius)
            && a.embed.Equals(b.embed) && a.twist.Equals(b.twist) && a.milk.Equals(b.milk) && a.faces == b.faces
            && a.giant == b.giant && a.cluster == b.cluster;

        // Placement is a function of the seed (node hash) and the field: twice on the same node, the second time on a
        // freshly built network, gives the same list bit for bit; another crystal node gives another list.
        [Test]
        public void Place_DeterministicFromSeed()
        {
            var a = new List<CaveCrystal>();
            CrystalSite(out var net, out var n, a);
            var world2 = LabWorldCopy(1f, out var net2);
            Assert.IsTrue(net2.TryGetNode(n.cell, out var n2) && n2.crystal, $"{n.cell} is not a crystal node on a fresh network");
            var b = new List<CaveCrystal>();
            CaveCrystalPlacer.Place(world2, net2, n2, b);
            Assert.AreEqual(a.Count, b.Count, "count differs between two runs");
            for (int i = 0; i < a.Count; i++) Assert.IsTrue(SameCrystal(a[i], b[i]), $"crystal {i} differs between two runs");

            CaveNode other = default;
            bool found = false;
            foreach (var m in CaveOpeningTests.Nodes(net2, 20))
                if (m.crystal && m.cell != n.cell && world2.SampleUncarved(m.pos + Vector3.up * 30f, 0f) > 0f) { other = m; found = true; break; }
            Assert.IsTrue(found, "no second buried crystal cave within 20 cells");
            var c = new List<CaveCrystal>();
            CaveCrystalPlacer.Place(world2, net2, other, c);
            bool same = c.Count == a.Count;
            for (int i = 0; same && i < a.Count; i++) same = SameCrystal(a[i], c[i]);
            Assert.IsFalse(same, $"crystal caves {n.cell} and {other.cell} got the same crystals");
            Debug.Log($"[CaveCrystalTests] {n.cell}: {a.Count} crystals, twice identical; {other.cell}: {c.Count}");
        }

        // Every crystal grows out of the rock: its buried base and all six base corners are rock, its middle and
        // its apex are air.
        [Test]
        public void Place_EmbeddedNotFloating()
        {
            var list = new List<CaveCrystal>();
            var world = CrystalSite(out _, out var n, list);
            Func<Vector3, float> F = q => world.Sample(q, 0.5f);
            var six = new Vector3[6];
            float minEmbed = float.MaxValue, maxEmbed = 0f;
            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                Assert.Greater(F(c.Base), 0f, $"crystal {i}: base {c.Base} in air");
                CaveCrystalPlacer.BaseCorners(c, six);
                for (int k = 0; k < 6; k++) Assert.Greater(F(six[k]), 0f, $"crystal {i}: base corner {k} {six[k]} in air (r {c.radius}, embed {c.embed})");
                Assert.Less(F(c.surface + c.axis * (0.5f * c.length)), 0f, $"crystal {i}: middle in rock");
                Assert.Less(F(c.Apex), 0f, $"crystal {i}: apex {c.Apex} in rock");
                Assert.AreEqual(1f, c.axis.magnitude, 1e-4f, $"crystal {i}: axis not unit");
                minEmbed = Mathf.Min(minEmbed, c.embed); maxEmbed = Mathf.Max(maxEmbed, c.embed);
            }
            Debug.Log($"[CaveCrystalTests] {n.cell}: {list.Count} crystals embedded, embed {minEmbed:F2}-{maxEmbed:F2} m");
        }

        // No crystal enters a keep-out (passages near the chamber, the walk lanes, streams): its axis, base to apex,
        // is at least keep-out radius + crystal radius from the capsule's segment. Every passage is guarded.
        [Test]
        public void Place_TunnelEntrancesAndLaneClear()
        {
            var list = new List<CaveCrystal>();
            CrystalSite(out var net, out var n, list);
            var keep = new List<CrystalKeepOut>();
            CaveCrystalPlacer.KeepOuts(net, n, keep);
            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                for (int k = 0; k < keep.Count; k++)
                {
                    float d = CaveCrystalPlacer.SegmentDistance(c.Base, c.Apex, keep[k].a, keep[k].b) - c.radius;
                    Assert.GreaterOrEqual(d, keep[k].r - 1e-3f, $"crystal {i} (giant {c.giant}) enters keep-out {k} ({keep[k].a} - {keep[k].b}, r {keep[k].r})");
                }
            }
            var edges = new List<CaveEdge>();
            net.EdgesOf(n.cell, edges);
            Assert.Greater(edges.Count, 0, "the crystal cave has no passage");
            var path = new List<Vector3>();
            int lanes = 0;
            foreach (var k in keep) if (k.r == CaveCrystalPlacer.kLaneClear) lanes++;
            foreach (var e in edges)
            {
                path.Clear();
                net.TunnelPath(e, path, out float R, out _, out _);
                var pts = new List<Vector3>();
                foreach (var q in path) pts.Add(net.Unwarped(q, 1f));
                // an entrance keep-out of this passage: its radius, both ends on its (unwarped) centreline
                bool guarded = false;
                foreach (var k in keep)
                    if (k.r == R + CaveCrystalPlacer.kEntranceClear && OnPolyline(pts, k.a) && OnPolyline(pts, k.b)) { guarded = true; break; }
                Assert.IsTrue(guarded, $"passage {e.a.cell}-{e.b.cell} has no entrance keep-out");
            }
            Assert.GreaterOrEqual(lanes, edges.Count, "a passage has no walk lane");
            Debug.Log($"[CaveCrystalTests] {n.cell}: {list.Count} crystals clear of {keep.Count} keep-outs ({edges.Count} passages, {lanes} lanes)");
        }

        // "Like quartz going all directions": each axis leaves the rock (at most 76 degrees off the local normal),
        // many lean well off it, they do not all point at the chamber's middle, each druse fans round its normal,
        // and the crystals cover the floor, the walls and the ceiling.
        [Test]
        public void Place_RadiatingSpreadCoversTheHemisphere()
        {
            var list = new List<CaveCrystal>();
            var world = CrystalSite(out var net, out var n, list);
            Func<Vector3, float> F = q => world.Sample(q, 0.5f);
            Vector3 centre = ChamberCentre(net, n);
            float cosMax = Mathf.Cos(76f * Mathf.Deg2Rad);
            int leaning = 0, outward = 0, floor = 0, ceiling = 0, wall = 0;
            var ns = new Vector3[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                ns[i] = RockNormal(F, c.surface);
                float d = Vector3.Dot(c.axis, ns[i]);
                Assert.GreaterOrEqual(d, cosMax, $"crystal {i} (giant {c.giant}): axis {Mathf.Acos(Mathf.Clamp(d, -1f, 1f)) * Mathf.Rad2Deg:F1} deg off the rock normal");
                if (d < Mathf.Cos(45f * Mathf.Deg2Rad)) leaning++;
                if (Vector3.Dot(c.axis, (centre - c.surface).normalized) < 0.5f) outward++;
                if (ns[i].y > 0.6f) floor++;
                else if (ns[i].y < -0.6f) ceiling++;
                else if (Mathf.Abs(ns[i].y) < 0.4f) wall++;
            }
            // per druse of >= 8: the axes' azimuths about the local normal (against the druse's mean frame) fill >= 4
            // of 6 sextants
            var members = new Dictionary<int, List<int>>();
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].cluster < 0) continue;
                if (!members.TryGetValue(list[i].cluster, out var l)) members[list[i].cluster] = l = new List<int>();
                l.Add(i);
            }
            int checkedClusters = 0, minFilled = 6;
            foreach (var kv in members)
            {
                if (kv.Value.Count < 8) continue;
                Vector3 mean = Vector3.zero;
                foreach (int i in kv.Value) mean += ns[i];
                CaveSdf.Basis(mean.normalized, out Vector3 t1, out _);
                int mask = 0;
                foreach (int i in kv.Value)
                {
                    Vector3 b1 = (t1 - ns[i] * Vector3.Dot(t1, ns[i])).normalized, b2 = Vector3.Cross(ns[i], b1);
                    float az = Mathf.Atan2(Vector3.Dot(list[i].axis, b2), Vector3.Dot(list[i].axis, b1));
                    int sextant = Mathf.FloorToInt((az + Mathf.PI) / (Mathf.PI / 3f)) % 6;
                    mask |= 1 << sextant;
                }
                int filled = 0;
                for (int s = 0; s < 6; s++) if ((mask & (1 << s)) != 0) filled++;
                minFilled = Mathf.Min(minFilled, filled);
                checkedClusters++;
                Assert.GreaterOrEqual(filled, 4, $"druse {kv.Key} ({kv.Value.Count} crystals) fills only {filled} of 6 azimuth sextants");
            }
            Debug.Log($"[CaveCrystalTests] {n.cell}: {list.Count} crystals; {leaning} lean > 45 deg, {outward} not inward; floor {floor}, wall {wall}, ceiling {ceiling}; {checkedClusters} druses of >= 8, fewest sextants {minFilled}");
            Assert.GreaterOrEqual(leaning, 0.3f * list.Count, "too few crystals lean more than 45 degrees off the rock normal");
            Assert.GreaterOrEqual(outward, 0.3f * list.Count, "the crystals all point at the chamber's middle");
            Assert.Greater(checkedClusters, 0, "no druse of 8 or more: the fan check proves nothing");
            Assert.Greater(floor, 0, "no crystal on the floor");
            Assert.Greater(ceiling, 0, "no crystal on the ceiling");
            Assert.Greater(wall, 0, "no crystal on the walls");
        }

        // Most crystals 1-4 m, 3-6 giants of 6-8 m, thickness scaling with length, the tip shorter than the crystal.
        // Logs count, giants, field samples and ms (Task 7's perf note).
        [Test]
        public void Place_SizesAndCounts()
        {
            var world = LabWorldCopy(1f, out var net);
            Assert.IsTrue(FirstBuriedCrystal(world, net, 20, out var n), "no buried crystal cave within 20 cells");
            var list = new List<CaveCrystal>();
            world.Sample(n.pos, 0.5f);   // the network's first build outside the timing
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int samples = CaveCrystalPlacer.Place(world, net, n, list);
            sw.Stop();
            int giants = 0, small = 0, inRange = 0;
            foreach (var c in list)
            {
                Assert.That(c.radius / c.length, Is.InRange(0.08f, 0.18f), $"radius / length {c.radius / c.length}");
                Assert.LessOrEqual(c.TipHeight, 0.8f * c.length, "tip longer than 0.8 x the crystal");
                if (c.giant)
                {
                    giants++;
                    Assert.That(c.length, Is.InRange(6f, 8f), "giant length");
                    Assert.AreEqual(-1, c.cluster, "a giant belongs to no druse");
                }
                else
                {
                    small++;
                    if (c.length >= 1f && c.length <= 4f) inRange++;
                    Assert.GreaterOrEqual(c.cluster, 0, "a druse crystal has no druse");
                }
            }
            Debug.Log($"[CaveCrystalTests] perf {n.cell}: count {list.Count}, giants {giants}, samples {samples}, {sw.Elapsed.TotalMilliseconds:F0} ms");
            Assert.That(list.Count, Is.InRange(120, CaveCrystalPlacer.kMaxCrystals), "crystal count");
            Assert.LessOrEqual(samples, CaveCrystalPlacer.kSampleBudget + 256, "sample budget (checked between crystals: one crystal's samples past it at most)");
            Assert.GreaterOrEqual(inRange, 0.8f * small, "share of 1-4 m crystals");
            Assert.That(giants, Is.InRange(3, 6), "giants");
        }

        // A stream through a crystal cave keeps its channel clear: no crystal axis within width / 2 + kStreamClear of
        // a channel point, none within a plunge pool's radius of its centre.
        [Test]
        public void Place_StreamChannelClear()
        {
            var world = LabWorldCopy(1f, out _);
            world.caves.pStream = 1f;
            var net = world.caves.Network(CaveFrame.Flat, world);
            var streams = new List<CaveStream>();
            var falls = new List<CaveFall>();
            CaveNode n = default;
            bool found = false;
            foreach (var m in CaveOpeningTests.Nodes(net, 30))
            {
                if (!m.crystal || world.SampleUncarved(m.pos + Vector3.up * 30f, 0f) <= 0f) continue;
                streams.Clear(); falls.Clear();
                net.StreamPaths(m.pos, 30f, streams, falls);
                Vector3 c = net.Unwarped(m.pos, 1f);
                foreach (var st in streams)
                    if (st.points != null)
                        foreach (var q in st.points)
                            if (new Vector2(q.x - c.x, q.z - c.z).magnitude <= 1.2f * CaveNetwork.CrystalRadii.x) found = true;
                if (found) { n = m; break; }
            }
            if (!found) Assert.Ignore("no buried crystal cave with a stream within 18 m in 30 cells");
            var list = new List<CaveCrystal>();
            CaveCrystalPlacer.Place(world, net, n, list);
            Assert.Greater(list.Count, 0, $"no crystal placed in crystal cave {n.cell}");
            int points = 0, pools = 0;
            foreach (var st in streams)
            {
                if (st.points == null) continue;
                for (int j = 0; j < st.points.Length; j++)
                {
                    points++;
                    float clear = 0.5f * st.width[j] + CaveCrystalPlacer.kStreamClear;
                    for (int i = 0; i < list.Count; i++)
                    {
                        float d = CaveCrystalPlacer.SegmentDistance(list[i].Base, list[i].Apex, st.points[j], st.points[j]);
                        Assert.GreaterOrEqual(d, clear, $"crystal {i} within {d:F2} m of channel point {st.points[j]} (clear {clear:F2})");
                    }
                }
            }
            foreach (var f in falls)
            {
                if (f.poolRadius <= 0f) continue;
                pools++;
                for (int i = 0; i < list.Count; i++)
                    Assert.GreaterOrEqual(CaveCrystalPlacer.SegmentDistance(list[i].Base, list[i].Apex, f.pool, f.pool), f.poolRadius, $"crystal {i} in the plunge pool at {f.pool}");
            }
            Debug.Log($"[CaveCrystalTests] stream cave {n.cell}: {list.Count} crystals clear of {points} channel points, {pools} plunge pools");
        }

        // Fix round 1 (review Important 1): the walk lanes are walkable over the REAL carved floor, pits included.
        // The reviewer's probe: a player column (r 0.4 m, from the real floor + 0.3 m to + 1.8 m) every 0.5 m along
        // each lane (where the passage first enters the chamber's plan -> the centre) must hold no crystal. Every
        // buried crystal chamber within 3 rings of the origin (pCrystal 1), which includes (3,-1,-3): its lanes cross
        // a 4-5 m pit at the centre (23 blocked columns there with the lane at the nominal floor). Also: every passage
        // has its lane (found structurally: from its entry to the centre at floorAlt + 1 m, review Minor 2).
        [Test]
        public void Place_WalkLanesClearOverTheCarvedFloor()
        {
            var world = LabWorldCopy(1f, out var net);
            Func<Vector3, float> F = q => world.Sample(q, 0.5f);
            var edges = new List<CaveEdge>();
            var path = new List<Vector3>();
            var keep = new List<CrystalKeepOut>();
            int chambers = 0, columns = 0, deep = 0;
            float deepest = 0f;
            bool sawPit = false;
            foreach (var n in CaveOpeningTests.Nodes(net, 3))
            {
                if (!n.crystal || world.SampleUncarved(n.pos + Vector3.up * 30f, 0f) <= 0f) continue;
                chambers++;
                if (n.cell == new Vector3Int(3, -1, -3)) sawPit = true;
                var list = new List<CaveCrystal>();
                CaveCrystalPlacer.Place(world, net, n, list);
                net.NodeBasis(n, out Vector3 e1, out _, out Vector3 e2);
                Vector3 c = net.Unwarped(n.pos, 1f);
                keep.Clear();
                CaveCrystalPlacer.KeepOuts(world, net, n, keep);
                Vector3 centreLane = new Vector3(c.x, n.floorAlt + 1f, c.z);
                edges.Clear();
                net.EdgesOf(n.cell, edges);
                foreach (var e in edges)
                {
                    path.Clear();
                    net.TunnelPath(e, path, out _, out _, out _);
                    var w = new List<Vector3>();
                    foreach (var q in path) w.Add(net.Unwarped(q, 1f));
                    if ((w[0] - c).sqrMagnitude < (w[w.Count - 1] - c).sqrMagnitude) w.Reverse();
                    // where the passage first enters the chamber's plan (0.5 m steps from its far end)
                    Vector3 entry = c;
                    bool found = false;
                    for (int i = 0; i + 1 < w.Count && !found; i++)
                    {
                        float len = (w[i + 1] - w[i]).magnitude;
                        for (float t = 0f; t <= len && !found; t += 0.5f)
                        {
                            Vector3 q = len > 1e-4f ? Vector3.Lerp(w[i], w[i + 1], t / len) : w[i];
                            Vector3 d = q - c;
                            float u = Vector3.Dot(d, e1) / n.radii.x, v = Vector3.Dot(d, e2) / n.radii.z;
                            if (u * u + v * v <= 1f) { entry = q; found = true; }
                            if (len <= 1e-4f) break;
                        }
                    }
                    Assert.IsTrue(found, $"{n.cell}: passage to {e.b.cell} never enters the chamber's plan");
                    // its lane, structurally: entry -> centre at floorAlt + 1 m, r kLaneClear
                    Vector3 laneA = new Vector3(entry.x, n.floorAlt + 1f, entry.z);
                    bool lane = false;
                    foreach (var k in keep)
                        if (k.r == CaveCrystalPlacer.kLaneClear && (k.a - laneA).sqrMagnitude < 1e-6f && (k.b - centreLane).sqrMagnitude < 1e-6f) { lane = true; break; }
                    Assert.IsTrue(lane, $"{n.cell}: passage to {e.b.cell} has no walk lane");
                    Vector3 l0 = new Vector3(entry.x, 0f, entry.z), l1 = new Vector3(c.x, 0f, c.z);
                    float L = (l1 - l0).magnitude;
                    for (float t = 0f; t <= L; t += 0.5f)
                    {
                        Vector3 p = Vector3.Lerp(l0, l1, L > 0f ? t / L : 0f);
                        Vector3 top = new Vector3(p.x, n.floorAlt + 4f, p.z);
                        if (F(top) > 0f) continue;   // under a low bulge: no column to walk
                        float fy = float.NaN;
                        for (float dy = 0.1f; dy < 25f; dy += 0.1f) if (F(top - Vector3.up * dy) > 0f) { fy = top.y - dy; break; }
                        if (float.IsNaN(fy)) continue;   // a shaft: no floor to stand on
                        columns++;
                        if (fy < n.floorAlt - 1.5f) { deep++; deepest = Mathf.Min(deepest, fy - n.floorAlt); }
                        Vector3 a = new Vector3(p.x, fy + 0.3f, p.z), b = new Vector3(p.x, fy + 1.8f, p.z);
                        for (int i = 0; i < list.Count; i++)
                        {
                            float dist = CaveCrystalPlacer.SegmentDistance(list[i].Base, list[i].Apex, a, b) - list[i].radius;
                            Assert.GreaterOrEqual(dist, 0.4f, $"{n.cell}: crystal {i} (L {list[i].length:F1}) stands in the walk lane's player column at {p} (real floor {fy - n.floorAlt:F1} m from floorAlt)");
                        }
                    }
                }
            }
            Debug.Log($"[CaveCrystalTests] walk lanes: {chambers} chambers, {columns} player columns clear, {deep} of them over floors > 1.5 m under floorAlt (deepest {deepest:F1} m)");
            Assert.IsTrue(sawPit, "(3,-1,-3), the pit chamber, is not among the chambers checked");
            Assert.Greater(deep, 0, "no lane column over a pit: the test proves nothing about the carved floor");
        }
    }
}
