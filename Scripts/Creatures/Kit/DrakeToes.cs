// Creature kit (Vesper rev 3 task 2b; the user: "bones for the hind feet"): DrakeToes - the toe bones of a DrakeLeg's
// foot, for a skeleton-first species (F3 draws them; the skin is lofted on them later). The DrakeLeg at the same socket
// (attach joint and side; mirror makes the pair) is the foot: its `toes` forward toes and its hallux, laid exactly where
// DrakeLeg.EmitFoot draws them (the same numbers: the foot bone's frame - origin the contact point, +Y the ground normal,
// +Z the heading - turned out by kFootYawDeg, the toes' ground hung Hock below the hock the sim draws):
//   forward toes   from the ball (the metatarsus' lower end, footLength-sized) fanned +-kFanDeg, lying with their
//                  underside on the ground (a knuckle arch of a quarter of the root radius), the middle one longest
//   hallux         a short toe from the back of the metatarsus' lower end, pointing back and in, off the ground
// Each digit is `segments` bones (block Chain, after the legacy blocks: no shipped index moves), joint radii tapering
// from the toe's root radius to 0.6 x it. Rigid with the foot bone (it peels with the step: CreatureLegs.ToePeel). No mesh
// of its own (DrakeLeg's foot draws the toes; the kit's Layout check leaves these bones bare) - unless the species has an
// ImplicitSkin (Vesper skin task 3): then every digit is a closed tube through its joints (LimbLoft, each ring rigid to its
// bone) with a small keratin claw at the tip.
// Stage Late; the joints are laid in WriteBones on the foot bone as it stands in the bone array (DigitWing's way).
// Allocation-free after construction; main thread.
using System;
using UnityEngine;

namespace CreatureKit
{
    [Serializable]
    [Part("DrakeToes", PartKind.Chain, Bones = "(DrakeLeg.toes + hallux) x segments",
          Summary = "The toe bones of a DrakeLeg's foot (the DrakeLeg at the same joint and side): its forward toes fanned from the ball and lying on the ground, its hallux off the ground behind, each a chain of `segments` bones laid where DrakeLeg's mesh draws the toes, rigid with the foot bone; joint radii for the future skin, drawn by F3. No mesh of its own (DrakeLeg's foot draws the toes) unless the species has an ImplicitSkin.",
          System = "DrakeToesRuntime (part runtime, stage Late: posed on the foot bone)", MaterialLayers = new[] { 0, 2 }, KitOnly = true,
          UseWhen = "skeleton-first species standing on DrakeLegs (Vesper): the toes as bones the skin is lofted on later")]
    public sealed class DrakeToes : CreaturePart
    {
        [Param(ParamUnit.Count, "bones per toe (the hallux too)", Min = 1, Max = 4, Default = "2")]
        public int segments = 2;
        [Param(ParamUnit.Metres, "a forward toe's root radius (the hallux 0.8 x it); 0 = DrakeLeg's mesh rule, max(0.42 x lowerRadius, 0.05 x footLength)", Min = 0f, Default = "0")]
        public float toeRadius;
        [Param(ParamUnit.Metres, "the middle forward toe's length (the others and the hallux in proportion); 0 = DrakeLeg's mesh rule, 0.62 x footLength", Min = 0f, Default = "0")]
        public float toeLength;
        [Param(ParamUnit.Flag, "the toes spring straight from the leg's end (the foot point F3 draws the leg to: the bottom of the metatarsus) - no ball ahead of it; the forward toes rise from it onto the ground within their first third, the hallux runs back and a little up from it. Off = DrakeLeg's mesh layout (the toes from the ball)")]
        public bool atLegEnd;
        // (opt-in, dragon legs 2026-10-26: the toes match the organic leg) a stronger taper and knuckle pads
        [Param(ParamUnit.Fraction, "the tip's radius as a share of the toe's root radius (0 = 0.6)", Min = 0f, Max = 1f, Default = "0")]
        public float tipRatio;
        [Param(ParamUnit.Fraction, "with an ImplicitSkin: a pad under each toe joint, bulging the underside by this share of the joint's radius, and a leaner ring between joints so the knuckles read (0 = off: one ring per joint)", Min = 0f, Max = 1f, Default = "0")]
        public float knucklePad;
        // (opt-in, Wingwalker 2026-10-29: "the mesh isn't following the last parts of the skeleton") the metatarsus as a bone
        [Param(ParamUnit.Flag, "one more bone after the digits: the metatarsus, from the hock (the shin bone's end) to the leg's end (the foot bone's origin) as the sim draws them - DrakeLeg's foot skins its metatarsus to it when its hock leans or rolls (the foot bone is flat on the ground and the shin's frame twists: neither carries the metatarsus)")]
        public bool metatarsusBone;
        // (opt-in, Wingwalker 2026-10-30: in the landing's touchdown the toes came apart from the drawn leg and sat on the ground)
        [Param(ParamUnit.Flag, "the toes root at the drawn leg's end - the foot bone's origin (where the metatarsus bone ends; the hock: the shin bone's end) - instead of the gait's LegState foot and ankle, which a flight's touchdown does not update while it draws the legs (and a swing's toe peel moves the drawn foot off). Off = the gait's points")]
        public bool rootAtFootBone;

