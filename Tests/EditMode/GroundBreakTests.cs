using System;
using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
// What a blast does to the ground: Scripts/Break/GroundCrater.cs. Measured on the density field as the terrain is built from it, half a metre between voxels, as in the game.
public class GroundBreakTests
{
    // outside Unity (a plain console program) there is another way to make a ScriptableObject
    internal static Func<Type, object> Maker = t => ScriptableObject.CreateInstance(t); internal static Action<UnityEngine.Object> Gone = UnityEngine.Object.DestroyImmediate;

    sealed class Hill : DensityField { public float lean; public override float Sample(Vector3 p, float fw) => p.x * lean - p.y; protected override void OnValidate() { } }

    sealed class Land : IDisposable
    {
        public Hill rock; public ModifiedDensityField field; public TerrainModificationCache edits;
        public Land(float lean = 0f, float cell = 0.5f) { rock = (Hill)Maker(typeof(Hill)); rock.lean = lean; edits = new TerrainModificationCache(cell); field = (ModifiedDensityField)Maker(typeof(ModifiedDensityField)); field.source = rock; field.caches = new[] { edits }; }
        public void Dispose() { Gone(field); Gone(rock); }
        public float Height(float x, float z) { float a = x * rock.lean + 8f, b = a - 20f; for (float y = a; y > b; y -= 0.1f) if (field.Sample(new Vector3(x, y, z)) > 0f) { float lo = y, hi = y + 0.1f; for (int i = 0; i < 12; i++) { float m = 0.5f * (lo + hi); if (field.Sample(new Vector3(x, m, z)) > 0f) lo = m; else hi = m; } return lo; } return b; }
        // what is missing and what lies there, m3, within a square of 2 * half
        public void Measure(float half, out float gone, out float lying, out float deepest) { gone = lying = deepest = 0f; const float h = 0.2f; for (float x = -half; x <= half; x += h) for (float z = -half; z <= half; z += h) { float d = Height(x, z) - x * rock.lean; if (d < 0f) gone -= d * h * h; else lying += d * h * h; deepest = Mathf.Min(deepest, d); } }
    }

    static GroundCrater Blast(Land l, GroundKind k, float sticks, float buriedShare = 0.5f, float size = 2f, int seed = 3)
    {
        float e = sticks * 0.9e6f; var c = new GroundCrater { at = Vector3.down * (buriedShare * GroundSize.BestDepth * size * GroundSize.CubeRoot(e)), energy = e, size = size, seed = seed, stuff = GroundStuff.Of(k), field = l.field, edits = l.edits, cell = l.edits.voxelSize };
        Assert.IsTrue(c.Plan()); c.Write(); c.Throw(700, 500, 6); return c;
    }

    [Test] public void As_much_lies_round_the_hole_as_came_out_of_it()
    {
        foreach (var k in new[] { GroundKind.Soil, GroundKind.Sand, GroundKind.Gravel }) using (var l = new Land())
        {
            var c = Blast(l, k, 10f); float want = c.volumeOut * c.stuff.swell * 0.9f; Assert.AreEqual(want, c.volumeLying + c.volumeClods, 0.25f * want, k + " as planned");
            l.Measure(3.2f * c.radius, out float gone, out float lying, out _); Assert.AreEqual(c.volumeOut, gone, 0.2f * c.volumeOut, k + ": the hole in the terrain itself"); Assert.Greater(lying, 0.5f * gone, k + ": raised round it"); Assert.Less(lying, 1.2f * gone, k.ToString());
        }
    }

    [Test] public void Rock_hardly_gives_and_sand_is_wide_and_shallow()
    {
        float[] deep = new float[5], wide = new float[5], gone = new float[5]; foreach (GroundKind k in Enum.GetValues(typeof(GroundKind))) using (var l = new Land()) { var c = Blast(l, k, 10f); wide[(int)k] = c.radius; l.Measure(3.2f * c.radius, out gone[(int)k], out _, out deep[(int)k]); }
        int soil = (int)GroundKind.Soil, sand = (int)GroundKind.Sand, rock = (int)GroundKind.Rock;
        Assert.Less(deep[soil], -0.5f); Assert.Greater(deep[rock], 0.45f * deep[soil], "rock is a scar"); Assert.Less(gone[rock], 0.15f * gone[soil]); Assert.Greater(wide[sand], wide[soil]); Assert.Greater(deep[sand] / wide[sand], deep[soil] / wide[soil], "sand is shallower for its width");
    }

