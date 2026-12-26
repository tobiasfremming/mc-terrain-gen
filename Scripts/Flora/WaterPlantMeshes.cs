using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

// The shapes of the water plants (WaterPlantSystem): one small mesh per kind and level of detail, built once in code and
// drawn thousands of times by the GPU. Pure (plain arrays, no Mesh): the offline check draws them too.
//
// A vertex stands at  root + up * (at * plant height) + pos * plant size.  at = share of the plant's own height the part sits
// at (0 for low plants, whose shape is all in pos). The water bends every stalk and frond as a bow of the same length (SeaWalk in
// WaterPlantCommon.hlsl), a function of the place on the plant alone, so a leaf can never leave its stem. side = half the width of a thin strip here, kept apart from pos: far away the
// shader widens it to about a pixel instead of letting the strip break up.
public static partial class WaterPlantMeshes
{
    public const int Lods = 3;

    [StructLayout(LayoutKind.Sequential)]
    public struct Vertex
    {
        public Vector3 pos; public float at;
        public Vector3 normal; public float phase;     // 0..1 per part: leaves do not flutter in step
        public Vector3 side; public float flex;        // metres (x size) this vertex flutters with its leaf, 0 at the leaf's foot
        public Vector2 uv; public float part, stem;    // uv: across -1..1, along 0..1; part: see Part; stem: which strand it is on (Strands): a tall plant's stem, a forked frond
        public Vector3 foot; public float pad0;        // tall plants: where on its stem this leaf sits (x size); a stem's own point. A forked frond: the way across it
        public Vector3 axis; public float pad1;        // a forked frond: the way it grows from the root; it bends as one ribbon along that. 0: every point bends along its own line from the foot
    }
    public const int Stride = 96;

    // What CSPose works out once per plant for all its vertices: the stems of a tall plant (top: the share of its height, off: how far
    // to a side it stands at each of its StemNodes points) or the forked fronds of a low one (axis, across, longest: x size).
    public struct Strand { public float top, longest; public Vector3 axis, across; public Vector3[] off; }
    public const int StemNodes = 16, FrondNodes = 8, MostStrands = 8;     // MostStrands: _Strands in WaterPlant.compute
    public static float StemAt(float x) => x * (1.7f - 0.7f * x);          // SeaStemAt in WaterPlantCommon.hlsl
    public static Strand[] Strands(GpuFloraLayout.WaterKind kind, params Shape[] meshes)
    {
        if (kind == GpuFloraLayout.WaterKind.BullKelp || kind == GpuFloraLayout.WaterKind.ForestKelp)
        {
            bool bull = kind == GpuFloraLayout.WaterKind.BullKelp;
            var one = new Strand { top = bull ? BullTop : 1f, off = new Vector3[StemNodes] };
            for (int i = 0; i < StemNodes; i++) { float f = StemAt(i / (StemNodes - 1f)); one.off[i] = bull ? BullOff(f) : ForestOff(f); }
            return new[] { one };
        }
        bool kelp = kind == GpuFloraLayout.WaterKind.Kelp;
        if (kelp || kind == GpuFloraLayout.WaterKind.Pondweed)
        {
            var stems = new Strand[3];
            for (int s = 0; s < 3; s++)
            {
                stems[s] = new Strand { top = kelp ? KelpTop(s) : PondTop(s), off = new Vector3[StemNodes] };
                for (int i = 0; i < StemNodes; i++) { float f = StemAt(i / (StemNodes - 1f)); stems[s].off[i] = kelp ? KelpOff(s, f) : PondOff(s, f); }
            }
            return stems;
        }
        var fronds = new List<Strand>();
        foreach (var o in meshes)
            foreach (var v in o.v)
            {
                if (v.axis == Vector3.zero) continue;
                while (fronds.Count <= (int)v.stem) fronds.Add(default);
                var f = fronds[(int)v.stem];
                f.axis = v.axis; f.across = v.foot; f.longest = Mathf.Max(f.longest, Vector3.Dot(v.pos, v.axis));
                fronds[(int)v.stem] = f;
            }
        return fronds.ToArray();
    }
    static float KelpTop(int s) => s == 0 ? 1f : s == 1 ? 0.84f : 0.62f;
    static float PondTop(int s) => s == 0 ? 1f : s == 1 ? 0.93f : 0.68f;
    static Vector3 KelpOff(int s, float f) => Dir(s * 2.1f + 0.4f, 0f) * (0.05f + 0.22f * f) + new Vector3(Mathf.Sin(5f * f + s), 0f, Mathf.Cos(4.1f * f + 2f * s)) * (0.09f * f);
    static Vector3 PondOff(int s, float f) => Dir(s * 2.1f, 0f) * (0.03f + 0.2f * f) + new Vector3(Mathf.Sin(6f * f + s), 0f, Mathf.Cos(5f * f + s)) * (0.05f * f);
    public enum Part { Leaf, Stem, Float, Tip, Inside }

    public sealed class Shape { public readonly List<Vertex> v = new(); public readonly List<int> t = new(); }

    static uint H(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return x; }
    static float U(int a, int b) => (H((uint)a * 747796405u + (uint)b * 2891336453u + 77u) & 0xFFFFFFu) / 16777216f;
    static float R(int a, int b, float lo, float hi) => Mathf.Lerp(lo, hi, U(a, b));
    static Vector3 Dir(float turn, float rise) => new(Mathf.Cos(turn) * Mathf.Cos(rise), Mathf.Sin(rise), Mathf.Sin(turn) * Mathf.Cos(rise));

