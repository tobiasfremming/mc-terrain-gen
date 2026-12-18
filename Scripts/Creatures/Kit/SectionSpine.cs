// Creature kit (creature pipeline step 1, the skeleton): SectionSpine - a chain body (ISpineChainBody: the sim runs
// its joints exactly as a SpineBody does) whose joints each carry a symmetric polar cross-section: `sectionAngles`
// radii per joint, at angles t = PI i / (A - 1) from the joint's up (i = 0) round to its down (i = A - 1) on one side,
// mirrored for the other, around a centre height per joint. Per-joint spacing comes from `segmentLengths`
// (ISegmentedSpine -> CreatureSpecies.segmentLengths). Its runtime only draws the F3 outlines.
// The mesh (pipeline step 2, the skin; EmitMesh): a loft EXACTLY through the sections in the bind pose - at every joint a
// ring of the 2A - 2 outline points (both halves) in the joint's frame, rigid to its bone; between two joints
// ringsPerSegment - 1 rings whose radii are monotone cubic (Fritsch-Carlson) along the spine per angle, whose centre
// heights are the same and whose centres lie on a centripetal Catmull-Rom curve through the joints, in the two joints'
// frames slerped, skinned with the segment blend (SpineBody.SegmentSkin: no band or kink at a joint ring); ellipsoidal
// caps of headCapLength ahead of joint 0 and tailTipLength behind the last joint closed by poles. Smooth normals from the
// ring grid, outward winding, part 0 (body).
using System;
using System.Collections.Generic;
using UnityEngine;

namespace CreatureKit
{
    [Serializable]
    [Part("SectionSpine", PartKind.Body, Bones = "= jointCount", Summary = "A chain body whose joints carry symmetric polar cross-sections (radii at angles from up to down, mirrored left/right, around a centre height) and whose segments have their own lengths. Its skin is lofted exactly through the sections (a ring per joint, smooth monotone rings between, closed caps); F3 draws each joint's outline.",
          System = "CreatureSim chain (ISpineChainBody, ISegmentedSpine) + SectionSpine.EmitMesh (the loft) + SectionSpineRuntime (F3 outlines)", MaterialLayers = new[] { 0 }, KitOnly = true,
          UseWhen = "a creature built skeleton-first from a measured model: per-joint sections and segment lengths taken from its mesh")]
    public sealed class SectionSpine : CreaturePart, ISpineChainBody, ISegmentedSpine
    {
        [Param(ParamUnit.Count, "spine joints head to tail", Min = 2, Max = 64, Example = "4")] public int jointCount = 4;
        [Param(ParamUnit.Metres, "joint spacing when segmentLengths is empty", Example = "0.1")] public float spacing = 0.1f;
        [Param(ParamUnit.Metres, "length of each segment, joint i to i + 1 (jointCount - 1 values)", Example = "0.1 0.1 0.1")] public float[] segmentLengths = { 0.1f, 0.1f, 0.1f };
        [Param(ParamUnit.Metres, "per joint: the joint centre's height above the ground when resting (SpineJoint.clearance; jointCount values)")] public float[] clearance = { 0.05f, 0.05f, 0.05f, 0.05f };
        [Param(ParamUnit.Degrees, "per joint: bend limit (jointCount values)")] public float[] bendLimitDeg = { 20f, 20f, 20f, 20f };
        [Param(ParamUnit.Degrees, "(opt-in) per joint: the walking chain's sideways bend limit (SpineJoint.sideLimitDeg; jointCount values), for a body whose bendLimitDeg is raised to hold a strongly bent stance (a hump) but whose wide chest may not bend that far sideways; empty = bendLimitDeg", Example = "wingwalker the measured limits")] public float[] sideLimitDeg = new float[0];
        [Param(ParamUnit.Count, "rigid joints at the head", Min = 0, Max = 8)] public int rigidHeadJoints = 0;
        [Param(ParamUnit.Metres, "front of the body ahead of joint 0")] public float headCapLength = 0.05f;
        [Param(ParamUnit.Metres, "rear of the body behind the last joint")] public float tailTipLength = 0.05f;
        [Param(ParamUnit.Count, "angles per section, up to down (>= 5)", Min = 5, Max = 32, Example = "5")] public int sectionAngles = 5;
        [Param(ParamUnit.Metres, "section radii, sectionAngles per joint, joint after joint (row per joint), at angle PI i / (A - 1) from up")]
        public float[] sectionRadii = RoundRadii(4, 5, 0.05f);
        [Param(ParamUnit.Metres, "per joint: height of the section's centre in the joint frame (jointCount values)")] public float[] sectionCentreY = { 0f, 0f, 0f, 0f };
        [Param(ParamUnit.Count, "mesh: rings per segment (the joint's own ring and ringsPerSegment - 1 between it and the next)", Min = 1, Max = 16, Default = "4")] public int ringsPerSegment = 4;
        // (opt-in, 2026-10-30) bind the body as it stands (CreatureSpecies.restAtSpacing, as FlowBody.restAtStance): the loft
        // and the bind bones are made in the standing side profile, each segment its own length between the joints'
        // clearances, so a raised neck, a hump or a dip is drawn in the bind instead of bent into it by the skinning (built
        // straight, the inside of a ~20 deg rest bend folded at ~9 cm joint spacing). Off = the straight bind (as before)
        [Param(ParamUnit.Flag, "bind the body as it stands: each rest segment its own length between the joints' clearances (a hump, a raised neck bound as it walks); off = joints along the ground (the straight bind)", Default = "off", Example = "wingwalker on")] public bool restAtStance;
        // (opt-in, 2026-10-30) a loft that survives strong bends (a hump, a neck's S bound at the stance: rest bends of 20-35 deg
        // at ~9 cm joint spacing under a 30 cm deep chest). Off = the loft as before (bit-identical). On:
        //   frames    every ring between the first and the last joint is turned (least rotation) square to the loft's centre
        //             line there - at a joint ring the bisector of its two segments - instead of the two joints' frames slerped
        //             (which turned the rings half a segment behind the curve and sheared the inside of a bend);
        //   inside    each ring point is kept on its side of the mid-planes to its two neighbouring rings (the plane halfway,
        //             square to their mean direction) by bendKeep of the half spacing: on the inside of a bend the radius is
        //             eased (softly, C1, from half the limit) toward the limit - at most the distance to the bend's centre of
        //             curvature - so consecutive rings never cross (a deep keel under a hump is drawn shallower there instead
        //             of folding through itself); straight or gently bent rings are untouched;
        //   skin      a joint's bend is spread centred on it: a ring at fraction f of segment j blends bones j / j + 1 (f < 1/2,
        //             bone j + 1 weighted 1/2 + f) or j + 1 / j + 2 (f >= 1/2), linear (the bend's fastest rate is 1 / segment,
        //             not smoothstep's 1.5); a joint ring is half and half; the caps ramp on to their end bone over half a
        //             segment. LoftSkin gives it to the parts riding the body (the hip, the shoulder).
        [Param(ParamUnit.Flag, "mesh: a loft that survives strong bends - rings square to the centre line (a joint's ring on the bisector), radii on the inside of a bend eased so consecutive rings never cross (bendKeep), each joint's bend skinned centred on it (linear over one segment). Off = the loft as before", Default = "off", Example = "wingwalker on")] public bool bendSafeLoft;
        [Param(ParamUnit.Fraction, "mesh (bendSafeLoft): the rings' turn is spread along the centre line over this many times each ring's deepest radius (Gaussian window): a deep chest's rings lean off square to a tight bend and never cross inside the keel; 0 = every ring square to the curve", Min = 0f, Max = 3f, Default = "1", Example = "wingwalker 1")] public float bendSpread = 1f;
        [Param(ParamUnit.Fraction, "mesh (bendSafeLoft): share of the half spacing a ring point keeps from the mid-plane to a neighbouring ring on the inside of a bend (room for the motion to bend further before the skin folds)", Min = 0f, Max = 0.9f, Default = "0.35", Example = "wingwalker 0.35")] public float bendKeep = 0.35f;

