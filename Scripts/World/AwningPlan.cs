using System;
using System.Collections.Generic;
using UnityEngine;

// Where the shades of a hamlet stand: one at the square, one along a lane, lean-tos against some huts and a few between them. Never in a lane or a doorway, nor over the fire. Any thread, the same for the same seed
public static class AwningPlan
{
    public const float Lane = 0.2f, Fire = 1.7f, Door = 0.85f, DoorLong = 3.2f;      // m left free: beside a lane, round the fire, to both sides of the middle of a door, before it
    static float U(uint a, uint b) => Branches.U(a, b, 62);

    // ground: height at a place of the plan. taken: what else stands there, m to it (0 or less: in it); none: nothing
    public static List<Awning.Site> Of(StoneVillage plan, uint seed, bool lone, Func<float, float, float> ground, Func<Vector2, float> taken = null)
    {
        var o = new List<Awning.Site>(); seed = TerrainNoise.Hash(seed, 9u, 60u); bool Try(Awning.Site s) { if (!Free(plan, s, o, ground, taken)) return false; o.Add(s); return true; }
        if (lone) { if (U(seed, 1) < 0.5f) Lean(0); return o; }
        // at the square, its front to the fire
        float at = 6.2832f * U(seed, 2); for (uint i = 0; i < 60; i++)
        {
            uint k = TerrainNoise.Hash(seed, i, 63u); float u = U(k, 1), b = Mathf.Lerp(1.0f, 1.4f, U(k, 3)) * (i < 30 ? 1f : 0.8f); var kind = u < 0.5f ? Awning.Kind.Four : u < 0.75f ? Awning.Kind.Ridge : Awning.Kind.Sail; if (kind == Awning.Kind.Sail) b *= 1.3f; float a = at + i * 2.4f, away = Fire + 0.3f + b + 0.3f + 2.2f * U(k, 4) + i * 0.03f; var d = new Vector2(Mathf.Sin(a), Mathf.Cos(a)); if (Try(new Awning.Site { kind = kind, at = plan.hearth + d * away, half = new Vector2(Mathf.Lerp(1.2f, 1.75f, U(k, 2)) * (i < 30 ? 1f : 0.85f) + 0.3f, b + 0.3f), turn = a * Mathf.Rad2Deg + 180f + 16f * (U(k, 5) - 0.5f), seed = k, house = -1 })) break;
        }
        // along a lane
        if (U(seed, 3) < 0.75f) for (uint i = 0; i < 40 && plan.lanes.Count > 0; i++) { uint k = TerrainNoise.Hash(seed, i, 64u); var l = plan.lanes[(int)(k % (uint)plan.lanes.Count)]; var d = l.b - l.a; float len = d.magnitude; if (len < 3f) continue; d /= len; float s = U(k, 1) < 0.5f ? 1f : -1f, b = Mathf.Lerp(0.8f, 1.05f, U(k, 2)), a = Mathf.Lerp(1.9f, 3f, U(k, 3)) * (i < 20 ? 1f : 0.8f); var side = new Vector2(d.y, -d.x) * s; if (Try(new Awning.Site { kind = Awning.Kind.Long, at = Vector2.Lerp(l.a, l.b, U(k, 4)) + side * (0.5f * l.wide + b + 0.36f + Lane + 0.5f * U(k, 5)), half = new Vector2(a + 0.3f, b + 0.3f), turn = Mathf.Atan2(-side.x, -side.y) * Mathf.Rad2Deg, seed = k, house = -1 })) break; }
        for (int i = 0; i < plan.houses.Count; i++) if (U(seed, 100 + (uint)i) < 0.5f) Lean(i);
        // here and there between them
        int more = plan.houses.Count / 4 + (U(seed, 4) < 0.5f ? 1 : 0); for (uint i = 0; i < 50 && more > 0; i++) { uint k = TerrainNoise.Hash(seed, i, 65u); var h = plan.houses[(int)(k % (uint)plan.houses.Count)]; float a = 6.2832f * U(k, 1), r = h.hut.room + h.hut.wall + 1.7f + 1.5f * U(k, 2), u = U(k, 3); var d = new Vector2(Mathf.Sin(a), Mathf.Cos(a)); if (Try(new Awning.Site { kind = u < 0.45f ? Awning.Kind.Sail : u < 0.8f ? Awning.Kind.Four : Awning.Kind.Ridge, at = h.at + d * r, half = new Vector2(Mathf.Lerp(1.3f, 1.8f, U(k, 4)), Mathf.Lerp(1.3f, 1.7f, U(k, 5))) * (u < 0.45f && i < 35 ? 1.3f : 1f) + 0.25f * Vector2.one, turn = a * Mathf.Rad2Deg + 90f * (int)(4f * U(k, 6)) + 20f * (U(k, 7) - 0.5f), seed = k, house = -1 })) more--; }
        return o;

        void Lean(int i)
        {
            var h = plan.houses[i]; for (uint j = 0; j < 24; j++) { uint k = TerrainNoise.Hash(h.seed, j, 66u); float side = U(k, 1) < 0.5f ? -1f : 1f, off = Mathf.Lerp(62f, 180f, Mathf.Pow(U(k, 2), 1.3f)), turn = h.turn + side * off, a = Mathf.Lerp(0.95f, 1.35f, U(k, 3)) * (j < 12 ? 1f : 0.85f), b = 0.5f * Mathf.Lerp(1.7f, 2.4f, U(k, 4)) * (j < 12 ? 1f : 0.8f), t = turn * Mathf.Deg2Rad; if (h.hut.window > 0f && Mathf.Abs(Mathf.DeltaAngle(h.hut.windowAt, side * off)) < 30f) continue; if (Try(new Awning.Site { kind = Awning.Kind.LeanTo, at = h.at + new Vector2(Mathf.Sin(t), Mathf.Cos(t)) * (h.hut.room + h.hut.wall - 0.25f + b), half = new Vector2(a + 0.3f, b + 0.3f), turn = turn, seed = k, house = i })) return; }
        }
    }

