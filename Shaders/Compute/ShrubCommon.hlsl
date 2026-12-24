// Shrub wind + leaf shape, shared by Shaders/Compute/ShrubWind.compute, ShrubSystem.compute and Shaders/Shrub.shader
// (procedural shrub plan, Task 3; Scripts/Shrub/ShrubWindModel.cs is the CPU mirror of every function marked "mirror", keep them in step).
//
// Buffers (object space of the shrub, metres; std430):
//   ShrubSegment / ShrubLeafVolume / ShrubLeaf   the build (ShrubData.cs; layouts mirrored here)
//   ShrubSegState   48 B  per segment: the wind spring, a local rotation vector about the segment's pivot (in the rest
//                         frame of its parent) + its angular velocity
//   ShrubSegFrame   96 B  per segment, composed parents-first: q0 the frame at the pivot (= the parent's frame at the
//                         point it sprouts from), q1 the segment's own frame (q0 x its spring rotation), the moved pivot;
//                         and the same three last frame (MotionVectors). A point at t along the segment (rest position x)
//                         moves to pivot + nlerp(q0, q1, t) (x - restPivot): at t = 0 it is exactly the parent's surface
//                         there (forks stay closed), at t = 1 exactly the segment's end.
//   ShrubVolState   96 B  per leaf volume: the deformation spring (a rotation vector the volume's twigs take on in
//                         proportion to their distance from the attach point), the attach point's last position and
//                         velocity (its inertia: the outer leaves lag), this and last frame's wind (object space)
#ifndef MC_SHRUB_COMMON_INCLUDED
#define MC_SHRUB_COMMON_INCLUDED

struct ShrubSegment
{
    float4 pivotLength;  // xyz rest pivot, w length
    float4 axisRadius0;  // xyz unit axis, w r0
    float4 sideRadius1;  // xyz seam side, w r1
    float4 wind;         // x stiffness, y arc from the stool, z axis hash, w t on the parent
    int parent;
    int level;
    int chainDepth;
    int axisStart;
};

struct ShrubLeafVolume
{
    float4 centreRadius; // xyz rest centre, w max radius
    float4 radii;        // xyz radii (volume frame), w attach t
    float4 rotation;     // quaternion volume -> object
    float4 attachPoint;  // xyz rest attach point, w marker r
    int attachSegment;
    int firstLeaf;
    int leafCount;
    uint hash;
};

struct ShrubLeaf
{
    uint volumeRank;     // 0..15 volume, 16..31 thinning rank
    uint segmentT;       // 0..19 segment, 20..31 t (unorm12)
    float3 localPos;     // petiole base - volume attach point (rest)
    uint sizePetiole;    // f16 blade length | f16 petiole << 16
    uint tipOct;         // octahedral snorm16 x2, rest tip direction
    uint rollHash;       // 0..15 roll (unorm16 of 2 pi), 16..31 hash
};

struct ShrubSegState
{
    float4 rot;          // xyz rotation vector (rad), w unused
    float4 vel;          // xyz angular velocity (rad/s), w unused
    float4 extra;        // x volume index (-1: none), y distance from the volume's attach point / its radius, zw 0
};

struct ShrubSegFrame
{
    float4 q0, q1;       // quaternions (xyz, w), rest -> now
    float4 pivot;        // xyz moved pivot, w unused
    float4 q0Prev, q1Prev;
    float4 pivotPrev;
};

struct ShrubVolState
{
    float4 rot;          // xyz deformation rotation vector (rad)
    float4 vel;          // xyz its angular velocity
    float4 attach;       // xyz the attach point last step (object space), w 1 once initialised
    float4 attachVel;    // xyz its velocity (m/s)
    float4 wind;         // xyz wind at the volume (object space, m/s, x the renderer's wind scale), w gust 0..1
    float4 windPrev;     // last frame's
};

// ---- ShrubSystem records (shrub GPU system plan, Task 5; mirror: ShrubData.cs) -----------------------------------------
// Ids inside a variant's records stay variant-local; add the variant's first* to index the shared buffers.
struct ShrubVariant
{
    int firstSegment, segmentCount;
    int firstDepth, depthCount;      // depthCount = _DepthStart entries (chain depths + 1)
    int firstVolume, volumeCount;
    int firstLeaf, leafCount;
    int firstTube, tubeCount;
    float3 restCentre, restExtents;  // rest AABB (object space)
};

struct ShrubInstance
{
    float4 posScale;     // xyz stool (world), w uniform scale
    float4 rotation;     // quaternion object -> world
    uint variant;
    uint windSlot;       // 0xFFFFFFFF = rest pose
    uint hash;
    uint flags;          // bit 0 alive, bits 8-15 cut record + 1 (0 none; ShrubSystem cuts, GPU trees Task 7f)
};

