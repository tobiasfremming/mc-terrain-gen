using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// Which pieces of wood and straw are drawn how (World/WorldBuiltLists.cs)
public class WorldBuiltListsTests
{
    static WorldBuilt.Pile Hut(uint seed, Vector3 at) { var h = BuiltHouse.Of(BuiltKind.Straw, seed, 2.8f); return new WorldBuilt.Pile(new BuiltWork(h, (x, z) => -h.foot, at, 40f, false)); }
    // Everything on the side of +z is in the view
    static WorldBuiltLists Lists() { var l = new WorldBuiltLists { shadeSeen = 50f, sun = 1f }; for (int k = 0; k < 4; k++) l.finest[k] = 2; for (int i = 0; i < 6; i++) l.view[i] = new Plane { normal = Vector3.forward, distance = 0f }; return l; }
    static float Away(WorldBuilt.Pile p) => Mathf.Max(0f, p.box.center.magnitude - 4f);

    [Test] public void EveryPieceOnce_AsItWasSeenBefore()
    {
        var huts = new[] { Hut(3, new Vector3(0f, 0f, 6f)), Hut(4, new Vector3(9f, 0f, 14f)), Hut(5, new Vector3(-20f, 0f, 60f)) }; var l = Lists(); var want = new Dictionary<(BuiltSet.Piece, int), int>(); int all = 0; foreach (var p in huts)
        {
            float away = Away(p); l.Add(p, Vector3.zero, away, true); all += p.Count; for (int k = 0; k < BuiltSet.Kinds; k++) foreach (var s in p.kinds[k]) { int d = away > 28f ? 0 : WorldBuilt.Level(s, Vector3.zero, k == (int)BuiltSet.Of.Straw ? 0.55f : 1f); want.TryGetValue((s, k * 3 + d), out int n); want[(s, k * 3 + d)] = n + 1; }
        }
        Assert.IsTrue(l.Done()); Assert.AreEqual(all, l.seen); Assert.AreEqual(2 * all, l.count); int cast = 0; foreach (var d in l.draws) for (int i = d.first; i < d.first + d.n; i++) { if (d.shade) { cast++; var off = l.all[i].at - d.box.center; Assert.IsTrue(Mathf.Abs(off.x) < d.box.extents.x && Mathf.Abs(off.y) < d.box.extents.y && Mathf.Abs(off.z) < d.box.extents.z); continue; } want.TryGetValue((l.all[i], d.look), out int n); Assert.Greater(n, 0); want[(l.all[i], d.look)] = n - 1; } Assert.AreEqual(all, cast);
    }
    [Test] public void BehindYou_OnlyShadows_AndFarBehindNothing()
    {
        var l = Lists(); var near = Hut(3, new Vector3(0f, 0f, -12f)); l.Add(near, Vector3.zero, Away(near), true); l.Done(); Assert.AreEqual(0, l.seen); Assert.AreEqual(near.Count, l.count); var far = Hut(4, new Vector3(0f, 0f, -60f)); l.Add(far, Vector3.zero, Away(far), true); l.Done(); Assert.AreEqual(0, l.count);
    }
    [Test] public void StandingStill_NothingNew()
    {
        var l = Lists(); var p = Hut(3, new Vector3(0f, 0f, 6f)); bool Go(Vector3 you) { l.sorted = 0; l.Add(p, you, 3f, true); return l.Done(); } Assert.IsTrue(Go(Vector3.zero)); Assert.IsFalse(Go(Vector3.zero)); Assert.AreEqual(0, l.sorted); Assert.IsFalse(Go(new Vector3(0.05f, 0f, 0f))); Assert.IsTrue(Go(new Vector3(0.5f, 0f, 0f))); Assert.AreEqual(1, l.sorted); l.finest[2] = 1; Assert.IsTrue(Go(new Vector3(0.5f, 0f, 0f)));
    }
}
