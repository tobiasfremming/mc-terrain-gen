using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;

namespace TerrainGen.Tests
{
    // Text checks on the terrain shader source (no shader compile, no GPU): the distance-shading pass
    // (docs/perf-research/2026-12-19-terrain-shader-cost-lod-priming.md T5, T6, T8) keeps its knobs off the
    // material and the keyword space, keeps FbmN-style loops as loops, and leaves the Sulfur style alone.
    public class TerrainDistanceShadingTests
    {
        const string kShaders = "Assets/TerrainGen/Shaders/";

        static string Read(string rel) => File.ReadAllText(kShaders + rel).Replace("\r\n", "\n");

        // The source of one HLSL function, from its signature to the closing brace at column 0.
        static string Function(string text, string signature)
        {
            int a = text.IndexOf(signature, System.StringComparison.Ordinal);
            Assert.GreaterOrEqual(a, 0, signature);
            int b = text.IndexOf("\n}\n", a, System.StringComparison.Ordinal);
            Assert.Greater(b, a, signature + ": no closing brace");
            return text.Substring(a, b - a + 2);
        }

        [Test]
        public void DistanceShading_KnobsAreGlobals_NotMaterialProperties()
        {
            string layers = Read("Biomes/TerrainLayers.hlsl");
            // each in its own cbuffer: a variant that never reads a knob (Sulfur) drops the buffer and keeps its
            // $Globals layout byte-identical
            StringAssert.Contains("CBUFFER_START(MC_DistanceShading)\n    float _MC_DistShadeOffNoise;\nCBUFFER_END", layers);
            StringAssert.Contains("CBUFFER_START(MC_DistanceShadingFar)\n    float4 _MC_DistShadeOff;\nCBUFFER_END", layers);
            string terrain = Read("SandTerrain.shader");
            int props = terrain.IndexOf("Properties", System.StringComparison.Ordinal);
            int sub = terrain.IndexOf("SubShader", System.StringComparison.Ordinal);
            string properties = terrain.Substring(props, sub - props);
            StringAssert.DoesNotContain("_MC_DistShade", properties, "a knob in Properties would break the SRP batcher (not in UnityPerMaterial)");
            Match cb = Regex.Match(terrain, @"CBUFFER_START\(UnityPerMaterial\)(.*?)CBUFFER_END", RegexOptions.Singleline);
            Assert.IsTrue(cb.Success);
            StringAssert.DoesNotContain("_MC_DistShade", cb.Groups[1].Value);
            // the editor menu writes the same names
            string menu = File.ReadAllText("Assets/TerrainGen/Editor/TerrainDistanceShadingMenu.cs");
            StringAssert.Contains("\"_MC_DistShadeOff\"", menu);
            StringAssert.Contains("\"_MC_DistShadeOffNoise\"", menu);
        }

        [Test]
        public void DistanceShading_AddsNoShaderKeyword()
        {
            string terrain = Read("SandTerrain.shader");
            var pragmas = terrain.Split('\n').Select(l => l.Trim())
                .Where(l => l.StartsWith("#pragma multi_compile") || l.StartsWith("#pragma shader_feature") || l.StartsWith("#pragma dynamic_branch"))
                .ToArray();
            Assert.IsNotEmpty(pragmas);
            foreach (string p in pragmas)
            {
                StringAssert.DoesNotContain("DIST", p.ToUpperInvariant(), p);
                StringAssert.DoesNotContain("_FAR", p.ToUpperInvariant(), p);
            }
            foreach (string rel in new[] { "Biomes/BiomeCommon.hlsl", "Biomes/TerrainLayers.hlsl", "Biomes/BiomeSand.hlsl",
                                           "Biomes/BiomeCanyon.hlsl", "Biomes/BiomeFrost.hlsl", "Biomes/BiomeMountain.hlsl",
                                           "Biomes/BiomeDolomite.hlsl", "Biomes/BiomeDesertMountain.hlsl" })
                StringAssert.DoesNotContain("#pragma", Read(rel), rel + " declares no pragma (keywords live in SandTerrain.shader)");
        }

