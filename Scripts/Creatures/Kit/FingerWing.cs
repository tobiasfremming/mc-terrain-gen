// Creature kit: FingerWing - the new creature pipeline's wing arm (step 1, skeleton only). The arm (upper arm, a longer
// forearm), the beat, the fold, launch / landing and the wing-walk are the flight system's (a WingPart: CreatureFlight +
// CreatureWings on a Leg2Bone arm; the walked contact is CreatureLegs' foot). On top of the flight's bones this part adds:
//   fingers   fingerCount large straight fingers from the wrist, fingerSegments bones each, every one fingerLength long:
//             folded (on the ground) they run straight from the wrist back up the forearm's line - past the elbow and on
//             beyond the shoulder - along foldDir in the arm-point frame (FoldArmFrame: built from the wrist, the elbow and
//             the shoulder joint's sideways axis, never from a bone's roll, so they stay on the forearm through every step),
//             fanned foldFanDeg apart about that frame's up (finger 0 outermost, as in flight); in flight they lie along the flight's spread finger directions.
//             Between: each finger's rotation slerped (shortest arc) from the spread to the folded by the fold weight
//             (the ground's weight x the drawn fold, eased).
//   club      one rigid bone from the wrist down to the walked contact on the floor (the flight holds the wrist clubHeight
//             above it, clubLeanDeg back toward the shoulder: WingSpec.groundHandHeight / groundHandLeanDeg, handInReach);
//             it shrinks into the wrist with the arm's handover (CreatureWings.HandWeight) in the air.
//   heel      (opt-in: heelLength > 0) a second club bone from the club's floor contact straight BACK along the ground
//             (the heading reversed, in the planted foot's ground plane), heelLength long, shrinking with the handover
//             like the club. With it the fingers root at the heel's end: folded, each points from there at the folded
//             tip the wrist-rooted fold gives (wrist + the folded direction x fingerLength), still fingerLength long;
//             spread, along the flight's finger directions. 0 = a zero-length heel at the contact, the fingers at the wrist.
//   thumb     a claw of thumbSegments bones rooted at the club's tip: relaxed (thumbRaise 0) it curls thumbRelaxCurlDeg on
//             round the club's own bend, back up along the club (hard to see); raised (1) it points forward along the
//             body's heading, lifted 20 deg (a fighting pose). The lab previews the raise with PreviewThumbRaise.
// Mirrored by side: foldDir's x and the fan's sense are mirrored for the left wing (x > 0 = outward on both sides).
// Bones: the flight's (WingBoneLayout.Bones(spec)), then finger k's segment j at k x fingerSegments + j (at the segment's
// root joint, +Z along it), then the club (1, at the wrist, +Z to the contact), then the heel (1, at the contact, +Z back
// along the ground), then the thumb's thumbSegments (root first).
// Mesh (pipeline step 2, placeholder until the limb and wing skins): no membrane; thin closed tapered tubes, each rigid to
// its bone - the upper arm and the forearm (the arm limb's radii; a Leg2Bone draws nothing for a wing arm), a ball on the
// wrist, every finger segment, the club, the heel and the thumb claw - so the folded blade bundle reads. The flight's own
// bones (fingers, ribs, flank patches) carry no skin until the membrane comes.
// Allocation-free after construction; main thread.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace CreatureKit
{
    [Serializable]
    [Part("FingerWing", PartKind.Wing, Bones = "as Wing + fingerCount x fingerSegments + 2 (club, heel) + thumbSegments",
          Summary = "The new pipeline's wing arm: on an arm limb (a Leg2Bone it names), flown, folded and walked on like a Wing (CreatureFlight + CreatureWings), with one rigid club bone from the wrist down to the walked contact, a thumb claw at the club (relaxed: curled up along the club; raised 0..1: forward) and large straight fingers from the wrist that, folded, run straight back up the forearm's line past the elbow (posed in a frame from the arm's own points) and spread into the wing in flight. No membrane yet: drawn as thin tapered tubes rigid to their bones (the arm, the wrist, the fingers, the club, the heel, the thumb).",
          System = "CreatureFlight + CreatureWings (beat, fold, wing-walk, the held-up wrist) + FingerWingRuntime (fingers, club, thumb; stage Late) + FingerWing.EmitMesh (tubes)",
          MaterialLayers = new[] { 1, 2 }, KitOnly = true,
          UseWhen = "skeleton-first wing walkers (the Wingwalker): a long forearm curling into a club on the floor, the folded wing's long fingers lying straight along the forearm")]
    public sealed class FingerWing : WingPart
    {
        [Param(ParamUnit.Count, "fingers (must equal spec.FingerCount: the flight's finger arrays)", Min = 3, Max = 5, Default = "4")]
        public int fingerCount = 4;
        [Param(ParamUnit.Count, "segments (bones) per finger", Min = 1, Max = 8, Default = "4")]
        public int fingerSegments = 4;
        [Param(ParamUnit.Metres, "every finger's length from the wrist (folded and spread; the flight's fingerLengths)", Example = "wingwalker 1.1")]
        public float fingerLength = 1f;
        [Param(ParamUnit.Fraction, "(opt-in) per finger, x fingerLength: finger 0 is the outer (the leading edge in flight, the outermost folded) .. the last the inner; empty = all 1. One entry per finger, each in (0, 1.5]", Max = 1.5f, Example = "wingwalker 1 0.85 0.72 0.6")]
        public float[] fingerLengthScale = new float[0];
        [Param(ParamUnit.Direction, "the folded fingers' direction in the arm-point frame (FoldArmFrame: +Z from the wrist toward the elbow; x mirrored by side, + outward)", Example = "0 0 1")]
        public Vector3 foldDir = new Vector3(0f, 0f, 1f);
        [Param(ParamUnit.Degrees, "folded: neighbouring fingers this far apart, fanned about the arm-point frame's up (centred on foldDir)", Min = 0, Max = 20, Default = "2")]
        public float foldFanDeg = 2f;
        [Param(ParamUnit.Degrees, "(opt-in) folded: turn each finger's line down (toward the body's down side) by this x (1 - its length scale) / (1 - the smallest scale): the longest finger keeps its line, the shortest drops the full angle, so the short tips sit lower. 0 = off; needs graded fingerLengthScale", Min = 0, Max = 60, Default = "0", Example = "wingwalker 20")]
        public float foldDropDeg;
        [Param(ParamUnit.Degrees, "(opt-in) folded: each finger curls gradually toward the body's midline, this many degrees in total over its segments (segment j turned by this x (j+1)/segments; arc length unchanged; blended with the fold weight, spread fingers stay straight). 0 = straight", Min = 0, Max = 90, Default = "0", Example = "wingwalker 25")]
        public float foldCurlDeg;
        [Param(ParamUnit.Metres, "on the ground the wrist is held this far above the walked contact - the club's height (WingSpec.groundHandHeight)", Example = "wingwalker 0.12")]
        public float clubHeight = 0.12f;
        [Param(ParamUnit.Degrees, "the wrist this far back from over the contact toward the shoulder (deg off the ground's normal; WingSpec.groundHandLeanDeg)", Min = 0, Max = 60, Example = "wingwalker 15")]
        public float clubLeanDeg = 15f;
        [Param(ParamUnit.Metres, "(opt-in) the club's floor contact this far OUT to the side of the wrist (m at scale 1; WingSpec.groundHandOutward): the wrist stays where a contact this much further in would put it. 0 = the club hangs from the wrist as before", Min = 0f, Default = "0", Example = "wingwalker 0.1")]
        public float clubOutward;
        [Param(ParamUnit.Metres, "the heel: a club bone from the floor contact straight back along the ground, this long; the fingers then root at its end (0 = no heel: the fingers root at the wrist)", Min = 0f, Default = "0", Example = "wingwalker 0.08")]
        public float heelLength;
        [Param(ParamUnit.Fraction, "(opt-in, needs a heel) the finger roots evenly spaced along the heel bone over this x its length: finger 0 (outermost, longest) at the heel's end (rear), the last toward the contact; each folded finger keeps its direction (parallel bundle: one flat blade). 0 = all rooted at the heel's end", Min = 0, Max = 1, Default = "0", Example = "wingwalker 1")]
        public float fingerRootSpread;
        [Param(ParamUnit.Metres, "the thumb claw's length", Example = "wingwalker 0.06")]
        public float thumbLength = 0.06f;
        [Param(ParamUnit.Count, "segments (bones) of the thumb claw", Min = 1, Max = 4, Default = "2")]
        public int thumbSegments = 2;
        [Param(ParamUnit.Degrees, "relaxed: the thumb curls this far on round the club's bend, from the club's line at its tip back up along the club", Min = 0, Max = 180, Default = "150")]
        public float thumbRelaxCurlDeg = 150f;
        [Param(ParamUnit.Fraction, "the thumb's raise: 0 relaxed (curled up along the club) .. 1 raised forward along the heading, lifted 20 deg (fighting)", Min = 0, Max = 1, Default = "0")]
        public float thumbRaise;
        [Param(ParamUnit.Metres, "mesh: a finger tube's radius at its root (tapering to fingerTipRadius at the tip)", Min = 0f, Default = "0.03")]
        public float fingerRootRadius = 0.03f;
        [Param(ParamUnit.Metres, "mesh: a finger tube's radius at its tip", Min = 0f, Default = "0.015")]
        public float fingerTipRadius = 0.015f;
        [Param(ParamUnit.Metres, "mesh: the club tube's radius (the wrist end; 0.8 x it at the floor)", Min = 0f, Default = "0.04")]
        public float clubRadius = 0.04f;
        [Param(ParamUnit.Metres, "mesh: the heel tube's radius (the contact end; 0.75 x it at the rear)", Min = 0f, Default = "0.03")]
        public float heelRadius = 0.03f;
        [Param(ParamUnit.Metres, "mesh: the thumb claw's radius at its root (tapering to 0.3 x it at the point)", Min = 0f, Default = "0.02")]
        public float thumbRadius = 0.02f;
        [Param(ParamUnit.Metres, "(opt-in) mesh: the shoulder - a ball this radius centred on the arm's socket (the upper arm's pivot), its rim pressed onto the body's surface (shoulderSink under it) and closed inside, skinned like the body's loft where it lies so it rides the body; the arm's root turns inside it (with shoulderCollarRadius: a collar on the arm seated in it), never sliding through the body's surface. Needs a SectionSpine body and a socket at / near its side. 0 = no shoulder", Min = 0f, Default = "0", Example = "wingwalker 0.075")]
        public float shoulderRadius;
        [Param(ParamUnit.Metres, "(opt-in, with shoulderRadius) the shoulder's rim on the body sits this far inside the body's surface", Min = 0f, Default = "0.005", Example = "wingwalker 0.005")]
        public float shoulderSink = 0.005f;
        [Param(ParamUnit.Metres, "(opt-in, with shoulderRadius) the collar: a flared sleeve rigid to the upper arm, this radius at the pivot (inside the ball; at most shoulderRadius) tapering onto the arm's tube shoulderRadius + upperRadius out - it leaves the ball through the same circle in every pose. 0 = no collar", Min = 0f, Default = "0", Example = "wingwalker 0.055")]
        public float shoulderCollarRadius;
        // (opt-in, Wingwalker 2026-10-30, the user: "let the shoulders also smooth into the mesh so that it looks organic")
        [Param(ParamUnit.Metres, "(opt-in, with shoulderRadius) the shoulder swells out of the body instead of sitting on it as a ball: its cap stops above the body and a skirt (BodySkirt) runs down from it and out along the body's surface this far past the ball's rim, meeting the surface tangentially (its normals turning into the body's), skinned with the body - a smooth swelling the arm's collar flares out of. 0 = the ball as before", Min = 0f, Default = "0", Example = "wingwalker 0.07")]
        public float shoulderBlend;

        // >= 0 overrides thumbRaise on every FingerWing (the lab's key); -1 = off
        public static float PreviewThumbRaise = -1f;

        public FingerWing() { spec = DefaultSpec(); }

        // Four fingers fanned from the leading edge back in flight (the flight's spread / fold angles); on the ground the
        // part poses the folded fingers itself (the flight's fold angles only place the flight's own finger bones).
        public static WingSpec DefaultSpec() => new WingSpec
        {
            restTip = new Vector3(0.6f, 0.06f, 0.04f), comfortUp = 0.5f, comfortDown = 0.6f, strokePlaneDeg = 10f,
            pronationDeg = 18f, overshootUp = 0.08f, upstrokeDuration = 0.3f, upstrokeFold = 0.5f, foldReach = 0.3f,
            fingerLengths = new[] { 1f, 1f, 1f, 1f },
            fingerSpreadDeg = new[] { 20f, 42f, 64f, 86f },
            fingerFoldDeg = new[] { 160f, 162.5f, 165f, 167.5f },
            fingerMinGapDeg = 2f, fingerFoldGapDeg = 3.5f,
            groundLiftDeg = 68f, groundTallStance = true, fanRearRollsWithFan = true,
            groundFlankRise = 0.6f, flankPatches = 6, thumbLength = 0.06f, membraneRearJoint = 9, membraneFrontJoint = 4,
            trailingRib = 0.5f, area = 3f, scallop = 0f,
        };

        public int Fingers => Mathf.Max(1, fingerCount);
        // finger k's length from its root (m at scale 1): fingerLength x its scale (empty = 1)
        public float FingerLen(int k) => fingerLength * (fingerLengthScale != null && k >= 0 && k < fingerLengthScale.Length ? fingerLengthScale[k] : 1f);
        // finger k's folded drop (deg): foldDropDeg x (1 - s_k) / (1 - s_min); 0 without graded scales
        public float FoldDrop(int k)
        {
            if (!(foldDropDeg > 0f) || fingerLengthScale == null || k < 0 || k >= fingerLengthScale.Length) return 0f;
            float smin = fingerLengthScale[0];
            for (int i = 1; i < fingerLengthScale.Length; i++) smin = Mathf.Min(smin, fingerLengthScale[i]);
            if (!(1f - smin > 1e-4f)) return 0f;
            return foldDropDeg * Mathf.Max(0f, 1f - fingerLengthScale[k]) / (1f - smin);
        }
        public int Segments => Mathf.Max(1, fingerSegments);
        public int ThumbSegments => Mathf.Max(1, thumbSegments);
        public int ExtraBones => Fingers * Segments + 2 + ThumbSegments;
        public override int BoneCount(in SpeciesCtx c) => FlightBones + ExtraBones;

        // bone offsets from the part's first own bone (after FlightBones)
        public int FingerBone(int k, int j) => k * Segments + j;
        public int ClubBone => Fingers * Segments;
        public int HeelBone => Fingers * Segments + 1;
        public int ThumbBone(int j) => Fingers * Segments + 2 + j;

        public float Raise => PreviewThumbRaise >= 0f ? Mathf.Clamp01(PreviewThumbRaise) : Mathf.Clamp01(thumbRaise);

        // The folded fingers' frame from the arm's own points: origin the wrist, +Z from the wrist toward the elbow (the
        // forearm's line, back up it), +Y = normalize(cross(+Z, the shoulder joint's sideways axis)).
        public static Matrix4x4 FoldArmFrame(Vector3 wrist, Vector3 elbow, Vector3 jointRight, float scale)
        {
            Vector3 fwd = elbow - wrist;
            fwd = fwd.sqrMagnitude > 1e-12f ? fwd.normalized : Vector3.back;
            Vector3 up = Vector3.Cross(fwd, jointRight);
            up = up.sqrMagnitude > 1e-12f ? up.normalized : PartMeshEmitter.Unit(Vector3.Cross(fwd, Vector3.right), Vector3.up);
            return Matrix4x4.TRS(wrist, Quaternion.LookRotation(fwd, up), new Vector3(scale, scale, scale));
        }

        // The club is the flight's held-up wrist over the contact; the gait's limb ends there (handInReach); the spread
        // finger tips fingerLength from the wrist (WingSpec.fingerLengths: m at scale 1 from the wrist, CreatureWings.FingerTip).
        protected internal override void ConfigureRuntimeSpec(WingSpec runtime)
        {
            runtime.groundHandHeight = clubHeight;
            runtime.groundHandLeanDeg = clubLeanDeg;
            runtime.handInReach = true;
            runtime.groundHandOutward = clubOutward;
            if (fingerLength > 0f && runtime.fingerLengths != null)
                for (int k = 0; k < runtime.fingerLengths.Length; k++) runtime.fingerLengths[k] = FingerLen(k);
        }

        protected override void CopyArrays()
        {
            base.CopyArrays();
            fingerLengthScale = fingerLengthScale != null ? (float[])fingerLengthScale.Clone() : new float[0];
        }

        public override string Validate(in SpeciesCtx c)
        {
            string e = base.Validate(c);
            if (e != null) return e;
            if (fingerCount != spec.FingerCount) return $"{id}: fingerCount ({fingerCount}) must equal spec.FingerCount ({spec.FingerCount}: the flight's finger arrays)";
            if (fingerSegments < 1 || fingerSegments > 8) return $"{id}: fingerSegments in 1..8";
            if (!(fingerLength > 0f)) return $"{id}: fingerLength > 0";
            if (fingerLengthScale != null && fingerLengthScale.Length != 0)
            {
                if (fingerLengthScale.Length != fingerCount) return $"{id}: fingerLengthScale needs one entry per finger ({fingerCount}) or none";
                for (int k = 0; k < fingerLengthScale.Length; k++)
                    if (!(fingerLengthScale[k] > 0f) || fingerLengthScale[k] > 1.5f) return $"{id}: fingerLengthScale[{k}] in (0, 1.5]";
            }
            if (!(foldDir.sqrMagnitude > 1e-8f)) return $"{id}: foldDir must not be zero";
            if (!(foldFanDeg >= 0f) || foldFanDeg > 20f) return $"{id}: foldFanDeg in 0..20";
            if (!(foldDropDeg >= 0f) || foldDropDeg > 60f) return $"{id}: foldDropDeg in 0..60";
            if (!(foldCurlDeg >= 0f) || foldCurlDeg > 90f) return $"{id}: foldCurlDeg in 0..90";
            if (!(clubHeight > 0f)) return $"{id}: clubHeight > 0";
            if (!(clubLeanDeg >= 0f) || clubLeanDeg > 60f) return $"{id}: clubLeanDeg in 0..60";
            if (!(clubOutward >= 0f)) return $"{id}: clubOutward >= 0";
            if (!(heelLength >= 0f)) return $"{id}: heelLength >= 0 (0 = no heel)";
            if (!(fingerRootSpread >= 0f) || fingerRootSpread > 1f) return $"{id}: fingerRootSpread in 0..1";
            if (!(thumbLength > 0f)) return $"{id}: thumbLength > 0";
            if (thumbSegments < 1 || thumbSegments > 4) return $"{id}: thumbSegments in 1..4";
            if (!(thumbRelaxCurlDeg >= 0f) || thumbRelaxCurlDeg > 180f) return $"{id}: thumbRelaxCurlDeg in 0..180";
            if (!(thumbRaise >= 0f) || thumbRaise > 1f) return $"{id}: thumbRaise in 0..1";
            if (!(fingerRootRadius > 0f) || !(fingerTipRadius > 0f) || !(clubRadius > 0f) || !(heelRadius > 0f) || !(thumbRadius > 0f))
                return $"{id}: the tube radii (fingerRootRadius, fingerTipRadius, clubRadius, heelRadius, thumbRadius) must be > 0";
            if (!(shoulderRadius >= 0f) || !(shoulderSink >= 0f) || !(shoulderCollarRadius >= 0f) || !(shoulderBlend >= 0f)) return $"{id}: shoulderRadius, shoulderSink, shoulderCollarRadius, shoulderBlend >= 0";
            if (shoulderCollarRadius > shoulderRadius) return $"{id}: shoulderCollarRadius ({shoulderCollarRadius}) at most shoulderRadius ({shoulderRadius}): the collar starts inside the ball";
            return null;
        }

        // ------------------------------------------------------------ the mesh (placeholder tubes; no membrane yet)

        const int kTubeSides = 8;
        public override int MeshOrder => 100;   // a new type: after every shipped vertex

        // A closed tapered tube from a to b (bind world), rigid to one bone: a hemispherical cap of r0 behind a, rings to b,
        // a cap of r1 past it.
        static void Capsule(PartMeshEmitter m, Vector3 a, Vector3 b, float r0, float r1, int bone, int part, float arc, Vector3 side)
        {
            Vector3 d = b - a;
            float len = d.magnitude;
            Vector3 t = PartMeshEmitter.Unit(d, Vector3.forward);
            Vector4 skin = PartMeshEmitter.Rigid(bone);
            float slope = len > 1e-5f ? (r1 - r0) / len : 0f;
            var q = new List<PartMeshEmitter.TubeSample> { PartMeshEmitter.Sample(a - t * r0, t, 0f, 0f, arc - r0, skin, true) };
            foreach (float deg in new[] { 60f, 30f })
            {
                float o = r0 * Mathf.Sin(deg * Mathf.Deg2Rad), rr = r0 * Mathf.Cos(deg * Mathf.Deg2Rad);
                q.Add(PartMeshEmitter.Sample(a - t * o, t, rr, o / rr, arc - o, skin));
            }
            const int along = 3;
            for (int i = 0; i <= along; i++)
            {
                float f = (float)i / along;
                q.Add(PartMeshEmitter.Sample(a + d * f, t, Mathf.Lerp(r0, r1, f), slope, arc + len * f, skin));
            }
            foreach (float deg in new[] { 30f, 60f })
            {
                float o = r1 * Mathf.Sin(deg * Mathf.Deg2Rad), rr = r1 * Mathf.Cos(deg * Mathf.Deg2Rad);
                q.Add(PartMeshEmitter.Sample(b + t * o, t, rr, -o / rr, arc + len + o, skin));
            }
            q.Add(PartMeshEmitter.Sample(b + t * r1, t, 0f, 0f, arc + len + r1, skin, true));
            Vector3 x0 = side - t * Vector3.Dot(side, t);
            if (x0.sqrMagnitude < 1e-8f) x0 = PartMeshEmitter.Unit(Vector3.Cross(t, Vector3.up), Vector3.right);
            m.Tube(q, x0.normalized, kTubeSides, part);
        }

        static Vector3 Pos(in Matrix4x4 b) => new Vector3(b.m03, b.m13, b.m23);
        static Vector3 Along(in Matrix4x4 b, float len) => b.MultiplyPoint3x4(new Vector3(0f, 0f, len));

        // The arm (upper arm, forearm, a wrist ball), every finger segment, the club, the heel and the thumb, each tube rigid
        // to its own bone in the bind (m.Bones): wherever the bind put a bone, its tube rides it exactly.
        public override void EmitMesh(PartMeshEmitter m, in PartCtx c)
        {
            if (m.Rest == null || CoveredBySkin) return;
            CreatureSpecies sp = m.Species;
            int w = PteroWing.WingIndex(KitView.Parts(sp), c.Index);
            if (w < 0 || w >= sp.WingCount) return;
            int leg = sp.wings[w].leg, o = sp.Layout.Start(c.Index) + FlightBones;
            Matrix4x4[] B = m.Bones;
            LegSpec ls = sp.legs[leg];
            int bu = sp.LegBone(leg, 0), bl = sp.LegBone(leg, 1), bh = sp.LegBone(leg, 2);
            Vector3 S = Pos(B[bu]), E = Pos(B[bl]), W = Pos(B[bh]);
            Vector3 side = B[bu].MultiplyVector(Vector3.right);
            float ru = Mathf.Max(PartMeshEmitter.MinRadius, ls.upperRadius), rl = Mathf.Max(PartMeshEmitter.MinRadius, ls.lowerRadius);
            float lu = (E - S).magnitude, lf = (W - E).magnitude;
            Capsule(m, S, E, ru, 0.85f * ru, bu, PartMeshEmitter.PartLeg, 0f, side);
            Capsule(m, E, W, Mathf.Max(rl, 0.8f * ru), 0.8f * rl, bl, PartMeshEmitter.PartLeg, lu, side);
            m.Ellipsoid(B[bh], Vector3.zero, rl, rl, rl, kTubeSides, 4, PartMeshEmitter.PartLeg, bh);
            if (shoulderRadius > 0f) EmitShoulder(m, sp, ls, S, E, ru, bu);

            // the club, the heel and the fingers as the bind posed them (the rest sim's runtime: its lengths at scale 1)
            FingerWingRuntime rt = null;
            if (m.Rest.PartRuntimes != null)
                foreach (IPartRuntime r in m.Rest.PartRuntimes) if (r is FingerWingRuntime x && x.FirstExtraBone == o) rt = x;
            float clubLen = rt != null && rt.Posed ? (rt.ClubTip - rt.ClubRoot).magnitude : clubHeight / Mathf.Cos(clubLeanDeg * Mathf.Deg2Rad);
            float arm = lu + lf;
            int club = o + ClubBone, heel = o + HeelBone;
            Capsule(m, Pos(B[club]), Along(B[club], clubLen), clubRadius, 0.8f * clubRadius, club, PartMeshEmitter.PartLeg, arm, side);
            if (heelLength > 0f)
                Capsule(m, Pos(B[heel]), Along(B[heel], heelLength), heelRadius, 0.75f * heelRadius, heel, PartMeshEmitter.PartLeg, arm + clubLen, side);
            else
                m.Ellipsoid(B[heel], Vector3.zero, heelRadius, heelRadius, heelRadius, kTubeSides, 4, PartMeshEmitter.PartLeg, heel);
            int F = Fingers, Sg = Segments;
            for (int k = 0; k < F; k++)
            {
                float seg = FingerLen(k) / Sg;
                for (int j = 0; j < Sg; j++)
                {
                    int b = o + FingerBone(k, j);
                    float r0 = Mathf.Lerp(fingerRootRadius, fingerTipRadius, (float)j / Sg), r1 = Mathf.Lerp(fingerRootRadius, fingerTipRadius, (float)(j + 1) / Sg);
                    Capsule(m, Pos(B[b]), Along(B[b], seg), r0, r1, b, PartMeshEmitter.PartLeg, seg * j, B[b].MultiplyVector(Vector3.right));
                }
            }
            int TS = ThumbSegments;
            float ts = thumbLength / TS;
            for (int j = 0; j < TS; j++)
            {
                int b = o + ThumbBone(j);
                float r0 = thumbRadius * Mathf.Lerp(1f, 0.3f, (float)j / TS), r1 = thumbRadius * Mathf.Lerp(1f, 0.3f, (float)(j + 1) / TS);
                Capsule(m, Pos(B[b]), Along(B[b], ts), r0, r1, b, PartMeshEmitter.PartFoot, ts * j, B[b].MultiplyVector(Vector3.right));
            }
        }

        const int kShoulderSides = 16, kShoulderRings = 8, kSkirtRings = 5;

        // The shoulder (opt-in, shoulderRadius > 0), two closed solids that never blend between the body and the arm (a
        // ball and socket: the arm turns up to ~100 deg from the bind walking, too far for a linear blend over a ball this
        // size without folding its skin):
        //   the ball   radius shoulderRadius about the socket S (the upper arm's pivot), in rings about the body's outward
        //              direction at S from the outer pole down to where it meets the body; that last ring (the rim) pressed
        //              onto the body's surface shoulderSink inside it (the SectionSpine's sections), closed by a pole inside
        //              the body. Skinned like the body's loft where it lies (SpineBody.SegmentSkin of its segment along the
        //              spine), so the rim rides the body's surface and the ball never moves against it.
        //   the collar (shoulderCollarRadius > 0) rigid to the upper arm: a flared sleeve from shoulderCollarRadius at the pivot
        //              (inside the ball) tapering onto the arm's tube shoulderRadius + upperRadius out. Turning about the
        //              ball's centre, it leaves the ball through the same circle in every pose: the arm's root shows a
        //              collar seated in a round shoulder, never a tube sliding through the body.
        // Part leg, outward wound.
        void EmitShoulder(PartMeshEmitter m, CreatureSpecies sp, LegSpec ls, Vector3 S, Vector3 E, float ru, int bu)
        {
            IReadOnlyList<CreaturePart> parts = KitView.Parts(sp);
            SectionSpine body = null; int bodyIndex = -1;
            for (int i = 0; i < parts.Count; i++) if (parts[i] is SectionSpine x) { body = x; bodyIndex = i; break; }
            Vector3[] J = m.Rest.Joints; Quaternion[] Q = m.Rest.Rotations;
            if (body == null || J == null || Q == null) return;
            int b0 = sp.Layout.Start(bodyIndex);
            float R = shoulderRadius;
            float o = body.SurfaceExcess(J, Q, 1f, S, out Vector3 nB);
            Vector3 X = PartMeshEmitter.Unit(Vector3.Cross(nB, Mathf.Abs(nB.y) < 0.9f ? Vector3.up : Vector3.forward), Vector3.right);
            Vector3 Y = Vector3.Cross(nB, X);
            float thc = Mathf.Acos(Mathf.Clamp(-o / R, -0.95f, 0.95f));
            int M = kShoulderSides, first = m.VertexCount;
            Vector4 Skin(Vector3 v, float share = 1f) => body.RideSkin(J, Q, v, b0, S, share);
            // (shoulderBlend) the cap stops at the polar angle `the`, above the body; a skirt from there to the foot on the body
            bool blend = shoulderBlend > 0f;
            float the = blend ? Mathf.Max(0.35f * thc, thc - shoulderBlend / R) : thc;
            // the outer pole
            {
                Vector3 p = S + nB * R;
                m.Pole(p, nB, 0f, PartMeshEmitter.PartLeg, nB.y, Skin(p, 0f), M);
            }
            for (int k = 1; k <= kShoulderRings; k++)
            {
                float th = the * k / kShoulderRings, ct = Mathf.Cos(th), st = Mathf.Sin(th);
                for (int kk = 0; kk <= M; kk++)
                {
                    float ps = 2f * Mathf.PI * (kk == M ? 0 : kk) / M;
                    Vector3 radial = nB * ct + (X * Mathf.Cos(ps) + Y * Mathf.Sin(ps)) * st;
                    Vector3 p = S + radial * R;
                    if (k == kShoulderRings && !blend)
                        for (int it = 0; it < 3; it++)
                        {
                            float h = body.SurfaceExcess(J, Q, 1f, p, out Vector3 outw);
                            p += outw * (-shoulderSink - h);
                        }
                    m.Vertex(p, radial, R * th, (float)kk / M, PartMeshEmitter.PartLeg, radial.y, Skin(p, blend ? th * th / (thc * thc) : (float)(k * k) / (kShoulderRings * kShoulderRings)));
                }
            }
            if (blend)
                for (int k = 1; k <= kSkirtRings; k++)
                {
                    float tk = (float)k / kSkirtRings;
                    for (int kk = 0; kk <= M; kk++)
                    {
                        float ps = 2f * Mathf.PI * (kk == M ? 0 : kk) / M;
                        Vector3 az = X * Mathf.Cos(ps) + Y * Mathf.Sin(ps);
                        Vector3 ua = nB * Mathf.Cos(the) + az * Mathf.Sin(the), ta = -nB * Mathf.Sin(the) + az * Mathf.Cos(the);
                        Vector3 rim = S + (nB * Mathf.Cos(thc) + az * Mathf.Sin(thc)) * R;   // the ball's rim, pressed onto the body
                        for (int it = 0; it < 3; it++) { float h = body.SurfaceExcess(J, Q, 1f, rim, out Vector3 ow); rim += ow * (-shoulderSink - h); }
                        // (the foot lands a little under the skin: the loft's own skinning there may lift it a little walking)
                        Vector3 foot = BodySkirt.Foot(body, J, Q, rim, az, shoulderBlend, Mathf.Max(shoulderSink, 0.15f * shoulderBlend), out Vector3 nf);
                        Vector3 tb = PartMeshEmitter.Unit(foot - rim - nf * Vector3.Dot(foot - rim, nf), az);
                        Vector3 p = BodySkirt.Curve(S + ua * R, ta, foot, tb, tk), nrm = BodySkirt.Normal(ua, nf, tk);
                        m.Vertex(p, nrm, R * the + shoulderBlend * tk, (float)kk / M, PartMeshEmitter.PartLeg, nrm.y, Skin(p, Mathf.Min(1f, Mathf.Lerp(the * the / (thc * thc), 1f, 2f * tk))));
                    }
                }
            // the inner pole, inside the body
            {
                Vector3 p = S - nB * (o + shoulderSink + 0.5f * R);
                m.Pole(p, -nB, R * (thc + 0.5f), PartMeshEmitter.PartLeg, -nB.y, Skin(p), M);
            }
            // stitch, outward: the winding from one quad of the first band against the radial
            int r1 = first + (M + 1);
            Vector3 tn = Vector3.Cross(m.Position(r1 + 1) - m.Position(r1), m.Position(r1 + (M + 1)) - m.Position(r1));
            bool flip = Vector3.Dot(tn, m.Position(r1) - S) < 0f;
            int rings = kShoulderRings + (blend ? kSkirtRings : 0) + 2;
            for (int r = 0; r + 1 < rings; r++)
                m.Stitch(first + r * (M + 1), first + (r + 1) * (M + 1), M, r == 0, r + 1 == rings - 1, flip);

            // the collar: rigid to the upper arm, along its bind line
            if (!(shoulderCollarRadius > 0f)) return;
            Vector3 t = PartMeshEmitter.Unit(E - S, nB);
            float lu = (E - S).magnitude, dEnd = Mathf.Min(R + ru, 0.8f * lu);
            float rEnd = 1.04f * Mathf.Lerp(ru, 0.85f * ru, dEnd / Mathf.Max(1e-4f, lu));
            Vector4 arm = PartMeshEmitter.Rigid(bu);
            var q = new List<PartMeshEmitter.TubeSample> { PartMeshEmitter.Sample(S - t * (0.5f * shoulderCollarRadius), t, 0f, 0f, 0f, arm, true) };
            const int along = 5;
            for (int i = 0; i <= along; i++)
            {
                float f = (float)i / along, g = f * f * (3f - 2f * f), dg = 6f * f * (1f - f) / dEnd;
                q.Add(PartMeshEmitter.Sample(S + t * (dEnd * f), t, Mathf.Lerp(shoulderCollarRadius, rEnd, g), (rEnd - shoulderCollarRadius) * dg,
                                             0.5f * shoulderCollarRadius + dEnd * f, arm));
            }
            q.Add(PartMeshEmitter.Sample(S + t * (dEnd + 0.5f * rEnd), t, 0f, 0f, 0.5f * shoulderCollarRadius + dEnd + 0.5f * rEnd, arm, true));
            Vector3 x0 = X - t * Vector3.Dot(X, t);
            if (x0.sqrMagnitude < 1e-8f) x0 = PartMeshEmitter.Unit(Vector3.Cross(t, Vector3.up), Vector3.right);
            m.Tube(q, x0.normalized, M, PartMeshEmitter.PartLeg);
        }

        public override IPartRuntime CreateRuntime(in PartCtx c)
        {
            if (c.Sim == null || c.Sim.Flight == null) return null;
            int w = PteroWing.WingIndex(KitView.Parts(c.Species), c.Index);
            return new FingerWingRuntime(this, c.Sim, w, c.Species.Layout.Start(c.Index) + FlightBones);
        }
    }

    // One finger wing of one individual. Step (stage Late) runs the air <-> ground weight; WriteBones poses the fingers,
    // the club and the thumb on the flight's bones as they stand in dst (the wrist, the elbow, the spread finger
    // directions) and keeps the joints for the tests and DrawDebug.
    public sealed class FingerWingRuntime : IPartRuntime
    {
        const float kAirBlendSeconds = 0.25f;   // the air <-> ground weight's time (x sqrt size)
        const float kThumbLiftDeg = 20f;        // raised: the thumb points forward, lifted this off the ground

        readonly FingerWing p;
        readonly CreatureSim sim;
        readonly int w, extra, leg, F, S, TS;
        readonly float T;
        readonly Vector3[] joints;   // per finger: S + 1 (the wrist .. the tip), world
        readonly Vector3[] thumb;    // TS + 1 (the club's tip .. the claw's point), world
        Vector3 clubRoot, clubTip, heelEnd;
        float airW = -1f, foldW;
        bool posed;

        public int Wing => w;
        public int FirstExtraBone => extra;
        public int Fingers => F;
        public int Segments => S;
        public int ThumbSegments => TS;
        public bool Posed => posed;
        // the fold's weight as last drawn: 0 spread (the flight's) .. 1 folded along the forearm
        public float FoldWeight => foldW;
        // finger k's joint j (0 = the wrist .. Segments = the tip), world, as last posed
        public Vector3 Joint(int k, int j) => joints[k * (S + 1) + j];
        public Vector3 ClubRoot => clubRoot;
        public Vector3 ClubTip => clubTip;
        // the heel's end (its root is ClubTip); = ClubTip without a heel
        public Vector3 HeelEnd => heelEnd;
        // the thumb's joint j (0 = the club's tip .. ThumbSegments = the claw's point), world
        public Vector3 ThumbJoint(int j) => thumb[j];

        public FingerWingRuntime(FingerWing part, CreatureSim sim, int wing, int firstExtra)
        {
            p = part; this.sim = sim; w = wing; extra = firstExtra;
            leg = sim.Species.wings[w].leg;
            F = part.Fingers; S = part.Segments; TS = part.ThumbSegments;
            T = sim.TimeScale;
            joints = new Vector3[F * (S + 1)];
            thumb = new Vector3[TS + 1];
        }

        public PartStage Stage => PartStage.Late;

        public void Step(in StepCtx c, float dt)
        {
            CreatureFlight fl = sim.Flight;
            if (fl == null || !(dt > 0f)) return;
            float want = fl.Mode == FlightMode.Ground ? 0f : 1f;
            airW = airW < 0f ? want : Mathf.MoveTowards(airW, want, dt / (kAirBlendSeconds * T));
        }

        static Vector3 Pos(in Matrix4x4 m) => new Vector3(m.m03, m.m13, m.m23);

        // a rotation looking along d with up toward the hint (fallback when the hint is along d)
        static Quaternion Look(Vector3 d, Vector3 upHint, Vector3 fallbackUp)
        {
            Vector3 u = upHint - d * Vector3.Dot(upHint, d);
            if (u.sqrMagnitude < 1e-8f) u = fallbackUp - d * Vector3.Dot(fallbackUp, d);
            if (u.sqrMagnitude < 1e-8f) u = PartMeshEmitter.Unit(Vector3.Cross(d, Vector3.right), Vector3.up);
            return Quaternion.LookRotation(d, u);
        }

        public void WriteBones(Matrix4x4[] dst, int o)
        {
            CreatureSim s = sim;
            CreatureFlight fl = s.Flight;
            if (fl == null) return;
            CreatureSpecies sp = s.Species;
            float sc = s.SizeScale;
            var scale = new Vector3(sc, sc, sc);
            int aj = sp.legs[leg].attachJoint;
            Quaternion girdle = s.Rotations[aj];
            Vector3 gUp = girdle * Vector3.up, gRight = girdle * Vector3.right, gFwd = girdle * Vector3.forward;
            float side = fl.Wings.Side(w);
            Vector3 wrist = Pos(dst[o + sp.LegBone(leg, 2)]), elbow = Pos(dst[o + sp.LegBone(leg, 1)]);
            Vector3 forearm = PartMeshEmitter.Unit(wrist - elbow, -gUp);

            // the fold's weight: the ground's (1 on the ground, 1 - the air blend while launching / landing) x the drawn
            // fold, eased
            float gw = airW < 0f ? (fl.Mode == FlightMode.Ground ? 1f : 0f) : 1f - airW;
            foldW = gw * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(fl.Wings.DrawnFold(w)));

            // ---- the club: the wrist down to the walked contact, shrinking into the wrist with the handover
            float hw = Mathf.Clamp01(fl.Wings.HandWeight[w]);
            Vector3 end = wrist + (fl.Wings.HandContact[w] - wrist) * hw;
            Vector3 clubDir = PartMeshEmitter.Unit(end - wrist, forearm);
            clubRoot = wrist; clubTip = end;
            dst[o + extra + p.ClubBone] = Matrix4x4.TRS(wrist, Look(clubDir, gFwd, gUp), scale);

            // ---- the heel: from the contact straight back along the ground (the heading reversed, in the planted foot's
            // ground plane), shrinking with the handover like the club; zero length without one
            Vector3 gn = s.Legs[leg].footNormal;
            gn = gn.sqrMagnitude > 0.5f ? gn.normalized : Vector3.up;
            Vector3 heelDir = PartMeshEmitter.Unit(-gFwd + gn * Vector3.Dot(gFwd, gn), -gFwd);
            heelEnd = end + heelDir * (p.heelLength * sc * hw);
            dst[o + extra + p.HeelBone] = Matrix4x4.TRS(end, Look(heelDir, gn, gUp), scale);

            // ---- fingers: rooted at the heel's end (the wrist without a heel). Folded: toward the tip the wrist-rooted
            // fold gives (foldDir in the arm-point frame, fanned about its up); spread: along the flight's. The direction
            // is blended (slerp), the rotation built after it - no sweep through the body mid-blend
            bool heel = p.heelLength > 0f;
            Vector3 root = heel ? heelEnd : wrist;
            Matrix4x4 frame = FingerWing.FoldArmFrame(wrist, elbow, gRight, 1f);
            Vector3 fu = PartMeshEmitter.Unit(frame.GetColumn(1), gUp);
            Vector3 fd = PartMeshEmitter.Unit(frame.MultiplyVector(new Vector3(p.foldDir.x * side, p.foldDir.y, p.foldDir.z)), -forearm);
            for (int k = 0; k < F; k++)
            {
                float len = p.FingerLen(k) * sc;
                // finger 0 is the outermost folded too (as spread: the leading edge): the fan runs outer -> inner with k
                Vector3 kd = Quaternion.AngleAxis((0.5f * (F - 1) - k) * p.foldFanDeg * side, fu) * fd;
                float drop = p.FoldDrop(k);
                if (drop > 0f)
                {
                    // turn toward the body's down side (same for both wings: no mirroring needed)
                    Vector3 dax = Vector3.Cross(kd, -gUp);
                    if (dax.sqrMagnitude > 1e-8f) kd = Quaternion.AngleAxis(drop, dax.normalized) * kd;
                }
                // aimed from the heel's end (every finger the same line: spread roots give a parallel bundle)
                if (heel) kd = PartMeshEmitter.Unit(wrist + kd * len - root, kd);
                Vector3 fRoot = root;
                if (heel && F > 1 && p.fingerRootSpread > 0f)
                    fRoot = heelEnd - (heelEnd - end) * (p.fingerRootSpread * k / (F - 1));
                Matrix4x4 fb = dst[o + sp.WingBone(w, k)];
                Vector3 sd = PartMeshEmitter.Unit(fb.GetColumn(2), kd);
                Vector3 su = fb.GetColumn(1);
                Vector3 d = foldW >= 1f ? kd : foldW <= 0f ? sd : PartMeshEmitter.Unit(Vector3.Slerp(sd, kd, foldW), kd);
                Vector3 u = foldW >= 1f ? fu : foldW <= 0f ? su : Vector3.Slerp(su.normalized, fu, foldW);
                Quaternion q = Look(d, u, gUp);
                // folded curl toward the body's midline: segment j turned by curl x (j+1)/S about the axis swinging d inward
                float curl = p.foldCurlDeg * foldW;
                Vector3 cax = Vector3.zero;
                if (curl > 0f)
                {
                    Vector3 inward = -side * gRight;
                    inward -= d * Vector3.Dot(inward, d);
                    if (inward.sqrMagnitude > 1e-8f) cax = Vector3.Cross(d, inward.normalized);
                    if (cax.sqrMagnitude > 1e-8f) cax.Normalize(); else curl = 0f;
                }
                Vector3 at = fRoot;
                float seglen = len / S;
                joints[k * (S + 1)] = at;
                for (int j = 0; j < S; j++)
                {
                    Vector3 dj = d; Quaternion qj = q;
                    if (curl > 0f)
                    {
                        Quaternion cq = Quaternion.AngleAxis(curl * (j + 1) / S, cax);
                        dj = cq * d; qj = cq * q;
                    }
                    dst[o + extra + p.FingerBone(k, j)] = Matrix4x4.TRS(at, qj, scale);
                    at += dj * seglen;
                    joints[k * (S + 1) + j + 1] = at;
                }
            }

            // ---- the thumb: rooted at the club's tip. Relaxed: on round the club's bend (the forearm -> club turn) by
            // thumbRelaxCurlDeg, back up along the club; raised: forward along the heading, lifted kThumbLiftDeg
            Vector3 axis = Vector3.Cross(forearm, clubDir);
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.Cross(clubDir, gUp) * -1f;
            axis = PartMeshEmitter.Unit(axis, gRight);
            Vector3 heading = PartMeshEmitter.Unit(gFwd - Vector3.up * Vector3.Dot(gFwd, Vector3.up), gFwd);
            float lift = kThumbLiftDeg * Mathf.Deg2Rad;
            Vector3 raised = heading * Mathf.Cos(lift) + Vector3.up * Mathf.Sin(lift);
            float raise = p.Raise, seg = p.thumbLength * sc / TS;
            Vector3 pos = end;
            thumb[0] = pos;
            for (int j = 0; j < TS; j++)
            {
                Vector3 relaxed = Quaternion.AngleAxis(p.thumbRelaxCurlDeg * (j + 1) / TS, axis) * clubDir;
                Vector3 d = PartMeshEmitter.Unit(Vector3.Slerp(relaxed, raised, raise), raised);
                dst[o + extra + p.ThumbBone(j)] = Matrix4x4.TRS(pos, Look(d, Vector3.Cross(axis, d), gUp), scale);
                pos += d * seg;
                thumb[j + 1] = pos;
            }
            posed = true;
        }

        public void EncapsulateBounds(ref Vector3 lo, ref Vector3 hi)
        {
            if (!posed) return;
            for (int i = 0; i < joints.Length; i++) { lo = Vector3.Min(lo, joints[i]); hi = Vector3.Max(hi, joints[i]); }
            for (int i = 0; i < thumb.Length; i++) { lo = Vector3.Min(lo, thumb[i]); hi = Vector3.Max(hi, thumb[i]); }
            lo = Vector3.Min(lo, clubRoot); hi = Vector3.Max(hi, clubRoot);
            lo = Vector3.Min(lo, heelEnd); hi = Vector3.Max(hi, heelEnd);
        }

        static readonly Color kFinger = new Color(0.25f, 0.75f, 0.69f), kClub = new Color(0.9f, 0.6f, 0.3f), kThumb = new Color(0.95f, 0.9f, 0.8f);

        // F3: every finger's polyline, the club and its heel, the thumb claw.
        public void DrawDebug(ICreatureDebugDraw dd)
        {
            if (!posed) return;
            for (int k = 0; k < F; k++)
            {
                int b = k * (S + 1);
                for (int j = 0; j < S; j++) dd.Line(joints[b + j], joints[b + j + 1], kFinger);
            }
            dd.Line(clubRoot, clubTip, kClub);
            dd.Line(clubTip, heelEnd, kClub);
            for (int j = 0; j < TS; j++) dd.Line(thumb[j], thumb[j + 1], kThumb);
        }
    }
}
