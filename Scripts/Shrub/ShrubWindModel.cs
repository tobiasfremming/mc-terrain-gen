using System;
using UnityEngine;

// CPU mirror of the shrub wind (Shaders/Compute/ShrubCommon.hlsl + ShrubWind.compute CSStep): the segment springs, the
// leaf-volume deformation springs and the parents-first composition, in the same order and with the same constants, so
// EditMode tests (ShrubWindTests) can check stability, the hierarchy and that leaves stay on their twigs without a GPU.
// Managed maths only (no Quaternion natives): quaternions are Vector4 (xyz, w) as in the HLSL.
//
// Wind model (procedural shrub plan, Task 3):
//   every segment is a damped spring: its own rotation (a rotation vector about its pivot, in its parent's rest frame)
//   pulled toward the segment bent toward the wind, bend = kCurv[level] (rad per metre) x length x (1 - 0.55 stiffness)
//   x lean(U) x (1 + 0.7 gust), lean = 1 - exp(-U^2 / 9^2), plus a buffeting wobble along / across the wind at the
//   segment's own frequency, plus trample; frequency rises up the hierarchy (0.9 Hz stems .. 4.2 Hz volume twigs).
//   (bend per metre 0.12 stems, 0.40 branches, 0.80 twigs, 0.90 / 1.10 volume twigs: volume twigs are long, so their
//   per-metre bend stays near the twigs'.)
//   A leaf volume is a second spring (1.9 Hz, underdamped) driven by the wind and by its attach point's acceleration
//   (inertia), and its twigs take its rotation on in proportion to their distance from the attach point, so the cluster
//   bends, lags and overshoots, outer leaves farthest. Composition: frame(child) = frame(parent at the child's t) x
//   rotation(own spring + volume deformation); a point at t on a segment moves with nlerp(q0, q1, t) about the moved
//   pivot, so a fork (t = 0) always sits on its parent and a leaf's petiole base, a point on its twig, always on the twig.
// A species' wind response (ShrubBuildSettings "Wind response"; bramble wind pass 2026-12-22): scales on the shared
// per-level constants, the same in both computes (uniforms _ShrubWindBend / Hz / Turb / Resp, as value - 1 so an unset
// uniform is the identity) and here. Identity (all 1) = the hazel, bit for bit: every scale enters as a factor of exactly 1.
[Serializable]
public struct ShrubWindResponse
{
    public Vector4 bendByLevel;   // x level 0, y 1, z 2, w 3+ (volume twigs): x the spring's target bend
    public Vector4 frequencyByLevel;   // the same levels: x the segment spring's Hz and its buffeting
    public float damping;         // x every segment spring's damping ratio
    public Vector4 turbulenceByLevel;  // the same levels: x the per-segment buffeting amplitude
    public float leafGain;        // x the volume deformation a volume twig takes on

    public static ShrubWindResponse Identity => new ShrubWindResponse
    { bendByLevel = new Vector4(1f, 1f, 1f, 1f), frequencyByLevel = new Vector4(1f, 1f, 1f, 1f), turbulenceByLevel = new Vector4(1f, 1f, 1f, 1f), damping = 1f, leafGain = 1f };

    public static ShrubWindResponse From(ShrubBuildSettings s) => s == null ? Identity : new ShrubWindResponse
    {
        bendByLevel = s.windBendByLevel, frequencyByLevel = Vector4.Max(s.windFrequencyByLevel, new Vector4(0.05f, 0.05f, 0.05f, 0.05f)),
        damping = Mathf.Max(0.05f, s.windDamping),
        turbulenceByLevel = Vector4.Max(s.windTurbulenceByLevel, Vector4.zero), leafGain = Mathf.Max(0f, s.windLeafGain),
    };

    static float AtLevel(Vector4 v, int level) => level <= 0 ? v.x : level == 1 ? v.y : level == 2 ? v.z : v.w;
    public float BendAt(int level) => AtLevel(bendByLevel, level);
    public float FrequencyAt(int level) => AtLevel(frequencyByLevel, level);
    public float TurbulenceAt(int level) => AtLevel(turbulenceByLevel, level);

    // The compute uniforms: _ShrubWindBend = bendByLevel - 1, _ShrubWindHz = frequencyByLevel - 1,
    // _ShrubWindTurb = turbulenceByLevel - 1, _ShrubWindResp = (damping - 1, leafGain - 1, 0, 0).
    public void Uniforms(out Vector4 bendMinusOne, out Vector4 hzMinusOne, out Vector4 turbMinusOne, out Vector4 respMinusOne)
    {
        var one = new Vector4(1f, 1f, 1f, 1f);
        bendMinusOne = bendByLevel - one;
        hzMinusOne = frequencyByLevel - one;
        turbMinusOne = turbulenceByLevel - one;
        respMinusOne = new Vector4(damping - 1f, leafGain - 1f, 0f, 0f);
    }
}