// One berry or flower (bramble plan 2026-12-22 Task 3; mirror ShrubData.cs ShrubPart, CPU mirror ShrubWindModel.PartBase /
// PartCalyx / BerryCentre). The ShrubLeaf layout where the leaf cull reads it (volumeRank, segmentT, reachStalk =
// sizePetiole), so CSLeafCull culls a part buffer bound as _Leaves unchanged; drawn by Shrub.shader _SHRUB_PART.
struct ShrubPart
{
    uint volumeRank;     // 0..15 nearest volume (thinning), 16..31 thinning rank
    uint segmentT;       // 0..19 shoot segment, 20..31 t (unorm12)
    uint baseXY;         // f16 x | f16 y << 16: the stalk base's rest offset from the segment line point at t (on the
    uint baseZ;          // f16 z: shoot's bark centreline; moved by the segment's frame at t, like the bark)
    uint stalkOct;       // rest stalk direction, octahedral snorm16 x2 (object space)
    uint reachStalk;     // f16 reach beyond the stalk end (body + base offset) | f16 stalk length << 16
    uint kindRipeSize;   // 0..1 kind (0 berry, 1 flower), 8..15 ripeness unorm8, 16..31 f16 body radius
    uint rollHash;       // 0..15 spin about the stalk (unorm16 of 2 pi), 16..31 hash
};
#define SHRUB_PART_FLOWER 1u
#define SHRUB_BERRY_ELONGATION 1.2   // = ShrubPart.BerryElongation

// One bark strand (Task 6; mirror ShrubData.cs ShrubTube, CPU mirror ShrubTubeCpu.cs): <= 4 consecutive segments of an axis.
struct ShrubTube
{
    uint segs01, segs23;   // 16-bit segment ids (low half first), 0xFFFF unused
    uint nextPrev;         // 16-bit next segment after the strand | previous one << 16, 0xFFFF none
    uint sinkParentR;      // f16 sink | f16 parent radius at the sprout << 16
    uint flags;            // 0-2 level, 3 root, 4 straight, 5 collar, 6-8 count, 9 firstOfAxis, 10 endsAxis
    float maxRadius;       // reach around the moved centreline end points (object space, m)
    uint axisStart;        // the axis's first segment
    uint pad;              // unorm8 dry share of segment k in bits 8k..8k+7 (GPU trees Task 6; 0 without damage)
};

#define SHRUB_REST_POSE 0xFFFFFFFFu

// ---- cuts (GPU trees plan Task 7f; mirror ShrubDriven.cs ShrubCut) ----------------------------------------------------------
// A cut record = one packed range word per local segment (fix round 2, agreed with the consumer):
//   bits 0-11 from, 12-23 to (q 0..4094 = q / 4096, 4095 = 1: exact in float on both sides), 24-31 run (0 at the axis
//   start, +1 after every gap; filled by the consumer, read only by the _SHRUB_CUT bark: ShrubCutClip).
// Default (0, 1, run 0) = 0x00FFF000. Kept: t in [from, to) (to 1 keeps t = 1); hidden when from >= to. The instance names
// its record in flags bits 8-15 (record + 1, 0 none).
// Functions only: the buffers are declared where they are read (ShrubSystem.compute, Shrub.shader tree bark).
#define SHRUB_SLOT_RESET 1u    // _WindSlots word 1 bits (ShrubDrivenBook.SlotReset / SlotDriven)
#define SHRUB_SLOT_DRIVEN 2u
uint ShrubInstanceCut(ShrubInstance inst) { return (inst.flags >> 8) & 0xFFu; }
float ShrubCutQ(uint q) { return q >= 4095u ? 1.0 : (float)q * (1.0 / 4096.0); }
float2 ShrubCutDecode(uint packed) { return float2(ShrubCutQ(packed & 0xFFFu), ShrubCutQ((packed >> 12) & 0xFFFu)); }
uint ShrubCutRun(uint packed) { return packed >> 24; }
bool ShrubCutKeeps(float2 r, float t) { return r.x < r.y && t >= r.x && (t < r.y || r.y >= 1.0); }

// ---- wind model constants (mirror: Scripts/Shrub/ShrubWindModel.cs) ------------------------------------------------------------------
// Per branch level 0 stem, 1 branch, 2 twig, 3 volume leader, 4 volume side twig.
// Frequency rises and the bend per metre (compliance) rises up the hierarchy: stems barely move, twigs bounce.
static const float kShrubHz[5]    = { 0.90, 1.55, 2.45, 3.40, 4.20 };   // spring natural frequency (Hz), x 0.88..1.12 by hash
static const float kShrubZeta[5]  = { 0.20, 0.16, 0.13, 0.11, 0.11 };   // damping ratio (underdamped: gusts overshoot)
static const float kShrubCurv[5]  = { 0.12, 0.40, 0.80, 0.90, 1.10 };   // bend (rad per metre of segment) at full lean
static const float kShrubTrample[5] = { 0.05, 0.10, 0.18, 0.22, 0.22 }; // trample bend (rad per segment) at push 1
#define SHRUB_U0 9.0             // m/s: lean = 1 - exp(-U^2 / U0^2) (drag ~ U^2, saturating as the shrub reconfigures)
#define SHRUB_GUST_GAIN 0.7      // the lean x (1 + gain x gust)
#define SHRUB_TURB 0.35          // per-segment buffeting (two sines per segment, along and across the wind) x the lean amp
#define SHRUB_MAX_LOCAL 0.45     // rad: no segment's own rotation exceeds this (target and state)
#define SHRUB_MAX_VEL 25.0       // rad/s
#define SHRUB_STIFF_BEND 0.55    // the thickest segment bends (1 - 0.55) as much per metre as a thin one of its level
#define SHRUB_MAX_DT 0.05        // s: a longer frame is simulated as 0.05 s (a hitch never kicks the springs)
#define SHRUB_SUBSTEP_PHASE 0.35 // substeps: omega x h <= 0.35 rad (semi-implicit Euler is stable far below 2)
#define SHRUB_MAX_SUBSTEPS 8
// Leaf volume deformation (the user's idea: the cluster bends, lags and overshoots with distance from its attach point)
#define SHRUB_VOL_HZ 1.9
#define SHRUB_VOL_ZETA 0.13
#define SHRUB_VOL_BEND 0.30      // rad: the cluster's downwind bend at full lean
#define SHRUB_VOL_INERTIA 0.30   // x cross(c, -a) / |c|^2: the attach point's acceleration swings the cluster back
#define SHRUB_VOL_MAX_ACC 30.0   // m/s^2 clamp on that acceleration (frame-time noise)
#define SHRUB_VOL_MAX 0.45       // rad
#define SHRUB_DEFORM_SEG 0.45    // a volume twig segment takes on deformation x this x its distance factor
#define SHRUB_SWAY_PERIOD 256.0  // = GRASS_SWAY_PERIOD: _WindSwayTime wraps by it, frequencies snap to whole cycles

