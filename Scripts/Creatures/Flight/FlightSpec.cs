using System;
using UnityEngine;

// Flight data of a winged species (design 2026-10-17-winged-serpent-design.md, section 2). Standalone in
// Phase A; Phase B adds `public FlightSpec flight;` to CreatureSpecies (null = cannot fly).
//
// Every value is authored at scale 1 and follows Froude similarity (FlightModel): lengths x scale, times
// and speeds x sqrt(scale), accelerations unchanged. The defaults are the designer's numpy prototype
// (wyvern_proto/proto.py: m = 6 kg, kW = 2.2, kL = 0.12, kD = 0.06), divided by the mass so the air plant
// is mass-independent: kGrip = 2 kW / m, kLift = kL / m, kDrag = kD / m.
[Serializable]
public class FlightSpec
{
    [Header("Speed")]
    public float cruiseSpeed = 5f;          // m/s at scale 1
    public float minSpeed = 3f, maxSpeed = 8f;

    [Header("Air plant")]
    [Tooltip("Per-wing grip rate kappa = kGrip x area x max(|v|, vGripMin) / scale (1/s). Grip fraction per sub-step = kappa h / (1 + kappa h); 1 = a planted foot.")]
    public float kGrip = 0.73333f;
    public float vGripMin = 3f;             // m/s at scale 1
    public float kLift = 0.02f;             // glide lift accel = kLift (1 - fold) v_fwd^2 / scale
    public float kDrag = 0.01f;             // parasitic drag accel = kDrag |v| v / scale
    public float upstrokeArea = 0.15f;      // feathered upstroke: area fraction (x (1 - fold))
    public float featherDeg = 8.6f;         // upstroke normal tilted back by this

    [Header("Controller")]
    public float climbGain = 0.6f;          // per metre of altitude error (/ scale)
    public float climbDamping = 0.5f;       // per m/s of vertical speed (/ sqrt(scale))
    public float climbIntegral = 0.8f;      // per metre-second of altitude error (Froude-scaled); 0 = PD only (the prototype)
    public float climbIntegralLimit = 0.3f; // cap on the integral's share of the climb demand
    public float thrustGain = 0.5f;         // per m/s of speed error (/ sqrt(scale))
    public float demandFloor = 0.25f;       // minimum stroke demand unless descending hard
    public float descendCutoff = -0.6f;     // climb demand below this drops the floor (glide down)
    public float glideDemand = 0.05f;       // below this the wings are held spread (glide)
    public float amplitudeMin = 0.3f;       // stroke amplitude (fraction of the comfort band) at zero demand
    public float strokeRateMin = 2f, strokeRateMax = 8f; // downstroke angular rate, rad/s at scale 1
    public float glideRelax = 6f;           // 1/s: held wings return to the rest angle

    [Header("Banking")]
    public float maxBankDeg = 35f;
    public float bankGain = 3f;           // stroke asymmetry per radian of bank error
    public float bankDamping = 0.5f;       // stroke asymmetry per rad/s of roll rate (x sqrt(scale))
    public float maxAsymmetry = 0.4f;       // left/right amplitude asymmetry cap
    public float rollGain = 0.7f;          // roll accel (rad/s^2) per m/s^2 of left-right push difference (x scale)
    public float rollDamping = 4f;          // 1/s: dihedral + aerodynamic roll damping (/ sqrt(scale))

    [Header("Phase B: launch, glide, landing, altitude")]
    public float glideAlphaDeg = 6f, flareAlphaDeg = 45f;
    public float launchSpeed = 3.5f;
    public float flareDistance = 3f;
    public float minAltitude = 1.5f;
    [Range(0f, 1f)] public float cruiseAltitudeFrac = 0.6f;