public static class ShrubWindModel
{
    public static readonly float[] Hz = { 0.90f, 1.55f, 2.45f, 3.40f, 4.20f };
    public static readonly float[] Zeta = { 0.20f, 0.16f, 0.13f, 0.11f, 0.11f };
    public static readonly float[] Curv = { 0.12f, 0.40f, 0.80f, 0.90f, 1.10f };
    public static readonly float[] Trample = { 0.05f, 0.10f, 0.18f, 0.22f, 0.22f };
    public const float U0 = 9f, GustGain = 0.7f, Turb = 0.35f, MaxLocal = 0.45f, MaxVel = 25f, StiffBend = 0.55f;
    public const float MaxDt = 0.05f, SubstepPhase = 0.35f;
    public const int MaxSubsteps = 8;
    public const float VolHz = 1.9f, VolZeta = 0.13f, VolBend = 0.30f, VolInertia = 0.30f, VolMaxAcc = 30f, VolMax = 0.45f;
    public const float DeformSeg = 0.45f, SwayPeriod = 256f;
    const float TwoPi = 6.2831853f;

    public struct Frame
    {
        public Vector4 q0, q1;
        public Vector3 pivot;
        public Vector4 q0Prev, q1Prev;
        public Vector3 pivotPrev;
    }

    public sealed class State
    {
        public Vector3[] rot, vel;
        public int[] segVolume;
        public float[] segDist;
        public Vector3[] volRot, volVel, volAttach, volAttachVel;
        public bool[] volInit;
        public Frame[] frames;
        public Vector3[] groundLifts;   // the clamp's floor lifts per segment (spare state slots on the GPU), set at a reset
        public float[] snowEased;       // Task 7k: the eased snow load per segment (ShrubSegState.extra.x on the GPU)
        public float[] snowRate;        // fix round 1: its rate, kg/m2/s (extra.y): the ease is second order
    }

    // Snow on an undriven tree (GPU trees plan Task 7k part 1; CSStep's droop): the instance's load (kg/m2, >= 0: already
    // resolved from SetSnow / the global), the species' bends, the instance's scale and rotation (object -> world, x y z w)
    // and the slot's ramp. Null = no snow (the Step is the one before 7k, bit for bit).
    // Fix round 1: farPose = the pose the tree drew without a slot (SnowFarPose; null: the rest pose, part 1): the droop
    // target is each segment's turn in it at ramp 0 and the exact droop at ramp 1 (CSStep's ShrubSlotDroop), and a plain
    // reset seeds from it; fromPose = a hand-back (SHRUB_SLOT_FROMPOSE: a reset seeds from the frames in the state, the
    // driven pose; the droop unramped).
    // Fix round 2: seedEased / seedRate = the far tree's eased load and rate a plain reset starts from (ShrubSnowDroop.SeedOf;
    // seedEased < 0: the load); draw = the slot's frames' weight against the far pose (CSStep's drawW, 1 = its own).
    public sealed class Snow
    {
        public float load, bends, scale = 1f, ramp = 1f;
        public float seedEased = -1f, seedRate, draw = 1f;
        public bool fromPose;
        public Frame[] farPose;
        public Vector4 rotation = new Vector4(0f, 0f, 0f, 1f);
    }

    // = CSStep's ShrubSlotDroop (j = the segment)
    public static Vector3 SlotDroop(Snow snow, float eased, Vector4 q0s, in ShrubSegment s, int j, float w)
    {
        Vector3 full = ShrubSnowDroop.Local(eased, snow.bends, snow.scale, snow.rotation, q0s, s.Axis, s.axisRadius0.w, s.pivotLength.w, Math.Max(s.level, 0));
        if (w >= 1f) return full;
        Vector3 far = Vector3.zero;
        if (snow.farPose != null)
        {
            Frame f = snow.farPose[j];
            far = ShrubSnowDroop.RotVec(QMul(new Vector4(-f.q0.x, -f.q0.y, -f.q0.z, f.q0.w), f.q1));
        }
        float t = Mathf.Clamp01(w);
        return far + (full - far) * t;
    }