// ---- quaternions (xyz, w) -------------------------------------------------------------------------------------------
// precise throughout the position chain: with depth priming the Forward pass runs ZTest Equal against the
// DepthNormals prepass, so all five passes must rebuild every position bit for bit (Tools~/ShaderParity checks it).
float4 ShrubQMul(float4 a, float4 b)
{
    precise float4 q = float4(a.w * b.xyz + b.w * a.xyz + cross(a.xyz, b.xyz), a.w * b.w - dot(a.xyz, b.xyz));
    return q;
}

float3 ShrubQRotate(float4 q, float3 v)
{
    precise float3 t = 2.0 * cross(q.xyz, v);
    precise float3 r = v + q.w * t + cross(q.xyz, t);
    return r;
}

float4 ShrubQFromRotVec(float3 r)
{
    precise float a = length(r);
    if (a < 1e-7) return normalize(float4(0.5 * r, 1.0));
    precise float s = sin(0.5 * a), c = cos(0.5 * a);
    precise float4 q = float4(r * (s / a), c);
    return q;
}

float4 ShrubQNlerp(float4 a, float4 b, float t)
{
    if (dot(a, b) < 0.0) b = -b;
    precise float4 q = lerp(a, b, t);
    precise float l = length(q);
    precise float4 n = l > 1e-8 ? q / l : float4(0.0, 0.0, 0.0, 1.0);
    return n;
}

float ShrubSnapHz(float hz)
{
    return max(1.0, round(hz * SHRUB_SWAY_PERIOD)) / SHRUB_SWAY_PERIOD;
}

float ShrubHash01(uint h)
{
    h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
    return (float)(h >> 8) * (1.0 / 16777216.0);
}

float3 ShrubClampLen(float3 v, float m)
{
    float l = length(v);
    return l > m ? v * (m / l) : v;
}

bool ShrubFinite3(float3 v) { return all(abs(v) < 1e30) && all(v == v); }

// ---- the segment spring (mirror) ------------------------------------------------------------------------------------
float ShrubLean(float U) { return 1.0 - exp(-U * U / (SHRUB_U0 * SHRUB_U0)); }

float ShrubSegmentHz(int level, float hash) { return kShrubHz[clamp(level, 0, 4)] * (0.88 + 0.24 * hash); }

// The rotation vector the segment's spring pulls toward: the segment's axis bent toward the wind (rotation axis
// cross(axis, windDir), so a branch lying along the wind barely bends) by bend/m x length x lean x (1 + gust), plus a
// buffeting wobble along and across the wind at the segment's own frequency (the wind field's noise is too coarse to
// make neighbouring twigs move apart), plus the trample bend (already a rotation vector). windObj: object space, m/s.
// The species' wind response (bramble wind pass 2026-12-22; ShrubWindResponse): bendScale x the bend (its level's
// _ShrubWindBend), hzScale x the buffeting Hz (= the spring's), turbScale x the buffeting; all 1 = the shared constants.
float3 ShrubSegmentTarget(ShrubSegment s, float3 windObj, float gust, float time, float3 trample, float bendScale, float hzScale, float turbScale)
{
    int lv = clamp(s.level, 0, 4);
    float U = length(windObj);
    float3 dir = U > 1e-4 ? windObj / U : float3(0.0, 0.0, 0.0);
    float3 axis = s.axisRadius0.xyz;
    float amp = kShrubCurv[lv] * (1.0 - SHRUB_STIFF_BEND * saturate(s.wind.x)) * s.pivotLength.w
              * ShrubLean(U) * (1.0 + SHRUB_GUST_GAIN * saturate(gust)) * bendScale;
    float3 e1 = cross(axis, dir);                  // |e1| = sin(axis, wind)
    float3 e2 = cross(axis, e1);                   // across: tilts the axis sideways to the wind
    float hz = ShrubSegmentHz(lv, s.wind.z) * hzScale;
    float ph = 6.2831853 * s.wind.z;
    float f1 = ShrubSnapHz(0.83 * hz), f2 = ShrubSnapHz(1.27 * hz);
    float b1 = sin(6.2831853 * f1 * time + ph);
    float b2 = sin(6.2831853 * f2 * time + 2.7 * ph + 1.3);
    float turb = SHRUB_TURB * turbScale;
    float3 target = e1 * (amp * (1.0 + turb * b1)) + e2 * (amp * turb * 0.8 * b2) + trample;
    return ShrubClampLen(target, SHRUB_MAX_LOCAL);
}

