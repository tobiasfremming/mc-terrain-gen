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

        [Test, Category("GPU")]
        public void KeywordProbe_DeclaredMacro_Defined()
        {
            Assert.AreNotEqual(0u, RunCompute(false, false) & 2u, "_KEYWORD_DECLARED when off");
            Assert.AreNotEqual(0u, RunCompute(true, false) & 2u, "_KEYWORD_DECLARED when on");
        }

        [Test, Category("GPU")]
        public void KeywordProbe_DynamicBranch_IsRuntimeBool()
        {
            // one compiled variant: the keyword is a runtime bool that follows EnableKeyword
            Assert.AreEqual(0u, RunCompute(false, false) & 8u, "dynamic_branch off");
            Assert.AreNotEqual(0u, RunCompute(false, true) & 8u, "dynamic_branch on");
            Assert.AreNotEqual(0u, RunCompute(false, false) & 4u, "defined(dynamic keyword) is true even when off");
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