    // ---- far trees' drooped rest poses (Task 7k fix round 1) -------------------------------------------------------
    // CPU twin of CSSnowPose: one variant's settled droop at load (scale 1, no wind, the object's -y down), parents first.
    public static Frame[] SnowPose(ShrubData d, float load, float bends)
    {
        var segs = d.Segments;
        int n = segs.Length;
        var f = new Frame[n];
        for (int j = 0; j < n; j++)
        {
            var s = segs[j];
            Vector4 q0 = QIdentity;
            Vector3 pivot = s.Pivot;
            if (s.parent >= 0)
            {
                Frame pf = f[s.parent];
                var ps = segs[s.parent];
                q0 = QNlerp(pf.q0, pf.q1, s.wind.w);
                pivot = MovePoint(pf, ps, s.wind.w, ps.PointAt(s.wind.w));
            }
            Vector3 droop = ShrubSnowDroop.Local(load, bends, 1f, QIdentity, q0, s.Axis, s.axisRadius0.w, s.pivotLength.w, Math.Max(s.level, 0));
            if (!Finite(droop)) droop = Vector3.zero;
            Vector4 q1 = QMul(q0, QFromRotVec(LocalRotation(droop, Vector3.zero, 0f)));
            f[j] = new Frame { q0 = q0, q1 = q1, pivot = pivot, q0Prev = q0, q1Prev = q1, pivotPrev = pivot };
        }
        return f;
    }

    // Levels 1..PoseStored (index 0..): 1..3 at holds x k / 3, 4 at the global (= ShrubSystem's buffer).
    public static Frame[][] SnowPoses(ShrubData d, float holds, float bends, float global)
    {
        var l = new Frame[ShrubSnowDroop.PoseStored][];
        for (int k = 1; k <= ShrubSnowDroop.PoseLevels; k++) l[k - 1] = SnowPose(d, holds * k / ShrubSnowDroop.PoseLevels, bends);
        l[ShrubSnowDroop.PoseGlobal - 1] = SnowPose(d, Math.Max(0f, global), bends);
        return l;
    }

    // What a slotless instance with record rec draws (Shrub.shader's ShrubFrame / ShrubSlotFrameRO; rec.x < 0 = on the
    // global: level 4 whole; else the two fixed levels around its load). globalBuilt = the global level's load.
    // Fix round 2: rec is the whole record (z the eased far load, < 0 = on the global); null when it draws the rest pose
    // (CSStep's s_farOn false: no far target, no far seed, no draw blend).
    public static Frame[] SnowFarPose(ShrubData d, Frame[][] levels, Vector4 rec, float holds, float globalBuilt)
    {
        var segs = d.Segments;
        bool on = ShrubSnowDroop.FarBindRec(rec, globalBuilt, holds, out int lo, out int up, out float t);
        if (!on) return null;
        var f = new Frame[segs.Length];
        for (int j = 0; j < segs.Length; j++)
        {
            Vector3 p = segs[j].Pivot;
            Frame a = lo > 0 ? levels[lo - 1][j] : new Frame { q0 = QIdentity, q1 = QIdentity, pivot = p };
            Frame b = t > 0f ? levels[up - 1][j] : a;
            Vector4 q0 = ShrubSnowDroop.QBlend(a.q0, b.q0, t), q1 = ShrubSnowDroop.QBlend(a.q1, b.q1, t);
            Vector3 pv = Vector3.LerpUnclamped(a.pivot, b.pivot, t);
            f[j] = new Frame { q0 = q0, q1 = q1, pivot = pv, q0Prev = q0, q1Prev = q1, pivotPrev = pv };
        }
        return f;
    }

    // The largest shift of a segment end in the drooped pose at load (m at scale 1): ShrubSystem's cull pad.
    public static float SnowPoseShift(ShrubData d, float load, float bends)
    {
        if (d == null || d.Segments == null || !(load > 0f) || !(bends > 0f)) return 0f;
        var f = SnowPose(d, load, bends);
        float m = 0f;
        for (int j = 0; j < f.Length; j++)
        {
            var s = d.Segments[j];
            m = Math.Max(m, (MovePoint(f[j], s, 1f, s.End) - s.End).magnitude);
        }
        return m;
    }
    // s to 63 % (= SHRUB_SNOW_EASE / _RELEASE): a rising / falling load eases in / out. Fix round 1: critically damped
    // (second order, the load's rate in the state: it starts and lands with no kink, so the underdamped wind springs are
    // not kicked into ringing when a tree sheds its snow at once); omega = SnowEaseOmega / that time.
    public const float SnowEase = 0.8f, SnowRelease = 1.0f, SnowEaseOmega = 2.146f;

    // = CSStep's ShrubSnowEase: one exact step of the critically damped ease of (eased, rate) toward load.
    public static void SnowEaseStep(ref float eased, ref float rate, float load, float h)
    {
        float w = SnowEaseOmega / (load > eased ? SnowEase : SnowRelease);
        float e0 = eased - load, c = rate + w * e0, ex = (float)Math.Exp(-w * h);
        eased = load + (e0 + c * h) * ex;
        rate = (rate - w * c * h) * ex;
        if (eased < 0f) { eased = 0f; rate = Math.Max(0f, rate); }   // a load never goes negative
        if (Math.Abs(load - eased) < 1e-3f && Math.Abs(rate) < 1e-2f) { eased = load; rate = 0f; }   // lands
    }

