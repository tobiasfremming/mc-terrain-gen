using System.Collections.Generic;
using UnityEngine;

// Crystal cave Task 2 (docs/superpowers/specs/2026-12-19-crystal-cave-design.md): where the quartz grows in a
// crystal chamber (CaveNetwork.Crystal.cs). "Large white crystals ... like quartz going all directions".
//
// Druse clusters on the floor, the walls and the ceiling, each crystal radiating over the hemisphere away from the
// rock (never along it), plus 3-6 giants (6-8 m) leaning across the chamber from the walls and the ceiling. All of
// it works on the carved field (DensityField.Sample at LOD0's 0.5 m, as CaveDripstones), not on the nominal chamber
// size: about a quarter of the chambers carve larger or taller than 30 x 15 x 9 m (ruling 2026-12-19), and the
// anchors are found by marching rays out from the centre to wherever the rock really is.
//
//   - anchors: rays from the chamber centre (floorAlt + 4.5 m) in a hashed class of directions (25 % floor, 30 %
//     ceiling, 45 % wall), marched to the rock and bisected; the local normal is -grad F;
//   - a druse: its crystals offset on the anchor's tangent disk (golden-angle spread) and re-projected onto the
//     real surface, each axis tilted 0-75 degrees off the local normal (cos uniform: uniform over the cap), half
//     at a uniform azimuth, half fanning out from the druse's centre;
//   - embedded, not floating: the base hexagon sits under the surface (0.35-1.35 m along -axis) until all six
//     corners are rock; the mid point and the apex are air;
//   - keep-outs (capsules): the passages near the chamber, a walk lane from every entrance to the centre (at the
//     nominal floor and, fix round 1, 1 m over the real carved floor, so pits under the lane stay walkable), and the
//     stream channels, falls and plunge pools (no crystal in the water or across a passage).
//
// Pure math on the calling thread (no Unity API beyond the math types): the runtime calls it on a worker Thread.
// Seeds and hashes follow CaveDripstones (Hash, U); the site seed is the node hash.
// The mesh contract (Task 3): a hexagonal prism with a six-faced pyramid tip, from Base (buried) to Apex.
//   - `radius` is the hex circumradius AND the crystal's outer bound: the keep-outs (SegmentDistance(Base, Apex)
//     - radius >= keep-out r) and the upper-half separation (0.6 (r1 + r2)) are proven against it. So the `faces`
//     jitter may only narrow the crystal: each face's apothem in [k * 0.866 r, 0.866 r] (k < 1), never wider.
//   - the hexagon frame is CaveCrystalPlacer.HexFrame: CaveSdf.Basis(axis) turned by `twist`; corner i is at angle
//     twist + i * 60 deg (BaseCorners), at circumradius `radius`.
//   - `Apex` is the pyramid's tip; the prism's top ring is at Apex - axis * TipHeight; the bottom ring at Base.
public struct CaveCrystal
{
    public Vector3 surface;   // where the axis leaves the rock
    public Vector3 axis;      // unit, out of the rock
    public float length;      // exposed: surface to apex (m)
    public float radius;      // hex circumradius (m) and the outer bound: face jitter may only narrow it
    public float embed;       // buried below `surface` along -axis (m)
    public float twist;       // hex rotation about the axis (rad), in HexFrame
    public float milk;        // 0..1 per crystal
    public uint faces;        // per-face width jitter seed (narrowing only: see `radius`)
    public bool giant;
    public int cluster;       // druse index (placement order); -1 for giants
    public Vector3 Base => surface - axis * embed;
    public Vector3 Apex => surface + axis * length;
    public float TipHeight => 1.1f * radius;   // quartz r-faces ~38 deg to the c-axis: h = apothem / tan 38.2 = 1.1 r
}

internal struct CrystalKeepOut { public Vector3 a, b; public float r; }   // a capsule nothing may enter

