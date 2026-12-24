using System.Collections.Generic;
using LSystems;
using UnityEngine;

// The olive braid (GPU trees plan 2026-12-23, Task 13, look round 2): 2-4 trunk strands wound round ONE shared wandering
// axis. The grammar emits each strand as its own root stem: a marker U(j, m, turns, R, k, psi, hand) on the strand's root
// node, then k straight vertical F's (the placeholder), then whatever grows on (the scaffold limb it peels into, roots at
// its foot). This skeleton pass moves the placeholder nodes onto the braid and carries everything hanging off a strand
// node rigidly with it (as ShrubSpline.Warp does for the trunk), so the build sees an ordinary skeleton:
//   axis(h)    = base + lean x h + an S-bend (one shared per tree: braidLeanDeg, braidSBend, from the seed)
//   strand(h)  = axis(h) + R(h) (cos t, 0, sin t),  t = phase_j + hand 2 pi turns_j h / H,
//   R(h)       = R0 (1 + braidGap smoothstep(0.45, 1, h / H)) (1 + braidRadiusWander sin(...)): the cords open up the braid
// The limb above the placeholder is turned about the vertical so it leaves OUTWARD from the braid at the strand's angle,
// then tilted with the strand's top tangent. Strands are separate tubes that overlap only partly (R0 from the grammar):
// intersecting cylinders meet in a crisp curve (no coplanar faces, so no z-fighting); the grooves stay open and dark.
// Look round 4 (bundles; braidPart / braidBundle, both 0 = round 3): the marker's 8th parameter nb (2-3) groups the strands
// into nb bundles of consecutive j (bundle = floor((j - 1) nb / m), as olive.lsys picks each bundle's lead). Over the
// window braidPartHeight (a share of the braid) the bundles move radially apart by braidPart x R0: a hole right through
// the trunk between them (nb 2 a slot, nb 3 a three-sided hole), closing above it; from the window up each bundle's
// strands draw together (braidBundle: their spread round the bundle's centre shrinks by up to that share) into one rope,
// and over the top 18 % the bundles part again so each lead peels off outward at its bundle's angle as one scaffold.
// Off (braid knob off, no U marker, or ShrubBuild.TrunkSplineEnabled false): nothing changes.
public static class ShrubBraid
{
    public const char StrandSymbol = 'U';

    // only species with ShrubBuildSettings.braid on (the olive): other grammars (the pines) use U as a production symbol
    public static bool Active(LSkeleton skel, ShrubBuildSettings s)
    {
        if (s == null || !s.braid) return false;
        foreach (LSkeletonMarker m in skel.Markers) if (m.Symbol == StrandSymbol) return true;
        return false;
    }

    struct Strand
    {
        public int root, j, m, k, nb, bundle; public float turns, r0, psi, hand; public int[] chain;
        public float phase, wanderPhase, y0, hTop;
    }

