// Creature kit: DigitWing - a wing whose wing IS its fingers (Vesper step 1, skeleton only). The arm, the beat, the fold,
// launch / landing and the wing-walk are the flight system's (a WingPart: CreatureFlight + CreatureWings; the planted
// wrist is CreatureLegs' foot and always wins on the ground). On top of the flight's bones this part adds:
//   fingers   one jointed chain per finger (spec.FingerCount, 4 by default), rooted at the wrist and aimed by the flight's
//             finger direction (spread in the air, folded along the forearm on the ground), fingerSegments segments each.
//             Every joint bends in 3D over the segment before it (the frame is carried down the chain):
//               air     a lag / flex about the finger's cross axis driven by the beat (AngleChain on the stroke angle:
//                       each segment follows the one before with a damped spring, flexHz / flexDamping; the bend softly
//                       saturates at flexDeg per joint) and, gliding, a small billow up (kBillow x flexDeg per joint);
//                       in the landing flare (WingSpec.landingFlare) the drawn stroke is held raised and every joint cups
//                       up toward flareCupDeg (the air under the pitched-up hand), blended by the flare's weight;
//               ground  a droop toward world down (a damped spring per joint toward droopDeg x the sine of the segment's
//                       angle off the vertical) and, opt-in (foldCurlDeg > 0), a curl in toward the body: every joint
//                       bends toward the spine (the line through the shoulder joint along the body) by foldCurlDeg x the
//                       sine of the segment's angle off that direction - accumulating to the tips, a bat wrapping its
//                       folded wings round itself - eased out as a joint comes in from the wrist's line toward the spine
//                       (never across it), blended out by the air weight and as the wing unfolds (the drawn fold);
//             every joint's bend clamped to maxBendDeg. The ground (walking: the nearest planted foot's plane; flaring and
//             touching down: the flight's ground below) keeps every joint its radius above it: a sinking segment turns up
//             within the bend limit, and if the chain still sinks the whole finger is lifted at the root, off the flight's
//             finger direction (RootLiftDeg: the least lift that clears it, a bounded bisection).
//   thumb     a small claw of thumbSegments short bones: an arc from the wrist ending on the flight's ThumbTip (forward along
//             the arm's leading side in the air; on the ground the walked contact), curling down by thumbCurlDeg. One
//             thumb: the part's thumbLength is the flight's spec.thumbLength (ConfigureRuntimeSpec). Its joint radii:
//             thumbRadius at the root (0 = half the leading finger's root) tapering to 0.3 x it.
//   hand      (opt-in: handSegments > 0; Vesper's front feet) on the ground the wrist is held handHeight above the walked
//             contact (WingSpec.groundHandHeight: the flight draws the arm to it, handLeanDeg back toward the shoulder) and
//             handSegments short metacarpal bones curve DOWN from the wrist to the contact (an arc on the chord: its first
//             bone handCurlDeg / 2 shallower than the chord, toward the forearm's heading, each next one handCurlDeg /
//             handSegments steeper; its last joint stands its radius above the contact). The fingers are rooted at the hand's end - the knuckle on the ground - and run back and
//             up under the forearm from there, and the thumb leaves the knuckle forward (a hook on the hand, the claw beyond
//             it as below). Blended by the arm's handover (CreatureWings.HandWeight): in the air the hand shrinks into the
//             wrist and every chain is rooted there as without it. 0 = none (the fingers and the thumb at the wrist).
//   claw      (Vesper rev 3 task 2b, opt-in: clawLength > 0) a claw beyond the thumb's tip - the walked contact stays where
//             it is, so the gait and the arm are untouched: clawSegments bones leaving the tip forward along the arm's
//             leading side, raised clawRaiseDeg off the ground plane (in the air: off the hand's plane; blended by the
//             air weight) and curling down by clawCurlDeg to its point, kept above the ground (a bat's thumb: it walks on
//             the pad, the hooked claw held forward). The thumb's radii taper over thumb + claw. 0 = no claw bones.
// Joint radii are authored (fingerRadius per finger at its root, tapering to fingerTaper x it at the tip): they become the
// skin later; F3 draws them (DrawDebug). No mesh in this step: the species needs SkeletonOnly (a step 1 requirement that goes
// away with the skin in step 3).
// Bones: the flight's (WingBoneLayout.Bones(spec)), then fingers x fingerSegments (finger k's segment j at k x fingerSegments
// + j: at the segment's root joint, +Z along it, +Y its dorsal side), then thumbSegments (the claw, root first), then the
// claw's clawSegments, then the hand's handSegments (wrist first).
// Allocation-free after construction; main thread.
using System;
using UnityEngine;

