// The Vesper Tuner (rev 3 task 5): the tunables - each a name Vesper.py declares (T(...) / J(...) in
// Tools~/SpeciesGen/Vesper.py: the constant's own name, or PROFILE_<key>_<field> for the spine's profile keys), where it
// lives in the species asset's parts and modules (read, and written onto a COPY), and its slider range.
// Vesper.py is the source: the tuner reads the current values from the asset, writes only the tuned ones to
// Vesper.tuning.json, and Vesper.py rebuilds the asset with them (test_vesper_tuning.py checks every name here is one
// Vesper.py declares). Derived values follow as Vesper.py derives them: the wing rides the arm's joint and its glide
// wrist (restTip) is the arm's socket + WING_WRIST; the toes share the hind leg's socket.
// Pure: no UnityEditor (the offline harness compiles this folder).
using System;
using System.Collections.Generic;
using CreatureKit;
using UnityEngine;

namespace TerrainGen.EditorTools
{
    public enum TunableKind { Number, Joint, Vector, List }

    public sealed class Tunable
    {
        public readonly string Name, Group, Label;
        public readonly TunableKind Kind;
        public readonly int Length;
        public readonly float Min, Max;
        internal readonly Func<VesperParts, float[]> Get;
        internal readonly Action<VesperParts, float[]> Set;

        internal Tunable(string name, string group, string label, TunableKind kind, int length, float min, float max,
                         Func<VesperParts, float[]> get, Action<VesperParts, float[]> set)
        {
            Name = name; Group = group; Label = label; Kind = kind; Length = length; Min = min; Max = max; Get = get; Set = set;
        }

        public override string ToString() => Name;
    }

    // Vesper's authored parts and modules by their ids (the asset's, mirror sugar unexpanded).
    internal sealed class VesperParts
    {
        public FlowBody body;
        public Leg2Bone arm;
        public DrakeLeg hind;
        public DrakeToes toes;
        public DigitWing wing;
        public AttachedChain hump, keel, pouch, spike, flap;
        public ImplicitSkin skin;   // skin task 4
        public Walk walk;
        public Fly fly;
        public QuadLaunch launch;
        public Vector3 wrist;   // WING_WRIST while applying (the wing's restTip - the arm's socket)

        // side: the per-side limb parts this view edits (Vesper's stance: arm.L / arm.R ...; a mirrored "arm" serves both)
        public VesperParts(IList<CreaturePart> parts, IList<CreatureModule> modules, string side = ".R")
        {
            foreach (CreaturePart p in parts)
            {
                if (p == null) continue;
                string id = p.id != null && p.id.EndsWith(side, StringComparison.Ordinal) ? p.id.Substring(0, p.id.Length - side.Length) : p.id;
                switch (id)
                {
                    case "body": body = p as FlowBody; break;
                    case "arm": arm = p as Leg2Bone; break;
                    case "hind": hind = p as DrakeLeg; break;
                    case "toes": toes = p as DrakeToes; break;
                    case "wing": wing = p as DigitWing; break;
                    case "hump": hump = p as AttachedChain; break;
                    case "keel": keel = p as AttachedChain; break;
                    case "pouch": pouch = p as AttachedChain; break;
                    case "spike": spike = p as AttachedChain; break;
                    case "flap": flap = p as AttachedChain; break;
                    case "skin": skin = p as ImplicitSkin; break;
                }
            }
            foreach (CreatureModule m in modules)
            {
                if (m is Walk w) walk = w;
                else if (m is Fly f) fly = f;
                else if (m is QuadLaunch q) launch = q;
            }
            // (Vesper stance 2026-10-28: the extrusion chains are optional - off until refitted, Vesper.py EXTRUSION_CHAINS)
            string missing = body == null ? "FlowBody 'body'" : arm == null ? "Leg2Bone 'arm'" : hind == null ? "DrakeLeg 'hind'"
                : toes == null ? "DrakeToes 'toes'" : wing == null ? "DigitWing 'wing'" : skin == null ? "ImplicitSkin 'skin'" : walk == null ? "module Walk"
                : fly == null ? "module Fly" : launch == null ? "module QuadLaunch" : null;
            if (missing != null) throw new InvalidOperationException("Vesper Tuner: the species has no " + missing + " (not Vesper.asset?)");
            if (body.profile == null || body.profile.Length != VesperTunables.ProfileKeys)
                throw new InvalidOperationException($"Vesper Tuner: the body has {body.profile?.Length ?? 0} profile keys, the tuner knows {VesperTunables.ProfileKeys}");
            wrist = wing.spec.restTip - arm.at.offset;
            if (skin.masses == null || skin.masses.Length != VesperTunables.Masses.Length)
                throw new InvalidOperationException($"Vesper Tuner: the skin has {skin.masses?.Length ?? 0} muscle masses, the tuner knows {VesperTunables.Masses.Length}");
            if (skin.bodySections == null || skin.bodySections.Length != VesperTunables.BodyKeys)
                throw new InvalidOperationException($"Vesper Tuner: the skin has {skin.bodySections?.Length ?? 0} body sections, the tuner knows {VesperTunables.BodyKeys}");
        }

        // the skin's blend radius for a part id (its BlendEntry), set in place
        // (a part the skin does not list - a chain switched off - reads 0 and takes nothing)
        public float Blend(string part) { foreach (BlendEntry b in skin.blends) if (b.part == part) return b.blend; return 0f; }
        public void SetBlend(string part, float v) { for (int i = 0; i < skin.blends.Length; i++) if (skin.blends[i].part == part) { skin.blends[i].blend = v; return; } }
        public float RadiusScale(string part) { foreach (BlendEntry b in skin.blends) if (b.part == part) return b.radiusScale > 0f ? b.radiusScale : 1f; return 1f; }
        public void SetRadiusScale(string part, float v) { for (int i = 0; i < skin.blends.Length; i++) if (skin.blends[i].part == part) { skin.blends[i].radiusScale = v; return; } }
        public float BlendReach(string part) { foreach (BlendEntry b in skin.blends) if (b.part == part) return b.blendReach; return 0f; }
        public void SetBlendReach(string part, float v) { for (int i = 0; i < skin.blends.Length; i++) if (skin.blends[i].part == part) { skin.blends[i].blendReach = v; return; } }
        public float Web(string chain) { foreach (WebEntry w in skin.webs) if (w.chain == chain) return w.web; return 0f; }
        public void SetWeb(string chain, float v) { for (int i = 0; i < skin.webs.Length; i++) if (skin.webs[i].chain == chain) { skin.webs[i].web = v; return; } }

        public AttachedChain Chain(string id) => id == "hump" ? hump : id == "keel" ? keel : id == "pouch" ? pouch : id == "spike" ? spike : id == "flap" ? flap : null;
    }

