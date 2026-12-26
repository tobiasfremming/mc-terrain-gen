using System;
using System.Collections.Generic;
using UnityEngine;

// Fillet-offset joints (GPU trees plan 2026-12-23, Task 3e): branches grown together instead of tubes stuck into tubes.
// The user (2026-12-23): "merge the segments ... so that we can never see that its part of different primitives"; after
// the fused-mesh spike (13-100x the triangles) the approved route is the swept tubes + an SDF fillet offset at joints.
//
// Per bark LOD (LOD0, LOD1; the far LOD keeps its tubes as they are), after ShrubGnarl.Deform and before the break caps:
//   1. Rings. SweepAxis adds rings (Densify) around every sprout on the parent and over the child's emergence zone, so
//      the fillet has rings to land on (no gap longer than RingStepRadii x the child radius there, x the LOD's ringScale).
//   2. Buried child rings. The child's rings behind its pivot (the sunk start ring) are pulled inside the parent where
//      they poke through it (a narrow fork's slit); then every child ring that lies wholly inside the parent is dropped
//      except the last one (the closing ring: the tube stays closed, nothing of it shows).
//   3. Offset. A ring vertex within k = jointBlend x min(child r0, parent r) of the other tube of its joint (its own
//      axis' parent at the sprout, or a child sprouting from its axis: the nearest one, so "nearest two only" - its own
//      surface and one other) is pushed along the field gradient onto smin(own, other) = 0 (polynomial smin, radius k):
//      own = the plane through the vertex along its deformed normal (so its own ridges, lobes, twist, noise and damage
//      carry into the fillet unchanged), other = the distance to the other tube's DEFORMED rings (ring tables of this
//      mesh: ridges, split lobes, gnarl and fork swell of the other tube are measured, not estimated). The push itself is
//      not capped by the ring spacing (fix round 1: that cap kept the fillet from forming); instead the push may differ
//      between mesh neighbours by at most GradLimit x their distance (relaxed down), a triangle that still turns over has
//      its pushes halved and then dropped, and the moved vertex never goes inside the other tube. A skirt (2c) lays the
//      child's closing ring on the parent at the fillet's foot, so the child runs out of the parent tangent to it. Its normal is the field gradient m n_own + (1 - m) grad_other (m the smin mix: 1,
//      i.e. the tube normal, at the edge of the fillet). Vertices farther than k keep position, normal and tangent bit for
//      bit (farther than WindBand x k: no fillet data at all).
//   4. Streams (only when on; ShrubBarkGeometry.Uv2 / Uv3, mesh UV2 / UV3; the far LOD gets zeros):
//      UV2 = (other segment id, t on it, wind weight, 0): the tree bark variant (_SHRUB_DRYWOOD) moves the vertex by
//            lerp(own frame point, other frame point, weight) - the crotch stretches instead of the child sliding inside
//            the parent. Weight 0.5 - 0.5 d / (WindBand k) (d = distance to the other tube, clamped 0..1: ~0.5 on the
//            crease from both sides, > 0.5 on buried vertices so they follow the tube they are buried in).
//      UV3 = (the parent's U, V in metres at the nearest parent point, bark weight, +-the parent ring's girth (sign: the
//            parent axis' U runs mirrored, Deform's counter-twist)): child vertices only. Weight 1 on the crease, 0 at
//            BarkBand x k past it: the tree variant height-blends the parent's bark over the child's base (the trunk's
//            bark flows into the branch collar), so the crease has no texture seam. Parent vertices: weight 0.
// Not handled (declared): sibling children meeting each other (a whorl's neighbours), the stool / multi-stem bases (roots
// have no parent), volume twigs and axes swept straight (thin), the tube path (_SHRUB_TUBE).
public static class ShrubJoint
{
    // A/B (like ShrubBuild.GnarlEnabled): false builds every species without fillets whatever jointFillet says.
    public static bool Enabled = true;
    // Test hook: false keeps the rings (densify, buried clip) and the streams but pushes nothing (Fillet_* tests compare).
    internal static bool OffsetEnabled = true;

    internal const float WindBand = 3f;       // x k: how far the wind blend reaches past the crease
    internal const float BarkBand = 0.5f;     // x k: the bark cross-fade band past the crease (narrow: no ghosting)
    internal const float MaxBarkBand = 2.5f;  // x k: Task 7i's widest band (inside WindBand: only fillet vertices carry UV3)
    internal const float RingStepRadii = 0.5f; // densified ring spacing on the child at a joint, in child radii (LOD0; x ringScale)
    internal const float ParentStepRadii = 0.8f;  // the same on the parent (its rings carry its many sides: the cost)
    internal const float GradLimit = 0.5f;    // |push difference| between mesh neighbours <= this x their distance (no folds)
    internal const float PushCap = 2f;        // x k: a safety bound only (the smin solution stays below ~k)
    internal const float SkirtMaxFoot = 2f;   // x k: the skirt's foot at most this far from the crease along the parent
    internal const float SkirtReach = 2.5f;   // x (rp + rc): a slot buried farther along the child than this keeps no skirt
    internal const float SinkCap = 0.5f;      // x k: the deepest a parent vertex sinks under a skirt
    internal const float SkirtMinFoot = 0.6f; // x k: and at least this far (a sibling's tube shortens it down to here)
    internal const float SkirtDepth = 0.004f; // x parent r: the skirt's landing ring sits this far under the parent surface
    // r: LOD1 fillet vs LOD0 may miss by this much more than the fillet-off build. An observed bound, not a derived one
    // (fix round 1: worst +0.17 r, PineInformalUpright; LOD1's fewer child sides land the skirt foot differently)
    internal const float LodAgreeTol = 0.2f;
    internal const float SunkMark = -1f;      // UV3.z of a parent vertex sunk under a skirt (<= 0: no bark blend)
    internal const float SkirtMark = 1.5f;    // UV3.z of a skirt vertex (> 1: the shader's bark weight saturates to the parent's)
    internal const float CreaseWind = 0.5f;
    internal const int SkirtRings = 3;        // buried child rings kept for the skirt (its profile samples, foot to crease); LOD1 one fewer
   // UV2.z at the crease (d = 0 in the child's wind ramp 0.5 - 0.5 d / (3k))
    internal const int SkirtRepairPasses = 32; // skirt vertices of a turned skirt triangle go back under the parent (passes)

    // diagnostics of the last builds on this thread (Check resets them before its fillet-on build; LOD0 + LOD1 summed)
    internal struct ApplyCounts { public int restoredCols, siblingPushSkipped, unskirted, noEmergence, skirtJoints; }
    [ThreadStatic] internal static ApplyCounts Counts;

    public static bool Active(ShrubBuildSettings s) => Enabled && s != null && s.jointFillet && s.jointBlend > 0f;

    // One joint: a lateral axis (child, its first segment) sprouting from a parent segment.
    internal struct Joint
    {
        public int child, parentSeg, parentAxis;
        public float along;       // the parent's along (m from the stool) at the sprout = the child's along at its pivot
        public float rc, rp, k;   // child base radius, parent radius at the sprout, smin radius
        public float sin, cos;    // of the fork angle
        public float hwParent;    // half-width of the parent's densify window (m along)
        public float childReach;  // length of the child's emergence window from its pivot (m along)
    }

    internal sealed class Plan
    {
        public Joint[] joints;
        public float blend;
        // Task 7i item 1: the bark cross-fade band past the crease, x k (ShrubBuildSettings.jointBarkBand; 0 = BarkBand)
        public float barkBand = BarkBand;
        // per joint: the along of the child's first ring not wholly inside the parent, found on LOD0 (Apply runs LOD0 first)
        // and reused by LOD1, so both LODs clip the child at the same place (NaN until LOD0 ran; +inf: LOD0 found the
        // whole child inside its parent, LOD1 then finds no emergence either)
        public float[] emerge;
        // per axis start segment: densify windows in absolute along metres (lo, hi, step at ringScale 1)
        public Dictionary<int, List<Vector3>> windows = new Dictionary<int, List<Vector3>>();
    }

    // eligible[i]: axis start i takes a fillet with its parent (ShrubBuild: a lateral grammar axis, not a volume twig, swept
    // curved at LOD0, its parent too). cont: the continuation of each segment (-1 at an axis end).
    internal static Plan Prepare(ShrubSegment[] segs, int[] cont, bool[] eligible, ShrubBuildSettings s)
    {
        var plan = new Plan { blend = Mathf.Max(0.05f, s.jointBlend), barkBand = s.jointBarkBand > 0f ? Mathf.Min(s.jointBarkBand, MaxBarkBand) : BarkBand };
        var list = new List<Joint>();
        for (int c = 0; c < segs.Length; c++)
        {
            if (eligible == null || !eligible[c]) continue;
            int p = segs[c].parent;
            if (p < 0) continue;
            ShrubSegment ps = segs[p], cs = segs[c];
            float at = Mathf.Clamp01(cs.wind.w);
            float rp = Mathf.Lerp(ps.axisRadius0.w, ps.sideRadius1.w, at);
            float rc = cs.axisRadius0.w;
            if (rp <= 1e-5f || rc <= 1e-5f) continue;
            Vector3 axP = ps.Axis;
            if (at >= 0.999f && cont[p] >= 0) { Vector3 m = axP + segs[cont[p]].Axis; if (m.sqrMagnitude > 1e-8f) axP = m.normalized; }
            float cos = Mathf.Clamp(Vector3.Dot(cs.Axis, axP), -1f, 1f), sin = Mathf.Sqrt(Mathf.Max(0f, 1f - cos * cos));
            float k = plan.blend * Mathf.Min(rc, rp);
            float rcMax = Mathf.Max(rc, Mathf.Min(rc * (1f + Mathf.Max(0f, s.collar)), 0.75f * rp));
            var j = new Joint
            {
                child = c, parentSeg = p, parentAxis = ps.axisStart, along = cs.wind.y, rc = rc, rp = rp, k = k,
                sin = sin, cos = cos,
                hwParent = Mathf.Min(rcMax / Mathf.Max(sin, 0.4f) + k, 6f * rp),   // the child's footprint half-length + the band
                childReach = Mathf.Min((rp + rcMax * Mathf.Abs(cos)) / Mathf.Max(sin, 0.3f) + k, 6f * rp + 2f * rc),
            };
            list.Add(j);
            float step = RingStepRadii * Mathf.Min(rc, rp);
            AddWindow(plan, j.parentAxis, new Vector3(j.along - j.hwParent, j.along + j.hwParent, ParentStepRadii * Mathf.Min(rc, rp)));
            AddWindow(plan, c, new Vector3(j.along, j.along + j.childReach, step));
        }
        plan.joints = list.ToArray();
        plan.emerge = new float[plan.joints.Length];
        for (int i = 0; i < plan.emerge.Length; i++) plan.emerge[i] = float.NaN;
        return plan;
    }

    static void AddWindow(Plan plan, int axis, Vector3 w)
    {
        if (!plan.windows.TryGetValue(axis, out var l)) plan.windows[axis] = l = new List<Vector3>();
        l.Add(w);
    }

