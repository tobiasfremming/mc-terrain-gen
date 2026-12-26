using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

// The soft snow round the viewer: 72 m of 4.7 cm texels that hold the height of the snow and what has been pressed into it, and 18 m of 1.2 cm ones close by, where
// a print has its shape (Shaders/Snow/SnowField.compute); and the surface drawn from them (SnowSurface.shader). Texels belong to places in the world, so a print never
// moves. What leaves a window is pressed again from memory (SnowPrints) when it comes back: tile by tile (SnowTiles), each in one go and shown only then. SnowSystem owns it and lets go of it without snow.
public sealed class SnowField : ISoftGround
{
    public const int N = 1536, Step = 64;      // texels: a side; a tile, and how far the window jumps
    public const float Texel = 3f / 64f, Side = N * Texel, Reach = 30f, Fade = 7f;      // m
    const int Round = 80;       // texels the ground reaches further than the window, SN_ROUND in SnowField.compute; a multiple of 4
    public const int FineN = 1536, FineStep = 128;
    public const float FineTexel = Texel / 4f, FineSide = FineN * FineTexel, FineReach = 7f;
    public const float FadeOver = 0.04f;        // m of filling after which a third of a print is left. A share, not so many mm: see CSCompose
    const int MaxFeet = 32;
    const int MaxPresses = 1500, MaxTiles = 48, MaxList = 16384;      // from memory, a frame. A tile is never left half done, so it may be more

    public struct Weather
    {
        public Vector3 viewer;
        public float depth, height, perMetre;   // m of snow, the world y that is meant for, how much more of it a metre higher
        public Vector2 drift;                   // where the wind blows it, length 0..1
        public float fill;                      // m that prints fill in this frame
        public float sand, sandTop, storm, seconds;     // cm of it about, how much of the top is sand, how hard it blows now, s of the world's clock. In a snowstorm the snow for the drifts
        public float open;                      // cm of sand alone: what makes streaks on open ground
        public Vector2 sandWay; public bool byHand;
        public int land; public bool quickly;   // SnowLandView.Step: how the wind has laid it has changed; and by much
    }
    static SnowField s_active;
    static readonly int kField = Shader.PropertyToID("_SnowField"), kFieldAt = Shader.PropertyToID("_SnowFieldAt"), kMesh = Shader.PropertyToID("_SnowMesh"),
        kTop = Shader.PropertyToID("_SnowTop"), kThick = Shader.PropertyToID("_SnowThick"), kPress = Shader.PropertyToID("_SnowPress"),
        kTopOut = Shader.PropertyToID("_TopOut"), kThickOut = Shader.PropertyToID("_ThickOut"), kPressOut = Shader.PropertyToID("_PressOut"),
        kGround = Shader.PropertyToID("_Ground"), kGroundAt = Shader.PropertyToID("_GroundAt"), kSmooth = Shader.PropertyToID("_GroundSmooth"), kSmoothOut = Shader.PropertyToID("_SmoothOut"), kRound = Shader.PropertyToID("_GroundRound"), kRoundOut = Shader.PropertyToID("_RoundOut"), kRect = Shader.PropertyToID("_Rect"), kLies = Shader.PropertyToID("_Lies"),
        kDrift = Shader.PropertyToID("_Drift"), kFill = Shader.PropertyToID("_Fill"), kFeet = Shader.PropertyToID("_Feet"), kList = Shader.PropertyToID("_List"),
        kFine = Shader.PropertyToID("_SnowFine"), kFineTop = Shader.PropertyToID("_SnowFineTop"), kFinePress = Shader.PropertyToID("_SnowFinePress"),
        kFineTopOut = Shader.PropertyToID("_FineTopOut"), kFinePressOut = Shader.PropertyToID("_FinePressOut"),
        kWaterWet = Shader.PropertyToID("_WaterFieldWet"), kWaterFloor = Shader.PropertyToID("_WaterFieldFloor"),
        kHere = Shader.PropertyToID("_SnowHere"), kLook = Shader.PropertyToID("_SnowLook"), kArea = Shader.PropertyToID("_SnowArea"), kMap = Shader.PropertyToID("_SnowMap"), kFar = Shader.PropertyToID("_SnowFar"), kLandAt = Shader.PropertyToID("_SnowLandAt"),
        kTrailAt = Shader.PropertyToID("_SnowTrailAt"), kTrail = Shader.PropertyToID("_SnowTrail");
    static readonly int kSandOut = Shader.PropertyToID("_SandOut"), kSandLies = Shader.PropertyToID("_SandLies"), kSandSlow = Shader.PropertyToID("_SandSlow"), kSlowOut = Shader.PropertyToID("_SlowOut"), kSandWay = Shader.PropertyToID("_SandWay"),
        kSandGoes = Shader.PropertyToID("_SandGoes"), kSandMore = Shader.PropertyToID("_SandMore"), kPosts = Shader.PropertyToID("_Posts"), kPostsHigh = Shader.PropertyToID("_PostsHigh"), kGrassSand = Shader.PropertyToID("_SnowGrassSand"), kPostCount = Shader.PropertyToID("_PostCount"), kWindTex = Shader.PropertyToID("_WindTex"),
        kWindOrigin = Shader.PropertyToID("_WindOrigin"), kSlowAt = Shader.PropertyToID("_SlowAt"), kSlowHow = Shader.PropertyToID("_SlowHow");
    internal static Vector4 Here, Look, Area, Far, Land; internal static Texture Map;      // the globals of the same names, from SnowSystem, for BindGrass

