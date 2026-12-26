using System;
using UnityEngine;

// Where feet and balls are in rock. All it asks is the density at a place, above 0 in rock.
public static class GemsFooting
{
    public const float Eye = 1.6f, StepUp = 0.55f;   // m: your eyes over your feet; what you step up without a jump

    // How far the eye gets from one place to the next: cliffs, roofs and the sides of tunnels stop you, and you slide along them.
    public static Vector3 Walls(Func<Vector3, float> rock, Vector3 from, Vector3 to, bool flying)
    {
        if (!Blocked(rock, to, flying) || Blocked(rock, from, flying)) return to;   // buried: out again, any way
        Vector3 a = new Vector3(to.x, from.y, to.z); if (!Blocked(rock, a, flying)) return a;
        a = new Vector3(to.x, to.y, from.z); if (!Blocked(rock, a, flying)) return a; a = new Vector3(from.x, to.y, to.z); if (!Blocked(rock, a, flying)) return a;
        a = new Vector3(from.x, to.y, from.z); return Blocked(rock, a, flying) ? from : a;
    }
    public static bool Blocked(Func<Vector3, float> rock, Vector3 eye, bool flying)
    {
        if (flying) return rock(eye) > -0.12f;
        for (float y = 0.12f; y > StepUp - Eye; y -= 0.44f)
            for (int k = 0; k < 5; k++) if (rock(eye + new Vector3(k == 1 ? 0.22f : k == 2 ? -0.22f : 0f, y, k == 3 ? 0.22f : k == 4 ? -0.22f : 0f)) > 0f) return true;
        return false;
    }

    // The ground under y: down to the first rock; if y is in rock, up out of it, but no further than `up` (then y: a wall).
    public static float Under(Func<Vector3, float> rock, float x, float y, float z, float up = 1.5f, float down = 200f)
    {
        float at = y, d = rock(new Vector3(x, at, z));
        if (d > 0f) { for (at += 0.1f; at <= y + up; at += 0.1f) if (rock(new Vector3(x, at, z)) <= 0f) return Between(rock, x, at - 0.1f, at, z); return y; }
        while (at > y - down) { float was = at; at -= Mathf.Clamp(-0.6f * d, 0.05f, 1f); d = rock(new Vector3(x, at, z)); if (d > 0f) return Between(rock, x, at, was, z); }
        return at;
    }
    static float Between(Func<Vector3, float> rock, float x, float inRock, float inAir, float z)
    {
        for (int k = 0; k < 7; k++) { float m = 0.5f * (inRock + inAir); if (rock(new Vector3(x, m, z)) > 0f) inRock = m; else inAir = m; } return inAir;
    }
    // The roof over y, no further than `most` up.
    public static float Over(Func<Vector3, float> rock, float x, float y, float z, float most)
    {
        for (float at = y; at < y + most; at += 0.1f) if (rock(new Vector3(x, at, z)) > 0f) return at; return y + most;
    }
    // Out of the rock, and how much of a metre of change there is in a metre.
    public static Vector3 Out(Func<Vector3, float> rock, Vector3 p, out float steep)
    {
        const float e = 0.12f; var g = new Vector3(rock(p - new Vector3(e, 0f, 0f)) - rock(p + new Vector3(e, 0f, 0f)), rock(p - new Vector3(0f, e, 0f)) - rock(p + new Vector3(0f, e, 0f)), rock(p - new Vector3(0f, 0f, e)) - rock(p + new Vector3(0f, 0f, e))) / (2f * e);
        steep = Mathf.Max(g.magnitude, 0.2f); return g.sqrMagnitude > 1e-8f ? g.normalized : Vector3.up;
    }
}