        static float[] RoundRadii(int n, int a, float r) { var v = new float[n * a]; for (int i = 0; i < v.Length; i++) v[i] = r; return v; }

        public int JointCount => jointCount;
        public float Spacing => spacing;
        public float HeadCapLength => headCapLength;
        public float TailTipLength => tailTipLength;
        public int RigidHeadJoints => Mathf.Clamp(rigidHeadJoints, 0, Mathf.Max(0, jointCount - 1));

        public override int BoneCount(in SpeciesCtx c) => jointCount;

        public float[] SegmentLengths() => segmentLengths != null && segmentLengths.Length > 0 ? (float[])segmentLengths.Clone() : null;

        public override string Validate(in SpeciesCtx c)
        {
            if (c.Soft) return $"{id}: a SectionSpine is a spine body, not with a SoftBody";
            if (jointCount < 2 || jointCount > 64) return $"{id}: jointCount must be 2..64";
            if (sectionAngles < 5 || sectionAngles > 32) return $"{id}: sectionAngles must be 5..32";
            if (segmentLengths == null || segmentLengths.Length != jointCount - 1) return $"{id}: segmentLengths needs jointCount - 1 = {jointCount - 1} values";
            foreach (float s in segmentLengths) if (!(s > 0f)) return $"{id}: segmentLengths must be > 0";
            if (clearance == null || clearance.Length != jointCount) return $"{id}: clearance needs jointCount = {jointCount} values";
            if (bendLimitDeg == null || bendLimitDeg.Length != jointCount) return $"{id}: bendLimitDeg needs jointCount = {jointCount} values";
            if (sideLimitDeg != null && sideLimitDeg.Length != 0 && sideLimitDeg.Length != jointCount) return $"{id}: sideLimitDeg needs jointCount = {jointCount} values (or none)";
            if (sectionCentreY == null || sectionCentreY.Length != jointCount) return $"{id}: sectionCentreY needs jointCount = {jointCount} values";
            if (sectionRadii == null || sectionRadii.Length != jointCount * sectionAngles) return $"{id}: sectionRadii needs jointCount x sectionAngles = {jointCount * sectionAngles} values";
            foreach (float r in sectionRadii) if (!(r > 0f)) return $"{id}: sectionRadii must be > 0";
            if (!(spacing > 0f)) return $"{id}: spacing must be > 0";
            if (ringsPerSegment < 1 || ringsPerSegment > 16) return $"{id}: ringsPerSegment must be 1..16";
            if (bendSafeLoft && !(bendKeep >= 0f && bendKeep <= 0.9f)) return $"{id}: bendKeep must be 0..0.9";
            return null;
        }

        protected override void CopyArrays()
        {
            segmentLengths = (float[])segmentLengths?.Clone(); clearance = (float[])clearance?.Clone();
            bendLimitDeg = (float[])bendLimitDeg?.Clone(); sectionRadii = (float[])sectionRadii?.Clone(); sideLimitDeg = (float[])sideLimitDeg?.Clone();
            sectionCentreY = (float[])sectionCentreY?.Clone();
        }

        // Joint-frame point of joint `joint`'s section at scale 1; side +1 right, -1 left.
        public Vector3 SectionPoint(int joint, int i, int side)
        {
            float t = Mathf.PI * i / (sectionAngles - 1);
            float r = sectionRadii[joint * sectionAngles + i];
            return new Vector3(side * r * Mathf.Sin(t), sectionCentreY[joint] + r * Mathf.Cos(t), 0f);
        }

        // The section radius (scale 1) of joint `joint` at polar angle t (0 = up .. PI = down), linear between samples.
        public float RadiusAt(int joint, float t)
        {
            int A = sectionAngles;
            float u = Mathf.Clamp(t, 0f, Mathf.PI) / Mathf.PI * (A - 1);
            int i = Mathf.Min(A - 2, (int)u);
            float f = u - i;
            return Mathf.Lerp(sectionRadii[joint * A + i], sectionRadii[joint * A + i + 1], f);
        }