        [Test]
        public void FbmNBL_IsALoopWithAnEarlyBreak_AndKeepsTheMean()
        {
            string common = Read("Biomes/BiomeCommon.hlsl");
            string fbm = Function(common, "float FbmNBL(float2 p, int octaves, float fpm, float scale)");
            StringAssert.Contains("[loop] for (int k = 0; k < octaves; k++)", fbm, "an unrolled FbmN cost ~12 min of FXC per variant");
            StringAssert.Contains("if (x >= 1.0) break;", fbm, "octaves at zero weight are not evaluated");
            // fix round 1: a near call (every octave at full weight) is plain FbmN behind one branch
            StringAssert.Contains("[branch] if (x * exp2((float)(octaves - 1)) < 0.25) return FbmN(p, octaves);", fbm);
            StringAssert.Contains("smoothstep(0.25, 1.0, x)", fbm, "MC_DetailFade's fade band");
            StringAssert.Contains("(amp - 0.5 * exp2(-(float)octaves))", fbm, "the dropped octaves' mean");
            StringAssert.DoesNotContain("[unroll]", fbm);
            // the plain FbmN is unchanged and still a loop (strata, warps and every non-terrain caller use it)
            StringAssert.Contains("[loop] for (int k = 0; k < octaves; k++)", Function(common, "float FbmN(float2 p, int octaves)"));
        }

        [Test]
        public void LayerSampler_SamplesWithExplicitGradientsOnly()
        {
            // its taps sit in dynamic loops and branches (T5 loop bounds, T8 projection skip): implicit-derivative
            // samples there would be X4014 or wrong mips at the branch edges
            string s = Function(Read("Biomes/TerrainLayers.hlsl"), "MC_LayerSample MC_SampleLayer(MC_TriFrame f, int layer, half normalStrength)");
            Assert.AreEqual(2, Regex.Matches(s, @"SAMPLE_TEXTURE2D_ARRAY_GRAD\(").Count, "one sample site per map");
            Assert.AreEqual(0, Regex.Matches(s, @"SAMPLE_TEXTURE2D_ARRAY\(").Count);
            StringAssert.Contains("for (int j = jFirst; j < jEnd; j++)", s, "T5: the near taps run only while the near scale shows");
            StringAssert.Contains("MC_ProjectionSkip(f.wSharp, tSkip)", s, "T8: the minor-projection skip");
            // fix round 1: the skipped projection's detail normal fades with its weight (1 while the skip is off)
            StringAssert.Contains("nxy *= tSkip > 0.0 ? (half)saturate(wp / max(wSh, 1e-4)) : 1.0h;", s);
        }

