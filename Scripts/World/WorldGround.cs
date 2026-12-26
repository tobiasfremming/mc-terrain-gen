using System;
using System.Collections.Concurrent;
using System.Threading;
using UnityEngine;

// The height of the generated world's ground, svaberg and all, on lattices: one point each 0.5 m, 1 m, 2 m ... Between the points it is a straight line, so what a chunk is made of,
// its slopes and what you stand on are the same numbers, and chunks over each other share them. Any thread; what it gives depends on the place only.
// Metres from an origin on the map, because a float has no room for half metres 100 km out. WORLD.md
public sealed class WorldGround
{
    public readonly SiteModel sites; public readonly double x, z; public readonly float cell;      // the origin, whole metres of the map; m between the finest points
    public const int Cells = 32; const int kSide = Cells + 1, kLevels = 12, kPlaces = 16, kKeep = 6000;

    sealed class Tile { public float[] h, land, top, leaf; public float low, high; public int used, main; }      // land, top: only where a landform of rock stands: the ground without it, and how high you stand on it (NaN: not asked for yet)
    sealed class Rock { public Svaberg.Place[] at; public bool any; public int used, main; }
    readonly ConcurrentDictionary<(int level, int i, int j), Lazy<Tile>> _tiles = new ConcurrentDictionary<(int, int, int), Lazy<Tile>>(); readonly ConcurrentDictionary<(int step, int i, int j), Lazy<Rock>> _rocks = new ConcurrentDictionary<(int, int, int), Lazy<Rock>>();
    public int keeps = kKeep;      // so many pieces before the oldest third goes
    readonly int _main; int _clock, _clearing; [ThreadStatic] static WorldGround _lastOf; [ThreadStatic] static (int, int, int) _lastKey; [ThreadStatic] static Tile _last;

    // Made on the main thread: that one never waits for ground that is not there yet, see Misses
    public Villages villages; public RockForms forms; public RockCard card;       // set before anything reads the ground; null: none
    public WorldGround(SiteModel sites, double x, double z, float cell) { this.sites = sites; this.x = 4.0 * Math.Round(x / 4.0); this.z = 4.0 * Math.Round(z / 4.0);      // whole steps of 4 m: up to there the points lie on the same spots of the world wherever it starts
        this.cell = cell; _main = Thread.CurrentThread.ManagedThreadId; }

    // Chunks being filled from it now, and when the last was (WorldGroundField): how WorldScene knows that those round you are there
    public volatile bool over;      // left for other land: chunks still being made from it need not be right, only quick
    int _filling; volatile int _filled; public void Filling(int by) { _filled = Environment.TickCount; Interlocked.Add(ref _filling, by); } public bool Quiet(int ms) => Volatile.Read(ref _filling) == 0 && _filled != 0 && Environment.TickCount - _filled > ms;

    public int Level(float spacing) => spacing <= cell ? 0 : Mathf.Clamp(Mathf.RoundToInt(Mathf.Log(spacing / cell, 2f)), 0, kLevels);

