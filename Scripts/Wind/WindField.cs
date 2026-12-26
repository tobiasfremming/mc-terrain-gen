using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// The scene's wind (Scripts/Wind/WIND.md). Ghost of Tsushima's model (Rockenbeck, GDC 2021 "Blowing from the West"):
//   Vector       one global wind (WindSettings.globalDirection x globalSpeed x strengthScale); with a WindSystem in the scene
//                (Scripts/WindSystem/WIND_SYSTEM.md) direction and speed come from it instead, per texel, and the noise,
//                gusts and spawned gusts follow its speed
//   Noise        a living pressure field (three fBm layers scrolling downwind at 1 / 1.6 / 2.4 x the wind and evolving,
//                the large one domain-warped) turned into wind with World Domain's Buffer C formula: -grad p x gain +
//                Coriolis turn, then v / (1 + 0.5 |v|) x globalSpeed
//   Gusts        GoT's scrolled noise magnitude: fronts (bands across the wind, sharp leading edge, long tail) that
//                travel at the global speed; wind x (1 + gustStrength x gust), gust in the texture's b (GustAt mirrors it)
//   Vorticles    up to 256 invisible wind particles (vortex, straight gust, outward blast), summed by brute force; a CPU
//                spawner sends a few straight gusts across the field from upwind; gameplay adds more (AddVorticle)
//   Displacement the grass spring: a per-texel underdamped spring in a second, finer texture whose rest point is the
//                wind lean (absolute speed, WindSettings.leanMaxDeg / leanU0) + every GrassBender's splat (the player,
//                creatures: up to MaxBenders, uploaded each Step); AddImpulse kicks it
// Each frame Shaders/Compute/WindField.compute writes camera-centred textures (snapped to whole texels so a fixed world
// point does not swim) and this publishes them as shader globals (WindCommon.hlsl). Textures ping-pong: the Prev
// globals are last frame's, for motion vectors.
//
// One per scene, found or made by whoever needs it (WindField.Ensure): GrassLab and TerrainGrass now, trees, water and
// the gust particles later.
[DefaultExecutionOrder(-100)]
[DisallowMultipleComponent]
public class WindField : MonoBehaviour
{
    // 48 bytes; mirrors WindVorticle in WindCommon.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    public struct Vorticle
    {
        public Vector3 pos;        // world centre
        public float radius;       // m
        public Vector3 axisOrDir;  // vortex: spin axis (+y = counter-clockwise from above); gust: push/travel direction; blast: unused
        public float strength;     // m/s at the strongest point
        public float life;         // s
        public float age;          // s (dead once age >= life)
        public int kind;           // KindVortex, KindGust, KindBlast
#pragma warning disable 0169
        float _pad;
#pragma warning restore 0169
    }
    public const int KindVortex = 0, KindGust = 1, KindBlast = 2;
    public const int VorticleStride = 48;
    public const int MaxVorticles = 256;
    public const int MaxImpulsesPerFrame = 64;
    public const int MaxBenders = 64;   // GrassBender splats uploaded per Step (nearest to the target first)

    public WindSettings settings;
    [Tooltip("The field is centred here. Empty: the main camera. (Trampling comes from GrassBender components.)")]
    public Transform target;
    [Tooltip("Multiplies the global vector, the pressure-noise wind and spawned gusts (TerrainGrass: WorldConfig.windStrength). Vorticles added through the API are not scaled.")]
    public float strengthScale = 1f;
    [Tooltip("The ground is this far below the target (a camera at eye height; 0 for a player transform at the feet): spawned gusts start there.")]
    public float eyeHeight = 1.6f;
    [Tooltip("The CPU gust spawner (tests turn it off).")]
    public bool spawnGusts = true;

    // Set by a scene to override WindSettings.mode.
    [System.NonSerialized] public WindMode? mode;
    // Fluid mode's ground (world x / z -> height, m); null: the WindSystem's.
    [System.NonSerialized] public System.Func<float, float, float> ground;
    public WindMode Mode => settings == null || settings.windFluidCompute == null || settings.fluidCompute == null ? WindMode.Cheap : mode ?? settings.mode;
    public WindFluid Fluid => _fluid;   // null in Cheap mode
    // A storm set by the scene (tests, a scene without a WindSystem). Null: the WindSystem's.
    [System.NonSerialized] public StormAt? storm;
    // How stormy it is at the target, as of the last Step (WindStorm.cs).
    public StormAt Storm => _storm;
    public int Devils => _devils.Count;

    static WindField s_instance;
    public static WindField Instance => s_instance;

    // Finds the scene's WindField or makes one; fills in its settings if it has none.
    public static WindField Ensure(WindSettings settingsIfMissing = null)
    {
        if (s_instance == null) s_instance = FindFirstObjectByType<WindField>();
        if (s_instance == null)
        {
            var go = new GameObject("WindField");
            s_instance = go.AddComponent<WindField>();
        }
        if (s_instance.settings == null) s_instance.settings = settingsIfMissing;
        return s_instance;
    }

