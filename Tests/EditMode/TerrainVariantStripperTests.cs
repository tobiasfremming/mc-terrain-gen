using System.Collections.Generic;
using NUnit.Framework;
using TerrainGen.Editor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Perf plan Task 10: the pure strip policy (no build needed). FOG_* is dynamic_branch since Task 12, so
    // it is no longer an axis and never decides. UNRUN until the Editor is idle (compile_check only).
    public class TerrainVariantStripperTests
    {
        static readonly TerrainRenderFacts Project = new TerrainRenderFacts(true, false, false, true);

        static IEnumerable<string[]> ForwardLitProduct()
        {
            foreach (var sh in new[] { "", "_MAIN_LIGHT_SHADOWS", "_MAIN_LIGHT_SHADOWS_CASCADE", "_MAIN_LIGHT_SHADOWS_SCREEN" })
            foreach (var soft in new[] { "", "_SHADOWS_SOFT" })
            foreach (var cl in new[] { "", "_CLUSTER_LIGHT_LOOP" })
            {
                var l = new List<string>();
                if (sh != "") l.Add(sh);
                if (soft != "") l.Add(soft);
                if (cl != "") l.Add(cl);
                yield return l.ToArray();
            }
        }

        [Test]
        public void Facts_FromProject_MatchSettingsAssets()
        {
            var f = TerrainRenderFacts.FromProject();
            Assert.IsTrue(f.allForwardPlus);
            Assert.IsFalse(f.anyDeferred);
            Assert.IsFalse(f.anyScreenSpaceShadows);
            Assert.IsTrue(f.anySoftShadows);
        }

        [Test]
        public void Policy_ForwardLit_KeepsSixOfSixteen()
        {
            var kept = new List<string>();
            int total = 0;
            foreach (var k in ForwardLitProduct())
            {
                total++;
                if (!TerrainVariantPolicy.ShouldStrip("ForwardLit", k, Project)) kept.Add(string.Join(" ", k));
            }
            Assert.AreEqual(16, total);
            CollectionAssert.AreEquivalent(new[]
            {
                "_CLUSTER_LIGHT_LOOP", "_SHADOWS_SOFT _CLUSTER_LIGHT_LOOP",
                "_MAIN_LIGHT_SHADOWS _CLUSTER_LIGHT_LOOP", "_MAIN_LIGHT_SHADOWS _SHADOWS_SOFT _CLUSTER_LIGHT_LOOP",
                "_MAIN_LIGHT_SHADOWS_CASCADE _CLUSTER_LIGHT_LOOP", "_MAIN_LIGHT_SHADOWS_CASCADE _SHADOWS_SOFT _CLUSTER_LIGHT_LOOP",
            }, kept);
        }

        [Test]
        public void Policy_DepthNormals_KeepsOneOfTwo()
        {
            Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("DepthNormals", new string[0], Project));
            Assert.IsTrue(TerrainVariantPolicy.ShouldStrip("DepthNormals", new[] { "_GBUFFER_NORMALS_OCT" }, Project));
        }

        [Test]
        public void Policy_NeverStripsAKeptGroupValue()
        {
            var ss = new TerrainRenderFacts(true, false, true, true);
            Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("ForwardLit", new[] { "_MAIN_LIGHT_SHADOWS_SCREEN", "_CLUSTER_LIGHT_LOOP" }, ss));
            var notFp = new TerrainRenderFacts(false, false, false, true);
            Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("ForwardLit", new string[0], notFp));
            var hard = new TerrainRenderFacts(true, false, false, false);
            Assert.IsTrue(TerrainVariantPolicy.ShouldStrip("ForwardLit", new[] { "_SHADOWS_SOFT", "_CLUSTER_LIGHT_LOOP" }, hard));
            var def = new TerrainRenderFacts(true, true, false, true);
            Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("DepthNormals", new[] { "_GBUFFER_NORMALS_OCT" }, def));
            Assert.IsFalse(TerrainRenderFacts.Conservative.allForwardPlus);
            foreach (var k in ForwardLitProduct())
                Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("ForwardLit", k, TerrainRenderFacts.Conservative));
        }

        [Test]
        public void Policy_StyleFogInstancingTileDebug_AndOtherPasses_NeverDecide()
        {
            var extras = new[] { "MC_STYLE_SAND", "MC_STYLE_SULFUR", "FOG_LINEAR", "FOG_EXP", "FOG_EXP2", "INSTANCING_ON", "MC_TERRAIN_TILE_DEBUG" };
            foreach (var k in ForwardLitProduct())
            {
                bool bare = TerrainVariantPolicy.ShouldStrip("ForwardLit", k, Project);
                var withExtras = new List<string>(k); withExtras.AddRange(extras);
                Assert.AreEqual(bare, TerrainVariantPolicy.ShouldStrip("ForwardLit", withExtras, Project));
            }
            // the all-modules fallback (no style keywords) in its lit configurations is kept
            Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("ForwardLit", new[] { "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT", "_CLUSTER_LIGHT_LOOP" }, Project));
            foreach (var pass in new[] { "ShadowCaster", "DepthOnly", "Meta" })
                Assert.IsFalse(TerrainVariantPolicy.ShouldStrip(pass, new[] { "_SHADOWS_SOFT", "_MAIN_LIGHT_SHADOWS_SCREEN" }, Project));
        }

        // Drift guard: the policy's keyword names must appear in a multi_compile pragma of each shader's source
        // (Shader.keywordSpace holds local keywords only, and these are global multi_compile keywords).
        [Test]
        public void Policy_GroupsMatchShaderDeclarations()
        {
            var names = new[] { TerrainVariantPolicy.ShadowsScreen, TerrainVariantPolicy.ShadowsSoft, TerrainVariantPolicy.ClusterLoop, TerrainVariantPolicy.GBufferNormalsOct };
            foreach (var n in TerrainVariantPolicy.ShaderNames)
            {
                var sh = Shader.Find(n);
                Assert.IsNotNull(sh, n);
                string path = UnityEditor.AssetDatabase.GetAssetPath(sh);
                Assert.IsFalse(string.IsNullOrEmpty(path), n + " has no asset path");
                var pragmas = new List<string>();
                foreach (var line in System.IO.File.ReadAllLines(path))
                {
                    string t = line.Trim();
                    if (t.StartsWith("#pragma multi_compile") || t.StartsWith("#pragma shader_feature")) pragmas.Add(t);
                }
                foreach (var k in names)
                    Assert.IsTrue(pragmas.Exists(p => System.Array.IndexOf(p.Split(new[] { ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries), k) >= 0),
                        n + " has no multi_compile pragma declaring " + k);
            }
        }

        // Per-chunk biome materials Task 5. MC_STYLE_* are local keywords: StyleMaskOf reads them by shader.
        [Test]
        public void Policy_StyleMaskOf_ReadsLocalKeywords()
        {
            var sh = Shader.Find("MarchingCubes/Sand Terrain");
            Assert.IsNotNull(sh);
            var set = new UnityEngine.Rendering.ShaderKeywordSet();
            set.Enable(new UnityEngine.Rendering.ShaderKeyword(sh, "MC_STYLE_SAND"));
            set.Enable(new UnityEngine.Rendering.ShaderKeyword(sh, "MC_STYLE_FROST"));
            Assert.AreEqual(0x09u, TerrainVariantPolicy.StyleMaskOf(sh, set));
        }

        [Test]
        public void BuildGuard_ListsMissingMasks()
        {
            var missing = TerrainVariantPolicy.MissingMasks(new uint[] { 1, 2, 3, 0x7B }, new List<uint> { 1, 0x7B });
            CollectionAssert.AreEqual(new uint[] { 2, 3 }, missing);
        }

        // Step 3a is the user's call: the default must stay off until they say yes.
        [Test]
        public void Policy_KeywordlessForward_KeptUnlessAllowed()
        {
            Assert.IsFalse(TerrainVariantPolicy.StripKeywordlessForward);
        }
    }
}