namespace CreatureKit
{
    [Serializable]
    [Part("DigitWing", PartKind.Wing, Bones = "as Wing + fingers x fingerSegments + thumbSegments",
          Summary = "A wing that is its fingers: on an arm limb (a Leg2Bone it names), flown, folded and walked on like a Wing (CreatureFlight + CreatureWings), with one jointed 3D chain per finger rooted at the wrist and aimed by the flight's finger directions - the fingers flex and lag with the beat and billow gliding in the air, droop under gravity (above the ground) when folded on the ground, bend-limited - and a small forward thumb claw curling down. Skeleton only for now (no mesh: needs SkeletonOnly until the skin comes in Vesper step 3); joint radii authored, drawn by F3.",
          System = "CreatureFlight + CreatureWings (beat, fold, wing-walk) + DigitWingRuntime (finger chains, thumb; stage Late)",
          MaterialLayers = new[] { 8, 0, 2 }, KitOnly = true,
          UseWhen = "skeleton-first winged creatures (Vesper): long bony fingers that will carry a membrane between them later; the arm's proportions as FleshWing's (a short humerus, a long forearm)")]
    public sealed class DigitWing : WingPart
    {
        [Param(ParamUnit.Count, "segments (bones) per finger chain", Min = 1, Max = 8, Default = "4")]
        public int fingerSegments = 4;
        [Param(ParamUnit.Metres, "each finger's joint radius at its root (one per finger, leading first; the skin later)", Example = "vesper 0.018 0.016 0.014 0.012")]
        public float[] fingerRadius = { 0.018f, 0.016f, 0.014f, 0.012f };
        [Param(ParamUnit.Fraction, "the finger tip's radius as a fraction of its root's (linear along the chain)", Min = 0.05f, Max = 1f, Default = "0.4")]
        public float fingerTaper = 0.4f;
        [Param(ParamUnit.Degrees, "air: the most the beat bends a joint over the segment before it (0 = stiff fingers)", Min = 0, Max = 45, Default = "10")]
        public float flexDeg = 10f;
        [Param(ParamUnit.Hz, "air flex and ground droop: natural frequency of a segment following the one before (the leading finger's; a shorter finger is stiffer)", Example = "vesper 2")]
        public float flexHz = 2f;
        [Param(ParamUnit.Fraction, "air flex and ground droop: damping ratio (< 0.7: the tips overshoot - a whip)", Min = 0.05f, Max = 2f, Default = "0.5")]
        public float flexDamping = 0.5f;
        [Param(ParamUnit.Degrees, "ground: the most gravity droops a joint toward world down (a segment lying level; less as it hangs)", Min = 0, Max = 45, Default = "8")]
        public float droopDeg = 8f;
        [Param(ParamUnit.Degrees, "ground, folded: each finger joint bends in toward the spine by this (x the sine of the segment's angle off that direction; eased out inside the wrist's line, never across the spine), so the folded fingers curl round the flank, more toward the tips; blended out in the air and as the wing opens. 0 = none (the shipped fold)", Min = 0, Max = 30, Default = "0", Example = "vesper 16")]
        public float foldCurlDeg;
        [Param(ParamUnit.Degrees, "ground, folded: every finger's root pitches down by this toward the girdle's down (about the horizontal across the finger), so the folded bundle runs back along and under the forearm - past the elbow - instead of rising along its line or standing up as a sail; blended out in the air and as the wing opens (with groundLiftDeg low: the lift stands the fan up first). 0 = none (the shipped fold)", Min = 0, Max = 60, Default = "0", Example = "vesper 25")]
        public float foldTuckDeg;
        [Param(ParamUnit.Fraction, "ground, folded (Vesper skin task 4): every finger's root turned this far from the flight's folded direction onto the forearm's line run back from the hand's end (the knuckle) toward the elbow, kept parallel to the body (its sideways lean dropped) - the bundle tucked under the forearm and running back past the elbow, not splayed out from it; then the tuck (foldTuckDeg) pitches it under the forearm and foldStackDeg fans the fingers below one another. Blended out in the air and as the wing opens. 0 = none (the shipped fold)", Min = 0, Max = 1, Default = "0", Example = "vesper 1")]
        public float foldUnderForearm;
        [Param(ParamUnit.Degrees, "with foldUnderForearm: each finger after the leading one pitched this much further down than the one before (a narrow fan stacked under the forearm, the leading finger nearest it)", Min = 0, Max = 20, Default = "0", Example = "vesper 4")]
        public float foldStackDeg;
        [Param(ParamUnit.Degrees, "with foldUnderForearm: the bundle's line turned this far outward (about the girdle's up) from parallel to the body - the long fingers clear the hind legs and the spine as the body bends in a turn", Min = 0, Max = 30, Default = "0", Example = "vesper 8")]
        public float foldSplayDeg;
        [Param(ParamUnit.Degrees, "the most any joint bends over the segment before it (air and ground)", Min = 1, Max = 90, Default = "25")]
        public float maxBendDeg = 25f;
        [Param(ParamUnit.Degrees, "the landing flare (WingSpec.landingFlare on): each finger joint cups up (dorsal: the air under the pitched-up hand billows the span) toward this, blended by the flare's weight - the air flex's billow, harder (softly saturated at flexDeg like it)", Min = 0, Max = 45, Default = "8")]
        public float flareCupDeg = 8f;
        [Param(ParamUnit.Metres, "the thumb claw's length along its curve", Example = "vesper 0.08")]
        public float thumbLength = 0.08f;
        [Param(ParamUnit.Degrees, "the thumb claw's curl down from its root to its tip", Min = 0, Max = 120, Default = "40")]
        public float thumbCurlDeg = 40f;
        [Param(ParamUnit.Count, "segments (bones) of the thumb claw", Min = 1, Max = 4, Default = "2")]
        public int thumbSegments = 2;
        [Param(ParamUnit.Metres, "the thumb claw's root joint radius (it tapers to 0.3 x it at the tip); 0 = half the leading finger's root radius (Vesper rev 3 task 2b: a claw F3 shows)", Min = 0f, Default = "0", Example = "vesper 0.02")]
        public float thumbRadius;
        [Param(ParamUnit.Metres, "a claw beyond the thumb's tip (the walked contact): forward along the arm's leading side, raised and curling down to its point - the thumb claw one can see; 0 = none (the thumb ends on its tip)", Min = 0f, Default = "0", Example = "vesper 0.12")]
        public float clawLength;
        [Param(ParamUnit.Count, "segments (bones) of the claw (with clawLength > 0)", Min = 1, Max = 4, Default = "2")]
        public int clawSegments = 2;
        [Param(ParamUnit.Degrees, "the claw's first segment raised this far off the ground plane (in the air: off the hand's plane)", Min = 0, Max = 80, Default = "30")]
        public float clawRaiseDeg = 30f;
        [Param(ParamUnit.Degrees, "the claw's curl down from its root to its point", Min = 0, Max = 160, Default = "70")]
        public float clawCurlDeg = 70f;
        [Param(ParamUnit.Count, "the ground hand (Vesper's front feet): short metacarpal bones curving down from the held-up wrist to the walked contact, the fingers and the thumb rooted at its end (the knuckle); 0 = none (they root at the wrist, the arm walks on the wrist / thumb as the flight's spec says)", Min = 0, Max = 4, Default = "0", Example = "vesper 2")]
        public int handSegments;
        [Param(ParamUnit.Metres, "with handSegments: the wrist held this far above the walked contact (WingSpec.groundHandHeight)", Min = 0f, Default = "0.12", Example = "vesper 0.13")]
        public float handHeight = 0.12f;
        [Param(ParamUnit.Degrees, "with handSegments: the wrist this far back from over the contact toward the shoulder (deg off the ground's normal; WingSpec.groundHandLeanDeg)", Min = 0, Max = 60, Default = "25", Example = "vesper 15")]
        public float handLeanDeg = 25f;
        [Param(ParamUnit.Degrees, "with handSegments: the hand's curve down - its last bone this much steeper than its first (an arc on the wrist -> contact chord: the first bone half this shallower, toward the forearm's heading)", Min = 0, Max = 150, Default = "60", Example = "vesper 60")]
        public float handCurlDeg = 60f;
        [Param(ParamUnit.Metres, "with handSegments: the hand's joint radius at the wrist (it tapers to 0.7 x it at the knuckle on the ground); 0 = the leading finger's root radius x 1.5", Min = 0f, Default = "0", Example = "vesper 0.035")]
        public float handRadius;
        [Param(ParamUnit.Metres, "with an ImplicitSkin (Vesper skin): the thick, manta-like membrane's full thickness at its root (the flank, the forearm, the hand), its root sunk in the body; also meshes the hand, the thumb and its claw. 0 = no membrane (the species then needs SkeletonOnly, as without the skin)", Min = 0f, Default = "0", Example = "vesper 0.05")]
        public float membraneRootThickness;
        [Param(ParamUnit.Metres, "with the membrane: its full thickness along the leading edge (the leading finger, halving to its tip; the bat web's free edge to the chest)", Min = 0f, Default = "0", Example = "vesper 0.035")]
        public float membraneLeadThickness;
        [Param(ParamUnit.Fraction, "with the membrane: the trailing rim's thickness as a fraction of the root's (linear from the root out)", Min = 0.05f, Max = 1f, Default = "0.3")]
        public float membraneTaper = 0.3f;
        [Param(ParamUnit.Fraction, "with the membrane: how far the rounded rim bulges past the rim's line, x half the rim's thickness (1 = a half round)", Min = 0.2f, Max = 2f, Default = "1")]
        public float membraneRimRound = 1f;
        [Param(ParamUnit.Fraction, "with the membrane: the share of the flank, from the shoulder's joint to the hip's, its root runs along (the trailing rim then ends on the flank there, not on the thigh). 0 = all of it, to the thigh (as before)", Min = 0f, Max = 1f, Default = "0", Example = "vesper 0.5")]
        public float membraneAttach;
        [Param(ParamUnit.Fraction, "with the membrane: the front web's (propatagium's) free edge this share of the way from the arm to the chest and neck base - small: a slim leading edge along the arm. 0 = all the way (as before)", Min = 0f, Max = 1f, Default = "0", Example = "vesper 0.35")]
        public float membraneWebReach;
        [Param(ParamUnit.Flag, "with the membrane (mesh fix 2026-10-23): a fold-safe membrane - the plagiopatagium rides membrane frames (SkinHelpers: a root and a rim frame per station, the rim on the trailing edge through the posed finger tips, both turned to the membrane's local frame) instead of blending arm, spine and finger-tip bones up to 150 deg apart; the front web rides the arm alone; the roots along each patch smoothed. Off: as before", Default = "0", Example = "vesper 1")]
        public bool membraneFoldSafe;
        // (opt-in, Vesper 2026-10-28; the user: the blades "are actually the folded wings ... it is this folded up skin that it
        // is flying with") the folded wing laid on a model's own line: folded on the ground, every finger's segment j is
        // posed on foldLinePos[j] / foldLineFwd[j] / foldLineUp[j] in the bone frame of spine joint foldLineJoint, or of the
        // arm's forearm (foldLineOnArm) (all
        // fingers on the same line, a bundle - the WingWalker's blade), blended in by the ground weight x the drawn fold
        // eased; open, the flight's own fingers. A skin bound to the fingers on that line (VesperModelSkin.py: the blade's
        // vertices fanned over the four fingers) is carried out with them into the wing. Empty = off.
        [Param(ParamUnit.Joint, "(opt-in, with foldLinePos) the spine joint whose bone carries the folded fingers' line", Min = 0)] public int foldLineJoint;
        // (the user, 2026-10-29: "make the folded wings parts of the wingarm, not part of the main body") the line carried by
        // the arm's forearm bone instead: the folded wing moves with the arm it is folded along
        // The arm's frame is built from the arm's own points, not the forearm bone's roll (the IK pole rolls the bone
        // differently in the bind and in the walk, swinging the far end of the line): FoldArmFrame
        [Param(ParamUnit.Flag, "(opt-in, with foldLinePos) the folded line rides the wing arm (FoldArmFrame: at the wrist, up the forearm, rolled by the shoulder joint's right; foldLineJoint unused)")] public bool foldLineOnArm;

        // (opt-in, with foldLineOnArm; 2026-10-29) the folded fingers run up the forearm, past the elbow and up along the
        // upper arm into the blade: segments from this one on ride the humerus bone itself - the blade then moves with the
        // shoulder flesh it grows from, roll and all (on the forearm it sheared there as the elbow bent; on a frame built from
        // the arm's points it sheared by the IK pole's roll). 0 = all on the forearm
        [Param(ParamUnit.Count, "(opt-in, with foldLineOnArm) folded segments from this one on ride the upper arm (0 = all on the forearm)", Min = 0, Max = 8)] public int foldLineUpperFrom;

        // The folded line's arm frame: origin the wrist, forward up the forearm (wrist -> elbow), up square to it and to the
        // shoulder joint's right (so a mirrored arm's frame is the mirror of this one: the line mirrors by its local x).
        public static Matrix4x4 FoldArmFrame(Vector3 wrist, Vector3 elbow, Vector3 jointRight, float scale)
        {
            Vector3 z = PartMeshEmitter.Unit(elbow - wrist, Vector3.up);
            Vector3 y = PartMeshEmitter.Unit(Vector3.Cross(z, jointRight), Vector3.up);
            return Matrix4x4.TRS(wrist, Quaternion.LookRotation(z, y), new Vector3(scale, scale, scale));
        }
        [Param(ParamUnit.Metres, "(opt-in) folded on the ground: each finger segment's origin in foldLineJoint's bone frame (fingerSegments entries, scale 1; empty = off)")] public Vector3[] foldLinePos = new Vector3[0];
        [Param(ParamUnit.Direction, "(opt-in, with foldLinePos) each folded segment's forward in that frame")] public Vector3[] foldLineFwd = new Vector3[0];
        [Param(ParamUnit.Direction, "(opt-in, with foldLinePos) each folded segment's up in that frame")] public Vector3[] foldLineUp = new Vector3[0];

        public bool FoldLine => foldLinePos != null && foldLinePos.Length > 0;

        public DigitWing() { spec = DefaultSpec(); }