    // SweepAxis: extra ring t's on one segment (along0 = its along at t 0, len its length) inside the axis' windows, so no
    // gap there is longer than the window's step x ringScale. ts sorted, in (0, 1]; the result sorted again.
    internal static void Densify(List<float> ts, List<Vector3> wins, float along0, float len, float ringScale, List<float> added)
    {
        if (wins == null || len <= 1e-6f) return;
        // one window after the other on the growing list, so overlapping windows (a whorl) fill each gap once
        foreach (Vector3 w in wins)
        {
            float lo = Mathf.Max(0f, (w.x - along0) / len), hi = Mathf.Min(1f, (w.y - along0) / len);
            if (hi <= lo) continue;
            float step = Mathf.Max(1e-4f, w.z * Mathf.Max(1f, ringScale)) / len;
            var add = new List<float>();
            float prev = 0f;
            for (int q = 0; q <= ts.Count; q++)
            {
                float next = q < ts.Count ? ts[q] : 1f;
                if (next <= prev) continue;
                if (Mathf.Min(next, hi) > Mathf.Max(prev, lo) && next - prev > step * 1.05f)
                {
                    int nIns = Mathf.CeilToInt((next - prev) / step) - 1;
                    for (int e = 1; e <= nIns; e++)
                    {
                        float tt = prev + (next - prev) * e / (nIns + 1);
                        if (tt >= lo - 0.5f * step && tt <= hi + 0.5f * step && tt > 1e-3f && tt < 1f - 1e-3f) add.Add(tt);
                    }
                }
                prev = next;
            }
            if (add.Count == 0) continue;
            ts.AddRange(add);
            ts.Sort();
            added?.AddRange(add);
        }
    }

    // ---- ring tables -------------------------------------------------------------------------------------------------
    internal sealed class RingGeo
    {
        public int start, sides, seg, axis;
        public float t, along, girth, spacing = float.MaxValue, side;
        public bool sunk, mirrored;
        public Vector3 c, T, e1, e2;
        public float[] x, y;      // slot points in the ring plane (e1, e2), sides + 1 (the last = slot 0)
    }

    // The ring runs of a bark mesh (as the harness finds them: IsRingVertex runs with one UV1 segment / t / level and one
    // UV0.y), grouped per axis in emission order (sunk start ring first).
    // LAYOUT DEPENDENCY: this reads the layout ShrubBuild.EmitRing / EmitSectionRing write and ShrubGnarl.Deform keeps (a
    // ring = sides + 1 consecutive vertices, the last repeating slot 0 as the U seam; every vertex of a ring shares UV1.xyz
    // and UV0.y; rings of an axis in sweep order). A change there (rings split, reordered, merged or sharing vertices)
    // must change this too: the fillet would then silently find no rings (Fillet_* tests: no joints / no streams).
    internal static Dictionary<int, List<RingGeo>> Rings(ShrubBarkGeometry g, ShrubSegment[] segs)
    {
        var byAxis = new Dictionary<int, List<RingGeo>>();
        int n = g.Positions.Length;
        for (int i = 0; i < n;)
        {
            if (!ShrubBarkGeometry.IsRingVertex(g.Uv0[i])) { i++; continue; }
            int j = i + 1;
            while (j < n && g.Uv1[j].x == g.Uv1[i].x && g.Uv1[j].y == g.Uv1[i].y && g.Uv1[j].z == g.Uv1[i].z
                   && g.Uv0[j].y == g.Uv0[i].y && ShrubBarkGeometry.IsRingVertex(g.Uv0[j])) j++;
            int sides = j - i - 1, seg = (int)(g.Uv1[i].x + 0.5f);
            if (sides >= 3 && seg >= 0 && seg < segs.Length)
            {
                ShrubSegment sg = segs[seg];
                var r = new RingGeo { start = i, sides = sides, seg = seg, axis = sg.axisStart, t = g.Uv1[i].y, along = g.Uv0[i].y, girth = g.Uv0[i].z };
                r.sunk = g.Uv0[i].y < sg.wind.y + r.t * sg.pivotLength.w - 1e-5f;
                Vector3 c = Vector3.zero;
                for (int k = 0; k < sides; k++) c += g.Positions[i + k];
                c /= sides;
                // Newell normal of the ring polygon, along the segment's direction
                Vector3 nw = Vector3.zero;
                for (int k = 0; k < sides; k++)
                {
                    Vector3 a = g.Positions[i + k] - c, b = g.Positions[i + (k + 1) % sides] - c;
                    nw += Vector3.Cross(a, b);
                }
                Vector3 T = nw.sqrMagnitude > 1e-20f ? nw.normalized : sg.Axis;
                if (Vector3.Dot(T, sg.Axis) < 0f) T = -T;
                Vector3 e1 = g.Positions[i] - c; e1 -= T * Vector3.Dot(e1, T);
                if (e1.sqrMagnitude < 1e-20f) e1 = Vector3.Cross(T, Mathf.Abs(T.x) < 0.9f ? Vector3.right : Vector3.up);
                e1.Normalize();
                Vector3 e2 = Vector3.Cross(T, e1);
                r.c = c; r.T = T; r.e1 = e1; r.e2 = e2;
                r.x = new float[sides + 1]; r.y = new float[sides + 1];
                float side = float.MaxValue;
                for (int k = 0; k <= sides; k++)
                {
                    Vector3 d = g.Positions[i + (k % sides)] - c;
                    r.x[k] = Vector3.Dot(d, e1); r.y[k] = Vector3.Dot(d, e2);
                    if (k > 0) side = Mathf.Min(side, (g.Positions[i + (k % sides)] - g.Positions[i + k - 1]).magnitude);
                }
                r.side = side;
                // the axis' U runs mirrored (Deform's counter-twist flips the tangents): tangent . (T x n) < 0
                Vector3 tg = g.Tangents[i], nn = g.Normals[i];
                r.mirrored = Vector3.Dot(tg, Vector3.Cross(T, nn)) < 0f;
                if (!byAxis.TryGetValue(r.axis, out var l)) byAxis[r.axis] = l = new List<RingGeo>();
                l.Add(r);
            }
            i = j;
        }
        foreach (var l in byAxis.Values)
            for (int q = 0; q < l.Count; q++)
            {
                float sp = float.MaxValue;
                if (q > 0) sp = Mathf.Min(sp, (l[q].c - l[q - 1].c).magnitude);
                if (q + 1 < l.Count) sp = Mathf.Min(sp, (l[q + 1].c - l[q].c).magnitude);
                l[q].spacing = sp;
            }
        return byAxis;
    }

    // A point's distance to the tube a run of rings sweeps (between ring planes, the polygon radius in the point's
    // direction interpolated between the two rings), its gradient and what the tube carries there.
    internal struct Hit
    {
        public float d;
        public Vector3 grad;
        public int seg;
        public float t, u, v, girth;
        public bool mirrored;
    }

    internal static bool Query(List<RingGeo> L, int i0, int i1, Vector3 p, ShrubBarkGeometry g, out Hit hit)
    {
        hit = default;
        hit.d = float.MaxValue;
        bool any = false;
        i0 = Mathf.Max(0, i0); i1 = Mathf.Min(L.Count - 1, i1);
        if (i0 >= i1) return false;
        // the side of each ring's plane the point is on is worked out once: this loop is most of a tree's building time
        float sa = Vector3.Dot(p - L[i0].c, L[i0].T), sb;
        for (int i = i0; i < i1; i++, sa = sb)
        {
            RingGeo B = L[i + 1];
            Vector3 bc = B.c, bT = B.T;
            sb = (p.x - bc.x) * bT.x + (p.y - bc.y) * bT.y + (p.z - bc.z) * bT.z;
            if (!(sa >= 0f && sb <= 0f) || sa - sb < 1e-9f) continue;
            RingGeo A = L[i];
            float f = sa / (sa - sb);
            Vector3 c = Vector3.LerpUnclamped(A.c, B.c, f);
            Vector3 T = Vector3.LerpUnclamped(A.T, B.T, f);
            if (T.sqrMagnitude < 1e-12f) continue;
            T.Normalize();
            Vector3 rel = p - c; rel -= T * Vector3.Dot(rel, T);
            float rho = rel.magnitude;
            if (rho < 1e-9f) continue;
            Vector3 dir = rel / rho;
            float ra = PolyRadius(A, dir, out int ka, out float fa), rb = PolyRadius(B, dir, out int kb, out float fb);
            float R = Mathf.LerpUnclamped(ra, rb, f);
            float ds = Mathf.Max(1e-6f, (B.c - A.c).magnitude);
            float slope = (rb - ra) / ds;
            float d = (rho - R) / Mathf.Sqrt(1f + slope * slope);
            if (d >= hit.d) continue;
            any = true;
            hit.d = d;
            Vector3 gr = dir - T * slope;
            hit.grad = gr.sqrMagnitude > 1e-12f ? gr.normalized : dir;
            RingGeo N = f < 0.5f ? A : B;
            if (A.seg == B.seg) { hit.seg = A.seg; hit.t = Mathf.LerpUnclamped(A.t, B.t, f); }
            else { hit.seg = N.seg; hit.t = N.t; }
            float uA = Mathf.LerpUnclamped(g.Uv0[A.start + ka].x, g.Uv0[A.start + ka + 1].x, fa);
            float uB = Mathf.LerpUnclamped(g.Uv0[B.start + kb].x, g.Uv0[B.start + kb + 1].x, fb);
            if (uB - uA > 0.5f * B.girth) uB -= B.girth; else if (uA - uB > 0.5f * B.girth) uB += B.girth;
            hit.u = Mathf.LerpUnclamped(uA, uB, f);
            hit.v = Mathf.LerpUnclamped(A.along, B.along, f);
            hit.girth = Mathf.LerpUnclamped(A.girth, B.girth, f);
            hit.mirrored = N.mirrored;
        }
        return any;
    }

    // The ring polygon's radius along an in-plane direction (the chord it crosses), the chord and the fraction along it.
    static float PolyRadius(RingGeo r, Vector3 dir, out int k, out float fr)
    {
        float dx = Vector3.Dot(dir, r.e1), dy = Vector3.Dot(dir, r.e2);
        float best = -1f; k = 0; fr = 0f;
        for (int q = 0; q < r.sides; q++)
        {
            float ax = r.x[q], ay = r.y[q], bx = r.x[q + 1], by = r.y[q + 1];
            // ray s (dx, dy) = a + w (b - a), s > 0, 0 <= w <= 1
            float ex = bx - ax, ey = by - ay;
            float den = dx * ey - dy * ex;
            if (Mathf.Abs(den) < 1e-12f) continue;
            float w = (ax * dy - ay * dx) / den;
            if (w < -1e-5f || w > 1f + 1e-5f) continue;
            float s = (ax * ey - ay * ex) / den;
            if (s <= 0f) continue;
            if (best < 0f || s < best) { best = s; k = q; fr = Mathf.Clamp01(w); }
        }
        if (best < 0f)
        {
            // degenerate ring: the nearest slot's radius
            float bd = -2f;
            for (int q = 0; q < r.sides; q++)
            {
                float rr = Mathf.Sqrt(r.x[q] * r.x[q] + r.y[q] * r.y[q]);
                float cd = rr > 1e-12f ? (r.x[q] * dx + r.y[q] * dy) / rr : -1f;
                if (cd > bd) { bd = cd; best = rr; k = q; fr = 0f; }
            }
        }
        return best;
    }

