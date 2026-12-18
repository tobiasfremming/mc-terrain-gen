// SPIKE (2026-10-29, throwaway exploration: "the movement looks robotic. how do we fix that?") - six opt-in layers that
// break the Wingwalker's metronomic, mechanical look, each its own strength so the user can A/B them in the lab
// (LivelySpikePanel: L toggles all, Shift+1..6 each). Not a finished component: no tests of its own beyond "the species'
// tests still pass with it on", values guessed, code kept in this file plus minimal hooks in CreatureSim / CreatureLegs
// (each marked SPIKE). A species without the LivelySpike module gets no runtime and ticks exactly as before.
//
//   1 Timing   per-step swing duration and stride jitter (+-stepJitter / strideJitter), a smooth wobble of the gait clock
//              (strideJitter), a fixed left/right asymmetry (sideBias): the gait stops being a metronome.
//   2 Swing    the foot's path: a small pull back before it lifts (anticipation), a stronger ease (slowIn: fast mid-swing,
//              slow at lift-off and before contact), a lift that peaks early and lowers slowly (soft placement), and a
//              reach past the landing point that settles back onto it (overshoot). Zero offset at lift-off and landing.
//   3 Pace     the speed command wobbles slowly (speedWobble at speedWobbleHz), brief hesitations every so often
//              (hesitateEvery / hesitateDepth), a little surge into turns (turnSurge).
//   4 Head     the head yaws toward the turn before the body does (headLeadDeg, headLeadGain), and looks around on its own:
//              quick saccade, then a hold (lookDeg / lookPitchDeg / lookEvery). A rotation of the joints ahead of the
//              front girdle about the neck joints: exact segment lengths, the legs untouched.
//   5 Breath   a slow heave of the chest (breathe m at scale 1, breatheHz), faster and deeper for a while after flying.
//   6 Weight   a limb landing hard (its foot's speed just before contact) dips its girdle (landDip), never the same twice
//              (landDipJitter). Through the grounding's clearance, like the support shift's sink.
// Planted feet stay where they are (every swing offset vanishes at lift-off and at landing; the body layers move the
// spine, the IK follows). Zero allocation per tick, main thread, deterministic per seed.
using System;
using UnityEngine;

namespace CreatureKit
{
    [Serializable]
    [Module("LivelySpike", CreatureModule.Locomotion, Summary = "SPIKE: less robotic walking - timing jitter, shaped swings, pace variation, head lead + look-around, breathing, landing weight. Opt-in strengths; lab: L / Shift+1..6.",
            Needs = "Walk", KitOnly = true)]
    public sealed class LivelySpike : CreatureModule
    {
        [Param(ParamUnit.Fraction, "1 timing: each swing's duration x 1 +- this (random per step)", Min = 0, Max = 0.5f, Example = "wingwalker 0.1")] public float stepJitter;
        [Param(ParamUnit.Fraction, "1 timing: each step's stride x 1 +- this (random per step), and the gait clock wobbles by it", Min = 0, Max = 0.5f)] public float strideJitter;
        [Param(ParamUnit.Fraction, "1 timing: right swings this much quicker, left ones slower (a fixed asymmetry)", Min = 0, Max = 0.3f)] public float sideBias;
        [Param(ParamUnit.Metres, "2 swing: the foot draws back this far before it swings forward (anticipation)")] public float anticipation;
        [Param(ParamUnit.Fraction, "2 swing: 0 = the smoothstep swing, 1 = a quintic one (faster mid-swing, slower lift-off and contact) with an early lift peak", Min = 0, Max = 1)] public float slowIn;
        [Param(ParamUnit.Metres, "2 swing: the foot reaches this far past its landing point and settles back onto it")] public float overshoot;
        [Param(ParamUnit.Fraction, "3 pace: the speed command x 1 +- this, a slow smooth wobble", Min = 0, Max = 0.5f)] public float speedWobble;
        [Param(ParamUnit.Hz, "3 pace: the wobble's frequency (0 = 0.25)")] public float speedWobbleHz;
        [Param(ParamUnit.Seconds, "3 pace: mean time between brief hesitations (0 = none)")] public float hesitateEvery;
        [Param(ParamUnit.Fraction, "3 pace: a hesitation slows the walk by this share", Min = 0, Max = 1)] public float hesitateDepth;
        [Param(ParamUnit.Fraction, "3 pace: the speed command x 1 + this in a full-rate turn (accelerating into it)", Min = 0, Max = 1)] public float turnSurge;
        [Param(ParamUnit.Degrees, "4 head: the head turns toward a turn at most this far ahead of the body")] public float headLeadDeg;
        [Param(ParamUnit.Fraction, "4 head: of the angle still to turn (0 = 0.6)", Min = 0, Max = 2)] public float headLeadGain;
        [Param(ParamUnit.Degrees, "4 head: look-around yaw (standing; walking 0.4 x this)")] public float lookDeg;
        [Param(ParamUnit.Degrees, "4 head: look-around pitch")] public float lookPitchDeg;
        [Param(ParamUnit.Seconds, "4 head: mean hold between glances (0 = 1.5)")] public float lookEvery;
        [Param(ParamUnit.Metres, "5 breath: the chest heaves this much")] public float breathe;
        [Param(ParamUnit.Hz, "5 breath: breaths per second at rest (0 = 0.3)")] public float breatheHz;
        [Param(ParamUnit.Fraction, "5 breath: right after a flight the rate x (1 + this) and the depth x (1 + 0.6 x this), easing back over ~8 s", Min = 0, Max = 4)] public float breatheAfterFlight;
        [Param(ParamUnit.Metres, "6 weight: a limb landing at the swing's usual speed dips its girdle about this far (faster: more)")] public float landDip;
        [Param(ParamUnit.Fraction, "6 weight: each dip x 1 +- this (random)", Min = 0, Max = 1)] public float landDipJitter;

