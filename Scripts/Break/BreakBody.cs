using System;
using System.Collections.Generic;
using UnityEngine;

// A solid of any shape as distances on a grid (below 0 inside, about metres), in the part's axes.
public sealed class BreakField
{
    public int nx, ny, nz; public float h; public Vector3 lo; public float[] f;      // f: the largest of its layers
    public readonly List<(float[] v, bool fresh)> layers = new List<(float[], bool)>();     // smooth fields: the outside, then a crack each; fresh: broken. Empty: f alone. Where two meet is a sharp edge
    public BreakField(Vector3 lo, Vector3 hi, float h) { this.h = h; this.lo = lo; nx = Mathf.CeilToInt((hi.x - lo.x) / h) + 1; ny = Mathf.CeilToInt((hi.y - lo.y) / h) + 1; nz = Mathf.CeilToInt((hi.z - lo.z) / h) + 1; f = new float[nx * ny * nz]; }
    public int I(int x, int y, int z) => x + nx * (y + ny * z);
    public Vector3 P(int x, int y, int z) => lo + new Vector3(x, y, z) * h;
    public int Near(Vector3 p) { p = (p - lo) / h; return I(Mathf.Clamp(Mathf.RoundToInt(p.x), 0, nx - 1), Mathf.Clamp(Mathf.RoundToInt(p.y), 0, ny - 1), Mathf.Clamp(Mathf.RoundToInt(p.z), 0, nz - 1)); }

