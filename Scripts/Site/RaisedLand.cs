using System;
using UnityEngine;

// Land that was sea floor not long ago. The ice of the ice age pressed cold land down; since it melted the land rises, and the waves washed the soil off as it came up.
// What is left: bare rock, soil in the cracks, and in sheltered hollows the clay of the old sea floor. Land that never had ice keeps its soil. SITE.md, "Raised land"
public static class RaisedLand
{
    // washed: 0..1, how much this was the sea's; bare: rock without soil; crack: in a crack of it; clay: a sheltered hollow with the sea's clay; soil: m of it on the rock (Svaberg)
    public struct Traces { public float washed, bare, crack, clay, soil; public Vector2 ice; }

    // 0..1: land the ice of the ice age lay on
    public static float Iced(float atSea) => 1f - SiteRules.Smooth(7f, 12f, atSea);

    // ice: the way it went, known for a real island (then there was ice, however warm it is here)
    // toSea: m; far from the open water the waves were small and the clay of the sea floor stayed
    // atSea: deg C, the year's mean at the height of the sea (how cold it is here, whatever the height)
    public static Traces At(double x, double z, float height, float atSea, float hollow, float degrees, SiteParams p, Vector2 ice = default, float toSea = 0f)
    {
        var t = new Traces(); if (p.raised <= 0f) return t; float iced = ice != Vector2.zero ? 1f : Iced(atSea); t.ice = ice; if (iced <= 0f) return t;
        float slow = TerrainNoise.Fbm((float)(x / 9000.0), (float)(z / 9000.0), 2, 81u), line = p.raised * iced * (1f + 0.5f * slow); t.washed = iced * (1f - SiteRules.Smooth(0.55f * line, line, Mathf.Max(0f, height))) * (1f - SiteRules.Smooth(0.4f, 1.6f, toSea / p.raisedReach * (1f + 0.6f * slow))); if (t.washed <= 0f) return t;
        t.clay = t.washed * SiteRules.Smooth(0.12f, 0.5f, hollow) * (1f - SiteRules.Smooth(4f, 12f, degrees)); t.crack = t.washed * Crack(x, z, p.crackSpacing);
        t.soil = Svaberg.At(x, z, new Svaberg.Place { height = height, degrees = degrees, hollow = hollow, washed = 1f, clay = t.clay, spacing = p.crackSpacing, ice = ice }).soil; t.bare = t.washed * (1f - t.clay) * (1f - SiteRules.Smooth(0.02f, 0.2f, t.soil)); return t;
    }

    // 0..1: rock splits along two sets of lines, some wide, some closed, none quite straight
    public static float Crack(double x, double z, float spacing) { Each(x, z, spacing, out var a, out var b); return Mathf.Max(In(a), In(b)); }
    static float In(Vector3 c) => c.y <= 0f ? 0f : c.z * (1f - SiteRules.Smooth(0.5f * c.y, c.y + 1.5f, c.x));

    // The crack whose edge is nearest: off, m from its middle, and half, m, of its width; half 0: none
    public static void Split(double x, double z, float spacing, out float off, out float half) { Each(x, z, spacing, out var a, out var b); var c = b.y > 0f && (a.y <= 0f || b.x - b.y < a.x - a.y) ? b : a; off = c.x; half = c.y; }

    static void Each(double x, double z, float spacing, out Vector3 first, out Vector3 second)
    {
        float F(double size, uint seed) => TerrainNoise.Fbm((float)(x / size), (float)(z / size), 2, seed); double bx = x + 90.0 * F(520.0, 83u) + 16.0 * F(75.0, 87u), bz = z + 90.0 * F(520.0, 84u) + 16.0 * F(75.0, 88u);
        float side = F(300.0, 89u), a = SiteRules.Smooth(-0.35f, 0.05f, side), b = 1f - SiteRules.Smooth(-0.05f, 0.35f, side);      // where one set is open the other is often closed
        first = Set(0.906 * bx + 0.423 * bz, -0.423 * bx + 0.906 * bz, spacing, a, 85u); second = Set(-0.454 * bx + 0.891 * bz, -0.891 * bx - 0.454 * bz, 1.4f * spacing, b, 86u);
    }
    // off, half, open of the nearest edge
    static Vector3 Set(double across, double along, float spacing, float share, uint seed)
    {
        long c = (long)Math.Floor(across / spacing); var best = new Vector3(1e9f, 0f, 0f); for (long i = c - 1; i <= c + 1; i++)
        {
            float U(uint k) => (TerrainNoise.Hash(unchecked((uint)i), k, seed) >> 8) * (1f / 16777216f); float off = (float)Math.Abs((i + 0.05 + 0.9 * U(1u)) * spacing - across), open = share * SiteRules.Smooth(-0.2f, 0.2f, TerrainNoise.Fbm((float)(along / 60.0), i * 7.31f, 2, seed + 9u) + 0.3f * U(3u) - 0.1f), half = (2.5f + 7f * U(2u) * U(2u)) * open; if (half < 0.5f) continue;
            if (off - half < best.x - best.y) best = new Vector3(off, half, open);
        }
        return best;
    }
}
