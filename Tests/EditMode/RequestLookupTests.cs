using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The density kernels find a voxel's (or a column cell's) owning request with a
    // binary search over the request offsets; the old linear scan stays reachable
    // (TerrainGpuSampler.UseLinearRequestLookup) as the reference. Densities must be
    // identical, NaN counting as differing.
    public class RequestLookupTests
    {
        const string kWorldPath = "Assets/TerrainGen/Config/BiomeWorld.asset";
        const string kPlanetPath = "Assets/TerrainGen/Config/PlanetField.asset";
        const string kComputePath = "Assets/TerrainGen/Shaders/Compute/TerrainDensity.compute";

        static float[][] Fill(DensityField field, List<(Vector3 origin, int nx, int ny, int nz, float step)> shapes, bool cache, bool linear)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kComputePath);
            Assert.IsNotNull(cs, kComputePath);
            var outs = new float[shapes.Count][];
            var reqs = new TerrainGpuSampler.Request[shapes.Count];
            for (int i = 0; i < shapes.Count; i++)
            {
                var (o, nx, ny, nz, st) = shapes[i];
                outs[i] = new float[nx * ny * nz];
                reqs[i] = new TerrainGpuSampler.Request { origin = o, step = st, countX = nx, countY = ny, countZ = nz, dest = outs[i] };
            }
            using (var sampler = new TerrainGpuSampler(cs))
            {
                sampler.RefreshWorldParams(field);
                Assert.IsTrue(sampler.IsWorldGpuCapable, "the world did not resolve to GPU leaves");
                sampler.UseColumnCache = cache;
                sampler.UseLinearRequestLookup = linear;
                Assert.IsTrue(sampler.SubmitBatchSync(reqs), "GPU dispatch failed");
            }
            return outs;
        }

        static List<(Vector3, int, int, int, float)> Shapes(Vector3[] sites)
        {
            var shapes = new List<(Vector3, int, int, int, float)>();
            for (int i = 0; i < 3; i++)
                shapes.Add((sites[i] - Vector3.one * 16f, 17, 17, 17, 2f));
            shapes.Add((sites[0], 1, 1, 1, 2f));
            shapes.Add((sites[1] - new Vector3(8f, 1f, 4f), 9, 2, 5, 2f));
            for (int c = 0; c < 64; c++)
                shapes.Add((sites[c % 3] + new Vector3((c % 8) * 3f, -50f, (c / 8) * 3f), 1, 200, 1, 0.5f));
            return shapes;
        }

        static void Compare(DensityField field, Vector3[] sites, string label)
        {
            var shapes = Shapes(sites);
            foreach (bool cache in new[] { false, true })
            {
                var lin = Fill(field, shapes, cache, true);
                var bin = Fill(field, shapes, cache, false);
                for (int k = 0; k < shapes.Count; k++)
                {
                    int differ = 0;
                    for (int i = 0; i < lin[k].Length; i++)
                        if (!(lin[k][i] == bin[k][i])) differ++;   // NaN counts
                    Assert.AreEqual(0, differ, $"{label} cache={cache} request {k}: {differ} voxels differ");
                }
            }
        }

        [Test, Category("GPU")]
        public void Gpu_Flat_BinaryLookupMatchesLinear()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWorldPath);
            Assert.IsNotNull(world, kWorldPath);
            world.TryGetHeightBounds(out float lo, out float hi);
            float y = 0.5f * (lo + hi);
            Compare(world, new[] { new Vector3(0f, y, 0f), new Vector3(1500f, y, -900f), new Vector3(-3000f, y, 2200f) }, "flat");
        }

        [Test, Category("GPU")]
        public void Gpu_Planet_BinaryLookupMatchesLinear()
        {
            var planet = AssetDatabase.LoadAssetAtPath<PlanetField>(kPlanetPath);
            Assert.IsNotNull(planet, kPlanetPath);
            Assert.IsTrue(planet.TryGetSurfaceBand(out float lo, out float hi));
            float r = 0.5f * (lo + hi);
            var sites = new[]
            {
                planet.center + new Vector3(0.3f, 1f, 0.2f).normalized * r,
                planet.center + new Vector3(1f, 1f, 1f).normalized * r,
                planet.center + new Vector3(-1f, 0.4f, 0.7f).normalized * r,
            };
            Compare(planet, sites, "planet");
        }

        [Test, Category("Perf"), Explicit("records timings only")]
        public void Gpu_RequestLookup_Timing_4096Columns()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWorldPath);
            Assert.IsNotNull(world, kWorldPath);
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kComputePath);
            var reqs = new List<TerrainGpuSampler.Request>();
            for (int z = 0; z < 64; z++)
                for (int x = 0; x < 64; x++)
                    reqs.Add(new TerrainGpuSampler.Request { origin = new Vector3(x, -40f, z), step = 0.5f, countX = 1, countY = 400, countZ = 1 });
            var timings = new string[2];
            using (var sampler = new TerrainGpuSampler(cs))
            using (var buf = new ComputeBuffer(4096 * 400, sizeof(float)))
            {
                sampler.RefreshWorldParams(world);
                var one = new float[1];
                for (int mode = 0; mode < 2; mode++)
                {
                    sampler.UseLinearRequestLookup = mode == 0;
                    var ms = new List<string>();
                    for (int run = 0; run < 4; run++)
                    {
                        var sw = Stopwatch.StartNew();
                        Assert.IsTrue(sampler.DispatchGrids(reqs, buf, out _));
                        buf.GetData(one, 0, 0, 1);
                        sw.Stop();
                        if (run > 0) ms.Add(sw.Elapsed.TotalMilliseconds.ToString("F1"));
                    }
                    timings[mode] = string.Join(", ", ms);
                }
            }
            UnityEngine.Debug.Log($"[RequestLookupTests] linear ms: {timings[0]}; binary ms: {timings[1]}");
        }
    }
}
