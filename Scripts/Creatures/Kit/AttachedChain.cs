// Creature kit (Vesper step 2 groundwork): AttachedChain - a secondary chain connected directly onto the joints of the
// creature's main spine chain (the "mother chain"), at ONE end (a free end that lags, swings and droops) or at BOTH ends
// (a hanging strand between two mother joints: the skin pouch under a jaw, a flap from the chest to the hips), so each
// extra feature chain follows the mother chain's motion.
//   ends      the start is the part's socket (`at`: joint + offset in its frame, x mirrored by side); the end is
//             endJoint + endOffset (-1 = a free end). An attached end sits on its mother point EXACTLY at the end of
//             every tick, and is eased over the chain's own sub-steps from where it was (Tendril's lesson: a root that
//             jumped a whole tick at the first sub-step flung the free run). An end that jumped more than the chain's
//             length in one tick (a respawn, a teleport) snaps the whole chain onto its carried rest shape instead.
//   rest      one-ended: it leaves the start along `direction` (start joint frame) curling by curlDeg toward the
//             direction frame's -Y, `length` long. Two-ended: a circular arc from the start point to the end point,
//             bulging toward `direction` (made square to the chord), the rest chord x (1 + slack) long - so it hangs.
//             The rest is built ONCE per species (and part data) from the bind's rest (CreatureRestPose.BindSim, via
//             PartMeshEmitter.ForBind, as Dewlap does), at scale 1, and stored in the start joint's frame and in the end
//             joint's: every individual gets the same length and shape, whatever ground it spawned on. A chain joint
//             wants to be at the blend of the two carried copies (weight = its place along the chain).
//             (Vesper rev 3, opt-in, both two-ended only: `sweep` shears the arc along its chord by sweep x its height
//             and lays the joints at equal steps along it - a swept fin's peak behind its base's middle, a keel's prow
//             ahead; `carryOnChord` carries the rest on the current chord instead of the blend - start point origin,
//             +Z to the end point, up the two joints' ups made square to it, stretched along the chord to its length -
//             so a stiff arch across several joints of a flexing spine keeps its shape over its base. Off: unchanged.)
//             (Vesper rev 3 task 2b, opt-in: `airStiffness` / `airDamping` multiply the spring's frequency and the
//             damping while the creature is in the air - CreatureFlight.Mode not Ground, or a quad launch's crouch (so
//             they are in before the vault) - blended in and out over
//             AirBlendSeconds x sqrt s: a throat pouch limp and swinging on the ground, held still in flight. 1 = off:
//             the rates are the fields', unchanged to the bit.)
//   physics   TentacleChain-style position-based dynamics on flat arrays (Verlet, a few sub-steps x Gauss-Seidel
//             passes): gravity (x gravity share, along the start joint's world up), a spring pull toward the carried rest
//             shape (stiffnessHz / sqrt s; a sub-step's pull capped at MaxPull of the way - a stiff bone, up to 40 Hz, on a
//             long frame; never reached at <= 10 Hz on a normal frame), velocity damped relative to that shape's own
//             motion (damping / sqrt s: a chain on a walking body is carried along, not dragged through still air),
//             segment lengths, a bend cone
//             (a minimum chord across each interior joint), optional keep-out from the mother body (collideRadius > 0).
//             Every sub-step ends with a strict pass: one-ended, root to tip, every length exact and every interior
//             joint inside its cone; two-ended, FABRIK between the two pinned ends (forward and backward) with the cone,
//             the last residual spread evenly over the segments (micrometres).
//   keep-out  each free joint stays collideRadius outside the mother body's surface, swept between joints: on a
//             FlowBody its drawn section (FlowBody.Section3: hump, keel, flanks, blade tail), else the joints'
//             halfWidth x halfHeight ellipses. The surface is tabulated once per species (4 stations per segment x
//             96 polar bins, each bin the largest radius the section reaches in it: conservative) at scale 1. The stations
//             sit at fractional joints mapped by FlowBody.UAtJoint (per-joint spacing honoured; no spacing read here).
//   bones     one per chain joint (segments + 1, contiguous; block Chain): origin the joint, +Z along the chain (the
//             last joint: the last segment's direction), +Y transported along the chain (rotation-minimising,
//             SurfaceMath.Transport) from the start joint's up; two-ended, the twist left at the end versus the end
//             joint's up (unwrapped against the previous frame's) is spread along the chain, so both ends sit square to
//             their mother joints (a skin lofted on it later does not twist). Scale = sizeScale (as the spine's).
//             (opt-in carryPerPoint + web: each bone turns as its rest is carried - only its position is the chain's.)
//   radii     per joint (`radii`, or rootRadius .. tipRadius linearly): the skin later; F3 draws them as circles.
// No mesh by default (EmitMesh emits nothing): it works on a SkeletonOnly species. (Opt-in, Wingwalker 2026-10-29: `web`)
// a skin on a SectionSpine body - a thin web from every chain joint to the body's surface under it (the joint's section at
// the chain's angle, webRootSink inside it), its free edge rounded over webThickness: the back fin, the throat's hanging
// skin; skinned to the chain bones at the edge blended to the spine bones at the root, part body, closed, outward. With
// it, a straightened bind (a tall-stance flyer) re-snaps the chain onto the straightened spine (ISpreadWingsRest), so the
// chain's bind bones agree with the spine's. (Opt-in `carryPerPoint`, with restPoints) each chain joint's rest is carried
// by its own mother joint and the segment lengths follow those carried points - the measured points exactly, on the spine
// as it stands (each offset turned by the end joints' rotations interpolated along the chain) - and, with a web, each chain
// bone turns the same way (the web's rows then only translate between root and edge). Froude: lengths x s, times x sqrt s
// (the spring and damping rates / sqrt s, gravity size-free). Stage Late (once per tick, after every sub-step of every
// mode, so the mother joints are final for the tick; its own sub-steps ease the ends across the tick). Allocation-free
// after construction; main thread. Tendril / WhipTail / Antenna / Dewlap are unchanged.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace CreatureKit
{
    // (opt-in, Vesper from the model 2026-10-28) one chain joint's rest place: a mother (spine) joint and an offset in that
    // joint's frame (x right, y up, z forward; x mirrored by side), at scale 1 - AttachedChain.restPoints.
    [Serializable]
    public struct RestPoint
    {
        [Param(ParamUnit.Joint, "the mother joint the point is placed from", Min = 0)] public int joint;
        [Param(ParamUnit.Metres, "the point in that joint's frame (x right, y up, z forward; x mirrored by side)")] public Vector3 offset;
    }

    [Serializable]
    [Part("AttachedChain", PartKind.Chain, Bones = "= segments + 1 (x 2 with a web: a root bone per joint)",
          Summary = "A secondary chain attached directly onto the mother (spine) chain's joints: at one end (start socket; a free end that lags, swings and droops) or at both ends (start socket + endJoint/endOffset: a strand that hangs between two mother joints, its length the bind's chord x (1 + slack)). Each attached end follows its mother joint exactly; the rest shape (built once per species from the bind) is carried by the mother joints and pulled toward by a spring (stiffnessHz), damped relative to the mother's motion, gravity, exact lengths, a bend cone, optional keep-out from the mother body's drawn surface (collideRadius; a FlowBody's section). One bone per chain joint, frames transported from the mother joint's up; per-joint radii (the skin later), drawn by F3. Two-ended options: sweep (the rest arc sheared along its chord: a swept fin's peak, a keel's prow) and carryOnChord (the rest carried on the current chord: a stiff arch across a flexing spine); up to 40 Hz for a stiff bone; airStiffness / airDamping (multipliers in the air: a pouch limp on the ground, held in flight). Skeleton only for now (no mesh).",
          System = "AttachedChainRuntime (part runtime, stage Late: its own PBD sub-steps)", MaterialLayers = new int[0], KitOnly = true,
          UseWhen = "extra feature chains on a spine body that must follow it: skin pouches and flaps hung from jaw/neck joints to the chest (two-ended), wattles, streamers, lappets and free flaps (one-ended); stiff dorsal humps and fins and chest keels (two-ended, stiff, swept, carried on the chord); a throat pouch that swings walking but holds still flying (airStiffness / airDamping); the skeleton the skin is lofted on later")]
    public sealed class AttachedChain : CreaturePart
    {
        [Param(ParamUnit.Joint, "the mother joint the far end is attached to; -1 = a free end (one-ended). May be before or after the start joint", Min = -1, Max = 127, Default = "-1")]
        public int endJoint = -1;
        [Param(ParamUnit.Metres, "the far end's attachment in endJoint's frame (x mirrored by side)")]
        public Vector3 endOffset;
        [Param(ParamUnit.Count, "segments along the chain; bones = segments + 1 (one per chain joint)", Min = 2, Max = 24, Default = "8")]
        public int segments = 8;
        [Param(ParamUnit.Metres, "one-ended: the rest length along the chain (> 0). Two-ended: must be 0 - the length is the bind's chord x (1 + slack)", Min = 0, Default = "0", Example = "wattle 0.2; pouch 0")]
        public float length;
        [Param(ParamUnit.Fraction, "two-ended: extra length over the bind's distance between the ends, so it hangs (>= 0.1: a spine bending or straightening must never pull it taut)", Min = 0.1f, Max = 2f, Default = "0.25")]
        public float slack = 0.25f;
        [Param(ParamUnit.Metres, "joint radius at the start (the skin later)", Default = "0.02")]
        public float rootRadius = 0.02f;
        [Param(ParamUnit.Metres, "joint radius at the end", Default = "0.01")]
        public float tipRadius = 0.01f;
        [Param(ParamUnit.Metres, "per-joint radii, start first (segments + 1 values); empty = rootRadius .. tipRadius linearly")]
        public float[] radii = new float[0];
        [Param(ParamUnit.Direction, "rest: the direction it leaves the start joint (one-ended) or bulges toward (two-ended), start joint frame, x mirrored by side", Default = "(0, -1, 0)")]
        public Vector3 direction = new Vector3(0f, -1f, 0f);
        [Param(ParamUnit.Degrees, "one-ended rest curl, spread over the interior joints, toward the direction frame's -Y (+Y = the joint's up made square to the direction; a vertical direction: the joint's back)", Min = -180, Max = 180, Default = "0")]
        public float curlDeg;
        [Param(ParamUnit.Hz, "stiffness: natural frequency of the pull toward the rest shape carried by the mother joints (0 = limp: it only hangs; a stiff bone: 20-40 - each sub-step's pull is capped at MaxPull of the way, so a long frame cannot overshoot)", Min = 0, Max = 40, Default = "1.5")]
        public float stiffnessHz = 1.5f;
        [Param(ParamUnit.Hz, "damping rate (1/s) of its velocity relative to the rest shape's own motion (a stiff bone: ~ 10 x stiffnessHz)", Min = 0, Max = 400, Default = "3")]
        public float damping = 3f;
        [Param(ParamUnit.Fraction, "share of gravity it feels (1 = hangs fully, 0 = weightless)", Min = 0, Max = 1, Default = "1")]
        public float gravity = 1f;
        [Param(ParamUnit.Degrees, "bend cone per interior chain joint (two-ended: raised to the rest arc's bend if that is sharper)", Min = 5, Max = 90, Default = "35")]
        public float maxBendDeg = 35f;
        [Param(ParamUnit.Metres, "keep the free joints this far outside the mother body's surface (a FlowBody's drawn section, else the joints' halfWidth x halfHeight ellipses; swept between joints); 0 = off. Attach the ends on or just under that surface", Min = 0, Default = "0")]
        public float collideRadius;
        [Param(ParamUnit.Fraction, "two-ended rest: the arc sheared along its chord by this x its height above the chord (toward the end for > 0, the start for < 0), then laid at equal steps - a swept fin's peak behind its base's middle, a keel's prow ahead. 0 = the circular arc. One-ended: must be 0 (curlDeg shapes it)", Min = -1, Max = 1, Default = "0", Example = "swept fin 0.3; keel prow -0.4")]
        public float sweep;
        [Param(ParamUnit.Flag, "two-ended: carry the rest shape on the current chord (start point -> end point; up between the two joints' ups; stretched along the chord to its length) instead of blending the copies carried by each end joint - a stiff arch across several joints of a flexing spine (a fin on the back) stays square to its base instead of swinging with each joint's rotation. Off = the blend. One-ended: must be off", Default = "off")]
        public bool carryOnChord;
        [Param(ParamUnit.Fraction, "in the air (the flight's mode not Ground, or a quad launch's crouch): stiffnessHz x this (blended in and out over AttachedChainRuntime.AirBlendSeconds x sqrt s) - a pouch limp on the ground, held in flight. 1 = off (stiffnessHz x airStiffness <= the cap)", Min = 0.05f, Max = 20f, Default = "1", Example = "vesper pouch 6, hump 2.25")]
        public float airStiffness = 1f;
        [Param(ParamUnit.Fraction, "in the air: damping x this (blended like airStiffness). 1 = off (damping x airDamping <= the cap)", Min = 0.05f, Max = 20f, Default = "1", Example = "vesper pouch 12, hump 4")]
        public float airDamping = 1f;
        // (opt-in, Vesper from the model 2026-10-28; the user: "it must be possible to hand place each of them") every chain
        // joint's rest place given outright, in place of the arc (slack, sweep) or the one-ended line (length, curl): the
        // segment lengths and the rest shape are those points' (carried by the end joints as before); the first point is the
        // start (at.joint / at.offset) and, two-ended, the last the end (endJoint / endOffset). Empty = off
        [Param(ParamUnit.Struct, "(opt-in) every chain joint's rest place, start first (segments + 1): a mother joint and an offset in its frame - the segment lengths and the rest shape come from them (slack, sweep, length and curl are then unused). The first must be at.joint / at.offset, a two-ended chain's last endJoint / endOffset. Empty = the arc / line")]
        public RestPoint[] restPoints = new RestPoint[0];
        public bool HasRestPoints => restPoints != null && restPoints.Length > 0;
        // (opt-in, Wingwalker 2026-10-29: the back fin and the throat's hanging skin, chains measured from the model) a skin
        [Param(ParamUnit.Flag, "(opt-in) a skin: a thin web from every chain joint to the body's surface under it (a SectionSpine's section at the chain's angle about the joint, webRootSink inside it), the free edge rounded over webThickness; skinned to the chain bones at the edge blended to the spine bones at the root; part body. Needs a SectionSpine body. Off = no mesh", Default = "off")]
        public bool web;
        [Param(ParamUnit.Metres, "web: its thickness (the free edge is rounded over it)", Min = 0, Default = "0.01", Example = "fin 0.012; hanging skin 0.008")]
        public float webThickness = 0.01f;
        [Param(ParamUnit.Metres, "web: how far inside the body's surface its root runs (no gap where the body bends)", Min = 0, Default = "0.02")]
        public float webRootSink = 0.02f;
        // (opt-in, Wingwalker 2026-10-29, the user: "the fin and the pouch must have the creature's shape") a wedge: the model's
        // fin is a narrow gable on the back and its throat skin a keel, wide where they leave the body
        [Param(ParamUnit.Metres, "web: per chain joint its full width at the root (segments + 1 values): the web tapers from it to webThickness at the edge (a wedge; the root then sinks a further half of its half width, so its corners stay inside a rounded body). Empty = webThickness throughout")]
        public float[] webWidths = new float[0];
        [Param(ParamUnit.Fraction, "web: no free chain joint comes nearer its web's root than this share of its rest height (the joint is pushed back out along the rest's direction after every sub-step): a limp hanging skin swinging up never folds its web through the body. 0 = off", Min = 0, Max = 1, Default = "0")]
        public float webMinHang;
        [Param(ParamUnit.Degrees, "web: no free chain joint swings further than this from its rest direction about its web's root (pulled back onto that cone after every sub-step, with webMinHang): a hanging skin under a sharply turning neck swung its first joints sideways past their neighbours and twisted its web over. 0 = off", Min = 0, Max = 89, Default = "0")]
        public float webMaxSwingDeg;
        // (opt-in, Wingwalker 2026-10-30, the user: "let the fin and skin flap smooth into the mesh ... so that it looks organic")
        [Param(ParamUnit.Metres, "web: a fillet this radius where the web meets the body - each side's flank turns down and out into the body's surface (BodySkirt: tangent to both, the normals turning into the body's), so there is no seam or step at the root; shrunk where the web stands lower than ~1.7x it (its ends). 0 = the straight wedge as before", Min = 0, Default = "0", Example = "fin 0.04; hanging skin 0.03")]
        public float webFillet;
        // (opt-in, Wingwalker 2026-10-30, the user: "the fin has some mesh structure that sticks out ... The mesh should be
        // wrapped over the fin and blend into the body, not have a structure like that") the body's own skin pulled up over the
        // chain: the SectionSpine loft raises its sections at the chain's angle to pass over every chain joint that stands out
        // of the body (a crest webWrapWidthDeg wide either side, its flanks falling off as (1 - d / width) ^ webWrapFalloff into
        // the body), the raised points skinned from the web's root bone to the chain bone - one continuous surface, no slab,
        // fillet or cap. This part then emits no mesh of its own (its root bones stay)
        [Param(ParamUnit.Flag, "web: drawn by the body - the SectionSpine loft pulls its own skin up over the chain (a crest at the chain's angle through every chain joint standing out of the body, flanks falling off into the body over webWrapWidthDeg), skinned root bone -> chain bone; this part emits no mesh. Off = the web's own slab (as before)", Default = "off", Example = "wingwalker fin, pouch, keel")]
        public bool webWrap;
        [Param(ParamUnit.Degrees, "web (webWrap): the crest's half width round the body's section, degrees from the chain's angle (a section sample is 180 / (sectionAngles - 1))", Min = 1, Max = 60, Default = "12", Example = "wingwalker 12")]
        public float webWrapWidthDeg = 12f;
        [Param(ParamUnit.Fraction, "web (webWrap): the crest's flank profile, (1 - d / width) ^ this of the chain's height over the body: 1 = straight flanks, 2 = flanks curving into the body (a membrane under the skin)", Min = 0.5f, Max = 4f, Default = "2", Example = "wingwalker 2")]
        public float webWrapFalloff = 2f;
        // (a stiff chain - the fin, the keel bone, lagging < 1 cm - reads best skinned exactly as the loft under it: its crest's
        // skin blended from the root bone to the chain bone met the loft's two-joint skin along the flanks, and the mismatch
        // turned the keel's broad low crest inside out in tight bends and in flight)
        [Param(ParamUnit.Fraction, "web (webWrap): how far the crest follows the chain: its points skinned root bone -> chain bone by this x their share of the crest (1 = the crest tip on the chain bone: a swinging throat skin); 0 = skinned exactly as the body loft under it (a stiff fin or keel: no seam in the skin at all)", Min = 0, Max = 1, Default = "1", Example = "wingwalker pouch 1, fin / keel 0")]
        public float webWrapFollow = 1f;
        // (opt-in, Wingwalker 2026-10-29) each chain joint's rest carried by its own mother joint: with a web, whose root rides
        // that joint, the chain and the web's root move together. Its lengths follow the carried points: the rest lengths came
        // from the straightened bind, and on the stance's curved back the fin's chain was ~3 cm too short - pulled taut, its
        // peak pressed into the back
        [Param(ParamUnit.Flag, "(opt-in, with restPoints) each chain joint's rest carried by its own mother joint (restPoints[k].joint and offset; the offset turned as the spine turns at the point - the two joints around it blended, as the body loft is), not by the start / end blend or the chord: the rest is exactly the points on the spine as it stands (a web's root rides the same joints), and the segment lengths follow those points (the base stretches with the back - a bind straightened from a curved stance would otherwise pull it taut). Off = as before", Default = "off")]
        public bool carryPerPoint;

        public const int MinSegments = 2, MaxSegments = 24;
        public const float MinSlack = 0.1f, MaxSlack = 2f, MaxSweep = 1f, MaxStiffnessHz = 40f, MaxDamping = 400f;
        public int Segments => Mathf.Clamp(segments, MinSegments, MaxSegments);
        public int JointCount => Segments + 1;
        public bool TwoEnded => endJoint >= 0;
        public int Side => at.side < 0 ? -1 : at.side > 0 ? 1 : 0;

        // (web) a root bone per chain joint after the chain's: the web's root, carried as the body loft is there
        public bool HasRootBones => web && carryPerPoint && HasRestPoints;
        public override int BoneCount(in SpeciesCtx c) => HasRootBones ? 2 * JointCount : JointCount;
        public override int MeshOrder => 100;   // a new type: after every shipped vertex (it emits none without `web`)

        public override string Validate(in SpeciesCtx c)
        {
            if (c.Soft) return $"{id}: an AttachedChain hangs on a spine body's joints";
            if (at.joint < 0 || at.joint >= c.Joints) return $"{id}: start joint {at.joint} outside 0..{c.Joints - 1}";
            if (endJoint < -1 || endJoint >= c.Joints) return $"{id}: endJoint {endJoint} outside -1 (free end) .. {c.Joints - 1}";
            if (segments < MinSegments || segments > MaxSegments) return $"{id}: segments must be {MinSegments}..{MaxSegments}";
            if (TwoEnded)
            {
                if (endJoint == at.joint && (endOffset - at.offset).sqrMagnitude < 1e-8f) return $"{id}: both ends at the same point";
                if (length != 0f) return $"{id}: a two-ended chain's length is the bind's chord x (1 + slack): length must be 0";
                if (!(slack >= MinSlack) || slack > MaxSlack) return $"{id}: slack must be {MinSlack}..{MaxSlack} (less is pulled taut by a bending spine)";
            }
            else if (!(length > 0f)) return $"{id}: a one-ended chain needs length > 0";
            if (!(Mathf.Abs(sweep) <= MaxSweep)) return $"{id}: sweep must be -{MaxSweep}..{MaxSweep}";
            if (!TwoEnded && sweep != 0f) return $"{id}: sweep shapes a two-ended rest only (one-ended: curlDeg); must be 0";
            if (!TwoEnded && carryOnChord) return $"{id}: carryOnChord carries a two-ended rest only; must be off";
            if (carryPerPoint && !HasRestPoints) return $"{id}: carryPerPoint carries restPoints: give them";
            if (carryPerPoint && carryOnChord) return $"{id}: carryPerPoint or carryOnChord, not both";
            if (!(rootRadius > 0f) || tipRadius < 0f) return $"{id}: rootRadius > 0, tipRadius >= 0";
            if (radii != null && radii.Length != 0)
            {
                if (radii.Length != JointCount) return $"{id}: radii needs segments + 1 = {JointCount} values (or none)";
                for (int i = 0; i < radii.Length; i++) if (!(radii[i] >= 0f)) return $"{id}: radii[{i}] must be >= 0";
            }
            if (direction.sqrMagnitude < 1e-8f) return $"{id}: direction is zero";
            if (stiffnessHz < 0f || stiffnessHz > MaxStiffnessHz) return $"{id}: stiffnessHz must be 0..{MaxStiffnessHz}";
            if (damping < 0f || damping > MaxDamping) return $"{id}: damping must be 0..{MaxDamping}";
            if (!(airStiffness > 0f) || !(airDamping > 0f)) return $"{id}: airStiffness and airDamping must be > 0 (1 = off)";
            if (stiffnessHz * airStiffness > MaxStiffnessHz) return $"{id}: stiffnessHz x airStiffness must be <= {MaxStiffnessHz}";
            if (damping * airDamping > MaxDamping) return $"{id}: damping x airDamping must be <= {MaxDamping}";
            if (gravity < 0f || gravity > 1f) return $"{id}: gravity must be 0..1";
            if (maxBendDeg < 5f || maxBendDeg > 90f) return $"{id}: maxBendDeg must be 5..90";
            if (collideRadius < 0f) return $"{id}: collideRadius must be >= 0";
            if (web)
            {
                bool body = false;
                for (int i = 0; i < c.Parts.Count; i++) if (c.Parts[i] is SectionSpine) body = true;
                if (!body) return $"{id}: web needs a SectionSpine body (its sections are where the web's root runs)";
                if (!carryPerPoint || !HasRestPoints) return $"{id}: web needs carryPerPoint and restPoints (its root bones ride the measured points' joints)";
                if (!(webThickness > 0f)) return $"{id}: webThickness must be > 0";
                if (!(webRootSink >= 0f)) return $"{id}: webRootSink must be >= 0";
                if (webWidths != null && webWidths.Length != 0)
                {
                    if (webWidths.Length != JointCount) return $"{id}: webWidths needs segments + 1 = {JointCount} values (or none)";
                    for (int i = 0; i < webWidths.Length; i++) if (!(webWidths[i] >= 0f)) return $"{id}: webWidths[{i}] must be >= 0";
                }
                if (webMinHang < 0f || webMinHang > 1f) return $"{id}: webMinHang must be 0..1";
                if (webMaxSwingDeg < 0f || webMaxSwingDeg > 89f) return $"{id}: webMaxSwingDeg must be 0..89";
                if (!(webFillet >= 0f)) return $"{id}: webFillet must be >= 0";
                if (webWrap && !(webWrapWidthDeg >= 1f && webWrapWidthDeg <= 60f)) return $"{id}: webWrapWidthDeg must be 1..60";
                if (webWrap && !(webWrapFalloff >= 0.5f && webWrapFalloff <= 4f)) return $"{id}: webWrapFalloff must be 0.5..4";
                if (webWrap && !(webWrapFollow >= 0f && webWrapFollow <= 1f)) return $"{id}: webWrapFollow must be 0..1";
            }
            else if (webWrap) return $"{id}: webWrap draws the web: needs web";
            if (HasRestPoints)
            {
                if (restPoints.Length != JointCount) return $"{id}: restPoints needs segments + 1 = {JointCount} points (or none)";
                for (int i = 0; i < restPoints.Length; i++)
                    if (restPoints[i].joint < 0 || restPoints[i].joint >= c.Joints) return $"{id}: restPoints[{i}]: joint {restPoints[i].joint} outside 0..{c.Joints - 1}";
                if (restPoints[0].joint != at.joint || (restPoints[0].offset - at.offset).sqrMagnitude > 1e-10f) return $"{id}: restPoints[0] must be the start (at.joint, at.offset)";
                if (TwoEnded && (restPoints[JointCount - 1].joint != endJoint || (restPoints[JointCount - 1].offset - endOffset).sqrMagnitude > 1e-10f))
                    return $"{id}: the last restPoint must be the end (endJoint, endOffset)";
            }
            return null;
        }

        // joint k's radius at scale 1
        public float JointRadius(int k)
        {
            if (radii != null && radii.Length == JointCount) return radii[Mathf.Clamp(k, 0, JointCount - 1)];
            return Mathf.Lerp(rootRadius, tipRadius, k / (float)Segments);
        }

        protected override void CopyArrays()
        {
            radii = radii != null ? (float[])radii.Clone() : new float[0];
            restPoints = restPoints != null ? (RestPoint[])restPoints.Clone() : new RestPoint[0];
            webWidths = webWidths != null ? (float[])webWidths.Clone() : new float[0];
        }

        // ------------------------------------------------------------ rest geometry (once per species)

        // test hooks (RED proofs): the rest from each individual's spawn pose (the old way); the keep-out on the joints'
        // ellipses even on a FlowBody
        // ... and (per-joint spacing) the keep-out's stations laid at joint x the body's spacing, the spacing-unaware arc
        internal static bool SpawnRestForTest, EllipseKeepOutForTest, UniformArcForTest;

        // The rest at scale 1: chain joints relative to the start / end joint (its frame), the end's carry weight, the
        // segment length, the rest bend and the cone; the body surface table for the keep-out (null when off).
        internal sealed class RestGeo
        {
            public Vector3[] restA, restB;
            public Vector3[] restC;   // two-ended: the rest in the bind's chord frame (start point origin, +Z to the end point), scale 1
            public float chordD;      // two-ended: the bind's chord (scale 1)
            public float[] wB;
            public float seg, restBendDeg, coneDeg;
            public float[] segs;      // (opt-in) restPoints: each segment's length (scale 1); null = every one seg
            public float[] surface;   // [station * SurfaceBins + bin], radius in the section plane (m, scale 1)
            public int stations;
            public Vector3[] bindJ;   // the bind's spine joints and rotations (scale 1): the web's root bones are laid from them
            public Quaternion[] bindR;
        }

        public const int StationsPerSegment = 4, SurfaceBins = 96;

        [NonSerialized] RestGeo geo;
        [NonSerialized] CreatureSpecies geoFor;
        [NonSerialized] int geoKey;
        [ThreadStatic] static bool buildingRest;

        int GeoKey()
        {
            unchecked
            {
                int h = 17;
                h = h * 31 + at.joint; h = h * 31 + Side; h = h * 31 + at.offset.GetHashCode(); h = h * 31 + endJoint; h = h * 31 + endOffset.GetHashCode();
                h = h * 31 + segments; h = h * 31 + length.GetHashCode(); h = h * 31 + slack.GetHashCode(); h = h * 31 + direction.GetHashCode();
                h = h * 31 + curlDeg.GetHashCode(); h = h * 31 + maxBendDeg.GetHashCode(); h = h * 31 + (collideRadius > 0f ? 1 : 0);
                h = h * 31 + (EllipseKeepOutForTest ? 1 : 0);
                h = h * 31 + sweep.GetHashCode(); h = h * 31 + (UniformArcForTest ? 1 : 0);
                if (HasRestPoints) for (int i = 0; i < restPoints.Length; i++) { h = h * 31 + restPoints[i].joint; h = h * 31 + restPoints[i].offset.GetHashCode(); }
                return h;
            }
        }

        // The species' rest (cached by species and part data), from the bind's rest sim.
        internal RestGeo Geometry(CreatureSpecies sp)
        {
            int key = GeoKey();
            if (geo != null && geoFor == sp && geoKey == key) return geo;
            PartMeshEmitter m;
            buildingRest = true;   // the bind rest sim's own AttachedChain runtimes are not needed (and would recurse)
            try { m = PartMeshEmitter.ForBind(sp); }
            finally { buildingRest = false; }
            RestGeo g = BuildGeo(sp, m.Rest.Joints, m.Rest.Rotations, 1f);
            geo = g; geoFor = sp; geoKey = key;
            return g;
        }

        internal RestGeo BuildGeo(CreatureSpecies sp, Vector3[] J, Quaternion[] R, float scale)
        {
            int n = JointCount, side = Side == 0 ? 1 : Side;
            var g = new RestGeo { restA = new Vector3[n], restB = new Vector3[n], wB = new float[n], bindJ = (Vector3[])J.Clone(), bindR = (Quaternion[])R.Clone() };
            Vector3 offA = at.offset; offA.x *= side;
            Vector3 d = direction; d.x *= side;
            d = PartMeshEmitter.Unit(d, Vector3.down);
            int ja = at.joint;
            Quaternion RA = R[ja], ia = Quaternion.Inverse(RA);
            if (HasRestPoints && restPoints.Length == n)
            {
                PointsRest(g, J, R, scale, side);
                g.coneDeg = Mathf.Min(170f, Mathf.Max(maxBendDeg, g.restBendDeg * 1.1f + 0.5f));
                if (collideRadius > 0f) BuildSurface(sp, J.Length, g);
                return g;
            }
            if (!TwoEnded)
            {
                g.seg = length / (n - 1);
                Vector3 up = Vector3.up - d * Vector3.Dot(Vector3.up, d);
                if (up.sqrMagnitude < 1e-6f) up = Vector3.back - d * Vector3.Dot(Vector3.back, d);
                Quaternion f = Quaternion.LookRotation(d, up.normalized);
                float per = n > 2 ? curlDeg / (n - 2) : 0f;
                g.restBendDeg = Mathf.Abs(per);
                Vector3 q = offA;
                for (int k = 0; k < n; k++)
                {
                    g.restA[k] = q;
                    float a = per * k * Mathf.Deg2Rad;
                    q += f * new Vector3(0f, -Mathf.Sin(a), Mathf.Cos(a)) * g.seg;
                }
            }
            else
            {
                int jb = endJoint;
                Vector3 offB = endOffset; offB.x *= side;
                Quaternion RB = R[jb], ib = Quaternion.Inverse(RB);
                Vector3 A = J[ja] + RA * (offA * scale), B = J[jb] + RB * (offB * scale);
                Vector3 chord = B - A;
                float D = chord.magnitude;
                Vector3 e = D > 1e-7f ? chord / D : RA * Vector3.forward;
                float L = D * (1f + Mathf.Max(MinSlack, slack));
                g.seg = L / (n - 1) / scale;
                Vector3 u = RA * d;
                u -= e * Vector3.Dot(u, e);
                if (u.sqrMagnitude < 1e-8f) { u = RA * Vector3.down; u -= e * Vector3.Dot(u, e); }
                if (u.sqrMagnitude < 1e-8f) { u = RA * Vector3.right; u -= e * Vector3.Dot(u, e); }
                u.Normalize();
                if (sweep != 0f) SweptArc(g, J[ja], ia, J[jb], ib, A, B, e, u, D, L, n, scale);   // (0: the circular arc below, unchanged)
                else
                {
                    // the arc of length L on the chord D: sin(x) / x = D / L, x = half the arc's angle (bisection on 0..pi)
                    float ratio = D / L, lo = 1e-6f, hi = Mathf.PI - 1e-6f;
                    for (int it = 0; it < 60; it++) { float mid = 0.5f * (lo + hi); if (Mathf.Sin(mid) / mid > ratio) lo = mid; else hi = mid; }
                    float half = 0.5f * (lo + hi), theta = 2f * half, Rr = L / theta;
                    Vector3 centre = 0.5f * (A + B) - u * (Rr * Mathf.Cos(half));
                    for (int k = 0; k < n; k++)
                    {
                        float phi = -half + theta * k / (n - 1);
                        Vector3 w = k == 0 ? A : k == n - 1 ? B : centre + Rr * (Mathf.Sin(phi) * e + Mathf.Cos(phi) * u);
                        g.restA[k] = ia * (w - J[ja]) / scale;
                        g.restB[k] = ib * (w - J[jb]) / scale;
                        g.wB[k] = k / (float)(n - 1);
                    }
                    g.restBendDeg = theta * Mathf.Rad2Deg / (n - 1);
                }
                // the rest on the bind's chord (carryOnChord)
                g.restC = new Vector3[n];
                g.chordD = D / scale;
                Quaternion F = ChordFrame(A, B, RA, RB, out _), iF = Quaternion.Inverse(F);
                for (int k = 0; k < n; k++) g.restC[k] = iF * (J[ja] + RA * (g.restA[k] * scale) - A) / scale;
            }
            g.coneDeg = Mathf.Min(170f, Mathf.Max(maxBendDeg, g.restBendDeg * 1.1f + 0.5f));
            if (collideRadius > 0f) BuildSurface(sp, J.Length, g);
            return g;
        }

        // (opt-in) the rest from restPoints: each joint where its point is in the bind, carried by the start joint (and,
        // two-ended, the end joint: blended by the joint's place in the chain, as the arc's), the segments their own lengths.
        void PointsRest(RestGeo g, Vector3[] J, Quaternion[] R, float scale, int side)
        {
            int n = JointCount, ja = at.joint;
            Quaternion ia = Quaternion.Inverse(R[ja]);
            var w = new Vector3[n];
            for (int k = 0; k < n; k++)
            {
                int jk = Mathf.Clamp(restPoints[k].joint, 0, J.Length - 1);
                Vector3 o = restPoints[k].offset; o.x *= side;
                w[k] = J[jk] + R[jk] * (o * scale);
            }
            g.segs = new float[n - 1];
            double total = 0.0;
            for (int k = 0; k < n - 1; k++) { g.segs[k] = Mathf.Max(1e-5f, (w[k + 1] - w[k]).magnitude / scale); total += g.segs[k]; }
            g.seg = (float)(total / (n - 1));
            float bend = 0f;
            for (int k = 1; k < n - 1; k++) bend = Mathf.Max(bend, Vector3.Angle(w[k] - w[k - 1], w[k + 1] - w[k]));
            g.restBendDeg = bend;
            if (!TwoEnded)
            {
                for (int k = 0; k < n; k++) g.restA[k] = ia * (w[k] - J[ja]) / scale;
                return;
            }
            int jb = endJoint;
            Quaternion ib = Quaternion.Inverse(R[jb]);
            for (int k = 0; k < n; k++)
            {
                g.restA[k] = ia * (w[k] - J[ja]) / scale;
                g.restB[k] = ib * (w[k] - J[jb]) / scale;
                g.wB[k] = k / (float)(n - 1);
            }
            Vector3 offA = at.offset; offA.x *= side;
            Vector3 offB = endOffset; offB.x *= side;
            Vector3 A = J[ja] + R[ja] * (offA * scale), B = J[jb] + R[jb] * (offB * scale);
            g.restC = new Vector3[n];
            Quaternion F = ChordFrame(A, B, R[ja], R[jb], out float D), iF = Quaternion.Inverse(F);
            g.chordD = D / scale;
            for (int k = 0; k < n; k++) g.restC[k] = iF * (w[k] - A) / scale;
        }

        // The chord frame: +Z from the start point a to the end point b, +Y the two joints' ups (summed) made square to it
        // (degenerate: the start joint's back); the chord's length.
        internal static Quaternion ChordFrame(Vector3 a, Vector3 b, Quaternion ra, Quaternion rb, out float length)
        {
            Vector3 c = b - a;
            length = c.magnitude;
            Vector3 e = length > 1e-7f ? c / length : ra * Vector3.forward;
            Vector3 up = ra * Vector3.up + rb * Vector3.up;
            up -= e * Vector3.Dot(up, e);
            if (up.sqrMagnitude < 1e-8f) { up = ra * Vector3.back; up -= e * Vector3.Dot(up, e); }
            return Quaternion.LookRotation(e, up.normalized);
        }

        // The swept two-ended rest: the circular arc of half-angle `half` on the chord (A -> B, bulging along u), each point
        // moved along the chord by sweep x its height above it, its half-angle bisected so the swept curve is L long (a
        // fine polyline, kSweepSamples), then n joints laid at equal steps along it (the ends exactly A and B). The rest
        // bend: the sharpest turn between the laid segments.
        const int kSweepSamples = 256;

        void SweptArc(RestGeo g, Vector3 JA, Quaternion ia, Vector3 JB, Quaternion ib, Vector3 A, Vector3 B, Vector3 e, Vector3 u,
                      float D, float L, int n, float scale)
        {
            const int M = kSweepSamples;
            var pts = new Vector3[M + 1];
            var arc = new float[M + 1];
            Vector3 mid = 0.5f * (A + B);
            float Curve(float half)
            {
                float R = 0.5f * D / Mathf.Sin(half), c = R * Mathf.Cos(half);
                float len = 0f;
                for (int i = 0; i <= M; i++)
                {
                    float phi = -half + 2f * half * i / M;
                    float h = R * Mathf.Cos(phi) - c;
                    pts[i] = i == 0 ? A : i == M ? B : mid + e * (R * Mathf.Sin(phi) + sweep * h) + u * h;
                    if (i > 0) len += (pts[i] - pts[i - 1]).magnitude;
                    arc[i] = len;
                }
                return len;
            }
            float lo = 1e-4f, hi = Mathf.PI - 1e-3f;
            for (int it = 0; it < 60; it++) { float m = 0.5f * (lo + hi); if (Curve(m) < L) lo = m; else hi = m; }
            float total = Curve(0.5f * (lo + hi));
            var w = new Vector3[n];
            int j = 0;
            for (int k = 0; k < n; k++)
            {
                if (k == 0) { w[k] = A; continue; }
                if (k == n - 1) { w[k] = B; continue; }
                float want = total * k / (n - 1);
                while (j < M - 1 && arc[j + 1] < want) j++;
                float span = arc[j + 1] - arc[j];
                w[k] = Vector3.Lerp(pts[j], pts[j + 1], span > 1e-9f ? (want - arc[j]) / span : 0f);
            }
            float bend = 0f;
            for (int k = 0; k < n; k++)
            {
                g.restA[k] = ia * (w[k] - JA) / scale;
                g.restB[k] = ib * (w[k] - JB) / scale;
                g.wB[k] = k / (float)(n - 1);
                if (k > 0 && k < n - 1) bend = Mathf.Max(bend, Vector3.Angle(w[k] - w[k - 1], w[k + 1] - w[k]));
            }
            g.restBendDeg = bend;
        }

        // The mother body's surface at every station (4 per segment), in polar bins of the section plane: the largest
        // radius the section reaches within each bin (and across each bin a section edge spans), scale 1.
        void BuildSurface(CreatureSpecies sp, int mj, RestGeo g)
        {
            FlowBody body = null;
            if (!EllipseKeepOutForTest)
                foreach (CreaturePart q in KitView.Parts(sp)) if (q is FlowBody f) { body = f; break; }
            const int K = StationsPerSegment, B = SurfaceBins, kSamples = 512;
            int st = (mj - 1) * K + 1;
            g.stations = st;
            g.surface = new float[st * B];
            for (int s = 0; s < st; s++)
            {
                float place = s / (float)K;
                int j0 = Mathf.Min((int)place, mj - 1), j1 = Mathf.Min(j0 + 1, mj - 1);
                float t = place - j0;
                float hw = Mathf.Lerp(sp.joints[j0].halfWidth, sp.joints[j1].halfWidth, t), hh = Mathf.Lerp(sp.joints[j0].halfHeight, sp.joints[j1].halfHeight, t);
                float u = body != null ? (UniformArcForTest ? body.FrontRingU + body.Spacing * place / body.BodyLength : body.UAtJoint(place)) : 0f;
                Vector2 Sample(float phi)
                {
                    if (body != null) { Vector3 o = body.Section3(u, phi); return new Vector2(o.x, o.y); }
                    return new Vector2(hw * Mathf.Cos(phi), hh * Mathf.Sin(phi));
                }
                Vector2 p0 = Sample(-Mathf.PI);
                for (int i = 1; i <= kSamples; i++)
                {
                    Vector2 p1 = Sample(-Mathf.PI + 2f * Mathf.PI * i / kSamples);
                    int b0 = Bin(p0), b1 = Bin(p1);
                    float r = Mathf.Max(p0.magnitude, p1.magnitude);
                    // every bin from b0 to b1 the shorter way round
                    int span = ((b1 - b0) % B + B) % B, dir = 1;
                    if (span > B / 2) { span = B - span; dir = -1; }
                    for (int k = 0; k <= span; k++)
                    {
                        int b = ((b0 + dir * k) % B + B) % B;
                        if (r > g.surface[s * B + b]) g.surface[s * B + b] = r;
                    }
                    p0 = p1;
                }
            }
        }

        public static int Bin(Vector2 p) => Bin(Mathf.Atan2(p.y, p.x));
        public static int Bin(float theta)
        {
            int b = (int)((theta + Mathf.PI) / (2f * Mathf.PI) * SurfaceBins);
            return b < 0 ? 0 : b >= SurfaceBins ? SurfaceBins - 1 : b;
        }

        // ------------------------------------------------------------ the web (opt-in skin)

        public const int WebSideRows = 3, WebEdgeSegments = 6;
        public const int WebProfile = 2 * WebSideRows + WebEdgeSegments + 1;   // points round one cross-section

        // The web in the bind: per chain joint k a closed cross-section from the root R (the body's section under the chain
        // joint E, webRootSink inside) up to E - WebSideRows rows up each flat side (skin: the root rigid to its root bone -
        // carried as the body loft is there - the rows blended from it to the chain bone by the height; the two bones turn
        // alike, so a cross-section only shears), the free edge a half circle of webThickness / 2 ending at E (rigid to the chain bone) -
        // stitched along the chain and capped at both ends. Its plane holds R -> E and the lateral (R straight under E in the
        // mother joint's frame).
        public override void EmitMesh(PartMeshEmitter m, in PartCtx c)
        {
            if (!web || webWrap || m.Rest == null) return;   // webWrap: the body's loft draws it (SectionSpine.WrapChains)
            SectionSpine body = null;
            foreach (CreaturePart q in KitView.Parts(c.Species)) if (q is SectionSpine s) { body = s; break; }
            if (body == null) return;
            int n = JointCount, first = c.Species.Layout.Start(c.Index), nj = Mathf.Min(body.jointCount, m.Rest.Joints.Length);
            Matrix4x4[] B = m.Bones;
            if (B == null || first + 2 * n > B.Length || !HasRootBones) return;
            var E = new Vector3[n];
            var R = new Vector3[n];
            var jk = new int[n];
            var dors = new float[n];
            for (int k = 0; k < n; k++)
            {
                E[k] = B[first + k].GetColumn(3);
                int j = HasRestPoints && restPoints.Length == n ? Mathf.Clamp(restPoints[k].joint, 0, nj - 1) : NearestJoint(B, nj, E[k]);
                jk[k] = j;
                Quaternion q = B[j].rotation;
                Vector3 oj = B[j].GetColumn(3);
                Vector3 o = Quaternion.Inverse(q) * (E[k] - oj);
                R[k] = oj + q * WebRoot(body, j, o, webRootSink + 0.25f * WebWidth(k), out dors[k]);
            }
            Vector4 Skin(int k, float w) => PartMeshEmitter.Blend(first + n + k, first + k, w);
            var arc = new float[n];
            for (int k = 1; k < n; k++) arc[k] = arc[k - 1] + (E[k] - E[k - 1]).magnitude;
            float half = 0.5f * webThickness;
            bool fillet = webFillet > 0f;
            int P = fillet ? WebFilletProfile : WebProfile;
            var pts = new Vector3[P]; var nrm = new Vector3[P]; var wc = new float[P];
            var capW = new float[n * P];   // (fillet) each profile point's chain weight, for the caps
            int firstV = m.VertexCount;
            for (int k = 0; k < n; k++)
            {
                Vector3 t = PartMeshEmitter.Unit(E[Mathf.Min(n - 1, k + 1)] - E[Mathf.Max(0, k - 1)], B[jk[k]].rotation * Vector3.forward);
                // the cross-section stands from its root straight to its edge (not square to the chain: where the edge falls
                // steeply - the fin's rear edge - sections square to it leaned into each other and folded the web in the bind)
                Vector3 hv = E[k] - R[k];
                float H = hv.magnitude;
                Vector3 hu = H > 1e-7f ? hv / H : B[jk[k]].rotation * (dors[k] >= 0f ? Vector3.up : Vector3.down);
                Vector3 l = PartMeshEmitter.Unit(Vector3.Cross(hu, t), B[jk[k]].rotation * Vector3.right);
                if (fillet) ProfileFillet(body, m.Rest.Joints, m.Rest.Rotations, R[k], hu, l, Mathf.Max(H - half, 0.5f * half), half, Mathf.Max(half, 0.5f * WebWidth(k)), webFillet, pts, nrm, wc);
                else Profile(R[k], hu, l, Mathf.Max(H - half, 0.5f * half), half, Mathf.Max(half, 0.5f * WebWidth(k)), pts, nrm, wc);
                for (int i = 0; i < P; i++)
                {
                    m.Vertex(pts[i], nrm[i], arc[k], (float)i / P, PartMeshEmitter.PartBody, dors[k], Skin(k, wc[i]));
                    capW[k * P + i] = wc[i];
                }
            }
            // the caps (their own vertices: flat, along the chain)
            int capV = m.VertexCount;
            for (int e = 0; e < 2; e++)
            {
                int k = e == 0 ? 0 : n - 1;
                Vector3 t = PartMeshEmitter.Unit(E[Mathf.Min(n - 1, k + 1)] - E[Mathf.Max(0, k - 1)], Vector3.forward) * (e == 0 ? -1f : 1f);
                Vector3 centre = Vector3.zero;
                for (int i = 0; i < P; i++) centre += m.Position(firstV + k * P + i);
                centre /= P;
                m.Vertex(centre, t, arc[k], 0.5f, PartMeshEmitter.PartBody, dors[k], Skin(k, 0.5f));
                for (int i = 0; i < P; i++)
                {
                    float w = fillet ? capW[k * P + i] : i < WebSideRows ? (float)i / WebSideRows : i >= P - WebSideRows ? (float)(P - 1 - i) / WebSideRows : 1f;
                    m.Vertex(m.Position(firstV + k * P + i), t, arc[k], (float)i / P, PartMeshEmitter.PartBody, dors[k], Skin(k, w));
                }
            }
            // the sides: each profile runs counter-clockwise seen from along the chain (l x hu = the tangent), so these face out
            for (int k = 0; k + 1 < n; k++)
                for (int i = 0; i < P; i++)
                {
                    int a0 = firstV + k * P + i, a1 = firstV + k * P + (i + 1) % P, b0 = a0 + P, b1 = a1 + P;
                    m.Tri(a0, a1, b0, false);
                    m.Tri(a1, b1, b0, false);
                }
            for (int e = 0; e < 2; e++)
            {
                int cv = capV + e * (P + 1);
                for (int i = 0; i < P; i++) m.Tri(cv, cv + 1 + i, cv + 1 + (i + 1) % P, e == 0);
            }
        }

        // chain joint k's full root width (scale 1)
        public float WebWidth(int k) => webWidths != null && webWidths.Length == JointCount ? webWidths[Mathf.Clamp(k, 0, JointCount - 1)] : webThickness;

        static int NearestJoint(Matrix4x4[] B, int nj, Vector3 p)
        {
            int best = 0; float bd = float.MaxValue;
            for (int j = 0; j < nj; j++) { float d = ((Vector3)B[j].GetColumn(3) - p).sqrMagnitude; if (d < bd) { bd = d; best = j; } }
            return best;
        }

        // The web's root for a chain point o in spine joint j's frame: the body's section under it - at the chain's angle about
        // the section centre, the radius and centre height interpolated toward the neighbouring joint by o.z (forward = toward
        // joint j - 1) - moved `sink` inside; and the cosine of that angle (+1 dorsal .. -1 ventral) for the shading.
        internal static Vector3 WebRoot(SectionSpine body, int j, Vector3 o, float sink, out float dorsal)
        {
            int A = body.sectionAngles, nj = body.jointCount;
            int jn = Mathf.Clamp(o.z > 0f ? j - 1 : j + 1, 0, nj - 1);
            float f = jn == j ? 0f : Mathf.Clamp01(Mathf.Abs(o.z) / Mathf.Max(1e-5f, body.segmentLengths[Mathf.Min(j, jn)]));
            float cy = Mathf.Lerp(body.sectionCentreY[j], body.sectionCentreY[jn], f);
            float side = o.x < 0f ? -1f : 1f;
            float th = Mathf.Atan2(Mathf.Abs(o.x), o.y - cy);   // 0 = up .. pi = down
            float x = th / Mathf.PI * (A - 1);
            int i0 = Mathf.Clamp((int)x, 0, A - 2);
            float fi = Mathf.Clamp01(x - i0);
            float r0 = Mathf.Lerp(body.sectionRadii[j * A + i0], body.sectionRadii[j * A + i0 + 1], fi);
            float r1 = Mathf.Lerp(body.sectionRadii[jn * A + i0], body.sectionRadii[jn * A + i0 + 1], fi);
            float r = Mathf.Max(PartMeshEmitter.MinRadius, Mathf.Lerp(r0, r1, f) - sink);
            dorsal = Mathf.Cos(th);
            return new Vector3(side * r * Mathf.Sin(th), cy + r * dorsal, o.z);
        }

        // One cross-section of the web: from the root at +l x rootHalf up the +l side in rows (tapering to `half`), the rounded
        // edge (centre `top` up hu from the root, radius `half`), down the -l side to the root (the root's two corners close the
        // bottom, inside the body: their normals halfway); per point its normal and chain weight.
        static void Profile(Vector3 root, Vector3 hu, Vector3 l, float top, float half, float rootHalf, Vector3[] pts, Vector3[] nrm, float[] wc)
        {
            int k = 0;
            Vector3 side = (l * top + hu * (rootHalf - half)).normalized;   // the +l flank's outward normal
            Vector3 sideL = (-l * top + hu * (rootHalf - half)).normalized;
            for (int r = 0; r < WebSideRows; r++, k++)
            {
                float f = (float)r / WebSideRows;
                pts[k] = root + hu * (f * top) + l * Mathf.Lerp(rootHalf, half, f); nrm[k] = r == 0 ? (side - hu).normalized : side; wc[k] = f;
            }
            for (int a = 0; a <= WebEdgeSegments; a++, k++)
            {
                float al = Mathf.PI * a / WebEdgeSegments;
                Vector3 d = l * Mathf.Cos(al) + hu * Mathf.Sin(al);
                pts[k] = root + hu * top + d * half; nrm[k] = d; wc[k] = 1f;
            }
            for (int r = WebSideRows - 1; r >= 0; r--, k++)
            {
                float f = (float)r / WebSideRows;
                pts[k] = root + hu * (f * top) - l * Mathf.Lerp(rootHalf, half, f); nrm[k] = r == 0 ? (sideL - hu).normalized : sideL; wc[k] = f;
            }
        }

        // (webFillet) per side: the root corner, the fillet from its foot on the body up to the flank, the flank's rows
        public const int WebFilletRows = 4;
        public const int WebFilletProfile = 2 * (1 + WebFilletRows + WebSideRows) + WebEdgeSegments + 1;

        // Profile with a fillet (webFillet > 0): as Profile, but each flank, from the body's surface (found on the posed sections
        // above the root) up to `fillet` over it, turns down and out into a skirt that lands tangentially on the surface `fillet`
        // past the flank (BodySkirt); the root corners stay inside. The fillet shrinks to 0.6 x the web's height over the surface.
        static void ProfileFillet(SectionSpine body, Vector3[] J, Quaternion[] Q, Vector3 root, Vector3 hu, Vector3 l, float top, float half,
                                  float rootHalf, float fillet, Vector3[] pts, Vector3[] nrm, float[] wc)
        {
            const float kSink = 0.002f;
            // the body's surface above the root, on the web's midline: its height up hu
            Vector3 rs = root;
            for (int it = 0; it < 3; it++) { float h = body.SurfaceExcess(J, Q, 1f, rs, out Vector3 ow); rs += ow * (-kSink - h); }
            // (the surface held under 0.8 of the edge and the fillet inside 0.6 of what shows, never under a sliver of it: every
            // row stays distinct where the web ends on the body - no zero-area triangle)
            float hs = Mathf.Clamp(Vector3.Dot(rs - root, hu), 0f, 0.8f * top);
            float F = Mathf.Max(Mathf.Min(fillet, 0.6f * (top - hs)), Mathf.Min(0.002f, 0.3f * (top - hs)));
            float HalfAt(float h) => Mathf.Lerp(rootHalf, half, Mathf.Clamp01(h / Mathf.Max(1e-6f, top)));
            float ha = Mathf.Min(hs + F, top);       // the fillet's top on the flank
            int k = 0;
            int ns = 1 + WebFilletRows + WebSideRows;
            for (int sd = 0; sd < 2; sd++)
            {
                float sg = sd == 0 ? 1f : -1f;
                Vector3 L = l * sg;
                Vector3 side = (L * top + hu * (rootHalf - half)).normalized;   // the flank's outward normal
                Vector3 a = root + hu * ha + L * HalfAt(ha);
                Vector3 foot = root + hu * hs + L * Mathf.Max(HalfAt(hs) + F, rootHalf + 0.25f * F);
                Vector3 nf = hu;
                for (int it = 0; it < 3; it++) { float h = body.SurfaceExcess(J, Q, 1f, foot, out Vector3 ow); foot += ow * (-kSink - h); nf = ow; }
                Vector3 tb = PartMeshEmitter.Unit(L - nf * Vector3.Dot(L, nf), L);
                Vector3 ta = PartMeshEmitter.Unit(-hu + L * ((rootHalf - half) / Mathf.Max(1e-6f, top)), -hu);
                // this side's points root to edge (+l side), written edge to root on the -l side
                for (int i0 = 0; i0 < ns; i0++)
                {
                    int i = sd == 0 ? i0 : ns - 1 - i0;
                    Vector3 p, nn; float w;
                    if (i == 0) { p = root + L * rootHalf; nn = (side - hu).normalized; w = 0f; }
                    else if (i <= WebFilletRows)
                    {
                        float t = 1f - (float)(i - 1) / WebFilletRows;      // 1 = the foot .. toward the flank
                        p = BodySkirt.Curve(a, ta, foot, tb, t); nn = BodySkirt.Normal(side, nf, t);
                        w = Mathf.Clamp01(Vector3.Dot(p - root, hu) / Mathf.Max(1e-6f, top));
                    }
                    else
                    {
                        float h = Mathf.Lerp(ha, top, (float)(i - 1 - WebFilletRows) / WebSideRows);
                        p = root + hu * h + L * HalfAt(h); nn = side; w = h / Mathf.Max(1e-6f, top);
                    }
                    pts[k] = p; nrm[k] = nn; wc[k] = w; k++;
                }
                if (sd == 0)
                    for (int e = 0; e <= WebEdgeSegments; e++, k++)
                    {
                        float al = Mathf.PI * e / WebEdgeSegments;
                        Vector3 d = l * Mathf.Cos(al) + hu * Mathf.Sin(al);
                        pts[k] = root + hu * top + d * half; nrm[k] = d; wc[k] = 1f;
                    }
            }
        }

        public override IPartRuntime CreateRuntime(in PartCtx c)
        {
            if (c.Sim == null || buildingRest) return null;
            RestGeo g = SpawnRestForTest ? BuildGeo(c.Species, c.Sim.Joints, c.Sim.Rotations, c.Size.L) : Geometry(c.Species);
            return new AttachedChainRuntime(this, c.Sim, g, c.Species.Layout.Start(c.Index), c.Size);
        }
    }

    // One AttachedChain of one individual.
    public sealed class AttachedChainRuntime : IPartRuntime, ISpreadWingsRest
    {
        public const int SubSteps = 4, Iterations = 4, FabrikPasses = 24;
        const float kMaxSpeedFroude = 40f;   // m/s at scale 1 (x sqrt s): a hitch cannot explode the chain
        const float kMaxDt = 0.1f;           // s at scale 1 (x sqrt s)

        readonly AttachedChain p;
        readonly AttachedChain.RestGeo geo;
        readonly CreatureSim sim;
        readonly int start, n, ja, jb;
        readonly bool two, onChord, airScaled;
        readonly float scale, T, seg, omega2, dampRate, cosCone, minChord, maxSpeed, pad;
        readonly Vector3 offA, offB;          // attachment offsets in their joint frames (x mirrored, at scale 1)
        readonly float[] radius;              // per joint (m, this individual)
        readonly float[] segL, chordMin;      // per segment length / per interior joint least chord (m; all seg / minChord without restPoints)
        public readonly Vector3[] X, Prev;
        readonly Vector3[] tgt, prevTgt;
        readonly bool perPoint;               // carryPerPoint: each joint's rest by its own mother joint
        readonly int[] ptJoint;               // perPoint: per chain joint its mother joint, its offset (x mirrored, scale 1),
        readonly Vector3[] ptOff, ptLast, ptNow;   // its carried rest at the end of the last tick and of this one
        bool fresh;                           // perPoint: snapped, not stepped since
        readonly Vector3[] hangRoot;          // (web) per chain joint its web root in its mother joint's frame (scale 1); null = no web
        readonly Vector3[] rootLA, rootLB;    // (web) the root in the frames of its segment's two joints (segJ, segJ + 1; bind, scale 1)
        readonly Vector3[] rootNow;           // (web) the roots this tick
        readonly int[] segJ;                  // perPoint on a SectionSpine: per chain joint the spine segment its point lies in
        readonly float[] segF;                // ... and its blend toward segJ + 1 (smoothstep; null = each point's own joint)
        readonly Quaternion[] frames;
        readonly Vector3[] mRight, mUp;       // the mother joints' world right / up (this tick)
        Vector3 lastA, lastB;
        Quaternion lastRA, lastRB;
        float lastTwist;
        float airW = -1f;                     // airScaled: the air weight (0 ground .. 1 air), eased

        // test hooks (RED proofs): skip the strict pass; rates not Froude-scaled; no snap on a jump; no end-twist spread;
        // the spring's pull uncapped
        internal static bool NoStrictForTest, NoFroudeForTest, NoSnapForTest, NoTwistSpreadForTest, NoPullCapForTest;

        // The most of the way to its carried rest place the spring pulls a joint in one sub-step (omega^2 h^2): an
        // explicit spring overshoots past 1 and explodes past 4 (a stiff bone on a long frame: 40 Hz, h = 0.025 s:
        // 39). Below it - every chain at <= 10 Hz on a normal frame - the plain explicit step runs, to the bit.
        public const float MaxPull = 0.5f;

        // airStiffness / airDamping: the time over which the air weight eases in and out (s at scale 1, x sqrt s)
        public const float AirBlendSeconds = 0.3f;
        // the air weight now (0 on the ground .. 1 in the air); 0 without the multipliers
        public float AirWeight => airW < 0f ? 0f : airW;

        public AttachedChain Part => p;
        public int FirstBone => start;
        public int JointCount => n;
        public bool TwoEnded => two;
        public float SegmentLength => seg;
        public float Length { get { float s = 0f; for (int k = 0; k < n - 1; k++) s += segL[k]; return s; } }
        // the cone the solver holds (degrees): maxBendDeg, or the rest arc's per-joint bend if that is sharper
        public float ConeDeg => geo.coneDeg;
        public float RestBendDeg => geo.restBendDeg;
        public int Snaps { get; private set; }
        public Vector3 Joint(int k) => X[k];
        public float Radius(int k) => radius[k];
        public Quaternion Frame(int k) => frames[k];
        // joint k's rest relative to the start joint, in its frame, at scale 1 (the same for every individual)
        public Vector3 RestLocal(int k) => geo.restA[k];
        public Vector3 StartPoint { get { Attach(ja, offA, out Vector3 q, out _); return q; } }
        public Vector3 EndPoint { get { if (!two) return X[n - 1]; Attach(jb, offB, out Vector3 q, out _); return q; } }
        // where joint k's rest shape is now (carried by the mother joints)
        public Vector3 RestNow(int k) => Carried(k, sim.Joints[ja], sim.Rotations[ja], two ? sim.Joints[jb] : default, two ? sim.Rotations[jb] : Quaternion.identity);

        Vector3 Carried(int k, Vector3 oa, Quaternion ra, Vector3 ob, Quaternion rb)
        {
            if (perPoint) return PointNow(k);
            if (onChord)
            {
                // carryOnChord: the rest on the current chord, stretched along it to its length
                Vector3 a = oa + ra * (offA * scale), b = ob + rb * (offB * scale);
                Quaternion F = AttachedChain.ChordFrame(a, b, ra, rb, out float D);
                Vector3 r = geo.restC[k];
                float stretch = D / (geo.chordD * scale);
                return a + F * new Vector3(r.x * scale, r.y * scale, r.z * scale * stretch);
            }
            Vector3 q = oa + ra * (geo.restA[k] * scale);
            return two ? Vector3.Lerp(q, ob + rb * (geo.restB[k] * scale), geo.wB[k]) : q;
        }

        internal AttachedChainRuntime(AttachedChain part, CreatureSim sim, AttachedChain.RestGeo geo, int firstBone, SizeCtx size)
        {
            p = part; this.geo = geo; this.sim = sim; start = firstBone;
            n = part.JointCount; ja = part.at.joint; jb = part.endJoint; two = part.TwoEnded; onChord = two && part.carryOnChord;
            int side = part.Side == 0 ? 1 : part.Side;
            scale = size.L; T = size.T;
            offA = part.at.offset; offA.x *= side;
            offB = part.endOffset; offB.x *= side;
            X = new Vector3[n]; Prev = new Vector3[n]; tgt = new Vector3[n]; prevTgt = new Vector3[n];
            perPoint = part.carryPerPoint && part.HasRestPoints && part.restPoints.Length == n;
            if (perPoint)
            {
                ptJoint = new int[n]; ptOff = new Vector3[n]; ptLast = new Vector3[n]; ptNow = new Vector3[n];
                for (int k = 0; k < n; k++)
                {
                    ptJoint[k] = Mathf.Clamp(part.restPoints[k].joint, 0, sim.Joints.Length - 1);
                    ptOff[k] = part.restPoints[k].offset; ptOff[k].x *= side;
                }
                SectionSpine body = null;
                foreach (CreaturePart q in KitView.Parts(sim.Species)) if (q is SectionSpine sb) { body = sb; break; }
                if (body != null && body.segmentLengths != null && body.segmentLengths.Length == body.jointCount - 1)
                {
                    segJ = new int[n]; segF = new float[n];
                    for (int k = 0; k < n; k++)
                    {
                        int j = Mathf.Min(ptJoint[k], body.jointCount - 1);
                        float oz = ptOff[k].z, f;
                        // an attached end rides its own joint exactly (its point is pinned there by the joint's own frame)
                        if (k == 0 || (two && k == n - 1)) oz = 0f;
                        if (oz > 0f && j > 0) { segJ[k] = j - 1; f = Mathf.Clamp01(1f - oz / Mathf.Max(1e-5f, body.segmentLengths[j - 1])); }
                        else if (oz < 0f && j < body.jointCount - 1) { segJ[k] = j; f = Mathf.Clamp01(-oz / Mathf.Max(1e-5f, body.segmentLengths[j])); }
                        else { segJ[k] = Mathf.Min(j, body.jointCount - 2); f = j == segJ[k] ? 0f : 1f; }
                        segF[k] = f * f * (3f - 2f * f);
                    }
                }
                if (part.HasRootBones && body != null && segJ != null && geo.bindJ != null)
                {
                    hangRoot = new Vector3[n]; rootLA = new Vector3[n]; rootLB = new Vector3[n]; rootNow = new Vector3[n];
                    for (int k = 0; k < n; k++)
                    {
                        int j = Mathf.Min(ptJoint[k], body.jointCount - 1);
                        hangRoot[k] = AttachedChain.WebRoot(body, j, ptOff[k], part.webRootSink + 0.25f * part.WebWidth(k), out _);
                        Vector3 rw = geo.bindJ[j] + geo.bindR[j] * hangRoot[k];
                        int a = segJ[k];
                        rootLA[k] = Quaternion.Inverse(geo.bindR[a]) * (rw - geo.bindJ[a]);
                        rootLB[k] = Quaternion.Inverse(geo.bindR[a + 1]) * (rw - geo.bindJ[a + 1]);
                    }
                }
            }
            radius = new float[n]; frames = new Quaternion[n];
            int mj = sim.Joints.Length;
            mRight = new Vector3[mj]; mUp = new Vector3[mj];
            for (int k = 0; k < n; k++) radius[k] = part.JointRadius(k) * scale;
            seg = geo.seg * scale;
            cosCone = Mathf.Cos(geo.coneDeg * Mathf.Deg2Rad);
            minChord = 2f * seg * Mathf.Cos(0.5f * geo.coneDeg * Mathf.Deg2Rad);
            segL = new float[Mathf.Max(1, n - 1)]; chordMin = new float[n];
            for (int k = 0; k < n - 1; k++) segL[k] = geo.segs != null ? geo.segs[k] * scale : seg;
            for (int k = 0; k < n; k++)
            {
                if (geo.segs == null || k == 0 || k == n - 1) { chordMin[k] = minChord; continue; }
                // (restPoints) the law of cosines on the two segments' own lengths at the cone
                double a = segL[k - 1], b = segL[k], cc = Math.Cos(geo.coneDeg * Mathf.Deg2Rad);
                chordMin[k] = (float)Math.Sqrt(Math.Max(0.0, a * a + b * b + 2.0 * a * b * cc));
            }
            float rateT = NoFroudeForTest ? 1f : T;
            float w = 2f * Mathf.PI * part.stiffnessHz / rateT;
            omega2 = w * w;
            dampRate = part.damping / rateT;
            airScaled = part.airStiffness != 1f || part.airDamping != 1f;
            maxSpeed = kMaxSpeedFroude * T;
            pad = part.collideRadius * scale;
            Attach(ja, offA, out lastA, out lastRA);
            if (two) Attach(jb, offB, out lastB, out lastRB);
            Snap();
        }

        public PartStage Stage => PartStage.Late;

        // (opt-in: a chain with a web) the bind: a straightened bind (a tall-stance flyer's, WingedMeshBuilder.StraightenBind)
        // moves the spine after this runtime snapped onto it - snap again onto the spine as it stands, so the chain's bind
        // bones sit on the bind spine's carried rest (the web is skinned between the two). Without a web: nothing (as before).
        public void AfterSpreadWings(Matrix4x4[] bones, int offset)
        {
            if (!p.web) return;
            Attach(ja, offA, out lastA, out lastRA);
            if (two) Attach(jb, offB, out lastB, out lastRB);
            Snap();
            WriteBones(bones, offset);
        }

        // mother joint j's attachment point for an offset (scale 1, mirrored) and the joint's rotation
        void Attach(int j, Vector3 off, out Vector3 q, out Quaternion r)
        {
            r = sim.Rotations[j];
            q = sim.Joints[j] + r * (off * scale);
        }

        // Onto the carried rest shape (lengths made exact), at rest: construction, and an end that jumped (respawn).
        void Snap()
        {
            for (int j = 0; j < mRight.Length; j++) { mRight[j] = sim.Rotations[j] * Vector3.right; mUp[j] = sim.Rotations[j] * Vector3.up; }
            for (int k = 0; k < n; k++) X[k] = RestNow(k);
            if (perPoint) PointLengths(X);
            X[0] = lastA;
            if (two) { X[n - 1] = lastB; StrictTwoEnded(false); }
            else StrictOneEnded(false);
            for (int k = 0; k < n; k++) { Prev[k] = X[k]; tgt[k] = RestNow(k); prevTgt[k] = tgt[k]; }
            if (perPoint) { for (int k = 0; k < n; k++) ptLast[k] = tgt[k]; fresh = true; }
            lastTwist = 0f;   // the principal twist
            UpdateFrames();
        }

        public void Step(in StepCtx c, float dt)
        {
            if (!(dt > 0f)) return;
            dt = Mathf.Min(dt, kMaxDt * T);
            Attach(ja, offA, out Vector3 A, out Quaternion RA);
            Vector3 B = default; Quaternion RB = Quaternion.identity;
            if (two) Attach(jb, offB, out B, out RB);
            float L = Length;
            if (airScaled)
            {
                // the air weight (airStiffness / airDamping): in the air, and already in a quad launch's crouch (still the
                // Ground mode) - so the multipliers are in before the vault throws the body up
                CreatureFlight fl = sim.Flight;
                float want = fl != null && (fl.Mode != FlightMode.Ground || fl.Crouching) ? 1f : 0f;
                airW = airW < 0f ? want : Mathf.MoveTowards(airW, want, dt / (AirBlendSeconds * T));
            }
            if (!NoSnapForTest && ((A - lastA).sqrMagnitude > L * L || (two && (B - lastB).sqrMagnitude > L * L)))
            {
                lastA = A; lastRA = RA; lastB = B; lastRB = RB;
                Snap(); Snaps++;
                return;
            }
            Vector3 g = sim.Up[ja];
            g = -9.81f * p.gravity * (g.sqrMagnitude > 1e-8f ? g.normalized : Vector3.up);
            bool collide = pad > 0f && geo.surface != null;
            if (collide)
                for (int j = 0; j < mRight.Length; j++) { mRight[j] = sim.Rotations[j] * Vector3.right; mUp[j] = sim.Rotations[j] * Vector3.up; }
            if (perPoint) for (int k = 0; k < n; k++) ptNow[k] = PointNow(k);
            float h = dt / AttachedChainRuntime.SubSteps;
            // the rates (airStiffness / airDamping: scaled in the air, blended; off: the fields' own, as they were)
            float om2 = omega2, dr = dampRate;
            if (airScaled)
            {
                float ks = Mathf.Lerp(1f, p.airStiffness, airW);
                om2 = omega2 * (ks * ks);
                dr = dampRate * Mathf.Lerp(1f, p.airDamping, airW);
            }
            float decay = Mathf.Exp(-dr * h), vmax = maxSpeed * h;
            bool capPull = om2 * h * h > MaxPull && !NoPullCapForTest;
            for (int s = 0; s < SubSteps; s++)
            {
                float f = (s + 1f) / SubSteps;
                Quaternion ra = Quaternion.Slerp(lastRA, RA, f);
                Vector3 pa = Vector3.Lerp(lastA, A, f);
                Vector3 oa = pa - ra * (offA * scale);   // the start joint's origin this sub-step
                Quaternion rb = Quaternion.identity; Vector3 pb = default, ob = default;
                if (two) { rb = Quaternion.Slerp(lastRB, RB, f); pb = Vector3.Lerp(lastB, B, f); ob = pb - rb * (offB * scale); }
                // the carried rest shape, this sub-step
                if (perPoint)
                {
                    for (int k = 0; k < n; k++) { prevTgt[k] = tgt[k]; tgt[k] = Vector3.Lerp(ptLast[k], ptNow[k], f); }
                    PointLengths(tgt);   // the lengths of this sub-step's rest (a spine settling in one tick changes them)
                    // just snapped (at rest in the world): start carried along with the rest shape, not left behind by it
                    if (fresh) { for (int k = 0; k < n; k++) Prev[k] = X[k] - (tgt[k] - prevTgt[k]); fresh = false; }
                }
                else for (int k = 0; k < n; k++) { prevTgt[k] = tgt[k]; tgt[k] = Carried(k, oa, ra, ob, rb); }
                // Verlet: gravity + the spring toward the carried shape, velocity damped relative to the shape's motion
                int last = two ? n - 1 : n;
                for (int k = 1; k < last; k++)
                {
                    Vector3 v = X[k] - Prev[k];
                    Vector3 refV = tgt[k] - prevTgt[k];
                    v = refV + (v - refV) * decay;
                    Vector3 rel = v - refV;
                    float rm = rel.magnitude;
                    if (rm > vmax) v = refV + rel * (vmax / rm);
                    Prev[k] = X[k];
                    if (capPull) { X[k] += v + g * (h * h) + (tgt[k] - X[k]) * MaxPull; continue; }
                    Vector3 a = g + om2 * (tgt[k] - X[k]);
                    X[k] += v + a * (h * h);
                }
                X[0] = pa; Prev[0] = pa;
                if (two) { X[n - 1] = pb; Prev[n - 1] = pb; }
                for (int it = 0; it < Iterations; it++)
                {
                    SolveDistances((it & 1) == 1 && two);
                    SolveCones();
                    if (collide) for (int k = 1; k < last; k++) X[k] = KeepOut(X[k]);
                }
                if (NoStrictForTest) continue;
                if (two) StrictTwoEnded(collide); else StrictOneEnded(collide);
                if (hangRoot != null && (p.webMinHang > 0f || p.webMaxSwingDeg > 0f)) KeepHang();
            }
            lastA = A; lastRA = RA;
            if (two) { lastB = B; lastRB = RB; }
            if (perPoint) for (int k = 0; k < n; k++) ptLast[k] = ptNow[k];
            UpdateFrames();
        }

        // webMinHang / webMaxSwingDeg: every free joint at least webMinHang of its rest height out from its web's root along the
        // rest's direction, and within webMaxSwingDeg of that direction about the root
        void KeepHang()
        {
            int last = two ? n - 1 : n;
            float tanSwing = p.webMaxSwingDeg > 0f ? Mathf.Tan(p.webMaxSwingDeg * Mathf.Deg2Rad) : -1f;
            for (int k = 1; k < last; k++)
            {
                Vector3 root = RootPoint(k);
                Vector3 d = tgt[k] - root;
                float h = d.magnitude;
                if (h < 1e-6f) continue;
                d /= h;
                Vector3 v = X[k] - root;
                float along = Mathf.Max(Vector3.Dot(v, d), p.webMinHang * h);
                Vector3 perp = v - d * Vector3.Dot(v, d);
                if (tanSwing >= 0f)
                {
                    float pm = perp.magnitude, cap = tanSwing * along;
                    if (pm > cap) perp *= cap / pm;
                }
                X[k] = root + d * along + perp;
            }
        }

        // (web) chain joint k's web root as the body carries it now: its segment's two joints' carried copies blended by the
        // body loft's weight (the skin a body vertex there gets)
        Vector3 RootPoint(int k)
        {
            int a = segJ[k];
            Vector3 pa = sim.Joints[a] + sim.Rotations[a] * (rootLA[k] * scale), pb = sim.Joints[a + 1] + sim.Rotations[a + 1] * (rootLB[k] * scale);
            return Vector3.Lerp(pa, pb, segF[k]);
        }

        // carryPerPoint: joint k's rest on its own mother joint as that joint stands now
        Vector3 PointNow(int k) => sim.Joints[ptJoint[k]] + PointRotation(k) * (ptOff[k] * scale);

        // carryPerPoint: the rotation joint k's offset is carried by - the spine's own between its two joints at the point (the
        // segment it lies in by its offset's z, the body loft's smoothstep blend, as the web's root is skinned): the
        // rotation is continuous along the body. Each point rigid to its own joint, a back that twists at the shoulders (the
        // walk's support roll, ~20 deg between neighbouring joints) sheared neighbouring points of a tall fin 5 cm apart
        // sideways and turned its edge over; one rotation slerped along the whole chain swung a hanging skin under a turning
        // neck 5-8 cm off its root. The mother joint's own where the spine is straight (the bind)
        Quaternion PointRotation(int k) => segF == null ? sim.Rotations[ptJoint[k]] : Quaternion.Slerp(sim.Rotations[segJ[k]], sim.Rotations[segJ[k] + 1], segF[k]);

        // carryPerPoint: the segment lengths (and the cone's least chords) of the carried points q
        void PointLengths(Vector3[] q)
        {
            for (int k = 0; k < n - 1; k++) segL[k] = Mathf.Max(1e-5f * scale, (q[k + 1] - q[k]).magnitude);
            double cc = Math.Cos(geo.coneDeg * Mathf.Deg2Rad);
            for (int k = 1; k < n - 1; k++)
            {
                double a = segL[k - 1], b = segL[k];
                chordMin[k] = (float)Math.Sqrt(Math.Max(0.0, a * a + b * b + 2.0 * a * b * cc));
            }
        }

        float W(int k) => k == 0 || (two && k == n - 1) ? 0f : 1f;

        void SolveDistances(bool backward)
        {
            for (int i = 0; i < n - 1; i++)
            {
                int k = backward ? n - 2 - i : i;
                float w0 = W(k), w1 = W(k + 1), ws = w0 + w1;
                if (ws <= 0f) continue;
                Vector3 dv = X[k + 1] - X[k];
                float d = dv.magnitude;
                if (d < 1e-9f) continue;
                Vector3 corr = dv * ((d - segL[k]) / (d * ws));
                X[k] += corr * w0;
                X[k + 1] -= corr * w1;
            }
        }

        // the bend cone as a minimum chord across each interior joint (law of cosines on the rest lengths)
        void SolveCones()
        {
            for (int k = 1; k < n - 1; k++)
            {
                float w0 = W(k - 1), w1 = W(k + 1), ws = w0 + w1;
                if (ws <= 0f) continue;
                Vector3 dv = X[k + 1] - X[k - 1];
                float d = dv.magnitude;
                float mc = chordMin[k];
                if (d >= mc || d < 1e-9f) continue;
                Vector3 corr = dv * ((mc - d) / (d * ws));
                X[k - 1] -= corr * w0;
                X[k + 1] += corr * w1;
            }
        }

        // Places X[to] exactly seg from X[from], inside the cone at `from` (whose previous joint is `back`, or -1).
        void Place(int back, int from, int to, bool collide)
        {
            Vector3 cand = X[to];
            if (collide) cand = KeepOut(cand);
            Vector3 dir = cand - X[from];
            float m = dir.magnitude;
            Vector3 prevDir = back >= 0 ? X[from] - X[back] : Vector3.zero;
            float pm = prevDir.magnitude;
            if (m < 1e-9f) dir = pm > 1e-9f ? prevDir / pm : Vector3.down;
            else dir /= m;
            if (pm > 1e-9f)
            {
                prevDir /= pm;
                float cs = Vector3.Dot(prevDir, dir);
                if (cs < cosCone)
                {
                    // onto the cone: keep the plane of the bend, the angle at the limit
                    Vector3 perp = dir - prevDir * cs;
                    float pl = perp.magnitude;
                    perp = pl > 1e-7f ? perp / pl : AnyPerp(prevDir);
                    float sn = Mathf.Sqrt(Mathf.Max(0f, 1f - cosCone * cosCone));
                    dir = prevDir * cosCone + perp * sn;
                }
            }
            X[to] = X[from] + dir * segL[from < to ? from : to];
        }

        static Vector3 AnyPerp(Vector3 v)
        {
            Vector3 a = Mathf.Abs(v.y) < 0.9f ? Vector3.up : Vector3.right;
            return Vector3.Cross(v, a).normalized;
        }

        // root to tip: every length exact, every interior joint inside its cone
        void StrictOneEnded(bool collide)
        {
            for (int k = 0; k < n - 1; k++) Place(k - 1, k, k + 1, collide);
        }

        // FABRIK between the two pinned ends (with the cone), then the residual at the end spread over every segment
        void StrictTwoEnded(bool collide)
        {
            Vector3 A = X[0], B = X[n - 1];
            for (int pass = 0; pass < FabrikPasses; pass++)
            {
                // backward: from the end
                X[n - 1] = B;
                for (int k = n - 1; k > 0; k--) Place(k + 1 < n ? k + 1 : -1, k, k - 1, collide && k - 1 > 0);
                // forward: from the start
                X[0] = A;
                for (int k = 0; k < n - 1; k++) Place(k - 1, k, k + 1, collide && k + 1 < n - 1);
                if ((X[n - 1] - B).sqrMagnitude < 1e-10f * seg * seg) break;
            }
            Vector3 r = B - X[n - 1];
            for (int k = 1; k < n; k++) X[k] += r * (k / (float)(n - 1));
            X[n - 1] = B; X[0] = A;
        }

        // Where q is against the mother body: the mother segment j it lies along (t in 0..1; past either end of the
        // mother chain the end joint), its point in that station's section plane (x right, y up) and the surface's
        // radius in its polar bin (m, this individual, not inflated). False when no segment is near enough.
        bool Against(Vector3 q, int j, out float t, out Vector3 cpt, out Vector3 rt, out Vector3 up, out float x, out float y, out float surf)
        {
            Vector3[] J = sim.Joints;
            int mj = J.Length;
            t = 0f; cpt = default; rt = default; up = default; x = 0f; y = 0f; surf = 0f;
            Vector3 a = J[j], ab = J[j + 1] - a;
            float l2 = ab.sqrMagnitude;
            if (l2 < 1e-12f) return false;
            t = Vector3.Dot(q - a, ab) / l2;
            if (t < 0f) { if (j > 0) return false; t = 0f; }
            if (t > 1f) { if (j + 2 < mj) return false; t = 1f; }
            cpt = a + ab * t;
            Vector3 ax = ab / Mathf.Sqrt(l2);
            rt = Vector3.Lerp(mRight[j], mRight[j + 1], t); up = Vector3.Lerp(mUp[j], mUp[j + 1], t);
            rt -= ax * Vector3.Dot(rt, ax); rt.Normalize();
            up -= ax * Vector3.Dot(up, ax) + rt * Vector3.Dot(up, rt); up.Normalize();
            Vector3 dq = q - cpt;
            x = Vector3.Dot(dq, rt); y = Vector3.Dot(dq, up);
            // the station: the larger of the two bracketing ones (conservative)
            const int K = AttachedChain.StationsPerSegment, B = AttachedChain.SurfaceBins;
            float place = (j + t) * K;
            int s0 = Mathf.Min((int)place, geo.stations - 1), s1 = Mathf.Min(s0 + 1, geo.stations - 1);
            int bin = (x * x + y * y) > 1e-14f ? AttachedChain.Bin(Mathf.Atan2(y, x)) : AttachedChain.Bin(-0.5f * Mathf.PI);
            surf = Mathf.Max(geo.surface[s0 * B + bin], geo.surface[s1 * B + bin]) * scale;
            return true;
        }

        // Pushes a point out of the mother body, radially in each near station's section plane, to the surface + pad.
        Vector3 KeepOut(Vector3 q)
        {
            int mj = sim.Joints.Length;
            for (int j = 0; j + 1 < mj; j++)
            {
                if (!Against(q, j, out _, out Vector3 cpt, out Vector3 rt, out Vector3 up, out float x, out float y, out float surf)) continue;
                float need = surf + pad, r2 = x * x + y * y;
                if (r2 >= need * need) continue;
                float r = Mathf.Sqrt(r2);
                if (r < 1e-7f) { q = cpt - up * need; continue; }   // on the axis: out below
                q = cpt + (rt * x + up * y) * (need / r) + (q - cpt - rt * x - up * y);   // keep the along-axis part
            }
            return q;
        }

        // How deep q is inside the mother body's tabulated surface (inflated by `extra` metres): the keep-out's own model.
        public float BodyDepth(Vector3 q, float extra)
        {
            if (geo.surface == null) return 0f;
            for (int j = 0; j < mRight.Length; j++) { mRight[j] = sim.Rotations[j] * Vector3.right; mUp[j] = sim.Rotations[j] * Vector3.up; }
            float worst = 0f;
            for (int j = 0; j + 1 < sim.Joints.Length; j++)
            {
                if (!Against(q, j, out _, out _, out _, out _, out float x, out float y, out float surf)) continue;
                worst = Mathf.Max(worst, surf + extra - Mathf.Sqrt(x * x + y * y));
            }
            return worst;
        }

        // The twist (deg about the last tangent) from the transported up at the end to the end joint's up, unwrapped
        // against the last one (a twist through +-180 does not flip the spread).
        float TwistAngle()
        {
            Vector3 tl = Tangent(n - 1);
            Vector3 want = sim.Rotations[jb] * Vector3.up;
            want -= tl * Vector3.Dot(want, tl);
            if (want.sqrMagnitude < 1e-8f) return lastTwist;
            want.Normalize();
            Vector3 have = frames[n - 1] * Vector3.up;
            float ang = Mathf.Atan2(Vector3.Dot(Vector3.Cross(have, want), tl), Vector3.Dot(have, want)) * Mathf.Rad2Deg;
            float d = ang - lastTwist;
            d -= 360f * Mathf.Round(d / 360f);
            return lastTwist + d;
        }

        // Frames: +Z along the chain, +Y transported (rotation-minimising) from the start joint's up; two-ended, the
        // twist left at the end against the end joint's up is spread along the chain.
        void UpdateFrames()
        {
            if (p.CoveredBySkin) { SkinFrames(); return; }
            if (perPoint && p.web)
            {
                // (carryPerPoint + web) each bone turns as its rest is carried (PointRotation): the web blends a root on the
                // body with the chain bone, so only the bone's position is the chain's - the web's rows move between the two
                // without swinging round the chain's tangent (a limp hanging skin's end segment swung its cap over)
                for (int k = 0; k < n; k++) frames[k] = PointRotation(k);
                return;
            }
            Vector3 t0 = Tangent(0);
            Vector3 up = sim.Rotations[ja] * Vector3.up;
            up -= t0 * Vector3.Dot(up, t0);
            if (up.sqrMagnitude < 1e-8f) { up = sim.Rotations[ja] * Vector3.back; up -= t0 * Vector3.Dot(up, t0); }
            up.Normalize();
            Vector3 tp = t0;
            for (int k = 0; k < n; k++)
            {
                Vector3 t = Tangent(k);
                if (k > 0)
                {
                    up = SurfaceMath.Transport(up, tp, t);
                    up -= t * Vector3.Dot(up, t);
                    float m = up.magnitude;
                    up = m > 1e-7f ? up / m : AnyPerp(t);
                }
                frames[k] = Quaternion.LookRotation(t, up);
                tp = t;
            }
            if (!two || NoTwistSpreadForTest) return;
            float ang = TwistAngle();
            lastTwist = ang;
            for (int k = 1; k < n; k++)
                frames[k] = Quaternion.AngleAxis(ang * k / (n - 1), Tangent(k)) * frames[k];
        }

        // Covered by an ImplicitSkin (its bones skin the web between the chain and the body, vertices well off the chain's
        // axis): +Z along the chain, +X the mother's lateral axis (the start joint's right, carried to the end joint's along
        // a two-ended chain) made square to it - the roll follows the body, with no transported up and no end twist to wind
        // up (those turned consecutive keel bones up to 90 deg against each other in flight, tearing the web). A chain
        // running along the lateral axis falls back to the joints' up.
        void SkinFrames()
        {
            Quaternion ra = sim.Rotations[ja], rb = two ? sim.Rotations[jb] : ra;
            Vector3 xa = ra * Vector3.right, xb = rb * Vector3.right, ua = ra * Vector3.up, ub = rb * Vector3.up;
            for (int k = 0; k < n; k++)
            {
                Vector3 t = Tangent(k);
                float u = two && n > 1 ? (float)k / (n - 1) : 0f;
                Vector3 x = xa * (1f - u) + xb * u;
                x -= t * Vector3.Dot(x, t);
                if (x.sqrMagnitude < 0.04f)
                {
                    Vector3 up = ua * (1f - u) + ub * u;
                    x = Vector3.Cross(up, t);
                    if (x.sqrMagnitude < 1e-8f) x = AnyPerp(t);
                }
                x.Normalize();
                frames[k] = Quaternion.LookRotation(t, Vector3.Cross(t, x));
            }
        }

        Vector3 Tangent(int k)
        {
            Vector3 d = k < n - 1 ? X[k + 1] - X[k] : X[n - 1] - X[n - 2];
            float m = d.magnitude;
            return m > 1e-9f ? d / m : Vector3.down;
        }

        public void WriteBones(Matrix4x4[] dst, int offset)
        {
            Vector3 s = new Vector3(scale, scale, scale);
            for (int k = 0; k < n; k++) dst[offset + start + k] = Matrix4x4.TRS(X[k], frames[k], s);
            // (web) the root bones: where the body carries each root, turned as the chain bone (so the web's rows, blended
            // between the two, only translate)
            if (rootLA != null)
                for (int k = 0; k < n; k++) dst[offset + start + n + k] = Matrix4x4.TRS(RootPoint(k), frames[k], s);
        }

        public void EncapsulateBounds(ref Vector3 lo, ref Vector3 hi)
        {
            for (int k = 0; k < n; k++)
            {
                float r = radius[k];
                Vector3 e = new Vector3(r, r, r);
                lo = Vector3.Min(lo, X[k] - e);
                hi = Vector3.Max(hi, X[k] + e);
            }
        }

        static readonly Color kLine = new Color(1f, 0.55f, 0.75f, 1f), kJoint = new Color(1f, 0.85f, 0.9f, 1f), kEnd = new Color(0.4f, 1f, 0.6f, 1f);

        // F3: the chain, a circle of its radius at every joint, the attached ends marked
        public void DrawDebug(ICreatureDebugDraw d)
        {
            for (int k = 0; k + 1 < n; k++) d.Line(X[k], X[k + 1], kLine);
            // (opt-in) a chain the skin draws from its own cross-sections: the view draws those outlines, not circles
            ImplicitSkin skin = ImplicitSkin.Of(sim.Species);
            if (skin != null && skin.HasSections(p.id)) return;
            for (int k = 0; k < n; k++) d.Point(X[k], radius[k], (k == 0 || (two && k == n - 1)) ? kEnd : kJoint);
        }
    }
}
