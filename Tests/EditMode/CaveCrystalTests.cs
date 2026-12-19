using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Crystal cave Task 4: the quartz shader and material. (Later tasks add mesh/placement tests to this class.)
    public class CaveCrystalTests
    {
        // Mirrors CaveCrystalMesh.ShaderName (Task 3's class); kept literal here so this file stands alone.
        const string kShaderName = "MarchingCubes/Cave Crystal";
        const string kMatPath = "Assets/TerrainGen/Config/CaveCrystal.mat";

        [Test]
        public void Shader_CompilesWithAllPasses()
        {
            var sh = Shader.Find(kShaderName);
            Assert.IsNotNull(sh, "shader not found");
            Assert.IsFalse(ShaderUtil.ShaderHasError(sh), "shader has compile errors");
            var m = AssetDatabase.LoadAssetAtPath<Material>(kMatPath);
            Assert.IsNotNull(m, "material missing");
            Assert.AreEqual(sh, m.shader);
            foreach (string pass in new[] { "ForwardLit", "ShadowCaster", "DepthOnly", "DepthNormals" })
                Assert.GreaterOrEqual(m.FindPass(pass), 0, "missing pass " + pass);
            Assert.LessOrEqual(m.GetFloat("_Glow"), 0.03f, "spec: very slight glow, none that lights the cave");
        }

        [Test]
        public void Material_HasSpecDefaults()
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(kMatPath);
            Assert.IsNotNull(m);
            Assert.AreEqual(0.85f, m.GetFloat("_MilkBase"), 1e-4f);
            Assert.AreEqual(0.45f, m.GetFloat("_MilkTip"), 1e-4f);
            Assert.AreEqual(0.9f, m.GetFloat("_Extinction"), 1e-4f);
            Assert.AreEqual(220f, m.GetFloat("_GlintPower"), 1e-4f);
            Assert.AreEqual(0f, m.GetFloat("_CaveV"), 1e-4f);
        }
    }
}