        // The default wing: four long fingers fanned from the leading edge back, folded steep along the forearm on the
        // ground (the FleshWing's proven wing-walk: a tall stance standing on the thumb claw, thumbPlant).
        public static WingSpec DefaultSpec() => new WingSpec
        {
            restTip = new Vector3(0.6f, 0.06f, 0.04f), comfortUp = 0.5f, comfortDown = 0.6f, strokePlaneDeg = 10f,
            pronationDeg = 18f, overshootUp = 0.08f, upstrokeDuration = 0.3f, upstrokeFold = 0.5f, foldReach = 0.3f,
            fingerLengths = new[] { 1.5f, 1.3f, 1.1f, 0.9f },
            fingerSpreadDeg = new[] { 20f, 42f, 64f, 86f },
            fingerFoldDeg = new[] { 160f, 162.5f, 165f, 167.5f },
            fingerMinGapDeg = 2f, fingerFoldGapDeg = 3.5f,
            groundLiftDeg = 68f, groundTallStance = true, fanRearRollsWithFan = true, thumbPlant = true, groundWristLift = 0.08f,
            groundFlankRise = 0.6f, flankPatches = 6, thumbLength = 0.08f, membraneRearJoint = 9, membraneFrontJoint = 4,
            trailingRib = 0.5f, area = 3f, scallop = 0f,
        };

        public int Fingers => spec.FingerCount;
        public int Segments => Mathf.Max(1, fingerSegments);
        public int ThumbSegments => Mathf.Max(1, thumbSegments);
        public int ClawSegments => clawLength > 0f ? Mathf.Clamp(clawSegments, 1, 4) : 0;
        public int HandSegments => handSegments > 0 ? Mathf.Min(handSegments, 4) : 0;
        public int ExtraBones => Fingers * Segments + ThumbSegments + ClawSegments + HandSegments;
        public override int BoneCount(in SpeciesCtx c) => FlightBones + ExtraBones;
        public override int MeshOrder => 100;   // a new type: after every shipped vertex (it emits only with an ImplicitSkin)

        // finger k's segment j (0 = at the wrist), the thumb's segment j (then the claw's, j >= ThumbSegments): bone offsets
        // from the part's first own bone
        public int FingerBone(int k, int j) => k * Segments + j;
        public int ThumbBone(int j) => Fingers * Segments + j;
        public int HandBone(int j) => Fingers * Segments + ThumbSegments + ClawSegments + j;

        // finger k's joint j radius (0 = the root at the wrist .. Segments = the tip), at scale 1
        public float JointRadius(int k, int j)
        {
            float r0 = fingerRadius != null && k < fingerRadius.Length ? fingerRadius[k] : 0f;
            return r0 * Mathf.Lerp(1f, fingerTaper, j / (float)Segments);
        }

        // one thumb: the drawn claw's length is the walked contact's (CreatureWings.ThumbTip reads spec.thumbLength)
        // the ground hand (handSegments): the flight holds the wrist up over the contact (WingSpec.groundHandHeight)
        protected internal override void ConfigureRuntimeSpec(WingSpec runtime)
        {
            runtime.thumbLength = thumbLength;
            if (HandSegments > 0) { runtime.groundHandHeight = handHeight; runtime.groundHandLeanDeg = handLeanDeg; }
        }

        protected override void CopyArrays()
        {
            base.CopyArrays();
            fingerRadius = (float[])fingerRadius?.Clone();
            foldLinePos = (Vector3[])foldLinePos?.Clone(); foldLineFwd = (Vector3[])foldLineFwd?.Clone(); foldLineUp = (Vector3[])foldLineUp?.Clone();
        }

        protected override bool DrawsLandingFlare => true;   // its drawn pose reads WingSpec.landingFlare (the flare's pose)

        public override string Validate(in SpeciesCtx c)
        {
            string e = base.Validate(c);
            if (e != null) return e;
            bool skin = HasSkin(c);
            if (c.Module<SkeletonOnly>() == null && !(skin && membraneRootThickness > 0f))
                return skin ? $"{id}: with an ImplicitSkin a DigitWing draws its thick membrane: membraneRootThickness must be > 0 (or the species keeps the SkeletonOnly module)"
                            : $"{id}: a DigitWing has no skin yet (Vesper step 1): the species needs the SkeletonOnly module";
            if (!(membraneRootThickness >= 0f) || !(membraneLeadThickness >= 0f)) return $"{id}: membraneRootThickness, membraneLeadThickness >= 0";
            if (!(membraneAttach >= 0f) || membraneAttach > 1f || !(membraneWebReach >= 0f) || membraneWebReach > 1f) return $"{id}: membraneAttach, membraneWebReach in 0..1";
            if (!(membraneTaper >= 0.05f) || membraneTaper > 1f || !(membraneRimRound >= 0.2f) || membraneRimRound > 2f) return $"{id}: membraneTaper in 0.05..1, membraneRimRound in 0.2..2";
            if (fingerSegments < 1 || fingerSegments > 8) return $"{id}: fingerSegments in 1..8";
            if (FoldLine)
            {
                int fs = Mathf.Clamp(fingerSegments, 1, 8);
                if (foldLinePos.Length != fs || foldLineFwd == null || foldLineFwd.Length != fs || foldLineUp == null || foldLineUp.Length != fs)
                    return $"{id}: foldLinePos, foldLineFwd and foldLineUp need one entry per finger segment ({fs})";
                if (!foldLineOnArm && (foldLineJoint < 0 || (c.Joints > 0 && foldLineJoint >= c.Joints))) return $"{id}: foldLineJoint must be a spine joint";
                for (int j = 0; j < fs; j++)
                    if (!(foldLineFwd[j].sqrMagnitude > 1e-8f) || !(Vector3.Cross(foldLineFwd[j], foldLineUp[j]).sqrMagnitude > 1e-8f))
                        return $"{id}: foldLine segment {j}: forward and up must be non-zero and not parallel";
            }
            if (thumbSegments < 1 || thumbSegments > 4) return $"{id}: thumbSegments in 1..4";
            if (fingerRadius == null || fingerRadius.Length != spec.FingerCount) return $"{id}: fingerRadius needs one radius per finger ({spec.FingerCount})";
            for (int k = 0; k < fingerRadius.Length; k++) if (!(fingerRadius[k] > 0f)) return $"{id}: fingerRadius[{k}] > 0";
            if (!(fingerTaper > 0f) || fingerTaper > 1f) return $"{id}: fingerTaper in (0, 1]";
            if (!(flexDeg >= 0f) || !(droopDeg >= 0f)) return $"{id}: flexDeg, droopDeg >= 0";
            if (!(foldCurlDeg >= 0f) || foldCurlDeg > 30f) return $"{id}: foldCurlDeg in 0..30";
            if (!(foldTuckDeg >= 0f) || foldTuckDeg > 60f) return $"{id}: foldTuckDeg in 0..60";
            if (!(foldUnderForearm >= 0f) || foldUnderForearm > 1f || !(foldStackDeg >= 0f) || foldStackDeg > 20f || !(foldSplayDeg >= 0f) || foldSplayDeg > 30f) return $"{id}: foldUnderForearm in 0..1, foldStackDeg in 0..20, foldSplayDeg in 0..30";
            if (!(flexHz > 0f) || !(flexDamping > 0f) || !(maxBendDeg > 0f)) return $"{id}: flexHz, flexDamping, maxBendDeg > 0";
            if (!(thumbLength > 0f) || !(thumbCurlDeg >= 0f) || thumbCurlDeg > 120f) return $"{id}: thumbLength > 0, thumbCurlDeg in 0..120";
            if (!(thumbRadius >= 0f)) return $"{id}: thumbRadius >= 0 (0 = half the leading finger's root radius)";
            if (!(clawLength >= 0f)) return $"{id}: clawLength >= 0 (0 = no claw)";
            if (clawLength > 0f && (clawSegments < 1 || clawSegments > 4)) return $"{id}: clawSegments in 1..4";
            if (!(clawRaiseDeg >= 0f) || clawRaiseDeg > 80f || !(clawCurlDeg >= 0f) || clawCurlDeg > 160f) return $"{id}: clawRaiseDeg in 0..80, clawCurlDeg in 0..160";
            if (!(flareCupDeg >= 0f) || flareCupDeg > 45f) return $"{id}: flareCupDeg in 0..45";
            if (handSegments < 0 || handSegments > 4) return $"{id}: handSegments in 0..4";
            if (handSegments > 0 && (!(handHeight > 0f) || !(handLeanDeg >= 0f) || handLeanDeg > 60f || !(handCurlDeg >= 0f) || handCurlDeg > 150f || !(handRadius >= 0f)))
                return $"{id}: with handSegments, handHeight > 0, handLeanDeg in 0..60, handCurlDeg in 0..150, handRadius >= 0";
            return null;
        }

        public override IPartRuntime CreateRuntime(in PartCtx c)
        {
            if (c.Sim == null || c.Sim.Flight == null) return null;
            int w = PteroWing.WingIndex(KitView.Parts(c.Species), c.Index);
            return new DigitWingRuntime(this, c.Sim, w, c.Species.Layout.Start(c.Index) + FlightBones);
        }

        static bool HasSkin(in SpeciesCtx c)
        {
            for (int i = 0; i < c.Parts.Count; i++) if (c.Parts[i] is ImplicitSkin) return true;
            return false;
        }

