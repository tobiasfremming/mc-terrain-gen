using System;
using UnityEngine;

// Svaberg: bare coastal rock the ice ground round and the sea washed clean. Long whalebacks in the direction the ice went, gentle on the side it came from and broken on the other; sheets that
// split off along the slope; joints in two directions; and soil only where rock lies lower than soil would settle, so in cracks and hollows. Pure functions of the place. SITE.md, "Svaberg"
public static class Svaberg
{
    // The land without it, and what it is made with
    public struct Place { public float height, degrees, hollow, washed, clay, spacing; public Vector2 ice; }      // ice: the way it went, zero for the usual; m above the sea; -1 a ridge .. 1 a hollow; washed: 0..1, how much of it is svaberg
    // surface: m over the land without svaberg; soil: m of soil or gravel on the rock; gravel: 0..1 of it that is gravel (waves reach it); joint: 0..1 in a thin crack; broken: 0..1 the torn lee side
    public struct Shape { public float surface, soil, gravel, joint, broken; public float Rock => surface - soil; }

    public const double AlongX = 0.883, AlongZ = -0.469;       // the way the ice went, where nothing else is said
    static void Along(double x, double z, Vector2 ice, out double u, out double v) { double a = AlongX, b = AlongZ; if (ice != Vector2.zero) { a = ice.x; b = ice.y; } u = x * a + z * b; v = -x * b + z * a; }

    // spacing: m between the points asked for; what is finer fades out
    public static Shape At(double x, double z, in Place q, float spacing = 0f)
    {
        var s = new Shape(); if (q.washed <= 0f) return s; Along(x, z, q.ice, out double u, out double v);
        float hump = Humps(u, v), lee = SiteRules.Smooth(0.10f, 0.32f, (hump - Humps(u + 1.5, v)) / 1.5f) * SiteRules.Smooth(-0.15f, 0.25f, Noise(x / 31.0, z / 31.0, 201u)), rock = hump;

        // sheets: benches along the slope, a step up and then almost level
        float thick = 1.5f, sheet = (q.height + hump + 1.6f * Noise(x / 47.0, z / 47.0, 202u)) / thick, f = sheet - Mathf.Floor(sheet), split = SiteRules.Smooth(-0.1f, 0.3f, Noise(x / 38.0, z / 38.0, 203u));
        rock += Seen(spacing, 5f) * 0.62f * thick * split * (SiteRules.Smooth(0f, 0.06f, f) - f);

        // the lee side was plucked: blocks between joints are gone, some deeper than others
        if (lee > 0f) { double a = 0.906 * x + 0.423 * z + 0.5 * Noise(x / 9.0, z / 9.0, 204u), b = -0.423 * x + 0.906 * z + 0.5 * Noise(x / 9.0, z / 9.0, 205u); long i = (long)Math.Floor(a / 2.6), j = (long)Math.Floor((b + 0.8 * U(i, 0, 206u)) / 1.7); rock -= lee * (spacing > 0f ? Mathf.Lerp(0.55f, 0.1f + 0.9f * U(i, j, 207u), Seen(spacing, 2f)) : 0.1f + 0.9f * U(i, j, 207u)); }

        rock += 0.14f * Seen(spacing, 6f) * Noise(x / 6.0, z / 6.0, 208u) + 0.035f * Seen(spacing, 1.6f) * Noise(x / 1.6, z / 1.6, 209u);

        // the great joints: gullies, with rounded shoulders
        RaisedLand.Split(x, z, q.spacing, out float off, out float half); float edge = off - half; if (half > 0f) { float deep = Seen(spacing, 4f * half) * Mathf.Min(0.5f + 0.42f * half, 3.4f); rock -= deep * SiteRules.Smooth(0.9f, -0.55f * half - 0.3f, edge) + 0.8f * Mathf.Min(1f, half) * Mathf.Exp(-Mathf.Max(0f, edge) / 2.6f); }
        // the small ones: a hand to a foot wide
        s.joint = spacing > 0f && Seen(spacing, 0.6f) <= 0f ? 0f : Joint(x, z) * Seen(spacing, 0.6f); rock -= 0.55f * s.joint;

        // what the rain washed together: it settles up to a level, lower where it is steep and where waves reach
        float waves = 1f - SiteRules.Smooth(1.5f, 7f, q.height + hump + 1.2f * Noise(x / 24.0, z / 24.0, 210u));
        float level = 0.6f * hump - 0.72f + 0.5f * Noise(x / 34.0, z / 34.0, 211u) + 0.22f * Noise(x / 8.0, z / 8.0, 213u) + 0.5f * q.hollow - 0.9f * SiteRules.Smooth(7f, 24f, q.degrees) - 1.1f * waves + 2.2f * q.clay + 0.1f * Noise(x / 2.7, z / 2.7, 212u);
        float held = 0.42f * s.joint * SiteRules.Smooth(-0.3f, 0.1f, Noise(x / 11.0, z / 11.0, 214u)) * (1f - waves);      // the small cracks hold a little wherever they are
        s.soil = Mathf.Max(held, level - rock) * q.washed; if (s.soil < 0f) s.soil = 0f; s.surface = rock * q.washed + s.soil; s.gravel = SiteRules.Smooth(0.35f, 0.75f, waves + 0.35f * Noise(x / 2.1, z / 2.1, 215u) + 0.2f * Noise(x / 0.6, z / 0.6, 216u)); s.broken = lee; return s;
    }

