using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// The stones the graphics card chooses (WorldPick, WorldMasonry): room enough for them, sizes, whose shadow counts; and, where there is a graphics card, that it chooses the same as the processor
public class WorldPickTests
{
    static List<StoneSet.Stone> Wall(StoneSet.Of of, Vector3 at) { float In(Vector3 q) => Mathf.Min(3f - Mathf.Abs(q.x), Mathf.Min(1f - Mathf.Abs(q.y), 0.3f - Mathf.Abs(q.z))); var l = new List<StoneSet.Stone>(); StoneSet.Get(of).Fill(l, In, new Bounds(Vector3.zero, new Vector3(6.4f, 2.4f, 1f)), 0, 3u, SiteGround.Dolomite, 0.55f, 0.3f, null, p => p + at); return l; }
    static float Off(Bounds b, Vector3 p) { var c = b.center; var e = b.extents; return new Vector3(Mathf.Max(0f, Mathf.Abs(p.x - c.x) - e.x), Mathf.Max(0f, Mathf.Abs(p.y - c.y) - e.y), Mathf.Max(0f, Mathf.Abs(p.z - c.z) - e.z)).magnitude; }
    static Plane[] Forward() { var o = new Plane[6]; for (int i = 0; i < 6; i++) o[i] = new Plane { normal = i == 0 ? Vector3.forward : Vector3.up, distance = i == 0 ? 0f : 1e6f }; return o; }
    static WorldMasonry.Lists Sums() { var o = new WorldMasonry.Lists { on = WorldMasonry.Saves.Strips | WorldMasonry.Saves.Shade | WorldMasonry.Saves.View, shadeSeen = 50f, sun = 1f }; Forward().CopyTo(o.view, 0); for (int k = 0; k < 3; k++) { o.finest[k] = 2; for (int d = 0; d < 3; d++) o.sorts[k * 3 + d] = StoneSet.Get((StoneSet.Of)k).At(d).sort; } return o; }
    static int[] Seen(WorldMasonry.Lists l) { var n = new int[WorldMasonry.Groups]; foreach (var d in l.draws) n[d.group] = d.n; return n; }

    // The room made for a pile holds what the lists of the processor put into each group, from any distance
    [Test] public void Room_IsEnough()
    {
        var sums = Sums(); var toSun = new Vector3(1f, 1f, 0f).normalized; foreach (float z in new[] { 2f, 6.5f, 9f, 20f, 25.2f, 60f, -4f, -12f }) foreach (var of in new[] { StoneSet.Of.Field, StoneSet.Of.Paving })
        {
            var s = Wall(of, new Vector3(1f, 0f, z)); var p = new WorldMasonry.Pile(); p.Add(of, s); float off = Off(p.box, Vector3.zero); foreach (float away in new[] { off, off * 0.7f })
            {
                var room = new int[WorldMasonry.Groups]; uint how = WorldMasonry.How(p.box, sums.view, Vector3.zero, away, true, true, sums, toSun); p.parted = null; sums.Add(p, Vector3.zero, away, true); sums.Done(); var n = Seen(sums); if (how != 0) WorldMasonry.Rooms(how, (int)of, 2, s.Count, WorldMasonry.Counted(p.kinds[0].stones, sums.sorts[(int)of * 3 + 1], sums.sorts[(int)of * 3 + 2]), off, (g, m) => room[g] += m); for (int g = 0; g < n.Length; g++) Assert.LessOrEqual(n[g], room[g], $"{of} at {z}, group {g}");
            }
        }
    }

