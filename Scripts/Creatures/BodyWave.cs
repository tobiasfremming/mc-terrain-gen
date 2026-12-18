using UnityEngine;

// The body wave (species BodyWave: the kit's Walk.followHz > 0; Wingwalker's walk; off = every other species, nothing of
// this runs): a pose layer on the displayed spine (CreatureSim.Joints, after the gait sway, before the frames and the legs)
// that makes every step travel through the body.
//   At each girdle a damped spring (followHz x 1/sqrt scale, followDamping) per channel: sideways toward the girdle's
//   planted side (supportShift x the eased support side of the support shift, x the walking speed's fade) and kicked away from a limb the moment it
//   lifts (kickPush: an impulse, so the trunk swings over, overshoots and settles); up/down kicked down when a limb plants
//   (it takes the weight) and up when one lifts (the push-off, supportHeave); one whole-body forward spring kicked by each
//   lift (kKickSurge x kickPush). The hips take supportHipShare of all of it, like the support shift.
//   The neck and the tail follow: kStages springs each (the same frequency and damping), evenly spaced from the girdle to
//   the head's back (the rigid head's last joint, else joint 0) and from the last girdle to the tail tip, each driven by
//   the one before it toward the girdle - so the neck and head follow the shoulders a beat behind with an overshoot (head
//   bob and sway), the tail the hips. They follow the girdle's whole motion: its spring plus the support shift's sink that
//   the grounding already put in the path (subtracted again where the path holds it, so the neck is not dragged down
//   twice). The head keeps a soft aim: followHeadAim 1 = the rigid head translates with the neck's end (no nod), 0 = it
//   carries on the neck's slope.
// The joints are rebuilt outward from the frontmost girdle: each segment keeps its exact length and turns toward its
// offset difference, the turn it adds to a joint's bend within what the joint's bend limit leaves free (none at a rigid
// joint or one already at its limit: there the neighbours carry it). The path (steering, containment, the follow-the-leader chain) is not touched. Driven by the feet's
// actual contact, so a pause settles and a turn carries its steps; out (springs settle to 0, no kicks) while a flyer
// launches, flies or touches down. Zero allocation per tick.
// The tail swing (species TailSwing: Walk.tailSwing* > 0; the user: "let the creature wave the tail around while walking"):
//   added to the tail's offsets (behind the rearmost girdle) before the rebuild, so it keeps the exact lengths and the bend
//   slack too. Walking, a side-to-side wave on the clocked gait's clock - one swing each way per cycle, the base swinging
//   away from the hips' sway (furthest left while the left hind limb is mid-swing: the hips are then over the planted right
//   one), the wave reaching the tip tailSwingLag cycles later, its amplitude growing as s^kTailPow along the tail (s 0 at the
//   girdle, 1 at the tip; tailSwing at the tip), the tip lifting tailSwingLift x s^2 at each swing's end. Amplitude and
//   phase wobble smoothly (tailSwingJitter; two incommensurate sines, phases hashed from the individual's seed). Eased in with
//   the walking speed's fade (kTailEase); standing, a slow free sway (tailIdleSwing at tailIdleHz) takes over; both ease out
//   while held off the ground (a flyer's launch, flight, touchdown).
internal sealed class BodyWave
{
    const int kStages = 3;          // follow springs on the neck and on the tail
    const float kKickSurge = 0.3f;  // the forward share of a lift-off's push (x kickPush)
    const float kDefaultDamping = 0.45f;
    const float kTailPow = 1.5f;       // the tail swing's amplitude along the tail: s^kTailPow (the tip swings most)
    const float kTailEase = 0.35f;     // s x sqrt scale: the walk / idle / held weights' ease
    const float kDefaultTailLag = 0.3f, kDefaultIdleHz = 0.25f;

