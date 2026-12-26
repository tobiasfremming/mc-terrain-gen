using System.Collections.Generic;
using UnityEngine;

// Metal things as meshes. Bars lie along x, round things stand along y; both sides of a sheet are there, so that it can be seen and dented from either.
public sealed class MetalShapes
{
    public readonly List<Vector3> at = new List<Vector3>(), dir = new List<Vector3>(); public readonly List<int> tri = new List<int>();
    bool _two; public MetalSkin Skin(MetalStuff s, float thin = 0f) => new MetalSkin(at, dir, tri, s, thin, _two);
    int V(Vector3 p, Vector3 n) { at.Add(p); dir.Add(n); return at.Count - 1; }
    void Quad(int a, int b, int c, int d) { Tri(a, b, c); Tri(a, c, d); }
    // Seen from where the normals point.
    void Tri(int a, int b, int c) { if (Vector3.Dot(Vector3.Cross(at[b] - at[a], at[c] - at[a]), dir[a] + dir[b] + dir[c]) < 0f) { int o = b; b = c; c = o; } tri.Add(a); tri.Add(b); tri.Add(c); }

    // High along y, wide along z. A square bar has its edges taken off; a pipe is open at its ends.
    public MetalShapes Bar(float length, float high, float wide, bool round, float wall, int along)
    {
        int m = round ? 14 : 8; var ring = new Vector2[m]; float y = 0.5f * high, z = 0.5f * wide, e = 0.16f * Mathf.Min(high, wide);
        if (round) for (int i = 0; i < m; i++) { float a = i * 2f * Mathf.PI / m; ring[i] = new Vector2(y * Mathf.Sin(a), z * Mathf.Cos(a)); }
        else { ring[0] = new Vector2(y, -z + e); ring[1] = new Vector2(y, z - e); ring[2] = new Vector2(y - e, z); ring[3] = new Vector2(-y + e, z); ring[4] = new Vector2(-y, z - e); ring[5] = new Vector2(-y, -z + e); ring[6] = new Vector2(-y + e, -z); ring[7] = new Vector2(y - e, -z); }
        bool open = wall > 0f && wall < 0.45f * Mathf.Min(high, wide); float hole = open ? 1f - 2f * wall / Mathf.Min(high, wide) : 0f; Sides(1f, 1f); if (open) Sides(-1f, hole);
        for (int s = -1; s <= 1; s += 2)
        {
            var n = new Vector3(s, 0f, 0f); float x = 0.5f * s * length; int c = open ? -1 : V(new Vector3(x, 0f, 0f), n), first = at.Count;
            for (int i = 0; i < m; i++) { V(new Vector3(x, ring[i].x, ring[i].y), n); if (open) V(new Vector3(x, ring[i].x * hole, ring[i].y * hole), n); } for (int i = 0; i < m; i++) { int j = (i + 1) % m; if (open) Quad(first + 2 * i, first + 2 * j, first + 2 * j + 1, first + 2 * i + 1); else Tri(c, first + i, first + j); }
        }
        return this;
        void Sides(float side, float k)
        {
            for (int i = 0; i < m; i++)
            {
                Vector2 a = ring[i] * k, b = ring[(i + 1) % m] * k, na = ring[i].normalized, nb = ring[(i + 1) % m].normalized; if (!round) { na = new Vector2(b.y - a.y, a.x - b.x).normalized; if (Vector2.Dot(na, a + b) < 0f) na = -na; nb = na; }
                int f = at.Count; for (int j = 0; j <= along; j++) { float x = ((float)j / along - 0.5f) * length; V(new Vector3(x, a.x, a.y), new Vector3(0f, na.x, na.y) * side); V(new Vector3(x, b.x, b.y), new Vector3(0f, nb.x, nb.y) * side); } for (int j = 0; j < along; j++) Quad(f + 2 * j, f + 2 * j + 1, f + 2 * j + 3, f + 2 * j + 2);
            }
        }
    }

    // The end of a bar where it has torn off: necked, longer here than there. end: -1 or 1; by: m it reaches out at most.
    public MetalShapes Torn(float length, int end, float by, float thick, int seed)
    {
        for (int i = 0; i < at.Count; i++) { var p = at[i]; float k = Mathf.Clamp01((end * p.x - 0.5f * length + 1.2f * thick) / (1.2f * thick)); if (k <= 0f) continue; p.y *= 1f - 0.35f * k * k; p.z *= 1f - 0.35f * k * k; if (k > 0.98f) p.x += end * by * (0.45f + 0.55f * BreakMath.Noise(new Vector3(p.y, p.z, 0f) * (2.3f / thick), seed)); at[i] = p; } return this;
    }

