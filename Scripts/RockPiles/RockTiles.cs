using System;
using System.Collections.Generic;
using UnityEngine;

// Piles of rocks that touch each other, without simulating them: Peytavie, Galin, Grosjean, Merillou, "Procedural Generation of Rock Piles using Aperiodic Tiling" (2009). ROCK_PILES.md.
// Space is filled with rocks, each the cell of a seed point; a shape says which of them are there. Plain maths, any thread, the same for the same seed
[Serializable]
public sealed class RockTileParams
{
    public uint seed = 1;
    [Tooltip("What rock it is: RockLook in RockShape.cs says what that means.")] public StoneForm kind = StoneForm.Fieldstone;
    [Tooltip("Metres: about the size of a rock, across, up and deep. Flat for walls.")] public Vector3 cell = new Vector3(0.34f, 0.16f, 0.30f);
    [Tooltip("Rocks in a cell, from and to. 1 to 6: big ones with gravel between.")] public Vector2Int perCell = new Vector2Int(1, 1);
    [Tooltip("How much bigger some are than others, from and to (the paper's g).")] public Vector2 weight = new Vector2(1f, 1.8f);
    [Range(1f, 5f), Tooltip("How long or flat a rock may be, each its own way (the paper's alpha, beta, gamma).")] public float stretch = 1.7f;
    [Range(0f, 1f), Tooltip("0 worn round as in a river .. 1 sharp as fresh from a cliff.")] public float sharp = 0.45f;
    [Range(0f, 0.3f), Tooltip("How much is worn off where they do not touch, share of a rock.")] public float gap = 0.07f;
    [Range(0f, 0.2f), Tooltip("Dents and bumps.")] public float rough = 0.05f;
    [Tooltip("Every other course lies half a rock further on, as a mason lays them. Off for loose piles.")] public bool courses = true;
    [Range(2, 4), Tooltip("Colours of the tiles' corners. More: longer until something repeats.")] public int colours = 3;
    [Tooltip("Cells across and deep after which all comes again, half as many up; a multiple of 6. 0: never.")] public int repeat;

    // A pile of one kind with proportions that suit it. size: metres, about the longest side of a stone
    public static RockTileParams Of(StoneForm kind, uint seed, float size) => kind switch
    {
        StoneForm.Fieldstone => new RockTileParams { seed = seed, kind = kind, cell = new Vector3(1f, 0.44f, 0.8f) * size, weight = new Vector2(1f, 2f), sharp = 0.7f, rough = 0.07f, gap = 0.05f, stretch = 1.8f },
        StoneForm.Slab => new RockTileParams { seed = seed, kind = kind, cell = new Vector3(1f, 0.25f, 0.75f) * size, weight = new Vector2(1f, 2f), sharp = 0.8f, rough = 0.05f, gap = 0.04f, stretch = 1.7f },
        StoneForm.Scree => new RockTileParams { seed = seed, kind = kind, cell = new Vector3(0.95f, 0.6f, 0.85f) * size, perCell = new Vector2Int(1, 4), weight = new Vector2(1f, 2.6f), sharp = 0.9f, rough = 0.06f, gap = 0.06f, stretch = 2.4f, courses = false },
        StoneForm.Cobble => new RockTileParams { seed = seed, kind = kind, cell = new Vector3(1f, 0.6f, 0.9f) * size, perCell = new Vector2Int(1, 3), weight = new Vector2(1f, 2.2f), sharp = 0.3f, rough = 0.04f, gap = 0.08f, stretch = 2f, courses = false },
        _ => new RockTileParams { seed = seed, kind = kind, cell = new Vector3(1f, 0.8f, 0.95f) * size, weight = new Vector2(1f, 2.6f), sharp = 0.5f, rough = 0.06f, gap = 0.07f, stretch = 1.9f, courses = false },
    };
}