        // How far the point p (world) stands out of the body posed at joints J / rotations Q (size s): p against the segment
        // j..j+1 nearest it (its projection on the chord, clamped), in the two joints' frames slerped, the section radii and
        // centre heights there linear between the two joints', at p's polar angle about that centre. Returns p's radial
        // distance from the centre minus the section's radius there, m at scale 1 (+ outside, - inside); `outward` = the
        // radial direction (world), `seg` / `frac` = the segment and p's fraction along it (the loft skins a ring there with
        // SpineBody.SegmentSkin(seg, frac)). The loft runs monotone cubics between the joints, so off a joint ring this is
        // within millimetres of the drawn surface. Allocation-free.
        public float SurfaceExcess(Vector3[] J, Quaternion[] Q, float s, Vector3 p, out Vector3 outward) =>
            SurfaceExcess(J, Q, s, p, out outward, out _, out _);

        public float SurfaceExcess(Vector3[] J, Quaternion[] Q, float s, Vector3 p, out Vector3 outward, out int seg, out float frac)
        {
            if (bendSafeLoft) return BendSafeExcess(J, Q, s, p, out outward, out seg, out frac);
            int n = Mathf.Min(jointCount, Mathf.Min(J.Length, Q.Length));
            int best = 0; float bestD = float.MaxValue, bestF = 0f;
            for (int j = 0; j + 1 < n; j++)
            {
                Vector3 d = J[j + 1] - J[j];
                float f = Mathf.Clamp01(Vector3.Dot(p - J[j], d) / Mathf.Max(1e-12f, d.sqrMagnitude));
                float dist = (J[j] + d * f - p).sqrMagnitude;
                if (dist < bestD) { bestD = dist; best = j; bestF = f; }
            }
            Quaternion q = Quaternion.Slerp(Q[best], Q[best + 1], bestF);
            Vector3 l = Quaternion.Inverse(q) * (p - Vector3.Lerp(J[best], J[best + 1], bestF)) / Mathf.Max(1e-6f, s);
            float cy = Mathf.Lerp(sectionCentreY[best], sectionCentreY[best + 1], bestF);
            float dx = Mathf.Abs(l.x), dy = l.y - cy, t = Mathf.Atan2(dx, dy);
            float r = Mathf.Lerp(RadiusAt(best, t), RadiusAt(best + 1, t), bestF);
            outward = q * new Vector3((l.x < 0f ? -1f : 1f) * Mathf.Sin(t), Mathf.Cos(t), 0f);
            seg = best; frac = bestF;
            return Mathf.Sqrt(dx * dx + dy * dy) - r;
        }

        // bendSafeLoft: joint j's bisector (toward the head) - the mean of its two segments' directions; the end joints their
        // one segment's. The bend-safe loft's joint ring lies in the plane through J[j] square to it.
        static Vector3 Bisector(Vector3[] J, int n, int j)
        {
            Vector3 a = j > 0 ? (J[j - 1] - J[j]).normalized : Vector3.zero, b = j + 1 < n ? (J[j] - J[j + 1]).normalized : Vector3.zero;
            Vector3 t = a + b;
            return t.sqrMagnitude > 1e-12f ? t.normalized : (a.sqrMagnitude > 0f ? a : b);
        }

        // SurfaceExcess for the bend-safe loft: p's segment and fraction from the joints' bisector planes - between joint j's
        // (p behind it by a) and joint j + 1's (ahead of it by b), f = a / (a + b); of several such segments the one whose chord
        // is nearest; ahead of the first plane f = 0 of segment 0, behind the last f = 1 of the last. Unlike the nearest chord
        // (whose fraction jumps across the outside of a bend), it is continuous wherever the planes do not cross, and it is
        // where the loft's rings lie (a joint's ring in its bisector plane), so a part skinned with LoftSkin(seg, f) rides the
        // drawn skin under it. The section frame there: the two joints' frames, each turned square to its bisector, slerped.
        float BendSafeExcess(Vector3[] J, Quaternion[] Q, float s, Vector3 p, out Vector3 outward, out int seg, out float frac)
        {
            int n = Mathf.Min(jointCount, Mathf.Min(J.Length, Q.Length));
            int best = -1; float bestD = float.MaxValue, bestF = 0f;
            Vector3 t0 = Bisector(J, n, 0);
            float ahead0 = Vector3.Dot(p - J[0], t0);
            for (int j = 0; j + 1 < n; j++)
            {
                Vector3 t1 = Bisector(J, n, j + 1);
                float a = -Vector3.Dot(p - J[j], t0), b = Vector3.Dot(p - J[j + 1], t1);
                t0 = t1;
                if (a < 0f || b < 0f) continue;
                float f = a + b > 1e-9f ? a / (a + b) : 0f;
                Vector3 d = J[j + 1] - J[j];
                float c = Mathf.Clamp01(Vector3.Dot(p - J[j], d) / Mathf.Max(1e-12f, d.sqrMagnitude));
                float dist = (J[j] + d * c - p).sqrMagnitude;
                if (dist < bestD) { bestD = dist; best = j; bestF = f; }
            }
            if (best < 0)
            {
                if (ahead0 > 0f || n < 2) { best = 0; bestF = 0f; }
                else { best = Mathf.Max(0, n - 2); bestF = 1f; }
            }
            Quaternion q0 = Quaternion.FromToRotation(Q[best] * Vector3.forward, Bisector(J, n, best)) * Q[best];
            Quaternion q1 = best + 1 < n ? Quaternion.FromToRotation(Q[best + 1] * Vector3.forward, Bisector(J, n, best + 1)) * Q[best + 1] : q0;
            Quaternion q = Quaternion.Slerp(q0, q1, bestF);
            Vector3 l = Quaternion.Inverse(q) * (p - Vector3.Lerp(J[best], J[Mathf.Min(best + 1, n - 1)], bestF)) / Mathf.Max(1e-6f, s);
            int j1 = Mathf.Min(best + 1, n - 1);
            float cy = Mathf.Lerp(sectionCentreY[best], sectionCentreY[j1], bestF);
            float dx = Mathf.Abs(l.x), dy = l.y - cy, th = Mathf.Atan2(dx, dy);
            float r = Mathf.Lerp(RadiusAt(best, th), RadiusAt(j1, th), bestF);
            outward = q * new Vector3((l.x < 0f ? -1f : 1f) * Mathf.Sin(th), Mathf.Cos(th), 0f);
            seg = best; frac = bestF;
            return Mathf.Sqrt(dx * dx + dy * dy) - r;
        }

