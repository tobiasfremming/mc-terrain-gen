using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
public class GemsBasinTests
{
    const float Level = -95f; static readonly Vector3 Seed = new Vector3(1500f, Level, -700f);
    static void Rows(int n, System.Action<int> Do) { for (int j = 0; j < n; j++) Do(j); }

    // A hall with its floor 1 m over the water: a bowl 12 m wide and 5 m deep in it, a second one beside it, a passage under them and a roof over all.
    static float Rock(Vector3 p)
    {
        float Bowl(float x, float r, float d) { float a = new Vector2(p.x - Seed.x - x, p.z - Seed.z).magnitude / r; return Level + 1f - d * Mathf.Max(1f - a * a, 0f); }
        float floor = Mathf.Min(Bowl(0f, 12f, 6f), Bowl(20f, 6f, 4f)); if (p.y > Level + 15f) return 1f; if (p.y < Level - 12f && p.y > Level - 16f) return -1f; return floor - p.y;
    }
    static GemsBasin Lake(float size = 60f) => new GemsBasin(Rock, Seed, Level, 14f, size, Rows);

    [Test] public void The_bed_is_the_floor_of_its_own_storey()
    {
        var b = Lake(); Assert.AreEqual(Level - 5f, b.Height(new Vector2(Seed.x, Seed.z)), 0.1f); Assert.AreEqual(Level + 1f, b.Height(new Vector2(Seed.x, Seed.z + 20f)), 0.1f);
    }
    [Test] public void Only_the_bowl_in_the_middle_is_filled()
    {
        var b = Lake(); Assert.IsFalse(b.Leaks); Assert.AreEqual(Mathf.PI * 120f, b.Wet * b.step * b.step, 25f);
        var here = b.Still(new Vector2(Seed.x, Seed.z)); Assert.AreEqual(Level, here.level); Assert.IsTrue(here.pond); Assert.Less(b.Still(new Vector2(Seed.x + 20f, Seed.z)).level, Level - 100f);
    }
    [Test] public void A_square_that_is_too_small_is_told() => Assert.IsTrue(Lake(16f).Leaks);
    [Test] public void No_hollow_no_water() => Assert.AreEqual(0, new GemsBasin(p => Level + 1f - p.y, Seed, Level, 14f, 30f, Rows).Wet);
}
}