    // m above the sea, x and z in metres from the origin; spacing: m between the points asked for. The top of what is there: on a pillar or a mesa its head
    public float Height(float px, float pz, float spacing = 0f) => On(px, pz, spacing, 0);
    // The ground itself, under and between the rocks of a landform
    public float Under(float px, float pz, float spacing = 0f) => On(px, pz, spacing, 1);
    // What the ground would be without the landform
    public float Land(float px, float pz, float spacing = 0f) => On(px, pz, spacing, 2);
    float On(float px, float pz, float spacing, int what)
    {
        int level = Level(spacing); double step = cell * (1 << level), u = px / step, v = pz / step; int i = (int)Math.Floor(u), j = (int)Math.Floor(v); float fx = (float)(u - i), fz = (float)(v - j);
        int ti = Div(i), tj = Div(j), k = (j - tj * Cells) * kSide + i - ti * Cells; var t = At(level, ti, tj); var h = t.h; if (t.top != null && what < 2) { if (what == 0) { h = t.top; Climb(t, level, ti, tj, k); Climb(t, level, ti, tj, k + 1); Climb(t, level, ti, tj, k + kSide); Climb(t, level, ti, tj, k + kSide + 1); } } else if (t.land != null && what == 2) h = t.land; float a = h[k] + (h[k + 1] - h[k]) * fx, b = h[k + kSide] + (h[k + kSide + 1] - h[k + kSide]) * fx; return a + (b - a) * fz;
    }
    // The top at a point of a tile, looked for when it is first asked for: it takes a hundred times as long as the ground
    void Climb(Tile t, int level, int ti, int tj, int k)
    {
        if (!float.IsNaN(t.top[k])) return; double step = cell * (1 << level); int i = k % kSide, j = k / kSide; float from = 1e9f;
        // every fourth point is looked for from the roof down, the others from the highest of the four round them
        if (step >= 2.0 && ((i | j) & 3) != 0)
        {
            int a = i & ~3, b = j & ~3, c = Mathf.Min(a + 4, kSide - 1), d = Mathf.Min(b + 4, kSide - 1); from = -1e9f; for (int n = 0; n < 4; n++) { int q = ((n & 2) == 0 ? b : d) * kSide + ((n & 1) == 0 ? a : c); Climb(t, level, ti, tj, q); from = Mathf.Max(from, t.top[q]); } from = Mathf.Max(from, t.h[k]) + 6f + 2f * (float)step;
        }
        t.top[k] = Up(((double)ti * Cells + i) * step, ((double)tj * Cells + j) * step, (float)step, t.h[k], t.land[k], from);
    }
    float Up(double px, double pz, float step, float under, float land, float from = 1e9f)
    {
        if (forms == null) return under; var f = forms.At(x + px, z + pz, out float lx, out float lz, step); if (f == null) return under; float level = f.Level(lx, lz); return level + f.Top(lx, lz, under - level, land - level, Mathf.Clamp(step, 0.5f, 4f), from < 1e8f ? from - level : 1e9f);
    }
    // For the far land: the height it shows there and what covers it. apart: without the landforms that are drawn as meshes of their own (WorldFarForms)
    public float Shown(float px, float pz, float spacing, bool apart, out float cover)
    {
        if (apart && forms != null) { var f = forms.At(x + px, z + pz, out float lx, out float lz, spacing); if (f != null && FarForm.Apart(f.kind)) { cover = f.Bed(lx, lz); return Under(px, pz, spacing); } } float h = Height(px, pz, spacing); cover = Cover(px, pz, h, spacing); return h;
    }
    // The landform at a point, null: none; x, z: where in it; land: m over its level the ground would be without it
    public RockForm FormAt(float px, float pz, float spacing, out float lx, out float lz, out float level, out float land)
    {
        lx = lz = level = land = 0f; if (forms == null) return null; var f = forms.At(x + px, z + pz, out lx, out lz, spacing); if (f == null) return null; level = f.Level(lx, lz); land = Land(px, pz, spacing) - level; return f;
    }
    // What the colours of the far land need to know of its top at a point, as WorldGroundField.SurfaceRidge: -1 ground, -0.75 green ground, 0 bare rock .. 1 covered
    public float Cover(float px, float pz, float top, float spacing)
    {
        var f = FormAt(px, pz, spacing, out float lx, out float lz, out float level, out float land); if (f == null) return -1f; if (top - Under(px, pz, spacing) < 0.7f) return f.Bed(lx, lz); if (Grown(px, pz, spacing, out float grown)) return grown; f.Rock(new Vector3(lx, top - level - 0.5f, lz), land, Mathf.Clamp(spacing, 0.5f, 4f), out float leaf); return Mathf.Clamp01(leaf);
    }
    // What grows on the rock there, if the graphics card has said so
    bool Grown(float px, float pz, float spacing, out float leaf)
    {
        int level = Level(spacing); double step = cell * (1 << level); int i = (int)Math.Floor(px / step + 0.5), j = (int)Math.Floor(pz / step + 0.5), ti = Div(i), tj = Div(j); var t = At(level, ti, tj); leaf = t.leaf != null ? t.leaf[(j - tj * Cells) * kSide + i - ti * Cells] : -1f; return leaf >= 0f;
    }
    // The tops of the mountains in there from the graphics card, all at once: Height then has them ready. Not from the main thread
    public void Raise(float x0, float z0, float x1, float z1, float spacing, Func<bool> stop = null)
    {
        int level = Level(spacing); double step = cell * (1 << level); if (card == null || forms?.mountains == null || step < 2.0) return; int i0 = Div((int)Math.Floor(x0 / step)), i1 = Div((int)Math.Ceiling(x1 / step)), j0 = Div((int)Math.Floor(z0 / step)), j1 = Div((int)Math.Ceiling(z1 / step)), w = i1 - i0 + 1, n = w * (j1 - j0 + 1), next = -1; var asked = new ConcurrentQueue<(Tile t, RockCard.Request r)>(); Exception wrong = null;
        void Go()
        {
            try
            {
                int c; while ((c = Interlocked.Increment(ref next)) < n && (stop == null || !stop()))
                {
                    int ti = i0 + c % w, tj = j0 + c / w; var t = At(level, ti, tj); if (t.top == null || t.leaf != null) continue; var r = new RockCard.Request(kSide * kSide) { spacing = Mathf.Clamp((float)step, 0.5f, 4f) }; bool ours = true; for (int k = 0; k < kSide * kSide && ours; k++) ours = r.Put(this, (float)(((double)ti * Cells + k % kSide) * step), (float)(((double)tj * Cells + k / kSide) * step), (float)step); if (ours && r.squares.Count > 0 && card.Ask(r)) asked.Enqueue((t, r));
                }
            }
            catch (Exception e) { wrong = e; }
        }
        var more = new Thread[Mathf.Clamp(Environment.ProcessorCount / 4, 0, 4)]; for (int k = 0; k < more.Length; k++) { more[k] = new Thread(Go) { IsBackground = true, Name = "World ground", Priority = System.Threading.ThreadPriority.BelowNormal }; more[k].Start(); } Go(); foreach (var k in more) k.Join(); if (wrong != null) throw new Exception("mountain tops", wrong);
        foreach (var (t, r) in asked) { if (stop != null && stop() || !r.Wait(4000)) return; var leaf = new float[kSide * kSide]; for (int k = 0; k < leaf.Length; k++) { t.top[k] = r.tops[k].x; leaf[k] = r.tops[k].y; } t.leaf = leaf; }
    }
    // On an edge or a wall of a landform: nothing can stand there
    public bool Ledge(float px, float pz)
    {
        if (forms == null || forms.At(x + px, z + pz, out _, out _) == null) return false; float h = Height(px, pz); for (int i = 0; i < 4; i++) if (Mathf.Abs(Height(px + (i == 0 ? 1.5f : i == 1 ? -1.5f : 0f), pz + (i == 2 ? 1.5f : i == 3 ? -1.5f : 0f)) - h) > 2.2f) return true; return false;
    }
    // From what is worked out already, the finest there is; false: nothing. For the main thread, which never waits
    public bool Known(float px, float pz, out float h)
    {
        for (int level = 0; level < 9; level++) { double step = cell * (1 << level), u = px / step, v = pz / step; int i = Div((int)Math.Floor(u)), j = Div((int)Math.Floor(v)); if (_tiles.TryGetValue((level, i, j), out var l) && l.IsValueCreated) { h = Height(px, pz, (float)step); return true; } } h = 0f; return false;
    }
    static int Div(int i) => i >> 5;     // Cells