    // P: the fitted node positions (moved in place); rot: the rotation each node was carried with (created or composed)
    public static void Apply(LSkeleton skel, List<Vector3> P, ShrubBuildSettings s, uint seed, float fit, ref Quaternion[] rot)
    {
        int nn = skel.Nodes.Count;
        var strands = new List<Strand>();
        // children by continuation (same bracket depth): the placeholder chain
        var child = new int[nn];
        for (int i = 0; i < nn; i++) child[i] = -1;
        for (int i = 0; i < nn; i++)
        {
            int p = skel.Nodes[i].Parent;
            if (p >= 0 && p < nn && skel.Nodes[p].Depth == skel.Nodes[i].Depth && child[p] < 0) child[p] = i;
        }
        foreach (LSkeletonMarker mk in skel.Markers)
        {
            if (mk.Symbol != StrandSymbol || mk.Node < 0 || mk.Node >= nn) continue;
            var st = new Strand
            {
                root = mk.Node, j = (int)skel.GetMarkerParam(mk, 0), m = Mathf.Max(1, (int)skel.GetMarkerParam(mk, 1, 1f)),
                turns = skel.GetMarkerParam(mk, 2), r0 = skel.GetMarkerParam(mk, 3) * fit, k = (int)skel.GetMarkerParam(mk, 4),
                psi = skel.GetMarkerParam(mk, 5), hand = skel.GetMarkerParam(mk, 6, 1f) < 0f ? -1f : 1f,
                nb = Mathf.Max(0, (int)skel.GetMarkerParam(mk, 7, 0f)),
            };
            st.bundle = st.nb >= 2 ? Mathf.FloorToInt((st.j - 1) * (float)st.nb / st.m + 1e-4f) : 0;
            // the marker sits after the strand's first step: start the chain at the run's root (the strand's foot)
            int pr = skel.Nodes[st.root].Parent;
            if (pr >= 0 && pr < nn && skel.Nodes[pr].Parent < 0) st.root = pr;
            var ch = new List<int> { st.root };
            for (int c = child[st.root]; c >= 0 && ch.Count <= st.k; c = child[c]) ch.Add(c);
            st.chain = ch.ToArray();
            st.phase = st.j * 2f * Mathf.PI / st.m + st.psi;
            st.wanderPhase = st.j * 1.7f + st.psi * 0.37f;
            if (st.chain.Length >= 2)
            {
                st.y0 = P[st.chain[0]].y;
                st.hTop = Mathf.Max(0.05f, P[st.chain[st.chain.Length - 1]].y - st.y0);
                strands.Add(st);
            }
        }
        if (strands.Count == 0) return;

        // one axis per tree: lean + S-bend, directions and phase from the seed and the strands' shared psi
        var rng = new LRandom(seed ^ (uint)(strands[0].psi * 1000f), 0x0B2A1D00u);
        float leanDir = rng.Range(0f, 2f * Mathf.PI), bendDir = leanDir + rng.Range(1.0f, 2.1f);
        float lean = Mathf.Tan(s.braidLeanDeg * rng.Range(0.35f, 1f) * Mathf.Deg2Rad);
        float bend = s.braidSBend * rng.Range(0.65f, 1.15f), bendPhase = rng.Range(0.6f, 1.4f);
        Vector3 L = new Vector3(Mathf.Cos(leanDir), 0f, Mathf.Sin(leanDir)), Bd = new Vector3(Mathf.Cos(bendDir), 0f, Mathf.Sin(bendDir));
        float H = 0f;
        foreach (Strand st in strands) H = Mathf.Max(H, P[st.chain[st.chain.Length - 1]].y - P[st.chain[0]].y);
        H = Mathf.Max(H, 0.1f);
        Vector3 basePos = Vector3.zero;
        foreach (Strand st in strands) basePos += P[st.root];
        basePos /= strands.Count;
        basePos.y = 0f;

        Vector3 Axis(float h)
        {
            float u = h / H;
            // the S: a sine over ~1.25 of a half period, starting with zero offset (the foot stays over the base)
            float sb = Mathf.Sin(Mathf.PI * 1.25f * u * bendPhase) * bend * Mathf.Min(1f, u * 4f);
            return basePos + new Vector3(0f, h, 0f) + L * (lean * h * Mathf.SmoothStep(0f, 1f, Mathf.Min(1f, u * 2f))) + Bd * sb;
        }

        var Q = new Vector3[nn];
        var R = new Quaternion[nn];
        var anchored = new bool[nn];
        for (int i = 0; i < nn; i++) { Q[i] = P[i]; R[i] = Quaternion.identity; }
        var isChain = new bool[nn];
        var topYaw = new Dictionary<int, Quaternion>();
        bool bundled = s.braidPart > 0f || s.braidBundle > 0f;
        float u0 = Mathf.Min(s.braidPartHeight.x, s.braidPartHeight.y), u1 = Mathf.Max(s.braidPartHeight.x, s.braidPartHeight.y);

        // a strand's round-3 place at height h (above its foot): the helix round the axis, opening up the braid, the
        // rope avoidance; with bundles on, the round-3 window bump at 50 % gives way to the bundles' parting
        Vector3 Base(in Strand st, float h)
        {
            float t = st.phase + st.hand * 2f * Mathf.PI * st.turns * h / H;
            // the cords open from 30 % of the braid up, with an extra window round 50 % (the hole through the trunk)
            float open = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((h / st.hTop - 0.3f) / 0.4f));
            float u01 = h / st.hTop - 0.5f;
            if (!(bundled && st.nb >= 2)) open += 0.8f * Mathf.Exp(-u01 * u01 / 0.02f);
            float r = st.r0 * (1f + s.braidGap * open) * (1f + s.braidRadiusWander * Mathf.Sin(h * 2.3f + st.wanderPhase));
            // strand-to-strand avoidance (rope): where two cords' angles cross, the higher-j cord rides over
            // (pushed out) and the other ducks under (pulled in), so they wrap round each other instead of
            // passing through; analytic per height, so no iteration and fully deterministic
            float dmin = Mathf.PI / st.m;
            foreach (Strand o in strands)
            {
                if (o.root == st.root) continue;
                float to = o.phase + o.hand * 2f * Mathf.PI * o.turns * h / H;
                float d = Mathf.Abs(Mathf.Repeat(t - to + Mathf.PI, 2f * Mathf.PI) - Mathf.PI);
                if (d >= dmin) continue;
                float w = 1f - d / dmin; w *= w;
                r += (st.j > o.j ? 0.55f : -0.3f) * st.r0 * w;
            }
            r = Mathf.Max(r, 0.15f * st.r0);
            return Axis(h) + new Vector3(Mathf.Cos(t), 0f, Mathf.Sin(t)) * r;
        }

