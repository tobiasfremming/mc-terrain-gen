using System;
using System.Collections.Generic;
using UnityEngine;

// What a stone is good for, measured from its shape. Lengths in metres, angles in degrees.
public struct StoneShape
{
    public string name; public float mass, length, width, thick, full;       // full: how much of its outline, seen flat, is filled; 1: no bay in it
    public float edge, angle, sharp;        // the longest keen edge: its length, how wide it opens, 0..1 how well it cuts now
    public float strong;                    // the longest edge of up to 75 degrees: for chopping and scraping
    public Vector3 at;                      // the middle of the keen edge, in the item's space
}
// One vertex as the graphics card gets it.
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] public struct StoneVertex { public Vector3 p, n; public Color32 c; public Vector4 at; }
// The skin of a stone, ready for a Mesh and an Item; made on a worker thread.
public sealed class StoneSkin
{
    public Vector3[] v, n; public Color32[] c; public Vector4[] at; public int[] t; public StoneVertex[] all; public List<Vector3> hull = new List<Vector3>(); public List<int> hullTris = new List<int>();
    public Vector3 lo, hi, middle, centre; public Quaternion turn = Quaternion.identity;      // a point p of the item lies at middle + turn * p in the stone's grid
    public StoneShape shape;
}

// A stone's own data (Item.origin): its kind, and once it has been worked its grid and cracks.
public sealed class StonePiece
{
    public RockKind kind; public StoneField field; public StoneShape shape; public bool worked; public float worn;      // worn: only grows; an edge is as blunt as what came since it was made
    public Vector3 middle; public Quaternion turn = Quaternion.identity;
    public float mass, dense;        // kg of the whole stone before the first blow; kg/m3 by that and by its grid: a stone never gets heavier by being worked
    public string style; public uint seed; public Vector3 half;       // how its mesh was made, for the grid

    public float Sharpness => shape.sharp; public float EdgeLength => shape.edge; public float EdgeAngle => shape.angle;
    public static StonePiece Of(Item i) => i?.origin as StonePiece;
    // For the label: what comes after the name and the weight.
    public static string About(Item i) { var s = Of(i); return s == null || !s.worked || s.shape.edge < 0.01f ? "" : $"   edge {s.shape.edge * 100f:0.#} cm, sharpness {s.shape.sharp * 100f:0} %"; }
}

public enum StoneTold { Flake, NoEdge, TooBlunt, TooDeep, Crumbles, Full }
public enum StoneBlow { Flake, Long, Trim, End, Halves }        // what comes off: Long a blade, Trim a tiny chip from the edge of a thin piece, End a whole end with a flat break, Halves a thin piece breaks across
public struct StonePlan { public StoneTold told; public StoneBlow blow; public StoneCrack crack; public float need, length; public Vector3 at; public float angle, depth, lean, after; }       // after: deg the edge has there when the flake is off

// The rules of breaking small stones. No scene and no Unity objects: tested offline, runs on any thread.
public static class Knap
{
    public const float Longest = 0.17f, Heaviest = 2.6f;        // m, kg: what one can hold and work
    public const float Keen = 50f;                              // deg: up to here an edge cuts
    public const float BluntFrom = 108f;                        // deg: at a wider angle the crack runs into the stone and nothing comes off
    public static bool Fits(Item i) => i != null && i.stoneMass > 0f && 2f * Mathf.Max(i.half.x, Mathf.Max(i.half.y, i.half.z)) <= Longest && i.stoneMass <= Heaviest;

    const float LenA = 2.8f, LenB = 0.09f, Bulb = 0.16f, Rise = 0.06f, Deep = 0.9f, LeanLen = 1f, LeanDeep = 0.006f, Cap = 0.009f;
    // kN a hammer can give.
    public static float Force(float mass, RockKind hammer) => Mathf.Clamp(2.4f * Mathf.Sqrt(Mathf.Max(mass, 0f) / 0.5f), 0.5f, 4.5f) * ((object)hammer != null ? Mathf.Lerp(0.3f, 1f, hammer.hammer) : 1f);