        public override string Validate(in SpeciesCtx c)
        {
            if (stepJitter < 0f || strideJitter < 0f || sideBias < 0f || anticipation < 0f || slowIn < 0f || overshoot < 0f || speedWobble < 0f
                || hesitateEvery < 0f || hesitateDepth < 0f || turnSurge < 0f || headLeadDeg < 0f || lookDeg < 0f || lookPitchDeg < 0f
                || breathe < 0f || breatheAfterFlight < 0f || landDip < 0f || landDipJitter < 0f)
                return "LivelySpike: every amount must be >= 0";
            return null;
        }

        public static LivelySpike Of(CreatureSpecies runtime)
        {
            var mods = KitView.Modules(runtime);
            for (int i = 0; i < mods.Count; i++) if (mods[i] is LivelySpike k) return k;
            return null;
        }
    }
}

// SPIKE: the per-individual runtime of CreatureKit.LivelySpike (CreatureSim builds one when the species has the module).
internal sealed class LivelyRuntime
{
    // The lab's A/B switches (LivelySpikePanel), shared by every individual: Master off = every layer eases out.
    public enum Feature { Timing = 0, Swing = 1, Pace = 2, Head = 3, Breath = 4, Weight = 5 }
    public const int FeatureCount = 6;
    public static bool Master = true;
    public static readonly bool[] Enabled = { true, true, true, true, true, true };
    public static bool On(Feature f) => Master && Enabled[(int)f];

    readonly CreatureKit.LivelySpike m;
    readonly CreatureSpecies sp;
    readonly int seed, n, headK, neckBase;
    readonly float size, T;
    readonly int[] girdles;
    readonly float[] swingRate, strideK;   // per leg, rolled at each lift-off
    readonly bool[] wasPlanted;
    readonly Vector3[] prevFoot;
    readonly float[] dipY, dipV;           // per girdle: the landing dip spring (m, + up)
    readonly int[] legGirdle;              // per leg: its girdle's index (-1 = none)
    readonly float[] breathProfile;        // per joint 0..1
    public readonly float[] Lift;          // per joint: metres the next grounding adds to the clearance (<- breath + dips)
    int rolls;
    float t;                               // own clock (s)
    float nextHesitate, hesitateAt = -1f;
    float turnFrac;                        // smoothed |turn| share
    float yaw, yawV, pitch, pitchV;        // the head's look (deg) and rates
    float lookYaw, lookPitch, nextLook;
    float breathPhase, exertion;
    bool primed;

    internal float HeadYaw => yaw;          // diagnostics

