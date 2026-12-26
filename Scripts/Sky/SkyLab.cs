using UnityEngine;

// The sky's test scene (Marching Cubes / Sky Lab): WindLab's land, grass, trees and wind under the V10 sky, with the clock in your hands.
//   Tab  panel on / off      C  next preset      X  clock runs / stands      , .  back / forward in time (hold)
// WindLab and GrassLab keep their own keys. Esc frees the mouse for the sliders.
[DefaultExecutionOrder(100)]   // after WindLab has settled, before SkySystem
[RequireComponent(typeof(SkySystem))]
public class SkyLab : MonoBehaviour
{
    // Local solar time: the sun is highest about 12. The days and hours are those of the original's own pictures.
    [System.Serializable]
    public struct Preset
    {
        public string name;
        [Range(1f, 366f)] public float day;
        [Range(0f, 24f)] public float hour;
        [Range(-90f, 90f)] public float latitude;
        public enum Face { Sun, Moon, North, Storm }
        public Face face;
        [Tooltip("Degrees right of what it faces, and up.")]
        public float aside, up;
        [Tooltip("Goes on to the next night with curtains.")]
        public bool aurora;
        [Tooltip("SkyWeatherSettings' overrides: -1 = the wind's own weather, 0 .. 1 by hand.")]
        [Range(-1f, 1f)] public float cover, storm, rain, snow;
    }

    static Preset P(string name, float day, float hour, float latitude, Preset.Face face, float aside, float up, float cover, float storm = 0f, float rain = -1f, float snow = -1f, bool aurora = false) =>
        new Preset { name = name, day = day, hour = hour, latitude = latitude, face = face, aside = aside, up = up, cover = cover, storm = storm, rain = rain, snow = snow, aurora = aurora };

    public Preset[] presets =
    {
        P("clear noon", 171f, 11.72f, 59.91f, Preset.Face.Sun, -83f, 12f, 0f),
        P("golden hour", 263f, 17.57f, 59.91f, Preset.Face.Sun, -6f, 8f, 0f),
        P("red twilight", 263f, 18.2f, 59.91f, Preset.Face.Sun, -14f, 10f, 0f),
        P("blue hour", 263f, 18.5f, 59.91f, Preset.Face.Sun, -50f, 10f, 0f),
        P("full moon", 269f, 19.72f, 59.91f, Preset.Face.Moon, 0f, 12f, 0f),
        P("polar aurora", 355f, 0.26f, 69.65f, Preset.Face.North, 0f, 28f, 0f, aurora: true),
        P("day clouds", 171f, 11.72f, 59.91f, Preset.Face.Sun, -83f, 14f, 0.40f),
        P("golden clouds", 263f, 17.57f, 59.91f, Preset.Face.Sun, -6f, 12f, 0.42f),
        P("red clouds", 263f, 18.2f, 59.91f, Preset.Face.Sun, -5f, 14f, 0.42f),
        P("rain", 171f, 14f, 59.91f, Preset.Face.Sun, -83f, 8f, 1f, 0f, 1f),
        P("snowfall", 20f, 11.5f, 59.91f, Preset.Face.Sun, -83f, 8f, 1f, 0f, -1f, 1f),
        P("dusk storm", 263f, 18.1f, 59.91f, Preset.Face.Storm, 6f, 14f, 0.14f, 1f),
        P("aurora, clouds", 355f, 0.26f, 69.65f, Preset.Face.North, 0f, 24f, 0.34f, aurora: true),
        P("the wind's", 171f, 11.72f, 59.91f, Preset.Face.Sun, -83f, 14f, -1f, -1f),
    };
    [Tooltip("The preset at Play; -1: the values below.")]
    public int startPreset = 1;

    [Header("Now")]
    [Range(0f, 24f)] public float hour = 12f;
    [Range(1f, 366f)] public float day = 172f;
    [Range(-90f, 90f)] public float latitude = 59.91f;
    [Tooltip("Minutes of sky time a second.")]
    [Range(0f, 600f)] public float speed = 1f;
    public bool running = true;
    public bool showPanel = true;

