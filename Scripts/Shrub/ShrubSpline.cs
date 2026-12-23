using System.Collections.Generic;
using LSystems;
using UnityEngine;

// Trunk spline (GPU trees plan 2026-12-23, Task 3c): bends the whole tree along a designed curve - S-sweeps, leans,
// literati kinks, corkscrew coils - at SKELETON level. ShrubBuild.BuildFromSkeleton calls Warp on the fitted node
// positions right after they are read from the L-system skeleton, before rooting-cane cuts, segments, leaf volumes, volume
// twigs, leaves, parts, the sweep, the gnarl pass, tubes and bounds exist: everything downstream is built from the bent
// skeleton and needs no change (segment frames come from the warped nodes, radii are untouched).
//
//   trunk    the first level-0 axis of the skeleton: its first root segment and the run of segments that continue it
//            (same rule as ShrubBuild: the first later segment from its end node at the same bracket depth).
//            L = its arc length; h = arc length / L (0 base .. 1 top).
//   design   a horizontal offset O(h), in units of L: (trunkCurveX(h), trunkCurveZ(h)) (uniform control points over
//            h 0..1, Catmull-Rom with zero-slope ends) + a coil trunkCoilRadius x (cos(2 pi turns h) - 1, sin(2 pi turns h)); the whole
//            offset scaled by 1 + trunkCurveJitter x (+-1) and turned about +Y by trunkCurveJitter x (+-180 deg) per seed.
//            Task 7c (ancient pine, "bend more randomly"): trunkCoilVariation makes the coil uneven (its turning rate and
//            radius swing along h by smooth per-seed noise: it speeds up, stalls and swings wide), and trunkWander adds
//            WanderBends slope bumps of random height, size and direction per seed (irregular elbows, not a helix). Both
//            0 = the old warp, bit for bit (their random streams are drawn only when on).
//   tangent  arc length is kept: the centreline direction at h is T = (O'x, sqrt(1 - |O'|^2), O'z) with |O'| clamped to
//            0.95, so the warped trunk's horizontal offset at arc length h L is O(h) L - O(0) L exactly while the slope
//            stays under the clamp, and the vertical takes what length is left (a bend makes the tree lower, never longer).
//            trunkLeanDeg then tilts every T toward +X (turned with the jitter angle) about the base.
//            Lean and coil ramp in (smoothstep) over max(30 % of h, 4 trunk internodes), the root collar near upright; the
//            total tilt off +Y is clamped to 75 deg.
//   warp     trunk segment k turns by R_k = FromTo(+Y, T(h at its middle)) and is re-chained from the base (its length
//            exactly kept; the grammar's own kinks ride on the curve). Every other node is carried RIGIDLY with the trunk
//            segment its subtree hangs off: a node whose parent chain reaches trunk node j (j >= 1) moves by
//            p' = j' + R_{j-1} (p - j) (the trunk segment ending at j is the lateral's parent in ShrubBuild, so the joint
//            angle to its parent and every length in the subtree are exact); nodes off trunk node 0 (or on detached runs)
//            by R_0 about the base. Marker orientations (leaf volume frames) turn with the same rotation as their node.
// Resolution: the bend lives on the trunk's own nodes, one rotation per trunk segment; a trunk of a few long internodes
// draws a coarse polyline of the curve (the Hermite sweep rounds the joints). Grammars meant for the spline should give
// the trunk 16-20 roughly equal internodes (at 8-10 a literati / coil still has 23-30 deg joints). A long first internode
// (bole) takes the bend at its middle: ShrubBuild.RootSink buries its tilted start ring deeper.
// FitScale is measured on the unbent skeleton (a lean or a strong bend lands the tree a little lower than heightRange).
// Managed maths only (no Quaternion.AngleAxis / FromToRotation natives), so the offline harnesses run it.
//
// Wind bias (Task 3d; windswept, "the branches point mostly to the side the wind is going towards"): Bias runs after
// Warp on the same node list. Every grammar lateral (an axis leaving another, levels 1 then 2) turns RIGIDLY about its
// attach node (on the parent's centreline, so its start stays inside the parent): its heading (the attach -> axis-end
// chord) by w x the azimuth to its target (downwind = windDirDeg, from +X toward +Z, plus a hashed lee-side spread of
// +-25 deg so the crown fans downwind instead of flattening into one plane; an upwind branch swings round the side it
// already leans to), its elevation lowered by w / 2 (flagged branches run flatter); w = windBias x (0.55 + 0.45 x attach
// height / plant height), x 0.7 for level 2. The level-2 pass runs on the turned level-1 branches, so outer wood turns
// most. Lengths, joint radii,
// the subtree's own shape and its leaf volumes (marker frames turn with their node) ride along.
internal static class ShrubSpline
{
    const float MaxSlope = 0.95f;   // |dO/dh| clamp: the trunk never runs flatter than ~18 deg above horizontal (before lean)
    const float MaxTiltDeg = 75f;   // the total tilt (slope + lean) off +Y is clamped to this: no segment dives into the ground
    const float BaseRamp = 0.3f;    // lean and coil ramp in (smoothstep) over at least this share of the trunk's length ...
    const int RampInternodes = 4;   // ... and at least this many trunk internodes (a smoothstep peaks at 1.5 x its mean
                                    // rate, so 4 roughly EQUAL internodes keep every ramp joint <= ~0.375 of the tilt; a
                                    // long first internode concentrates more: lean 60 on a 30 % bole puts ~0.54 on node 1)