    static readonly int
        kWindTex = Shader.PropertyToID("_WindTex"), kWindTexPrev = Shader.PropertyToID("_WindTexPrev"),
        kWindInteract = Shader.PropertyToID("_WindInteract"), kWindInteractPrev = Shader.PropertyToID("_WindInteractPrev"),
        kWindOrigin = Shader.PropertyToID("_WindOrigin"), kWindOriginPrev = Shader.PropertyToID("_WindOriginPrev"),
        kWindInteractOrigin = Shader.PropertyToID("_WindInteractOrigin"), kWindInteractOriginPrev = Shader.PropertyToID("_WindInteractOriginPrev"),
        kWindGlobal = Shader.PropertyToID("_WindGlobal"), kWindVorticles = Shader.PropertyToID("_WindVorticles"),
        kWindVorticleCount = Shader.PropertyToID("_WindVorticleCount"), kWindGrass = Shader.PropertyToID("_WindGrass"),
        kWindGrassBob = Shader.PropertyToID("_WindGrassBob"), kWindGrassFlutter = Shader.PropertyToID("_WindGrassFlutter"),
        kWindFine = Shader.PropertyToID("_WindFine"), kWindFinePrev = Shader.PropertyToID("_WindFinePrev"),
        kWindSwayTime = Shader.PropertyToID("_WindSwayTime"),
        kWindIn = Shader.PropertyToID("_WindIn"), kLean = Shader.PropertyToID("_Lean"),
        // compute
        kWindOut = Shader.PropertyToID("_WindOut"), kInteractOut = Shader.PropertyToID("_InteractOut"),
        kInteractIn = Shader.PropertyToID("_InteractIn"), kVorticles = Shader.PropertyToID("_Vorticles"),
        kImpulses = Shader.PropertyToID("_Impulses"), kImpulseCount = Shader.PropertyToID("_ImpulseCount"),
        kRes = Shader.PropertyToID("_Res"), kInteractRes = Shader.PropertyToID("_InteractRes"),
        kOrigin = Shader.PropertyToID("_Origin"), kInteractOriginCs = Shader.PropertyToID("_InteractOriginCs"),
        kInteractShift = Shader.PropertyToID("_InteractShift"), kGlobal = Shader.PropertyToID("_Global"),
        kPressure = Shader.PropertyToID("_Pressure"), kAdvect = Shader.PropertyToID("_Advect"),
        kPressureInv = Shader.PropertyToID("_PressureInv"), kPressureW = Shader.PropertyToID("_PressureW"),
        kOctaves = Shader.PropertyToID("_Octaves"), kAdvect2 = Shader.PropertyToID("_Advect2"),
        kGust = Shader.PropertyToID("_Gust"), kGust2 = Shader.PropertyToID("_Gust2"), kGust3 = Shader.PropertyToID("_Gust3"),
        kEvolve = Shader.PropertyToID("_Evolve"), kSpring = Shader.PropertyToID("_Spring"),
        kBenders = Shader.PropertyToID("_Benders"), kBenderCount = Shader.PropertyToID("_BenderCount"),
        kBenderParams = Shader.PropertyToID("_BenderParams"),
        kDt = Shader.PropertyToID("_Dt"),
        kStorm = Shader.PropertyToID("_Storm"), kStormDevils = Shader.PropertyToID("_StormDevils"), kDevilsNow = Shader.PropertyToID("_WindStorm"), kDevils = Shader.PropertyToID("_WindDevils"),
        // the layered wind (WindBase.hlsl)
        kBasePrev = Shader.PropertyToID("_WindBasePrev"), kBaseNext = Shader.PropertyToID("_WindBaseNext"),
        kBaseOriginPrev = Shader.PropertyToID("_WindBaseOriginPrev"), kBaseOriginNext = Shader.PropertyToID("_WindBaseOriginNext"),
        kBaseParams = Shader.PropertyToID("_WindBaseParams");

    ComputeShader _cs;
    int _kAdvect, _kWind, _kInteract;
    readonly RenderTexture[] _wind = new RenderTexture[2];
    readonly RenderTexture[] _interact = new RenderTexture[2];
    int _cur;
    int _res, _ires;                           // texels of the noise and gusts, of the spring
    int _wres;                                 // texels of the published wind: _res, in Fluid mode the fluid's cells
    WindFluid _fluid; RenderTexture _drive;    // Fluid mode; _drive: the wind before things stand in it
    GraphicsBuffer _vortBuf, _impulseBuf, _benderBuf;
    readonly Vorticle[] _vort = new Vorticle[MaxVorticles];   // as last uploaded; age tracked on the CPU too (slot reuse)
    readonly float[] _cpuAge = new float[MaxVorticles];
    readonly List<int> _dirty = new();
    int _nextSlot;
    readonly Vector4[] _impulses = new Vector4[MaxImpulsesPerFrame * 2];
    int _impulseCount;
    readonly Vector4[] _benders = new Vector4[MaxBenders * 2];   // GrassBender.Gather layout, 2 per bender
    int _benderCount;
    System.Random _rng;
    float _spawnAcc;

    double _time;                              // seconds
    readonly double[] _advX = new double[3], _advZ = new double[3];   // metres each pressure layer has drifted
    double _gustScroll;                        // metres the gust layer has scrolled downwind (integral of the speed)
    double _gustAcross;                        // metres it is shifted across the wind (0 until the wind turns: RebaseGust)
    Vector2 _dir, _gvec;                       // this Step's unit direction and vector (m/s, x strengthScale)
    float _noiseSpeed;                         // the speed the noise scales with (before strengthScale)
    bool _hasDir;
    double _fineX, _fineZ;                     // fine-noise scroll (cells, wrapped by FinePeriod)
    Vector4 _fine, _finePrev;
    float _swayTime, _swayTimePrev;            // _time mod SwayPeriod, this frame and last (_WindSwayTime)
    Vector2Int _windTexel, _interactTexel;      // min-corner texel index (origin / texel size)
    Vector4 _origin, _originPrev, _iorigin, _ioriginPrev;
    bool _hasPrev;
    StormAt _storm; readonly WindDevils _devils = new WindDevils(11);
    bool _stormFluid, _fluidFresh; float _fluidIn = 1f;   // Cheap mode with the fluid only in a sandstorm: on, new, how much of it is let in
    bool _published;   // Step has set the shader globals (Dispose zeroes them)

    public float WindTime => (float)_time;

    // The grass sway clock wraps by this (= GRASS_SWAY_PERIOD, GrassBladeCpu.SwayPeriod). Bob and flutter snap their
    // frequencies to whole cycles per period (GrassSwayHz), so the wrap is seamless, and 2 pi hz t stays float-exact
    // however long the session runs (a raw float clock is 8 ms coarse after a day: ~0.3 rad phase steps at 6 Hz).
    public const double SwayPeriod = 256.0;
    public static float WrapSwayTime(double t)
    {
        double w = t - System.Math.Floor(t / SwayPeriod) * SwayPeriod;
        return (float)(w >= SwayPeriod ? 0.0 : w);
    }
    // The gust layer's state this frame (GustAt(xz, GustNow) = the texture's gust before the vorticles).
    public GustParams GustNow => settings != null ? GustParamsFor(settings, _hasDir ? _dir : GlobalDir(settings), _gustScroll, _gustAcross, _time) : default;
    public Vector4 Origin => _origin;
    public Vector4 InteractOrigin => _iorigin;
    public RenderTexture WindTexture => _wind[_cur];
    public RenderTexture InteractTexture => _interact[_cur];
    public GraphicsBuffer VorticleBuffer => _vortBuf;
    // GrassBender splats uploaded by the last Step.
    public int BenderCount => _benderCount;
    // The global vector after strengthScale, m/s, world x / z.
    public Vector2 GlobalVector
    {
        get
        {
            if (settings == null) return Vector2.zero;
            if (_hasDir && Layered != null) return _gvec;
            return GlobalDir(settings) * (settings.globalSpeed * strengthScale);
        }
    }

