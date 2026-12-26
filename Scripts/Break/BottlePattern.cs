using System.Collections.Generic;
using UnityEngine;

// How a bottle (Scripts/Items/Bottle.cs) goes to pieces when it is hit at one height of its side: cracks run out from there, small splinters at the blow, long curved shards further off; the neck stays whole, the bottom too unless the blow is close to it.
// Worked out beforehand on a thread; the bottle is round, so one pattern serves every side: it is made for a blow at +X and turned. No Unity calls.
public sealed class BottlePattern
{
    public sealed class Shard { public BreakLook look = new BreakLook(); public BreakHull hull; public Vector3 middle; public float mass, size; public bool neck, bottom; }
    public readonly List<Shard> shards = new List<Shard>(); public readonly float height;       // height: of the blow, m from the bottle's middle

    public const float High = 0.170f, Around = 6.2831853f * Bottle.Wide;                          // the side unrolled, m
    const int kStrips = 30; const float kHalf = 0.5f * Around; readonly uint _seed; readonly float[] _low = new float[kStrips], _top = new float[kStrips];
    // places along the outline, m of its length from the middle of the bottom: fixed ones below and above the two rough edges
    static readonly float[] s_len = Lengths(), s_below = { 0f, 0.016f, s_len[1], s_len[2], s_len[3] }, s_above = { At(0.080f), s_len[9], At(0.102f), s_len[10], s_len[11], s_len[12], s_len[13] }; static readonly float s_edgeLow = At(-0.111f), s_edgeTop = At(0.063f);
    static readonly float[] s_lines = Lines(); static int Below => s_below.Length;                 // w: 0 .. Below bottom, .. Below + 1 the side, then the neck
    static float End => s_below.Length + 1 + s_above.Length;
    static float[] Lengths() { var p = Bottle.Profile; var l = new float[p.Length]; for (int i = 1; i < l.Length; i++) l[i] = l[i - 1] + (p[i] - p[i - 1]).magnitude; return l; }
    static float At(float y) { var p = Bottle.Profile; for (int i = 2; i < p.Length; i++) if (p[i].y >= y) return Mathf.Lerp(s_len[i - 1], s_len[i], (y - p[i - 1].y) / Mathf.Max(p[i].y - p[i - 1].y, 1e-6f)); return s_len[p.Length - 1]; }
    static float[] Lines() { var l = new List<float>(); for (int i = 0; i <= Below; i++) l.Add(i); foreach (float f in new[] { 0.15f, 0.3f, 0.45f, 0.6f, 0.7f, 0.77f, 0.84f, 0.92f, 1f }) l.Add(Below + f); for (int i = 1; i <= s_above.Length; i++) l.Add(Below + 1 + i); return l.ToArray(); }

    float R(int a, int b) => ItemMath.Hash01(_seed * 7919u + (uint)a, (uint)b);

    public BottlePattern(float at, uint seed)
    {
        _seed = seed; height = Mathf.Lerp(-0.105f, 0.055f, at); for (int i = 0; i < kStrips; i++) { _low[i] = 0.004f * (R(i, 1) - 0.5f) + 0.004f * (R(i / 3, 2) - 0.5f); _top[i] = 0.007f * (R(i, 3) - 0.5f) + 0.012f * (R(i / 4, 4) - 0.5f); }
        // the bottom, whole or in three
        if (at > 0.2f || R(1, 9) < 0.35f) Add(Box(-kHalf, kHalf, 0f, Below), true).bottom = true; else { float a = -kHalf, step = Around / 3f; for (int i = 0; i < 3; i++) { float b = i == 2 ? kHalf : a + step * (0.8f + 0.4f * R(i, 10)); Add(Box(a, b, 0f, Below), false).bottom = true; a = b; } }
        foreach (var p in Star(new Vector2(0f, Mathf.Clamp(at, 0.03f, 0.97f) * High))) { for (int i = 0; i < p.Count; i++) p[i] = new Vector2(p[i].x, Below + p[i].y / High); Add(p, false); }
        Add(Box(-kHalf, kHalf, Below + 1, End), true).neck = true; shards.RemoveAll(s => s.look.tri.Count == 0 || s.hull == null || s.hull.tri.Count == 0 && !s.neck);
    }

    // ---- cutting the side ----------------------------------------------------------------------------------------------------------

