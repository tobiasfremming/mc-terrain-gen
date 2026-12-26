using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
    // The houses of wood, straw and clay (RockPiles/BuiltHouse.cs, BuiltWork.cs, BuiltSet.cs, ClaySkin.cs)
    public class BuiltHousesTests
    {
        static readonly BuiltKind[] kKinds = { BuiltKind.Log, BuiltKind.Plank, BuiltKind.Straw, BuiltKind.Clay };
        static IEnumerable<BuiltHouse> Some(int each) { foreach (var k in kKinds) for (uint i = 0; i < each; i++) yield return BuiltHouse.Of(k, 101u + 17u * i, 2.4f + 2f * i / Mathf.Max(1, each - 1)); }
        // Sloping ground that nowhere under the house comes over its floor
        static Func<float, float, float> Slope(BuiltHouse h) => (x, z) => -h.foot - 0.05f * (h.half.x + h.half.y) + 0.05f * x + 0.04f * z;
        static BuiltWork Work(BuiltHouse h) => new BuiltWork(h, Slope(h), Vector3.zero, 0f, false);
        static string Name(BuiltHouse h) => h.kind + " " + h.seed + " " + h.roof;

        [Test]
        public void SizesOnTheCard() { Assert.AreEqual(32, Marshal.SizeOf<BuiltSet.Piece>()); Assert.AreEqual(16, Marshal.SizeOf<BuiltSet.Corner>()); Assert.AreEqual(20, Marshal.SizeOf<ClaySkin.Corner>()); }

        [Test]
        public void SameSeed_SameHouse_AndAnotherSeedAnother()
        {
            foreach (var k in kKinds)
            {
                var a = Work(BuiltHouse.Of(k, 7, 3.2f)); var b = Work(BuiltHouse.Of(k, 7, 3.2f)); var c = Work(BuiltHouse.Of(k, 8, 3.2f)); bool other = a.Count != c.Count;
                for (int i = 0; i < BuiltSet.Kinds; i++) { Assert.AreEqual(a.pieces[i].Count, b.pieces[i].Count); for (int j = 0; j < a.pieces[i].Count; j++) { Assert.IsTrue(a.pieces[i][j].Equals(b.pieces[i][j])); if (!other && !a.pieces[i][j].Equals(c.pieces[i][j])) other = true; } } Assert.IsTrue(other, k.ToString());
            }
        }

        // The shapes: closed or at least turned the right way out
        [Test]
        public void Shapes_FaceOutward()
        {
            for (int w = 0; w < BuiltSet.Kinds; w++) for (int d = 0; d < BuiltSet.Details; d++)
            {
                var l = BuiltSet.At((BuiltSet.Of)w, d); int n = BuiltSet.Shapes((BuiltSet.Of)w); Assert.AreEqual(n * l.each, l.corners.Length);
                for (int s = 0; s < n; s++) { float v = 0f; for (int t = 0; t < l.tris.Length; t += 3) { Assert.Less(l.tris[t], (uint)l.each); Vector3 P(int k) => l.corners[s * l.each + l.tris[t + k]].p; v += Vector3.Dot(P(0), Vector3.Cross(P(1), P(2))) / 6f; } Assert.Greater(v, 0.1f, (BuiltSet.Of)w + " " + d + " " + s); }
            }
        }

        // You walk in from outside, as the World scene moves you, and there is a room
        [Test]
        public void DoorAndRoom_AreFree()
        {
            foreach (var h in Some(8))
            {
                var ground = Slope(h); float Solid(Vector3 p) => Mathf.Max(h.Inside(p), ground(p.x, p.z) - p.y); Assert.GreaterOrEqual(h.door.y, 1.85f, Name(h)); Assert.GreaterOrEqual(h.door.x, 0.3f, Name(h));
                var at = new Vector3(h.DoorX, GemsFooting.Eye, h.Face(0) + 1.2f); var to = new Vector3(h.DoorX, GemsFooting.Eye, h.blocks != null ? h.blocks[0].at.y : 0f); for (int i = 0; i < 80; i++) at = GemsFooting.Walls(Solid, at, Vector3.MoveTowards(at, to, 0.1f), false); Assert.Less((at - to).magnitude, 0.15f, Name(h) + " stops at " + at); Assert.Greater(h.Room(to), 0.6f, Name(h));
                var boxes = Boxes(Work(h)); for (float z = to.z; z < h.Face(0) + 0.6f; z += 0.1f) for (float x = -0.22f; x < 0.23f; x += 0.11f) for (float y = 0.25f; y < 1.75f; y += 0.15f) { var p = new Vector3(h.DoorX + x, y, z); foreach (var b in boxes) if (b.Holds(p)) Assert.Fail(Name(h) + ": a " + b.of + " in the way at " + p); }
            }
        }

        // Every piece touches the ground, or one that is held
        [Test]
        public void NothingFloats()
        {
            foreach (var h in Some(6))
            {
                var ground = Slope(h); var w = Work(h); var l = Boxes(w); var held = new bool[l.Count]; var next = new Queue<int>(); void Hold(int i) { if (held[i]) return; held[i] = true; next.Enqueue(i); }
                for (int i = 0; i < l.Count; i++) { var b = l[i]; bool on = false; for (int c = 0; c < 8 && !on; c++) { var p = b.Corner(c); on = p.y < ground(p.x, p.z) + 0.04f || h.kind == BuiltKind.Clay && h.Clay(p) > -0.05f; } for (int c = -6; c <= 6 && !on && h.kind == BuiltKind.Clay; c++) on = h.Clay(b.at + b.x * (c / 6f * b.half.x)) > -0.05f; if (!on) foreach (var s in w.stones) if ((b.Nearest(s.at) - s.at).sqrMagnitude < 0.16f * 0.16f) { on = true; break; } if (on) Hold(i); }
                while (next.Count > 0) { var b = l[next.Dequeue()]; for (int i = 0; i < l.Count; i++) if (!held[i] && b.Touches(l[i], 0.03f)) Hold(i); }
                int free = 0; string first = ""; for (int i = 0; i < l.Count; i++) if (!held[i]) { if (free++ < 4) first += " " + l[i].of + l[i].at + l[i].half; } Assert.AreEqual(0, free, Name(h) + ", of " + l.Count + ":" + first);
            }
        }

        // What the card is asked for
        [Test]
        public void StaysInItsBudget()
        {
            foreach (var h in Some(6))
            {
                var w = Work(h); var far = new BuiltWork(h, Slope(h), Vector3.zero, 0f, true); int Tris(BuiltWork q, int d) { int n = 0; for (int i = 0; i < BuiltSet.Kinds; i++) n += q.pieces[i].Count * (BuiltSet.At((BuiltSet.Of)i, d).tris.Length / 3); return n; }
                Assert.LessOrEqual(w.Count, 2400, Name(h)); Assert.LessOrEqual(w.stones.Count, 1600, Name(h)); Assert.LessOrEqual(Tris(w, 1), 700000, Name(h)); Assert.LessOrEqual(Tris(far, 0), 60000, Name(h)); if (h.kind != BuiltKind.Clay) continue;
                var skin = ClaySkin.Make(h, Slope(h), 0.12f); Assert.Greater(skin.tris.Length, 3000); Assert.LessOrEqual(skin.tris.Length / 3, 60000, Name(h));
            }
        }

        // Stone where there is rock, wood in the woods, clay on dry deep soil
        [Test]
        public void PeopleBuildOfWhatIsNear()
        {
            Assert.IsNull(BuiltPlaces.Main(new BuiltPlaces.Near { stone = 0.9f, wood = 0.5f, summer = 16f })); Assert.AreEqual(BuiltKind.Log, BuiltPlaces.Main(new BuiltPlaces.Near { stone = 0.1f, wood = 0.8f, summer = 14f })); Assert.AreEqual(BuiltKind.Clay, BuiltPlaces.Main(new BuiltPlaces.Near { stone = 0.1f, clay = 0.8f, summer = 24f }));
            for (uint s = 1; s < 12; s++)
            {
                var plan = new StoneVillage(s, 6); var stone = BuiltPlaces.Furnish(plan, new BuiltPlaces.Near { stone = 1f, wood = 0.4f, summer = 18f }, null); int built = 0; foreach (var b in stone) if (b != null) built++; Assert.LessOrEqual(3 * built, stone.Length);
                var wood = BuiltPlaces.Furnish(plan, new BuiltPlaces.Near { wood = 0.9f, summer = 14f }, BuiltKind.Log); for (int i = 0; i < wood.Length; i++) { Assert.IsNotNull(wood[i]); Assert.LessOrEqual(wood[i].Reach - 0.3f, plan.houses[i].hut.room + plan.houses[i].hut.wall + 0.25f, Name(wood[i])); }
            }
        }

        // The hamlets are larger, and about half of their huts are of straw; the largest is of stone, and no low wall ends in the air beside straw
        [Test]
        public void StrawHutsJoinTheHamlets()
        {
            int all = 0, straw = 0; for (uint s = 1; s < 25; s++)
            {
                int want = 11 + (int)(s % 12u); var v = new Villages.Village { seed = s * 1237u, plan = StoneVillage.Scattered(s * 1237u, want) }; BuiltPlaces.Straw(v, 0.5f); var l = v.plan.houses; Assert.Greater(l.Count, want * 2 / 3, "seed " + s + ", wanted " + want); int large = 0; for (int i = 0; i < l.Count; i++) { all++; if (l[i].hut.room + l[i].hut.wall > l[large].hut.room + l[large].hut.wall) large = i; }
                Assert.IsNull(v.built[large]); for (int i = 0; i < l.Count; i++)
                {
                    var b = v.built[i]; if (b == null) continue; straw++; Assert.AreEqual(BuiltKind.Straw, b.kind); Assert.LessOrEqual(b.half.x, l[i].hut.room + l[i].hut.wall + 0.25f, Name(b)); foreach (var w in v.plan.walls) { Assert.Greater((w.a - l[i].at).magnitude, b.half.y); Assert.Greater((w.b - l[i].at).magnitude, b.half.y); }
                }
            }
            Assert.Greater(straw, all * 2 / 5); Assert.Less(straw, all * 3 / 5);
        }

        struct Box
        {
            public BuiltSet.Of of; public Vector3 at, x, y, z, half;
            public Vector3 Corner(int c) => at + x * ((c & 1) * 2 - 1) * half.x + y * ((c & 2) - 1) * half.y + z * ((c & 4) / 2 - 1) * half.z;
            Vector3 Into(Vector3 p) { p -= at; return new Vector3(Vector3.Dot(p, x), Vector3.Dot(p, y), Vector3.Dot(p, z)); }
            public bool Holds(Vector3 p) { p = Into(p); return Mathf.Abs(p.x) < half.x && Mathf.Abs(p.y) < 0.8f * half.y && Mathf.Abs(p.z) < 0.8f * half.z; }
            public Vector3 Nearest(Vector3 p) { p = Into(p); return at + x * Mathf.Clamp(p.x, -half.x, half.x) + y * Mathf.Clamp(p.y, -half.y, half.y) + z * Mathf.Clamp(p.z, -half.z, half.z); }
            float Along(Vector3 a) => Mathf.Abs(Vector3.Dot(a, x)) * half.x + Mathf.Abs(Vector3.Dot(a, y)) * half.y + Mathf.Abs(Vector3.Dot(a, z)) * half.z;
            Vector3 Axis(int i) => i == 0 ? x : i == 1 ? y : z;
            public bool Touches(in Box b, float gap)
            {
                var d = b.at - at; float r = half.magnitude + b.half.magnitude + gap; if (d.sqrMagnitude > r * r) return false;
                for (int i = 0; i < 15; i++) { var a = i < 3 ? Axis(i) : i < 6 ? b.Axis(i - 3) : Vector3.Cross(Axis((i - 6) / 3), b.Axis((i - 6) % 3)); float m = a.magnitude; if (m < 1e-3f) continue; a /= m; if (Mathf.Abs(Vector3.Dot(d, a)) > Along(a) + b.Along(a) + gap) return false; } return true;
            }
        }
        static List<Box> Boxes(BuiltWork w) { var o = new List<Box>(); for (int k = 0; k < BuiltSet.Kinds; k++) foreach (var p in w.pieces[k]) { BuiltSet.Axes(p, out var x, out var y, out var z); o.Add(new Box { of = (BuiltSet.Of)k, at = p.at, x = x, y = y, z = z, half = 0.5f * BuiltSet.Size(p) }); } return o; }
    }
}
