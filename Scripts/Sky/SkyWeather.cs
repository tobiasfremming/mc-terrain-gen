using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

// The weather round the camera on a coarse grid, out of the wind's world: where air is wet, rises over a mountain or lies in a low it clouds over; behind the
// mountain and in a high it clears. Worked out a few rows a frame into a second copy, which takes over when it is whole. Plain maths, no scene.
public sealed class SkyWeatherGrid
{
    public const int N = 64;

    // What it reads: WindSystem's model and the state of its last update. Null model: the settings' own weather, the same everywhere.
    public struct Input
    {
        public WindModel model;
        public WindWorldState state;
        public double originX, originZ;     // map metres of the scene's origin
        public float latitude, day, hour;   // at the camera
    }

    public struct Point { public float saturation, storm, rain, temperature; }   // temperature: at sea level, deg C

    sealed class Map
    {
        public readonly Vector4[] cloud = new Vector4[N * N];   // r coverage x, g density x, b storm, a top x
        public readonly Vector4[] rain = new Vector4[N * N];    // x how ready it is to rain, y temperature at sea level, z saturation, w storm
        public Vector2 corner;                                  // world km
        public float size;
    }

    Map _front = new Map(), _back = new Map();
    readonly float[] _raw = new float[N * N], _height = new float[N * N], _warm = new float[N * N], _land = new float[N * N];
    Vector2 _groundCorner;
    float _groundSize;
    WindModel _groundOf;
    int _row;                      // 0..N the ground, ..2N the air over it
    bool _groundReady;
    double _groundX, _groundZ;

    public Vector4[] Cloud => _front.cloud;
    public Vector4[] Rain => _front.rain;
    public Vector2 Corner => _front.corner;
    public float Size => _front.size;
    public int Version { get; private set; }     // counts the finished sweeps
    public float Wettest { get; private set; }   // the highest readiness to rain on the map
    public float Stormiest { get; private set; }

    static float Step01(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }

    // The world's temperature by latitude (World Domain: 1 at the equator, 0.2 at the poles) as deg C at sea level, with the season and the time of day.
    public static float Temperature(float anomaly, float latitude, float land, float day, float hour)
    {
        float l = Mathf.Clamp01(Mathf.Abs(latitude) / 90f), t = Mathf.Lerp(1f, 0.2f, Mathf.Pow(l, 1.2f)) + anomaly;
        float cold = Mathf.Clamp(1f - (t - 0.2f) / 0.8f, 0f, 1.3f);
        float c = 28f - 50f * cold * Mathf.Sqrt(cold);
        c += Mathf.Lerp(5f, 14f, land) * Mathf.Sin(latitude * Mathf.Deg2Rad) * Mathf.Sin(2f * Mathf.PI * (day - 109f) / 365f);   // warmest about 20 July in the north
        return c + Mathf.Lerp(0.6f, 3.5f, land) * Mathf.Cos(2f * Mathf.PI * (hour - 15f) / 24f);
    }
    // 1 = all snow, 0 = all rain, sleet between (PRECIP_MODE 1 of the prototype). altitude in km.
    public static float SnowShare(float seaLevelTemperature, float altitude) => 1f - Step01(-1f, 2f, seaLevelTemperature - 6.5f * altitude);

    // How full of cloud the air is, 0 clear .. 1 overcast. lift: how fast the wind climbs the land, m/s; lee: m of mountain just upwind that stand higher.
    public static float Saturation(float moisture, float pressure, float storm, float lift, float lee, float mountain) =>
        0.40f + 0.95f * (moisture - 0.70f) + 0.55f * storm - 1.10f * (pressure - 0.53f)
        + mountain * (0.35f * lift / (0.8f + Mathf.Abs(lift)) - 0.40f * Step01(150f, 1500f, lee));

    public static void Clouds(float saturation, float storm, float warmth, out Vector4 cloud, out float rain)
    {
        float s = Step01(0.05f, 0.95f, saturation), b = Step01(0.42f, 0.90f, storm) * Mathf.Lerp(0.35f, 1f, warmth);
        cloud = new Vector4(2f * s, Mathf.Lerp(0.55f, 1.35f, Mathf.Clamp01(saturation)), b, Mathf.Lerp(0.55f, 1f, Mathf.Max(s, b)));
        rain = Mathf.Max(Step01(0.60f, 0.92f, saturation), b);
    }

