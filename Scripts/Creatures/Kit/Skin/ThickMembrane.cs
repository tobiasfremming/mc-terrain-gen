// Creature kit (Vesper skin task 3; the user, spec goal 7: "thick, a little like a manta's wings"): ThickMembrane - the
// DigitWing's wing membrane as a fleshy two-sided shell with real volume, skinned to the finger, arm, spine and thigh bones.
// Only for a species with an ImplicitSkin (DigitWing.EmitMesh; DigitWing.membraneRootThickness > 0).
//
// Two patches, each a grid of straight columns (spars) from a root sunk in the body to a free rim:
//   Main  the wing proper: the hand's fan between the four fingers (each finger a column, kGapColumns between neighbours, the
//         trailing edge one smooth curve through the tips, task 4: no scallops), then the plagiopatagium behind the arm - columns from the inner line
//         (the wrist, the elbow, the shoulder, then the spine's axis from the shoulder's joint back to the hip's) out to the
//         trailing rim (a concave curve from the last finger's tip to the thigh, kThighReach down it from the hip; folded,
//         the band between the arm and the flank stays short) - closed along the leading finger by a
//         rounded roll
//   Web   the propatagium (the user: the forearms "web into the chest like a bat"): columns from the arm's line (shoulder,
//         elbow, wrist) to the free leading edge running from the neck's axis (kNeckJoints ahead of the shoulder's joint) to
//         the wrist
// Each column's root is where the body field (the ImplicitSkin's own SkinField) reads -0.5 x the root thickness along it, so
// the shell starts inside the body (no seam at the flank, the forearm or the chest). The full thickness h at a point is a soft
// maximum of: the root's thickness tapering linearly to membraneTaper x it at the rim; membraneLeadThickness along the
// leading finger (halving to its tip, fading over kLeadWidth x it behind); and a ridge of the finger's own diameter over every
// finger (fading over kRidgeWidth x its radius). The web runs from the root's thickness at the arm to the lead thickness at
// its free edge. Top and bottom sheets at +-h/2 along the sheet's normal; every rim a rounded cap (kCap segments bulging
// membraneRimRound x h/2 past the rim's line).
//
// The shell is built in a design pose - the bind (ImplicitSkin.MidStrokeBind, whose DigitWing bones DigitWing.WriteBindBones
// lays as a coherent hand) with this wing's arm laid out as a glide's (kDesignUpperSweepDeg, kDesignForeSweepDeg) and its
// fingers fully spread - and carried to the bind exactly: a vertex skinned by weights w_i on bones b_i lands at
// (sum w_i Design_i Bind_i^-1)^-1 p, so the renderer's bone x bind maths reproduces the design pose's shell there (the mid-
// stroke bind's elbow lies almost on the trailing rim: a shell built there would have no plagiopatagium to speak of).
// (Here Design_i and Bind_i are bone worlds: the sum is the renderer's skin matrix at the design pose.)
// Weights (up to four bones, heaviest first, summing to 1): a fan vertex blends its two fingers' chains at its share across
// the gap (each chain smooth over its joints); a plagiopatagium vertex blends its column's inner anchor (the forearm, the
// humerus, the spine) with its rim anchor (the last finger's tip bone to the thigh) by its place along the column, eased in
// from the last finger's chain over the first kBlendSpar of the inner line; the web blends the arm with the neck's spine
// bone toward the wrist. The forearm and humerus are the limb bones the body's skin rides (the renderer untwists them for
// both). Build-time only (allocates); main thread.
// Fold-safe (opt-in, DigitWing.membraneFoldSafe; mesh fix 2026-10-23, the user: the folded wing "weird", inside out, an
// artifact where the wing meets the body): the plagiopatagium rides membrane frames instead (SkinHelpers: kStations stations
// along it, a root frame on the inner line and a rim frame on the trailing edge each, turned to the membrane's local frame; a
// vertex blends its column's two stations bilinearly: straight columns from the posed root to the posed rim, the thickness
// along the local normal) - folded, the arm, the spine and the last finger's tip turn 90-150 deg apart and their linear
// blend folded a quarter of the shell over itself; the front web rides the arm alone (its free edge blended toward the neck
// turned it inside out as the arm folded down); and each patch's roots are smoothed (a column's root share the least of its
// neighbours': a column sunk nearly whole next to a full one tore a sliver - the spikes at the shoulder).
using System;
using System.Collections.Generic;
using UnityEngine;

namespace CreatureKit
{
    public sealed class ThickMembrane
    {
        public const int Main = 0, Web = 1;
        const int kRows = 14;              // rows root -> rim per column
        const int kGapColumns = 5;         // columns per gap between neighbouring fingers (the left finger's included)
        const int kPlagioColumns = 18;     // plagiopatagium columns after the last finger
        const int kWebColumns = 12;        // propatagium columns (the last one at the wrist)
        const int kCap = 4;                // rim cap segments (a half round)
        const int kRoll = 3;               // the leading finger's roll columns
        const float kLeadTip = 0.5f;       // the lead thickness at the leading finger's tip, x membraneLeadThickness
        const float kLeadWidth = 3f;       // the lead thickness fades over this x it behind the leading finger
        const float kRidgeWidth = 2.5f;    // a finger's ridge fades over this x its radius
        const float kBlendSpar = 0.2f;     // plagiopatagium: the last finger's chain eased into the anchors over this share
        const float kElbowBlend = 0.15f;   // the forearm <-> humerus weight eased over this share of each bone round the elbow
        const float kCurveFrom = 0.4f, kCurveTo = 0.65f;   // plagiopatagium columns curve out sideways from this share of the inner line
        const float kThighReach = 0.35f;   // the trailing rim ends this share down the thigh from the hip
        const int kNeckJoints = 3;         // the web's chest anchor: this many joints ahead of the shoulder's joint
        const float kDesignUpperSweepDeg = 20f, kDesignForeSweepDeg = 30f;   // the design pose's arm: a glide's, level
        const float kEmbedded = -0.002f;   // a vertex this far inside the design pose's body field is sunk in the body by design
        const float kSoftMaxPower = 4f;
        const int kRootSmooth = 2;
        const float kWebShoulder = 0.35f;  // fold-safe: the web narrows to nothing over this share of the arm line at the shoulder         // fold-safe: a column's root share the least within this many columns either side
        public const int kStations = kPlagioColumns / 2 + 1;   // fold-safe: plagiopatagium stations (every other column, s = 0 .. 1)

