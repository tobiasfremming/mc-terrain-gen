using System;
using System.Collections.Generic;
using UnityEngine;

// How a cloth is cut: any outline, laid out flat, in metres; x along the weft, y along the warp. Its points, threads, folds and triangles at one fineness.
// Nothing here knows where it hangs. Any thread; the same for the same input
public sealed class ClothSheet
{
    public Vector2[] points; public ClothTri[] tris; public ClothLink[] links; public ClothFold[] folds; public float[] area;      // area: m^2 that belong to each point
    public float[] hem;                 // m to the edge
    public int[] must;                  // which point each of the asked ones became
    public float spacing;

    // spacing: m between its points. musts: spots that have to be a point, for pins. shear: N/m, how hard it is to pull askew. bend: N m, how stiff. Along the threads it does not stretch
    public static ClothSheet Cut(Vector2[] outline, float spacing, Vector2[] musts, uint seed, float shear = 260f, float bend = 6e-4f)
    {
        var p = new List<Vector2>(); var must = new int[musts.Length];
        for (int i = 0; i < musts.Length; i++) { must[i] = p.FindIndex(q => (q - musts[i]).sqrMagnitude < 1e-6f); if (must[i] < 0) { must[i] = p.Count; p.Add(musts[i]); } }
        // along the edge, corners always
        void Try(Vector2 q, float least) { for (int i = 0; i < p.Count; i++) if ((p[i] - q).sqrMagnitude < least * least) return; p.Add(q); }
        float turned = 0f; for (int i = 0, n = outline.Length; i < n; i++) { Vector2 a = outline[(i + n - 1) % n], b = outline[i], c = outline[(i + 1) % n]; turned += Mathf.Abs(Vector2.SignedAngle(b - a, c - b)); if (turned > 25f) { Try(b, 0.35f * spacing); turned = 0f; } }
        float left = 0f; for (int i = 0; i < outline.Length; i++) { Vector2 a = outline[i], d = outline[(i + 1) % outline.Length] - a; float len = d.magnitude; for (; left < len; left += spacing) Try(a + d * (left / len), 0.62f * spacing); left -= len; }
        Vector2 low = outline[0], high = low; foreach (var q in outline) { low = Vector2.Min(low, q); high = Vector2.Max(high, q); } int wide = Mathf.CeilToInt((high.x - low.x) / spacing), tall = Mathf.CeilToInt((high.y - low.y) / spacing); var start = 0.5f * (low + high) - 0.5f * spacing * new Vector2(wide, tall);
        // the rest follows the threads. A little out of line, so that the diagonals fall either way
        for (int j = 0; j <= tall; j++) for (int i = 0; i <= wide; i++) { uint h = TerrainNoise.Hash((uint)i, (uint)j, seed); var q = start + spacing * new Vector2(i + 0.05f * ((h & 1023u) / 1023f - 0.5f), j + 0.05f * ((h >> 10 & 1023u) / 1023f - 0.5f)); if (Inside(outline, q) && Edge(outline, q) > 0.55f * spacing) Try(q, 0.6f * spacing); }
        var o = new ClothSheet { points = p.ToArray(), must = must, spacing = spacing }; o.tris = Mesh(o.points, outline, spacing); int count = p.Count; o.hem = new float[count]; o.area = new float[count]; for (int i = 0; i < count; i++) o.hem[i] = Edge(outline, p[i]);
        var side = new Dictionary<long, (int tri, int across)>(); var links = new List<ClothLink>(); var folds = new List<ClothFold>();
        for (int t = 0; t < o.tris.Length; t++)
        {
            var k = o.tris[t]; float s = Area(p[k.a], p[k.b], p[k.c]); o.area[k.a] += s / 3f; o.area[k.b] += s / 3f; o.area[k.c] += s / 3f; Side(k.a, k.b, k.c); Side(k.b, k.c, k.a); Side(k.c, k.a, k.b);
            void Side(int a, int b, int c)
            {
                long key = a < b ? (long)a << 32 | (uint)b : (long)b << 32 | (uint)a; if (side.TryGetValue(key, out var other)) { folds.Add(Fold(o.points, a, b, c, other.across, bend)); return; } side[key] = (t, c); var d = p[b] - p[a]; float len = d.magnitude, askew = 2f * d.x * d.y / (len * len);
                links.Add(new ClothLink { a = a, b = b, rest = len, give = askew * askew / shear });
            }
        }
        // an order of their own, so that no pull runs down a row
        for (int i = links.Count - 1; i > 0; i--) { int j = (int)(TerrainNoise.Hash((uint)i, 7u, seed) % (uint)(i + 1)); (links[i], links[j]) = (links[j], links[i]); } o.links = links.ToArray(); o.folds = folds.ToArray(); return o;
    }

