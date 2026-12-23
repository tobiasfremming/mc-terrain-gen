using System;
using UnityEngine;

// The wave maths of GPU Gems 1, chapter 1 (Mark Finch, "Effective Water Simulation from Physical Models"). Equation numbers are the chapter's.
// The surface is y-up here: the chapter's (x, y) is world (x, z), kept in a Vector2. GPU mirror: Shaders/Water/Gems/GemsWaves.hlsl (keep in step).
//
// Corrections to the page:
//   k = 2 pi / L (the page's text shows 2 / L), and the phase runs as -omega t, so that a wave travels ALONG its direction;
//   the chapter's 4 big and 15 small waves (2004 hardware) read as a regular pattern: here 12 and 40, the big ones from a quarter to twice the
//   middle wavelength, the short ones less loyal to the wind, and each big wave comes in groups that drift at half its speed, so crests have ends;
//   the normal is B x T with both taken at the rest position: exact, where the printed normal drops the cross terms between waves.
[Serializable]
public class GemsWaveSettings
{
    [Header("Big waves (move the surface)")]
    [Tooltip("Middle wavelength (m). The waves run from a quarter of this to twice this.")]
    [Range(1f, 60f)] public float medianLength = 11f;
    [Tooltip("Height / wavelength of every big wave.")]
    [Range(0f, 0.05f)] public float ampOverLen = 0.016f;
    [Tooltip("0 = rolling, 1 = as sharp as the crests get before they loop.")]
    [Range(0f, 1f)] public float steepness = 0.55f;

    [Header("Wind")]
    [Tooltip("Where the waves travel to, degrees from +x towards +z. New waves take it over as the old ones die.")]
    [Range(-180f, 180f)] public float windAngle = 75f;
    [Range(0f, 90f)] public float spread = 38f;

    [Header("Small waves (the tiling normal map)")]
    [Tooltip("Height / wavelength of every small wave.")]
    [Range(0f, 0.03f)] public float rippleAmpOverLen = 0.006f;
    [Tooltip("The exponent k of equation 8: 1 = round, more = sharper crests and flatter troughs.")]
    [Range(1f, 6f)] public float rippleSharpness = 2.2f;
    [Range(0f, 90f)] public float rippleSpread = 70f;
    [Tooltip("Metres per repeat of the normal map.")]
    [Min(1f)] public float tileMetres = 15f;

    [Header("Rebirth")]
    [Tooltip("Seconds a wave lives.")]
    [Min(1f)] public float life = 40f;
    [Tooltip("Seconds a wave takes to fade in, and out.")]
    [Min(0.1f)] public float fade = 4f;
}

public struct GemsWave
{
    public Vector2 dir;      // unit, the way it travels
    public float length;     // m
    public float phase;      // radians, kept in [0, 2 pi): the running -omega t
    public float age, life;  // s
    public Vector2 group;    // radians: the running phases of its groups, along and across it
    public Vector2Int cycles;  // small waves: whole repeats across the tile
    public float Envelope(float fade)
    {
        float f = Mathf.Min(Mathf.Max(fade, 1e-3f), life * 0.5f);
        return Smooth(age / f) * Smooth((life - age) / f);
    }
    static float Smooth(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }
}

// The still water over a place: how high it stands on the lower storey (the sea where nothing else is) and on the upper one above a fall (far below the
// ground = none), how fast it runs along world x and z (m/s), and how white it runs (0..1). Where there is no water, a level below the ground.
// pond: it holds its level, whatever is led out of it.
public struct GemsStill { public float level, upper, steep; public Vector2 flow; public bool pond; }

public static class GemsWaves
{
    public const int BigCount = 12, SmallCount = 40, TexSize = 256;
    public const float MinTexels = 4f, MaxTexels = 32f, Gravity = 9.81f, TwoPi = 6.28318531f, MaxSideways = 2.5f;
    public const float GroupAlong = 0.21f, GroupAcross = 0.13f, GroupDepth = 0.45f;   // group size as a share of k; how far a wave sinks between groups

    public static float K(float length) => TwoPi / length;
    // Equation 13, deep water: omega = sqrt(g k). The wave's speed is omega / k = sqrt(g L / 2 pi).
    public static float Omega(float length) => Mathf.Sqrt(Gravity * K(length));

    // Full height while the mesh has 4 edges per wavelength, none at 2 (section 1.3.3).
    public static float EdgeFilter(float length, float edge) => Mathf.Clamp01((length / Mathf.Max(edge, 1e-4f) - 2f) * 0.5f);

