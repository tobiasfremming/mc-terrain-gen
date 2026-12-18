using System;
using UnityEngine;

public enum FlightMode { Ground, Launch, Air, Flare, Touchdown }

// The flight side of a CreatureSim for a species that CanFly (design section 3). Owned by the sim; the
// brain drives it through Launch / SetGoals / Land.
//   Ground     the walking code, untouched (CreatureSim.GroundSubStep); the wings fold on the walked arms
//              (wing-walk), unsupported joints of a perched body hang (Drape).
//   Launch     the walking body keeps going while the girdle vaults into the air; the air chain takes the
//              body over joint by joint, head first (AirWeight), the arms hand over from the legs to the
//              wings and unfold, the first beats lift it.
//   Air        FlightModel + CreatureWings + AirChain; the hind legs tuck. Glide is FlightModel.Gliding.
//   Flare      a landing within flareDistance: slow, high-drag braking strokes down to the landing point.
//   Touchdown  the walking state restarts from the body as it is (CreatureSim.ResetGround), the feet are put
//              down, and the hovering pose eases onto the grounded one (tail and hips first); the wings fold.
// Containment: the girdle is kept in the EnclosureArea's safe cylinder (planar safe radius, maxHeight above
// the centre) with the outward velocity removed; a turn-back is the brain's job. The ground below the girdle
// is probed a few times a second; the girdle never sinks below its clearance over it.
// Allocation-free after construction; main thread.
public sealed class CreatureFlight : CreatureKit.ILocomotionMode
{
    const float kLaunchTime = 0.45f;     // s at scale 1
    const float kTouchdownTime = 0.5f;
    const float kVault = 2.4f;           // launch: upward girdle speed, m/s at scale 1
    const float kArmHandover = 0.6f;     // fraction of the launch / touchdown over which the arms hand over
    const float kHeadLead = 0.55f;       // launch: the tail takes over this fraction of the launch later than the head
    const float kFloorLiftRate = 4f;     // m/s at scale 1 (x sqrt s): FlightSpec.floorLiftEased, a floor rise's fastest lift
    const int kGroundProbeEvery = 4;     // sub-steps between ground probes below the girdle
    const float kAltitudeWindow = 30f;   // m at scale 1: how far below the girdle the ground is looked for
    const float kTouchMargin = 0.35f;    // m at scale 1 above clearance: the flare's target height
    const float kTouchHeight = 1f;       // m at scale 1 above clearance: touchdown starts from at most this high
    const float kFlareSpeed = 0.55f;     // fraction of minSpeed the flare brakes to
    const float kFlareTimeout = 3f;      // s at scale 1: a flare that has not touched down by then goes around
    const float kHangRateDeg = 120f;     // perched drape: deg/s a hanging segment pitches down (at scale 1)
    const float kHangPitchDeg = 80f;     // ... toward this pitch below level (not straight down: see Drape)
    const float kDrapeMinPlanar = 0.2f;  // FlightSpec.drapeOwnHeading: the segment before's heading weighs as this share of the spacing against a hanging segment's own run across up
    const float kHangDrop = 0.25f;       // m at scale 1: ground this much lower than the support plane leaves a joint hanging
    // FlightSpec.heavyLanding (s at scale 1, x sqrt s): the hind body comes down over kHeavyHind, the chest is held until
    // kHeavyFall and then falls; the whole touchdown lasts kHeavyTime. The flare touches down at most kHeavyTouchShare x the
    // final's speed (or after kHeavyFlareWait); the touchdown's horizontal speed eases out over kHeavySlide.
    const float kHeavyHind = 0.45f, kHeavyFall = 0.6f, kHeavyTime = 1.4f, kHeavyTouchShare = 0.35f, kHeavyFlareWait = 1.5f, kHeavySlide = 0.15f, kHeavyFoldShare = 0.7f;

    readonly CreatureSim sim;
    readonly CreatureSpecies sp;
    readonly FlightSpec f;
    readonly IGroundProbe ground;
    readonly Func<Vector3, Vector3> upAt;
    readonly int n, girdle;
    readonly int hips;                   // FlightSpec.heavyLanding: the hind legs' spine joint (the chest pitches about it); -1 none
    readonly float scale, T;
    // Per-joint spine spacing (CreatureSpecies.segmentLengths, opt-in): segment i's length x scale; null = one spacing
    // (every shipped flyer keeps its single `seg`, bit-identical). SegAt: segment i's length, given the uniform `seg`.
    readonly float[] segLen;
    float SegAt(float seg, int i) => segLen == null ? seg : segLen[i];
    readonly bool[] wingLeg;             // per leg: driven by a wing
    // FlightSpec.legSwingHz (null = off): per leg the foot's spring offset from its trail target and its rate, the target's
    // last position and velocity, and how many sub-steps it has been measured (0, 1: not yet driving)
    readonly Vector3[] legSwing, legSwingV, legRestP, legRestV;
    readonly int[] legSwingInit;
    readonly Vector3[] air;              // the air chain's joints
    readonly Vector3[] snapshot;         // touchdown: the body when it touched down
    readonly Vector3[] shown;            // FlightSpec.touchdownFromHover: the touchdown body as last shown
    readonly Vector3[] hangAt;           // FlightSpec.drapeOwnHeading: where each hanging joint hung last sub-step
    readonly bool[] hung;
    readonly Vector3[] offset;           // touchdown: hovering pose - grounded pose, eased out
    readonly float[] tuck;               // per leg: 0 walked .. 1 tucked
    float legReach;                      // FlightSpec.legTrail: 0 the trail .. 1 the landing reach (eased; smoothstepped in WriteBones)
    float legFold;                       // FlightSpec.legAirFold: 0 the standing shape .. 1 folded (since the hind feet left; eased in WriteStanceLeg)
    // FlightSpec.legAirStance (null = off): per hind leg its walking shape in the attach frame - the thigh, the shin and the
    // metatarsus (LegState shoulder -> elbow -> ankle -> foot, m at scale 1) and the foot frame - low-passed over the planted
    // ground sub-steps (kStanceTau), first from the flat rest stance (StanceShape); stanceSeen: captured on the ground yet
    readonly Vector3[] stanceThigh, stanceShin, stanceMeta;
    readonly Quaternion[] stanceFootRot;
    readonly bool[] stanceSeen;
    const float kStanceTau = 0.5f;       // s at scale 1
    // FlightSpec.legAirStance on a SectionSpine body (null = none): the drawn body the tucked thigh is kept out of
    // (AirLegClear). The splay is searched to kAirSplayIters bisections, at most kAirSplayMaxDeg; the thigh is checked from
    // its root to the knee (ThighClear), kept kAirClear (m at scale 1) outside the surface beyond its own radius.
    readonly CreatureKit.SectionSpine airBody;
    const float kAirSplayMaxDeg = 50f, kAirClear = 0.01f, kAirRoot = 0.32f, kAirRootFlare = 1.2f;
    const int kAirSplayIters = 12;
    readonly float[] wristLift;          // per wing: the wing-walk's wrist lift (groundWristLift), held for the blends
    bool offsetValid;

    public readonly FlightModel Model;
    public readonly CreatureWings Wings;
    public readonly AirChain Chain;
    public readonly FlightAvoidance Avoidance; // obstacles ahead (FlightSpec.avoidLookahead > 0; else inert)
    readonly ISurfaceProbe obstacles;         // what the avoidance casts against: the surfaces (bark, rocks), not the terrain
    public readonly float[] AirWeight;   // per joint: 0 the walking body .. 1 the air chain
    public FlightMode Mode { get; private set; }
    public float ModeTime { get; private set; }
    public float HeightAboveGround { get; private set; } = float.PositiveInfinity; // girdle, along up
    public Vector3 GroundBelow { get; private set; }
    public bool Landing { get; private set; }
    public Vector3 LandPoint { get; private set; }
    public bool Perched { get; private set; } // on the ground after landing on a non-terrain surface
    public int Launches { get; private set; }
    // A behaviour's fold of the wings in the air, 0..1 (a stoop: folded wings lose their lift and grip and the body falls
    // along its path); 0 = none. Cleared on landing and launch.
    public float DiveFold;
    // FlightSpec.launchCrouch: a quad launch's crouch before the vault is running (the body lowered on its four limbs)
    // (QuadLaunch's staged launch: its run-up too - the launch is being prepared on the ground)
    public bool Crouching => crouchLeft > 0f || running;
    float crouchLeft, crouchAlt;
    public int Landings { get; private set; }

    float armBlend;        // 0: arms are legs (wing-walk) .. 1: arms are wings
    float foldFloor;       // the wings fold at least this far (launch unfolding, touchdown folding)
    int landSource;
    int probeCountdown;
    float touchSpeed;

    public CreatureFlight(CreatureSim sim, IGroundProbe ground, Func<Vector3, Vector3> upAt)
    {
        this.sim = sim; this.ground = ground; this.upAt = upAt;
        sp = sim.Species; f = sp.flight;
        n = sp.JointCount; scale = sim.SizeScale; T = sim.TimeScale;
        segLen = sp.ScaledSegmentLengths(scale);
        girdle = sp.legs[sp.wings[0].leg].attachJoint;
        wingLeg = new bool[sp.legs.Length];
        for (int w = 0; w < sp.WingCount; w++) wingLeg[sp.wings[w].leg] = true;
        hips = -1;
        for (int l = 0; l < sp.legs.Length; l++) if (!wingLeg[l] && sp.legs[l].attachJoint > girdle) hips = Mathf.Max(hips, sp.legs[l].attachJoint);
        air = new Vector3[n]; snapshot = new Vector3[n]; offset = new Vector3[n]; shown = new Vector3[n]; hangAt = new Vector3[n]; hung = new bool[n];
        tuck = new float[sp.legs.Length];
        wristLift = new float[sp.WingCount];
        hindPlant = new Vector3[sp.legs.Length]; hindFrom = new Vector3[sp.legs.Length];
        if (f.launchLegHold && f.legAirStance)
        {
            int lc = sp.legs.Length;
            holdMeta = new Vector3[lc]; heldTh = new Vector3[lc]; heldSn = new Vector3[lc]; heldMt = new Vector3[lc];
            holdFoot = new Quaternion[lc]; heldFr = new Quaternion[lc]; heldSeen = new bool[lc];
        }
        if (f.legTrail && f.legSwingHz > 0f)
        {
            int lc = sp.legs.Length;
            legSwing = new Vector3[lc]; legSwingV = new Vector3[lc]; legRestP = new Vector3[lc]; legRestV = new Vector3[lc]; legSwingInit = new int[lc];
        }
        if (f.legAirStance)
        {
            int lc = sp.legs.Length;
            stanceThigh = new Vector3[lc]; stanceShin = new Vector3[lc]; stanceMeta = new Vector3[lc]; stanceFootRot = new Quaternion[lc];
            stanceSeen = new bool[lc];
            for (int l = 0; l < lc; l++) if (!wingLeg[l]) StanceShape(l);
            foreach (CreatureKit.CreaturePart p in CreatureKit.KitView.Parts(sp))   // (sp: the sim's runtime view)
                if (p is CreatureKit.SectionSpine body) airBody = body;
        }
        runSteps = new int[sp.WingCount]; runWas = new bool[sp.WingCount];
        AirWeight = new float[n];
        Vector3 fwd = sim.Rotations[0] * Vector3.forward;
        Model = new FlightModel(f, scale, sim.Joints[girdle], Vector3.zero, fwd);
        Wings = new CreatureWings(sp, sp.wings, sim.Joints, sim.Rotations, scale);
        Wings.ResetStroke(1f);
        Chain = new AirChain(sp, f, girdle, scale);
        Avoidance = new FlightAvoidance(f, scale, FlightAvoidance.HalfSpan(sp));
        obstacles = ground is CompositeSurfaceProbe comp ? comp.Surfaces : ground as ISurfaceProbe;
        Mode = FlightMode.Ground;
        foldFloor = 1f;
    }

    public bool Airborne => Mode == FlightMode.Air || Mode == FlightMode.Flare;
    // A twisting flyer's manoeuvres (FlightSpec.twist, the dragon); null for every other flyer.
    public AirTwist Twist => Chain.Twist;
    public int Girdle => girdle;

    // ------------------------------------------------------------------ commands (the brain)

    // From the ground: vault into the air and fly toward the goals. False when not on the ground.
    public bool Launch(float altitudeGoal)
    {
        if (Mode != FlightMode.Ground) return false;
        // a quad launch (FlightSpec.launchCrouch > 0): crouch on the four limbs first, the vault follows (SubStep)
        if (f.launchCrouch > 0f)
        {
            if (crouchLeft > 0f || running) return true;
            // FlightSpec.launchStaged with a run-up: from open ground with room ahead the run comes first (RunStep), and
            // the launch is from the run - no crouch
            if (f.launchStaged && f.launchRunStrides > 0 && hips > girdle && RunRoom(out Vector3 dir)) { BeginRun(dir, altitudeGoal); return true; }
            crouchLeft = f.launchCrouch * T; crouchAlt = altitudeGoal;
            return true;
        }
        return Vault(altitudeGoal);
    }

    // The launch's forward: the head's (shipped), or with FlightSpec.launchTrunkHeading the trunk's line - the hind girdle to
    // the front one (a flyer without hind legs: the front girdle's own forward)
    Vector3 TrunkOrHeadForward() => !f.launchTrunkHeading ? sim.Rotations[0] * Vector3.forward
        : hips > girdle ? sim.Joints[girdle] - sim.Joints[hips] : sim.Rotations[girdle] * Vector3.forward;

    bool Vault(float altitudeGoal)
    {
        Vector3 up = Up(sim.Joints[girdle]);
        // (FlightSpec.launchTrunkHeading: where the trunk faces - the hips to the front girdle - not where the head looks)
        Vector3 heading = Vector3.ProjectOnPlane(TrunkOrHeadForward(), up);
        heading = heading.sqrMagnitude > 1e-8f ? heading.normalized : Vector3.forward;
        staged = f.launchStaged && hips > girdle;
        if (staged)
        {
            // FlightSpec.launchStaged: the forearm push - the chest up at launchPushUp and forward at the ground speed (a
            // run-up's) + launchPushForward; the crouch is held until the hind feet leave (StagedBegin)
            // (from a run-up its speed, low-passed: the walk's swing guard zeroes a sub-step's advance now and then)
            float ground = runCarry >= 0f ? runCarry : sim.Speed;
            runCarry = -1f;
            // an obstacle in the labouring climb's low path (a rock ahead): the push and the kick go steeper - less forward,
            // more up - so the girdle clears its edge (the air floor would lift it over at most kFloorLiftRate: through it)
            Vector3 g0 = sim.Joints[girdle];
            float look = (ground + (f.launchPushForward + f.launchKickForward) * T) * kSteepLook * T;
            bool blocked = !LegClear(g0, g0 + heading * look);
            pushFwd = blocked ? kSteepForward : 1f; pushUpScale = blocked ? kSteepUp : 1f;
            Model.Reset(g0, heading * ((ground + f.launchPushForward * T) * pushFwd) + up * (f.launchPushUp * T * pushUpScale), heading, up);
            launchHeading = heading; releaseAt = -1f; boostClock = -1f; hipReach = 0f; floorGap = -1f;
            vaultY = Vector3.Dot(sim.Joints[girdle], up);
            hipCrouch = Mathf.Max(0f, f.launchCrouchDepth * scale - sim.Crouch);
            LaunchSpeed = Model.HorizontalSpeed;
            // the hind feet gathered for the kick: each planted at its rest point, ahead by what the body travels in kGatherLead
            // (a run-up's feet trail far behind the hips; a foot in mid-step is in the air); a foot already within
            // kGatherNear of it stays where it stands, the others step there in an arc over kPlantEase (WriteBones)
            for (int l = 0; l < sp.legs.Length; l++)
            {
                ref LegState ls = ref sim.Legs[l];
                hindFrom[l] = hindPlant[l] = ls.ankle;
                if (wingLeg[l]) continue;
                if (holdMeta != null) { holdMeta[l] = ls.foot - ls.ankle; holdFoot[l] = WalkedFootFrame(ref ls, sim.Rotations[sp.legs[l].attachJoint]); heldSeen[l] = false; }
                float reachL = (sp.legs[l].upperLength + sp.legs[l].lowerLength) * scale;
                if (sp.legs[l].attachJoint == hips) hipReach = Mathf.Max(hipReach, reachL);
                Vector3 nrm = ls.footNormal.sqrMagnitude > 0.5f ? ls.footNormal : up;
                Vector3 gather = sim.LegsInternal.RestPoint(l) + heading * (ground * kGatherLead * T) + nrm * (sim.LegsInternal.AnkleHeight(l) * scale);
                if (ls.stepping || (gather - ls.ankle).sqrMagnitude > kGatherNear * kGatherNear * reachL * reachL) hindPlant[l] = gather;
            }
        }
        else
        {
            float v = Mathf.Max(sim.Speed, f.launchSpeed * T);
            Model.Reset(sim.Joints[girdle], heading * v + up * ((f.vaultSpeed > 0f ? f.vaultSpeed : kVault) * T), heading, up);
        }
        floorValid = false; floorOwed = 0f;   // FlightSpec.floorLiftEased: a new flight owes nothing
        DiveFold = 0f; Model.DemandCap = float.MaxValue;
        if (!staged) sim.Crouch = 0f;
        Model.AltitudeGoal = altitudeGoal;
        Model.SpeedGoal = f.cruiseSpeed * T;
        Model.TurnRateGoal = 0f;
        goalAlt = Model.AltitudeGoal; goalSpeed = Model.SpeedGoal; goalTurn = 0f;
        Chain.Reset(Model.Position, Model.Velocity);
        Array.Copy(sim.Joints, air, n);
        for (int i = 0; i < n; i++) AirWeight[i] = 0f;
        Wings.ResetStroke(1f);
        armBlend = 0f; foldFloor = 1f;
        Landing = false; Perched = false;
        probeCountdown = 0;
        Avoidance.Reset();
        sim.SetGrip(false);
        Mode = FlightMode.Launch; ModeTime = 0f;
        Launches++;
        return true;
    }

