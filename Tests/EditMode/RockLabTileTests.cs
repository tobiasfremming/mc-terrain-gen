using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TerrainGen.Tests
{
    // BiomeDensityField.labTiles: the lab-only tiled biome layout RockLab uses.
    // Off, every weight is bit-identical to the region-noise selection; on,
    // tile centres are their own biome, borders blend smoothly, and the
    // compute pipeline and the terrain shading weights agree with the CPU.
    public class RockLabTileTests
    {
        const string kWeightsProbe = "Assets/TerrainGen/Tests/EditMode/Shaders/BiomeWeightsProbe.compute";
        const string kShadeProbe = "Assets/TerrainGen/Tests/EditMode/Shaders/ShadeWeightsProbe.compute";

        // RockLab's layout: Desert, DesertMountain, Canyon, Mountain, Dolomite,
        // Grove, Frost, then a second Desert tile (the gallery).
        static readonly int[] kTiles = { 0, 1, 2, 3, 4, 5, 6, 0 };
        const int kBiomes = 7;

        readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _made) if (o != null) Object.DestroyImmediate(o);
            _made.Clear();
        }

        T Make<T>() where T : ScriptableObject
        {
            var o = ScriptableObject.CreateInstance<T>();
            o.hideFlags = HideFlags.HideAndDontSave;
            _made.Add(o);
            return o;
        }

        // Seven Dune biomes (a GPU leaf, so TryBuildGpuLeaves succeeds) with
        // distinct biases and blend sharpness, so the selection and the
        // shading sharpen both have something to get wrong.
        BiomeDensityField MakeWorld(bool tilesEnabled)
        {
            var world = Make<BiomeDensityField>();
            world.seed = 99;
            world.regionScale = 1000f;
            world.sharpness = 150f;
            world.edgeBand = 0.2f;
            world.edgeHeight = 0f;
            world.biomes = new Biome[kBiomes];
            for (int i = 0; i < kBiomes; i++)
            {
                var b = Make<Biome>();
                b.terrain = Make<DuneHeightfield>();
                b.bias = 0.05f * (i % 3) - 0.04f;
                b.blendSharpness = 0.6f + 0.4f * i;
                world.biomes[i] = b;
            }
            world.labTiles = new BiomeDensityField.LabTiles
            {
                enabled = tilesEnabled,
                tileSize = 400f,
                border = 40f,
                columns = 4,
                tileBiome = (int[])kTiles.Clone(),
            };
            return world;
        }

        // ---- the selection as it was before lab tiles (reference copy) ----

        static void ReferenceFinish(BiomeDensityField f, float[] w, float[] relief, int n)
        {
            float maxA = float.MinValue, secondA = float.MinValue;
            for (int i = 0; i < n; i++)
            {
                float a = w[i];
                if (a > maxA) { secondA = maxA; maxA = a; }
                else if (a > secondA) secondA = a;
            }
            float sum = 0f;
            for (int i = 0; i < n; i++)
            {
                float a = w[i];
                float lead = a >= maxA ? a - secondA : a - maxA;
                relief[i] = f.edgeBand > 0f ? TerrainNoise.Smoothstep(0f, f.edgeBand, lead) : 1f;
                w[i] = Mathf.Exp(f.sharpness * (a - maxA));
                sum += w[i];
            }
            for (int i = 0; i < n; i++) w[i] /= sum;
        }

        static void Reference2D(BiomeDensityField f, float wx, float wz, float[] w, float[] relief, int n)
        {
            uint s = unchecked((uint)f.seed);
            for (int i = 0; i < n; i++)
                w[i] = TerrainNoise.Fbm(wx / f.regionScale + i * 13.7f, wz / f.regionScale - i * 7.3f,
                                        2, s + (uint)(i * 191)) + (f.biomes[i] != null ? f.biomes[i].bias : -10f);
            ReferenceFinish(f, w, relief, n);
        }

        static void Reference3D(BiomeDensityField f, Vector3 pos, float[] w, float[] relief, int n)
        {
            uint s = unchecked((uint)f.seed);
            Vector3 q = pos / f.regionScale;
            for (int i = 0; i < n; i++)
                w[i] = TerrainNoise.Fbm3(q.x + i * 13.7f, q.y - i * 7.3f, q.z + i * 5.1f,
                                         2, s + (uint)(i * 191)) + (f.biomes[i] != null ? f.biomes[i].bias : -10f);
            ReferenceFinish(f, w, relief, n);
        }

        static void AssertSameBits(float[] expected, Span<float> actual, int n, string what)
        {
            for (int i = 0; i < n; i++)
                if (BitConverter.SingleToInt32Bits(expected[i]) != BitConverter.SingleToInt32Bits(actual[i]))
                    Assert.Fail($"{what}[{i}]: expected {expected[i]:R}, got {actual[i]:R}");
        }

        [Test]
        public void TilesOff_WeightsBitIdentical()
        {
            var off = MakeWorld(false);   // tiles configured but disabled
            var on = MakeWorld(true);     // planets ignore tiles: 3D must match too
            int n = kBiomes;
            var refW = new float[n];
            var refR = new float[n];
            Span<float> w = stackalloc float[BiomeDensityField.MaxBiomes];
            Span<float> r = stackalloc float[BiomeDensityField.MaxBiomes];

            var rng = new System.Random(12345);
            for (int p = 0; p < 500; p++)
            {
                float x = (float)(rng.NextDouble() * 8000.0 - 4000.0);
                float y = (float)(rng.NextDouble() * 400.0 - 200.0);
                float z = (float)(rng.NextDouble() * 8000.0 - 4000.0);

                Reference2D(off, x, z, refW, refR, n);
                off.ComputeWeights(x, z, w, n);
                AssertSameBits(refW, w, n, $"ComputeWeights(x,z,w) p{p} w");
                off.ComputeWeights(x, z, w, r, n);
                AssertSameBits(refW, w, n, $"ComputeWeights(x,z,w,r) p{p} w");
                AssertSameBits(refR, r, n, $"ComputeWeights(x,z,w,r) p{p} relief");

                var pos = new Vector3(x, y, z);
                Reference3D(off, pos, refW, refR, n);
                foreach (var f in new[] { off, on })
                {
                    string tag = f == off ? "off" : "on";
                    f.ComputeWeights3D(pos, w, n);
                    AssertSameBits(refW, w, n, $"ComputeWeights3D(pos,w) [{tag}] p{p} w");
                    f.ComputeWeights3D(pos, w, r, n);
                    AssertSameBits(refW, w, n, $"ComputeWeights3D(pos,w,r) [{tag}] p{p} w");
                    AssertSameBits(refR, r, n, $"ComputeWeights3D(pos,w,r) [{tag}] p{p} relief");
                }
            }
        }

        [Test]
        public void TileCentre_OwnBiomeWeightAbove0p99()
        {
            var world = MakeWorld(true);
            Span<float> w = stackalloc float[BiomeDensityField.MaxBiomes];
            Span<float> r = stackalloc float[BiomeDensityField.MaxBiomes];
            for (int k = 0; k < kTiles.Length; k++)
            {
                Vector2 c = world.LabTileCentre(k);
                world.ComputeWeights(c.x, c.y, w, r, kBiomes);
                int slot = kTiles[k];
                Assert.Greater(w[slot], 0.99f, $"tile {k} at {c}: own biome {slot} weight");
                Assert.Greater(r[slot], 0.99f, $"tile {k} at {c}: own biome {slot} relief");
            }
        }

        [Test]
        public void Border_IsSmooth()
        {
            var world = MakeWorld(true);
            Span<float> prev = stackalloc float[BiomeDensityField.MaxBiomes];
            Span<float> cur = stackalloc float[BiomeDensityField.MaxBiomes];
            const float step = 0.25f;

            // Across both rows along x, across the row edge along z at every
            // column, and diagonally through the inner corners.
            var lines = new List<(Vector2 a, Vector2 b)>
            {
                (new Vector2(-100f, 200f), new Vector2(1700f, 200f)),
                (new Vector2(-100f, 600f), new Vector2(1700f, 600f)),
                (new Vector2(300f, 300f), new Vector2(1300f, 500f)),
            };
            for (int c = 0; c < 4; c++)
                lines.Add((new Vector2(200f + 400f * c, -100f), new Vector2(200f + 400f * c, 900f)));
            for (int c = 1; c < 4; c++)
                lines.Add((new Vector2(400f * c - 60f, 340f), new Vector2(400f * c + 60f, 460f)));

            float worst = 0f;
            string where = "";
            foreach (var (a, b) in lines)
            {
                float len = Vector2.Distance(a, b);
                int steps = Mathf.CeilToInt(len / step);
                Vector2 p0 = a;
                world.ComputeWeights(p0.x, p0.y, prev, kBiomes);
                for (int s = 1; s <= steps; s++)
                {
                    Vector2 p = Vector2.Lerp(a, b, (float)s / steps);
                    world.ComputeWeights(p.x, p.y, cur, kBiomes);
                    float d = Vector2.Distance(p, p0);
                    for (int i = 0; i < kBiomes; i++)
                    {
                        float rate = Mathf.Abs(cur[i] - prev[i]) / d;
                        if (rate > worst) { worst = rate; where = $"biome {i} near {p}"; }
                    }
                    cur.CopyTo(prev);
                    p0 = p;
                }
            }
            Assert.Less(worst, 0.1f, $"steepest weight change {worst}/m at {where}");
        }

        // A 33 x 33 grid, 2.5 m apart, centred on the corner shared by tiles
        // 1, 2, 5 and 6, plus the four tile centres around it.
        static Vector2[] CornerGrid()
        {
            var pts = new List<Vector2>();
            for (int z = 0; z < 33; z++)
                for (int x = 0; x < 33; x++)
                    pts.Add(new Vector2(760f + 2.5f * x, 360f + 2.5f * z));
            pts.Add(new Vector2(600f, 200f));
            pts.Add(new Vector2(1000f, 200f));
            pts.Add(new Vector2(600f, 600f));
            pts.Add(new Vector2(1000f, 600f));
            return pts.ToArray();
        }

        static float[] RunProbe(ComputeShader cs, Vector2[] pts, int floatsPerPoint, Action<ComputeShader, int> bind)
        {
            int kernel = cs.FindKernel("CSMain");
            var pointBuf = new ComputeBuffer(pts.Length, sizeof(float) * 2);
            var outBuf = new ComputeBuffer(pts.Length * floatsPerPoint, sizeof(float));
            try
            {
                pointBuf.SetData(pts);
                cs.SetBuffer(kernel, "_ProbePoints", pointBuf);
                cs.SetBuffer(kernel, "_ProbeOut", outBuf);
                cs.SetInt("_ProbeCount", pts.Length);
                bind(cs, kernel);
                cs.Dispatch(kernel, (pts.Length + 63) / 64, 1, 1);
                var result = new float[pts.Length * floatsPerPoint];
                outBuf.GetData(result);
                return result;
            }
            finally
            {
                pointBuf.Release();
                outBuf.Release();
            }
        }

        static ComputeShader LoadProbe(string path)
        {
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            Assert.IsNotNull(cs, path + " not found");
            Assert.IsTrue(cs.HasKernel("CSMain"), path + " has no CSMain (did it fail to compile?)");
            return cs;
        }

        [Test, Category("GPU")]
        public void Gpu_WeightsMatchCpu()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var world = MakeWorld(true);
            Assert.IsTrue(world.TryBuildGpuLeaves(out BiomeBlendGpuParams blend, out _, out _, out float[] biases),
                "TryBuildGpuLeaves");
            Assert.That(blend.labTileCount, Is.EqualTo(8f), "packed tile count");

            var cs = LoadProbe(kWeightsProbe);
            var pts = CornerGrid();
            var blendBuf = new ComputeBuffer(1, Marshal.SizeOf<BiomeBlendGpuParams>());
            var biasBuf = new ComputeBuffer(BiomeDensityField.MaxBiomes, sizeof(float));
            float[] gpu;
            try
            {
                blendBuf.SetData(new[] { blend });
                biasBuf.SetData(biases);
                gpu = RunProbe(cs, pts, 16, (s, k) =>
                {
                    s.SetBuffer(k, "_BiomeBlendBuf", blendBuf);
                    s.SetBuffer(k, "_BiomeBias", biasBuf);
                    s.SetInt("_ProbeBiomeCount", kBiomes);
                });
            }
            finally
            {
                blendBuf.Release();
                biasBuf.Release();
            }

            Span<float> w = stackalloc float[BiomeDensityField.MaxBiomes];
            Span<float> r = stackalloc float[BiomeDensityField.MaxBiomes];
            float worst = 0f;
            string where = "";
            for (int p = 0; p < pts.Length; p++)
            {
                world.ComputeWeights(pts[p].x, pts[p].y, w, r, kBiomes);
                for (int i = 0; i < kBiomes; i++)
                {
                    float dw = Mathf.Abs(gpu[p * 16 + i] - w[i]);
                    float dr = Mathf.Abs(gpu[p * 16 + 8 + i] - r[i]);
                    if (dw > worst) { worst = dw; where = $"weight {i} at {pts[p]}: gpu {gpu[p * 16 + i]} cpu {w[i]}"; }
                    if (dr > worst) { worst = dr; where = $"relief {i} at {pts[p]}: gpu {gpu[p * 16 + 8 + i]} cpu {r[i]}"; }
                }
            }
            Assert.LessOrEqual(worst, 1e-4f, where);
        }

        static readonly string[] kGlobalVectors =
        {
            "_BiomeSelParams", "_BiomeSelPlanet", "_BiomeSelFlags", "_BiomeSelBias0", "_BiomeSelBias1",
            "_BiomeSelTiles", "_BiomeSelTiles0", "_BiomeSelTiles1",
        };

        [Test, Category("GPU")]
        public void ShadingWeights_MatchCpu()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var world = MakeWorld(true);
            var cs = LoadProbe(kShadeProbe);
            var pts = CornerGrid();

            // The globals belong to whatever world the Editor is showing; put
            // them back afterwards.
            var savedVectors = new Vector4[kGlobalVectors.Length];
            for (int i = 0; i < kGlobalVectors.Length; i++) savedVectors[i] = Shader.GetGlobalVector(kGlobalVectors[i]);
            var savedA = Shader.GetGlobalVectorArray("_BiomeShadeA");
            var savedFlat = Shader.GetGlobalVectorArray("_BiomeShadeFlat");
            var savedSteep = Shader.GetGlobalVectorArray("_BiomeShadeSteep");
            var savedLines = Shader.GetGlobalVectorArray("_BiomeShadeLines");
            float[] gpu;
            Vector4[] shadeA;
            try
            {
                MCChunkManager.PublishBiomeShadingGlobals(world, null);
                shadeA = Shader.GetGlobalVectorArray("_BiomeShadeA");
                // Also set them on the probe itself, so the test does not
                // depend on how globals reach a compute dispatch.
                gpu = RunProbe(cs, pts, 8, (s, k) =>
                {
                    foreach (var name in kGlobalVectors) s.SetVector(name, Shader.GetGlobalVector(name));
                    s.SetVectorArray("_BiomeShadeA", shadeA);
                });
            }
            finally
            {
                for (int i = 0; i < kGlobalVectors.Length; i++) Shader.SetGlobalVector(kGlobalVectors[i], savedVectors[i]);
                if (savedA != null && savedA.Length > 0) Shader.SetGlobalVectorArray("_BiomeShadeA", savedA);
                if (savedFlat != null && savedFlat.Length > 0) Shader.SetGlobalVectorArray("_BiomeShadeFlat", savedFlat);
                if (savedSteep != null && savedSteep.Length > 0) Shader.SetGlobalVectorArray("_BiomeShadeSteep", savedSteep);
                if (savedLines != null && savedLines.Length > 0) Shader.SetGlobalVectorArray("_BiomeShadeLines", savedLines);
            }

            // CPU mirror of MC_BiomeShadeWeights: the selection weights,
            // sharpened per biome by blendSharpness and renormalised.
            Span<float> w = stackalloc float[BiomeDensityField.MaxBiomes];
            float worst = 0f;
            string where = "";
            for (int p = 0; p < pts.Length; p++)
            {
                world.ComputeWeights(pts[p].x, pts[p].y, w, kBiomes);
                float sum = 0f;
                for (int i = 0; i < kBiomes; i++)
                {
                    w[i] = Mathf.Pow(Mathf.Max(w[i], 0.0001f), 1f / Mathf.Max(shadeA[i].y, 0.01f));
                    sum += w[i];
                }
                sum = Mathf.Max(sum, 1e-4f);
                for (int i = 0; i < kBiomes; i++)
                {
                    float d = Mathf.Abs(gpu[p * 8 + i] - w[i] / sum);
                    if (d > worst) { worst = d; where = $"biome {i} at {pts[p]}: gpu {gpu[p * 8 + i]} cpu {w[i] / sum}"; }
                }
            }
            Assert.LessOrEqual(worst, 1e-4f, where);
        }
    }
}