        public SpineJoint[] BuildJoints()
        {
            var js = new SpineJoint[jointCount];
            for (int j = 0; j < js.Length; j++)
            {
                float w = 0f, lo = float.MaxValue, hi = float.MinValue;
                for (int i = 0; i < sectionAngles; i++)
                {
                    Vector3 p = SectionPoint(j, i, 1);
                    w = Mathf.Max(w, p.x); lo = Mathf.Min(lo, p.y); hi = Mathf.Max(hi, p.y);
                }
                js[j] = new SpineJoint { halfWidth = w, halfHeight = 0.5f * (hi - lo), clearance = clearance[j], bendLimitDeg = bendLimitDeg[j], rigid = false,
                           sideLimitDeg = sideLimitDeg != null && sideLimitDeg.Length == jointCount ? Mathf.Max(0f, sideLimitDeg[j]) : 0f };
            }
            return js;
        }

        public override IPartRuntime CreateRuntime(in PartCtx c) => c.Sim == null ? null : new SectionSpineRuntime(this, c.Sim);

        // ------------------------------------------------------------ the mesh (the loft through the sections)

        const int kCapRings = 4;   // rings over each cap, sine-spaced (denser toward the pole), as SpineBody's
        public override int MeshOrder => 100;   // a new type: after every shipped vertex

        // Ring position k (0 .. 2A - 3) of a section: its half-outline index (0 = up .. A - 1 = down) and side (+1 right,
        // -1 left). k runs from the top down the right side, then back up the left (the F3 outline's order).
        public int RingIndex(int k, out int side)
        {
            int A = sectionAngles;
            if (k <= A - 1) { side = 1; return k; }
            side = -1;
            return 2 * A - 2 - k;
        }

        // Fritsch-Carlson slopes of y over the knots x: the cubic Hermite through them is monotone between neighbouring
        // knots (no overshoot, so no ripple or band between the joints).
        static void MonotoneSlopes(float[] x, Func<int, float> y, float[] d)
        {
            int n = x.Length;
            if (n < 2) { if (n == 1) d[0] = 0f; return; }
            var delta = new float[n - 1];
            for (int k = 0; k < n - 1; k++) delta[k] = (y(k + 1) - y(k)) / Mathf.Max(1e-6f, x[k + 1] - x[k]);
            d[0] = delta[0]; d[n - 1] = delta[n - 2];
            for (int k = 1; k < n - 1; k++)
            {
                if (delta[k - 1] * delta[k] <= 0f) { d[k] = 0f; continue; }
                float h0 = x[k] - x[k - 1], h1 = x[k + 1] - x[k];
                float w1 = 2f * h1 + h0, w2 = h1 + 2f * h0;
                d[k] = (w1 + w2) / (w1 / delta[k - 1] + w2 / delta[k]);
            }
        }

        static float Hermite(float y0, float y1, float d0, float d1, float h, float f)
        {
            float f2 = f * f, f3 = f2 * f;
            return (2f * f3 - 3f * f2 + 1f) * y0 + (f3 - 2f * f2 + f) * h * d0 + (-2f * f3 + 3f * f2) * y1 + (f3 - f2) * h * d1;
        }

        static Vector3 KnotLerp(Vector3 a, Vector3 b, float ta, float tb, float t) => (tb - t) / (tb - ta) * a + (t - ta) / (tb - ta) * b;

        // Centripetal Catmull-Rom (Barry-Goldman) from p1 (f = 0) to p2 (f = 1): no cusp or loop on uneven spacing.
        internal static Vector3 Centripetal(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float f)
        {
            float t1 = Mathf.Max(1e-5f, Mathf.Sqrt((p1 - p0).magnitude));
            float t2 = t1 + Mathf.Max(1e-5f, Mathf.Sqrt((p2 - p1).magnitude));
            float t3 = t2 + Mathf.Max(1e-5f, Mathf.Sqrt((p3 - p2).magnitude));
            float t = t1 + (t2 - t1) * f;
            Vector3 a1 = KnotLerp(p0, p1, 0f, t1, t), a2 = KnotLerp(p1, p2, t1, t2, t), a3 = KnotLerp(p2, p3, t2, t3, t);
            Vector3 b1 = KnotLerp(a1, a2, 0f, t2, t), b2 = KnotLerp(a2, a3, t1, t3, t);
            return KnotLerp(b1, b2, t1, t2, t);
        }

        // The loft's skin at fraction f of segment seg (joint seg to seg + 1), the body's bones from b0: SpineBody.SegmentSkin,
        // or (bendSafeLoft) each joint's bend centred on it - bones seg / seg + 1 before the middle (bone seg + 1 weighted
        // 1/2 + f), seg + 1 / seg + 2 after it, linear; past the middle of the last segment rigid to the last joint. The parts
        // riding the body's surface (DrakeLeg's hip, FingerWing's shoulder) skin their rims with it.
        public Vector4 LoftSkin(int seg, float f, int b0 = 0)
        {
            if (!bendSafeLoft) return SpineBody.SegmentSkin(b0 + seg, f);
            int n = jointCount;
            seg = Mathf.Clamp(seg, 0, Mathf.Max(0, n - 2)); f = Mathf.Clamp01(f);
            if (f < 0.5f) return PartMeshEmitter.Blend(b0 + seg, b0 + seg + 1, 0.5f + f);
            if (seg + 2 <= n - 1) return PartMeshEmitter.Blend(b0 + seg + 1, b0 + seg + 2, f - 0.5f);
            return PartMeshEmitter.Rigid(b0 + n - 1);
        }

