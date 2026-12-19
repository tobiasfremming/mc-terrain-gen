using System;
using System.Collections.Generic;
using NUnit.Framework;
using TerrainGen.Editor;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Per-chunk biome materials plan, Task 3: the carrier materials that put each shipped style-mask
    // variant of SandTerrain into player builds, and the staleness check that guards them.
    // Nothing here renders, previews or selects a material: creating one and setting keywords
    // compiles nothing. The Carriers_* tests read the generated assets, so they fail until
    // Marching Cubes/Terrain/Build Style Variant Carriers has been run (Task 8).
    public class TerrainStyleVariantTests
    {
        const string kConfig = "Assets/TerrainGen/Config";

        static void Log(string s)
        {
            TestContext.WriteLine(s);
#if UNITY_5_3_OR_NEWER
            Debug.Log(s);
#endif
        }

        static List<uint> Shipped(BiomeDensityField w) =>
            BiomeStyleMask.ShippedMasks(BiomeStyleMask.UnionMask(BiomeStyleMaskParams.From(w, null)));

        // Config worlds that render with SandTerrain (planet worlds through their surface).
        static List<BiomeDensityField> SandWorlds()
        {
            var list = new List<BiomeDensityField>();
            foreach (var w in TerrainStyleVariantCarriers.ProjectWorlds(new[] { kConfig }))
                if (TerrainStyleVariantCarriers.UsesSandTerrain(w)) list.Add(w);
            return list;
        }

        // ---------------------------------------------------------------- pure (no assets)

        [Test]
        public void CarrierName_StylesInEnumOrder()
        {
            Assert.AreEqual("SandTerrain_SAND+CANYON", TerrainStyleVariantCarriers.CarrierName(0x03));
            Assert.AreEqual("SandTerrain_FROST+DOLOMITE", TerrainStyleVariantCarriers.CarrierName(0x18));
            Assert.AreEqual("SandTerrain_SULFUR", TerrainStyleVariantCarriers.CarrierName(0x100));
            Assert.AreEqual("SandTerrain_SAND+CANYON+FROST+DOLOMITE+MOUNTAIN+DESERTMTN",
                TerrainStyleVariantCarriers.CarrierName(0x7B));
            Assert.AreEqual(TerrainStyleVariantCarriers.Folder + "/SandTerrain_PEBBLE.mat",
                TerrainStyleVariantCarriers.CarrierPath(0x80));
            // every mask of the nine-style union gets its own name
            var names = new HashSet<string>();
            var all = BiomeStyleMask.ShippedMasks(0x1FFu);
            foreach (var m in all) Assert.IsTrue(names.Add(TerrainStyleVariantCarriers.CarrierName(m)), $"0x{m:X} name clash");
            Assert.AreEqual(9 + 36 + 1, all.Count);
        }

        [Test]
        public void MaskOfKeywords_RoundTripsEveryShippedMask()
        {
            foreach (var m in BiomeStyleMask.ShippedMasks(0x1FFu))
            {
                uint back = TerrainStyleVariantCarriers.MaskOfKeywords(BiomeStyleMask.Keywords(m), out var foreign);
                Assert.AreEqual(m, back, $"0x{m:X}");
                Assert.IsEmpty(foreign);
            }
            uint d = TerrainStyleVariantCarriers.MaskOfKeywords(new[] { "MC_STYLE_FROST", "MC_TERRAIN_TILE_DEBUG" }, out var f);
            Assert.AreEqual(0x08u, d);
            CollectionAssert.AreEqual(new[] { "MC_TERRAIN_TILE_DEBUG" }, f);
        }

        [Test]
        public void StaleReason_ListsMissingExtraAndKeywordless()
        {
            var sandFrost = BiomeStyleMask.ShippedMasks(0x09u);       // 0x01, 0x08, 0x09
            CollectionAssert.AreEqual(new uint[] { 0x01, 0x08, 0x09 }, sandFrost);
            Assert.IsNull(TerrainStyleVariantCarriers.StaleReason(sandFrost, new uint[] { 0x09, 0x01, 0x08 }));

            var plusCanyon = BiomeStyleMask.ShippedMasks(0x0Bu);      // + 0x02, 0x03, 0x0A, 0x0B
            string why = TerrainStyleVariantCarriers.StaleReason(plusCanyon, sandFrost);
            Assert.IsNotNull(why);
            StringAssert.Contains("4 of 7 carriers missing", why);
            StringAssert.Contains("SandTerrain_SAND+CANYON", why);
            StringAssert.Contains("SandTerrain_CANYON+FROST", why);
            StringAssert.Contains("SandTerrain_SAND+CANYON+FROST", why);

            string extra = TerrainStyleVariantCarriers.StaleReason(sandFrost, new uint[] { 0x01, 0x08, 0x09, 0x00, 0x02 });
            StringAssert.Contains("keyword-less", extra);
            StringAssert.Contains("SandTerrain_CANYON", extra);

            string dup = TerrainStyleVariantCarriers.StaleReason(sandFrost, new uint[] { 0x01, 0x08, 0x09, 0x08 });
            StringAssert.Contains("duplicated SandTerrain_FROST", dup);
        }

        [Test]
        public void CarrierKeywords_FollowTheTerrainMaterialsOwnKeywords()
        {
            const string dbg = "MC_TERRAIN_TILE_DEBUG";
            var none = new string[0];
            var withDbg = new[] { "MC_STYLE_SAND", dbg };          // a terrainMaterial: style keywords are not base
            CollectionAssert.AreEqual(new[] { dbg }, TerrainStyleVariantCarriers.BaseKeywords(withDbg));
            CollectionAssert.AreEqual(new[] { "MC_STYLE_CANYON", "MC_STYLE_SAND", dbg },
                TerrainStyleVariantCarriers.CarrierKeywords(0x03, withDbg));

            // names: unchanged without base keywords, suffixed with them (no collision with the shared ones)
            Assert.AreEqual(TerrainStyleVariantCarriers.CarrierName(0x03), TerrainStyleVariantCarriers.CarrierName(0x03, none));
            Assert.AreEqual("SandTerrain_SAND+CANYON__" + dbg, TerrainStyleVariantCarriers.CarrierName(0x03, withDbg));
            Assert.AreEqual(TerrainStyleVariantCarriers.Folder + "/SandTerrain_SAND+CANYON__" + dbg + ".mat",
                TerrainStyleVariantCarriers.CarrierPath(0x03, withDbg));

            // plain carrier, plain terrainMaterial: fine
            Assert.IsNull(TerrainStyleVariantCarriers.CarrierKeywordProblem(new[] { "MC_STYLE_SAND", "MC_STYLE_CANYON" }, none, out uint m));
            Assert.AreEqual(0x03u, m);
            // terrainMaterial enables a non-style keyword the carrier lacks: the runtime variant is uncarried
            string lacks = TerrainStyleVariantCarriers.CarrierKeywordProblem(new[] { "MC_STYLE_SAND" }, withDbg, out m);
            StringAssert.Contains("lacks the terrainMaterial's keywords (" + dbg + ")", lacks);
            Assert.AreEqual(0x01u, m);
            // carrier has one the terrainMaterial does not
            string extra = TerrainStyleVariantCarriers.CarrierKeywordProblem(new[] { "MC_STYLE_SAND", dbg }, none, out m);
            StringAssert.Contains("non-style keywords the terrainMaterial lacks (" + dbg + ")", extra);
            // both carry it: fine
            Assert.IsNull(TerrainStyleVariantCarriers.CarrierKeywordProblem(TerrainStyleVariantCarriers.CarrierKeywords(0x08, withDbg), withDbg, out m));
            Assert.AreEqual(0x08u, m);
        }

        [Test]
        public void ShaderStyleKeywords_MustMatchStyleKeywords()
        {
            var declared = new List<string>(BiomeStyleMask.StyleKeywords) { "MC_TERRAIN_TILE_DEBUG", "_SHADOWS_SOFT" };
            Assert.IsNull(TerrainStyleVariantCarriers.ShaderStyleKeywordProblem(declared));
            var lessOne = new List<string>(declared); lessOne.Remove("MC_STYLE_PEBBLE");
            StringAssert.Contains("does not declare MC_STYLE_PEBBLE", TerrainStyleVariantCarriers.ShaderStyleKeywordProblem(lessOne));
            var plusOne = new List<string>(declared) { "MC_STYLE_LAVA" };
            StringAssert.Contains("MC_STYLE_LAVA, unknown", TerrainStyleVariantCarriers.ShaderStyleKeywordProblem(plusOne));
        }

        // ---------------------------------------------------------------- Editor (assets)

        [Test]
        public void Carriers_CoverShippedMasks_EveryWorld()
        {
            var worlds = SandWorlds();
            Assert.Greater(worlds.Count, 0, "no SandTerrain world under " + kConfig);
            var fails = new List<string>();
            foreach (var w in worlds)
            {
                var expected = new HashSet<uint>(Shipped(w));
                var have = new HashSet<uint>();
                foreach (var c in w.styleVariantCarriers ?? Array.Empty<Material>())
                    if (c != null) have.Add(TerrainStyleVariantCarriers.MaskOfKeywords(c.shaderKeywords, out _));
                if (!have.SetEquals(expected))
                    fails.Add($"{AssetDatabase.GetAssetPath(w)}: {have.Count} carrier masks, expected {expected.Count}");
                else
                    Log($"[StyleVariants] {AssetDatabase.GetAssetPath(w)}: {expected.Count} carriers ok");
            }
            Assert.IsEmpty(fails, string.Join("\n", fails));
        }

        [Test]
        public void Carriers_ShaderAndKeywordsOnly()
        {
            // (mask, base keywords) per carrier path; plain worlds share their carriers
            var carriers = new SortedDictionary<string, (uint mask, List<string> baseKw)>(StringComparer.Ordinal);
            foreach (var w in SandWorlds())
            {
                var baseKw = TerrainStyleVariantCarriers.BaseKeywords(w);
                foreach (var m in Shipped(w)) carriers[TerrainStyleVariantCarriers.CarrierPath(m, baseKw)] = (m, baseKw);
            }
            Assert.Greater(carriers.Count, 0);
            var fails = new List<string>();
            foreach (var kv in carriers)
            {
                string path = kv.Key;
                uint m = kv.Value.mask;
                var mat = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (mat == null) { fails.Add(path + ": missing"); continue; }
                if (mat.shader == null || mat.shader.name != TerrainStyleVariantCarriers.ShaderName)
                    fails.Add($"{path}: shader {(mat.shader != null ? mat.shader.name : "none")}");
                var have = new SortedSet<string>(mat.shaderKeywords ?? Array.Empty<string>());
                var want = new SortedSet<string>(TerrainStyleVariantCarriers.CarrierKeywords(m, kv.Value.baseKw));
                if (!have.SetEquals(want))
                    fails.Add($"{path}: keywords [{string.Join(" ", have)}], expected [{string.Join(" ", want)}]");
            }
            Assert.IsEmpty(fails, string.Join("\n", fails));
        }

        [Test]
        public void Carriers_BuildSceneWorlds_AreDependencies()
        {
            int scenes = 0, worlds = 0, carriers = 0;
            var fails = new List<string>();
            foreach (var s in EditorBuildSettings.scenes)
            {
                if (!s.enabled || string.IsNullOrEmpty(s.path)) continue;
                scenes++;
                var deps = new HashSet<string>(AssetDatabase.GetDependencies(s.path, true));
                foreach (var dep in deps)
                {
                    var t = AssetDatabase.GetMainAssetTypeAtPath(dep);
                    if (t == null || !typeof(BiomeDensityField).IsAssignableFrom(t)) continue;
                    var w = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(dep);
                    if (!TerrainStyleVariantCarriers.UsesSandTerrain(w)) continue;
                    worlds++;
                    var expected = TerrainStyleVariantCarriers.ExpectedMasks(w);
                    var baseKw = TerrainStyleVariantCarriers.BaseKeywords(w);
                    foreach (var m in expected)
                    {
                        carriers++;
                        string p = TerrainStyleVariantCarriers.CarrierPath(m, baseKw);
                        if (!deps.Contains(p)) fails.Add($"{s.path} -> {dep}: {p} not a dependency");
                    }
                    Log($"[StyleVariants] {s.path} -> {dep}: {expected.Count} carriers");
                }
            }
            Assert.Greater(scenes, 0, "no enabled build scene");
            Assert.Greater(worlds, 0, "no SandTerrain world in the build scenes' dependencies");
            Assert.IsEmpty(fails, $"{fails.Count} of {carriers} carriers missing:\n" + string.Join("\n", fails));
        }

        [Test]
        public void IsFresh_DetectsAStyleChange()
        {
            var shader = Shader.Find(TerrainStyleVariantCarriers.ShaderName);
            Assert.IsNotNull(shader, TerrainStyleVariantCarriers.ShaderName);
            var made = new List<UnityEngine.Object>();
            T Make<T>(T o) where T : UnityEngine.Object { made.Add(o); return o; }
            Biome MakeBiome(Biome.SurfaceStyle s)
            {
                var b = Make(ScriptableObject.CreateInstance<Biome>());
                b.surfaceStyle = s;
                b.bias = 0.4f;
                return b;
            }
            try
            {
                var world = Make(ScriptableObject.CreateInstance<BiomeDensityField>());
                world.seed = 99; world.regionScale = 1000f; world.sharpness = 150f;
                world.terrainMaterial = Make(new Material(shader));
                world.biomes = new[] { MakeBiome(Biome.SurfaceStyle.Sand), MakeBiome(Biome.SurfaceStyle.Frost) };

                var masks = TerrainStyleVariantCarriers.ExpectedMasks(world);
                CollectionAssert.AreEqual(new uint[] { 0x01, 0x08, 0x09 }, masks);
                var carriers = new Material[masks.Count];
                for (int i = 0; i < masks.Count; i++)
                {
                    carriers[i] = Make(new Material(shader));
                    TerrainStyleVariantCarriers.ApplyKeywords(carriers[i], masks[i]);
                }
                world.styleVariantCarriers = carriers;
                Assert.IsTrue(TerrainStyleVariantCarriers.IsFresh(world, out string why), why);

                world.biomes = new[] { world.biomes[0], world.biomes[1], MakeBiome(Biome.SurfaceStyle.Canyon) };
                Assert.IsFalse(TerrainStyleVariantCarriers.IsFresh(world, out why), "Canyon added, still fresh");
                StringAssert.Contains("SandTerrain_SAND+CANYON", why);
                Log("[StyleVariants] stale after adding Canyon: " + why);

                // a keyword-less carrier is stale, never "close enough"
                world.biomes = new[] { world.biomes[0], world.biomes[1] };
                TerrainStyleVariantCarriers.ApplyKeywords(carriers[2], 0u);
                Assert.IsFalse(TerrainStyleVariantCarriers.IsFresh(world, out why));
                StringAssert.Contains("keyword-less", why);
                TerrainStyleVariantCarriers.ApplyKeywords(carriers[2], 0x09u);
                Assert.IsTrue(TerrainStyleVariantCarriers.IsFresh(world, out why), why);

                // the terrainMaterial enables a non-style keyword: plain carriers no longer match the runtime
                // copies; carriers built with it (as BuildAll does) do
                world.terrainMaterial.EnableKeyword("MC_TERRAIN_TILE_DEBUG");
                Assert.IsFalse(TerrainStyleVariantCarriers.IsFresh(world, out why));
                StringAssert.Contains("lacks the terrainMaterial's keywords (MC_TERRAIN_TILE_DEBUG)", why);
                var baseKw = TerrainStyleVariantCarriers.BaseKeywords(world);
                for (int i = 0; i < masks.Count; i++) TerrainStyleVariantCarriers.ApplyKeywords(carriers[i], masks[i], baseKw);
                Assert.IsTrue(TerrainStyleVariantCarriers.IsFresh(world, out why), why);
            }
            finally
            {
                foreach (var o in made) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            }
        }
    }
}