internal static class CaveCrystalPlacer
{
    internal const float kEntranceClear = 0.5f, kLaneClear = 1.4f, kStreamClear = 0.5f;
    internal const int kMaxCrystals = 400, kSampleBudget = 120000;

    const float kCentreHeight = 4.5f;      // the rays' origin over floorAlt
    const float kMarchStep = 0.5f, kMarchMax = 25f;
    const float kAnchorClear = 2f;         // an anchor this far (m) outside every keep-out
    const float kNormalH = 0.35f;          // central differences for -grad F
    const float kCosMaxTilt = 0.26f;       // cos 75 deg: the axis' largest angle off the normal
    const float kFanOut = 70f * Mathf.Deg2Rad;
    const float kGiantTilt = 20f * Mathf.Deg2Rad;
    const float kGiantCosMin = 0.2756f;    // cos 74 deg: a giant that leans more is redrawn
    const float kSep = 0.6f;               // upper halves at least kSep * (r1 + r2) apart
    const float kGolden = 0.618034f;

    // ---- hashes (CaveDripstones') ----
    static uint Hash(uint s, uint a, uint b) => TerrainNoise.Hash(TerrainNoise.Hash(a, b, s), 0x27D4EB2Fu, s);
    static float U(uint h, uint k) => (TerrainNoise.Hash(h, k, 0x165667B1u) >> 8) * (1f / 16777216f);

    // The guarded zone round a chamber: 1.15 x its long radius (its shape bound plus a margin) + 6 m, in plan.
    static float Reach(in CaveNode n) => 1.15f * n.radii.x + 6f;

    sealed class Run
    {
        public DensityField field;
        public int samples;
        public List<CrystalKeepOut> keep;
        public List<CaveCrystal> into;
        public int start;
        public Vector3 centre;     // field-space chamber centre (unwarped node), at floorAlt + 4.5
        public float reach;
        public readonly Vector3[] corners = new Vector3[6];

        public float F(Vector3 q) { samples++; return field.Sample(q, 0.5f); }

        public bool Full => into.Count - start >= kMaxCrystals || samples >= kSampleBudget;

        public Vector3 Normal(Vector3 p)
        {
            float h = kNormalH;
            var g = new Vector3(F(p + new Vector3(h, 0f, 0f)) - F(p - new Vector3(h, 0f, 0f)),
                                F(p + new Vector3(0f, h, 0f)) - F(p - new Vector3(0f, h, 0f)),
                                F(p + new Vector3(0f, 0f, h)) - F(p - new Vector3(0f, 0f, h)));
            float m = g.magnitude;
            return m > 1e-8f ? -g / m : Vector3.up;
        }

        // From air point o along unit d: the first rock within max (step `step`), bisected 6 times.
        public bool March(Vector3 o, Vector3 d, float step, float max, out Vector3 hit)
        {
            hit = o;
            float prev = 0f;
            for (float s = step; s <= max + 1e-4f; s += step)
            {
                if (F(o + d * s) > 0f)
                {
                    float lo = prev, hi = s;
                    for (int i = 0; i < 6; i++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (F(o + d * mid) > 0f) hi = mid; else lo = mid;
                    }
                    hit = o + d * (0.5f * (lo + hi));
                    return true;
                }
                prev = s;
            }
            return false;
        }

        public float PlanDist(Vector3 p) { float dx = p.x - centre.x, dz = p.z - centre.z; return Mathf.Sqrt(dx * dx + dz * dz); }

        // An anchor's distance outside every keep-out (negative: inside one).
        public float Clearance(Vector3 p)
        {
            float best = float.MaxValue;
            foreach (var k in keep) best = Mathf.Min(best, PointSegment(p, k.a, k.b) - k.r);
            return best;
        }

