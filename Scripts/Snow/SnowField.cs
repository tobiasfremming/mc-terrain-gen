using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

// The soft snow round the viewer: 72 m of 4.7 cm texels that hold the height of the snow and what has been pressed into it, and 18 m of 1.2 cm ones close by, where
// a print has its shape (Shaders/Snow/SnowField.compute); and the surface drawn from them (SnowSurface.shader). Texels belong to places in the world, so a print never
// moves. What leaves a window is pressed again from memory (SnowPrints) when it comes back. SnowSystem owns it and lets go of it without snow.
public sealed class SnowField
{
    public const int N = 1536, Step = 64, Band = 16;      // texels: a side; how far the window jumps; rows renewed at a time
    public const float Texel = 3f / 64f, Side = N * Texel, Reach = 30f, Fade = 7f;      // m
    public const int FineN = 1536, FineStep = 128;
    public const float FineTexel = Texel / 4f, FineSide = FineN * FineTexel, FineReach = 7f;
    public const float FadeOver = 0.04f;        // m of filling after which a third of a print is left. A share, not so many mm: see CSCompose
    const int Bands = N / Band, MaxFeet = 32, MaxAgain = 100, Queue = 32768;
    const float AgainEach = 700f, AgainFast = 2400f;       // prints pressed again a second; the fast one keeps up with someone who runs through a much trodden place

    public struct Weather
    {
        public Vector3 viewer;
        public float depth, height, perMetre;   // m of snow, the world y that is meant for, how much more of it a metre higher
        public Vector2 drift;                   // where the wind blows it, length 0..1
        public float fill;                      // m that prints fill in this frame
    }
    struct Again { public int print, x, z, w, h; }      // a print to press once more, in this part of the window (texels)
    sealed class Ring
    {
        readonly Again[] _all = new Again[Queue]; int _first;
        public int Count { get; private set; }
        public void Add(in Again a) { if (Count < Queue) { _all[(_first + Count) % Queue] = a; Count++; } }
        public Again Take() { var a = _all[_first]; _first = (_first + 1) % Queue; Count--; return a; }
        public void Clear() => Count = 0;
    }

    static SnowField s_active;
    static readonly int kField = Shader.PropertyToID("_SnowField"), kFieldAt = Shader.PropertyToID("_SnowFieldAt"), kMesh = Shader.PropertyToID("_SnowMesh"),
        kTop = Shader.PropertyToID("_SnowTop"), kThick = Shader.PropertyToID("_SnowThick"), kPress = Shader.PropertyToID("_SnowPress"),
        kTopOut = Shader.PropertyToID("_TopOut"), kThickOut = Shader.PropertyToID("_ThickOut"), kPressOut = Shader.PropertyToID("_PressOut"),
        kGround = Shader.PropertyToID("_Ground"), kGroundAt = Shader.PropertyToID("_GroundAt"), kRect = Shader.PropertyToID("_Rect"), kLies = Shader.PropertyToID("_Lies"),
        kDrift = Shader.PropertyToID("_Drift"), kFill = Shader.PropertyToID("_Fill"), kFoot = Shader.PropertyToID("_Foot"), kFootTo = Shader.PropertyToID("_FootTo"), kFootShape = Shader.PropertyToID("_FootShape"), kFootWas = Shader.PropertyToID("_FootWas"),
        kFine = Shader.PropertyToID("_SnowFine"), kFineTop = Shader.PropertyToID("_SnowFineTop"), kFinePress = Shader.PropertyToID("_SnowFinePress"),
        kFineTopOut = Shader.PropertyToID("_FineTopOut"), kFinePressOut = Shader.PropertyToID("_FinePressOut"), kOwn = Shader.PropertyToID("_Own"),
        kWaterWet = Shader.PropertyToID("_WaterFieldWet"), kWaterFloor = Shader.PropertyToID("_WaterFieldFloor"),
        kHere = Shader.PropertyToID("_SnowHere"), kLook = Shader.PropertyToID("_SnowLook"), kArea = Shader.PropertyToID("_SnowArea"), kMap = Shader.PropertyToID("_SnowMap"), kFar = Shader.PropertyToID("_SnowFar"),
        kTrailAt = Shader.PropertyToID("_SnowTrailAt"), kTrail = Shader.PropertyToID("_SnowTrail");
    internal static Vector4 Here, Look, Area, Far; internal static Texture Map;      // the globals of the same names, from SnowSystem, for BindGrass