        public int Wing { get; private set; }
        // the shell in the bind (scale 1): positions, normals, four bones and weights (heaviest first; unused slots repeat
        // bone 0 with weight 0), uv0, dorsal, whether the vertex is sunk in the body by design (root and kin), triangles
        public Vector3[] Pos, Nrm;
        public Vector4[] Bones, Weights;
        public bool[] Embedded;
        public int[] Tris;
        // the design pose's shell (the same vertices) and each vertex's full thickness there
        public Vector3[] DesignPos;
        public float[] Thickness;
        float[] U, Vv, Dorsal;
        readonly int[] cols = new int[2], first = new int[2];

        public int Patches => 2;
        public int Rows(int patch) => kRows;
        public int Columns(int patch) => cols[patch];
        public int CapSegments => kCap;
        int Profile => 2 * (kRows + 1) + kCap - 1;
        // a column's section: top rows 0 (root) .. R (rim), the cap 1 .. kCap - 1, bottom rows R .. 0
        public int Top(int patch, int c, int row) => first[patch] + c * Profile + row;
        public int Cap(int patch, int c, int k) => first[patch] + c * Profile + kRows + k;
        public int Bottom(int patch, int c, int row) => first[patch] + c * Profile + kRows + kCap + (kRows - row);
        // the leading finger's roll (the main patch's first kRoll columns: the edge closes there)
        public bool Roll(int patch, int c) => patch == Main && c < kRoll;

        // One shell per DigitWing with a membrane, on the species' bind (PartMeshEmitter.ForBind).
        public static ThickMembrane[] Of(CreatureSpecies runtime)
        {
            runtime = runtime.Compiled != null ? runtime.Compiled.Runtime : runtime;
            var o = new List<ThickMembrane>();
            if (ImplicitSkin.Of(runtime) == null) return o.ToArray();
            PartMeshEmitter m = PartMeshEmitter.ForBind(runtime);
            IReadOnlyList<CreaturePart> parts = KitView.Parts(runtime);
            for (int i = 0; i < parts.Count; i++)
                if (parts[i] is DigitWing dw && dw.membraneRootThickness > 0f) o.Add(Build(m, dw, i));
            return o.ToArray();
        }

        // ------------------------------------------------------------ weights

        // a few bones with weights (build time)
        sealed class W
        {
            public readonly List<int> b = new List<int>(8);
            public readonly List<float> w = new List<float>(8);
            public W Add(int bone, float wt)
            {
                if (!(wt > 0f)) return this;
                for (int i = 0; i < b.Count; i++) if (b[i] == bone) { w[i] += wt; return this; }
                b.Add(bone); w.Add(wt);
                return this;
            }
            public W Add(W o, float s) { if (s > 0f) for (int i = 0; i < o.b.Count; i++) Add(o.b[i], o.w[i] * s); return this; }
            // the top four, minus the fifth's weight (continuous where the 4th and 5th swap), summing to 1, heaviest first
            public void Final(out Vector4 bones, out Vector4 wts)
            {
                int n = b.Count;
                var idx = new int[n];
                for (int i = 0; i < n; i++) idx[i] = i;
                Array.Sort(idx, (x, y) => w[y].CompareTo(w[x]));
                float fifth = n > 4 ? w[idx[4]] : 0f;
                int k = Mathf.Min(4, n);
                float sum = 0f;
                var bb = new int[4]; var ww = new float[4];
                for (int i = 0; i < k; i++) { bb[i] = b[idx[i]]; ww[i] = Mathf.Max(0f, w[idx[i]] - fifth); sum += ww[i]; }
                if (!(sum > 0f)) { ww[0] = 1f; sum = 1f; for (int i = 1; i < k; i++) ww[i] = 0f; }
                for (int i = 0; i < 4; i++)
                {
                    if (i >= k || !(ww[i] > 0f)) { bb[i] = bb[0]; ww[i] = 0f; }
                    else ww[i] /= sum;
                }
                bones = new Vector4(bb[0], bb[1], bb[2], bb[3]);
                wts = new Vector4(ww[0], ww[1], ww[2], ww[3]);
            }
        }

        // ------------------------------------------------------------ the build

        sealed class Column
        {
            public Vector3 ax, outer;     // design pose: the inner (axis) point, the rim point
            public Vector3 ctrl;          // a curved column's control point (a quadratic from ax to outer; = ax: straight)
            public Vector3 At(float u) { float a = 1f - u; return a * a * ax + 2f * a * u * ctrl + u * u * outer; }
            public int fa = -1, fb = -1;  // fan: the two fingers, the share across
            public float f, reach = 1f;   // ... and the fingers' share of their length the column reaches (the scallop)
            public float s = -1f;         // plagiopatagium: the share along the inner line (and the rim)
            public float a = -1f;         // web: the share along the arm
            public float u0;              // the root: the share along the column where the body field reads -0.5 x root
        }