public sealed class RockTiles
{
    public const int Period = 3;        // cells from one coloured corner to the next. Each cell then hangs on one corner, a rock on those round it: that is what lets rocks lie across the tiles' borders
    public struct Seed { public Vector3 at; public Vector3 x, y, z, k; public float g; public uint id; internal Vector3 m, n;        // m, n: its measure as a matrix, the diagonal and what is beside it (xy, xz, yz)
        internal Seed Ready() { float a = k.x / g, b = k.y / g, c = k.z / g; m = new Vector3(a * x.x * x.x + b * y.x * y.x + c * z.x * z.x, a * x.y * x.y + b * y.y * y.y + c * z.y * z.y, a * x.z * x.z + b * y.z * y.z + c * z.z * z.z); n = new Vector3(a * x.x * x.y + b * y.x * y.y + c * z.x * z.y, a * x.x * x.z + b * y.x * y.z + c * z.x * z.z, a * x.y * x.z + b * y.y * y.z + c * z.y * z.z); return this; } }        // in cells; the paper's p, frame, alpha beta gamma and g
    readonly RockTileParams _p; readonly Dictionary<(int, int, int, int), Seed[]> _seeds = new Dictionary<(int, int, int, int), Seed[]>();
    public RockTiles(RockTileParams p) { _p = p; }
    public RockTileParams Params => _p;

    static float U(uint h) => (h >> 8) * (1f / 16777216f);
    static uint H(uint a, uint b, uint c) => TerrainNoise.Hash(a, b, c);
    static int Mod(int a, int n) { a %= n; return a < 0 ? a + n : a; }
    int Colour(int x, int y, int z) { if (_p.repeat > 0) { int n = _p.repeat / Period; x = Mod(x, n); y = Mod(y, n / 2); z = Mod(z, n); } return Of(x, y, z, 0); }
    int Of(int x, int y, int z, int _) => (int)(H(unchecked((uint)x), unchecked((uint)y), H(unchecked((uint)z), _p.seed, 7u)) >> 4) % _p.colours;

    // The corner a cell hangs on, and where it lies from it, -1 .. 1
    static int Corner(int c, out int off) { int q = c >= 0 ? (c + 1) / Period : -((Period - 2 - c) / Period); off = c - q * Period; return q; }
    // Seeds of a cell, relative to the cell
    Seed[] Of(int cx, int cy, int cz)
    {
        int colour = Colour(Corner(cx, out int ox), Corner(cy, out int oy), Corner(cz, out int oz)); var key = (colour, ox, oy, oz); lock (_seeds) if (_seeds.TryGetValue(key, out var have)) return have;
        uint h = H((uint)(colour + 1), (uint)((ox + 1) * 9 + (oy + 1) * 3 + oz + 1), _p.seed * 131u); int n = _p.perCell.x + (int)(U(H(h, 1, 1)) * (Mathf.Max(_p.perCell.y, _p.perCell.x) - _p.perCell.x + 1)); n = Mathf.Max(1, n); var o = new Seed[n];
        for (int i = 0; i < n; i++)
        {
            uint s = H(h, (uint)i, 2u); var best = Vector3.zero; float most = -1f; for (uint t = 0; t < 8; t++)     // the one of eight that lies furthest from the others
            {
                var at = new Vector3(U(H(s, t, 3)), U(H(s, t, 4)), U(H(s, t, 5))); if (n == 1) at = Vector3.one * 0.5f + (at - Vector3.one * 0.5f) * 0.72f; float d = 9f; for (int q = 0; q < i; q++) d = Mathf.Min(d, (o[q].at - at).sqrMagnitude); if (i == 0) { best = at; break; } if (d > most) { most = d; best = at; }
            }
            float a = 6.2832f * U(H(s, 10, 6)), c = 2f * U(H(s, 11, 6)) - 1f, r = Mathf.Sqrt(1f - c * c), b = 6.2832f * U(H(s, 12, 6)); var x = new Vector3(r * Mathf.Cos(a), c, r * Mathf.Sin(a)); var y = Vector3.Cross(x, Mathf.Abs(x.y) < 0.9f ? Vector3.up : Vector3.right).normalized; var z = Vector3.Cross(x, y); var y2 = y * Mathf.Cos(b) + z * Mathf.Sin(b); z = Vector3.Cross(x, y2);
            o[i] = new Seed { at = best, x = x, y = y2, z = z, k = new Vector3(1f, Mathf.Lerp(1f, _p.stretch, U(H(s, 13, 6))), Mathf.Lerp(1f, _p.stretch, U(H(s, 14, 6)))), g = Mathf.Lerp(_p.weight.x, _p.weight.y, U(H(s, 15, 6))), id = s }.Ready();
        }
        lock (_seeds) _seeds[key] = o; return o;
    }
    // The paper's d: how far, as this seed measures it
    public static float Far(in Seed s, Vector3 p) { float x = p.x - s.at.x, y = p.y - s.at.y, z = p.z - s.at.z; return s.m.x * x * x + s.m.y * y * y + s.m.z * z * z + 2f * (s.n.x * x * y + s.n.y * x * z + s.n.z * y * z); }
    static Vector3 Lean(in Seed s, Vector3 d) => new Vector3(s.m.x * d.x + s.n.x * d.y + s.n.y * d.z, s.n.x * d.x + s.m.y * d.y + s.n.z * d.z, s.n.y * d.x + s.n.z * d.y + s.m.z * d.z);
    static float Dot(in Seed s, Vector3 a, Vector3 b) { var l = Lean(s, a); return l.x * b.x + l.y * b.y + l.z * b.z; }