        public const int MaxSegments = 4;
        public int Segments => Mathf.Clamp(segments, 1, MaxSegments);

        // The DrakeLeg this foot belongs to (same attach joint and side), or null.
        internal DrakeLeg LegOf(System.Collections.Generic.IReadOnlyList<CreaturePart> parts)
        {
            DrakeLeg found = null;
            for (int i = 0; i < parts.Count; i++)
                if (parts[i] is DrakeLeg d && d.at.joint == at.joint && d.at.side == at.side) { if (found != null) return null; found = d; }
            return found;
        }

        public override int BoneCount(in SpeciesCtx c)
        {
            DrakeLeg d = LegOf(c.Parts);
            return d == null ? 0 : (d.toes + (d.hallux ? 1 : 0)) * Segments + (metatarsusBone ? 1 : 0);
        }

        public override string Validate(in SpeciesCtx c)
        {
            if (c.Soft) return $"{id}: DrakeToes belong to a DrakeLeg on a spine body";
            if (LegOf(c.Parts) == null) return $"{id}: no single DrakeLeg at joint {at.joint}, side {at.side} (the toes are that leg's foot)";
            if (segments < 1 || segments > MaxSegments) return $"{id}: segments must be 1..{MaxSegments}";
            if (toeRadius < 0f) return $"{id}: toeRadius must be >= 0";
            if (toeLength < 0f) return $"{id}: toeLength must be >= 0";
            if (!(tipRatio >= 0f && tipRatio <= 1f)) return $"{id}: tipRatio must be in 0..1 (0 = 0.6)";
            if (!(knucklePad >= 0f && knucklePad <= 1f)) return $"{id}: knucklePad must be in 0..1";
            return null;
        }

        static bool HasSkin(in SpeciesCtx c)
        {
            for (int i = 0; i < c.Parts.Count; i++) if (c.Parts[i] is ImplicitSkin) return true;
            return false;
        }

        // With an ImplicitSkin: every digit a closed tube (a pole sunk half its root radius behind the root, a ring at each
        // joint in its bone's frame - the tip's on the last bone - and a pole kTipOut x the tip's radius past it), each ring
        // rigid to its bone, and a small claw (LimbLoft.Claw) on the last bone curling down from the tip. The bind's joints
        // are the rest sim's (DrakeToesRuntime, posed when the bind bones were written). Without the skin: nothing.
        const int kAround = 8, kClawAround = 6;
        const float kTipOut = 0.5f, kClawRadius = 0.8f, kClawLength = 2.5f, kClawCurlDeg = 50f, kClawFlat = 0.6f;

