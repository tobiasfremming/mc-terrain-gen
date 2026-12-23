using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

// The sky of a scene (docs/superpowers/specs/2026-12-22-sky-and-weather-design.md): time and place, sun and moon, the eye's exposure, the parts of the
// sky in order, every global of SkyShared.hlsl, and the light on the scene (directional light, ambient, fog colour, reflections, skybox).
// Works in Play only: it writes to the scene's light and RenderSettings, and puts them back when it is disabled.
[DefaultExecutionOrder(200)]   // after the scripts that move the camera
[DisallowMultipleComponent]
public class SkySystem : MonoBehaviour
{
    public SkySettings settings;
    [Tooltip("The sky is made for this camera's place. Empty: the main camera.")]
    public Transform viewer;
    [Tooltip("The scene's sun, by night its moon. Empty: the scene's sun source, else its brightest directional light.")]
    public Light sunLight;
    [Tooltip("World height of the sea, m.")]
    public float seaLevel;
    [Tooltip("Speed of the sky's own clock (a WindSystem's clock is used where there is one).")]
    [Min(0f)] public float timeScale = 1f;

    [Header("Fixed by hand (labs)")]
    public bool overrideHour;
    [Range(0f, 24f)] public float hour = 12f;
    public bool overrideDay;
    [Tooltip("1 = 1 January.")]
    [Range(1f, 366f)] public float day = 172f;
    public bool overrideLatitude;
    [Range(-90f, 90f)] public float latitude = 59.9139f;

    public static SkySystem Active { get; private set; }

    public SkyFrame Frame => _frame;
    public bool Running { get; private set; }                  // there is a sky this frame
    public IReadOnlyList<ISkyModule> Modules => _modules;
    public double OwnClock { get; set; }                       // seconds, without a WindSystem
    public Vector3 SunIrradiance { get; private set; }         // the sun's light at the camera's height / pi, linear, before exposure
    public Vector3 MoonIrradiance { get; private set; }

    static readonly int kSun = Shader.PropertyToID("_SkySun"), kMoon = Shader.PropertyToID("_SkyMoon"), kWorld = Shader.PropertyToID("_SkyWorld"), kExposure = Shader.PropertyToID("_SkyExposure"),
        kTime = Shader.PropertyToID("_SkyTime"), kPlace = Shader.PropertyToID("_SkyPlace"), kAirA = Shader.PropertyToID("_SkyAirA"), kAirB = Shader.PropertyToID("_SkyAirB"),
        kLut = Shader.PropertyToID("_SkyLutSize"), kView = Shader.PropertyToID("_SkyViewSize"), kStars = Shader.PropertyToID("_SkyStars"), kDiscs = Shader.PropertyToID("_SkyDiscs");
    // the order they run in, whatever the order they come in
    static readonly string[] kOrder = { "SkyAtmosphere", "SkyClouds", "SkyAurora", "SkyWeather", "SkyAir" };
    const float kLightTopKm = 4f;   // the light falls on the ground: from higher up it does not get any whiter
    const float kCameraJump = 200f;   // m in one frame

    readonly List<ISkyModule> _modules = new List<ISkyModule>();
    readonly List<int> _ranks = new List<int>();
    readonly List<string> _names = new List<string>();   // Type.Name makes a new string at every call
    SkyFrame _frame;
    CommandBuffer _cmd;
    bool _first = true;
    int _sinceLeap = 1000;
    const float OvercastOpens = 0.6f;   // the eye opens under a thick cover: x 1 + this
    float _eye, _lastExposure;
    double _seconds;
    SkyAirTable _air, _nextAir;
    Vector4 _airA, _airB, _nextA, _nextB;
    readonly Vector3[] _sh = new Vector3[9];
    readonly Vector3[][] _rings = { new Vector3[9], new Vector3[9], new Vector3[9], new Vector3[9], new Vector3[9], new Vector3[9] };   // SkyAirTable.Rings
    Vector3 _shSun, _shMoon; float _shKm; bool _shValid; int _shLeft, _shRing;
    Material _skybox;