    SkySystem _sky;
    WindLab _wind;
    int _preset = -1;
    double _seaOfX = double.NaN, _seaOfZ;
    readonly float[] _ms = new float[120], _sorted = new float[120];
    int _msAt;
    readonly FrameTiming[] _timing = new FrameTiming[1];
    float _gpu, _median, _medianAt;
    SkySettings _asset;    // the scene's own Sky.asset: this Play runs on a copy, so nothing here writes to it but "save as default"

    // GPU ms of the parts, by their passes' names; 0 when a part does nothing. Median-like: eased.
    static readonly string[] kPasses = { "Sky maps and volumes", "Sky clouds", "Sky rain", "Sky god rays", "Sky composite", "Sky aurora", "Sky fog", "Sky leaf rays", "Sky glare", "Sky dust" }, kShort = { "maps", "clouds", "curtains", "rays", "air", "aurora", "fog", "leaves", "glare", "dust" };
    readonly UnityEngine.Profiling.Recorder[] _parts = new UnityEngine.Profiling.Recorder[kPasses.Length];
    readonly float[] _partMs = new float[kPasses.Length];
    string _partText = "";

    void Awake()
    {
        _sky = GetComponent<SkySystem>();
        _wind = FindFirstObjectByType<WindLab>();
        _sky.overrideHour = _sky.overrideDay = _sky.overrideLatitude = true;
        _asset = _sky.settings;
        if (_asset != null) { _sky.settings = Instantiate(_asset); _sky.settings.name = _asset.name + " (this Play)"; }
    }

    void OnDestroy()
    {
        if (_asset != null && _sky != null) { var copy = _sky.settings; _sky.settings = _asset; if (copy != _asset) Destroy(copy); }
        SkyWeather.GroundHeight = null;
    }

    void Start()
    {
        if (_wind != null && _wind.grassLab != null) { var g = _wind.grassLab; SkyWeather.GroundHeight = (x, z) => g.GroundHeight(x, z); }     // drops land; the lab has no colliders
        if (_wind != null) _wind.MapShown = false;      // M: it covers this panel in a small Game view
        if (startPreset >= 0) Apply(startPreset);
        Push();
    }

#if UNITY_EDITOR
    // What the sliders found, into Sky.asset, for every scene that uses it. Not the weather by hand: that would stand over all of them. Undo takes it back.
    void SaveAsDefault()
    {
        if (_asset == null || _sky.settings == _asset) return;
        UnityEditor.Undo.RecordObject(_asset, "Save the sky as default");
        var o = _asset.weather; var hand = (o.choice, o.overrideCoverage, o.overrideStorm, o.overrideRain, o.overrideSnow, o.overrideFog, o.overrideDust, o.overrideBlizzard); string name = _asset.name;
        UnityEditor.EditorUtility.CopySerialized(_sky.settings, _asset);
        o = _asset.weather; (o.choice, o.overrideCoverage, o.overrideStorm, o.overrideRain, o.overrideSnow, o.overrideFog, o.overrideDust, o.overrideBlizzard) = hand; _asset.name = name;
        UnityEditor.EditorUtility.SetDirty(_asset); UnityEditor.AssetDatabase.SaveAssetIfDirty(_asset);
        Debug.Log("SkyLab: saved to " + UnityEditor.AssetDatabase.GetAssetPath(_asset), _asset);
    }
#endif

    // One choice for the whole weather; the sliders start from it again.
    public void Choose(SkyWeatherSettings.Choice c) { ByHand(c, -1f, -1f, -1f, -1f); Renew(); }
    bool ByHand(SkyWeatherSettings.Choice c, float cover, float storm, float rain, float snow)
    {
        var s = _sky.settings.weather;
        if (s.choice == c && s.overrideCoverage == cover && s.overrideStorm == storm && s.overrideRain == rain && s.overrideSnow == snow && s.overrideFog < 0f && s.overrideDust < 0f && s.overrideBlizzard < 0f) return false;
        s.choice = c; s.overrideCoverage = cover; s.overrideStorm = storm; s.overrideRain = rain; s.overrideSnow = snow; s.overrideFog = s.overrideDust = s.overrideBlizzard = -1f;
        return true;
    }

