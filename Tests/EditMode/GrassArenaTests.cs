using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // Vertex pulling, Task 6: grass scatters from the drawn geometry whether it
    // lives in the chunk's Mesh or in the shared TerrainArena. One chunk is
    // built once on the CPU and applied to a mesh-path chunk and to a pulled
    // chunk (arena range not at 0). Written offline: UNRUN in Unity so far.
    [Category("GPU")]
    public class GrassArenaTests
    {
        const string kDensity = "Assets/TerrainGen/Shaders/Compute/TerrainDensity.compute";
        const string kMesh = "Assets/TerrainGen/Shaders/Compute/TerrainMesh.compute";
        const string kStyle = "Assets/TerrainGen/Shaders/Compute/BiomeStyleMask.compute";
        const string kScatter = "Assets/TerrainGen/Shaders/Compute/GrassScatter.compute";
        const string kFlatWorld = "Assets/TerrainGen/Config/BiomeWorld.asset";

        readonly List<GameObject> _gos = new();
        readonly List<IDisposable> _disposables = new();
        TerrainArena _arena;

        [TearDown]
        public void TearDown()
        {
            AsyncGPUReadback.WaitAllRequests();
            foreach (var go in _gos) if (go != null) UnityEngine.Object.DestroyImmediate(go);
            _gos.Clear();
            for (int i = _disposables.Count - 1; i >= 0; i--) _disposables[i].Dispose();
            _disposables.Clear();
            _arena?.Dispose();
            _arena = null;
        }

        static T Load<T>(string path) where T : UnityEngine.Object
        {
            var a = AssetDatabase.LoadAssetAtPath<T>(path);
            Assert.IsNotNull(a, path);
            return a;
        }

        MarchingChunk NewChunk(TerrainArena arena, TerrainGpuMesher uploader)
        {
            var go = new GameObject("GrassArenaTestChunk", typeof(MeshFilter), typeof(MeshRenderer));
            _gos.Add(go);
            var c = go.AddComponent<MarchingChunk>();
            c.generateCollider = false;
            c.lodLevel = 1;
            c.Uploader = uploader;
            c.Arena = arena;
            return c;
        }

        // The scatter of one slot: its count and its blade bytes.
        static uint ScatterOne(GrassSystem sys, MarchingChunk chunk, out uint[] blades)
        {
            Assert.IsTrue(chunk.TryGetDrawnGeometry(out var g), "drawn geometry");
            var slot = sys.Acquire();
            Assert.IsNotNull(slot);
            var biome = GrassSystem.BiomeParams.Uniform(4f, Color.green, Color.yellow); // Empty grows nothing
            sys.Scatter(slot, g.vertices, g.indices, g.firstIndex, g.indexCount, chunk.transform.localToWorldMatrix, 1, biome, Vector4.zero);
            if (g.callerDisposes) { g.vertices.Dispose(); g.indices.Dispose(); }
            return sys.ReadSlotForTest(slot, out blades);
        }

        [Test]
        public void Scatter_FromArena_EqualsScatterFromMesh()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var world = Load<BiomeDensityField>(kFlatWorld);
            var sampler = new TerrainGpuSampler(Load<ComputeShader>(kDensity));
            _disposables.Add(sampler);
            var mesher = new TerrainGpuMesher(Load<ComputeShader>(kMesh), sampler, Load<ComputeShader>(kStyle));
            _disposables.Add(mesher);
            Assert.IsTrue(mesher.CanUploadToArena);

            const int cells = 32;
            float cell = 1f;
            float lo = -3000f, hi = 6000f;
            float cx = 0.5f * cells * cell;
            for (int it = 0; it < 40; it++) { float m = 0.5f * (lo + hi); if (world.SampleUncarved(new Vector3(cx, m, cx), 0f) > 0f) lo = m; else hi = m; }
            var job = new ChunkMeshJob
            {
                origin = new Vector3(0f, Mathf.Floor(lo) - 0.5f * cells * cell, 0f),
                cells = new Vector3Int(cells, cells, cells),
                cellSize = cell, isoLevel = 0f, densitySampling = 1, renderField = world,
                styleParams = BiomeStyleMaskParams.From(world, null), styleParamsVersion = 3,
            };
            ChunkMesher.Build(job);
            Assert.IsNull(job.error, job.error?.ToString());
            Assert.Greater(job.vertexCount, 0, "the chunk has a surface");

            _arena = new TerrainArena(Load<ComputeShader>(MCChunkManager.ArenaComputePath));
            Assert.IsTrue(_arena.IsValid);
            Assert.IsTrue(_arena.TryAllocate(256 * 2, 768 * 3, out _), "placeholder: the range does not start at 0");

            var meshChunk = NewChunk(null, null);
            Assert.IsTrue(meshChunk.ApplyBuild(job), "mesh path apply");
            var pulled = NewChunk(_arena, mesher);
            Assert.IsTrue(pulled.ApplyBuild(job), "pulled apply");
            Assert.AreNotEqual(0u, pulled.DrawnRange.indexStart, "pulled range is offset");

            var gs = ScriptableObject.CreateInstance<GrassSettings>();
            gs.compute = Load<ComputeShader>(kScatter);
            gs.maxSlots = 4;
            var sys = new GrassSystem(gs);
            _disposables.Add(sys);
            uint a = ScatterOne(sys, meshChunk, out var bladesMesh);
            uint b = ScatterOne(sys, pulled, out var bladesArena);
            Assert.Greater(a, 0u, "grass grows on this chunk");
            Assert.AreEqual(a, b, "blade count");
            Assert.AreEqual(GrassSystem.BladeStride / 4, bladesMesh.Length / (int)a, "words per blade (32-byte record)");
            // Blades land in InterlockedAdd order, which differs from dispatch
            // to dispatch: compare them as a set.
            CollectionAssert.AreEqual(SortedBlades(bladesMesh, (int)a), SortedBlades(bladesArena, (int)b), "blade bytes");
        }

        static string[] SortedBlades(uint[] words, int count)
        {
            int stride = words.Length / count;
            var s = new string[count];
            for (int i = 0; i < count; i++) s[i] = string.Join(",", new System.ArraySegment<uint>(words, i * stride, stride));
            System.Array.Sort(s, System.StringComparer.Ordinal);
            return s;
        }
    }
}