    // ---- parts --------------------------------------------------------------------------------------------------------

    // The system owns it from now on: ticked, recorded and disposed here.
    public void Register(ISkyModule m)
    {
        if (m == null || _modules.Contains(m)) return;
        string name = m.GetType().Name;
        int rank = Array.IndexOf(kOrder, name), i = _modules.Count;
        if (rank < 0) rank = kOrder.Length;
        while (i > 0 && _ranks[i - 1] > rank) i--;
        _modules.Insert(i, m); _ranks.Insert(i, rank); _names.Insert(i, name);
    }

    public T Get<T>() where T : class, ISkyModule
    {
        foreach (var m in _modules) if (m is T t) return t;
        return null;
    }

    public bool Has(string part)
    {
        foreach (string n in _names) if (n == part) return true;
        return false;
    }

    // Every part of kOrder whose class exists, found by its name: a part can be added or taken out without a change here.
    void BuildModules()
    {
        var a = settings.atmosphere;
        if (a.compute == null || !SystemInfo.supportsComputeShaders) return;
        Register(new SkyAtmosphere(a.compute));
        foreach (string name in kOrder)
        {
            if (name == "SkyWeather" && !Has("SkyClouds")) continue;   // no rain out of a clear sky
            Type t = name == "SkyAtmosphere" ? null : typeof(SkySystem).Assembly.GetType(name);
            if (t == null || !typeof(ISkyModule).IsAssignableFrom(t)) continue;
            try { Register(Make(t)); }
            catch (Exception e) { Debug.LogException(e.InnerException ?? e, this); }   // the sky goes on without it
        }
    }

    // By its `public static ISkyModule Create(SkySettings)` when it has one, else by its longest constructor that can be filled: settings, this system, the parts
    // before it, and shaders from SkySettings.shaders. A shader is chosen by the parameter's name: SkyClouds(ComputeShader map) gets SkyCloudMap or SkyCloudsMap;
    // the only shader of its kind that is called as the class is, is taken whatever the parameter's name.
    ISkyModule Make(Type t)
    {
        var create = t.GetMethod("Create", new[] { typeof(SkySettings) });
        if (create != null && create.IsStatic) return (ISkyModule)create.Invoke(null, new object[] { settings });
        var all = t.GetConstructors();
        Array.Sort(all, (x, y) => y.GetParameters().Length - x.GetParameters().Length);
        string missing = "it has no public constructor";
        foreach (var c in all)
        {
            var ps = c.GetParameters(); var args = new object[ps.Length]; int i = 0;
            for (; i < ps.Length; i++)
            {
                if ((args[i] = Find(ps[i].ParameterType, ps[i].Name, t.Name)) != null) continue;
                if (!ps[i].HasDefaultValue) break;
                args[i] = ps[i].DefaultValue;
            }
            if (i == ps.Length) return (ISkyModule)c.Invoke(args);
            missing = $"nothing found for '{ps[i].ParameterType.Name} {ps[i].Name}'";
        }
        Debug.LogWarning($"The sky runs without {t.Name}: {missing}.", this);
        return null;
    }

    object Find(Type type, string name, string part)
    {
        if (type == typeof(SkySettings)) return settings;
        if (type == typeof(SkySystem)) return this;
        if (typeof(ISkyModule).IsAssignableFrom(type)) { foreach (var m in _modules) if (type.IsInstanceOfType(m)) return m; return null; }
        if (type != typeof(ComputeShader) && type != typeof(Shader) || settings.shaders == null) return null;
        string one = part.EndsWith("s") ? part.Substring(0, part.Length - 1) : part;   // SkyClouds: SkyCloudMap
        foreach (string want in new[] { part + name, one + name, "Sky" + name, part })
            foreach (var o in settings.shaders)
                if (o != null && o.GetType() == type && string.Equals(FileName(o.name), want, StringComparison.OrdinalIgnoreCase)) return o;
        return null;
    }
    static string FileName(string s) => s.Substring(s.LastIndexOf('/') + 1).Replace(" ", "");   // a Shader's name is its path in the menu

