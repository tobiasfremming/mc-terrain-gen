using System.Collections.Generic;
using UnityEngine;

// The boulders on GpuFloraLab's sea floor: a rounded lump worn flat on a few sides. Point() gives the surface in a
// direction, so a plant set with the same direction sits exactly on the stone. Pure.
public static class SeaRockShape
{
    static float H(int a, int b) { uint x = unchecked((uint)a * 747796405u + (uint)b * 2891336453u + 13u); x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; x ^= x >> 16; return (x & 0xFFFFFFu) / 16777216f; }

    static Vector3 PlaneOf(int seed, int k, out float at)
    {
        at = Mathf.Lerp(0.72f, 0.94f, H(seed, 10 * k + 3));
        return new Vector3(H(seed, 10 * k) * 2f - 1f, H(seed, 10 * k + 1) * 1.6f - 0.6f, H(seed, 10 * k + 2) * 2f - 1f).normalized;
    }

    // The surface in direction d (unit, the rock's own frame), relative to the rock's centre, turned into the world.
    public static Vector3 Point(in GpuFloraLayout.SeaRock r, Vector3 d)
    {
        float n = GpuFloraLayout.Noise(d.x * 1.5f + 3f * d.y + 20f, d.z * 1.5f - d.y + 20f, 500 + r.seed) - 0.5f, f = GpuFloraLayout.Noise(d.x * 4.3f + 2f * d.y + 20f, d.z * 4.3f + 3f * d.y + 20f, 900 + r.seed) - 0.5f;
        float s = 1f + 0.24f * n + 0.08f * f;
        for (int k = 0; k < 6; k++)
        {
            Vector3 p = PlaneOf(r.seed, k, out float at);
            float c = Vector3.Dot(d, p);
            if (c <= 0.05f) continue;
            float cut = at / c, h = Mathf.Clamp01(0.5f + 0.5f * (cut - s) / 0.09f);   // a soft minimum: worn, not sharp, edges
            s = Mathf.Lerp(cut, s, h) - 0.09f * h * (1f - h);
        }
        var l = new Vector3(d.x * r.half.x, d.y * r.half.y, d.z * r.half.z) * s;
        float a = r.yawDeg * Mathf.Deg2Rad, ca = Mathf.Cos(a), sa = Mathf.Sin(a);
        return new Vector3(l.x * ca + l.z * sa, l.y, -l.x * sa + l.z * ca);
    }

    public static Vector3 Normal(in GpuFloraLayout.SeaRock r, Vector3 d)
    {
        Vector3 t = Vector3.Cross(d, Mathf.Abs(d.y) < 0.9f ? Vector3.up : Vector3.right).normalized, b = Vector3.Cross(d, t);
        const float e = 0.03f;
        Vector3 n = Vector3.Cross(Point(r, (d + t * e).normalized) - Point(r, (d - t * e).normalized), Point(r, (d + b * e).normalized) - Point(r, (d - b * e).normalized)).normalized;
        return Vector3.Dot(n, Point(r, d)) < 0f ? -n : n;
    }

    // A cube blown up to a ball, n cells a side; positions relative to the centre.
    public static void Build(in GpuFloraLayout.SeaRock r, int n, List<Vector3> pos, List<Vector3> nrm, List<uint> tris)
    {
        Vector3[] ax = { Vector3.right, Vector3.left, Vector3.up, Vector3.down, Vector3.forward, Vector3.back };
        foreach (var f in ax)
        {
            Vector3 u = new(f.y, f.z, f.x), v = Vector3.Cross(f, u);
            uint b = (uint)pos.Count;
            for (int j = 0; j <= n; j++)
                for (int i = 0; i <= n; i++)
                {
                    float a = Mathf.Tan((2f * i / n - 1f) * 0.785398f), c = Mathf.Tan((2f * j / n - 1f) * 0.785398f);
                    Vector3 d = (f + u * a + v * c).normalized;
                    pos.Add(Point(r, d)); nrm.Add(Normal(r, d));
                }
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    uint p = b + (uint)(j * (n + 1) + i), q = p + (uint)(n + 1);
                    tris.Add(p); tris.Add(p + 1); tris.Add(q); tris.Add(p + 1); tris.Add(q + 1); tris.Add(q);
                }
        }
    }
}
