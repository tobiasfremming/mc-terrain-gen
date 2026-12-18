// Creature kit (Vesper skin, task 2 fix round 1): SkinHelpers - the half-rotation helper bones of an ImplicitSkin, the usual
// cure for linear-blend collapse at a joint. One virtual bone per limb the skin covers at its girdle (each shoulder, each
// hip): at the limb root's position, its rotation the slerp halfway between the girdle's spine frame (the spine joint the
// limb hangs from) and the limb root's frame; and one at each of the limb's own joints (elbow / knee, a DrakeLeg's hock),
// halfway between the upper and the lower bone. A fillet vertex that blends the girdle and the limb root hands the shared part
// of its weight to the helper (SkinWeights), so a 50/50 armpit vertex rides one frame turned half the way instead of the
// average of two matrices 140 deg apart (which shrinks and folds).
// The helpers are appended after the species' own bones (index BoneCount + k): KitRender counts them in the renderer's
// bones per individual and their bind poses; CreatureRenderer writes them each frame after the body's bones (Write: no
// allocation). Opt-in: null for a species without an ImplicitSkin, and nothing anywhere changes.
// Membrane frames (opt-in, DigitWing.membraneFoldSafe; mesh fix 2026-10-23): after the joint helpers, per such wing a row of
// stations along its plagiopatagium, two bones each - a root frame on the membrane's inner line and a rim frame on its
// trailing edge, both turned to the membrane's own local frame (the column root -> rim, its normal from the neighbouring
// stations). The roots ride the arm / spine bones like the shell's root rows (their bind points carried by those bones),
// the rim is the trailing edge's Catmull-Rom through the posed finger tips and the flank point - the curve ThickMembrane
// builds the rim on - so a plagiopatagium vertex mixes two frames turned alike (a straight column from root to rim, the
// thickness along the local normal) instead of an arm bone and a finger tip 90-150 deg apart (whose linear blend folded
// the folded wing over itself) or a far finger bone's lever arm (the fin at the shoulder in flight).
using System.Collections.Generic;
using UnityEngine;

namespace CreatureKit
{
    public sealed class SkinHelpers
    {
        public readonly int First;          // the first helper's bone index (= the species' BoneCount)
        public readonly int BodyFirst;      // the spine's first bone
        public readonly int BodyCount;      // spine bones (joints)
        readonly int[] girdle, root;

        public int Count => girdle.Length;
        // membrane frame bones after the joint helpers (index First + Count + ...; 0 without)
        public int Frames { get; private set; }
        public int Girdle(int k) => girdle[k];
        public int Root(int k) => root[k];
        // the bones per individual with the helpers
        public int TotalBones => First + girdle.Length + Frames;

        // helpers [0, Girdles) are girdle helpers (their parent side is the whole spine); the rest are limb joints (their
        // parent side is the one bone Girdle(k))
        public readonly int Girdles;

        SkinHelpers(int first, int bodyFirst, int bodyCount, int[] g, int[] r, int girdles)
        {
            First = first; BodyFirst = bodyFirst; BodyCount = bodyCount; girdle = g; root = r; Girdles = girdles;
            invA = new Quaternion[g.Length]; invB = new Quaternion[g.Length];
        }

        // the bind rotations of each helper's two bones, inverted: a bone's turn from its bind is R(pose) x invBind
        readonly Quaternion[] invA, invB;
        // the lower bone's bind rotation and its bind axis (+Z, along the bone)
        Quaternion[] bindB;
        // a lower bone whose roll is kept (a DrakeLeg's foot: the toes ride its roll)
        bool[] keep;
        Vector3[] axisB;

        void SetBind(Matrix4x4[] bind)
        {
            for (int k = 0; k < girdle.Length; k++)
            {
                invA[k] = Quaternion.Inverse(Rot(bind[girdle[k]]));
                invB[k] = Quaternion.Inverse(Rot(bind[root[k]]));
            }
            bindB = new Quaternion[girdle.Length]; axisB = new Vector3[girdle.Length];
            for (int k = 0; k < girdle.Length; k++) { bindB[k] = Rot(bind[root[k]]); axisB[k] = bindB[k] * Vector3.forward; }
        }

        // Is bone b on helper k's parent side (the spine for a girdle helper, the upper bone for a limb joint)?
        public bool Parent(int k, int b) => k < Girdles ? IsBody(b) : b == girdle[k];

