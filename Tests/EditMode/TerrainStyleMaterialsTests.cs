using UnityEditor;
using System;
using System.Collections.Generic;
using NUnit.Framework;
using TerrainGen.Editor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 4 of the per-chunk biome materials plan: the runtime material cache
    // (TerrainStyleMaterials) and MCChunkManager.StyleMaterialFor. Nothing here
    // renders: materials are created and keyed, never drawn or previewed, so
    // no SandTerrain variant compiles. The pure tests at the bottom also run
    // offline.
    public class TerrainStyleMaterialsTests
    {
        const string kShader = "MarchingCubes/Sand Terrain";
        const uint kUnion = 0x7Bu; // BiomeWorld: Sand, Canyon, Frost, Dolomite, Mountain, DesertMountain
        const string kBaseKeyword = "MC_TERRAIN_TILE_DEBUG"; // a non-style keyword the copies must keep

        readonly List<UnityEngine.Object> _made = new();
        readonly List<TerrainStyleMaterials> _caches = new();

        [TearDown]
        public void TearDown()
        {
            foreach (var c in _caches) c.Dispose();
            _caches.Clear();
            foreach (var o in _made)
            {
                if (o == null) continue;
                if (o is GameObject go && go.TryGetComponent<MeshFilter>(out var mf) && mf.sharedMesh != null)
                    UnityEngine.Object.DestroyImmediate(mf.sharedMesh); // the chunk's render mesh (no OnDestroy in edit mode)
                UnityEngine.Object.DestroyImmediate(o);
            }
            _made.Clear();
        }

        // The manager's runtime copy, as WriteBiomeMaterialProps leaves it: the
        // world's union style keywords, plus whatever else terrainMaterial enables.
        Material NewSource(bool withBaseKeyword = false)
        {
            var shader = Shader.Find(kShader);
            Assert.IsNotNull(shader, kShader);
            var m = new Material(shader) { name = "StyleMatTestSource", hideFlags = HideFlags.DontSave };
            _made.Add(m);
            TerrainStyleMaterials.SetStyleKeywords(kUnion, (kw, on) => { if (on) m.EnableKeyword(kw); else m.DisableKeyword(kw); });
            if (withBaseKeyword) m.EnableKeyword(kBaseKeyword);
            return m;
        }

        TerrainStyleMaterials NewCache(Material source)
        {
            var c = new TerrainStyleMaterials(source, kUnion);
            _caches.Add(c);
            return c;
        }

        static void AssertStyleKeywords(Material m, uint mask, string what)
        {
            var kws = BiomeStyleMask.StyleKeywords;
            for (int s = 0; s < kws.Length; s++)
                Assert.AreEqual((mask & (1u << s)) != 0u, m.IsKeywordEnabled(kws[s]), $"{what}: {kws[s]}");
        }

        [Test]
        public void Get_SameShippedMask_SameInstance()
        {
            var c = NewCache(NewSource());
            var sand = c.Get(0x01u);
            Assert.AreSame(sand, c.Get(0x01u), "0x01 twice");
            Assert.AreNotSame(sand, c.Get(0x03u), "Sand vs Sand+Canyon");
            var union = c.Get(kUnion);
            Assert.AreSame(union, c.Get(0x0Bu), "0x0B (3 styles) rounds up to the union");
            Assert.AreSame(union, c.Get(0x13u), "0x13 (3 styles) rounds up to the union");
            Assert.AreSame(union, c.Get(0u), "0 is the union");
            Assert.AreSame(union, c.Get(0x04u), "a style outside the union (Alien) is the union");
            Assert.AreEqual(3, c.Count, "Sand, Sand+Canyon, union");
        }

        [Test]
        public void Get_KeywordsEqualShippedMask()
        {
            var src = NewSource(withBaseKeyword: true);
            var c = NewCache(src);
            var baseKw = TerrainStyleVariantCarriers.BaseKeywords(src.shaderKeywords);
            CollectionAssert.AreEqual(new[] { kBaseKeyword }, baseKw, "base keywords of the source");
            foreach (uint mask in BiomeStyleMask.ShippedMasks(kUnion))
            {
                var m = c.Get(mask);
                AssertStyleKeywords(m, mask, $"0x{mask:X3}");
                Assert.IsTrue(m.IsKeywordEnabled(kBaseKeyword), $"0x{mask:X3} keeps {kBaseKeyword}");
                var have = new SortedSet<string>(m.shaderKeywords, StringComparer.Ordinal);
                CollectionAssert.AreEqual(TerrainStyleVariantCarriers.CarrierKeywords(mask, baseKw), have,
                    $"0x{mask:X3}: the runtime keyword set is the build carrier's");
            }
            Assert.AreEqual(BiomeStyleMask.ShippedMasks(kUnion).Count, c.Count);
        }

        [Test]
        public void SyncFromSource_CopiesPropsKeepsKeywords()
        {
            var src = NewSource();
            var c = NewCache(src);
            var a = c.Get(0x01u);
            var b = c.Get(0x30u); // Dolomite + Mountain
            src.SetFloat("_TexScale", 7f);
            c.SyncFromSource();
            Assert.AreEqual(7f, a.GetFloat("_TexScale"), 0f, "Sand");
            Assert.AreEqual(7f, b.GetFloat("_TexScale"), 0f, "Dolomite+Mountain");
            AssertStyleKeywords(a, 0x01u, "Sand after sync");
            AssertStyleKeywords(b, 0x30u, "Dolomite+Mountain after sync");
            AssertStyleKeywords(src, kUnion, "the source is untouched");
        }

        // A manager holding the state RefreshTerrainMaterial would build. No
        // world, no chunks: AddComponent in edit mode runs no OnEnable.
        MCChunkManager NewManager(MCChunkManager.StyleMaterialMode mode, int version, out Material union, out TerrainStyleMaterials cache)
        {
            var go = new GameObject("StyleMatTestManager") { hideFlags = HideFlags.HideAndDontSave };
            _made.Add(go);
            var mgr = go.AddComponent<MCChunkManager>();
            mgr.editorStyleMaterials = mode;
            mgr.styleMaterials = mode;
            union = NewSource();
            cache = NewCache(union);
            mgr.SetStyleMaterialsForTest(union, cache, version);
            return mgr;
        }

        [Test]
        public void StyleMaterialFor_StaleVersion_ReturnsUnion()
        {
            var mgr = NewManager(MCChunkManager.StyleMaterialMode.PerChunk, 5, out var union, out var cache);
            Assert.AreSame(union, mgr.StyleMaterialFor(0x01u, 4), "older version");
            Assert.AreSame(union, mgr.StyleMaterialFor(0x01u, -1), "never computed");
            var own = mgr.StyleMaterialFor(0x01u, 5);
            Assert.AreNotSame(union, own, "current version: its own material");
            Assert.AreSame(cache.Get(0x01u), own);
            AssertStyleKeywords(own, 0x01u, "Sand chunk");
        }

        [Test]
        public void PulledMaterialFor_ShippedMask_OwnPulledCopy()
        {
            var mgr = NewManager(MCChunkManager.StyleMaterialMode.PerChunk, 5, out var union, out _);
            Assert.AreEqual(0u, mgr.ShippedStyleMaskFor(0x01u, 4), "stale: union");
            Assert.AreEqual(0u, mgr.ShippedStyleMaskFor(0u, 5), "empty: union");
            Assert.AreEqual(0u, mgr.ShippedStyleMaskFor(kUnion, 5), "the union itself");
            Assert.AreEqual(0x01u, mgr.ShippedStyleMaskFor(0x01u, 5));

            var pulledUnion = mgr.PulledMaterialFor(0u);
            var own = mgr.PulledMaterialFor(0x01u);
            _made.Add(pulledUnion);
            _made.Add(own);
            Assert.AreNotSame(union, pulledUnion);
            Assert.AreNotSame(pulledUnion, own);
            Assert.AreSame(own, mgr.PulledMaterialFor(0x01u), "cached");
            AssertStyleKeywords(own, 0x01u, "pulled Sand chunk");
            Assert.IsTrue(pulledUnion.IsKeywordEnabled("MC_TERRAIN_PULLED"), "union pulls");
            Assert.IsTrue(own.IsKeywordEnabled("MC_TERRAIN_PULLED"), "the copy pulls too");
        }

        // A player has no AssetDatabase fallback: the build fills the mask
        // compute in, or every GPU-meshed chunk would ship with the union.
        [Test]
        public void BuildWiring_FillsTheMaskCompute_OnlyWhereItIsUsed()
        {
            var go = new GameObject("BuildWiringTestManager") { hideFlags = HideFlags.HideAndDontSave };
            _made.Add(go);
            var mgr = go.AddComponent<MCChunkManager>();
            mgr.styleMaterials = MCChunkManager.StyleMaterialMode.PerChunk;
            mgr.vertexPulling = false;
            mgr.meshCompute = null;
            mgr.styleMaskCompute = null;
            mgr.arenaCompute = null;
            Assert.IsFalse(TerrainComputeBuildWiring.Assign(mgr), "no GPU meshing: nothing to fill");
            Assert.IsNull(mgr.styleMaskCompute);

            mgr.meshCompute = AssetDatabase.LoadAssetAtPath<ComputeShader>(MCChunkManager.StyleMaskComputePath); // any: only its presence counts
            Assert.IsNotNull(mgr.meshCompute);
            Assert.IsTrue(TerrainComputeBuildWiring.Assign(mgr));
            Assert.AreEqual(MCChunkManager.StyleMaskComputePath, AssetDatabase.GetAssetPath(mgr.styleMaskCompute));
            Assert.IsNull(mgr.arenaCompute, "pulling off");
            Assert.IsFalse(TerrainComputeBuildWiring.Assign(mgr), "already filled");
        }

        [Test]
        public void StyleMaterialFor_Zero_ReturnsUnion()
        {
            var mgr = NewManager(MCChunkManager.StyleMaterialMode.PerChunk, 5, out var union, out var cache);
            Assert.AreSame(union, mgr.StyleMaterialFor(0u, 5), "mask 0");
            Assert.AreSame(union, mgr.StyleMaterialFor(0x0Bu, 5), "3 styles ship as the union");
            Assert.AreSame(union, mgr.StyleMaterialFor(kUnion, 5), "the union mask itself");
            Assert.AreEqual(0, cache.Count, "no copy of the union is made");
        }

        [Test]
        public void StyleMaterialFor_WorldUnionMode_ReturnsUnion()
        {
            var mgr = NewManager(MCChunkManager.StyleMaterialMode.WorldUnion, 5, out var union, out var cache);
            Assert.AreSame(union, mgr.StyleMaterialFor(0x01u, 5));
            Assert.AreSame(union, mgr.StyleMaterialFor(0x03u, 5));
            Assert.AreEqual(0, cache.Count, "WorldUnion creates no per-chunk material");
        }

        // ---- one union (fix round 1): an empty slot shades as Sand, so the
        // runtime union material and the build carriers both count it.

        // Canyon, an empty slot, Frost: Canyon | Sand | Frost. The old runtime
        // union skipped the empty slot (0x0A) and was then no carrier.
        public const uint kEmptySlotUnion = 0x0Bu;

        // Shared with the offline harness, which builds the world without Unity.
        public static void AssertUnionsAgree(BiomeDensityField w, uint runtimeUnion, IList<uint> carrierMasks)
        {
            uint taskOne = BiomeStyleMask.UnionMask(BiomeStyleMaskParams.From(w, null));
            Assert.AreEqual(kEmptySlotUnion, taskOne, "BiomeStyleMask.UnionMask counts the empty slot as Sand");
            Assert.AreEqual(taskOne, TerrainStyleMaterials.WorldUnion(w), "TerrainStyleMaterials.WorldUnion");
            Assert.AreEqual(taskOne, runtimeUnion, "the runtime union material's styles");
            Assert.IsTrue(carrierMasks.Contains(runtimeUnion), "the runtime union is a build carrier");
            Assert.AreEqual(runtimeUnion, carrierMasks[carrierMasks.Count - 1], "and the carriers' largest mask");
        }

        [Test]
        public void RuntimeUnion_EmptySlotIsSand_SameAsCarriers()
        {
            var w = ScriptableObject.CreateInstance<BiomeDensityField>();
            _made.Add(w);
            Biome B(Biome.SurfaceStyle s)
            {
                var b = ScriptableObject.CreateInstance<Biome>();
                _made.Add(b);
                b.surfaceStyle = s;
                return b;
            }
            w.biomes = new[] { B(Biome.SurfaceStyle.Canyon), null, B(Biome.SurfaceStyle.Frost) };
            w.terrainMaterial = NewSource(); // a SandTerrain world, so the carriers apply
            AssertUnionsAgree(w, MCChunkManager.ApplyStyleKeywords(null, w), TerrainStyleVariantCarriers.ExpectedMasks(w));
        }

        // ---- the chunk carries its drawn mesh's mask (fix round 1, review minor 3).
        // MarchingChunkStagingTests' pattern: CPU packed data, nothing renders.

        static ChunkMeshJob Triangle(float x, uint mask, int version)
        {
            var j = new ChunkMeshJob
            {
                vertexCount = 3,
                indexCount = 3,
                packedVerts = new ChunkMeshJob.PackedVertex[3],
                packedIndices = new[] { 0, 1, 2 },
                bounds = new Bounds(new Vector3(x + 0.5f, 0f, 0.5f), new Vector3(1f, 0f, 1f)),
                styleMask = mask,
                styleParamsVersion = version,
            };
            var p = new[] { new Vector3(x, 0, 0), new Vector3(x, 0, 1), new Vector3(x + 1, 0, 0) };
            for (int i = 0; i < 3; i++)
                j.packedVerts[i] = new ChunkMeshJob.PackedVertex { position = p[i], normal = Vector3.up, color = Color.white };
            return j;
        }

        MarchingChunk NewChunk(bool collider)
        {
            var go = new GameObject("StyleMaskPairingChunk", typeof(MeshFilter), typeof(MeshRenderer)) { hideFlags = HideFlags.HideAndDontSave };
            _made.Add(go);
            var c = go.AddComponent<MarchingChunk>();
            c.generateCollider = collider;
            return c;
        }

        static void AssertPair(MarchingChunk c, uint mask, int version, string what)
        {
            Assert.AreEqual(mask, c.StyleMask, what + ": mask");
            Assert.AreEqual(version, c.StyleMaskVersion, what + ": version");
        }

        [Test]
        public void ChunkStyleMask_TravelsWithItsMesh()
        {
            var c = NewChunk(collider: false);
            AssertPair(c, 0u, -1, "fresh");
            Assert.IsTrue(c.ApplyBuild(Triangle(0f, 0x01u, 4)));
            AssertPair(c, 0x01u, 4, "applied");

            Assert.IsTrue(c.StageBuild(Triangle(5f, 0x03u, 5)));
            AssertPair(c, 0x01u, 4, "staging leaves the drawn mesh's mask");
            Assert.IsTrue(c.CommitStaged());
            AssertPair(c, 0x03u, 5, "the commit moves the staged mask with the mesh");

            Assert.IsTrue(c.StageBuild(Triangle(9f, 0x10u, 6)));
            c.DropStaged();
            Assert.IsFalse(c.CommitStaged());
            AssertPair(c, 0x03u, 5, "a dropped stage leaves nothing behind");

            var nan = Triangle(0f, 0x20u, 7);
            nan.bounds = new Bounds(new Vector3(float.NaN, 0f, 0f), Vector3.one);
            Assert.IsFalse(c.StageBuild(nan));
            Assert.IsFalse(c.ApplyBuild(nan));
            AssertPair(c, 0x03u, 5, "a rejected build changes neither mesh nor mask");

            var lod0 = NewChunk(collider: true);
            var j = Triangle(0f, 0x30u, 8);
            j.refreshCollider = false; // keep PhysX out of it
            Assert.IsTrue(lod0.ApplyBuild(j));
            AssertPair(lod0, 0x30u, 8, "the in-place (collider) path");
        }

        // ---- pure (no Unity objects; also run by the offline harness)

        // The keyword set a cached material ends with, modelled on a set: the
        // source's keywords (base + the union's styles, as the runtime copy has
        // them), then SetStyleKeywords of the shipped mask. Must equal Task 3's
        // carrier keywords for every chunk mask, so a player build has the variant.
        [Test]
        public void SetStyleKeywords_GivesCarrierKeywords_EveryChunkMask()
        {
            var baseKw = new List<string> { kBaseKeyword };
            int checkedMasks = 0;
            for (uint chunk = 0u; chunk < 0x200u; chunk++)
            {
                uint shipped = BiomeStyleMask.ShippedMask(chunk, kUnion);
                var set = new SortedSet<string>(baseKw, StringComparer.Ordinal);
                foreach (var kw in BiomeStyleMask.Keywords(kUnion)) set.Add(kw);
                int calls = 0;
                TerrainStyleMaterials.SetStyleKeywords(shipped, (kw, on) => { calls++; if (on) set.Add(kw); else set.Remove(kw); });
                Assert.AreEqual(BiomeStyleMask.StyleKeywords.Length, calls, "every style keyword is set, once");
                CollectionAssert.AreEqual(TerrainStyleVariantCarriers.CarrierKeywords(shipped, baseKw), set, $"chunk 0x{chunk:X3}");
                Assert.IsTrue(BiomeStyleMask.ShippedMasks(kUnion).Contains(shipped), $"0x{shipped:X3} has a carrier");
                checkedMasks++;
            }
            Assert.AreEqual(512, checkedMasks);
        }

        [Test]
        public void MaskIsCurrent_ZeroOrStaleIsNot()
        {
            Assert.IsTrue(TerrainStyleMaterials.MaskIsCurrent(0x01u, 3, 3));
            Assert.IsFalse(TerrainStyleMaterials.MaskIsCurrent(0u, 3, 3), "mask 0");
            Assert.IsFalse(TerrainStyleMaterials.MaskIsCurrent(0x01u, 2, 3), "older version");
            Assert.IsFalse(TerrainStyleMaterials.MaskIsCurrent(0x01u, -1, 0), "a fresh chunk");
            Assert.AreEqual("SAND+CANYON", TerrainStyleMaterials.MaskName(0x03u));
            Assert.AreEqual("NONE", TerrainStyleMaterials.MaskName(0u));
        }
    }
}