        // ------------------------------------------------------------ the skin (Vesper skin task 3)
        // Only for a species with an ImplicitSkin and membraneRootThickness > 0; without: nothing (as before the skin).
        //   the membrane  ThickMembrane: thick, two-sided, from the four fingers back to the flank and the hind knee, and the
        //                 bat web from the arm to the chest
        //   the hand      (handSegments) a short, thick, fleshy tube from the wrist down its bones to the knuckle's pad, the
        //                 palm wider than deep (kPalmWide x kPalmDeep), each ring rigid to its bone
        //   the thumb     a tube through its bones, tapering, and its claw (clawLength) a keratin cone curling down
        //                 (LimbLoft.Claw), rigid to the claw's first bone
        const int kHandAround = 12, kThumbAround = 8, kClawAround = 8;
        const float kPalmWide = 1.2f, kPalmDeep = 0.85f, kPadOut = 0.7f, kClawFlat = 0.6f;

        public override void EmitMesh(PartMeshEmitter m, in PartCtx c)
        {
            if (!(membraneRootThickness > 0f) || ImplicitSkin.Of(m.Species) == null) return;
            ThickMembrane.Build(m, this, c.Index).Emit(m);
            // (opt-in) the skin draws the hand from its own cross-sections (ImplicitSkin.sections on this wing): no palm loft
            ImplicitSkin skin = ImplicitSkin.Of(m.Species);
            if (skin.HasModelMesh) return;   // the model's own mesh draws the hand, the thumb and the claws
            EmitHand(m, m.Species.Layout.Start(c.Index) + FlightBones, skin == null || !skin.HasSections(id));
        }

        float RootRadius => handRadius > 0f ? handRadius : 1.5f * JointRadius(0, 0);
        float ThumbRoot => thumbRadius > 0f ? thumbRadius : 0.5f * JointRadius(0, 0);
        static Vector3 Pos(in Matrix4x4 x) => new Vector3(x.m03, x.m13, x.m23);
        static float Ellipse(float phi, float a, float b) { float cs = Mathf.Cos(phi), sn = Mathf.Sin(phi); return 1f / Mathf.Sqrt(cs * cs / (a * a) + sn * sn / (b * b)); }

        // finger k's joint radius at a fractional joint (0 = the root .. Segments = the tip), scale 1
        public float JointRadius(int k, float joint)
        {
            float r0 = fingerRadius != null && k < fingerRadius.Length ? fingerRadius[k] : 0f;
            return r0 * Mathf.Lerp(1f, fingerTaper, Mathf.Clamp(joint, 0f, Segments) / Segments);
        }

        // A ground hand bone's length (the runtime's: the wrist -> contact chord over the curl's projection), scale 1.
        internal float HandSegLength()
        {
            int n = Mathf.Max(1, HandSegments);
            float c = handHeight / Mathf.Max(0.1f, Mathf.Cos(handLeanDeg * Mathf.Deg2Rad)), sum = 0f;
            for (int j = 0; j < n; j++) sum += Mathf.Cos((-0.5f * handCurlDeg + handCurlDeg * (j + 0.5f) / n) * Mathf.Deg2Rad);
            return c / Mathf.Max(1e-3f, sum);
        }

        void EmitHand(PartMeshEmitter m, int first, bool palm = true)
        {
            Matrix4x4[] b = m.Bones;
            int HS = HandSegments, TS = ThumbSegments, CS = ClawSegments;
            if (HS > 0 && palm)
            {
                float hs = HandSegLength(), r0 = RootRadius;
                var loft = new LimbLoft(kHandAround);
                Matrix4x4 f0 = b[first + HandBone(0)], fl = b[first + HandBone(HS - 1)];
                loft.Pole(f0.MultiplyPoint3x4(new Vector3(0f, 0f, -0.6f * r0)), PartMeshEmitter.Rigid(first + HandBone(0)), 0f);
                for (int j = 0; j <= HS; j++)
                {
                    int bone = first + HandBone(Mathf.Min(j, HS - 1));
                    Matrix4x4 f = b[bone];
                    float r = r0 * Mathf.Lerp(1f, 0.7f, (float)j / HS), a = kPalmWide * r, d = kPalmDeep * r;
                    Vector3 c = f.MultiplyPoint3x4(new Vector3(0f, 0f, j < HS ? 0f : hs));
                    loft.Ring(c, Unit(f.GetColumn(0)), Unit(f.GetColumn(1)), 0f, phi => Ellipse(phi, a, d), PartMeshEmitter.Rigid(bone), hs * j);
                }
                loft.Pole(fl.MultiplyPoint3x4(new Vector3(0f, 0f, hs + kPadOut * 0.7f * r0)), PartMeshEmitter.Rigid(first + HandBone(HS - 1)), hs * HS);
                loft.Emit(m, PartMeshEmitter.PartBody);
            }
            // the thumb: rings at its joints (the tip at its last bone's end), then the claw beyond
            {
                float tl = thumbLength / TS, rt = ThumbRoot;
                var loft = new LimbLoft(kThumbAround);
                Matrix4x4 t0 = b[first + ThumbBone(0)], tn = b[first + ThumbBone(TS - 1)];
                float R(int j) => rt * Mathf.Lerp(1f, 0.3f, (float)j / (TS + CS));
                loft.Pole(t0.MultiplyPoint3x4(new Vector3(0f, 0f, -0.5f * rt)), PartMeshEmitter.Rigid(first + ThumbBone(0)), 0f);
                for (int j = 0; j <= TS; j++)
                {
                    int bone = first + ThumbBone(Mathf.Min(j, TS - 1));
                    Matrix4x4 f = b[bone];
                    Vector3 c = f.MultiplyPoint3x4(new Vector3(0f, 0f, j < TS ? 0f : tl));
                    float r = R(j);
                    loft.Ring(c, Unit(f.GetColumn(0)), Unit(f.GetColumn(1)), 0f, phi => r, PartMeshEmitter.Rigid(bone), tl * j);
                }
                loft.Pole(tn.MultiplyPoint3x4(new Vector3(0f, 0f, tl + 0.5f * R(TS))), PartMeshEmitter.Rigid(first + ThumbBone(TS - 1)), thumbLength);
                loft.Emit(m, PartMeshEmitter.PartBody);
                if (CS > 0)
                {
                    int cb = first + ThumbBone(TS);
                    Matrix4x4 f = b[cb];
                    LimbLoft.Claw(m, Pos(f), Unit(f.GetColumn(2)), Unit(f.GetColumn(1)), R(TS), clawLength, clawCurlDeg, kClawFlat,
                                  cb, PartMeshEmitter.PartFoot, kClawAround, thumbLength);
                }
            }
        }

        static Vector3 Unit(Vector4 v) => PartMeshEmitter.Unit(v, Vector3.up);

        // The fingers laid straight on an arm already in `bones` (the skin's bind, a membrane's design pose): finger k's
        // segments from the wrist bone's origin along the flight's finger direction (WingBone(w, k): +Z, its +Y the dorsal
        // side), fingerLengths[k] / Segments each, scale 1.
        internal void LayFingers(Matrix4x4[] bones, CreatureSpecies sp, int w, int first)
        {
            WingSpec ws = sp.wings[w];
            Vector3 W = Pos(bones[sp.LegBone(ws.leg, 2)]);
            for (int k = 0; k < Fingers; k++)
            {
                Matrix4x4 fb = bones[sp.WingBone(w, k)];
                Vector3 d = Unit(fb.GetColumn(2));
                Vector3 n = (Vector3)fb.GetColumn(1);
                n = PartMeshEmitter.Unit(n - d * Vector3.Dot(n, d), PartMeshEmitter.Unit(Vector3.Cross(d, Vector3.right), Vector3.up));
                float seg = ws.fingerLengths[k] / Segments;
                for (int j = 0; j < Segments; j++)
                    bones[first + FingerBone(k, j)] = Matrix4x4.TRS(W + d * (seg * j), Quaternion.LookRotation(d, n), Vector3.one);
            }
        }

