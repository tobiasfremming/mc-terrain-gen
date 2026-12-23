using System;
using System.Runtime.CompilerServices;
using UnityEngine;

// CPU mirror of the bark tubes (shrub GPU system plan, Task 6): Shrub.shader _SHRUB_TUBE (ShrubTubeVertex) and
// ShrubSystem.compute CSTubeCull's bin pick, in the same order with the same constants, so EditMode tests
// (ShrubTubeTests) and the offline harness can check the tube against the swept LOD0 bark mesh without a GPU.
// Managed maths only (no Unity natives), like ShrubBuild below Build and ShrubWindModel.
//
// A strand (ShrubTube, <= MaxStrandSegments consecutive segments of one axis) is one instance of a fixed ring template
// per LOD bin: BinSides[bin] sides (+ the seam column, so UV0.x runs 0..girth), BinRingsPerSegment[bin] rings per
// segment at t = q / R (the first segment of a collar strand at t = (q / R)^2, where the collar is), one start ring and
// one tip cap vertex. Forward ring i (0 = the strand's start .. Count x R = its end):
//   i = 0, firstOfAxis   the sunk start ring (pivot - T0 x sink, as SweepAxis: inside the parent, or under the ground)
//   i = 0, otherwise     the PREVIOUS segment's ring at t = 1, so this strand and the one before compute the joint ring
//                        from identical inputs (bit-equal at rest and in any wind: same segment, same frames, and the
//                        t = 1 path reads only the segment and the next axis)
//   i >= 1               segment (i - 1) / R of the strand at its ring t
// Every ring vertex moves with its own segment's frame at its t (ShrubWindModel.MovePoint), as the mesh bark does.
// The template is stored END FIRST (template ring j = forward ring Count x R - j, the cap on template ring 0): a strand
// with fewer than 4 segments leaves the template's last rings unused, and the vertex shader writes those as NaN (the
// rasteriser drops every triangle touching one; Unity's VFX Graph kills primitives the same way).
public static class ShrubTubeCpu
{
    public static readonly int[] BinSides = { 8, 5, 3 }, BinRingsPerSegment = { 4, 2, 1 };
    public const int MaxStrandSegments = 4, Bins = 3;
    // Bin pick (CSTubeCull), in pixels of the strand's thickest radius (its first segment's r0 x scale): drop below
    // DropPixels (dithered per part x 0.6 .. 1.4), bin 0 at >= Bin0Pixels, bin 1 at >= Bin1Pixels (dithered x 0.8 .. 1.2).
    public const float DropPixels = 0.5f, Bin0Pixels = 4f, Bin1Pixels = 1.5f;
    // Reference camera of the harness's tVerts column: 1080 px tall, 60 deg vertical field of view.
    public static float PixelAngle(float verticalFovDeg, float heightPixels) =>
        2f * (float)Math.Tan(0.5 * verticalFovDeg * Math.PI / 180.0) / Math.Max(1f, heightPixels);

    // ---- LOD bins -------------------------------------------------------------------------------------------------
    // Never more sides than the level's ringSidesByLevel (9 7 5 4 3), except level 1 (7) on bin 0's 8, as the spec allows.
    public static int MinBin(int level) => level <= 1 ? 0 : level == 2 ? 1 : 2;

    // = ShrubTubeHash01 (ShrubCommon.hlsl, = ShrubHash01)
    public static float Hash01(uint h)
    {
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return (h >> 8) * (1f / 16777216f);
    }

    // The per-part dither hash of a strand (CSTubeCull: local tube index, instance hash).
    public static uint PartHash(uint instanceHash, int tube) => (uint)tube * 0x9E3779B9u + instanceHash;

    public static int PickBin(float distance, float radius, float pixelAngle, int level, uint hash, out bool drop)
    {
        float h = Hash01(hash);
        float px = radius / Math.Max(distance * pixelAngle, 1e-9f);
        drop = px < DropPixels * (0.6f + 0.8f * h);
        float jit = 0.8f + 0.4f * h;
        int bin = px >= Bin0Pixels * jit ? 0 : px >= Bin1Pixels * jit ? 1 : 2;
        return Math.Max(bin, MinBin(level));
    }