    public static class VesperTunables
    {
        // (Vesper stance 2026-10-28) one key per spine segment at its midpoint, plus the two ends: 47 + 2
        public const int ProfileKeys = 49;
        public const int BodyKeys = 10;   // body slim: ImplicitSkin.bodySections (Vesper.py SKIN_BODY_JOINTS)
        public const int JointMax = 47;   // Vesper's spine: 48 joints (the ribbon tail, ~20 % shorter than rev 3 task 2's 56)
        // (the chains' scene handles; none while the extrusion chains are off - their old start / end tunables are gone)
        public static readonly string[] Chains = new string[0];
        // the skin's muscle masses, in Vesper.py's SKIN_MASSES order (MASS_<name>_OFFSET / _RADII / _BLEND)
        public static readonly string[] Masses = { "shoulder", "upper_arm", "thigh", "hip", "calf", "chest", "neck", "quad", "knee", "hock" };   // upper-cased: MASS_<M>_*

        static readonly List<Tunable> all = new List<Tunable>();
        static readonly Dictionary<string, Tunable> byName = new Dictionary<string, Tunable>();
        public static IReadOnlyList<Tunable> All => all;
        public static Tunable Find(string name) => name != null && byName.TryGetValue(name, out Tunable t) ? t : null;
        public static int IndexOf(string name) { Tunable t = Find(name); return t == null ? -1 : all.IndexOf(t); }

