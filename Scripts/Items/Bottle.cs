using System;
using UnityEngine;

// A bottle with a cloth in its neck, to be lit and thrown: the numbers, the cloth's fire, and the calls that join it to the breaking (Bottles.Smash) and to the fuel on the ground (Bottles.Spill). Scene side: Links/BottleFires.cs.
public static class Bottle
{
    public const float Height = 0.26f, Wide = 0.037f, Wall = 0.003f, Mass = 0.85f, Litres = 0.5f;      // Litres: what one holds as a rule, Mass: with that in it
    public static readonly Color Glass = new Color(0.52f, 0.50f, 0.30f, 1f);
    // The outside: x radius, y height, m, the item's own space (+Y to the mouth, 0 at half height).
    public static readonly Vector2[] Profile =
    {
        new Vector2(0f, -0.130f), new Vector2(0.032f, -0.130f), new Vector2(0.0355f, -0.127f), new Vector2(0.037f, -0.121f), new Vector2(0.037f, 0.018f), new Vector2(0.0355f, 0.032f), new Vector2(0.030f, 0.046f), new Vector2(0.021f, 0.060f),
        new Vector2(0.0155f, 0.072f), new Vector2(0.0140f, 0.086f), new Vector2(0.0135f, 0.118f), new Vector2(0.0160f, 0.120f), new Vector2(0.0160f, 0.129f), new Vector2(0.0145f, 0.130f)
    };
    // The room inside, the same way: walls of `Wall`, a thicker bottom, shoulder and lip.
    public static readonly Vector2[] Inside =
    {
        new Vector2(0f, -0.1215f), new Vector2(0.027f, -0.1215f), new Vector2(0.0325f, -0.1185f), new Vector2(0.034f, -0.113f), new Vector2(0.034f, 0.017f), new Vector2(0.0325f, 0.030f), new Vector2(0.0268f, 0.0435f), new Vector2(0.0178f, 0.0575f),
        new Vector2(0.0122f, 0.071f), new Vector2(0.0108f, 0.086f), new Vector2(0.0104f, 0.130f)
    };
    static float s_room; public static float Room => s_room > 0f ? s_room : s_room = BottleLiquid.RoomInside();      // litres up to the brim
    public static float Weight(float litres) => Mass + 0.8f * (litres - Litres);                                    // kg
    public static readonly Vector3 Mouth = new Vector3(0f, 0.130f, 0f), Cloth = new Vector3(0.012f, 0.165f, 0f);      // where the cloth begins and where it burns

    // m/s straight against what it hits. A bottle that is dropped or put down hard rolls away; a throw breaks it, stone breaks it sooner.
    public const float Soft = 6.2f, OnStone = 4.2f, Throw = 12f;
    // along: m/s it slides over it. A throw that lands flat bursts all the same; a drop has none.
    public static bool Breaks(float against, bool stone, float along = 0f) => against + (against > 1.5f ? 0.35f * along : 0f) > (stone ? OnStone : Soft);
    // Where the fuel goes on after the hit: along the surface, and a little back from it.
    public static Vector3 Onward(Vector3 velocity, Vector3 normal) { float into = Vector3.Dot(velocity, normal); return 0.7f * (velocity - normal * into) + normal * (0.12f * Mathf.Abs(into)); }
}

// The bottle at the moment it breaks.
public struct BottleBlow
{
    public Vector3 at; public Quaternion turn; public Vector3 velocity, spin;      // just before the hit; m/s, rad/s
    public Vector3 point, normal;       // the true contact; normal away from what was hit
    public float speed;                 // m/s straight against it
    public float litres; public bool lit; public Collider on;
    public Vector3 splash;              // may be set: m/s, the way the fuel goes on
    public Transform neck;              // set by the breaking: the piece with the cloth, or null
}
public delegate bool BottleSmash(ref BottleBlow b);                                                             // true: the pieces are made
public delegate void FuelSpill(Vector3 point, Vector3 normal, Vector3 way, float litres, bool lit);
public static class Bottles
{
    public static BottleSmash Smash; public static FuelSpill Spill;     // each set once by its maker; null: BottleFires has a plain stand-in
    public static event Action<Vector3, float, float> Flame;            // an open flame touches this place now: point, J, m around it
    public static void Touch(Vector3 point, float joules, float reach) => Flame?.Invoke(point, joules, reach);
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)] static void Fresh() { Smash = null; Spill = null; Flame = null; }
}

