using System;
using UnityEngine;

// What storms add to the wind (WIND.md, "Storms"). Only what is seen and felt round the viewer: weather, snow drifts and dust go by the real wind.
[Serializable]
public class WindStormSettings
{
    [Tooltip("Storms blow harder than the wind the grass is tuned for. 0: off, the wind as it was.")]
    [Range(0f, 1f)] public float amount = 1f;
    [Header("Mean wind near the ground at full strength, m/s (never less than it blows already)")]
    [Range(0f, 40f)] public float thunder = 16f;
    [Range(0f, 40f)] public float rain = 10f, snow = 15f, sand = 22f;
    [Header("The strongest gusts, m/s")]
    [Range(5f, 60f)] public float gusts = 25f;
    [Range(5f, 60f)] public float sandGusts = 35f;
    [Tooltip("Degrees the wind swings to either side as squalls go through: thunder, rain and snow / sand.")]
    public Vector2 veer = new Vector2(14f, 32f);
    [Tooltip("How far squalls and lulls lie apart, 0..1 (0.36: a tenth of the place is below 60 % of the mean). WindSettings.frontStrength goes toward this.")]
    [Range(0f, 0.75f)] public float squalls = 0.36f;
    [Tooltip("m/s. In storms the grass lean's speed scale (leanU0) goes toward this, so that a gust still shows in a strong wind.")]
    [Range(4f, 30f)] public float leanU0 = 15f;

    [Header("The fluid in a sandstorm (Fluid mode; other storms get 40 % of it)")]
    [Range(0f, 40f)] public float eddies = 22f;
    [Tooltip("m/s.")]
    [Range(0f, 30f)] public float eddySpeed = 12f;
    [Range(0f, 3f)] public float swirl = 1.6f;
    [Tooltip("m/s: things and eddies change the wind by at most about this.")]
    [Range(2f, 40f)] public float most = 18f;
    [Tooltip("Whirls let go in turn on both sides behind this many of the nearest trees and stones.")]
    [Range(0, 12)] public int shedding = 6;
    [Tooltip("A scene in Cheap mode gets the fluid while a sandstorm stands. Costs about half a millisecond then.")]
    public bool fluidInSandstorm = false;

    [Header("Dust devils (only in a sandstorm)")]
    [Range(0, WindDevils.Max)] public int devils = 5;
    [Tooltip("m across what one sees of it, smallest and largest: 2.5 x the core.")]
    public Vector2 devilWidth = new Vector2(3f, 12f);
    [Tooltip("m/s where it turns fastest.")]
    public Vector2 devilSpin = new Vector2(11f, 20f);
    [Tooltip("s.")]
    public Vector2 devilLife = new Vector2(8f, 20f);
}

// How stormy it is at a place.
public struct StormAt
{
    public float mean;       // m/s the storm drives at, in the open
    public float most;       // m/s of its strongest gusts
    public float share;      // 0 no storm .. 1
    public float sand;       // 0..1 of it that is a sandstorm, or a snowstorm of that kind (SkyDust): both blow alike

    // thunder, rain, snow, sand: 0..1, how much of each there is. A quiet snowfall and light rain are no storm.
    // white: 0..1, the sand is snow. Then what falls belongs to that storm and drives as hard, or a snowstorm would blow less than a sandstorm.
    public static StormAt Of(float thunder, float rain, float snow, float sand, WindStormSettings s, float white = 0f)
    {
        white *= Mathf.Clamp01(sand);
        var o = new StormAt { sand = Mathf.Clamp01(sand) }; float gusts = 0f, best = 0f, sum = 0f;
        void Take(float share, float mean, float most) { if (share <= 0f) return; float k = share * mean; k *= k * k; k *= k; best = Mathf.Max(best, share); sum += k; o.mean += k * mean; gusts += k * most; }      // the hardest of them, without a step
        Take(Smooth(0.15f, 0.6f, thunder), s.thunder, s.gusts); Take(Smooth(0.4f, 0.75f, rain), s.rain, s.gusts);
        Take(Smooth(0.35f, 0.7f, snow), Mathf.Lerp(s.snow, s.sand, white), Mathf.Lerp(s.gusts, s.sandGusts, white)); Take(o.sand, s.sand, s.sandGusts);
        o.share = Mathf.Clamp01(best * s.amount);
        if (sum > 0f) { o.mean /= sum; o.most = gusts / sum; }
        return o;
    }
    public static float Smooth(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }
    public static StormAt Lerp(in StormAt a, in StormAt b, float t)
    {
        // where there is no storm its mean and gusts mean nothing: weigh them
        float wa = (1f - t) * a.share, wb = t * b.share, w = wa + wb;
        return new StormAt { share = w, sand = a.sand + (b.sand - a.sand) * t, mean = w > 1e-6f ? (wa * a.mean + wb * b.mean) / w : 0f, most = w > 1e-6f ? (wa * a.most + wb * b.most) / w : 0f };
    }
    // A wind of 'speed' m/s with the storm in it, toward 'mean' m/s: never less than it was.
    public float Raise(float speed, float to, float shelter) => speed + share * Mathf.Max(0f, to * (1f - 0.5f * shelter) - speed);
}

// Whirls that stand on the ground, wander with the storm for some seconds, bend and die. Places and spins are exact numbers, so that grass, fluid and sand agree on
// where they are; WindDevils.hlsl has their shape.
public sealed class WindDevils
{
    public const int Max = 8;                                     // = WIND_MAX_DEVILS
    public const float Near = 75f, Reach = 6f;                    // m from the viewer they live in; core radii their wind goes out to