        // Embed, then the field and keep-out checks; adds it if it passes.
        public bool TryAdd(CaveCrystal c)
        {
            if (Full) return false;
            // inside the guarded zone (no crystal reaches past the passages' keep-outs)
            if (PlanDist(c.surface) > reach || PlanDist(c.Apex) > reach) return false;
            // keep-outs: the whole axis, base to apex, clear by the radius (the test's inequality, without its slack);
            // the exposed part first: it needs no samples and rejects most
            foreach (var k in keep)
                if (SegmentDistance(c.surface, c.Apex, k.a, k.b) - c.radius < k.r) return false;
            if (F(c.surface + c.axis * (0.5f * c.length)) >= 0f || F(c.Apex) >= 0f) return false;
            // a giant (6-8 m across the chamber) also at its quarters: no pillar or wall bulge between mid and ends
            if (c.giant && (F(c.surface + c.axis * (0.25f * c.length)) >= 0f || F(c.surface + c.axis * (0.75f * c.length)) >= 0f)) return false;
            bool ok = false;
            for (float e = 0.35f; e <= 1.5f + 1e-4f; e += 0.25f)
            {
                c.embed = e;
                if (F(c.Base) <= 0f) continue;
                BaseCorners(c, corners);
                bool all = true;
                for (int i = 0; i < 6 && all; i++) all = F(corners[i]) > 0f;
                if (all) { ok = true; break; }
            }
            if (!ok) return false;
            foreach (var k in keep)
                if (SegmentDistance(c.Base, c.Apex, k.a, k.b) - c.radius < k.r) return false;
            // upper halves apart (bases may intergrow)
            Vector3 u0 = c.surface + c.axis * (0.5f * c.length), u1 = c.Apex, um = c.surface + c.axis * (0.75f * c.length);
            for (int i = start; i < into.Count; i++)
            {
                var o = into[i];
                float sep = kSep * (c.radius + o.radius);
                // broad phase: the halves' midpoints farther apart than their half lengths plus sep
                float far = 0.25f * (c.length + o.length) + sep;
                if ((o.surface + o.axis * (0.75f * o.length) - um).sqrMagnitude > far * far) continue;
                if (SegmentDistance(u0, u1, o.surface + o.axis * (0.5f * o.length), o.Apex) < sep) return false;
            }
            into.Add(c);
            return true;
        }
    }