    // half: half the box the shape lies in; out: metres outside of it (below 0 inside).
    public static BreakField From(Vector3 half, Func<Vector3, float> outside, int steps = 38)
    {
        float h = 2f * Mathf.Max(half.x, Mathf.Max(half.y, half.z)) / steps; Vector3 pad = Vector3.one * (2.5f * h); var g = new BreakField(-half - pad, half + pad, h); for (int z = 0, i = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) for (int x = 0; x < g.nx; x++, i++) g.f[i] = outside(g.P(x, y, z)); g.Shut(); return g;
    }
    void Shut() { for (int z = 0; z < nz; z++) for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++) if (x == 0 || y == 0 || z == 0 || x == nx - 1 || y == ny - 1 || z == nz - 1) { int i = I(x, y, z); f[i] = Mathf.Max(f[i], 0.5f * h); } }

    // A boulder: a round block with flattened sides and bumps, no two alike.
    public static BreakField Boulder(Vector3 half, uint seed)
    {
        int s = (int)seed; var cut = new Vector4[9]; for (int i = 0; i < cut.Length; i++) { float y = 2f * BreakMath.Hash(s * 31 + i, 1) - 1f, a = 6.2832f * BreakMath.Hash(s * 31 + i, 2), r = Mathf.Sqrt(1f - y * y); cut[i] = new Vector4(r * Mathf.Cos(a), y, r * Mathf.Sin(a), 0.72f + 0.2f * BreakMath.Hash(s * 31 + i, 3)); } float m = Mathf.Min(half.x, Mathf.Min(half.y, half.z));
        return From(half, p => { var q = new Vector3(p.x / half.x, p.y / half.y, p.z / half.z); float k = q.magnitude - 0.97f; foreach (var c in cut) k = Mathf.Max(k, q.x * c.x + q.y * c.y + q.z * c.z - c.w); return m * (k + 0.05f * BreakMath.Noise(q * 2.3f, s) + 0.018f * BreakMath.Noise(q * 7f, s + 1)); });
    }

    // From a closed mesh (any thread: hand in its corners and triangles).
    public static BreakField FromMesh(IReadOnlyList<Vector3> v, IReadOnlyList<int> t, int steps = 38)
    {
        Vector3 lo = v[0], hi = v[0]; for (int i = 1; i < v.Count; i++) { lo = Vector3.Min(lo, v[i]); hi = Vector3.Max(hi, v[i]); } Vector3 e = hi - lo; float h = Mathf.Max(e.x, Mathf.Max(e.y, e.z)) / steps; Vector3 pad = Vector3.one * (2.5f * h); var g = new BreakField(lo - pad, hi + pad, h); var d2 = g.f; for (int i = 0; i < d2.Length; i++) d2[i] = 1e9f; var flip = new bool[d2.Length]; const float shift = 1.37e-3f;
        for (int k = 0; k < t.Count; k += 3)
        {
            Vector3 a = (v[t[k]] - g.lo) / h, b = (v[t[k + 1]] - g.lo) / h, c = (v[t[k + 2]] - g.lo) / h, l = Vector3.Min(a, Vector3.Min(b, c)), u = Vector3.Max(a, Vector3.Max(b, c)); int x0 = Mathf.Max(0, (int)l.x - 2), x1 = Mathf.Min(g.nx - 1, (int)u.x + 3), y0 = Mathf.Max(0, (int)l.y - 2), y1 = Mathf.Min(g.ny - 1, (int)u.y + 3), z0 = Mathf.Max(0, (int)l.z - 2), z1 = Mathf.Min(g.nz - 1, (int)u.z + 3);
            for (int z = z0; z <= z1; z++) for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++) { int i = g.I(x, y, z); float s = Off(new Vector3(x, y, z), a, b, c); if (s < d2[i]) d2[i] = s; }
                // where the grid line through (y, z) crosses the triangle, everything behind it changes side
                float py = y + shift, pz = z + 0.73f * shift, w0 = (b.y - py) * (c.z - pz) - (b.z - pz) * (c.y - py), w1 = (c.y - py) * (a.z - pz) - (c.z - pz) * (a.y - py), w2 = (a.y - py) * (b.z - pz) - (a.z - pz) * (b.y - py); if (!(w0 >= 0f && w1 >= 0f && w2 >= 0f || w0 <= 0f && w1 <= 0f && w2 <= 0f)) continue; float w = w0 + w1 + w2; if (w == 0f) continue;
                int at = Mathf.CeilToInt((w0 * a.x + w1 * b.x + w2 * c.x) / w); if (at < g.nx) flip[g.I(Mathf.Max(at, 0), y, z)] ^= true;
            }
        }
        for (int z = 0, i = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) { bool inside = false; for (int x = 0; x < g.nx; x++, i++) { inside ^= flip[i]; float d = Mathf.Min(Mathf.Sqrt(d2[i]), 3f) * h; g.f[i] = inside ? -d : d; } } g.Shut(); return g;
    }
    static float Off(Vector3 p, Vector3 a, Vector3 b, Vector3 c)       // squared distance to a triangle
    {
        Vector3 n = Vector3.Cross(b - a, c - a); float nn = n.sqrMagnitude; if (nn > 1e-12f && Vector3.Dot(Vector3.Cross(b - a, p - a), n) >= 0f && Vector3.Dot(Vector3.Cross(c - b, p - b), n) >= 0f && Vector3.Dot(Vector3.Cross(a - c, p - c), n) >= 0f) { float d = Vector3.Dot(p - a, n); return d * d / nn; }
        return Mathf.Min(Line(a, b), Mathf.Min(Line(b, c), Line(c, a))); float Line(Vector3 u, Vector3 v) { Vector3 e = v - u, w = p - u; return (w - e * Mathf.Clamp01(Vector3.Dot(w, e) / Mathf.Max(e.sqrMagnitude, 1e-12f))).sqrMagnitude; }
    }

    public float At(Vector3 p)
    {
        p = (p - lo) / h; int x = Mathf.Clamp((int)p.x, 0, nx - 2), y = Mathf.Clamp((int)p.y, 0, ny - 2), z = Mathf.Clamp((int)p.z, 0, nz - 2), i = I(x, y, z), sy = nx, sz = nx * ny; float u = Mathf.Clamp01(p.x - x), v = Mathf.Clamp01(p.y - y), w = Mathf.Clamp01(p.z - z);
        return Mathf.Lerp(Mathf.Lerp(Mathf.Lerp(f[i], f[i + 1], u), Mathf.Lerp(f[i + sy], f[i + sy + 1], u), v), Mathf.Lerp(Mathf.Lerp(f[i + sz], f[i + sz + 1], u), Mathf.Lerp(f[i + sz + sy], f[i + sz + sy + 1], u), v), w);
    }

    // The part of it that all the sides keep (metres, below 0: kept), in a grid no larger than needed.
    public BreakField Cut(params float[][] sides)
    {
        var side = sides[0]; if (sides.Length > 1) { side = (float[])side.Clone(); for (int k = 1; k < sides.Length; k++) { var o = sides[k]; for (int i = 0; i < side.Length; i++) if (o[i] > side[i]) side[i] = o[i]; } }
        int x0 = nx, y0 = ny, z0 = nz, x1 = 0, y1 = 0, z1 = 0; for (int z = 0, i = 0; z < nz; z++) for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++, i++) if (f[i] < 0f && side[i] < 0f) { x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x); y0 = Mathf.Min(y0, y); y1 = Mathf.Max(y1, y); z0 = Mathf.Min(z0, z); z1 = Mathf.Max(z1, z); }
        if (x1 < x0) return null; x0 = Mathf.Max(x0 - 2, 0); y0 = Mathf.Max(y0 - 2, 0); z0 = Mathf.Max(z0 - 2, 0); x1 = Mathf.Min(x1 + 2, nx - 1); y1 = Mathf.Min(y1 + 2, ny - 1); z1 = Mathf.Min(z1 + 2, nz - 1); var g = new BreakField(P(x0, y0, z0), P(x1, y1, z1) - Vector3.one * (0.5f * h), h);
        var old = new List<(float[] v, bool fresh)>(layers); if (old.Count == 0) old.Add((f, false)); foreach (var o in sides) old.Add((o, true)); foreach (var (o, fresh) in old) { var v = new float[g.f.Length]; bool cuts = false; for (int z = 0, k = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) { int i = I(x0, Mathf.Min(y + y0, ny - 1), Mathf.Min(z + z0, nz - 1)); for (int x = 0; x < g.nx; x++, k++) { v[k] = o[i + Mathf.Min(x, nx - 1 - x0)]; cuts |= v[k] > -h; } } if (cuts) g.layers.Add((v, fresh)); }
        // old cracks beyond a handful share a layer
        while (g.layers.Count > 8) { var a = g.layers[1].v; var b = g.layers[2].v; for (int i = 0; i < a.Length; i++) a[i] = Mathf.Max(a[i], b[i]); g.layers.RemoveAt(2); }
        for (int i = 0; i < g.f.Length; i++) { float v = -1e9f; foreach (var (o, _) in g.layers) if (o[i] > v) v = o[i]; g.f[i] = v; } g.Shut(); return g;
    }

    // Surface nets: one corner in each box the surface passes. Closed by its making. Where two layers meet the corner sits on their common edge, and each has its own normal there.
    public void Skin(BreakLook to, bool smooth, Func<int, byte> load = null)
    {
        var ls = layers.Count > 0 ? layers : new List<(float[] v, bool fresh)> { (f, false) }; int many = ls.Count, sy = nx, sz = nx * ny; var at = new int[many][]; at[0] = new int[f.Length]; var pos = new Vector3[f.Length]; var c = new float[8]; int[] step = { 0, 1, sy, sy + 1, sz, sz + 1, sz + sy, sz + sy + 1 };
        for (int z = 0; z < nz - 1; z++) for (int y = 0; y < ny - 1; y++) for (int x = 0; x < nx - 1; x++)
        {
            int i = I(x, y, z), mask = 0; for (int k = 0; k < 8; k++) if ((c[k] = f[i + step[k]]) < 0f) mask |= 1 << k; if (mask == 0 || mask == 255) continue; Vector3 s = default; int n = 0, one = -1; bool mixed = false; float xx = 0f, yy = 0f, zz = 0f, xy = 0f, xz = 0f, yz = 0f; Vector3 r = default;
            for (int turn = 0; turn < 2; turn++)
            {
                if (turn == 1) { if (!mixed) break; s /= n; }
                for (int k = 0; k < 8; k++) for (int b = 1; b < 8; b <<= 1)
                {
                    if ((k & b) != 0) continue; int j = k | b; if ((mask >> k & 1) == (mask >> j & 1)) continue; float u = c[k] / (c[k] - c[j]); var q = new Vector3((k & 1) + (b == 1 ? u : 0f), (k >> 1 & 1) + (b == 2 ? u : 0f), (k >> 2) + (b == 4 ? u : 0f)); int l = many == 1 ? 0 : Top(ls, i + step[k], i + step[j], u);
                    if (turn == 0) { s += q; n++; if (one < 0) one = l; mixed |= one != l; continue; } Vector3 g = Slope(ls[l].v, i, sy, sz); float m = g.magnitude; if (m < 1e-9f) continue; g /= m; float e = Vector3.Dot(g, q - s); xx += g.x * g.x; yy += g.y * g.y; zz += g.z * g.z; xy += g.x * g.y; xz += g.x * g.z; yz += g.y * g.z; r += e * g;
                }
            }
            if (mixed)
            {   // the place that lies best on all the faces that pass here
                const float hold = 0.06f; xx += hold; yy += hold; zz += hold; float a0 = yy * zz - yz * yz, a1 = xz * yz - xy * zz, a2 = xy * yz - xz * yy, det = xx * a0 + xy * a1 + xz * a2; s += new Vector3(a0 * r.x + a1 * r.y + a2 * r.z, a1 * r.x + (xx * zz - xz * xz) * r.y + (xy * xz - xx * yz) * r.z, a2 * r.x + (xy * xz - xx * yz) * r.y + (xx * yy - xy * xy) * r.z) / det; s = Vector3.Max(Vector3.zero, Vector3.Min(Vector3.one, s));
            }
            else s /= n; pos[i] = P(x, y, z) + s * h;
        }
        for (int z = 1; z < nz - 1; z++) for (int y = 1; y < ny - 1; y++) for (int x = 1; x < nx - 1; x++) { int i = I(x, y, z); bool a = f[i] < 0f; if (a != f[i + 1] < 0f) Quad(i, i + 1, i - sy - sz, i - sz, i, i - sy, !a); if (a != f[i + sy] < 0f) Quad(i, i + sy, i - 1 - sz, i - 1, i, i - sz, !a); if (a != f[i + sz] < 0f) Quad(i, i + sz, i - 1 - sy, i - sy, i, i - 1, !a); }
        void Quad(int p, int q, int a, int b, int d, int e, bool turn) { int l = many == 1 ? 0 : Top(ls, p, q, f[p] / (f[p] - f[q])); a = V(l, a); b = V(l, b); d = V(l, d); e = V(l, e); if (turn) { int s = b; b = e; e = s; } to.tri.Add(a); to.tri.Add(b); to.tri.Add(d); to.tri.Add(a); to.tri.Add(d); to.tri.Add(e); }
        int V(int l, int i)
        {
            var o = at[l] ??= new int[f.Length]; if (o[i] != 0) return o[i] - 1; o[i] = to.at.Count + 1; Vector3 g = Slope(ls[l].v, i, sy, sz); if (load != null) { int near = i; for (int k = 0; k < 8; k++) if (f[i + step[k]] < 0f) { near = i + step[k]; break; } to.load = load(near); } to.Point(pos[i], g.sqrMagnitude > 1e-16f ? g.normalized : Vector3.up, ls[l].fresh ? 1f : 0f, 0f); return o[i] - 1;
        }
    }
    static int Top(List<(float[] v, bool fresh)> ls, int a, int b, float u) { int best = 0; float most = float.MinValue; for (int l = 0; l < ls.Count; l++) { var o = ls[l].v; float v = o[a] + (o[b] - o[a]) * u; if (v > most) { most = v; best = l; } } return best; }
    static Vector3 Slope(float[] v, int i, int sy, int sz) { float a = v[i], b = v[i + 1], c = v[i + sy], d = v[i + sy + 1], e = v[i + sz], f = v[i + sz + 1], g = v[i + sz + sy], h = v[i + sz + sy + 1]; return new Vector3(b + d + f + h - a - c - e - g, c + d + g + h - a - b - e - f, e + f + g + h - a - b - c - d); }
}