        public override void EmitMesh(PartMeshEmitter m, in PartCtx c)
        {
            if (ImplicitSkin.Of(m.Species) == null || m.Rest == null || m.Rest.PartRuntimes == null) return;
            if (ImplicitSkin.DrawsModel(m.Species)) return;   // the model's own mesh draws the toes
            int first = m.Species.Layout.Start(c.Index);
            DrakeToesRuntime rt = null;
            foreach (IPartRuntime r in m.Rest.PartRuntimes) if (r is DrakeToesRuntime x && x.FirstBone == first) rt = x;
            if (rt == null || !rt.Posed) return;
            Matrix4x4[] b = m.Bones;
            int S = rt.Segments;
            // (ImplicitSkin.starBind) the bind turned the hind limb away from the rest sim's stance: its toes' rest joints
            // carried by the toe bone's turn from the rest to the bind (every bone of the limb turns alike); else as they are
            Matrix4x4[] restB = null;
            for (int k = 0; k < rt.Toes + (rt.HasHallux ? 1 : 0); k++)
            {
                var loft = new LimbLoft(kAround);
                int b0 = first + k * S, bl = b0 + S - 1;
                if (restB == null && ImplicitSkin.Of(m.Species) is ImplicitSkin sk && sk.starBind) restB = CreatureRestPose.BoneWorld(m.Rest);
                Matrix4x4 carry = restB != null && restB[b0] != b[b0] ? b[b0] * restB[b0].inverse : Matrix4x4.identity;
                bool moved = restB != null && restB[b0] != b[b0];
                Vector3 J(int kk, int j) => moved ? carry.MultiplyPoint3x4(rt.Joint(kk, j)) : rt.Joint(kk, j);
                Vector3 d0 = PartMeshEmitter.Unit(J(k, 1) - J(k, 0), PartMeshEmitter.Unit(b[b0].GetColumn(2), Vector3.forward));
                float r0 = rt.Radius(k, 0), arc = 0f;
                loft.Pole(J(k, 0) - d0 * (0.5f * r0), PartMeshEmitter.Rigid(b0), 0f);
                float pad = knucklePad;
                for (int j = 0; j <= S; j++)
                {
                    int bone = b0 + Mathf.Min(j, S - 1);
                    Matrix4x4 f = b[bone];
                    if (j > 0 && pad > 0f)
                    {
                        // (opt-in) a leaner plain ring half way along the bone before it: the knuckles' pads stand out
                        Matrix4x4 fm = b[b0 + j - 1];
                        float rm = 0.5f * (rt.Radius(k, j - 1) + rt.Radius(k, j)) * (1f - 0.15f * pad);
                        Vector3 cm = 0.5f * (J(k, j - 1) + J(k, j));
                        loft.Ring(cm, PartMeshEmitter.Unit(fm.GetColumn(0), Vector3.right), PartMeshEmitter.Unit(fm.GetColumn(1), Vector3.up), 0f, phi => rm,
                                  PartMeshEmitter.Rigid(b0 + j - 1), arc + 0.5f * (J(k, j) - J(k, j - 1)).magnitude);
                    }
                    if (j > 0) arc += (J(k, j) - J(k, j - 1)).magnitude;
                    float r = rt.Radius(k, j);
                    // (opt-in) the pad: the underside (-y) bulged, the tip's half as much
                    float pj = j < S ? pad : 0.5f * pad;
                    if (pj > 0f)
                        loft.Ring(J(k, j), PartMeshEmitter.Unit(f.GetColumn(0), Vector3.right), PartMeshEmitter.Unit(f.GetColumn(1), Vector3.up), 0f,
                                  phi => { float u = -Mathf.Sin(phi); return u > 0f ? r * (1f + pj * u * u) : r; }, PartMeshEmitter.Rigid(bone), arc);
                    else
                        loft.Ring(J(k, j), PartMeshEmitter.Unit(f.GetColumn(0), Vector3.right), PartMeshEmitter.Unit(f.GetColumn(1), Vector3.up), 0f, phi => r, PartMeshEmitter.Rigid(bone), arc);
                }
                Vector3 tip = J(k, S), dt = PartMeshEmitter.Unit(J(k, S) - J(k, S - 1), d0);
                float rt1 = rt.Radius(k, S);
                loft.Pole(tip + dt * (kTipOut * rt1), PartMeshEmitter.Rigid(bl), arc + kTipOut * rt1);
                loft.Emit(m, PartMeshEmitter.PartBody);
                LimbLoft.Claw(m, tip, dt, PartMeshEmitter.Unit(b[bl].GetColumn(1), Vector3.up), kClawRadius * rt1, kClawLength * rt1, kClawCurlDeg, kClawFlat,
                              bl, PartMeshEmitter.PartFoot, kClawAround, arc);
            }
        }