    // The crystals of crystal node n, appended to `into` in placement order (giants first, then the druses);
    // returns the field samples used. Deterministic from n.hash and the field.
    internal static int Place(DensityField field, CaveNetwork net, in CaveNode n, List<CaveCrystal> into)
    {
        if (ReferenceEquals(field, null) || net == null || !n.crystal) return 0;   // (no Unity == : worker thread)
        var R = new Run { field = field, into = into, start = into.Count, keep = new List<CrystalKeepOut>(), reach = Reach(n) };
        R.samples += KeepOuts(field, net, n, R.keep);
        net.NodeBasis(n, out Vector3 e1, out Vector3 up, out Vector3 e2);
        // flat world only (CaveNetwork.Crystal.cs): altitude is y
        Vector3 c = net.Unwarped(n.pos, 1f);
        Vector3 C = new Vector3(c.x, n.floorAlt + kCentreHeight, c.z);
        if (R.F(C) >= 0f)
        {
            bool air = false;
            foreach (float y in new[] { 3f, 6f, 2f, 7.5f })
            {
                C = new Vector3(c.x, n.floorAlt + y, c.z);
                if (R.F(C) < 0f) { air = true; break; }
            }
            if (!air) return R.samples;
        }
        R.centre = C;
        uint seed = n.hash;

        // the real floor and ceiling over the centre: the giants lean toward the long axis at mid-height
        float mid = n.floorAlt + kCentreHeight;
        if (R.March(C, Vector3.down, kMarchStep, kMarchMax, out Vector3 fl) && R.March(C, Vector3.up, kMarchStep, kMarchMax, out Vector3 cl))
            mid = 0.5f * (fl.y + cl.y);
        Vector3 axisPoint = new Vector3(C.x, mid, C.z);

        // ---- giants: 3-6, wall and ceiling anchors only ----
        int giants = 3 + (int)(Hash(seed, 1u, 0xC1u) % 4u), placed = 0;
        for (int k = 0; k < giants * 24 && placed < giants && !R.Full; k++)
        {
            uint h = Hash(seed, (uint)k, 0xC3u);
            Vector3 dir = AnchorDir(h, U(h, 1) < 0.6f ? 2 : 1, e1, up, e2);
            if (!R.March(C, dir, kMarchStep, kMarchMax, out Vector3 p)) continue;
            if (R.PlanDist(p) > R.reach || R.Clearance(p) < kAnchorClear) continue;
            Vector3 ns = R.Normal(p);
            Vector3 q = axisPoint + e1 * Vector3.Dot(p - axisPoint, e1);
            Vector3 toAxis = q - p;
            if (toAxis.sqrMagnitude < 1e-4f) continue;
            Vector3 a0 = Vector3.Lerp(ns, toAxis.normalized, 0.6f);
            if (a0.sqrMagnitude < 1e-6f) continue;
            a0.Normalize();
            CaveSdf.Basis(a0, out Vector3 b1, out Vector3 b2);
            float spin = 2f * Mathf.PI * U(h, 2), tilt = (2f * U(h, 3) - 1f) * kGiantTilt;
            Vector3 axis = (a0 * Mathf.Cos(tilt) + (b1 * Mathf.Cos(spin) + b2 * Mathf.Sin(spin)) * Mathf.Sin(tilt)).normalized;
            if (Vector3.Dot(axis, ns) < kGiantCosMin) continue;
            float len = Mathf.Lerp(6f, 8f, U(h, 4));
            var g = new CaveCrystal
            {
                surface = p, axis = axis, length = len, radius = len * Mathf.Lerp(0.10f, 0.14f, U(h, 5)),
                twist = U(h, 6) * (Mathf.PI / 3f), milk = Mathf.Lerp(0.6f, 1f, U(h, 7)), faces = Hash(h, 8u, 0xC4u),
                giant = true, cluster = -1,
            };
            if (R.TryAdd(g)) placed++;
        }

        // ---- druses: K = 16-22 clusters ----
        int K = 16 + (int)(Hash(seed, 2u, 0xC1u) % 7u), clusters = 0;
        for (int k = 0; k < K * 4 && clusters < K && !R.Full; k++)
        {
            uint h = Hash(seed, (uint)k, 0xC5u);
            float cls = U(h, 1);
            Vector3 dir = AnchorDir(h, cls < 0.25f ? 0 : cls < 0.55f ? 1 : 2, e1, up, e2);
            if (!R.March(C, dir, kMarchStep, kMarchMax, out Vector3 p)) continue;
            if (R.PlanDist(p) > R.reach || R.Clearance(p) < kAnchorClear) continue;
            Vector3 ns = R.Normal(p);
            CaveSdf.Basis(ns, out Vector3 t1, out Vector3 t2);
            int m = 8 + (int)(Hash(h, 3u, 0xC6u) % 15u);
            float Rc = Mathf.Lerp(1.2f, 2.8f, U(h, 4));
            float phase = U(h, 5), phaseAz = U(h, 6);
            int added = 0, evenly = 0;   // evenly: the uniform-azimuth crystals kept so far (the next golden slot)
            for (int j = 0; j < m && !R.Full; j++)
            {
                uint hj = Hash(h, (uint)j, 0xC7u);
                // golden-angle spread round the druse's centre (uniform azimuth, evenly filled)
                float ang = 2f * Mathf.PI * Frac(phase + j * kGolden);
                Vector3 off = (t1 * Mathf.Cos(ang) + t2 * Mathf.Sin(ang)) * (Mathf.Sqrt(U(hj, 1)) * Rc);
                Vector3 s0 = p + off + ns * 1.5f;
                if (R.F(s0) >= 0f) continue;
                if (!R.March(s0, -ns, 0.25f, 3f, out Vector3 s)) continue;
                Vector3 nl = R.Normal(s);
                // the local tangent frame, turned to follow the druse's (azimuths are measured against t1)
                Vector3 b1 = t1 - nl * Vector3.Dot(t1, nl);
                if (b1.sqrMagnitude < 1e-4f) b1 = t2 - nl * Vector3.Dot(t2, nl);
                b1.Normalize();
                Vector3 b2 = Vector3.Cross(nl, b1);
                float ct = Mathf.Lerp(kCosMaxTilt, 1f, U(hj, 2)), st = Mathf.Sqrt(Mathf.Max(0f, 1f - ct * ct));
                float phi;
                bool uniform = U(hj, 3) < 0.5f;
                if (uniform)
                    phi = 2f * Mathf.PI * Frac(phaseAz + evenly * kGolden);   // uniform, evenly filled: a rejected one's slot is retried
                else
                {
                    Vector3 od = off - nl * Vector3.Dot(off, nl);
                    float outAz = od.sqrMagnitude > 1e-6f ? Mathf.Atan2(Vector3.Dot(od, b2), Vector3.Dot(od, b1)) : 2f * Mathf.PI * U(hj, 9);
                    phi = outAz + (2f * U(hj, 4) - 1f) * kFanOut;   // the druse fans out
                }
                Vector3 axis = (nl * ct + (b1 * Mathf.Cos(phi) + b2 * Mathf.Sin(phi)) * st).normalized;
                float len = 1f + 3f * Mathf.Pow(U(hj, 5), 1.4f);
                float rad = Mathf.Min(len * Mathf.Lerp(0.09f, 0.16f, U(hj, 6)), 0.8f * len / 1.1f);
                var cr = new CaveCrystal
                {
                    surface = s, axis = axis, length = len, radius = rad,
                    twist = U(hj, 7) * (Mathf.PI / 3f), milk = Mathf.Lerp(0.6f, 1f, U(hj, 8)), faces = Hash(hj, 10u, 0xC8u),
                    giant = false, cluster = clusters,
                };
                if (R.TryAdd(cr)) { added++; if (uniform) evenly++; }
            }
            if (added > 0) clusters++;
        }
        return R.samples;
    }

