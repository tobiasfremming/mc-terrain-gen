using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine.TestTools;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TerrainGen.Tests
{
    // Task 4 of the water field: the WaterField host (tiles, sleeping, springs, rain, queries) on CPU-built synthetic
    // windows. Tiles are built synchronously (BuildAllNow); frames are driven by Tick / SettleNow.
    public class WaterFieldTests
    {
        const string kSimPath = "Assets/TerrainGen/Shaders/Water/Field/WaterFieldSim.compute";
        const string kColumnsPath = "Assets/TerrainGen/Shaders/Water/Field/WaterColumns.compute";
        const int L = WaterColumns.Layers;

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

        T Field<T>() where T : DensityField { var f = ScriptableObject.CreateInstance<T>(); _made.Add(f); return f; }

        WaterField Host(DensityField f, float window, Vector3 centre, float scan = 6f, bool build = true)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var go = new GameObject("WaterFieldTest");
            _made.Add(go);
            var viewer = new GameObject("viewer");
            _made.Add(viewer);
            viewer.transform.position = centre;
            var w = go.AddComponent<WaterField>();
            _hosts.Add(w);
            w.simShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(kSimPath);
            w.columnsShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(kColumnsPath);
            Assert.IsNotNull(w.simShader, kSimPath);
            w.field = f;
            w.viewer = viewer.transform;
            w.windowSize = window;
            w.scanBelow = scan; w.scanAbove = scan;
            w.Begin(centre);
            if (!build) return w;
            w.BuildAllNow();
            Assert.IsTrue(w.Ready, "window not built");
            return w;
        }

        // ------------------------------------------------------------------ fields local to these tests

        // A bowl 0.01 r^2 around c, flattened at y = 4 (r = 20).
        class BowlField : DensityField
        {
            public Vector2 c = new Vector2(32f, 32f);
            public float SurfaceY(float x, float z)
            {
                float dx = x - c.x, dz = z - c.y;
                return Mathf.Min(0.01f * (dx * dx + dz * dz), 4f);
            }
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // A V-shaped valley along +x: y = -S x + k |z - zc|.
        class ValleyField : DensityField
        {
            public float S = 0.03f, k = 0.25f, zc = 64f;
            public float SurfaceY(float x, float z) => -S * x + k * Mathf.Abs(z - zc);
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // Ground at 0 with a 12 x 12 pit 1 m deep.
        class PitField : DensityField
        {
            public static bool In(float x, float z) => x >= 10f && x < 22f && z >= 10f && z < 22f;
            public override float Sample(Vector3 p, float filterWidth) => (In(p.x, p.z) ? -1f : 0f) - p.y;
            protected override void OnValidate() { }
        }

        // A trench 1 m deep, x in [10, 182), z in [20, 30): one water body across three tiles in x.
        class TrenchField : DensityField
        {
            public static bool In(float x, float z) => x >= 10f && x < 182f && z >= 20f && z < 30f;
            public override float Sample(Vector3 p, float filterWidth) => (In(p.x, p.z) ? -1f : 0f) - p.y;
            protected override void OnValidate() { }
        }

        // A basin 1 m deep, x in [59, 69), z in [62, 66): across the tile corner at (64, 64).
        class BasinField : DensityField
        {
            public static bool In(float x, float z) => x >= 59f && x < 69f && z >= 62f && z < 66f;
            public override float Sample(Vector3 p, float filterWidth) => (In(p.x, p.z) ? -1f : 0f) - p.y;
            protected override void OnValidate() { }
        }

        static float[] Fill(WaterField w, Func<float, float, bool> inside, float depth)
        {
            var g = w.Grid; var d = new float[w.Sim.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    if (inside(g.Origin.x + i + 0.5f, g.Origin.z + j + 0.5f)) d[g.Index(i, j, 0)] = depth;
            return d;
        }

        // ------------------------------------------------------------------ tests

        [Test, Category("GPU")]
        public void AddSpring_OutsideOrInRock_ReturnsMinusOne()
        {
            var f = Field<TwoLayerField>();   // air 0..20, rock 20..30, air above 30
            var w = Host(f, 64f, new Vector3(32f, 10f, 32f), 40f);
            Assert.AreEqual(-1, w.AddSpring(new Vector3(-10f, 5f, 32f), 0.1f), "outside the window (x)");
            Assert.AreEqual(-1, w.AddSpring(new Vector3(32f, 5f, 500f), 0.1f), "outside the window (z)");
            Assert.AreEqual(-1, w.AddSpring(new Vector3(32f, -5f, 32f), 0.1f), "in the rock under the floor");
            Assert.AreEqual(-1, w.AddSpring(new Vector3(32f, 25f, 32f), 0.1f), "in the rock slab between the layers");
            Assert.AreEqual(-1, w.AddSpring(new Vector3(32f, 5f, 32f), float.NaN), "NaN rate");
            int a = w.AddSpring(new Vector3(32f, 0.5f, 32f), 0.1f);
            int b = w.AddSpring(new Vector3(32f, 31f, 32f), 0.1f);
            Assert.GreaterOrEqual(a, 0, "on the lower floor");
            Assert.GreaterOrEqual(b, 0, "on the upper floor");
            Assert.AreNotEqual(a, b);
            w.RemoveSpring(a); w.RemoveSpring(a); w.RemoveSpring(12345); w.RemoveSpring(-1);   // nothing throws
            var idle = new GameObject("idle").AddComponent<WaterField>();
            _made.Add(idle.gameObject);
            Assert.AreEqual(-1, idle.AddSpring(new Vector3(0f, 0f, 0f), 0.1f), "before Begin");
        }

        [Test, Category("GPU")]
        public void Tiles_SleepWhenSettled_WakeOnSpring()
        {
            var f = Field<BowlField>();
            var w = Host(f, 128f, new Vector3(64f, 2f, 64f));
            Assert.AreEqual(4, w.TileCount);
            // a pond at y = 2 in the bowl (r < 14.1), all inside tile 0
            var g = w.Grid; var d = new float[w.Sim.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    int idx = g.Index(i, j, 0);
                    if ((g.Flags[idx] & WaterColumns.FlagValid) == 0) continue;
                    d[idx] = Mathf.Max(0f, 2f - g.Floor[idx]);
                }
            w.Sim.SetDepth(d);
            w.SettleNow(30f);
            Debug.Log($"[WaterFieldTests] bowl settled: awake {w.AwakeTiles}, volume {w.Volume:F2} m3");
            Assert.AreEqual(0, w.AwakeTiles, "a settled pond should sleep");
            Assert.Greater(w.Volume, 100.0, "the pond is still there");

            var p = new Vector3(32.5f, 0.5f, 32.5f);
            int id = w.AddSpring(p, 0.2f);
            Assert.GreaterOrEqual(id, 0);
            int t = w.TileOf(p);
            Assert.IsTrue(w.IsTileAwake(t), "the spring's tile wakes");
            w.SettleNow(2f);   // two activity passes: the filling pond keeps it awake
            Assert.IsTrue(w.IsTileAwake(t), "a pond filling from its spring stays awake");
            Debug.Log($"[WaterFieldTests] after spring: awake {w.AwakeTiles}");
        }

        [Test, Category("GPU")]
        public void SteadyStream_Sleeps_KeepsFlux()
        {
            var f = Field<ValleyField>();
            var w = Host(f, 128f, new Vector3(64f, -2f, 64f), 8f);
            Assert.GreaterOrEqual(w.AddSpring(new Vector3(8.5f, 0f, 64.5f), 0.2f), 0);
            float tSleep = -1f;
            var rates = new List<string>();
            for (int s = 0; s < 900; s += 30)
            {
                double before = w.Drained;
                w.SettleNow(30f);
                rates.Add(((w.Drained - before) / 30.0).ToString("F3"));
                if (w.AwakeTiles == 0) { tSleep = s + 30; break; }
            }
            Debug.Log($"[WaterFieldTests] stream: all asleep after {tSleep} s; drained {w.Drained:F2} sourced {w.Sourced:F2} m3; drain rate per 30 s chunk {string.Join(", ", rates)} m3/s (spring 0.2)");
            Assert.Greater(tSleep, 0f, "the steady stream's tiles should sleep");
            Assert.Greater(w.Drained, 1.0, "the stream reached the window edge");
            float minSpeed = float.MaxValue;
            foreach (float x in new[] { 40.5f, 64.5f, 90.5f })
            {
                var smp = w.Sample(new Vector3(x, f.SurfaceY(x, 64.5f) + 0.2f, 64.5f));
                Assert.IsTrue(smp.valid, $"stream sample at x {x}");
                minSpeed = Mathf.Min(minSpeed, smp.velocity.magnitude);
                Debug.Log($"[WaterFieldTests] stream x {x}: depth {smp.depth:F3} m, velocity {smp.velocity} ({smp.velocity.magnitude:F2} m/s)");
            }
            Assert.Greater(minSpeed, 0.1f, "the sleeping stream keeps its flow field");
            // still asleep after more time (nothing wakes it)
            w.SettleNow(5f);
            Assert.AreEqual(0, w.AwakeTiles);
        }

        [Test, Category("GPU")]
        public void Rain_OverBudget_HalfRateFarTiles()
        {
            var f = Field<TiltedPlaneField>();
            f.normal = new Vector3(0.01f, 1f, 0.004f).normalized;
            var w = Host(f, 512f, new Vector3(256f, -3f, 256f), 4f);
            Assert.AreEqual(64, w.TileCount);
            const float rain = 1e-3f;   // m/s, a downpour so the volumes are clear
            w.RainAt = p => rain;
            w.maxAwakeTiles = 8;
            w.maxStepsPerFrame = 6;
            const int frames = 40;
            float dt = w.Sim.Dt;
            for (int k = 0; k < frames; k++) w.Tick(6 * dt);
            Assert.AreEqual(64, w.AwakeTiles, "rain keeps every tile awake");
            int full = 0, half = 0, other = 0;
            for (int t = 0; t < w.TileCount; t++)
            {
                int n = w.FramesStepped(t);
                if (n == frames) full++; else if (n == frames / 2) half++; else other++;
            }
            Debug.Log($"[WaterFieldTests] over budget: {full} tiles every frame, {half} every second frame, {other} other");
            Assert.AreEqual(8, full);
            Assert.AreEqual(56, half);
            int near = w.TileOf(new Vector3(250f, 0f, 250f));
            Assert.AreEqual(frames, w.FramesStepped(near), "the tile under the viewer is near");

            w.RefreshNow();
            double expected = (double)w.Grid.N * w.Grid.N * rain * frames * 6 * dt;
            double err = w.Volume + w.Drained + w.Lost - w.Sourced;
            Debug.Log($"[WaterFieldTests] rain: sourced {w.Sourced:F2} (expected {expected:F2}) volume {w.Volume:F2} drained {w.Drained:F2} lost {w.Lost:F2} error {err:F3} m3 ({100 * err / w.Sourced:F3} %)");
            Assert.AreEqual(expected, w.Sourced, 0.01 * expected, "far tiles get the same rain over two frames");
            Assert.LessOrEqual(Math.Abs(err), 0.005 * w.Sourced);
        }

        [Test, Category("GPU")]
        public void Sample_ReturnsSurfaceAndDepth()
        {
            var f = Field<PitField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f));
            w.Sim.Evaporation = 0f; w.Sim.ThinLoss = 0f;
            var g = w.Grid; var d = new float[w.Sim.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    if (PitField.In(i + 0.5f, j + 0.5f)) d[g.Index(i, j, 0)] = 0.6f;   // level -0.4
            w.Sim.SetDepth(d);
            w.SettleNow(5f);
            var s = w.Sample(new Vector3(16f, -0.2f, 16f));
            Debug.Log($"[WaterFieldTests] pond sample: valid {s.valid} surface {s.surface:F4} depth {s.depth:F4} velocity {s.velocity}");
            Assert.IsTrue(s.valid);
            Assert.AreEqual(-0.4f, s.surface, 0.02f);
            Assert.AreEqual(0.6f, s.depth, 0.02f);
            Assert.IsTrue(w.Sample(new Vector3(16f, -0.9f, 16f)).valid, "a point under water samples its column");
            Assert.IsFalse(w.Sample(new Vector3(40f, 0.2f, 40f)).valid, "dry ground");
            Assert.IsFalse(w.Sample(new Vector3(500f, 0.2f, 40f)).valid, "outside the window");
            Assert.IsTrue(w.TryGetWaterSurface(new Ray(new Vector3(16f, 5f, 16f), Vector3.down), 20f, out Vector3 hit), "ray down onto the pond");
            Assert.AreEqual(-0.4f, hit.y, 0.03f);
            Assert.IsFalse(w.TryGetWaterSurface(new Ray(new Vector3(40f, 5f, 40f), Vector3.down), 20f, out _), "ray onto dry ground");
        }

        [Test, Category("GPU")]
        public void Rain_OverBudget_VaryingSteps_KeepsWaterTime()
        {
            var f = Field<TiltedPlaneField>();
            f.normal = new Vector3(0.01f, 1f, 0.004f).normalized;
            var w = Host(f, 256f, new Vector3(128f, -1f, 128f), 4f);
            Assert.AreEqual(16, w.TileCount);
            const float rain = 1e-3f;
            w.RainAt = p => rain;
            w.maxAwakeTiles = 4;
            float dt = w.Sim.Dt;
            int total = 0;
            for (int k = 0; k < 40; k++) { int n = k % 2 == 0 ? 1 : 2; w.Tick(n * dt); total += n; }   // steps 1, 2, 1, 2, ...
            double clock = total * (double)dt, worst = 0;
            int full = 0;
            for (int t = 0; t < w.TileCount; t++)
            {
                worst = Math.Max(worst, Math.Abs(w.TileWaterTime(t) - clock));
                if (w.FramesStepped(t) == 40) full++;
            }
            w.RefreshNow();
            double expected = (double)w.Grid.N * w.Grid.N * rain * clock;
            double err = w.Volume + w.Drained + w.Lost - w.Sourced;
            Debug.Log($"[WaterFieldTests] varying steps: clock {clock:F2} s, worst tile water-time gap {worst:F4} s, {full} tiles every frame; sourced {w.Sourced:F2} (expected {expected:F2}), error {err:F4} m3 ({100 * err / w.Sourced:F4} %)");
            Assert.AreEqual(4, full, "the near tiles step every frame");
            Assert.LessOrEqual(worst, dt + 1e-6, "every tile keeps water time within one substep");
            Assert.AreEqual(expected, w.Sourced, 0.01 * expected, "far tiles get their full rain");
            Assert.LessOrEqual(Math.Abs(err), 0.005 * w.Sourced);
        }

        [Test, Category("GPU")]
        public void AddSpring_BeforeTileBuilt_StartsWhenBuilt()
        {
            var f = Field<PlaneField>();
            var w = Host(f, 128f, new Vector3(64f, 0f, 64f), 6f, build: false);
            Assert.IsFalse(w.Ready);
            int a = w.AddSpring(new Vector3(32.5f, 0.5f, 32.5f), 0.1f);
            int rock = w.AddSpring(new Vector3(96.5f, -5f, 96.5f), 0.1f);
            int gone = w.AddSpring(new Vector3(96.5f, 0.5f, 32.5f), 0.1f);
            Assert.GreaterOrEqual(a, 0, "a spring in an unbuilt tile gets an id");
            Assert.GreaterOrEqual(rock, 0);
            Assert.GreaterOrEqual(gone, 0);
            Assert.IsTrue(w.IsSpringPending(a));
            w.RemoveSpring(gone);
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("in rock now that its tile is built"));
            w.BuildAllNow();
            Assert.IsTrue(w.Ready);
            Assert.IsFalse(w.IsSpringPending(a), "resolved when its tile was built");
            Assert.IsFalse(w.IsSpringPending(rock), "dropped: in rock");
            w.SettleNow(10f);
            Debug.Log($"[WaterFieldTests] pending spring: sourced {w.Sourced:F4} volume {w.Volume:F4} m3");
            Assert.AreEqual(1.0, w.Sourced, 0.01, "only the one valid spring runs, for 10 s");
            Assert.Greater(w.Volume, 0.5, "its water is there");
            Assert.IsTrue(w.Sample(new Vector3(32.5f, 0.2f, 32.5f)).valid, "water at the spring");
        }

        [Test, Category("GPU")]
        public void Wake_SpreadsThroughSleepingGroup_InOnePass()
        {
            var f = Field<TrenchField>();
            var w = Host(f, 192f, new Vector3(96f, 0f, 96f));
            Assert.AreEqual(9, w.TileCount);
            w.Sim.SetDepth(Fill(w, TrenchField.In, 0.5f));
            w.SettleNow(20f);
            Assert.AreEqual(0, w.AwakeTiles, "the still trench sleeps");
            int t0 = w.TileOf(new Vector3(20f, 0f, 25f)), t1 = w.TileOf(new Vector3(96f, 0f, 25f)), t2 = w.TileOf(new Vector3(170f, 0f, 25f));
            Assert.GreaterOrEqual(w.AddSpring(new Vector3(20.5f, -0.5f, 25.5f), 0.05f), 0);
            Assert.IsTrue(w.IsTileAwake(t0));
            Assert.IsFalse(w.IsTileAwake(t2));
            w.SettleNow(1f);   // one activity pass
            Debug.Log($"[WaterFieldTests] wake chain after one pass: {w.IsTileAwake(t0)} {w.IsTileAwake(t1)} {w.IsTileAwake(t2)}, awake {w.AwakeTiles}");
            Assert.IsTrue(w.IsTileAwake(t1) && w.IsTileAwake(t2), "the whole coupled trench wakes in one pass");
            Assert.AreEqual(3, w.AwakeTiles, "dry tiles stay asleep");
        }

        [Test, Category("GPU")]
        public void SmallSpring_FillsBasinToRim_BeforeSleeping()
        {
            var f = Field<BasinField>();
            var w = Host(f, 128f, new Vector3(64f, 0f, 64f));
            w.Sim.Evaporation = 0f; w.Sim.ThinLoss = 0f;   // a pure fill test
            w.Sim.SetDepth(Fill(w, BasinField.In, 0.995f));   // 5 mm below the rim: 0.2 m3 to go
            Assert.GreaterOrEqual(w.AddSpring(new Vector3(60.5f, -0.5f, 62.5f), 2e-4f), 0);
            var probe = new Vector3(67.5f, -0.5f, 65.5f);
            var log = new List<string>();
            float level = float.NaN;
            for (int k = 0; k < 13; k++)
            {
                w.SettleNow(100f);
                var smp = w.Sample(probe);
                level = smp.valid ? smp.surface : float.NaN;
                log.Add($"{(k + 1) * 100}s:{level:F4}/{w.AwakeTiles}");
            }
            Debug.Log($"[WaterFieldTests] small spring basin (time:level/awake): {string.Join(" ", log)}");
            Assert.GreaterOrEqual(level, -0.002f, "the basin fills to its rim before the group sleeps");
        }

        // ------------------------------------------------------------------ Task 5: terrain edits

        // base field + physical edit cache, wired to the host the way the manager wires it (RegionModified, physics only)
        ModifiedDensityField Edited(DensityField baseField, out TerrainModificationSystem mods)
        {
            mods = new TerrainModificationSystem(0.5f, 10f) { baseField = baseField };
            var m = ModifiedDensityField.Create(baseField, mods.physical);
            _made.Add(m);
            return m;
        }

        [Test, Category("GPU")]
        public void Trench_FillsWithin10s() => TrenchRun(false);

        [Test, Category("GPU")]
        public void Trench_ThroughTickPath_Fills() => TrenchRun(true);

        // viaTick: the rebuild goes through the debounce and the worker thread, driven by Tick, instead of BuildAllNow.
        void TrenchRun(bool viaTick)
        {
            var plane = Field<PlaneField>();
            var f = Edited(plane, out var mods);
            // an elongated pond, 1.5 m deep, x 30..70 at z = 64
            mods.StampLine(new Vector3(30f, 0f, 64f), new Vector3(70f, 0f, 64f), 14f, 1.5f, true);
            var w = Host(f, 128f, new Vector3(64f, 0f, 64f), 6f);
            w.Sim.Evaporation = 0f; w.Sim.ThinLoss = 0f;
            mods.RegionModified += (b, physics) => { if (physics) w.OnTerrainEdited(b); };
            const float level = -0.1f;
            var g = w.Grid; var d = new float[w.Sim.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    int idx = g.Index(i, j, 0);
                    if ((g.Flags[idx] & WaterColumns.FlagValid) != 0 && g.Floor[idx] < level) d[idx] = level - g.Floor[idx];
                }
            w.Sim.SetDepth(d);
            w.SettleNow(10f);
            double before = w.Sim.VolumeNow();
            Assert.Greater(before, 100.0, "the pond exists");
            mods.StampLine(new Vector3(68f, 0f, 64f), new Vector3(88f, 0f, 64f), 1.6f, 1.5f, true);   // a trench out of the pond (its rim is at x = 84): 20 m long, the last 4 m beyond the rim
            if (viaTick)
            {
                Assert.AreEqual(0, w.Rebuilds, "debounced: nothing yet");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (w.Rebuilds == 0 && sw.Elapsed.TotalSeconds < 20) { w.Tick(0.02f); System.Threading.Thread.Sleep(5); }
                Debug.Log($"[WaterFieldTests] tick path: rebuild landed after {sw.Elapsed.TotalSeconds:F2} s");
            }
            else w.BuildAllNow();
            Assert.AreEqual(1, w.Rebuilds, "one rebuild for the edit");
            var end = new Vector3(85.5f, -1.4f, 64.5f);
            int l = g.CellLayerAt(end);
            Assert.GreaterOrEqual(l, 0);
            float floorEnd = g.Floor[g.Index(85, 64, l)];
            w.SettleNow(10f);
            var smp = w.Sample(new Vector3(85.5f, floorEnd + 0.2f, 64.5f));
            double after = w.Sim.VolumeNow();
            Debug.Log($"[WaterFieldTests] trench: floor at the end {floorEnd:F3}, pond level {level}, depth there {smp.depth:F3} (want >= {0.9f * (level - floorEnd):F3}); volume {before:F2} -> {after:F2} m3, lost {w.Lost:F3}");
            Assert.Less(floorEnd, level - 0.3f, "the trench floor is under the pond level");
            Assert.IsTrue(smp.valid);
            Assert.GreaterOrEqual(smp.depth, 0.9f * (level - floorEnd));
        }

        [Test, Category("GPU")]
        public void Edit_DuringInitialBuild_MatchesFreshBuild()
        {
            var f = Edited(Field<PlaneField>(), out var mods);
            var w = Host(f, 128f, new Vector3(64f, 0f, 64f), 6f, build: false);
            Assert.IsFalse(w.Ready, "tiles still pending");
            mods.RegionModified += (b, physics) => { if (physics) w.OnTerrainEdited(b); };
            mods.StampLine(new Vector3(40f, 0f, 40f), new Vector3(90f, 0f, 90f), 4f, 1.5f, true);   // across all four tiles
            w.BuildAllNow();
            Assert.IsTrue(w.Ready);
            Assert.AreEqual(1, w.Rebuilds);
            var g = w.Grid;
            var fresh = new WaterGrid(g.Origin, g.N, g.Cell, g.ScanTop);
            fresh.BuildCpu(f, 0, 0, g.N - 1, g.N - 1);
            int bad = 0;
            for (int k = 0; k < g.Floor.Length; k++)
                if (g.Flags[k] != fresh.Flags[k] || g.Floor[k] != fresh.Floor[k] || g.Ceil[k] != fresh.Ceil[k] || g.Links[k] != fresh.Links[k]) bad++;
            Debug.Log($"[WaterFieldTests] edit during initial build: {bad} cell-layers differ from a fresh build");
            Assert.AreEqual(0, bad);
        }

        [Test, Category("GPU")]
        public void ProgressiveBuild_Stress_AlwaysCompletes()
        {
            var f = Field<PlaneField>();
            for (int k = 0; k < 12; k++)
            {
                var w = Host(f, 128f, new Vector3(64f, 0f, 64f), 6f, build: false);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!w.Ready && sw.Elapsed.TotalSeconds < 20) { w.Tick(0.02f); System.Threading.Thread.Sleep(1); }
                Assert.IsTrue(w.Ready, $"round {k}: every tile integrates through Tick");
                w.End();
            }
        }

        [Test, Category("GPU")]
        public void Rebuild_MergedLayers_ConservesVolume()
        {
            var f = Edited(Field<TwoLayerField>(), out var mods);   // air 0..20, rock 20..30, air above 30
            var w = Host(f, 64f, new Vector3(32f, 10f, 32f), 40f);
            var g = w.Grid; var d = new float[w.Sim.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    for (int l = 0; l < L; l++)
                    {
                        int idx = g.Index(i, j, l);
                        if ((g.Flags[idx] & WaterColumns.FlagValid) == 0) continue;
                        d[idx] = g.Floor[idx] < 10f ? 0.8f : 0.5f;   // water on the cave floor and on the roof
                    }
            w.Sim.SetDepth(d);
            double before = w.Sim.VolumeNow();
            mods.RegionModified += (b, physics) => { if (physics) w.OnTerrainEdited(b); };
            mods.CarveSphere(new Vector3(32f, 25f, 32f), 6f, true);   // through the roof
            w.BuildAllNow();
            double after = w.Sim.VolumeNow() + w.Lost;
            int valid = 0;
            for (int l = 0; l < L; l++) if ((g.Flags[g.Index(32, 32, l)] & WaterColumns.FlagValid) != 0) valid++;
            Debug.Log($"[WaterFieldTests] merge: volume {before:F3} -> {w.Sim.VolumeNow():F3} + lost {w.Lost:F3} m3; layers at the centre {valid}; rebuilds {w.Rebuilds}");
            Assert.AreEqual(1, w.Rebuilds);
            Assert.AreEqual(1, valid, "the roof is gone at the centre: one merged layer");
            Assert.AreEqual(before, after, 0.001 * before, "volume kept within 0.1 %");
        }
    }
}