        // ------------------------------------------------------------ the table (Vesper.py's order)
        static VesperTunables()
        {
            var keyNames = new string[ProfileKeys];
            for (int i = 0; i < ProfileKeys; i++) keyNames[i] = i == 0 ? "snout tip" : i == ProfileKeys - 1 ? "tail tip" : "segment " + (i - 1) + "-" + i;
            for (int i = 0; i < ProfileKeys; i++)
            {
                int k = i;
                string g = "Spine: " + keyNames[i];
                Num(string.Format("PROFILE_{0}_HEIGHT", k), g, "height standing", 0f, 2f, p => p.body.profile[k].clearance, (p, v) => p.body.profile[k].clearance = v);
                Num(string.Format("PROFILE_{0}_HALF_WIDTH", k), g, "half width", 0.001f, 0.5f, p => p.body.profile[k].halfWidth, (p, v) => p.body.profile[k].halfWidth = v);
                Num(string.Format("PROFILE_{0}_HALF_HEIGHT", k), g, "half height", 0.001f, 0.5f, p => p.body.profile[k].halfHeight, (p, v) => p.body.profile[k].halfHeight = v);
                Num(string.Format("PROFILE_{0}_SPACING", k), g, "joint spacing", 0.02f, 0.3f, p => p.body.profile[k].spacing, (p, v) => p.body.profile[k].spacing = v);
                Num(string.Format("PROFILE_{0}_BEND", k), g, "bend limit (deg)", 1f, 45f, p => p.body.profile[k].bendLimitDeg, (p, v) => p.body.profile[k].bendLimitDeg = v);
            }

            const string A = "Wing arms";
            Vec("ARM_POLE", A, "elbow pole (out, up, fwd)", -2f, 2f, p => p.arm.pole, (p, v) => p.arm.pole = v);
            Joint("ARM_JOINT", A, "attached to joint (the wing too)", p => p.arm.at.joint, (p, v) => p.arm.at.joint = v);
            Num("ARM_SOCKET_X", A, "socket out", -0.5f, 0.5f, p => p.arm.at.offset.x, (p, v) => p.arm.at.offset.x = v);
            Num("ARM_REST_X", A, "knuckles rest out", -1f, 1.5f, p => p.arm.restOffset.x, (p, v) => p.arm.restOffset.x = v);
            Num("ARM_REST_Z", A, "knuckles rest ahead", -1f, 1.5f, p => p.arm.restOffset.z, (p, v) => p.arm.restOffset.z = v);
            Num("ARM_SOCKET_Z", A, "socket ahead", -0.5f, 0.5f, p => p.arm.at.offset.z, (p, v) => p.arm.at.offset.z = v);
            Num("ARM_SOCKET_Y", A, "socket up", -0.5f, 0.5f, p => p.arm.at.offset.y, (p, v) => p.arm.at.offset.y = v);
            Num("ARM_UPPER", A, "upper arm", 0.05f, 1.5f, p => p.arm.upperLength, (p, v) => p.arm.upperLength = v);
            Num("ARM_FOREARM", A, "forearm", 0.05f, 2f, p => p.arm.lowerLength, (p, v) => p.arm.lowerLength = v);
            Num("ARM_STEP_THRESHOLD", A, "stride: step threshold", 0.02f, 1f, p => p.arm.stepThreshold, (p, v) => p.arm.stepThreshold = v);
            Num("ARM_STEP_DURATION", A, "stride: step duration (s)", 0.05f, 1.5f, p => p.arm.stepDuration, (p, v) => p.arm.stepDuration = v);
            Num("ARM_STEP_LIFT", A, "stride: step lift", 0f, 0.5f, p => p.arm.stepLift, (p, v) => p.arm.stepLift = v);
            Num("ARM_OVERSHOOT", A, "stride: overshoot", 0f, 0.5f, p => p.arm.overshoot, (p, v) => p.arm.overshoot = v);
            Num("ARM_UPPER_RADIUS", A, "upper arm radius", 0.001f, 0.2f, p => p.arm.upperRadius, (p, v) => p.arm.upperRadius = v);
            Num("ARM_LOWER_RADIUS", A, "forearm radius", 0.001f, 0.2f, p => p.arm.lowerRadius, (p, v) => p.arm.lowerRadius = v);

            const string H = "Hind legs";
            Joint("HIND_JOINT", H, "attached to joint (the toes too)", p => p.hind.at.joint, (p, v) => p.hind.at.joint = v);
            Vec("HIND_SOCKET", H, "hip socket (out, up, fwd)", -0.5f, 0.5f, p => p.hind.at.offset, (p, v) => p.hind.at.offset = v);
            Vec("HIND_REST", H, "foot rest (out, up, fwd)", -1f, 1.5f, p => p.hind.restOffset, (p, v) => p.hind.restOffset = v);
            Num("HIND_STEP_THRESHOLD", H, "stride: step threshold", 0.02f, 1f, p => p.hind.stepThreshold, (p, v) => p.hind.stepThreshold = v);
            Num("HIND_STEP_DURATION", H, "stride: step duration (s)", 0.05f, 1.5f, p => p.hind.stepDuration, (p, v) => p.hind.stepDuration = v);
            Num("HIND_STEP_LIFT", H, "stride: step lift", 0f, 0.5f, p => p.hind.stepLift, (p, v) => p.hind.stepLift = v);
            Num("HIND_OVERSHOOT", H, "stride: overshoot", 0f, 0.5f, p => p.hind.overshoot, (p, v) => p.hind.overshoot = v);
            Num("HIND_FOOT", H, "foot length", 0.01f, 0.5f, p => p.hind.footLength, (p, v) => p.hind.footLength = v);
            Num("HIND_BACK_SWING", H, "back swing limit (deg)", 10f, 150f, p => p.hind.backSwingLimitDeg, (p, v) => p.hind.backSwingLimitDeg = v);
            Num("HIND_KNEE_RANGE", H, "knee range (deg)", 5f, 150f, p => p.hind.kneeRangeDeg, (p, v) => p.hind.kneeRangeDeg = v);
            Num("HIND_THIGH", H, "thigh", 0.05f, 1.5f, p => p.hind.upperLength, (p, v) => p.hind.upperLength = v);
            Num("HIND_SHIN", H, "shin", 0.05f, 1.5f, p => p.hind.lowerLength, (p, v) => p.hind.lowerLength = v);
            Num("HIND_THIGH_RADIUS", H, "thigh radius", 0.001f, 0.2f, p => p.hind.upperRadius, (p, v) => p.hind.upperRadius = v);
            Num("HIND_SHIN_RADIUS", H, "shin radius", 0.001f, 0.2f, p => p.hind.lowerRadius, (p, v) => p.hind.lowerRadius = v);
            Vec("HIND_POLE", H, "knee pole (out, up, fwd)", -2f, 2f, p => p.hind.pole, (p, v) => p.hind.pole = v);
            Num("HIND_HOCK", H, "hock height", 0f, 1f, p => p.hind.ankleHeight, (p, v) => p.hind.ankleHeight = v);
            Num("TOE_RADIUS", H, "toe radius (0 = the mesh's)", 0f, 0.05f, p => p.toes.toeRadius, (p, v) => p.toes.toeRadius = v);
            Num("TOE_LENGTH", H, "middle toe length (0 = the mesh's)", 0f, 0.4f, p => p.toes.toeLength, (p, v) => p.toes.toeLength = v);
            // dragon legs: the toes taper to the claws, with knuckle pads
            Num("TOE_TIP_RATIO", H, "toe tip radius (x root; 0 = 0.6)", 0f, 1f, p => p.toes.tipRatio, (p, v) => p.toes.tipRatio = v);
            Num("TOE_KNUCKLE_PAD", H, "toe knuckle pads (x radius; 0 = off)", 0f, 1f, p => p.toes.knucklePad, (p, v) => p.toes.knucklePad = v);

            const string W = "Wings";
            List("FINGER_LENGTHS", W, "finger lengths", 4, 0.1f, 3f, p => p.wing.spec.fingerLengths, (p, v) => p.wing.spec.fingerLengths = v);
            List("FINGER_SPREAD", W, "finger spread (deg)", 4, -90f, 180f, p => p.wing.spec.fingerSpreadDeg, (p, v) => p.wing.spec.fingerSpreadDeg = v);
            Num("FOLD_LIFT", W, "fold: lift off the forearm (deg)", 0f, 90f, p => p.wing.spec.groundLiftDeg, (p, v) => p.wing.spec.groundLiftDeg = v);
            Num("FOLD_DROOP", W, "fold: droop per joint (deg)", 0f, 30f, p => p.wing.droopDeg, (p, v) => p.wing.droopDeg = v);
            Num("FOLD_CURL", W, "fold: curl in toward the body per joint (deg)", 0f, 30f, p => p.wing.foldCurlDeg, (p, v) => p.wing.foldCurlDeg = v);
            Num("FOLD_TUCK", W, "fold: tuck under the forearm (deg)", 0f, 60f, p => p.wing.foldTuckDeg, (p, v) => p.wing.foldTuckDeg = v);
            Num("FOLD_UNDER", W, "fold: fingers onto the forearm's line (0..1)", 0f, 1f, p => p.wing.foldUnderForearm, (p, v) => p.wing.foldUnderForearm = v);
            Num("FOLD_STACK", W, "fold: each finger further down (deg)", 0f, 20f, p => p.wing.foldStackDeg, (p, v) => p.wing.foldStackDeg = v);
            Num("FOLD_SPLAY", W, "fold: bundle turned outward (deg)", 0f, 30f, p => p.wing.foldSplayDeg, (p, v) => p.wing.foldSplayDeg = v);
            List("FINGER_FOLD", W, "fold: finger angles (deg)", 4, 0f, 180f, p => p.wing.spec.fingerFoldDeg, (p, v) => p.wing.spec.fingerFoldDeg = v);
            Num("THUMB_RADIUS", W, "thumb radius (0 = auto)", 0f, 0.1f, p => p.wing.thumbRadius, (p, v) => p.wing.thumbRadius = v);
            Num("CLAW_LENGTH", W, "thumb claw length", 0f, 0.5f, p => p.wing.clawLength, (p, v) => p.wing.clawLength = v);
            Num("CLAW_RAISE", W, "thumb claw raise (deg)", -90f, 90f, p => p.wing.clawRaiseDeg, (p, v) => p.wing.clawRaiseDeg = v);
            Num("CLAW_CURL", W, "thumb claw curl (deg)", 0f, 180f, p => p.wing.clawCurlDeg, (p, v) => p.wing.clawCurlDeg = v);
            Num("HAND_HEIGHT", W, "front feet: wrist above the contact", 0.01f, 0.5f, p => p.wing.handHeight, (p, v) => p.wing.handHeight = v);
            Num("HAND_LEAN", W, "front feet: wrist back toward the shoulder (deg)", 0f, 60f, p => p.wing.handLeanDeg, (p, v) => p.wing.handLeanDeg = v);
            Num("HAND_CURL", W, "front feet: hand's curve down (deg)", 0f, 150f, p => p.wing.handCurlDeg, (p, v) => p.wing.handCurlDeg = v);
            Num("HAND_RADIUS", W, "front feet: hand radius (0 = auto)", 0f, 0.15f, p => p.wing.handRadius, (p, v) => p.wing.handRadius = v);
            Num("MEMBRANE_ROOT", W, "skin: membrane thickness at the root", 0f, 0.2f, p => p.wing.membraneRootThickness, (p, v) => p.wing.membraneRootThickness = v);
            Num("MEMBRANE_LEAD", W, "skin: membrane thickness along the leading edge", 0f, 0.15f, p => p.wing.membraneLeadThickness, (p, v) => p.wing.membraneLeadThickness = v);
            Num("MEMBRANE_TAPER", W, "skin: membrane rim thickness / root's", 0.05f, 1f, p => p.wing.membraneTaper, (p, v) => p.wing.membraneTaper = v);
            Num("MEMBRANE_ATTACH", W, "skin: membrane attachment along the flank (share)", 0.05f, 1f, p => p.wing.membraneAttach, (p, v) => p.wing.membraneAttach = v);
            Num("MEMBRANE_WEB_REACH", W, "skin: front web reach toward the chest (share)", 0.05f, 1f, p => p.wing.membraneWebReach, (p, v) => p.wing.membraneWebReach = v);
            Num("MEMBRANE_RIM_ROUND", W, "skin: membrane rim roundness (1 = half round)", 0.2f, 2f, p => p.wing.membraneRimRound, (p, v) => p.wing.membraneRimRound = v);

            const string F = "Landing flare";
            Num("FLARE_SPREAD", F, "fan widened (deg)", 0f, 60f, p => p.wing.spec.flareSpreadDeg, (p, v) => p.wing.spec.flareSpreadDeg = v);
            Num("FLARE_SWEEP", F, "wrist swept forward (deg)", 0f, 90f, p => p.wing.spec.flareSweepDeg, (p, v) => p.wing.spec.flareSweepDeg = v);
            Num("FLARE_RAISE", F, "wings raised (deg)", 0f, 90f, p => p.wing.spec.flareRaiseDeg, (p, v) => p.wing.spec.flareRaiseDeg = v);
            Num("FLARE_PITCH", F, "hand pitched up (deg)", 0f, 90f, p => p.wing.spec.flarePitchDeg, (p, v) => p.wing.spec.flarePitchDeg = v);
            Num("FLARE_CUP", F, "fingers cupped (deg)", 0f, 30f, p => p.wing.flareCupDeg, (p, v) => p.wing.flareCupDeg = v);

            Vec("WING_WRIST", W, "glide wrist from the socket", -2f, 2f, p => p.wing.spec.restTip - p.arm.at.offset, (p, v) => p.wrist = v);
            Num("WING_FLIGHT_REACH", W, "flight: drawn wrist from the socket (0 = the glide wrist)", 0f, 2f, p => p.wing.spec.flightReach, (p, v) => p.wing.spec.flightReach = v);
            Num("WING_COMFORT_UP", W, "stroke: comfort up", 0f, 2f, p => p.wing.spec.comfortUp, (p, v) => p.wing.spec.comfortUp = v);
            Num("WING_COMFORT_DOWN", W, "stroke: comfort down", 0f, 2f, p => p.wing.spec.comfortDown, (p, v) => p.wing.spec.comfortDown = v);
            Num("WING_STROKE_PLANE", W, "stroke plane (deg)", -45f, 60f, p => p.wing.spec.strokePlaneDeg, (p, v) => p.wing.spec.strokePlaneDeg = v);
            Num("WING_PRONATION", W, "pronation (deg)", -45f, 60f, p => p.wing.spec.pronationDeg, (p, v) => p.wing.spec.pronationDeg = v);
            Num("WING_UPSTROKE_DURATION", W, "upstroke share", 0.05f, 0.95f, p => p.wing.spec.upstrokeDuration, (p, v) => p.wing.spec.upstrokeDuration = v);
            Num("WING_UPSTROKE_FOLD", W, "upstroke fold", 0f, 1f, p => p.wing.spec.upstrokeFold, (p, v) => p.wing.spec.upstrokeFold = v);
            Num("WING_FOLD_REACH", W, "fold reach", 0f, 1f, p => p.wing.spec.foldReach, (p, v) => p.wing.spec.foldReach = v);
            Num("WING_GROUND_WRIST_LIFT", W, "fold: wrist lift", 0f, 0.5f, p => p.wing.spec.groundWristLift, (p, v) => p.wing.spec.groundWristLift = v);
            Num("WING_GROUND_FLANK_RISE", W, "fold: flank rise", 0f, 2f, p => p.wing.spec.groundFlankRise, (p, v) => p.wing.spec.groundFlankRise = v);
            Num("WING_AREA", W, "area (lift)", 0.1f, 10f, p => p.wing.spec.area, (p, v) => p.wing.spec.area = v);
            List("FINGER_RADIUS", W, "finger root radii", 4, 0.001f, 0.1f, p => p.wing.fingerRadius, (p, v) => p.wing.fingerRadius = v);
            Num("FINGER_TAPER", W, "finger tip / root radius", 0.05f, 1f, p => p.wing.fingerTaper, (p, v) => p.wing.fingerTaper = v);
            Num("WING_FLEX", W, "air: finger flex (deg)", 0f, 45f, p => p.wing.flexDeg, (p, v) => p.wing.flexDeg = v);
            Num("WING_FLEX_HZ", W, "finger flex Hz", 0.1f, 10f, p => p.wing.flexHz, (p, v) => p.wing.flexHz = v);
            Num("WING_FLEX_DAMPING", W, "finger flex damping", 0f, 2f, p => p.wing.flexDamping, (p, v) => p.wing.flexDamping = v);
            Num("WING_MAX_BEND", W, "finger max bend (deg)", 1f, 90f, p => p.wing.maxBendDeg, (p, v) => p.wing.maxBendDeg = v);

            // the AttachedChains: names spelled out (test_vesper_tuning.py checks each against Vesper.py). (Vesper from the model,
            // 2026-10-28) each chain joint's rest place is its own tunable <PREFIX>_POINT_<k> = (mother joint, x, y, z)
            // (AttachedChain.restPoints), in place of the start / end joints, offsets, slack and sweep
            Chain("hump", "Hump fin", "HUMP_POINT_", "HUMP_HZ", "HUMP_DAMP", "HUMP_AIR_STIFF", "HUMP_AIR_DAMP", "HUMP_RADII", "HUMP_GRAVITY", "HUMP_BEND");
            Chain("keel", "Chest keel", "KEEL_POINT_", "KEEL_HZ", "KEEL_DAMP", "KEEL_AIR_STIFF", "KEEL_AIR_DAMP", "KEEL_RADII", "KEEL_GRAVITY", "KEEL_BEND");
            Chain("pouch", "Throat pouch", "POUCH_POINT_", "POUCH_HZ", "POUCH_DAMP", "POUCH_AIR_STIFF", "POUCH_AIR_DAMP", "POUCH_RADII", "POUCH_GRAVITY", "POUCH_BEND");
            Chain("spike", "Tail spike", "SPIKE_POINT_", "SPIKE_HZ", "SPIKE_DAMP", "SPIKE_AIR_STIFF", "SPIKE_AIR_DAMP", "SPIKE_RADII", "SPIKE_GRAVITY", "SPIKE_BEND");
            Chain("flap", "Tail flap", "FLAP_POINT_", "FLAP_HZ", "FLAP_DAMP", "FLAP_AIR_STIFF", "FLAP_AIR_DAMP", "FLAP_RADII", "FLAP_GRAVITY", "FLAP_BEND");
            Num("POUCH_COLLIDE", "Throat pouch", "keep-out from the body", 0f, 0.1f, p => p.pouch.collideRadius, (p, v) => p.pouch.collideRadius = v);

            // skin task 4: the ImplicitSkin (Vesper.py: SKIN_*, mass(...)); every change rebakes the skin (the tuner's preview,
            // play mode's respawn), the mesh cached by its inputs (SkinMesher, a few entries, evicted when full)
            const string S = "Skin";
            Num("SKIN_CELL", S, "mesh cell (finer: slower bake)", ImplicitSkin.MinCell * 2f, 0.03f, p => p.skin.cell, (p, v) => p.skin.cell = v);
            Num("SKIN_INFLATE", S, "inflate (the whole surface out)", -0.05f, 0.2f, p => p.skin.inflate, (p, v) => p.skin.inflate = v);
            Num("SKIN_BLEND_BODY", S, "blend: spine", 0f, 0.4f, p => p.Blend("body"), (p, v) => p.SetBlend("body", v));
            Num("SKIN_BLEND_ARM", S, "blend: wing arms (bat web)", 0f, 0.4f, p => p.Blend("arm"), (p, v) => p.SetBlend("arm", v));
            Num("SKIN_BLEND_HIND", S, "blend: hind legs", 0f, 0.4f, p => p.Blend("hind"), (p, v) => p.SetBlend("hind", v));
            Num("SKIN_REACH_HIND", S, "blend reach: hind legs from the hip (0 = all along)", 0f, 0.5f, p => p.BlendReach("hind"), (p, v) => p.SetBlendReach("hind", v));
            Num("SKIN_REACH_ARM", S, "blend reach: wing arms from the shoulder (0 = all along)", 0f, 0.5f, p => p.BlendReach("arm"), (p, v) => p.SetBlendReach("arm", v));
            // skin pass 2: the star bind, dual quaternions, the chains' connectors
            Num("SKIN_STAR_HIND_OUT", S, "star bind: hind legs swung out (deg)", 0f, 90f, p => p.skin.starHindOutDeg, (p, v) => p.skin.starHindOutDeg = v);
            Num("SKIN_STAR_HIND_BACK", S, "star bind: hind legs swung back (deg)", -90f, 90f, p => p.skin.starHindBackDeg, (p, v) => p.skin.starHindBackDeg = v);
            Num("SKIN_DQS", S, "dual-quaternion skin (0 / 1)", 0f, 1f, p => p.skin.dualQuaternion ? 1f : 0f, (p, v) => p.skin.dualQuaternion = v >= 0.5f);
            Num("SKIN_CONNECTOR_RADIUS", S, "chains: connector radius (x joint radius)", 0f, 4f, p => p.skin.webs[0].connectorRadius, (p, v) => { for (int i = 0; i < p.skin.webs.Length; i++) p.skin.webs[i].connectorRadius = v; });
            Num("SKIN_CONNECTOR_TAPER", S, "chains: connector taper to the spine", 0f, 4f, p => p.skin.webs[0].connectorTaper, (p, v) => { for (int i = 0; i < p.skin.webs.Length; i++) p.skin.webs[i].connectorTaper = v; });
            Num("SKIN_BLEND_HUMP", S, "blend: hump", 0f, 0.4f, p => p.Blend("hump"), (p, v) => p.SetBlend("hump", v));
            Num("SKIN_BLEND_KEEL", S, "blend: keel", 0f, 0.4f, p => p.Blend("keel"), (p, v) => p.SetBlend("keel", v));
            Num("SKIN_BLEND_POUCH", S, "blend: pouch", 0f, 0.4f, p => p.Blend("pouch"), (p, v) => p.SetBlend("pouch", v));
            Num("SKIN_BLEND_SPIKE", S, "blend: tail spike", 0f, 0.4f, p => p.Blend("spike"), (p, v) => p.SetBlend("spike", v));
            // (from the model) the head's signed-distance grid: its fillet into the neck
            Num("SKIN_BLEND_HEAD", S, "blend: the head into the neck", 0f, 0.2f, p => p.skin.grids[0].blend, (p, v) => p.skin.grids[0].blend = v);
            // (Vesper stance) the blades' root fillet into the shoulders (both blades)
            Num("SKIN_BLEND_BLADE", S, "blend: the blades into the shoulders", 0f, 0.2f, p => p.Blend("bladeL"), (p, v) => { p.SetBlend("bladeL", v); p.SetBlend("bladeR", v); });
            Num("SKIN_WEB_HUMP", S, "web: hump to the spine (x radius)", 0f, 4f, p => p.Web("hump"), (p, v) => p.SetWeb("hump", v));
            Num("SKIN_WEB_KEEL", S, "web: keel to the spine (x radius)", 0f, 4f, p => p.Web("keel"), (p, v) => p.SetWeb("keel", v));
            Num("SKIN_WEB_POUCH", S, "web: pouch to the spine (x radius)", 0f, 4f, p => p.Web("pouch"), (p, v) => p.SetWeb("pouch", v));
            Num("SKIN_RADIUS_ARM", S, "radius x: wing arms (skin only)", 0.1f, 2f, p => p.RadiusScale("arm"), (p, v) => p.SetRadiusScale("arm", v));
            Num("SKIN_RADIUS_HIND", S, "radius x: hind legs (skin only)", 0.1f, 2f, p => p.RadiusScale("hind"), (p, v) => p.SetRadiusScale("hind", v));
            Num("SKIN_RADIUS_HUMP", S, "radius x: hump (skin only)", 0.1f, 2f, p => p.RadiusScale("hump"), (p, v) => p.SetRadiusScale("hump", v));
            Num("SKIN_RADIUS_KEEL", S, "radius x: keel (skin only)", 0.1f, 2f, p => p.RadiusScale("keel"), (p, v) => p.SetRadiusScale("keel", v));
            Num("SKIN_RADIUS_POUCH", S, "radius x: pouch (skin only)", 0.1f, 2f, p => p.RadiusScale("pouch"), (p, v) => p.SetRadiusScale("pouch", v));
            Mass(0, "shoulder", "MASS_SHOULDER_OFFSET", "MASS_SHOULDER_RADII", "MASS_SHOULDER_BLEND");
            Mass(1, "upper arm", "MASS_UPPER_ARM_OFFSET", "MASS_UPPER_ARM_RADII", "MASS_UPPER_ARM_BLEND");
            Mass(2, "thigh", "MASS_THIGH_OFFSET", "MASS_THIGH_RADII", "MASS_THIGH_BLEND");
            Mass(3, "hip", "MASS_HIP_OFFSET", "MASS_HIP_RADII", "MASS_HIP_BLEND");
            Mass(4, "calf", "MASS_CALF_OFFSET", "MASS_CALF_RADII", "MASS_CALF_BLEND");
            Mass(5, "chest", "MASS_CHEST_OFFSET", "MASS_CHEST_RADII", "MASS_CHEST_BLEND");
            Mass(6, "neck base", "MASS_NECK_OFFSET", "MASS_NECK_RADII", "MASS_NECK_BLEND");
            // dragon legs: the quadriceps, the knee cap, the hock's heel point; the legs' profiled segments
            Mass(7, "quadriceps", "MASS_QUAD_OFFSET", "MASS_QUAD_RADII", "MASS_QUAD_BLEND");
            Mass(8, "knee", "MASS_KNEE_OFFSET", "MASS_KNEE_RADII", "MASS_KNEE_BLEND");
            Mass(9, "hock", "MASS_HOCK_OFFSET", "MASS_HOCK_RADII", "MASS_HOCK_BLEND");
            Profile(0, "thigh", "SKIN_PROFILE_THIGH", "SKIN_SIDE_THIGH", null);
            Profile(1, "shin", "SKIN_PROFILE_SHIN", "SKIN_SIDE_SHIN", "SKIN_BLEND_SHIN");
            Profile(2, "metatarsus", "SKIN_PROFILE_MET", "SKIN_SIDE_MET", "SKIN_BLEND_MET");
            // body slim: the spine's elliptical sections in the skin (Vesper.py SKIN_BODY_<i>: width x, height x, lift m at a fixed joint)
            Body(0, "SKIN_BODY_0", "skull");
            Body(1, "SKIN_BODY_1", "upper neck");
            Body(2, "SKIN_BODY_2", "mid neck");
            Body(3, "SKIN_BODY_3", "neck base");
            Body(4, "SKIN_BODY_4", "chest");
            Body(5, "SKIN_BODY_5", "behind the chest");
            Body(6, "SKIN_BODY_6", "waist");
            Body(7, "SKIN_BODY_7", "hips");
            Body(8, "SKIN_BODY_8", "tail root");
            Body(9, "SKIN_BODY_9", "tail");

            const string M = "Walk";
            Num("WALK_SPEED", M, "speed", 0.05f, 3f, p => p.walk.speed, (p, v) => p.walk.speed = v);
            Num("WALK_TURN_RATE", M, "turn rate (deg/s)", 5f, 360f, p => p.walk.turnRateDeg, (p, v) => p.walk.turnRateDeg = v);
            Num("WALK_ACCEL", M, "acceleration", 0.1f, 10f, p => p.walk.accel, (p, v) => p.walk.accel = v);

            const string Y = "Flight";
            Num("FLY_CRUISE_SPEED", Y, "cruise speed", 0.5f, 15f, p => p.fly.spec.cruiseSpeed, (p, v) => p.fly.spec.cruiseSpeed = v);
            Num("FLY_MIN_SPEED", Y, "min speed", 0.1f, 15f, p => p.fly.spec.minSpeed, (p, v) => p.fly.spec.minSpeed = v);
            Num("FLY_MAX_SPEED", Y, "max speed", 0.5f, 30f, p => p.fly.spec.maxSpeed, (p, v) => p.fly.spec.maxSpeed = v);
            Num("FLY_K_LIFT", Y, "glide lift", 0f, 2f, p => p.fly.spec.kLift, (p, v) => p.fly.spec.kLift = v);
            Num("FLY_AMPLITUDE_MIN", Y, "weakest beat amplitude", 0.05f, 1.5f, p => p.fly.spec.amplitudeMin, (p, v) => p.fly.spec.amplitudeMin = v);
            Num("FLY_STROKE_RATE_MIN", Y, "slowest beat (Hz)", 0.2f, 10f, p => p.fly.spec.strokeRateMin, (p, v) => p.fly.spec.strokeRateMin = v);
            Num("FLY_MAX_BANK", Y, "max bank (deg)", 0f, 80f, p => p.fly.spec.maxBankDeg, (p, v) => p.fly.spec.maxBankDeg = v);
            Num("FLY_GLIDE_ALPHA", Y, "glide alpha (deg)", 0f, 30f, p => p.fly.spec.glideAlphaDeg, (p, v) => p.fly.spec.glideAlphaDeg = v);
            Num("FLY_FLARE_ALPHA", Y, "flare alpha (deg)", 0f, 90f, p => p.fly.spec.flareAlphaDeg, (p, v) => p.fly.spec.flareAlphaDeg = v);
            Num("FLY_LAUNCH_SPEED", Y, "launch speed", 0.1f, 10f, p => p.fly.spec.launchSpeed, (p, v) => p.fly.spec.launchSpeed = v);
            Num("FLY_FLARE_DISTANCE", Y, "flare distance", 0.1f, 10f, p => p.fly.spec.flareDistance, (p, v) => p.fly.spec.flareDistance = v);
            Num("FLY_MIN_ALTITUDE", Y, "min altitude", 0f, 10f, p => p.fly.spec.minAltitude, (p, v) => p.fly.spec.minAltitude = v);
            Num("FLY_CRUISE_ALTITUDE", Y, "cruise altitude (fraction)", 0f, 1f, p => p.fly.spec.cruiseAltitudeFrac, (p, v) => p.fly.spec.cruiseAltitudeFrac = v);
            Num("FLY_HEAD_STABILISE", Y, "head stabilise (s)", 0f, 5f, p => p.fly.spec.headStabilise, (p, v) => p.fly.spec.headStabilise = v);
            Num("FLY_AIR_NECK_STANCE", Y, "air neck stance", 0f, 1f, p => p.fly.spec.airNeckStance, (p, v) => p.fly.spec.airNeckStance = v);
            Num("FLY_AIR_LEVEL", Y, "air level (0 pitches .. 1 level)", 0f, 1f, p => p.fly.spec.airLevel, (p, v) => p.fly.spec.airLevel = v);

            const string L = "Launch";
            Num("LAUNCH_CROUCH_SECONDS", L, "crouch (s)", 0.05f, 2f, p => p.launch.crouchSeconds, (p, v) => p.launch.crouchSeconds = v);
            Num("LAUNCH_CROUCH_DEPTH", L, "crouch depth", 0f, 0.5f, p => p.launch.crouchDepth, (p, v) => p.launch.crouchDepth = v);
            Num("LAUNCH_VAULT_SPEED", L, "vault speed", 0.1f, 15f, p => p.launch.vaultSpeed, (p, v) => p.launch.vaultSpeed = v);
            // rev 3 task 4: the staged, struggling launch (QuadLaunch staged; the vault speed is then unused)
            Num("LAUNCH_RUN_STRIDES", L, "run-up strides (0 = none)", 0f, 8f, p => p.launch.runStrides, (p, v) => p.launch.runStrides = Mathf.RoundToInt(v));
            Num("LAUNCH_RUN_SPEED", L, "run-up top speed (x walk)", 1f, 4f, p => p.launch.runSpeed, (p, v) => p.launch.runSpeed = v);
            Num("LAUNCH_PUSH_UP", L, "forearm push: chest up (m/s)", 0f, 6f, p => p.launch.pushUp, (p, v) => p.launch.pushUp = v);
            Num("LAUNCH_PUSH_FORWARD", L, "forearm push: forward (m/s)", 0f, 6f, p => p.launch.pushForward, (p, v) => p.launch.pushForward = v);
            Num("LAUNCH_KICK_UP", L, "hind kick: up (m/s)", 0f, 6f, p => p.launch.kickUp, (p, v) => p.launch.kickUp = v);
            Num("LAUNCH_KICK_FORWARD", L, "hind kick: forward (m/s)", 0f, 6f, p => p.launch.kickForward, (p, v) => p.launch.kickForward = v);
            Num("LAUNCH_HIND_DELAY", L, "hind feet leave after (s)", 0.05f, 1.5f, p => p.launch.hindDelay, (p, v) => p.launch.hindDelay = v);
            Num("LAUNCH_BEAT_BOOST", L, "first beats' rate (x)", 1f, 4f, p => p.launch.beatBoost, (p, v) => p.launch.beatBoost = v);
            Num("LAUNCH_BEAT_BOOST_SECONDS", L, "rapid beats last (s)", 0f, 5f, p => p.launch.beatBoostSeconds, (p, v) => p.launch.beatBoostSeconds = v);

            const string D = "Landing";
            Num("LAND_RISE", D, "chest held up while the hind feet land", 0f, 1f, p => p.fly.spec.heavyRise, (p, v) => p.fly.spec.heavyRise = v);
            Num("LAND_DIP", D, "chest dip after the fall", 0f, 0.5f, p => p.fly.spec.heavyDip, (p, v) => p.fly.spec.heavyDip = v);
            Num("LAND_BRAKE", D, "flare air brake (m/s2)", 0f, 20f, p => p.fly.spec.heavyBrake, (p, v) => p.fly.spec.heavyBrake = v);
        }

