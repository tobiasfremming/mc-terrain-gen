using System;
using System.Collections.Generic;
using UnityEngine;

// The shape of the wet mark a full bottle leaves: a blot drawn out the way it flew, single splashes beyond it, runs down a wall. Plain sums, tested offline; BottleBreak looks up what lies under each point.
public sealed class WetMark
{
    public readonly List<Vector3> at = new List<Vector3>(), normal = new List<Vector3>(); public readonly List<Color> wet = new List<Color>(); public readonly List<int> tri = new List<int>();
    // What is under a place: false, there is nothing.
    public delegate bool Under(Vector3 place, out Vector3 point, out Vector3 normal);

    // along: m/s along the surface. random: 0..1; noise: 0..1 at a place.
    public void Build(Vector3 o, Vector3 n, Vector3 along, float litres, Under under, Func<float> random, Func<float, float, float> noise)
    {
        at.Clear(); normal.Clear(); wet.Clear(); tri.Clear(); along -= n * Vector3.Dot(along, n); float speed = along.magnitude; Vector3 x = speed > 0.3f ? along / speed : Vector3.Cross(n, Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right).normalized, y = Vector3.Cross(n, x); float R = 0.17f * Mathf.Pow(litres / 0.5f, 0.4f), far = Mathf.Min(0.09f * speed, 1f); const int spokes = 30; float salt = 100f * random(); float[] ring = { 0.45f, 0.8f, 1f }, a = { 1f, 0.95f, 0f };
        // all points first, then the triangles: a triangle needs the next spoke too
        int mid = On(0.1f * R * x, 1f); for (int k = 0; k < 3; k++) for (int i = 0; i < spokes; i++)
        {
            float t = 6.2832f * i / spokes, c = Mathf.Cos(t), s = Mathf.Sin(t), lobe = 0.65f + 0.55f * noise(salt + 1.6f * c + 5f, 1.6f * s + 5f) + 0.45f * Mathf.Pow(Mathf.Clamp01(noise(salt + 5f * c + 9f, 5f * s + 9f)), 2f), r = R * lobe * ring[k]; On(x * (r * c * (c > 0f ? 1f + 1.6f * far : 1f - 0.3f * far)) + y * (r * s * (1f + 0.25f * far * Mathf.Max(c, 0f))), a[k]);
        }
        for (int k = 0; k < 3; k++) for (int i = 0; i < spokes; i++) { int p = mid + 1 + k * spokes + i, q = mid + 1 + k * spokes + (i + 1) % spokes; if (k == 0) Tri(mid, p, q); else { Tri(p - spokes, p, q - spokes); Tri(q - spokes, p, q); } }
        bool wall = Mathf.Abs(n.y) < 0.55f; int many = wall ? 18 : 16; for (int j = 0; j < many; j++)
        {
            bool run = wall && j < 7; float u = random(), w = random() - 0.5f, r = Mathf.Lerp(0.006f, 0.024f, u * u); Vector3 p = x * (R * (0.6f + 1.3f * random()) * (1f + 1.8f * far)) + y * (R * 2.2f * w * (1f + 0.4f * far)), l = x, m = y; float stretch = 1f + 2f * far * random();
            if (run) { l = (Vector3.down + n * n.y).normalized; m = Vector3.Cross(n, l); p = l * (0.6f * R) + m * (1.5f * R * w); r = 0.004f + 0.004f * u; stretch = Mathf.Lerp(12f, 38f, random()); p += l * (r * stretch); }
            int c0 = On(p, 1f); for (int i = 0; i < 8; i++) { float t = 0.7854f * i; On(p + l * (Mathf.Cos(t) * r * stretch) + m * (Mathf.Sin(t) * r), 0f); } for (int i = 0; i < 8; i++) Tri(c0, c0 + 1 + i, c0 + 1 + (i + 1) % 8);
        }
        int On(Vector3 d, float much) { Vector3 p = o + d; bool hit = under(p, out var point, out var up); at.Add(hit ? point + up * 0.0015f : p); normal.Add(hit ? up : n); wet.Add(new Color(1f, 1f, 1f, hit ? much : 0f)); return at.Count - 1; }
        // both ways round are drawn (Cull Off); one that ran over an edge is left out
        void Tri(int p, int q, int r) { if ((at[p] - at[q]).sqrMagnitude > 0.16f || (at[p] - at[r]).sqrMagnitude > 0.16f || wet[p].a + wet[q].a + wet[r].a <= 0f) return; tri.Add(p); tri.Add(q); tri.Add(r); }
    }
}