// The species' per-level wind response scale from its uniform (each compute declares _ShrubWindBend / Hz / Turb; sent
// as value - 1, so an unset uniform is the identity, the hazel): levels 0, 1, 2, 3+ in x, y, z, w.
float ShrubRespLevel(float4 m1, int level)
{
    return 1.0 + (level <= 0 ? m1.x : level == 1 ? m1.y : level == 2 ? m1.z : m1.w);
}

// Damped spring toward target (semi-implicit Euler, substepped so omega h <= SHRUB_SUBSTEP_PHASE). Never NaN: a non-
// finite state restarts at rest.
void ShrubSpringStep(inout float3 rot, inout float3 vel, float3 target, float hz, float zeta, float dt, float maxAngle)
{
    dt = clamp(dt, 0.0, SHRUB_MAX_DT);
    float w = 6.2831853 * max(hz, 0.01);
    float k = w * w, c = 2.0 * zeta * w;
    int n = (int)clamp(ceil(dt * w / SHRUB_SUBSTEP_PHASE), 1.0, (float)SHRUB_MAX_SUBSTEPS);
    float h = dt / n;
    for (int i = 0; i < SHRUB_MAX_SUBSTEPS; i++)
    {
        if (i >= n) break;
        vel += h * (-k * (rot - target) - c * vel);
        vel = ShrubClampLen(vel, SHRUB_MAX_VEL);
        rot += h * vel;
        float ra = length(rot);
        if (ra > maxAngle)
        {
            // at the clamp: drop the velocity's outward part (it would keep pushing into the limit and ring there)
            float3 rd = rot / ra;
            rot = rd * maxAngle;
            vel -= rd * max(dot(vel, rd), 0.0);
        }
    }
    if (!ShrubFinite3(rot) || !ShrubFinite3(vel)) { rot = 0.0; vel = 0.0; }
}

// The volume deformation spring: toward the cluster bent downwind (about cross(attach -> centre, wind)), driven by the
// attach point's acceleration (inertia: a twig that whips forward leaves its leaves behind, then they overshoot).
// c = centre - attach (rest, object space), acc = the attach point's acceleration (object space).
void ShrubVolumeStep(inout float3 rot, inout float3 vel, float3 c, float3 windObj, float gust, float3 acc, float dt)
{
    float U = length(windObj);
    float3 dir = U > 1e-4 ? windObj / U : float3(0.0, 0.0, 0.0);
    float cl = length(c);
    float3 cd = cl > 1e-5 ? c / cl : float3(0.0, 1.0, 0.0);
    float3 target = cross(cd, dir) * (SHRUB_VOL_BEND * ShrubLean(U) * (1.0 + SHRUB_GUST_GAIN * saturate(gust)));
    acc = ShrubClampLen(acc, SHRUB_VOL_MAX_ACC);
    // an angular acceleration: the same as moving the spring's rest point by it / k for this step
    float w = 6.2831853 * SHRUB_VOL_HZ;
    float3 torque = SHRUB_VOL_INERTIA * cross(c, -acc) / max(cl * cl, 1e-4);
    float3 t2 = ShrubClampLen(target + torque / (w * w), SHRUB_VOL_MAX);
    ShrubSpringStep(rot, vel, t2, SHRUB_VOL_HZ, SHRUB_VOL_ZETA, dt, SHRUB_VOL_MAX);
}

// The local rotation a segment composes onto its parent's frame: its spring + its volume's deformation scaled by its
// distance from the attach point (outer twigs take more, so the cluster bends and the outer leaves swing farthest).
float3 ShrubLocalRotation(float3 springRot, float3 volRot, float distFactor)
{
    return springRot + volRot * (SHRUB_DEFORM_SEG * distFactor);
}

// ---- composed positions (mirror) ------------------------------------------------------------------------------------
// The moved position of rest point x on segment s at t (bark vertices, leaf petiole bases, the twig line).
float3 ShrubMovePoint(float4 q0, float4 q1, float3 pivot, ShrubSegment s, float t, float3 x)
{
    precise float3 p = pivot + ShrubQRotate(ShrubQNlerp(q0, q1, saturate(t)), x - s.pivotLength.xyz);
    return p;
}

float4 ShrubFrameAt(float4 q0, float4 q1, float t) { return ShrubQNlerp(q0, q1, saturate(t)); }

// ---- ground-aware tips (bramble plan 2026-12-22 Task 2; mirror ShrubGround.Grid + ShrubWindModel.GroundLift) ----------
// The instance's ground in OBJECT space: 4 x 4 heights over the variant's footprint, the tensor-product cubic through
// the 16 nodes (Lagrange weights; u, v clamped to the rect). rect = (x0, z0, 1 / dx, 1 / dz), r0..r3 the rows (z).
// Compute-only (CSStep of ShrubWind.compute and ShrubSystem.compute); Shrub.shader never calls it.
struct ShrubGroundGrid
{
    float4 rect;
    float4 r0, r1, r2, r3;
};

