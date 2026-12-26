using System;
using System.Collections.Generic;
using UnityEngine;

// The rivers of the world as smooth courses: from the cells of Water.bytes (75 m) to the metre. One answer everywhere, with no edge between cells: how far the middle is, how high the water stands,
// how wide, deep and steep the river is, where it runs and how it bends. Ground() cuts its bed into the land. Any thread
public sealed class Rivers
{
    public struct Place
    {
        public bool near; public float edge;        // m to the water's edge, below 0 in the river
        public float half, level, deep, steep;      // m: half the width, the water above the sea, the most depth; fall over run
        public Vector2 flow;                        // the way it runs, 1 long
        public float bend, side;                    // 0 straight .. 1 sharp; -1 at the inner bank .. 1 at the outer one, 0 where it is straight
        public float along;                         // down the river, in steps of nine half widths: about one pool and one shallow each two or three
    }
    struct Node { public int down; public Vector2 at; public float level, deep, half, along; }
    struct Piece { public Vector2 a, b, c; public Vector4 va, vb, vc; public Vector2 mid; public float round; }       // a bow from a to c, drawn to b. Vector4: level, depth, half width, along

    readonly int _w, _d; readonly float _cell; readonly Dictionary<int, Piece[]> _at = new Dictionary<int, Piece[]>(); public readonly List<int> cells = new List<int>();
    readonly bool[] _about;                     // a river may be within Reach of this cell: most of the world is not worth a look
    public const float Reach = 70f;
    public int Count => _at.Count;

    public static Rivers Load(byte[] b)
    {
        int w = BitConverter.ToInt32(b, 4), d = BitConverter.ToInt32(b, 8), n = w * d; float cell = BitConverter.ToSingle(b, 12), low = BitConverter.ToSingle(b, 16), high = BitConverter.ToSingle(b, 20); if (b.Length < 24 + 9L * n) return null;
        var kind = new byte[n]; Buffer.BlockCopy(b, 24, kind, 0, n); float H(int layer, int i) => low + BitConverter.ToUInt16(b, 24 + layer * n + 2 * i) / 65535f * (high - low);
        return new Rivers(w, d, cell, kind, i => H(1, i), i => H(3, i), i => new Vector2((sbyte)b[24 + 5 * n + i], (sbyte)b[24 + 6 * n + i]) / 127f, i => b[24 + 7 * n + i]);
    }

    public Rivers(int w, int d, float cell, byte[] kind, Func<int, float> level, Func<int, float> bed, Func<int, Vector2> flow, Func<int, float> wide)
    {
        _w = w; _d = d; _cell = cell; var nodes = new Dictionary<int, Node>(); var from = new Dictionary<int, List<int>>(); Vector2 Middle(int c) => new Vector2(c % w + 0.5f, c / w + 0.5f) * cell;
        for (int c = 0; c < kind.Length; c++)
        {
            if (kind[c] < 4) continue; int x = c % w, z = c / w, best = -1; float most = -9f, mine = level(c); var f = flow(c);
            for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++) { if (i == 0 && j == 0 || x + i < 0 || x + i >= w || z + j < 0 || z + j >= d) continue; int e = c + j * w + i; if (kind[e] == 0) continue; float s = Vector2.Dot(f, new Vector2(i, j).normalized) - (level(e) > mine + 0.05f ? 3f : 0f); if (s > most) { most = s; best = e; } }
            if (most <= 0f) best = -1; nodes[c] = new Node { down = best, at = Middle(c), level = mine, deep = Mathf.Max(0.5f, mine - bed(c)), half = 0.5f * Mathf.Max(4f, wide(c)), along = -1f }; cells.Add(c); if (best >= 0) { if (!from.TryGetValue(best, out var l)) from[best] = l = new List<int>(); l.Add(c); }
        }
        // the cells lie in rows; the river does not: each draws towards its neighbours, and a little off the middle
        int Main(int c) { if (!from.TryGetValue(c, out var l)) return -1; int o = l[0]; foreach (int e in l) if (nodes[e].half > nodes[o].half) o = e; return o; }
        var at = new Dictionary<int, Vector2>(); foreach (int c in cells) { var n = nodes[c]; int up = Main(c); var p = n.at; if (n.down >= 0 && up >= 0) p = 0.4f * p + 0.3f * Middle(n.down) + 0.3f * Middle(up); uint h = TerrainNoise.Hash((uint)(c % w), (uint)(c / w), 17u); at[c] = p + new Vector2((h & 1023) / 1023f - 0.5f, (h >> 10 & 1023) / 1023f - 0.5f) * 0.3f * cell; }
        // steps to the mouth, worked out from the mouths up. Summed, not length / width: that would jump about wherever the width changes
        var todo = new Stack<int>(); foreach (int c in cells) if (nodes[c].down < 0 || !nodes.ContainsKey(nodes[c].down)) { var n = nodes[c]; n.along = 0f; nodes[c] = n; todo.Push(c); }
        while (todo.Count > 0) { int c = todo.Pop(); if (from.TryGetValue(c, out var l)) foreach (int e in l) { var n = nodes[e]; if (n.along >= 0f) continue; n.along = nodes[c].along + (at[e] - at[c]).magnitude * 2f / (9f * (n.half + nodes[c].half)); nodes[e] = n; todo.Push(e); } }