        // One AttachedChain's tunables (Vesper.py: attached_chain(...)'s arguments). RADII also sets rootRadius / tipRadius.
        public const int ChainPoints = 9;   // Vesper's chains: 8 segments, a rest point per joint

        static void Chain(string id, string G, string points, string hz, string damp, string airStiff, string airDamp, string radii, string gravity, string bend)
        {
            for (int i = 0; i < ChainPoints; i++)
            {
                int k = i;
                List(points + k, G, "joint " + k + ": (mother joint, x, y, z in its frame)", 4, -1f, JointMax,
                     p => { RestPoint q = p.Chain(id).restPoints[k]; return new[] { (float)q.joint, q.offset.x, q.offset.y, q.offset.z }; },
                     (p, v) =>
                     {
                         AttachedChain a = p.Chain(id);
                         var q = new RestPoint { joint = Mathf.RoundToInt(v[0]), offset = new Vector3(v[1], v[2], v[3]) };
                         a.restPoints[k] = q;
                         // the ends are the first and the last point
                         if (k == 0) { a.at.joint = q.joint; a.at.offset = q.offset; }
                         if (k == a.restPoints.Length - 1 && a.endJoint >= 0) { a.endJoint = q.joint; a.endOffset = q.offset; }
                     });
            }
            Num(hz, G, "stiffness (Hz)", 0f, AttachedChain.MaxStiffnessHz, p => p.Chain(id).stiffnessHz, (p, v) => p.Chain(id).stiffnessHz = v);
            Num(damp, G, "damping (1/s)", 0f, AttachedChain.MaxDamping, p => p.Chain(id).damping, (p, v) => p.Chain(id).damping = v);
            Num(airStiff, G, "in the air: stiffness x", 0.05f, 20f, p => p.Chain(id).airStiffness, (p, v) => p.Chain(id).airStiffness = v);
            Num(airDamp, G, "in the air: damping x", 0.05f, 20f, p => p.Chain(id).airDamping, (p, v) => p.Chain(id).airDamping = v);
            List(radii, G, "joint radii", 9, 0f, 0.3f, p => p.Chain(id).radii,
                 (p, v) => { AttachedChain a = p.Chain(id); a.radii = v; a.rootRadius = v[0]; a.tipRadius = v[v.Length - 1]; });
            Num(gravity, G, "gravity share", 0f, 1f, p => p.Chain(id).gravity, (p, v) => p.Chain(id).gravity = v);
            Num(bend, G, "bend cone (deg)", 5f, 90f, p => p.Chain(id).maxBendDeg, (p, v) => p.Chain(id).maxBendDeg = v);
        }