    readonly SnowSettings _s;
    readonly ComputeShader _cs;
    readonly int _kSmooth, _kRound, _kCompose, _kPress, _kFine, _kPressFine;
    readonly RenderTexture _smooth, _round, _top, _thick, _press, _fineTop, _finePress;
    // Sand from a storm (SandDrift.hlsl): how high it stands, a texel to 2 x 2 of the window's; how slow the air is, averaged. Made with the first of it
    RenderTexture _deep, _slow; readonly int _kSand, _kSlow; const int SlowN = 128;
    bool _drifts, _fluid; float _sandMost, _phase; double _sandClock; readonly double[] _sandAt; Vector4 _sandWay; Vector2Int _slowAt; Weather _w;
    readonly SnowGround _ground;
    readonly Material _material;
    readonly Mesh _mesh;
    readonly SnowTiles _wide = new SnowTiles(N, Step, Texel), _near = new SnowTiles(FineN, FineStep, FineTexel);
    readonly SnowPrints _prints;
    struct Foot { public Vector4 foot, to, shape, was; }
    readonly Foot[] _feet = new Foot[MaxList]; int _list;       // all that is pressed this frame
    ComputeBuffer _feetBuffer;
    readonly int[] _new = new int[256], _found = new int[32768];
    readonly int[] _ints2 = new int[2], _ints4 = new int[4];
    int _newFirst, _newCount;
    float _reach, _fineReach;       // how far the two windows show now (m): as far as they are done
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
    public int Waiting => _wide.Open + _near.Open + _wide.Again + _near.Again;      // tiles to be done from memory
    public SnowPrints Prints => _prints;
    public int GroundThings => _ground.Count;
    public Vector2 Middle => new Vector2(_at.x + N / 2, _at.y + N / 2) * Texel;

    public SnowField(SnowSettings s, SnowPrints prints)
    {
        _prints = prints;
        _landOf = new int[_wide.Count]; _sandAt = new double[_wide.Count]; _s = s; _cs = s.compute; _kSand = _cs.FindKernel("CSSand"); _kSlow = _cs.FindKernel("CSSlow"); _kSmooth = _cs.FindKernel("CSSmooth"); _kRound = _cs.FindKernel("CSRound"); _kCompose = _cs.FindKernel("CSCompose"); _kPress = _cs.FindKernel("CSPress"); _kFine = _cs.FindKernel("CSFine"); _kPressFine = _cs.FindKernel("CSPressFine");
        _top = Make("Snow, top", N); _thick = Make("Snow, thickness", N); _press = Make("Snow, prints", N); _fineTop = Make("Snow, top close by", FineN); _finePress = Make("Snow, prints close by", FineN);
        _ground = new SnowGround(s.groundShader, N + 2 * Round); _smooth = Make("Snow, ground, round", (N + 2 * Round) / 4, GraphicsFormat.R32G32_SFloat); _round = Make("Snow, ground under it", N + 2 * Round);
        _feetBuffer = new ComputeBuffer(MaxList, 64);
        _material = new Material(s.surfaceShader) { hideFlags = HideFlags.HideAndDontSave };
        _mesh = TheMesh();
        MarchingChunk.ColliderChanged += Chunk;
        s_active = this;
    }

