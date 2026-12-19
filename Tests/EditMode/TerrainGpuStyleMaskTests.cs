using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 2 of the per-chunk biome materials plan: the GPU style mask
    // (Shaders/Compute/BiomeStyleMask.hlsl, BiomeStyleMask.compute CSStyleMask /
    // CSStyleMaskTest) against its C# twin BiomeStyleMask.Compute, on the
    // golden boxes of Task 1 (Tests/EditMode/Data/biome_style_mask_golden.json)
    // and on chunk grids at the spawn, 0-500 m from the origin, where the
    // noise-input rounding slack matters most (review fix round 1).
    //
    // The parity rule is a SUPERSET, not equality: the GPU widens every
    // interval past the C# one (MC_SM_GPU_* slack), so for every box
    // (cpu & ~gpu) == 0, and the golden truth is never excluded. Equality is
    // still expected for nearly every golden box (offline float port: 171 of
    // 173 since the input-rounding slack of fix round 1). Near the origin that
    // slack adds a few more extra bits.
    //
    // The HLSL score lines are duplicated from BiomeSelect.hlsl (that file
    // recompiles SandTerrain); these tests are what guards the duplication.
    public class TerrainGpuStyleMaskTests
    {
        const string kDensity = "Assets/TerrainGen/Shaders/Compute/TerrainDensity.compute";
        const string kMesh = "Assets/TerrainGen/Shaders/Compute/TerrainMesh.compute";
        const string kStyle = "Assets/TerrainGen/Shaders/Compute/BiomeStyleMask.compute";
        const string kFlatWorld = "Assets/TerrainGen/Config/BiomeWorld.asset";
        const string kPlanet = "Assets/TerrainGen/Config/PlanetField.asset";
        const string kRockLab = "Assets/TerrainGen/Config/RockLab/RockLabWorld.asset";
        // Over-inclusion sanity only (the rule is the superset): 0.97 of 55
        // would leave one box of headroom over the offline port's 54.
        const float kMinEqualFraction = 0.90f;

        static void Log(string s)
        {
            TestContext.WriteLine(s);
            Debug.Log(s);
        }

        static void LoadShaders(out ComputeShader density, out ComputeShader mesh, out ComputeShader style)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            density = AssetDatabase.LoadAssetAtPath<ComputeShader>(kDensity);
            mesh = AssetDatabase.LoadAssetAtPath<ComputeShader>(kMesh);
            style = AssetDatabase.LoadAssetAtPath<ComputeShader>(kStyle);
            Assert.IsNotNull(density, kDensity);
            Assert.IsNotNull(mesh, kMesh);
            Assert.IsNotNull(style, kStyle);
        }

        static BiomeStyleMaskTests.GoldenWorld GoldenWorld(string asset)
        {
            foreach (var gw in BiomeStyleMaskTests.LoadGolden().worlds)
                if (gw.asset == asset) return gw;
            Assert.Fail("no golden world " + asset);
            return null;
        }

        static Vector3 V(float[] a) => new Vector3(a[0], a[1], a[2]);

        // Boxes [mins[i], maxs[i]] of one world through CSStyleMaskTest.
        static uint[] RunGpu(string asset, bool planet, in BiomeStyleMaskParams p, List<Vector3> mins, List<Vector3> maxs)
        {
            LoadShaders(out var density, out var mesh, out var style);
            DensityField field;
            if (planet) field = AssetDatabase.LoadAssetAtPath<PlanetField>(asset);
            else field = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(asset);
            Assert.IsNotNull(field, asset);
            var gpu = new uint[mins.Count];
            using (var sampler = new TerrainGpuSampler(density))
            using (var mesher = new TerrainGpuMesher(mesh, sampler, style))
            {
                // _PlanetBuf, _BiomeBlendBuf and _BiomeBias filled exactly as at runtime
                sampler.RefreshWorldParams(field);
                Assert.IsTrue(mesher.IsAvailable, asset + ": GPU mesher unavailable");
                mesher.SetStyleMaskParams(p, 1);
                Assert.IsTrue(mesher.RunStyleMaskForTest(mins, maxs, gpu), asset + ": CSStyleMaskTest did not run");
            }
            return gpu;
        }

        // All golden boxes of one world through CSStyleMaskTest.
        static void CheckGoldenWorld(string asset, int expectBoxes)
        {
            var gw = GoldenWorld(asset);
            Assert.AreEqual(expectBoxes, gw.boxes.Length, asset + ": golden boxes");
            var p = BiomeStyleMaskTests.GoldenParams(gw);
            Assert.IsTrue(p.valid, asset);

            var mins = new List<Vector3>();
            var maxs = new List<Vector3>();
            foreach (var b in gw.boxes) { mins.Add(V(b.min)); maxs.Add(V(b.max)); }
            var gpu = RunGpu(asset, gw.planet, p, mins, maxs);

            int equal = 0;
            var diffs = new List<string>();
            for (int i = 0; i < gw.boxes.Length; i++)
            {
                var b = gw.boxes[i];
                uint cpu = BiomeStyleMask.Compute(p, mins[i], maxs[i]);
                uint truth = (uint)b.truth;
                Assert.AreEqual(0u, truth & ~gpu[i], $"{asset} level {b.level} box {mins[i]}..{maxs[i]}: GPU {gpu[i]:X} excludes truth {truth & ~gpu[i]:X}");
                Assert.AreEqual(0u, cpu & ~gpu[i], $"{asset} level {b.level} box {mins[i]}..{maxs[i]}: GPU {gpu[i]:X} drops C# bits {cpu & ~gpu[i]:X} (C# {cpu:X})");
                Assert.AreEqual(0u, gpu[i] & ~BiomeStyleMask.UnionMask(p), $"{asset} box {i}: GPU {gpu[i]:X} outside the union");
                if (gpu[i] == cpu) equal++;
                else diffs.Add($"{asset} level {b.level} {mins[i]}..{maxs[i]}: GPU {gpu[i]:X} C# {cpu:X} model {b.mask:X}");
            }
            foreach (var d in diffs) Log("[TerrainGpuStyleMask] " + d);
            Log($"[TerrainGpuStyleMask] {asset}: GPU == C# for {equal} of {gw.boxes.Length} golden boxes");
            Assert.GreaterOrEqual(equal, Mathf.CeilToInt(kMinEqualFraction * gw.boxes.Length), $"{asset}: GPU == C# for only {equal} of {gw.boxes.Length}");
        }

        [Test, Category("GPU")]
        public void GpuMask_EqualsCpuTwin_Flat() => CheckGoldenWorld(kFlatWorld, 55);

        [Test, Category("GPU")]
        public void GpuMask_EqualsCpuTwin_Planet() => CheckGoldenWorld(kPlanet, 58);

        [Test, Category("GPU")]
        public void GpuMask_EqualsCpuTwin_LabTiles() => CheckGoldenWorld(kRockLab, 60);

        // ------------------------------------------------------------ spawn

        // Every clipmap chunk (S = 16 * 2^k m, k = 0..5) whose origin lies in
        // [0, 500)^2 of the spawn: flat at y [-20, S - 20), planet on the
        // surface above the pole the spawn faces ((0, R, 0) + (x, -, z)).
        // 1365 boxes per world. Near the origin the noise inputs are smallest,
        // so the absolute input-rounding error is largest relative to them.
        internal static void SpawnBoxes(bool planet, float radius, List<Vector3> mins, List<Vector3> maxs)
        {
            for (int k = 0; k < 6; k++)
            {
                float S = 16f * (1 << k);
                for (float x = 0f; x < 500f; x += S)
                    for (float z = 0f; z < 500f; z += S)
                    {
                        float y = planet ? Mathf.Floor((radius - 0.5f * S) / S) * S : -20f;
                        mins.Add(new Vector3(x, y, z));
                        maxs.Add(new Vector3(x + S, y + S, z + S));
                    }
            }
        }

        static void CheckSpawn(string asset, bool planet)
        {
            BiomeStyleMaskParams p;
            float radius = 0f;
            if (planet)
            {
                var pf = AssetDatabase.LoadAssetAtPath<PlanetField>(asset);
                Assert.IsNotNull(pf, asset);
                p = BiomeStyleMaskParams.From(pf.surface as BiomeDensityField, pf);
                radius = pf.radius;
            }
            else p = BiomeStyleMaskParams.From(AssetDatabase.LoadAssetAtPath<BiomeDensityField>(asset), null);
            Assert.IsTrue(p.valid, asset);
            var mins = new List<Vector3>();
            var maxs = new List<Vector3>();
            SpawnBoxes(planet, radius, mins, maxs);
            Assert.AreEqual(1365, mins.Count, "spawn boxes");
            var gpu = RunGpu(asset, planet, p, mins, maxs);
            uint union = BiomeStyleMask.UnionMask(p);
            int equal = 0, multi = 0;
            for (int i = 0; i < mins.Count; i++)
            {
                uint cpu = BiomeStyleMask.Compute(p, mins[i], maxs[i]);
                Assert.AreEqual(0u, cpu & ~gpu[i], $"{asset} spawn box {mins[i]}..{maxs[i]}: GPU {gpu[i]:X} drops C# bits {cpu & ~gpu[i]:X} (C# {cpu:X})");
                Assert.AreEqual(0u, gpu[i] & ~union, $"{asset} spawn box {i}: GPU {gpu[i]:X} outside the union");
                Assert.AreNotEqual(0u, gpu[i], $"{asset} spawn box {i}: no mask");
                if (gpu[i] == cpu) equal++;
                if (BiomeStyleMask.BitCount(cpu) >= 2) multi++;
            }
            Log($"[TerrainGpuStyleMask] {asset} spawn: GPU == C# for {equal} of {mins.Count} boxes ({multi} with >= 2 C# bits)");
            // over-inclusion sanity (offline port: 1357 / 1365 flat, 1325 / 1365 planet)
            Assert.GreaterOrEqual(equal, Mathf.CeilToInt(kMinEqualFraction * mins.Count), $"{asset} spawn: GPU == C# too rarely");
        }

        [Test, Category("GPU")]
        public void GpuMask_SupersetOfCpuTwin_SpawnFlat() => CheckSpawn(kFlatWorld, false);

        [Test, Category("GPU")]
        public void GpuMask_SupersetOfCpuTwin_SpawnPlanet() => CheckSpawn(kPlanet, true);

        // ------------------------------------------------------------ meshing

        // A 32^3-cell LOD1 chunk (1 m cells, 32 m) at golden box (x, z), centred
        // vertically on the surface there.
        static ChunkMeshJob Lod1Job(BiomeDensityField world, Vector3 boxMin, in BiomeStyleMaskParams p)
        {
            const int cells = 32;
            const float cell = 1f;
            float cx = boxMin.x + 0.5f * cells * cell, cz = boxMin.z + 0.5f * cells * cell;
            float lo = -3000f, hi = 6000f;
            for (int it = 0; it < 40; it++) { float m = 0.5f * (lo + hi); if (world.SampleUncarved(new Vector3(cx, m, cz), 0f) > 0f) lo = m; else hi = m; }
            return new ChunkMeshJob
            {
                origin = new Vector3(boxMin.x, Mathf.Floor(lo) - 0.5f * cells * cell, boxMin.z),
                cells = new Vector3Int(cells, cells, cells),
                cellSize = cell,
                isoLevel = 0f,
                densitySampling = 1,
                renderField = world,
                styleParams = p,
                styleParamsVersion = 3,
            };
        }

        // Two golden BiomeWorld level-1 boxes whose model mask has >= 2 bits:
        // chunks that straddle a biome border.
        static List<Vector3> BorderSites(int count)
        {
            var sites = new List<Vector3>();
            foreach (var b in GoldenWorld(kFlatWorld).boxes)
                if (b.level == 1 && BiomeStyleMask.BitCount((uint)b.mask) >= 2 && sites.Count < count) sites.Add(V(b.min));
            Assert.AreEqual(count, sites.Count, "golden level-1 border boxes");
            return sites;
        }

        [Test, Category("GPU")]
        public void MeshBatch_WritesStyleMask()
        {
            LoadShaders(out var density, out var mesh, out var style);
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kFlatWorld);
            Assert.IsNotNull(world, kFlatWorld);
            var p = BiomeStyleMaskParams.From(world, null);
            Assert.IsTrue(p.valid);
            var jobs = new List<ChunkMeshJob>();
            foreach (var s in BorderSites(2))
            {
                var job = Lod1Job(world, s, p);
                job.styleParamsVersion = -7;   // the GPU path re-stamps it from the batch
                ChunkMesher.EnsurePackedCapacity(job, TerrainGpuMesher.VertexCapacity, TerrainGpuMesher.IndexCapacity);
                jobs.Add(job);
            }
            using (var sampler = new TerrainGpuSampler(density))
            using (var mesher = new TerrainGpuMesher(mesh, sampler, style))
            {
                sampler.RefreshWorldParams(world);
                Assert.IsTrue(mesher.IsAvailable, "GPU mesher unavailable");
                mesher.SetStyleMaskParams(p, 5);
                var meshed = new bool[jobs.Count];
                Assert.IsTrue(mesher.MeshBatchSync(jobs, meshed, false), "GPU mesh batch failed");
                for (int i = 0; i < jobs.Count; i++) Assert.IsTrue(meshed[i], $"chunk {i} was not meshed on the GPU");
            }
            for (int i = 0; i < jobs.Count; i++)
            {
                var job = jobs[i];
                Assert.Greater(job.vertexCount, 0, $"chunk {i} at {job.origin} has no surface");
                Vector3 min = job.origin + job.bounds.min, max = job.origin + job.bounds.max;
                uint cpu = BiomeStyleMask.Compute(p, min, max);
                Log($"[TerrainGpuStyleMask] LOD1 chunk {i} {min}..{max}: GPU {job.styleMask:X} C# {cpu:X}");
                Assert.AreNotEqual(0u, job.styleMask, $"chunk {i}: no style mask");
                Assert.AreEqual(5, job.styleParamsVersion, $"chunk {i}: version not stamped from the batch");
                Assert.AreEqual(0u, cpu & ~job.styleMask, $"chunk {i}: GPU {job.styleMask:X} drops C# bits {cpu & ~job.styleMask:X}");
                Assert.AreEqual(0u, job.styleMask & ~BiomeStyleMask.UnionMask(p), $"chunk {i}: GPU {job.styleMask:X} outside the union");
            }
        }

        // The CPU path (edited chunks, slow-retry keys): ChunkMesher.Build
        // computes the mask from job.styleParams over its packed bounds, and
        // 0 without usable params.
        [Test]
        public void CpuBuild_WritesStyleMask()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kFlatWorld);
            Assert.IsNotNull(world, kFlatWorld);
            var p = BiomeStyleMaskParams.From(world, null);
            Assert.IsTrue(p.valid);
            var site = BorderSites(1)[0];

            var job = Lod1Job(world, site, p);
            ChunkMesher.Build(job);
            Assert.IsNull(job.error, job.error?.ToString());
            Assert.Greater(job.vertexCount, 0, $"chunk at {job.origin} has no surface");
            uint expect = BiomeStyleMask.Compute(p, job.origin + job.bounds.min, job.origin + job.bounds.max);
            Assert.AreNotEqual(0u, job.styleMask, "no style mask");
            Assert.AreEqual(expect, job.styleMask);
            Assert.AreEqual(3, job.styleParamsVersion, "the CPU path keeps the creator's version");

            var none = Lod1Job(world, site, default);
            ChunkMesher.Build(none);
            Assert.Greater(none.vertexCount, 0);
            Assert.AreEqual(0u, none.styleMask, "invalid params must give 0 (the union material)");
        }
    }
}