    // 0..1, from the weather: thick cloud over the camera dims and greys the light of the sky on the land.
    public float Overcast { get; set; }

    static readonly UnityEngine.Profiling.CustomSampler s_tick = UnityEngine.Profiling.CustomSampler.Create("Sky maps and volumes", true);

    // For the one renderer feature, per camera.
    public void RecordAll(RenderGraph graph, ContextContainer frameData)
    {
        if (!Running) return;
        foreach (var m in _modules) m.Record(graph, frameData, _frame);
    }

    // ---- life ---------------------------------------------------------------------------------------------------------

    void OnEnable()
    {
        if (Active != null && Active != this) { Debug.LogWarning("There is already a SkySystem; this one stays off.", this); enabled = false; return; }
        Active = this;
        _cmd = new CommandBuffer { name = "Sky" };
        _first = true;
    }

    void OnDisable()
    {
        if (Active != this) return;
        Stop();
        DropParts();
        Active = null;
        _cmd?.Release(); _cmd = null;
        CoreUtils.Destroy(_skybox); _skybox = null;
        _air = _nextAir = null; _shValid = false;
    }

    void LateUpdate()
    {
        if (settings == null || !settings.atmosphere.enabled) { Stop(); return; }
        if (Get<SkyAtmosphere>() == null) BuildModules();
        if (Get<SkyAtmosphere>() == null) { Stop(); return; }   // no compute shader
        if (!Running) { Running = true; _first = true; Save(); Grade(); }
        else FollowScene();

        PrepareAir();
        BuildFrame();
        SetGlobals();
        _cmd.Clear();
        _cmd.BeginSample(s_tick);
        // the weather before the clouds it makes, or they stand a frame behind it. Drawn (RecordAll) in the order of kOrder: the rain lies over the clouds.
        var weather = Get<SkyWeather>(); weather?.Tick(_frame, _cmd);
        foreach (var m in _modules) if (m != weather) m.Tick(_frame, _cmd);
        _cmd.EndSample(s_tick);
        Graphics.ExecuteCommandBuffer(_cmd);
        LightScene();
        _first = false;
    }

    void DropParts()
    {
        for (int i = _modules.Count - 1; i >= 0; i--) _modules[i].Dispose();
        _modules.Clear(); _ranks.Clear(); _names.Clear();
    }

    void Stop()
    {
        if (!Running) return;
        Running = false;
        DropParts();
        Restore();
        Overcast = 0f;
        // shaders see a table size of 0: there is no sky
        foreach (int id in new[] { kSun, kMoon, kWorld, kExposure, kTime, kPlace, kAirA, kAirB, kLut, kView, kStars, kDiscs }) Shader.SetGlobalVector(id, Vector4.zero);
    }

    // ---- frame --------------------------------------------------------------------------------------------------------