    // Whether the ground of a chunk is known to stay under low or over high. On the main thread only from what is there already
    public bool Misses(Vector3 low, Vector3 high)
    {
        int level = Level((high.x - low.x) / Cells); float size = cell * (1 << level) * Cells; int i = Mathf.FloorToInt((low.x + high.x) * 0.5f / size), j = Mathf.FloorToInt((low.z + high.z) * 0.5f / size); if (Mathf.Abs(i * size - low.x) > 0.01f || Mathf.Abs(j * size - low.z) > 0.01f || Mathf.Abs(high.x - low.x - size) > 0.01f) return false;
        Tile t; if (Thread.CurrentThread.ManagedThreadId != _main) t = At(level, i, j); else if (_tiles.TryGetValue((level, i, j), out var l) && l.IsValueCreated) t = l.Value; else return false;
        return low.y > t.high || high.y < t.low;
    }

    // On their own: a lambda costs memory where its variables are declared, so in At each question would, not only the first
    Lazy<Tile> Add(int level, int i, int j) { var l = _tiles.GetOrAdd((level, i, j), new Lazy<Tile>(() => Make(level, i, j))); Tidy(); return l; }
    Lazy<Rock> AddRock(int step, int i, int j) { var l = _rocks.GetOrAdd((step, i, j), new Lazy<Rock>(() => MakeRock(step, i, j))); Tidy(); return l; }
    Tile At(int level, int i, int j)
    {
        var key = (level, i, j); bool main = Thread.CurrentThread.ManagedThreadId == _main; if (_lastOf == this && _lastKey == key) { int now = _clock; if (_last.used != now) _last.used = now; if (main) _last.main = Environment.TickCount | 1; return _last; }      // still in use: Tidy would take it for old
        long since = main ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L; if (!_tiles.TryGetValue(key, out var l)) l = Add(level, i, j);
        var t = l.Value; t.used = Interlocked.Increment(ref _clock); _lastOf = this; _lastKey = key; _last = t; if (main) { t.main = Environment.TickCount | 1; Waited(since, level); if (KeepsAhead) Ahead(level, i, j); } return t;
    }

