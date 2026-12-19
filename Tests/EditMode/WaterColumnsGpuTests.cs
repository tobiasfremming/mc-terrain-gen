using System.Collections.Generic;
using System.Diagnostics;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The water field's GPU column build: WaterColumnsGpuBuilder (GPU extraction from the terrain's GPU density sampler
    // straight into the sim) against WaterGrid.BuildCpu, the GPU links and the ordered async mirror (WaterColumnsMirror).
    public class WaterColumnsGpuTests
    {
        const string kWorldPath = "Assets/TerrainGen/Config/BiomeWorld.asset";
        const string kComputePath = "Assets/TerrainGen/Shaders/Compute/TerrainDensity.compute";
        const string kExtractPath = "Assets/TerrainGen/Shaders/Water/Field/WaterColumns.compute";
        const string kSimPath = "Assets/TerrainGen/Shaders/Water/Field/WaterFieldSim.compute";

        readonly List<Object> _made = new List<Object>();
        readonly List<WaterField> _hosts = new List<WaterField>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var h in _hosts) if (h != null) h.End();
            _hosts.Clear();
            foreach (var o in _made) if (o != null) Object.DestroyImmediate(o);
            _made.Clear();
        }

        // BiomeWorld with default caves, and the base of the first skylight of the default seed (the cave site).
        BiomeDensityField CaveSiteWorld(out Vector3 basePt)
        {
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWorldPath);
            Assert.IsNotNull(asset, kWorldPath);
            var world = Object.Instantiate(asset);
            _made.Add(world);
            var s = ScriptableObject.CreateInstance<CaveSettings>();
            _made.Add(s);
            world.caves = s;
            var net = s.Network(CaveFrame.Flat, world);
            var sites = new List<CaveSite>[5];
            for (int k = 0; k < 5; k++) sites[k] = new List<CaveSite>();
            CaveLab.FindSites(s, net, Vector2.zero, 1500f, sites);
            var skylights = sites[(int)CaveSiteKind.Skylight];
            Assert.Greater(skylights.Count, 0, "no skylight within 1500 m");
            Assert.IsTrue(net.TrySkylight(skylights[0].node, out basePt, out _, out _), "skylight geometry");
            return world;
        }

        // A WaterField on `world` with the GPU tile build (densityShader + columnsShader), not begun.
        WaterField GpuHost(DensityField world, float window, Vector3 centre)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var go = new GameObject("WaterColumnsGpuTest");
            _made.Add(go);
            var viewer = new GameObject("viewer");
            _made.Add(viewer);
            viewer.transform.position = centre;
            var w = go.AddComponent<WaterField>();
            _hosts.Add(w);
            w.simShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(kSimPath);
            w.columnsShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(kExtractPath);
            w.densityShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(kComputePath);
            Assert.IsNotNull(w.simShader, kSimPath);
            Assert.IsNotNull(w.columnsShader, kExtractPath);
            Assert.IsNotNull(w.densityShader, kComputePath);
            w.field = world;
            w.viewer = viewer.transform;
            w.windowSize = window;
            return w;
        }

        // Perf Task 7: a 512 m BiomeWorld window (64 tiles) at the cave site with the GPU tile build. Begin + BuildAllNow,
        // then a progressive build through Tick (one GPU tile per frame) with a Stopwatch around every Tick: the worst
        // single-frame main-thread ms is the hitch a player feels while the window builds. Uses only WaterField's public
        // API, so it runs on the code before and after the change. Run on demand.
        [Test, Explicit, Category("GPU")]
        public void Perf_GpuWindow_Ms()
        {
            var world = CaveSiteWorld(out Vector3 basePt);
            var w = GpuHost(world, 512f, basePt);
            var sw = Stopwatch.StartNew();
            w.Begin(basePt);
            w.BuildAllNow();
            double allNow = sw.Elapsed.TotalMilliseconds;
            Assert.IsTrue(w.Ready, "BuildAllNow");
            w.End();

            w.Begin(basePt);
            var frames = new List<double>();
            var total = Stopwatch.StartNew();
            while (!w.Ready && total.Elapsed.TotalSeconds < 120)
            {
                sw.Restart();
                w.Tick(0.02f);
                frames.Add(sw.Elapsed.TotalMilliseconds);
                System.Threading.Thread.Sleep(1);
            }
            Assert.IsTrue(w.Ready, "progressive build finished within 120 s");
            var sorted = new List<double>(frames);
            sorted.Sort();
            double worst = sorted[sorted.Count - 1], median = sorted[sorted.Count / 2], sum = 0;
            foreach (double f in frames) sum += f;
            UnityEngine.Debug.Log($"[WaterColumnsGpuTests] perf 512 m GPU window ({w.TileCount} tiles): Begin + BuildAllNow {allNow:F0} ms; " +
                $"progressive {frames.Count} Ticks, worst {worst:F1} ms, median {median:F1} ms, Tick sum {sum:F0} ms, wall {total.Elapsed.TotalMilliseconds:F0} ms");
        }

        // A 3 m carve at the cave site, through the skylight's floor: the edits and the modified world (base + physical edits).
        ModifiedDensityField CarvedCaveSite(BiomeDensityField world, Vector3 basePt, out TerrainModificationSystem mods, out Vector3 centre)
        {
            mods = new TerrainModificationSystem(0.5f, 10f) { baseField = world };
            var mf = ModifiedDensityField.Create(world, mods.physical);
            _made.Add(mf);
            centre = new Vector3(Mathf.Floor(basePt.x), basePt.y, Mathf.Floor(basePt.z));
            mods.CarveSphere(centre, 3f, true);
            Assert.IsFalse(mods.physical.IsEmpty, "the carve removed rock");
            return mf;
        }

        // Perf Task 8: an edited 64 x 64 tile at the cave site (a 3 m carve at the tile's centre, 200 m band). Before: the
        // whole tile is built on the CPU from the modified field (WaterGrid.BuildCpu, as the worker does). Run on demand.
        [Test, Explicit, Category("GPU")]
        public void Perf_EditedTile_Ms()
        {
            var world = CaveSiteWorld(out Vector3 basePt);
            var mf = CarvedCaveSite(world, basePt, out _, out Vector3 centre);
            float bottom = basePt.y - 20f;
            var g = new WaterGrid(new Vector3(centre.x - 32f, bottom, centre.z - 32f), 64, 1f, bottom + 200f);
            var full = new List<double>();
            for (int rep = 0; rep < 3; rep++)
            {
                var sw = Stopwatch.StartNew();
                g.BuildCpu(mf, 0, 0, 63, 63, 6, false);
                full.Add(sw.Elapsed.TotalMilliseconds);
            }
            UnityEngine.Debug.Log($"[WaterColumnsGpuTests] perf edited tile: full-tile BuildCpu x3 ms: {string.Join(", ", full.ConvertAll(x => x.ToString("F1")))}; " +
                $"scan {bottom:F0}..{bottom + 200f:F0} m");
        }

        // Perf Task 7: WaterColumnsGpuBuilder (GPU extraction straight into the sim, Manning and links on the GPU, the async
        // mirror) against WaterGrid.BuildCpu on the same tile. Same world and caves setup as CaveGpuParityTests.
        [Test, Category("GPU")]
        public void GpuColumns_MatchCpu_CaveSite()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var world = CaveSiteWorld(out Vector3 basePt);

            float bottom = basePt.y - 20f, scanTop = bottom + 200f;   // a realistic 200 m band, the grid both paths share
            var origin = new Vector3(Mathf.Floor(basePt.x) - 32f, bottom, Mathf.Floor(basePt.z) - 32f);
            var cpu = new WaterGrid(origin, 64, 1f, scanTop);
            var gpu = new WaterGrid(origin, 64, 1f, scanTop);

            var cs = Load(kComputePath);
            var extract = Load(kExtractPath);

            cpu.BuildCpu(world, 0, 0, 63, 63);

            var tags = new List<int>();
            using (var sampler = new TerrainGpuSampler(cs))
            using (var sim = new WaterFieldSim(Load(kSimPath), gpu, uploadGrid: false))
            using (var mirror = new WaterColumnsMirror(extract))
            using (var builder = new WaterColumnsGpuBuilder(extract, sim, mirror))
            {
                sampler.RefreshWorldParams(world);
                Assert.IsTrue(sampler.IsWorldGpuCapable, "the world did not resolve to GPU leaves");
                Assert.IsTrue(builder.Available, "CSExtract / CSLink / CSPackMirror");
                Assert.IsTrue(builder.Dispatch(sampler, gpu, 0, 0, world, out bool cpuManning), "Dispatch failed");
                Assert.IsFalse(cpuManning, "a flat biome world weighs its Manning on the GPU");
                mirror.ApplyAllNow(gpu, tags);
                CollectionAssert.AreEqual(new[] { 0 }, tags, "one request, tagged with the tile index");
                var dispatchMs = new List<double>();
                var withWait = new List<double>();
                for (int rep = 0; rep < 5; rep++)
                {
                    var sw = Stopwatch.StartNew();
                    Assert.IsTrue(builder.Dispatch(sampler, gpu, 0, 0, world, out _));
                    dispatchMs.Add(builder.LastDispatchMs);
                    mirror.ApplyAllNow(gpu, null);
                    withWait.Add(sw.Elapsed.TotalMilliseconds);
                }
                UnityEngine.Debug.Log($"[WaterColumnsGpuTests] Dispatch x5 main-thread ms: {string.Join(", ", dispatchMs.ConvertAll(x => x.ToString("F1")))}; " +
                    $"dispatch + blocking mirror wait ms: {string.Join(", ", withWait.ConvertAll(x => x.ToString("F0")))}; scan {bottom:F0}..{scanTop:F0} m");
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

        // Task 6 gap: a request whose owned rect lies strictly inside its rect, with a raw-count buffer. Inside owned, every
        // field (and RawCounts) is taken over; in the rest of the rect only Links; outside the rect nothing.
        [Test, Category("GPU")]
        public void Mirror_PartialOwned_TakesRawOnlyInOwned()
        {
            var g = LinkCaseGrid(3u);
            for (int c = 0; c < g.Manning.Length; c++) g.Manning[c] = 0.03f + c * 1e-6f;
            var oracle = Copy(g);
            WaterColumns.Link(oracle, 0, 0, 63, 63);
            var rect = new RectInt(8, 8, 24, 24);
            var owned = new RectInt(12, 14, 10, 6);
            var rawData = new int[64 * 64];
            for (int c = 0; c < rawData.Length; c++) rawData[c] = 1 + (int)(Hash((uint)c) % 7u);
            var tags = new List<int>();
            using (var sim = new WaterFieldSim(Load(kSimPath), g, uploadGrid: false))
            using (var mirror = new WaterColumnsMirror(Load(kExtractPath)))
            {
                Assert.IsTrue(mirror.Available);
                var raw = new ComputeBuffer(64 * 64, sizeof(int));
                try
                {
                    raw.SetData(rawData);
                    sim.Upload(0, 0, 63, 63, links: false);
                    mirror.Link(sim, new RectInt(0, 0, 64, 64));
                    mirror.Request(sim, raw, rect, owned, 5);
                    // scribble the whole CPU copy
                    for (int k = 0; k < g.Floor.Length; k++) { g.Floor[k] = -123f; g.Ceil[k] = -456f; g.Flags[k] = 0xffu; g.Links[k] = 0x01020304u; }
                    for (int c = 0; c < g.Manning.Length; c++) { g.Manning[c] = -1f; g.RawCounts[c] = -7; }
                    mirror.ApplyAllNow(g, tags);
                }
                finally { raw.Release(); }
            }
            CollectionAssert.AreEqual(new[] { 5 }, tags);
            int badLinks = 0, badOwned = 0, badOutside = 0, owned_ = 0;
            for (int j = 0; j < 64; j++)
                for (int i = 0; i < 64; i++)
                {
                    bool inRect = rect.Contains(new Vector2Int(i, j)), inOwned = owned.Contains(new Vector2Int(i, j));
                    int c = j * 64 + i;
                    if (inOwned) owned_++;
                    for (int l = 0; l < WaterColumns.Layers; l++)
                    {
                        int k = g.Index(i, j, l);
                        if (g.Links[k] != (inRect ? oracle.Links[k] : 0x01020304u)) badLinks++;
                        bool cols = inOwned
                            ? g.Floor[k] == oracle.Floor[k] && g.Ceil[k] == oracle.Ceil[k] && g.Flags[k] == oracle.Flags[k]
                            : g.Floor[k] == -123f && g.Ceil[k] == -456f && g.Flags[k] == 0xffu;
                        if (!cols) { if (inOwned) badOwned++; else badOutside++; }
                    }
                    bool col = inOwned ? g.Manning[c] == oracle.Manning[c] && g.RawCounts[c] == rawData[c]
                                       : g.Manning[c] == -1f && g.RawCounts[c] == -7;
                    if (!col) { if (inOwned) badOwned++; else badOutside++; }
                }
            Assert.AreEqual(60, owned_);
            Assert.AreEqual(0, badLinks, "Links over the rect only");
            Assert.AreEqual(0, badOwned, "Floor/Ceil/Flags/Manning/RawCounts inside owned");
            Assert.AreEqual(0, badOutside, "nothing but Links outside owned");
        }

        // Perf Task 7: a WaterField whose tiles are all built on the GPU (BiomeWorld, cave site), progressively through Tick,
        // ends with CPU links equal to a fresh CPU link of the final arrays, and with its CPU columns equal to the GPU's.
        [Test, Category("GPU")]
        public void GpuWindow_LinksEqualFreshLink()
        {
            var world = CaveSiteWorld(out Vector3 basePt);
            var w = GpuHost(world, 128f, basePt);
            w.Begin(basePt);
            Assert.IsFalse(w.Ready, "tiles pending after Begin");
            var sw = Stopwatch.StartNew();
            while (!w.Ready && sw.Elapsed.TotalSeconds < 60) { w.Tick(0.02f); System.Threading.Thread.Sleep(1); }
            Assert.IsTrue(w.Ready, "every tile lands through Tick");
            Assert.AreEqual(w.TileCount, w.GpuTiles, "every tile was built on the GPU");
            var g = w.Grid;
            var gpuLinks = new uint[w.Sim.Count]; w.Sim.LinksBuffer.GetData(gpuLinks);
            var gpuFlags = new uint[w.Sim.Count]; w.Sim.FlagsBuffer.GetData(gpuFlags);
            var gpuFloor = new float[w.Sim.Count]; w.Sim.FloorBuffer.GetData(gpuFloor);
            var copy = (uint[])g.Links.Clone();
            WaterColumns.Link(g, 0, 0, g.N - 1, g.N - 1);
            int valid = 0;
            foreach (var fl in g.Flags) if ((fl & WaterColumns.FlagValid) != 0) valid++;
            UnityEngine.Debug.Log($"[WaterColumnsGpuTests] GPU window {g.N}x{g.N}: {valid} valid cell-layers, last tile {w.LastGpuTileMs:F1} ms main thread");
            Assert.Greater(valid, g.N * g.N / 2, "the site has open air");
            CollectionAssert.AreEqual(g.Links, copy, "mirrored links == WaterColumns.Link of the final arrays");
            CollectionAssert.AreEqual(g.Links, gpuLinks, "CPU links == the sim's");
            CollectionAssert.AreEqual(g.Flags, gpuFlags, "CPU flags == the sim's");
            CollectionAssert.AreEqual(g.Floor, gpuFloor, "CPU floors == the sim's");
        }

        // Perf Task 7: the hardness table the GPU Manning sums against.
        [Test]
        public void BiomeHardness_SlotsAndWrappers()
        {
            Biome B(float h) { var b = ScriptableObject.CreateInstance<Biome>(); _made.Add(b); b.hardness = h; return b; }
            var w = ScriptableObject.CreateInstance<BiomeDensityField>(); _made.Add(w);
            w.biomes = new[] { B(0.8f), null, B(0.2f) };
            CollectionAssert.AreEqual(new[] { 0.8f, 0f, 0.2f }, WaterColumnsGpuBuilder.BiomeHardness(w));
            var m = ScriptableObject.CreateInstance<ModifiedDensityField>(); _made.Add(m);
            m.source = w;
            CollectionAssert.AreEqual(new[] { 0.8f, 0f, 0.2f }, WaterColumnsGpuBuilder.BiomeHardness(m), "through ModifiedDensityField.source");
            var mm = ScriptableObject.CreateInstance<ModifiedDensityField>(); _made.Add(mm);
            mm.source = m;
            Assert.IsNull(WaterColumnsGpuBuilder.BiomeHardness(mm), "a wrapper of a wrapper is not a biome world");
            Assert.IsNull(WaterColumnsGpuBuilder.BiomeHardness(null));
            var nine = new Biome[9];
            for (int i = 0; i < 9; i++) nine[i] = B(i * 0.1f);
            w.biomes = nine;
            Assert.AreEqual(TerrainGpuSampler.MaxBiomes, WaterColumnsGpuBuilder.BiomeHardness(w).Length, "MaxBiomes slots, as the GPU blend");
        }

        // Perf Task 7: WaterColumnsGpu.CpuManning (the GPU build's fallback) gives BuildCpu's Manning inside its rect and
        // leaves the rest alone.
        [Test]
        public void CpuManning_MatchesBuildCpu_InRect()
        {
            var world = CaveSiteWorld(out Vector3 basePt);
            float bottom = basePt.y - 20f;
            var g = new WaterGrid(new Vector3(Mathf.Floor(basePt.x) - 16f, bottom, Mathf.Floor(basePt.z) - 16f), 32, 1f, bottom + 200f);
            g.BuildCpu(world, 0, 0, 31, 31);
            var want = (float[])g.Manning.Clone();
            for (int c = 0; c < g.Manning.Length; c++) g.Manning[c] = -1f;
            var r = new RectInt(8, 4, 16, 20);
            WaterColumnsGpu.CpuManning(g, world, r);
            int bad = 0, layered = 0;
            for (int j = 0; j < 32; j++)
                for (int i = 0; i < 32; i++)
                {
                    int c = j * 32 + i;
                    bool inside = r.Contains(new Vector2Int(i, j));
                    if (inside && g.RawCounts[c] > 0) layered++;
                    if (g.Manning[c] != (inside ? want[c] : -1f)) bad++;
                }
            Assert.Greater(layered, 0, "columns with layers in the rect");
            Assert.AreEqual(0, bad);
        }
    }
}
