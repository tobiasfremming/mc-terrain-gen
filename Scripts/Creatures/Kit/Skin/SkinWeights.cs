// Creature kit (Vesper skin, task 2): SkinWeights - the four-bone skin and the surface coordinates of an ImplicitSkin mesh.
//
// Weights come from the primitives' own bones, never from a guess by distance to the nearest bone:
//   - each primitive near the vertex holds its bones as the field placed them: a segment / cone blends its two end bones by
//     the vertex's place along its axis (t: boneA 1 - t, boneB t; a rigid one is all boneA); an ellipsoid (a muscle mass)
//     is rigid to its bone
//   - the primitives are mixed by how much each shapes the surface there, the same measure the field's smooth union uses:
//     c_i = (1 - D_i / k_i)^2 for D_i < k_i, where D_i = |shape_i(x)| - min_j |shape_j(x)| (how far the primitive's own
//     surface lies behind the nearest one) and k_i its blend with the dominant primitive: across two parts the larger of
//     the two parts' blend radii (the fillet: a bat-webbed shoulder spreads the arm's bones into the chest as far as the
//     surface is filleted), inside one part (or a crease, blend 0) MinSmoothCells cells (a joint of rigid limb cones turns
//     over a few cells instead of a one-triangle step)
//   - per bone sums, the heaviest four kept, normalised to 1 (sorted heaviest first)
// The shader's four-bone path (CreatureSkin.hlsl with _CREATURE_FOUR_BONES): uv2 = (bone0, bone1, w0 / (w0 + w1),
// w1 / (w0 + w1)), uv3 = (bone2, bone3, w2, w3) - the octopus web's encoding (Encode).
//
// SkinSpine: uv0 from the real spine polyline (the bind rest joints, per-joint spacing and all - never spacing x j):
//   uv0.x = the head cap + the arc length to the vertex's nearest point on the polyline (before joint 0 along the head's
//           direction, past the last joint along the tail's: the head cap and the tail tip), rest metres
//   uv0.y = the angle round the spine in its section normalised by the section's own half width x half height (so a tall
//           thin tail ribbon spreads its flank over the angles instead of crowding it at +-90 deg), 0 at the belly, / 2 pi
//           (the belly is the seam, as on the legacy rings; the emitter duplicates the vertices of triangles across it)
//   dorsal = the vertex normal's component along the spine's up there (-1 belly .. 1 back), continuous over the limbs too.
// Build-time only (the scratch is static: main thread); nothing here runs per frame.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace CreatureKit
{
    public static class SkinWeights
    {
        // inside one part, or a crease: the primitives' bones cross over this many mesh cells
        public const float MinSmoothCells = 2f;

        static int[] sBones = new int[32];
        static float[] sW = new float[32];
        static float[] sAbs = new float[256];
        static int[] sCand = new int[256];

        // The weights of vertex v of m (meshed from f): up to four distinct bones, heaviest first; unused slots repeat bone 0
        // with weight 0. The weights are >= 0 and sum to 1.
        // fadedBlends (opt-in, a star-bound ImplicitSkin): across parts each primitive's blend as faded at the vertex (Faded);
        // noJointHelpers (opt-in, a dual-quaternion one): no weight handed to the half-rotation helpers (DQS keeps the volume)
        // A limb's bone primitive (a round cone, or opt-in a profiled segment: ImplicitSkin's limb profiles), and its widest
        // radius (a round cone's: its larger end's, as before)
        // (a limb's or a chain's cross-sections, opt-in: a PolarSegment that is not the spine's, its widest ring radius)
        static bool Bone(in SkinPrim p) => p.Shape == SkinPrim.RoundCone || ((p.Shape == SkinPrim.ProfiledSegment || p.Shape == SkinPrim.PolarSegment) && !p.spine);
        static float BoneRadius(in SkinPrim p)
        {
            float r = Mathf.Max(p.ra, p.rb);
            if (p.Shape == SkinPrim.PolarSegment && p.polar != null) for (int i = 0; i < p.polar.Length; i++) r = Mathf.Max(r, p.polar[i]);
            if (p.Shape == SkinPrim.ProfiledSegment)
                r = Mathf.Max(r, Mathf.Max(Mathf.Max(p.ha, p.hb), Mathf.Max(Mathf.Max(Mathf.Max(p.midW.x, p.midW.y), p.midW.z), Mathf.Max(Mathf.Max(p.midH.x, p.midH.y), p.midH.z))));
            return r;
        }

        public static void Compute(SkinMesh m, SkinField f, int v, out Vector4 bones, out Vector4 w, SkinHelpers helpers = null, bool fadedBlends = false, bool noJointHelpers = false)
        {
            Vector3 x = m.Pos[v];
            int count = f.Count;
            if (sAbs.Length < count) sAbs = new float[count * 2];
            float dmin = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                float s = Math.Abs(f.ShapeCapped(i, x));   // (a partitioned sweep's pieces capped: as without partitions)
                sAbs[i] = s;
                if (s < dmin) dmin = s;
            }
            int dom = m.dominantPrim != null && v < m.dominantPrim.Length ? m.dominantPrim[v] : -1;
            float kMin = MinSmoothCells * Mathf.Max(1e-4f, m.Cell);
            SkinPrim pd = dom >= 0 ? f[dom] : default;
            // the candidates: primitives whose surface lies within the widest blend (or kMin) of the nearest
            float kMax = kMin;
            for (int i = 0; i < count; i++) if (f[i].blend > kMax) kMax = f[i].blend;
            if (sCand.Length < count) sCand = new int[count * 2];
            int nc = 0;
            for (int i = 0; i < count; i++) if (sAbs[i] - dmin < kMax) sCand[nc++] = i;
            int n = 0;
            for (int a = 0; a < nc; a++)
            {
                int i = sCand[a];
                SkinPrim q = f[i];
                float d = sAbs[i] - dmin;
                // the fillet radius this primitive mixes over: against another part's primitive the wider of the two
                // blends (the field's smooth union: the bat-webbed shoulder), faded out as that primitive's surface falls
                // behind the nearest (continuous: a max of continuous terms); inside its own part (the bones of one limb,
                // one chain, the spine) kMin - a joint turns over a few cells, like a ball knee
                float k = kMin;
                for (int b = 0; b < nc; b++)
                {
                    int j = sCand[b];
                    SkinPrim r = f[j];
                    float kij;
                    if (r.part != q.part) kij = fadedBlends ? Mathf.Max(Faded(q, x), Faded(r, x)) : Mathf.Max(q.blend, r.blend);
                    // inside a part, two round cones (a limb's bones at a joint, a chain's segments and webs): over the limb's
                    // own radius - a joint's crease turns over about one radius, the usual reach of a joint's weights
                    else if (Bone(q) && Bone(r) && j != i) kij = Mathf.Max(BoneRadius(q), BoneRadius(r));
                    else continue;
                    if (!(kij > k)) continue;
                    float g = 1f - (sAbs[j] - dmin) / kij;
                    if (g > 0f && kij * g > k) k = kij * g;
                }
                if (!(d < k)) continue;
                float c = 1f - d / k;
                c *= c;
                float t = 0f;
                if (q.boneA != q.boneB && q.Shape != SkinPrim.Ellipsoid)
                {
                    Vector3 ab = q.b - q.a;
                    float l2 = ab.sqrMagnitude;
                    t = l2 > 1e-12f ? Mathf.Clamp01(Vector3.Dot(x - q.a, ab) / l2) : 0f;
                    if (q.tRange) t = q.tA + (q.tB - q.tA) * t;   // (opt-in) a piece of a longer segment
                }
                n = Accumulate(n, q.boneA, c * (1f - t));
                if (t > 0f) n = Accumulate(n, q.boneB, c * t);
            }
            if (n == 0)
            {
                // no primitive near (cannot happen on a mesh of f): rigid to the dominant one's bone, else bone 0
                int b = dom >= 0 ? pd.boneA : 0;
                bones = new Vector4(b, b, b, b); w = new Vector4(1f, 0f, 0f, 0f);
                return;
            }
            // the half-rotation helpers (SkinHelpers): the part of the weight a vertex shares between a girdle (the spine) and
            // a limb root, min(root, spine), goes to that limb's helper from both sides - a 50/50 armpit vertex rides the
            // helper alone; a vertex on one side only keeps its weights (continuous: min of continuous sums)
            if (helpers != null && !noJointHelpers)
                for (int h = 0; h < helpers.Count; h++)
                {
                    int ri = -1;
                    float wb = 0f;
                    for (int i = 0; i < n; i++) { if (sBones[i] == helpers.Root(h)) ri = i; else if (helpers.Parent(h, sBones[i])) wb += sW[i]; }
                    if (ri < 0 || !(wb > 0f)) continue;
                    float t = Mathf.Min(sW[ri], wb);
                    sW[ri] -= t;
                    float keepBody = (wb - t) / wb;
                    for (int i = 0; i < n; i++) if (helpers.Parent(h, sBones[i])) sW[i] *= keepBody;
                    n = Accumulate(n, helpers.First + h, 2f * t);
                }
            // the heaviest four (selection: n is small), then less the fifth's weight: a bone leaving the four does so at
            // weight 0, so the weights stay continuous where the fourth and the fifth swap (truncating alone jumps there)
            for (int i = 0; i < n && i < 5; i++)
                for (int j = i + 1; j < n; j++)
                    if (sW[j] > sW[i]) { float tw = sW[i]; sW[i] = sW[j]; sW[j] = tw; int tb = sBones[i]; sBones[i] = sBones[j]; sBones[j] = tb; }
            int keep = Math.Min(4, n);
            if (n > 4) { float fifth = sW[4]; for (int i = 0; i < 4; i++) sW[i] -= fifth; while (keep > 1 && !(sW[keep - 1] > 0f)) keep--; }
            float sum = 0f;
            for (int i = 0; i < keep; i++) sum += sW[i];
            float inv = 1f / sum;
            int b0 = sBones[0];
            bones = new Vector4(b0, keep > 1 ? sBones[1] : b0, keep > 2 ? sBones[2] : b0, keep > 3 ? sBones[3] : b0);
            w = new Vector4(sW[0] * inv, keep > 1 ? sW[1] * inv : 0f, keep > 2 ? sW[2] * inv : 0f, keep > 3 ? sW[3] * inv : 0f);
            // exactly 1: the rounding into the heaviest
            w.x = 1f - (w.y + w.z + w.w);
        }

        // (opt-in, ImplicitSkin.starBind / dualQuaternion) a primitive's blend at x as the field fades it (SkinPrim.fadeAt /
        // fadeReach, SkinField.Eval's smoothstep): the weights cross between two parts only as far as their surfaces fillet
        // there - a limb fused with the body at its socket only shares no bones with the flank beyond it
        static float Faded(in SkinPrim q, Vector3 x)
        {
            float k = Mathf.Max(0f, q.blend);
            if (!(q.fadeReach > 0f) || !(k > 0f)) return k;
            float u = (x - q.fadeAt).magnitude / q.fadeReach;
            return u >= 1f ? 0f : k * (1f - u * u * (3f - 2f * u));
        }

        static int Accumulate(int n, int bone, float wt)
        {
            if (!(wt > 0f)) return n;
            for (int i = 0; i < n; i++) if (sBones[i] == bone) { sW[i] += wt; return n; }
            if (n == sBones.Length) { Array.Resize(ref sBones, n * 2); Array.Resize(ref sW, n * 2); }
            sBones[n] = bone; sW[n] = wt;
            return n + 1;
        }

        // The shader's encoding (the octopus web's): uv2 = the heaviest two normalised, uv3 = the other two with their weights.
        public static void Encode(Vector4 bones, Vector4 w, out Vector4 skin, out Vector4 extra)
        {
            float top = w.x + w.y;
            skin = new Vector4(bones.x, w.y > 0f ? bones.y : bones.x, w.x / top, w.y / top);
            extra = new Vector4(w.z > 0f ? bones.z : bones.x, w.w > 0f ? bones.w : bones.x, w.z, w.w);
        }
    }

    // The bind's spine polyline: the surface coordinates of an ImplicitSkin vertex (see SkinWeights' header).
    public sealed class SkinSpine
    {
        readonly Vector3[] J;
        readonly Vector3[] up;
        readonly float[] arc, hw, hh;
        readonly float cap;
        readonly int n;

        public int Joints => n;
        public float Cap => cap;
        // uv0.x at joint j
        public float ArcAt(int j) => cap + arc[Mathf.Clamp(j, 0, n - 1)];
        public Vector3 Joint(int j) => J[j];
        public Vector3 Up(int j) => up[j];
        public float HalfHeight(int j) => hh[j];

        // joints: the bind rest's spine joints (head first); rotations: their frames; hw / hh: the section's half axes per
        // joint (ImplicitSkin's spine ellipse); cap: the head cap's length (uv0.x at joint 0).
        public SkinSpine(Vector3[] joints, Quaternion[] rotations, float[] halfWidth, float[] halfHeight, int count, float headCap)
        {
            n = Mathf.Max(1, count);
            J = new Vector3[n]; up = new Vector3[n]; arc = new float[n]; hw = new float[n]; hh = new float[n];
            for (int j = 0; j < n; j++)
            {
                J[j] = joints[j];
                up[j] = rotations[j] * Vector3.up;
                hw[j] = Mathf.Max(PartMeshEmitter.MinRadius, halfWidth[j]);
                hh[j] = Mathf.Max(PartMeshEmitter.MinRadius, halfHeight[j]);
                if (j > 0) arc[j] = arc[j - 1] + (J[j] - J[j - 1]).magnitude;
            }
            cap = Mathf.Max(0f, headCap);
        }

        // uv0 = (arc length, angle / 2 pi) of a point p with normal nrm, and its dorsal value.
        public Vector2 Uv(Vector3 p, Vector3 nrm, out float dorsal)
        {
            if (n < 2) { dorsal = nrm.y; return new Vector2(cap, 0f); }
            // the nearest point of the polyline (the end segments extended past the head and the tail)
            float best = float.MaxValue, bt = 0f;
            int bs = 0;
            for (int j = 0; j < n - 1; j++)
            {
                Vector3 a = J[j], ab = J[j + 1] - a;
                float l2 = ab.sqrMagnitude;
                float t = l2 > 1e-12f ? Vector3.Dot(p - a, ab) / l2 : 0f;
                float lo = j == 0 ? float.NegativeInfinity : 0f, hi = j == n - 2 ? float.PositiveInfinity : 1f;
                t = t < lo ? lo : t > hi ? hi : t;
                float d = (a + ab * t - p).sqrMagnitude;
                if (d < best) { best = d; bt = t; bs = j; }
            }
            Vector3 A = J[bs], AB = J[bs + 1] - A;
            float len = AB.magnitude;
            float u = cap + arc[bs] + bt * len;
            if (u < 0f) u = 0f;
            float tc = bt < 0f ? 0f : bt > 1f ? 1f : bt;
            Vector3 c = A + AB * bt;
            Vector3 fwd = len > 1e-9f ? AB / len : Vector3.forward;
            Vector3 upv = up[bs] * (1f - tc) + up[bs + 1] * tc;
            upv -= fwd * Vector3.Dot(upv, fwd);
            upv = PartMeshEmitter.Unit(upv, Vector3.up);
            Vector3 right = Vector3.Cross(upv, fwd);
            float a2 = hw[bs] + (hw[bs + 1] - hw[bs]) * tc, b2 = hh[bs] + (hh[bs + 1] - hh[bs]) * tc;
            Vector3 o = p - c;
            float phi = Mathf.Atan2(Vector3.Dot(o, upv) / b2, Vector3.Dot(o, right) / a2);
            float v = (phi + 0.5f * Mathf.PI) / (2f * Mathf.PI);
            v -= Mathf.Floor(v);
            if (v >= 1f) v = 0f;
            dorsal = Mathf.Clamp(Vector3.Dot(nrm, upv), -1f, 1f);
            return new Vector2(u, v);
        }
    }
}