    // A flat sheet in x and y, z through it. waves > 0: corrugated, `deep` m from top to bottom.
    public MetalShapes Sheet(float wide, float high, float thin, float cell, int waves = 0, float deep = 0f)
    {
        _two = true; int nx = Mathf.Max(1, Mathf.CeilToInt(wide / cell)), ny = Mathf.Max(1, Mathf.CeilToInt(high / cell)), half; if (waves > 0) nx = Mathf.Max(nx, 8 * waves); half = (nx + 1) * (ny + 1); float turns = 2f * Mathf.PI * waves / wide;
        for (int s = -1; s <= 1; s += 2)
        {
            int f = at.Count; for (int j = 0; j <= ny; j++) for (int i = 0; i <= nx; i++) { float x = wide * ((float)i / nx - 0.5f), y = high * ((float)j / ny - 0.5f), z = 0.5f * deep * Mathf.Cos(turns * x); var n = new Vector3(0.5f * deep * turns * Mathf.Sin(turns * x), 0f, 1f).normalized; V(new Vector3(x, y, z) + n * (0.5f * s * thin), n * s); }
            for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++) { int a = f + j * (nx + 1) + i; Quad(a, a + 1, a + nx + 2, a + nx + 1); }
        }
        for (int i = 0; i < nx; i++) { Rim(i, i + 1, Vector3.down); Rim(ny * (nx + 1) + i, ny * (nx + 1) + i + 1, Vector3.up); } for (int j = 0; j < ny; j++) { Rim(j * (nx + 1), (j + 1) * (nx + 1), Vector3.left); Rim(j * (nx + 1) + nx, (j + 1) * (nx + 1) + nx, Vector3.right); } return this;
        void Rim(int a, int b, Vector3 n) { int i = V(at[a], n), j = V(at[b], n), k = V(at[b + half], n), l = V(at[a + half], n); Quad(i, j, k, l); }
    }

    // Turned round y: radius and height along the outside, from the middle of the foot; a sharp corner where the line turns by more than 35 degrees.
    public MetalShapes Turned(Vector2[] line, int round, float cell)
    {
        Vector2 Side(int i) { Vector2 d = line[i + 1] - line[i]; return new Vector2(d.y, -d.x).normalized; }
        for (int i = 0; i + 1 < line.Length; i++)
        {
            Vector2 n = Side(i), n0 = i > 0 && Vector2.Dot(Side(i - 1), n) > 0.82f ? (n + Side(i - 1)).normalized : n, n1 = i + 2 < line.Length && Vector2.Dot(Side(i + 1), n) > 0.82f ? (n + Side(i + 1)).normalized : n; int k = Mathf.Max(1, Mathf.CeilToInt((line[i + 1] - line[i]).magnitude / cell)), f = at.Count;
            for (int j = 0; j <= k; j++) { float t = (float)j / k; Vector2 p = Vector2.Lerp(line[i], line[i + 1], t), m = Vector2.Lerp(n0, n1, t).normalized; for (int c = 0; c <= round; c++) { float a = c % round * 2f * Mathf.PI / round, x = Mathf.Sin(a), z = Mathf.Cos(a); V(new Vector3(p.x * x, p.y, p.x * z), new Vector3(m.x * x, m.y, m.x * z)); } }
            for (int j = 0; j < k; j++) for (int c = 0; c < round; c++) { int a = f + j * (round + 1) + c, b = a + round + 1; if (Mathf.Lerp(line[i].x, line[i + 1].x, (j + 1f) / k) > 1e-4f) Tri(b, a + 1, b + 1); if (Mathf.Lerp(line[i].x, line[i + 1].x, (float)j / k) > 1e-4f) Tri(a, a + 1, b); }
        }
        return this;
    }
    // An oil barrel on y = 0: two ribs round it, rims, lids set a little deeper. m
    public MetalShapes Barrel(float r = 0.29f, float high = 0.88f)
    {
        var l = new List<Vector2> { new Vector2(0f, 0.015f), new Vector2(r - 0.012f, 0.015f), new Vector2(r - 0.010f, 0f), new Vector2(r + 0.006f, 0f), new Vector2(r + 0.006f, 0.014f), new Vector2(r, 0.02f) };
        for (int i = 1; i <= 2; i++) { float y = high * i / 3f; l.Add(new Vector2(r, y - 0.022f)); l.Add(new Vector2(r + 0.011f, y - 0.008f)); l.Add(new Vector2(r + 0.011f, y + 0.008f)); l.Add(new Vector2(r, y + 0.022f)); }
        l.AddRange(new[] { new Vector2(r, high - 0.02f), new Vector2(r + 0.006f, high - 0.014f), new Vector2(r + 0.006f, high), new Vector2(r - 0.010f, high), new Vector2(r - 0.012f, high - 0.015f), new Vector2(0f, high - 0.015f) }); return Turned(l.ToArray(), 64, 0.035f);
    }
    // A frying pan or a pot, open at the top; the handle is a flat bar in the same mesh.
    public MetalShapes Pan(float r, float high, float thin, float handle)
    {
        _two = true; Turned(new[] { new Vector2(0f, 0f), new Vector2(0.80f * r, 0f), new Vector2(0.88f * r, 0.008f), new Vector2(r, high) }, 40, 0.02f); Turned(new[] { new Vector2(r, high), new Vector2(r - thin, high) }, 40, 0.02f); Turned(new[] { new Vector2(r - thin, high), new Vector2(0.88f * r - thin, 0.008f + thin), new Vector2(0.80f * r, thin), new Vector2(0f, thin) }, 40, 0.02f);
        if (handle > 0f) { int f = at.Count; Bar(handle, 0.005f, 0.024f, false, 0f, 10); for (int i = f; i < at.Count; i++) { var p = at[i]; p.x += r + 0.5f * handle - 0.012f; p.y += high - 0.012f + 0.18f * (p.x - r); at[i] = p; } } return this;
    }
}
