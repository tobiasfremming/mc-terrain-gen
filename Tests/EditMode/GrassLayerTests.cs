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
        const string kStand = "Assets/TerrainGen/Config/GrassStandSettings.asset";
        const string kStandAwn = "Assets/TerrainGen/Config/GrassStandAwnSettings.asset";
        const string kStrawHead = "Assets/TerrainGen/Config/GrassStrawHeadSettings.asset";
        const string kWeed = "Assets/TerrainGen/Config/GrassWeedSettings.asset";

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
        public void LevelHolds_NeverDropsALevelABladeIsIn()
        {
            var r = new System.Random(1);
            for (int k = 0; k < 20000; k++)
            {
                float near = (float)r.NextDouble() * 60f, far = near + (float)r.NextDouble() * 30f, high = 5f + (float)r.NextDouble() * 15f, low = high + (float)r.NextDouble() * 15f, dither = (float)r.NextDouble() * 3f;
                float d = Mathf.Lerp(near, far, (float)r.NextDouble()), j = dither * ((float)r.NextDouble() - 0.5f); bool twins = r.Next(2) == 0, twin = twins && d < high && r.Next(2) == 0;
                int l = d < high - j && !twin ? 0 : d < low - j ? 1 : 2;      // = CSCull
                if (twin && l == 2) continue;                                // a twin beyond the far switch: high = low only
                Assert.That(GrassSystem.LevelHolds(l, near, far, high, low, dither, twins), Is.True, "level " + l + " at " + d);
            }
        }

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
            Assert.IsTrue(fl.meadowLod, "full / low / far strips (meadow pass Task 6; Lod_StripCountsPerLayer)");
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
            // meadow pass Task 3: eight kinds, the four new ones appended behind the old four (which keep their patches'
            // kinds: clusterLegacyKinds), every head type once; the old kinds stay the majority
            Assert.AreEqual(8, heads.Count, "daisy, cup, clustered, ball, dandelion, poppy, cornflower, yarrow");
            Assert.AreEqual(FlowerHead.Daisy, fl.TypeAt(0).flowerHead);
            Assert.AreEqual(FlowerHead.Ball, fl.TypeAt(3).flowerHead);
            Assert.AreEqual(4, fl.clusterLegacyKinds, "appended kinds never reshuffle the old four");
            // fix round 1: the patches of the old chance keep their kinds exactly; only the raise's patches are new kinds
            Assert.That(fl.clusterLegacyChance, Is.InRange(0.55f, 0.65f), "the old chance (0.6)");
            Assert.Less(fl.clusterLegacyChance, fl.clusterChance);
            Assert.That(fl.flowerSizeScale, Is.InRange(1.1f, 1.5f), "the user: 'all flowers are a little bit too small'");
            Assert.That(fl.clusterMixedPatchChance, Is.InRange(0.1f, 0.35f), "some mixed patches");
            for (int i = 4; i < fl.TypeCount; i++)
                Assert.That(fl.TypeAt(i).flowerHeadRadius, Is.InRange(0.01f, 0.04f), "head size " + fl.TypeAt(i).name);
            Assert.AreEqual(1f, GrassSystem.PatchExtent(fl), "flower patches stay hard discs");

            const float kLabDensity = 60f;   // GrassLab.density
            float worst = fl.clusterChance / (fl.clusterCellSize * fl.clusterCellSize) * fl.clusterStems.y;
            // worst case: every cell a patch of the most flowers (expected ~1/3 of it: mean stems, the coverage preference);
            // meadow pass Task 3 raised the chance 0.6 -> 0.9 (the user: "a little more flowers"): was under 15 %
            Assert.Less(worst * (2f * GrassSystem.FlowerSegments + 1f), 0.2f * kLabDensity * main.densityScale * (2f * GrassSystem.HighSegments + 1f),
                "flower vertices stay under 20 % of the grass's, worst case");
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

        // Meadow pass Task 3 (fix round 1): appending four flower kinds behind the old four (clusterLegacyKinds 4) and
        // raising the chance 0.6 -> 0.9 with clusterLegacyChance 0.6 leaves every flower the 0.6 layer had exactly as it was
        // (record for record: root, kind, size, colours, per-stem re-picks); the added patches are new kinds; a mixed-patch
        // layer is still rescatter- and tiling-invariant. One seed.
        [Test, Category("GPU")]
        public void Flower_NewKindsDeterministic()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            System.Func<GrassType[], int, float, float, float, GrassSettings> make = (types, legacy, mixed, chance, legacyChance) =>
            {
                var s = NewSettings();
                s.maxSlots = 8;
                s.slotCapacity = 16384;
                s.layerSeed = 3;
                s.clusterCellSize = 2.5f;
                s.clusterChance = chance;
                s.clusterOwnEachStem = true;
                s.clusterStems = new Vector2Int(5, 30);
                s.clusterRadius = new Vector2(0.5f, 1.5f);
                s.clusterKindMix = 0.1f;
                s.clusterLegacyKinds = legacy;
                s.clusterLegacyChance = legacyChance;
                s.clusterMixedPatchChance = mixed;
                s.types = types;
                return s;
            };
            System.Func<string, FlowerHead, float, GrassType> kind = (n, head, w) => new GrassType { name = n, density = w, flowerHead = head };
            var old4 = new[] { kind("daisy", FlowerHead.Daisy, 0.35f), kind("cup", FlowerHead.Cup, 0.3f), kind("violet", FlowerHead.Clustered, 0.2f), kind("clover", FlowerHead.Ball, 0.15f) };
            var all8 = new[] { old4[0], old4[1], old4[2], old4[3], kind("dandelion", FlowerHead.Dandelion, 0.18f), kind("poppy", FlowerHead.Poppy, 0.15f),
                               kind("cornflower", FlowerHead.Cornflower, 0.14f), kind("yarrow", FlowerHead.Yarrow, 0.13f) };
            var biome = GrassSystem.BiomeParams.Uniform(60f, Color.green, Color.yellow);
            var big = FlatTile(8, 8f);

            var sysOld = new GrassSystem(make(old4, 0, 0f, 0.6f, 0f)); _dispose.Add(sysOld);
            var sysNew = new GrassSystem(make(all8, 4, 0.3f, 0.9f, 0.6f)); _dispose.Add(sysNew);
            var before = Stems(sysOld, big, Matrix4x4.identity, biome);
            var after = Stems(sysNew, big, Matrix4x4.identity, biome);
            Assert.Greater(before.Count, 4 * 5, "patches grow");
            var afterSet = new HashSet<string>(after);
            foreach (var w in before) Assert.IsTrue(afterSet.Contains(w), "an old flower changed: " + w);
            var beforeSet = new HashSet<string>(before);
            int added = 0, addedNew = 0;
            foreach (var w in after)
            {
                if (beforeSet.Contains(w)) continue;
                added++;
                if (((uint.Parse(w.Split(',')[6]) >> 16) & 0xFFu) >= 4u) addedNew++;
            }
            Assert.Greater(added, 0, "the raise adds patches");
            Assert.Greater(addedNew, added / 2, "the added patches are mostly the new kinds (some stems re-pick an old one)");

            // mixed patches: the same flowers whatever the tiling, and a rescatter gives the same words
            var sysMix = new GrassSystem(make(all8, 4, 0.5f, 0.9f, 0.6f)); _dispose.Add(sysMix);
            var one = Stems(sysMix, big, Matrix4x4.identity, biome);
            CollectionAssert.AreEqual(one, Stems(sysMix, big, Matrix4x4.identity, biome), "a rescatter gives the same flowers");
            var four = new List<string>();
            for (int z = 0; z < 2; z++)
                for (int x = 0; x < 2; x++)
                    four.AddRange(Stems(sysMix, FlatTile(4, 4f), Matrix4x4.Translate(new Vector3(4f * x, 0f, 4f * z)), biome));
            one.Sort(System.StringComparer.Ordinal);
            four.Sort(System.StringComparer.Ordinal);
            CollectionAssert.AreEqual(one, four, "the same flowers whatever the tiling");
        }

        // Meadow pass Task 3: loose patches (ragged outline, falloff, strays out to 2x the radius) keep exactly-once
        // ownership: one 8 m tile, four 4 m tiles and a 4x finer mesh give the same stems, no root twice, about as many
        // stems as the hard discs. One seed.
        [Test, Category("GPU")]
        public void Stand_LoosePatchDeterministic()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            System.Func<bool, GrassSettings> make = loose =>
            {
                var s = NewSettings();
                s.maxSlots = 8;
                s.slotCapacity = 32768;
                s.layerSeed = 5;
                s.clusterCellSize = 4f;
                s.clusterChance = 1f;
                s.clusterOwnEachStem = true;
                s.clusterStems = new Vector2Int(20, 400);
                s.clusterRadius = new Vector2(1f, 1.5f);
                s.clusterStemsPerM2 = 20f;
                s.clusterEdgeHeight = 0.55f;
                if (loose) { s.clusterRagged = 0.35f; s.clusterFalloff = 0.6f; s.clusterStrayFraction = 0.2f; s.clusterStrayReach = 2f; }
                s.types = new[] { new GrassType { name = "wheat", density = 1f, headLength = 0.1f } };
                return s;
            };
            var hardS = make(false);
            var looseS = make(true);
            Assert.AreEqual(1f, GrassSystem.PatchExtent(hardS));
            Assert.AreEqual(2f, GrassSystem.PatchExtent(looseS));
            var hard = new GrassSystem(hardS); _dispose.Add(hard);
            var sys = new GrassSystem(looseS); _dispose.Add(sys);
            var biome = GrassSystem.BiomeParams.Uniform(60f, Color.green, Color.yellow);

            var one = Stems(sys, FlatTile(8, 8f), Matrix4x4.identity, biome);
            var hardOne = Stems(hard, FlatTile(8, 8f), Matrix4x4.identity, biome);
            Assert.Greater(one.Count, 100, "patches grow");
            Assert.That((float)one.Count / hardOne.Count, Is.InRange(0.6f, 1.6f), "about the same stems");
            CollectionAssert.AreNotEqual(hardOne, one, "loose patches move stems");
            CollectionAssert.AreEqual(one, Stems(sys, FlatTile(8, 8f), Matrix4x4.identity, biome), "a rescatter gives the same stems");
            var four = new List<string>();
            for (int z = 0; z < 2; z++)
                for (int x = 0; x < 2; x++)
                    four.AddRange(Stems(sys, FlatTile(4, 4f), Matrix4x4.Translate(new Vector3(4f * x, 0f, 4f * z)), biome));
            one.Sort(System.StringComparer.Ordinal);
            four.Sort(System.StringComparer.Ordinal);
            CollectionAssert.AreEqual(one, four, "the same stems whatever the tiling (strays cross the tile borders)");
            var fine = Stems(sys, FlatTile(32, 8f), Matrix4x4.identity, biome);
            fine.Sort(System.StringComparer.Ordinal);
            CollectionAssert.AreEqual(one, fine, "the same stems on a finer mesh: none dropped or doubled on shared edges");
            var roots = new HashSet<string>();
            foreach (var w in one)
            {
                var f = w.Split(',');
                Assert.IsTrue(roots.Add(f[0] + "," + f[2]), "a root owned twice");
            }
        }

        // Meadow pass Task 4: the weed layer's wiring and budget. Near only (fade ~20-25 m), the flower variant's strip (one
        // LOD), patch mode leaning to thin grass, its own seed, 3-4 weed kinds (every one a weed head, distinct), low
        // (rosettes 5-25 cm, fern 20-40 cm, spikes 30-60 cm), the per-blade cull bound holding a rosette's leaves, a worst
        // case under a quarter of the grass's vertices, and the uniforms: a weed's leaf length in _GrassFlowerKind.y, its
        // _GrassWeedKind set; the flower layer's kinds stay flowers with zero weed uniforms (their output unchanged).
        [Test]
        public void WeedAsset_LowNearOnlyAndCheap()
        {
            var main = Load<GrassSettings>(kMain);
            var wd = Load<GrassSettings>(kWeed);
            Assert.AreSame(wd, main.weedLayer, "GrassSettings.weedLayer is the weed layer");
            var fm = Load<Material>(kFlowerMat);
            Assert.AreSame(fm, wd.material, "drawn with the flower material");
            Assert.IsTrue(fm.IsKeywordEnabled("_GRASS_FLOWER"));
            Assert.That(wd.fadeEnd, Is.InRange(18f, 26f), "near only");
            Assert.Less(wd.thinStart, wd.fadeEnd);
            Assert.IsTrue(wd.meadowLod, "full / low / far strips (meadow pass Task 6; Lod_StripCountsPerLayer)");
            Assert.AreEqual(GrassSystem.FlowerSegments, GrassSystem.HighSegmentsOf(wd), "the flower strip: stem + 12 lobes");
            Assert.IsTrue(wd.shadowFullStrip, "leaves cast too");
            Assert.LessOrEqual(wd.shadowDistance, wd.fadeEnd);
            Assert.AreEqual(0f, wd.minBladePixels);
            Assert.AreEqual(0f, wd.shortBladeHeight, "no twins");
            Assert.IsTrue(wd.clusterOwnEachStem, "patch mode");
            Assert.Greater(wd.clusterCoverageWidth, 0f);
            var fl = Load<GrassSettings>(kFlower);
            Assert.Less(wd.clusterCoveragePreferred, fl.clusterCoveragePreferred, "mostly where the grass is thinner than the flowers like");
            Assert.Greater(wd.baldDensityBoost, 0f, "more on bald ground");
            Assert.Greater(GrassSystem.PatchExtent(wd), 1f, "loose patches (the user: 'a little less clusters')");
            foreach (var other in new[] { main, Load<GrassSettings>(kThatch), Load<GrassSettings>(kStraw), fl, Load<GrassSettings>(kStand),
                                          Load<GrassSettings>(kStandAwn), Load<GrassSettings>(kStrawHead) })
                Assert.AreNotEqual(other.layerSeed, wd.layerSeed, "own seed vs " + other.name);

            Assert.That(wd.TypeCount, Is.InRange(3, 5), "3-5 weed kinds (bramble + clover plan Task 2: white clover appended)");
            var heads = new HashSet<FlowerHead>();
            float scale = Mathf.Clamp(wd.flowerSizeScale, 0.5f, 2f);
            for (int i = 0; i < wd.TypeCount; i++)
            {
                var t = wd.TypeAt(i);
                Assert.IsTrue(GrassSystem.IsWeed(t.flowerHead), t.name + " is a weed head");
                Assert.Greater(t.density, 0f, "kind weight " + t.name);
                heads.Add(t.flowerHead);
                float stalk = wd.bladeHeight * t.heightScale;
                float leaf = t.weedLeafLength * scale;
                if (t.flowerHead == FlowerHead.Plantain || t.flowerHead == FlowerHead.Sorrel)
                    Assert.That(stalk, Is.InRange(0.28f, 0.6f), "seed spike stalk " + t.name);
                if (t.flowerHead == FlowerHead.WhiteClover)
                {
                    // bramble + clover plan Task 2: low trefoils on short petioles, the head's stalk only a little taller
                    float share = Mathf.Clamp(t.flowerCentreSize, 0.05f, 0.6f);
                    float leafTop = leaf * (1f - share) * Mathf.Sin(t.flowerCupDeg * Mathf.Deg2Rad * 1.25f) + 0.012f;
                    Assert.That(leafTop, Is.InRange(0.01f, 0.06f), "clover leaves lie near the ground");
                    Assert.That(stalk, Is.InRange(1.5f * leafTop, 0.2f), "the head's stalk a little taller than the leaves");
                    Assert.That(leaf * share, Is.InRange(0.01f, 0.03f), "a leaflet 1-3 cm");
                    Assert.That(t.weedSpikeRadius * scale, Is.InRange(0.006f, 0.012f), "a round head 1.2-2.4 cm across");
                    Assert.That(t.flowerAccentChance, Is.InRange(0.2f, 0.8f), "some plants flower, some are leaf-only");
                }
                if (t.flowerHead == FlowerHead.Fern)
                    Assert.That(stalk, Is.InRange(0.2f, 0.4f), "fern frond " + t.name);
                else
                    Assert.That(leaf, Is.InRange(0.05f, 0.25f), "rosette leaf " + t.name);
                // CSCull's Hi-Z box (shrub GPU system plan Task 4: radius 1.12 h + width + 0.06, + MaxHeadReach on top) at the
                // shortest record (height jitter, clump variation, the patch rim's 0.85) holds the longest leaf lying flat
                // even without the head reach: +15 % per plant, +15 % per leaf, and a far survivor's widen growth capped at
                // weedLeafWidenCap (fix round 1). Was the old sphere (1.25 h), which the short-stalked clover cannot meet.
                // Margins today: plantain 0.224 < 0.293, rosette 0.258 < 0.332, fern 0.129 < 0.280, sorrel 0.155 < 0.397,
                // clover 0.112 < 0.143.
                float hMin = stalk * (1f - wd.heightVariation) * (1f - wd.clumpHeightVariation) * 0.85f;
                float cap = GrassSystem.WeedUniform(wd).y;
                Assert.That(cap, Is.InRange(1f, 1.4f), "the leaves' widen growth is capped");
                float reach = leaf * 1.15f * 1.15f * cap;
                Assert.Less(reach, GrassHiZCpu.BoxRadiusPerHeight * hMin + GrassHiZCpu.TwinOffset, "cull bound holds the leaves of " + t.name);
            }
            Assert.AreEqual(wd.TypeCount, heads.Count, "every kind its own head");
            // bramble + clover plan Task 2: the clover is appended behind the four old kinds, which keep their patches
            // (Weed_CloverKeepsOldPatches): legacy kinds 4, the old chance 0.75 as the legacy chance, the old mixed patches kept
            if (wd.TypeCount > 4)
            {
                Assert.AreEqual(FlowerHead.WhiteClover, wd.TypeAt(4).flowerHead, "the clover appended at the end");
                var old = new[] { FlowerHead.Plantain, FlowerHead.DandelionRosette, FlowerHead.Fern, FlowerHead.Sorrel };
                for (int i = 0; i < 4; i++) Assert.AreEqual(old[i], wd.TypeAt(i).flowerHead, "old kind order");
                Assert.AreEqual(4, wd.clusterLegacyKinds);
                Assert.AreEqual(0.75f, wd.clusterLegacyChance, 1e-6f, "the chance before the raise");
                Assert.Greater(wd.clusterChance, wd.clusterLegacyChance, "the raise adds the clover's patches");
                Assert.IsTrue(wd.clusterLegacyMixed, "the old patches were mixed before: they keep their mixed draw");
                Assert.AreEqual(2f, GrassSystem.ClusterParams4(wd, true).x, "the legacy-mixed flag reaches the scatter");
            }
            Assert.AreEqual(1f, GrassSystem.ClusterParams4(fl, true).x, "the flower layer's old patches stay unmixed");

            // uniforms
            var k1 = new Vector4[GrassSettings.MaxTypes]; var k2 = new Vector4[GrassSettings.MaxTypes]; var k3 = new Vector4[GrassSettings.MaxTypes];
            var ce = new Vector4[GrassSettings.MaxTypes]; var ac = new Vector4[GrassSettings.MaxTypes]; var wk = new Vector4[GrassSettings.MaxTypes];
            GrassSystem.FlowerUniforms(wd, Vector3.up, out _, out _, out _, k1, k2, k3, ce, ac, wk);
            for (int i = 0; i < wd.TypeCount; i++)
            {
                Assert.AreEqual((float)(int)wd.TypeAt(i).flowerHead, k1[i].x);
                Assert.AreEqual(wd.TypeAt(i).weedLeafLength * scale, k1[i].y, 1e-6f, "a weed's kind.y is its leaf length");
                Assert.AreEqual(wd.TypeAt(i).weedRibs, (int)wk[i].z);
            }
            GrassSystem.FlowerUniforms(fl, Vector3.up, out _, out _, out _, k1, k2, k3, ce, ac, wk);
            for (int i = 0; i < fl.TypeCount; i++)
            {
                Assert.IsFalse(GrassSystem.IsWeed(fl.TypeAt(i).flowerHead), "flower kinds stay flowers");
                Assert.AreEqual(Vector4.zero, wk[i], "no weed uniforms on a flower kind");
                Assert.AreEqual(fl.TypeAt(i).flowerHeadRadius * Mathf.Clamp(fl.flowerSizeScale, 0.5f, 2f), k1[i].y, 1e-6f);
            }

            const float kLabDensity = 60f;   // GrassLab.density
            // worst case: every cell a patch of the most plants (chance x bald boost can pass 1: all cells)
            float worst = Mathf.Min(1f, wd.clusterChance * (1f + wd.baldDensityBoost)) / (wd.clusterCellSize * wd.clusterCellSize) * wd.clusterStems.y;
            Assert.Less(worst * (2f * GrassSystem.FlowerSegments + 1f), 0.25f * kLabDensity * main.densityScale * (2f * GrassSystem.HighSegments + 1f),
                "weed vertices stay under 25 % of the grass's, worst case");
        }

        // Meadow pass Task 4: the weed layer's loose patches of the four weed kinds are world-keyed with per-stem
        // ownership: one 8 m tile, four 4 m tiles and a 4x finer mesh give the same plants, a rescatter the same words, no
        // root twice, every kind byte one of the layer's. One seed.
        [Test, Category("GPU")]
        public void Weed_PatchDeterministic()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var s = NewSettings();
            s.maxSlots = 8;
            s.slotCapacity = 16384;
            s.layerSeed = 8;
            s.clusterCellSize = 2f;
            s.clusterChance = 1f;
            s.clusterOwnEachStem = true;
            s.clusterStems = new Vector2Int(3, 12);
            s.clusterRadius = new Vector2(0.35f, 1f);
            s.clusterKindMix = 0.25f;
            s.clusterMixedPatchChance = 0.3f;
            s.clusterRagged = 0.4f; s.clusterFalloff = 0.5f; s.clusterStrayFraction = 0.35f; s.clusterStrayReach = 2.5f;
            s.types = new[]
            {
                new GrassType { name = "plantain", density = 0.34f, flowerHead = FlowerHead.Plantain },
                new GrassType { name = "dandelion rosette", density = 0.28f, flowerHead = FlowerHead.DandelionRosette },
                new GrassType { name = "fern", density = 0.2f, flowerHead = FlowerHead.Fern, tiltScale = 2.6f },
                new GrassType { name = "sorrel", density = 0.18f, flowerHead = FlowerHead.Sorrel },
            };
            Assert.AreEqual(2.5f, GrassSystem.PatchExtent(s));
            var sys = new GrassSystem(s); _dispose.Add(sys);
            var biome = GrassSystem.BiomeParams.Uniform(60f, Color.green, Color.yellow);

            var one = Stems(sys, FlatTile(8, 8f), Matrix4x4.identity, biome);
            Assert.Greater(one.Count, 4 * 3, "patches grow");
            CollectionAssert.AreEqual(one, Stems(sys, FlatTile(8, 8f), Matrix4x4.identity, biome), "a rescatter gives the same plants");
            var kinds = new HashSet<uint>();
            foreach (var w in one)
            {
                uint kind = (uint.Parse(w.Split(',')[6]) >> 16) & 0xFFu;
                Assert.Less(kind, 4u, "a kind of the layer");
                kinds.Add(kind);
            }
            Assert.GreaterOrEqual(kinds.Count, 3, "the kinds mix over a few patches");
            var four = new List<string>();
            for (int z = 0; z < 2; z++)
                for (int x = 0; x < 2; x++)
                    four.AddRange(Stems(sys, FlatTile(4, 4f), Matrix4x4.Translate(new Vector3(4f * x, 0f, 4f * z)), biome));
            one.Sort(System.StringComparer.Ordinal);
            four.Sort(System.StringComparer.Ordinal);
            CollectionAssert.AreEqual(one, four, "the same plants whatever the tiling (strays cross the borders)");
            var fine = Stems(sys, FlatTile(32, 8f), Matrix4x4.identity, biome);
            fine.Sort(System.StringComparer.Ordinal);
            CollectionAssert.AreEqual(one, fine, "the same plants on a finer mesh: none dropped or doubled on shared edges");
            var roots = new HashSet<string>();
            foreach (var w in one)
            {
                var f = w.Split(',');
                Assert.IsTrue(roots.Add(f[0] + "," + f[2]), "a root owned twice");
            }
        }

        // Bramble + clover plan Task 2: appending white clover behind the weed layer's four kinds (clusterLegacyKinds 4) and
        // raising the chance 0.75 -> 0.9 with clusterLegacyChance 0.75 and clusterLegacyMixed leaves every weed the old
        // layer had exactly as it was (record for record, its mixed patches included); the added patches are mostly
        // clover. Without clusterLegacyMixed some old (mixed) weeds change: the flag is what keeps them. One seed.
        [Test, Category("GPU")]
        public void Weed_CloverKeepsOldPatches()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            System.Func<GrassType[], int, float, float, bool, GrassSettings> make = (types, legacy, chance, legacyChance, legacyMixed) =>
            {
                var s = NewSettings();
                s.maxSlots = 8;
                s.slotCapacity = 16384;
                s.layerSeed = 8;
                s.clusterCellSize = 2f;
                s.clusterChance = chance;
                s.clusterOwnEachStem = true;
                s.clusterStems = new Vector2Int(3, 12);
                s.clusterRadius = new Vector2(0.35f, 1f);
                s.clusterKindMix = 0.25f;
                s.clusterMixedPatchChance = 0.3f;
                s.clusterRagged = 0.4f; s.clusterFalloff = 0.5f; s.clusterStrayFraction = 0.35f; s.clusterStrayReach = 2.5f;
                s.clusterLegacyKinds = legacy;
                s.clusterLegacyChance = legacyChance;
                s.clusterLegacyMixed = legacyMixed;
                s.types = types;
                return s;
            };
            var old4 = new[]
            {
                new GrassType { name = "plantain", density = 0.34f, flowerHead = FlowerHead.Plantain },
                new GrassType { name = "dandelion rosette", density = 0.28f, flowerHead = FlowerHead.DandelionRosette },
                new GrassType { name = "fern", density = 0.2f, flowerHead = FlowerHead.Fern, tiltScale = 2.6f },
                new GrassType { name = "sorrel", density = 0.18f, flowerHead = FlowerHead.Sorrel },
            };
            var all5 = new[] { old4[0], old4[1], old4[2], old4[3],
                               new GrassType { name = "white clover", density = 0.25f, flowerHead = FlowerHead.WhiteClover, heightScale = 0.32f } };
            var biome = GrassSystem.BiomeParams.Uniform(60f, Color.green, Color.yellow);
            var big = FlatTile(16, 16f);   // ~50 patches: enough mixed ones for the no-flag check

            var sysOld = new GrassSystem(make(old4, 0, 0.75f, 0f, false)); _dispose.Add(sysOld);
            var sysNew = new GrassSystem(make(all5, 4, 0.9f, 0.75f, true)); _dispose.Add(sysNew);
            var sysNoFlag = new GrassSystem(make(all5, 4, 0.9f, 0.75f, false)); _dispose.Add(sysNoFlag);
            var before = Stems(sysOld, big, Matrix4x4.identity, biome);
            var after = Stems(sysNew, big, Matrix4x4.identity, biome);
            Assert.Greater(before.Count, 4 * 3, "patches grow");
            var afterSet = new HashSet<string>(after);
            foreach (var w in before) Assert.IsTrue(afterSet.Contains(w), "an old weed changed: " + w);
            var beforeSet = new HashSet<string>(before);
            int added = 0, addedClover = 0;
            foreach (var w in after)
            {
                if (beforeSet.Contains(w)) continue;
                added++;
                if (((uint.Parse(w.Split(',')[6]) >> 16) & 0xFFu) == 4u) addedClover++;
            }
            Assert.Greater(added, 0, "the raise adds patches");
            Assert.Greater(addedClover, added / 2, "the added patches are mostly clover (some stems re-pick an old kind)");
            var noFlag = new HashSet<string>(Stems(sysNoFlag, big, Matrix4x4.identity, biome));
            int lost = 0;
            foreach (var w in before) if (!noFlag.Contains(w)) lost++;
            Assert.Greater(lost, 0, "without clusterLegacyMixed the old mixed patches lose their mix (the flag is needed)");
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
            Assert.IsTrue(straw.meadowLod, "full / low / far strips (meadow pass Task 6; Lod_StripCountsPerLayer)");
            Assert.Greater(GrassSystem.HighSegmentsOf(straw), GrassSystem.HighSegments, "more rows for heads and nodes");
            Assert.AreEqual(0f, straw.shortBladeHeight, "no twins");
            Assert.IsTrue(straw.castShadows, "tall: casts");
            Assert.LessOrEqual(straw.shadowDistance, straw.fadeEnd);
            Assert.That(straw.layerWindScale, Is.InRange(0.5f, 0.7f), "stiffer");
            Assert.Greater(straw.strawSwaySlowdown, 0f, "sways slower");
            Assert.Greater(straw.clusterCellSize, 0f, "cluster scatter");
            Assert.AreNotEqual(main.layerSeed, straw.layerSeed);
            Assert.AreNotEqual(Load<GrassSettings>(kThatch).layerSeed, straw.layerSeed);
            // meadow pass Task 2 (fix round 1): the old four kinds + timothy, no pendant pieces, the old 12-segment strip and
            // 3-segment casters; timothy is appended, so the old tufts keep their kinds (clusterLegacyKinds 4)
            Assert.AreEqual(5, straw.TypeCount, "five kinds");
            Assert.AreEqual(4, straw.clusterLegacyKinds, "appended kinds never reshuffle the old four");
            int headed = 0, broken = 0;
            for (int i = 0; i < straw.TypeCount; i++)
            {
                Assert.Greater(straw.TypeAt(i).density, 0f, "kind weight " + i);
                if (straw.TypeAt(i).headLength > 0f) headed++;
                if (straw.TypeAt(i).brokenChance > 0.5f) broken++;
                Assert.AreEqual(0, straw.TypeAt(i).pendantCount, "pendant kinds live in the straw-head layer");
            }
            Assert.AreEqual(3, headed, "ear, foxtail, timothy");
            Assert.AreEqual(1, broken, "the broken kind");
            Assert.AreEqual(GrassSystem.StrawStemSegments, GrassSystem.HighSegmentsOf(straw), "the old strip");
            Assert.IsFalse(straw.shadowFullStrip, "the old kinds' 3-segment casters stay");

            // the hanging heads: their own layer, every kind with pieces, the strip has room for the most pieces
            var heads = Load<GrassSettings>(kStrawHead);
            Assert.AreSame(heads, main.strawHeadLayer);
            Assert.AreSame(sm, heads.material);
            Assert.That(heads.fadeEnd, Is.InRange(25f, 35f), "near only");
            Assert.IsTrue(heads.meadowLod, "full / low / far strips (meadow pass Task 6)");
            Assert.IsFalse(heads.clusterOwnEachStem, "tufts");
            int maxPieces = 0;
            for (int i = 0; i < heads.TypeCount; i++)
            {
                Assert.Greater(heads.TypeAt(i).pendantCount, 0, "kind " + i + " has pieces");
                maxPieces = Mathf.Max(maxPieces, heads.TypeAt(i).pendantCount);
            }
            Assert.AreEqual(GrassSystem.StrawPendantSegments(maxPieces), GrassSystem.HighSegmentsOf(heads), "stem + room for every piece");
            Assert.IsTrue(heads.shadowFullStrip, "the heads cast");
            var seeds0 = new HashSet<int> { main.layerSeed, straw.layerSeed, Load<GrassSettings>(kThatch).layerSeed, Load<GrassSettings>(kFlower).layerSeed };
            Assert.IsFalse(seeds0.Contains(heads.layerSeed), "own seed");

            const float kLabDensity = 60f;   // GrassLab.density
            float maxClustersPerM2 = Mathf.Min(1f, straw.clusterChance * (1f + straw.baldDensityBoost)) / (straw.clusterCellSize * straw.clusterCellSize);
            float worst = maxClustersPerM2 * straw.clusterStems.y;
            Assert.Less(worst, 0.3f * kLabDensity * main.densityScale, "straw stems stay far below 30 % of the grass blades");
        }

        // Meadow pass Task 2: the tall-grass stands are their own straw-material layer in patch mode, near only, with large
        // dense patches (1.5-4 m, a stem density, a soft rim), mostly wheat-like ears, a strip with room for every kind's
        // pieces (cast too), stems that sway together, and a worst case inside the budget (every cell a patch of the most
        // stems at the full chance and bald boost).
        [Test]
        public void StandAsset_PatchesNearOnly()
        {
            var main = Load<GrassSettings>(kMain);
            var sm = Load<Material>(kStrawMat);
            Assert.IsTrue(sm.IsKeywordEnabled("_GRASS_STRAW"));
            var stand = Load<GrassSettings>(kStand);
            var awn = Load<GrassSettings>(kStandAwn);
            Assert.AreSame(stand, main.standLayer, "GrassSettings.standLayer is the wheat stands");
            Assert.AreSame(awn, main.standAwnLayer, "GrassSettings.standAwnLayer is the awned stands");
            var seeds = new HashSet<int> { main.layerSeed, Load<GrassSettings>(kThatch).layerSeed, Load<GrassSettings>(kStraw).layerSeed,
                                           Load<GrassSettings>(kFlower).layerSeed, Load<GrassSettings>(kStrawHead).layerSeed };
            const float kLabDensity = 60f;   // GrassLab.density
            float mainVerts = kLabDensity * main.densityScale * (2 * GrassSystem.HighSegmentsOf(main) + 1);
            foreach (var s in new[] { stand, awn })
            {
                Assert.AreSame(sm, s.material, "drawn with the straw material");
                Assert.That(s.fadeEnd, Is.InRange(30f, 45f), "near only");
                Assert.Less(s.thinStart, s.fadeEnd);
                Assert.IsTrue(s.meadowLod, "full / low / far strips (meadow pass Task 6)");
                Assert.AreEqual(0f, s.shortBladeHeight, "no twins");
                Assert.IsTrue(s.clusterOwnEachStem, "patch mode");
                Assert.That(s.clusterCellSize, Is.InRange(10f, 14f));
                Assert.That(s.clusterRadius.x, Is.InRange(1.4f, 2f));
                Assert.That(s.clusterRadius.y, Is.InRange(2.2f, 2.6f));
                Assert.That(s.clusterStemsPerM2, Is.InRange(25f, 40f), "a dense wild cereal patch");
                Assert.That(s.clusterEdgeHeight, Is.InRange(0.3f, 0.9f), "soft rim");
                Assert.LessOrEqual(s.clusterStems.y, GrassSettings.MaxClusterStems);
                // the largest patch at the densest hash fits under the stem cap (else it would thin toward its edge)
                Assert.GreaterOrEqual(s.clusterStems.y, Mathf.PI * s.clusterRadius.y * s.clusterRadius.y * s.clusterStemsPerM2 * 1.15f - 1f);
                // a 16 m tile holds the patches whose stems reach it (loose patches: out to PatchExtent x the radius), all
                // at the most stems, or the patch density over the whole tile, whichever is less
                float ext = GrassSystem.PatchExtent(s);
                int cellsPerAxis = Mathf.CeilToInt((16f + 2f * s.clusterRadius.y * ext) / s.clusterCellSize) + 1;
                Assert.GreaterOrEqual(s.slotCapacity, Mathf.Min(cellsPerAxis * cellsPerAxis * s.clusterStems.y, Mathf.CeilToInt(16f * 16f * s.clusterStemsPerM2 * 1.15f)), "a tile's stems fit its slot");
                Assert.Less((1f + 2f * s.clusterRadius.y * ext) / s.clusterCellSize + 1f, 8f, "GRASS_CLUSTER_MAX_CELLS");
                // meadow pass Task 3 (the user: "the clusters a little less clusters"): ragged, soft-edged patches with strays
                Assert.That(s.clusterRagged, Is.InRange(0.2f, 0.5f), "ragged outline");
                Assert.That(s.clusterFalloff, Is.InRange(0.3f, 1f), "soft falloff");
                Assert.That(s.clusterStrayFraction, Is.InRange(0.1f, 0.3f), "strays");
                Assert.That(s.clusterStrayReach, Is.InRange(1.5f, 2.5f));
                Assert.That(s.clusterCoveragePreferred, Is.InRange(0.15f, 0.5f), "bald to medium cover");
                Assert.Greater(s.clusterCoverageWidth, 0f);
                Assert.That(s.bladeHeight * s.MaxTypeHeightScale, Is.InRange(0.8f, 1.2f), "tall");
                Assert.Greater(s.strawSwayCoherence, 0.3f, "the stand sways together");
                Assert.IsFalse(seeds.Contains(s.layerSeed), "own seed");
                seeds.Add(s.layerSeed);
                int maxPieces = 0;
                for (int i = 0; i < s.TypeCount; i++)
                {
                    Assert.Greater(s.TypeAt(i).density, 0f, "kind weight " + i);
                    Assert.Greater(s.TypeAt(i).headLength + s.TypeAt(i).pendantCount, 0f, "every kind has a head");
                    maxPieces = Mathf.Max(maxPieces, s.TypeAt(i).pendantCount);
                }
                Assert.AreEqual(maxPieces > 0 ? GrassSystem.StrawPendantSegments(maxPieces) : GrassSystem.StrawStemSegments,
                    GrassSystem.HighSegmentsOf(s), "the shortest strip with room for every piece");
                Assert.IsTrue(s.shadowFullStrip, "heads cast");
                // worst case: every cell a patch of the most stems at the full chance and bald boost (expected ~1/6 of it)
                float worst = Mathf.Min(1f, s.clusterChance * (1f + s.baldDensityBoost)) / (s.clusterCellSize * s.clusterCellSize) * s.clusterStems.y;
                Assert.Less(worst * (2 * GrassSystem.HighSegmentsOf(s) + 1), 0.5f * mainVerts, "stand vertices stay below half the grass's");
            }
            for (int i = 0; i < stand.TypeCount; i++) Assert.AreEqual(0, stand.TypeAt(i).pendantCount, "wheat stands: ears only, the short strip");
            Assert.Less(awn.clusterChance, 0.5f * stand.clusterChance, "awned patches are the minority");
        }

        // Review Focus (drooping heads): at rest a pendant body hangs below where it leaves the stem, for every piece of
        // the drooping kinds of both layers (CPU mirror of GrassStrawPiecePoint), and its first row IS the attachment.
        [Test]
        public void Straw_PendantHangsBelowAttachment()
        {
            var b = new GrassBladeCpu.Params
            {
                root = Vector3.zero, up = Vector3.up, facingDir = Vector3.forward, tiltDir = Vector3.right, sideDir = Vector3.left,
                height = 0.8f, tilt = 0.08f, bend = 0.5f, sideCurve = 0f,
            };
            var sh = new GrassBladeCpu.StrawShape
            {
                top = 1f, headWidth = 1f, tipTaper = 0.5f, nodeWiden = 0.3f, nodeA = 0.3f, nodeB = 0.62f,
                angA = 0.05f, angB = 0f, axisA = Vector3.forward, axisB = Vector3.forward,
            };
            int checkedKinds = 0;
            foreach (var path in new[] { kStrawHead, kStandAwn })
            {
                var s = Load<GrassSettings>(path);
                var pend = new Vector4[GrassSettings.MaxTypes];
                var pend2 = new Vector4[GrassSettings.MaxTypes];
                var pend3 = new Vector4[GrassSettings.MaxTypes];
                GrassSystem.StrawUniforms(s, out _, out _, out _, new Vector4[GrassSettings.MaxTypes], new Vector4[GrassSettings.MaxTypes],
                    new Vector4[GrassSettings.MaxTypes], pend, pend2, pend3);
                for (int kind = 0; kind < s.TypeCount; kind++)
                {
                    if (s.TypeAt(kind).pendantCount <= 0 || s.TypeAt(kind).pendantDroop < 0.5f) continue;   // the drooping kinds
                    checkedKinds++;
                    int room = GrassSystem.StrawPiecesOf(GrassSystem.HighSegmentsOf(s));
                    for (uint h = 1u; h < 6u; h++)
                        for (int idx = 0; idx < Mathf.Min(s.TypeAt(kind).pendantCount, room); idx++)
                        {
                            var a = GrassBladeCpu.StrawPiecePoint(b, sh, pend[kind], pend2[kind], pend3[kind], h * 7919u, idx, 0,
                                s.strawWindMid, Vector3.zero, 0f, Vector3.up, 1f, out var attach, room);
                            var tip = GrassBladeCpu.StrawPiecePoint(b, sh, pend[kind], pend2[kind], pend3[kind], h * 7919u, idx, 4,
                                s.strawWindMid, Vector3.zero, 0f, Vector3.up, 1f, out _, room);
                            Assert.Less((a - attach).magnitude, 1e-6f, "row 0 sits on the stem");
                            Assert.Less(tip.y, attach.y, $"{path} kind {kind} piece {idx}: the body hangs below its attachment");
                        }
                }
            }
            Assert.GreaterOrEqual(checkedKinds, 3, "oat, reed plume, wild oat");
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
            // the GPU appends them in any order
            one.Sort(System.StringComparer.Ordinal);
            again.Sort(System.StringComparer.Ordinal);
            CollectionAssert.AreEqual(one, again, "a rescatter gives the same stems");
            four.Sort(System.StringComparer.Ordinal);
            CollectionAssert.AreEqual(one, four, "the same stems whatever the tiling");
        }

        // Meadow pass Task 6 (asset sanity): every meadow layer GrassLab draws - straws, straw heads, wheat and awned stands,
        // flowers, weeds - has three levels whose strips shrink (full > low > far segments), switch distances ordered below
        // the fade end (the morph and dither bands inside them), shadows from the collapsed low strip (or the old 3-segment
        // caster), lobe maps that name real lobes for every kind (normal and accent geometry; side heads and the fern's second
        // frond keep what they hang from), full detail until at least 10 m for every plant (centred dither, fix round 1),
        // seed heads that keep their area on 2 rows, and a modelled lab-view vertex cost (a quarter disc to fadeEnd, the
        // far thinning, the dither) at least 40 % lower. Grass and thatch keep their two levels.
        [Test]
        public void Lod_StripCountsPerLayer()
        {
            var main = Load<GrassSettings>(kMain);
            var fm = Load<Material>(kFlowerMat);
            foreach (var g in new[] { main, Load<GrassSettings>(kThatch) })
            {
                Assert.IsFalse(g.meadowLod, g.name + ": the grass LOD");
                Assert.AreEqual(GrassSystem.LowSegments, GrassSystem.LowSegmentsOf(g), g.name + ": 3-segment low strip");
            }
            var layers = new[] { main.strawLayer, main.strawHeadLayer, main.standLayer, main.standAwnLayer, main.flowerLayer, main.weedLayer };
            foreach (var s in layers)
            {
                Assert.IsNotNull(s, "a meadow layer GrassLab draws");
                string n = s.name;
                Assert.IsTrue(s.meadowLod, n + ": meadow LOD on");
                int hi = GrassSystem.HighSegmentsOf(s), lo = GrassSystem.LowSegmentsOf(s), far = GrassSystem.FarSegmentsOf(s);
                Assert.Greater(hi, lo, n + ": full > low segments");
                Assert.Greater(lo, far, n + ": low > far segments");
                Assert.GreaterOrEqual(far, 2, n);
                Assert.LessOrEqual(hi, GrassSystem.MaxHighSegments, n);

                Assert.Greater(s.morphRange, 0f, n + ": a morph band");
                float halfD = 0.5f * s.lodDither;
                Assert.GreaterOrEqual(s.highLodDistance - halfD - s.morphRange, 10f - 1e-4f, n + ": no plant starts its full -> low morph before 10 m");
                Assert.Less(s.highLodDistance + halfD, s.farLodDistance - halfD - s.morphRange, n + ": every plant reaches the low level before its far morph");
                Assert.Less(s.farLodDistance + halfD, s.fadeEnd, n + ": far level before the fade end");
                Assert.That(s.lodDither, Is.InRange(0.5f, 4f), n + ": dithered switches");

                var low = GrassSystem.LowStrip(s);
                var fr = GrassSystem.FarStrip(s);
                Assert.LessOrEqual(fr.pieces, low.pieces, n + ": the far strip keeps no more pieces than the low one");
                bool flower = s.material == fm;
                if (flower)
                {
                    Assert.That(low.pieces, Is.InRange(1, GrassSystem.MaxLodLobes), n + ": low head lobes");
                    Assert.That(fr.pieces, Is.InRange(1, GrassSystem.MaxLodLobes), n + ": far head lobes (a coloured head)");
                    for (int i = 0; i < s.TypeCount; i++)
                    {
                        var t = s.TypeAt(i);
                        foreach (bool alt in new[] { false, true })
                            foreach (int room in new[] { low.pieces, fr.pieces })
                            {
                                var lobes = GrassSystem.FlowerLodLobes(t, room, alt, out float w);
                                string k = $"{n} {t.name} room {room} alt {alt}";
                                Assert.That(lobes.Count, Is.InRange(1, room), k + ": keeps lobes");
                                Assert.That(w, Is.InRange(1f, 3.5f), k + ": widen");
                                var seen = new HashSet<int>();
                                foreach (var (lobe, _) in lobes)
                                {
                                    Assert.That(lobe, Is.InRange(0, 11), k + ": a head lobe");
                                    Assert.IsTrue(seen.Add(lobe), k + ": each lobe once");
                                }
                                if (t.flowerHead == FlowerHead.DandelionRosette)
                                    foreach (var (lobe, _) in lobes) Assert.IsTrue(seen.Contains(lobe ^ 1), k + ": a leaf keeps both segments");
                                if (t.flowerHead == FlowerHead.Plantain) Assert.IsTrue(seen.Contains(9), k + ": the seed spike stays");
                                if (t.flowerHead == FlowerHead.WhiteClover)
                                {
                                    // bramble + clover plan Task 2: a flowering plant keeps its camera-facing head disc, unwidened;
                                    // every kept leaflet is one of a real trefoil, from distinct leaves; low == far (no pop-in)
                                    int leaves = Mathf.Clamp(t.flowerPetals, 1, 3) + (alt ? 0 : 1);
                                    if (alt) Assert.IsTrue(lobes.Contains((9, false)), k + ": the head stays");
                                    var leafSeen = new HashSet<int>();
                                    foreach (var (lobe, wide) in lobes)
                                    {
                                        if (alt && lobe >= 9) continue;
                                        Assert.IsTrue(wide, k + ": a kept leaflet widens over its trefoil");
                                        Assert.Less(lobe, 3 * leaves, k + ": a leaflet of a drawn leaf");
                                        Assert.IsTrue(leafSeen.Add(lobe / 3), k + ": one leaflet per leaf");
                                    }
                                    Assert.AreEqual(Mathf.Min(leaves, room - (alt ? 1 : 0)), leafSeen.Count, k + ": as many leaves as fit");
                                    var lowL = GrassSystem.FlowerLodLobes(t, low.pieces, alt, out _);
                                    foreach (var e in GrassSystem.FlowerLodLobes(t, fr.pieces, alt, out _))
                                        Assert.IsTrue(lowL.Contains(e), k + ": far lobes are a subset of low");
                                }
                                if (t.flowerHead == FlowerHead.Clustered)
                                    foreach (var (lobe, _) in lobes)
                                        if (lobe >= 3) Assert.IsTrue(seen.Contains(lobe < 7 ? 3 : 7), k + ": a side head keeps its pedicel");
                                if (t.flowerHead == FlowerHead.Fern)
                                    foreach (var (lobe, _) in lobes)
                                        if (lobe >= 7) Assert.IsTrue(seen.Contains(6), k + ": the second frond's pinnae keep its rachis");
                            }
                    }
                }
                else
                {
                    // headed stems: at least 2 head rows at every level (GrassStrawHeadSegsOf)
                    Assert.GreaterOrEqual(GrassBladeCpu.StrawHeadSegsOf(low.pieces > 0 ? low.stem : lo, 0.9f), 2, n + ": low seed head rows");
                    Assert.GreaterOrEqual(GrassBladeCpu.StrawHeadSegsOf(fr.pieces > 0 ? fr.stem : far, 0.9f), 2, n + ": far seed head rows");
                    int room = GrassSystem.StrawPiecesOf(hi);
                    Assert.LessOrEqual(low.pieces, room, n + ": the low strip's pieces map onto the full strip's");
                    if (room == 0) Assert.AreEqual(0, low.pieces, n + ": plain stems carry no piece rows");
                    else Assert.Greater(low.pieces, 0, n + ": pendants stay at the low level");
                }

                if (s.shadowFullStrip)
                    Assert.AreEqual(1, GrassSystem.ShadowLevelOf(s), n + ": shadows from the low strip");
                else
                {
                    Assert.AreEqual(GrassSystem.FarLevel, GrassSystem.ShadowLevelOf(s), n);
                    Assert.LessOrEqual(far, GrassSystem.LowSegments + 1, n + ": about the old 3-segment caster (4: a 2-row seed head)");
                }

                float before = LabViewVertices(s, false), after = LabViewVertices(s, true);
                TestContext.WriteLine($"{n}: {GrassSystem.LevelVertices(s, 0)}/{GrassSystem.LevelVertices(s, 1)}/{GrassSystem.LevelVertices(s, 2)} vertices, lab view -{100f * (1f - after / before):F0} %");
                Assert.Less(after, 0.6f * before, n + ": at least 40 % fewer vertex invocations at the lab view");
            }

            // a 2-row seed head keeps the 4-row head's profile area and ends (ear and cylinder)
            foreach (float shape in new[] { 0f, 1f })
            {
                float a4 = 0f, a2 = 0f;
                for (int i = 0; i < 400; i++)
                {
                    float x = (i + 0.5f) / 400f;
                    a4 += GrassBladeCpu.StrawHeadNodeP(x, 4, shape) / 400f;
                    a2 += GrassBladeCpu.StrawHeadNodeP(x, 2, shape) / 400f;
                }
                Assert.AreEqual(a4, a2, 1e-3f, "head area kept, shape " + shape);
                Assert.AreEqual(GrassBladeCpu.StrawHeadNodeP(1f, 4, shape), GrassBladeCpu.StrawHeadNodeP(1f, 2, shape), 1e-6f);
                Assert.AreEqual(GrassBladeCpu.StrawHeadProfile(0.5f, shape), GrassBladeCpu.StrawHeadNodeP(0.5f, 4, shape), 1e-6f, "4 rows: the profile itself");
            }
        }

        // Bramble + clover plan Task 2 fix round 1: every kind of every shipped flower-variant layer (flowers, weeds), normal
        // and accent geometry, keeps at the far level a subset of its low level's lobes (a lobe low lacks would pop in at
        // the far switch: daisy, cornflower, dandelion, poppy and yarrow did, low 4 / far 3 lobes).
        [Test]
        public void Lod_FarLobesSubsetOfLow()
        {
            var main = Load<GrassSettings>(kMain);
            foreach (var s in new[] { main.flowerLayer, main.weedLayer })
            {
                Assert.IsNotNull(s);
                int lowRoom = GrassSystem.LowStrip(s).pieces, farRoom = GrassSystem.FarStrip(s).pieces;
                Assert.LessOrEqual(farRoom, lowRoom, s.name);
                for (int i = 0; i < s.TypeCount; i++)
                {
                    var t = s.TypeAt(i);
                    foreach (bool alt in new[] { false, true })
                    {
                        var lowSet = new HashSet<int>();
                        foreach (var (lobe, _) in GrassSystem.FlowerLodLobes(t, lowRoom, alt, out _)) lowSet.Add(lobe);
                        foreach (var (lobe, _) in GrassSystem.FlowerLodLobes(t, farRoom, alt, out _))
                            Assert.IsTrue(lowSet.Contains(lobe), $"{s.name} {t.name} ({t.flowerHead}) alt {alt}: far lobe {lobe} not in low");
                    }
                }
            }
        }

        // Vertex invocations of one layer over a quarter disc out to fadeEnd (relative units: ring area x the far thinning's
        // kept fraction x the strip's vertices; the pixel floor left out), with or without the meadow LOD levels (each
        // plant's switch dithered uniformly over lodDither, centred on the switch distance).
        static float LabViewVertices(GrassSettings s, bool lod)
        {
            float sum = 0f;
            float dither = Mathf.Max(s.lodDither, 1e-3f);
            for (float d = 0.05f; d < s.fadeEnd; d += 0.1f)
            {
                float keep = Mathf.Lerp(1f, 0.25f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(s.thinStart, s.fadeEnd, d)));
                float v = GrassSystem.LevelVertices(s, 0);
                if (lod)
                {
                    float full = Mathf.Clamp01((s.highLodDistance + 0.5f * dither - d) / dither);
                    float nearFar = Mathf.Clamp01((s.farLodDistance + 0.5f * dither - d) / dither);
                    v = full * v + (nearFar - full) * GrassSystem.LevelVertices(s, 1) + (1f - nearFar) * GrassSystem.LevelVertices(s, 2);
                }
                sum += d * keep * v;
            }
            return sum;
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