    public static int RingsPerStrand(int bin) => 1 + MaxStrandSegments * BinRingsPerSegment[bin];
    public static int VerticesPerInstance(int bin) => RingsPerStrand(bin) * (BinSides[bin] + 1) + 1;
    public static int IndexCount(int bin) => (RingsPerStrand(bin) - 1) * BinSides[bin] * 6 + BinSides[bin] * 3;
    // Vertices a strand of `count` segments really shows (the rest of the template is NaN).
    public static int UsedVertices(int bin, int count) => (1 + count * BinRingsPerSegment[bin]) * (BinSides[bin] + 1) + 1;

    // Template vertex id = templateRing x (sides + 1) + side; the cap = RingsPerStrand x (sides + 1). Wound like
    // ShrubBuild.Stitch (outside = front face) with the forward ring order reversed.
    public static ushort[] TemplateIndices(int bin)
    {
        int S = BinSides[bin], NR = RingsPerStrand(bin), W = S + 1;
        var idx = new ushort[IndexCount(bin)];
        int n = 0;
        for (int j = 0; j + 1 < NR; j++)
        {
            int A = (j + 1) * W, B = j * W;   // A: the earlier forward ring, B: the later one
            for (int k = 0; k < S; k++)
            {
                idx[n++] = (ushort)(A + k); idx[n++] = (ushort)(B + k + 1); idx[n++] = (ushort)(B + k);
                idx[n++] = (ushort)(A + k); idx[n++] = (ushort)(A + k + 1); idx[n++] = (ushort)(B + k + 1);
            }
        }
        int cap = NR * W;
        for (int k = 0; k < S; k++) { idx[n++] = (ushort)k; idx[n++] = (ushort)(k + 1); idx[n++] = (ushort)cap; }
        return idx;
    }

    // ---- rings ----------------------------------------------------------------------------------------------------
    // Which segment and t forward ring `ring` of a strand sits on (sunk: the axis start ring).
    public static void RingSpec(in ShrubTube tb, int ring, int bin, out int segment, out float t, out bool sunk, out int strandIndex)
    {
        int R = BinRingsPerSegment[bin];
        sunk = false;
        if (ring <= 0)
        {
            strandIndex = -1;
            if (tb.FirstOfAxis) { segment = tb.Segment(0); t = 0f; sunk = true; strandIndex = 0; }
            else { segment = tb.Prev; t = 1f; }
            return;
        }
        int k = (ring - 1) / R, q = (ring - 1) - k * R + 1;
        strandIndex = k;
        segment = tb.Segment(k);
        t = q == R ? 1f : q / (float)R;   // = the shader: exactly 1 at a segment end (the joint's t >= 1 path)
        if (k == 0 && tb.Collar) t = t * t;
    }

    static Vector3 Axis(ShrubData d, int seg) => d.Segments[seg].Axis;

    // Normalised, or the fallback when (nearly) zero (SweepAxis's node tangent rule).
    static Vector3 Norm(Vector3 v, Vector3 fallback)
    {
        float l2 = v.x * v.x + v.y * v.y + v.z * v.z;
        if (!(l2 > 1e-8f)) return fallback;
        float l = (float)Math.Sqrt(l2);
        return new Vector3(v.x / l, v.y / l, v.z / l);
    }

    // = ShrubTubeCentre: rest centre and unit tangent at t. axPrev / axNext: the neighbouring axes (the own axis at an
    // axis end). t >= 1 reads only the segment and axNext, so both strands at a joint compute the same bits.
    public static void Centre(in ShrubSegment g, Vector3 axPrev, Vector3 axNext, bool straight, float t, out Vector3 c, out Vector3 T)
    {
        Vector3 a = g.Pivot, ax = g.Axis;
        float len = g.Length;
        Vector3 b = a + ax * len;
        bool line = straight || len < 1e-6f;
        if (t >= 1f)
        {
            c = b;
            T = line ? ax : Norm(ax + axNext, ax);
            return;
        }
        if (line)
        {
            c = a + (b - a) * t;
            T = ax;
            return;
        }
        Vector3 m0 = Norm(axPrev + ax, ax) * len, m1 = Norm(ax + axNext, ax) * len;
        ShrubBuild.Hermite(a, b, m0, m1, t, out c, out Vector3 dv);
        T = Norm(dv, ax);
    }