    public static bool Active(ShrubBuildSettings s) =>
        HasCurve(s.trunkCurveX) || HasCurve(s.trunkCurveZ) || (s.trunkCoilTurns != 0f && s.trunkCoilRadius != 0f) || s.trunkLeanDeg != 0f
        || s.trunkWander > 0f;

    // Task 7c: the per-seed irregularity of the trunk line (default: none, the old warp). Coil: noise phase; wander: up to
    // WanderBends slope bumps (centre h, width in h, slope vector in the curve plane, before the jitter turn).
    internal struct Irregular
    {
        public float coilVar, coilPhase, radPhase;
        public Vector4[] bumps;   // x centre h, y width h, z / w slope x / z
    }
    internal const int WanderBends = 4;
    const float CoilNoiseCells = 4f;   // coil noise cells over the trunk's length

    internal static Irregular MakeIrregular(ShrubBuildSettings s, uint seed)
    {
        var irr = new Irregular();
        if (s.trunkCoilVariation > 0f && s.trunkCoilTurns != 0f && s.trunkCoilRadius != 0f)
        {
            var rc = new LRandom(seed, 0x5B1E0001u);
            irr.coilVar = Mathf.Clamp01(s.trunkCoilVariation);
            irr.coilPhase = rc.NextFloat() * 97f;
            irr.radPhase = rc.NextFloat() * 97f;
        }
        if (s.trunkWander > 0f)
        {
            var rw = new LRandom(seed, 0x5B1E0002u);
            irr.bumps = new Vector4[WanderBends];
            for (int b = 0; b < WanderBends; b++)
            {
                // spread over the trunk (one bump per quarter, jittered), each its own size and direction
                float hc = Mathf.Lerp(0.14f, 0.92f, (b + rw.Range(0.15f, 0.85f)) / WanderBends);
                float wid = rw.Range(0.05f, 0.11f);
                float az = rw.NextFloat() * 2f * Mathf.PI;
                float mag = s.trunkWander * rw.Range(0.35f, 1f);
                irr.bumps[b] = new Vector4(hc, wid, mag * Mathf.Cos(az), mag * Mathf.Sin(az));
            }
        }
        return irr;
    }

    // smooth 1D value noise in -1..1 (cubic between hashed lattice values)
    static float Noise1(float x)
    {
        float fl = Mathf.Floor(x), f = x - fl;
        int i = (int)fl;
        float a = Lattice(i), b = Lattice(i + 1);
        return Mathf.Lerp(a, b, f * f * (3f - 2f * f));
    }

    static float Lattice(int i) => ((ShrubCore.Hash(0xC011u, (uint)i) >> 8) * (1f / 16777216f)) * 2f - 1f;

    // the coil's turning-rate factor and its integral over 0..h (24 midpoint steps), and the radius factor
    static float CoilRate(in Irregular irr, float h) => 1f + 1.25f * irr.coilVar * Noise1(h * CoilNoiseCells + irr.coilPhase);
    static float CoilAngleShare(in Irregular irr, float h)
    {
        if (irr.coilVar <= 0f) return h;
        const int N = 24;
        float acc = 0f, dh = h / N;
        for (int k = 0; k < N; k++) acc += CoilRate(irr, (k + 0.5f) * dh);
        return acc * dh;
    }
    static float CoilRadius(in Irregular irr, float h) => irr.coilVar <= 0f ? 1f : 1f + 0.6f * irr.coilVar * Noise1(h * CoilNoiseCells * 0.75f + irr.radPhase);

