using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor.Rendering;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Terrain feedback 2026-12-18 T1: the shared layer-surface include
    // (Shaders/Biomes/TerrainLayerSurface.hlsl) that cave meshes (dripstones,
    // cave rock: Shaders/CaveRockTexture.hlsl) use. A test-only unlit probe
    // shader built on it compiles, and draws the requested layer slice with a
    // finite, outward detail normal.
    public class TerrainLayerSurfaceTests
    {
        const string kProbe = "Hidden/TerrainGen/LayerSurfaceProbe";

        [Test]
        public void ProbeShader_Compiles()
        {
            var errors = ShaderCompileCheck.Errors(kProbe, new string[0],
                new Dictionary<string, ShaderType[]> { { "ForwardLit", ShaderCompileCheck.FragmentOnly } }, out _);
            Assert.IsEmpty(errors, string.Join("\n", errors));
        }

        [Test]
        public void LayerSurface_SamplesTheRequestedLayer()
        {
            TerrainShadeHarness.RequireGpu();
            var sh = Shader.Find(kProbe);
            Assert.IsNotNull(sh, kProbe);
            var mat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            TerrainStyleShadeTests.RedSliceArrays((int)TerrainLayerId.Limestone, out var alb, out var nrm);
            try
            {
                ShadeWorld world = ShadeWorld.Desert();
                world.albedoOverride = alb;
                world.normalOverride = nrm;
                // a vertical wall, a ceiling and a floor: all three projections
                var probes = new[]
                {
                    new ShadeProbe { position = new Vector3(12f, 30f, -8f), normal = Vector3.right, ao = 1f },
                    new ShadeProbe { position = new Vector3(40f, 25f, 9f), normal = Vector3.down, ao = 1f },
                    new ShadeProbe { position = new Vector3(-30f, 20f, 50f), normal = Vector3.up, ao = 1f },
                };
                foreach (bool red in new[] { true, false })
                {
                    Color[] px = TerrainShadeHarness.Render(mat, world, probes, 10f, Color.white,
                        m => m.SetFloat("_ProbeLayer", red ? (float)TerrainLayerId.Limestone : (float)TerrainLayerId.Granite));
                    Color mean = Color.clear;
                    foreach (Color c in px)
                    {
                        Assert.IsFalse(float.IsNaN(c.r + c.g + c.b) || float.IsInfinity(c.r + c.g + c.b), "non-finite");
                        mean += c;
                    }
                    mean /= px.Length;
                    Debug.Log($"[TerrainLayerSurfaceTests] layer {(red ? "Limestone (red slice)" : "Granite (grey slice)")}: mean {mean}");
                    Assert.Greater(mean.r, 0.05f, "black: the detail normal points inward or the arrays are unbound");
                    if (red) Assert.Greater(mean.r, 2f * mean.g, "the Limestone slice was not the one sampled");
                    else Assert.Less(mean.r, 1.3f * mean.g, "a grey slice came out red: wrong slice");
                }
            }
            finally
            {
                Object.DestroyImmediate(mat);
                Object.DestroyImmediate(alb);
                Object.DestroyImmediate(nrm);
            }
        }
    }
}