    // ---- the pass ----------------------------------------------------------------------------------------------------
    // Applies 2.-4. to one bark LOD; returns old -> new vertex indices when rings were dropped (else null) so the break caps
    // recorded on this LOD can be remapped. Writes g.Uv2 / g.Uv3.
    internal static int[] Apply(ref ShrubBarkGeometry g, Plan plan, ShrubSegment[] segs)
    {
        int n = g.Positions.Length;
        var uv2 = new Vector4[n];
        var uv3 = new Vector4[n];
        if (plan == null || plan.joints.Length == 0 || n == 0) { g.Uv2 = uv2; g.Uv3 = uv3; return null; }
        var rings = Rings(g, segs);
        var pos = (Vector3[])g.Positions.Clone();
        var nrm = (Vector3[])g.Normals.Clone();
        var tan = (Vector4[])g.Tangents.Clone();
        var drop = new bool[n];
        var best = new float[n];
        var bestJ = new int[n];
        var bestChild = new bool[n];   // the vertex is on the child of its best joint (else on the parent)
        var vSpacing = new float[n];
        for (int i = 0; i < n; i++) { best[i] = float.MaxValue; bestJ[i] = -1; vSpacing[i] = float.MaxValue; }
        var rangeP = new Vector2Int[plan.joints.Length];
        var rangeC = new Vector2Int[plan.joints.Length];
        var hasJ = new bool[plan.joints.Length];
        bool anyDrop = false;
        var landed = new bool[n];      // skirt vertices: laid on the parent surface (streams and normal set by the skirt)
        var skirted = new bool[plan.joints.Length];
        var preSkirt = new Dictionary<int, (Vector3 p, Vector3 n, Vector4 t, int col, int ji)>();   // what a skirt vertex was before it landed, its column (slot) and joint
        var underSkirt = new bool[n];
        var sunk = new float[n];
        var sunkMark = new bool[n];
        // vertex -> its triangles (the skirt's triangles, for the parent sink)
        var vTris = new List<int>[n];
        for (int t = 0; t + 2 < g.Indices.Length; t += 3)
            for (int c = 0; c < 3; c++) { int v = g.Indices[t + c]; (vTris[v] ??= new List<int>(6)).Add(t); }  // parent vertices under a skirt: never pushed (by any joint), ride their own segment only

        for (int ji = 0; ji < plan.joints.Length; ji++)
        {
            Joint J = plan.joints[ji];
            if (!rings.TryGetValue(J.child, out var RC) || !rings.TryGetValue(J.parentAxis, out var RP)) continue;
            if (RC.Count < 2 || RP.Count < 2) continue;
            float kw = WindBand * J.k;
            // parent rings near the sprout (+ one ring each side for the bracket)
            int p0 = -1, p1 = -1;
            for (int q = 0; q < RP.Count; q++)
            {
                float a = RP[q].along;
                if (a < J.along - J.hwParent - kw || a > J.along + J.hwParent + kw) continue;
                if (p0 < 0) p0 = q;
                p1 = q;
            }
            if (p0 < 0) continue;
            p0 = Mathf.Max(0, p0 - 1); p1 = Mathf.Min(RP.Count - 1, p1 + 1);
            int c1 = 0;
            for (int q = 0; q < RC.Count; q++) if (RC[q].along <= J.along + J.childReach + kw) c1 = q;
            c1 = Mathf.Min(RC.Count - 1, c1 + 1);
            float margin = 0.03f * J.rp;

            // 2a. the child's rings behind its pivot: pulled inside the parent where they poke out
            for (int q = 0; q <= c1; q++)
            {
                RingGeo r = RC[q];
                if (!r.sunk) continue;
                for (int k = 0; k <= r.sides; k++)
                {
                    int vi = r.start + k;
                    if (!Query(RP, p0, p1, pos[vi], g, out Hit h) || h.d <= -margin) continue;
                    pos[vi] -= h.grad * (h.d + margin);
                }
            }
            // 2b. rings wholly inside the parent: all but the last (closing) one dropped. Scanned along the whole child: a
            // buttressed / gnarled parent can stand thicker than its radius at the sprout, the child then emerges past
            // its planned reach (the candidates below follow it out by its own width + the wind band)
            int first = -1;
            bool lod0 = float.IsNaN(plan.emerge[ji]);   // LOD0 runs first and records the emergence
            if (lod0)
            {
                for (int q = 0; q < RC.Count && first < 0; q++)
                {
                    RingGeo r = RC[q];
                    bool buried = true;
                    for (int k = 0; k < r.sides && buried; k++)
                        if (!Query(RP, 0, RP.Count - 1, pos[r.start + k], g, out Hit h) || h.d >= 0f) buried = false;
                    if (!buried) first = q;
                }
                // no ring outside the parent at all (the whole child inside it): +inf, so LOD1 clips nothing either
                plan.emerge[ji] = first >= 0 ? RC[first].along : float.PositiveInfinity;
                if (first < 0) Counts.noEmergence++;
            }
            else
                for (int q = 0; q < RC.Count && first < 0; q++) if (RC[q].along >= plan.emerge[ji] - 1e-4f) first = q;
            // up to SkirtRings buried rings kept (equal sides): the skirt's rings from its foot to the crease (more samples
            // of the fillet's profile than the one closing ring). Decided without the offset, so the no-offset build has
            // the same topology
            int keep = 1;
            while (keep < (lod0 ? SkirtRings : SkirtRings - 1) && first - keep - 1 >= 0 && RC[first - keep - 1].sides == RC[first].sides
                   && !RC[first - keep - 1].sunk) keep++;
            if (first >= keep + 1)
            {
                for (int q = 0; q < first - keep; q++)
                    for (int k = 0; k <= RC[q].sides; k++) drop[RC[q].start + k] = true;
                anyDrop = true;
            }
            if (first >= 0 && first >= c1 - 1)
            {
                float reach = RC[first].along + 2f * J.rc + kw;
                for (int q = first; q < RC.Count; q++) if (RC[q].along <= reach) c1 = Mathf.Max(c1, Mathf.Min(RC.Count - 1, q + 1));
            }
            rangeP[ji] = new Vector2Int(p0, p1); rangeC[ji] = new Vector2Int(0, c1); hasJ[ji] = true;

            // 2c. the skirt (fix round 1): the child's closing ring (the last one wholly inside) lands on the parent at the
            // fillet's foot, just under the parent surface, with the parent's normal, bark (UV3 weight 1) and motion
            // (UV2 weight 1); a slot whose vertex is still buried on the next rings has those vertices laid along the
            // parent surface from the foot to the crease. The child's surface then runs out of the parent tangent to it:
            // the two meshes share a seam instead of crossing in a crease line.
            // With a skirt the parent is not pushed at this joint: the skirt is the fillet's surface, the parent stays under it.
            // siblings on the same parent near this sprout (a whorl): a skirt's foot stops short of their tubes
            var sibs = new List<List<RingGeo>>();
            for (int jj = 0; jj < plan.joints.Length; jj++)
            {
                Joint S = plan.joints[jj];
                if (jj == ji || S.parentAxis != J.parentAxis || Mathf.Abs(S.along - J.along) > J.hwParent + S.hwParent) continue;
                if (rings.TryGetValue(S.child, out var RS) && RS.Count >= 2) sibs.Add(RS);
            }
            if (OffsetEnabled && first >= 1) skirted[ji] = Skirt(g, pos, nrm, tan, uv2, uv3, landed, preSkirt, RC, RP, first - keep, c1, ji, J, segs, sibs);
            if (OffsetEnabled) { if (skirted[ji]) Counts.skirtJoints++; else Counts.unskirted++; }

            // 3. candidates: parent vertices vs the child tube, child vertices vs the parent tube
            for (int q = p0; q <= p1; q++)
            {
                RingGeo r = RP[q];
                for (int k = 0; k <= r.sides; k++)
                {
                    int vi = r.start + k;
                    if (drop[vi] || !Query(RC, 0, c1, pos[vi], g, out Hit h)) continue;
                    if (skirted[ji] && h.d < SkirtMaxFoot * J.k + J.rc) underSkirt[vi] = true;
                    if (h.d < kw && h.d < best[vi]) { best[vi] = h.d; bestJ[vi] = ji; bestChild[vi] = false; vSpacing[vi] = Mathf.Min(r.spacing, r.side); }
                }
            }
            for (int q = 0; q <= c1; q++)
            {
                RingGeo r = RC[q];
                for (int k = 0; k <= r.sides; k++)
                {
                    int vi = r.start + k;
                    if (drop[vi] || !Query(RP, p0, p1, pos[vi], g, out Hit h)) continue;
                    if (h.d < kw && h.d < best[vi]) { best[vi] = h.d; bestJ[vi] = ji; bestChild[vi] = true; vSpacing[vi] = Mathf.Min(r.spacing, r.side); }
                }
            }
        }

        // 3. + 4. the offset and the streams, from the positions before any push (after the clip and the skirt)
        var src = (Vector3[])pos.Clone();
        var dirA = new Vector3[n];
        var push = new float[n];
        // 3a. the target push: onto smin(own, other) = 0 along a fixed direction, never into the other tube
        for (int vi = 0; vi < n; vi++)
        {
            int ji = bestJ[vi];
            if (ji < 0 || drop[vi] || landed[vi] || !OffsetEnabled || (skirted[ji] && !bestChild[vi])) continue;
            if (underSkirt[vi] && !bestChild[vi]) { Counts.siblingPushSkipped++; continue; }   // a sibling's push would lift it through the skirt
            Joint J = plan.joints[ji];
            float k = J.k;
            List<RingGeo> other = bestChild[vi] ? rings[J.parentAxis] : rings[J.child];
            Vector2Int rg = bestChild[vi] ? rangeP[ji] : rangeC[ji];
            Vector3 p = src[vi], nOwn = nrm[vi];
            if (!Query(other, rg.x, rg.y, p, g, out Hit h0) || !(h0.d >= 0f && h0.d < k)) continue;
            float m0 = Mathf.Clamp01(0.5f + 0.5f * h0.d / k);
            Vector3 dir = m0 * nOwn + (1f - m0) * h0.grad;
            dir = dir.sqrMagnitude > 0.0025f ? dir.normalized : nOwn;
            float gn = Vector3.Dot(dir, nOwn);
            if (gn <= 1e-3f) continue;
            float cap = PushCap * k, delta = 0f;
            for (int it = 0; it < 8; it++)
            {
                if (!Query(other, rg.x, rg.y, p + dir * delta, g, out Hit hi)) break;
                float a = delta * gn, b = hi.d;
                float hh = Mathf.Max(k - Mathf.Abs(a - b), 0f) / k;
                float fv = Mathf.Min(a, b) - hh * hh * k * 0.25f;
                float mm = Mathf.Clamp01(0.5f + 0.5f * (b - a) / k);
                float fp = Mathf.Max(0.05f, mm * gn + (1f - mm) * Vector3.Dot(dir, hi.grad));
                float nd = Mathf.Clamp(delta - fv / fp, 0f, cap);
                if (Mathf.Abs(nd - delta) < 1e-7f) { delta = nd; break; }
                delta = nd;
            }
            dirA[vi] = dir;
            push[vi] = OutsideOther(other, rg, p, dir, delta, g);
        }
        // 3b. no folds: the push may differ between mesh neighbours by at most GradLimit x their distance (relaxed down,
        // never up), then any triangle that still turns over has its pushes halved (twice), then removed
        int[] repV = new int[n];
        for (int i = 0; i < n; i++) repV[i] = i;
        foreach (var l in rings.Values) foreach (RingGeo r in l) repV[r.start + r.sides] = r.start;
        var edges = new List<int>();
        var tris = new List<int>();
        for (int t = 0; t + 2 < g.Indices.Length; t += 3)
        {
            int i0 = repV[g.Indices[t]], i1 = repV[g.Indices[t + 1]], i2 = repV[g.Indices[t + 2]];
            if (!(push[i0] > 0f || push[i1] > 0f || push[i2] > 0f)) continue;
            // edges to a skirt vertex do not limit the push: the skirt is lifted onto the same smin surface the push solves for
            foreach (var (x, y) in new[] { (i0, i1), (i1, i2), (i2, i0) })
                if (!landed[x] && !landed[y]) { edges.Add(x); edges.Add(y); }
            if (!(landed[i0] || landed[i1] || landed[i2])) tris.Add(t);
        }
        for (int pass = 0; pass < 64; pass++)
        {
            bool changed = false;
            for (int e = 0; e + 1 < edges.Count; e += 2)
            {
                int a = edges[e], b = edges[e + 1];
                float lim = GradLimit * (src[a] - src[b]).magnitude;
                if (push[a] > push[b] + lim + 1e-7f) { push[a] = push[b] + lim; changed = true; }
                else if (push[b] > push[a] + lim + 1e-7f) { push[b] = push[a] + lim; changed = true; }
            }
            if (!changed) break;
        }
        for (int pass = 0; pass < 6; pass++)
        {
            bool flipped = false;
            foreach (int t in tris)
            {
                int i0 = repV[g.Indices[t]], i1 = repV[g.Indices[t + 1]], i2 = repV[g.Indices[t + 2]];
                Vector3 q0 = src[i0] + dirA[i0] * push[i0], q1 = src[i1] + dirA[i1] * push[i1], q2 = src[i2] + dirA[i2] * push[i2];
                Vector3 na = Vector3.Cross(q1 - q0, q2 - q0), nb = Vector3.Cross(src[i1] - src[i0], src[i2] - src[i0]);
                if (nb.sqrMagnitude < 1e-20f || Vector3.Dot(na, nb) > 0.1f * na.magnitude * nb.magnitude) continue;
                float f = pass < 3 ? 0.5f : 0f;
                push[i0] *= f; push[i1] *= f; push[i2] *= f;
                flipped = true;
            }
            if (!flipped) break;
        }
        // 4. positions, normals (the smin gradient; a child vertex on or under the crease takes the parent's normal) and
        // the streams
        for (int vi = 0; vi < n; vi++)
        {
            int ji = bestJ[vi];
            if (ji < 0 || drop[vi] || landed[vi] || repV[vi] != vi) continue;
            Joint J = plan.joints[ji];
            float k = J.k, kw = WindBand * k;
            List<RingGeo> other = bestChild[vi] ? rings[J.parentAxis] : rings[J.child];
            Vector2Int rg = bestChild[vi] ? rangeP[ji] : rangeC[ji];
            Vector3 p = src[vi], nOwn = nrm[vi];
            float delta = push[vi];
            if (delta > 0f) delta = OutsideOther(other, rg, p, dirA[vi], delta, g);
            Vector3 pf = delta > 0f ? p + dirA[vi] * delta : p;
            if (!Query(other, rg.x, rg.y, pf, g, out Hit hf)) { if (delta <= 0f || !Query(other, rg.x, rg.y, p, g, out hf)) continue; pf = p; delta = 0f; }
            float a = delta * Vector3.Dot(dirA[vi], nOwn);
            float mF = Mathf.Clamp01(0.5f + 0.5f * (hf.d - a) / k);
            bool renormal = delta > 0f;
            if (bestChild[vi] && hf.d < 0.25f * k) { mF *= Mathf.Clamp01(hf.d / (0.25f * k)); renormal = true; }
            if (renormal)
            {
                Vector3 nf = mF * nOwn + (1f - mF) * hf.grad;
                nf = nf.sqrMagnitude > 1e-12f ? nf.normalized : nOwn;
                pos[vi] = pf;
                nrm[vi] = nf;
                Vector3 tg = tan[vi];
                tg -= nf * Vector3.Dot(tg, nf);
                if (tg.sqrMagnitude > 1e-12f) { tg.Normalize(); tan[vi] = new Vector4(tg.x, tg.y, tg.z, tan[vi].w); }
            }
            float d = hf.d;
            float lvl = bestChild[vi] ? segs[J.parentSeg].level : 0f;
            // the parent under a skirt rides its own segment only (the skirt carries the blend, from 1 at its foot)
            if (d < kw && (bestChild[vi] || !(skirted[ji] || underSkirt[vi])))
            {
                float ww = Mathf.Min(0.999f, Mathf.Clamp01(0.5f - 0.5f * d / kw));   // exactly 1: skirt vertices only
                if (ww > 0f) uv2[vi] = new Vector4(hf.seg, Mathf.Clamp01(hf.t), ww, lvl);
            }
            if (bestChild[vi])
            {
                float wb = Mathf.Clamp01(1f - (d - 0.25f * k) / Mathf.Max(1e-6f, plan.barkBand * k));
                if (wb > 0f) uv3[vi] = new Vector4(hf.u, hf.v, wb, hf.mirrored ? -hf.girth : hf.girth);
            }
        }
        // 4b. a skirt triangle wound against its vertex normals (a slot whose foot crossed its neighbour's): the whole
        // skirt column of each of its skirt vertices goes back where it was (buried in the parent, where nothing shows,
        // or the plain pushed tube). A column at a time, so no half-landed column makes a new turned triangle; at worst
        // the joint's whole skirt goes and the joint is the plain smin fillet.
        var column = new Dictionary<int, List<int>>();
        foreach (var kv in preSkirt)
        {
            if (!column.TryGetValue(kv.Value.col, out var cl)) column[kv.Value.col] = cl = new List<int>();
            cl.Add(kv.Key);
        }
        for (int pass = 0; pass < SkirtRepairPasses; pass++)
        {
            bool any = false;
            for (int t = 0; t + 2 < g.Indices.Length; t += 3)
            {
                int i0 = repV[g.Indices[t]], i1 = repV[g.Indices[t + 1]], i2 = repV[g.Indices[t + 2]];
                if (!(landed[i0] || landed[i1] || landed[i2]) || drop[i0] || drop[i1] || drop[i2]) continue;
                Vector3 na = Vector3.Cross(pos[i1] - pos[i0], pos[i2] - pos[i0]);
                if (na.sqrMagnitude < 1e-20f || Vector3.Dot(na, nrm[i0] + nrm[i1] + nrm[i2]) > 0f) continue;
                foreach (int v0 in new[] { i0, i1, i2 })
                {
                    if (!landed[v0]) continue;
                    Counts.restoredCols++;
                    foreach (int v in column[preSkirt[v0].col])
                    {
                        if (!landed[v]) continue;
                        landed[v] = false;
                        var o = preSkirt[v];
                        Joint J = plan.joints[o.ji];
                        // the C2 normal: on / under the parent its gradient (the plain tube normal there is the dark wedge)
                        Vector3 nf = o.n;
                        if (Query(rings[J.parentAxis], rangeP[o.ji].x, rangeP[o.ji].y, o.p, g, out Hit hr))
                        {
                            float mF = Mathf.Clamp01(0.5f + 0.5f * hr.d / J.k) * Mathf.Clamp01(hr.d / (0.25f * J.k));
                            nf = mF * o.n + (1f - mF) * hr.grad;
                            nf = nf.sqrMagnitude > 1e-12f ? nf.normalized : o.n;
                        }
                        pos[v] = o.p; nrm[v] = nf;
                        Vector3 tg = o.t; tg -= nf * Vector3.Dot(tg, nf);
                        tan[v] = tg.sqrMagnitude > 1e-12f ? new Vector4(tg.normalized.x, tg.normalized.y, tg.normalized.z, o.t.w) : o.t;
                        uv2[v].z = 0.999f;  // buried: rides the parent, not a skirt vertex
                        uv3[v].z = 1f;      // still the parent's bark
                    }
                    any = true;
                }
            }
            if (!any) break;
        }
        // the seam vertex repeats slot 0 exactly (positions, normals, streams)
        foreach (var l in rings.Values)
            foreach (RingGeo r in l)
            {
                int s0 = r.start, se = r.start + r.sides;
                pos[se] = pos[s0]; nrm[se] = nrm[s0];
                Vector4 t0 = tan[s0], te = tan[se];
                tan[se] = new Vector4(t0.x, t0.y, t0.z, te.w);
                uv2[se] = uv2[s0];
                Vector4 a3 = uv3[s0];
                uv3[se] = a3;
            }
        // 4c. the parent sunk under each skirt as it stands after the repair (a restored column has no skirt over it) and
        // the seam copy (a skirt ring's seam vertex is where its slot 0 landed)
        for (int ji = 0; ji < plan.joints.Length; ji++)
        {
            if (!skirted[ji] || !hasJ[ji]) continue;
            Joint J = plan.joints[ji];
            SinkUnder(g, pos, nrm, landed, drop, preSkirt, ji, rings[J.parentAxis], rangeP[ji].x, rangeP[ji].y, J, vTris, repV, sunk, sunkMark);
        }
        // 4a. the sunk parent vertices marked UV3 = (0, 0, SunkMark, 0): a bark weight <= 0 everywhere on their triangles
        // (no blend toward a stray U, V), UV2 as step 4 left it (their own segment's motion)
        for (int vi = 0; vi < n; vi++)
        {
            if (!sunkMark[vi] || drop[vi]) continue;
            src[vi] = pos[vi];
            uv3[vi] = new Vector4(0f, 0f, SunkMark, 0f);
        }

        g.Positions = pos; g.Normals = nrm; g.Tangents = tan; g.Uv2 = uv2; g.Uv3 = uv3;
        if (!anyDrop) return null;
        return Compact(ref g, drop);
    }

