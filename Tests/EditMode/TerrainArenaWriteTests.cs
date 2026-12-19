using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // Vertex pulling, Task 3: chunk geometry written into the shared
    // TerrainArena (GPU batches at the counts hop, CPU builds by
    // UploadToArena) and the arena ranges a chunk owns. BiomeWorld at the
    // spawn, as Lod0ColliderReadbackTests; one seed (the world asset's).
    // Written offline: UNRUN in Unity so far.
    [Category("GPU")]
    public class TerrainArenaWriteTests
    {
        const string kDensity = "Assets/TerrainGen/Shaders/Compute/TerrainDensity.compute";
        const string kMesh = "Assets/TerrainGen/Shaders/Compute/TerrainMesh.compute";
        const string kStyle = "Assets/TerrainGen/Shaders/Compute/BiomeStyleMask.compute";
        const string kArena = MCChunkManager.ArenaComputePath;
        const string kFlatWorld = "Assets/TerrainGen/Config/BiomeWorld.asset";
        const int kCells = 32;

        readonly List<GameObject> _gos = new();
        readonly List<IDisposable> _disposables = new();
        TerrainArena _arena;
        int _frame;

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            _frame = 100;
        }

        [TearDown]
        public void TearDown()
        {
            AsyncGPUReadback.WaitAllRequests();
            foreach (var go in _gos)
                if (go != null) UnityEngine.Object.DestroyImmediate(go);
            _gos.Clear();
            // Mesher before sampler (reverse order of creation), the arena last:
            // the chunks above may free into it on destroy.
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

        TerrainArena NewArena()
        {
            _arena = new TerrainArena(Load<ComputeShader>(kArena));
            Assert.IsTrue(_arena.IsValid, "arena");
            _arena.FrameSource = () => _frame;
            return _arena;
        }

        BiomeDensityField World() => Load<BiomeDensityField>(kFlatWorld);

        // A sampler + mesher on the flat world; disposed in TearDown.
        TerrainGpuMesher NewMesher(BiomeDensityField world, out BiomeStyleMaskParams p)
        {
            var sampler = new TerrainGpuSampler(Load<ComputeShader>(kDensity));
            _disposables.Add(sampler);
            var mesher = new TerrainGpuMesher(Load<ComputeShader>(kMesh), sampler, Load<ComputeShader>(kStyle));
            _disposables.Add(mesher);
            sampler.RefreshWorldParams(world);
            p = BiomeStyleMaskParams.From(world, null);
            mesher.SetStyleMaskParams(p, 5);
            return mesher;
        }

        // A chunk at level `level` (32 cells of 0.5 * 2^level m) whose column
        // at (x, z) crosses the surface mid-height. LOD0 builds a collider.
        static ChunkMeshJob Job(BiomeDensityField world, int level, float x, float z, in BiomeStyleMaskParams p)
        {
            float cell = 0.5f * (1 << level);
            float cx = x + 0.5f * kCells * cell, cz = z + 0.5f * kCells * cell;
            float lo = -3000f, hi = 6000f;
            for (int it = 0; it < 40; it++) { float m = 0.5f * (lo + hi); if (world.SampleUncarved(new Vector3(cx, m, cz), 0f) > 0f) lo = m; else hi = m; }
            return new ChunkMeshJob
            {
                origin = new Vector3(x, Mathf.Floor(lo) - 0.5f * kCells * cell, z),
                cells = new Vector3Int(kCells, kCells, kCells),
                cellSize = cell,
                isoLevel = 0f,
                densitySampling = 1,
                renderField = world,
                buildCollider = level == 0,
                refreshCollider = level == 0,
                deferColliderBake = false,
                styleParams = p,
                styleParamsVersion = 3,
            };
        }

        MarchingChunk NewChunk(int level, TerrainArena arena, TerrainGpuMesher uploader)
        {
            var go = new GameObject("ArenaWriteTestChunk", typeof(MeshFilter), typeof(MeshRenderer));
            _gos.Add(go);
            var c = go.AddComponent<MarchingChunk>();
            c.generateCollider = level == 0;
            c.lodLevel = level;
            c.Uploader = uploader;
            c.Arena = arena;
            return c;
        }

        static uint[] ArenaVertexWords(TerrainArena a, in ArenaRange r)
        {
            int words = (int)r.vertexCount * (TerrainArena.VertexStride / 4);
            var w = new uint[words];
            a.Vertices.GetData(w, 0, (int)r.vertexStart * (TerrainArena.VertexStride / 4), words);
            return w;
        }

        static int[] ArenaIndices(TerrainArena a, in ArenaRange r)
        {
            var idx = new int[r.indexCount];
            a.Indices.GetData(idx, 0, (int)r.indexStart, (int)r.indexCount);
            return idx;
        }

        static uint[] Words(ChunkMeshJob.PackedVertex[] v, int count) =>
            MemoryMarshal.Cast<ChunkMeshJob.PackedVertex, uint>(new ReadOnlySpan<ChunkMeshJob.PackedVertex>(v, 0, count)).ToArray();

        // One triangle at x .. x+1 (CPU-packed, chunk-local indices).
        static ChunkMeshJob Triangle(float x)
        {
            var j = new ChunkMeshJob
            {
                vertexCount = 3,
                indexCount = 3,
                packedVerts = new ChunkMeshJob.PackedVertex[3],
                packedIndices = new[] { 0, 1, 2 },
                bounds = new Bounds(new Vector3(x + 0.5f, 0f, 0.5f), new Vector3(1f, 0f, 1f)),
            };
            var p = new[] { new Vector3(x, 0, 0), new Vector3(x, 0, 1), new Vector3(x + 1, 0, 0) };
            for (int i = 0; i < 3; i++)
                j.packedVerts[i] = new ChunkMeshJob.PackedVertex { position = p[i], normal = Vector3.up, color = Color.white };
            return j;
        }

        // ------------------------------------------------------------ copies --

        // One GPU dispatch of a LOD1 chunk, copied twice from its output slot:
        // into a Mesh (CopyInto, both bases 0) and into an arena range at
        // vertex 256*7, index 768*5 (the first range is a placeholder of
        // exactly that size). Vertex bytes equal; arena indices rebased by
        // vertexStart. One dispatch, not two: vertex order differs between
        // dispatches (InterlockedAdd slots), so two batches never compare.
        [Test]
        public void CopyToArena_EqualsMeshCopy()
        {
            var world = World();
            var mesher = NewMesher(world, out var p);
            Assert.IsTrue(mesher.IsAvailable, "GPU mesher unavailable");

            var job = Job(world, 1, 0f, 0f, p);
            var meshed = new bool[1];
            Assert.IsTrue(mesher.MeshBatchSync(new[] { job }, meshed, directUpload: true));
            Assert.IsTrue(meshed[0]);
            Assert.Greater(job.vertexCount, 0, "the chunk has a surface");
            Assert.AreSame(mesher, job.gpuMeshOwner, "mesh path: the job holds its slot");

            // Mesh path.
            var meshChunk = NewChunk(1, null, null);
            Assert.IsTrue(meshChunk.ApplyBuild(job), "mesh-path apply (CopyInto)");
            Mesh m = meshChunk.RenderMesh;
            int v = m.vertexCount, n = (int)m.GetIndexCount(0);
            Assert.AreEqual(job.vertexCount, v);
            Assert.AreEqual(job.indexCount, n);
            var meshVerts = new ChunkMeshJob.PackedVertex[v];
            var meshIdx = new int[n];
            using (var vb = m.GetVertexBuffer(0)) vb.GetData(meshVerts, 0, 0, v);
            using (var ib = m.GetIndexBuffer()) ib.GetData(meshIdx, 0, 0, n);

            // Arena path from the same slot, at a range that does not start at 0.
            var arena = NewArena();
            Assert.IsTrue(arena.TryAllocate(256 * 7, 768 * 5, out _), "placeholder");
            Assert.IsTrue(mesher.CopyHeldSlotToArenaForTest(job, arena), "copied into the arena");
            job.ReleaseGpuMesh();
            Assert.IsTrue(job.HoldsArenaRange);
            var r = job.arenaRange;
            Assert.AreEqual(256u * 7, r.vertexStart);
            Assert.AreEqual(768u * 5, r.indexStart);
            Assert.AreEqual((uint)v, r.vertexCount);
            Assert.AreEqual((uint)n, r.indexCount);

            CollectionAssert.AreEqual(Words(meshVerts, v), ArenaVertexWords(arena, r), "vertex bytes");
            var ai = ArenaIndices(arena, r);
            for (int i = 0; i < n; i++)
                Assert.AreEqual(meshIdx[i], ai[i] - (int)r.vertexStart, $"index {i}");
            job.ReleaseArenaRange();
        }

        // The counts hop in pulled mode (a second dispatch of the same chunk):
        // no slot reference, the same counts as the mesh path, at the range
        // after the placeholder.
        [Test]
        public void CountsHop_CopiesIntoArena_SameCounts()
        {
            var world = World();
            var mesher = NewMesher(world, out var p);
            Assert.IsTrue(mesher.IsAvailable, "GPU mesher unavailable");
            var meshJob = Job(world, 1, 0f, 0f, p);
            var meshed = new bool[1];
            Assert.IsTrue(mesher.MeshBatchSync(new[] { meshJob }, meshed, directUpload: true));
            meshJob.ReleaseGpuMesh();

            var arena = NewArena();
            Assert.IsTrue(arena.TryAllocate(256 * 7, 768 * 5, out _), "placeholder");
            mesher.SetArena(arena);
            var job = Job(world, 1, 0f, 0f, p);
            Assert.IsTrue(mesher.MeshBatchSync(new[] { job }, meshed, directUpload: true));
            Assert.IsTrue(meshed[0], "copied into the arena");
            Assert.IsNull(job.gpuMeshOwner, "no slot reference in pulled mode");
            Assert.IsTrue(job.HoldsArenaRange);
            Assert.AreEqual(256u * 7, job.arenaRange.vertexStart);
            Assert.AreEqual(768u * 5, job.arenaRange.indexStart);
            Assert.AreEqual((uint)meshJob.vertexCount, job.arenaRange.vertexCount);
            Assert.AreEqual((uint)meshJob.indexCount, job.arenaRange.indexCount);
            var ai = ArenaIndices(arena, job.arenaRange);
            foreach (int i in ai)
                Assert.IsTrue(i >= (int)job.arenaRange.vertexStart && i < (int)(job.arenaRange.vertexStart + job.arenaRange.vertexCount),
                              $"index {i} outside its range: absolute arena indices");
            job.ReleaseArenaRange();
        }

        // A CPU build of the same key, uploaded: the arena holds packedVerts
        // byte for byte, and idx - vertexStart == packedIndices.
        [Test]
        public void CpuUpload_EqualsPackedData()
        {
            var world = World();
            var mesher = NewMesher(world, out var p);
            Assert.IsTrue(mesher.CanUploadToArena);
            var job = Job(world, 1, 0f, 0f, p);
            ChunkMesher.Build(job);
            Assert.IsNull(job.error, job.error?.ToString());
            Assert.Greater(job.vertexCount, 0, "the chunk has a surface");

            var arena = NewArena();
            Assert.IsTrue(arena.TryAllocate(256 * 3, 768 * 2, out _), "placeholder: the range does not start at 0");
            Assert.IsTrue(mesher.UploadToArena(job, arena, out var r), "upload");
            Assert.AreEqual(256u * 3, r.vertexStart);
            Assert.AreEqual((uint)job.vertexCount, r.vertexCount);
            Assert.AreEqual((uint)job.indexCount, r.indexCount);

            CollectionAssert.AreEqual(Words(job.packedVerts, job.vertexCount), ArenaVertexWords(arena, r), "vertex bytes");
            var ai = ArenaIndices(arena, r);
            for (int i = 0; i < job.indexCount; i++)
                Assert.AreEqual(job.packedIndices[i], ai[i] - (int)r.vertexStart, $"index {i}");

            // A second, smaller upload through the same staging pair lands too.
            var tri = Triangle(2f);
            Assert.IsTrue(mesher.UploadToArena(tri, arena, out var r2));
            CollectionAssert.AreEqual(Words(tri.packedVerts, 3), ArenaVertexWords(arena, r2));
            CollectionAssert.AreEqual(new[] { (int)r2.vertexStart, (int)r2.vertexStart + 1, (int)r2.vertexStart + 2 }, ArenaIndices(arena, r2));
            arena.Free(r);
            arena.Free(r2);
        }

        // With an arena, a direct batch frees its output slot at the counts
        // hop: every slot is free again before any chunk applies. Without one
        // (the control) the slots stay held until the chunks release them.
        [Test]
        public void PulledDirectBatch_FreesSlotAtCounts()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("no async GPU readback");
            var world = World();
            var mesher = NewMesher(world, out var p);
            Assert.IsTrue(mesher.IsAvailable, "GPU mesher unavailable");

            // Control: the mesh path holds every slot.
            var held = new List<ChunkMeshJob>();
            int submitted = 0;
            while (mesher.HasFreeSlot && submitted < 8)
            {
                var j = Job(world, 1, 32f * submitted, 0f, p);
                held.Add(j);
                Assert.IsTrue(mesher.SubmitBatchAsync(new[] { j }, true, _ => { }), "submit (mesh path)");
                submitted++;
            }
            AsyncGPUReadback.WaitAllRequests();
            Assert.IsFalse(mesher.HasFreeSlot, "control: mesh-path slots wait for the applies");
            foreach (var j in held) j.ReleaseGpuMesh();
            Assert.IsTrue(mesher.HasFreeSlot);

            // Pulled.
            var arena = NewArena();
            mesher.SetArena(arena);
            var jobs = new List<ChunkMeshJob>();
            bool[][] verdicts = new bool[submitted][];
            for (int b = 0; b < submitted; b++)
            {
                var j = Job(world, 1, 32f * b, 0f, p);
                jobs.Add(j);
                int bi = b;
                Assert.IsTrue(mesher.SubmitBatchAsync(new[] { j }, true, m => verdicts[bi] = m), $"submit {b} (pulled)");
            }
            AsyncGPUReadback.WaitAllRequests();
            Assert.IsTrue(mesher.HasFreeSlot, "slots free at the counts hop, before any apply");
            for (int b = 0; b < submitted; b++)
            {
                Assert.IsNotNull(verdicts[b], $"batch {b} completed");
                Assert.IsTrue(verdicts[b][0], $"batch {b} meshed");
                Assert.IsNull(jobs[b].gpuMeshOwner, $"batch {b}: no slot reference");
                if (jobs[b].vertexCount > 0) Assert.IsTrue(jobs[b].HoldsArenaRange, $"batch {b}: owns its range");
            }
            foreach (var j in jobs) j.ReleaseArenaRange();
            Assert.AreEqual(0, arena.Allocator.LiveCount);
        }

        // ----------------------------------------------------------- ranges --

        // L1 chunk: ApplyBuild(A) -> 1 live; StageBuild(B) -> 2; CommitStaged
        // -> 1 live, 1 fenced, DrawnRange == B; StageBuild(C) + DropStaged ->
        // C fenced; ReleasePulled -> 0 live; 3 frames later nothing is used.
        [Test]
        public void ChunkRanges_StageCommitDropRelease_FreeEachOnce()
        {
            var world = World();
            var mesher = NewMesher(world, out _);
            var arena = NewArena();
            var alloc = arena.Allocator;
            var c = NewChunk(1, arena, mesher);
            Assert.IsFalse(c.GetComponent<MeshRenderer>().enabled, "pulled: the renderer never draws");

            Assert.IsTrue(c.ApplyBuild(Triangle(0f)), "A (uploaded by the chunk)");
            Assert.AreEqual(1, alloc.LiveCount);
            var a = c.DrawnRange;
            Assert.IsTrue(a.IsValid);

            var jb = Triangle(5f);
            Assert.IsTrue(mesher.UploadToArena(jb, arena, out var b));
            jb.arenaRange = b;
            jb.arenaOwner = arena;           // a direct GPU build brings its own range
            Assert.IsTrue(c.StageBuild(jb));
            Assert.IsFalse(jb.HoldsArenaRange, "the chunk took the job's range");
            Assert.AreEqual(2, alloc.LiveCount);
            Assert.AreEqual(a.vertexStart, c.DrawnRange.vertexStart, "staging does not touch what is drawn");

            int version = c.MeshVersion;
            Assert.IsTrue(c.CommitStaged());
            Assert.AreEqual(1, alloc.LiveCount);
            Assert.AreEqual(1, alloc.FencedCount);
            Assert.AreEqual(b.vertexStart, c.DrawnRange.vertexStart, "DrawnRange == B");
            Assert.AreEqual(b.indexStart, c.DrawnRange.indexStart);
            Assert.AreEqual(version + 1, c.MeshVersion);
            Assert.AreEqual(5.5f, c.DrawnBounds.center.x, 1e-5f, "bounds travel with the range");

            Assert.IsTrue(c.StageBuild(Triangle(9f)), "C");
            Assert.AreEqual(2, alloc.LiveCount);
            c.DropStaged();
            Assert.AreEqual(1, alloc.LiveCount);
            Assert.AreEqual(2, alloc.FencedCount, "C fenced");
            c.DropStaged(); // nothing staged: a no-op, not a double free

            c.ReleasePulled();
            Assert.AreEqual(0, alloc.LiveCount);
            Assert.AreEqual(3, alloc.FencedCount);
            Assert.IsFalse(c.DrawnRange.IsValid);
            c.ReleasePulled(); // again: nothing left to free
            Assert.IsTrue(alloc.CheckInvariants(out string why), why);

            _frame += TerrainArenaAllocator.FenceFrames;
            arena.BeginFrame();
            Assert.AreEqual(0u, alloc.UsedVertices);
            Assert.AreEqual(0u, alloc.UsedIndices);
            Assert.AreEqual(0, alloc.FencedCount);
            Assert.IsTrue(alloc.CheckInvariants(out why), why);
        }

        // MCChunkManager.ClearAllChunks: dropped jobs release their ranges,
        // released chunks theirs, then Arena.Reset() fences whatever escaped
        // (a batch in flight). A late release of an escaped range is ignored.
        [Test]
        public void ClearAll_LeavesNoLiveRange()
        {
            var world = World();
            var mesher = NewMesher(world, out _);
            var arena = NewArena();
            var alloc = arena.Allocator;
            var c = NewChunk(1, arena, mesher);
            Assert.IsTrue(c.ApplyBuild(Triangle(0f)));
            Assert.IsTrue(c.StageBuild(Triangle(1f)));

            ChunkMeshJob Holding(float x)
            {
                var j = Triangle(x);
                Assert.IsTrue(mesher.UploadToArena(j, arena, out var r));
                j.arenaRange = r;
                j.arenaOwner = arena;
                return j;
            }
            var dropped = Holding(2f);   // in _readyToApply / _heldBuilds
            var escaped = Holding(3f);   // in a batch whose callback is still to come
            Assert.AreEqual(4, alloc.LiveCount);

            dropped.ReleaseArenaRange();
            c.DropStaged();
            c.ReleasePulled();
            Assert.AreEqual(1, alloc.LiveCount, "only the escaped one");
            arena.Reset();
            Assert.AreEqual(0, alloc.LiveCount);

            Assert.DoesNotThrow(() => escaped.ReleaseArenaRange(), "a stale-generation free is ignored");
            Assert.DoesNotThrow(() => escaped.ReleaseArenaRange());
            Assert.DoesNotThrow(() => dropped.ReleaseArenaRange());
            Assert.AreEqual(0, alloc.LiveCount);
            _frame += TerrainArenaAllocator.FenceFrames;
            arena.BeginFrame();
            Assert.AreEqual(0u, alloc.UsedVertices);
            Assert.IsTrue(alloc.CheckInvariants(out string why), why);
        }

        // ---------------------------------------------------------- collider --

        // A direct LOD0 build in pulled mode: its collider is read back from
        // the arena range and equals it, indices rebased to the range.
        [Test]
        public void Lod0_ColliderFromArena_EqualsRender()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("no async GPU readback");
            var world = World();
            var mesher = NewMesher(world, out var p);
            Assert.IsTrue(mesher.IsAvailable, "GPU mesher unavailable");
            var arena = NewArena();
            Assert.IsTrue(arena.TryAllocate(256 * 2, 768, out _), "placeholder: indexBase != 0");
            mesher.SetArena(arena);

            var job = Job(world, 0, 0f, 0f, p);
            var meshed = new bool[1];
            Assert.IsTrue(mesher.MeshBatchSync(new[] { job }, meshed, directUpload: true));
            Assert.IsTrue(meshed[0]);
            Assert.IsTrue(job.colliderFromGpu);
            Assert.IsTrue(job.HoldsArenaRange);

            var c = NewChunk(0, arena, mesher);
            Assert.IsTrue(c.ApplyBuild(job));
            var r = c.DrawnRange;
            Assert.IsTrue(r.IsValid);
            Assert.AreNotEqual(0u, r.vertexStart);
            Assert.IsTrue(c.ColliderPending, "drawn before its collider");

            AsyncGPUReadback.WaitAllRequests();
            Assert.IsFalse(c.ColliderReadbackFailed, "readback failed");
            Assert.IsTrue(c.FinishColliderBake());
            Mesh col = c.ColliderMesh;
            Assert.IsNotNull(col, "collider bound when the readback landed");
            Assert.AreEqual(40, col.GetVertexBufferStride(0), "full 40-byte vertex (decision D3)");

            var words = ArenaVertexWords(arena, r);
            var ai = ArenaIndices(arena, r);
            Vector3[] pos = col.vertices, nrm = col.normals;
            int[] tris = col.GetIndices(0);
            Assert.AreEqual((int)r.vertexCount, pos.Length);
            Assert.AreEqual((int)r.indexCount, tris.Length);
            for (int i = 0; i < pos.Length; i++)
            {
                var ep = new Vector3(BitConverter.Int32BitsToSingle((int)words[i * 10 + 0]),
                                     BitConverter.Int32BitsToSingle((int)words[i * 10 + 1]),
                                     BitConverter.Int32BitsToSingle((int)words[i * 10 + 2]));
                var en = new Vector3(BitConverter.Int32BitsToSingle((int)words[i * 10 + 3]),
                                     BitConverter.Int32BitsToSingle((int)words[i * 10 + 4]),
                                     BitConverter.Int32BitsToSingle((int)words[i * 10 + 5]));
                Assert.IsTrue(ep.Equals(pos[i]), $"position {i} not bit-identical");
                Assert.IsTrue(en.Equals(nrm[i]), $"normal {i} not bit-identical");
            }
            for (int i = 0; i < tris.Length; i++)
                Assert.AreEqual(ai[i] - (int)r.vertexStart, tris[i], $"index {i}");
        }

        // The completion hook: a range a collider readback is reading is not
        // freed when the chunk lets go of it, only when the readback lands.
        [Test]
        public void Lod0_RangeUnderReadback_FreedOnlyWhenItLands()
        {
            if (!SystemInfo.supportsAsyncGPUReadback) Assert.Ignore("no async GPU readback");
            var world = World();
            var mesher = NewMesher(world, out var p);
            Assert.IsTrue(mesher.IsAvailable, "GPU mesher unavailable");
            var arena = NewArena();
            var alloc = arena.Allocator;
            mesher.SetArena(arena);

            var a = Job(world, 0, 0f, 0f, p);
            var b = Job(world, 0, 16f, 0f, p);
            var meshed = new bool[2];
            Assert.IsTrue(mesher.MeshBatchSync(new[] { a, b }, meshed, directUpload: true));
            Assert.IsTrue(meshed[0] && meshed[1]);
            var c = NewChunk(0, arena, mesher);

            Assert.IsTrue(c.ApplyBuild(a), "A: its readback is in flight");
            Assert.IsTrue(c.ApplyBuild(b), "B supersedes A while A's readback is in flight");
            Assert.AreEqual(2, alloc.LiveCount, "A stays live until its readback lands");
            Assert.AreEqual(0, alloc.FencedCount);
            c.ReleasePulled();
            Assert.AreEqual(2, alloc.LiveCount, "B is pinned by its own readback too");

            AsyncGPUReadback.WaitAllRequests();
            Assert.AreEqual(0, alloc.LiveCount, "both freed by their readbacks' completion");
            Assert.AreEqual(2, alloc.FencedCount);
            Assert.IsTrue(alloc.CheckInvariants(out string why), why);
        }
    }
}