    // A few rows more. True when a new map is ready. now: all of it at once.
    public bool Step(in Input w, SkyWeatherSettings s, Vector2 cameraKm, int rows, bool now)
    {
        float size = Mathf.Max(40f, s.areaKm);
        if (w.model != null) size = Mathf.Min(size, 0.64f * w.model.frame.heightM * 0.001f);
        float cell = size / N;
        if (_row == 0 || now)
        {
            var corner = new Vector2(Mathf.Round(cameraKm.x / cell) * cell - 0.5f * size, Mathf.Round(cameraKm.y / cell) * cell - 0.5f * size);
            // the ground stays while the camera is within two cells of the middle
            bool same = _groundReady && _groundOf == w.model && _groundSize == size && _groundX == w.originX && _groundZ == w.originZ
                && Mathf.Max(Mathf.Abs(corner.x - _groundCorner.x), Mathf.Abs(corner.y - _groundCorner.y)) < 2.5f * cell;
            _row = same ? N : 0;
            if (!same) { _groundReady = false; _groundOf = w.model; _groundCorner = corner; _groundSize = size; _groundX = w.originX; _groundZ = w.originZ; }
        }
        else if (_groundOf != w.model || _groundX != w.originX || _groundZ != w.originZ) { _row = 0; _groundReady = false; return false; }

        for (int n = now ? 2 * N : rows; n > 0 && _row < 2 * N; n--, _row++)
        {
            if (_row < N) GroundRow(w, _row, cell); else AirRow(w, s, _row - N, cell);
            if (_row == N - 1) { Smooth(); _groundReady = true; }
        }
        if (_row < 2 * N) return false;
        _row = 0;
        _back.corner = _groundCorner; _back.size = _groundSize;
        (_front, _back) = (_back, _front);
        float wet = 0f, storm = 0f;
        for (int i = 0; i < N * N; i++) { wet = Mathf.Max(wet, _front.rain[i].x); storm = Mathf.Max(storm, _front.cloud[i].z); }
        Wettest = wet; Stormiest = storm;
        Version++;
        return true;
    }

    void GroundRow(in Input w, int j, float cell)
    {
        for (int i = 0; i < N; i++)
        {
            int c = j * N + i;
            if (w.model == null) { _raw[c] = 0f; _warm[c] = 0f; _land[c] = 1f; continue; }
            var m = w.model; var map = m.map;
            double mx = w.originX + (_groundCorner.x + (i + 0.5) * cell) * 1000.0, mz = w.originZ + (_groundCorner.y + (j + 0.5) * cell) * 1000.0, q = 250.0 * cell;
            _raw[c] = 0.25f * (Mathf.Max(0f, m.MapElevation(mx - q, mz - q)) + Mathf.Max(0f, m.MapElevation(mx + q, mz - q))
                + Mathf.Max(0f, m.MapElevation(mx - q, mz + q)) + Mathf.Max(0f, m.MapElevation(mx + q, mz + q)));
            var uv = m.frame.UV(mx, mz);
            float e = map.Bilinear(map.elevation, uv) - map.seaLevel, land = Mathf.Clamp01(e / 0.01f + 0.5f), h = Mathf.Clamp01(e / 0.25f);
            // the map's temperature without its latitude and mountains: what is left is this place's own warmth
            float own = map.Bilinear(map.temperature, uv) - Mathf.Lerp(1f, 0.2f, Mathf.Pow(Mathf.Abs(m.frame.Latitude(mz)), 1.2f)) + 0.85f * h * h * h;
            _land[c] = land;
            _warm[c] = Mathf.Clamp(own, -0.15f, 0.15f) * land;
        }
    }