        // One muscle mass's tunables (Vesper.py: mass(...)): its offset in its bone's frame, its semi-axes, its blend.
        static void Mass(int k, string label, string offset, string radii, string blend)
        {
            const string G = "Skin: muscle masses";
            Vec(offset, G, label + ": offset (bone frame)", -0.6f, 0.6f, p => p.skin.masses[k].offset, (p, v) => p.skin.masses[k].offset = v);
            Vec(radii, G, label + ": radii", 0.005f, 0.4f, p => p.skin.masses[k].radii, (p, v) => p.skin.masses[k].radii = v);
            Num(blend, G, label + ": blend", 0f, 0.3f, p => p.skin.masses[k].blend, (p, v) => p.skin.masses[k].blend = v);
        }

        // One body section's tunables (Vesper.py SKIN_BODY_<k>: width x, height x, lift m at its fixed joint).
        static void Body(int k, string name, string label)
        {
            Vec(name, "Skin: body sections", label + ": width x, height x, lift (m)", -0.2f, 3f,
                p => { BodySection q = p.skin.bodySections[k]; return new Vector3(q.width, q.height, q.lift); },
                (p, v) => { p.skin.bodySections[k].width = v.x; p.skin.bodySections[k].height = v.y; p.skin.bodySections[k].lift = v.z; });
        }

