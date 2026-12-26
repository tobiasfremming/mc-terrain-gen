using System;
using System.Collections.Generic;
using UnityEngine;

public enum StoneForm { Fieldstone, Slab, Scree, Cobble, Boulder }

// What makes a kind of rock that kind. Shares are of the stone's mean radius
public sealed class RockLook
{
    public int cutsFrom, cutsTo; public float cutFrom, cutTo;       // flat pieces broken off, and how deep
    public float joints;        // how much those follow the stone's own three joint directions, instead of taking off corners
    public float edge, nick, dish;      // width of the worn edges, how deep they are chipped, how hollow the broken faces are
    public float bed;           // 0 as the pile falls .. 1 lying in flat courses with upright ends
    public float slack;         // how far a stone's ends may go over the border between two seeds before they are cut: for laid stones, whose sides are straightened
    public float ends;          // how often a long thin end is broken off
    public float layer;         // metres: thickness of the layers it splits into, 0: none
    public float powerFrom, powerTo;    // round kinds: how full the corners are; 0: a kind with facets
    public float flake;         // round kinds: how thick the sheets are that have come off
    static readonly RockLook[] s_all =
    {
        new RockLook { cutsFrom = 2, cutsTo = 5, cutFrom = 0.07f, cutTo = 0.24f, joints = 0.35f, edge = 0.075f, nick = 0.16f, dish = 0.05f, bed = 0.45f, ends = 0.4f },
        new RockLook { cutsFrom = 1, cutsTo = 3, cutFrom = 0.06f, cutTo = 0.22f, joints = 0f, edge = 0.035f, nick = 0.16f, dish = 0.02f, bed = 0.8f, layer = 0.045f, slack = 0.3f, ends = 0.9f },
        new RockLook { cutsFrom = 4, cutsTo = 7, cutFrom = 0.08f, cutTo = 0.36f, joints = 0.7f, edge = 0.022f, nick = 0.10f, dish = 0.07f },
        new RockLook { cutsFrom = 0, cutsTo = 1, cutFrom = 0.05f, cutTo = 0.16f, joints = 0.5f, powerFrom = 2.2f, powerTo = 4.5f },
        new RockLook { cutsFrom = 1, cutsTo = 4, cutFrom = 0.10f, cutTo = 0.28f, joints = 0.7f, powerFrom = 5f, powerTo = 13f, flake = 0.045f },
    };
    public static RockLook Of(StoneForm k) => s_all[(int)k];
    public bool Round => powerFrom > 0f;
}

// A solid with flat sides, cut plane by plane, and the mesh of it: every side its own corners, so that sides are flat and edges crisp, with a narrow worn strip between them. One for each thread
public sealed class RockShape
{
    public readonly List<Vector3> v = new List<Vector3>(128); public readonly List<int[]> faces = new List<int[]>(32); public readonly List<Vector4> planes = new List<Vector4>(32); readonly List<float> _dish = new List<float>(32);      // plane: xyz . p < w
    readonly List<int> _loop = new List<int>(16); readonly List<int[]> _was = new List<int[]>(32); readonly List<Vector4> _wasPlanes = new List<Vector4>(32); readonly List<float> _wasDish = new List<float>(32); readonly List<(int a, int b)> _rim = new List<(int, int)>(32); readonly Dictionary<int, int> _on = new Dictionary<int, int>(32); readonly List<float> _side = new List<float>(128);
    static float U(uint a, uint b, uint c) => (TerrainNoise.Hash(a, b, c) >> 8) * (1f / 16777216f);
    static float D(Vector3 a, Vector3 b) => a.x * b.x + a.y * b.y + a.z * b.z;

