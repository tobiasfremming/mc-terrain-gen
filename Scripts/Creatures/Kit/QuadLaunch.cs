// Creature kit: QuadLaunch - a quadrupedal launch (a pterosaur's, a vampire bat's): the flyer crouches on its four
// limbs, then vaults - the folded wing arms push the body up off the ground far faster than the shipped launch's hop,
// the wings open at the top and the first downstroke follows. Data only: written into the flight spec at compose
// (FlightSpec.launchCrouch / launchCrouchDepth / vaultSpeed, read by CreatureFlight.Launch); a flyer without it keeps
// the shipped launch exactly.
// staged (rev 3 task 4, Vesper: "push really hard with the forearms to get momentum, then push back even further with the
// hind legs while the wings start flapping"; off by default = the single vault): the forearm push lifts the chest (the
// body ahead of the hips pitched about them, the hind feet planted), the hind kick follows and the wings start with it,
// the hind feet leave at hindDelay stretched behind; the first beats are rapid (beatBoost x) and labouring (each stroke's
// area / beatBoost^2), easing to the cruise rate. runStrides > 0: from open ground with room ahead a run-up of that many
// accelerating wing-arm strides (up to runSpeed x the walk, wings folded) first; on a perch or facing a wall the standing
// staged launch.
using System;
using UnityEngine;

namespace CreatureKit
{
    [Serializable]
    [Module("QuadLaunch", CreatureModule.Locomotion, Summary = "A quadrupedal launch: a crouch on the four limbs (the body lowered by crouchDepth over crouchSeconds), then a vault at vaultSpeed off the folded wing arms; the wings open at the top (CreatureFlight.Launch). Without it a flyer hops off at the shipped 2.4 m/s. staged: a struggling launch instead - a run-up (runStrides, open ground), the forearm push, the hind kick with the first beats, rapid laboured beats.",
            Needs = "Fly", KitOnly = true)]
    public sealed class QuadLaunch : CreatureModule
    {
        [Param(ParamUnit.Seconds, "the crouch before the vault", Min = 0.05f, Max = 2, Example = "pterodactyl 0.4")] public float crouchSeconds = 0.4f;
        [Param(ParamUnit.Metres, "how far the body sinks in the crouch (every joint's clearance)", Example = "pterodactyl 0.12")] public float crouchDepth = 0.12f;
        [Param(ParamUnit.MetresPerSecond, "the vault's upward speed (the shipped launch: 2.4)", Example = "pterodactyl 4")] public float vaultSpeed = 4f;
        [Param(ParamUnit.Flag, "a staged, struggling launch instead of the single vault (off: the vault)")] public bool staged;
        [Param(ParamUnit.MetresPerSecond, "staged: the forearm push's upward speed of the chest")] public float pushUp;
        [Param(ParamUnit.MetresPerSecond, "staged: the forearm push's forward speed (added to the ground speed)")] public float pushForward;
        [Param(ParamUnit.MetresPerSecond, "staged: the hind kick's added upward speed (spread over the kick)")] public float kickUp;
        [Param(ParamUnit.MetresPerSecond, "staged: the hind kick's added forward speed (spread over the kick)")] public float kickForward;
        [Param(ParamUnit.Seconds, "staged: the hind feet leave this long after the forearm push (the kick and the wings start half way)", Min = 0, Max = 2)] public float hindDelay;
        [Param(ParamUnit.Fraction, "staged: the first beats' rate x this, each stroke's area / its square - labouring, the push per second / this (0 or 1 = none)", Min = 0, Max = 4)] public float beatBoost;
        [Param(ParamUnit.Seconds, "staged: the beat boost is back to 1 this long after the wings start (eased out over its second two thirds)", Min = 0, Max = 10)] public float beatBoostSeconds;
        [Param(ParamUnit.Count, "staged: a run-up of this many wing-arm strides first, from open ground with room ahead (0 = none)", Min = 0, Max = 10)] public int runStrides;
        [Param(ParamUnit.Fraction, "staged: the run-up's top speed x the walking speed (the steps that much quicker)", Min = 0, Max = 4)] public float runSpeed;

        public override string Validate(in SpeciesCtx c)
        {
            if (c.Module<Fly>() == null) return "QuadLaunch needs Fly";
            if (!(crouchSeconds > 0f) || crouchDepth < 0f || !(vaultSpeed > 0f)) return "QuadLaunch: crouchSeconds > 0, crouchDepth >= 0, vaultSpeed > 0";
            if (staged && (pushUp < 0f || pushForward < 0f || kickUp < 0f || kickForward < 0f || !(hindDelay > 0f) || beatBoost < 0f
                           || beatBoostSeconds < 0f || runStrides < 0 || (runStrides > 0 && !(runSpeed >= 1f))))
                return "QuadLaunch staged: pushes and kicks >= 0, hindDelay > 0, beatBoost and beatBoostSeconds >= 0, runStrides >= 0 (and runSpeed >= 1 with a run-up)";
            return null;
        }

        public override void Configure(CreatureSpecies runtime)
        {
            if (runtime.flight == null) return;
            runtime.flight.launchCrouch = crouchSeconds; runtime.flight.launchCrouchDepth = crouchDepth; runtime.flight.vaultSpeed = vaultSpeed;
            // (every field written, staged or not: a spec copied from a staged species' carries them)
            FlightSpec f = runtime.flight;
            f.launchStaged = staged;
            f.launchPushUp = pushUp; f.launchPushForward = pushForward; f.launchKickUp = kickUp; f.launchKickForward = kickForward;
            f.launchHindDelay = hindDelay; f.launchBeatBoost = beatBoost; f.launchBeatBoostSeconds = beatBoostSeconds;
            f.launchRunStrides = runStrides; f.launchRunSpeed = runSpeed;
        }
    }
}