    // Bergou and others 2006, "A Quadratic Bending Model for Inextensible Surfaces": the bend is a plain sum of the four points
    static ClothFold Fold(Vector2[] p, int a, int b, int c, int d, float bend)
    {
        float Cot(Vector2 at, Vector2 u, Vector2 v) { u -= at; v -= at; return Vector2.Dot(u, v) / Mathf.Max(1e-7f, Mathf.Abs(u.x * v.y - u.y * v.x)); } float ca = Cot(p[a], p[b], p[c]), cb = Cot(p[b], p[a], p[c]), da = Cot(p[a], p[b], p[d]), db = Cot(p[b], p[a], p[d]);
        float both = Area(p[a], p[b], p[c]) + Area(p[a], p[b], p[d]); return new ClothFold { a = a, b = b, c = c, d = d, ka = cb + db, kb = ca + da, kc = -(ca + cb), kd = -(da + db), give = both / (3f * bend) };
    }

    static float Area(Vector2 a, Vector2 b, Vector2 c) => 0.5f * Mathf.Abs((b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x));
    public static bool Inside(Vector2[] o, Vector2 p) { bool isIn = false; for (int i = 0, j = o.Length - 1; i < o.Length; j = i++) if (o[i].y > p.y != o[j].y > p.y && p.x < (o[j].x - o[i].x) * (p.y - o[i].y) / (o[j].y - o[i].y) + o[i].x) isIn = !isIn; return isIn; }
    public static float Edge(Vector2[] o, Vector2 p) { float least = 1e9f; for (int i = 0, j = o.Length - 1; i < o.Length; j = i++) { var d = o[i] - o[j]; float t = Mathf.Clamp01(Vector2.Dot(p - o[j], d) / Mathf.Max(1e-9f, d.sqrMagnitude)); least = Mathf.Min(least, (p - o[j] - t * d).sqrMagnitude); } return Mathf.Sqrt(least); }

    // Delaunay, point by point (Bowyer and Watson); then without what lies outside the outline
    static ClothTri[] Mesh(Vector2[] p, Vector2[] outline, float spacing)
    {
        int n = p.Length; var q = new Vector2[n + 3]; Array.Copy(p, q, n); q[n] = new Vector2(-3000f, -2900f); q[n + 1] = new Vector2(3100f, -3000f); q[n + 2] = new Vector2(0f, 3200f); var t = new List<(int a, int b, int c, double x, double y, double r)> { Round(n, n + 1, n + 2) }; var rim = new List<(int a, int b)>();
        (int, int, int, double, double, double) Round(int a, int b, int c) { double bx = (double)q[b].x - q[a].x, by = (double)q[b].y - q[a].y, cx = (double)q[c].x - q[a].x, cy = (double)q[c].y - q[a].y, d = 2.0 * (bx * cy - by * cx), bb = bx * bx + by * by, cc = cx * cx + cy * cy; if (Math.Abs(d) < 1e-14) d = 1e-14; double x = (cy * bb - by * cc) / d, y = (bx * cc - cx * bb) / d; return (a, b, c, q[a].x + x, q[a].y + y, x * x + y * y); }
        for (int i = 0; i < n; i++)
        {
            rim.Clear(); for (int k = t.Count - 1; k >= 0; k--) { var s = t[k]; double dx = q[i].x - s.x, dy = q[i].y - s.y; if (dx * dx + dy * dy >= s.r) continue; Rim(s.a, s.b); Rim(s.b, s.c); Rim(s.c, s.a); t[k] = t[t.Count - 1]; t.RemoveAt(t.Count - 1); } foreach (var (a, b) in rim) t.Add(Round(a, b, i));
        }
        void Rim(int a, int b) { int k = rim.IndexOf((b, a)); if (k >= 0) rim.RemoveAt(k); else rim.Add((a, b)); }
        var o = new List<ClothTri>(); foreach (var s in t)
        {
            if (s.a >= n || s.b >= n || s.c >= n || !Inside(outline, (p[s.a] + p[s.b] + p[s.c]) / 3f) || Area(p[s.a], p[s.b], p[s.c]) < 0.03f * spacing * spacing) continue; bool left = (p[s.b].x - p[s.a].x) * (p[s.c].y - p[s.a].y) - (p[s.b].y - p[s.a].y) * (p[s.c].x - p[s.a].x) > 0f; o.Add(left ? new ClothTri { a = s.a, b = s.c, c = s.b } : new ClothTri { a = s.a, b = s.b, c = s.c });
        }
        return o.ToArray();
    }

    // Where each of these points lies in this sheet: in a triangle, or a little past the nearest one
    public ClothBary[] Find(Vector2[] at)
    {
        var o = new ClothBary[at.Length]; for (int i = 0; i < at.Length; i++)
        {
            float best = float.NegativeInfinity; foreach (var t in tris)
            {
                Vector2 a = points[t.a], b = points[t.b] - a, c = points[t.c] - a, q = at[i] - a; float d = b.x * c.y - b.y * c.x, y = (q.x * c.y - q.y * c.x) / d, z = (b.x * q.y - b.y * q.x) / d, x = 1f - y - z, least = Mathf.Min(x, Mathf.Min(y, z)); if (least <= best) continue; best = least; o[i] = new ClothBary { a = t.a, b = t.b, c = t.c, x = x, y = y, z = z }; if (least >= 0f) break;
            }
        }
        return o;
    }
}