    static RenderTexture Make(string name, int n, GraphicsFormat format = GraphicsFormat.R32_SFloat)
    {
        var t = new RenderTexture(n, n, 0, format) { name = name, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
        t.Create();
        return t;
    }

    public void Dispose()
    {
        MarchingChunk.ColliderChanged -= Chunk;
        if (s_active == this) s_active = null;
        Shader.SetGlobalVector(kField, Vector4.zero); Shader.SetGlobalVector(kFine, Vector4.zero);
        _ground.Dispose(); _feetBuffer.Release(); _feetBuffer = null;
        foreach (var t in new[] { _smooth, _round, _top, _thick, _press, _fineTop, _finePress }) { t.Release(); Object.Destroy(t); }
        Object.Destroy(_material);
        foreach (var t in new[] { _deep, _slow }) if (t != null) { t.Release(); Object.Destroy(t); }
    }

    // What of the sand is the same for all tiles this frame
    void Sand(CommandBuffer cmd, in Weather w, Vector2Int at, float dt)
    {
        _w = w; _sandClock += w.seconds; bool some = w.sand > 0.05f && _s.sandDrifts > 0f; if (some) _sandGone = 0f; else _sandGone += dt;
        _drifts = some || _deep != null && _sandGone < 20f;
        if (_drifts && _deep == null) { _deep = Make("Sand, drifts", N / 2); _slow = Make("Sand, how slow the wind is", SlowN); Empty(cmd, _deep, 0f); Empty(cmd, _slow, 1f); _slowAt = new Vector2Int(int.MinValue / 2, 0); }
        else if (_drifts && !_deep.IsCreated()) { _deep.Create(); _slow.Create(); Empty(cmd, _deep, 0f); Empty(cmd, _slow, 1f); }
        else if (!_drifts && _deep != null && !_deepEmpty) { Empty(cmd, _deep, 0f); _deepEmpty = true; }
        _phase += 0.02f * w.storm * Mathf.Min(w.seconds, 1f); float about = some ? w.sand : 0f; _sandMost = _drifts ? 0.09f * about * _s.sandDrifts : 0f;
        cmd.SetComputeVectorParam(_cs, kSandMore, new Vector4(4f + 4f * Mathf.Clamp01(0.1f * about), _phase, 0f, w.sandTop));
        if (!_drifts) return;
        if (_deepEmpty) for (int i = 0; i < _sandAt.Length; i++) _sandAt[i] = _sandClock;
        _deepEmpty = false; var way = w.sandWay.sqrMagnitude > 0.5f ? w.sandWay : Vector2.right;
        _sandWay = new Vector4(way.x, way.y, _sandMost, some ? Mathf.Clamp01(w.open / 3f) : 0f); cmd.SetComputeVectorParam(_cs, kSandWay, _sandWay);
        cmd.SetComputeVectorArrayParam(_cs, kPosts, _ground.Posts); cmd.SetComputeVectorArrayParam(_cs, kPostsHigh, _ground.PostsHigh); cmd.SetComputeIntParam(_cs, kPostCount, _ground.PostCount);
        cmd.SetComputeTextureParam(_cs, _kSand, kRound, _round); cmd.SetComputeTextureParam(_cs, _kSand, kSandOut, _deep); cmd.SetComputeTextureParam(_cs, _kSand, kSandSlow, _slow);
        // the wakes the fluid knows, over half a minute; without the fluid there are none in the wind's texture, and the ground and the trunks have to do
        var f = WindField.Instance; var tex = f != null && f.Mode == WindMode.Fluid ? Shader.GetGlobalTexture(kWindTex) : null; var on = Shader.GetGlobalVector(kWindOrigin);
        _fluid = tex != null && on.w > 0f; if (!_fluid || w.storm < 0.05f) return;
        cmd.SetComputeVectorParam(_cs, kSlowAt, new Vector4(at.x * Texel, at.y * Texel, _slowAt.x * Texel, _slowAt.y * Texel)); cmd.SetComputeVectorParam(_cs, kSlowHow, new Vector4(1f - Mathf.Exp(-dt / 25f), 0f, Side, 0f)); _slowAt = at;
        cmd.SetComputeVectorParam(_cs, kWindOrigin, on); cmd.SetComputeTextureParam(_cs, _kSlow, kWindTex, tex); cmd.SetComputeTextureParam(_cs, _kSlow, kSlowOut, _slow); cmd.DispatchCompute(_cs, _kSlow, SlowN / 8, SlowN / 8, 1);
    }
    float _sandGone = 1e3f; bool _deepEmpty = true;
    // Where the drifts are deepest now, not under what they lie at: world place, m, and the way the wind blew. It reads the texture back: for a look, not every frame
    public void FindDrift(Action<Vector3, float, Vector2> found)
    {
        if (!_drifts || _deepEmpty) { found(default, 0f, default); return; }
        var at = _at; var way = new Vector2(_sandWay.x, _sandWay.y); var posts = new Vector4[_ground.PostCount]; Array.Copy(_ground.Posts, posts, posts.Length); float y = _w.viewer.y;
        AsyncGPUReadback.Request(_deep, 0, r =>
        {
            if (r.hasError) return;
            var d = r.GetData<float>(); int n = N / 2; float cell = 2f * Texel, best = 0f; var p = Vector3.zero;
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++)
            {
                float x = (at.x / 2 + i + 0.5f) * cell, z = (at.y / 2 + j + 0.5f) * cell, h = d[(at.y / 2 + j & n - 1) * n + (at.x / 2 + i & n - 1)]; if (h <= best) continue;
                bool under = false; foreach (var o in posts) if ((o.x - x) * (o.x - x) + (o.y - z) * (o.y - z) < 1.1f * o.z * o.z) { under = true; break; }
                if (!under) { best = h; p = new Vector3(x, y, z); }
            }
            found(p, best, way);
        });
    }
    static void Empty(CommandBuffer cmd, RenderTexture t, float to) { cmd.SetRenderTarget(t); cmd.ClearRenderTarget(false, true, new Color(to, 0f, 0f, 0f)); }
    // A tile a little on its way to what the wind makes of it; one that comes in at once, as if it had been there all along
    void Sand(CommandBuffer cmd, int i, bool fresh)
    {
        if (!_drifts) return;
        var c = _wide.Corner(i); float s = Mathf.Min((float)(_sandClock - _sandAt[i]), 60f); _sandAt[i] = _sandClock; float blows = Mathf.Clamp01(3f * _w.storm);
        float more = _w.byHand ? 1f - Mathf.Exp(-s / 1.5f) : blows * (1f - Mathf.Exp(-s / 30f)), less = _w.byHand ? more : 1f - Mathf.Exp(-s / (_w.sand > 0.05f ? Mathf.Lerp(90f, 60f, blows) : 4f)); if (fresh) more = less = 1f;
        Rect(cmd, c.x, c.y, Step, Step); cmd.SetComputeVectorParam(_cs, kSandGoes, new Vector4(more, less, _fluid ? 1f : 0f, 1f / Side)); cmd.DispatchCompute(_cs, _kSand, Step / 16, Step / 16, 1);
        if (!fresh) return;
        cmd.SetComputeVectorParam(_cs, kSandMore, new Vector4(4f, _phase, 1f, _w.sandTop)); for (int k = 0; k < 10; k++) cmd.DispatchCompute(_cs, _kSand, Step / 16, Step / 16, 1);
        cmd.SetComputeVectorParam(_cs, kSandMore, new Vector4(4f + 4f * Mathf.Clamp01(0.1f * _w.sand), _phase, 0f, _w.sandTop));
    }