    internal LivelyRuntime(CreatureKit.LivelySpike m, CreatureSpecies sp, int seed, int[] girdles, int headK, float size, float timeScale)
    {
        this.m = m; this.sp = sp; this.seed = seed * 7919 + 17; this.girdles = girdles; this.headK = headK;
        n = sp.JointCount; this.size = size; T = timeScale;
        neckBase = girdles.Length > 0 ? girdles[0] : 0;
        int c = sp.legs.Length;
        swingRate = new float[c]; strideK = new float[c];
        for (int l = 0; l < c; l++) { swingRate[l] = 1f; strideK[l] = 1f; }
        wasPlanted = new bool[c]; prevFoot = new Vector3[c];
        legGirdle = new int[c];
        for (int l = 0; l < c; l++)
        {
            legGirdle[l] = -1;
            for (int g = 0; g < girdles.Length; g++) if (sp.legs[l].attachJoint == girdles[g]) legGirdle[l] = g;
        }
        dipY = new float[girdles.Length]; dipV = new float[girdles.Length];
        Lift = new float[n];
        // the chest: from just ahead of the front girdle to ~60 % of the way to the hips, peaking a third of the way
        breathProfile = new float[n];
        if (girdles.Length > 0)
        {
            int a = Mathf.Max(0, girdles[0] - 2);
            int b = girdles.Length > 1 ? girdles[0] + Mathf.Max(2, Mathf.RoundToInt(0.6f * (girdles[1] - girdles[0]))) : Mathf.Min(n - 1, girdles[0] + 4);
            float peak = girdles.Length > 1 ? girdles[0] + (girdles[1] - girdles[0]) / 3f : girdles[0] + 1;
            for (int i = a; i <= b && i < n; i++)
            {
                float u = i <= peak ? (i - a) / Mathf.Max(1e-3f, peak - a) : (b - i) / Mathf.Max(1e-3f, b - peak);
                u = Mathf.Clamp01(u);
                breathProfile[i] = u * u * (3f - 2f * u);
            }
        }
        nextHesitate = Gap(m.hesitateEvery);
        nextLook = 0.3f * T;
        breathPhase = Rand(91);
    }

    internal void Reset()
    {
        Array.Clear(dipY, 0, dipY.Length); Array.Clear(dipV, 0, dipV.Length); Array.Clear(Lift, 0, n);
        yaw = yawV = pitch = pitchV = 0f; primed = false; hesitateAt = -1f; turnFrac = 0f;
    }

    // ---- deterministic randomness, no allocation ----
    static float Hash01(int a, int b)
    {
        unchecked
        {
            uint h = (uint)a * 0x9E3779B1u ^ (uint)b * 0x85EBCA77u;
            h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
            return (h & 0xFFFFFF) / 16777216f;
        }
    }
    float Rand(int salt) => Hash01(seed + salt * 1013, rolls++);
    float Signed(int salt) => 2f * Rand(salt) - 1f;
    // smooth 1D value noise in -1..1
    float Noise(float x, int salt)
    {
        int i = Mathf.FloorToInt(x);
        float f = x - i;
        float a = 2f * Hash01(seed + salt, i) - 1f, b = 2f * Hash01(seed + salt, i + 1) - 1f;
        f = f * f * (3f - 2f * f);
        return a + (b - a) * f;
    }
    float Gap(float every) => every > 0f ? t + every * T * (0.5f + Rand(5)) : float.PositiveInfinity;

    static void Spring(ref float x, ref float v, float target, float w, float z, float dt)
    {
        v += (w * w * (target - x) - 2f * z * w * v) * dt;
        x += v * dt;
    }

    // ================================================================ 1 timing (CreatureLegs)

    // At lift-off: rolls this step's swing rate; returns its stride factor (x the landing's overshoot distance).
    internal float OnStepStart(int l)
    {
        if (!On(Feature.Timing)) { swingRate[l] = 1f; strideK[l] = 1f; return 1f; }
        float side = sp.legs[l].side;
        float bias = side > 0f ? 1f + m.sideBias : side < 0f ? 1f - m.sideBias : 1f;
        swingRate[l] = bias / (1f + m.stepJitter * Signed(11));
        strideK[l] = 1f + m.strideJitter * Signed(13);
        return strideK[l];
    }

    internal float SwingRate(int l) => On(Feature.Timing) ? swingRate[l] : 1f;

    // x the gait clock's advance: a slow wobble of the stride (about one value per cycle)
    internal float ClockRate => On(Feature.Timing) && m.strideJitter > 0f ? 1f / (1f + 0.6f * m.strideJitter * Noise(t / (1.1f * T), 23)) : 1f;

    // ================================================================ 2 swing (CreatureLegs)

    internal bool Shaping => On(Feature.Swing);

    // the swing's ease: smoothstep (sm) toward a quintic by slowIn
    internal float Ease(float tt, float sm)
    {
        float q = tt * tt * tt * (tt * (6f * tt - 15f) + 10f);
        return sm + (q - sm) * m.slowIn;
    }

    // the lift's profile: sin(pi t) toward one that peaks early (t ~ 0.4) and lowers slowly
    internal float LiftShape(float tt)
    {
        float s = Mathf.Sin(Mathf.PI * tt);
        float e = Mathf.Sin(Mathf.PI * Mathf.Pow(Mathf.Clamp01(tt), 0.75f));
        return s + (e - s) * m.slowIn;
    }