    // way: where the blow goes (in the grid); slanting in under the face it runs farther.
    // What a blow here would do. Where one strikes decides the size of the flake (distance to the edge, angle there); force only has to be enough.
    public static StonePlan Plan(StoneField f, Vector3 at, RockKind kind, float force, float worn, uint seed, Vector3 way = default, float blunt = BluntFrom)
    {
        var r = new StonePlan { told = StoneTold.NoEdge, at = at }; if (f.count >= StoneField.MostCracks) { r.told = StoneTold.Full; return r; }
        if (kind.breaks == RockBreaks.Crumbles) { r.told = StoneTold.Crumbles; r.crack = Pit(at, 0.0025f + 0.0006f * force, worn, seed); return r; }
        if (!StoneFast.Look(f, at, out var l)) return r; r.angle = l.angle; r.depth = l.depth;
        Vector3 side = Vector3.Cross(l.face, l.platform).normalized, inward = Vector3.Cross(side, l.platform); if (Vector3.Dot(inward, l.face) > 0f) inward = -inward;
        float through = Through(f, at, l.platform), body = Through(f, at + inward * 0.011f, l.platform);
        if (l.depth < 0.013f && body > 0f && body < 0.0135f) { Trim(f, ref r, l, side, inward, kind, worn, seed); return r; }
        if (l.depth > 0.012f && through > 0f && through < 3.3f * l.depth) { Across(f, ref r, l, side, inward, through, kind, force, worn, seed, way); if (r.told == StoneTold.Flake) return r; r.told = StoneTold.NoEdge; }
        // a blade: struck from a flat top, down a ridge
        float flat = Flat(f, at, l.platform, side, inward), ridge = flat * Ridge(f, l, side); if (flat > 0.5f) blunt = Mathf.Max(blunt, 112f);
        float len = Mathf.Clamp(l.depth * (LenA + LenB * (Mathf.Min(l.angle, 85f) - 45f)) * Mathf.Lerp(1f, 0.6f, Mathf.InverseLerp(90f, blunt, l.angle)), 0.006f, 0.12f); Vector3 outward = (l.face - l.platform * Vector3.Dot(l.face, l.platform)).normalized; float lean = r.lean = Mathf.Clamp01(-Vector3.Dot(way, outward) / 0.7f); len *= 1f + LeanLen * lean; if (l.depth > 0.003f) len = Mathf.Lerp(len * (1f + 0.6f * flat), Mathf.Clamp(0.04f + 6f * l.depth, 0.05f, 0.11f), ridge); r.length = len; r.need = (1f + 0.5f * lean) * 0.45f * Mathf.Pow(l.depth / 0.005f, 1.5f) * (1f + Mathf.Max(0f, l.angle - 60f) / 45f) * kind.tough;
        // the crack runs straight from the place struck to where the face has fallen away so far: broad flat scars, and a bulging face gets flatter with every blow
        if (!StoneFast.End(f, at, l, len, out var end, out float under)) return r; float sag = Mathf.Max(0f, under - Mathf.Min(Deep * l.depth + 0.002f + LeanDeep * lean, Mathf.Lerp(Cap, 0.0065f, ridge))); Vector3 a = end - at; len = a.magnitude; if (len < 0.003f) return r; a /= len; Vector3 o = l.face - a * Vector3.Dot(l.face, a); if (o.sqrMagnitude < 0.01f) return r; o = o.normalized; r.length = len;
        r.blow = len >= 0.055f && flat > 0.4f ? StoneBlow.Long : StoneBlow.Flake; float wide = 0.3f * len * len / l.depth;
        r.crack = new StoneCrack { p = at, a = a, o = o, w = Vector3.Cross(o, a), up = l.platform, length = len, sag = sag, depth = Rise * len, bulb = Bulb * l.depth, across = Mathf.Lerp(wide, Mathf.Min(wide, Mathf.Max(3.2f * l.depth, 0.025f * len * len / Mathf.Min(l.depth, Cap))), flat), taper = flat, ripple = kind.rings, seed = (seed % 97u) * 1.7f, sign = 1f, born = worn };
        r.after = 180f - Vector3.Angle(l.platform, o); r.told = l.angle > blunt ? StoneTold.TooBlunt : r.need > force ? StoneTold.TooDeep : StoneTold.Flake; return r;
    }
    // m of stone under a place, straight through; 0: none.
    static float Through(StoneField f, Vector3 at, Vector3 up) => StoneFast.Ray(f, at - up * 0.12f, up, 0.2f, out var low) ? Mathf.Max(0f, Vector3.Dot(at - low, up)) : 0f;
    // m the skin lies below a place, seen along `up`.
    static float Below(StoneField f, Vector3 at, Vector3 up) => StoneFast.Ray(f, at + up * 0.012f, -up, 0.04f, out var hit) ? Vector3.Dot(at - hit, up) : 0.028f;
    static float Flat(StoneField f, Vector3 at, Vector3 up, Vector3 side, Vector3 inward) => 1f - Mathf.InverseLerp(0.0006f, 0.0016f, Mathf.Max(Mathf.Abs(Below(f, at + inward * 0.006f, up)), 0.5f * (Mathf.Abs(Below(f, at + side * 0.006f, up)) + Mathf.Abs(Below(f, at - side * 0.006f, up)))));
    static float Ridge(StoneField f, in StoneLook l, Vector3 side)
    {
        Vector3 down = (l.face * Vector3.Dot(l.platform, l.face) - l.platform).normalized; float sum = 0f; for (int i = 1; i <= 2; i++) { Vector3 q = l.edge + down * (0.012f * i); sum += 0.5f * (Below(f, q + side * 0.01f, l.face) + Below(f, q - side * 0.01f, l.face)) - Below(f, q, l.face); } return Mathf.InverseLerp(0.0008f, 0.0028f, 0.5f * sum);
    }
    // On a thin piece a blow near the edge only nibbles: 2 cm of the edge, 1 to 3 mm deep, wherever within 13 mm of it one aims.
    static void Trim(StoneField f, ref StonePlan r, in StoneLook l, Vector3 side, Vector3 inward, RockKind kind, float worn, uint seed)
    {
        float deep = Mathf.Clamp(0.3f * l.depth, 0.001f, 0.003f); Vector3 p = l.edge + inward * deep; if (StoneFast.Ray(f, p + l.platform * 0.01f, -l.platform, 0.03f, out var hit)) p = hit; Vector3 a = (-l.platform - 0.25f * inward).normalized, o = -(inward - a * Vector3.Dot(inward, a)).normalized;
        r.at = p; r.blow = StoneBlow.Trim; r.told = StoneTold.Flake; r.length = 0.02f; r.need = 0.1f; r.after = 76f; r.crack = new StoneCrack { p = p, a = a, o = o, w = Vector3.Cross(o, a), length = Mathf.Clamp(1.3f * Through(f, p, l.platform), 0.01f, 0.018f), across = 0.05f * 0.001f / deep, ripple = 0.5f * kind.rings, seed = (seed % 97u) * 1.7f, sign = 1f, born = worn };
    }
    // Far in from the edge of a piece that is not too thick there: it breaks across, flat. So one gets a flat top to strike blades from; a blade itself breaks in two.
    static void Across(StoneField f, ref StonePlan r, in StoneLook l, Vector3 side, Vector3 inward, float through, RockKind kind, float force, float worn, uint seed, Vector3 way)
    {
        Vector3 mid = r.at - l.platform * (0.5f * through); float wide = 0f; for (int s = -1; s <= 1; s += 2) { float t = 0f; while (t < 0.12f && StoneFast.Inside(f, mid + side * (s * (t + 0.002f)))) t += 0.002f; wide += t; }
        r.need = 2f * through * wide / 0.0023f * kind.tough; r.blow = through < 0.014f ? StoneBlow.Halves : StoneBlow.End; if (r.need > force) { r.told = StoneTold.TooDeep; return; }
        // it goes the way one strikes, up to 20 degrees off straight through
        Vector3 d = way - side * Vector3.Dot(way, side); float slant = d.sqrMagnitude > 0.01f && Vector3.Dot(d, l.platform) < 0f ? Mathf.Clamp(Vector3.Dot(d, inward) / -Vector3.Dot(d, l.platform), -0.36f, 0.36f) : 0f; Vector3 a = (inward * slant - l.platform).normalized, o = -(inward - a * Vector3.Dot(inward, a)).normalized;
        r.told = StoneTold.Flake; r.length = l.depth; r.after = 90f; r.crack = new StoneCrack { p = r.at, a = a, o = o, w = Vector3.Cross(o, a), length = 1f, across = 1000f, ripple = kind.rings, seed = (seed % 97u) * 1.7f, sign = 1f, born = worn };
    }