    void Chunk(MarchingChunk c)
    {
        var b = c.WorldBounds; var m = Middle;
        if (Mathf.Abs(b.center.x - m.x) < b.extents.x + 0.5f * Side && Mathf.Abs(b.center.z - m.y) < b.extents.z + 0.5f * Side) _lookIn = Mathf.Min(_lookIn, 0.1f);
    }

    // Something presses into the snow: the middle of its underside (world), its radius, half its length along the ground (which is also the way it points); how much of
    // the snow it leaves lying 0..1 and how high a rim it pushes up, a share of the depth; its shape close by. Remembered also where no window is.
    public bool Press(Vector3 under, float radius, Vector2 along, float leave, float rim, SnowShape shape = SnowShape.Round, int side = 1, int toes = 0, bool stands = false)
    {
        if (_depth <= 0.01f && _sandMost <= 0.01f || _newCount >= _new.Length) return false;
        int n = _prints.Add(new SnowPrint
        {
            under = under, radius = Mathf.Clamp(radius, 0.03f, 3f), along = Vector2.ClampMagnitude(along, 3f), leave = leave, rim = rim, shape = (sbyte)shape, side = (sbyte)(side < 0 ? -1 : 1),
            toes = (byte)Mathf.Clamp(toes, 0, 6), own = (byte)(_prints.Newest % 61 + 1), depth = _depth, sand = _sandMost, fill = (float)_fill,
        });
        _new[(_newFirst + _newCount++) % _new.Length] = n;
        return true;
    }

