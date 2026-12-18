using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 4 of the cave plan: the GPU carve (Shaders/Compute/DensityCaves.hlsl,
    // fed by CaveGpuAtlas) against the CPU carve (CaveNetwork.Carve via
    // BiomeDensityField.Sample). One seed: the CaveSettings defaults, 4242.
    // Three sites, each one 33^3 grid: a buried cavern (the main gate), a
    // cliff mouth (Task 5: the open stretch and the crown gate, the second
    // base evaluation in EvaluateWorldDensity's loop) and a skylight (g = 1,
    // above the band).
    public class CaveGpuParityTests
    {
        const string kWorldPath = "Assets/TerrainGen/Config/BiomeWorld.asset";
        const string kComputePath = "Assets/TerrainGen/Shaders/Compute/TerrainDensity.compute";
        const int N = 33;

        readonly List<UnityEngine.Object> _made = new List<UnityEngine.Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _made.Clear();
        }

        BiomeDensityField World(out CaveNetwork net)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWorldPath);
            Assert.IsNotNull(asset, kWorldPath);
            var world = UnityEngine.Object.Instantiate(asset); // a copy, so the asset stays clean
            _made.Add(world);
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            world.caves = s;
            net = s.Network(CaveFrame.Flat, world);   // the network the world carves with (its ground: cliff mouths)
            return world;
        }

        internal struct Stats
        {
            public float maxDiff, maxExcess, maxBaseDiff, baseDiffAtWorst, tolAtWorst;
            public Vector3 worst;
            public int carved, skipped, crown, aboveBand, asserted, assertedCarved;
        }

        // Only points this close to the isosurface are asserted: elsewhere a
        // density difference moves no vertex (deep-solid base-field float error
        // is not a carve bug).
        const float kNearSurface = 1f;

        // One 33^3 grid centred on `centre`, GPU (TerrainGpuSampler built as
        // MCChunkManager.RefreshGpuParams builds it) against Sample per point.
        // Also used by CaveBasinTests.
        //
        // The contract (controller ruling, caves Task 4c fix 1): the carve's own
        // CPU/GPU error stays within 1e-4 on top of what the base field brings
        // in, so at every point near the isosurface
        //   |cpu - gpu| <= 1e-4 + |dBase(p)| + gain * |dBase(crown)|
        // where dBase(x) is the base field's own CPU/GPU difference at x (the
        // same grid / the crown points dispatched with caves off), and gain =
        // 1.5 gateLift / (roofBand * roofScale) is the crown gate's steepest
        // slope (22.5 / densityPerMetre with the defaults), only where the crown
        // gate ran. Points at the airCap kink are skipped.
        internal static Stats Compare(BiomeDensityField world, CaveNetwork net, Vector3 centre, float step, string site)
        {
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kComputePath);
            Assert.IsNotNull(cs, kComputePath);
            Assert.IsNotNull(world.caves, "the world has no CaveSettings");
            float gateLift = world.caves.gateLift, roofBand = Mathf.Max(1e-3f, world.caves.roofBand);
            var st = new Stats();
            Vector3 origin = centre - Vector3.one * (step * (N - 1) * 0.5f);
            int total = N * N * N;
            var gpu = new float[total];
            using (var sampler = new TerrainGpuSampler(cs))
            {
                sampler.RefreshWorldParams(world);
                Assert.IsTrue(sampler.IsWorldGpuCapable, "the world did not resolve to GPU leaves");
                var req = new TerrainGpuSampler.Request { origin = origin, step = step, countX = N, countY = N, countZ = N, dest = gpu };
                Assert.IsTrue(sampler.SubmitBatchSync(new[] { req }), "GPU dispatch failed");
            }

            // CPU side, and the crown points to measure the base field at
            int nb = world.BiomeCount;
            Span<float> w = stackalloc float[BiomeDensityField.MaxBiomes];
            Span<float> r = stackalloc float[BiomeDensityField.MaxBiomes];
            Func<Vector3, float> baseAt = q => world.SampleUncarved(q, step);
            var cpu = new float[total];
            var cpuBase = new float[total];
            var gain = new float[total];        // > 0: the crown gate ran here; -1: skipped (kink)
            var crownIndex = new int[total];
            var crowns = new List<Vector3>();
            int i = 0;
            for (int z = 0; z < N; z++)
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++, i++)
                    {
                        Vector3 p = origin + new Vector3(x, y, z) * step;
                        cpu[i] = world.Sample(p, step);
                        cpuBase[i] = world.SampleUncarved(p, step);
                        crownIndex[i] = -1;
                        if (cpu[i] != cpuBase[i])
                        {
                            st.carved++;
                            if (p.y > net.BandHigh) st.aboveBand++;
                        }
                        float roofScale = 1f;
                        if (nb > 0) { world.ComputeWeights(p.x, p.z, w, r, nb); roofScale = world.DensityPerMetre(w, nb); }
                        float air = net.CarveAir(p, cpuBase[i], step, baseAt, roofScale, out bool crownUsed, out Vector3 crownPos);
                        if (crownUsed) st.crown++;
                        // the airCap cut-off is a kink: float noise there is not a bug
                        if (Mathf.Abs(air - net.AirCap) < 1e-3f) { st.skipped++; gain[i] = -1f; continue; }
                        if (crownUsed && Mathf.Abs(cpu[i]) < kNearSurface)
                        {
                            gain[i] = 1.5f * gateLift / (roofBand * roofScale);
                            crownIndex[i] = crowns.Count;
                            crowns.Add(crownPos);
                        }
                    }

            // the base field alone on the GPU: the grid, and one point per crown
            var gpuBase = new float[total];
            var gpuCrown = new float[crowns.Count];
            var bare = UnityEngine.Object.Instantiate(world);
            bare.caves = null;
            try
            {
                using (var bareSampler = new TerrainGpuSampler(cs))
                {
                    bareSampler.RefreshWorldParams(bare);
                    var reqs = new List<TerrainGpuSampler.Request>
                    {
                        new TerrainGpuSampler.Request { origin = origin, step = step, countX = N, countY = N, countZ = N, dest = gpuBase },
                    };
                    var one = new float[crowns.Count][];
                    for (int c = 0; c < crowns.Count; c++)
                    {
                        one[c] = new float[1];
                        reqs.Add(new TerrainGpuSampler.Request { origin = crowns[c], step = step, countX = 1, countY = 1, countZ = 1, dest = one[c] });
                    }
                    Assert.IsTrue(bareSampler.SubmitBatchSync(reqs.ToArray()), "GPU dispatch (caves off) failed");
                    for (int c = 0; c < crowns.Count; c++) gpuCrown[c] = one[c][0];
                }
            }
            finally { UnityEngine.Object.DestroyImmediate(bare); }

            for (i = 0; i < total; i++)
            {
                float baseDiff = Mathf.Abs(cpuBase[i] - gpuBase[i]);
                if (baseDiff > st.maxBaseDiff) st.maxBaseDiff = baseDiff;
                if (gain[i] < 0f || Mathf.Abs(cpu[i]) >= kNearSurface) continue;
                float tol = 1e-4f + baseDiff;
                if (crownIndex[i] >= 0)
                {
                    Vector3 cp = crowns[crownIndex[i]];
                    tol += gain[i] * Mathf.Abs(world.SampleUncarved(cp, step) - gpuCrown[crownIndex[i]]);
                }
                st.asserted++;
                if (cpu[i] != cpuBase[i]) st.assertedCarved++;
                float d = Mathf.Abs(cpu[i] - gpu[i]);
                if (d > st.maxDiff) st.maxDiff = d;
                if (d - tol > st.maxExcess || st.asserted == 1)
                {
                    st.maxExcess = d - tol;
                    st.worst = origin + new Vector3(i % N, (i / N) % N, i / (N * N)) * step;
                    st.baseDiffAtWorst = baseDiff;
                    st.tolAtWorst = tol;
                }
            }
            Debug.Log($"[CaveGpuParityTests] {site} at {centre}: {st.asserted} points within {kNearSurface} of the surface asserted " +
                      $"({st.assertedCarved} carved), max |CPU - GPU| = {st.maxDiff:E2}; worst against the tolerance at {st.worst}: " +
                      $"excess {st.maxExcess:E2} (tolerance {st.tolAtWorst:E2}, base field alone there {st.baseDiffAtWorst:E2}). " +
                      $"{st.carved} carved ({st.aboveBand} above the band), {st.crown} crown-gate samples ({crowns.Count} measured), " +
                      $"{st.skipped} skipped at the airCap kink; base field alone: max {st.maxBaseDiff:E2} over the grid");
            Assert.Greater(st.assertedCarved, 0, $"{site}: no carved point near the surface, so parity proves nothing");
            Assert.LessOrEqual(st.maxExcess, 0f, $"{site}: worst at {st.worst}");
            return st;
        }

        [Test, Category("GPU")]
        public void Gpu_MatchesCpu()
        {
            var world = World(out var net);

            // a cavern with rock above it in this world
            CaveNode node = default;
            bool found = false;
            for (int x = -10; x <= 10 && !found; x++)
                for (int z = -10; z <= 10 && !found; z++)
                    if (net.TryGetNode(new Vector3Int(x, -1, z), out var n) && n.cavern
                        && world.SampleUncarved(n.pos + Vector3.up * 30f, 0f) > 0f)
                    { node = n; found = true; }
            Assert.IsTrue(found, "no buried cavern near the origin");

            var st = Compare(world, net, node.pos, 3f, "cavern");
            Assert.Greater(st.carved, 0, "the grid around the cavern is not carved, so parity proves nothing");
        }

        // Task 5b: a meandering tunnel (round-cone segments, section ellipses,
        // sediment floor, radius noise, the group header skip on the GPU):
        // the first buried tunnel near the origin, a 33^3 grid at 1 m on a
        // bend of its centreline.
        [Test, Category("GPU")]
        public void Gpu_MatchesCpu_CurvyTunnel()
        {
            var world = World(out var net);
            var edges = new List<CaveEdge>();
            var path = new List<Vector3>();
            Vector3 site = default;
            bool found = false;
            for (int x = -6; x <= 6 && !found; x++)
                for (int z = -6; z <= 6 && !found; z++)
                {
                    edges.Clear();
                    net.EdgesOf(new Vector3Int(x, -1, z), edges);
                    foreach (var e in edges)
                    {
                        net.TunnelPath(e, path, out float R, out _, out _);
                        Vector3 m = path[path.Count / 2];
                        if (R > 6f || world.SampleUncarved(m + Vector3.up * 30f, 0f) <= 0f) continue;
                        site = net.Unwarped(m, 1f);
                        found = true;
                        break;
                    }
                }
            Assert.IsTrue(found, "no buried tunnel near the origin");
            var st = Compare(world, net, site, 1f, "curvy tunnel");
            Assert.Greater(st.carved, 0, "the grid around the tunnel is not carved, so parity proves nothing");
        }

        // Task 5c: a grotto (wide opening, grotto cavern above the band) on
        // the world with every cliff mouth made a grotto; 33^3 at 2 m on its face.
        [Test, Category("GPU")]
        public void Gpu_MatchesCpu_Grotto()
        {
            var world = World(out _);
            world.caves.pGrotto = 1f;
            var net = world.caves.Network(CaveFrame.Flat, world);
            CaveMouth m = default;
            bool found = false;
            foreach (var n in CaveOpeningTests.Nodes(net, 30))
                if (net.TryGetMouth(n, out m) && m.grotto) { found = true; break; }
            Assert.IsTrue(found, "no grotto within 30 cells of the origin");
            var st = Compare(world, net, m.face - m.outward * 10f, 2f, "grotto");
            Assert.Greater(st.carved, 0, "the grotto carved nothing in the grid");
        }

        // Task 7C: a great cavern (its own region grid, carried by every key in
        // reach): 33^3 at 3 m on its wall at floor height, lake shore included.
        [Test, Category("GPU")]
        public void Gpu_MatchesCpu_GreatCavern()
        {
            var world = World(out _);
            world.caves.pGreatCavern = 0.3f;
            var net = world.caves.Network(CaveFrame.Flat, world);
            var greats = new List<GreatCavern>();
            net.GreatCavernsNear(Vector2.zero, 3000f, greats);
            Assert.Greater(greats.Count, 0, "no great cavern within 3 km");
            var g = greats[0];
            var site = new Vector3(g.centre.x + 0.9f * g.radii.x, g.floorAlt + 10f, g.centre.z);
            var st = Compare(world, net, site, 3f, "great cavern");
            Assert.Greater(st.carved, 0, "the great cavern carved nothing in the grid");
        }

        [Test, Category("GPU")]
        public void Gpu_MatchesCpu_Openings()
        {
            var world = World(out var net);

            // The first cliff mouth, nodes scanned nearest the origin first:
            // a 33^3 grid at 1.5 m on its face holds the open stretch, the
            // fade and the crown-gated tunnel behind it.
            Assert.IsTrue(CaveOpeningTests.FirstMouth(net, 30, out _, out var mouth), "no cliff mouth within 30 cells of the origin");
            var st = Compare(world, net, mouth.face, 1.5f, "cliff mouth");
            Assert.Greater(st.carved, 0, "the mouth carved nothing in the grid, so parity proves nothing");
            Assert.Greater(st.crown, 0, "no sample reached the crown gate, so the crown path is untested");

            // The first skylight (cells scanned in a fixed order) whose shaft
            // cuts ground standing at least 8 m above the band's top: only
            // there does the sky-only (g = 1) path carve rock above bandHi.
            // The grid (33^3 at 2 m) sits on the shaft's axis with its top
            // 20 m above that ground.
            Vector3 axis = default;
            float ground = 0f;
            bool found = false;
            for (int x = -60; x <= 60 && !found; x++)
                for (int z = -60; z <= 60 && !found; z++)
                {
                    if (!net.TryGetNode(new Vector3Int(x, -1, z), out var n)
                        || !net.TrySkylight(n, out Vector3 b, out float _, out float top)) continue;
                    // the ground on the shaft's axis: the first solid sample from the shaft's top down
                    for (float y = top; y > b.y; y -= 1f)
                        if (world.SampleUncarved(new Vector3(b.x, y, b.z), 0f) > 0f)
                        {
                            if (y >= net.BandHigh + 8f) { axis = b; ground = y; found = true; }
                            break;
                        }
                }
            Assert.IsTrue(found, "no skylight in the scan cuts ground 8 m above the band");

            st = Compare(world, net, new Vector3(axis.x, ground - 12f, axis.z), 2f, "skylight");
            Assert.Greater(st.carved, 0, "the skylight carved nothing in the grid, so parity proves nothing");
            Assert.Greater(st.aboveBand, 0, "nothing carved above the band, so the sky-only (g = 1) path is untested");
        }
    }
}
