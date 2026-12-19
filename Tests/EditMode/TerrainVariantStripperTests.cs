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
            bool cluster = TerrainVariantPolicy.SnippetHasClusterLoop(ForwardLitProduct());
            Assert.IsTrue(cluster, "the full product varies over _CLUSTER_LIGHT_LOOP");
            foreach (var k in ForwardLitProduct())
            {
                total++;
                if (!TerrainVariantPolicy.ShouldStrip("ForwardLit", k, Project, cluster)) kept.Add(string.Join(" ", k));
            }
            Assert.AreEqual(16, total);
            CollectionAssert.AreEquivalent(new[]
            {
                "_CLUSTER_LIGHT_LOOP", "_SHADOWS_SOFT _CLUSTER_LIGHT_LOOP",
                "_MAIN_LIGHT_SHADOWS _CLUSTER_LIGHT_LOOP", "_MAIN_LIGHT_SHADOWS _SHADOWS_SOFT _CLUSTER_LIGHT_LOOP",
                "_MAIN_LIGHT_SHADOWS_CASCADE _CLUSTER_LIGHT_LOOP", "_MAIN_LIGHT_SHADOWS_CASCADE _SHADOWS_SOFT _CLUSTER_LIGHT_LOOP",
            }, kept);
        }

        // Final review Important 1: the cluster rule strips on the keyword's absence, so a snippet in which no variant has
        // _CLUSTER_LIGHT_LOOP (a vertex stage under multi_compile_fragment, a third shader) must keep every variant the
        // other rules keep, instead of losing all of them.
        [Test]
        public void Policy_SnippetWithoutClusterKeyword_KeepsEverything()
        {
            var snippet = new List<string[]>();
            foreach (var k in ForwardLitProduct())
                if (System.Array.IndexOf(k, TerrainVariantPolicy.ClusterLoop) < 0) snippet.Add(k);
            Assert.AreEqual(8, snippet.Count);
            bool cluster = TerrainVariantPolicy.SnippetHasClusterLoop(snippet);
            Assert.IsFalse(cluster);
            int kept = 0;
            foreach (var k in snippet)
            {
                bool screen = System.Array.IndexOf(k, TerrainVariantPolicy.ShadowsScreen) >= 0;
                // only the keyword-PRESENT rule (screen-space shadows, absent from this project) may still strip here
                Assert.AreEqual(screen, TerrainVariantPolicy.ShouldStrip("ForwardLit", k, Project, cluster), string.Join(" ", k));
                if (!screen) kept++;
            }
            Assert.AreEqual(6, kept, "every non-screen-shadow variant of a cluster-less snippet survives");
            // the vertex stage in the minimal form: one keyword-less variant
            var bare = new List<string[]> { new string[0] };
            Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("ForwardLit", bare[0], Project, TerrainVariantPolicy.SnippetHasClusterLoop(bare)));
            Assert.IsFalse(TerrainVariantPolicy.SnippetHasClusterLoop(null));
        }

        [Test]
        public void Policy_DepthNormals_KeepsOneOfTwo()
        {
            Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("DepthNormals", new string[0], Project, true));
            Assert.IsTrue(TerrainVariantPolicy.ShouldStrip("DepthNormals", new[] { "_GBUFFER_NORMALS_OCT" }, Project, true));
        }

        [Test]
        public void Policy_NeverStripsAKeptGroupValue()
        {
            var ss = new TerrainRenderFacts(true, false, true, true);
            Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("ForwardLit", new[] { "_MAIN_LIGHT_SHADOWS_SCREEN", "_CLUSTER_LIGHT_LOOP" }, ss, true));
            var notFp = new TerrainRenderFacts(false, false, false, true);
            Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("ForwardLit", new string[0], notFp, true));
            var hard = new TerrainRenderFacts(true, false, false, false);
            Assert.IsTrue(TerrainVariantPolicy.ShouldStrip("ForwardLit", new[] { "_SHADOWS_SOFT", "_CLUSTER_LIGHT_LOOP" }, hard, true));
            var def = new TerrainRenderFacts(true, true, false, true);
            Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("DepthNormals", new[] { "_GBUFFER_NORMALS_OCT" }, def, true));
            Assert.IsFalse(TerrainRenderFacts.Conservative.allForwardPlus);
            foreach (var k in ForwardLitProduct())
                Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("ForwardLit", k, TerrainRenderFacts.Conservative, true));
        }

        [Test]
        public void Policy_StyleFogInstancingTileDebug_AndOtherPasses_NeverDecide()
        {
            var extras = new[] { "MC_STYLE_SAND", "MC_STYLE_SULFUR", "FOG_LINEAR", "FOG_EXP", "FOG_EXP2", "INSTANCING_ON", "MC_TERRAIN_TILE_DEBUG" };
            foreach (var k in ForwardLitProduct())
            {
                bool bare = TerrainVariantPolicy.ShouldStrip("ForwardLit", k, Project, true);
                var withExtras = new List<string>(k); withExtras.AddRange(extras);
                Assert.AreEqual(bare, TerrainVariantPolicy.ShouldStrip("ForwardLit", withExtras, Project, true));
            }
            // the all-modules fallback (no style keywords) in its lit configurations is kept
            Assert.IsFalse(TerrainVariantPolicy.ShouldStrip("ForwardLit", new[] { "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT", "_CLUSTER_LIGHT_LOOP" }, Project, true));
            foreach (var pass in new[] { "ShadowCaster", "DepthOnly", "Meta" })
                Assert.IsFalse(TerrainVariantPolicy.ShouldStrip(pass, new[] { "_SHADOWS_SOFT", "_MAIN_LIGHT_SHADOWS_SCREEN" }, Project, true));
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

        // Per-chunk biome materials Task 5. MC_STYLE_* are local keywords: StyleMaskOf reads them through
        // the shader's keyword space. A ShaderKeywordSet bound to SandTerrain only exists inside a build's
        // stripper callback (a hand-made one belongs to no shader and throws "keyword that comes from a
        // different shader", Editor batch 2026-12-19), so this checks the two halves it relies on: every
        // style keyword is a static local keyword of SandTerrain, and the bit order.
        [Test]
        public void Policy_StyleMaskOf_ReadsLocalKeywords()
        {
            var sh = Shader.Find("MarchingCubes/Sand Terrain");
            Assert.IsNotNull(sh);
            foreach (var name in BiomeStyleMask.StyleKeywords)
            {
                var kw = sh.keywordSpace.FindKeyword(name);
                Assert.IsTrue(kw.isValid, name + " is not a local keyword of SandTerrain");
                Assert.IsFalse(kw.isDynamic, name + " must be a variant keyword (shader_feature_local)");
            }
            Assert.AreEqual(0x09u, TerrainVariantPolicy.StyleMaskOfNames(new[] { "MC_STYLE_SAND", "MC_STYLE_FROST", "FOG_LINEAR" }));
            Assert.AreEqual(0u, TerrainVariantPolicy.StyleMaskOfNames(new string[0]));
        }

        [Test]
        public void BuildGuard_ListsMissingMasks()
        {
            var missing = TerrainVariantPolicy.MissingMasks(new uint[] { 1, 2, 3, 0x7B }, new List<uint> { 1, 0x7B });
            CollectionAssert.AreEqual(new uint[] { 2, 3 }, missing);
        }

        // Step 3a: the user said yes (2026-12-19). Stripping the keyword-less ForwardLit variants is only safe
        // with strict variant matching on (a missed keyword-less draw then shows pink, not a silent fallback),
        // so the two settings go together.
        [Test]
        public void Policy_KeywordlessForward_StrippedWithStrictMatching()
        {
            Assert.IsTrue(TerrainVariantPolicy.StripKeywordlessForward);
            string settings = System.IO.File.ReadAllText("ProjectSettings/ProjectSettings.asset");
            StringAssert.Contains("strictShaderVariantMatching: 1", settings);
        }
    }
}