    // Once a frame, after the feet. cmd: executed by the caller right after.
    public void Tick(CommandBuffer cmd, in Weather w, float dt)
    {
        var at = new Vector2Int(Corner(w.viewer.x, _at.x, Texel, Step, N), Corner(w.viewer.z, _at.y, Texel, Step, N));
        var fineAt = new Vector2Int(Corner(w.viewer.x, _fineAt.x, FineTexel, FineStep, FineN), Corner(w.viewer.z, _fineAt.y, FineTexel, FineStep, FineN));
        bool lost = !_top.IsCreated();
        if (lost) { _smooth.Create(); _round.Create(); _top.Create(); _thick.Create(); _press.Create(); _fineTop.Create(); _finePress.Create(); _wide.Lost(); _near.Lost(); }
        if (!_ground.Texture.IsCreated()) _ground.Texture.Create();
        bool moved = !_has || lost || at != _at; _at = at; _fineAt = fineAt; _has = true; _viewer = w.viewer;
        _wide.MoveTo(at); _near.MoveTo(fineAt);

        _lookIn -= dt; bool other = false, smooth = false;
        if (moved || _lookIn <= 0f)
        {
            _lookIn = 2f;
            var m = Middle;
            other = _ground.Scan(new Vector3(m.x, w.viewer.y, m.y), 0.5f * Side + Round * Texel);
            if (moved || other) { _ground.Draw(cmd, new Vector2(at.x - Round, at.y - Round) * Texel, Side + 2f * Round * Texel); smooth = true; }
        }

        // A leap (the slider, much snow at once, other ground) is laid everywhere in one frame, so no edge runs over the snow. What only creeps goes in turns.
        float depth = Mathf.Min(w.depth, _s.thickest);
        bool leap = Mathf.Abs(depth - _laid) > 0.002f || (w.drift - _drift).sqrMagnitude > 0.0025f || w.quickly && w.land != _land; _depth = depth; _land = w.land;
        _list = 0;
        if (leap) { _laid = depth; _drift = w.drift; }

        cmd.SetComputeVectorParam(_cs, kField, new Vector4(Texel, N, 1f / Side, 1f)); cmd.SetComputeVectorParam(_cs, kFine, FineVector);
        cmd.SetComputeVectorParam(_cs, kLies, new Vector4(_depth, w.height, w.perMetre, Mathf.Clamp(0.01f * _s.closedAt + 0.005f, 0.02f, 0.05f)));
        cmd.SetComputeVectorParam(_cs, kLandAt, Land); cmd.SetComputeVectorParam(_cs, kHere, Here); cmd.SetComputeVectorParam(_cs, kFar, Far);
        cmd.SetComputeVectorParam(_cs, kDrift, new Vector4(_drift.x, _drift.y, _s.uneven, _s.hollows));
        _ints2[0] = at.x - Round; _ints2[1] = at.y - Round; cmd.SetComputeIntParams(_cs, kGroundAt, _ints2);
        if (smooth)
        {
            cmd.SetComputeTextureParam(_cs, _kSmooth, kGround, _ground.Texture); cmd.SetComputeTextureParam(_cs, _kSmooth, kSmoothOut, _smooth); int n = (_smooth.width + 7) / 8;
            cmd.DispatchCompute(_cs, _kSmooth, n, n, 1);
            cmd.SetComputeTextureParam(_cs, _kRound, kGround, _ground.Texture); cmd.SetComputeTextureParam(_cs, _kRound, kSmooth, _smooth); cmd.SetComputeTextureParam(_cs, _kRound, kRoundOut, _round); n = (_round.width + 7) / 8;
            cmd.DispatchCompute(_cs, _kRound, n, n, 1);
        }
        Sand(cmd, w, at, dt);
        Texture wet = Or(Shader.GetGlobalTexture(kWaterWet)), floor = Or(Shader.GetGlobalTexture(kWaterFloor));
        Under(cmd, _kCompose, wet, floor); Under(cmd, _kPress, wet, floor); Under(cmd, _kPressFine, wet, floor);
        var sand = SandSystem.Active != null ? SandSystem.Active.Field : null; bool sandy = sand != null; if (sandy) sand.Under(cmd, _cs, _kCompose); else SandField.Bare(cmd, _cs, _kCompose);
        Out(cmd, _kCompose); Out(cmd, _kPress); OutFine(cmd, _kFine); OutFine(cmd, _kPressFine);

        if ((leap || other) && _wide.Open < _wide.Count)
        {
            Compose(cmd, at.x, at.y, N, N, 1f, false, true); Fine(cmd, fineAt.x, fineAt.y, FineN, FineN, 1f, false, true);
            for (int i = 0; i < _wide.Count; i++) { _wide.Laid(i, _depth, other); _landOf[i] = _land; }
            for (int i = 0; i < _near.Count; i++) _near.Laid(i, _depth, other);
        }
        Age(cmd, w.fill > 0.001f, sandy || _sandy); _sandy = sandy;

        Feet = 0;
        for (; _newCount > 0 && Feet < MaxFeet; _newFirst = (_newFirst + 1) % _new.Length, _newCount--)
        {
            if (!_prints.Get(_new[_newFirst], out var p)) continue;
            bool foot = p.shape != (int)SnowShape.Round && _landings < MaxFeet;
            if (foot) { _landing[_landings++] = new Landing { print = _new[_newFirst] }; continue; }
            if (Stamp(cmd, p)) Feet++;
        }
        // Feet that are going down: the same print again and again, deeper each time. When one has come to rest, what is round it is made again from memory, where every
        // print counts once: so it is the same whether one stayed or comes back.
        Vector2 from = Vector2.positiveInfinity, to = Vector2.negativeInfinity;
        for (int i = 0; i < _landings; i++)
        {
            ref var l = ref _landing[i]; l.age += dt; bool there = _prints.Get(l.print, out var p);
            if (there && l.age < kSinks) continue;
            if (there) { var c = new Vector2(p.under.x, p.under.z); var by = Vector2.one * (p.ReachIn(_depth + _sandMost) + 0.13f);      // SnowPrints.Add may have dropped one that near
                from = Vector2.Min(from, c - by); to = Vector2.Max(to, c + by); Feet++; }
            _landing[i--] = _landing[--_landings];
        }
        if (to.x > from.x) { Again(cmd, _wide, from, to, false); Again(cmd, _near, from, to, true); }
        for (int i = 0; i < _landings; i++)
            if (_prints.Get(_landing[i].print, out var p))
            {
                if (Stamp(cmd, p, Mathf.SmoothStep(0f, 1f, _landing[i].age / kSinks), true)) Feet++;
            }
        Remember(cmd);
        if (_list > 0) _feetBuffer.SetData(_feet, 0, 0, _list);
        var v = new Vector2(w.viewer.x, w.viewer.z);
        // back out no faster than one can follow, in at once
        _reach = Mathf.Min(Mathf.Min(Reach, _wide.Clear(v) - 0.25f), _reach + 40f * dt); _fineReach = Mathf.Min(Mathf.Min(FineReach, _near.Clear(v) - 0.25f), _fineReach + 12f * dt);
        _reach = Mathf.Max(_reach, 0f); _fineReach = Mathf.Max(_fineReach, 0f);

        Shader.SetGlobalVector(kField, new Vector4(Texel, N, 1f / Side, 1f)); Shader.SetGlobalVector(kFine, FineVector);
        Shader.SetGlobalVector(kFieldAt, FieldAt(w.viewer));
        Shader.SetGlobalTexture(kTop, _top); Shader.SetGlobalTexture(kThick, _thick); Shader.SetGlobalTexture(kPress, _press);
        Shader.SetGlobalTexture(kFineTop, _fineTop); Shader.SetGlobalTexture(kFinePress, _finePress);
    }
    Vector3 _viewer;
    float _laid = -1f;       // the depth all was laid for in one go, the last time
    int _land; readonly int[] _landOf;       // SnowLandView.Step, now and of the wide tiles
    Vector4 FineVector => new Vector4(FineTexel, FineN, 1f / FineSide, _fineReach);