    // Altitude (world, along up), speed (m/s) and turn rate (rad/s, + = right) to fly at. Ignored while
    // landing (the landing autopilot owns the goals).
    // toward: the point the turn rate pursues (TurnToward), when it does - the avoidance then predicts the
    // pursuit (the turn eases off as the heading comes round) instead of a constant turn.
    public void SetGoals(float altitude, float speed, float turnRate, Vector3? toward = null)
    {
        if (Landing) return;
        Model.AltitudeGoal = altitude; Model.SpeedGoal = speed; Model.TurnRateGoal = turnRate;
        goalAlt = altitude; goalSpeed = speed; goalTurn = turnRate; goalToward = toward;
    }
    Vector3? goalToward, landToward;

    // The brain's goals as it set them (the avoidance overrides the model's copy for a while; every sub-step
    // starts again from these).
    float goalAlt, goalSpeed, goalTurn;

    // Steer toward a point (pure pursuit within the coordinated turn's limit) at an altitude and speed.
    public void SteerTo(Vector3 point, float altitude, float speed) => SetGoals(altitude, speed, TurnToward(point), point);

    // The tightest level turn's radius at the current speed (bank at maxBankDeg).
    public float TurnRadius
    {
        get
        {
            float v = Mathf.Max(Model.HorizontalSpeed, f.minSpeed * T);
            return v * v / (FlightModel.G * Mathf.Tan(f.maxBankDeg * Mathf.Deg2Rad));
        }
    }

    // Containment by prediction: the tightest turn toward the enclosure's middle, from here, must still fit
    // inside the safe disc (its circle's far side within safeRadius - kWallSlack). Once it barely does, turn
    // that way at the coordinated limit (true, turnRate set).
    // A planned final (avoidance on) is flown a little slower than cruise (kSlowApproach; slower than ~0.85
    // cruise the serpent cannot hold its height), for a tighter turn (R ~ v^2) among trees.
    public float ApproachSpeed => kSlowApproach * f.cruiseSpeed * T;
    public float ApproachRadius
    {
        get { float v = ApproachSpeed; return v * v / (FlightModel.G * Mathf.Tan(f.maxBankDeg * Mathf.Deg2Rad)); }
    }
    const float kSlowApproach = 0.88f;

    public bool WallTurn(out float turnRate)
    {
        turnRate = 0f;
        if (!sim.Bounds.HasValue) return false;
        EnclosureArea a = sim.Bounds.Value;
        Vector3 up = Model.Up;
        float R = 1.7f * TurnRadius; // the physical turn (strokes, roll lag) is wider than the ideal one
        Vector3 right = Vector3.Cross(up, Model.Forward);
        float v = Mathf.Max(Model.HorizontalSpeed, f.minSpeed * T);
        float maxBank = f.maxBankDeg * Mathf.Deg2Rad;
        // the side whose circle lies nearer the middle, and the straight run before the bank is in: rolling
        // from the current bank to the full bank on that side takes time
        Vector3 p0 = Model.Position;
        float side = a.PlanarDistance(p0 + right * R) <= a.PlanarDistance(p0 - right * R) ? 1f : -1f;
        float rollIn = kRollLead * T + Mathf.Abs(side * maxBank - Model.Bank) / (kRollRate * Mathf.Deg2Rad / T);
        Vector3 p = p0 + Model.Forward * (v * rollIn);
        float d = a.PlanarDistance(p + right * (side * R));
        if (d + R < a.safeRadius - kWallSlack * scale) return false;
        turnRate = side * FlightModel.G * Mathf.Tan(maxBank) / v;
        return true;
    }

    // A straight leg clear of obstacles (bark, rocks) for the whole span (FlightAvoidance.SegmentClear); always
    // true while the avoidance is off.
    public bool LegClear(Vector3 from, Vector3 to) => !Avoidance.Enabled || Avoidance.SegmentClear(obstacles, from, to, Model.Up);

    public float TurnToward(Vector3 point)
    {
        Vector3 up = Model.Up;
        Vector3 to = Vector3.ProjectOnPlane(point - Model.Position, up);
        if (to.sqrMagnitude < 1e-8f) return 0f;
        float yaw = Vector3.SignedAngle(Model.Forward, to.normalized, up) * Mathf.Deg2Rad;
        float v = Mathf.Max(Model.HorizontalSpeed, f.minSpeed * T);
        float wMax = FlightModel.G * Mathf.Tan(f.maxBankDeg * Mathf.Deg2Rad) / v;
        return Mathf.Clamp(f.PursuitGain / T * yaw, -wMax, wMax);
    }

    // Land at point (source: what it is - 0 terrain, else a collider: a perch). From the air the landing
    // autopilot flies to an entry point (a straight final of flareDistance + 2.5 turn radii, kept inside the
    // enclosure), the final on a glide slope, the flare and the touchdown.
    // axis: on a perch (source != 0), the direction its top runs along (a branch): the touchdown lays the
    // body along it with the girdle on the point (the eased touchdown hides the shift). Zero: none.
    public void Land(Vector3 point, int source = 0, Vector3 axis = default)
    {
        Landing = true; LandPoint = point; landSource = source; landAxis = axis;
        if (f.perchTubeOnApproach)
        {
            perchApproach = Vector3.ProjectOnPlane(point - Model.Position, Model.Up);
            perchApproach = perchApproach.sqrMagnitude > 1e-8f ? perchApproach.normalized : Model.Forward;
        }
        approach = Approach.Entry;
        // a branch perch with an approach heading: hits on the branch are the perch, the final flies along it
        // avoidance on, a planned final (a heading given): flown along it; on a perch (source != 0) along the
        // branch's slope, hits on the branch being the perch
        perchHeading = axis.sqrMagnitude > 1e-8f && Avoidance.Enabled ? Vector3.ProjectOnPlane(axis, Model.Up) : Vector3.zero;
        perchRise = 0f;
        Avoidance.ClearPerch();
        if (perchHeading.sqrMagnitude > 1e-8f)
        {
            perchRise = source != 0 ? Vector3.Dot(axis, Model.Up) / perchHeading.magnitude : 0f;
            perchHeading.Normalize();
            if (source != 0) Avoidance.SetPerch(point, axis);
        }
        else perchHeading = Vector3.zero;
        if (perchHeading != Vector3.zero)
        {
            PlanHold(point, perchHeading, out holdEntry, out holdCentre, out holdRadius, out holdSense);
            // already behind the runway and heading in: straight onto the final line; else out along the lane first
            Vector3 rel = Vector3.ProjectOnPlane(Model.Position - point, Model.Up);
            outbound = !(Vector3.Dot(rel, perchHeading) < -FinalRun && Vector3.Dot(Model.Forward, perchHeading) > 0f);
            laneAlt = Model.Altitude; laps = 0; wallTurnIn = false;
        }
        PlanEntry();
    }

    Vector3 landAxis;
    Vector3 perchApproach;   // FlightSpec.perchTubeOnApproach: the planar direction to the perch when the landing was asked for
    // A planned final is a racetrack flown by L1 guidance (L1Turn): out along a lane beside the final line
    // (holdSense side, two approach turn radii over, against the heading) until there is a runway of FinalRun
    // behind the point, then the turn in (round holdCentre) onto the line and the final along it.
    Vector3 holdEntry, holdCentre; // planned final: where its runway starts, and the turn-in circle there
    float holdRadius, holdSense;   // ... its radius and side (+1: the lane and the turn on the right)
    bool outbound;                 // on the lane, flying away from the point
    const float kRunwayRadii = 1.5f;   // approach turn radii of straight final before the flare
    const float kL1Time = 1.3f;        // s at scale 1: L1 guidance's look-ahead time (its distance = speed x this)
    const float kL1Min = 0.8f;     // m at scale 1: ... at least (the flare's low speed)
    const float kPerchStroke = 0.5f;  // of the comfort band: a branch flare's strokes at most
    const float kFinalYaw = 30f, kFinalCross = 0.4f; // a planned final starts this well lined up (deg) and this near its line (x the turn radius)
    const float kPerchFlare = 0.7f;
    const float kPerchFootArc = 0.15f; // m at scale 1: a hind foot's rise over its touchdown blend onto a perch   // m at scale 1 above the clearance a branch flare holds (kTouchMargin over ground)
    const int kThumbPlantPasses = 4;   // WingSpec.thumbPlant: wrist corrections per frame (the miss shrinks ~10x a pass)
    const float kLowFinal = 0.8f;
    const float kLaneHigh = 2.5f;     // m at scale 1: the racetrack's lane at most this far over the approach height
    float laneAlt;
    internal static bool HeavyOffLineGoesRoundForTest;   // RED hook: a braked heavy flare swinging off its line flies on (and goes round)
    bool wallTurnIn;                  // FlightSpec.laneTurnInSteady: the last turn in off the lane was forced by the wall
    int laps;                         // racetrack laps flown without a final (they relax its gates)                    // the height the landing started at (the lane keeps it)     // m at scale 1 below the approach height a planned final may still start
    const float kFinalAlignDeg = 25f; // the flare starts only this well lined up (else round again)
    // the straight final's length before the point (the flare distance and kRunwayRadii approach turn radii)
    float FinalRun => f.flareDistance * scale + kRunwayRadii * ApproachRadius;
    float perchRise;        // the branch's rise along perchHeading (tan of its slope)
    Vector3 perchHeading;   // avoidance on, landing on a branch: the final's heading (along the branch), else zero
    enum Approach { Entry, Final }
    Approach approach;
    Vector3 entryPoint, finalDir;
    public Vector3 EntryPoint => entryPoint;
    public bool OnFinal => Landing && approach == Approach.Final;
    public int GoArounds { get; private set; }     // flares that went round (debug), and why the last did:
    public int LastGoAround { get; private set; }  // 1 off its line, 2 past the point, 3 below it, 4 too long
    public Vector3 HoldCentre => holdCentre;      // planned final: the turn-in circle (debug)
    public bool Outbound => Landing && perchHeading != Vector3.zero && approach == Approach.Entry && outbound; // on the lane (debug)
    public Vector3 ApproachHeading => perchHeading; // planned final's heading, zero = none (debug)
    // turn rate per radian of heading error (/ sqrt(scale)): FlightSpec.PursuitGain (0 = 0.9)
    const float kGlideSlope = 0.3f;        // final: altitude above the flare per metre of distance
    const float kApproachHeight = 2f;      // m at scale 1 above the landing point at the entry
    const float kApproachSpeed = 0.85f;    // of cruise on the final
    const float kWallSlack = 0.5f;         // m at scale 1: the predicted turn keeps this far inside the safe radius
    const float kRollLead = 0.2f;          // s at scale 1: before a roll starts
    const float kRollRate = 30f;           // deg/s at scale 1: a typical roll rate (FlightModel's stroke asymmetry; ~30 with the deep, slower beat, was 45)

    // The final's direction: of 12 directions the one closest to the current heading whose entry point lies
    // inside the enclosure's safe disc by a turn radius.
    void PlanEntry()
    {
        Vector3 up = Model.Up;
        float d = f.flareDistance * scale + 2.5f * TurnRadius;
        Vector3 h = Model.Forward;
        Vector3 toL = Vector3.ProjectOnPlane(LandPoint - Model.Position, up);
        toL = toL.sqrMagnitude > 1e-8f ? toL.normalized : h;
        float best = float.MinValue;
        finalDir = h; entryPoint = LandPoint - h * d;
        if (perchHeading != Vector3.zero)
        {
            // a branch: the final comes in along it, from the side the brain checked
            finalDir = perchHeading; entryPoint = LandPoint - perchHeading * d;
            entryPoint += up * (Vector3.Dot(LandPoint - entryPoint, up) + kApproachHeight * scale);
            return;
        }
        for (int k = 0; k < 12; k++)
        {
            Vector3 dir = Quaternion.AngleAxis(30f * k, up) * h;
            Vector3 e = LandPoint - dir * d;
            float score = Vector3.Dot(dir, h) + Vector3.Dot(dir, toL);
            if (sim.Bounds.HasValue)
            {
                EnclosureArea a = sim.Bounds.Value;
                if (a.PlanarDistance(e) > a.safeRadius - TurnRadius) score -= 10f;
            }
            if (score > best) { best = score; finalDir = dir; entryPoint = e; }
        }
        entryPoint += up * (Vector3.Dot(LandPoint - entryPoint, up) + kApproachHeight * scale);
    }


    public void CancelLanding()
    {
        Landing = false;
        Avoidance.ClearPerch();
        if (Mode == FlightMode.Flare) Mode = FlightMode.Air;
    }

    // The first surface below `from` along up (any surface the creature can stand on: terrain, a rock, a
    // branch), with its source when the ground knows sources.
    public bool ProbeDown(Vector3 from, out Vector3 point, out Vector3 normal, out int source)
    {
        Vector3 up = Up(from);
        source = 0;
        if (ground is ISurfaceProbe sp2 && sp2.Probe(from, up, kAltitudeWindow * scale, SurfaceHit.NoSource, -1, out SurfaceHit h))
        {
            point = h.point; normal = h.normal; source = h.source;
            return true;
        }
        return ground.Probe(from, up, kAltitudeWindow * scale, out point, out normal);
    }

    // ------------------------------------------------------------------ the sub-step

    // True when this sub-step was handled here (every mode but Ground).
    // The creature kit's locomotion mode (CreatureSim asks it before walking each sub-step).
    int CreatureKit.ILocomotionMode.Priority => 100;
    bool CreatureKit.ILocomotionMode.SubStep(CreatureSim s, float dt, Vector3 target) => SubStep(dt, target);

    internal bool SubStep(float dt, Vector3 target)
    {
        GateSurfaces();
        // the drawn wings' landing flare (WingSpec.landingFlare; only the pose reads it): in with the Flare mode, out over
        // the touchdown or a go-around
        // (FlightSpec.heavyLanding: held through the touchdown's hold, while the hind feet come down)
        // (FlightSpec.heavyLanding: released with the fold over kHeavyFoldShare of the fall - over kFlareOut the held flare still
        // unfolded the drawn wings to 0.74 as the wrists touched: the user's longer arms reach the ground 0.17 s x sqrt s into the
        // fall, Vesper_Landing_FallsHeavily)
        Wings.StepFlare(dt, Mode == FlightMode.Flare || HeavyHolding, Mode == FlightMode.Touchdown, Airborne, Model.Velocity,
                        heavy && Mode == FlightMode.Touchdown ? kHeavyFoldShare * HeavyFallTime : 0f);
        // FlightSpec.legTrail: the hind legs' swing from the trail to the landing reach (in the flare and the touchdown)
        if (f.legTrail || f.legAirStance)
        {
            bool reach = Mode == FlightMode.Flare || Mode == FlightMode.Touchdown;
            legReach = Mode == FlightMode.Ground ? 0f : Mathf.MoveTowards(legReach, reach ? 1f : 0f, dt / (f.LegReachTime * T));
            if (legSwing != null) StepLegSwing(dt);
            if (stanceThigh != null && Mode == FlightMode.Ground && !Crouching) CaptureStance(dt);   // (not the launch's crouch / run-up)
            // FlightSpec.legAirFold: the fold's clock - from the hind feet's release (a staged launch's plant held them) on
            if (f.legAirFold && f.legAirStance)
                legFold = Mode == FlightMode.Ground ? 0f
                        : staged && Mode == FlightMode.Launch && releaseAt < 0f ? legFold
                        : Mathf.MoveTowards(legFold, 1f, dt / (f.LegFoldSeconds * T));
        }
        switch (Mode)
        {
            case FlightMode.Ground:
                if (running) { RunStep(dt); return true; }
                if (crouchLeft > 0f)
                {
                    // the quad launch's crouch: the body sinks on its limbs (eased), then vaults
                    crouchLeft -= dt;
                    float c = 1f - Mathf.Clamp01(crouchLeft / (f.launchCrouch * T));
                    sim.Crouch = f.launchCrouchDepth * scale * c * c * (3f - 2f * c);
                    if (crouchLeft <= 0f) { crouchLeft = 0f; Vault(crouchAlt); }
                }
                return false;
            case FlightMode.Launch:
                ModeTime += dt;
                if (staged) StagedBegin(dt);
                AirStep(dt);
                if (staged) StagedKick(dt);
                // (FlightSpec.launchGroundHalt: a staged launch's walking body held where it stands, not steered to the target)
                sim.GroundSubStep(dt, staged && f.launchGroundHalt ? sim.Path[0] : target); // the walking body under the vault; BeforeLegs blends it into the air chain
                if (staged ? StagedDone() : ModeTime >= kLaunchTime * T * (1f + kHeadLead))
                {
                    staged = false;
                    Mode = FlightMode.Air; ModeTime = 0f;
                    for (int i = 0; i < n; i++) AirWeight[i] = 1f;
                    armBlend = 1f; foldFloor = 0f;
                }
                return true;
            case FlightMode.Air:
            case FlightMode.Flare:
                ModeTime += dt;
                if (boostClock >= 0f) StepBoost(dt);   // QuadLaunch's beat boost, easing out after the launch
                Model.AmplitudeCap = float.MaxValue;
                Model.GlideEnergyToGoal = Landing && f.approachBleedsSpeed;
                if (Landing) SteerLanding();
                AirStep(dt);
                Array.Copy(air, sim.Joints, n);
                Chain.WriteRotations(sim.Rotations);
                sim.RigidHeadFromRotations();   // the rigid head (rigidHeadJoints) in the air too
                Array.Copy(Chain.Up, sim.Up, n);
                sim.SetFlightSpeed(Model.Velocity.magnitude);
                if (Landing && ReadyToTouchDown()) BeginTouchdown();
                return true;
            case FlightMode.Touchdown:
                ModeTime += dt;
                sim.GroundSubStep(dt, target);
                if (ModeTime >= (heavy ? kHeavyTime : kTouchdownTime) * T)
                {
                    Mode = FlightMode.Ground; ModeTime = 0f;
                    sim.LegsInternal.HoldDroop = false;
                    for (int i = 0; i < n; i++) AirWeight[i] = 0f;
                    armBlend = 0f; foldFloor = 1f;
                    Perched = landSource != 0;
                    Landing = false;
                    Avoidance.ClearPerch();
                    Landings++;
                }
                return true;
        }
        return false;
    }

