using System;
using UnityEngine;

// What sets a charge off, as plain sums. N s a square metre; s; m.
public static class Chain
{
    public const float Powder = 60f;                        // loose powder on the ground
    // The push that sets it off: a stick within 2 m of one stick, 3.9 of three, 8.4 of ten; a powder keg within 3.6, 6.3 and 11.6 m. sticks: of the blast.
    public static float Needs(bool keg, float sticks) => keg ? 125f * Mathf.Pow(Mathf.Clamp(sticks, 1f, 10f), 0.15f) : 250f;
    // One stands it a little better than the next. u: 0..1.
    public static float Own(float u) => Mathf.Lerp(0.92f, 1.08f, u);
    // A ripple that runs outwards: by distance, and so little by chance that half a metre farther always goes later.
    public static float Delay(bool keg, float d, float u) => (keg ? 0.04f : 0.06f) + 0.045f * d + 0.02f * u;
    // Two kegs never go off in the same instant: s that this one still waits. next: when the last one lets another go (0: none has gone off).
    public const float Apart = 0.06f;
    public static float Wait(float next, float now) { float w = next - now; return w > 0f && w <= 1.01f * Apart ? w : 0f; }
    // m/s that the push of a blast gives a keg at its upper edge, on top of what throws all of it: at 5.5 m from one stick it goes over, from 9 m on it mostly just rocks. aside: rad off the way of the blast; one that falls across it rolls. a, b: 0..1.
    public static float Tip(float v, float a) => Mathf.Min(v * Mathf.Lerp(0.65f, 1.1f, a), 0.8f);
    public static float Aside(float b) { if (b < 0.25f) return 2.4f * (b - 0.125f); float u = (b - 0.25f) / 0.375f; return (u < 1f ? 1f : -1f) * Mathf.Lerp(0.9f, 1.3f, u % 1f); }      // three of four roll
    // One that falls aside also gets this much more speed along the way of the blast (m/s) and turns about itself (rad/s), which is its rolling as soon as it lies.
    public static bool Rolls(float aside) => Mathf.Abs(aside) > 0.8f;
    public static float Shove(float v) => Mathf.Min(1.25f * v, 1f); public static float Turns(float v) => Mathf.Min(7f * v, 6f);
    // m/s with which it rolls away once it lies, and how fast that dies down: 1.0 to 1.5 m at 5.5 m from a stick. One that fell along the way of the blast rolls less.
    public static float Roll(float v, float aside) => Mathf.Clamp(1.75f * v, 0.7f, 1.4f) * Mathf.Max(Mathf.Abs(Mathf.Sin(aside)), 0.7f); public const float Slows = 2.4f;
    // How likely a flying piece sets a keg off. mass: kg of the piece.
    public static float Hit(float mass, float speed) => speed < 6f || mass < 0.2f ? 0f : 0.35f * Mathf.Clamp01((0.5f * Mathf.Min(mass, 60f) * speed * speed - 30f) / 500f);
    // How likely it bursts without going off: from a blast (share: of the push that sets it off; one in 25 at 5.5 m from a stick, nearly half just outside of where it goes off), from a knock (m/s).
    public static float Bursts(float share) => share < 0.5f ? 0f : 0.04f + 0.41f * Mathf.SmoothStep(0f, 1f, (share - 0.72f) / 0.23f); public static float Knock(float speed) => 0.6f * Mathf.Clamp01((speed - 6f) / 7f);
}

// J; radius (m): beyond it nothing is hurt. heave: 0 sudden (dynamite) .. 1 slow (black powder: it pushes and throws more and shatters less). smoke: 0 the usual .. 1 much of it.
public struct ExplosionHit { public Vector3 point; public float energy, radius; public float heave, smoke; }

// Tells all who listen. If one of them fails, that is logged and the others still hear of it.
public static class Listeners
{
    public static Action<Exception> Log = Debug.LogException;
    public static void Each<T>(T all, Action<T> tell) where T : Delegate { if (all == null) return; foreach (var one in all.GetInvocationList()) try { tell((T)one); } catch (Exception e) { Log(e); } }
}

// One call for every blast. Whoever cares listens: BreakWorld (things that break), and later trees, flames, loose items and the look (fireball, smoke, dust).
public static class Explosion
{
    public const float Stick = 0.9e6f, Tnt = 4.6e6f;            // J in a stick of dynamite, in a kilogram of TNT
    public static float Boost = 4f;                            // 1 is about the real push; a game wants more
    public static event Action<ExplosionHit> Happened; public static Action<ExplosionHit> All => Happened;      // All: who listens now (FirstBlast)
    // How long the first blast of a session took, each listener by name, and then the frames round it (FirstBlast adds them): to find who costs a frame. Tell: every blast says so in the log.
    public static string First = ""; public static bool Tell;     // Timed: the same way with a clock on each part (FirstBlast): the hit, who hears it, when Explosion.At was entered, a rehearsal nobody sees.
    internal static Action<ExplosionHit, Action<ExplosionHit>, long, bool> Timed;
    public static void At(Vector3 point, float energy, float heave = 0f, float smoke = 0f) { long from = System.Diagnostics.Stopwatch.GetTimestamp(); var e = new ExplosionHit { point = point, energy = energy, radius = Reach(energy), heave = heave, smoke = smoke }; Go(e, Happened, from, false); }
    internal static void Go(ExplosionHit e, Action<ExplosionHit> all, long from, bool quiet) { if (Timed != null && (quiet || Tell || First.Length == 0)) { Timed(e, all, from, quiet); return; } // a plain loop: the generic way there with its lambda cost up to 340 ms the first time in the Editor
        if (all != null) foreach (Action<ExplosionHit> l in all.GetInvocationList()) try { l(e); } catch (Exception x) { Listeners.Log(x); }
    }

    // N s a square metre on a face turned to it (a rounded curve for blasts in the air): far off by 1 / distance, close by steeper.
    public static float Push(float energy, float distance)
    {
        float w = Mathf.Pow(Mathf.Max(energy, 1f) / Tnt, 1f / 3f), r = Mathf.Max(distance, 0.6f * w + 0.05f); return Boost * 300f * w * w / r * (1f + 0.8f * w / r);
    }
    public static float Reach(float energy) => Mathf.Clamp(14f * Mathf.Pow(Mathf.Max(energy, 1f) / Tnt, 1f / 3f), 1f, 90f);
}