        // The skin's bind (ImplicitSkin.MidStrokeBind) for this wing's own bones, as one coherent hand on the bind's arm: the
        // fingers as the membrane's design pose lays them (ThickMembrane.DesignPose: spread on a glide's arm), carried rigidly
        // with the forearm onto the bind's; the hand's bones straight on from the wrist along the forearm, HandSegLength
        // each; the thumb from the hand's end (the knuckle) turned halfway to the girdle's forward, then its claw straight on.
        // Only the skin's meshes ride these bones (the membrane, the hand, the thumb and its claw).
        internal void WriteBindBones(Matrix4x4[] bones, CreatureSpecies sp, int w, int first, Quaternion girdle, Matrix4x4[] design)
        {
            WingSpec ws = sp.wings[w];
            int fa = sp.LegBone(ws.leg, 1);
            Matrix4x4 carry = bones[fa] * design[fa].inverse;
            for (int k = 0; k < Fingers; k++)
                for (int j = 0; j < Segments; j++)
                {
                    Matrix4x4 c = carry * design[first + FingerBone(k, j)];
                    bones[first + FingerBone(k, j)] = Matrix4x4.TRS(Pos(c), Quaternion.LookRotation(c.GetColumn(2), c.GetColumn(1)), Vector3.one);
                }
            Vector3 W = Pos(bones[sp.LegBone(ws.leg, 2)]), E = Pos(bones[sp.LegBone(ws.leg, 1)]);
            Vector3 fd = PartMeshEmitter.Unit(W - E, girdle * Vector3.forward);
            Vector3 up = (Vector3)bones[sp.WingBone(w, 0)].GetColumn(1);
            up = PartMeshEmitter.Unit(up - fd * Vector3.Dot(up, fd), PartMeshEmitter.Unit(Vector3.Cross(fd, Vector3.right), Vector3.up));
            Quaternion q = Quaternion.LookRotation(fd, up);
            float hs = HandSegLength();
            for (int j = 0; j < HandSegments; j++) bones[first + HandBone(j)] = Matrix4x4.TRS(W + fd * (hs * j), q, Vector3.one);
            Vector3 K = W + fd * (hs * HandSegments);
            Vector3 gf = girdle * Vector3.forward;
            gf = PartMeshEmitter.Unit(gf - up * Vector3.Dot(gf, up), fd);
            Vector3 td = PartMeshEmitter.Unit(fd + gf, gf);
            Vector3 tu = PartMeshEmitter.Unit(up - td * Vector3.Dot(up, td), up);
            Quaternion tq = Quaternion.LookRotation(td, tu);
            float tl = thumbLength / ThumbSegments, cl = ClawSegments > 0 ? clawLength / ClawSegments : 0f;
            for (int j = 0; j < ThumbSegments; j++) bones[first + ThumbBone(j)] = Matrix4x4.TRS(K + td * (tl * j), tq, Vector3.one);
            Vector3 T = K + td * thumbLength;
            for (int j = 0; j < ClawSegments; j++) bones[first + ThumbBone(ThumbSegments + j)] = Matrix4x4.TRS(T + td * (cl * j), tq, Vector3.one);
        }

        // (opt-in, ImplicitSkin's stance bind) the hand's bones on the stance's points - the wrist (c) to the middle joint (d),
        // then on toward the knuckle's contact (e), HandSegLength each - and the thumb and its claw from the knuckle forward
        // along the girdle's heading (as WriteBindBones lays them).
        internal void WriteStanceHand(Matrix4x4[] bones, int first, StanceLimb q, Quaternion girdle)
        {
            int HS = HandSegments;
            Vector3 p = q.c;
            Vector3 up = girdle * Vector3.up;
            Vector3 fd = girdle * Vector3.forward;
            for (int j = 0; j < HS; j++)
            {
                // the first bone to the stance's middle joint, the last on to its knuckle (the model's club)
                Vector3 target = j == 0 && HS > 1 ? q.d : q.e;
                fd = PartMeshEmitter.Unit(target - p, fd);
                Vector3 u = PartMeshEmitter.Unit(up - fd * Vector3.Dot(up, fd), PartMeshEmitter.Unit(Vector3.Cross(fd, Vector3.right), Vector3.up));
                bones[first + HandBone(j)] = Matrix4x4.TRS(p, Quaternion.LookRotation(fd, u), Vector3.one);
                p = j == 0 && HS > 1 ? q.d : q.e;
            }
            Vector3 K = HS > 0 ? p : q.c;
            Vector3 gf = girdle * Vector3.forward;
            Vector3 uu = PartMeshEmitter.Unit(up - gf * Vector3.Dot(up, gf), Vector3.up);
            Quaternion tq = Quaternion.LookRotation(PartMeshEmitter.Unit(gf, Vector3.forward), uu);
            Vector3 td = tq * Vector3.forward;
            float tl = thumbLength / ThumbSegments, cl = ClawSegments > 0 ? clawLength / ClawSegments : 0f;
            for (int j = 0; j < ThumbSegments; j++) bones[first + ThumbBone(j)] = Matrix4x4.TRS(K + td * (tl * j), tq, Vector3.one);
            Vector3 T = K + td * thumbLength;
            for (int j = 0; j < ClawSegments; j++) bones[first + ThumbBone(ThumbSegments + j)] = Matrix4x4.TRS(T + td * (cl * j), tq, Vector3.one);
        }
    }

    // One digit wing of one individual. Step (stage Late, once per tick) runs the dynamics: the flex chains on the beat,
    // the droop springs toward the targets of the last pose. WriteBones builds the pose on the flight's bones as they
    // stand in dst (the wrist, the finger directions, the fan's dorsal side): the chains, the ground plane, the thumb -
    // and keeps it for Joint / BendDeg / DrawDebug.
    public sealed class DigitWingRuntime : IPartRuntime
    {
        const float kBillow = 0.3f;          // gliding: each joint billows up this x flexDeg
        const float kFlareDamping = 1f;      // the landing flare: the flex chains' damping ratio when it is held
        const float kAirBlendSeconds = 0.25f; // the air <-> ground weight's time (x sqrt size)
        const float kThumbRadius = 0.5f;     // the thumb's root radius, x the leading finger's (it tapers to a point x 0.3)
        const int kLiftIterations = 10;      // ground: bisection steps for the root lift when the bend-limited chain sinks in
        const float kHandRadius = 1.5f, kHandTaper = 0.7f;   // the ground hand's root radius x the leading finger's; its knuckle's x it
        const float kHandThumbRaiseDeg = 15f; // the ground hand: the thumb leaves the knuckle forward, raised this off the ground

        readonly DigitWing p;
        readonly CreatureSim sim;
        readonly int w, extra, leg, F, S, TS, CS, HS;
        readonly float T;
        readonly float[] lengths, hz;
        readonly AngleChain[] flex;
        readonly Vector2[] droop, droopV, droopTarget;   // per finger x joint: deg (x dorsal, y across the finger)
        readonly Vector3[] joints;                        // per finger: S + 1 (root .. tip), world
        readonly float[] bends;                           // per finger x joint: the drawn bend (deg, sign = dorsal)
        readonly Vector3[] segDir, segUp;                 // per finger x segment: the posed direction, dorsal side
        readonly float[] rootLift;                        // per finger: the ground's lift at the root (deg)
        readonly Vector3[] thumb;                         // TS + CS + 1 joints (the thumb, then the claw)
        readonly Vector3[] hand;                          // HS + 1 joints (the wrist .. the knuckle on the ground)
        float airW = -1f;
        float heldBend, drawFlare;   // the landing flare: each joint's held (cupped) bend, the flare's weight as drawn
        float curlW;                 // the fold's curl (DigitWing.foldCurlDeg): its weight as drawn (0 = none)
        Vector3 curlIn, curlC, curlFwd;  // ... the body's inward side at the shoulder (world, unit), the shoulder joint, the body's forward
        float curlR;                 // ... the wrist's distance out from the spine (the flank: the curl fades inside it)
        float tuckW;                 // the fold's tuck (DigitWing.foldTuckDeg): its weight as drawn (0 = none)
        Vector3 tuckDown;            // ... the girdle's down (world, unit)
        float underW;                // the fold under the forearm (DigitWing.foldUnderForearm): its weight as drawn (0 = none)
        Vector3 underDir, underSide, underDown; // ... the forearm's line back from the knuckle (parallel to the body), the girdle's side, down
        bool posed;

        // RED hooks (CreatureDigitWingTests): the ground plane ignored; the chains in plain seconds
        internal static bool IgnoreGroundForTest, IgnoreSizeForTest;

        public int Wing => w;
        public int FirstExtraBone => extra;
        public int Fingers => F;
        public int Segments => S;
        public int ThumbSegments => TS;
        public int ClawSegments => CS;
        public int ThumbBones => TS + CS;   // the thumb's and the claw's
        public int HandSegments => HS;      // the ground hand's bones (DigitWing.handSegments; 0 = none)
        public bool Posed => posed;

        // finger's joint k (0 = the root at the wrist .. Segments = the tip), world, as last posed
        public Vector3 Joint(int finger, int k) => joints[finger * (S + 1) + k];
        // the bend of finger's segment k over the one before it (k = 0: over the flight's finger direction turned up by
        // RootLiftDeg), deg; + dorsal. Always within maxBendDeg.
        public float BendDeg(int finger, int k) => bends[finger * S + k];
        // the ground's lift of the whole finger at the root, off the flight's finger direction (deg; 0 off the ground)
        public float RootLiftDeg(int finger) => rootLift[finger];
        // finger's joint k radius, world
        public float Radius(int finger, int k) => p.JointRadius(finger, k) * sim.SizeScale;
        // the thumb claw's joint k (0 = the wrist .. ThumbSegments = the tip, the walked contact .. ThumbBones = the claw's
        // point), world
        public Vector3 ThumbJoint(int k) => thumb[k];
        // the ground hand's joint k (0 = the wrist .. HandSegments = the knuckle, its radius above the contact), world
        public Vector3 HandJoint(int k) => hand[k];
        // its radius, world: DigitWing.handRadius (0: 1.5 x the leading finger's root) tapering to 0.7 x it at the knuckle
        public float HandRadius(int k) => (p.handRadius > 0f ? p.handRadius : kHandRadius * p.JointRadius(0, 0)) * sim.SizeScale * Mathf.Lerp(1f, kHandTaper, k / (float)Mathf.Max(1, HS));
        // its radius, world: DigitWing.thumbRadius (0: kThumbRadius x the leading finger's root) tapering to 0.3 x it
        public float ThumbRadius(int k) => (p.thumbRadius > 0f ? p.thumbRadius : kThumbRadius * p.JointRadius(0, 0)) * sim.SizeScale * Mathf.Lerp(1f, 0.3f, k / (float)(TS + CS));