    [Header("Air chain")]
    public float airUndulationDeg = 14.3f;  // leader-direction yaw wave behind the girdle (flying snake)
    public float airUndulationHz = 1.2f;
    public float tailSag = 0.3f;            // m/s at the tail end (x sqrt(scale)), falls off toward the girdle
    public float headStabilise = 0.15f;     // s: time constant of the head target's 2nd-order low-pass (x sqrt(scale))
    [Tooltip("The air chain's head target and trunk lead held steady and near the girdle: the head stabiliser low-passes only the vertical (the beat's bob) over headStabilise and the horizontal (turns) over at most 0.15 s, its smoothed girdle stays within a quarter of the neck's length of the real one, the target's direction at most 40 deg off the trunk's line; the trunk leads along the girdle's velocity low-passed over 0.15 s. Without it a long headStabilise trailed a turn by metres (Vesper: the target 14 m behind a 4.4 m neck) and the containment's cut of the outward speed swung the trunk up to 62 deg in one tick: the bend-limited neck flipped and the head jumped up to 7.45 m in one tick (the Apex 4.3 m, Hexadrake and WingedSerpent 0.7 m on a 0.5 m neck). Each neck joint's aim is also kept at least half a segment ahead of it (its sideways part faded out as it falls behind): a head target swept past the head, inside the neck's reach, left the bend cones to pick a side from a near-backward aim and the neck's front flipped side to side tick by tick (Vesper 0.5-0.7 m a tick). The twisting chain (AirTwist) ignores it. Off = the shipped air chain.")]
    public bool headStabiliseBounded;
    [Tooltip("The air chain's trunk (and its head target's direction) turns toward the flight direction at most 1.5 x the fastest coordinated turn (g tan maxBankDeg / minSpeed; Vesper: 2.6 rad/s at scale 4), above any turn the flight model flies. Only an impossible reversal is slowed: the containment's cut of the outward speed and the turn after it reversed the flight within ~0.3 s, the trunk followed in a few ticks and the head swung up to 3 m in one tick. A mitigation of that symptom; FlightSpec.containTurns removes the cause. The twisting chain (AirTwist) ignores it. Off = the shipped air chain.")]
    public bool trunkTurnBounded;
    [Tooltip("Share of the stance's neck shape the air chain keeps (for a species bound at its stance, CreatureSpecies.restAtSpacing - FlowBody.restAtStance): each neck joint's bend limit is taken around this share of its bend in the stance (CreatureSim.RestRun's layout), so a steeply raised neck lowers toward the flight line (the head target stays on it) by at most its bend limits and its skin never bends further from the bind than they allow. 0 = the shipped chain (the limits around a straight neck). The twisting chain (FlightSpec.twist, AirTwist) ignores it.")]
    [Range(0f, 1f)] public float airNeckStance;
    [Tooltip("(opt-in, 2026-10-30) Share of the stance's trunk shape (behind the girdle: a hump, a back falling to the hips) the air chain keeps, for a species bound at its stance: each trunk joint's cone is centred on that share of its stance bend (pitched in the banked sagittal plane) and narrowed by it (the bend limit less that share of the stance bend), so the trunk flies in its standing profile instead of trailing straight behind the girdle - straightened, a hump bound with 30 deg rest bends at ~9 cm spacing folded its skin. 0 = the shipped chain (the trunk's cones around the segment before). The twisting chain (AirTwist) ignores it.")]
    [Range(0f, 1f)] public float airTrunkStance;
    [Tooltip("(opt-in, 2026-10-30) The neck's cones (airNeckStance) narrowed as the trunk's (airTrunkStance): each one's limit less the share of the stance bend it is centred on, so at share 1 the neck flies in its standing shape within the bend limits' margin over it (a neck's S and the front of a hump bound at their stance: the full limit around the stance let the head target pull them straight, 20-30 deg from the bind, and the chest's skin folded). Off = the cones as wide as the bend limits.")]
    public bool airStanceNarrow;
    [Tooltip("Launching, the head turns with its rising neck (blended in by the head's air weight) instead of keeping the walking heading until the air takes over: a raised neck's front folded over the level head. Off = the shipped launch.")]
    public bool launchHeadOnNeck;
    [Tooltip("A touchdown on the ground starts the walking body at its stance (the girdle where it is, the other joints laid along the heading at their clearances, each segment spacing long: CreatureSim.RestRun's layout) instead of at the hovering pose, which the walking chain then hauled up to a steeply raised neck's clearances in a few ticks (the chest kinked, a neck segment tipped over). The eased touchdown carries the hovering body there. Off = the shipped touchdown.")]
    public bool touchdownAtStance;
    [Tooltip("Launching, the trunk and tail behind the girdle are handed to the air chain segment by segment: each segment's direction is turned from the walking body's toward the air chain's by its air weight, from the blended girdle back (exact lengths), instead of lerping the two bodies' joint positions. A tail curled from a circling walk (or standing after one) lies far from the air chain's tail trailing the vault; the position blend between them shortened segments to nothing and re-lengthening folded the tail back on itself (bends up to 178 deg). WARNING: it also changes the hips' and the hind limbs' frames at launch (the tail bones get transported frames) - on WingedSerpent the limb inversions in launch rose from 46 to 116 with it on; check a species' limbs (PoseSweep) before turning it on. Off = the shipped launch.")]
    public bool launchTailBySegment;
    [Tooltip("(opt-in, 2026-10-30) Launching, the neck ahead of the girdle is handed to the air chain segment by segment as launchTailBySegment hands the trunk: each neck segment's direction turned from the walking neck's toward the air chain's by its joint's air weight, from the blended girdle forward (exact lengths), instead of lerping the two necks' joint positions and re-lengthening them (a neck's S bound at its stance zigzagged 60-75 deg at joints 8-9 for ~0.5 s). Off = the shipped launch.")]
    public bool launchNeckBySegment;
    [Tooltip("A touchdown's first frame shows the hovering body (where its eased blend starts), not the body the walking state restarts from. A touchdown begun on a tick's last sub-step showed that body for one tick - laid along a perch with the girdle on its point, or (touchdownAtStance) at the stance - and the blend carried it back the next tick: on a rock perch the girdle jumped 1.6-4.3 m there and back, on open ground Vesper's head 2.1 m. Through the touchdown the shown body also moves at most 3 body lengths per second x sqrt(scale) joint by joint (the girdle free): the together blend swung a tail held up behind the descending flyer down over a rock's edge through 120-180 deg in 0.6 of the touchdown, its tip 0.5-0.6 m a tick (Vesper; 0.05 L = 0.62 m). That cap is a mitigation - a velocity clamp on the shown joints (lengths restored from the girdle), not the cause's fix: the blend's slerp axis still flips where a segment's hover and walking directions are nearly opposite, the clamp only turns it into a fast sweep. Off = the shipped touchdown.")]
    public bool touchdownFromHover;
    [Tooltip("A perch landing asked for without an axis (CreatureFlight.Land(point, source): a rock's top) keeps the obstacle avoidance's perch tube (FlightAvoidance.SetPerch) along the heading it was approached on, as a branch perch keeps it along its axis. Without it the tube was cleared every sub-step (the axis is zero) and the rock's top beyond 0.9 m x s of the landing point could turn the final away. Off = the shipped avoidance.")]
    public bool perchTubeOnApproach;
    [Tooltip("Perched, a run of joints hanging past the edge of the support (CreatureFlight.Drape: a tail over a rock's edge) pitches down in each segment's own vertical plane (its walked heading) instead of all in the plane of the one segment before the edge. That plane was taken afresh every sub-step: when the edge moved to another joint, or that segment stood nearly vertical over the edge (its heading flipping), the whole hanging run swung about the edge - on a rock perch Vesper's tail tip whipped 5.7-7.3 m in one tick. The joints past the edge (hanging, lying on the ground again past the hanging run, or supported again after hanging) also move at most 3 body lengths per second x sqrt(scale) a sub-step until they are settled: the edge or the run's end moving to another joint relaid the whole run behind it at once (over a rock's corner the tail 0.5-1.4 m in a tick). That cap is a mitigation - a velocity clamp on the draped joints, not the cause's fix: the drape is still not continuous in where its edge falls, the clamp only turns an edge change into a fast sweep. Off = the shipped drape.")]
    public bool drapeOwnHeading;
    [Tooltip("With drapeOwnHeading: a hanging joint held back by the drape's step cap is laid again at its segment's length from the joint before it (along the capped direction), so the capped run keeps its lengths. Without it the capped joints' lengths were off and the length restore after the drape (from the head) relaid the run behind them: on a long tail hanging from a rock's edge to the floor the restore's shifts added up down the run, a wave whipping the tail tip 0.75-0.96 m in a tick past the cap (Vesper rev 2's 21-joint tail; 0.36-0.53 m with it). A mitigation, like the cap: the relay at segment length is not capped again, so a relaid joint can move further than the step cap (StepCap) in a sub-step, and the drape is still not continuous in where its edge falls. Off = the shipped drape.")]
    public bool drapeCapKeepsLength;
    [Tooltip("Perched and standing (a perch touchdown, or on the perch with Halt), the head and neck held out past the support's edge keep the support's ground (each joint ahead of the girdle whose ground falls away is raised to the ground of the joint behind it) instead of being grounded on the floor below. Without it the head came down to the floor, the length restore dragged the neck after it, the neck's probes then took the floor rather than the rock's top, and within about a second the whole body sank into the rock (Vesper's girdle from 4.07 to 1.72 m on a 2 m rock). Off = the shipped perch.")]
    public bool perchFrontLevel;
    [Tooltip("In the air a rise of the ground floor itself (the girdle is kept its clearance above the surface below it; that surface jumped up) lifts the girdle at most 4 m/s x sqrt(scale) instead of at once; the girdle's own descent onto the floor is still stopped at once. Flown low past a rock's edge (a launch beside it, a low pass), the surface below jumps by the rock's height and the girdle was snapped up by it in one sub-step: Vesper's whole body 1.4-1.5 m in one tick. Off = the shipped floor.")]
    public bool floorLiftEased;
    [Tooltip("Near the containment's safe radius an outward flight is turned along the wall at the coordinated turn rate (g tan maxBankDeg / v), begun when the radial room left is what that turn needs to come round to the tangent; the speed is kept, only its direction turns. Without it the containment cut the outward speed (up to 90 deg in one sub-step) and the wall turn reversed what was left within ~0.3 s, far tighter than the flyer's turn: the body, following the velocity, flew sideways or tail first for seconds (Vesper: +z 5 m/s to -z 3.4 m/s). Off = the shipped containment.")]
    public bool containTurns;