    static void Mark(Shape o, int from, int stem) { for (int i = from; i < o.v.Count; i++) { var v = o.v[i]; v.stem = stem; o.v[i] = v; } }
    static void Sit(Shape o, int from, Vector3 foot) { for (int i = from; i < o.v.Count; i++) { var v = o.v[i]; v.foot = foot; o.v[i] = v; } }
    static void SitOnSelf(Shape o, int from) { for (int i = from; i < o.v.Count; i++) { var v = o.v[i]; v.foot = v.pos; o.v[i] = v; } }
    static void Along(Shape o, int from, int strand, Vector3 axis, Vector3 across)
    {
        axis = axis.normalized; across = (across - axis * Vector3.Dot(across, axis)).normalized;
        for (int i = from; i < o.v.Count; i++) { var v = o.v[i]; v.axis = axis; v.foot = across; v.stem = strand; o.v[i] = v; }
    }

    // ---- building blocks ----

    // A strip along points p (half widths w, side directions s): 2 vertices a row, or 3 with a fold (rows raised in the middle).
    static void Strip(Shape o, Vector3[] p, Vector3[] s, float[] w, float at, float flex, float phase, Part part, float[] atRow = null, float fold = 0f, float v0 = 0f)
    {
        int n = p.Length, b = o.v.Count, per = fold != 0f ? 3 : 2;
        for (int i = 0; i < n; i++)
        {
            Vector3 d = (p[Mathf.Min(i + 1, n - 1)] - p[Mathf.Max(i - 1, 0)]).normalized;
            if (atRow != null) d = Vector3.up;
            Vector3 q = s[i].normalized, up = Vector3.Cross(q, d).normalized;
            float f = (float)i / (n - 1);
            for (int k = 0; k < per; k++)
            {
                float x = per == 2 ? 2 * k - 1 : k - 1;
                Vector3 nrm = fold != 0f ? (up - q * (x * fold)).normalized : up;
                o.v.Add(new Vertex { pos = p[i] + (fold != 0f && k == 1 ? up * (-fold * w[i]) : Vector3.zero), at = atRow != null ? atRow[i] : at, normal = nrm, phase = phase,
                                     side = q * (x * w[i]), flex = flex * f * f, uv = new Vector2(x, v0 + (1f - v0) * f), part = (float)part });
            }
        }
        for (int i = 0; i + 1 < n; i++)
            for (int k = 0; k + 1 < per; k++)
            {
                int a = b + i * per + k;
                o.t.Add(a); o.t.Add(a + 1); o.t.Add(a + per);
                o.t.Add(a + 1); o.t.Add(a + per + 1); o.t.Add(a + per);
            }
    }

    // A round tube along p with radii r; the ends are left open unless closed (a last point).
    static void Tube(Shape o, Vector3[] p, float[] r, int sides, float at, float flex, float phase, Part part, float[] atRow = null, bool closed = false, bool inward = false, float v0 = 0f, float v1 = 1f)
    {
        int n = p.Length, b = o.v.Count;
        Vector3 q = Vector3.zero;
        for (int i = 0; i < n; i++)
        {
            Vector3 d = atRow != null ? Vector3.up : (p[Mathf.Min(i + 1, n - 1)] - p[Mathf.Max(i - 1, 0)]).normalized;
            if (d == Vector3.zero) d = Vector3.up;
            q = i == 0 ? Vector3.Cross(d, Mathf.Abs(d.x) < 0.8f ? Vector3.right : Vector3.forward).normalized : (q - d * Vector3.Dot(q, d)).normalized;
            Vector3 w = Vector3.Cross(d, q);
            float slope = (r[Mathf.Min(i + 1, n - 1)] - r[Mathf.Max(i - 1, 0)]) / Mathf.Max(1e-4f, (p[Mathf.Min(i + 1, n - 1)] - p[Mathf.Max(i - 1, 0)]).magnitude);
            if (atRow != null) slope = 0f;
            float f = (float)i / (n - 1);
            for (int k = 0; k <= sides; k++)
            {
                float a = k * 2f * Mathf.PI / sides;
                Vector3 e = q * Mathf.Cos(a) + w * Mathf.Sin(a);
                o.v.Add(new Vertex { pos = p[i], at = atRow != null ? atRow[i] : at, normal = (e - d * Mathf.Clamp(slope, -3f, 3f)).normalized * (inward ? -1f : 1f), phase = phase,
                                     side = e * r[i], flex = flex * f * f, uv = new Vector2(2f * k / sides - 1f, Mathf.Lerp(v0, v1, f)), part = (float)part });
            }
        }
        for (int i = 0; i + 1 < n; i++)
            for (int k = 0; k < sides; k++)
            {
                int a = b + i * (sides + 1) + k, c = a + sides + 1;
                if (inward) { o.t.Add(a); o.t.Add(c); o.t.Add(a + 1); o.t.Add(a + 1); o.t.Add(c); o.t.Add(c + 1); }
                else { o.t.Add(a); o.t.Add(a + 1); o.t.Add(c); o.t.Add(a + 1); o.t.Add(c + 1); o.t.Add(c); }
            }
        if (!closed) return;
        int last = o.v.Count - sides - 1, tip = o.v.Count;
        Vector3 end = (p[n - 1] - p[n - 2]).normalized;
        o.v.Add(new Vertex { pos = p[n - 1] + end * (r[n - 1] * 0.5f), at = at, normal = end, phase = phase, flex = flex, uv = new Vector2(0f, v1), part = (float)part });
        for (int k = 0; k < sides; k++) { o.t.Add(last + k); o.t.Add(last + k + 1); o.t.Add(tip); }
    }