        // The skin of a part riding the body's surface at p (bind joints J / rotations Q, scale 1; DrakeLeg's hip, FingerWing's
        // shoulder): the loft's skin where p lies (SurfaceExcess's segment and fraction, LoftSkin). bendSafeLoft: the place
        // along the loft (segment + fraction, continuous) taken `share` of the way from the anchor's (the ball's centre) to
        // p's - a ball's rim (share 1) rides the skin it sits on, its outer rings (share -> 0 toward the outer pole) turn
        // nearly as one with the anchor: read at their own place, 10-12 cm out past a hump's bend the joints' planes fan and
        // the skin turned within a few centimetres folded the ball. Off: p's own (share and anchor ignored).
        public Vector4 RideSkin(Vector3[] J, Quaternion[] Q, Vector3 p, int b0, Vector3 anchor = default, float share = 1f)
        {
            SurfaceExcess(J, Q, 1f, p, out _, out int seg, out float f);
            if (!bendSafeLoft || share >= 1f) return LoftSkin(seg, f, b0);
            SurfaceExcess(J, Q, 1f, anchor, out _, out int sa, out float fa);
            float u = Mathf.Lerp(sa + fa, seg + f, Mathf.Clamp01(share));
            int s0 = Mathf.Clamp(Mathf.FloorToInt(u), 0, Mathf.Max(0, jointCount - 2));
            return LoftSkin(s0, u - s0, b0);
        }

        // Soft upper bound (bendSafeLoft): r below half the limit untouched, above it eased C1 toward the limit, never past it.
        static float SoftLimit(float r, float limit)
        {
            const float k0 = 0.5f;
            if (!(limit < float.MaxValue) || r <= k0 * limit) return r;
            float x = (r / limit - k0) / (1f - k0);
            return limit * (k0 + (1f - k0) * (1f - Mathf.Exp(-x)));
        }

        // One ring of the loft before it is emitted: centre (the section's centre), frame, the segment (joint j0, fraction
        // f: radii between j0 and j0 + 1), radius scale e (the caps), arc s from the snout tip, skin; a pole: one point.
        // cy, p: (bendSafeLoft) the centre height and the spine curve's point (c = p + q (0, cy, 0)).
        struct LoftRing { public Vector3 c, p; public Quaternion q; public int j0; public float f, e, s, cy; public Vector4 skin; public bool pole; public Vector3 poleNormal; }