    // The axis constants a strand carries (SweepAxis: flare, own radius, parent radius, sink, arc at the pivot).
    public struct AxisInfo
    {
        public float flare, ownR, parentR, sink, along0;
        public bool root, straight;
        public int level;
    }

    public static AxisInfo AxisOf(ShrubData d, ShrubBuildSettings s, in ShrubTube tb)
    {
        ShrubSegment a = d.Segments[tb.axisStart];
        return new AxisInfo
        {
            root = tb.Root,
            straight = tb.Straight,
            level = tb.Level,
            flare = tb.Root ? s.rootFlare : s.collar,
            ownR = Math.Max(s.minRadius, a.sideRadius1.w),
            parentR = tb.ParentRadius,
            sink = tb.Sink,
            along0 = a.wind.y,
        };
    }

    // Rest ring at (segment, t) of the axis: centre, tangent, seam side and radius (sunk = the axis start ring).
    static void RestRing(ShrubData d, ShrubBuildSettings s, in AxisInfo ai, int seg, Vector3 axPrev, Vector3 axNext, float t, bool sunk,
                         out Vector3 c, out Vector3 T, out Vector3 u, out float r, out float alongM)
    {
        ShrubSegment g = d.Segments[seg];
        float axisHash = g.wind.z;
        if (sunk)
        {
            T = Norm(g.Axis + g.Axis, g.Axis);
            c = g.Pivot - T * ai.sink;
            alongM = ai.along0 - ai.sink;
            r = ShrubBuild.RingRadius(g.axisRadius0.w, 0f, -ai.sink, ai.flare, ai.ownR, ai.parentR, ai.root, alongM, axisHash, s);
        }
        else
        {
            Centre(g, axPrev, axNext, ai.straight, t, out c, out T);
            alongM = g.wind.y + t * g.Length;
            float baseR = g.axisRadius0.w + (g.sideRadius1.w - g.axisRadius0.w) * t;
            r = ShrubBuild.RingRadius(baseR, t, alongM - ai.along0, ai.flare, ai.ownR, ai.parentR, ai.root, alongM, axisHash, s);
        }
        u = Seam(g.sideRadius1, T);
    }

    // = ShrubTubeSeam: the segment's recorded seam side projected onto the ring plane.
    public static Vector3 Seam(Vector4 side, Vector3 T)
    {
        var sd = new Vector3(side.x, side.y, side.z);
        Vector3 u = sd - T * Vector3.Dot(sd, T);
        if (u.sqrMagnitude < 1e-10f) u = Vector3.right - T * T.x;
        if (u.sqrMagnitude < 1e-10f) u = Vector3.forward - T * T.z;
        return Norm(u, Vector3.right);
    }

    // ---- per-variant lookups (built once per ShrubData from its Tubes) ---------------------------------------------
    sealed class Lookup { public int[] tubeOf, prevOf, nextOf; }
    static readonly ConditionalWeakTable<ShrubData, Lookup> s_lookups = new ConditionalWeakTable<ShrubData, Lookup>();

    static Lookup LookupOf(ShrubData d) => s_lookups.GetValue(d, BuildLookup);