        // the bundle's centre at height h and its outward direction (horizontal, from the axis)
        Vector3 BundleCentre(in Strand st, float h, out Vector3 dir)
        {
            Vector3 c = Vector3.zero; int cnt = 0;
            foreach (Strand o in strands) if (o.bundle == st.bundle) { c += Base(o, h); cnt++; }
            c /= Mathf.Max(1, cnt);
            Vector3 d = c - Axis(h); d.y = 0f;
            if (d.sqrMagnitude < 1e-10f) { float t = st.phase + st.hand * 2f * Mathf.PI * st.turns * h / H; d = new Vector3(Mathf.Cos(t), 0f, Mathf.Sin(t)); }
            dir = d.normalized;
            return c;
        }

        // the strand's place with the bundles (round 4): parted at the window, drawn together above it, parting at the top
        Vector3 Place(in Strand st, float h)
        {
            Vector3 p = Base(st, h);
            if (!bundled || st.nb < 2) return p;
            Vector3 c = BundleCentre(st, h, out Vector3 dir);
            float u = h / H;
            float win = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((u - (u0 - 0.12f)) / 0.12f)) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((u - u1) / 0.12f)));
            float top = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((u - 0.82f) / 0.18f));
            float apart = s.braidPart * st.r0 * (win + 0.6f * top);
            float tight = Mathf.Clamp01(s.braidBundle) * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((u - (u0 - 0.2f)) / 0.2f));
            return c + dir * apart + (p - c) * (1f - tight);
        }

        foreach (Strand st in strands)
        {
            float phase = st.phase;
            int n = st.chain.Length;
            float y0 = st.y0, hTop = st.hTop;
            for (int c = 0; c < n; c++)
            {
                int node = st.chain[c];
                Q[node] = Place(st, P[node].y - y0);
                isChain[node] = true; anchored[node] = true;
            }
            // each chain node carries what hangs off it with the rotation from vertical to the strand's tangent there
            for (int c = 0; c < n; c++)
            {
                int a = st.chain[Mathf.Max(0, c - 1)], b = st.chain[Mathf.Min(n - 1, c + 1)];
                Vector3 tan = Q[b] - Q[a];
                R[st.chain[c]] = tan.sqrMagnitude > 1e-10f ? FromTo(Vector3.up, tan.normalized) : Quaternion.identity;
            }
            // the top: the peel. Turn the limb about the vertical so it leaves outward at the strand's angle
            int top = st.chain[n - 1];
            float tTop = phase + st.hand * 2f * Mathf.PI * st.turns * hTop / H;
            Vector3 outDir = new Vector3(Mathf.Cos(tTop), 0f, Mathf.Sin(tTop));
            if (bundled && st.nb >= 2) BundleCentre(st, hTop, out outDir);   // round 4: the bundle's scaffold leaves at its angle
            Vector3 limb = Vector3.zero;
            for (int i = top + 1; i < nn; i++)
                if (skel.Nodes[i].Parent == top) { limb = P[i] - P[top]; break; }
            limb.y = 0f;
            Quaternion yaw = Quaternion.identity;
            if (limb.sqrMagnitude > 1e-10f)
            {
                float d = Mathf.Atan2(limb.z, limb.x) - Mathf.Atan2(outDir.z, outDir.x);   // rotate the limb's azimuth onto outDir
                yaw = AxisAngle(Vector3.up, d);
            }
            topYaw[top] = yaw;
        }
        // everything else rigid with the chain node (or carried node) it hangs off; nodes come parents first
        var anchor = new int[nn];
        for (int i = 0; i < nn; i++) anchor[i] = isChain[i] ? i : -1;
        for (int i = 0; i < nn; i++)
        {
            if (isChain[i]) continue;
            int par = skel.Nodes[i].Parent;
            int a = par >= 0 && par < i ? anchor[par] : -1;
            anchor[i] = a;
            if (a < 0) continue;
            // carried subtrees keep the grammar's heading: roots and side shoots only translate (the strand's
            // helix tangent leans up to ~45 deg and would tip roots out of the ground); the peel limb takes the
            // outward yaw and a third of the tangent's lean, so the crown stays up
            Quaternion r = Quaternion.identity;
            if (topYaw.TryGetValue(a, out Quaternion yaw)) r = Part(R[a], 0.33f) * yaw;
            Q[i] = Q[a] + r * (P[i] - P[a]);
            R[i] = r;
        }
        if (rot == null) { rot = new Quaternion[nn]; for (int i = 0; i < nn; i++) rot[i] = Quaternion.identity; }
        for (int i = 0; i < nn; i++)
        {
            if (anchor[i] < 0) continue;
            P[i] = Q[i];
            rot[i] = R[i] * rot[i];
        }
    }

    // a fraction of a rotation (nlerp from identity; plain math so it runs outside the Editor too)
    static Quaternion Part(Quaternion q, float f)
    {
        if (q.w < 0f) { q.x = -q.x; q.y = -q.y; q.z = -q.z; q.w = -q.w; }
        float x = q.x * f, y = q.y * f, z = q.z * f, w = 1f + (q.w - 1f) * f;
        float m = Mathf.Sqrt(x * x + y * y + z * z + w * w);
        return new Quaternion(x / m, y / m, z / m, w / m);
    }

    static Quaternion AxisAngle(Vector3 axis, float rad)
    {
        float sh = Mathf.Sin(0.5f * rad);
        return new Quaternion(axis.x * sh, axis.y * sh, axis.z * sh, Mathf.Cos(0.5f * rad));
    }

    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        float d = Vector3.Dot(a, b);
        if (d > 1f - 1e-7f) return Quaternion.identity;
        Vector3 c = Vector3.Cross(a, b);
        var q = new Quaternion(c.x, c.y, c.z, 1f + d);
        float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
        return new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m);
    }
}
