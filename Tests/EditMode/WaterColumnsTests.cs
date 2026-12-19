using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    public class WaterColumnsTests
    {
        const float Step = 0.5f;

        // Samples a 1-D density function (positive = solid) over y in [yBottom, yTop].
        static float[] Column(System.Func<float, float> density, float yBottom, float yTop)
        {
            int n = Mathf.CeilToInt((yTop - yBottom) / Step) + 1;
            var c = new float[n];
            for (int k = 0; k < n; k++) c[k] = density(yBottom + k * Step);
            return c;
        }

        static int Run(float[] col, float yBottom, out float[] fl, out float[] ce, out uint[] fg, out int raw, bool edge = false)
        {
            fl = new float[WaterColumns.Layers]; ce = new float[WaterColumns.Layers]; fg = new uint[WaterColumns.Layers];
            return WaterColumns.Extract(col, 0, col.Length, 0f, yBottom, Step, fl, ce, fg, 0, edge, out raw);
        }

        // Ground solid below `ground`, rock slabs [lo,hi] above it: density = max over solids.
        static System.Func<float, float> Rock(float ground, params float[] slabs)
            => y =>
            {
                float d = ground - y;
                for (int s = 0; s + 1 < slabs.Length; s += 2) d = Mathf.Max(d, Mathf.Min(y - slabs[s], slabs[s + 1] - y));
                return d;
            };

        [Test]
        public void Extract_FlatGround_OneSkyInterval()
        {
            var col = Column(Rock(0f), -10f, 20f);
            int n = Run(col, -10f, out var fl, out var ce, out var fg, out int raw);
            Assert.AreEqual(1, n);
            Assert.AreEqual(0f, fl[0], 1e-3f);
            Assert.AreNotEqual(0u, fg[0] & WaterColumns.FlagSky);
            Assert.AreEqual(0u, fg[0] & WaterColumns.FlagDrain);
        }

        [Test]
        public void Extract_CaveUnderGround_TwoIntervals()
        {
            var col = Column(Rock(0f, 20f, 30f), -10f, 60f);
            int n = Run(col, -10f, out var fl, out var ce, out var fg, out int raw);
            Assert.AreEqual(2, n);
            Assert.AreEqual(0f, fl[0], 1e-3f); Assert.AreEqual(20f, ce[0], 1e-3f);
            Assert.AreEqual(0u, fg[0] & WaterColumns.FlagSky);
            Assert.AreEqual(30f, fl[1], 1e-3f); Assert.AreEqual(1e6f, ce[1]);
            Assert.AreNotEqual(0u, fg[1] & WaterColumns.FlagSky);
        }

        [Test]
        public void Extract_ThinGap_Dropped()
        {
            // 0.8 m air gap between 10 and 10.8 inside rock.
            var col = Column(y => (y > -5f && y < 10f) || (y > 10.8f && y < 20f) ? 1f : (y <= -5f ? 1f : -1f), -10f, 30f);
            int n = Run(col, -10f, out var fl, out var ce, out var fg, out int raw);
            Assert.AreEqual(1, n);
            Assert.Greater(fl[0], 19f);
        }

        // More than Layers intervals: the lowest KeepLow (2) and the topmost Layers - 2 (4) are kept, the middle dropped
        // (2026-12-19: the topmost four of four layers were kept, and a lake in a hall under arches lost its interval;
        // round 2's lowest two and topmost two of four moved the hole to the middle levels; round 3: six layers).
        [Test]
        public void Extract_EightGaps_KeepsLowestTwoAndTopFour_RawCountEight()
        {
            Assert.AreEqual(6, WaterColumns.Layers);
            Assert.AreEqual(2, WaterColumns.KeepLow);
            // Solid with 8 air gaps of 2 m, every 5 m starting at y=0.
            var col = Column(y => (y >= 0f && y < 40f && Mathf.Repeat(y, 5f) < 2f) ? -1f : 1f, -5f, 50f);
            int n = Run(col, -5f, out var fl, out var ce, out var fg, out int raw);
            Assert.AreEqual(6, n);
            Assert.AreEqual(8, raw);
            // of floors at 0, 5, 10, .., 35: 0 and 5 (the lowest two), 20, 25, 30 and 35 (the topmost four), bottom up
            float[] want = { 0f, 5f, 20f, 25f, 30f, 35f };
            for (int l = 0; l < 6; l++)
            {
                Assert.AreEqual(want[l], fl[l], 0.6f, $"slot {l}'s floor");
                Assert.AreEqual(WaterColumns.FlagValid, fg[l], $"slot {l}: valid, no drain, no sky");
            }
        }

        // Six intervals fit: all kept, in order.
        [Test]
        public void Extract_SixGaps_AllKept()
        {
            var col = Column(y => (y >= 0f && y < 30f && Mathf.Repeat(y, 5f) < 2f) ? -1f : 1f, -5f, 40f);
            int n = Run(col, -5f, out var fl, out var ce, out var fg, out int raw);
            Assert.AreEqual(6, n);
            Assert.AreEqual(6, raw);
            for (int l = 0; l < 6; l++) Assert.AreEqual(5f * l, fl[l], 0.6f, $"slot {l}'s floor");
        }

        // The lowest interval open at the scan's bottom is a drain: it is skipped and the two over it are kept.
        [Test]
        public void Extract_NineIntervals_AirAtBottom_SkipsTheDrain()
        {
            // air from the scan's bottom to 2, then 7 gaps at 5, 10, .., 35, sky over 42: 9 intervals
            var col = Column(y => y < 2f || (y >= 5f && y < 40f && Mathf.Repeat(y, 5f) < 2f) || y >= 42f ? -1f : 1f, -5f, 50f);
            int n = Run(col, -5f, out var fl, out var ce, out var fg, out int raw);
            Assert.AreEqual(6, n);
            Assert.AreEqual(9, raw);
            // intervals: drain [-5,2], 5, 10, .., 35, sky 42: kept 5, 10 (the lowest two over the drain), 25, 30, 35, 42
            float[] want = { 5f, 10f, 25f, 30f, 35f, 42f };
            for (int l = 0; l < 6; l++) Assert.AreEqual(want[l], fl[l], 0.6f, $"slot {l}'s floor");
            Assert.AreEqual(0u, fg[0] & WaterColumns.FlagDrain);
            Assert.AreNotEqual(0u, fg[5] & WaterColumns.FlagSky);
        }

        // A Cavernic hall (CavernicMath.HallAir, CaveSettings defaults) under 40 m of rock with a fault rift (a 12 m slot from
        // the surface into the hall's roof) over it and a tunnel 25 m under its water. Of the lake columns (design water 0.3 m
        // under the hall's level) with more than 4 intervals - the ones a 4-layer grid truncates - none loses the water's
        // interval (4 layers, the topmost kept: 163 of 197 lost; the lowest 2 and topmost 2: 4; 6 layers: 0 of 197, and
        // 3 lake columns have more than 6). Offline on the real Extract: .superpowers/sdd/water-look-fixes/lake-fill-report.md,
        // rounds 2 and 3.
        sealed class RiftHallField : DensityField
        {
            public override float Sample(Vector3 p, float fw)
            {
                float x = p.x - 32f, z = p.z - 32f;
                float d = Mathf.Min(CavernicMath.HallAir(x + 100f, p.y, z + 60f, 1f, 30f, 160f, 90f, 110f, 40f, 1.3f), 130f - p.y);
                d = Mathf.Min(d, Mathf.Max(Mathf.Max(Mathf.Abs(x) - 6f, Mathf.Abs(z) - 20f), 10f - p.y));   // the rift
                float ty = p.y + 25f;
                return Mathf.Min(d, Mathf.Sqrt(ty * ty + (z - 8f) * (z - 8f)) - 3f);                        // the tunnel
            }
            protected override void OnValidate() { }
        }

        [Test]
        public void Extract_HallUnderRift_KeepsTheWatersInterval()
        {
            var f = ScriptableObject.CreateInstance<RiftHallField>();
            var g = Built(f, 64, -40f, 140f);
            int lake = 0, kept = 0, over = 0, overLake = 0, lostOver = 0;
            const float y = -0.3f;   // the hall's level is 0
            for (int j = 0; j < g.N; j++)
                for (int i = 0; i < g.N; i++)
                {
                    int c = j * g.N + i;
                    if (g.RawCounts[c] > WaterColumns.Layers) over++;
                    // design water here, in an interval thick enough to keep (air 0.6 m over and under the point)
                    float px = i + 0.5f, pz = j + 0.5f;
                    if (!(f.Sample(new Vector3(px, y, pz), 1f) < 0f && f.Sample(new Vector3(px, y + 0.6f, pz), 1f) < 0f
                          && f.Sample(new Vector3(px, y - 0.6f, pz), 1f) < 0f)) continue;
                    lake++;
                    bool has = false;
                    for (int l = 0; l < WaterColumns.Layers; l++)
                    {
                        int k = g.Index(i, j, l);
                        if ((g.Flags[k] & WaterColumns.FlagValid) != 0 && g.Floor[k] <= y && g.Ceil[k] >= y) { has = true; break; }
                    }
                    if (has) kept++;
                    if (g.RawCounts[c] > 4) { overLake++; if (!has) lostOver++; }
                }
            Object.DestroyImmediate(f);
            Debug.Log($"[WaterColumnsTests] rift hall: {lake} lake columns ({overLake} with > 4 intervals, {lostOver} of them lost the water's interval), the water's interval kept in {kept}; {over} columns with > {WaterColumns.Layers}");
            Assert.Greater(lake, 1000, "the hall holds water in the tile");
            Assert.Greater(overLake, 20, "lake columns with more than 4 intervals: what a 4-layer grid truncated is exercised");
            Assert.AreEqual(0, lostOver, "none of them loses the interval its water lies in");
        }

        [Test]
        public void Extract_AirAtScanBottom_IsDrain()
        {
            var col = Column(y => y < 5f ? -1f : 1f, 0f, 20f);
            int n = Run(col, 0f, out var fl, out var ce, out var fg, out int raw);
            Assert.AreEqual(1, n);
            Assert.AreEqual(0f, fl[0], 1e-3f);
            Assert.AreNotEqual(0u, fg[0] & WaterColumns.FlagDrain);
        }

        static WaterGrid Built(DensityField f, int n, float scanBottom, float scanTop)
        {
            var g = new WaterGrid(new Vector3(0f, scanBottom, 0f), n, 1f, scanTop);
            g.BuildCpu(f, 0, 0, n - 1, n - 1, 2);
            return g;
        }

        [Test]
        public void Link_CliffTop_LinksToLowerGround()
        {
            var f = ScriptableObject.CreateInstance<HalfSlopeField>();
            f.edgeX = 8.5f;
            var g = Built(f, 16, -20f, 20f);
            int top = g.Index(5, 8, 0), slope = g.Index(9, 8, 0);
            Assert.AreEqual(1, g.RawCounts[8 * 16 + 5]);
            Assert.AreEqual(1, g.RawCounts[8 * 16 + 9]);
            uint plusX = g.Links[g.Index(8, 8, 0)] & 255u;
            Assert.AreEqual(0u, plusX); // layer 0 of the neighbour column
            Assert.AreNotEqual(0u, g.Flags[top] & WaterColumns.FlagValid);
            Assert.AreNotEqual(0u, g.Flags[slope] & WaterColumns.FlagValid);
            Object.DestroyImmediate(f);
        }

        // TwoLayerField variant: the roof (rock 20..30) exists only for x < 10.
        class RoofHoleField : DensityField
        {
            public override float Sample(Vector3 p, float filterWidth)
                => Mathf.Max(-p.y, p.x < 10f ? Mathf.Min(p.y - 20f, 30f - p.y) : -1000f);
            protected override void OnValidate() { }
        }

        [Test]
        public void Link_CaveLayer_NotLinkedToSurfaceLayer()
        {
            var f = ScriptableObject.CreateInstance<RoofHoleField>();
            var g = Built(f, 16, -10f, 60f);
            // x=9 column: layer 2 (cave, floor 0) and layer 3 (above roof). Valid layers are packed to the front.
            int cave9 = g.Index(9, 8, 0);
            Assert.AreEqual(0f, g.Floor[cave9], 1e-3f);
            Assert.AreEqual(20f, g.Ceil[cave9], 1e-3f);
            // x=10 has a single open-sky interval floor 0; the cave layer at x=9 links to it (only overlap), and
            // the surface layer at x=9 (floor 30) must link to the same single layer rather than to the cave.
            Assert.AreEqual(1, g.RawCounts[8 * 16 + 10]);
            Assert.AreEqual(2, g.RawCounts[8 * 16 + 9]);
            Assert.AreEqual(0u, g.Links[cave9] & 255u);
            // Cave layer in x=8 links to the cave layer of x=9, not the surface layer.
            uint l8 = g.Links[g.Index(8, 8, 0)] & 255u;
            Assert.AreEqual(0u, l8);
            Assert.AreEqual(0f, g.Floor[g.Index(8, 8, (int)l8)], 1e-3f);
            // Surface layer (floor 30) at x=9: +x goes to the single sky layer at x=10, -x to the surface layer at x=8.
            int surf9 = g.Index(9, 8, 1);
            Assert.AreEqual(30f, g.Floor[surf9], 1e-3f);
            Assert.AreEqual(0u, g.Links[surf9] & 255u);
            uint toX8 = (g.Links[surf9] >> 8) & 255u;
            Assert.AreEqual(1u, toX8);
            Assert.AreEqual(30f, g.Floor[g.Index(8, 8, (int)toX8)], 1e-3f);
            // The cave layer at x=9 links -x to the cave layer at x=8, never the surface one.
            uint caveToX8 = (g.Links[cave9] >> 8) & 255u;
            Assert.AreEqual(0f, g.Floor[g.Index(8, 8, (int)caveToX8)], 1e-3f);
            Object.DestroyImmediate(f);
        }

        [Test]
        public void Grid_CellLayerAt_PicksFloorBelowPoint()
        {
            var f = ScriptableObject.CreateInstance<TwoLayerField>();
            var g = Built(f, 8, -10f, 60f);
            Assert.AreEqual(0, g.CellLayerAt(new Vector3(3.5f, 5f, 3.5f)));   // cave
            Assert.AreEqual(1, g.CellLayerAt(new Vector3(3.5f, 35f, 3.5f)));  // above the roof
            Assert.AreEqual(-1, g.CellLayerAt(new Vector3(30f, 5f, 3.5f)));   // outside
            Assert.AreEqual(-1, g.CellLayerAt(new Vector3(3.5f, -5f, 3.5f))); // inside rock
            Object.DestroyImmediate(f);
        }

        // Hand-built 3x3 grid; (1,1) is the centre. Layers are given as (floor, ceil) pairs.
        static WaterGrid Manual(int i, int j, params float[] fc)
        {
            var g = new WaterGrid(Vector3.zero, 3, 1f, 100f);
            Put(g, i, j, fc);
            return g;
        }
        static void Put(WaterGrid g, int i, int j, params float[] fc)
        {
            for (int l = 0; l * 2 < fc.Length; l++)
            {
                int idx = g.Index(i, j, l);
                g.Floor[idx] = fc[l * 2]; g.Ceil[idx] = fc[l * 2 + 1]; g.Flags[idx] = WaterColumns.FlagValid;
            }
        }
        static uint Dir(WaterGrid g, int i, int j, int l, int d) => (g.Links[g.Index(i, j, l)] >> (d * 8)) & 255u;

        [Test]
        public void Link_StepUp_PrefersHighestFloorWithinStepUp()
        {
            var g = Manual(1, 1, 0f, 10f);
            Put(g, 2, 1, -5f, 10f, 0.8f, 10f, 3f, 10f); // layer 2 is above ours + StepUp; layer 1 is the highest allowed
            WaterColumns.Link(g, 0, 0, 2, 2);
            Assert.AreEqual(1u, Dir(g, 1, 1, 0, 0));
        }

        [Test]
        public void Link_NothingWithinStepUp_FallsBackToLowestOverlapping()
        {
            var g = Manual(1, 1, 0f, 10f);
            Put(g, 0, 1, 4f, 10f, 2f, 10f); // both floors above 0 + StepUp; lowest is layer 1
            WaterColumns.Link(g, 0, 0, 2, 2);
            Assert.AreEqual(1u, Dir(g, 1, 1, 0, 1));
        }

        [Test]
        public void Link_OverlapBelowMinGap_Rejected()
        {
            var g = Manual(1, 1, 0f, 10f);
            // +z: layer 0 [-10, 0.5] overlaps by 0.5 < MinGap and would otherwise win on floor; layer 1 [5,10] must be used.
            Put(g, 1, 2, -10f, 0.5f, 5f, 10f);
            // -z: only a sub-MinGap overlap, so no link.
            Put(g, 1, 0, -10f, 0.5f);
            WaterColumns.Link(g, 0, 0, 2, 2);
            Assert.AreEqual(1u, Dir(g, 1, 1, 0, 2));
            Assert.AreEqual(255u, Dir(g, 1, 1, 0, 3));
        }
    }
}
