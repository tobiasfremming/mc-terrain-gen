using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// The world's own mountains wherever its rock is dolomite: smooth green slopes, and along their ridges walls with towers, or grassy plateaus that lean with their edge in tiers, on short aprons of fallen rock. The same rock as Dolomites.cs.
// Worked out in squares when somebody asks, each from the world alone: any thread, the same in any order. Three sets of squares: fine for what is near, coarse for what is far, coarser still from some 12 km on.
public sealed class DolomiteMountains
{
    public readonly SiteModel sites; public readonly uint seed; readonly float[] _own; readonly int _w, _d; readonly float _cell; const int kKeep = 160;
    readonly ConcurrentDictionary<(int, int, int), Lazy<Square>> _all = new ConcurrentDictionary<(int, int, int), Lazy<Square>>(); int _clock, _tidy;
    // Where to see them from: the place, and what to look at
    public readonly List<Vector4> views = new List<Vector4>();

    // others, clear: circles (m of the map, z how wide) that they leave alone
    public DolomiteMountains(SiteModel s, IList<Vector3> clear, uint seed = 1)
    {
        sites = s; this.seed = seed; var w = s.world; _w = w.width; _d = w.depth; _cell = w.cell; var rock = new float[_w * _d]; _own = new float[_w * _d]; for (int j = 0, k = 0; j < _d; j++) for (int i = 0; i < _w; i++, k++) rock[k] = w.Layer(WorldData.Kind.Dolomite, (i + 0.5) * _cell, (j + 0.5) * _cell);
        // the whole of a mountain, not only where the hard rock was drawn on it
        int next = -1; const int reach = 14; void Go()
        {
            int j; while ((j = Interlocked.Increment(ref next)) < _d) for (int i = 0; i < _w; i++)
            {
                float near = rock[j * _w + i]; for (int b = -reach; b <= reach; b += 2) for (int a = -reach; a <= reach; a += 2) { int x = i + a, z = j + b, q = a * a + b * b; if (q > reach * reach || x < 0 || z < 0 || x >= _w || z >= _d) continue; float r = rock[z * _w + x]; if (r > near) near = Mathf.Max(near, r - 0.0003f * _cell * Mathf.Sqrt(q)); }
                if (near <= 0.12f) continue; double mx = (i + 0.5) * _cell, mz = (j + 0.5) * _cell; float m = Smooth((near - 0.12f) / 0.3f) * Smooth((w.CellHeight(j * _w + i) - 40f) / 80f) * Smooth((Mathf.Min(Mathf.Min(i, _w - 1 - i), Mathf.Min(j, _d - 1 - j)) - 6f) / 6f); if (m <= 0f) continue; for (int q = 0; q < 5; q++) if (s.WaterAt(mx + (q == 1 ? 90 : q == 2 ? -90 : 0), mz + (q == 3 ? 90 : q == 4 ? -90 : 0)) != 0) { m = 0f; break; }
                if (m > 0f && clear != null) foreach (var c in clear) { double dx = mx - c.x, dz = mz - c.y; if (Math.Abs(dx) < c.z + 500f && Math.Abs(dz) < c.z + 500f) m *= Smooth(((float)Math.Sqrt(dx * dx + dz * dz) - c.z - 110f) / 300f); } _own[j * _w + i] = m;
            }
        }
        var t = new Thread[2]; for (int k = 0; k < t.Length; k++) { t[k] = new Thread(Go) { IsBackground = true, Name = "Dolomite mountains" }; t[k].Start(); } Go(); foreach (var k in t) k.Join(); Hump(); Great(); Ponds(clear); Views();
    }
    static float Smooth(float t) => Mathf.SmoothStep(0f, 1f, t);

    // 0 not ours .. 1
    public float Own(double mx, double mz)
    {
        float x = (float)(mx / _cell - 0.5), z = (float)(mz / _cell - 0.5); if (x < 0f || z < 0f || x >= _w - 1 || z >= _d - 1) return 0f; int i = (int)x, j = (int)z, k = j * _w + i; x -= i; z -= j; return Mathf.Lerp(Mathf.Lerp(_own[k], _own[k + 1], x), Mathf.Lerp(_own[k + _w], _own[k + _w + 1], x), z);
    }
    public bool Any(double x0, double z0, double x1, double z1)
    {
        int i0 = Mathf.Clamp((int)(x0 / _cell) - 1, 0, _w - 1), i1 = Mathf.Clamp((int)(x1 / _cell) + 1, 0, _w - 1), j0 = Mathf.Clamp((int)(z0 / _cell) - 1, 0, _d - 1), j1 = Mathf.Clamp((int)(z1 / _cell) + 1, 0, _d - 1); for (int j = j0; j <= j1; j++) for (int i = i0; i <= i1; i++) if (_own[j * _w + i] > 0f) return true; return false;
    }
    // On its own: in At the lambda would cost memory each time a point is asked for
    Lazy<Square> Add(int far, int i, int j) { var l = _all.GetOrAdd((far, i, j), new Lazy<Square>(() => new Square(this, far, i, j))); Tidy(); return l; }
    public Square At(double mx, double mz, float spacing, out float x, out float z)
    {
        x = z = 0f; if (Own(mx, mz) <= 0f) return null; int far = spacing >= 64f ? 2 : spacing >= 8f ? 1 : 0; double size = Square.Size(far); int i = (int)Math.Floor(mx / size), j = (int)Math.Floor(mz / size); var key = (far, i, j);
        if (!_all.TryGetValue(key, out var l)) l = Add(key.far, key.i, key.j);
        var o = l.Value; o.used = Interlocked.Increment(ref _clock); x = (float)(mx - o.x); z = (float)(mz - o.z); return o;
    }
    void Tidy()
    {
        if (_all.Count < kKeep || Interlocked.Exchange(ref _tidy, 1) != 0) return; try { var ages = new List<int>(); foreach (var p in _all) if (p.Value.IsValueCreated) ages.Add(p.Value.Value.used); if (ages.Count < 8) return; ages.Sort(); int old = ages[ages.Count / 3]; foreach (var p in _all) if (p.Value.IsValueCreated && p.Value.Value.used <= old) _all.TryRemove(p.Key, out _); } finally { Interlocked.Exchange(ref _tidy, 0); }
    }