        public override void EmitMesh(PartMeshEmitter m, in PartCtx c)
        {
            if (m.Rest == null || CoveredBySkin) return;
            int n = jointCount, A = sectionAngles, M = 2 * A - 2, R = Mathf.Max(1, ringsPerSegment);
            Vector3[] J = m.Rest.Joints;
            Quaternion[] Q = m.Rest.Rotations;
            if (J == null || J.Length < n || Q == null || Q.Length < n) return;

            // knots along the spine (the bind chain's own segment lengths); monotone slopes per angle and of the centre height
            var x = new float[n];
            for (int j = 1; j < n; j++) x[j] = x[j - 1] + Mathf.Max(1e-5f, (J[j] - J[j - 1]).magnitude);
            var dR = new float[n * A];
            var tmp = new float[n];
            for (int i = 0; i < A; i++)
            {
                int ii = i;
                MonotoneSlopes(x, j => sectionRadii[j * A + ii], tmp);
                for (int j = 0; j < n; j++) dR[j * A + i] = tmp[j];
            }
            var dC = new float[n];
            MonotoneSlopes(x, j => sectionCentreY[j], dC);
            Vector3 P(int j) => j < 0 ? 2f * J[0] - J[1] : j > n - 1 ? 2f * J[n - 1] - J[n - 2] : J[j];

            // the rings, snout pole to tail pole
            var rings = new List<LoftRing>(2 * kCapRings + 3 + (n - 1) * R);
            float lh = Mathf.Max(1e-3f, headCapLength), lt = Mathf.Max(1e-3f, tailTipLength);
            Vector3 fwd0 = Q[0] * Vector3.forward, fwdN = Q[n - 1] * Vector3.forward;
            Vector3 centre0 = J[0] + Q[0] * new Vector3(0f, sectionCentreY[0], 0f);
            Vector3 centreN = J[n - 1] + Q[n - 1] * new Vector3(0f, sectionCentreY[n - 1], 0f);
            rings.Add(new LoftRing { c = centre0 + fwd0 * lh, q = Q[0], j0 = 0, s = 0f, skin = PartMeshEmitter.Rigid(0), pole = true, poleNormal = fwd0 });
            for (int k = kCapRings; k >= 1; k--)
            {
                float th = 0.5f * Mathf.PI * k / (kCapRings + 1), ahead = lh * Mathf.Sin(th);
                rings.Add(new LoftRing { c = centre0 + fwd0 * ahead, q = Q[0], j0 = 0, e = Mathf.Cos(th), s = lh - ahead, skin = PartMeshEmitter.Rigid(0) });
            }
            for (int j = 0; j < n - 1; j++)
                for (int r = 0; r < R; r++)
                {
                    float f = (float)r / R;
                    var ring = new LoftRing { j0 = j, f = f, e = 1f, s = lh + x[j] + (x[j + 1] - x[j]) * f };
                    if (r == 0)
                    {
                        // the joint's own ring: exactly its section in its frame, rigid to its bone
                        ring.q = Q[j]; ring.c = J[j] + Q[j] * new Vector3(0f, sectionCentreY[j], 0f); ring.skin = PartMeshEmitter.Rigid(j);
                        ring.p = J[j]; ring.cy = sectionCentreY[j];
                    }
                    else
                    {
                        ring.q = Quaternion.Slerp(Q[j], Q[j + 1], f);
                        float cy = Hermite(sectionCentreY[j], sectionCentreY[j + 1], dC[j], dC[j + 1], x[j + 1] - x[j], f);
                        ring.p = Centripetal(P(j - 1), P(j), P(j + 1), P(j + 2), f);
                        ring.cy = cy;
                        ring.c = ring.p + ring.q * new Vector3(0f, cy, 0f);
                        ring.skin = SpineBody.SegmentSkin(j, f);
                    }
                    rings.Add(ring);
                }
            rings.Add(new LoftRing { c = centreN, q = Q[n - 1], j0 = n - 1, e = 1f, s = lh + x[n - 1], skin = PartMeshEmitter.Rigid(n - 1), p = J[n - 1], cy = sectionCentreY[n - 1] });
            for (int k = 1; k <= kCapRings; k++)
            {
                float th = 0.5f * Mathf.PI * k / (kCapRings + 1), behind = lt * Mathf.Sin(th);
                rings.Add(new LoftRing { c = centreN - fwdN * behind, q = Q[n - 1], j0 = n - 1, e = Mathf.Cos(th), s = lh + x[n - 1] + behind, skin = PartMeshEmitter.Rigid(n - 1) });
            }
            rings.Add(new LoftRing { c = centreN - fwdN * lt, q = Q[n - 1], j0 = n - 1, s = lh + x[n - 1] + lt, skin = PartMeshEmitter.Rigid(n - 1), pole = true, poleNormal = -fwdN });

            // the points, M per ring (the seam is duplicated when emitted)
            int rc = rings.Count;
            int rb = 1 + kCapRings, re = rc - 2 - kCapRings;   // the first and the last joint's ring
            Vector3[] fw = null;
            if (bendSafeLoft) fw = BendSafeRings(rings, rb, re, J, Q, x, lh);
            var pts = new Vector3[rc * M];
            var cosT = new float[A];
            var sinT = new float[A];
            for (int i = 0; i < A; i++) { float t = Mathf.PI * i / (A - 1); cosT[i] = Mathf.Cos(t); sinT[i] = Mathf.Sin(t); }
            // ring r's section radius at half-outline sample i (before the bend-safe loft's inside limit)
            float Rad(int r, int i, int side)
            {
                LoftRing g = rings[r];
                int j = g.j0;
                float rad = g.f > 0f && j < n - 1
                    ? Hermite(sectionRadii[j * A + i], sectionRadii[(j + 1) * A + i], dR[j * A + i], dR[(j + 1) * A + i], x[j + 1] - x[j], g.f)
                    : sectionRadii[j * A + i];
                return Mathf.Max(PartMeshEmitter.MinRadius, rad) * g.e;
            }
            // (opt-in) the chains whose web this loft draws (AttachedChain.webWrap): per ring and sample the radius added (to the
            // section's, before the inside limit: a crest on the inside of a bend is eased with the body under it, never
            // re-inflating what the limit took) and the skin of the raised points; null = none (the loft as before)
            float[] wrapAdd = null; Vector4[] wrapSkin = null;
            WrapChains(m, c, rings, rb, re, A, M, Rad, ref wrapAdd, ref wrapSkin);
            for (int r = 0; r < rc; r++)
            {
                LoftRing g = rings[r];
                for (int k = 0; k < M; k++)
                {
                    if (g.pole) { pts[r * M + k] = g.c; continue; }
                    int i = RingIndex(k, out int side);
                    float rad = Rad(r, i, side);
                    if (wrapAdd != null) rad += wrapAdd[r * A + i];
                    if (fw != null && r >= rb && r <= re)
                        rad = Mathf.Max(PartMeshEmitter.MinRadius, SoftLimit(rad, InsideLimit(rings, fw, r, g.q * new Vector3(side * sinT[i], cosT[i], 0f))));
                    // = SectionPoint(j, i, side) at a joint ring (same terms, same order)
                    pts[r * M + k] = g.c + g.q * new Vector3(side * rad * sinT[i], rad * cosT[i], 0f);
                }
            }

            // emit: smooth normals from the grid (around the ring x along toward the tail points out), then the stitching
            int first = m.VertexCount;
            for (int r = 0; r < rc; r++)
            {
                LoftRing g = rings[r];
                int rp = Mathf.Max(0, r - 1), rn = Mathf.Min(rc - 1, r + 1);
                for (int kk = 0; kk <= M; kk++)
                {
                    int k = kk == M ? 0 : kk;
                    int i = RingIndex(k, out int side);
                    Vector3 nn;
                    if (g.pole) nn = g.poleNormal;
                    else
                    {
                        Vector3 around = pts[r * M + (k + 1) % M] - pts[r * M + (k + M - 1) % M];
                        Vector3 along = pts[rn * M + k] - pts[rp * M + k];
                        nn = PartMeshEmitter.Unit(Vector3.Cross(around, along), g.q * new Vector3(side * sinT[i], cosT[i], 0f));
                    }
                    Vector4 sk = g.skin;
                    if (wrapSkin != null && !g.pole) { Vector4 ws = wrapSkin[r * A + i]; if (ws.z + ws.w > 0.5f) sk = ws; }
                    m.Vertex(pts[r * M + k], nn, g.s, g.pole ? (kk + 0.5f) / M : (float)kk / M, PartMeshEmitter.PartBody, cosT[i], sk);
                }
            }
            for (int r = 0; r + 1 < rc; r++)
                m.Stitch(first + r * (M + 1), first + (r + 1) * (M + 1), M, rings[r].pole, rings[r + 1].pole, false);
        }