    void BuildFrame()
    {
        var a = settings.atmosphere;
        SkyFrame last = _frame, f = default;
        f.settings = settings;
        f.dt = Time.deltaTime;
        _seconds = (_seconds + f.dt) % 3600.0;

        Camera main = viewer == null ? Camera.main : null;
        f.camera = viewer != null ? viewer.position : main != null ? main.transform.position : transform.position;
        f.seaLevel = seaLevel;
        f.cameraKm = Mathf.Clamp((f.camera.y - seaLevel) * 0.001f, 0.002f, SkyAirTable.Top);

        // time and place: the wind's when there is one
        var wind = WindSystem.Active;
        double daySeconds = Math.Max(0.1, a.dayMinutes) * 60.0, yearDays = a.yearDays;
        f.latitude = a.latitude;
        if (wind != null && wind.settings != null)
        {
            var p = wind.Model != null ? wind.Model.p : wind.settings.wind;
            daySeconds = p.DaySeconds; yearDays = p.yearDays;
            f.clock = wind.Clock;
            if (wind.Model != null) f.latitude = 90f * wind.Model.frame.Latitude(wind.OriginZ + f.camera.z);
        }
        else
        {
            if (OwnClock == 0.0) OwnClock = a.startHour / 24.0 * daySeconds;
            f.clock = OwnClock += f.dt * (double)timeScale;
        }
        if (overrideLatitude) f.latitude = latitude;
        f.worldDt = _first ? 0f : (float)(f.clock - last.clock);

        var m = SkyCelestial.FromClock(f.clock, daySeconds, yearDays, f.latitude, a.longitude, a.utcOffset);
        double local = overrideHour ? hour : SkyCelestial.HourOf(f.clock, daySeconds);
        if (overrideDay) m = SkyCelestial.At(day, local, f.latitude, a.longitude, a.utcOffset);
        else m.utcHour = local - a.utcOffset;
        f.hour = (float)local;
        f.days = overrideDay ? Math.Floor(day) + local / 24.0 : SkyCelestial.WorldDays(f.clock, daySeconds, local, overrideHour);
        f.dayOfYear = (float)SkyCelestial.DayOfYear(m);
        f.toSun = SkyCelestial.ToSun(m); f.toMoon = SkyCelestial.ToMoon(m);
        f.moonLit = SkyCelestial.MoonLit(f.toSun, f.toMoon);
        bool leap = !_first && (SkyCelestial.ClockJumped(f.worldDt, daySeconds) || Vector3.Dot(f.toSun, last.toSun) < 0.998f);   // 3.6 degrees
        f.jumped = SkyCelestial.Leap(leap, ref _sinceLeap) || _first || (f.camera - last.camera).sqrMagnitude > kCameraJump * kCameraJump;

        float meter = SkyCelestial.Meter(f.toSun.y, a.gain) * (1f + OvercastOpens * Overcast);
        _eye = f.jumped ? meter : Mathf.Clamp(SkyCelestial.Adapt(_eye, meter, f.dt, a.adaptSpeed), 0.7f * meter, 1.4f * meter);   // a very fast clock does not leave it behind
        f.exposure = _eye * SkyAirTable.NoonScale(a);
        _lastExposure = f.jumped ? f.exposure : last.exposure;
        _frame = f;
        _place = new Vector4(f.latitude * Mathf.Deg2Rad, (float)SkyCelestial.Sidereal(m), a.longitude * Mathf.Deg2Rad, 0f);
    }
    Vector4 _place;

    void SetGlobals()
    {
        var a = settings.atmosphere; ref SkyFrame f = ref _frame;
        // the sun still lights the highest air and clouds (20 km) when it has set for the ground
        bool lit = f.toSun.y > SkyAirTable.Horizon(20f) - SkyAirTable.SunRadius;
        Shader.SetGlobalVector(kSun, new Vector4(f.toSun.x, f.toSun.y, f.toSun.z, lit ? 1f : 0f));
        Shader.SetGlobalVector(kMoon, new Vector4(f.toMoon.x, f.toMoon.y, f.toMoon.z, f.moonLit));
        Shader.SetGlobalVector(kWorld, new Vector4(f.camera.x * 0.001f, f.camera.z * 0.001f, f.cameraKm, f.seaLevel));
        Shader.SetGlobalVector(kExposure, new Vector4(f.exposure, _lastExposure, _eye, 0f));
        Shader.SetGlobalVector(kTime, new Vector4((float)_seconds, f.dt, f.hour, f.dayOfYear));
        Shader.SetGlobalVector(kPlace, _place);
        Shader.SetGlobalVector(kAirA, SkyAtmosphere.AirA(a)); Shader.SetGlobalVector(kAirB, SkyAtmosphere.AirB(a));
        Shader.SetGlobalVector(kLut, SkyAtmosphere.LutSize); Shader.SetGlobalVector(kView, SkyAtmosphere.ViewSize);
        Shader.SetGlobalVector(kStars, new Vector4(a.starBrightness, a.starDensity, a.starTwinkle, a.meteorRate));
        Shader.SetGlobalVector(kDiscs, new Vector4(a.sunSize, a.moonSize, 1f, 0f));
    }

    // ---- light on the scene -------------------------------------------------------------------------------------------