    static Lookup BuildLookup(ShrubData d)
    {
        int n = d.Segments.Length;
        var lk = new Lookup { tubeOf = new int[n], prevOf = new int[n], nextOf = new int[n] };
        for (int i = 0; i < n; i++) { lk.tubeOf[i] = -1; lk.prevOf[i] = -1; lk.nextOf[i] = -1; }
        if (d.Tubes != null)
            for (int ti = 0; ti < d.Tubes.Length; ti++)
            {
                ShrubTube tb = d.Tubes[ti];
                int c = tb.Count;
                for (int k = 0; k < c; k++)
                {
                    int sg = tb.Segment(k);
                    if (sg < 0) continue;
                    lk.tubeOf[sg] = ti;
                    lk.prevOf[sg] = k > 0 ? tb.Segment(k - 1) : tb.Prev;
                    lk.nextOf[sg] = k < c - 1 ? tb.Segment(k + 1) : tb.Next;
                }
            }
        return lk;
    }

    public static int TubeOf(ShrubData d, int segment) => LookupOf(d).tubeOf[segment];

    static void Move(ShrubData d, ShrubWindModel.State st, int seg, float t, ref Vector3 c, ref Vector3 T)
    {
        if (st == null) return;
        ShrubWindModel.Frame f = st.frames[seg];
        Vector4 q = ShrubWindModel.QNlerp(f.q0, f.q1, t);
        c = ShrubWindModel.MovePoint(f, d.Segments[seg], t, c);
        T = ShrubWindModel.QRotate(q, T);
    }

    // The tube's ring at (segment, t) (st null = rest): centre, unit tangent, radius (before ovality).
    public static void RingAt(ShrubData d, ShrubBuildSettings s, int segment, float t, ShrubWindModel.State st,
                              out Vector3 centre, out Vector3 tangent, out float radius)
    {
        Lookup lk = LookupOf(d);
        int ti = lk.tubeOf[segment];
        if (ti < 0) throw new ArgumentException("segment " + segment + " is in no tube");
        AxisInfo ai = AxisOf(d, s, d.Tubes[ti]);
        Vector3 ax = Axis(d, segment);
        Vector3 axPrev = lk.prevOf[segment] >= 0 ? Axis(d, lk.prevOf[segment]) : ax;
        Vector3 axNext = lk.nextOf[segment] >= 0 ? Axis(d, lk.nextOf[segment]) : ax;
        RestRing(d, s, ai, segment, axPrev, axNext, t, false, out centre, out tangent, out _, out radius, out _);
        Move(d, st, segment, t, ref centre, ref tangent);
    }

    // The sunk start ring of the axis that starts at `axisStartSegment`.
    public static void StartRingAt(ShrubData d, ShrubBuildSettings s, int axisStartSegment, ShrubWindModel.State st,
                                   out Vector3 centre, out Vector3 tangent, out float radius)
    {
        int ti = LookupOf(d).tubeOf[axisStartSegment];
        if (ti < 0) throw new ArgumentException("segment " + axisStartSegment + " is in no tube");
        AxisInfo ai = AxisOf(d, s, d.Tubes[ti]);
        RestRing(d, s, ai, axisStartSegment, Vector3.zero, Vector3.zero, 0f, true, out centre, out tangent, out _, out radius, out _);
        Move(d, st, axisStartSegment, 0f, ref centre, ref tangent);
    }