        public static ThickMembrane Build(PartMeshEmitter m, DigitWing p, int partIndex)
        {
            var t = new ThickMembrane();
            t.Make(m, p, partIndex, SkinHelpers.For(m.Species), false);
            return t;
        }

        // Fold-safe (DigitWing.membraneFoldSafe): the membrane frame stations of this wing, laid out on the joint helpers
        // `core` (SkinHelpers.For calls this before it appends the frames; the shell itself is not built).
        internal static MembraneFrameDef Stations(PartMeshEmitter m, DigitWing p, int partIndex, SkinHelpers core)
        {
            var t = new ThickMembrane();
            t.Make(m, p, partIndex, core, true);
            return t.stations;
        }
        MembraneFrameDef stations;

        // a Vector4's component i (0 x .. 3 w)
        public static float Comp(Vector4 v, int i) => i == 0 ? v.x : i == 1 ? v.y : i == 2 ? v.z : v.w;
        static Vector3 P(in Matrix4x4 x) => new Vector3(x.m03, x.m13, x.m23);
        static Vector3 Unit(Vector3 v, Vector3 fb) => PartMeshEmitter.Unit(v, fb);

        static float SegParam(Vector3 x, Vector3 a, Vector3 b, out float dist)
        {
            Vector3 ab = b - a;
            float l2 = ab.sqrMagnitude;
            float u = l2 > 1e-12f ? Mathf.Clamp01(Vector3.Dot(x - a, ab) / l2) : 0f;
            dist = (a + ab * u - x).magnitude;
            return u;
        }

        // a point at share s of a polyline's arc length, and its segment and share within it
        static Vector3 Along(Vector3[] pts, float s, out int seg, out float x)
        {
            float total = 0f;
            for (int i = 0; i + 1 < pts.Length; i++) total += (pts[i + 1] - pts[i]).magnitude;
            float want = Mathf.Clamp01(s) * total;
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                float l = (pts[i + 1] - pts[i]).magnitude;
                if (want <= l || i + 2 == pts.Length)
                {
                    seg = i; x = l > 1e-9f ? Mathf.Clamp01(want / l) : 0f;
                    return Vector3.Lerp(pts[i], pts[i + 1], x);
                }
                want -= l;
            }
            seg = 0; x = 0f;
            return pts[0];
        }