    // The CPU's copy of the air follows an edit within a few frames.
    void PrepareAir()
    {
        Vector4 a = SkyAtmosphere.AirA(settings.atmosphere), b = SkyAtmosphere.AirB(settings.atmosphere);
        if (_air == null) { _air = new SkyAirTable(a, b).Finish(); _airA = a; _airB = b; _shValid = false; return; }
        if (_nextAir == null && (a != _airA || b != _airB)) { _nextAir = new SkyAirTable(a, b); _nextA = a; _nextB = b; }
        if (_nextAir == null) return;
        _nextAir.Step(2);
        if (_nextAir.Ready) { _air = _nextAir; _airA = _nextA; _airB = _nextB; _nextAir = null; _shValid = false; }
    }

    // The same share for the light: the sun's or the moon's, whichever it is.
    public float LightOnScene { get; private set; } = 1f;
    // The share of the sky's light the scene's materials get. Even steps for the eye, and late: the land must not get brighter while the sun sets.
    public static float SkyOnScene(SkyAtmosphereSettings a, float sunY) =>
        Mathf.Exp(Mathf.Lerp(Mathf.Log(Mathf.Max(1e-3f, a.nightOnScene)), Mathf.Log(Mathf.Max(1e-3f, a.daySkyOnScene)), SkyCelestial.Smooth(-0.045f, 0.04f, sunY)));

    void LightScene()
    {
        var a = settings.atmosphere; ref SkyFrame f = ref _frame;
        float km = Mathf.Min(f.cameraKm, kLightTopKm), dip = SkyAirTable.Horizon(km) - SkyAirTable.Horizon(0.002f);
        Vector3 sunDir = f.toSun; sunDir.y = SkyCelestial.Apparent(sunDir.y, dip); sunDir.Normalize();
        SunIrradiance = _air.SunT(km, sunDir.y) * (SkyAirTable.Power / Mathf.PI);
        MoonIrradiance = a.moonlight * (f.moonLit * SkyCelestial.Smooth(-0.02f, 0.075f, f.toMoon.y));

        if (a.driveLight && _light != null)
        {
            bool sun = SkyCelestial.PickLight(SunIrradiance, MoonIrradiance, f.toSun.y - dip, out Vector3 l);
            LightOnScene = sun ? a.dayOnScene : a.nightOnScene;
            l *= f.exposure * LightOnScene;
            float peak = Mathf.Max(l.x, Mathf.Max(l.y, l.z));
            _light.useColorTemperature = false;
            _light.color = peak > 0f ? new Color(l.x / peak, l.y / peak, l.z / peak).gamma : Color.black;
            _light.intensity = peak;
            _light.transform.rotation = Quaternion.LookRotation(sun ? -sunDir : -f.toMoon, SkyCelestial.Pole(f.latitude));
        }

        if (a.driveAmbient)
        {
            // a ring of directions a frame while the sun or the moon moves, all of them after a jump
            if (!_shValid || f.jumped) { for (int i = 0; i < SkyAirTable.Rings; i++) _air.Ambient(i, km, f.toSun, f.toMoon, f.moonLit, _rings[i]); _shLeft = 0; }
            else if (SkyAtmosphere.ViewStale(_shSun.y, _shKm, f.toSun.y, km) || (f.toSun - _shSun).sqrMagnitude > 1e-6f || (f.toMoon - _shMoon).sqrMagnitude > 1e-6f) _shLeft = SkyAirTable.Rings;
            if (!_shValid || f.jumped || _shLeft > 0) { _shSun = f.toSun; _shMoon = f.toMoon; _shKm = km; _shValid = true; }
            if (_shLeft > 0) { _shLeft--; _shRing = (_shRing + 1) % SkyAirTable.Rings; _air.Ambient(_shRing, km, f.toSun, f.toMoon, f.moonLit, _rings[_shRing]); }
            Array.Clear(_sh, 0, 9);
            foreach (var ring in _rings) for (int i = 0; i < 9; i++) _sh[i] += ring[i];
            var probe = new SphericalHarmonicsL2();
            float share = SkyOnScene(a, f.toSun.y);
            float neutral = Mathf.Max(0.7f * Overcast, a.dayShadeNeutral * SkyCelestial.Smooth(0.05f, 0.35f, f.toSun.y));     // a low sun keeps its colours
            if (neutral > 0f)
                for (int i = 0; i < 9; i++) { Vector3 c = _sh[i]; float grey = 0.2126f * c.x + 0.7152f * c.y + 0.0722f * c.z; _sh[i] = Vector3.Lerp(c, new Vector3(grey, grey, grey), neutral) * (1f - 0.75f * Overcast); }
            SkyAirTable.Write(_sh, f.exposure * a.ambientStrength * share, ref probe);
            RenderSettings.ambientMode = AmbientMode.Custom;
            RenderSettings.ambientProbe = probe;
        }

        if (a.driveFogColor && RenderSettings.fog)
        {
            Vector3 c = _air.HorizonColor(km, f.toSun.y) * f.exposure;
            RenderSettings.fogColor = new Color(c.x, c.y, c.z).gamma;
        }

        if (_skybox == null && a.background != null) _skybox = new Material(a.background) { hideFlags = HideFlags.HideAndDontSave };
        if (_skybox != null) RenderSettings.skybox = _skybox;
        if (a.driveReflections && _skybox != null) Reflect();
    }