    // The great mountains of the map are one huge hump each: it goes, its own ridges and valleys stay, and what stands high is made here. m to take off, for each cell
    float[] _hump;
    void Hump()
    {
        const int far = 26; var w = sites.world; int n = _w * _d; var h = new float[n]; for (int k = 0; k < n; k++) h[k] = Mathf.Max(0f, w.CellHeight(k)); var floor = Box(Low(h, far), far / 2); var mass = Box(h, 6); var o = new float[n];
        for (int k = 0; k < n; k++) { if (_own[k] <= 0f) continue; float big = mass[k] - floor[k] - 150f, over = big > 0f ? big - 260f * (1f - Mathf.Exp(-big / 260f)) : 0f; o[k] = Mathf.Min(over, 0.85f * Mathf.Max(0f, h[k] - floor[k])) * Smooth(1.2f * _own[k]) * (1f - Plain((k % _w + 0.5) * _cell, (k / _w + 0.5) * _cell)); } _hump = Box(o, 2);
    }
    // The lowest, and the mean (twice over), of all within r cells
    float[] Low(float[] a, int r) { for (int pass = 0; pass < 2; pass++) { int by = pass == 0 ? 1 : _w, len = pass == 0 ? _w : _d, rows = pass == 0 ? _d : _w, row = pass == 0 ? _w : 1; var o = new float[a.Length]; for (int j = 0; j < rows; j++) for (int i = 0; i < len; i++) { float m = float.MaxValue; for (int q = Mathf.Max(0, i - r); q <= Mathf.Min(len - 1, i + r); q++) m = Mathf.Min(m, a[j * row + q * by]); o[j * row + i * by] = m; } a = o; } return a; }
    float[] Box(float[] a, int r) { for (int pass = 0; pass < 4; pass++) { bool e = (pass & 1) == 0; int by = e ? 1 : _w, len = e ? _w : _d, rows = e ? _d : _w, row = e ? _w : 1; var o = new float[a.Length]; for (int j = 0; j < rows; j++) { double sum = 0; int at = j * row; for (int i = -r; i <= r; i++) sum += a[at + Mathf.Clamp(i, 0, len - 1) * by]; for (int i = 0; i < len; i++) { o[at + i * by] = (float)(sum / (2 * r + 1)); sum += a[at + Mathf.Min(len - 1, i + r + 1) * by] - a[at + Mathf.Max(0, i - r) * by]; } } a = o; } return a; }
    public float Land(double mx, double mz, int octaves, float spacing = 0f)
    {
        float x = Mathf.Clamp((float)(mx / _cell - 0.5), 0f, _w - 1.001f), z = Mathf.Clamp((float)(mz / _cell - 0.5), 0f, _d - 1.001f); int i = (int)x, j = (int)z, k = j * _w + i; x -= i; z -= j; float h = sites.world.Height(mx, mz, octaves, spacing), off = Mathf.Lerp(Mathf.Lerp(_hump[k], _hump[k + 1], x), Mathf.Lerp(_hump[k + _w], _hump[k + _w + 1], x), z); return off <= 0f ? h : h - Mathf.Min(off, 0.85f * Mathf.Max(0f, h - 6f));
    }

    // 1 where the map's own mountains stand as they are, green and with a cliff here and there; 0 where the mountains are made here
    public static float Plain(double mx, double mz) => Smooth(3.2f * TerrainNoise.Fbm((float)(mx * 0.00013), (float)(mz * 0.00013), 2, 627u) + 0.02f);
    // The highest of those, each some way from the next
    public readonly List<Vector3> plain = new List<Vector3>(); public readonly List<Vector4> plainViews = new List<Vector4>();