// Lagrange basis of the nodes 0..3 at u (exact for cubics)
float4 ShrubGroundWeights(float u)
{
    float a = u, b = u - 1.0, c = u - 2.0, d = u - 3.0;
    return float4(-b * c * d / 6.0, a * c * d * 0.5, -a * b * d * 0.5, a * b * c / 6.0);
}

float ShrubGroundAt(ShrubGroundGrid g, float2 xz)
{
    float u = clamp((xz.x - g.rect.x) * g.rect.z, 0.0, 3.0), v = clamp((xz.y - g.rect.y) * g.rect.w, 0.0, 3.0);
    float4 wu = ShrubGroundWeights(u);
    float4 wv = ShrubGroundWeights(v);
    return wv.x * dot(g.r0, wu) + wv.y * dot(g.r1, wu) + wv.z * dot(g.r2, wu) + wv.w * dot(g.r3, wu);
}

// After the compose: a segment whose drawn centreline would dip below its floor is turned up about its moved pivot, in
// the vertical plane through its moved end (axis cross(dir, up)), by the smallest angle that puts it back on the floor
// (bisection, then the secant in the last bracket: continuous in the pose). Three samples:
//   mid  t = 0.5 of the drawn arc nlerp(q0, q1, t) (it sags ~L x angle / 4 below the pivot -> end chord),
//   end  t = 1,
//   look the end continued half a length along the end frame (end + q1 axis L / 2): the direction the NEXT segment
//        starts in. Without it a parent could end on the floor heading into it, and its child (whose arc leaves its pivot
//        along that direction) could only clear the floor by hooking straight up.
// Each sample's floor = ground + lift, or its REST height above the ground - 2 mm where that is lower (smooth; the rest
// pose never clamps; a tip heading into the ground at rest keeps that heading). Children compose on the lifted frame
// (parents first); the frame's Prev is the lifted one of last step (motion vectors). Kinematic only: the springs are not
// touched, so it cannot ring. The turn is capped at SHRUB_GROUND_MAX_TURN: a segment that cannot clear its floor within
// it takes the capped turn (saturates continuously; never snaps back to unclamped). The three floors' lifts are fixed per
// segment and instance (ShrubGroundRestLifts, computed once at a reset and kept in the spring state's spare w / z
// slots). Callers skip the call when lift <= 0 (the hazel).
#define SHRUB_GROUND_MAX_TURN 1.0   // rad
#define SHRUB_GROUND_REST_MARGIN 0.002
float ShrubGroundGap(float4 q0, float4 q1, float3 pivot, ShrubSegment s, ShrubGroundGrid g, float3 lifts)
{
    float3 rel = s.axisRadius0.xyz * s.pivotLength.w;
    float3 pm = ShrubMovePoint(q0, q1, pivot, s, 0.5, s.pivotLength.xyz + 0.5 * rel);
    float3 dir = ShrubQRotate(q1, rel);
    float3 pe = pivot + dir;
    float3 pl = pe + 0.5 * dir;
    return min(min(pm.y - (ShrubGroundAt(g, pm.xz) + lifts.x), pe.y - (ShrubGroundAt(g, pe.xz) + lifts.y)),
               pl.y - (ShrubGroundAt(g, pl.xz) + lifts.z));
}

// The floors' lifts of the three samples (mid, end, look-ahead): lift, or the sample's rest gap - margin where lower.
float3 ShrubGroundRestLifts(ShrubSegment s, ShrubGroundGrid g, float lift)
{
    float3 rel = s.axisRadius0.xyz * s.pivotLength.w;
    float3 rm = s.pivotLength.xyz + 0.5 * rel, re = s.pivotLength.xyz + rel, rl = re + 0.5 * rel;
    return min(lift, float3(rm.y - ShrubGroundAt(g, rm.xz), re.y - ShrubGroundAt(g, re.xz), rl.y - ShrubGroundAt(g, rl.xz)) - SHRUB_GROUND_REST_MARGIN);
}

float4 ShrubGroundLiftQ1(float4 q0, float4 q1, float3 pivot, ShrubSegment s, ShrubGroundGrid g, float3 lifts)
{
    float3 rel = s.axisRadius0.xyz * s.pivotLength.w;
    float fa = ShrubGroundGap(q0, q1, pivot, s, g, lifts);
    if (fa >= 0.0) return q1;
    float3 d = ShrubQRotate(q1, rel);
    float L = length(d);
    if (L < 1e-6) return q1;
    float3 dn = d / L;
    float3 k = cross(dn, float3(0.0, 1.0, 0.0));
    float kl = length(k);
    k = kl > 1e-4 ? k / kl : normalize(cross(dn, float3(1.0, 0.0, 0.0)));
    float a = 0.0, b = min(acos(clamp(dn.y, -1.0, 1.0)), SHRUB_GROUND_MAX_TURN);
    float4 qb = ShrubQMul(ShrubQFromRotVec(k * b), q1);
    float fb = ShrubGroundGap(q0, qb, pivot, s, g, lifts);
    if (fb <= 0.0) return qb;   // not clear within the cap: the capped turn (continuous with the solved one)
    for (int it = 0; it < 10; it++)
    {
        float m = 0.5 * (a + b);
        float fm = ShrubGroundGap(q0, ShrubQMul(ShrubQFromRotVec(k * m), q1), pivot, s, g, lifts);
        if (fm >= 0.0) { b = m; fb = fm; } else { a = m; fa = fm; }
    }
    float th = a + (b - a) * (-fa / max(fb - fa, 1e-12));
    return ShrubQMul(ShrubQFromRotVec(k * th), q1);
}

