using System.Collections.Generic;
using LSystems;
using UnityEngine;

// Geometry forces and branch collision (GPU trees plan 2026-12-24, Task 7i items 3 and 6; SpeedTree Modeler "add and
// apply geometry forces" - Attract, and Geometry Force Crawling / Obstruct with its Results: prune / stop). A skeleton
// pass like ShrubSpline.Bias: after the fit, the trunk spline and the wind bias, before the build reads the nodes, so
// segments, bark, volumes, leaves, wind and every LOD follow, and lengths are kept (a cut shortens a segment only).
//
//   walk     the turtle's nodes come parents first. Every segment keeps its rest vector v0 = P0[to] - P0[from], turned by
//            the accumulated rotation Q of its start node (so a limb and everything on it turn rigidly with every bend
//            below them, as wood grows), then by its own turn; Q[to] = own turn x Q[from]; leaf markers on a node turn with
//            Q (the spline's markerRot).
//   attract  the crown shape = ShrubCrownField over one blob per main limb (level-1 axis): an ellipsoid at the mean of
//            its leaf markers (V), radii forceLobeScale x their spread (x, y, z) + the marker radius, the merged-crown noise
//            (crownNoise) multiplied in. A segment (level >= forceMinLevel) whose end lies outside the surface (f < Iso)
//            turns toward the field gradient (or, beyond its reach, its own lobe's centre) by forceAttract x
//            forceMaxTurnDeg x how far out it is (0 at the surface, full one lobe-radius share out). Inside: untouched.
//            So the crown reads as lobes (one mass per limb) with gaps between them, and no limb sticks out of its lobe.
//   cut      forceCut > 0: a segment ending farther outside than forceCut x its lobe radius is shortened (>= 0.3 x) so its
//            end lies on that margin; what grows on it moves with it.
//   external Shapes (BuildJob.shapes / the BuildFromSkeleton argument, object space): Attract pulls ends within reach
//            toward the shape, Repel and Obstruct push them away; Obstruct stops (shortens) a segment that still enters it.
//            The hook for roots around a rock, a wall, a neighbour's crown.
//   collide  collisionAvoid > 0: the segments placed so far go in a 0.5 m grid as capsules (radius from the turtle
//            width); a new segment (level >= 1) whose end comes within (r + r') x collisionAvoid + 2 cm of one that is not
//            on its own path (not its own axis, nor the ancestors or siblings within 6 nodes) turns away from the closest
//            point, up to forceMaxTurnDeg; still too close -> it stops short (>= 0.3 x). Deterministic (fixed order).
// Off (forceAttract 0, collisionAvoid 0, no shapes): never called; the build is bit for bit the one before.
public static class ShrubForces
{
    public enum Mode { Attract, Repel, Obstruct }

    // An external shape. Distance: signed distance (negative inside), outward = the unit direction away from the shape.
    public abstract class Shape
    {
        public Mode mode = Mode.Obstruct;
        public float strength = 1f;     // 0..1 of forceMaxTurnDeg per segment
        public float reach = 0.5f;      // metres outside the surface the force acts over
        public abstract float Distance(Vector3 p, out Vector3 outward);
    }

    public sealed class Sphere : Shape
    {
        public Vector3 centre; public float radius;
        public override float Distance(Vector3 p, out Vector3 outward)
        {
            Vector3 d = p - centre; float m = d.magnitude;
            outward = m > 1e-6f ? d / m : Vector3.up;
            return m - radius;
        }
    }

    public static bool Active(ShrubBuildSettings s, Shape[] shapes) =>
        s != null && (s.forceAttract > 0f || s.collisionAvoid > 0f || (shapes != null && shapes.Length > 0));

    // diagnostics of the last Apply on this thread (harness FORCES row)
    internal struct Counts { public int turned, cut, collisions, stopped, lobes; public float maxTurnDeg; }
    [System.ThreadStatic] internal static Counts Last;

    const float CollideClear = 0.02f, Cell = 0.5f, MinKeep = 0.3f;
    const int PathHops = 6;

