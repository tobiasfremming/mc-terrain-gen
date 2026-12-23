using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// One layer of clouds as the weather gives it. kind: SkyCloudSettings.Kind. Coverage or density 0: no such layer.
public struct SkyCloudLayer
{
    public int kind;
    public float baseKm, thicknessKm, coverage, density, scale;
    public Vector2 windKmPerS;     // east, north
}

// The clouds of the V10 sky. Tick moves the layers and keeps what the march reads up to date, a little every frame: a map of every layer's columns and a
// volume of optical depth to the light (SkyCloudMap.compute). Record draws them per camera (SkyCloudMarch.compute): a half resolution picture of which a
// quarter of the pixels is marched each frame, the rest carried over with the clouds' own movement.
// Out: _SkyCloudColor (radiance before exposure, the air in front included), _SkyCloudData (transmittance, mean distance km, km the ray could go, 1),
// and all of SkyCloudDensity.hlsl with SkyCloudSunT. Off, or without a layer: no dispatches, no memory, _SkyCloudLight.w = 0 and neutral textures.
[UnityEngine.Scripting.Preserve]     // SkySystem finds it by name
public sealed class SkyClouds : ISkyModule
{
    // One layer per kind of cloud that places can have (CL_LAYERS of SkyCloudDensity.hlsl): 0 nimbostratus, 1 strato, 2 cumulus, 3 altocumulus, 4 altostratus,
    // 5 cumulonimbus, 6 cirrus or cirrocumulus, 7 cirrostratus. From the settings: 0 their low one, 6 the high one, 3 the third.
    public const int LayerCount = 8, StormLayer = 5, Slices = 16;
    const int MapSize = 512, VolumeSize = 512, Block = 128, SliceStep = 4, NoiseSize = 64;
    const int Jobs = VolumeSize / Block * (VolumeSize / Block) * (Slices / SliceStep);     // of one layer's volume
    const int FewestPlaces = 4;
    const int MapEvery = 2;          // frames between two layers' maps
    const int MostHurry = 18;         // urgent jobs in one frame
    const float FarRebuildKm = 20f, UrgentFrames = 12f, TurnPerRefresh = 0.3f * Mathf.Deg2Rad;

    static int Id(string s) => Shader.PropertyToID(s);
    static readonly int kL = Id("_SkyDeckL"), kN = Id("_SkyDeckN"), kMapUV = Id("_SkyDeckUV"), kShape = Id("_SkyCloudShape"), kLife = Id("_SkyCloudLife"), kLifeT = Id("_SkyDeckLifeT"),
        kWeather = Id("_SkyCloudWeather"), kWeatherUV = Id("_SkyCloudWeatherUV"), kFront = Id("_SkyCloudFront"), kInputArea = Id("_SkyCloudInputArea"), kLight = Id("_SkyCloudLight"),
        kOrigin = Id("_SkyCloudOrigin"), kNoise = Id("_SkyCloudNoise"), kWeatherTex = Id("_SkyCloudWeatherTex"), kInput = Id("_SkyCloudInput"), kAir = Id("_SkyCloudAir"), kPlace = Id("_SkyCloudPlace"), kTowers = Id("_SkyTowers"), kTowerCount = Id("_SkyTowerCount"), kMap = Id("_SkyCloudMap"),
        kSunDepth = Id("_SkyCloudSunDepth"), kColorTex = Id("_SkyCloudColor"), kDataTex = Id("_SkyCloudData"), kTransmittance = Id("_SkyTransmittance"),
        kNoiseBuf = Id("_ClNoiseBuf"), kNoiseOut = Id("_ClNoiseOut"), kWeatherOut = Id("_ClWeatherOut"), kMip = Id("_ClMip"),
        kLayerId = Id("_ClLayerId"), kSlice = Id("_ClSlice"), kCorner = Id("_ClCorner"), kMapOut = Id("_ClMapOut"), kSlowOut = Id("_ClSlowOut"), kSlow = Id("_ClSlow"),
        kSunDepthOut = Id("_ClSunDepthOut"), kFillOut = Id("_ClFillOut"), kFar = Id("_ClFar"), kFarOut = Id("_ClFarOut"), kFill = Id("_ClFill"),
        kRight = Id("_ClRight"), kUp = Id("_ClUp"), kForward = Id("_ClForward"), kSize = Id("_ClSize"), kTrace = Id("_ClTrace"), kTile = Id("_ClTile"), kDepthParams = Id("_ClDepthParams"),
        kEye = Id("_ClEye"), kLook = Id("_ClLook"), kDepth = Id("_ClDepth"), kLimitOut = Id("_ClLimitOut"), kLimit = Id("_ClLimit"), kColorOut = Id("_ClColorOut"), kDataOut = Id("_ClDataOut"),
        kColor = Id("_ClColor"), kData = Id("_ClData"), kHistColor = Id("_ClHistColor"), kHistData = Id("_ClHistData"), kPrev = Id("_ClPrevViewProj"), kMove = Id("_ClMove"), kBlend = Id("_ClBlend");

    // ---- for the weather ----------------------------------------------------------------------------------------------

    // From the settings every frame, unless LayersDriven: then they are whatever was last written here.
    public SkyCloudLayer[] Layers { get; } = new SkyCloudLayer[LayerCount];
    public bool LayersDriven { get; set; }
    // Over an area round the camera: r coverage x 0..2, g density x 0..2, b storm 0..1 (cumulonimbus only stands where there is one), a height of the tops x 0..1.
    public Texture WeatherInput { get; set; }
    public Vector4 WeatherInputArea { get; set; }     // world km of its corner (x, z), size km, 1 = on
    // Over the same area: x rain, z cover. With it each layer stands only where its kind belongs (ClPlace); without, every layer everywhere.
    public Texture WeatherAir { get; set; }
    public float SheetCover { get; set; } = 0.62f;    // the cover above which the low clouds close to a sheet
    // Thunder towers, world km, z grown 0..1, w 0..1 its own shape. TowerCount -1: one in every 80 km. TowersOwn 0..1: that rain round a tower is the tower's own, eased.
    public Vector4[] Towers { get; } = new Vector4[SkyTowers.Most];
    public int TowerCount { get; set; } = -1;
    public float TowersOwn { get; set; }
    public float StormHeading { get; set; } = float.NaN;    // the way the anvils point, degrees; NaN: the settings'
    // How far a layer has drifted (km east, north) since the start.
    public Vector2 Displacement(int layer) => new Vector2((float)_moved[layer].x, (float)_moved[layer].y);
    public bool Visible { get; private set; }
    // The weather is another one from this Tick on. Fresh: after a cut, all is made anew at once. Dissolve: the light in some frames as it can, behind the picture there is (Making), which
    // then goes over into the new one within DissolveSeconds.
    public bool Fresh { get; set; }
    public bool Dissolve { get; set; }
    public bool Making { get; private set; }
    // Called when the maps of this frame are on their way: the rain is made from them.
    public Action<CommandBuffer> Made { get; set; }
    const float DissolveSeconds = 1.4f;
    float _dissolve, _share;
    // How much of the new picture a frame brings in while the old one dissolves: at any frame rate within a two-hundredth of the end after so many seconds.
    public static float DissolveShare(float dt, float seconds) => 1f - Mathf.Exp(-dt / (0.18f * seconds));
    int Drawn { get { int n = 0; foreach (bool a in _active) if (a) n++; return n; } }