    readonly SnowSettings _s;
    readonly ComputeShader _cs;
    readonly int _kCompose, _kPress, _kFine, _kPressFine;
    readonly RenderTexture _top, _thick, _press, _fineTop, _finePress;
    readonly SnowGround _ground;
    readonly Material _material;
    readonly Mesh _mesh;
    readonly double[] _filled = new double[Bands];
    readonly bool[] _stale = new bool[Bands];
    readonly SnowPrints _prints;
    readonly int[] _new = new int[256], _found = new int[Queue];
    readonly Ring _again = new Ring(), _againFine = new Ring();
    readonly int[] _ints2 = new int[2], _ints4 = new int[4];
    int _newFirst, _newCount, _band;
    struct Landing { public int print; public float age; }
    readonly Landing[] _landing = new Landing[MaxFeet]; int _landings;      // feet that are going down: the snow gives way over kSinks, and the grass with it
    const float kSinks = 0.16f;     // s
    float _depth = -1f, _lookIn;
    double _fill => _prints.Fill;
    Vector2 _drift;
    Vector2Int _at, _fineAt;        // world texel of the windows' corners, each in texels of its own
    bool _has;

    public static SnowField Active => s_active;
    public int Feet { get; private set; }           // pressed in the last frame
    public int Waiting => _again.Count + _againFine.Count;      // to be pressed again from memory
    public SnowPrints Prints => _prints;
    public int GroundThings => _ground.Count;
    public Vector2 Middle => new Vector2(_at.x + N / 2, _at.y + N / 2) * Texel;

    public SnowField(SnowSettings s, SnowPrints prints)
    {
        _prints = prints;
        _s = s; _cs = s.compute; _kCompose = _cs.FindKernel("CSCompose"); _kPress = _cs.FindKernel("CSPress"); _kFine = _cs.FindKernel("CSFine"); _kPressFine = _cs.FindKernel("CSPressFine");
        _top = Make("Snow, top", N); _thick = Make("Snow, thickness", N); _press = Make("Snow, prints", N); _fineTop = Make("Snow, top close by", FineN); _finePress = Make("Snow, prints close by", FineN);
        _ground = new SnowGround(s.groundShader, N);
        _material = new Material(s.surfaceShader) { hideFlags = HideFlags.HideAndDontSave };
        _mesh = BuildMesh();
        MarchingChunk.ColliderChanged += Chunk;
        s_active = this;
    }