    // 1 on the open sea, 0 inland. As GemsOpen in GemsStill.hlsl.
    // 1 = the open sea, 0 = inland water, above the sea or below it. over: m above the level of the sea. As GemsOpen in GemsStill.hlsl.
    public static float Open(float over) { float x = Mathf.Clamp01((0.45f - over) / 0.45f), y = Mathf.Clamp01(over + 2f); return x * x * (3f - 2f * x) * (y * y * (3f - 2f * y)); }

    public static float DepthFade(float depth, float still, float full) => Mathf.Clamp01((depth - still) / Mathf.Max(full - still, 1e-4f));

    static Vector2 Heading(float degrees) { float a = degrees * Mathf.Deg2Rad; return new Vector2(Mathf.Cos(a), Mathf.Sin(a)); }
    static float Between(System.Random r, float a, float b) => a + (b - a) * (float)r.NextDouble();

    // Slot i of BigCount has its own share of the range of lengths (even in the logarithm), so there are always long and short waves.
    public static GemsWave BirthBig(GemsWaveSettings s, System.Random r, int slot)
    {
        float t = (slot + (float)r.NextDouble()) / BigCount, spread = s.spread * Mathf.Lerp(1.7f, 0.7f, t);
        return new GemsWave
        {
            length = s.medianLength * Mathf.Pow(2f, Mathf.Lerp(-2f, 1f, t)), dir = Heading(s.windAngle + Between(r, -spread, spread)),
            phase = Between(r, 0f, TwoPi), group = new Vector2(Between(r, 0f, TwoPi), Between(r, 0f, TwoPi)), life = s.life,
        };
    }

    static GemsWave Birth(GemsWaveSettings s, System.Random r, bool small, int slot) => small ? BirthSmall(s, r) : BirthBig(s, r, slot);

    // A wave that repeats over the tile: whole cycles across and along it. The wanted wavelength and direction snap to the nearest such pair.
    public static GemsWave BirthSmall(GemsWaveSettings s, System.Random r)
    {
        float phase = Between(r, 0f, TwoPi);
        for (int tries = 0; ; tries++)
        {
            float texels = MinTexels * Mathf.Pow(MaxTexels / MinTexels, Between(r, 0f, 1f));
            float spread = s.rippleSpread * (0.6f + MinTexels * 2f / texels);
            Vector2 c = Heading(s.windAngle + (Between(r, -spread, spread) + Between(r, -spread, spread)) * 0.7f) * (TexSize / texels);
            var n = new Vector2Int(Mathf.RoundToInt(c.x), Mathf.RoundToInt(c.y));
            float m = Mathf.Sqrt(n.x * n.x + n.y * n.y);
            bool fits = m >= TexSize / MaxTexels && m <= TexSize / MinTexels;
            if (!fits && tries < 32) continue;
            if (!fits) { n = new Vector2Int(16, 0); m = 16f; }
            return new GemsWave { cycles = n, dir = new Vector2(n.x / m, n.y / m), length = s.tileMetres / m, phase = phase, life = s.life };
        }
    }

    // Ages are spread over the life, so the waves die one after another and never together.
    public static GemsWave[] Begin(GemsWaveSettings s, System.Random r, bool small)
    {
        var w = new GemsWave[small ? SmallCount : BigCount];
        for (int i = 0; i < w.Length; i++)
        {
            w[i] = Birth(s, r, small, i);
            float f = Mathf.Min(s.fade, s.life * 0.5f);
            w[i].age = f + (s.life - 2f * f) * ((i * 5) % w.Length) / w.Length;   // 5: neighbouring lengths do not die in a row
        }
        return w;
    }

    public static void Step(GemsWave[] w, GemsWaveSettings s, System.Random r, bool small, float dt)
    {
        for (int i = 0; i < w.Length; i++)
        {
            w[i].age += dt;
            if (w[i].age >= w[i].life) w[i] = Birth(s, r, small, i);
            float turn = Omega(w[i].length) * dt;
            w[i].phase = Mathf.Repeat(w[i].phase - turn, TwoPi);
            w[i].group = new Vector2(Mathf.Repeat(w[i].group.x - 0.5f * GroupAlong * turn, TwoPi), Mathf.Repeat(w[i].group.y - 0.15f * GroupAcross * turn, TwoPi));
        }
    }