    // A stone swung at a stone cannot be aimed to the millimetre: the best place within 3.5 cm of where it met, a stronger arm and a kinder angle. No flake to be had: `told` says why, and the blow leaves a bruise.
    public static StonePlan Near(StoneField f, Vector3 from, Vector3 way, RockKind kind, float force, float worn, uint seed, out StoneTold told)
    {
        Vector3 x = Vector3.Cross(way, Mathf.Abs(way.y) < 0.8f ? Vector3.up : Vector3.right).normalized, y = Vector3.Cross(way, x); StonePlan best = default, first = default; bool met = false; float most = -1e9f;
        for (int i = 0; i < 73; i++)
        {
            int ring = (i + 11) / 12; float r = 0.006f * ring, a = 0.5236f * i + 0.26f * ring; if (!StoneFast.Ray(f, from + (x * Mathf.Cos(a) + y * Mathf.Sin(a)) * r, way, 0.12f, out var at)) continue;
            var p = Plan(f, at, kind, 1.4f * force, worn, seed, way, 122f); if (!met) { met = true; first = p; } if (p.told != StoneTold.Flake) { if (kind.breaks == RockBreaks.Crumbles || p.told == StoneTold.Full) break; continue; }
            float good = Mathf.Min(p.length, 0.05f) / 0.05f - 8f * r - Mathf.Max(0f, p.angle - 90f) / 60f; if (good > most) { most = good; best = p; }
        }
        told = most > -1e8f ? StoneTold.Flake : met ? first.told : StoneTold.NoEdge; if (most > -1e8f) return best; if (!met || told == StoneTold.Full || told == StoneTold.Crumbles) return first;
        first.told = StoneTold.Crumbles; first.crack = Pit(first.at, 0.003f, worn, seed); return first;
    }
    static StoneCrack Pit(Vector3 at, float r, float worn, uint seed) => new StoneCrack { p = at, a = Vector3.right, o = Vector3.up, w = Vector3.forward, length = r, depth = r, bulb = 0f, across = 1f, ripple = 0.0004f, seed = seed % 89u, sign = 1f, born = worn, pit = 1 };

