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
        const string kSimPath = "Assets/TerrainGen/Shaders/Water/Field/WaterFieldSim.compute";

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

        // ------------------------------------------------------------------ perf Task 6: links on the GPU, async mirror

        // Layer stacks (floor, ceil pairs, bottom up) from WaterColumnsTests' link cases, plus exact edges: a floor at
        // exactly b + StepUp and an overlap of exactly MinGap.
        static readonly float[][] Stacks =
        {
            new[] { 0f, 10f },                              // a plain layer
            new[] { -5f, 10f, 0.8f, 10f, 3f, 10f },         // step-up: highest floor within StepUp
            new[] { 4f, 10f, 2f, 10f },                     // nothing within StepUp: lowest overlapping
            new[] { -10f, 0.5f, 5f, 10f },                  // overlap below MinGap rejected
            new[] { -10f, 0.5f },                           // only a sub-MinGap overlap
            new[] { 0f, 20f, 30f, 1e6f },                   // cave layer under a sky layer
            new[] { -20f, -8.5f, 0f, 1e6f },                // cliff: a deep layer and the top
            new[] { 1f, 10f },                              // floor exactly at 0 + StepUp
            new[] { -10f, 1.2f, 3f, 1e6f },                 // overlap exactly MinGap with [0, 10]
        };

        static uint Hash(uint x)
        {
            x ^= x >> 16; x *= 0x7feb352dU; x ^= x >> 15; x *= 0x846ca68bU; x ^= x >> 16;
            return x;
        }
        static float Rand(ref uint h) { h = Hash(h + 0x9e3779b9U); return (h & 0xffffff) / 16777216f; }

        // 64 x 64 columns: the stacks above tiled, every third column hash-random (garbage in invalid slots too).
        static WaterGrid LinkCaseGrid(uint seed)
        {
            var g = new WaterGrid(Vector3.zero, 64, 1f, 100f);
            int L = WaterColumns.Layers;
            for (int j = 0; j < 64; j++)
                for (int i = 0; i < 64; i++)
                {
                    uint h = Hash(seed * 7919u + (uint)(j * 64 + i));
                    int dst = g.Index(i, j, 0);
                    if (h % 3 != 0)
                    {
                        var st = Stacks[(h / 3) % (uint)Stacks.Length];
                        for (int l = 0; l * 2 < st.Length; l++)
                        {
                            g.Floor[dst + l] = st[l * 2]; g.Ceil[dst + l] = st[l * 2 + 1];
                            g.Flags[dst + l] = WaterColumns.FlagValid | (st[l * 2 + 1] > 1e5f ? WaterColumns.FlagSky : 0u);
                        }
                        continue;
                    }
                    float y = -6f + 4f * Rand(ref h);
                    for (int l = 0; l < L; l++)
                    {
                        float fl = y, ce = y + 0.5f + 5f * Rand(ref h);
                        if (Rand(ref h) < 0.2f) ce = 1e6f;
                        g.Floor[dst + l] = fl; g.Ceil[dst + l] = ce;
                        uint f = Rand(ref h) < 0.8f ? WaterColumns.FlagValid : 0u;
                        if (Rand(ref h) < 0.2f) f |= WaterColumns.FlagDrain;
                        if (ce > 1e5f) f |= WaterColumns.FlagSky;
                        g.Flags[dst + l] = f;
                        y = ce > 1e5f ? y + 3f : ce + 0.3f + 2f * Rand(ref h);
                    }
                }
            return g;
        }

        static WaterGrid Copy(WaterGrid g)
        {
            var c = new WaterGrid(g.Origin, g.N, g.Cell, g.ScanTop);
            System.Array.Copy(g.Floor, c.Floor, g.Floor.Length); System.Array.Copy(g.Ceil, c.Ceil, g.Ceil.Length);
            System.Array.Copy(g.Flags, c.Flags, g.Flags.Length); System.Array.Copy(g.Links, c.Links, g.Links.Length);
            System.Array.Copy(g.Manning, c.Manning, g.Manning.Length);
            return c;
        }

        static ComputeShader Load(string path)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(path);
            Assert.IsNotNull(cs, path);
            return cs;
        }

        [Test, Category("GPU")]
        public void GpuLink_MatchesCpuLink()
        {
            var g = LinkCaseGrid(1u);
            var oracle = Copy(g);
            WaterColumns.Link(oracle, 0, 0, 63, 63);
            using (var sim = new WaterFieldSim(Load(kSimPath), g, uploadGrid: false))
            using (var mirror = new WaterColumnsMirror(Load(kExtractPath)))
            {
                Assert.IsTrue(mirror.Available, "CSLink / CSPackMirror");
                sim.Upload(0, 0, 63, 63, links: false);
                mirror.Link(sim, new RectInt(0, 0, 64, 64));
                var links = new uint[sim.Count];
                sim.LinksBuffer.GetData(links);
                int bad = 0, first = -1, valid = 0;
                for (int k = 0; k < links.Length; k++)
                {
                    if ((g.Flags[k] & WaterColumns.FlagValid) != 0) valid++;
                    if (links[k] != oracle.Links[k]) { bad++; if (first < 0) first = k; }
                }
                UnityEngine.Debug.Log($"[WaterColumnsGpuTests] GPU links: {bad} of {links.Length} differ ({valid} valid)" +
                                      (first >= 0 ? $"; first {first}: gpu {links[first]:X8} cpu {oracle.Links[first]:X8}" : ""));
                Assert.Greater(valid, 1000);
                Assert.AreEqual(0, bad, "GPU links == WaterColumns.Link");
            }
        }

        [Test, Category("GPU")]
        public void Mirror_FifoLastWriteWins()
        {
            var g = LinkCaseGrid(2u);
            var a = new RectInt(4, 4, 20, 20);
            var tags = new List<int>();
            using (var sim = new WaterFieldSim(Load(kSimPath), g, uploadGrid: false))
            using (var mirror = new WaterColumnsMirror(Load(kExtractPath)))
            {
                Assert.IsTrue(mirror.Available);
                sim.Upload(0, 0, 63, 63, links: false);
                mirror.Link(sim, new RectInt(0, 0, 64, 64));
                mirror.Request(sim, null, a, a, 1);
                // second state: column (10, 10) loses its layers, on the GPU
                int dst = g.Index(10, 10, 0);
                for (int l = 0; l < WaterColumns.Layers; l++) g.Flags[dst + l] = 0u;
                var oracle = Copy(g);
                WaterColumns.Link(oracle, 0, 0, 63, 63);
                sim.Upload(10, 10, 10, 10, links: false);
                mirror.Link(sim, a);
                mirror.Request(sim, null, a, a, 2);
                Assert.AreEqual(2, mirror.Pending);
                // scribble the CPU copy inside A: the mirror must overwrite it
                for (int j = a.y; j < a.yMax; j++)
                    for (int i = a.x; i < a.xMax; i++)
                        for (int l = 0; l < WaterColumns.Layers; l++) { g.Links[g.Index(i, j, l)] = 0x01020304u; g.Flags[g.Index(i, j, l)] = 0xffu; }
                mirror.ApplyAllNow(g, tags);
                Assert.AreEqual(0, mirror.Pending);
                CollectionAssert.AreEqual(new[] { 1, 2 }, tags);
                int bad = 0;
                for (int j = a.y; j < a.yMax; j++)
                    for (int i = a.x; i < a.xMax; i++)
                        for (int l = 0; l < WaterColumns.Layers; l++)
                        {
                            int k = g.Index(i, j, l);
                            if (g.Links[k] != oracle.Links[k] || g.Flags[k] != oracle.Flags[k] || g.Floor[k] != oracle.Floor[k]) bad++;
                        }
                Assert.AreEqual(0u, g.Flags[dst], "the later request wins");
                Assert.AreEqual(0, bad, "A holds the second state");
            }
        }
    }
}