    // The main thread stands on this ground and asks for it every frame: what it used in the last minute stays, and the tiles round the one it came to are made ahead of it, by a thread of
    // their own. Otherwise it had to work them out itself while land was loading: three seconds of standing still each time.
    public static bool KeepsAhead = true; public static int Waits, LongestWait; public static event Action<string> LongWait;      // waits of the main thread over 50 ms; the longest, ms
    const int kStays = 60000; readonly object _aheadLock = new object(); (int level, int i, int j) _ahead; bool _aheadNew, _aheadRuns;
    static bool Stays(int main) => KeepsAhead && main != 0 && Environment.TickCount - main < kStays;
    static void Waited(long since, int level)
    {
        long ms = (System.Diagnostics.Stopwatch.GetTimestamp() - since) * 1000 / System.Diagnostics.Stopwatch.Frequency; if (ms < 50) return; Waits++; LongestWait = Math.Max(LongestWait, (int)ms); LongWait?.Invoke($"ground of level {level}: {ms} ms");
    }
    void Ahead(int level, int i, int j)
    {
        lock (_aheadLock) { if (_ahead == (level, i, j) && _aheadNew) return; _ahead = (level, i, j); _aheadNew = true; if (_aheadRuns) return; _aheadRuns = true; }
        new Thread(() =>
        {
            while (true)
            {
                (int level, int i, int j) at; lock (_aheadLock) { if (!_aheadNew || over) { _aheadRuns = false; return; } at = _ahead; _aheadNew = false; }
                try { for (int n = 0; n < 9 && !over && !_aheadNew; n++) if (n != 4) At(at.level, at.i + n % 3 - 1, at.j + n / 3 - 1).main = Environment.TickCount | 1; } catch (Exception e) { Debug.LogException(e); }
            }
        }) { IsBackground = true, Name = "Ground ahead" }.Start();
    }

    Tile Make(int level, int i, int j)
    {
        float step = cell * (1 << level), most = 0f, roof = float.MinValue; double size = (double)step * Cells, x0 = i * size, z0 = j * size; var t = new Tile { h = new float[kSide * kSide], low = float.MaxValue, high = float.MinValue };
        for (int b = 0, k = 0; b < kSide; b++) for (int a = 0; a < kSide; a++, k++)
        {
            double px = x0 + a * (double)step, pz = z0 + b * (double)step; float land = Bare(px, pz, step), h = land; float lx = 0f, lz = 0f; var f = forms != null ? forms.At(x + px, z + pz, out lx, out lz, step) : null; if (f != null) { if (t.land == null) { t.land = new float[kSide * kSide]; Array.Copy(t.h, t.land, k); } float at = f.Level(lx, lz); h = at + f.Ground(lx, lz, land - at); roof = Mathf.Max(roof, at + f.Roof(lx, lz)); }
            if (t.land != null) t.land[k] = land; t.h[k] = h; t.low = Mathf.Min(t.low, h); t.high = Mathf.Max(t.high, h); if (a > 0) most = Mathf.Max(most, Mathf.Abs(h - t.h[k - 1])); if (b > 0) most = Mathf.Max(most, Mathf.Abs(h - t.h[k - kSide]));
        }
        float room = 0.5f * most + 0.5f * step; t.low -= room; t.high += room; if (t.land != null) { t.high = Mathf.Max(t.high, roof + room); var top = new float[kSide * kSide]; for (int k = 0; k < top.Length; k++) top[k] = float.NaN; t.top = top; } return t;       // a chunk's edge to a finer one has points between these
    }

