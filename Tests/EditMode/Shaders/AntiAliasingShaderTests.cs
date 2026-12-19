using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace TerrainGen.Tests
{
    // The 2026-12-17 anti-aliasing pass (Shaders/AntiAliasing.hlsl; sparkle on grass, fur, far plants): the edited
    // shaders compile, the grass carries a MotionVectors pass URP runs every frame, the shared helpers stay finite
    // and bounded on the GPU for extreme inputs, and GrassSystem's pixel floor parameters.
    public class AntiAliasingShaderTests
    {
        const string kProbe = "Assets/TerrainGen/Tests/EditMode/Shaders/AntiAliasingProbe.compute";

        static Dictionary<string, ShaderType[]> Passes(params (string pass, ShaderType[] stages)[] p)
        {
            var d = new Dictionary<string, ShaderType[]>();
            foreach (var (pass, stages) in p) d[pass] = stages;
            return d;
        }

        static readonly ShaderType[] VF = ShaderCompileCheck.VertexAndFragment, F = ShaderCompileCheck.FragmentOnly;

        // One variant (no keywords) per listed pass, D3D11 (ShaderCompileCheck in RockShaderTests.cs).
        static IEnumerable<TestCaseData> EditedShaders()
        {
            yield return new TestCaseData("MarchingCubes/Grass", Passes(("Forward", VF), ("ShadowCaster", VF), ("DepthNormals", VF), ("MotionVectors", VF))).SetName("Compile_Grass");
            yield return new TestCaseData("MarchingCubes/Plant", Passes(("Forward", VF))).SetName("Compile_Plant");
            yield return new TestCaseData("MarchingCubes/Plant Impostor", Passes(("Forward", F), ("DepthOnly", F), ("DepthNormals", F))).SetName("Compile_PlantImpostor");
            yield return new TestCaseData("MarchingCubes/Rock", Passes(("ForwardLit", VF))).SetName("Compile_Rock");
            yield return new TestCaseData("MarchingCubes/Creature", Passes(("Forward", F), ("DepthOnly", VF), ("DepthNormals", VF))).SetName("Compile_Creature");
            yield return new TestCaseData("MarchingCubes/CreatureOctopus", Passes(("Forward", F), ("DepthOnly", VF), ("DepthNormals", VF))).SetName("Compile_CreatureOctopus");
            yield return new TestCaseData("MarchingCubes/CreatureFurShell", Passes(("Forward", VF), ("DepthOnly", VF), ("DepthNormals", VF))).SetName("Compile_CreatureFurShell");
            yield return new TestCaseData("MarchingCubes/CreatureFurStrands", Passes(("Forward", F), ("ShadowCaster", F), ("DepthOnly", VF), ("DepthNormals", VF))).SetName("Compile_CreatureFurStrands");
            yield return new TestCaseData("Hidden/TerrainGen/CreatureLegacyReference", Passes(("Forward", F))).SetName("Compile_CreatureLegacyReference");
        }

        [Test, Category("ShaderCompile"), TestCaseSource(nameof(EditedShaders))]
        public void EditedShader_CompilesWithoutErrors(string shaderName, Dictionary<string, ShaderType[]> passes)
        {
            List<string> errors = ShaderCompileCheck.Errors(shaderName, new string[0], passes, out _);
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }

        [Test]
        public void Grass_HasMotionVectorsPass_RenderedEveryFrame_AndKeepsDepthNormals()
        {
            Shader sh = Shader.Find("MarchingCubes/Grass");
            Assert.IsNotNull(sh);
            var lightMode = new ShaderTagId("LightMode");
            // Unity reports built-in LightModes upper-cased (SHADOWCASTER, MOTIONVECTORS); the shader text is the exact URP tag
            var modes = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < sh.passCount; i++) modes.Add(sh.FindPassTagValue(i, lightMode).name);
            // HashSet.Contains uses the set's case-insensitive comparer (NUnit's Does.Contain would not)
            Assert.IsTrue(modes.Contains("MotionVectors"), "wind-animated blades need their own motion for TAA");
            Assert.IsTrue(modes.Contains("DepthNormals"), "SSAO / water depth (DepthNormalsPassTests)");
            Assert.AreEqual("true", sh.FindSubshaderTagValue(0, new ShaderTagId("AlwaysRenderMotionVectors")).name,
                "the draw's matrix never moves, so URP would skip the pass without the tag");
        }

        [Test, Category("GPU")]
        public void Helpers_FiniteAndBounded_ForExtremeInputs()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kProbe);
            Assert.IsNotNull(cs, kProbe + " not found");
            Assert.IsTrue(cs.HasKernel("CSMain"), kProbe + " has no CSMain (did it fail to compile?)");

            float[] vals = { -1f, 0f, 1e-8f, 0.5f, 32f, 160f, 1e6f };
            var input = new List<Vector4>();
            foreach (float a in vals) foreach (float b in vals) foreach (float c in vals)
                input.Add(new Vector4(a, b, c, vals[(input.Count * 3) % vals.Length]));
            int n = input.Count;
            var inBuf = new ComputeBuffer(n, 16);
            var outBuf = new ComputeBuffer(n, 16);
            var out2Buf = new ComputeBuffer(n, 16);
            var res = new Vector4[n];
            var res2 = new Vector4[n];
            try
            {
                inBuf.SetData(input);
                int k = cs.FindKernel("CSMain");
                cs.SetBuffer(k, "_In", inBuf);
                cs.SetBuffer(k, "_Out", outBuf);
                cs.SetBuffer(k, "_Out2", out2Buf);
                cs.SetInt("_Count", n);
                cs.Dispatch(k, (n + 63) / 64, 1, 1);
                outBuf.GetData(res);
                out2Buf.GetData(res2);
            }
            finally { inBuf.Release(); outBuf.Release(); out2Buf.Release(); }

            for (int i = 0; i < n; i++)
            {
                Vector4 v = input[i], r = res[i];
                string at = $"input {v}";
                for (int c = 0; c < 4; c++) Assert.IsTrue(Finite(r[c]), "non-finite output " + r + " for " + at);
                Assert.IsTrue(Finite(res2[i].x), "MC_SpecAAAlpha2 " + at);
                Assert.That(res2[i].x, Is.InRange(0f, 1f), "alpha^2 " + at);
                Assert.That(r.x, Is.GreaterThanOrEqualTo(0f), "exponent " + at);
                Assert.That(r.x, Is.LessThanOrEqualTo(Mathf.Max(v.x, 0f) * 1.0001f + 1e-3f), "specular AA never sharpens " + at);
                Assert.That(r.y, Is.InRange(0f, 1.0001f), "peak scale " + at);
                Assert.That(r.z, Is.InRange(0f, 1f), "detail fade " + at);
                Assert.That(r.w, Is.InRange(1f, 4f), "pixel widen factor " + at);
            }
        }

        static bool Finite(float x) => !float.IsNaN(x) && !float.IsInfinity(x);

        [Test]
        public void GrassPixelFloor_FromCamera_OffWhenOrthographicOrDisabled()
        {
            var settings = ScriptableObject.CreateInstance<GrassSettings>();
            var go = new GameObject("cam");
            try
            {
                var cam = go.AddComponent<Camera>();
                cam.fieldOfView = 60f;
                Vector4 pf = GrassSystem.PixelFloor(cam, settings);
                float expected = 2f * Mathf.Tan(30f * Mathf.Deg2Rad) / Mathf.Max(1, cam.pixelHeight);
                Assert.That(pf.x, Is.EqualTo(expected).Within(1e-6f), "world size of a pixel per metre");
                Assert.AreEqual(settings.minBladePixels, pf.y);
                Assert.AreEqual(settings.maxPixelWiden, pf.z);
                Assert.AreEqual(settings.bladeWidth, pf.w);

                cam.orthographic = true;
                Assert.AreEqual(Vector4.zero, GrassSystem.PixelFloor(cam, settings), "orthographic: off");
                cam.orthographic = false;
                settings.minBladePixels = 0f;
                Assert.AreEqual(Vector4.zero, GrassSystem.PixelFloor(cam, settings), "minBladePixels 0: off");
            }
            finally
            {
                Object.DestroyImmediate(go);
                Object.DestroyImmediate(settings);
            }
        }
    }
}