    // ---- quaternions --------------------------------------------------------------------------------------------
    public static readonly Vector4 QIdentity = new Vector4(0f, 0f, 0f, 1f);

    public static Vector4 QMul(Vector4 a, Vector4 b)
    {
        var av = new Vector3(a.x, a.y, a.z);
        var bv = new Vector3(b.x, b.y, b.z);
        Vector3 v = a.w * bv + b.w * av + Vector3.Cross(av, bv);
        return new Vector4(v.x, v.y, v.z, a.w * b.w - Vector3.Dot(av, bv));
    }

    public static Vector3 QRotate(Vector4 q, Vector3 v)
    {
        var u = new Vector3(q.x, q.y, q.z);
        Vector3 t = 2f * Vector3.Cross(u, v);
        return v + q.w * t + Vector3.Cross(u, t);
    }

    public static Vector4 QFromRotVec(Vector3 r)
    {
        float a = r.magnitude;
        if (a < 1e-7f)
        {
            var q = new Vector4(0.5f * r.x, 0.5f * r.y, 0.5f * r.z, 1f);
            return q / q.magnitude;
        }
        float s = (float)Math.Sin(0.5 * a), c = (float)Math.Cos(0.5 * a);
        Vector3 v = r * (s / a);
        return new Vector4(v.x, v.y, v.z, c);
    }

    public static Vector4 QNlerp(Vector4 a, Vector4 b, float t)
    {
        if (Vector4.Dot(a, b) < 0f) b = -b;
        t = Mathf.Clamp01(t);
        Vector4 q = a + (b - a) * t;
        float l = q.magnitude;
        return l > 1e-8f ? q / l : QIdentity;
    }

    // Rotation angle of a unit quaternion, radians.
    public static float QAngle(Vector4 q) => 2f * (float)Math.Acos(Mathf.Clamp(Math.Abs(q.w), 0f, 1f));

    // ---- helpers ------------------------------------------------------------------------------------------------
    public static float SnapHz(float hz) => Math.Max(1f, (float)Math.Round(hz * SwayPeriod)) / SwayPeriod;
    public static float Lean(float U) => 1f - (float)Math.Exp(-U * U / (U0 * U0));
    public static float SegmentHz(int level, float hash) => Hz[Mathf.Clamp(level, 0, 4)] * (0.88f + 0.24f * hash);

    static Vector3 ClampLen(Vector3 v, float m)
    {
        float l = v.magnitude;
        return l > m ? v * (m / l) : v;
    }