    // Metres from a place to the ground a shade takes, below 0 on it
    public static float Away(in Awning.Site s, Vector2 p) { float a = s.turn * Mathf.Deg2Rad; p -= s.at; var q = new Vector2(Mathf.Abs(p.x * Mathf.Cos(a) - p.y * Mathf.Sin(a)) - s.half.x, Mathf.Abs(p.x * Mathf.Sin(a) + p.y * Mathf.Cos(a)) - s.half.y); return new Vector2(Mathf.Max(0f, q.x), Mathf.Max(0f, q.y)).magnitude + Mathf.Min(0f, Mathf.Max(q.x, q.y)); }
    // Before the door of a house, 0 or less: in the way that has to stay free
    public static float ToDoor(in StoneVillage.House h, Vector2 p) { float a = h.turn * Mathf.Deg2Rad, r = h.hut.room + h.hut.wall; p -= h.at; float x = p.x * Mathf.Cos(a) - p.y * Mathf.Sin(a), z = p.x * Mathf.Sin(a) + p.y * Mathf.Cos(a); return Mathf.Max(Mathf.Abs(x) - Door, Mathf.Max(-z, z - r - DoorLong)); }

    static bool Free(StoneVillage plan, in Awning.Site s, List<Awning.Site> others, Func<float, float, float> ground, Func<Vector2, float> taken)
    {
        float t = s.turn * Mathf.Deg2Rad, low = 1e9f, high = -1e9f; var right = new Vector2(Mathf.Cos(t), -Mathf.Sin(t)); var front = new Vector2(Mathf.Sin(t), Mathf.Cos(t)); int n = Mathf.CeilToInt(2f * s.half.x / 0.35f), m = Mathf.CeilToInt(2f * s.half.y / 0.35f);
        for (int j = 0; j <= m; j++) for (int i = 0; i <= n; i++)
        {
            var p = s.at + right * Mathf.Lerp(-s.half.x, s.half.x, i / (float)n) + front * Mathf.Lerp(-s.half.y, s.half.y, j / (float)m); if ((p - plan.hearth).magnitude < Fire) return false; foreach (var l in plan.lanes) if (VillageLanes.Away(l, p) - 0.5f * l.wide < Lane) return false;
            for (int h = 0; h < plan.houses.Count; h++) { var q = plan.houses[h]; if (h != s.house && (p - q.at).magnitude < q.hut.room + q.hut.wall + 0.3f) return false; if (ToDoor(q, p) < 0.1f) return false; } foreach (var w in plan.walls) { var d = w.b - w.a; float f = Mathf.Clamp01(Vector2.Dot(p - w.a, d) / d.sqrMagnitude); if ((p - w.a - f * d).magnitude < 0.6f * w.thick + 0.25f) return false; } foreach (var q in others) if (Away(q, p) < 0.5f) return false; if (taken != null && taken(p) < 0.3f) return false;
        }
        // not where the ground falls away under it. Only now: heights may have to be worked out
        for (int j = 0; j <= 4; j++) for (int i = 0; i <= 4; i++) { var p = s.at + right * (s.half.x * (0.5f * i - 1f)) + front * (s.half.y * (0.5f * j - 1f)); float g = ground(p.x, p.y); low = Mathf.Min(low, g); high = Mathf.Max(high, g); } return high - low < 0.17f * (s.half.x + s.half.y) + 0.25f;
    }
}
