using System.Collections.Generic;
using UnityEngine;

// The ground of GemsWaterLab as rock in three dimensions: GemsLabGround (one height at each place) with what a height cannot hold: sea stacks and an arch in the bay,
// and a cave beside the fall that the plunge pool runs into, under the land. Plain maths, any thread. Above 0 in rock, below 0 in air, as everywhere in the terrain.
public sealed class GemsLabRock
{
    struct Boulder { public Vector3 at, over; public Quaternion back; public float size, reach; public int id; }   // over: 1 / its half axes
    struct Room { public float x, z, half, mid, high; }   // the cave: its middle line, half its width, the height of its middle and half of its own
    readonly List<Boulder> _boulders = new List<Boulder>();
    static readonly Room[] kCave =
    {
        new Room { x = -0.6f, z = 47.6f, half = 1.5f, mid = 3.1f, high = 1.7f }, new Room { x = 3.2f, z = 50.4f, half = 1.8f, mid = 3.2f, high = 1.9f }, new Room { x = 6.6f, z = 54.2f, half = 3f, mid = 3.3f, high = 2.2f },
    };
    const float kCaveX0 = -3f, kCaveX1 = 10.6f, kCaveZ0 = 45.2f, kCaveZ1 = 58.2f;   // nothing of the cave outside this
    public static readonly Vector2 CaveEnd = new Vector2(6.6f, 54.2f);

    // The land and the bottom of the sea, without what is hollow or overhangs.
    public static float Height(Vector2 p) => Mathf.Max(GemsLabGround.Height(p), GemsLabGround.SeaFloor - 1f);

    public int Count => _boulders.Count;
    // half: its half axes before it is turned. The same lumpy ball as the lab's small stones.
    public void Add(Vector3 at, Quaternion turn, Vector3 half, int id) =>
        _boulders.Add(new Boulder { at = at, back = new Quaternion(-turn.x, -turn.y, -turn.z, turn.w), over = new Vector3(1f / half.x, 1f / half.y, 1f / half.z), size = Mathf.Min(half.x, Mathf.Min(half.y, half.z)), reach = 1.45f * Mathf.Max(half.x, Mathf.Max(half.y, half.z)), id = id });

    // How far a lumpy ball reaches in the direction b.
    public static float Lump(Vector3 b, int id) =>
        0.75f + 0.5f * GemsLabGround.Noise(new Vector2(b.x + b.y * 0.7f, b.z - b.y * 0.6f) * 1.7f + new Vector2(id, id)) + 0.16f * GemsLabGround.Noise(new Vector2(b.x - b.y, b.z + b.y) * 5f + new Vector2(id, 3f));

    // Is there more here than one height?
    public bool Near(float x, float z, float by)
    {
        if (x > kCaveX0 - by && x < kCaveX1 + by && z > kCaveZ0 - by && z < kCaveZ1 + by) return true;
        foreach (var b in _boulders) if (Mathf.Abs(x - b.at.x) < b.reach + by && Mathf.Abs(z - b.at.z) < b.reach + by) return true;
        return false;
    }

    // h: Height there.
    public float Density(float x, float y, float z, float h)
    {
        float d = h - y;
        if (x > kCaveX0 && x < kCaveX1 && z > kCaveZ0 && z < kCaveZ1) d = Mathf.Min(d, -Cave(x, y, z));
        foreach (var b in _boulders)
        {
            if (Mathf.Abs(x - b.at.x) >= b.reach || Mathf.Abs(z - b.at.z) >= b.reach) continue;
            Vector3 q = Vector3.Scale(b.back * (new Vector3(x, y, z) - b.at), b.over); float r = q.magnitude; d = Mathf.Max(d, (Lump(r > 1e-4f ? q / r : Vector3.up, b.id) - r) * b.size);
        }
        return d;
    }

    // Above 0 inside the cave.
    static float Cave(float x, float y, float z)
    {
        Along(x, z, out float off, out Room r); float a = off / r.half, b = (y - r.mid) / r.high;
        return (1f - Mathf.Sqrt(a * a + b * b)) * Mathf.Min(r.half, r.high) + 0.4f * (GemsLabGround.Noise(new Vector2(x + 0.8f * y, z - 0.6f * y) * 0.9f) - 0.5f);
    }
    static void Along(float x, float z, out float off, out Room at)
    {
        float best = 1e9f; at = kCave[0];
        for (int i = 0; i < kCave.Length - 1; i++)
        {
            Room a = kCave[i], b = kCave[i + 1]; float dx = b.x - a.x, dz = b.z - a.z, t = Mathf.Clamp01(((x - a.x) * dx + (z - a.z) * dz) / (dx * dx + dz * dz)), u = x - a.x - dx * t, v = z - a.z - dz * t, m = u * u + v * v;
            if (m >= best) continue; best = m; at = new Room { half = Mathf.Lerp(a.half, b.half, t), mid = Mathf.Lerp(a.mid, b.mid, t), high = Mathf.Lerp(a.high, b.high, t) };
        }
        off = Mathf.Sqrt(best);
    }
    // Metres to the wall of the cave at the height of its middle, below 0 inside.
    static float CaveWall(Vector2 p)
    {
        if (p.x < kCaveX0 - 2f || p.x > kCaveX1 + 2f || p.y < kCaveZ0 - 2f || p.y > kCaveZ1 + 2f) return 100f;
        Along(p.x, p.y, out float off, out Room r); return off - r.half;
    }

    // The still water of the lab, with the plunge pool going on into the cave.
    public static GemsStill Water(Vector2 p)
    {
        var w = GemsLabGround.Water(p); float past = CaveWall(p); if (past > 2f) return w;
        w.level = Mathf.Max(w.level, GemsLabGround.PlungeLevel - Mathf.Max(0f, past - 0.6f) * 3f); if (past < 0.6f) { w.upper = -100f; w.pond = true; } return w;
    }

    // 0..1: bare rock. The boulders, the ground at their feet, and the cave.
    public float Bare(Vector2 p)
    {
        float most = 1f - GemsLabGround.Smooth((CaveWall(p) + 0.2f) / 0.8f);
        foreach (var b in _boulders) most = Mathf.Max(most, 1f - GemsLabGround.Smooth((new Vector2(p.x - b.at.x, p.y - b.at.z).magnitude - 0.75f * b.reach) / 0.8f));
        return most;
    }
    public float Soft(Vector2 p) => GemsLabGround.Soft(p) * (1f - 0.95f * Bare(p));
}
