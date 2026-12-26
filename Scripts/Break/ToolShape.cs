using System.Collections.Generic;
using UnityEngine;

// Meshes of tools and charges: a few flat faces, colours in the vertices (linear), for Items/Item.shader. The lists are plain data; Mesh and Hull are for the main thread.
public sealed class ToolShape
{
    public readonly List<Vector3> at = new List<Vector3>(), dir = new List<Vector3>(); public readonly List<Color> paint = new List<Color>(); public readonly List<int> tri = new List<int>();
    static readonly Color s_ash = new Color(0.36f, 0.22f, 0.11f), s_stone = new Color(0.13f, 0.135f, 0.14f), s_iron = new Color(0.055f, 0.055f, 0.06f), s_cord = new Color(0.42f, 0.33f, 0.19f), s_red = new Color(0.36f, 0.035f, 0.022f), s_card = new Color(0.45f, 0.32f, 0.18f), s_oak = new Color(0.27f, 0.155f, 0.075f), s_pine = new Color(0.52f, 0.34f, 0.17f), s_dark = new Color(0.02f, 0.02f, 0.022f);
    static float H(int a, int b) => ItemMath.Hash01((uint)a, (uint)b);
    static Color Grey(Color c, float k) => new Color(c.r * k, c.g * k, c.b * k, 1f);