    // What is not known yet or has to be done again: laid afresh, and in the same frame every print that is remembered there, in the order they were made. The nearest first.
    void Remember(CommandBuffer cmd)
    {
        var v = new Vector2(_viewer.x, _viewer.z);
        for (int presses = 0, tiles = 0; presses < MaxPresses && _list < MaxList / 2 && tiles < MaxTiles; tiles++)
        {
            int a = _wide.Next(v, out float away), b = _near.Next(v, out float awayFine);
            if (a < 0 && b < 0) return;
            presses += b >= 0 && (a < 0 || awayFine + 2.5f < away) ? Again(cmd, _near, b, true) : Again(cmd, _wide, a, false);      // the fine one lies on the wide one
        }
    }
    int Again(CommandBuffer cmd, SnowTiles t, int i, bool fine)
    {
        var c = t.Corner(i); if (!fine) Sand(cmd, i, !t.Ready(i)); t.Done(i, _depth, _fill); if (!fine) _landOf[i] = _land;
        return Again(cmd, c.x, c.y, t.Size, t.Size, t.Texel, fine);
    }
    int Again(CommandBuffer cmd, int x, int z, int w, int h, float texel, bool fine)
    {
        if (fine) Fine(cmd, x, z, w, h, 1f, true); else Compose(cmd, x, z, w, h, 1f, true);
        int found = _prints.Gather(new Vector2(x, z) * texel, new Vector2(x + w, z + h) * texel, _found), done = 0;
        for (int k = Mathf.Max(0, found - (MaxList - _list)); k < found; k++) if (!Lands(_found[k]) && _prints.Get(_found[k], out var p) && List(p, 1f, false)) done++;
        Press(cmd, fine, x, z, w, h, _list - done, done);
        return done;
    }
    // A part of the ground (m), as far as the window has it
    void Again(CommandBuffer cmd, SnowTiles t, Vector2 from, Vector2 to, bool fine)
    {
        int x0 = Mathf.Max(t.At.x, Mathf.FloorToInt(from.x / t.Texel)), x1 = Mathf.Min(t.At.x + t.N, Mathf.CeilToInt(to.x / t.Texel)), z0 = Mathf.Max(t.At.y, Mathf.FloorToInt(from.y / t.Texel)), z1 = Mathf.Min(t.At.y + t.N, Mathf.CeilToInt(to.y / t.Texel));
        if (x1 <= x0 || z1 <= z0) return;
        for (int i = 0; i < t.Count; i++)       // its tiles first brought up to now: what is made here is as old as that
        {
            var c = t.Corner(i);
            if (t.Ready(i) && c.x < x1 && c.x + t.Size > x0 && c.y < z1 && c.y + t.Size > z0) Age(cmd, t, i, fine);
        }
        Again(cmd, x0, z0, x1 - x0, z1 - z0, t.Texel, fine);
    }
    bool Lands(int print) { for (int i = 0; i < _landings; i++) if (_landing[i].print == print) return true; return false; }

    static Texture Or(Texture t) => t != null ? t : Texture2D.blackTexture;
    Vector4 FieldAt(Vector3 v) => new Vector4(v.x, _reach, v.z, Fade);

