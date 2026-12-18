// Creature kit (Vesper skin, task 1): SkinField - the signed-distance field of an ImplicitSkin body (pure data and maths, no
// Unity objects): primitives added in order, each smooth-unioned onto (or, kind < 0, smoothly carved out of) everything
// before it with its own blend radius, then the whole surface pushed out by Inflate.
//   RoundCone        a tapered capsule a -> b, radii ra -> rb (iq's exact round cone): the limb bones, chain segments, webs
//   EllipticSegment  a capsule a -> b with an elliptical section: half width ra -> rb along the section's x, half height
//                    ha -> hb along `up` (made square to the axis), rounded ends of the smaller half axis - the spine:
//                    the section is the body's own ellipse, so a tall thin tail ribbon stays a ribbon (never a fat tube)
//   Ellipsoid        centre a, semi-axes `radii` in `rotation`'s frame: a muscle mass (subtracted: a hollow)
//   ProfiledSegment  (opt-in, dragon legs 2026-10-26) an EllipticSegment whose half width and half height follow a smooth
//                    curve along the axis instead of a straight taper: the ends ra / ha and rb / hb plus three inner knots
//                    (midW, midH at t = 1/4, 1/2, 3/4), a Catmull-Rom spline through the five (ImplicitSkin's limb
//                    profiles: a thigh widest high, a calf bulging then thinning to a tendon)
//   PolarSegment     (opt-in, Vesper from the model 2026-10-28) a spine segment whose section is a star-shaped polar
//                    profile: the radius from the axis at polarN angles round it (0 = `up`, a quarter turn = its x) at
//                    five knots along it (t = 0, 1/4, 1/2, 3/4, 1), refined round the ring by a periodic spline (2 x the
//                    angles) and linear between the knots: the section is that polygon, its value the exact in-plane
//                    signed distance (a thin ribbon's edge included); the ends are mitred planes (capA / capB: the
//                    bisectors with the neighbouring segments), so a bent chain of them has no gaps and no overlaps.
//                    ImplicitSkin.polarRadii: sections cut from a model
//   Grid             (opt-in, the same) a sampled signed-distance grid rigid on a bone: gx x gy x gz signed bytes x a step,
//                    trilinear inside, the box's value plus the distance to it outside. ImplicitSkin.grids: a model's head
// The blend is the polynomial smooth minimum (SculptField.SMin's, inline): within `blend` of each other the two surfaces
// fillet, and beyond it the earlier field is left exactly as it was - so the mesher's per-block shape lists see the same
// field as the full sum (opt-in: a primitive's blend may fade with distance from a point, SkinPrim.fadeAt). Ellipse values are the usual bound k0 (k0 - 1) / k1 (SculptField's ellipsoid), a distance
// outside up to the shape's aspect. Eval reports the dominant primitive: the one whose surface is the nearest there (a
// union's lower value, a carve's where it carves) - the part and bones a vertex belongs to.
// Build-time only (the field is meshed once per species and input set); Eval itself does not allocate. Main thread.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace CreatureKit
{
    // One primitive of an ImplicitSkin field, at scale 1 in the bind pose. A negative kind subtracts it.
    public struct SkinPrim
    {
        public const int RoundCone = 1, EllipticSegment = 2, Ellipsoid = 3, ProfiledSegment = 4, PolarSegment = 5, Grid = 6;

        public Vector3 a, b;          // ends (Ellipsoid: a is the centre)
        public float ra, rb;          // radii at a and b (EllipticSegment: half widths)
        public int part;              // the species part it comes from (its index in the flat part list; -1 = none)
        public int boneA, boneB;      // the bones at a and at b (the same for a rigid one)
        public float blend;           // smooth-union (or carve) radius with everything before it, metres (0 = a crease)
        public int kind;              // RoundCone, EllipticSegment or Ellipsoid; negative = subtract
        public float ha, hb;          // EllipticSegment: half heights at a and b
        public Vector3 up;            // EllipticSegment: the section's up (made square to the axis)
        public Vector3 radii;         // Ellipsoid: semi-axes along rotation's x, y, z
        public Quaternion rotation;   // Ellipsoid: its frame
        // (opt-in, mesh fix 2026-10-23) the blend fades with distance from fadeAt: full there, a crease (0) at fadeReach and
        // beyond - a hind leg blends into the hip only, not along the thigh into the belly (0 = the blend everywhere)
        public Vector3 fadeAt;
        public float fadeReach;
        // ProfiledSegment: the half width / half height at t = 1/4, 1/2, 3/4 (the ends are ra / ha and rb / hb)
        public Vector3 midW, midH;
        // (opt-in, body slim 2026-10-27) a spine segment profiled by ImplicitSkin.bodySections: SkinWeights treats it like the
        // spine's EllipticSegment (its bones turn over a few cells at a joint), not like a limb bone
        public bool spine;
        // (opt-in) PolarSegment: polar[k * polarN + i] = the radius at knot k (t = k / 4) and angle i x 2 pi / polarN from up
        // toward the section's x (made square to the axis, like EllipticSegment's)
        public float[] polar;
        public int polarN;
        // (opt-in) PolarSegment: its end planes' normals at a and at b, along the chain (zero: square to its axis)
        public Vector3 capA, capB;
        // (opt-in) Grid: values (signed bytes x rb, z fastest, then y, then x) on gx x gy x gz samples ra apart; a = the first
        // sample in world space, rotation = the grid's frame (its x, y, z axes)
        public byte[] grid;
        public int gx, gy, gz;
        // (opt-in, Vesper stance: ImplicitSkin.polarSmooth) a piece of a longer segment: its weights blend boneA -> boneB over
        // tA .. tB of that segment (SkinWeights) instead of 0 .. 1 over its own length
        public bool tRange;
        public float tA, tB;
        // (opt-in, the same) a piece of one continuous sweep: at an end flagged here the piece does not cap - space past
        // that mitre plane is its neighbour's (Far here), so the chain of pieces partitions space along it and its value
        // has no seam (a max with the shared cap plane dented every seam: the bands); slopeScale > 0 is the bound factor
        // shared by every piece (the per-piece factor jumped at every seam), 0 = its own
        public bool partA, partB;
        public float slopeScale;

        public bool Subtracts => kind < 0;
        public int Shape => kind < 0 ? -kind : kind;
    }

    public sealed class SkinField : ISdfField
    {
        struct Prim
        {
            public int shape; public bool sub;
            public float k;                       // blend
            public Vector3 c, ax, ay, az;         // origin (a) and local axes (rows of the inverse rotation)
            public float len, r1, r2, h1, h2;     // axis length, half widths (cone: radii), half heights
            public Vector3 size;                  // ellipsoid semi-axes
            public bool sphere;                   // a round cone too short for its taper: a ball of the larger radius at c
            public Vector3 lo, hi;                // bounds of the shape, before the blend
            // cull: outside the shape its value is >= bA |p - bc| - bB (SculptField's rule)
            public Vector3 bc;
            public float bA, bB, over;            // over: how far a value can overstate a distance inside it
            public Vector3 fadeAt;                // the blend's fade (SkinPrim.fadeAt / fadeReach; fadeInv 0 = none)
            public float fadeInv;
            public float w1, w2, w3, g1, g2, g3;  // ProfiledSegment: the inner knots (half widths, half heights)
            public float[] pol; public int pn;    // PolarSegment: the rings (5 x pn, refined), their directions (sx, sy)
            public float[] sx, sy;
            public Vector3 na, nb;                // PolarSegment: the end planes' normals (along the chain)
            public float slopeInv;                // PolarSegment: 1 / the section's steepest change along the axis (the gradient)
            public bool partA, partB;             // PolarSegment (opt-in): a sweep's inner ends (no cap: past them, Far)
            public byte[] gv; public int nx, ny, nz; public float cell, step;   // Grid
        }

        readonly List<SkinPrim> src = new List<SkinPrim>();
        Prim[] prims = new Prim[16];
        int count;

        // The whole surface pushed out by this much (metres; the global "bulk" knob).
        public float Inflate;

        public const float Far = SculptField.Far;
        // the widest box the mesher is given (metres; a creature at scale 1 is a few metres)
        public const float MaxExtent = 50f;

        public int Count => count;
        public SkinPrim this[int i] => src[i];

        public void Add(in SkinPrim p)
        {
            if (count == prims.Length) Array.Resize(ref prims, count * 2);
            prims[count++] = Compile(p);
            src.Add(p);
        }

        static Prim Compile(in SkinPrim s)
        {
            var p = new Prim { shape = s.Shape, sub = s.Subtracts, k = Mathf.Max(0f, s.blend), c = s.a };
            if (s.fadeReach > 0f) { p.fadeAt = s.fadeAt; p.fadeInv = 1f / s.fadeReach; }
            switch (p.shape)
            {
                case SkinPrim.RoundCone:
                {
                    Vector3 d = s.b - s.a;
                    p.len = d.magnitude;
                    p.r1 = Mathf.Max(0f, s.ra); p.r2 = Mathf.Max(0f, s.rb);
                    if (!(p.len > Mathf.Abs(p.r1 - p.r2) + 1e-5f))
                    {
                        // one end's ball holds the other's: a ball of the larger radius
                        p.sphere = true;
                        if (p.r2 > p.r1) { p.c = s.b; p.r1 = p.r2; }
                        p.len = 0f;
                    }
                    else Axes(d / p.len, s.up, out p.ax, out p.ay, out p.az);
                    float r = Mathf.Max(p.r1, p.r2);
                    Vector3 rr = new Vector3(r, r, r);
                    Vector3 e = p.sphere ? p.c : s.b;
                    p.lo = Vector3.Min(p.c, e) - rr; p.hi = Vector3.Max(p.c, e) + rr;
                    p.bc = p.sphere ? p.c : 0.5f * (s.a + s.b); p.bA = 1f; p.bB = 0.5f * p.len + r; p.over = 1f;
                    break;
                }
                case SkinPrim.EllipticSegment:
                {
                    Vector3 d = s.b - s.a;
                    p.len = d.magnitude;
                    Vector3 dir = p.len > 1e-7f ? d / p.len : Vector3.forward;
                    Axes(dir, s.up, out p.ax, out p.ay, out p.az);
                    p.r1 = Mathf.Max(PartMeshEmitter.MinRadius, s.ra); p.r2 = Mathf.Max(PartMeshEmitter.MinRadius, s.rb);
                    p.h1 = Mathf.Max(PartMeshEmitter.MinRadius, s.ha); p.h2 = Mathf.Max(PartMeshEmitter.MinRadius, s.hb);
                    float m1 = Mathf.Max(p.r1, p.h1), m2 = Mathf.Max(p.r2, p.h2), n1 = Mathf.Min(p.r1, p.h1), n2 = Mathf.Min(p.r2, p.h2);
                    Vector3 r1 = new Vector3(m1, m1, m1), r2 = new Vector3(m2, m2, m2);
                    p.lo = Vector3.Min(s.a - r1, s.b - r2); p.hi = Vector3.Max(s.a + r1, s.b + r2);
                    p.bA = Mathf.Min(n1 / m1, n2 / m2);
                    p.bc = 0.5f * (s.a + s.b); p.bB = Mathf.Max(n1, n2) + p.bA * 0.5f * p.len;
                    p.over = Mathf.Max(m1 / n1, m2 / n2);
                    break;
                }
                case SkinPrim.ProfiledSegment:
                {
                    Vector3 d = s.b - s.a;
                    p.len = d.magnitude;
                    Vector3 dir = p.len > 1e-7f ? d / p.len : Vector3.forward;
                    Axes(dir, s.up, out p.ax, out p.ay, out p.az);
                    float mr = PartMeshEmitter.MinRadius;
                    p.r1 = Mathf.Max(mr, s.ra); p.r2 = Mathf.Max(mr, s.rb); p.h1 = Mathf.Max(mr, s.ha); p.h2 = Mathf.Max(mr, s.hb);
                    p.w1 = Mathf.Max(mr, s.midW.x); p.w2 = Mathf.Max(mr, s.midW.y); p.w3 = Mathf.Max(mr, s.midW.z);
                    p.g1 = Mathf.Max(mr, s.midH.x); p.g2 = Mathf.Max(mr, s.midH.y); p.g3 = Mathf.Max(mr, s.midH.z);
                    // the spline can overshoot its knots a little (Catmull-Rom): bounds and cull on the knots' extremes x 1.2
                    float mx = 1.2f * Mathf.Max(Mathf.Max(Mathf.Max(p.r1, p.r2), Mathf.Max(p.h1, p.h2)), Mathf.Max(Mathf.Max(Mathf.Max(p.w1, p.w2), p.w3), Mathf.Max(Mathf.Max(p.g1, p.g2), p.g3)));
                    float mn = Mathf.Max(mr, 0.8f * Mathf.Min(Mathf.Min(Mathf.Min(p.r1, p.r2), Mathf.Min(p.h1, p.h2)), Mathf.Min(Mathf.Min(Mathf.Min(p.w1, p.w2), p.w3), Mathf.Min(Mathf.Min(p.g1, p.g2), p.g3))));
                    Vector3 rr = new Vector3(mx, mx, mx);
                    p.lo = Vector3.Min(s.a, s.b) - rr; p.hi = Vector3.Max(s.a, s.b) + rr;
                    p.bA = mn / mx;
                    p.bc = 0.5f * (s.a + s.b); p.bB = mn + p.bA * 0.5f * p.len;
                    p.over = mx / mn;
                    break;
                }
                case SkinPrim.PolarSegment:
                {
                    Vector3 d = s.b - s.a;
                    p.len = d.magnitude;
                    Vector3 dir = p.len > 1e-7f ? d / p.len : Vector3.forward;
                    Axes(dir, s.up, out p.ax, out p.ay, out p.az);
                    p.na = s.capA.sqrMagnitude > 1e-12f ? s.capA.normalized : dir;
                    p.nb = s.capB.sqrMagnitude > 1e-12f ? s.capB.normalized : dir;
                    int n0 = Mathf.Max(3, s.polarN);
                    float mx = PartMeshEmitter.MinRadius;
                    double steep = 0.0;
                    if (s.polar != null && s.polar.Length >= 5 * n0)
                    {
                        // refined round the ring: 2 x the angles on its periodic spline
                        int n = 2 * n0;
                        p.pn = n;
                        p.pol = new float[5 * n];
                        p.sx = new float[n]; p.sy = new float[n];
                        for (int i = 0; i < n; i++) { double a = 2.0 * Math.PI * i / n; p.sx[i] = (float)Math.Sin(a); p.sy[i] = (float)Math.Cos(a); }
                        for (int k = 0; k < 5; k++)
                            for (int i = 0; i < n; i++)
                            {
                                float r = Mathf.Max(PartMeshEmitter.MinRadius, Ring(s.polar, k, n0, 0.5 * i, out _));
                                p.pol[k * n + i] = r;
                                mx = Mathf.Max(mx, r);
                            }
                        for (int k = 0; k < 4; k++)
                            for (int i = 0; i < n; i++) steep = Math.Max(steep, Math.Abs(p.pol[(k + 1) * n + i] - p.pol[k * n + i]) * 4.0 / Math.Max(1e-6, p.len));
                    }
                    p.slopeInv = s.slopeScale > 0f ? s.slopeScale : (float)(1.0 / Math.Sqrt(1.0 + steep * steep));
                    p.partA = s.partA; p.partB = s.partB;
                    // the mitred ends reach past a and b by at most the radius (a bend under 90 deg)
                    Vector3 rr = new Vector3(2f * mx, 2f * mx, 2f * mx);
                    p.lo = Vector3.Min(s.a, s.b) - rr; p.hi = Vector3.Max(s.a, s.b) + rr;
                    // outside: max(in-plane, cap) >= (|p - bc| - len / 2 - 2 mx) / 3 (the caps at most ~70 deg off the axis), x the slope
                    p.bc = 0.5f * (s.a + s.b); p.bA = 0.3f * p.slopeInv; p.bB = (0.5f * p.len + 2f * mx) * p.bA;
                    p.over = 1.5f;
                    break;
                }
                case SkinPrim.Grid:
                {
                    Quaternion q = s.rotation.x == 0f && s.rotation.y == 0f && s.rotation.z == 0f && s.rotation.w == 0f ? Quaternion.identity : s.rotation;
                    p.ax = q * Vector3.right; p.ay = q * Vector3.up; p.az = q * Vector3.forward;
                    p.nx = Mathf.Max(2, s.gx); p.ny = Mathf.Max(2, s.gy); p.nz = Mathf.Max(2, s.gz);
                    p.cell = Mathf.Max(1e-5f, s.ra); p.step = Mathf.Max(1e-7f, s.rb);
                    p.gv = s.grid != null && s.grid.Length >= p.nx * p.ny * p.nz ? s.grid : null;
                    Vector3 ex = p.ax * ((p.nx - 1) * p.cell), ey = p.ay * ((p.ny - 1) * p.cell), ez = p.az * ((p.nz - 1) * p.cell);
                    p.lo = p.c; p.hi = p.c;
                    for (int k = 1; k < 8; k++)
                    {
                        Vector3 v = p.c + ((k & 1) != 0 ? ex : Vector3.zero) + ((k & 2) != 0 ? ey : Vector3.zero) + ((k & 4) != 0 ? ez : Vector3.zero);
                        p.lo = Vector3.Min(p.lo, v); p.hi = Vector3.Max(p.hi, v);
                    }
                    p.bc = p.c + 0.5f * (ex + ey + ez); p.bA = 1f; p.bB = 0.5f * (ex + ey + ez).magnitude;
                    p.over = 1f;
                    break;
                }
                default:   // Ellipsoid
                {
                    p.shape = SkinPrim.Ellipsoid;
                    Quaternion q = s.rotation.x == 0f && s.rotation.y == 0f && s.rotation.z == 0f && s.rotation.w == 0f ? Quaternion.identity : s.rotation;
                    p.ax = q * Vector3.right; p.ay = q * Vector3.up; p.az = q * Vector3.forward;
                    p.size = new Vector3(Mathf.Max(PartMeshEmitter.MinRadius, s.radii.x), Mathf.Max(PartMeshEmitter.MinRadius, s.radii.y), Mathf.Max(PartMeshEmitter.MinRadius, s.radii.z));
                    Vector3 h = p.size;
                    Vector3 e = new Vector3(
                        Mathf.Abs(p.ax.x) * h.x + Mathf.Abs(p.ay.x) * h.y + Mathf.Abs(p.az.x) * h.z,
                        Mathf.Abs(p.ax.y) * h.x + Mathf.Abs(p.ay.y) * h.y + Mathf.Abs(p.az.y) * h.z,
                        Mathf.Abs(p.ax.z) * h.x + Mathf.Abs(p.ay.z) * h.y + Mathf.Abs(p.az.z) * h.z);
                    p.lo = s.a - e; p.hi = s.a + e;
                    float mx = Mathf.Max(h.x, Mathf.Max(h.y, h.z)), mn = Mathf.Min(h.x, Mathf.Min(h.y, h.z));
                    p.bc = s.a; p.bA = mn / mx; p.bB = mn; p.over = mx / mn;
                    break;
                }
            }
            return p;
        }

        // A frame with z along dir and y as near `up` as it can be (any up when up is along dir).
        static void Axes(Vector3 dir, Vector3 up, out Vector3 ax, out Vector3 ay, out Vector3 az)
        {
            az = dir;
            Vector3 u = up - az * Vector3.Dot(up, az);
            if (u.sqrMagnitude < 1e-8f) u = Vector3.up - az * Vector3.Dot(Vector3.up, az);
            if (u.sqrMagnitude < 1e-8f) u = Vector3.forward - az * Vector3.Dot(Vector3.forward, az);
            ay = u.normalized;
            ax = Vector3.Cross(ay, az);
        }

        // ------------------------------------------------------------ bounds and the key

        // The solid's bounds: every union's shape grown by its blend and the inflate (null field: an empty box at 0).
        public Bounds Bounds()
        {
            Vector3 lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), hi = -lo;
            for (int i = 0; i < count; i++)
            {
                if (prims[i].sub) continue;
                float g = prims[i].k + Mathf.Max(0f, Inflate);
                Vector3 gg = new Vector3(g, g, g);
                lo = Vector3.Min(lo, prims[i].lo - gg); hi = Vector3.Max(hi, prims[i].hi + gg);
            }
            if (!(hi.x >= lo.x)) return new Bounds(Vector3.zero, Vector3.zero);
            // guard: a non-finite primitive (a NaN radius) or a box past MaxExtent meshes nothing (an empty box)
            Vector3 ext = hi - lo;
            if (!(ext.x <= MaxExtent && ext.y <= MaxExtent && ext.z <= MaxExtent) || !(Math.Abs(lo.x + lo.y + lo.z + hi.x + hi.y + hi.z) < float.MaxValue))
            {
                Debug.LogWarning($"SkinField: bounds {lo} .. {hi} are non-finite or wider than {MaxExtent} m: empty mesh");
                return new Bounds(Vector3.zero, Vector3.zero);
            }
            var b = new Bounds(0.5f * (lo + hi), hi - lo);
            return b;
        }

        static ulong Mix(ulong h, float f) { h ^= (uint)BitConverter.SingleToInt32Bits(f); return h * 1099511628211UL; }
        static ulong Mix(ulong h, int i) { h ^= (uint)i; return h * 1099511628211UL; }
        static ulong Mix(ulong h, Vector3 v) => Mix(Mix(Mix(h, v.x), v.y), v.z);

        // A hash of every input of the field (the primitives in order and the inflate): the mesh cache's key.
        public ulong Key()
        {
            ulong h = Mix(14695981039346656037UL, 0x5C1E);
            h = Mix(Mix(h, Inflate), count);
            for (int i = 0; i < count; i++)
            {
                SkinPrim s = src[i];
                h = Mix(Mix(Mix(Mix(h, s.kind), s.part), s.boneA), s.boneB);
                h = Mix(Mix(Mix(Mix(h, s.a), s.b), s.ra), s.rb);
                h = Mix(Mix(Mix(Mix(h, s.blend), s.ha), s.hb), s.up);
                h = Mix(Mix(Mix(Mix(Mix(h, s.radii), s.rotation.x), s.rotation.y), s.rotation.z), s.rotation.w);
                if (s.fadeReach > 0f) h = Mix(Mix(h, s.fadeAt), s.fadeReach);   // opt-in: other keys unchanged
                if (s.Shape == SkinPrim.ProfiledSegment) h = Mix(Mix(h, s.midW), s.midH);
                if (s.spine) h = Mix(h, 0x5917);   // opt-in: other keys unchanged
                if (s.Shape == SkinPrim.PolarSegment && s.polar != null) { h = Mix(Mix(Mix(h, s.polarN), s.capA), s.capB); for (int k = 0; k < s.polar.Length; k++) h = Mix(h, s.polar[k]); }
                if (s.tRange) h = Mix(Mix(Mix(h, 0x7A6E), s.tA), s.tB);   // opt-in: other keys unchanged
                if (s.partA || s.partB || s.slopeScale > 0f) h = Mix(Mix(Mix(Mix(h, 0x9A47), s.partA ? 1 : 0), s.partB ? 1 : 0), s.slopeScale);
                if (s.Shape == SkinPrim.Grid && s.grid != null) { h = Mix(Mix(Mix(h, s.gx), s.gy), s.gz); for (int k = 0; k < s.grid.Length; k++) h = Mix(h, (int)s.grid[k]); }
            }
            return h;
        }

        // ------------------------------------------------------------ evaluation

        // The field at x over every primitive, and the primitive that dominates there (-1: none near).
        public float Eval(Vector3 x, out int dominantPrim) => Eval(x.x, x.y, x.z, null, count, out dominantPrim);

        public float Eval(Vector3 x) => Eval(x.x, x.y, x.z, null, count, out _);

        // The value of primitive i alone at x (no blend, no inflate).
        public float Shape(int i, Vector3 x) => ShapeValue(in prims[i], x.x, x.y, x.z);

        // (opt-in partitions) the value of primitive i alone at x with a sweep piece's shared ends capped instead of handed
        // to its neighbour: what the skin weights read, so a joint's vertices still mix the bones either side of it
        // A sweep's pieces each capped on their mitre planes and unioned (true), or partitioning space between them (false):
        // the capped union is continuous everywhere (a closed mesh); the partition's jump to Far past a plane left slits.
        public static bool SweepCaps = true;

        public float ShapeCapped(int i, Vector3 x) => ShapeValue(in prims[i], x.x, x.y, x.z, true);

        float Eval(float px, float py, float pz, int[] list, int n, out int dominant)
        {
            Prim[] pr = prims;
            float d = Far;
            dominant = -1;
            for (int m = 0; m < n; m++)
            {
                int idx = list != null ? list[m] >> 2 : m;
                ref readonly Prim q = ref pr[idx];
                bool sub = q.sub;
                // skip a primitive that cannot reach the running value by its blend (SculptField's cull)
                float t = (sub ? -d : d) + q.k;
                if (t > 0f && t < 0.5f * Far)
                {
                    float need = (t + q.bB) * 1.0001f + 1e-6f, ex = px - q.bc.x, ey = py - q.bc.y, ez = pz - q.bc.z;
                    if ((ex * ex + ey * ey + ez * ez) * (q.bA * q.bA) >= need * need) continue;
                }
                float s = ShapeValue(in q, px, py, pz);
                float a = sub ? -d : d;
                float lo = a < s ? a : s, k = q.k;
                if (s < a) dominant = idx;   // a union's nearer surface, or where a carve cuts
                if (q.fadeInv > 0f && k > 0f)
                {
                    float fx = px - q.fadeAt.x, fy = py - q.fadeAt.y, fz = pz - q.fadeAt.z;
                    float u = (float)Math.Sqrt(fx * fx + fy * fy + fz * fz) * q.fadeInv;
                    k = u >= 1f ? 0f : k * (1f - u * u * (3f - 2f * u));
                }
                if (k > 0f)
                {
                    float hh = k - Math.Abs(a - s);
                    if (hh > 0f) { hh /= k; lo -= hh * hh * k * 0.25f; }
                }
                d = sub ? -lo : lo;
            }
            return d - Inflate;
        }

        static float ShapeValue(in Prim q, float px, float py, float pz, bool capped = false)
        {
            float dx = px - q.c.x, dy = py - q.c.y, dz = pz - q.c.z;
            switch (q.shape)
            {
                case SkinPrim.RoundCone:
                {
                    if (q.sphere) return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz) - q.r1;
                    float x = dx * q.ax.x + dy * q.ax.y + dz * q.ax.z, y = dx * q.ay.x + dy * q.ay.y + dz * q.ay.z, z = dx * q.az.x + dy * q.az.y + dz * q.az.z;
                    return SculptField.RoundCone(x, y, z, q.len, q.r1, q.r2);
                }
                case SkinPrim.EllipticSegment:
                {
                    float z = dx * q.az.x + dy * q.az.y + dz * q.az.z;
                    float t = q.len > 0f ? z / q.len : 0f;
                    t = t < 0f ? 0f : t > 1f ? 1f : t;
                    float x = dx * q.ax.x + dy * q.ax.y + dz * q.ax.z, y = dx * q.ay.x + dy * q.ay.y + dz * q.ay.z, zz = z - t * q.len;
                    float w = q.r1 + (q.r2 - q.r1) * t, h = q.h1 + (q.h2 - q.h1) * t, r = w < h ? w : h;
                    return EllipsoidBound(x, y, zz, w, h, r);
                }
                case SkinPrim.ProfiledSegment:
                {
                    float z = dx * q.az.x + dy * q.az.y + dz * q.az.z;
                    float t = q.len > 0f ? z / q.len : 0f;
                    t = t < 0f ? 0f : t > 1f ? 1f : t;
                    float x = dx * q.ax.x + dy * q.ax.y + dz * q.ax.z, y = dx * q.ay.x + dy * q.ay.y + dz * q.ay.z, zz = z - t * q.len;
                    float w = Profile(t, q.r1, q.w1, q.w2, q.w3, q.r2), h = Profile(t, q.h1, q.g1, q.g2, q.g3, q.h2), r = w < h ? w : h;
                    return EllipsoidBound(x, y, zz, w, h, r);
                }
                case SkinPrim.PolarSegment:
                {
                    float z = dx * q.az.x + dy * q.az.y + dz * q.az.z;
                    float t = q.len > 0f ? z / q.len : 0f;
                    t = t < 0f ? 0f : t > 1f ? 1f : t;
                    float x = dx * q.ax.x + dy * q.ax.y + dz * q.ax.z, y = dx * q.ay.x + dy * q.ay.y + dz * q.ay.z;
                    // the mitred ends: before a's plane, past b's
                    float ca = -(dx * q.na.x + dy * q.na.y + dz * q.na.z);
                    float ex = px - (q.c.x + q.az.x * q.len), ey = py - (q.c.y + q.az.y * q.len), ez = pz - (q.c.z + q.az.z * q.len);
                    float cb = ex * q.nb.x + ey * q.nb.y + ez * q.nb.z;
                    if (q.partA || q.partB)
                    {
                        // (opt-in) a sweep's piece: the place along it between its two end planes (not along its own
                        // axis) - on a shared mitre plane both neighbours read the same ring, however far off the axis
                        float ia = -ca, ib = -cb;
                        if (ia > 0f && ib > 0f) t = ia / (ia + ib);
                        else t = ia <= 0f ? 0f : 1f;
                        if (!capped && !SweepCaps)
                        {
                            // partitioned: past an inner end it is the neighbour's space
                            if ((q.partA && ca > 0f) || (q.partB && cb > 0f)) return Far;
                            float cap = q.partA ? (q.partB ? float.NegativeInfinity : cb) : (q.partB ? ca : (ca > cb ? ca : cb));
                            return PolarValue(in q, x, y, t, cap);
                        }
                        // capped: each piece a true distance outside its end planes (the in-plane distance and the plane's
                        // combined as the corner's, not their max) - the union of the pieces is then a distance near
                        // every seam, and the mesher's vertices sit on the surface there (a max biased them: ridges)
                        return PolarValue(in q, x, y, t, ca > cb ? ca : cb, true);
                    }
                    return PolarValue(in q, x, y, t, ca > cb ? ca : cb);
                }
                case SkinPrim.Grid:
                {
                    float x = dx * q.ax.x + dy * q.ax.y + dz * q.ax.z, y = dx * q.ay.x + dy * q.ay.y + dz * q.ay.z, z = dx * q.az.x + dy * q.az.y + dz * q.az.z;
                    return GridValue(in q, x, y, z);
                }
                default:
                {
                    float x = dx * q.ax.x + dy * q.ax.y + dz * q.ax.z, y = dx * q.ay.x + dy * q.ay.y + dz * q.ay.z, z = dx * q.az.x + dy * q.az.y + dz * q.az.z;
                    return EllipsoidBound(x, y, z, q.size.x, q.size.y, q.size.z);
                }
            }
        }

        // A Catmull-Rom spline through five knots at t = 0, 1/4, 1/2, 3/4, 1 (the end tangents one-sided), floored at
        // MinRadius: a ProfiledSegment's half axis along its length.
        public static float Profile(float t, float k0, float k1, float k2, float k3, float k4)
        {
            float u = (t < 0f ? 0f : t > 1f ? 1f : t) * 4f;
            int i = u >= 4f ? 3 : (int)u;
            float f = u - i;
            float p0, p1, p2, p3;
            switch (i)
            {
                case 0: p1 = k0; p2 = k1; p0 = 2f * k0 - k1; p3 = k2; break;
                case 1: p0 = k0; p1 = k1; p2 = k2; p3 = k3; break;
                case 2: p0 = k1; p1 = k2; p2 = k3; p3 = k4; break;
                default: p0 = k2; p1 = k3; p2 = k4; p3 = 2f * k4 - k3; break;
            }
            float f2 = f * f, f3 = f2 * f;
            float v = 0.5f * (2f * p1 + (p2 - p0) * f + (2f * p0 - 5f * p1 + 4f * p2 - p3) * f2 + (3f * p1 - p0 - 3f * p2 + p3) * f3);
            return v > PartMeshEmitter.MinRadius ? v : PartMeshEmitter.MinRadius;
        }

        // A periodic Catmull-Rom round a ring of n radii (row `row` of pol) at u (in samples, any real), and its slope per
        // sample.
        static float Ring(float[] pol, int row, int n, double u, out double slope)
        {
            double fl = Math.Floor(u);
            int i = (int)(fl % n); if (i < 0) i += n;
            double f = u - fl;
            int o = row * n;
            double p0 = pol[o + (i + n - 1) % n], p1 = pol[o + i], p2 = pol[o + (i + 1) % n], p3 = pol[o + (i + 2) % n];
            double f2 = f * f, f3 = f2 * f;
            double a = 2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3, b = 3.0 * p1 - p0 - 3.0 * p2 + p3;
            slope = 0.5 * ((p2 - p0) + 2.0 * a * f + 3.0 * b * f2);
            return (float)(0.5 * (2.0 * p1 + (p2 - p0) * f + a * f2 + b * f3));
        }

        // A PolarSegment's value at section point (x, y), place t and end-plane distance cap: the in-plane signed distance to
        // the section polygon there (its rings linear between the knots), intersected with the end planes, x the section's
        // slope along the axis (a bound). Double intermediates (Mono).
        static float PolarValue(in Prim q, float x, float y, float t, float cap, bool round = false)
        {
            float[] pol = q.pol;
            int n = q.pn;
            if (pol == null) return Far;
            if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(t)) return Far;
            double u = t * 4.0;
            int k = u >= 4.0 ? 3 : (int)u;
            double f = u - k;
            int o0 = k * n, o1 = o0 + n;
            double best = double.MaxValue;
            bool inside = false;
            double pxv = 0, pyv = 0;
            for (int i = 0; i <= n; i++)
            {
                int ii = i == n ? 0 : i;
                double r = pol[o0 + ii] + (pol[o1 + ii] - pol[o0 + ii]) * f;
                double vx = r * q.sx[ii], vy = r * q.sy[ii];
                if (i > 0)
                {
                    // the edge (pxv, pyv) -> (vx, vy): its nearest point, and the crossing count (even-odd)
                    double ex = vx - pxv, ey = vy - pyv, wx = x - pxv, wy = y - pyv;
                    double l2 = ex * ex + ey * ey;
                    double s = l2 > 1e-18 ? (wx * ex + wy * ey) / l2 : 0.0;
                    s = s < 0.0 ? 0.0 : s > 1.0 ? 1.0 : s;
                    double qx = wx - ex * s, qy = wy - ey * s, d2 = qx * qx + qy * qy;
                    if (d2 < best) best = d2;
                    if ((pyv > y) != (vy > y) && x < pxv + (y - pyv) * ex / ey) inside = !inside;
                }
                pxv = vx; pyv = vy;
            }
            double d = Math.Sqrt(best);
            if (inside) d = -d;
            if (round && cap > 0.0 && d > 0.0) d = Math.Sqrt(d * d + (double)cap * cap);
            else if (cap > d) d = cap;
            return (float)(d * q.slopeInv);
        }

        // A Grid's value at local (x, y, z) from its first sample: trilinear inside the box; outside, the nearest box
        // point's value plus the distance to it.
        static float GridValue(in Prim q, float x, float y, float z)
        {
            byte[] g = q.gv;
            if (g == null) return Far;
            if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z)) return Far;
            double inv = 1.0 / q.cell;
            double u = x * inv, v = y * inv, w = z * inv;
            double cu = u < 0 ? 0 : u > q.nx - 1 ? q.nx - 1 : u, cv = v < 0 ? 0 : v > q.ny - 1 ? q.ny - 1 : v, cw = w < 0 ? 0 : w > q.nz - 1 ? q.nz - 1 : w;
            double ou = (u - cu) * q.cell, ov = (v - cv) * q.cell, ow = (w - cw) * q.cell;
            int i = Math.Min((int)cu, q.nx - 2), j = Math.Min((int)cv, q.ny - 2), k = Math.Min((int)cw, q.nz - 2);
            double fu = cu - i, fv = cv - j, fw = cw - k;
            int sy = q.nz, sx = q.ny * q.nz, b0 = i * sx + j * sy + k;
            double c000 = (sbyte)g[b0], c001 = (sbyte)g[b0 + 1], c010 = (sbyte)g[b0 + sy], c011 = (sbyte)g[b0 + sy + 1];
            double c100 = (sbyte)g[b0 + sx], c101 = (sbyte)g[b0 + sx + 1], c110 = (sbyte)g[b0 + sx + sy], c111 = (sbyte)g[b0 + sx + sy + 1];
            double c00 = c000 + (c001 - c000) * fw, c01 = c010 + (c011 - c010) * fw, c10 = c100 + (c101 - c100) * fw, c11 = c110 + (c111 - c110) * fw;
            double c0 = c00 + (c01 - c00) * fv, c1 = c10 + (c11 - c10) * fv;
            double val = (c0 + (c1 - c0) * fu) * q.step;
            return (float)(val + Math.Sqrt(ou * ou + ov * ov + ow * ow));
        }

        // k0 (k0 - 1) / k1 (iq): a distance along the axes, a bound elsewhere (SculptField's ellipsoid).
        static float EllipsoidBound(float x, float y, float z, float sx, float sy, float sz)
        {
            float ex = x / sx, ey = y / sy, ez = z / sz;
            float k0 = (float)Math.Sqrt(ex * ex + ey * ey + ez * ez);
            float fx = ex / sx, fy = ey / sy, fz = ez / sz;
            float k1 = (float)Math.Sqrt(fx * fx + fy * fy + fz * fz);
            if (!(k1 > 1e-12f)) { float mn = sy < sz ? sy : sz; return -(sx < mn ? sx : mn); }
            return k0 * (k0 - 1f) / k1;
        }

        // Central-difference gradient (unnormalised).
        public Vector3 Gradient(Vector3 p, float e)
        {
            return new Vector3(Eval(new Vector3(p.x + e, p.y, p.z)) - Eval(new Vector3(p.x - e, p.y, p.z)),
                               Eval(new Vector3(p.x, p.y + e, p.z)) - Eval(new Vector3(p.x, p.y - e, p.z)),
                               Eval(new Vector3(p.x, p.y, p.z + e)) - Eval(new Vector3(p.x, p.y, p.z - e)));
        }

        // ------------------------------------------------------------ ISdfField (the surface-nets core)

        int ISdfField.Count => count;

        int ISdfField.Touches(int i, Vector3 lo, Vector3 hi, float margin)
        {
            ref readonly Prim p = ref prims[i];
            float m = margin + p.k + Mathf.Max(0f, Inflate);
            return p.lo.x - m <= hi.x && p.hi.x + m >= lo.x && p.lo.y - m <= hi.y && p.hi.y + m >= lo.y && p.lo.z - m <= hi.z && p.hi.z + m >= lo.z ? 1 : 0;
        }

        SculptOp ISdfField.Op(int i) => prims[i].sub ? SculptOp.Subtract : SculptOp.Union;
        bool ISdfField.Mirrored(int i) => false;
        float ISdfField.InsideOverstatement(int i) => prims[i].over;
        float ISdfField.Eval(float x, float y, float z, int[] list, int n) => Eval(x, y, z, list, n, out _);
        float ISdfField.Eval(Vector3 p, int[] list, int n) => Eval(p.x, p.y, p.z, list, n, out _);

        Vector3 ISdfField.Tetra(Vector3 p, float e, int[] list, int n)
        {
            float xp = p.x + e, xm = p.x - e, yp = p.y + e, ym = p.y - e, zp = p.z + e, zm = p.z - e;
            float a = Eval(xp, ym, zm, list, n, out _), b = Eval(xm, ym, zp, list, n, out _);
            float c = Eval(xm, yp, zm, list, n, out _), d = Eval(xp, yp, zp, list, n, out _);
            return new Vector3(a - b - c + d, -a - b + c + d, -a + b - c + d);
        }

        // The dominant primitive at p over a block list (the mesher's vertices).
        internal int Dominant(Vector3 p)
        {
            Eval(p.x, p.y, p.z, null, count, out int dom);
            return dom;
        }
    }
}