    // m3 inside a closed mesh.
    public static float Volume(IList<Vector3> v, IList<int> t) { double s = 0; for (int i = 0; i < t.Count; i += 3) s += Vector3.Dot(v[t[i]], Vector3.Cross(v[t[i + 1]], v[t[i + 2]])); return (float)Math.Abs(s / 6); }
    // From here on its weight is counted from its shape.
    public static void Weighed(StonePiece p) { if (p.dense > 0f || p.mass <= 0f) return; var m = s_mesh ??= new StoneMesh(); var w = s_weight ??= new float[10]; StoneFast.Mesh(p.field, m); StoneFast.Weigh(m, w); if (w[0] > 1e-9f) p.dense = p.mass / w[0]; }

    // The grid of a stone that was never struck, from its closed mesh.
    public static StoneField Grid(Vector3[] v, int count, int[] t, int n)
    {
        Vector3 lo = v[0], hi = v[0]; for (int i = 1; i < count; i++) { lo = Vector3.Min(lo, v[i]); hi = Vector3.Max(hi, v[i]); } Vector3 s = hi - lo; float size = Mathf.Max(s.x, Mathf.Max(s.y, s.z)), h = Mathf.Clamp(size / 74f, 0.0009f, 0.0024f);
        var pad = Vector3.one * (4.3f * h); var f = new StoneField(lo - pad, hi + pad, h); StoneFast.FromMesh(v, count, t, n, f, 3); return f;
    }