    // The great groups of peaks are few: the highest summits, each well away from the next. x, z, how wide
    public readonly List<Vector3> great = new List<Vector3>();
    void Great()
    {
        var w = sites.world; var tops = new List<int>(); for (int j = 2; j < _d - 2; j++) for (int i = 2; i < _w - 2; i++) { int k = j * _w + i; if (_own[k] < 0.95f) continue; float h = w.CellHeight(k); if (h < 300f) continue; bool top = true; for (int b = -2; b <= 2 && top; b++) for (int a = -2; a <= 2; a++) if (w.CellHeight(k + b * _w + a) > h) { top = false; break; } if (top) tops.Add(k); }
        tops.Sort((p, q) => { int c = w.CellHeight(q).CompareTo(w.CellHeight(p)); return c != 0 ? c : p.CompareTo(q); });
        foreach (int k in tops)
        {
            uint h = TerrainNoise.Hash((uint)(k % _w), (uint)(k / _w), 611u + seed); float x = (k % _w + 0.5f) * _cell, z = (k / _w + 0.5f) * _cell, apart = 9000f + 5000f * ((h & 255) / 255f); bool free = true; float own = Plain(x, z); if (own > 0.15f) { if (own > 0.9f) { foreach (var g in plain) if ((g.x - x) * (g.x - x) + (g.y - z) * (g.y - z) < 16e6f) { free = false; break; } if (free) plain.Add(new Vector3(x, z, 0f)); } continue; } foreach (var g in great) if ((g.x - x) * (g.x - x) + (g.y - z) * (g.y - z) < apart * apart) { free = false; break; } if (!free) continue; var v = new Vector3(x, z, 420f + 420f * ((h >> 8 & 255) / 255f)); great.Add(v); _massifs.Add(new Massif(this, v, h));
        }
    }
    // A great group is one mountain: two to four masses grown together, all their walls standing on one level foot, with one apron round them
    sealed class Massif
    {
        public readonly float x, z, level, c, s; public readonly Vector4[] mas;
        public Massif(DolomiteMountains all, Vector3 at, uint h)
        {
            x = at.x; z = at.y; float R(int k, float a, float b) => a + (b - a) * ((TerrainNoise.Hash(h, (uint)k, 613u) & 4095) / 4095f); float turn = R(0, 0f, 6.283f); c = Mathf.Cos(turn); s = Mathf.Sin(turn); int n = 2 + (int)R(1, 0f, 2.99f); mas = new Vector4[n]; float along = 0f, mid = 0f;
            for (int i = 0; i < n; i++) { mas[i] = new Vector4(along, R(20 + i, -45f, 45f), R(30 + i, 75f, 115f), R(40 + i, 55f, 78f)); mid += along / n; along += R(50 + i, 140f, 185f); } for (int i = 0; i < n; i++) mas[i].x -= mid;
            float sum = 0f, off = 0f; for (int q = 0; q < 16; q++) { float d = q < 8 ? 120f : 260f, a = q * 0.7854f; sum += all.Land(x + d * Mathf.Cos(a), z + d * Mathf.Sin(a), 3, 20f) / 16f; a = q * 0.3927f; off += all.Land(x + 750f * Mathf.Cos(a), z + 750f * Mathf.Sin(a), 3, 20f) / 16f; } level = Mathf.Min(sum, off + 90f);      // no higher over the land round it than its cones can bear
        }
        // m to its wall, below 0 in it
        public float Plan(float dx, float dz) { float px = c * dx + s * dz, pz = c * dz - s * dx, d = 1e9f; foreach (var m in mas) { float ex = (px - m.x) / m.z, ez = (pz - m.y) / m.w; d = Smin(d, (Mathf.Sqrt(ex * ex + ez * ez) - 1f) * Mathf.Min(m.z, m.w), 30f); } return d + 16f * N((x + dx) * .012f, (z + dz) * .012f, 21); }
        static float N(float a, float b, uint k) => TerrainNoise.Fbm(a, b, 3, k);
        static float Smin(float a, float b, float k) { float h = Mathf.Max(k - Mathf.Abs(a - b), 0f) / k; return Mathf.Min(a, b) - h * h * k * .25f; }
    }
    readonly List<Massif> _massifs = new List<Massif>();
    // m to the wall of the nearest great group, and the level its foot stands on
    float ToMassif(double mx, double mz, out float level) { float o = 1e5f; level = 0f; foreach (var g in _massifs) { float dx = (float)(mx - g.x), dz = (float)(mz - g.z); if (Mathf.Abs(dx) > 1300f || Mathf.Abs(dz) > 1300f) continue; float d = g.Plan(dx, dz); if (d < o) { o = d; level = g.level; } } return o; }
    // 0 between them .. 1 in one
    public float IsGreat(double mx, double mz) => Smooth((330f - ToMassif(mx, mz, out _)) / 130f);

    // Small clear lakes in the hollows, held by a low bank on the side where the land falls away, with great boulders in them
    public sealed class Pond
    {
        public double x, z; public float r, deep; public uint seed; internal Lazy<float> found; public float level => found.Value; public bool Known => found.IsValueCreated; public bool Dry => float.IsNaN(found.Value);
    }
    // Its water stands as high as the finished ground round it lets it: worked out when somebody first comes near. NaN: that ground leans too much
    float Level(Pond p)
    {
        float low = 1e9f, high = -1e9f, all = 0f; for (int q = 0; q < 12; q++) { double x = p.x + 1.35 * p.r * Math.Cos(q * 0.5236), z = p.z + 1.35 * p.r * Math.Sin(q * 0.5236); var s = At(x, z, 1f, out float a, out float b); if (s == null) return float.NaN; float h = s.Bare(a, b, 0f); low = Mathf.Min(low, h); high = Mathf.Max(high, h); all += h / 12f; } return high - low > 0.45f * p.r ? float.NaN : Mathf.Lerp(low, all, 0.35f);
    }
    public readonly List<Pond> ponds = new List<Pond>(); readonly Dictionary<(int, int), List<Pond>> _pondAt = new Dictionary<(int, int), List<Pond>>(); const double kPondCell = 512.0;
    void Ponds(IList<Vector3> clear)
    {
        var w = sites.world; var found = new List<(float fit, Pond p)>(); for (int j = 1; j < _d - 1; j += 2) for (int i = 1; i < _w - 1; i += 2)
        {
            if (_own[j * _w + i] < 0.97f) continue; uint h = TerrainNoise.Hash((uint)i, (uint)j, 621u + seed); double x = (i + (h & 255) / 255.0) * _cell, z = (j + (h >> 8 & 255) / 255.0) * _cell; float r = 24f + 38f * (h >> 16 & 255) / 255f * ((h >> 24) / 255f), low = 1e9f, high = -1e9f, all = 0f, off = 0f, mid = Land(x, z, 3, 20f); if (IsGreat(x, z) > 0.05f) continue;
            for (int q = 0; q < 8; q++) { float c = Mathf.Cos(q * 0.7854f), s = Mathf.Sin(q * 0.7854f), a = Land(x + 1.4 * r * c, z + 1.4 * r * s, 3, 20f); low = Mathf.Min(low, a); high = Mathf.Max(high, a); all += a / 8f; off += Land(x + 240 * c, z + 240 * s, 3, 20f) / 8f; }
            float hollow = off - mid, uneven = high - low; if (hollow < 8f || uneven > 0.34f * r || Own(x + 200, z) < 0.9f || Own(x - 200, z) < 0.9f || Own(x, z + 200) < 0.9f || Own(x, z - 200) < 0.9f) continue; if (w.rivers != null) { var v = w.rivers.At(x, z); if (v.near && v.edge < 2.4f * r + 20f) continue; } var site = sites.At(x, z); if (site.summer < 4f || site.rain < 300f) continue;
            found.Add((Mathf.Min(hollow, 60f) - 5f * uneven, new Pond { x = x, z = z, r = r, seed = h, deep = 1.6f + 0.022f * r }));
        }
        found.Sort((a, b) => { int c = b.fit.CompareTo(a.fit); return c != 0 ? c : a.p.seed.CompareTo(b.p.seed); }); foreach (var (_, p) in found)
        {
            bool free = true; foreach (var o in ponds) if (Math.Abs(o.x - p.x) < 420 && Math.Abs(o.z - p.z) < 420) { free = false; break; } if (!free) continue; var own = p; p.found = new Lazy<float>(() => Level(own)); ponds.Add(p); double e = 2.6 * p.r; for (int b = (int)Math.Floor((p.z - e) / kPondCell); b <= (int)Math.Floor((p.z + e) / kPondCell); b++) for (int a = (int)Math.Floor((p.x - e) / kPondCell); a <= (int)Math.Floor((p.x + e) / kPondCell); a++) { if (!_pondAt.TryGetValue((a, b), out var l)) _pondAt[(a, b)] = l = new List<Pond>(); l.Add(p); }
        }
    }
    // The pond whose bank or water is there. u: 0 its middle, 1 the shore, 2.3 where the land no longer knows of it
    // ask: work out how high it stands if nobody has yet, from the fine squares round it. Never for land far off: that would build them for every pond in sight
    public Pond PondAt(double mx, double mz, out float u, bool ask = true)
    {
        u = 9f; if (!_pondAt.TryGetValue(((int)Math.Floor(mx / kPondCell), (int)Math.Floor(mz / kPondCell)), out var l)) return null; foreach (var p in l) { float dx = (float)(mx - p.x), dz = (float)(mz - p.z), q = Mathf.Sqrt(dx * dx + dz * dz); if (q > 2.6f * p.r) continue; float at = p.seed % 997u; u = q / (p.r * (1f + Mathf.Clamp(0.32f * TerrainNoise.Fbm(dx / p.r * 1.1f + at, dz / p.r * 1.1f, 3, 622u), -0.12f, 0.12f))); return u < 2.3f && (ask || p.Known) && !p.Dry ? p : null; } return null;
    }