        void Make(PartMeshEmitter m, DigitWing p, int partIndex, SkinHelpers helpers, bool stationsOnly)
        {
            bool safe = p.membraneFoldSafe;
            CreatureSpecies sp = m.Species;
            IReadOnlyList<CreaturePart> parts = KitView.Parts(sp);
            ImplicitSkin skin = ImplicitSkin.Of(sp);
            int w = PteroWing.WingIndex(parts, partIndex);
            Wing = w;
            WingSpec ws = sp.wings[w];
            int leg = ws.leg, extra = sp.Layout.Start(partIndex) + p.FlightBones;
            int F = p.Fingers, S = p.Segments;
            CreatureSim rest = m.Rest;
            LegSpec arm = sp.legs[leg];
            int ja = arm.attachJoint;
            int body = 0;
            for (int i = 0; i < parts.Count; i++) if (parts[i].Kind == PartKind.Body) { body = sp.Layout.Start(i); break; }
            int Spine(int j) => body + Mathf.Clamp(j, 0, sp.JointCount - 1);
            // the hind leg on this side: the nearest non-wing leg behind the shoulder's joint
            int hind = -1;
            for (int l = 0; l < sp.legs.Length; l++)
            {
                if (l == leg || m.IsWingArm(l) || sp.legs[l].side != arm.side || sp.legs[l].attachJoint <= ja) continue;
                if (hind < 0 || sp.legs[l].attachJoint < sp.legs[hind].attachJoint) hind = l;
            }
            int jh = hind >= 0 ? sp.legs[hind].attachJoint : Mathf.Min(sp.JointCount - 1, ja + 6);
            int jn = Mathf.Max(0, ja - kNeckJoints);
            float R = p.membraneRootThickness, L = p.membraneLeadThickness, taper = p.membraneTaper, round = p.membraneRimRound;

            // the design pose: the bind, this wing's arm a glide's and its fingers spread
            Matrix4x4[] bind = m.Bones;
            Matrix4x4[] V = DesignPose(sp, m.WingSpecs, rest, bind, p, partIndex);
            // the renderer's bones (the skin's half-rotation helpers appended, the covered limbs untwisted: SkinHelpers.Write)
            // in the design pose and the bind: the carry below is the renderer's skin matrix at the design pose
            Matrix4x4[] Vx = V, Bx = bind;
            int shoulderHelper = -1, elbowHelper = -1;
            if (helpers != null)
            {
                Vx = new Matrix4x4[helpers.TotalBones]; Bx = new Matrix4x4[helpers.TotalBones];
                Array.Copy(V, Vx, V.Length); Array.Copy(bind, Bx, bind.Length);
                helpers.Write(Vx, 0); helpers.Write(Bx, 0);
                int hum = sp.LegBone(leg, 0), fore = sp.LegBone(leg, 1);
                for (int k = 0; k < helpers.Count; k++)
                {
                    if (k < helpers.Girdles && helpers.Root(k) == hum) shoulderHelper = helpers.First + k;
                    if (k >= helpers.Girdles && helpers.Girdle(k) == hum && helpers.Root(k) == fore) elbowHelper = helpers.First + k;
                }
            }
            SkinField fD = skin.BuildField(m, rest.Joints, rest.Rotations, V, out _);
            Vector3 up = Unit(rest.Rotations[ja] * Vector3.up, Vector3.up);
            Vector3 lateral = Unit(rest.Rotations[ja] * Vector3.right * (arm.side < 0 ? -1f : 1f), Vector3.right);

            int humerus = sp.LegBone(leg, 0), forearm = sp.LegBone(leg, 1);
            Vector3 Wd = P(V[sp.LegBone(leg, 2)]), Ed = P(V[forearm]), Sd = P(V[humerus]);
            var tip = new Vector3[F];
            var fdir = new Vector3[F];
            float[] flen = new float[F];
            for (int k = 0; k < F; k++)
            {
                flen[k] = ws.fingerLengths[k];
                fdir[k] = Unit(V[extra + p.FingerBone(k, 0)].GetColumn(2), Vector3.right);
                tip[k] = Wd + fdir[k] * flen[k];
                if (safe)
                {
                    Matrix4x4 lb = V[extra + p.FingerBone(k, S - 1)];
                    tip[k] = P(lb) + Unit(lb.GetColumn(2), fdir[k]) * (flen[k] / S);
                }
            }
            // the rim's hind end: on the thigh, kThighReach of the way from the hip to the knee
            Vector3 knee = hind >= 0 ? P(V[sp.LegBone(hind, 0)]) + (Vector3)V[sp.LegBone(hind, 0)].GetColumn(2) * (kThighReach * sp.legs[hind].upperLength) : rest.Joints[jh];
            int thigh = hind >= 0 ? sp.LegBone(hind, 0) : Spine(jh);
            // a shorter attachment (DigitWing.membraneAttach, opt-in; the user: "narrow where the membrane is connected to the
            // body"): the root runs along the flank only this share of the way from the shoulder's joint to the hip's, and the
            // trailing rim ends on the flank there instead of on the thigh
            int jEnd = jh;
            if (p.membraneAttach > 0f && p.membraneAttach < 1f)
            {
                jEnd = Mathf.Clamp(ja + Mathf.RoundToInt(p.membraneAttach * (jh - ja)), ja + 1, jh);
                knee = rest.Joints[jEnd] + lateral * sp.joints[jEnd].halfWidth;
                thigh = Spine(jEnd);
            }
            int lastTip = extra + p.FingerBone(F - 1, S - 1);

            // the inner line of the plagiopatagium and the arm line of the web
            var inner = new List<Vector3> { Wd, Ed, Sd };
            for (int j = ja; j <= jEnd; j++) inner.Add(rest.Joints[j]);
            Vector3[] innerPts = inner.ToArray();
            Vector3[] armPts = { Sd, Ed, Wd };
            Vector3 neck = rest.Joints[jn];
            // the trailing edge (the user, task 4: "like a manta's wing" - no scallops, no cut-ins between the fingers): ONE
            // smooth curve, a Catmull-Rom spline through every fingertip and on to the rim's end on the thigh (its ends
            // carried straight on), so the edge runs from the leading tip back to the body without a dip or a corner; the
            // fan's columns end on it between the tips, the plagiopatagium's on its last span (Rim)
            var edge = new Vector3[F + 3];
            for (int k = 0; k < F; k++) edge[k + 1] = tip[k];
            edge[F + 1] = knee;
            edge[0] = 2f * edge[1] - edge[2];
            edge[F + 2] = 2f * edge[F + 1] - edge[F];
            Vector3 TrailEdge(float t)   // t in 0..F: tip k at t = k, the thigh at t = F
            {
                int i = Mathf.Clamp((int)t, 0, F - 1);
                float x = t - i, x2 = x * x, x3 = x2 * x;
                Vector3 p0 = edge[i], p1 = edge[i + 1], p2 = edge[i + 2], p3 = edge[i + 3];
                return 0.5f * (2f * p1 + (p2 - p0) * x + (2f * p0 - 5f * p1 + 4f * p2 - p3) * x2 + (3f * p1 - p0 - 3f * p2 + p3) * x3);
            }
            Vector3 Rim(float s) => TrailEdge(F - 1 + s);

            // the finger chain's weights at share u of finger k (smooth over its joints)
            W Chain(int k, float u)
            {
                var o = new W();
                float x = Mathf.Clamp(u, 0f, 1f) * S;
                int j = Mathf.Min(S - 1, (int)x);
                float f = x - j;
                int b = extra + p.FingerBone(k, j);
                if (f < 0.5f && j > 0) { o.Add(extra + p.FingerBone(k, j - 1), 0.5f - f); o.Add(b, 0.5f + f); }
                else if (f >= 0.5f && j < S - 1) { o.Add(b, 1.5f - f); o.Add(extra + p.FingerBone(k, j + 1), f - 0.5f); }
                else o.Add(b, 1f);
                return o;
            }
            // the arm's bones along its line: x the share along the bone from its far end (wrist / shoulder) to the elbow; over
            // the last kElbowBlend the weight goes to the elbow's half-rotation helper (the body's own: SkinHelpers), or
            // halfway to the other bone without one
            void ArmWeights(W o, bool onForearm, float x, float s)
            {
                float e = Mathf.Clamp01((x - (1f - kElbowBlend)) / kElbowBlend);
                o.Add(onForearm ? forearm : humerus, s * (1f - (elbowHelper >= 0 ? e : 0.5f * e)));
                if (elbowHelper >= 0) o.Add(elbowHelper, s * e); else o.Add(onForearm ? humerus : forearm, s * 0.5f * e);
            }
            W Inner(float s)
            {
                var o = new W();
                Along(innerPts, s, out int seg, out float x);
                if (seg == 0) ArmWeights(o, true, x, 1f);
                else if (seg == 1) ArmWeights(o, false, 1f - x, 1f);
                else if (seg == 2)
                {
                    // the shoulder to the spine: through the shoulder's half-rotation helper (the armpit fillet's own)
                    if (shoulderHelper < 0) { o.Add(humerus, 1f - x); o.Add(Spine(ja), x); }
                    else if (x < 0.5f) { o.Add(humerus, 1f - 2f * x); o.Add(shoulderHelper, 2f * x); }
                    else { o.Add(shoulderHelper, 2f - 2f * x); o.Add(Spine(ja), 2f * x - 1f); }
                }
                else { int j = ja + seg - 3; o.Add(Spine(j), 1f - x); o.Add(Spine(j + 1), x); }
                return o;
            }
            W Outer(float s) => new W().Add(lastTip, 1f - s).Add(thigh, s);
            W ArmAt(float a)
            {
                var o = new W();
                Along(armPts, a, out int seg, out float x);
                if (seg == 0) ArmWeights(o, false, x, 1f); else ArmWeights(o, true, 1f - x, 1f);
                return o;
            }
            // (fold-safe: the free edge rides the arm alone - never the neck, 90+ deg from a folded forearm)
            W Edge(float a) => safe ? ArmAt(a) : new W().Add(Spine(jn), 1f - a).Add(forearm, a);

            // ---- the columns
            var main = new List<Column>();
            for (int g = 0; g < F - 1; g++)
                for (int q = 0; q < kGapColumns; q++)
                {
                    float f = (float)q / kGapColumns;
                    main.Add(new Column { ax = Wd, outer = TrailEdge(g + f), fa = g, fb = g + 1, f = f });
                }
            main.Add(new Column { ax = Wd, outer = tip[F - 1], fa = F - 1, fb = F - 1, f = 0f });
            for (int i = 1; i <= kPlagioColumns; i++)
            {
                float s = (float)i / kPlagioColumns;
                // the column leaves its inner line sideways (the girdle's outward) before it sweeps to the rim: a flank column
                // whose rim lies far behind would otherwise run along the flank, its first rows a hair off the body
                Vector3 ax = Along(innerPts, s, out _, out _), o = Rim(s);
                // (eased in past the forearm: kCurveFrom .. kCurveTo of the inner line, straight before - the forearm's columns
                // already leave it sideways)
                Vector3 straight = 0.5f * (ax + o), curved = ax + lateral * Mathf.Max(0f, Vector3.Dot(o - ax, lateral));
                main.Add(new Column { ax = ax, outer = o, ctrl = Vector3.Lerp(straight, curved, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(kCurveFrom, kCurveTo, s))), s = s });
            }
            var web = new List<Column>();
            for (int i = 0; i <= kWebColumns; i++)
            {
                float a = (float)i / kWebColumns;
                Vector3 wax = Along(armPts, a, out _, out _), wout = Vector3.Lerp(neck, Wd, a);
                // a slimmer front web (DigitWing.membraneWebReach, opt-in): its free edge this share of the way from the arm
                // line to the chest-and-neck edge - a slim leading edge along the arm, not a broad sheet to the chest
                if (p.membraneWebReach > 0f && p.membraneWebReach < 1f) wout = Vector3.Lerp(wax, wout, p.membraneWebReach);
                // (fold-safe: the web narrows to nothing at the shoulder over the upper arm's first kWebShoulder of the arm
                // line - riding the arm alone, a full-width flange there stood off the humerus as a blade by the neck)
                if (safe) wout = Vector3.Lerp(wax, wout, Mathf.SmoothStep(0f, 1f, a / kWebShoulder));
                web.Add(new Column { ax = wax, outer = wout, a = a });
            }
            // each root: where the body field reads -0.5 x the root thickness along the column (none: the column is sunk whole)
            float depth = -0.5f * R;
            foreach (List<Column> list in new[] { main, web })
                foreach (Column c in list)
                {
                    if (c.s < 0f || safe) c.ctrl = 0.5f * (c.ax + c.outer);   // straight (the quadratic with its control mid-way; fold-safe: every column - its frames carry a straight column)
                    c.u0 = RootShare(fD, c, depth);
                }
            // fold-safe: each patch's roots smoothed - a column's root share the least within kRootSmooth columns (of its own
            // kind: the plagiopatagium's, or the web's), never shallower: the root only sinks further into the body
            int zw = safe ? kRootSmooth : 0;
            if (zw > 0)
                foreach (List<Column> list in new[] { main, web })
                {
                    var u0 = new float[list.Count];
                    for (int i = 0; i < list.Count; i++) u0[i] = list[i].u0;
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list == main && list[i].s < 0f) continue;
                        float um = u0[i];
                        for (int j = Mathf.Max(0, i - zw); j <= Mathf.Min(list.Count - 1, i + zw); j++) if (!(list == main && list[j].s < 0f)) um = Mathf.Min(um, u0[j]);
                        list[i].u0 = um;
                    }
                }

            // fold-safe: the stations - every other plagiopatagium column from the last finger's (s = 0) to the flank (s = 1): the
            // root (the column's design root carried to the bind by its inner bones, Inner(s)) and the trailing edge's parameter
            int frameFirst = safe && helpers != null ? helpers.FrameFirst(w) : -1;
            if (safe && stationsOnly)
            {
                int c0 = (F - 1) * kGapColumns;   // the last finger's column (s = 0); the plagiopatagium's follow it
                var d = new MembraneFrameDef { wing = w, Stations = kStations, rootBone = new int[kStations * 4], rootW = new float[kStations * 4], rootBind = new Vector3[kStations], tipBone = new int[F], tipLen = new float[F], tau = new float[kStations] };
                for (int k = 0; k < kStations; k++)
                {
                    Column col = main[c0 + 2 * k];
                    float s = k * 2f / kPlagioColumns;
                    W iw = Inner(s);
                    iw.Final(out Vector4 bb, out Vector4 bw);
                    var mx = new Matrix4x4();
                    for (int i = 0; i < 4; i++)
                    {
                        d.rootBone[k * 4 + i] = (int)Comp(bb, i); d.rootW[k * 4 + i] = Comp(bw, i);
                        float wt = Comp(bw, i);
                        if (!(wt > 0f)) continue;
                        Matrix4x4 cb = Vx[(int)Comp(bb, i)] * Bx[(int)Comp(bb, i)].inverse;
                        for (int e = 0; e < 16; e++) mx[e] += cb[e] * wt;
                    }
                    d.rootBind[k] = mx.inverse.MultiplyPoint3x4(col.At(col.u0));
                    d.tau[k] = F - 1 + s;
                }
                for (int k = 0; k < F; k++) { d.tipBone[k] = extra + p.FingerBone(k, S - 1); d.tipLen[k] = flen[k] / S; }
                d.flankBone = thigh; d.flankBind = knee;
                stations = d;
                return;
            }
            if (safe && frameFirst < 0) throw new InvalidOperationException($"{p.id}: membraneFoldSafe without its membrane frames (SkinHelpers)");

            // u: the share along the column from its axis point; ur: from its root to its rim. The anchors mix by ur eased
            // (smoothstep): the root and the rows next to it ride the inner bones as the body there does (they stay out of the
            // flank when it bends), the rim its own.
            W WeightsOf(Column c, float u, float ur)
            {
                float ur0 = ur;
                ur = Mathf.SmoothStep(0f, 1f, ur);
                if (c.fa >= 0) return new W().Add(Chain(c.fa, u * c.reach), 1f - c.f).Add(Chain(c.fb, u * c.reach), c.f);
                if (c.s >= 0f && safe)
                {
                    // fold-safe: the column's two stations (every other column is one), root -> rim linear (unsmoothed ur:
                    // a straight column)
                    int i = Mathf.RoundToInt(c.s * kPlagioColumns), k = i / 2;
                    float f = (i % 2) * 0.5f;
                    int k1 = Mathf.Min(kStations - 1, k + 1);
                    return new W().Add(frameFirst + 2 * k, (1f - f) * (1f - ur0)).Add(frameFirst + 2 * k + 1, (1f - f) * ur0)
                                  .Add(frameFirst + 2 * k1, f * (1f - ur0)).Add(frameFirst + 2 * k1 + 1, f * ur0);
                }
                if (c.s >= 0f)
                {
                    W anchor = new W().Add(Inner(c.s), 1f - ur).Add(Outer(c.s), ur);
                    float lam = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(c.s / kBlendSpar));
                    return new W().Add(Chain(F - 1, u), 1f - lam).Add(anchor, lam);
                }
                return new W().Add(ArmAt(c.a), 1f - ur).Add(Edge(c.a), ur);
            }

            float Thick(int patch, Vector3 x, float ur)
            {
                if (patch == Web) return Mathf.Lerp(R, Mathf.Max(L, taper * R), ur);
                float hb = R * (1f - (1f - taper) * ur);
                float along = SegParam(x, Wd, tip[0], out float e0);
                float hl = L > 0f ? L * Mathf.Lerp(1f, kLeadTip, along) * (1f - Mathf.SmoothStep(0f, 1f, e0 / (kLeadWidth * L))) : 0f;
                float hr = 0f;
                for (int k = 0; k < F; k++)
                {
                    float uk = SegParam(x, Wd, tip[k], out float ek);
                    float rk = p.JointRadius(k, uk * S);
                    hr = Mathf.Max(hr, 2f * rk * (1f - Mathf.SmoothStep(0f, 1f, ek / (kRidgeWidth * rk))));
                }
                float pw = kSoftMaxPower;
                return Mathf.Pow(Mathf.Pow(hb, pw) + Mathf.Pow(hl, pw) + Mathf.Pow(hr, pw), 1f / pw);
            }

            // ---- the vertices (design pose), patch by patch
            var pos = new List<Vector3>(); var outward = new List<Vector3>(); var ws4 = new List<W>();
            var uu = new List<float>(); var vv = new List<float>(); var dors = new List<float>(); var thick = new List<float>();
            var tris = new List<int>();
            for (int patch = 0; patch < 2; patch++)
            {
                List<Column> list = patch == Main ? main : web;
                int nc = list.Count;
                // mid-surface, thickness, weights per (column, row)
                var M = new Vector3[nc, kRows + 1];
                var H = new float[nc, kRows + 1];
                var Wt = new W[nc, kRows + 1];
                var arc = new float[nc, kRows + 1];
                for (int c = 0; c < nc; c++)
                {
                    Column col = list[c];
                    for (int i = 0; i <= kRows; i++)
                    {
                        float ur = (float)i / kRows, u = col.u0 + (1f - col.u0) * ur;
                        M[c, i] = col.At(u);
                        H[c, i] = Thick(patch, M[c, i], ur);
                        Wt[c, i] = WeightsOf(col, u, ur);
                        arc[c, i] = i == 0 ? 0f : arc[c, i - 1] + (M[c, i] - M[c, i - 1]).magnitude;
                    }
                }
                // the sheet's normal (toward the girdle's up), the rim's outward direction
                var N = new Vector3[nc, kRows + 1];
                for (int c = 0; c < nc; c++)
                    for (int i = 0; i <= kRows; i++)
                    {
                        Vector3 dt = M[c, Mathf.Min(kRows, i + 1)] - M[c, Mathf.Max(0, i - 1)];
                        Vector3 dc = M[Mathf.Min(nc - 1, c + 1), i] - M[Mathf.Max(0, c - 1), i];
                        Vector3 n = Vector3.Cross(dc, dt);
                        if (Vector3.Dot(n, up) < 0f) n = -n;
                        N[c, i] = Unit(n, up);
                    }
                int rolls = patch == Main ? kRoll : 0;
                cols[patch] = nc + rolls;
                first[patch] = pos.Count;
                for (int cc = 0; cc < nc + rolls; cc++)
                {
                    int c = Mathf.Max(0, cc - rolls);
                    // the roll: column 0 rolled toward the leading side, phi = 90 deg (the edge) .. 90 / kRoll
                    float phi = cc < rolls ? 0.5f * Mathf.PI * (rolls - cc) / rolls : 0f;
                    var mid = new Vector3[kRows + 1]; var hh = new float[kRows + 1]; var nn = new Vector3[kRows + 1];
                    for (int i = 0; i <= kRows; i++)
                    {
                        Vector3 lead = Unit(-(M[Mathf.Min(nc - 1, 1), i] - M[0, i]), -Vector3.forward);
                        lead = Unit(lead - N[c, i] * Vector3.Dot(lead, N[c, i]), lead);
                        mid[i] = M[c, i] + lead * (round * 0.5f * H[c, i] * Mathf.Sin(phi));
                        hh[i] = H[c, i] * Mathf.Cos(phi);
                        nn[i] = N[c, i];
                    }
                    Vector3 eo = mid[kRows] - mid[kRows - 1];
                    eo = Unit(eo - nn[kRows] * Vector3.Dot(eo, nn[kRows]), Unit(list[c].outer - list[c].ax, Vector3.forward));
                    float colV = (float)cc / Mathf.Max(1, nc + rolls - 1);
                    void Add(Vector3 x, Vector3 o, int row, float dorsal, float h)
                    {
                        pos.Add(x); outward.Add(o); ws4.Add(Wt[c, row]); uu.Add(arc[c, row]); vv.Add(colV); dors.Add(dorsal); thick.Add(h);
                    }
                    for (int i = 0; i <= kRows; i++) Add(mid[i] + nn[i] * (0.5f * hh[i]), nn[i], i, 1f, H[c, i]);
                    for (int k = 1; k < kCap; k++)
                    {
                        float th = Mathf.PI * k / kCap;
                        Vector3 o = nn[kRows] * Mathf.Cos(th) + eo * Mathf.Sin(th);
                        Add(mid[kRows] + nn[kRows] * (0.5f * hh[kRows] * Mathf.Cos(th)) + eo * (round * 0.5f * H[c, kRows] * Mathf.Sin(th)), o, kRows, Mathf.Cos(th), H[c, kRows]);
                    }
                    for (int i = kRows; i >= 0; i--) Add(mid[i] - nn[i] * (0.5f * hh[i]), -nn[i], i, -1f, H[c, i]);
                }
                // stitch neighbouring columns, each triangle wound to its vertices' outward directions
                int prof = Profile;
                for (int c = 0; c + 1 < cols[patch]; c++)
                    for (int k = 0; k + 1 < prof; k++)
                    {
                        int a = first[patch] + c * prof + k, b = a + 1, d = a + prof, e = d + 1;
                        Tri(pos, outward, tris, a, b, e);
                        Tri(pos, outward, tris, a, e, d);
                    }
            }

            // ---- to the bind: (sum w_i Design_i Bind_i^-1)^-1 x the design point (the renderer's sum w_i Pose_i Bind_i^-1 then
            // gives the design point back at the design pose); normals from the bind's triangles
            int nv = pos.Count;
            Pos = new Vector3[nv]; Nrm = new Vector3[nv]; Bones = new Vector4[nv]; Weights = new Vector4[nv]; Embedded = new bool[nv];
            DesignPos = pos.ToArray(); Thickness = thick.ToArray(); U = uu.ToArray(); Vv = vv.ToArray(); Dorsal = dors.ToArray();
            var carry = new Dictionary<int, Matrix4x4>();
            Matrix4x4 Carry(int b)
            {
                if (!carry.TryGetValue(b, out Matrix4x4 x)) { x = Vx[b] * Bx[b].inverse; carry[b] = x; }
                return x;
            }
            for (int v = 0; v < nv; v++)
            {
                ws4[v].Final(out Bones[v], out Weights[v]);
                var mx = new Matrix4x4();
                for (int i = 0; i < 4; i++)
                {
                    float wt = Comp(Weights[v], i);
                    if (!(wt > 0f)) continue;
                    Matrix4x4 cb = Carry((int)Comp(Bones[v], i));
                    for (int e = 0; e < 16; e++) mx[e] += cb[e] * wt;
                }
                Pos[v] = mx.inverse.MultiplyPoint3x4(pos[v]);
                Embedded[v] = fD.Eval(pos[v]) < kEmbedded;
            }
            Tris = tris.ToArray();
            var acc = new Vector3[nv];
            for (int i = 0; i < Tris.Length; i += 3)
            {
                int a = Tris[i], b = Tris[i + 1], c = Tris[i + 2];
                Vector3 fn = Vector3.Cross(Pos[b] - Pos[a], Pos[c] - Pos[a]);
                acc[a] += fn; acc[b] += fn; acc[c] += fn;
            }
            // vertices at one place (the roll's edge: top and bottom meet) share their normal
            var weld = new Dictionary<(int, int, int), Vector3>();
            (int, int, int) Key(Vector3 x) => (Mathf.RoundToInt(x.x * 1e6f), Mathf.RoundToInt(x.y * 1e6f), Mathf.RoundToInt(x.z * 1e6f));
            for (int v = 0; v < nv; v++) { var k = Key(Pos[v]); weld.TryGetValue(k, out Vector3 s); weld[k] = s + acc[v]; }
            for (int v = 0; v < nv; v++)
            {
                // the design's outward direction carried to the bind (the fallback where the faces cancel)
                Vector3 fb = outward[v];
                Nrm[v] = Unit(weld[Key(Pos[v])], fb);
            }
        }

        // The triangle (a, b, c) wound so its face agrees with its vertices' outward directions (design pose); a degenerate
        // one is dropped.
        static void Tri(List<Vector3> pos, List<Vector3> outward, List<int> tris, int a, int b, int c)
        {
            Vector3 fn = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
            if (!(fn.sqrMagnitude > 1e-16f)) return;
            if (Vector3.Dot(fn, outward[a] + outward[b] + outward[c]) < 0f) { int t = b; b = c; c = t; }
            tris.Add(a); tris.Add(b); tris.Add(c);
        }

        // The share along the column where the field first reads >= depth (the root sunk at depth); 0 if ax already does,
        // 1 if no point does (a column sunk whole).
        static float RootShare(SkinField f, Column c, float depth)
        {
            if (f.Eval(c.ax) >= depth) return 0f;
            float len = (c.outer - c.ax).magnitude + (c.ctrl - c.ax).magnitude;
            if (!(len > 1e-6f)) return 1f;
            int n = Mathf.Clamp(Mathf.CeilToInt(len / 0.002f), 4, 2000);
            float prev = 0f;
            for (int i = 1; i <= n; i++)
            {
                float u = (float)i / n;
                if (f.Eval(c.At(u)) >= depth)
                {
                    float lo = prev, hi = u;
                    for (int it = 0; it < 20; it++)
                    {
                        float mid = 0.5f * (lo + hi);
                        if (f.Eval(c.At(mid)) >= depth) hi = mid; else lo = mid;
                    }
                    return hi;
                }
                prev = u;
            }
            return 1f;
        }

        // The design pose: the bind with every wing arm laid as a glide's (level; the upper arm swept back, the forearm
        // forward), the wing's hand posed spread by the wing (CreatureWings.PoseBetween, fold 0) and the DigitWing's fingers
        // laid on it (DigitWing.LayFingers). The bind's fingers are these carried rigidly with the forearm
        // (DigitWing.WriteBindBones), so a vertex mixing the forearm, the fingers and the spine carries to the bind nearly
        // rigidly.
        internal static Matrix4x4[] DesignPose(CreatureSpecies sp, WingSpec[] wings, CreatureSim rest, Matrix4x4[] bind, DigitWing p, int partIndex)
        {
            var V = (Matrix4x4[])bind.Clone();
            var cw = new CreatureWings(sp, wings, rest.Joints, rest.Rotations, 1f);
            bool star = ImplicitSkin.Of(sp) is ImplicitSkin sk && sk.starBind;
            for (int w = 0; w < cw.Count; w++)
            {
                // (opt-in) the star bind: the membrane is designed on the bind's own spread arm
                if (star) { ImplicitSkin.StarArm(sp, wings, cw, w); continue; }
                LegSpec arm = sp.legs[wings[w].leg];
                cw.FlightWristTarget(w, out Vector3 S);
                Quaternion r = rest.Rotations[arm.attachJoint];
                Vector3 outward = r * (Vector3.right * cw.Side(w)), back = r * Vector3.back;
                float a = kDesignUpperSweepDeg * Mathf.Deg2Rad, b = kDesignForeSweepDeg * Mathf.Deg2Rad;
                Vector3 E = S + (outward * Mathf.Cos(a) + back * Mathf.Sin(a)) * arm.upperLength;
                Vector3 W = E + (outward * Mathf.Cos(b) - back * Mathf.Sin(b)) * arm.lowerLength;
                cw.PoseBetween(w, S, E, W, 0f, 1f);
            }
            cw.WriteBones(V, 0);
            IReadOnlyList<CreaturePart> parts = KitView.Parts(sp);
            int wi = PteroWing.WingIndex(parts, partIndex);
            p.LayFingers(V, sp, wi, sp.Layout.Start(partIndex) + p.FlightBones);
            return V;
        }

        // ------------------------------------------------------------ emit

        // Into the emitter: four-bone vertices (the shader's _CREATURE_FOUR_BONES path), the membrane's layer, uv0 = (metres
        // from the root along the column, the column's share across the patch), dorsal +1 on top, -1 below.
        public void Emit(PartMeshEmitter m)
        {
            int b0 = m.VertexCount;
            for (int v = 0; v < Pos.Length; v++)
            {
                SkinWeights.Encode(Bones[v], Weights[v], out Vector4 skin, out Vector4 extra);
                m.Vertex4(Pos[v], Nrm[v], U[v], Vv[v], PartMeshEmitter.PartMembrane, Dorsal[v], skin, extra);
            }
            for (int i = 0; i < Tris.Length; i += 3) m.Tri(b0 + Tris[i], b0 + Tris[i + 1], b0 + Tris[i + 2], false);
        }
    }
}