    // The speed the noise and gusts scale with, m/s, before strengthScale.
    public float BaseSpeed => _hasDir && Layered != null ? _noiseSpeed : settings != null ? settings.globalSpeed : 0f;

    // The scene's layered wind once it has something to say.
    static WindSystem Layered { get { var w = WindSystem.Active; return w != null && w.Ready ? w : null; } }

    static Vector2 GlobalDir(WindSettings s)
    {
        var d = new Vector2(s.globalDirection.x, s.globalDirection.z);
        return d.sqrMagnitude > 1e-8f ? d.normalized : Vector2.right;
    }

    void OnEnable()
    {
        if (s_instance == null) s_instance = this;
    }

    void OnDisable()
    {
        if (s_instance == this) s_instance = null;
        Dispose();
    }

    // Frees the GPU resources and, if this field published the wind globals, zeroes their origins (w = 0: every
    // WindSample returns 0). OnDisable calls it; EditMode tests (no OnDisable outside play mode) call it in TearDown.
    // The field rebuilds itself on the next Step.
    public void Dispose()
    {
        if (_published)
        {
            _published = false; _devils.Clear(); _storm = default; WindStorm.Clear();
            Shader.SetGlobalVector(kWindOrigin, Vector4.zero);
            Shader.SetGlobalVector(kBaseParams, Vector4.zero);
            Shader.SetGlobalVector(kWindOriginPrev, Vector4.zero);
            Shader.SetGlobalVector(kWindInteractOrigin, Vector4.zero);
            Shader.SetGlobalVector(kWindInteractOriginPrev, Vector4.zero);
            // no frozen sway offset on the blades once the field is gone
            Shader.SetGlobalVector(kWindSwayTime, Vector4.zero);
            Shader.SetGlobalVector(kWindGrassBob, Vector4.zero);
            Shader.SetGlobalVector(kWindGrassFlutter, Vector4.zero);
        }
        Release();
    }

    void Update()
    {
        using var clocked = BlastClock.Of("WindField.Update");
        // One field drives the globals: a second WindField in the scene stays idle instead of overwriting them.
        if (s_instance == null) s_instance = this;
        if (s_instance != this) return;
        Step(UnityEngine.Time.deltaTime);
    }

    // Adds a vorticle (its age is usually 0); returns its slot, or -1 when all 256 are alive or v.life <= 0.
    public int AddVorticle(Vorticle v)
    {
        if (!(v.life > 0f)) return -1;
        for (int n = 0; n < MaxVorticles; n++)
        {
            int i = (_nextSlot + n) % MaxVorticles;
            if (_cpuAge[i] < _vort[i].life) continue;   // alive
            _vort[i] = v;
            _cpuAge[i] = Mathf.Max(0f, v.age);
            if (!_dirty.Contains(i)) _dirty.Add(i);
            _nextSlot = (i + 1) % MaxVorticles;
            return i;
        }
        return -1;
    }

    // A one-off kick to the interaction spring: push (blade heights per second, horizontal) times a (1 - u^2)^2 falloff
    // within radius of pos. Applied on the next Step; up to 64 per frame (the rest are dropped).
    public void AddImpulse(Vector3 pos, float radius, Vector3 push)
    {
        if (_impulseCount >= MaxImpulsesPerFrame || !(radius > 0f)) return;
        _impulses[_impulseCount * 2] = new Vector4(pos.x, pos.y, pos.z, radius);
        _impulses[_impulseCount * 2 + 1] = new Vector4(push.x, push.y, push.z, 0f);
        _impulseCount++;
    }

    // The wind of explosions (BlastWind) as blast vorticles that are written anew every frame: a front that runs outward, and the air that comes back.
    readonly List<int> _blastSlots = new(); readonly float[] _blastRings = new float[BlastWind.Rings.Length];
    void Blasts(float dt)
    {
        int used = 0; float now = UnityEngine.Time.time;
        for (int w = BlastWind.Waves.Count - 1; w >= 0 && used < 10 * _blastRings.Length; w--)   // the last ten
        {
            var wave = BlastWind.Waves[w]; if (!BlastWind.Strengths(wave, now - dt, now, _blastRings)) continue;
            for (int k = 0; k < _blastRings.Length; k++)
            {
                // in the middle of a very long life: at full strength, and it goes by our strength alone
                var v = new Vorticle { pos = wave.point, radius = BlastWind.Rings[k], strength = _blastRings[k], life = 1000f, age = 500f, kind = KindBlast };
                if (used == _blastSlots.Count) { int slot = AddVorticle(v); if (slot < 0) break; _blastSlots.Add(slot); }
                int i = _blastSlots[used++]; _vort[i] = v; _cpuAge[i] = v.age; if (!_dirty.Contains(i)) _dirty.Add(i);
            }
        }
        for (int k = _blastSlots.Count - 1; k >= used; k--) { int i = _blastSlots[k]; _blastSlots.RemoveAt(k); _vort[i].life = 0f; _cpuAge[i] = 0f; if (!_dirty.Contains(i)) _dirty.Add(i); }
    }

    public int AliveVorticles
    {
        get
        {
            int n = 0;
            for (int i = 0; i < MaxVorticles; i++) if (_cpuAge[i] < _vort[i].life) n++;
            return n;
        }
    }

    Vector3 TargetPosition()
    {
        if (target != null) return target.position;
        var cam = Camera.main;
        return cam != null ? cam.transform.position : transform.position;
    }

