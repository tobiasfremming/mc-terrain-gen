using System;
using NUnit.Framework;
using UnityEngine;

// The bed read again after digging (GemsRebed) near an edge, where the nearest water lies far below the ground that is dug.
public class GemsRebedTests
{
    const int kN = 96; const float kCell = 0.3125f, kTop = 9f, kLow = 0.5f, kPool = 2.6f;
    // High land north of z = 15, a deep pool south of it.
    static float Land(float z) => z > 15f ? kTop : kLow;
    static float Read(Func<Vector3, float> density, Bounds hole, Vector2 at)
    {
        var ground = new float[kN * kN]; var depth = new float[kN * kN];
        for (int q = 0; q < kN * kN; q++) { ground[q] = Land((q / kN) * kCell); depth[q] = Mathf.Max(0f, kPool - ground[q]); }
        int x0 = Mathf.FloorToInt(hole.min.x / kCell), z0 = Mathf.FloorToInt(hole.min.z / kCell), w = Mathf.CeilToInt(hole.size.x / kCell) + 1, h = Mathf.CeilToInt(hole.size.z / kCell) + 1;
        var re = new GemsRebed(ground, depth, kN, x0, z0, w, h, 12, Vector2.zero, kCell, hole); re.Read(density);
        return re.floor[(Mathf.RoundToInt(at.y / kCell) - z0) * w + Mathf.RoundToInt(at.x / kCell) - x0];
    }

    [Test] public void A_canal_at_the_edge_of_a_cliff_is_dug_though_the_nearest_water_is_below_it()
    {
        float Rock(Vector3 p) => (Mathf.Abs(p.x - 15f) < 1f && p.z > 15f ? 8f : Land(p.z)) - p.y;
        var hole = new Bounds(new Vector3(15f, 8.7f, 17f), new Vector3(4f, 2.6f, 4f));
        Assert.AreEqual(8f, Read(Rock, hole, new Vector2(15f, 16f)), 0.03f, "at the edge"); Assert.AreEqual(8f, Read(Rock, hole, new Vector2(15f, 18f)), 0.03f, "behind it"); Assert.AreEqual(kTop, Read(Rock, hole, new Vector2(16.6f, 16f)), 0.03f, "beside it");
    }

    [Test] public void What_is_built_up_at_the_edge_of_a_cliff_raises_the_bed()
    {
        float Rock(Vector3 p) => (Mathf.Abs(p.x - 15f) < 1f && p.z > 15f ? 10f : Land(p.z)) - p.y;
        Assert.AreEqual(10f, Read(Rock, new Bounds(new Vector3(15f, 9.5f, 17f), new Vector3(4f, 2.6f, 4f)), new Vector2(15f, 16f)), 0.15f);
    }

    [Test] public void A_tunnel_on_the_storey_of_the_water_comes_before_the_land_over_it()
    {
        float Rock(Vector3 p) => p.z > 15f && Mathf.Abs(p.x - 15f) < 1f && p.y > 1.5f && p.y < 4f ? -1f : Land(p.z) - p.y;
        Assert.AreEqual(1.5f, Read(Rock, new Bounds(new Vector3(15f, 2.7f, 17f), new Vector3(4f, 3.6f, 4f)), new Vector2(15f, 16f)), 0.1f);
    }

    // A cave with water in it under the high land (z 15..20), and a canal over it that has water further back.
    static float Over(bool shaft, bool joined)
    {
        const float roof = 6f; var ground = new float[kN * kN]; var depth = new float[kN * kN];
        for (int q = 0; q < kN * kN; q++)
        {
            float x = (q % kN) * kCell, z = (q / kN) * kCell; bool cave = z > 15f && z < 20f, canal = Mathf.Abs(x - 15f) < 1f && z >= (joined ? 20f : 24f);
            ground[q] = z <= 20f ? kLow : canal ? 8f : kTop; depth[q] = z <= 20f ? kPool - kLow : canal ? 0.3f : 0f;
        }
        float Rock(Vector3 p) { bool c = Mathf.Abs(p.x - 15f) < 1f; if (p.z > 15f && p.z < 20f && p.y < roof) return kLow - p.y; if (shaft && c && Mathf.Abs(p.z - 18f) < 1f) return kLow - p.y; return (c && p.z > 16f ? 8f : Land(p.z)) - p.y; }
        var hole = new Bounds(new Vector3(15f, 8.8f, 18f), new Vector3(4f, 2.8f, 3.6f)); int x0 = 42, z0 = 52, w = 13, h = 14; var re = new GemsRebed(ground, depth, kN, x0, z0, w, h, 12, Vector2.zero, kCell, hole); re.Read(Rock);
        int k = (Mathf.RoundToInt(18f / kCell) - z0) * w + Mathf.RoundToInt(15f / kCell) - x0; s_upper = re.upper[k]; s_roof = re.roof[k]; return re.floor[k];
    }
    static float s_upper, s_roof;
    [Test] public void A_canal_with_water_over_a_cave_and_the_cave_have_a_bed_each() { Assert.AreEqual(kLow, Over(false, true), 0.1f, "the cave"); Assert.AreEqual(8f, s_upper, 0.03f, "the canal"); Assert.AreEqual(6f, s_roof, 0.2f, "the rock between"); }
    [Test] public void A_hole_over_a_cave_that_no_water_can_reach_leaves_the_cave_its_bed() { Assert.AreEqual(kLow, Over(false, false), 0.1f); }
    [Test] public void Dug_through_into_the_cave_the_water_falls_in() { Assert.AreEqual(kLow, Over(true, true), 0.1f); }
}