    // On the composite ground (terrain + surfaces) the surface part is asked only while the body is near a
    // registered surface (CompositeSurfaceProbe.SetActiveBounds; a climbing creature's CreatureClimb does this
    // for itself): the joints' box grown by the wing's reach and the ground below, every few sub-steps.
    void GateSurfaces()
    {
        if (!(ground is CompositeSurfaceProbe comp) || --gateCountdown > 0) return;
        gateCountdown = kGateEvery;
        Vector3 lo = sim.Joints[0], hi = lo;
        for (int i = 1; i < n; i++) { lo = Vector3.Min(lo, sim.Joints[i]); hi = Vector3.Max(hi, sim.Joints[i]); }
        var b = new Bounds();
        b.SetMinMax(lo, hi);
        b.Expand(2f * (sp.MaxLateralReach + 0.5f) * scale);
        // the ground below the girdle (the altitude probe and a landing look down)
        Vector3 up = Up(sim.Joints[girdle]);
        b.Encapsulate(sim.Joints[girdle] - up * Mathf.Min(kAltitudeWindow * scale, float.IsInfinity(HeightAboveGround) ? kAltitudeWindow * scale : HeightAboveGround + 2f * scale));
        comp.SetActiveBounds(b);
    }
    int gateCountdown;
    const int kGateEvery = 8;

    // Model, wings and chain one sub-step (into `air`), with containment and the ground floor.
    void AirStep(float dt)
    {
        Model.Up = Up(Model.Position);
        if (Avoidance.Enabled && !Landing) { Model.AltitudeGoal = goalAlt; Model.SpeedGoal = goalSpeed; Model.TurnRateGoal = goalTurn; }
        // (out on a racetrack's lane the perch is an obstacle like any other: the flyer is going round, not down)
        bool goingDown = Landing && !Outbound;
        if (Avoidance.Enabled && Landing && landSource != 0)
        {
            // (FlightSpec.perchTubeOnApproach: a perch landed on without an axis - a rock top - keeps the perch tube along
            // the heading it was approached on; else none was set and the rock turned the final away)
            if (goingDown) Avoidance.SetPerch(LandPoint, f.perchTubeOnApproach && landAxis.sqrMagnitude < 1e-8f ? perchApproach : landAxis);
            else Avoidance.ClearPerch();
        }
        if (Avoidance.Enabled) Avoidance.Apply(dt, Model, obstacles, sim.Bounds, goingDown ? LandPoint : (Vector3?)null, Mode == FlightMode.Flare,
                                              Landing ? landToward : goalToward, f.PursuitGain);
        Model.Control(dt);
        // (FlightSpec.launchStaged: the folded wings are held until the hind kick starts them - StagedBegin)
        if (!(staged && Mode == FlightMode.Launch && boostClock < 0f)) Wings.Advance(dt, Model);
        // (DiveFold: a behaviour folds the wings in the air - a stoop; 0 = the flight's own floor exactly)
        float ff = DiveFold > foldFloor ? DiveFold : foldFloor;
        if (ff > 0f)
            for (int w = 0; w < Wings.Count; w++)
            {
                ref WingState st = ref Wings.State[w];
                st.fold = Mathf.Max(st.fold, ff);
                st.area *= 1f - 0.8f * ff; // a folded wing barely grips the air
            }
        Model.Integrate(dt, Wings);
        if (f.heavyLanding && Mode == FlightMode.Flare && landSource == 0)
        {
            // FlightSpec.heavyLanding: the raised, spread wings are an air brake on the horizontal speed (an acceleration:
            // Froude leaves it unscaled), down to the flare's speed goal
            Vector3 vu = Model.Up * Vector3.Dot(Model.Velocity, Model.Up), vh = Model.Velocity - vu;
            float sh = vh.magnitude, goal = Mathf.Min(Model.SpeedGoal, kHeavyTouchShare * kApproachSpeed * f.cruiseSpeed * T);
            if (sh > goal && sh > 1e-6f) Model.Velocity = vu + vh * (Mathf.Max(goal, sh - f.HeavyBrake * dt) / sh);
        }
        if (f.containTurns && !(Landing && (OnFinal || Mode == FlightMode.Flare))) ContainTurn(dt);
        Contain();
        ProbeGround(dt);
        if (Chain.Twist != null)
        {
            // the twisting head's path stays in the aviary and above the ground; calm while launching or landing
            Chain.Twist.Bounds = sim.Bounds;
            Chain.Twist.SetFloor(GroundBelow, Model.Up, sp.joints[girdle].clearance * scale);
            Chain.Twist.Calm = Landing || Mode != FlightMode.Air;
            // the bob goes on round the landing approach (the wings beat all the way) and fades only on the final
            Chain.Twist.BobCalm = OnFinal || Mode != FlightMode.Air;
        }
        Chain.Step(dt, air, Model.Position, Model.Velocity, Model.BankedUp, Model.Up);
    }

    // FlightSpec.containTurns: near the safe radius an outward flight is turned along the wall at the coordinated turn
    // rate (g tan maxBank / v), begun when the radial room left is what that turn needs to come round to the tangent
    // (R (1 - cos theta), theta the heading's angle out from the tangent, plus kContainLead x s): the speed is kept and only
    // its direction turns (not on a landing's final or flare: they end inside the disc, and a perch near the wall lies in the
    // turn's band). Contain() then rarely has an outward speed left to cut; it cut up to 90 deg in one sub-step
    // and the wall turn reversed the rest within ~0.3 s - far tighter than the flyer can turn - and the body, following
    // its velocity, flew sideways or tail first for seconds.
    void ContainTurn(float dt)
    {
        if (!sim.Bounds.HasValue) return;
        EnclosureArea a = sim.Bounds.Value;
        Vector3 up = a.up;
        Vector3 d = Model.Position - a.center;
        Vector3 planar = d - up * Vector3.Dot(d, up);
        float m = planar.magnitude;
        if (m < 1e-6f) return;
        Vector3 radial = planar / m;
        Vector3 v = Model.Velocity;
        float vu = Vector3.Dot(v, up);
        Vector3 vh = v - up * vu;
        float speed = vh.magnitude;
        if (speed < 1e-3f) return;
        float vr = Vector3.Dot(vh, radial);
        if (vr <= 0f) return;
        Vector3 tangent = Vector3.Cross(up, radial);
        float vt = Vector3.Dot(vh, tangent);
        if (vt < 0f || (vt == 0f && Model.Bank < 0f)) tangent = -tangent;
        float sinT = Mathf.Min(1f, vr / speed), cosT = Mathf.Sqrt(Mathf.Max(0f, 1f - sinT * sinT));
        float w = FlightModel.G * Mathf.Tan(f.maxBankDeg * Mathf.Deg2Rad) / Mathf.Max(speed, f.minSpeed * T);
        float need = speed / w * (1f - cosT) + kContainLead * scale;
        if (a.safeRadius - m > need) return;
        Model.Velocity = Vector3.RotateTowards(vh, tangent * speed, w * dt, 0f) + up * vu;
    }
    const float kContainLead = 0.5f;   // m at scale 1: FlightSpec.containTurns begins its turn this much early

    void Contain()
    {
        if (!sim.Bounds.HasValue) return;
        EnclosureArea a = sim.Bounds.Value;
        Vector3 p = Model.Position, up = a.up;
        Vector3 d = p - a.center;
        float h = Vector3.Dot(d, up);
        Vector3 planar = d - up * h;
        float m = planar.magnitude;
        if (m > a.safeRadius && m > 1e-6f)
        {
            Vector3 radial = planar / m;
            p = a.center + radial * a.safeRadius + up * h;
            float vr = Vector3.Dot(Model.Velocity, radial);
            if (vr > 0f) Model.Velocity -= radial * vr;
        }
        if (a.maxHeight > 0f && h > a.maxHeight)
        {
            p -= up * (h - a.maxHeight);
            float vu = Vector3.Dot(Model.Velocity, up);
            if (vu > 0f) Model.Velocity -= up * vu;
        }
        Model.Position = p;
    }

    // The ground under the girdle, a few times a second (every sub-step when low), and the floor: the girdle
    // stays at least its clearance above it. The probe starts at the girdle (the first surface below it: a
    // rock or a branch it flies over, not just the terrain) and reaches kAltitudeWindow down.
    // (FlightSpec.floorLiftEased: a rise of the floor itself lifts the girdle at most kFloorLiftRate a second - flown low
    // over a rock's edge the floor jumps by the rock's height and the girdle was snapped up by it in one sub-step.)
    float floorH, floorOwed; bool floorValid;   // FlightSpec.floorLiftEased: the floor's height, the rise still owed
    void ProbeGround(float dt)
    {
        Vector3 p = Model.Position, up = Model.Up;
        float clear = sp.joints[girdle].clearance * scale;
        if (--probeCountdown <= 0 || HeightAboveGround < 2f * clear + kTouchMargin * scale)
        {
            probeCountdown = kGroundProbeEvery;
            if (ground.Probe(p, up, kAltitudeWindow * scale, out Vector3 g, out _) && Vector3.Dot(p - g, up) > -0.5f * clear) GroundBelow = g;
            else if (float.IsInfinity(HeightAboveGround)) GroundBelow = p - up * (kAltitudeWindow * scale);
        }
        HeightAboveGround = Vector3.Dot(p - GroundBelow, up);
        float floorClear = clear;
        if (f.floorLiftEased)
        {
            // the floor's own rise (the surface below jumped up: a rock's edge passed under the girdle) is owed and paid off
            // at kFloorLiftRate a second; only what the girdle is below its clearance beyond one sub-step's lift is ever owed
            // (a lift of at most one sub-step's, flat ground: nothing owed - exactly the shipped floor)
            float gh = Vector3.Dot(GroundBelow, up), step = kFloorLiftRate * T * dt;
            if (floorValid && gh > floorH) floorOwed += gh - floorH;
            floorH = gh; floorValid = true;
            floorOwed = Mathf.Clamp(floorOwed - step, 0f, Mathf.Max(0f, clear - HeightAboveGround - step));
            if (floorOwed > 0f) floorClear = clear - floorOwed;
        }
        if (HeightAboveGround < floorClear)
        {
            Model.Position = p + up * (floorClear - HeightAboveGround);
            float vu = Vector3.Dot(Model.Velocity, up);
            if (vu < 0f) Model.Velocity -= up * vu;
            HeightAboveGround = floorClear;
        }
    }

    // The landing autopilot: entry point, final (glide slope, approach speed), flare (within flareDistance:
    // braking strokes down to just above the point, turning onto it). Passing the point goes around.
    void SteerLanding()
    {
        Vector3 up = Model.Up;
        Vector3 to = Vector3.ProjectOnPlane(LandPoint - Model.Position, up);
        float dist = to.magnitude;
        float flare = f.flareDistance * scale;
        float clear = sp.joints[girdle].clearance * scale;
        float landH = Vector3.Dot(LandPoint, up);
        if (Mode == FlightMode.Air)
        {
            if (approach == Approach.Entry)
            {
                // Lined up and far enough out: the final starts here, along the line to the point. Too close
                // or not facing it: fly on (away) until there is room for a final, then turn back toward it
                // (a teardrop); near the enclosure's wall turn back at once.
                float yawToL = dist > 1e-3f ? Mathf.Abs(Vector3.SignedAngle(Model.Forward, to / dist, up)) : 180f;
                float R = TurnRadius;
                if (perchHeading != Vector3.zero)
                {
                    // a planned final (a branch, or a clear line into open ground): out along the lane until there
                    // is a runway behind the point (or the enclosure's wall comes up), then in onto the final line
                    Vector3 rel = Vector3.ProjectOnPlane(Model.Position - LandPoint, up);
                    float along = Vector3.Dot(rel, perchHeading);
                    // (and high enough: a slow climber turned in from low reached the point below it and went
                    // round right at the tree; the wall ends the lane whatever the height)
                    // (hysteresis: out on the lane it must climb half way further before turning in)
                    bool high = Vector3.Dot(Model.Position, up) > landH + (kApproachHeight - (outbound ? 0.5f : 1f) * kLowFinal) * scale;
                    // the turn in (a semicircle round PlanHold's centre: tangent to the final line at its runway's
                    // start) begins abeam that centre; earlier only where the turn from here would leave the safe disc
                    bool wallNear = false;
                    if (outbound && sim.Bounds.HasValue)
                    {
                        Vector3 turnC = Model.Position - Vector3.Cross(up, perchHeading) * (holdSense * holdRadius);
                        wallNear = sim.Bounds.Value.PlanarDistance(turnC) + holdRadius > sim.Bounds.Value.safeRadius - kWallSlack * scale;
                    }
                    if (outbound && ((along < -FinalRun && high) || wallNear))
                    {
                        outbound = false;
                        // (FlightSpec.laneTurnInSteady: turned in, the final's gate is the turned-in height threshold this tick
                        // too, and a turn in the wall forced is not sent back out for being low)
                        if (f.laneTurnInSteady)
                        {
                            wallTurnIn = wallNear;
                            high = Vector3.Dot(Model.Position, up) > landH + (kApproachHeight - kLowFinal) * scale;
                        }
                    }
                    // out on the lane it keeps the height it came in at (cruise is over the crowns: coming down to
                    // the approach height at once the lane's turns swept the trees), up to kLaneHigh over the
                    // approach height; turned in it comes down to the approach height before the final starts
                    float approachH = landH + kApproachHeight * scale;
                    Model.AltitudeGoal = outbound ? Mathf.Clamp(laneAlt, approachH, approachH + kLaneHigh * scale) : approachH;
                    // each lap round the racetrack without a final widens the gates a little (relax, up to 3)
                    float relax = Mathf.Min(laps, 3);
                    bool notHigh = Vector3.Dot(Model.Position, up) < approachH + kLowFinal * (1f + 0.5f * relax) * scale;
                    Model.SpeedGoal = ApproachSpeed;
                    landToward = null;
                    if (outbound)
                    {
                        Vector3 lane = LandPoint + Vector3.Cross(up, perchHeading) * (holdSense * 2f * holdRadius);
                        Model.TurnRateGoal = L1Turn(lane, -perchHeading);
                        return;
                    }
                    Model.TurnRateGoal = L1Turn(LandPoint, perchHeading);
                    // on the line behind the runway's start, lined up: the final (glide slope) starts
                    float yawH = Vector3.Angle(Model.Forward, perchHeading);
                    float cross = Mathf.Abs(Vector3.Dot(rel, Vector3.Cross(up, perchHeading)));
                    if (yawH < kFinalYaw + 5f * relax && cross < kFinalCross * (1f + 0.5f * relax) * holdRadius && high && notHigh)
                    {
                        approach = Approach.Final; finalDir = perchHeading; entryPoint = Model.Position;
                    }
                    else
                    {
                        // turned in too late (near the point, not on the line), or still too low by the runway's
                        // start (it would reach the point below it): out again, climbing on the lane
                        if (along > -flare || (!high && !(f.laneTurnInSteady && wallTurnIn) && along > -FinalRun - holdRadius)) { outbound = true; laps++; }
                        return;
                    }
                }
                else if (yawToL < 25f && dist > flare + R)
                {
                    approach = Approach.Final; finalDir = to / dist; entryPoint = Model.Position;
                }
                else
                {
                    bool room = dist > flare + 2f * R;
                    Model.AltitudeGoal = landH + kApproachHeight * scale;
                    Model.SpeedGoal = f.cruiseSpeed * T;
                    bool wall = WallTurn(out float wt), pursue = !wall && (room || yawToL < 90f);
                    Model.TurnRateGoal = wall ? wt : pursue ? TurnToward(LandPoint) : 0f;
                    landToward = pursue ? LandPoint : (Vector3?)null;
                    return;
                }
            }
            Model.AltitudeGoal = PerchFloor(landH + clear + kTouchMargin * scale + kGlideSlope * Mathf.Max(0f, dist - flare), clear);
            Model.SpeedGoal = perchHeading != Vector3.zero ? ApproachSpeed : kApproachSpeed * f.cruiseSpeed * T;
            // a planned final holds its line (the guidance field, steeper near it); else pursue the point
            if (perchHeading != Vector3.zero) { Model.TurnRateGoal = L1Turn(LandPoint, perchHeading); landToward = null; }
            else { Model.TurnRateGoal = TurnToward(LandPoint); landToward = LandPoint; }
            // flare once the point is within flareDistance ahead and close to the track; passed it (or wide of
            // it) without flaring: go around
            float aheadD = Vector3.Dot(to, Model.Forward);
            float lateral = (to - Model.Forward * aheadD).magnitude;
            bool lined = perchHeading == Vector3.zero || Vector3.Angle(Model.Forward, perchHeading) < kFinalAlignDeg;
            if (aheadD < flare && aheadD > -0.25f * flare && lateral < 0.6f * flare && lined) { Mode = FlightMode.Flare; ModeTime = 0f; }
            else
            {
                if (aheadD < 0.5f * flare) { approach = Approach.Entry; outbound = true; PlanEntry(); }
                return;
            }
        }
        // (over a branch the flare stays higher, kPerchFlare: the braking downstrokes reach a metre below the
        // girdle and swept the branch behind the point; the touchdown eases the rest of the way)
        Model.AltitudeGoal = PerchFloor(landH + clear + (landSource != 0 ? kPerchFlare : 0.5f * kTouchMargin) * scale, clear);
        // ... and beats shallow (kPerchStroke of the band): a full downstroke reaches past the branch
        Model.AmplitudeCap = landSource != 0 ? kPerchStroke : float.MaxValue;
        Model.SpeedGoal = kFlareSpeed * f.minSpeed * T * Mathf.Clamp01(dist / flare);
        Model.TurnRateGoal = perchHeading != Vector3.zero ? L1Turn(LandPoint, perchHeading) : TurnToward(LandPoint);
        // flown past the point in the flare without touching down: go around
        // past the point, below it (missed it, e.g. beside a branch), or too long in the flare: go around
        bool below = Vector3.Dot(Model.Position, up) < landH - 0.25f * scale;
        // a planned final's flare that has turned off its line (a lateral miss at low speed pulled it round): go
        // round at once - turning in the flare swept the wings through the tree
        bool offLine = perchHeading != Vector3.zero && Vector3.Angle(Model.Forward, perchHeading) > kFinalAlignDeg + 15f;
        bool passed = Vector3.Dot(to, Model.Forward) < -flare && ModeTime > 0.5f * T;
        if (offLine || passed || (below && ModeTime > 0.5f * T) || ModeTime > kFlareTimeout * T)
        {
            GoArounds++; LastGoAround = offLine ? 1 : passed ? 2 : below && ModeTime > 0.5f * T ? 3 : 4;
            Mode = FlightMode.Air; ModeTime = 0f; approach = Approach.Entry; outbound = true; PlanEntry();
        }
    }