    // The push cut back (bisection) so the moved point is not inside the other tube.
    static float OutsideOther(List<RingGeo> other, Vector2Int rg, Vector3 p, Vector3 dir, float delta, ShrubBarkGeometry g)
    {
        if (delta <= 0f || (Query(other, rg.x, rg.y, p + dir * delta, g, out Hit hc) && hc.d >= 0f)) return Mathf.Max(0f, delta);
        float lo = 0f, hi = delta;
        for (int it = 0; it < 14; it++)
        {
            float mid = 0.5f * (lo + hi);
            if (Query(other, rg.x, rg.y, p + dir * mid, g, out Hit hm) && hm.d >= 0f) lo = mid; else hi = mid;
        }
        return lo;
    }

    // 2c. the skirt of one joint: ring L (the closing ring) to the fillet foot, slots still buried past it laid on the
    // parent from the foot to the crease. Needs equal side counts on the rings it touches (else the joint keeps its crease).
    static bool Skirt(ShrubBarkGeometry g, Vector3[] pos, Vector3[] nrm, Vector4[] tan, Vector4[] uv2, Vector4[] uv3, bool[] landed,
                      Dictionary<int, (Vector3 p, Vector3 n, Vector4 t, int col, int ji)> preSkirt,
                      List<RingGeo> RC, List<RingGeo> RP, int L, int c1, int ji, Joint J, ShrubSegment[] segs,
                      List<List<RingGeo>> sibs)
    {
        int sides = RC[L].sides;
        int qMax = RC.Count - 1;
        for (int q = L; q <= qMax; q++) if (RC[q].sides != sides) { qMax = q - 1; break; }
        if (qMax <= L) return false;
        bool any = false;
        float k = J.k, eps = SkirtDepth * J.rp;
        float lvl = segs[J.parentSeg].level;
        int rp1 = RP.Count - 1;
        var eA = new int[sides];
        var XA = new Vector3[sides];
        var oA = new Vector3[sides];
        var nA = new Vector3[sides];
        var sA = new float[sides];
        for (int k0 = 0; k0 < sides; k0++)
        {
            eA[k0] = -1;
            // the first ring past L where this slot is outside the parent
            int e = -1;
            for (int q = L + 1; q <= qMax && e < 0; q++)
                if (Query(RP, 0, rp1, pos[RC[q].start + k0], g, out Hit h) && h.d >= 0f) e = q;
            // no crease within reach: a slot buried far along the child (a shallow fork on a thin parent) keeps its rings
            // buried under the parent (a skirt column stretched along it turns over)
            if (e < 0 || RC[e].along - RC[L].along > SkirtReach * (J.rp + J.rc)) continue;
            // the crease point on the slot's line between ring e - 1 (inside) and e (outside)
            Vector3 pin = pos[RC[e - 1].start + k0], pout = pos[RC[e].start + k0];
            float lo = 0f, hi = 1f;
            for (int it = 0; it < 14; it++)
            {
                float mid = 0.5f * (lo + hi);
                if (Query(RP, 0, rp1, Vector3.Lerp(pin, pout, mid), g, out Hit hm) && hm.d >= 0f) hi = mid; else lo = mid;
            }
            Vector3 X = Vector3.Lerp(pin, pout, hi);
            if (!Query(RP, 0, rp1, X, g, out Hit hx)) continue;
            // outward along the parent surface, away from the child: the child's radial direction at the slot
            Vector3 o = pout - RC[e].c;
            o -= hx.grad * Vector3.Dot(o, hx.grad);
            if (o.sqrMagnitude < 1e-12f) continue;
            o.Normalize();
            // the foot: where the child would be k away (the smin band's edge on the parent): along o the distance to the
            // child grows with the part of o across the child's axis
            Vector3 A = RC[e].T;
            float across = Mathf.Sqrt(Mathf.Max(0f, 1f - Vector3.Dot(o, A) * Vector3.Dot(o, A)));
            eA[k0] = e; XA[k0] = X; oA[k0] = o; nA[k0] = hx.grad;
            sA[k0] = Mathf.Min(SkirtMaxFoot * k, k / Mathf.Max(0.5f, across));
        }
        // the foot directions averaged with their neighbours (in the parent's tangent plane at each crease point) before
        // stepping out: neighbouring feet cannot cross (a crossed foot turns its skirt triangles over)
        for (int pass = 0; pass < 2; pass++)
        {
            var nx = (Vector3[])oA.Clone();
            for (int k0 = 0; k0 < sides; k0++)
            {
                if (eA[k0] < 0) continue;
                int a = (k0 + sides - 1) % sides, b = (k0 + 1) % sides;
                Vector3 v = 2f * oA[k0] + (eA[a] >= 0 ? oA[a] : oA[k0]) + (eA[b] >= 0 ? oA[b] : oA[k0]);
                v -= nA[k0] * Vector3.Dot(v, nA[k0]);
                if (v.sqrMagnitude > 1e-12f) nx[k0] = v.normalized;
            }
            oA = nx;
        }
        // the foot short of a sibling's tube (k clear of it; a whorl's skirts never climb each other's limbs)
        var sCap = new float[sides];
        for (int k0 = 0; k0 < sides; k0++)
        {
            sCap[k0] = sA[k0];
            if (eA[k0] < 0) continue;
            for (int it = 0; it < 6; it++)
            {
                Vector3 Fp = XA[k0] + oA[k0] * sCap[k0];
                bool clear = true;
                foreach (var RS in sibs)
                    if (Query(RS, 0, RS.Count - 1, Fp, g, out Hit hs) && hs.d < k) { clear = false; break; }
                if (clear || sCap[k0] * 0.7f < SkirtMinFoot * k) break;   // never shorter than SkirtMinFoot: a foot inside the
                sCap[k0] *= 0.7f;                                          // lift's reach turns the skirt over
            }
            sA[k0] = sCap[k0];
        }
        // the foot distance smoothed around the ring (no star-shaped skirt edge), never past a sibling's cap
        for (int pass = 0; pass < 3; pass++)
        {
            var nx = (float[])sA.Clone();
            for (int k0 = 0; k0 < sides; k0++)
            {
                if (eA[k0] < 0) continue;
                int a = (k0 + sides - 1) % sides, b = (k0 + 1) % sides;
                float sa = eA[a] >= 0 ? sA[a] : sA[k0], sb = eA[b] >= 0 ? sA[b] : sA[k0];
                nx[k0] = Mathf.Min(sCap[k0], 0.25f * sa + 0.5f * sA[k0] + 0.25f * sb);
            }
            sA = nx;
        }
        for (int k0 = 0; k0 < sides; k0++)
        {
            int e = eA[k0];
            if (e < 0) continue;
            Vector3 X = XA[k0];
            Vector3 F = OnParent(RP, X + oA[k0] * sA[k0], eps, g, out Hit hF);
            var Ps = new Vector3[e - L]; var Hs = new Hit[e - L];
            bool hitAll = hF.grad.sqrMagnitude > 1e-12f;
            for (int q = L + 1; q < e && hitAll; q++)
            {
                Ps[q - L] = OnParent(RP, Vector3.Lerp(F, X, (q - L) / (float)(e - L)), eps, g, out Hs[q - L]);
                hitAll = Hs[q - L].grad.sqrMagnitude > 1e-12f;
            }
            if (!hitAll) { eA[k0] = -1; continue; }   // no parent under the slot (zero gradient): its column stays buried
            float prevB = float.MaxValue;   // the column's child distance so far: each ring nearer the child than the last
            Land(L, F, hF, 0f);
            for (int q = L + 1; q < e; q++)
            {
                Land(q, Ps[q - L], Hs[q - L], (q - L) / (float)(e - L));
            }

            // the landed point lifted (see the direction below) onto smin(parent, child) = -eps (the fillet's surface, a
            // hair under the pushed tube's smin = 0): tangent to the parent at the foot (the child k or more away), rising
            // concave toward the crease where it meets the child's pushed rings; normal = the smin gradient
            void Land(int q, Vector3 P, Hit hl, float f)
            {
                int vi = RC[q].start + k0;
                if (!preSkirt.ContainsKey(vi)) preSkirt[vi] = (pos[vi], nrm[vi], tan[vi], RC[L].start + k0, ji);
                // the lift direction as the child's push (3a): the parent's normal where the child is k or more away, toward
                // the bisector of the two normals at the crease (the two sides of the seam move alike, no fold between them)
                Vector3 nP = hl.grad, nS = hl.grad, Q = P;
                if (Query(RC, 0, c1, P, g, out Hit hb0))
                {
                    float m0 = Mathf.Clamp01(0.5f + 0.5f * (hb0.d - hl.d) / k);
                    Vector3 dv = m0 * hl.grad + (1f - m0) * hb0.grad;
                    if (dv.sqrMagnitude > 0.0025f && Vector3.Dot(dv.normalized, hl.grad) > 0.05f) nP = dv.normalized;
                }
                float delta = 0f;
                for (int it = 0; it < 10 && f > 0f; it++)   // the foot ring stays on the parent (no lip at the skirt's edge)
                {
                    Q = P + nP * delta;
                    if (!Query(RP, 0, rp1, Q, g, out Hit ha)) break;
                    float aD = ha.d, bD = float.MaxValue;
                    Vector3 gb = Vector3.zero;
                    if (Query(RC, 0, c1, Q, g, out Hit hb)) { bD = hb.d; gb = hb.grad; }
                    float hh = Mathf.Max(k - Mathf.Abs(aD - bD), 0f) / k;
                    float fv = Mathf.Min(aD, bD) - hh * hh * k * 0.25f + eps;
                    float mm = Mathf.Clamp01(0.5f + 0.5f * (bD - aD) / k);
                    Vector3 gs = mm * ha.grad + (1f - mm) * gb;
                    if (gs.sqrMagnitude > 1e-12f) nS = gs.normalized;
                    float fp = Mathf.Max(0.05f, Vector3.Dot(nP, gs));
                    float nd = Mathf.Clamp(delta - fv / fp, 0f, PushCap * k);
                    if (Mathf.Abs(nd - delta) < 1e-7f) { delta = nd; break; }
                    delta = nd;
                }
                Q = P + nP * delta;
                // monotone column: a lift that carries the point farther from the child than the ring before it (a short
                // foot, the lift's sideways part) is cut back until it is nearer (else the skirt turns over there)
                if (Query(RC, 0, c1, Q, g, out Hit hq) && hq.d >= prevB && delta > 0f)
                {
                    float lo = 0f, hi = delta;
                    for (int it = 0; it < 12; it++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (Query(RC, 0, c1, P + nP * mid, g, out Hit hm) && hm.d < prevB) lo = mid; else hi = mid;
                    }
                    delta = lo;
                    Q = P + nP * delta;
                }
                if (Query(RC, 0, c1, Q, g, out Hit hn)) prevB = Mathf.Min(prevB, hn.d);
                pos[vi] = Q;
                nrm[vi] = nS;
                Vector3 tg = tan[vi];
                tg -= nS * Vector3.Dot(tg, nS);
                if (tg.sqrMagnitude > 1e-12f) { tg.Normalize(); tan[vi] = new Vector4(tg.x, tg.y, tg.z, tan[vi].w); }
                // the wind: rides the parent at the foot, down to the crease's weight at the crease (no single-band bend)
                uv2[vi] = new Vector4(hl.seg, Mathf.Clamp01(hl.t), Mathf.Lerp(1f, CreaseWind, f), lvl);
                uv3[vi] = new Vector4(hl.u, hl.v, SkirtMark, hl.mirrored ? -hl.girth : hl.girth);
                landed[vi] = true;
                any = true;
            }
        }
        return any;
    }

