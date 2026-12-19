using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // Vertex pulling, Task 1: a streaming LOD0 chunk uploads its GPU geometry
    // direct and is drawn at once; its collider is read back from the drawn
    // mesh (AsyncGPUReadback) and bound when it lands. Until then the chunk
    // reports ColliderPending, which keeps IsLevel0ColliderReady false and the
    // collision tiles under it.
    //
    // Level-0 chunks (32^3 cells of 0.5 m) on BiomeWorld at the spawn, meshed
    // through TerrainGpuMesher.MeshBatchSync(directUpload: true) as in
    // TerrainGpuStyleMaskTests.MeshBatch_WritesStyleMask; readbacks completed
    // with AsyncGPUReadback.WaitAllRequests as in FloraGpuCullTests.
    // Written offline: UNRUN in Unity so far.
    public class Lod0ColliderReadbackTests
    {
        const string kDensity = "Assets/TerrainGen/Shaders/Compute/TerrainDensity.compute";
        const string kMesh = "Assets/TerrainGen/Shaders/Compute/TerrainMesh.compute";
        const string kStyle = "Assets/TerrainGen/Shaders/Compute/BiomeStyleMask.compute";
        const string kFlatWorld = "Assets/TerrainGen/Config/BiomeWorld.asset";
        const int kCells = 32;
        const float kCell = 0.5f;   // level 0: 16 m chunks

        readonly List<GameObject> _gos = new();

        [TearDown]
        public void TearDown()
        {
            AsyncGPUReadback.WaitAllRequests(); // nothing lands on a destroyed chunk's buffers
            foreach (var go in _gos)
                if (go != null) Object.DestroyImmediate(go); // MarchingChunk.OnDestroy frees its meshes
            _gos.Clear();
        }

        MarchingChunk NewLod0Chunk()
        {
            var go = new GameObject("Lod0ReadbackTestChunk", typeof(MeshFilter), typeof(MeshRenderer));
            _gos.Add(go);
            var c = go.AddComponent<MarchingChunk>();
            c.generateCollider = true;
            return c;
        }

        // A level-0 chunk whose column at (x, z) crosses the surface mid-height.
        static ChunkMeshJob Lod0Job(BiomeDensityField world, float x, float z, in BiomeStyleMaskParams p)
        {
            float cx = x + 0.5f * kCells * kCell, cz = z + 0.5f * kCells * kCell;
            float lo = -3000f, hi = 6000f;
            for (int it = 0; it < 40; it++) { float m = 0.5f * (lo + hi); if (world.SampleUncarved(new Vector3(cx, m, cz), 0f) > 0f) lo = m; else hi = m; }
            return new ChunkMeshJob
            {
                origin = new Vector3(x, Mathf.Floor(lo) - 0.5f * kCells * kCell, z),
                cells = new Vector3Int(kCells, kCells, kCells),
                cellSize = kCell,
                isoLevel = 0f,
                densitySampling = 1,
                renderField = world,
                buildCollider = true,
                refreshCollider = true,
                deferColliderBake = false,   // bind inline when the readback lands
                styleParams = p,
                styleParamsVersion = 3,
            };
        }

        // Meshes the chunks at the given (x, z) sites in one direct-upload
        // batch and hands the jobs to `apply` while the mesher (whose output
        // slot ApplyBuild copies from) is alive. Assert "still in flight"
        // INSIDE `apply`: the mesher's Dispose runs
        // AsyncGPUReadback.WaitAllRequests, which lands every collider
        // readback before this returns (editor batch 2026-12-19, run 1). Every job's slot is released
        // afterwards, as MCChunkManager.RecycleJob does.
        static void MeshDirect(Vector2[] sites, System.Action<List<ChunkMeshJob>> apply)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("no async GPU readback");
            var density = AssetDatabase.LoadAssetAtPath<ComputeShader>(kDensity);
            var mesh = AssetDatabase.LoadAssetAtPath<ComputeShader>(kMesh);
            var style = AssetDatabase.LoadAssetAtPath<ComputeShader>(kStyle);
            Assert.IsNotNull(density, kDensity);
            Assert.IsNotNull(mesh, kMesh);
            Assert.IsNotNull(style, kStyle);
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kFlatWorld);
            Assert.IsNotNull(world, kFlatWorld);
            var p = BiomeStyleMaskParams.From(world, null);

            var jobs = new List<ChunkMeshJob>();
            foreach (var s in sites) jobs.Add(Lod0Job(world, s.x, s.y, p));
            using (var sampler = new TerrainGpuSampler(density))
            using (var mesher = new TerrainGpuMesher(mesh, sampler, style))
            {
                sampler.RefreshWorldParams(world);
                Assert.IsTrue(mesher.IsAvailable, "GPU mesher unavailable");
                mesher.SetStyleMaskParams(p, 5);
                var meshed = new bool[jobs.Count];
                Assert.IsTrue(mesher.MeshBatchSync(jobs, meshed, directUpload: true), "GPU mesh batch failed");
                for (int i = 0; i < jobs.Count; i++)
                {
                    var j = jobs[i];
                    Assert.IsTrue(meshed[i], $"chunk {i} was not meshed on the GPU");
                    Assert.Greater(j.vertexCount, 0, $"chunk {i} at {j.origin} has no surface");
                    Assert.IsTrue(j.colliderFromGpu, $"chunk {i}: a direct-upload collider build must read its collider back");
                    Assert.IsFalse(j.colliderSharesRenderMesh, $"chunk {i}: no CPU copy to share");
                }
                try { apply(jobs); }
                finally { foreach (var j in jobs) j.ReleaseGpuMesh(); }
            }
        }

        struct Geometry
        {
            public Vector3[] positions, normals;
            public int[] indices;
        }

        // The drawn mesh's GPU buffers, as the shader sees them.
        static Geometry ReadRender(Mesh m)
        {
            int v = m.vertexCount;
            int n = (int)m.GetIndexCount(0);
            var verts = new ChunkMeshJob.PackedVertex[v];
            var idx = new int[n];
            using (var vb = m.GetVertexBuffer(0)) vb.GetData(verts, 0, 0, v);
            using (var ib = m.GetIndexBuffer()) ib.GetData(idx, 0, 0, n);
            var g = new Geometry { positions = new Vector3[v], normals = new Vector3[v], indices = idx };
            for (int i = 0; i < v; i++) { g.positions[i] = verts[i].position; g.normals[i] = verts[i].normal; }
            return g;
        }

        // The collider mesh's CPU copy, as PhysX, creatures and the NavMesh see it.
        static Geometry ReadCollider(Mesh m) =>
            new Geometry { positions = m.vertices, normals = m.normals, indices = m.GetIndices(0) };

        static void AssertSame(Geometry expect, Geometry actual, string what)
        {
            Assert.AreEqual(expect.positions.Length, actual.positions.Length, what + ": vertex count");
            Assert.AreEqual(expect.indices.Length, actual.indices.Length, what + ": index count");
            Assert.AreEqual(expect.normals.Length, actual.normals.Length, what + ": normal count (the 40-byte layout keeps them)");
            for (int i = 0; i < expect.positions.Length; i++)
            {
                // Vector3.Equals compares components exactly (== is approximate).
                Assert.IsTrue(expect.positions[i].Equals(actual.positions[i]), $"{what}: position {i} not bit-identical");
                Assert.IsTrue(expect.normals[i].Equals(actual.normals[i]), $"{what}: normal {i} not bit-identical");
            }
            for (int i = 0; i < expect.indices.Length; i++)
                Assert.AreEqual(expect.indices[i], actual.indices[i], $"{what}: index {i}");
        }

        static bool SameGeometry(Geometry a, Geometry b)
        {
            if (a.positions.Length != b.positions.Length || a.indices.Length != b.indices.Length) return false;
            for (int i = 0; i < a.positions.Length; i++) if (!a.positions[i].Equals(b.positions[i])) return false;
            for (int i = 0; i < a.indices.Length; i++) if (a.indices[i] != b.indices[i]) return false;
            return true;
        }

        [Test, Category("GPU")]
        public void DirectLod0_DrawsBeforeCollider_ThenColliderEqualsRender()
        {
            var c = NewLod0Chunk();
            MeshDirect(new[] { new Vector2(0f, 0f) }, jobs =>
            {
                Assert.IsTrue(c.ApplyBuild(jobs[0]), "direct LOD0 apply");
                Assert.Greater(c.RenderMesh.GetIndexCount(0), 0u, "drawn before its collider");
                Assert.IsTrue(c.ColliderPending, "collider readback in flight");
                Assert.IsNull(c.ColliderMesh, "no collider until the readback lands");
            });

            AsyncGPUReadback.WaitAllRequests();
            Assert.IsFalse(c.ColliderReadbackFailed, "readback failed");
            Assert.IsTrue(c.FinishColliderBake(), "nothing outstanding once it landed");
            Assert.IsFalse(c.ColliderPending);
            var col = c.ColliderMesh;
            Assert.IsNotNull(col, "collider bound when the readback landed");
            Assert.AreNotSame(c.RenderMesh, col, "the collider has its own CPU mesh");
            Assert.AreEqual(40, col.GetVertexBufferStride(0), "full 40-byte vertex (decision D3)");
            AssertSame(ReadRender(c.RenderMesh), ReadCollider(col), "collider vs render");
        }

        // A CPU LOD0 build of the chunk at (x, z): packed arrays, collider
        // sharing the render mesh (no edits), bound inline unless `defer`.
        static ChunkMeshJob CpuLod0Job(float x, float z, bool defer)
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kFlatWorld);
            Assert.IsNotNull(world, kFlatWorld);
            var j = Lod0Job(world, x, z, BiomeStyleMaskParams.From(world, null));
            j.deferColliderBake = defer;
            ChunkMesher.Build(j);
            Assert.IsNull(j.error, j.error?.ToString());
            Assert.Greater(j.vertexCount, 0, $"CPU chunk at {j.origin} has no surface");
            Assert.IsTrue(j.colliderSharesRenderMesh, "an unedited CPU LOD0 build shares its render mesh");
            Assert.IsFalse(j.colliderFromGpu);
            return j;
        }

        // The stale readback lands AFTER the newer collider decision: A's
        // readback is in flight when a CPU build B binds its collider inline.
        // Without the serial check, A would land last and bind A's geometry.
        [Test, Category("GPU")]
        public void ColliderReadback_StaleVersionIsDropped()
        {
            var c = NewLod0Chunk();
            var b = CpuLod0Job(16f, 0f, defer: false);
            Geometry a = default;
            MeshDirect(new[] { new Vector2(0f, 0f) }, jobs =>
            {
                Assert.IsTrue(c.ApplyBuild(jobs[0]), "apply A direct");
                a = ReadRender(c.RenderMesh);
                Assert.IsTrue(c.ColliderPending, "A's readback in flight");
                Assert.IsTrue(c.ApplyBuild(b), "apply B on the CPU: collider bound inline");
                Assert.IsFalse(c.ColliderPending, "B's collider decision supersedes A's readback");
            }); // the mesher's Dispose waits on every readback: A lands here, after B
            var gb = ReadCollider(c.RenderMesh);
            Assert.IsFalse(SameGeometry(a, gb), "the two sites must give different geometry");

            AsyncGPUReadback.WaitAllRequests();
            Assert.IsTrue(c.FinishColliderBake());
            Assert.IsFalse(c.ColliderPending);
            Assert.AreSame(c.RenderMesh, c.ColliderMesh, "collider still B's shared render mesh");
            AssertSame(gb, ReadCollider(c.ColliderMesh), "collider is B, A's late readback dropped");
        }

        // Released (pooled) while its readback is in flight: nothing binds.
        [Test, Category("GPU")]
        public void ColliderReadback_CancelledIsDropped()
        {
            var c = NewLod0Chunk();
            MeshDirect(new[] { new Vector2(0f, 0f) }, jobs =>
            {
                Assert.IsTrue(c.ApplyBuild(jobs[0]));
                Assert.IsTrue(c.ColliderPending, "readback in flight");
                c.CancelPendingColliderBake();
                Assert.IsFalse(c.ColliderPending, "a released chunk waits for nothing");
            }); // the readback lands in the mesher's Dispose, after the cancel
            AsyncGPUReadback.WaitAllRequests();
            Assert.IsNull(c.ColliderMesh, "the cancelled readback never binds");
            Assert.IsFalse(c.ColliderPending);
            Assert.IsFalse(c.ColliderReadbackFailed);
        }

        // Review fix round 1 (I1): a deferred CPU bake about to bind the
        // render mesh, then a GPU fill. The collider must never be cooked from
        // the GPU fill's zeroed CPU copy, and the mesh it is on keeps the CPU
        // geometry NavMesh and SurfaceMeshCache read.
        [Test, Category("GPU")]
        public void DirectLod0_OverPendingCpuBake_NeverCooksZeros()
        {
            var c = NewLod0Chunk();
            var cpu = CpuLod0Job(0f, 0f, defer: true);
            MeshDirect(new[] { new Vector2(0f, 0f), new Vector2(16f, 0f) }, jobs =>
            {
                Assert.IsTrue(c.ApplyBuild(jobs[0]), "A direct");
                AsyncGPUReadback.WaitAllRequests();
                Assert.IsTrue(c.FinishColliderBake());
                Mesh first = c.ColliderMesh;
                Assert.IsNotNull(first, "collider on its own readback mesh");

                Assert.IsTrue(c.ApplyBuild(cpu), "A on the CPU, collider bake deferred");
                Mesh cooking = c.RenderMesh;
                var ga = ReadCollider(cooking);
                Assert.IsTrue(c.ColliderBakePending, "bake in flight");
                Assert.AreSame(first, c.ColliderMesh, "the old collider stays bound while it cooks");

                Assert.IsTrue(c.ApplyBuild(jobs[1]), "B direct over the pending bake");
                Assert.AreNotSame(cooking, c.RenderMesh, "B is drawn from another mesh object");
                Assert.AreSame(cooking, c.ColliderMesh, "the CPU build's collider bound, not left to bind later");
                AssertSame(ga, ReadCollider(cooking), "its CPU copy is intact, not zeroed");
            });

            AsyncGPUReadback.WaitAllRequests();
            Assert.IsTrue(c.FinishColliderBake());
            Assert.IsNotNull(c.ColliderMesh);
            AssertSame(ReadRender(c.RenderMesh), ReadCollider(c.ColliderMesh), "collider is B");
        }

        // Two readbacks in flight: the newer one is what binds.
        [Test, Category("GPU")]
        public void ColliderReadback_TwoInFlight_NewerBinds()
        {
            var c = NewLod0Chunk();
            Geometry a = default;
            MeshDirect(new[] { new Vector2(0f, 0f), new Vector2(16f, 0f) }, jobs =>
            {
                Assert.IsTrue(c.ApplyBuild(jobs[0]), "apply A");
                a = ReadRender(c.RenderMesh);
                Assert.IsTrue(c.ApplyBuild(jobs[1]), "apply B over A's readback in flight");
            });
            var b = ReadRender(c.RenderMesh);
            Assert.IsFalse(SameGeometry(a, b), "the two sites must give different geometry");

            AsyncGPUReadback.WaitAllRequests();
            Assert.IsTrue(c.FinishColliderBake());
            Assert.IsFalse(c.ColliderPending);
            Assert.IsNotNull(c.ColliderMesh);
            AssertSame(b, ReadCollider(c.ColliderMesh), "collider is B, the newer of two readbacks");
        }

        // MCChunkManager.IsLevel0ColliderReady is !ColliderPending (plus the
        // key being ready), and the pump keeps the chunk while
        // FinishColliderBake is false.
        [Test, Category("GPU")]
        public void IsLevel0ColliderReady_FalseWhileReadbackPending()
        {
            var c = NewLod0Chunk();
            MeshDirect(new[] { new Vector2(0f, 0f) }, jobs =>
            {
                Assert.IsTrue(c.ApplyBuild(jobs[0]));
                Assert.IsTrue(c.ColliderPending, "pending until the readback lands");
                Assert.IsFalse(c.FinishColliderBake(), "the pump must keep a chunk whose readback is in flight");
                Assert.IsTrue(c.ColliderPending);
            });

            AsyncGPUReadback.WaitAllRequests();
            Assert.IsTrue(c.FinishColliderBake());
            Assert.IsFalse(c.ColliderPending);
        }

        // A collider bound to the render mesh (a synchronous build shares it)
        // keeps the mesh object it was cooked from, CPU copy intact, while a
        // direct build draws from another one; the old object is freed into
        // the spare once the readback's collider binds.
        [Test, Category("GPU")]
        public void DirectLod0_OverSharedCollider_KeepsTheCookedMesh()
        {
            var c = NewLod0Chunk();
            MeshDirect(new[] { new Vector2(0f, 0f), new Vector2(16f, 0f) }, jobs =>
            {
                // A: as BuildBatchSync applies it -- CPU copy, collider shares the render mesh.
                var a = jobs[0];
                var shared = new ChunkMeshJob
                {
                    vertexCount = a.vertexCount,
                    indexCount = a.indexCount,
                    bounds = a.bounds,
                    buildCollider = true,
                    refreshCollider = true,
                    deferColliderBake = false,
                    colliderSharesRenderMesh = true,
                    packedVerts = new ChunkMeshJob.PackedVertex[a.vertexCount],
                    packedIndices = new int[a.indexCount],
                };
                Assert.IsTrue(c.ApplyBuild(a), "A direct, to get its geometry");
                AsyncGPUReadback.WaitAllRequests();
                Assert.IsTrue(c.FinishColliderBake());
                var ga = ReadRender(c.RenderMesh);
                for (int i = 0; i < a.vertexCount; i++)
                    shared.packedVerts[i] = new ChunkMeshJob.PackedVertex { position = ga.positions[i], normal = ga.normals[i], color = Color.white };
                System.Array.Copy(ga.indices, shared.packedIndices, a.indexCount);
                Assert.IsTrue(c.ApplyBuild(shared), "A on the CPU path, collider shares the render mesh");
                Mesh cooked = c.RenderMesh;
                Assert.AreSame(cooked, c.ColliderMesh, "collider bound to the render mesh");

                Assert.IsTrue(c.ApplyBuild(jobs[1]), "B direct");
                Assert.AreNotSame(cooked, c.RenderMesh, "B is drawn from another mesh object");
                Assert.AreSame(cooked, c.ColliderMesh, "the collider keeps its cooked mesh meanwhile");
                AssertSame(ga, ReadCollider(cooked), "the cooked mesh keeps its CPU copy");
            });

            AsyncGPUReadback.WaitAllRequests();
            Assert.IsTrue(c.FinishColliderBake());
            var col = c.ColliderMesh;
            Assert.IsNotNull(col);
            Assert.AreNotSame(c.RenderMesh, col);
            AssertSame(ReadRender(c.RenderMesh), ReadCollider(col), "collider is B");
        }

        [Test]
        public void NeedsReadback_OnlyForSyncColliderBuilds()
        {
            Assert.IsTrue(MCChunkManager.NeedsReadbackFor(true, true), "BuildBatchSync: collision when it returns");
            Assert.IsFalse(MCChunkManager.NeedsReadbackFor(false, true), "streaming LOD0: direct, collider read back");
            Assert.IsFalse(MCChunkManager.NeedsReadbackFor(true, false), "no collider: direct");
            Assert.IsFalse(MCChunkManager.NeedsReadbackFor(false, false));
        }
    }
}