    // Half sizes hold all corners of all details, and the sorts are read back as they were
    [Test] public void Shapes_HoldTheirCorners()
    {
        var set = StoneSet.Get(StoneSet.Of.Slab); var s = WorldMasonry.Shapes(set, 2); for (int i = 0; i < StoneSet.Count; i += 3) { uint a = (uint)s[i].x, b = (uint)s[i].y; var h = new Vector3(a & 0xffffu, a >> 16, b & 0xffffu) / 8192f; for (int d = 1; d < 3; d++) { var l = set.At(d); Assert.AreEqual(l.sort[i], (int)(b >> (14 + 2 * d) & 3u)); for (int k = 0; k < l.each; k += 5) { var p = l.corners[l.tris[i * l.each + k]].p; Assert.IsTrue(Mathf.Abs(p.x) <= h.x && Mathf.Abs(p.y) <= h.y && Mathf.Abs(p.z) <= h.z); } } Assert.Less(h.magnitude, 1.6f); }
    }

    // What is behind you counts if the light carries its shadow before you
    [Test] public void Shadows_FromBehind()
    {
        var box = new Bounds(new Vector3(0f, 2f, -40f), Vector3.one * 4f); Assert.IsTrue(WorldMasonry.Throws(Forward(), box, new Vector3(0f, 0.3f, -1f).normalized, 90f)); Assert.IsFalse(WorldMasonry.Throws(Forward(), box, new Vector3(0f, 0.3f, 1f).normalized, 90f)); Assert.IsTrue(WorldMasonry.Throws(Forward(), new Bounds(Vector3.forward * 9f, Vector3.one), new Vector3(0f, 1f, 0f), 90f));
    }

    // The compute shader against the lists of the processor: as many in every group
    [Test] public void Card_ChoosesTheSame()
    {
        ComputeShader c = null;
#if UNITY_EDITOR
        c = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/TerrainGen/Shaders/Compute/WorldPick.compute");
#endif
        if (!WorldPick<StoneSet.Stone>.Can(c, "PickStones")) Assert.Ignore("no compute shaders here"); var sums = Sums(); var toSun = Vector3.up; var shapes = new Vector2Int[3 * 1024]; for (int k = 0; k < 3; k++) WorldMasonry.Shapes(StoneSet.Get((StoneSet.Of)k), 2).CopyTo(shapes, k * 1024); using var on = new GraphicsBuffer(GraphicsBuffer.Target.Structured, shapes.Length, 8); on.SetData(shapes); using var pick = new WorldPick<StoneSet.Stone>(c, "PickStones", 32, WorldMasonry.Groups); pick.Begin(); foreach (float z in new[] { 5f, 15f, 40f })
        {
            var s = Wall(StoneSet.Of.Field, new Vector3(1f, 0f, z)); for (int i = 0; i < s.Count; i += 3) { var m = s[i]; m.what |= StoneSight.Through; s[i] = m; } var p = new WorldMasonry.Pile(); p.Add(StoneSet.Of.Field, s); float off = Off(p.box, Vector3.zero); uint how = WorldMasonry.How(p.box, sums.view, Vector3.zero, off, true, false, sums, toSun); var stones = p.kinds[0].stones; pick.Ask(pick.Put(stones, 0, stones.Length, q => new Vector4(q.at.x, q.at.y, q.at.z, 0.8f)), how); WorldMasonry.Rooms(how, 0, 2, s.Count, WorldMasonry.Counted(stones, sums.sorts[1], sums.sorts[2]), off, pick.Make); sums.Add(p, Vector3.zero, off, true);
        }
        sums.Done(); Assert.IsTrue(pick.Pick(null, Vector3.zero, sums.view, true, 3f, g => 36, (cmd, cs, k) => { cmd.SetComputeBufferParam(cs, k, "_Shapes", on); cmd.SetComputeIntParams(cs, "_Finest", 2, 2, 2, 0); cmd.SetComputeVectorParam(cs, "_Details", new Vector4(6f, 24f, 0.45f, 6f)); })); UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests(); var want = Seen(sums); for (int g = 0; g < want.Length; g++) Assert.AreEqual(want[g], pick.Got(g), "group " + g); Assert.AreEqual(0, pick.Hidden);
    }
}
