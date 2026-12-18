using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Task 2 of the water field: WaterColumnsGpu.BuildTile (GPU extraction from the terrain's GPU density sampler)
    // against WaterGrid.BuildCpu on the same tile. Same world and caves setup as CaveGpuParityTests.
    public class WaterColumnsGpuTests
    {
        const string kWorldPath = "Assets/TerrainGen/Config/BiomeWorld.asset";
        const string kComputePath = "Assets/TerrainGen/Shaders/Compute/TerrainDensity.compute";
        const string kExtractPath = "Assets/TerrainGen/Shaders/Water/Field/WaterColumns.compute";

        readonly List<Object> _made = new List<Object>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var o in _made) if (o != null) Object.DestroyImmediate(o);
            _made.Clear();
        }

        [Test, Category("GPU")]
        public void GpuColumns_MatchCpu_CaveSite()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWorldPath);
            Assert.IsNotNull(asset, kWorldPath);
            var world = Object.Instantiate(asset);
            _made.Add(world);
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            world.caves = s;
            var net = s.Network(CaveFrame.Flat, world);

            // the first skylight of the default seed
            var sites = new List<CaveSite>[5];
            for (int k = 0; k < 5; k++) sites[k] = new List<CaveSite>();
            CaveLab.FindSites(s, net, Vector2.zero, 1500f, sites);
            var skylights = sites[(int)CaveSiteKind.Skylight];
            Assert.Greater(skylights.Count, 0, "no skylight within 1500 m");
            CaveSite site = skylights[0];
            Assert.IsTrue(net.TrySkylight(site.node, out Vector3 basePt, out _, out float top), "skylight geometry");

            float bottom = basePt.y - 20f, scanTop = bottom + 200f;   // a realistic 200 m band, the grid both paths share
            var origin = new Vector3(Mathf.Floor(basePt.x) - 32f, bottom, Mathf.Floor(basePt.z) - 32f);
            var cpu = new WaterGrid(origin, 64, 1f, scanTop);
            var gpu = new WaterGrid(origin, 64, 1f, scanTop);

            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kComputePath);
            var extract = AssetDatabase.LoadAssetAtPath<ComputeShader>(kExtractPath);
            Assert.IsNotNull(cs, kComputePath);
            Assert.IsNotNull(extract, kExtractPath);

            cpu.BuildCpu(world, 0, 0, 63, 63);

            using (var sampler = new TerrainGpuSampler(cs))
            {
                sampler.RefreshWorldParams(world);
                Assert.IsTrue(sampler.IsWorldGpuCapable, "the world did not resolve to GPU leaves");
                Assert.IsTrue(WaterColumnsGpu.BuildTile(sampler, extract, gpu, 0, 0, world), "BuildTile failed");
                var times = new List<double>();
                for (int rep = 0; rep < 5; rep++)
                {
                    var sw = Stopwatch.StartNew();
                    Assert.IsTrue(WaterColumnsGpu.BuildTile(sampler, extract, gpu, 0, 0, world));
                    times.Add(sw.Elapsed.TotalMilliseconds);
                }
                string ts = string.Join(", ", times.ConvertAll(x => x.ToString("F0")));
                UnityEngine.Debug.Log($"[WaterColumnsGpuTests] BuildTile x5 ms: {ts}; last split: density submit {WaterColumnsGpu.LastDensityMs:F1}, extract+readback {WaterColumnsGpu.LastExtractMs:F1}, hardness+link {WaterColumnsGpu.LastTailMs:F1}; scan {bottom:F0}..{scanTop:F0} m");
                WaterColumnsGpu.ScanRange(world, s, out float rLo, out float rHi);
                UnityEngine.Debug.Log($"[WaterColumnsGpuTests] ScanRange(world): {rLo:F0}..{rHi:F0} m (world-wide, conservative)");
            }

            int cols = 64 * 64, sameCount = 0, intervals = 0, floorOk = 0, ceilOk = 0, bothOk = 0, withLayers = 0;
            float worstDiff = 0f; int worstCol = -1;
            for (int c = 0; c < cols; c++)
            {
                if (cpu.RawCounts[c] > 0) withLayers++;
                if (cpu.RawCounts[c] != gpu.RawCounts[c]) { if (worstCol < 0) worstCol = c; continue; }
                sameCount++;
                for (int l = 0; l < WaterColumns.Layers; l++)
                {
                    int idx = c * WaterColumns.Layers + l;
                    if ((cpu.Flags[idx] & WaterColumns.FlagValid) == 0 && (gpu.Flags[idx] & WaterColumns.FlagValid) == 0) continue;
                    intervals++;
                    float df = Mathf.Abs(cpu.Floor[idx] - gpu.Floor[idx]);
                    float dc = Mathf.Abs(cpu.Ceil[idx] - gpu.Ceil[idx]);
                    if (cpu.Ceil[idx] > 1e5f && gpu.Ceil[idx] > 1e5f) dc = 0f;
                    bool fOk = df <= 1e-3f, cOk = dc <= 1e-3f;
                    if (fOk) floorOk++;
                    if (cOk) ceilOk++;
                    if (fOk && cOk && cpu.Flags[idx] == gpu.Flags[idx]) bothOk++;
                    if (Mathf.Max(df, dc) > worstDiff) { worstDiff = Mathf.Max(df, dc); worstCol = c; }
                }
            }
            int manningOk = 0;
            for (int c = 0; c < cols; c++) if (Mathf.Abs(cpu.Manning[c] - gpu.Manning[c]) < 1e-6f) manningOk++;
            int linkSame = 0, linkTotal = 0;
            for (int i = 0; i < cpu.Links.Length; i++)
            {
                if ((cpu.Flags[i] & WaterColumns.FlagValid) == 0 && (gpu.Flags[i] & WaterColumns.FlagValid) == 0) continue;
                linkTotal++;
                if (cpu.Links[i] == gpu.Links[i]) linkSame++;
            }
            float sameFrac = sameCount / (float)cols, bothFrac = intervals > 0 ? bothOk / (float)intervals : 0f;
            float linkFrac = linkTotal > 0 ? linkSame / (float)linkTotal : 0f;
            UnityEngine.Debug.Log($"[WaterColumnsGpuTests] columns with layers {withLayers}/{cols}; equal raw counts {sameFrac:P2}; " +
                $"intervals {intervals}: floor ok {floorOk}, ceil ok {ceilOk}, floor+ceil+flags ok {bothFrac:P2}; links equal {linkFrac:P2} of {linkTotal}; " +
                $"Manning equal {manningOk}/{cols}; worst column {worstCol} (i {worstCol % 64}, j {worstCol / 64}) diff {worstDiff:E2}");
            Assert.Greater(withLayers, 0, "no open-air columns in the tile: parity proves nothing");
            Assert.GreaterOrEqual(sameFrac, 0.995f, "equal raw counts");
            Assert.GreaterOrEqual(bothOk / (float)intervals, 0.99f, "floor/ceil within 1e-3 m");
            Assert.GreaterOrEqual(linkFrac, 0.99f, "links");
            Assert.AreEqual(cols, manningOk, "Manning");
        }
    }
}