    // The parent under a skirt: a straight foot chord between two foot points runs under the convex parent, and the
    // parent poking through between them is a star-shaped skirt edge. Every parent vertex in the joint's window that a
    // skirt triangle covers (along the parent normal, within k) sinks until it is SkirtDepth x rp under that triangle.
    // Hidden under the skirt; marked like skirt vertices in 4a.
    static void SinkUnder(ShrubBarkGeometry g, Vector3[] pos, Vector3[] nrm, bool[] landed, bool[] drop,
                          Dictionary<int, (Vector3 p, Vector3 n, Vector4 t, int col, int ji)> preSkirt, int ji,
                          List<RingGeo> RP, int p0, int p1, Joint J, List<int>[] vTris, int[] repV, float[] sunk, bool[] sunkMark)
    {
        var tris = new HashSet<int>();
        Vector3 lo = Vector3.positiveInfinity, hi = Vector3.negativeInfinity;
        foreach (var kv in preSkirt)
        {
            if (kv.Value.ji != ji || !landed[kv.Key] || vTris[kv.Key] == null) continue;
            foreach (int t in vTris[kv.Key])   // the skirt's triangles in the output: none with a dropped vertex or one of a restored column
            {
                bool keepT = true;
                for (int c = 0; c < 3; c++) { int v = repV[g.Indices[t + c]]; if (drop[v] || (!landed[v] && preSkirt.ContainsKey(v))) keepT = false; }
                if (keepT) tris.Add(t);
            }
            lo = Vector3.Min(lo, pos[kv.Key]); hi = Vector3.Max(hi, pos[kv.Key]);
        }
        if (tris.Count == 0) return;
        float eps = SkirtDepth * J.rp, reach = J.k;
        lo -= Vector3.one * reach; hi += Vector3.one * reach;
        for (int q = p0; q <= p1; q++)
        {
            RingGeo r = RP[q];
            for (int k = 0; k < r.sides; k++)
            {
                int vi = r.start + k, se = r.start + r.sides;
                if (landed[vi] || drop[vi]) continue;
                Vector3 p = pos[vi], nv = nrm[vi];
                if (p.x < lo.x || p.y < lo.y || p.z < lo.z || p.x > hi.x || p.y > hi.y || p.z > hi.z) continue;
                float need = 0f;
                foreach (int t in tris)
                {
                    Vector3 a = pos[g.Indices[t]], b = pos[g.Indices[t + 1]], c = pos[g.Indices[t + 2]];
                    // the line p + nv s through the triangle (Moller-Trumbore, both directions)
                    Vector3 e1 = b - a, e2 = c - a, pv = Vector3.Cross(nv, e2);
                    float det = Vector3.Dot(e1, pv);
                    if (Mathf.Abs(det) < 1e-12f) continue;
                    float inv = 1f / det;
                    Vector3 tv = p - a;
                    float u = Vector3.Dot(tv, pv) * inv;
                    if (u < 0f || u > 1f) continue;
                    Vector3 qv = Vector3.Cross(tv, e1);
                    float w = Vector3.Dot(nv, qv) * inv;
                    if (w < 0f || u + w > 1f) continue;
                    float sH = Vector3.Dot(e2, qv) * inv;       // the skirt's height over the vertex along its normal
                    // the total sink (sH is measured from where the vertex already is)
                    if (sH > -reach && sH < eps) need = Mathf.Max(need, Mathf.Min(sunk[vi] + eps - sH, SinkCap * J.k));
                }
                if (need > sunk[vi])
                {
                    // no deeper than its own triangles stay wound with their normals (halved, then not at all)
                    Vector3 p0v = pos[vi];
                    for (int tr = 0; tr < 5; tr++)
                    {
                        pos[vi] = p0v - nv * (need - sunk[vi]);
                        if (k == 0) pos[se] = pos[vi];   // slot 0's seam copy moves with it (its triangles checked too)
                        bool ok = true;
                        foreach (var vt in k == 0 ? new[] { vTris[vi], vTris[se] } : new[] { vTris[vi] })
                            if (vt != null) foreach (int t in vt)
                            {
                                int a0 = g.Indices[t], a1 = g.Indices[t + 1], a2 = g.Indices[t + 2];
                                Vector3 na = Vector3.Cross(pos[a1] - pos[a0], pos[a2] - pos[a0]);
                                if (Vector3.Dot(na, nrm[a0] + nrm[a1] + nrm[a2]) <= 0f) { ok = false; break; }
                            }
                        if (ok) break;
                        need = tr < 3 ? sunk[vi] + 0.5f * (need - sunk[vi]) : sunk[vi];
                    }
                    if (need > sunk[vi]) { sunk[vi] = need; sunkMark[vi] = true; if (k == 0) sunkMark[se] = true; }
                    else { pos[vi] = p0v; if (k == 0) pos[se] = p0v; }
                }
            }
        }
    }

