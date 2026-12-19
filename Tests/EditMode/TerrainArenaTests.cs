using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // GPU tests: need a compute-capable device. UNRUN until Task 7's batch.
    [Category("GPU")]
    public class TerrainArenaTests
    {
        static ComputeShader LoadCompute()
        {
            foreach (string g in AssetDatabase.FindAssets("TerrainArena t:ComputeShader"))
            {
                var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(AssetDatabase.GUIDToAssetPath(g));
                if (cs != null) return cs;
            }
            return null;
        }

        [Test]
        public void Grow_CopiesContents()
        {
            using var arena = new TerrainArena(LoadCompute());
            Assert.IsTrue(arena.IsValid);
            Assert.IsTrue(arena.TryAllocate(1000, 3000, out var r));
            int words = (int)r.vertexCount * (TerrainArena.VertexStride / 4);
            int offset = (int)r.vertexStart * (TerrainArena.VertexStride / 4);
            var pattern = new uint[words];
            for (int i = 0; i < words; i++) pattern[i] = 0x9E3779B9u * (uint)(i + 1);
            arena.Vertices.SetData(pattern, 0, offset, words);

            uint oldCap = arena.Allocator.VertexCapacity;
            // A request larger than what is left forces TryAllocate to grow.
            Assert.IsTrue(arena.TryAllocate(oldCap, oldCap * 3, out _));
            Assert.Greater(arena.Allocator.VertexCapacity, oldCap);

            var back = new uint[words];
            arena.Vertices.GetData(back, 0, offset, words);
            CollectionAssert.AreEqual(pattern, back);
        }

        [Test]
        public void Grow_RetiredBuffersOutliveReadbacks()
        {
            int frame = 100;
            using var arena = new TerrainArena(LoadCompute());
            Assert.IsTrue(arena.IsValid);
            arena.FrameSource = () => frame;
            var oldVertices = arena.Vertices;
            int token = arena.ReadbackIssued();
            uint cap = arena.Allocator.VertexCapacity;
            // One block past the vertex space forces a grow. (cap, cap * 3)
            // fits: the index space holds 3.75 indices per vertex.
            Assert.IsTrue(arena.TryAllocate(cap + TerrainArenaAllocator.VertexGranularity, 3, out _));
            Assert.AreEqual(1, arena.Epoch);
            Assert.AreNotSame(oldVertices, arena.Vertices);
            Assert.AreEqual(1, arena.RetiredCount);
            for (int i = 0; i < 5; i++) { frame++; arena.BeginFrame(); }
            Assert.AreEqual(1, arena.RetiredCount);
            Assert.IsTrue(oldVertices.IsValid());
            arena.ReadbackDone(token);
            frame++; arena.BeginFrame();
            Assert.AreEqual(0, arena.RetiredCount);
            Assert.IsFalse(oldVertices.IsValid());
        }

        [Test]
        public void Readbacks_OnCurrentEpoch_DoNotBlockOlderRetiredDisposal()
        {
            int frame = 100;
            using var arena = new TerrainArena(LoadCompute());
            arena.FrameSource = () => frame;
            var oldVertices = arena.Vertices;
            uint cap = arena.Allocator.VertexCapacity;
            Assert.IsTrue(arena.TryAllocate(cap + TerrainArenaAllocator.VertexGranularity, 3, out _));   // grows (see above)
            int t = arena.ReadbackIssued();                 // epoch 1, still outstanding
            Assert.AreEqual(1, t);
            for (int i = 0; i < 5; i++) { frame++; arena.BeginFrame(); }
            Assert.AreEqual(0, arena.RetiredCount);
            Assert.IsFalse(oldVertices.IsValid());
            arena.ReadbackDone(t);
        }

        [Test]
        public void ResetThenRebuild_DoesNotGrow()
        {
            int frame = 100;
            using var arena = new TerrainArena(LoadCompute());
            arena.FrameSource = () => frame;
            uint verts = arena.Allocator.VertexCapacity;            // whole vertex space
            Assert.IsTrue(arena.TryAllocate(verts, verts * 3, out _));
            arena.Reset();
            Assert.IsFalse(arena.TryAllocate(verts, verts * 3, out _));   // fenced: fail, no growth
            Assert.AreEqual(0, arena.Epoch);
            for (int i = 0; i < 3; i++) { frame++; arena.BeginFrame(); }
            Assert.IsTrue(arena.TryAllocate(verts, verts * 3, out _));
            Assert.AreEqual(0, arena.Epoch);
        }

        [Test]
        public void ImpossibleRequest_FailsFastWithoutGrowing()
        {
            using var arena = new TerrainArena(LoadCompute());
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex("can never fit"));
            Assert.IsFalse(arena.TryAllocate(uint.MaxValue / 2, uint.MaxValue / 2, out _));
            Assert.AreEqual(0, arena.Epoch);
        }
    }
}