    // The map ends in the sea: 0 on it .. 1 from 3 km beyond its edge on
    public float Beyond(double mx, double mz) { double d = Math.Max(Math.Max(-mx, mx - sites.world.SizeX), Math.Max(-mz, mz - sites.world.SizeZ)); return d <= 0.0 ? 0f : Mathf.SmoothStep(0f, 1f, (float)(d / 3000.0)); }
    const float kDeep = -300f;

    // Worked out anew each time: the top of what is there
    public float Exact(double px, double pz, float spacing)
    {
        float land = Bare(px, pz, spacing); if (forms == null) return land; var f = forms.At(x + px, z + pz, out float lx, out float lz, spacing); if (f == null) return land; float level = f.Level(lx, lz); return Up(px, pz, spacing, level + f.Ground(lx, lz, land - level), land);
    }
    // Only the map, without anything the ground is made with: at once, for the first look of what is kilometres away
    public float Map(float px, float pz, float spacing)
    {
        double mx = x + px, mz = z + pz; float beyond = Beyond(mx, mz); if (beyond >= 1f) return kDeep; mx = Math.Max(0.0, Math.Min(sites.world.SizeX, mx)); mz = Math.Max(0.0, Math.Min(sites.world.SizeZ, mz)); return Mathf.Lerp(forms?.mountains != null ? forms.mountains.Land(mx, mz, 4, spacing) : sites.world.Height(mx, mz, 4, spacing), kDeep, beyond);
    }
    // Without landforms
    float Bare(double px, double pz, float spacing)
    {
        double mx = x + px, mz = z + pz; float beyond = Beyond(mx, mz); if (beyond >= 1f) return kDeep; if (beyond > 0f) return Mathf.Lerp(sites.world.Height(Math.Max(0.0, Math.Min(sites.world.SizeX, mx)), Math.Max(0.0, Math.Min(sites.world.SizeZ, mz)), 4), kDeep, beyond); float land = sites.world.Height(mx, mz, 7, spacing <= cell ? 0f : spacing); var q = Place(px, pz, spacing < 4f ? 4 : spacing < 16f ? 16 : spacing < 64f ? 64 : 256, out bool any); if (!any || q.washed <= 0f) return land;
        float rock = Mathf.Lerp(land, q.height, q.washed) + Svaberg.At(mx, mz, q, spacing <= cell ? 0f : spacing).surface; if (sites.world.rivers == null) return rock;
        var r = sites.world.rivers.At(mx, mz); return r.near ? Rivers.Ground(r, rock) : rock;      // the river has cut through this rock too
    }

    // What the svaberg is made with, between places some metres from each other
    Svaberg.Place Place(double px, double pz, int step, out bool any)
    {
        double u = px / step, v = pz / step; int i = (int)Math.Floor(u), j = (int)Math.Floor(v), ti = i >> 4, tj = j >> 4; var key = (step, ti, tj); if (!_rocks.TryGetValue(key, out var l)) l = AddRock(step, ti, tj);
        var r = l.Value; r.used = Interlocked.Increment(ref _clock); if (Thread.CurrentThread.ManagedThreadId == _main) r.main = Environment.TickCount | 1; any = r.any; if (!any) return default; float fx = (float)(u - i), fz = (float)(v - j); int n = kPlaces + 1, k = (j - tj * kPlaces) * n + i - ti * kPlaces; return SvabergPatch.Mix(SvabergPatch.Mix(r.at[k], r.at[k + 1], fx), SvabergPatch.Mix(r.at[k + n], r.at[k + n + 1], fx), fz);
    }
    Rock MakeRock(int step, int i, int j)
    {
        int n = kPlaces + 1; var r = new Rock { at = new Svaberg.Place[n * n] }; for (int b = 0; b < n; b++) for (int a = 0; a < n; a++) { var q = sites.RockAt(x + (i * (double)kPlaces + a) * step, z + (j * (double)kPlaces + b) * step); r.at[b * n + a] = q; r.any |= q.washed > 0f; } if (!r.any) r.at = null; return r;
    }