    void Smooth()
    {
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                int a = Math.Max(i - 1, 0), b = Math.Min(i + 1, N - 1), s = Math.Max(j - 1, 0) * N, n = Math.Min(j + 1, N - 1) * N, o = j * N;
                _height[o + i] = 0.25f * _raw[o + i] + 0.125f * (_raw[o + a] + _raw[o + b] + _raw[s + i] + _raw[n + i]) + 0.0625f * (_raw[s + a] + _raw[s + b] + _raw[n + a] + _raw[n + b]);
            }
    }
    float Height(float x, float y)
    {
        x = Mathf.Clamp(x, 0f, N - 1.001f); y = Mathf.Clamp(y, 0f, N - 1.001f);
        int i = (int)x, j = (int)y, c = j * N + i; x -= i; y -= j;
        return (_height[c] * (1f - x) + _height[c + 1] * x) * (1f - y) + (_height[c + N] * (1f - x) + _height[c + N + 1] * x) * y;
    }

    void AirRow(in Input w, SkyWeatherSettings s, int j, float cell)
    {
        var st = w.state;
        for (int i = 0; i < N; i++)
        {
            int c = j * N + i;
            float sat, storm, lat = w.latitude;
            if (w.model != null && st != null)
            {
                double mx = w.originX + (_groundCorner.x + (i + 0.5) * cell) * 1000.0, mz = w.originZ + (_groundCorner.y + (j + 0.5) * cell) * 1000.0;
                Vector2 uv = w.model.frame.UV(mx, mz);
                float x = Mathf.Clamp(uv.x * st.w - 0.5f, 0f, st.w - 1.001f), y = Mathf.Clamp(uv.y * st.h - 0.5f, 0f, st.h - 1.001f);
                int k = (int)y * st.w + (int)x; float fx = x - (int)x, fy = y - (int)y;
                float w0 = (1f - fx) * (1f - fy), w1 = fx * (1f - fy), w2 = (1f - fx) * fy, w3 = fx * fy; int k2 = k + st.w;
                Vector2 v = st.wind[k] * w0 + st.wind[k + 1] * w1 + st.wind[k2] * w2 + st.wind[k2 + 1] * w3;
                float pressure = st.pressure[k] * w0 + st.pressure[k + 1] * w1 + st.pressure[k2] * w2 + st.pressure[k2 + 1] * w3;
                storm = st.storm[k] * w0 + st.storm[k + 1] * w1 + st.storm[k2] * w2 + st.storm[k2 + 1] * w3;
                float[] mo = st.moisture;
                float moisture = mo != null ? mo[k] * w0 + mo[k + 1] * w1 + mo[k2] * w2 + mo[k2 + 1] * w3 : w.model.map.Bilinear(w.model.map.vapour, uv);
                float speed = v.magnitude, lift = 0f, lee = 0f;
                if (speed > 0.1f)
                {
                    Vector2 d = v / speed; float reach = 6f / cell;     // 12 km across: the scale at which clouds answer
                    lift = (Height(i + d.x * reach, j + d.y * reach) - Height(i - d.x * reach, j - d.y * reach)) / 12000f * speed;
                    float up = Mathf.Max(Height(i - d.x * 2f * reach, j - d.y * 2f * reach), Height(i - d.x * 3.5f * reach, j - d.y * 3.5f * reach));
                    lee = up - Height(i, j);
                }
                sat = Saturation(moisture, pressure, storm, lift, lee * Step01(1f, 6f, speed), s.mountainEffect);
                lat = w.latitude + 90f * (w.model.frame.Latitude(mz) - w.model.frame.Latitude(w.originZ + (_groundCorner.y + 0.5f * _groundSize) * 1000.0));
            }
            else { sat = s.cloudiness >= 0f ? s.cloudiness : 0.45f; storm = s.storminess; }
            sat += s.moistureBias;
            if (s.overrideStorm >= 0f) { storm = s.overrideStorm; sat = Mathf.Max(sat, 0.60f * storm); }
            if (s.overrideCoverage >= 0f) sat = s.overrideCoverage;
            float temperature = Temperature(_warm[c], lat, _land[c], w.day, w.hour) + s.warmer;
            Clouds(sat, storm, Step01(-2f, 16f, temperature), out Vector4 cloud, out float rain);
            if (s.overrideStorm >= 0f) cloud.z = storm;     // by hand: a tower whatever the season
            float byHand = Mathf.Max(s.overrideRain, s.overrideSnow);
            if (byHand >= 0f)
            {
                rain = byHand;
                if (byHand > 0f)
                {
                    temperature = Mathf.Lerp(-8f, 12f, Mathf.Max(0f, s.overrideRain) / (Mathf.Max(0f, s.overrideRain) + Mathf.Max(0f, s.overrideSnow)));
                    if (s.overrideCoverage < 0f) { sat = Mathf.Max(sat, 0.60f + 0.35f * byHand); Clouds(sat, storm, 1f, out Vector4 wet, out _); wet.z = cloud.z; cloud = wet; }
                }
            }
            cloud.x = Mathf.Min(2f, cloud.x * s.cloudGain.x); cloud.y = Mathf.Min(2f, cloud.y * s.cloudGain.y);
            _back.cloud[c] = cloud;
            _back.rain[c] = new Vector4(rain, temperature, Mathf.Clamp01(sat), Mathf.Clamp01(storm));
        }
    }

    // At a place of the world, km.
    public Point At(Vector2 km)
    {
        Vector4 r = Read(_front.rain, km), c = Read(_front.cloud, km);
        return new Point { rain = r.x, temperature = r.y, saturation = r.z, storm = c.z };
    }
    Vector4 Read(Vector4[] a, Vector2 km)
    {
        if (_front.size <= 0f) return Vector4.zero;
        float x = Mathf.Clamp((km.x - _front.corner.x) / _front.size * N - 0.5f, 0f, N - 1.001f), y = Mathf.Clamp((km.y - _front.corner.y) / _front.size * N - 0.5f, 0f, N - 1.001f);
        int i = (int)x, j = (int)y, c = j * N + i; x -= i; y -= j;
        return (a[c] * (1f - x) + a[c + 1] * x) * (1f - y) + (a[c + N] * (1f - x) + a[c + N + 1] * x) * y;
    }
    // The strongest storm within km of a place, less with the distance.
    public float StormNear(Vector2 at, float km)
    {
        float cell = _front.size / N, most = 0f;
        if (cell <= 0f) return 0f;
        for (int j = 0; j < N; j += 2)
            for (int i = 0; i < N; i += 2)
            {
                float b = _front.cloud[j * N + i].z;
                if (b <= most) continue;
                var d = _front.corner + new Vector2(i + 0.5f, j + 0.5f) * cell - at;
                most = Mathf.Max(most, b * Mathf.Clamp01(2f - 2f * d.magnitude / km));
            }
        return most;
    }
}