    public void Apply(int i)
    {
        if (presets == null || presets.Length == 0) return;
        _preset = (i % presets.Length + presets.Length) % presets.Length;
        var p = presets[_preset];
        hour = p.hour; day = p.day; latitude = p.latitude;
        if (ByHand(SkyWeatherSettings.Choice.World, p.cover, p.storm, p.rain, p.snow)) SkyWeather.Jump();
        for (int n = 0, seed = _sky.settings.aurora.seed; p.aurora && n < 60 && (SkyAurora.NightForm(day, seed) != 2 || SkyAurora.Activity(day, seed) < 0.3f); n++) day = day % 365f + 1f;
        Push();
        var m = SkyCelestial.At(day, hour, latitude, _sky.settings.atmosphere.longitude, _sky.settings.atmosphere.utcOffset);
        _toStorm = p.face == Preset.Face.Storm;
        Vector3 to = p.face == Preset.Face.Sun ? SkyCelestial.ToSun(m) : p.face == Preset.Face.Moon ? SkyCelestial.ToMoon(m) : Vector3.forward;
        Look(to, p);
    }
    // The weather the sliders ask for, in two seconds. By itself it would come in over a minute. Presets, which set another hour as well: at once.
    void Renew() => SkyWeather.Hurry();
    bool _renew;        // a slider of the weather was moved: when it is let go
    bool _toStorm;      // once the weather has put its tower up
    void Look(Vector3 to, Preset p)
    {
        var cam = Camera.main;
        if (cam == null) return;
        cam.transform.rotation = Quaternion.Euler(-p.up, Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg + p.aside, 0f);
        // the walker keeps its own angles: it reads them again
        var walker = cam.GetComponent<GrassLabController>();
        var grass = _wind != null ? _wind.grassLab : null;
        if (walker != null && grass != null) { bool flying = walker.Flying; if (!flying) walker.Init(grass.GroundHeight, grass.FieldHalfExtent); }
    }

    void OnEnable() { GrassLabController.PanelAt += OnPanel; }
    void OnDisable() { GrassLabController.PanelAt -= OnPanel; }

    // Where the panel is. In a narrow Game view the weather goes under WindLab's box, and away while WindLab's map is open.
    static bool Narrow => Screen.width < 1300;
    const float kPanel = 420f, kWeatherHigh = 590f;
    Rect WeatherBox => Narrow && _wind != null && _wind.MapShown ? Rect.zero : new Rect(440f, Narrow ? 110f : 10f, kPanel, kWeatherHigh);
    Rect LeftBox => new Rect(10f, 10f, kPanel, 374f + (presets.Length + 2) / 3 * 26f);
    bool OnPanel(Vector2 p) => showPanel && (LeftBox.Contains(p) || WeatherBox.Contains(p));

    void Update()
    {
        if (_renew && GUIUtility.hotControl == 0) { _renew = false; Renew(); }
        if (Input.GetKeyDown(KeyCode.Tab)) showPanel = !showPanel;
        if (Input.GetKeyDown(KeyCode.C)) Apply(_preset + 1);
        if (Input.GetKeyDown(KeyCode.X)) running = !running;
        float step = (Input.GetKey(KeyCode.Period) ? 1f : 0f) - (Input.GetKey(KeyCode.Comma) ? 1f : 0f);
        Advance(step * Time.deltaTime + (running ? speed / 60f * Time.deltaTime : 0f));
        Push();
        if (_toStorm && _sky.Get<SkyWeather>() is SkyWeather w && w.NearestStorm(out Vector2 way)) { _toStorm = false; Look(new Vector3(way.x, 0f, way.y), presets[_preset]); }
        SetSea();
        Measure();
    }

    void Advance(float hours)
    {
        hour += hours;
        while (hour >= 24f) { hour -= 24f; day = day >= 366f ? 1f : day + 1f; }
        while (hour < 0f) { hour += 24f; day = day < 2f ? 366f : day - 1f; }
    }

    void Push() { _sky.hour = hour; _sky.day = day; _sky.latitude = latitude; }

    // The lab stands at y 0 wherever it is on the map: the sea lies that much lower.
    void SetSea()
    {
        var w = WindSystem.Active;
        if (w == null || w.Model == null || w.OriginX == _seaOfX && w.OriginZ == _seaOfZ) return;
        _seaOfX = w.OriginX; _seaOfZ = w.OriginZ;
        _sky.seaLevel = -w.Ground(0f, 0f);
    }

