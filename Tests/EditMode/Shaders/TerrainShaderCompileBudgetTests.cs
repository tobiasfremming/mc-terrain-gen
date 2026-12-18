using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor.Rendering;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The terrain ForwardLit fragment (one variant, no keywords, D3D11) must
    // compile without errors in under 120 s: every task of the material stack
    // plan adds code to it, and FXC time is what once made the terrain shaders
    // look like a hang. The logged time is the baseline later tasks compare to.
    public class TerrainShaderCompileBudgetTests
    {
        [Test, Category("ShaderCompile")]
        public void ForwardLitFragment_CompilesUnder120s()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var errors = ShaderCompileCheck.Errors("MarchingCubes/Sand Terrain", new string[0],
                new Dictionary<string, ShaderType[]> { { "ForwardLit", ShaderCompileCheck.FragmentOnly } }, out _);
            sw.Stop();
            Debug.Log($"[TerrainShaderCompileBudget] ForwardLit fragment: {sw.Elapsed.TotalSeconds:F1} s");
            Assert.IsEmpty(errors, string.Join("\n", errors));
            Assert.Less(sw.Elapsed.TotalSeconds, 120.0);
        }
    }
}