    // ---- pure parts ---------------------------------------------------------------------------------------------------

    public struct Double2 { public double x, y; public Double2(double x, double y) { this.x = x; this.y = y; } }

    static readonly Vector3[] s_seeds = { new Vector3(15.4f, 2.7f, 7.8f), new Vector3(42.7f, 4.1f, -28.9f), new Vector3(-38.3f, 9.5f, 63.1f) };
    // Which of the settings' three layers (0 low, 1 high, 2 between) a layer has its seed and heading from.
    public static int Home(int layer) => layer < 3 ? 0 : layer < 6 ? 2 : 1;
    static readonly Vector2[] s_heights = { new(1.6f, 3.2f), new(1.25f, 2.1f), new(0.95f, 1.05f), new(0.40f, 0.42f), new(3.8f, 1.0f), new(8.2f, 1.25f), new(0.95f, 10.6f), new(3.1f, 1.8f), new(8.0f, 0.70f), new(7.5f, 1.15f), new(0.80f, 4.4f) };

    // Base and thickness (km) of a kind at a latitude.
    public static Vector2 DefaultHeights(int kind, float latitude)
    {
        Vector2 h = s_heights[Mathf.Clamp(kind, 0, 10)];
        float lat = Mathf.Abs(latitude), polar = SkyCelestial.Smooth(45f, 80f, lat), tropic = 1f - SkyCelestial.Smooth(0f, 35f, lat);
        float mid = 1f + 0.12f * tropic - 0.24f * polar, up = 1f + 0.20f * tropic - 0.36f * polar;
        if (kind == 4 || kind == 7) h *= mid;
        else if (kind == 5 || kind == 8 || kind == 9) h *= up;
        else if (kind == 6) h.y *= up;
        else if (kind == 10) h.y *= mid;
        return h;
    }
    // Clouds of a kind are drawn up to this many km.
    public static float Range(int kind) => kind == 4 || kind == 7 ? 185f : kind == 5 || kind == 8 || kind == 9 ? 285f : kind == 6 ? 230f : kind == 10 ? 165f : 115f;
    static float Feature(int kind, float scale) => scale * (kind == 4 ? 0.58f : kind == 8 ? 0.38f : kind == 5 ? 0.72f : 1f);
    static float Ice(int kind) => kind == 5 || kind == 8 || kind == 9 ? 1f : kind == 6 ? 0.3f : kind == 7 || kind == 10 ? 0.2f : 0f;
    static double Frac(double x) => x - Math.Floor(x);

    // Where the ray (altitude h, direction cosine mu) is between the altitudes low and top, km: first stretch, up to cap. x >= y: nowhere. ClInterval of the shader.
    public static Vector2 Interval(double h, double mu, double low, double top, double cap)
    {
        Double2 outer = Roots(h, mu, top), inner = Roots(h, mu, low), earth = Roots(h, mu, 0.0);
        double a = Math.Max(0.0, outer.x), b = Math.Min(cap, outer.y);
        if (inner.y > inner.x)
        {
            if (inner.x <= a && inner.y > a) a = inner.y;
            else if (inner.x > a) b = Math.Min(b, inner.x);
        }
        if (earth.x >= 0.0 && earth.y > earth.x) b = Math.Min(b, earth.x);
        return b > a ? new Vector2((float)a, (float)b) : Vector2.zero;
    }
    static Double2 Roots(double h, double mu, double target)
    {
        const double R = 6371.0;
        double b = (R + h) * mu, d = b * b + (target - h) * (2.0 * R + target + h);
        if (d < 0.0) return new Double2(1.0, -1.0);
        d = Math.Sqrt(d);
        return new Double2(-b - d, -b + d);
    }