    public static void Apply(LSkeleton skel, List<Vector3> P, ShrubBuildSettings s, float fit, ref Quaternion[] rot, uint seed, Shape[] shapes)
    {
        Last = default;
        int nn = skel.Nodes.Count, ns = skel.Segments.Count;
        if (nn == 0 || ns == 0 || !Active(s, shapes)) return;
        rot ??= Identity(nn);

        // levels and continuations by ShrubBuild's rule (as ShrubSpline.Bias)
        var endingAt = new int[nn];
        for (int i = 0; i < nn; i++) endingAt[i] = -1;
        var contChild = new int[ns];
        var level = new int[ns];
        var axisOf = new int[ns];     // the axis' first segment
        for (int i = 0; i < ns; i++)
        {
            contChild[i] = -1;
            LSkeletonSegment g = skel.Segments[i];
            int p = g.From >= 0 && g.From < nn ? endingAt[g.From] : -1;
            if (p >= 0 && skel.Segments[p].Depth == g.Depth && contChild[p] < 0) { contChild[p] = i; level[i] = level[p]; axisOf[i] = axisOf[p]; }
            else { level[i] = p >= 0 ? level[p] + 1 : 0; axisOf[i] = i; }
            if (g.To >= 0 && g.To < nn) endingAt[g.To] = i;
        }
        // the main limb (level-1 axis) each segment belongs to (-1: the trunk)
        var limb = new int[ns];
        for (int i = 0; i < ns; i++)
        {
            int a = axisOf[i];
            if (level[i] == 0) { limb[i] = -1; continue; }
            if (level[i] == 1) { limb[i] = a; continue; }
            LSkeletonSegment g = skel.Segments[a];
            int p = g.From >= 0 && g.From < nn ? endingAt[g.From] : -1;
            limb[i] = p >= 0 && p < i ? limb[p] : -1;
        }

        // the crown shape: one blob per main limb from its leaf markers
        ShrubCrownField field = null;
        var lobeCentre = new Dictionary<int, Vector3>();
        var lobeRadius = new Dictionary<int, float>();
        if (s.forceAttract > 0f)
        {
            var pts = new Dictionary<int, List<Vector4>>();
            for (int m = 0; m < skel.Markers.Count; m++)
            {
                LSkeletonMarker mk = skel.Markers[m];
                if (mk.Symbol != ShrubBuild.VolumeSymbol || mk.Node < 0 || mk.Node >= nn) continue;
                int e = endingAt[mk.Node];
                if (e < 0 || limb[e] < 0) continue;
                float grown = skel.GetMarkerParam(mk, 2, 1f);   // V(r, e, grown): r was made this much larger for looks; 0: only for looks
                if (grown <= 0f) continue;
                float r = Mathf.Max(0.02f, skel.GetMarkerParam(mk, 0, 0.15f) / grown * fit * s.volumeScale);
                if (!pts.TryGetValue(limb[e], out var l)) pts[limb[e]] = l = new List<Vector4>();
                Vector3 q = P[mk.Node];
                l.Add(new Vector4(q.x, q.y, q.z, r));
            }
            var blobs = new List<ShrubCrownField.Blob>();
            var keys = new List<int>(pts.Keys);
            keys.Sort();
            float scale = Mathf.Max(0.3f, s.forceLobeScale);
            foreach (int k in keys)
            {
                var l = pts[k];
                Vector3 c = Vector3.zero; float rm = 0f;
                foreach (Vector4 v in l) { c += (Vector3)v; rm += v.w; }
                c /= l.Count; rm /= l.Count;
                Vector3 sp = Vector3.zero;
                foreach (Vector4 v in l) { Vector3 d = (Vector3)v - c; sp += Vector3.Scale(d, d); }
                sp /= l.Count;
                var radii = new Vector3(Mathf.Sqrt(sp.x), Mathf.Sqrt(sp.y), Mathf.Sqrt(sp.z)) * (1.7f * scale) + Vector3.one * (1.5f * rm);
                blobs.Add(new ShrubCrownField.Blob { centre = c, rot = Quaternion.identity, radii = radii, weight = 1f });
                lobeCentre[k] = c;
                lobeRadius[k] = Mathf.Max(radii.x, Mathf.Max(radii.y, radii.z));
            }
            if (blobs.Count > 0) field = ShrubCrownField.Build(blobs, Mathf.Clamp01(s.crownNoise), ShrubCore.Hash(seed, 0xF0CEu));
            Last.lobes = blobs.Count;
        }

        float maxTurn = Mathf.Max(0f, s.forceMaxTurnDeg) * Mathf.Deg2Rad;
        var P0 = new Vector3[nn];
        for (int i = 0; i < nn; i++) P0[i] = P[i];
        var Q = Identity(nn);
        float rs = 0.5f * s.radiusScale * fit;
        var grid = s.collisionAvoid > 0f ? new Dictionary<long, List<int>>() : null;
        var segA = new Vector3[ns]; var segB = new Vector3[ns]; var segR = new float[ns]; var placed = new bool[ns];

        for (int b = 0; b < nn; b++)
        {
            int i = endingAt[b];
            int a = i >= 0 ? skel.Segments[i].From : -1;
            if (i < 0 || a < 0 || a >= b)
            {
                // a node no segment of the walk ends at: it follows its parent rigidly (roots stay)
                int pn = skel.Nodes[b].Parent;
                if (pn >= 0 && pn < b) { Q[b] = Q[pn]; P[b] = P[pn] + Q[pn] * (P0[b] - P0[pn]); rot[b] = Normalized(Q[pn] * rot[b]); }
                continue;
            }
            LSkeletonSegment g = skel.Segments[i];
            Vector3 v = Q[a] * (P0[b] - P0[a]);
            float len = v.magnitude;
            Quaternion own = Quaternion.identity;
            float keep = 1f;
            if (len > 1e-6f && level[i] >= s.forceMinLevel)
            {
                Vector3 pa = P[a];
                Vector3 dir = v / len;
                // attract to the crown's lobes
                if (field != null && limb[i] >= 0)
                {
                    Vector3 e = pa + v;
                    float fv = field.Sample(e);
                    if (fv < ShrubCrownField.Iso)
                    {
                        float R = lobeRadius.TryGetValue(limb[i], out float rr) ? rr : 1f;
                        Vector3 gr = field.Gradient(e);
                        Vector3 to = gr.sqrMagnitude > 1e-10f ? gr.normalized
                                   : lobeCentre.TryGetValue(limb[i], out Vector3 lc) ? (lc - e).normalized : -dir;
                        float outside = OutsideDistance(field, e, to, R);
                        float w = Mathf.Clamp01(outside / Mathf.Max(0.05f, 0.35f * R));
                        Vector3 nd = Turn(dir, to, s.forceAttract * maxTurn * w);
                        if (nd != dir) { own = FromTo(dir, nd) * own; dir = nd; Last.turned++; }
                        if (s.forceCut > 0f)
                        {
                            float over = OutsideDistance(field, pa + dir * len, to, R) - s.forceCut * R;
                            if (over > 0f) { keep = Mathf.Max(MinKeep, 1f - over / len); Last.cut++; }
                        }
                    }
                }
                // external shapes
                if (shapes != null)
                    foreach (Shape sh in shapes)
                    {
                        if (sh == null) continue;
                        Vector3 e = pa + dir * (len * keep);
                        float dist = sh.Distance(e, out Vector3 outw);
                        if (dist > sh.reach) continue;
                        float w = Mathf.Clamp01(1f - Mathf.Max(0f, dist) / Mathf.Max(1e-3f, sh.reach));
                        Vector3 to = sh.mode == Mode.Attract ? -outw : outw;
                        Vector3 nd = Turn(dir, to, Mathf.Clamp01(sh.strength) * maxTurn * w);
                        if (nd != dir) { own = FromTo(dir, nd) * own; dir = nd; Last.turned++; }
                        if (sh.mode == Mode.Obstruct)
                        {
                            float d2 = sh.Distance(pa + dir * (len * keep), out _);
                            if (d2 < 0f) { keep = Mathf.Max(MinKeep, keep + d2 / len); Last.stopped++; }
                        }
                    }
                // collision with the branches placed so far
                if (grid != null && level[i] >= 1)
                {
                    float ri = Mathf.Max(s.minRadius, g.WidthTo * rs);
                    for (int it = 0; it < 3; it++)
                    {
                        Vector3 e = pa + dir * (len * keep);
                        if (!Closest(grid, segA, segB, segR, e, i, a, skel, endingAt, axisOf, ri, s.collisionAvoid, out Vector3 away, out float lack)) break;
                        Last.collisions++;
                        Vector3 side = away - dir * Vector3.Dot(away, dir);
                        Vector3 nd = side.sqrMagnitude > 1e-8f ? Turn(dir, (dir + side.normalized).normalized, maxTurn) : dir;
                        if (it < 2 && nd != dir) { own = FromTo(dir, nd) * own; dir = nd; continue; }
                        keep = Mathf.Max(MinKeep, keep - lack / len);
                        Last.stopped++;
                        break;
                    }
                }
                Last.maxTurnDeg = Mathf.Max(Last.maxTurnDeg, Mathf.Acos(Mathf.Clamp(Vector3.Dot(dir, v / len), -1f, 1f)) * Mathf.Rad2Deg);
                v = dir * (len * keep);
            }
            Q[b] = Normalized(own * Q[a]);
            P[b] = P[a] + v;
            rot[b] = Normalized(own * Q[a] * rot[b]);
            if (grid != null)
            {
                segA[i] = P[a]; segB[i] = P[b]; segR[i] = Mathf.Max(s.minRadius, Mathf.Max(g.WidthFrom, g.WidthTo) * rs); placed[i] = true;
                Insert(grid, i, segA[i], segB[i], segR[i]);
            }
        }
    }

