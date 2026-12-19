using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Editor
{
    // Perf plan 2026-12-18, Task 10: build-time variant stripping for SandTerrain and Rock.
    // Strips only what this project's URP assets can never request, decided from the project's own
    // quality levels (so adding a ScreenSpaceShadows feature, a deferred renderer or turning soft
    // shadows off changes the answer by itself). Player builds only: the Editor compiles on demand.
    //
    // Deliberately NOT decided here:
    //   - MC_STYLE_* variants other than the keyword-less one (shader_feature_local): per-chunk materials
    //     (TerrainStyleMaterials) and the carrier materials enable them, and StyleVariantReport checks after
    //     the build that every expected mask was compiled. Only the keyword-less (mask 0) ForwardLit fragment
    //     variants are stripped, behind TerrainVariantPolicy.StripKeywordlessForward (on since 2026-12-19).
    //     Before this, MCChunkManager.ApplyStyleKeywords enabled them on a runtime
    //     material COPY. A player build keeps only the shader_feature variants some material in the build
    //     enables, and SandTerrain.mat enables none, so the empty-style (all modules) variant is the one a
    //     build ships and falls back to. Stripping it would leave the terrain with no variant at all.
    //   - FOG_*: since Task 12 they are `dynamic_branch`, one compiled variant, no longer a variant axis.
    //   - INSTANCING_ON (Rock), MC_TERRAIN_TILE_DEBUG.

    // What the project's render pipeline assets can request. Read through SerializedObject so this needs
    // no reference to the URP assemblies.
    public readonly struct TerrainRenderFacts
    {
        public readonly bool allForwardPlus, anyDeferred, anyScreenSpaceShadows, anySoftShadows;

        public TerrainRenderFacts(bool allForwardPlus, bool anyDeferred, bool anyScreenSpaceShadows, bool anySoftShadows)
        {
            this.allForwardPlus = allForwardPlus;
            this.anyDeferred = anyDeferred;
            this.anyScreenSpaceShadows = anyScreenSpaceShadows;
            this.anySoftShadows = anySoftShadows;
        }

        // Nothing is known: nothing may be stripped.
        public static TerrainRenderFacts Conservative => new TerrainRenderFacts(false, true, true, true);

        public static TerrainRenderFacts FromProject()
        {
            var assets = new List<RenderPipelineAsset>();
            if (GraphicsSettings.defaultRenderPipeline != null) assets.Add(GraphicsSettings.defaultRenderPipeline);
            for (int i = 0; i < QualitySettings.names.Length; i++)
            {
                var a = QualitySettings.GetRenderPipelineAssetAt(i);
                if (a != null && !assets.Contains(a)) assets.Add(a);
            }
            // a quality level without an asset renders with the default one, already in the list;
            // no asset at all means the Built-in pipeline, which this shader does not support anyway
            if (assets.Count == 0) return Conservative;

            bool allFp = true, deferred = false, ssShadows = false, soft = false;
            int renderers = 0;
            foreach (var asset in assets)
            {
                var so = new SerializedObject(asset);
                var soft0 = so.FindProperty("m_SoftShadowsSupported");
                if (soft0 == null || soft0.boolValue) soft = true;
                var list = so.FindProperty("m_RendererDataList");
                if (list == null || list.arraySize == 0) return Conservative;
                for (int i = 0; i < list.arraySize; i++)
                {
                    var rd = list.GetArrayElementAtIndex(i).objectReferenceValue;
                    if (rd == null) return Conservative; // an empty slot falls back to a default renderer we cannot see
                    renderers++;
                    var rso = new SerializedObject(rd);
                    var mode = rso.FindProperty("m_RenderingMode");
                    if (mode == null) return Conservative;
                    int m = mode.intValue;                       // 0 Forward, 1 Deferred, 2 Forward+, 3 Deferred+
                    if (m != 0 && m != 1 && m != 2 && m != 3) return Conservative; // unknown mode: strip nothing
                    if (m != 2) allFp = false;
                    if (m == 1 || m == 3) deferred = true;
                    var feats = rso.FindProperty("m_RendererFeatures");
                    if (feats != null)
                        for (int f = 0; f < feats.arraySize; f++)
                        {
                            var fo = feats.GetArrayElementAtIndex(f).objectReferenceValue;
                            if (fo != null && fo.GetType().Name.Contains("ScreenSpaceShadows")) ssShadows = true;
                        }
                }
            }
            if (renderers == 0) return Conservative;
            return new TerrainRenderFacts(allFp, deferred, ssShadows, soft);
        }
    }

    // Pure policy over keyword names: unit-testable without a build.
    public static class TerrainVariantPolicy
    {
        public static readonly string[] ShaderNames = { "MarchingCubes/Sand Terrain", "MarchingCubes/Rock" };

        public const string ShadowsScreen = "_MAIN_LIGHT_SHADOWS_SCREEN";
        public const string ShadowsSoft = "_SHADOWS_SOFT";
        public const string ClusterLoop = "_CLUSTER_LIGHT_LOOP";
        public const string GBufferNormalsOct = "_GBUFFER_NORMALS_OCT";

        // Per-chunk biome materials, Task 5 step 3a, enabled by the user 2026-12-19: strips the keyword-less
        // ForwardLit fragment variants of SandTerrain (mask 0, the all-modules variant), about 1.7 CPU-h per
        // clean build. Every terrain draw in a player carries an MC_STYLE_* keyword (TerrainStyleMaterials,
        // MCChunkManager.ApplyStyleKeywords); with strictShaderVariantMatching on, a keyword-less draw renders
        // pink instead of silently falling back, so a missed path shows up at once.
        public static bool StripKeywordlessForward = true;

        // The style mask a variant's keyword set enables. MC_STYLE_* are shader_feature_local, so they are
        // local keywords and Names() cannot see them: each is looked up in the shader's own keyword space
        // (LocalKeyword) and tested against `set`, which must be a set OF THAT SHADER (the stripper's
        // ShaderCompilerData.shaderKeywordSet). A hand-made ShaderKeywordSet belongs to no shader and
        // throws "keyword that comes from a different shader". A style keyword the shader does not
        // declare is skipped.
        public static uint StyleMaskOf(Shader shader, ShaderKeywordSet set)
        {
            uint mask = 0u;
            var space = shader.keywordSpace;
            var kws = BiomeStyleMask.StyleKeywords;
            for (int s = 0; s < kws.Length; s++)
            {
                LocalKeyword kw = space.FindKeyword(kws[s]);
                if (kw.isValid && set.IsEnabled(kw)) mask |= 1u << s;
            }
            return mask;
        }

        // The same mask from keyword names (tests, tools): bit s = StyleKeywords[s] is in `names`.
        public static uint StyleMaskOfNames(IEnumerable<string> names)
        {
            uint mask = 0u;
            var kws = BiomeStyleMask.StyleKeywords;
            foreach (var n in names)
            {
                int s = Array.IndexOf(kws, n);
                if (s >= 0) mask |= 1u << s;
            }
            return mask;
        }

        // Expected masks the build did not compile, ascending.
        public static List<uint> MissingMasks(IEnumerable<uint> expected, IReadOnlyCollection<uint> seen)
        {
            var missing = new List<uint>();
            var done = new HashSet<uint>();
            foreach (var m in expected)
            {
                if (!done.Add(m)) continue;
                bool found = false;
                foreach (var x in seen) if (x == m) { found = true; break; }
                if (!found) missing.Add(m);
            }
            missing.Sort();
            return missing;
        }

        // Whether some variant of one snippet (one pass + stage) lists _CLUSTER_LIGHT_LOOP. The cluster rule is the one
        // rule that strips on a keyword's ABSENCE, so it may only act where the snippet varies over the keyword: a stage
        // whose keyword sets never carry it (a multi_compile_fragment pragma seen from the vertex stage, a third shader,
        // a stage Unity hands a reduced set) would otherwise lose every variant.
        public static bool SnippetHasClusterLoop(IEnumerable<IReadOnlyCollection<string>> variants)
        {
            if (variants == null) return false;
            foreach (var v in variants)
                if (v != null) foreach (var x in v) if (x == ClusterLoop) return true;
            return false;
        }

        // Strip rules (4):
        //  ForwardLit : _MAIN_LIGHT_SHADOWS_SCREEN while no renderer has the ScreenSpaceShadows feature
        //  ForwardLit : _SHADOWS_SOFT while no asset supports soft shadows
        //  ForwardLit : the variant WITHOUT _CLUSTER_LIGHT_LOOP while every renderer is Forward+, and only in a snippet
        //               where some variant has it (snippetHasClusterLoop, from SnippetHasClusterLoop over the snippet)
        //  DepthNormals: _GBUFFER_NORMALS_OCT while no renderer is deferred
        public static bool ShouldStrip(string passName, IReadOnlyCollection<string> keywords, in TerrainRenderFacts facts, bool snippetHasClusterLoop)
        {
            if (keywords == null) return false;
            bool Has(string k) { foreach (var x in keywords) if (x == k) return true; return false; }

            if (passName == "ForwardLit")
            {
                if (!facts.anyScreenSpaceShadows && Has(ShadowsScreen)) return true;
                if (!facts.anySoftShadows && Has(ShadowsSoft)) return true;
                if (facts.allForwardPlus && snippetHasClusterLoop && !Has(ClusterLoop)) return true;
                return false;
            }
            if (passName == "DepthNormals")
                return !facts.anyDeferred && Has(GBufferNormalsOct);
            return false;
        }
    }

    class TerrainShaderVariantStripper : IPreprocessShaders, IPreprocessBuildWithReport
    {
        public int callbackOrder => 100;

        // New facts for every build: the project's render settings may change between builds in one Editor session.
        public void OnPreprocessBuild(BuildReport report) { s_haveFacts = false; SeenStyleMasks.Clear(); SeenAnySandTerrain = false; }

        // Masks of the kept SandTerrain ForwardLit fragment variants; read by StyleVariantReport.
        internal static readonly HashSet<uint> SeenStyleMasks = new HashSet<uint>();
        internal static bool SeenAnySandTerrain;
        internal const string SandTerrainShader = "MarchingCubes/Sand Terrain";

        static TerrainRenderFacts s_facts;
        static bool s_haveFacts;
        static readonly HashSet<string> s_logged = new HashSet<string>();

        public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data)
        {
            if (shader == null || Array.IndexOf(TerrainVariantPolicy.ShaderNames, shader.name) < 0) return;
            if (!s_haveFacts)
            {
                try { s_facts = TerrainRenderFacts.FromProject(); }
                catch (Exception e) { Debug.LogWarning("[TerrainVariantStripper] reading project facts failed, stripping nothing: " + e.Message); s_facts = TerrainRenderFacts.Conservative; }
                s_haveFacts = true; s_logged.Clear();
            }

            int before = data.Count;
            var names = new List<List<string>>(data.Count);
            for (int i = 0; i < data.Count; i++) names.Add(Names(data[i].shaderKeywordSet));
            bool cluster = TerrainVariantPolicy.SnippetHasClusterLoop(names);
            for (int i = data.Count - 1; i >= 0; i--)
                if (TerrainVariantPolicy.ShouldStrip(snippet.passName, names[i], s_facts, cluster))
                    data.RemoveAt(i);

            if (shader.name == SandTerrainShader && snippet.passName == "ForwardLit" && snippet.shaderType == ShaderType.Fragment)
            {
                SeenAnySandTerrain = true;
                for (int i = data.Count - 1; i >= 0; i--)
                {
                    uint mask;
                    try { mask = TerrainVariantPolicy.StyleMaskOf(shader, data[i].shaderKeywordSet); }
                    catch (Exception e)
                    {
                        // Fail safe: an unreadable variant is kept, never stripped as keyword-less.
                        if (s_logged.Add("stylemask|" + e.Message)) Debug.LogWarning("[TerrainVariantStripper] style mask unreadable, variant kept: " + e.Message);
                        continue;
                    }
                    if (mask == 0u && TerrainVariantPolicy.StripKeywordlessForward) { data.RemoveAt(i); continue; }
                    SeenStyleMasks.Add(mask);
                }
            }

            if (s_logged.Add(shader.name + "|" + snippet.passName + "|" + snippet.shaderType))
                Debug.Log($"[TerrainVariantStripper] {shader.name} {snippet.passName} {snippet.shaderType}: in {before}, kept {data.Count} " +
                          $"(forward+ {s_facts.allForwardPlus}, deferred {s_facts.anyDeferred}, ssShadows {s_facts.anyScreenSpaceShadows}, soft {s_facts.anySoftShadows})");
        }

        static List<string> Names(ShaderKeywordSet set)
        {
            var kws = set.GetShaderKeywords();
            var names = new List<string>(kws.Length);
            foreach (var k in kws)
            {
                try { names.Add(k.name); } catch (Exception) { /* local keyword: not decided here */ }
            }
            return names;
        }
    }

    // After the build: every mask a world of the build can request must have been compiled.
    class StyleVariantReport : IPostprocessBuildWithReport
    {
        public int callbackOrder => 100;

        public void OnPostprocessBuild(BuildReport report)
        {
            if (!TerrainShaderVariantStripper.SeenAnySandTerrain)
            {
                Debug.LogWarning("[StyleVariants] the variant processor saw no SandTerrain ForwardLit fragment variants " +
                                 "(scripts-only build, shader not in the build, or preprocessing skipped): style masks cannot be verified, report skipped.");
                return;
            }

            var worlds = new List<BiomeDensityField>();
            var have = new HashSet<BiomeDensityField>();
            if (EditorBuildSettings.scenes.Length == 0)
                Debug.LogWarning("[StyleVariants] the build scene list is empty: only project worlds are checked.");
            foreach (var w in WorldsInBuildScenes()) if (have.Add(w)) worlds.Add(w);
            foreach (var w in TerrainStyleVariantCarriers.ProjectWorlds()) if (have.Add(w)) worlds.Add(w);

            var expected = new SortedSet<uint>();
            var names = new List<string>();
            foreach (var w in worlds)
            {
                if (!TerrainStyleVariantCarriers.UsesSandTerrain(w)) continue;
                names.Add(w.name);
                foreach (var m in BiomeStyleMask.ShippedMasks(TerrainStyleMaterials.WorldUnion(w))) expected.Add(m);
            }
            expected.Remove(0u); // keyword-less is the fallback, not a requested style

            var seen = TerrainShaderVariantStripper.SeenStyleMasks;
            var sorted = new List<uint>(seen); sorted.Sort();
            Debug.Log($"[StyleVariants] build compiled {sorted.Count} masks: " + string.Join(", ", sorted.ConvertAll(m => "0x" + m.ToString("X"))) +
                      $". Worlds checked (build scenes + project): {string.Join(", ", names)}.");
            var missing = TerrainVariantPolicy.MissingMasks(expected, seen);
            if (missing.Count > 0)
                Debug.LogError($"[StyleVariants] {missing.Count} expected style masks were not compiled into the build: " +
                               string.Join(", ", missing.ConvertAll(m => "0x" + m.ToString("X"))) +
                               ". Run the style variant carriers build (TerrainStyleVariantCarriers) and rebuild.");
        }

        static IEnumerable<BiomeDensityField> WorldsInBuildScenes()
        {
            var seen = new HashSet<BiomeDensityField>();
            foreach (var sc in EditorBuildSettings.scenes)
            {
                if (!sc.enabled) continue;
                foreach (var dep in AssetDatabase.GetDependencies(sc.path, true))
                {
                    if (!(dep.EndsWith(".asset") || dep.EndsWith(".unity") || dep.EndsWith(".prefab"))) continue;
                    foreach (var o in AssetDatabase.LoadAllAssetsAtPath(dep))
                    {
                        BiomeDensityField w = o as BiomeDensityField;
                        if (w == null && o is PlanetField pf) w = pf.surface as BiomeDensityField;
                        if (w != null && seen.Add(w)) yield return w;
                    }
                }
            }
        }
    }
}
