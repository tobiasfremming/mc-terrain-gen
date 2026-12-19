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
    //   - MC_STYLE_* (shader_feature_local): MCChunkManager.ApplyStyleKeywords enables them on a runtime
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

        // Strip rules (4):
        //  ForwardLit : _MAIN_LIGHT_SHADOWS_SCREEN while no renderer has the ScreenSpaceShadows feature
        //  ForwardLit : _SHADOWS_SOFT while no asset supports soft shadows
        //  ForwardLit : the variant WITHOUT _CLUSTER_LIGHT_LOOP while every renderer is Forward+
        //  DepthNormals: _GBUFFER_NORMALS_OCT while no renderer is deferred
        public static bool ShouldStrip(string passName, IReadOnlyCollection<string> keywords, in TerrainRenderFacts facts)
        {
            if (keywords == null) return false;
            bool Has(string k) { foreach (var x in keywords) if (x == k) return true; return false; }

            if (passName == "ForwardLit")
            {
                if (!facts.anyScreenSpaceShadows && Has(ShadowsScreen)) return true;
                if (!facts.anySoftShadows && Has(ShadowsSoft)) return true;
                if (facts.allForwardPlus && !Has(ClusterLoop)) return true;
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
        public void OnPreprocessBuild(BuildReport report) { s_haveFacts = false; }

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
            for (int i = data.Count - 1; i >= 0; i--)
                if (TerrainVariantPolicy.ShouldStrip(snippet.passName, Names(data[i].shaderKeywordSet), s_facts))
                    data.RemoveAt(i);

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
}