    // One for each great group, from a lower place where nothing hides it, with the sun behind you if there is one
    void Views()
    {
        Valleys(); Views(great, views); Views(plain, plainViews);
    }
    void Views(List<Vector3> of, List<Vector4> views)
    {
        var w = sites.world; foreach (var g in of)
        {
            double x = g.x, z = g.y; float top = Land(x, z, 3), most = -1e9f; Vector4 view = default;
            for (int q = 0; q < 48; q++) { float turn = q % 16 * 0.3927f, d = 1000f + 450f * (q / 16); double vx = x + d * Mathf.Cos(turn), vz = z + d * Mathf.Sin(turn); if (vx < 500 || vz < 500 || vx > w.SizeX - 500 || vz > w.SizeZ - 500) continue; float h = Land(vx, vz, 3); if (h < 3f || top - h < 80f || sites.WaterAt(vx, vz) != 0) continue; float clearance = 1e9f; for (int t = 1; t < 12; t++) { float u = t / 12f; clearance = Mathf.Min(clearance, Mathf.Lerp(h + 2f, top + 60f, u) - Land(vx + (x - vx) * u, vz + (z - vz) * u, 3)); } float fit = Mathf.Min(clearance, 60f) * 3f - Mathf.Abs(top - h - 420f) * 0.15f - 40f * Mathf.Sin(turn); if (fit > most) { most = fit; view = new Vector4((float)vx, (float)vz, (float)x, (float)z); } }
            if (most > -60f) views.Add(view);
        }
    }

    // Down in a valley with high land on either side, looking up along it: the best of each 5 km
    public readonly List<Vector4> valleys = new List<Vector4>();
    void Valleys()
    {
        const int n = 66; var w = sites.world; float H(double x, double z) => Land(x, z, 3); for (int b = 0; b + n <= _d; b += n) for (int a = 0; a + n <= _w; a += n)
        {
            float most = 90f; Vector4 view = default; for (int j = b; j < b + n; j += 2) for (int i = a; i < a + n; i += 2)
            {
                int k = j * _w + i; double x = (i + 0.5) * _cell, z = (j + 0.5) * _cell; if (_own[k] < 0.95f || Square.Highland(x, z) < 0.9f || Own(x + 700, z) < 0.5f || Own(x - 700, z) < 0.5f || Own(x, z + 700) < 0.5f || Own(x, z - 700) < 0.5f) continue; float h = H(x, z);
                for (int q = 0; q < 12; q++) { float t = q * 0.5236f, c = Mathf.Cos(t), s = Mathf.Sin(t); float side = Mathf.Min(Mathf.Min(H(x - s * 520, z + c * 520), H(x + s * 520, z - c * 520)), Mathf.Min(H(x + c * 700 - s * 520, z + s * 700 + c * 520), H(x + c * 700 + s * 520, z + s * 700 - c * 520))) - h, on = H(x + c * 700, z + s * 700) - h; float fit = Mathf.Min(side, 320f) - 1.2f * Mathf.Abs(on - 60f) - 3f * Mathf.Max(0f, H(x + c * 260, z + s * 260) - h - 30f) - 0.5f * Mathf.Max(0f, H(x + c * 1500, z + s * 1500) - h - 260f); if (fit > most) { most = fit; view = new Vector4((float)x, (float)z, (float)(x + c * 900), (float)(z + s * 900)); } }
            }
            if (most > 90f) valleys.Add(view);
        }
    }

