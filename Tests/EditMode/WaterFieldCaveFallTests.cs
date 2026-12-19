using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace TerrainGen.Tests
{
    // The caves' waterfall rooms on the water field (2026-12-19 waterfall-rooms report). CaveNetwork's cave falls are
    // straight 56-75 degree chutes from a river's knee down to its plunge pool; the field's 1 m columns turn them into a
    // staircase of 1.5-4 m lips, which used to be drawn as a dozen small sheets hugging the chute floor and no fall.
    // WaterFieldFalls.FindLips now joins the steps the water joins (fix round 1: only through open, linked cells, only
    // where the run averages 45 degrees, parallel lanes on open ground into one sheet), and the lab lists only real
    // falls.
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

        // ------------------------------------------------------------------ pure (FindLips on real grids)

        // A test terrain: rock where sdf(p) > 0. FindLips reads the grid (landing cells, links, floors), so the lip
        // cells below are laid on a real WaterGrid built from it.
        class TestTerrain : DensityField
        {
            public System.Func<Vector3, float> sdf;
            public override float Sample(Vector3 p, float filterWidth) => sdf(p);
            protected override void OnValidate() { }
        }

        static WaterGrid Grid(System.Func<Vector3, float> sdf, float top = 80f)
        {
            var f = ScriptableObject.CreateInstance<TestTerrain>();
            f.sdf = sdf;
            var g = new WaterGrid(Vector3.zero, 64, 1f, top);
            g.BuildCpu(f, 0, 0, 63, 63, 4, true);
            Object.DestroyImmediate(f);
            return g;
        }

        // A heightfield terrain: column (i, j) is rock up to h(i, j).
        static WaterGrid Heights(System.Func<int, int, float> h) => Grid(p => h(Mathf.FloorToInt(p.x), Mathf.FloorToInt(p.z)) - p.y);

        static readonly int[] DX = { 1, -1, 0, 0 }, DZ = { 0, 0, 1, -1 };

        // The highest valid layer of column (i, j) with its floor at or below y.
        static int LayerAt(WaterGrid g, int i, int j, float y)
        {
            int best = -1;
            for (int l = 0; l < L; l++)
            {
                int idx = g.Index(i, j, l);
                if ((g.Flags[idx] & WaterColumns.FlagValid) != 0 && g.Floor[idx] <= y + 0.1f && (best < 0 || g.Floor[idx] > g.Floor[best])) best = idx;
            }
            return best;
        }

        // The record the sim gives column (i, j) (the layer whose floor is at or below y) flowing in dir: 5 cm of water,
        // landing on the next column's floor below its surface with landDepth of water there.
        static WaterFieldFalls.LipCell Rec(WaterGrid g, int i, int j, float y, int dir, float flow, bool fed = false, float landDepth = 0.02f)
        {
            int idx = LayerAt(g, i, j, y);
            Assert.GreaterOrEqual(idx, 0, $"no layer at ({i}, {j}) under {y}");
            float s = g.Floor[idx] + 0.05f;
            int land = LayerAt(g, i + DX[dir], j + DZ[dir], s - 0.2f);
            Assert.GreaterOrEqual(land, 0, $"nothing to land on past ({i}, {j})");
            return new WaterFieldFalls.LipCell
            {
                cell = (uint)idx, info = (uint)dir | (fed ? 1u << 18 : 0u), flow = flow, depth = 0.05f, surface = s,
                landY = g.Floor[land] + landDepth, landDist = 0.3f, landDepth = landDepth,
            };
        }

        static List<WaterFieldFalls.Lip> Find(WaterGrid g, List<WaterFieldFalls.LipCell> cells)
        {
            var lips = new List<WaterFieldFalls.Lip>();
            WaterFieldFalls.FindLips(cells.ToArray(), cells.Count, g, 0.005f, 1.5f, lips);
            return lips;
        }

        static bool InOpenAir(WaterGrid g, Vector3 p)
        {
            int i = Mathf.FloorToInt(p.x), j = Mathf.FloorToInt(p.z);
            for (int l = 0; l < L; l++)
            {
                int idx = g.Index(i, j, l);
                if ((g.Flags[idx] & WaterColumns.FlagValid) != 0 && p.y >= g.Floor[idx] + 0.04f && p.y <= g.Ceil[idx]) return true;
            }
            return false;
        }

        // The GPU fixture's chute (SteppedChuteField below): cells alternately 1 m and 3 m lower, 63 degrees on average.
        static float ChuteY(int k) => 49f - 2f * k - (k % 2 == 1 ? 1f : 0f);

        // A channel at 50 (closed at its head) into the stepped chute at x 16..35 in lanes `rows`, the lane at row
        // `shiftRow` a cell later, then a pool floor at 4. The sim's lip cells: each lane's 3 m steps (even k).
        static List<WaterFieldFalls.LipCell> Chute(int[] rows, int shiftRow, out WaterGrid g)
        {
            var rowSet = new HashSet<int>(rows);
            g = Heights((i, j) =>
            {
                if (i >= 36 && i < 47 && j >= 27 && j <= 37) return 4f;
                if (!rowSet.Contains(j) || i < 2 || i >= 36) return 70f;
                int k = i - 16 - (j == shiftRow ? 1 : 0);
                return k < 0 ? 50f : ChuteY(k);
            });
            var cells = new List<WaterFieldFalls.LipCell>();
            foreach (int j in rows)
                for (int k = 0; k <= 18; k += 2)
                {
                    int i = 16 + k + (j == shiftRow ? 1 : 0);
                    if (i > 34) continue;
                    cells.Add(Rec(g, i, j, ChuteY(k), 0, 0.05f / rows.Length));
                }
            return cells;
        }

        // Regression (the waterfall rooms): the field's staircase down a cave chute (ten 3 m lips, the treads between
        // them) is ONE fall from the top lip to the foot of the chute (it was ten sheets of 3 m), its fall line smooth,
        // straight down the chute and in open air.
        [Test]
        public void Falls_CaveChuteStaircase_IsOneFall()
        {
            var cells = Chute(new[] { 31, 32 }, -1, out var g);
            var lips = Find(g, cells);
            Assert.AreEqual(1, lips.Count, "one fall down the chute, not one sheet per step");
            var f = lips[0];
            Assert.AreEqual(ChuteY(0) + 0.05f, f.lip.y, 0.01f, "from the top lip");
            Assert.AreEqual(ChuteY(19) + 0.02f, f.landing.y, 0.1f, "to the foot of the chute");
            Assert.AreEqual(10, f.steps);
            Assert.AreEqual(0, f.dir);
            Assert.AreEqual(2f, f.width, 0.5f, "the chute's two lanes");
            Assert.AreEqual(0.05f, f.flow, 1e-4f, "the chute's water once (the same water passes every step)");
            Assert.AreEqual(20, f.cells);
            Assert.IsNotNull(f.spine);
            Assert.AreEqual(f.lip, f.spine[0]);
            for (int k = 1; k < f.spine.Length; k++)
            {
                var p = f.spine[k];
                Assert.Less(p.y, f.spine[k - 1].y, $"the fall line only goes down (point {k})");
                Assert.GreaterOrEqual(p.x, f.spine[k - 1].x - 0.05f, $"and down the chute (point {k})");
                Assert.AreEqual(32f, p.z, 0.25f, $"no zigzag across it (point {k})");
                Assert.IsTrue(InOpenAir(g, p), $"point {k} {p} is in rock or under water");
            }
        }

        // A ramp where every cell drops 2 m (63 degrees): every cell after the top lip is fed by the one above, so the sim
        // marks one lip and the rest are fed steps. The fall follows them to the foot (with the lip alone it was 2 m).
        [Test]
        public void Falls_UniformChute_FedStepsFollowTheFall()
        {
            int[] rows = { 31, 32 };
            var g = Heights((i, j) =>
            {
                if (i >= 36 && i < 47 && j >= 27 && j <= 37) return 4f;
                if ((j != 31 && j != 32) || i < 2 || i >= 36) return 70f;
                return i < 16 ? 50f : 50f - 2f * (i - 15);
            });
            var cells = new List<WaterFieldFalls.LipCell>();
            foreach (int j in rows)
                for (int i = 15; i <= 34; i++)
                    cells.Add(Rec(g, i, j, i < 16 ? 50f : 50f - 2f * (i - 15), 0, 0.025f, fed: i > 15));
            var lips = Find(g, cells);
            Assert.AreEqual(1, lips.Count);
            Assert.AreEqual(50.05f, lips[0].lip.y, 0.01f);
            Assert.AreEqual(10.02f, lips[0].landing.y, 0.1f, "down to the foot through the fed steps");
            Assert.AreEqual(20, lips[0].steps);
            Assert.AreEqual(0.05f, lips[0].flow, 1e-4f);
            var lipOnly = Find(g, cells.FindAll(r => !r.FedStep));
            Assert.AreEqual(1, lipOnly.Count);
            Assert.Less(lipOnly[0].drop, 3f, "the lip alone falls one cell");
        }

        // A chute three lanes wide whose middle lane steps a cell later: three parallel chains of the same water, side
        // by side on open ground. One sheet, as wide as the chute and centred on it.
        [Test]
        public void Falls_ParallelLanesInOneChute_AreOneSheet()
        {
            var cells = Chute(new[] { 30, 31, 32 }, 31, out var g);
            var lips = Find(g, cells);
            Assert.AreEqual(1, lips.Count, "one sheet for the chute");
            var f = lips[0];
            Assert.AreEqual(ChuteY(0) + 0.05f, f.lip.y, 0.01f);
            Assert.Less(f.landing.y, ChuteY(17) + 0.5f);
            Assert.AreEqual(3f, f.width, 0.6f, "the three lanes' width");
            Assert.AreEqual(0.05f, f.flow, 1e-4f, "the three lanes' water");
            for (int k = 1; k < f.spine.Length; k++) Assert.AreEqual(31.5f, f.spine[k].z, 0.35f, $"centred on the chute (point {k})");
        }

        // A surface stream down a stepped bed: eight drops of `drop` m with a tread of `tread` cells (the lip cell and its
        // pool), rows 31-32, its pools 10 cm deep.
        static List<WaterFieldFalls.Lip> StepBed(int tread, float drop)
        {
            var g = Heights((i, j) =>
            {
                if ((j != 31 && j != 32) || i < 2 || i > 10 + 8 * tread + 4) return 70f;
                int n = i < 10 ? 0 : Mathf.Min(8, (i - 10) / tread + 1);
                return 40f - drop * n;
            });
            var cells = new List<WaterFieldFalls.LipCell>();
            for (int n = 0; n < 8; n++)
                foreach (int j in new[] { 31, 32 })
                    cells.Add(Rec(g, 9 + n * tread, j, 40f - drop * n, 0, 0.025f, landDepth: 0.1f));
            return Find(g, cells);
        }

        // A step-pool bed is a stream with falls, not one waterfall over its pools: 1.6 m drops with 2 m pools (28
        // degrees) and with 1 m pools (39 degrees) stay eight plain lips; 3 m drops with 1 m between them (56 degrees)
        // are one fall.
        [Test]
        public void Falls_StepPoolBed_StaysSeparateFalls()
        {
            foreach (var (tread, drop, falls) in new[] { (3, 1.6f, 8), (2, 1.6f, 8), (2, 3f, 1) })
            {
                var lips = StepBed(tread, drop);
                Assert.AreEqual(falls, lips.Count, $"{drop} m drops every {tread} cells");
                if (falls == 1) { Assert.AreEqual(8, lips[0].steps); Assert.AreEqual(8f * drop, lips[0].drop, 0.2f); continue; }
                foreach (var l in lips)
                {
                    Assert.AreEqual(1, l.steps);
                    Assert.IsNull(l.spine, "a plain lip keeps its ballistic sheet");
                    Assert.AreEqual(drop, l.drop, 0.1f);
                }
            }
        }

        // Two chutes in two cave levels, the lower one's steps 10-12 m under the upper one's landing through a 4 m rock
        // slab: two falls, neither drawn through the rock.
        [Test]
        public void Falls_StackedChutes_DoNotJoinThroughRock()
        {
            float Upper(int i) => i < 16 ? 56f : Mathf.Max(40f, 56f - 2f * (i - 15));
            float Lower(int i) => i < 22 ? 32f : Mathf.Max(6f, 32f - 2f * (i - 21));
            var g = Grid(p =>
            {
                int i = Mathf.FloorToInt(p.x), j = Mathf.FloorToInt(p.z);
                if ((j != 31 && j != 32) || i < 2 || i > 46) return 1f;   // rock walls
                if (p.y < 36f) return Mathf.Max(Lower(i) - p.y, p.y - 36f);   // the lower cave over its bed
                return Upper(i) - p.y;                                         // the slab, the upper chute, the sky
            });
            var cells = new List<WaterFieldFalls.LipCell>();
            foreach (int j in new[] { 31, 32 })
            {
                for (int i = 15; i <= 22; i++) cells.Add(Rec(g, i, j, Upper(i), 0, 0.025f, fed: i > 15));
                for (int i = 21; i <= 33; i++) cells.Add(Rec(g, i, j, Lower(i), 0, 0.025f, fed: i > 21));
            }
            var lips = Find(g, cells);
            Assert.AreEqual(2, lips.Count);
            lips.Sort((a, b) => b.lip.y.CompareTo(a.lip.y));
            Assert.AreEqual(56.05f, lips[0].lip.y, 0.01f);
            Assert.Greater(lips[0].landing.y, 39.9f, "the upper fall lands on the slab");
            Assert.AreEqual(32.05f, lips[1].lip.y, 0.01f);
            Assert.Less(lips[1].landing.y, 6.5f);
            foreach (var l in lips)
                if (l.spine != null)
                    foreach (var p in l.spine) Assert.IsFalse(p.y < 39.5f && p.y > 36.5f, $"a fall line in the slab at {p}");
        }

        // A pond whose +x edge is a 30 m cliff and whose corner also spills 2 m sideways onto a ledge that drains away:
        // the outlet is its own fall, not swallowed by the big one (nor its water added to it).
        [Test]
        public void Falls_PondOutletBesideABigFall_StaysItsOwnFall()
        {
            var g = Heights((i, j) =>
            {
                if (i >= 10 && i <= 20 && j >= 26 && j <= 38) return 40f;            // the pond
                if (i >= 21 && i <= 30 && j >= 24 && j <= 38) return 10f;            // the foot of the cliff (walled off from the ledge)
                if (i == 20 && j >= 39 && j <= 50) return 38f - 0.2f * (j - 39);     // the ledge
                return 70f;
            });
            var cells = new List<WaterFieldFalls.LipCell>();
            for (int j = 26; j <= 38; j++) cells.Add(Rec(g, 20, j, 40f, 0, 0.01f));
            cells.Add(Rec(g, 20, 38, 40f, 2, 0.01f));
            var lips = Find(g, cells);
            Assert.AreEqual(2, lips.Count);
            lips.Sort((a, b) => b.drop.CompareTo(a.drop));
            Assert.AreEqual(0, lips[0].dir);
            Assert.AreEqual(30f, lips[0].drop, 0.1f);
            Assert.AreEqual(0.13f, lips[0].flow, 1e-4f, "the cliff's own water");
            Assert.AreEqual(2, lips[1].dir);
            Assert.AreEqual(2f, lips[1].drop, 0.1f);
            Assert.AreEqual(0.01f, lips[1].flow, 1e-4f);
        }

        // Sheets across scans (WaterFieldFalls.PlanSheets): a fall whose middle steps go missing for a scan keeps its
        // sheet (the pieces lie on it, nothing is built) and an unchanged rescan matches it; a fall that grows past its
        // sheet replaces it at once.
        [Test]
        public void Falls_SheetsAcrossScans_AreStable()
        {
            var cells = Chute(new[] { 31, 32 }, -1, out var g);
            var full = Find(g, cells);
            Assert.AreEqual(1, full.Count);
            const int mid = 26;   // the step at k = 10
            var upper = Find(g, cells.FindAll(r => (int)r.cell / L % g.N < mid));
            var lower = Find(g, cells.FindAll(r => (int)r.cell / L % g.N > mid));
            Assert.AreEqual(1, upper.Count);
            Assert.AreEqual(1, lower.Count);
            var flicker = new List<WaterFieldFalls.Lip> { upper[0], lower[0] };

            var match = new int[1];
            var build = new bool[2];
            WaterFieldFalls.PlanSheets(full, new[] { 0 }, flicker, 1f, 2, match, build);
            Assert.AreEqual(-1, match[0], "unmatched this scan");
            Assert.IsFalse(build[0] || build[1], "the pieces lie on the kept sheet: nothing rebuilt");

            var again = Find(g, cells);
            var build1 = new bool[1];
            WaterFieldFalls.PlanSheets(full, new[] { 1 }, again, 1f, 2, match, build1);
            Assert.AreEqual(0, match[0], "the same fall next scan");
            Assert.IsFalse(build1[0]);

            WaterFieldFalls.PlanSheets(upper, new[] { 0 }, full, 1f, 2, match, build1);
            Assert.AreEqual(-2, match[0], "a fall that grew past its sheet replaces it");
            Assert.IsTrue(build1[0]);
        }

        // A chute in a tunnel that turns a corner (+x, then +z), its walls solid through the whole scanned band (columns
        // with no open interval at all). The smoothed fall line cuts the inside corner; pushed into open air it must stay
        // out of the wall columns (they are rock, not unknown).
        [Test]
        public void Falls_ChuteRoundACorner_StaysOutOfTheWall()
        {
            int K(int i, int j) => j == 32 && i >= 16 && i <= 25 ? i - 16 : i == 25 && j > 32 && j <= 42 ? 9 + (j - 32) : -1;
            var g = Heights((i, j) =>
            {
                if (j == 32 && i >= 2 && i < 16) return 50f;
                if (i == 25 && j >= 43 && j <= 48) return 4f;
                int k = K(i, j);
                return k < 0 ? 1000f : ChuteY(k);
            });
            var cells = new List<WaterFieldFalls.LipCell>();
            for (int k = 0; k <= 18; k += 2)
            {
                if (k <= 8) cells.Add(Rec(g, 16 + k, 32, ChuteY(k), 0, 0.05f));
                else cells.Add(Rec(g, 25, 32 + k - 9, ChuteY(k), 2, 0.05f));
            }
            var lips = Find(g, cells);
            Assert.AreEqual(1, lips.Count, "one fall round the corner");
            var f = lips[0];
            Assert.AreEqual(10, f.steps);
            Assert.IsNotNull(f.spine);
            for (int k = 1; k < f.spine.Length; k++)
                Assert.IsTrue(InOpenAir(g, f.spine[k]), $"point {k} {f.spine[k]} is in the wall or under water");
        }

        // Regression: F9's list (CaveLab.FindSites) holds real falls only. Terrace flows carry an empty default fall at
        // the world origin, which was the first waterfall site (distance 0): F9 went to (0, 0, 0) with no fall there.
        // A drop under 1.5 m (WaterFieldFalls.minDrop) draws no sheet and is left out too.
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
                Assert.GreaterOrEqual(s.fall.top.y - s.fall.bottom.y, 1.5f, $"a fall under minDrop (no sheet) at {s.fall.top}");
            }
        }

        // ------------------------------------------------------------------ GPU (the sim makes the staircase itself)

        // A channel at y = 50 (closed at x < 2) runs into a stepped chute (cells alternately 1 m and 3 m lower, 63 degrees on average, as
        // the field sees CaveNetwork's chutes) down to a plunge pool at x 36..46 under a rim at y = 10; walls at 55.
        class SteppedChuteField : DensityField
        {
            public bool uniform;   // a ramp 2 m lower every cell instead (63 degrees, every cell after the first fed)
            public float SurfaceY(float x, float z)
            {
                bool lane = Mathf.Abs(z - 32f) < 1.5f, pool = x >= 36f && x < 46f && Mathf.Abs(z - 32f) < 5f;
                if (pool) return 4f;
                if (x >= 36f) return 10f;
                if (!lane) return 55f;
                if (x < 2f) return 55f;    // the channel's head is closed: its water goes down the chute, not off the window
                if (x < 16f) return 50f;
                int k = Mathf.FloorToInt(x - 16f);
                return uniform ? 48f - 2f * k : ChuteY(k);
            }
            public override float Sample(Vector3 p, float filterWidth) => SurfaceY(p.x, p.z) - p.y;
            protected override void OnValidate() { }
        }

        // A spring at the cave rate (CaveLab.caveSpringRate) at the channel's head: the field's water runs down the chute
        // and FindLips draws one fall over most of its 40 m (it was a sheet per 3 m step).
        // The chute fixture on the GPU: built, its pool filled, a spring at the channel's head, 60 s of water.
        WaterField ChuteHost(bool uniform, out GameObject go)
        {
            var f = ScriptableObject.CreateInstance<SteppedChuteField>();
            f.uniform = uniform;
            _made.Add(f);
            go = new GameObject("WaterFieldCaveFallTest");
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
            return w;
        }

        WaterFieldFalls FallsOn(GameObject go)
        {
            var falls = go.AddComponent<WaterFieldFalls>();
            falls.lipsShader = AssetDatabase.LoadAssetAtPath<ComputeShader>(WaterFieldFalls.LipsPath);
            Assert.IsNotNull(falls.lipsShader, WaterFieldFalls.LipsPath);
            return falls;
        }

        [Test, Category("GPU"), Timeout(300000)]
        public void Falls_SteppedChute_OneSheetToThePool()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            ChuteHost(false, out var go);
            var falls = FallsOn(go);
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

        // Regression (fix round 2): fed steps and true lips have separate rooms in the scan's record buffer, so a face
        // full of fed steps never pushes a lip out. On the uniform ramp (one lip, the rest fed) with room for only 4 fed
        // steps, the fed steps overflow (reported), the lip is kept and still falls; with the full room the fall runs
        // down the whole ramp.
        [Test, Category("GPU"), Timeout(300000)]
        public void Falls_FedStepsOverflow_KeepEveryLip()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("no compute shader support");
            ChuteHost(true, out var go);
            var falls = FallsOn(go);
            falls.ScanNow();
            Assert.AreEqual(0, falls.FedDropped);
            float full = 0f;
            foreach (var l in falls.Lips) full = Mathf.Max(full, l.drop);
            Assert.Greater(full, 0.8f * (50f - 10f), "the fall follows its fed steps down the ramp");

            falls.SetCapacity(WaterFieldFalls.Capacity, 4);
            LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex(@"\[WaterFieldFalls\] scan overflow"));
            falls.ScanNow();
            Assert.Greater(falls.FedDropped, 0, "the fed steps overflowed their room");
            Assert.AreEqual(0, falls.LipsDropped, "no lip was dropped");
            bool top = false;
            foreach (var l in falls.Lips) top |= Mathf.Abs(l.lip.y - 50f) < 0.6f && l.lip.x > 14f && l.lip.x < 18f;
            Assert.IsTrue(top, "the ramp's lip survived the overflow");
        }
    }
}
