using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEngine;

// The sums of Scripts/Break: do things break where a beam in a book breaks, do they fall when their support goes, do blows add up, are the pieces closed?
public class BreakTests
{
    [Test] public void Windows_doors_and_holes_are_free_and_the_rest_is_solid()
    {
        var all = new List<(string name, BreakPart p, bool[] own)>(); foreach (var l in new[] { new BreakSets().Wall(new Vector3(4f, 2.2f, 0.3f), true), new BreakSets().House() }) foreach (var d in l) if (d.holes.Count > 0) { var p = BreakPart.Make(d); var own = new bool[p.count]; for (int c = 0; c < own.Length; c++) own[c] = true; all.Add((d.name, p, own)); }
        { var (_, p, own) = all[0]; own = (bool[])own.Clone(); for (int c = 0; c < own.Length; c++) if ((p.In(p.mid[c]) - new Vector3(-1.1f, 0.2f, 0f)).magnitude < 0.35f) own[c] = false; all.Add(("knocked out", p, own)); }
        foreach (var (name, p, own) in all)
        {
            var hulls = new List<BreakHull>(); p.Hulls(own, 20, hulls); int air = 0, shut = 0, stone = 0, bare = 0; bool Solid(float x, float y) { int c = p.CellAt(new Vector3(x, y, 0f)); return c >= 0 && own[c]; }
            for (float y = -p.half.y + 0.01f; y < p.half.y; y += 0.04f) for (float x = -p.half.x + 0.01f; x < p.half.x; x += 0.04f) { bool on = false; foreach (var h in hulls) on |= Inside(h, new Vector3(x, y, 0f)); if (Solid(x, y)) { stone++; if (!on) bare++; continue; } bool edge = false; for (int k = 0; k < 8; k++) edge |= Solid(x + 0.03f * Mathf.Cos(0.7854f * k), y + 0.03f * Mathf.Sin(0.7854f * k)); if (edge) continue; air++; if (on) shut++; }
            Assert.Greater(air, 20, name); Assert.Less(shut, 0.03f * air, name + ": air that is solid"); Assert.Less(bare, 0.05f * stone, name + ": stone that is not");
        }
    }
    static bool Inside(BreakHull h, Vector3 p) { for (int t = 0; t < h.tri.Count; t += 3) { Vector3 a = h.at[h.tri[t]], n = Vector3.Cross(h.at[h.tri[t + 1]] - a, h.at[h.tri[t + 2]] - a); if (Vector3.Dot(n, p - a) > 1e-4f * n.magnitude) return false; } return true; }
    [Test] public void Three_sticks_open_the_wall_at_once_and_lift_boards_but_most_posts_stand()
    {
        var g = BreakSets.Build(new BreakSets().House(), (x, z) => 0f); g.Prepare(); var r = g.Quick(new[] { new BreakLoad { kind = BreakLoadKind.Blast, at = new Vector3(0f, 0.1f, -0.7f), way = Vector3.up, energy = 3f * Explosion.Stick } }, null); int wall = 0, boards = 0; foreach (var c in r.chunks) { if (c.bits[0].part.name == "back wall") wall++; if (c.bits[0].part.name == "roof board" && c.velocity.y > 0.5f) boards++; }
        Assert.Greater(wall, 5, "pieces of the wall in the first step"); Assert.Greater(boards, 0, "boards that lift"); int posts = 0; while (r.more) { r = g.Follow(null); foreach (var c in r.chunks) foreach (var (part, _) in c.bits) if (part.name == "post") posts++; } Assert.LessOrEqual(posts, 1, "posts that go down with the roof");
    }
    [Test] public void Pieces_cut_beforehand_start_at_the_blow_and_make_up_the_whole()
    {
        var s = new BreakSets(); foreach (var d in new[] { s.Pane(new Vector3(0.3f, 1f, 0f), 1f, 1.1f), s.Pot("pot") }) foreach (var at in new[] { new Vector3(0.21f, -0.13f, 0.003f), new Vector3(-0.09f, 0.06f, 0.11f) })
        {
            var g = BreakSets.One(d); g.Prepare(); var p = (BreakPlate)g.parts[0]; p.cuts = BreakCuts.Own(p); foreach (var (hit, many) in p.cuts.want) if (many > 20) p.cuts.Add(p.Pattern(hit, many, null)); bool pot = d.profile != null; Vector3 blow = p.Out(pot ? at : new Vector3(at.x, at.y, p.half.z)); if (pot) { float near = 9f; Vector3 best = blow; var skin = new List<BreakPart.Skin>(); p.Surface(0.01f, skin); foreach (var q in skin) if ((p.Out(q.p) - blow).magnitude < near) { near = (p.Out(q.p) - blow).magnitude; best = p.Out(q.p); } blow = best; }
            var r = g.Quick(new[] { Blow(blow, Vector3.back, 5f, 12f) }, null); Assert.Greater(r.chunks.Count, 12); float kg = 0f, first = 9f, small = 9f; foreach (var c in r.chunks)
            {
                kg += c.mass; var (part, own) = c.bits[0]; var l = new BreakLook(); part.Look(own, null, null, false, l); var hulls = new List<BreakHull>(); part.Hulls(own, 8, hulls); Assert.AreEqual(1, hulls.Count); Assert.Less((c.centre - blow).magnitude < 0.05f ? c.mass : 0f, 0.2f * p.Mass); if ((c.centre - blow).magnitude < small) small = (c.centre - blow).magnitude;
                for (int i = 0; i < l.at.Count; i++) { Vector3 w = part.Out(l.at[i]); Assert.Less((w - p.Out(new Vector3(l.rest[i].x, l.rest[i].y, l.rest[i].z))).magnitude, 1e-4f, "it knows where it was"); if (l.rest[i].w > 0.5f) first = Mathf.Min(first, (w - blow).magnitude); }
            }
            Assert.AreEqual(p.Mass, kg, 0.01f * p.Mass); Assert.Less(first, pot ? 0.035f : 0.005f, d.name + ": the nearest crack"); Assert.Less(small, pot ? 0.06f : 0.1f);
        }
    }
    [Test] public void One_stick_makes_a_hole_and_three_bring_down_a_stretch()
    {
        foreach (float x in new[] { 0f, 1f })
        {
            float[] down = new float[2]; for (int k = 0; k < 2; k++) { var g = BreakSets.Build(new BreakSets().Wall(new Vector3(3.9f, 2.2f, 0.3f), true), (a, b) => 0f); g.Prepare(); float all = g.parts[0].Mass; var r = g.Run(new[] { new BreakLoad { kind = BreakLoadKind.Blast, at = new Vector3(x, 0.6f, 0.9f), way = Vector3.up, energy = (k == 0 ? 1f : 3f) * Explosion.Stick } }, null); foreach (var c in r.chunks) { down[k] += c.mass / all; Assert.Less(c.velocity.z, 0.3f, "away from the charge"); } }
            Assert.Greater(down[0], 0.03f); Assert.Less(down[0], 0.15f, "a hole"); Assert.Greater(down[1], 0.3f); Assert.Less(down[1], 0.92f, "a stretch");
        }
    }
    static BreakPartDef Slab(string material, float cell) { var s = BreakMaterial.Usual(material, out _, out _); s.cell = cell; return new BreakPartDef { stuff = s, size = new Vector3(2f, 0.4f, 0.1f), turn = BreakMath.Turn(0f, 90f), at = new Vector3(0f, 1f, 0f), seed = 3 }; }
    static float Ends(float x, float z) => Mathf.Abs(x) > 0.95f ? 0.95f : -9f;
    static BreakLoad Blow(Vector3 at, Vector3 way, float mass, float speed) => new BreakLoad { at = at, way = way, mass = mass, speed = speed, sharp = 1f };