    // An anchor ray's direction: 0 floor (within 50 deg of -up), 1 ceiling (within 50 deg of +up), 2 wall
    // (|elevation| < 35 deg); uniform over each region of the sphere.
    static Vector3 AnchorDir(uint h, int cls, Vector3 e1, Vector3 up, Vector3 e2)
    {
        float az = 2f * Mathf.PI * U(h, 11);
        Vector3 horiz = e1 * Mathf.Cos(az) + e2 * Mathf.Sin(az);
        float sy;
        if (cls == 2) sy = (2f * U(h, 12) - 1f) * 0.5735764f;                 // sin 35
        else
        {
            float c = Mathf.Lerp(0.6427876f, 1f, U(h, 12));                     // cos 50 .. 1
            sy = cls == 0 ? -c : c;
        }
        float ch = Mathf.Sqrt(Mathf.Max(0f, 1f - sy * sy));
        return (up * sy + horiz * ch).normalized;
    }

    // The capsules no crystal may enter round crystal node n (field space): the passages within the guarded zone,
    // a walk lane from each entrance to the centre, and the streams, falls and plunge pools near the chamber.
    // Without the field: the lanes at the nominal floor only (floorAlt + 1 m).
    internal static void KeepOuts(CaveNetwork net, in CaveNode n, List<CrystalKeepOut> into) => KeepOuts(null, net, n, into);