    public List<Vector3> touch;      // laid stones: where it lies against its neighbours, the middle of each side; there it is not worn. null: a stone by itself
    public void Box(Vector3 h)
    {
        touch = null; v.Clear(); faces.Clear(); planes.Clear(); _dish.Clear(); for (int i = 0; i < 8; i++) v.Add(new Vector3((i & 1) == 0 ? -h.x : h.x, (i & 2) == 0 ? -h.y : h.y, (i & 4) == 0 ? -h.z : h.z));
        void F(int a, int b, int c, int d, Vector3 n, float w) { if (D(Vector3.Cross(v[b] - v[a], v[c] - v[a]), n) < 0f) (b, d) = (d, b); faces.Add(new[] { a, b, c, d }); planes.Add(new Vector4(n.x, n.y, n.z, w)); _dish.Add(0f); }
        F(0, 2, 6, 4, Vector3.left, h.x); F(1, 3, 7, 5, Vector3.right, h.x); F(0, 1, 5, 4, Vector3.down, h.y); F(2, 3, 7, 6, Vector3.up, h.y); F(0, 1, 3, 2, Vector3.back, h.z); F(4, 5, 7, 6, Vector3.forward, h.z);
    }
    public void From(RockShape o) { touch = o.touch; v.Clear(); v.AddRange(o.v); faces.Clear(); faces.AddRange(o.faces); planes.Clear(); planes.AddRange(o.planes); _dish.Clear(); _dish.AddRange(o._dish); }

    // How far the solid goes along n
    public float Far(Vector3 n) { float o = -1e9f; foreach (var f in faces) foreach (int i in f) o = Mathf.Max(o, D(n, v[i])); return o; }
    // Takes away what lies beyond the plane n . p = w. A corner within 'snap' metres of it counts as on it: no slivers
    public float snap;
    public void Cut(Vector3 n, float w, float dish = 0f)
    {
        _side.Clear(); bool any = false; for (int i = 0; i < v.Count; i++) { float s = D(n, v[i]) - w; _side.Add(Mathf.Abs(s) <= snap + 1e-7f ? 0f : s); } foreach (var f in faces) foreach (int i in f) any |= _side[i] > 0f; if (!any) return;
        _was.Clear(); _was.AddRange(faces); _wasPlanes.Clear(); _wasPlanes.AddRange(planes); _wasDish.Clear(); _wasDish.AddRange(_dish); _rim.Clear(); _on.Clear(); int kept = 0; for (int k = 0; k < faces.Count; k++)
        {
            var f = faces[k]; _loop.Clear(); int leave = -1, enter = -1; for (int i = 0; i < f.Length; i++)
            {
                int a = f[i], b = f[(i + 1) % f.Length]; float s = _side[a], t = _side[b]; if (s <= 0f) _loop.Add(a); if (s > 0f == t > 0f) continue; if (s == 0f) { leave = a; continue; } if (t == 0f) { enter = b; continue; }
                int key = a < b ? a * 4096 + b : b * 4096 + a; if (!_on.TryGetValue(key, out int m)) { m = v.Count; v.Add(Vector3.Lerp(v[a], v[b], s / (s - t))); _side.Add(0f); _on[key] = m; } _loop.Add(m); if (s <= 0f) leave = m; else enter = m;
            }
            if (leave >= 0 && enter >= 0 && leave != enter) _rim.Add((enter, leave)); if (_loop.Count < 3) continue; faces[kept] = leave < 0 ? f : _loop.ToArray(); planes[kept] = planes[k]; _dish[kept++] = _dish[k];
        }
        faces.RemoveRange(kept, faces.Count - kept); planes.RemoveRange(kept, planes.Count - kept); _dish.RemoveRange(kept, _dish.Count - kept); if (_rim.Count < 3) { Undo(); return; }
        _loop.Clear(); int at = _rim[0].a, first = at; do { _loop.Add(at); int to = -1; foreach (var r in _rim) if (r.a == at) { to = r.b; break; } at = to; } while (at >= 0 && at != first && _loop.Count < 64); if (at != first || _loop.Count != _rim.Count) { Undo(); return; }      // the new side, round the way the others go. Not one whole ring: rather no cut than a hole
        faces.Add(_loop.ToArray()); planes.Add(new Vector4(n.x, n.y, n.z, w)); _dish.Add(dish);
    }
    void Undo() { faces.Clear(); faces.AddRange(_was); planes.Clear(); planes.AddRange(_wasPlanes); _dish.Clear(); _dish.AddRange(_wasDish); }
    // Metres outside the nearest side, below 0 inside
    public static float Out(Vector4[] planes, Vector3 p) { float o = -1e9f; foreach (var q in planes) o = Mathf.Max(o, q.x * p.x + q.y * p.y + q.z * p.z - q.w); return o; }