    // the distance outside the field's surface along the inward direction `to` (a few steps; 0 inside)
    static float OutsideDistance(ShrubCrownField f, Vector3 e, Vector3 to, float R)
    {
        if (f.Sample(e) >= ShrubCrownField.Iso) return 0f;
        float step = Mathf.Max(0.1f, 0.15f * R), d = 0f;
        for (int k = 1; k <= 12; k++)
        {
            d = k * step;
            if (f.Sample(e + to * d) >= ShrubCrownField.Iso) return d;
        }
        return d;
    }

    // dir turned toward `to` by at most `angle` radians (never past it)
    static Vector3 Turn(Vector3 dir, Vector3 to, float angle)
    {
        if (!(angle > 0f) || to.sqrMagnitude < 1e-10f) return dir;
        float c = Mathf.Clamp(Vector3.Dot(dir, to), -1f, 1f);
        float full = Mathf.Acos(c);
        if (full < 1e-5f) return dir;
        float a = Mathf.Min(full, angle);
        Vector3 ax = Vector3.Cross(dir, to);
        if (ax.sqrMagnitude < 1e-12f) ax = Vector3.Cross(dir, Mathf.Abs(dir.y) < 0.9f ? Vector3.up : Vector3.right);
        ax.Normalize();
        return (dir * Mathf.Cos(a) + Vector3.Cross(ax, dir) * Mathf.Sin(a) + ax * Vector3.Dot(ax, dir) * (1f - Mathf.Cos(a))).normalized;
    }