    // All rocks of a cell with those round them. Rock i of the cell has its own seed first
    public List<Seed> Round(int cx, int cy, int cz, int i)
    {
        var o = new List<Seed>(32); var own = Of(cx, cy, cz); if (i >= own.Length) return o; var at = new Vector3(cx, cy, cz); var me = own[i]; me.at += at + Bond(cy); o.Add(me);
        for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) { var l = Of(cx + x, cy + y, cz + z); for (int q = 0; q < l.Length; q++) { if (x == 0 && y == 0 && z == 0 && q == i) continue; var s = l[q]; s.at += at + new Vector3(x, y, z) + Bond(cy + y); if (Meets(me, s, (s.at - me.at).normalized) < 1.5f) o.Add(s); } } return o;       // what lies further off never shapes it
    }
    Vector3 Bond(int cy) => _p.courses ? ((cy & 1) == 0 ? new Vector3(0.25f, 0f, -0.25f) : new Vector3(-0.25f, 0f, 0.25f)) : Vector3.zero;
    public int Rocks(int cx, int cy, int cz) => Of(cx, cy, cz).Length;

    // How far the rock reaches along a direction from its seed (in cells) until neighbour j is nearer; huge: never
    static float Meets(in Seed i, in Seed j, Vector3 u)
    {
        var q = i.at - j.at; float a = Dot(i, u, u), b = Dot(j, u, u), c = Dot(j, u, q), e = Dot(j, q, q), k = a - b;        // k t2 - 2 c t - e = 0
        if (Mathf.Abs(k) < 1e-6f) return c < -1e-6f ? -e / (2f * c) : 1e6f; float d = c * c + k * e; if (d < 0f) return 1e6f; d = Mathf.Sqrt(d); float t1 = (c - d) / k, t2 = (c + d) / k; if (t1 > t2) { float t = t1; t1 = t2; t2 = t; } return t1 > 1e-5f ? t1 : t2 > 1e-5f ? t2 : 1e6f;
    }

    public sealed class Rock { public Vector3 at; public Vector3[] points, normals; public int[] triangles; public uint id; public float reach; public StoneForm kind; public Vector4[] planes;        // planes: its flat sides, xyz . p < w; none for round kinds
        public Vector3 bedX = Vector3.right, bedY = Vector3.up;      // the way its grain and layers lie; textures follow it
        public void Smooth(int[] tr) { var o = normals; for (int t = 0; t < tr.Length; t += 3) { Vector3 x = points[tr[t]], y = points[tr[t + 1]], z = points[tr[t + 2]], m = Vector3.Cross(y - x, z - x); o[tr[t]] += m; o[tr[t + 1]] += m; o[tr[t + 2]] += m; } for (int v = 0; v < o.Length; v++) o[v] = o[v].normalized; }
        public void Turn(Func<Vector3, Vector3> f) { for (int v = 0; v < points.Length; v++) { points[v] = f(points[v]); normals[v] = f(normals[v]); } bedX = f(bedX); bedY = f(bedY); if (planes != null) for (int k = 0; k < planes.Length; k++) { var n = f(planes[k]); planes[k] = new Vector4(n.x, n.y, n.z, planes[k].w); } }
    }       // metres; points from 'at'

    // Where two seeds are as near on the line between them, and the way the border runs there: the same seen from both, so two stones with a flat side there meet and never cross
    static void Border(in Seed i, in Seed j, Vector3 size, float bed, out Vector3 at, out Vector3 n)
    {
        var d = j.at - i.at; float a = Mathf.Sqrt(Dot(i, d, d)), b = Mathf.Sqrt(Dot(j, d, d)); at = i.at + d * (b / Mathf.Max(a + b, 1e-6f)); n = Across(i, j, at, size); if (bed <= 0f) return;
        if (Mathf.Abs(n.y) > 0.72f) n = Vector3.Lerp(n, new Vector3(0f, Mathf.Sign(n.y), 0f), bed); else n.y *= 1f - bed; n = n.normalized;
    }
    static Vector3 Across(in Seed i, in Seed j, Vector3 p, Vector3 size) { var n = Lean(i, p - i.at) - Lean(j, p - j.at); return new Vector3(n.x / size.x, n.y / size.y, n.z / size.z).normalized; }      // away from i, in metres

    [ThreadStatic] static RockShape t_shape, t_layer; [ThreadStatic] static List<(float w, Vector3 n)> t_near;
    // The rock: flat sides where it meets its neighbours, more where it would reach into others, then pieces broken off. RockShape makes the mesh; round kinds are the same solid with its corners worn away
    public Rock Make(int cx, int cy, int cz, int i, int detail)
    {
        var look = RockLook.Of(_p.kind); var s = Round(cx, cy, cz, i); var me = s[0]; var c = _p.cell; var o = new Rock { at = Vector3.Scale(me.at, c), id = _p.repeat > 0 ? H(me.id, (uint)(Mod(cx, _p.repeat) * 73 + Mod(cy, _p.repeat / 2)), (uint)(Mod(cz, _p.repeat) * 151 + i)) : H(me.id, (uint)(cx * 73 + cy), (uint)(cz * 151 + i)), kind = _p.kind }; var b = t_shape ??= new RockShape(); b.Box(c * 1.4f); float small = Mathf.Min(c.x, Mathf.Min(c.y, c.z));
        var near = t_near ??= new List<(float w, Vector3 n)>(); near.Clear(); for (int j = 1; j < s.Count; j++) { Border(me, s[j], c, look.bed, out var at, out var n); float d = Far(me, at) * 0.999f; bool first = true; for (int q = 1; q < s.Count && first; q++) if (q != j && Far(s[q], at) < d) first = false; if (!first) continue; float w = Vector3.Dot(n, Vector3.Scale(at - me.at, c)); if (w > 0f) near.Add((w * (1f - 0.12f * _p.gap), n)); }
        near.Sort((a, d) => a.w.CompareTo(d.w)); b.snap = 0.05f * small; foreach (var q in near) if (b.Far(q.n) > q.w + 0.10f * small) b.Cut(q.n, q.w);
        for (int pass = 0; pass < 5; pass++)       // corners that still reach far into a neighbour are cut off too
        {
            float worst = 1.28f + look.slack; int who = -1; Vector3 corner = default; foreach (var f in b.faces) foreach (int k in f) { var p = me.at + new Vector3(b.v[k].x / c.x, b.v[k].y / c.y, b.v[k].z / c.z); float own = Far(me, p) / worst; for (int j = 1; j < s.Count; j++) { float d = Far(s[j], p); if (d < own) { worst *= own / Mathf.Max(d, 1e-6f); own = d; who = j; corner = p; } } } if (who < 0) break;
            var u = (corner - me.at).normalized; float full = (corner - me.at).magnitude, t = Mathf.Min(Meets(me, s[who], u), full); var m = me.at + u * (t + 0.15f * (full - t)); var n = Across(me, s[who], m, c); float w = Vector3.Dot(n, Vector3.Scale(m - me.at, c)); if (w < 0.3f * small) break; b.Cut(n, w);
        }
        // and corners that are still a little over a border are pressed back to it, of facetted kinds before the mesh is made: its sides stay whole
        Finish(b, look, o, me, detail, _p.sharp, _p.rough, p =>
        {
            for (int turn = 0; turn < 4; turn++)
            {
                var q = me.at + new Vector3(p.x / c.x, p.y / c.y, p.z / c.z); float own = Far(me, q), least = own; int who = 0; for (int j = 1; j < s.Count; j++) { float d = Far(s[j], q); if (d < least) { least = d; who = j; } } if (own <= (1.07f + look.slack) * least) return p;
                var u = q - me.at; float full = u.magnitude; p *= Mathf.Clamp((1.02f + 0.4f * look.slack) * Meets(me, s[who], u / full) / full, 0.1f, 0.99f);
            } return p;
        }); return o;
    }

    static readonly int[] kParts = { 0, 0, 2, 4 };
    internal static void Finish(RockShape b, RockLook look, Rock o, in Seed me, int detail, float sharp, float rough, Func<Vector3, Vector3> keep)
    {
        uint id = o.id; float mean = 0f; int n = 0; foreach (var f in b.faces) foreach (int k in f) { mean += b.v[k].magnitude; n++; } mean *= 0.72f / Mathf.Max(1, n); Vector3 X = me.x, Y = me.y, Z = me.z;
        if (look.bed > 0f) { float t = 6.2832f * U(H(id, 1, 50)); Y = new Vector3(0.10f * (U(H(id, 2, 50)) - 0.5f), 1f, 0.10f * (U(H(id, 3, 50)) - 0.5f)).normalized; X = Vector3.Cross(Y, new Vector3(Mathf.Cos(t), 0f, Mathf.Sin(t))).normalized; Z = Vector3.Cross(X, Y); } o.bedX = X; o.bedY = Y;
        for (uint k = 0; k < 2; k++) if (U(H(id, k, 53)) < look.ends) { Vector3 end = default; float all = 0f; int m = 0; foreach (var f in b.faces) foreach (int i in f) { var q = b.v[i]; q -= Y * Vector3.Dot(q, Y); float l = q.magnitude; all += l; m++; if (l > end.magnitude) end = q; } float far = end.magnitude; if (far > 1.25f * all / m) b.Cut((end / far + 0.25f * (U(H(id, k, 54)) - 0.5f) * Z).normalized, Mathf.Lerp(0.95f, 1.2f, U(H(id, k, 55))) * all / m, 1f); }
        int cuts = look.cutsFrom + (int)(U(H(id, 4, 50)) * (look.cutsTo - look.cutsFrom + 0.999f)); for (int k = 0; k < cuts; k++)
        {
            uint h = H(id, (uint)k, 51u); Vector3 way; if (U(H(h, 1, 1)) < look.joints) { float a = U(H(h, 2, 1)); way = (a < 0.33f ? X : a < 0.67f ? Y : Z) * (U(H(h, 3, 1)) < 0.5f ? 1f : -1f) + 0.55f * new Vector3(U(H(h, 4, 1)) - 0.5f, U(H(h, 5, 1)) - 0.5f, U(H(h, 6, 1)) - 0.5f) * 2f; }
            else { var f = b.faces[(int)(U(H(h, 2, 1)) * b.faces.Count) % b.faces.Count]; int e = (int)(U(H(h, 3, 1)) * f.Length) % f.Length; Vector3 p = b.v[f[e]], q = b.v[f[(e + 1) % f.Length]]; way = Vector3.Lerp(p, q, 0.5f * U(H(h, 4, 1))).normalized + 0.45f * new Vector3(U(H(h, 5, 1)) - 0.5f, U(H(h, 6, 1)) - 0.5f, U(H(h, 7, 1)) - 0.5f); if (look.layer > 0f) way.y *= 0.25f; }        // slabs break across their layers
            way = way.normalized; float deep = U(H(h, 8, 1)); deep = Mathf.Lerp(look.cutFrom, look.cutTo, deep * deep); b.Cut(way, b.Far(way) * (1f - deep), 1f);
        }
        if (!look.Round && keep != null) { for (int v = 0; v < b.v.Count; v++) b.v[v] = keep(b.v[v]); b.Turned(); }
        o.planes = b.planes.ToArray(); uint seed = id & 0xffff; float f1 = 1.1f / mean, dent = rough * 0.9f; Vector3 Bend(Vector3 p) { var q = p * f1; float a = TerrainNoise.Fbm(q.x + 0.7f * q.z, q.y - 0.6f * q.z, 2, seed), e = TerrainNoise.Fbm(q.z - 0.5f * q.y, q.x + 3f, 2, seed + 5u); p = p * (1f - dent * Mathf.Clamp(0.55f + 1.3f * a + 0.8f * e, 0f, 1.6f)); return look.Round && keep != null ? keep(p) : p; }
        if (look.Round || detail == 0)      // a ball of points, as far as the sides let them: worn round, or so far off that it does not matter
        {
            var ball = RockBall.Of(detail); int m = ball.points.Length; o.points = new Vector3[m]; o.normals = new Vector3[m]; o.triangles = ball.triangles; float power = look.Round ? Mathf.Lerp(look.powerFrom, look.powerTo, U(H(id, 5, 50))) * (0.6f + 0.8f * sharp) : 40f; var pl = o.planes; Vector3 sheet = new Vector3(U(H(id, 6, 50)) - 0.5f, U(H(id, 7, 50)) - 0.3f, U(H(id, 8, 50)) - 0.5f).normalized;
            var far = new float[m]; float touch = 1e9f; for (int v = 0; v < m; v++)
            {
                var u = ball.points[v]; float most = 1e-4f; foreach (var q in pl) most = Mathf.Max(most, (q.x * u.x + q.y * u.y + q.z * u.z) / q.w); float sum = 0f; foreach (var q in pl) { float a = (q.x * u.x + q.y * u.y + q.z * u.z) / (q.w * most); if (a > 0.1f) sum += Mathf.Pow(a, power); }
                far[v] = 1f / most; float r = far[v] * Mathf.Pow(sum, -1f / power); touch = Mathf.Min(touch, far[v] / r); o.points[v] = u * r;
            }
            float grow = touch * 1.04f; for (int v = 0; v < m; v++)      // so much worn that it still reaches its neighbours, a little flat where it does
            {
                var u = ball.points[v]; var p = u * Mathf.Min(far[v], o.points[v].magnitude * grow);
                if (look.flake > 0f) { float e = Vector3.Dot(u, sheet) - 0.35f + 0.55f * TerrainNoise.Fbm(p.x * f1 + 2f * u.y, p.z * f1 - u.y, 3, seed + 9u); p *= 1f - look.flake * Mathf.Clamp01(e * 14f + 0.5f); } o.points[v] = Bend(p);
            }
            if (!look.Round) o.planes = null; o.Smooth(ball.triangles); foreach (var p in o.points) o.reach = Mathf.Max(o.reach, p.magnitude); if (look.Round) o.planes = null; return;
        }
        float edge = look.edge * mean * Mathf.Lerp(1.9f, 0.7f, sharp) * (0.7f + 0.6f * U(H(id, 9, 50))), nick = look.nick * mean, dish = look.dish * mean; b.Clear(); int parts = kParts[detail]; bool ring = detail > 2; float low = -b.Far(-Y), high = b.Far(Y); int layers = look.layer > 0f && detail > 1 ? Mathf.Clamp(Mathf.RoundToInt((high - low) / look.layer * (0.75f + 0.5f * U(H(id, 10, 50)))), 1, 4) : 1;
        if (layers > 1 && detail == 2) parts = 1;        // sheets are many: plain edges, but for the nearest
        if (layers == 1) b.Mesh(parts, ring, edge, nick, dish, id, Bend);
        else        // a slab split into sheets: each a slice of the stone, drawn in a little to one side or the other
        {
            var l = t_layer ??= new RockShape(); l.snap = 0.004f; int whole = (int)(U(H(id, 11, 50)) * layers) % layers; float from = low; for (int k = 0; k < layers; k++)
            {
                uint h = H(id, (uint)k, 52u); float to = k == layers - 1 ? high : low + (high - low) * (k + 1 + 0.5f * (U(H(h, 1, 1)) - 0.5f)) / layers, less = k == whole ? 0f : 0.02f + 0.11f * U(H(h, 2, 1)); var aside = X * (U(H(h, 3, 1)) - 0.5f) + Z * (U(H(h, 4, 1)) - 0.5f);
                l.From(b); if (k > 0) l.Cut(-Y, -from ); if (k < layers - 1) l.Cut(Y, to); if (l.faces.Count > 3) { if (less > 0f) { for (int v = 0; v < l.v.Count; v++) { var p = l.v[v]; float y = Vector3.Dot(p, Y); var flat = p - Y * y; l.v[v] = Y * y + flat * (1f - less) + aside * (less * mean); } l.Turned(); } l.Clear(); l.Mesh(parts, ring, Mathf.Min(edge, 0.22f * (to - from)), nick, dish * 0.5f, h, Bend); b.Append(l); } from = to;
            }
        }
        o.points = b.points.ToArray(); o.normals = b.normals.ToArray(); o.triangles = b.triangles.ToArray(); foreach (var p in o.points) o.reach = Mathf.Max(o.reach, p.magnitude);
    }

    // The rocks of a shape. inside: metres to its surface, above 0 inside. share: how much of a rock has to be in it. skin: metres; what lies deeper is left out, nobody sees it
    public List<Rock> Fill(Func<Vector3, float> inside, Bounds box, int detail, float share = 0.6f, float skin = 1e9f)
    {
        var c = _p.cell; int x0 = Mathf.FloorToInt(box.min.x / c.x) - 1, y0 = Mathf.FloorToInt(box.min.y / c.y) - 1, z0 = Mathf.FloorToInt(box.min.z / c.z) - 1, x1 = Mathf.CeilToInt(box.max.x / c.x), y1 = Mathf.CeilToInt(box.max.y / c.y), z1 = Mathf.CeilToInt(box.max.z / c.z); float big = c.magnitude; var layers = new List<Rock>[y1 - y0 + 1]; int next = -1; Exception wrong = null;
        var t = new System.Threading.Thread[Mathf.Clamp(Environment.ProcessorCount / 2, 1, 4)]; for (int w = 0; w < t.Length; w++) { t[w] = new System.Threading.Thread(() =>
        {
            try
            {
                int l; while ((l = System.Threading.Interlocked.Increment(ref next)) < layers.Length)
                {
                    var o = layers[l] = new List<Rock>(); int y = y0 + l; for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++)
                    {
                        var mid = Vector3.Scale(new Vector3(x + 0.5f, y + 0.5f, z + 0.5f), c); float d = inside(mid); if (d < -1.2f * big || d > skin + big) continue;
                        var own = Of(x, y, z); for (int i = 0; i < own.Length; i++) { d = inside(Vector3.Scale(own[i].at + new Vector3(x, y, z) + Bond(y), c)); if (d < 0f && share > 0.45f || d > skin) continue; var rock = Make(x, y, z, i, detail); if (inside(rock.at) > skin) continue; if (Share(rock, inside) >= share) o.Add(rock); }
                    }
                }
            }
            catch (Exception e) { wrong = e; }
        }) { IsBackground = true, Name = "Rock pile" }; t[w].Start(); }
        foreach (var k in t) k.Join(); if (wrong != null) throw new Exception("rock pile: " + wrong.Message, wrong); var all = new List<Rock>(); foreach (var l in layers) all.AddRange(l); return all;
    }
    // Metres outside the nearest of these rocks, below 0 in one; only looks 'near' far. For laying small ones between big ones
    public static Func<Vector3, float> Outside(List<Rock> rocks, int detail, float near)
    {
        float cell = near; foreach (var r in rocks) cell = Mathf.Max(cell, r.reach + near); var at = new Dictionary<(int, int, int), List<Rock>>(); (int, int, int) K(Vector3 p) => (Mathf.FloorToInt(p.x / cell), Mathf.FloorToInt(p.y / cell), Mathf.FloorToInt(p.z / cell)); foreach (var r in rocks) { var k = K(r.at); if (!at.TryGetValue(k, out var l)) at[k] = l = new List<Rock>(); l.Add(r); }
        return p =>
        {
            float least = near; var (a, b, c) = K(p); for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) { if (!at.TryGetValue((a + x, b + y, c + z), out var l)) continue; foreach (var r in l) { var d = p - r.at; float m = d.magnitude; if (m > r.reach + least) continue; if (r.planes != null) { least = Mathf.Min(least, RockShape.Out(r.planes, d)); continue; } var u = d / Mathf.Max(m, 1e-4f); float best = -2f, reach = 0f; foreach (var q in r.points) { float len = q.magnitude, w = Vector3.Dot(q, u) / len; if (w > best) { best = w; reach = len; } } least = Mathf.Min(least, m - reach); } } return least;
        };
    }
    // One big flat stone, as lies over a door
    public static Rock Slab(Vector3 at, float turn, Vector3 half, uint id, int detail, StoneForm kind = StoneForm.Slab)
    {
        var look = RockLook.Of(kind); var b = t_shape ??= new RockShape(); b.Box(half); b.snap = 0.004f; for (uint k = 0; k < 4; k++) { var n = new Vector3((k & 1) == 0 ? 1f : -1f, 0.15f * (U(H(id, k, 60)) - 0.5f), 0f); if (k > 1) n = new Vector3(0f, n.y, n.x); n += 0.22f * new Vector3(U(H(id, k, 61)) - 0.5f, 0f, U(H(id, k, 62)) - 0.5f); n = n.normalized; b.Cut(n, b.Far(n) * 0.96f, 0.5f); }
        var r = new Rock { at = at, id = H(id, 5, 60), kind = kind }; Finish(b, look, r, new Seed { x = Vector3.right, y = Vector3.up, z = Vector3.forward }, Mathf.Max(1, detail), 0.6f, 0.03f, null);
        float a = turn * Mathf.Deg2Rad, c = Mathf.Cos(a), s = Mathf.Sin(a); r.Turn(p => new Vector3(p.x * c + p.z * s, p.y, -p.x * s + p.z * c)); return r;
    }
    // The paper's anchor points: the middle, and points half way and nearly all the way out
    static float Share(Rock r, Func<Vector3, float> inside)
    {
        int n = 1, hit = inside(r.at) > 0f ? 1 : 0; int step = Mathf.Max(1, r.points.Length / 14); for (int v = 0; v < r.points.Length; v += step) { n += 2; if (inside(r.at + 0.5f * r.points[v]) > 0f) hit++; if (inside(r.at + 0.92f * r.points[v]) > 0f) hit++; } return hit / (float)n;
    }
}