        // One limb profile's tunables (Vesper.py: profile(...)): its five depths, its side ratios at the two ends, its blend.
        static void Profile(int k, string label, string depths, string side, string blend)
        {
            const string G = "Skin: hind leg profiles";
            List(depths, G, label + ": front-back half depth (top, 1/4, 1/2, 3/4, bottom)", 5, 0.002f, 0.2f,
                 p => { LimbProfile q = p.skin.profiles[k]; return new[] { q.start, q.mid.x, q.mid.y, q.mid.z, q.end }; },
                 (p, v) => { p.skin.profiles[k].start = v[0]; p.skin.profiles[k].mid = new Vector3(v[1], v[2], v[3]); p.skin.profiles[k].end = v[4]; });
            Add(new Tunable(side, G, label + ": side width x depth (top, bottom)", TunableKind.List, 2, 0f, 4f,
                            p => new[] { p.skin.profiles[k].sideStart, p.skin.profiles[k].sideEnd },
                            (p, v) => { p.skin.profiles[k].sideStart = v[0]; p.skin.profiles[k].sideEnd = v[1]; }));
            if (blend != null) Num(blend, G, label + ": blend", 0f, 0.2f, p => p.skin.profiles[k].blend, (p, v) => p.skin.profiles[k].blend = v);
        }

