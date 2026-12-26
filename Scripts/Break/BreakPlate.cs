using System.Collections.Generic;
using UnityEngine;

// A flat or long part: wall, slab, beam, post, board, pane; or a sheet bent round (pot, bowl, plate). Its cells are cut from its x-y side and go right through its thickness.
public sealed partial class BreakPlate : BreakPart
{
    readonly List<Vector2> _v = new List<Vector2>(); readonly List<bool> _rim = new List<bool>();                 // corners; on the outside?
    sealed class Poly { public int cell; public List<int> loop = new List<int>(); public Vector2 lo, hi, mid; public float area; }
    readonly List<Poly> _polys = new List<Poly>(); struct Edge { public int left, right, face; }                   // the polygons beside it, and which of `faces` it is part of
    readonly Dictionary<long, Edge> _edges = new Dictionary<long, Edge>(); float _dx, _dy, _rough; readonly Vector2[] _profile; readonly float[] _along; readonly float _round; readonly BreakPartDef _def; readonly List<Vector3> _fine = new List<Vector3>();      // _fine: x, y and radius of places where it was cut finer round a blow
    static long Key(int a, int b) => a < b ? (long)a << 32 | (uint)b : (long)b << 32 | (uint)a;

    // sites: cell middles from elsewhere (sherds round a blow); cut: ready cells; else a pattern the material likes.
    public BreakPlate(BreakPartDef d, List<Vector2> sites = null, List<List<Vector2>> cut = null)
    {
        Begin(d); _def = d; Vector3 size = d.size;
        if (d.profile != null)
        {
            _profile = d.profile; _along = new float[_profile.Length]; float r = 0f; for (int i = 0; i < _profile.Length; i++) { r = Mathf.Max(r, _profile[i].x); if (i > 0) _along[i] = _along[i - 1] + (_profile[i] - _profile[i - 1]).magnitude; } _round = 2f * Mathf.PI * r; size = new Vector3(_round, _along[_along.Length - 1], size.z);
            float h = 0f; foreach (var p in _profile) h = Mathf.Max(h, p.y); reach = Mathf.Sqrt(r * r + 0.25f * h * h);
        }
        else reach = 0.5f * size.magnitude;
        half = 0.5f * size; float area = size.x * size.y; bool wood = stuff.Grain, sheet = !wood && stuff.tough < 100f && (_profile != null || size.z < 0.03f && stuff.pull > 1f); whole = (sheet || _profile != null) && sites == null && cut == null;
        float s = Mathf.Max(stuff.cell, 0.03f), sy = wood ? s / 1.6f : s; int nx = whole ? 1 : Mathf.Max(2, Mathf.RoundToInt(size.x / s)), ny = whole ? 1 : Mathf.Max(1, Mathf.RoundToInt(size.y / sy)); while (nx * ny > 420) { if (nx > ny) nx--; else ny--; } _dx = size.x / nx; _dy = size.y / ny;
        if (sites != null || cut != null) _dx = _dy = Mathf.Sqrt(area / (sites != null ? sites.Count : cut.Count)); needs = 25f * durable * stuff.pull * area * size.z;      // about what a small hard thing must bring to start a crack in a thin sheet
        _rough = wood ? Mathf.Min(0.3f * _dx, 0.6f * Mathf.Min(size.y, size.z) + 0.02f) : Mathf.Min(0.008f + 0.045f * stuff.crumble, 0.12f * Mathf.Min(_dx, _dy), 0.5f * size.z);
        var raw = new List<List<Vector2>>();
        if (cut != null) raw.AddRange(cut); else if (sites != null) Voronoi(sites, 1f, 1e9f, raw);
        else if (whole) { if (_profile == null) raw.Add(Box(-half.x, half.x, -half.y, half.y)); else for (int i = 0; i < 4; i++) raw.Add(Box(-half.x + 0.25f * i * size.x, -half.x + 0.25f * (i + 1) * size.x, -half.y, half.y)); }
        else if (d.courses) for (int j = 0; j < ny; j++) for (int i = -1; i < nx; i++) { float x = -half.x + (i + (j % 2 == 0 ? 1f : 0.5f)) * _dx, a = Mathf.Max(x, -half.x), b = Mathf.Min(x + _dx, half.x), y = -half.y + j * _dy; if (b - a > 0.01f) raw.Add(Box(a, b, y, y + _dy)); }
        else
        {
            var p = new List<Vector2>(); float jit = ny == 1 ? 0.3f : wood ? 0.3f : 0.5f; for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++) { int k = j * nx + i; float u = i + 0.5f + (ny > 1 ? (j % 2 == 0 ? 0.25f : -0.25f) : 0f) + jit * (Rnd(k, 1) - 0.5f), w = j + 0.5f + (ny > 1 ? jit * (Rnd(k, 2) - 0.5f) : 0f); p.Add(new Vector2(-half.x + u * _dx, -half.y + w * _dy)); }
            Voronoi(p, _dx / _dy, 3.2f * _dx, raw);
        }
        foreach (var h in d.holes) { var next = new List<List<Vector2>>(); foreach (var q in raw) Without(q, h, next); raw = next; }
        Join(raw, whole ? 1e9f : (cut != null ? 0.0005f : 0.3f) * _dx * _dy); Middles(d.load);
    }
    float Rnd(int k, int m) => BreakMath.Hash(k + 1009 * (int)seed, m);

    // ---- bent round ------------------------------------------------------------------------------------------------------------

    // From the flat sheet to the pot. y runs along the profile from the middle of the foot, z outwards.
    Vector3 Map(Vector3 p)
    {
        if (_profile == null) return p; Bend(p, out var at, out _); return at;
    }
    // dir: out of the sheet there, towards z.
    void Bend(Vector3 p, out Vector3 at, out Vector3 dir)
    {
        float a = 2f * Mathf.PI * p.x / _round, s = Mathf.Clamp(p.y + half.y, 0f, 2f * half.y); int i = 0; while (i < _along.Length - 2 && s > _along[i + 1]) i++; float l = Mathf.Max(_along[i + 1] - _along[i], 1e-6f), t = (s - _along[i]) / l; Vector2 q = Vector2.Lerp(_profile[i], _profile[i + 1], t);
        if (_way == null) { var w = new Vector2[_profile.Length + 1]; for (int k = 0; k < w.Length; k++) w[k] = Out2(k - 1); float h = 0f; foreach (var o in _profile) h = Mathf.Max(h, o.y); _low = 0.5f * h; _way = w; }
        Vector2 n0 = _way[i], n1 = _way[i + 1], n2 = _way[Mathf.Min(i + 2, _way.Length - 1)], n = t < 0.5f ? Vector2.Lerp(n0 + n1, 2f * n1, 2f * t) : Vector2.Lerp(2f * n1, n1 + n2, 2f * t - 1f); n = n.normalized; q += n * p.z; float r = Mathf.Max(q.x, 0f), c = Mathf.Cos(a), e = Mathf.Sin(a); at = new Vector3(r * c, q.y - _low, -r * e); if (p.z < 0f) n = -n; dir = new Vector3(n.x * c, n.y, -n.x * e);
    }
    Vector2[] _way; float _low;
    Vector2 Out2(int i) { i = Mathf.Clamp(i, 0, _profile.Length - 2); Vector2 d = (_profile[i + 1] - _profile[i]).normalized; return new Vector2(d.y, -d.x); }
    float Low { get { float h = 0f; foreach (var p in _profile) h = Mathf.Max(h, p.y); return 0.5f * h; } }      // the part's middle is half way up
    // Back again: the nearest place on the sheet.
    Vector2 Unmap(Vector3 p)
    {
        if (_profile == null) return p; var q = new Vector2(Mathf.Sqrt(p.x * p.x + p.z * p.z), p.y + Low); float best = float.MaxValue, y = 0f; for (int i = 0; i < _profile.Length - 1; i++) { Vector2 e = _profile[i + 1] - _profile[i]; float t = Mathf.Clamp01(Vector2.Dot(q - _profile[i], e) / Mathf.Max(e.sqrMagnitude, 1e-9f)), d = (_profile[i] + t * e - q).sqrMagnitude; if (d < best) { best = d; y = _along[i] + t * e.magnitude; } }
        return new Vector2(Mathf.Atan2(-p.z, p.x) / (2f * Mathf.PI) * _round, y - half.y);
    }
    // A corner as this polygon sees it: round the pot x starts again.
    Vector2 V(Poly q, int i) { var p = _v[i]; if (_profile != null) { if (p.x - q.mid.x > 0.5f * _round) p.x -= _round; else if (p.x - q.mid.x < -0.5f * _round) p.x += _round; } return p; }

    // ---- cutting -----------------------------------------------------------------------------------------------------------------

    static List<Vector2> Box(float x0, float x1, float y0, float y1) => new List<Vector2> { new Vector2(x0, y0), new Vector2(x1, y0), new Vector2(x1, y1), new Vector2(x0, y1) };
    static List<Vector2> Clip(List<Vector2> p, Vector2 n, float d)
    {
        var o = new List<Vector2>(p.Count + 1); for (int i = 0; i < p.Count; i++) { Vector2 a = p[i], b = p[(i + 1) % p.Count]; float da = Vector2.Dot(n, a) - d, db = Vector2.Dot(n, b) - d; if (da <= 0f) o.Add(a); if (da < 0f && db > 0f || da > 0f && db < 0f) o.Add(a + (b - a) * (da / (da - db))); } return o;
    }
    static float Area(List<Vector2> p) { float s = 0f; for (int i = 1; i < p.Count - 1; i++) { Vector2 a = p[i] - p[0], b = p[i + 1] - p[0]; s += a.x * b.y - a.y * b.x; } return 0.5f * s; }
    // Nearer to its own site than to any other. tall: y counts this much more, so cells of wood are long.
    void Voronoi(List<Vector2> p, float tall, float near, List<List<Vector2>> to)
    {
        int turns = _profile != null ? 1 : 0;
        for (int i = 0; i < p.Count; i++)
        {
            var q = turns > 0 ? Box(p[i].x - 0.49f * _round, p[i].x + 0.49f * _round, -half.y, half.y) : Box(-half.x, half.x, -half.y, half.y);
            for (int j = 0; j < p.Count && q.Count > 2; j++) for (int g = -turns; g <= turns; g++) { if (j == i) continue; Vector2 o = p[j] + new Vector2(g * _round, 0f), e = o - p[i]; var n = new Vector2(e.x, e.y * tall * tall); float dd = e.x * e.x + e.y * e.y * tall * tall; if (dd > near * near || dd < 1e-10f) continue; q = Clip(q, n, Vector2.Dot(n, 0.5f * (p[i] + o))); if (q.Count < 3) break; }
            if (q.Count > 2) to.Add(q);
        }
    }
    static void Without(List<Vector2> q, Rect h, List<List<Vector2>> to)
    {
        void Put(List<Vector2> r) { if (r.Count > 2 && Area(r) > 1e-6f) to.Add(r); }
        Put(Clip(q, Vector2.right, h.xMin)); Put(Clip(q, Vector2.left, -h.xMax)); var m = Clip(Clip(q, Vector2.left, -h.xMin), Vector2.right, h.xMax); if (m.Count < 3) return; Put(Clip(m, Vector2.up, h.yMin)); Put(Clip(m, Vector2.down, -h.yMax));
    }

    // Common corners, corners on the edges of neighbours, slivers given to a neighbour, then the faces between cells.
    // ids: which cell each belongs to; from: the cells those were cut out of (slivers stay in the family). Then the numbers are kept.
    void Join(List<List<Vector2>> raw, float least, List<int> ids = null, List<int> from = null)
    {
        const float close = 0.0008f, cell = 0.002f; var grid = new Dictionary<long, int>();
        int Corner(Vector2 p)
        {
            if (_profile != null) { p.x = Mathf.Repeat(p.x + half.x, _round) - half.x; if (half.x - p.x < close) p.x -= _round; }
            int x = Mathf.FloorToInt(p.x / cell), y = Mathf.FloorToInt(p.y / cell); for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++) if (grid.TryGetValue((long)(x + i) << 32 | (uint)(y + j), out int o) && (_v[o] - p).sqrMagnitude < close * close) return o;
            _v.Add(p); grid[(long)x << 32 | (uint)y] = _v.Count - 1; return _v.Count - 1;
        }
        for (int w = 0; w < raw.Count; w++) { var r = raw[w]; var q = new Poly { cell = ids != null ? ids[w] : 0 }; foreach (var p in r) q.mid += p / r.Count; foreach (var p in r) { int i = Corner(p); if (q.loop.Count == 0 || q.loop[q.loop.Count - 1] != i && q.loop[0] != i) q.loop.Add(i); } if (q.loop.Count > 2) _polys.Add(q); }
        if (ids == null) for (int k = 0; k < _polys.Count; k++) _polys[k].cell = k; int cells = from != null ? from.Count : _polys.Count;
        var on = new List<(float, int)>(); foreach (var q in _polys)
        {
            var full = new List<int>(); for (int i = 0; i < q.loop.Count; i++)
            {
                int a = q.loop[i], b = q.loop[(i + 1) % q.loop.Count]; Vector2 p = V(q, a), e = V(q, b) - p; float l = e.magnitude; e /= l; full.Add(a); on.Clear();
                float x0 = Mathf.Min(p.x, p.x + e.x * l) - close, x1 = Mathf.Max(p.x, p.x + e.x * l) + close, y0 = Mathf.Min(p.y, p.y + e.y * l) - close, y1 = Mathf.Max(p.y, p.y + e.y * l) + close;
                for (int k = 0; k < _v.Count; k++) { if (_profile == null) { var c = _v[k]; if (c.x < x0 || c.x > x1 || c.y < y0 || c.y > y1) continue; } if (k == a || k == b) continue; Vector2 w = V(q, k) - p; float t = Vector2.Dot(w, e); if (t > 0f && t < l && Mathf.Abs(w.x * e.y - w.y * e.x) < close) on.Add((t, k)); }
                on.Sort((x, y) => x.Item1.CompareTo(y.Item1)); foreach (var o in on) if (!full.Contains(o.Item2) && !q.loop.Contains(o.Item2)) full.Add(o.Item2);
            }
            q.loop = full; Vector2 z = V(q, full[0]), sum = default; q.lo = q.hi = z; float A = 0f; for (int i = 0; i < full.Count; i++) { Vector2 a = V(q, full[i]), b = V(q, full[(i + 1) % full.Count]); q.lo = Vector2.Min(q.lo, a); q.hi = Vector2.Max(q.hi, a); a -= z; b -= z; float c = 0.5f * (a.x * b.y - a.y * b.x); A += c; sum += c * (a + b) / 3f; } q.area = A; if (A > 1e-9f) q.mid = z + sum / A;
        }
        for (int k = 0; k < _polys.Count; k++) { var l = _polys[k].loop; for (int i = 0; i < l.Count; i++) { long key = Key(l[i], l[(i + 1) % l.Count]); if (_edges.TryGetValue(key, out var e)) { e.right = k; _edges[key] = e; } else _edges[key] = new Edge { left = k, right = -1, face = -1 }; } }
        // slivers belong to the neighbour with the longest common edge
        var size = new float[cells]; foreach (var q in _polys) size[q.cell] += q.area; for (int pass = 0; pass < 3; pass++) for (int k = 0; k < _polys.Count; k++)
        {
            var q = _polys[k]; if (size[q.cell] >= least || from != null && !_new[from[q.cell]]) continue; int best = -1; float most = 0f; for (int i = 0; i < q.loop.Count; i++) { int a = q.loop[i], b = q.loop[(i + 1) % q.loop.Count]; var e = _edges[Key(a, b)]; int o = e.left == k ? e.right : e.left; if (o < 0 || _polys[o].cell == q.cell || from != null && from[_polys[o].cell] != from[q.cell]) continue; float l = (V(q, a) - V(q, b)).magnitude; if (l > most) { most = l; best = _polys[o].cell; } }
            if (best < 0) continue; int was = q.cell; foreach (var o in _polys) if (o.cell == was) o.cell = best; size[best] += size[was]; size[was] = 0f;
        }
        if (from != null) { Apart(from); count = from.Count; }
        else { var number = new Dictionary<int, int>(); foreach (var q in _polys) { if (!number.TryGetValue(q.cell, out int c)) number[q.cell] = c = number.Count; q.cell = c; } count = number.Count; }
        for (int i = 0; i < _v.Count; i++) _rim.Add(false); foreach (var kv in _edges) if (kv.Value.right < 0) _rim[(int)(kv.Key >> 32)] = _rim[(int)(uint)kv.Key] = true;
    }

    // A cell that was cut in two by a hole becomes two cells.
    void Apart(List<int> from)
    {
        var seen = new bool[_polys.Count]; var had = new HashSet<int>(); var todo = new Stack<int>(); for (int s = 0; s < _polys.Count; s++)
        {
            if (seen[s] || !_new[from[_polys[s].cell]]) continue; int was = _polys[s].cell, now = was; if (!had.Add(was)) { now = from.Count; from.Add(from[was]); } seen[s] = true; todo.Push(s);
            while (todo.Count > 0) { int k = todo.Pop(); var l = _polys[k].loop; _polys[k].cell = now; for (int i = 0; i < l.Count; i++) { var e = _edges[Key(l[i], l[(i + 1) % l.Count])]; int o = e.left == k ? e.right : e.left; if (o >= 0 && !seen[o] && _polys[o].cell == was) { seen[o] = true; todo.Push(o); } } }
        }
    }

    // ---- finer round a blow ---------------------------------------------------------------------------------------------------------

    struct Raw { public List<Vector2> p; public int cell, site; }     // site -1: what is left of the old cell
    bool[] _new; BreakPlate _old;                                       // _new: old cells that were cut up
    BreakPlate(BreakPlate o, List<Raw> raw, bool[] cut, Vector3 fine, out int[] from)
    {
        name = o.name; material = o.material; stuff = o.stuff; seen = o.seen; durable = o.durable; laid = o.laid; at = o.at; turn = o.turn; seed = o.seed; half = o.half; reach = o.reach; needs = o.needs; _def = o._def; _dx = o._dx; _dy = o._dy; _rough = o._rough; _profile = o._profile; _along = o._along; _round = o._round; _fine.AddRange(o._fine); if (fine.z > 0f) _fine.Add(fine);
        _new = cut; _old = o; var area = new Dictionary<(int, int), float>(); foreach (var r in raw) { area.TryGetValue((r.cell, r.site), out float a); area[(r.cell, r.site)] = a + Area(r.p); } var keeps = new Dictionary<int, (float a, int site)>(); foreach (var kv in area) { float a = kv.Key.Item2 < 0 ? 1e9f : kv.Value; if (!keeps.TryGetValue(kv.Key.Item1, out var b) || a > b.a) keeps[kv.Key.Item1] = (a, kv.Key.Item2); }
        var made = new List<int>(o.count); for (int c = 0; c < o.count; c++) made.Add(c); var id = new Dictionary<(int, int), int>(); var ids = new List<int>(raw.Count); var ps = new List<List<Vector2>>(raw.Count); foreach (var r in raw) { var key = (r.cell, r.site); if (!id.TryGetValue(key, out int c)) { if (keeps[r.cell].site == r.site) c = r.cell; else { c = made.Count; made.Add(r.cell); } id[key] = c; } ids.Add(c); ps.Add(r.p); }
        Join(ps, 0.02f * fine.z * fine.z, ids, made); Middles(_def.load); from = made.ToArray(); _old = null;
    }
    List<Vector2> Loop(Poly q) { var p = new List<Vector2>(q.loop.Count); foreach (int i in q.loop) p.Add(V(q, i)); return p; }

    // The same part with small cells round a blow, smallest where it landed; wood is cut across the grain there. own: only these cells. from: the old cell of each new one; cut: which old ones changed. Null: nothing to do.
    public BreakPlate Refine(Vector3 blow, float r, bool[] own, out int[] from, out bool[] cut)
    {
        from = null; cut = new bool[count]; if (_profile != null || whole) return null; var hit = new Vector2(Mathf.Clamp(blow.x, -half.x, half.x), Mathf.Clamp(blow.y, -half.y, half.y)); var raw = new List<Raw>(); bool any = false; int salt = Mathf.RoundToInt(hit.x * 977f) * 31 + Mathf.RoundToInt(hit.y * 977f);
        if (stuff.Grain)
        {
            foreach (var kv in _edges) if (kv.Value.face >= 0) { Vector2 a = _v[(int)(kv.Key >> 32)], b = _v[(int)(uint)kv.Key]; if (Mathf.Abs(b.x - a.x) < 0.5f * Mathf.Abs(b.y - a.y) && Mathf.Abs(0.5f * (a.x + b.x) - hit.x) < 0.04f && Mathf.Min(a.y, b.y) - 0.01f < hit.y && Mathf.Max(a.y, b.y) + 0.01f > hit.y) return null; }      // it can part there already
            if (half.x - Mathf.Abs(hit.x) < 0.05f) return null; foreach (var q in _polys) { var p = Loop(q); if (!own[q.cell] || q.lo.x > hit.x - 0.01f || q.hi.x < hit.x + 0.01f) { raw.Add(new Raw { p = p, cell = q.cell, site = -1 }); continue; } any = cut[q.cell] = true; raw.Add(new Raw { p = Clip(p, Vector2.right, hit.x), cell = q.cell, site = 0 }); raw.Add(new Raw { p = Clip(p, Vector2.left, -hit.x), cell = q.cell, site = 1 }); }
            // the other polygons of those cells are on one side
            for (int i = 0; i < raw.Count; i++) { var w = raw[i]; if (w.site >= 0 || !cut[w.cell]) continue; float x = 0f; foreach (var p in w.p) x += p.x / w.p.Count; w.site = x < hit.x ? 0 : 1; raw[i] = w; } return any ? new BreakPlate(this, raw, cut, new Vector3(hit.x, hit.y, 0.12f), out from) : null;
        }
        // a rough ring, and in it one small cell under the blow, six round it, ten outside
        const int N = 9; float turn0 = 6.2832f * Rnd(salt, 31); var n = new Vector2[N]; var d = new float[N]; for (int i = 0; i < N; i++) { float a = turn0 + (i + 0.5f * Rnd(salt + i, 32)) * 6.2832f / N; n[i] = new Vector2(Mathf.Cos(a), Mathf.Sin(a)); d[i] = Vector2.Dot(n[i], hit) + r * (0.95f + 0.4f * Rnd(salt + i, 33)); }
        var s = new List<Vector2> { hit + 0.05f * r * new Vector2(Rnd(salt, 34) - 0.5f, Rnd(salt, 35) - 0.5f) }; for (int i = 0; i < 16; i++) { bool inner = i < 6; float a = turn0 + (i + 0.7f * Rnd(salt + i, 36)) * 6.2832f / (inner ? 6 : 10), l = r * (inner ? 0.36f + 0.12f * Rnd(salt + i, 37) : 0.85f + 0.3f * Rnd(salt + i, 37)); s.Add(hit + l * new Vector2(Mathf.Cos(a), Mathf.Sin(a))); }
        foreach (var q in _polys)
        {
            var p = Loop(q); if (!own[q.cell] || q.lo.x > hit.x + 1.4f * r || q.hi.x < hit.x - 1.4f * r || q.lo.y > hit.y + 1.4f * r || q.hi.y < hit.y - 1.4f * r) { raw.Add(new Raw { p = p, cell = q.cell, site = -1 }); continue; }
            var inside = p; int first = raw.Count; for (int i = 0; i < N && inside.Count > 2; i++) { var o = Clip(inside, -n[i], -d[i]); if (o.Count > 2 && Area(o) > 1e-6f) raw.Add(new Raw { p = o, cell = q.cell, site = -1 }); inside = Clip(inside, n[i], d[i]); }
            if (inside.Count < 3 || Area(inside) < 1e-6f) { raw.RemoveRange(first, raw.Count - first); raw.Add(new Raw { p = p, cell = q.cell, site = -1 }); continue; } any = cut[q.cell] = true;
            for (int i = 0; i < s.Count; i++) { var c = inside; for (int j = 0; j < s.Count && c.Count > 2; j++) if (j != i) { Vector2 e = s[j] - s[i]; c = Clip(c, e, Vector2.Dot(e, 0.5f * (s[i] + s[j]))); } if (c.Count > 2 && Area(c) > 1e-6f) raw.Add(new Raw { p = c, cell = q.cell, site = i }); }
        }
        return any ? new BreakPlate(this, raw, cut, new Vector3(hit.x, hit.y, r), out from) : null;
    }
    // One loose cell goes to n smaller ones, the smallest at the blow.
    public BreakPlate Crush(int cell, Vector3 blow, int n)
    {
        if (_profile != null || whole) return null; var hit = new Vector2(blow.x, blow.y); Vector2 lo = Vector2.one * 1e9f, hi = -lo; float A = 0f; foreach (var q in _polys) if (q.cell == cell) { lo = Vector2.Min(lo, q.lo); hi = Vector2.Max(hi, q.hi); A += q.area; } if (!(A > 0f)) return null; hit = Vector2.Max(lo, Vector2.Min(hi, hit)); int salt = Mathf.RoundToInt((hit.x + 3f * hit.y) * 977f) + 7 * cell; float far = 0.6f * (hi - lo).magnitude, turn0 = 6.2832f * Rnd(salt, 41);
        var s = new List<Vector2>(); for (int i = 0; i < n; i++) { float a = turn0 + i * 2.39996f + 0.6f * Rnd(salt + i, 42), l = far * (i == 0 ? 0.05f : 0.2f + 0.6f * i / n); s.Add(hit + l * new Vector2(Mathf.Cos(a), Mathf.Sin(a))); } var raw = new List<Raw>(); var cut = new bool[count]; cut[cell] = true;
        foreach (var q in _polys) { var p = Loop(q); if (q.cell != cell) continue; for (int i = 0; i < n; i++) { var c = p; for (int j = 0; j < n && c.Count > 2; j++) if (j != i) { Vector2 e = s[j] - s[i]; c = Clip(c, e, Vector2.Dot(e, 0.5f * (s[i] + s[j]))); } if (c.Count > 2 && Area(c) > 1e-6f) raw.Add(new Raw { p = c, cell = cell, site = i }); } }
        return raw.Count > 1 ? new BreakPlate(this, raw, cut, new Vector3(hit.x, hit.y, 0.4f * Mathf.Sqrt(A)), out _) : null;
    }

    void Middles(float load)
    {
        mid = new Vector3[count]; vol = new float[count]; mass = new float[count]; float t = 2f * half.z;
        foreach (var q in _polys) { Vector3 m = Map(q.mid); float a = q.area * t; if (_profile != null) a *= Mathf.Sqrt(m.x * m.x + m.z * m.z) * 2f * Mathf.PI / _round; vol[q.cell] += a; mid[q.cell] += m * a; }
        if (whole && _profile != null) { vol[0] = 0f; mid[0] = default; for (int i = 0; i < _profile.Length - 1; i++) { float a = Mathf.PI * (_profile[i].x + _profile[i + 1].x) * (_along[i + 1] - _along[i]) * t; vol[0] += a; mid[0] += new Vector3(0f, 0.5f * (_profile[i].y + _profile[i + 1].y) - Low, 0f) * a; } }
        for (int c = 0; c < count; c++) { vol[c] = Mathf.Max(vol[c], 1e-9f); mid[c] = Out(mid[c] / vol[c]); mass[c] = vol[c] * (stuff.density + load / t); } if (_profile != null) return;      // a bent sheet breaks at one blow: no faces needed
        var sum = new Dictionary<long, int>(); int kept = 0; if (_old != null) { foreach (var o in _old.faces) { var g = o; if (g.area > 0f && !_new[g.a] && !_new[g.b]) sum[(long)g.a << 32 | (uint)g.b] = faces.Count; else g.area = 0f; faces.Add(g); } kept = faces.Count; }
        var keys = new List<long>(_edges.Keys); var parts = new List<List<(Vector2 a, Vector2 b)>>(); for (int f = 0; f < kept; f++) parts.Add(new List<(Vector2, Vector2)>());
        foreach (long key in keys)
        {
            var e = _edges[key]; if (e.right < 0) continue; int p = _polys[e.left].cell, q = _polys[e.right].cell; if (p == q) continue; int lo = Mathf.Min(p, q), hi = Mathf.Max(p, q); long pair = (long)lo << 32 | (uint)hi; if (!sum.TryGetValue(pair, out int f)) { sum[pair] = f = faces.Count; faces.Add(new BreakFace { a = lo, b = hi }); parts.Add(new List<(Vector2, Vector2)>()); }
            e.face = f; _edges[key] = e; parts[f].Add((_v[(int)(key >> 32)], _v[(int)(uint)key]));
        }
        for (int f = 0; f < faces.Count; f++)
        {
            if (parts[f].Count == 0) continue; var g = faces[f]; float l = 0f; Vector2 m = default, way = default, ab = In(mid[g.b]) - In(mid[g.a]); foreach (var (a, b) in parts[f]) { float k = (b - a).magnitude; l += k; m += 0.5f * k * (a + b); var n = new Vector2(b.y - a.y, a.x - b.x); way += Vector2.Dot(n, ab) < 0f ? -n : n; } m /= l; way = way.sqrMagnitude > 1e-12f ? way.normalized : ab.normalized;
            var along = new Vector2(-way.y, way.x); float i2 = 0f; foreach (var (a, b) in parts[f]) { float k = (b - a).magnitude, s = Vector2.Dot(0.5f * (a + b) - m, along), h = Vector2.Dot(b - a, along); i2 += k * (s * s + h * h / 12f); }
            g.at = Out(m); g.n = turn * (Vector3)way; g.u = turn * (Vector3)along; g.v = Vector3.Cross(g.n, g.u); g.area = l * t; g.iu = l * t * t * t / 12f; g.iv = Mathf.Max(i2, 1e-9f) * t; g.cu = 0.5f * t; g.cv = Mathf.Sqrt(3f * Mathf.Max(i2, 1e-9f) / l); faces[f] = g;
        }
    }

    // ---- asking ------------------------------------------------------------------------------------------------------------------

    public override int CellAt(Vector3 p)
    {
        Vector2 q; const float e = 0.0015f; if (_profile != null) { q = Unmap(p); if ((Map(q) - p).magnitude > half.z + 0.004f) return -1; }
        else { if (Mathf.Abs(p.x) > half.x + 0.002f || Mathf.Abs(p.y) > half.y + 0.002f || Mathf.Abs(p.z) > half.z + 0.002f) return -1; q = new Vector2(Mathf.Clamp(p.x, -half.x, half.x), Mathf.Clamp(p.y, -half.y, half.y)); }
        if (whole && _profile != null) return 0;
        foreach (var o in _polys) { if (q.x < o.lo.x - e || q.y < o.lo.y - e || q.x > o.hi.x + e || q.y > o.hi.y + e) continue; bool ok = false; for (int i = 0; i < o.loop.Count; i++) { Vector2 a = V(o, o.loop[i]), b = V(o, o.loop[(i + 1) % o.loop.Count]), d = b - a; if (a.y > q.y != b.y > q.y && q.x < a.x + d.x * (q.y - a.y) / d.y) ok = !ok; if ((a + d * Mathf.Clamp01(Vector2.Dot(q - a, d) / Mathf.Max(d.sqrMagnitude, 1e-12f)) - q).sqrMagnitude < e * e) { ok = true; break; } } if (ok) return o.cell; }
        return -1;
    }
    public override void Surface(float step, List<Skin> to)
    {
        if (_profile != null)
        {
            int na = 24, ns = Mathf.Max(2, Mathf.RoundToInt(2f * half.y / 0.02f)); for (int j = 0; j < ns; j++) for (int i = 0; i < na; i++) { var q = new Vector3(-half.x + (i + 0.5f) * _round / na, -half.y + (j + 0.5f) * 2f * half.y / ns, half.z); Vector3 a = Map(q), m = Map(new Vector3(q.x, q.y, 0f)); float r = Mathf.Sqrt(a.x * a.x + a.z * a.z); to.Add(new Skin { p = a, n = (a - m).normalized, area = 2f * Mathf.PI * r / na * 2f * half.y / ns, cell = 0 }); } return;
        }
        int nx = Mathf.Max(1, Mathf.RoundToInt(2f * half.x / step)), ny = Mathf.Max(1, Mathf.RoundToInt(2f * half.y / step)), nz = Mathf.Max(1, Mathf.RoundToInt(2f * half.z / step)); float dx = 2f * half.x / nx, dy = 2f * half.y / ny, dz = 2f * half.z / nz;
        for (int j = 0; j < ny; j++) for (int i = 0; i < nx; i++) { var p = new Vector3(-half.x + (i + 0.5f) * dx, -half.y + (j + 0.5f) * dy, 0f); int c = CellAt(p); if (c < 0) continue; for (int s = -1; s <= 1; s += 2) { p.z = s * half.z; to.Add(new Skin { p = p, n = new Vector3(0f, 0f, s), area = dx * dy, cell = c }); } }
        foreach (var kv in _edges)
        {
            if (kv.Value.right >= 0) continue; var q = _polys[kv.Value.left]; Vector2 a = _v[(int)(kv.Key >> 32)], b = _v[(int)(uint)kv.Key], n = new Vector2(b.y - a.y, a.x - b.x); float l = n.magnitude; n /= l; if (Vector2.Dot(n, a - q.mid) < 0f) n = -n; int k = Mathf.Max(1, Mathf.RoundToInt(l / step));
            for (int i = 0; i < k; i++) for (int z = 0; z < nz; z++) { Vector2 m = Vector2.Lerp(a, b, (i + 0.5f) / k); to.Add(new Skin { p = new Vector3(m.x, m.y, -half.z + (z + 0.5f) * dz), n = n, area = l / k * dz, cell = q.cell }); }
        }
    }

    // How many pieces comes from the energy: a share of it goes into new cracks, and the toughness says how long they get.
    public override List<BreakPart> Shatter(Vector3 own, Vector3 way, float energy)
    {
        float t = 2f * half.z, S = 0f; for (int c = 0; c < count; c++) S += vol[c] / t; float crack = 0.12f * energy / Mathf.Max(stuff.tough * durable, 0.5f) / t, n0 = crack * crack / (4f * S); int n = Mathf.Clamp(Mathf.RoundToInt(8f + 0.7f * n0), 8, 34);
        Vector2 hit = Unmap(own); hit.y = Mathf.Clamp(hit.y, -half.y, half.y); if (_profile == null) hit.x = Mathf.Clamp(hit.x, -half.x, half.x); return new List<BreakPart> { Ready(hit, n) ?? Sherds(hit, n) };
    }
    // hit: on the flat sheet; n: about how many.
    BreakPlate Sherds(Vector2 hit, int n)
    {
        float far = _profile != null ? 0.5f * Mathf.Min(_round, 4f * half.y) : new Vector2(half.x + Mathf.Abs(hit.x), half.y + Mathf.Abs(hit.y)).magnitude; int salt = Mathf.RoundToInt(hit.x * 977f) * 31 + Mathf.RoundToInt(hit.y * 977f);
        BreakPlate Of(List<Vector2> p, List<List<Vector2>> c) => new BreakPlate(_def, p, c) { at = at, turn = turn, stuff = stuff, material = material, durable = durable, seed = seed }; if (_profile == null && stuff.tough < 15f) return Of(null, Star(hit, n, salt));
        // the smallest sherds where it was struck
        var sites = new List<Vector2>(); for (int k = 0, tries = 0; k < n && tries < 40 * n; tries++)
        {
            float a = tries * 2.39996f + 6.2832f * Rnd(salt + tries, 11), r = far * Mathf.Pow((k + 0.5f * Rnd(salt + tries, 12)) / n, 1.15f); if (k == 0) r = 0.02f * far;
            var p = hit + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r; if (_profile != null) p.x = Mathf.Repeat(p.x + half.x, _round) - half.x; if (Mathf.Abs(p.x) > half.x || Mathf.Abs(p.y) > half.y) { if (tries < 20 * n) { if (tries % 3 == 2) k++; continue; } p = new Vector2((2f * Rnd(salt + tries, 13) - 1f) * half.x, (2f * Rnd(salt + tries, 14) - 1f) * half.y); }
            if (k > 0 && k < 6) { r = far * (0.09f + 0.05f * Rnd(salt + tries, 12)); p = hit + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * r; if (_profile != null) p.x = Mathf.Repeat(p.x + half.x, _round) - half.x; if (Mathf.Abs(p.y) > half.y || Mathf.Abs(p.x) > half.x) { k++; continue; } }      // small ones round the blow
            bool free = true; foreach (var q in sites) free &= (q - p).sqrMagnitude > 1e-4f; if (!free) continue; sites.Add(p); k++;
        }
        while (sites.Count < 3) sites.Add(new Vector2((2f * Rnd(salt + sites.Count, 15) - 1f) * half.x, (2f * Rnd(salt + sites.Count, 16) - 1f) * half.y)); return Of(sites, null);
    }
    // Glass: cracks run straight out from the blow to the edge; short points break off at the middle, some long shards split lengthwise or across.
    List<List<Vector2>> Star(Vector2 hit, int n, int salt)
    {
        int m = Mathf.Clamp(8 + n / 3, 9, 18); var a = new float[m + 1]; float turn0 = 6.2832f * Rnd(salt, 21), size = Mathf.Min(half.x, half.y); for (int i = 0; i < m; i++) a[i] = turn0 + (i + 0.75f * (Rnd(salt + i, 22) - 0.5f)) * 6.2832f / m; a[m] = a[0] + 6.2832f; var to = new List<List<Vector2>>();
        // not quite in the corner or on the edge, else the first shard would have no width
        hit = new Vector2(Mathf.Clamp(hit.x, -half.x + 0.004f, half.x - 0.004f), Mathf.Clamp(hit.y, -half.y + 0.004f, half.y - 0.004f)); for (int i = 0; i < m; i++)
        {
            Vector2 u = Way(a[i]), v = Way(a[i + 1]), w = Way(0.5f * (a[i] + a[i + 1])); var p = Clip(Clip(Box(-half.x, half.x, -half.y, half.y), new Vector2(u.y, -u.x), hit.x * u.y - hit.y * u.x), new Vector2(-v.y, v.x), hit.y * v.x - hit.x * v.y); if (p.Count < 3) continue; float far = 0f; foreach (var q in p) far = Mathf.Max(far, Vector2.Dot(q - hit, w));
            float r = Mathf.Min((0.10f + 0.16f * Rnd(salt + i, 23)) * size, 0.4f * far); Vector2 c = Way(0.5f * (a[i] + a[i + 1]) + 0.9f * (Rnd(salt + i, 24) - 0.5f)); Take(Clip(p, c, Vector2.Dot(c, hit + r * w))); p = Clip(p, -c, -Vector2.Dot(c, hit + r * w)); if (p.Count < 3) continue; float k = Rnd(salt + i, 25);
            if (k < 0.45f) { float t = far * (0.5f + 0.3f * Rnd(salt + i, 26)); c = Way(0.5f * (a[i] + a[i + 1]) + 1.5f * (Rnd(salt + i, 27) - 0.5f)); Take(Clip(p, c, Vector2.Dot(c, hit + t * w))); p = Clip(p, -c, -Vector2.Dot(c, hit + t * w)); }
            else if (k < 0.8f) { Vector2 e = Way(Mathf.Lerp(a[i], a[i + 1], 0.3f + 0.4f * Rnd(salt + i, 26))), g = hit + 0.8f * r * w; Vector2 o = new Vector2(-e.y, e.x); Take(Clip(p, o, Vector2.Dot(o, g))); p = Clip(p, -o, -Vector2.Dot(o, g)); } Take(p);
        }
        return to; void Take(List<Vector2> q) { if (q.Count > 2 && Area(q) > 1e-6f) to.Add(q); } static Vector2 Way(float x) => new Vector2(Mathf.Cos(x), Mathf.Sin(x));
    }

    // ---- shapes ------------------------------------------------------------------------------------------------------------------

    // The broken face is the straight one pushed about by noise that depends only on the place: both sides fit together, and every piece is closed.
    Vector3 Rough(Vector3 p)
    {
        int k = (int)seed; if (_profile != null) { float w = _rough * BreakMath.Noise(new Vector3(Mathf.Repeat(p.x + half.x, _round), p.y, 0f) * 60f, k); return new Vector3(p.x + 0.7f * w, p.y - 0.7f * w, p.z); }
        if (stuff.Grain)
        {   // splinters: far along the grain, hardly across it
            float f = 1f / Mathf.Max(0.35f * Mathf.Min(2f * half.y, 2f * half.z), 0.02f), s = 0.5f * BreakMath.Noise(new Vector3(p.x * 1.5f, p.y * f, p.z * f), k) + 0.75f * BreakMath.Noise(new Vector3(p.x * 1.5f, p.y * 47f, p.z * 47f), k + 1); p.y += 0.004f * BreakMath.Noise(p * 9f, k + 2); p.x += _rough * s; return p;
        }
        float g = 0.16f / Mathf.Max(_rough, 0.004f), y = _rough; foreach (var o in _fine) y = Mathf.Min(y, 0.10f * o.z + 0.35f * Mathf.Max(0f, new Vector2(p.x - o.x, p.y - o.y).magnitude - o.z)); Vector3 a = p * g, b = p * (2.7f * g); p.x += y * (BreakMath.Noise(a, k) + 0.4f * BreakMath.Noise(b, k + 3)); p.y += y * (BreakMath.Noise(a, k + 1) + 0.4f * BreakMath.Noise(b, k + 4)); return p;
    }

    public override void Look(bool[] own, float[] worn, float[] load, bool smooth, BreakLook to)
    {
        if (_of != null) { LookReady(own, to); return; } bool wood = stuff.Grain, bent = _profile != null, plain = smooth || _rough <= 0f; float step = bent ? 0.02f : wood ? 0.022f : Mathf.Max(0.05f, 2f * _rough); int nt = plain || bent ? 1 : Mathf.Clamp(Mathf.CeilToInt(2f * half.z / step), 1, wood ? 6 : 4); var wear = new List<float>(); List<Vector2> low = new List<Vector2>(), high = new List<Vector2>(); float hz = half.z;
        if (bent && whole) { Lathe(to); return; }
        // always from the lower corner of the edge to the higher one, so that both sides cut it alike
        Vector3 At(Poly q, int a, int b, int s, int n, float z) { Vector2 x = s == 0 ? V(q, a) : s == n ? V(q, b) : Vector2.Lerp(V(q, a), V(q, b), (float)s / n); var p = new Vector3(x.x, x.y, z); return plain || s == 0 && _rim[a] || s == n && _rim[b] ? p : Rough(p); }
        for (int k = 0; k < _polys.Count; k++)
        {
            var q = _polys[k]; if (!own[q.cell]) continue; low.Clear(); high.Clear(); wear.Clear(); int m = q.loop.Count; to.load = load != null ? (byte)(255f * Mathf.Clamp01(load[q.cell])) : (byte)0;
            for (int i = 0; i < m; i++)
            {
                int a = q.loop[i], b = q.loop[(i + 1) % m]; var e = _edges[Key(a, b)]; int o = e.left == k ? e.right : e.left; bool rim = o < 0, open = rim || !own[_polys[o].cell]; float w = !open && e.face >= 0 && worn != null ? worn[e.face] : 0f, l = (V(q, a) - V(q, b)).magnitude; bool up = a < b; int lo = up ? a : b, hi = up ? b : a;
                int ne = bent ? Mathf.Clamp(Mathf.CeilToInt(l / step), 1, 60) : rim || !open || plain ? 1 : Mathf.Clamp(Mathf.CeilToInt(l / step), 1, 8);
                for (int s = 0; s < ne; s++)
                {
                    int s0 = up ? s : ne - s, s1 = up ? s + 1 : ne - s - 1; Vector3 P(int x, float z) => rim && x > 0 && x < ne ? Straight(q, lo, hi, (float)x / ne, z) : At(q, lo, hi, x, ne, z); low.Add(P(s0, -hz)); high.Add(P(s0, hz)); wear.Add(w); if (!open) continue; float fresh = rim ? 0f : 1f;
                    for (int t = 0; t < nt; t++) { float z0 = t == 0 ? -hz : -hz + 2f * hz * t / nt, z1 = t == nt - 1 ? hz : -hz + 2f * hz * (t + 1) / nt; Vector3 p00 = Map(P(s0, z0)), p10 = Map(P(s1, z0)), p01 = Map(P(s0, z1)), p11 = Map(P(s1, z1)); if (((s0 + s1 >> 1) + t & 1) == 0) { to.Flat(p00, p10, p11, fresh); to.Flat(p00, p11, p01, fresh); } else { to.Flat(p00, p10, p01, fresh); to.Flat(p10, p11, p01, fresh); } }
                }
            }
            if (bent) { Bowl(low, -hz, to); Bowl(high, hz, to); } else { Cap(low, wear, -hz, to); Cap(high, wear, hz, to); }
        }
    }
    Vector3 Straight(Poly q, int a, int b, float s, float z) { var p = Vector2.Lerp(V(q, a), V(q, b), s); return new Vector3(p.x, p.y, z); }

    // A pot that is still whole: turned on the wheel.
    void Lathe(BreakLook to)
    {
        var ys = new List<float>(); for (int i = 0; i < _along.Length; i++) { ys.Add(_along[i]); if (i == _along.Length - 1) break; int k = Mathf.CeilToInt((_along[i + 1] - _along[i]) / 0.02f); for (int j = 1; j < k; j++) ys.Add(Mathf.Lerp(_along[i], _along[i + 1], (float)j / k)); }
        const int na = 48; int n = ys.Count; for (int s = -1; s <= 1; s += 2) { int f = to.at.Count; for (int j = 0; j < n; j++) for (int i = 0; i <= na; i++) { var q = new Vector3((i % na) * _round / na - half.x, ys[j] - half.y, s * half.z); Vector3 a = Map(q), b = Map(new Vector3(q.x, q.y, -q.z)); to.Point(a, (a - b).normalized, 0f, 0f); } for (int j = 0; j < n - 1; j++) for (int i = 0; i < na; i++) { int a = f + j * (na + 1) + i, b = a + 1, c = b + na + 1, d = a + na + 1; if (s < 0) { int x = b; b = d; d = x; } if (j > 0 || ys[0] > 0f && _profile[0].x > 0f) { to.tri.Add(a); to.tri.Add(b); to.tri.Add(c); to.tri.Add(a); to.tri.Add(c); to.tri.Add(d); } else { to.tri.Add(a); if (s > 0) { to.tri.Add(c); to.tri.Add(d); } else { to.tri.Add(b); to.tri.Add(c); } } } }
        for (int i = 0; i < na; i++) { float x0 = i * _round / na - half.x, x1 = ((i + 1) % na) * _round / na - half.x; Vector3 a = Map(new Vector3(x0, half.y, -half.z)), b = Map(new Vector3(x1, half.y, -half.z)), c = Map(new Vector3(x1, half.y, half.z)), d = Map(new Vector3(x0, half.y, half.z)); to.Flat(b, a, d, 0f); to.Flat(b, d, c, 0f); }
    }

    // One side of a sherd: rings from its rim to its middle, so that it stays round.
    void Bowl(List<Vector2> r, float z, BreakLook to)
    {
        int n = r.Count, first = to.at.Count; Vector2 c = default; foreach (var p in r) c += p / n; float far = 0f; foreach (var p in r) far = Mathf.Max(far, (p - c).magnitude); int rings = Mathf.Clamp(Mathf.CeilToInt(far / 0.03f), 1, 6); bool up = z > 0f;
        for (int j = 0; j < rings; j++) foreach (var p in r) Put(Vector2.Lerp(p, c, (float)j / rings)); Put(c);
        for (int j = 0; j < rings; j++) for (int i = 0; i < n; i++) { int a = first + j * n + i, b = first + j * n + (i + 1) % n; if (j == rings - 1) { Tri(a, b, first + rings * n); continue; } Tri(a, b, b + n); Tri(a, b + n, a + n); }
        void Put(Vector2 p) { Bend(new Vector3(p.x, p.y, z), out var q, out var d); to.Point(q, d, 0f, 0f); }
        void Tri(int a, int b, int d) { if ((to.at[a] - to.at[b]).sqrMagnitude < 1e-12f || (to.at[b] - to.at[d]).sqrMagnitude < 1e-12f || (to.at[a] - to.at[d]).sqrMagnitude < 1e-12f) return; to.tri.Add(a); to.tri.Add(up ? b : d); to.tri.Add(up ? d : b); }
    }

    // One side of a cell: a fan round its middle, or ear by ear when splinters fold it.
    static void Cap(List<Vector2> r, List<float> wear, float z, BreakLook to)
    {
        int n = r.Count, i0 = to.at.Count; var dir = new Vector3(0f, 0f, z > 0f ? 1f : -1f); bool up = z > 0f; float A = 0f; Vector2 c = default; for (int i = 0; i < n; i++) { Vector2 a = r[i] - r[0], b = r[(i + 1) % n] - r[0]; float s = a.x * b.y - a.y * b.x; A += s; c += s * (a + b) / 3f; } c = r[0] + (Mathf.Abs(A) > 1e-10f ? c / A : default);
        bool star = true, dark = false; for (int i = 0; i < n; i++) { Vector2 a = r[i] - c, b = r[(i + 1) % n] - c; star &= a.x * b.y - a.y * b.x > 0f; dark |= wear[i] > 0f; }
        void Tri(int a, int b, int d) { to.tri.Add(a); to.tri.Add(up ? b : d); to.tri.Add(up ? d : b); }
        if (star && dark) { for (int i = 0; i < n; i++) { int k = to.at.Count, j = (i + 1) % n; to.Point(new Vector3(r[i].x, r[i].y, z), dir, 0f, wear[i]); to.Point(new Vector3(r[j].x, r[j].y, z), dir, 0f, wear[i]); to.Point(new Vector3(c.x, c.y, z), dir, 0f, 0f); Tri(k, k + 1, k + 2); } return; }
        for (int i = 0; i < n; i++) to.Point(new Vector3(r[i].x, r[i].y, z), dir, 0f, 0f); if (star) { to.Point(new Vector3(c.x, c.y, z), dir, 0f, 0f); for (int i = 0; i < n; i++) Tri(i0 + i, i0 + (i + 1) % n, i0 + n); return; }
        var left = new List<int>(n); for (int i = 0; i < n; i++) left.Add(i); while (left.Count > 3)
        {
            int best = 0; float most = float.MinValue; for (int i = 0; i < left.Count; i++)
            {
                Vector2 a = r[left[(i + left.Count - 1) % left.Count]], b = r[left[i]], d = r[left[(i + 1) % left.Count]]; float s = Side(a, b, d); if (s <= 0f) { if (s - 1f > most) { most = s - 1f; best = i; } continue; } bool clear = true;
                for (int j = 0; clear && j < left.Count; j++) { Vector2 p = r[left[j]]; if (p == a || p == b || p == d) continue; clear = !(Side(a, b, p) >= 0f && Side(b, d, p) >= 0f && Side(d, a, p) >= 0f); } float fit = clear ? s / ((a - d).sqrMagnitude + 1e-9f) : s - 0.5f; if (fit > most) { most = fit; best = i; }
            }
            Tri(i0 + left[(best + left.Count - 1) % left.Count], i0 + left[best], i0 + left[(best + 1) % left.Count]); left.RemoveAt(best);
        }
        Tri(i0 + left[0], i0 + left[1], i0 + left[2]);
    }
    static float Side(Vector2 a, Vector2 b, Vector2 p) => (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x);

    // Convex bodies round the cells: one if that is nearly the shape, else halves of it. kGap: m2 of air a body may cover at most, about a fist: what is open must be open for whatever is thrown through it.
    const float kGap = 0.012f;
    public override void Hulls(bool[] own, int most, List<BreakHull> to)
    { if (_of != null) { HullsReady(own, to); return; }
        if (_profile != null)
        {   // both sides of the rim and the middle say enough about a sherd
            var l = new List<Vector3>(); if (whole) { var k = new BreakLook(); Look(own, null, null, true, k); l = k.at; }
            else foreach (var q in _polys) { if (!own[q.cell]) continue; int n = q.loop.Count; for (int i = 0; i < n; i++) { Vector2 a = V(q, q.loop[i]), b = V(q, q.loop[(i + 1) % n]); int m = Mathf.Clamp(Mathf.CeilToInt((b - a).magnitude / 0.04f), 1, 12); for (int s = 0; s < m; s++) { var p = Vector2.Lerp(a, b, (float)s / m); Both(p); Both(0.5f * (p + q.mid)); } } Both(q.mid); }
            var h = new BreakHull(); if (l.Count > 3 && ItemHull.Build(l, h.at, h.tri, 0.04f)) to.Add(h); return; void Both(Vector2 p) { l.Add(Map(new Vector3(p.x, p.y, -half.z))); l.Add(Map(new Vector3(p.x, p.y, half.z))); }
        }
        var all = new List<int>(); _bit.Clear(); foreach (var q in _polys) if (own[q.cell]) { var l = new List<Vector2>(); foreach (int i in q.loop) l.Add(_v[i]); if (Area(l) < 0f) l.Reverse(); Bits(l, 3); } for (int k = 0; k < _bit.Count; k++) all.Add(k); if (all.Count == 0) return; var todo = new List<List<int>> { all }; var done = new List<List<int>>();
        // the places that must stay open: windows, doors, what has been knocked out. Bodies may lie over each other, but not over those.
        var open = new List<Vector2>(); var outer = Around(all); float each = 0f; if (Area(outer) - Sum(all) > Mathf.Min(0.12f * Sum(all), kGap)) { Vector2 a = outer[0], b = a; foreach (var p in outer) { a = Vector2.Min(a, p); b = Vector2.Max(b, p); } float s = Mathf.Clamp(Mathf.Sqrt((b.x - a.x) * (b.y - a.y) / 1200f), 0.002f, 0.09f); each = s * s; for (float y = a.y + 0.5f * s; y < b.y; y += s) for (float x = a.x + 0.5f * s; x < b.x; x += s) { var p = new Vector2(x, y); if (!Covers(outer, p)) continue; int c = CellAt(new Vector3(x, y, 0f)); if (c < 0 || !own[c]) open.Add(p); } }
        while (todo.Count > 0)
        {
            // the worst first, so that the few bodies there are go where they help most
            int w = 0; float worst = -1f; for (int i = 0; i < todo.Count; i++) { float gap = Shut(todo[i]); if (gap > worst) { worst = gap; w = i; } } var q = todo[w]; todo.RemoveAt(w); if (q.Count == 1 || worst < Mathf.Min(0.12f * Sum(q), kGap) || done.Count + todo.Count + 1 >= most) { done.Add(q); continue; }
            int cut = 1; float least = float.MaxValue; List<int> best = null; for (int side = 0; side < 2; side++) { var l = new List<int>(q); if (side == 0) l.Sort((a, b) => _bit[a].mid.x.CompareTo(_bit[b].mid.x)); else l.Sort((a, b) => _bit[a].mid.y.CompareTo(_bit[b].mid.y)); for (int c = 1; c < q.Count; c += Mathf.Max(1, q.Count / 9)) { List<int> a = l.GetRange(0, c), b = l.GetRange(c, q.Count - c); float s = Shut(a) + Shut(b) + 0.1f * (Waste(a) + Waste(b)); if (s < least) { least = s; cut = c; best = l; } } } todo.Add(best.GetRange(0, cut)); todo.Add(best.GetRange(cut, q.Count - cut));
        }
        float Shut(List<int> q) { if (open.Count == 0) return 0f; var h = Around(q); Vector2 a = h[0], b = a; foreach (var p in h) { a = Vector2.Min(a, p); b = Vector2.Max(b, p); } int n = 0; foreach (var p in open) if (p.x > a.x && p.x < b.x && p.y > a.y && p.y < b.y && Covers(h, p)) n++; return n * each; }
        static bool Covers(List<Vector2> h, Vector2 p) { for (int i = 0; i < h.Count; i++) if (Side(h[i], h[(i + 1) % h.Count], p) < 0f) return false; return true; }
        foreach (var q in done)
        {
            var h = Around(q); var c = Vector2.zero; foreach (var p in h) c += p; c /= h.Count; while (h.Count > 14) { int drop = 0; float s = float.MaxValue; for (int i = 0; i < h.Count; i++) { float a = Side(h[(i + h.Count - 1) % h.Count], h[i], h[(i + 1) % h.Count]); if (a < s) { s = a; drop = i; } } h.RemoveAt(drop); }
            var o = new BreakHull(); int n = h.Count; float z = half.z - Mathf.Min(0.002f, 0.1f * half.z); foreach (var p in h) { Vector2 e = c - p, x = p + e * Mathf.Min(0.02f, 0.004f / Mathf.Max(e.magnitude, 1e-4f)); o.at.Add(new Vector3(x.x, x.y, -z)); o.at.Add(new Vector3(x.x, x.y, z)); }
            for (int i = 0; i < n; i++) { int j = (i + 1) % n; Three(2 * i, 2 * j, 2 * j + 1); Three(2 * i, 2 * j + 1, 2 * i + 1); if (i > 0 && i < n - 1) { Three(0, 2 * i + 2, 2 * i); Three(1, 2 * i + 1, 2 * i + 3); } } to.Add(o);
            void Three(int a, int b, int d) { o.tri.Add(a); o.tri.Add(b); o.tri.Add(d); }
        }
    }
    float Sum(List<int> q) { float a = 0f; foreach (int k in q) a += _bit[k].area; return a; }
    // What the bodies are put together from: the cells; one that reaches round a corner of an opening is cut there. Only used within Hulls.
    [System.ThreadStatic] static List<(List<Vector2> at, Vector2 mid, float area)> s_bit; static List<(List<Vector2> at, Vector2 mid, float area)> _bit => s_bit ??= new List<(List<Vector2>, Vector2, float)>();      // sherds of one part are shaped on several threads
    void Bits(List<Vector2> p, int deep)
    {
        if (p.Count < 3) return; float area = Area(p); if (area < (deep < 3 ? Mathf.Min(2e-4f, 0.004f * half.x * half.y) : 1e-7f)) return; int worst = -1; float most = 1e-5f; if (deep > 0 && Area(Round(p)) - area > 0.25f * kGap) for (int i = 0; i < p.Count; i++) { float s = -Side(p[(i + p.Count - 1) % p.Count], p[i], p[(i + 1) % p.Count]); if (s > most) { most = s; worst = i; } }
        if (worst < 0) { Vector2 m = default; foreach (var q in p) m += q / p.Count; _bit.Add((p, m, area)); return; } Vector2 a = p[(worst + p.Count - 1) % p.Count], b = p[worst], e = (b - a).normalized, n = new Vector2(-e.y, e.x); float d = Vector2.Dot(n, b); Bits(Clip(p, n, d), deep - 1); Bits(Clip(p, -n, -d), deep - 1);
    }
    float Waste(List<int> q) => Area(Around(q)) - Sum(q);
    List<Vector2> Around(List<int> q)
    {
        var p = new List<Vector2>(); foreach (int k in q) p.AddRange(_bit[k].at); return Round(p);
    }
    static List<Vector2> Round(List<Vector2> of)
    {
        var p = new List<Vector2>(of); p.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y)); var h = new List<Vector2>();
        for (int side = 0; side < 2; side++) { int from = h.Count; for (int i = 0; i < p.Count; i++) { var x = p[side == 0 ? i : p.Count - 1 - i]; while (h.Count >= from + 2 && Side(h[h.Count - 2], h[h.Count - 1], x) <= 1e-9f) h.RemoveAt(h.Count - 1); h.Add(x); } h.RemoveAt(h.Count - 1); } return h;
    }
}