    public static bool BiasActive(ShrubBuildSettings s) => s.windBias > 0f;

    // The downwind unit vector of windDirDeg (degrees from +X toward +Z).
    internal static Vector3 Downwind(ShrubBuildSettings s)
    {
        float a = s.windDirDeg * Mathf.Deg2Rad;
        return new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a));
    }

    // Turns the grammar laterals toward downwind (header). rot: the rotation each node was carried with so far (null =
    // identity; created here), composed with the bias.
    const float LeeSpread = 25f * Mathf.Deg2Rad;
    const float LevelTwoPull = 0.7f;

    public static void Bias(LSkeleton skel, List<Vector3> P, ShrubBuildSettings s, ref Quaternion[] rot, uint seed = 0u)
    {
        int nn = skel.Nodes.Count, ns = skel.Segments.Count;
        float bias = Mathf.Clamp01(s.windBias);
        if (nn == 0 || ns == 0 || bias <= 0f) return;
        if (rot == null) { rot = new Quaternion[nn]; for (int i = 0; i < nn; i++) rot[i] = Quaternion.identity; }

        // segment levels and continuations by ShrubBuild's rule; the segment ending at each node
        var endingAt = new int[nn];
        for (int i = 0; i < nn; i++) endingAt[i] = -1;
        var contChild = new int[ns];
        var level = new int[ns];
        var isStart = new bool[ns];   // an axis' first segment
        for (int i = 0; i < ns; i++)
        {
            contChild[i] = -1;
            LSkeletonSegment g = skel.Segments[i];
            int p = g.From >= 0 && g.From < nn ? endingAt[g.From] : -1;
            if (p >= 0 && skel.Segments[p].Depth == g.Depth && contChild[p] < 0) { contChild[p] = i; level[i] = level[p]; }
            else { level[i] = p >= 0 ? level[p] + 1 : 0; isStart[i] = true; }
            if (g.To >= 0 && g.To < nn) endingAt[g.To] = i;
        }
        float H = 1e-3f;
        for (int i = 0; i < nn; i++) H = Mathf.Max(H, P[i].y);
        Vector3 W = Downwind(s);
        float azW = Mathf.Atan2(W.z, W.x);

        var owner = new int[nn];
        for (int lv = 1; lv <= 2; lv++)
        {
            // owner[i] = the level-lv lateral whose subtree holds node i (nodes come parents first; the segment ending at a
            // node is its own segment, its start node is the parent's)
            for (int i = 0; i < nn; i++)
            {
                int par = skel.Nodes[i].Parent;
                owner[i] = par >= 0 && par < i ? owner[par] : -1;
                int e = endingAt[i];
                if (e >= 0 && skel.Segments[e].To == i)
                {
                    if (isStart[e] && level[e] == lv) owner[i] = e;
                    else if (isStart[e] && level[e] < lv) owner[i] = -1;
                }
            }
            var R = new Dictionary<int, Quaternion>();
            for (int e = 0; e < ns; e++)
            {
                if (!isStart[e] || level[e] != lv) continue;
                int a = skel.Segments[e].From, end = e;
                while (contChild[end] >= 0) end = contChild[end];
                Vector3 d = P[skel.Segments[end].To] - P[a];
                float len = d.magnitude;
                if (len < 1e-6f) continue;
                d /= len;
                // level 2 pulls 0.7 x level 1, so twigs keep some of their own spread on a downwind limb
                float w = bias * (0.55f + 0.45f * Mathf.Clamp01(P[a].y / H)) * (lv == 1 ? 1f : LevelTwoPull);
                float hz = Mathf.Sqrt(d.x * d.x + d.z * d.z);
                float az = hz > 1e-4f ? Mathf.Atan2(d.z, d.x) : azW;
                // the target is downwind plus a hashed lee-side spread (+-25 deg), so at bias 1 the crown fans downwind
                // instead of collapsing into one vertical plane
                float spread = LeeSpread * (2f * ((ShrubCore.Hash(seed ^ 0xB1A5u, (uint)e) >> 8) * (1f / 16777216f)) - 1f);
                float dAz = Mathf.Repeat(azW + spread - az + Mathf.PI, 2f * Mathf.PI) - Mathf.PI;   // (-pi, pi]: the shorter way round
                float az2 = az + w * dAz;
                float el2 = Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) * (1f - 0.5f * w);
                var d2 = new Vector3(Mathf.Cos(el2) * Mathf.Cos(az2), Mathf.Sin(el2), Mathf.Cos(el2) * Mathf.Sin(az2));
                R[e] = FromTo(d, d2);
            }
            for (int i = 0; i < nn; i++)
            {
                if (owner[i] < 0 || !R.TryGetValue(owner[i], out Quaternion q)) continue;
                Vector3 a = P[skel.Segments[owner[i]].From];
                P[i] = a + q * (P[i] - a);
                rot[i] = q * rot[i];
            }
        }
    }

    static bool HasCurve(float[] c)
    {
        if (c == null || c.Length < 2) return false;
        for (int i = 1; i < c.Length; i++) if (c[i] != c[0]) return true;   // a constant offset bends nothing
        return false;
    }

    // Warps P (node positions, already fitted) in place. Returns the rotation each node was carried with (for marker
    // orientations), or null when the spline is off or the skeleton has no trunk (P untouched).
    public static Quaternion[] Warp(LSkeleton skel, List<Vector3> P, ShrubBuildSettings s, uint seed)
    {
        int nn = skel.Nodes.Count, ns = skel.Segments.Count;
        if (nn == 0 || ns == 0) return null;

        // -- the trunk chain (ShrubBuild's continuation rule, before any rooting cut) --
        var endingAt = new int[nn];
        for (int i = 0; i < nn; i++) endingAt[i] = -1;
        var contChild = new int[ns];
        int root = -1;
        for (int i = 0; i < ns; i++)
        {
            contChild[i] = -1;
            LSkeletonSegment g = skel.Segments[i];
            int p = g.From >= 0 && g.From < nn ? endingAt[g.From] : -1;
            if (p >= 0 && skel.Segments[p].Depth == g.Depth && contChild[p] < 0) contChild[p] = i;
            if (p < 0 && root < 0) root = i;
            if (g.To >= 0 && g.To < nn) endingAt[g.To] = i;
        }
        if (root < 0) return null;
        var trunkSeg = new List<int>();
        for (int i = root; i >= 0; i = contChild[i]) trunkSeg.Add(i);
        int K = trunkSeg.Count;
        var trunkNode = new int[K + 1];
        trunkNode[0] = skel.Segments[root].From;
        for (int k = 0; k < K; k++) trunkNode[k + 1] = skel.Segments[trunkSeg[k]].To;
        var arc = new float[K + 1];
        for (int k = 0; k < K; k++) arc[k + 1] = arc[k] + (P[trunkNode[k + 1]] - P[trunkNode[k]]).magnitude;
        float L = arc[K];
        if (L < 1e-5f) return null;

        // -- per-seed jitter, lean --
        var rng = new LRandom(seed, 0x5B1E0000u);
        Irregular irr = MakeIrregular(s, seed);
        float j = Mathf.Clamp01(s.trunkCurveJitter);
        float scale = 1f + j * (2f * rng.NextFloat() - 1f);
        float phi = j * (2f * rng.NextFloat() - 1f) * Mathf.PI;
        float cphi = Mathf.Cos(phi), sphi = Mathf.Sin(phi);
        Vector3 leanAxis = Vector3.Cross(Vector3.up, new Vector3(cphi, 0f, sphi)).normalized;   // toward +X turned by the jitter

        // -- trunk segment rotations, re-chained trunk --
        // the base ramp ends at max(BaseRamp, the end of the RampInternodes-th trunk internode): spread over several joints,
        // never one elbow
        float rampEnd = Mathf.Max(BaseRamp, arc[Mathf.Min(K, RampInternodes)] / L);
        var R = new Quaternion[K];
        for (int k = 0; k < K; k++)
        {
            // every segment at its middle: the curves start at zero slope and the lean / coil ramp in, so the root collar
            // stands near upright without an elbow at node 1
            float h = 0.5f * (arc[k] + arc[k + 1]) / L;
            R[k] = FromTo(Vector3.up, Direction(s, h, rampEnd, scale, cphi, sphi, leanAxis, irr));
        }
        var Q = new Vector3[nn];
        var rot = new Quaternion[nn];
        var anchor = new int[nn];
        for (int i = 0; i < nn; i++) anchor[i] = -1;
        for (int k = 0; k <= K; k++) anchor[trunkNode[k]] = k;
        Q[trunkNode[0]] = P[trunkNode[0]];
        rot[trunkNode[0]] = R[0];
        for (int k = 0; k < K; k++)
        {
            Q[trunkNode[k + 1]] = Q[trunkNode[k]] + R[k] * (P[trunkNode[k + 1]] - P[trunkNode[k]]);
            rot[trunkNode[k + 1]] = R[k];
        }

        // -- everything else rigid with the trunk segment it hangs off (nodes come parents first) --
        var isTrunk = new bool[nn];
        for (int k = 0; k <= K; k++) isTrunk[trunkNode[k]] = true;
        for (int i = 0; i < nn; i++)
        {
            if (isTrunk[i]) continue;
            // the turtle adds nodes parents first (LSkeletonNode.Parent < its index, -1 for a detached run's start); a node
            // breaking that would silently ride on the base (anchor 0)
            int par = skel.Nodes[i].Parent;
            if (par >= i) Debug.Assert(false, "ShrubSpline: skeleton node " + i + " has parent " + par + " (parents must come first)");
            int a = par >= 0 && par < i && anchor[par] >= 0 ? anchor[par] : 0;
            anchor[i] = a;
            Quaternion r = a >= 1 ? R[a - 1] : R[0];
            int tn = trunkNode[a];
            Q[i] = Q[tn] + r * (P[i] - P[tn]);
            rot[i] = r;
        }
        for (int i = 0; i < nn; i++) P[i] = Q[i];
        return rot;
    }

    // The world centreline direction at h: the design tangent with the lean. The lean and the coil (whose slope is not 0
    // at the base) ramp in over the first rampEnd of the trunk (smoothstep), the curves need no ramp (their Catmull-Rom
    // starts at zero slope, and ramping them would lose offset: the S apex would no longer return over the base). So the root
    // collar stands near upright: the sunk start ring and the root flare stay in the ground and the sweep's seam reference
    // stays in its vertical branch. The total tilt is clamped to MaxTiltDeg.
    internal static Vector3 Direction(ShrubBuildSettings s, float h, float rampEnd, float scale, float cphi, float sphi, Vector3 leanAxis,
                                      in Irregular irr = default)
    {
        float x = Mathf.Clamp01(h / rampEnd), ramp = x * x * (3f - 2f * x);
        Vector3 T = Tangent(s, h, scale, ramp, cphi, sphi, irr);
        if (s.trunkLeanDeg != 0f) T = AxisAngle(leanAxis, s.trunkLeanDeg * ramp * Mathf.Deg2Rad) * T;
        float cosMax = Mathf.Cos(MaxTiltDeg * Mathf.Deg2Rad);
        if (T.y < cosMax)
        {
            var hz = new Vector3(T.x, 0f, T.z);
            float m = hz.magnitude;
            hz = m > 1e-6f ? hz / m : Vector3.right;
            T = hz * Mathf.Sin(MaxTiltDeg * Mathf.Deg2Rad) + Vector3.up * cosMax;
        }
        return T;
    }

    // The unit centreline direction at h (before the lean and the base ramp).
    internal static Vector3 Tangent(ShrubBuildSettings s, float h, float scale, float coilRamp, float cphi, float sphi, in Irregular irr = default)
    {
        Vector2 d = Slope(s, h, coilRamp, irr) * scale;
        d = new Vector2(cphi * d.x - sphi * d.y, sphi * d.x + cphi * d.y);
        float m = d.magnitude;
        if (m > MaxSlope) { d *= MaxSlope / m; m = MaxSlope; }
        return new Vector3(d.x, Mathf.Sqrt(Mathf.Max(0f, 1f - m * m)), d.y);
    }

    // dO/dh of the designed offset, unjittered.
    internal static Vector2 Slope(ShrubBuildSettings s, float h, float coilRamp = 1f, in Irregular irr = default)
    {
        var d = new Vector2(CatmullRomSlope(s.trunkCurveX, h), CatmullRomSlope(s.trunkCurveZ, h));
        if (s.trunkCoilTurns != 0f && s.trunkCoilRadius != 0f)
        {
            float w = 2f * Mathf.PI * s.trunkCoilTurns;
            if (irr.coilVar > 0f)
            {
                // uneven coil (Task 7c): the angle is the integral of a swinging rate, the radius swings too
                float th = w * CoilAngleShare(irr, h);
                d += coilRamp * s.trunkCoilRadius * CoilRadius(irr, h) * w * CoilRate(irr, h) * new Vector2(-Mathf.Sin(th), Mathf.Cos(th));
            }
            else
            {
                float th = w * h;
                d += coilRamp * s.trunkCoilRadius * w * new Vector2(-Mathf.Sin(th), Mathf.Cos(th));
            }
        }
        if (irr.bumps != null)
            foreach (Vector4 b in irr.bumps)
            {
                float u = (h - b.x) / b.y;
                float g = Mathf.Exp(-u * u) * coilRamp;   // ramped in with the coil: the root collar stays upright
                d += g * new Vector2(b.z, b.w);
            }
        return d;
    }

    // The designed offset O(h), unjittered (for tests and plots; the warp only uses its slope).
    internal static Vector2 Offset(ShrubBuildSettings s, float h)
    {
        var o = new Vector2(CatmullRom(s.trunkCurveX, h), CatmullRom(s.trunkCurveZ, h));
        if (s.trunkCoilTurns != 0f && s.trunkCoilRadius != 0f)
        {
            float th = 2f * Mathf.PI * s.trunkCoilTurns * h;
            o += s.trunkCoilRadius * new Vector2(Mathf.Cos(th) - 1f, Mathf.Sin(th));
        }
        return o;
    }

    // Uniform Catmull-Rom through c[0..n-1] at h = i / (n - 1), clamped ends: zero slope at the base and the top
    // (c[-1] = c[1], c[n] = c[n-2]), so the curve starts upright and ends without a reflected kink.
    static void Span(float[] c, float h, out float p0, out float p1, out float p2, out float p3, out float t, out float n1)
    {
        int n = c.Length;
        n1 = n - 1;
        float x = Mathf.Clamp01(h) * n1;
        int i = Mathf.Min(n - 2, (int)x);
        t = x - i;
        p1 = c[i]; p2 = c[i + 1];
        p0 = i > 0 ? c[i - 1] : p2;
        p3 = i + 2 < n ? c[i + 2] : p1;
    }

    static float CatmullRom(float[] c, float h)
    {
        if (c == null || c.Length == 0) return 0f;
        if (c.Length == 1) return c[0];
        Span(c, h, out float p0, out float p1, out float p2, out float p3, out float t, out _);
        return 0.5f * (2f * p1 + (p2 - p0) * t + (2f * p0 - 5f * p1 + 4f * p2 - p3) * t * t + (3f * p1 - p0 - 3f * p2 + p3) * t * t * t);
    }

    static float CatmullRomSlope(float[] c, float h)
    {
        if (c == null || c.Length < 2) return 0f;
        Span(c, h, out float p0, out float p1, out float p2, out float p3, out float t, out float n1);
        return 0.5f * ((p2 - p0) + 2f * (2f * p0 - 5f * p1 + 4f * p2 - p3) * t + 3f * (3f * p1 - p0 - 3f * p2 + p3) * t * t) * n1;
    }

    static Quaternion AxisAngle(Vector3 axis, float rad)
    {
        float sh = Mathf.Sin(0.5f * rad);
        return new Quaternion(axis.x * sh, axis.y * sh, axis.z * sh, Mathf.Cos(0.5f * rad));
    }

    // the shortest rotation taking unit a to unit b
    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        float d = Vector3.Dot(a, b);
        if (d > 1f - 1e-7f) return Quaternion.identity;
        if (d < -1f + 1e-7f)
        {
            Vector3 ax = Vector3.Cross(a, Vector3.right);
            if (ax.sqrMagnitude < 1e-8f) ax = Vector3.Cross(a, Vector3.forward);
            return AxisAngle(ax.normalized, Mathf.PI);
        }
        Vector3 c = Vector3.Cross(a, b);
        var q = new Quaternion(c.x, c.y, c.z, 1f + d);
        float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        return new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
    }
}
