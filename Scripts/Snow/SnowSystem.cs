using System.Diagnostics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

// Snow that lies: takes its depth from the weather, tells every lit shader (Shaders/Sky/SkyWet.hlsl) and keeps the soft surface round the viewer (SnowField) with
// the prints of who walks there (SnowTracks). Installs itself on Play, in every scene; without a sky and without a depth by hand it does nothing. SNOW.md.
[DefaultExecutionOrder(600)]        // after SkySystem and after whoever moves in LateUpdate
public sealed class SnowSystem : MonoBehaviour
{
    public static SnowSystem Active { get; private set; }
    public static float HandDepth = -1f;                    // cm everywhere, -1: SnowSettings.byHand, then the weather
    public static float HandSand = -1f;                     // cm of sand from a sandstorm, -1: as the storm has laid it
    public static float HandGlitter = -1f;                  // -1: SnowSettings.glitter
    public static bool Lies { get; private set; }           // there is snow on the ground somewhere on the weather's map
    // cm lying at a place, as shown
    public static float DepthAt(Vector3 world)
    {
        var a = Active;
        if (a == null || !Lies) return 0f;
        float cm = a._cm;
        if (a._places > 0f && a._sky != null && (world - a._viewer).sqrMagnitude > 1000f * 1000f) cm = a._s.amount * (SkyWeather.SnowDepthAt(world) + a._extra) + SandCover.Film(a._sand.At(world).x);
        return cm * Mathf.Clamp(1f + (world.y - a._height) * a._perMetre, 0f, 2.5f) * a.Laid(world);
    }
    // For anything of the game's own: a mark in the soft snow, while there is some. It is remembered until it has filled up. See SnowField.Press.
    public static bool Press(Vector3 under, float radius, Vector2 along = default, float leave = 0f, float rim = 0.25f, SnowShape shape = SnowShape.Round, int side = 1, int toes = 0) =>
        SnowField.Active != null && SnowField.Active.Press(under, radius, along, leave, rim, shape, side, toes);

    // Whoever draws grass, every frame: the ground stands in for its blades from (m) to (m) on, where the last one is, and is then as white as they are.
    // height and variation (share) of a blade, and how many a m2 times how wide (1/m).
    public static void Grass(float from, float to, float height, float variation, float perM2, float width)
    {
        s_grassAt = Time.frameCount; s_grassFrom = 0.6f * from; s_grassTo = Mathf.Max(to, 0.6f * from + 1f); s_blades = new Vector4(height, variation, perM2 * width * 0.75f, 0f);     // 0.75: it tapers
    }
    float Laid(Vector3 at) => _land != null ? _land.Share(at.x, at.z) : 1f;
    static int s_grassAt = -10; static float s_grassFrom, s_grassTo; static Vector4 s_blades;

    static readonly int kHere = Shader.PropertyToID("_SnowHere"), kLook = Shader.PropertyToID("_SnowLook"), kGlint = Shader.PropertyToID("_SnowGlint"), kGlintB = Shader.PropertyToID("_SnowGlintB"), kSun = Shader.PropertyToID("_SnowSun"), kArea = Shader.PropertyToID("_SnowArea"),
        kMap = Shader.PropertyToID("_SnowMap"), kGrain = Shader.PropertyToID("_SnowGrain"), kGrainOut = Shader.PropertyToID("_Grain"),
        kDrifts = Shader.PropertyToID("_SnowDrifts"), kDriftsOut = Shader.PropertyToID("_DriftsOut"), kFar = Shader.PropertyToID("_SnowFar"), kLandAt = Shader.PropertyToID("_SnowLandAt"),
        kSandOn = Shader.PropertyToID("_SandOn"), kSandTint = Shader.PropertyToID("_SandTint"), kSandRipples = Shader.PropertyToID("_SandRipples"), kSandWind = Shader.PropertyToID("_SandWind"),
        kMeadow = Shader.PropertyToID("_SnowMeadow"), kMeadowAt = Shader.PropertyToID("_SnowMeadowAt"), kMeadowOut = Shader.PropertyToID("_MeadowOut"), kMeadowBlades = Shader.PropertyToID("_MeadowBlades");
    const float kHigher = 1f / 400f;        // share more of it for every metre up, in the game
    const float kFieldFrom = 1.0f, kFieldTo = 0.5f;      // cm