        public override IPartRuntime CreateRuntime(in PartCtx c)
        {
            if (c.Sim == null) return null;
            var parts = KitView.Parts(c.Species);
            DrakeLeg d = LegOf(parts);
            if (d == null) return null;
            int leg = -1;
            for (int i = 0, l = 0; i < parts.Count; i++)
            {
                if (!(parts[i] is LimbPart)) continue;
                if (ReferenceEquals(parts[i], d)) { leg = l; break; }
                l++;
            }
            if (leg < 0) return null;
            return new DrakeToesRuntime(this, d, c.Sim, leg, c.Species.Layout.Start(c.Index));
        }
    }

    // One foot's toe bones of one individual.
    public sealed class DrakeToesRuntime : IPartRuntime
    {
        public const float kFanDeg = 24f;   // DrakeLeg.EmitFoot's fan (each side of the middle toe)

        readonly DrakeToes p;
        readonly DrakeLeg legPart;
        readonly CreatureSim sim;
        readonly int leg, first, toes, S, digits;
        readonly bool hallux, atLegEnd, meta, onBone;
        readonly Vector3[] joints;   // digit k's joint j at k * (S + 1) + j, world; digit `toes` = the hallux
        readonly float[] radius;     // per joint, scale 1
        // the digits in the foot's frame (scale 1): root, direction, length, root radius, raised (the hallux)
        readonly Vector3[] root, dir;
        readonly float[] len, rad;
        bool posed;

        public int Leg => leg;
        public int FirstBone => first;
        public int Toes => toes;
        public bool HasHallux => hallux;
        public bool AtLegEnd => atLegEnd;
        public int Segments => S;
        public int BoneCount => digits * S + (meta ? 1 : 0);
        public bool Posed => posed;
        // DrakeToes.metatarsusBone: the metatarsus bone's index (after the digits' bones), or -1
        public int MetatarsusBone => meta ? first + digits * S : -1;
        // digit k's joint j (k = Toes: the hallux; j = 0 the root .. Segments the tip), world, as last posed
        public Vector3 Joint(int k, int j) => joints[k * (S + 1) + j];
        // its radius, world
        public float Radius(int k, int j) => radius[k * (S + 1) + j] * sim.SizeScale;

        internal DrakeToesRuntime(DrakeToes part, DrakeLeg legPart, CreatureSim sim, int leg, int firstBone)
        {
            p = part; this.legPart = legPart; this.sim = sim; this.leg = leg; first = firstBone;
            toes = legPart.toes; hallux = legPart.hallux; S = part.Segments;
            digits = toes + (hallux ? 1 : 0);
            joints = new Vector3[digits * (S + 1)];
            radius = new float[digits * (S + 1)];
            root = new Vector3[digits]; dir = new Vector3[digits]; len = new float[digits]; rad = new float[digits];
            // DrakeLeg.EmitFoot's foot at scale 1, in the foot frame with the toes' ground at y = 0 under the hock
            float rl = Mathf.Max(PartMeshEmitter.MinRadius, legPart.lowerRadius), H = legPart.Hock, fl = Mathf.Max(1e-3f, legPart.footLength);
            float rt = part.toeRadius > 0f ? part.toeRadius : Mathf.Max(0.42f * rl, 0.05f * fl);
            float zb = Mathf.Max(0.32f * H, 0.22f * fl);
            Vector3 hock = Vector3.up * H, B = new Vector3(0f, 1.05f * rt, zb);
            Vector3 mt = (B - hock).normalized;
            float mlen = (B - hock).magnitude, rm1 = Mathf.Max(0.7f * rl, 1.15f * rt);
            float fan = toes > 1 ? kFanDeg : 0f;
            for (int i = 0; i < toes; i++)
            {
                float k = toes == 1 ? 0f : i / (toes - 1f) * 2f - 1f;
                dir[i] = Quaternion.AngleAxis(k * fan, Vector3.up) * Vector3.forward;
                len[i] = (0.62f - 0.14f * k * k) * fl;
                rad[i] = rt;
                root[i] = new Vector3(B.x + k * 0.5f * rm1, rt, B.z) + dir[i] * (0.2f * rt);
            }
            if (hallux)
            {
                int h = toes;
                dir[h] = new Vector3(-0.35f * legPart.at.side, -0.3f, -1f).normalized;
                root[h] = hock + mt * (0.72f * mlen) + new Vector3(0f, 0f, -0.6f * rm1);
                len[h] = 0.26f * fl;
                rad[h] = 0.8f * rt;
            }
            if (part.toeLength > 0f)
            {
                // the middle toe toeLength long, the others and the hallux in DrakeLeg's proportions
                float ls = part.toeLength / (0.62f * fl);
                for (int k = 0; k < digits; k++) len[k] *= ls;
            }
            atLegEnd = part.atLegEnd;
            meta = part.metatarsusBone;
            onBone = part.rootAtFootBone;
            if (atLegEnd)
            {
                // every digit from the leg's end (foot-local origin = the foot point; CentreAtLegEnd adds the rise)
                for (int k = 0; k < digits; k++) root[k] = Vector3.zero;
                if (hallux) dir[toes] = new Vector3(-0.35f * legPart.at.side, 0.25f, -1f).normalized;   // back, in and a little up
            }
            for (int k = 0; k < digits; k++)
                for (int j = 0; j <= S; j++) radius[k * (S + 1) + j] = rad[k] * Mathf.Lerp(1f, part.tipRatio > 0f ? part.tipRatio : 0.6f, j / (float)S);
        }