    // A cubemap of the sky for everything that has no reflection probe of its own.
    ReflectionProbe _probe; int _probeJob = -1; Vector3 _probeOf = new Vector3(float.NaN, 0f, 0f);
    void Reflect()
    {
        if (_probe == null)
        {
            var go = new GameObject("SkyReflection") { hideFlags = HideFlags.HideAndDontSave };
            _probe = go.AddComponent<ReflectionProbe>();
            _probe.mode = ReflectionProbeMode.Realtime; _probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting; _probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.IndividualFaces;
            _probe.clearFlags = ReflectionProbeClearFlags.Skybox; _probe.cullingMask = 0; _probe.resolution = 64; _probe.hdr = true;
            _probe.size = Vector3.one * 0.01f; _probe.importance = 0; _probe.nearClipPlane = 0.1f; _probe.farClipPlane = 1f;
            _probeOf.x = float.NaN; _probeJob = -1;
        }
        if (_probeJob >= 0)
        {
            if (!_probe.IsFinishedRendering(_probeJob)) return;
            _probeJob = -1;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = _probe.texture;
        }
        var now = new Vector3(_frame.toSun.y, _frame.toMoon.y, Mathf.Log(Mathf.Max(1e-6f, _frame.exposure)));
        if (Mathf.Abs(now.x - _probeOf.x) < 0.01f && Mathf.Abs(now.y - _probeOf.y) < 0.05f && Mathf.Abs(now.z - _probeOf.z) < 0.08f) return;
        _probe.transform.position = _frame.camera;
        if (!QualitySettings.realtimeReflectionProbes) { QualitySettings.realtimeReflectionProbes = true; _probesOn = true; }   // off in the project: a probe would never finish
        _probeJob = _probe.RenderProbe();
        _probeOf = now;
    }

    // The sky's brightness is made for one tone curve and one exposure (SKY.md, Brightness). They lie over the scene's own while there is a sky; the scene's bloom stays.
    Volume _post;
    void Grade()
    {
        bool own = SceneHas(settings.post);
        if (_post != null && (own || _post.sharedProfile != settings.post)) Ungrade();
        if (_post == null && !own) _post = MakePost(settings.post);
    }
    void Ungrade() { if (_post != null) { _post.enabled = false; CoreUtils.Destroy(_post.gameObject); } _post = null; }      // off at once: it is there until the end of the frame
    public const float PostPriority = 10f;      // the scenes' volumes have 0, CameraAntialiasing's clamp of the bloom has 1000
    // Hidden ones, as ours, are not found.
    public static bool SceneHas(VolumeProfile post)
    {
        foreach (var v in FindObjectsByType<Volume>(FindObjectsSortMode.None)) if (v.isGlobal && v.weight > 0f && v.isActiveAndEnabled && v.sharedProfile == post) return true;
        return false;
    }
    public static Volume MakePost(VolumeProfile post)
    {
        if (post == null) return null;
        var v = new GameObject("Sky post") { hideFlags = HideFlags.HideAndDontSave }.AddComponent<Volume>();
        v.isGlobal = true; v.priority = PostPriority; v.sharedProfile = post;
        return v;
    }