    SnowSettings _s;
    SkySystem _sky; SkyWeather _weather;
    SnowField _field; SnowTracks _tracks;
    readonly SnowPrints _prints = new SnowPrints();
    static readonly System.Func<Vector3, float> s_depthAt = DepthAt;
    CommandBuffer _cmd;
    RenderTexture _grain, _drifts, _meadow; Vector4 _meadowOf, _meadowLook; float _meadowFar;
    SnowTrail _trail;
    Vector2 _ripples = Vector2.right;
    readonly SandCover _sand = new SandCover(); float _snow;      // _snow: cm of snow at the viewer; _cm: with the sand
    SnowLandView _land; SnowBlow _blow;
    readonly Vector2[] _mapData = new Vector2[SkyWeatherGrid.N * SkyWeatherGrid.N];
    int _mapVersion = -1;
    float _mapMost, _mapExtra, _cm, _extra, _melt, _height, _perMetre, _places, _emitterIn;
    Vector2 _drift;
    Vector3 _viewer;
    bool _on, _first = true;
    FootprintEmitter _emitter; bool _quiet;
    readonly Stopwatch _watch = new Stopwatch();

    public SnowSettings Settings => _s;
    public float Glitter => Mathf.Max(0f, HandGlitter >= 0f ? HandGlitter : _s.glitter);
    public SnowField Field => _field;
    public float Depth => _snow;            // cm at the viewer
    public float Sand => _sand.Cm;          // cm of sand at the viewer
    public float Heaped => _heap;           // cm of snow a snowstorm has blown about, for the drifts behind things: not on the open ground, not in Depth
    public void FindDrift(System.Action<Vector3, float, Vector2> found) { if (_field != null) _field.FindDrift(found); else found(default, 0f, default); }     // the deepest drift near the viewer: place, m, the way it blew
    public float CpuMs { get; private set; }
    public float LandMs => _land != null ? _land.LastMs : 0f;       // of a thread of its own, the last time the wind laid it
    public string Blowing => _blow == null ? "" : $"streamers {_blow.Streams:0.00}, plumes {_blow.Plumes}";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        HandDepth = HandGlitter = HandSand = -1f; s_grassAt = -10;
        if (Active != null) return;
        var s = Resources.Load<SnowSettings>("Snow/Snow");
        if (s == null) return;
        var go = new GameObject("Snow"); DontDestroyOnLoad(go);
        go.AddComponent<SnowSystem>()._s = s;
    }

    void OnEnable() { Active = this; _first = true; }
    void OnDisable() { Off(); if (_grain != null) { _grain.Release(); Destroy(_grain); _grain = null; } if (_drifts != null) { _drifts.Release(); Destroy(_drifts); _drifts = null; } if (_meadow != null) { _meadow.Release(); Destroy(_meadow); _meadow = null; } _mapVersion = -1; _cmd?.Release(); _cmd = null; if (Active == this) Active = null; }

    void Off()
    {
        Shader.SetGlobalVector(kSandOn, Vector4.zero);
        Shader.SetGlobalVector(kHere, Vector4.zero); Shader.SetGlobalVector(kArea, Vector4.zero); Shader.SetGlobalVector(kFar, Vector4.zero); Shader.SetGlobalVector(kMeadowAt, Vector4.zero); Shader.SetGlobalVector(kLandAt, SnowField.Land = Vector4.zero); _trail?.Dispose(); _trail = null; _land?.Dispose(); _land = null; _blow?.Dispose(); _blow = null; _mapVersion = -1; SnowField.Here = SnowField.Area = SnowField.Far = Vector4.zero;
        Lies = false; _on = false; Release();
    }
    void Over(bool on) { if (on) _over ??= new SnowOver(_s.terrainShader); else { _over?.Dispose(); _over = null; } }
    SnowOver _over;
    void Release() { Over(false); _field?.Dispose(); _field = null; Quiet(false); }

    void LateUpdate()
    {
        if (_s == null || !_s.on || PlanetGravity.TryGetCenter(out _, out _)) { if (_on) Off(); return; }
        var sky = SkySystem.Active;
        if (sky != _sky) { _sky = sky; _weather = null; _first = true; }
        if (_weather == null && sky != null && (_weather = sky.Get<SkyWeather>()) != null) { _mapVersion = -1; _first = true; }
        bool weather = _weather != null && _sky.Running;
        float hand = HandDepth >= 0f ? HandDepth : _s.byHand;
        if (!weather && hand < 0f && HandSand < 0f) { if (_on) Off(); return; }
        _watch.Restart();

        float dt = Time.deltaTime, t = dt;       // t: on the world's clock, but one that runs very fast or stands still must not flicker or stop it
        bool jumped = _first; float sea = 0f; int side = 1;
        if (weather)
        {
            var f = _sky.Frame; _viewer = f.camera; t = Mathf.Clamp(f.worldDt, f.dt, 8f * f.dt); jumped |= f.jumped;
            _leapt = !_first && f.jumped ? Mathf.Clamp((float)(f.days - _days) * 24f, 0f, 1000f) : 0f; _days = f.days; sea = f.seaLevel; side = f.latitude < 0f ? -1 : 1;
        }
        else { _leapt = 0f; var cam = Camera.main; if (cam == null) { if (_on) Off(); return; } _viewer = cam.transform.position; }

        How(weather, hand, dt, t, jumped, sea);
        if (_warm < 3 && _s.surface && _field == null) { _warm++; SnowField.Warm(_s, _viewer, ref _warmed); if (_warm == 3) { Destroy(_warmed); _warmed = null; } }
        Lies = _cm > 0.02f || _places > 0f && _mapMost > 0.02f;
        if (!Lies) { if (_on) { Off(); _prints.Clear(); } _first = false; _watch.Stop(); return; }
        _on = true; _first = false;

        if (_grain == null || !_grain.IsCreated() || !_drifts.IsCreated()) Grain();
        Shader.SetGlobalVector(kHere, SnowField.Here = new Vector4(_cm, _height, _perMetre, 1f));
        float top = _sand.Top; Shader.SetGlobalVector(kSandOn, new Vector4(top, _places <= 0f ? -1f : HandSand >= 0f ? 0f : 1f, _s.sandWet, top > 0f || _sandFar ? 1f : 0f));
        if ((_storm > 0.05f || _blizzard > 0.05f || _sandWay == Vector2.zero) && _wind.sqrMagnitude > 1f) { var to = (_blizzard > _storm ? SnowBlow.Seen(_viewer, _wind) : _wind).normalized; if (_sandWay == Vector2.zero || jumped) _sandWay = to; _sandWay = Vector3.RotateTowards(_sandWay, to, 0.02f * t, 1f); _sandWay.Normalize(); }
        Shader.SetGlobalVector(kSandWind, new Vector4(_sandWay.x, _sandWay.y, _s.sandDrifts > 0f ? 1f : 0f, 0f));
        // the ripples stand across the wind that laid them: they turn only while there are none to be seen
        if (_sand.Cm < 0.3f && _wind.sqrMagnitude > 1f) _ripples = _wind.normalized;
        Shader.SetGlobalVector(kSandRipples, new Vector4(_ripples.x, _ripples.y, _s.sandRipples, 0f));
        if (top > 0f || _sandFar) Shader.SetGlobalVector(kSandTint, _sand.Tint(_s, _viewer, dt));
        Shader.SetGlobalVector(kFar, SnowField.Far = new Vector4(_s.surface ? _s.thickest : 0f, PixelAngle(), 0f, 0f));       // the ground beyond the soft surface is raised as much as that is thick
        Shader.SetGlobalVector(kLook, SnowField.Look = new Vector4(_s.softness, _s.sparkle * Mathf.Sqrt(Glitter), _melt, Mathf.Lerp(_s.closedAt, _s.sandCloses, Mathf.Round(top * 20f) / 20f)));
        Shader.SetGlobalVector(kGlint, new Vector4(_s.glints * Glitter, _s.glintSize, _s.glintSpread, _s.glintReach)); Shader.SetGlobalVector(kGlintB, new Vector4(_s.glintColour, _s.glintFine, _s.glintContrast, _s.glintEvening));
        Shader.SetGlobalVector(kSun, new Vector4(0f, 0.8f, -0.6f * side, _s.glintOnGrass));
        Shader.SetGlobalTexture(kGrain, _grain); Shader.SetGlobalTexture(kDrifts, _drifts);
        Land(dt, t, jumped); Meadow(); Area(); Over(MCChunkManager.Instance != null);
        _prints.Fill += _fill; _prints.Forget(SnowField.FadeOver, s_depthAt);
        Soft(dt, t);
        if (_blow != null) _blow.Tick(_viewer, _land, _cm * Laid(_viewer), _loose, _blizzard, SnowBlow.Seen(_viewer, _wind), dt, t, MCChunkManager.Instance != null);
        else if (_s.streamShader != null && _s.plumeShader != null && _loose > 0f && _wind.sqrMagnitude > 25f) _blow = new SnowBlow(_s.streamShader, _s.plumeShader);
        (_trail ??= new SnowTrail(_prints)).Tick(_viewer, dt);
        _watch.Stop();
        CpuMs = Mathf.Lerp(CpuMs, (float)_watch.Elapsed.TotalMilliseconds, 0.02f);
    }

    // How deep it is, and how it melts.
    void How(bool weather, float hand, float dt, float t, bool jumped, float sea)
    {
        float want = 0f, melt = 0f, falls = 0f; _places = 0f;
        _height = sea; _perMetre = MCChunkManager.Instance != null && hand < 0f ? kHigher : 0f;
        if (weather)
        {
            var grid = _weather.Grid; float byHand = _weather.Hand.snow, warm = SkyWeather.TemperatureAt(_viewer);
            // snow the hand has chosen falls, but the world's weather does not know of it: it is kept here
            _extra = Mathf.Clamp(_extra + (byHand > 0f ? 4f * byHand : -Mathf.Max(1.5f, 0.3f * warm)) * t / 60f, 0f, 40f);
            if (grid.Version > 0) want = SkyWeather.SnowDepthAt(_viewer);
            falls = _weather.Precipitation.Snow;
            melt = byHand > 0f ? 0f : Mathf.SmoothStep(0f, 1f, (warm - 0.5f) / 3.5f) * (1f - Mathf.Clamp01(3f * falls));
            _places = grid.Version > 0 ? 1f : 0f;
            if (_places > 0f && (grid.Version != _mapVersion || Mathf.Abs(_extra - _mapExtra) > 0.3f)) { _mapVersion = grid.Version; _mapExtra = _extra; _mapNew = true; ReadMap(); }
        }
        want = (want + _extra) * _s.amount;
        if (hand >= 0f) { want = hand; melt = 0f; _places = 0f; } else if (!weather) want = 0f;
        float before = _cm;
        _snow = jumped ? want : Mathf.Lerp(_snow, want, 1f - Mathf.Exp(-dt / (hand >= 0f ? 0.15f : 2f)));
        if (_snow < 0.01f && want <= 0f) _snow = 0f;
        _melt = jumped ? melt : Mathf.MoveTowards(_melt, melt, 0.05f * t);

        // the wind that lays it: over minutes, not gust by gust
        var blow = Vector2.zero;
        if (WindSystem.Active != null && WindSystem.Active.Sample(_viewer, 10f, out var high)) _wind = new Vector2(high.velocity.x, high.velocity.z); else _wind = Vector2.zero;
        if (WindSystem.Active != null && WindSystem.Active.Sample(_viewer, 2f, out var w)) blow = new Vector2(w.velocity.x, w.velocity.z);
        float speed = blow.magnitude;
        _storm = weather ? SkyDust.Here : 0f; _blizzard = weather ? SkyDust.Blizzard : 0f;
        _sand.Tick(_s, _viewer, weather ? SkyDust.Strength : 0f, speed, weather ? _weather.Precipitation.Rain : 0f, _snow, HandSand, dt, t, _leapt, jumped); _cm = _snow + SandCover.Film(_sand.Cm);
        if (_sand.Cm > 0f) _perMetre *= _snow / _cm;        // sand does not lie deeper higher up
        // the wind takes fresh and cold snow only: what lies packs in half a day, and what has thawed once stays
        float cold = weather && hand < 0f ? 1f - Mathf.SmoothStep(0f, 1f, (SkyWeather.TemperatureAt(_viewer) + 2f) / 2.5f) : 1f;
        _fresh = jumped || hand >= 0f || _extra > 0.5f ? 1f : falls > 0.02f ? Mathf.MoveTowards(_fresh, 1f, t / 60f) : Mathf.MoveTowards(_fresh, 0.3f, t / (12f * 60f));
        if (_melt > 0.3f) _fresh = 0f;
        _loose = cold * _fresh * (1f - _melt) * (1f - _sand.Top);
        if (speed > 1e-3f) blow *= Mathf.Clamp01((speed - 1f) / 9f) / speed;
        if (_blizzard > 0f) { var seen = SnowBlow.Seen(_viewer, _wind); if (seen.sqrMagnitude > 1f) blow = Vector2.Lerp(blow, seen.normalized, _blizzard); }
        Heap(t, jumped);
        _drift = jumped ? blow : Vector2.Lerp(_drift, blow, 1f - Mathf.Exp(-t / 90f));
        // prints: settle, drift full, and are snowed in
        _fill = _s.refill * 0.01f * ((0.3f + Mathf.Max(Mathf.Clamp01(speed / 10f), 4f * _blizzard) * (1f - _melt) * Mathf.Clamp(Mathf.Pow(Mathf.Max(0.05f, Laid(_viewer)), -1.3f), 0.15f, 1.8f)) * (t / 60f + _leapt) + (hand < 0f ? 0.6f * Mathf.Max(0f, _cm - before) : 0f));
    }
    // What a snowstorm blows into the lee of things: as fast as sand comes in a sandstorm, but no more than the snow that lies there can give. It stays as long as the snow does.
    void Heap(float t, bool jumped)
    {
        if (jumped && _snow <= 0f) _heap = 0f;
        _heap += 2.4f * _blizzard * (1f - _melt) * Mathf.Max(0f, 1f - _heap / 12f) * t / 60f;
        _heap = Mathf.Min(Mathf.Max(0f, _heap - 1.5f * _melt * (t / 60f + _leapt * 60f)), 2f * _snow); if (_blizzard <= 0f && _heap < 0.05f) _heap = 0f;
    }
    float _blizzard, _heap;
    float _loose, _fresh = 1f; Vector2 _wind;      // _loose: how willingly the snow goes with the wind; _wind: 10 m up, m/s
    float _fill, _leapt;     // _leapt: hours of the game the clock has just been set forward
    double _days;
    int _warm; Material _warmed;

    // Far off as the weather has it at the place.
    void Area()
    {
        if (_places <= 0f) { Shader.SetGlobalVector(kArea, SnowField.Area = Vector4.zero); return; }
        var g = _weather.Grid;
        float perM = SkyWeatherGrid.N / Mathf.Max(1f, 1000f * g.Size);
        Shader.SetGlobalVector(kArea, SnowField.Area = new Vector4(-1000f * g.Corner.x * perM - 0.5f, -1000f * g.Corner.y * perM - 0.5f, perM, 1f));
    }
    // Where the wind has laid it
    void Land(float dt, float t, bool jumped)
    {
        _land ??= new SnowLandView(_s.compute);
        if (_mapNew) { _mapNew = false; _land.Depths(_mapData, _mapSand); }
        if (_s.windLays) _land.Tick(_viewer, dt, t + _leapt * 60f, jumped); else if (_land.State != null) { _land.Dispose(); _land = new SnowLandView(_s.compute); _land.Depths(_mapData, _mapSand); }
        Shader.SetGlobalTexture(kMap, SnowField.Map = _land.Texture); Shader.SetGlobalVector(kLandAt, SnowField.Land = _land.Where);
    }
    bool _mapNew, _sandFar; readonly Vector2[] _mapSand = new Vector2[SkyWeatherGrid.N * SkyWeatherGrid.N];     // x how much of the top is sand
    float _storm; Vector2 _sandWay;      // of the storm: how strong, and the way it blows, turning slowly
    void ReadMap()
    {
        var ground = _weather.Grid.Ground; _mapMost = 0f; _sandFar = false; const int n = SkyWeatherGrid.N; float cell = 1000f * _weather.Grid.Size / n; var corner = 1000f * _weather.Grid.Corner;
        for (int i = 0; i < _mapData.Length; i++)
        {
            float cm = (ground[i].z + _extra) * _s.amount; var sand = _sand.At(new Vector3(corner.x + (i % n + 0.5f) * cell, 0f, corner.y + (i / n + 0.5f) * cell));
            _mapSand[i] = new Vector2(sand.x <= 0f ? 0f : cm <= 0f ? 1f : sand.y, 0f); cm += SandCover.Film(sand.x); _sandFar |= sand.x > 0f;
            _mapData[i] = new Vector2(cm, _height); if (cm > _mapMost) _mapMost = cm;
        }
    }

    void Grain()
    {
        if (_grain == null) _grain = new RenderTexture(512, 512, 0, GraphicsFormat.R8G8_UNorm, 10) { name = "Snow, grain", enableRandomWrite = true, useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
        _grain.Create();
        int k = _s.compute.FindKernel("CSGrain");
        _s.compute.SetTexture(k, kGrainOut, _grain); _s.compute.Dispatch(k, 64, 64, 1); _grain.GenerateMips();
        if (_drifts == null) _drifts = new RenderTexture(256, 256, 0, GraphicsFormat.R16G16_SFloat, 9) { name = "Snow, drifts", enableRandomWrite = true, useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
        _drifts.Create();
        k = _s.compute.FindKernel("CSDrifts");
        _s.compute.SetTexture(k, kDriftsOut, _drifts); _s.compute.Dispatch(k, 32, 32, 1); _drifts.GenerateMips();
    }

    static float PixelAngle() { var c = Camera.main; return c != null && !c.orthographic ? 2f * Mathf.Tan(0.5f * c.fieldOfView * Mathf.Deg2Rad) / Mathf.Max(1, c.pixelHeight) : 0f; }

    // What a meadow looks like from afar under every depth of snow, made anew when something about it has changed.
    void Meadow()
    {
        bool grass = Time.frameCount - s_grassAt <= 2;
        Shader.SetGlobalVector(kMeadowAt, grass ? new Vector4(s_grassFrom, s_grassTo, 0f, 1f) : Vector4.zero);
        if (!grass) return;
        var look = SnowField.Look; look.y = 0f; look.z = Mathf.Round(look.z * 50f) / 50f;
        if (_meadow != null && _meadow.IsCreated() && _meadowOf == s_blades && _meadowLook == look && _meadowFar == SnowField.Far.x) return;
        if (_meadow == null) _meadow = new RenderTexture(64, 1, 0, GraphicsFormat.R16G16B16A16_SFloat) { name = "Snow, meadow", enableRandomWrite = true, filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
        _meadow.Create(); _meadowOf = s_blades; _meadowLook = look; _meadowFar = SnowField.Far.x;
        int k = _s.compute.FindKernel("CSMeadow");
        _s.compute.SetVector(kLook, look); _s.compute.SetVector(kFar, SnowField.Far); _s.compute.SetVector(kMeadowBlades, s_blades);
        _s.compute.SetTexture(k, kMeadowOut, _meadow); _s.compute.Dispatch(k, 1, 1, 1);
        Shader.SetGlobalTexture(kMeadow, _meadow);
    }

    void Soft(float dt, float t)
    {
        bool want = _s.surface && (_sand.Cm > (_field != null ? 0.1f : 0.3f) && _s.sandDrifts > 0f || (_field != null ? _cm > kFieldTo : _cm > kFieldFrom));
        if (!want) { if (_field != null) Release(); return; }
        _field ??= new SnowField(_s, _prints); _tracks ??= new SnowTracks(false);
        _cmd ??= new CommandBuffer { name = "Snow" };
        float here = 0.01f * _cm * Mathf.Clamp(1f + (_viewer.y - _height) * _perMetre, 0f, 2.5f) * Laid(_viewer);
        _tracks.Tick(_field, Mathf.Lerp(1f - _s.printDepth, 0.4f, _sand.Top), Mathf.Lerp(_s.rim, 0.5f, _sand.Top), _viewer, Mathf.Min(here, _s.thickest), dt);
        _cmd.Clear();
        _field.Tick(_cmd, new SnowField.Weather { viewer = _viewer, depth = 0.01f * _cm, height = _height, perMetre = _perMetre, drift = _drift, fill = _fill, land = _land.Step, quickly = _land.Quickly, sand = Mathf.Max(_sand.Cm, _heap), open = _sand.Cm, sandTop = _sand.Top, sandWay = _sandWay, storm = Mathf.Max(_storm, _blizzard), seconds = t + 60f * _leapt, byHand = HandSand >= 0f }, dt);
        Graphics.ExecuteCommandBuffer(_cmd);
        _field.Draw(_viewer);

        _emitterIn -= dt;
        if (_emitterIn <= 0f)
        {
            _emitterIn = 2f;
            if (_emitter == null && MCChunkManager.Instance != null) { _emitter = FindFirstObjectByType<FootprintEmitter>(); _quiet = false; }
        }
        Quiet(_s.quietTerrainPrints && here > 0.05f);
    }

    void Quiet(bool quiet)
    {
        if (_emitter == null || quiet == _quiet || quiet && !_emitter.enabled) return;
        _emitter.enabled = !quiet; _quiet = quiet;
    }
}
