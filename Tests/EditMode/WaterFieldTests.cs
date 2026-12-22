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

        // A round bowl (0.01 r^2, rim at y = 2) with a 3 m wide notch at y = 0.6 in the +x side that leads out into a
        // channel dropping to y = -1 (the water leaves the bowl through it).
        class NotchBowlField : DensityField
        {
            public Vector2 c = new Vector2(32f, 32f);
            public float SurfaceY(float x, float z)
            {
                float dx = x - c.x, dz = z - c.y;
                float y = Mathf.Min(0.01f * (dx * dx + dz * dz), 2f);
                if (dx > 0f && Mathf.Abs(dz) < 1.5f && y > 0.6f) y = 0.6f;
                if (dx > 13f && Mathf.Abs(dz) < 1.5f) y = Mathf.Max(-1f, 0.6f - 0.4f * (dx - 13f));
                return y;
            }
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // Ground at 2 with two pits side by side: A (x 10..22, floor 0) and B (x 24..36, floor -1), a ridge at 1.0 between.
        class TwoPitField : DensityField
        {
            public static float SurfaceY(float x, float z)
            {
                if (z < 10f || z >= 22f) return 2f;
                if (x >= 10f && x < 22f) return 0f;
                if (x >= 22f && x < 24f) return 1f;
                if (x >= 24f && x < 36f) return -1f;
                return 2f;
            }
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // Ground at 2; a flat basin (x, z in 10..30) at 0 with a 2 x 2 pothole 0.1 m deeper at x, z 18..20.
        class PotholeField : DensityField
        {
            public static float SurfaceY(float x, float z)
            {
                if (x < 10f || x >= 30f || z < 10f || z >= 30f) return 2f;
                return x >= 18f && x < 20f && z >= 18f && z < 20f ? -0.1f : 0f;
            }
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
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

        // Perf Task 5: the per-frame gather runs only while someone queries; start lakes fill within a frame budget.
        [Test, Category("GPU")]
        public void Gather_OnlyAfterQueries()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            int before = w.GatherRequests;
            for (int k = 0; k < 5; k++) w.Tick(0.02f);
            Assert.AreEqual(before, w.GatherRequests, "no query yet: no gather");
            w.Sample(new Vector3(32f, 0.2f, 32f));
            w.Tick(0.02f);
            Assert.AreEqual(before + 1, w.GatherRequests);
        }

        [Test, Category("GPU")]
        public void Sample_AfterIdle_InvalidNotStale()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            var p = new Vector3(32f, 0.5f, 32f);
            w.FillBasin(new Vector3(32f, 0.2f, 32f), 1f);
            w.RefreshNow();
            Assert.IsTrue(w.Sample(p).valid, "wet centre after RefreshNow");
            w.gatherIdleSeconds = 0f;
            w.Tick(0.02f);
            Assert.IsFalse(w.Sample(p).valid, "idle: invalid, not stale");
            w.RefreshNow();
            Assert.IsTrue(w.Sample(p).valid);
        }

        [Test, Category("GPU")]
        public void QueuedLakes_FillOverSteps_WarmupWaits()
        {
            var levels = new[] { 0.3f, 0.6f, 1.0f };
            var seed = new Vector3(32f, 0.2f, 32f);
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            var r = w.gameObject.AddComponent<WaterFieldDebugRenderer>();
            r.warmUpSeconds = 5f;
            foreach (var lv in levels) r.QueueLake(seed, lv);
            Assert.IsFalse(r.WarmupMayStart());
            Assert.IsFalse(r.FillQueuedStep(0f));
            Assert.IsFalse(r.FillQueuedStep(0f));
            Assert.IsFalse(w.FastForward);
            Assert.IsFalse(r.WarmupMayStart(), "one lake still queued");
            Assert.IsTrue(r.FillQueuedStep(0f));
            Assert.IsTrue(r.WarmupMayStart());
            w.RefreshNow();
            double stepped = w.Volume;

            Cleanup();
            var w2 = Host(Field<BowlField>(), 64f, new Vector3(32f, 0f, 32f), 6f);
            foreach (var lv in levels) w2.FillBasin(seed, lv);
            w2.RefreshNow();
            Assert.Greater(stepped, 0.0);
            Assert.AreEqual(w2.Volume, stepped, 1e-6 * w2.Volume);
        }

        // Perf_FillBasinAndEdit_Ms: timing for perf Task 4 (rect-sized depth reads and writes). Run on demand.
        // Final review minor 1: an applied edit drops the query data (pre-edit depths on the old layers), so a query says
        // "no data" until the next readback instead of pairing them with the new columns.
        [Test, Category("GPU")]
        public void Edit_DropsQueryData()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            var p = new Vector3(32.5f, 0.5f, 32.5f);
            w.FillBasin(new Vector3(32f, 0.2f, 32f), 1f);
            w.RefreshNow();
            Assert.IsTrue(w.HasQueryData(p), "query data after RefreshNow");
            int rebuilds = w.Rebuilds;
            w.OnTerrainEdited(new Bounds(new Vector3(32f, 0f, 32f), new Vector3(8f, 8f, 8f)));
            w.BuildAllNow();
            Assert.AreEqual(rebuilds + 1, w.Rebuilds, "the edit was applied");
            Assert.IsFalse(w.HasQueryData(p), "the edit dropped the pre-edit query data");
            Assert.IsFalse(w.HasColumnData(p));
            w.RefreshNow();
            Assert.IsTrue(w.Sample(p).valid, "fresh data after the next readback");
        }

        // Final review minor 2: a whole CPU tile whose BuildCpu throws on the worker goes through TileFailed, as GPU and
        // patch failures do: retried once on the CPU (then equal to a clean build), and a second throw leaves it a wall
        // that no longer holds Ready. Before, it was logged and landed as Built with whatever columns it had.
        [Test, Category("GPU")]
        public void TileBuildThrows_RetriedOnce_ThenWall()
        {
            var f = Field<BowlField>();
            var centre = new Vector3(32f, 0f, 32f);
            var clean = Host(f, 64f, centre, 6f);
            var cleanFloor = (float[])clean.Grid.Floor.Clone();
            var cleanFlags = (uint[])clean.Grid.Flags.Clone();

            var w = Host(f, 64f, centre, 6f, build: false);
            Assert.AreEqual(1, w.TileCount);
            int calls = 0;
            w.FailTileBuildForTests = t => System.Threading.Interlocked.Increment(ref calls) == 1;   // the first build only
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(@"\[WaterField\] tile 0 failed to build, retrying on the CPU"));
            w.Begin(centre);   // the worker takes the hook when it starts
            w.BuildAllNow();
            Assert.IsTrue(w.Ready, "Ready after the retry");
            Assert.AreEqual(0, w.FailedTiles, "the retry succeeded");
            Assert.AreEqual(2, calls, "built twice");
            CollectionAssert.AreEqual(cleanFloor, w.Grid.Floor, "the retry is a whole clean build");
            CollectionAssert.AreEqual(cleanFlags, w.Grid.Flags);

            w.FailTileBuildForTests = t => true;
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(@"\[WaterField\] tile 0 failed to build, retrying on the CPU"));
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(@"\[WaterField\] tile 0 failed to build twice; it stays a wall"));
            w.Begin(centre);
            w.BuildAllNow();
            Assert.IsTrue(w.Ready, "a wall does not hold Ready");
            Assert.AreEqual(1, w.FailedTiles);
            int valid = 0;
            foreach (var fl in w.Grid.Flags) if ((fl & WaterColumns.FlagValid) != 0) valid++;
            Assert.AreEqual(0, valid, "the failed tile is a wall");
        }

        [Test, Explicit, Category("GPU")]
        public void Perf_FillBasinAndEdit_Ms()
        {
            double fillSum = 0, editSum = 0;
            for (int run = 0; run < 3; run++)
            {
                Cleanup();
                var f = Field<BowlField>();
                var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                w.FillBasin(new Vector3(32f, 0.2f, 32f), 1f);
                double fill = sw.Elapsed.TotalMilliseconds;
                w.OnTerrainEdited(new Bounds(new Vector3(32f, 0f, 32f), new Vector3(8f, 8f, 8f)));
                sw.Restart();
                w.BuildAllNow();
                double edit = sw.Elapsed.TotalMilliseconds;
                Debug.Log($"[WaterFieldTests] perf run {run}: FillBasin {fill:F2} ms, edit rebuild (8 m box) {edit:F2} ms");
                fillSum += fill; editSum += edit;
            }
            Debug.Log($"[WaterFieldTests] perf mean of 3: FillBasin {fillSum / 3:F2} ms, edit rebuild {editSum / 3:F2} ms");
        }

        // Perf_BuildAllNow_Ms: timing for perf Task 6 (links on the GPU). A 256 m window (16 CPU tiles) on the bowl field,
        // Begin + BuildAllNow. Run on demand.
        [Test, Explicit, Category("GPU")]
        public void Perf_BuildAllNow_Ms()
        {
            var times = new List<double>();
            for (int run = 0; run < 3; run++)
            {
                Cleanup();
                var f = Field<BowlField>();
                f.c = new Vector2(128f, 128f);
                var w = Host(f, 256f, new Vector3(128f, 0f, 128f), 6f, build: false);
                w.End();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                w.Begin(new Vector3(128f, 0f, 128f));
                w.BuildAllNow();
                times.Add(sw.Elapsed.TotalMilliseconds);
                Assert.IsTrue(w.Ready);
            }
            Debug.Log($"[WaterFieldTests] perf 256 m CPU-tile window, Begin + BuildAllNow ms: {string.Join(", ", times.ConvertAll(x => x.ToString("F1")))}");
        }

        // Perf Task 6: tiles built progressively through Tick (GPU links, async mirror) end with the CPU grid's links equal to
        // a fresh CPU link of the whole window.
        [Test, Category("GPU")]
        public void CpuTiles_LinksEqualFreshLink()
        {
            var f = Field<BowlField>();
            f.c = new Vector2(128f, 128f);
            var w = Host(f, 256f, new Vector3(128f, 0f, 128f), 6f, build: false);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!w.Ready && sw.Elapsed.TotalSeconds < 20) { w.Tick(0.02f); System.Threading.Thread.Sleep(1); }
            Assert.IsTrue(w.Ready, "every tile lands through Tick");
            var g = w.Grid;
            var copy = (uint[])g.Links.Clone();
            WaterColumns.Link(g, 0, 0, g.N - 1, g.N - 1);
            int valid = 0;
            foreach (var fl in g.Flags) if ((fl & WaterColumns.FlagValid) != 0) valid++;
            Assert.Greater(valid, g.N * g.N / 2, "the bowl has open air");
            CollectionAssert.AreEqual(copy, g.Links);
        }

        // Perf Task 7 follow-up: a mirror copy that throws no longer strands its tile in flight. Tile 0 fails every time:
        // retried once on the CPU, then marked failed and walled off (its columns invalid on the CPU and the GPU, the
        // ring relinked). Tile 1 fails once: its retry lands with the columns of a fresh build and the links of a fresh
        // build with tile 0 removed.
        [Test, Category("GPU")]
        public void MirrorFailure_RetriesOnce_ThenFails()
        {
            var f = Field<BowlField>();
            var w = Host(f, 128f, new Vector3(64f, 0f, 64f), 6f, build: false);
            Assert.IsNotNull(w.MirrorForTests, "CSLink / CSPackMirror");
            int hits1 = 0;
            w.MirrorForTests.FailApplyForTests = tag => tag == 0 || (tag == 1 && hits1++ == 0);
            for (int k = 0; k < 3; k++) LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(@"\[WaterField\] tile [01] failed to build"));
            w.BuildAllNow();
            Assert.IsTrue(w.Ready, "a failing tile no longer holds Ready");
            Assert.AreEqual(1, w.FailedTiles);
            Assert.AreEqual(0, w.MirrorForTests.Pending);
            var g = w.Grid;
            var fresh = new WaterGrid(g.Origin, g.N, g.Cell, g.ScanTop);
            fresh.BuildCpu(f, 0, 0, g.N - 1, g.N - 1);
            for (int j = 0; j < 64; j++)   // the oracle: a fresh build with tile 0 a wall
                for (int i = 0; i < 64; i++)
                    for (int l = 0; l < L; l++) fresh.Flags[fresh.Index(i, j, l)] = 0u;
            WaterColumns.Link(fresh, 0, 0, g.N - 1, g.N - 1);
            var gpuFlags = new uint[w.Sim.Count]; w.Sim.FlagsBuffer.GetData(gpuFlags);
            var gpuLinks = new uint[w.Sim.Count]; w.Sim.LinksBuffer.GetData(gpuLinks);
            int wallBad = 0, bad = 0, intoWall = 0;
            for (int j = 0; j < 64; j++)
                for (int i = 0; i < 128; i++)
                    for (int l = 0; l < L; l++)
                    {
                        int k = g.Index(i, j, l);
                        if (i < 64) { if (g.Flags[k] != 0u || gpuFlags[k] != 0u) wallBad++; continue; }   // tile 0
                        if (g.Flags[k] != fresh.Flags[k] || g.Floor[k] != fresh.Floor[k] || g.Links[k] != fresh.Links[k] || gpuLinks[k] != g.Links[k]) bad++;
                        if (i == 64 && (g.Flags[k] & WaterColumns.FlagValid) != 0 && ((g.Links[k] >> 8) & 255u) != 255u) intoWall++;   // -x
                    }
            Assert.AreEqual(0, wallBad, "tile 0's columns are invalid on the CPU and the GPU");
            Assert.AreEqual(0, intoWall, "no link from tile 1 into tile 0");
            Assert.AreEqual(0, bad, "tile 1 equals a fresh build with tile 0 walled off");
        }

        // The single-failure case: one tile throws once and nothing else fails. BuildAllNow must wait for its retry.
        [Test, Category("GPU")]
        public void MirrorFailure_SingleRetry_BuildAllNowWaits()
        {
            var f = Field<BowlField>();
            var w = Host(f, 128f, new Vector3(64f, 0f, 64f), 6f, build: false);
            Assert.IsNotNull(w.MirrorForTests, "CSLink / CSPackMirror");
            int hits = 0;
            w.MirrorForTests.FailApplyForTests = tag => tag == 1 && hits++ == 0;
            LogAssert.Expect(LogType.Error, new System.Text.RegularExpressions.Regex(@"\[WaterField\] tile 1 failed to build, retrying"));
            w.BuildAllNow();
            Assert.IsTrue(w.Ready, "BuildAllNow returns with the retried tile built");
            Assert.AreEqual(0, w.FailedTiles);
            Assert.AreEqual(2, hits, "tile 1 applied twice: the injected failure, then the retry");
            var g = w.Grid;
            var fresh = new WaterGrid(g.Origin, g.N, g.Cell, g.ScanTop);
            fresh.BuildCpu(f, 0, 0, g.N - 1, g.N - 1);
            int bad = 0;
            for (int k = 0; k < g.Floor.Length; k++)
                if (g.Flags[k] != fresh.Flags[k] || g.Floor[k] != fresh.Floor[k] || g.Ceil[k] != fresh.Ceil[k] || g.Links[k] != fresh.Links[k]) bad++;
            Assert.AreEqual(0, bad, "the whole window equals a fresh build");
        }

        [Test, Category("GPU")]
        public void FillBasin_FillsToLevel_AndConserves()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            double added = w.FillBasin(new Vector3(32f, 0.2f, 32f), 1f);
            w.RefreshNow();
            var smp = w.Sample(new Vector3(32.5f, 0.5f, 32.5f));
            // bowl 0.01 r^2: a 1 m level reaches r = 10; the +1 ring (r in 11..13) must stay dry
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            int outside = 0, wet = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    float dx = i + 0.5f - 32f, dz = j + 0.5f - 32f, r = Mathf.Sqrt(dx * dx + dz * dz);
                    float dep = d[g.Index(i, j, 0)];
                    if (r > 11.5f && dep > 0f) outside++;
                    if (r < 9f && dep > 0f) wet++;
                }
            Debug.Log($"[WaterFieldTests] FillBasin: added {added:F2} m3, centre surface {smp.surface:F3}, wet inner {wet}, wet outside {outside}, sourced {w.Sourced:F2}");
            Assert.IsTrue(smp.valid);
            Assert.AreEqual(1f, smp.surface, 0.02f);
            Assert.AreEqual(0, outside, "cells outside the rim stay dry");
            Assert.Greater(added, 100.0);
            Assert.AreEqual(added, w.Sourced, 1e-3 * added, "the fill is booked as sourced");
            w.SettleNow(60f);
            double err = w.Volume + w.Drained + w.Lost - w.Sourced;
            Debug.Log($"[WaterFieldTests] FillBasin balance: volume {w.Volume:F2} drained {w.Drained:F2} lost {w.Lost:F2} sourced {w.Sourced:F2} error {err:F3}");
            Assert.LessOrEqual(Math.Abs(err), 0.005 * w.Sourced);
        }

        // The pit of PitField with a 2 x 2 island (floor 0.5) in its middle.
        class IslandPitField : DensityField
        {
            public static bool Island(float x, float z) => x >= 15f && x < 17f && z >= 15f && z < 17f;
            public override float Sample(Vector3 p, float filterWidth) => (Island(p.x, p.z) ? 0.5f : PitField.In(p.x, p.z) ? -1f : 0f) - p.y;
            protected override void OnValidate() { }
        }

        [Test, Category("GPU")]
        public void FillBasin_SeedOnIsland_FindsWater()
        {
            var f = Field<IslandPitField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 4f);
            double added = w.FillBasin(new Vector3(16f, 0.7f, 16f), -0.2f);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            Assert.Greater(added, 50.0, "the seed's own floor (0.5) is above the level, the pit beside it is found");
            Assert.AreEqual(0.8f, d[g.Index(11, 11, 0)], 0.02f, "pit cell filled to -0.2");
            Assert.AreEqual(0f, d[g.Index(30, 30, 0)], 1e-4f, "nothing outside the pit");
        }

        // The same pit with the island's top 1.8 m up: the seed (level - 0.5) is in rock, so CellFor finds no cell.
        class TallIslandPitField : DensityField
        {
            public override float Sample(Vector3 p, float filterWidth) => (IslandPitField.Island(p.x, p.z) ? 1.8f : PitField.In(p.x, p.z) ? -1f : 0f) - p.y;
            protected override void OnValidate() { }
        }

        [Test, Category("GPU")]
        public void FillBasin_SeedOnTallIsland_FindsWater()
        {
            var f = Field<TallIslandPitField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 4f);
            double added = w.FillBasin(new Vector3(16f, -0.7f, 16f), -0.2f);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            Assert.Greater(added, 50.0, "an island 2 m over the level still finds the pit around it");
            Assert.AreEqual(0.8f, d[g.Index(11, 11, 0)], 0.02f, "pit cell filled to -0.2");
            Assert.AreEqual(0f, d[g.Index(30, 30, 0)], 1e-4f, "nothing outside the pit");
        }

        [Test, Category("GPU")]
        public void FillBasin_StopsAtRim()
        {
            var f = Field<PitField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 4f);
            // the pit (x, z in [10, 22), 1 m deep, rim at y = 0): a fill to the rim level must not leave the pit
            double added = w.FillBasin(new Vector3(16f, -0.5f, 16f), 0f);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            int outside = 0, inside = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    bool pit = PitField.In(i + 0.5f, j + 0.5f);
                    float dep = d[g.Index(i, j, 0)];
                    if (!pit && dep > 0f) outside++;
                    if (pit && Mathf.Abs(dep - 1f) < 0.02f) inside++;
                }
            Debug.Log($"[WaterFieldTests] FillBasin rim: added {added:F2} m3, pit cells full {inside}, wet outside {outside}");
            Assert.AreEqual(144, inside);
            Assert.AreEqual(0, outside, "the fill stops at cells whose floor is at or above the level");
            Assert.AreEqual(144.0, added, 1.0);
        }

        [Test, Category("GPU")]
        public void FillBasin_LevelAboveSpill_ClampsToSpill()
        {
            var f = Field<NotchBowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            double added = w.FillBasin(new Vector3(32f, 0.2f, 32f), 1.0f, out float used);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            double expect = 0; int outside = 0; float maxSurface = float.NegativeInfinity;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    float x = i + 0.5f, z = j + 0.5f, dx = x - 32f, dz = z - 32f;
                    int idx = g.Index(i, j, 0);
                    float dep = d[idx];
                    if (dx * dx + dz * dz <= 8.5f * 8.5f) expect += Mathf.Max(0f, 0.58f - f.SurfaceY(x, z));
                    else if (dep > 0.001f) outside++;
                    if (dep > 0.001f) maxSurface = Mathf.Max(maxSurface, g.Floor[idx] + dep);
                }
            Debug.Log($"[WaterFieldTests] spill clamp: used {used:F3}, added {added:F2} m3, expected {expect:F2}, max surface {maxSurface:F3}, outside {outside}");
            Assert.LessOrEqual(used, 0.6f);
            Assert.LessOrEqual(maxSurface, 0.6f + 1e-3f, "the surface does not rise above the notch");
            Assert.AreEqual(0, outside, "no cell outside the bowl is wet");
            Assert.AreEqual(expect, added, 0.02 * expect, "the added volume is the bowl's volume at the spill");
        }

        [Test, Category("GPU")]
        public void FillBasin_LevelBelowSpill_IsUnchanged()
        {
            var f = Field<NotchBowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            w.FillBasin(new Vector3(32f, 0.2f, 32f), 0.4f, out float used);
            Assert.AreEqual(0.4f, used, 1e-6f);
        }

        [Test, Category("GPU")]
        public void FillBasin_SpringPondFillsToRim_ThenOverflows()
        {
            var f = Field<PitField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 4f);
            // a requested level far above the rim fills the pit to its rim (not the surrounding ground)
            w.FillBasin(new Vector3(16f, -0.5f, 16f), 5f, out float used);
            Assert.LessOrEqual(used, 0f, "capped at the rim");
            w.AddSpring(new Vector3(16f, -0.5f, 16f), 0.5f);
            w.SettleNow(60f);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            int outside = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    if (!PitField.In(i + 0.5f, j + 0.5f) && d[g.Index(i, j, 0)] > 1e-4f) outside++;
            Debug.Log($"[WaterFieldTests] spring pond overflow: wet cells outside the pit {outside}");
            Assert.Greater(outside, 0, "the spring's water overflows the rim");
        }

        [Test, Category("GPU")]
        public void FillBasin_SpillsIntoLowerPit_StopsAtOwnRim()
        {
            var f = Field<TwoPitField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            // the labs always pass the design's box: here it holds pit A (corners 7.8 m out) but not pit B (8.5 m), so
            // the request leaks out of the box over the ridge and is capped there (2026-12-19: a request that holds in
            // its box is filled whole, sub-basins included - FillBasin_SeedInShallowLobe_FillsToDesignLevel)
            double added = w.FillBasin(new Vector3(16f, 0.2f, 16f), 2f, out float used, 8f);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            int lowerWet = 0, upperFull = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    float x = i + 0.5f, z = j + 0.5f, dep = d[g.Index(i, j, 0)];
                    if (x >= 24f && x < 36f && z >= 10f && z < 22f && dep > 0.001f) lowerWet++;
                    if (x >= 10f && x < 22f && z >= 10f && z < 22f && Mathf.Abs(dep - 0.98f) < 0.01f) upperFull++;
                }
            Debug.Log($"[WaterFieldTests] two pits: used {used:F3}, added {added:F2} m3, lower pit wet {lowerWet}, upper full {upperFull}");
            Assert.AreEqual(0.98f, used, 0.005f);
            Assert.AreEqual(0, lowerWet, "the lower pit stays dry");
            Assert.AreEqual(144, upperFull);
        }

        [Test, Category("GPU")]
        public void FillBasin_ShallowPothole_IsFilled()
        {
            var f = Field<PotholeField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            double added = w.FillBasin(new Vector3(12f, 0.2f, 12f), 1f, out float used);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            int dry = 0, pothole = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    float x = i + 0.5f, z = j + 0.5f, dep = d[g.Index(i, j, 0)];
                    if (x >= 10f && x < 30f && z >= 10f && z < 30f)
                    {
                        if (dep < 0.9f) dry++;
                        if (x >= 18f && x < 20f && z >= 18f && z < 20f && Mathf.Abs(dep - 1.1f) < 0.02f) pothole++;
                    }
                }
            Debug.Log($"[WaterFieldTests] pothole: used {used:F3}, added {added:F1} m3, dry basin cells {dry}, pothole full {pothole}");
            Assert.AreEqual(1f, used, 1e-6f, "the level is not capped by a shallow pothole");
            Assert.AreEqual(0, dry);
            Assert.AreEqual(4, pothole);
        }

        [Test, Category("GPU")]
        public void FillBasin_StopsAtMaxRadius()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            const float R = 8f, level = 3f;
            double added = w.FillBasin(new Vector3(32f, 0.2f, 32f), level, R);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            int beyond = 0, wet = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    float dx = i + 0.5f - 32f, dz = j + 0.5f - 32f, r = Mathf.Sqrt(dx * dx + dz * dz);
                    if (d[g.Index(i, j, 0)] > 0f) { wet++; if (r > R + 0.75f) beyond++; }
                }
            Debug.Log($"[WaterFieldTests] max radius: added {added:F2} m3, wet {wet}, beyond {beyond}");
            Assert.Greater(wet, 0);
            Assert.AreEqual(0, beyond, "no wet cell farther than maxRadius");
            Assert.LessOrEqual(added, Mathf.PI * R * R * level);
        }

        // 2026-12-19 round 2: a seed outside the window is reported as skipped (the start-lakes log said "leaks at X, capped
        // at X (spill at (0, 0, 0))" and counted it as capped); a searched one has skipped == null.
        [Test, Category("GPU")]
        public void FillBasin_SeedOutsideWindow_Skipped()
        {
            var f = Field<SquareHallField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            Assert.AreEqual(0.0, w.FillBasin(new Vector3(500f, 0.2f, 32f), 3f, out _, 26f));
            Assert.AreEqual("outside the window", w.LastFill.skipped);
            Assert.IsFalse(w.LastFill.holds);
            Assert.Greater(w.FillBasin(new Vector3(32f, 0.2f, 32f), 3f, out _, 26f), 0.0);
            Assert.IsNull(w.LastFill.skipped, "a searched basin is not skipped");
        }

        // A square hall 48 x 48 m (x, z in [8, 56), floor 0) in ground at 6: closed, so a design level of 3 holds.
        class SquareHallField : DensityField
        {
            public static bool In(float x, float z) => x >= 8f && x < 56f && z >= 8f && z < 56f;
            public override float Sample(Vector3 p, float filterWidth) => (In(p.x, p.z) ? 0f : 6f) - p.y;
            protected override void OnValidate() { }
        }

        // 2026-12-19 "lakes won't fill in" (.superpowers/sdd/water-look-fixes/lake-fill-report.md): the labs pass the design's
        // box as its half side (CaveLab: WaterCaveLakes.Request.boxSize / 2, an axis-aligned square round the seed, as Pour's
        // lattice). FillBasin took it for a circle's radius, so a hall whose corners lie past the inscribed circle "leaked" at
        // its own floor and was capped under it: nothing filled (in the Editor log, 14 cavern and Cavernic lakes 0.6-8.8 m
        // under their design). The box half 26 holds the hall (its corners are 33 m from the seed).
        [Test, Category("GPU")]
        public void FillBasin_BoxIsTheDesignsSquare_HallCornersFill()
        {
            var f = Field<SquareHallField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            double added = w.FillBasin(new Vector3(32f, 0.2f, 32f), 3f, out float used, 26f);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            int full = 0, cornerFull = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    float x = i + 0.5f, z = j + 0.5f;
                    if (!SquareHallField.In(x, z) || Mathf.Abs(d[g.Index(i, j, 0)] - 3f) > 0.01f) continue;
                    full++;
                    if (Mathf.Abs(x - 32f) > 18f && Mathf.Abs(z - 32f) > 18f) cornerFull++;   // past the 26 m circle
                }
            var rep = w.LastFill;
            Debug.Log($"[WaterFieldTests] square hall: used {used:F3}, escape {rep.escape:F3}, holds {rep.holds}, added {added:F0} m3, full {full}, corners {cornerFull}");
            Assert.IsTrue(rep.holds, "the hall is closed inside its box");
            Assert.AreEqual(3f, used, 1e-6f);
            Assert.AreEqual(48 * 48, full);
            Assert.AreEqual(4 * 6 * 6, cornerFull);
            Assert.AreEqual(48.0 * 48.0 * 3.0, added, 1.0);
        }

        // 2026-12-19 bug 1 ("lakes too shallow"): a design level that holds in its basin is filled whole. The seed sits in
        // the shallow lobe (pit A, floor 0) of a lake whose deep lobe (pit B, floor -1) lies past a submerged ridge (1.0);
        // the old crest rule took the ridge for the spill (B is > 0.2 m under it) and capped a 1.5 m design at 0.98.
        [Test, Category("GPU")]
        public void FillBasin_SeedInShallowLobe_FillsToDesignLevel()
        {
            var f = Field<TwoPitField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            double added = w.FillBasin(new Vector3(16f, 0.2f, 16f), 1.5f, out float used, 25f);   // the box holds both pits (B's far corner is 20.3 m out)
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            int aFull = 0, bFull = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    float x = i + 0.5f, z = j + 0.5f, dep = d[g.Index(i, j, 0)];
                    if (x >= 10f && x < 22f && z >= 10f && z < 22f && Mathf.Abs(dep - 1.5f) < 0.01f) aFull++;
                    if (x >= 24f && x < 36f && z >= 10f && z < 22f && Mathf.Abs(dep - 2.5f) < 0.01f) bFull++;
                }
            var rep = w.LastFill;
            Debug.Log($"[WaterFieldTests] shallow lobe: used {used:F3}, escape {rep.escape:F3}, holds {rep.holds}, added {added:F1} m3, A full {aFull}, B full {bFull}");
            Assert.AreEqual(1.5f, used, 1e-6f, "the design level holds in the basin: not capped at the submerged ridge");
            Assert.IsTrue(rep.holds);
            Assert.AreEqual(144, aFull);
            Assert.AreEqual(144, bFull, "the deep lobe is part of the lake");
        }

        // Ground at 2; a gour-like cascade along +x: pool A (x 10..22, floor 0), its rim 0.9 (x 22..24), pool B (x 24..30,
        // floor 0.3), B's rim 0.95 (x 30..31), then a run at -1 to the window edge (a drain). All in z 10..22.
        class GourCascadeField : DensityField
        {
            public static float SurfaceY(float x, float z)
            {
                if (z < 10f || z >= 22f || x < 10f) return 2f;
                if (x < 22f) return 0f;
                if (x < 24f) return 0.9f;
                if (x < 30f) return 0.3f;
                if (x < 31f) return 0.95f;
                return -1f;
            }
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // A design level (1.0) the field's rims cannot hold (the sampled rim of A is 0.9: the gour pools' 1 m
        // under-resolution): the water would leave over B's rim (0.95) and run off. The cap is A's own rim, a crest just
        // under the design surface with a deep pool behind it - not B's rim, which would flood B over its own level.
        [Test, Category("GPU")]
        public void FillBasin_LeakyDesign_StopsAtOwnRimNearTheSurface()
        {
            var f = Field<GourCascadeField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            w.FillBasin(new Vector3(16f, 0.2f, 16f), 1.0f, out float used, 30f);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            int bWet = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    float x = i + 0.5f, z = j + 0.5f;
                    if (x >= 24f && x < 30f && z >= 10f && z < 22f && d[g.Index(i, j, 0)] > 1e-3f) bWet++;
                }
            var rep = w.LastFill;
            Debug.Log($"[WaterFieldTests] leaky cascade: used {used:F3}, escape {rep.escape:F3}, holds {rep.holds}, spill at {rep.spillAt}, B wet {bWet}");
            Assert.IsFalse(rep.holds);
            Assert.AreEqual(0.95f, rep.escape, 0.01f, "water at the design level leaves over B's rim");
            Assert.AreEqual(0.88f, used, 0.005f, "capped at A's own rim");
            Assert.AreEqual(0, bWet, "pool B is not flooded");
        }

        // 2026-12-19 bug 2 ("streams on the overhang below the water"): a pit (floor 0, walls at 6) with a rock slab
        // floating in it from y 1.5 to 2.5 over x 20..26, z 20..30. Its columns have two layers: under the slab [0, 1.5]
        // and over it [2.5, sky]. The pit's layer links to the slab columns' LOWER layer only (floor within StepUp), so
        // water reaches the slab's top only through the slab columns' own links back to the pit.
        class LedgeField : DensityField
        {
            public static bool Pit(float x, float z) => x >= 10f && x < 40f && z >= 10f && z < 40f;
            public static bool Slab(float x, float z) => x >= 20f && x < 26f && z >= 20f && z < 30f;
            public override float Sample(Vector3 p, float filterWidth)
            {
                float ground = (Pit(p.x, p.z) ? 0f : 6f) - p.y;
                return Slab(p.x, p.z) ? Mathf.Max(ground, Mathf.Min(p.y - 1.5f, 2.5f - p.y)) : ground;
            }
            protected override void OnValidate() { }
        }

        // FillBasin floods across links in both directions: the slab's top (under 1 m of the 3.5 m lake) starts full, not
        // dry (it was, and the sim cannot fill it from the lake either: the pit's link points at the layer under the slab).
        [Test, Category("GPU")]
        public void FillBasin_FillsSubmergedLedgeTop()
        {
            var f = Field<LedgeField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            const float level = 3.5f;
            Assert.Greater(w.FillBasin(new Vector3(15f, 0.2f, 15f), level), 1000.0);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            int top = 0, under = 0, slabCols = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    if (!LedgeField.Slab(i + 0.5f, j + 0.5f)) continue;
                    slabCols++;
                    for (int l = 0; l < L; l++)
                    {
                        int k = g.Index(i, j, l);
                        if ((g.Flags[k] & WaterColumns.FlagValid) == 0) continue;
                        if (g.Floor[k] > 2f && Mathf.Abs(g.Floor[k] + d[k] - level) < 0.02f) top++;
                        if (g.Floor[k] < 1f && d[k] >= g.Ceil[k] - g.Floor[k] - 0.02f) under++;
                    }
                }
            Debug.Log($"[WaterFieldTests] ledge: {slabCols} slab columns, top at the lake level {top}, under the slab full {under}");
            Assert.AreEqual(60, slabCols);
            Assert.AreEqual(60, top, "the slab's top is under the lake");
            Assert.AreEqual(60, under, "the layer under the slab is full");
        }

        // 2026-12-19 round 2 (lake-fill-report.md): the sim's rest state in a cell-layer under rock below the level is a
        // pressure head (head = floor + depth, uncapped). FillBasin filled it only to its ceiling, so the lake drained into
        // it: here 60 cells x 2 m under the slab over ~900 m2 of lake, ~0.13 m (a Cavernic hall: 0.36 m). Filled to the
        // level, the lake stands still.
        [Test, Category("GPU")]
        public void FillBasin_SubmergedLedge_LakeStaysAtLevel()
        {
            var f = Field<LedgeField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            const float level = 3.5f;
            Assert.Greater(w.FillBasin(new Vector3(15f, 0.2f, 15f), level), 1000.0);
            var d = w.Sim.ReadDepthNow(); var g = w.Grid;
            int under = 0;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    if (!LedgeField.Slab(i + 0.5f, j + 0.5f)) continue;
                    for (int l = 0; l < L; l++)
                    {
                        int k = g.Index(i, j, l);
                        if ((g.Flags[k] & WaterColumns.FlagValid) != 0 && g.Floor[k] < 1f && Mathf.Abs(g.Floor[k] + d[k] - level) < 0.01f) under++;
                    }
                }
            w.RefreshNow();
            float before = w.Sample(new Vector3(15f, level + 0.1f, 15f)).surface;
            w.SettleNow(20f);
            var after = w.Sample(new Vector3(15f, level + 0.1f, 15f));
            Debug.Log($"[WaterFieldTests] submerged ledge: under the slab at the lake's head {under} of 60; surface {before:F3} -> {after.surface:F3} after 20 s");
            Assert.AreEqual(60, under, "the layer under the slab holds the lake's head");
            Assert.IsTrue(after.valid);
            Assert.AreEqual(level, after.surface, 0.02f, "the lake does not drain into the pressurised layer");
        }

        // A full (pressurised) layer has no free surface: the layer under the slab draws no quad, and the lake's corners
        // around the slab stay at the lake level (they averaged in its surface = its ceiling, 1.5, and were clamped to it).
        [Test, Category("GPU")]
        public void Corners_FullLayerUnderLedge_DrawsNothing()
        {
            var f = Field<LedgeField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            const float level = 3.5f;
            Assert.Greater(w.FillBasin(new Vector3(15f, 0.2f, 15f), level), 1000.0);
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kCornersPath);
            Assert.IsNotNull(cs, kCornersPath);
            var g = w.Grid;
            using var corners = new WaterFieldCorners(cs);
            corners.Run(w.Sim, g, 0, 0, g.N);
            var c = corners.ReadNow();
            int drawnUnder = 0, lakeCorners = 0, offLevel = 0;
            for (int j = 1; j < g.N - 1; j++)
                for (int i = 1; i < g.N - 1; i++)
                    for (int l = 0; l < L; l++)
                    {
                        int k = g.Index(i, j, l);
                        if ((g.Flags[k] & WaterColumns.FlagValid) == 0) continue;
                        int q = (j * g.N + i) * L + l;
                        bool under = LedgeField.Slab(i + 0.5f, j + 0.5f) && g.Floor[k] < 1f;
                        for (int m = 0; m < 4; m++)
                        {
                            if (c[q * 4 + m].depth <= 0f) continue;
                            if (under) { drawnUnder++; continue; }
                            // the pit's own interior (not its shore row): every wet corner is on the lake surface
                            if (!LedgeField.Pit(i - 0.5f, j - 0.5f) || !LedgeField.Pit(i + 1.5f, j + 1.5f)) continue;
                            lakeCorners++;
                            if (Mathf.Abs(c[q * 4 + m].height - level) > 0.01f) offLevel++;
                        }
                    }
            Debug.Log($"[WaterFieldTests] ledge corners: {drawnUnder} wet corners on the full layer, {lakeCorners} lake corners, {offLevel} off the lake level");
            Assert.AreEqual(0, drawnUnder, "the full layer under the slab is not drawn");
            Assert.Greater(lakeCorners, 1000);
            Assert.AreEqual(0, offLevel, "the lake's surface is flat around and over the slab");
        }

        // A pocket under the slab that is NOT full (its water at 1.2, its roof at 1.5) beside the lake at 2.4 (a transient,
        // set by hand): two sheets. The lake's corners do not dip to the pocket's roof, and the pocket's corners do not
        // climb toward the lake (before: both met at the roof, 1.5, a sloped strip at the slab's edge).
        [Test, Category("GPU")]
        public void Corners_PocketUnderLedge_SeparateSheets()
        {
            var f = Field<LedgeField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            var g = w.Grid;
            const float lake = 2.4f, pocket = 1.2f;
            var d = new float[w.Sim.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    if (!LedgeField.Pit(i + 0.5f, j + 0.5f)) continue;
                    for (int l = 0; l < L; l++)
                    {
                        int k = g.Index(i, j, l);
                        if ((g.Flags[k] & WaterColumns.FlagValid) == 0 || g.Floor[k] > 1f) continue;   // the slab's top stays dry
                        d[k] = (LedgeField.Slab(i + 0.5f, j + 0.5f) ? pocket : lake) - g.Floor[k];
                    }
                }
            w.Sim.SetDepth(d);
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kCornersPath);
            using var corners = new WaterFieldCorners(cs);
            corners.Run(w.Sim, g, 0, 0, g.N);
            var c = corners.ReadNow();
            int lakeBad = 0, pocketBad = 0, lakeN = 0, pocketN = 0;
            for (int j = 1; j < g.N - 1; j++)
                for (int i = 1; i < g.N - 1; i++)
                {
                    if (!LedgeField.Pit(i - 0.5f, j - 0.5f) || !LedgeField.Pit(i + 1.5f, j + 1.5f)) continue;
                    int k = g.Index(i, j, 0);
                    if ((g.Flags[k] & WaterColumns.FlagValid) == 0 || g.Floor[k] > 1f) continue;
                    bool under = LedgeField.Slab(i + 0.5f, j + 0.5f);
                    int q = (j * g.N + i) * L;
                    for (int m = 0; m < 4; m++)
                    {
                        if (c[q * 4 + m].depth <= 0f) continue;
                        float h = c[q * 4 + m].height;
                        if (under) { pocketN++; if (Mathf.Abs(h - pocket) > 0.01f) pocketBad++; }
                        else { lakeN++; if (Mathf.Abs(h - lake) > 0.01f) lakeBad++; }
                    }
                }
            Debug.Log($"[WaterFieldTests] pocket under the slab: {lakeN} lake corners ({lakeBad} off), {pocketN} pocket corners ({pocketBad} off)");
            Assert.Greater(lakeN, 1000); Assert.Greater(pocketN, 100);
            Assert.AreEqual(0, lakeBad, "the lake does not dip to the pocket's roof");
            Assert.AreEqual(0, pocketBad, "the pocket does not climb toward the lake");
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

        // Task 6: the debug renderer's shader compiles (an errored material draws nothing and logs once).
        [Test]
        public void DebugShader_Compiles()
        {
            var sh = Shader.Find("MarchingCubes/Water/FieldDebug");
            Assert.IsNotNull(sh, "MarchingCubes/Water/FieldDebug (Shaders/Water/Field/WaterFieldDebug.shader)");
            Assert.IsFalse(ShaderUtil.ShaderHasError(sh), "WaterFieldDebug.shader has compile errors");
        }

        // ------------------------------------------------------------------ Phase 2 Task B: the surface renderer

        const string kCornersPath = "Assets/TerrainGen/Shaders/Water/Field/WaterFieldCorners.compute";

        [Test]
        public void SurfaceShader_Compiles()
        {
            var sh = Shader.Find("MarchingCubes/Water/FieldSurface");
            Assert.IsNotNull(sh, "MarchingCubes/Water/FieldSurface (Shaders/Water/Field/WaterFieldSurface.shader)");
            Assert.IsFalse(ShaderUtil.ShaderHasError(sh), "WaterFieldSurface.shader has compile errors");
            var modes = new List<string>();
            for (int p = 0; p < sh.passCount; p++) modes.Add(sh.FindPassTagValue(p, new UnityEngine.Rendering.ShaderTagId("LightMode")).name);
            CollectionAssert.Contains(modes, "UniversalForward");
            CollectionAssert.Contains(modes, "DepthNormals");
        }

        // The corner pass on a pond (bowl filled to 1 m): interior corners sit on the surface; the corners of the dry rim
        // cells that touch no wet cell sink under the floor (the terrain cuts the water at the contact line); the rim cells'
        // corners shared with the pond sit on the surface too (no crack at the shore).
        // Wet ground: a column under a thin sheet (2 cm) reads wet (channel = its layer), a dry column reads 0, and after the
        // water leaves the texel dries over ~60 s (half at ~30 s, gone by ~70 s).
        [Test, Category("GPU")]
        public void Wetness_MarksThinWater()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            var g = w.Grid;
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(WaterField.WetnessPath);
            Assert.IsNotNull(cs, WaterField.WetnessPath);
            w.wetnessShader = cs;
            int wi = 10, wj = 10, di = 40, dj = 40;
            int a = g.Index(wi, wj, 0), b = g.Index(di, dj, 0);
            Assert.AreNotEqual(0u, g.Flags[a] & WaterColumns.FlagValid);
            var d = w.Sim.ReadDepthNow();
            d[a] = 0.02f; d[b] = 0f;
            w.Sim.UploadDepth(d, 0, 0, g.N - 1, g.N - 1);
            w.UpdateWetnessNow(0.5f);
            var px = w.Wetness.ReadWetNow();
            Assert.Greater(px[wj * g.N + wi].r, 127, "thin sheet column must be wet");
            Assert.AreEqual(0, px[dj * g.N + di].r, "dry column");
            Assert.AreEqual(0, px[wj * g.N + wi].g, "other layers stay dry");

            d[a] = 0f;
            w.Sim.UploadDepth(d, 0, 0, g.N - 1, g.N - 1);
            w.UpdateWetnessNow(30f);
            px = w.Wetness.ReadWetNow();
            Assert.That(px[wj * g.N + wi].r, Is.InRange(1, 200), "drying: still damp after 30 s");
            w.UpdateWetnessNow(40f);
            px = w.Wetness.ReadWetNow();
            Assert.AreEqual(0, px[wj * g.N + wi].r, "dry after 70 s");
        }

        // ------------------------------------------------------------------ Task F: caustics from the field

        // The wetness pass publishes each layer's surface (depth = surface - floor) and sky flag; the reflected caustics'
        // gate (CPU mirror of WaterFieldReflectGate) lights rock above / beside deep water only, never faces pointing up.
        [Test, Category("GPU")]
        public void Caustics_OnlyOverDeepWater()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            var g = w.Grid;
            w.wetnessShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(WaterField.WetnessPath);
            int ai = 32, aj = 32, bi = 50, bj = 50, ci = 12, cj = 50;   // deep, shallow, dry
            int a = g.Index(ai, aj, 0), b = g.Index(bi, bj, 0), c = g.Index(ci, cj, 0);
            Assert.AreNotEqual(0u, g.Flags[a] & WaterColumns.FlagValid);
            Assert.AreNotEqual(0u, g.Flags[b] & WaterColumns.FlagValid);
            Assert.AreNotEqual(0u, g.Flags[c] & WaterColumns.FlagValid, "the dry fixture column is a valid (dry) layer");
            var d = w.Sim.ReadDepthNow();
            d[a] = 1f; d[b] = 0.1f; d[c] = 0f;
            w.Sim.UploadDepth(d, 0, 0, g.N - 1, g.N - 1);
            w.UpdateWetnessNow(0.5f);
            var surf = w.Wetness.ReadSurfNow();
            var floor = w.Wetness.ReadFloorNow();
            var flow = w.Wetness.ReadFlowNow();
            int pa = aj * g.N + ai, pb = bj * g.N + bi, pc = cj * g.N + ci;
            float depthA = surf[pa].r - floor[pa].r, depthB = surf[pb].r - floor[pb].r;
            Assert.AreEqual(1f, depthA, 0.01f, "deep column: surface - floor");
            Assert.AreEqual(0.1f, depthB, 0.01f, "shallow column: surface - floor");
            // a dry layer's surface is its floor (depth 0; the caustics fade it out by depth, not by a -6e4 sentinel per
            // column, which made the bed and roof caustics switch per cell); -6e4 is left for "no layer"
            Assert.AreEqual(0f, surf[pc].r - floor[pc].r, 1e-3f, "dry column: surface = floor (depth 0)");
            Assert.GreaterOrEqual(flow[pa].r, 1f, "open-sky layer: flow channel positive (sun-lit caustics)");

            const float fade = 4f, reach = 2.5f;
            float down = WaterFieldWetness.ReflectGate(depthA, 1f, 0f, -1f, fade, reach);
            Assert.Greater(down, 0.1f, "rock 1 m over 1 m deep water, facing down");
            Assert.Less(WaterFieldWetness.ReflectGate(depthB, 1f, 0f, -1f, fade, reach), down, "0.1 m deep: less than 1 m deep");
            Assert.AreEqual(0f, WaterFieldWetness.ReflectGate(depthA, 1f, 0f, 1f, fade, reach), "a face pointing up: none");
            float wall = WaterFieldWetness.ReflectGate(depthA, 1f, 1.5f, 0f, fade, reach);
            Assert.That(wall, Is.GreaterThan(0f).And.LessThan(down), "a wall 1.5 m beside the water: some, less than over it");
            Assert.AreEqual(0f, WaterFieldWetness.ReflectGate(depthA, 4.5f, 0f, -1f, fade, reach), "gone 4 m above the surface");
            Assert.AreEqual(0f, WaterFieldWetness.ReflectGate(depthA, -0.5f, 0f, -1f, fade, reach), "under the surface: none");
        }

        // 2026-12-19 lake round 4: a column with more layers than the four wet/caustic channels publishes the wet ones,
        // then the cavity just above each, then the rest top down; four or fewer: all of them.
        [Test]
        public void Wetness_PickLayers_WetThenTheCavityAboveThenTop()
        {
            Assert.AreEqual(0b1011u, WaterFieldWetness.PickLayers(0b1011u, 0u), "four or fewer valid: all");
            Assert.AreEqual(0b111100u, WaterFieldWetness.PickLayers(0b111111u, 0u), "six dry: the topmost four");
            Assert.AreEqual(0b110110u, WaterFieldWetness.PickLayers(0b111111u, 0b10u), "wet 1: 1, its cavity 2, then 5 and 4");
            Assert.AreEqual(0b011110u, WaterFieldWetness.PickLayers(0b111111u, 0b1010u), "wet 1 and 3: both and the cavities 2 and 4");
            Assert.AreEqual(0b110011u, WaterFieldWetness.PickLayers(0b111111u, 0b100001u), "wet 0 and 5: both, 0's cavity 1 (none over 5), then 4");
            Assert.AreEqual(0b111010u, WaterFieldWetness.PickLayers(0b111111u, 0b111010u), "four wet: those four");
            Assert.AreEqual(0b111100u, WaterFieldWetness.PickLayers(0b111111u, 0b111111u), "six wet: the topmost four");
        }

        // The six-layer column of a hall under arches (floors 0, 10, .., 50 m) whose wet set changes over passes: the
        // drying memory stays on its own floor when the published set changes (no wetness on another layer's floor, no
        // layer dried at once), and the cavity over the water is published (its floor, so the caustic cascade keeps its
        // pixels out of the water under its rock).
        [Test, Category("GPU")]
        public void Wetness_SixLayers_MemoryFollowsItsFloor_CavityAboveWaterPublished()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            Assert.AreEqual(6, WaterColumns.Layers);
            const int n = 8, L = 6, ci = 3, cj = 3;
            var g = new WaterGrid(Vector3.zero, n, 1f, 100f);
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    int k = g.Index(i, j, 0);
                    g.Floor[k] = 0f; g.Ceil[k] = 1e6f; g.Flags[k] = WaterColumns.FlagValid | WaterColumns.FlagSky;
                }
            for (int l = 0; l < L; l++)
            {
                int k = g.Index(ci, cj, l);
                g.Floor[k] = 10f * l; g.Ceil[k] = l == L - 1 ? 1e6f : 10f * l + 8f;
                g.Flags[k] = WaterColumns.FlagValid | (l == L - 1 ? WaterColumns.FlagSky : 0u);
            }
            var simCs = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Water/Field/WaterFieldSim.compute");
            var wetCs = AssetDatabase.LoadAssetAtPath<ComputeShader>(WaterField.WetnessPath);
            Assert.IsNotNull(simCs); Assert.IsNotNull(wetCs);
            using (var sim = new WaterFieldSim(simCs, g))
            using (var wet = new WaterFieldWetness(wetCs))
            {
                int q = cj * n + ci;
                var d = new float[n * n * L];
                // the wetness (0..255) published on the floor at y, or -1 when that floor is not published
                int WetOn(float y, out uint pick)
                {
                    var px = wet.ReadWetNow(); var fl = wet.ReadFloorNow();
                    pick = wet.ReadPickNow()[q];
                    for (int c = 0; c < 4; c++) if (Mathf.Abs(fl[q][c] - y) < 1e-3f) return px[q][c];
                    return -1;
                }
                void Pass(float dt, int wetLayer)
                {
                    System.Array.Clear(d, 0, d.Length);
                    if (wetLayer >= 0) d[g.Index(ci, cj, wetLayer)] = 0.5f;
                    sim.UploadDepth(d, 0, 0, n - 1, n - 1);
                    wet.Run(sim, g, dt);
                }

                Pass(0.5f, 1);
                Assert.AreEqual(255, WetOn(10f, out uint p1), "pass 1: layer 1 wet");
                Assert.AreEqual(WaterFieldWetness.PickLayers(0b111111u, 0b10u), p1, "pass 1: the CPU mirror's set");
                Assert.AreEqual(0, WetOn(20f, out _), "pass 1: the cavity over the water is published, dry");
                Assert.AreEqual(-1, WetOn(0f, out _), "pass 1: the bottom layer left out");

                Pass(1f, 3);   // the water moves up to layer 3; layer 1 dries for 1 s
                int w1 = WetOn(10f, out uint p2);
                Assert.AreEqual(0b011110u, p2, "pass 2: wet 1 (memory) and 3, and their cavities");
                Assert.That(w1, Is.InRange(245, 253), "pass 2: layer 1 is drying, not dry at once");
                Assert.AreEqual(255, WetOn(30f, out _), "pass 2: layer 3 wet");
                Assert.AreEqual(0, WetOn(20f, out _), "pass 2: layer 2's floor has no wetness of another layer");
                Assert.AreEqual(0, WetOn(40f, out _), "pass 2: layer 4's floor has none");

                Pass(30f, -1);   // all dry: half the drying time
                Assert.That(WetOn(10f, out uint p3), Is.InRange(116, 130), "pass 3: layer 1 half dry, on its own floor");
                Assert.AreEqual(p2, p3, "pass 3: the set holds while the memory lasts");
                Assert.That(WetOn(30f, out _), Is.InRange(120, 132), "pass 3: layer 3 half dry, on its own floor");
                Assert.AreEqual(0, WetOn(20f, out _), "pass 3: layer 2 still dry");
                Assert.AreEqual(0, WetOn(40f, out _), "pass 3: layer 4 still dry");

                Pass(40f, -1);   // dry
                WetOn(50f, out uint p4);
                Assert.AreEqual(0b111100u, p4, "pass 4: dry, the topmost four");
                foreach (float y in new[] { 20f, 30f, 40f, 50f }) Assert.AreEqual(0, WetOn(y, out _), $"pass 4: floor {y} dry");

                var fl0 = wet.ReadFloorNow(); var wt0 = wet.ReadWetNow();
                Assert.AreEqual(0f, fl0[0][0], 1e-4f, "a one-layer column: channel 0 is its layer");
                Assert.AreEqual(0, wt0[0].r, "a one-layer column: dry");
            }
        }

        // Task 5: shallow gour pools and high cave roofs now get light; streams, up-facing faces and far water stay dark.
        [Test]
        public void Caustics_ReflectGate_ShallowPoolsAndRoofs()
        {
            var w = new GameObject("wf-caustic-defaults").AddComponent<WaterField>();
            try
            {
                Assert.AreEqual(16f, w.reflectedCausticHeight);
                Assert.AreEqual(0.6f, w.reflectedCausticStrength);
                Assert.AreEqual(6f, w.reflectedCausticReach);
                float h = w.reflectedCausticHeight, r = w.reflectedCausticReach;
                Assert.GreaterOrEqual(WaterFieldWetness.ReflectGate(0.35f, 3f, 0f, -1f, h, r), 0.4f, "gour pool, roof 3 m up");
                Assert.AreEqual(0f, WaterFieldWetness.ReflectGate(0.02f, 1f, 0f, -1f, h, r), "a stream stays off");
                Assert.AreEqual(0f, WaterFieldWetness.ReflectGate(1f, 1f, 0f, 1f, h, r), "up-facing face: none");
                Assert.Less(WaterFieldWetness.ReflectGate(1f, 1f, 60f, 0f, h, r), 1e-3f, "far from the water: none");
                Assert.AreEqual(0f, WaterFieldWetness.ReflectGate(1f, 17f, 0f, -1f, h, r), "above the height limit: none");
                Assert.AreEqual(0.05f, WaterFieldWetness.DeepMin);
                Assert.AreEqual(0.3f, WaterFieldWetness.DeepFull);
            }
            finally { Object.DestroyImmediate(w.gameObject); }
        }

        // W3 (2026-12-19): the caustics travel farther. Under water: full to 2.5 m, then e-folding over 6 m (was 1.5 m and
        // 2.5 m: gone by ~6 m). Above water: a wall 7 m from the water still catches some (the near texture reaches 8.5 m, Reach 6 m
        // fades it), up to 16 m above the surface, and sloped banks catch some (only faces within ~14 deg of up are left out).
        [Test]
        public void Caustics_Reach_W3()
        {
            var w = new GameObject("wf-caustic-reach").AddComponent<WaterField>();
            try
            {
                Assert.AreEqual(6f, w.underwaterCausticDepthFade);
                Assert.AreEqual(1f, WaterFieldWetness.UnderwaterDepthResponse(2.4f), 1e-5f, "full to 2.5 m");
                Assert.AreEqual(Mathf.Exp(-1.5f / 6f), WaterFieldWetness.UnderwaterDepthResponse(4f), 1e-5f);
                Assert.Greater(WaterFieldWetness.UnderwaterDepthResponse(6f), 0.5f);
                Assert.That(WaterFieldWetness.UnderwaterDepthResponse(9f), Is.InRange(0.3f, 0.4f), "still visible at 9 m");
                Assert.Less(WaterFieldWetness.UnderwaterDepthResponse(0.05f), 0.5f, "fades in at the waterline");
                float h = w.reflectedCausticHeight, r = w.reflectedCausticReach;
                Assert.Greater(WaterFieldWetness.ReflectGate(1f, 1f, 7f, 0f, h, r), 0.25f, "a wall 7 m from the water");
                Assert.Greater(WaterFieldWetness.ReflectGate(1f, 10f, 0f, -1f, h, r), 0.1f, "a roof 10 m up");
                Assert.Greater(WaterFieldWetness.ReflectGate(1f, 1f, 2f, 0.9f, h, r), 0f, "a sloped bank (normal y 0.9)");
                Assert.AreEqual(0f, WaterFieldWetness.ReflectGate(1f, 1f, 2f, 0.98f, h, r), "a flat shore stays plain");
            }
            finally { Object.DestroyImmediate(w.gameObject); }
        }

        // Water nearby (2026-12-19 review fix): the near texture's CPU mirror is the exact Euclidean nearest deep column
        // within the radius (brute force over a random mask), and none outside it.
        [Test]
        public void Caustics_NearReference_IsExactNearest()
        {
            const int n = 40, radius = 9;
            var rng = new System.Random(7);
            var surf = new Color[n * n];
            var floor = new Color[n * n];
            for (int q = 0; q < n * n; q++)
            {
                floor[q] = new Color(1f, 6e4f, 6e4f, 6e4f);
                bool deep = rng.NextDouble() < 0.01;
                surf[q] = new Color(deep ? 1.5f : (rng.NextDouble() < 0.05 ? 1.02f : -6e4f), -6e4f, -6e4f, -6e4f);   // deep / thin / dry
            }
            var near = WaterFieldWetness.NearestDeepReference(surf, floor, n, radius, WaterFieldWetness.DeepMin);
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    int bestD2 = int.MaxValue;
                    for (int z = 0; z < n; z++)
                        for (int x = 0; x < n; x++)
                        {
                            if (surf[z * n + x].r - floor[z * n + x].r < WaterFieldWetness.DeepMin) continue;
                            int d2 = (x - i) * (x - i) + (z - j) * (z - j);
                            if (d2 <= radius * radius && d2 < bestD2) bestD2 = d2;
                        }
                    var o = near[j * n + i];
                    if (bestD2 == int.MaxValue) { Assert.AreEqual(WaterFieldWetness.NearNone, o.x, $"({i},{j}) has none in reach"); continue; }
                    Assert.AreEqual(bestD2, o.x * o.x + o.y * o.y, 1e-3f, $"({i},{j}) nearest");
                    int ti = i + (int)o.x, tj = j + (int)o.y;
                    Assert.GreaterOrEqual(surf[tj * n + ti].r - floor[tj * n + ti].r, WaterFieldWetness.DeepMin, $"({i},{j}) points at deep water");
                }
        }

        // The near texture on the GPU (CSNearRow + CSNearCol) matches its CPU mirror: one deep column in the bowl.
        [Test, Category("GPU")]
        public void Caustics_NearTexture_MatchesReference()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            var g = w.Grid;
            w.wetnessShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(WaterField.WetnessPath);
            int ai = 32, aj = 32, a = g.Index(ai, aj, 0);
            Assert.AreNotEqual(0u, g.Flags[a] & WaterColumns.FlagValid);
            var d = w.Sim.ReadDepthNow();
            for (int q = 0; q < d.Length; q++) d[q] = 0f;
            d[a] = 1f;
            w.Sim.UploadDepth(d, 0, 0, g.N - 1, g.N - 1);
            w.UpdateWetnessNow(0.5f);
            var c2 = Shader.GetGlobalVector("_WaterFieldCaustics2");
            float deepMin = c2.w > 0f ? c2.z : 0.3f;   // as Run
            int radius = WaterFieldWetness.NearRadiusCells(g.Cell);
            var cpu = WaterFieldWetness.NearestDeepReference(w.Wetness.ReadSurfNow(), w.Wetness.ReadFloorNow(), g.N, radius, deepMin);
            var gpu = w.Wetness.ReadNearNow();
            for (int q = 0; q < cpu.Length; q++)
            {
                if (cpu[q].x > 1e3f) { Assert.Greater(gpu[q].r, 1e3f, $"texel {q}: none"); continue; }
                Assert.AreEqual(cpu[q].x, gpu[q].r, 1e-3f, $"texel {q} dx");
                Assert.AreEqual(cpu[q].y, gpu[q].g, 1e-3f, $"texel {q} dz");
            }
            Assert.AreEqual(-3f, gpu[aj * g.N + ai + 3].r, 1e-3f, "3 cells east of the water: 3 back west");
            Assert.AreEqual(0f, gpu[aj * g.N + ai + 3].g, 1e-3f);
            Assert.Greater(gpu[aj * g.N + ai + 12].r, 1e3f, "12 m away: no water in reach");
            Assert.AreEqual(new Vector4(g.Cell, g.N, 1f, 1f / g.N), Shader.GetGlobalVector("_WaterFieldNearInfo"));
        }

        // The reflected caustics' distance is the true distance to the water's column (no steps at the old probe distances
        // 0.75 / 2 / 4 / 7 m) and tapers out to the near texture's reach instead of cutting at it.
        [Test]
        public void Caustics_TrueDistance_NoBands()
        {
            const float h = 16f, r = 6f;
            float prev = WaterFieldWetness.ReflectGate(1f, 1f, 0f, 0f, h, r), maxStep = 0f;
            for (float x = 0.05f; x <= WaterFieldWetness.NearEnd + 1e-4f; x += 0.05f)
            {
                float g = WaterFieldWetness.ReflectGate(1f, 1f, x, 0f, h, r);
                maxStep = Mathf.Max(maxStep, Mathf.Abs(g - prev));
                prev = g;
            }
            Assert.Less(maxStep, 0.02f, "smooth in distance");
            Assert.AreEqual(0f, prev, 1e-4f, "gone at the reach's end");
            Assert.Greater(WaterFieldWetness.ReflectGate(1f, 1f, 7f, 0f, h, r), 0.25f, "a wall 7 m from the water");
            // the distance to the column's square: continuous across a texel, 0 over the column itself
            Assert.AreEqual(0f, WaterFieldWetness.DistanceToColumn(new Vector2(10.3f, 5.9f), 10, 5, 1f), 1e-5f);
            Assert.AreEqual(2.25f, WaterFieldWetness.DistanceToColumn(new Vector2(13.25f, 5.5f), 10, 5, 1f), 1e-5f);
            Assert.AreEqual(5f, WaterFieldWetness.DistanceToColumn(new Vector2(14f, 10f), 10, 5, 1f), 1e-5f, "3-4-5 to the corner");
            Assert.GreaterOrEqual(WaterFieldWetness.NearRadiusCells(1f) - 0.5f, WaterFieldWetness.NearEnd, "the texture reaches the taper's end");
            // a face sees the water it faces: all facing it, none turned away, a little side-on; a roof sees all of it
            Assert.AreEqual(1f, WaterFieldWetness.AimAtWater(new Vector2(3f, 0f), new Vector2(1f, 0f), 2.5f), 1e-5f);
            Assert.AreEqual(0f, WaterFieldWetness.AimAtWater(new Vector2(3f, 0f), new Vector2(-1f, 0f), 2.5f), 1e-5f);
            Assert.That(WaterFieldWetness.AimAtWater(new Vector2(3f, 0f), new Vector2(0f, 1f), 2.5f), Is.InRange(0.2f, 0.3f));
            Assert.AreEqual(1f, WaterFieldWetness.AimAtWater(new Vector2(3f, 0f), new Vector2(0.1f, 0f), 2.5f), 1e-5f);
        }

        // Review Minor 3: a dry cave passage just under an open-sky lake's bed gets none of the lake's caustics; the lake's
        // own sloped bed does. 2026-12-19 grid fix: each of the four bilinear columns brings the layer with the highest
        // floor at most 1 m over the pixel (UnderwaterLayer); a wall under a column's floor is lit through the water
        // columns beside it, not by a 4 m guard on its own column (which drew the caustics per column).
        [Test]
        public void Caustics_CaveUnderLake_NoLeak()
        {
            // a column with the cave's layer (floor -3.5, channel 0) under the lake's (floor 0, channel 1)
            Assert.AreEqual(0, WaterFieldWetness.UnderwaterLayer(-3.4f, -3.5f, 0f), "cave floor under the lake: the cave's layer");
            Assert.AreEqual(0, WaterFieldWetness.UnderwaterLayer(-1.5f, -3.5f, 0f), "cave wall under the lake: the cave's layer");
            Assert.AreEqual(1, WaterFieldWetness.UnderwaterLayer(-0.4f, -3.5f, 0f), "the lake bed, sloping under its texel's floor");
            Assert.AreEqual(-1, WaterFieldWetness.UnderwaterLayer(-2f, 0f), "2 m under a single-layer column: not its water");
            Assert.AreEqual(0, WaterFieldWetness.UnderwaterLayer(-0.5f, -0.4f, 6e4f), "no layer (6e4) is never chosen");
        }

        // Fix round 1: cave pools get lamp-lit underwater caustics; none in a stream, none at the surface, off at strength 0.
        [Test]
        public void Caustics_CaveUnderwater_Gate()
        {
            var w = new GameObject("wf-cave-uw").AddComponent<WaterField>();
            try
            {
                Assert.Greater(w.caveUnderwaterCausticStrength, 0.3f, "on by default, reads clearly");
                Assert.AreEqual(0f, WaterFieldWetness.CaveUnderwaterGate(0.02f, 0.02f), "a 2 cm stream: none");
                Assert.AreEqual(0f, WaterFieldWetness.CaveUnderwaterGate(0.5f, 0f), "at the surface (or above it): none");
                Assert.AreEqual(0f, WaterFieldWetness.CaveUnderwaterGate(0.5f, -1f), "above the water: none");
                Assert.AreEqual(1f, WaterFieldWetness.CaveUnderwaterGate(0.5f, 0.3f), 1e-4f, "a 0.5 m pool, 0.3 m down: full");
                Assert.That(WaterFieldWetness.CaveUnderwaterGate(0.5f, 0.05f), Is.GreaterThan(0f).And.LessThan(1f), "fades in from the surface");
            }
            finally { Object.DestroyImmediate(w.gameObject); }
        }

        // The shaders that include WaterCaustics.hlsl (and the water shaders) still compile.
        [Test]
        public void Caustics_ShadersCompile()
        {
            foreach (var path in new[]
            {
                "Assets/TerrainGen/Shaders/SandTerrain.shader", "Assets/TerrainGen/Shaders/Rocks/Rock.shader",
                "Assets/TerrainGen/Shaders/Water/Water.shader", "Assets/TerrainGen/Shaders/Water/Field/WaterFieldSurface.shader",
            })
            {
                var sh = AssetDatabase.LoadAssetAtPath<Shader>(path);
                Assert.IsNotNull(sh, path);
                Assert.IsFalse(ShaderUtil.ShaderHasError(sh), path + " has compile errors");
            }
        }

        [Test, Category("GPU")]
        public void Corners_ShoreSinksUnderFloor()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            const float level = 1f;
            Assert.Greater(w.FillBasin(new Vector3(32f, 0.2f, 32f), level), 100.0);
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kCornersPath);
            Assert.IsNotNull(cs, kCornersPath);
            var g = w.Grid;
            using var corners = new WaterFieldCorners(cs);
            corners.Run(w.Sim, g, 0, 0, g.N);
            var c = corners.ReadNow();
            Assert.AreEqual(g.N * g.N * L * 4, c.Length);
            var d = w.Sim.ReadDepthNow();
            bool Wet(int i, int j)
            {
                if (i < 0 || j < 0 || i >= g.N || j >= g.N) return false;
                int k = g.Index(i, j, 0);
                return (g.Flags[k] & WaterColumns.FlagValid) != 0 && d[k] > WaterFieldCorners.WetDepth;
            }
            int interior = 0, sunk = 0, shared = 0, bad = 0;
            for (int j = 1; j < g.N - 1; j++)
                for (int i = 1; i < g.N - 1; i++)
                {
                    int idx = g.Index(i, j, 0);
                    if ((g.Flags[idx] & WaterColumns.FlagValid) == 0) continue;
                    int q = (j * g.N + i) * L;   // drawn square = the whole window: local index = cell-layer index
                    if (Wet(i, j))
                    {
                        bool all = true;
                        for (int dj = -1; dj <= 1; dj++) for (int di = -1; di <= 1; di++) all &= Wet(i + di, j + dj);
                        if (!all) continue;
                        interior++;
                        for (int k = 0; k < 4; k++) if (Mathf.Abs(c[q * 4 + k].height - level) > 0.001f) bad++;
                        continue;
                    }
                    if (!(Wet(i + 1, j) || Wet(i - 1, j) || Wet(i, j + 1) || Wet(i, j - 1))) continue;
                    for (int k = 0; k < 4; k++)
                    {
                        int sx = (k & 1) != 0 ? 1 : -1, sz = (k & 2) != 0 ? 1 : -1;
                        bool touches = Wet(i + sx, j) || Wet(i, j + sz) || Wet(i + sx, j + sz);
                        float h = c[q * 4 + k].height;
                        if (touches) { shared++; if (Mathf.Abs(h - level) > 0.001f) bad++; }
                        else
                        {
                            // the rule: within [wetMin - Sink, wetMin] (wetMin = the pond level here); where the bank is
                            // above the water the corner is still under the terrain (floor - 0.04 or lower)
                            sunk++;
                            if (h > level + 0.001f || h < level - WaterFieldCorners.Sink - 0.001f) bad++;
                            if (g.Floor[idx] > level && h > g.Floor[idx] - 0.04f) bad++;
                        }
                    }
                }
            Debug.Log($"[WaterFieldTests] corners: {interior} interior cells, {shared} shore corners on the surface, {sunk} rim corners sunk, {bad} wrong");
            Assert.Greater(interior, 100);
            Assert.Greater(sunk, 10);
            Assert.Greater(shared, 10);
            Assert.AreEqual(0, bad);
        }

        // A pool (floor 0, x z in [20, 30)) behind a one-cell rim at 1.2 m; outside the rim the ground is 0.4.
        class RimmedPoolField : DensityField
        {
            public static bool Pool(float x, float z) => x >= 20f && x < 30f && z >= 20f && z < 30f;
            public static bool Rim(float x, float z) => x >= 19f && x < 31f && z >= 19f && z < 31f && !Pool(x, z);
            public float SurfaceY(float x, float z) => Pool(x, z) ? 0f : Rim(x, z) ? 1.2f : 0.4f;
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // A dry corner never sinks more than Sink under its quad's lowest wet corner (no skirt over a drop outside a
        // thin rim), and never rises above it.
        [Test, Category("GPU")]
        public void Corners_DryCornerNeverSkirts()
        {
            var f = Field<RimmedPoolField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            const float level = 1.0f;
            Assert.Greater(w.FillBasin(new Vector3(25f, 0.2f, 25f), level), 50.0);
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kCornersPath);
            var g = w.Grid;
            using var corners = new WaterFieldCorners(cs);
            corners.Run(w.Sim, g, 0, 0, g.N);
            var c = corners.ReadNow();
            int dry = 0, bad = 0, mixed = 0;
            for (int q = 0; q < g.N * g.N * L; q++)
            {
                float wetMin = float.MaxValue;
                for (int k = 0; k < 4; k++) if (c[q * 4 + k].depth > 0f) wetMin = Mathf.Min(wetMin, c[q * 4 + k].height);
                if (wetMin == float.MaxValue) continue;
                for (int k = 0; k < 4; k++)
                {
                    if (c[q * 4 + k].depth > 0f) continue;
                    dry++;
                    float h = c[q * 4 + k].height;
                    if (h < wetMin - WaterFieldCorners.Sink - 1e-4f || h > wetMin + 1e-4f) bad++;
                }
                mixed++;
            }
            Debug.Log($"[WaterFieldTests] dry corners: {dry} in {mixed} quads with water, {bad} outside [wetMin - Sink, wetMin]");
            Assert.Greater(dry, 20);
            Assert.AreEqual(0, bad);
        }

        // The surface's draw list: exactly the quads with a corner over the depth foot, ascending (the quads blend in order).
        [Test, Category("GPU")]
        public void Corners_DrawListHoldsEveryDrawnQuadInOrder()
        {
            var f = Field<RimmedPoolField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            Assert.Greater(w.FillBasin(new Vector3(25f, 0.2f, 25f), 1f), 50.0);
            using var corners = new WaterFieldCorners(AssetDatabase.LoadAssetAtPath<ComputeShader>(kCornersPath));
            corners.Run(w.Sim, w.Grid, 3, 5, 50);
            corners.ListCells();
            var c = corners.ReadNow();
            var want = new List<uint>();
            for (int q = 0; q < c.Length / 4; q++)
                for (int k = 0; k < 4; k++)
                    if (c[q * 4 + k].depth > WaterFieldCorners.DepthFoot) { want.Add((uint)q); break; }
            Assert.Greater(want.Count, 100);
            CollectionAssert.AreEqual(want, corners.ReadCellsNow());
        }

        // The alpha factors: the depth alpha on the quad's bilinear depth (0 at the 1 mm foot, 1 from 6 mm: a carved stream's
        // 8 - 12 cm is fully drawn) and the draw-square edge. (The wet/dry coverage fade is gone: 2026-12-19 grid fix.)
        [Test]
        public void Surface_DepthAndEdgeFade()
        {
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.DepthAlpha(0f), 1e-5f);
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.DepthAlpha(WaterFieldCorners.DepthFoot), 1e-5f);
            Assert.AreEqual(0.5f, WaterFieldSurfaceRenderer.DepthAlpha(0.0035f), 1e-5f);
            Assert.AreEqual(1f, WaterFieldSurfaceRenderer.DepthAlpha(0.006f), 1e-5f);
            Assert.AreEqual(1f, WaterFieldSurfaceRenderer.DepthAlpha(0.08f), 1e-5f);
            Assert.AreEqual(1f, WaterFieldSurfaceRenderer.EdgeFade(100f, 160f), 1e-5f);
            Assert.AreEqual(1f, WaterFieldSurfaceRenderer.EdgeFade(144f, 160f), 1e-5f);
            Assert.AreEqual(0.5f, WaterFieldSurfaceRenderer.EdgeFade(152f, 160f), 1e-5f);
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.EdgeFade(160f, 160f), 1e-5f);
        }

        // Thin water: opaque enough to see (ThinAlpha), lifted over the mesh (ThinLift), tinted and darkening its bed.
        [Test]
        public void Surface_ThinAlpha()
        {
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinAlpha(0.005f), 1e-5f);
            Assert.GreaterOrEqual(WaterFieldSurfaceRenderer.ThinAlpha(0.04f), 0.9f);
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinAlpha(0.5f), 1e-5f);   // the shore fade governs deep water
        }

        [Test]
        public void Surface_ThinTransmittance()
        {
            Assert.LessOrEqual(WaterFieldSurfaceRenderer.ThinTransmittance(0.03f).x, 0.8f);
            Assert.LessOrEqual(WaterFieldSurfaceRenderer.ThinTransmittance(0.05f).x, 0.6f);
            Assert.AreEqual(1f, WaterFieldSurfaceRenderer.ThinTransmittance(0.005f).x, 1e-4f);   // no film: untouched
            Assert.AreEqual(1f, WaterFieldSurfaceRenderer.ThinTransmittance(0.5f).x, 1e-4f);     // lakes keep their own look
        }

        // Still lake rims keep the old soft fade: the thin terms follow flow speed.
        [Test]
        public void Surface_ThinTerms_FollowFlowSpeed()
        {
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinAlpha(0.08f, 0f), 1e-5f);
            Assert.AreEqual(0.5f, WaterFieldSurfaceRenderer.ThinAlpha(0.08f, 0.075f), 1e-4f);
            Assert.AreEqual(1f, WaterFieldSurfaceRenderer.ThinAlpha(0.08f, 0.5f), 1e-5f);
            Assert.AreEqual(1f, WaterFieldSurfaceRenderer.ThinTransmittance(0.08f, 0.8f, 0.7f, 0f).x, 1e-4f);
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinLift(0.03f, 1.5f, 0.05f, 0f), 1e-5f);
            Assert.AreEqual(0.05f, WaterFieldSurfaceRenderer.ThinLift(0.03f, 0.1f, 0.05f, 0.5f), 1e-5f);
        }

        // W1 (2026-12-19): the stream look follows the SURFACE SLOPE as well as speed. Standing water moves (a jet through
        // a pool, a lake's inlet) but its surface is flat: none of the look.
        [Test]
        public void Surface_ThinFlow_StandingIsZero()
        {
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinFlow(0.5f, 0f), 1e-6f);
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinFlow(1.3f, 0.003f), 1e-6f, "a 1.3 m/s jet across a pool");
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinAlpha(0.08f, 1f, 0.15f, 0f), 1e-6f, "no film on standing water");
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinLift(0.08f, 0f, 0.05f, 1f), 1e-6f, "no lift on standing water");
            Assert.AreEqual(1f, WaterFieldSurfaceRenderer.ThinTransmittance(0.08f, 0.8f, 0.7f, 1f, 0.15f, 0f).x, 1e-5f, "no bed darkening");
        }

        [Test]
        public void Surface_ThinFlow_StreamIsFull()
        {
            Assert.AreEqual(1f, WaterFieldSurfaceRenderer.ThinFlow(0.5f, 0.03f), 1e-6f);
            Assert.AreEqual(1f, WaterFieldSurfaceRenderer.ThinFlow(0.5f, 0.015f), 1e-6f);
            Assert.That(WaterFieldSurfaceRenderer.ThinFlow(0.5f, 0.009f), Is.GreaterThan(0.3f).And.LessThan(0.7f), "fades in over the slope band");
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinFlow(0f, 0.3f), 1e-6f, "a still film on a slope (no speed)");
        }

        // W1 on the corner pass's real data: a bowl pond with a spring at one side drains through a notch into a steep
        // channel. Everywhere in the standing pool (away from the spring's mound and the notch's weir) the flowing gate is
        // ~0 - whatever the through-flow's speed - and so is every stream term; the steep channel gets the full look.
        [Test, Category("GPU")]
        public void Surface_StillPool_NoStreamLook_SlopeDoes()
        {
            var f = Field<NotchBowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            Assert.Greater(w.FillBasin(new Vector3(32f, 0.2f, 32f), 0.58f), 20.0, "the pond");
            Vector3 spring = new Vector3(26.5f, 0.45f, 32.5f);
            Assert.GreaterOrEqual(w.AddSpring(spring, 0.1f), 0);
            // settled until the pond spills through the notch (2026-12-19): FillBasin caps the level 2 cm under the 0.6
            // sill, and after 40 s the spring had only lifted the pond to 0.601 - the channel was dry, and the shore was
            // still climbing the bank 3 - 5 m from the spring at 4 cm/s with a 7 - 16 mm/m tilt (real flow, 9 - 20 corners
            // "flowing"). The offline sim port matches the Editor (40 s: 20 flowing with round 0's corners, 9 with round
            // 1's, channel 0) and at 300 s gives a still pool (0 flowing, look 0.03) and a channel at 2 - 3 cm (look 0.6).
            w.SettleNow(300f);
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kCornersPath);
            var g = w.Grid;
            using var corners = new WaterFieldCorners(cs);
            corners.Run(w.Sim, g, 0, 0, g.N);
            var c = corners.ReadNow();
            int pool = 0, poolFlowing = 0, chan = 0;
            float poolMax = 0f, poolMaxSpeed = 0f, poolOldGate = 0f, chanMax = 0f, chanLook = 0f;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    float x = g.Origin.x + i + 0.5f, z = g.Origin.z + j + 0.5f;
                    float dx = x - f.c.x, dz = z - f.c.y;
                    bool inPool = dx < 6f && dx * dx + dz * dz < 64f && (new Vector2(x, z) - new Vector2(spring.x, spring.z)).magnitude > 3f;
                    bool inChannel = dx > 13.5f && dx < 16.5f && Mathf.Abs(dz) < 1.5f;
                    if (!inPool && !inChannel) continue;
                    int q = (j * g.N + i) * L;
                    for (int k = 0; k < 4; k++)
                    {
                        var co = c[q * 4 + k];
                        if (co.depth <= WaterFieldCorners.WetDepth) continue;
                        float speed = co.Velocity.magnitude, grad = co.Gradient.magnitude;
                        float flow = WaterFieldSurfaceRenderer.ThinFlow(speed, grad);
                        float look = WaterFieldSurfaceRenderer.ThinAlpha(co.depth, speed, 0.15f, grad);
                        if (inPool)
                        {
                            pool++;
                            if (flow > 0.05f) poolFlowing++;
                            poolMax = Mathf.Max(poolMax, look);
                            poolMaxSpeed = Mathf.Max(poolMaxSpeed, speed);
                            poolOldGate = Mathf.Max(poolOldGate, Mathf.Clamp01(speed / 0.15f));
                        }
                        else { chan++; chanMax = Mathf.Max(chanMax, flow); chanLook = Mathf.Max(chanLook, look); }
                    }
                }
            Debug.Log($"[WaterFieldTests] still pool: {pool} wet corners, {poolFlowing} flowing, max thin look {poolMax:F3}, max speed {poolMaxSpeed:F3} m/s " +
                      $"(old speed gate max {poolOldGate:F2}); channel: {chan} wet corners, max flowing {chanMax:F2}, max thin look {chanLook:F2}");
            Assert.Greater(pool, 100);
            Assert.AreEqual(0, poolFlowing, "standing water is never flowing");
            Assert.Less(poolMax, 0.05f, "no stream look in the pool");
            Assert.Greater(chan, 4);
            Assert.Greater(chanMax, 0.9f, "the steep channel flows");
            Assert.Greater(chanLook, 0.3f, "and gets the thin-stream look");
        }

        // W1: a lip into a hole in a pond is a drain: FindLips leaves it out (no sheet); the others still chain.
        [Test]
        public void Falls_PondHoleLip_DrawsNoSheet()
        {
            var g = new WaterGrid(Vector3.zero, 64, 1f, 20f);
            var cells = new WaterFieldFalls.LipCell[4];
            for (int k = 0; k < 4; k++)
            {
                int col = (10 + k) * g.N + 20;   // a lip line along z at x = 20, falling +x
                cells[k] = new WaterFieldFalls.LipCell
                {
                    cell = (uint)(col * L), info = 0u, flow = 0.05f, depth = 0.1f, surface = 5f, landY = 1f, landDist = 0.5f, landDepth = 0.5f,
                };
            }
            var lips = new List<WaterFieldFalls.Lip>();
            Assert.AreEqual(0, WaterFieldFalls.FindLips(cells, 4, g, 0.005f, 1.5f, lips));
            Assert.AreEqual(1, lips.Count, "a cliff lip: one sheet");
            for (int k = 0; k < 4; k++) cells[k].info |= 1u << 17;
            Assert.AreEqual(4, WaterFieldFalls.FindLips(cells, 4, g, 0.005f, 1.5f, lips));
            Assert.AreEqual(0, lips.Count, "a hole in a pond: no sheet");
            Assert.IsTrue(cells[0].PondHole);
        }

        // The ~5 cm lift: on a slope break it grows with the gradient (cap 10 cm), vanishes in deep water, and never
        // touches a dry corner (so the shore clamp of the corners compute still holds: no floating at shores).
        [Test]
        public void Surface_ThinLift_SlopeBreakAndShores()
        {
            Assert.AreEqual(0.05f, WaterFieldSurfaceRenderer.ThinLift(0.03f, 0.1f), 1e-5f);
            Assert.AreEqual(0.05f, WaterFieldSurfaceRenderer.ThinLift(0.03f, 0.6f), 1e-5f);   // 0.036 < base
            Assert.AreEqual(0.09f, WaterFieldSurfaceRenderer.ThinLift(0.03f, 1.5f), 1e-5f);
            Assert.AreEqual(0.10f, WaterFieldSurfaceRenderer.ThinLift(0.03f, 5f), 1e-5f);     // capped
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinLift(0.5f, 1.5f), 1e-5f);
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinLift(-0.02f, 1.5f), 1e-5f);     // dry corner
            Assert.AreEqual(0f, WaterFieldSurfaceRenderer.ThinLift(0f, 1.5f), 1e-5f);
        }

        // Grid fix (2026-12-19): a sheet thinner than WetDepth (1 cm) is still water. Its corners used to read as dry (depth
        // -Sink, height under the floor), so a film of 2 - 9 mm drew as cell squares, diamonds and holes. Now a corner's
        // depth is the mean over its cells (dry ones count as 0) and any cell over 0.5 x WetDepth weighs into its height.
        [Test, Category("GPU")]
        public void Corners_SubCentimetreSheet_IsWater()
        {
            var f = Field<SlopeField>();
            var w = Host(f, 64f, new Vector3(32f, -4.8f, 32f), 6f);
            var g = w.Grid;
            var d = w.Sim.ReadDepthNow();
            const float film = 0.007f;
            for (int j = 20; j < 40; j++)
                for (int i = 20; i < 40; i++)
                    d[g.Index(i, j, 0)] = film;
            w.Sim.UploadDepth(d, 0, 0, g.N - 1, g.N - 1);
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kCornersPath);
            using var corners = new WaterFieldCorners(cs);
            corners.Run(w.Sim, g, 0, 0, g.N);
            var c = corners.ReadNow();
            int inner = 0, bad = 0, edge = 0, edgeBad = 0;
            for (int j = 20; j < 40; j++)
                for (int i = 20; i < 40; i++)
                    for (int k = 0; k < 4; k++)
                    {
                        int vi = i + (k & 1), vj = j + (k >> 1);
                        var co = c[g.Index(i, j, 0) * 4 + k];
                        if (vi > 20 && vi < 40 && vj > 20 && vj < 40)
                        {
                            inner++;
                            // all four cells 7 mm: depth 7 mm, the surface 7 mm over the plane (no lift: nothing flows)
                            float lift = co.height - co.depth - f.SurfaceY(g.Origin.x + vi, g.Origin.z + vj);
                            if (Mathf.Abs(co.depth - film) > 1e-4f || Mathf.Abs(lift) > 0.003f) bad++;
                        }
                        else
                        {
                            // the sheet's rim: wet, and shallower (the dry cells outside count as 0): the fade is in the depth
                            edge++;
                            if (!(co.depth > 0f && co.depth < film)) edgeBad++;
                        }
                    }
            Debug.Log($"[WaterFieldTests] 7 mm sheet: {inner} interior corners ({bad} wrong), {edge} rim corners ({edgeBad} wrong)");
            Assert.Greater(inner, 1000);
            Assert.AreEqual(0, bad, "a sub-centimetre sheet's corners are wet, at its depth and surface");
            Assert.AreEqual(0, edgeBad, "its rim corners are wet and shallower");
        }

        // Round 1: a corner's depth is continuous in its cells' depths. A sheet at 4.9 mm (every cell under the weight's
        // 5 mm foot) and at 5.1 mm give nearly the same corners; before, 5.1 mm switched every vertex on at its full mean.
        [Test, Category("GPU")]
        public void Corners_DepthContinuousAtWeightFoot()
        {
            var f = Field<SlopeField>();
            var w = Host(f, 64f, new Vector3(32f, -4.8f, 32f), 6f);
            var g = w.Grid;
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kCornersPath);
            using var corners = new WaterFieldCorners(cs);
            WaterFieldCorners.Corner[] Run(float film)
            {
                var d = w.Sim.ReadDepthNow();
                for (int j = 20; j < 40; j++)
                    for (int i = 20; i < 40; i++)
                        d[g.Index(i, j, 0)] = film;
                w.Sim.UploadDepth(d, 0, 0, g.N - 1, g.N - 1);
                corners.Run(w.Sim, g, 0, 0, g.N);
                return corners.ReadNow();
            }
            var lo = Run(0.0049f);
            var hi = Run(0.0051f);
            float worst = 0f;
            int n = 0;
            for (int j = 20; j < 40; j++)
                for (int i = 20; i < 40; i++)
                    for (int k = 0; k < 4; k++)
                    {
                        int e = g.Index(i, j, 0) * 4 + k;
                        worst = Mathf.Max(worst, Mathf.Abs(hi[e].depth - lo[e].depth));
                        n++;
                    }
            Debug.Log($"[WaterFieldTests] 4.9 vs 5.1 mm sheet: {n} corners, max corner depth change {worst * 1000f:F3} mm");
            Assert.Less(worst, 0.001f, "no vertex switches on at the weight's foot");
            Assert.Less(WaterFieldSurfaceRenderer.DepthAlpha(worst), 0.01f, "so no alpha pops either");
        }

        // W2 (2026-12-19 edge skips): a sheet running down a 0.15 plane. Every grid vertex has ONE height across the drawn
        // quads that share it - the dry ones too (they were clamped per quad, each to its own lowest wet corner: steps of
        // 5-20 cm between neighbouring quads) - so no step above 1 mm anywhere along the edges.
        class SlopeField : DensityField
        {
            public float S = 0.15f;
            public float SurfaceY(float x, float z) => -S * x;
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        [Test, Category("GPU")]
        public void Corners_DryVertexSharedAcrossQuads()
        {
            var f = Field<SlopeField>();
            var w = Host(f, 64f, new Vector3(32f, -4.8f, 32f), 6f);
            // four springs side by side: a sheet 4 - 6 cells wide. One spring ran a stream ONE cell wide (2 cm, its
            // neighbours 3 mm), so no vertex had four cells over 1.5 WetDepth and the lift checks below found nothing
            // (Editor 2026-12-19: 0 lifted; the offline sim port gives 0 too, and 324 with four springs).
            for (int s = 0; s < 4; s++)
                Assert.GreaterOrEqual(w.AddSpring(new Vector3(6.5f, f.SurfaceY(6.5f, 30.5f + s) + 0.2f, 30.5f + s), 0.05f), 0);
            w.SettleNow(20f);
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kCornersPath);
            var g = w.Grid;
            using var corners = new WaterFieldCorners(cs);
            corners.Run(w.Sim, g, 0, 0, g.N);
            var c = corners.ReadNow();
            int dryShared = 0, wetShared = 0, mixed = 0, dryBad = 0, wetBad = 0, lifted = 0;
            float dryStep = 0f, wetStep = 0f;
            for (int vj = 1; vj < g.N; vj++)
                for (int vi = 1; vi < g.N; vi++)
                {
                    float lo = float.MaxValue, hi = float.MinValue, wlo = float.MaxValue, whi = float.MinValue;
                    int dry = 0, wet = 0;
                    for (int j = vj - 1; j <= vj; j++)
                        for (int i = vi - 1; i <= vi; i++)
                        {
                            int q = (j * g.N + i) * L;
                            float dMax = Mathf.Max(Mathf.Max(c[q * 4].depth, c[q * 4 + 1].depth), Mathf.Max(c[q * 4 + 2].depth, c[q * 4 + 3].depth));
                            if (dMax <= WaterFieldCorners.DepthFoot) continue;   // not drawn (the shader's cull and CSShareDry's rule)
                            var co = c[q * 4 + (vi - i) + 2 * (vj - j)];
                            if (co.depth > 0f) { wet++; wlo = Mathf.Min(wlo, co.height); whi = Mathf.Max(whi, co.height); }
                            else { dry++; lo = Mathf.Min(lo, co.height); hi = Mathf.Max(hi, co.height); }
                        }
                    if (dry > 0 && wet > 0) { mixed++; continue; }
                    if (dry >= 2) { dryShared++; dryStep = Mathf.Max(dryStep, hi - lo); if (hi - lo > 0.001f) dryBad++; }
                    if (wet >= 2) { wetShared++; wetStep = Mathf.Max(wetStep, whi - wlo); if (whi - wlo > 0.001f) wetBad++; }
                }
            // the thin lift is in the corners now (before the clamp), and the C# mirror (ThinLift) matches it: at a vertex
            // with all four cells wet the mean floor is the plane's height there, so height - depth - plane = the lift
            var d = w.Sim.ReadDepthNow();
            // full weight in the corner pass (WCWeight is 1 from 1.5 x WetDepth): the height is then the plain mean surface
            bool WetCell(int i, int j) => i >= 0 && j >= 0 && i < g.N && j < g.N && d[g.Index(i, j, 0)] > 1.5f * WaterFieldCorners.WetDepth;
            int parityBad = 0;
            float parityMax = 0f;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    for (int k = 0; k < 4; k++)
                    {
                        int vi = i + (k & 1), vj = j + (k >> 1);
                        if (!(WetCell(vi - 1, vj - 1) && WetCell(vi, vj - 1) && WetCell(vi - 1, vj) && WetCell(vi, vj))) continue;
                        var co = c[g.Index(i, j, 0) * 4 + k];
                        float lift = co.height - co.depth - f.SurfaceY(g.Origin.x + vi, g.Origin.z + vj);
                        float want = WaterFieldSurfaceRenderer.ThinLift(co.depth, co.Gradient.magnitude, 0.05f, co.Velocity.magnitude);
                        parityMax = Mathf.Max(parityMax, Mathf.Abs(lift - want));
                        if (Mathf.Abs(lift - want) > 0.003f) parityBad++;
                        if (lift > 0.02f) lifted++;
                    }
            Debug.Log($"[WaterFieldTests] thin lift parity (compute vs ThinLift): max |diff| {parityMax * 1000f:F2} mm, {parityBad} over 3 mm");
            Assert.AreEqual(0, parityBad, "the corner pass's lift matches WaterFieldSurfaceRenderer.ThinLift");
            Debug.Log($"[WaterFieldTests] shared vertices on the 0.15 plane: {dryShared} dry (max step {dryStep * 100f:F2} cm, {dryBad} over 1 mm), " +
                      $"{wetShared} wet (max step {wetStep * 100f:F2} cm, {wetBad} over 1 mm), {mixed} wet in one quad and dry in another; {lifted} lifted wet corners");
            Assert.Greater(dryShared, 20, "the sheet has dry edges shared between quads");
            Assert.AreEqual(0, dryBad, "every dry vertex has one height");
            Assert.AreEqual(0, wetBad, "every wet vertex has one height");
            Assert.Greater(lifted, 10, "the thin lift is applied in the corner pass");
        }

        // W2: the edge fade's square follows the camera, not the cell grid, and ends one cell inside the drawn square.
        [Test]
        public void Surface_DrawSquare_CentredOnCamera()
        {
            // the drawn square follows the camera (its centre within a cell): the fade is centred on the camera
            var a = WaterFieldSurfaceRenderer.DrawSquare(new Vector3(100.3f, 7f, 50.7f), new Vector2(100f, 50f), 320, 1f);
            Assert.AreEqual(100.3f, a.x, 1e-4f);
            Assert.AreEqual(50.7f, a.y, 1e-4f);
            Assert.AreEqual(159f, a.z, 1e-4f);
            Assert.AreEqual(WaterFieldSurfaceRenderer.EdgeFadeWidth, a.w, 1e-4f);
            var b = WaterFieldSurfaceRenderer.DrawSquare(new Vector3(100.8f, 7f, 50.7f), new Vector2(100f, 50f), 320, 1f);
            Assert.AreEqual(0.5f, b.x - a.x, 1e-4f, "moves with the camera, not by whole cells");
            // the drawn square clamped to the window's edge (camera 140 m off its centre in x): the fade stays at the
            // drawn edge, ending inside what is drawn (no hard line at the window's border)
            var cc = WaterFieldSurfaceRenderer.DrawSquare(new Vector3(300.4f, 7f, 50.7f), new Vector2(160f, 50f), 320, 1f);
            Assert.AreEqual(161f, cc.x, 1e-4f, "clamped to a cell from the drawn centre");
            Assert.AreEqual(50.7f, cc.y, 1e-4f, "the unclamped axis still follows the camera");
            Assert.LessOrEqual(cc.x + cc.z, 160f + 160f + 1e-4f, "the fade ends inside the drawn square");
        }

        // W4 (2026-12-19): the underwater view from the field. A camera 0.5 m under the bowl pond's surface publishes the
        // underwater globals (the fog's plane at the surface); 0.5 m above clears them.
        [Test, Category("GPU")]
        public void Underwater_FieldCamera_SetsGlobals()
        {
            if (WaterSystem.Instance != null && WaterSystem.Instance.isActiveAndEnabled) Assert.Ignore("a WaterSystem would own the globals");
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            const float level = 1f;
            Assert.Greater(w.FillBasin(new Vector3(32f, 0.2f, 32f), level), 100.0);
            w.RefreshNow();   // the query readback, which the view's column queries fall back to (in play the probe answers)
            var uw = w.gameObject.AddComponent<WaterFieldUnderwater>();
            float before = Shader.GetGlobalFloat("_UnderwaterActive");
            try
            {
                var v = uw.UpdateFor(new Vector3(32.5f, level - 0.5f, 32.5f), 0.05f, 0f);
                Assert.IsTrue(v.active, "0.5 m under the surface");
                Assert.IsTrue(v.sky);
                Assert.AreEqual(level, v.level, 0.01f);
                uw.PublishNow();
                Assert.AreEqual(1f, Shader.GetGlobalFloat("_UnderwaterActive"));
                var plane = Shader.GetGlobalVector("_UnderwaterPlane");
                Assert.AreEqual(1f, plane.y, 1e-5f);
                Assert.AreEqual(level, plane.w, 0.01f, "the fog's plane is the surface");
                Assert.Greater(Shader.GetGlobalVector("_UnderwaterAbsorption").x, 0f, "the surface's absorption");

                v = uw.UpdateFor(new Vector3(32.5f, level + 0.5f, 32.5f), 0.05f, 0.1f);
                Assert.IsFalse(v.active, "0.5 m above the surface");
                uw.PublishNow();
                Assert.AreEqual(0f, Shader.GetGlobalFloat("_UnderwaterActive"));
                v = uw.UpdateFor(new Vector3(32.5f, level + 0.03f, 32.5f), 0.05f, 0.2f);
                Assert.IsTrue(v.active, "within the near plane's margin: the near plane dips into the water");
            }
            finally { Shader.SetGlobalFloat("_UnderwaterActive", before); }
        }

        // Final review Important 2: the underwater view asks the column probe, not the query gather. An idle scene (nobody
        // else queries) with the view running every frame never stamps the 129 x 129 gather, and the probe's readback,
        // a few frames behind, answers the view on its own. Ripples landing on that water do not stamp it either.
        [Test, Category("GPU")]
        public void Underwater_IdleScene_DoesNotStampGather()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            const float level = 1f;
            Assert.Greater(w.FillBasin(new Vector3(32f, 0.2f, 32f), level), 100.0);
            var uw = w.gameObject.AddComponent<WaterFieldUnderwater>();
            var cam = new Vector3(32.5f, level - 0.5f, 32.5f);
            int gathers = w.GatherRequests, probes = w.ProbeRequests;
            for (int k = 0; k < 8; k++)
            {
                uw.UpdateFor(cam, 0.05f, 0.02f * k);
                w.Tick(0.02f);
                w.WaitReadbacksForTests();   // the next Tick lands it
                WaterRipples.OnWater(cam + Vector3.up);
            }
            Assert.AreEqual(gathers, w.GatherRequests, "the underwater view never stamps the query gather");
            Assert.Greater(w.ProbeRequests, probes, "it asks the column probe");
            Assert.IsFalse(w.HasQueryData(cam), "no query gather data: only the probe has it");
            Assert.IsTrue(w.HasColumnData(cam), "the probe covers the camera's column");
            var v = uw.UpdateFor(cam, 0.05f, 0.2f);
            Assert.IsTrue(v.active, "0.5 m under the surface, answered by the probe");
            Assert.AreEqual(level, v.level, 0.02f);
            Assert.AreEqual(gathers, w.GatherRequests);
        }

        // player-ripple-lookup: the player's ripple contact (WaterRippleEmitter.FieldSurfacePoint), a creature wake
        // (CreatureWakes' live water query) and a cave drip spot (WaterFieldCaveDrips.FieldQuery) asked every frame in an
        // idle scene (nobody else queries) never stamp the 129 x 129 gather: they ask the point query, whose answers land
        // a few frames later and serve all three. The query readback stays at a few points (16 B each) per frame (the
        // player's contact asks its 3 x 3 columns).
        [Test, Category("GPU")]
        public void PointQuery_IdleScene_PlayerWakesDrips_NeverStampGather()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            const float level = 1f;
            Assert.Greater(w.FillBasin(new Vector3(32f, 0.2f, 32f), level), 100.0);
            Assert.AreSame(w, WaterField.Instance);
            var feet = new Vector3(32.5f, level - 0.2f, 32.5f);
            var wake = new Vector3(30.5f, level + 0.05f, 31.5f);
            var drip = new Vector3(33.5f, 0.3f, 34.5f);   // a drip spot's floor point (floor + 0.05 in Select)
            var water = CreatureWakes.LiveWaterForTests;
            w.Tick(0.02f);
            int gathers = w.GatherRequests, points = w.PointRequests;
            long bytes = w.QueryBytesRequested;
            const int frames = 10;
            for (int k = 0; k < frames; k++)
            {
                WaterRippleEmitter.FieldSurfacePoint(feet, 0.5f, 1.5f, out _, out _);
                water.TrySurface(wake, out _);
                WaterFieldCaveDrips.FieldQuery(drip, out _, out _);
                w.Tick(0.02f);
                w.WaitReadbacksForTests();   // the next Tick lands it
            }
            Assert.AreEqual(gathers, w.GatherRequests, "no per-frame consumer stamps the query gather");
            Assert.Greater(w.PointRequests, points, "they ask the point query");
            Assert.IsFalse(w.HasQueryData(feet), "no query gather data: only the point answers");
            long perFrame = (w.QueryBytesRequested - bytes) / frames;
            Assert.LessOrEqual(perFrame, 11 * 16, "the player's 3 x 3, the wake and the drip: 11 points a frame at most");

            Assert.IsTrue(WaterRippleEmitter.FieldSurfacePoint(feet, 0.5f, 1.5f, out Vector3 surface, out float depth), "the player's contact is in the water");
            Assert.AreEqual(level, surface.y, 0.02f);
            Assert.AreEqual(0.2f, depth, 0.02f);
            Assert.IsTrue(water.TrySurface(wake, out float wakeY), "the wake finds the water");
            Assert.AreEqual(level, wakeY, 0.02f);
            Assert.IsTrue(WaterFieldCaveDrips.FieldQuery(drip, out bool known, out float dripY), "the drip lands on water");
            Assert.IsTrue(known);
            Assert.AreEqual(level, dripY, 0.02f);
            var onWater = WaterRipples.OnWater(new Vector3(feet.x, level + 0.4f, feet.z));
            Assert.AreEqual(level, onWater.y, 0.02f, "a ripple snaps onto the point answer without asking");
            Assert.AreEqual(gathers, w.GatherRequests);
        }

        // player-ripple-lookup: a point's answer is the same as Sample's on the same water (CSPoints reads the cell-layer
        // CSGather does, and both decode through DecodeCell). Tick(0) steps nothing, so the state does not move between
        // the point batch and the RefreshNow gather it is compared with. Covers wet, dry, rock and outside the window.
        [Test, Category("GPU")]
        public void PointQuery_MatchesSample_OnSameState()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            const float level = 1f;
            Assert.Greater(w.FillBasin(new Vector3(32f, 0.2f, 32f), level), 100.0);
            w.SettleNow(1f);
            w.Tick(0f);   // nobody stamped the gather: its data is dropped
            var pts = new[]
            {
                new Vector3(32.5f, 0.5f, 32.5f), new Vector3(29.3f, 0.9f, 35.7f), new Vector3(36.1f, 1.4f, 30.2f),   // wet
                new Vector3(45.5f, 3f, 32.5f), new Vector3(20.5f, 5f, 44.5f),                                       // dry rim
                new Vector3(32.5f, -4f, 32.5f),                                                                     // rock
                new Vector3(-20f, 0.5f, 32.5f),                                                                     // outside
            };
            Assert.IsFalse(w.HasQueryData(pts[0]));
            foreach (var p in pts) w.SamplePoint(p);
            w.Tick(0f);
            w.WaitReadbacksForTests();
            w.Tick(0f);
            var got = new WaterField.WaterSample[pts.Length];
            for (int k = 0; k < pts.Length; k++)
            {
                bool known = w.TrySamplePoint(pts[k], out got[k]);
                Assert.AreEqual(k < pts.Length - 1, known, $"point {k}: data in the window only");
            }
            Assert.IsTrue(got[0].valid && got[1].valid && got[2].valid, "the wet points are wet");
            w.RefreshNow();   // the gather of the same (unstepped) water
            for (int k = 0; k < pts.Length; k++)
            {
                var s = w.Sample(pts[k]);
                Assert.AreEqual(s.valid, got[k].valid, $"point {k} valid");
                Assert.AreEqual(s.sky, got[k].sky, $"point {k} sky");
                Assert.AreEqual(s.surface, got[k].surface, $"point {k} surface");
                Assert.AreEqual(s.depth, got[k].depth, $"point {k} depth");
                Assert.AreEqual(s.velocity, got[k].velocity, $"point {k} velocity");
            }
        }

        // player-ripple-lookup: the point query's lifecycle follows the probe's (c3d2529): RefreshNow drops the answers
        // (the fresh gather answers), an applied edit, SettleNow and End drop answers, asks and the batch in flight.
        [Test, Category("GPU")]
        public void PointQuery_Lifecycle_DropsOnRefreshEditSettleEnd()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            Assert.Greater(w.FillBasin(new Vector3(32f, 0.2f, 32f), 1f), 100.0);
            var p = new Vector3(32.5f, 0.5f, 32.5f);
            var q = w.PointsForTests;
            void Land() { w.Tick(0f); w.SamplePoint(p); w.Tick(0f); w.WaitReadbacksForTests(); w.Tick(0f); }

            Land();
            Assert.Greater(q.Answers, 0, "an answer landed");
            Assert.IsTrue(w.HasPointData(p));
            w.RefreshNow();
            Assert.AreEqual(0, q.Answers, "RefreshNow: the fresh gather answers, not older points");
            Assert.AreEqual(0, q.InFlight);

            Land();
            Assert.IsTrue(w.HasPointData(p));
            w.OnTerrainEdited(new Bounds(new Vector3(32f, 0f, 32f), new Vector3(8f, 8f, 8f)));
            w.SamplePoint(p);
            w.BuildAllNow();
            Assert.AreEqual(0, q.Answers + q.Queued + q.InFlight, "an applied edit drops answers and asks (old layers)");
            Assert.IsFalse(w.HasPointData(p));

            Land();
            Assert.Greater(q.Answers, 0);
            w.SamplePoint(new Vector3(30.5f, 0.5f, 30.5f));
            w.SettleNow(0.1f);
            Assert.AreEqual(0, q.Answers + q.Queued + q.InFlight, "SettleNow drops them");

            w.Tick(0f); w.SamplePoint(p); w.Tick(0f);
            Assert.Greater(q.InFlight, 0, "a batch in flight");
            w.End();
            Assert.AreEqual(0, q.Answers + q.Queued + q.InFlight, "End drops everything");
            Assert.IsFalse(w.HasPointData(p));
        }

        // ---- the point query on the CPU (no GPU): WaterPointQueries + WaterField.PointAnswer / PrefetchAround, with the
        // readback simulated: a batch taken at Tick f lands at Tick f + latency (as WaterField: land, then take).
        sealed class SimReadback
        {
            readonly WaterPointQueries _q; readonly Vector4[] _state; readonly int _latency;
            readonly int[] _due = new int[WaterPointQueries.Slots], _n = new int[WaterPointQueries.Slots];
            readonly uint[][] _ids = new uint[WaterPointQueries.Slots][];
            readonly Vector4[] _vals = new Vector4[WaterPointQueries.MaxBatch];
            public int MaxInFlightPoints;
            public SimReadback(WaterPointQueries q, Vector4[] state, int latency)
            {
                _q = q; _state = state; _latency = latency;
                for (int s = 0; s < _due.Length; s++) { _due[s] = -1; _ids[s] = new uint[WaterPointQueries.MaxBatch]; }
            }
            public void Tick(int frame, float now)
            {
                for (int s = 0; s < _due.Length; s++)
                    if (_due[s] >= 0 && frame >= _due[s])
                    {
                        for (int k = 0; k < _n[s]; k++) _vals[k] = _state[_ids[s][k]];   // CSPoints
                        _q.Land(s, _vals, _n[s], now); _due[s] = -1;
                    }
                for (int s = 0; s < _due.Length; s++)
                    if (_due[s] < 0 && (_n[s] = _q.TakeBatch(s, _ids[s])) > 0) _due[s] = frame + _latency;
                MaxInFlightPoints = Mathf.Max(MaxInFlightPoints, _q.InFlight);
            }
        }

        // One open-sky layer per column: floor `floor`, water to `surface` (state: depth per cell-layer, CSGather layout).
        static WaterGrid FlatWater(int n, float floor, float surface, out Vector4[] state)
        {
            var g = new WaterGrid(new Vector3(0f, -4f, 0f), n, 1f, 40f);
            state = new Vector4[n * n * L];
            for (int c = 0; c < n * n; c++)
            {
                int a = c * L;
                g.Floor[a] = floor; g.Ceil[a] = 40f; g.Flags[a] = WaterColumns.FlagValid | WaterColumns.FlagSky;
                state[a] = new Vector4(surface - floor, 0.1f, 0f, 0f);
            }
            return g;
        }

        // player-ripple-lookup, no GPU: the gather and the point query decode the same water to the same answer. The
        // water is a per-cell-layer state array; the gather of an offset, partial rect is built from it the way CSGather
        // indexes it (id -> i = x0 + (id / L) % w, j = y0 + (id / L) / w, l = id % L), the point answers the way CSPoints
        // does (state[cell-layer]) through the real PointAnswer and a simulated readback. Wet, dry, pressure head above
        // the ceiling, two layers, open sky and rock.
        [Test]
        public void PointQuery_DecodeMatchesGather_Cpu()
        {
            const int n = 8;
            var g = new WaterGrid(new Vector3(-4f, -2f, 10f), n, 1f, 30f);
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    bool cave = (i + j) % 3 == 0;
                    int a = g.Index(i, j, 0), b = g.Index(i, j, 1);
                    g.Floor[a] = -1f + 0.1f * i; g.Ceil[a] = cave ? 3f : 30f;
                    g.Flags[a] = WaterColumns.FlagValid | (cave ? 0u : WaterColumns.FlagSky);
                    if (cave) { g.Floor[b] = 7f + 0.2f * j; g.Ceil[b] = 30f; g.Flags[b] = WaterColumns.FlagValid | WaterColumns.FlagSky; }
                }
            var state = new Vector4[n * n * L];
            for (int k = 0; k < state.Length; k++)
            {
                int c = k / L;
                float d = c % 5 == 0 ? 0f : c % 7 == 0 ? 9f : 0.05f * (c % 11);   // dry, above the ceiling, shallow..deep
                state[k] = new Vector4(d, 0.01f * (k % 13) - 0.06f, 0.02f * (k % 5), 0f);
            }
            var rect = new RectInt(2, 1, 5, 6);
            var gather = new Vector4[rect.width * rect.height * L];
            for (int id = 0; id < gather.Length; id++)
            {
                int l = id % L, c = id / L, i = rect.x + c % rect.width, j = rect.y + c / rect.width;
                gather[id] = state[(j * n + i) * L + l];   // CSGather
            }
            var q = new WaterPointQueries();
            var sim = new SimReadback(q, state, 2);
            var pts = new System.Collections.Generic.List<Vector3>();
            for (int j = rect.y; j < rect.yMax; j++)
                for (int i = rect.x; i < rect.xMax; i++)
                    foreach (float y in new[] { -3.5f, 0.5f, 2f, 9f })
                        pts.Add(new Vector3(g.Origin.x + i + 0.37f, y, g.Origin.z + j + 0.61f));
            foreach (var p in pts) WaterField.PointAnswer(g, q, p, WaterField.PointAsk.Refresh, 0f, out _);
            for (int f = 0; f < 4; f++) sim.Tick(f, 0f);
            int wet = 0, rock = 0;
            foreach (var p in pts)
            {
                var want = WaterField.Decode(g, gather, rect, p);
                Assert.IsTrue(WaterField.PointAnswer(g, q, p, WaterField.PointAsk.None, 0f, out var got), $"{p} answered");
                Assert.AreEqual(want.valid, got.valid, $"{p} valid");
                Assert.AreEqual(want.sky, got.sky, $"{p} sky");
                Assert.AreEqual(want.surface, got.surface, $"{p} surface");
                Assert.AreEqual(want.depth, got.depth, $"{p} depth");
                Assert.AreEqual(want.velocity, got.velocity, $"{p} velocity");
                if (got.valid) wet++;
                if (g.CellLayerAt(p) < 0) rock++;
            }
            Assert.Greater(wet, 40); Assert.Greater(rock, 0);
        }

        // Fix round 1, Important 1: a player walking at SimplePlayerController.walkSpeed (6 m/s) across 1 m columns, at
        // 30 and 60 fps, straight and diagonal, with a 3-frame readback and the emitter running before the field's Tick
        // (the worst order), never has a frame without a surface once the first answer landed: the 3 x 3 prefetch has
        // the next column answered before the contact gets there, and the 0.25 s hold covers what it misses.
        [Test]
        public void PointQuery_Walk6ms_NoGapAfterFirstAnswer()
        {
            foreach (int fps in new[] { 30, 60 })
                foreach (bool diagonal in new[] { false, true })
                {
                    var g = FlatWater(48, 0f, 0.5f, out var state);
                    var q = new WaterPointQueries();
                    var sim = new SimReadback(q, state, 3);
                    var hold = new WaterRippleEmitter.FieldHold();
                    var start = new Vector3(2.3f, 0.3f, diagonal ? 2.6f : 20.5f);
                    var vel = diagonal ? new Vector3(6f / Mathf.Sqrt(2f), 0f, 6f / Mathf.Sqrt(2f)) : new Vector3(6f, 0f, 0f);
                    float dt = 1f / fps;
                    int frames = Mathf.FloorToInt(6.5f / dt), gaps = 0, noData = 0, first = -1;
                    for (int f = 0; f < frames; f++)
                    {
                        float now = f * dt;
                        var p = start + vel * now;
                        WaterField.PrefetchAround(g, q, p);
                        bool known = WaterField.PointAnswer(g, q, p, WaterField.PointAsk.EveryFrame, now, out var s);
                        bool ok = WaterRippleEmitter.HeldSurface(ref hold, known, s, p, now, out float sy);
                        if (ok) { if (first < 0) first = f; Assert.AreEqual(0.5f, sy, 1e-5f); }
                        else if (first >= 0) gaps++;
                        if (first >= 0 && !known) noData++;
                        sim.Tick(f, now);
                    }
                    string what = $"{fps} fps {(diagonal ? "diagonal" : "straight")}";
                    Assert.GreaterOrEqual(first, 0, what + ": answered");
                    Assert.LessOrEqual(first, 5, what + ": first answer within a few frames");
                    Assert.AreEqual(0, gaps, what + ": no frame without a surface after the first answer");
                    if (fps == 60) Assert.AreEqual(0, noData, what + ": the prefetch alone keeps up at 60 fps");
                }
        }

        // Fix round 1, Important 2: under creature load (8 creatures x 4 contacts asked at 10 Hz, all moving to new
        // cell-layers, all re-asked as wet) plus the cave drips' rescan (170 one-off asks a second) plus the player
        // (contact + 3 x 3 prefetch every frame) at 30 fps with a 2-frame readback, every point the player asks is
        // answered within 3 frames of its first ask (the readback's 2 + the emitter-before-Tick frame: it never waits
        // in the queue), nothing is dropped, and the one-off asks drain (the queue stays bounded).
        [Test]
        public void PointQuery_CreatureLoad_PlayerLatencyBounded()
        {
            var g = FlatWater(64, 0f, 0.5f, out var state);
            var q = new WaterPointQueries();
            var sim = new SimReadback(q, state, 2);
            const int fps = 30;
            float dt = 1f / fps;
            var asked = new System.Collections.Generic.Dictionary<int, int>();
            var done = new System.Collections.Generic.List<int>();
            int maxLatency = 0, maxQueued = 0, measured = 0;
            void Track(Vector3 c, int f)
            {
                int i = Mathf.FloorToInt(c.x - g.Origin.x), j = Mathf.FloorToInt(c.z - g.Origin.z);
                if (i < 0 || j < 0 || i >= g.N || j >= g.N) return;
                int l = g.CellLayerAt(c);
                if (l < 0) return;
                int idx = g.Index(i, j, l);
                if (!asked.ContainsKey(idx) && !q.HasAnswer(idx, f * dt)) asked[idx] = f;
            }
            for (int f = 0; f < 10 * fps; f++)
            {
                float now = f * dt;
                // the answers that landed for the player's points
                done.Clear();
                foreach (var kv in asked) if (q.HasAnswer(kv.Key, now)) { maxLatency = Mathf.Max(maxLatency, f - kv.Value); measured++; done.Add(kv.Key); }
                foreach (int k in done) asked.Remove(k);
                // the player: contact and 3 x 3 prefetch, every frame
                var p = new Vector3(2.3f + 6f * now, 0.3f, 32.5f);
                for (int dj = -1; dj <= 1; dj++) for (int di = -1; di <= 1; di++) Track(p + new Vector3(di, 0f, dj), f);
                WaterField.PrefetchAround(g, q, p);
                WaterField.PointAnswer(g, q, p, WaterField.PointAsk.EveryFrame, now, out _);
                // creature wakes at 10 Hz: 8 creatures x 4 contacts, moving 3 m/s, re-asked (wet)
                if (f % 3 == 0)
                    for (int c = 0; c < 8; c++)
                    {
                        float a = c * 0.785f;
                        var centre = new Vector3(32f + 20f * Mathf.Cos(a + 0.15f * now), 0.4f, 32f + 20f * Mathf.Sin(a + 0.15f * now));
                        for (int k = 0; k < 4; k++)
                            WaterField.PointAnswer(g, q, centre + new Vector3(0.6f * (k & 1), 0f, 0.6f * (k >> 1)), WaterField.PointAsk.Refresh, now, out _);
                    }
                // cave drips: a rescan a second, 170 spots (one-off)
                if (f % fps == 0)
                    for (int k = 0; k < 170; k++)
                    {
                        uint h = TerrainNoise.Hash((uint)k, (uint)(f / fps), 0x5EEDu);
                        WaterField.PointAnswer(g, q, new Vector3(2f + (h & 63) * 0.95f, 0.05f, 2f + ((h >> 8) & 63) * 0.95f), WaterField.PointAsk.Refresh, now, out _);
                    }
                maxQueued = Mathf.Max(maxQueued, q.Queued);
                sim.Tick(f, now);
            }
            Assert.Greater(measured, 100, "the player's points were measured");
            Assert.LessOrEqual(maxLatency, 3, "the player's asks never wait behind the load");
            Assert.AreEqual(0, q.Dropped, "no ask dropped");
            Assert.LessOrEqual(maxQueued, WaterPointQueries.MaxBatch, "the queue drains every batch");
        }

        // player-ripple-lookup, no GPU: the point query's bookkeeping. Asks dedupe (queued or in flight); every-frame asks
        // are taken before one-off asks (a queued one-off asked every frame is moved up); a batch takes at most MaxBatch;
        // each slot holds one batch until it lands or is dropped; answers land in batch order and expire after
        // KeepSeconds; the queue is capped (Dropped counts); Clear forgets everything.
        [Test]
        public void PointQueries_Bookkeeping()
        {
            var q = new WaterPointQueries();
            var ids = new uint[WaterPointQueries.MaxBatch];
            var vals = new Vector4[WaterPointQueries.MaxBatch];
            Assert.AreEqual(0, q.TakeBatch(0, ids), "nothing asked");
            for (int k = 0; k < 300; k++) { q.Ask(1000 + k); q.Ask(1000 + k); }
            q.Ask(-1);
            Assert.AreEqual(300, q.Queued, "asks dedupe; a negative cell-layer is never asked");
            q.Ask(7, true); q.Ask(1299, true);
            Assert.AreEqual(301, q.Queued, "an every-frame ask of a queued one-off moves it up");
            int n = q.TakeBatch(0, ids);
            Assert.AreEqual(WaterPointQueries.MaxBatch, n);
            Assert.AreEqual(7u, ids[0]); Assert.AreEqual(1299u, ids[1], "every-frame asks first");
            Assert.AreEqual(1000u, ids[2], "then one-off asks in asking order");
            Assert.AreEqual(0, q.TakeBatch(0, ids), "slot 0 holds its batch until it lands");
            Assert.IsFalse(q.SlotFree(0));
            q.Ask(7, true);
            Assert.AreEqual(301 - n, q.Queued, "a point in flight is not asked again");
            var ids1 = new uint[WaterPointQueries.MaxBatch];
            int n1 = q.TakeBatch(1, ids1);
            Assert.AreEqual(301 - n, n1, "slot 1 takes the rest");
            Assert.AreEqual(n + n1, q.InFlight);
            for (int k = 0; k < n; k++) vals[k] = new Vector4(k, 0f, 0f, 0f);
            q.Land(0, vals, n, 10f);
            Assert.IsTrue(q.SlotFree(0)); Assert.IsFalse(q.SlotFree(1));
            Assert.IsTrue(q.TryGet(1000, 10f + WaterPointQueries.KeepSeconds, out Vector4 v));
            Assert.AreEqual(2f, v.x, "answers land in batch order");
            Assert.IsFalse(q.TryGet(1000, 10.01f + WaterPointQueries.KeepSeconds, out _), "expired");
            Assert.IsFalse(q.TryGet((int)ids1[0], 10f, out _), "slot 1 not landed yet");
            q.DropFlight(1);
            Assert.AreEqual(0, q.InFlight);
            q.Ask((int)ids1[0]);
            Assert.AreEqual(1, q.Queued, "a dropped batch's point may be asked again");

            q.Clear();
            Assert.AreEqual(0, q.Queued + q.InFlight + q.Answers);
            for (int k = 0; k < WaterPointQueries.MaxQueued + 10; k++) q.Ask(k);
            Assert.AreEqual(WaterPointQueries.MaxQueued, q.Queued, "the queue is capped");
            Assert.AreEqual(10, q.Dropped);
        }

        // Fix round 1: the hold bridges a column with no answer for HoldSeconds within HoldRadius, and a dry answer ends it.
        [Test]
        public void FieldHold_BridgesNoData_EndsOnDry()
        {
            var h = new WaterRippleEmitter.FieldHold();
            var wet = new WaterField.WaterSample { valid = true, surface = 2f };
            var p = new Vector3(1f, 1.8f, 1f);
            Assert.IsFalse(WaterRippleEmitter.HeldSurface(ref h, false, default, p, 0f, out _), "nothing to hold yet");
            Assert.IsTrue(WaterRippleEmitter.HeldSurface(ref h, true, wet, p, 1f, out float y)); Assert.AreEqual(2f, y);
            Assert.IsTrue(WaterRippleEmitter.HeldSurface(ref h, false, default, p + new Vector3(1f, 0f, 1f), 1.2f, out y), "held");
            Assert.AreEqual(2f, y);
            Assert.IsFalse(WaterRippleEmitter.HeldSurface(ref h, false, default, p, 1f + WaterRippleEmitter.HoldSeconds + 0.01f, out _), "too old");
            Assert.IsFalse(WaterRippleEmitter.HeldSurface(ref h, false, default, p + new Vector3(2f, 0f, 0f), 1.1f, out _), "too far");
            Assert.IsFalse(WaterRippleEmitter.HeldSurface(ref h, true, default, p, 1.1f, out _), "a dry answer");
            Assert.IsFalse(WaterRippleEmitter.HeldSurface(ref h, false, default, p, 1.15f, out _), "ends the hold");
        }

        // W4: the gather's restart gap (no query data for 1-2 frames) keeps the last answer for holdSeconds, then clears.
        [Test]
        public void Underwater_Decide_HoldsThroughDataGap()
        {
            float last = float.NegativeInfinity;
            var wet = new WaterField.WaterSample { valid = true, sky = true, surface = 2f, depth = 1.5f };
            var v = WaterFieldUnderwater.Decide(default, true, wet, 1.5f, 0.05f, 10f, ref last, 0.5f);
            Assert.IsTrue(v.active);
            Assert.AreEqual(2f, v.level);
            var none = new WaterField.WaterSample();
            var held = WaterFieldUnderwater.Decide(v, false, none, 1.5f, 0.05f, 10.05f, ref last, 0.5f);
            Assert.IsTrue(held.active, "no data for a frame: the fog stays");
            Assert.AreEqual(2f, held.level);
            Assert.IsFalse(WaterFieldUnderwater.Decide(held, false, none, 1.5f, 0.05f, 10.6f, ref last, 0.5f).active, "no data for longer: off");
            Assert.IsFalse(WaterFieldUnderwater.Decide(v, true, none, 1.5f, 0.05f, 10.1f, ref last, 0.5f).active, "data, dry: off at once");
            Assert.IsFalse(WaterFieldUnderwater.Decide(default, false, none, 1.5f, 0.05f, 0f, ref last, 0.5f).active, "start without data: off");
        }

        // ------------------------------------------------------------------ Phase 2 Task D: fall sheets

        // A plateau at y = 10 (x < 32) with a channel 6 m wide (z 29..35) cut 1 m deep, open at the cliff edge x = 32;
        // below it ground at y = 0 with a plunge pit 2 m deep right under the edge (x 32..44, z 26..38).
        class CliffField : DensityField
        {
            public static bool Channel(float x, float z) => x >= 2f && x < 32f && z >= 29f && z < 35f;
            public static bool Pit(float x, float z) => x >= 32f && x < 44f && z >= 26f && z < 38f;
            public float SurfaceY(float x, float z) => x < 32f ? (Channel(x, z) ? 9f : 10f) : (Pit(x, z) ? -2f : 0f);
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // A stream runs off the cliff into the pool: one lip, as wide as the stream (6 m, within a cell), its landing on
        // the pool's surface (within 0.5 m), and the sheet's visuals build without errors.
        [Test, Category("GPU")]
        public void Falls_FindLipsAndLandings()
        {
            var f = Field<CliffField>();
            var w = Host(f, 64f, new Vector3(32f, 4f, 32f), 6f);
            Assert.Greater(w.FillBasin(new Vector3(38f, -1.5f, 32f), -0.3f), 50.0, "plunge pool");
            Assert.GreaterOrEqual(w.AddSpring(new Vector3(4.5f, 9.2f, 32f), 0.5f), 0, "spring in the channel");
            w.SettleNow(90f);

            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(WaterFieldFalls.LipsPath);
            Assert.IsNotNull(cs, WaterFieldFalls.LipsPath);
            var falls = w.gameObject.AddComponent<WaterFieldFalls>();
            falls.lipsShader = cs;
            falls.ScanNow();
            foreach (var l in falls.Lips)
                Debug.Log($"[WaterFieldTests] lip dir {l.dir}: {l.cells} cells, width {l.width:F1} m, flow {l.flow:F3} m3/s, " +
                          $"speed {l.speed:F2} m/s, lip {l.lip}, landing {l.landing}, drop {l.drop:F2} m, cave {l.cave}");
            Assert.AreEqual(1, falls.Lips.Count, "one lip");
            var lip = falls.Lips[0];
            Assert.AreEqual(0, lip.dir, "falls toward +x");
            Assert.AreEqual(6f, lip.width, 1.01f, "width = the stream's width within a cell");
            Assert.Greater(lip.flow, 0.1f, "carries the spring's water");
            Assert.That(lip.landing.x, Is.InRange(32f, 44f), "lands in the pool");

            var g = w.Grid; var d = w.Sim.ReadDepthNow();
            int idx = g.CellLayerAt(new Vector3(lip.landing.x, -1.5f, lip.landing.z));
            Assert.GreaterOrEqual(idx, 0);
            int col = g.Index(Mathf.FloorToInt((lip.landing.x - g.Origin.x) / g.Cell), Mathf.FloorToInt((lip.landing.z - g.Origin.z) / g.Cell), idx);
            float pool = w.Sim.SurfaceOf(col, d[col]);
            Debug.Log($"[WaterFieldTests] pool surface under the landing {pool:F2} m, landing y {lip.landing.y:F2} m");
            Assert.AreEqual(pool, lip.landing.y, 0.5f, "landing on the pool surface");

            // the sheet builds (visuals), and a second scan of the same state keeps it (no rebuild under 20 % change)
            falls.ApplyNow();
            Assert.AreEqual(1, falls.SheetCount);
            int built = falls.Rebuilt;
            falls.ScanNow(); falls.ApplyNow();
            Assert.AreEqual(1, falls.SheetCount);
            Assert.AreEqual(built, falls.Rebuilt, "unchanged lip is not rebuilt");
        }

        // ------------------------------------------------------------------ W5: ripples on the field

        // The bowl with a channel cut down its west side: a stream from a spring at the channel's top runs into the pond.
        class InletBowlField : DensityField
        {
            public Vector2 c = new Vector2(32f, 32f);
            public float SurfaceY(float x, float z)
            {
                float dx = x - c.x, dz = z - c.y;
                float y = Mathf.Min(0.01f * (dx * dx + dz * dz), 4f);
                if (dx < -6f && Mathf.Abs(dz) < 1.5f) y = Mathf.Min(y, 0.6f + 0.08f * (-dx - 6f));
                return y;
            }
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // Neighbouring receivers are one mouth (summed inflow, centred on the mouth line, half a cell toward the donors);
        // a lone receiver elsewhere is its own.
        [Test]
        public void Ripples_FindMouths_ChainsReceivers()
        {
            var g = new WaterGrid(Vector3.zero, 64, 1f, 10f);
            int L = WaterColumns.Layers;
            uint Cell(int i, int j) => (uint)((j * 64 + i) * L);
            var cells = new[]
            {
                new WaterFieldRipples.InflowCell { cell = Cell(10, 5), dir = 1, q = 0.01f, surface = 1f },
                new WaterFieldRipples.InflowCell { cell = Cell(10, 6), dir = 1, q = 0.01f, surface = 1f },
                new WaterFieldRipples.InflowCell { cell = Cell(10, 7), dir = 1, q = 0.01f, surface = 1.02f },
                new WaterFieldRipples.InflowCell { cell = Cell(30, 30), dir = 2, q = 0.001f, surface = 0.5f },
            };
            var mouths = new List<WaterFieldRipples.Mouth>();
            WaterFieldRipples.FindMouths(cells, cells.Length, g, mouths);
            Assert.AreEqual(2, mouths.Count);
            var a = mouths[0].cells == 3 ? mouths[0] : mouths[1];
            var b = mouths[0].cells == 3 ? mouths[1] : mouths[0];
            Assert.AreEqual(0.03f, a.flow, 1e-5f);
            Assert.AreEqual(10f, a.position.x, 1e-4f, "the mouth line: half a cell toward the -x donors");
            Assert.AreEqual(6.5f, a.position.z, 1e-4f);
            Assert.AreEqual(1.5f, a.halfWidth, 1e-4f);
            Assert.AreEqual(0.001f, b.flow, 1e-6f);
            Assert.AreEqual(31f, b.position.z, 1e-4f, "half a cell toward the +z donor");
        }

        // "Lots of ripples" for a real stream, few for a trickle: the gain grows with the discharge, and a trickle's
        // pulses are brief rings where a stream's are a near-continuous train that also reaches further.
        [Test]
        public void Ripples_SteadyGain_TrickleVsStream()
        {
            float trickle = WaterFieldRipples.SteadyGain(0.001f, 0.05f), stream = WaterFieldRipples.SteadyGain(0.05f, 0.05f);
            Assert.AreEqual(Mathf.Sqrt(0.02f), trickle, 1e-5f);
            Assert.AreEqual(1f, stream, 1e-5f);
            Assert.AreEqual(0f, WaterFieldRipples.SteadyGain(0f, 0.05f));
            float OnShare(float g)
            {
                int on = 0;
                float peak = 0f;
                var e = new float[200];
                for (int k = 0; k < 200; k++) { e[k] = WaterFieldRipples.SteadyEnvelope(1f, k / 200f, g, 0.3f, 1f, 0.75f, 3.5f, 0.12f, 0.012f) / g; peak = Mathf.Max(peak, e[k]); }
                for (int k = 0; k < 200; k++) if (e[k] > 0.5f * peak) on++;
                return on / 200f;
            }
            Assert.Less(OnShare(trickle), 0.35f, "a trickle: a ring now and then");
            Assert.Greater(OnShare(stream), 0.6f, "a stream: a dense train");
            Assert.AreEqual(0f, WaterFieldRipples.SteadyEnvelope(3.0f, 0.5f, trickle, 0f, 1f, 0.75f, 3.5f, 0.12f, 0.012f), "a trickle's rings die out sooner");
            Assert.Greater(WaterFieldRipples.PulseRate(stream), 2f * WaterFieldRipples.PulseRate(trickle) - 0.5f);
            // no field: a ripple stays where it was asked for
            if (WaterField.Instance == null) Assert.AreEqual(new Vector3(1f, 2f, 3f), WaterRipples.OnWater(new Vector3(1f, 2f, 3f)));
        }

        // A still pond has no inflow mouth: nothing pours into it.
        [Test, Category("GPU")]
        public void Ripples_StillPond_NoInflow()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            Assert.Greater(w.FillBasin(new Vector3(32f, 0.2f, 32f), 0.58f), 20.0, "the pond");
            w.SettleNow(5f);
            var rip = w.gameObject.AddComponent<WaterFieldRipples>();
            rip.ScanNow();
            Assert.AreEqual(0, rip.InflowCellCount, "no receiver cells");
            Assert.AreEqual(0, rip.Mouths.Count);
        }

        // A stream entering the pond: one mouth at the inlet (where the channel's water meets the pond's level), carrying
        // most of the spring's flow, published as a steady source; no mouths elsewhere on the pond.
        [Test, Category("GPU")]
        public void Ripples_StreamIntoPond_MouthAtInlet()
        {
            var f = Field<InletBowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            const float level = 0.58f, rate = 0.03f;
            Assert.Greater(w.FillBasin(new Vector3(32f, 0.2f, 32f), level), 20.0, "the pond");
            Assert.GreaterOrEqual(w.AddSpring(new Vector3(10.5f, 1.95f, 32.5f), rate), 0);
            w.SettleNow(60f);
            var rip = w.gameObject.AddComponent<WaterFieldRipples>();
            rip.ScanNow();
            var inlet = new Vector2(f.c.x - Mathf.Sqrt(level / 0.01f), f.c.y + 0.5f);   // the pond's shore on the channel
            WaterFieldRipples.Mouth best = default;
            float bestD = float.MaxValue, far = 0f;
            foreach (var m in rip.Mouths)
            {
                float d = (new Vector2(m.position.x, m.position.z) - inlet).magnitude;
                Debug.Log($"[WaterFieldTests] mouth at {m.position} ({d:F1} m from the inlet), {m.flow * 1000f:F1} l/s, {m.cells} cells");
                if (d < bestD) { bestD = d; best = m; }
                if (d > 4f) far += m.flow;
            }
            Assert.Greater(rip.Mouths.Count, 0, "a mouth");
            Assert.Less(bestD, 3f, "at the inlet");
            Assert.Greater(best.flow, 0.25f * rate, "carrying the stream");
            Assert.Less(far, 0.1f * best.flow, "no mouths elsewhere on the pond");
            rip.StepForTest(2f);
            var origin = new Vector3(inlet.x, level, inlet.y);
            rip.Publish(origin);
            Assert.GreaterOrEqual(rip.PublishedCount, 1, "published as a steady source");
            float g = 0f;
            for (int k = 0; k < rip.PublishedCount; k++) g = Mathf.Max(g, rip.PublishedSource(k, origin).w);
            Assert.Greater(g, 0.3f, "a stream's gain");
        }

        // The player's wake and every WaterRipples.Emit land on field water: a contact 0.2 m over the pond finds the
        // surface under it, and a ripple asked for 1 m off the surface is moved onto it.
        [Test, Category("GPU")]
        public void Ripples_FieldContact_FindsSurface()
        {
            var f = Field<BowlField>();
            var w = Host(f, 64f, new Vector3(32f, 0f, 32f), 6f);
            Assert.Greater(w.FillBasin(new Vector3(32f, 0.2f, 32f), 0.58f), 20.0, "the pond");
            w.RefreshNow();
            Assert.AreSame(w, WaterField.Instance);
            var p = new Vector3(32.5f, 0.78f, 32.5f);
            Assert.IsTrue(WaterRippleEmitter.FieldSurfacePoint(p, 0.5f, 1.5f, out var surface, out float depth), "a contact over the pond");
            Assert.AreEqual(0.58f, surface.y, 0.03f);
            Assert.AreEqual(-0.2f, depth, 0.03f, "0.2 m above the surface");
            Assert.IsFalse(WaterRippleEmitter.FieldSurfacePoint(p + Vector3.up, 0.5f, 1.5f, out _, out _), "1.2 m up: no contact");
            Assert.AreEqual(0.58f, WaterRipples.OnWater(new Vector3(32.5f, 1.4f, 32.5f)).y, 0.03f, "moved onto the surface");
            Assert.AreEqual(4f, WaterRipples.OnWater(new Vector3(20f, 4f, 20f)).y, 1e-5f, "dry ground: unchanged");
        }
    }
}
