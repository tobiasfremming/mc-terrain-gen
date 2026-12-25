#ifndef SHRUB_SNOW_DROOP_INCLUDED
#define SHRUB_SNOW_DROOP_INCLUDED
// Snow droop, HLSL twin of Scripts/Shrub/ShrubSnowDroop.cs (GPU trees plan Task 7k; agreed with the weather / wood
// session). Keep both twins identical: same constants, same rules (relative to parent, restDir before droop, soft hang
// limit). Pure; springing is the caller's job. Units: kg/m2, 0..1, metres, radians.

#define SNOW_DROOP_K            1.5e-6
#define SNOW_DROOP_FLOOR_RADIUS 0.035
#define SNOW_DROOP_MAX_ANGLE    1.2
#define SNOW_DROOP_HANG_LIMIT   1.22
#define SNOW_DROOP_HANG_KNEE    0.35

float ShrubSnowDroopAngle(float loadKgPerM2, float bends, float radiusM, float lengthM, uint level, float3 restDir)
{
    if (level == 0u) return 0.0;
    float load = max(0.0, loadKgPerM2), b = saturate(bends), len = max(0.0, lengthM);
    float r = max(0.0, radiusM), f = SNOW_DROOP_FLOOR_RADIUS;
    float m = dot(restDir, restDir);
    if (m < 1e-12) return 0.0;
    float y = restDir.y * rsqrt(m);
    float flat = sqrt(max(0.0, 1.0 - y * y));
    float a = SNOW_DROOP_K * load * b * len * flat / (r * r * r + f * f * f);
    return min(SNOW_DROOP_MAX_ANGLE, a);
}

// Twin of ShrubSnowDroop.Hang: e - angle, eased by tanh into -SNOW_DROOP_HANG_LIMIT over the last SNOW_DROOP_HANG_KNEE.
float ShrubSnowDroopHang(float e, float angle)
{
    float e2raw = e - angle;
    float a0 = min(e, -(SNOW_DROOP_HANG_LIMIT - SNOW_DROOP_HANG_KNEE));
    float room = SNOW_DROOP_HANG_LIMIT + a0;
    if (room <= 1e-4) return e;
    if (e2raw >= a0) return e2raw;
    float x = min((a0 - e2raw) / room, 10.0);
    float t = exp(-2.0 * x);
    return a0 - room * ((1.0 - t) / (1.0 + t));
}

float3 ShrubSnowDroopTurn(float3 dirAfterParent, float3 restDir, float angle)
{
    float m = dot(dirAfterParent, dirAfterParent);
    if (m < 1e-12) return dirAfterParent;
    float3 d = dirAfterParent * rsqrt(m);
    float2 h = d.xz;
    if (dot(h, h) < 1e-10) h = restDir.xz;
    if (dot(h, h) < 1e-10 || angle <= 0.0) return d;
    h = normalize(h);
    float e = asin(clamp(d.y, -1.0, 1.0));
    float e2 = ShrubSnowDroopHang(e, angle);
    float c = cos(e2), s = sin(e2);
    return float3(h.x * c, s, h.y * c);
}

// ---- ShrubSystem's use (Task 7k part 1; NOT part of the frozen pair above: built from it, twin ShrubSnowDroop.Local) ----
// The load a segment reads (instance record _ShrubSnow = (kg/m2 or < 0 for the global _TreeSnow, 1 = the pose carries
// the load), the global, the segment frame's pivotPrev.w): the pose's per-limb load while the flag is on (ShrubSystem
// sets it only for driven instances and pieces), else the instance's, else the global.
float ShrubSnowLoadOf(float2 rec, float treeSnow, float poseLoad)
{
    float l = rec.y > 0.5 ? poseLoad : (rec.x < 0.0 ? treeSnow : rec.x);
    return max(0.0, l);
}

float3 ShrubSnowQRot(float4 q, float3 v)
{
    float3 t = 2.0 * cross(q.xyz, v);
    return v + q.w * t + cross(q.xyz, t);
}

// The droop of one segment as a rotation vector in its rest frame (where the wind spring's state lives; q1 = q0 x
// rotation): dirAfterParent = its rest axis carried by q0 (its sprout frame = the parent's frame there: the parent's
// droop, and its wind), turned down by ShrubSnowDroopTurn; the rotation is the shortest one dirAfterParent -> result
// (WoodSnow.Hang's "over"), taken back through conj(instRot x q0). The vertical is world +y: instRot (object -> world)
// and scale (metres) are the instance's. 0 when the angle is 0 (the trunk, a vertical axis, no load).
float3 ShrubSnowDroopLocal(float load, float bends, float scale, float4 instRot, float4 q0, float3 axisObj, float r0,
                           float len, uint level)
{
    float3 restW = ShrubSnowQRot(instRot, axisObj);
    float a = ShrubSnowDroopAngle(load, bends, r0 * scale, len * scale, level, restW);
    if (a <= 0.0) return 0.0;
    float3 nowW = ShrubSnowQRot(instRot, ShrubSnowQRot(q0, axisObj));
    float m = dot(nowW, nowW);
    if (m < 1e-12) return 0.0;
    nowW *= rsqrt(m);
    float3 to = ShrubSnowDroopTurn(nowW, restW, a);
    float3 over = cross(nowW, to);
    float s = length(over);
    if (s < 1e-6) return 0.0;
    over *= atan2(s, dot(nowW, to)) / s;
    float3 o = ShrubSnowQRot(float4(-instRot.xyz, instRot.w), over);
    return ShrubSnowQRot(float4(-q0.xyz, q0.w), o);
}

