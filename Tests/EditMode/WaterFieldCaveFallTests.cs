using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TerrainGen.Tests
{
    // The caves' waterfall rooms on the water field (2026-12-19 waterfall-rooms report). CaveNetwork's cave falls are
    // straight 56-75 degree chutes from a river's knee down to its plunge pool; the field's 1 m columns turn them into a
    // staircase of 1.5-4 m lips, which used to be drawn as a dozen small sheets hugging the chute floor and no fall.
    // WaterFieldFalls.FindLips now chains a cascade into one fall, and the lab lists only real falls.
    public class WaterFieldCaveFallTests
    {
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

        // The lip cells the sim gives a stepped chute falling +x: step k's lip at column x0 + 3k (+ shift for odd rows),
        // its surface stepDrop lower each step, landing 3 m down half a cell past its face (the chute floor), `rows` rows
        // across along z from row 30.
        static WaterFieldFalls.LipCell[] Staircase(WaterGrid g, int steps, int rows, float stepDrop, int oddRowShift, out float top, out float foot)
        {
            var cells = new List<WaterFieldFalls.LipCell>();
            const int x0 = 10;
            for (int k = 0; k < steps; k++)
                for (int r = 0; r < rows; r++)
                {
                    int i = x0 + 3 * k + (r % 2 == 1 ? oddRowShift : 0), j = 30 + r;
                    float s = 60f - stepDrop * k;
                    cells.Add(new WaterFieldFalls.LipCell
                    {
                        cell = (uint)((j * g.N + i) * L), info = 0u, flow = 0.05f / rows, depth = 0.02f, surface = s,
                        landY = s - 3f, landDist = 0.5f, landDepth = k == steps - 1 ? 0.8f : 0f,
                    });
                }
            top = 60f;
            foot = 60f - stepDrop * (steps - 1) - 3f;
            return cells.ToArray();
        }

        // Regression (the waterfall rooms): eight 3 m lips down a 7.5-m-per-step chute are ONE fall from the top lip to
        // the pool (it was eight sheets of 3 m), its fall line going down the chute through every step.
        [Test]
        public void Falls_CaveChuteStaircase_IsOneFall()
        {
            var g = new WaterGrid(Vector3.zero, 64, 1f, 80f);
            var cells = Staircase(g, 8, 2, 7.5f, 0, out float top, out float foot);
            var lips = new List<WaterFieldFalls.Lip>();
            WaterFieldFalls.FindLips(cells, cells.Length, g, 0.005f, 1.5f, lips);
            Assert.AreEqual(1, lips.Count, "one fall down the chute, not one sheet per step");
            var f = lips[0];
            Assert.AreEqual(top - foot, f.drop, 0.05f, "the fall drops the whole chute");
            Assert.AreEqual(top, f.lip.y, 0.01f, "from the top lip");
            Assert.AreEqual(8, f.steps);
            Assert.AreEqual(0, f.dir);
            Assert.AreEqual(2f, f.width, 1e-4f);
            Assert.AreEqual(0.05f, f.flow, 1e-4f, "the chute's water once (the same water passes every step)");
            Assert.AreEqual(16, f.cells);
            Assert.Greater(f.landing.x, 10f + 3f * 7f, "lands past the last step");
            Assert.Greater(f.landDepth, 0.5f, "the last step's landing (the pool)");
            Assert.IsNotNull(f.spine);
            Assert.AreEqual(f.lip, f.spine[0]);
            for (int k = 1; k < f.spine.Length; k++)
            {
                Assert.Less(f.spine[k].y, f.spine[k - 1].y, $"the fall line only goes down (point {k})");
                Assert.GreaterOrEqual(f.spine[k].x, f.spine[k - 1].x - 1e-4f, $"and down the chute (point {k})");
            }
            Assert.AreEqual(f.landing.y, f.spine[f.spine.Length - 1].y, 0.05f, "and ends at the landing");
        }

        // A chute three cells wide whose middle row steps a cell later: two parallel chains of the same water, one sheet.
        [Test]
        public void Falls_ParallelChainsInOneChute_AreOneSheet()
        {
            var g = new WaterGrid(Vector3.zero, 64, 1f, 80f);
            var cells = Staircase(g, 6, 3, 7.5f, 1, out float top, out float foot);
            var lips = new List<WaterFieldFalls.Lip>();
            WaterFieldFalls.FindLips(cells, cells.Length, g, 0.005f, 1.5f, lips);
            Assert.AreEqual(1, lips.Count, "one sheet for the chute");
            Assert.AreEqual(top - foot, lips[0].drop, 1.5f);
            Assert.AreEqual(0.05f, lips[0].flow, 1e-4f, "both chains' water");
            Assert.AreEqual(18, lips[0].cells);
        }

        // A pool or a flat stretch between two falls keeps them apart (no chain across 7 m of level water), and a cliff
        // lip alone stays a plain ballistic lip (no spine).
        [Test]
        public void Falls_PoolBetweenTwoFalls_StayTwo()
        {
            var g = new WaterGrid(Vector3.zero, 64, 1f, 40f);
            var cells = new WaterFieldFalls.LipCell[2];
            for (int k = 0; k < 2; k++)
            {
                int i = 10 + 8 * k;
                float s = 20f - 5f * k;
                cells[k] = new WaterFieldFalls.LipCell
                {
                    cell = (uint)((32 * g.N + i) * L), info = 0u, flow = 0.05f, depth = 0.1f, surface = s, landY = s - 5f, landDist = 0.5f, landDepth = 0.5f,
                };
            }
            var lips = new List<WaterFieldFalls.Lip>();
            WaterFieldFalls.FindLips(cells, 2, g, 0.005f, 1.5f, lips);
            Assert.AreEqual(2, lips.Count);
            foreach (var l in lips)
            {
                Assert.AreEqual(5f, l.drop, 1e-3f);
                Assert.AreEqual(1, l.steps);
                Assert.IsNull(l.spine);
            }
        }

        // Regression: F9's list (CaveLab.FindSites) holds real falls only. Terrace flows carry an empty default fall at
        // the world origin, which was the first waterfall site (distance 0): F9 went to (0, 0, 0) with no fall there.
        [Test, Timeout(120000)]
        public void Lab_WaterfallSites_AreRealFalls()
        {
            var world = AssetDatabase.LoadAssetAtPath<BiomeDensityField>(CaveLabSceneBuilder.WorldPath);
            Assert.IsNotNull(world, CaveLabSceneBuilder.WorldPath + " (run Marching Cubes/Labs/Build CaveLab)");
            var net = world.caves.Network(CaveFrame.Flat, world);
            var lists = new List<CaveSite>[6];
            for (int i = 0; i < lists.Length; i++) lists[i] = new List<CaveSite>();
            CaveLab.FindSites(world.caves, net, Vector2.zero, 1500f, lists);
            var falls = lists[(int)CaveSiteKind.Waterfall];
            Assert.Greater(falls.Count, 0, "no waterfall listed within 1500 m");
            foreach (var s in falls)
            {
                Assert.Greater(s.fall.width, 0f, $"an empty fall listed at {s.fall.top}");
                Assert.Greater(s.fall.top.y - s.fall.bottom.y, 1f, $"a fall that does not drop at {s.fall.top}");
            }
        }

        // ------------------------------------------------------------------ GPU (the sim makes the staircase itself)

        // A channel at y = 50 runs into a stepped chute (cells alternately 1 m and 3 m lower, 63 degrees on average, as
        // the field sees CaveNetwork's chutes) down to a plunge pool at x 36..46 under a rim at y = 10; walls at 55.
        class SteppedChuteField : DensityField
        {
            public static float ChuteY(int k) => 49f - 2f * k - (k % 2 == 1 ? 1f : 0f);
            public float SurfaceY(float x, float z)
            {
                bool lane = Mathf.Abs(z - 32f) < 1.5f, pool = x >= 36f && x < 46f && Mathf.Abs(z - 32f) < 5f;
                if (pool) return 4f;
                if (x >= 36f) return 10f;
                if (!lane) return 55f;
                if (x < 16f) return 50f;
                return ChuteY(Mathf.FloorToInt(x - 16f));
            }
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // A spring at the cave rate (CaveLab.caveSpringRate) at the channel's head: the field's water runs down the chute
        // and FindLips draws one fall over most of its 40 m (it was a sheet per 3 m step).
        [Test, Category("GPU"), Timeout(300000)]
        public void Falls_SteppedChute_OneSheetToThePool()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            var f = ScriptableObject.CreateInstance<SteppedChuteField>();
            _made.Add(f);
            var go = new GameObject("WaterFieldCaveFallTest");
            _made.Add(go);
            var w = go.AddComponent<WaterField>();
            _hosts.Add(w);
            w.simShader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Water/Field/WaterFieldSim.compute");
            w.columnsShader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Water/Field/WaterColumns.compute");
            Assert.IsNotNull(w.simShader);
            w.field = f;
            w.windowSize = 64f;
            w.scanBelow = 6f; w.scanAbove = 6f;
            w.Begin(new Vector3(32f, 30f, 32f));
            w.BuildAllNow();
            Assert.IsTrue(w.Ready, "window not built");
            Assert.Greater(w.FillBasin(new Vector3(41f, 5f, 32f), 9.9f), 100.0, "plunge pool");
            Assert.GreaterOrEqual(w.AddSpring(new Vector3(4.5f, 50.2f, 32f), 0.05f), 0, "spring in the channel");
            w.SettleNow(60f);

            var falls = go.AddComponent<WaterFieldFalls>();
            falls.lipsShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(WaterFieldFalls.LipsPath);
            Assert.IsNotNull(falls.lipsShader, WaterFieldFalls.LipsPath);
            falls.ScanNow();
            float best = 0f;
            int onChute = 0;
            foreach (var l in falls.Lips)
            {
                Debug.Log($"[WaterFieldCaveFallTests] lip {l.lip} -> {l.landing}: drop {l.drop:F1} m, {l.steps} steps, width {l.width:F0} m, flow {l.flow:F3} m3/s");
                if (l.lip.x >= 15f && l.lip.x <= 37f) { onChute++; best = Mathf.Max(best, l.drop); }
            }
            Assert.Greater(best, 0.8f * (50f - 10f), "one fall over most of the chute");
            Assert.LessOrEqual(onChute, 2, "not a sheet per step");
            falls.ApplyNow();
            Assert.GreaterOrEqual(falls.SheetCount, 1);
        }
    }
}