    [Test] public void It_grows_with_the_cube_root_of_the_charge_and_with_burial()
    {
        var s = GroundStuff.Of(GroundKind.Soil); GroundSize.Hole(1e6f, 0f, s, out float r1, out _); GroundSize.Hole(8e6f, 0f, s, out float r8, out _); Assert.AreEqual(2f, r8 / r1, 0.01f);
        GroundSize.Hole(GroundSize.Tnt, 0f, s, out float one, out _); Assert.AreEqual(0.4f, one, 0.01f, "a kilogram of TNT on the ground: 0.8 m across"); GroundSize.Hole(GroundSize.Tnt, GroundSize.BestDepth, s, out float best, out _); Assert.Greater(best, 1.6f * one); GroundSize.Hole(GroundSize.Tnt, 1.3f, s, out float under, out _); Assert.AreEqual(0f, under);
        GroundSize.Hole(GroundSize.Tnt, -1f, s, out float air, out _); Assert.AreEqual(0f, air);
    }

    [Test] public void Loose_sides_are_not_steeper_than_they_can_lie()
    {
        foreach (var k in new[] { GroundKind.Sand, GroundKind.Gravel }) using (var l = new Land(0.15f))
        {
            var c = Blast(l, k, 10f, 1f, 3f); float worst = 0f; const float h = 0.5f; for (float x = -2.5f * c.radius; x < 2.5f * c.radius; x += h) for (float z = -2.5f * c.radius; z < 2.5f * c.radius; z += h) { float a = l.Height(x, z), dx = (l.Height(x + h, z) - a) / h, dz = (l.Height(x, z + h) - a) / h; worst = Mathf.Max(worst, Mathf.Sqrt(dx * dx + dz * dz)); }
            Assert.Less(Mathf.Atan(worst) * Mathf.Rad2Deg, c.stuff.rest + 4f, k.ToString());
        }
    }

    [Test] public void A_big_hole_is_not_a_small_one_blown_up()
    {
        foreach (var k in new[] { GroundKind.Soil, GroundKind.Rock }) using (var a = new Land()) using (var b = new Land())
        {
            GroundCrater At(Land l, float sticks) { var c = new GroundCrater { at = Vector3.up * 0.04f, energy = sticks * 0.9e6f, size = 3f, seed = 5, stuff = GroundStuff.Of(k), field = l.field, edits = l.edits }; Assert.IsTrue(c.Plan()); c.Write(); c.Throw(c.Lumps, c.Grains, 6); return c; }
            GroundCrater one = At(a, 1f), many = At(b, 1000f); Assert.AreEqual(10f, many.radius / one.radius, 0.5f, "a thousand times the energy, ten times as wide; the few centimetres under the charge cost the small one a little"); if (k == GroundKind.Soil) Assert.Less(many.depth / many.radius, 0.9f * one.depth / one.radius, "flatter");
            Assert.Greater(many.clods[0].size, 3f * one.clods[0].size); Assert.Greater(many.slabs, 8); Assert.LessOrEqual(many.clods.Length, 2500, "for the graphics card"); b.Measure(1.2f * many.radius, out float gone, out _, out float deep); Assert.Less(deep, -0.7f * many.depth); Assert.AreEqual(many.volumeOut, gone, 0.2f * many.volumeOut);
            foreach (var o in many.clods) Assert.Less(o.size, 2.5f); for (int i = 0; i < many.staying; i++) { var o = many.clods[i]; Assert.AreEqual(0.22f * o.size, o.rest.y - b.Height(o.rest.x, o.rest.z), 0.06f, k + " " + i); }
        }
    }