    // ---- what the scene had -------------------------------------------------------------------------------------------

    Light _light;
    Color _lightColor; float _lightIntensity; bool _lightKelvin; Quaternion _lightAt;
    UnityEngine.SceneManagement.Scene _scene;
    Material _hadSkybox; AmbientMode _hadAmbient; SphericalHarmonicsL2 _hadProbe; Color _hadFog; DefaultReflectionMode _hadReflection; Texture _hadCube;
    bool _probesOn;   // switched on by us

    // RenderSettings belong to the active scene. Another one took over: give the old one its own back if it is still there, remember what the new one had.
    void FollowScene()
    {
        var now = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (now == _scene) return;
        if (_scene.IsValid() && _scene.isLoaded && UnityEngine.SceneManagement.SceneManager.SetActiveScene(_scene))
        {
            Get<SkyAir>()?.GiveFogBack();
            RestoreScene();
            UnityEngine.SceneManagement.SceneManager.SetActiveScene(now);
        }
        RestoreLight();
        Save(); Grade();
        _probeOf.x = float.NaN;   // the new scene gets the reflection too
    }

    void Save()
    {
        _scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        _hadSkybox = RenderSettings.skybox; _hadAmbient = RenderSettings.ambientMode; _hadProbe = RenderSettings.ambientProbe; _hadFog = RenderSettings.fogColor;
        _hadReflection = RenderSettings.defaultReflectionMode; _hadCube = RenderSettings.customReflectionTexture;
        _light = sunLight != null ? sunLight : RenderSettings.sun;
        if (_light == null)
            foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l.type == LightType.Directional && l.isActiveAndEnabled && (_light == null || l.intensity > _light.intensity)) _light = l;
        if (_light == null) return;
        _lightColor = _light.color; _lightIntensity = _light.intensity; _lightKelvin = _light.useColorTemperature; _lightAt = _light.transform.rotation;
    }

    void RestoreLight()
    {
        if (_light != null)
        {
            _light.color = _lightColor; _light.intensity = _lightIntensity; _light.useColorTemperature = _lightKelvin; _light.transform.rotation = _lightAt;
        }
        _light = null;
    }
    void RestoreScene()
    {
        RenderSettings.skybox = _hadSkybox; RenderSettings.ambientMode = _hadAmbient; RenderSettings.ambientProbe = _hadProbe; RenderSettings.fogColor = _hadFog;
        RenderSettings.defaultReflectionMode = _hadReflection; RenderSettings.customReflectionTexture = _hadCube;
    }
    void Restore()
    {
        RestoreLight();
        if (_scene == UnityEngine.SceneManagement.SceneManager.GetActiveScene()) RestoreScene();
        if (_probesOn) { QualitySettings.realtimeReflectionProbes = false; _probesOn = false; }
        if (_probe != null) CoreUtils.Destroy(_probe.gameObject);
        _probe = null; _probeJob = -1;
        Ungrade();
    }

#if UNITY_EDITOR
    // A new sky asset finds its shaders by itself.
    void OnValidate()
    {
        if (settings == null) return;
        settings.FindShaders();
        var a = settings.atmosphere;
        if (settings.post == null && (settings.post = UnityEditor.AssetDatabase.LoadAssetAtPath<VolumeProfile>(SkySettings.PostProfile)) != null) UnityEditor.EditorUtility.SetDirty(settings);
        if (a.compute != null && a.background != null) return; const string dir = SkySettings.ShaderFolder;
        if (a.compute == null) a.compute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(dir + "SkyAtmosphere.compute");
        if (a.background == null) a.background = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(dir + "SkyBackground.shader");
        UnityEditor.EditorUtility.SetDirty(settings);
    }
#endif
}