        // ------------------------------------------------------------ table builders
        static void Add(Tunable t)
        {
            if (byName.ContainsKey(t.Name)) throw new InvalidOperationException("tunable " + t.Name + " twice");
            all.Add(t); byName[t.Name] = t;
        }

        static void Num(string name, string group, string label, float min, float max, Func<VesperParts, float> get, Action<VesperParts, float> set) =>
            Add(new Tunable(name, group, label, TunableKind.Number, 1, min, max, p => new[] { get(p) }, (p, v) => set(p, v[0])));

        static void Joint(string name, string group, string label, Func<VesperParts, int> get, Action<VesperParts, int> set) =>
            Add(new Tunable(name, group, label, TunableKind.Joint, 1, 0, JointMax, p => new[] { (float)get(p) }, (p, v) => set(p, Mathf.RoundToInt(v[0]))));

        static void Vec(string name, string group, string label, float min, float max, Func<VesperParts, Vector3> get, Action<VesperParts, Vector3> set) =>
            Add(new Tunable(name, group, label, TunableKind.Vector, 3, min, max, p => { Vector3 v = get(p); return new[] { v.x, v.y, v.z }; },
                            (p, v) => set(p, new Vector3(v[0], v[1], v[2]))));

        static void List(string name, string group, string label, int length, float min, float max, Func<VesperParts, float[]> get, Action<VesperParts, float[]> set) =>
            Add(new Tunable(name, group, label, TunableKind.List, length, min, max, p => (float[])get(p).Clone(), (p, v) => set(p, (float[])v.Clone())));