    // the foot's offset along its travel: back before the lift, past the landing then settling (0 at t = 0 and 1)
    internal Vector3 SwingOffset(float tt, Vector3 from, Vector3 to, Vector3 up, float scale)
    {
        Vector3 d = to - from;
        d -= up * Vector3.Dot(d, up);
        float len = d.magnitude;
        if (len < 1e-4f) return Vector3.zero;
        d /= len;
        float o = 0f;
        if (tt < 0.25f) o -= m.anticipation * Mathf.Sin(Mathf.PI * tt / 0.25f);
        if (tt > 0.65f) o += m.overshoot * Mathf.Sin(Mathf.PI * (tt - 0.65f) / 0.35f);
        return d * (o * scale * Mathf.Min(1f, len / (0.3f * scale)));   // a tidy-up shuffle gets less of it
    }

    // ================================================================ 3 pace (CreatureSim, before the speed goal)

    // x the walking top speed; turnAngle: the angle still to turn (deg, unsigned), turnRate: the species' (deg/s)
    internal float SpeedFactor(float dt, float turnAngle)
    {
        if (!On(Feature.Pace)) return 1f;
        float hz = m.speedWobbleHz > 0f ? m.speedWobbleHz : 0.25f;
        float f = 1f + m.speedWobble * Noise(t * hz / T, 31);
        // a brief hesitation: eased down and back up over ~0.6 s x sqrt scale
        if (hesitateAt < 0f && t >= nextHesitate) hesitateAt = t;
        if (hesitateAt >= 0f)
        {
            float dur = 0.6f * T * (0.7f + 0.6f * Hash01(seed + 37, Mathf.FloorToInt(hesitateAt * 10f)));
            float u = (t - hesitateAt) / dur;
            if (u >= 1f) { hesitateAt = -1f; nextHesitate = Gap(m.hesitateEvery); }
            else { float s = Mathf.Sin(Mathf.PI * u); f *= 1f - m.hesitateDepth * s * s; }
        }
        float want = Mathf.Clamp01(turnAngle / 45f);
        turnFrac += (want - turnFrac) * (1f - Mathf.Exp(-dt / (0.3f * T)));
        f *= 1f + m.turnSurge * turnFrac;
        return f;
    }

    // ================================================================ per sub-step (CreatureSim, after the body wave)

    // Advances the clocks, the look, the breath and the landing dips; turns the head (joints ahead of the front girdle);
    // fills Lift for the next grounding. turnSigned: the signed angle from the heading to the target (deg); held: not
    // walking on its own (a flyer off the ground).
    internal void Step(float dt, Vector3[] joints, Vector3[] up, Vector3 heading, LegState[] legs, float speed, float turnSigned, bool held)
    {
        t += dt;
        float topSpeed = sp.speed * T;
        float walk = topSpeed > 1e-4f ? Mathf.Clamp01(speed / (0.3f * topSpeed)) : 0f;

        // ---- 6 weight: dips at hard plants
        bool weight = On(Feature.Weight) && !held && m.landDip > 0f;
        float vRef = 4f * Mathf.Max(1e-3f, topSpeed);
        float wd = 2f * Mathf.PI * 3.5f / T;
        for (int l = 0; l < legs.Length; l++)
        {
            bool planted = !(legs[l].stepping && legs[l].stepT >= 0f);
            if (primed && planted && !wasPlanted[l] && weight && legGirdle[l] >= 0 && !sp.legs[l].feeler)
            {
                float v = (legs[l].foot - prevFoot[l]).magnitude / Mathf.Max(1e-5f, dt);
                float hard = Mathf.Clamp(v / vRef, 0.3f, 2f) * (1f + m.landDipJitter * Signed(41));
                dipV[legGirdle[l]] -= m.landDip * size * wd * hard;
            }
            wasPlanted[l] = planted;
            prevFoot[l] = legs[l].foot;
        }
        primed = true;
        for (int g = 0; g < dipY.Length; g++) Spring(ref dipY[g], ref dipV[g], 0f, wd, 0.45f, dt);

        // ---- 5 breath
        if (held) exertion = 1f;
        else exertion *= Mathf.Exp(-dt / (8f * T));
        float bhz = (m.breatheHz > 0f ? m.breatheHz : 0.3f) * (1f + m.breatheAfterFlight * exertion) / T;
        breathPhase += bhz * dt;
        if (breathPhase > 1f) breathPhase -= 1f;
        // inhale 40 % of the cycle, exhale the rest (eased both ways)
        float bp = breathPhase < 0.4f ? breathPhase / 0.4f : 1f - (breathPhase - 0.4f) / 0.6f;
        bp = bp * bp * (3f - 2f * bp);
        float breath = On(Feature.Breath) && !held ? m.breathe * size * (1f + 0.6f * m.breatheAfterFlight * exertion) * bp : 0f;

        // ---- Lift: breath + dips spread over +-4 joints around each girdle
        for (int i = 0; i < n; i++) Lift[i] = breath * breathProfile[i];
        for (int g = 0; g < girdles.Length; g++)
        {
            if (dipY[g] == 0f) continue;
            int j = girdles[g];
            for (int i = Mathf.Max(0, j - 4); i <= Mathf.Min(n - 1, j + 4); i++)
            {
                float u = 1f - Mathf.Abs(i - j) / 5f;
                Lift[i] += dipY[g] * u * u * (3f - 2f * u);
            }
        }

        // ---- 4 head: lead + look-around
        bool headOn = On(Feature.Head) && !held;
        float gain = m.headLeadGain > 0f ? m.headLeadGain : 0.6f;
        float lead = headOn ? Mathf.Clamp(turnSigned * gain, -m.headLeadDeg, m.headLeadDeg) * walk : 0f;
        if (t >= nextLook)
        {
            // a new glance: somewhere else, mostly ahead; sometimes back to straight ahead
            bool centre = Rand(51) < 0.3f;
            lookYaw = centre ? 0f : m.lookDeg * Signed(53);
            lookPitch = centre ? 0f : m.lookPitchDeg * Signed(55);
            float every = m.lookEvery > 0f ? m.lookEvery : 1.5f;
            nextLook = t + every * T * (0.4f + 1.2f * Rand(57));
        }
        float lookK = headOn ? Mathf.Lerp(1f, 0.4f, walk) : 0f;
        float wy = 2f * Mathf.PI * 4f / T;   // the saccade: quick, nearly critically damped
        Spring(ref yaw, ref yawV, lead + lookYaw * lookK, wy, 0.85f, dt);
        Spring(ref pitch, ref pitchV, lookPitch * lookK, wy, 0.85f, dt);
        if ((Mathf.Abs(yaw) > 1e-3f || Mathf.Abs(pitch) > 1e-3f) && neckBase > 0) TurnHead(joints, up, heading);
    }

