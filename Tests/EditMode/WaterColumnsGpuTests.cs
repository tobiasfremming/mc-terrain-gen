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
        const string kCaveSettingsPath = "Assets/TerrainGen/Config/CaveSettings.asset";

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
        // The carve sits ON the floor under basePt: basePt is the skylight's base on the cavern's axis level (TrySkylight),
        // in the cavern's air, where a 3 m sphere removed no rock (2026-12-19 Editor batch: "the carve removed rock").
        // The floor is searched down to 18 m under basePt, inside the 20 m the tests scan under it.
        ModifiedDensityField CarvedCaveSite(BiomeDensityField world, Vector3 basePt, out TerrainModificationSystem mods, out Vector3 centre)
        {
            mods = new TerrainModificationSystem(0.5f, 10f) { baseField = world };
            var mf = ModifiedDensityField.Create(world, mods.physical);
            _made.Add(mf);
            float cx = Mathf.Floor(basePt.x), cz = Mathf.Floor(basePt.z);
            float floorY = TopSurface(world, cx, cz, basePt.y - 18f, basePt.y);
            Assert.IsFalse(float.IsNaN(floorY), "a cavern floor under the skylight's base");
            centre = new Vector3(cx, floorY, cz);
            mods.CarveSphere(centre, 3f, true);
            Assert.IsFalse(mods.physical.IsEmpty, "the carve removed rock");
            return mf;
        }

        // Perf Task 8: an edited 64 x 64 tile at the cave site (a 3 m carve at the tile's centre, 200 m band). Before: the
        // whole tile is built on the CPU from the modified field (WaterGrid.BuildCpu, as the worker does). After: the GPU
        // builds the tile and the CPU redoes only its edited columns (EditedColumnRect), timed the same way; plus the real
        // patch job's BuildCpu in a WaterField over the same edits (LastPatchMs, that window's own scan band). Run on demand.
        [Test, Explicit, Category("GPU")]
        public void Perf_EditedTile_Ms()
        {
            var world = CaveSiteWorld(out Vector3 basePt);
            var mf = CarvedCaveSite(world, basePt, out var mods, out Vector3 centre);
            float bottom = basePt.y - 20f;
            var g = new WaterGrid(new Vector3(centre.x - 32f, bottom, centre.z - 32f), 64, 1f, bottom + 200f);
            var full = new List<double>();
            for (int rep = 0; rep < 3; rep++)
            {
                var sw = Stopwatch.StartNew();
                g.BuildCpu(mf, 0, 0, 63, 63, 6, false);
                full.Add(sw.Elapsed.TotalMilliseconds);
            }
            Assert.IsTrue(WaterColumnsGpu.EditedColumnRect(mods, g, 0, 0, out RectInt r), "the carve's columns");
            var patch = new List<double>();
            for (int rep = 0; rep < 3; rep++)
            {
                var sc = WaterColumnsGpu.RectScratch(g, r);
                var sw = Stopwatch.StartNew();
                sc.BuildCpu(mf, 0, 0, r.width - 1, r.height - 1, 6, false);
                patch.Add(sw.Elapsed.TotalMilliseconds);
            }
            var w = GpuHost(mf, 64f, basePt);
            w.modifications = mods;
            w.Begin(basePt);
            w.BuildAllNow();
            Assert.IsTrue(w.Ready, "BuildAllNow");
            Assert.AreEqual(1, w.PatchedTiles, "the tile was patched");
            UnityEngine.Debug.Log($"[WaterColumnsGpuTests] perf edited tile: full-tile BuildCpu x3 ms: {string.Join(", ", full.ConvertAll(x => x.ToString("F1")))}; " +
                $"edited rect {r.width}x{r.height} ({r.width * r.height} of 4096 columns) BuildCpu x3 ms: {string.Join(", ", patch.ConvertAll(x => x.ToString("F1")))}; " +
                $"scan {bottom:F0}..{bottom + 200f:F0} m; WaterField patch job {w.LastPatchMs:F1} ms (scan {w.Grid.Origin.y:F0}..{w.Grid.ScanTop:F0} m)");
        }

        // The unedited GPU build of a window: an empty edit system, so no tile reads any edit and every column is the GPU's.
        WaterGrid UneditedGpuBuild(DensityField f, float window, Vector3 centre)
        {
            var plain = GpuHost(f, window, centre);
            plain.modifications = new TerrainModificationSystem(0.5f, 10f);
            plain.Begin(centre);
            plain.BuildAllNow();
            Assert.IsTrue(plain.Ready, "unedited GPU build");
            Assert.AreEqual(plain.TileCount, plain.GpuTiles, "unedited: every tile on the GPU");
            Assert.AreEqual(0, plain.PatchedTiles, "unedited: no patches");
            var g = plain.Grid;
            plain.End();   // the grid object stays intact
            return g;
        }

        static WaterGrid FullCpu(WaterGrid like, DensityField f)
        {
            var c = new WaterGrid(like.Origin, like.N, like.Cell, like.ScanTop) { ScanStep = like.ScanStep };
            c.BuildCpu(f, 0, 0, like.N - 1, like.N - 1);
            return c;
        }

        static bool SameColumn(WaterGrid a, WaterGrid b, int i, int j)
        {
            int c = j * a.N + i;
            if (a.RawCounts[c] != b.RawCounts[c]) return false;
            for (int l = 0; l < WaterColumns.Layers; l++)
            {
                int k = a.Index(i, j, l);
                if (a.Floor[k] != b.Floor[k] || a.Ceil[k] != b.Ceil[k] || a.Flags[k] != b.Flags[k]) return false;
            }
            return true;
        }

        // Perf Task 8: an edited GPU tile is built on the GPU and only its edited columns (EditedColumnRect R) are redone on
        // the CPU. Inside R the columns equal a CPU BuildCpu of the modified field exactly; outside R they equal an unedited
        // GPU build exactly, and there CPU(modified) == CPU(base) (R is conservative); the links equal WaterColumns.Link.
        [Test, Category("GPU")]
        public void HybridTile_EditedColumnsCpu_RestGpu()
        {
            var world = CaveSiteWorld(out Vector3 basePt);
            var mf = CarvedCaveSite(world, basePt, out var mods, out _);
            var gpu = UneditedGpuBuild(mf, 64f, basePt);

            var w = GpuHost(mf, 64f, basePt);
            w.modifications = mods;
            w.Begin(basePt);
            w.BuildAllNow();
            Assert.IsTrue(w.Ready, "BuildAllNow");
            Assert.AreEqual(1, w.GpuTiles, "the edited tile was built on the GPU");
            Assert.AreEqual(1, w.PatchedTiles, "and patched");
            var g = w.Grid;
            Assert.AreEqual(gpu.Origin, g.Origin, "same window");
            Assert.AreEqual(gpu.ScanTop, g.ScanTop, "same band");
            Assert.IsTrue(WaterColumnsGpu.EditedColumnRect(mods, g, 0, 0, out RectInt R), "edited rect");
            Assert.IsFalse(WaterColumnsGpu.PatchTooLarge(R, WaterColumnsGpu.TileRect(g.N, 0, 0)), "a patch, not a whole CPU tile");

            var cpuMod = FullCpu(g, mf);
            var cpuBase = FullCpu(g, world);
            int inside = 0, badInside = 0, badOutside = 0, notConservative = 0, changed = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    if (R.Contains(new Vector2Int(i, j)))
                    {
                        inside++;
                        if (!SameColumn(g, cpuMod, i, j)) badInside++;
                        if (!SameColumn(cpuMod, cpuBase, i, j)) changed++;
                    }
                    else
                    {
                        if (!SameColumn(g, gpu, i, j)) badOutside++;
                        if (!SameColumn(cpuMod, cpuBase, i, j)) notConservative++;
                    }
                }
            var links = (uint[])g.Links.Clone();
            WaterColumns.Link(g, 0, 0, g.N - 1, g.N - 1);
            var simLinks = new uint[w.Sim.Count];
            w.Sim.LinksBuffer.GetData(simLinks);
            UnityEngine.Debug.Log($"[WaterColumnsGpuTests] hybrid tile: R {R} ({inside} columns, {changed} changed by the carve); bad inside {badInside}, " +
                $"bad outside {badOutside}, modified != base outside R {notConservative}; patch job {w.LastPatchMs:F1} ms");
            Assert.Greater(changed, 0, "the carve changed columns inside R");
            Assert.AreEqual(0, badInside, "inside R: CPU BuildCpu of the modified field");
            Assert.AreEqual(0, notConservative, "outside R the edits change nothing (R is conservative)");
            Assert.AreEqual(0, badOutside, "outside R: the unedited GPU build");
            CollectionAssert.AreEqual(g.Links, links, "links == WaterColumns.Link of the final arrays");
            CollectionAssert.AreEqual(links, simLinks, "CPU links == the sim's");
        }

        // Perf Task 8: a patch job that throws does not strand its tile: the tile is retried once as a whole CPU tile (which
        // reads the edits itself), so the window becomes Ready with that tile equal to a CPU build of the modified field.
        [Test, Category("GPU")]
        public void HybridTile_PatchThrows_RetriedAsCpuTile()
        {
            var world = CaveSiteWorld(out Vector3 basePt);
            var mf = CarvedCaveSite(world, basePt, out var mods, out _);
            var w = GpuHost(mf, 64f, basePt);
            w.modifications = mods;
            w.FailPatchForTests = t => true;
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error,
                new System.Text.RegularExpressions.Regex(@"\[WaterField\] tile 0 failed to build, retrying on the CPU"));
            w.Begin(basePt);
            w.BuildAllNow();
            Assert.IsTrue(w.Ready, "Ready after the retry");
            Assert.AreEqual(0, w.FailedTiles, "the retry succeeded");
            Assert.AreEqual(0, w.PatchedTiles, "the failed patch was not applied");
            var g = w.Grid;
            var cpu = FullCpu(g, mf);
            int bad = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    if (!SameColumn(g, cpu, i, j)) bad++;
            Assert.AreEqual(0, bad, "the tile is a CPU build of the modified field");
            CollectionAssert.AreEqual(cpu.Links, g.Links, "links");
        }

        // Perf Task 8: EditedColumnRect = the edit regions (16 voxels of 0.5 m = 8 m, aligned to the world) overlapping the
        // tile, each grown by one voxel, in columns padded by 1, unioned over the physical and visual caches, clipped to the
        // tile; false when none overlaps. And the kPatchMaxFraction rule.
        [Test]
        public void EditedColumnRect_PadsRegionsAndClipsToTile()
        {
            var mods = new TerrainModificationSystem(0.5f, 10f);
            var g = new WaterGrid(new Vector3(0f, -10f, 0f), 128, 1f, 10f);
            Assert.IsFalse(WaterColumnsGpu.EditedColumnRect(mods, g, 0, 0, out _), "no edits");
            mods.StampSphere(new Vector3(12f, 0f, 12f), 1f, 0.5f, true);    // region x, z [8, 16): box [7.5, 16.5] -> columns 6..17
            Assert.IsTrue(WaterColumnsGpu.EditedColumnRect(mods, g, 0, 0, out RectInt r));
            Assert.AreEqual(new RectInt(6, 6, 12, 12), r, "padded region");
            Assert.IsFalse(WaterColumnsGpu.EditedColumnRect(mods, g, 0, 1, out _), "tile (0, 1) is far from it");
            mods.StampSphere(new Vector3(44f, 0f, 12f), 1f, 0.5f, false);   // visual: region x [40, 48) -> columns 38..49
            Assert.IsTrue(WaterColumnsGpu.EditedColumnRect(mods, g, 0, 0, out r));
            Assert.AreEqual(new RectInt(6, 6, 44, 12), r, "union over the physical and visual caches");
            mods.StampSphere(new Vector3(62f, 0f, 2f), 1f, 0.5f, true);     // region x [56, 64), z [0, 8): columns 54..65, -2..9
            Assert.IsTrue(WaterColumnsGpu.EditedColumnRect(mods, g, 0, 0, out r));
            Assert.AreEqual(new RectInt(6, 0, 58, 18), r, "clipped to tile 0");
            Assert.IsTrue(WaterColumnsGpu.EditedColumnRect(mods, g, 1, 0, out r), "the grown region reaches into tile 1");
            Assert.AreEqual(new RectInt(64, 0, 2, 10), r, "clipped to tile 1");
            var tile = WaterColumnsGpu.TileRect(g.N, 0, 0);
            Assert.IsFalse(WaterColumnsGpu.PatchTooLarge(new RectInt(0, 0, 64, 32), tile), "exactly half the tile patches");
            Assert.IsTrue(WaterColumnsGpu.PatchTooLarge(new RectInt(0, 0, 64, 33), tile), "over half rebuilds the whole tile");
        }

        // The top surface (solid below, air above) of f's column at (x, z) within [lo, hi]; NaN if none.
        static float TopSurface(DensityField f, float x, float z, float lo, float hi)
        {
            const float step = 0.25f;
            int count = Mathf.CeilToInt((hi - lo) / step) + 1;
            var col = new float[count];
            f.SampleGrid(new Vector3(x, lo, z), 1, count, 1, step, col);
            for (int k = count - 2; k >= 0; k--)
            {
                float d0 = col[k] - f.isoLevel, d1 = col[k + 1] - f.isoLevel;
                if (d0 > 0f && d1 <= 0f) return lo + (k + d0 / (d0 - d1)) * step;
            }
            return float.NaN;
        }

        // Perf Task 8: terrain edits while GPU tiles are queued or in flight. A 128 m window builds progressively; after the
        // first Tick a 3 m carve lands in tile 0, at the centre of an edit region (x, z = 4 mod 8 m with 0.5 m voxels) so the
        // edit's own rebuild rect lies inside the patched rect, and at least 5 m from ScanBand's 9 x 9 surface probes so a
        // later Begin finds the same band. Tick until Ready and the edit's rebuild applied: the grid equals a fresh
        // BuildAllNow of a new window over the same modified field.
        [Test, Category("GPU")]
        public void Edit_WhileGpuTilesInFlight_MatchesFreshBuild()
        {
            var world = CaveSiteWorld(out Vector3 basePt);
            var mods = new TerrainModificationSystem(0.5f, 10f) { baseField = world };
            var mf = ModifiedDensityField.Create(world, mods.physical);
            _made.Add(mf);
            const float window = 128f;
            var w = GpuHost(mf, window, basePt);
            w.modifications = mods;
            w.Begin(basePt);
            var edits = new List<Bounds>();
            mods.RegionModified += (b, physics) => { if (physics) { edits.Add(b); w.OnTerrainEdited(b); } };
            w.Tick(0.02f);
            Assert.IsFalse(w.Ready, "tiles queued / in flight after the first Tick");
            Assert.GreaterOrEqual(w.GpuTiles, 1, "the first Tick dispatched a GPU tile");
            Assert.AreEqual(w.TileCount, w.PendingTiles, "no tile has landed yet (the carve must reach tiles still in flight)");
            var g = w.Grid;

            // the carve site: in tile 0, x and z = 4 mod 8, >= 6 m inside the tile, >= 5 m from every ScanBand probe column
            float half = g.N * g.Cell * 0.5f, probe = 2f * half / 9f;
            Vector3 c = new Vector3(float.NaN, 0f, 0f);
            float bestD = float.PositiveInfinity;
            for (float x = Mathf.Floor((g.Origin.x + 6f) / 8f) * 8f + 4f; x <= g.Origin.x + 58f; x += 8f)
                for (float z = Mathf.Floor((g.Origin.z + 6f) / 8f) * 8f + 4f; z <= g.Origin.z + 58f; z += 8f)
                {
                    if (x < g.Origin.x + 6f || z < g.Origin.z + 6f) continue;
                    float near = float.PositiveInfinity;
                    for (int b = 0; b < 9; b++)
                        for (int a = 0; a < 9; a++)
                        {
                            float px = basePt.x - half + (a + 0.5f) * probe, pz = basePt.z - half + (b + 0.5f) * probe;
                            near = Mathf.Min(near, Mathf.Sqrt((px - x) * (px - x) + (pz - z) * (pz - z)));
                        }
                    if (near < 5f) continue;
                    float y = TopSurface(world, x, z, g.Origin.y + 8f, g.ScanTop - 8f);
                    if (float.IsNaN(y)) continue;
                    float d = (x - g.Origin.x - 32f) * (x - g.Origin.x - 32f) + (z - g.Origin.z - 32f) * (z - g.Origin.z - 32f);
                    if (d < bestD) { bestD = d; c = new Vector3(x, y, z); }
                }
            Assert.IsFalse(float.IsNaN(c.x), "a carve site in tile 0");
            mods.CarveSphere(c, 3f, true);
            Assert.IsFalse(mods.physical.IsEmpty, "the carve removed rock");
            Assert.AreEqual(1, edits.Count, "one edit notification");

            var sw = Stopwatch.StartNew();
            while ((!w.Ready || w.Rebuilds < 1) && sw.Elapsed.TotalSeconds < 60) { w.Tick(0.02f); System.Threading.Thread.Sleep(1); }
            Assert.IsTrue(w.Ready, "every tile lands through Tick");
            Assert.AreEqual(1, w.Rebuilds, "the edit's rebuild applied");
            Assert.AreEqual(w.TileCount, w.GpuTiles, "every tile was built on the GPU");
            Assert.GreaterOrEqual(w.PatchedTiles, 1, "the carved tile redid its edited columns when it landed");

            // the premise: the edit's rebuild rect (OnTerrainEdited's columns) lies inside tile 0's patched rect
            var eb = edits[0];
            int ei0 = Mathf.FloorToInt((eb.min.x - g.Origin.x) / g.Cell) - 1, ei1 = Mathf.FloorToInt((eb.max.x - g.Origin.x) / g.Cell) + 1;
            int ej0 = Mathf.FloorToInt((eb.min.z - g.Origin.z) / g.Cell) - 1, ej1 = Mathf.FloorToInt((eb.max.z - g.Origin.z) / g.Cell) + 1;
            Assert.IsTrue(WaterColumnsGpu.EditedColumnRect(mods, g, 0, 0, out RectInt R), "tile 0's edited rect");
            Assert.IsTrue(ei0 >= R.x && ej0 >= R.y && ei1 < R.xMax && ej1 < R.yMax, $"edit rect [{ei0}..{ei1}] x [{ej0}..{ej1}] inside {R}");

            var fresh = GpuHost(mf, window, basePt);
            fresh.modifications = mods;
            fresh.Begin(basePt);
            fresh.BuildAllNow();
            Assert.IsTrue(fresh.Ready, "fresh BuildAllNow");
            var f = fresh.Grid;
            Assert.AreEqual(f.Origin, g.Origin, "same window");
            Assert.AreEqual(f.ScanTop, g.ScanTop, "same band");
            int bad = 0, badLinks = 0;
            for (int k = 0; k < g.Floor.Length; k++)
            {
                if (g.Flags[k] != f.Flags[k] || g.Floor[k] != f.Floor[k] || g.Ceil[k] != f.Ceil[k]) bad++;
                if (g.Links[k] != f.Links[k]) badLinks++;
            }
            UnityEngine.Debug.Log($"[WaterColumnsGpuTests] edit while in flight: carve at {c}, R {R}, patched tiles {w.PatchedTiles}; " +
                $"{bad} cell-layers differ from a fresh build, {badLinks} links");
            Assert.AreEqual(0, bad, "Floor/Ceil/Flags == a fresh build");
            Assert.AreEqual(0, badLinks, "Links == a fresh build");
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

        // 2026-12-19 lake round 3 (six layers; the keep rule: the lowest two intervals and the topmost four,
        // WaterColumns.KeepIndex / CSExtract WF_KEEP_LOW): CSExtract alone on synthetic density columns against
        // WaterColumns.Extract, every column. Most columns have far more intervals than layers, a third start in air
        // (when that air run is kept, 70 % of them, the lowest interval drains and is skipped), the border columns are
        // edge drains. Density magnitudes are random
        // but air runs are 1 sample (always under MinGap) or 4 and more (always over it), so a last-bit difference in the
        // crossing cannot flip a gap: raw counts and flags must be equal, and floors and ceilings equal to 1e-4 m - the
        // same intervals kept. (The transliteration of this kernel matched Extract bit for bit on 200 000 random
        // columns offline: lake-fill-report.md, round 3.)
        [Test, Category("GPU")]
        public void GpuExtract_MatchesCpuExtract_SyntheticColumns()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            const int n = 64, cols = n * n, count = 240, L = WaterColumns.Layers;
            var g = new WaterGrid(new Vector3(0f, -40f, 0f), n, 1f, -40f + (count - 1) * 0.5f);
            Assert.AreEqual(count, Mathf.CeilToInt((g.ScanTop - g.Origin.y) / g.ScanStep) + 1, "the grid's sample count");
            var dens = new float[cols * count];
            var drainCol = new bool[cols];   // the lowest kept interval is open at the scan's bottom (an air run of 4+ there)
            for (int c = 0; c < cols; c++)
            {
                uint h = Hash(0xC0FFEEu + (uint)c);
                bool air = Rand(ref h) < 0.33f, few = Rand(ref h) < 0.2f;
                int k = 0;
                while (k < count)
                {
                    int run = air ? (Rand(ref h) < 0.3f ? 1 : 4 + (int)(Rand(ref h) * (few ? 60 : 9)))
                                  : 1 + (int)(Rand(ref h) * (few ? 60 : 8));
                    if (k == 0 && air && run >= 4) drainCol[c] = true;   // a 1-sample run is under MinGap: dropped, no drain
                    for (int r = 0; r < run && k < count; r++, k++) dens[c * count + k] = (air ? -1f : 1f) * (0.05f + Rand(ref h));
                    air = !air;
                }
            }
            var cpuF = new float[cols * L]; var cpuC = new float[cols * L]; var cpuG = new uint[cols * L]; var cpuRaw = new int[cols];
            var one = new float[count];
            for (int c = 0; c < cols; c++)
            {
                System.Array.Copy(dens, c * count, one, 0, count);
                int i = c % n, j = c / n;
                bool edge = i == 0 || j == 0 || i == n - 1 || j == n - 1;
                WaterColumns.Extract(one, 0, count, 0f, g.Origin.y, g.ScanStep, cpuF, cpuC, cpuG, c * L, edge, out cpuRaw[c]);
            }
            var gpuF = new float[cols * L]; var gpuC = new float[cols * L]; var gpuG = new uint[cols * L]; var gpuRaw = new int[cols];
            var db = new ComputeBuffer(dens.Length, sizeof(float));
            try
            {
                db.SetData(dens);
                using (var sim = new WaterFieldSim(Load(kSimPath), g, uploadGrid: false))
                using (var mirror = new WaterColumnsMirror(Load(kExtractPath)))
                using (var builder = new WaterColumnsGpuBuilder(Load(kExtractPath), sim, mirror))
                {
                    Assert.IsTrue(builder.ExtractNow(db, g, 0, 0, n, n, count, 0f), "CSExtract");
                    sim.FloorBuffer.GetData(gpuF); sim.CeilBuffer.GetData(gpuC); sim.FlagsBuffer.GetData(gpuG);
                    builder.RawBuffer.GetData(gpuRaw);
                }
            }
            finally { db.Release(); }

            int over = 0, overDrain = 0, badRaw = 0, badCols = 0, badOver = 0, badDrain = 0;
            float worst = 0f;
            for (int c = 0; c < cols; c++)
            {
                bool isOver = cpuRaw[c] > L, drains = drainCol[c];
                if (isOver) { over++; if (drains) overDrain++; }
                bool ok = cpuRaw[c] == gpuRaw[c];
                if (!ok) badRaw++;
                for (int l = 0; l < L && ok; l++)
                {
                    int k = c * L + l;
                    float dc = cpuC[k] > 1e5f && gpuC[k] > 1e5f ? 0f : Mathf.Abs(cpuC[k] - gpuC[k]);
                    float d = Mathf.Max(Mathf.Abs(cpuF[k] - gpuF[k]), dc);
                    worst = Mathf.Max(worst, d);
                    ok = cpuG[k] == gpuG[k] && d <= 1e-4f;
                }
                if (!ok) { badCols++; if (isOver) badOver++; if (isOver && drains) badDrain++; }
            }
            UnityEngine.Debug.Log($"[WaterColumnsGpuTests] synthetic CSExtract: {cols} columns, {over} with > {L} intervals ({overDrain} of them " +
                $"draining at the bottom); {badRaw} raw counts differ, {badCols} columns differ ({badOver} over, {badDrain} over and draining); worst {worst:E2} m");
            Assert.Greater(over, cols / 2, "columns with more intervals than layers: the keep rule is exercised");
            Assert.Greater(overDrain, 100, "of them, columns whose lowest interval drains: the drain skip is exercised");
            Assert.AreEqual(0, badRaw, "raw counts");
            Assert.AreEqual(0, badCols, "every column keeps the same intervals with the same flags");
        }

        // 2026-12-19 round 2/3: a 64 x 64 tile over a Cavernic hall under its fault rift - the abyss lane above the hall,
        // arches and pillars in it - GPU (the real sampler) against CPU, twice: the scan from the hall's floor, and from
        // 2 m under the hall's lake level, so the lake's deeper columns open at the scan's bottom (drains: the keep rule
        // skips them). The density itself differs between CPU and GPU in the last bits, so a few columns may differ in
        // their raw count; of the columns whose raw counts agree, those with more intervals than layers and those whose
        // lowest interval drains must keep the same intervals (99.9 %: every slot's floor and ceiling within kSameInterval,
        // flags equal - a wrong pick is metres off, density noise millimetres). Logs how many lake columns keep their water.
        const float kSameInterval = 0.05f;
        [Test, Category("GPU")]
        public void GpuColumns_MatchCpu_CavernicHallUnderRift()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            // the world with the game's cave settings (Config/CaveSettings.asset: great caverns on, pGreatCavern 0.3; the
            // code defaults CaveSiteWorld uses have none - Editor run 3: "no Cavernic hall within 3 km")
            var asset = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(kWorldPath);
            Assert.IsNotNull(asset, kWorldPath);
            var world = Object.Instantiate(asset);
            _made.Add(world);
            var caveAsset = AssetDatabase.LoadAssetAtPath<CaveSettings>(kCaveSettingsPath);
            Assert.IsNotNull(caveAsset, kCaveSettingsPath);
            var s = Object.Instantiate(caveAsset);
            _made.Add(s);
            world.caves = s;
            var net = s.Network(CaveFrame.Flat, world);
            var greats = new List<GreatCavern>();
            net.GreatCavernsNear(Vector2.zero, 3000f, greats);
            int gi = -1;
            for (int k = 0; k < greats.Count; k++)
                if (greats[k].style == 1 && greats[k].cavernic
                    && (gi < 0 || new Vector2(greats[k].cavernicOrigin.x, greats[k].cavernicOrigin.z).sqrMagnitude
                                < new Vector2(greats[gi].cavernicOrigin.x, greats[gi].cavernicOrigin.z).sqrMagnitude)) gi = k;
            Assert.GreaterOrEqual(gi, 0, $"no Cavernic hall under a rift within 3 km ({greats.Count} great caverns, pGreatCavern {s.pGreatCavern})");
            var hall = greats[gi];   // the nearest (offline, flat ground: at (356, -204, 229))
            Vector3 o = hall.cavernicOrigin;
            const int cols = 64 * 64, L = WaterColumns.Layers;
            var bottoms = new[] { o.y - 0.4f * hall.cavernicScale - 12f, o.y - 2f };   // offline (flat ground): 157 / 143 columns over 6, 0 / 2198 draining
            for (int scan = 0; scan < bottoms.Length; scan++)
            {
                float bottom = bottoms[scan];
                float scanTop = o.y + 360f;   // to over the surface
                var origin = new Vector3(Mathf.Floor(o.x) - 32f, bottom, Mathf.Floor(o.z) - 32f);
                var cpu = new WaterGrid(origin, 64, 1f, scanTop);
                var gpu = new WaterGrid(origin, 64, 1f, scanTop);
                cpu.BuildCpu(world, 0, 0, 63, 63);
                using (var sampler = new TerrainGpuSampler(Load(kComputePath)))
                using (var sim = new WaterFieldSim(Load(kSimPath), gpu, uploadGrid: false))
                using (var mirror = new WaterColumnsMirror(Load(kExtractPath)))
                using (var builder = new WaterColumnsGpuBuilder(Load(kExtractPath), sim, mirror))
                {
                    sampler.RefreshWorldParams(world);
                    Assert.IsTrue(sampler.IsWorldGpuCapable, "the world did not resolve to GPU leaves");
                    Assert.IsTrue(builder.Dispatch(sampler, gpu, 0, 0, world, out _), "Dispatch failed");
                    mirror.ApplyAllNow(gpu, null);
                }
                int sameRaw = 0, over = 0, overSame = 0, overOk = 0, drain = 0, drainSame = 0, drainOk = 0;
                int intervals = 0, same = 0, linkSame = 0, linkTotal = 0, lake = 0, lakeOver = 0, lakeKept = 0;
                for (int c = 0; c < cols; c++)
                {
                    bool rawEq = cpu.RawCounts[c] == gpu.RawCounts[c];
                    if (rawEq) sameRaw++;
                    bool isOver = cpu.RawCounts[c] > L;
                    // the lowest interval drains at the scan's bottom when the lowest sample is air (the tile's border
                    // columns also carry the edge-drain flag on every slot, in both builds alike; `drains` counts only the
                    // columns open at the bottom)
                    bool drains = world.Sample(new Vector3(origin.x + (c % 64) + 0.5f, bottom, origin.z + (c / 64) + 0.5f), 1f) <= world.isoLevel;
                    if (isOver) over++;
                    if (drains) drain++;
                    bool colOk = true;
                    for (int l = 0; l < L; l++)
                    {
                        int k = c * L + l;
                        if ((cpu.Flags[k] & WaterColumns.FlagValid) == 0 && (gpu.Flags[k] & WaterColumns.FlagValid) == 0) continue;
                        intervals++;
                        float dc = cpu.Ceil[k] > 1e5f && gpu.Ceil[k] > 1e5f ? 0f : Mathf.Abs(cpu.Ceil[k] - gpu.Ceil[k]);
                        float df = Mathf.Abs(cpu.Floor[k] - gpu.Floor[k]);
                        if (df <= 1e-3f && dc <= 1e-3f && cpu.Flags[k] == gpu.Flags[k]) same++;
                        if (df > kSameInterval || dc > kSameInterval || cpu.Flags[k] != gpu.Flags[k]) colOk = false;
                        linkTotal++;
                        if (cpu.Links[k] == gpu.Links[k]) linkSame++;
                    }
                    if (rawEq && isOver) { overSame++; if (colOk) overOk++; }
                    if (rawEq && drains) { drainSame++; if (colOk) drainOk++; }
                    // the hall's water here (air 0.3 m under its level): does a kept layer hold it?
                    float x = origin.x + (c % 64) + 0.5f, z = origin.z + (c / 64) + 0.5f, y = o.y - 0.3f;
                    if (!(world.Sample(new Vector3(x, y, z), 1f) < world.isoLevel)) continue;
                    lake++;
                    bool kept = false;
                    for (int l = 0; l < L; l++)
                    {
                        int k = c * L + l;
                        if ((cpu.Flags[k] & WaterColumns.FlagValid) != 0 && cpu.Floor[k] <= y && cpu.Ceil[k] >= y) kept = true;
                    }
                    if (cpu.RawCounts[c] > L) lakeOver++;
                    if (kept) lakeKept++;
                }
                UnityEngine.Debug.Log($"[WaterColumnsGpuTests] Cavernic hall at {o}: scan {bottom:F0}..{scanTop:F0} m; equal raw counts {sameRaw}/{cols}; " +
                    $"{over} columns with > {L} intervals ({overOk}/{overSame} of those with equal raw counts equal), {drain} draining at the bottom " +
                    $"({drainOk}/{drainSame} equal); intervals {intervals}, floor+ceil+flags equal {same}; links equal {linkSame}/{linkTotal}; " +
                    $"lake columns {lake} ({lakeOver} with > {L} intervals), the water's interval kept in {lakeKept}");
                Assert.GreaterOrEqual(sameRaw / (float)cols, 0.995f, "equal raw counts");
                Assert.GreaterOrEqual(same / (float)intervals, 0.99f, "floor/ceil within 1e-3 m, flags equal");
                Assert.GreaterOrEqual(linkSame / (float)linkTotal, 0.99f, "links");
                Assert.Greater(overSame, 0, "columns with more intervals than layers (and equal raw counts): the keep rule is exercised");
                Assert.GreaterOrEqual(overOk / (float)overSame, 0.999f, "columns with more intervals than layers: the same kept");
                if (scan == 1)
                {
                    Assert.Greater(drainSame, 0, "columns whose lowest interval drains (the scan from under the lake's level)");
                    Assert.GreaterOrEqual(drainOk / (float)drainSame, 0.999f, "columns draining at the bottom: the same kept");
                }
            }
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
