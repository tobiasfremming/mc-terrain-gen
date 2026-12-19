using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // Rocks Task 3: the terrain's EVALUATE_STYLE macro moved into Shaders/Biomes/BiomeEvaluate.hlsl (a pure
    // move), and Shaders/Rocks/Rock.shader built on it. Editor-only; no URP types.
    static class ShaderCompileCheck
    {
        // Cheap on purpose (a full compile of these shaders locks the Editor for many minutes):
        // - no re-import: the already-imported shader's own messages and ShaderHasError;
        // - at most ONE variant per listed pass (one keyword set), and only the listed stages, for D3D11.
        public static List<string> Errors(string shaderName, string[] keywords, Dictionary<string, ShaderType[]> passes, out Shader sh)
        {
            sh = Shader.Find(shaderName);
            Assert.IsNotNull(sh, shaderName + " not found");

            var errors = new List<string>();
            foreach (ShaderMessage m in ShaderUtil.GetShaderMessages(sh))
                if (m.severity == ShaderCompilerMessageSeverity.Error)
                    errors.Add($"message: {m.message} ({m.file}:{m.line})");
            if (ShaderUtil.ShaderHasError(sh)) errors.Add("ShaderHasError");

            ShaderData data = ShaderUtil.GetShaderData(sh);
            ShaderData.Subshader sub = data.GetSerializedSubshader(0);
            var seen = new HashSet<string>();
            string kwText = string.Join(" ", keywords);
            for (int p = 0; p < sub.PassCount; p++)
            {
                ShaderData.Pass pass = sub.GetPass(p);
                if (!passes.TryGetValue(pass.Name, out ShaderType[] stages)) continue;
                seen.Add(pass.Name);
                foreach (ShaderType st in stages)
                {
                    ShaderData.VariantCompileInfo info = pass.CompileVariant(st, keywords, ShaderCompilerPlatform.D3D, BuildTarget.StandaloneWindows64);
                    if (info.Success) continue;
                    foreach (ShaderMessage m in info.Messages)
                        if (m.severity == ShaderCompilerMessageSeverity.Error)
                            errors.Add($"{pass.Name} {st} [{kwText}]: {m.message} ({m.file}:{m.line})");
                    if (info.Messages.Length == 0) errors.Add($"{pass.Name} {st} [{kwText}]: failed without messages");
                }
            }
            foreach (string name in passes.Keys)
                if (!seen.Contains(name)) errors.Add("missing pass " + name);
            return errors;
        }

        public static readonly ShaderType[] FragmentOnly = { ShaderType.Fragment };
        public static readonly ShaderType[] VertexAndFragment = { ShaderType.Vertex, ShaderType.Fragment };
    }

    public class TerrainShaderTests
    {
        const string kShader = "MarchingCubes/Sand Terrain";

        // Recorded from SandTerrain.shader BEFORE the move (plus the DepthNormals pass added in e91f5af): each pass as "Name:LightMode", and the keywords its
        // #pragma lines declare (multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
        // _MAIN_LIGHT_SHADOWS_SCREEN; multi_compile_fragment _ _SHADOWS_SOFT). Fog is no longer a variant keyword set:
        // `#pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2` (URP 17's own mechanism) makes it a runtime branch. The one shader_feature, MC_TERRAIN_TILE_DEBUG (a debug view, 2026-12-18 T4),
        // is stripped from builds and not listed here.
        static readonly string[] kPasses = { "ForwardLit:UniversalForward", "ShadowCaster:ShadowCaster", "DepthOnly:DepthOnly", "DepthNormals:DepthNormals" };
        static readonly string[] kKeywords =
        {
            "_MAIN_LIGHT_SHADOWS", "_MAIN_LIGHT_SHADOWS_CASCADE", "_MAIN_LIGHT_SHADOWS_SCREEN",
            "_SHADOWS_SOFT",
            // caves Task 7A: point/spot lights (the cave lantern) through Forward+'s cluster loop (CaveLight.hlsl);
            // one keyword, 2x the ForwardLit variants (32 -> 64), the per-variant compile time unchanged
            "_CLUSTER_LIGHT_LOOP",
        };

        // The keywords the ForwardLit pass declares with `#pragma multi_compile*` (the "_" no-keyword option is dropped).
        // `#pragma dynamic_branch` keywords are not variants and are not listed.
        static IEnumerable<string> ForwardLitKeywords(string shaderPath)
        {
            string text = System.IO.File.ReadAllText(shaderPath);
            int start = text.IndexOf("Name \"ForwardLit\"", System.StringComparison.Ordinal);
            Assert.GreaterOrEqual(start, 0, "ForwardLit pass in " + shaderPath);
            int end = text.IndexOf("Name \"", start + 10, System.StringComparison.Ordinal);
            string pass = end < 0 ? text.Substring(start) : text.Substring(start, end - start);
            var keys = new HashSet<string>();
            foreach (string raw in pass.Split('\n'))
            {
                string line = raw.Trim();
                if (!line.StartsWith("#pragma multi_compile")) continue;
                string[] tok = line.Split(new[] { ' ', '\t' }, System.StringSplitOptions.RemoveEmptyEntries);
                Assert.AreNotEqual("multi_compile_fog", tok[1], "fog must stay a dynamic branch (doubles/triples the variants otherwise)");
                for (int i = 2; i < tok.Length; i++) if (tok[i] != "_") keys.Add(tok[i]);
            }
            return keys;
        }

        static string NormaliseLightMode(string pass)
        {
            int c = pass.IndexOf(':');
            return pass.Substring(0, c + 1) + pass.Substring(c + 1).ToUpperInvariant();
        }

        // The style loop lives in ForwardLit's fragment stage: compile that one variant (no keywords).
        // Pass names and keywords are read from the shader data, without compiling.
        [Test, Category("ShaderCompile")] public void StyleLoopMove_SameCompiledKeywordsAndNoErrors()
        {
            var passes = new Dictionary<string, ShaderType[]>
            {
                { "ForwardLit", ShaderCompileCheck.FragmentOnly },
            };
            List<string> errors = ShaderCompileCheck.Errors(kShader, new string[0], passes, out Shader sh);
            Assert.IsEmpty(errors, string.Join("\n", errors));

            ShaderData.Subshader sub = ShaderUtil.GetShaderData(sh).GetSerializedSubshader(0);
            var actualPasses = new List<string>();
            for (int p = 0; p < sub.PassCount; p++)
            {
                ShaderData.Pass pass = sub.GetPass(p);
                // Pass names are exact; LightMode tag values are case-insensitive in Unity (the shader data may report
                // "SHADOWCASTER" for "ShadowCaster"), so that half is compared in upper case.
                actualPasses.Add(pass.Name + ":" + pass.FindTagValue(new ShaderTagId("LightMode")).name.ToUpperInvariant());
            }
            CollectionAssert.AreEqual(kPasses.Select(NormaliseLightMode).ToArray(), actualPasses, "passes: " + string.Join(", ", actualPasses));

            // Keywords of the ForwardLit (UniversalForward) pass only: the DepthNormals pass and the built-in
            // stereo keywords also sit in the shader-wide keywordSpace but say nothing about the style-loop move.
            string[] actualKeywords = ForwardLitKeywords(AssetDatabase.GetAssetPath(sh)).OrderBy(k => k, System.StringComparer.Ordinal).ToArray();
            string[] expected = kKeywords.OrderBy(k => k, System.StringComparer.Ordinal).ToArray();
            CollectionAssert.AreEqual(expected, actualKeywords, "keywords: " + string.Join(" ", actualKeywords));
            string src = System.IO.File.ReadAllText(AssetDatabase.GetAssetPath(sh));
            StringAssert.Contains("#pragma dynamic_branch _ FOG_LINEAR FOG_EXP FOG_EXP2", src);
            var all = sh.keywordSpace.keywordNames;
            foreach (string k in expected) Assert.IsTrue(all.Contains(k), "compiled keyword space lacks " + k);
        }
    }

    public class RockShaderTests
    {
        const string kShader = "MarchingCubes/Rock";

        // One variant per pass, the instanced one (RenderMeshInstanced): ForwardLit vertex + fragment (the
        // vertex stage holds the biome table lookup), ShadowCaster and DepthOnly fragment. Rock.mat (menu
        // "Marching Cubes/Build/Rock Assets") uses the shader with GPU instancing enabled.
        [Test, Category("ShaderCompile")] public void RockShader_CompilesNoErrors_InstancingOn()
        {
            var passes = new Dictionary<string, ShaderType[]>
            {
                { "ForwardLit", ShaderCompileCheck.VertexAndFragment },
                { "ShadowCaster", ShaderCompileCheck.FragmentOnly },
                { "DepthOnly", ShaderCompileCheck.FragmentOnly },
            };
            List<string> errors = ShaderCompileCheck.Errors(kShader, new[] { "INSTANCING_ON" }, passes, out Shader sh);
            Assert.IsEmpty(errors, string.Join("\n", errors));
            Assert.IsTrue(sh.keywordSpace.keywordNames.Contains("INSTANCING_ON"), "no multi_compile_instancing");

            var mat = AssetDatabase.LoadAssetAtPath<Material>(RockAssetBuilder.MaterialPath);
            Assert.IsNotNull(mat, RockAssetBuilder.MaterialPath + " missing: run Marching Cubes/Build/Rock Assets");
            Assert.AreEqual(kShader, mat.shader.name);
            Assert.IsTrue(mat.enableInstancing, "Rock.mat must have GPU instancing enabled");
        }
    }
}