    [Test] public void A_slow_charge_throws_less_far()
    {
        float Far(float heave) { using (var l = new Land()) { var c = new GroundCrater { at = Vector3.down, energy = 9e7f, size = 3f, seed = 5, heave = heave, stuff = GroundStuff.Of(GroundKind.Soil), field = l.field, edits = l.edits }; Assert.IsTrue(c.Plan()); c.Write(); c.Throw(c.Lumps, c.Grains, 6); float s = 0f; for (int i = 0; i < c.staying; i++) s += new Vector2(c.clods[i].rest.x, c.clods[i].rest.z).magnitude / c.staying; return s / c.radius; } }
        Assert.Less(Far(1f), 0.85f * Far(0f));
    }

    [Test] public void Every_lump_ends_on_the_ground([Values(0f, 0.5f)] float lean)
    {
        foreach (var k in new[] { GroundKind.Soil, GroundKind.Rock }) using (var l = new Land(lean))
        {
            var c = Blast(l, k, 5f); Assert.Greater(c.staying, 60); float further = 0f;
            for (int i = 0; i < c.staying; i++) { var o = c.clods[i]; float d = o.rest.y - l.Height(o.rest.x, o.rest.z); Assert.AreEqual(0.22f * o.size, d, 0.04f, k + " " + i); Assert.Greater(o.land, o.start); further = Mathf.Max(further, new Vector2(o.rest.x, o.rest.z).magnitude); }
            Assert.Greater(further, 4f * c.radius); Assert.Less(further, 70f);
        }
    }

    [Test] public void A_second_blast_in_the_hole_digs_on()
    {
        using (var l = new Land()) { Blast(l, GroundKind.Soil, 10f); float first = l.Height(0f, 0f); var c = new GroundCrater { at = new Vector3(0f, first + 0.05f, 0f), energy = 9e6f, size = 2f, seed = 9, stuff = GroundStuff.Of(GroundKind.Soil), field = l.field, edits = l.edits }; Assert.IsTrue(c.Plan()); c.Write(); Assert.Less(l.Height(0f, 0f), first - 0.15f); }
    }

    // As GroundBreakLab has it: two felled trunks on soil, WoodWorld on GroundHeights. A blast under one log: it lies in the hole, the other never wakes
    [Test] public void A_log_over_a_new_hole_lies_on_the_new_ground()
    {
        using (var l = new Land())
        {
            var h = new GroundHeights(l.field, Vector3.zero, 40f, 40f); var w = new WoodWorld { ground = h.At };
            WoodShape Trunk() { LSystems.LSystemParser.TryParse(GroundLogs.Trunk(6.5f, 0.18f), out var g, out var bad); Assert.AreEqual(0, bad.Count); var s = new ShrubBuildSettings { heightRange = new Vector2(6.5f, 6.5f) }; return new WoodShape(ShrubBuild.BuildFromSkeleton(LSystems.TurtleInterpreter.Build(new LSystems.LSystemRewriter().Rewrite(g, 0, 1u, 0u), ShrubBuild.Turtle), s, 1u, false, null, default), WoodKind.Oak, w.settings); }
            int a = w.Add(Trunk(), new Vector3(-3f, h.At(-3f, 0f) - 0.05f, 0f), Quaternion.identity, 1f, 1u), b = w.Add(Trunk(), new Vector3(3f, h.At(3f, 9f) - 0.05f, 9f), Quaternion.identity, 1f, 2u);
            Assert.IsTrue(GroundLogs.Lay(w, a, Vector3.right)); Assert.IsTrue(GroundLogs.Lay(w, b, Vector3.left)); var t = w.Tree(a); var far = w.Tree(b); Assert.IsFalse(t.Awake || far.Awake, "they lie");
            int n = 0; foreach (int i in Log(t)) { n++; Assert.Less(Mathf.Abs(Over(t, i)), 0.3f, "on level ground, rod " + i); } Assert.Greater(n, 3);
            var tip = t.PointAt(3, 0.5f); var c = Blast(l, GroundKind.Soil, 20f, 0.5f, 3f); Assert.Greater(c.radius, 1.5f); Assert.Less(l.Height(tip.x, tip.z), -0.5f, "the hole is under the log"); var box = new Bounds(c.foot, Vector3.one * (6f * c.radius)); h.Forget(box); w.Moved(box);
            Assert.IsTrue(t.Awake, "it hears of it"); Assert.IsFalse(far.Awake, "that one does not"); float was = Low(t); for (int i = 0; i < 1200 && t.Awake; i++) w.Step(1f / 60f); Assert.IsFalse(t.Awake, "it lies again"); Assert.Less(Low(t), was - 0.2f, "deeper");
            float near = 9f; foreach (int i in Log(t)) for (float u = 0f; u <= 1f; u += 0.25f) { Vector3 p = t.PointAt(i, u); float gap = p.y - t.rods[i].radius - l.Height(p.x, p.z); near = Mathf.Min(near, gap); Assert.Greater(gap, -0.35f, "not in the ground, rod " + i); } Assert.Less(near, 0.1f, "it touches the ground");
            for (float x = -5f; x < 5f; x += 0.37f) for (float z = -4f; z < 4f; z += 0.53f) Assert.AreEqual(l.Height(x, z), h.At(x, z), 0.35f, "the heights are those of the field");

            System.Collections.Generic.List<int> Log(WoodTree o) { var all = new System.Collections.Generic.List<int>(); for (int i = 0; i < o.shape.count; i++) if (o.rods[i].mass > 0f && o.Root(i) != 0) all.Add(i); return all; }
            float Over(WoodTree o, int i) { Vector3 p = o.PointAt(i, 0.5f); return p.y - o.rods[i].radius - l.Height(p.x, p.z); } float Low(WoodTree o) { float y = 9f; foreach (int i in Log(o)) y = Mathf.Min(y, o.PointAt(i, 0.5f).y); return y; }
        }
    }

