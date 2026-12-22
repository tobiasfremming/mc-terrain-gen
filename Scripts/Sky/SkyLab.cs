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
        public enum Face { Sun, Moon, North }
        public Face face;
        [Tooltip("Degrees right of what it faces, and up.")]
        public float aside, up;
        [Tooltip("Goes on to the next night with curtains.")]
        public bool aurora;
    }

    public Preset[] presets =
    {
        new Preset { name = "clear noon", day = 171f, hour = 11.72f, latitude = 59.91f, face = Preset.Face.Sun, aside = -83f, up = 12f },
        new Preset { name = "golden hour", day = 263f, hour = 17.57f, latitude = 59.91f, face = Preset.Face.Sun, aside = -6f, up = 8f },
        new Preset { name = "red twilight", day = 263f, hour = 18.2f, latitude = 59.91f, face = Preset.Face.Sun, aside = -14f, up = 10f },
        new Preset { name = "blue hour", day = 263f, hour = 18.5f, latitude = 59.91f, face = Preset.Face.Sun, aside = -50f, up = 10f },
        new Preset { name = "full moon", day = 269f, hour = 19.72f, latitude = 59.91f, face = Preset.Face.Moon, aside = 0f, up = 12f },
        new Preset { name = "polar aurora", day = 355f, hour = 0.26f, latitude = 69.65f, face = Preset.Face.North, aside = 0f, up = 28f, aurora = true },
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

    void Awake()
    {
        _sky = GetComponent<SkySystem>();
        _wind = FindFirstObjectByType<WindLab>();
        _sky.overrideHour = _sky.overrideDay = _sky.overrideLatitude = true;
    }

    void Start()
    {
        if (startPreset >= 0) Apply(startPreset);
        Push();
    }

    public void Apply(int i)
    {
        if (presets == null || presets.Length == 0) return;
        _preset = (i % presets.Length + presets.Length) % presets.Length;
        var p = presets[_preset];
        hour = p.hour; day = p.day; latitude = p.latitude;
        for (int n = 0, seed = _sky.settings.aurora.seed; p.aurora && n < 60 && (SkyAurora.NightForm(day, seed) != 2 || SkyAurora.Activity(day, seed) < 0.3f); n++) day = day % 365f + 1f;
        Push();
        var m = SkyCelestial.At(day, hour, latitude, _sky.settings.atmosphere.longitude, _sky.settings.atmosphere.utcOffset);
        Vector3 to = p.face == Preset.Face.Sun ? SkyCelestial.ToSun(m) : p.face == Preset.Face.Moon ? SkyCelestial.ToMoon(m) : Vector3.forward;
        var cam = Camera.main;
        if (cam == null) return;
        cam.transform.rotation = Quaternion.Euler(-p.up, Mathf.Atan2(to.x, to.z) * Mathf.Rad2Deg + p.aside, 0f);
        // the walker keeps its own angles: it reads them again
        var walker = cam.GetComponent<GrassLabController>();
        var grass = _wind != null ? _wind.grassLab : null;
        if (walker != null && grass != null) { bool flying = walker.Flying; if (!flying) walker.Init(grass.GroundHeight, grass.FieldHalfExtent); }
    }

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.Tab)) showPanel = !showPanel;
        if (Input.GetKeyDown(KeyCode.C)) Apply(_preset + 1);
        if (Input.GetKeyDown(KeyCode.X)) running = !running;
        float step = (Input.GetKey(KeyCode.Period) ? 1f : 0f) - (Input.GetKey(KeyCode.Comma) ? 1f : 0f);
        Advance(step * Time.deltaTime + (running ? speed / 60f * Time.deltaTime : 0f));
        Push();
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
        if (Time.unscaledTime < _medianAt) return;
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
        const float x = 10f, w = 420f;
        float y = 10f;
        var f = _sky.Frame; var a = _sky.settings.atmosphere;
        GUI.Box(new Rect(x, y, w, 72f), GUIContent.none);
        GUI.Label(new Rect(x + 8f, y + 6f, w - 16f, 64f),
            $"sun {Mathf.Asin(f.toSun.y) * Mathf.Rad2Deg:F1} deg   moon {Mathf.Asin(f.toMoon.y) * Mathf.Rad2Deg:F1} deg, {f.moonLit:P0} lit   eye x{f.exposure:0.##}   {f.camera.y - f.seaLevel:F0} m above the sea\n" +
            $"frame {_median:F1} ms ({1000f / Mathf.Max(0.01f, _median):F0} fps)" + (_gpu > 0f ? $"   GPU {_gpu:F1} ms" : "") + "\n" +
            "Tab panel   C next preset   X clock runs / stands   , . time");
        y += 78f;
        GUI.Box(new Rect(x, y, w, 192f), GUIContent.none);
        Slider(x, y + 5f, "time of day", ref hour, 0f, 23.99f, Clock(hour));
        Slider(x, y + 31f, "day of the year", ref day, 1f, 366f, Mathf.FloorToInt(day).ToString());
        Slider(x, y + 57f, "latitude", ref latitude, -90f, 90f, latitude.ToString("0.#"));
        float s = Mathf.Sqrt(speed);
        if (Slider(x, y + 83f, "minutes a second", ref s, 0f, 24.5f, running ? speed.ToString("0.#") : "stands")) { speed = s * s; running = true; }
        // the asset itself, as its inspector would: what you find stays
        var r = _sky.settings.aurora; float act = r.overrideActivity ? r.activity : 0f;
        bool changed = Slider(x, y + 135f, "aurora", ref act, 0f, 1f, r.overrideActivity ? act.ToString("P0") : "the night's");
        if (changed) { r.overrideActivity = act > 0.01f; r.activity = act; }
        ref float far = ref _sky.settings.air.hazeDistanceScale;
        changed |= Slider(x, y + 161f, "haze over land x", ref far, 0f, 30f, far.ToString("0.#"));
        if (Slider(x, y + 109f, "haze", ref a.haze, 0f, 10f, a.haze.ToString("0.##")) | changed)
        {
#if UNITY_EDITOR
            UnityEditor.EditorUtility.SetDirty(_sky.settings);
#endif
        }
        y += 198f;
        for (int i = 0; i < presets.Length; i++)
            if (GUI.Button(new Rect(x + i % 3 * 140f, y + i / 3 * 26f, 138f, 24f), (i == _preset ? "> " : "") + presets[i].name)) Apply(i);
    }
}
