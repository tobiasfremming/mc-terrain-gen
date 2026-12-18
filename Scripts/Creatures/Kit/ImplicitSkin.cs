// Creature kit (Vesper skin, design docs/superpowers/specs/2026-10-22-vesper-skin-design.md): ImplicitSkin - one organic
// body instead of separate tubes. The part builds a signed-distance field (SkinField) from the species' own bones in the
// bind pose (PartMeshEmitter's rest, CreatureRestPose.BindSim, its wing arms mid-stroke: SkinBind) and meshes it once
// (SkinMesher: surface nets, cached by a hash of the inputs):
//   spine    one elliptical capsule per spine segment (SkinPrim.EllipticSegment), its section the body's own half width x
//            half height at each joint (a FlowBody: its drawn section's semi-axes, oval cap and blade included; else the
//            joints' halfWidth / halfHeight), plus the head cap and the tail tip; a tall thin tail ribbon stays a ribbon
//   limbs    a round cone per bone of each Leg2Bone / DrakeLeg it lists (the upper arm / thigh, the forearm / shin; a
//            DrakeLeg's metatarsus too) on the limb's own bones - a DigitWing's arm is its Leg2Bone; the fingers, the
//            thumb and the toes stay thin parts (task 3)
//   chains   a round cone per AttachedChain segment (hump, keel, pouch), and, with a web amount, a fan of round cones from
//            every chain joint to the nearest point of the spine's axis: the chain is the free edge of a skin web
//   masses   muscle ellipsoids on bones (additive, or subtractive: a hollow)
// Every primitive is smooth-unioned onto those before it with its part's blend radius (polynomial smooth minimum; the
// fillet: the bat-webbed shoulder is one knob), then the whole surface is pushed out by `inflate`. The parts it lists in
// `blends` stop drawing their own geometry (CreaturePart.CoveredBySkin, set by compose). Opt-in: a species without this
// part is unchanged. Each vertex is skinned to up to four bones of the primitives that shape it (SkinWeights), with uv0
// from the real spine polyline (SkinSpine); the species binds mid-stroke (SkinBind) and draws with Creature.shader's
// four-bone path (_CREATURE_FOUR_BONES, set by the renderer for such a species). Build-time only (allocates); main thread.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace CreatureKit
{
    // The blend radius of one listed part (its id; a mirrored part's base id covers both sides: "arm" = arm.L and arm.R).
    [Serializable]
    public struct BlendEntry
    {
        [Param(ParamUnit.Text, "the part's id (FlowBody / SpineBody, Leg2Bone, DrakeLeg, AttachedChain; a mirrored part's base id covers both sides)")] public string part;
        [Param(ParamUnit.Metres, "smooth-union radius with what it joins (0 = a crease; Vesper's arm ~0.07 x 2.5: a bat-webbed shoulder)", Min = 0)] public float blend;
        [Param(ParamUnit.Fraction, "the skin's radius of a limb's or a chain's primitives as a share of the part's joint radii (0 = 1: as authored; the skeleton and F3 keep the part's own radii)", Min = 0, Max = 4)] public float radiusScale;
        [Param(ParamUnit.Metres, "a limb only (opt-in; 0 = off): its upper bone's blend (the cone and the masses on that bone) fades from full at the socket to a crease this far from it - the thigh blends into the hip, not along its length into the belly", Min = 0)] public float blendReach;
    }

    // A muscle mass: an ellipsoid on a bone, blended into the body (or carved out of it: a hollow).
    [Serializable]
    public struct MuscleMass
    {
        [Param(ParamUnit.Count, "the bone it rides: the species bone index, or with `part` that part's own k-th bone (a limb's 0 = upper, 1 = lower; the body's = its joint)", Min = 0)] public int bone;
        [Param(ParamUnit.PartRef, "optional: the part whose bone `bone` counts in (a mirrored part's base id puts one on each side, mirrored: x and the yaw / roll negated on the left)")] public string part;
        [Param(ParamUnit.Flag, "also a mirror copy across the bone's x (offset x and the yaw / roll negated): a pair on an unmirrored part, e.g. the chest")] public bool mirror;
        [Param(ParamUnit.Metres, "its centre in the bone's frame (+Z along the bone)")] public Vector3 offset;
        [Param(ParamUnit.Metres, "its semi-axes along its own x, y, z")] public Vector3 radii;
        [Param(ParamUnit.Degrees, "its rotation in the bone's frame (x pitch, y yaw, z roll; Unity's order)")] public Vector3 eulerDeg;
        [Param(ParamUnit.Metres, "smooth-union (or carve) radius with the body", Min = 0)] public float blend;
        [Param(ParamUnit.Flag, "carve it out of the body (a hollow) instead of adding it")] public bool subtract;
    }

    // (opt-in, dragon legs 2026-10-26) the shape of one limb segment in the skin, replacing its round cone: an oval section
    // whose front-back half depth follows a smooth curve along the bone (five knots: the ends and t = 1/4, 1/2, 3/4) and
    // whose side half width is that depth x a ratio (from `sideStart` to `sideEnd`) - a thigh widest high tapering into the
    // knee, a calf bulging then thinning to a tendon, a lean flattened metatarsus. Front is the bone's +y (the knee's side:
    // a MuscleMass at -y sits behind the bone). SkinPrim.ProfiledSegment.
    [Serializable]
    public struct LimbProfile
    {
        [Param(ParamUnit.PartRef, "the limb's id (a Leg2Bone / DrakeLeg listed in blends; a mirrored part's base id covers both sides)")] public string part;
        [Param(ParamUnit.Count, "the segment: 0 the upper bone (thigh / upper arm), 1 the lower (shin / forearm), 2 a DrakeLeg's metatarsus (hock to foot)", Min = 0, Max = 2)] public int segment;
        [Param(ParamUnit.Metres, "the front-back half depth at the segment's upper end (scale 1; the skin's inflate is added on top)", Min = 0)] public float start;
        [Param(ParamUnit.Metres, "the front-back half depth at 1/4, 1/2 and 3/4 down the segment")] public Vector3 mid;
        [Param(ParamUnit.Metres, "the front-back half depth at the segment's lower end", Min = 0)] public float end;
        [Param(ParamUnit.Fraction, "the side half width as a share of the depth at the upper end (0 = 1: round; < 1 flatter side to side)", Min = 0, Max = 4)] public float sideStart;
        [Param(ParamUnit.Fraction, "the side half width as a share of the depth at the lower end (0 = 1)", Min = 0, Max = 4)] public float sideEnd;
        [Param(ParamUnit.Metres, "its smooth-union radius (0 = the part's blend; the upper segment keeps the part's blendReach fade)", Min = 0)] public float blend;
    }

    // (opt-in, body slim 2026-10-27) the spine's section in the skin at a (fractional) joint: the body's own half width and
    // half height (FlowBody's drawn section, or the joints') scaled, and the section's centre moved along the joint's up.
    // Keys are interpolated along the spine by a monotone cubic (no overshoot) and held beyond the first and the last; each
    // spine segment is then a SkinPrim.ProfiledSegment whose five knots follow that curve (smooth along the body, no beads
    // at the joints). Elliptical sections: a chest taller than wide (width < height), a flat neck wider than tall.
    [Serializable]
    public struct BodySection
    {
        [Param(ParamUnit.Joint, "the spine joint the key sits at (fractional: between joints)", Min = 0)] public float joint;
        [Param(ParamUnit.Fraction, "the section's half width x this (0 = 1: the body's own)", Min = 0, Max = 4)] public float width;
        [Param(ParamUnit.Fraction, "the section's half height x this (0 = 1: the body's own)", Min = 0, Max = 4)] public float height;
        [Param(ParamUnit.Metres, "the section's centre moved up along the joint's up by this much (scale 1; negative = down): with a smaller height, a belly tucked up under a level back")] public float lift;
    }

    // (opt-in, Vesper from the model 2026-10-28) a signed-distance grid rigid on a spine joint, smooth-unioned into the body
    // (SkinPrim.Grid): a shape the spine's sections cannot hold, baked from a model - Vesper's head (Tools~/SpeciesGen/VesperModel.py).
    [Serializable]
    public struct SkinGrid
    {
        [Param(ParamUnit.Joint, "the spine joint it rides (rigid with that joint's bone)", Min = 0)] public int joint;
        [Param(ParamUnit.Metres, "its first sample (the grid's min corner) in the joint's frame: x right, y up, z forward (scale 1)")] public Vector3 origin;
        [Param(ParamUnit.Metres, "the spacing of its samples (scale 1)", Min = 0)] public float cell;
        [Param(ParamUnit.Count, "samples along x", Min = 2)] public int nx;
        [Param(ParamUnit.Count, "samples along y", Min = 2)] public int ny;
        [Param(ParamUnit.Count, "samples along z", Min = 2)] public int nz;
        [Param(ParamUnit.Metres, "one unit of the stored values (scale 1; a signed byte x this is the distance)", Min = 0)] public float step;
        [Param(ParamUnit.Text, "the signed distances: base64 of nx x ny x nz signed bytes, z fastest, then y, then x (negative inside)")] public string data;
        [Param(ParamUnit.Metres, "its smooth-union radius with the body", Min = 0)] public float blend;
    }

    // (opt-in, Vesper 2026-10-28; the user: "bind our skeleton to the mesh, so that we dont fuck with the model") a model's own
    // mesh as the drawn skin, vertex for vertex, bound to the species' bones in the stance bind (Tools~/SpeciesGen/
    // VesperModelSkin.py: each vertex read through the model's own weights onto ours). Positions and normals are in the
    // bind's world at scale 1. The field is still built (the membrane roots in it) but not meshed.
    [Serializable]
    public struct ModelMesh
    {
        [Param(ParamUnit.Count, "vertices", Min = 0)] public int vertices;
        [Param(ParamUnit.Count, "triangles", Min = 0)] public int triangles;
        [Param(ParamUnit.Text, "base64 little-endian float32 x, y, z per vertex (the bind's world, scale 1)")] public string positions;
        [Param(ParamUnit.Text, "base64 little-endian float32 normals, x, y, z per vertex")] public string normals;
        [Param(ParamUnit.Text, "base64 little-endian uint16 x 4 per vertex: the species' bone indices, heaviest first")] public string bones;
        [Param(ParamUnit.Text, "base64 little-endian float32 x 4 per vertex: their weights (sum 1)")] public string weights;
        [Param(ParamUnit.Text, "base64 little-endian int32 x 3 per triangle (outward winding)")] public string indices;
    }

    // (opt-in, Vesper stance 2026-10-28) one limb instance's joints in the stance bind (ImplicitSkin.stanceJoints): world
    // points at scale 1 in the bind's frame. A hind leg (Leg2Bone / DrakeLeg): a = the socket, b = the knee, c = the ankle
    // (the hock; = d without one), d = the foot's contact point. A wing arm: a = the socket, b = the elbow, c = the wrist,
    // d = the hand's middle joint, e = the knuckle's contact (a DigitWing's hand bones run c -> d -> e).
    [Serializable]
    public struct StanceLimb
    {
        [Param(ParamUnit.PartRef, "the limb instance's id (a mirrored limb's side: hind.L / hind.R)")] public string part;
        [Param(ParamUnit.Metres, "the socket (scale 1, the bind's frame)")] public Vector3 a;
        [Param(ParamUnit.Metres, "the knee / the elbow")] public Vector3 b;
        [Param(ParamUnit.Metres, "the ankle (hock) / the wrist")] public Vector3 c;
        [Param(ParamUnit.Metres, "the foot's contact / the hand's middle joint")] public Vector3 d;
        [Param(ParamUnit.Metres, "a wing arm: the knuckle's contact (unused on a leg)")] public Vector3 e;
    }

    // (opt-in, Vesper stance 2026-10-28) a limb's or a chain's cross-sections (SkinPrim.PolarSegment in place of its round
    // cone): for one bone segment five rings (t = 0, 1/4, 1/2, 3/4, 1 along it) of ImplicitSkin.polarAngles radii each
    // (angle 0 = the bone's up, a quarter turn = the section's x: SkinField.Axes), stored in ImplicitSkin.sectionRadii from
    // `first`. Cut from a model in the bind.
    [Serializable]
    public struct BoneSection
    {
        [Param(ParamUnit.PartRef, "the limb or chain instance's id (hind.L), or a mirrored part's base id for both sides")] public string part;
        [Param(ParamUnit.Count, "the segment: a limb's 0 upper / 1 lower / 2 metatarsus; a chain's joint k -> k + 1", Min = 0)] public int segment;
        [Param(ParamUnit.Count, "its first radius in sectionRadii (5 x polarAngles follow)", Min = 0)] public int first;
        [Param(ParamUnit.Direction, "the rings' angle 0 in the bind (world, made square to the segment; zero = the bone's up): the direction the radii were measured from")] public Vector3 up;
    }

    // (opt-in, Vesper stance 2026-10-28) a sweep of cross-sections along a limb, a chain, or a limb on into its wing's hand:
    // `count` knots from `first` in ImplicitSkin.sweepPoints / sweepUps / sweepBones (each knot's ring of polarAngles radii
    // in sweepRadii, knot after knot), placed in the bind and measured there square to the sweep (angle 0 its up, a quarter
    // turn up x the sweep's direction). A knot's bone: a limb's segment (0 upper, 1 lower, 2 the foot / metatarsus), a
    // chain's joint, or (+100) `part2`'s bone - a DigitWing's hand bone. One partitioned PolarSegment per pair of knots,
    // its weights from the knots' bones.
    [Serializable]
    public struct SkinSweep
    {
        [Param(ParamUnit.PartRef, "the limb or chain instance's id (hind.L)")] public string part;
        [Param(ParamUnit.PartRef, "optional: a second part its knots with bone >= 100 belong to (a wing arm's DigitWing: its hand)")] public string part2;
        [Param(ParamUnit.Count, "its first knot", Min = 0)] public int first;
        [Param(ParamUnit.Count, "its knots", Min = 2)] public int count;
    }

    // A skin web from an AttachedChain to the spine: the chain is the web's free edge.
    [Serializable]
    public struct WebEntry
    {
        [Param(ParamUnit.PartRef, "the AttachedChain's id")] public string chain;
        [Param(ParamUnit.Fraction, "the web's thickness at the spine as a share of the chain joint's radius (0 = no web)", Min = 0, Max = 4)] public float web;
        // (opt-in, skin pass 2, the user: "draw the spheres of their chains, but have something that extends to the spine")
        // the chain drawn as a ball per joint plus a connector from each joint to the spine (no segment cones): the fin, the
        // pouch, the keel grow out of the body as one sheet-like mass instead of beads on a string
        [Param(ParamUnit.Flag, "draw the chain as a ball per joint, each with a connector cone to the spine (instead of cones joint to joint plus the web)")] public bool spheres;
        [Param(ParamUnit.Fraction, "spheres: the connector's radius at the joint as a share of the joint's radius (0 = 1)", Min = 0, Max = 4)] public float connectorRadius;
        [Param(ParamUnit.Fraction, "spheres: the connector's radius at the spine as a share of its radius at the joint (0 = 1)", Min = 0, Max = 4)] public float connectorTaper;
    }

    [Serializable]
    [Part("ImplicitSkin", PartKind.Rigid, Bones = "0",
          Summary = "One organic body: a signed-distance field built from the species' own bones in the bind pose - elliptical spine capsules (the body's section: a tail ribbon stays a ribbon), round cones on the limb bones and AttachedChain segments, webs from chains to the spine, muscle-mass ellipsoids (additive or carved) - smooth-unioned with a blend radius per part and pushed out by a global inflate, meshed once by surface nets (cached). The parts it lists stop drawing their own geometry.",
          System = "mesh only (ImplicitSkin.EmitMesh -> SkinField -> SkinMesher, cached per input set)", MaterialLayers = new[] { 0 }, KitOnly = true,
          UseWhen = "a creature that must read as one animal - soft fillets at the shoulders and hips, a bat-webbed chest, humps and keels growing out of the body - rather than separate tubes (Vesper)")]
    public sealed class ImplicitSkin : CreaturePart
    {
        [Param(ParamUnit.Metres, "grid cell of the mesher (scale 1; smaller: finer and slower)", Min = 0.002f, Default = "0.01")] public float cell = 0.01f;
        [Param(ParamUnit.Metres, "the whole surface pushed out by this much (the global bulk knob)", Min = -0.05f, Max = 0.2f)] public float inflate;
        [Param(ParamUnit.Struct, "the parts in the field, each with its blend radius; a listed part stops drawing itself")] public BlendEntry[] blends = new BlendEntry[0];
        [Param(ParamUnit.Struct, "muscle masses on bones")] public MuscleMass[] masses = new MuscleMass[0];
        [Param(ParamUnit.Struct, "skin webs from AttachedChains to the spine")] public WebEntry[] webs = new WebEntry[0];
        [Param(ParamUnit.Struct, "(opt-in) limb segment profiles: an oval section with a depth curve along the bone in place of the segment's round cone")] public LimbProfile[] profiles = new LimbProfile[0];
        // (opt-in, skin pass 2) the star bind: the skin is meshed, weighted and bound with the limbs held away from the body -
        // each wing arm in its glide (the flight's own wrist, WingSpec.flightReach, level, unfolded), the hind limbs swung out
        // from their sockets - so the field's blends meet the body only at the sockets and a limb's skin never fuses with the
        // belly or the flank it lies against when standing
        [Param(ParamUnit.Flag, "mesh and bind the skin in the star pose: the wing arms spread in their glide, the hind limbs swung out from their sockets (off = the mid-stroke bind)")] public bool starBind;
        [Param(ParamUnit.Degrees, "the star bind: each hind limb (and its toes) swung out about the body's forward axis at its socket by this much", Min = 0, Max = 90)] public float starHindOutDeg;
        [Param(ParamUnit.Degrees, "the star bind: each hind limb then swung back about the body's right axis at its socket by this much (the leg trailing, clear of the belly)", Min = -90, Max = 90)] public float starHindBackDeg;
        // (opt-in) dual-quaternion skinning (Creature.shader _CreatureDqs, the CPU mirror in the tests): the blend of the
        // bones' rigid motions keeps the volume at the shoulder, the hip and the elbow; the half-rotation helpers get no weight
        [Param(ParamUnit.Flag, "dual-quaternion skinning (keeps the volume at bent joints); the joint helper bones then carry no weight")] public bool dualQuaternion;
        [Param(ParamUnit.Struct, "(opt-in) the spine's sections in the skin: width / height scales and a lift per joint key, smooth along the body (elliptical sections; none = the body's own)")] public BodySection[] bodySections = new BodySection[0];
        // (opt-in, Vesper from the model 2026-10-28) the spine's sections as polar profiles cut from a model: per key the radius
        // from the spine's axis at polarAngles angles round it (0 = the joint's up), interpolated along the spine per angle by
        // a monotone cubic (held beyond the first and the last key) and round the ring by a periodic spline; each spine segment
        // is then a SkinPrim.PolarSegment (any star-shaped section: a deep chest, a kite-shaped neck, a ribbon tail).
        // bodySections, when set, still scale (width, height) and lift these sections
        [Param(ParamUnit.Count, "(opt-in) polar body sections: radii per key round the spine's axis at this many angles (0 = off: the body's own sections)", Min = 0, Max = 64)] public int polarAngles;
        [Param(ParamUnit.Joint, "(opt-in) the polar keys' (fractional) spine joints, increasing")] public float[] polarJoints = new float[0];
        [Param(ParamUnit.Metres, "(opt-in) the polar keys' radii (scale 1), polarAngles per key, key after key: angle i x 360 / polarAngles from the joint's up toward its side")] public float[] polarRadii = new float[0];
        [Param(ParamUnit.Struct, "(opt-in) signed-distance grids rigid on spine joints (a model's head), smooth-unioned into the body")] public SkinGrid[] grids = new SkinGrid[0];
        // (opt-in, Vesper stance 2026-10-28; the user: "rebuild it around the default stance of the wing walker") the bind in
        // the species' own stance instead of the star or the mid-stroke bind: every spine joint where stanceJoints puts it (a
        // model's centre line, as it stands), each listed limb on its stanceLimbs points, a wing arm folded on the ground pose
        // there (CreatureWings.PoseOnArm). The skin is meshed, weighted and bound there, so it is built around the model with
        // nothing re-posed; the runtime's rest heights, bone lengths and sockets are the species' own (set them from the
        // same placement). Empty = off (the bind as before, to the bit).
        [Param(ParamUnit.Metres, "(opt-in) the stance bind: every spine joint's bind place (scale 1; head first; empty = off)")] public Vector3[] stanceJoints = new Vector3[0];
        [Param(ParamUnit.Struct, "(opt-in) the stance bind: limb instances' joints (the rest keep the bind sim's)")] public StanceLimb[] stanceLimbs = new StanceLimb[0];
        // (opt-in, Vesper stance) the spine's polar segments split along a smooth curve through the bind's joints (a centripetal
        // Catmull-Rom), this many per segment, each a polar segment of its own carrying its share of the segment's weights:
        // the bind's straight chords between sections showed as bands at every joint. 0 / 1 = off.
        [Param(ParamUnit.Count, "(opt-in) the polar spine split into this many pieces per segment along a smooth curve through the joints (0 = straight chords)", Min = 0, Max = 8)] public int polarSmooth;
        // (opt-in, with polarSmooth) each polar key's rings turned about the spine's axis: angle 0 this many degrees from the
        // joint's up toward the section's x - a thin ribbon's long axis on angle 0 and 180, where the rays reach its edges
        [Param(ParamUnit.Degrees, "(opt-in, with polarSmooth) per polar key: its rings' angle 0 turned this far from the joint's up about the axis (a thin ribbon's long axis on the rays; empty = 0)")] public float[] polarRolls = new float[0];
        // (opt-in, Vesper stance) cross-sections on limb and chain segments (BoneSection), radii in sectionRadii
        [Param(ParamUnit.Struct, "(opt-in) limb and chain segments drawn from cross-sections (five rings of polarAngles radii each) in place of their round cones")] public BoneSection[] sections = new BoneSection[0];
        [Param(ParamUnit.Metres, "(opt-in) the sections' radii (scale 1): per BoneSection 5 x polarAngles from its `first`")] public float[] sectionRadii = new float[0];
        // (opt-in, Vesper stance) cross-section sweeps (SkinSweep): limbs, chains, a limb on into its hand
        [Param(ParamUnit.Struct, "(opt-in) sweeps of cross-sections along limbs and chains (in place of their round cones)")] public SkinSweep[] sweeps = new SkinSweep[0];
        [Param(ParamUnit.Metres, "(opt-in) the sweeps' knots in the bind (scale 1)")] public Vector3[] sweepPoints = new Vector3[0];
        [Param(ParamUnit.Direction, "(opt-in) each knot's ring's angle 0 in the bind")] public Vector3[] sweepUps = new Vector3[0];
        [Param(ParamUnit.Count, "(opt-in) each knot's bone in its part (a limb's segment, a chain's joint; + 100: part2's)")] public int[] sweepBones = new int[0];
        [Param(ParamUnit.Metres, "(opt-in) each knot's ring: polarAngles radii, knot after knot (scale 1)")] public float[] sweepRadii = new float[0];

        // (opt-in) the drawn skin is a model's own mesh bound to our bones (ModelMesh; empty = the field's surface)
        [Param(ParamUnit.Struct, "(opt-in) a model's own mesh drawn as the skin, bound to the species' bones in the stance bind (empty = the field meshed)")] public ModelMesh modelMesh;

        public const float MinCell = 0.002f;

        public override int BoneCount(in SpeciesCtx c) => 0;
        public override int MeshOrder => 100;
        protected override void CopyArrays()
        {
            blends = (BlendEntry[])blends?.Clone(); masses = (MuscleMass[])masses?.Clone(); webs = (WebEntry[])webs?.Clone(); profiles = (LimbProfile[])profiles?.Clone(); bodySections = (BodySection[])bodySections?.Clone();
            polarJoints = (float[])polarJoints?.Clone(); polarRadii = (float[])polarRadii?.Clone(); grids = (SkinGrid[])grids?.Clone();
            stanceJoints = (Vector3[])stanceJoints?.Clone(); stanceLimbs = (StanceLimb[])stanceLimbs?.Clone(); polarRolls = (float[])polarRolls?.Clone();
            sections = (BoneSection[])sections?.Clone(); sectionRadii = (float[])sectionRadii?.Clone();
            sweeps = (SkinSweep[])sweeps?.Clone(); sweepPoints = (Vector3[])sweepPoints?.Clone(); sweepUps = (Vector3[])sweepUps?.Clone();
            sweepBones = (int[])sweepBones?.Clone(); sweepRadii = (float[])sweepRadii?.Clone();
        }

        // ------------------------------------------------------------ (opt-in) the sections' outlines (F3)

        // One cross-section outline for the skeleton view (the user: "when we look at the skeleton, we should see that cross
        // section shape instead of the circles"): its points in its bone's frame (the bind's), drawn on that bone as it moves.
        public struct Outline { public int bone; public Vector3[] local; }

        static readonly Dictionary<CreatureSpecies, Outline[]> sOutlines = new Dictionary<CreatureSpecies, Outline[]>();
        static readonly Outline[] sNone = new Outline[0];

        // Has this part instance (a chain, a limb) its own cross-sections (its circles are not drawn)?
        public bool HasSections(string id)
        {
            if (sweeps != null) for (int i = 0; i < sweeps.Length; i++) if (sweeps[i].part == id || sweeps[i].part2 == id) return true;
            if (sections == null) return false;
            for (int i = 0; i < sections.Length; i++) if (Names(sections[i].part, id)) return true;
            return false;
        }

        // (opt-in) the sweep that draws this part (-1: none).
        int SweepOf(string id)
        {
            if (sweeps != null) for (int i = 0; i < sweeps.Length; i++) if (sweeps[i].part == id) return i;
            return -1;
        }

        bool SweepsOk => sweeps != null && sweeps.Length > 0 && polarAngles >= 8 && sweepPoints != null && sweepUps != null && sweepBones != null && sweepRadii != null;

        // A sweep knot's species bone (-1: unresolved): a limb's segment bone, a chain's joint bone, a DigitWing's hand bone.
        static int SweepBone(CreatureSpecies sp, IReadOnlyList<CreaturePart> parts, int[] ordinal, int partIndex, int code)
        {
            if (partIndex < 0) return -1;
            CreaturePart p = parts[partIndex];
            if (p is LimbPart && ordinal[partIndex] >= 0 && ordinal[partIndex] < sp.legs.Length) return sp.LegBone(ordinal[partIndex], Mathf.Clamp(code, 0, 2));
            if (p is AttachedChain ch) return sp.Layout.Start(partIndex) + Mathf.Clamp(code, 0, ch.JointCount - 1);
            if (p is DigitWing dw && dw.HandSegments > 0) return sp.Layout.Start(partIndex) + dw.FlightBones + dw.HandBone(Mathf.Clamp(code, 0, dw.HandSegments - 1));
            return -1;
        }

        // Sweep knot k's ring (cut in its own frame: the sweep's tangent through its neighbours, its up) read at the pn
        // angles of the frame (px, py): each direction carried into the knot's plane, its radius from the knot's ring there
        // (linear round it).
        float[] KnotRingIn(int f0, int n, int k, Vector3 px, Vector3 py, int pn)
        {
            Vector3 kz = (sweepPoints[f0 + Mathf.Min(k + 1, n - 1)] - sweepPoints[f0 + Mathf.Max(k - 1, 0)]).normalized;
            Vector3 u = sweepUps[f0 + k];
            Vector3 ky = (u - kz * Vector3.Dot(u, kz)).normalized, kx = Vector3.Cross(ky, kz);
            var o = new float[pn];
            int r0 = (f0 + k) * pn;
            for (int j = 0; j < pn; j++)
            {
                double a = 2.0 * Math.PI * j / pn;
                Vector3 d = px * (float)Math.Sin(a) + py * (float)Math.Cos(a);
                d -= kz * Vector3.Dot(d, kz);
                double th = Math.Atan2(Vector3.Dot(d, kx), Vector3.Dot(d, ky));
                if (th < 0) th += 2.0 * Math.PI;
                double u2 = th / (2.0 * Math.PI) * pn;
                int i0 = (int)Math.Floor(u2) % pn, i1 = (i0 + 1) % pn;
                float f = (float)(u2 - Math.Floor(u2));
                o[j] = Mathf.Lerp(sweepRadii[r0 + i0], sweepRadii[r0 + i1], f);
            }
            return o;
        }

        static int PartIndex(IReadOnlyList<CreaturePart> parts, string id)
        {
            if (string.IsNullOrEmpty(id)) return -1;
            for (int i = 0; i < parts.Count; i++) if (parts[i].id == id) return i;
            return -1;
        }

        // (opt-in) sweep s's prims (partitioned between its knots; the blend its part's; the first piece of a limb's fades
        // from the socket like its upper bone's cone).
        void AddSweepPrims(SkinField f, CreatureSpecies sp, IReadOnlyList<CreaturePart> parts, int[] ordinal, int s)
        {
            SkinSweep q = sweeps[s];
            int pn = polarAngles, n = q.count, f0 = q.first;
            if (n < 2 || f0 < 0 || f0 + n > sweepPoints.Length || f0 + n > sweepUps.Length || f0 + n > sweepBones.Length || (f0 + n) * pn > sweepRadii.Length) return;
            int p1 = PartIndex(parts, q.part), p2 = PartIndex(parts, q.part2);
            if (p1 < 0) return;
            float k = Mathf.Max(0f, BlendOf(q.part));
            float reach = parts[p1] is LimbPart ? BlendReachOf(q.part) : 0f;
            var list = new List<SkinPrim>();
            Vector3 P(int i) => sweepPoints[f0 + Mathf.Clamp(i, 0, n - 1)];
            for (int i = 0; i < n - 1; i++)
            {
                int ca = sweepBones[f0 + i], cb = sweepBones[f0 + i + 1];
                int pa = ca >= 100 ? p2 : p1, pb = cb >= 100 ? p2 : p1;
                int ba = SweepBone(sp, parts, ordinal, pa, ca >= 100 ? ca - 100 : ca), bb = SweepBone(sp, parts, ordinal, pb, cb >= 100 ? cb - 100 : cb);
                if (ba < 0 || bb < 0) return;
                var knots = new float[5 * pn];
                Vector3 a = P(i), b = P(i + 1);
                // both end rings read in this piece's own frame (its chord, its up): each knot's ring was cut in the knot's
                // frame (the sweep's tangent there, the knot's up), and the neighbour reads the same knot in its frame -
                // one physical section either side of the shared mitre plane, however the ups turn along the sweep
                Vector3 pz = (b - a).normalized, pu = sweepUps[f0 + i] + sweepUps[f0 + i + 1];
                Vector3 py = (pu - pz * Vector3.Dot(pu, pz)).normalized, px = Vector3.Cross(py, pz);
                float[] ra = KnotRingIn(f0, n, i, px, py, pn), rb = KnotRingIn(f0, n, i + 1, px, py, pn);
                for (int c = 0; c < 5; c++)
                    for (int j = 0; j < pn; j++) knots[c * pn + j] = Mathf.Lerp(ra[j], rb[j], 0.25f * c);
                var prim = new SkinPrim
                {
                    kind = SkinPrim.PolarSegment, a = a, b = b, up = sweepUps[f0 + i] + sweepUps[f0 + i + 1], part = pa, boneA = ba, boneB = bb,
                    blend = k, polar = knots, polarN = pn,
                    capA = (b - a).normalized + (a - P(i - 1)).normalized * (i > 0 ? 1f : 0f),
                    capB = (b - a).normalized + (P(i + 2) - b).normalized * (i + 2 < n ? 1f : 0f),
                };
                if (i == 0 && reach > 0f) { prim.fadeAt = a; prim.fadeReach = reach; }
                // the part's fillet only where the sweep leaves the body (its first two pieces): between its own pieces a
                // smooth union bulged every seam by a quarter of the blend
                if (i >= 2) prim.blend = 0f;
                list.Add(prim);
            }
            AddSweep(f, list);
        }

        // The species' section outlines (empty without polar sections or BoneSections), built once per species on the
        // bind (allocates then; the view reads them every frame without allocating). Spine joint j's ring (PolarAt, its
        // roll) square to the chain through its neighbours, on bone j; a limb's or a chain's rings at each segment's ends
        // and middle, on the segment's bones.
        public static Outline[] Outlines(CreatureSpecies sp)
        {
            sp = sp.Compiled.Runtime;
            if (sOutlines.TryGetValue(sp, out Outline[] o)) return o;
            ImplicitSkin s = Of(sp);
            o = s == null || !(s.Polar || (s.sections != null && s.sections.Length > 0) || s.SweepsOk) ? sNone : s.BuildOutlines(sp);
            sOutlines[sp] = o;
            return o;
        }

        Outline[] BuildOutlines(CreatureSpecies sp)
        {
            var list = new List<Outline>();
            Matrix4x4[] bones = CreatureRestPose.BoneWorld(sp);
            IReadOnlyList<CreaturePart> parts = KitView.Parts(sp);
            int[] ordinal = KitView.Ordinals(parts);
            int n = sp.JointCount, pn = polarAngles;
            int bodyIndex = -1;
            for (int i = 0; i < parts.Count; i++) if (parts[i].Kind == PartKind.Body) { bodyIndex = i; break; }
            void Ring(int bone, Vector3 c, Vector3 az, Vector3 up, float[] r, int first)
            {
                if (bone < 0 || bone >= bones.Length) return;
                az = az.normalized;
                Vector3 ay = (up - az * Vector3.Dot(up, az)).normalized, ax = Vector3.Cross(ay, az);
                Matrix4x4 inv = bones[bone].inverse;
                var pts = new Vector3[pn];
                for (int i = 0; i < pn; i++)
                {
                    float a = 2f * Mathf.PI * i / pn, rr = r[first + i];
                    pts[i] = inv.MultiplyPoint3x4(c + (ax * Mathf.Sin(a) + ay * Mathf.Cos(a)) * rr);
                }
                list.Add(new Outline { bone = bone, local = pts });
            }
            if (Polar && bodyIndex >= 0)
            {
                int b0 = sp.Layout.Start(bodyIndex);
                var ring = new float[pn];
                for (int j = 0; j < n; j++)
                {
                    Vector3 J = Pos(bones[b0 + j]);
                    Vector3 az = Pos(bones[b0 + Mathf.Min(j + 1, n - 1)]) - Pos(bones[b0 + Mathf.Max(j - 1, 0)]);
                    Vector3 up = bones[b0 + j].rotation * Vector3.up;
                    if (polarRolls != null && polarRolls.Length == polarJoints.Length)
                    {
                        Vector3 azn = az.normalized, uy = (up - azn * Vector3.Dot(up, azn)).normalized;
                        float rad = MonotoneAt(polarJoints, polarRolls, 1, 0, j) * Mathf.Deg2Rad;
                        up = uy * Mathf.Cos(rad) + Vector3.Cross(uy, azn) * Mathf.Sin(rad);
                    }
                    PolarAt(j, ring);
                    Ring(b0 + j, J, az, up, ring, 0);
                }
            }
            if (SweepsOk)
                for (int s = 0; s < sweeps.Length; s++)
                {
                    SkinSweep q = sweeps[s];
                    int p1 = PartIndex(parts, q.part), p2 = PartIndex(parts, q.part2);
                    for (int i = 0; i < q.count && q.first + i < sweepPoints.Length; i++)
                    {
                        int code = sweepBones[q.first + i];
                        int bone = SweepBone(sp, parts, ordinal, code >= 100 ? p2 : p1, code >= 100 ? code - 100 : code);
                        Vector3 a = sweepPoints[q.first + Mathf.Max(0, i - 1)], b = sweepPoints[q.first + Mathf.Min(q.count - 1, i + 1)];
                        Ring(bone, sweepPoints[q.first + i], b - a, sweepUps[q.first + i], sweepRadii, (q.first + i) * pn);
                    }
                }
            if (sections != null && pn >= 8)
                for (int i = 0; i < parts.Count; i++)
                {
                    CreaturePart part = parts[i];
                    for (int k = 0; k < sections.Length; k++)
                    {
                        BoneSection q = sections[k];
                        if (!Names(q.part, part.id) || q.first + 5 * pn > sectionRadii.Length) continue;
                        Vector3 a, b;
                        int ba, bb;
                        if (part is AttachedChain ch)
                        {
                            int c0 = sp.Layout.Start(i);
                            if (q.segment + 1 >= ch.JointCount) continue;
                            ba = c0 + q.segment; bb = ba + 1;
                            a = Pos(bones[ba]); b = Pos(bones[bb]);
                        }
                        else if (part is LimbPart && ordinal[i] >= 0 && ordinal[i] < sp.legs.Length)
                        {
                            int l = ordinal[i];
                            int bu = sp.LegBone(l, 0), bl = sp.LegBone(l, 1), bf = sp.LegBone(l, 2);
                            Vector3 S = Pos(bones[bu]), E = Pos(bones[bl]);
                            Vector3 A = E + (bones[bl].rotation * Vector3.forward) * Mathf.Max(1e-4f, sp.legs[l].lowerLength);
                            if (q.segment == 0) { a = S; b = E; ba = bu; bb = bl; }
                            else if (q.segment == 1) { a = E; b = A; ba = bl; bb = bl; }
                            else { a = A; b = Pos(bones[bf]); ba = bl; bb = bf; }
                        }
                        else if (part is DigitWing dw && dw.HandSegments > 0 && q.segment < dw.HandSegments)
                        {
                            // the hand's bones (the club): to the next hand bone, the last as long as the stance's knuckle says
                            int h0 = sp.Layout.Start(i) + dw.FlightBones;
                            ba = h0 + dw.HandBone(q.segment);
                            bb = q.segment + 1 < dw.HandSegments ? h0 + dw.HandBone(q.segment + 1) : ba;
                            a = Pos(bones[ba]);
                            float len = StanceLimbOf(dw.arm, out StanceLimb sl) ? (sl.e - sl.d).magnitude : dw.HandSegLength();
                            b = bb != ba ? Pos(bones[bb]) : a + (bones[ba].rotation * Vector3.forward) * len;
                        }
                        else continue;
                        Vector3 up = q.up.sqrMagnitude > 1e-12f ? q.up : bones[ba].rotation * Vector3.up;
                        Ring(ba, a, b - a, up, sectionRadii, q.first);
                        Ring(ba, Vector3.Lerp(a, b, 0.5f), b - a, up, sectionRadii, q.first + 2 * pn);
                        Ring(bb, b, b - a, up, sectionRadii, q.first + 4 * pn);
                    }
                }
            return list.ToArray();
        }

        // ------------------------------------------------------------ (opt-in) the stance bind

        public bool Stance => stanceJoints != null && stanceJoints.Length > 0;

        // The species' stance joints (null: no stance bind).
        public static Vector3[] StanceOf(CreatureSpecies sp)
        {
            ImplicitSkin s = Of(sp.Compiled.Runtime);
            return s != null && s.Stance ? s.stanceJoints : null;
        }

        // The stance limb of a part instance (false: none).
        public bool StanceLimbOf(string id, out StanceLimb limb)
        {
            if (stanceLimbs != null) for (int i = 0; i < stanceLimbs.Length; i++) if (stanceLimbs[i].part == id) { limb = stanceLimbs[i]; return true; }
            limb = default;
            return false;
        }

        // The stance bind's limbs: every listed (non-wing) limb's state set to its stance points (the bind sim's legs were
        // laid by the gait's rest; a wing arm is posed by MidStrokeBind).
        internal static void PoseStanceLimbs(CreatureSpecies sp, CreatureSim sim)
        {
            sp = sp.Compiled.Runtime;
            ImplicitSkin s = Of(sp);
            if (s == null || !s.Stance) return;
            IReadOnlyList<CreaturePart> parts = KitView.Parts(sp);
            int[] ordinal = KitView.Ordinals(parts);
            for (int i = 0; i < parts.Count; i++)
            {
                if (!(parts[i] is LimbPart) || ordinal[i] < 0 || ordinal[i] >= sp.legs.Length) continue;
                if (!s.StanceLimbOf(parts[i].id, out StanceLimb q)) continue;
                ref LegState st = ref sim.Legs[ordinal[i]];
                st.shoulder = q.a; st.elbow = q.b; st.ankle = q.c; st.foot = q.d; st.footNormal = Vector3.up;
                st.stepping = false; st.stepT = 0f;
            }
        }

        // The profile of a listed limb's segment (false: none, its round cone).
        bool ProfileOf(string id, int segment, out LimbProfile prof)
        {
            if (profiles != null) for (int i = 0; i < profiles.Length; i++) if (profiles[i].segment == segment && Names(profiles[i].part, id)) { prof = profiles[i]; return true; }
            prof = default;
            return false;
        }

        // A part id listed under `entry` (itself, or a mirrored side of it).
        public static bool Names(string entry, string id)
        {
            if (string.IsNullOrEmpty(entry) || string.IsNullOrEmpty(id)) return false;
            if (id == entry) return true;
            return id.Length == entry.Length + 2 && id.StartsWith(entry, StringComparison.Ordinal) && id[entry.Length] == '.';
        }

        // The blend of a part (-1: not in the field).
        public float BlendOf(string id)
        {
            if (blends != null) for (int i = 0; i < blends.Length; i++) if (Names(blends[i].part, id)) return Mathf.Max(0f, blends[i].blend);
            return -1f;
        }

        // The blend's reach from a listed limb's socket (BlendEntry.blendReach; 0 = the blend everywhere).
        public float BlendReachOf(string id)
        {
            if (blends != null) for (int i = 0; i < blends.Length; i++) if (Names(blends[i].part, id)) return Mathf.Max(0f, blends[i].blendReach);
            return 0f;
        }

        // The skin's radius share of a listed part (BlendEntry.radiusScale; 0 = 1, as authored).
        public float RadiusScaleOf(string id)
        {
            if (blends != null) for (int i = 0; i < blends.Length; i++) if (Names(blends[i].part, id)) return blends[i].radiusScale > 0f ? blends[i].radiusScale : 1f;
            return 1f;
        }

        // the chain's web entry (spheres, connector) or default
        WebEntry WebEntryOf(string id)
        {
            if (webs != null) for (int i = 0; i < webs.Length; i++) if (Names(webs[i].chain, id)) return webs[i];
            return default;
        }

        float WebOf(string id)
        {
            if (webs != null) for (int i = 0; i < webs.Length; i++) if (Names(webs[i].chain, id)) return Mathf.Max(0f, webs[i].web);
            return 0f;
        }

        static bool Skinnable(CreaturePart p) => p is ISpineChainBody || p is SpineBody || p is Leg2Bone || p is DrakeLeg || p is AttachedChain;

        public override string Validate(in SpeciesCtx c)
        {
            if (c.Soft) return $"{id}: an ImplicitSkin needs a spine body";
            if (!(cell >= MinCell)) return $"{id}: cell must be >= {MinCell} m";
            if (!(inflate >= -0.05f && inflate <= 0.2f)) return $"{id}: inflate must be in -0.05..0.2";
            if (blends == null || blends.Length == 0) return $"{id}: lists no parts (blends)";
            for (int i = 0; i < blends.Length; i++)
            {
                if (!(blends[i].blend >= 0f)) return $"{id}: blends[{i}]: blend must be >= 0";
                if (!(blends[i].radiusScale >= 0f) || blends[i].radiusScale > 4f) return $"{id}: blends[{i}]: radiusScale must be in 0..4 (0 = 1)";
                if (!(blends[i].blendReach >= 0f)) return $"{id}: blends[{i}]: blendReach must be >= 0";
                bool found = false;
                for (int k = 0; k < c.Parts.Count; k++)
                {
                    CreaturePart p = c.Parts[k];
                    if (p == null || !Names(blends[i].part, p.id)) continue;
                    if (!Skinnable(p)) return $"{id}: blends[{i}]: '{p.id}' is a {p.Meta.Name} (the field takes the body, Leg2Bone, DrakeLeg and AttachedChain)";
                    if (p is LimbPart lp && (p is Leg2Bone || p is DrakeLeg) && lp.ToLegSpec().IsArthropod)
                        return $"{id}: blends[{i}]: '{p.id}' is an arthropod leg (segmented legs stay their own meshes; the field takes two-bone limbs)";
                    found = true;
                }
                if (!found) return $"{id}: blends[{i}]: unknown part '{blends[i].part}'";
            }
            if (masses != null)
                for (int i = 0; i < masses.Length; i++)
                {
                    MuscleMass q = masses[i];
                    if (q.bone < 0) return $"{id}: masses[{i}]: bone must be >= 0";
                    if (!string.IsNullOrEmpty(q.part))
                    {
                        bool found = false;
                        for (int k = 0; k < c.Parts.Count; k++) if (c.Parts[k] != null && Names(q.part, c.Parts[k].id)) found = true;
                        if (!found) return $"{id}: masses[{i}]: unknown part '{q.part}'";
                    }
                    if (!(q.radii.x > 0f && q.radii.y > 0f && q.radii.z > 0f)) return $"{id}: masses[{i}]: radii must be > 0";
                    if (!(q.blend >= 0f)) return $"{id}: masses[{i}]: blend must be >= 0";
                }
            if (webs != null)
                for (int i = 0; i < webs.Length; i++)
                {
                    if (!(webs[i].web >= 0f && webs[i].web <= 4f)) return $"{id}: webs[{i}]: web must be in 0..4";
                    bool found = false;
                    for (int k = 0; k < c.Parts.Count; k++) if (c.Parts[k] is AttachedChain ch && Names(webs[i].chain, ch.id)) found = true;
                    if (!found) return $"{id}: webs[{i}]: '{webs[i].chain}' is not an AttachedChain";
                }
            if (profiles != null)
                for (int i = 0; i < profiles.Length; i++)
                {
                    LimbProfile q = profiles[i];
                    if (q.segment < 0 || q.segment > 2) return $"{id}: profiles[{i}]: segment must be 0..2";
                    if (!(q.start > 0f && q.end > 0f && q.mid.x > 0f && q.mid.y > 0f && q.mid.z > 0f)) return $"{id}: profiles[{i}]: the depths must be > 0";
                    if (!(q.sideStart >= 0f && q.sideStart <= 4f && q.sideEnd >= 0f && q.sideEnd <= 4f)) return $"{id}: profiles[{i}]: sideStart / sideEnd must be in 0..4 (0 = 1)";
                    if (!(q.blend >= 0f)) return $"{id}: profiles[{i}]: blend must be >= 0";
                    bool found = false;
                    for (int k = 0; k < c.Parts.Count; k++)
                    {
                        CreaturePart p = c.Parts[k];
                        if (p == null || !Names(q.part, p.id)) continue;
                        if (!(p is Leg2Bone || p is DrakeLeg)) return $"{id}: profiles[{i}]: '{p.id}' is not a Leg2Bone / DrakeLeg";
                        if (q.segment == 2 && !(p is DrakeLeg)) return $"{id}: profiles[{i}]: segment 2 (the metatarsus) needs a DrakeLeg";
                        if (BlendOf(p.id) < 0f) return $"{id}: profiles[{i}]: '{p.id}' is not in blends";
                        found = true;
                    }
                    if (!found) return $"{id}: profiles[{i}]: unknown part '{q.part}'";
                }
            if (bodySections != null)
                for (int i = 0; i < bodySections.Length; i++)
                {
                    BodySection q = bodySections[i];
                    if (!(q.joint >= 0f) || q.joint > 1024f) return $"{id}: bodySections[{i}]: joint must be >= 0";
                    if (i > 0 && !(q.joint > bodySections[i - 1].joint)) return $"{id}: bodySections[{i}]: joints must increase";
                    if (!(q.width >= 0f && q.width <= 4f && q.height >= 0f && q.height <= 4f)) return $"{id}: bodySections[{i}]: width / height must be in 0..4 (0 = 1)";
                    if (!(Math.Abs(q.lift) <= 1f)) return $"{id}: bodySections[{i}]: lift must be in -1..1 m";
                }
            if (polarAngles != 0)
            {
                if (polarAngles < 8 || polarAngles > 64 || (polarAngles & 1) != 0) return $"{id}: polarAngles must be 0 or an even 8..64";
                int nk = polarJoints != null ? polarJoints.Length : 0;
                if (nk == 0) return $"{id}: polarAngles is set but there are no polarJoints";
                if (polarRadii == null || polarRadii.Length != nk * polarAngles) return $"{id}: polarRadii must hold polarAngles x polarJoints.Length = {nk * polarAngles} radii";
                for (int i = 0; i < nk; i++)
                {
                    if (!(polarJoints[i] >= 0f) || polarJoints[i] > 1024f) return $"{id}: polarJoints[{i}] must be >= 0";
                    if (i > 0 && !(polarJoints[i] > polarJoints[i - 1])) return $"{id}: polarJoints must increase";
                }
                for (int i = 0; i < polarRadii.Length; i++) if (!(polarRadii[i] > 0f && polarRadii[i] < 10f)) return $"{id}: polarRadii[{i}] must be in 0..10 m";
                if (polarRolls != null && polarRolls.Length > 0)
                {
                    if (polarRolls.Length != nk) return $"{id}: polarRolls must hold one roll per polar key ({nk})";
                    if (polarSmooth < 2) return $"{id}: polarRolls need polarSmooth >= 2";
                    for (int i = 0; i < nk; i++) if (!(Math.Abs(polarRolls[i]) <= 180f)) return $"{id}: polarRolls[{i}] must be in -180..180";
                }
            }
            if (grids != null)
                for (int i = 0; i < grids.Length; i++)
                {
                    SkinGrid g = grids[i];
                    if (g.joint < 0) return $"{id}: grids[{i}]: joint must be >= 0";
                    if (g.nx < 2 || g.ny < 2 || g.nz < 2) return $"{id}: grids[{i}]: nx, ny, nz must be >= 2";
                    if (!(g.cell > 0f) || !(g.step > 0f) || !(g.blend >= 0f)) return $"{id}: grids[{i}]: cell and step must be > 0, blend >= 0";
                    if (GridBytes(g) == null) return $"{id}: grids[{i}]: data must be base64 of nx x ny x nz = {(long)g.nx * g.ny * g.nz} bytes";
                }
            if (Stance)
            {
                if (!c.Soft && stanceJoints.Length != c.Joints) return $"{id}: stanceJoints must hold one point per spine joint ({c.Joints})";
                for (int i = 0; i < stanceJoints.Length; i++)
                    if (!(Math.Abs(stanceJoints[i].x) < 100f && Math.Abs(stanceJoints[i].y) < 100f && Math.Abs(stanceJoints[i].z) < 100f)) return $"{id}: stanceJoints[{i}] must be finite (|x| < 100 m)";
                if (starBind) return $"{id}: stanceJoints and starBind are two binds (pick one)";
            }
            if (stanceLimbs != null)
                for (int i = 0; i < stanceLimbs.Length; i++)
                {
                    bool found = false;
                    for (int k = 0; k < c.Parts.Count; k++) if (c.Parts[k] is LimbPart && c.Parts[k].id == stanceLimbs[i].part) found = true;
                    // a mirrored limb's instances (hind.L / hind.R) exist only after compose: its base id must be a limb
                    if (!found)
                        for (int k = 0; k < c.Parts.Count; k++) if (c.Parts[k] is LimbPart && Names(c.Parts[k].id, stanceLimbs[i].part)) found = true;
                    if (!found) return $"{id}: stanceLimbs[{i}]: '{stanceLimbs[i].part}' is not a limb";
                }
            if (sweeps != null && sweeps.Length > 0)
            {
                if (polarAngles < 8) return $"{id}: sweeps need polarAngles (8..64)";
                int nk = sweepPoints != null ? sweepPoints.Length : 0;
                if (sweepUps == null || sweepUps.Length != nk || sweepBones == null || sweepBones.Length != nk || sweepRadii == null || sweepRadii.Length != nk * polarAngles)
                    return $"{id}: sweepPoints, sweepUps, sweepBones and sweepRadii (x polarAngles) must hold one entry per knot";
                for (int i = 0; i < sweeps.Length; i++)
                {
                    SkinSweep q = sweeps[i];
                    if (q.count < 2 || q.first < 0 || q.first + q.count > nk) return $"{id}: sweeps[{i}]: first / count outside the knots";
                    bool found = false;
                    for (int k = 0; k < c.Parts.Count; k++) if ((c.Parts[k] is LimbPart || c.Parts[k] is AttachedChain) && (c.Parts[k].id == q.part || Names(c.Parts[k].id, q.part))) found = true;
                    if (!found) return $"{id}: sweeps[{i}]: '{q.part}' is not a limb or a chain";
                }
                for (int i = 0; i < sweepRadii.Length; i++) if (!(sweepRadii[i] > 0f && sweepRadii[i] < 10f)) return $"{id}: sweepRadii[{i}] must be in 0..10 m";
            }
            if (sections != null && sections.Length > 0)
            {
                if (polarAngles < 8) return $"{id}: sections need polarAngles (8..64)";
                for (int i = 0; i < sections.Length; i++)
                {
                    BoneSection q = sections[i];
                    if (q.segment < 0) return $"{id}: sections[{i}]: segment must be >= 0";
                    if (q.first < 0 || sectionRadii == null || q.first + 5 * polarAngles > sectionRadii.Length) return $"{id}: sections[{i}]: first + 5 x polarAngles must be within sectionRadii";
                    bool found = false;
                    for (int k = 0; k < c.Parts.Count; k++)
                        if ((c.Parts[k] is LimbPart || c.Parts[k] is AttachedChain || c.Parts[k] is DigitWing) && (Names(q.part, c.Parts[k].id) || Names(c.Parts[k].id, q.part))) found = true;
                    if (!found) return $"{id}: sections[{i}]: '{q.part}' is not a limb, a chain or a DigitWing (its hand)";
                }
                for (int i = 0; i < sectionRadii.Length; i++) if (!(sectionRadii[i] > 0f && sectionRadii[i] < 10f)) return $"{id}: sectionRadii[{i}] must be in 0..10 m";
            }
            if (HasModelMesh)
            {
                if (!Stance) return $"{id}: modelMesh needs the stance bind (stanceJoints): the mesh is bound where the model stands";
                if (DecodeModel(modelMesh) == null) return $"{id}: modelMesh: an array is missing or not vertices / triangles long";
            }
            return null;
        }

        // ------------------------------------------------------------ (opt-in) the model's own mesh

        public bool HasModelMesh => modelMesh.vertices > 0 && !string.IsNullOrEmpty(modelMesh.positions);

        // The species' skin draws a model's own mesh (its toes, hands and claws included: those parts draw nothing).
        public static bool DrawsModel(CreatureSpecies runtime)
        {
            ImplicitSkin s = Of(runtime);
            return s != null && s.HasModelMesh;
        }

        public sealed class DecodedModel { public Vector3[] Pos, Nrm; public Vector4[] Bones, Weights; public int[] Tris; }

        static float[] Floats(string b64, int count)
        {
            if (string.IsNullOrEmpty(b64)) return null;
            byte[] b;
            try { b = Convert.FromBase64String(b64); } catch (FormatException) { return null; }
            if (b.Length != count * 4) return null;
            var f = new float[count];
            Buffer.BlockCopy(b, 0, f, 0, b.Length);   // little-endian (every Unity target)
            return f;
        }

        // The model mesh's arrays (null: inconsistent).
        public static DecodedModel DecodeModel(in ModelMesh mm)
        {
            int nv = mm.vertices, nt = mm.triangles;
            if (nv <= 0 || nt <= 0) return null;
            float[] p = Floats(mm.positions, nv * 3), n = Floats(mm.normals, nv * 3), w = Floats(mm.weights, nv * 4);
            if (p == null || n == null || w == null || string.IsNullOrEmpty(mm.bones) || string.IsNullOrEmpty(mm.indices)) return null;
            byte[] bb, ib;
            try { bb = Convert.FromBase64String(mm.bones); ib = Convert.FromBase64String(mm.indices); } catch (FormatException) { return null; }
            if (bb.Length != nv * 8 || ib.Length != nt * 12) return null;
            var d = new DecodedModel { Pos = new Vector3[nv], Nrm = new Vector3[nv], Bones = new Vector4[nv], Weights = new Vector4[nv], Tris = new int[nt * 3] };
            Buffer.BlockCopy(ib, 0, d.Tris, 0, ib.Length);
            for (int i = 0; i < nt * 3; i++) if (d.Tris[i] < 0 || d.Tris[i] >= nv) return null;
            for (int i = 0; i < nv; i++)
            {
                d.Pos[i] = new Vector3(p[3 * i], p[3 * i + 1], p[3 * i + 2]);
                d.Nrm[i] = new Vector3(n[3 * i], n[3 * i + 1], n[3 * i + 2]);
                int o = 8 * i;
                d.Bones[i] = new Vector4(BitConverter.ToUInt16(bb, o), BitConverter.ToUInt16(bb, o + 2), BitConverter.ToUInt16(bb, o + 4), BitConverter.ToUInt16(bb, o + 6));
                d.Weights[i] = new Vector4(w[4 * i], w[4 * i + 1], w[4 * i + 2], w[4 * i + 3]);
                if (!(d.Weights[i].x > 0f)) return null;
            }
            return d;
        }

        // Compose: the parts this skin lists stop drawing themselves (their clones in the compiled list; the asset is untouched).
        internal void MarkCovered(IList<CreaturePart> parts)
        {
            for (int i = 0; i < parts.Count; i++)
                if (parts[i] != null && !ReferenceEquals(parts[i], this) && Skinnable(parts[i]) && BlendOf(parts[i].id) >= 0f) parts[i].CoveredBySkin = true;
        }

        // ------------------------------------------------------------ the field

        // The field of this skin on the emitter's bind pose (scale 1), and the bounds to mesh it in.
        public SkinField BuildField(PartMeshEmitter m, out Bounds bounds) => BuildField(m, m.Rest.Joints, m.Rest.Rotations, SkinBind(m), out bounds);

        // The field on another pose of the same species (scale 1): the spine's joints J and frames R, the bone worlds (a
        // DigitWing membrane's design pose, a test's sim frame). The bind's field is this on the bind.
        internal SkinField BuildField(PartMeshEmitter m, Vector3[] J, Quaternion[] R, Matrix4x4[] bones, out Bounds bounds)
        {
            CreatureSpecies sp = m.Species;
            IReadOnlyList<CreaturePart> parts = KitView.Parts(sp);
            int[] ordinal = KitView.Ordinals(parts);
            var f = new SkinField { Inflate = inflate };
            int n = m.Joints;

            // 1. the spine
            int bodyIndex = -1;
            for (int i = 0; i < parts.Count; i++) if (parts[i].Kind == PartKind.Body) { bodyIndex = i; break; }
            float kBody = bodyIndex >= 0 ? BlendOf(parts[bodyIndex].id) : -1f;
            if (bodyIndex >= 0 && kBody >= 0f && n >= 2)
            {
                int b0 = sp.Layout.Start(bodyIndex);
                FlowBody flow = parts[bodyIndex] as FlowBody;
                SectionAxes(m, flow, out float[] hw, out float[] hh);
                bool shaped = bodySections != null && bodySections.Length > 0;
                Vector3[] Jc = J;
                if (Polar)
                {
                    // (opt-in) the polar spine: every segment's section a star-shaped profile at five knots along it
                    int pn = polarAngles;
                    var ring = new float[pn];
                    if (polarSmooth > 1) { AddSmoothPolar(f, J, R, n, b0, bodyIndex, kBody); PolarAxes(n, hw, hh); }
                    else
                    for (int j = 0; j < n - 1; j++)
                    {
                        var knots = new float[5 * pn];
                        for (int k = 0; k < 5; k++) { PolarAt(j + 0.25f * k, ring); Array.Copy(ring, 0, knots, k * pn, pn); }
                        f.Add(new SkinPrim
                        {
                            kind = SkinPrim.PolarSegment, spine = true, a = J[j], b = J[j + 1], up = R[j] * Vector3.up + R[j + 1] * Vector3.up,
                            part = bodyIndex, boneA = b0 + j, boneB = b0 + j + 1, blend = kBody, polar = knots, polarN = pn,
                            capA = Dir(J, j - 1, n) + Dir(J, j, n), capB = Dir(J, j, n) + Dir(J, j + 1, n),   // mitred: no gap at a bend
                        });
                    }
                    PolarAxes(n, hw, hh);   // the head cap and the tail tip carry on from the polar ends
                }
                else if (shaped)
                {
                    // (opt-in) the shaped spine: the sections scaled and lifted along a smooth curve, each segment profiled
                    var C = new Vector3[n];
                    for (int j = 0; j < n; j++) C[j] = J[j] + (R[j] * Vector3.up) * SectionAt(j).z;
                    for (int j = 0; j < n - 1; j++)
                    {
                        Vector3 up = R[j] * Vector3.up + R[j + 1] * Vector3.up;
                        var p = new SkinPrim
                        {
                            kind = SkinPrim.ProfiledSegment, spine = true, a = C[j], b = C[j + 1], up = up, part = bodyIndex, boneA = b0 + j, boneB = b0 + j + 1, blend = kBody,
                        };
                        Vector3 s0 = SectionAt(j), s1 = SectionAt(j + 0.25f), s2 = SectionAt(j + 0.5f), s3 = SectionAt(j + 0.75f), s4 = SectionAt(j + 1);
                        float W(float t, Vector3 k) => (hw[j] + (hw[j + 1] - hw[j]) * t) * k.x;
                        float H(float t, Vector3 k) => (hh[j] + (hh[j + 1] - hh[j]) * t) * k.y;
                        p.ra = W(0f, s0); p.rb = W(1f, s4); p.ha = H(0f, s0); p.hb = H(1f, s4);
                        p.midW = new Vector3(W(0.25f, s1), W(0.5f, s2), W(0.75f, s3));
                        p.midH = new Vector3(H(0.25f, s1), H(0.5f, s2), H(0.75f, s3));
                        f.Add(p);
                    }
                    for (int j = 0; j < n; j++) { Vector3 k = SectionAt(j); hw[j] *= k.x; hh[j] *= k.y; }
                    Jc = C;   // the head cap and the tail tip carry on from the shaped ends
                }
                else
                for (int j = 0; j < n - 1; j++)
                {
                    Vector3 up = R[j] * Vector3.up + R[j + 1] * Vector3.up;
                    f.Add(new SkinPrim
                    {
                        kind = SkinPrim.EllipticSegment, a = J[j], b = J[j + 1], ra = hw[j], rb = hw[j + 1], ha = hh[j], hb = hh[j + 1], up = up,
                        part = bodyIndex, boneA = b0 + j, boneB = b0 + j + 1, blend = kBody,
                    });
                }
                // the head cap and the tail tip: carried on along the end segments, closing to a small round end
                float cap = flow != null ? Mathf.Max(1e-3f, flow.HeadCapLength) : Mathf.Max(1e-3f, sp.headCapLength);
                float tip = flow != null ? Mathf.Max(1e-3f, flow.TailTipLength) : Mathf.Max(1e-3f, sp.tailTipLength);
                Vector3 fwd = (Jc[0] - Jc[1]).normalized, back = (Jc[n - 1] - Jc[n - 2]).normalized;
                f.Add(new SkinPrim
                {
                    kind = SkinPrim.EllipticSegment, a = Jc[0], b = Jc[0] + fwd * cap, ra = hw[0], rb = 0.5f * hw[0], ha = hh[0], hb = 0.5f * hh[0], up = R[0] * Vector3.up,
                    part = bodyIndex, boneA = b0, boneB = b0, blend = kBody,
                });
                if (Polar && polarSmooth > 1)
                {
                    // (opt-in, the smooth polar spine) the tail tip the last joint's own ring closing to its end (a ribbon's
                    // thin ellipse here read as two sheets touching: a non-manifold edge), rolled like the last ring
                    int pn = polarAngles;
                    var last = new float[pn];
                    PolarAt(n - 1, last);
                    var knots = new float[5 * pn];
                    float[] shrink = { 1f, 0.85f, 0.6f, 0.35f, 0.15f };
                    for (int c = 0; c < 5; c++) for (int j = 0; j < pn; j++) knots[c * pn + j] = Mathf.Max(PartMeshEmitter.MinRadius, last[j] * shrink[c]);
                    Vector3 up = R[n - 1] * Vector3.up;
                    if (polarRolls != null && polarRolls.Length == polarJoints.Length)
                    {
                        Vector3 uy = (up - back * Vector3.Dot(up, back)).normalized;
                        float rad = MonotoneAt(polarJoints, polarRolls, 1, 0, n - 1) * Mathf.Deg2Rad;
                        up = uy * Mathf.Cos(rad) + Vector3.Cross(uy, back) * Mathf.Sin(rad);
                    }
                    f.Add(new SkinPrim
                    {
                        kind = SkinPrim.PolarSegment, spine = true, a = Jc[n - 1], b = Jc[n - 1] + back * tip, up = up,
                        part = bodyIndex, boneA = b0 + n - 1, boneB = b0 + n - 1, blend = kBody, polar = knots, polarN = pn, capA = back, capB = back,
                    });
                }
                else
                f.Add(new SkinPrim
                {
                    kind = SkinPrim.EllipticSegment, a = Jc[n - 1], b = Jc[n - 1] + back * tip, ra = hw[n - 1], rb = 0.15f * hw[n - 1], ha = hh[n - 1], hb = 0.15f * hh[n - 1],
                    up = R[n - 1] * Vector3.up, part = bodyIndex, boneA = b0 + n - 1, boneB = b0 + n - 1, blend = kBody,
                });
                // (opt-in) the grids (a model's head): rigid on their joints, blended into the spine
                if (grids != null)
                    for (int g = 0; g < grids.Length; g++)
                    {
                        byte[] data = GridBytes(grids[g]);
                        if (data == null) continue;
                        int jj = Mathf.Clamp(grids[g].joint, 0, n - 1);
                        Quaternion rj = R[jj];
                        f.Add(new SkinPrim
                        {
                            kind = SkinPrim.Grid, a = J[jj] + rj * grids[g].origin, rotation = rj, ra = grids[g].cell, rb = grids[g].step,
                            grid = data, gx = grids[g].nx, gy = grids[g].ny, gz = grids[g].nz, up = Vector3.up,
                            part = bodyIndex, boneA = b0 + jj, boneB = b0 + jj, blend = grids[g].blend,
                        });
                    }
            }

            // 2. the attached chains (hump, keel, pouch) and their webs
            for (int i = 0; i < parts.Count; i++)
            {
                if (!(parts[i] is AttachedChain ch)) continue;
                float k = BlendOf(ch.id);
                if (k < 0f) continue;
                int b0 = sp.Layout.Start(i), jc = ch.JointCount;
                float cs = RadiusScaleOf(ch.id);
                WebEntry we = WebEntryOf(ch.id);
                if (we.spheres && n >= 2)
                {
                    // (opt-in) a ball per joint and a connector from it to the nearest point of the spine's axis (a flat
                    // elliptic segment: one sheet with its neighbours), tapering;
                    // the connector blends from the chain bone to the spine bone along its length (all spine at the axis)
                    float cr = we.connectorRadius > 0f ? we.connectorRadius : 1f, ct = we.connectorTaper > 0f ? we.connectorTaper : 1f;
                    int sb = sp.Layout.Start(bodyIndex >= 0 ? bodyIndex : 0);
                    for (int q = 0; q < jc; q++)
                    {
                        Vector3 cj = Pos(bones[b0 + q]);
                        float r = cs * ch.JointRadius(q);
                        f.Add(new SkinPrim { kind = SkinPrim.RoundCone, a = cj, b = cj, ra = r, rb = r, up = Vector3.up, part = i, boneA = b0 + q, boneB = b0 + q, blend = k });
                        Vector3 anchor = NearestOnSpine(J, n, cj, out int seg);
                        float ra = r * cr;
                        // a flat connector: thick ra (tapering to ra x ct at the spine) across the chain, and along the chain
                        // half the joint spacing either way, so the neighbours' connectors overlap into one sheet
                        Vector3 tg = Pos(bones[b0 + Mathf.Min(q + 1, jc - 1)]) - Pos(bones[b0 + Mathf.Max(q - 1, 0)]);
                        float span = tg.magnitude / (q > 0 && q < jc - 1 ? 2f : 1f);
                        float hw = Mathf.Max(ra, 0.6f * span);
                        f.Add(new SkinPrim
                        {
                            kind = SkinPrim.EllipticSegment, a = cj, b = anchor, ra = ra, rb = ra * ct, ha = hw, hb = hw,
                            up = tg.sqrMagnitude > 1e-12f ? tg : Vector3.up, part = i, boneA = b0 + q, boneB = sb + seg, blend = k,
                        });
                    }
                    continue;
                }
                if (SweepsOk && SweepOf(ch.id) >= 0) { AddSweepPrims(f, sp, parts, ordinal, SweepOf(ch.id)); continue; }
                if (HasSections(ch.id))
                {
                    // (opt-in) the chain's own cross-sections: one sweep, partitioned at its inner joints
                    var sweep = new List<SkinPrim>();
                    for (int q = 0; q < jc - 1; q++)
                    {
                        Vector3 qa = Pos(bones[b0 + q]), qb = Pos(bones[b0 + q + 1]), qup = bones[b0 + q].rotation * Vector3.up;
                        Vector3 dPrev = q > 0 ? qa - Pos(bones[b0 + q - 1]) : qb - qa, dHere = qb - qa, dNext = q + 2 < jc ? Pos(bones[b0 + q + 2]) - qb : qb - qa;
                        if (SectionPrim(ch.id, q, qa, qb, qup, dPrev.normalized + dHere.normalized, dHere.normalized + dNext.normalized, i, b0 + q, b0 + q + 1, k, out SkinPrim sec)) sweep.Add(sec);
                    }
                    AddSweep(f, sweep);
                    continue;
                }
                for (int q = 0; q < jc - 1; q++)
                {
                    Vector3 qa = Pos(bones[b0 + q]), qb = Pos(bones[b0 + q + 1]), qup = bones[b0 + q].rotation * Vector3.up;
                    // (opt-in) the chain's own cross-sections, mitred between its segments
                    Vector3 dPrev = q > 0 ? qa - Pos(bones[b0 + q - 1]) : qb - qa, dHere = qb - qa, dNext = q + 2 < jc ? Pos(bones[b0 + q + 2]) - qb : qb - qa;
                    if (SectionPrim(ch.id, q, qa, qb, qup, dPrev.normalized + dHere.normalized, dHere.normalized + dNext.normalized, i, b0 + q, b0 + q + 1, k, out SkinPrim sec)) { f.Add(sec); continue; }
                    f.Add(new SkinPrim
                    {
                        kind = SkinPrim.RoundCone, a = qa, b = qb, ra = cs * ch.JointRadius(q), rb = cs * ch.JointRadius(q + 1),
                        up = qup, part = i, boneA = b0 + q, boneB = b0 + q + 1, blend = k,
                    });
                }
                float web = WebOf(ch.id);
                if (web > 0f && n >= 2)
                    for (int q = 0; q < jc; q++)
                    {
                        Vector3 cj = Pos(bones[b0 + q]);
                        Vector3 anchor = NearestOnSpine(J, n, cj, out int seg);
                        float r = cs * ch.JointRadius(q);
                        f.Add(new SkinPrim
                        {
                            kind = SkinPrim.RoundCone, a = cj, b = anchor, ra = r, rb = r * web, up = Vector3.up,
                            part = i, boneA = b0 + q, boneB = sp.Layout.Start(bodyIndex >= 0 ? bodyIndex : 0) + seg, blend = k,
                        });
                    }
            }

            // 3. the limbs: a round cone per bone (the bind's own bone matrices: a wing arm is spread)
            for (int i = 0; i < parts.Count; i++)
            {
                if (!(parts[i] is LimbPart limb) || !(limb is Leg2Bone || limb is DrakeLeg)) continue;
                float k = BlendOf(limb.id);
                if (k < 0f) continue;
                int l = ordinal[i];
                if (l < 0 || sp.legs == null || l >= sp.legs.Length) continue;
                LegSpec s = sp.legs[l];
                if (s.IsArthropod) continue;
                int bu = sp.LegBone(l, 0), bl = sp.LegBone(l, 1), bf = sp.LegBone(l, 2);
                Vector3 S = Pos(bones[bu]), E = Pos(bones[bl]);
                Vector3 A = E + (bones[bl].rotation * Vector3.forward) * Mathf.Max(1e-4f, s.lowerLength);
                float ls = RadiusScaleOf(limb.id);
                float ru = Mathf.Max(PartMeshEmitter.MinRadius, ls * s.upperRadius), rl = Mathf.Max(PartMeshEmitter.MinRadius, ls * s.lowerRadius);
                bool drake = limb is DrakeLeg;
                float rk = drake ? 0.8f * ru : 0.5f * (ru + rl);
                Vector3 upU = bones[bu].rotation * Vector3.up, upL = bones[bl].rotation * Vector3.up;
                // (opt-in) the upper bone's blend only near the socket: the thigh blends into the hip, not into the belly beside it
                float reach = BlendReachOf(limb.id);
                // (opt-in) the limb's own cross-sections (BoneSection) on each of its segments, mitred at the knee and the hock
                Vector3 dU = (E - S).normalized, dL = (A - E).normalized, Fp = Pos(bones[bf]);
                Vector3 dM = drake && (Fp - A).sqrMagnitude > 1e-6f ? (Fp - A).normalized : dL;
                if (SweepsOk && SweepOf(limb.id) >= 0) { AddSweepPrims(f, sp, parts, ordinal, SweepOf(limb.id)); continue; }
                if (SectionPrim(limb.id, 0, S, E, upU, dU, dU + dL, i, bu, bu, k, out SkinPrim s0))
                {
                    // one sweep along the limb: its segments partition space at the inner joints' mitre planes (no seam)
                    // and share one bound factor; a wing arm's sweep runs on through its DigitWing's hand (the club)
                    var sweep = new List<SkinPrim>();
                    s0.fadeAt = S; s0.fadeReach = reach;
                    sweep.Add(s0);
                    Vector3 last = dL;
                    bool hand = HandSweep(sp, parts, limb.id, bones, k, dL, out List<SkinPrim> handPrims, out Vector3 handDir);
                    if (SectionPrim(limb.id, 1, E, A, upL, dU + dL, drake ? dL + dM : (hand ? dL + handDir : dL), i, bl, bl, k, out SkinPrim s1)) sweep.Add(s1);
                    if (drake && (Fp - A).sqrMagnitude > 1e-6f && SectionPrim(limb.id, 2, A, Fp, upL, dL + dM, dM, i, bl, bf, k, out SkinPrim s2)) sweep.Add(s2);
                    if (hand && sweep.Count == 2) sweep.AddRange(handPrims);
                    AddSweep(f, sweep);
                    continue;
                }
                // (opt-in) a profiled segment in place of a cone (LimbProfile)
                if (ProfileOf(limb.id, 0, out LimbProfile p0)) f.Add(Profiled(p0, S, E, upU, i, bu, bu, k, S, reach, 0f, 1f));
                else f.Add(new SkinPrim { kind = SkinPrim.RoundCone, a = S, b = E, ra = ru, rb = rk, up = upU, part = i, boneA = bu, boneB = bu, blend = k, fadeAt = S, fadeReach = reach });
                if (ProfileOf(limb.id, 1, out LimbProfile p1)) f.Add(Profiled(p1, E, A, upL, i, bl, bl, k, Vector3.zero, 0f, 0f, 1f));
                else f.Add(new SkinPrim { kind = SkinPrim.RoundCone, a = E, b = A, ra = rk, rb = rl, up = upL, part = i, boneA = bl, boneB = bl, blend = k });
                if (drake && ProfileOf(limb.id, 2, out LimbProfile p2))
                {
                    // the metatarsus profiled: its two halves (the shin's bone blending to the foot's, then the foot's), the
                    // second a plain union (blend 0: the halves meet flush, no bead at the seam)
                    Vector3 F = Pos(bones[bf]);
                    if ((F - A).sqrMagnitude > 1e-6f)
                    {
                        Vector3 mid = 0.5f * (A + F);
                        f.Add(Profiled(p2, A, mid, upL, i, bl, bf, k, Vector3.zero, 0f, 0f, 0.5f));
                        SkinPrim lower = Profiled(p2, mid, F, upL, i, bf, bf, k, Vector3.zero, 0f, 0.5f, 1f);
                        lower.blend = 0f;
                        f.Add(lower);
                    }
                }
                else if (drake)
                {
                    // the metatarsus (no bone of its own): the shin's at the hock, the foot bone's below
                    Vector3 F = Pos(bones[bf]);
                    if ((F - A).sqrMagnitude > 1e-6f)
                    {
                        Vector3 mid = 0.5f * (A + F);
                        f.Add(new SkinPrim { kind = SkinPrim.RoundCone, a = A, b = mid, ra = rl, rb = 0.85f * rl, up = upL, part = i, boneA = bl, boneB = bf, blend = k });
                        f.Add(new SkinPrim { kind = SkinPrim.RoundCone, a = mid, b = F, ra = 0.85f * rl, rb = 0.7f * rl, up = upL, part = i, boneA = bf, boneB = bf, blend = k });
                    }
                }
            }

            // 4. muscle masses, last: they blend into everything (or carve it)
            if (masses != null)
                for (int i = 0; i < masses.Length; i++)
                {
                    MuscleMass q = masses[i];
                    if (string.IsNullOrEmpty(q.part)) { AddMass(f, bones, q, q.bone, false); if (q.mirror) AddMass(f, bones, q, q.bone, true); continue; }
                    // part-relative (opt-in): one per named part instance, the left side mirrored
                    for (int k = 0; k < parts.Count; k++)
                    {
                        if (!Names(q.part, parts[k].id)) continue;
                        int b = sp.Layout.Start(k) + q.bone;
                        bool left = parts[k].at.side < 0;
                        // a mass on a limb's upper bone fades its blend from the socket like the bone's cone (BlendEntry.blendReach)
                        float reach = q.bone == 0 && parts[k] is LimbPart ? BlendReachOf(parts[k].id) : 0f;
                        AddMass(f, bones, q, b, left, reach);
                        if (q.mirror) AddMass(f, bones, q, b, !left, reach);
                    }
                }

            bounds = f.Bounds();
            return f;
        }

        static Vector3 Pos(in Matrix4x4 m) => new Vector3(m.m03, m.m13, m.m23);

        // (opt-in, polarSmooth) the polar spine along a smooth curve: polarSmooth pieces per segment on a centripetal
        // Catmull-Rom through the joints, each a polar segment with its rings at its own five knots (PolarAt at the
        // fractional joint), mitred on the curve's chord-tangent at every piece's end (the same plane for both neighbours:
        // no gap, no overlap), weighted over its share of the segment (SkinPrim.tRange).
        void AddSmoothPolar(SkinField f, Vector3[] J, Quaternion[] R, int n, int b0, int bodyIndex, float kBody)
        {
            int ns = polarSmooth, pn = polarAngles, m = (n - 1) * ns;
            var P = new Vector3[m + 1];
            for (int j = 0; j < n - 1; j++)
                for (int k = 0; k < ns; k++) P[j * ns + k] = CatmullRom(J, n, j, k / (float)ns);
            P[m] = J[n - 1];
            var ring = new float[pn];
            // one bound factor for the whole sweep (SkinField's per-piece slope factor, its least: no jump at a seam)
            double steep = 0.0;
            for (int q = 0; q < m; q++)
            {
                int j = q / ns, k = q % ns;
                float len = Mathf.Max(1e-4f, (P[q + 1] - P[q]).magnitude);
                PolarAt(j + k / (float)ns, ring);
                var r1 = new float[pn];
                PolarAt(j + (k + 1) / (float)ns, r1);
                for (int i = 0; i < pn; i++) steep = Math.Max(steep, Math.Abs(r1[i] - ring[i]) / len);
            }
            float slope = 1f;   // unscaled (see AddSweep)
            for (int q = 0; q < m; q++)
            {
                int j = q / ns, k = q % ns;
                float t0 = k / (float)ns, t1 = (k + 1) / (float)ns;
                var knots = new float[5 * pn];
                for (int c = 0; c < 5; c++) { PolarAt(j + t0 + (t1 - t0) * 0.25f * c, ring); Array.Copy(ring, 0, knots, c * pn, pn); }
                float tm = 0.5f * (t0 + t1);
                Vector3 up = (R[j] * Vector3.up) * (1f - tm) + (R[j + 1] * Vector3.up) * tm;
                if (polarRolls != null && polarRolls.Length == polarJoints.Length)
                {
                    // the rings' angle 0 turned about the piece's axis toward its x (SkinField.Axes: x = up x axis)
                    Vector3 az = (P[q + 1] - P[q]).normalized, uy = (up - az * Vector3.Dot(up, az)).normalized;
                    float rad = MonotoneAt(polarJoints, polarRolls, 1, 0, j + tm) * Mathf.Deg2Rad;
                    up = uy * Mathf.Cos(rad) + Vector3.Cross(uy, az) * Mathf.Sin(rad);
                }
                Vector3 ca = P[Mathf.Min(q + 1, m)] - P[Mathf.Max(q - 1, 0)], cb = P[Mathf.Min(q + 2, m)] - P[q];
                f.Add(new SkinPrim
                {
                    kind = SkinPrim.PolarSegment, spine = true, a = P[q], b = P[q + 1], up = up,
                    part = bodyIndex, boneA = b0 + j, boneB = b0 + j + 1, blend = kBody, polar = knots, polarN = pn,
                    capA = ca, capB = cb, tRange = true, tA = t0, tB = t1,
                    partA = q > 0, partB = q < m - 1, slopeScale = slope,
                });
            }
        }

        // A centripetal Catmull-Rom through the points (the ends extended by reflection) on segment j at t (0..1).
        internal static Vector3 CatmullRom(Vector3[] P, int n, int j, float t)
        {
            Vector3 p1 = P[j], p2 = P[j + 1];
            Vector3 p0 = j > 0 ? P[j - 1] : 2f * p1 - p2, p3 = j + 2 < n ? P[j + 2] : 2f * p2 - p1;
            double t0 = 0.0, t1 = t0 + Math.Sqrt(Math.Max(1e-9, (p1 - p0).magnitude));
            double t2 = t1 + Math.Sqrt(Math.Max(1e-9, (p2 - p1).magnitude)), t3 = t2 + Math.Sqrt(Math.Max(1e-9, (p3 - p2).magnitude));
            double u = t1 + (t2 - t1) * t;
            Vector3 L(Vector3 a, Vector3 b, double ta, double tb) => (float)((tb - u) / (tb - ta)) * a + (float)((u - ta) / (tb - ta)) * b;
            Vector3 a1 = L(p0, p1, t0, t1), a2 = L(p1, p2, t1, t2), a3 = L(p2, p3, t2, t3);
            Vector3 b1 = L(a1, a2, t0, t2), b2 = L(a2, a3, t1, t3);
            return L(b1, b2, t1, t2);
        }

        // (opt-in) consecutive section prims as one sweep: every inner end a partition (SkinPrim.partA / partB: the
        // neighbour's space past it, the ring's place between the end planes) and one bound factor for all (the least of
        // their own: SkinField's per-prim factor jumped at every seam)
        static void AddSweep(SkinField f, List<SkinPrim> sweep)
        {
            double steep = 0.0;
            foreach (SkinPrim p in sweep)
            {
                float len = Mathf.Max(1e-4f, (p.b - p.a).magnitude);
                int n = p.polarN;
                for (int k = 0; k < 4; k++)
                    for (int i = 0; i < n; i++) steep = Math.Max(steep, Math.Abs(p.polar[(k + 1) * n + i] - p.polar[k * n + i]) * 4.0 / len);
            }
            // the in-plane distance itself, unscaled (1): a bound factor < 1 scaled the value near the surface and so the
            // global inflate with it (a sweep of steep rings came out fatter); the steep's overstatement is the cull's
            float slope = 1f;
            for (int q = 0; q < sweep.Count; q++)
            {
                SkinPrim p = sweep[q];
                p.partA = q > 0; p.partB = q < sweep.Count - 1; p.slopeScale = slope;
                f.Add(p);
            }
        }

        // (opt-in) the DigitWing on this arm, if its hand bones carry cross-sections (BoneSection part = the wing's id,
        // segment = the hand bone): its prims (the arm's blend, the wing part, rigid on each hand bone; the last bone as long
        // as the stance's knuckle says, else DigitWing.HandSegLength) and the hand's first direction.
        bool HandSweep(CreatureSpecies sp, IReadOnlyList<CreaturePart> parts, string armId, Matrix4x4[] bones, float blend, Vector3 armDir, out List<SkinPrim> prims, out Vector3 dir)
        {
            prims = null; dir = Vector3.zero;
            if (sections == null) return false;
            for (int i = 0; i < parts.Count; i++)
            {
                if (!(parts[i] is DigitWing dw) || dw.arm != armId || dw.HandSegments == 0 || !HasSections(dw.id)) continue;
                int first = sp.Layout.Start(i) + dw.FlightBones, HS = dw.HandSegments;
                var P = new Vector3[HS + 1];
                for (int j = 0; j < HS; j++) P[j] = Pos(bones[first + dw.HandBone(j)]);
                Matrix4x4 lb = bones[first + dw.HandBone(HS - 1)];
                float lastLen = StanceLimbOf(armId, out StanceLimb q) ? (q.e - q.d).magnitude : dw.HandSegLength();
                P[HS] = P[HS - 1] + (lb.rotation * Vector3.forward) * Mathf.Max(1e-3f, lastLen);
                prims = new List<SkinPrim>();
                for (int j = 0; j < HS; j++)
                {
                    Vector3 d0 = j > 0 ? (P[j] - P[j - 1]).normalized : (P[1] - P[0]).normalized, d1 = (P[j + 1] - P[j]).normalized;
                    Vector3 d2 = j + 2 <= HS ? (P[Mathf.Min(j + 2, HS)] - P[j + 1]).normalized : d1;
                    Vector3 ca = j > 0 ? d0 + d1 : armDir.normalized + d1, cb = j + 1 < HS ? d1 + d2 : d1;
                    int bone = first + dw.HandBone(j);
                    if (!SectionPrim(dw.id, j, P[j], P[j + 1], bones[bone].rotation * Vector3.up, ca, cb, i, bone, bone, blend, out SkinPrim h)) return false;
                    prims.Add(h);
                }
                dir = (P[1] - P[0]).normalized;   // the forearm's end mitres on armDir + dir: the hand's first cap's plane
                return true;
            }
            return false;
        }

        // (opt-in) a limb's or a chain's cross-sections on one segment a -> b (false: none listed): a PolarSegment with the
        // five rings, its ends mitred on capA / capB.
        bool SectionPrim(string id, int segment, Vector3 a, Vector3 b, Vector3 up, Vector3 capA, Vector3 capB, int part, int boneA, int boneB, float blend, out SkinPrim prim)
        {
            prim = default;
            if (sections == null || polarAngles < 8 || sectionRadii == null) return false;
            for (int i = 0; i < sections.Length; i++)
            {
                if (sections[i].segment != segment || !Names(sections[i].part, id)) continue;
                int pn = polarAngles, first = sections[i].first;
                if (first < 0 || first + 5 * pn > sectionRadii.Length) return false;
                var knots = new float[5 * pn];
                Array.Copy(sectionRadii, first, knots, 0, 5 * pn);
                if (sections[i].up.sqrMagnitude > 1e-12f) up = sections[i].up;
                prim = new SkinPrim
                {
                    kind = SkinPrim.PolarSegment, a = a, b = b, up = up, part = part, boneA = boneA, boneB = boneB, blend = blend,
                    polar = knots, polarN = pn, capA = capA, capB = capB,
                };
                return true;
            }
            return false;
        }

        // ------------------------------------------------------------ (opt-in) polar sections and grids

        // The unit direction of spine segment j (clamped to the chain's segments).
        static Vector3 Dir(Vector3[] J, int j, int n)
        {
            j = Mathf.Clamp(j, 0, n - 2);
            return (J[j + 1] - J[j]).normalized;
        }

        // The polar spine is on (polarAngles, polarJoints and polarRadii consistent).
        public bool Polar => polarAngles >= 8 && polarJoints != null && polarJoints.Length > 0 && polarRadii != null && polarRadii.Length == polarJoints.Length * polarAngles;

        // A grid's decoded bytes (null: missing or the wrong size).
        public static byte[] GridBytes(in SkinGrid g)
        {
            if (string.IsNullOrEmpty(g.data) || g.nx < 2 || g.ny < 2 || g.nz < 2) return null;
            byte[] b;
            try { b = Convert.FromBase64String(g.data); }
            catch (FormatException) { return null; }
            return b.Length == (long)g.nx * g.ny * g.nz ? b : null;
        }

        // The polar section at a fractional joint into dst (polarAngles radii, scale 1): each angle a monotone cubic along the
        // keys (held beyond the ends), then bodySections' (width, height, lift) there when it is not (1, 1, 0).
        public void PolarAt(float joint, float[] dst)
        {
            int pn = polarAngles;
            for (int i = 0; i < pn; i++) dst[i] = MonotoneAt(polarJoints, polarRadii, pn, i, joint);
            if (bodySections == null || bodySections.Length == 0) return;
            Vector3 s = SectionAt(joint);
            if (s.x == 1f && s.y == 1f && s.z == 0f) return;
            Reshape(dst, pn, s.x, s.y, s.z);
        }

        // The half width / half height of the polar sections at the joints (the head cap, the tail tip, the surface coordinates).
        void PolarAxes(int n, float[] hw, float[] hh)
        {
            int pn = polarAngles;
            var ring = new float[pn];
            for (int j = 0; j < n; j++)
            {
                PolarAt(j, ring);
                hw[j] = 0.5f * (ring[pn / 4] + ring[3 * pn / 4]);
                hh[j] = 0.5f * (ring[0] + ring[pn / 2]);
            }
        }

        // A monotone cubic (Fritsch-Carlson, flat at the ends, held beyond them) through (xs[k], ys[k * stride + col]).
        static float MonotoneAt(float[] xs, float[] ys, int stride, int col, float x)
        {
            int n = xs.Length;
            if (n == 1 || x <= xs[0]) return ys[col];
            if (x >= xs[n - 1]) return ys[(n - 1) * stride + col];
            int i = 0;
            while (i < n - 2 && x > xs[i + 1]) i++;
            double x0 = xs[i], x1 = xs[i + 1], y0 = ys[i * stride + col], y1 = ys[(i + 1) * stride + col], h = x1 - x0, d = (y1 - y0) / h;
            double m0 = MonotoneSlope(xs, ys, stride, col, i), m1 = MonotoneSlope(xs, ys, stride, col, i + 1);
            if (d == 0.0) { m0 = 0.0; m1 = 0.0; }
            double t = (x - x0) / h, t2 = t * t, t3 = t2 * t;
            return (float)((2 * t3 - 3 * t2 + 1) * y0 + (t3 - 2 * t2 + t) * h * m0 + (-2 * t3 + 3 * t2) * y1 + (t3 - t2) * h * m1);
        }

        static double MonotoneSlope(float[] xs, float[] ys, int stride, int col, int j)
        {
            int n = xs.Length;
            if (j <= 0 || j >= n - 1) return 0.0;   // flat at the ends: held beyond them
            double dl = ((double)ys[j * stride + col] - ys[(j - 1) * stride + col]) / ((double)xs[j] - xs[j - 1]);
            double dr = ((double)ys[(j + 1) * stride + col] - ys[j * stride + col]) / ((double)xs[j + 1] - xs[j]);
            if (dl * dr <= 0.0) return 0.0;
            return 2.0 / (1.0 / dl + 1.0 / dr);   // harmonic mean: monotone, no overshoot
        }

        // A star-shaped ring of n radii (angle 0 = up, a quarter turn = the side) scaled by (w side, h up) and lifted, then
        // resampled at its n angles about the axis (8 x n samples of the ring's periodic spline; linear between them).
        static void Reshape(float[] r, int n, float w, float h, float lift)
        {
            int m = 8 * n;
            var ang = new double[m];
            var rad = new double[m];
            var row = (float[])r.Clone();
            for (int k = 0; k < m; k++)
            {
                double R = Math.Max(PartMeshEmitter.MinRadius, Ring(row, n, k / 8.0));
                double phi = 2.0 * Math.PI * k / m;
                double x = w * R * Math.Sin(phi), y = h * R * Math.Cos(phi) + lift;
                ang[k] = Math.Atan2(x, y);
                rad[k] = Math.Sqrt(x * x + y * y);
                if (k > 0) while (ang[k] < ang[k - 1] - Math.PI) ang[k] += 2.0 * Math.PI;   // unwrapped, increasing
            }
            for (int i = 0; i < n; i++)
            {
                double target = 2.0 * Math.PI * i / n;
                while (target < ang[0]) target += 2.0 * Math.PI;
                while (target >= ang[0] + 2.0 * Math.PI) target -= 2.0 * Math.PI;
                double v = double.NaN;
                for (int k = 0; k < m - 1; k++)
                    if (target >= ang[k] && target <= ang[k + 1]) { v = rad[k] + (rad[k + 1] - rad[k]) * (target - ang[k]) / Math.Max(1e-12, ang[k + 1] - ang[k]); break; }
                if (double.IsNaN(v))
                {
                    // between the last sample and the first one a turn on
                    double a0 = ang[m - 1], a1 = ang[0] + 2.0 * Math.PI;
                    double f = (target - a0) / Math.Max(1e-12, a1 - a0);
                    v = rad[m - 1] + (rad[0] - rad[m - 1]) * Math.Max(0.0, Math.Min(1.0, f));
                }
                r[i] = (float)Math.Max(PartMeshEmitter.MinRadius, v);
            }
        }

        // A periodic Catmull-Rom round n radii at u (in samples).
        static double Ring(float[] r, int n, double u)
        {
            double fl = Math.Floor(u);
            int i = (int)(fl % n); if (i < 0) i += n;
            double f = u - fl, p0 = r[(i + n - 1) % n], p1 = r[i], p2 = r[(i + 1) % n], p3 = r[(i + 2) % n];
            return 0.5 * (2.0 * p1 + (p2 - p0) * f + (2.0 * p0 - 5.0 * p1 + 4.0 * p2 - p3) * f * f + (3.0 * p1 - p0 - 3.0 * p2 + p3) * f * f * f);
        }

        // A limb segment a -> b shaped by profile q over its stretch t0..t1 (a part of the profile: the metatarsus' halves):
        // the depth along `front` (the bone's +y, made square to the axis), the side width the depth x the side ratio.
        static SkinPrim Profiled(in LimbProfile q, Vector3 a, Vector3 b, Vector3 front, int part, int boneA, int boneB, float partBlend, Vector3 fadeAt, float fadeReach, float t0, float t1)
        {
            float start = q.start, m1 = q.mid.x, m2 = q.mid.y, m3 = q.mid.z, end = q.end;
            float s0 = q.sideStart > 0f ? q.sideStart : 1f, s1 = q.sideEnd > 0f ? q.sideEnd : 1f;
            float D(float t) => SkinField.Profile(t, start, m1, m2, m3, end);
            float W(float t) => D(t) * (s0 + (s1 - s0) * t);
            float T(float u) => t0 + (t1 - t0) * u;
            return new SkinPrim
            {
                kind = SkinPrim.ProfiledSegment, a = a, b = b, up = front, part = part, boneA = boneA, boneB = boneB,
                blend = q.blend > 0f ? q.blend : partBlend, fadeAt = fadeAt, fadeReach = fadeReach,
                ra = W(T(0f)), rb = W(T(1f)), ha = D(T(0f)), hb = D(T(1f)),
                midW = new Vector3(W(T(0.25f)), W(T(0.5f)), W(T(0.75f))), midH = new Vector3(D(T(0.25f)), D(T(0.5f)), D(T(0.75f))),
            };
        }

        // A muscle mass on bone b (mirrored across the bone's x: a left side, or a mirror copy).
        static void AddMass(SkinField f, Matrix4x4[] bones, in MuscleMass q, int b, bool mirrored, float fadeReach = 0f)
        {
            if (b < 0 || b >= bones.Length) return;
            Quaternion br = bones[b].rotation;
            Vector3 off = q.offset, eu = q.eulerDeg;
            if (mirrored) { off.x = -off.x; eu.y = -eu.y; eu.z = -eu.z; }
            f.Add(new SkinPrim
            {
                kind = q.subtract ? -SkinPrim.Ellipsoid : SkinPrim.Ellipsoid, a = Pos(bones[b]) + br * off, radii = q.radii,
                rotation = br * SculptField.Rotation(eu), part = -1, boneA = b, boneB = b, blend = q.blend,
                fadeAt = Pos(bones[b]), fadeReach = fadeReach,
            });
        }

        // The spine ellipse's half width and half height per joint (a FlowBody: its drawn section; else the joints').
        static void SectionAxes(PartMeshEmitter m, FlowBody flow, out float[] hw, out float[] hh)
        {
            int n = m.Joints;
            hw = new float[n]; hh = new float[n];
            for (int j = 0; j < n; j++)
            {
                if (flow != null) { Vector2 ax = flow.SectionAxesAtJoint(j); hw[j] = ax.x; hh[j] = ax.y; }
                else { hw[j] = m.HW(j); hh[j] = m.HH(j); }
            }
        }

        // (opt-in) the shaped spine's section at a fractional joint: (width scale, height scale, lift) - a monotone cubic
        // (Fritsch-Carlson) through bodySections' keys, held beyond the first and the last (no keys: (1, 1, 0)).
        public Vector3 SectionAt(float joint)
        {
            BodySection[] k = bodySections;
            if (k == null || k.Length == 0) return new Vector3(1f, 1f, 0f);
            return new Vector3(Monotone(k, joint, 0), Monotone(k, joint, 1), Monotone(k, joint, 2));
        }

        static float KeyValue(in BodySection q, int c) => c == 0 ? (q.width > 0f ? q.width : 1f) : c == 1 ? (q.height > 0f ? q.height : 1f) : q.lift;

        static float Monotone(BodySection[] k, float x, int c)
        {
            int n = k.Length;
            if (n == 1 || x <= k[0].joint) return KeyValue(k[0], c);
            if (x >= k[n - 1].joint) return KeyValue(k[n - 1], c);
            int i = 0;
            while (i < n - 2 && x > k[i + 1].joint) i++;
            // double intermediates (Mono)
            double x0 = k[i].joint, x1 = k[i + 1].joint, y0 = KeyValue(k[i], c), y1 = KeyValue(k[i + 1], c), h = x1 - x0;
            double d = (y1 - y0) / h;
            double Slope(int j)
            {
                if (j <= 0 || j >= n - 1) return 0.0;   // flat at the ends: held beyond them
                double dl = (KeyValue(k[j], c) - KeyValue(k[j - 1], c)) / (k[j].joint - k[j - 1].joint);
                double dr = (KeyValue(k[j + 1], c) - KeyValue(k[j], c)) / (k[j + 1].joint - k[j].joint);
                if (dl * dr <= 0.0) return 0.0;
                return 2.0 / (1.0 / dl + 1.0 / dr);   // harmonic mean: monotone, no overshoot
            }
            double m0 = Slope(i), m1 = Slope(i + 1);
            if (d == 0.0) { m0 = 0.0; m1 = 0.0; }
            double t = (x - x0) / h, t2 = t * t, t3 = t2 * t;
            double v = (2 * t3 - 3 * t2 + 1) * y0 + (t3 - 2 * t2 + t) * h * m0 + (-2 * t3 + 3 * t2) * y1 + (t3 - t2) * h * m1;
            return (float)v;
        }

        // The bind's spine polyline for the surface coordinates (uv0, dorsal): the rest joints, their frames and sections.
        public static SkinSpine Spine(PartMeshEmitter m)
        {
            IReadOnlyList<CreaturePart> parts = KitView.Parts(m.Species);
            FlowBody flow = null;
            for (int i = 0; i < parts.Count; i++) if (parts[i].Kind == PartKind.Body) { flow = parts[i] as FlowBody; break; }
            SectionAxes(m, flow, out float[] hw, out float[] hh);
            ImplicitSkin own = Of(m.Species);
            if (own != null && own.Polar) own.PolarAxes(hw.Length, hw, hh);   // (opt-in) the polar sections' half axes
            else if (own != null && own.bodySections != null && own.bodySections.Length > 0)
                for (int j = 0; j < hw.Length; j++) { Vector3 k = own.SectionAt(j); hw[j] *= k.x; hh[j] *= k.y; }   // (opt-in) the shaped spine's sections
            float cap = flow != null ? Mathf.Max(1e-3f, flow.HeadCapLength) : Mathf.Max(1e-3f, m.Species.headCapLength);
            return new SkinSpine(m.Rest.Joints, m.Rest.Rotations, hw, hh, m.Joints, cap);
        }

        // The pose the skin is meshed, weighted and bound in (PartMeshEmitter.Bones; CreatureRestPose.BindPoses binds the same,
        // the spread-wing bind stays in PartMeshEmitter.SpreadBones): for a winged species MidStrokeBind, else the emitter's
        // usual bind. The skin needs no carry between binds - a linear-blend carry is exact only for a vertex whose bones all
        // move alike, never for the four-bone shoulder fillet.
        public static Matrix4x4[] SkinBind(PartMeshEmitter m) => m.Bones;

        // Fix round 1 (the coordinator's ruling): the bind is NOT the standing hang either. Standing with the arms hanging,
        // the top of the stroke turns the humerus ~140 deg from the bind and no linear-blend fillet survives that. The bind
        // is MID-STROKE: the body and the legs stand (the bind's rest sim); each wing arm is laid out to its side, the upper
        // arm swept back by BindUpperSweepDeg and raised by BindUpperRaiseDeg, the forearm swept forward by
        // BindForeSweepDeg (the elbow bent and behind the shoulder, a glide's arm), the hand and the fingers posed on it by
        // the wing (CreatureWings.PoseBetween, folded BindFold) - every bone written by the flight's own writer. The angles
        // put the bind near the middle of each arm joint's range between the folded ground pose and the top of the stroke
        // (task 2 report, fix round 1). Not the retired spread-wing bind (elbows over the spine).
        public const float BindUpperSweepDeg = 30f, BindUpperRaiseDeg = 25f, BindForeSweepDeg = 80f, BindFold = 0.5f;

        // The skin's bind bones for a winged species with an ImplicitSkin (PartMeshEmitter.Bones, CreatureRestPose.BoneWorld).
        internal static Matrix4x4[] MidStrokeBind(CreatureSpecies sp, WingSpec[] wings, CreatureSim rest)
        {
            Matrix4x4[] m = CreatureRestPose.BoneWorld(rest);
            var cw = new CreatureWings(sp, wings, rest.Joints, rest.Rotations, 1f);
            ImplicitSkin skin = Of(sp);
            bool star = skin != null && skin.starBind;
            bool stance = skin != null && skin.Stance;
            for (int w = 0; w < cw.Count; w++)
            {
                // (opt-in) the stance bind: the arm on its stance points, folded on the ground (the stance's own fold)
                if (stance && skin.StanceLimbOf(LimbId(sp, wings[w].leg), out StanceLimb sq)) { cw.PoseOnArm(w, sq.a, sq.b, sq.c, 1f); continue; }
                if (star) { StarArm(sp, wings, cw, w); continue; }
                LegSpec arm = sp.legs[wings[w].leg];
                cw.FlightWristTarget(w, out Vector3 S);
                Quaternion r = rest.Rotations[arm.attachJoint];
                Vector3 outward = r * (Vector3.right * cw.Side(w)), back = r * Vector3.back, up = r * Vector3.up;
                float a = BindUpperSweepDeg * Mathf.Deg2Rad, e = BindUpperRaiseDeg * Mathf.Deg2Rad, b = BindForeSweepDeg * Mathf.Deg2Rad;
                Vector3 du = (outward * Mathf.Cos(a) + back * Mathf.Sin(a)) * Mathf.Cos(e) + up * Mathf.Sin(e);
                Vector3 E = S + du * arm.upperLength;
                Vector3 W = E + (outward * Mathf.Cos(b) - back * Mathf.Sin(b)) * arm.lowerLength;
                cw.PoseBetween(w, S, E, W, BindFold, 1f);
            }
            cw.WriteBones(m, 0);
            KitRuntime.AfterSpreadWings(rest, m);
            if (star) StarHind(sp, rest, m, skin.starHindOutDeg, skin.starHindBackDeg);
            // a DigitWing's own bones (fingers, hand, thumb, claw) laid as one coherent hand on the mid-stroke arm (task 3: the
            // thick membrane and the hand ride them; the rest sim left them on the standing arm)
            IReadOnlyList<CreaturePart> parts = KitView.Parts(sp);
            for (int i = 0; i < parts.Count; i++)
                if (parts[i] is DigitWing dw)
                {
                    int w = PteroWing.WingIndex(parts, i);
                    Matrix4x4[] design = ThickMembrane.DesignPose(sp, wings, rest, m, dw, i);
                    dw.WriteBindBones(m, sp, w, sp.Layout.Start(i) + dw.FlightBones, rest.Rotations[sp.legs[wings[w].leg].attachJoint], design);
                    if (stance && skin.StanceLimbOf(LimbId(sp, wings[w].leg), out StanceLimb hq))
                        dw.WriteStanceHand(m, sp.Layout.Start(i) + dw.FlightBones, hq, rest.Rotations[sp.legs[wings[w].leg].attachJoint]);
                }
            return m;
        }

        // The part instance id of leg l (null: none).
        internal static string LimbId(CreatureSpecies sp, int l)
        {
            IReadOnlyList<CreaturePart> parts = KitView.Parts(sp);
            int[] ordinal = KitView.Ordinals(parts);
            for (int i = 0; i < parts.Count; i++) if (parts[i] is LimbPart && ordinal[i] == l) return parts[i].id;
            return null;
        }

        // The star bind's wing arm w on cw (at rest: level, unfolded): the flight's own wrist (FlightWristTarget, so
        // WingSpec.flightReach's extended arm), the elbow by the arm's pole, the hand posed by the wing.
        internal static void StarArm(CreatureSpecies sp, WingSpec[] wings, CreatureWings cw, int w)
        {
            LegSpec arm = sp.legs[wings[w].leg];
            cw.SetPose(w, 0f, 0f);
            Vector3 target = cw.FlightWristTarget(w, out Vector3 S);
            Vector3 E = TwoBoneIK.Solve(S, target, arm.upperLength, arm.lowerLength, cw.ArmPole(w), out Vector3 W);
            cw.PoseBetween(w, S, E, W, 0f, 1f);
        }

        // The star bind's hind limbs: every bone of each limb that is not a wing arm (and of the toes on it: a part at the
        // same joint and side) turned rigidly about the limb's socket - out about the body's forward axis, then back about
        // its right axis.
        static void StarHind(CreatureSpecies sp, CreatureSim rest, Matrix4x4[] m, float outDeg, float backDeg)
        {
            if (outDeg == 0f && backDeg == 0f) return;
            IReadOnlyList<CreaturePart> parts = KitView.Parts(sp);
            int[] ordinal = KitView.Ordinals(parts);
            for (int i = 0; i < parts.Count; i++)
            {
                if (!(parts[i] is LimbPart) || ordinal[i] < 0 || ordinal[i] >= sp.legs.Length) continue;
                int l = ordinal[i];
                bool wingArm = false;
                if (sp.wings != null) for (int w = 0; w < sp.wings.Length; w++) if (sp.wings[w] != null && sp.wings[w].leg == l) wingArm = true;
                if (wingArm || sp.legs[l].IsArthropod) continue;
                LegSpec s = sp.legs[l];
                Vector3 pivot = Pos(m[sp.LegBone(l, 0)]);
                Quaternion body = rest.Rotations[s.attachJoint];
                Quaternion q = Quaternion.AngleAxis(-s.side * outDeg, body * Vector3.forward);
                q = Quaternion.AngleAxis(backDeg, body * Vector3.right) * q;
                Matrix4x4 d = Matrix4x4.TRS(pivot, q, Vector3.one) * Matrix4x4.TRS(-pivot, Quaternion.identity, Vector3.one);
                for (int k = 0; k < parts.Count; k++)
                {
                    bool own = k == i || (parts[k] is DrakeToes && parts[k].at.joint == parts[i].at.joint && parts[k].at.side == parts[i].at.side);
                    if (!own) continue;
                    foreach (BoneRange br in sp.Layout.Ranges)
                        if (br.Part == k)
                            for (int bone = br.Start; bone < br.Start + br.Count && bone < m.Length; bone++) m[bone] = d * m[bone];
                }
            }
        }

        // The nearest point of the spine's axis (the rest joints' polyline) to p, and its segment's first joint.
        static Vector3 NearestOnSpine(Vector3[] J, int n, Vector3 p, out int seg)
        {
            float best = float.MaxValue;
            Vector3 bp = J[0];
            seg = 0;
            for (int j = 0; j < n - 1; j++)
            {
                Vector3 a = J[j], ab = J[j + 1] - a;
                float l2 = ab.sqrMagnitude;
                float t = l2 > 1e-12f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / l2) : 0f;
                Vector3 q = a + ab * t;
                float d = (q - p).sqrMagnitude;
                if (d < best) { best = d; bp = q; seg = t > 0.5f ? j + 1 : j; }
            }
            return bp;
        }

        // The skin mesh on the emitter's bind (cached by its inputs).
        public SkinMesh Bake(PartMeshEmitter m)
        {
            SkinField f = BuildField(m, out Bounds b);
            return SkinMesher.Build(f, b, Mathf.Max(MinCell, cell));
        }

        // The skin of a species' runtime (its first ImplicitSkin part; null without one), on its bind.
        public static SkinMesh Bake(CreatureSpecies runtime, out SkinField field)
        {
            field = null;
            runtime = runtime.Compiled != null ? runtime.Compiled.Runtime : runtime;
            ImplicitSkin skin = Of(runtime);
            if (skin == null) return null;
            PartMeshEmitter m = PartMeshEmitter.ForBind(runtime);
            field = skin.BuildField(m, out Bounds b);
            return SkinMesher.Build(field, b, Mathf.Max(MinCell, skin.cell));
        }

        public static ImplicitSkin Of(CreatureSpecies runtime)
        {
            IReadOnlyList<CreaturePart> parts = KitView.Parts(runtime);
            for (int i = 0; i < parts.Count; i++) if (parts[i] is ImplicitSkin s) return s;
            return null;
        }

        // ------------------------------------------------------------ mesh

        // A vertex skinned (skin = bone0, bone1, w0, w1) in pose `from` moved to pose `to` (linear blend skinning; exact for
        // a vertex whose bones move alike, e.g. one rigid to a bone - a part built on PartMeshEmitter.SpreadBones).
        internal static void Rebind(Matrix4x4[] from, Matrix4x4[] to, Vector4 skin, ref Vector3 p, ref Vector3 n)
        {
            Vector3 rp = Vector3.zero, rn = Vector3.zero;
            for (int k = 0; k < 2; k++)
            {
                float w = k == 0 ? skin.z : skin.w;
                if (!(w > 0f)) continue;
                int bone = (int)(k == 0 ? skin.x : skin.y);
                if (from[bone] == to[bone]) { rp += w * p; rn += w * n; continue; }
                Matrix4x4 d = to[bone] * from[bone].inverse;
                rp += w * d.MultiplyPoint3x4(p); rn += w * d.MultiplyVector(n);
            }
            p = rp; n = PartMeshEmitter.Unit(rn, n);
        }

        // The skin in the mid-stroke bind (SkinBind = the emitter's Bones): four bones per vertex from the owning primitives
        // and the half-rotation helpers (SkinWeights, SkinHelpers), uv0 from the spine polyline (SkinSpine), uv1 = (the
        // body's layer, dorsal). The belly seam
        // of uv0.y: a triangle across it (angles more than half a turn apart) takes copies of its low-angle vertices at
        // angle + 1, so no triangle interpolates across the whole turn.
        public override void EmitMesh(PartMeshEmitter m, in PartCtx c)
        {
            if (m.Rest == null) return;
            SkinMesh mesh;
            SkinField f = null;
            DecodedModel model = null;
            if (HasModelMesh)
            {
                // (opt-in) the model's own mesh, bound to our bones offline (VesperModelSkin.py): drawn as it is
                model = DecodeModel(modelMesh) ?? throw new InvalidOperationException($"{id}: modelMesh does not decode (Validate)");
                mesh = new SkinMesh { Pos = model.Pos, Nrm = model.Nrm, Tris = model.Tris };
            }
            else
            {
                f = BuildField(m, out Bounds b);
                mesh = SkinMesher.Build(f, b, Mathf.Max(MinCell, cell));
            }
            int nv = mesh.Pos.Length;
            if (nv == 0) return;
            SkinSpine spine = Spine(m);
            SkinHelpers helpers = model == null ? SkinHelpers.For(m.Species) : null;
            var uv = new Vector2[nv];
            var skin = new Vector4[nv];
            var extra = new Vector4[nv];
            var dorsal = new float[nv];
            var layer = new int[nv];
            int first = m.VertexCount;
            int boneCount = m.Bones.Length;
            for (int i = 0; i < nv; i++)
            {
                Vector4 bones, w;
                if (model != null)
                {
                    bones = model.Bones[i]; w = model.Weights[i];
                    if (bones.x >= boneCount || bones.y >= boneCount || bones.z >= boneCount || bones.w >= boneCount)
                        throw new InvalidOperationException($"{id}: modelMesh vertex {i} names a bone past the species' {boneCount} (re-bake VesperModelSkin.py)");
                }
                else SkinWeights.Compute(mesh, f, i, out bones, out w, helpers, starBind || Stance, dualQuaternion);   // (a stance bind fades the blends like the star: a limb lying along the body in the stance shares no bones with it beyond its socket)
                SkinWeights.Encode(bones, w, out skin[i], out extra[i]);
                uv[i] = spine.Uv(mesh.Pos[i], mesh.Nrm[i], out dorsal[i]);
                layer[i] = PartMeshEmitter.PartBody;   // one skin, one layer (fix round 1: a limb layer drew a hard line round the shoulder fillet)
                m.Vertex4(mesh.Pos[i], mesh.Nrm[i], uv[i].x, uv[i].y, layer[i], dorsal[i], skin[i], extra[i]);
            }
            int[] tr = mesh.Tris;
            int[] dup = null;
            for (int k = 0; k < tr.Length; k += 3)
            {
                int a = tr[k], bb = tr[k + 1], cc = tr[k + 2];
                float va = uv[a].y, vb = uv[bb].y, vc = uv[cc].y;
                float lo = Mathf.Min(va, Mathf.Min(vb, vc)), hi = Mathf.Max(va, Mathf.Max(vb, vc));
                int ia = first + a, ib = first + bb, ic = first + cc;
                if (hi - lo > 0.5f)
                {
                    if (dup == null) { dup = new int[nv]; for (int i = 0; i < nv; i++) dup[i] = -1; }
                    if (va < 0.5f) ia = Seam(m, mesh, dup, a, uv, dorsal, layer, skin, extra);
                    if (vb < 0.5f) ib = Seam(m, mesh, dup, bb, uv, dorsal, layer, skin, extra);
                    if (vc < 0.5f) ic = Seam(m, mesh, dup, cc, uv, dorsal, layer, skin, extra);
                }
                m.Tri(ia, ib, ic, false);
            }
        }

        static int Seam(PartMeshEmitter m, SkinMesh mesh, int[] dup, int i, Vector2[] uv, float[] dorsal, int[] layer, Vector4[] skin, Vector4[] extra)
        {
            if (dup[i] >= 0) return dup[i];
            dup[i] = m.VertexCount;
            m.Vertex4(mesh.Pos[i], mesh.Nrm[i], uv[i].x, uv[i].y + 1f, layer[i], dorsal[i], skin[i], extra[i]);
            return dup[i];
        }
    }
}