        // (opt-in, AttachedChain.webWrap) the loft's own skin pulled up over each such chain (the back fin, a hanging throat skin,
        // a keel): every chain joint (its bind bone) placed along the loft - between the two rings whose planes it lies between,
        // the fraction by its distances to them - at its polar angle and radius in the ring frame there; per ring the chain's
        // height (the largest of its segments spanning the ring, linear between their joints: a steep edge drops between two
        // rings); where that stands out of the body at the chain's angle (its joints' mean, snapped to a sample), the samples
        // within webWrapWidthDeg are raised by that excess x (1 - d / width) ^ webWrapFalloff and skinned from the web's root
        // bone (the flank's foot) to the chain bone (the crest) by the same share. Buried chain joints raise nothing, so the
        // crest grows out of the body where the chain leaves it. add / skin: per ring x sample; left null without such a chain.
        void WrapChains(PartMeshEmitter m, in PartCtx c, List<LoftRing> rings, int rb, int re, int A, int M, Func<int, int, int, float> rad,
                        ref float[] add, ref Vector4[] skin)
        {
            IReadOnlyList<CreaturePart> parts = KitView.Parts(c.Species);
            Matrix4x4[] B = m.Bones;
            if (B == null) return;
            float step = 180f / (A - 1);
            for (int idx = 0; idx < parts.Count; idx++)
            {
                if (!(parts[idx] is AttachedChain ch) || !ch.web || !ch.webWrap || !ch.HasRootBones) continue;
                int first = c.Species.Layout.Start(idx), n = ch.JointCount;
                if (first + 2 * n > B.Length) continue;
                var u = new float[n]; var rho = new float[n]; var ok = new bool[n];
                float thSum = 0f; int thN = 0;
                for (int k = 0; k < n; k++)
                {
                    Vector3 E = B[first + k].GetColumn(3);
                    int best = -1; float bestD = float.MaxValue, bestF = 0f;
                    for (int r = rb; r < re; r++)
                    {
                        float d0 = Vector3.Dot(E - rings[r].c, rings[r].q * Vector3.forward), d1 = Vector3.Dot(E - rings[r + 1].c, rings[r + 1].q * Vector3.forward);
                        if (d0 > 0f || d1 < 0f) continue;
                        float f = d0 - d1 < -1e-9f ? d0 / (d0 - d1) : 0f;
                        float dist = (E - Vector3.Lerp(rings[r].c, rings[r + 1].c, f)).sqrMagnitude;
                        if (dist < bestD) { bestD = dist; best = r; bestF = f; }
                    }
                    if (best < 0) continue;
                    Quaternion q = Quaternion.Slerp(rings[best].q, rings[best + 1].q, bestF);
                    Vector3 l = Quaternion.Inverse(q) * (E - Vector3.Lerp(rings[best].c, rings[best + 1].c, bestF));
                    u[k] = best + bestF; rho[k] = Mathf.Sqrt(l.x * l.x + l.y * l.y); ok[k] = true;
                    thSum += Mathf.Atan2(Mathf.Abs(l.x), l.y) * Mathf.Rad2Deg; thN++;
                }
                if (thN == 0) continue;
                int ic = Mathf.Clamp(Mathf.RoundToInt(thSum / thN / step), 0, A - 1);
                float W = Mathf.Max(1e-3f, ch.webWrapWidthDeg / step), pw = ch.webWrapFalloff;
                var hr = new float[rings.Count]; var kr = new int[rings.Count];
                for (int r = rb; r <= re; r++)
                {
                    float h = -1f; int kb = -1;
                    for (int k = 0; k + 1 < n; k++)
                    {
                        if (!ok[k] || !ok[k + 1]) continue;
                        float lo = Mathf.Min(u[k], u[k + 1]), hi = Mathf.Max(u[k], u[k + 1]);
                        if (r < lo || r > hi) continue;
                        float t = hi - lo > 1e-6f ? (r - u[k]) / (u[k + 1] - u[k]) : 1f;
                        float hk = Mathf.Lerp(rho[k], rho[k + 1], t);
                        if (hk > h) { h = hk; kb = t < 0.5f ? k : k + 1; }
                    }
                    hr[r] = h; kr[r] = kb;
                }
                // a chain joint between two rings (a peak of the drawn edge) is not cut off by the crest's straight run
                // between them: both rings raised until that run passes through it
                for (int k = 0; k < n; k++)
                {
                    if (!ok[k]) continue;
                    int r = Mathf.Clamp(Mathf.FloorToInt(u[k]), rb, re - 1);
                    if (kr[r] < 0 || kr[r + 1] < 0) continue;
                    float f = Mathf.Clamp01(u[k] - r), cut = rho[k] - Mathf.Lerp(hr[r], hr[r + 1], f);
                    if (cut > 0f) { hr[r] += cut; hr[r + 1] += cut; }
                }
                for (int r = rb; r <= re; r++)
                {
                    float h = hr[r]; int kb = kr[r];
                    if (kb < 0) continue;
                    float excess = h - rad(r, ic, 1);
                    if (!(excess > 0f)) continue;
                    if (add == null) { add = new float[rings.Count * A]; skin = new Vector4[rings.Count * A]; }
                    for (int i = 0; i < A; i++)
                    {
                        float d = Mathf.Abs(i - ic);
                        if (d >= W) continue;
                        float fall = Mathf.Pow(1f - d / W, pw), a = excess * fall;
                        if (a <= add[r * A + i]) continue;
                        add[r * A + i] = a;
                        // (webWrapFollow 0: left default - the loft's own skin)
                        skin[r * A + i] = ch.webWrapFollow > 0f ? PartMeshEmitter.Blend(first + n + kb, first + kb, fall * ch.webWrapFollow) : default;
                    }
                }
            }
        }