        public PartStage Stage => PartStage.Late;

        public void Step(in StepCtx c, float dt) { }

        // digit k at u (0 root .. 1 tip), foot-local (scale 1): DrakeLeg.Toe's centre line (a forward toe lowers its centre
        // as it tapers so its underside stays on the ground, with a knuckle arch; the hallux runs straight along dir)
        Vector3 Centre(int k, float u)
        {
            float r0 = rad[k], drop = k < toes ? r0 - 0.6f * r0 : 0f;
            return root[k] + dir[k] * (len[k] * u) - Vector3.up * (drop * u) + Vector3.up * (0.25f * r0 * 4f * u * (1f - u));
        }

        // atLegEnd: digit k at u, foot-local relative to the leg's end (scale 1). A forward toe rises from the leg's end
        // onto the ground within its first third (then its underside lies on it as it tapers); the hallux runs straight.
        Vector3 CentreAtLegEnd(int k, float u)
        {
            Vector3 c = dir[k] * (len[k] * u);
            if (k < toes) c.y += rad[k] * Mathf.Lerp(1f, 0.6f, u) * Mathf.Clamp01(u / 0.3f);
            return c;
        }

        public void WriteBones(Matrix4x4[] dst, int o)
        {
            if (atLegEnd) { WriteBonesAtLegEnd(dst, o); return; }
            CreatureSpecies sp = sim.Species;
            LegState st = sim.Legs[leg];
            int side = legPart.at.side < 0 ? -1 : 1;
            // the foot frame as DrakeLeg.EmitFoot builds it: the foot bone turned out, the toes' ground Hock below the hock
            // (the foot bone is a rotation and the uniform size: its inverse by hand, no matrix inverse)
            Matrix4x4 fb = dst[o + sp.LegBone(leg, 2)];
            Vector3 fo = fb.GetColumn(3);
            Quaternion fr = fb.rotation * Quaternion.AngleAxis(side * DrakeLeg.FootYawDeg, Vector3.up);
            float sc = sim.SizeScale;
            // (DrakeToes.rootAtFootBone: the hock where the drawn shin ends, not the gait's ankle)
            Vector3 ankle = onBone ? dst[o + sp.LegBone(leg, 1)].MultiplyPoint3x4(new Vector3(0f, 0f, legPart.lowerLength)) : st.ankle;
            Vector3 hk = Quaternion.Inverse(fr) * (ankle - fo) / sc;
            Vector3 O = new Vector3(hk.x, hk.y - legPart.Hock, hk.z);
            var scale = new Vector3(sc, sc, sc);
            Vector3 up = fr * Vector3.up;
            for (int k = 0; k < digits; k++)
            {
                int b = k * (S + 1);
                for (int j = 0; j <= S; j++) joints[b + j] = fo + fr * ((O + Centre(k, j / (float)S)) * sc);
                for (int j = 0; j < S; j++)
                {
                    Vector3 d = PartMeshEmitter.Unit(joints[b + j + 1] - joints[b + j], fr * dir[k]);
                    Vector3 u = PartMeshEmitter.Unit(up - d * Vector3.Dot(up, d), PartMeshEmitter.Unit(Vector3.Cross(d, Vector3.right), Vector3.up));
                    dst[o + first + k * S + j] = Matrix4x4.TRS(joints[b + j], Quaternion.LookRotation(d, u), scale);
                }
            }
            WriteMetatarsus(dst, o);
            posed = true;
        }

