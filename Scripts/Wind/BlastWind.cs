using System.Collections.Generic;
using UnityEngine;

// The wind of explosions: BlastWind.At(point, time). From every Explosion.Happened a front runs out at the speed of sound; behind it the air blows away from the blast, then weaker and longer back, and has then gone nowhere.
// Its speed and reach are those of a real blast (Sadovsky's overpressure over distance / cube root of the charge, and the wind behind such a front). Its length is not: a stick's lasts 3 ms, which nobody would see, so it is drawn out by Longer.
// WindField puts it into the wind texture (grass, bushes, GPU leaves, flames, snow, sand, particles), WoodStage into its trees and chips. Several blasts add up.
public static class BlastWind
{
    public static float Strength = 1f, Longer = 110f;            // 1 is real; how many times longer than real
    public const float Sound = 340f, Most = 190f;               // m/s: how fast it spreads, the strongest wind close by
    const float kEnd = 7f;                                      // lengths after which nothing is left of it

    public struct Wave
    {
        public Vector3 point; public float time, size, heave;   // s when it went off; m, the cube root of the charge in kg of TNT; as in ExplosionHit

        // Kilopascals over the still air as the front passes, r m away.
        public float Pressure(float r) { float z = Mathf.Max(r / size, 0.8f); return 85f / z + 300f / (z * z) + 800f / (z * z * z); }
        // m/s of wind right behind the front. A slow charge pushes longer and less hard.
        public float Speed(float r) { float p = Pressure(r) / 101f; return Strength * Mathf.Min(Sound * 0.714f * p / Mathf.Sqrt(1f + 0.857f * p), Most) * (1f - 0.3f * heave); }
        // s that it blows outwards.
        public float Length(float r) => Longer * 1.5e-3f * Mathf.Sqrt(size * Mathf.Max(r, size)) * (1f + heave);
        // The wind here as a share of Speed, the mean from a to b (s after it went off): so a slow frame misses nothing. (1 - x) e^-x: out until x = 1, then back.
        public float Share(float r, float a, float b)
        {
            float l = 1f / Length(r), front = r / Sound, x = (a - front) * l, y = (b - front) * l; if (y <= 0f || x > kEnd) return 0f; if (y - x < 1e-4f) return x < 0f ? 0f : (1f - x) * Mathf.Exp(-x);
            float w = y - x; x = Mathf.Max(x, 0f); return (y * Mathf.Exp(-y) - x * Mathf.Exp(-x)) / w;
        }
        public bool Over(float now, float r) => now - time > r / Sound + kEnd * Length(r);
        // m within which it blows at least this hard at its peak.
        public float Reach(float speed) { float lo = 0.1f, hi = 2000f; for (int i = 0; i < 24; i++) { float m = Mathf.Sqrt(lo * hi); if (Speed(m) > speed) lo = m; else hi = m; } return lo; }
        public Vector3 At(Vector3 p, float a, float b) { Vector3 d = p - point; float r = Mathf.Max(d.magnitude, 0.05f), s = Share(r, a - time, b - time); return s == 0f ? Vector3.zero : d * (s * Speed(r) / r); }
    }

    static readonly List<Wave> s_waves = new List<Wave>();
    public static IReadOnlyList<Wave> Waves => s_waves;         // those that still blow somewhere

    // energy: J. It lies on the ground, which throws the lower half of it back: as strong as 1.8 of them in the air.
    public static Wave Of(Vector3 point, float energy, float heave, float time) => new Wave { point = point, time = time, heave = Mathf.Clamp01(heave), size = Mathf.Pow(1.8f * Mathf.Max(energy, 1f) / Explosion.Tnt, 1f / 3f) };
    public static void Add(Wave w) { s_waves.RemoveAll(o => o.time > w.time + 0.5f || o.Over(w.time, 150f)); if (s_waves.Count >= 24) s_waves.RemoveAt(0); s_waves.Add(w); }
    public static void Clear() => s_waves.Clear();

    // m/s at a world point at this Time.time. since: the time of the last look; then it is the mean from there to now.
    public static Vector3 At(Vector3 point, float time) => At(point, time, time);
    public static Vector3 At(Vector3 point, float since, float time) { Vector3 v = Vector3.zero; for (int i = 0; i < s_waves.Count; i++) v += s_waves[i].At(point, since, time); return v; }

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Listen() { Clear(); Explosion.Happened -= Heard; Explosion.Happened += Heard; }
    static void Heard(ExplosionHit e) => Add(Of(e.point, e.energy, e.heave, Time.time));

    // ---- for the wind texture: a wave as a few of the field's blast vorticles, one in the other, so that no shader has to know of it --------------------------------
    // Such a vorticle blows outward with 3.5 u (1 - u^2)^2, u = distance / radius. These radii together make any shape that is smooth over a third of its distance; strengths may be negative.
    public static readonly float[] Rings = { 4f, 7f, 12f, 20f, 34f, 58f, 98f, 165f };
    public const float Calm = 45f;                              // m/s: what grows and drifts is not made for more
    static readonly float[] kAt = Places(); static readonly float[,] kFit = Fit();
    static float[] Places() { var a = new float[28]; for (int i = 0; i < a.Length; i++) a[i] = 1.2f * Mathf.Pow(100f, i / (a.Length - 1f)); return a; }     // 1.2 .. 120 m
    static float Ring(float r, float radius) { float u = r / radius; if (u >= 1f) return 0f; float b = 1f - u * u; return 3.5f * u * b * b; }

    // Least squares, once: strengths = kFit x the wind at kAt.
    static float[,] Fit()
    {
        int n = Rings.Length, m = kAt.Length; var a = new double[n, n + m];
        for (int i = 0; i < n; i++) { for (int j = 0; j < n; j++) for (int k = 0; k < m; k++) a[i, j] += Ring(kAt[k], Rings[i]) * Ring(kAt[k], Rings[j]); a[i, i] += 0.02; for (int k = 0; k < m; k++) a[i, n + k] = Ring(kAt[k], Rings[i]); }
        for (int i = 0; i < n; i++) { double d = 1.0 / a[i, i]; for (int j = 0; j < n + m; j++) a[i, j] *= d; for (int o = 0; o < n; o++) { if (o == i) continue; double f = a[o, i]; if (f != 0.0) for (int j = 0; j < n + m; j++) a[o, j] -= f * a[i, j]; } }
        var fit = new float[n, m]; for (int i = 0; i < n; i++) for (int k = 0; k < m; k++) fit[i, k] = (float)a[i, n + k]; return fit;
    }
    // Strengths of the Rings for this wave between two times. False: nothing worth it.
    public static bool Strengths(in Wave w, float since, float time, float[] strength)
    {
        float most = 0f; System.Array.Clear(strength, 0, strength.Length);
        for (int k = 0; k < kAt.Length; k++) { float s = w.Share(kAt[k], since - w.time, time - w.time); if (s == 0f) continue; float v = s * Mathf.Min(w.Speed(kAt[k]), Calm); most = Mathf.Max(most, Mathf.Abs(v)); for (int i = 0; i < strength.Length; i++) strength[i] += kFit[i, k] * v; }
        return most > 0.15f;
    }
}