    struct Devil { public bool on; public Vector2 at, lean; public float core, spin, height, age, life, seed, ground, under, lift; }
    readonly Devil[] _all = new Devil[Max];
    readonly System.Random _rng; float _due, _amount; int _turn;
    public int Count { get; private set; }

    public WindDevils(int seed) => _rng = new System.Random(seed);
    float R() => (float)_rng.NextDouble();
    float In(Vector2 r) => Mathf.Lerp(r.x, r.y, R());

    public void Clear() { Array.Clear(_all, 0, Max); Count = 0; _due = _amount = 0f; }

    // viewer: world x / z; wind: the mean wind there, m/s; sand: 0..1; ground: height at world x / z, or null
    public void Step(float dt, Vector2 viewer, Vector2 wind, float sand, WindStormSettings s, Func<float, float, float> ground, float level)
    {
        if (sand <= 0.02f && Count == 0) { _due = _amount = 0f; return; }
        _amount = Mathf.MoveTowards(_amount, sand, dt / 3f);
        float speed = wind.magnitude; Vector2 way = speed > 0.1f ? wind / speed : Vector2.right, side = new Vector2(-way.y, way.x);
        int want = Mathf.RoundToInt(s.devils * Smooth(0.25f, 0.9f, sand)), n = 0; for (int i = 0; i < Max; i++) if (_all[i].on) n++;
        if (n < want && (_due -= dt) <= 0f)
        {
            _due = Mathf.Lerp(0.4f, 1.1f, R()) * 0.5f * (s.devilLife.x + s.devilLife.y) / Mathf.Max(1, s.devils);
            int i = 0; while (_all[i].on) i++;
            float big = R(); big *= big; float core = Mathf.Max(1.1f, Mathf.Lerp(s.devilWidth.x, s.devilWidth.y, big) / 2.5f);
            _all[i] = new Devil
            {
                on = true, core = core, spin = In(s.devilSpin) * (R() < 0.5f ? -1f : 1f), height = Mathf.Lerp(12f, 42f, 0.7f * big + 0.3f * R()), life = In(s.devilLife), seed = R(),
                at = viewer - way * Mathf.Lerp(12f, 55f, R()) + side * Mathf.Lerp(-32f, 32f, R()), ground = float.NaN,
            };
            _all[i].lift = 0.45f * Mathf.Abs(_all[i].spin);
        }
        Count = 0; _turn = (_turn + 1) % Max;      // the ground is asked for one of them a frame
        for (int i = 0; i < Max; i++)
        {
            ref var d = ref _all[i]; if (!d.on) continue;
            // out of sight, or the storm is over: it dies in its own time, only sooner
            bool leave = (d.at - viewer).sqrMagnitude > (Near - 15f) * (Near - 15f) || sand < 0.1f;
            d.age += dt * (leave ? Mathf.Min(2f, Mathf.Max(1f, d.life / 5f)) : 1f);
            if (d.age >= d.life || (d.at - viewer).sqrMagnitude > 4f * Near * Near) { d.on = false; continue; }
            // half as fast as the wind, so that one sees it come; it staggers to the sides and in its pace
            float t = d.age, ph = 6.2831853f * d.seed;
            float across = 0.22f * speed * (Mathf.Sin(0.9f * t + ph) + 0.6f * Mathf.Sin(2.1f * t + 2.7f * ph)), along = speed * (0.42f + 0.16f * Mathf.Sin(1.3f * t + 1.9f * ph));
            d.at += (way * along + side * across) * dt;
            var lean = way * (0.22f + 0.12f * Mathf.Sin(0.7f * t + ph)) + side * (0.20f * Mathf.Sin(1.1f * t + 1.6f * ph));
            d.lean = float.IsNaN(d.ground) ? lean : Vector2.Lerp(d.lean, lean, 1f - Mathf.Exp(-dt / 0.6f));
            bool born = float.IsNaN(d.ground); if (born || i == _turn) d.under = ground != null ? ground(d.at.x, d.at.y) : level;
            d.ground = born ? d.under : Mathf.Lerp(d.ground, d.under, 1f - Mathf.Exp(-dt / 0.15f));
            Count++;
        }
    }
    static float Smooth(float a, float b, float x) => StormAt.Smooth(a, b, x);

    float Fade(in Devil d) => Smooth(0f, 2.2f, d.age) * Smooth(0f, 2.8f, d.life - d.age) * Smooth(0f, 0.9f, _amount);

    // The layout of _WindDevils. How many there are; the rest is 0.
    public int Write(Vector4[] to)
    {
        int n = 0;
        for (int i = 0; i < Max; i++)
        {
            ref readonly var d = ref _all[i]; if (!d.on) continue;
            float k = Fade(d);
            to[3 * n] = new Vector4(d.at.x, d.at.y, d.core * Mathf.Lerp(0.6f, 1f, k), d.spin * k);
            to[3 * n + 1] = new Vector4(d.lean.x, d.lean.y, d.height * Mathf.Lerp(0.4f, 1f, k), d.ground);
            to[3 * n + 2] = new Vector4(d.lift * k, d.age / d.life, d.seed, 0f);
            n++;
        }
        Array.Clear(to, 3 * n, to.Length - 3 * n);
        return n;
    }
}