        public DigitWingRuntime(DigitWing part, CreatureSim sim, int wing, int firstExtra)
        {
            p = part; this.sim = sim; w = wing; extra = firstExtra;
            CreatureSpecies sp = sim.Species;
            leg = sp.wings[w].leg;
            F = sp.wings[w].FingerCount; S = part.Segments; TS = part.ThumbSegments; CS = part.ClawSegments; HS = part.HandSegments;
            T = sim.TimeScale;
            lengths = (float[])sp.wings[w].fingerLengths.Clone();
            hz = new float[F];
            float L0 = Mathf.Max(1e-4f, lengths[0]);
            // a shorter finger is a stiffer chain (a pendulum's frequency ~ 1 / sqrt(length))
            for (int k = 0; k < F; k++) hz[k] = part.flexHz * Mathf.Sqrt(L0 / Mathf.Max(1e-4f, lengths[k]));
            flex = new AngleChain[F];
            for (int k = 0; k < F; k++) flex[k] = new AngleChain(S + 1);
            droop = new Vector2[F * S]; droopV = new Vector2[F * S]; droopTarget = new Vector2[F * S];
            joints = new Vector3[F * (S + 1)];
            bends = new float[F * S];
            segDir = new Vector3[F * S]; segUp = new Vector3[F * S];
            rootLift = new float[F];
            thumb = new Vector3[TS + CS + 1];
            hand = new Vector3[HS + 1];
        }

        public PartStage Stage => PartStage.Late;

        public void Step(in StepCtx c, float dt)
        {
            CreatureFlight fl = sim.Flight;
            if (fl == null || !(dt > 0f)) return;
            float Te = IgnoreSizeForTest ? 1f : T;
            bool ground = fl.Mode == FlightMode.Ground;
            float want = ground ? 0f : 1f;
            if (airW < 0f) airW = want;
            else airW = Mathf.MoveTowards(airW, want, dt / (kAirBlendSeconds * Te));
            bool glide = !ground && fl.Model.Gliding;
            // the drawn stroke (the landing flare holds it raised: CreatureWings.PosedAngle) drives the flex; the flare cups
            // every joint toward flareCupDeg (WingSpec.landingFlare; 0 = the shipped billow)
            float strokeDeg = fl.Wings.PosedAngle(w) * Mathf.Rad2Deg;
            float flare = fl.Wings.FlareWeight(w);
            float billow = glide ? kBillow * p.flexDeg : 0f;
            if (flare > 0f) billow = Mathf.Lerp(billow, p.flareCupDeg, flare);
            heldBend = billow;
            float zeta = p.flexDamping;
            // (held, the flare's chains settle without ringing: damped toward critical by its weight - underdamped, the drive's
            // swing from the beat onto the held raise rang the fingers 4-5 deg a tick through the hold)
            if (flare > 0f) zeta = Mathf.Lerp(zeta, Mathf.Max(zeta, kFlareDamping), flare);
            for (int k = 0; k < F; k++)
            {
                float omega = 2f * Mathf.PI * hz[k] / Te;
                // air: the beat drives the chain's root, every segment follows the one before (the lag); gliding, a billow
                AngleChain a = flex[k];
                for (int j = 1; j <= S; j++) a.SetOffset(j, billow);
                a.Step(strokeDeg, dt, omega, zeta, p.maxBendDeg);
                // ground: each joint's droop is a damped spring toward its gravity target (the last pose's)
                int sub = Mathf.Clamp(Mathf.CeilToInt(omega * dt / 0.5f), 1, 64);
                float h = dt / sub, g = 1f - airW;
                for (int j = 0; j < S; j++)
                {
                    int i = k * S + j;
                    Vector2 target = droopTarget[i] * g, x = droop[i], v = droopV[i];
                    for (int it = 0; it < sub; it++)
                    {
                        v += (omega * omega * (target - x) - 2f * zeta * omega * v) * h;
                        x += v * h;
                    }
                    droop[i] = x; droopV[i] = v;
                }
            }
        }

        // the air flex of a joint: the chain's bend softly saturated at flexDeg (no hard stop at the stroke's turn)
        float Flex(float raw) => p.flexDeg > 0f ? p.flexDeg * (float)Math.Tanh(raw / p.flexDeg) : 0f;

        // n segments each turned curl / n further, centred on the chord: the sum of their projections on the chord per
        // unit segment length
        static float SumCos(float curlDeg, int n)
        {
            float sum = 0f;
            for (int j = 0; j < n; j++) sum += Mathf.Cos((-0.5f * curlDeg + curlDeg * (j + 0.5f) / n) * Mathf.Deg2Rad);
            return sum;
        }

        // Finger k posed from the wrist: the flight's direction d (dorsal n) turned up by lift (deg, toward the plane's
        // normal), then every joint's bend (air flex + droop, at most maxBendDeg), then the ground: a segment whose end
        // would sink below the plane + its radius is turned up toward it - never past maxBendDeg over the segment before.
        // Writes joints, segDir, segUp, bends, droopTarget; returns the deepest remaining penetration (m).
        float PoseFinger(int k, Vector3 wrist, Vector3 d, Vector3 n, float lift, float flexW, bool clamp, Vector3 g0, Vector3 gn, float sc)
        {
            if (lift > 0f)
            {
                Vector3 ax = Vector3.Cross(d, gn);
                if (ax.sqrMagnitude > 1e-10f)
                {
                    Quaternion q = Quaternion.AngleAxis(Mathf.Min(lift, Vector3.Angle(d, gn)), ax.normalized);
                    d = (q * d).normalized; n = q * n;
                }
            }
            n = PartMeshEmitter.Unit(n - d * Vector3.Dot(n, d), Vector3.up);
            Vector3 b = Vector3.Cross(n, d);
            float seg = lengths[k] * sc / S, maxB = p.maxBendDeg, worst = 0f;
            Vector3 pos = wrist;
            joints[k * (S + 1)] = pos;
            AngleChain a = flex[k];
            for (int j = 0; j < S; j++)
            {
                int i = k * S + j;
                // the gravity target in this joint's frame (the segment before it): toward world down, x the sine of the
                // angle off the vertical (a hanging segment no longer droops)
                Vector3 gp = Vector3.down - d * Vector3.Dot(Vector3.down, d);
                droopTarget[i] = new Vector2(Vector3.Dot(gp, n), Vector3.Dot(gp, b)) * p.droopDeg;
                // the bend: the air flex (dorsal) + the droop, clamped to maxBendDeg
                Vector2 e = droop[i];
                // the fold's curl in toward the body (opt-in): toward the spine (across the body) in this joint's frame, x
                // the sine of the angle off it (a segment already pointing at it curls no further), eased out as the
                // segment's straight end comes in from the wrist's line toward the spine (never across it)
                if (curlW > 0f)
                {
                    Vector3 ax = curlC - pos; ax -= curlFwd * Vector3.Dot(ax, curlFwd); ax = PartMeshEmitter.Unit(ax, curlIn);
                    Vector3 cp = ax - d * Vector3.Dot(ax, d);
                    float fade = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(-Vector3.Dot(pos + d * seg - curlC, curlIn) / curlR));
                    e += new Vector2(Vector3.Dot(cp, n), Vector3.Dot(cp, b)) * (p.foldCurlDeg * curlW * fade);
                }
                // (the landing flare: the drawn bend goes to the held cup by the flare's weight - the chains' own lag
                // settling after the beat rolled the held fan 1 deg a tick, 210-240 deg/s x sqrt s on long perch flares)
                float bend = a.Bend(j + 1);
                if (drawFlare > 0f) bend = Mathf.Lerp(bend, heldBend, drawFlare);
                e.x += flexW * Flex(bend);
                float mag = e.magnitude;
                if (mag > maxB) { e *= maxB / mag; mag = maxB; }
                Vector3 dPrev = d, nPrev = n;
                if (mag > 1e-5f)
                {
                    Vector3 toward = (n * e.x + b * e.y) / mag;
                    Quaternion q = Quaternion.AngleAxis(mag, Vector3.Cross(d, toward).normalized);
                    d = (q * d).normalized; n = q * n; b = q * b;
                }
                Vector3 next = pos + d * seg;
                if (clamp)
                {
                    float r = p.JointRadius(k, j + 1) * sc;
                    float hk = Vector3.Dot(pos - g0, gn);
                    if (Vector3.Dot(next - g0, gn) < r)
                    {
                        // the direction that puts the end on the plane + r, within maxBendDeg of the segment before
                        float want = Mathf.Clamp((r - hk) / seg, -1f, 1f);
                        Vector3 flat = d - gn * Vector3.Dot(d, gn);
                        flat = PartMeshEmitter.Unit(flat, PartMeshEmitter.Unit(b - gn * Vector3.Dot(b, gn), Vector3.forward));
                        Vector3 dn = flat * Mathf.Sqrt(1f - want * want) + gn * want;
                        if (Vector3.Angle(dPrev, dn) > maxB)
                            dn = Vector3.RotateTowards(dPrev, dn, maxB * Mathf.Deg2Rad * 0.9999f, 0f);
                        if (Vector3.Dot(dn, gn) > Vector3.Dot(d, gn))
                        {
                            Quaternion fix = Quaternion.FromToRotation(d, dn);
                            d = dn.normalized; n = fix * n; b = fix * b;
                            next = pos + d * seg;
                        }
                    }
                    float pen = r - Vector3.Dot(next - g0, gn);
                    if (pen > worst) worst = pen;
                }
                // re-square the carried frame (rounding)
                n = PartMeshEmitter.Unit(n - d * Vector3.Dot(n, d), nPrev);
                b = Vector3.Cross(n, d);
                float ang = Vector3.Angle(dPrev, d);
                bends[i] = Vector3.Dot(d, nPrev) < 0f ? -ang : ang;
                segDir[i] = d; segUp[i] = n;
                pos = next;
                joints[k * (S + 1) + j + 1] = pos;
            }
            return worst;
        }