// ShrubSystem instances: object -> world = position + rotation x (scale x p) (instances never move: prev = now).
float3 ShrubInstancePoint(ShrubInstance inst, float3 p)
{
    precise float3 w = inst.posScale.xyz + ShrubQRotate(inst.rotation, p * inst.posScale.w);
    return w;
}
float3 ShrubInstanceDir(ShrubInstance inst, float3 d) { return ShrubQRotate(inst.rotation, d); }
float3 ShrubInstanceToObject(ShrubInstance inst, float3 w)
{
    return ShrubQRotate(float4(-inst.rotation.xyz, inst.rotation.w), w - inst.posScale.xyz) / max(inst.posScale.w, 1e-6);
}
float3 ShrubInstanceToObjectDir(ShrubInstance inst, float3 d) { return ShrubQRotate(float4(-inst.rotation.xyz, inst.rotation.w), d); }

// ---- bark tubes (Task 6; mirror: ShrubTubeCpu.cs and ShrubBuild.RingRadius / Hermite / Hash / ValueNoise) -------------
#define SHRUB_TUBE_NONE 0xFFFFu
#define SHRUB_TUBE_ROOT (1u << 3)
#define SHRUB_TUBE_STRAIGHT (1u << 4)
#define SHRUB_TUBE_COLLAR (1u << 5)
#define SHRUB_TUBE_FIRST (1u << 9)
#define SHRUB_TUBE_ENDS (1u << 10)

uint ShrubTubeSegment(ShrubTube tb, uint k)
{
    uint w = k < 2u ? tb.segs01 : tb.segs23;
    return (k & 1u) == 0u ? (w & 0xFFFFu) : (w >> 16);
}

// = ShrubTubeCpu.PartHash (the bin pick's per-part dither)
uint ShrubTubePartHash(uint instanceHash, uint tube) { return tube * 0x9E3779B9u + instanceHash; }

// = ShrubBuild.Hash / Hash01 (bit-compatible integer hash: the lumps land where the mesh bark has them)
uint ShrubBuildHash(uint a, uint b)
{
    uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u) * 0x85EBCA77u;
    h ^= h >> 15; h *= 0x2C1B3C6Du;
    h ^= h >> 12; h *= 0x297A2D39u;
    h ^= h >> 15;
    return h;
}
float ShrubBuildHash01(uint h) { return (float)(h >> 8) * (1.0 / 16777216.0); }

// = ShrubBuild.ValueNoise, + its derivative
float ShrubTubeValueNoise(float x, out float dndx)
{
    precise float fl = floor(x);
    precise float f = x - fl;
    int i = (int)fl;
    float a = ShrubBuildHash01(ShrubBuildHash((uint)i, 0x10A0u)), b = ShrubBuildHash01(ShrubBuildHash((uint)(i + 1), 0x10A0u));
    precise float sm = f * f * (3.0 - 2.0 * f);
    dndx = (b - a) * 6.0 * f * (1.0 - f);
    precise float n = a + (b - a) * sm;
    return n;
}

// = ShrubBuild.RingRadius (taper, collar / root flare, the parent clamp, lumps), + dr/ds along the axis for the normal
// (analytic: the mesh takes a central difference). bark0 = (lumpAmplitude, lumpLength, ovality, collar), bark1 =
// (collarLength, rootFlare, minRadius, 0): the species' build constants (ShrubSystem, per system). dBase = d baseR / ds.
float ShrubTubeRadius(float baseR, float dBase, float distFromPivot, float flare, float ownR, float parentR, bool isRoot,
                      float alongM, float axisHash, float4 bark0, float4 bark1, out float slope)
{
    precise float d = max(0.0, distFromPivot);
    precise float L = max(1e-4, bark1.x * ownR);
    precise float ex = exp(-d / L);
    precise float f = 1.0 + flare * ex;
    precise float r = baseR * f;
    float dr = dBase * f + (distFromPivot > 0.0 ? -baseR * flare * ex / L : 0.0);
    if (!isRoot && parentR > 0.0)
    {
        precise float cap = max(baseR, 0.75 * parentR);
        if (r > cap) dr = baseR >= 0.75 * parentR ? dBase : 0.0;
        r = min(r, cap);
    }
    float ll = max(1e-3, bark0.y);
    float dn;
    precise float n = ShrubTubeValueNoise(alongM / ll + axisHash * 97.31, dn);
    precise float lump = 1.0 + bark0.x * (2.0 * n - 1.0);
    precise float rr = r * lump;
    slope = rr > bark1.z ? clamp(dr * lump + r * bark0.x * 2.0 * dn / ll, -2.0, 2.0) : 0.0;
    precise float o = max(bark1.z, rr);
    return o;
}

float3 ShrubTubeNorm(float3 v, float3 fallback)
{
    precise float l2 = dot(v, v);
    precise float3 n = l2 > 1e-8 ? v / sqrt(l2) : fallback;
    return n;
}