    // A window's corner: the viewer in its middle, on whole steps, and only once they are more than 5/8 of a step from it, so standing on a line does not toggle it.
    int Corner(float x, int now, float texel, int step, int n) => _has && Mathf.Abs(x / texel - (now + n / 2)) < 0.625f * step ? now : Axis(x, texel, step, n);
    public static int Axis(float x, float texel = Texel, int step = Step, int n = N) => Mathf.RoundToInt(x / (texel * step)) * step - n / 2;

    // Tiles in turn: prints fill, and the depth creeps. In small steps, so no edge shows between tiles done and tiles to come.
    // sandy: what lies under it may have changed
    void Age(CommandBuffer cmd, bool all, bool sandy)
    {
        bool prints = _prints.Count > 0; _sandLeft = sandy ? _wide.Count : Mathf.Max(0, _sandLeft - 12); sandy = _sandLeft > 0;
        Age(cmd, _wide, prints, sandy, all ? _wide.Count : 12, false); Age(cmd, _near, prints, sandy, all ? _near.Count : 3, true);
    }
    bool _sandy; int _sandLeft;       // when the sand is gone: once round
    void Age(CommandBuffer cmd, SnowTiles t, bool prints, bool sandy, int left, bool fine)
    {
        for (int k = 0; k < t.Count && left > 0; k++)
        {
            int i = t.Turn(); if (!t.Ready(i)) continue;
            float fill = (float)(_fill - t.Fill(i)); bool deeper = !fine && (_drifts && (_w.storm > 0.01f || _w.byHand || _w.sand <= 0.05f || _sandClock - _sandAt[i] > 10.0) || Mathf.Abs(t.Lay(i) - _depth) > 0.0003f || _landOf[i] != _land);
            if (!deeper && !sandy && (!prints || fill < 0.0001f)) continue;
            left--; Age(cmd, t, i, fine);
        }
    }
    void Age(CommandBuffer cmd, SnowTiles t, int i, bool fine)
    {
        var c = t.Corner(i); int n = t.Size; float stays = Mathf.Exp((float)(t.Fill(i) - _fill) / FadeOver); t.Aged(i, _fill);
        if (fine) { Fine(cmd, c.x, c.y, n, n, stays, false); return; }
        bool other = _drifts || Mathf.Abs(t.Lay(i) - _depth) >= 1e-6f || _landOf[i] != _land; Sand(cmd, i, false);
        Compose(cmd, c.x, c.y, n, n, stays, false, other);
        if (!other) return;
        // the fine ones on it, and two more all round, whose curve reaches into it
        t.Laid(i, _depth, false); _landOf[i] = _land;
        int x0 = Mathf.Max(_fineAt.x, 4 * (c.x - 2)), x1 = Mathf.Min(_fineAt.x + FineN, 4 * (c.x + n + 2)), z0 = Mathf.Max(_fineAt.y, 4 * (c.y - 2)), z1 = Mathf.Min(_fineAt.y + FineN, 4 * (c.y + n + 2));
        if (x1 > x0 && z1 > z0) Fine(cmd, x0, z0, x1 - x0, z1 - z0, 1f, false, true);
    }

    // other: the snow may be thinner than the last time, and the prints with it
    void Compose(CommandBuffer cmd, int x, int z, int w, int h, float stays, bool fresh, bool other = false)
    {
        cmd.SetComputeVectorParam(_cs, kFill, new Vector4(stays, other ? 1f : 0f, fresh ? 1f : 0f, 0f));
        Rect(cmd, x, z, w, h);
        cmd.DispatchCompute(_cs, _kCompose, (w + 7) / 8, (h + 7) / 8, 1);
    }
    void Fine(CommandBuffer cmd, int x, int z, int w, int h, float stays, bool fresh, bool other = false)
    {
        cmd.SetComputeVectorParam(_cs, kFill, new Vector4(stays, other ? 1f : 0f, fresh ? 1f : 0f, 0f));
        Rect(cmd, x, z, w, h);
        cmd.DispatchCompute(_cs, _kFine, (w + 7) / 8, (h + 7) / 8, 1);
    }