    static bool Finite(Vector3 v) =>
        !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z)) &&
        Math.Abs(v.x) < 1e30f && Math.Abs(v.y) < 1e30f && Math.Abs(v.z) < 1e30f;

    // = ShrubSegmentTarget
    public static Vector3 SegmentTarget(in ShrubSegment s, Vector3 windObj, float gust, float time, Vector3 trample) =>
        SegmentTarget(s, windObj, gust, time, trample, ShrubWindResponse.Identity);

    // the species' response: bend x r.BendAt(level), the buffeting at the spring's scaled Hz (r.FrequencyAt) and x r.TurbulenceAt
    public static Vector3 SegmentTarget(in ShrubSegment s, Vector3 windObj, float gust, float time, Vector3 trample, in ShrubWindResponse r)
    {
        int lv = Mathf.Clamp(s.level, 0, 4);
        float U = windObj.magnitude;
        Vector3 dir = U > 1e-4f ? windObj / U : Vector3.zero;
        Vector3 axis = s.Axis;
        float amp = Curv[lv] * (1f - StiffBend * Mathf.Clamp01(s.wind.x)) * s.Length * Lean(U) * (1f + GustGain * Mathf.Clamp01(gust)) * r.BendAt(lv);
        Vector3 e1 = Vector3.Cross(axis, dir);
        Vector3 e2 = Vector3.Cross(axis, e1);
        float hz = SegmentHz(lv, s.wind.z) * r.FrequencyAt(lv);
        float ph = TwoPi * s.wind.z;
        float f1 = SnapHz(0.83f * hz), f2 = SnapHz(1.27f * hz);
        float b1 = (float)Math.Sin(TwoPi * f1 * time + ph);
        float b2 = (float)Math.Sin(TwoPi * f2 * time + 2.7f * ph + 1.3f);
        float turb = Turb * r.TurbulenceAt(lv);
        Vector3 target = e1 * (amp * (1f + turb * b1)) + e2 * (amp * turb * 0.8f * b2) + trample;
        return ClampLen(target, MaxLocal);
    }

    // = ShrubSpringStep
    public static void SpringStep(ref Vector3 rot, ref Vector3 vel, Vector3 target, float hz, float zeta, float dt, float maxAngle)
    {
        dt = Mathf.Clamp(dt, 0f, MaxDt);
        float w = TwoPi * Math.Max(hz, 0.01f);
        float k = w * w, c = 2f * zeta * w;
        int n = (int)Mathf.Clamp((float)Math.Ceiling(dt * w / SubstepPhase), 1f, MaxSubsteps);
        float h = dt / n;
        for (int i = 0; i < n; i++)
        {
            vel += h * (-k * (rot - target) - c * vel);
            vel = ClampLen(vel, MaxVel);
            rot += h * vel;
            float ra = rot.magnitude;
            if (ra > maxAngle)
            {
                Vector3 rd = rot / ra;
                rot = rd * maxAngle;
                vel -= rd * Math.Max(Vector3.Dot(vel, rd), 0f);
            }
        }
        if (!Finite(rot) || !Finite(vel)) { rot = Vector3.zero; vel = Vector3.zero; }
    }

    // = ShrubVolumeStep
    public static void VolumeStep(ref Vector3 rot, ref Vector3 vel, Vector3 c, Vector3 windObj, float gust, Vector3 acc, float dt)
    {
        float U = windObj.magnitude;
        Vector3 dir = U > 1e-4f ? windObj / U : Vector3.zero;
        float cl = c.magnitude;
        Vector3 cd = cl > 1e-5f ? c / cl : Vector3.up;
        Vector3 target = Vector3.Cross(cd, dir) * (VolBend * Lean(U) * (1f + GustGain * Mathf.Clamp01(gust)));
        acc = ClampLen(acc, VolMaxAcc);
        float w = TwoPi * VolHz;
        Vector3 torque = VolInertia * Vector3.Cross(c, -acc) / Math.Max(cl * cl, 1e-4f);
        Vector3 t2 = ClampLen(target + torque / (w * w), VolMax);
        SpringStep(ref rot, ref vel, t2, VolHz, VolZeta, dt, VolMax);
    }

    public static Vector3 LocalRotation(Vector3 springRot, Vector3 volRot, float distFactor) =>
        springRot + volRot * (DeformSeg * distFactor);

    // = ShrubMovePoint
    public static Vector3 MovePoint(in Frame f, in ShrubSegment s, float t, Vector3 x) =>
        f.pivot + QRotate(QNlerp(f.q0, f.q1, t), x - s.Pivot);

    public static Vector3 MovePointPrev(in Frame f, in ShrubSegment s, float t, Vector3 x) =>
        f.pivotPrev + QRotate(QNlerp(f.q0Prev, f.q1Prev, t), x - s.Pivot);

    // = ShrubGroundLiftQ1 (ShrubCommon.hlsl): a segment whose drawn centreline would dip below its floor is turned up
    // about its moved pivot in the vertical plane through its moved end, by the smallest angle that clears it. Samples:
    // the arc's middle (nlerp(q0, q1, 0.5)), the end, and the end continued L / 2 along the end frame (the heading the next
    // segment starts in). Floor per sample = ground + lift, or its rest gap - 2 mm where lower (smooth; the rest pose
    // never clamps; RestLifts, once per reset). The turn is capped at GroundMaxTurn: not clear within it = the capped turn
    // (saturates continuously). Ground-aware tips (tipClearance > 0); never for the hazel.
    public const float GroundRestMargin = 0.002f, GroundMaxTurn = 1.0f;

    // = ShrubGroundRestLifts: the floors' lifts of the mid / end / look-ahead samples.
    public static Vector3 RestLifts(in ShrubSegment s, ShrubGround.Grid g, float lift)
    {
        Vector3 rel = s.Axis * s.Length;
        Vector3 rm = s.Pivot + 0.5f * rel, re = s.Pivot + rel, rl = re + 0.5f * rel;
        return new Vector3(Math.Min(lift, rm.y - g.At(rm.x, rm.z) - GroundRestMargin),
                           Math.Min(lift, re.y - g.At(re.x, re.z) - GroundRestMargin),
                           Math.Min(lift, rl.y - g.At(rl.x, rl.z) - GroundRestMargin));
    }

    static float GroundGap(Vector4 q0, Vector4 q1, Vector3 pivot, in ShrubSegment s, ShrubGround.Grid g, Vector3 lifts)
    {
        Vector3 rel = s.Axis * s.Length;
        Vector3 pm = pivot + QRotate(QNlerp(q0, q1, 0.5f), 0.5f * rel);
        Vector3 dir = QRotate(q1, rel);
        Vector3 pe = pivot + dir, pl = pe + 0.5f * dir;
        return Math.Min(Math.Min(pm.y - (g.At(pm.x, pm.z) + lifts.x), pe.y - (g.At(pe.x, pe.z) + lifts.y)), pl.y - (g.At(pl.x, pl.z) + lifts.z));
    }

    public static Vector4 GroundLift(Vector4 q0, Vector4 q1, Vector3 pivot, in ShrubSegment s, ShrubGround.Grid g, Vector3 lifts)
    {
        Vector3 rel = s.Axis * s.Length;
        float fa = GroundGap(q0, q1, pivot, s, g, lifts);
        if (fa >= 0f) return q1;
        Vector3 d = QRotate(q1, rel);
        float L = d.magnitude;
        if (L < 1e-6f) return q1;
        Vector3 dn = d / L;
        Vector3 k3 = Vector3.Cross(dn, Vector3.up);
        float kl = k3.magnitude;
        k3 = kl > 1e-4f ? k3 / kl : Vector3.Cross(dn, Vector3.right).normalized;
        float a = 0f, b = Math.Min((float)Math.Acos(Mathf.Clamp(dn.y, -1f, 1f)), GroundMaxTurn);
        Vector4 qb = QMul(QFromRotVec(k3 * b), q1);
        float fb = GroundGap(q0, qb, pivot, s, g, lifts);
        if (fb <= 0f) return qb;
        for (int it = 0; it < 10; it++)
        {
            float m = 0.5f * (a + b);
            float fm = GroundGap(q0, QMul(QFromRotVec(k3 * m), q1), pivot, s, g, lifts);
            if (fm >= 0f) { b = m; fb = fm; } else { a = m; fa = fm; }
        }
        float th = a + (b - a) * (-fa / Math.Max(fb - fa, 1e-12f));
        return QMul(QFromRotVec(k3 * th), q1);
    }

    // The moved point at t on segment i's line (the twig a leaf sits on).
    public static Vector3 LinePoint(ShrubData d, State st, int i, float t) =>
        MovePoint(st.frames[i], d.Segments[i], t, d.Segments[i].PointAt(t));

    // A leaf's moved petiole base: its twig's line at its t (what Shrub.shader does); Task 7c merged crown
    // (ShrubData.LeafOffsets): + its rest offset from that point, turned by the segment's frame at t (_ShrubCrown.x).
    public static Vector3 LeafBase(ShrubData d, State st, in ShrubLeaf l)
    {
        Vector3 b = LinePoint(d, st, l.Segment, l.T);
        if (!d.LeafOffsets) return b;
        var sg = d.Segments[l.Segment];
        Vector3 off = d.Volumes[l.Volume].AttachPoint + l.localPos - sg.PointAt(l.T);
        return b + QRotate(QNlerp(st.frames[l.Segment].q0, st.frames[l.Segment].q1, l.T), off);
    }

    // ---- berries and flowers (bramble plan 2026-12-22 Task 3; = Shrub.shader _SHRUB_PART) ---------------------------
    // A part's moved stalk base: its rest point (the segment line at t + the base offset onto the bark centreline) moved
    // by the segment's frame at t, exactly as a bark vertex with that (segment, t) moves. st null: the rest pose.
    public static Vector3 PartBase(ShrubData d, State st, in ShrubPart p)
    {
        Vector3 rest = d.Segments[p.Segment].PointAt(p.T) + p.BaseOffset;
        return st != null ? MovePoint(st.frames[p.Segment], d.Segments[p.Segment], p.T, rest) : rest;
    }

    // Its moved calyx (berry) / centre (flower): the base + the rest stalk turned by the segment's frame at t.
    public static Vector3 PartCalyx(ShrubData d, State st, in ShrubPart p)
    {
        Vector3 b = PartBase(d, st, p);
        Vector4 q = st != null ? QNlerp(st.frames[p.Segment].q0, st.frames[p.Segment].q1, p.T) : QIdentity;
        return b + QRotate(q, p.Stalk);
    }

    // A berry's moved centre: the calyx + 1.2 r along the moved stalk direction (grow = the distance-thinning size factor, 1 near).
    public static Vector3 BerryCentre(ShrubData d, State st, in ShrubPart p, float grow = 1f)
    {
        Vector3 b = PartBase(d, st, p), c = PartCalyx(d, st, p);
        Vector3 dir = (c - b).normalized;
        return c + dir * (ShrubPart.BerryElongation * p.Radius * grow);
    }

    // ---- per-segment volume ownership (the renderer uploads the same) ----------------------------------------------
    // Every volume twig (level >= 3) belongs to the volume whose leaves sit on it or on a twig off it; distFactor =
    // its pivot's distance from that volume's attach point / the volume's largest radius (0 .. 1.5).
    public static void SegmentVolumes(ShrubData d, out int[] vol, out float[] dist)
    {
        int n = d.Segments.Length;
        vol = new int[n];
        dist = new float[n];
        for (int i = 0; i < n; i++) vol[i] = -1;
        foreach (var l in d.Leaves)
        {
            int s = l.Segment, v = l.Volume;
            while (s >= 0 && s < n && d.Segments[s].level >= 3 && vol[s] < 0)
            {
                vol[s] = v;
                s = d.Segments[s].parent;
            }
        }
        for (int i = 0; i < n; i++)
        {
            var sg = d.Segments[i];
            if (vol[i] < 0 && sg.level >= 3 && sg.parent >= 0) vol[i] = vol[sg.parent];
            if (vol[i] >= 0)
            {
                var vv = d.Volumes[vol[i]];
                dist[i] = Mathf.Clamp((sg.Pivot - vv.AttachPoint).magnitude / Math.Max(vv.centreRadius.w, 1e-3f), 0f, 1.5f);
            }
        }
    }

    public static State CreateState(ShrubData d)
    {
        int n = d.Segments.Length, nv = d.Volumes.Length;
        var st = new State
        {
            rot = new Vector3[n], vel = new Vector3[n], frames = new Frame[n],
            volRot = new Vector3[nv], volVel = new Vector3[nv], volAttach = new Vector3[nv], volAttachVel = new Vector3[nv],
            volInit = new bool[nv],
        };
        SegmentVolumes(d, out st.segVolume, out st.segDist);
        for (int i = 0; i < n; i++)
        {
            Vector3 p = d.Segments[i].Pivot;
            st.frames[i] = new Frame { q0 = QIdentity, q1 = QIdentity, pivot = p, q0Prev = QIdentity, q1Prev = QIdentity, pivotPrev = p };
        }
        return st;
    }

    // One CSStep. windAt(object-space point) = (object-space wind xyz m/s, gust w). trampleAt(segment index) = its trample
    // rotation vector (null: none). ground + groundLift > 0: the ground-aware tip clamp (GroundLift after each compose;
    // = the _ShrubGroundLift uniform of both computes, 0.5 x tipClearance; off for the hazel).
    public static void Step(ShrubData d, State st, Func<Vector3, Vector4> windAt, float dt, float time, bool reset,
                            Func<int, Vector3> trampleAt = null, ShrubGround.Grid ground = null, float groundLift = 0f, Snow snow = null)
    {
        bool clamp = ground != null && groundLift > 0f;
        ShrubWindResponse resp = d.Wind;   // the species' response (identity for the hazel)
        if (clamp && (reset || st.groundLifts == null || st.groundLifts.Length != d.Segments.Length))
        {
            st.groundLifts = new Vector3[d.Segments.Length];
            for (int i = 0; i < d.Segments.Length; i++) st.groundLifts[i] = RestLifts(d.Segments[i], ground, groundLift);
        }
        var segs = d.Segments;
        int n = segs.Length;
        if (st.snowEased == null || st.snowEased.Length != n) st.snowEased = new float[n];
        if (st.snowRate == null || st.snowRate.Length != n) st.snowRate = new float[n];
        float snowLoad = snow != null && snow.bends > 0f ? Math.Max(0f, snow.load) : 0f;
        // = CSStep's seedLoad (fix round 2): a plain reset starts from the far tree's eased load and rate
        float seedLoad = snowLoad, seedRate = 0f;
        if (snow != null && snow.bends > 0f && !snow.fromPose && snow.seedEased >= 0f) { seedLoad = snow.seedEased; seedRate = snow.seedRate; }
        bool far = snow != null && snow.farPose != null && !snow.fromPose;
        float draw = snow != null ? Mathf.Clamp01(snow.draw) : 1f;
        // 1: springs
        for (int i = 0; i < n; i++)
        {
            if (reset)
            {
                st.rot[i] = Vector3.zero; st.vel[i] = Vector3.zero; st.snowEased[i] = 0f; st.snowRate[i] = 0f;
                if (seedLoad > 0f)
                {
                    // = CSStep's seed (fix round 1): loaded and at the droop from the driven pose (hand-back) or the far pose
                    Vector4 q0r = snow.fromPose ? st.frames[i].q0 : snow.farPose != null ? snow.farPose[i].q0 : QIdentity;
                    if (!(Vector4.Dot(q0r, q0r) > 0.5f)) q0r = QIdentity;
                    Vector3 sd = SlotDroop(snow, seedLoad, q0r, segs[i], i, snow.fromPose ? 1f : snow.ramp);
                    st.snowEased[i] = seedLoad; st.snowRate[i] = seedRate;
                    st.rot[i] = Finite(sd) ? sd : Vector3.zero;
                }
                continue;
            }
            if (!(dt > 0f)) continue;
            var s = segs[i];
            Vector4 w = windAt(s.PointAt(0.5f));
            // into the segment's sprout frame (last step's composed q0, inverted), as CSStep
            Vector4 q0 = st.frames[i].q0;
            Vector4 q0inv = Vector4.Dot(q0, q0) > 0.5f ? new Vector4(-q0.x, -q0.y, -q0.z, q0.w) : QIdentity;
            Vector3 tr = trampleAt != null ? QRotate(q0inv, trampleAt(i)) : Vector3.zero;
            Vector3 target = SegmentTarget(s, QRotate(q0inv, new Vector3(w.x, w.y, w.z)), w.w, time, tr, resp);
            float maxLocal = MaxLocal;
            if (snowLoad > 0f || st.snowEased[i] > 0f)
            {
                // = CSStep: the eased load, then ShrubSnowDroop.Local relative to the sprout frame q0 (last step's)
                float eased = st.snowEased[i], rate = st.snowRate[i];
                SnowEaseStep(ref eased, ref rate, snowLoad, Math.Min(dt, MaxDt));
                st.snowEased[i] = eased; st.snowRate[i] = rate;
                Vector4 q0s = Vector4.Dot(q0, q0) > 0.5f ? q0 : QIdentity;
                Vector3 droop = SlotDroop(snow, eased, q0s, s, i, snow.fromPose ? 1f : snow.ramp);
                if (!Finite(droop)) droop = Vector3.zero;
                target += droop;
                maxLocal += droop.magnitude;
            }
            SpringStep(ref st.rot[i], ref st.vel[i], target, SegmentHz(s.level, s.wind.z) * resp.FrequencyAt(Mathf.Clamp(s.level, 0, 4)), Zeta[Mathf.Clamp(s.level, 0, 4)] * resp.damping, dt, maxLocal);
        }
        // 2: volumes, from last step's frames
        for (int v = 0; v < d.Volumes.Length; v++)
        {
            var vol = d.Volumes[v];
            int a = vol.attachSegment;
            Vector3 attachNow = MovePoint(st.frames[a], segs[a], vol.radii.w, segs[a].PointAt(vol.radii.w));
            if (reset && seedLoad > 0f && !snow.fromPose && snow.farPose != null)   // = CSStep's seed (fix round 1)
                attachNow = MovePoint(snow.farPose[a], segs[a], vol.radii.w, segs[a].PointAt(vol.radii.w));
            Vector4 w = windAt(vol.Centre);
            if (reset || !st.volInit[v])
            {
                st.volRot[v] = Vector3.zero; st.volVel[v] = Vector3.zero;
                st.volAttach[v] = attachNow; st.volAttachVel[v] = Vector3.zero; st.volInit[v] = true;
            }
            else if (dt > 0f)
            {
                float h = Mathf.Clamp(dt, 1e-4f, MaxDt);
                Vector3 velNow = (attachNow - st.volAttach[v]) / h;
                if (!Finite(velNow)) velNow = Vector3.zero;
                Vector3 acc = (velNow - st.volAttachVel[v]) / h;
                VolumeStep(ref st.volRot[v], ref st.volVel[v], vol.Centre - vol.AttachPoint, new Vector3(w.x, w.y, w.z), w.w, acc, dt);
                st.volAttach[v] = attachNow;
                st.volAttachVel[v] = velNow;
            }
        }
        // 3: compose parents first (the array is sorted by chain depth, so index order is a valid order)
        for (int j = 0; j < n; j++)
        {
            var s = segs[j];
            Frame old = st.frames[j];
            Vector4 q0;
            Vector3 pivot;
            if (s.parent < 0) { q0 = QIdentity; pivot = s.Pivot; }
            else
            {
                Frame pf = st.frames[s.parent];
                var ps = segs[s.parent];
                q0 = QNlerp(pf.q0, pf.q1, s.wind.w);
                pivot = MovePoint(pf, ps, s.wind.w, ps.PointAt(s.wind.w));
            }
            Vector3 volRot = st.segVolume[j] >= 0 ? st.volRot[st.segVolume[j]] * resp.leafGain : Vector3.zero;
            Vector4 q1 = QMul(q0, QFromRotVec(LocalRotation(st.rot[j], volRot, st.segDist[j])));
            if (clamp) q1 = GroundLift(q0, q1, pivot, s, ground, st.groundLifts[j]);
            if (far && draw < 1f)
            {
                // = CSStep (fix round 2): toward the far pose; children compose from this blended frame
                Frame ff = snow.farPose[j];
                q0 = ShrubSnowDroop.QBlend(ff.q0, q0, draw);
                q1 = ShrubSnowDroop.QBlend(ff.q1, q1, draw);
                pivot = Vector3.LerpUnclamped(ff.pivot, pivot, draw);
            }
            st.frames[j] = new Frame
            {
                q0 = q0, q1 = q1, pivot = pivot,
                q0Prev = reset ? q0 : old.q0, q1Prev = reset ? q1 : old.q1, pivotPrev = reset ? pivot : old.pivot,
            };
        }
    }
}