    // ---- a square of them, as a landform of its own: places are m from its middle, its level is the sea
    public sealed class Square : RockForm
    {
        readonly DolomiteMountains _all; static readonly RockLayers.Look kBeds = new RockLayers.Look { seed = 5, thick = 5, vary = .9f, reach = 1.3f, soft = .25f, block = 11, crack = .6f, deep = 1.1f, bend = 1.5f, dip = new Vector2(.05f, .02f), chip = .8f };
        public override Kind kind => Kind.Dolomite; public override SiteGround Stone => SiteGround.Dolomite; public static double Size(int far) => far == 0 ? 1024.0 : far == 1 ? 4096.0 : 16384.0;
        internal int used; readonly float _step; const int n = 129; readonly float[] own, soft, foot, plan, slab, scree, green, roof; readonly double x0, z0;
        sealed class Grid
        {
            public readonly int n; public readonly double x, z; public readonly float step; public float[] v; public Grid(double x, double z, float step, int n) { this.x = x; this.z = z; this.step = step; this.n = n; v = new float[n * n]; }
            public float At(double mx, double mz) { float a = Mathf.Clamp((float)((mx - x) / step), 0, n - 1.01f), b = Mathf.Clamp((float)((mz - z) / step), 0, n - 1.01f); int i = (int)a, j = (int)b, k = j * n + i; a -= i; b -= j; return Mathf.Lerp(Mathf.Lerp(v[k], v[k + 1], a), Mathf.Lerp(v[k + n], v[k + n + 1], a), b); }
            // Nowhere steeper than earth can lie: each point no higher than the lowest way down from it allows
            public void Lie()
            {
                var g = new float[n * n]; for (int j = 0, k = 0; j < n; j++) for (int i = 0; i < n; i++, k++) g[k] = step * (.52f + .22f * TerrainNoise.Fbm((float)(x + i * step) * .0016f, (float)(z + j * step) * .0016f, 2, 625u));
                int[] di = { -1, 0, 1, -1, -2, -1, 1, 2 }, dj = { -1, -1, -1, 0, -1, -2, -2, -1 }; float[] far = { 1.414f, 1f, 1.414f, 1f, 2.236f, 2.236f, 2.236f, 2.236f };
                for (int pass = 0; pass < 4; pass++) { bool back = (pass & 1) == 1; for (int c = 0; c < n * n; c++) { int k = back ? n * n - 1 - c : c, i = k % n, j = k / n; float v0 = v[k]; for (int q = 0; q < 8; q++) { int a = back ? i - di[q] : i + di[q], b = back ? j - dj[q] : j + dj[q]; if (a < 0 || b < 0 || a >= n || b >= n) continue; float t = v[b * n + a] + far[q] * g[k]; if (t < v0) v0 = t; } v[k] = v0; } }
            }
            // the mean of all within r points, twice over; right only 2 r from its edges
            public Grid Blur(int r) { var o = new Grid(x, z, step, n); var a = v; if (r > 0) for (int pass = 0; pass < 2; pass++) { a = Along(Along(a, r, 1, n), r, n, 1); } o.v = a; return o; }
            float[] Along(float[] s, int r, int by, int row) { var o = new float[s.Length]; for (int j = 0; j < n; j++) { int at = j * row; double sum = 0; for (int i = -r; i <= r; i++) sum += s[at + Mathf.Clamp(i, 0, n - 1) * by]; for (int i = 0; i < n; i++) { o[at + i * by] = (float)(sum / (2 * r + 1)); sum += s[at + Mathf.Min(n - 1, i + r + 1) * by] - s[at + Mathf.Max(0, i - r) * by]; } } return o; }
        }
        internal Square(DolomiteMountains all, int far, int si, int sj) : base((int)all.seed)
        {
            _all = all; var w = all; double size = Size(far); _step = far == 0 ? 8f : far == 1 ? 32f : 128f; float hs = far == 2 ? 64f : 32f; int R(float metres) => Mathf.Max(1, Mathf.RoundToInt(metres / hs)); x0 = si * size; z0 = sj * size; x = x0 + 0.5 * size; z = z0 + 0.5 * size; reach = (float)size; const float kCones = 480f, kWide = 1152f;      // how far off a cone, and a mean height, may come from
            int m = (int)((size + 2 * (kCones + kWide)) / hs) + 1; var h = new Grid(x0 - kCones - kWide, z0 - kCones - kWide, hs, m); for (int j = 0, k = 0; j < m; j++) for (int i = 0; i < m; i++, k++) h.v[k] = w.Land(h.x + i * (double)hs, h.z + j * (double)hs, 3, 20f); h.Lie();
            Grid wide = h.Blur(R(256f)), broad = h.Blur(R(480f)), ft = new Grid(h.x, h.z, hs, m); for (int k = 0; k < m * m; k++) ft.v[k] = Mathf.Min(.25f * broad.v[k] + .75f * wide.v[k] + 18, .3f * wide.v[k] + .7f * broad.v[k] + 67); ft = ft.Blur(R(96f));
            // the broad shapes on a grid of 16 m: the map under them has a point for each 75 m
            float broadly = far == 0 ? 16f : hs; int side = far == 0 ? 2 : 1, pad = Mathf.RoundToInt(kCones / broadly) + 1, g = Mathf.RoundToInt((float)size / broadly) + 2 + 2 * pad; Grid near; if (far == 0) { int e = g + 4 * side; near = new Grid(x0 - (pad + 2 * side) * broadly, z0 - (pad + 2 * side) * broadly, broadly, e); for (int j = 0, k = 0; j < e; j++) for (int i = 0; i < e; i++, k++) { double mx = near.x + i * (double)broadly, mz = near.z + j * (double)broadly; near.v[k] = Mathf.Min(w.Land(mx, mz, 3, 20f), h.At(mx, mz) + 6f); } } else near = h; var a = near.Blur(side);
            var pl = new Grid(x0 - pad * broadly, z0 - pad * broadly, broadly, g); for (int j = 0, k = 0; j < g; j++) for (int i = 0; i < g; i++, k++)
            {
                double mx = pl.x + i * (double)broadly, mz = pl.z + j * (double)broadly; float X = (float)mx, Z = (float)mz, o = all.Own(mx, mz), at = a.At(mx, mz), up = at - wide.At(mx, mz);
                float hl = Highland(mx, mz), few = (1 - all.IsGreat(mx, mz)) * (1 - .8f * hl); pl.v[k] = (Mathf.Lerp(20f, -14f, hl) - up) * 2.4f + 260 * (1 - o) + 120 * Mathf.Clamp01((260 - at) / 120) + 14 * N(X * .012f, Z * .012f, 21) + 170 * (1 - .75f * hl) * Mathf.Max(0, N(X * .0019f, Z * .0019f, 26) - .1f) + few * 160 * Mathf.Max(0, N(X * .0031f, Z * .0031f, 32) - .02f); float plain = Plain(mx, mz); if (plain > 0) pl.v[k] += plain * (-60 + 480 * Smooth(.45f - 5 * N(X * .0017f, Z * .0017f, 35)));      // there a wall only here and there
                float dm = all.ToMassif(mx, mz, out _); if (dm < 1000) pl.v[k] = Mathf.Min(pl.v[k] + 500 * Smooth((560 - dm) / 250), dm + 400 * (1 - o));      // m to the wall, below 0 in it; the gaps are passes
            }
            own = new float[n * n]; soft = new float[n * n]; foot = new float[n * n]; plan = new float[n * n]; slab = new float[n * n]; scree = new float[n * n]; green = new float[n * n]; roof = new float[n * n]; var cones = far == 2 ? new List<Vector4>() : Cones(all, pl, x0 - 400, z0 - 400, x0 + size + 400, z0 + size + 400); var some = new List<Vector4>(); var life = new float[9, 9]; for (int j = 0; j < 9; j++) for (int i = 0; i < 9; i++) { var c = all.sites.At(x0 + i * size / 8, z0 + j * size / 8); life[j, i] = SiteRules.Smooth(2f, 7f, c.summer) * SiteRules.Smooth(300f, 520f, c.rain); }
            for (int b = 0; b < n; b += 16) for (int c = 0; c < n; c += 16)
            {
                some.Clear(); double cx = x0 + (c + 8) * (double)_step, cz = z0 + (b + 8) * (double)_step; float r = 390f + 8f * _step; foreach (var q in cones) if (Math.Abs(x0 + q.x - cx) < r && Math.Abs(z0 + q.y - cz) < r) some.Add(q);
                for (int j = b; j < Mathf.Min(n, b + 16); j++) for (int i = c; i < Mathf.Min(n, c + 16); i++)
                {
                    int k = j * n + i; float lx = i * _step, lz = j * _step; double mx = x0 + lx, mz = z0 + lz; float o = all.Own(mx, mz); if (o > 0f && w.sites.world.rivers != null) { var v = w.sites.world.rivers.At(mx, mz); if (v.near) o *= Smooth((v.edge - 8f) / 55f); } own[k] = o; float d = pl.At(mx, mz), H = near.At(mx, mz), A = a.At(mx, mz); plan[k] = d + 400f * (1 - Mathf.Clamp01(2 * o)); float hi = Highland(mx, mz), big = all.IsGreat(mx, mz), low = (1 - big) * (1 - hi); float at = wide.At(mx, mz); foot[k] = Mathf.Lerp(ft.At(mx, mz), Storey(broad.At(mx, mz) + 45), .85f * hi) - (80 + 110 * N((float)mx * .0043f, (float)mz * .0043f, 33)) * low; soft[k] = Mathf.Min(A, Mathf.Lerp(.3f, .1f, big) * A + Mathf.Lerp(.7f, .9f, big) * Mathf.Min(A, Mathf.Min(at + 26, broad.At(mx, mz) + 70))); soft[k] = Mathf.Lerp(soft[k], Mathf.Min(soft[k], foot[k] + 100), hi); soft[k] = Mathf.Lerp(soft[k], A, .85f * Plain(mx, mz)); slab[k] = 1 - big; float dm = all.ToMassif(mx, mz, out float level); if (dm < 640) { soft[k] = Mathf.Lerp(soft[k], level, Smooth((640 - dm) / 600)); foot[k] = Mathf.Lerp(foot[k], level + 125, big); }
                    if (d < 390 && o > 0f)
                    {
                        float T = Mathf.Lerp(70, 118, big), f = d < 0 ? T + Mathf.Min(10 + 50 * big, -(.3f + .42f * big) * d) : T * Mathf.Exp(-d * .8f / T); foreach (var q in some) { float dx = lx - q.x, dz = lz - q.y, u = Mathf.Sqrt(dx * dx + dz * dz + 16), e = q.z * Mathf.Exp(-u * .68f / q.z) * Smooth((380 - u) / 170); if (e < 1) continue; f = f > e + 40 ? f : e > f + 40 ? e : f + 7 * Mathf.Log(1 + Mathf.Exp((e - f) / 7)) - 4.85f * Mathf.Exp(-Mathf.Abs(e - f) / 7); }
                        scree[k] = f * (1 - .3f * low) * Smooth((390 - d) / 300) * Mathf.Clamp01(1.5f * o);
                    }
                    float gx = lx / (float)size * 8, gz = lz / (float)size * 8; int gi = Mathf.Min(7, (int)gx), gj = Mathf.Min(7, (int)gz); gx -= gi; gz -= gj; green[k] = Mathf.Lerp(Mathf.Lerp(life[gj, gi], life[gj, gi + 1], gx), Mathf.Lerp(life[gj + 1, gi], life[gj + 1, gi + 1], gx), gz);
                    float ground = Mathf.Max(Mathf.Max(H, soft[k]) + scree[k], own[k] < .72f ? w.Land(mx, mz, 7) : 0) + 12f; roof[k] = plan[k] < 75f ? Mathf.Max(ground, foot[k] + 540f) : ground;
                }
            }
            foreach (float v in roof) high = Mathf.Max(high, v);
        }
        // Below the walls, one for each cleft: where on it, how high, its own number
        static List<Vector4> Cones(DolomiteMountains all, Grid pl, double ax, double az, double bx, double bz)
        {
            const float kApart = 72f; var o = new List<Vector4>(); double cx = ax + 400, cz = az + 400; float s = 3 * pl.step; for (int j = (int)Math.Floor(az / kApart) - 1; j <= bz / kApart; j++) for (int i = (int)Math.Floor(ax / kApart) - 1; i <= bx / kApart; i++)
            {
                uint q = TerrainNoise.Hash((uint)i, (uint)j, 91u + all.seed); double x = (i + (q & 255) / 255f) * kApart, z = (j + (q >> 8 & 255) / 255f) * kApart; if (all.Own(x, z) <= .2f) continue; float d = 99f; for (int t = 0; t < 6; t++) { d = pl.At(x, z) + 5; if (Mathf.Abs(d) < 6 || Mathf.Abs(d) > 130) break; float gx = (pl.At(x + s, z) - pl.At(x - s, z)) / (2 * s), gz = (pl.At(x, z + s) - pl.At(x, z - s)) / (2 * s), g2 = Mathf.Max(.2f, gx * gx + gz * gz); x -= Mathf.Clamp(d * gx / g2, -50, 50); z -= Mathf.Clamp(d * gz / g2, -50, 50); }
                if (Mathf.Abs(d) > 12) continue; float u = (q >> 16 & 255) / 255f, v = (q >> 24) / 255f; o.Add(new Vector4((float)(x - cx), (float)(z - cz), Mathf.Lerp(60 + 60 * v * v + 20 * u, 95 + 85 * v * v + 25 * u, all.IsGreat(x, z)), q & 63));
            }
            return o;
        }