    // a point moved onto the parent's surface, eps under it (two projections along the gradient)
    static Vector3 OnParent(List<RingGeo> RP, Vector3 p, float eps, ShrubBarkGeometry g, out Hit h)
    {
        for (int it = 0; it < 3; it++)
        {
            if (!Query(RP, 0, RP.Count - 1, p, g, out h)) return p;
            p -= h.grad * (h.d + eps);
        }
        Query(RP, 0, RP.Count - 1, p, g, out h);
        return p;
    }

    // Removes the dropped vertices and every triangle touching one; old -> new index (-1 dropped).
    static int[] Compact(ref ShrubBarkGeometry g, bool[] drop)
    {
        int n = g.Positions.Length, m = 0;
        var remap = new int[n];
        for (int i = 0; i < n; i++) remap[i] = drop[i] ? -1 : m++;
        T[] Keep<T>(T[] a)
        {
            if (a == null) return null;
            var o = new T[m];
            for (int i = 0; i < n; i++) if (remap[i] >= 0) o[remap[i]] = a[i];
            return o;
        }
        var idx = new List<int>(g.Indices.Length);
        for (int t = 0; t + 2 < g.Indices.Length; t += 3)
        {
            int a = remap[g.Indices[t]], b = remap[g.Indices[t + 1]], c = remap[g.Indices[t + 2]];
            if (a < 0 || b < 0 || c < 0) continue;
            idx.Add(a); idx.Add(b); idx.Add(c);
        }
        g.Positions = Keep(g.Positions); g.Normals = Keep(g.Normals); g.Tangents = Keep(g.Tangents);
        g.Uv0 = Keep(g.Uv0); g.Uv1 = Keep(g.Uv1); g.Uv2 = Keep(g.Uv2); g.Uv3 = Keep(g.Uv3);
        g.Indices = idx.ToArray();
        return remap;
    }

    // Zero streams for a LOD the fillet skips (the far LOD), so every mesh of a fillet species has UV2 / UV3.
    internal static void ZeroStreams(ShrubBarkGeometry g)
    {
        if (g == null || g.Positions == null) return;
        g.Uv2 = new Vector4[g.Positions.Length];
        g.Uv3 = new Vector4[g.Positions.Length];
    }

    // ---- CPU mirror of the tree bark variant's fillet wind (Shrub.shader ShrubBuildVertex, _SHRUB_DRYWOOD) -----------
    // rest vertex -> moved: lerp(own segment frame point, other segment frame point, UV2.z); state null = rest.
    internal static Vector3 MoveVertex(ShrubData d, ShrubWindModel.State state, Vector3 rest, Vector4 uv1, Vector4 uv2)
    {
        if (state == null) return rest;
        int sa = (int)(uv1.x + 0.5f);
        Vector3 pa = ShrubWindModel.MovePoint(state.frames[sa], d.Segments[sa], Mathf.Clamp01(uv1.y), rest);
        if (!(uv2.z > 0f)) return pa;
        int sb = (int)(uv2.x + 0.5f);
        Vector3 pb = ShrubWindModel.MovePoint(state.frames[sb], d.Segments[sb], Mathf.Clamp01(uv2.y), rest);
        return pa + (pb - pa) * uv2.z;
    }

    // ---- checks (Tests/EditMode/TreeTests Fillet_*, harness FILLET line) -----------------------------------------------
    // Builds with and without the offset (rings, buried clip and streams in both) and with the fillet off, then: NoFolds
    // (no triangle touching a pushed vertex turns over; the push differs between neighbours by <= GradLimit x their
    // distance, + 1e-3; skirt triangles wound with their vertex normals), OutsideBothTubes (a pushed vertex moved out of its own
    // tube and stays outside the other tube of its joint, measured on the no-offset mesh; skirt vertices excepted: they lie
    // on the parent by design), ZeroAwayFromJoints (rings present in the off build with both neighbours, vertices without
    // fillet data: position, normal, tangent, UV0, UV1 bit-equal to the off build), NoBuriedChildRings (per joint at most
    // SkirtRings child rings wholly inside the parent, LOD0 and LOD1; a sunk ring never pokes out; with the skirts the
    // child's first ring never stands out of the parent: open ends), LodsAgree (LOD1 fillet vertices
    // outside the other tube vs LOD0, against the same measure on the fillet-OFF build's LOD1 rings in the same zones,
    // + LodAgreeTol; in radii of the surface landed on). Also (reported, not failed): triangle turns at fillet vertices in a 30 m/s wind pose (CPU mirror), against
    // the same triangles' turns without the fillet blend. Returns null or the first failure; stats in `st`.
    internal struct Stats
    {
        public int moved0, moved1, folds, outside, notZero, buried, poke, joints, skirt, skirtFlips, windFlips, windFlipsRigid;
        public int skirtJoints, unskirted, restoredCols, siblingPushSkipped, noEmergence, openEnd, sunk, parentBlend, sunkUncovered;
        public float maxGrad, maxPush, maxPushR, lodOn, lodOff, lodSkirt, stretch, stretchRigid;
        public int tris0, tris1, trisOff0, trisOff1, verts0, vertsOff0;
        public override string ToString() =>
            $"joints {joints} | skirted {skirtJoints} unskirted {unskirted} (LOD0+1) | restored columns {restoredCols} | sibling pushes skipped {siblingPushSkipped} | no emergence {noEmergence} | open ends {openEnd} | sunk parent {sunk} (uncovered {sunkUncovered}) | parent bark blends {parentBlend} | moved LOD0 {moved0} LOD1 {moved1} | skirt verts {skirt} (flips {skirtFlips}) | LOD1 skirt vs LOD0 {lodSkirt:F3} r | max push {maxPush * 1000f:F1} mm = {maxPushR:F2} rc, push gradient {maxGrad:F2} | folds {folds} | inside-a-tube {outside} | changed-away {notZero} | buried rings {buried} poke {poke} | LOD1 vs LOD0 {lodOn:F3} r (fillet off {lodOff:F3} r) | 30 m/s flips {windFlips} (rigid {windFlipsRigid}), stretch {stretch:F2} (rigid {stretchRigid:F2}) | LOD0 tris {trisOff0} -> {tris0} ({100f * (tris0 - trisOff0) / Math.Max(1, trisOff0):+0.0;-0.0} %), LOD1 {trisOff1} -> {tris1} ({100f * (tris1 - trisOff1) / Math.Max(1, trisOff1):+0.0;-0.0} %)";
    }

    // The TreeTests Fillet_* conditions on one tree's Stats, here so that the tests and the harness FILLET line judge with
    // the same code. The skirt counts (skirtJoints, unskirted, restoredCols, ...) come from the build: only the
    // Check(build, out st) overload fills them, so a test must build through it.
    internal static readonly (string name, Func<Stats, bool> ok)[] Gates =
    {
        ("NoFolds", st => st.folds == 0 && st.skirtFlips == 0 && st.maxGrad <= GradLimit + 1e-3f),
        ("SkirtLands", st => st.skirt > 0 && st.skirtJoints > 0),
        ("NoBarkBlendOnParent", st => st.parentBlend == 0),
        ("SunkOnlyUnderSkirts", st => st.sunkUncovered == 0),
        ("OutsideBothTubes", st => st.outside == 0 && st.maxPush > 0f),
        ("ZeroAwayFromJoints", st => st.notZero == 0),
        ("NoBuriedChildRings", st => st.buried == 0 && st.poke == 0 && st.openEnd == 0),
        ("LodsAgree", st => st.lodOn <= st.lodOff + LodAgreeTol),
        ("CostBounded", st => st.tris0 <= 1.25f * st.trisOff0 && st.tris1 <= 1.25f * st.trisOff1),
    };

    internal static Func<Stats, bool> Gate(string name)
    {
        foreach (var g in Gates) if (g.name == name) return g.ok;
        throw new ArgumentException("no fillet gate " + name, nameof(name));
    }

    // the gates a tree fails ("" = none; joints == 0 fails them all, as TreeTests' OnEveryTree does)
    internal static string FailedGates(in Stats st)
    {
        if (st.joints == 0) return "no fillet joints";
        var bad = new List<string>();
        foreach (var g in Gates) if (!g.ok(st)) bad.Add(g.name);
        return string.Join(", ", bad);
    }

    internal static string Check(Func<ShrubData> build, out Stats st)
    {
        st = default;
        bool en = Enabled, off = OffsetEnabled, ro = ShrubBuild.RingOptEnabled;
        ShrubData on, flat, none;
        ApplyCounts st0;
        try
        {
            // Task 7i: the fillet is checked on its own rings (vertex for vertex against the no-offset build); adaptive
            // rings run after it and never touch a ring with fillet data or inside a densify window (ShrubRingOpt)
            ShrubBuild.RingOptEnabled = false;
            Enabled = true; OffsetEnabled = true; Counts = default; on = build();
            st0 = Counts;
            OffsetEnabled = false; flat = build();
            Enabled = false; OffsetEnabled = true; none = build();
        }
        finally { Enabled = en; OffsetEnabled = off; ShrubBuild.RingOptEnabled = ro; }
        string r = Check(on, flat, none, out st);
        st.skirtJoints = st0.skirtJoints; st.unskirted = st0.unskirted; st.restoredCols = st0.restoredCols;
        st.siblingPushSkipped = st0.siblingPushSkipped; st.noEmergence = st0.noEmergence;
        return r;
    }