        [Test]
        public void SandNormals_SampledOncePerPixel_WithExplicitGradients()
        {
            // fxc hoists loop-invariant taps out of the biome loop and out of any [branch] in it, so the far skip of the
            // sand normals lives at the fragment's top level, before EVALUATE_STYLE (fix round 1)
            string sandFile = Read("Biomes/BiomeSand.hlsl");
            string once = Function(sandFile, "void MC_SandNormals(");
            StringAssert.Contains("[branch] if (nrmFade > 0.0h)", once);
            // round 2: the gradients are the uvs' own ddx / ddy, taken before the branch
            int deriv = once.IndexOf("float4 gxX = ddx(uvX), gyX = ddy(uvX),", System.StringComparison.Ordinal);
            Assert.GreaterOrEqual(deriv, 0);
            Assert.Less(deriv, once.IndexOf("[branch]", System.StringComparison.Ordinal), "no derivative inside the branch");
            StringAssert.Contains("nX = SandSampleNormalTSGrad(uvX, mX, 1.0h, gxX, gyX);", once);
            // the else arm reads the gradients (z = 1, xy scaled by 0 downstream): fxc otherwise sinks the derivatives
            // into the branch
            StringAssert.Contains("nX = half3((half)dot(gxX, gyX), 0.0h, 1.0h);", once);
            string grad = Function(sandFile, "half3 SandSampleNormalTSGrad(");
            Assert.AreEqual(2, Regex.Matches(grad, @"SAMPLE_TEXTURE2D_GRAD\(_NormalTex").Count, "both detile taps explicit");
            Assert.AreEqual(0, Regex.Matches(grad, @"SAMPLE_TEXTURE2D\(").Count);
            // the shading functions only scale the normals they are given
            foreach (string body in new[] { Function(sandFile, "void EvaluateSand("),
                                            Function(Read("Biomes/BiomeDesertMountain.hlsl"), "void ShadeDesertMountain(") })
            {
                StringAssert.DoesNotContain("SandSampleNormalTS", body);
                StringAssert.DoesNotContain("SandNormalsGrad", body);
                StringAssert.DoesNotContain("SAMPLE_TEXTURE2D", body);
            }
            string terrain = Read("SandTerrain.shader");
            int call = terrain.IndexOf("MC_SandNormals(uvX, uvY, uvZ, mX, mY, mZ, sandNrmFade, sandNX, sandNY, sandNZ);",
                                       System.StringComparison.Ordinal);
            Assert.GreaterOrEqual(call, 0);
            Assert.Less(call, terrain.IndexOf("EVALUATE_STYLE(style", System.StringComparison.Ordinal), "sampled before the biome loop");
        }

        [Test]
        public void SulfurStyle_UntouchedByDistanceShading()
        {
            // Sulfur's exact-field shading is the user's own work in progress: no distance-shading code in its path
            foreach (string rel in new[] { "Biomes/BiomeSulfur.hlsl", "Compute/SulfurCommon.hlsl" })
            {
                string s = Read(rel);
                foreach (string token in new[] { "FbmNBL", "VNoiseBL", "_MC_DistShade", "MC_ProjectionSkip", "MC_NoiseFootprint" })
                    StringAssert.DoesNotContain(token, s, rel);
            }
            StringAssert.Contains("ShadeSulfur(i.positionWS, n, CHW, albedo, tnX, tnY, tnZ);", Read("Biomes/BiomeEvaluate.hlsl"),
                "the Sulfur call in EVALUATE_STYLE keeps its arguments");
        }

        [Test]
        public void DistanceShading_NearPathsKeepTheOriginalCode()
        {
            // the sand albedo is the original SandDetailAlbedo at every distance (fix round 1: no skip, no branch)
            string terrain = Read("SandTerrain.shader");
            StringAssert.Contains("half3 texAlb = SandDetailAlbedo(uvX, uvY, uvZ, mX, mY, mZ, w);", terrain);
            StringAssert.DoesNotContain("SandDetailAlbedoSkip", terrain + Read("Biomes/BiomeSand.hlsl"));
            // and the sand normals the original strength while nrmFade is 1
            string sand = Function(Read("Biomes/BiomeSand.hlsl"), "void EvaluateSand(");
            StringAssert.Contains("half s = normalStrength * nrmFade;", sand, "nrmFade 1 up close: the strength exactly as before");
            StringAssert.Contains("tnX += MC_SandNormalAt(sandNX, s) * weight;", sand);
            // Frost: a skipped projection is still evaluated 2 px past its weight's support (no placeholder 0 in
            // the ddx/ddy), and its bump fades with the skip (fix round 1)
            string frost = Read("Biomes/BiomeFrost.hlsl");
            StringAssert.Contains("float3 wReach = w - tF + 2.0 * fwidth(w);", frost);
            StringAssert.Contains("half3 bk = tF > 0.0 ? (half3)saturate(wk / max(w, 1e-4)) : 1.0h;", frost);
            // the Canyon lines are exactly step(0.6, sp) while tc is 0
            StringAssert.Contains("lerp(lines, 0.436h, tc)", Read("Biomes/BiomeCanyon.hlsl"));
        }
    }
}
