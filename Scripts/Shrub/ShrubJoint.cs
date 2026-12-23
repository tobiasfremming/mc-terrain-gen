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
//      mesh: ridges, split lobes, gnarl and fork swell of the other tube are measured, not estimated). The push is capped
//      below 0.45 x the vertex's local ring spacing (and side length) so the rings never fold over, and the moved vertex
//      never goes inside either tube. Its normal is the field gradient m n_own + (1 - m) grad_other (m the smin mix: 1,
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
    internal const float RingStepRadii = 0.5f; // densified ring spacing on the child at a joint, in child radii (LOD0; x ringScale)
    internal const float ParentStepRadii = 0.65f; // the same on the parent (its rings carry its many sides: the cost)
    internal const float FoldCap = 0.45f;     // the push stays below this x the local ring spacing / side length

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
        // per axis start segment: densify windows in absolute along metres (lo, hi, step at ringScale 1)
        public Dictionary<int, List<Vector3>> windows = new Dictionary<int, List<Vector3>>();
    }

    // eligible[i]: axis start i takes a fillet with its parent (ShrubBuild: a lateral grammar axis, not a volume twig, swept
    // curved at LOD0, its parent too). cont: the continuation of each segment (-1 at an axis end).
    internal static Plan Prepare(ShrubSegment[] segs, int[] cont, bool[] eligible, ShrubBuildSettings s)
    {
        var plan = new Plan { blend = Mathf.Max(0.05f, s.jointBlend) };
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
        for (int i = i0; i < i1; i++)
        {
            RingGeo A = L[i], B = L[i + 1];
            float sa = Vector3.Dot(p - A.c, A.T), sb = Vector3.Dot(p - B.c, B.T);
            if (!(sa >= 0f && sb <= 0f) || sa - sb < 1e-9f) continue;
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
            float s = (ax * ey - ay * ex) / den;
            float w = (ax * dy - ay * dx) / den;
            if (s <= 0f || w < -1e-5f || w > 1f + 1e-5f) continue;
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
            for (int q = 0; q < RC.Count && first < 0; q++)
            {
                RingGeo r = RC[q];
                bool buried = true;
                for (int k = 0; k < r.sides && buried; k++)
                    if (!Query(RP, 0, RP.Count - 1, pos[r.start + k], g, out Hit h) || h.d >= 0f) buried = false;
                if (!buried) first = q;
            }
            if (first >= 2)
            {
                for (int q = 0; q < first - 1; q++)
                    for (int k = 0; k <= RC[q].sides; k++) drop[RC[q].start + k] = true;
                anyDrop = true;
            }
            if (first >= 0 && first >= c1 - 1)
            {
                float reach = RC[first].along + 2f * J.rc + kw;
                for (int q = first; q < RC.Count; q++) if (RC[q].along <= reach) c1 = Mathf.Max(c1, Mathf.Min(RC.Count - 1, q + 1));
            }
            rangeP[ji] = new Vector2Int(p0, p1); rangeC[ji] = new Vector2Int(0, c1); hasJ[ji] = true;

            // 3. candidates: parent vertices vs the child tube, child vertices vs the parent tube
            for (int q = p0; q <= p1; q++)
            {
                RingGeo r = RP[q];
                for (int k = 0; k <= r.sides; k++)
                {
                    int vi = r.start + k;
                    if (drop[vi] || !Query(RC, 0, c1, pos[vi], g, out Hit h)) continue;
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

        // 3. + 4. the offset and the streams, from the positions before any push
        var src = (Vector3[])pos.Clone();
        for (int vi = 0; vi < n; vi++)
        {
            int ji = bestJ[vi];
            if (ji < 0 || drop[vi]) continue;
            Joint J = plan.joints[ji];
            float k = J.k, kw = WindBand * k;
            List<RingGeo> other = bestChild[vi] ? rings[J.parentAxis] : rings[J.child];
            Vector2Int rg = bestChild[vi] ? rangeP[ji] : rangeC[ji];
            Vector3 p = src[vi], nOwn = nrm[vi];
            if (!Query(other, rg.x, rg.y, p, g, out Hit h0)) continue;
            Hit hf = h0;
            Vector3 pf = p;
            if (OffsetEnabled && h0.d >= 0f && h0.d < k)
            {
                float m0 = Mathf.Clamp01(0.5f + 0.5f * h0.d / k);
                Vector3 dir = m0 * nOwn + (1f - m0) * h0.grad;
                dir = dir.sqrMagnitude > 0.0025f ? dir.normalized : nOwn;
                float gn = Vector3.Dot(dir, nOwn);
                if (gn > 1e-3f)
                {
                    float cap = Mathf.Min(FoldCap * vSpacing[vi], k);
                    float delta = 0f;
                    for (int it = 0; it < 6; it++)
                    {
                        Vector3 pt = p + dir * delta;
                        if (!Query(other, rg.x, rg.y, pt, g, out Hit hi)) break;
                        float a = delta * gn, b = hi.d;
                        float hh = Mathf.Max(k - Mathf.Abs(a - b), 0f) / k;
                        float fv = Mathf.Min(a, b) - hh * hh * k * 0.25f;
                        float mm = Mathf.Clamp01(0.5f + 0.5f * (b - a) / k);
                        float fp = Mathf.Max(0.05f, mm * gn + (1f - mm) * Vector3.Dot(dir, hi.grad));
                        float nd = Mathf.Clamp(delta - fv / fp, 0f, cap);
                        if (Mathf.Abs(nd - delta) < 1e-7f) { delta = nd; break; }
                        delta = nd;
                    }
                    // never inside the other tube
                    if (delta > 0f && (!Query(other, rg.x, rg.y, p + dir * delta, g, out Hit hc) || hc.d < 0f))
                    {
                        float lo = 0f, hi2 = delta;
                        for (int it = 0; it < 12; it++)
                        {
                            float mid = 0.5f * (lo + hi2);
                            if (Query(other, rg.x, rg.y, p + dir * mid, g, out Hit hm) && hm.d >= 0f) lo = mid; else hi2 = mid;
                        }
                        delta = lo;
                    }
                    if (delta > 0f)
                    {
                        pf = p + dir * delta;
                        if (!Query(other, rg.x, rg.y, pf, g, out hf)) { hf = h0; pf = p; }
                    }
                    if (!(pf.x == p.x && pf.y == p.y && pf.z == p.z))
                    {
                        float a = Vector3.Dot(pf - p, nOwn);
                        float mF = Mathf.Clamp01(0.5f + 0.5f * (hf.d - a) / k);
                        Vector3 nf = mF * nOwn + (1f - mF) * hf.grad;
                        nf = nf.sqrMagnitude > 1e-12f ? nf.normalized : nOwn;
                        pos[vi] = pf;
                        nrm[vi] = nf;
                        Vector3 tg = tan[vi];
                        tg -= nf * Vector3.Dot(tg, nf);
                        if (tg.sqrMagnitude > 1e-12f) { tg.Normalize(); tan[vi] = new Vector4(tg.x, tg.y, tg.z, tan[vi].w); }
                    }
                }
            }
            float d = hf.d;
            if (d < kw)
            {
                float ww = Mathf.Clamp01(0.5f - 0.5f * d / kw);
                if (ww > 0f) uv2[vi] = new Vector4(hf.seg, Mathf.Clamp01(hf.t), ww, 0f);
            }
            if (bestChild[vi])
            {
                float wb = Mathf.Clamp01(1f - (d - 0.25f * k) / Mathf.Max(1e-6f, BarkBand * k));
                if (wb > 0f) uv3[vi] = new Vector4(hf.u, hf.v, wb, hf.mirrored ? -hf.girth : hf.girth);
            }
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

        g.Positions = pos; g.Normals = nrm; g.Tangents = tan; g.Uv2 = uv2; g.Uv3 = uv3;
        if (!anyDrop) return null;
        return Compact(ref g, drop);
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
    // (every push < local ring spacing; no triangle touching a pushed vertex flips), OutsideBothTubes (a pushed vertex
    // moved along its own normal and stays outside the other tube of its joint, measured on the no-offset mesh),
    // ZeroAwayFromJoints (rings present in the off build with both neighbours, vertices without fillet data: position,
    // normal, tangent, UV0, UV1 bit-equal to the off build), NoBuriedChildRings (per joint at most one child ring wholly
    // inside the parent, none of whose vertices is outside it), LodsAgree (LOD1 pushed vertices within the no-offset
    // build's LOD1 / LOD0 worst + 0.1 r of LOD0). Returns null or the first failure; stats in `stats`.
    internal struct Stats
    {
        public int moved0, moved1, folds, outside, notZero, buried, poke, joints;
        public float maxRatio, maxPush, lodOn, lodOff;
        public int tris0, tris1, trisOff0, trisOff1, verts0, vertsOff0;
        public override string ToString() =>
            $"joints {joints} | moved LOD0 {moved0} LOD1 {moved1} | max push {maxPush * 1000f:F1} mm, push / ring spacing {maxRatio:F2} | folds {folds} | inside-a-tube {outside} | changed-away {notZero} | buried rings {buried} poke {poke} | LOD1 vs LOD0 {lodOn:F3} r (no offset {lodOff:F3} r) | LOD0 tris {trisOff0} -> {tris0} ({100f * (tris0 - trisOff0) / Math.Max(1, trisOff0):+0.0;-0.0} %), LOD1 {trisOff1} -> {tris1} ({100f * (tris1 - trisOff1) / Math.Max(1, trisOff1):+0.0;-0.0} %)";
    }

    internal static string Check(Func<ShrubData> build, out Stats st)
    {
        st = default;
        bool en = Enabled, off = OffsetEnabled;
        ShrubData on, flat, none;
        try
        {
            Enabled = true; OffsetEnabled = true; on = build();
            OffsetEnabled = false; flat = build();
            Enabled = false; OffsetEnabled = true; none = build();
        }
        finally { Enabled = en; OffsetEnabled = off; }
        return Check(on, flat, none, out st);
    }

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
            int cnt = 0;
            for (int i = 0; i < a.Positions.Length; i++)
            {
                Vector3 pa = a.Positions[i], pb = b.Positions[i];
                if (pa.x == pb.x && pa.y == pb.y && pa.z == pb.z) continue;
                moved[i] = true; cnt++;
                float push = (pa - pb).magnitude;
                st.maxPush = Mathf.Max(st.maxPush, push);
                // own side: along the no-offset normal (outward)
                if (Vector3.Dot(pa - pb, b.Normals[i]) < -1e-6f) { st.outside++; fail ??= $"LOD{l} vertex {i} pushed inside its own tube"; }
            }
            if (l == 0) st.moved0 = cnt; else st.moved1 = cnt;
            // push vs ring spacing and the other tube (on the no-offset mesh)
            foreach (var kv in ringsFlat)
                foreach (RingGeo r in kv.Value)
                    for (int k = 0; k < r.sides; k++)
                    {
                        int vi = r.start + k;
                        if (!moved[vi]) continue;
                        float ratio = (a.Positions[vi] - b.Positions[vi]).magnitude / Mathf.Max(1e-9f, r.spacing);
                        st.maxRatio = Mathf.Max(st.maxRatio, ratio);
                        if (ratio >= 1f) fail ??= $"LOD{l} vertex {vi}: push {ratio:F2} x the ring spacing";
                    }
            // folds: triangles touching a pushed vertex keep their facing
            for (int t = 0; t + 2 < a.Indices.Length; t += 3)
            {
                int i0 = a.Indices[t], i1 = a.Indices[t + 1], i2 = a.Indices[t + 2];
                if (!(moved[i0] || moved[i1] || moved[i2])) continue;
                Vector3 na = Vector3.Cross(a.Positions[i1] - a.Positions[i0], a.Positions[i2] - a.Positions[i0]);
                Vector3 nb = Vector3.Cross(b.Positions[i1] - b.Positions[i0], b.Positions[i2] - b.Positions[i0]);
                if (nb.sqrMagnitude < 1e-20f) continue;
                if (Vector3.Dot(na, nb) <= 0f) { st.folds++; fail ??= $"LOD{l} triangle {t / 3} folds over"; }
            }
            // the other tube: every pushed vertex outside it (its UV2 / UV3 name the other segment's axis)
            for (int i = 0; i < a.Positions.Length; i++)
            {
                if (!moved[i] || !(a.Uv2[i].z > 0f)) continue;
                int os = (int)(a.Uv2[i].x + 0.5f);
                if (os < 0 || os >= segs.Length || !ringsFlat.TryGetValue(segs[os].axisStart, out var L)) continue;
                if (Query(L, 0, L.Count - 1, a.Positions[i], b, out Hit h) && h.d < -1e-4f * Mathf.Max(1e-3f, segs[os].axisRadius0.w))
                { st.outside++; fail ??= $"LOD{l} vertex {i} inside the other tube by {-h.d * 1000f:F2} mm"; }
            }
        }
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
                        if (a.Uv2[vi].z > 0f || a.Uv3[vi].z > 0f) continue;
                        if (!(a.Positions[vi].Equals(z.Positions[zi]) && a.Normals[vi].Equals(z.Normals[zi]) && a.Tangents[vi].Equals(z.Tangents[zi])
                              && a.Uv0[vi].Equals(z.Uv0[zi]) && a.Uv1[vi].Equals(z.Uv1[zi])))
                        { st.notZero++; fail ??= $"vertex {vi} (seg {r.seg} t {r.t:F3}) changed away from every joint"; }
                    }
                }
        }
        // buried child rings, per lateral axis with a joint (LOD0; the no-offset mesh: the clip decides before any push)
        {
            ShrubBarkGeometry a = flat.BarkGeometry;
            var ra = Rings(a, segs);
            foreach (var kv in ra)
            {
                int ax = kv.Key; ShrubSegment cs = segs[ax];
                if (cs.parent < 0 || !ra.TryGetValue(segs[cs.parent].axisStart, out var RP)) continue;
                bool joint = false;
                foreach (RingGeo r in kv.Value) for (int k = 0; k < r.sides && !joint; k++) if (a.Uv2[r.start + k].z > 0f) joint = true;
                if (!joint) continue;
                st.joints++;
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
                    else if (r.sunk && inside > 0) { st.poke++; fail ??= $"axis {ax}: its sunk ring pokes out of the parent ({outs} of {r.sides})"; }
                    if (outs > 0) break;
                }
                if (buriedRings > 1) { st.buried += buriedRings - 1; fail ??= $"axis {ax}: {buriedRings} child rings wholly inside the parent"; }
            }
        }
        // LOD agreement: LOD1 pushed vertices vs the LOD0 surface (worst distance / local radius), against no offset
        st.lodOn = LodWorst(on); st.lodOff = LodWorst(flat);
        if (st.lodOn > st.lodOff + 0.1f) fail ??= $"LOD1 fillet {st.lodOn:F3} r off LOD0 (no offset {st.lodOff:F3} r)";
        return fail;
    }

    // worst distance of a LOD1 fillet vertex (UV2 weight > 0) to the LOD0 triangles of its own or its other segment's axis,
    // in local radii (girth / 2 pi)
    static float LodWorst(ShrubData d)
    {
        ShrubBarkGeometry g0 = d.BarkGeometry, g1 = d.BarkLodGeometry[0];
        var byAxis = new Dictionary<int, List<int>>();
        for (int t = 0; t + 2 < g0.Indices.Length; t += 3)
        {
            int ax = d.Segments[(int)(g0.Uv1[g0.Indices[t]].x + 0.5f)].axisStart;
            if (!byAxis.TryGetValue(ax, out var l)) byAxis[ax] = l = new List<int>();
            l.Add(t);
        }
        float worst = 0f;
        for (int i = 0; i < g1.Positions.Length; i++)
        {
            if (g1.Uv2 == null || !(g1.Uv2[i].z > 0f) || !ShrubBarkGeometry.IsRingVertex(g1.Uv0[i])) continue;
            float bestD = float.MaxValue;
            int a0 = d.Segments[(int)(g1.Uv1[i].x + 0.5f)].axisStart, a1 = d.Segments[(int)(g1.Uv2[i].x + 0.5f)].axisStart;
            foreach (int ax in new[] { a0, a1 })
                if (byAxis.TryGetValue(ax, out var tris))
                    foreach (int t in tris) bestD = Mathf.Min(bestD, PointTri(g1.Positions[i], g0.Positions[g0.Indices[t]], g0.Positions[g0.Indices[t + 1]], g0.Positions[g0.Indices[t + 2]]));
            if (bestD < float.MaxValue) worst = Mathf.Max(worst, bestD / Mathf.Max(1e-6f, g1.Uv0[i].z / (2f * Mathf.PI)));
        }
        return worst;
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