    // ---- panel --------------------------------------------------------------------------------------------------------

    void Measure()
    {
        _ms[_msAt++ % _ms.Length] = Time.unscaledDeltaTime * 1000f;
        FrameTimingManager.CaptureFrameTimings();
        if (FrameTimingManager.GetLatestTimings(1, _timing) > 0 && _timing[0].gpuFrameTime > 0.0) _gpu = Mathf.Lerp(_gpu, (float)_timing[0].gpuFrameTime, 0.05f);
        for (int i = 0; i < kPasses.Length; i++)
        {
            if (_parts[i] == null || !_parts[i].isValid) { if (Time.frameCount % 60 == i) _parts[i] = UnityEngine.Profiling.Recorder.Get(kPasses[i]); continue; }
            if (showPanel && !_parts[i].enabled) _parts[i].enabled = true;
            _partMs[i] = Mathf.Lerp(_partMs[i], _parts[i].gpuElapsedNanoseconds * 1e-6f, 0.05f);
        }
        if (Time.unscaledTime < _medianAt) return;
        float all = 0f; _partText = "";
        for (int i = 0; i < kPasses.Length; i++) { all += _partMs[i]; if (_partMs[i] > 0.005f) _partText += $"   {kShort[i]} {_partMs[i]:F2}"; }
        _partText = $"sky GPU {all:F2} ms{_partText}";
        _medianAt = Time.unscaledTime + 0.5f;
        System.Array.Copy(_ms, _sorted, _ms.Length); System.Array.Sort(_sorted);
        _median = _sorted[_sorted.Length / 2];
    }

    static string Clock(float h) { int m = Mathf.FloorToInt(h * 60f); return $"{m / 60 % 24:00}:{m % 60:00}"; }

    static bool Slider(float x, float y, string name, ref float v, float min, float max, string shown)
    {
        GUI.Label(new Rect(x + 8f, y, 110f, 22f), name);
        float n = GUI.HorizontalSlider(new Rect(x + 120f, y + 6f, 220f, 18f), v, min, max);
        GUI.Label(new Rect(x + 348f, y, 70f, 22f), shown);
        if (n == v) return false;
        v = n; return true;
    }

    void OnGUI()
    {
        if (!showPanel || _sky.settings == null) return;
        const float x = 10f, w = kPanel;
        float y = 10f;
        var f = _sky.Frame; var a = _sky.settings.atmosphere;
        GUI.Box(new Rect(x, y, w, 72f), GUIContent.none);
        GUI.Label(new Rect(x + 8f, y + 6f, w - 16f, 64f),
            $"sun {Mathf.Asin(f.toSun.y) * Mathf.Rad2Deg:F1} deg   moon {Mathf.Asin(f.toMoon.y) * Mathf.Rad2Deg:F1} deg, {f.moonLit:P0} lit   eye x{f.exposure:0.##}   {f.camera.y - f.seaLevel:F0} m up\n" +
            $"frame {_median:F1} ms ({1000f / Mathf.Max(0.01f, _median):F0} fps)" + (_gpu > 0f ? $"   GPU {_gpu:F1} ms" : "") + "\n" +
            "Tab panel  C preset  X clock  , . time  M map  Esc frees the mouse");
        y += 78f;
        GUI.Box(new Rect(x, y, w, 296f), GUIContent.none);
        Slider(x, y + 5f, "time of day", ref hour, 0f, 23.99f, Clock(hour));
        Slider(x, y + 31f, "day of the year", ref day, 1f, 366f, Mathf.FloorToInt(day).ToString());
        Slider(x, y + 57f, "latitude", ref latitude, -90f, 90f, latitude.ToString("0.#"));
        float s = Mathf.Sqrt(speed);
        if (Slider(x, y + 83f, "minutes a second", ref s, 0f, 24.5f, running ? speed.ToString("0.#") : "stands")) { speed = s * s; running = true; }
        var r = _sky.settings.aurora; float act = r.overrideActivity ? r.activity : 0f;
        if (Slider(x, y + 135f, "aurora (at night)", ref act, 0f, 1f, r.overrideActivity ? act.ToString("P0") : "the night's")) { r.overrideActivity = act > 0.01f; r.activity = act; }
        ref float far = ref _sky.settings.air.hazeDistanceScale;
        Slider(x, y + 161f, "haze over land x", ref far, 0f, 30f, far.ToString("0.#"));
        Slider(x, y + 187f, "sun on the land", ref a.dayOnScene, 0f, 1f, a.dayOnScene.ToString("0.##"));
        Slider(x, y + 213f, "sky on the land", ref a.daySkyOnScene, 0f, 1.5f, a.daySkyOnScene.ToString("0.##"));
        Slider(x, y + 109f, "haze", ref a.haze, 0f, 10f, a.haze.ToString("0.##"));
        Slider(x, y + 239f, "sun size x", ref a.sunSize, 1f, 10f, a.sunSize.ToString("0.#"));
        Slider(x, y + 265f, "moon size x", ref a.moonSize, 1f, 10f, a.moonSize.ToString("0.#"));
        y += 302f;
        for (int i = 0; i < presets.Length; i++)
            if (GUI.Button(new Rect(x + i % 3 * 140f, y + i / 3 * 26f, 138f, 24f), (i == _preset ? "> " : "") + presets[i].name)) Apply(i);
        if (WeatherBox.width > 0f) Weather(WeatherBox.x, WeatherBox.y, w);
    }