    static bool IsRestored(ShrubBarkGeometry a, int i) => a.Uv2[i].z == 0.999f && a.Uv3[i].z == 1f;
    // a parent vertex sunk under a skirt: UV3 = (0, 0, SunkMark, 0)
    internal static bool IsSunk(ShrubBarkGeometry a, int i) => a.Uv3 != null && a.Uv3[i].z == SunkMark;
    internal static bool IsSkirt(ShrubBarkGeometry a, int i) => a.Uv3 != null && a.Uv3[i].z > 1.25f;

    internal static string Check(ShrubData on, ShrubData flat, ShrubData none, out Stats st)
    {
        st = default;
        string fail = null;
        ShrubSegment[] segs = on.Segments;
        st.tris0 = on.BarkGeometry.Indices.Length / 3; st.tris1 = on.BarkLodGeometry[0].Indices.Length / 3;
        st.trisOff0 = none.BarkGeometry.Indices.Length / 3; st.trisOff1 = none.BarkLodGeometry[0].Indices.Length / 3;
        st.verts0 = on.BarkGeometry.Positions.Length; st.vertsOff0 = none.BarkGeometry.Positions.Length;
        var geosOn = new[] { on.BarkGeometry, on.BarkLodGeometry[0] };
        var geosFlat = new[] { flat.BarkGeometry, flat.BarkLodGeometry[0] };
        for (int l = 0; l < 2; l++)
        {
            ShrubBarkGeometry a = geosOn[l], b = geosFlat[l];
            if (a.Positions.Length != b.Positions.Length || a.Indices.Length != b.Indices.Length) return fail ?? $"LOD{l}: offset and no-offset builds differ in topology";
            if (a.Uv2 == null || a.Uv3 == null) return $"LOD{l}: no fillet streams";
            var ringsFlat = Rings(b, segs);
            var moved = new bool[a.Positions.Length];
            var skirt = new bool[a.Positions.Length];
            var pushOf = new float[a.Positions.Length];
            int cnt = 0;
            for (int i = 0; i < a.Positions.Length; i++)
            {
                Vector3 pa = a.Positions[i], pb = b.Positions[i];
                if (IsSunk(a, i)) { skirt[i] = true; continue; }   // sunk under a skirt: inward by design; its triangles' winding checked
                if (IsSkirt(a, i)) { skirt[i] = true; if (l == 0) st.skirt++; continue; }
                if (pa.x == pb.x && pa.y == pb.y && pa.z == pb.z) continue;
                moved[i] = true; cnt++;
                float push = (pa - pb).magnitude;
                pushOf[i] = push;
                st.maxPush = Mathf.Max(st.maxPush, push);
                int os = (int)(a.Uv2[i].x + 0.5f), own = (int)(a.Uv1[i].x + 0.5f);
                float rc = Mathf.Min(segs[own].axisRadius0.w, os >= 0 && os < segs.Length ? segs[os].axisRadius0.w : float.MaxValue);
                st.maxPushR = Mathf.Max(st.maxPushR, push / Mathf.Max(1e-6f, rc));
                // own side: along the no-offset normal (outward)
                if (Vector3.Dot(pa - pb, b.Normals[i]) < -1e-6f) { st.outside++; fail ??= $"LOD{l} vertex {i} pushed inside its own tube"; }
            }
            if (l == 0) st.moved0 = cnt; else st.moved1 = cnt;
            for (int t = 0; t + 2 < a.Indices.Length; t += 3)
            {
                int i0 = a.Indices[t], i1 = a.Indices[t + 1], i2 = a.Indices[t + 2];
                bool sk = skirt[i0] || skirt[i1] || skirt[i2];
                if (!(moved[i0] || moved[i1] || moved[i2] || sk)) continue;
                Vector3 na = Vector3.Cross(a.Positions[i1] - a.Positions[i0], a.Positions[i2] - a.Positions[i0]);
                if (sk)
                {
                    // a skirt triangle's winding agrees with its vertex normals (it is not seen from behind; its rest
                    // triangle was buried in the parent, so the rest facing is no reference)
                    Vector3 nv = a.Normals[i0] + a.Normals[i1] + a.Normals[i2];
                    if (na.sqrMagnitude > 1e-20f && Vector3.Dot(na, nv) <= 0f) { st.skirtFlips++; fail ??= $"LOD{l} skirt triangle {t / 3} turned against its normals"; }
                    continue;
                }
                // push gradient along the triangle's edges
                foreach (var (x, y) in new[] { (i0, i1), (i1, i2), (i2, i0) })
                {
                    float len = (b.Positions[x] - b.Positions[y]).magnitude;
                    // a restored skirt column (buried, under the parent: UV2.z 0.999, UV3.z 1) was outside the limit's
                    // edges when the push ran; the fold check below still covers its triangles
                    if (IsRestored(a, x) || IsRestored(a, y)) continue;
                    if (len > 1e-6f) st.maxGrad = Mathf.Max(st.maxGrad, Mathf.Abs(pushOf[x] - pushOf[y]) / len);
                }
                Vector3 nb = Vector3.Cross(b.Positions[i1] - b.Positions[i0], b.Positions[i2] - b.Positions[i0]);
                if (nb.sqrMagnitude < 1e-20f) continue;
                if (Vector3.Dot(na, nb) <= 0f) { st.folds++; fail ??= $"LOD{l} triangle {t / 3} folds over"; }
            }
            // the other tube: every pushed vertex outside it (its UV2 names the other segment's axis)
            for (int i = 0; i < a.Positions.Length; i++)
            {
                if (!moved[i] || !(a.Uv2[i].z > 0f)) continue;
                int os = (int)(a.Uv2[i].x + 0.5f);
                if (os < 0 || os >= segs.Length || !ringsFlat.TryGetValue(segs[os].axisStart, out var L)) continue;
                if (Query(L, 0, L.Count - 1, a.Positions[i], b, out Hit h) && h.d < -1e-4f * Mathf.Max(1e-3f, segs[os].axisRadius0.w))
                { st.outside++; fail ??= $"LOD{l} vertex {i} inside the other tube by {-h.d * 1000f:F2} mm"; }
            }
        }
        if (st.maxGrad > GradLimit + 1e-3f && st.folds == 0) fail ??= $"push gradient {st.maxGrad:F3} > {GradLimit}";
        // zero away from joints: the off build's rings with both neighbours present here
        {
            ShrubBarkGeometry a = on.BarkGeometry, z = none.BarkGeometry;
            var key = new Dictionary<(int, float, float), int>();
            var rz = Rings(z, segs);
            foreach (var l in rz.Values) foreach (RingGeo r in l) key[(r.seg, r.t, r.along)] = r.start;
            var ra = Rings(a, segs);
            foreach (var l in ra.Values)
                for (int q = 1; q + 1 < l.Count; q++)
                {
                    RingGeo r = l[q], rp = l[q - 1], rn = l[q + 1];
                    // the ring and both neighbours are in the off build, consecutive there too (no ring inserted beside)
                    if (!key.TryGetValue((r.seg, r.t, r.along), out int zs) || !key.TryGetValue((rp.seg, rp.t, rp.along), out int zp)
                        || !key.TryGetValue((rn.seg, rn.t, rn.along), out int zn)) continue;
                    if (zp + rp.sides + 1 != zs || zs + r.sides + 1 != zn) continue;
                    for (int k = 0; k <= r.sides; k++)
                    {
                        int vi = r.start + k, zi = zs + k;
                        if (a.Uv2[vi].z > 0f || a.Uv3[vi].z > 0f || IsSunk(a, vi)) continue;
                        if (!(a.Positions[vi].Equals(z.Positions[zi]) && a.Normals[vi].Equals(z.Normals[zi]) && a.Tangents[vi].Equals(z.Tangents[zi])
                              && a.Uv0[vi].Equals(z.Uv0[zi]) && a.Uv1[vi].Equals(z.Uv1[zi])))
                        { st.notZero++; fail ??= $"vertex {vi} (seg {r.seg} t {r.t:F3}) changed away from every joint"; }
                    }
                }
        }
        // buried child rings, per lateral axis with a joint (LOD0 and LOD1; the no-offset mesh: the clip decides before any push)
        for (int l = 0; l < 2; l++)
        {
            ShrubBarkGeometry a = l == 0 ? flat.BarkGeometry : flat.BarkLodGeometry[0];
            var ra = Rings(a, segs);
            foreach (var kv in ra)
            {
                int ax = kv.Key; ShrubSegment cs = segs[ax];
                if (cs.parent < 0 || !ra.TryGetValue(segs[cs.parent].axisStart, out var RP)) continue;
                bool joint = false;
                foreach (RingGeo r in kv.Value) for (int k = 0; k < r.sides && !joint; k++) if (a.Uv2[r.start + k].z > 0f) joint = true;
                if (!joint) continue;
                if (l == 0) st.joints++;
                int buriedRings = 0;
                foreach (RingGeo r in kv.Value)
                {
                    int inside = 0, outs = 0;
                    for (int k = 0; k < r.sides; k++)
                    {
                        if (!Query(RP, 0, RP.Count - 1, a.Positions[r.start + k], a, out Hit h)) { outs++; continue; }
                        if (h.d < 0f) inside++; else outs++;
                    }
                    if (outs == 0) buriedRings++;
                    else if (r.sunk && inside > 0) { st.poke++; fail ??= $"LOD{l} axis {ax}: its sunk ring pokes out of the parent ({outs} of {r.sides})"; }
                    if (outs > 0) break;
                }
                // LOD1 clips at LOD0's emergence along: its coarser ring there may still lie inside (+1)
                int lim = l == 0 ? SkirtRings : SkirtRings - 1 + 1;
                if (buriedRings > lim) { st.buried += buriedRings - lim; fail ??= $"LOD{l} axis {ax}: {buriedRings} child rings wholly inside the parent"; }
            }
        }
        // open ends (the fillet-on build, with the skirts, LOD0 and LOD1): a jointed child's first ring lies inside or on its
        // parent (a skirt foot, a restored buried column or the closing ring), never standing out of it
        for (int l = 0; l < 2; l++)
        {
            ShrubBarkGeometry a = l == 0 ? on.BarkGeometry : on.BarkLodGeometry[0];
            ShrubBarkGeometry af = l == 0 ? flat.BarkGeometry : flat.BarkLodGeometry[0];
            var ra = Rings(a, segs);
            var rf = Rings(af, segs);   // the parent as built (not sunk under the skirts)
            foreach (var kv in ra)
            {
                ShrubSegment cs = segs[kv.Key];
                if (cs.parent < 0 || !rf.TryGetValue(segs[cs.parent].axisStart, out var RP) || kv.Value.Count == 0) continue;
                RingGeo r = kv.Value[0];
                bool joint = false;
                foreach (RingGeo rr in kv.Value) for (int k = 0; k < rr.sides && !joint; k++) if (a.Uv2[rr.start + k].z > 0f) joint = true;
                if (!joint) continue;
                float tol = 0.01f * segs[cs.parent].axisRadius0.w;
                for (int k = 0; k < r.sides; k++)
                    if (Query(RP, 0, RP.Count - 1, a.Positions[r.start + k], af, out Hit h) && h.d > tol)
                    { st.openEnd++; fail ??= $"LOD{l} axis {kv.Key}: its first ring stands {h.d * 1000f:F1} mm out of the parent"; break; }
            }
        }
        // LOD agreement: LOD1 fillet vertices outside the other tube vs LOD0 (own + other axis), against the fillet-off
        // build's LOD1 ring vertices in the same zones (axis, along range of the fillet vertices) outside the other tube
        var zones = new Dictionary<(int ax, int other), Vector2>();
        {
            ShrubBarkGeometry g1 = on.BarkLodGeometry[0];
            for (int i = 0; i < g1.Positions.Length; i++)
            {
                if (!(g1.Uv2[i].z > 0f) || g1.Uv2[i].z > 0.5f || !ShrubBarkGeometry.IsRingVertex(g1.Uv0[i])) continue;
                var key = (segs[(int)(g1.Uv1[i].x + 0.5f)].axisStart, segs[(int)(g1.Uv2[i].x + 0.5f)].axisStart);
                float y = g1.Uv0[i].y;
                zones[key] = zones.TryGetValue(key, out Vector2 z) ? new Vector2(Mathf.Min(z.x, y), Mathf.Max(z.y, y)) : new Vector2(y, y);
            }
        }
        st.lodOn = LodWorst(on, zones, true); st.lodOff = LodWorst(none, zones, false);
        st.lodSkirt = LodWorst(on, zones, true, skirtOnly: true);
        if (st.lodOn > st.lodOff + LodAgreeTol) fail ??= $"LOD1 fillet {st.lodOn:F3} r off LOD0 (fillet off {st.lodOff:F3} r)";
        SunkChecks(on, ref st, ref fail);
        WindFlips(on, out st.windFlips, out st.windFlipsRigid, out st.stretch, out st.stretchRigid);
        return fail;
    }