    // Forward ring `ring` (0 .. Count x R), side `side` (0 .. sides; sides repeats 0, the seam column) of strand `tube` in
    // `bin`, moved by st (null = rest). Past the strand's last ring: NaN (the shader's unused template rings).
    public static Vector3 RingPoint(ShrubData d, ShrubBuildSettings s, int tube, int ring, int side, int bin, ShrubWindModel.State st)
    {
        ShrubTube tb = d.Tubes[tube];
        int R = BinRingsPerSegment[bin], S = BinSides[bin];
        if (ring > tb.Count * R) return new Vector3(float.NaN, float.NaN, float.NaN);
        RingSpec(tb, ring, bin, out int seg, out float t, out bool sunk, out int k);
        AxisInfo ai = AxisOf(d, s, tb);
        Vector3 ax = Axis(d, seg);
        Vector3 axPrev = ax, axNext = ax;
        if (!sunk && k < 0)
            axNext = Axis(d, tb.Segment(0));           // the previous segment's end: its next is this strand's first
        else if (!sunk)
        {
            int p = k > 0 ? tb.Segment(k - 1) : tb.Prev;
            int nx = k < tb.Count - 1 ? tb.Segment(k + 1) : tb.Next;
            if (p >= 0) axPrev = Axis(d, p);
            if (nx >= 0) axNext = Axis(d, nx);
        }
        RestRing(d, s, ai, seg, axPrev, axNext, t, sunk, out Vector3 c, out Vector3 T, out Vector3 u, out float r, out float alongM);
        Vector3 v = Vector3.Cross(T, u);
        int kk = side >= S ? 0 : side;
        float ang = kk * (2f * Mathf.PI / S);
        float ca = (float)Math.Cos(ang), sa = (float)Math.Sin(ang);
        float phase = alongM * 5.3f + d.Segments[seg].wind.z * 6.2831853f;
        float ov = 1f + s.ovality * (float)Math.Cos(2f * ang + phase);
        Vector3 p0 = c + (u * ca + v * sa) * (r * ov);
        if (st == null) return p0;
        return ShrubWindModel.MovePoint(st.frames[seg], d.Segments[seg], t, p0);
    }
}

// Tree-scale system distances (GPU trees plan 2026-12-23, Task 10): the one copy, read by ShrubSystemSettings.TreeScale()
// and the offline harness's TREECOST row (Tools~/PlantGates/shrub; ShrubSystem.cs is not compiled there). Starting values;
// the user tunes. Kept leaves grow by min(rsqrt(keep), GrowCap) (ShrubSystem.compute CSLeafCull), so the crown's leaf
// cover keep x grow^2 holds only while keepFar >= 1 / GrowCap^2 (~0.346): below it far crowns go bare.
public static class ShrubTreeScale
{
    public const float WindDistance = 120f;
    public const int WindPool = 16;
    public const float ThinStart = 20f, ThinEnd = 70f, KeepFar = 0.35f, LodDistance = 35f;
    public const float FarShadingStart = 10f, FarShadingEnd = 80f, BillboardStart = 25f, BillboardEnd = 120f;
    public const float BarkLod1 = 30f, BarkLod2 = 75f, BarkLodFade = 6f;
    public const float OcclusionDepthMargin = 0.2f;
    public const int LeafListCapacity = 131072, BarkListCapacity = 64;
    public const float GrowCap = 1.7f;   // = CSLeafCull's grow clamp
    public const float MinCoverKeep = 1f / (GrowCap * GrowCap);
    // Clump cards (Task 7b; research 2026-12-23-foliage-clumps §4.1.5): the cards carry the crown's cover, so they keep
    // 1 to CardThinStart and thin to CardKeepFar by CardThinEnd (grow 1 / sqrt(0.5) = 1.41: keep x grow^2 = 1, cover
    // held); the loose leaves over them thin from LooseThinStart to none at LooseThinEnd and cast shadows only within
    // LooseShadowDistance (the cards' shadow reads leafy). Read while a variant has cards (ThinParams in both paths).
    public const float CardThinStart = 70f, CardThinEnd = 150f, CardKeepFar = 0.5f;
    public const float LooseThinStart = 15f, LooseThinEnd = 50f, LooseKeepFar = 0f, LooseShadowDistance = 20f;
    // Each list (near / far / shadow) must hold a species' whole grove at its card budget: the most trees of one species
    // in the grove (GpuFloraLayout.TreeCounts, 3) x the largest maxClumpCards (oak 3000) x the build's overshoot (the
    // last card of a pad can pass the budget, <= ~2 % in the harness; 1.1 allowed) = 9900, plus headroom: 16384.
    // TreeTests.TreeScale_ListsHoldTheGrove checks it against the assets' budgets.
    public const int CardListCapacity = 16384;
    public const float CardBudgetOvershoot = 1.1f;
    public static float Grow(float keep) => Math.Min(1f / (float)Math.Sqrt(Math.Max(keep, 0.05f)), GrowCap);
}