    // ---- waves the wind raises on a lake. How long they are (m) after it has blown at `wind` m/s over `fetch` m of open water: the measured law for short fetches
    // (Bretschneider; g T / U = 7.54 tanh(0.077 (g F / U^2)^0.25), L = g T^2 / 2 pi) comes to 0.0171 U sqrt(F) while they are young, and on a lake they always are.
    public const float Fetch = 0.0171f;
    public static float Peak(float wind, float fetch) => Fetch * wind * Mathf.Sqrt(Mathf.Max(fetch, 0f));
    public static float Raised(float peak, float length) { float x = Mathf.Clamp01((peak / length - 0.55f) / 0.65f); return x * x * (3f - 2f * x); }
    public static readonly float[] Upwind = { 1f, 2.5f, 5f, 10f, 20f, 40f, 80f };   // m: where it looks for the shore the wind comes from

    // Equations 9 to 12 at rest position p. `edge` is the mesh's edge length there (0 = no filter), `calm` the depth fade 0..1.
    // Qi = Q / (k A n), so Qi A = Q / (k n): the sum of Qi k A never passes Q <= 1, and the crests never loop.
    // Low waves are held to MaxSideways x their height as well (not in the chapter): nearly flat water would otherwise slosh from side to side.
    // peak (m): only for the waves of a lake: the length of those the wind has raised here; longer ones are not there yet. Below 0: all of them.
    public static Vector3 Displace(GemsWave[] w, GemsWaveSettings s, Vector2 p, float calm, float edge, out Vector3 normal, float peak = -1f)
    {
        Vector3 at = new Vector3(p.x, 0f, p.y), B = Vector3.right, T = Vector3.forward;
        for (int i = 0; i < w.Length; i++)
        {
            float k = K(w[i].length), keep = w[i].Envelope(s.fade) * calm * EdgeFilter(w[i].length, edge) * (peak < 0f ? 1f : Raised(peak, w[i].length));
            float a = s.ampOverLen * w[i].length * keep, qa = Mathf.Min(s.steepness / (k * w.Length) * keep, MaxSideways * a);
            Vector2 d = w[i].dir;
            float x = k * (d.x * p.x + d.y * p.y) + w[i].phase, sin = Mathf.Sin(x), cos = Mathf.Cos(x);
            // the groups: g in 1 - 2 GroupDepth .. 1, and its gradient
            Vector2 across = new Vector2(-d.y, d.x); float along = k * GroupAlong, cross = k * GroupAcross;
            float u = along * Vector2.Dot(d, p) + w[i].group.x, v = cross * Vector2.Dot(across, p) + w[i].group.y;
            float g = 1f - GroupDepth + GroupDepth * Mathf.Sin(u) * Mathf.Sin(v);
            Vector2 dg = GroupDepth * (along * Mathf.Cos(u) * Mathf.Sin(v) * d + cross * Mathf.Sin(u) * Mathf.Cos(v) * across);
            at += new Vector3(qa * g * d.x * cos, a * g * sin, qa * g * d.y * cos);
            Vector2 rise = a * (dg * sin + g * k * cos * d), slide = qa * (dg * cos - g * k * sin * d);
            B += new Vector3(d.x * slide.x, rise.x, d.y * slide.x);
            T += new Vector3(d.x * slide.y, rise.y, d.y * slide.y);
        }
        normal = Vector3.Cross(T, B).normalized;
        return at;
    }

    // The height over a world point: the surface moves sideways too, so step back to the rest position that ends up here.
    public static float HeightAt(GemsWave[] w, GemsWaveSettings s, Vector2 world, Func<Vector2, float> calm, float peak = -1f)
    {
        Vector2 p = world; Vector3 at = Vector3.zero;
        for (int i = 0; i < 6; i++)
        {
            at = Displace(w, s, p, calm(p), 0f, out _, peak);
            p += world - new Vector2(at.x, at.z);
        }
        return at.y;
    }

    // Section 1.4.1: the eye ray meets the sphere (centre C, radius r) the environment was captured in at A; the corrected eye vector is A - C.
    // t = -D.F + sqrt((D.F)^2 - G); the page has the sign of D.F wrong.
    public static Vector3 SphereEye(Vector3 eye, Vector3 p, Vector3 c, float r)
    {
        Vector3 D = (p - eye).normalized, F = eye - c;
        float df = Vector3.Dot(D, F), disc = df * df - (Vector3.Dot(F, F) - r * r);
        if (disc < 0f) return D;
        return F + D * (Mathf.Sqrt(disc) - df);
    }
}