    // worst distance of a LOD1 ring vertex to the LOD0 triangles of its own or its other axis, in local radii (girth /
    // 2 pi). fillet: the vertices with fillet data outside the other tube (UV2 weight in (0, 0.5]); off: the vertices of
    // the zones' axes within their along ranges that are outside the zone's other axis (measured on that LOD1).
    // Parent vertices sunk under a skirt (LOD0 and LOD1): every one lies under a skirt triangle (a ray along its normal
    // meets one of the skirt's own triangles within SunkReach; no dent where a restored column left no skirt), and no vertex on the parent's
    // side of a joint (UV2 naming its own segment, or no UV2) carries a bark blend weight (UV3.z > 0: the shader would
    // sample bark at a stray U, V there)
    internal const float SunkReach = 0.1f;    // m
    static void SunkChecks(ShrubData on, ref Stats st, ref string fail)
    {
        for (int l = 0; l < 2; l++)
        {
            ShrubBarkGeometry a = l == 0 ? on.BarkGeometry : on.BarkLodGeometry[0];
            var skirtTris = new List<int>();
            for (int t = 0; t + 2 < a.Indices.Length; t += 3)
            {
                int i0 = a.Indices[t], i1 = a.Indices[t + 1], i2 = a.Indices[t + 2];
                // a skirt triangle that is still a skirt (no vertex of a restored column)
                bool sk(int v) => IsSkirt(a, v) && !IsSunk(a, v);
                if ((sk(i0) || sk(i1) || sk(i2)) && !IsRestored(a, i0) && !IsRestored(a, i1) && !IsRestored(a, i2))
                    skirtTris.Add(t);
            }
            for (int i = 0; i < a.Positions.Length; i++)
            {
                int own = (int)(a.Uv1[i].x + 0.5f);
                bool parentSide = !(a.Uv2[i].z > 0f) || (int)(a.Uv2[i].x + 0.5f) == own;
                if (parentSide && a.Uv3[i].z > 0f) { st.parentBlend++; fail ??= $"LOD{l} vertex {i}: a bark blend on the parent's side"; }
                if (!IsSunk(a, i)) continue;
                if (l == 0) st.sunk++;
                Vector3 p = a.Positions[i], nv = a.Normals[i];
                bool covered = false;
                foreach (int t in skirtTris)
                {
                    float sH = RayTri(p, nv, a.Positions[a.Indices[t]], a.Positions[a.Indices[t + 1]], a.Positions[a.Indices[t + 2]]);
                    if (sH > -SunkReach && sH < SunkReach) { covered = true; break; }
                }
                if (!covered) { st.sunkUncovered++; fail ??= $"LOD{l} sunk parent vertex {i} under no skirt"; }
            }
        }
    }

    // the line p + n s through triangle abc: s, or NaN (Moller-Trumbore, both directions)
    static float RayTri(Vector3 p, Vector3 nv, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a, pv = Vector3.Cross(nv, e2);
        float det = Vector3.Dot(e1, pv);
        if (Mathf.Abs(det) < 1e-12f) return float.NaN;
        float inv = 1f / det;
        Vector3 tv = p - a;
        float u = Vector3.Dot(tv, pv) * inv;
        if (u < 0f || u > 1f) return float.NaN;
        Vector3 qv = Vector3.Cross(tv, e1);
        float w = Vector3.Dot(nv, qv) * inv;
        if (w < 0f || u + w > 1f) return float.NaN;
        return Vector3.Dot(e2, qv) * inv;
    }

    // skirtOnly: the LOD1 skirt vertices instead (reported: where the two LODs' skirts land)
    static float LodWorst(ShrubData d, Dictionary<(int ax, int other), Vector2> zones, bool fillet, bool skirtOnly = false)
    {
        ShrubBarkGeometry g0 = d.BarkGeometry, g1 = d.BarkLodGeometry[0];
        var byAxis = new Dictionary<int, List<int>>();
        for (int t = 0; t + 2 < g0.Indices.Length; t += 3)
        {
            int ax = d.Segments[(int)(g0.Uv1[g0.Indices[t]].x + 0.5f)].axisStart;
            if (!byAxis.TryGetValue(ax, out var l)) byAxis[ax] = l = new List<int>();
            l.Add(t);
        }
        var rings1 = fillet ? null : Rings(g1, d.Segments);
        float worst = 0f;
        for (int i = 0; i < g1.Positions.Length; i++)
        {
            if (!ShrubBarkGeometry.IsRingVertex(g1.Uv0[i])) continue;
            int a0 = d.Segments[(int)(g1.Uv1[i].x + 0.5f)].axisStart, a1;
            if (fillet)
            {
                if (g1.Uv2 == null || !(g1.Uv2[i].z > 0f)) continue;
                if (IsSunk(g1, i) || (skirtOnly ? !IsSkirt(g1, i) : (g1.Uv2[i].z > 0.5f || IsSkirt(g1, i)))) continue;
                a1 = d.Segments[(int)(g1.Uv2[i].x + 0.5f)].axisStart;
            }
            else
            {
                a1 = -1;
                float y = g1.Uv0[i].y;
                foreach (var kv in zones)
                    if (kv.Key.ax == a0 && y >= kv.Value.x - 1e-4f && y <= kv.Value.y + 1e-4f
                        && rings1.TryGetValue(kv.Key.other, out var L) && !(Query(L, 0, L.Count - 1, g1.Positions[i], g1, out Hit h) && h.d < 0f))
                    { a1 = kv.Key.other; break; }
                if (a1 < 0) continue;
            }
            // in radii of the surface it lands nearest (a child vertex at the crease is measured against the trunk's own
            // LOD difference in trunk radii, not in the thin child's)
            float ownR = g1.Uv0[i].z / (2f * Mathf.PI), bestD = float.MaxValue, bestR = ownR;
            foreach (int ax in new[] { a0, a1 })
                if (byAxis.TryGetValue(ax, out var tris))
                    foreach (int t in tris)
                    {
                        float dd = PointTri(g1.Positions[i], g0.Positions[g0.Indices[t]], g0.Positions[g0.Indices[t + 1]], g0.Positions[g0.Indices[t + 2]]);
                        if (dd < bestD) { bestD = dd; bestR = Mathf.Max(ownR, Mathf.Abs(g0.Uv0[g0.Indices[t]].z) / (2f * Mathf.PI)); }
                    }
            worst = Mathf.Max(worst, bestD / Mathf.Max(1e-6f, bestR));
        }
        return worst;
    }

    // triangle turns (moved normal . rest normal <= 0) over LOD0 triangles touching a fillet vertex, after 3 s of 30 m/s
    // wind on the CPU mirror: with the fillet blend (MoveVertex) and rigid (each vertex on its own segment only)
    // stretch: the largest moved / rest edge length over those triangles (with the blend / rigid)
    static void WindFlips(ShrubData d, out int flips, out int rigid, out float stretch, out float stretchRigid)
    {
        flips = 0; rigid = 0; stretch = 0f; stretchRigid = 0f;
        ShrubBarkGeometry g = d.BarkGeometry;
        if (g.Uv2 == null) return;
        var st = ShrubWindModel.CreateState(d);
        const float dt = 1f / 60f;
        ShrubWindModel.Step(d, st, x => Vector4.zero, dt, 0f, true);
        for (int k = 0; k < 180; k++) ShrubWindModel.Step(d, st, x => new Vector4(30f, 0f, 0f, 1f), dt, k * dt, false);
        var mv = new Dictionary<int, (Vector3 f, Vector3 r)>();
        (Vector3 f, Vector3 r) M(int i)
        {
            if (mv.TryGetValue(i, out var v)) return v;
            v = (MoveVertex(d, st, g.Positions[i], g.Uv1[i], g.Uv2[i]), MoveVertex(d, st, g.Positions[i], g.Uv1[i], Vector4.zero));
            mv[i] = v;
            return v;
        }
        for (int t = 0; t + 2 < g.Indices.Length; t += 3)
        {
            int i0 = g.Indices[t], i1 = g.Indices[t + 1], i2 = g.Indices[t + 2];
            if (!(g.Uv2[i0].z > 0f || g.Uv2[i1].z > 0f || g.Uv2[i2].z > 0f)) continue;
            Vector3 n0 = Vector3.Cross(g.Positions[i1] - g.Positions[i0], g.Positions[i2] - g.Positions[i0]);
            if (n0.sqrMagnitude < 1e-20f) continue;
            var a = M(i0); var b = M(i1); var c = M(i2);
            if (Vector3.Dot(Vector3.Cross(b.f - a.f, c.f - a.f), n0) <= 0f) flips++;
            if (Vector3.Dot(Vector3.Cross(b.r - a.r, c.r - a.r), n0) <= 0f) rigid++;
            foreach (var (x, y, ix, iy) in new[] { (a, b, i0, i1), (b, c, i1, i2), (c, a, i2, i0) })
            {
                float rest = (g.Positions[ix] - g.Positions[iy]).magnitude;
                if (rest < 1e-5f) continue;
                stretch = Mathf.Max(stretch, (x.f - y.f).magnitude / rest);
                stretchRigid = Mathf.Max(stretchRigid, (x.r - y.r).magnitude / rest);
            }
        }
    }

    static float PointTri(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a; float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap); if (d1 <= 0f && d2 <= 0f) return (p - a).magnitude;
        Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp); if (d3 >= 0f && d4 <= d3) return (p - b).magnitude;
        float vc = d1 * d4 - d3 * d2; if (vc <= 0f && d1 >= 0f && d3 <= 0f) return (p - (a + ab * (d1 / (d1 - d3)))).magnitude;
        Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp); if (d6 >= 0f && d5 <= d6) return (p - c).magnitude;
        float vb = d5 * d2 - d1 * d6; if (vb <= 0f && d2 >= 0f && d6 <= 0f) return (p - (a + ac * (d2 / (d2 - d6)))).magnitude;
        float va = d3 * d6 - d5 * d4; if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return (p - (b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6))))).magnitude;
        float den = 1f / (va + vb + vc); return (p - (a + ab * (vb * den) + ac * (vc * den))).magnitude;
    }
}
