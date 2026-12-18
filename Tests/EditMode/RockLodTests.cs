using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Rocks Task 5c: LODs for every size class, shorter faded draw distances for pebbles and stones. One seed.
    public class RockLodTests
    {
        static readonly RockSizeClass[] kClasses = { RockSizeClass.Pebble, RockSizeClass.Stone, RockSizeClass.Boulder, RockSizeClass.Block };

        static RockPrototypeSet MakeSet(RockSizeClass c)
        {
            var set = ScriptableObject.CreateInstance<RockPrototypeSet>();
            set.style = ScriptableObject.CreateInstance<RockStyle>();
            set.sizeClass = c; set.variantCount = 2; set.seed = 11;
            set.Ensure(true);
            return set;
        }

        static void Destroy(RockPrototypeSet set)
        {
            Object.DestroyImmediate(set.style);
            Object.DestroyImmediate(set);
        }

        [Test]
        public void Lod_AllClassesUseThreeLods()
        {
            foreach (var c in kClasses)
            {
                var set = MakeSet(c);
                var sp = new PlantSpecies();
                set.ConfigureSpecies(sp);
                Assert.IsTrue(sp.useLod, $"{c}: LODs on");
                Assert.AreEqual(3, set.LodCount, $"{c}: three LODs");
                RockSizeClassInfo.LodDistances(c, out float l1, out float l2);
                Assert.AreEqual(l1, sp.lod1Distance, 1e-4f, $"{c}: LOD1 distance from the 6 % screen size");
                Assert.AreEqual(l2, sp.lod2Distance, 1e-4f, $"{c}: LOD2 distance from the 2 % screen size");
                Assert.Less(0f, sp.lod1Distance, $"{c}: LOD1 distance");
                Assert.Less(sp.lod1Distance, sp.lod2Distance, $"{c}: LOD1 before LOD2");
                Assert.LessOrEqual(sp.lod2Distance, sp.cullDistance, $"{c}: LOD2 inside the draw distance");
                // the projected diameter at the switch is the screen fraction asked for
                float diameter = RockSizeClassInfo.MeanDiameter(c);
                float tan30 = Mathf.Tan(30f * Mathf.Deg2Rad);
                Assert.AreEqual(0.06f, diameter / (2f * l1 * tan30), 1e-4f, $"{c}: 6 % at LOD1");
                Assert.AreEqual(0.02f, diameter / (2f * l2 * tan30), 1e-4f, $"{c}: 2 % at LOD2");
                foreach (var v in set.variants)
                {
                    int t0 = v.lods[0].triangles.Length / 3, t1 = v.lods[1].triangles.Length / 3, t2 = v.lods[2].triangles.Length / 3;
                    Assert.Greater(t0, t1, $"{c}: LOD0 > LOD1 triangles");
                    Assert.Greater(t1, t2, $"{c}: LOD1 > LOD2 triangles");
                    Assert.LessOrEqual(t2 * 4, t1, $"{c}: each LOD at most a quarter of the one before");
                    Assert.AreEqual(128, t2, $"{c}: the far LOD keeps subdivision 2 (cuts stay stable)");
                }
                Destroy(set);
            }
        }

        [Test]
        public void DrawDistance_PebbleStoneShorter()
        {
            Assert.AreEqual(22f, RockSizeClassInfo.DrawDistance(RockSizeClass.Pebble));
            Assert.AreEqual(45f, RockSizeClassInfo.DrawDistance(RockSizeClass.Stone));
            Assert.AreEqual(250f, RockSizeClassInfo.DrawDistance(RockSizeClass.Boulder), "unchanged");
            Assert.AreEqual(600f, RockSizeClassInfo.DrawDistance(RockSizeClass.Block), "unchanged");
            foreach (var c in kClasses)
            {
                var set = MakeSet(c);
                var sp = new PlantSpecies();
                set.ConfigureSpecies(sp);
                Assert.AreEqual(RockSizeClassInfo.DrawDistance(c), sp.cullDistance, $"{c}: the scatter culls at the draw distance");
                // pebbles and stones fade over the last 15 % (the shader reads this as _RockFadeEnd); big rocks just cull
                Assert.AreEqual(RockSizeClassInfo.HasFade(c) ? sp.cullDistance : 0f, set.FadeEnd, $"{c}: fade end");
                Assert.AreEqual(c <= RockSizeClass.Stone, RockSizeClassInfo.HasFade(c));
                Destroy(set);
            }
            var plants = ScriptableObject.CreateInstance<PlantPrototypeSet>();
            Assert.AreEqual(0f, plants.FadeEnd, "plants never fade");
            Object.DestroyImmediate(plants);
        }

        [Test]
        public void FadeBand_DitherShaderCompiles()
        {
            // One variant (default keywords) of each pass compiles with the fade code in it, and the fade property exists.
            var shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/TerrainGen/Shaders/Rocks/Rock.shader");
            Assert.IsNotNull(shader, "Rock.shader");
            var mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                Assert.IsTrue(mat.HasProperty("_RockFadeEnd"), "_RockFadeEnd");
                Assert.IsTrue(mat.HasProperty("_RockFadeEye"), "_RockFadeEye");
                Assert.AreEqual(0f, mat.GetFloat("_RockFadeEnd"), "off by default");
                Assert.AreEqual(4, mat.passCount, "ForwardLit, ShadowCaster, DepthOnly, DepthNormals");
                foreach (var m in ShaderUtil.GetShaderMessages(shader))
                    Assert.AreNotEqual(UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error, m.severity, "shader error: " + m.message + " " + m.messageDetails);
                Assert.IsTrue(shader.isSupported, "supported");
                for (int i = 0; i < mat.passCount; i++) Assert.IsTrue(mat.SetPass(i), "pass " + i + " compiles");
            }
            finally { Object.DestroyImmediate(mat); }
        }
    }
}
