using System;
using UnityEngine;

// A hut of dry stone, a borie: a pointed dome over a round room, a door with a slab over it, a window or none. Only the shape; RockTiles lays the stones
[Serializable]
public sealed class StoneHut
{
    [Tooltip("Metres: the room, from the middle to the wall.")] public float room;
    [Tooltip("Metres: how thick the wall is at the ground.")] public float wall;
    [Tooltip("Metres: the top.")] public float high;
    [Tooltip("Metres: the upright part of the wall.")] public float upright;
    public Vector2 door;        // half its width, its height
    public float window;        // half its width, 0: none
    [Tooltip("Degrees from the door.")] public float windowAt;
    [Tooltip("Metres: how far the wall goes on under the ground, for slopes.")] public float foot;
    public static StoneHut Usual => new StoneHut { room = 1.75f, wall = 0.85f, high = 4.5f, upright = 1f, door = new Vector2(0.48f, 1.9f), window = 0.22f, windowAt = 115f, foot = 2.2f };

    public Bounds Box => new Bounds(new Vector3(0f, (high - foot) * 0.5f, 0f), new Vector3(2f * (room + wall) + 1f, high + foot + 1f, 2f * (room + wall) + 1f));
    // Metres into the room from its wall, below 0 outside it
    public float Room(Vector3 p) => Mathf.Min((Dome(room, high - 0.75f * wall, upright, p.y) - Mathf.Sqrt(p.x * p.x + p.z * p.z)) * 0.8f, high - 0.75f * wall - p.y);
    // Radius of a pointed dome at a height
    static float Dome(float r, float high, float upright, float y) { if (y <= upright) return r + (upright - y) * 0.06f; float t = Mathf.Clamp01((y - upright) / (high - upright)); return r * Mathf.Pow(1f - Mathf.Pow(t, 1.5f), 0.8f); }

    // Metres to the nearest surface, about; above 0 in the wall. The door looks along +z
    public float Inside(Vector3 p)
    {
        float r = Mathf.Sqrt(p.x * p.x + p.z * p.z), outer = Mathf.Min((Dome(room + wall, high, upright, p.y) - r) * 0.8f, high - p.y), inner = Room(p), d = Mathf.Min(outer, -inner); d = Mathf.Min(d, p.y + foot);
        if (p.z > 0f) { float w = door.x * (1.08f - 0.1f * p.y / door.y); d = Mathf.Min(d, Mathf.Max(Mathf.Abs(p.x) - w, p.y - door.y)); }
        if (window > 0f) { float a = windowAt * Mathf.Deg2Rad; var way = new Vector2(Mathf.Sin(a), Mathf.Cos(a)); if (p.x * way.x + p.z * way.y > 0f) d = Mathf.Min(d, Mathf.Max(Mathf.Abs(p.x * way.y - p.z * way.x) - window, Mathf.Abs(p.y - 1.35f) - window * 0.9f)); } return d;
    }
    // The slabs that carry the stones over the openings: middle, turn about up in degrees, half their size. Of the door, then of the window
    public (Vector3 at, float turn, Vector3 half)[] Slabs()
    {
        float R(float y) => Dome(room + wall, high, upright, y); (Vector3, float, Vector3) Over(float turn, float y, float half) { float a = turn * Mathf.Deg2Rad, outer = R(y), inner = Dome(room, high - 0.75f * wall, upright, y), m = 0.5f * (outer + inner); return (new Vector3(Mathf.Sin(a) * m, y, Mathf.Cos(a) * m), turn, new Vector3(half + 0.3f, 0.085f, 0.5f * (outer - inner) + 0.1f)); }
        return window > 0f ? new[] { Over(0f, door.y + 0.07f, door.x), Over(windowAt, 1.35f + window * 0.9f + 0.07f, window) } : new[] { Over(0f, door.y + 0.07f, door.x) };
    }
}