    [ThreadStatic] static byte[] s_mark; [ThreadStatic] static int[] s_stack; static readonly int[] s_none = new int[0];
    // The blow. The stone in `p` loses it; returns the flake (null: only crumbs came off, or nothing). gone: m3 that left the stone.
    public static StonePiece Strike(StonePiece p, in StonePlan plan, out float gone)
    {
        gone = 0f; var f = p.field; int n = f.f.Length; if (s_mark == null || s_mark.Length < n) { s_mark = new byte[n]; s_stack = new int[n]; } var box = new int[6]; int cells = StoneFast.Loosen(f, plan.crack, s_mark, s_stack, box); if (cells < 1) return null; gone = cells * f.h * f.h * f.h; StonePiece flake = null;
        bool trim = plan.blow == StoneBlow.Trim; if (plan.told == StoneTold.Flake && !trim && cells > 5)
        {
            var pad = Vector3.one * (2.5f * f.h); Vector3 lo = f.o + new Vector3(box[0], box[1], box[2]) * f.h - pad, hi = f.o + new Vector3(box[3], box[4], box[5]) * f.h + pad, s = hi - lo; float h = Mathf.Clamp(Mathf.Max(s.x, Mathf.Max(s.y, s.z)) / 50f, 0.0006f, f.h);
            var g = new StoneField(lo, hi, h); for (int i = 0; i < f.count; i++) g.Add(f.cracks[i]); var c = plan.crack; c.sign = -1f; g.Add(c); if (s_stack.Length < g.f.Length) s_stack = new int[g.f.Length]; StoneFast.Flake(f, s_mark, g, s_stack); if (s_mark.Length < g.f.Length) s_mark = new byte[g.f.Length];
            flake = new StonePiece { kind = p.kind, field = g, worked = true, worn = p.worn, dense = p.dense };
        }
        if (flake == null) { f.Add(plan.crack); StoneFast.Cut(f, s_mark, s_stack, box); }
        else { var mark = s_mark; Snap(flake.field, p.worn, plan.crack.seed, box, 0.75f, 7); f.Add(plan.crack); StoneFast.Loosen(f, plan.crack, mark, s_stack, box); StoneFast.Cut(f, mark, s_stack, box); }
        if (!trim || StoneFast.Holes(f) > 0) Snap(f, p.worn, plan.crack.seed, box, 1.1f, 6); p.worked = true; return flake;
    }
    // Walls too thin to hold break off, straight across. Where a hole is left in one, the part beside it goes too: the smallest one found that opens the hole.
    static void Snap(StoneField f, float worn, float seed, int[] box, float thin, int reach)
    {
        for (int i = 0; i < 4 && f.count < StoneField.MostCracks && StoneFast.Weak(f, s_mark, s_stack, box, thin, reach, int.MaxValue, out var at, out var way) > 0; i++) Break(f, at, way, worn, seed + i, box);
        int holes = StoneFast.Holes(f), n = f.f.Length, all = n; if (holes <= 0) return; for (int i = 0; i < n; i++) if (f.f[i] >= 0f) all--; float[] was = null, best = null; byte[] own = null, bestOwn = null; StoneCrack crack = default; int least = int.MaxValue, first = f.count;
        for (int wide = 1; wide <= 6 && f.count < StoneField.MostCracks; wide++) for (int far = 3; far <= 9; far += 3)
        {
            int below = all / 2; for (int k = 0; k < 3; k++)
            {
                int cells = StoneFast.Weak(f, s_mark, s_stack, box, thin + 0.6f * wide, far, below, out var at, out var way); if (cells == 0) break; below = cells; if (cells >= least) continue;
                if (was == null) { was = (float[])f.f.Clone(); own = (byte[])f.own.Clone(); } Break(f, at, way, worn, seed, box); if (StoneFast.Holes(f) < holes) { least = cells; crack = f.cracks[first]; best = (float[])f.f.Clone(); bestOwn = (byte[])f.own.Clone(); }
                Array.Copy(was, f.f, n); Array.Copy(own, f.own, n); f.count = first;
            }
        }
        if (best == null) return; Array.Copy(best, f.f, n); Array.Copy(bestOwn, f.own, n); f.Add(crack);
    }
    static void Break(StoneField f, Vector3 at, Vector3 way, float worn, float seed, int[] box)
    {
        Vector3 a = Vector3.Cross(way, Mathf.Abs(way.y) < 0.8f ? Vector3.up : Vector3.right).normalized; f.Add(new StoneCrack { p = at, o = way, a = a, w = Vector3.Cross(way, a), length = 1f, depth = 0f, bulb = 0f, across = 1000f, ripple = 0.0003f, seed = seed, sign = 1f, born = worn }); StoneFast.Cut(f, s_mark, s_stack, box);
    }

