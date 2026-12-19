using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // UNRUN (offline-written): spot selection for WaterFieldCaveDrips on hand-built column grids.
    public class WaterFieldCaveDripsTests
    {
        const float Cell = 1f;

        // A flat cave: floor at y 0, roof at `roof`, over an n x n window starting at (-n/2, -n/2). Layer 0 only.
        static WaterGrid Cave(int n, float roof, bool sky = false)
        {
            var g = new WaterGrid(new Vector3(-n / 2, -10f, -n / 2), n, Cell, 50f);
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    int idx = g.Index(i, j, 0);
                    g.Floor[idx] = 0f; g.Ceil[idx] = roof;
                    g.Flags[idx] = WaterColumns.FlagValid | (sky ? WaterColumns.FlagSky : 0u);
                }
            return g;
        }

        static WaterFieldCaveDrips.WaterQuery Dry => (Vector3 p, out bool known, out float s) => { known = true; s = 0f; return false; };
        // Water on the x > 0 half, surface at y 0.5.
        static WaterFieldCaveDrips.WaterQuery HalfWet => (Vector3 p, out bool known, out float s) => { known = true; s = 0.5f; return p.x > 0f; };

        static WaterFieldCaveDrips.Params Dense => new WaterFieldCaveDrips.Params { wetPer1000 = 300, dryPer1000 = 300, minFall = 0.8f, maxFall = 40f };

        [Test]
        public void Select_IsDeterministic_AndIndependentOfWindowOrigin()
        {
            var a = Cave(64, 5f);
            var b = new WaterGrid(a.Origin + new Vector3(10f, 0f, -7f), 64, Cell, 50f);   // the same world, window shifted
            for (int j = 0; j < 64; j++)
                for (int i = 0; i < 64; i++)
                {
                    int idx = b.Index(i, j, 0);
                    b.Floor[idx] = 0f; b.Ceil[idx] = 5f; b.Flags[idx] = WaterColumns.FlagValid;
                }
            var r1 = new WaterFieldCaveDrips.Spot[16]; var r2 = new WaterFieldCaveDrips.Spot[16]; var r3 = new WaterFieldCaveDrips.Spot[16];
            int n1 = WaterFieldCaveDrips.Select(a, Dry, Vector3.zero, 12f, Dense, r1);
            int n2 = WaterFieldCaveDrips.Select(a, Dry, Vector3.zero, 12f, Dense, r2);
            int n3 = WaterFieldCaveDrips.Select(b, Dry, Vector3.zero, 12f, Dense, r3);
            Assert.Greater(n1, 0);
            Assert.AreEqual(n1, n2); Assert.AreEqual(n1, n3);
            for (int k = 0; k < n1; k++)
            {
                Assert.AreEqual(r1[k].id, r2[k].id); Assert.AreEqual(r1[k].top, r2[k].top);
                Assert.AreEqual(r1[k].id, r3[k].id, "same ceiling, same drip, wherever the window sits");
            }
        }

        [Test]
        public void Select_PrefersCeilingsOverWater()
        {
            var g = Cave(64, 5f);
            var r = new WaterFieldCaveDrips.Spot[8];
            // the camera stands over the water; dry spots are all 2+ m away and cost 17x more per m^2, so the cap fills with water ones
            int n = WaterFieldCaveDrips.Select(g, HalfWet, new Vector3(2f, 0f, 0f), 14f, Dense, r);
            Assert.AreEqual(8, n);
            for (int k = 0; k < n; k++) Assert.IsTrue(r[k].wet, "spot " + k + " should be over water");
        }

        [Test]
        public void Select_CountIsCapped_AndSortedByKey()
        {
            var g = Cave(64, 5f);
            var r = new WaterFieldCaveDrips.Spot[5];
            int n = WaterFieldCaveDrips.Select(g, Dry, Vector3.zero, 25f, Dense, r);
            Assert.AreEqual(5, n);
            for (int k = 1; k < n; k++) Assert.LessOrEqual(r[k - 1].key, r[k].key);
        }

        [Test]
        public void Select_NoAirBelow_NoDrip()
        {
            var g = Cave(32, 0.5f);   // roof 0.5 m over the floor: under minFall
            var r = new WaterFieldCaveDrips.Spot[16];
            Assert.AreEqual(0, WaterFieldCaveDrips.Select(g, Dry, Vector3.zero, 12f, Dense, r));
            // water filling to the roof: the fall to the surface is under minFall
            var g2 = Cave(32, 3f);
            WaterFieldCaveDrips.WaterQuery flooded = (Vector3 p, out bool known, out float s) => { known = true; s = 2.8f; return true; };
            Assert.AreEqual(0, WaterFieldCaveDrips.Select(g2, flooded, Vector3.zero, 12f, Dense, r));
        }

        [Test]
        public void Select_OpenSky_NoDrip_AndUnknownWaterSkipped()
        {
            var r = new WaterFieldCaveDrips.Spot[16];
            Assert.AreEqual(0, WaterFieldCaveDrips.Select(Cave(32, 1e6f, sky: true), Dry, Vector3.zero, 12f, Dense, r));
            WaterFieldCaveDrips.WaterQuery unknown = (Vector3 p, out bool known, out float s) => { known = false; s = 0f; return false; };
            Assert.AreEqual(0, WaterFieldCaveDrips.Select(Cave(32, 5f), unknown, Vector3.zero, 12f, Dense, r));
        }

        [Test]
        public void Select_SpotsLieUnderTheRoof_WithinRadius()
        {
            var g = Cave(64, 5f);
            var r = new WaterFieldCaveDrips.Spot[32];
            int n = WaterFieldCaveDrips.Select(g, HalfWet, Vector3.zero, 10f, Dense, r);
            for (int k = 0; k < n; k++)
            {
                Assert.Less(r[k].top.y, 5f); Assert.Greater(r[k].top.y, r[k].landY);
                Assert.LessOrEqual(new Vector2(r[k].top.x, r[k].top.z).magnitude, 10.01f);
                Assert.AreEqual(r[k].wet ? 0.5f : 0f, r[k].landY, 1e-4f);
            }
        }

        // Adds a second layer above layer 0's roof: its floor at roof + gap.
        static void AddAbove(WaterGrid g, float roof, float gap, bool sky)
        {
            for (int k = 0; k < g.N * g.N; k++)
            {
                int idx = k * WaterColumns.Layers + 1;
                g.Floor[idx] = roof + gap; g.Ceil[idx] = sky ? 1e6f : roof + gap + 4f;
                g.Flags[idx] = WaterColumns.FlagValid | (sky ? WaterColumns.FlagSky : 0u);
            }
        }

        [Test]
        public void Select_OutdoorOverhang_NoDrip_EnclosedRoof_Drips()
        {
            var r = new WaterFieldCaveDrips.Spot[256];
            // only spots under the layer-0 roof (y 5) count: an upper layer's own roof (y 10) is a roof in its own right
            System.Func<WaterGrid, int> lower = g =>
            {
                int n = WaterFieldCaveDrips.Select(g, Dry, Vector3.zero, 12f, Dense, r), c = 0;
                for (int k = 0; k < n; k++) if (r[k].top.y < 5.5f) c++;
                return c;
            };
            var shelf = Cave(32, 5f); AddAbove(shelf, 5f, 1f, sky: true);        // thin shelf, sky right above
            Assert.AreEqual(0, lower(shelf));
            var thinCave = Cave(32, 5f); AddAbove(thinCave, 5f, 1f, sky: false); // another cave 1 m above: a thin floor
            Assert.AreEqual(0, lower(thinCave));
            var skyThick = Cave(32, 5f); AddAbove(skyThick, 5f, 5f, sky: true); // 5 m rock under sky: still an overhang
            Assert.AreEqual(0, lower(skyThick));
            var deep = Cave(32, 5f); AddAbove(deep, 5f, 10f, sky: true);        // 10 m of rock
            Assert.Greater(lower(deep), 0);
            var stacked = Cave(32, 5f); AddAbove(stacked, 5f, 4f, sky: false);  // 4 m between caves
            Assert.Greater(lower(stacked), 0);
            Assert.Greater(lower(Cave(32, 5f)), 0, "solid to the top of the scan");
        }

        [Test]
        public void Select_SlopedRoof_SameIdsWhenWindowShifts()
        {
            // roof height depends on the world column, so every ceiling takes a different quantised value
            System.Func<int, int, float> roofAt = (wi, wj) => 4f + 0.037f * wi + 0.021f * wj + 0.013f * wi * wj % 1.7f;
            WaterGrid Make(int ox, int oz)
            {
                var g = new WaterGrid(new Vector3(ox, -10f, oz), 64, Cell, 50f);
                for (int j = 0; j < 64; j++)
                    for (int i = 0; i < 64; i++)
                    {
                        int idx = g.Index(i, j, 0);
                        g.Floor[idx] = 0f; g.Ceil[idx] = roofAt(ox + i, oz + j); g.Flags[idx] = WaterColumns.FlagValid;
                    }
                return g;
            }
            var a = Make(-32, -32); var b = Make(-25, -39);
            var ra = new WaterFieldCaveDrips.Spot[24]; var rb = new WaterFieldCaveDrips.Spot[24];
            int na = WaterFieldCaveDrips.Select(a, Dry, Vector3.zero, 10f, Dense, ra);
            int nb = WaterFieldCaveDrips.Select(b, Dry, Vector3.zero, 10f, Dense, rb);
            Assert.Greater(na, 0); Assert.AreEqual(na, nb);
            for (int k = 0; k < na; k++) Assert.AreEqual(ra[k].id, rb[k].id);
        }
    }
}
