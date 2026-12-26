using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

// The parts of the water that answer to you.
//   Dig       lowers the ground; the water nearby runs into it (GemsFlow) and shows up in the same maps of still water everything else reads.
//   Disturb   a body in the water: it raises real waves round it, on a fine square of the surface that follows the camera (GemsWaterNormals.shader, pass 1).
//   the eye   under water: the surface seen from below, fog, shafts of sunlight, and the edge of the water, bubbles and drops on the lens (GemsUnder.shader).
public sealed partial class GemsWater
{
    public Shader splash;
    [Tooltip("How much water is thrown up.")]
    [Range(0f, 2f)] public float splashes = 1f;
    [Tooltip("How high the waves are that bodies make.")]
    [Range(0f, 2f)] public float wake = 1f;
    [Tooltip("How much the wind that blows round the camera (WindField) does to the small waves. 0 = they know nothing of it. In the dark of a cave there is none.")]
    [Range(0f, 2f)] public float wind = 1f;
    [Tooltip("Small waves on inland water that does not run, as a share of those on water that does. 0 = a mirror.")]
    [Range(0f, 1f)] public float restless = 1f;
    float Windy => wind * (1f - dark);
    [Tooltip("Height and length of the waves the wind raises on lakes and ponds, as a multiple of what has been measured on real ones.")]
    [Range(0f, 8f)] public float lakeWaves = 4f;

    // ---- what the wind does to the waves: it takes them some seconds to grow, and they run on when it drops. Without a WindField the sea is as `waves` says, and lakes have none.
    GemsWave[] _lake; readonly GemsWaveSettings _lakeLook = new GemsWaveSettings { medianLength = 3.2f, ampOverLen = 0.026f, steepness = 0.75f, spread = 32f, life = 14f, fade = 3f };   // 0.8 .. 6.4 m
    GemsWaveSettings _seaLook; float _blown = -1f; Vector2 _blowTo = Vector2.right; readonly Vector4[] _la = new Vector4[GemsWaves.BigCount], _lb = new Vector4[GemsWaves.BigCount], _ld = new Vector4[GemsWaves.BigCount];
    static readonly int kLa = Id("_GemsLakeA"), kLb = Id("_GemsLakeB"), kLd = Id("_GemsLakeD"), kBlow = Id("_GemsBlow"), kWindIs = Id("_WindGlobal"), kWindOver = Id("_WindOrigin");
    public float Blown => Mathf.Max(_blown, 0f);   // m/s: the wind as the waves have it by now
    float LakeGrowth => lakeWaves * GemsWaves.Fetch * Blown;
    void Blow(float dt)
    {
        bool known = Windy > 0f && Shader.GetGlobalVector(kWindOver).w > 0f; Vector2 now = known ? (Vector2)Shader.GetGlobalVector(kWindIs) : Vector2.zero; float fast = now.magnitude * Mathf.Min(Windy, 1f);
        if (!known) _blown = -1f; else _blown = _blown < 0f ? fast : Mathf.Lerp(fast, _blown, Mathf.Exp(-dt / (fast > _blown ? 5f : 11f)));
        if (fast > 0.3f) { _blowTo = Vector2.Lerp(_blowTo, now.normalized, dt <= 0f ? 1f : 1f - Mathf.Exp(-dt / 6f)); _blowTo = _blowTo.sqrMagnitude > 1e-3f ? _blowTo.normalized : now.normalized; }
        _lakeLook.windAngle = Mathf.Atan2(_blowTo.y, _blowTo.x) * Mathf.Rad2Deg;
        _seaLook ??= new GemsWaveSettings(); _seaLook.steepness = waves.steepness; _seaLook.fade = waves.fade; _seaLook.ampOverLen = waves.ampOverLen * SeaShare(_blown);
    }
    // The sea as it is set up belongs to a wind of 4 m/s. Without wind a low swell is left.
    static float SeaShare(float blown) => blown < 0f ? 1f : blown < 4f ? Mathf.Lerp(0.25f, 1f, blown / 4f) : Mathf.Min(Mathf.Pow(blown / 4f, 0.65f), 2.2f);
    GemsWaveSettings SeaLook => _seaLook ?? waves;
    // As LakePeak in GemsWater.shader.
    float LakePeak(Vector2 p, float level)
    {
        float deep = level - GroundAt(p), share = 1f - GemsWaves.Open(level - seaLevel); if (LakeGrowth <= 0f || deep <= 0.02f || share <= 0f) return 0f; float fetch = 0f, wet = 1f, was = 0f;
        foreach (float far in GemsWaves.Upwind)
        {
            if (wet <= 0.01f) break; Vector2 o = p - _blowTo * far; Vector2 l = LevelsAt(o, out _); float there = Above(p) && Mathf.Abs(l.y - level) < Mathf.Abs(l.x - level) ? l.y : l.x;
            wet *= Mathf.SmoothStep(0f, 1f, (there - GroundAt(o) - 0.02f) / 0.38f) * Mathf.SmoothStep(0f, 1f, (0.5f - Mathf.Abs(there - level)) / 0.3f); fetch += wet * (far - was); was = far;
        }
        CellOf(p, out float x, out float z); int q = Mathf.Clamp(Mathf.RoundToInt(z), 0, _n - 1) * _n + Mathf.Clamp(Mathf.RoundToInt(x), 0, _n - 1); float run = new Vector2(Mathf.HalfToFloat(_fl[q * 4]), Mathf.HalfToFloat(_fl[q * 4 + 1])).magnitude;
        return Mathf.Min(LakeGrowth * Mathf.Sqrt(fetch), deep * 5f) * share * (1f - Mathf.SmoothStep(0f, 1f, (run - 0.3f) / 0.9f));
    }
    float LakeWave(Vector2 p, float level) { if (_lake == null) return 0f; float peak = LakePeak(p, level); return peak <= 0.3f ? 0f : GemsWaves.HeightAt(_lake, _lakeLook, p, _ => 1f, peak); }

    [Tooltip("How hard the sea beats on rocks and cliffs.")]
    [Range(0f, 2f)] public float slop = 1f;

    [Tooltip("How hard the sun's own reflection in the water blinds.")]
    [Range(0f, 3f)] public float glare = 1f;
    [Tooltip("How fast running water cuts into ground that has been dug open, and into what lies below it.")]
    [Range(0f, 3f)] public float erosion = 1f;
    public Func<Vector2, float> rough;   // Manning's n of the bed (null: sand everywhere). A stream runs as deep as its bed holds it back
    [Serializable] public struct Spring { public Vector2 at; public float radius, gives; }   // m, m3/s
    [Tooltip("What feeds the pools and streams. They are water like any other: dig, and they run another way.")]
    public Spring[] springs = Array.Empty<Spring>();
    public Func<Vector2, bool> leaves;   // where inland water leaves the place, at the level it stands at there (null: nowhere)
    public Func<Vector2, float> soft;   // how easily the ground gives: 0 rock .. 1 sand (null: all the same)

    [Header("Under water")]
    public Shader under;
    [Tooltip("How far you see (m), at sea and in pools and streams.")]
    [Range(2f, 60f)] public float sight = 22f;
    [Tooltip("Under fresh water: how fast red, green and blue go, one against the other. The one that goes slowest gives the water its colour.")]
    public Vector3 freshDim = new Vector3(1.5f, 0.85f, 1.05f);
    [Range(2f, 60f)] public float freshSight = 12f;
    [Tooltip("The sun's shafts.")]
    [Range(0f, 3f)] public float shafts = 1f;
    [Tooltip("The edge of the water on the lens, bubbles going in, drops coming out.")]
    public bool lens = true;

    const float kNearHalf = 8f, kNearEdge = 0.1f, kDeepest = 9f, kHighest = 6f;
    const int kStir = 512, kPage = 64; const float kStirCell = 0.05f, kStirStep = 1f / 60f, kStirSpeed = 2.2f, kHaste = 4f, kSteady = 1f;   // dug ground fills kHaste times faster than it would, then runs on at kSteady

    static readonly int kNear = Id("_GemsNear"), kWindy = Id("_GemsWindy"), kRestless = Id("_GemsRestless"), kStirMap = Id("_GemsStir"), kStirRect = Id("_GemsStirRect"), kStirBy = Id("_GemsStirStep"), kWas = Id("_GemsWas"), kIs = Id("_GemsIs"), kTall = Id("_GemsTall"), kBodies = Id("_GemsBodies"), kDrips = Id("_GemsDrips"), kDripCount = Id("_GemsDripCount"), kWake = Id("_GemsWake"), kWalls = Id("_GemsWalls"),
        kEye = Id("_GemsEye"), kDim = Id("_GemsDim"), kDeepColour = Id("_GemsDeep"), kShafts = Id("_GemsShafts"), kShaftTime = Id("_GemsShaftTime"), kShaftMap = Id("_GemsShaftMap"), kShaftRect = Id("_GemsShaftRect"), kLens = Id("_GemsLens"), kLensMore = Id("_GemsLensMore");
    const string kUnderPass = "UniversalForwardOnly";