// One of the three cloud layers: its kind follows the weather, but only through nothing: it fades out, changes, fades in.
public struct SkyDeck
{
    public const float Hold = 8f;   // s another kind must have been wanted
    public int kind;                // the prototype's CLOUD_TYPE, 1..10
    public float shown;             // 0..1
    public Vector2 wind;            // km/s
    float _wanted; int _next;

    // coverage, density, scale of the prototype's kinds, 1..10 (its presets)
    static readonly Vector3[] s_kinds =
    {
        new(0.30f, 1.1f, 0.85f), new(0.30f, 1.1f, 0.85f), new(0.71f, 1.0f, 0.85f), new(0.95f, 1.4f, 1f), new(0.42f, 0.95f, 0.9f), new(0.32f, 0.6f, 0.95f),
        new(0.68f, 1.4f, 1f), new(0.75f, 0.9f, 1f), new(0.50f, 1.2f, 1f), new(0.86f, 1.0f, 1f), new(0.94f, 1.6f, 1f),
    };
    public float Coverage => s_kinds[kind].x * shown;
    public float Density => s_kinds[kind].y * Mathf.Clamp01(shown * 2f);
    public float Scale => s_kinds[kind].z;

    // Layer 0 low, 1 high, 2 between, or the storm. storm: the strongest one in sight.
    public static int Choose(int layer, in SkyWeatherGrid.Point w, float storm, float speed)
    {
        if (layer == 0) return w.rain > 0.35f ? 10 : w.saturation > 0.62f ? 2 : w.saturation > 0.50f && speed < 6f && w.temperature < 12f ? 3 : 1;
        if (layer == 1) return w.rain > 0.20f || storm > 0.30f ? 9 : w.saturation > 0.45f && w.saturation < 0.60f ? 8 : 5;
        return storm > 0.12f ? 6 : w.saturation > 0.55f ? 7 : 4;
    }

    public void Follow(int want, float dt, float seconds, bool now)
    {
        if (now || kind == 0) { kind = _next = want; shown = 1f; _wanted = 0f; return; }
        if (want != _next) { _next = want; _wanted = 0f; }
        else _wanted += dt;
        bool leave = _next != kind && _wanted > Hold;
        shown = Mathf.MoveTowards(shown, leave ? 0f : 1f, dt / Mathf.Max(0.1f, seconds));
        if (leave && shown <= 0f) kind = _next;
    }
}

// The weather of the sky: what clouds stand where and how they drift (for SkyClouds), rain and snow (SkyPrecip), lightning (SkyLightning). All of it follows from
// WindSystem's world, so the weather the wind maps show is the weather you see.
[UnityEngine.Scripting.Preserve]     // SkySystem finds it by name
public sealed class SkyWeather : ISkyModule
{
    [UnityEngine.Scripting.Preserve]
    public static ISkyModule Create(SkySettings settings)
    {
        ComputeShader compute = null; Shader drops = null;
        if (settings.shaders != null)
            foreach (var o in settings.shaders)
            {
                if (o is ComputeShader c && c.name == "SkyPrecip") compute = c;
                else if (o is Shader s && s.name == "MarchingCubes/SkyPrecip") drops = s;
            }
        return new SkyWeather(compute, drops);
    }

    static SkyWeather s_active;

    // ---- for the rest of the game -------------------------------------------------------------------------------------