    // A small float (gas bladder): a six-pointed lens, smooth by its normals.
    static void Bulb(Shape o, Vector3 c, Vector3 axis, float r, float len, float at, float flex, float phase)
    {
        axis = axis.normalized;
        Vector3 q = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized, w = Vector3.Cross(axis, q);
        int b = o.v.Count;
        void Add(Vector3 n, float far) => o.v.Add(new Vertex { pos = c + n * far, at = at, normal = n, phase = phase, flex = flex, uv = new Vector2(0f, 0.5f + 0.5f * Vector3.Dot(n, axis)), part = (float)Part.Float });
        Add(axis, len); Add(-axis, len);
        for (int k = 0; k < 4; k++) { float a = k * Mathf.PI * 0.5f; Add(q * Mathf.Cos(a) + w * Mathf.Sin(a), r); }
        for (int k = 0; k < 4; k++) { int a = b + 2 + k, d = b + 2 + (k + 1) % 4; o.t.Add(b); o.t.Add(a); o.t.Add(d); o.t.Add(b + 1); o.t.Add(d); o.t.Add(a); }
    }

    // A leaf: from foot along dir, bending by droop (radians over its length) about its own side, width profile, a wavy edge.
    static void Leaf(Shape o, Vector3 foot, Vector3 dir, Vector3 side, float len, float width, int rows, float droop, float wave, float at, float flex, int id, float peak, Part part = Part.Leaf, float fold = 0f, float tipW = 0f, float twist = 0f)
    {
        var p = new Vector3[rows]; var s = new Vector3[rows]; var w = new float[rows];
        Vector3 x = foot, d = dir.normalized;
        side = (side - d * Vector3.Dot(side, d)).normalized;
        float ph = U(id, 91);
        for (int i = 0; i < rows; i++)
        {
            float f = (float)i / (rows - 1);
            Vector3 up = Vector3.Cross(side, d).normalized;
            float tw = twist * f + 0.5f * wave * Mathf.Sin(9f * f + 6.28f * ph);
            p[i] = x + up * (wave * 0.12f * len * Mathf.Sin(11f * f + 6.28f * ph) * f);
            s[i] = side * Mathf.Cos(tw) + up * Mathf.Sin(tw);
            // narrow foot, widest at peak, then to the tip
            float g = f < peak ? Mathf.Lerp(0.25f, 1f, Mathf.Sin(0.5f * Mathf.PI * f / peak)) : Mathf.Lerp(tipW, 1f, Mathf.Cos(0.5f * Mathf.PI * (f - peak) / (1f - peak)));
            w[i] = width * Mathf.Max(g, i == rows - 1 ? tipW : 0.02f);
            float turn = -droop / (rows - 1), c = Mathf.Cos(turn), sn = Mathf.Sin(turn);
            d = d * c + up * sn;
            x += d * (len / (rows - 1));
        }
        Strip(o, p, s, w, at, flex, U(id, 92), part, null, fold);
    }

    public static Shape Build(GpuFloraLayout.WaterKind kind, int lod, int variant = 0)
    {
        var o = new Shape();
        switch (kind)
        {
            case GpuFloraLayout.WaterKind.Eelgrass: Eelgrass(o, lod); break;
            case GpuFloraLayout.WaterKind.SeaLettuce: Lettuce(o, lod); break;
            case GpuFloraLayout.WaterKind.RedAlga: Feather(o, lod); break;
            case GpuFloraLayout.WaterKind.Kelp: Kelp(o, lod); break;
            case GpuFloraLayout.WaterKind.BladderWrack: Wrack(o, lod); break;
            case GpuFloraLayout.WaterKind.Pondweed: Pondweed(o, lod); break;
            case GpuFloraLayout.WaterKind.Anemone: Anemone(o, lod); break;
            case GpuFloraLayout.WaterKind.TubeSponge: Sponge(o, lod); break;
            case GpuFloraLayout.WaterKind.SeaFan: Fan(o, lod); break;
            case GpuFloraLayout.WaterKind.StagCoral: Stag(o, lod); break;
            case GpuFloraLayout.WaterKind.SoftCoral: Fingers(o, lod); break;
            case GpuFloraLayout.WaterKind.LilyPad: Pad(o, lod); break;
            case GpuFloraLayout.WaterKind.BullKelp: BullKelp(o, lod, variant); break;
            case GpuFloraLayout.WaterKind.ForestKelp: ForestKelp(o, lod, variant); break;
            case GpuFloraLayout.WaterKind.BarrelSponge: Barrel(o, lod, variant); break;
            case GpuFloraLayout.WaterKind.TableCoral: Table(o, lod, variant); break;
            case GpuFloraLayout.WaterKind.BlackCoral: BlackCoral(o, lod, variant); break;
            case GpuFloraLayout.WaterKind.GiantPad: GiantPad(o, lod); break;
            default: Flower(o, lod); break;
        }
        return o;
    }

    // ---- the kinds (size 1: a plant about 1 m across or high, unless said) ----