    // Forget what was not asked for in a long time
    void Tidy()
    {
        if (_tiles.Count + _rocks.Count < keeps || Interlocked.Exchange(ref _clearing, 1) != 0) return;
        try
        {
            var ages = new System.Collections.Generic.List<int>(); foreach (var p in _tiles) if (p.Value.IsValueCreated) ages.Add(p.Value.Value.used); foreach (var p in _rocks) if (p.Value.IsValueCreated) ages.Add(p.Value.Value.used); if (ages.Count < 2) return; ages.Sort(); int old = ages[ages.Count / 3];
            foreach (var p in _tiles) if (p.Value.IsValueCreated && p.Value.Value.used <= old && !Stays(p.Value.Value.main)) _tiles.TryRemove(p.Key, out _); foreach (var p in _rocks) if (p.Value.IsValueCreated && p.Value.Value.used <= old && !Stays(p.Value.Value.main)) _rocks.TryRemove(p.Key, out _);
        }
        finally { Interlocked.Exchange(ref _clearing, 0); }
    }
    public static bool Hard(SiteGround g) => g == SiteGround.Sandstone || g == SiteGround.Dolomite || g == SiteGround.Granite || g == SiteGround.DesertRock || g == SiteGround.Ice;

    // Which ground lies at a point, on the surface or under it: soil in the cracks of the svaberg, rock where it is steep as in WorldGround.shader, and rock under the soil
    public SiteGround KindAt(Vector3 p)
    {
        var f = FormAt(p.x, p.z, 0f, out float lx, out float lz, out float level, out float land); if (f != null) { var o = new Vector3(lx, p.y - level, lz); float g = f.Ground(lx, lz, land), r = f.Rock(o, land, 0.5f, out _); if (r < o.y - g && r < 1f) return f.Stone; if (f.Scree(lx, lz, g, land) && o.y > g - 3f) return f.kind == RockForm.Kind.Dolomite ? SiteGround.Scree : f.Stone; }
        float deep = Under(p.x, p.z) - p.y; var s = Around(p.x, p.z); if (s.main == SiteGround.Ice) return s.main;
        var q = Place(p.x, p.z, 4, out bool any); if (any && q.washed > 0.5f) { var r = Svaberg.At(x + p.x, z + p.z, q); return r.soil < 0.02f || deep > r.soil ? s.rock : r.gravel > 0.5f ? SiteGround.Scree : SiteGround.Soil; }
        if (Hard(s.main)) return s.main; float dx = Under(p.x + 1f, p.z) - Under(p.x - 1f, p.z), dz = Under(p.x, p.z + 1f) - Under(p.x, p.z - 1f); if (dx * dx + dz * dz > 4f * kWall * kWall || deep > s.soil + 0.1f) return s.rock; return s.main == SiteGround.Turf && deep > 0.2f ? SiteGround.Soil : s.main;
    }
    const float kWall = 1.04f;      // 46 degrees

    struct Site { public SiteGround main, rock; public float soil; } readonly ConcurrentDictionary<(int, int), Site> _kinds = new ConcurrentDictionary<(int, int), Site>();
    Site Around(float px, float pz)     // of the nearest of the places 4 m from each other, as in WorldGroundPaint
    {
        var key = (Mathf.RoundToInt(px / 4f), Mathf.RoundToInt(pz / 4f)); if (_kinds.TryGetValue(key, out var s)) return s; double mx = x + key.Item1 * 4.0, mz = z + key.Item2 * 4.0; var c = sites.At(mx, mz); s.main = c.ground; s.soil = c.soilDepth; float most = 0.01f;
        s.rock = sites.world.Layer(WorldData.Kind.Dolomite, mx, mz) > 0.5f ? SiteGround.Dolomite : sites.world.Layer(WorldData.Kind.Canyon, mx, mz) > 0.5f ? SiteGround.Sandstone : SiteGround.Granite; for (var g = SiteGround.Sandstone; g <= SiteGround.DesertRock; g++) if (c.grounds[g] > most) { most = c.grounds[g]; s.rock = g; }
        if (_kinds.Count > 5000) _kinds.Clear(); _kinds[key] = s; return s;
    }
    public int Kept => _tiles.Count + _rocks.Count;
}
