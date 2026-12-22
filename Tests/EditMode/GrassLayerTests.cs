using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // Grass ground pass Task 2: the thatch layer is a second GrassSystem with its own settings asset. Two systems must
    // share no buffers and no settings version, the thatch must fade out before the main grass thins (Review Focus 2),
    // and its blades must not sit on the main layer's roots. Written offline: UNRUN in Unity so far.
    public class GrassLayerTests
    {
        const string kScatter = "Assets/TerrainGen/Shaders/Compute/GrassScatter.compute";
        const string kMain = "Assets/TerrainGen/Config/GrassSettings.asset";
        const string kThatch = "Assets/TerrainGen/Config/GrassThatchSettings.asset";

        readonly List<System.IDisposable> _dispose = new();
        readonly List<Object> _objects = new();

        [TearDown]
        public void TearDown()
        {
            AsyncGPUReadback.WaitAllRequests();
            for (int i = _dispose.Count - 1; i >= 0; i--) _dispose[i].Dispose();
            _dispose.Clear();
            foreach (var o in _objects) if (o != null) Object.DestroyImmediate(o);
            _objects.Clear();
        }

        static T Load<T>(string path) where T : Object
        {
            var a = AssetDatabase.LoadAssetAtPath<T>(path);
            Assert.IsNotNull(a, path);
            return a;
        }

        GrassSettings NewSettings()
        {
            var s = ScriptableObject.CreateInstance<GrassSettings>();
            s.compute = Load<ComputeShader>(kScatter);
            s.maxSlots = 2;
            _objects.Add(s);
            return s;
        }

        static void Validate(GrassSettings s) =>
            typeof(GrassSettings).GetMethod("OnValidate", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(s, null);

        [Test, Category("GPU")]
        public void TwoSystems_ShareNoBuffersOrVersion()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var main = NewSettings();
            var thatch = NewSettings();
            thatch.bladeHeight = 0.12f;
            thatch.layerSeed = 1;
            var a = new GrassSystem(main);
            _dispose.Add(a);
            var b = new GrassSystem(thatch);
            _dispose.Add(b);
            Assert.AreNotSame(a.BladesForTest, b.BladesForTest, "blade pools");
            Assert.AreNotSame(a.ArgsForTest, b.ArgsForTest, "indirect args");
            Assert.AreNotSame(a.VisibleBladesForTest, b.VisibleBladesForTest, "visible lists");
            Assert.AreNotSame(a.VisibleCounts, b.VisibleCounts, "stats");

            int va = main.version, vb = thatch.version;
            Validate(thatch);
            Assert.AreEqual(va, main.version, "editing the thatch leaves the main version");
            Assert.AreNotEqual(vb, thatch.version, "and bumps its own");
        }

        // Review Focus 2 and the asset wiring: the thatch is gone before the main grass starts thinning, near-only,
        // no shadows, its own seed, and the main layer points at it.
        [Test]
        public void ThatchAsset_FadesBeforeMainThins()
        {
            var main = Load<GrassSettings>(kMain);
            var thatch = Load<GrassSettings>(kThatch);
            Assert.AreSame(thatch, main.underLayer, "GrassSettings.underLayer is the thatch");
            Assert.Less(thatch.fadeEnd, main.thinStart, "thatch fade ends before the main thinning starts");
            Assert.Less(thatch.thinStart, thatch.fadeEnd);
            Assert.IsFalse(thatch.castShadows, "thatch casts no shadows");
            Assert.AreNotEqual(main.layerSeed, thatch.layerSeed, "own seed / clumps");
            Assert.AreEqual(0f, main.baldDensityBoost, "the main layer has no bald boost");
            Assert.That(thatch.bladeHeight, Is.InRange(0.08f, 0.18f), "short");
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Vert { public Vector3 pos; public Vector3 normal; public Vector4 color; }

        // A flat tile with MarchingChunk's 40-byte layout and Raw buffers (as GrassLab builds them).
        Mesh FlatTile(int n, float size)
        {
            var verts = new Vert[(n + 1) * (n + 1)];
            for (int z = 0; z <= n; z++)
                for (int x = 0; x <= n; x++)
                    verts[z * (n + 1) + x] = new Vert { pos = new Vector3(x * size / n, 0f, z * size / n), normal = Vector3.up, color = new Vector4(0f, 0f, 0f, 1f) };
            var idx = new List<uint>();
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    uint a = (uint)(z * (n + 1) + x), b = a + 1, c = a + (uint)(n + 1), d = c + 1;
                    idx.AddRange(new[] { a, c, b, b, c, d });
                }
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            mesh.indexBufferTarget |= GraphicsBuffer.Target.Raw;
            mesh.SetVertexBufferParams(verts.Length,
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.Float32, 4));
            mesh.SetVertexBufferData(verts, 0, 0, verts.Length);
            mesh.SetIndexBufferParams(idx.Count, IndexFormat.UInt32);
            mesh.SetIndexBufferData(idx, 0, 0, idx.Count);
            mesh.subMeshCount = 1;
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, idx.Count));
            _objects.Add(mesh);
            return mesh;
        }

        static HashSet<(uint, uint, uint)> Roots(GrassSystem sys, Mesh mesh, in GrassSystem.BiomeParams biome, out uint count)
        {
            var slot = sys.Acquire();
            sys.Scatter(slot, mesh, Matrix4x4.identity, 0, biome, Vector4.zero);
            count = sys.ReadSlotForTest(slot, out var w);
            var set = new HashSet<(uint, uint, uint)>();
            for (int i = 0; i < count; i++) set.Add((w[i * 8], w[i * 8 + 1], w[i * 8 + 2]));
            return set;
        }

        // layerSeed moves the thatch off the main roots; baldDensityBoost (with the main layer as coverageSource) only
        // ever adds blades (the factor is 1 .. 1 + boost).
        [Test, Category("GPU")]
        public void ThatchScatter_OwnRoots_BaldBoostAdds()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var mesh = FlatTile(8, 8f);
            var biome = GrassSystem.BiomeParams.Uniform(20f, Color.green, Color.yellow);
            var main = NewSettings();
            var layer = NewSettings();
            layer.layerSeed = 1;
            var boosted = NewSettings();
            boosted.layerSeed = 1;
            boosted.baldDensityBoost = 0.6f;

            var sMain = new GrassSystem(main); _dispose.Add(sMain);
            var sLayer = new GrassSystem(layer); _dispose.Add(sLayer);
            var sBoost = new GrassSystem(boosted) { coverageSource = main }; _dispose.Add(sBoost);
            var rMain = Roots(sMain, mesh, biome, out uint nMain);
            var rLayer = Roots(sLayer, mesh, biome, out uint nLayer);
            Roots(sBoost, mesh, biome, out uint nBoost);
            Assert.Greater(nMain, 500u, "grass grows");
            int shared = 0;
            foreach (var r in rLayer) if (rMain.Contains(r)) shared++;
            Assert.Less(shared, (int)(nLayer / 100), "the layer's roots are its own");
            Assert.GreaterOrEqual(nBoost, nLayer, "the bald boost only adds blades");
        }
    }
}