    // ---- the skin and what it is good for ------------------------------------------------------------------------------------------------
    [ThreadStatic] static StoneMesh s_mesh; [ThreadStatic] static float[] s_weight;
    // fit: turned so that it lies flat: x its width, y its thickness, z its length, 0 its middle. Otherwise as it lies in the grid. Null: nothing is left.
    public static StoneSkin Skin(StonePiece p, bool fit)
    {
        var m = s_mesh ??= new StoneMesh(); var w = s_weight ??= new float[10]; StoneFast.Mesh(p.field, m); StoneFast.Weigh(m, w); if (m.verts < 4 || w[0] < 1e-9f) return null;
        var k = new StoneSkin { middle = new Vector3(w[1], w[2], w[3]) }; Vector3 x = Vector3.right, y = Vector3.up, z = Vector3.forward; if (fit) Axes(w, out x, out y, out z);
        var r = Measure(p, m, w[0], k.middle, x, y, z); if (fit && Vector3.Dot(r.at, z) < 0f) { x = -x; z = -z; } k.centre = k.middle; if (!fit) k.middle = Vector3.zero; else k.turn = ItemMath.Frame(x, y, z);
        int n = m.verts; k.v = new Vector3[n]; k.n = new Vector3[n]; k.c = new Color32[n]; k.at = new Vector4[n]; k.all = new StoneVertex[n]; k.t = new int[m.tris]; Array.Copy(m.t, k.t, m.tris); Array.Copy(m.at, k.at, n); k.lo = Vector3.one * 1e9f; k.hi = -k.lo;
        for (int i = 0; i < n; i++) { Vector3 q = m.v[i] - k.middle, a = m.n[i]; q = new Vector3(Vector3.Dot(q, x), Vector3.Dot(q, y), Vector3.Dot(q, z)); k.v[i] = q; k.n[i] = new Vector3(Vector3.Dot(a, x), Vector3.Dot(a, y), Vector3.Dot(a, z)); k.lo = Vector3.Min(k.lo, q); k.hi = Vector3.Max(k.hi, q); bool fresh = m.own[i] != 0; k.c[i] = new Color32((byte)(fresh ? 255 : 0), 255, (byte)(37 * m.own[i]), 255); k.all[i] = new StoneVertex { p = q, n = k.n[i], c = k.c[i], at = k.at[i] }; }
        r.at = new Vector3(Vector3.Dot(r.at, x), Vector3.Dot(r.at, y), Vector3.Dot(r.at, z)); if (!fit) r.at += new Vector3(w[1], w[2], w[3]); k.shape = r; if (fit) Hull(k); return k;
    }
    // PhysX wants a body with some thickness, or a flake falls through the ground.
    static void Hull(StoneSkin k)
    {
        const float least = 0.008f; float mid = 0.5f * (k.lo.y + k.hi.y), high = k.hi.y - k.lo.y, up = high < least ? least / Mathf.Max(high, 1e-4f) : 1f; int step = Mathf.Max(1, k.v.Length / 4000); var pts = new List<Vector3>(k.v.Length / step + 1);
        for (int i = 0; i < k.v.Length; i += step) { Vector3 q = k.v[i]; q.y = mid + (q.y - mid) * up; pts.Add(q); } if (!ItemHull.Build(pts, k.hull, k.hullTris, 0.03f)) { k.hull.Clear(); k.hullTris.Clear(); }
    }
    // The axes of the spread: x middling, y least, z most. Right-handed.
    static void Axes(float[] w, out Vector3 x, out Vector3 y, out Vector3 z)
    {
        var a = new double[,] { { w[4], w[7], w[9] }, { w[7], w[5], w[8] }, { w[9], w[8], w[6] } }; var v = new double[,] { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };
        for (int s = 0; s < 24; s++) for (int p = 0; p < 2; p++) for (int q = p + 1; q < 3; q++)
        {
            if (Math.Abs(a[p, q]) < 1e-16) continue; double t0 = (a[q, q] - a[p, p]) / (2 * a[p, q]), t = (t0 >= 0 ? 1 : -1) / (Math.Abs(t0) + Math.Sqrt(t0 * t0 + 1)), c = 1 / Math.Sqrt(t * t + 1), d = t * c;
            for (int i = 0; i < 3; i++) { double u = a[i, p], o = a[i, q]; a[i, p] = c * u - d * o; a[i, q] = d * u + c * o; } for (int i = 0; i < 3; i++) { double u = a[p, i], o = a[q, i]; a[p, i] = c * u - d * o; a[q, i] = d * u + c * o; } for (int i = 0; i < 3; i++) { double u = v[i, p], o = v[i, q]; v[i, p] = c * u - d * o; v[i, q] = d * u + c * o; }
        }
        int lo = 0, hi = 0; for (int i = 1; i < 3; i++) { if (a[i, i] < a[lo, lo]) lo = i; if (a[i, i] >= a[hi, hi]) hi = i; } if (lo == hi) hi = (lo + 1) % 3; y = new Vector3((float)v[0, lo], (float)v[1, lo], (float)v[2, lo]).normalized; z = new Vector3((float)v[0, hi], (float)v[1, hi], (float)v[2, hi]).normalized; x = Vector3.Cross(y, z).normalized; z = Vector3.Cross(x, y);
    }