    // The constants of one layer: 4 of _SkyDeckL, 6 of _SkyDeckN, 1 of _SkyDeckUV. camera, moved: km. All that grows is folded here, in double.
    public static void Pack(int k, in SkyCloudLayer l, float heading, float erosion, double lifeScale, Double2 camera, Double2 moved, Vector4[] L, Vector4[] N, Vector4[] uv)
    {
        int kind = Mathf.Clamp(l.kind, 0, 10);
        float s = Mathf.Max(0.15f, l.scale), baseKm = Mathf.Max(0.05f, l.baseKm);
        float a = heading * Mathf.Deg2Rad;
        Vector2 axis = heading == 70f ? new Vector2(0.94f, 0.34f) : new Vector2(Mathf.Sin(a), Mathf.Cos(a));     // the prototype's own rounding
        Vector3 seed = s_seeds[Home(k)];
        double qx = camera.x - moved.x + seed.x, qy = camera.y - moved.y + seed.z;
        double stormX = Wrap(camera.x - moved.x - 8.0 - (seed.x - 15.4) + 40.0, 80.0), stormY = Wrap(camera.y - moved.y - 19.0 - (seed.z - 7.8) + 40.0, 80.0);
        int weather = kind == 6 ? 3 : kind == 5 || kind == 8 || kind == 9 || baseKm >= 5.5f ? 2 : kind == 4 || kind == 7 || baseKm >= 2.8f ? 1 : 0;
        L[k * 4] = new Vector4(baseKm, Mathf.Max(0.1f, l.thicknessKm), Mathf.Clamp01(l.coverage), Mathf.Max(0f, l.density));
        L[k * 4 + 1] = new Vector4(s, Feature(kind, s), Ice(kind), Range(kind));
        L[k * 4 + 2] = new Vector4(axis.x, axis.y, seed.y, kind);
        L[k * 4 + 3] = new Vector4((float)stormX, (float)stormY, erosion, weather);

        // every read: scale along x and y, whether it goes along the layer's axis, offset
        double fx = qx * axis.x + qy * axis.y, fy = -qx * axis.y + qy * axis.x;
        int n = k * 6;
        void Read(double sx, double sy, bool along = false, double cx = 0.0, double cy = 0.0) =>
            N[n++] = new Vector4((float)sx, (float)sy, (float)Frac((along ? fx : qx) * sx + cx), (float)Frac((along ? fy : qy) * sy + cy));
        Read(1.0 / (76.0 * s), 1.0 / (76.0 * s));
        switch (kind)
        {
            case 0:
                Read(1.0 / (16.5 * s), 1.0 / (16.5 * s)); Read(1.0 / (5.4 * s), 1.0 / (5.4 * s), false, 0.27, 0.15); Read(1.0 / (1.52 * s), 1.0 / (1.52 * s), false, 0.37, 0.61);
                break;
            case 6:
                double t = Math.Min(s, 1.75);
                Read(1.0 / (6.2 * t), 1.0 / (6.2 * t), false, 0.17, 0.38); Read(0.88 / (12.0 * t), 0.88 / (12.0 * t));
                Read(1.0 / (3.9 * t), 1.0 / (3.9 * t), false, 0.24, 0.38); Read(1.0 / (1.25 * t), 1.0 / (1.25 * t), false, 0.41, 0.77);
                break;
            case 5: case 9:
                Read(1.0 / (110.0 * s), 1.0 / (45.0 * s), true); Read(1.0 / (22.0 * s), 1.0 / (4.9 * s), true); Read(1.0 / (10.0 * s), 1.0 / (1.9 * s), true, 0.28, 0.17);
                break;
            case 3: case 7: case 10:
                double sp = kind == 3 ? 23.0 : 38.0;
                Read(1.0 / (sp * s), 1.0 / (sp * 0.68 * s), true); Read(1.0 / (9.2 * s), 1.0 / (7.0 * s), true);
                break;
            default:
                double cell = kind == 1 ? 13.0 : kind == 2 ? 12.5 : kind == 4 ? 5.85 : 3.25, u = 1.0 / (cell * s * (kind == 2 ? 1.45 : 1.0)), v = 1.0 / (cell * s);
                Read(u, v, true); Read(u * 2.75, v * 2.75, true, 0.23, 0.38); Read(u * 8.0, v * 8.0, true, 0.17, 0.76);
                break;
        }
        while (n < k * 6 + 5) N[n++] = Vector4.zero;
        Read(1.0 / lifeScale, 1.0 / lifeScale);

        double extent = 2.0 * Range(kind);
        uv[k] = new Vector4((float)(1.0 / extent), (float)Frac((camera.x - moved.x) / extent), (float)Frac((camera.y - moved.y) / extent), 1f);
    }
    static double Wrap(double x, double y) => x - y * Math.Floor(x / y);

    // ---- state --------------------------------------------------------------------------------------------------------

    sealed class View
    {
        public readonly RenderTexture[] rt = new RenderTexture[4];     // color, data, and the same again
        public readonly RTHandle[] handle = new RTHandle[4];
        public readonly Double2[] moved = new Double2[LayerCount];
        public int w, h, frame, lastFrame;
        public bool valid;
        public float rounds;            // of rays since the last cut
        public Matrix4x4 viewProj;      // of directions, km
        public Vector3 at;              // m
        public void Release()
        {
            for (int i = 0; i < 4; i++)
            {
                handle[i]?.Release(); handle[i] = null;
                if (rt[i] != null) { rt[i].Release(); CoreUtils.Destroy(rt[i]); rt[i] = null; }
            }
            valid = false;
        }
    }

    readonly ComputeShader _noiseCs, _mapCs, _marchCs;
    readonly LocalKeyword _reference;
    readonly bool _ok;
    readonly int _kMap, _kReach, _kSunDepth, _kFill, _kFar, _kLimit, _kMarch, _kResolve;
    readonly Dictionary<Camera, View> _views = new();
    readonly List<Camera> _dead = new();
    readonly Double2[] _moved = new Double2[LayerCount];
    readonly Vector4[] _l = new Vector4[LayerCount * 4], _n = new Vector4[LayerCount * 6], _uv = new Vector4[LayerCount], _lifeT = new Vector4[LayerCount], _towers = new Vector4[SkyTowers.Most];
    readonly Vector3[] _made = new Vector3[LayerCount];     // kind, scale, base + thickness the caches of a layer were made for; x < 0: none
    readonly int[] _urgent = new int[LayerCount];           // jobs of a layer's volume that cannot wait
    readonly int[] _next = new int[LayerCount];             // its next job
    readonly bool[] _active = new bool[LayerCount];
    readonly int[] _place = { -1, -1, -1, -1, -1, -1, -1, -1 };     // of a layer in the volume
    int _places;                                            // it has
    RenderTexture _noise, _weather, _map, _slow, _sunDepth, _old, _fill, _far;
    RTHandle _fillHandle, _farHandle;
    Texture2D _clear; Texture2DArray _noMap; Texture3D _noDepth;
    double _weatherMoved;
    Vector3 _light, _camera;
    float _owed;
    int _frame, _turn, _volumeLayer;
    readonly int[] _corner = new int[4];

    [UnityEngine.Scripting.Preserve]
    public SkyClouds(ComputeShader noise, ComputeShader map, ComputeShader march)
    {
        MakeNeutral();
        Neutral();
        if (noise == null || map == null || march == null) return;
        _noiseCs = noise; _mapCs = map;
        _marchCs = UnityEngine.Object.Instantiate(march);      // it gets a keyword
        _marchCs.hideFlags = HideFlags.HideAndDontSave;
        _reference = new LocalKeyword(_marchCs, "SKY_CLOUD_REFERENCE");
        _kMap = map.FindKernel("CSMap"); _kReach = map.FindKernel("CSReach"); _kSunDepth = map.FindKernel("CSSunDepth"); _kFill = map.FindKernel("CSFill"); _kFar = map.FindKernel("CSReachFar");
        _kLimit = march.FindKernel("CSLimit"); _kMarch = march.FindKernel("CSMarch"); _kResolve = march.FindKernel("CSResolve");
        _ok = true;
    }