    // Two blasts 2 m apart: 3 s later no stone of the first hangs over the new hole or sticks half in its rim. Then somebody digs, and somebody fills
    [Test] public void Stones_of_an_older_blast_follow_the_ground([Values(0f, 0.5f)] float lean)
    {
        foreach (var k in new[] { GroundKind.Soil, GroundKind.Sand, GroundKind.Rock }) using (var l = new Land(0.4f * lean))
        {
            GroundCrater At(float x, float sticks, int seed) { var c = new GroundCrater { at = new Vector3(x, x * l.rock.lean + 0.05f, 0f), energy = sticks * 0.9e6f, size = 3f, seed = seed, stuff = GroundStuff.Of(k), field = l.field, edits = l.edits }; Assert.IsTrue(c.Plan()); c.Write(); c.Throw(c.Lumps, c.Grains, 6); return c; }
            GroundCrater one = At(0f, 5f, 3); int first = Wrong(one, false); var two = At(2f, 5f, 8); int hang = Wrong(one, false); Assert.Greater(hang, k == GroundKind.Rock ? 1 : 20, k + ": without it they hang there"); Assert.Less(first, 3);
            void Stir(GroundCrater hole, Bounds b, float within) { var s = new GroundStir { where = b, field = l.field, seed = 4, hole = hole }; int moved = 0; float far = 0f; foreach (var m in s.Of(one.clods, one.staying, one.slabs, 30f, one.stuff, null)) { var c = m.c; if (m.flies) { Assert.Less(c.land, within, "it is down soon"); far = Mathf.Max(far, (c.rest - c.from).magnitude); Assert.Less((c.from - one.clods[m.i].rest).magnitude, 0.1f, "it leaves from where it lay"); c.start += 30f; c.land += 30f; } one.clods[m.i] = c; moved++; } Assert.Greater(moved, 5); Assert.Less(far, 25f); }
            var all = two.changed; all.Expand(1f); all.Encapsulate(new Bounds(two.foot, Vector3.one * (2f * GroundStir.Reach * two.radius))); Stir(two, all, 3f); Assert.AreEqual(0, Wrong(one, true), k + ": after the second blast");
            float soot = 0f, left = 0f; for (int y = 0; y < GroundCrater.N; y++) for (int x = 0; x < GroundCrater.N; x++) { Vector3 d = Vector3.zero; float a = ((x + 0.5f) / GroundCrater.N * 2f - 1f) * one.half, b = ((y + 0.5f) / GroundCrater.N * 2f - 1f) * one.half; d = one.World(a, b, 0f) - two.foot; if (d.magnitude < 0.5f * two.radius) soot += one.dirt[y * GroundCrater.N + x]; } new GroundStir { where = all, field = l.field, hole = two }.Wipe(one);
            for (int y = 0; y < GroundCrater.N; y++) for (int x = 0; x < GroundCrater.N; x++) { float a = ((x + 0.5f) / GroundCrater.N * 2f - 1f) * one.half, b = ((y + 0.5f) / GroundCrater.N * 2f - 1f) * one.half; if ((one.World(a, b, 0f) - two.foot).magnitude < 0.5f * two.radius) left += one.dirt[y * GroundCrater.N + x]; } if (k != GroundKind.Rock) Assert.Less(left, 0.35f * soot, k + ": the old dirt has gone with the ground");
            var spot = new Vector3(-2.5f, -2.5f * l.rock.lean, 0.5f); for (int i = 0; i < 3; i++) l.edits.Stamp(spot, 2f, 0.4f, 1e3f, 0f); Stir(null, new Bounds(spot, Vector3.one * 7f), 3f); Assert.AreEqual(0, Wrong(one, true), k + ": after digging");
            for (int i = 0; i < 3; i++) l.edits.Stamp(spot, 2f, -0.5f, 1e3f, 0f); Stir(null, new Bounds(spot, Vector3.one * 7f), 3f); Assert.AreEqual(0, Wrong(one, true), k + ": after filling");

            // more than 3 cm off the place where a lump lies, and not wholly under the ground
            int Wrong(GroundCrater c, bool slabs) { int n = 0; for (int i = 0; i < c.clods.Length; i++) { bool slab = i >= c.clods.Length - c.slabs; if (i >= c.staying && !(slab && slabs)) continue; var o = c.clods[i]; if (((int)(o.stay + 0.5f) & 1) == 0) continue; Vector3 p = o.rest; if (l.field.Sample(p + Vector3.up * (0.5f * o.size)) > 0f) continue; var q = new GroundCrater { field = l.field, cell = 0.5f, up = Vector3.up }; bool there = q.Down(ref p); if (!there || Mathf.Abs(o.rest.y - p.y - GroundStir.Off(o, slab)) > 0.03f + 1e-4f) n++; } return n; }
        }
    }