// = ShrubBuild.Hermite
void ShrubTubeHermite(float3 p0, float3 p1, float3 m0, float3 m1, float t, out float3 p, out float3 dv)
{
    precise float t2 = t * t, t3 = t2 * t;
    precise float3 pp = (2.0 * t3 - 3.0 * t2 + 1.0) * p0 + (t3 - 2.0 * t2 + t) * m0 + (-2.0 * t3 + 3.0 * t2) * p1 + (t3 - t2) * m1;
    precise float3 dd = (6.0 * t2 - 6.0 * t) * p0 + (3.0 * t2 - 4.0 * t + 1.0) * m0 + (-6.0 * t2 + 6.0 * t) * p1 + (3.0 * t2 - 2.0 * t) * m1;
    p = pp; dv = dd;
}

// = ShrubTubeCpu.Centre: rest centre and unit tangent at t (SweepAxis's Hermite, node tangent = the normalised mean of the
// adjacent axes; straight axes: the segment line). t >= 1 reads only the segment and axNext: both strands at a joint
// rebuild the same bits.
void ShrubTubeCentre(ShrubSegment g, float3 axPrev, float3 axNext, bool straight, float t, out float3 c, out float3 T)
{
    precise float3 a = g.pivotLength.xyz;
    precise float3 ax = g.axisRadius0.xyz;
    precise float len = g.pivotLength.w;
    precise float3 b = a + ax * len;
    bool isLine = straight || len < 1e-6;
    if (t >= 1.0)
    {
        c = b;
        T = isLine ? ax : ShrubTubeNorm(ax + axNext, ax);
    }
    else if (isLine)
    {
        precise float3 cl = a + (b - a) * t;
        c = cl;
        T = ax;
    }
    else
    {
        precise float3 m0 = ShrubTubeNorm(axPrev + ax, ax) * len;
        precise float3 m1 = ShrubTubeNorm(ax + axNext, ax) * len;
        float3 dv;
        ShrubTubeHermite(a, b, m0, m1, t, c, dv);
        T = ShrubTubeNorm(dv, ax);
    }
}

// = ShrubTubeCpu.Seam: the recorded seam side projected onto the ring plane
float3 ShrubTubeSeam(float3 side, float3 T)
{
    precise float3 u = side - T * dot(side, T);
    if (dot(u, u) < 1e-10) u = float3(1.0, 0.0, 0.0) - T * T.x;
    if (dot(u, u) < 1e-10) u = float3(0.0, 0.0, 1.0) - T * T.z;
    precise float3 n = ShrubTubeNorm(u, float3(1.0, 0.0, 0.0));
    return n;
}

// ---- leaf thinning with distance (per volume; the cull kernel and the vertex shader agree) --------------------------
// thin: x start (m), y end (m), z LOD distance (m), w keep fraction at the end
float ShrubKeepFraction(float d, float4 thin)
{
    return lerp(1.0, thin.w, smoothstep(thin.x, max(thin.y, thin.x + 1e-3), d));
}

// ---- leaf record decode ---------------------------------------------------------------------------------------------
float3 ShrubOctDecode(uint p)
{
    int2 s = int2((int)(p << 16) >> 16, (int)p >> 16);
    float2 e = max(float2(s) / 32767.0, -1.0);
    float3 v = float3(e.x, e.y, 1.0 - abs(e.x) - abs(e.y));
    if (v.z < 0.0) v.xy = (1.0 - abs(v.yx)) * float2(v.x >= 0.0 ? 1.0 : -1.0, v.y >= 0.0 ? 1.0 : -1.0);
    return normalize(v);
}

// ShrubPack.DecodeNormal: N = Y cos r + X sin r in the roll frame of the tip.
float3 ShrubLeafNormal(float3 tip, float roll)
{
    float3 r = abs(tip.y) < 0.999 ? float3(0.0, 1.0, 0.0) : float3(0.0, 0.0, 1.0);
    float3 x = normalize(cross(r, tip));
    float3 y = cross(tip, x);
    float s, c;
    sincos(roll, s, c);
    return y * c + x * s;
}

// ---- the blade outline (normalised by blade length: x across, y along, 0 = blade base, 1 = tip) ---------------------
// Hazel: broadly ovate, widest ~0.55 up, cordate base (two lobes beside the petiole), short acuminate tip, doubly
// serrate. The vertex rows' half-widths (kShrubLeafRowW) were fitted offline so the strip always contains this outline.
float ShrubSmin(float a, float b, float k)
{
    float m = min(a, b);
    return m - k * log(exp((m - a) / k) + exp((m - b) / k));   // <= min(a, b): the strip still contains the outline
}

float ShrubBladeHalfWidth(float y)
{
    float yy = saturate(y);
    float g = sqrt(yy + 0.06) * pow(max(1.0 - yy, 0.0), 0.369) * (0.5 / 0.582);   // max 0.5 at y = 0.55
    g *= 1.0 - 0.3 * smoothstep(0.7, 0.97, yy);
    return max(ShrubSmin(g, 1.5 * (1.0 - yy), 0.03), 0.0);
}