// A part of any shape. Compact ones (boulders) split right through; long, thin or hollow ones get cells like a plate and break where the load says.
public sealed class BreakBody : BreakPart
{
    readonly BreakField _g; readonly int[] _cell; Vector3[] _site; readonly bool _alone; readonly float _rough;      // _cell: of each grid point, -1 outside

    public BreakBody(BreakPartDef d) : this(d, d.field) { }
    BreakBody(BreakPartDef d, BreakField g)
    {
        Begin(d); _g = g; Vector3 lo = Vector3.one * 1e9f, hi = -lo; int inside = 0; for (int z = 0, i = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) for (int x = 0; x < g.nx; x++, i++) if (g.f[i] < 0f) { inside++; var p = g.P(x, y, z); lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        half = 0.5f * (hi - lo) + Vector3.one * (0.5f * g.h); reach = Mathf.Max(lo.magnitude, hi.magnitude) + g.h; float V = inside * g.h * g.h * g.h, least = Mathf.Min(half.x, Mathf.Min(half.y, half.z)), most = Mathf.Max(half.x, Mathf.Max(half.y, half.z)); _alone = whole = !stuff.Grain && least > 0.3f * most && V > 0.3f * 8f * half.x * half.y * half.z; _rough = 0.004f + 0.05f * Mathf.Min(most, 0.6f) * (0.6f + stuff.crumble);
        needs = 333f * durable * stuff.pull * Mathf.Pow(Mathf.Max(V, 1e-9f), 2f / 3f); _cell = new int[g.f.Length]; for (int i = 0; i < _cell.Length; i++) _cell[i] = -1;
        if (whole) _site = new[] { 0.5f * (lo + hi) }; else Sites(lo, hi, V); Cells(d.load);
    }
    void Sites(Vector3 lo, Vector3 hi, float V)
    {
        float s = Mathf.Max(Mathf.Max(stuff.cell, 3f * _g.h), Mathf.Pow(V / 160f, 1f / 3f)), r = 0.8f * s; var p = new List<Vector3>(); for (int k = 0, miss = 0; k < 20000 && p.Count < 200; k++) { var q = new Vector3(Mathf.Lerp(lo.x, hi.x, BreakMath.Hash(k, 21 + (int)seed)), Mathf.Lerp(lo.y, hi.y, BreakMath.Hash(k, 22 + (int)seed)), Mathf.Lerp(lo.z, hi.z, BreakMath.Hash(k, 23 + (int)seed))); if (_g.f[_g.Near(q)] >= 0f) continue; bool ok = true; foreach (var o in p) if ((o - q).sqrMagnitude < r * r) { ok = false; break; } if (ok) p.Add(q); else if (++miss > 1500) break; }
        _site = p.ToArray();
    }
    Vector3 Bent(Vector3 p) { float f = 0.35f / Mathf.Max(_rough, 1e-3f) * 0.4f; int k = (int)seed; return p + _rough * new Vector3(BreakMath.Noise(p * f, k), BreakMath.Noise(p * f, k + 1), BreakMath.Noise(p * f, k + 2)); }
    void Cells(float load)
    {
        var g = _g; count = _site.Length; mid = new Vector3[count]; vol = new float[count]; mass = new float[count]; float v = g.h * g.h * g.h; var size = new int[count];
        for (int z = 0, i = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) for (int x = 0; x < g.nx; x++, i++) { if (g.f[i] >= 0f) continue; var p = g.P(x, y, z); int c = 0; if (count > 1) { var q = Bent(p); float b = float.MaxValue; for (int k = 0; k < count; k++) { float e = (_site[k] - q).sqrMagnitude; if (e < b) { b = e; c = k; } } } _cell[i] = c; size[c]++; mid[c] += p; }
        for (int c = 0; c < count; c++) { vol[c] = Mathf.Max(1, size[c]) * v; mid[c] = Out(size[c] > 0 ? mid[c] / size[c] : _site[c]); mass[c] = vol[c] * stuff.density; } if (count < 2) return;
        // faces: counted in little squares
        var of = new Dictionary<long, int>(); var pts = new List<List<Vector3>>(); int[] step = { 1, g.nx, g.nx * g.ny }; for (int z = 0, i = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) for (int x = 0; x < g.nx; x++, i++) for (int a = 0; a < 3 && _cell[i] >= 0; a++) { int j = i + step[a]; if (j >= _cell.Length || _cell[j] < 0 || _cell[j] == _cell[i]) continue; int p = Mathf.Min(_cell[i], _cell[j]), q = Mathf.Max(_cell[i], _cell[j]); long key = (long)p << 32 | (uint)q; if (!of.TryGetValue(key, out int f)) { of[key] = f = faces.Count; faces.Add(new BreakFace { a = p, b = q }); pts.Add(new List<Vector3>()); } var m = g.P(x, y, z); m[a] += 0.5f * g.h; pts[f].Add(m); }
        for (int f = 0; f < faces.Count; f++)
        {
            var w = faces[f]; Vector3 n = (_site[w.b] - _site[w.a]).normalized, m = default, u = Vector3.Cross(n, Mathf.Abs(n.x) < 0.8f ? Vector3.right : Vector3.up).normalized, r = Vector3.Cross(n, u); foreach (var p in pts[f]) m += p; m /= pts[f].Count; float grow = Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z), area = pts[f].Count * g.h * g.h / grow, su = 0f, sv = 0f; foreach (var p in pts[f]) { float a = Vector3.Dot(p - m, u), b = Vector3.Dot(p - m, r); su += b * b; sv += a * a; }      // the stairs of the squares are longer than the slope
            su = su / pts[f].Count + g.h * g.h / 12f; sv = sv / pts[f].Count + g.h * g.h / 12f; w.at = Out(m); w.n = turn * n; w.u = turn * u; w.v = turn * r; w.area = area; w.iu = area * su; w.iv = area * sv; w.cu = Mathf.Sqrt(3f * su); w.cv = Mathf.Sqrt(3f * sv); faces[f] = w;
        }
    }