    // How hard it rains, snows at a place of the world (m), 0..1. Good within some km of the camera, an estimate from the weather further off.
    public static float RainAt(Vector3 world) => s_active != null ? s_active._precip.At(world, s_active._grid).x : 0f;
    public static float SnowAt(Vector3 world) => s_active != null ? s_active._precip.At(world, s_active._grid).y : 0f;
    // How wet the ground round the camera is, 0..1: half a minute of rain to get wet, four to dry. In shaders: _SkyRain.z, and Shaders/Sky/SkyWet.hlsl for the look.
    public static float Wetness { get; private set; }
    // Soaked (1) or dry (0) at once; from there the weather goes on.
    public static void Soak(float wet) { if (s_active != null) Wetness = Mathf.Clamp01(wet); }
    // Air temperature, deg C.
    public static float TemperatureAt(Vector3 world) => s_active != null && s_active._grid.Version > 0 ? s_active._grid.At(new Vector2(world.x, world.z) * 0.001f).temperature - 0.0065f * (world.y - s_active._seaLevel) : 15f;
    // A strike: where (world, m: the foot of the bolt, or the light in the cloud) and how strong 0..1, in the frame its light comes. Sound is 1 s later per 340 m.
    public static event Action<Vector3, float> Struck;
    // Height of the ground (m) at world x, z where there are no colliders; NaN: not known.
    public static Func<float, float, float> GroundHeight { get => SkyPrecip.groundHeight; set => SkyPrecip.groundHeight = value; }
    // One strike now, whatever the weather.
    public static void TriggerLightning() => s_active?._lightning.Trigger();

    // ---- state --------------------------------------------------------------------------------------------------------

    public SkyWeatherGrid Grid => _grid;
    public SkyLightning Lightning => _lightning;
    public SkyPrecip Precipitation => _precip;
    public SkyDeck Deck(int layer) => _decks[layer];
    public Vector3 Wind(int layer) => new Vector3(_decks[layer].wind.x, 0f, _decks[layer].wind.y) * 1000f;     // m/s
    public Texture2D CloudMap => _cloudMaps[_shown];     // r coverage x, g density x, b storm, a top x
    public Texture2D RainMap { get; private set; }
    public SkyWeatherGrid.Point Here { get; private set; }
    // The way to the nearest storm tower, km east and north.
    public bool NearestStorm(out Vector2 way)
    {
        way = Vector2.zero; float best = float.MaxValue;
        for (int i = 0; i < _towerCount; i++) { Vector2 v = _towers[i].at - new Vector2(_camera.x, _camera.z) * 0.001f; if (v.magnitude < best) { best = v.magnitude; way = v; } }
        return _towerCount > 0;
    }
    public float CpuMs { get; private set; }             // this module's Tick, averaged

    static readonly int kRain = Shader.PropertyToID("_SkyRain"), kWet = Shader.PropertyToID("_SkyWet"), kWetAt = Shader.PropertyToID("_SkyWetAt");
    static readonly Vector2[] s_stormAt = { new(8f, 19f), new(35.3f, -17.7f), new(-45.7f, 74.3f) };     // SkyClouds.Pack: the tower's place in its 80 km tile, per layer
    const float kTile = 80f, kSeen = 110f;
    const float kClockJump = 120f, kCameraJump = 200f;     // s, m in one frame
    const int kRowsPerFrame = 2;

    readonly SkyWeatherGrid _grid = new SkyWeatherGrid();
    readonly SkyPrecip _precip;
    readonly SkyLightning _lightning = new SkyLightning();
    readonly SkyDeck[] _decks = new SkyDeck[3];
    readonly Vector2[] _windWanted = new Vector2[3];
    readonly SkyLightning.Tower[] _towers = new SkyLightning.Tower[9];
    readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();
    bool _first = true, _on, _hadModel;
    int _towerCount;
    readonly Texture2D[] _cloudMaps = new Texture2D[2];
    int _shown;
    Vector3 _camera;
    float _windIn, _speed, _seaLevel, _stormNear, _dim;

    public SkyWeather(ComputeShader compute, Shader drops)
    {
        _precip = new SkyPrecip(compute, drops);
        s_active = this;
        RenderPipelineManager.beginContextRendering += LightOn;
        RenderPipelineManager.endContextRendering += LightOff;
    }

    public void Dispose()
    {
        RenderPipelineManager.beginContextRendering -= LightOn;
        RenderPipelineManager.endContextRendering -= LightOff;
        Off();
        _precip.Dispose();
        CoreUtils.Destroy(_cloudMaps[0]); CoreUtils.Destroy(_cloudMaps[1]); CoreUtils.Destroy(RainMap); _cloudMaps[0] = _cloudMaps[1] = RainMap = null;
        if (s_active == this) { s_active = null; Wetness = 0f; }
    }

