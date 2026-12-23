using System.Collections.Generic;
using UnityEngine;

// Finds a place on a land where a ground lies, and where to stand to see it. Plain maths on the density field.
public static class GroundSpot
{
    public struct Spot { public bool found; public Vector3 at, normal, stand; public float yaw, share; }    // share: how much of the ground within 12 m is it
    const int kTries = 400; const float kHalf = 1500f, kStep = 2f;

    static float Hash(int seed, int i) { unchecked { uint h = (uint)(seed * 374761393 + i * 668265263); h = (h ^ (h >> 13)) * 1274126177u; h ^= h >> 16; return (h & 0xFFFFFF) / 16777216f; } }

    public static bool Surface(DensityField f, float x, float z, out Vector3 at, out Vector3 normal)
    {
        at = normal = Vector3.up; if (f == null) return false; if (!f.TryGetHeightBounds(out float lo, out float hi)) { lo = -100f; hi = 400f; }
        float air = hi + kStep; for (float y = air; y >= lo - kStep; y -= kStep)
        {
            if (f.Sample(new Vector3(x, y, z)) <= 0f) { air = y; continue; }
            float ground = y; for (int i = 0; i < 14; i++) { float mid = 0.5f * (air + ground); if (f.Sample(new Vector3(x, mid, z)) > 0f) ground = mid; else air = mid; }
            at = new Vector3(x, 0.5f * (air + ground), z); var g = f.Gradient(at, 0.5f, 0f); normal = g.sqrMagnitude > 1e-12f ? -g.normalized : Vector3.up; return true;
        }
        return false;
    }

    static float Of(LandType l, GroundType g, Vector3 at, Vector3 n) { var s = l.Shares(n.y, at.y); return (l.steep == g ? s.steep : 0f) + (l.middle == g ? s.middle : 0f) + (l.flat == g ? s.flat : 0f); }

    // How much of the ground round a point is g: the point and two rings, 5 and 12 m
    public static float Share(DensityField f, LandType l, GroundType g, Vector3 at)
    {
        float sum = 0f; int n = 0; for (int i = -1; i < 12; i++) { float a = i * Mathf.PI / 3f + (i >= 6 ? 0.5f : 0f), r = i < 0 ? 0f : i < 6 ? 5f : 12f; if (Surface(f, at.x + r * Mathf.Cos(a), at.z + r * Mathf.Sin(a), out var p, out var up)) { sum += Of(l, g, p, up); n++; } }
        return n > 0 ? sum / n : 0f;
    }

    // The first good place of 400, or the best of them: its share says how good
    public static Spot Find(DensityField f, LandType l, GroundType g, int seed)
    {
        var best = new Spot(); if (f == null || l == null || g == null || !l.Whole || (l.steep != g && l.middle != g && l.flat != g)) return best;
        for (int i = 0; i < kTries && best.share < 0.85f; i++)
        {
            if (i >= 120 && best.share >= 0.6f) break;
            float x = (2f * Hash(seed, 2 * i) - 1f) * kHalf, z = (2f * Hash(seed, 2 * i + 1) - 1f) * kHalf; if (!Surface(f, x, z, out var p, out var n) || Of(l, g, p, n) <= Mathf.Max(best.share - 0.2f, 0.02f)) continue;
            float share = Share(f, l, g, p); if (share <= best.share || !Stand(f, p, n, out var stand, out float yaw)) continue; best = new Spot { found = true, at = p, normal = n, share = share, stand = stand, yaw = yaw };
        }
        return best;
    }

    // Where a foot holds: here, or a gentle place 14 to 38 m off, else 10; there you look this way
    static readonly float[] s_away = { 14f, 18f, 22f, 26f, 30f, 34f, 38f, 10f };
    static bool Stand(DensityField f, Vector3 p, Vector3 n, out Vector3 stand, out float yaw)
    {
        stand = p; yaw = 0f; if (n.y > 0.78f) return true;
        foreach (float r in s_away)
            for (int i = 0; i < 12; i++)
            {
                float a = i * Mathf.PI / 6f; if (!Surface(f, p.x + r * Mathf.Cos(a), p.z + r * Mathf.Sin(a), out var q, out var up) || up.y < 0.78f) continue;
                stand = q; yaw = Mathf.Atan2(p.x - q.x, p.z - q.z) * Mathf.Rad2Deg; return true;
            }
        return false;
    }

    // The land with most of it round its best spot. Null: no land has it yet
    public static LandType Best(GroundType g, IEnumerable<LandType> lands, int seed, out Spot spot)
    {
        LandType best = null; spot = default; foreach (var l in LandsOf(g, lands)) { var s = Find(l.world != null ? l.world.defaultDensity : null, l, g, seed); if (s.found && (best == null || s.share > spot.share + 0.1f)) { best = l; spot = s; } }
        return best;
    }

    public static List<LandType> LandsOf(GroundType g, IEnumerable<LandType> lands) { var o = new List<LandType>(); if (g != null) foreach (var l in lands) if (l != null && l.Whole && (l.steep == g || l.middle == g || l.flat == g)) o.Add(l); return o; }
}
