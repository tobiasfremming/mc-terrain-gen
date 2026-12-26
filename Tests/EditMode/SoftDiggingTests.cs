using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
// Rock below y = 0 and beyond x = 5: a floor and a wall. Digging as TerrainDigger does it: at the surface you look at, ten small bites a second.
public class SoftDiggingTests
{
    sealed class Room : DensityField { public float steep = 1f; public override float Sample(Vector3 p, float minWavelength = 0f) => steep * Mathf.Max(-p.y, p.x - 5f); }
    static Room Make(float steep) { var f = ScriptableObject.CreateInstance<Room>(); f.steep = steep; return f; }
    static float Hit(TerrainModificationCache c, Room f, Vector3 from, Vector3 way) { for (float t = 0f; t < 12f; t += 0.02f) { var p = from + way * t; if (f.Sample(p) + c.SampleDelta(p) > 0f) return t; } return 12f; }
    static void Hold(TerrainModificationCache c, Room f, Vector3 from, Vector3 way, float seconds, float speed) { for (int k = 0; k < Mathf.RoundToInt(seconds * 10f); k++) c.Shape(from + way * Hit(c, f, from, way), 1.5f, speed * 0.1f, f, k * 0.1f); }

    [Test] public void It_gives_way_little_by_little_with_soft_edges([Values(1f, 6f)] float steep)
    {
        var f = Make(steep); var c = new TerrainModificationCache(0.5f); float Depth(float x) => Hit(c, f, new Vector3(x, 2f, 0f), Vector3.down) - 2f;
        Hold(c, f, new Vector3(0f, 2f, 0f), Vector3.down, 0.2f, 2.2f); float first = Depth(0f); Assert.Greater(first, 0.03f); Assert.Less(first, 0.8f);
        Hold(c, f, new Vector3(0f, 2f, 0f), Vector3.down, 0.6f, 2.2f); Assert.Greater(Depth(0f), first + 0.2f); Assert.Less(Depth(0.8f), Depth(0f)); Assert.Less(Depth(1.6f), 0.05f);
    }
    [Test] public void Held_against_a_wall_it_becomes_a_tunnel_with_a_roof()
    {
        var f = Make(1f); var c = new TerrainModificationCache(0.5f); var eye = new Vector3(3f, 1.7f, 0f); Hold(c, f, eye, Vector3.right, 4f, 2.2f);
        Assert.Greater(Hit(c, f, eye, Vector3.right), 5f); var inside = new Vector3(7f, 1.7f, 0f); Assert.Less(Hit(c, f, inside, Vector3.up), 2.5f); Assert.Less(Hit(c, f, inside, Vector3.forward), 2.5f); Assert.Greater(Hit(c, f, inside, Vector3.up), 0.4f);
    }
    [Test] public void It_builds_up_above_what_was_there()
    {
        var f = Make(1f); var c = new TerrainModificationCache(0.5f); Hold(c, f, new Vector3(0f, 6f, 0f), Vector3.down, 1.5f, -2.2f); float top = 6f - Hit(c, f, new Vector3(0f, 6f, 0f), Vector3.down); Assert.Greater(top, 1f); Assert.Less(top, 4.5f);
        Assert.AreEqual(0f, 6f - Hit(c, f, new Vector3(2.5f, 6f, 0f), Vector3.down), 0.05f);
    }

    [Test]
    public void ABoxOfVoxels_IsWrittenOnce_AndWaitsWhileHeld()
    {
        var mods = new TerrainModificationSystem(0.5f, 20f); int told = 0; Bounds where = default;
        mods.RegionModified += (b, physical) => { told++; where = b; Assert.IsTrue(physical); };
        var min = new Vector3Int(-3, 4, 15); var box = new float[2 * 3 * 4];
        for (int i = 0; i < box.Length; i++) box[i] = -i;
        box[5] = float.NaN;
        mods.Hold(); mods.SetVoxels(min, 2, 3, 4, box);
        Assert.AreEqual(0, told); Assert.IsTrue(mods.physical.IsEmpty);
        box[1] = 99f;                                            // the caller's array is free again
        mods.Release();
        Assert.AreEqual(1, told);
        for (int z = 0, i = 0; z < 4; z++) for (int y = 0; y < 3; y++) for (int x = 0; x < 2; x++, i++)
        {
            Vector3 p = (Vector3)(min + new Vector3Int(x, y, z)) * 0.5f;
            Assert.AreEqual(i == 5 ? 0f : -i, mods.physical.SampleDelta(p), 1e-4f, "voxel " + i);
            Assert.IsTrue(where.Contains(p));
        }
        mods.SetVoxels(min, 1, 1, 1, new[] { 2f }); Assert.AreEqual(2f, mods.physical.SampleDelta((Vector3)min * 0.5f), 1e-4f, "in place of the old value");
        mods.MarkChanged(new Bounds(Vector3.zero, Vector3.one)); Assert.AreEqual(3, told);
    }
}
}