    void Off()
    {
        SkyLightning.Clear();
        Clouds.Release();
        Shader.SetGlobalVector(kRain, Vector4.zero); Shader.SetGlobalVector(kWet, Vector4.zero);
        _precip.Off();
        _flash = Vector3.zero; _dim = 0f;
        if (SkySystem.Active != null) SkySystem.Active.Overcast = 0f;
        _on = false; _first = true; _hadModel = false; _towerCount = 0;
        if (s_active == this) Wetness = 0f;
    }

    // ---- frame --------------------------------------------------------------------------------------------------------

    public void Tick(in SkyFrame frame, CommandBuffer cmd)
    {
        SkyFrame f = frame;
        var s = f.settings.weather;
        if (!s.enabled) { if (_on) Off(); return; }
        _watch.Restart();
        _on = true;
        _seaLevel = f.seaLevel;
        // only the world's own clock and long ways count: a lab that turns the sun fast must not start the weather afresh in every frame
        var input = Read(f);
        bool found = input.model != null && !_hadModel;     // the wind's first answer comes some frames after the start: its weather at once, not eased in
        _hadModel = input.model != null;
        bool now = f.jumped = _first || found || Mathf.Abs(f.worldDt) > kClockJump || (f.camera - _camera).sqrMagnitude > kCameraJump * kCameraJump;
        _camera = f.camera;
        var here = new Vector2(f.camera.x, f.camera.z) * 0.001f;
        Clouds.Find();
        // without a wind and without a word in the settings the clouds' own layers stay
        bool drive = input.model != null || s.cloudiness >= 0f || s.storminess > 0f || Mathf.Max(Mathf.Max(s.overrideCoverage, s.overrideStorm), Mathf.Max(s.overrideRain, s.overrideSnow)) >= 0f;

        if (_grid.Step(input, s, here, kRowsPerFrame, now) || RainMap == null) { Upload(); _stormNear = _grid.StormNear(here, 90f); }
        Here = _grid.At(here);

        // drift: the wind at the layers' heights, eased
        _windIn -= f.dt;
        if (_windIn <= 0f || now) { _windIn = 0.25f; ReadWind(f, s); }
        float ease = now ? 1f : 1f - Mathf.Exp(-f.dt / Mathf.Max(0.01f, s.windEase));
        for (int k = 0; k < 3; k++)
        {
            _decks[k].wind = Vector2.Lerp(_decks[k].wind, _windWanted[k], ease);
            _decks[k].Follow(SkyDeck.Choose(k, Here, _stormNear, _speed), f.dt, s.changeSeconds, now);
        }
        Clouds.Send(this, drive, f.latitude);
        float cover = drive && Clouds.On ? s.overcastDims * SkyCelestial.Smooth(0.60f, 0.95f, Here.saturation) : 0f;
        _dim = now ? cover : Mathf.Lerp(_dim, cover, 1f - Mathf.Exp(-f.dt / 4f));
        if (SkySystem.Active != null) SkySystem.Active.Overcast = _dim;

        int towers = _towerCount = FindTowers(f, here);
        var cam = Camera.main;
        float pixel = cam != null ? 1.04f * Mathf.Tan(0.5f * cam.fieldOfView * Mathf.Deg2Rad) / Mathf.Max(1, cam.pixelHeight) : 0.0006f;
        if (_lightning.Tick(f, s, _towers, towers, pixel))
        {
            var k = _lightning.Now;
            Struck?.Invoke(new Vector3(k.at.x * 1000f, f.seaLevel + (k.ground ? 8f : k.coreKm * 1000f), k.at.y * 1000f), k.strength);
        }
        _flash = s.lightScene && !s.reducedFlashes ? _lightning.Ground * f.exposure : Vector3.zero;

        _precip.Tick(f, s, this, cmd, now);
        float degrees = Here.temperature - 6.5f * f.cameraKm, falls = Mathf.Max(_precip.Rain, 0.35f * _precip.Snow * Mathf.Clamp01(0.5f * degrees));     // snow wets where it melts
        Wetness = now ? WetIn(falls) : Wet(Wetness, falls, f.dt, f.worldDt);
        Shader.SetGlobalVector(kRain, new Vector4(_precip.Rain, _precip.Snow, Wetness, degrees));
        // above the height where it freezes nothing is wet; where it rains it does not freeze
        float freezes = f.camera.y + Mathf.Max(degrees / 0.0065f, _precip.Rain > 0.02f ? 150f : -1e5f);
        Shader.SetGlobalVector(kWet, new Vector4(Wetness * s.wetness, s.wetDarkening, s.wetGloss, s.puddles));
        Shader.SetGlobalVector(kWetAt, new Vector4(freezes, Wetness > 0f ? Open(f, s, now) : 1f, 0f, 0f));

        _first = false;
        _watch.Stop();
        CpuMs = Mathf.Lerp(CpuMs, (float)_watch.Elapsed.TotalMilliseconds, 0.02f);
    }