        // ------------------------------------------------------------ read / copy / apply

        // Every tunable's value in these parts and modules (the asset's own, or a copy's).
        // (Vesper stance 2026-10-28) the tunables Vesper.py sets per side as their mean plus the model's side difference: read
        // as the two sides' mean, written keeping each side's difference
        static readonly HashSet<string> perSide = new HashSet<string> { "ARM_SOCKET_X", "ARM_SOCKET_Y", "ARM_SOCKET_Z", "ARM_UPPER",
            "ARM_FOREARM", "ARM_REST_X", "ARM_REST_Z", "HIND_SOCKET", "HIND_THIGH", "HIND_SHIN", "HIND_HOCK", "HIND_REST", "TOE_LENGTH" };

        static float[] TryGet(Tunable t, VesperParts p)
        {
            try { return t.Get(p); }
            catch (NullReferenceException) { return new float[t.Length]; }   // a part switched off (a chain): zeros
        }

        public static Dictionary<string, float[]> Read(IList<CreaturePart> parts, IList<CreatureModule> modules)
        {
            var p = new VesperParts(parts, modules, ".R");
            var pl = new VesperParts(parts, modules, ".L");
            var d = new Dictionary<string, float[]>();
            foreach (Tunable t in all)
            {
                float[] v = TryGet(t, p);
                if (v == null || v.Length != t.Length) throw new InvalidOperationException($"Vesper Tuner: {t.Name} has {v?.Length ?? 0} values, the tuner knows {t.Length}");
                if (perSide.Contains(t.Name))
                {
                    float[] l = TryGet(t, pl);
                    for (int i = 0; i < v.Length; i++) v[i] = 0.5f * (v[i] + l[i]);
                }
                d[t.Name] = v;
            }
            return d;
        }

        // Clones of the asset's parts and modules: editing them never touches the asset (arrays and specs copied).
        public static void CopyInto(CreatureSpecies asset, List<CreaturePart> parts, List<CreatureModule> modules)
        {
            parts.Clear(); modules.Clear();
            foreach (CreaturePart p in asset.parts) parts.Add(p?.Clone());
            foreach (CreatureModule m in asset.modules)
            {
                CreatureModule c = m?.Clone();
                if (c is Fly f) f.spec = KitTypes.Memberwise(f.spec);
                modules.Add(c);
            }
        }

        // Writes these values (any subset, by name) into the parts and modules - a copy's - and derives what Vesper.py
        // derives from them. Unknown names are skipped (an old store); a value of the wrong length throws.
        public static void Apply(IList<CreaturePart> parts, IList<CreatureModule> modules, IReadOnlyDictionary<string, float[]> values)
        {
            var p = new VesperParts(parts, modules, ".R");
            var pl = new VesperParts(parts, modules, ".L");
            bool twoSides = !ReferenceEquals(p.arm, pl.arm);
            foreach (Tunable t in all)
            {
                if (!values.TryGetValue(t.Name, out float[] v)) continue;
                if (v == null || v.Length != t.Length) throw new ArgumentException($"{t.Name}: {v?.Length ?? 0} values, wants {t.Length}");
                try
                {
                    if (twoSides && perSide.Contains(t.Name))
                    {
                        // each side keeps its own difference from the two sides' mean (the model's asymmetric stance)
                        float[] r = t.Get(p), l = t.Get(pl), vr = new float[v.Length], vl = new float[v.Length];
                        for (int i = 0; i < v.Length; i++) { float m = 0.5f * (r[i] + l[i]); vr[i] = v[i] + (r[i] - m); vl[i] = v[i] + (l[i] - m); }
                        t.Set(p, vr);
                        t.Set(pl, vl);
                    }
                    else
                    {
                        t.Set(p, v);
                        if (twoSides) t.Set(pl, v);
                    }
                }
                catch (NullReferenceException) { }   // a part switched off (a chain)
            }
            // Vesper.py: the wing on the arm's joint, its glide wrist the socket + WING_WRIST; the toes on the hind leg's socket
            foreach (VesperParts q in twoSides ? new[] { p, pl } : new[] { p })
            {
                q.wing.at.joint = q.arm.at.joint;
                q.wing.spec.restTip = q.arm.at.offset + q.wrist;
                q.toes.at.joint = q.hind.at.joint;
                q.toes.at.offset = q.hind.at.offset;
            }
        }
    }
}