    static StoneShape Measure(StonePiece p, StoneMesh m, float volume, Vector3 mid, Vector3 x, Vector3 y, Vector3 z)
    {
        var s = new StoneShape { mass = volume * (p.dense > 0f ? p.dense : p.kind.density) }; Vector3 lo = Vector3.one * 1e9f, hi = -lo; for (int i = 0; i < m.verts; i++) { Vector3 q = m.v[i] - mid; q = new Vector3(Vector3.Dot(q, x), Vector3.Dot(q, y), Vector3.Dot(q, z)); lo = Vector3.Min(lo, q); hi = Vector3.Max(hi, q); }
        Vector3 e = hi - lo; s.length = Mathf.Max(e.x, Mathf.Max(e.y, e.z)); s.thick = Mathf.Min(e.x, Mathf.Min(e.y, e.z)); s.width = e.x + e.y + e.z - s.length - s.thick; Slices(m, mid, x, y, z, lo.z, hi.z, ref s);
        s.edge = Run(m, p.field.h, Keen, p.worn, out s.angle, out var at, out float blunt); s.at = s.edge > 0f ? at - mid : Vector3.zero; s.strong = Run(m, p.field.h, 75f, p.worn, out float wide, out var there, out _); s.sharp = Sharp(s.angle, s.edge, blunt, p.kind);
        if (s.edge < 0.02f && s.strong > 0.02f) { s.edge = s.strong; s.angle = wide; s.at = there - mid; s.sharp = Sharp(wide, s.edge, blunt, p.kind); }
        s.name = Name(s, p.kind, s.strong > 0.02f && Mathf.Abs(Vector3.Dot(there - mid, z)) > 0.3f * s.length); return s;
    }
    // In slices along it, as a blade may be bent: the thickest place, and how much of the outline round it all is filled.
    static void Slices(StoneMesh m, Vector3 mid, Vector3 x, Vector3 y, Vector3 z, float from, float to, ref StoneShape r)
    {
        const int n = 14; var a = new Vector4[n]; for (int s = 0; s < n; s++) a[s] = new Vector4(1e9f, -1e9f, 1e9f, -1e9f); float k = n / Mathf.Max(to - from, 1e-4f), thick = 0f, area = 0f, round = 0f, dz = (to - from) / n; var left = new List<Vector2>(); var right = new List<Vector2>();
        for (int i = 0; i < m.verts; i++) { Vector3 q = m.v[i] - mid; int s = Mathf.Clamp((int)((Vector3.Dot(q, z) - from) * k), 0, n - 1); float h = Vector3.Dot(q, y), w = Vector3.Dot(q, x); a[s] = new Vector4(Mathf.Min(a[s].x, h), Mathf.Max(a[s].y, h), Mathf.Min(a[s].z, w), Mathf.Max(a[s].w, w)); }
        for (int s = 0; s < n; s++) { thick = Mathf.Max(thick, a[s].y - a[s].x); if (a[s].w < a[s].z) continue; area += (a[s].w - a[s].z) * dz; Bend(left, new Vector2(s * dz, -a[s].z)); Bend(right, new Vector2(s * dz, a[s].w)); } r.thick = Mathf.Min(r.thick, thick); foreach (var l in new[] { left, right }) for (int i = 1; i < l.Count; i++) round += 0.5f * (l[i].x - l[i - 1].x) * (l[i].y + l[i - 1].y); if (left.Count > 0) round += 0.5f * dz * (left[0].y + right[0].y + left[left.Count - 1].y + right[right.Count - 1].y); r.full = round > 0f ? Mathf.Clamp01(area / round) : 1f;
    }
    // One side of the outline as a string pulled tight round it.
    static void Bend(List<Vector2> l, Vector2 p)
    {
        while (l.Count > 1) { Vector2 a = l[l.Count - 2], b = l[l.Count - 1]; if ((b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x) < 0f) break; l.RemoveAt(l.Count - 1); } l.Add(p);
    }
    public static float Sharp(float angle, float length, float blunt, RockKind k) => length <= 0f ? 0f : k.sharp * Mathf.Clamp01(1.25f - angle / 80f) * (1f - blunt);