    // ---- once a frame -------------------------------------------------------------------------------------------------

    public void Tick(in SkyFrame f, CommandBuffer cmd)
    {
        var s = f.settings != null ? f.settings.clouds : null;
        if (!_ok || s == null || !s.enabled || !f.settings.air.enabled) { Off(cmd); return; }
        if (!LayersDriven) FromSettings(s, f.latitude);

        bool any = false;
        float top = 0f;
        for (int k = 0; k < LayerCount; k++)
        {
            ref SkyCloudLayer l = ref Layers[k];
            _moved[k].x += (double)l.windKmPerS.x * f.worldDt; _moved[k].y += (double)l.windKmPerS.y * f.worldDt;
            bool was = _active[k];
            _active[k] = l.coverage > 0f && l.density > 0f;
            any |= _active[k];
            if (_active[k]) top = Mathf.Max(top, l.baseKm + l.thicknessKm);
            if (_active[k] && !was) _made[k].x = -1f;
            if (!_active[k]) _place[k] = -1;
        }
        _weatherMoved += (double)s.weatherSpeed * f.worldDt;
        if (!any) { Off(cmd); return; }
        bool rebuild = Textures(cmd);
        rebuild |= Places(cmd);

        Constants(f, s);
        // the light: the sun as long as it reaches the highest cloud
        Vector3 light = f.toSun.y > -Mathf.Sqrt(top * (2f * 6371f + top)) / (6371f + top) ? f.toSun : f.toMoon;
        float turned = Vector3.Angle(light, _light) * Mathf.Deg2Rad;
        rebuild |= Fresh || !Visible || (f.jumped && turned > 0.06f) || (f.camera - _camera).sqrMagnitude > FarRebuildKm * FarRebuildKm * 1e6f;
        Shader.SetGlobalVector(kLight, new Vector4(light.x, light.y, light.z, 1f));
        Visible = true;
        _camera = f.camera; _light = light;

        cmd.SetGlobalTexture(kNoise, _noise); cmd.SetGlobalTexture(kWeatherTex, _weather); cmd.SetGlobalTexture(kMap, _map); cmd.SetGlobalTexture(kSunDepth, _sunDepth);
        cmd.SetGlobalTexture(kColorTex, Texture2D.blackTexture); cmd.SetGlobalTexture(kDataTex, _clear);
        cmd.SetComputeTextureParam(_mapCs, _kFill, kFillOut, _fill);
        cmd.DispatchCompute(_mapCs, _kFill, 1, 1, 1);
        cmd.SetComputeTextureParam(_mapCs, _kFar, kFarOut, _far);
        cmd.DispatchCompute(_mapCs, _kFar, 1, 1, 1);
        if (Fresh || f.jumped) _dissolve = 0f; else if (Dissolve) _dissolve = DissolveSeconds;
        Caches(cmd, s, rebuild, turned);

        // after a jump there is nothing to dissolve from. As long as the light is not whole the picture stands
        Making = false;
        if (_dissolve > 0f) { foreach (int u in _urgent) Making |= u > 0; if (!Making) _dissolve -= f.dt; }
        _share = _dissolve <= 0f ? 0f : Making ? 1e-4f : DissolveShare(f.dt, DissolveSeconds);
        if (f.jumped || Fresh) foreach (var v in _views.Values) v.valid = false;
        Fresh = Dissolve = false;
        Made?.Invoke(cmd);
        _frame++;
    }

    void FromSettings(SkyCloudSettings s, float latitude)
    {
        Array.Clear(Layers, 0, LayerCount);
        for (int i = 0; i < 3; i++)
        {
            var from = s[i]; int k = i == 0 ? 0 : i == 1 ? 6 : 3;
            float a = from.heading * Mathf.Deg2Rad;
            Vector2 h = from.autoHeight && from.kind != SkyCloudSettings.Kind.Custom ? DefaultHeights((int)from.kind, latitude) : new Vector2(from.baseKm, from.thicknessKm);
            Layers[k] = new SkyCloudLayer
            {
                kind = (int)from.kind, baseKm = h.x, thicknessKm = h.y, coverage = from.coverage, density = from.density, scale = from.scale,
                windKmPerS = new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * from.wind,
            };
        }
    }

    void Constants(in SkyFrame f, SkyCloudSettings s)
    {
        var cam = new Double2(f.camera.x * 0.001, f.camera.z * 0.001);
        double lifeScale = Math.Max(8.0, s.lifeScaleKm);
        for (int k = 0; k < LayerCount; k++)
        {
            Pack(k, Layers[k], k == StormLayer && !float.IsNaN(StormHeading) ? StormHeading : s[Home(k)].heading, s.erosion, lifeScale, cam, _moved[k], _l, _n, _uv);
            int kind = Layers[k].kind;
            double rate = kind == 5 || kind == 8 || kind == 9 ? 1.65 : kind == 3 || kind == 7 || kind == 10 ? 1.45 : kind == 6 ? 1.2 : 1.0;
            _lifeT[k].x = (float)Frac(f.clock / (Math.Max(3.0, s.lifePeriod) * rate));
        }
        for (int k = 0; k < LayerCount; k++) _uv[k].w = _place[k];
        Shader.SetGlobalVectorArray(kL, _l); Shader.SetGlobalVectorArray(kN, _n); Shader.SetGlobalVectorArray(kMapUV, _uv);
        Shader.SetGlobalVector(kShape, new Vector4(s.billow, s.detail, s.turbulence, s.topVariation));
        Shader.SetGlobalVector(kLife, new Vector4(s.lifeAmount, s.lifeGrowth, s.lifeErosion, 0f));
        Shader.SetGlobalVectorArray(kLifeT, _lifeT);
        Shader.SetGlobalVector(kWeather, new Vector4((int)s.weather, s.weatherStrength, s.humidity, s.instability));
        double a = s.weatherHeading * Math.PI / 180.0, ax = Math.Sin(a), ay = Math.Cos(a), size = Math.Max(30.0, s.mapSizeKm);
        Shader.SetGlobalVector(kWeatherUV, new Vector4((float)(1.0 / size), (float)Frac((cam.x - ax * _weatherMoved) / size + 0.17 + Frac(0.173 * s.seed)),
            (float)Frac((cam.y - ay * _weatherMoved) / size + 0.31 + Frac(0.417 * s.seed)), s.frontStrength));
        Shader.SetGlobalVector(kFront, new Vector4((float)ax, (float)ay, (float)(cam.x * ax + cam.y * ay + s.frontDistance - _weatherMoved), s.frontWidth));
        bool input = WeatherInput != null && WeatherInputArea.w > 0.5f && WeatherInputArea.z > 0f;
        Shader.SetGlobalTexture(kInput, input ? WeatherInput : Texture2D.whiteTexture);
        Shader.SetGlobalVector(kInputArea, input ? WeatherInputArea : new Vector4(0f, 0f, 1f, 0f));
        input &= WeatherAir != null;
        Shader.SetGlobalTexture(kAir, input ? WeatherAir : Texture2D.whiteTexture);
        Shader.SetGlobalVector(kPlace, new Vector4(input ? 1f : 0f, SheetCover, _places, 0f));
        for (int i = 0; i < SkyTowers.Most; i++) _towers[i] = i < TowerCount ? new Vector4((float)(Towers[i].x - cam.x), (float)(Towers[i].y - cam.y), Towers[i].z, Towers[i].w) : Vector4.zero;
        Shader.SetGlobalVectorArray(kTowers, _towers);
        Shader.SetGlobalVector(kTowerCount, new Vector4(Mathf.Max(0, TowerCount), input && TowerCount >= 0 ? 1f : 0f, input ? TowersOwn : 0f, 0f));
    }