    readonly CreatureSpecies sp;
    readonly int n, headJoint;
    readonly int[] girdles;
    readonly int[] neckAt, tailAt;           // the stages' joints
    readonly float[] gLat, gLatV, gY, gYV;   // per girdle: its springs (local m, + right / + up) and rates
    readonly float[] nLat, nLatV, nY, nYV;   // neck stages
    readonly float[] tLat, tLatV, tY, tYV;   // tail stages
    float fwd, fwdV;                         // the whole body's forward spring
    readonly float[] lat, vert;              // per joint: the layer's local offset (m)
    readonly float[] applied;                // the support sink the path holds now (the last sub-step's supportLift)
    readonly bool[] wasPlanted;
    readonly Vector3[] src;                  // scratch: the joints before the layer
    bool primed;
    // tail swing (null legs or tailSwing 0: the walking swing is off)
    CreatureLegs legs;
    float tailRef;                           // the clock phase at which the tail's base is furthest left
    float tailTime, idlePhase, walkW, groundW = 1f;
    readonly float noiseA, noiseB, noiseC, noiseD;

    // diagnostics (tests): the tail swing's weights - walking (0..1, the eased speed fade) and on the ground (0..1)
    internal float TailWalkWeight => walkW;

    // diagnostics (tests): the frontmost girdle's lateral spring (m, + right) and its height spring (m)
    internal float GirdleLateral => girdles.Length > 0 ? gLat[0] : 0f;
    internal float GirdleHeave => girdles.Length > 0 ? gY[0] : 0f;

    internal BodyWave(CreatureSpecies sp, int[] girdles, int headK, int seed = 0)
    {
        noiseA = CreatureSim.Hash01(seed, 101); noiseB = CreatureSim.Hash01(seed, 102);
        noiseC = CreatureSim.Hash01(seed, 103); noiseD = CreatureSim.Hash01(seed, 104);
        idlePhase = CreatureSim.Hash01(seed, 105);
        this.sp = sp; this.girdles = girdles; n = sp.JointCount;
        headJoint = headK > 0 ? headK - 1 : 0;
        int G = girdles.Length;
        gLat = new float[G]; gLatV = new float[G]; gY = new float[G]; gYV = new float[G];
        nLat = new float[kStages]; nLatV = new float[kStages]; nY = new float[kStages]; nYV = new float[kStages];
        tLat = new float[kStages]; tLatV = new float[kStages]; tY = new float[kStages]; tYV = new float[kStages];
        neckAt = new int[kStages]; tailAt = new int[kStages];
        int a = G > 0 ? girdles[0] : 0, b = G > 0 ? girdles[G - 1] : 0;
        for (int s = 0; s < kStages; s++)
        {
            neckAt[s] = Mathf.Clamp(Mathf.RoundToInt(a - (a - headJoint) * (s + 1) / (float)kStages), 0, n - 1);
            tailAt[s] = Mathf.Clamp(Mathf.RoundToInt(b + (n - 1 - b) * (s + 1) / (float)kStages), 0, n - 1);
        }
        lat = new float[n]; vert = new float[n]; applied = new float[n];
        wasPlanted = new bool[sp.legs.Length];
        src = new Vector3[n];
    }

    // The tail swing's clock: the gait's (clocked gait only), referenced to the rearmost girdle's left limb - its lift-off
    // slot plus half its swing is when the hips stand over the right limb, so the tail's base swings left.
    internal void BindLegs(CreatureLegs l)
    {
        legs = l != null && l.Clocked && sp.tailSwing > 0f ? l : null;
        if (legs == null || girdles.Length == 0) return;
        int gb = girdles[girdles.Length - 1];
        LegSpec[] specs = sp.legs;
        for (int k = 0; k < specs.Length; k++)
            if (specs[k].attachJoint == gb && !specs[k].feeler && specs[k].side < 0f)
            {
                tailRef = legs.ClockSlot(k) + 0.5f * (1f - sp.ClockDuty);
                break;
            }
    }

    internal void Reset()
    {
        walkW = 0f; groundW = 1f;
        System.Array.Clear(gLat, 0, gLat.Length); System.Array.Clear(gLatV, 0, gLatV.Length);
        System.Array.Clear(gY, 0, gY.Length); System.Array.Clear(gYV, 0, gYV.Length);
        System.Array.Clear(nLat, 0, kStages); System.Array.Clear(nLatV, 0, kStages); System.Array.Clear(nY, 0, kStages); System.Array.Clear(nYV, 0, kStages);
        System.Array.Clear(tLat, 0, kStages); System.Array.Clear(tLatV, 0, kStages); System.Array.Clear(tY, 0, kStages); System.Array.Clear(tYV, 0, kStages);
        System.Array.Clear(applied, 0, n);
        fwd = 0f; fwdV = 0f; primed = false;
    }