    // The longest edge that opens less than `most` on the whole: pieces that touch belong together. Side by side pieces count once: the length is what they reach over, 2 mm by 2 mm.
    static float Run(StoneMesh m, float h, float most, float worn, out float angle, out Vector3 at, out float blunt)
    {
        angle = 0f; at = default; blunt = 0f; const float bit = 0.002f; var cells = new Dictionary<(int, int, int), int>(); var sum = new List<(Vector3 p, float a, float b, float n)>();
        for (int i = 0; i < m.rims; i++)
        {
            ref var r = ref m.rim[i]; if (r.angle > most + 12f) continue; Vector3 p = 0.5f * (r.a + r.b); float l = (r.b - r.a).magnitude, old = Mathf.Clamp01(worn - r.born); var key = ((int)Mathf.Floor(p.x / bit), (int)Mathf.Floor(p.y / bit), (int)Mathf.Floor(p.z / bit));
            if (!cells.TryGetValue(key, out int k)) { cells[key] = k = sum.Count; sum.Add(default); } var c = sum[k]; l = Mathf.Max(l, 1e-5f); sum[k] = (c.p + p * l, c.a + r.angle * l, c.b + old * l, c.n + l);
        }
        int count = sum.Count; var at3 = new Vector3[count]; for (int i = 0; i < count; i++) at3[i] = sum[i].p / sum[i].n; var seen = new bool[count]; var todo = new Stack<int>(); var line = new List<Vector3>(); float best = 0f;
        for (int first = 0; first < count; first++)
        {
            if (seen[first]) continue; seen[first] = true; todo.Push(first); line.Clear(); Vector3 p = default; float a = 0f, b = 0f, n = 0f, reach = 0f;
            while (todo.Count > 0)
            {
                int c = todo.Pop(); var s = sum[c]; Vector3 here = at3[c]; line.Add(here); p += s.p; a += s.a; b += s.b; n += s.n; int links = 0;
                for (int k = 0; k < count; k++) { float far = (at3[k] - here).sqrMagnitude; if (far > 6.4e-5f || k == c) continue; if (far < 2e-5f) links++; if (!seen[k]) { seen[k] = true; todo.Push(k); } }      // a gap of 8 mm does not spoil an edge
                // a bit of a line has some four others within 4.5 mm; every one of them stands for its share of those 9 mm
                reach += links > 0 ? 0.009f / (links + 1f) : bit;
            }
            if (a > most * n || reach <= best) continue; reach = Mathf.Min(reach, Straight(line)); if (reach > best) { best = reach; angle = a / n; at = p / n; blunt = b / n; }
        }
        return best;
    }

    // How long a cut a line makes: from end to end, less for one that is bent like a hook or runs round.
    static float Straight(List<Vector3> l)
    {
        Vector3 a = l[0], b = a; float far = -1f; foreach (var p in l) { float d = (p - a).sqrMagnitude; if (d > far) { far = d; b = p; } } a = b; far = -1f; foreach (var p in l) { float d = (p - a).sqrMagnitude; if (d > far) { far = d; b = p; } }
        float len = Mathf.Sqrt(Mathf.Max(far, 0f)), off = 0f; if (len < 1e-4f) return 0.002f; Vector3 w = (b - a) / len; foreach (var p in l) { Vector3 d = p - a; off = Mathf.Max(off, (d - w * Vector3.Dot(d, w)).magnitude); } return 1.1f * len * Mathf.Clamp01(1.45f - 1.8f * off / len);
    }

    // end: its strongest edge lies across one end.
    static string Name(in StoneShape s, RockKind k, bool end)
    {
        string of = k.displayName.ToLowerInvariant(); bool keen = s.angle <= Keen && s.sharp > 0f; float slim = s.thick / Mathf.Max(s.width, 1e-3f);
        if (k.sharp <= 0f) return of;
        // slim, long, and keen along most of one side
        if (keen && s.length >= 0.06f && s.edge >= 0.6f * s.length && s.length > 1.75f * s.width && slim < 0.38f && s.full > 0.93f && s.mass < 0.15f) return of + " knife";
        if (end && s.mass >= 0.15f && s.mass <= 1.2f && s.strong >= 0.035f && s.length > 1.3f * s.width && slim < 0.55f) return of + " axe head blank";
        if (s.mass >= 0.1f && s.strong >= 0.035f) return of + " chopper";
        if (keen && s.edge >= 0.02f && s.mass < 0.1f) return "sharp " + of + " flake";
        if (s.mass >= 0.015f && s.mass < 0.1f && s.strong >= 0.03f) return of + " scraper";
        return s.mass < 0.1f ? of + " flake" : "worked " + of;
    }
    // What the item is from now on. The meshes are the caller's.
    public static void Fit(Item it, StonePiece p, StoneSkin k)
    {
        p.shape = k.shape; p.middle = k.middle; p.turn = k.turn; it.origin = p; it.name = k.shape.name; it.stoneMass = k.shape.mass; it.half = Vector3.Max(k.hi, -k.lo); it.radius = Mathf.Max(it.half.x, it.half.z); it.length = 2f * it.radius;
        var h = it.half; float r = Mathf.Min(h.y, Mathf.Min(h.x, h.z)), reach = Mathf.Max(h.x, h.z) - r; Vector3 d = (h.x >= h.z ? Vector3.right : Vector3.forward) * reach; it.chain = new[] { new ItemCapsule(-d, d, r, r) };
    }
    // Wear from a blow on something: joules, 1 stone .. 0.05 wood.
    public static void Wear(StonePiece p, float joules, float hard) { float was = p.worn; p.worn += joules * hard * 0.05f * Mathf.Lerp(3f, 1f, p.kind.lasts); p.shape.sharp *= 1f - Mathf.Clamp01(p.worn - was); }
}
