using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The bowl h = 0.02 r^2 - 5 with a narrow trench (|z| < 0.2) from x = 10 falling away outward, past x = 15 and on:
    // invisible to a 1 m grid (cell centres at z = +-0.5), seen by a 0.5 m fill (centres at z = 0).
    public class WaterTrenchBowlField : DensityField
    {
        public float H(float x, float z)
        {
            float h = 0.02f * (x * x + z * z) - 5f;
            if (Mathf.Abs(z) < 0.2f && x > 10f) h = Mathf.Min(h, -1.5f - 0.5f * (x - 10f));
            return h;
        }
        public override float Sample(Vector3 p, float filterWidth) => H(p.x, p.z) - p.y;
        protected override void OnValidate() { }
    }

    // The bowl h = 0.02 r^2 - 5 in the frame of a tilted `up` (WaterSystem.TangentFrame): r and h are measured in
    // that frame, so its water level is a plane perpendicular to `up`.
    public class WaterTiltedBowlField : DensityField
    {
        public Vector3 up = new Vector3(0.3f, 1f, 0.2f).normalized;
        public override float Sample(Vector3 p, float filterWidth)
        {
            WaterSystem.TangentFrame(up, out Vector3 t, out Vector3 b);
            float u = Vector3.Dot(p, t), v = Vector3.Dot(p, b);
            return 0.02f * (u * u + v * v) - 5f - Vector3.Dot(p, up);
        }
        protected override void OnValidate() { }
    }

    // Poured water (Task 12d): fill - spill - merge on the analytic bowls of WaterFloodTests
    // (h = 0.02 r^2 - 5 around each centre; two bowls at x = 0 and 30 meet in a ridge at x = 15).
    public class WaterPourTests
    {
        static PourSettings Settings(Vector3 centre, float size, float cell)
        {
            var s = PourSettings.Default(centre);
            s.size = size;
            s.cellSize = cell;
            s.fineCellSize = 0.5f;
            s.scanBottom = -10f;
            s.scanTop = 30f;
            return s;
        }

        static PourResult Pour(DensityField field, Vector3 centre, float size, Vector3 at, double volume, float cell = 0.5f) =>
            WaterPour.Run(field, Settings(centre, size, cell), new[] { new PourSource { position = at, volume = volume } });

        // The largest |x| and |z| of the footprint's wet cell centres.
        static Vector2 WetExtent(WaterFootprint f)
        {
            Vector2 m = Vector2.zero;
            for (int y = 0; y < f.height; y++)
                for (int x = 0; x < f.width; x++)
                {
                    if (!f.Wet(x, y)) continue;
                    Vector3 p = f.origin + f.tangent * ((x + 0.5f) * f.cellSize) + f.bitangent * ((y + 0.5f) * f.cellSize);
                    m = Vector2.Max(m, new Vector2(Mathf.Abs(p.x), Mathf.Abs(p.z)));
                }
            return m;
        }

        static WaterBowlField TwoBowls()
        {
            var f = ScriptableObject.CreateInstance<WaterBowlField>();
            f.centresX = new[] { 0f, 30f };
            return f;
        }

        [Test]
        public void Pour_SingleBowl_VolumeGivesLevel()
        {
            var field = ScriptableObject.CreateInstance<WaterBowlField>();
            try
            {
                // level -2 is 3 m of water: the paraboloid holds pi d^2 / (2 * 0.02) = 25 pi d^2
                var r = Pour(field, Vector3.zero, 60f, new Vector3(8f, 0f, 3f), 25.0 * Mathf.PI * 9.0);
                Assert.That(r.lakes.Count, Is.EqualTo(1));
                var lake = r.lakes[0];
                Assert.That(lake.poolLevel, Is.EqualTo(-2f).Within(0.02f));
                Assert.That(lake.full, Is.False);
                Assert.That(r.drained, Is.EqualTo(0).Within(1e-6));
                Assert.That(lake.footprint, Is.Not.Null);
                Assert.That(lake.footprint.leaked, Is.False);
                Assert.That(lake.footprint.Contains(new Vector3(0f, -2f, 0f)), Is.True);
                Assert.That(lake.footprint.Contains(new Vector3(13f, -2f, 0f)), Is.False);   // the shore is at r = 12.2
                // the run-off from the pour point down to the lake
                Assert.That(r.spills.Exists(p => p.fromLake == -1 && p.toLake == 0), Is.True);
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void Pour_Overflow_SpillsToNextBasin()
        {
            var field = TwoBowls();
            try
            {
                // the first bowl holds ~1500 m^3 up to the ridge (~ -0.6 on the 0.5 m grid); the rest runs over
                var r = Pour(field, new Vector3(15f, 0f, 0f), 80f, new Vector3(-5f, 0f, 0f), 2500.0);
                Assert.That(r.lakes.Count, Is.EqualTo(2));
                PouredLake a = r.lakes[0].pit.x < 15f ? r.lakes[0] : r.lakes[1];
                PouredLake b = a == r.lakes[0] ? r.lakes[1] : r.lakes[0];
                Assert.That(a.full, Is.True);
                Assert.That(a.poolLevel, Is.EqualTo(-0.5f).Within(0.2f), "first bowl full to the ridge");
                Assert.That(b.full, Is.False);
                Assert.That(b.poolLevel, Is.LessThan(a.poolLevel - 0.5f));
                Assert.That(b.volume, Is.EqualTo(2500.0 - a.volume).Within(1.0), "the second bowl gets the excess");
                Assert.That(r.held, Is.EqualTo(2500.0).Within(1.0));

                var path = r.spills.Find(p => p.fromLake == a.Index && p.toLake == b.Index);
                Assert.That(path, Is.Not.Null, "a spill path joins the lakes");
                Assert.That(path.points[0].x, Is.EqualTo(15f).Within(1f), "it starts on the ridge");
                Assert.That(Vector2.Distance(new Vector2(path.points[path.points.Count - 1].x, path.points[path.points.Count - 1].z),
                                             new Vector2(b.pit.x, b.pit.z)), Is.LessThan(2f), "it ends at the second pit");

                // the full lake is drawn under its spill level and its fine fill stays in its bowl
                Assert.That(a.level, Is.LessThan(a.poolLevel));
                Assert.That(a.footprint, Is.Not.Null);
                Assert.That(a.footprint.leaked, Is.False);
                Assert.That(a.footprint.Contains(new Vector3(30f, 0f, 0f)), Is.False);
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void Pour_Merge_TwoBasinsOneLevel()
        {
            var field = TwoBowls();
            try
            {
                // both bowls full to the ridge is ~3000 m^3: 4500 drowns the ridge
                var r = Pour(field, new Vector3(15f, 0f, 0f), 80f, new Vector3(-5f, 0f, 0f), 4500.0);
                Assert.That(r.lakes.Count, Is.EqualTo(1), "one lake");
                var lake = r.lakes[0];
                Assert.That(lake.poolLevel, Is.GreaterThan(-0.5f), "above the ridge");
                Assert.That(lake.volume, Is.EqualTo(4500.0).Within(1.0));
                Assert.That(lake.footprint, Is.Not.Null);
                Assert.That(lake.footprint.Contains(new Vector3(0f, 0f, 0f)) && lake.footprint.Contains(new Vector3(30f, 0f, 0f)), Is.True,
                            "one surface over both bowls");
                Assert.That(lake.footprint.Contains(new Vector3(15f, 0f, 0f)), Is.True, "over the ridge");
                Assert.That(r.spills.Exists(p => p.fromLake >= 0), Is.False, "the spill between them is under water");
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void Pour_Drains_AtEdge()
        {
            var field = ScriptableObject.CreateInstance<WaterBowlField>();
            try
            {
                // a 30 m grid cuts the bowl at r = 15 (h = -0.5): what it cannot hold leaves the grid
                var r = Pour(field, Vector3.zero, 30f, new Vector3(3f, 0f, 0f), 5000.0);
                Assert.That(r.lakes.Count, Is.EqualTo(1));
                var lake = r.lakes[0];
                Assert.That(lake.drained, Is.True);
                Assert.That(lake.poolLevel, Is.EqualTo(-0.5f).Within(0.2f));
                Assert.That(r.drained, Is.GreaterThan(3000.0));
                Assert.That(r.held + r.drained, Is.EqualTo(5000.0).Within(1.0), "outflow recorded");
                Assert.That(r.spills.Exists(p => p.fromLake == lake.Index && p.toLake == SpillPath.OffGrid), Is.True, "a path off the grid");
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void Pour_TiltedUp_LevelAlongUp()
        {
            var field = ScriptableObject.CreateInstance<WaterTiltedBowlField>();
            try
            {
                var s = Settings(Vector3.zero, 60f, 0.5f);
                s.up = field.up;
                var r = WaterPour.Run(field, s, new[] { new PourSource { position = new Vector3(8f, 0f, 3f), volume = 25.0 * Mathf.PI * 9.0 } });
                Assert.That(r.lakes.Count, Is.EqualTo(1));
                var lake = r.lakes[0];
                Assert.That(lake.poolLevel, Is.EqualTo(-2f).Within(0.02f), "level along the tilted up");
                Assert.That(Vector3.Angle(lake.up, field.up), Is.LessThan(0.01f));
                Assert.That(Vector3.Angle(lake.ToDesc(null).up, field.up), Is.LessThan(0.01f), "the body is registered with that up");
                Assert.That(lake.footprint, Is.Not.Null);
                Assert.That(lake.footprint.leaked, Is.False);
                Assert.That(Vector3.Angle(lake.footprint.up, field.up), Is.LessThan(0.01f));
                Assert.That(lake.footprint.Contains(field.up * -2f), Is.True, "the bowl's axis is wet");
                WaterSystem.TangentFrame(field.up, out Vector3 t, out _);
                Assert.That(lake.footprint.Contains(t * 13f), Is.False, "the shore is at r = 12.2 in the tilted frame");
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void Pour_DrainedLake_DrawnWaterStaysOnGrid()
        {
            var field = ScriptableObject.CreateInstance<WaterTrenchBowlField>();
            try
            {
                // the 30 m grid (1 m cells) cuts the bowl: it drains at ~ -0.79 and is drawn at -0.94, where the fine
                // fill would run down the trench past the grid edge; it is lowered until it stays on the grid
                var r = Pour(field, Vector3.zero, 30f, new Vector3(3f, 0f, 3f), 5000.0, 1f);
                var lake = r.lakes[0];
                Assert.That(lake.drained, Is.True);
                Assert.That(lake.poolLevel, Is.EqualTo(-0.79f).Within(0.1f));
                Assert.That(lake.footprint, Is.Not.Null);
                Vector2 ext = WetExtent(lake.footprint);
                Assert.That(Mathf.Max(ext.x, ext.y), Is.LessThanOrEqualTo(15f + 2f), "no drawn water more than 2 cells past the grid");
                Assert.That(lake.footprint.Contains(new Vector3(16f, 0f, 0f)), Is.False, "not down the trench");
                Assert.That(lake.level, Is.LessThan(-2f), "lowered under the trench's lip (~ -2.3)");
                Assert.That(lake.level, Is.GreaterThan(-2.6f));
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void Pour_NotchedPlateau_EscapeLowersLevel()
        {
            var field = ScriptableObject.CreateInstance<WaterNotchedBowlField>();
            try
            {
                // a 2 m grid straddles the notch (centres at z = +-1, floor ~1.44; the true notch is 1 at z = 0): the
                // pour fills the crater to the grid's notch level, the overflow crosses the flat channel off the grid,
                // and the drawn level drops to the real notch
                var r = Pour(field, Vector3.zero, 60f, new Vector3(-5f, 0f, 0f), 5000.0, 2f);
                var lake = r.Largest(1f);
                Assert.That(lake, Is.Not.Null);
                Assert.That(lake.full, Is.True);
                Assert.That(lake.poolLevel, Is.GreaterThan(1.1f), "the coarse grid reads the notch high");
                Assert.That(lake.level, Is.LessThanOrEqualTo(1.05f), "drawn at the real notch");
                Assert.That(lake.level, Is.GreaterThan(0.5f));
                Assert.That(lake.footprint, Is.Not.Null);
                Assert.That(lake.footprint.Contains(new Vector3(25f, 0f, 0f)), Is.False, "the channel stays dry");
                Assert.That(r.drained, Is.GreaterThan(0.0));
                Assert.That(r.held + r.drained, Is.EqualTo(5000.0).Within(1.0));
                Assert.That(r.spills.Exists(p => p.fromLake == lake.Index && p.toLake == SpillPath.OffGrid), Is.True, "out through the notch");
            }
            finally { Object.DestroyImmediate(field); }
        }

        [Test]
        public void Pour_Deterministic()
        {
            var field = TwoBowls();
            try
            {
                var a = Pour(field, new Vector3(15f, 0f, 0f), 80f, new Vector3(-5f, 0f, 2f), 2500.0);
                var b = Pour(field, new Vector3(15f, 0f, 0f), 80f, new Vector3(-5f, 0f, 2f), 2500.0);
                Assert.That(b.lakes.Count, Is.EqualTo(a.lakes.Count));
                for (int i = 0; i < a.lakes.Count; i++)
                {
                    Assert.That(b.lakes[i].poolLevel, Is.EqualTo(a.lakes[i].poolLevel));
                    Assert.That(b.lakes[i].level, Is.EqualTo(a.lakes[i].level));
                    Assert.That(b.lakes[i].volume, Is.EqualTo(a.lakes[i].volume));
                    Assert.That(b.lakes[i].pit, Is.EqualTo(a.lakes[i].pit));
                    Assert.That(b.lakes[i].footprint.wetCount, Is.EqualTo(a.lakes[i].footprint.wetCount));
                }
                Assert.That(b.spills.Count, Is.EqualTo(a.spills.Count));
                for (int i = 0; i < a.spills.Count; i++)
                    Assert.That(b.spills[i].points, Is.EqualTo(a.spills[i].points));
            }
            finally { Object.DestroyImmediate(field); }
        }
    }
}