    [Header("Obstacle avoidance (FlightAvoidance)")]
    [Tooltip("s at scale 1: predicted flight paths this far ahead are swept by rays against real geometry (bark, rocks) and the turn is changed early when one is blocked. 0 = off.")]
    public float avoidLookahead = 0f;
    [Tooltip("m at scale 1: clearance kept beyond the wing tips.")]
    public float avoidMargin = 0.35f;

    [Header("Trees (perching, climbing)")]
    [Tooltip("Perched on a branch or rock top, the feet close round it (CreatureLegs.Grip): rest points that find no support move in toward the spine until they are on the perch. Off = the walking rest points.")]
    public bool perchGrip = false;
    [Tooltip("m at scale 1: the thinnest branch chosen as a perch (its curvature radius; obstacle avoidance on).")]
    public float perchMinRadius = 0.06f;

    [Header("Steering")]
    [Tooltip("Turn rate per radian of heading error when steering to a point, / sqrt(scale) (0 = 0.9). A long, slow-rolling flyer needs more to line up a landing in its aviary.")]
    public float pursuitGain;
    public float PursuitGain => pursuitGain > 0f ? pursuitGain : 0.9f;

    [Header("Hind legs in the air")]
    [Tooltip("Tucked hind legs: the foot's direction from the hip in the girdle frame is (out x side, -down, -1); out 0 = 0.25. A larger out spreads the trailing legs into a rear lift surface (Microraptor, the dragon's finned legs).")]
    public float legTuckOut;
    [Tooltip("... its downward share (0 = 0.35): small = the legs trail level behind the body.")]
    public float legTuckDown;
    [Tooltip("... the foot at this fraction of the leg's reach (0 = 0.8): near 1 = the legs stretched straight back.")]
    public float legTuckReach;
    [Tooltip("Trail, then reach to land (opt-in; replaces the tuck): in the air the hind legs trail straight back along the tail line - the hip extended, the knee nearly straight, the feet pointed - and in the flare and the touchdown they swing forward and spread to reach for the ground, eased over legReachTime (in front by the touchdown); after a launch's kick they go back to the trail. Off = the tuck (legTuck*).")]
    public bool legTrail;
    [Tooltip("legTrail: the trailing foot (the hock) at this fraction of the leg's reach (0 = 0.97: nearly straight).")]
    public float legTrailReach;
    [Tooltip("legTrail: the trail's direction is the tail line plus this much out (x side, girdle frame; 0 = 0.12) ...")]
    public float legTrailOut;
    [Tooltip("... and this much down (0 = 0.08): the legs run beside and under the tail root, not into it.")]
    public float legTrailDown;
    [Tooltip("legTrail: deg the trailing foot is pointed (plantar-flexed) past the leg's line (0 = 40).")]
    public float legTrailPointDeg;
    [Tooltip("legTrail: the landing reach's direction, deg forward of straight down (0 = 35) ...")]
    public float legLandAngleDeg;
    [Tooltip("... spread out to the side by this share (0 = 0.35) ...")]
    public float legLandSpread;
    [Tooltip("... the foot at this fraction of the leg's reach (0 = 0.9).")]
    public float legLandReach;
    [Tooltip("legTrail: seconds (x sqrt scale) the swing between the trail and the landing reach takes (0 = 0.5).")]
    public float legReachTime;
    [Tooltip("legTrail: the legs' weight (opt-in; 0 = off, rigid): each foot a damped spring about its trail / reach pose at this frequency (Hz, / sqrt scale), driven by the pose's own acceleration - turns, pitch, the beat's heave and gusts swing the legs, which settle back.")]
    public float legSwingHz;
    [Tooltip("legSwingHz: the damping ratio (0 = 0.3; 1 = no overshoot).")]
    public float legSwingDamping;
    [Tooltip("legSwingHz: the swing at most this x the leg's length (0 = 0.35).")]
    public float legSwingMax;
    [Tooltip("legSwingHz: how strongly the body's acceleration drives the swing (0 = 1: a free pendulum's lag).")]
    public float legSwingGain;
    public float LegSwingDamping => legSwingDamping > 0f ? legSwingDamping : 0.3f;
    public float LegSwingMax => legSwingMax > 0f ? legSwingMax : 0.35f;
    public float LegSwingGain => legSwingGain > 0f ? legSwingGain : 1f;
    public float LegTrailReach => legTrailReach > 0f ? legTrailReach : 0.97f;
    public float LegTrailOut => legTrailOut > 0f ? legTrailOut : 0.12f;
    public float LegTrailDown => legTrailDown > 0f ? legTrailDown : 0.08f;
    public float LegTrailPointDeg => legTrailPointDeg > 0f ? legTrailPointDeg : 40f;
    public float LegLandAngleDeg => legLandAngleDeg > 0f ? legLandAngleDeg : 35f;
    public float LegLandSpread => legLandSpread > 0f ? legLandSpread : 0.35f;
    public float LegLandReach => legLandReach > 0f ? legLandReach : 0.9f;
    public float LegReachTime => legReachTime > 0f ? legReachTime : 0.5f;
    [Tooltip("The hind legs keep their standing shape in the air (opt-in; replaces the tuck and the trail): each hind leg is its standing pose - the knee, the hock and the foot as the rest stance holds them in the hip's frame - turned about the hip by legAirTuckDeg and flexed by legAirFoldDeg at the knee and the hock, so a digitigrade leg's knee-forward / hock-back zig-zag stays as it walks instead of being re-solved toward a trail or tuck target. Launching and touching down each segment turns from the walked leg's direction to the air pose's by the hip's air weight (exact lengths: no pop); the flare's landing reach (legReachTime) swings the tuck back to the stance. With legTrail + legSwingHz the legs' weight swings the whole leg about the hip. Off = the tuck / trail.")]
    public bool legAirStance;
    [Tooltip("legAirStance: deg the whole standing leg is swung back about the hip's side axis in the air (the feet toward the tail; 0 = hanging as it stands).")]
    public float legAirTuckDeg;
    [Tooltip("legAirStance: deg the knee and the hock each flex beyond their standing angles in the air (the leg pulled up a little; 0 = the standing angles).")]
    public float legAirFoldDeg;
    [Tooltip("legAirStance: the hind legs fold tight and streamlined in the air instead (opt-in; replaces legAirTuckDeg / legAirFoldDeg, the legs' swing and the turn out that kept a swung-back thigh clear of the body): the thigh laid back along the tail's base (legFoldThighDeg below it, legFoldOutDeg out from it), the knee closed to legFoldKneeDeg (the shin folded up against the thigh), the hock closed to legFoldHockDeg (the metatarsus folded back along it), the toes pointing back past the metatarsus by legFoldToeDeg - a bird's or a pterosaur's tuck, each joint still bent its standing way. The legs fold over legFoldSeconds once the hind feet have left the ground and unfold to their standing shape over the flare's landing reach (legReachTime), so the feet reach for the ground before the touchdown. Off = legAirTuckDeg / legAirFoldDeg.")]
    public bool legAirFold;
    [Tooltip("legAirFold: deg the thigh points down from the tail's base line (0 = along it).")]
    public float legFoldThighDeg;
    [Tooltip("legAirFold: deg the thigh points out from the body's side (0 = straight back beside the tail; < 0 = in, under the tail).")]
    public float legFoldOutDeg;
    [Tooltip("legAirFold: the knee's angle in the air, deg between the thigh and the shin (small = folded tight; 0 = 35).")]
    public float legFoldKneeDeg;
    [Tooltip("legAirFold: the hock's angle in the air, deg between the shin and the metatarsus (small = folded tight; 0 = 35).")]
    public float legFoldHockDeg;
    [Tooltip("legAirFold: deg the toes curl down past the metatarsus's line (0 = pointing straight back along it).")]
    public float legFoldToeDeg;
    [Tooltip("legAirFold: deg the fold's plane is rolled about the thigh, the shin and the foot turned in toward the body (a thigh turned out to clear the hip keeps its lower leg beside the tail; 0 = upright).")]
    public float legFoldRollDeg;
    [Tooltip("legAirFold: seconds (x sqrt scale) the fold takes once the hind feet have left the ground (0 = 0.5).")]
    public float legFoldSeconds;
    [Tooltip("legAirFold: share (0..1) the fold's back line follows the tail's base (the hip joint to three joints behind it; its rise and fall in the hips' vertical plane, so the legs stay mirror images) instead of the hips' own back: the tucked legs stay along the tail as it lifts.")]
    [Range(0f, 1f)] public float legFoldTail;
    [Tooltip("(opt-in, 2026-10-30) A launch heads where the trunk faces (the line from the hind girdle to the front one), not where the head looks: a head turned in a glance (LivelySpike's look-around, the head lead into a turn) sent a staged launch up to 30 deg off the trunk's line, so the trunk slid sideways over its planted hind feet - a foot ended under the tail, a thigh up through the flank. Also the run-up's direction. Off = the head's heading.")]
    public bool launchTrunkHeading;
    [Tooltip("(opt-in, 2026-10-30; legAirStance) A staged launch draws the hind legs from their own plant, not from the gait's leg state: while planted, the metatarsus and the foot frame stay as they were at the forearm push (the foot stays on its plant); once released, the leg leaves the shape it was last drawn in (held in the hips' frame) for the fold. Without it the walking gait, still running under the launch, re-solved its hock in the hips' frame the trunk's pitch had turned up 50-70 deg: the planted foot's metatarsus swung in under the tail, and after the release the legs blended from that leg. Off = the gait's leg.")]
    public bool launchLegHold;
    [Tooltip("(opt-in, 2026-10-30) A staged launch holds the walking body under the vault where it stands - its head is not steered toward the brain's target (the flight's goal, often off to one side or behind) - until the launch is over. Steered there, the walking chain turned and buckled under the launch, swinging the tail 20-50 cm sideways through a planted hind leg and the folding feet. Off = steered.")]
    public bool launchGroundHalt;
    [Tooltip("(opt-in, 2026-10-30) A staged launch straightens the tail behind the hips onto the launch's line (its sideways bends taken out by this share, 0..1, eased in with the kick; exact lengths): a tail curved to one side by the walk's path or its swing lay over the hind foot planted on that side, the leg kicking back through it. 0 = off.")]
    [Range(0f, 1f)] public float launchTailStraight;
    public float LegFoldKneeDeg => legFoldKneeDeg > 0f ? legFoldKneeDeg : 35f;
    public float LegFoldHockDeg => legFoldHockDeg > 0f ? legFoldHockDeg : 35f;
    public float LegFoldSeconds => legFoldSeconds > 0f ? legFoldSeconds : 0.5f;
    [Header("Short bodies")]
    [Tooltip("Touchdown eases the whole body onto the ground at once instead of hips and tail first: a short deep trunk (a pterosaur's), where the per-joint lag bent it 90 deg between neighbouring joints. Off = the shipped ease.")]
    public bool touchdownTogether;
    [Tooltip("Share of the flight path's climb or descent the trunk ignores in the air (0 = it trails the path, the shipped chain; 1 = the trunk stays level): a short-bodied flyer glides and flares with its body level instead of hanging along the path.")]
    [Range(0f, 1f)] public float airLevel;
    [Tooltip("Gliding, the descent's energy goes into the forward speed (the lift tilts forward down a sinking path): a soarer keeps its speed and lift down a long glide. Off = the shipped model (a glide only loses speed to drag).")]
    public bool glideEnergy;
    [Tooltip("With glideEnergy: on a landing approach a glide gains speed from its descent only up to the approach's speed goal, so its turns stay tight enough for a final (a fast glider circled its point inside the flare distance for minutes). Off = the shipped model.")]
    public bool approachBleedsSpeed;
    [Tooltip("A planned final's racetrack (avoidance on: the lane beside the final, the turn in, the final) turns in steadily: when the lane ends (the runway behind it, or the wall near) the final's height gate is judged at once with the turned-in threshold, not the lane's stricter climb-before-turning-in one, and a turn in forced by the wall goes back out on the lane only from the runway (too close to the point), not for being low. Without it a flyer below the lane's threshold (a heavy flyer sinking 2-3 m under its approach height in the racetrack's banked turns: Vesper) was sent out and turned back in every tick while the wall was near - its lap count rising 60 a second, so every gate relaxed at once - and never started a final, or started one metres off its line and went round from the flare: FlightBrain's landing searched for its final for the whole 90 s x sqrt s timeout (Vesper seed 1). Off = the shipped racetrack.")]
    public bool laneTurnInSteady;
    [Tooltip("A planned final's racetrack (CreatureFlight.PlanHold: the turn-in circle onto the final's line and the lane two radii beside it) is sized for the turn the landing's L1 guidance flies at the approach speed - half its look-ahead, about 1.7 x the ideal coordinated radius - instead of the ideal one; the brain's check that it fits the safe disc (FlightBrain.FinalClear, CommandBrain's) checks that circle. Without it the turn in from the lane overshot the final's line and was still turning when it reached the flare distance, so it went back out on the lane, lap after lap (Vesper, FlightBrain: 3 of 6 seeds timed a landing out after 90 s x sqrt s). Off = the shipped racetrack.")]
    public bool holdAtFlownTurn;
    [Header("Heavy landing (opt-in)")]
    [Tooltip("A heavy, staged landing on open ground (Vesper; a perch keeps the shipped landing): the flare brakes hard (an air brake of heavyBrake m/s^2 on the horizontal speed; the touchdown waits until the speed is at most 0.35 x the final's, or the flare has run 1.5 s x sqrt s) and the touchdown is staged - the hind body and the hind feet come down first while the chest is held heavyRise above its stance with the wings still raised in the flare; then the front falls under gravity onto the wing wrists (the arms handed to the legs and the wings folded during the fall), the chest dips heavyDip below its stance and settles back critically damped (never above the stance). The chest is pitched about the hips (exact segment lengths); on open ground the touchdown's horizontal speed is carried and eased out instead of stopped in a tick; braked, a flare swinging more than 25 deg off its line touches down where it is (the brake stops it short of the point; crawling on, the line's hold swung it off its line and it went round, again and again). Off = the shipped landing.")]
    public bool heavyLanding;
    [Tooltip("heavyLanding: the chest held this high (m at scale 1) above its stance while the hind feet come down (0 = 0.25).")]
    public float heavyRise;
    [Tooltip("heavyLanding: the chest's compression dip below its stance after the fall (m at scale 1; 0 = 0.07).")]
    public float heavyDip;
    [Tooltip("heavyLanding: the flare's air brake on the horizontal speed (m/s^2, unscaled: Froude; 0 = 5).")]
    public float heavyBrake;
    public float HeavyRise => heavyRise > 0f ? heavyRise : 0.25f;
    public float HeavyDip => heavyDip > 0f ? heavyDip : 0.07f;
    public float HeavyBrake => heavyBrake > 0f ? heavyBrake : 5f;
    public float LegTuckOut => legTuckOut > 0f ? legTuckOut : 0.25f;
    public float LegTuckDown => legTuckDown > 0f ? legTuckDown : 0.35f;
    public float LegTuckReach => legTuckReach > 0f ? legTuckReach : 0.8f;

