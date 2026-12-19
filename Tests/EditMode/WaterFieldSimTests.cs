using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TerrainGen.Tests
{
    // Task 3 of the water field: the simulation step (WaterFieldSim + WaterFieldSim.compute) on small synthetic grids.
    public class WaterFieldSimTests
    {
        const string kSimPath = "Assets/TerrainGen/Shaders/Water/Field/WaterFieldSim.compute";
        const int L = WaterColumns.Layers;

        readonly List<Object> _made = new List<Object>();
        readonly List<IDisposable> _sims = new List<IDisposable>();

        [TearDown]
        public void Cleanup()
        {
            foreach (var s in _sims) s.Dispose();
            _sims.Clear();
            foreach (var o in _made) if (o != null) Object.DestroyImmediate(o);
            _made.Clear();
        }

        T Field<T>() where T : DensityField { var f = ScriptableObject.CreateInstance<T>(); _made.Add(f); return f; }

        static WaterGrid Grid(DensityField f, int n, float scanBottom, float scanTop)
        {
            var g = new WaterGrid(new Vector3(0f, scanBottom, 0f), n, 1f, scanTop);
            g.BuildCpu(f, 0, 0, n - 1, n - 1);
            return g;
        }

        WaterFieldSim Sim(WaterGrid g)
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kSimPath);
            Assert.IsNotNull(cs, kSimPath);
            var s = new WaterFieldSim(cs, g);
            _sims.Add(s);
            return s;
        }

        // Turns edge columns into walls (no drain) where `wall(i, j)` says so.
        static void Walls(WaterGrid g, Func<int, int, bool> wall)
        {
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    if (wall(i, j))
                        for (int l = 0; l < L; l++) g.Flags[g.Index(i, j, l)] &= ~WaterColumns.FlagDrain;
        }

        static float Level(WaterFieldSim s, float[] d, int i, int j) { int idx = s.Grid.Index(i, j, 0); return s.SurfaceOf(idx, d[idx]); }

        // ------------------------------------------------------------------ fields local to these tests

        // Bowl (0.03 r^2) up to a crest at r = 12, sloping away outside; a notch on the +x side cut flat at y = 3 for
        // r in [10, 13] (4 cells wide), then sloping away.
        class BowlNotchField : DensityField
        {
            public Vector2 c = new Vector2(32f, 32f);
            public float SurfaceY(float x, float z)
            {
                float dx = x - c.x, dz = z - c.y, r = Mathf.Sqrt(dx * dx + dz * dz);
                float y = r < 12f ? 0.03f * r * r : 4.32f - 0.3f * (r - 12f);
                if (dx > 0f && Mathf.Abs(dz) < 2f) y = Mathf.Min(y, r < 13f ? 3f : 3f - 0.3f * (r - 13f));
                return y;
            }
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // Ground at 0; two open pits (floor -8) joined by a tunnel (floor -8, roof -6.5) under 6.5 m of rock.
        class UTubeField : DensityField
        {
            public static bool PitA(float x, float z) => x >= 16f && x < 24f && z >= 28f && z < 36f;
            public static bool PitB(float x, float z) => x >= 40f && x < 48f && z >= 28f && z < 36f;
            static bool Tunnel(float x, float z) => x >= 24f && x < 40f && z >= 31f && z < 33f;
            public override float Sample(Vector3 p, float filterWidth)
            {
                if (PitA(p.x, p.z) || PitB(p.x, p.z)) return -(p.y + 8f);
                if (Tunnel(p.x, p.z)) return Mathf.Max(-(p.y + 8f), Mathf.Min(-p.y, p.y + 6.5f));
                return -p.y;
            }
            protected override void OnValidate() { }
        }

        // Ground at 0 with a 6 x 6 shaft whose floor slopes from -100 up by 0.2 per metre in x.
        class ShaftField : DensityField
        {
            public static bool In(float x, float z) => x >= 28f && x < 34f && z >= 28f && z < 34f;
            public override float Sample(Vector3 p, float filterWidth)
                => In(p.x, p.z) ? (-100f + 0.2f * (p.x - 28f)) - p.y : -p.y;
            protected override void OnValidate() { }
        }

        // Ground at 0 with a 12 x 12 pit 1 m deep in the middle of a 32 m window.
        class PitField : DensityField
        {
            public static bool In(float x, float z) => x >= 10f && x < 22f && z >= 10f && z < 22f;
            public override float Sample(Vector3 p, float filterWidth) => (In(p.x, p.z) ? -1f : 0f) - p.y;
            protected override void OnValidate() { }
        }

        // A sealed pocket: rock everywhere except r < 6 around (32, 32), where the floor is 0.2 r^2 and the roof 3 m above it.
        class SealedPocketField : DensityField
        {
            public override float Sample(Vector3 p, float filterWidth)
            {
                float dx = p.x - 32f, dz = p.z - 32f, r2 = dx * dx + dz * dz;
                if (r2 >= 36f) return 1f;
                float fl = 0.2f * r2;
                return Mathf.Abs(p.y - fl - 1.5f) - 1.5f;
            }
            protected override void OnValidate() { }
        }

        // Ground at 0; a pond basin (x 8..40, z 8..56) whose floor is -3 for x < 24 and -6 beyond: a 3 m step under water.
        class StepPondField : DensityField
        {
            public static bool In(float x, float z) => x >= 8f && x < 40f && z >= 8f && z < 56f;
            public override float Sample(Vector3 p, float filterWidth) => (In(p.x, p.z) ? (p.x < 24f ? -3f : -6f) : 0f) - p.y;
            protected override void OnValidate() { }
        }

        // Ground at 0; a basin (x 8..40, z 8..56) 2 m deep with a 1 m shaft to -30 at cell (24, 32).
        class ShaftPondField : DensityField
        {
            public static bool Basin(float x, float z) => x >= 8f && x < 40f && z >= 8f && z < 56f;
            public static bool Shaft(float x, float z) => x >= 24f && x < 25f && z >= 32f && z < 33f;
            public override float Sample(Vector3 p, float filterWidth) => (Shaft(p.x, p.z) ? -30f : Basin(p.x, p.z) ? -2f : 0f) - p.y;
            protected override void OnValidate() { }
        }

        // A shallow basin (x 8..40, floor -0.5) in ground at 0 that opens at x = 40 onto ground 4.5 m lower: a 4 m cliff.
        class PondCliffField : DensityField
        {
            public static bool Basin(float x, float z) => x >= 8f && x < 40f && z >= 8f && z < 56f;
            public override float Sample(Vector3 p, float filterWidth) => (p.x >= 40f ? -4.5f : Basin(p.x, p.z) ? -0.5f : 0f) - p.y;
            protected override void OnValidate() { }
        }

        // ------------------------------------------------------------------ tests

        static int MaskedCells(uint[] mask) { int n = 0; foreach (uint m in mask) if (m != 0) n++; return n; }

        [Test, Category("GPU")]
        public void Lips_NoneOverSubmergedStep()
        {
            var f = Field<StepPondField>();
            var g = Grid(f, 64, -10f, 5f);
            var s = Sim(g);
            s.Evaporation = 0f; s.ThinLoss = 0f;
            var d0 = new float[s.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    if (StepPondField.In(i + 0.5f, j + 0.5f)) { int idx = g.Index(i, j, 0); d0[idx] = -0.5f - g.Floor[idx]; }
            s.SetDepth(d0);
            s.StepAllNow(1500);   // 30 s
            Assert.AreEqual(0, MaskedCells(s.FallMask), "a submerged step is not a fall");
        }

        [Test, Category("GPU")]
        public void Lips_NoneFromPressurisedTunnel()
        {
            var f = Field<PlaneField>();
            f.height = 0f;
            var g = Grid(f, 64, -5f, 10f);
            int a = g.Index(30, 32, 0), b = g.Index(31, 32, 0);
            g.Ceil[a] = g.Floor[a] + 2f;   // a sealed tunnel mouth 2 m high
            g.Floor[b] = 1f;               // the hall floor it exits onto: 1 m of clamped drop only
            var s = Sim(g);
            s.Upload();
            var d0 = new float[s.Count];
            d0[a] = 10f;                   // pressure head: 8 m above the roof
            s.SetDepth(d0);
            s.StepAllNow(5);
            Assert.AreEqual(0, MaskedCells(s.FallMask), "less than 1.5 m of clamped drop and a pressure head: no lip");
        }

        [Test, Category("GPU")]
        public void Lips_NoneIntoSinkUnderDeepPond()
        {
            var f = Field<ShaftPondField>();
            var g = Grid(f, 64, -35f, 5f);
            var s = Sim(g);
            s.Evaporation = 0f; s.ThinLoss = 0f;
            var d0 = new float[s.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    if (ShaftPondField.Basin(i + 0.5f, j + 0.5f) && !ShaftPondField.Shaft(i + 0.5f, j + 0.5f)) { int idx = g.Index(i, j, 0); d0[idx] = -g.Floor[idx]; }
            s.SetDepth(d0);
            int shaft = g.Index(24, 32, 0);
            Assert.AreEqual(-30f, g.Floor[shaft], 1e-3f);
            s.StepAllNow(100);
            var d = s.ReadDepthNow();
            var mask = s.FallMask;
            int bad = 0;
            for (int idx = 0; idx < mask.Length; idx++) if (mask[idx] != 0 && d[idx] > 0.75f) bad++;
            Assert.AreEqual(0, bad, "deep cells draining into the shaft are a sink, not a sheet");
            Assert.Greater(d[shaft], 0.01f, "the shaft still takes water");
        }

        [Test, Category("GPU")]
        public void Lips_PondOutletOverCliffStillFalls()
        {
            var f = Field<PondCliffField>();
            var g = Grid(f, 64, -10f, 5f);
            var s = Sim(g);
            s.Evaporation = 0f; s.ThinLoss = 0f;
            var d0 = new float[s.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    if (PondCliffField.Basin(i + 0.5f, j + 0.5f)) { int idx = g.Index(i, j, 0); d0[idx] = -g.Floor[idx]; }
            s.SetDepth(d0);
            s.StepAllNow(25);
            var mask = s.FallMask;
            int lips = 0;
            for (int j = 0; j < g.N; j++) if ((mask[g.Index(39, j, 0)] & 1u) != 0) lips++;
            Assert.Greater(lips, 10, "the pond's outlet over a 4 m cliff is a free overfall");
        }

        // Records numbers only (no assertion on speed): GPU ms per substep with every tile awake, and CPU ms to build one tile.
        [Test, Category("GPU")]
        public void ClearAll_ZeroesEveryBuffer()
        {
            var g = Grid(Field<TiltedPlaneField>(), 64, -10f, 6f);
            var s = Sim(g);
            s.AddSource(g.Index(32, 32, 0), 0.5f);
            s.RainAt = p => 1e-4f;
            s.StepAllNow(100);
            Assert.Greater(Max(s.ReadDepthNow()), 0f, "set-up: there is water");
            s.ClearAll();
            Assert.AreEqual(0f, Max(s.ReadDepthNow()));
            foreach (var v in s.ReadFluxNow()) Assert.AreEqual(0f, Mathf.Abs(v.x) + Mathf.Abs(v.y) + Mathf.Abs(v.z) + Mathf.Abs(v.w));
            foreach (var v in s.ReadVelocityNow()) Assert.AreEqual(0f, Mathf.Abs(v.x) + Mathf.Abs(v.y));
            Assert.AreEqual(0, MaskedCells(s.FallMask));
            Assert.AreEqual(0.0, s.DrainedNow()); Assert.AreEqual(0.0, s.LostNow());
            var fl = new float[s.Count]; s.FloorBuffer.GetData(fl); Assert.AreEqual(0f, Max(fl));
            var fg = new uint[s.Count]; s.FlagsBuffer.GetData(fg);
            foreach (uint u in fg) Assert.AreEqual(0u, u);
        }

        [Test, Category("GPU")]
        public void Constructor_NoUpload_GridBuffersZero()
        {
            var g = Grid(Field<TiltedPlaneField>(), 64, -10f, 6f);
            Assert.AreNotEqual(0, g.Flags[0] | g.Flags[g.Flags.Length / 2], "set-up: the grid has flags");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kSimPath);
            var s = new WaterFieldSim(cs, g, uploadGrid: false);
            _sims.Add(s);
            var fg = new uint[s.Count]; s.FlagsBuffer.GetData(fg);
            foreach (uint u in fg) Assert.AreEqual(0u, u);
            var fl = new float[s.Count]; s.FloorBuffer.GetData(fl);
            Assert.AreEqual(0f, Max(fl)); Assert.AreEqual(0f, Min(fl));
        }

        [Test, Category("GPU")]
        public void Rain_TurnedOff_StopsRain()
        {
            var g = Grid(Field<TiltedPlaneField>(), 64, -10f, 6f);
            var s = Sim(g);
            s.RainAt = p => 1e-4f;
            s.StepAllNow(50);
            Assert.Greater(s.Sourced, 0.0, "set-up: rain fell");
            s.RainAt = null;
            s.StepAllNow(50);   // the refresh at the start of this call turns the rain off
            double before = s.Sourced;
            s.StepAllNow(50);
            Assert.AreEqual(before, s.Sourced, 1e-9);
        }

        static float Max(float[] a) { float m = float.NegativeInfinity; foreach (float v in a) m = Mathf.Max(m, v); return m; }
        static float Min(float[] a) { float m = float.PositiveInfinity; foreach (float v in a) m = Mathf.Min(m, v); return m; }

        [Test, Category("Perf"), Explicit("records timings only")]
        public void Perf_SimConstruct_Ms()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var cs = AssetDatabase.LoadAssetAtPath<ComputeShader>(kSimPath);
            for (int run = 0; run < 4; run++)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var s = new WaterFieldSim(cs, new WaterGrid(Vector3.zero, 512, 1f, 10f));
                s.ReadTileActivityNow();
                double ms = sw.Elapsed.TotalMilliseconds;
                s.Dispose();
                Debug.Log($"[WaterFieldSimTests] perf: sim construct 512^2: {ms:F1} ms ({(run == 0 ? "warm-up" : "timed")})");
            }
        }

        [Test, Category("Perf"), Explicit("records timings only")]
        public void Perf_StepTime_And_TileBuild()
        {
            var f = Field<TiltedPlaneField>();
            f.normal = new Vector3(0.03f, 1f, 0.01f).normalized;
            foreach (int n in new[] { 192, 320, 448 })
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var g = Grid(f, n, -10f, 6f);
                double buildMs = sw.Elapsed.TotalMilliseconds;
                int tiles = (n / WaterFieldSim.TileSize) * (n / WaterFieldSim.TileSize);
                var s = Sim(g);
                s.AddSource(g.Index(n / 2, n / 2, 0), 0.2f);
                s.StepAllNow(20); s.ReadDepthNow();   // warm up
                sw.Restart();
                s.StepAllNow(200); s.ReadDepthNow();   // the readback is the GPU fence
                double ms = sw.Elapsed.TotalMilliseconds / 200.0;
                Debug.Log($"[WaterFieldSimTests] perf: {tiles} tiles awake ({n}x{n} cells): {ms:F3} ms per substep (GPU, fenced); CPU build {buildMs:F0} ms = {buildMs / tiles:F1} ms per tile");
            }
        }

        [Test, Category("GPU")]
        public void ClosedPocket_SpringReachesBalance()
        {
            var f = Field<SealedPocketField>();
            var g = Grid(f, 64, -2f, 14f);
            var s = Sim(g);
            // the default seepage (2e-6 m/s) needs 5000 m2 of wet floor to balance 0.01 m3/s; this pocket is 10 cells wide, so the
            // test scales seepage up to keep the same mechanism on a pocket that settles within minutes
            s.Seepage = 1e-3f;
            int c = g.Index(32, 32, 0);
            Assert.AreEqual(0u, g.Flags[c] & WaterColumns.FlagSky, "the pocket must be closed");
            Assert.GreaterOrEqual(s.AddSource(c, 0.01f), 0);
            s.StepAllNow(60000);   // 20 min
            float a = Level(s, s.ReadDepthNow(), 32, 32);
            s.StepAllNow(30000);   // 10 min more
            var d = s.ReadDepthNow();
            float b = Level(s, d, 32, 32);
            float ceil = g.Ceil[c];
            Debug.Log($"[WaterFieldSimTests] closed pocket: level {a:F4} -> {b:F4} m, stored depth {d[c]:F3}, ceiling {ceil:F2}, lost {s.Lost:F2}");
            Assert.Less(Mathf.Abs(b - a), 0.01f, "level still changing over the last 10 min");
            Assert.Less(d[c], ceil - g.Floor[c] - 0.1f, "the pocket must not fill to its ceiling");
            double err = s.VolumeNow() + s.DrainedNow() + s.Lost - s.Sourced;
            Assert.LessOrEqual(Math.Abs(err), 0.005 * s.Sourced);
        }

        [Test, Category("GPU")]
        public void Mass_Conserved_WithEdgeDrain()
        {
            var f = Field<TiltedPlaneField>();
            f.normal = new Vector3(0.03f, 1f, 0.01f).normalized;
            var g = Grid(f, 128, -10f, 6f);
            var s = Sim(g);
            Assert.GreaterOrEqual(s.AddSource(g.Index(64, 64, 0), 2f), 0);
            s.StepAllNow(30000);   // 10 min of water time
            double v = s.VolumeNow(), dr = s.DrainedNow(), lost = s.Lost, src = s.Sourced;
            double err = v + dr + lost - src;
            Debug.Log($"[WaterFieldSimTests] mass: sourced {src:F2} volume {v:F2} drained {dr:F2} lost {lost:F2} error {err:F3} m3 ({100 * err / src:F3} %)");
            Assert.AreEqual(1200.0, src, 0.01);   // springs are counted with the float dt the GPU uses
            Assert.Greater(dr, 0.25 * src, "the water should have reached the edge and drained");
            Assert.LessOrEqual(Math.Abs(err), 0.005 * src);
        }

        [Test, Category("GPU")]
        public void Manning_NormalDepth_UniformSlope()
        {
            const float S = 0.02f, q = 0.5f, n = 0.035f;
            var f = Field<TiltedPlaneField>();
            f.normal = new Vector3(S, 1f, 0f).normalized;   // y = -S x
            var g = Grid(f, 128, -10f, 6f);
            // infinitely wide: the side edges (z) and the top edge are walls (mirrors); only the bottom edge drains
            Walls(g, (i, j) => i == 0 || j == 0 || j == g.N - 1);
            for (int c = 0; c < g.Manning.Length; c++) g.Manning[c] = n;
            var s = Sim(g);
            s.Upload();
            s.Evaporation = 0f;
            for (int j = 0; j < g.N; j++) Assert.GreaterOrEqual(s.AddSource(g.Index(0, j, 0), q * g.Cell), 0);
            s.StepAllNow(20000);   // 400 s; a kinematic wave crosses 128 m in under a minute
            float expected = Mathf.Pow(n * q / Mathf.Sqrt(S), 0.6f);
            var d = s.ReadDepthNow();
            double sum = 0; int cnt = 0;
            for (int j = 32; j < 96; j++) { sum += d[g.Index(64, j, 0)]; cnt++; }
            float mid = (float)(sum / cnt);
            Debug.Log($"[WaterFieldSimTests] Manning: mid-slope depth {mid:F4} m, normal depth {expected:F4} m ({100 * (mid - expected) / expected:F1} %)");
            Assert.AreEqual(expected, mid, 0.10f * expected);
        }

        [Test, Category("GPU")]
        public void Lake_FillsToSpill_OutletAtRim()
        {
            var f = Field<BowlNotchField>();
            var g = Grid(f, 64, -10f, 10f);
            var s = Sim(g);
            s.Evaporation = 0f; s.ThinLoss = 0f;   // a pure spill test: every drop the spring adds leaves over the rim
            // start just under the notch so the test doesn't spend an hour filling the bowl
            var d0 = new float[s.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    float dx = i + 0.5f - f.c.x, dz = j + 0.5f - f.c.y;
                    int idx = g.Index(i, j, 0);
                    if (dx * dx + dz * dz < 100f && g.Floor[idx] < 2.99f) d0[idx] = 2.99f - g.Floor[idx];
                }
            s.SetDepth(d0);
            Assert.GreaterOrEqual(s.AddSource(g.Index(32, 32, 0), 0.01f), 0);
            s.StepAllNow(80000);
            double drained0 = s.DrainedNow();
            s.StepAllNow(10000);   // 30 min in all; the last 200 s measure the outflow
            double outRate = (s.DrainedNow() - drained0) / 200.0;
            var d = s.ReadDepthNow();
            var fl = s.ReadFluxNow();
            float level = Level(s, d, 32, 32);
            int notchFlowing = 0, rimLeaks = 0; float worstLeak = 0f;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    float dx = i + 0.5f - f.c.x, dz = j + 0.5f - f.c.y, r = Mathf.Sqrt(dx * dx + dz * dz);
                    if (r < 11.5f || r > 12.5f) continue;   // the crest ring
                    var o = fl[g.Index(i, j, 0)];
                    float out1 = o.x + o.y + o.z + o.w;
                    bool notch = dx > 0f && Mathf.Abs(dz) < 2f;
                    if (notch) { if (out1 > 1e-4f) notchFlowing++; }
                    else if (out1 > 0f) { rimLeaks++; worstLeak = Mathf.Max(worstLeak, out1); }
                }
            Debug.Log($"[WaterFieldSimTests] lake: level {level:F4} m (notch floor 3.0), notch rim cells flowing {notchFlowing}, other rim cells flowing {rimLeaks} (max {worstLeak:E2} m3/s), outflow over the last 200 s {outRate:F4} m3/s (spring 0.01)");
            Assert.AreEqual(3f, level, 0.03f);
            Assert.AreEqual(0.01, outRate, 0.0025, "at spill, what the spring adds leaves over the rim");
            Assert.Greater(notchFlowing, 0, "the outlet should run over the notch");
            Assert.AreEqual(0, rimLeaks, "only notch cells may flow out over the rim");
        }

        [Test, Category("GPU")]
        public void UTube_Equalises()
        {
            var f = Field<UTubeField>();
            var g = Grid(f, 64, -12f, 5f);
            var s = Sim(g);
            s.Evaporation = 0f; s.ThinLoss = 0f;
            int tunnel = g.Index(32, 32, 0);
            Assert.AreEqual(-6.5f, g.Ceil[tunnel], 0.01f, "the tunnel roof");
            var d0 = new float[s.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    if (UTubeField.PitA(i + 0.5f, j + 0.5f)) { int idx = g.Index(i, j, 0); d0[idx] = -0.5f - g.Floor[idx]; }
            s.SetDepth(d0);
            string trace = "";
            float a = 0f, b = 0f;
            for (int k = 0; k < 20; k++)
            {
                s.StepAllNow(3000);   // 1 min
                var d = s.ReadDepthNow();
                a = Level(s, d, 20, 32); b = Level(s, d, 44, 32);
                trace += $"{a - b:F3} ";
            }
            Debug.Log($"[WaterFieldSimTests] U-tube: level A {a:F4} m, B {b:F4} m (tunnel roof -6.5, expected about -5); A-B per minute: {trace}");
            Assert.AreEqual(a, b, 0.05f);
            Assert.Greater(b, -6.5f + 0.5f, "B must rise above the tunnel roof: the flooded tunnel carries pressure");
        }

        [Test, Category("GPU")]
        public void DeepColumn_Stable()
        {
            var f = Field<ShaftField>();
            var g = Grid(f, 64, -110f, 5f);
            var s = Sim(g);
            s.Evaporation = 0f; s.ThinLoss = 0f;
            var cells = new List<int>();
            var d0 = new float[s.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    if (ShaftField.In(i + 0.5f, j + 0.5f)) { int idx = g.Index(i, j, 0); cells.Add(idx); d0[idx] = -10f - g.Floor[idx]; }
            Assert.AreEqual(36, cells.Count);
            Assert.Greater(d0[cells[0]], 89f);
            d0[cells[0]] += 0.005f;   // a 5 mm bump to excite the column
            s.SetDepth(d0);
            var windows = new float[5];
            for (int w = 0; w < 5; w++)
            {
                var start = s.ReadDepthNow();
                float m = 0f;
                for (int k = 0; k < 10; k++)
                {
                    s.StepAllNow(100);
                    var d = s.ReadDepthNow();
                    foreach (int idx in cells) m = Mathf.Max(m, Mathf.Abs(d[idx] - start[idx]));
                }
                windows[w] = m;
            }
            Debug.Log($"[WaterFieldSimTests] deep column: max |dlevel| per 1000-step window (m): {string.Join(", ", Array.ConvertAll(windows, x => x.ToString("E2")))}");
            foreach (float w in windows) Assert.LessOrEqual(w, 0.01f);
            Assert.LessOrEqual(windows[4], windows[0] + 1e-4f, "oscillation grows");
        }

        [Test, Category("GPU")]
        public void Fall_MarkedAtCliff()
        {
            var f = Field<HalfSlopeField>();
            f.edgeX = 100f; f.slopeDeg = 80f;
            var g = Grid(f, 128, -40f, 10f);
            var s = Sim(g);
            Assert.GreaterOrEqual(s.AddSource(g.Index(95, 64, 0), 0.5f), 0);
            s.StepAllNow(6000);   // 2 min
            var mask = s.FallMask;
            var d = s.ReadDepthNow();
            int lips = 0, wrong = 0; string firstWrong = null;
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                    for (int l = 0; l < L; l++)
                    {
                        uint m = mask[g.Index(i, j, l)];
                        if (m == 0) continue;
                        if (i == 99 && l == 0 && m == 1u) lips++;
                        else { wrong++; if (firstWrong == null) firstWrong = $"({i},{j},{l}) mask {m}"; }
                    }
            Debug.Log($"[WaterFieldSimTests] fall: lip cells marked {lips}, others {wrong} {firstWrong}; lip depth {d[g.Index(99, 64, 0)]:F4} m");
            Assert.Greater(lips, 0, "the lip over the cliff should be marked");
            Assert.AreEqual(0, wrong, "only the lip cells may carry fall bits, in +x");
        }

        [Test, Category("GPU")]
        public void ThinWater_DriesUp()
        {
            // a 2 cm film on a flat walled plane is gone in 30 min
            var plane = Field<PlaneField>();
            var g = Grid(plane, 32, -5f, 5f);
            Walls(g, (i, j) => true);
            var s = Sim(g);
            s.Upload();
            s.Evaporation = 0f;
            s.ThinLoss = 2e-5f;   // tests the mechanism, not the default (2e-6 would take 2.8 h)
            var film = new float[s.Count];
            for (int c = 0; c < g.N * g.N; c++) film[c * L] = 0.02f;
            s.SetDepth(film);
            s.StepAllNow(90000);
            var d = s.ReadDepthNow();
            float left = 0f; foreach (float x in d) left = Mathf.Max(left, x);
            double lost = s.Lost;
            Debug.Log($"[WaterFieldSimTests] thin: film max depth after 30 min {left:E2} m; lost {lost:F3} of {0.02 * g.N * g.N:F3} m3");
            Assert.LessOrEqual(left, 1e-6f);
            Assert.AreEqual(0.02 * g.N * g.N, lost, 1e-3 * 0.02 * g.N * g.N);

            // a 1 m pond loses under 1 cm per hour to ThinLoss
            var pit = Field<PitField>();
            var g2 = Grid(pit, 32, -5f, 5f);
            var s2 = Sim(g2);
            s2.Evaporation = 0f;
            s2.ThinLoss = 2e-5f;  // the same loss rate as the film: it must not touch water over 5 cm
            var pond = new float[s2.Count];
            int centre = g2.Index(16, 16, 0);
            Assert.AreEqual(-1f, g2.Floor[centre], 1e-3f);
            for (int j = 0; j < g2.N; j++)
                for (int i = 0; i < g2.N; i++)
                    if (PitField.In(i + 0.5f, j + 0.5f)) pond[g2.Index(i, j, 0)] = 0.95f;
            s2.SetDepth(pond);
            s2.StepAllNow(180000);   // 1 h
            float after = s2.ReadDepthNow()[centre];
            Debug.Log($"[WaterFieldSimTests] thin: pond depth 0.95 -> {after:F5} m after 1 h");
            Assert.Less(0.95f - after, 0.01f);
        }

        // ------------------------------------------------------------------ rect depth reads and writes (perf Task 4)

        [Test, Category("GPU")]
        public void ReadDepthRect_MatchesFullRead()
        {
            var f = Field<PlaneField>(); f.height = 0f;
            var g = Grid(f, 64, -5f, 10f);
            var s = Sim(g);
            var d = new float[s.Count];
            for (int k = 0; k < d.Length; k++) d[k] = k * 1e-4f;
            s.SetDepth(d);
            var r = new RectInt(5, 7, 19, 11);
            var full = s.ReadDepthNow();
            var rect = s.ReadDepthRect(r);
            Assert.AreEqual(r.width * r.height * L, rect.Length);
            int bad = 0;
            for (int j = r.y; j < r.yMax; j++)
                for (int i = r.x; i < r.xMax; i++)
                    for (int l = 0; l < L; l++)
                        if (rect[((j - r.y) * r.width + (i - r.x)) * L + l] != full[g.Index(i, j, l)]) bad++;
            Assert.AreEqual(0, bad);
        }

        [Test, Category("GPU")]
        public void UploadDepthRect_MatchesUploadDepth()
        {
            var f = Field<PlaneField>(); f.height = 0f;
            var g = Grid(f, 64, -5f, 10f);
            var a = Sim(g); var b = Sim(g);
            a.Evaporation = b.Evaporation = 0f; a.ThinLoss = b.ThinLoss = 0f;
            var d0 = new float[a.Count];
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++) { int idx = g.Index(i, j, 0); if ((g.Flags[idx] & WaterColumns.FlagValid) != 0) d0[idx] = 0.3f + 0.001f * i; }
            a.SetDepth(d0); b.SetDepth(d0);
            a.StepAllNow(20); b.StepAllNow(20);
            var r = new RectInt(5, 7, 19, 11);
            var full = a.ReadDepthNow();
            var rect = new float[r.width * r.height * L];
            for (int j = r.y; j < r.yMax; j++)
                for (int i = r.x; i < r.xMax; i++)
                    for (int l = 0; l < L; l++)
                    {
                        float v = 0.05f * (1 + (i + j + l) % 7);
                        full[g.Index(i, j, l)] = v; rect[((j - r.y) * r.width + (i - r.x)) * L + l] = v;
                    }
            a.UploadDepth(full, r.x, r.y, r.xMax - 1, r.yMax - 1);
            b.UploadDepthRect(rect, r);
            var da = a.ReadDepthNow(); var db = b.ReadDepthNow();
            var va = a.ReadVelocityNow(); var vb = b.ReadVelocityNow();
            var fa = a.ReadFluxNow(); var fb = b.ReadFluxNow();
            int bad = 0;
            for (int k = 0; k < da.Length; k++) if (da[k] != db[k] || va[k] != vb[k] || fa[k] != fb[k]) bad++;
            Assert.AreEqual(0, bad);
            // the previous-depth snapshot must match too: one more step from each gives the same state
            a.StepAllNow(5); b.StepAllNow(5);
            var ea = a.ReadDepthNow(); var eb = b.ReadDepthNow(); int bad2 = 0;
            for (int k = 0; k < ea.Length; k++) if (ea[k] != eb[k]) bad2++;
            Assert.AreEqual(0, bad2);
        }
    }
}
