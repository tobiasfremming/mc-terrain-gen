using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;

namespace TerrainGen.Tests
{
    // GPU-driven flora, Task 3: the procedural-instancing path (FloraIndirect.hlsl,
    // #pragma instancing_options procedural:FloraSetup) that Graphics.RenderMeshIndirect
    // draws with, in every pass of Plant, Rock and Plant Impostor. One variant each
    // (PROCEDURAL_INSTANCING_ON, no other keywords), D3D11 only, vertex and fragment.
    // Rock ForwardLit's procedural fragment is compiled here on purpose: it is the
    // heavy one, and compiling it in the test keeps the first Play from waiting on it.
    public class FloraIndirectShaderTests
    {
        const string kProcedural = "PROCEDURAL_INSTANCING_ON";

        static void AssertProceduralCompiles(string shaderName, Dictionary<string, ShaderType[]> passes)
        {
            List<string> errors = ShaderCompileCheck.Errors(shaderName, new[] { kProcedural }, passes, out Shader sh);
            Assert.IsEmpty(errors, string.Join("\n", errors));

            // Both instancing paths are declared in every listed pass (read from the source, not from the
            // keyword space, which need not list built-in keywords): multi_compile_instancing keeps the
            // classic INSTANCING_ON variant (CPU fallback), the procedural option adds the GPU one.
            string text = System.IO.File.ReadAllText(AssetDatabase.GetAssetPath(sh));
            foreach (string pass in passes.Keys)
            {
                int start = text.IndexOf("Name \"" + pass + "\"", System.StringComparison.Ordinal);
                Assert.GreaterOrEqual(start, 0, shaderName + ": pass " + pass);
                int end = text.IndexOf("ENDHLSL", start, System.StringComparison.Ordinal);
                string body = text.Substring(start, end - start);
                StringAssert.Contains("#pragma multi_compile_instancing", body, shaderName + " " + pass + ": classic instancing");
                StringAssert.Contains("#pragma instancing_options procedural:FloraSetup", body, shaderName + " " + pass + ": procedural path");
            }
            var mat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            try { Assert.IsTrue(PlantScatter.SupportsGpuDraw(mat), shaderName + ": no _FloraIndirect marker, PlantScatter would keep it on the CPU path"); }
            finally { Object.DestroyImmediate(mat); }
        }

        [Test, Category("ShaderCompile")] public void PlantShader_ProceduralVariant_CompilesAllPasses()
        {
            AssertProceduralCompiles("MarchingCubes/Plant", new Dictionary<string, ShaderType[]>
            {
                { "Forward", ShaderCompileCheck.VertexAndFragment },
                { "ShadowCaster", ShaderCompileCheck.VertexAndFragment },
                { "DepthOnly", ShaderCompileCheck.VertexAndFragment },
                { "DepthNormals", ShaderCompileCheck.VertexAndFragment },
            });
        }

        [Test, Category("ShaderCompile")] public void RockShader_ProceduralVariant_CompilesAllPasses()
        {
            AssertProceduralCompiles("MarchingCubes/Rock", new Dictionary<string, ShaderType[]>
            {
                { "ForwardLit", ShaderCompileCheck.VertexAndFragment },
                { "ShadowCaster", ShaderCompileCheck.VertexAndFragment },
                { "DepthOnly", ShaderCompileCheck.VertexAndFragment },
                { "DepthNormals", ShaderCompileCheck.VertexAndFragment },
            });
        }

        // No ShadowCaster pass: impostors never cast (PlantScatter draws them with shadows off).
        [Test, Category("ShaderCompile")] public void ImpostorShader_ProceduralVariant_CompilesAllPasses()
        {
            AssertProceduralCompiles("MarchingCubes/Plant Impostor", new Dictionary<string, ShaderType[]>
            {
                { "Forward", ShaderCompileCheck.VertexAndFragment },
                { "DepthOnly", ShaderCompileCheck.VertexAndFragment },
                { "DepthNormals", ShaderCompileCheck.VertexAndFragment },
            });
        }

        // A shader without the procedural path keeps its species on the CPU path.
        [Test] public void MaterialWithoutMarker_NotGpuDrawable()
        {
            var mat = new Material(Shader.Find("Hidden/Internal-Colored")) { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                Assert.IsFalse(PlantScatter.SupportsGpuDraw(mat));
                Assert.IsTrue(PlantScatter.SupportsGpuDraw(null), "no material draws nothing on either path");
            }
            finally { Object.DestroyImmediate(mat); }
        }
    }

    // Which species the water's planar reflection culls and draws (its own GPU list).
    public class FloraReflectionFilterTests
    {
        [Test] public void ReflectsInWater_BigOnly()
        {
            var tall = ScriptableObject.CreateInstance<PlantPrototypeSet>();
            var pebbles = ScriptableObject.CreateInstance<RockPrototypeSet>();
            try
            {
                tall.maxHeight = 6f;
                pebbles.sizeClass = RockSizeClass.Pebble;   // FadeEnd > 0: never reflected
                pebbles.maxHeight = 1f;
                Assert.IsTrue(PlantScatter.ReflectsInWater(new PlantSpecies { prototypes = tall, scaleRange = new Vector2(0.8f, 1.2f) }, 1f), "tree");
                Assert.IsFalse(PlantScatter.ReflectsInWater(new PlantSpecies { prototypes = tall, scaleRange = new Vector2(0.05f, 0.1f) }, 1f), "too short");
                Assert.IsFalse(PlantScatter.ReflectsInWater(new PlantSpecies { prototypes = pebbles, scaleRange = new Vector2(2f, 3f) }, 1f), "fading class");
                Assert.IsFalse(PlantScatter.ReflectsInWater(new PlantSpecies { prototypes = null }, 1f), "no set");
            }
            finally { Object.DestroyImmediate(tall); Object.DestroyImmediate(pebbles); }
        }
    }

    // Which LOD buckets PlantScatter issues indirect draws for: the LOD slots a
    // resident plot's distance range can reach (no draw for buckets it cannot fill).
    public class FloraIndirectDrawMaskTests
    {
        // Tree: lod1 20, lod2 40, impostor 60, cull 90 (squared, as SpeciesThresholds gives them).
        const float Cull2 = 90f * 90f, Imp2 = 60f * 60f, L1 = 20f * 20f, L2 = 40f * 40f;

        [Test] public void LodSlotsInRange_FollowsSelectLod()
        {
            Assert.AreEqual(0b0001, PlantScatter.LodSlotsInRange(0f, 10f, Cull2, Imp2, L1, L2, true, true), "near: LOD0 only");
            Assert.AreEqual(0b1110, PlantScatter.LodSlotsInRange(30f, 70f, Cull2, Imp2, L1, L2, true, true), "LOD1 .. impostor");
            Assert.AreEqual(0b1000, PlantScatter.LodSlotsInRange(70f, 200f, Cull2, Imp2, L1, L2, true, true), "card out to the cull");
            Assert.AreEqual(0, PlantScatter.LodSlotsInRange(95f, 120f, Cull2, Imp2, L1, L2, true, true), "beyond the cull");
            Assert.AreEqual(0b1001, PlantScatter.LodSlotsInRange(0f, 200f, Cull2, Imp2, L1, L2, false, true), "no useLod: LOD0 and the card");
            Assert.AreEqual(0b0111, PlantScatter.LodSlotsInRange(0f, 200f, Cull2, Imp2, L1, L2, true, false), "no impostor (rocks): mesh LODs to the cull");
        }
    }
}