    // The racetrack of a planned final into `point` along `heading` (see holdEntry): the runway's start FinalRun
    // back along the line, and the turn-in circle (an approach turn radius) tangent to the line there on the side
    // that fits the enclosure better (its far edge nearer the middle; no enclosure: the flyer's side). The lane
    // runs on that side, two radii over.
    public void PlanHold(Vector3 point, Vector3 heading, out Vector3 entry, out Vector3 centre, out float radius, out float sense)
    {
        Vector3 up = Model.Up;
        Vector3 hd = Vector3.ProjectOnPlane(heading, up).normalized;
        radius = ApproachRadius;
        // (FlightSpec.holdAtFlownTurn: at least the turn L1 guidance flies at the approach speed - L1 / 2, L1Turn's tightest -
        // about 1.7 x the ideal radius; the ideal circle could not be flown and the turn in overshot the final's line)
        if (f.holdAtFlownTurn) radius = Mathf.Max(radius, 0.5f * Mathf.Max(kL1Time * T * ApproachSpeed, kL1Min * scale));
        entry = point - hd * FinalRun;
        Vector3 side = Vector3.Cross(up, hd);
        Vector3 cR = entry + side * radius, cL = entry - side * radius;
        bool right;
        if (sim.Bounds.HasValue)
        {
            EnclosureArea a = sim.Bounds.Value;
            right = a.PlanarDistance(cR) <= a.PlanarDistance(cL);
        }
        else right = Vector3.Dot(Model.Position - entry, side) >= 0f;
        centre = right ? cR : cL;
        sense = right ? 1f : -1f;
    }

    // L1 guidance onto the line through p0 along dir (Park, Deyst and How 2004): the reference point is where a
    // circle of L1 round the flyer meets the line ahead (the line's nearest point when it is farther than L1); the
    // turn rate is 2 v sin(eta) / L1, eta the angle from the ground track to it (a full turn when it is behind).
    // L1 = speed x kL1Time (x sqrt scale): it shrinks as the flare brakes, so the line is held to the end. Stable
    // against the bank's lag where a heading pursuit of the line overshot by 20-30 deg.
    float L1Turn(Vector3 p0, Vector3 dir)
    {
        Vector3 up = Model.Up;
        Vector3 rel = Vector3.ProjectOnPlane(Model.Position - p0, up);
        Vector3 side = Vector3.Cross(up, dir);
        float e = Vector3.Dot(rel, side), along = Vector3.Dot(rel, dir);
        float v = Mathf.Max(Model.HorizontalSpeed, f.minSpeed * T);
        float L1 = Mathf.Max(kL1Time * T * Model.HorizontalSpeed, kL1Min * scale);
        float ahead = Mathf.Abs(e) < L1 ? Mathf.Sqrt(L1 * L1 - e * e) : 0f;
        Vector3 to = Vector3.ProjectOnPlane(p0 + dir * (along + ahead) - Model.Position, up);
        Vector3 track = Vector3.ProjectOnPlane(Model.Velocity, up);
        if (track.sqrMagnitude < 1e-6f) track = Model.Forward;
        float eta = Vector3.SignedAngle(track, to, up) * Mathf.Deg2Rad;
        float sinEta = Mathf.Abs(eta) > 0.5f * Mathf.PI ? Mathf.Sign(eta) : Mathf.Sin(eta);
        float wMax = FlightModel.G * Mathf.Tan(f.maxBankDeg * Mathf.Deg2Rad) / v;
        return Mathf.Clamp(2f * v * sinEta / Mathf.Max(L1, 1e-3f), -wMax, wMax);
    }

    // Over a sloping branch on the final: never lower than the branch under the flyer (its height along the
    // line, from the point's height and the branch's rise) plus the clearance and the touch margin.
    float PerchFloor(float goal, float clear)
    {
        if (perchHeading == Vector3.zero || perchRise == 0f) return goal;
        Vector3 up = Model.Up;
        float along = Vector3.Dot(Vector3.ProjectOnPlane(Model.Position - LandPoint, up), perchHeading);
        if (along >= 0f || along < -kPerchFloorBack * scale) return goal;
        return Mathf.Max(goal, Vector3.Dot(LandPoint, up) + perchRise * along + clear + (landSource != 0 ? kPerchFlare : kTouchMargin) * scale);
    }
    const float kPerchFloorBack = 3f; // m at scale 1 behind the point the branch floor applies
    const float kPerchCapture = 0.4f; // m at scale 1: a perch touchdown starts this near the branch's line

    bool ReadyToTouchDown()
    {
        if (Mode != FlightMode.Flare) return false;
        float clear = sp.joints[girdle].clearance * scale;
        Vector3 to = Vector3.ProjectOnPlane(LandPoint - Model.Position, Model.Up);
        // up to kTouchHeight above its clearance: the touchdown eases the rest of the way down
        bool low = HeightAboveGround <= clear + kTouchHeight * scale;
        bool there = to.magnitude < 0.5f * f.flareDistance * scale || ModeTime > 1.5f * T;
        if (landSource != 0)
        {
            // a perch (a branch): low over the point itself, not the ground under the girdle (a probe straight
            // down misses a 10 cm branch a hand's width to the side), and close to its line (or the point); the
            // eased touchdown lays the body along it (BeginTouchdown)
            float above = Vector3.Dot(Model.Position - LandPoint, Model.Up);
            float off = perchHeading != Vector3.zero ? Mathf.Abs(Vector3.Dot(to, Vector3.Cross(Model.Up, perchHeading))) : to.magnitude;
            low = above <= clear + kTouchHeight * scale;
            there = to.magnitude < 0.5f * f.flareDistance * scale && off < kPerchCapture * scale;
        }
        // FlightSpec.heavyLanding: braked first - down to kHeavyTouchShare x the final's speed (or the flare has run long)
        if (f.heavyLanding && landSource == 0 && Model.HorizontalSpeed > kHeavyTouchShare * kApproachSpeed * f.cruiseSpeed * T && ModeTime < kHeavyFlareWait * T) return false;
        // ... and braked, once it swings more than kFinalAlignDeg off its line it touches down where it is (open ground): the brake
        // stops it 3-4 m x s short of the point, and crawling on at ~1 m/s the line's hold swung it more than 40 deg off - a
        // go-around, again and again (FlightBrain's landing timed out after 5-6 of them: Vesper). Not touching down at all
        // there (no go-around, the flare's wait) touched down 4-6 m past the point, sideways: once the walking chain froze
        if (f.heavyLanding && landSource == 0 && perchHeading != Vector3.zero && !HeavyOffLineGoesRoundForTest
            && Vector3.Angle(Model.Forward, perchHeading) > kFinalAlignDeg) there = true;
        return low && there;
    }

    void BeginTouchdown()
    {
        floorValid = false; floorOwed = 0f;
        boostClock = -1f; Wings.Boost = 1f; Model.DemandMin = 0f;
        Array.Copy(sim.Joints, snapshot, n);
        // (open ground only: on a rock perch the staged touchdown's slower blend left the step-1 neck's tail inside the rock -
        // StepOneNeck perch seed 2, joint 34 1.4 m deep; the perch keeps the shipped touchdown, a follow-up)
        heavy = f.heavyLanding && hips > girdle && landSource == 0;
        heavySlide = Vector3.zero;
        if (heavy && f.touchdownAtStance)
        {
            // FlightSpec.heavyLanding on open ground: the walking body is laid where the touchdown's horizontal speed carries
            // the girdle (eased out over kHeavySlide: HeavyBlend), not stopped in a tick
            heavySlide = Vector3.ProjectOnPlane(Model.Velocity, Model.Up);
            sim.Joints[girdle] += heavySlide * (kHeavySlide * T);
        }
        DiveFold = 0f; Model.DemandCap = float.MaxValue;
        touchSpeed = Vector3.ProjectOnPlane(Model.Velocity, Model.Up).magnitude;
        if (landSource != 0)
        {
            // a perch (a branch, a rock top): the ground body starts laid along the perch through the point,
            // girdle on it, at the clearances (the joints past its end hang: Drape); the eased touchdown carries
            // the hovering body there
            Vector3 up = Model.Up;
            Vector3 axis = Vector3.ProjectOnPlane(landAxis, up);
            if (axis.sqrMagnitude < 1e-8f) axis = Model.Forward;
            axis.Normalize();
            if (Vector3.Dot(axis, Model.Forward) < 0f) axis = -axis;
            float seg = sp.spacing * scale;
            // each segment its own length: the clearances may vary along the spine (a tall stance's), so the run
            // along the perch per segment is what is left of it after the height step (was seg flat: +9 %)
            sim.Joints[girdle] = LandPoint + up * (sp.joints[girdle].clearance * scale);
            for (int i = girdle + 1; i < n; i++)
            {
                float dh = (sp.joints[i].clearance - sp.joints[i - 1].clearance) * scale, sg = SegAt(seg, i - 1);
                sim.Joints[i] = sim.Joints[i - 1] - axis * Mathf.Sqrt(Mathf.Max(0f, sg * sg - dh * dh)) + up * dh;
            }
            for (int i = girdle - 1; i >= 0; i--)
            {
                float dh = (sp.joints[i].clearance - sp.joints[i + 1].clearance) * scale, sg = SegAt(seg, i);
                sim.Joints[i] = sim.Joints[i + 1] + axis * Mathf.Sqrt(Mathf.Max(0f, sg * sg - dh * dh)) + up * dh;
            }
            touchSpeed = 0f;
        }
        else if (f.touchdownAtStance)
        {
            // onto the ground (FlightSpec.touchdownAtStance): the walking body starts at its stance - the girdle where
            // it is, the other joints along the heading at their clearances, each segment spacing long (the bind's
            // layout, CreatureSim.RestRun) - and the eased touchdown carries the hovering body there
            Vector3 up = Model.Up;
            Vector3 axis = Vector3.ProjectOnPlane(sim.Joints[0] - sim.Joints[girdle], up);
            if (axis.sqrMagnitude < 1e-8f) axis = Vector3.ProjectOnPlane(Model.Forward, up);
            if (axis.sqrMagnitude < 1e-8f) axis = Model.Forward;
            axis.Normalize();
            float seg = sp.spacing * scale;
            for (int i = girdle + 1; i < n; i++)
                sim.Joints[i] = sim.Joints[i - 1] - axis * CreatureSim.RestRun(sp, i, SegAt(seg, i - 1), scale) + up * ((sp.joints[i].clearance - sp.joints[i - 1].clearance) * scale);
            for (int i = girdle - 1; i >= 0; i--)
                sim.Joints[i] = sim.Joints[i + 1] + axis * CreatureSim.RestRun(sp, i + 1, SegAt(seg, i), scale) + up * ((sp.joints[i].clearance - sp.joints[i + 1].clearance) * scale);
            touchSpeed = 0f;
        }
        sim.SetGrip(f.perchGrip && landSource != 0);   // perched: the feet close round the branch
        // onto a perch the arms come down to the raised wrist (standing on the thumb claws) from the start: blended
        // straight to the foot point, the wrist swept the branch's flank (it is set again once on the ground)
        if (landSource != 0)
            for (int w = 0; w < Wings.Count; w++) wristLift[w] = Mathf.Max(wristLift[w], sp.wings[w].groundWristLift * scale);
        sim.ResetGround(0.5f * touchSpeed, (kTouchHeight + 1f) * scale);
        // (touchdownAtStance onto the ground: the walking body stands at its stance until the touchdown ends - its legs,
        // measured from the hovering body still above, would lower it and tip a steep neck over)
        sim.LegsInternal.HoldDroop = f.touchdownAtStance && landSource == 0;
        offsetValid = false;
        Mode = FlightMode.Touchdown; ModeTime = 0f;
        if (f.touchdownFromHover)
        {
            // FlightSpec.touchdownFromHover: the walking state restarts from the laid body (Path, above), the displayed
            // joints stay the hovering body - the touchdown blend's start (BeforeLegs takes its offset in the next
            // walking sub-step). Begun on a tick's last sub-step, the laid body was shown for one tick instead.
            Array.Copy(snapshot, sim.Joints, n);
            Array.Copy(snapshot, shown, n);
            sim.RefreshFrames();
        }
    }

    // ------------------------------------------------------------------ hooks from the walking sub-step

    // After the walking sway, before the legs: launch blends the walking body into the air chain (head first);
    // touchdown eases the hovering pose onto the grounded body (tail and hips first).
    internal void BeforeLegs(float dt)
    {
        Vector3[] J = sim.Joints;
        if (Mode == FlightMode.Launch)
        {
            float t = ModeTime / (kLaunchTime * T);
            // a twisting chain (AirTwist) starts as the grounded body and follows its own head up: it is the body at
            // once (the weights still hand the legs and wings over); a trailing chain is blended in head first
            bool follow = Chain.Twist != null;
            // FlightSpec.launchStaged: the walking body as the push holds it (under the flight's girdle, pitched about the hips)
            if (staged && !follow) StagedPose(J);
            // FlightSpec.launchTailBySegment: the walking trunk + tail's segment directions, kept before the blend below
            // (offset is touchdown scratch, unused while launching)
            bool bySegment = f.launchTailBySegment && !follow;
            if (bySegment)
                for (int i = girdle + 1; i < n; i++) offset[i] = J[i] - J[i - 1];
            // FlightSpec.launchNeckBySegment: the walking neck's segment directions too (joint i + 1 toward i)
            bool neckBySegment = f.launchNeckBySegment && !follow;
            if (neckBySegment)
                for (int i = 0; i < girdle; i++) offset[i] = J[i] - J[i + 1];
            for (int i = 0; i < n; i++)
            {
                float w;
                if (staged) w = StagedWeight(i, t);
                else
                {
                    float lag = kHeadLead * i / Mathf.Max(1, n - 1);
                    w = Smooth01(t - lag);
                }
                AirWeight[i] = w;
                J[i] = follow ? air[i] : Vector3.Lerp(J[i], air[i], w);
            }
            armBlend = Smooth01(t / kArmHandover);
            if (staged) foldFloor = boostClock < 0f ? 1f : 1f - Smooth01(boostClock / (kUnfold * T));
            else foldFloor = 1f - Smooth01(t / (1f + kHeadLead));
            if (!follow)
            {
                Relength(J);
                if (bySegment)
                {
                    // from the blended girdle back, each segment turned from the walking body's direction toward the air
                    // chain's by its joint's air weight (exact lengths): the lerp of two far-apart tails (one curled from
                    // a circling walk, one trailing the vault) shrank segments to nothing and Relength folded them back.
                    // Joints whose weights differ turn by different shares, so each bend behind the girdle is also kept
                    // inside its joint's cone (the air chain's limits).
                    float seg = sp.spacing * scale;
                    Vector3 prev = Vector3.zero;
                    for (int i = girdle + 1; i < n; i++)
                    {
                        Vector3 d = SlerpDir(offset[i], air[i] - air[i - 1], AirWeight[i]);
                        if (i > girdle + 1 && !NoLaunchTailConeForTest) d = Chain.ConeAt(i - 1, prev, d);
                        J[i] = J[i - 1] + d * SegAt(seg, i - 1);
                        prev = d;
                    }
                }
                if (neckBySegment)
                {
                    // from the blended girdle forward, each neck segment turned from the walking neck's direction toward the
                    // air chain's by its joint's air weight (exact lengths): the lerp of the two necks (a neck's S bound at
                    // its stance, a head laid toward the flight line) and Relength zigzagged the neck 60 deg and more
                    float seg = sp.spacing * scale;
                    for (int i = girdle - 1; i >= 0; i--)
                        J[i] = J[i + 1] + SlerpDir(offset[i], air[i] - air[i + 1], AirWeight[i]) * SegAt(seg, i);
                }
                UpFrames(J);
            }
        }
        else if (Mode == FlightMode.Touchdown)
        {
            if (!offsetValid)
            {
                for (int i = 0; i < n; i++) offset[i] = snapshot[i] - J[i];
                offsetValid = true;
            }
            float t = ModeTime / (kTouchdownTime * T);
            if (heavy) HeavyBlend(J);
            else if (f.touchdownTogether) TogetherBlend(J, Smooth01(t / 0.6f));
            else
            {
                for (int i = 0; i < n; i++)
                {
                    // the hips and tail settle first, the head last
                    float lag = 0.4f * (1f - i / Mathf.Max(1f, n - 1f));
                    float g = Smooth01((t - lag) / 0.6f);
                    AirWeight[i] = 1f - g;
                    J[i] += offset[i] * (1f - g);
                }
            }
            if (heavy)
            {
                // the arms stay wings (spread: the flare held) until the front falls, and become legs as it lands on them
                float fall = HeavyFallTime, tau = ModeTime - kHeavyFall * T;
                armBlend = tau <= 0f ? 1f : 1f - Smooth01(tau / fall);
                foldFloor = tau <= 0f ? 0f : Smooth01(tau / (kHeavyFoldShare * fall));   // folded before the wrists are down
            }
            else
            {
                armBlend = 1f - Smooth01(t / kArmHandover);
                foldFloor = Smooth01(t);
            }
            if (!f.touchdownTogether && !heavy) Relength(J);
            if (f.touchdownFromHover && !NoStepCapsForTest) LimitTouchdownStep(J, dt);
            sim.RefreshFrames();
        }
    }