    public readonly List<Vector3> points = new List<Vector3>(1024), normals = new List<Vector3>(1024); public readonly List<int> triangles = new List<int>(4096); int[][] _at = new int[64][]; readonly Dictionary<int, (int f, int k)> _twin = new Dictionary<int, (int, int)>(128);
    public void Append(RockShape o) { int f = points.Count; points.AddRange(o.points); normals.AddRange(o.normals); foreach (int t in o.triangles) triangles.Add(f + t); }
    public void Turned() { for (int k = 0; k < faces.Count; k++) { var f = faces[k]; var n = Vector3.zero; for (int i = 2; i < f.Length; i++) n += Vector3.Cross(v[f[i - 1]] - v[f[0]], v[f[i]] - v[f[0]]); n = n.normalized; Vector3 was = planes[k]; if (D(n, was) < 0f) n = -n; planes[k] = new Vector4(n.x, n.y, n.z, D(n, v[f[0]])); } }       // after its corners were moved
    public void Clear() { points.Clear(); normals.Clear(); triangles.Clear(); }
    void Tri(int a, int b, int c, bool shade)
    {
        triangles.Add(a); triangles.Add(b); triangles.Add(c); if (!shade) return; var m = Vector3.Cross(points[b] - points[a], points[c] - points[a]); normals[a] += m; normals[b] += m; normals[c] += m;
    }
    // From its own side only: that keeps the sides flat to the eye, and the strips between them take the turn. A side worn to nothing: its plane's
    void Shade(int from, Vector3 n) { for (int k = from; k < normals.Count; k++) normals[k] = normals[k].sqrMagnitude > 1e-20f ? (normals[k] * 1e5f).normalized : n; }