    // How wet rain of this strength makes things in the end, and a frame of getting there or drying. On the world's clock, but a clock that runs very fast or
    // stands still must not flicker or stop it.
    public static float WetIn(float falls) => falls > 0.02f ? Mathf.Clamp01(0.35f + 1.3f * falls) : 0f;
    public static float Wet(float wet, float falls, float dt, float worldDt)
    {
        float t = Mathf.Clamp(worldDt, dt, 8f * dt), end = WetIn(falls);
        return Mathf.MoveTowards(wet, end, t * (wet < end ? Mathf.Clamp01(0.4f + falls) / 30f : 1f / 240f));
    }

    // 0 where the camera has rock over it on all sides, 1 under the sky: shaders that do not know about caves (creatures, plants, props) take it from here.
    float _open = 1f, _openWanted = 1f, _openIn;
    static readonly Vector3[] s_up = { new(0f, 1f, 0f), new(0.7f, 0.7f, 0f), new(-0.7f, 0.7f, 0f), new(0f, 0.7f, 0.7f), new(0f, 0.7f, -0.7f) };
    float Open(in SkyFrame f, SkyWeatherSettings s, bool now)
    {
        _openIn -= f.dt;
        if (now || _openIn <= 0f)
        {
            _openIn = 0.5f;
            int hits = 0;
            foreach (var up in s_up) if (Physics.Raycast(f.camera, up, 300f, s.shelter, QueryTriggerInteraction.Ignore)) hits++;
            _openWanted = Mathf.Clamp01((s_up.Length - hits) * 0.5f);
        }
        return _open = now ? _openWanted : Mathf.MoveTowards(_open, _openWanted, 0.7f * f.dt);
    }

    public void Record(RenderGraph graph, ContextContainer frameData, in SkyFrame f)
    {
        if (_on) _precip.Record(graph, frameData, f);
    }

    static SkyWeatherGrid.Input Read(in SkyFrame f)
    {
        var i = new SkyWeatherGrid.Input { latitude = f.latitude, day = f.dayOfYear, hour = f.hour };
        var w = WindSystem.Active;
        if (w == null || w.Model == null || w.Latest == null || w.Latest.state == null) return i;
        i.model = w.Model; i.state = w.Latest.state; i.originX = w.OriginX; i.originZ = w.OriginZ;
        return i;
    }

    void Upload()
    {
        if (RainMap == null)
        {
            _cloudMaps[0] = NewMap("Sky weather, clouds"); _cloudMaps[1] = NewMap("Sky weather, clouds"); RainMap = NewMap("Sky weather, rain");
        }
        _shown ^= 1;    // SkyClouds still reads the other one, with its own area
        CloudMap.SetPixelData(_grid.Cloud, 0); CloudMap.Apply(false);
        RainMap.SetPixelData(_grid.Rain, 0); RainMap.Apply(false);
    }
    static Texture2D NewMap(string name) => new Texture2D(SkyWeatherGrid.N, SkyWeatherGrid.N, TextureFormat.RGBAFloat, false, true)
    {
        name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave,
    };

    void ReadWind(in SkyFrame f, SkyWeatherSettings s)
    {
        var w = WindSystem.Active;
        for (int k = 0; k < 3; k++)
        {
            Vector2 v = s.wind;
            float km = 2f;
            if (_decks[k].kind > 0) { Vector2 h = SkyClouds.DefaultHeights(_decks[k].kind, f.latitude); km = h.x + 0.4f * Mathf.Min(h.y, 4f); }
            if (w != null && w.Sample(f.camera, km * 1000f, out WindSample a)) v = new Vector2(a.velocity.x, a.velocity.z);
            if (k == 0) _speed = v.magnitude;
            _windWanted[k] = Aloft(v, km, f.latitude, s) * (0.001f * s.driftGain);
        }
    }
    // The wind system's own top is about 1 km up; above that the wind grows and turns.
    public static Vector2 Aloft(Vector2 v, float km, float latitude, SkyWeatherSettings s)
    {
        float up = Mathf.Clamp(km - 1f, 0f, 10f), a = -Mathf.Sign(latitude) * s.veerPerKm * up * Mathf.Deg2Rad, c = Mathf.Cos(a), n = Mathf.Sin(a);
        v *= 1f + s.shearPerKm * up;
        return new Vector2(v.x * c - v.y * n, v.x * n + v.y * c);
    }