// The cloth: catches in a flame, burns for a while, gutters and goes out in wind and rain. Plain sums, no Unity calls: tested offline.
public sealed class Wick
{
    public const float Lasts = 45f, Warns = 20f, Hurts = 32f;           // s alight: burnt up; the hand feels it; the hand lets go
    const float kGutters = 5.5f, kOut = 8.5f, kOwn = 0.3f;              // m/s of air where it is (some 10 and 15 m/s of the scene's wind); share of its own speed that the soaked cloth feels
    public bool Lit { get; private set; } public float Flame { get; private set; } public float Burned { get; private set; } public float Wet { get; private set; }
    public bool Spent => Burned >= Lasts; public float Charred => Mathf.Clamp01(1.4f * Burned / Lasts); public float Heat => Lit ? 380f + 180f * Flame : 15f;
    const float kRest = 1.5f;                                           // s after it went out in which no flame lights it: its own gas still burns about it
    float _warm, _gust, _t, _rest;

    // Glass that lies in flames or close beside them cracks: in full flames after some 12 s, where it is only just hot enough after a minute. seed: no two bottles are the same.
    public float Glass { get; private set; }        // J/m2 it has taken up
    public bool Cracks(float heat, float seed, float dt) { Glass = Mathf.Max(0f, Glass + (Mathf.Min(heat, 60e3f) - 5e3f) * dt); return Glass > 450e3f * (0.75f + 0.5f * seed); }

    public bool Light() { if (Lit || Spent || Wet > 0.4f) return false; Lit = true; Flame = 0.3f; _warm = _gust = 0f; return true; }
    public void PutOut(bool soaked) { Lit = false; Flame = _warm = 0f; _rest = kRest; if (soaked) Wet = 1f; }
    // heat: W/m2 from other fires at the cloth; wind: m/s; own: m/s it moves; rain 0..1. True: it has just caught or gone out.
    public bool Step(float heat, float wind, float own, float rain, float dt)
    {
        _t += dt; float air = wind + kOwn * own; Wet = Mathf.Clamp01(Wet + dt * (rain > 0.1f ? 0.25f * rain : Lit ? -0.1f : heat > 1500f ? -0.05f : -0.004f));
        // full flames light it in half a second; out of them it stays warm for a while, so a flame that flickers or a hand that sways only takes longer
        if (!Lit) { _rest = Mathf.Max(0f, _rest - dt); _warm = _rest > 0f ? 0f : heat > 9e3f ? Mathf.Min(1.2f, _warm + heat / 25e3f * dt) : Mathf.Max(0f, _warm - 0.5f * dt); return _warm > 1f && air < kGutters && Light(); }
        Burned += dt; _gust = Mathf.Max(0f, _gust + dt * (air > kOut ? 1f : -1f)); if (Spent || Wet > 0.85f || _gust > 0.6f) { PutOut(false); return true; }
        float low = Mathf.InverseLerp(kGutters, kOut, air), want = Mathf.Min(1f, 0.3f * (Lasts - Burned)) * (1f - 0.6f * Wet) * (1f - low * (0.55f + 0.25f * Mathf.Sin(_t * 17f) * Mathf.Sin(_t * 7.3f))); Flame = Mathf.MoveTowards(Flame, Mathf.Max(want, 0.08f), 2.5f * dt); return false;
    }
}