    static void Spring(ref float x, ref float v, float target, float w, float z, float dt)
    {
        v += (w * w * (target - x) - 2f * z * w * v) * dt;   // semi-implicit Euler
        x += v * dt;
    }

    // joints: the displayed spine (moved in place); up: each joint's up; supportSignal / supportLift: the support shift's
    // eased side per girdle and the sink it just computed (null = off); fade: the walking speed's 0..1.
    internal void Apply(float dt, Vector3[] joints, Vector3[] up, Vector3 heading, LegState[] legState,
                        float[] supportSignal, float[] supportLift, bool held, float fade, float size, float timeScale)
    {
        int G = girdles.Length;
        if (G == 0) return;
        bool swing = sp.TailSwing;
        if (!sp.BodyWave && !swing) return;
        float w = 2f * Mathf.PI * sp.followHz / timeScale;
        float z = sp.followDamping > 0f ? sp.followDamping : kDefaultDamping;
        float share = Mathf.Clamp01(sp.supportHipShare);
        float kick = held ? 0f : fade;
        LegSpec[] specs = sp.legs;

        // girdle springs: targets, then the lift-off / plant kicks
        for (int g = 0; g < G; g++)
        {
            int j = girdles[g];
            float a = g == 0 ? 1f : share;
            float target = !held && supportSignal != null ? sp.supportShift * size * a * supportSignal[g] * fade : 0f;   // standing: no slide (a tidy-up step does not throw the chest)
            float dLatV = 0f, dYV = 0f;
            for (int l = 0; l < specs.Length; l++)
            {
                LegSpec s = specs[l];
                if (s.attachJoint != j || s.feeler) continue;
                bool planted = !(legState[l].stepping && legState[l].stepT >= 0f);
                if (primed && planted != wasPlanted[l] && kick > 0f)
                {
                    if (!planted)
                    {
                        // push-off: shoved away from the lifting limb, up and a little forward
                        dLatV -= Mathf.Sign(s.side) * sp.kickPush * size * a * w * kick;
                        dYV += sp.supportHeave * size * a * w * kick;
                        fwdV += kKickSurge * sp.kickPush * size * a * w * kick;
                    }
                    else dYV -= sp.supportHeave * size * a * w * kick;   // it takes the weight: the girdle dips
                }
                wasPlanted[l] = planted;
            }
            gLatV[g] += dLatV; gYV[g] += dYV;
            Spring(ref gLat[g], ref gLatV[g], target, w, z, dt);
            Spring(ref gY[g], ref gYV[g], 0f, w, z, dt);
        }
        primed = true;
        Spring(ref fwd, ref fwdV, 0f, w, z, dt);

        // the follow stages: each toward the one before it (stage 0's driver: the girdle's whole motion, sink included)
        int ga = girdles[0], gb = girdles[G - 1];
        float driveLat = gLat[0], driveY = gY[0] + applied[ga];
        for (int s = 0; s < kStages; s++)
        {
            Spring(ref nLat[s], ref nLatV[s], driveLat, w, z, dt);
            Spring(ref nY[s], ref nYV[s], driveY, w, z, dt);
            driveLat = nLat[s]; driveY = nY[s];
        }
        driveLat = gLat[G - 1]; driveY = gY[G - 1] + applied[gb];
        for (int s = 0; s < kStages; s++)
        {
            Spring(ref tLat[s], ref tLatV[s], driveLat, w, z, dt);
            Spring(ref tY[s], ref tYV[s], driveY, w, z, dt);
            driveLat = tLat[s]; driveY = tY[s];
        }

        // the profile (whole motion first, then the path's own sink taken out)
        for (int i = 0; i < n; i++) { lat[i] = 0f; vert[i] = 0f; }
        lat[ga] = gLat[0]; vert[ga] = gY[0] + applied[ga];
        int prev = ga; float pl = lat[ga], pv = vert[ga];
        for (int s = 0; s < kStages; s++)
        {
            int c = neckAt[s];
            for (int i = prev - 1; i >= c; i--)
            {
                float t = prev == c ? 1f : (prev - i) / (float)(prev - c);
                t = t * t * (3f - 2f * t);
                lat[i] = pl + (nLat[s] - pl) * t; vert[i] = pv + (nY[s] - pv) * t;
            }
            prev = c; pl = nLat[s]; pv = nY[s];
        }
        if (headJoint > 0 && headJoint + 1 < n)
        {
            // the head: the neck's end carried on its slope by (1 - aim)
            float k = 1f - Mathf.Clamp01(sp.followHeadAim);
            float sl = lat[headJoint] - lat[headJoint + 1], sv = vert[headJoint] - vert[headJoint + 1];
            for (int i = headJoint - 1; i >= 0; i--)
            {
                lat[i] = lat[headJoint] + k * sl * (headJoint - i);
                vert[i] = vert[headJoint] + k * sv * (headJoint - i);
            }
        }
        for (int g = 1; g < G; g++)
        {
            int j0 = girdles[g - 1], j1 = girdles[g];
            float l0 = gLat[g - 1], v0 = gY[g - 1] + applied[j0], l1 = gLat[g], v1 = gY[g] + applied[j1];
            for (int i = j0 + 1; i <= j1; i++)
            {
                float t = (i - j0) / (float)(j1 - j0);
                t = t * t * (3f - 2f * t);
                lat[i] = l0 + (l1 - l0) * t; vert[i] = v0 + (v1 - v0) * t;
            }
        }
        prev = gb; pl = lat[gb]; pv = vert[gb];
        for (int s = 0; s < kStages; s++)
        {
            int c = tailAt[s];
            for (int i = prev + 1; i <= c; i++)
            {
                float t = prev == c ? 1f : (i - prev) / (float)(c - prev);
                t = t * t * (3f - 2f * t);
                lat[i] = pl + (tLat[s] - pl) * t; vert[i] = pv + (tY[s] - pv) * t;
            }
            prev = c; pl = tLat[s]; pv = tY[s];
        }
        if (swing) TailSwing(dt, held, fade, size, timeScale, gb);
        for (int i = 0; i < n; i++) vert[i] -= applied[i];

        // rebuild outward from the frontmost girdle, every segment its own length, turned toward its offset difference;
        // the turn a joint adds to its bend is limited to what the bend limit leaves free there (none at a rigid joint)
        System.Array.Copy(joints, src, n);
        Vector3 Offset(int i)
        {
            Vector3 f = i > 0 ? src[i - 1] - src[i] : heading;
            Vector3 u = up[i];
            f -= u * Vector3.Dot(f, u);
            f = f.sqrMagnitude > 1e-12f ? f.normalized : heading;
            Vector3 r = Vector3.Cross(u, f);
            return r * lat[i] + u * vert[i];
        }
        Quaternion Turn(Vector3 v, Vector3 dOff)
        {
            Vector3 d = v + dOff;
            return v.sqrMagnitude > 1e-18f && d.sqrMagnitude > 1e-18f ? Quaternion.FromToRotation(v, d) : Quaternion.identity;
        }
        // the bend limit's slack at joint j (between segments j-1..j and j..j+1), after the bend the joints already have
        float Slack(int j)
        {
            if (j <= 0 || j >= n - 1 || sp.joints[j].rigid) return 0f;
            return Mathf.Max(0f, sp.joints[j].bendLimitDeg - Vector3.Angle(src[j - 1] - src[j], src[j] - src[j + 1]));
        }
        Quaternion Limit(Quaternion q, Quaternion prevQ, float slack)
        {
            float ang = Quaternion.Angle(prevQ, q);
            return ang > slack ? Quaternion.Slerp(prevQ, q, slack / ang) : q;
        }
        Vector3 surge = heading * fwd;
        Vector3 oa = Offset(ga);
        joints[ga] = src[ga] + oa + surge;
        // the first segment behind the anchor sets the reference both ways
        Quaternion back0 = ga + 1 < n ? Turn(src[ga + 1] - src[ga], Offset(ga + 1) - oa) : Quaternion.identity;
        Vector3 oPrev = oa;
        Quaternion qPrev = back0;
        for (int i = ga - 1; i >= 0; i--)
        {
            if (i < headJoint && headJoint < ga)
            {
                // the rigid head turns as one body: its chord toward its offsets, the turn at the head/neck seam within
                // the seam's slack (2026-10-30, Wingwalker MaxBend: turned segment by segment, each within its own 5 deg,
                // the head bent up to 5 deg per joint; the frames then laid the rigid head along its chord, and the chord
                // stood 7 deg past the neck's limit at the seam in a tight circle - the seam's skin turned inside out)
                Vector3 vh = src[0] - src[headJoint];
                Quaternion qh = Limit(Turn(vh, Offset(0) - oPrev), qPrev, Slack(headJoint));
                for (int h = headJoint - 1; h >= 0; h--) joints[h] = joints[headJoint] + qh * (src[h] - src[headJoint]);
                break;
            }
            Vector3 o = Offset(i);
            Vector3 v = src[i] - src[i + 1];
            Quaternion q = Limit(Turn(v, o - oPrev), qPrev, Slack(i + 1));
            joints[i] = joints[i + 1] + q * v;
            oPrev = o; qPrev = q;
        }
        oPrev = oa; qPrev = back0;
        for (int i = ga + 1; i < n; i++)
        {
            Vector3 o = Offset(i);
            Vector3 v = src[i] - src[i - 1];
            Quaternion q = i == ga + 1 ? back0 : Limit(Turn(v, o - oPrev), qPrev, Slack(i - 1));
            joints[i] = joints[i - 1] + q * v;
            oPrev = o; qPrev = q;
        }
        // the path holds this sub-step's sink from the next grounding on
        if (supportLift != null) System.Array.Copy(supportLift, applied, n);
    }