    // FlightSpec.touchdownFromHover: the touchdown's shown body moves at most kStepCap body lengths per second x sqrt s
    // (joint by joint, the girdle free; lengths restored from the girdle). The together blend turns every segment from the
    // hovering body's direction to the walking body's within 0.6 of the touchdown: a tail held up behind a descending
    // flyer and hanging down over a rock's edge after swung through 120-180 deg, its tip 0.5-0.6 m a tick (Vesper,
    // 0.05 L = 0.62 m), more where the walking body itself jumped (a drape's edge moving: 1.0-1.1 m).
    void LimitTouchdownStep(Vector3[] J, float dt)
    {
        float cap = StepCap(dt);
        for (int i = 0; i < n; i++)
        {
            if (i == girdle) continue;
            Vector3 d = J[i] - shown[i];
            float m = d.magnitude;
            if (m > cap) J[i] = shown[i] + d * (cap / m);
        }
        Relength(J);
        Array.Copy(J, shown, n);
    }

    // ------------------------------------------------------------------ FlightSpec.heavyLanding
    bool heavy;            // this touchdown is staged (FlightSpec.heavyLanding)
    Vector3 heavySlide;    // its horizontal speed at the start (open ground), eased out
    // the touchdown holds the flare while the hind feet come down
    bool HeavyHolding => heavy && Mode == FlightMode.Touchdown && ModeTime < kHeavyFall * T;
    // the front's fall from its held rise to the stance: free fall (s; the acceleration unscaled, so x sqrt s by itself)
    float HeavyFallTime => Mathf.Sqrt(2f * f.HeavyRise * scale / FlightModel.G);

    // The chest's height over the blended body's (m): risen to HeavyRise x s with the hind body's blend, held, then free fall
    // onto the stance and a critically damped compression from the impact's speed - its deepest HeavyDip x s below the
    // stance, never above it again.
    float HeavyLift(float g)
    {
        float h = f.HeavyRise * scale, tau = ModeTime - kHeavyFall * T;
        if (tau <= 0f) return g * h;
        float fall = HeavyFallTime;
        if (tau < fall) return h - 0.5f * FlightModel.G * tau * tau;
        float v = FlightModel.G * fall, tc = f.HeavyDip * scale * 2.7182818f / v, u = tau - fall;
        return -v * u * Mathf.Exp(-u / tc);
    }

    // FlightSpec.heavyLanding's touchdown body: the hovering body onto the walking body (as TogetherBlend: the girdle moved,
    // every segment's direction turned out from it, exact lengths) over kHeavyHind - the hind body and the hind feet (the
    // air weight at the hips) are down by then - the girdle's horizontal speed carried and eased out (heavySlide); then
    // the body ahead of the hips (chest, neck, head) pitched about the hips so the girdle stands HeavyLift over the blend.
    void HeavyBlend(Vector3[] J)
    {
        float g = Smooth01(ModeTime / (kHeavyHind * T));
        float seg = sp.spacing * scale;
        Vector3 up = Model.Up;
        Vector3[] P = offset;   // scratch
        Vector3 s0 = snapshot[girdle], jg = J[girdle];
        float tb = kHeavySlide * T;
        Vector3 slide = heavySlide * (tb * (1f - Mathf.Exp(-ModeTime / tb)));
        Vector3 rest = Vector3.ProjectOnPlane(jg - s0, up) - heavySlide * tb;   // what the slide does not carry
        float v0 = Vector3.Dot(s0, up), v1 = Vector3.Dot(jg, up);
        P[girdle] = Vector3.ProjectOnPlane(s0, up) + slide + rest * g + up * (v0 + (v1 - v0) * g);
        for (int i = girdle + 1; i < n; i++)
            P[i] = P[i - 1] + SlerpDir(snapshot[i] - snapshot[i - 1], J[i] - J[i - 1], g) * SegAt(seg, i - 1);
        for (int i = girdle - 1; i >= 0; i--)
            P[i] = P[i + 1] + SlerpDir(snapshot[i] - snapshot[i + 1], J[i] - J[i + 1], g) * SegAt(seg, i);
        float y = HeavyLift(g);
        Vector3 pivot = P[hips], arm = P[girdle] - pivot;
        float am = arm.magnitude;
        if (am > 1e-6f && y != 0f)
        {
            Vector3 to = arm + up * y;
            Quaternion q = Quaternion.FromToRotation(arm, to.normalized * am);
            for (int i = 0; i < hips; i++) P[i] = pivot + q * (P[i] - pivot);
        }
        for (int i = 0; i < n; i++) { J[i] = P[i]; AirWeight[i] = 1f - g; }
    }

    const float kStepCap = 3f;   // body lengths per second x sqrt s: touchdownFromHover's / drapeOwnHeading's step cap (0.024 L a tick for Vesper)
    float StepCap(float dt) => kStepCap * sp.BodyLength * scale / T * dt;
    // Test-only (RED of the step caps of FlightSpec.touchdownFromHover and drapeOwnHeading): no cap
    internal static bool NoStepCapsForTest;

    // Test-only (REDs of FlightSpec.launchTailBySegment): the segment blend without its bend cones / the tail's walking frames.
    internal static bool NoLaunchTailConeForTest, WalkingLaunchTailFramesForTest;

    // After the walking sub-step's frames: a twisting chain's launch body is the air chain itself (BeforeLegs), so
    // its frames are the chain's (the walking frames' head follows the ground heading, not the rising head).
    internal void AfterFrames()
    {
        if (Mode == FlightMode.Launch && Chain.Twist != null) { Chain.WriteRotations(sim.Rotations); sim.RigidHeadFromRotations(); }
        else if (Mode == FlightMode.Launch && f.launchTailBySegment && !WalkingLaunchTailFramesForTest)
        {
            // FlightSpec.launchTailBySegment: behind the girdle the launch's own frames (BeforeLegs' UpFrames: up carried
            // down the blended body), not the walking frames' - their up is the ground's projected across each segment
            // and rolled a tail segment over as the rising tail swept it through vertical
            for (int i = girdle + 1; i < n; i++) sim.Rotations[i] = CreatureSim.Basis(Chain.Forward[i], Chain.Up[i]);
        }
        if (Mode == FlightMode.Launch && Chain.Twist == null && f.launchHeadOnNeck && sp.RigidHead < 2 && n > 1 && AirWeight[0] > 0f)
        {
            // FlightSpec.launchHeadOnNeck: the walking frames keep the head on the ground heading; it turns with its
            // rising neck as the air takes it (the air chain's head frame: along its front segment), so the steep
            // launch neck no longer folds over a level head. (A rigid head's frame already follows its neck chord.)
            Vector3[] J = sim.Joints;
            Vector3 fw = J[0] - J[1];
            if (fw.sqrMagnitude > 1e-6f)
            {
                fw.Normalize();
                Vector3 u = Vector3.ProjectOnPlane(sim.Rotations[1] * Vector3.up, fw);
                if (u.sqrMagnitude > 1e-6f)
                    sim.Rotations[0] = Quaternion.Slerp(sim.Rotations[0], CreatureSim.Basis(fw, u.normalized), AirWeight[0]);
            }
        }
    }

    // Perched (or any flyer on the ground): joints past the edge of what they stand on hang - a tail over a
    // branch or a rock's edge - instead of being pulled straight down onto the ground far below (a fold at
    // the edge). A joint hangs when its ground lies more than kHangDrop below the last supported joint's
    // ground (or its probe found none). The hanging run stays in the vertical plane of the last supported
    // segment (a nearly vertical segment has no reliable direction along the ground; the walking chain step
    // would kink it) and pitches down toward kHangPitchDeg, each segment at most its joint's bend limit
    // steeper than the one before; where it reaches the ground below it bends back to level within the same
    // limits and the rest lies on the ground. True when it moved a joint.
    internal bool Drape(float dt, Vector3[] path, Vector3[] pathUp, Vector3[] groundPoint, float seg)
    {
        if (Mode != FlightMode.Ground && Mode != FlightMode.Touchdown) { Array.Clear(hung, 0, n); return false; }
        Vector3[] probed = sim.ProbedGround;
        bool[] sup = sim.Supported;
        if (probed == null) { Array.Clear(hung, 0, n); return false; }
        float drop = kHangDrop * scale, rate = kHangRateDeg / T * dt;
        bool moved = f.perchFrontLevel && HoldFrontOnPerch(path, pathUp, groundPoint, probed, sup, drop);
        // the first joint (behind the girdle) whose ground falls away: the support's edge
        int a = -1;
        for (int i = Mathf.Max(2, girdle); i < n; i++)
        {
            Vector3 u = pathUp[i];
            float support = Vector3.Dot(groundPoint[i - 1], u);
            if (!sup[i] || Vector3.Dot(probed[i], u) < support - drop) { a = i; break; }
        }
        if (a < 0) return (f.drapeOwnHeading && !NoStepCapsForTest && CapSettling(path, pathUp, groundPoint, n, n, dt, seg)) || moved;
        Vector3 upF = pathUp[a];
        Vector3 hb = Vector3.ProjectOnPlane(path[a - 1] - path[a - 2], upF);
        if (hb.sqrMagnitude < 1e-10f) hb = Vector3.ProjectOnPlane(path[a] - path[a - 1], upF);
        if (hb.sqrMagnitude < 1e-10f) return (f.drapeOwnHeading && !NoStepCapsForTest && CapSettling(path, pathUp, groundPoint, n, n, dt, seg)) || moved;
        hb.Normalize();
        Vector3 down = -upF;
        float pitch0 = Mathf.Asin(Mathf.Clamp(Vector3.Dot((path[a - 1] - path[a - 2]).normalized, down), -1f, 1f)) * Mathf.Rad2Deg;
        // pass 1: where the hanging run reaches the ground below (b), pass 2: lay it, easing back to level there
        int b = n;
        bool own = f.drapeOwnHeading;
        float minPlanar = kDrapeMinPlanar * seg;
        for (int pass = 0; pass < 2; pass++)
        {
            float prevPitch = pitch0;
            Vector3 prev = path[a - 1];
            Vector3 h = hb;
            for (int i = a; i < (pass == 0 ? n : b); i++)
            {
                Vector3 d = path[i] - path[i - 1];
                if (own)
                {
                    // FlightSpec.drapeOwnHeading: each hanging segment pitches down in its own vertical plane (the walked
                    // segment's heading, blended with the one before's: a nearly vertical one keeps it), so a change of the edge
                    // joint or of the reference segment's heading no longer swings the whole hanging run about the edge
                    Vector3 hp = Vector3.ProjectOnPlane(d, upF) + h * (segLen == null ? minPlanar : kDrapeMinPlanar * segLen[i - 1]);
                    if (hp.sqrMagnitude > 1e-12f) h = hp.normalized;
                }
                float pitch = d.sqrMagnitude > 1e-12f ? Mathf.Asin(Mathf.Clamp(Vector3.Dot(d.normalized, down), -1f, 1f)) * Mathf.Rad2Deg : prevPitch;
                pitch = Mathf.MoveTowards(pitch, kHangPitchDeg, rate);
                float lim = sp.joints[i - 1].rigid ? 0f : sp.joints[i - 1].bendLimitDeg;
                pitch = Mathf.Clamp(pitch, prevPitch - lim, prevPitch + lim);
                if (pass == 1 && b < n) pitch = Mathf.Min(pitch, lim * (b - i));
                float pr = pitch * Mathf.Deg2Rad;
                Vector3 p = prev + (h * Mathf.Cos(pr) + down * Mathf.Sin(pr)) * SegAt(seg, i - 1);
                float clear = sp.joints[i].clearance * scale;
                if (pass == 0)
                {
                    // reached its own ground: from here on the body lies on the ground (the walking code)
                    if (sup[i] && Vector3.Dot(p - probed[i], upF) <= clear) { b = i; break; }
                }
                else
                {
                    if (own && !NoStepCapsForTest)
                    {
                        // FlightSpec.drapeOwnHeading: a hanging joint moves at most StepCap a sub-step from where it hung
                        Vector3 from = hung[i] ? hangAt[i] : path[i];
                        Vector3 dd = p - from;
                        float dm = dd.magnitude, capS = StepCap(dt);
                        if (dm > capS)
                        {
                            p = from + dd * (capS / dm);
                            // FlightSpec.drapeCapKeepsLength: the capped joint laid again at its segment's length from the
                            // joint before it (the length restore after the drape then has nothing to relay)
                            if (f.drapeCapKeepsLength)
                            {
                                Vector3 v = p - prev;
                                float vm = v.magnitude;
                                if (vm > 1e-6f) p = prev + v * (SegAt(seg, i - 1) / vm);
                            }
                        }
                    }
                    path[i] = p;
                    groundPoint[i] = p - pathUp[i] * clear;
                    hangAt[i] = p;
                }
                prev = p; prevPitch = pitch;
            }
        }
        if (own && !NoStepCapsForTest) CapSettling(path, pathUp, groundPoint, a, b, dt, seg);
        return true;
    }

    // FlightSpec.drapeOwnHeading (the step cap): the joints past the support's edge that lie on the ground again (from b),
    // and joints that were hanging and are supported again, move at most StepCap a sub-step from where they were until
    // they are back - the edge or the run's end moving to another joint relaid the run behind it at once (over a rock's
    // corner the tail 0.5-1.4 m in a tick). a, b: the hanging run [a, b) just laid (a = b = n: none). True when it moved one.
    bool CapSettling(Vector3[] path, Vector3[] pathUp, Vector3[] groundPoint, int a, int b, float dt, float seg)
    {
        float capS = StepCap(dt);
        bool moved = false;
        for (int i = girdle + 1; i < n; i++)
        {
            if (i >= a && i < b) { hung[i] = true; continue; }   // (laid and capped in Drape)
            bool was = hung[i];
            hung[i] = i >= a;
            if (was)
            {
                Vector3 dd = path[i] - hangAt[i];
                float dm = dd.magnitude;
                if (dm > capS)
                {
                    path[i] = hangAt[i] + dd * (capS / dm);
                    if (f.drapeCapKeepsLength)
                    {
                        // FlightSpec.drapeCapKeepsLength: laid again at its segment's length from the joint before it
                        Vector3 v = path[i] - path[i - 1];
                        float vm = v.magnitude;
                        if (vm > 1e-6f) path[i] = path[i - 1] + v * (SegAt(seg, i - 1) / vm);
                    }
                    groundPoint[i] = path[i] - pathUp[i] * (sp.joints[i].clearance * scale);
                    hung[i] = true;   // (still on its way)
                    moved = true;
                }
            }
            if (hung[i]) hangAt[i] = path[i];
        }
        return moved;
    }

    // FlightSpec.perchFrontLevel: perched and standing (a perch touchdown, or on the ground after one with Halt), the joints
    // ahead of the girdle whose ground falls away past the support's edge (the head and neck held out over a rock's edge)
    // keep the support's ground: each is raised to the ground of the joint behind it. Without it the head was grounded on
    // the floor below, the length restore (from the head) dragged the neck down after it, the neck's probes - their clearance
    // point now nearer the floor than the rock's top - took the floor, and the whole body sank into the rock's footprint.
    // True when it moved a joint.
    bool HoldFrontOnPerch(Vector3[] path, Vector3[] pathUp, Vector3[] groundPoint, Vector3[] probed, bool[] sup, float drop)
    {
        if (Mode == FlightMode.Touchdown ? landSource == 0 : !(Perched && sim.Halt)) return false;
        bool moved = false;
        for (int i = girdle - 1; i >= 0; i--)
        {
            Vector3 u = pathUp[i];
            float support = Vector3.Dot(groundPoint[i + 1], u), own = Vector3.Dot(groundPoint[i], u);
            if (sup[i] && Vector3.Dot(probed[i], u) >= support - drop) continue;
            float lift = support - own;
            if (lift <= 0f) continue;
            path[i] += u * lift;
            groundPoint[i] += u * lift;
            moved = true;
        }
        return moved;
    }