    [Test] public void A_thin_branch_breaks_a_pane_and_a_pot_but_no_wall_and_a_trunk_goes_through_and_is_slowed()
    {
        var s = new BreakSets(); BreakGraph Wall() => BreakSets.Build(s.Wall(new Vector3(3.9f, 2.2f, 0.3f), false), (x, z) => 0f); BreakGraph Pane() => BreakSets.One(s.Pane(new Vector3(0f, 1f, 0f), 1f, 1.1f)); BreakGraph Pot() => BreakSets.One(s.Pot("pot"));
        Assert.Greater(Falls(Pane(), 0.012f, 2f, 7f, out _), 0, "branch on a pane"); Assert.Greater(Falls(Pot(), 0.012f, 2f, 7f, out _), 0, "branch on a pot"); Assert.AreEqual(0, Falls(Wall(), 0.012f, 2f, 7f, out _), "branch on a wall");
        Assert.AreEqual(0, Falls(Pane(), 0.012f, 2f, 0.6f, out _), "a branch that only leans on a pane"); Assert.Greater(Falls(Wall(), 0.2f, 8f, 8f, out float left), 1, "trunk on a wall"); Assert.That(left, Is.InRange(1f, 7.8f), "m/s of the trunk behind the wall");
    }
    // A bare pole flies sideways into the middle of the first part. Returns the pieces; left: how fast its middle still is.
    static int Falls(BreakGraph g, float radius, float length, float speed, out float left)
    {
        var part = g.parts[0]; var set = new WoodSettings { flaws = 0f, soundness = 1f }; var w = new WoodWorld(set) { gravity = Vector3.zero, ground = (x, z) => -50f }; int n = 4; var segs = new ShrubSegment[n]; for (int i = 0; i < n; i++) segs[i] = new ShrubSegment { pivotLength = new Vector4(0f, length * i / n, 0f, length / n), axisRadius0 = new Vector4(0f, 1f, 0f, radius), sideRadius1 = new Vector4(0f, 0f, 1f, radius), wind = new Vector4(1f, 0f, 0f, 1f), parent = i - 1, level = 0, chainDepth = i, axisStart = 0 };
        Vector3 at = part.at + part.turn * new Vector3(0f, 0f, 1f); int id = w.Add(new WoodShape(segs, null, null, WoodKind.Oak, set), at + Vector3.down * (0.5f * length), Quaternion.identity, 1f, 1); var t = w.Wake(id); Vector3 way = part.turn * Vector3.back; t.awake = t.count; for (int i = 0; i < t.count; i++) { t.order[i] = i; t.state[i].speed = way * speed; }
        g.Prepare(); var own = g.Own(0); var target = new WoodHits.Target { part = part, mass = part.Mass }; WoodHits.Place(target, WoodHits.Bones(part, own), part.at, part.turn); var hits = new WoodHits(); var list = new List<WoodHits.Target> { target }; int pieces = 0; left = speed;
        for (int f = 0; f < 240 && pieces == 0; f++)
        {
            hits.Step(w.trees, list, 1f / 60f); foreach (var b in hits.blows) { var r = g.Quick(new[] { new BreakLoad { kind = BreakLoadKind.Blow, at = b.at, way = b.way, mass = b.mass, speed = b.speed, sharp = 1f, soft = b.soft } }, null); pieces += r.chunks.Count; left = b.left; if (pieces > 0) break; } for (int i = 0; i < t.count; i++) t.state[i].at += t.state[i].speed / 60f;
        }
        return pieces;
    }
    [Test] public void A_wet_mark_is_whole_on_a_floor_on_a_wall_and_over_an_edge()
    {
        foreach (var n in new[] { Vector3.up, Vector3.back, new Vector3(0.6f, 0.8f, 0f), Vector3.down }) foreach (float speed in new[] { 0f, 12f }) foreach (int ground in new[] { 0, 1, 2 })
        {
            var r = new System.Random(3); var m = new WetMark(); bool Under(Vector3 p, out Vector3 at, out Vector3 up) { at = p; up = n; return ground == 2 || ground == 1 && p.x < 0.05f; }
            for (int twice = 0; twice < 2; twice++) m.Build(Vector3.zero, n, new Vector3(speed, -speed, 0.3f * speed), 0.5f, Under, () => (float)r.NextDouble(), (x, y) => 0.5f + 0.5f * Mathf.Sin(x) * Mathf.Cos(y));
            int splashes = Mathf.Abs(n.y) < 0.55f ? 18 : 16; Assert.AreEqual(91 + 9 * splashes, m.at.Count); Assert.AreEqual(m.at.Count, m.normal.Count); Assert.AreEqual(m.at.Count, m.wet.Count); foreach (int i in m.tri) Assert.That(i, Is.InRange(0, m.at.Count - 1)); foreach (var p in m.at) Assert.IsFalse(float.IsNaN(p.x + p.y + p.z));
            if (ground == 0) Assert.AreEqual(0, m.tri.Count, "over nothing"); else if (ground == 1) Assert.Greater(m.tri.Count, 0, "over an edge"); else if (speed == 0f) Assert.AreEqual(3 * (150 + 8 * splashes), m.tri.Count, "all of it");
        }
    }
    [Test] public void One_that_fails_does_not_keep_the_others_from_hearing_of_a_blast()
    {
        int heard = 0, logged = 0; System.Action<ExplosionHit> a = e => heard++, bad = e => throw new System.InvalidOperationException("on purpose"), b = e => heard++; var log = Listeners.Log; Listeners.Log = e => logged++; Explosion.Happened += a; Explosion.Happened += bad; Explosion.Happened += b;
        try { Explosion.At(new Vector3(0f, -9999f, 0f), 1f); } finally { Explosion.Happened -= a; Explosion.Happened -= bad; Explosion.Happened -= b; Listeners.Log = log; } Assert.AreEqual(2, heard); Assert.AreEqual(1, logged);
    }
    [Test] public void A_keg_goes_off_farther_from_a_blast_than_a_stick_and_panes_break_far_out()
    {
        float Within(bool keg, float sticks) { float d = 60f; while (d > 0.1f && Explosion.Push(sticks * Explosion.Stick, d) < Chain.Needs(keg, sticks)) d -= 0.02f; return d; }
        Assert.That(Within(false, 1f), Is.InRange(1.8f, 2.2f)); Assert.That(Within(true, 1f), Is.InRange(3f, 4f)); float last = 0f; foreach (float n in new[] { 1f, 3f, 10f, 20f, 100f }) { float k = Within(true, n); Assert.Greater(k, last); Assert.Greater(k, 1.25f * Within(false, n), "sticks " + n); last = Mathf.Min(k, 59f); }
        for (float u = 0f; u <= 1f; u += 0.25f) Assert.That(Chain.Delay(true, 3f, u), Is.InRange(0.05f, 0.35f)); Assert.Less(Chain.Delay(true, 12f, 1f), 0.8f); Assert.AreEqual(0f, Chain.Hit(5f, 3f)); Assert.That(Chain.Hit(20f, 12f), Is.InRange(0.1f, 0.4f));
        var g = BreakSets.One(new BreakSets().Pane(new Vector3(0f, 0.6f, 0f), 1f, 1.1f)); g.Prepare(); Assert.Greater(g.Quick(new[] { new BreakLoad { kind = BreakLoadKind.Blast, at = new Vector3(0f, 0.1f, -12f), way = Vector3.up, energy = Explosion.Stick } }, null).chunks.Count, 4, "a pane 12 m from one stick");
    }
    [Test] public void A_loaded_slab_is_strained_as_the_book_says_and_most_in_the_middle()
    {
        var g = BreakGraph.Build(new[] { BreakPart.Make(Slab("Granite", 0.1f)) }, Ends); for (int k = 0; k < g.linkCount; k++) if (g.holds[k].kind == 3) { g.links[k].bendU *= 0.001f; g.links[k].bendV *= 0.001f; g.links[k].slide *= 0.01f; }       // feet that let it turn, as in the book
        g.Prepare(); g.Run(null, new[] { new BreakRest { at = new Vector3(0f, 1f, 0f), mass = 100f } }); float P = 981f, L = 1.95f, w = g.parts[0].Mass * 9.81f / 2f, book = (P * L / 4f + w * L * L / 8f) / (0.4f * 0.01f / 6f) / 1e6f, most = 0f, at = 9f; for (int k = 0; k < g.linkCount; k++) if (g.holds[k].kind == 0 && g.ratio[k] > most) { most = g.ratio[k]; at = g.links[k].at.x; }
        Assert.AreEqual(book, most * g.parts[0].stuff.pull, 0.2f * book); Assert.Less(Mathf.Abs(at), 0.2f);
    }
    [Test] public void It_holds_a_light_blow_and_breaks_under_the_same_blow_again_and_again()
    {
        var g = BreakSets.Build(new BreakSets().Slab(), (x, z) => 0f); g.Prepare(); BreakResult r = null; int blows = 0; do { r = g.Run(new[] { Blow(new Vector3(0f, 0.7f, 0f), Vector3.down, 6f, 12f) }, null); blows++; } while (r.chunks.Count == 0 && blows < 12); Assert.Greater(blows, 1, "one blow is too little"); Assert.Greater(r.chunks.Count, 0, "it must give way in the end");
    }
    [Test] public void The_house_stands_by_itself_and_its_roof_comes_down_without_the_corner_post()
    {
        var g = BreakSets.Build(new BreakSets().House(), (x, z) => 0f); g.Prepare(); var still = g.Run(null, null); Assert.AreEqual(0, still.chunks.Count, "it must stand"); Assert.AreEqual(0, still.broken); var r = g.Take(g.parts.FindIndex(p => p.name == "post" && p.at.x > 1f), null); float fell = 0f; foreach (var c in r.chunks) fell += c.mass; Assert.Greater(fell, 500f, "kg of roof");
        for (int i = 0; i < g.count; i++) if (g.off[i] == 0) Assert.IsTrue(Held(g, i), "nothing may hang in the air");
    }
    static bool Held(BreakGraph g, int from) { var seen = new HashSet<int> { from }; var todo = new Stack<int>(); todo.Push(from); while (todo.Count > 0) { int i = todo.Pop(); for (int k = 0; k < g.linkCount; k++) { var l = g.links[k]; if (l.gone != 0 || l.a != i && l.b != i) continue; if (l.b < 0) return true; int o = l.a == i ? l.b : l.a; if (seen.Add(o)) todo.Push(o); } } return false; }
    [Test] public void A_pot_goes_to_sherds_a_boulder_to_two_or_three_and_all_pieces_are_closed()
    {
        var sets = new BreakSets(); var pot = BreakSets.One(sets.Pot("pot")); var p = pot.parts[0]; Assert.AreEqual(0, pot.Run(new[] { Blow(p.at + new Vector3(0f, 0f, 0.15f), Vector3.back, 0.5f, 1f) }, null).chunks.Count, "a tap"); var r = pot.Run(new[] { Blow(p.at + new Vector3(0f, 0f, 0.15f), Vector3.back, 0.5f, 6f) }, null); Assert.Greater(r.chunks.Count, 4); Closed(r);
        var rock = BreakSets.One(sets.Boulder("Granite", 0.55f, 5)); int blows = 0; do r = rock.Run(new[] { Blow(rock.parts[0].at + Vector3.up * 0.4f, Vector3.down, 8f, 12f) }, null); while (r.chunks.Count == 0 && ++blows < 20); int big = 0; float kg = 0f; foreach (var c in r.chunks) kg += c.mass; foreach (var c in r.chunks) if (c.mass > 0.05f * kg) big++; Assert.That(big, Is.InRange(2, 3), "big pieces"); Assert.Greater(blows, 0); Closed(r);
        var wall = BreakSets.Build(sets.Wall(new Vector3(4f, 2.2f, 0.3f), true), (x, z) => 0f); r = wall.Run(new[] { new BreakLoad { kind = BreakLoadKind.Blast, at = new Vector3(-0.6f, 0.8f, 0.6f), energy = Explosion.Stick } }, null); Assert.Greater(r.chunks.Count, 0); Closed(r);
    }
    // The user's rule: it breaks where it was hit. Four places each; in each the nearest new face and the smallest pieces lie at the blow.
    [Test] public void It_breaks_where_it_was_hit()
    {
        var sets = new BreakSets(); foreach (var o in new[] { new Vector3(-1f, 1.4f, 0.15f), new Vector3(1.5f, 0.5f, 0.15f), new Vector3(0.1f, 2.1f, 0.15f), new Vector3(-1.9f, 0.8f, 0.15f) }) At("wall", BreakSets.Build(sets.Wall(new Vector3(4f, 2.2f, 0.3f), false), (x, z) => 0f), o, Vector3.back, 6f, 12f, 0.06f, 0.25f);
        foreach (var o in new[] { new Vector3(0f, 0.6f, 0f), new Vector3(0.45f, 0.35f, 0.1f), new Vector3(0.1f, 0.1f, 0.6f), new Vector3(-0.5f, 0.2f, 0.3f) }) { var g = BreakSets.One(sets.Boulder("Granite", 0.55f, 5)); At("boulder", g, g.parts[0].at + o, -o.normalized, 6f, 12f, 0.10f, 0.20f); }
        foreach (var o in new[] { new Vector3(0f, 0.02f, 0.15f), new Vector3(0.08f, 0.14f, 0.1f), new Vector3(-0.1f, -0.1f, 0.09f), new Vector3(0f, 0.16f, 0.09f) }) { var g = BreakSets.One(sets.Pot("pot")); At("pot", g, g.parts[0].at + o, new Vector3(-o.x, 0f, -o.z).normalized, 0.5f, 6f, 0.045f, 0.22f); }
        foreach (var o in new[] { new Vector3(0f, 0.6f, 0.003f), new Vector3(0.3f, 0.85f, 0.003f), new Vector3(-0.35f, 0.2f, 0.003f), new Vector3(0.1f, 0.05f, 0.003f) }) At("pane", BreakSets.One(sets.Pane(new Vector3(0f, 0.5f, 0f), 0.8f, 1f)), o, Vector3.back, 0.5f, 8f, 0.02f, 0.08f);
    }
    static void At(string what, BreakGraph g, Vector3 at, Vector3 way, float kg, float speed, float crackWithin, float smallWithin)
    {
        g.Prepare(); BreakResult r; int blows = 0; do { var l = Blow(at, way, kg, speed); l.sharp = 2f; r = g.Quick(new[] { l }, null); } while (r.chunks.Count == 0 && ++blows < 12); Assert.Greater(r.chunks.Count, 0, what + " holds"); if (g.parts[0] is BreakBody b && b.plans.Count > 0) at = g.parts[0].Out(b.plans[b.plans.Count - 1].at); float near = 9f;
        foreach (var c in r.chunks) foreach (var (part, own) in c.bits) { var l = new BreakLook(); part.Look(own, null, null, false, l); for (int i = 0; i < l.at.Count; i++) if (l.rest[i].w > 0.5f) near = Mathf.Min(near, (part.Out(l.at[i]) - at).magnitude); } Assert.Less(near, crackWithin, what + ": nearest crack, m, at " + at);
        var small = new List<BreakChunk>(r.chunks); small.Sort((a, c) => a.mass.CompareTo(c.mass)); int n = Mathf.Min(3, small.Count); float d = 0f; for (int i = 0; i < n; i++) d += (small[i].centre - at).magnitude / n; Assert.Less(d, smallWithin, what + ": smallest pieces, m, at " + at);
        // a loose thing was pushed by the engine already: its pieces add nothing in sum. From a standing one they take no more than the blow had.
        Vector3 P = default; foreach (var c in r.chunks) P += c.mass * c.velocity; Assert.Less(P.magnitude, g.anchored ? kg * speed * 1.01f : 0.02f * kg * speed, what + ": momentum");
    }
    [Test] public void Every_loose_piece_can_be_hit_again()
    {
        foreach (bool pot in new[] { true, false })
        {
            var g = pot ? BreakSets.One(new BreakSets().Pot("bowl")) : BreakSets.Build(new BreakSets().House(), (x, z) => 0f); g.Prepare(); var all = g.Run(new[] { new BreakLoad { kind = BreakLoadKind.Blast, at = pot ? g.parts[0].at + new Vector3(0f, 0.02f, 0.5f) : new Vector3(0.5f, 0.5f, 3f), way = Vector3.up, energy = 10f * Explosion.Stick } }, null).chunks; Assert.Greater(all.Count, 3); int again = 0;
            foreach (var c in all)
            {
                bool had = c.graph != null; var o = BreakGraph.Of(c); float kg = 0f; foreach (float m in o.mass) kg += m; Assert.AreEqual(c.mass, kg, 0.02f * c.mass + 1e-4f, "mass"); Assert.Less((o.Centre() - c.centre).magnitude, 0.02f, "middle"); for (int k = 0; k < c.bits.Count; k++) { var own = o.Own(o.parts.IndexOf(c.bits[k].part)); for (int i = 0; i < own.Length; i++) Assert.AreEqual(c.bits[k].own[i], own[i], "cells"); }
                if (!had && !c.bits[0].part.stuff.Grain) Assert.IsFalse(o.Breaks, "a sherd that is too small is asked"); foreach (var kind in new[] { BreakLoadKind.Blow, BreakLoadKind.Blast, BreakLoadKind.Weaken }) { var r = o.Quick(new[] { new BreakLoad { kind = kind, at = c.centre + 0.05f * Vector3.up, way = Vector3.down, mass = 8f, speed = 12f, sharp = 2f, reach = 0.2f, energy = kind == BreakLoadKind.Weaken ? 0.5f : Explosion.Stick } }, null); if (r.chunks.Count > 1) again++; if (r.all) break; }
            }
            if (!pot) Assert.Greater(again, 0, "nothing of a house breaks again");
        }
    }
    [Test] public void Kegs_go_off_one_after_the_other_and_tip_over_farther_out()
    {
        // three that are due in the same frame, 60 a second
        float next = 0f, last = -1f; var left = new List<float> { 0f, 0f, 0f }; for (float now = 5f; now < 6f; now += 1f / 60f) for (int i = left.Count - 1; i >= 0; i--) { left[i] -= 1f / 60f; if (left[i] > 0f) continue; float w = Chain.Wait(next, now); if (w > 0f) { left[i] = w; continue; } if (last > 0f) Assert.GreaterOrEqual(now - last, 0.05f); last = now; next = now + Chain.Apart; left.RemoveAt(i); } Assert.AreEqual(0, left.Count); Assert.AreEqual(0f, Chain.Wait(900f, 1f), "a time from an earlier Play holds them back");
        // what it takes to lift a keg (half 13 x 17 cm) over its edge, rad/s round that edge; what the blast gives it there
        float R = 0.13f, H = 0.17f, own = R * R / 4f + H * H / 3f, edge = own + R * R + H * H, need = Mathf.Sqrt(2f * 9.81f * (Mathf.Sqrt(R * R + H * H) - H) / edge); float Gets(float r, float a) { float v = Explosion.Push(Explosion.Stick, r) * 4f * R * H / 9.5f; return (v * H + Chain.Tip(v, a) * 2f * H) / edge; }
        Assert.Greater(Gets(5.5f, 0f), 1.1f * need); Assert.Less(Gets(11f, 0.5f), need); int rolls = 0; for (int i = 0; i < 100; i++) { float a = Mathf.Abs(Chain.Aside((i + 0.5f) / 100f)); Assert.LessOrEqual(a, 1.31f); if (a > 0.8f) rolls++; } Assert.That(rolls, Is.InRange(65, 85));
        // at 5.5 m from a stick it hardly ever bursts, just outside of where it goes off often
        float share = Explosion.Push(Explosion.Stick, 5.5f) / Chain.Needs(true, 1f); Assert.Less(Chain.Bursts(share / Chain.Own(0f)), 0.1f); Assert.Greater(Chain.Bursts(share), 0f); Assert.Greater(Chain.Bursts(0.96f), 0.4f); Assert.AreEqual(0f, Chain.Bursts(0.4f));
        // once on its side it rolls 1 to 1.7 m: speed over damping, which works on a third of what moves
        float throws = Explosion.Push(Explosion.Stick, 5.5f) * 4f * 0.13f * 0.17f / 9.5f; foreach (float a in new[] { 0f, 0.9f, 1.3f }) Assert.That(Chain.Roll(throws, a) / (Chain.Slows / 3f), Is.InRange(1f, 1.7f)); Assert.Less(Chain.Roll(0.5f * throws, 1f), Chain.Roll(throws, 1f));
    }
    [Test] public void A_row_of_kegs_goes_off_outwards()
    {
        // each one also hears of those that went off before it, and takes the sooner of the two
        var u = new System.Random(5); for (int n = 0; n < 300; n++)
        {
            float gap = 0.6f + 2.5f * (float)u.NextDouble(); var due = new float[4]; for (int i = 0; i < 4; i++) due[i] = Chain.Delay(true, 1f + gap * i, (float)u.NextDouble()); for (int i = 0; i < 4; i++) { for (int k = i + 1; k < 4; k++) { Assert.Less(due[i], due[k], "a farther one goes first"); due[k] = Mathf.Min(due[k], due[i] + Chain.Delay(true, gap * (k - i), (float)u.NextDouble())); } }
        }
    }
    [Test] public void A_splitting_boulder_shows_its_crack_first_and_blasts_scale()
    {
        var d = new BreakSets().Boulder("Granite", 0.55f, 11); var g = BreakSets.One(d); g.Prepare(); g.Quick(new[] { new BreakLoad { kind = BreakLoadKind.Blow, at = d.at + new Vector3(0.03f, 0.55f, 0.02f), way = Vector3.down, mass = 20f, speed = 14f, sharp = 2f } }, null);
        Assert.IsNotNull(g.soon, "no crack before the pieces"); Assert.Greater(g.soon[g.soon.Length - 1].crack.w, 0.5f, "the crack does not run through");
        Assert.AreEqual(Mathf.Pow(10f, 1f / 3f), Explosion.Reach(100f * Explosion.Stick) / Explosion.Reach(10f * Explosion.Stick), 0.01f, "reach is not the cube root of the energy");
    }
    [Test] public void A_bottle_goes_to_small_splinters_at_the_blow_and_long_shards_and_keeps_its_neck()
    {
        foreach (float at in new[] { 0.03f, 0.5f, 0.95f })
        {
            var p = new BottlePattern(at, 5u); float wide = Bottle.Wide; for (int i = 2; i < Bottle.Profile.Length; i++) { Vector2 a0 = Bottle.Profile[i - 1], b0 = Bottle.Profile[i]; if (a0.y <= p.height && b0.y > p.height) { wide = Mathf.Lerp(a0.x, b0.x, (p.height - a0.y) / (b0.y - a0.y)); break; } } var hit = new Vector3(wide, p.height, 0f);      // on the glass: the shoulder is narrower
             float kg = 0f, near = 0f, far = 0f; int necks = 0, a = 0, b = 0; foreach (var s in p.shards) { kg += s.mass; if (s.neck) necks++; if (s.neck || s.bottom) continue; if ((s.middle - hit).magnitude < 0.015f) { near += s.size; a++; } if ((s.middle - hit).magnitude > 0.06f) { far += s.size; b++; } }
            Assert.AreEqual(1, necks); Assert.That(kg, Is.InRange(0.35f, 0.5f), "glass is lost or there twice"); Assert.Greater(a, 4); Assert.Greater(far / b, 3f * near / a, "no smaller at the blow");
        }
    }
    static void Closed(BreakResult r)
    {
        foreach (var c in r.chunks) foreach (var (part, own) in c.bits)
        {
            var l = new BreakLook(); part.Look(own, null, null, false, l); var id = new List<Vector3>(); var grid = new Dictionary<(int, int, int), List<int>>(); var name = new int[l.at.Count]; for (int i = 0; i < name.Length; i++) { var p = l.at[i]; int x = Mathf.FloorToInt(p.x * 1000f), y = Mathf.FloorToInt(p.y * 1000f), z = Mathf.FloorToInt(p.z * 1000f), f = -1; for (int a = -1; a <= 1 && f < 0; a++) for (int b = -1; b <= 1 && f < 0; b++) for (int d = -1; d <= 1 && f < 0; d++) if (grid.TryGetValue((x + a, y + b, z + d), out var o)) foreach (int j in o) if ((id[j] - p).sqrMagnitude < 1e-9f) { f = j; break; } if (f < 0) { f = id.Count; id.Add(p); if (!grid.TryGetValue((x, y, z), out var o)) grid[(x, y, z)] = o = new List<int>(); o.Add(f); } name[i] = f; }
            var edges = new Dictionary<(int, int), int>(); for (int i = 0; i < l.tri.Count; i += 3) for (int j = 0; j < 3; j++) { int a = name[l.tri[i + j]], b = name[l.tri[i + (j + 1) % 3]]; if (a == b) continue; edges.TryGetValue((a, b), out int n); edges[(a, b)] = n + 1; edges.TryGetValue((b, a), out n); edges[(b, a)] = n - 1; } int open = 0; foreach (int n in edges.Values) if (n != 0) open++; Assert.AreEqual(0, open, part.name); var h = new List<BreakHull>(); part.Hulls(own, 6, h); Assert.Greater(h.Count, 0); foreach (var q in h) Assert.Less(q.tri.Count / 3, 255);
        }
    }
}
