using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Terrain material stack plan, Task 8: the erosion filter's signed ridge
    // signal (-1 crease .. +1 ridge, 0 none) in vertex colour R, from the CPU
    // mesher (ChunkMesher.VertexColorWithAO via DensityField.SurfaceRidge) and
    // the GPU mesher (TerrainMesh.compute MC_VertexColor via
    // EvaluateWorldDensityR). Both take it at the AO probe point.
    public class RidgeMaskTests
    {
        const string kConfig = "Assets/TerrainGen/Config/";
        readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) Object.DestroyImmediate(o);
            _made.Clear();
        }

        BiomeDensityField OneBiomeWorld(string biomeAsset)
        {
            var b = AssetDatabase.LoadAssetAtPath<Biome>(kConfig + biomeAsset);
            Assert.IsNotNull(b, biomeAsset);
            var w = ScriptableObject.CreateInstance<BiomeDensityField>();
            _made.Add(w);
            w.biomes = new[] { b };
            return w;
        }

        // A 32^3-cell chunk with 8 m cells (256 m: several gullies and ridges at
        // the 350 m erosion scale) centred vertically on the surface at (0, 0).
        static ChunkMeshJob Job(BiomeDensityField world)
        {
            const int cells = 32;
            const float cell = 8f;
            float lo = -800f, hi = 800f;
            for (int it = 0; it < 40; it++) { float m = 0.5f * (lo + hi); if (world.SampleUncarved(new Vector3(cell * cells * 0.5f, m, cell * cells * 0.5f), 0f) > 0f) lo = m; else hi = m; }
            return new ChunkMeshJob
            {
                origin = new Vector3(0f, Mathf.Floor(lo - cell * cells * 0.5f), 0f),
                cells = new Vector3Int(cells, cells, cells),
                cellSize = cell,
                isoLevel = 0f,
                densitySampling = 1,
                renderField = world,
            };
        }

        [Test]
        public void ErodedField_HasCreasesAndRidges()
        {
            var job = Job(OneBiomeWorld("MountainBiome.asset"));
            ChunkMesher.Build(job);
            Assert.Greater(job.colors.Count, 100, "the chunk has no surface");
            int creases = 0, ridges = 0;
            foreach (Color c in job.colors)
            {
                Assert.That(c.r >= -1f && c.r <= 1f && !float.IsNaN(c.r), $"ridge {c.r} out of [-1, 1]");
                if (c.r < -0.3f) creases++;
                if (c.r > 0.3f) ridges++;
            }
            Debug.Log($"[RidgeMaskTests] Mountain chunk: {job.colors.Count} vertices, {creases} creases (< -0.3), {ridges} ridges (> 0.3)");
            Assert.Greater(creases, 0, "no creases");
            Assert.Greater(ridges, 0, "no ridges");
        }

        [Test]
        public void NonErodedField_WritesZeroRidge()
        {
            var job = Job(OneBiomeWorld("DesertBiome.asset"));
            ChunkMesher.Build(job);
            Assert.Greater(job.colors.Count, 0, "the chunk has no surface");
            foreach (Color c in job.colors) Assert.AreEqual(0f, c.r, "a dune vertex carries a ridge signal");
        }

        [Test, Category("GPU")]
        public void GpuRidge_MatchesCpu()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var density = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Compute/TerrainDensity.compute");
            var mesh = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Compute/TerrainMesh.compute");
            Assert.IsNotNull(density); Assert.IsNotNull(mesh);
            var world = OneBiomeWorld("MountainBiome.asset");

            var cpu = Job(world);
            ChunkMesher.Build(cpu);

            var gpu = Job(world);
            ChunkMesher.EnsurePackedCapacity(gpu, TerrainGpuMesher.VertexCapacity, TerrainGpuMesher.IndexCapacity);
            using (var sampler = new TerrainGpuSampler(density))
            using (var mesher = new TerrainGpuMesher(mesh, sampler))
            {
                sampler.RefreshWorldParams(world);
                Assert.IsTrue(mesher.IsAvailable, "GPU mesher unavailable");
                var meshed = new bool[1];
                Assert.IsTrue(mesher.MeshBatchSync(new[] { gpu }, meshed, false), "GPU mesh batch failed");
                Assert.IsTrue(meshed[0], "the chunk was not meshed on the GPU");
            }

            // match vertices by position (same grid, same surface: within a few mm)
            var cpuByKey = new Dictionary<Vector3Int, int>();
            for (int i = 0; i < cpu.verts.Count; i++) cpuByKey[Key(cpu.verts[i])] = i;
            int matched = 0;
            float maxDiff = 0f;
            for (int i = 0; i < gpu.vertexCount; i++)
            {
                var v = gpu.packedVerts[i];
                if (!cpuByKey.TryGetValue(Key(v.position), out int j)) continue;
                matched++;
                maxDiff = Mathf.Max(maxDiff, Mathf.Abs(v.color.r - cpu.colors[j].r));
            }
            Debug.Log($"[RidgeMaskTests] GPU vs CPU ridge: {matched} of {gpu.vertexCount} GPU vertices matched, max |dR| = {maxDiff:E2}");
            Assert.Greater(matched, gpu.vertexCount / 2, "too few vertices matched to compare");
            Assert.LessOrEqual(maxDiff, 2e-3f);
        }

        static Vector3Int Key(Vector3 p) => new Vector3Int(Mathf.RoundToInt(p.x * 100f), Mathf.RoundToInt(p.y * 100f), Mathf.RoundToInt(p.z * 100f));

        [Test, Category("ShaderCompile")]
        public void MeshAndDensityKernels_Compile()
        {
            foreach (string path in new[] { "Assets/TerrainGen/Shaders/Compute/TerrainMesh.compute", "Assets/TerrainGen/Shaders/Compute/TerrainDensity.compute" })
            {
                var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
                Assert.IsNotNull(cs, path);
                var errors = new List<string>();
                foreach (var m in ShaderUtil.GetComputeShaderMessages(cs))
                    if (m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error) errors.Add($"{m.message} ({m.file}:{m.line})");
                Assert.IsEmpty(errors, path + ":\n" + string.Join("\n", errors));
            }
        }
    }
}