    [Test] public void A_boulder_dents_soil_and_not_rock()
    {
        using (var l = new Land())
        {
            GroundCrater Fall(GroundKind k) => new GroundCrater { at = Vector3.zero, energy = 60000f, dent = true, width = 1.2f, seed = 2, stuff = GroundStuff.Of(k), field = l.field, edits = l.edits };
            Assert.IsFalse(Fall(GroundKind.Rock).Plan()); var c = Fall(GroundKind.Soil); Assert.IsTrue(c.Plan()); c.Write(); Assert.Less(l.Height(0f, 0f), -0.08f);
        }
    }

    [Test] public void Everyone_who_listens_to_digs_hears_of_it()
    {
        var m = new TerrainModificationSystem(0.5f, 20f); Bounds got = default; bool physics = false; m.RegionModified += (b, p) => { got = b; physics = p; }; var want = new Bounds(new Vector3(3f, -1f, 2f), new Vector3(12f, 4f, 12f)); GroundTell.Changed(m, want); Assert.IsTrue(physics); Assert.AreEqual(want.center, got.center); Assert.AreEqual(want.size, got.size); Assert.IsTrue(m.physical.IsEmpty, "without stamping anything");
    }

    // as TerrainModificationSystem will have them (GroundTell)
    sealed class NewCalls { public TerrainModificationCache physical; public int sets, marks; public void SetVoxels(Vector3Int min, int nx, int ny, int nz, float[] totals, bool affectsPhysics = true) { sets++; int i = 0; for (int z = 0; z < nz; z++) for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++, i++) if (!float.IsNaN(totals[i])) { Vector3 p = (Vector3)(min + new Vector3Int(x, y, z)) * physical.voxelSize; physical.Stamp(p, 1e-9f, physical.SampleDelta(p) - totals[i], 1e9f, 0f); } } public void MarkChanged(Bounds region, bool affectsPhysics = true) => marks++; }

    // The real calls: the hole is that of the same blast written at once; while the terrain holds its digging it has not landed, and then it lands whole
    [Test] public void The_terrain_takes_a_hole_also_while_it_holds()
    {
        using (var a = new Land(0.2f)) using (var b = new Land(0.2f))
        {
            var to = new TerrainModificationSystem(0.5f, 20f) { baseField = b.rock, maxDepth = 1000f }; b.edits = to.physical; b.field.caches = new[] { to.physical }; int told = 0; to.RegionModified += (r, physics) => { if (physics) told++; }; Assert.IsTrue(GroundTell.Waits(to));
            GroundCrater C(Land l, bool waits) => new GroundCrater { at = new Vector3(0f, -0.8f, 0f), energy = 9e6f, size = 2f, seed = 4, stuff = GroundStuff.Of(GroundKind.Soil), field = l.field, edits = l.edits, waits = waits }; GroundCrater x = C(a, false), y = C(b, true); Assert.IsTrue(x.Plan()); x.Write(); Assert.IsTrue(y.Plan()); y.Write();
            to.Hold(); GroundTell.Set(to, y.from, y.count, y.totals); Assert.IsFalse(y.Landed); Assert.AreEqual(0, told); to.Release(); Assert.IsTrue(y.Landed); Assert.AreEqual(1, told);
            for (float p = -4f; p <= 4f; p += 0.37f) for (float q = -4f; q <= 4f; q += 0.41f) Assert.AreEqual(a.Height(p, q), b.Height(p, q), 2e-3f);
        }
    }

    [Test] public void A_hole_handed_over_is_the_hole_written_at_once()
    {
        using (var a = new Land(0.2f)) using (var b = new Land(0.2f))
        {
            var calls = new NewCalls { physical = b.edits }; Assert.IsTrue(GroundTell.Waits(calls)); GroundTell.Changed(calls, default); Assert.AreEqual(1, calls.marks);
            for (int turn = 0; turn < 2; turn++)       // the second into the first
            {
                GroundCrater C(Land l, bool waits) => new GroundCrater { at = new Vector3(0.4f * turn, -0.8f, 0f), energy = 9e6f, size = 2f, seed = 4 + turn, stuff = GroundStuff.Of(GroundKind.Soil), field = l.field, edits = l.edits, waits = waits }; GroundCrater x = C(a, false), y = C(b, true);
                Assert.IsTrue(x.Plan()); x.Write(); x.Throw(200, 50, 6); float before = b.Height(0f, 0f); Assert.IsTrue(y.Plan()); y.Write(); y.Throw(200, 50, 6); Assert.AreEqual(before, b.Height(0f, 0f), 1e-6f, "nothing before it is handed over"); Assert.IsFalse(y.Landed);
                GroundTell.Set(calls, y.from, y.count, y.totals); Assert.IsTrue(y.Landed); Assert.AreEqual(x.staying, y.staying); for (int i = 0; i < x.staying; i++) Assert.Less((x.clods[i].rest - y.clods[i].rest).magnitude, 0.03f, "lump " + i);
                for (float p = -4f; p <= 4f; p += 0.37f) for (float q = -4f; q <= 4f; q += 0.41f) Assert.AreEqual(a.Height(p, q), b.Height(p, q), 2e-3f);
            }
            Assert.AreEqual(2, calls.sets);
        }
    }

    [Test] public void A_clod_is_a_closed_block_of_flat_faces([Values(0f, 0.5f)] float kindOrStone)
    {
        var p = new System.Collections.Generic.List<Vector3>(); var n = new System.Collections.Generic.List<Vector3>(); var t = new System.Collections.Generic.List<int>();
        for (int kind = 0; kind < 8; kind++)
        {
            GroundMeshes.Shape(kind, kind != 3 && kind != 4, kindOrStone > 0f, p, n, t); float vol = 0f, wide = 0f; var whole = Vector3.zero;
            for (int i = 0; i < t.Count; i += 3) { Vector3 a = p[t[i]], b = p[t[i + 1]], c = p[t[i + 2]], f = Vector3.Cross(b - a, c - a); whole += f; vol += Vector3.Dot(a, f) / 6f; Assert.GreaterOrEqual(Vector3.Dot(n[t[i]], f), -1e-6f); wide = Mathf.Max(wide, a.magnitude); }
            Assert.Less(whole.magnitude, 1e-3f, "closed " + kind); Assert.That(vol, Is.InRange(0.15f, 0.6f), "volume " + kind); Assert.Less(wide, 0.85f, "corner " + kind); Assert.Less(t.Count / 3, 90);
        }
    }

    [Test] public void The_first_dirt_covers_the_place_of_the_hole()
    {
        var all = GroundSpray.Make(); Assert.AreEqual(GroundSpray.Count, all.Length); const int k = 24; var seen = new bool[k * k]; float t = 0.25f;
        foreach (var o in all) { Assert.Less(o.land, GroundSpray.Lasts); Assert.Greater(o.land, o.start); if (o.start > t) continue; Vector3 q = o.from + o.speed * (t - o.start); for (int y = 0; y < k; y++) for (int x = 0; x < k; x++) { float a = (x + 0.5f) / k * 2f - 1f - q.x, b = (y + 0.5f) / k * 2f - 1f - q.y; if (a * a + b * b < 0.16f * o.size * o.size) seen[y * k + x] = true; } }
        int hit = 0, of = 0; for (int y = 0; y < k; y++) for (int x = 0; x < k; x++) { float a = (x + 0.5f) / k * 2f - 1f, b = (y + 0.5f) / k * 2f - 1f; if (a * a + b * b > 0.8f) continue; of++; if (seen[y * k + x]) hit++; } Assert.Greater(hit, 0.7f * of, "seen from above, soon after the flash");
    }

    // The cover's box is drawn in the frame of the hole. That one is mirrored, so the far sides, the only ones that lie behind the ground, count as fronts: the shader must not cull those, or nothing is seen
    [Test] public void The_cover_keeps_the_far_sides_of_its_box([Values(0f, 0.4f, 2.5f)] float lean)
    {
        using (var land = new Land(lean))
        {
            var c = new GroundCrater { at = Vector3.zero, energy = 6e6f, size = 2f, seed = 4, stuff = GroundStuff.Of(GroundKind.Soil), field = land.field, edits = land.edits }; Assert.IsTrue(c.Plan()); Assert.Less(Vector3.Dot(Vector3.Cross(c.u, c.v), c.n), -0.99f);
            string shader = System.IO.File.ReadAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Here()), "../../Shaders/Break/GroundCover.shader")); StringAssert.Contains("Cull Back ZWrite Off ZTest GEqual", shader); StringAssert.DoesNotContain("Cull Front ZWrite", shader);
        }
        static string Here([System.Runtime.CompilerServices.CallerFilePath] string f = "") => f;
    }
    [Test] public void Ground_nobody_has_named_is_soil() { Assert.AreEqual(GroundKind.Soil, GroundStuff.Of(null, 0f).kind); Assert.AreEqual(GroundKind.Sand, GroundStuff.Of(null, 0.05f).kind); Assert.AreEqual(GroundKind.Rock, GroundStuff.Of(null, 1f).kind); }

    [Test] public void A_clod_is_as_long_as_the_shader_thinks() => Assert.AreEqual(GroundClod.Stride, Marshal.SizeOf<GroundClod>());
    [Test] public void Half_floats_are_right() { foreach (float f in new[] { 0f, 1f, -2.5f, 0.1f, 1e-6f, 1234.5f, -0.0003f }) Assert.AreEqual(f, Mathf.HalfToFloat(GroundCrater.Half(f)), Mathf.Abs(f) * 0.001f + 1e-7f); }
}
}