        // bendSafeLoft: the rings rb..re (the joints' and those between) turned square to the centre line (least rotation;
        // the tangent from the neighbouring rings' spine points, past the end joints along their caps), their centres moved
        // with the frame, their skins centred on the joints (LoftSkin), the head cap ramped onto bone 0 over half a segment.
        // Returns each ring's forward (toward the head).
        Vector3[] BendSafeRings(List<LoftRing> rings, int rb, int re, Vector3[] J, Quaternion[] Q, float[] x, float lh)
        {
            int n = jointCount, rc = rings.Count, R = Mathf.Max(1, ringsPerSegment);
            float l0 = Mathf.Max(1e-5f, x[1] - x[0]), lN = Mathf.Max(1e-5f, x[n - 1] - x[n - 2]);
            Vector3 fwd0 = Q[0] * Vector3.forward, fwdN = Q[n - 1] * Vector3.forward;
            Vector3 SpinePoint(int r) => r < rb ? J[0] + fwd0 * (l0 / R) : r > re ? J[n - 1] - fwdN * (lN / R) : rings[r].p;
            int nr = re - rb + 1, A = sectionAngles;
            var turned = new LoftRing[nr];
            // the centre line's tangents, then each spread over a window of bendSpread x the ring's deepest radius (Gaussian
            // in arc): a deep ring turns no faster than its depth allows, so the planes of a hump's chest rings fan about a
            // centre beyond the keel instead of crossing inside it (the rings lean off square to the curve there - the chest's
            // sections hang nearer the vertical, as the model's do)
            var tan = new Vector3[nr];
            var depth = new float[nr];
            for (int r = rb; r <= re; r++)
            {
                Vector3 t = SpinePoint(r - 1) - SpinePoint(r + 1);
                tan[r - rb] = t.sqrMagnitude > 1e-12f ? t.normalized : rings[r].q * Vector3.forward;
                LoftRing g = rings[r];
                int j1 = Mathf.Min(g.j0 + 1, n - 1);
                float d = 0f;
                for (int i = 0; i < A; i++) d = Mathf.Max(d, Mathf.Lerp(sectionRadii[g.j0 * A + i], sectionRadii[j1 * A + i], g.f));
                depth[r - rb] = d;
            }
            float spread = Mathf.Max(0f, bendSpread);
            for (int r = rb; r <= re; r++)
            {
                LoftRing g = rings[r];
                Vector3 t = tan[r - rb];
                float sg = spread * depth[r - rb];
                if (sg > 1e-5f)
                {
                    Vector3 acc = Vector3.zero;
                    for (int o = 0; o < nr; o++)
                    {
                        float ds = (rings[rb + o].s - g.s) / sg;
                        if (ds * ds < 9f) acc += tan[o] * Mathf.Exp(-0.5f * ds * ds);
                    }
                    if (acc.sqrMagnitude > 1e-12f) t = acc.normalized;
                }
                g.q = Quaternion.FromToRotation(g.q * Vector3.forward, t) * g.q;
                g.c = g.p + g.q * new Vector3(0f, g.cy, 0f);
                if (r < re) g.skin = LoftSkin(g.j0, g.f);
                turned[r - rb] = g;
            }
            for (int r = rb; r <= re; r++) rings[r] = turned[r - rb];
            for (int r = 0; r < rb; r++)
            {
                LoftRing g = rings[r];
                g.skin = PartMeshEmitter.Blend(0, 1, Mathf.Max(0f, 0.5f - (lh - g.s) / l0));
                rings[r] = g;
            }
            var fw = new Vector3[rc];
            for (int r = 0; r < rc; r++) fw[r] = rings[r].q * Vector3.forward;
            return fw;
        }

        // bendSafeLoft: the largest radius ring r's point along u (unit, in the ring's plane) may have so it stays bendKeep of
        // the half spacing short of the mid-plane to each neighbouring ring (through the two centres' midpoint, square to
        // their mean forward): (1 - bendKeep) h / (u's approach to the plane); float.MaxValue where u leaves both planes.
        float InsideLimit(List<LoftRing> rings, Vector3[] fw, int r, Vector3 u)
        {
            float lim = float.MaxValue, keep = 1f - Mathf.Clamp(bendKeep, 0f, 0.9f);
            for (int d = -1; d <= 1; d += 2)
            {
                int o = r + d;
                if (o < 0 || o >= rings.Count || rings[o].pole) continue;
                Vector3 nB = fw[r] + fw[o];
                if (nB.sqrMagnitude < 1e-12f) continue;
                nB.Normalize();
                float h = Vector3.Dot(rings[r].c - 0.5f * (rings[r].c + rings[o].c), nB);
                if (h < 0f) { h = -h; nB = -nB; }
                float a = -Vector3.Dot(u, nB);
                if (h > 1e-7f && a > 1e-6f) lim = Mathf.Min(lim, keep * h / a);
            }
            return lim;
        }
    }

    // The F3 outlines of the sections. No bones, no state: it reads the sim's joints as they stand.
    public sealed class SectionSpineRuntime : IPartRuntime
    {
        readonly SectionSpine p;
        readonly CreatureSim sim;
        readonly Vector3[] pts;   // one outline, 2A - 2 points

        public SectionSpineRuntime(SectionSpine part, CreatureSim s) { p = part; sim = s; pts = new Vector3[2 * part.sectionAngles - 2]; }

        public PartStage Stage => PartStage.Late;
        public void Step(in StepCtx c, float dt) { }
        public void WriteBones(Matrix4x4[] dst, int offset) { }
        public void EncapsulateBounds(ref Vector3 lo, ref Vector3 hi) { }

        public void DrawDebug(ICreatureDebugDraw d)
        {
            int A = p.sectionAngles, n = pts.Length;
            int jc = Mathf.Min(p.jointCount, sim.Joints.Length);
            for (int j = 0; j < jc; j++)
            {
                Quaternion q = sim.Rotations[j];
                Vector3 o = sim.Joints[j];
                for (int i = 0; i < A; i++) pts[i] = o + q * (p.SectionPoint(j, i, 1) * sim.SizeScale);
                for (int i = A - 2, k = A; i >= 1; i--, k++) pts[k] = o + q * (p.SectionPoint(j, i, -1) * sim.SizeScale);
                for (int k = 0; k < n; k++) d.Line(pts[k], pts[(k + 1) % n], new Color(0.2f, 0.9f, 1f, 1f));
            }
        }
    }
}