        // The helpers of a species' runtime: one per two-bone limb (Leg2Bone, DrakeLeg) its ImplicitSkin lists, in part
        // order. Null without an ImplicitSkin (or without a body or such a limb).
        public static SkinHelpers For(CreatureSpecies runtime)
        {
            runtime = runtime.Compiled != null ? runtime.Compiled.Runtime : runtime;
            ImplicitSkin skin = ImplicitSkin.Of(runtime);
            if (skin == null) return null;
            IReadOnlyList<CreaturePart> parts = KitView.Parts(runtime);
            int[] ordinal = KitView.Ordinals(parts);
            int body = -1;
            for (int i = 0; i < parts.Count; i++) if (parts[i].Kind == PartKind.Body) { body = i; break; }
            if (body < 0) return null;
            int b0 = runtime.Layout.Start(body);
            var g = new List<int>(); var r = new List<int>();
            var mids = new List<int>(); var midr = new List<int>();
            for (int i = 0; i < parts.Count; i++)
            {
                if (!(parts[i] is Leg2Bone || parts[i] is DrakeLeg) || skin.BlendOf(parts[i].id) < 0f) continue;
                int l = ordinal[i];
                if (l < 0 || runtime.legs == null || l >= runtime.legs.Length || runtime.legs[l].IsArthropod) continue;
                g.Add(b0 + runtime.legs[l].attachJoint);
                r.Add(runtime.LegBone(l, 0));
                // the limb's own joints: the elbow / knee (upper -> lower), and a DrakeLeg's hock (lower -> foot: its
                // metatarsus' primitives span the two)
                mids.Add(runtime.LegBone(l, 0)); midr.Add(runtime.LegBone(l, 1));
                if (parts[i] is DrakeLeg) { mids.Add(runtime.LegBone(l, 1)); midr.Add(-1 - runtime.LegBone(l, 2)); }   // < 0: keep its roll
            }
            if (g.Count == 0) return null;
            int girdles = g.Count;
            g.AddRange(mids);
            var keepRoll = new bool[g.Count];
            for (int k = 0; k < midr.Count; k++) { if (midr[k] < 0) { keepRoll[girdles + k] = true; midr[k] = -1 - midr[k]; } }
            r.AddRange(midr);
            var h = new SkinHelpers(runtime.BoneCount, b0, runtime.JointCount, g.ToArray(), r.ToArray(), girdles) { keep = keepRoll };
            Matrix4x4[] bind = CreatureRestPose.BoneWorld(runtime);
            h.SetBind(bind);
            // the membrane frames (opt-in): each such DigitWing's stations, laid out by ThickMembrane on these joint helpers
            for (int i = 0; i < parts.Count; i++)
            {
                if (!(parts[i] is DigitWing dw) || !dw.membraneFoldSafe || !(dw.membraneRootThickness > 0f)) continue;
                MembraneFrameDef def = ThickMembrane.Stations(PartMeshEmitter.ForBind(runtime), dw, i, h);
                if (def != null) h.AddFrames(def, bind);
            }
            return h;
        }

        // ------------------------------------------------------------ membrane frames

        sealed class FrameSet
        {
            public int first, K, F;
            public int[] rootBone; public float[] rootW; public Vector3[] rootLocal;   // K x 4
            public int[] tipBone; public Vector3[] tipLocal;                         // F
            public int flankBone; public Vector3 flankLocal;
            public float[] tau;                                                     // K
            public Vector3[] r, rim, e;                                             // scratch (K, K, F + 3)
        }
        readonly List<FrameSet> frames = new List<FrameSet>();
        readonly List<int> frameOf = new List<int>();

        // The first frame bone of a wing's stations (root k = this + 2k, rim k = this + 2k + 1); -1 without.
        public int FrameFirst(int wing) => wing >= 0 && wing < frameOf.Count ? frameOf[wing] : -1;

