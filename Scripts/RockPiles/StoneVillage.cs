using System.Collections.Generic;
using UnityEngine;

// A settlement of dry stone huts: they stand round a yard with their doors to it, big ones and small ones, with low walls for the animals between and behind them. Only the plan
public sealed class StoneVillage
{
    public struct House { public Vector2 at; public float turn; public StoneHut hut; public uint seed; }         // turn: degrees the door looks, from north to east
    public struct Wall { public Vector2 a, b; public float high, thick; }
    public readonly List<House> houses = new List<House>(); public readonly List<Wall> walls = new List<Wall>(); public float yard; public Vector2 gate;        // the way to where there is no hut
    static float U(uint a, uint b, uint c) => (TerrainNoise.Hash(a, b, c) >> 8) * (1f / 16777216f);

    public StoneVillage(uint seed, int huts)
    {
        yard = 5.5f + 1.25f * huts; float step = 360f / (huts + 1), at = 360f * U(seed, 1, 1), open = (at - 0.05f * step) * Mathf.Deg2Rad; gate = new Vector2(Mathf.Sin(open), Mathf.Cos(open));      // one place is left open: the way in
        for (int i = 0; i < huts; i++)
        {
            uint s = TerrainNoise.Hash(seed, (uint)i, 5u); float size = Mathf.Lerp(0.82f, 1.18f, U(s, 1, 2)); if (i == huts / 2) size = 1.3f; var h = StoneHut.Usual; h.room *= size; h.wall *= Mathf.Lerp(0.9f, 1.05f, size - 0.5f); h.high *= size * Mathf.Lerp(0.92f, 1.1f, U(s, 2, 2)); h.upright *= size; if (U(s, 3, 2) < 0.4f || size < 0.9f) h.window = 0f; h.windowAt = U(s, 4, 2) < 0.5f ? 110f : 250f;
            float a = at + step * (i + 0.8f + 0.3f * (U(s, 5, 2) - 0.5f)), away = yard + 2.2f * (U(s, 6, 2) - 0.4f), r = a * Mathf.Deg2Rad; houses.Add(new House { at = new Vector2(Mathf.Sin(r), Mathf.Cos(r)) * away, turn = a + 180f + 34f * (U(s, 7, 2) - 0.5f), hut = h, seed = s });
        }
        for (int i = 0; i + 1 < huts; i++) if (U(seed, (uint)i, 9) < 0.75f) Join(houses[i], houses[i + 1], 0.85f + 0.3f * U(seed, (uint)i, 10));
        var big = houses[huts / 2]; var back = big.at.normalized; var side = new Vector2(back.y, -back.x); Vector2 p = big.at + side * (big.hut.room + big.hut.wall), q = p + back * 7f + side * 2f, t = q - side * 9f + back * 1.5f, e = big.at - side * (big.hut.room + big.hut.wall) + back * 1.2f;       // a pen behind the big one, with a gap to go in
        walls.Add(new Wall { a = p, b = q, high = 1.1f, thick = 0.6f }); walls.Add(new Wall { a = q, b = t, high = 1.1f, thick = 0.6f }); walls.Add(new Wall { a = t, b = Vector2.Lerp(t, e, 0.72f), high = 1.1f, thick = 0.6f });
    }
    // About how far a scattered one reaches from its middle, m
    public static float Wide(int huts) => 9f + 6.5f * Mathf.Sqrt(huts);
    public readonly List<VillageLanes.Lane> lanes = new List<VillageLanes.Lane>(); public Vector2 hearth; public const float Paved = 3.3f, Pit = 0.62f;      // the fire, and how far the square round it is paved
    // Huts along lanes that an L-system has grown (VillageLanes), their doors to the lane. One hut alone: a shelter out in the fields
    public static StoneVillage Scattered(uint seed, int huts) => new StoneVillage(seed, huts, Wide(huts));
    static StoneHut Hut(uint s) { float size = Mathf.Lerp(0.78f, 1.25f, Mathf.Pow(U(s, 1, 2), 1.4f)); var h = StoneHut.Usual; h.room *= size; h.wall *= Mathf.Lerp(0.9f, 1.05f, size - 0.5f); h.high *= size * Mathf.Lerp(0.9f, 1.12f, U(s, 2, 2)); h.upright *= size; if (U(s, 3, 2) < 0.5f || size < 0.9f) h.window = 0f; h.windowAt = U(s, 4, 2) < 0.5f ? 110f : 250f; return h; }
    StoneVillage(uint seed, int huts, float wide)
    {
        yard = wide; float way = 6.2832f * U(seed, 1, 21); gate = new Vector2(Mathf.Sin(way), Mathf.Cos(way)); if (huts == 1) { uint s = TerrainNoise.Hash(seed, 0u, 22u); houses.Add(new House { turn = way * Mathf.Rad2Deg + 90f * (U(s, 7, 2) - 0.5f), hut = Hut(s), seed = s }); return; }
        // longer streets, or others, until there is room for all; else the most there was room for
        var tryLanes = new List<VillageLanes.Lane>(); var places = new List<VillageLanes.Place>(); var tryHouses = new List<House>(); var on = new List<int>(); var bestOn = new List<int>(); for (uint t = 0; t < 12 && houses.Count < huts; t++)
        {
            VillageLanes.Grow(TerrainNoise.Hash(seed, t, 27u), 2 + (int)(t / 3), way, tryLanes, places); int end = tryLanes.FindIndex(l => l.from == -1); while (true) { int next = tryLanes.FindIndex(l => l.from == end && l.wide == tryLanes[end].wide); if (next < 0) break; end = next; }
            var o = tryLanes[end].b; if (o.magnitude > wide) continue; var goes = o.normalized; tryLanes.Add(new VillageLanes.Lane { a = o, b = goes * (wide + 3f), wide = tryLanes[end].wide, from = end });      // on, straight out of the village
            tryHouses.Clear(); on.Clear(); places.Sort((a, b) => a.at.sqrMagnitude.CompareTo(b.at.sqrMagnitude)); for (int i = 0; i < places.Count && tryHouses.Count < huts; i++) for (uint k = 0; k < 3; k++)
            {
                var q = places[i]; uint s = TerrainNoise.Hash(seed, (uint)i * 3u + k, 28u + t); var h = Hut(s); float r = h.room + h.wall; var at = q.at + q.side * (0.5f * tryLanes[q.lane].wide + r + 0.35f + (0.5f + k) * U(s, 5, 2)); if (at.magnitude > wide - r - 0.3f || at.magnitude < Paved + r + 0.4f) continue;
                bool free = true; foreach (var b in tryHouses) free &= (b.at - at).magnitude > r + b.hut.room + b.hut.wall + 0.9f; foreach (var l in tryLanes) free &= VillageLanes.Away(l, at) > 0.5f * l.wide + r + 0.25f; if (!free) continue; tryHouses.Add(new House { at = at, turn = Mathf.Atan2(-q.side.x, -q.side.y) * Mathf.Rad2Deg + 30f * (U(s, 7, 2) - 0.5f), hut = h, seed = s }); on.Add(q.lane); break;
            }
            if (tryHouses.Count <= houses.Count) continue; houses.Clear(); houses.AddRange(tryHouses); lanes.Clear(); lanes.AddRange(tryLanes); bestOn.Clear(); bestOn.AddRange(on); gate = goes;
        }
        // only the lanes somebody goes on
        var used = new bool[lanes.Count]; bestOn.Add(lanes.Count - 1); foreach (int i in bestOn) for (int k = i; k >= 0 && !used[k]; k = lanes[k].from) used[k] = true; for (int i = lanes.Count - 1; i >= 0; i--) if (!used[i]) lanes.RemoveAt(i); for (int i = 0; i < lanes.Count; i++) { var l = lanes[i]; l.from = -1; lanes[i] = l; }
        for (int i = 0; i < houses.Count; i++) for (int j = i + 1; j < houses.Count; j++) { var a = houses[i]; var b = houses[j]; var d = b.at - a.at; float len = d.magnitude; if (len > 13f || U(a.seed, b.seed, 25) > 0.6f || Mathf.Abs(Mathf.DeltaAngle(a.turn, Mathf.Atan2(d.x, d.y) * Mathf.Rad2Deg)) < 50f || Mathf.Abs(Mathf.DeltaAngle(b.turn, Mathf.Atan2(-d.x, -d.y) * Mathf.Rad2Deg)) < 50f) continue; bool free = true; foreach (var o in houses) { float t = Mathf.Clamp01(Vector2.Dot(o.at - a.at, d) / (len * len)); free &= o.seed == a.seed || o.seed == b.seed || (a.at + t * d - o.at).magnitude > o.hut.room + o.hut.wall + 1f; } for (int k = 0; k <= 12; k++) free &= Street(a.at + k / 12f * d) > 0.45f; if (free) Join(a, b, 0.85f + 0.3f * U(a.seed, b.seed, 26)); }
    }
    // Metres from the edge of the nearest lane or of the square, below 0 on them
    public float Street(Vector2 p) { float o = lanes.Count > 0 ? (p - hearth).magnitude - Paved : 1e9f; foreach (var l in lanes) o = Mathf.Min(o, VillageLanes.Away(l, p) - 0.5f * l.wide); return o; }
    // Metres into the paving; its stones are one row thick, 0 to 0.15 m up. And into the ring of stones round the fire
    public float Laid(Vector3 p) { var q = new Vector2(p.x, p.z); if (lanes.Count == 0 || (q - hearth).sqrMagnitude < (Pit + 0.3f) * (Pit + 0.3f)) return -1f; return Mathf.Min(0.085f - Mathf.Abs(p.y - 0.075f), 0.15f + 0.3f * TerrainNoise.Fbm(q.x * 0.55f, q.y * 0.55f, 2, 91u) - Street(q)); }
    public float Ring(Vector3 p) => 0.15f - new Vector2((new Vector2(p.x, p.z) - hearth).magnitude - Pit, Mathf.Max(0f, Mathf.Abs(p.y - 0.08f) - 0.06f)).magnitude;
    void Join(House a, House b, float high) { var d = (b.at - a.at).normalized; walls.Add(new Wall { a = a.at + d * (a.hut.room + 0.5f * a.hut.wall), b = b.at - d * (b.hut.room + 0.5f * b.hut.wall), high = high, thick = 0.55f }); }

    // Metres into the wall, about; y is the height over the ground there. It leans in a little and its top has sunk here and there
    public static float Inside(in Wall w, Vector2 p, float y)
    {
        var d = w.b - w.a; float len = d.magnitude, t = Mathf.Clamp(Vector2.Dot(p - w.a, d) / Mathf.Max(len, 0.01f), 0f, len), top = w.high * (1f + 0.35f * TerrainNoise.Fbm(p.x * 0.35f, p.y * 0.35f, 3, 77u)); var off = p - (w.a + d / Mathf.Max(len, 0.01f) * t); return Mathf.Min(0.5f * w.thick * (1.25f - 0.4f * y / w.high) - off.magnitude, Mathf.Min(top - y, y + 0.25f));
    }
}
