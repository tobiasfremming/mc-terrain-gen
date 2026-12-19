using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace TerrainGen.Tests
{
    public class TerrainArenaAllocatorTests
    {
        const uint V = TerrainArenaAllocator.VertexGranularity, I = TerrainArenaAllocator.IndexGranularity;

        [Test]
        public void Alloc_RoundsToGranularity()
        {
            var a = new TerrainArenaAllocator(V * 8, I * 8);
            Assert.IsTrue(a.TryAllocate(1, 1, out var r));
            Assert.AreEqual(V, a.UsedVertices);
            Assert.AreEqual(I, a.UsedIndices);
            Assert.AreEqual(1u, r.vertexCount);
            Assert.IsTrue(r.IsValid);
        }

        [Test]
        public void BestFit_PicksSmallestHole()
        {
            // layout (in blocks of 256 verts): [A 2048][X][B 512][Y][rest]; free A and B -> holes 2048 and 512
            var a = new TerrainArenaAllocator(V * 100, I * 100);
            Assert.IsTrue(a.TryAllocate(2048, 3 * 2048, out var ra));
            Assert.IsTrue(a.TryAllocate(256, 768, out _));
            Assert.IsTrue(a.TryAllocate(512, 3 * 512, out var rb));
            Assert.IsTrue(a.TryAllocate(256, 768, out _));
            a.Free(ra, 0); a.Free(rb, 0);
            a.Reclaim(TerrainArenaAllocator.FenceFrames);
            Assert.IsTrue(a.TryAllocate(300, 900, out var r));
            Assert.AreEqual(rb.vertexStart, r.vertexStart);
        }

        [Test]
        public void Alloc_FailsWithoutMutating_WhenEitherSpaceIsFull()
        {
            var a = new TerrainArenaAllocator(V * 4, I * 1);
            Assert.IsFalse(a.TryAllocate(256, I * 2, out var r));   // verts fit, indices do not
            Assert.AreEqual(0u, a.UsedVertices);
            Assert.AreEqual(0u, a.UsedIndices);
            Assert.AreEqual(0, a.LiveCount);
            Assert.IsFalse(r.IsValid);
            Assert.IsTrue(a.CheckInvariants(out string why), why);
        }

        [Test]
        public void Free_IsFencedThreeFrames()
        {
            var a = new TerrainArenaAllocator(V, I);   // exactly one block: reuse must be the same start
            Assert.IsTrue(a.TryAllocate(1, 1, out var r));
            a.Free(r, 10);
            a.Reclaim(12);
            Assert.IsFalse(a.TryAllocate(1, 1, out _));
            a.Reclaim(13);
            Assert.IsTrue(a.TryAllocate(1, 1, out var r2));
            Assert.AreEqual(r.vertexStart, r2.vertexStart);
            Assert.AreEqual(r.indexStart, r2.indexStart);
        }

        [Test]
        public void Free_CoalescesNeighbours()
        {
            var a = new TerrainArenaAllocator(V * 3, I * 3);
            Assert.IsTrue(a.TryAllocate(256, 768, out var A));
            Assert.IsTrue(a.TryAllocate(256, 768, out var B));
            Assert.IsTrue(a.TryAllocate(256, 768, out var C));
            a.Free(A, 0); a.Free(C, 0); a.Reclaim(10);
            a.Free(B, 10); a.Reclaim(20);
            Assert.IsTrue(a.CheckInvariants(out string why), why);
            // one free block == capacity: a full-size allocation succeeds
            Assert.IsTrue(a.TryAllocate(V * 3, I * 3, out var all));
            Assert.AreEqual(0u, all.vertexStart);
        }

        [Test]
        public void DoubleFree_Throws()
        {
            var a = new TerrainArenaAllocator(V * 4, I * 4);
            Assert.IsTrue(a.TryAllocate(10, 30, out var r));
            a.Free(r, 0);
            Assert.Throws<InvalidOperationException>(() => a.Free(r, 0));
        }

        [Test]
        public void StaleGenerationFree_IsIgnored()
        {
            var a = new TerrainArenaAllocator(V * 4, I * 4);
            Assert.IsTrue(a.TryAllocate(10, 30, out var r));
            a.Reset(5);
            int fenced = a.FencedCount;
            Assert.DoesNotThrow(() => a.Free(r, 6));
            Assert.AreEqual(fenced, a.FencedCount);
            Assert.AreEqual(0, a.LiveCount);
            Assert.IsTrue(a.CheckInvariants(out string why), why);
            a.Reclaim(8);
            Assert.IsTrue(a.TryAllocate(V * 4, I * 4, out _));   // whole arena back after the fence
        }

        [Test]
        public void FitsAfterReclaim_SeesFencedBlocks()
        {
            var a = new TerrainArenaAllocator(V * 4, I * 4);
            Assert.IsTrue(a.TryAllocate(V * 4, I * 4, out var r));
            a.Free(r, 0);
            Assert.IsFalse(a.TryAllocate(V * 4, I * 4, out _));
            Assert.IsTrue(a.FitsAfterReclaim(V * 4, I * 4));
            Assert.IsFalse(a.FitsAfterReclaim(V * 4 + 1, I * 4));
        }

        [Test]
        public void Grow_ExtendsCapacityKeepsRanges()
        {
            var a = new TerrainArenaAllocator(V * 2, I * 2);
            Assert.IsTrue(a.TryAllocate(256, 768, out var r1));
            Assert.IsTrue(a.TryAllocate(256, 768, out var r2));
            Assert.IsFalse(a.TryAllocate(1, 1, out _));
            a.Grow(V * 4, I * 4);
            Assert.AreEqual(V * 4, a.VertexCapacity);
            Assert.AreEqual(I * 4, a.IndexCapacity);
            Assert.IsTrue(a.CheckInvariants(out string why), why);
            Assert.IsTrue(a.TryAllocate(V * 2, I * 2, out var r3));
            Assert.AreEqual(V * 2, r3.vertexStart);
            Assert.AreEqual(0u, r1.vertexStart);
            Assert.AreEqual(V, r2.vertexStart);
        }

        [Test]
        public void Churn_Seeded_NoFailuresAt350Live()
        {
            const int ops = 20000, liveTarget = 350, freeAbove = 315;
            var rng = new System.Random(20261219);
            var a = new TerrainArenaAllocator(3355392, 12582912);
            var live = new List<ArenaRange>();
            int failures = 0;
            for (int op = 0; op < ops; op++)
            {
                if (live.Count < liveTarget || rng.NextDouble() < 0.5)
                {
                    uint verts = SampleVerts(rng);
                    if (a.TryAllocate(verts, verts * 3, out var r)) live.Add(r); else failures++;
                }
                if (live.Count > freeAbove)
                {
                    int k = rng.Next(live.Count);
                    a.Free(live[k], op);
                    live[k] = live[live.Count - 1]; live.RemoveAt(live.Count - 1);
                }
                a.Reclaim(op);
                if (op % 1000 == 0) Assert.IsTrue(a.CheckInvariants(out string why), "op " + op + ": " + why);
            }
            Assert.IsTrue(a.CheckInvariants(out string why2), why2);
            Assert.AreEqual(0, failures);
        }

        // lognormal(mu = ln 5000, sigma = 0.8) clipped to [1, 32768]
        static uint SampleVerts(System.Random rng)
        {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            double z = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
            double v = Math.Exp(Math.Log(5000.0) + 0.8 * z);
            return (uint)Math.Max(1, Math.Min(32768, (int)v));
        }
    }
}
