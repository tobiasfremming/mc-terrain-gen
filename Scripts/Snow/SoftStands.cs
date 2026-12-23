using System;
using System.Collections.Generic;
using UnityEngine;

// What stands in the snow and the sand and has no collider the snow's look round (SnowGround) could find: stones and trees that are only drawn. Whoever draws them answers Ask.
// Only the sand drifts of a storm use it (Shaders/Snow/SandDrift.hlsl); snow lies as before.
public static class SoftStands
{
    // A round thing: world x / z, the height of the ground at its foot, its radius there, and how high a drift behind it can get at most (m)
    public struct Stand { public Vector2 at; public float foot, radius, high; }

    // Add what stands within so many metres (a square) of the middle. Asked every two seconds, on the main thread.
    public static event Action<List<Stand>, Vector2, float> Ask;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Clear() => Ask = null;
    internal static void Gather(List<Stand> to, Vector2 middle, float half) { to.Clear(); Ask?.Invoke(to, middle, half); }

    // Sand behind a trunk or a post comes about as high as that is wide and a little more; the rest blows past both sides
    public static float TrunkHigh(float radius, float height) => Mathf.Min(Mathf.Min(2.4f * radius + 0.15f, 0.9f), 0.8f * height);

    // A stone: one circle, or two in a row when it is long. vertices: in the world; ground: the height there
    public static void Stone(List<Stand> to, List<Vector3> vertices, Func<float, float, float> ground)
    {
        Vector2 m = Vector2.zero; float top = float.MinValue; foreach (var v in vertices) { m += new Vector2(v.x, v.z) / vertices.Count; top = Mathf.Max(top, v.y); }
        float g = ground(m.x, m.y), high = top - g; if (!(high > 0.1f)) return;
        // its outline at the ground
        Vector2 c = Vector2.zero; int n = 0; bool At(Vector3 v) => v.y > g - 0.15f * high && v.y < g + 0.35f * high;
        foreach (var v in vertices) if (At(v)) { c += new Vector2(v.x, v.z); n++; }
        if (n < 8) return; c /= n; float xx = 0f, xz = 0f, zz = 0f;
        foreach (var v in vertices) if (At(v)) { float x = v.x - c.x, z = v.z - c.y; xx += x * x / n; xz += x * z / n; zz += z * z / n; }
        float mean = 0.5f * (xx + zz), off = Mathf.Sqrt(0.25f * (xx - zz) * (xx - zz) + xz * xz), a = 0.5f * Mathf.Atan2(2f * xz, xx - zz);
        float length = Mathf.Sqrt(2f * (mean + off)), wide = Mathf.Sqrt(2f * Mathf.Max(mean - off, 0f)); var way = new Vector2(Mathf.Cos(a), Mathf.Sin(a));      // of an ellipse's outline
        var s = new Stand { at = c, foot = g, radius = 0.5f * (length + wide), high = 0.75f * high };
        if (length < 1.25f * wide) { to.Add(s); return; }
        s.radius = wide; for (int k = -1; k <= 1; k += 2) { s.at = c + way * (k * (length - wide)); s.foot = ground(s.at.x, s.at.y); to.Add(s); }
    }

    // How thick a trunk is, 0.3 to 1.2 m over its foot, from its own mesh (standing at 0, not scaled); 0: it cannot be read
    public static float Trunk(Mesh mesh)
    {
        if (mesh == null || !mesh.isReadable) return 0f;
        var all = new List<Vector3>(); mesh.GetVertices(all); return Trunk(all);
    }
    public static float Trunk(List<Vector3> all)
    {
        Vector2 c = Vector2.zero; int n = 0; bool At(Vector3 v) => v.y > 0.3f && v.y < 1.2f && v.x * v.x + v.z * v.z < 2.25f;
        foreach (var v in all) if (At(v)) { c += new Vector2(v.x, v.z); n++; }
        if (n < 3) return 0f; c /= n; float r = 0f; foreach (var v in all) if (At(v)) r += (new Vector2(v.x, v.z) - c).magnitude / n;
        return r;
    }
}