    static List<Vector2> Box(float x0, float x1, float y0, float y1) => new List<Vector2> { new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, y1), new Vector2(x0, y1) };
    // What lies on the side dot(n, p) <= d.
    static List<Vector2> Clip(List<Vector2> p, Vector2 n, float d)
    {
        var o = new List<Vector2>(p.Count + 1); for (int i = 0; i < p.Count; i++) { Vector2 a = p[i], b = p[(i + 1) % p.Count]; float x = Vector2.Dot(a, n) - d, y = Vector2.Dot(b, n) - d; if (x <= 0f) o.Add(a); if (x < 0f && y > 0f || x > 0f && y < 0f) o.Add(a + (b - a) * (x / (x - y))); } return o;
    }
    static float Area(List<Vector2> p) { float a = 0f; for (int i = 0; i < p.Count; i++) { Vector2 q = p[(i + 1) % p.Count]; a += p[i].x * q.y - q.x * p[i].y; } return 0.5f * a; }
    List<List<Vector2>> Star(Vector2 hit)
    {
        var to = new List<List<Vector2>>(); int m = 9 + (int)(3f * R(2, 20)); float first = 6.2832f * R(3, 20); var a = new float[m + 1]; for (int i = 0; i < m; i++) a[i] = first + (i + 0.7f * (R(i, 21) - 0.5f)) * 6.2832f / m; a[m] = a[0] + 6.2832f;
        for (int i = 0; i < m; i++)
        {
            Vector2 u = Way(a[i]), v = Way(a[i + 1]), w = Way(0.5f * (a[i] + a[i + 1])); var p = Clip(Clip(Box(-kHalf, kHalf, 0f, High), new Vector2(u.y, -u.x), hit.x * u.y - hit.y * u.x), new Vector2(-v.y, v.x), hit.y * v.x - hit.x * v.y); if (p.Count < 3) continue; float far = 0f; foreach (var q in p) far = Mathf.Max(far, Vector2.Dot(q - hit, w));
            // the point at the blow breaks off, and once more behind it
            float r = Mathf.Min(Mathf.Lerp(0.009f, 0.019f, R(i, 23)), 0.45f * far); p = Split(p, 0.5f * (a[i] + a[i + 1]) + 0.9f * (R(i, 24) - 0.5f), hit + r * w); if (far > 0.045f && R(i, 25) < 0.55f) { r = Mathf.Lerp(0.024f, 0.038f, R(i, 26)); p = Split(p, 0.5f * (a[i] + a[i + 1]) + 1.2f * (R(i, 27) - 0.5f), hit + r * w); }
            if (p.Count < 3) continue; float c = R(i, 28); if (c < 0.35f && far > 0.08f) p = Split(p, 0.5f * (a[i] + a[i + 1]) + 1.5f * (R(i, 29) - 0.5f), hit + far * (0.5f + 0.25f * R(i, 30)) * w);
            else if (c < 0.6f && far > 0.07f) p = Split(p, Mathf.Lerp(a[i], a[i + 1], 0.35f + 0.3f * R(i, 31)) + 1.5708f, hit + 0.8f * r * w); Take(p);
        }
        return to; void Take(List<Vector2> q) { if (q.Count > 2 && Area(q) > 6e-6f) to.Add(q); } static Vector2 Way(float x) => new Vector2(Mathf.Cos(x), Mathf.Sin(x));
        // keeps the far side, the near one is a shard
        List<Vector2> Split(List<Vector2> q, float angle, Vector2 through) { var n = Way(angle); float d = Vector2.Dot(n, through); Take(Clip(q, n, d)); return Clip(q, -n, -d); }
    }

    // ---- onto the bottle -----------------------------------------------------------------------------------------------------------------

    static float Strip(float[] f, float x) { float t = (x + kHalf) / Around * kStrips; int i = Mathf.FloorToInt(t); t -= i; int a = ((i % kStrips) + kStrips) % kStrips; return Mathf.Lerp(f[a], f[(a + 1) % kStrips], t); }
    // The place on the outside, which way out is, and how thick the glass is there.
    void Skin(Vector2 p, out Vector3 at, out Vector3 dir, out float thick)
    {
        float x = p.x, w = p.y, lo = s_edgeLow + Strip(_low, x), hi = s_edgeTop + Strip(_top, x), s; int n = Below;
        if (w <= n - 1) { int i = Mathf.Min((int)w, n - 2); s = Mathf.Lerp(s_below[i], s_below[i + 1], w - i); } else if (w < n) s = Mathf.Lerp(s_below[n - 1], lo, w - n + 1);
        else if (w <= n + 1)
        {   // cracks are not quite straight
            float v = w - n, rim = Mathf.Min(Mathf.Min(v, 1f - v) * High, kHalf - Mathf.Abs(x)); rim = Mathf.Clamp01(rim * 80f); var q = new Vector3(x * 70f, v * High * 70f, 3f); x += 0.0022f * rim * BreakMath.Noise(q, (int)_seed); s = Mathf.Lerp(lo, hi, v) + 0.0022f * rim * BreakMath.Noise(q, (int)_seed + 5);
        }
        else { int i = Mathf.Min((int)(w - n - 1), s_above.Length - 1); s = Mathf.Lerp(i == 0 ? hi : s_above[i - 1], s_above[i], w - n - 1 - i); }
        Vector2 o = Outline(s), d = Outline(Mathf.Min(s + 0.0015f, s_len[s_len.Length - 1])) - Outline(Mathf.Max(s - 0.0015f, 0f)); d = d.normalized; float a = x / Bottle.Wide, c = Mathf.Cos(a), e = Mathf.Sin(a); at = new Vector3(o.x * c, o.y, o.x * e); dir = new Vector3(d.y * c, -d.x, d.y * e); thick = Mathf.Lerp(0.0075f, Bottle.Wall, Mathf.InverseLerp(0.02f, 0.05f, s));
    }
    static Vector2 Outline(float s) { var p = Bottle.Profile; int i = 1; while (i < p.Length - 1 && s_len[i] < s) i++; return Vector2.Lerp(p[i - 1], p[i], Mathf.Clamp01((s - s_len[i - 1]) / (s_len[i] - s_len[i - 1]))); }

    // round: goes all the way round, so its two sides are no edges.
    Shard Add(List<Vector2> cell, bool round)
    {
        var s = new Shard(); if (Area(cell) < 0f) cell.Reverse(); var l = s.look; Vector3 sum = Vector3.zero; float area = 0f;
        for (int i = 0; i < kStrips; i++)
        {
            float x0 = -kHalf + Around * i / kStrips, x1 = x0 + Around / kStrips; var strip = Clip(Clip(cell, Vector2.right, x1), Vector2.left, -x0); if (strip.Count < 3) continue;
            for (int k = 0; k + 1 < s_lines.Length; k++)
            {
                var q = Clip(Clip(strip, Vector2.up, s_lines[k + 1]), Vector2.down, -s_lines[k]); if (q.Count < 3 || Area(q) < 1e-9f) continue; int first = l.at.Count; float t0 = 0f;
                foreach (var v in q) { Skin(v, out var at, out var dir, out float t); l.Point(at, dir, 0f, 0f); l.Point(at - dir * t, -dir, 0f, 0f); t0 += t / q.Count; }
                for (int j = 1; j + 1 < q.Count; j++) { int a = first, b = first + 2 * j, c = b + 2; Vector3 n = Vector3.Cross(l.at[b] - l.at[a], l.at[c] - l.at[a]); float f = 0.5f * n.magnitude; if (f < 1e-10f) continue; bool ok = Vector3.Dot(n, l.dir[a] + l.dir[b] + l.dir[c]) > 0f; l.tri.Add(a); l.tri.Add(ok ? b : c); l.tri.Add(ok ? c : b); l.tri.Add(a + 1); l.tri.Add((ok ? c : b) + 1); l.tri.Add((ok ? b : c) + 1); sum += f * (l.at[a] + l.at[b] + l.at[c]) / 3f; area += f; s.mass += 2500f * f * t0; }
            }
        }
        // the broken edges, cut where the skin is cut
        var cuts = new List<float>(); for (int i = 0; i < cell.Count; i++)
        {
            Vector2 a = cell[i], b = cell[(i + 1) % cell.Count], d = b - a; if (round && Mathf.Abs(d.x) < 1e-6f || a.y < 1e-4f && b.y < 1e-4f) continue; float fresh = a.y > End - 1e-3f && b.y > End - 1e-3f ? 0f : 1f; cuts.Clear(); cuts.Add(0f); cuts.Add(1f);
            if (Mathf.Abs(d.x) > 1e-7f) for (int k = 0; k <= kStrips; k++) Cut((-kHalf + Around * k / kStrips - a.x) / d.x); if (Mathf.Abs(d.y) > 1e-7f) foreach (float y in s_lines) Cut((y - a.y) / d.y); cuts.Sort(); void Cut(float t) { if (t > 1e-5f && t < 1f - 1e-5f) cuts.Add(t); }
            for (int k = 0; k + 1 < cuts.Count; k++) { if (cuts[k + 1] - cuts[k] < 1e-6f) continue; Skin(a + d * cuts[k], out var p, out var n, out float t); Skin(a + d * cuts[k + 1], out var q, out var m, out float u); Vector3 pi = p - n * t, qi = q - m * u; l.Flat(p, q, pi, fresh); l.Flat(q, qi, pi, fresh); }
        }
        if (area <= 0f) return s; s.middle = sum / area; s.size = Mathf.Sqrt(area); l.Move(s.middle); var h = new BreakHull(); if (ItemHull.Build(l.at, h.at, h.tri, 0.03f)) { for (int i = 0; i < h.at.Count; i++) h.at[i] *= 0.95f; s.hull = h; } shards.Add(s); return s;
    }
}