    // ------------------------------------------------------------------ FlightSpec.launchStaged (QuadLaunch staged)
    // A struggling launch (rev 3 task 4). Times in s at scale 1 (x sqrt s), speeds in m/s at scale 1 (x sqrt s):
    //   run-up    (launchRunStrides > 0, open ground, room ahead) the walk at up to launchRunSpeed x its speed, the strides
    //             quicker and longer (CreatureSim / CreatureLegs.RunBoost), straight ahead, until each wing arm has begun
    //             launchRunStrides steps and both wrists are down; the launch is from the run (its speed carried).
    //   0         the forearm push: the chest up at launchPushUp, forward at the ground speed + launchPushForward; the wrists
    //             leave (the arms handed to the wings, still folded); the body ahead of the hips pitches about them, the
    //             hips sink (kHipDrop of the leg's reach, + the crouch a run-up did not make) until D, the crouch is held; the
    //             hind feet are gathered (a step to just ahead of their rest points where they are not there already) and
    //             stay planted.
    //   D / 2     the hind kick (+ launchKickUp / launchKickForward spread over [D / 2, D]); the wings unfold and beat, the
    //             rate x launchBeatBoost (each stroke weaker by as much), easing back to 1 by launchBeatBoostSeconds.
    //   D         (launchHindDelay) the hind feet leave, stretched behind (a hip that outruns its leg's reach before then lifts
    //             its foot by the leg's own stretch): the hind body and the tail are handed to the air chain hips first.
    const float kUnfold = 0.3f;          // the wings unfold over this from the kick's start
    const float kMaxPitchDeg = 50f;      // the trunk's pitch up about the hips at most (beyond: the whole body rises)
    const float kRunRoom = 1f;           // body lengths clear ahead of the head (in the enclosure, past obstacles) for a run-up
    const float kRunRamp = 0.5f;         // the run's boost eases in over this
    const float kRunMax = 6f;            // a run-up never lasts longer
    const float kRunCarry = 0.2f;        // the run's speed carried into the launch: low-passed over this
    const float kPlantEase = 0.15f;      // a hind foot gathered for the kick steps to its plant over this
    const float kGatherLead = 0.3f;      // ... at its rest point ahead by what the body travels in this
    const float kGatherNear = 0.15f;     // x the leg's reach: a hind foot this near its gathered plant stays put
    const float kGatherLift = 0.5f;      // x the leg's stepLift: the gathering step's arc
    const float kLabourDemand = 0.25f;   // the stroke demand at least this while the beat is boosted (fading with it)
    const float kHipDrop = 0.35f;        // x the hind leg's reach (thigh + shin): the hips sink by this until the hind feet leave
    bool staged;                         // this launch is staged
    bool running;                        // the run-up is on
    float runTime, runAlt;
    Vector3 runDir, launchHeading;
    readonly int[] runSteps;             // per wing: steps its arm began in the run-up
    readonly bool[] runWas;              // per wing: its arm was stepping last sub-step
    readonly Vector3[] hindPlant;        // per leg: the planted foot (ankle) at the forearm push
    readonly Vector3[] hindFrom;         // ... where it was then (a foot in mid-step: in the air)
    // FlightSpec.launchLegHold: per hind leg the metatarsus (world) and the foot frame at the push (held while planted), and
    // the leg as last drawn while planted - thigh, shin, metatarsus (the hips' attach frame, m at scale 1) and the foot frame
    // (attach frame) - the walked leg once released (null = off)
    readonly Vector3[] holdMeta, heldTh, heldSn, heldMt;
    readonly Quaternion[] holdFoot, heldFr;
    readonly bool[] heldSeen;
    float runCarry = -1f;                // the run-up's speed, low-passed (-1: no run-up)
    float hipReach;                      // the hind legs' reach (thigh + shin, m), the hip drop's measure
    float hipCrouch;                     // the launch's crouch depth (m) the walking body was not crouched by at the push
    const int kDropFade = 4;
    float releaseAt = -1f;               // ModeTime the hind feet left (-1: still planted)
    float pushFwd = 1f, pushUpScale = 1f;   // the push's and kick's forward / upward shares (an obstacle ahead: kSteep*)
    const float kSteepLook = 1f, kSteepForward = 0.4f, kSteepUp = 1.6f;   // s at scale 1 of the push's travel looked along; shares
    float vaultY, floorGap;              // the girdle's height at the push; the air floor's lift of it then (-1: not yet)
    float boostClock = -1f;              // s since the wings started (-1: not started / the boost is over)
    public bool RunningUp => running;
    // The staged launch's girdle speed along the ground at the forearm push (m/s; debug and tests).
    public float LaunchSpeed { get; private set; }
    // The staged launch's hind feet have left (debug and tests).
    public bool HindReleased => Mode == FlightMode.Launch ? releaseAt >= 0f : Mode != FlightMode.Ground;

    // Room for a run-up straight ahead: open ground (not perched, nothing but the terrain under the girdle), kRunRoom body
    // lengths ahead of the head inside the enclosure's safe disc and clear of obstacles.
    bool RunRoom(out Vector3 dir)
    {
        Vector3 up = Up(sim.Joints[girdle]);
        dir = Vector3.ProjectOnPlane(TrunkOrHeadForward(), up);
        if (Perched || dir.sqrMagnitude < 1e-8f) return false;
        dir.Normalize();
        if (ProbeDown(sim.Joints[girdle], out _, out _, out int source) && source != 0) return false;
        Vector3 head = sim.Joints[0], end = head + dir * (kRunRoom * sp.BodyLength * scale);
        if (sim.Bounds.HasValue && sim.Bounds.Value.PlanarDistance(end) > sim.Bounds.Value.safeRadius) return false;
        // (swept at half the head's height over the ground: a rock lower than the head is in the way too)
        Vector3 down = up * (0.5f * sp.joints[0].clearance * scale);
        return LegClear(head - down, end - down);
    }

    void BeginRun(Vector3 dir, float altitudeGoal)
    {
        running = true; runTime = 0f; runDir = dir; runAlt = altitudeGoal; runCarry = sim.Speed;
        for (int w = 0; w < runSteps.Length; w++) { runSteps[w] = 0; runWas[w] = sim.Legs[sp.wings[w].leg].stepping; }
    }

    // One run-up sub-step: the walk straight ahead at the eased-in boost; the forearm push once each arm has begun its strides
    // and both wrists are down (or kRunMax has passed).
    void RunStep(float dt)
    {
        runTime += dt;
        float b = 1f + (f.launchRunSpeed - 1f) * Smooth01(runTime / (kRunRamp * T));
        sim.RunBoost = b; sim.LegsInternal.RunBoost = b;
        sim.GroundSubStep(dt, sim.Joints[0] + runDir * (sp.BodyLength * scale));
        runCarry += (sim.Speed - runCarry) * (1f - Mathf.Exp(-dt / (kRunCarry * T)));
        LegState[] legs = sim.Legs;
        int least = int.MaxValue;
        bool down = true;
        for (int w = 0; w < runSteps.Length; w++)
        {
            bool st = legs[sp.wings[w].leg].stepping;
            if (st && !runWas[w]) runSteps[w]++;
            runWas[w] = st;
            if (runSteps[w] < least) least = runSteps[w];
            down &= !st;
        }
        if ((least >= f.launchRunStrides && down) || runTime >= kRunMax * T)
        {
            running = false;
            sim.RunBoost = 1f; sim.LegsInternal.RunBoost = 1f;
            Vault(runAlt);
        }
    }

    // Before the air step: the wings start with the hind kick (D / 2); the hind feet leave at D and the crouch is let go;
    // the beat boost.
    void StagedBegin(float dt)
    {
        float t = ModeTime / T, d = f.launchHindDelay;
        if (boostClock < 0f && t >= 0.5f * d) { boostClock = 0f; Wings.ResetStroke(1f); }
        if (releaseAt < 0f && t >= d) { releaseAt = ModeTime; sim.Crouch = 0f; }
        if (boostClock >= 0f) StepBoost(dt);
    }

    // After the air step: the air floor's lift of the girdle at the push (StagedPose); the hind kick's speed, spread over
    // [D / 2, D].
    void StagedKick(float dt)
    {
        if (floorGap < 0f) floorGap = Mathf.Max(0f, Model.Altitude - vaultY);
        float t = ModeTime / T, d = f.launchHindDelay;
        if (t < 0.5f * d || t - dt / T >= d) return;
        float share = Mathf.Min(dt / T, Mathf.Min(t, d) - Mathf.Max(t - dt / T, 0.5f * d)) / (0.5f * d);
        if (share > 0f) Model.Velocity += (launchHeading * (f.launchKickForward * pushFwd) + Model.Up * (f.launchKickUp * pushUpScale)) * (T * share);
    }

    // The launch is over once the hind body and the tail are the air chain's (as long after the release as the shipped
    // launch takes) and the shipped launch's own time has passed.
    bool StagedDone() => releaseAt >= 0f && ModeTime - releaseAt >= kLaunchTime * T * (1f + kHeadLead) && ModeTime >= kLaunchTime * T * (1f + kHeadLead);

    // The beat boost's clock: launchBeatBoost held for the first half of launchBeatBoostSeconds, eased back to 1 by its end.
    void StepBoost(float dt)
    {
        boostClock += dt;
        float B = f.launchBeatBoost, S = f.launchBeatBoostSeconds * T;
        if (!(B > 0f) || B == 1f || !(S > 0f) || boostClock >= S)
        {
            Wings.Boost = 1f; Model.DemandMin = 0f;
            if (Mode != FlightMode.Launch) boostClock = -1f;   // (launching, the clock still says the wings have started)
            return;
        }
        float hold = 0.5f * S;
        Wings.Boost = boostClock <= hold ? B : 1f + (B - 1f) * (1f - Smooth01((boostClock - hold) / (S - hold)));
        // labouring: the wings work hard while boosted (no glide right after the launch), the floor fading with the boost
        Model.DemandMin = kLabourDemand * (Wings.Boost - 1f) / (B - 1f);
    }

    // Per joint's air weight: ahead of the girdle the shipped head-first blend; behind it none while the hind feet are
    // planted, then the hips first and the tail last over the shipped launch's time.
    float StagedWeight(int i, float t)
    {
        if (i <= girdle) return Smooth01(t - kHeadLead * i / Mathf.Max(1, n - 1));
        if (releaseAt < 0f) return 0f;
        float tr = (ModeTime - releaseAt) / (kLaunchTime * T);
        return Smooth01(tr - kHeadLead * (i - girdle - 1) / Mathf.Max(1, n - 2 - girdle));
    }

    // The walking body as the push holds it: the body ahead of the hips pitched about them until the girdle stands at the
    // flight's height (less the floor's lift at the push, eased in; at most kMaxPitchDeg up; beyond it the whole body rises - the hips lift, the hind legs
    // stretch), then the whole body moved along the ground under the flight's girdle (the hips go with it: the planted hind
    // feet are left behind).
    void StagedPose(Vector3[] J)
    {
        Vector3 up = Model.Up;
        // the push drives the hips down and forward (the legs stretch out behind): the hips sink by kHipDrop of the leg's reach
        // (+ the launch's crouch depth a run-up launch did not crouch) until the hind feet leave, the tail's root with them
        // (fading over kDropFade joints behind the hips)
        float kick = Smooth01(ModeTime / (f.launchHindDelay * T));
        if (kick > 0f && hipReach > 0f)
        {
            float drop = (kHipDrop * hipReach + hipCrouch) * kick;
            // (the whole body ahead of the hips lowered with them - the pitch below raises the girdle again - so the trunk is
            // not kinked at the hips: the air chain's bend cones would straighten that back out in the launch blend)
            for (int i = 0; i < n && i < hips + kDropFade; i++) J[i] -= up * (i <= hips ? drop : drop * (1f - (i - hips) / (float)kDropFade));
            // FlightSpec.launchTailStraight: the tail's sideways bends taken out - each segment's direction turned toward the
            // vertical plane of the launch's line through the hips (the tail runs straight back between the legs kicking
            // back), by the share eased in with the kick; exact lengths
            if (f.launchTailStraight > 0f && hips + 1 < n)
            {
                Vector3 side = Vector3.Cross(up, launchHeading);
                if (side.sqrMagnitude > 1e-12f)
                {
                    side.Normalize();
                    float ws = f.launchTailStraight * kick;
                    Vector3 prev = J[hips], prevOld = J[hips];
                    for (int i = hips + 1; i < n; i++)
                    {
                        Vector3 d = J[i] - prevOld, flat = d - side * Vector3.Dot(d, side);
                        prevOld = J[i];
                        float len = d.magnitude;
                        Vector3 nd = flat.sqrMagnitude > 1e-12f ? SlerpDir(d, flat, ws) * len : d;
                        J[i] = prev + nd;
                        prev = J[i];
                    }
                }
            }
        }
        Vector3 pivot = J[hips], arm = J[girdle] - pivot;
        float am = arm.magnitude;
        // (the flight's height less the air floor's lift at the push, eased in until the hind feet leave: the floor lifts a
        // girdle below its clearance - the crouch, a perch's edge - to it at once, Vesper off a rock 1.1 m in a tick)
        float gap = floorGap > 0f ? floorGap * (1f - Smooth01(ModeTime / (f.launchHindDelay * T))) : 0f;
        float rise = Model.Altitude - gap - Vector3.Dot(J[girdle], up);
        if (am > 1e-6f)
        {
            float h0 = Vector3.Dot(arm, up), maxH = am * Mathf.Sin(kMaxPitchDeg * Mathf.Deg2Rad);
            float h1 = Mathf.Clamp(h0 + rise, -maxH, maxH), lift = h0 + rise - h1;
            Vector3 planar = Vector3.ProjectOnPlane(arm, up);
            if (planar.sqrMagnitude > 1e-12f && Mathf.Abs(h1 - h0) > 1e-6f)
            {
                Vector3 to = planar.normalized * Mathf.Sqrt(Mathf.Max(0f, am * am - h1 * h1)) + up * h1;
                Quaternion q = Quaternion.FromToRotation(arm, to);
                for (int i = 0; i < hips; i++) J[i] = pivot + q * (J[i] - pivot);
            }
            if (lift > 0f) for (int i = 0; i < n; i++) J[i] += up * lift;
        }
        Vector3 shift = Vector3.ProjectOnPlane(Model.Position - J[girdle], up);
        for (int i = 0; i < n; i++) J[i] += shift;
    }


    // ------------------------------------------------------------------ bones