    // ---- the maps, kept here too so that they can change
    int _n; float _cell; Vector2[] _gd, _lv; ushort[] _fl; float[] _stony, _base, _rock, _dug; bool[] _live, _dirty, _patched, _up; int[] _show; int _tiles;
    GemsErosion _wear; float _wearDue, _hurry; readonly Queue<int> _reshaped = new Queue<int>();
    GemsFlow _run; float _runDue, _showDue; bool _anyDirty; int _stage; readonly Texture2D[] _stageG = new Texture2D[kStages], _stageL = new Texture2D[kStages], _stageF = new Texture2D[kStages]; const int kStages = 6;   // in turn: writing to one the GPU still reads from would make it wait

    void Keep(int n, float size, Vector2[] ground, Vector2[] levels, ushort[] flow, float[] bare)
    {
        _n = n; _cell = size / n; _gd = ground; _lv = levels; _fl = flow; _stony = new float[n * n]; for (int q = 0; q < _stony.Length; q++) _stony[q] = Mathf.HalfToFloat(flow[q * 4 + 2]); _base = bare; _rock = new float[n * n]; _dug = new float[n * n]; _new = new bool[n * n]; _anyNew = false; _live = new bool[n * n]; _up = new bool[n * n]; var bed = new bool[n * n];
        var source = new float[n * n]; var g = new float[n * n];
        for (int j = 0, q = 0; j < n; j++)
            for (int i = 0; i < n; i++, q++)
            {
                g[q] = bare[q]; _rock[q] = ground[q].y; bool above = Above(Middle(i, j)) && levels[q].y > bare[q];
                float level = above ? levels[q].y : levels[q].x; bool wet = level > bare[q]; bool out_ = wet && !Sea(level) && (Held(i, j) || leaves != null && leaves(Middle(i, j))); source[q] = out_ ? level : wet && Sea(level) ? seaLevel : float.NaN;   // the sea never runs dry
                _up[q] = above; bed[q] = wet && !Sea(level) && !out_; _live[q] = above || !Sea(levels[q].x);
            }
        var give = new float[n * n]; if (soft == null) Array.Fill(give, 1f); else Rows(n, j => { for (int i = 0; i < n; i++) give[j * n + i] = soft(Middle(i, j)); });
        _run = new GemsFlow(n, _cell, g, source); _wear = new GemsErosion(_run, bare, _dug, give, bed); _edge0 = new GemsFalls(_run, new Vector2(_groundRect.x, _groundRect.y));
        if (rough != null) Rows(n, j => { for (int i = 0; i < n; i++) if (bed[j * n + i]) _run.rough[j * n + i] = rough(Middle(i, j)); });
        for (int q = 0; q < n * n; q++) if (bed[q]) _run.Begin(q, (_up[q] ? levels[q].y : levels[q].x) - bare[q], new Vector2(Mathf.HalfToFloat(flow[q * 4]), Mathf.HalfToFloat(flow[q * 4 + 1])));
        var fed = new List<GemsFlow.Spring>();
        foreach (var f in springs)
        {
            int from = fed.Count; for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) if (bed[j * n + i] && (Middle(i, j) - f.at).sqrMagnitude < f.radius * f.radius) fed.Add(new GemsFlow.Spring { cell = j * n + i });
            for (int k = from; k < fed.Count; k++) fed[k] = new GemsFlow.Spring { cell = fed[k].cell, gives = f.gives / (fed.Count - from) };
        }
        _run.springs = fed.ToArray(); _lipGave = 0f; _reshaped.Clear(); _hurry = _wearDue = 0f; _show = new int[_run.blocks * _run.blocks]; _patched = new bool[_show.Length];
        _sight = new GemsSight(n, _cell, new Vector2(_groundRect.x, _groundRect.y), seaLevel); _sight.LookAll(ground, levels);
        _tiles = (n + kPage - 1) / kPage; _dirty = new bool[_tiles * _tiles];
        Texture2D Stage(TextureFormat f) => new Texture2D(kPage, kPage, f, false, true) { hideFlags = HideFlags.HideAndDontSave };
        for (int k = 0; k < kStages; k++) { _stageG[k] = Stage(TextureFormat.RGFloat); _stageL[k] = Stage(TextureFormat.RGFloat); _stageF[k] = Stage(TextureFormat.RGBAHalf); }
    }
    bool Sea(float level) => Mathf.Abs(level - seaLevel) <= 0.02f;
    // The level of the inland water that stands over a cell, NaN = none.
    float Bed(int q) { float d = _run.depth[q]; return d > 0f && !_run.IsSource(q) ? _base[q] + d : float.NaN; }
    Vector2 Middle(int i, int j) => new Vector2(_groundRect.x + (i + 0.5f) * _cell, _groundRect.y + (j + 0.5f) * _cell);
    bool Shaped(int q) => _dug[q] > 0.01f || _dug[q] < -0.4f || _new[q];   // by someone, not by what the water lays down
    bool Above(Vector2 p) => (p.x - lip.x) * lip.z + (p.y - lip.y) * lip.w > 0f;
    void CellOf(Vector2 p, out float x, out float z) { x = (p.x - _groundRect.x) / _cell - 0.5f; z = (p.y - _groundRect.y) / _cell - 0.5f; }

    // ---- digging
    // How far the ground at p has been dug down (m). Smooth: no corners of cells in it.
    public float Dug(Vector2 p)
    {
        if (_dug == null) return 0f;
        CellOf(p, out float x, out float z); int i = Mathf.RoundToInt(x), j = Mathf.RoundToInt(z); if (i < 1 || j < 1 || i >= _n - 1 || j >= _n - 1) return 0f;
        float a = x - i, b = z - j, sum = 0f;
        for (int v = -1; v <= 1; v++) for (int u = -1; u <= 1; u++) { float d = _dug[(j + v) * _n + i + u]; if (d != 0f) sum += d * Spline(a, u) * Spline(b, v); }
        return sum;
    }
    static float Spline(float t, int i) => i == 0 ? 0.75f - t * t : 0.5f * (0.5f + i * t) * (0.5f + i * t);

    // The ground as it is now.
    public float GroundAt(Vector2 p) => Rebedded(p, out float g) ? g : _height(p) - Dug(p);
    bool Rebedded(Vector2 p, out float g)
    {
        g = 0f; if (!_anyNew) return false; CellOf(p, out float x, out float z); int i = Mathf.FloorToInt(x), j = Mathf.FloorToInt(z); if (i < 0 || j < 0 || i >= _n - 1 || j >= _n - 1) return false;
        int q = j * _n + i; if (!_new[q]) return false; x -= i; z -= j; g = Mathf.Lerp(Mathf.Lerp(_base[q], _base[q + 1], x), Mathf.Lerp(_base[q + _n], _base[q + _n + 1], x), z) - Dug(p); return true;
    }

    // Digging in rock, which someone else keeps: they say where, read the bed again there (GemsRebed, on any thread) and give it back. No soft edges: it may be a tunnel.
    bool[] _new; bool _anyNew;
    public GemsRebed Rebed(Bounds b)
    {
        const int more = 12; Finish(); CellOf(new Vector2(b.min.x, b.min.z), out float x, out float z); int x0 = Mathf.Max(Mathf.FloorToInt(x), more + 1), z0 = Mathf.Max(Mathf.FloorToInt(z), more + 1);
        CellOf(new Vector2(b.max.x, b.max.z), out x, out z); int x1 = Mathf.Min(Mathf.CeilToInt(x), _n - more - 2), z1 = Mathf.Min(Mathf.CeilToInt(z), _n - more - 2); if (x1 <= x0 || z1 <= z0) return null;
        return new GemsRebed(_run.ground, _run.depth, _n, x0, z0, x1 - x0 + 1, z1 - z0 + 1, more, Middle(0, 0), _cell, b, _storey) { era = _era };
    }
    public bool Lay(GemsRebed r)   // false: the square has moved on since it was asked for, ask again
    {
        const int rim = 3; if (r == null || r.n != _n) return true; Finish(); if (r.era != _era) return false; bool any = r.Both; var had = _storey; var was = GemsStorey.Before(r, _run, ref _storey); if (_storey != had) OpenStorey();
        for (int k = 0; k < r.floor.Length; k++)
        {
            int q = (r.z0 + k / r.w) * _n + r.x0 + k % r.w; if (Mathf.Abs(r.floor[k] - _run.ground[q]) < 0.01f) continue; any = true; _base[q] = _rock[q] = r.floor[k]; _dug[q] = 0f; _run.ground[q] = r.floor[k];
        }
        if (_storey != null && _storey.Holds(r)) _storey.Take(r, was);
        if (!any) return true; Reshore(_run.ground[(r.z0 + r.h / 2) * _n + r.x0 + r.w / 2]); _anyNew = true; _hurry = 3f; _changed = true; int x0 = r.x0 - rim, z0 = r.z0 - rim, x1 = r.x0 + r.w - 1 + rim, z1 = r.z0 + r.h - 1 + rim;
        for (int j = z0; j <= z1; j++) for (int i = x0; i <= x1; i++) { int q = j * _n + i; _new[q] = true; Mapped(q); Dirty(i, j); }
        _run.Changed(x0, z0, x1, z1); Wake(x0, z0, x1, z1); return true;
    }

    // Take `metres` out of the ground round p (below 0: build it up, to kHighest over what it was). Whoever draws the ground redraws it within radius + 1 m.
    public void Dig(Vector2 p, float radius, float metres)
    {
        Finish(); CellOf(p, out float x, out float z); int r = Mathf.CeilToInt(radius / _cell), i0 = Mathf.RoundToInt(x), j0 = Mathf.RoundToInt(z);
        if (i0 < r + 4 || j0 < r + 4 || i0 >= _n - r - 4 || j0 >= _n - r - 4) return;
        for (int j = j0 - r; j <= j0 + r; j++)
            for (int i = i0 - r; i <= i0 + r; i++)
            {
                float l = ((i - x) * (i - x) + (j - z) * (j - z)) * _cell * _cell / (radius * radius); if (l >= 1f) continue;
                int q = j * _n + i; _dug[q] = Mathf.Clamp(_dug[q] + metres * (1f - l) * (1f - l), metres < 0f ? Mathf.Min(_dug[q], -kHighest) : -1e3f, kDeepest);
            }
        Dugout(i0, j0, r + 1);
    }

    // Into a slope or a wall: whatever stands inside the ball round `at` comes down to the ball's underside, but not below `floor`. The ground is one height at each place,
    // so what stands above the hole comes down with it: a cutting, not a tunnel.
    public void Cut(Vector3 at, float radius, float floor, float metres)
    {
        Finish(); CellOf(new Vector2(at.x, at.z), out float x, out float z); int r = Mathf.CeilToInt(radius / _cell), i0 = Mathf.RoundToInt(x), j0 = Mathf.RoundToInt(z);
        if (i0 < r + 4 || j0 < r + 4 || i0 >= _n - r - 4 || j0 >= _n - r - 4) return;
        for (int j = j0 - r; j <= j0 + r; j++)
            for (int i = i0 - r; i <= i0 + r; i++)
            {
                float l = ((i - x) * (i - x) + (j - z) * (j - z)) * _cell * _cell / (radius * radius); if (l >= 1f) continue;
                int q = j * _n + i; float down = Mathf.Min(_base[q] - Mathf.Max(at.y - radius * Mathf.Sqrt(1f - l), floor), kDeepest), left = down - _dug[q]; if (left <= 0f) continue;
                _dug[q] += Mathf.Min(left, metres * (1f + 0.9f * left) * Mathf.Min(1f, 2.5f * (1f - l)));   // a high wall comes down faster
            }
        Dugout(i0, j0, r + 1);
    }

    // The ground within r cells of a place has changed: the maps, and the water on it.
    void Dugout(int i0, int j0, int r)
    {
        _hurry = 3f; _changed = true; Reshore(_run.ground[j0 * _n + i0]);
        for (int j = j0 - r; j <= j0 + r; j++)
            for (int i = i0 - r; i <= i0 + r; i++)
            {
                int q = j * _n + i; _run.ground[q] = _base[q] - Dug(Middle(i, j)); Mapped(q); Dirty(i, j);
            }
        _run.Changed(i0 - r, j0 - r, i0 + r, j0 + r); Wake(i0 - r, j0 - r, i0 + r, j0 + r);
    }
    void Mapped(int q) { float g = _run.ground[q]; _fl[q * 4 + 3] = Mathf.FloatToHalf(Mathf.Max(_base[q] - g, 0f)); _gd[q] = new Vector2(g, _rock[q] > _base[q] + 0.02f ? _rock[q] : g); }

    // The water and what it wears away are worked out on a thread of their own, between one frame and the next (not the thread pool: long work there has crashed Mono here).
    // It also writes the maps, and looks for falls and for what stands in the way of a stream. Within a frame's Tick it rests: from Finish() at the start to Begin() at the end all is the main
    // thread's. Elsewhere: Finish() before changing _run, _wear, _dug or the ground. Reading a height or a level from the maps meanwhile is fine: it is the old one or the new one.
    System.Threading.Thread _hand; readonly System.Threading.AutoResetEvent _begin = new System.Threading.AutoResetEvent(false), _ended = new System.Threading.AutoResetEvent(false);
    bool _busy; volatile bool _quit; int _steps, _ticks; float _strength; bool _look, _showing; readonly List<int> _bare0 = new List<int>(); Exception _trouble; readonly HashSet<int> _worn = new HashSet<int>();
    void Hand()
    {
        while (true)
        {
            _begin.WaitOne(); if (_quit) return;
            try
            {
                for (int k = 0; k < _steps; k++) { _run.Step(1f / 60f); StepStorey(1f / 60f); }
                for (int k = 0; k < _ticks; k++) { _wear.Step(_strength); foreach (int c in _wear.changed) { if (_worn.Add(c)) _show[c] = 20; } }
                Shown(); ShowStorey(); if (_look) LookStorey(); if (_look) for (int k = 0; k < _show.Length; k++) if (_show[k] > 0) { _edge0.Look(k); FindHits(k); }
                if (_unlooked.Count > 0) LookAhead(); Carry();
            }
            catch (Exception e) { _trouble = e; }
            _ended.Set();
        }
    }
    void Begin(int steps, int ticks)
    {
        if (_hand == null) { _quit = false; _hand = new System.Threading.Thread(Hand) { IsBackground = true, Name = "Gems water" }; _hand.Start(); }
        _steps = steps; _ticks = ticks; _strength = erosion; _busy = true; _begin.Set();
    }
    void Finish() { if (!_busy) return; _ended.WaitOne(); _busy = false; if (_trouble != null) { Debug.LogException(_trouble, this); _trouble = null; } Arrive(); }
    void Dismiss() { Finish(); if (_hand == null) return; _quit = true; _begin.Set(); _hand.Join(); _hand = null; }

    // What the water has done to its bed goes into the maps.
    void Worn()
    {
        const int s = GemsFlow.Block;
        foreach (int k in _worn)
        {
            int x0 = k % _run.blocks * s, z0 = k / _run.blocks * s; if (!_reshaped.Contains(k)) _reshaped.Enqueue(k);
            for (int j = z0; j < Mathf.Min(z0 + s, _n); j++) for (int i = x0; i < Mathf.Min(x0 + s, _n); i++) Mapped(j * _n + i);
            Dirty(x0, z0);   // a page holds whole blocks
        }
        _worn.Clear();
    }
    // A square of ground the water has reshaped since it was last asked for: its middle and half its side. Whoever draws the ground redraws it. False: no more.
    public bool Reshaped(out Vector2 middle, out float half)
    {
        const int s = GemsFlow.Block; middle = default; half = (0.5f * s + 1f) * _cell; if (_reshaped.Count == 0) return false;
        int k = _reshaped.Dequeue(); middle = Middle(k % _run.blocks * s, k / _run.blocks * s) + Vector2.one * (0.5f * (s - 1) * _cell); return true;
    }

    void Wake(int x0, int z0, int x1, int z1)
    {
        const int s = GemsFlow.Block;
        for (int b = z0 / s; b <= z1 / s; b++) for (int a = x0 / s; a <= x1 / s; a++) _show[b * _run.blocks + a] = 20;
    }
    void Dirty(int i, int j) { _dirty[j / kPage * _tiles + i / kPage] = true; _anyDirty = true; }

    // False: the thread is still at it. Then this frame goes on without: what is ready is shown the next time, and a computer that cannot keep up gets slower water, not fewer frames.
    bool StepRun(float dt)
    {
        _runDue = Mathf.Min(_runDue + dt, 0.05f); _wearDue = Mathf.Min(_wearDue + dt, 0.07f); _hurry -= dt; _restDue += dt;
        if (_busy && !_ended.WaitOne(0)) return false;
        if (_busy) { _ended.Set(); Finish(); } Worn(); foreach (int k in _bare0) Cover(k); _bare0.Clear(); StepFalls(_restDue); _showDue += _restDue; _restDue = 0f; return true;
    }
    float _restDue;
    // The last of the frame: the thread goes on.
    void Onward()
    {
        int steps = Mathf.FloorToInt(_runDue * 60f + 1e-3f), ticks = Mathf.FloorToInt(_wearDue / GemsErosion.Tick + 1e-3f);
        _runDue -= steps / 60f; _wearDue -= ticks * GemsErosion.Tick; if ((_run.Moving || _showing || _storey != null && _storey.Moving || _unlooked.Count > 0 || _next != null && _next.carries) && steps + ticks > 0) Begin(steps * (int)(_hurry > 0f ? kHaste : kSteady), ticks);
    }
    void Shown()
    {
        if (_showDue < 0.015f) return;
        _showDue = 0f; int turns = _hurry > 0f ? 1 : 4; _showTurn++;   // a stream that has found its way changes slowly: a quarter of it a frame
        _showing = false;
        for (int k = 0; k < _show.Length; k++)
        {
            if (_run.Awake(k)) _show[k] = 20;   // a little longer than it moves: what is shown trails what is worked out
            if (_show[k] == 0) continue; _showing = true;
            if ((k + k / _run.blocks * 2 + _showTurn) % turns != 0) continue;   // neighbours not together
            _show[k] = Mathf.Max(_show[k] - turns, 0); Show(k, turns == 1 ? 0.35f : 0.82f);
        }
    }

    // ---- waterfalls: wherever running water goes over an edge, as wide and as strong as the water that does (GemsFalls). The one of the lab is there from the start.
    GemsFalls _edge0; float _fallsDue, _lipGave; readonly List<GemsFall> _falls = new List<GemsFall>(); GemsFall _first; const int kFalls = 6;
    // The fall at `lip`: it stays where it is, only its strength and height follow the water.
    public GemsFall First(Vector3 at, Vector2 outward, float width, float drop, float speed)
    {
        _first = NewFall(true); _first.Set(new GemsFalls.Fall { lip = at, outward = outward, width = width, drop = drop, speed = speed, gives = 1f }, 1f); _lipGave = OverLip(); for (int k = 0; k < _show.Length; k++) FindHits(k); return _first;
    }
    GemsFall NewFall(bool upper = false, bool over = false) { var go = new GameObject("Waterfall") { hideFlags = HideFlags.DontSave }; go.transform.SetParent(transform, false); var f = go.AddComponent<GemsFall>(); f.over = over; f.Build(this, over ? _overFallMat : _fallMat, upper); return f; }
    float OverLip()   // m3/s that leave the upper storey between the shoulders of the lip
    {
        Vector2 back = new Vector2(lip.z, lip.w), side = new Vector2(-back.y, back.x); float sum = 0f;
        for (float x = -falls.x; x <= falls.x; x += _cell)
        {
            CellOf(new Vector2(lip.x, lip.y) + back * (2f * _cell) + side * x, out float a, out float b); int q = Mathf.RoundToInt(b) * _n + Mathf.RoundToInt(a);
            sum += Mathf.Max(-Vector2.Dot(_run.Current(q), back), 0f) * _run.depth[q] * _cell;
        }
        return sum;
    }
    // The water that falls free is worked out as if it ran down the wall. There the sheet shows it, so the surface does not. How much of a place is behind a sheet, 0..1:
    struct Veil { public Vector2 lip, way; public float up, half, speed, strong; } readonly Veil[] _veils = new Veil[kFalls + 1]; int _veiled;
    float Behind(int q)
    {
        int col = q % _n; if (col == 0 || col == _n - 1 || q < _n || q >= _n * (_n - 1)) return 0f;
        var g = _run.ground; float steep = Mathf.Max(Mathf.Abs(g[q + 1] - g[q - 1]), Mathf.Abs(g[q + _n] - g[q - _n])) / (2f * _cell); if (steep < 0.7f) return 0f;   // a pool behind the fall is level: that stays
        // It is the water that has to go down steeply, not only the ground: beside an overhang the ground's map jumps to the top of the rock, and the still water along that wall is no trickle
        float top = _run.Level(q); steep = Mathf.Min(steep, (top - Mathf.Min(Mathf.Min(_run.Level(q - 1), _run.Level(q + 1)), Mathf.Min(_run.Level(q - _n), _run.Level(q + _n)))) / _cell); if (steep < 0.7f) return 0f;
        // the last trickle down a wall only wets it
        float most = Mathf.SmoothStep(0f, 1f, steep - 1.2f) * (1f - Mathf.SmoothStep(0f, 1f, (_run.Current(q).magnitude * _run.depth[q] - 0.015f) * 30f)); if (_veiled == 0) return most;
        Vector2 at = Middle(q % _n, q / _n);
        for (int k = 0; k < _veiled; k++)
        {
            ref var v = ref _veils[k]; if (v.strong <= 0f || v.speed <= 0f) continue; Vector2 d = at - v.lip; float out_ = Vector2.Dot(d, v.way), x = Mathf.Abs(v.way.x * d.y - v.way.y * d.x); if (out_ < -0.6f || out_ > 6f || x > v.half + 1f) continue;
            float t = Mathf.Max(out_, 0f) / v.speed, gap = v.up - 4.905f * t * t - _run.Level(q);
            most = Mathf.Max(most, v.strong * Mathf.SmoothStep(0f, 1f, (gap - 0.12f) * 3f) * Mathf.SmoothStep(0f, 1f, (v.half + 1f - x) * 1.6f) * Mathf.SmoothStep(0f, 1f, (steep - 0.7f) * 1.6f));
        }
        return most;
    }
    void Veils()
    {
        for (int k = 0; k <= kFalls; k++)
        {
            ref var v = ref _veils[k]; Veil now = default;
            var one = k < _falls.Count ? _falls[k] : k == kFalls ? _first : null; if (one != null) { var f = one.Shape; now = new Veil { lip = new Vector2(f.lip.x, f.lip.z), way = f.outward, up = f.lip.y, half = 0.5f * f.width, speed = f.speed, strong = Mathf.SmoothStep(0f, 1f, one.Strength * 3f) }; }
            if (Mathf.Abs(now.strong - v.strong) > 0.02f || (now.lip - v.lip).magnitude > 0.1f)
                { foreach (var w in new[] { v, now }) if (w.strong > 0f) { CellOf(w.lip, out float x, out float z); int r = Mathf.CeilToInt((w.half + 4f) / _cell); Wake(Mathf.Max((int)x - r, 0), Mathf.Max((int)z - r, 0), Mathf.Min((int)x + r, _n - 1), Mathf.Min((int)z + r, _n - 1)); _showing = true; } }
            else now = v;
            v = now;
        }
        _veiled = _first != null ? kFalls + 1 : _falls.Count;
    }
    void StepFalls(float dt)
    {
        Veils();
        _look = false; if (!_run.Moving && _fallsDue <= 0f) return;
        _fallsDue += dt; if (_fallsDue < 0.2f) return;
        _fallsDue = _run.Moving ? 1e-4f : 0f;   // once more after it has come to rest
        _look = true; _edge0.Gather(); if (_storey != null && _storey.Any) { _overEdge.Gather(); _storey.Looked(); } int lower = _edge0.found.Count; if (_overEdge != null) _edge0.found.AddRange(_overEdge.found);   // from what it saw last time; it looks again now
        if (_first != null) { float share = _lipGave > 0f ? Mathf.Clamp01(OverLip() / _lipGave) : 1f; _first.Aim(share); float up = LevelsAt(new Vector2(lip.x, lip.y) + new Vector2(lip.z, lip.w) * (1.5f * _cell), out _).y; if (Mathf.Abs(up - _first.Lip.y) < 0.6f) _first.Stand(up); }
        foreach (var f in _falls) f.kept = false;
        for (int at = 0; at < _edge0.found.Count; at++)
        {
            var e = _edge0.found[at]; bool over = at >= lower; if (!over && _first != null && (new Vector2(e.lip.x, e.lip.z) - new Vector2(lip.x, lip.y)).magnitude < falls.x + 0.6f) continue;
            GemsFall best = null; float near = 2f; foreach (var f in _falls) { float d = (f.Lip - e.lip).magnitude; if (!f.kept && f.over == over && d < near) { near = d; best = f; } }
            if (best == null) { if (_falls.Count >= kFalls) continue; _falls.Add(best = NewFall(false, over)); best.Set(e, 0f); }
            best.kept = true; best.Move(e); best.Aim(Mathf.Clamp01(e.gives / e.width / 0.35f));
        }
        for (int i = _falls.Count - 1; i >= 0; i--) { if (_falls[i].kept) continue; _falls[i].Aim(0f); if (_falls[i].Gone) { Kill(_falls[i].gameObject); _falls.RemoveAt(i); } }
        if (_falls.Exists(f => !f.kept)) _fallsDue = 1e-4f;
    }

    // Put one block's water into the maps. Beside the water the level goes on a few cells under the ground: so its edge is where two smooth surfaces meet, not a cell's.
    const int kWin = GemsFlow.Block + 6; int _showTurn; readonly float[] _winLevel = new float[kWin * kWin]; readonly float[] _winHas = new float[kWin * kWin]; readonly bool[] _winSeam = new bool[kWin * kWin]; readonly byte[] _win = new byte[kWin * kWin];   // the block and 3 cells round it: 0 dry, 1 dry and dug, 2 running water, 3 a source
    static readonly float[] kWeights = Weights();
    static float[] Weights() { var w = new float[49]; for (int v = -3, k = 0; v <= 3; v++) for (int u = -3; u <= 3; u++, k++) { float a = 1f / (0.5f + u * u + v * v); w[k] = a * a; } return w; }
    const float kFull = 0.006f;   // m: with this much water a place counts as wet
    void Ease(int k, float to, float share) { float was = Mathf.HalfToFloat(_fl[k]); _fl[k] = Mathf.FloatToHalf(Mathf.Abs(to - was) < 1e-3f ? to : Mathf.Lerp(was, to, share)); }
    void Show(int block, float share)
    {
        const int s = GemsFlow.Block; int x0 = Mathf.Max(block % _run.blocks * s, 3), z0 = Mathf.Max(block / _run.blocks * s, 3), x1 = Mathf.Min(block % _run.blocks * s + s, _n - 3), z1 = Mathf.Min(block / _run.blocks * s + s, _n - 3);
        bool some = false; var f = _run;
        for (int j = z0 - 3, w = 0; j < z1 + 3; j++)
        {
            w = (j - z0 + 3) * kWin;
            for (int i = x0 - 3, o = j * _n + i; i < x1 + 3; i++, o++, w++)
            {
                float d = f.depth[o], bed = f.ground[o]; bool src = f.IsSource(o); int c = _storey == null ? -1 : _storey.Seam(o); _winSeam[w] = c >= 0; if (c >= 0) { d = _storey.flow.depth[c]; bed = _storey.flow.ground[c]; }
                if (src || d > GemsFlow.Film) { _win[w] = src ? (byte)3 : (byte)2; _winLevel[w] = bed + d; _winHas[w] = src ? 1f : Mathf.SmoothStep(0f, 1f, d / kFull) * (c >= 0 ? 1f : 1f - Behind(o)); } else _win[w] = Shaped(o) ? (byte)1 : (byte)0;
            }
        }
        for (int j = z0; j < z1; j++)
            for (int i = x0; i < x1; i++)
            {
                int q = j * _n + i, m = (j - z0 + 3) * kWin + i - x0 + 3; bool source = _win[m] == 3, wet = _win[m] == 2; int c0 = _storey == null ? -1 : _storey.Seam(q); float deep = c0 >= 0 ? _storey.flow.depth[c0] : f.depth[q], level = 0f, full = wet ? Mathf.SmoothStep(0f, 1f, (deep - GemsFlow.Film) / (kFull - GemsFlow.Film)) * (c0 >= 0 ? 1f : 1f - Behind(q)) : 0f;
                if (full >= 1f) level = _winLevel[m];
                else   // the last millimetres sink into the ground little by little: a cell that is now wet, now dry must not show
                {
                    float sum = 0f, of = 0f, bed = c0 >= 0 ? _storey.flow.ground[c0] : f.ground[q]; bool loose = Shaped(q), over = c0 < 0 && _storey != null && _storey.Cell(q) >= 0;
                    for (int v = 0, c = m - 3 * kWin - 3, k = 0; v < 7; v++, c += kWin - 7)
                        for (int u = 0; u < 7; u++, c++, k++)
                        {
                            byte is_ = _win[c]; if (is_ < 2) { loose |= is_ == 1; continue; }
                            if (c0 >= 0 ? _winLevel[c] < bed - 1.5f : _winSeam[c] && (over || _winLevel[c] > bed + 1.5f)) continue;   // of two waters over each other: the other one
                            float w = kWeights[k] * _winHas[c]; sum += w * _winLevel[c]; of += w; loose |= is_ == 2;
                        }
                    if (of < 1e-5f) of = 0f;
                    if (!loose) { if (_live[q] && !source) level = f.ground[q] - 0.5f; else continue; }
                    else if (source) continue;
                    else level = Mathf.Min(of > 0f ? sum / of : _still(Middle(i, j)).level, f.ground[q] - (of > 0f ? 0.02f + 0.16f * Mathf.Max(Mathf.Pow(of, -0.25f) - 1f, 0f) : _dug[q] <= 0.01f ? 0.02f : 0.5f));
                    if (wet) level = Mathf.Lerp(level, _winLevel[m], full);   // deeper down the further from the water: damp sand fades out, with no edge of cells
                }
                float had = _up[q] ? _lv[q].y : _lv[q].x; bool was = _live[q]; _live[q] = true; float calm = share * Mathf.Lerp(0.2f, 1f, Mathf.Clamp01(deep * 20f)); if (was) level = Mathf.Lerp(had, level, calm);
                Vector2 now = _up[q] ? new Vector2(level - 0.03f, level) : new Vector2(level, _lv[q].y);   // the lower storey comes up under the upper one: never at the same height, or both would show
                if (!_up[q] && (wet || Shaped(q)) && now.y > f.ground[q] - 1f && now.y > now.x - 0.05f) now.y = Mathf.Min(f.ground[q], now.x) - 1f;   // here the lower storey has it
                _lv[q] = now; some = true; Dirty(i, j);
                if (source) continue;
                Vector2 run = !wet ? Vector2.zero : c0 >= 0 ? _storey.flow.Current(c0) : 0.5f * (f.Side(q) + new Vector2(f.Side(q - 1).x, f.Side(q - _n).y)) / Mathf.Max(f.depth[q], 0.05f); float speed = run.magnitude;
                Ease(q * 4, run.x, calm); Ease(q * 4 + 1, run.y, calm); 
                // Stones in the bed that the map is too coarse for keep a stream white where it was from the start, as long as it runs there and nobody has dug
                float white = c0 >= 0 ? _storey.flow.White(c0) : wet ? f.White(q) : 0f; if (c0 < 0 && !_new[q]) white = Mathf.Max(white, _stony[q] * Mathf.SmoothStep(0f, 1f, (speed - 0.1f) / 0.4f)); Ease(q * 4 + 2, white * full, calm);
            }
        if (some) _sight.Look(block, _gd, _lv);
        if (some && !_patched[block]) { _patched[block] = true; _bare0.Add(block); }
    }

    // A piece of inland surface over a block that had none.
    void Cover(int block)
    {
        if (moving) { Piece(block); return; }
        const int s = GemsFlow.Block, w = s + 1; int x0 = block % _run.blocks * s, z0 = block / _run.blocks * s; if (x0 + s >= _n || z0 + s >= _n) return;
        var v = new Vector3[w * w]; var uv = new Vector2[w * w]; var t = new int[s * s * 6]; float high = float.MinValue;
        for (int j = 0, k = 0; j < w; j++)
            for (int i = 0; i < w; i++)
            {
                int q = j * w + i; Vector2 m = Middle(x0 + i, z0 + j); high = Mathf.Max(high, _base[(z0 + j) * _n + x0 + i]); v[q] = new Vector3(m.x, 0f, m.y); uv[q] = new Vector2(_cell, 0f);
                if (i == s || j == s) continue;
                t[k++] = q; t[k++] = q + w; t[k++] = q + 1; t[k++] = q + 1; t[k++] = q + w; t[k++] = q + w + 1;
            }
        Draw("Run water", transform, _patchMat, v, uv, t, high - 2f);
    }

    void Upload()
    {
        if (!_anyDirty) return;
        _anyDirty = false;
        for (int k = 0; k < _dirty.Length; k++)
        {
            if (!_dirty[k]) continue;
            _dirty[k] = false; Page(k, _gd, _lv, _fl, _ground, _levels, _flow);
        }
    }
    void Page(int k, Vector2[] ground, Vector2[] levels, ushort[] flow, Texture2D toGround, Texture2D toLevels, Texture2D toFlow)
    {
        _stage = (_stage + 1) % kStages; Texture2D sg = _stageG[_stage], sl = _stageL[_stage], sf = _stageF[_stage]; var g = sg.GetRawTextureData<Vector2>(); var l = sl.GetRawTextureData<Vector2>(); var f = sf.GetRawTextureData<ushort>();
        int x0 = k % _tiles * kPage, z0 = k / _tiles * kPage, w = Mathf.Min(kPage, _n - x0), h = Mathf.Min(kPage, _n - z0);
        for (int j = 0; j < h; j++)
        {
            int from = (z0 + j) * _n + x0, to = j * kPage;
            Unity.Collections.NativeArray<Vector2>.Copy(ground, from, g, to, w); Unity.Collections.NativeArray<Vector2>.Copy(levels, from, l, to, w); Unity.Collections.NativeArray<ushort>.Copy(flow, from * 4, f, to * 4, w * 4);
        }
        sg.Apply(false); sl.Apply(false); sf.Apply(false);
        Graphics.CopyTexture(sg, 0, 0, 0, 0, w, h, toGround, 0, 0, x0, z0); Graphics.CopyTexture(sl, 0, 0, 0, 0, w, h, toLevels, 0, 0, x0, z0); Graphics.CopyTexture(sf, 0, 0, 0, 0, w, h, toFlow, 0, 0, x0, z0);
    }

    // ---- where the water is
    Vector2 LevelsAt(Vector2 p, out bool live)
    {
        CellOf(p, out float x, out float z); int i = Mathf.Clamp(Mathf.FloorToInt(x), 0, _n - 2), j = Mathf.Clamp(Mathf.FloorToInt(z), 0, _n - 2), q = j * _n + i; float a = Mathf.Clamp01(x - i), b = Mathf.Clamp01(z - j);
        live = _live[q] || _live[q + 1] || _live[q + _n] || _live[q + _n + 1];
        return Vector2.Lerp(Vector2.Lerp(_lv[q], _lv[q + 1], a), Vector2.Lerp(_lv[q + _n], _lv[q + _n + 1], a), b);
    }

    // The water at a place in the world: true if there is any there. height: its surface with the waves on it, level: without, flow: the current (m/s).
    // Of two storeys, the one that `at` is near.
    public bool WaterAt(Vector3 at, out float height, out float level, out Vector2 flow)
    {
        if (OverAt(at, out level, out flow)) { height = level; return true; }
        var p = new Vector2(at.x, at.z); float ground = GroundAt(p); Vector2 l = LevelsAt(p, out bool live);
        CellOf(p, out float x, out float z); int q = Mathf.Clamp(Mathf.RoundToInt(z), 0, _n - 1) * _n + Mathf.Clamp(Mathf.RoundToInt(x), 0, _n - 1);
        flow = new Vector2(Mathf.HalfToFloat(_fl[q * 4]), Mathf.HalfToFloat(_fl[q * 4 + 1]));
        bool inRock = at.y < ground - 0.6f;   // under the bed: in a tunnel below this water, or in the rock
        if (!inRock && Above(p) && l.y > ground && l.y > l.x) { level = l.y; height = level + LakeWave(p, level); return true; }
        level = live ? l.x : _still(p).level; height = Waved(p, level) + LakeWave(p, level); return !inRock && level > ground;
    }

    float Waved(Vector2 p, float level) => _big == null || GemsWaves.Open(level - seaLevel) <= 0f ? level
        : level + OnBeach(p, level, out float hush) + GemsWaves.HeightAt(_big, SeaLook, p, o => GemsWaves.DepthFade(level - _height(o), calmDepth, fullWaveDepth) * GemsWaves.Open(level - seaLevel) * hush);
    float OnBeach(Vector2 p, float level, out float hush)
    {
        hush = 1f; if (_shore == null) return 0f; Vector2 shore = _shore.At(p); float deep = level - GroundAt(p); shore.y *= GemsWaves.Open(level - seaLevel); hush = GemsShore.Hush(shore, deep); return GemsShore.Surf(p, deep, shore, SurfLook, out _);
    }

    // ---- bodies in the water
    sealed class Body { public Vector3 was, now, last; public float radius, tall, gone, spray; public int seen; public bool fresh = true; }
    readonly Dictionary<object, Body> _bodies = new Dictionary<object, Body>(); readonly List<object> _gone = new List<object>();
    readonly RenderTexture[] _stir = new RenderTexture[2]; Vector2 _stirAt; float _stirDue; readonly Vector4[] _drips = new Vector4[24]; int _dripCount; GemsSplash _splash; readonly Vector4[] _was = new Vector4[16], _is = new Vector4[16]; readonly float[] _tall = new float[16];

    // Call every frame for anything that moves in the water: `feet` its lowest point, `radius` and `tall` its size (m). `who` tells the bodies apart.
    // It raises the water where it goes and leaves a hollow where it was: the faster, the more, and fast enough it throws up spray (GemsSplash). The 16 seen first count; when the calls stop, it is forgotten.
    public void Disturb(object who, Vector3 feet, float radius, float tall)
    {
        if (!_bodies.TryGetValue(who, out var b)) _bodies.Add(who, b = new Body { was = feet });
        else if ((feet - b.now).sqrMagnitude > 9f) { b.was = feet; b.fresh = true; }   // moved by something other than legs
        b.now = feet; b.radius = radius; b.tall = tall; b.seen = Time.frameCount;
    }

    // ---- the sea against rocks and cliffs
    // Every place where deep enough water touches something steep. The waves there are followed a few at a time; one that comes in fast throws up spray.
    struct Wall { public Vector2 at, off; public float was, seen, rests; public int cell; }
    Wall[] _walls = Array.Empty<Wall>(); int _wallAt; readonly Dictionary<int, int> _wallIn = new Dictionary<int, int>();   // cell -> which wall
    float RockAt(Vector2 p)
    {
        CellOf(p, out float x, out float z); int i = Mathf.Clamp((int)x, 0, _n - 2), j = Mathf.Clamp((int)z, 0, _n - 2), q = j * _n + i; x = Mathf.Clamp01(x - i); z = Mathf.Clamp01(z - j);
        return Mathf.Lerp(Mathf.Lerp(_rock[q], _rock[q + 1], x), Mathf.Lerp(_rock[q + _n], _rock[q + _n + 1], x), z);
    }
    void FindWalls()
    {
        var found = new List<Wall>();
        for (int j = 2; j < _n - 2; j++)
            for (int i = 2; i < _n - 2; i++)
            {
                int q = j * _n + i; float level = _lv[q].x; if (Mathf.Abs(level - seaLevel) > 0.05f || _rock[q] > level - 0.25f) continue;
                float a = _rock[q + 1], b = _rock[q - 1], c = _rock[q + _n], d = _rock[q - _n]; if (Mathf.Max(Mathf.Max(a, b), Mathf.Max(c, d)) < level + 0.4f) continue;
if (Mathf.Max(Mathf.Abs(a - b), Mathf.Abs(c - d)) < 0.1f) continue;
                // the way out from the rock over a metre or so, not from one cell to the next; and from the cell on to where the rock comes out of the water: so these places lie on a smooth line
                Vector2 off = Vector2.zero; for (int v = -3; v <= 3; v++) for (int u = -3; u <= 3; u++) off -= new Vector2(u, v) * Mathf.Clamp(_rock[Mathf.Clamp(j + v, 0, _n - 1) * _n + Mathf.Clamp(i + u, 0, _n - 1)] - level, -1f, 1f) / (1f + u * u + v * v);
                if (off.sqrMagnitude < 0.01f) continue; off.Normalize(); Vector2 at = Middle(i, j); for (int k = 0; k < 12 && RockAt(at) < level; k++) at -= off * 0.05f;
                found.Add(new Wall { at = at + off * 0.04f, off = off, cell = q });
            }
        for (int k = found.Count - 1, x = 7919; k > 0; k--, x = (x * 16807) & 0x7fffffff) { int o = x % (k + 1); (found[k], found[o]) = (found[o], found[k]); }   // in no order, so that a look at some is a look all round
        _walls = found.ToArray(); _wallAt = 0; _wallIn.Clear();
        for (int k = 0; k < _walls.Length; k++) _wallIn[_walls[k].cell] = k;
    }
    void Slap(float dt)
    {
        if (_splash == null || slop <= 0f || splashes <= 0f || _walls.Length == 0 || _sea == null) return;
        Vector2 eye = new Vector2(_sea.position.x, _sea.position.z); int looks = 0;
        for (int tries = Mathf.Min(_walls.Length, 900); tries > 0 && looks < 45; tries--)
        {
            ref var w = ref _walls[_wallAt = (_wallAt + 1) % _walls.Length]; float far = (w.at - eye).sqrMagnitude; if (far > 38f * 38f) continue;
            looks++; float calm = GemsWaves.DepthFade(seaLevel - _height(w.at), calmDepth, fullWaveDepth), high = GemsWaves.Displace(_big, SeaLook, w.at, calm, 0f, out Vector3 up).y, gone = _time - w.seen, rise = (high - w.was) / Mathf.Max(gone, 1e-3f);
            bool fair = gone < 0.6f && gone > 0f; w.was = high; w.seen = _time; if (!fair || _time < w.rests || high < 0f) continue;
            // the wave runs down its own slope: it hits where that faces the wall
            float hits = Mathf.Max(up.x * -w.off.x + up.z * -w.off.y, 0f), hard = slop * (Mathf.Max(rise, 0f) * 1.1f + hits * 4.0f) * 1.25f * Mathf.Clamp01(0.3f + high * 1.6f); if (hard < 0.13f) continue;
            // it goes up all along the rock as one sheet, highest here, and runs on to both sides as the crest does
            Vector2 from = w.at, off = w.off; float strong = Mathf.Min(hard, 1.5f), fast = 2f + 5.5f * strong, reach = 1.0f + 1.8f * strong; int r = Mathf.CeilToInt(reach / _cell), at = w.cell;
            for (int v = -r; v <= r; v++)
                for (int u = -r; u <= r; u++)
                {
                    if (!_wallIn.TryGetValue(at + v * _n + u, out int o)) continue;
                    ref var b = ref _walls[o]; float away = (b.at - from).magnitude; if (away > reach || _time < b.rests || Vector2.Dot(b.off, off) < -0.2f) continue;
                    float less = 1f - away / reach, late = away / 4.5f; less = less * (2f - less); b.rests = _time + late + 1.1f;
                    _splash.Wash(new Vector3(b.at.x, seaLevel + Mathf.Lerp(0.4f * high, high, less), b.at.y), new Vector3(b.off.x, 0f, b.off.y), fast * Mathf.Lerp(0.3f, 1f, less), _cell, seaLevel + Mathf.Min(high, 0f) - 0.15f, splashes * (far > 900f ? 0.5f : 1f), 0.6f + 0.5f * strong, _time + late);
                }
            Knock(new Vector4(from.x + off.x * 0.3f, from.y + off.y * 0.3f, 0.45f, 0.16f * Mathf.Min(hard, 1.5f)));
        }
    }

    // Running water against rocks and banks: where a fast stream meets something that stands in its way it splashes, all the time, in bursts.
    struct Hit { public Vector2 at, off; public float fast, rests; }
    readonly Dictionary<int, List<Hit>> _hits = new Dictionary<int, List<Hit>>();
    void FindHits(int block)
    {
        const int s = GemsFlow.Block; _hits.TryGetValue(block, out var list); list?.Clear();
        for (int j = Mathf.Max(block / _run.blocks * s, 4); j < Mathf.Min(block / _run.blocks * s + s, _n - 4); j++)
            for (int i = Mathf.Max(block % _run.blocks * s, 4); i < Mathf.Min(block % _run.blocks * s + s, _n - 4); i++)
            {
                int q = j * _n + i; float d = _run.depth[q]; if (d < 0.06f || _run.IsSource(q)) continue;
                Vector2 run = _run.Current(q); float fast = run.magnitude; if (fast < 0.9f || (Middle(i, j) - new Vector2(landing.x, landing.y)).sqrMagnitude < 9f || Behind(q) > 0.3f) continue;   // under the fall GemsFall splashes
                run /= fast; int on = q + Mathf.RoundToInt(run.y * 1.6f) * _n + Mathf.RoundToInt(run.x * 1.6f); float top = _run.Level(q), wall = Mathf.Max(_run.ground[on], _rock[on] > _base[on] + 0.02f ? _rock[on] : float.MinValue); if (wall < top + 0.12f) continue;
                if (list == null) _hits[block] = list = new List<Hit>(); list.Add(new Hit { at = Middle(i, j), off = -run, fast = fast * Mathf.Clamp01(d / 0.25f + 0.3f) });
            }
        if (list != null && list.Count == 0) _hits.Remove(block);
    }
    void Pelt(float dt)
    {
        if (_splash == null || splashes <= 0f || _sea == null) return;
        Vector2 eye = new Vector2(_sea.position.x, _sea.position.z);
        foreach (var l in _hits.Values)
        {
            if ((l[0].at - eye).sqrMagnitude > 40f * 40f) continue;
            for (int k = 0; k < l.Count; k++)
            {
                var h = l[k]; if (_splash.R(0f, 1f) > dt * 0.9f * h.fast) continue;
                CellOf(h.at, out float x, out float z); int q = Mathf.RoundToInt(z) * _n + Mathf.RoundToInt(x); float level = Mathf.Max(_lv[q].x, _lv[q].y);
                _splash.Slap(new Vector3(h.at.x, level, h.at.y), new Vector3(h.off.x, 0f, h.off.y), 1.2f + 1.1f * h.fast, 0.3f, 0.7f * splashes, _time); Knock(new Vector4(h.at.x, h.at.y, 0.25f, 0.03f * h.fast));
            }
        }
    }

    // The spray bodies throw up: once as they go through the surface, all the time while they plough along in it.
    void StepBodies(float dt)
    {
        if (_splash == null || dt <= 0f) return;
        foreach (var b in _bodies.Values)
        {
            Vector3 was = b.last, v = (b.now - was) / dt; b.last = b.now; if (b.fresh) { b.fresh = false; continue; }
            if (splashes <= 0f || v.sqrMagnitude > 1600f || !WaterAt(b.now + Vector3.up * (0.5f * b.tall), out float h, out _, out Vector2 flow)) continue;
            float reach = Mathf.Min(0.12f, 0.5f * b.tall), deep = h - GroundAt(new Vector2(b.now.x, b.now.z)); if (deep < 0.03f) continue;
            if (was.y > h - reach && b.now.y <= h - reach && v.y < -0.8f) _splash.Plunge(b.now, v * Mathf.Lerp(0.45f, 1f, Mathf.Clamp01(deep / 0.5f)), b.radius * splashes, h, _time);
            else if (was.y + b.tall < h && b.now.y + b.tall >= h && v.y > 1.2f) _splash.Plunge(b.now, v * 0.55f, b.radius * splashes, h, _time);
            Vector3 past = new Vector3(v.x - flow.x, 0f, v.z - flow.y); float fast = past.magnitude;
            if (b.now.y > h - 0.05f || b.now.y + b.tall < h || fast < 0.9f) continue;
            b.gone += fast * dt; float stride = Mathf.Pow(Mathf.Abs(Mathf.Sin(b.gone * Mathf.PI / 0.85f)), 3f), hard = Mathf.Clamp01((fast - 0.9f) / 3.4f);   // in the shallows by the step
            _splash.Plough(b.now, past, b.radius, h, dt * splashes * hard * Mathf.Sqrt(hard) * Mathf.Clamp(b.radius / 0.3f, 0.3f, 2f) * Mathf.Lerp(0.25f + 2.2f * stride, 1f, Mathf.Clamp01(deep - 0.4f)), _time);
        }
    }

    // Where a fall leaves the lip and lands, for its spray (GemsFall.cs). at: xyz; the rest m and m/s.
    public GemsSplash Spray => _splash; public float Seconds => _time;
    // A blow on the surface: dents it, and rings and foam come of it. xy where (world x, z), z radius, w how deep (m).
    public void Knock(Vector4 what) { if (_dripCount < _drips.Length) _drips[_dripCount++] = what; }

    // How far what bodies stir up has raised the water at the eye; the GPU says so a few frames late.
    float _washed; bool _asked;
    void Ask(Vector3 eye)
    {
        if (_asked || _stir[0] == null || !SystemInfo.supportsAsyncGPUReadback) return;
        int x = (int)((eye.x - _stirAt.x) / kStirCell), y = (int)((eye.z - _stirAt.y) / kStirCell); if (x < 0 || y < 0 || x >= kStir || y >= kStir) return;
        _asked = true; AsyncGPUReadback.Request(_stir[0], 0, x, 1, y, 1, 0, 1, TextureFormat.RGBAHalf, r => { _asked = false; if (!r.hasError) _washed = Mathf.HalfToFloat(r.GetData<ushort>()[0]); });
    }

    void StartStir()
    {
        FindWalls(); _splash = new GemsSplash(splash, transform); _dripCount = 0; _washed = 0f; _asked = false;
        for (int i = 0; i < 2; i++) { _stir[i] = Map(kStir, RenderTextureFormat.ARGBHalf, false); _stir[i].wrapMode = TextureWrapMode.Clamp; Wipe(_stir[i]); }
        _stirAt = new Vector2(1e6f, 1e6f);
    }
    static void Wipe(RenderTexture t) { var was = RenderTexture.active; RenderTexture.active = t; GL.Clear(false, true, Color.clear); RenderTexture.active = was; }
    Vector4 StirRect(Vector2 at) => new Vector4(at.x, at.y, 1f / (kStir * kStirCell), 1f / kStir);

    void StepStir(float dt)
    {
        _stirDue = Mathf.Min(_stirDue + dt, 4f * kStirStep); int steps = Mathf.FloorToInt(_stirDue / kStirStep); if (steps == 0) return;
        _stirDue -= steps * kStirStep; int n = 0;
        foreach (var b in _bodies) if (Time.frameCount - b.Value.seen > 3) _gone.Add(b.Key);
        foreach (var k in _gone) _bodies.Remove(k); _gone.Clear();
        Vector3 eye = _sea.position; Vector2 at = new Vector2(Mathf.Round((eye.x - kStir * kStirCell * 0.5f) / kStirCell) * kStirCell, Mathf.Round((eye.z - kStir * kStirCell * 0.5f) / kStirCell) * kStirCell), moved = (at - _stirAt) / (kStir * kStirCell);
        if (Mathf.Abs(moved.x) > 0.9f || Mathf.Abs(moved.y) > 0.9f) { Wipe(_stir[0]); moved = Vector2.zero; }
        _stirAt = at; Waves(_normalsMat); _normalsMat.SetTexture(kGround, _ground); _normalsMat.SetVector(kStirRect, StirRect(at));
        float c = kStirSpeed * kStirStep / kStirCell;
        for (int s = 0; s < steps; s++)
        {
            n = 0;
            foreach (var b in _bodies.Values)
            {
                if (n == 16) break;
                Vector3 a = Vector3.Lerp(b.was, b.now, s / (float)steps), e = Vector3.Lerp(b.was, b.now, (s + 1f) / steps);
                _was[n] = new Vector4(a.x, a.y, a.z, b.radius); _is[n] = new Vector4(e.x, e.y, e.z, b.radius); _tall[n++] = b.tall;
            }
            if (s == 0 && _splash != null) _dripCount = _splash.Landed(_time, _drips, _dripCount);
            _normalsMat.SetFloat(kDripCount, s == 0 ? _dripCount : 0f); _normalsMat.SetVectorArray(kDrips, _drips); _normalsMat.SetFloat(kWake, wake); _normalsMat.SetFloat(kWindy, Windy);
            _normalsMat.SetFloat(kBodies, n); _normalsMat.SetVectorArray(kWas, _was); _normalsMat.SetVectorArray(kIs, _is); _normalsMat.SetFloatArray(kTall, _tall);
            _normalsMat.SetVector(kStirBy, new Vector4(s == 0 ? moved.x : 0f, s == 0 ? moved.y : 0f, c * c, kStirStep));
            Blit(_stir[0], _stir[1], _normalsMat, 1); (_stir[0], _stir[1]) = (_stir[1], _stir[0]);
        }
        foreach (var b in _bodies.Values) b.was = b.now; _dripCount = 0;
    }

    // ---- the fine square of surface round the camera
    Transform _near; GameObject _nearUpper; Material _nearMat; Vector4 _nearAt;
    void Near()
    {
        const int n = (int)(2f * kNearHalf / kNearEdge + 0.5f); _nearMat = Made(surface);
        _near = new GameObject("Near water") { hideFlags = HideFlags.DontSave }.transform; _near.SetParent(transform, false);
        for (int storey = 0; storey < 2; storey++)
        {
            var v = new Vector3[(n + 1) * (n + 1)]; var uv = new Vector2[v.Length]; var t = new int[n * n * 6];
            for (int j = 0, k = 0; j <= n; j++)
                for (int i = 0; i <= n; i++)
                {
                    int q = j * (n + 1) + i; float x = i * kNearEdge - kNearHalf, z = j * kNearEdge - kNearHalf, rim = Mathf.Clamp01((Mathf.Max(Mathf.Abs(x), Mathf.Abs(z)) - kNearHalf + 3f) / 2.8f);
                    v[q] = new Vector3(x, 0f, z); uv[q] = new Vector2(Mathf.Lerp(kNearEdge, _edge, rim), storey);
                    if (i == n || j == n) continue;
                    t[k++] = q; t[k++] = q + n + 1; t[k++] = q + 1; t[k++] = q + 1; t[k++] = q + n + 1; t[k++] = q + n + 2;
                }
            Draw(storey == 0 ? "Lower" : "Upper", _near, _nearMat, v, uv, t); var mesh = _meshes[_meshes.Count - 1]; mesh.bounds = new Bounds(Vector3.zero, new Vector3(2f * kNearHalf, 200f, 2f * kNearHalf));
        }
        _nearUpper = _near.GetChild(1).gameObject;
    }

    void FollowNear(Vector3 eye)
    {
        var p = new Vector3(Mathf.Round(eye.x / _edge) * _edge, eye.y, Mathf.Round(eye.z / _edge) * _edge); _near.position = p; _nearAt = new Vector4(p.x, p.z, kNearHalf, 0f);
        // The materials were filled before the camera moved: they would leave out the square where it was the last frame, and behind you a strip of sea would be drawn by nobody
        _mat.SetVector(kNear, _nearAt); _patchMat.SetVector(kNear, _nearAt); _nearMat.SetVector(kNear, _nearAt); _fallMat.SetVector(kNear, _nearAt);
        bool up = false;   // is there any of the upper storey here?
        for (int j = -4; j <= 4 && !up; j++) for (int i = -4; i <= 4 && !up; i++) { var o = new Vector2(p.x + 2f * i, p.z + 2f * j); up = Above(o) && LevelsAt(o, out _).y > _height(o) - 0.3f; }
        if (_nearUpper.activeSelf != up) _nearUpper.SetActive(up);
    }

    // ---- the eye
    Material _underMat; GameObject _underTri; bool _close, _wasUnder; float _wet, _bubbles, _under = -1f; LensPass _lensPass; Vector4 _eyePlane;
    RenderTexture _shaftMap; const int kShaftSize = 512; const float kShaftReach = 56f;   // texels; m across
    public float EyeDepth => _under;   // m the camera is under the surface; below 0 over it

    void Eye(Camera c, float dt)
    {
        Vector3 at = c.transform.position; var p = new Vector2(at.x, at.z); bool there = WaterAt(at, out float h, out float level, out _);
        Ask(at); _under = there ? h + _washed - at.y : -10f; bool close = _under > -0.9f;
        if (close != _close || _underTri.activeSelf != close)
        {
            _close = close; _underTri.SetActive(close); foreach (var m in _mats) m.SetShaderPassEnabled(kUnderPass, close);
        }
        const float d = 0.12f; Vector3 up = Vector3.up;
        if (close && _under < 0.6f && WaterAt(at + Vector3.right * d, out float x1, out _, out _) && WaterAt(at - Vector3.right * d, out float x0, out _, out _) && WaterAt(at + Vector3.forward * d, out float z1, out _, out _) && WaterAt(at - Vector3.forward * d, out float z0, out _, out _))
            up = new Vector3((x0 - x1) / (2f * d), 1f, (z0 - z1) / (2f * d)).normalized;
        _eyePlane = new Vector4(up.x, up.y, up.z, Vector3.Dot(up, new Vector3(at.x, h, at.z)));
        float open = GemsWaves.Open(level - seaLevel), see = Mathf.Lerp(freshSight, sight, open); Vector3 dim = Vector3.Lerp(freshDim, new Vector3(2.6f, 0.85f, 0.75f), open) * (2.2f / see);
        Color deep = Color.Lerp(freshColour.linear, waterColour.linear, open) * 3.2f;
        const float cell = kShaftReach / kShaftSize; var rect = new Vector4(Mathf.Round(at.x / cell) * cell - 0.5f * kShaftReach, Mathf.Round(at.z / cell) * cell - 0.5f * kShaftReach, 1f / kShaftReach, _time);
        if (_shaftMap == null) { _shaftMap = Map(kShaftSize, RenderTextureFormat.RHalf, false); _shaftMap.wrapMode = TextureWrapMode.Clamp; }
        if (close && shafts > 0f) { _normalsMat.SetVector(kShaftRect, rect); _normalsMat.SetFloat(kShaftTime, _time); Blit(null, _shaftMap, _normalsMat, 2); }
        for (int k = 0; k <= _mats.Length; k++)
        {
            var m = k < _mats.Length ? _mats[k] : _underMat;
            m.SetVector(kEye, _eyePlane); m.SetVector(kDim, new Vector4(dim.x, dim.y, dim.z, level)); m.SetVector(kDeepColour, deep); m.SetFloat(kShafts, shafts); m.SetTexture(kShaftMap, _shaftMap); m.SetVector(kShaftRect, rect);
        }
        FillGround(_underMat); if (close) { foreach (var m in _mats) FillGround(m); FillStorey(_overMat); }   // for the mirror
        if (_splash != null) { var m = _splash.Look; m.SetFloat(kDark, dark); m.SetVector(kEye, _eyePlane); m.SetVector(kDim, new Vector4(dim.x, dim.y, dim.z, level)); m.SetVector(kDeepColour, deep); }

        bool under = _under > 0.02f; if (under && !_wasUnder) _bubbles = Mathf.Max(_bubbles, 1f - 0.8f * Mathf.InverseLerp(0.6f, 1f, _wet)); _wasUnder = under;   // bobbing up and down is not diving in
        _wet = under ? 1f : Mathf.MoveTowards(_wet, 0f, dt / 4f); _bubbles = Mathf.MoveTowards(_bubbles, 0f, dt / 1.3f);
        float half = c.nearClipPlane * Mathf.Tan(c.fieldOfView * 0.5f * Mathf.Deg2Rad);
        _underMat.SetVector(kLens, new Vector4(_wet, under ? 1f : 0f, _bubbles, _time)); _underMat.SetVector(kLensMore, new Vector4(Mathf.Abs(_under) < 0.9f ? 1f : 0f, half, 0f, 0f));
    }

    void StartEye(Mesh screen)
    {
        _underMat = Made(under); _underTri = new GameObject("Under water") { layer = WaterLayer, hideFlags = HideFlags.DontSave }; _underTri.transform.SetParent(transform, false);
        _underTri.AddComponent<MeshFilter>().sharedMesh = screen; var r = _underTri.AddComponent<MeshRenderer>(); r.sharedMaterial = _underMat; r.shadowCastingMode = ShadowCastingMode.Off; _underTri.SetActive(false);
        _mats = new[] { _mat, _patchMat, _nearMat }; foreach (var m in _mats) m.SetShaderPassEnabled(kUnderPass, false);
        _close = _wasUnder = false; _wet = _bubbles = 0f; _lensPass = new LensPass { material = _underMat, renderPassEvent = RenderPassEvent.AfterRenderingTransparents, requiresIntermediateTexture = true };
    }

    void OnEnable() => RenderPipelineManager.beginCameraRendering += OnCamera;
    void OnDisable() { RenderPipelineManager.beginCameraRendering -= OnCamera; Dismiss(); }
    void OnCamera(ScriptableRenderContext _, Camera c)
    {
        Bounce(c);
        if (!lens || _lensPass == null || _wet <= 0f && !(_under > -0.3f) || c != Camera.main) return;
        c.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(_lensPass);
    }

    sealed class LensPass : ScriptableRenderPass
    {
        public Material material;
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
        {
            var res = frame.Get<UniversalResourceData>(); if (material == null || res.isActiveTargetBackBuffer) return;
            var d = graph.GetTextureDesc(res.activeColorTexture); d.name = "Gems lens"; d.clearBuffer = false; d.depthBufferBits = DepthBits.None; d.msaaSamples = MSAASamples.None;
            var to = graph.CreateTexture(d);
            graph.AddBlitPass(new RenderGraphUtils.BlitMaterialParameters(res.activeColorTexture, to, material, 2), "Gems lens");
            res.cameraColor = to;
        }
    }

    void ReleaseLive()
    {
        foreach (var m in new[] { _stir[0], _stir[1], _shaftMap }) if (m != null) { m.Release(); Kill(m); }
        _shaftMap = null;
        for (int k = 0; k < kStages; k++) { Kill(_stageG[k]); Kill(_stageL[k]); Kill(_stageF[k]); }
        _splash?.Release(); _splash = null; Kill(_nearMat); Kill(_underMat); _bodies.Clear();
        _stir[0] = _stir[1] = null; _nearMat = _underMat = null; _lensPass = null; _run = null; _wear = null; _reshaped.Clear(); _dug = null; _near = null; _under = -1f;
    }
}