    static RenderTexture Make(string name, int n)
    {
        var t = new RenderTexture(n, n, 0, GraphicsFormat.R32_SFloat) { name = name, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
        t.Create();
        return t;
    }

    public void Dispose()
    {
        MarchingChunk.ColliderChanged -= Chunk;
        if (s_active == this) s_active = null;
        Shader.SetGlobalVector(kField, Vector4.zero); Shader.SetGlobalVector(kFine, Vector4.zero);
        _ground.Dispose();
        foreach (var t in new[] { _top, _thick, _press, _fineTop, _finePress }) { t.Release(); Object.Destroy(t); }
        Object.Destroy(_material); Object.Destroy(_mesh);
    }

    void Chunk(MarchingChunk c)
    {
        var b = c.WorldBounds; var m = Middle;
        if (Mathf.Abs(b.center.x - m.x) < b.extents.x + 0.5f * Side && Mathf.Abs(b.center.z - m.y) < b.extents.z + 0.5f * Side) _lookIn = Mathf.Min(_lookIn, 0.1f);
    }

    // Something presses into the snow: the middle of its underside (world), its radius, half its length along the ground (which is also the way it points); how much of
    // the snow it leaves lying 0..1 and how high a rim it pushes up, a share of the depth; its shape close by. Remembered also where no window is.
    public bool Press(Vector3 under, float radius, Vector2 along, float leave, float rim, SnowShape shape = SnowShape.Round, int side = 1, int toes = 0)
    {
        if (_depth <= 0.01f || _newCount >= _new.Length) return false;
        int n = _prints.Add(new SnowPrint
        {
            under = under, radius = Mathf.Clamp(radius, 0.03f, 3f), along = Vector2.ClampMagnitude(along, 3f), leave = leave, rim = rim, shape = (sbyte)shape, side = (sbyte)(side < 0 ? -1 : 1),
            toes = (byte)Mathf.Clamp(toes, 0, 6), own = (byte)(_prints.Newest % 61 + 1), depth = _depth, fill = (float)_fill,
        });
        _new[(_newFirst + _newCount++) % _new.Length] = n;
        return true;
    }

    // Once a frame, after the feet. cmd: executed by the caller right after.
    public void Tick(CommandBuffer cmd, in Weather w, float dt)
    {
        var at = new Vector2Int(Corner(w.viewer.x, _at.x, Texel, Step, N), Corner(w.viewer.z, _at.y, Texel, Step, N));
        var fineAt = new Vector2Int(Corner(w.viewer.x, _fineAt.x, FineTexel, FineStep, FineN), Corner(w.viewer.z, _fineAt.y, FineTexel, FineStep, FineN));
        Vector2Int by = at - _at, fineBy = fineAt - _fineAt;
        bool lost = !_top.IsCreated();
        if (lost) { _top.Create(); _thick.Create(); _press.Create(); _fineTop.Create(); _finePress.Create(); }
        bool all = !_has || lost || Mathf.Abs(by.x) >= N || Mathf.Abs(by.y) >= N, allFine = all || Mathf.Abs(fineBy.x) >= FineN || Mathf.Abs(fineBy.y) >= FineN;
        if (!_ground.Texture.IsCreated()) _ground.Texture.Create();
        bool moved = all || by != Vector2Int.zero; _at = at; _fineAt = fineAt; _has = true;
        if (w.fill > 0.001f) _hurry = Bands;        // the clock leapt

        _lookIn -= dt;
        if (moved || _lookIn <= 0f)
        {
            _lookIn = 2f;
            var m = Middle;
            bool other = _ground.Scan(new Vector3(m.x, w.viewer.y, m.y), 0.5f * Side);
            if (moved || other) _ground.Draw(cmd, new Vector2(at.x, at.y) * Texel, Side);
            if (other) Stale();
        }

        float depth = Mathf.Min(w.depth, _s.thickest);
        float off = Mathf.Abs(depth - _depth);
        if (off > 0.0003f || (w.drift - _drift).sqrMagnitude > 0.0025f) { Stale(); if (off > 0.01f) _hurry = Bands; _depth = depth; _drift = w.drift; }

        cmd.SetComputeVectorParam(_cs, kField, new Vector4(Texel, N, 1f / Side, 1f)); cmd.SetComputeVectorParam(_cs, kFine, FineVector);
        cmd.SetComputeVectorParam(_cs, kLies, new Vector4(_depth, w.height, w.perMetre, Mathf.Clamp(0.01f * _s.closedAt + 0.005f, 0.02f, 0.05f)));
        cmd.SetComputeVectorParam(_cs, kDrift, new Vector4(_drift.x, _drift.y, _s.uneven, _s.hollows));
        _ints2[0] = at.x; _ints2[1] = at.y; cmd.SetComputeIntParams(_cs, kGroundAt, _ints2);
        Texture wet = Or(Shader.GetGlobalTexture(kWaterWet)), floor = Or(Shader.GetGlobalTexture(kWaterFloor));
        Under(cmd, _kCompose, wet, floor); Under(cmd, _kPress, wet, floor); Under(cmd, _kPressFine, wet, floor);
        Out(cmd, _kCompose); Out(cmd, _kPress); OutFine(cmd, _kFine); OutFine(cmd, _kPressFine);

        if (all) { _again.Clear(); Array.Clear(_stale, 0, Bands); for (int i = 0; i < Bands; i++) _filled[i] = _fill; _hurry = 0; }
        if (allFine) _againFine.Clear();
        Enter(cmd, at, by, N, all, false); Enter(cmd, fineAt, fineBy, FineN, allFine, true);
        if (!all) Renew(cmd);

        Feet = 0;
        for (; _newCount > 0 && Feet < MaxFeet; _newFirst = (_newFirst + 1) % _new.Length, _newCount--)
        {
            if (!_prints.Get(_new[_newFirst], out var p)) continue;
            bool foot = p.shape != (int)SnowShape.Round && _landings < MaxFeet;
            if (foot) { _landing[_landings++] = new Landing { print = _new[_newFirst] }; continue; }
            Stamp(cmd, p, true, fineAt.x, fineAt.y, FineN, FineN);
            if (Stamp(cmd, p, false, at.x, at.y, N, N)) Feet++;
        }
        for (int i = 0; i < _landings; i++)
        {
            // the same print again and again, deeper each time: what comes out is what the last one makes alone, to 3 mm
            ref var l = ref _landing[i]; l.age += dt; float k = Mathf.SmoothStep(0f, 1f, l.age / kSinks); bool there = _prints.Get(l.print, out var p);
            if (there) { Stamp(cmd, p, true, fineAt.x, fineAt.y, FineN, FineN, k); if (Stamp(cmd, p, false, at.x, at.y, N, N, k)) Feet++; }
            if (!there || k >= 1f) _landing[i--] = _landing[--_landings];
        }
        // what one comes back to: at the windows' rims, where nothing of it shows yet, so it may take some frames
        int left = Mathf.Clamp(Mathf.CeilToInt((Waiting > 400 ? AgainFast : AgainEach) * dt), 4, MaxAgain), wide = _again.Count > 0 ? left / 2 : 0;       // neither waits for the other
        for (left -= wide; left > 0 && _againFine.Count > 0;) if (Again1(cmd, _againFine.Take(), true)) left--;
        for (left += wide; left > 0 && _again.Count > 0;) if (Again1(cmd, _again.Take(), false)) left--;

        Shader.SetGlobalVector(kField, new Vector4(Texel, N, 1f / Side, 1f)); Shader.SetGlobalVector(kFine, FineVector);
        Shader.SetGlobalVector(kFieldAt, FieldAt(w.viewer));
        Shader.SetGlobalTexture(kTop, _top); Shader.SetGlobalTexture(kThick, _thick); Shader.SetGlobalTexture(kPress, _press);
        Shader.SetGlobalTexture(kFineTop, _fineTop); Shader.SetGlobalTexture(kFinePress, _finePress);
        _viewer = w.viewer;
    }
    Vector3 _viewer;
    int _hurry;      // bands to renew quickly: the depth leapt
    static Vector4 FineVector => new Vector4(FineTexel, FineN, 1f / FineSide, FineReach);

    // The part of a window that is new: untrodden, and then the prints that are remembered there. Each only within that part: the rest has them already.
    void Enter(CommandBuffer cmd, Vector2Int at, Vector2Int by, int n, bool all, bool fine)
    {
        if (all) { New(cmd, at.x, at.y, n, n, fine); return; }
        if (by.x != 0) New(cmd, by.x > 0 ? at.x + n - by.x : at.x, at.y, Mathf.Abs(by.x), n, fine);
        if (by.y == 0) return;
        // without the corner the columns have done
        int x = by.x < 0 ? at.x - by.x : at.x, w = n - Mathf.Abs(by.x);
        New(cmd, x, by.y > 0 ? at.y + n - by.y : at.y, w, Mathf.Abs(by.y), fine);
    }
    void New(CommandBuffer cmd, int x, int z, int w, int h, bool fine)
    {
        if (fine) Fine(cmd, x, z, w, h, 0, h, 1f, true); else Compose(cmd, x, z, w, h, 1f, true);
        float texel = fine ? FineTexel : Texel;
        int n = _prints.Gather(new Vector2(x, z) * texel, new Vector2(x + w, z + h) * texel, _found);
        var ring = fine ? _againFine : _again;
        for (int i = 0; i < n; i++) ring.Add(new Again { print = _found[i], x = x, z = z, w = w, h = h });
    }
    bool Again1(CommandBuffer cmd, in Again a, bool fine) => _prints.Get(a.print, out var p) && Stamp(cmd, p, fine, a.x, a.z, a.w, a.h);

    static Texture Or(Texture t) => t != null ? t : Texture2D.blackTexture;
    static Vector4 FieldAt(Vector3 v) => new Vector4(v.x, Reach, v.z, Fade);
    void Stale() { for (int i = 0; i < Bands; i++) _stale[i] = true; }

    // A window's corner: the viewer in its middle, on whole steps, and only once they are more than 5/8 of a step from it, so standing on a line does not toggle it.
    int Corner(float x, int now, float texel, int step, int n) => _has && Mathf.Abs(x / texel - (now + n / 2)) < 0.625f * step ? now : Axis(x, texel, step, n);
    public static int Axis(float x, float texel = Texel, int step = Step, int n = N) => Mathf.RoundToInt(x / (texel * step)) * step - n / 2;
    // First world row in a window from `corner` that lies in the texture's row `row`.
    public static int WorldRow(int row, int corner) { int d = (row - corner) % N; return corner + (d < 0 ? d + N : d); }

    // Some rows in turn: where the depth, the ground or the age of the prints has changed. In small steps, so no edge shows between rows done and rows to come.
    void Renew(CommandBuffer cmd)
    {
        int left = _hurry > 0 ? 12 : 1 + Mathf.Clamp((int)((_fill - _filled[_band]) / 0.0001), 0, 5); bool prints = _prints.Count > 0;
        for (int i = 0; i < Bands && left > 0; i++)
        {
            int b = _band; _band = (_band + 1) % Bands;
            float fill = (float)(_fill - _filled[b]);
            if (!_stale[b] && (!prints || fill < 0.0001f)) continue;
            _stale[b] = false; _filled[b] = _fill; left--; if (_hurry > 0) _hurry--;
            float stays = Mathf.Exp(-fill / FadeOver); int z = WorldRow(b * Band, _at.y);
            Compose(cmd, _at.x, z, N, Band, stays, false);
            // the fine rows on it, and once more the last ones before, whose curve reaches into these
            int from = Mathf.Max(_fineAt.y, 4 * (z - 2)), own = Mathf.Max(_fineAt.y, 4 * z), to = Mathf.Min(_fineAt.y + FineN, 4 * (z + Band));
            if (to > own) Fine(cmd, _fineAt.x, from, FineN, to - from, own - from, to - from, stays, false);
        }
    }

    void Compose(CommandBuffer cmd, int x, int z, int w, int h, float stays, bool fresh)
    {
        cmd.SetComputeVectorParam(_cs, kFill, new Vector4(stays, 0f, fresh ? 1f : 0f, 0f));
        Rect(cmd, x, z, w, h);
        cmd.DispatchCompute(_cs, _kCompose, (w + 7) / 8, (h + 7) / 8, 1);
    }
    void Fine(CommandBuffer cmd, int x, int z, int w, int h, int own, int ownTo, float stays, bool fresh)
    {
        cmd.SetComputeVectorParam(_cs, kFill, new Vector4(stays, 0f, fresh ? 1f : 0f, 0f));
        _ints2[0] = own; _ints2[1] = ownTo; cmd.SetComputeIntParams(_cs, kOwn, _ints2);
        Rect(cmd, x, z, w, h);
        cmd.DispatchCompute(_cs, _kFine, (w + 7) / 8, (h + 7) / 8, 1);
    }

    // A print, as much of it as is left by now, within a part of a window. False: nothing to do.
    bool Stamp(CommandBuffer cmd, in SnowPrint p, bool fine, int x, int z, int w, int h, float share = 1f)
    {
        float stays = share * Mathf.Exp((float)(p.fill - _fill) / FadeOver), texel = fine ? FineTexel : Texel, reach = p.radius + p.along.magnitude + 0.2f + 1.4f * Mathf.Max(p.depth, _depth);
        if (stays * p.depth < 0.002f) return false;
        var at = fine ? _fineAt : _at; int n = fine ? FineN : N;
        int x0 = Mathf.Max(Mathf.Max(x, at.x), Mathf.FloorToInt((p.under.x - reach) / texel)), x1 = Mathf.Min(Mathf.Min(x + w, at.x + n), Mathf.CeilToInt((p.under.x + reach) / texel) + 1);
        int z0 = Mathf.Max(Mathf.Max(z, at.y), Mathf.FloorToInt((p.under.z - reach) / texel)), z1 = Mathf.Min(Mathf.Min(z + h, at.y + n), Mathf.CeilToInt((p.under.z + reach) / texel) + 1);
        if (x1 <= x0 || z1 <= z0) return false;
        cmd.SetComputeVectorParam(_cs, kFoot, new Vector4(p.under.x, p.under.y, p.under.z, p.radius)); cmd.SetComputeVectorParam(_cs, kFootTo, new Vector4(p.along.x, p.along.y, p.leave, p.rim));
        cmd.SetComputeVectorParam(_cs, kFootShape, new Vector4(p.shape, p.side, p.toes, p.own)); cmd.SetComputeVectorParam(_cs, kFootWas, new Vector4(p.depth == _depth ? 0f : p.depth, stays, 0f, 0f));
        Rect(cmd, x0, z0, x1 - x0, z1 - z0);
        cmd.DispatchCompute(_cs, fine ? _kPressFine : _kPress, (x1 - x0 + 7) / 8, (z1 - z0 + 7) / 8, 1);
        return true;
    }

    void Rect(CommandBuffer cmd, int x, int y, int w, int h) { _ints4[0] = x; _ints4[1] = y; _ints4[2] = w; _ints4[3] = h; cmd.SetComputeIntParams(_cs, kRect, _ints4); }
    void Out(CommandBuffer cmd, int k)
    {
        cmd.SetComputeTextureParam(_cs, k, kTopOut, _top); cmd.SetComputeTextureParam(_cs, k, kThickOut, _thick); cmd.SetComputeTextureParam(_cs, k, kPressOut, _press);
    }

    void OutFine(CommandBuffer cmd, int k)
    {
        cmd.SetComputeTextureParam(_cs, k, kTop, _top); cmd.SetComputeTextureParam(_cs, k, kThick, _thick); cmd.SetComputeTextureParam(_cs, k, kPress, _press);
        cmd.SetComputeTextureParam(_cs, k, kFineTopOut, _fineTop); cmd.SetComputeTextureParam(_cs, k, kFinePressOut, _finePress);
    }
    void Under(CommandBuffer cmd, int k, Texture wet, Texture floor)
    {
        cmd.SetComputeTextureParam(_cs, k, kGround, _ground.Texture); cmd.SetComputeTextureParam(_cs, k, kWaterWet, wet); cmd.SetComputeTextureParam(_cs, k, kWaterFloor, floor);
    }

    // For GrassScatter.compute's cull, which drops blades that lie under the snow (Shaders/Snow/SnowGrass.hlsl). Without snow: bound all the same, and off.
    public static void BindGrass(CommandBuffer cmd, ComputeShader cs, int kernel)
    {
        var f = s_active; bool on = f != null && f._has;
        cmd.SetComputeVectorParam(cs, kField, on ? new Vector4(Texel, N, 1f / Side, 1f) : Vector4.zero);
        cmd.SetComputeVectorParam(cs, kFieldAt, on ? FieldAt(f._viewer) : Vector4.zero);
        cmd.SetComputeTextureParam(cs, kernel, kThick, on ? f._thick : Texture2D.blackTexture);
        cmd.SetComputeTextureParam(cs, kernel, kPress, on ? f._press : Texture2D.blackTexture);
        cmd.SetComputeVectorParam(cs, kHere, Here); cmd.SetComputeVectorParam(cs, kLook, Look); cmd.SetComputeVectorParam(cs, kArea, Area); cmd.SetComputeVectorParam(cs, kFar, Far);
        cmd.SetComputeTextureParam(cs, kernel, kMap, Map != null ? Map : Texture2D.blackTexture);
        cmd.SetComputeVectorParam(cs, kTrailAt, SnowTrail.At); cmd.SetComputeTextureParam(cs, kernel, kTrail, SnowTrail.Texture);
    }

    // ---- the surface --------------------------------------------------------------------------------------------------

    const float kSnap = 16f * Texel;     // two cells of the coarsest ring

    public void Draw(Vector3 viewer)
    {
        var mid = new Vector2(Mathf.Round(viewer.x / kSnap) * kSnap, Mathf.Round(viewer.z / kSnap) * kSnap);
        _material.SetVector(kMesh, mid);
        const float half = 0.5f * (Reach + 1.5f);
        for (int q = 0; q < 4; q++)
        {
            var p = new RenderParams(_material)
            {
                shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true,
                worldBounds = new Bounds(new Vector3(mid.x + ((q & 1) == 0 ? -half : half), viewer.y, mid.y + (q < 2 ? -half : half)), new Vector3(2f * half, 160f, 2f * half)),
            };
            Graphics.RenderMesh(p, _mesh, q, Matrix4x4.identity);
        }
    }

    // Five square rings round one middle, 192 cells across, each twice as coarse as the one inside. xy: metres from the middle, z: the cell. A submesh a quarter.
    public const int Rings = 5;
    public static Mesh BuildMesh()
    {
        const int half = 96, row = 2 * half + 1;
        var v = new Vector3[Rings * row * row]; var tris = new System.Collections.Generic.List<int>[4];
        for (int q = 0; q < 4; q++) tris[q] = new System.Collections.Generic.List<int>(400000);
        for (int l = 0; l < Rings; l++)
        {
            float cell = 0.5f * Texel * (1 << l); int o = l * row * row, last = Mathf.Min(half, 2 * Mathf.CeilToInt(0.5f * (Reach + 1f) / cell));
            for (int j = 0; j < row; j++) for (int i = 0; i < row; i++) v[o + j * row + i] = new Vector3((i - half) * cell, (j - half) * cell, cell);
            for (int j = -last; j < last; j++)
                for (int i = -last; i < last; i++)
                {
                    if (l > 0 && i >= -half / 2 && i < half / 2 && j >= -half / 2 && j < half / 2) continue;
                    int a = o + (j + half) * row + i + half, b = a + 1, c = a + row, d = c + 1; var t = tris[(i < 0 ? 0 : 1) + (j < 0 ? 0 : 2)];
                    t.Add(a); t.Add(c); t.Add(b); t.Add(b); t.Add(c); t.Add(d);
                }
        }
        var m = new Mesh { name = "Snow, rings", hideFlags = HideFlags.HideAndDontSave, indexFormat = IndexFormat.UInt32, vertices = v, subMeshCount = 4 };
        for (int q = 0; q < 4; q++) m.SetTriangles(tris[q], q, false);
        m.bounds = new Bounds(Vector3.zero, Vector3.one * 200f);
        m.UploadMeshData(true);
        return m;
    }
}