    // Puts a print on the list, as much of it as is left by now. False: nothing is.
    bool List(in SnowPrint p, float share, bool goesOn)
    {
        float stays = share * Mathf.Exp((float)(p.fill - _fill) / FadeOver);
        if (stays * (p.depth + _sandMost) < 0.002f || _list >= MaxList) return false;
        _feet[_list++] = new Foot
        {
            foot = new Vector4(p.under.x, p.under.y, p.under.z, p.radius), to = new Vector4(p.along.x, p.along.y, p.leave, p.rim), shape = new Vector4(p.shape, p.side, p.toes, p.own + (_sandMost > 0f && p.sand != _sandMost ? Mathf.Clamp(p.sand / (p.sand + _sandMost), 0.001f, 0.998f) : 0f)),      // behind the point: how deep the drifts could be then, s / (s + now), 0: as now
            was = new Vector4(p.depth == _depth ? 0f : p.depth, stays, goesOn ? 1f : 0f, p.ReachIn(_depth + _sandMost)),
        };
        return true;
    }
    void Press(CommandBuffer cmd, bool fine, int x, int z, int w, int h, int first, int count)
    {
        if (count <= 0) return;
        _ints2[0] = first; _ints2[1] = count; cmd.SetComputeIntParams(_cs, kList, _ints2); int k = fine ? _kPressFine : _kPress;
        cmd.SetComputeBufferParam(_cs, k, kFeet, _feetBuffer);
        Rect(cmd, x, z, w, h);
        cmd.DispatchCompute(_cs, k, (w + 7) / 8, (h + 7) / 8, 1);
    }
    // One print into both windows. False: not in there.
    bool Stamp(CommandBuffer cmd, in SnowPrint p, float share = 1f, bool goesOn = false)
    {
        if (!List(p, share, goesOn)) return false;
        Stamp(cmd, p, true, _fineAt, FineN, FineTexel); return Stamp(cmd, p, false, _at, N, Texel);
    }
    bool Stamp(CommandBuffer cmd, in SnowPrint p, bool fine, Vector2Int at, int n, float texel)
    {
        float reach = p.ReachIn(_depth + _sandMost);
        int x0 = Mathf.Max(at.x, Mathf.FloorToInt((p.under.x - reach) / texel)), x1 = Mathf.Min(at.x + n, Mathf.CeilToInt((p.under.x + reach) / texel) + 1);
        int z0 = Mathf.Max(at.y, Mathf.FloorToInt((p.under.z - reach) / texel)), z1 = Mathf.Min(at.y + n, Mathf.CeilToInt((p.under.z + reach) / texel) + 1);
        if (x1 <= x0 || z1 <= z0) return false;
        Press(cmd, fine, x0, z0, x1 - x0, z1 - z0, _list - 1, 1);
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
        cmd.SetComputeTextureParam(_cs, k, kSandLies, _deep != null ? _deep : Texture2D.blackTexture);
        cmd.SetComputeTextureParam(_cs, k, kMap, Map != null ? Map : Texture2D.blackTexture); cmd.SetComputeTextureParam(_cs, k, kGround, _ground.Texture); cmd.SetComputeTextureParam(_cs, k, kRound, _round); cmd.SetComputeTextureParam(_cs, k, kSmooth, _smooth); cmd.SetComputeTextureParam(_cs, k, kWaterWet, wet); cmd.SetComputeTextureParam(_cs, k, kWaterFloor, floor);
    }

    // For GrassScatter.compute's cull, which drops blades that lie under the snow (Shaders/Snow/SnowGrass.hlsl). Without snow: bound all the same, and off.
    public static void BindGrass(CommandBuffer cmd, ComputeShader cs, int kernel)
    {
        var f = s_active; bool on = f != null && f._has;
        cmd.SetComputeVectorParam(cs, kField, on ? new Vector4(Texel, N, 1f / Side, 1f) : Vector4.zero);
        cmd.SetComputeFloatParam(cs, kGrassSand, !on || !f._drifts ? 0f : f._w.sandTop > 0f ? f._w.sandTop : -Mathf.Clamp01(f._w.sand));
        cmd.SetComputeVectorParam(cs, kFieldAt, on ? f.FieldAt(f._viewer) : Vector4.zero);
        cmd.SetComputeTextureParam(cs, kernel, kThick, on ? f._thick : Texture2D.blackTexture); cmd.SetComputeTextureParam(cs, kernel, kTop, on ? f._top : Texture2D.blackTexture);
        cmd.SetComputeTextureParam(cs, kernel, kPress, on ? f._press : Texture2D.blackTexture);
        cmd.SetComputeVectorParam(cs, kHere, Here); cmd.SetComputeVectorParam(cs, kLook, Look); cmd.SetComputeVectorParam(cs, kArea, Area); cmd.SetComputeVectorParam(cs, kFar, Far); cmd.SetComputeVectorParam(cs, kLandAt, Land);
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
    static Mesh s_mesh;     // 180,000 vertices: once
    static Mesh TheMesh() => s_mesh != null ? s_mesh : s_mesh = BuildMesh();
    // While the scene starts: builds the mesh and draws it for a frame with nothing to be seen of it, so that its shader is there when the snow comes.
    public static void Warm(SnowSettings s, Vector3 viewer, ref Material material)
    {
        if (material == null) material = new Material(s.surfaceShader) { hideFlags = HideFlags.HideAndDontSave };
        var black = Texture2D.blackTexture; foreach (int id in new[] { kTop, kThick, kPress, kFineTop, kFinePress }) Shader.SetGlobalTexture(id, black);     // no snow anywhere: every pixel is dropped
        var p = new RenderParams(material) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true, worldBounds = new Bounds(viewer, Vector3.one * 100f) };
        material.SetVector(kMesh, new Vector4(viewer.x, viewer.z, 0f, 0f)); Graphics.RenderMesh(p, TheMesh(), 0, Matrix4x4.identity);
    }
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
