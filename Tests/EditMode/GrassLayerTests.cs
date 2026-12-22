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
    // and its blades must not sit on the main layer's roots. Straws (straws/thatch/ground Task 4): the main layer stays
    // neutral, the straw asset's wiring, clusters world-keyed across tilings. Written offline: UNRUN in Unity so far.
    public class GrassLayerTests
    {
        const string kScatter = "Assets/TerrainGen/Shaders/Compute/GrassScatter.compute";
        const string kMain = "Assets/TerrainGen/Config/GrassSettings.asset";
        const string kThatch = "Assets/TerrainGen/Config/GrassThatchSettings.asset";
        const string kStraw = "Assets/TerrainGen/Config/GrassStrawSettings.asset";
        const string kGrassMat = "Assets/TerrainGen/Materials/Grass.mat";
        const string kStrawMat = "Assets/TerrainGen/Materials/GrassStraw.mat";
        const string kFlower = "Assets/TerrainGen/Config/GrassFlowerSettings.asset";
        const string kFlowerMat = "Assets/TerrainGen/Materials/GrassFlower.mat";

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

        // Thatch v2 (straws/thatch/ground Task 1, Review Focus 2): every thatch record within highLodDistance draws as two
        // stems (the short-blade twin path), and the worst case of the visible list still fits. Bound: the whole circle
        // around the eye (no frustum), no far thinning, the full bald boost, GrassLab's 60 blades/m^2 x densityScale; a
        // twin takes 2 entries of bin 1 (CSCull), a single 1. No shadow casters, so the shadow bin holds no twins.
        // It assumes GrassLab's 60 blades/m^2 (GrassLab.density): a denser biome (TerrainGrass) needs its own bound.
        [Test]
        public void Thatch_TwinsWithinCapacity()
        {
            const float kLabDensity = 60f;   // GrassLab.density default
            var main = Load<GrassSettings>(kMain);
            var thatch = Load<GrassSettings>(kThatch);
            float maxH = thatch.bladeHeight * (1f + thatch.heightVariation) * thatch.MaxTypeHeightScale * (1f + thatch.clumpHeightVariation);
            Assert.Greater(thatch.shortBladeHeight, maxH, "every thatch blade is short, so every record within highLodDistance twins");
            Assert.Greater(thatch.highLodDistance, thatch.thinStart, "twins reach past the thinning start (full near field)");
            Assert.LessOrEqual(thatch.highLodDistance, thatch.fadeEnd);
            Assert.IsFalse(thatch.castShadows, "no shadow bin entries, so no twin can be double-counted there");
            Assert.Greater(thatch.layerTwinHeightVariation, 0f, "the two stems differ in height");

            float twin = Mathf.Min(thatch.highLodDistance, thatch.fadeEnd);
            float entriesPerDensity = Mathf.PI * (2f * twin * twin + (thatch.fadeEnd * thatch.fadeEnd - twin * twin));
            float worst = entriesPerDensity * kLabDensity * thatch.densityScale * (1f + thatch.baldDensityBoost);
            Assert.LessOrEqual(worst, thatch.maxVisiblePerLod, "worst-case twin entries fit the visible list");

            // the main layer keeps its twins as before (no twin height variety) and its colour neutral
            Assert.AreEqual(0f, main.layerTwinHeightVariation, "main: twins unchanged");
            Assert.AreEqual(0f, main.layerDryFraction, "main: no dry blades");
            Assert.AreEqual(0f, main.layerOliveVariation, "main: no olive shift");
            GrassSystem.LayerUniforms(main, out var l, out var t, out var d);
            Assert.AreEqual(new Vector4(main.layerWindScale, main.layerSpecScale, 0f, 0f), l);
            Assert.AreEqual(0f, d.w, "main dry fraction uniform is 0 (never dry)");

            Assert.That(thatch.layerDryFraction, Is.InRange(0.25f, 0.35f), "about a third dry");
            Assert.Less(thatch.layerSpecScale, 1f, "gloss a little lower than the main grass");
            Assert.Greater(thatch.layerSpecScale, 0.6f, "but similar");
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Vert { public Vector3 pos; public Vector3 normal; public Vector4 color; }

        // A flat tile with MarchingChunk's 40-byte layout and Raw buffers (as GrassLab builds them).
        // height: optional y(x, z) at the grid vertices (each cell's two triangles are planar wherever it is linear).
        Mesh FlatTile(int n, float size, System.Func<float, float, float> height = null)
        {
            var verts = new Vert[(n + 1) * (n + 1)];
            for (int z = 0; z <= n; z++)
                for (int x = 0; x <= n; x++)
                    verts[z * (n + 1) + x] = new Vert { pos = new Vector3(x * size / n, height != null ? height(x * size / n, z * size / n) : 0f, z * size / n), normal = Vector3.up, color = new Vector4(0f, 0f, 0f, 1f) };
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
        // Straws/thatch/ground Task 4, Review Focus 1: the main layer is exactly what it was. Its layer uniforms and caps
        // are the old values, every new path is off (cluster scatter, straw variant, extra segments), and the new straw
        // uniforms never reach a grass material (its variant does not declare them).
        [Test]
        public void Layers_MainLayerNeutral()
        {
            var main = Load<GrassSettings>(kMain);
            GrassSystem.LayerUniforms(main, out var l, out var t, out var d);
            Assert.AreEqual(new Vector4(main.layerWindScale, main.layerSpecScale, 0f, 0f), l, "_GrassLayer");
            Assert.AreEqual(1f, main.layerWindScale, "main wind x 1");
            Assert.AreEqual(1f, main.layerSpecScale, "main spec x 1");
            Assert.AreEqual(new Vector4(1f, 1f, 1f, 1f), t, "_GrassLayerTint white");
            Assert.AreEqual(0f, d.w, "never dry");
            Assert.AreEqual(GrassSystem.MainMaxPerTriangle, GrassSystem.MaxPerTriangle(main, main.baldDensityBoost), "_MaxPerTri 96");
            Assert.AreEqual(0.37f, GrassSystem.SeedSalt(main), "seed salt");
            Assert.AreEqual(Vector3.zero, GrassSystem.ClumpOffset(main), "no clump shift");
            GrassSystem.ClusterParams(main, out var c1, out _, out _);
            Assert.AreEqual(0f, c1.x, "cluster scatter off (_GrassCluster.x = 0)");
            Assert.AreEqual(GrassSystem.HighSegments, GrassSystem.HighSegmentsOf(main), "7-segment high strip");
            var gm = Load<Material>(kGrassMat);
            Assert.AreSame(gm, main.material, "the main layer draws Grass.mat");
            Assert.IsFalse(gm.IsKeywordEnabled("_GRASS_STRAW"), "Grass.mat is the grass variant");
            var thatch = Load<GrassSettings>(kThatch);
            Assert.AreSame(gm, thatch.material, "so is the thatch");
            GrassSystem.ClusterParams(thatch, out var tc, out _, out _);
            Assert.AreEqual(0f, tc.x, "the thatch scatters as before");
            Assert.AreEqual(GrassSystem.HighSegments, GrassSystem.HighSegmentsOf(thatch));

            // Flowers (Task 6): the patch mode, the full-strip shadow bin and the flower variant stay off for the main
            // layer, the thatch and the straws (_GrassCluster4 = 0 even with a coverage source).
            Assert.AreEqual(Vector4.zero, GrassSystem.ClusterParams4(main, true), "main: _GrassCluster4 = 0");
            Assert.AreEqual(Vector4.zero, GrassSystem.ClusterParams4(thatch, true), "thatch: _GrassCluster4 = 0");
            Assert.AreEqual(0f, GrassSystem.ClusterParams4(Load<GrassSettings>(kStraw), true).x, "straws stay centre-owned");
            Assert.IsFalse(main.shadowFullStrip, "main: 3-segment shadow casters");
            Assert.IsFalse(thatch.shadowFullStrip);
            Assert.IsFalse(gm.IsKeywordEnabled("_GRASS_FLOWER"), "Grass.mat is not the flower variant");
            Assert.IsFalse(Load<Material>(kStrawMat).IsKeywordEnabled("_GRASS_FLOWER"), "nor the straw material");
        }

        // The flower layer's wiring and budget: near only (fade ~30 m), one LOD with the full head strip (and the same
        // strip casting), no pixel-floor thinning (sparse colour dots must not thin), patch mode with 0.5-1.5 m patches of
        // 5-30 flowers, mostly one kind, preferring medium coverage, its own seed, four distinct heads; worst case tiny.
        [Test]
        public void FlowerAsset_PatchesNearOnly()
        {
            var main = Load<GrassSettings>(kMain);
            var fl = Load<GrassSettings>(kFlower);
            Assert.AreSame(fl, main.flowerLayer, "GrassSettings.flowerLayer is the flower layer");
            var fm = Load<Material>(kFlowerMat);
            Assert.AreSame(fm, fl.material);
            Assert.IsTrue(fm.IsKeywordEnabled("_GRASS_FLOWER"), "drawn by the flower variant");
            Assert.IsFalse(fm.IsKeywordEnabled("_GRASS_STRAW"));
            Assert.That(fl.fadeEnd, Is.InRange(25f, 35f), "fade by about 30 m");
            Assert.Greater(fl.highLodDistance, fl.fadeEnd, "every flower in the high bin: no morph");
            Assert.AreEqual(GrassSystem.FlowerSegments, GrassSystem.HighSegmentsOf(fl), "stem + head lobes");
            Assert.IsTrue(fl.shadowFullStrip, "heads cast too");
            Assert.AreEqual(0f, fl.minBladePixels, "no pixel-floor thinning");
            Assert.AreEqual(0f, fl.shortBladeHeight, "no twins");
            Assert.IsTrue(fl.clusterOwnEachStem, "patch mode");
            Assert.Greater(fl.clusterCellSize, 0f);
            Assert.That(fl.clusterRadius.x, Is.InRange(0.4f, 0.6f));
            Assert.That(fl.clusterRadius.y, Is.InRange(1.2f, 1.6f));
            Assert.AreEqual(5, fl.clusterStems.x);
            Assert.AreEqual(30, fl.clusterStems.y);
            Assert.That(fl.clusterKindMix, Is.InRange(0.01f, 0.25f), "mostly one kind per patch");
            Assert.Greater(fl.clusterCoverageWidth, 0f, "prefers medium coverage");
            Assert.That(fl.clusterCoveragePreferred, Is.InRange(0.3f, 0.7f));
            Assert.AreNotEqual(main.layerSeed, fl.layerSeed);
            Assert.AreNotEqual(Load<GrassSettings>(kStraw).layerSeed, fl.layerSeed);
            Assert.AreNotEqual(Load<GrassSettings>(kThatch).layerSeed, fl.layerSeed);
            var heads = new HashSet<FlowerHead>();
            for (int i = 0; i < fl.TypeCount; i++)
            {
                Assert.Greater(fl.TypeAt(i).density, 0f, "kind weight " + i);
                heads.Add(fl.TypeAt(i).flowerHead);
            }
            Assert.AreEqual(4, heads.Count, "daisy, cup, clustered, ball");

            const float kLabDensity = 60f;   // GrassLab.density
            float worst = fl.clusterChance / (fl.clusterCellSize * fl.clusterCellSize) * fl.clusterStems.y;
            // worst case: every cell a patch of the most flowers (expected ~1/3 of it: mean stems, the coverage preference)
            Assert.Less(worst * (2f * GrassSystem.FlowerSegments + 1f), 0.15f * kLabDensity * main.densityScale * (2f * GrassSystem.HighSegments + 1f),
                "flower vertices stay under 15 % of the grass's, worst case");
        }

        // Flowers (Task 6): patches are world-keyed with per-stem ownership. One 8 m tile and the same ground as four 4 m
        // tiles give the same flowers (patches of up to 1.5 m straddle the 4 m borders: each stem comes from the triangle
        // under its own root), a rescatter gives the same words, and every root sits on the ground. One seed.
        [Test, Category("GPU")]
        public void Flower_PatchDeterministic()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var s = NewSettings();
            s.maxSlots = 8;
            s.slotCapacity = 16384;
            s.layerSeed = 3;
            s.clusterCellSize = 2.5f;   // patches every 2.5 m: many cross the 4 m tile borders
            s.clusterChance = 1f;
            s.clusterOwnEachStem = true;
            s.clusterStems = new Vector2Int(5, 30);
            s.clusterRadius = new Vector2(0.5f, 1.5f);
            s.clusterKindMix = 0.1f;
            s.types = new[]
            {
                new GrassType { name = "a", density = 1f, flowerHead = FlowerHead.Daisy },
                new GrassType { name = "b", density = 1f, flowerHead = FlowerHead.Ball },
            };
            var sys = new GrassSystem(s); _dispose.Add(sys);
            var biome = GrassSystem.BiomeParams.Uniform(60f, Color.green, Color.yellow);

            var big = FlatTile(8, 8f);
            var small = FlatTile(4, 4f);
            var one = Stems(sys, big, Matrix4x4.identity, biome);
            var again = Stems(sys, big, Matrix4x4.identity, biome);
            var four = new List<string>();
            for (int z = 0; z < 2; z++)
                for (int x = 0; x < 2; x++)
                    four.AddRange(Stems(sys, small, Matrix4x4.Translate(new Vector3(4f * x, 0f, 4f * z)), biome));

            Assert.Greater(one.Count, 4 * 5, "patches grow (at least a few patches x 5 flowers)");
            CollectionAssert.AreEqual(one, again, "a rescatter gives the same flowers");
            foreach (var w in one)
            {
                var f = w.Split(',');
                float y = System.BitConverter.ToSingle(System.BitConverter.GetBytes(uint.Parse(f[1])), 0);
                Assert.AreEqual(-0.01f, y, 1e-4f, "the root sits on the ground (sunk 1 cm)");
            }
            one.Sort(System.StringComparer.Ordinal);
            four.Sort(System.StringComparer.Ordinal);
            CollectionAssert.AreEqual(one, four, "the same flowers whatever the tiling");

            // Every root is owned exactly once: a 4x finer triangulation of the same flat ground (four times the shared
            // edges, many roots within a hair of one) gives the same flowers, and no root appears twice. (A root exactly on
            // an edge cannot be forced through the hashes; the top-left rule of GrassEdgeOwns decides those.)
            var fine = Stems(sys, FlatTile(32, 8f), Matrix4x4.identity, biome);
            fine.Sort(System.StringComparer.Ordinal);
            CollectionAssert.AreEqual(one, fine, "the same flowers on a finer mesh: no root dropped or doubled on shared edges");
            var roots = new HashSet<string>();
            foreach (var w in one)
            {
                var f = w.Split(',');
                Assert.IsTrue(roots.Add(f[0] + "," + f[2]), "a root owned twice");
            }

            // Two tilted planes meeting in a ridge at x = 4 (patches straddle it): each root sits on the plane of the
            // triangle under it, not on the plane of the triangle under its patch's centre (that was up to ~0.5 m off).
            System.Func<float, float, float> ridge = (x, z) => (x <= 4f ? 0.3f * x : 1.2f - 0.2f * (x - 4f)) + 0.1f * z;
            var tilted = Stems(sys, FlatTile(8, 8f, ridge), Matrix4x4.identity, biome);
            Assert.Greater(tilted.Count, 4 * 5, "patches grow on the tilted tile");
            foreach (var w in tilted)
            {
                var f = w.Split(',');
                float px = AsFloat(f[0]), py = AsFloat(f[1]), pz = AsFloat(f[2]);
                // vertex normals are up and so is the blade up: the root is the plane point sunk 1 cm straight down
                Assert.AreEqual(ridge(px, pz) - 0.01f, py, 2e-4f, "root on its own triangle's plane at " + px + ", " + pz);
            }
        }

        static float AsFloat(string word) => System.BitConverter.ToSingle(System.BitConverter.GetBytes(uint.Parse(word)), 0);

        // The straw layer's wiring and budget: near only (fade ~30 m, past the main thinning start), one LOD out to the
        // fade (the straw rows never morph), casts within the shadow distance, the stiffer wind, its own seed, four kinds
        // with weights, and a worst case far below 30 % of the main grass (every cell a cluster of the most stems).
        [Test]
        public void StrawAsset_NearOnlyAndCheap()
        {
            var main = Load<GrassSettings>(kMain);
            var straw = Load<GrassSettings>(kStraw);
            Assert.AreSame(straw, main.strawLayer, "GrassSettings.strawLayer is the straw layer");
            var sm = Load<Material>(kStrawMat);
            Assert.AreSame(sm, straw.material);
            Assert.IsTrue(sm.IsKeywordEnabled("_GRASS_STRAW"), "drawn by the straw variant");
            Assert.That(straw.fadeEnd, Is.InRange(25f, 35f), "near only");
            Assert.That(straw.thinStart, Is.InRange(15f, straw.fadeEnd - 5f));
            Assert.Greater(straw.highLodDistance, straw.fadeEnd, "every straw is in the high bin: no morph");
            Assert.Greater(GrassSystem.HighSegmentsOf(straw), GrassSystem.HighSegments, "more rows for heads and nodes");
            Assert.AreEqual(0f, straw.shortBladeHeight, "no twins");
            Assert.IsTrue(straw.castShadows, "tall: casts");
            Assert.LessOrEqual(straw.shadowDistance, straw.fadeEnd);
            Assert.That(straw.layerWindScale, Is.InRange(0.5f, 0.7f), "stiffer");
            Assert.Greater(straw.strawSwaySlowdown, 0f, "sways slower");
            Assert.Greater(straw.clusterCellSize, 0f, "cluster scatter");
            Assert.AreNotEqual(main.layerSeed, straw.layerSeed);
            Assert.AreNotEqual(Load<GrassSettings>(kThatch).layerSeed, straw.layerSeed);
            Assert.AreEqual(4, straw.TypeCount, "four kinds");
            int headed = 0, broken = 0;
            for (int i = 0; i < straw.TypeCount; i++)
            {
                Assert.Greater(straw.TypeAt(i).density, 0f, "kind weight " + i);
                if (straw.TypeAt(i).headLength > 0f) headed++;
                if (straw.TypeAt(i).brokenChance > 0.5f) broken++;
            }
            Assert.AreEqual(2, headed, "ear + foxtail");
            Assert.AreEqual(1, broken, "the broken kind");

            const float kLabDensity = 60f;   // GrassLab.density
            float maxClustersPerM2 = Mathf.Min(1f, straw.clusterChance * (1f + straw.baldDensityBoost)) / (straw.clusterCellSize * straw.clusterCellSize);
            float worst = maxClustersPerM2 * straw.clusterStems.y;
            Assert.Less(worst, 0.3f * kLabDensity * main.densityScale, "straw stems stay far below 30 % of the grass blades");
        }

        // Review Focus 3: clusters are world-keyed. One 8 m tile and the same ground as four 4 m tiles give the same stems
        // (no seam, no cluster lost or doubled on a tile border, whichever triangle owns a centre), and a rescatter gives
        // the same words. Flat ground: every stem word is a function of the cluster alone. One seed.
        [Test, Category("GPU")]
        public void Straw_ClusterDeterministicAcrossTiles()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var s = NewSettings();
            s.maxSlots = 8;
            s.slotCapacity = 16384;
            s.layerSeed = 2;
            s.clusterCellSize = 1.1f;   // small cells: many centres, some near the tile borders
            s.clusterChance = 1f;
            s.clusterStems = new Vector2Int(6, 20);
            s.clusterRadius = new Vector2(0.12f, 0.3f);
            s.types = new[]
            {
                new GrassType { name = "a", density = 1f, headLength = 0.14f },
                new GrassType { name = "b", density = 1f },
            };
            var sys = new GrassSystem(s); _dispose.Add(sys);
            var biome = GrassSystem.BiomeParams.Uniform(60f, Color.green, Color.yellow);

            var big = FlatTile(8, 8f);
            var small = FlatTile(4, 4f);
            var one = Stems(sys, big, Matrix4x4.identity, biome);
            var again = Stems(sys, big, Matrix4x4.identity, biome);
            var four = new List<string>();
            for (int z = 0; z < 2; z++)
                for (int x = 0; x < 2; x++)
                    four.AddRange(Stems(sys, small, Matrix4x4.Translate(new Vector3(4f * x, 0f, 4f * z)), biome));

            Assert.Greater(one.Count, 8 * 6, "clusters grow (at least ~8 cells x 6 stems)");
            CollectionAssert.AreEqual(one, again, "a rescatter gives the same stems");
            one.Sort(System.StringComparer.Ordinal);
            four.Sort(System.StringComparer.Ordinal);
            CollectionAssert.AreEqual(one, four, "the same stems whatever the tiling");
        }

        // A slot's blade records as strings of their 8 words (order kept).
        static List<string> Stems(GrassSystem sys, Mesh mesh, Matrix4x4 localToWorld, in GrassSystem.BiomeParams biome)
        {
            var slot = sys.Acquire();
            Assert.IsNotNull(slot, "pool slot");
            sys.Scatter(slot, mesh, localToWorld, 0, biome, Vector4.zero);
            uint n = sys.ReadSlotForTest(slot, out var w);
            sys.Release(slot);
            var list = new List<string>((int)n);
            for (int i = 0; i < n; i++)
                list.Add(string.Join(",", w[i * 8], w[i * 8 + 1], w[i * 8 + 2], w[i * 8 + 3], w[i * 8 + 4], w[i * 8 + 5], w[i * 8 + 6], w[i * 8 + 7]));
            return list;
        }
    }
}