// ---- far trees (Task 7k fix rounds 1, 2; twins ShrubSnowDroop.FarLoad / FarPick / FarBindRec / SeedOf / QBlend) ----
// A tree without a wind slot draws its variant's drooped rest pose: ShrubSystem's CSSnowPose stores levels 1..3 at the
// species' holds x 1/3, 2/3, 1 (level 0 = the rest pose, not stored), scale 1, the object's -y as down (a yaw does not
// change it), and the tree blends the two levels around its own load (as it is, whatever the tree's scale: the
// harness's FAREDGE rows found no scale factor that fits better), clamped to holds. A wind slot eases from this same pose
// (ramp 0: each segment's turn in it, ShrubSnowRotVec) to the exact droop (ramp 1) and back. A tree on the global load
// (its record < 0: most trees) draws the 4th level, built AT the global (rebuilt when the global moves noticeably), so
// it is exact, not a blend; only per-instance loads blend two fixed levels.
#define SHRUB_SNOW_POSE_LEVELS 3u   // the fixed levels (holds x 1/3, 2/3, 1)
#define SHRUB_SNOW_POSE_GLOBAL 4u   // the 4th stored level: the global load (_ShrubSnowFar.y), for every tree that reads it
#define SHRUB_SNOW_POSE_STORED 4u

float ShrubSnowFarLoad(float load, float holds) { return clamp(load, 0.0, max(holds, 0.0)); }

// The two stored levels around a far load in [0, holds] (0 = rest) and the blend from lower to upper. Fix round 2: the
// global level (built at g, 0 = none) takes its place among the fixed ones by load, so an eased load landing on the
// global ends exactly on level SHRUB_SNOW_POSE_GLOBAL (no jump when a tree's own load eases back to the global).
float ShrubSnowFarPick(float farLoad, float holds, float g, out uint lower, out uint upper)
{
    float u = holds > 0.0 ? saturate(farLoad / holds) * (float)SHRUB_SNOW_POSE_LEVELS : 0.0;
    lower = min((uint)u, SHRUB_SNOW_POSE_LEVELS - 1u);
    upper = lower + 1u;
    float t = u - (float)lower;
    float ll = holds * (float)lower / (float)SHRUB_SNOW_POSE_LEVELS, lu = holds * (float)upper / (float)SHRUB_SNOW_POSE_LEVELS;
    if (g > ll && g < lu)
    {
        if (farLoad >= g) { lower = SHRUB_SNOW_POSE_GLOBAL; ll = g; } else { upper = SHRUB_SNOW_POSE_GLOBAL; lu = g; }
        t = saturate((farLoad - ll) / max(lu - ll, 1e-6));
    }
    return t;
}

// The rotation vector of unit quaternion q (the short way round).
float3 ShrubSnowRotVec(float4 q)
{
    if (q.w < 0.0) q = -q;
    float s = length(q.xyz);
    if (s < 1e-7) return 2.0 * q.xyz;
    return q.xyz * (2.0 * atan2(s, q.w) / s);
}

// The far pose of an instance record (_ShrubSnow, fix round 2: (x kg/m2 or < 0 = the global, y 1 = the pose carries
// it, z the far load eased by ShrubSnowBook, < 0 = settled on the global, w its rate)): the two levels (0 = rest) and the
// blend; false = rest. globalBuilt = the global load level 4 was built at (_ShrubSnowFar.y).
bool ShrubSnowFarBindRec(float4 rec, float globalBuilt, float holds, out uint lower, out uint upper, out float t)
{
    lower = 0u; upper = 0u; t = 0.0;
    if (rec.y > 0.5) return false;                                    // a pose carries the load (driven: has a slot)
    if (rec.z < 0.0) { lower = SHRUB_SNOW_POSE_GLOBAL; upper = lower; return globalBuilt > 0.0; }
    t = ShrubSnowFarPick(ShrubSnowFarLoad(rec.z, holds), holds, globalBuilt, lower, upper);
    return lower > 0u || t > 0.0;
}

// The load a fresh slot starts from (fix round 2): the far tree's eased load (and its rate), so the slot takes over the
// far pose's own state; settled on the global (z < 0): the slot's load.
float2 ShrubSnowSeedOf(float4 rec, float slotLoad) { return rec.z < 0.0 ? float2(slotLoad, 0.0) : rec.zw; }

float4 ShrubSnowQBlend(float4 a, float4 b, float t)
{
    if (dot(a, b) < 0.0) b = -b;
    float4 q = lerp(a, b, t);
    float m = dot(q, q);
    return m > 1e-12 ? q * rsqrt(m) : a;
}


#endif