    static float Seen(float spacing, float size) => spacing <= 0f ? 1f : TerrainNoise.DetailFade(spacing, size);

    // Whalebacks: rounded over the top, pinched between; m
    static float Humps(double u, double v)
    {
        float big = Noise(u / 74.0, v / 30.0, 220u); u += 13.0 * big;      // pushed forward: the lee side is the steep one
        float a = Round(Noise(u / 74.0, v / 30.0, 220u)), b = Round(Noise(u / 31.0 + 0.3 * big, v / 12.0, 221u)); return 5.2f * a + 1.7f * b * (0.4f + a);
    }
    static float Round(float n) => Mathf.Sqrt(n * n + 0.004f) - 0.063f;

    // 0..1 in one of the small joints
    static float Joint(double x, double z)
    {
        double wx = x + 1.3 * Noise(x / 17.0, z / 17.0, 230u), wz = z + 1.3 * Noise(x / 17.0, z / 17.0, 231u); return Mathf.Max(Line(0.906 * wx + 0.423 * wz, -0.423 * wx + 0.906 * wz, 6.5, 232u), Line(-0.454 * wx + 0.891 * wz, -0.891 * wx - 0.454 * wz, 9.0, 233u));
    }
    static float Line(double across, double along, double spacing, uint seed)
    {
        long c = (long)Math.Floor(across / spacing); float most = 0f; for (long i = c - 1; i <= c + 1; i++) { float off = (float)Math.Abs((i + 0.1 + 0.8 * U(i, 1, seed)) * spacing - across); if (off > 0.6f || U(i, 6, seed) < 0.2f) continue; float half = (0.07f + 0.36f * U(i, 2, seed) * U(i, 5, seed)) * (0.8f + 0.5f * Noise(along / 3.1, i * 2.9, seed + 1u)) * SiteRules.Smooth(-0.14f, 0.08f, Noise(along / 48.0, i * 5.37, seed)); if (half > 0.02f) most = Mathf.Max(most, SiteRules.Smooth(half + 0.13f, 0.4f * half, off) * Mathf.Clamp01(half / 0.16f)); }
        return most;
    }