        _about = new bool[w * d]; foreach (int c in cells) for (int j = -2; j <= 2; j++) for (int i = -2; i <= 2; i++) { int x = c % w + i, z = c / w + j; if (x >= 0 && x < w && z >= 0 && z < d) _about[z * w + x] = true; }
        Vector4 V(int c) { var n = nodes[c]; return new Vector4(n.level, n.deep, n.half, -n.along); }
        foreach (int c in cells)
        {
            var n = nodes[c]; var l = new List<Piece>(); Vector2 p = at[c], end = p; var v = V(c); var vend = v;
            if (n.down >= 0) { if (nodes.ContainsKey(n.down)) { end = 0.5f * (p + at[n.down]); vend = 0.5f * (v + V(n.down)); } else { end = Middle(n.down); vend = v; vend.x = Mathf.Min(v.x, level(n.down)); vend.z *= 1.25f; } }
            if (from.TryGetValue(c, out var ups)) foreach (int e in ups) l.Add(new Piece { a = 0.5f * (at[e] + p), b = p, c = end, va = 0.5f * (V(e) + v), vb = v, vc = vend });
            else { var thin = v; thin.z *= 0.35f; thin.y *= 0.4f; l.Add(new Piece { a = p, b = 0.5f * (p + end), c = end, va = thin, vb = 0.5f * (v + vend), vc = vend }); }       // a spring
            for (int i = 0; i < l.Count; i++) { var q = l[i]; q.mid = (q.a + q.b + q.c) / 3f; q.round = Mathf.Max((q.a - q.mid).magnitude, Mathf.Max((q.b - q.mid).magnitude, (q.c - q.mid).magnitude)) + Mathf.Max(q.va.z, Mathf.Max(q.vb.z, q.vc.z)); l[i] = q; }       // the water is within this circle
            _at[c] = l.ToArray();
        }
    }

    public Place At(double mx, double mz)
    {
        var o = new Place { edge = Reach }; int cx = (int)Math.Floor(mx / _cell), cz = (int)Math.Floor(mz / _cell); if (cx < 0 || cz < 0 || cx >= _w || cz >= _d || !_about[cz * _w + cx]) return o; float all = 0f, first = 1e9f; Vector2 flow = Vector2.zero; float level = 0f, deep = 0f, half = 0f, steep = 0f, bend = 0f, side = 0f, along = 0f, edge = 0f; int found = 0;
        for (int pass = 0; pass < 2; pass++)        // the nearest edge, then all that are about as near: where two rivers meet they become one
            for (int j = -2; j <= 2; j++) for (int i = -2; i <= 2; i++)
            {
                int x = cx + i, z = cz + j; if (x < 0 || z < 0 || x >= _w || z >= _d || !_at.TryGetValue(z * _w + x, out var l)) continue;
                for (int m = 0; m < l.Length; m++)
                {
                    ref readonly Piece q = ref l[m]; float gx = (float)(mx - q.mid.x), gz = (float)(mz - q.mid.y), far = q.round + (pass == 0 ? Mathf.Min(first, Reach) : first + 9f); if (far < 0f || gx * gx + gz * gz > far * far) continue;
                    var p = new Vector2((float)(mx - q.b.x), (float)(mz - q.b.y)); Vector2 a = q.a - q.b, c = q.c - q.b; float t = Nearest(a, c, p), s = 1f - t; var on = s * s * a + t * t * c; var v = s * s * q.va + 2f * s * t * q.vb + t * t * q.vc; var off = p - on; float e = off.magnitude - v.z; if (pass == 0) { first = Mathf.Min(first, e); continue; }
                    float k = Mathf.Exp(-(e - first) / 1.5f); if (k < 0.004f) continue; found++; var way = 2f * (t * c - s * a); float speed = Mathf.Max(way.magnitude, 0.01f); var d = way / speed; var turn = 2f * (a + c); float curve = (way.x * turn.y - way.y * turn.x) / (speed * speed * speed);       // above 0: to the left
                    k *= Mathf.Max(0.01f, SiteRules.Smooth(0f, 0.6f, 1f - curve * (d.x * off.y - d.y * off.x)));      // beyond the middle of a sharp bend the nearest place jumps from one end of it to the other
                    float b = Mathf.Clamp01(Mathf.Abs(curve) * v.z * 5f), left = (d.x * off.y - d.y * off.x) / Mathf.Max(v.z, 1f); var dv = 2f * (s * (q.vb - q.va) + t * (q.vc - q.vb));
                    all += k; flow += k * d; level += k * v.x; deep += k * v.y; half += k * v.z; steep += k * Mathf.Max(0f, -dv.x / speed); bend += k * b; side += k * b * Mathf.Clamp(curve > 0f ? -left : left, -1f, 1f); along += k * v.w; edge += k * e;
                }
            }
        if (found == 0 || first > Reach) return o; o.near = true; o.edge = Mathf.Min(first, edge / all); o.level = level / all; o.deep = deep / all; o.half = half / all; o.steep = steep / all; o.bend = bend / all; o.side = side / all; o.along = along / all; o.flow = flow.sqrMagnitude > 1e-6f ? flow.normalized : Vector2.right; return o;
    }
    // Where the bow s2 a + t2 c (its bend at 0) comes nearest
    static float Nearest(Vector2 a, Vector2 c, Vector2 p)
    {
        float best = 0f, least = 1e30f; for (int i = 0; i <= 8; i++) { float t = i / 8f, s = 1f - t; float d = (s * s * a + t * t * c - p).sqrMagnitude; if (d < least) { least = d; best = t; } }
        for (int k = 0; k < 4; k++) { float t = best, s = 1f - t; Vector2 q = s * s * a + t * t * c - p, w = 2f * (t * c - s * a), r = 2f * (a + c); float g = Vector2.Dot(q, w), h = w.sqrMagnitude + Vector2.Dot(q, r); if (h <= 1e-4f) break; best = Mathf.Clamp01(t - g / h); } return best;
    }

    // How deep the water is at a place of the river, m. Deepest off the middle, towards the outer bank of a bend; deep pools and shallow gravel take turns down the river
    public static float Depth(in Place r)
    {
        if (!r.near || r.edge >= 0f) return 0f; float u = Mathf.Clamp01(-r.edge / r.half), pools = 1f + 0.55f * TerrainNoise.Fbm(r.along, 0.5f, 2, 31u) * 1.6f; float shape = 1f - (1f - u) * (1f - u); shape = Mathf.Lerp(shape, Mathf.Sqrt(shape), Mathf.Clamp01(0.5f + 0.5f * r.side)); return r.deep * Mathf.Clamp(pools, 0.35f, 1.8f) * shape * (1f + 0.55f * r.side);
    }
    // The land with the river in it: its bed, a steep outer bank, a gravel bank inside a bend, and no water that stands over the land beside it
    public static float Ground(in Place r, float land)
    {
        if (!r.near) return land; if (r.edge <= 0f) return r.level - Depth(r); float a = r.edge, up = Mathf.Lerp(0.10f, 0.9f, Mathf.Clamp01(0.45f + 0.75f * r.side)), high = r.level + a * up + 0.012f * a * a, low = r.level + Mathf.Min(0.35f, 0.3f * a) - 0.10f * Mathf.Max(0f, a - 5f); low = Mathf.Lerp(land, low, SiteRules.Smooth(-1f, 0.1f, land));       // at its mouth a river throws up no banks in the sea
        return Mathf.Clamp(land, Mathf.Min(low, high), high);
    }
}