        // For the graphics card (WorldRock.compute): its maps one after the other in the order that has there, how far apart their points are, and how far out of a pond a place is
        public const int CardSide = n, CardMaps = 8; public float Step => _step;
        public void Card(float[] to, int at) { int k = at; foreach (var v in new[] { own, foot, plan, slab, scree, roof, green }) { System.Array.Copy(v, 0, to, k, n * n); k += n * n; } }
        public float PondOut(float px, float pz) { var c = Of(px, pz); return c.pond != null ? c.u : 9f; }

        float L(float[] v, float px, float pz) { float half = 64f * _step, a = Mathf.Clamp((px + half) / _step, 0, n - 1.001f), b = Mathf.Clamp((pz + half) / _step, 0, n - 1.001f); int i = (int)a, j = (int)b, k = j * n + i; a -= i; b -= j; float p = v[k] + (v[k + 1] - v[k]) * a, q = v[k + n] + (v[k + n + 1] - v[k + n]) * a; return p + (q - p) * b; }
        struct Column { public object of; public float x, z, own, soft, foot, plan, slab, scree, roof, u; public Pond pond; } [ThreadStatic] static Column t_c;
        Column Of(float px, float pz)
        {
            if (ReferenceEquals(t_c.of, this) && t_c.x == px && t_c.z == pz) return t_c; var c = new Column { of = this, x = px, z = pz, own = L(own, px, pz), soft = L(soft, px, pz), foot = L(foot, px, pz), plan = L(plan, px, pz), slab = L(slab, px, pz), scree = L(scree, px, pz), roof = L(roof, px, pz) }; c.pond = _all.PondAt(x + px, z + pz, out c.u, _step < 9f); t_c = c; return c;
        }
        // 1 where the mountains are a high land with grassy leaning tops, cut by valleys that have a cliff on either side; 0 where they are sharp ridges
        internal static float Highland(double mx, double mz) => Smooth(.62f + 4.5f * N((float)(mx * .00023), (float)(mz * .00023), 31)) * (1 - Plain(mx, mz));
        // High land rises in storeys, each nearly level
        static float Storey(float h) { const float T = 130f; float t = h / T, f = t - Mathf.Floor(t); return T * (Mathf.Floor(t) + .22f * f + .78f * S(Mathf.Clamp01((f - .38f) / .24f))); }
        static float Bear(float a, float b, float over) => Mathf.Lerp(.5f, 1, S(Mathf.Clamp01(-Mathf.Min(a, b) / over)));
        static float Towers(float X, float Z, float high, float d, out float bulk)
        {
            float t = high / 62 + .5f * N(X * .008f, Z * .008f, 22), f = t - Mathf.Floor(t), side = d + .05f * high + 7 * (Mathf.Floor(t) + S(Mathf.Clamp01((f - .86f) / .14f)));
            float sx = X / 46 + .2f * N(X * .03f, Z * .03f, 23), sz = Z / 46 + .2f * N(Z * .03f, X * .03f, 24), f1 = 9, f2 = 9, H = 0; int ci = Mathf.FloorToInt(sx), cj = Mathf.FloorToInt(sz); for (int b = -1; b <= 1; b++) for (int m = -1; m <= 1; m++) { uint h = TerrainNoise.Hash((uint)(ci + m), (uint)(cj + b), 77); float dx = ci + m + .15f + .7f * (h & 255) / 255f - sx, dz = cj + b + .15f + .7f * (h >> 8 & 255) / 255f - sz, e = dx * dx + dz * dz; if (e < f1) { f2 = f1; f1 = e; H = (h >> 16 & 255) / 255f; } else if (e < f2) f2 = e; } f1 = Mathf.Sqrt(f1); f2 = Mathf.Sqrt(f2);
            float inward = Mathf.Clamp01(-d / 45), lid = high - (70 + 60 * inward + 190 * H * H * H * (.2f + .8f * inward)) + 95 * f1 * f1 + 70 * Mathf.Max(0, .16f - (f2 - f1)) / .16f; bulk = Bear(side, .55f * lid, 22); return Mathf.Max(side, .55f * lid);
        }
        static float Tiers(float X, float Z, float high, float d, out float bulk, out bool top)
        {
            high += 40 + 14 * N(X * .009f, Z * .009f, 27); float t1 = S(Mathf.Clamp01((high - 62) / 14)), t2 = S(Mathf.Clamp01((high - 128) / 9)), some = N(X * .015f, Z * .015f, 28), notch = 16 * Mathf.Clamp01(3 * (N(X * .028f, Z * .028f, 29) - .12f)), side = d + .05f * high + t1 * (24 + 26 * some) + t2 * (13 + 16 * some) + notch * (.4f + .6f * t1), lid = .8f * (high - 168); top = lid > side; bulk = Bear(side, lid, 14); return Mathf.Max(side, lid);
        }
        // without its ponds
        internal float Bare(float px, float pz, float land) => Mathf.Lerp(land, L(soft, px, pz), S(Mathf.Clamp01(1.4f * L(own, px, pz)))) + L(scree, px, pz);
        public override float Ground(float px, float pz, float land)
        {
            var c = Of(px, pz); float o = Mathf.Lerp(land, c.soft, S(Mathf.Clamp01(1.4f * c.own))) + c.scree; if (c.pond == null) return o; var p = c.pond; if (c.u < 1f) return p.level - p.deep * Mathf.Sqrt(1.0001f - c.u * c.u) * Mathf.Clamp01(3f * (1f - c.u) + .25f) * Mathf.Clamp01(12f * (1f - c.u));
            float bank = p.level + Mathf.Min(.9f, 3f * (c.u - 1f)) + .5f * Mathf.Clamp01(2f * (c.u - 1f)) * TerrainNoise.Fbm((float)(x + px) * .12f, (float)(z + pz) * .12f, 2, 623); return Mathf.Lerp(bank, o, S(Mathf.Clamp01((c.u - 1.3f) / 1f)));
        }
        public override float Pond(float px, float pz) { var c = Of(px, pz); return c.pond != null && c.u < 1.25f ? c.pond.level : float.NaN; }
        public override float Roof(float px, float pz) => Of(px, pz).roof;
        public override bool Meadow(float px, float pz) { var c = Of(px, pz); return c.own > .3f && c.u > 1.06f && c.scree < 30f && L(green, px, pz) > .4f; }
        public override float Bed(float px, float pz) => Meadow(px, pz) ? -0.75f : Of(px, pz).own > .3f ? -0.875f : -1f;
        public override bool Scree(float px, float pz, float ground, float land) => Of(px, pz).scree > 24f;
        public override float Rock(Vector3 p, float land, float spacing, out float leaf)
        {
            leaf = 0; var c = Of(p.x, p.z); if (c.own <= 0) return 1e6f; float X = (float)(x + p.x), Z = (float)(z + p.z); var q = new Vector3(X, p.y, Z); float d = c.plan, g = .75f * (p.y - Ground(p.x, p.z, land)), o = 1e6f;
            // where no stone is near it is further off than the ground, or the ground would be painted as rock
            if (c.scree > 2 && g < 12 && spacing < 8) { o = Mathf.Max(1, 1.36f * g + .02f); if (g > -12) { float w = Mathf.Clamp01(c.scree / 30); o = Stones(q, g, 15, w * .22f, 61); float thick = Mathf.Clamp01((c.scree - 40) / 30); if (spacing < 3 && thick > 0) o = Mathf.Min(o, Stones(q, g, 5, .5f * thick, 62)); if (spacing < .4f && thick > 0) o = Mathf.Min(o, Stones(q, g, 1.9f, .7f * thick, 63)); if (o > g - .01f) o = Mathf.Max(1, 1.36f * g + .02f); } }
            if (g >= 12 && g < 60 && spacing < 8) { if (c.scree > 2) o = g - 6; if (c.pond != null && c.u < 1.9f && g >= 16) o = Mathf.Min(o, g - 12); }      // how near the top of a stone could be
            if (c.pond != null && c.u < 1.7f && g < 16 && spacing < 8) { float near = o < 1e5f ? o : Mathf.Max(1, 1.36f * g + .02f); if (g > -14) { float s = Mathf.Min(Stones(q, g, 26, .5f * Mathf.Clamp01((1.7f - c.u) * 3), 71), Stones(q, g, 11, .32f * Mathf.Clamp01((1.7f - c.u) * 3), 72)); if (s < g - .01f) near = Mathf.Min(near, s); } o = near; }
            if (d > 60) return Mathf.Min(o, Mathf.Max(d - 40, 4)); float hi = p.y - c.foot - 40, sl = c.slab, a = 1e6f, b = 1e6f, ba = 1, bb = 1; bool top = false;
            // where one kind goes over into the other both stand, and the lower is lost in the higher
            if (sl < .98f) a = Towers(X, Z, hi + 130 * sl * sl, d, out ba); if (sl > .02f) b = Tiers(X, Z, hi + 130 * (1 - sl) * (1 - sl), d, out bb, out top); if (a < b) top = false; float r = Mathf.Min(a, b), bulk = a < b ? ba : bb; if (r > 16) return Mathf.Min(r - 13, o);
            float r0 = r; if (r <= -25) r += 14; else if (top) { r -= Mathf.Clamp01(1.1f + d / 45) * RockLayers.Blocks(new Vector3(X, .3f * p.y, Z), 26, 4.5f, 1, 3, 45, spacing); leaf = L(green, p.x, p.z) * Mathf.Max(Mathf.Clamp01(.7f + 1.6f * TerrainNoise.Fbm(X * .05f, Z * .05f, 3, 6)) * Mathf.Clamp01(1.1f + d / 45), Mathf.Clamp01(-d / 25 - .5f)); } else r -= bulk * (RockLayers.Blocks(q, 42, 17, 3.2f, 4, 41, spacing) + RockLayers.Out(q, kBeds, spacing)); if (r0 > -25) r = Mathf.Max(r, -12); return Mathf.Min(r, o);      // a crack may be near: never deeper than that
        }
        public override Color Paint(float px, float pz, float ground, float land)
        {
            var c = Of(px, pz); if (c.own <= 0) return default; if (c.u < 1.06f) { float b = .5f + TerrainNoise.Fbm((float)(x + px) * .15f, (float)(z + pz) * .15f, 3, 624); return Color.Lerp(new Color(.40f, .39f, .31f), new Color(.27f, .29f, .19f), b); } float X = (float)(x + px), Z = (float)(z + pz), w = TerrainNoise.Fbm(X * .02f, Z * .02f, 4, 52), w2 = TerrainNoise.Fbm(X * .003f, Z * .003f, 3, 53), life = L(green, px, pz); var stone = Color.Lerp(new Color(.42f, .39f, .345f), new Color(.33f, .30f, .26f), .5f + 1.2f * w); var grass = Color.Lerp(new Color(.115f, .165f, .05f), new Color(.175f, .22f, .07f), .5f + w + w2); float bare = Mathf.Clamp01((c.scree - 62 - 90 * w - 30 * w2) / 14); var o = Color.Lerp(grass, stone, bare); o.a = Mathf.Clamp01(2 * c.own) * Mathf.Max(bare, .85f * life); return o;      // where nothing would grow the ground of the place goes on
        }
    }
}