    // Maps before volumes: a volume is made from the maps.
    void Caches(CommandBuffer cmd, SkyCloudSettings s, bool rebuild, float turned)
    {
        int active = 0;
        bool swapped = !rebuild && turned > 0.06f;      // the moon took over: soon, but not in one frame, nothing is lit by it yet
        for (int k = 0; k < LayerCount; k++)
        {
            if (!_active[k]) continue;
            active++;
            var made = new Vector3(Layers[k].kind, Layers[k].scale, Layers[k].baseKm + 100f * Layers[k].thicknessKm);
            bool fresh = rebuild || Dissolve || _made[k].x != made.x || Mathf.Abs(_made[k].y - made.y) > 1e-3f || Mathf.Abs(_made[k].z - made.z) > 2f;
            if (fresh) { _made[k] = made; Map(cmd, k); }
            if (swapped || fresh && !rebuild) _urgent[k] = Jobs;
        }
        if (rebuild)
        {
            for (int k = 0; k < LayerCount; k++) if (_active[k]) for (int j = 0; j < Jobs; j++) Volume(cmd, k, j);
            Array.Clear(_urgent, 0, LayerCount);
            _owed = 0f;
            return;
        }
        if (_frame % MapEvery == 0)
        {
            do _turn = (_turn + 1) % LayerCount; while (!_active[_turn]);
            Map(cmd, _turn);
        }

        // so many blocks that no part is older than shadowFrames, or than the light needs to turn by a third of a degree
        float frames = Mathf.Clamp(TurnPerRefresh / Mathf.Max(1e-7f, turned), UrgentFrames, Mathf.Max(UrgentFrames, s.shadowFrames));
        int hurry = 0;
        for (int k = 0; k < LayerCount; k++)
        {
            if (!_active[k]) { _urgent[k] = 0; continue; }
            for (int n = Mathf.Min(_urgent[k], Mathf.CeilToInt(Jobs / UrgentFrames)); n > 0 && hurry < MostHurry; n--) { Volume(cmd, k, _next[k]); Step(k); _urgent[k]--; hurry++; }
        }
        if (hurry > 0) return;
        for (_owed += Mathf.Min(active, 4) * Jobs / frames; _owed >= 1f; _owed -= 1f)      // more kinds in sight: each a little less often
        {
            do _volumeLayer = (_volumeLayer + 1) % LayerCount; while (!_active[_volumeLayer]);
            Volume(cmd, _volumeLayer, _next[_volumeLayer]); Step(_volumeLayer);
        }
    }
    void Step(int k) => _next[k] = (_next[k] + 1) % Jobs;

    void Map(CommandBuffer cmd, int k)
    {
        cmd.SetComputeIntParam(_mapCs, kLayerId, k);
        cmd.SetComputeTextureParam(_mapCs, _kMap, kMapOut, _map); cmd.SetComputeTextureParam(_mapCs, _kMap, kSlowOut, _slow);
        cmd.DispatchCompute(_mapCs, _kMap, MapSize / 8, MapSize / 8, 1);
        cmd.SetComputeTextureParam(_mapCs, _kReach, kSlow, _slow); cmd.SetComputeTextureParam(_mapCs, _kReach, kMapOut, _map);
        cmd.DispatchCompute(_mapCs, _kReach, MapSize / 8, MapSize / 8, 1);
    }

    void Volume(CommandBuffer cmd, int k, int job)
    {
        const int across = VolumeSize / Block;
        int part = job / (Slices / SliceStep);
        cmd.SetComputeIntParam(_mapCs, kLayerId, k);
        cmd.SetComputeIntParam(_mapCs, kSlice, job % (Slices / SliceStep) * SliceStep);
        _corner[0] = part % across * Block; _corner[1] = part / across * Block;
        cmd.SetComputeIntParams(_mapCs, kCorner, _corner);
        cmd.SetComputeTextureParam(_mapCs, _kSunDepth, kSunDepthOut, _sunDepth);
        cmd.DispatchCompute(_mapCs, _kSunDepth, Block / 8, Block / 8, 1);
    }

    // ---- textures -----------------------------------------------------------------------------------------------------

    static RenderTexture Make(string name, int w, int h, GraphicsFormat format, TextureDimension dim = TextureDimension.Tex2D, int depth = 1, TextureWrapMode wrap = TextureWrapMode.Repeat)
    {
        if (!SystemInfo.IsFormatSupported(format, GraphicsFormatUsage.LoadStore)) format = GraphicsFormat.R16G16B16A16_SFloat;
        var t = new RenderTexture(new RenderTextureDescriptor(w, h, format, 0) { dimension = dim, volumeDepth = depth, enableRandomWrite = true, msaaSamples = 1, useMipMap = false })
        {
            name = name, filterMode = FilterMode.Bilinear, wrapMode = wrap, hideFlags = HideFlags.HideAndDontSave,
        };
        t.Create();
        return t;
    }

