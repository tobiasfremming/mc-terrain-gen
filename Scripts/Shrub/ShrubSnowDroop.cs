using UnityEngine;

// Snow droop (GPU trees plan 2026-12-23, Task 7k; agreed with the weather / wood session 2026-12-24).
// ONE formula for both sides: Shrub.shader bends undriven trees with the HLSL twin (Shaders/Compute/ShrubSnowDroop.hlsl),
// the wood tool's rods (WoodWorld) bend driven trees with this C# twin, so nothing jumps when a tree is woken.
// Pure and stateless; springing in / back out is the caller's job.
// Rules (frozen):
//  1. Angle is the bend of one segment RELATIVE TO ITS PARENT; children inherit the parent's turn, so bends add along a limb.
//  2. restDir is the segment's direction before any droop (pure, order-free).
//  3. Turn applies the accumulated bend with a soft hang limit (fix round 2, agreed with the weather session): the
//     elevation eases into -SnowDroopHangLimit below horizontal over the last SnowDroopHangKnee, never lifts a segment
//     and never curls past vertical.
// Units: load kg per m2 of crown seen from above (already limited to what the plant holds), bends 0..1 (flexibility),
// radius / length in metres at the tree's real scale, angles in radians.
public static class ShrubSnowDroop
{
    // Visual strength: ~10x real wood on purpose so the droop reads (WOOD, beam theory: stiffness ~ r^3). Tune here only.
    public const float SnowDroopK = 1.5e-6f;
    // Stiffness floor radius (m): keeps thin twigs from hanging like ropes.
    public const float SnowDroopFloorRadius = 0.035f;
    // Per-segment smoothness cap (rad). The real limit is Turn's soft hang limit.
    public const float SnowDroopMaxAngle = 1.2f;
    // Soft hang limit (rad below horizontal, ~70 deg) and its knee: the last stretch before the limit is a tanh ease.
    public const float SnowDroopHangLimit = 1.22f;
    public const float SnowDroopHangKnee = 0.35f;

    // Extra downward bend of one segment relative to its parent (rad, >= 0). Level 0 (the trunk) never droops.
    public static float Angle(float loadKgPerM2, float bends, float radiusM, float lengthM, int level, Vector3 restDir)
    {
        if (level <= 0) return 0f;
        float load = Mathf.Max(0f, loadKgPerM2), b = Mathf.Clamp01(bends), len = Mathf.Max(0f, lengthM);
        float r = Mathf.Max(0f, radiusM), f = SnowDroopFloorRadius;
        float m = restDir.sqrMagnitude;
        if (m < 1e-12f) return 0f;
        float y = restDir.y / Mathf.Sqrt(m);
        float flat = Mathf.Sqrt(Mathf.Max(0f, 1f - y * y));           // horizontal part of the unit restDir
        float a = SnowDroopK * load * b * len * flat / (r * r * r + f * f * f);
        return Mathf.Min(SnowDroopMaxAngle, a);
    }

    // Turn's elevation after the bend: e - angle, eased by tanh into -SnowDroopHangLimit over the last SnowDroopHangKnee
    // (a segment already hanging lower keeps its own elevation as the start of the ease). angle 0 returns e exactly;
    // never above e. The tanh argument is clamped to 10 in both twins so they agree.
    public static float Hang(float e, float angle)
    {
        float e2raw = e - angle;
        float a0 = Mathf.Min(e, -(SnowDroopHangLimit - SnowDroopHangKnee));
        float room = SnowDroopHangLimit + a0;
        if (room <= 1e-4f) return e;
        if (e2raw >= a0) return e2raw;
        return a0 - room * Tanh(Mathf.Min((a0 - e2raw) / room, 10f));
    }

    static float Tanh(float x)
    {
        float t = Mathf.Exp(-2f * x);                                   // x in [0, 10] here
        return (1f - t) / (1f + t);
    }