    // The same, plus (fix round 1) each lane again 1 m over the real carved floor, found by marching down at every
    // 0.5 m of the lane: a pit or an opened floor under the lane stays walkable. A superset of the field-less set
    // (Place uses this one). Returns the field samples used.
    internal static int KeepOuts(DensityField field, CaveNetwork net, in CaveNode n, List<CrystalKeepOut> into)
    {
        if (net == null) return 0;
        int samples = 0;
        net.NodeBasis(n, out Vector3 e1, out Vector3 up, out Vector3 e2);
        Vector3 c = net.Unwarped(n.pos, 1f);
        float reach = Reach(n), rx = Mathf.Max(n.radii.x, 1e-3f), rz = Mathf.Max(n.radii.z, 1e-3f);
        float laneY = n.floorAlt + 1f;
        Vector3 centreLane = new Vector3(c.x, laneY, c.z);
        var edges = new List<CaveEdge>();
        net.EdgesOf(n.cell, edges);
        var path = new List<Vector3>();
        var w = new List<Vector3>();
        foreach (var e in edges)
        {
            path.Clear();
            net.TunnelPath(e, path, out float R, out _, out _);
            if (path.Count < 2) continue;
            w.Clear();
            foreach (var q in path) w.Add(net.Unwarped(q, 1f));
            // the passage near the chamber, up to where it enters the chamber's nominal volume: every segment with an
            // end in the guarded zone and an end outside the chamber, the inside end cut back to the crossing. The
            // capsule's round cap (R + kEntranceClear) then bulges that far into the chamber, in front of the mouth.
            // (Every passage runs on to the chamber's centre at about floorAlt + 4.2: guarding it inside too would
            // clear a tube of its radius - up to 10 m - through the whole chamber; the walk lane guards the floor.)
            for (int i = 0; i + 1 < w.Count; i++)
            {
                Vector3 a = w[i], b = w[i + 1];
                bool ina = InsideChamber(a, c, e1, e2, rx, rz, n), inb = InsideChamber(b, c, e1, e2, rx, rz, n);
                if (ina && inb) continue;
                if (Plan(a - c) > reach && Plan(b - c) > reach) continue;
                if (ina) a = Crossing(b, a, c, e1, e2, rx, rz, n);
                else if (inb) b = Crossing(a, b, c, e1, e2, rx, rz, n);
                into.Add(new CrystalKeepOut { a = a, b = b, r = R + kEntranceClear });
            }
            // the walk lane: from where the passage first enters the chamber's plan (coming from its far end,
            // 0.5 m steps) to the centre, both 1 m over the floor
            if ((w[0] - c).sqrMagnitude < (w[w.Count - 1] - c).sqrMagnitude) w.Reverse();
            bool found = false;
            Vector3 entry = c;
            for (int i = 0; i + 1 < w.Count && !found; i++)
            {
                float len = (w[i + 1] - w[i]).magnitude;
                for (float t = 0f; t <= len && !found; t += 0.5f)
                {
                    Vector3 q = len > 1e-4f ? Vector3.Lerp(w[i], w[i + 1], t / len) : w[i];
                    Vector3 d = q - c;
                    float u = Vector3.Dot(d, e1) / rx, v = Vector3.Dot(d, e2) / rz;
                    if (u * u + v * v <= 1f) { entry = q; found = true; }
                    if (len <= 1e-4f) break;
                }
            }
            if (!found) continue;
            into.Add(new CrystalKeepOut { a = new Vector3(entry.x, laneY, entry.z), b = centreLane, r = kLaneClear });
            if (!ReferenceEquals(field, null)) samples += CarvedLane(field, entry, c, n, into);
        }

        // streams (world space already), their falls and plunge pools
        var streams = new List<CaveStream>();
        var falls = new List<CaveFall>();
        net.StreamPaths(n.pos, 1.15f * n.radii.x, streams, falls);
        // (all of them within the guarded zone + 10 m in plan: every crystal is within the zone)
        float near = reach + 10f;
        Vector3 c0 = new Vector3(c.x, 0f, c.z);
        foreach (var st in streams)
        {
            if (st.points == null) continue;
            for (int i = 0; i + 1 < st.points.Length; i++)
            {
                Vector3 a = st.points[i], b = st.points[i + 1];
                if (PointSegment(c0, Flat(a), Flat(b)) > near) continue;
                float wd = Mathf.Max(st.width[i], st.width[i + 1]);
                into.Add(new CrystalKeepOut { a = a, b = b, r = 0.5f * wd + kStreamClear });
            }
        }
        foreach (var f in falls)
        {
            if (PointSegment(c0, Flat(f.top), Flat(f.bottom)) <= near)
                into.Add(new CrystalKeepOut { a = f.top, b = f.bottom, r = 0.5f * f.width + kStreamClear });
            if (f.poolRadius > 0f && Plan(f.pool - c0) <= near)
                into.Add(new CrystalKeepOut { a = f.pool - up * 0.5f, b = f.pool + up * 0.5f, r = f.poolRadius + kStreamClear });
        }
        return samples;
    }