    static long Key(int x, int y, int z) => ((long)(x + 4096) << 26) | ((long)(y + 4096) << 13) | (long)(z + 4096);

    static void Insert(Dictionary<long, List<int>> grid, int i, Vector3 a, Vector3 b, float r)
    {
        Vector3 lo = Vector3.Min(a, b) - Vector3.one * r, hi = Vector3.Max(a, b) + Vector3.one * r;
        for (int z = Mathf.FloorToInt(lo.z / Cell); z <= Mathf.FloorToInt(hi.z / Cell); z++)
            for (int y = Mathf.FloorToInt(lo.y / Cell); y <= Mathf.FloorToInt(hi.y / Cell); y++)
                for (int x = Mathf.FloorToInt(lo.x / Cell); x <= Mathf.FloorToInt(hi.x / Cell); x++)
                {
                    long k = Key(x, y, z);
                    if (!grid.TryGetValue(k, out var l)) grid[k] = l = new List<int>();
                    l.Add(i);
                }
    }

    // the closest placed capsule the end point e is too near to (not on segment i's own path); away = unit direction from
    // it, lack = how far inside the clearance
    static bool Closest(Dictionary<long, List<int>> grid, Vector3[] A, Vector3[] B, float[] R, Vector3 e, int i, int from,
                        LSkeleton skel, int[] endingAt, int[] axisOf, float ri, float k, out Vector3 away, out float lack)
    {
        away = Vector3.zero; lack = 0f;
        int x0 = Mathf.FloorToInt(e.x / Cell), y0 = Mathf.FloorToInt(e.y / Cell), z0 = Mathf.FloorToInt(e.z / Cell);
        float best = 0f;
        for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!grid.TryGetValue(Key(x0 + dx, y0 + dy, z0 + dz), out var l)) continue;
                    foreach (int j in l)
                    {
                        if (axisOf[j] == axisOf[i] || OnPath(skel, endingAt, j, from)) continue;
                        Vector3 ab = B[j] - A[j];
                        float t = ab.sqrMagnitude > 1e-12f ? Mathf.Clamp01(Vector3.Dot(e - A[j], ab) / ab.sqrMagnitude) : 0f;
                        Vector3 c = A[j] + ab * t, d = e - c;
                        float dist = d.magnitude, clear = (ri + R[j]) * k + CollideClear;
                        if (dist >= clear || clear - dist <= best) continue;
                        best = clear - dist;
                        away = dist > 1e-6f ? d / dist : Vector3.up;
                    }
                }
        lack = best;
        return best > 0f;
    }

    // segment j touches the path from node `from` back PathHops nodes (an ancestor, or a sibling sprouting there)
    static bool OnPath(LSkeleton skel, int[] endingAt, int j, int from)
    {
        LSkeletonSegment g = skel.Segments[j];
        int n = from;
        for (int h = 0; h <= PathHops && n >= 0; h++)
        {
            if (g.From == n || g.To == n) return true;
            n = skel.Nodes[n].Parent;
        }
        return false;
    }

    static Quaternion[] Identity(int n) { var q = new Quaternion[n]; for (int i = 0; i < n; i++) q[i] = Quaternion.identity; return q; }

    static Quaternion Normalized(Quaternion q)
    {
        float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        return m > 1e-12f ? new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m) : Quaternion.identity;
    }

    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        float d = Vector3.Dot(a, b);
        if (d > 1f - 1e-7f) return Quaternion.identity;
        Vector3 c = Vector3.Cross(a, b);
        if (d < -1f + 1e-7f)
        {
            c = Vector3.Cross(a, Mathf.Abs(a.x) < 0.9f ? Vector3.right : Vector3.forward).normalized;
            return new Quaternion(c.x, c.y, c.z, 0f);
        }
        return Normalized(new Quaternion(c.x, c.y, c.z, 1f + d));
    }
}