    // Adds the mesh. parts: pieces of an edge; 0: bare sides without worn edges. edge, nick, dish in metres. bend: what the whole stone's dents do to a point
    public void Mesh(int parts, bool ring, float edge, float nick, float dish, uint id, Func<Vector3, Vector3> bend)
    {
        if (parts == 0)
        {
            for (int q = 0; q < faces.Count; q++) { var f = faces[q]; int o = points.Count; foreach (int i in f) { points.Add(bend(v[i])); normals.Add(Vector3.zero); } for (int k = 2; k < f.Length; k++) Tri(o, o + k - 1, o + k, true); Shade(o, planes[q]); } return;
        }
        _twin.Clear(); if (_at.Length < faces.Count) _at = new int[faces.Count * 2][]; 
        for (int f = 0; f < faces.Count; f++) { var l = faces[f]; for (int k = 0; k < l.Length; k++) _twin[l[k] * 4096 + l[(k + 1) % l.Length]] = (f, k); }
        float Wide(int a, int b) { uint lo = (uint)Mathf.Min(a, b), hi = (uint)Mathf.Max(a, b); return edge * (0.55f + 1.1f * U(id, lo * 97u + hi, 31u)); }
        for (int f = 0; f < faces.Count; f++)
        {
            var l = faces[f]; int n = l.Length, o = points.Count; var at = _at[f] = new int[n * parts]; var mid = Vector3.zero; foreach (int i in l) mid += v[i]; mid /= n; Vector3 up = planes[f]; bool held = false; if (touch != null) foreach (var q in touch) if (Mathf.Abs(D(up, q) - planes[f].w) < 1e-4f) { bool on = true; foreach (var w in planes) on &= w.x * q.x + w.y * q.y + w.z * q.z < w.w + 1e-4f; if (on) { mid = q; held = true; break; } }
            for (int k = 0; k < n; k++)     // the corners, moved in from both edges
            {
                int ip = l[(k + n - 1) % n], i = l[k], iq = l[(k + 1) % n]; Vector3 c = v[i], d1 = v[ip] - c, d2 = v[iq] - c; float l1 = d1.magnitude, l2 = d2.magnitude; d1 /= Mathf.Max(l1, 1e-6f); d2 /= Mathf.Max(l2, 1e-6f); float s = Mathf.Max(0.3f, Vector3.Cross(d1, d2).magnitude);
                at[k * parts] = points.Count; points.Add(c + d1 * Mathf.Min(Wide(i, iq) / s, 0.36f * l1) + d2 * Mathf.Min(Wide(ip, i) / s, 0.36f * l2)); normals.Add(Vector3.zero);
            }
            for (int k = 0; k < n; k++)     // between them the edge is chipped, here more, there less
            {
                int a = l[k], b = l[(k + 1) % n]; Vector3 p = points[at[k * parts]], q = points[at[(k + 1) % n * parts]]; var to = Vector3.Cross(up, q - p).normalized; if (D(to, mid - p) < 0f) to = -to; float len = (q - p).magnitude, room = D(mid - p, to); uint lo = (uint)Mathf.Min(a, b), hi = (uint)Mathf.Max(a, b);
                for (int j = 1; j < parts; j++) { int same = a < b ? j : parts - j; float s = j / (float)parts, r = U(id + lo * 131u, hi, (uint)(same * 8 / parts)), c = Mathf.Min(nick * (0.12f * r + 1.1f * Mathf.Max(0f, r - 0.62f) * 2f * U(id + hi, lo, (uint)f)), Mathf.Min(0.35f * room, 0.3f * len)); at[k * parts + j] = points.Count; points.Add(Vector3.Lerp(p, q, s + 0.24f / parts * (U(id + lo, hi, 77u + (uint)(same * 8 / parts)) - 0.5f) * (a < b ? 1f : -1f)) + to * c); normals.Add(Vector3.zero); }
            }
            float deep = _dish[f] * dish, size = 0f; foreach (int i in l) size = Mathf.Max(size, (v[i] - mid).magnitude); deep = Mathf.Min(deep + dish * 0.35f * U(id, (uint)f, 41u), 0.14f * size); if (held) deep = 0f; int m = n * parts, inner = o; if (ring) { inner = points.Count; for (int k = 0; k < m; k++) { var p = Vector3.Lerp(mid, points[at[k]], 0.55f); points.Add(p - up * deep * (0.55f + 0.5f * U(id, (uint)(f * 64 + k * 8 / parts), 43u))); normals.Add(Vector3.zero); } }
            int centre = points.Count; points.Add(mid - up * deep); normals.Add(Vector3.zero); for (int k = o; k < points.Count; k++) points[k] = bend(points[k]);
            for (int k = 0; k < m; k++) { int q = (k + 1) % m; if (ring) { Tri(at[k], at[q], inner + q, true); Tri(at[k], inner + q, inner + k, true); Tri(inner + k, inner + q, centre, true); } else Tri(at[k], at[q], centre, true); } Shade(o, up);
        }
        for (int f = 0; f < faces.Count; f++)
        {
            var l = faces[f]; int n = l.Length; for (int k = 0; k < n; k++)
            {
                if (!_twin.TryGetValue(l[(k + 1) % n] * 4096 + l[k], out var t)) continue; int m = faces[t.f].Length * parts;
                if (f < t.f) for (int j = 0; j < parts; j++) { int a = _at[f][k * parts + j], b = _at[f][(k * parts + j + 1) % (n * parts)], c = _at[t.f][(t.k * parts + parts - j) % m], d = _at[t.f][t.k * parts + parts - j - 1]; Tri(b, a, c, false); Tri(b, c, d, false); }
                // the corner where this side is the lowest of those that meet
                int g = f, gk = k, i0 = l[k], fan0 = _at[f][k * parts], last = -1, turns = 0; bool mine = true; _loop.Clear(); do { _loop.Add(_at[g][gk * parts]); var h = faces[g]; if (!_twin.TryGetValue(h[(gk + 1) % h.Length] * 4096 + i0, out var u)) { mine = false; break; } g = u.f; gk = (u.k + 1) % faces[g].Length; if (g < f) mine = false; } while (mine && g != f && ++turns < 16);
                if (mine) for (int j = 1; j < _loop.Count; j++) { if (last >= 0) Tri(fan0, _loop[j], last, false); last = _loop[j]; }
            }
        }
    }
}