    // True when they were made now: everything in them has to be.
    bool Textures(CommandBuffer cmd)
    {
        if (_noise != null && _noise.IsCreated() && _weather.IsCreated() && _map.IsCreated() && _slow.IsCreated() && _sunDepth != null && _sunDepth.IsCreated() && _fill.IsCreated() && _far.IsCreated()) return false;
        ReleaseTextures();
        _noise = Make("Sky cloud noise", NoiseSize, NoiseSize, GraphicsFormat.A2B10G10R10_UNormPack32, TextureDimension.Tex3D, NoiseSize);
        _weather = Make("Sky cloud weather", 512, 512, GraphicsFormat.R16G16B16A16_UNorm);
        _map = Make("Sky cloud map", MapSize, MapSize, GraphicsFormat.R8G8B8A8_UNorm, TextureDimension.Tex2DArray, LayerCount * 2);
        _slow = Make("Sky cloud map, slow part", MapSize, MapSize, GraphicsFormat.R16G16B16A16_SFloat);
        _fill = Make("Sky cloud fill light", 2, 1, GraphicsFormat.R32G32B32A32_SFloat, wrap: TextureWrapMode.Clamp);
        _fillHandle = RTHandles.Alloc(_fill);
        _far = Make("Sky cloud decks, how far", 128, LayerCount, GraphicsFormat.R32G32_SFloat, wrap: TextureWrapMode.Clamp);
        _farHandle = RTHandles.Alloc(_far);

        int cells = _noiseCs.FindKernel("CSNoise"), copy = _noiseCs.FindKernel("CSNoiseMip"), weather = _noiseCs.FindKernel("CSWeather");
        var buf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, NoiseSize * NoiseSize * NoiseSize, 16);
        _noiseCs.SetBuffer(cells, kNoiseBuf, buf); _noiseCs.Dispatch(cells, NoiseSize / 4, NoiseSize / 4, NoiseSize / 4);
        _noiseCs.SetInt(kMip, 0); _noiseCs.SetBuffer(copy, kNoiseBuf, buf); _noiseCs.SetTexture(copy, kNoiseOut, _noise);
        _noiseCs.Dispatch(copy, NoiseSize / 4, NoiseSize / 4, NoiseSize / 4);
        _noiseCs.SetTexture(weather, kWeatherOut, _weather); _noiseCs.Dispatch(weather, 64, 64, 1);
        buf.Release();
        return true;
    }

    void ReleaseTextures()
    {
        _fillHandle?.Release(); _farHandle?.Release(); _fillHandle = _farHandle = null;
        foreach (var t in new[] { _noise, _weather, _map, _slow, _sunDepth, _old, _fill, _far }) if (t != null) { t.Release(); CoreUtils.Destroy(t); }
        _noise = _weather = _map = _slow = _sunDepth = _old = _fill = _far = null;
        _places = 0; Array.Fill(_place, -1);
    }

    // Every layer that stands has a place in the volume (16 MB each); the others need none. It grows when there are more, and is made small again with the rest.
    bool Places(CommandBuffer cmd)
    {
        if (_old != null) { _old.Release(); CoreUtils.Destroy(_old); _old = null; }     // the copy out of it was a frame ago
        int need = Drawn;
        if (need > _places)
        {
            int more = Mathf.Min(LayerCount, Mathf.Max(FewestPlaces, need + (need & 1)));
            var t = Make("Sky cloud sun depth", VolumeSize, VolumeSize, GraphicsFormat.B10G11R11_UFloatPack32, TextureDimension.Tex3D, Slices * more);
            if (_sunDepth != null)
            {
                for (int z = 0; z < Slices * _places; z++) cmd.CopyTexture(_sunDepth, z, 0, t, z, 0);
                _old = _sunDepth;
            }
            _sunDepth = t; _places = more;
        }
        bool any = false;
        for (int k = 0; k < LayerCount; k++)
        {
            if (!_active[k] || _place[k] >= 0) continue;
            int p = 0;
            while (Array.IndexOf(_place, p) >= 0) p++;
            _place[k] = p; any = true;
        }
        return any && !Visible;
    }

    void MakeNeutral()
    {
        _clear = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true) { name = "Sky without clouds", hideFlags = HideFlags.HideAndDontSave };
        _clear.SetPixel(0, 0, new Color(1f, 0f, 2000f, 1f)); _clear.Apply(false, true);
        _noMap = new Texture2DArray(1, 1, LayerCount * 2, TextureFormat.RGBA32, false, true) { name = "No cloud map", hideFlags = HideFlags.HideAndDontSave };
        for (int i = 0; i < LayerCount * 2; i++) _noMap.SetPixels32(new[] { new Color32(0, 0, 0, 0) }, i);
        _noMap.Apply(false, true);
        _noDepth = new Texture3D(1, 1, 1, TextureFormat.RGBAFloat, false) { name = "No cloud depth", hideFlags = HideFlags.HideAndDontSave };
        _noDepth.SetPixels(new[] { Color.clear }); _noDepth.Apply(false, true);
    }

    // The shaders that read the clouds need every texture bound, clouds or not.
    void Neutral()
    {
        Shader.SetGlobalVector(kLight, Vector4.zero);
        Array.Clear(_l, 0, _l.Length); Array.Clear(_n, 0, _n.Length); Array.Clear(_uv, 0, _uv.Length);
        Shader.SetGlobalVectorArray(kL, _l); Shader.SetGlobalVectorArray(kN, _n); Shader.SetGlobalVectorArray(kMapUV, _uv);
        Shader.SetGlobalTexture(kNoise, _noDepth); Shader.SetGlobalTexture(kSunDepth, _noDepth); Shader.SetGlobalTexture(kMap, _noMap);
        Shader.SetGlobalTexture(kWeatherTex, Texture2D.whiteTexture); Shader.SetGlobalTexture(kInput, Texture2D.whiteTexture); Shader.SetGlobalTexture(kAir, Texture2D.whiteTexture);
        Shader.SetGlobalTexture(kColorTex, Texture2D.blackTexture); Shader.SetGlobalTexture(kDataTex, _clear);
    }

    void Off(CommandBuffer cmd)
    {
        bool had = Visible || _noise != null;
        Visible = false;
        if (had)
        {
            Neutral();
            ReleaseViews(); ReleaseTextures();
        }
        for (int k = 0; k < LayerCount; k++) _active[k] = false;
        // the last camera left its picture here
        cmd.SetGlobalTexture(kColorTex, Texture2D.blackTexture); cmd.SetGlobalTexture(kDataTex, _clear);
    }

    public void Dispose()
    {
        Visible = false;
        ReleaseViews(); ReleaseTextures();
        Shader.SetGlobalVector(kLight, Vector4.zero);
        Shader.SetGlobalTexture(kColorTex, Texture2D.blackTexture); Shader.SetGlobalTexture(kDataTex, Texture2D.whiteTexture);
        CoreUtils.Destroy(_marchCs); CoreUtils.Destroy(_clear); CoreUtils.Destroy(_noMap); CoreUtils.Destroy(_noDepth);
    }

    // ---- per camera ---------------------------------------------------------------------------------------------------

    sealed class PassData
    {
        public ComputeShader cs;
        public int limit, march, resolve, w, h, tw, th;
        public bool reference, hasDepth;
        public TextureHandle depth, limitTex, rayColor, rayData, oldColor, oldData, color, data, fill, far;
        public Vector4 right, up, forward, size, trace, tile, depthParams, eye, look, origin, blend;
        public Matrix4x4 prev;
        public readonly Vector4[] move = new Vector4[LayerCount];
    }

    // Order of the four pixels of a 2 x 2 block, and the jitter of the samples that changes after each round.
    static readonly int[] s_x = { 0, 1, 1, 0 }, s_y = { 0, 1, 0, 1 };
    const float Golden = 0.61803399f, NewShare = 0.10f, Loose = 1.25f, CutMetres = 200f;

    // After a cut what is missing is not smoothness but places no ray has been to: twice in each of the first two frames, and the picture has all its pixels in the second
    // frame, not the fourth. Fewer steps, or a blur, made it worse.
    public void Record(RenderGraph graph, ContextContainer frameData, in SkyFrame f)
    {
        _rounds = -1f; Draw(graph, frameData, f);
        if (_share <= 0f && (_rounds == 0f || _rounds == 0.5f)) Draw(graph, frameData, f);
    }
    float _rounds;
    void Draw(RenderGraph graph, ContextContainer frameData, in SkyFrame f)
    {
        if (!Visible || Shader.GetGlobalTexture(kTransmittance) == null) return;
        var cd = frameData.Get<UniversalCameraData>();
        var res = frameData.Get<UniversalResourceData>();
        Camera cam = cd.camera;
        if (cam == null || cam.orthographic) return;
        var s = f.settings.clouds;
        int fw = cd.cameraTargetDescriptor.width, fh = cd.cameraTargetDescriptor.height;
        int w = s.reference ? fw : (fw + 1) / 2, h = s.reference ? fh : (fh + 1) / 2;
        if (w < 4 || h < 4) return;
        View v = Acquire(cam, w, h);
        _marchCs.SetKeyword(_reference, s.reference);     // here: a compute pass may not touch keywords

        Matrix4x4 p = cam.projectionMatrix, c = cam.cameraToWorldMatrix;     // camera space looks along -z
        Vector3 right = c.GetColumn(0), up = c.GetColumn(1), back = c.GetColumn(2), at = c.GetColumn(3);
        if (s.reference || (at - v.at).sqrMagnitude > CutMetres * CutMetres || Time.frameCount - v.lastFrame > 4) v.valid = false;

        using var b = graph.AddComputePass<PassData>("Sky clouds", out var d);
        int phase = v.frame & 3, write = (v.frame & 1) * 2, read = 2 - write;
        d.cs = _marchCs; d.limit = _kLimit; d.march = _kMarch; d.resolve = _kResolve; d.reference = s.reference;
        d.w = w; d.h = h; d.tw = s.reference ? w : (w + 1) / 2; d.th = s.reference ? h : (h + 1) / 2;
        d.right = right / p.m00; d.up = up / p.m11; d.forward = right * (p.m02 / p.m00) + up * (p.m12 / p.m11) - back;
        d.size = new Vector4(w, h, fw, fh);
        d.trace = s.reference ? new Vector4(1f, 1f, 0f, 0f) : new Vector4(2f, 2f, s_x[phase], s_y[phase]);
        d.tile = new Vector4(0f, 0f, s.reference ? 0f : Mathf.Repeat((v.frame >> 2 & 1023) * Golden, 1f), s.reference ? 100f : (Drawn >= 3 ? s.steps * 4 / 3 : s.steps) / (SkyDust.Hides > 0.98f ? 2 : 1));      // in a dust storm nobody sees them
        d.eye = new Vector4(Mathf.Max(0.002f, (at.y - f.seaLevel) * 0.001f), 0.52f * 2f / (p.m11 * fh), (at - _camera).sqrMagnitude < 1e4f ? 1f : 0f, 0f);
        d.look = new Vector4(s.lightGain, s.silver, s.glow, s.skyLight);
        d.origin = new Vector4((at.x - f.camera.x) * 0.001f, (at.z - f.camera.z) * 0.001f, 0f, 0f);
        d.hasDepth = res.cameraDepthTexture.IsValid();
        d.depthParams = SkyAir.DepthParams(cam.nearClipPlane, cam.farClipPlane, SystemInfo.usesReversedZBuffer);
        d.depthParams.z = d.hasDepth ? 1f : 0f;

        // a place relative to this camera now -> last frame's picture
        Vector3 step = (at - v.at) * 0.001f;
        d.prev = v.viewProj * Matrix4x4.Translate(step);
        // after a cut the plain mean of what there is so far, until that is as slow
        v.rounds = v.valid ? v.rounds + 0.25f : 0f; _rounds = s.reference ? -1f : v.rounds;
        d.blend = new Vector4(Mathf.Max(NewShare, 1f / (1f + Mathf.Ceil(v.rounds))), Loose, v.valid ? 1f : 0f, s.reference ? 0f : _share);
        for (int k = 0; k < LayerCount; k++)
        {
            d.move[k] = new Vector4((float)(_moved[k].x - v.moved[k].x), (float)(_moved[k].y - v.moved[k].y), 0f, 0f);
            v.moved[k] = _moved[k];
        }

        TextureHandle Temp(string name, int x, int y, GraphicsFormat format) => b.CreateTransientTexture(new TextureDesc(x, y)
        {
            name = name, format = format, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
        });
        d.limitTex = Temp("Sky cloud limit", w, h, GraphicsFormat.R32_SFloat);
        if (!d.reference)
        {
            d.rayColor = Temp("Sky cloud rays", d.tw, d.th, GraphicsFormat.R16G16B16A16_SFloat);
            d.rayData = Temp("Sky cloud rays, data", d.tw, d.th, GraphicsFormat.R16G16B16A16_SFloat);
            d.oldColor = graph.ImportTexture(v.handle[read]); d.oldData = graph.ImportTexture(v.handle[read + 1]);
            b.UseTexture(d.oldColor); b.UseTexture(d.oldData);
        }
        d.color = graph.ImportTexture(v.handle[write]); d.data = graph.ImportTexture(v.handle[write + 1]);
        d.fill = graph.ImportTexture(_fillHandle); d.far = graph.ImportTexture(_farHandle);
        // without a depth texture the shader still wants one bound
        d.depth = d.hasDepth ? res.cameraDepthTexture : graph.defaultResources.blackTexture;
        b.UseTexture(d.depth); b.UseTexture(d.fill); b.UseTexture(d.far);
        b.UseTexture(d.color, AccessFlags.Write); b.UseTexture(d.data, AccessFlags.Write);
        b.SetGlobalTextureAfterPass(d.color, kColorTex); b.SetGlobalTextureAfterPass(d.data, kDataTex);
        b.AllowPassCulling(false);
        b.SetRenderFunc(static (PassData q, ComputeGraphContext ctx) => Execute(q, ctx.cmd));

        Matrix4x4 view = cam.worldToCameraMatrix;
        view.SetColumn(3, new Vector4(0f, 0f, 0f, 1f));
        v.viewProj = p * view; v.at = at; v.valid = !s.reference; v.lastFrame = Time.frameCount;
        v.frame++;
    }

    static void Execute(PassData d, ComputeCommandBuffer cmd)
    {
        var cs = d.cs;
        cmd.SetComputeVectorParam(cs, kRight, d.right); cmd.SetComputeVectorParam(cs, kUp, d.up); cmd.SetComputeVectorParam(cs, kForward, d.forward);
        cmd.SetComputeVectorParam(cs, kSize, d.size); cmd.SetComputeVectorParam(cs, kTrace, d.trace); cmd.SetComputeVectorParam(cs, kTile, d.tile);
        cmd.SetComputeVectorParam(cs, kDepthParams, d.depthParams); cmd.SetComputeVectorParam(cs, kEye, d.eye); cmd.SetComputeVectorParam(cs, kLook, d.look);
        cmd.SetComputeVectorParam(cs, kOrigin, d.origin); cmd.SetComputeVectorParam(cs, kBlend, d.blend);
        cmd.SetComputeMatrixParam(cs, kPrev, d.prev); cmd.SetComputeVectorArrayParam(cs, kMove, d.move);

        cmd.SetComputeTextureParam(cs, d.limit, kDepth, d.depth); cmd.SetComputeTextureParam(cs, d.limit, kLimitOut, d.limitTex);
        cmd.DispatchCompute(cs, d.limit, (d.w + 7) / 8, (d.h + 7) / 8, 1);

        cmd.SetComputeTextureParam(cs, d.march, kLimit, d.limitTex); cmd.SetComputeTextureParam(cs, d.march, kFill, d.fill); cmd.SetComputeTextureParam(cs, d.march, kFar, d.far);
        cmd.SetComputeTextureParam(cs, d.march, kColorOut, d.reference ? d.color : d.rayColor); cmd.SetComputeTextureParam(cs, d.march, kDataOut, d.reference ? d.data : d.rayData);
        if (d.reference)
        {
            // in small pieces: one dispatch of all of it could run into Windows' time limit
            for (int y = 0; y < d.h; y += 64)
                for (int x = 0; x < d.w; x += 64)
                {
                    cmd.SetComputeVectorParam(cs, kTile, new Vector4(x, y, d.tile.z, d.tile.w));
                    cmd.DispatchCompute(cs, d.march, 8, 8, 1);
                }
            return;
        }
        cmd.DispatchCompute(cs, d.march, (d.tw + 7) / 8, (d.th + 7) / 8, 1);

        cmd.SetComputeTextureParam(cs, d.resolve, kColor, d.rayColor); cmd.SetComputeTextureParam(cs, d.resolve, kData, d.rayData);
        cmd.SetComputeTextureParam(cs, d.resolve, kHistColor, d.oldColor); cmd.SetComputeTextureParam(cs, d.resolve, kHistData, d.oldData);
        cmd.SetComputeTextureParam(cs, d.resolve, kColorOut, d.color); cmd.SetComputeTextureParam(cs, d.resolve, kDataOut, d.data);
        cmd.DispatchCompute(cs, d.resolve, (d.w + 7) / 8, (d.h + 7) / 8, 1);
    }

    View Acquire(Camera cam, int w, int h)
    {
        if (!_views.TryGetValue(cam, out var v))
        {
            _dead.Clear();
            foreach (var c in _views.Keys) if (c == null) _dead.Add(c);
            foreach (var c in _dead) { _views[c].Release(); _views.Remove(c); }
            _views.Add(cam, v = new View());
        }
        bool there = v.w == w && v.h == h;
        for (int i = 0; there && i < 4; i++) there = v.rt[i] != null && v.rt[i].IsCreated();
        if (there) return v;
        v.Release();
        v.w = w; v.h = h;
        for (int i = 0; i < 4; i++)
        {
            v.rt[i] = Make(i % 2 == 0 ? "SkyCloudColor" : "SkyCloudData", w, h, GraphicsFormat.R16G16B16A16_SFloat, wrap: TextureWrapMode.Clamp);
            v.handle[i] = RTHandles.Alloc(v.rt[i]);
        }
        return v;
    }

    void ReleaseViews()
    {
        if (_views.Count == 0) return;
        foreach (var v in _views.Values) v.Release();
        _views.Clear();
    }
}