    // The yaw spread over the neck joints (more toward the head), the pitch at the head's joint and the neck's base.
    // Each pivot's yaw stays within the bend the chain leaves it (2026-10-30, Wingwalker MaxBend: the look and the lead
    // were added on top of a neck already at its bend limit in a tight turn - 27 deg at the head/neck seam, limit 12 -
    // and the seam's skin turned inside out): joint p bends at most sp.joints[p + 1].bendLimitDeg sideways (the chain's
    // cone, CreatureSim.Chain); a bend already past it is only ever turned back. The yaw a pivot cannot take passes on
    // to the pivots nearer the head (unconstrained: the same spread as before).
    void TurnHead(Vector3[] joints, Vector3[] up, Vector3 heading)
    {
        int hj = Mathf.Clamp(headK > 0 ? headK - 1 : 1, 1, neckBase);
        int pivots = neckBase - hj + 1;
        float wsum = 0f;
        for (int k = 0; k < pivots; k++) wsum += 1f + k;
        float left = yaw;
        for (int p = neckBase; p >= hj; p--)
        {
            int k = neckBase - p;                       // 0 at the neck's base
            float a = left * (1f + k) / wsum;
            wsum -= 1f + k;
            float b = p == hj ? 0.7f * pitch : p == neckBase ? 0.3f * pitch : 0f;
            Vector3 u = up[p];
            Vector3 f = joints[p - 1] - joints[p];
            f -= u * Vector3.Dot(f, u);
            f = f.sqrMagnitude > 1e-12f ? f.normalized : heading;
            if (p + 1 < n && !sp.joints[p + 1].rigid)
            {
                Vector3 g = joints[p] - joints[p + 1];
                g -= u * Vector3.Dot(g, u);
                if (g.sqrMagnitude > 1e-12f)
                {
                    float bend = Vector3.SignedAngle(g, f, u), lim = sp.joints[p + 1].SideLimitDeg;
                    a = Mathf.Clamp(a, Mathf.Min(0f, -lim - bend), Mathf.Max(0f, lim - bend));
                }
            }
            left -= a;
            Vector3 r = Vector3.Cross(u, f);
            Quaternion q = Quaternion.AngleAxis(a, u) * Quaternion.AngleAxis(-b, r);   // + pitch = up
            Vector3 c = joints[p];
            for (int i = p - 1; i >= 0; i--) joints[i] = c + q * (joints[i] - c);
        }
    }
}