    // The storm towers that stand within sight: SkyCloudDensity.hlsl puts one in every 80 km tile, the weather's storm map lets it be.
    int FindTowers(in SkyFrame f, Vector2 here)
    {
        int k = 0;
        while (k < 3 && (Clouds.Layer(k).kind != 6 || Clouds.Layer(k).coverage < 0.1f)) k++;
        if (k == 3 || !Clouds.On) return 0;
        SkyCloudLayer l = Clouds.Layer(k);
        Vector2 at = Clouds.Displacement(k) + s_stormAt[k] - here;
        at = here + new Vector2(at.x - kTile * Mathf.Round(at.x / kTile), at.y - kTile * Mathf.Round(at.y / kTile));
        int n = 0;
        for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
            {
                Vector2 p = at + new Vector2(i, j) * kTile;
                if ((p - here).magnitude > kSeen) continue;
                float b = (Clouds.Driven ? Mathf.Clamp01((_grid.At(p).storm - 0.05f) / 0.4f) : 1f) * Mathf.Clamp01(l.coverage * 2f);
                if (b > 0.05f) _towers[n++] = new SkyLightning.Tower { at = p, baseKm = l.baseKm, thickKm = l.thicknessKm, scale = l.scale, strength = b };
            }
        return n;
    }

    // ---- a strike's light on the scene --------------------------------------------------------------------------------

    // In the ambient light, for the one frame: a second directional light would switch every shader to another variant.
    Vector3 _flash;
    SphericalHarmonicsL2 _probe;
    bool _lit;

    void LightOn(ScriptableRenderContext context, System.Collections.Generic.List<Camera> cameras)
    {
        if (_lit || _flash.x + _flash.y + _flash.z < 1e-5f) return;
        _probe = RenderSettings.ambientProbe; _lit = true;
        var p = _probe;
        var c = new Color(_flash.x, _flash.y, _flash.z);
        p.AddAmbientLight(c * 0.35f);
        p.AddDirectionalLight(new Vector3(_lightning.ToFlash.x, Mathf.Max(0.35f, _lightning.ToFlash.y), _lightning.ToFlash.z).normalized, c, 0.65f);
        RenderSettings.ambientProbe = p;
    }
    void LightOff(ScriptableRenderContext context, System.Collections.Generic.List<Camera> cameras)
    {
        if (!_lit) return;
        _lit = false;
        RenderSettings.ambientProbe = _probe;
    }

    // ---- the clouds ---------------------------------------------------------------------------------------------------

    // The only place that knows SkyClouds. Its Tick runs before this one: what is sent here it takes in the next frame.
    internal static class Clouds
    {
        static SkyClouds s_clouds;
        public static bool On => s_clouds != null && s_clouds.Visible;
        public static bool Driven => s_clouds != null && s_clouds.LayersDriven;
        public static SkyCloudLayer Layer(int k) => s_clouds != null ? s_clouds.Layers[k] : default;
        public static Vector2 Displacement(int k) => s_clouds != null ? s_clouds.Displacement(k) : Vector2.zero;

        public static void Find() => s_clouds = SkySystem.Active != null ? SkySystem.Active.Get<SkyClouds>() : null;

        public static void Send(SkyWeather w, bool drive, float latitude)
        {
            if (s_clouds == null) return;
            s_clouds.LayersDriven = drive;
            s_clouds.WeatherInput = drive ? w.CloudMap : null;
            s_clouds.WeatherInputArea = drive ? new Vector4(w._grid.Corner.x, w._grid.Corner.y, w._grid.Size, 1f) : Vector4.zero;
            if (!drive) return;
            for (int k = 0; k < SkyClouds.LayerCount; k++)
            {
                SkyDeck d = w._decks[k];
                Vector2 h = SkyClouds.DefaultHeights(d.kind, latitude);
                s_clouds.Layers[k] = new SkyCloudLayer { kind = d.kind, baseKm = h.x, thicknessKm = h.y, coverage = d.Coverage, density = d.Density, scale = d.Scale, windKmPerS = d.wind };
            }
        }
        public static void Release()
        {
            if (s_clouds == null) return;
            s_clouds.LayersDriven = false; s_clouds.WeatherInput = null; s_clouds.WeatherInputArea = Vector4.zero;
            s_clouds = null;
        }
    }
}
