using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // MarchingChunk's two-mesh staging (LOD-swap fix round 1): a remask's
    // build is uploaded into the spare mesh and the commit swaps it in. CPU
    // packed data only, so no GPU work is involved. Written offline (the
    // Editor was busy compiling shaders): UNRUN in Unity so far.
    public class MarchingChunkStagingTests
    {
        GameObject _go;

        [TearDown]
        public void TearDown()
        {
            if (_go != null)
            {
                var mf = _go.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null) Object.DestroyImmediate(mf.sharedMesh);
                Object.DestroyImmediate(_go);
            }
        }

        MarchingChunk NewChunk()
        {
            _go = new GameObject("StagingTestChunk", typeof(MeshFilter), typeof(MeshRenderer));
            var c = _go.AddComponent<MarchingChunk>();
            c.generateCollider = false; // an L >= 1 chunk: the only kind that stages
            return c;
        }

        // One triangle at x .. x+1, bounds centred at x + 0.5.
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

        [Test]
        public void StagingLeavesTheDrawnMeshAndTheCommitSwapsItIn()
        {
            var c = NewChunk();
            var mf = _go.GetComponent<MeshFilter>();
            Assert.IsTrue(c.ApplyBuild(Triangle(0f)));
            var drawn = c.RenderMesh;
            int version = c.MeshVersion;
            Assert.AreSame(drawn, mf.sharedMesh);
            Assert.AreEqual(0.5f, drawn.bounds.center.x, 1e-5f);

            Assert.IsTrue(c.StageBuild(Triangle(5f)));
            Assert.IsTrue(c.HasStagedMesh);
            Assert.AreSame(drawn, c.RenderMesh, "staging does not touch what is drawn");
            Assert.AreSame(drawn, mf.sharedMesh);
            Assert.AreEqual(0.5f, drawn.bounds.center.x, 1e-5f);
            Assert.AreEqual(3, drawn.vertexCount);
            Assert.AreEqual(version, c.MeshVersion);

            Assert.IsTrue(c.CommitStaged());
            Assert.IsFalse(c.HasStagedMesh);
            Assert.AreNotSame(drawn, c.RenderMesh);
            Assert.AreSame(c.RenderMesh, mf.sharedMesh, "the renderer draws the swapped-in mesh");
            Assert.AreEqual(5.5f, c.RenderMesh.bounds.center.x, 1e-5f);
            Assert.AreEqual(3, c.RenderMesh.vertexCount);
            Assert.AreEqual(version + 1, c.MeshVersion);
            Assert.AreEqual(0, drawn.vertexCount, "the old geometry is cleared, its buffers freed");
            Assert.IsFalse(c.CommitStaged(), "nothing staged any more");
        }

        [Test]
        public void AFailedStageOrApplyLeavesTheDrawnMeshAlone()
        {
            var c = NewChunk();
            Assert.IsTrue(c.ApplyBuild(Triangle(0f)));
            var drawn = c.RenderMesh;
            int version = c.MeshVersion;

            var nan = Triangle(0f);
            nan.bounds = new Bounds(new Vector3(float.NaN, 0f, 0f), Vector3.one);
            Assert.IsFalse(c.StageBuild(nan), "non-finite bounds are rejected");
            Assert.IsFalse(c.HasStagedMesh);

            var empty = Triangle(0f);
            empty.packedVerts = null; // counts set, nothing behind them
            Assert.IsFalse(c.StageBuild(empty));
            Assert.IsFalse(c.HasStagedMesh);
            Assert.IsFalse(c.ApplyBuild(empty), "a failed direct apply goes through the spare mesh too");

            Assert.AreSame(drawn, c.RenderMesh);
            Assert.AreEqual(3, drawn.vertexCount);
            Assert.AreEqual(0.5f, drawn.bounds.center.x, 1e-5f);
            Assert.AreEqual(version, c.MeshVersion);
        }

        [Test]
        public void DropStagedForgetsTheStagedBuild()
        {
            var c = NewChunk();
            Assert.IsTrue(c.ApplyBuild(Triangle(0f)));
            var drawn = c.RenderMesh;
            Assert.IsTrue(c.StageBuild(Triangle(5f)));
            c.DropStaged();
            Assert.IsFalse(c.HasStagedMesh);
            Assert.IsFalse(c.CommitStaged());
            Assert.AreSame(drawn, c.RenderMesh);
            Assert.AreEqual(0.5f, drawn.bounds.center.x, 1e-5f);
        }
    }
}
