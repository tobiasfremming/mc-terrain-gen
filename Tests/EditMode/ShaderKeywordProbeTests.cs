using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 9 of the 2026-12-18 perf plan: how Unity 6 defines keyword macros. The MC_STYLE_* scheme
    // (BiomeEvaluate.hlsl) tests defined(MC_STYLE_X); URP's fog code tests `if (FOG_LINEAR)` under
    // FOG_LINEAR_KEYWORD_DECLARED. If a disabled keyword were defined as 0, every defined() test would be
    // true and every variant would compile all nine modules. Tiny shaders: cheap to compile.
    // If the multi_compile or shader_feature_local test fails, DO NOT fix it here: report it. The
    // MC_STYLE_* scheme would then need #if MC_STYLE_X instead of defined().
    public class ShaderKeywordProbeTests
    {
        const string kCompute = "Assets/TerrainGen/Tests/EditMode/Shaders/KeywordProbe.compute";
        const string kShader = "Hidden/TerrainGen/KeywordProbe";

        static uint RunCompute(bool a, bool d)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kCompute);
            Assert.IsNotNull(cs, kCompute + " not found");
            Assert.IsTrue(cs.HasKernel("CSProbe"), "CSProbe missing (did the probe fail to compile?)");
            if (a) cs.EnableKeyword("MC_PROBE_A"); else cs.DisableKeyword("MC_PROBE_A");
            if (d) cs.EnableKeyword("MC_PROBE_D"); else cs.DisableKeyword("MC_PROBE_D");
            var buf = new ComputeBuffer(1, sizeof(uint));
            try
            {
                int k = cs.FindKernel("CSProbe");
                cs.SetBuffer(k, "_Out", buf);
                cs.Dispatch(k, 1, 1, 1);
                var r = new uint[1];
                buf.GetData(r);
                return r[0];
            }
            finally
            {
                buf.Release();
                cs.DisableKeyword("MC_PROBE_A");
                cs.DisableKeyword("MC_PROBE_D");
            }
        }

        [Test, Category("GPU")]
        public void KeywordProbe_DisabledMultiCompile_IsUndefined()
        {
            Assert.AreEqual(0u, RunCompute(false, false) & 1u, "disabled multi_compile keyword must be undefined");
            Assert.AreEqual(1u, RunCompute(true, false) & 1u, "enabled multi_compile keyword must be defined");
        }

        // Measured in the Editor (batch 2026-12-19, 6000.2.6f2): a COMPUTE shader gets no
        // <KW>_KEYWORD_DECLARED macro for a multi_compile_local keyword. The probe used to assert the
        // opposite (the manual's "for each keyword in a set" is about graphics shaders); that also left
        // its dynamic-branch bit, which sat under the guard, permanently 0. No project compute shader
        // relies on the macro. The graphics-shader facts are KeywordProbe_Graphics_* below.
        [Test, Category("GPU")]
        public void KeywordProbe_Compute_NoDeclaredMacro()
        {
            Assert.AreEqual(0u, RunCompute(false, false) & 2u, "compute: no _KEYWORD_DECLARED when off");
            TestContext.WriteLine($"compute _KEYWORD_DECLARED when on: {(RunCompute(true, false) & 2u) != 0}");
        }

        const string kDynamicCompute = "Assets/TerrainGen/Tests/EditMode/Shaders/KeywordProbeDynamic.compute";
        const string kDynamicShader = "Hidden/TerrainGen/KeywordProbeDynamic";

        static uint RunDynamicCompute(ComputeShader cs, bool on)
        {
            var kw = new UnityEngine.Rendering.LocalKeyword(cs, "MC_PROBE_D");
            var buf = new ComputeBuffer(1, sizeof(uint));
            try
            {
                cs.SetKeyword(kw, on);
                int k = cs.FindKernel("CSProbe");
                cs.SetBuffer(k, "_Out", buf);
                cs.Dispatch(k, 1, 1, 1);
                var r = new uint[1];
                buf.GetData(r);
                return r[0];
            }
            finally
            {
                buf.Release();
                cs.SetKeyword(kw, false);
            }
        }

        // dynamic_branch in a compute shader, without the guard: one compiled variant whose bool
        // follows the keyword.
        // Measured in the Editor (batch 2026-12-19 run 3, 6000.2.6f2): defined(MC_PROBE_D) is
        // FALSE when the keyword is off. The keyword is a runtime bool the shader reads as
        // `if (MC_PROBE_D)`, not a preprocessor macro, so `#if defined(...)` cannot see it. The
        // probe used to assert the opposite. Nothing in compute tests defined() of a dynamic
        // keyword; any that does is always false. Bits for the on state and bit 2 are logged.
        [Test, Category("GPU")]
        public void KeywordProbe_Compute_DynamicBranch_IsRuntimeBool()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kDynamicCompute);
            Assert.IsNotNull(cs, kDynamicCompute + " not found");
            Assert.IsTrue(cs.HasKernel("CSProbe"), "CSProbe missing: dynamic_branch_local did not compile in a compute shader");
            var kw = new UnityEngine.Rendering.LocalKeyword(cs, "MC_PROBE_D");
            Assert.IsTrue(kw.isValid, "MC_PROBE_D is not a local keyword of the probe");
            Assert.IsTrue(kw.isDynamic, "MC_PROBE_D is not dynamic");
            uint off = RunDynamicCompute(cs, false), on = RunDynamicCompute(cs, true);
            TestContext.WriteLine($"compute dynamic_branch bits: off {off}, on {on}");
            Assert.AreEqual(0u, off & 1u, "dynamic_branch off");
            Assert.AreEqual(1u, on & 1u, "dynamic_branch on");
            Assert.AreEqual(0u, off & 2u, "compute: defined(dynamic keyword) is false when off (measured)");
        }

        // The facts in a graphics shader, where D1 (MC_TERRAIN_PULLED, multi_compile_local_vertex) and
        // URP's fog (dynamic_branch, gated on FOG_LINEAR_KEYWORD_DECLARED) depend on them.
        [Test, Category("GPU")]
        public void KeywordProbe_Graphics_DeclaredMacro_AndDynamicBranch()
        {
            var sh = Shader.Find(kDynamicShader);
            Assert.IsNotNull(sh, kDynamicShader + " not found");
            var mat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            var m = new UnityEngine.Rendering.LocalKeyword(sh, "MC_PROBE_M");
            var g = new UnityEngine.Rendering.LocalKeyword(sh, "MC_PROBE_G");
            Assert.IsTrue(m.isValid && !m.isDynamic, "MC_PROBE_M: a local multi_compile keyword");
            Assert.IsTrue(g.isValid && g.isDynamic, "MC_PROBE_G: a local dynamic keyword");
            var rt = RenderTexture.GetTemporary(1, 1, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var prev = RenderTexture.active;
            try
            {
                Color32 off = Pixel(mat, rt, m, false, g, false), mOn = Pixel(mat, rt, m, true, g, false), gOn = Pixel(mat, rt, m, false, g, true);
                TestContext.WriteLine($"graphics probe rgba: off {off}, M on {mOn}, G on {gOn}");
                Assert.AreEqual(0, off.r, "multi_compile_local_vertex off: undefined (D1)");
                Assert.AreEqual(255, mOn.r, "multi_compile_local_vertex on: defined (D1)");
                Assert.AreEqual(255, off.g, "multi_compile _KEYWORD_DECLARED");
                Assert.AreEqual(255, off.b, "dynamic_branch _KEYWORD_DECLARED (URP fog is gated on it)");
                Assert.AreEqual(0, off.a, "dynamic_branch off");
                Assert.AreEqual(255, gOn.a, "dynamic_branch on");
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(mat);
            }
        }

        static Color32 Pixel(Material mat, RenderTexture rt, UnityEngine.Rendering.LocalKeyword m, bool mOn,
                             UnityEngine.Rendering.LocalKeyword g, bool gOn)
        {
            mat.SetKeyword(m, mOn);
            mat.SetKeyword(g, gOn);
            Graphics.Blit(null, rt, mat);
            RenderTexture.active = rt;
            var t = new Texture2D(1, 1, TextureFormat.ARGB32, false, true);
            t.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
            Color32 c = t.GetPixel(0, 0);
            Object.DestroyImmediate(t);
            return c;
        }

        [Test, Category("GPU")]
        public void KeywordProbe_ShaderFeatureLocal_UndefinedWhenOff()
        {
            var sh = Shader.Find(kShader);
            Assert.IsNotNull(sh, kShader + " not found");
            var mat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            var rt = RenderTexture.GetTemporary(1, 1, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            var prev = RenderTexture.active;
            try
            {
                Assert.AreEqual(0, Red(mat, rt, false), "off: red");
                Assert.AreEqual(255, Red(mat, rt, true), "on: red");
            }
            finally
            {
                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(mat);
            }
        }

        static int Red(Material mat, RenderTexture rt, bool on)
        {
            if (on) mat.EnableKeyword("MC_PROBE_L"); else mat.DisableKeyword("MC_PROBE_L");
            Graphics.Blit(null, rt, mat);
            RenderTexture.active = rt;
            var t = new Texture2D(1, 1, TextureFormat.ARGB32, false, true);
            t.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
            int r = Mathf.RoundToInt(t.GetPixel(0, 0).r * 255f);
            Object.DestroyImmediate(t);
            return r;
        }
    }
}
