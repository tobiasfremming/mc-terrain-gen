using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // Bowls: h(x, z) = 0.02 * r^2 - 5 around each centre (x offsets), the ground is the lowest; density h - y
    // (positive = solid below the ground).
    public class WaterBowlField : DensityField
    {
        public float[] centresX = { 0f };
        public float H(float x, float z)
        {
            float h = float.MaxValue;
            foreach (float cx in centresX) h = Mathf.Min(h, 0.02f * ((x - cx) * (x - cx) + z * z) - 5f);
            return h;
        }
        public override float Sample(Vector3 p, float filterWidth) => H(p.x, p.z) - p.y;
        protected override void OnValidate() { }
    }

    // A plane rising along +x: h = 0.1 x - 2.
    public class WaterSlopeField : DensityField
    {
        public override float Sample(Vector3 p, float filterWidth) => 0.1f * p.x - 2f - p.y;
        protected override void OnValidate() { }
    }

    // A crater: the bowl h = 0.02 r^2 - 5 up to a flat rim plateau at h = 3 (r >= 20 m), with a notch cut along
    // +x (z = 0): 2 m deep across the rim, so the basin spills at h = 1 through the notch.
    public class WaterNotchedBowlField : DensityField
    {
        public float H(float x, float z)
        {
            float t = Mathf.Clamp01((x - 10f) / 5f);
            float notch = 2f * t * t * (3f - 2f * t) * Mathf.Exp(-z * z / 4f);
            return Mathf.Min(0.02f * (x * x + z * z) - 5f, 3f) - notch;
        }
        public override float Sample(Vector3 p, float filterWidth) => H(p.x, p.z) - p.y;
        protected override void OnValidate() { }
    }

    public class WaterFloodTests
    {
        static WaterBodyDesc Body(float x, float level, float radius) => new WaterBodyDesc
        {
            centre = new Vector3(x, level - 3f, 0f), up = Vector3.up, radii = new Vector2(radius, radius), level = level,
        };

        static Vector3 CellCentre(WaterFootprint f, int x, int y) =>
            f.origin + f.tangent * ((x + 0.5f) * f.cellSize) + f.bitangent * ((y + 0.5f) * f.cellSize);

        [Test]
        public void Fill_Bowl_WetMatchesAnalyticDisc()
        {
            var field = ScriptableObject.CreateInstance<WaterBowlField>();
            try
            {
                var f = WaterFlood.Fill(field, Body(0f, -2f, 10f), 0.75f, 30f);
                Assert.That(f.leaked, Is.False);
                Assert.That(f.wetCount, Is.GreaterThan(0));
                int mismatches = 0;
                for (int y = 0; y < f.height; y++)
                    for (int x = 0; x < f.width; x++)
                    {
                        Vector3 c = CellCentre(f, x, y);
                        bool expected = field.H(c.x, c.z) < -2.05f;
                        if (expected == f.Wet(x, y)) continue;
                        // allowed only on the rim: within one cell of the analytic edge (r ~ 12.1 m)
                        float r = new Vector2(c.x, c.z).magnitude;
                        float rim = Mathf.Sqrt(2.95f / 0.02f);
                        Assert.That(Mathf.Abs(r - rim), Is.LessThan(f.cellSize * 1.5f), $"cell {x},{y} (r {r:F2}) off the rim");
                        mismatches++;
                    }
                Assert.That(mismatches, Is.LessThan(f.wetCount / 20 + 1), "rim mismatches");
                Assert.That(f.Contains(new Vector3(0f, -2f, 0f)), Is.True);
                Assert.That(f.Contains(new Vector3(20f, -2f, 0f)), Is.False);
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void Fill_TwoBasins_OnlySeedBasinIsWet()
        {
            var field = ScriptableObject.CreateInstance<WaterBowlField>();
            field.centresX = new[] { -20f, 20f };   // the ridge between them, at x = 0, is h = 3 > the level
            try
            {
                var f = WaterFlood.Fill(field, Body(-20f, -2f, 10f), 0.75f, 60f);
                Assert.That(f.leaked, Is.False);
                Assert.That(f.wetCount, Is.GreaterThan(0));
                int second = 0, secondOpen = 0;
                for (int y = 0; y < f.height; y++)
                    for (int x = 0; x < f.width; x++)
                    {
                        Vector3 c = CellCentre(f, x, y);
                        if (c.x <= 0f) continue;
                        if (field.H(c.x, c.z) < -2.05f) secondOpen++;
                        if (f.Wet(x, y)) second++;
                    }
                Assert.That(secondOpen, Is.GreaterThan(0), "the grid must reach the second basin");
                Assert.That(second, Is.EqualTo(0));
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void Fill_OpenSlope_Leaks()
        {
            var field = ScriptableObject.CreateInstance<WaterSlopeField>();
            try
            {
                var f = WaterFlood.Fill(field, Body(0f, 0f, 5f), 0.75f, 15f);
                Assert.That(f.leaked, Is.True);
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void Fill_IsDeterministic()
        {
            var field = ScriptableObject.CreateInstance<WaterBowlField>();
            try
            {
                var a = WaterFlood.Fill(field, Body(0f, -2f, 10f), 0.75f, 30f);
                var b = WaterFlood.Fill(field, Body(0f, -2f, 10f), 0.75f, 30f);
                Assert.That(b.wet, Is.EqualTo(a.wet));
                Assert.That(b.boundsMin, Is.EqualTo(a.boundsMin));
                Assert.That(b.boundsMax, Is.EqualTo(a.boundsMax));
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void SpillSearch_NotchedBowl_LevelJustUnderNotch()
        {
            var field = ScriptableObject.CreateInstance<WaterNotchedBowlField>();
            try
            {
                // asked for 10 m of water: the notch (rim h = 1) caps it at spill - SpillMargin
                bool ok = WaterLab.TryFillBasin(field, new Vector3(0f, -5f, 0f), new Vector2(13f, 13f), 10f, 1f,
                                                WaterLab.SearchCellSize, WaterFlood.DefaultCellSize, 40f, out var basin);
                Assert.That(ok, Is.True);
                Assert.That(basin.footprint.leaked, Is.False);
                Assert.That(basin.footprint.wetCount, Is.GreaterThan(0));
                Assert.That(basin.spill, Is.InRange(1f, 1.15f), "spills through the notch (h = 1, probe 5 cm under the level)");
                Assert.That(basin.level, Is.LessThan(1f), "just under the notch");
                Assert.That(basin.level, Is.GreaterThan(0.8f), "...not far under it");

                // the spawn: never below the level. Away from the notch (-x) a real shore; along the notch (+x) the
                // ground never rises 0.3 m above the level, so the spawn is raised.
                Assert.That(WaterLab.FindShore(field, basin.footprint, basin.level, Vector3.left, out Vector3 shore, out bool raised), Is.True);
                Assert.That(raised, Is.False);
                Assert.That(shore.y, Is.GreaterThanOrEqualTo(basin.level + WaterLab.ShoreClearance));
                Assert.That(WaterLab.FindShore(field, basin.footprint, basin.level, Vector3.right, out Vector3 notch, out bool raisedNotch), Is.True);
                Assert.That(raisedNotch, Is.True);
                Assert.That(Mathf.Max(notch.y, basin.level) + WaterLab.RaisedSpawnHeight, Is.GreaterThan(basin.level));
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void FootprintMesh_CoversWetCellsDilated()
        {
            const float cs = 0.5f;
            var f = new WaterFootprint
            {
                centre = Vector3.zero, up = Vector3.up, tangent = Vector3.right, bitangent = Vector3.forward,
                cellSize = cs, width = 7, height = 7, wet = new bool[49], origin = new Vector3(-3.5f * cs, 0f, -3.5f * cs),
            };
            for (int y = 2; y <= 4; y++)
                for (int x = 2; x <= 4; x++) { f.wet[y * 7 + x] = true; f.wetCount++; }

            var mesh = WaterSystem.BuildFootprintMesh(f);
            try
            {
                Assert.That(mesh.vertexCount, Is.EqualTo(20), "5 x 5 cells after dilation: one quad per row run (5 runs)");
                Assert.That(mesh.triangles.Length, Is.EqualTo(5 * 6));
                Assert.That(mesh.bounds.size.x, Is.EqualTo(5f * cs).Within(1e-4f));
                Assert.That(mesh.bounds.size.z, Is.EqualTo(5f * cs).Within(1e-4f));
                Assert.That(mesh.bounds.center.x, Is.EqualTo(0f).Within(1e-4f));
                foreach (var uv in mesh.uv) Assert.That(uv.x, Is.EqualTo(0f), "not leaked: no rim fade");
            }
            finally { Object.DestroyImmediate(mesh); }
        }
    
        // A great lake's footprint (a 301 x 301 grid, a disc of ~70 000 wet cells): the mesh is a few quads per row,
        // so its upload is small whatever the lake's size.
        [Test]
        public void FootprintMesh_BigLake_IsSmall()
        {
            int n = 301;
            var f = new WaterFootprint
            {
                centre = Vector3.zero, up = Vector3.up, tangent = Vector3.right, bitangent = Vector3.forward,
                cellSize = 1f, width = n, height = n, wet = new bool[n * n], origin = new Vector3(-0.5f * n, 0f, -0.5f * n),
            };
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float dx = x - 150, dy = y - 150;
                    if (dx * dx + dy * dy < 148f * 148f) { f.wet[y * n + x] = true; f.wetCount++; }
                }
            var mesh = WaterSystem.BuildFootprintMesh(f);
            try
            {
                Assert.Less(mesh.vertexCount, 4 * n + 8, "one quad per row");
                Assert.That(mesh.bounds.size.x, Is.EqualTo(299f).Within(2f));
            }
            finally { Object.DestroyImmediate(mesh); }
        }
    }
}