    const float kLaneStep = 0.5f;    // plan spacing (m) of the carved lane's floor probes
    const float kLaneTop = 4f;       // the probes start at floorAlt + 4 m ...
    const float kLaneDrop = 15f;     // ... and look this far down (pits reach ~10 m under floorAlt); else floorAlt
    const float kLaneTol = 0.1f;     // probes within this of a run's height extend it

    // The lane from `entry` to the chamber centre `c` (plan), 1 m over the real floor: a staircase of capsules - a
    // horizontal run per stretch of level floor (within kLaneTol), a vertical riser between runs at the midpoint
    // between the two probes. Returns the field samples used.
    static int CarvedLane(DensityField field, Vector3 entry, Vector3 c, in CaveNode n, List<CrystalKeepOut> into)
    {
        Vector3 a = Flat(entry), b = Flat(c);
        float L = (b - a).magnitude;
        int steps = Mathf.Max(1, Mathf.CeilToInt(L / kLaneStep)), samples = 0;
        var p = new Vector3[steps + 1];
        var y = new float[steps + 1];
        for (int i = 0; i <= steps; i++)
        {
            p[i] = Vector3.Lerp(a, b, i / (float)steps);
            y[i] = FloorUnder(field, p[i], n, ref samples) + 1f;
        }
        int s0 = 0;
        while (s0 <= steps)
        {
            int e = s0;
            while (e + 1 <= steps && Mathf.Abs(y[e + 1] - y[s0]) <= kLaneTol) e++;
            Vector3 from = s0 == 0 ? p[0] : 0.5f * (p[s0 - 1] + p[s0]);
            Vector3 to = e == steps ? p[steps] : 0.5f * (p[e] + p[e + 1]);
            into.Add(new CrystalKeepOut { a = new Vector3(from.x, y[s0], from.z), b = new Vector3(to.x, y[s0], to.z), r = kLaneClear });
            if (e < steps) into.Add(new CrystalKeepOut { a = new Vector3(to.x, y[s0], to.z), b = new Vector3(to.x, y[e + 1], to.z), r = kLaneClear });
            s0 = e + 1;
        }
        return samples;
    }

    // The real floor's altitude under plan point q: marched down from floorAlt + kLaneTop in 0.5 m steps, bisected
    // 6 times; floorAlt if the start is rock or no floor is within kLaneDrop.
    static float FloorUnder(DensityField field, Vector3 q, in CaveNode n, ref int samples)
    {
        Vector3 top = new Vector3(q.x, n.floorAlt + kLaneTop, q.z);
        samples++;
        if (field.Sample(top, 0.5f) >= 0f) return n.floorAlt;
        float prev = 0f;
        for (float d = 0.5f; d <= kLaneDrop + 1e-4f; d += 0.5f)
        {
            samples++;
            if (field.Sample(top + Vector3.down * d, 0.5f) > 0f)
            {
                float lo = prev, hi = d;
                for (int i = 0; i < 6; i++)
                {
                    float mid = 0.5f * (lo + hi);
                    samples++;
                    if (field.Sample(top + Vector3.down * mid, 0.5f) > 0f) hi = mid; else lo = mid;
                }
                return top.y - 0.5f * (lo + hi);
            }
            prev = d;
        }
        return n.floorAlt;
    }