    // A shoot of long ribbon leaves from one sheath, the outer ones shorter and leaning more.
    static void Eelgrass(Shape o, int lod)
    {
        int n = lod == 0 ? 5 : lod == 1 ? 4 : 3, rows = lod == 0 ? 8 : lod == 1 ? 5 : 3;
        for (int i = 0; i < n; i++)
        {
            float a = i * 2.4f + R(i, 1, -0.3f, 0.3f), out01 = (float)i / 5f;
            float len = Mathf.Lerp(1f, 0.55f, out01) * R(i, 2, 0.9f, 1.05f);
            Vector3 dir = Dir(a, Mathf.PI * 0.5f - Mathf.Lerp(0.05f, 0.3f, out01));
            Leaf(o, Dir(a, 0f) * 0.008f, dir, Dir(a + 1.57f, 0f), len, lod == 2 ? 0.0135f : 0.0095f, rows, R(i, 3, 0.15f, 0.55f), 0.12f, 0f, 0.05f, 10 + i, 0.25f, Part.Leaf, 0f, 0.35f, R(i, 4, -0.8f, 0.8f));
        }
    }

    // Broad thin sheets with ruffled edges from one small foot.
    static void Lettuce(Shape o, int lod)
    {
        int n = lod == 0 ? 5 : lod == 1 ? 4 : 3, cols = lod == 0 ? 8 : lod == 1 ? 5 : 3, rows = lod == 0 ? 5 : lod == 1 ? 3 : 2;
        for (int i = 0; i < n; i++)
        {
            float turn = i * 2.4f + R(i, 11, -0.4f, 0.4f), rise = R(i, 12, 0.35f, 1.15f), len = R(i, 13, 0.6f, 1f) * 0.55f, open = R(i, 14, 1.3f, 2.1f);
            Vector3 mid = Dir(turn, rise), side = Dir(turn + 1.5708f, 0f), up = Vector3.Cross(side, mid).normalized;
            int b = o.v.Count;
            float ph = 6.28f * U(i, 15);
            Vector3 At(float r, float c)
            {
                float a = (c - 0.5f) * open, edge = r * r;
                float ruffle = 0.13f * edge * Mathf.Sin(c * 15f + ph) + 0.06f * edge * Mathf.Sin(c * 31f + 2f * ph);
                float reach = len * r * (0.82f + 0.12f * Mathf.Sin(c * 9f + ph) + 0.06f * Mathf.Sin(c * 23f));
                return (mid * Mathf.Cos(a) + side * Mathf.Sin(a)) * reach + up * (len * (ruffle + 0.3f * r * r - 0.25f * r)) + Vector3.up * 0.01f;
            }
            for (int r = 0; r <= rows; r++)
                for (int c = 0; c <= cols; c++)
                {
                    float fr = Mathf.Lerp(0.04f, 1f, (float)r / rows), fc = (float)c / cols;
                    Vector3 dr = At(fr + 0.02f, fc) - At(fr - 0.02f, fc), dc = At(fr, fc + 0.01f) - At(fr, fc - 0.01f);
                    o.v.Add(new Vertex { pos = At(fr, fc), normal = Vector3.Cross(dr * 100f, dc * 100f).normalized, phase = U(i, 16), flex = 0.05f * fr * fr, uv = new Vector2(2f * fc - 1f, fr), part = 0f });
                }
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    int a = b + r * (cols + 1) + c, d = a + cols + 1;
                    o.t.Add(a); o.t.Add(d); o.t.Add(a + 1); o.t.Add(a + 1); o.t.Add(d); o.t.Add(d + 1);
                }
        }
    }

    // A flat feathery tuft: a few main stalks, each with alternating side branches that carry a comb of short ones.
    static void Feather(Shape o, int lod)
    {
        int stalks = lod == 0 ? 4 : lod == 1 ? 3 : 3, twigs = lod == 0 ? 13 : lod == 1 ? 9 : 5;
        for (int s = 0; s < stalks; s++)
        {
            float turn = R(0, 21, 0f, 6.28f) + s * 1.9f, lean = R(s, 22, 0.1f, 0.6f), len = R(s, 23, 0.65f, 1f) * 0.55f;
            Vector3 d = Dir(turn, 1.5708f - lean), side = Dir(turn + 1.5708f + R(s, 24, -0.5f, 0.5f), 0f), face = Vector3.Cross(side, d).normalized;
            int from = o.v.Count;
            Vector3 Axis(float f) => d * (len * f) + side * (0.05f * len * Mathf.Sin(5f * f + s)) + face * (-0.18f * len * f * f);
            Leaf(o, Vector3.zero, d, side, len, 0.006f, lod == 2 ? 3 : 5, 0.36f, 0f, 0f, 0.03f, 30 + s, 0.1f, Part.Stem, 0f, 0.3f);
            for (int k = 0; k < twigs; k++)
            {
                float f = Mathf.Lerp(0.14f, 0.97f, (k + 0.5f) / twigs), sg = (k & 1) == 0 ? 1f : -1f, l = len * 0.42f * Mathf.Sin(Mathf.PI * Mathf.Clamp(0.18f + 0.78f * (1f - f), 0f, 0.62f)) * R(50 * s + k, 25, 0.8f, 1.15f);
                Vector3 e = (d * 0.75f + side * sg + face * R(50 * s + k, 26, -0.25f, 0.25f)).normalized, es = Vector3.Cross(face, e).normalized;
                float fx = 0.03f * f * f;
                int before = o.v.Count;
                Leaf(o, Axis(f), e, es, l, lod == 0 ? 0.006f : lod == 1 ? 0.017f : 0.03f, 3, R(50 * s + k, 27, -0.5f, 0.3f), 0f, 0f, 0.012f, 40 + 50 * s + k, 0.3f, Part.Leaf);
                if (lod == 0)
                    for (int m = 0; m < 6; m++)   // the comb
                    {
                        float g = 0.18f + 0.14f * m, mg = (m & 1) == 0 ? 1f : -1f;
                        Leaf(o, Axis(f) + e * (l * g), (e + es * mg * 0.9f).normalized, Vector3.Cross(face, e), l * 0.42f * (1.1f - g), 0.0062f, 2, 0f, 0f, 0f, 0.008f, 400 + 50 * s + 6 * k + m, 0.2f);
                    }
                for (int q = before; q < o.v.Count; q++) { var v = o.v[q]; v.flex += fx; o.v[q] = v; }
            }
            Along(o, from, s, d, side);
        }
    }

    // Giant kelp: stipes from one holdfast up to the surface, a wavy blade with a gas float at each step, closer at the top.
    static void Kelp(Shape o, int lod)
    {
        int stipes = lod == 2 ? 2 : 3, rows = lod == 0 ? 15 : lod == 1 ? 8 : 5;
        int blades = lod == 0 ? 26 : lod == 1 ? 17 : 11;
        for (int s = 0; s < stipes; s++)
        {
            float top = KelpTop(s);
            int from = o.v.Count;
            Vector3 Off(float f) => KelpOff(s, f);
            var p = new Vector3[rows]; var r = new float[rows]; var at = new float[rows];
            for (int i = 0; i < rows; i++) { float f = (float)i / (rows - 1); p[i] = Off(f); r[i] = Mathf.Lerp(0.016f, 0.007f, f); at[i] = f * top; }
            Tube(o, p, r, lod == 0 ? 5 : 3, 0f, 0f, 0f, Part.Stem, at);
            SitOnSelf(o, from);
            for (int k = 0; k < blades; k++)
            {
                int id = 100 * s + k;
                float f = Mathf.Lerp(0.1f, 1f, Mathf.Pow((k + 0.5f) / blades, 0.72f)), a = k * 2.5f + R(id, 31, -0.4f, 0.4f);
                float near = Mathf.InverseLerp(0.1f, 1f, f), len = Mathf.Lerp(0.5f, 0.85f, near) * R(id, 32, 0.8f, 1.15f) * (lod == 2 ? 1.15f : 1f);
                Vector3 d = Dir(a, R(id, 33, 0.05f, 0.7f)), foot = Off(f);
                Vector3 b = foot + d * 0.035f;
                int leaf = o.v.Count;
                if (lod == 0) Bulb(o, b + d * 0.03f, d, 0.017f, 0.036f, f * top, 0f, U(id, 34));
                Leaf(o, lod == 0 ? b + d * 0.055f : foot, d, Dir(a + 1.5708f, 0f), len, lod == 0 ? 0.078f : lod == 1 ? 0.09f : 0.12f, lod == 0 ? 7 : lod == 1 ? 4 : 3, R(id, 35, 0.8f, 1.9f), 0.75f, f * top, 0.16f, 1000 + id, 0.3f, Part.Leaf, lod == 0 ? 0.22f : 0f);
                Sit(o, leaf, foot);
            }
            Mark(o, from, s);
        }
        if (lod == 2) return;
        int hold = o.v.Count;
        for (int k = 0; k < (lod == 0 ? 10 : 5); k++)   // the holdfast
        {
            float a = k * 6.283f / (lod == 0 ? 10 : 5) + R(k, 36, -0.2f, 0.2f), l = R(k, 37, 0.14f, 0.26f);
            Vector3 e = Dir(a, 0f);
            Tube(o, new[] { new Vector3(0f, 0.16f, 0f) + e * 0.03f, new Vector3(0f, 0.09f, 0f) + e * (0.6f * l), new Vector3(0f, -0.04f, 0f) + e * l }, new[] { 0.014f, 0.012f, 0.007f }, 4, 0f, 0f, 0f, Part.Stem);
        }
        Sit(o, hold, KelpOff(0, 0f));
    }

    // Flat straps that fork in two again and again; pairs of round bladders, swollen warty tips.
    static void Wrack(Shape o, int lod)
    {
        int deep = lod == 0 ? 4 : lod == 1 ? 3 : 2, stems = lod == 0 ? 5 : lod == 1 ? 4 : 3;
        for (int s = 0; s < stems; s++)
        {
            float turn = s * 2.4f + R(s, 41, -0.3f, 0.3f), rise = R(s, 42, 0.55f, 1.35f);
            Vector3 d = Dir(turn, rise), side = Dir(turn + 1.5708f, 0f);
            int from = o.v.Count;
            Fork(o, Vector3.zero, d, side, 0.2f * (4f / (deep + (deep < 4 ? 0.6f : 0f))) * R(s, 43, 0.85f, 1.1f), lod == 2 ? 0.024f : 0.016f, 0, deep, 7 * s + 1, 0f, lod);
            Along(o, from, s, d, side);
        }
    }
    static void Fork(Shape o, Vector3 p, Vector3 d, Vector3 side, float len, float w, int level, int deep, int id, float flex, int lod)
    {
        bool tip = level == deep - 1;
        Vector3 up = Vector3.Cross(side, d).normalized, q = p + d * len;
        int b = o.v.Count, rows = lod == 0 ? 3 : 2;
        var pp = new Vector3[rows]; var ss = new Vector3[rows]; var ww = new float[rows];
        for (int i = 0; i < rows; i++) { float f = (float)i / (rows - 1); pp[i] = p + d * (len * f); ss[i] = side; ww[i] = w * (tip ? (i == rows - 1 ? 0.75f : i == 0 ? 0.7f : 1.25f) : i == rows - 1 ? 1.25f : 0.85f); }
        Strip(o, pp, ss, ww, 0f, 0f, U(id, 44), tip ? Part.Tip : Part.Leaf, null, lod == 0 ? 0.25f : 0f);
        for (int k = b; k < o.v.Count; k++) { var v = o.v[k]; v.flex = flex + 0.02f * v.uv.y; o.v[k] = v; }
        if (lod == 0 && level > 0 && !tip && U(id, 45) < 0.8f)
            for (int k = -1; k <= 1; k += 2) Bulb(o, p + d * (len * 0.6f) + side * (k * w * 0.95f), d, 0.012f, 0.017f, 0f, flex + 0.012f, U(id, 44));
        if (tip) return;
        for (int k = -1; k <= 1; k += 2)
        {
            float a = R(id, 46 + k, 0.32f, 0.62f) * k;
            Vector3 e = (d * Mathf.Cos(a) + side * Mathf.Sin(a) + up * R(id, 48 + k, -0.2f, 0.2f)).normalized;
            Vector3 es = (side * Mathf.Cos(a) - d * Mathf.Sin(a)).normalized;
            Fork(o, q, e, (es - e * Vector3.Dot(es, e)).normalized, len * R(id, 50 + k, 0.72f, 0.95f), w * 0.9f, level + 1, deep, 2 * id + (k > 0 ? 1 : 0) + 31, flex + 0.02f, lod);
        }
    }

    // Thin stems up to the surface with alternating oval leaves, a few of them floating at the top.
    static void Pondweed(Shape o, int lod)
    {
        int stems = lod == 2 ? 2 : 3, rows = lod == 0 ? 9 : 5, leaves = lod == 0 ? 15 : lod == 1 ? 11 : 7;
        for (int s = 0; s < stems; s++)
        {
            float top = PondTop(s);
            int from = o.v.Count;
            Vector3 Off(float f) => PondOff(s, f);
            var p = new Vector3[rows]; var r = new float[rows]; var at = new float[rows];
            for (int i = 0; i < rows; i++) { float f = (float)i / (rows - 1); p[i] = Off(f); r[i] = 0.0035f; at[i] = f * top; }
            Tube(o, p, r, 3, 0f, 0f, 0f, Part.Stem, at);
            SitOnSelf(o, from);
            for (int k = 0; k < leaves; k++)
            {
                int id = 5000 + 60 * s + k;
                float f = Mathf.Lerp(0.12f, 0.96f, (k + 0.5f) / leaves), a = k * 2.6f + R(id, 61, -0.4f, 0.4f);
                Vector3 d = Dir(a, R(id, 62, 0.2f, 0.7f));
                int leaf = o.v.Count;
                Leaf(o, Off(f), d, Dir(a + 1.5708f, 0f), R(id, 63, 0.12f, 0.17f), lod == 2 ? 0.026f : 0.018f, lod == 0 ? 5 : 3, 0.8f, 0.35f, f * top, 0.03f, id, 0.42f, Part.Leaf, lod == 0 ? 0.18f : 0f);
                Sit(o, leaf, Off(f));
            }
            int flat = o.v.Count;
            for (int k = 0; k < 4 && s < 2; k++)   // the floating leaves: flat, broader, glossy
            {
                float a = k * 1.5708f + s + R(k, 64, -0.3f, 0.3f);
                Leaf(o, Off(1f) + Dir(a, 0f) * 0.03f, Dir(a, 0f), Dir(a + 1.5708f, 0f), 0.11f, 0.03f, lod == 0 ? 5 : 3, 0f, 0f, top, 0f, 5400 + k, 0.45f, Part.Tip);
            }
            Sit(o, flat, Off(1f));
            Mark(o, from, s);
        }
    }

    // A column with a crown of tentacles in three rings, soft tips.
    static void Anemone(Shape o, int lod)
    {
        int sides = lod == 0 ? 10 : lod == 1 ? 7 : 5;
        Tube(o, new[] { new Vector3(0f, -0.06f, 0f), new Vector3(0f, 0.04f, 0f), new Vector3(0f, 0.25f, 0f), new Vector3(0f, 0.4f, 0f), new Vector3(0f, 0.41f, 0f) }, new[] { 0.36f, 0.27f, 0.21f, 0.28f, 0.02f }, sides, 0f, 0f, 0f, Part.Stem);
        int rings = lod == 2 ? 2 : 3, rows = lod == 0 ? 5 : lod == 1 ? 3 : 2;
        for (int g = 0; g < rings; g++)
        {
            int n = (lod == 0 ? 11 : lod == 1 ? 8 : 6) + 3 * g;
            for (int k = 0; k < n; k++)
            {
                int id = 6000 + 40 * g + k;
                float a = (k + 0.5f * g) * 6.2832f / n + R(id, 71, -0.12f, 0.12f), rise = Mathf.Lerp(1.35f, 0.45f, g / 2f) + R(id, 72, -0.15f, 0.15f), len = R(id, 73, 0.42f, 0.6f);
                Vector3 d = Dir(a, rise), x = Dir(a, 0f) * Mathf.Lerp(0.1f, 0.26f, g / 2f) + Vector3.up * 0.4f;
                var p = new Vector3[rows]; var r = new float[rows];
                for (int i = 0; i < rows; i++)
                {
                    float f = (float)i / (rows - 1);
                    p[i] = x; r[i] = Mathf.Lerp(0.032f, 0.014f, f) * (lod == 2 ? 1.5f : 1f) + (i == rows - 1 ? 0.006f : 0f);
                    d = (d + Dir(a, 0f) * (0.75f / rows) - Vector3.up * (0.12f / rows)).normalized;
                    x += d * (len / Mathf.Max(1, rows - 1));
                }
                Tube(o, p, r, lod == 0 ? 4 : 3, 0f, 0.09f, U(id, 74), Part.Tip, null, lod == 0);
            }
        }
    }

    // A cluster of tubes with open, rounded mouths and a dark inside.
    static void Sponge(Shape o, int lod)
    {
        int n = lod == 0 ? 7 : lod == 1 ? 6 : 5, sides = lod == 0 ? 10 : lod == 1 ? 7 : 5;
        for (int i = 0; i < n; i++)
        {
            float a = i * 2.4f, away = 0.12f * Mathf.Sqrt(i), lean = 0.1f + 0.11f * i / 3f, len = R(i, 81, 0.5f, 1f) * (1f - 0.05f * i), w = R(i, 82, 0.065f, 0.1f);
            Vector3 f0 = Dir(a, 0f) * away, d = Dir(a, 1.5708f - lean), bow = Vector3.up * 0.12f;
            Vector3 P(float t) => f0 + d * (len * t) + bow * (len * t * t) + new Vector3(0f, -0.05f, 0f);
            Tube(o, new[] { P(0f), P(0.3f), P(0.65f), P(0.93f), P(1f) }, new[] { w * 0.75f, w, w * 1.12f, w * 1.18f, w * 0.98f }, sides, 0f, 0f, 0f, Part.Leaf);
            if (lod < 2) Tube(o, new[] { P(1f), P(0.9f), P(0.6f) }, new[] { w * 0.98f, w * 0.72f, w * 0.55f }, sides, 0f, 0f, 0f, Part.Inside, null, false, true);
        }
    }

    // A sea fan: one flat, finely branched net across the current.
    static void Fan(Shape o, int lod)
    {
        int deep = lod == 0 ? 7 : lod == 1 ? 6 : 4;
        Net(o, new Vector3(0f, -0.04f, 0f), 1.5708f, 0.2f, lod == 2 ? 0.02f : 0.016f, 0, deep, 1, lod);
        Net(o, new Vector3(0.02f, 0.03f, 0.012f), 2.35f, 0.16f, 0.011f, 1, deep, 501, lod);
        Net(o, new Vector3(-0.02f, 0.03f, -0.012f), 0.75f, 0.16f, 0.011f, 1, deep, 901, lod);
    }
    static void Net(Shape o, Vector3 p, float turn, float len, float w, int level, int deep, int id, int lod)
    {
        Vector3 d = new(Mathf.Cos(turn), Mathf.Sin(turn), 0.12f * Mathf.Sin(3f * turn + level)), side = Vector3.Cross(Vector3.forward, d).normalized, q = p + d * len;
        float far = Mathf.Max(0f, q.y), fx = 0.03f * far * far;
        int b = o.v.Count;
        // two crossed strips near, one far: the branches are round
        Strip(o, new[] { p, q }, new[] { side, side }, new[] { w, w * 0.78f }, 0f, 0f, 0f, level < 2 ? Part.Stem : Part.Leaf);
        if (lod == 0 && level < 4) Strip(o, new[] { p, q }, new[] { Vector3.forward, Vector3.forward }, new[] { w, w * 0.78f }, 0f, 0f, 0f, level < 2 ? Part.Stem : Part.Leaf);
        for (int k = b; k < o.v.Count; k++) { var v = o.v[k]; v.flex = 0.03f * v.pos.y * Mathf.Max(0f, v.pos.y); v.uv = new Vector2(v.uv.x, Mathf.Clamp01(v.pos.y)); o.v[k] = v; }
        if (level + 1 >= deep) return;
        for (int k = -1; k <= 1; k += 2)
        {
            float t = turn + k * R(id, 101 + k, 0.2f, 0.52f);
            t = Mathf.Lerp(t, 1.5708f, 0.06f);
            Net(o, q, t, len * R(id, 104 + k, 0.7f, 0.93f), Mathf.Max(0.0042f, w * 0.76f), level + 1, deep, (2 * id + (k + 1) / 2) % 100000 + 3, lod);
        }
    }

    // Branching stony coral: thick rounded branches that fork outward, pale growing tips.
    static void Stag(Shape o, int lod)
    {
        int n = lod == 0 ? 7 : lod == 1 ? 6 : 5;
        for (int i = 0; i < n; i++)
        {
            float a = i * 2.4f + R(i, 111, -0.3f, 0.3f);
            Antler(o, Dir(a, 0f) * (0.05f * Mathf.Sqrt(i)) - Vector3.up * 0.05f, Dir(a, i == 0 ? 1.45f : R(i, 112, 0.6f, 1.15f)), R(i, 113, 0.28f, 0.38f), 0.043f, 0, lod == 2 ? 2 : 3, 13 * i + 7, lod);
        }
    }
    static void Antler(Shape o, Vector3 p, Vector3 d, float len, float r, int level, int deep, int id, int lod)
    {
        bool tip = level == deep - 1;
        Vector3 e = (d + Vector3.up * 0.35f).normalized, m = p + d * (len * 0.55f), q = m + e * (len * 0.45f);
        Tube(o, new[] { p, m, q }, new[] { r, r * 0.88f, r * (tip ? 0.5f : 0.78f) }, lod == 0 ? 6 : lod == 1 ? 4 : 3, 0f, 0f, 0f, tip ? Part.Tip : Part.Leaf, null, tip);
        if (tip) return;
        int n = lod == 2 ? 2 : 3;
        float t0 = U(id, 121) * 6.28f;
        Vector3 x = Vector3.Cross(e, Mathf.Abs(e.y) < 0.9f ? Vector3.up : Vector3.right).normalized, y = Vector3.Cross(e, x);
        for (int k = 0; k < n; k++)
        {
            float t = t0 + k * 6.2832f / n, open = R(id, 122 + k, 0.4f, 0.75f);
            Vector3 g = (e * Mathf.Cos(open) + (x * Mathf.Cos(t) + y * Mathf.Sin(t)) * Mathf.Sin(open)).normalized;
            Antler(o, Vector3.Lerp(m, q, 0.55f + 0.2f * k), g, len * R(id, 126 + k, 0.6f, 0.85f), r * 0.8f, level + 1, deep, 3 * id + k + 11, lod);
        }
    }

    // Dead man's fingers: a few fat, blunt, soft lobes.
    static void Fingers(Shape o, int lod)
    {
        int n = lod == 0 ? 6 : lod == 1 ? 5 : 4, sides = lod == 0 ? 9 : lod == 1 ? 6 : 5;
        for (int i = 0; i < n; i++)
        {
            float a = i * 2.4f + 0.7f, lean = 0.12f + 0.15f * Mathf.Sqrt(i), len = R(i, 131, 0.55f, 1f) * (1f - 0.06f * i), w = R(i, 132, 0.1f, 0.15f);
            Vector3 d = Dir(a, 1.5708f - lean), b = Dir(a, 0f) * (0.09f * Mathf.Sqrt(i)) - Vector3.up * 0.06f, s = Dir(a + 1.57f, 0f) * (0.08f * len);
            Vector3 P(float t) => b + d * (len * t) + s * Mathf.Sin(4f * t + i);
            Tube(o, new[] { P(0f), P(0.3f), P(0.6f), P(0.85f), P(0.96f), P(1f) }, new[] { w * 0.9f, w * 0.85f, w, w * 0.88f, w * 0.55f, w * 0.1f }, sides, 0f, 0.05f, U(i, 133), Part.Leaf);
        }
    }

    // A floating pad: a disc of radius 1 with its notch, edge turned up a little, and the stalk down to the bed (at -1).
    static void Pad(Shape o, int lod)
    {
        int n = lod == 0 ? 26 : lod == 1 ? 14 : 9, b = o.v.Count;
        o.v.Add(new Vertex { pos = Vector3.zero, normal = Vector3.up, uv = Vector2.zero, part = 0f });
        for (int g = 0; g < 2; g++)
            for (int k = 0; k <= n; k++)
            {
                float a = Mathf.Lerp(0.17f, 6.283f - 0.17f, (float)k / n), r = g == 0 ? 0.6f : 1f, wob = 1f + 0.025f * Mathf.Sin(3f * a) + 0.02f * Mathf.Sin(5f * a + 1f);
                float notch = Mathf.Min(1f, 0.82f + 1.2f * Mathf.Min(a - 0.17f, 6.113f - a));
                var q = new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * (r * wob * (g == 1 ? notch : 1f));
                if (g == 1) q.y = 0.035f + 0.025f * Mathf.Sin(4f * a + 2f);
                o.v.Add(new Vertex { pos = q, normal = (Vector3.up - 0.12f * g * new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a))).normalized, uv = new Vector2(a / 3.1416f - 1f, r), part = 0f });
            }
        for (int k = 0; k < n; k++) { int a = b + 1 + k, c = a + n + 1; o.t.Add(b); o.t.Add(a + 1); o.t.Add(a); o.t.Add(a); o.t.Add(a + 1); o.t.Add(c); o.t.Add(a + 1); o.t.Add(c + 1); o.t.Add(c); }
        if (lod == 2) return;
        Tube(o, new[] { new Vector3(0.3f, 0f, 0.1f), new Vector3(0.12f, 0f, 0.05f), new Vector3(0f, -0.005f, 0f) }, new[] { 0.022f, 0.022f, 0.022f }, 3, 0f, 0f, 0f, Part.Stem, new[] { -1f, -0.45f, 0f });
    }

    // The flower: three rings of pointed petals opening round a tuft of stamens; size = its radius. Stands just over the water.
    static void Flower(Shape o, int lod)
    {
        int rings = lod == 2 ? 2 : 3, rows = lod == 0 ? 6 : lod == 1 ? 4 : 3;
        for (int g = 0; g < rings; g++)
        {
            int n = 9 - g;
            for (int k = 0; k < n; k++)
            {
                float a = (k + 0.5f * (g & 1)) * 6.2832f / n, rise = Mathf.Lerp(0.28f, 1.2f, g / 2f);
                Vector3 d = Dir(a, rise);
                Leaf(o, Dir(a, 0f) * 0.1f + Vector3.up * (0.05f + 0.05f * g), d, Dir(a + 1.5708f, 0f), Mathf.Lerp(0.95f, 0.65f, g / 2f), 0.22f - 0.03f * g, rows, -0.55f, 0f, 0f, 0f, 7000 + 10 * g + k, 0.5f, Part.Leaf, lod < 2 ? -0.35f : 0f);
            }
        }
        int m = lod == 0 ? 16 : lod == 1 ? 8 : 4;
        for (int k = 0; k < m; k++)
        {
            float a = k * 2.4f, r = 0.17f * Mathf.Sqrt((k + 0.5f) / m);
            Leaf(o, Dir(a, 0f) * r * 0.5f + Vector3.up * 0.1f, (Dir(a, 0f) * r * 1.6f + Vector3.up * 0.4f).normalized, Dir(a + 1.57f, 0f), 0.3f, lod == 0 ? 0.018f : 0.035f, 3, -0.4f, 0f, 0f, 0f, 7100 + k, 0.7f, Part.Tip, 0f, 0.5f);
        }
    }
}