    // Left end: as chosen in the row above, or as the world has it. Anything else is by hand.
    bool Hand(float x, float y, string name, ref float v)
    {
        float n = v < 0f ? -0.05f : v;
        if (!Slider(x, y, name, ref n, -0.05f, 1f, v >= 0f ? v.ToString("0.##") : _sky.settings.weather.choice == SkyWeatherSettings.Choice.World ? "the world's" : "as chosen")) return false;
        v = n < 0f ? -1f : n; _renew = true; return true;
    }
    // As strong as the slider says, or 0.6.
    void CallStorm(float distance)
    {
        var s = _sky.settings.weather; var cam = Camera.main; if (cam == null) return;
        if (s.overrideDust <= 0f) s.overrideDust = 0.6f; s.overrideBlizzard = -1f;
        SkyDust.Summon(cam.transform.position, s.overrideDust, distance, 0f);
    }
    // The same with snow, and with clouds and falling snow if there are none by hand.
    void CallSnow(float distance)
    {
        var s = _sky.settings.weather; var cam = Camera.main; if (cam == null) return;
        if (s.overrideBlizzard <= 0f) s.overrideBlizzard = 0.6f; s.overrideDust = s.choice == SkyWeatherSettings.Choice.Dust ? 0f : -1f;
        if (SkyHandWeather.Of(s).snow <= 0f) { s.overrideSnow = 0.5f; s.overrideRain = 0f; _renew = true; }
        SkyDust.SummonSnow(cam.transform.position, s.overrideBlizzard, distance, 0f);
    }
    static readonly string[] kChoices = { "world", "clear", "cloudy", "rain", "storm", "snow", "fog", "dust" };     // SkyWeatherSettings.Choice
    void Weather(float x, float y, float w)
    {
        var s = _sky.settings.weather; var c = _sky.settings.clouds; var a = _sky.settings.air;
        var wx = _sky.Get<SkyWeather>();
        GUI.Box(new Rect(x, y, w, kWeatherHigh), GUIContent.none);
        GUI.Label(new Rect(x + 8f, y + 6f, w - 16f, 40f), _partText + (wx != null ? $"\nweather CPU {wx.CpuMs:F2} ms   {wx.Here.temperature:F0} deg C   rain {wx.Precipitation.Rain:F2}   snow {wx.Precipitation.Snow:F2}" : ""));
        y += 44f;
        for (int i = 0; i < kChoices.Length; i++)
            if (GUI.Button(new Rect(x + 6f + i * 51.1f, y, 50f, 24f), (int)s.choice == i ? "[" + kChoices[i] + "]" : kChoices[i])) Choose((SkyWeatherSettings.Choice)i);
        y += 30f;
        Hand(x, y, "cloud cover", ref s.overrideCoverage);
        Hand(x, y + 26f, "storm", ref s.overrideStorm);
        Hand(x, y + 52f, "rain", ref s.overrideRain);
        Hand(x, y + 78f, "snow", ref s.overrideSnow);
        y += 26f; Hand(x, y + 78f, "dust storm", ref s.overrideDust);
        y += 28f;
        if (GUI.Button(new Rect(x + 8f, y + 76f, 130f, 24f), "sandstorm here")) CallStorm(0f);
        if (GUI.Button(new Rect(x + 142f, y + 76f, 134f, 24f), "sandstorm coming")) CallStorm(4500f);
        if (GUI.Button(new Rect(x + 280f, y + 76f, 130f, 24f), "almost here")) CallStorm(350f);
        y += 54f; Hand(x, y + 50f, "snowstorm", ref s.overrideBlizzard);
        if (GUI.Button(new Rect(x + 8f, y + 76f, 130f, 24f), "snowstorm here")) CallSnow(0f);
        if (GUI.Button(new Rect(x + 142f, y + 76f, 134f, 24f), "snowstorm coming")) CallSnow(4500f);
        if (GUI.Button(new Rect(x + 280f, y + 76f, 130f, 24f), "almost here")) CallSnow(350f);
        _renew |= Slider(x, y + 104f, "cloud amount x", ref s.cloudGain.x, 0f, 2f, s.cloudGain.x.ToString("0.##"));
        Slider(x, y + 130f, "cloud speed x", ref s.driftGain, 0f, 20f, s.driftGain.ToString("0.#"));
        Slider(x, y + 156f, "cloud life", ref c.lifeAmount, 0f, 1f, c.lifeAmount.ToString("0.##"));
        float minutes = c.lifePeriod / 60f;
        if (Slider(x, y + 182f, "life, minutes", ref minutes, 0.5f, 30f, minutes.ToString("0.#"))) c.lifePeriod = 60f * minutes;
        Slider(x, y + 208f, "leaf beams", ref a.leafRays, 0f, 3f, a.leafRays.ToString("0.##"));
        Slider(x, y + 234f, "Sun glare", ref a.sunGlare, 0f, 2f, a.sunGlare.ToString("0.##"));
        y += 26f;
        Switch(x + 8f, y + 236f, "clouds", ref c.enabled); Switch(x + 144f, y + 236f, "weather", ref s.enabled); Switch(x + 280f, y + 236f, "god rays", ref a.rays);
        Switch(x + 8f, y + 262f, "reduced flashes", ref s.reducedFlashes); Switch(x + 8f, y + 352f, "storm streamers", ref SkyDust.Streamers);
        if (GUI.Button(new Rect(x + 144f, y + 262f, 58f, 24f), "lightning")) SkyWeather.TriggerLightning();
        if (GUI.Button(new Rect(x + 204f, y + 262f, 74f, 24f), "strike near")) SkyWeather.TriggerNearStrike();
        if (GUI.Button(new Rect(x + 280f, y + 262f, 130f, 24f), SkyWeather.Wetness < 0.5f ? "soak the land" : "dry the land")) SkyWeather.Soak(SkyWeather.Wetness < 0.5f ? 1f : 0f);
        GUI.Label(new Rect(x + 8f, y + 290f, w - 16f, 36f), s.choice == SkyWeatherSettings.Choice.Dust || s.overrideDust > 0f || s.overrideBlizzard > 0f ? "Here: over you in 3 s. Coming: it rises at the horizon, here in 46 s. Almost here: 12 s. By the slider: after a minute and a half." : s.choice == SkyWeatherSettings.Choice.Fog ? "Fog lies in the hollows. Here it comes at once, in the world over some minutes." : "The weather changes when you let go of a slider. Speed and life show over some minutes.");
#if UNITY_EDITOR
        if (_asset != null && GUI.Button(new Rect(x + 8f, y + 326f, 130f, 24f), "save as default")) SaveAsDefault();
        GUI.Label(new Rect(x + 144f, y + 328f, w - 150f, 22f), "All else here lasts for this Play only.");
#endif
    }
    static bool Switch(float x, float y, string name, ref bool on)
    {
        bool n = GUI.Toggle(new Rect(x, y, 130f, 24f), on, " " + name);
        if (n == on) return false;
        on = n; return true;
    }
}
