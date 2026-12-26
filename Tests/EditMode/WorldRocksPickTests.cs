using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// Loose rocks the graphics card chooses (WorldRocks, WorldPick.compute PickRocks): room enough until you are asked again, and one you take is gone at once
public class WorldRocksPickTests
{
    static WorldRocks.Laid Rock(Vector3 at, float size, int kind) => new WorldRocks.Laid { at = at, size = size, turnB = 32767u << 16, what = (uint)kind << 16 };
    static float Off(Vector3 c, Vector3 e, Vector3 p, out float far) { c -= p; c = new Vector3(Mathf.Abs(c.x), Mathf.Abs(c.y), Mathf.Abs(c.z)); far = (c + e).magnitude; return Vector3.Max(c - e, Vector3.zero).magnitude; }

    [Test] public void Room_IsEnough_UntilYouHaveGoneTwoMetres()
    {
        var from = new int[WorldRocks.Kinds + 1]; for (int k = 0; k < from.Length; k++) from[k] = k; for (int c = 0; c < RockScatter.Classes; c++) for (float far = 0f; far < 700f; far = 1.07f * far + 0.4f)
        {
            float half = 0.5f * RockScatter.Tile(c), big = RockScatter.Largest(c); var e = new Vector3(half, 2f, half); var room = new int[WorldRocks.Groups]; WorldRocks.Rooms(from, big, Off(new Vector3(far, 0f, 0f), e, Vector3.zero, out float to), to, 2f, 50f, 3f, (g, n) => room[g] += n);
            for (int i = 0; i < 9; i++) for (int s = 0; s < 3; s++) foreach (float step in new[] { -1.9f, 0f, 1.9f }) { var p = new Vector3(far + (i % 3 - 1) * half, 0f, (i / 3 - 1) * half); float size = big * (0.5f + 0.25f * s), d = (p - new Vector3(step, 0f, 0f)).magnitude; int l = WorldRocks.Level(size, d); Assert.Greater(room[l], 0, $"size {c}, {far} m, level {l}"); if (l > 0 && d < 50f + 3f * size) Assert.Greater(room[WorldRocks.Kinds * WorldRocks.Levels + l], 0, $"shadow, size {c}, {far} m"); }
        }
    }

    // Rocks wait for the land under them, and go on where they stopped
    [Test] public void RocksWaitForTheLandUnderThem()
    {
        var r = new WorldRocks.Laid[10]; for (int i = 0; i < 10; i++) r[i] = Rock(new Vector3(i, 0f, 0f), 0.3f, 2); float till = 3.5f; int asked = 0, looks = 100; bool There(Vector3 p) { asked++; return p.x < till; }
        int on = WorldRocks.Landed(r, 0, There, ref looks); Assert.AreEqual(4, on); Assert.AreEqual(5, asked); on = WorldRocks.Landed(r, on, There, ref looks); Assert.AreEqual(4, on); Assert.AreEqual(6, asked, "those with land are not asked again");
        till = 99f; looks = 2; on = WorldRocks.Landed(r, on, There, ref looks); Assert.AreEqual(6, on); Assert.AreEqual(0, looks); looks = 100; Assert.AreEqual(10, WorldRocks.Landed(r, on, There, ref looks)); looks = 5; Assert.AreEqual(0, WorldRocks.Landed(new WorldRocks.Laid[0], 0, There, ref looks));
    }

    // Runs in Unity only
    [Test] public void Card_LeavesOutTheOneYouTook()
    {
        ComputeShader c = null;
#if UNITY_EDITOR
        c = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Compute/WorldPick.compute");
#endif
        if (!WorldPick<WorldRocks.Laid>.Can(c, "PickRocks")) Assert.Ignore("no compute shaders here"); var rocks = new List<WorldRocks.Laid>(); for (int i = 0; i < 100; i++) rocks.Add(Rock(new Vector3(0.3f * (i % 10) - 1.5f, 0f, 5f + 0.3f * (i / 10)), 0.3f, 2)); var view = new Plane[6]; for (int i = 0; i < 6; i++) view[i] = new Plane { normal = Vector3.forward, distance = 0f }; var half = new Vector2Int[WorldRocks.Kinds * WorldRocks.Shapes]; for (int i = 0; i < half.Length; i++) half[i] = new Vector2Int(4096 | 4096 << 16, 4096);
        using var shapes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, half.Length, 8); shapes.SetData(half); using var pick = new WorldPick<WorldRocks.Laid>(c, "PickRocks", 32, WorldRocks.Groups); pick.Begin(); var blocks = pick.Put(rocks.ToArray(), 0, 100, r => new Vector4(r.at.x, r.at.y, r.at.z, r.size)); pick.Ask(blocks, 0u); for (int l = 0; l < WorldRocks.Levels; l++) { pick.Make(2 * WorldRocks.Levels + l, 100); pick.Make((WorldRocks.Kinds + 2) * WorldRocks.Levels + l, 100); }
        int Go(out int shadows) { Assert.IsTrue(pick.Pick(null, Vector3.zero, view, true, 3f, g => 3, (cmd, cs, k) => { cmd.SetComputeBufferParam(cs, k, "_Shapes", shapes); cmd.SetComputeVectorParam(cs, "_Sizes", new Vector4(0.11f, 0.032f, 0.011f, 50f)); cmd.SetComputeVectorParam(cs, "_ToSun", new Vector4(0f, 1f, 0f, 2f)); })); UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests(); int n = 0; shadows = 0; for (int g = 0; g < WorldRocks.Groups; g++) if (g < WorldRocks.Groups / 2) n += pick.Got(g); else shadows += pick.Got(g); return n; }
        Assert.AreEqual(100, Go(out int s)); Assert.AreEqual(100, s); var gone = rocks[77]; gone.size = 0f; pick.Change(blocks, 77, gone); Assert.AreEqual(99, Go(out s)); Assert.AreEqual(99, s); Assert.AreEqual(99, Go(out _), "asked for the same again");
    }
}