        void AddFrames(MembraneFrameDef d, Matrix4x4[] bindOwn)
        {
            // the bind of every bone a root may ride: the species' own and the joint helpers (Write on the bind)
            var bind = new Matrix4x4[First + girdle.Length];
            System.Array.Copy(bindOwn, bind, bindOwn.Length);
            WriteJoints(bind, 0);
            var f = new FrameSet { first = First + girdle.Length + Frames, K = d.Stations, F = d.tipBone.Length };
            f.rootBone = (int[])d.rootBone.Clone(); f.rootW = (float[])d.rootW.Clone(); f.rootLocal = new Vector3[d.rootBone.Length];
            for (int k = 0; k < d.Stations; k++)
                for (int i = 0; i < 4; i++)
                {
                    int b = d.rootBone[k * 4 + i];
                    f.rootLocal[k * 4 + i] = bind[b].inverse.MultiplyPoint3x4(d.rootBind[k]);
                }
            f.tipBone = (int[])d.tipBone.Clone(); f.tipLocal = new Vector3[f.F];
            for (int k = 0; k < f.F; k++) f.tipLocal[k] = new Vector3(0f, 0f, d.tipLen[k]);
            f.flankBone = d.flankBone; f.flankLocal = bind[d.flankBone].inverse.MultiplyPoint3x4(d.flankBind);
            f.tau = (float[])d.tau.Clone();
            f.r = new Vector3[f.K]; f.rim = new Vector3[f.K]; f.e = new Vector3[f.F + 3];
            while (frameOf.Count <= d.wing) frameOf.Add(-1);
            frameOf[d.wing] = f.first;
            frames.Add(f);
            Frames += 2 * f.K;
        }

        // the trailing edge: a Catmull-Rom through e[1 .. F + 1] (e[0], e[F + 2] carried straight on), t in 0..F
        static Vector3 Edge(Vector3[] e, int F, float t)
        {
            int i = Mathf.Clamp((int)t, 0, F - 1);
            float x = t - i, x2 = x * x, x3 = x2 * x;
            Vector3 p0 = e[i], p1 = e[i + 1], p2 = e[i + 2], p3 = e[i + 3];
            return 0.5f * (2f * p1 + (p2 - p0) * x + (2f * p0 - 5f * p1 + 4f * p2 - p3) * x2 + (3f * p1 - p0 - 3f * p2 + p3) * x3);
        }

        // The frames from the bones in dst (the joint helpers already written): allocation-free.
        void WriteFrames(Matrix4x4[] dst, int offset)
        {
            for (int n = 0; n < frames.Count; n++)
            {
                FrameSet f = frames[n];
                int K = f.K, F = f.F;
                for (int k = 0; k < K; k++)
                {
                    Vector3 p = Vector3.zero;
                    for (int i = 0; i < 4; i++)
                    {
                        float w = f.rootW[k * 4 + i];
                        if (w > 0f) p += w * dst[offset + f.rootBone[k * 4 + i]].MultiplyPoint3x4(f.rootLocal[k * 4 + i]);
                    }
                    f.r[k] = p;
                }
                for (int k = 0; k < F; k++) f.e[k + 1] = dst[offset + f.tipBone[k]].MultiplyPoint3x4(f.tipLocal[k]);
                Matrix4x4 fl = dst[offset + f.flankBone];
                f.e[F + 1] = fl.MultiplyPoint3x4(f.flankLocal);
                f.e[0] = 2f * f.e[1] - f.e[2];
                f.e[F + 2] = 2f * f.e[F + 1] - f.e[F];
                for (int k = 0; k < K; k++) f.rim[k] = Edge(f.e, F, f.tau[k]);
                float sc = new Vector3(fl.m00, fl.m10, fl.m20).magnitude;
                var scale = new Vector3(sc, sc, sc);
                Vector3 nPrev = Vector3.up;
                for (int k = 0; k < K; k++)
                {
                    // the station's frame: forward along its column (root -> rim), up the membrane's normal there (across x
                    // column; across from the neighbouring stations' roots and rims)
                    int a = Mathf.Max(0, k - 1), b = Mathf.Min(K - 1, k + 1);
                    Vector3 across = (f.r[b] - f.r[a]) + (f.rim[b] - f.rim[a]);
                    Vector3 col = f.rim[k] - f.r[k];
                    if (col.sqrMagnitude < 1e-12f) col = (f.rim[b] + f.rim[a] - f.r[b] - f.r[a]);
                    Vector3 nn = Vector3.Cross(across, col);
                    if (nn.sqrMagnitude < 1e-14f) nn = nPrev;
                    nPrev = nn;
                    Quaternion q = col.sqrMagnitude > 1e-14f ? Quaternion.LookRotation(col, nn) : Quaternion.identity;
                    dst[offset + f.first + 2 * k] = Matrix4x4.TRS(f.r[k], q, scale);
                    dst[offset + f.first + 2 * k + 1] = Matrix4x4.TRS(f.rim[k], q, scale);
                }
            }
        }