    bool EnsureResources()
    {
        if (settings == null || settings.compute == null || !SystemInfo.supportsComputeShaders) return false;
        int res = Mathf.Clamp(settings.resolution, 8, 1024);
        int ires = Mathf.Clamp(settings.interactResolution, 8, 2048);
        bool fluid = Mode == WindMode.Fluid || _stormFluid;
        int wres = fluid ? res * Mathf.Clamp(settings.fluid.cellsPerTexel, 1, 4) : res;
        if (_stormFluid && _fluid == null && _hasPrev || _stormLeft)
        {
            // only the fluid comes or goes, in the middle of a storm: the grass keeps its motion
            _stormLeft = false;
            if (_cs == settings.compute && res == _res && ires == _ires && _wind[0] != null && _wind[0].IsCreated() && fluid != (_fluid != null)) SwapFluid(fluid, wres);
        }
        if (_cs != settings.compute || wres != _wres || fluid != (_fluid != null) || res != _res || ires != _ires || _wind[0] == null || !_wind[0].IsCreated())
        {
            Release();
            _cs = settings.compute;
            _kAdvect = _cs.FindKernel("CSAdvectVorticles");
            _kWind = _cs.FindKernel("CSWind");
            _kInteract = _cs.FindKernel("CSInteract");
            _res = res; _ires = ires; _wres = wres;
            if (fluid) { _drive = MakeRt("WindDrive", res); _fluid = new WindFluid(settings.windFluidCompute, settings.fluidCompute, wres, settings.extent); }
            for (int i = 0; i < 2; i++)
            {
                _wind[i] = MakeRt("WindTex" + i, wres);
                _interact[i] = MakeRt("WindInteract" + i, ires);
            }
            _vortBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxVorticles, VorticleStride);
            for (int i = 0; i < MaxVorticles; i++) _vort[i].age = _cpuAge[i];   // a rebuild re-uploads the live ones
            _vortBuf.SetData(_vort);
            _impulseBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxImpulsesPerFrame * 2, 16);
            _benderBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, MaxBenders * 2, 16);
            _dirty.Clear();
            _hasPrev = false;
        }
        _rng ??= new System.Random(settings.seed);
        return true;
    }

    bool _stormLeft;
    void SwapFluid(bool fluid, int wres)
    {
        _fluid?.Dispose(); _fluid = null;
        if (_drive != null) { _drive.Release(); DestroyImmediate(_drive); _drive = null; }
        var active = RenderTexture.active;
        for (int i = 0; i < 2; i++) { var to = MakeRt("WindTex" + i, wres); Graphics.Blit(_wind[i], to); _wind[i].Release(); DestroyImmediate(_wind[i]); _wind[i] = to; }
        RenderTexture.active = active; _wres = wres;
        if (fluid) { _drive = MakeRt("WindDrive", _res); _fluid = new WindFluid(settings.windFluidCompute, settings.fluidCompute, wres, settings.extent); _fluidFresh = true; }
    }

    // The storm at the target, its dust devils, and whether a Cheap scene has the fluid now.
    void Storms(float dt, Vector3 at, WindSystem layered, Vector2 wind)
    {
        var s = settings.storm;
        System.Func<float, float, float> under = ground ?? (layered != null ? layered.SceneGround : null);
        _devils.Step(dt, new Vector2(at.x, at.z), wind, s.devils > 0 ? _storm.sand * _storm.share : 0f, s, under, at.y - eyeHeight);
        WindStorm.Publish(_storm, _devils);

        if (Mode == WindMode.Fluid) { _fluidIn = 1f; _stormFluid = false; return; }
        bool may = s.fluidInSandstorm && settings.windFluidCompute != null && settings.fluidCompute != null;
        _fluidIn = Mathf.MoveTowards(_stormFluid ? _fluidIn : 0f, may && _fluid != null ? StormAt.Smooth(0.05f, 0.4f, _storm.sand) : 0f, dt / 3f);
        if (!_stormFluid) _stormFluid = may && _storm.sand > 0.05f;
        else if (_fluidIn <= 0f && _storm.sand < 0.03f || !may && _fluidIn <= 0f) { _stormFluid = false; _stormLeft = true; }
    }

    static RenderTexture MakeRt(string name, int res)
    {
        var rt = new RenderTexture(res, res, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
        {
            name = name, enableRandomWrite = true, useMipMap = false, autoGenerateMips = false,
            filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
        };
        rt.Create();
        var active = RenderTexture.active;
        RenderTexture.active = rt;
        GL.Clear(false, true, Color.clear);
        RenderTexture.active = active;
        return rt;
    }

    void Release()
    {
        for (int i = 0; i < 2; i++)
        {
            if (_wind[i] != null) { _wind[i].Release(); DestroyImmediate(_wind[i]); _wind[i] = null; }
            if (_interact[i] != null) { _interact[i].Release(); DestroyImmediate(_interact[i]); _interact[i] = null; }
        }
        _fluid?.Dispose(); _fluid = null;
        if (_drive != null) { _drive.Release(); DestroyImmediate(_drive); _drive = null; }
        _vortBuf?.Dispose(); _vortBuf = null;
        _impulseBuf?.Dispose(); _impulseBuf = null;
        _benderBuf?.Dispose(); _benderBuf = null;
        _benderCount = 0;
        _cs = null;
        _res = _ires = _wres = 0;
        _hasPrev = false;
        // the GPU copy is gone: every vorticle is re-uploaded on the next EnsureResources
    }

    static int FloorToInt(double v) => (int)System.Math.Floor(v);

    // One frame of wind: spawner, vorticle advection, the wind texture, the interaction spring, the globals.
    // Update calls it with Time.deltaTime; tests call it directly (dt 0 re-renders the same instant).
    public bool Step(float dt)
    {
        if (!EnsureResources()) return false;
        var s = settings;
        dt = Mathf.Clamp(dt, 0f, 0.1f);
        _time += dt;

        Vector3 tp = TargetPosition();
        Vector2 dir = GlobalDir(s);
        float speed = s.globalSpeed * strengthScale;
        Vector2 gvec = dir * speed;
        _noiseSpeed = s.globalSpeed;
        WindSystem layered = Layered;
        if (layered == null && WindSystem.Active != null) WindSystem.Active.before = dir * s.globalSpeed;   // the layered wind blends in from this
        if (layered != null)
        {
            Vector4 b = layered.BaseAt(tp.x, tp.z);
            var v = new Vector2(b.x, b.y);
            _noiseSpeed = Mathf.Max(v.magnitude, MinNoiseSpeed);   // calm air still stirs
            gvec = v * strengthScale;
            speed = gvec.magnitude;
            dir = speed > 0.05f ? gvec / speed : _hasDir ? _dir : dir;
        }
        _storm = storm ?? (layered != null ? layered.StormHere(tp.x, tp.z) : default);
        if (layered == null && _storm.share > 0f)
        {
            float to = _storm.Raise(speed, _storm.mean / WindStorm.TextureMean * strengthScale, 0f);
            _noiseSpeed *= to / Mathf.Max(speed, 0.01f); speed = to; gvec = dir * to;
        }
        Storms(dt, tp, layered, gvec);
        // a turning wind turns the gust pattern about the target instead of sliding it there
        if (_hasDir && dir != _dir) RebaseGust(new Vector2(tp.x, tp.z), _dir, dir, ref _gustScroll, ref _gustAcross);
        _dir = dir; _gvec = gvec; _hasDir = true;
        Vector3 scroll = s.pressureScroll;
        float drift = layered != null ? DriftCap(speed, s.globalSpeed) : 1f;
        double run = _storm.share > 0f ? Mathf.Lerp(1f, DriftCap(speed, WindStorm.Run), _storm.share) : 1.0;   // the gusts, and all but the large layer
        for (int l = 0; l < 3; l++)
        {
            // the large layer goes with the wind; what the others run ahead of it by stops growing past globalSpeed (else strong wind buzzes)
            double rate = (l == 0 ? 1.0 : run) + (scroll[l] - 1.0) * drift;
            _advX[l] += gvec.x * rate * dt;
            _advZ[l] += gvec.y * rate * dt;
        }
        _gustScroll += speed * run * dt;
        // fine noise: fineNoiseSpeed x the global wind, in cells, wrapped by the noise's period (seamless: the hash repeats)
        double fineStep = s.fineNoiseSpeed * drift * (double)dt / s.fineNoiseScale;
        _fineX = WrapFine(_fineX + gvec.x * fineStep);
        _fineZ = WrapFine(_fineZ + gvec.y * fineStep);
        _finePrev = _hasPrev ? _fine : Vector4.zero;
        _fine = new Vector4(1f / s.fineNoiseScale, s.fineNoiseAmp, (float)_fineX, (float)_fineZ);
        if (!_hasPrev) _finePrev = _fine;
        // sway clock: both wrapped by the same period, so last frame's value is exactly where this frame's came from
        _swayTimePrev = _swayTime;
        _swayTime = WrapSwayTime(_time);
        if (!_hasPrev) _swayTimePrev = _swayTime;

        // --- origins, snapped to whole texels of each texture
        float texel = s.extent / _res;
        float itexel = s.interactExtent / _ires;
        var wt = new Vector2Int(FloorToInt(tp.x / (double)texel) - _res / 2, FloorToInt(tp.z / (double)texel) - _res / 2);
        var it = new Vector2Int(FloorToInt(tp.x / (double)itexel) - _ires / 2, FloorToInt(tp.z / (double)itexel) - _ires / 2);
        Vector2Int shift = _hasPrev ? it - _interactTexel : new Vector2Int(1 << 20, 1 << 20);   // no history: read zeros
        _originPrev = _hasPrev ? _origin : Vector4.zero;
        _ioriginPrev = _hasPrev ? _iorigin : Vector4.zero;
        Vector2Int windShift = _hasPrev ? wt - _windTexel : Vector2Int.zero;
        _windTexel = wt; _interactTexel = it;
        var noiseOrigin = new Vector4(wt.x * texel, wt.y * texel, texel, s.extent);
        _origin = new Vector4(noiseOrigin.x, noiseOrigin.y, s.extent / _wres, s.extent);
        _iorigin = new Vector4(it.x * itexel, it.y * itexel, itexel, s.interactExtent);
        _cur ^= 1;
        int prev = _cur ^ 1;

        // --- CPU side of the vorticles: ages (slot reuse) and the gust spawner
        for (int i = 0; i < MaxVorticles; i++) if (_cpuAge[i] < _vort[i].life) _cpuAge[i] += dt;
        if (spawnGusts && speed > 0.5f && s.vorticleSpawnPerSecond > 0f)
        {
            _spawnAcc += s.vorticleSpawnPerSecond * dt;
            while (_spawnAcc >= 1f) { _spawnAcc -= 1f; SpawnGust(tp, dir, speed); }
        }
        Blasts(dt);
        foreach (int i in _dirty) _vortBuf.SetData(_vort, i, i, 1);
        _dirty.Clear();
        if (_impulseCount > 0) _impulseBuf.SetData(_impulses, 0, 0, _impulseCount * 2);
        // every enabled GrassBender (static registry: benders that enabled before this field existed, or while it was
        // disposed, are simply there; destroyed ones are dropped by Gather) whose splat reaches the spring texture
        _benderCount = GrassBender.Gather(s, new Vector2(tp.x, tp.z), 0.5f * s.interactExtent, dt, _benders, MaxBenders);
        if (_benderCount > 0) _benderBuf.SetData(_benders, 0, 0, _benderCount * 2);

        // --- uniforms
        _cs.SetInt(kRes, _res);
        _cs.SetInt(kInteractRes, _ires);
        _cs.SetVector(kOrigin, noiseOrigin);
        _cs.SetVector(kInteractOriginCs, _iorigin);
        _cs.SetInts(kInteractShift, shift.x, shift.y, 0, 0);
        _cs.SetVector(kGlobal, new Vector4(gvec.x, gvec.y, _noiseSpeed, strengthScale));
        var inv = new Vector3(1f / s.pressureScaleLarge, 1f / s.pressureScaleMid, 1f / s.pressureScaleSmall);
        _cs.SetVector(kPressure, new Vector4(s.pressureGain, s.coriolis, s.pressureSoftness, s.pressureWarp));
        _cs.SetVector(kPressureInv, new Vector4(inv.x, inv.y, inv.z, layered != null ? Mathf.Lerp(s.frontStrength, s.storm.squalls, _storm.share) : 0f));
        _cs.SetVector(kPressureW, new Vector4(s.pressureWeights.x, s.pressureWeights.y, s.pressureWeights.z, 0f));
        _cs.SetInts(kOctaves, PressureOctaves(s.pressureScaleLarge, texel), PressureOctaves(s.pressureScaleMid, texel),
            PressureOctaves(s.pressureScaleSmall, texel), 0);
        // each layer drifts with the wind: q = (xz - drift) / scale; drift is accumulated in doubles and only cast to
        // float here (not wrapped: the integer-hashed noise has no period to wrap by). At 4 m/s x 2.4 and a 10 m scale
        // the small layer's offset reaches ~3.5e4 noise units after 10 h, where a float still resolves ~4e-3 units
        // (4 cm): the drift stays smooth for sessions of hours; evolve (0.15 x 2.4 units/s) grows about as fast.
        _cs.SetVector(kAdvect, new Vector4((float)(-_advX[0] * inv.x), (float)(-_advZ[0] * inv.x),
            (float)(-_advX[1] * inv.y), (float)(-_advZ[1] * inv.y)));
        _cs.SetVector(kAdvect2, new Vector4((float)(-_advX[2] * inv.z), (float)(-_advZ[2] * inv.z), 0f, 0f));
        double evolve = _time * s.pressureEvolve;
        _cs.SetVector(kEvolve, new Vector4((float)(evolve * scroll.x), (float)(evolve * scroll.y), (float)(evolve * scroll.z), 0f));
        GustParams gp = GustParamsFor(s, dir, _gustScroll, _gustAcross, _time);
        _cs.SetVector(kGust, new Vector4(gp.dir.x, gp.dir.y, gp.invAlong, gp.invAcross));
        _cs.SetVector(kGust2, new Vector4(gp.scroll, gp.time, gp.offset, s.gustStrength));
        _cs.SetVector(kGust3, new Vector4(gp.tap, gp.halfBand, gp.across, s.gustScale / s.frontScale));
        int substeps = Mathf.Clamp(Mathf.CeilToInt(dt * 120f), 1, 12);   // <= 1/120 s per spring step
        SpringCoefficients(s.responseHz, s.responseDamping, out float springK, out float springC);
        _cs.SetVector(kSpring, new Vector4(springK, springC, s.maxDisplacement, substeps));
        float leanU0 = _storm.share > 0f ? Mathf.Lerp(s.leanU0, Mathf.Max(s.leanU0, s.storm.leanU0), _storm.share) : s.leanU0;
        _cs.SetVector(kLean, new Vector4(s.leanMaxDeg * Mathf.Deg2Rad, 1f / (leanU0 * leanU0), 0f, 0f));
        _cs.SetVector(kStorm, new Vector4(_storm.share, Mathf.Max(_storm.most, 1f) * strengthScale, Mathf.Lerp(s.storm.veer.x, s.storm.veer.y, _storm.sand) * Mathf.Deg2Rad, WindStorm.NoiseKept));
        _cs.SetFloat(kStormDevils, _fluid == null && _devils.Count > 0 ? 1f : 0f); _cs.SetVector(kDevilsNow, WindStorm.Now); _cs.SetVectorArray(kDevils, WindStorm.Devils);
        _cs.SetInt(kBenderCount, _benderCount);
        _cs.SetVector(kBenderParams, new Vector4(s.benderTrailTaper, 0f, 0f, 0f));
        _cs.SetFloat(kDt, dt);
        _cs.SetInt(kImpulseCount, _impulseCount);

        // --- dispatches
        _cs.SetBuffer(_kAdvect, kVorticles, _vortBuf);
        _cs.Dispatch(_kAdvect, (MaxVorticles + 63) / 64, 1, 1);

        _cs.SetBuffer(_kWind, kVorticles, _vortBuf);
        _cs.SetTexture(_kWind, kWindOut, _fluid != null ? _drive : _wind[_cur]);
        // always bound (black without a WindSystem): a compute kernel refuses to run with an unset texture
        Texture basePrev = layered != null ? layered.PrevTexture : Texture2D.blackTexture, baseNext = layered != null ? layered.NextTexture : Texture2D.blackTexture;
        Vector4 baseOriginPrev = layered != null ? layered.PrevOrigin : Vector4.zero, baseOriginNext = layered != null ? layered.NextOrigin : Vector4.zero;
        var baseParams = layered != null ? new Vector4(1f, strengthScale, layered.Blend, MinNoiseSpeed) : Vector4.zero;
        _cs.SetTexture(_kWind, kBasePrev, basePrev);
        _cs.SetTexture(_kWind, kBaseNext, baseNext);
        _cs.SetVector(kBaseOriginPrev, baseOriginPrev);
        _cs.SetVector(kBaseOriginNext, baseOriginNext);
        _cs.SetVector(kBaseParams, baseParams);
        _cs.Dispatch(_kWind, (_res + 7) / 8, (_res + 7) / 8, 1);

        if (_fluid != null)
        {
            _fluid.ground = ground;
            _fluid.Run(_drive, _origin, windShift * (_wres / _res), !_hasPrev || _fluidFresh, dt, s.fluid, this, _wind[_cur], _storm, s.storm, _fluidIn);
            _fluidFresh = false;
        }
        _cs.SetVector(kOrigin, _origin);   // the spring reads the published wind

        _cs.SetBuffer(_kInteract, kImpulses, _impulseBuf);
        _cs.SetBuffer(_kInteract, kBenders, _benderBuf);
        _cs.SetTexture(_kInteract, kInteractIn, _interact[prev]);
        _cs.SetTexture(_kInteract, kInteractOut, _interact[_cur]);
        _cs.SetTexture(_kInteract, kWindIn, _wind[_cur]);
        _cs.Dispatch(_kInteract, (_ires + 7) / 8, (_ires + 7) / 8, 1);
        _impulseCount = 0;

        if (!_hasPrev)
        {
            // first frame: last frame's wind = this frame's (motion vectors), last frame's interaction = this one's
            Graphics.CopyTexture(_wind[_cur], _wind[prev]);
            Graphics.CopyTexture(_interact[_cur], _interact[prev]);
            _originPrev = _origin;
            _ioriginPrev = _iorigin;
            _hasPrev = true;
        }

        // --- globals (WindCommon.hlsl)
        Shader.SetGlobalTexture(kWindTex, _wind[_cur]);
        Shader.SetGlobalTexture(kWindTexPrev, _wind[prev]);
        Shader.SetGlobalTexture(kWindInteract, _interact[_cur]);
        Shader.SetGlobalTexture(kWindInteractPrev, _interact[prev]);
        Shader.SetGlobalVector(kWindOrigin, _origin);
        Shader.SetGlobalVector(kWindOriginPrev, _originPrev);
        Shader.SetGlobalVector(kWindInteractOrigin, _iorigin);
        Shader.SetGlobalVector(kWindInteractOriginPrev, _ioriginPrev);
        Shader.SetGlobalVector(kWindGlobal, new Vector4(gvec.x, gvec.y, _noiseSpeed, (float)_time));
        Shader.SetGlobalTexture(kBasePrev, basePrev);
        Shader.SetGlobalTexture(kBaseNext, baseNext);
        Shader.SetGlobalVector(kBaseOriginPrev, baseOriginPrev);
        Shader.SetGlobalVector(kBaseOriginNext, baseOriginNext);
        Shader.SetGlobalVector(kBaseParams, baseParams);
        Shader.SetGlobalVector(kWindGrass, new Vector4(s.leanMaxDeg * Mathf.Deg2Rad, 1f / (leanU0 * leanU0), 1f / leanU0, 0f));
        Shader.SetGlobalVector(kWindGrassBob, new Vector4(s.bobHz, s.bobAmp, s.bobWindAmp, s.flutterHz));
        Shader.SetGlobalVector(kWindGrassFlutter, new Vector4(s.flutterAmp, s.flutterGustAmp, s.flutterTwist, 0f));
        Shader.SetGlobalVector(kWindFine, _fine);
        Shader.SetGlobalVector(kWindFinePrev, _finePrev);
        Shader.SetGlobalVector(kWindSwayTime, new Vector4(_swayTime, _swayTimePrev, 0f, 0f));
        Shader.SetGlobalBuffer(kWindVorticles, _vortBuf);
        Shader.SetGlobalInt(kWindVorticleCount, MaxVorticles);
        _published = true;
        return true;
    }

    // A straight gust upwind of the target (extent x 0.45 back, +-0.4 extent across), aimed downwind +-15 degrees,
    // living as long as it takes to cross 0.9 extent at the global speed.
    void SpawnGust(Vector3 tp, Vector2 dir, float speed)
    {
        var s = settings;
        float R() => (float)_rng.NextDouble();
        var perp = new Vector2(-dir.y, dir.x);
        Vector2 c = new Vector2(tp.x, tp.z) - dir * (s.extent * 0.45f) + perp * (Mathf.Lerp(-0.4f, 0.4f, R()) * s.extent);
        float ang = Mathf.Lerp(-15f, 15f, R()) * Mathf.Deg2Rad;
        var d = new Vector2(dir.x * Mathf.Cos(ang) - dir.y * Mathf.Sin(ang), dir.x * Mathf.Sin(ang) + dir.y * Mathf.Cos(ang));
        AddVorticle(new Vorticle
        {
            pos = new Vector3(c.x, tp.y - eyeHeight, c.y),
            radius = Mathf.Lerp(s.vorticleRadius.x, s.vorticleRadius.y, R()),
            axisOrDir = new Vector3(d.x, 0f, d.y),
            strength = Mathf.Lerp(s.vorticleStrength.x, s.vorticleStrength.y, R()) * strengthScale,
            life = Mathf.Clamp(s.extent * 0.9f / speed, 4f, 90f),
            age = 0f,
            kind = KindGust,
        });
    }

    // --- test hooks: synchronous readback + the shader's bilinear sample (texel centres at (i + 0.5) x texel, clamped)
    public Vector4 SampleWindForTest(Vector3 worldPos) => SampleReadback(_wind[_cur], _origin, worldPos);
    public Vector4 SampleInteractForTest(Vector3 worldPos) => SampleReadback(_interact[_cur], _iorigin, worldPos);

    static Vector4 SampleReadback(RenderTexture rt, Vector4 origin, Vector3 p)
    {
        if (rt == null) return Vector4.zero;
        var req = AsyncGPUReadback.Request(rt);
        req.WaitForCompletion();
        if (req.hasError) return Vector4.zero;
        var data = req.GetData<ushort>();
        int n = rt.width;
        float fx = (p.x - origin.x) / origin.z - 0.5f, fz = (p.z - origin.y) / origin.z - 0.5f;
        int x0 = Mathf.FloorToInt(fx), z0 = Mathf.FloorToInt(fz);
        float tx = fx - x0, tz = fz - z0;
        Vector4 T(int x, int z)
        {
            x = Mathf.Clamp(x, 0, n - 1); z = Mathf.Clamp(z, 0, n - 1);
            int b = (z * n + x) * 4;
            return new Vector4(Mathf.HalfToFloat(data[b]), Mathf.HalfToFloat(data[b + 1]), Mathf.HalfToFloat(data[b + 2]), Mathf.HalfToFloat(data[b + 3]));
        }
        return Vector4.Lerp(Vector4.Lerp(T(x0, z0), T(x0 + 1, z0), tx), Vector4.Lerp(T(x0, z0 + 1), T(x0 + 1, z0 + 1), tx), tz);
    }

    // --- CPU mirrors (WindCommon.hlsl)
    public const int FinePeriod = 256;   // = WIND_FINE_PERIOD

    static double WrapFine(double v)
    {
        v %= FinePeriod;
        return v < 0.0 ? v + FinePeriod : v;
    }

    // --- the pressure layers' octave cut: sub-octaves (scale / 2.03^k, k < 3) of at least PressureMinTexels texels
    public const float PressureMinTexels = 2.5f;

    public static int PressureOctaves(float scale, float texel)
    {
        int n = 0;
        for (float sc = scale; n < 3 && sc >= PressureMinTexels * texel; sc /= 2.03f) n++;
        return n;
    }

    // --- the gust layer (= WindGustBase / WindGust in WindField.compute; keep them in step)
    public struct GustParams
    {
        public Vector2 dir;      // unit global direction (world x / z)
        public float invAlong;   // 1 / (gustScale x gustStretch), 1 / m
        public float invAcross;  // 1 / gustScale
        public float scroll;     // -(scrolled metres) x invAlong, noise units
        public float time;       // evolve time, noise units
        public float offset;     // gustCoverage - 0.5
        public float tap;        // tail tap distance, along noise units
        public float halfBand;   // gustBand / 2
        public float across;     // shift across the wind, noise units
    }

    // scrollMetres: the integral of the global speed (WindField keeps it in doubles); time in seconds.
    public static GustParams GustParamsFor(WindSettings s, double scrollMetres, double time) => GustParamsFor(s, GlobalDir(s), scrollMetres, 0.0, time);

    public static GustParams GustParamsFor(WindSettings s, Vector2 dir, double scrollMetres, double acrossMetres, double time)
    {
        double invAlong = 1.0 / (s.gustScale * s.gustStretch);
        return new GustParams
        {
            dir = dir,
            across = (float)(acrossMetres / s.gustScale),
            invAlong = (float)invAlong,
            invAcross = 1f / s.gustScale,
            scroll = (float)(-scrollMetres * invAlong),
            time = (float)(time * s.gustEvolve),
            offset = s.gustCoverage - 0.5f,
            tap = s.gustTail,
            halfBand = 0.5f * s.gustBand,
        };
    }

    // The gust noise lives in the wind's own frame, rotated about the world origin. When the wind turns from d0 to d1 the offsets change so the
    // pattern at the pivot stays put.
    public static void RebaseGust(Vector2 pivot, Vector2 d0, Vector2 d1, ref double scroll, ref double across)
    {
        double px = pivot.x, py = pivot.y;
        scroll += (px * d1.x + py * d1.y) - (px * d0.x + py * d0.y);
        across -= (py * d1.x - px * d1.y) - (py * d0.x - px * d0.y);
    }

    // Keeps speed x this at most 'tuned' m/s.
    public static float DriftCap(float speed, float tuned) => Mathf.Min(1f, tuned / Mathf.Max(speed, 0.01f));

    public const float MinNoiseSpeed = 1f;   // m/s

    // The gust 0..1 at world x / z (before the vorticles).
    public const float GustCentre = 0.57f, GustFrontBand = 0.35f;   // = WIND_GUST_CENTRE, WIND_GUST_FRONT_BAND

    public static float GustAt(Vector2 xz, in GustParams p)
    {
        var g = new Vector2((xz.x * p.dir.x + xz.y * p.dir.y) * p.invAlong + p.scroll, (xz.y * p.dir.x - xz.x * p.dir.y) * p.invAcross + p.across);
        float hw = p.halfBand;
        float n0 = GustNoise(g, p.time, p.offset);
        float n1 = GustNoise(g + new Vector2(p.tap, 0f), p.time, p.offset);
        float n2 = GustNoise(g + new Vector2(2f * p.tap, 0f), p.time, p.offset);
        float g0 = SmoothStep(GustCentre - hw, GustCentre + hw, n0);
        float g1 = SmoothStep(GustCentre - hw, GustCentre + hw, n1);
        float g2 = SmoothStep(GustCentre - hw, GustCentre + hw, n2);
        float sharp = SmoothStep(GustCentre - hw * GustFrontBand, GustCentre + hw * GustFrontBand, n0);
        float s = Mathf.Lerp(g0, sharp, SmoothStep(0f, 0.25f, g0 - g1));
        s += (1f - s) * 0.85f * g1;
        s += (1f - s) * 0.6f * g2;
        return s;
    }

    static float GustNoise(Vector2 g, float t, float offset)
    {
        float n1 = ValueNoise3(g.x, g.y, t);
        float n2 = ValueNoise3(g.x * 2.13f + 37.2f, g.y * 2.13f + 11.9f, t * 1.6f + 23.1f);
        return 0.65f * n1 + 0.35f * n2 + offset;
    }

    // HLSL smoothstep (Mathf.SmoothStep is a different function)
    static float SmoothStep(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    // = WindHashU / WindValueNoise3 (WindField.compute)
    static uint HashU(int cx, int cy, int cz)
    {
        unchecked
        {
            uint x = (uint)cx * 1664525u + 1013904223u, y = (uint)cy * 1664525u + 1013904223u, z = (uint)cz * 1664525u + 1013904223u;
            x += y * z; y += z * x; z += x * y;
            x ^= x >> 16; y ^= y >> 16; z ^= z >> 16;
            x += y * z; y += z * x; z += x * y;
            return x ^ y ^ z;
        }
    }

    static float Hash01(int x, int y, int z) => (HashU(x, y, z) >> 8) * (1f / 16777216f);

    public static float ValueNoise3(float px, float py, float pz)
    {
        float fx0 = Mathf.Floor(px), fy0 = Mathf.Floor(py), fz0 = Mathf.Floor(pz);
        float fx = px - fx0, fy = py - fy0, fz = pz - fz0;
        int ix = (int)fx0, iy = (int)fy0, iz = (int)fz0;
        float ux = fx * fx * fx * (fx * (fx * 6f - 15f) + 10f);
        float uy = fy * fy * fy * (fy * (fy * 6f - 15f) + 10f);
        float uz = fz * fz * fz * (fz * (fz * 6f - 15f) + 10f);
        float a = Mathf.Lerp(Mathf.Lerp(Hash01(ix, iy, iz), Hash01(ix + 1, iy, iz), ux), Mathf.Lerp(Hash01(ix, iy + 1, iz), Hash01(ix + 1, iy + 1, iz), ux), uy);
        float b = Mathf.Lerp(Mathf.Lerp(Hash01(ix, iy, iz + 1), Hash01(ix + 1, iy, iz + 1), ux), Mathf.Lerp(Hash01(ix, iy + 1, iz + 1), Hash01(ix + 1, iy + 1, iz + 1), ux), uy);
        return Mathf.Lerp(a, b, uz);
    }

    // = WindLeanRad: leanMax x (1 - exp(-U^2 / U0^2)), radians.
    public static float LeanRad(float U, float leanMaxDeg, float leanU0) =>
        leanMaxDeg * Mathf.Deg2Rad * (1f - Mathf.Exp(-U * U / (leanU0 * leanU0)));

    // = WindLeanPush's magnitude: the tip push (blade heights) that leans an upright blade by LeanRad, tan(lean).
    public static float LeanPush(float U, float leanMaxDeg, float leanU0) => Mathf.Tan(LeanRad(U, leanMaxDeg, leanU0));

    // The grass spring's k and damping from its natural frequency (Hz) and damping ratio: k = omega^2, c = 2 zeta omega.
    public static void SpringCoefficients(float hz, float zeta, out float k, out float c)
    {
        float w = 2f * Mathf.PI * hz;
        k = w * w;
        c = 2f * zeta * w;
    }
}