    // away: roughly which side is outside
    void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 away, Color k) { Vector3 n = Vector3.Cross(b - a, c - a); float l = n.magnitude; if (l < 1e-12f) return; if (Vector3.Dot(n, away) < 0f) { var s = b; b = c; c = s; n = -n; } int i = at.Count; at.Add(a); at.Add(b); at.Add(c); n /= l; for (int j = 0; j < 3; j++) { dir.Add(n); paint.Add(k); tri.Add(i + j); } }
    void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 away, Color k) { Tri(a, b, c, away, k); Tri(a, c, d, away, k); }
    void Box(Vector3 m, Vector3 h, Color k)
    {
        for (int ax = 0; ax < 3; ax++) for (int s = -1; s <= 1; s += 2) { Vector3 n = Vector3.zero, u = Vector3.zero, v = Vector3.zero; n[ax] = s * h[ax]; u[(ax + 1) % 3] = h[(ax + 1) % 3]; v[(ax + 2) % 3] = h[(ax + 2) % 3]; Quad(m + n - u - v, m + n + u - v, m + n + u + v, m + n - u + v, n, k); }
    }
    // Round along a line of points, smooth; closed at both ends.
    void Tube(Vector3[] p, float[] r, int sides, Color skin, Color end, float rough = 0f)
    {
        int first = at.Count, n = p.Length; Vector3 way = (p[n - 1] - p[0]).normalized, x = Vector3.Cross(way, Mathf.Abs(way.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        for (int i = 0; i < n; i++)
        {
            Vector3 y = (p[Mathf.Min(i + 1, n - 1)] - p[Mathf.Max(i - 1, 0)]).normalized; x = (x - y * Vector3.Dot(x, y)).normalized; Vector3 z = Vector3.Cross(x, y);
            for (int k = 0; k <= sides; k++) { float a = 6.28319f * k / sides; Vector3 o = x * Mathf.Cos(a) + z * Mathf.Sin(a); at.Add(p[i] + o * (r[i] * (1f - rough * H(i, k % sides)))); dir.Add(o); paint.Add(Grey(skin, 1f - 0.3f * H(i + 7, k % sides + 31) * Mathf.Min(1f, 8f * rough + 0.4f))); }
        }
        for (int i = 0; i < n - 1; i++) for (int k = 0; k < sides; k++) { int a = first + i * (sides + 1) + k, b = a + sides + 1; Side(a, b, a + 1); Side(a + 1, b, b + 1); }
        for (int e = 0; e < 2; e++) { int i = e == 0 ? 0 : n - 1, ring = first + i * (sides + 1); if (r[i] < 1e-4f) continue; Vector3 away = e == 0 ? p[0] - p[1] : p[n - 1] - p[n - 2]; for (int k = 0; k < sides; k++) Tri(p[i], at[ring + k], at[ring + k + 1], away, end); }
        void Side(int a, int b, int c) { bool ok = Vector3.Dot(Vector3.Cross(at[b] - at[a], at[c] - at[a]), dir[a] + dir[b] + dir[c]) >= 0f; tri.Add(a); tri.Add(ok ? b : c); tri.Add(ok ? c : b); }
    }
    static Vector3[] Line(Vector3 a, Vector3 b, int n) { var p = new Vector3[n + 1]; for (int i = 0; i <= n; i++) p[i] = Vector3.Lerp(a, b, i / (float)n); return p; }
    static float[] All(float r, int n) { var a = new float[n]; for (int i = 0; i < n; i++) a[i] = r; return a; }
    void Handle(float length, float r) { var p = Line(new Vector3(0f, -0.5f * length, 0f), new Vector3(0f, 0.5f * length, 0f), 9); var w = All(r, 10); for (int i = 0; i < 10; i++) { float t = i / 9f; w[i] *= 1.08f - 0.22f * Mathf.Sin(3.1416f * t); p[i].z = 0.006f * Mathf.Sin(5f * t); } w[0] *= 0.8f; Tube(p, w, 10, s_ash, Grey(s_ash, 1.35f), 0.05f); }

    // ---- tools: the handle along +Y, held at -Y, the edge towards +Z ----------------------------------------------------------------

    // A ground stone blade in a split handle, tied with cord.
    public void Axe(float length)
    {
        Handle(length, 0.017f); float y = 0.5f * length - 0.085f; const int n = 7, m = 6; var g = new Vector3[2, n + 1, m + 1];
        for (int s = 0; s < 2; s++) for (int i = 0; i <= n; i++) for (int k = 0; k <= m; k++)
        {
            float t = i / (float)n, u = 2f * k / m - 1f, z = Mathf.Lerp(-0.065f, 0.135f, t), tall = Mathf.Lerp(0.024f, 0.047f, t) * Mathf.Sqrt(1f - 0.25f * u * u * (1f - t)), thick = 0.021f * Mathf.Pow(Mathf.Clamp01(1f - Mathf.Pow(Mathf.Abs(2f * t - 0.7f) / 1.3f, 2.2f)), 0.8f) * Mathf.Sqrt(Mathf.Max(0f, 1f - u * u));
            z -= 0.016f * u * u * t; g[s, i, k] = new Vector3((s == 0 ? 1f : -1f) * thick * (0.86f + 0.28f * H(i * 13 + s, k)), y + u * tall, z);
        }
        for (int s = 0; s < 2; s++) for (int i = 0; i < n; i++) for (int k = 0; k < m; k++) { var c = Grey(s_stone, (0.8f + 0.45f * H(i * 7 + s * 3, k + 50)) * (i == n - 1 ? 1.5f : 1f)); Quad(g[s, i, k], g[s, i + 1, k], g[s, i + 1, k + 1], g[s, i, k + 1], s == 0 ? Vector3.right : Vector3.left, c); }
        for (int i = 0; i < 7; i++) { float o = y - 0.055f + 0.0185f * i; if (Mathf.Abs(o - y) < 0.02f) continue; Tube(Line(new Vector3(0f, o - 0.009f, 0f), new Vector3(0f, o + 0.009f, 0f), 2), new[] { 0.018f, 0.0225f, 0.018f }, 9, s_cord, s_cord, 0.1f); }
        for (int s = -1; s <= 1; s += 2) for (int k = -1; k <= 1; k += 2) Tube(Line(new Vector3(0.019f * k, y - 0.045f * s, -0.016f), new Vector3(0.022f * k, y + 0.045f * s, 0.022f), 3), All(0.0045f, 4), 6, s_cord, s_cord);
    }
    public void Sledge(float length)
    {
        Handle(length, 0.018f); float y = 0.5f * length - 0.055f; float[] z = { -0.088f, -0.080f, -0.035f, -0.028f, 0.028f, 0.035f, 0.080f, 0.088f }, r = { 0.031f, 0.038f, 0.038f, 0.034f, 0.034f, 0.038f, 0.038f, 0.031f }; const int n = 8;
        Vector3 P(int i, int k) { float a = 6.28319f * (k + 0.5f) / n; return new Vector3(Mathf.Cos(a) * r[i], y + Mathf.Sin(a) * r[i], z[i]); }
        for (int i = 0; i < z.Length - 1; i++) for (int k = 0; k < n; k++) { Vector3 m = 0.5f * (P(i, k) + P(i + 1, k + 1)); Quad(P(i, k), P(i + 1, k), P(i + 1, k + 1), P(i, k + 1), new Vector3(m.x, m.y - y, 0.6f * Mathf.Abs(m.z) > 0.047f ? 0.5f * m.z : 0f), Grey(s_iron, (i == 0 || i == z.Length - 2 ? 2.2f : 1f) * (0.85f + 0.3f * H(i, k)))); }
        for (int k = 0; k < n; k++) { Tri(new Vector3(0f, y, z[0]), P(0, k), P(0, k + 1), Vector3.back, Grey(s_iron, 2.6f)); Tri(new Vector3(0f, y, z[7]), P(7, k), P(7, k + 1), Vector3.forward, Grey(s_iron, 2.6f)); }
        Box(new Vector3(0f, 0.5f * length, 0f), new Vector3(0.005f, 0.004f, 0.014f), s_iron);
    }

    // ---- charges: the middle at 0, lying on their flat side. They give half their size. ----------------------------------------------

    public Vector3 Sticks(int n, float size)
    {
        float r = 0.017f, l = 0.1f * size; int[] rows = n < 2 ? new[] { 1 } : n < 3 ? new[] { 2 } : n < 4 ? new[] { 2, 1 } : n < 6 ? new[] { 3, n - 3 } : n < 8 ? new[] { 3, 2, n - 5 } : new[] { 3, 4, n - 7 }; int most = 0; foreach (int k in rows) most = Mathf.Max(most, k); float high = r + 0.5f * (rows.Length - 1) * 1.732f * r, wide = most * r;
        for (int j = 0, c = 0; j < rows.Length; j++) for (int i = 0; i < rows[j]; i++, c++) { float y = -high + r + j * 1.732f * r, z = (2 * i - rows[j] + 1) * r, x = 0.004f * (H(c, 3) - 0.5f); var a = new Vector3(x - l, y, z); var b = new Vector3(x + l, y, z); Tube(new[] { a, a + Vector3.right * 0.004f, b - Vector3.right * 0.004f, b }, new[] { 0.8f * r, 0.97f * r, 0.97f * r, 0.8f * r }, 12, Grey(s_red, 0.85f + 0.3f * H(c, 9)), s_card); }
        if (n > 1) for (int s = -1; s <= 1; s += 2) Band(0.55f * l * s, 0.008f, high, wide, rows, r); return new Vector3(l, high, wide);
    }
    // Tape round the bundle: the outline of the rows.
    void Band(float x, float half, float high, float wide, int[] rows, float r)
    {
        var p = new List<Vector3>(); for (int j = 0; j < rows.Length; j++) foreach (int s in new[] { -1, 1 }) { float y = -high + r + j * 1.732f * r, z = s * (rows[j] - 1) * r; for (int k = 0; k < 12; k++) { float a = 0.5236f * k; p.Add(new Vector3(0f, y + 1.05f * r * Mathf.Sin(a), z + 1.05f * r * Mathf.Cos(a))); } }
        // round outline by going round the middle and keeping the outermost
        var hull = new List<Vector3>(); int at0 = 0; for (int i = 1; i < p.Count; i++) if (p[i].z < p[at0].z || p[i].z == p[at0].z && p[i].y < p[at0].y) at0 = i; int now = at0; do { hull.Add(p[now]); int next = now == 0 ? 1 : 0; for (int i = 0; i < p.Count; i++) { if (i == now) continue; float c = (p[next].z - p[now].z) * (p[i].y - p[now].y) - (p[next].y - p[now].y) * (p[i].z - p[now].z); if (c < 0f || c == 0f && (p[i] - p[now]).sqrMagnitude > (p[next] - p[now]).sqrMagnitude) next = i; } now = next; } while (now != at0 && hull.Count < p.Count);
        for (int i = 0; i < hull.Count; i++) { Vector3 a = hull[i], b = hull[(i + 1) % hull.Count], u = Vector3.right * (x - half), v = Vector3.right * (x + half), o = 0.5f * (a + b); Quad(a + u, a + v, b + v, b + u, o, s_dark); }
    }
    public Vector3 Keg(float r, float half)
    {
        const int staves = 14, n = 8; Vector3 P(int i, float k, float more) { float t = 2f * i / n - 1f, w = r * (1f - 0.2f * t * t) + more, a = 6.28319f * k / staves; return new Vector3(Mathf.Cos(a) * w, half * t, Mathf.Sin(a) * w); }
        for (int k = 0; k < staves; k++) { var c = Grey(s_oak, 0.75f + 0.5f * H(k, 5)); for (int i = 0; i < n; i++) { Vector3 o = P(i, k + 0.5f, 0f); o.y = 0f; Quad(P(i, k + 0.03f, 0f), P(i + 1, k + 0.03f, 0f), P(i + 1, k + 0.97f, 0f), P(i, k + 0.97f, 0f), o, c); Quad(P(i, k - 0.03f, 0f), P(i + 1, k - 0.03f, 0f), P(i + 1, k + 0.03f, 0f), P(i, k + 0.03f, 0f), P(i, k, 0f), Grey(s_oak, 0.25f)); } }
        for (int e = -1; e <= 1; e += 2) { int i = e < 0 ? 0 : n; Vector3 m = new Vector3(0f, e * (half - 0.012f), 0f); for (int k = 0; k < staves; k++) { Vector3 a = P(i, k, -0.012f), b = P(i, k + 1, -0.012f), d = Vector3.up * (e * 0.012f); Tri(m, a - d, b - d, Vector3.up * e, Grey(s_oak, 0.9f + 0.4f * H(k / 3, e + 3))); Quad(P(i, k, 0f), P(i, k + 1, 0f), b, a, Vector3.up * e, s_oak); Quad(a, b, b - d, a - d, -a, Grey(s_oak, 0.5f)); } }
        foreach (float t in new[] { -0.82f, -0.5f, 0.5f, 0.82f }) for (int k = 0; k < staves; k++) { Vector3 Q(float a, float u, float more) { float w = r * (1f - 0.2f * u * u) + more, g = 6.28319f * a / staves; return new Vector3(Mathf.Cos(g) * w, half * u, Mathf.Sin(g) * w); } float lo = t - 0.055f, hi = t + 0.055f; Vector3 o = Q(k + 0.5f, t, 0f); o.y = 0f; Quad(Q(k, lo, 0.003f), Q(k, hi, 0.003f), Q(k + 1, hi, 0.003f), Q(k + 1, lo, 0.003f), o, s_iron); Quad(Q(k, hi, 0f), Q(k + 1, hi, 0f), Q(k + 1, hi, 0.003f), Q(k, hi, 0.003f), Vector3.up, s_iron); Quad(Q(k, lo, 0f), Q(k + 1, lo, 0f), Q(k + 1, lo, 0.003f), Q(k, lo, 0.003f), Vector3.down, s_iron); }
        return new Vector3(r, half, r);
    }
    // Planks round a layer of sticks, open on top.
    public Vector3 Crate(Vector3 h)
    {
        float t = 0.010f; Box(new Vector3(0f, -h.y + t, 0f), new Vector3(h.x - 2f * t, t, h.z - 2f * t), Grey(s_pine, 0.6f)); for (int j = 0; j < 3; j++) for (int s = -1; s <= 1; s += 2) { float y = -h.y + h.y * (2f * j + 1f) / 3f, half = h.y / 3f - 0.002f; Box(new Vector3(0f, y, s * (h.z - t)), new Vector3(h.x, half, t), Grey(s_pine, 0.8f + 0.4f * H(j, s + 5))); Box(new Vector3(s * (h.x - t), y, 0f), new Vector3(t, half, h.z - 2f * t), Grey(s_pine, 0.8f + 0.4f * H(j + 9, s + 5))); }
        for (int a = -1; a <= 1; a += 2) for (int b = -1; b <= 1; b += 2) Box(new Vector3(a * (h.x - 3.2f * t), 0f, b * (h.z - 3f * t)), new Vector3(1.2f * t, h.y - 0.004f, t), Grey(s_pine, 0.7f));
        float r = 0.017f, wide = h.z - 4f * t; int n = Mathf.Max(2, (int)(wide / r)); int across = Mathf.Max(1, Mathf.RoundToInt((h.x - 4.4f * t) / 0.1f)); float l = (h.x - 4.4f * t) / across; r = wide / n; for (int i = 0; i < n; i++) for (int k = 0; k < across; k++) { float x = (2 * k - across + 1) * l, y = h.y - 0.03f - r + 0.006f * H(i, k); Tube(new[] { new Vector3(x - 0.97f * l, y, (2 * i - n + 1) * r), new Vector3(x + 0.97f * l, y, (2 * i - n + 1) * r) }, new[] { 0.97f * r, 0.97f * r }, 8, Grey(s_red, 0.8f + 0.4f * H(i, k + 20)), s_card); }
        Box(new Vector3(0f, h.y - 0.03f - 2f * r, 0f), new Vector3(h.x - 2f * t, 0.004f, h.z - 2f * t), Grey(s_pine, 0.25f)); return h;
    }

    // The fuse: from the charge up and over. It gives the line the fire runs along.
    public Vector3[] Cord(Vector3 from, bool side)
    {
        const int n = 8; var p = new Vector3[n + 1]; for (int i = 0; i <= n; i++) { float t = i / (float)n, a = 2.6f * t; p[i] = side ? from + new Vector3(0.05f * Mathf.Sin(a) + 0.02f * t, 0.035f * (1f - Mathf.Cos(a)), 0.015f * Mathf.Sin(4f * t)) : from + new Vector3(0.05f * (1f - Mathf.Cos(a)), -0.014f + 0.09f * Mathf.Sin(0.75f * a), 0.012f * Mathf.Sin(4f * t)); }
        Tube(p, All(0.0028f, n + 1), 6, s_cord, s_dark); return p;
    }

    // ---- main thread ---------------------------------------------------------------------------------------------------------------------

    public Mesh Mesh(string name) { var m = new Mesh { name = name }; m.SetVertices(at); m.SetNormals(dir); m.SetColors(paint); m.SetTriangles(tri, 0); m.RecalculateBounds(); return m; }
    // What it collides with: a coarse body round everything so far.
    public Mesh Hull() { var c = new List<Vector3>(); var t = new List<int>(); if (!ItemHull.Build(at, c, t)) return null; var m = new Mesh { name = "Hull" }; m.SetVertices(c); m.SetTriangles(t, 0); m.RecalculateBounds(); return m; }
}