    // After the legs' bones: the wings (arms handed between legs and wings), tucked hind legs in the air.
    internal void WriteBones(Matrix4x4[] dst, int offsetIndex)
    {
        LegState[] legs = sim.Legs;
        LegSpec[] specs = sp.legs;
        // wings
        for (int w = 0; w < Wings.Count; w++)
        {
            int l = sp.wings[w].leg;
            ref LegState ls = ref legs[l];
            Vector3 target = Wings.FlightWristTarget(w, out Vector3 shoulder);
            Vector3 legFoot = ls.foot;
            Vector3 legWrist = legFoot;
            // WingSpec.groundHandHeight: the wrist held above the walked contact, the hand curving down to it (HandOffset)
            bool hand = sp.wings[w].groundHandHeight > 0f;
            Vector3 handOff = hand ? HandOffset(w, l, ref ls) : Vector3.zero;
            if (hand) { if (armBlend > 0f) legWrist += handOff; }   // launching / touching down: from the held-up wrist
            else if (armBlend > 0f && wristLift[w] > 0f) // launching / touching down: from the raised wing-walk wrist
                legWrist += (ls.footNormal.sqrMagnitude > 0.5f ? ls.footNormal : sim.Rotations[specs[l].attachJoint] * Vector3.up) * wristLift[w];
            Vector3 wristTarget = armBlend >= 1f ? target : armBlend <= 0f ? legFoot : Vector3.Lerp(legWrist, target, armBlend);
            Vector3 sh = armBlend <= 0f ? ls.shoulder : shoulder;
            LegSpec arm = specs[l];
            float fold = Mathf.Max(foldFloor, Wings.State[w].fold);
            // (WingSpec.flightPole: the pole blended from the crutch's to the flight's by the arm's hand-over and the fold)
            Vector3 elbow = TwoBoneIK.Solve(sh, wristTarget, arm.upperLength * scale, arm.lowerLength * scale, Wings.ArmPole(w, armBlend, fold), out Vector3 wrist);
            if (armBlend <= 0f) { elbow = ls.elbow; wrist = ls.foot; fold = 1f; }
            Wings.PoseBetween(w, sh, elbow, wrist, fold, armBlend);
            if (hand)
            {
                // the hand on the ground: the arm drawn to the held-up wrist (the gait's foot point stays the contact; the
                // offset leans toward the shoulder, so the shorter reach is always in range)
                if (armBlend <= 0f)
                {
                    elbow = TwoBoneIK.Solve(sh, ls.foot + handOff, arm.upperLength * scale, arm.lowerLength * scale, Wings.ArmPole(w), out wrist);
                    Wings.PoseBetween(w, sh, elbow, wrist, fold, 0f);
                    // the forearm's end is the wrist, not the contact (LegState.ankle: F3's arm line, a limb mesh's shin);
                    // ls.foot stays the gait's planted point (in the handover both are the wrist, below)
                    ls.ankle = wrist;
                }
                Wings.HandWeight[w] = 1f - Mathf.Clamp01(armBlend);
                Wings.HandContact[w] = armBlend <= 0f ? ls.foot : wrist - handOff * Wings.HandWeight[w];
            }
            else if (armBlend <= 0f && sp.wings[w].groundWristLift > 0f)
            {
                // standing on the thumb claws (WingSpec.groundWristLift): the wrist raised off the foot point until
                // the thumb's tip is on it, at most groundWristLift (two passes: the hand frame follows the arm)
                Vector3 fu = ls.footNormal.sqrMagnitude > 0.5f ? ls.footNormal : sim.Rotations[arm.attachJoint] * Vector3.up;
                float hMax = sp.wings[w].groundWristLift * scale, h = hMax;
                for (int pass = 0; pass < 2; pass++)
                {
                    elbow = TwoBoneIK.Solve(sh, ls.foot + fu * h, arm.upperLength * scale, arm.lowerLength * scale, Wings.ArmPole(w), out wrist);
                    Wings.PoseBetween(w, sh, elbow, wrist, fold, 0f);
                    h = Mathf.Clamp(h - Vector3.Dot(Wings.ThumbTip(w) - ls.foot, fu), 0f, hMax);
                }
                elbow = TwoBoneIK.Solve(sh, ls.foot + fu * h, arm.upperLength * scale, arm.lowerLength * scale, Wings.ArmPole(w), out wrist);
                Wings.PoseBetween(w, sh, elbow, wrist, fold, 0f);
                if (sp.wings[w].thumbPlant)
                {
                    // the claw's tip onto the foot point in 3D (WingSpec.thumbPlant): the wrist target moved by the claw's
                    // miss, a few passes (the hand frame follows the arm a little each time)
                    Vector3 wt = ls.foot + fu * h;
                    for (int pass = 0; pass < kThumbPlantPasses; pass++)
                    {
                        wt -= Wings.ThumbTip(w) - ls.foot;
                        elbow = TwoBoneIK.Solve(sh, wt, arm.upperLength * scale, arm.lowerLength * scale, Wings.ArmPole(w), out wrist);
                        Wings.PoseBetween(w, sh, elbow, wrist, fold, 0f);
                    }
                    h = Mathf.Clamp(Vector3.Dot(wrist - ls.foot, fu), 0f, hMax);
                }
                wristLift[w] = h;
            }
            // the arm as the renderer's bounds and the debug view see it (on the ground the foot stays the gait's)
            ls.shoulder = sh; ls.elbow = elbow;
            if (armBlend > 0f) ls.foot = ls.ankle = wrist;
        }
        Wings.WriteBones(dst, offsetIndex);

        // hind legs: tucked back under the belly in the air, blended by the air weight at their joint
        Vector3 sc = Vector3.one * scale;
        for (int l = 0; l < specs.Length; l++)
        {
            if (wingLeg[l]) continue;
            float w = Mode == FlightMode.Ground ? 0f : AirWeight[specs[l].attachJoint];
            // (FlightSpec.launchStaged: the hind feet stay where they were planted until they leave, then tuck from there)
            bool planted = staged && Mode == FlightMode.Launch;
            if (w <= 0f && !planted) continue;
            LegSpec s = specs[l];
            ref LegState ls = ref legs[l];
            Quaternion ar = sim.Rotations[s.attachJoint];
            Vector3 so = s.shoulderOffset; so.x *= s.side;
            Vector3 shoulder = sim.Joints[s.attachJoint] + ar * (so * scale);
            float reach = (s.upperLength + s.lowerLength) * scale * f.LegTuckReach;
            Vector3 tuckDir = ar * new Vector3(f.LegTuckOut * s.side, -f.LegTuckDown, -1f).normalized;
            // the IK end is the ankle (LegState.ankle; the foot hangs below it by the ankle height)
            float ah = sim.LegsInternal.AnkleHeight(l) * scale;
            Vector3 from = ls.ankle;
            if (planted)
            {
                float e = Mathf.Clamp01(ModeTime / (kPlantEase * T));
                from = Vector3.Lerp(hindFrom[l], hindPlant[l], Smooth01(e));
                if (hindFrom[l] != hindPlant[l]) from += (ar * Vector3.up) * (kGatherLift * s.stepLift * scale * Mathf.Sin(Mathf.PI * e));
            }
            // FlightSpec.legAirStance: the standing shape, turned about the hip (replaces the tuck and the trail)
            if (stanceThigh != null) { WriteStanceLeg(dst, offsetIndex, l, ref ls, ar, shoulder, from, planted, w, sc); continue; }
            // FlightSpec.legTrail: the trail along the tail line, swung forward to the landing reach (legReach); the pole and
            // the foot turned with the leg from its standing direction
            float lw = 0f; Quaternion legTurn = Quaternion.identity;
            if (f.legTrail)
            {
                lw = Smooth01(legReach);
                TrailTarget(l, shoulder, ar, lw, out tuckDir, out reach);
                legTurn = Quaternion.FromToRotation(ar * Vector3.down, tuckDir);
            }
            Vector3 foot = Vector3.Lerp(from, shoulder + tuckDir * reach, w);
            // FlightSpec.legSwingHz: the legs' weight - the trail swung by the spring's offset (a pendulum about the hip)
            if (legSwing != null && f.legTrail) foot += legSwing[l] * w;
            // touching down on a perch the foot comes down onto the branch from above (a straight blend from the
            // tuck swept the shin through it)
            if (Mode == FlightMode.Touchdown && landSource != 0) foot += (ar * Vector3.up) * (4f * w * (1f - w) * kPerchFootArc * scale);
            Vector3 pole = s.pole; pole.x *= s.side;
            pole = ar * pole;
            if (f.legTrail) pole = Vector3.Slerp(pole, legTurn * pole, w);
            Vector3 elbow = TwoBoneIK.Solve(shoulder, foot, s.upperLength * scale, s.lowerLength * scale, pole, out Vector3 ft);
            Quaternion upper = sim.LegsInternal.UpperRot(l, elbow - shoulder, ar);
            dst[offsetIndex + sp.LegBone(l, 0)] = Matrix4x4.TRS(shoulder, upper, sc);
            dst[offsetIndex + sp.LegBone(l, 1)] = Matrix4x4.TRS(elbow, CreatureWings.LowerRot(upper, ft - elbow), sc);
            Vector3 toe = ft - elbow;
            if (f.legTrail)
            {
                // the foot: its standing frame turned with the leg, pointed past the leg's line in the trail; from the walked
                // foot's frame by the air weight. The toes root at the sole (LegState.foot), the hock is the ankle.
                Quaternion airFoot = legTurn * ar;
                Vector3 toes = airFoot * Vector3.forward;
                Quaternion point = Quaternion.Slerp(Quaternion.identity, Quaternion.FromToRotation(toes, tuckDir),
                                                             (1f - lw) * f.LegTrailPointDeg / 90f);
                airFoot = point * airFoot;
                Vector3 gn = ls.footNormal.sqrMagnitude > 0.5f ? ls.footNormal.normalized : ar * Vector3.up;
                Vector3 gf = Vector3.ProjectOnPlane(toe.sqrMagnitude > 1e-12f ? toe : ar * Vector3.forward, gn);
                if (gf.sqrMagnitude < 1e-8f) gf = Vector3.ProjectOnPlane(ar * Vector3.forward, gn);
                Quaternion fr = Quaternion.Slerp(Quaternion.LookRotation(gf.normalized, gn), airFoot, w);
                Vector3 sole2 = ft - (fr * Vector3.up) * ah;
                dst[offsetIndex + sp.LegBone(l, 2)] = Matrix4x4.TRS(sole2, fr, sc);
                if (Mode != FlightMode.Touchdown) { ls.shoulder = shoulder; ls.elbow = elbow; ls.ankle = ft; ls.foot = sole2; }
                continue;
            }
            Vector3 fn = Vector3.Slerp(ls.footNormal.sqrMagnitude > 0.5f ? ls.footNormal : ar * Vector3.up, ar * Vector3.back, w);
            Vector3 ff = Vector3.ProjectOnPlane(toe.sqrMagnitude > 1e-12f ? toe : ar * Vector3.back, fn);
            if (ff.sqrMagnitude < 1e-8f) ff = Vector3.ProjectOnPlane(ar * Vector3.forward, fn);
            Vector3 sole = ft - fn.normalized * ah;
            dst[offsetIndex + sp.LegBone(l, 2)] = Matrix4x4.TRS(sole, Quaternion.LookRotation(ff.normalized, fn.normalized), sc);
            if (Mode != FlightMode.Touchdown) { ls.shoulder = shoulder; ls.elbow = elbow; ls.ankle = ls.foot = ft; }
        }
    }

    // ------------------------------------------------------------------ helpers

    // FlightSpec.legAirStance: hind leg l's first walking shape (before it has stood on the ground: spawned in the air), the
    // flat rest stance in its attach frame - the toes' contact at the rest offset on the ground (-clearance), the hock above
    // it leaned by the digitigrade lean and roll (CreatureLegs.Roll for the rest point), the knee by the leg's pole.
    void StanceShape(int l)
    {
        LegSpec s = sp.legs[l];
        Vector3 sh = s.shoulderOffset; sh.x *= s.side;
        Vector3 c = s.restOffset; c.x *= s.side; c.y = -sp.joints[s.attachJoint].clearance;
        Vector3 pole = s.pole; pole.x *= s.side;
        float ah = Mathf.Max(0f, s.AnkleHeight);
        Vector3 up = Vector3.up;
        if (ah > 0f && (s.hockRollDeg > 0f || s.hockLeanDeg > 0f))
        {
            float behind = (sh.z - c.z) / Mathf.Max(1e-5f, sp.LegReach(l));
            float a = s.hockRollDeg * Mathf.Deg2Rad * Mathf.Clamp01(behind / 0.35f) - s.hockLeanDeg * Mathf.Deg2Rad;
            up = new Vector3(0f, Mathf.Cos(a), Mathf.Sin(a));
        }
        Vector3 e = TwoBoneIK.Solve(sh, c + up * ah, s.upperLength, s.lowerLength, pole, out Vector3 a0);
        stanceThigh[l] = e - sh; stanceShin[l] = a0 - e; stanceMeta[l] = -up * ah;
        stanceFootRot[l] = Quaternion.identity;   // the attach frame's heading and up
    }

    // FlightSpec.legAirStance: on the ground (walking or standing; not in a launch's crouch or run-up), each planted hind leg's
    // shape in its attach frame low-passed into its walking shape (the first planted sub-step taken as it is). Per sub-step,
    // no allocation.
    void CaptureStance(float dt)
    {
        float k = 1f - Mathf.Exp(-dt / (kStanceTau * T));
        LegState[] legs = sim.Legs;
        for (int l = 0; l < sp.legs.Length; l++)
        {
            if (wingLeg[l] || legs[l].stepping) continue;
            ref LegState ls = ref legs[l];
            Quaternion ar = sim.Rotations[sp.legs[l].attachJoint], iq = Quaternion.Inverse(ar);
            Vector3 th = iq * ((ls.elbow - ls.shoulder) / scale), sn = iq * ((ls.ankle - ls.elbow) / scale), mt = iq * ((ls.foot - ls.ankle) / scale);
            Quaternion fr = iq * WalkedFootFrame(ref ls, ar);
            if (!stanceSeen[l]) { stanceThigh[l] = th; stanceShin[l] = sn; stanceMeta[l] = mt; stanceFootRot[l] = fr; stanceSeen[l] = true; continue; }
            stanceThigh[l] = Vector3.Lerp(stanceThigh[l], th, k);
            stanceShin[l] = Vector3.Lerp(stanceShin[l], sn, k);
            stanceMeta[l] = Vector3.Lerp(stanceMeta[l], mt, k);
            stanceFootRot[l] = Quaternion.Slerp(stanceFootRot[l], fr, k);
        }
    }

    // The walked foot's frame as CreatureLegs.WriteBones draws it (the hips' heading in the ground's plane, the ground's up).
    static Quaternion WalkedFootFrame(ref LegState ls, Quaternion ar)
    {
        Vector3 gn = ls.footNormal.sqrMagnitude > 0.5f ? ls.footNormal.normalized : Vector3.up;
        Vector3 gf = Vector3.ProjectOnPlane(ar * Vector3.forward, gn);
        if (gf.sqrMagnitude < 1e-8f) gf = Vector3.ProjectOnPlane(ar * Vector3.up, gn);
        if (gf.sqrMagnitude < 1e-8f) gf = Vector3.ProjectOnPlane(Vector3.forward, gn);
        return Quaternion.LookRotation(gf.normalized, gn);
    }

    // FlightSpec.legAirStance: hind leg l's bones in the air - its walking shape (the thigh and shin at their exact lengths)
    // flexed by legAirFoldDeg at the knee and at the hock (each about its own hinge), turned about the hip by legAirTuckDeg
    // (eased back to the stance by the flare's landing reach; with legSwingHz swung as a whole about the hip by the legs'
    // weight); from the walked leg (or, in a staged launch's plant, the leg solved to its planted hock) each segment turned
    // toward it by the hip's air weight w with exact lengths: the knee-forward / hock-back zig-zag is kept throughout.
    void WriteStanceLeg(Matrix4x4[] dst, int offsetIndex, int l, ref LegState ls, Quaternion ar, Vector3 shoulder, Vector3 from,
                        bool planted, float w, Vector3 sc)
    {
        LegSpec s = sp.legs[l];
        float lu = s.upperLength * scale, ll = s.lowerLength * scale;
        // FlightSpec.legAirFold: launching, the legs leave the ground with the fold's clock (from the hind feet's release) if
        // the hips' air weight is slower - the feet let go of the plant and tuck over legFoldSeconds
        if (f.legAirFold && Mode == FlightMode.Launch) w = Mathf.Max(w, Smooth01(legFold));
        // the air shape in the attach frame (m at scale 1)
        Vector3 th = SurfaceMath.Unit(stanceThigh[l], Vector3.down) * s.upperLength;
        Vector3 sn = SurfaceMath.Unit(stanceShin[l], Vector3.down) * s.lowerLength;
        Vector3 mt = stanceMeta[l];
        Quaternion fl = stanceFootRot[l];
        float fold = f.legAirFold ? 0f : f.legAirFoldDeg;   // (legAirFold: the landing reach unfolds to the walking shape itself)
        if (fold != 0f)
        {
            // positive rotation about cross(u, v) turns u toward v: the shin turned away from the thigh's line closes the knee
            Vector3 kx = Vector3.Cross(th, sn);
            if (kx.sqrMagnitude > 1e-12f) { Quaternion q = Quaternion.AngleAxis(fold, kx.normalized); sn = q * sn; mt = q * mt; fl = q * fl; }
            Vector3 hx = Vector3.Cross(sn, mt);
            if (hx.sqrMagnitude > 1e-12f) { Quaternion q = Quaternion.AngleAxis(fold, hx.normalized); mt = q * mt; fl = q * fl; }
        }
        Quaternion R = f.legAirFold ? ar : ar * Quaternion.AngleAxis(f.legAirTuckDeg * (1f - Smooth01(legReach)), Vector3.right);
        if (legSwing != null && !f.legAirFold)
        {
            Vector3 a1 = R * (th + sn);
            Vector3 a2 = a1 * scale + legSwing[l];
            if (a2.sqrMagnitude > 1e-12f) R = Quaternion.FromToRotation(a1, a2) * R;
        }
        if (airBody != null && w > 0f && !f.legAirFold) R = AirLegClear(l, shoulder, ar, R, th);
        Vector3 thAir = R * th, snAir = R * sn, mtAir = R * (mt * scale);
        Quaternion frAir = R * fl;
        if (f.legAirFold)
        {
            // the standing shape (as the landing reach holds it) folded by the fold's clock, unfolded by the landing reach:
            // each segment's direction turned toward the fold's (exact lengths)
            float k = Smooth01(legFold) * (1f - Smooth01(legReach));
            if (k > 0f)
            {
                FoldShape(l, ar, out Vector3 fTh, out Vector3 fSn, out Vector3 fMt, out Quaternion fFr);
                thAir = SlerpDir(thAir, fTh, k) * s.upperLength;
                snAir = SlerpDir(snAir, fSn, k) * s.lowerLength;
                mtAir = SlerpDir(mtAir, fMt, k) * mtAir.magnitude;
                frAir = Quaternion.Slerp(frAir, fFr, k);
                // the thigh kept out of the drawn body (FoldClear: the least swing down about the hip, usually none; the
                // body's bends and the tail's lift can bring the thigh's root in), the whole folded leg turned with it
                if (airBody != null && w > 0f)
                {
                    Quaternion c = FoldClear(l, shoulder, ar, thAir);   // (thAir: m at scale 1)
                    thAir = c * thAir; snAir = c * snAir; mtAir = c * mtAir; frAir = c * frAir;
                }
            }
        }
        // the walked leg: the gait's (or solved to the planted hock), its foot frame as CreatureLegs.WriteBones draws it
        Vector3 wThigh, wShin, wMeta = ls.foot - ls.ankle;
        if (planted)
        {
            Vector3 pole = s.pole; pole.x *= s.side;
            Vector3 el = TwoBoneIK.Solve(shoulder, from, lu, ll, ar * pole, out Vector3 an);
            wThigh = el - shoulder; wShin = an - el;
        }
        else { wThigh = ls.elbow - ls.shoulder; wShin = ls.ankle - ls.elbow; }
        Quaternion frWalk = WalkedFootFrame(ref ls, ar);
        // FlightSpec.launchLegHold: planted, the metatarsus and the foot frame as at the push; released, the leg as last drawn
        // planted (in the hips' frame) - not the gait's leg state, which the gait still re-solves under the launch
        bool hold = holdMeta != null && staged && Mode == FlightMode.Launch;
        if (hold && releaseAt < 0f) { wMeta = holdMeta[l]; frWalk = holdFoot[l]; }
        else if (hold && heldSeen[l])
        {
            wThigh = ar * heldTh[l]; wShin = ar * heldSn[l]; wMeta = ar * (heldMt[l] * scale); frWalk = ar * heldFr[l];
        }
        Vector3 elbow = shoulder + SlerpDir(wThigh, thAir, w) * lu;
        Vector3 ankle = elbow + SlerpDir(wShin, snAir, w) * ll;
        Vector3 foot = ankle + SlerpDir(wMeta, mtAir, w) * Mathf.Lerp(wMeta.magnitude, mtAir.magnitude, w);
        Quaternion fr = Quaternion.Slerp(frWalk, frAir, w);
        Quaternion upper = sim.LegsInternal.UpperRot(l, elbow - shoulder, ar);
        dst[offsetIndex + sp.LegBone(l, 0)] = Matrix4x4.TRS(shoulder, upper, sc);
        dst[offsetIndex + sp.LegBone(l, 1)] = Matrix4x4.TRS(elbow, CreatureWings.LowerRot(upper, ankle - elbow), sc);
        dst[offsetIndex + sp.LegBone(l, 2)] = Matrix4x4.TRS(foot, fr, sc);
        if (Mode != FlightMode.Touchdown) { ls.shoulder = shoulder; ls.elbow = elbow; ls.ankle = ankle; ls.foot = foot; }
        if (hold && releaseAt < 0f)
        {
            Quaternion iq = Quaternion.Inverse(ar);
            heldTh[l] = iq * (elbow - shoulder); heldSn[l] = iq * (ankle - elbow); heldMt[l] = iq * ((foot - ankle) / scale); heldFr[l] = iq * fr;
            heldSeen[l] = true;
        }
    }