// Directions spread over a ball, and the triangles between them. detail 0: 12 points, 1: 42, 2: 162, 3: 642
public sealed class RockBall
{
    public Vector3[] points; public int[] triangles; static readonly RockBall[] s_all = new RockBall[5];
    public static RockBall Of(int detail) { lock (s_all) return s_all[detail] ??= Make(detail); }
    static RockBall Make(int detail)
    {
        float t = (1f + Mathf.Sqrt(5f)) / 2f; var p = new List<Vector3> { new Vector3(-1, t, 0), new Vector3(1, t, 0), new Vector3(-1, -t, 0), new Vector3(1, -t, 0), new Vector3(0, -1, t), new Vector3(0, 1, t), new Vector3(0, -1, -t), new Vector3(0, 1, -t), new Vector3(t, 0, -1), new Vector3(t, 0, 1), new Vector3(-t, 0, -1), new Vector3(-t, 0, 1) };
        for (int i = 0; i < p.Count; i++) p[i] = p[i].normalized; var f = new List<int> { 0, 11, 5, 0, 5, 1, 0, 1, 7, 0, 7, 10, 0, 10, 11, 1, 5, 9, 5, 11, 4, 11, 10, 2, 10, 7, 6, 7, 1, 8, 3, 9, 4, 3, 4, 2, 3, 2, 6, 3, 6, 8, 3, 8, 9, 4, 9, 5, 2, 4, 11, 6, 2, 10, 8, 6, 7, 9, 8, 1 };
        for (int d = 0; d < detail; d++) { var mid = new Dictionary<(int, int), int>(); int M(int a, int b) { var k = a < b ? (a, b) : (b, a); if (!mid.TryGetValue(k, out int m)) { m = p.Count; p.Add((p[a] + p[b]).normalized); mid[k] = m; } return m; } var g = new List<int>(f.Count * 4); for (int i = 0; i < f.Count; i += 3) { int a = f[i], b = f[i + 1], c = f[i + 2], x = M(a, b), y = M(b, c), z = M(c, a); g.AddRange(new[] { a, x, z, b, y, x, c, z, y, x, y, z }); } f = g; }
        var tr = f.ToArray(); for (int i = 0; i < tr.Length; i += 3) if (Vector3.Dot(Vector3.Cross(p[tr[i + 1]] - p[tr[i]], p[tr[i + 2]] - p[tr[i]]), p[tr[i]]) < 0f) { int a = tr[i + 1]; tr[i + 1] = tr[i + 2]; tr[i + 2] = a; } return new RockBall { points = p.ToArray(), triangles = tr };
    }
}