    // The drooped direction: dirAfterParent (restDir carried by the parent's accumulated droop) rotated down by angle in
    // its own vertical plane, through the soft hang limit (Hang). Vertical dir -> horizontal axis from restDir; both vertical -> no
    // turn. The segment's frame rotation is the shortest rotation dirAfterParent -> result.
    public static Vector3 Turn(Vector3 dirAfterParent, Vector3 restDir, float angle)
    {
        float m = dirAfterParent.sqrMagnitude;
        if (m < 1e-12f) return dirAfterParent;
        Vector3 d = dirAfterParent / Mathf.Sqrt(m);
        Vector2 h = new Vector2(d.x, d.z);
        if (h.sqrMagnitude < 1e-10f) h = new Vector2(restDir.x, restDir.z);
        if (h.sqrMagnitude < 1e-10f || angle <= 0f) return d;
        h.Normalize();
        float e = Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f));                // elevation
        float e2 = Hang(e, angle);
        float c = Mathf.Cos(e2), s = Mathf.Sin(e2);
        return new Vector3(h.x * c, s, h.y * c);
    }

    // Optional helper for shedding: the snow slides when the load passes what the plant holds.
    public static bool Slides(float loadKgPerM2, float holds) => loadKgPerM2 > holds;

    // ---- ShrubSystem's use (Task 7k part 1; NOT part of the frozen pair above, built from it) -------------------------
    // Twins of ShrubSnowLoadOf / ShrubSnowDroopLocal in Shaders/Compute/ShrubSnowDroop.hlsl (CSStep's spring target for
    // undriven trees; the CPU wind mirror ShrubWindModel.Step uses them too). Quaternions as Vector4 (x, y, z, w), as the
    // GPU records hold them.

    // The load a segment reads: rec = the instance's (kg/m2, < 0 = the global; y 1 = the pose carries the load, then
    // poseLoad = the segment frame's pivotPrev.w).
    public static float LoadOf(Vector2 rec, float treeSnow, float poseLoad)
    {
        float l = rec.y > 0.5f ? poseLoad : (rec.x < 0f ? treeSnow : rec.x);
        return Mathf.Max(0f, l);
    }

    // The droop of one segment as a rotation vector in its rest frame (q1 = q0 x rotation): its rest axis carried by q0
    // (the sprout frame: the parent's droop and wind) is dirAfterParent; the rotation is the shortest one from it to
    // Turn(dirAfterParent, restDir, Angle(...)) (WoodSnow.Hang's "over"), taken back through conj(instRot x q0). World +y
    // is up: instRot (object -> world) and scale are the instance's. Zero when the angle is 0.
    public static Vector3 Local(float load, float bends, float scale, Vector4 instRot, Vector4 q0, Vector3 axisObj, float r0,
                                float len, int level)
    {
        Vector3 restW = QRot(instRot, axisObj);
        float a = Angle(load, bends, r0 * scale, len * scale, level, restW);
        if (a <= 0f) return Vector3.zero;
        Vector3 nowW = QRot(instRot, QRot(q0, axisObj));
        float m = nowW.sqrMagnitude;
        if (m < 1e-12f) return Vector3.zero;
        nowW /= Mathf.Sqrt(m);
        Vector3 to = Turn(nowW, restW, a);
        Vector3 over = Vector3.Cross(nowW, to);
        float s = over.magnitude;
        if (s < 1e-6f) return Vector3.zero;
        over *= Mathf.Atan2(s, Vector3.Dot(nowW, to)) / s;
        Vector3 o = QRot(new Vector4(-instRot.x, -instRot.y, -instRot.z, instRot.w), over);
        return QRot(new Vector4(-q0.x, -q0.y, -q0.z, q0.w), o);
    }

    // ---- the global's cap and far trees (Task 7k fix round 1) -------------------------------------------------------
    // What the global _TreeSnow puts on a species (the negative-SetSnow path only; SetSnow values and per-pose loads are
    // the caller's and not capped): min(common x lerp(1, 0.4, bare), holds x lerp(1, 0.25, bare)). bare 0..1 (leafless;
    // 0 for now, kept as a parameter). Not finite / negative common = 0.
    public static float GlobalLoad(float common, float holds, float bare = 0f)
    {
        if (!(common > 0f) || float.IsInfinity(common)) return 0f;
        float b = Mathf.Clamp01(bare);
        return Mathf.Max(0f, Mathf.Min(common * Mathf.Lerp(1f, 0.4f, b), Mathf.Max(0f, holds) * Mathf.Lerp(1f, 0.25f, b)));
    }

    // Twins of ShrubSnowFarLoad / ShrubSnowFarPick / ShrubSnowRotVec / ShrubSnowQBlend (ShrubSnowDroop.hlsl): the stored
    // drooped rest poses are levels 1..PoseLevels at holds x k / PoseLevels (0 = rest), scale 1; a tree's load picks
    // them as it is (whatever its scale), clamped to holds.
    public const int PoseLevels = 3;      // the fixed levels
    public const int PoseGlobal = 4;      // the 4th stored level: built at the global load, for every tree on the global
    public const int PoseStored = 4;

    // = ShrubSnowFarBindRec: the far pose of an instance record (x kg/m2 or < 0 = the global, y 1 = the pose carries it,
    // z the far load eased by ShrubSnowBook or < 0 = settled on the global, w its rate): the two levels around it (0 =
    // rest, PoseGlobal = the global level) and the blend lower -> upper; false = rest.
    public static bool FarBindRec(Vector4 rec, float globalBuilt, float holds, out int lower, out int upper, out float t)
    {
        lower = 0; upper = 0; t = 0f;
        if (rec.y > 0.5f) return false;
        if (rec.z < 0f) { lower = PoseGlobal; upper = PoseGlobal; return globalBuilt > 0f; }
        t = FarPick(FarLoad(rec.z, holds), holds, globalBuilt, out lower, out upper);
        return lower > 0 || t > 0f;
    }

    public static float FarLoad(float load, float holds) => Mathf.Clamp(load, 0f, Mathf.Max(holds, 0f));

    // = ShrubSnowFarPick: the fixed levels around farLoad, with the global level (built at g, 0 = none) in its place by
    // load (fix round 2: an eased load landing on the global ends exactly on level PoseGlobal).
    public static float FarPick(float farLoad, float holds, float g, out int lower, out int upper)
    {
        float u = holds > 0f ? Mathf.Clamp01(farLoad / holds) * PoseLevels : 0f;
        lower = Mathf.Min((int)u, PoseLevels - 1);
        upper = lower + 1;
        float t = u - lower;
        float ll = holds * lower / PoseLevels, lu = holds * upper / PoseLevels;
        if (g > ll && g < lu)
        {
            if (farLoad >= g) { lower = PoseGlobal; ll = g; } else { upper = PoseGlobal; lu = g; }
            t = Mathf.Clamp01((farLoad - ll) / Mathf.Max(lu - ll, 1e-6f));
        }
        return t;
    }

    // = ShrubSnowSeedOf: a fresh slot's (eased load, rate): the far tree's, or the slot's load when settled on the global.
    public static Vector2 SeedOf(Vector4 rec, float slotLoad) => rec.z < 0f ? new Vector2(slotLoad, 0f) : new Vector2(rec.z, rec.w);

    public static Vector3 RotVec(Vector4 q)
    {
        if (q.w < 0f) q = -q;
        var v = new Vector3(q.x, q.y, q.z);
        float s = v.magnitude;
        if (s < 1e-7f) return 2f * v;
        return v * (2f * Mathf.Atan2(s, q.w) / s);
    }

    public static Vector4 QBlend(Vector4 a, Vector4 b, float t)
    {
        if (Vector4.Dot(a, b) < 0f) b = -b;
        Vector4 q = Vector4.LerpUnclamped(a, b, t);
        float m = Vector4.Dot(q, q);
        return m > 1e-12f ? q / Mathf.Sqrt(m) : a;
    }

    static Vector3 QRot(Vector4 q, Vector3 v)
    {
        var u = new Vector3(q.x, q.y, q.z);
        Vector3 t = 2f * Vector3.Cross(u, v);
        return v + q.w * t + Vector3.Cross(u, t);
    }
}