        // atLegEnd: the digits from the leg's end as the sim draws it (LegState.foot, F3's ankle-foot line's end), turned
        // with the foot bone (its turn-out and its peel in the swing)
        void WriteBonesAtLegEnd(Matrix4x4[] dst, int o)
        {
            CreatureSpecies sp = sim.Species;
            int side = legPart.at.side < 0 ? -1 : 1;
            Matrix4x4 fb = dst[o + sp.LegBone(leg, 2)];
            Quaternion fr = fb.rotation * Quaternion.AngleAxis(side * DrakeLeg.FootYawDeg, Vector3.up);
            // (DrakeToes.rootAtFootBone: the drawn leg's end - the foot bone's origin - not the gait's foot)
            Vector3 end = onBone ? (Vector3)fb.GetColumn(3) : sim.Legs[leg].foot;
            float sc = sim.SizeScale;
            var scale = new Vector3(sc, sc, sc);
            Vector3 up = fr * Vector3.up;
            for (int k = 0; k < digits; k++)
            {
                int b = k * (S + 1);
                for (int j = 0; j <= S; j++) joints[b + j] = end + fr * (CentreAtLegEnd(k, j / (float)S) * sc);
                for (int j = 0; j < S; j++)
                {
                    Vector3 d = PartMeshEmitter.Unit(joints[b + j + 1] - joints[b + j], fr * dir[k]);
                    Vector3 u = PartMeshEmitter.Unit(up - d * Vector3.Dot(up, d), PartMeshEmitter.Unit(Vector3.Cross(d, Vector3.right), Vector3.up));
                    dst[o + first + k * S + j] = Matrix4x4.TRS(joints[b + j], Quaternion.LookRotation(d, u), scale);
                }
            }
            WriteMetatarsus(dst, o);
            posed = true;
        }

        // DrakeToes.metatarsusBone: the bone from the hock (the shin bone's end, as the bone array holds it) to the leg's end
        // (the foot bone's origin) - +Z down the metatarsus, +Y toward the foot's heading (perpendicular to it), the uniform
        // size: exactly the line F3 draws, through the walk, the toe peel and the flight's air pose
        void WriteMetatarsus(Matrix4x4[] dst, int o)
        {
            if (!meta) return;
            CreatureSpecies sp = sim.Species;
            Matrix4x4 shin = dst[o + sp.LegBone(leg, 1)], fb = dst[o + sp.LegBone(leg, 2)];
            Vector3 hock = shin.MultiplyPoint3x4(new Vector3(0f, 0f, legPart.lowerLength)), end = fb.GetColumn(3);
            Quaternion fr = fb.rotation;
            Vector3 d = PartMeshEmitter.Unit(end - hock, fr * Vector3.down);
            Vector3 h = fr * Vector3.forward;
            Vector3 u = PartMeshEmitter.Unit(h - d * Vector3.Dot(h, d), fr * Vector3.up);
            float sc = sim.SizeScale;
            dst[o + first + digits * S] = Matrix4x4.TRS(hock, Quaternion.LookRotation(d, u), new Vector3(sc, sc, sc));
        }

        public void EncapsulateBounds(ref Vector3 lo, ref Vector3 hi)
        {
            if (!posed) return;
            float sc = sim.SizeScale;
            for (int i = 0; i < joints.Length; i++)
            {
                Vector3 e = new Vector3(radius[i], radius[i], radius[i]) * sc;
                lo = Vector3.Min(lo, joints[i] - e); hi = Vector3.Max(hi, joints[i] + e);
            }
        }

        static readonly Color kToe = new Color(0.95f, 0.75f, 0.35f), kHallux = new Color(0.85f, 0.55f, 0.3f);

        // F3: every toe's bones (a line each) and joints (a point of the joint's radius); the hallux darker
        public void DrawDebug(ICreatureDebugDraw dd)
        {
            if (!posed) return;
            float sc = sim.SizeScale;
            for (int k = 0; k < digits; k++)
            {
                Color c = k < toes ? kToe : kHallux;
                int b = k * (S + 1);
                for (int j = 0; j < S; j++) dd.Line(joints[b + j], joints[b + j + 1], c);
                for (int j = 0; j <= S; j++) dd.Point(joints[b + j], radius[b + j] * sc, c);
            }
        }
    }
}