        public void WriteBones(Matrix4x4[] dst, int o)
        {
            CreatureSim s = sim;
            CreatureFlight fl = s.Flight;
            if (fl == null) return;
            CreatureSpecies sp = s.Species;
            float sc = s.SizeScale;
            var scale = new Vector3(sc, sc, sc);
            ref WingState st = ref fl.Wings.State[w];
            Vector3 wrist = dst[o + sp.LegBone(leg, 2)].GetColumn(3);
            float flexW = airW < 0f ? 0f : airW * (1f - Mathf.Clamp01(fl.Wings.DrawnFold(w)));
            drawFlare = fl.Wings.FlareWeight(w);
            curlW = 0f;
            if (p.foldCurlDeg > 0f)
            {
                // the ground's weight (the air blend), x the drawn fold eased (opening the wing unwraps the fingers)
                float gw = airW < 0f ? (fl.Mode == FlightMode.Ground ? 1f : 0f) : 1f - airW;
                curlW = gw * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(fl.Wings.DrawnFold(w)));
                int sj = sp.legs[leg].attachJoint;
                curlIn = PartMeshEmitter.Unit(s.Rotations[sj] * Vector3.right * -fl.Wings.Side(w), Vector3.right);
                curlC = s.Joints[sj];
                curlFwd = s.Rotations[sj] * Vector3.forward;
                curlR = Mathf.Max(1e-3f * sc, -Vector3.Dot(wrist - curlC, curlIn));
            }
            // (opt-in, DigitWing.foldLinePos) the fold onto the model's line: the ground weight x the drawn fold eased
            float lineW = 0f;
            if (p.FoldLine)
            {
                float gw = airW < 0f ? (fl.Mode == FlightMode.Ground ? 1f : 0f) : 1f - airW;
                lineW = gw * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(fl.Wings.DrawnFold(w)));
            }
            tuckW = 0f;
            if (p.foldTuckDeg > 0f)
            {
                // the ground's weight (the air blend), x the drawn fold eased (opening the wing untucks the fingers)
                float gw = airW < 0f ? (fl.Mode == FlightMode.Ground ? 1f : 0f) : 1f - airW;
                tuckW = gw * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(fl.Wings.DrawnFold(w)));
                tuckDown = PartMeshEmitter.Unit(s.Rotations[sp.legs[leg].attachJoint] * Vector3.down, Vector3.down);
            }

            // the ground plane: on the ground, the nearest planted foot's (point and normal); flaring or touching down,
            // the flight's ground below the girdle (level)
            bool clamp = !IgnoreGroundForTest;
            Vector3 g0 = Vector3.zero, gn = Vector3.up;
            if (clamp && fl.Mode == FlightMode.Ground)
            {
                float best = float.PositiveInfinity;
                LegState[] legs = s.Legs;
                for (int l = 0; l < legs.Length; l++)
                {
                    if (legs[l].stepping || sp.legs[l].feeler) continue;
                    float dd = (legs[l].foot - wrist).sqrMagnitude;
                    if (dd < best) { best = dd; g0 = legs[l].foot; gn = legs[l].footNormal.sqrMagnitude > 0.5f ? legs[l].footNormal.normalized : Vector3.up; }
                }
                clamp = best < float.PositiveInfinity;
            }
            else if (clamp && (fl.Mode == FlightMode.Flare || fl.Mode == FlightMode.Touchdown) && !float.IsInfinity(fl.HeightAboveGround))
                g0 = fl.GroundBelow;
            else clamp = false;

            // the ground hand (DigitWing.handSegments): from the held-up wrist down to the contact, the chains rooted at its
            // end (the knuckle); none: everything rooted at the wrist
            Vector3 root = wrist, hu = Vector3.up;
            float hw = 0f;
            if (HS > 0)
            {
                hw = Mathf.Clamp01(fl.Wings.HandWeight[w]);
                hu = fl.Mode == FlightMode.Ground && clamp ? gn : PartMeshEmitter.Unit(s.Rotations[sp.legs[leg].attachJoint] * Vector3.up, Vector3.up);
                Vector3 elbowAt = dst[o + sp.LegBone(leg, 1)].GetColumn(3);
                Vector3 fdir = PartMeshEmitter.Unit(wrist - elbowAt, -hu);
                Vector3 end = fl.Wings.HandContact[w] + hu * (HandRadius(HS) * hw);
                Vector3 chord = end - wrist;
                float c = chord.magnitude;
                Vector3 cd = c > 1e-6f * sc ? chord / c : fdir;
                // the curve's plane: the chord and its heading along the ground (the forearm's, the chord standing
                // upright): the first bone turned curl / 2 shallower than the chord, the last as much steeper - down
                Vector3 hz = cd - hu * Vector3.Dot(cd, hu);
                if (hz.sqrMagnitude < 1e-8f) hz = fdir - hu * Vector3.Dot(fdir, hu);
                Vector3 axis = Vector3.Cross(cd, hz);
                float curl = p.handCurlDeg;
                if (axis.sqrMagnitude > 1e-12f) axis.Normalize(); else { axis = PartMeshEmitter.Unit(Vector3.Cross(cd, Vector3.right), Vector3.forward); curl = 0f; }
                float segLen = c / Mathf.Max(1e-6f, SumCos(curl, HS));
                Vector3 pos = wrist;
                hand[0] = pos;
                for (int j = 0; j < HS; j++)
                {
                    Quaternion q = Quaternion.AngleAxis(0.5f * curl - curl * (j + 0.5f) / HS, axis);
                    Vector3 d = q * cd;
                    dst[o + extra + p.HandBone(j)] = Matrix4x4.TRS(pos, Quaternion.LookRotation(d, PartMeshEmitter.Unit(Vector3.Cross(axis, d), hu)), scale);
                    pos += d * segLen;
                    hand[j + 1] = pos;
                }
                hand[HS] = end;   // (rounding)
                root = end;
            }
            underW = 0f;
            if (p.foldUnderForearm > 0f)
            {
                // the ground's weight (the air blend) x the drawn fold eased, x the knob; the line from the knuckle (the
                // fingers' root) back to the elbow with its sideways lean across the girdle dropped
                float gw = airW < 0f ? (fl.Mode == FlightMode.Ground ? 1f : 0f) : 1f - airW;
                underW = gw * Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(fl.Wings.DrawnFold(w))) * p.foldUnderForearm;
                underSide = PartMeshEmitter.Unit(s.Rotations[sp.legs[leg].attachJoint] * Vector3.right, Vector3.right);
                underDown = PartMeshEmitter.Unit(s.Rotations[sp.legs[leg].attachJoint] * Vector3.down, Vector3.down);
                Vector3 back = (Vector3)dst[o + sp.LegBone(leg, 1)].GetColumn(3) - root;
                back -= underSide * Vector3.Dot(back, underSide);
                underDir = PartMeshEmitter.Unit(back, s.Rotations[sp.legs[leg].attachJoint] * Vector3.back);
                if (p.foldSplayDeg > 0f)
                {
                    // outward: the side of the knuckle (this wing's) - turning the back-running line toward it
                    float sideSign = Vector3.Dot(root - s.Joints[sp.legs[leg].attachJoint], underSide) >= 0f ? 1f : -1f;
                    Vector3 ax = Vector3.Cross(underDir, underSide * sideSign);
                    if (ax.sqrMagnitude > 1e-10f) underDir = Quaternion.AngleAxis(p.foldSplayDeg, ax.normalized) * underDir;
                }
            }

            for (int k = 0; k < F; k++)
            {
                Matrix4x4 fb = dst[o + sp.WingBone(w, k)];
                Vector3 d0 = PartMeshEmitter.Unit(fb.GetColumn(2), st.handOut);
                Vector3 n0 = (Vector3)fb.GetColumn(1);
                n0 -= d0 * Vector3.Dot(n0, d0);
                n0 = PartMeshEmitter.Unit(n0, PartMeshEmitter.Unit(Vector3.Cross(d0, Vector3.right), Vector3.up));
                // the fold under the forearm (opt-in): the root turned onto the forearm's line back from the knuckle,
                // each finger after the first pitched foldStackDeg further down (about the girdle's side)
                if (underW > 0f)
                {
                    Vector3 target = underDir;
                    if (k > 0 && p.foldStackDeg > 0f)
                    {
                        Vector3 ax = Vector3.Cross(underDir, underDown);   // turns underDir toward down
                        if (ax.sqrMagnitude > 1e-10f) target = Quaternion.AngleAxis(k * p.foldStackDeg, ax.normalized) * underDir;
                    }
                    Quaternion q = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(d0, target), underW);
                    d0 = (q * d0).normalized; n0 = q * n0;
                }
                // the fold's tuck (opt-in): the root pitched down toward the girdle's down (never past it), the bundle
                // under the forearm's line
                if (tuckW > 0f)
                {
                    Vector3 ax = Vector3.Cross(d0, tuckDown);
                    if (ax.sqrMagnitude > 1e-10f)
                    {
                        Quaternion q = Quaternion.AngleAxis(Mathf.Min(p.foldTuckDeg * tuckW, Vector3.Angle(d0, tuckDown)), ax.normalized);
                        d0 = (q * d0).normalized; n0 = q * n0;
                    }
                }
                // the chain within its bend limits; when the ground still has a joint, the whole finger is lifted at the
                // root (turned off the flight's finger direction toward the plane's normal) and posed again (bounded)
                float eps = 1e-5f * sc;
                float lift = 0f;
                if (PoseFinger(k, root, d0, n0, 0f, flexW, clamp, g0, gn, sc) > eps)
                {
                    // the least lift that clears the ground: bisection between none and the finger turned onto the normal
                    float lo = 0f, hi = Vector3.Angle(d0, gn);
                    if (PoseFinger(k, root, d0, n0, hi, flexW, clamp, g0, gn, sc) <= eps)
                        for (int it = 0; it < kLiftIterations; it++)
                        {
                            float mid = 0.5f * (lo + hi);
                            if (PoseFinger(k, root, d0, n0, mid, flexW, clamp, g0, gn, sc) <= eps) hi = mid; else lo = mid;
                        }
                    lift = hi;
                    PoseFinger(k, root, d0, n0, lift, flexW, clamp, g0, gn, sc);
                }
                rootLift[k] = lift;
                for (int j = 0; j < S; j++)
                {
                    Vector3 fp = joints[k * (S + 1) + j];
                    Quaternion fq = Quaternion.LookRotation(segDir[k * S + j], segUp[k * S + j]);
                    if (lineW > 0f)
                    {
                        // (opt-in) toward the folded line on the carrying joint's bone (every finger the same segment)
                        Matrix4x4 jb = !p.foldLineOnArm ? dst[o + p.foldLineJoint]
                            : p.foldLineUpperFrom > 0 && j >= p.foldLineUpperFrom
                            ? dst[o + sp.LegBone(leg, 0)]
                            : DigitWing.FoldArmFrame(wrist, dst[o + sp.LegBone(leg, 1)].GetColumn(3), dst[o + sp.legs[leg].attachJoint].GetColumn(0), sc);
                        Quaternion lq = Quaternion.LookRotation(jb.MultiplyVector(p.foldLineFwd[j]), jb.MultiplyVector(p.foldLineUp[j]));
                        fp = Vector3.Lerp(fp, jb.MultiplyPoint3x4(p.foldLinePos[j]), lineW);
                        fq = Quaternion.Slerp(fq, lq, lineW);
                    }
                    dst[o + extra + p.FingerBone(k, j)] = Matrix4x4.TRS(fp, fq, scale);
                }
            }

            // the thumb claw: an arc from the wrist ending on the flight's thumb tip (forward along the leading side in
            // the air, the walked contact on the ground: one thumb - DigitWing.thumbLength drives spec.thumbLength),
            // curling down (ventral) by thumbCurlDeg
            {
                Vector3 hn = PartMeshEmitter.Unit(st.handNormal, Vector3.up);
                Vector3 fwd = -fl.Wings.Side(w) * Vector3.Cross(hn, PartMeshEmitter.Unit(fl.Wings.HandBoneOut[w], st.handOut));
                Vector3 tip = fl.Wings.ThumbTip(w);
                // (the ground hand: the thumb leaves the knuckle forward along the ground, raised kHandThumbRaiseDeg, and
                // curls down toward the ground - by the hand's weight; in the air it is the wrist's thumb)
                Vector3 tr = wrist, tn = hn;
                if (HS > 0)
                {
                    Vector3 gf = s.Rotations[sp.legs[leg].attachJoint] * Vector3.forward;
                    gf = PartMeshEmitter.Unit(gf - hu * Vector3.Dot(gf, hu), PartMeshEmitter.Unit(fwd, Vector3.forward));
                    float ra = kHandThumbRaiseDeg * Mathf.Deg2Rad;
                    Vector3 onGround = (gf * Mathf.Cos(ra) + hu * Mathf.Sin(ra)) * (p.thumbLength * sc);
                    tr = root;
                    tip = root + Vector3.Lerp(tip - wrist, onGround, hw);
                    tn = PartMeshEmitter.Unit(Vector3.Lerp(hn, hu, hw), hn);
                }
                float c = (tip - tr).magnitude;
                Vector3 chord = PartMeshEmitter.Unit(tip - tr, PartMeshEmitter.Unit(fwd, Vector3.forward));
                Vector3 down = -tn - chord * Vector3.Dot(-tn, chord);
                down = PartMeshEmitter.Unit(down, PartMeshEmitter.Unit(Vector3.Cross(chord, Vector3.right), Vector3.down));
                Vector3 axis = Vector3.Cross(chord, down);   // turning chord toward down
                float curl = p.thumbCurlDeg;
                // each segment's length: the polyline's chord is exactly the wrist -> thumb tip distance
                float segLen = c / Mathf.Max(1e-6f, SumCos(curl, TS));
                Vector3 thumbUp = -down;
                Vector3 pos = tr;
                thumb[0] = pos;
                for (int j = 0; j < TS; j++)
                {
                    float ang = -0.5f * curl + curl * (j + 0.5f) / TS;
                    Vector3 d = Quaternion.AngleAxis(ang, axis) * chord;
                    Vector3 up = Quaternion.AngleAxis(ang, axis) * thumbUp;
                    dst[o + extra + p.ThumbBone(j)] = Matrix4x4.TRS(pos, Quaternion.LookRotation(d, up), scale);
                    pos += d * segLen;
                    thumb[j + 1] = pos;
                }
                thumb[TS] = tip;   // (rounding)
                if (CS > 0)
                {
                    // the claw beyond the tip (DigitWing.clawLength): forward along the leading side, raised off the
                    // ground plane (the air: the hand's plane; blended by the air weight), curling down to its point
                    float aw = airW < 0f ? (fl.Mode == FlightMode.Ground ? 0f : 1f) : airW;
                    Vector3 gu = fl.Mode == FlightMode.Ground && clamp ? gn : Vector3.up;
                    Vector3 cu = PartMeshEmitter.Unit(Vector3.Lerp(gu, hn, aw), Vector3.up);
                    // forward: on the ground the body's heading (the flexed hand's leading side points about anywhere),
                    // in the air the arm's leading side
                    Vector3 cf = Vector3.Lerp(s.Rotations[sp.legs[leg].attachJoint] * Vector3.forward, fwd, aw);
                    cf -= cu * Vector3.Dot(cf, cu);
                    cf = PartMeshEmitter.Unit(cf, PartMeshEmitter.Unit(chord - cu * Vector3.Dot(chord, cu), Vector3.forward));
                    float cl = p.clawLength * sc / CS, raise = p.clawRaiseDeg;
                    for (int pass = 0; pass < 4; pass++)
                    {
                        pos = tip;
                        float low = 0f;
                        for (int j = 0; j < CS; j++)
                        {
                            float a = (raise - p.clawCurlDeg * (j + 0.5f) / CS) * Mathf.Deg2Rad;
                            Vector3 d = Mathf.Cos(a) * cf + Mathf.Sin(a) * cu;
                            dst[o + extra + p.ThumbBone(TS + j)] = Matrix4x4.TRS(pos, Quaternion.LookRotation(d, PartMeshEmitter.Unit(cu - d * Vector3.Dot(cu, d), Vector3.up)), scale);
                            pos += d * cl;
                            thumb[TS + j + 1] = pos;
                            low = Mathf.Min(low, Vector3.Dot(pos - tip, cu));
                        }
                        // never into the ground it stands on: raised until its point is above the contact's plane
                        if (!(low < 0f) || aw >= 1f) break;
                        raise = Mathf.Min(80f, raise + 15f);
                    }
                }
            }
            posed = true;
        }

        public void EncapsulateBounds(ref Vector3 lo, ref Vector3 hi)
        {
            if (!posed) return;
            for (int i = 0; i < joints.Length; i++) { lo = Vector3.Min(lo, joints[i]); hi = Vector3.Max(hi, joints[i]); }
            for (int i = 0; i < thumb.Length; i++) { lo = Vector3.Min(lo, thumb[i]); hi = Vector3.Max(hi, thumb[i]); }
            for (int i = 0; i < HS + 1 && HS > 0; i++) { lo = Vector3.Min(lo, hand[i]); hi = Vector3.Max(hi, hand[i]); }
        }

        static readonly Color kFinger = new Color(0.25f, 0.75f, 0.69f), kThumb = new Color(0.95f, 0.9f, 0.8f);

        // F3: every finger's segments and joints (a small circle at each joint's radius), the thumb claw.
        public void DrawDebug(ICreatureDebugDraw dd)
        {
            if (!posed) return;
            float sc = sim.SizeScale;
            for (int k = 0; k < F; k++)
            {
                int b = k * (S + 1);
                for (int j = 0; j < S; j++) dd.Line(joints[b + j], joints[b + j + 1], kFinger);
                for (int j = 0; j <= S; j++) dd.Point(joints[b + j], p.JointRadius(k, j) * sc, kFinger);
            }
            for (int j = 0; j < TS + CS; j++) dd.Line(thumb[j], thumb[j + 1], kThumb);
            for (int j = 0; j <= TS + CS; j++) dd.Point(thumb[j], ThumbRadius(j), kThumb);
            for (int j = 0; j < HS; j++) dd.Line(hand[j], hand[j + 1], kFinger);
            for (int j = 0; j <= HS && HS > 0; j++) dd.Point(hand[j], HandRadius(j), kFinger);
        }
    }
}
