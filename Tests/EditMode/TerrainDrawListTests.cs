using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // Vertex pulling, Task 4: TerrainDrawList. The pure tests need no GPU (the
    // cull tests make a Camera only for its frustum); the two GPU tests make a
    // TerrainArena and check that MarchingChunk keeps its record in step with
    // what it draws. Written offline: UNRUN in Unity so far.
    public class TerrainDrawListTests
    {
        readonly List<GameObject> _gos = new();
        TerrainArena _arena;
        int _frame;

        [TearDown]
        public void TearDown()
        {
            foreach (var go in _gos)
                if (go != null) Object.DestroyImmediate(go);
            _gos.Clear();
            _arena?.Dispose(); // after the chunks: they free into it on destroy
            _arena = null;
        }

        Camera NewCamera()
        {
            var go = new GameObject("DrawListTestCamera");
            _gos.Add(go);
            var cam = go.AddComponent<Camera>();
            cam.enabled = false;
            go.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity); // looking +Z
            cam.fieldOfView = 60f;
            cam.aspect = 1f;
            cam.nearClipPlane = 0.3f;
            cam.farClipPlane = 1000f;
            return cam;
        }

        static TerrainDrawList.Record Rec(Vector3 center, float size, uint first = 0, uint count = 3, uint mask = 0) => new()
        {
            firstIndex = first,
            indexCount = count,
            origin = center,
            level = 0,
            worldBounds = new Bounds(center, Vector3.one * size),
            shippedMask = mask,
        };

        // ------------------------------------------------------------ cull --

        [Test]
        public void Cull_KeepsFrustumRecords_DropsOthers()
        {
            var cam = NewCamera();
            var planes = GeometryUtility.CalculateFrustumPlanes(cam);
            var recs = new List<TerrainDrawList.Record>
            {
                Rec(new Vector3(0, 0, 100), 16),      // ahead
                Rec(new Vector3(0, 0, -100), 16),     // behind
                Rec(new Vector3(2000, 0, 100), 16),   // far off to the side
            };
            var visible = new List<int>();
            int n = TerrainDrawList.Cull(recs, planes, null, 0, visible);
            Assert.AreEqual(1, n);
            CollectionAssert.AreEqual(new[] { 0 }, visible);
        }

        // Sun shining +X (towardLight -X), shadow distance 50: a box well
        // outside the frustum but on the sun's side of it casts into the view
        // and is kept; its mirror on the far side is dropped.
        [Test]
        public void Cull_KeepsOffscreenShadowCaster()
        {
            var cam = NewCamera();
            var frustum = GeometryUtility.CalculateFrustumPlanes(cam);
            var sweep = new Plane[FloraShadowVolume.MaxPlanes];
            Vector3 towardLight = -Vector3.right;
            int sc = FloraShadowVolume.Build(cam, 50f, towardLight, sweep);
            Assert.Greater(sc, 0, "sweep built");

            var recs = new List<TerrainDrawList.Record>
            {
                Rec(new Vector3(-150, 0, 30), 16),   // toward the light: casts into the view
                Rec(new Vector3(150, 0, 30), 16),    // away from the light
            };
            var visible = new List<int>();
            Assert.AreEqual(0, TerrainDrawList.Cull(recs, frustum, sweep, 0, visible), "neither is in the frustum");
            Assert.AreEqual(1, TerrainDrawList.Cull(recs, frustum, sweep, sc, visible));
            CollectionAssert.AreEqual(new[] { 0 }, visible);
        }

        // ------------------------------------------------------- commands --

        [Test]
        public void BuildCommands_ArgsAndOriginsMatchRecords()
        {
            var recs = new List<TerrainDrawList.Record>
            {
                Rec(new Vector3(1, 2, 3), 4, first: 768, count: 30),
                Rec(new Vector3(-5, 6, 7), 4, first: 0, count: 300),
                Rec(new Vector3(9, -8, 7), 4, first: 1536, count: 3),
            };
            var rec1 = recs[1];
            rec1.level = 3;
            recs[1] = rec1;
            var visible = new List<int> { 0, 1, 2 };
            var buckets = new List<TerrainDrawList.Bucket>();
            var args = new GraphicsBuffer.IndirectDrawIndexedArgs[3];
            var origins = new Vector4[3];
            TerrainDrawList.BuildCommands(recs, visible, buckets, args, origins);

            Assert.AreEqual(1, buckets.Count);
            for (int c = 0; c < 3; c++)
            {
                var r = recs[c];
                Assert.AreEqual(r.indexCount, args[c].indexCountPerInstance, $"args[{c}].indexCount");
                Assert.AreEqual(1u, args[c].instanceCount);
                Assert.AreEqual(r.firstIndex, args[c].startIndex);
                Assert.AreEqual(0L, (long)args[c].baseVertexIndex);
                Assert.AreEqual(0u, args[c].startInstance);
                Assert.AreEqual(r.origin, (Vector3)origins[c], $"origins[{c}]");
                Assert.AreEqual((float)r.level, origins[c].w);
            }
            var b = buckets[0].worldBounds;
            Assert.AreEqual(new Vector3(-7f, -10f, 1f), b.min, "bucket bounds = union (min)");
            Assert.AreEqual(new Vector3(11f, 8f, 9f), b.max, "bucket bounds = union (max)");
        }

        [Test]
        public void BuildCommands_OneBucketPerShippedMask()
        {
            var buckets = new List<TerrainDrawList.Bucket>();
            var args = new GraphicsBuffer.IndirectDrawIndexedArgs[3];
            var origins = new Vector4[3];
            var visible = new List<int> { 0, 1, 2 };

            var same = new List<TerrainDrawList.Record> { Rec(Vector3.zero, 1, mask: 0), Rec(Vector3.one, 1, mask: 0), Rec(Vector3.up, 1, mask: 0) };
            TerrainDrawList.BuildCommands(same, visible, buckets, args, origins);
            Assert.AreEqual(1, buckets.Count);
            Assert.AreEqual(0, buckets[0].startCommand);
            Assert.AreEqual(3, buckets[0].commandCount);

            // {2, 1, 2}: mask 1 first ([0,1)), then mask 2 ([1,3)), record order kept inside it.
            var mixed = new List<TerrainDrawList.Record>
            {
                Rec(new Vector3(10, 0, 0), 1, first: 100, mask: 2),
                Rec(new Vector3(20, 0, 0), 1, first: 200, mask: 1),
                Rec(new Vector3(30, 0, 0), 1, first: 300, mask: 2),
            };
            TerrainDrawList.BuildCommands(mixed, visible, buckets, args, origins);
            Assert.AreEqual(2, buckets.Count);
            Assert.AreEqual(1u, buckets[0].shippedMask);
            Assert.AreEqual(0, buckets[0].startCommand);
            Assert.AreEqual(1, buckets[0].commandCount);
            Assert.AreEqual(2u, buckets[1].shippedMask);
            Assert.AreEqual(1, buckets[1].startCommand);
            Assert.AreEqual(2, buckets[1].commandCount);
            Assert.AreEqual(new uint[] { 200, 100, 300 }, new[] { args[0].startIndex, args[1].startIndex, args[2].startIndex });
            Assert.AreEqual(new[] { 20f, 10f, 30f }, new[] { origins[0].x, origins[1].x, origins[2].x }, "each command keeps its record's origin");
        }

        [Test]
        public void DrawList_BucketsByMask_ContiguousArgs()
        {
            const uint U = 0x3Fu;
            uint[] masks = { 1, 2, 1, U, 2 };
            var recs = new List<TerrainDrawList.Record>();
            for (int i = 0; i < masks.Length; i++) recs.Add(Rec(new Vector3(i, 0, 0), 1, first: (uint)(i * 100), mask: masks[i]));
            var buckets = new List<TerrainDrawList.Bucket>();
            var args = new GraphicsBuffer.IndirectDrawIndexedArgs[5];
            var origins = new Vector4[5];
            TerrainDrawList.BuildCommands(recs, new List<int> { 0, 1, 2, 3, 4 }, buckets, args, origins);

            Assert.AreEqual(3, buckets.Count);
            int[] start = { 0, 2, 4 }, count = { 2, 2, 1 };
            uint[] key = { 1, 2, U };
            for (int k = 0; k < 3; k++)
            {
                Assert.AreEqual(key[k], buckets[k].shippedMask);
                Assert.AreEqual(start[k], buckets[k].startCommand);
                Assert.AreEqual(count[k], buckets[k].commandCount);
            }
            int[] order = { 0, 2, 1, 4, 3 };
            for (int c = 0; c < 5; c++)
            {
                Assert.AreEqual((uint)(order[c] * 100), args[c].startIndex, $"command {c}");
                Assert.AreEqual((float)order[c], origins[c].x, $"origin of command {c}");
            }
        }

        [Test]
        public void CommandBase_PerMode()
        {
            var b = new TerrainDrawList.Bucket { startCommand = 4, commandCount = 3 };
            for (int i = 0; i < 3; i++)
            {
                Assert.AreEqual(0, TerrainDrawList.CommandBase(b, i, TerrainDrawList.CommandIdMode.Absolute));
                Assert.AreEqual(4, TerrainDrawList.CommandBase(b, i, TerrainDrawList.CommandIdMode.Relative));
                Assert.AreEqual(4 + i, TerrainDrawList.CommandBase(b, i, TerrainDrawList.CommandIdMode.PerDraw));
            }
        }

        [Test]
        public void ShouldDraw_RespectsLayerAndCameraType()
        {
            const int layer = 9;
            var cam = NewCamera();
            cam.cullingMask = ~0;
            cam.cameraType = CameraType.Game;
            Assert.IsTrue(TerrainDrawList.ShouldDraw(cam, layer), "game camera");
            cam.cameraType = CameraType.SceneView;
            Assert.IsTrue(TerrainDrawList.ShouldDraw(cam, layer), "scene view");
            cam.cameraType = CameraType.Reflection;
            Assert.IsTrue(TerrainDrawList.ShouldDraw(cam, layer), "reflection");
            cam.cameraType = CameraType.Preview;
            Assert.IsFalse(TerrainDrawList.ShouldDraw(cam, layer), "preview");
            cam.cameraType = CameraType.Game;
            cam.cullingMask = ~(1 << layer);
            Assert.IsFalse(TerrainDrawList.ShouldDraw(cam, layer), "mask without the terrain layer");
            Assert.IsFalse(TerrainDrawList.ShouldDraw(null, layer));
        }

        // Swap-remove keeps every other handle pointing at its own record.
        [Test]
        public void Handles_SurviveRemoveAndReuse()
        {
            var list = new TerrainDrawList();
            int a = list.Add(Rec(Vector3.zero, 1, first: 1));
            int b = list.Add(Rec(Vector3.zero, 1, first: 2));
            int c = list.Add(Rec(Vector3.zero, 1, first: 3));
            list.Remove(a);
            Assert.AreEqual(2, list.Count);
            Assert.IsFalse(list.TryGet(a, out _));
            Assert.IsTrue(list.TryGet(b, out var rb)); Assert.AreEqual(2u, rb.firstIndex);
            Assert.IsTrue(list.TryGet(c, out var rc)); Assert.AreEqual(3u, rc.firstIndex);
            list.Remove(a); // again: ignored
            Assert.AreEqual(2, list.Count);
            int d = list.Add(Rec(Vector3.zero, 1, first: 4));
            list.Set(c, Rec(Vector3.zero, 1, first: 33));
            list.SetShippedMask(b, 7u);
            Assert.IsTrue(list.TryGet(b, out rb)); Assert.AreEqual(2u, rb.firstIndex); Assert.AreEqual(7u, rb.shippedMask);
            Assert.IsTrue(list.TryGet(c, out rc)); Assert.AreEqual(33u, rc.firstIndex);
            Assert.IsTrue(list.TryGet(d, out var rd)); Assert.AreEqual(4u, rd.firstIndex);
            Assert.AreEqual(3, list.Count);
        }

        // ---------------------------------------------------- chunk records --

        TerrainArena NewArena()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(MCChunkManager.ArenaComputePath);
            Assert.IsNotNull(cs, MCChunkManager.ArenaComputePath);
            _frame = 100;
            _arena = new TerrainArena(cs) { FrameSource = () => _frame };
            Assert.IsTrue(_arena.IsValid, "arena");
            return _arena;
        }

        MarchingChunk NewChunk(int level, TerrainArena arena, TerrainDrawList list)
        {
            var go = new GameObject("DrawListTestChunk", typeof(MeshFilter), typeof(MeshRenderer));
            _gos.Add(go);
            go.transform.position = new Vector3(32f, 0f, -64f);
            var c = go.AddComponent<MarchingChunk>();
            c.generateCollider = level == 0;
            c.lodLevel = level;
            c.Arena = arena;
            c.DrawList = list;
            c.SetDrawEnabledForTest(true); // edit mode calls no OnEnable
            return c;
        }

        // One triangle's worth, already in its own arena range, as a direct
        // GPU build brings it (the chunk takes the range; nothing is uploaded).
        static ChunkMeshJob Job(TerrainArena arena, float x)
        {
            Assert.IsTrue(arena.TryAllocate(3, 3, out var r));
            return new ChunkMeshJob
            {
                vertexCount = 3,
                indexCount = 3,
                bounds = new Bounds(new Vector3(x + 0.5f, 0f, 0.5f), new Vector3(1f, 0f, 1f)),
                arenaRange = r,
                arenaOwner = arena,
            };
        }

        [Test, Category("GPU")]
        public void Commit_SwapsRecordInTheSameCall()
        {
            var arena = NewArena();
            var list = new TerrainDrawList();
            var c = NewChunk(1, arena, list);
            c.SetVisible(true);

            Assert.IsTrue(c.ApplyBuild(Job(arena, 0f)), "A");
            var a = c.DrawnRange;
            Assert.GreaterOrEqual(c.DrawHandle, 0, "visible with a drawn range: one record");
            Assert.AreEqual(1, list.Count);
            Assert.IsTrue(list.TryGet(c.DrawHandle, out var rec));
            Assert.AreEqual(a.indexStart, rec.firstIndex);

            var jb = Job(arena, 5f);
            var b = jb.arenaRange;
            Assert.IsTrue(c.StageBuild(jb), "B staged");
            Assert.IsTrue(list.TryGet(c.DrawHandle, out rec));
            Assert.AreEqual(a.indexStart, rec.firstIndex, "staging leaves the record at A");

            int fencedBefore = arena.Allocator.FencedCount;
            Assert.IsTrue(c.CommitStaged());
            Assert.AreEqual(1, list.Count);
            Assert.IsTrue(list.TryGet(c.DrawHandle, out rec));
            Assert.AreEqual(b.indexStart, rec.firstIndex, "the commit moved the record to B in the same call");
            Assert.AreEqual(b.indexCount, rec.indexCount);
            Assert.AreEqual(c.transform.position, rec.origin);
            Assert.AreEqual(1, rec.level);
            Assert.AreEqual(c.transform.position + new Vector3(5.5f, 0f, 0.5f), rec.worldBounds.center);
            Assert.AreEqual(fencedBefore + 1, arena.Allocator.FencedCount, "A fenced");
        }

        [Test, Category("GPU")]
        public void Hidden_HasNoRecord_SetVisibleAddsAndRemoves()
        {
            var arena = NewArena();
            var list = new TerrainDrawList();
            var c = NewChunk(1, arena, list);
            c.SetVisible(false);

            Assert.IsTrue(c.ApplyBuild(Job(arena, 0f)));
            Assert.IsTrue(c.DrawnRange.IsValid);
            Assert.AreEqual(-1, c.DrawHandle, "hidden: no record");
            Assert.AreEqual(0, list.Count);

            c.SetVisible(true);
            Assert.GreaterOrEqual(c.DrawHandle, 0);
            Assert.AreEqual(1, list.Count);
            c.SetVisible(false);
            Assert.AreEqual(-1, c.DrawHandle);
            Assert.AreEqual(0, list.Count);

            c.SetVisible(true);
            c.SetDrawEnabledForTest(false); // what OnDisable does
            Assert.AreEqual(0, list.Count, "a disabled chunk draws nothing");
            c.SetDrawEnabledForTest(true);
            Assert.AreEqual(1, list.Count, "re-enabled: back");

            c.ReleasePulled();
            Assert.AreEqual(-1, c.DrawHandle, "released: no drawn range, no record");
            Assert.AreEqual(0, list.Count);

            Assert.IsTrue(c.ApplyBuild(Job(arena, 0f)));
            Assert.AreEqual(1, list.Count);
            c.DrawList = null;
            Assert.AreEqual(0, list.Count, "leaving the list removes the record");
        }
    }
}