    // The tail swing's offsets, added to lat / vert behind the rearmost girdle gb (see the header).
    void TailSwing(float dt, bool held, float fade, float size, float timeScale, int gb)
    {
        int len = n - 1 - gb;
        if (len < 1) return;
        float k = 1f - Mathf.Exp(-dt / (kTailEase * timeScale));
        walkW += ((legs != null && !held ? fade : 0f) - walkW) * k;
        // held (a flyer launching, flying, touching down; a run boost): the whole swing eases out
        groundW += ((held ? 0f : 1f) - groundW) * k;
        tailTime += dt / timeScale;
        float hz = sp.tailIdleHz > 0f ? sp.tailIdleHz : kDefaultIdleHz;
        idlePhase += dt * hz / timeScale;
        idlePhase -= Mathf.Floor(idlePhase);
        float jit = Mathf.Clamp01(sp.tailSwingJitter);
        float t = tailTime;
        float nAmp = 0.6f * Mathf.Sin(2f * Mathf.PI * (0.13f * t + noiseA)) + 0.4f * Mathf.Sin(2f * Mathf.PI * (0.29f * t + noiseB));
        float nPh = 0.6f * Mathf.Sin(2f * Mathf.PI * (0.11f * t + noiseC)) + 0.4f * Mathf.Sin(2f * Mathf.PI * (0.23f * t + noiseD));
        float amp = 1f + jit * nAmp, shift = 0.25f * jit * nPh;
        float lag = sp.tailSwingLag > 0f ? sp.tailSwingLag : kDefaultTailLag;
        float walkA = sp.tailSwing * size * amp * walkW * groundW, liftA = sp.tailSwingLift * size * amp * walkW * groundW;
        float idleA = sp.tailIdleSwing * size * amp * (1f - walkW) * groundW;
        float clock = legs != null ? legs.ClockPhase - tailRef + shift : 0f;
        for (int i = gb + 1; i < n; i++)
        {
            float s = (i - gb) / (float)len;
            float prof = Mathf.Pow(s, kTailPow);
            // base furthest left (lat < 0) at clock == tailRef: -cos
            float cw = Mathf.Cos(2f * Mathf.PI * (clock - lag * s));
            float ci = Mathf.Sin(2f * Mathf.PI * (idlePhase + shift - lag * s));
            lat[i] += prof * (-walkA * cw + idleA * ci);
            vert[i] += liftA * s * s * cw * cw;
        }
    }
}