    // Inside the chamber's nominal volume: the plan ellipse (rx along e1, rz along e2) from the floor (- 0.5 m) to
    // the slab ceiling (1.3 ry over the floor, CaveNetwork.Crystal.cs; + 0.5 m).
    static bool InsideChamber(Vector3 q, Vector3 c, Vector3 e1, Vector3 e2, float rx, float rz, in CaveNode n)
    {
        Vector3 d = q - c;
        float u = Vector3.Dot(d, e1) / rx, v = Vector3.Dot(d, e2) / rz;
        return u * u + v * v <= 1f && q.y >= n.floorAlt - 0.5f && q.y <= n.floorAlt + 1.3f * n.radii.y + 0.5f;
    }

    // Where segment out -> inside first enters the chamber (bisection, 12 steps; the outside side of it).
    static Vector3 Crossing(Vector3 outside, Vector3 inside, Vector3 c, Vector3 e1, Vector3 e2, float rx, float rz, in CaveNode n)
    {
        float lo = 0f, hi = 1f;
        for (int i = 0; i < 12; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (InsideChamber(Vector3.Lerp(outside, inside, mid), c, e1, e2, rx, rz, n)) hi = mid; else lo = mid;
        }
        return Vector3.Lerp(outside, inside, lo);
    }

    // The hexagon frame (the mesh's too, Task 3): CaveSdf.Basis(axis) turned by `twist`. Corner i lies along
    // b1 cos(i * 60 deg) + b2 sin(i * 60 deg), at circumradius `radius`.
    internal static void HexFrame(in CaveCrystal c, out Vector3 b1, out Vector3 b2)
    {
        CaveSdf.Basis(c.axis, out Vector3 t1, out Vector3 t2);
        float ct = Mathf.Cos(c.twist), st = Mathf.Sin(c.twist);
        b1 = t1 * ct + t2 * st;
        b2 = t2 * ct - t1 * st;
    }

    // The hexagon at a crystal's Base: circumradius `radius`, corner i at twist + i * 60 deg (HexFrame).
    internal static void BaseCorners(in CaveCrystal c, Vector3[] six)
    {
        HexFrame(c, out Vector3 b1, out Vector3 b2);
        Vector3 o = c.Base;
        for (int i = 0; i < 6; i++)
        {
            float a = i * (Mathf.PI / 3f);
            six[i] = o + (b1 * Mathf.Cos(a) + b2 * Mathf.Sin(a)) * c.radius;
        }
    }

    // The shortest distance between segments a0-a1 and b0-b1 (Ericson, Real-Time Collision Detection 5.1.9).
    internal static float SegmentDistance(Vector3 a0, Vector3 a1, Vector3 b0, Vector3 b1)
    {
        Vector3 d1 = a1 - a0, d2 = b1 - b0, r = a0 - b0;
        float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r);
        float s, t;
        const float eps = 1e-10f;
        if (a <= eps && e <= eps) return r.magnitude;
        if (a <= eps) { s = 0f; t = Mathf.Clamp01(f / e); }
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e <= eps) { t = 0f; s = Mathf.Clamp01(-c / a); }
            else
            {
                float b = Vector3.Dot(d1, d2), den = a * e - b * b;
                s = den > eps ? Mathf.Clamp01((b * f - c * e) / den) : 0f;
                t = (b * s + f) / e;
                if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); }
                else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
            }
        }
        return ((a0 + d1 * s) - (b0 + d2 * t)).magnitude;
    }

    static float PointSegment(Vector3 p, Vector3 a, Vector3 b)
    {
        Vector3 ab = b - a;
        float l2 = ab.sqrMagnitude;
        float t = l2 > 1e-10f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / l2) : 0f;
        return (p - (a + ab * t)).magnitude;
    }

    static float Plan(Vector3 d) => Mathf.Sqrt(d.x * d.x + d.z * d.z);
    static Vector3 Flat(Vector3 p) => new Vector3(p.x, 0f, p.z);
    static float Frac(float x) => x - Mathf.Floor(x);
}