    // Twisting air chain (AirTwist, Chinese-dragon flight): the body follows the head's own path through the
    // air, which swims in 3D S-curves and corkscrews; the roll travels head to tail. Off (all zero) for every
    // species that does not set it (the kit's Fly.twist fills it at compose): the air chain above is unchanged.
    [NonSerialized] public AirTwistSpec twist;
    // Filled at compose by the kit's modules (0 = off; never serialized here): QuadLaunch's crouch (s at scale 1) and
    // its depth (m), the vault's upward speed (m/s at scale 1; 0 = the shipped 2.4), and SkyHunt's soaring height (m at
    // scale 1 over the ground: the aviary is made at least this tall, AviarySizing).
    [NonSerialized] public float launchCrouch, launchCrouchDepth, vaultSpeed, soarCeiling;
    // QuadLaunch's staged (struggling) launch (rev 3 task 4; off = the single vault above, every shipped flyer): the forearm
    // push (the chest up at launchPushUp, forward at launchPushForward + the ground speed, m/s at scale 1; the body ahead of
    // the hips pitched about them, the hind feet planted), the hind kick from launchHindDelay / 2 (+ launchKickUp /
    // launchKickForward m/s at scale 1 spread over it; the wings start with it) and the hind feet's release at
    // launchHindDelay (s at scale 1); the beat rate x launchBeatBoost (each stroke's area / its square: labouring) from the
    // wings' start, back to 1 by launchBeatBoostSeconds (s at scale 1; 0 or 1 = none). launchRunStrides > 0 with room ahead on open ground: a run-up
    // first (wing-arm strides at up to launchRunSpeed x the walking speed, wings folded), the launch from the run.
    [NonSerialized] public bool launchStaged;
    [NonSerialized] public float launchPushUp, launchPushForward, launchKickUp, launchKickForward, launchHindDelay, launchBeatBoost, launchBeatBoostSeconds;
    [NonSerialized] public int launchRunStrides;
    [NonSerialized] public float launchRunSpeed;
}