        // The helpers from the bones already in dst[offset .. offset + First): at the lower bone's origin (the joint), turned
        // by half the way from the parent bone's turn to the lower bone's (each turn = its rotation now x its bind
        // rotation's inverse; slerp 0.5), the parent's scale. In the bind both turns are the identity, so a helper's bind
        // is an unturned frame at the joint and its skin matrix turns the vertex about the joint by exactly that half-way
        // turn. Allocation-free (per frame).
        public void Write(Matrix4x4[] dst, int offset)
        {
            WriteJoints(dst, offset);
            if (frames.Count > 0) WriteFrames(dst, offset);
        }

        void WriteJoints(Matrix4x4[] dst, int offset)
        {
            // first the limb bones untwisted (girdle pairs first, then each joint on its corrected parent): a lower bone's
            // turn relative to its parent's keeps only its swing - the turn carrying its bind axis onto its axis now - and
            // drops the roll about the bone. The sim's limb frames take their roll from a pole projection (a wing arm
            // raised to the top of the stroke rolled its humerus ~250 deg from the bind and the forearm ~290 against it),
            // which a round limb never shows but its fillets and joint creases tear on. The bone's axis and origin are
            // unchanged; only the skin's limb bones (covered by it) are rewritten - not a DrakeLeg's foot, whose roll its toes ride.
            for (int k = 0; k < girdle.Length; k++)
            {
                if (keep != null && keep[k]) continue;
                Matrix4x4 a = dst[offset + girdle[k]], b = dst[offset + root[k]];
                Quaternion ga = Rot(a) * invA[k], gb = Rot(b) * invB[k];
                Quaternion l = Quaternion.Inverse(ga) * gb;
                Vector3 ax = axisB[k];
                float dot = l.x * ax.x + l.y * ax.y + l.z * ax.z;
                Quaternion tw = new Quaternion(ax.x * dot, ax.y * dot, ax.z * dot, l.w);
                float tl = Mathf.Sqrt(tw.x * tw.x + tw.y * tw.y + tw.z * tw.z + tw.w * tw.w);
                if (!(tl > 1e-9f)) continue;   // a half turn swing: no twist defined, keep the bone
                tw = new Quaternion(tw.x / tl, tw.y / tl, tw.z / tl, tw.w / tl);
                Quaternion swing = l * Quaternion.Inverse(tw);
                float s = new Vector3(b.m00, b.m10, b.m20).magnitude;
                dst[offset + root[k]] = Matrix4x4.TRS(new Vector3(b.m03, b.m13, b.m23), ga * swing * bindB[k], new Vector3(s, s, s));
            }
            for (int k = 0; k < girdle.Length; k++)
            {
                Matrix4x4 a = dst[offset + girdle[k]], b = dst[offset + root[k]];
                Quaternion q = Quaternion.Slerp(Rot(a) * invA[k], Rot(b) * invB[k], 0.5f);
                float s = new Vector3(a.m00, a.m10, a.m20).magnitude;
                dst[offset + First + k] = Matrix4x4.TRS(new Vector3(b.m03, b.m13, b.m23), q, new Vector3(s, s, s));
            }
        }

        // the rotation of a rotation x uniform scale matrix (its columns normalised)
        static Quaternion Rot(in Matrix4x4 m)
        {
            Vector3 z = new Vector3(m.m02, m.m12, m.m22), y = new Vector3(m.m01, m.m11, m.m21);
            return Quaternion.LookRotation(z, y);
        }

        // Is bone b a spine bone?
        public bool IsBody(int b) => b >= BodyFirst && b < BodyFirst + BodyCount;
    }
}

namespace CreatureKit
{
    // A DigitWing's membrane frame stations (ThickMembrane.Stations -> SkinHelpers): per station its root's bind point and
    // the (up to four) bones and weights that carry it, and its trailing edge parameter; the edge's control points (each
    // finger's last bone and its segment length: the tip; the flank point on its bone).
    public sealed class MembraneFrameDef
    {
        public int wing, Stations;
        public int[] rootBone; public float[] rootW;   // Stations x 4
        public Vector3[] rootBind;                      // Stations
        public int[] tipBone; public float[] tipLen;    // per finger
        public int flankBone; public Vector3 flankBind;
        public float[] tau;                             // Stations: 0 .. F (finger k's tip at k, the flank at F)
    }
}