    // ---- how it looks, 0..1 linear-ish sRGB. sea: m above the sea; up: 1 level .. 0 a wall
    static readonly Vector3 kGrey = new Vector3(0.475f, 0.465f, 0.455f), kPink = new Vector3(0.55f, 0.455f, 0.405f), kDark = new Vector3(0.29f, 0.285f, 0.29f), kVein = new Vector3(0.68f, 0.64f, 0.60f), kBlack = new Vector3(0.12f, 0.12f, 0.115f), kKelp = new Vector3(0.20f, 0.165f, 0.08f), kOrange = new Vector3(0.62f, 0.44f, 0.17f), kLichen = new Vector3(0.37f, 0.385f, 0.325f), kEarth = new Vector3(0.24f, 0.19f, 0.13f), kMoss = new Vector3(0.27f, 0.31f, 0.12f), kGravel = new Vector3(0.50f, 0.47f, 0.43f);
    public static Vector3 Colour(double x, double z, in Shape s, Vector2 ice, float sea, float up)
    {
        Along(x, z, ice, out double u, out double v); float slow = Noise(x / 43.0, z / 43.0, 240u), mid = Noise(x / 4.2, z / 4.2, 241u), fine = Noise(x / 0.45, z / 0.45, 242u), grain = Noise(x / 0.13, z / 0.13, 243u);
        var c = Vector3.Lerp(kGrey, kPink, SiteRules.Smooth(-0.25f, 0.35f, slow + 0.25f * mid)); double fold = v + 3.5 * Noise(x / 21.0, z / 21.0, 244u) + 0.5 * mid;      // gneiss: bands along the old folds
        float band = Noise(fold / 0.9, u / 60.0, 245u) + 0.5f * Noise(fold / 0.28, u / 25.0, 246u); c = Vector3.Lerp(c, kDark, 0.42f * SiteRules.Smooth(0.05f, 0.45f, band)); 
        double run = 0.6 * x + 0.8 * z + 2.2 * Noise(x / 15.0, z / 15.0, 247u); long i = (long)Math.Floor(run / 17.0); float vein = (float)Math.Abs((i + 0.2 + 0.6 * U(i, 3, 248u)) * 17.0 - run); c = Vector3.Lerp(c, kVein, 0.8f * SiteRules.Smooth(0.05f + 0.16f * U(i, 4, 248u), 0.02f, vein + 0.03f * fine));      // light veins
        c *= 1f + 0.10f * mid + 0.13f * fine + 0.12f * grain;
        float tide = sea + 0.35f * mid + 0.12f * fine; c = Vector3.Lerp(c, kLichen, 0.55f * SiteRules.Smooth(4f, 9f, tide) * SiteRules.Smooth(-0.02f, 0.22f, Noise(x / 1.1, z / 1.1, 249u) + 0.4f * mid)); c = Vector3.Lerp(c, kOrange, 0.55f * SiteRules.Smooth(1.6f, 2.4f, tide) * SiteRules.Smooth(7f, 3.5f, tide) * SiteRules.Smooth(0.2f, 0.4f, Noise(x / 0.5, z / 0.5, 250u) + 0.35f * mid + 0.25f * grain));
        c = Vector3.Lerp(c, kDark, 0.5f * SiteRules.Smooth(0.02f, 0.25f, Noise(x / 1.7, z / 1.7, 251u)) * SiteRules.Smooth(0.96f, 0.85f, up) * SiteRules.Smooth(2f, 4f, tide));      // where water runs down
        c = Vector3.Lerp(c, kBlack, 0.85f * SiteRules.Smooth(1.5f, 0.9f, tide)); c = Vector3.Lerp(c, kKelp, SiteRules.Smooth(0.25f, -0.15f, tide)); c *= 1f - 0.6f * s.joint;
        float pebble = 0.95f + 0.45f * Noise(x / 0.16, z / 0.16, 252u) + 0.35f * Noise(x / 0.33, z / 0.33, 253u) + 0.2f * mid; var loose = Vector3.Lerp(Vector3.Lerp(kEarth, kMoss, SiteRules.Smooth(0.30f, 0.05f, s.soil + 0.15f * mid)) * (1f + 0.3f * fine), kGravel * pebble * Mathf.Lerp(0.5f, 1f, SiteRules.Smooth(0.2f, 1.2f, tide)), s.gravel); return Vector3.Lerp(c, loose, SiteRules.Smooth(0.01f, 0.07f, s.soil + 0.02f * fine));
    }

    // Gradient noise, -1..1, exact also far from the middle of the world
    internal static float Noise(double x, double z, uint seed)
    {
        long i = (long)Math.Floor(x), j = (long)Math.Floor(z); float a = (float)(x - i), b = (float)(z - j), p = a * a * a * (a * (a * 6f - 15f) + 10f), q = b * b * b * (b * (b * 6f - 15f) + 10f);
        return 1.5f * Mathf.Lerp(Mathf.Lerp(G(i, j, seed, a, b), G(i + 1, j, seed, a - 1f, b), p), Mathf.Lerp(G(i, j + 1, seed, a, b - 1f), G(i + 1, j + 1, seed, a - 1f, b - 1f), p), q);
    }
    static float G(long i, long j, uint seed, float a, float b) { uint h = (TerrainNoise.Hash(unchecked((uint)i), unchecked((uint)j), seed) >> 9) & 15u; return kX[h] * a + kX[(h + 12u) & 15u] * b; }
    static readonly float[] kX = { 1f, 0.924f, 0.707f, 0.383f, 0f, -0.383f, -0.707f, -0.924f, -1f, -0.924f, -0.707f, -0.383f, 0f, 0.383f, 0.707f, 0.924f };
    internal static float U(long i, long j, uint seed) => ((TerrainNoise.Hash(unchecked((uint)i), unchecked((uint)j), seed) >> 8) + 0.5f) * (1f / 16777216f);
}