// Signed coverage (> 0 inside) of the leaf at (x, y). widthRatio = full width / length; petiole = its length / blade
// length; teeth = major teeth per edge; toothFade 0..1 (pixel footprint); hash picks damage.
float ShrubLeafCoverage(float2 p, float widthRatio, float petiole, float teeth, float toothFade, float damage, uint hash)
{
    float ax = abs(p.x);
    float R = widthRatio;
    // petiole: a thin stalk up to the blade base
    float pet = (p.y < 0.02 && p.y > -petiole) ? 0.014 - ax : -1.0;
    // cordate lobes behind the blade base
    float yl = min(0.045, 0.45 * petiole);
    float lobe = -1.0;
    if (p.y < 0.0 && p.y > -yl)
    {
        float u = -p.y / yl;
        float g0 = R * 0.2104;   // = ShrubBladeHalfWidth(0) (a literal: fxc warns folding it)
        lobe = min(g0 * (1.0 - 0.4 * u * u) - ax, ax - g0 * 0.6 * sqrt(u));
    }
    // blade with double serration pointing to the tip (a slow rise, then a sharp drop)
    float blade = -1.0;
    if (p.y >= 0.0 && p.y <= 1.0)
    {
        float yy = p.y;
        float depth = 0.018 * smoothstep(0.03, 0.12, yy) * (1.0 - smoothstep(0.82, 0.97, yy)) * toothFade;
        float q = yy * teeth / 0.94;
        float t1 = pow(1.0 - frac(q), 1.6);
        float t2 = pow(1.0 - frac(2.0 * q + 0.37), 1.6);
        float hw = R * ShrubBladeHalfWidth(yy) - depth * (0.75 * t1 + 0.35 * t2);
        blade = hw - ax;
    }
    float cov = max(pet, max(lobe, blade));
    // damage by hash: insect holes and a bitten edge
    float h1 = ShrubHash01(hash * 3u + 11u), h2 = ShrubHash01(hash * 7u + 5u), h3 = ShrubHash01(hash * 13u + 1u);
    if (h1 < damage)
    {
        float2 c1 = float2((h2 - 0.5) * 0.45 * R, 0.25 + 0.5 * h3);
        float r1 = 0.025 + 0.04 * h2;
        cov = min(cov, length(p - c1) - r1);
        if (h3 > 0.45)
        {
            float yb = 0.3 + 0.5 * h2;
            float2 cb = float2((h3 > 0.72 ? 1.0 : -1.0) * R * ShrubBladeHalfWidth(yb), yb);
            cov = min(cov, length(p - cb) - (0.05 + 0.07 * h1 / max(damage, 1e-3)));
        }
        if (h2 > 0.6)
        {
            float2 c2 = float2((h3 - 0.5) * 0.35 * R, 0.55 + 0.3 * h1 / max(damage, 1e-3));
            cov = min(cov, length(p - c2) - 0.6 * r1);
        }
    }
    return cov;
}

// Height of the blade surface along its normal (units of blade length): the midrib fold (edges up), a cup, and the
// arch (the tip curls down). Its gradient gives the per-pixel normal.
float3 ShrubLeafShape(float2 p, float fold, float cup, float arch)
{
    float sx = p.x / sqrt(p.x * p.x + 0.0004);            // smooth |x|' over 2 % of the length (the crease)
    float ax = sqrt(p.x * p.x + 0.0004) - 0.02;
    float y = saturate(p.y);
    float cupW = 1.0 - 0.5 * y;
    float z = fold * ax + cup * 4.0 * p.x * p.x * cupW - arch * y * y;
    float dzdx = fold * sx + cup * 8.0 * p.x * cupW;
    float dzdy = (p.y > 0.0 && p.y < 1.0) ? (-cup * 2.0 * p.x * p.x - 2.0 * arch * y) : 0.0;
    return float3(z, dzdx, dzdy);
}

// ---- Task 7h (GPU trees plan): SpeedTree Modeler 10's leaf lighting methods, tree leaves / cards only (Shrub.shader
// _SHRUB_TREELEAF and ShrubSystem.compute CSLeafCullTree; nothing else calls these, so no other variant changes).
// Crown normal (global lighting / Parent Puffiness: "line up with the vector that goes from the anchor through the
// vertex"): the mass normal blends by cn.x toward the direction from the volume's centre (ShrubData.VolumeLobes: the
// crown lobe's or the crown box's; cn.z moves it toward the pad's attach point on its branch) to the leaf's REST point,
// turned by the pad's wind rotation qm (the frame the old mass normal is turned by). lobe.w 0 or cn.x 0: unchanged.
float3 ShrubCrownBlendN(float3 volN, float3 restP, float4 lobe, float3 attach, float4 qm, float4 cn)
{
    if (cn.x <= 0.0 || lobe.w < 0.5) return volN;
    float3 d = restP - lerp(lobe.xyz, attach, cn.z);
    d = dot(d, d) > 1e-10 ? normalize(d) : float3(0.0, 1.0, 0.0);
    return normalize(lerp(volN, ShrubQRotate(qm, d), cn.x) + 1e-6);
}
// Puffiness (Anchor Shift > Puffiness: "sphere-izes the normals around the center of the mesh"): r = the corner's offset
// from the card's / leaf's own centre in half-sizes (|r| ~1 at an edge), puff = cn.y.
float3 ShrubPuffN(float3 n, float3 r, float puff) { return puff > 0.0 ? normalize(n + r * puff) : n; }
// The leafy-twig card's outline (_ShrubCrown.w 1): the near rows' half-width share (y 0 base .. 1 tip; 1 = the full
// frond width). = gen_twig_atlas.py OUTLINE (the atlas is cut to it).
float ShrubTwigOutline(float y) { return 0.3 + 0.7 * pow(saturate(sin(3.14159265 * saturate(y))), 0.6); }

#endif