    public override int CellAt(Vector3 p)
    {
        Vector3 q = (p - _g.lo) / _g.h; if (q.x < 0f || q.y < 0f || q.z < 0f || q.x > _g.nx - 1 || q.y > _g.ny - 1 || q.z > _g.nz - 1) return -1; int c = _cell[_g.Near(p)]; if (c >= 0) return c;
        for (int k = 0; k < 6; k++) { var e = Vector3.zero; e[k >> 1] = (k & 1) == 0 ? _g.h : -_g.h; c = _cell[_g.Near(p + e)]; if (c >= 0) return c; } return -1;
    }
    public override void Surface(float step, List<Skin> to) { var l = new BreakLook(); _g.Skin(l, true); for (int i = 0; i < l.at.Count; i++) { int c = CellAt(l.at[i] - l.dir[i] * (0.8f * _g.h)); if (c >= 0) to.Add(new Skin { p = l.at[i], n = l.dir[i], area = _g.h * _g.h, cell = c }); } }

    public override void Look(bool[] own, float[] worn, float[] load, bool smooth, BreakLook to)
    {
        bool all = true; for (int c = 0; c < count; c++) all &= own[c]; Func<int, byte> paint = null; if (load != null) paint = i => { int c = _cell[i]; return c < 0 ? to.load : (byte)(255f * Mathf.Clamp01(load[c])); }; if (all) { _g.Skin(to, smooth, paint); return; }
        var side = new float[_g.f.Length]; for (int z = 0, i = 0; z < _g.nz; z++) for (int y = 0; y < _g.ny; y++) for (int x = 0; x < _g.nx; x++, i++)
        {
            if (_g.f[i] > 2f * _g.h) { side[i] = _g.h; continue; } Vector3 p = Bent(_g.P(x, y, z)); float a = float.MaxValue, b = float.MaxValue; int ia = 0, ib = 0; for (int k = 0; k < count; k++) { float e = (_site[k] - p).sqrMagnitude; if (own[k]) { if (e < a) { a = e; ia = k; } } else if (e < b) { b = e; ib = k; } } side[i] = (a - b) / (2f * (_site[ia] - _site[ib]).magnitude);
        }
        _g.Cut(side)?.Skin(to, smooth);
    }
    public override void Hulls(bool[] own, int most, List<BreakHull> to)
    {
        var l = new BreakLook(); Look(own, null, null, true, l); if (l.at.Count < 4) return; if (_alone) { Hull(l.at, to); return; }
        Vector3 lo = l.at[0], hi = lo; foreach (var p in l.at) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); } Vector3 e = hi - lo; int a = e.x > e.y && e.x > e.z ? 0 : e.y > e.z ? 1 : 2, n = Mathf.Clamp(Mathf.RoundToInt(e[a] / Mathf.Max(0.8f * (e.x + e.y + e.z - e[a]) * 0.5f, 1e-3f)), 1, most);
        for (int k = 0; k < n; k++) { float x0 = lo[a] + e[a] * k / n - _g.h, x1 = lo[a] + e[a] * (k + 1) / n + _g.h; var q = new List<Vector3>(); foreach (var p in l.at) if (p[a] >= x0 && p[a] <= x1) q.Add(p); Hull(q, to); }
        void Hull(List<Vector3> p, List<BreakHull> o) { var h = new BreakHull(); if (p.Count > 3 && ItemHull.Build(p, h.at, h.tri, 0.03f)) o.Add(h); }
    }

    // ---- compact stones: where they part ------------------------------------------------------------------------------------------------

    // A crack that has been started: through the place that was struck, along the blow. n: which way the halves go; need: J to open it all; hurt: the share it has had.
    public sealed class Plan { public Vector3 at, way, n; public float need, hurt; }
    public readonly List<Plan> plans = new List<Plan>(); List<Vector3> _pts;

    // Every place inside, thinned out.
    List<Vector3> Inside() { if (_pts != null) return _pts; var g = _g; _pts = new List<Vector3>(); int inside = 0; foreach (float v in g.f) if (v < 0f) inside++; int skip = Mathf.Max(1, inside / 1400), k = (int)(seed % (uint)skip); for (int z = 0, i = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) for (int x = 0; x < g.nx; x++, i++) if (g.f[i] < 0f && k++ % skip == 0) _pts.Add(g.P(x, y, z)); return _pts; }

    // The crack that is easiest to open through `at`: little area for what it takes off, near the way of the blow, and along the flaws of this stone. So a corner comes off when it is hit there, and the same stone parts differently from another side.
    Plan Choose(Vector3 at, Vector3 way, List<Vector3> p, int salt, float lean)
    {
        way = way.sqrMagnitude > 1e-6f ? way.normalized : Vector3.down; Vector3 u = Vector3.Cross(way, Mathf.Abs(way.y) < 0.8f ? Vector3.up : Vector3.right).normalized, v = Vector3.Cross(way, u); float V = p.Count > 0 ? vol[0] * p.Count / Inside().Count : 0f, each = V / Mathf.Max(p.Count, 1), w = 1.3f * Mathf.Pow(Mathf.Max(each, 1e-12f), 1f / 3f), all = 1.2f * Mathf.Pow(Mathf.Max(V, 1e-9f), 2f / 3f), best = float.MaxValue; Plan o = null; const int N = 14;
        for (int i = 0; i < 3 * N; i++)
        {
            float a = (i % N + 0.9f * R(salt + i)) * Mathf.PI / N, t = lean * (i / N == 0 ? 0.25f * (R(salt + i + 50) - 0.5f) : (i / N == 1 ? 1f : -1f) * (0.3f + 0.7f * R(salt + i + 50))); Vector3 n = (u * Mathf.Cos(a) + v * Mathf.Sin(a)) * Mathf.Cos(t) + way * Mathf.Sin(t); int on = 0, over = 0; foreach (var q in p) { float d = Vector3.Dot(q - at, n); if (d > 0f) over++; if (d < w && d > -w) on++; }
            float share = Mathf.Min(over, p.Count - over) / (float)Mathf.Max(p.Count, 1); if (share < 0.025f) continue; float area = on * each / (2f * w), flaw = 0f; for (int k = 0; k < 3; k++) flaw = Mathf.Max(flaw, Mathf.Abs(Vector3.Dot(n, new Vector3(R(900 + 3 * k) - 0.5f, R(901 + 3 * k) - 0.5f, R(902 + 3 * k) - 0.5f).normalized))); flaw = flaw * flaw * flaw * flaw;
            float cost = area * (1f - 0.4f * flaw) * (0.85f + 0.3f * R(salt + i + 200)) / Mathf.Pow(share, 0.4f); if (cost < best) { best = cost; o = new Plan { at = at, way = way, n = n, need = needs * Mathf.Clamp(area * (1f - 0.4f * flaw) / all, 0.12f, 1.6f) }; }
        }
        return o; float R(int k) => BreakMath.Hash((int)seed, k);
    }
    static int Salt(Vector3 p, float size) { p *= 23f / Mathf.Max(size, 0.01f); return 64 * (Mathf.RoundToInt(p.x) * 73 ^ Mathf.RoundToInt(p.y) * 179 ^ Mathf.RoundToInt(p.z) * 283) & 0xfffff; }

    // A blow on a whole stone: opens the crack nearest to it a little more, or starts a new one. True: it is through.
    public override bool Bear(Vector3 own, Vector3 way, float E, float strength, out Vector4 crack)
    {
        crack = default; float size = Mathf.Pow(vol[0], 1f / 3f); if (E < 0.02f * needs * strength) return false; own = OnSkin(own); Plan o = null; float near = 0.3f * size; foreach (var q in plans) { float d = (q.at - own).magnitude; if (d < near && Vector3.Dot(q.way, way) > 0.5f) { near = d; o = q; } }
        if (o == null) { o = Choose(own, way, Inside(), Salt(own, size), 0.75f); if (o == null) return false; foreach (var q in plans) o.hurt = Mathf.Max(o.hurt, 0.4f * q.hurt); if (plans.Count > 5) plans.RemoveAt(0); plans.Add(o); }
        float share = E / (o.need * strength); if (share < 1f) share /= Mathf.Max(stuff.Lasts, 0.05f); o.hurt += share; crack = new Vector4(o.n.x, o.n.y, o.n.z, Mathf.Min(o.hurt, 1f) * 1.1f * half.magnitude); if (o.hurt < 1f) return false; plans.Remove(o); plans.Add(o); return true;
    }
    // m from its outside, below 0 inside.
    public float Gap(Vector3 own) { Vector3 q = Vector3.Max(_g.lo, Vector3.Min(_g.P(_g.nx - 1, _g.ny - 1, _g.nz - 1), own)); return Mathf.Max(_g.At(q), 0f) + (own - q).magnitude + Mathf.Min(_g.At(q), 0f); }
    public override Vector3 Seen(Vector3 own) => Mathf.Abs(Gap(own)) < 0.1f ? OnSkin(own) : own;
    // The nearest place on the outside.
    Vector3 OnSkin(Vector3 p) { p = Vector3.Max(_g.lo + Vector3.one * _g.h, Vector3.Min(_g.P(_g.nx - 2, _g.ny - 2, _g.nz - 2), p)); for (int k = 0; k < 8; k++) { float d = _g.At(p), e = _g.h; var n = new Vector3(_g.At(p + Vector3.right * e) - _g.At(p - Vector3.right * e), _g.At(p + Vector3.up * e) - _g.At(p - Vector3.up * e), _g.At(p + Vector3.forward * e) - _g.At(p - Vector3.forward * e)); if (n.sqrMagnitude < 1e-12f) break; p -= n.normalized * Mathf.Clamp(d, -0.5f * half.magnitude, 0.5f * half.magnitude); } return p; }

    // One rough crack through the place that was struck; what is left of the energy splits the pieces again from there. Brittle stone goes into more. Small chips come off at the blow itself.
    public override List<BreakPart> Shatter(Vector3 own, Vector3 way, float energy)
    {
        var g = _g; own = OnSkin(own); float V = vol[0], size = Mathf.Pow(V, 1f / 3f); int salt = Salt(own, size); var first = plans.Count > 0 ? plans[plans.Count - 1] : Choose(own, way, Inside(), salt, 0.75f); var to = new List<BreakPart>(); if (first == null) return to; if (first.hurt >= 1f) own = first.at;
        float brittle = stuff.Brittle, over = Mathf.Log(Mathf.Max(energy / Mathf.Max(first.need, 1e-3f), 1f), 2f); int all = Mathf.Clamp(2 + Mathf.FloorToInt((0.35f + 0.7f * brittle + 0.4f * stuff.crumble) * over + 1.6f * brittle + 0.7f * stuff.crumble + 0.75f * BreakMath.Hash((int)seed + salt, 77)), 2, 9);
        float bite = Mathf.Clamp(0.2f * size * Mathf.Sqrt(Mathf.Clamp01(energy / needs) + 0.12f), Mathf.Min(1.3f * g.h, 0.25f * size), 0.3f * size); var pits = new float[g.f.Length]; for (int z = 0, i = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) for (int x = 0; x < g.nx; x++, i++) { Vector3 q = g.P(x, y, z) - own; float l = q.magnitude; pits[i] = bite - l * (l < 2f * bite + 2f * g.h ? 1f + 0.25f * BreakMath.Noise(q * (2f / bite), salt) : 0.75f); }
        // each piece: its points and the cuts that made it
        var pieces = new List<(List<Vector3> pts, List<float[]> cuts)> { (Inside(), new List<float[]> { pits }) }; for (int made = 1, miss = 0; made < all && miss < 4;)
        {
            int big = 0; for (int k = 1; k < pieces.Count; k++) if (pieces[k].pts.Count > pieces[big].pts.Count) big = k; if (made > 1 && pieces.Count > 2 && BreakMath.Hash(salt + made, 78) < 0.3f) big = (big + 1) % pieces.Count; var (pts, cuts) = pieces[big]; if (pts.Count < 60) break; Vector3 mid = default; foreach (var q in pts) mid += q / pts.Count;
            var plan = made == 1 && miss == 0 ? first : Choose(Vector3.Lerp(own, mid, 0.12f + 0.4f * BreakMath.Hash(salt + made + 9 * miss, 79)), (way.normalized + 0.5f * (mid - own).normalized).normalized, pts, salt + 300 * (made + miss), 1.1f); if (plan == null) { miss++; continue; } var a = new float[g.f.Length]; BreakFast.Crack(a, g.f, 2f * g.h, g.nx, g.ny, g.nz, g.lo, g.h, plan.at, plan.n, 2f * size, _rough, (int)(seed % 10007u) + 17 * made + salt);
            var here = new List<Vector3>(); var there = new List<Vector3>(); foreach (var q in pts) (a[g.Near(q)] < 0f ? here : there).Add(q); if (here.Count < 12 || there.Count < 12) { miss++; continue; } var b = new float[a.Length]; for (int i = 0; i < a.Length; i++) b[i] = -a[i]; pieces[big] = (here, new List<float[]>(cuts) { a }); pieces.Add((there, new List<float[]>(cuts) { b })); made++;
        }
        if (pieces.Count < 2) return to; uint k0 = 1; foreach (var (_, cuts) in pieces) { var f = g.Cut(cuts.ToArray()); if (f != null) Give(f); }
        // chips: the bite, on a finer grid, in small lumps round the blow
        var fine = new BreakField(own - Vector3.one * (1.3f * bite), own + Vector3.one * (1.3f * bite), bite / 7f); for (int z = 0, i = 0; z < fine.nz; z++) for (int y = 0; y < fine.ny; y++) for (int x = 0; x < fine.nx; x++, i++) { var q = fine.P(x, y, z); fine.f[i] = g.At(q); } fine.layers.Add(((float[])fine.f.Clone(), false)); var ball = new float[fine.f.Length]; for (int z = 0, i = 0; z < fine.nz; z++) for (int y = 0; y < fine.ny; y++) for (int x = 0; x < fine.nx; x++, i++) { var q = fine.P(x, y, z) - own; ball[i] = q.magnitude * (1f + 0.25f * BreakMath.Noise(q * (2f / bite), salt)) - bite; }
        var s = new List<Vector3>(); for (int i = 0; i < 40 && s.Count < 6; i++) { var q = new Vector3(BreakMath.Hash(salt + i, 81) - 0.5f, BreakMath.Hash(salt + i, 82) - 0.5f, BreakMath.Hash(salt + i, 83) - 0.5f) * (s.Count == 0 ? 0.2f * bite : 1.9f * bite) + own; if (fine.At(q) > 0f && s.Count > 0) continue; s.Add(q); } var bent = new Vector3[fine.f.Length]; for (int z = 0, i = 0; z < fine.nz; z++) for (int y = 0; y < fine.ny; y++) for (int x = 0; x < fine.nx; x++, i++) { var q = fine.P(x, y, z); if (ball[i] < 2f * fine.h) q += 0.1f * bite * new Vector3(BreakMath.Noise(q * (5f / bite), 1), BreakMath.Noise(q * (5f / bite), 2), BreakMath.Noise(q * (5f / bite), 3)); bent[i] = q; }
        for (int c = 0; c < s.Count; c++) { var o = new float[fine.f.Length]; for (int i = 0; i < o.Length; i++) { var q = bent[i]; float v = -1e9f; for (int j = 0; j < s.Count; j++) if (j != c) { Vector3 e = s[j] - s[c]; v = Mathf.Max(v, Vector3.Dot(q - 0.5f * (s[j] + s[c]), e) / e.magnitude); } o[i] = Mathf.Max(v, ball[i]); } var f = s.Count > 1 ? fine.Cut(o) : null; if (f != null) Give(f); }
        return to;
        void Give(BreakField f) { int n = 0; foreach (float v in f.f) if (v < 0f) n++; if (n > 20) to.Add(new BreakBody(new BreakPartDef { name = name, material = material, stuff = stuff, durable = durable, at = at, turn = turn, seed = seed * 3u + k0++ }, f)); }
    }
}