    // FlightSpec.legAirFold: hind leg l's streamlined fold (world unit directions of the thigh, the shin and the metatarsus;
    // the foot's frame). The back line is the hips' back turned toward the tail's base (in the hips' own vertical plane) by
    // legFoldTail, the up the hips' up square to it. The thigh points legFoldThighDeg down from the back line and legFoldOutDeg out to the leg's side; the
    // shin folds up against it at the knee's angle (to the thigh's up side: a knee-forward leg's own bend), the metatarsus
    // back along the shin at the hock's angle (the hock's own, opposite bend); the toes point on past the metatarsus, curled
    // legFoldToeDeg away from the leg, their top toward it. Allocation-free.
    void FoldShape(int l, Quaternion ar, out Vector3 thigh, out Vector3 shin, out Vector3 meta, out Quaternion foot)
    {
        LegSpec s = sp.legs[l];
        Vector3 back = ar * Vector3.back, up0 = ar * Vector3.up;
        if (f.legFoldTail > 0f)
        {
            int tj = Mathf.Min(n - 1, s.attachJoint + 3);
            // (its rise and fall; sideways only when the tail swings toward this leg, a joint further back - where the feet
            // lie - so the tail pushes the leg aside instead of passing through the foot, and the legs stay mirror images
            // while it is straight)
            Vector3 right = ar * Vector3.right, tail = sim.Joints[tj] - sim.Joints[s.attachJoint];
            tail -= right * Vector3.Dot(tail, right);
            int fj = Mathf.Min(n - 1, s.attachJoint + 4);
            Vector3 toFeet = sim.Joints[fj] - sim.Joints[s.attachJoint];
            float sd = s.side >= 0 ? 1f : -1f, lat = Vector3.Dot(toFeet, right) * sd;
            if (lat > 0f && toFeet.sqrMagnitude > 1e-12f) tail += right * (sd * lat * tail.magnitude / toFeet.magnitude);
            if (tj > s.attachJoint && tail.sqrMagnitude > 1e-12f) back = SlerpDir(back, tail, f.legFoldTail);
        }
        Vector3 up = SurfaceMath.Unit(up0 - back * Vector3.Dot(up0, back), ar * Vector3.forward);
        Vector3 side = Vector3.Cross(back, up) * (s.side >= 0 ? 1f : -1f);   // (back x up = the hips' right)
        float a = f.legFoldThighDeg * Mathf.Deg2Rad, o = f.legFoldOutDeg * Mathf.Deg2Rad;
        thigh = SurfaceMath.Unit((back * Mathf.Cos(a) - up * Mathf.Sin(a)) * Mathf.Cos(o) + side * Mathf.Sin(o), back);
        Vector3 fu = SurfaceMath.Unit(up - thigh * Vector3.Dot(up, thigh), up);
        if (f.legFoldRollDeg != 0f)
        {
            // the fold's plane rolled about the thigh: the shin and the foot turned in toward the body (a thigh turned out
            // to clear the hip brings its lower leg back beside the tail)
            Vector3 sp2 = SurfaceMath.Unit(side - thigh * Vector3.Dot(side, thigh), side);
            float rr = f.legFoldRollDeg * Mathf.Deg2Rad;
            fu = SurfaceMath.Unit(fu * Mathf.Cos(rr) - sp2 * Mathf.Sin(rr), fu);
        }
        float kn = f.LegFoldKneeDeg * Mathf.Deg2Rad, hk = f.LegFoldHockDeg * Mathf.Deg2Rad, tc = f.legFoldToeDeg * Mathf.Deg2Rad;
        shin = SurfaceMath.Unit(-thigh * Mathf.Cos(kn) + fu * Mathf.Sin(kn), fu);
        Vector3 v = SurfaceMath.Unit(thigh - shin * Vector3.Dot(thigh, shin), back);
        meta = SurfaceMath.Unit(-shin * Mathf.Cos(hk) + v * Mathf.Sin(hk), back);
        Vector3 away = -SurfaceMath.Unit(shin - meta * Vector3.Dot(shin, meta), fu);
        Vector3 toes = SurfaceMath.Unit(meta * Mathf.Cos(tc) + away * Mathf.Sin(tc), meta);
        Vector3 top = SurfaceMath.Unit(-away * Mathf.Cos(tc) + meta * Mathf.Sin(tc), up);
        foot = Quaternion.LookRotation(toes, top);
    }

    // FlightSpec.legAirStance on a SectionSpine body (2026-10-30, the user: the tucked hind legs looked unnatural; the kit's
    // Hips_ThighGrowsOutOfTheBody: a long thigh swung back by the tuck put its knee 11 cm into the tail's base): the air leg
    // R (the tuck, the legs' swing) turned out toward the hip's side (about the axis square to the thigh and the side) by the least angle (bisection, at most
    // kAirSplayMaxDeg) that keeps the thigh, from its middle to the knee, outside the drawn body by its radius + kAirClear.
    // A thigh already clear is not touched. Stateless (from the pose), allocation-free.
    Quaternion AirLegClear(int l, Vector3 shoulder, Quaternion ar, Quaternion R, Vector3 th)
    {
        LegSpec s = sp.legs[l];
        Vector3 t = R * th;
        if (ThighClear(shoulder, t, s.upperRadius)) return R;
        // out: toward the hip's side (its right x the leg's side), about the axis square to the thigh and that side
        Vector3 axis = Vector3.Cross(t, ar * Vector3.right * (s.side >= 0 ? 1f : -1f));
        if (axis.sqrMagnitude < 1e-12f) return R;
        axis.Normalize();
        if (!ThighClear(shoulder, Quaternion.AngleAxis(kAirSplayMaxDeg, axis) * t, s.upperRadius))
            return Quaternion.AngleAxis(kAirSplayMaxDeg, axis) * R;
        float lo = 0f, hi = kAirSplayMaxDeg;
        for (int i = 0; i < kAirSplayIters; i++)
        {
            float mid = 0.5f * (lo + hi);
            if (ThighClear(shoulder, Quaternion.AngleAxis(mid, axis) * t, s.upperRadius)) hi = mid; else lo = mid;
        }
        return Quaternion.AngleAxis(hi, axis) * R;
    }

    // FlightSpec.legAirFold on a SectionSpine body: the folded leg's thigh (world, m at scale 1) kept out of the drawn body -
    // its surface at most kFoldSink inside (the hip's skirt blends it there) - by the least swing down about the hip's side
    // axis (toward hanging: the thigh leaves the hip downward; bisection, at most kFoldSwingMaxDeg), then, if that is not
    // enough, the least turn out (as AirLegClear). Never toward the tail or the body. Stateless, allocation-free.
    const float kFoldSink = 0f, kFoldSwingMaxDeg = 40f;
    Quaternion FoldClear(int l, Vector3 shoulder, Quaternion ar, Vector3 th)
    {
        LegSpec s = sp.legs[l];
        float r = s.upperRadius - kAirClear - kFoldSink;
        if (ThighClear(shoulder, th, r)) return Quaternion.identity;
        // down: about the hips' side axis, the thigh's back end swung toward straight down
        Vector3 down = Vector3.Cross(th, ar * Vector3.down);
        if (down.sqrMagnitude < 1e-12f) return Quaternion.identity;
        down.Normalize();
        Quaternion best = Quaternion.AngleAxis(kFoldSwingMaxDeg, down);
        if (ThighClear(shoulder, best * th, r))
        {
            float lo = 0f, hi = kFoldSwingMaxDeg;
            for (int i = 0; i < kAirSplayIters; i++)
            {
                float mid = 0.5f * (lo + hi);
                if (ThighClear(shoulder, Quaternion.AngleAxis(mid, down) * th, r)) hi = mid; else lo = mid;
            }
            return Quaternion.AngleAxis(hi, down);
        }
        // out: toward the hip's side, from the full swing down
        Vector3 t = best * th;
        Vector3 axis = Vector3.Cross(t, ar * Vector3.right * (s.side >= 0 ? 1f : -1f));
        if (axis.sqrMagnitude < 1e-12f) return best;
        axis.Normalize();
        float lo2 = 0f, hi2 = kAirSplayMaxDeg;
        if (!ThighClear(shoulder, Quaternion.AngleAxis(hi2, axis) * t, r)) return Quaternion.AngleAxis(hi2, axis) * best;
        for (int i = 0; i < kAirSplayIters; i++)
        {
            float mid = 0.5f * (lo2 + hi2);
            if (ThighClear(shoulder, Quaternion.AngleAxis(mid, axis) * t, r)) hi2 = mid; else lo2 = mid;
        }
        return Quaternion.AngleAxis(hi2, axis) * best;
    }

    // The thigh (world: from shoulder along thighWorld x scale, m at scale 1 in thighWorld) outside the drawn body by its
    // radius + kAirClear: just past the hip's ball (kAirRoot of the thigh, its flared root kAirRootFlare x the radius), at
    // its middle, three quarters and the knee.
    bool ThighClear(Vector3 shoulder, Vector3 thighWorld, float radius)
    {
        for (int k = 0; k < 4; k++)
        {
            float f = k == 0 ? kAirRoot : (k + 1) / 4f, r = k == 0 ? kAirRootFlare * radius : radius;
            Vector3 p = shoulder + thighWorld * (scale * f);
            if (airBody.SurfaceExcess(sim.Joints, sim.Rotations, scale, p, out _) < r + kAirClear) return false;
        }
        return true;
    }

    // FlightSpec.legTrail: the hind leg's air target from its hip socket - the trail along the tail line swung to the landing
    // reach by lw (0..1, smoothstepped) - as a direction and a distance (world)
    void TrailTarget(int l, Vector3 shoulder, Quaternion ar, float lw, out Vector3 dir, out float reach)
    {
        LegSpec s = sp.legs[l];
        float len = (s.upperLength + s.lowerLength) * scale;
        int tj = Mathf.Min(n - 1, s.attachJoint + 3);
        Vector3 tail = sim.Joints[tj] - sim.Joints[s.attachJoint];
        tail = tail.sqrMagnitude > 1e-10f ? tail.normalized : ar * Vector3.back;
        Vector3 trailDir = (tail + ar * new Vector3(f.LegTrailOut * s.side, -f.LegTrailDown, 0f)).normalized;
        Vector3 down = -Up(shoulder);
        Vector3 fh = Vector3.ProjectOnPlane(ar * Vector3.forward, down);
        fh = fh.sqrMagnitude > 1e-10f ? fh.normalized : Vector3.ProjectOnPlane(ar * Vector3.up, down).normalized;
        Vector3 rt = Vector3.Cross(-down, fh);
        float la = f.LegLandAngleDeg * Mathf.Deg2Rad;
        Vector3 landDir = (down * Mathf.Cos(la) + fh * Mathf.Sin(la) + rt * (s.side * f.LegLandSpread)).normalized;
        dir = SlerpDir(trailDir, landDir, lw);
        reach = Mathf.Lerp(f.LegTrailReach, f.LegLandReach, lw) * len;
    }

    // FlightSpec.legSwingHz: each hind foot a damped spring about its trail target, driven by that target's own acceleration
    // (the body's turns, pitch, the beat's heave, gusts: the foot lags them by its inertia, swings and settles), the offset
    // kept across the leg's line (a pendulum about the hip: the reach stays the trail's) and within legSwingMax of the leg's
    // length. Per sub-step, deterministic, no allocation; reset on the ground.
    void StepLegSwing(float dt)
    {
        float wn = 2f * Mathf.PI * f.legSwingHz / T, z = f.LegSwingDamping;
        for (int l = 0; l < sp.legs.Length; l++)
        {
            if (wingLeg[l]) continue;
            if (Mode == FlightMode.Ground) { legSwing[l] = legSwingV[l] = Vector3.zero; legSwingInit[l] = 0; continue; }
            LegSpec s = sp.legs[l];
            Quaternion ar = sim.Rotations[s.attachJoint];
            Vector3 so = s.shoulderOffset; so.x *= s.side;
            Vector3 shoulder = sim.Joints[s.attachJoint] + ar * (so * scale);
            TrailTarget(l, shoulder, ar, Smooth01(legReach), out Vector3 dir, out float reach);
            Vector3 p = shoulder + dir * reach;
            if (legSwingInit[l] < 2)
            {
                // two sub-steps to measure the target's velocity before it drives the spring (no kick at the launch)
                legRestV[l] = legSwingInit[l] == 0 ? Vector3.zero : (p - legRestP[l]) / dt;
                legRestP[l] = p; legSwingInit[l]++;
                continue;
            }
            Vector3 v = (p - legRestP[l]) / dt, acc = (v - legRestV[l]) / dt;
            legRestP[l] = p; legRestV[l] = v;
            Vector3 o = legSwing[l], ov = legSwingV[l];
            ov += (-wn * wn * o - 2f * z * wn * ov - acc * f.LegSwingGain) * dt;   // semi-implicit Euler
            ov -= dir * Vector3.Dot(ov, dir);
            o += ov * dt;
            o -= dir * Vector3.Dot(o, dir);
            float max = f.LegSwingMax * (s.upperLength + s.lowerLength) * scale, m = o.magnitude;
            if (m > max)
            {
                // at the limit: held there, the outward rate dropped
                o *= max / m;
                float out1 = Vector3.Dot(ov, o) / Mathf.Max(1e-12f, o.sqrMagnitude);
                if (out1 > 0f) ov -= o * out1;
            }
            legSwing[l] = o; legSwingV[l] = ov;
        }
    }

    // WingSpec.groundHandHeight: the held-up wrist from the walked contact - groundHandHeight up the foot's normal (the
    // girdle's up before a plant) and groundHandLeanDeg back from over the contact toward the shoulder, in the ground's
    // plane (world, m)
    Vector3 HandOffset(int w, int l, ref LegState ls)
    {
        WingSpec ws = sp.wings[w];
        Quaternion ar = sim.Rotations[sp.legs[l].attachJoint];
        Vector3 fu = ls.footNormal.sqrMagnitude > 0.5f ? ls.footNormal.normalized : ar * Vector3.up;
        Vector3 back = Vector3.ProjectOnPlane(ls.shoulder - ls.foot, fu);
        back = back.sqrMagnitude > 1e-12f ? back.normalized : Vector3.ProjectOnPlane(ar * Vector3.back, fu).normalized;
        float h = ws.groundHandHeight * scale;
        Vector3 o = fu * h + back * (h * Mathf.Tan(Mathf.Clamp(ws.groundHandLeanDeg, 0f, 80f) * Mathf.Deg2Rad));
        if (ws.groundHandOutward > 0f)
        {
            // inward = against the wing's outward side, in the ground's plane
            Vector3 inw = Vector3.ProjectOnPlane(ar * Vector3.right * -Wings.Side(w), fu);
            if (inw.sqrMagnitude > 1e-12f) o += inw.normalized * (ws.groundHandOutward * scale);
        }
        return o;
    }

    Vector3 Up(Vector3 p)
    {
        Vector3 u = upAt(p);
        return u.sqrMagnitude > 1e-12f ? u.normalized : Vector3.up;
    }

    static float Smooth01(float t)
    {
        t = Mathf.Clamp01(t);
        return t * t * (3f - 2f * t);
    }

    // Exact segment lengths from the girdle out both ways (the blend of two chains is not exact).
    // FlightSpec.touchdownTogether: the whole body from the frozen hovering pose onto the grounded body as it is now, the
    // girdle's position lerped and every segment's direction slerped out from it (exact lengths; a short deep trunk). A
    // blend of positions shortened the segments where the two bodies disagree and the re-lengthening folded them.
    void TogetherBlend(Vector3[] J, float g)
    {
        float seg = sp.spacing * scale;
        Vector3[] P = offset;   // scratch (the offsets are not used by this blend)
        P[girdle] = Vector3.Lerp(snapshot[girdle], J[girdle], g);
        for (int i = girdle + 1; i < n; i++)
            P[i] = P[i - 1] + SlerpDir(snapshot[i] - snapshot[i - 1], J[i] - J[i - 1], g) * SegAt(seg, i - 1);
        for (int i = girdle - 1; i >= 0; i--)
            P[i] = P[i + 1] + SlerpDir(snapshot[i] - snapshot[i + 1], J[i] - J[i + 1], g) * SegAt(seg, i);
        for (int i = 0; i < n; i++) { J[i] = P[i]; AirWeight[i] = 1f - g; }
    }

    static Vector3 SlerpDir(Vector3 a, Vector3 b, float t)
    {
        float la = a.magnitude, lb = b.magnitude;
        if (!(la > 1e-9f)) return lb > 1e-9f ? b / lb : Vector3.forward;
        if (!(lb > 1e-9f)) return a / la;
        return Vector3.Slerp(a / la, b / lb, t).normalized;
    }

    void Relength(Vector3[] J)
    {
        float seg = sp.spacing * scale;
        for (int i = girdle + 1; i < n; i++)
        {
            Vector3 d = J[i] - J[i - 1];
            float m = d.magnitude;
            J[i] = J[i - 1] + (m > 1e-9f ? d / m : -Model.Forward) * SegAt(seg, i - 1);
        }
        for (int i = girdle - 1; i >= 0; i--)
        {
            Vector3 d = J[i] - J[i + 1];
            float m = d.magnitude;
            J[i] = J[i + 1] + (m > 1e-9f ? d / m : Model.Forward) * SegAt(seg, i);
        }
    }

    // Launch frames: the chain's frame rule on the blended body, up between the ground's and the banked one.
    void UpFrames(Vector3[] J)
    {
        float w = AirWeight[girdle];
        Vector3 gUp = Up(J[girdle]);
        Vector3 u = Vector3.Slerp(gUp, Model.BankedUp, w);
        Chain.UpdateFrames(J, u);
        Chain.WriteRotations(sim.Rotations);
    }
}
