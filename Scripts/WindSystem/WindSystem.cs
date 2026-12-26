using System;
using UnityEngine;

// Runs the layered wind in a scene (WIND_SYSTEM.md): owns the clock, computes a 4 km grid round the target on a worker thread once a second and
// blends between the last two. WindField (grass, shrubs, particles) takes its direction and strength from it; anything else asks Sample.
// Without a WindSystem in the scene everything behaves as before.
[DefaultExecutionOrder(-200)]
[DisallowMultipleComponent]
public class WindSystem : MonoBehaviour
{
    public const int GridSize = 128;
    const float kHeight = 2f;   // m above the ground of the published grid

    public WindSystemSettings settings;
    [Tooltip("The grid is centred here. Empty: the main camera.")]
    public Transform target;
    [Tooltip("Speed of the weather and day clock.")]
    [Min(0f)] public float timeScale = 1f;
    [Tooltip("Hour of the day at Play.")]
    [Range(0f, 24f)] public float startHour = 11f;
    public WindTerms contributions = WindTerms.All;   // not "terms": scenes saved before Eddies existed would switch them off

    public static WindSystem Active { get; private set; }

    public WindModel Model { get; private set; }
    public double Clock => _time.Clock;                    // seconds of world time
    public double OriginX { get; private set; }            // map metres of the scene's origin
    public double OriginZ { get; private set; }
    public int PlacementVersion { get; private set; }      // changes when the long-term wind may have (PlantScatter)
    public bool Ready => _next != null;
    public WindWorker.Result Latest => _next;              // reused after two more updates: read it, do not keep it
    public int TerrainRevision { get; private set; }
    // Someone who builds the scene on the wind's ground (WindLab) places it anew when the map's shape changes; null: PlaceFromSettings.
    public Action placer;
    // The wind before the first grid (m/s, world x / z): the first grid blends in from it. WindField sets its own steady wind here.
    [NonSerialized] public Vector2 before;
    public float LastWindMs { get; private set; }
    public float LastGridMs { get; private set; }

    WindWorker _worker;
    WindWorker.Result _prev, _next, _ready;
    readonly Texture2D[] _tex = new Texture2D[2];
    // of the previous, the next and the ready grid: what the grass gets (ForGrass, then the storm), and the storms on kStormN x kStormN points of it
    Vector4[] _pxPrev = new Vector4[GridSize * GridSize], _pxNext = new Vector4[GridSize * GridSize], _pxReady = new Vector4[GridSize * GridSize];
    const int kStormN = 9;
    StormAt[] _stormPrev = new StormAt[kStormN * kStormN], _stormNext = new StormAt[kStormN * kStormN], _stormReady = new StormAt[kStormN * kStormN];
    readonly StormAt[] _stormRow = new StormAt[kStormN];
    // the weather was set by hand (Turn): the storms shown then, on the points of _turnAt, and how long ago, s. _onNext: the previous texture and storms lie on the next grid
    readonly StormAt[] _stormThen = new StormAt[kStormN * kStormN]; WindWorker.Request _turnAt; float _turned = float.MaxValue; int _turns; bool _onNext;
    WindWorker.Result Behind => _onNext ? _next : _prev;
    int _row; bool _stormy, _hasWay, _calm; Vector2 _way;
    int _nextTex;
    readonly WindTimeline _time = new WindTimeline();
    double _cx = double.NaN, _cz;                          // grid centre, map metres
    WindMapData _map;
    int _version, _mapHash;
    float _refreshAt = -1f;
    (float, float, bool, DensityField, float, int) _shape;        // what the ground under the scene depends on
    IWindTerrain _terrain;
    bool _placed, _failed;

    public Texture PrevTexture => _tex[_nextTex ^ 1];
    public Texture NextTexture => _tex[_nextTex];
    public Vector4 PrevOrigin => SceneOrigin(Behind ?? _next);
    public Vector4 NextOrigin => SceneOrigin(_next);
    public float Blend => _time.Shown;

    Vector4 SceneOrigin(WindWorker.Result r) => new Vector4((float)(r.req.x0 - r.req.originX), (float)(r.req.z0 - r.req.originZ), (float)r.req.cell, (float)(r.req.cell * r.req.nx));

    void OnEnable()
    {
        if (Active == null) Active = this;
        _worker = new WindWorker();
        if (_placed) Rebuild();
    }

    void OnDisable()
    {
        if (Active == this) Active = null;
        _worker?.Dispose(); _worker = null;
        _prev = _next = _ready = null; _onNext = false; _turned = float.MaxValue;
        for (int i = 0; i < 2; i++) if (_tex[i] != null) { Destroy(_tex[i]); _tex[i] = null; }
    }

    void Start()
    {
        if (!_placed && settings != null) PlaceFromSettings();
    }

    // The terrain is the world's own field (the one plants and water read, edits included) when the scene has one, else settings.detailTerrain.
    void PlaceFromSettings()
    {
        var map = Map;
        Vector2 at = map != null ? WindSite.Place(settings.position, settings.wind, map) : Vector2.zero;
        var world = MCChunkManager.Instance;
        DensityField field = world != null ? world.PhysicsField : null; float scale = 1f;
        if (field == null || field is PlanetField || field is ModifiedDensityField m && m.source is PlanetField) { field = settings.detailTerrain; scale = settings.detailScale; }
        Place(at, field != null ? new FieldTerrain(field, at.x, at.y, Vector2.zero, scale) : null);
    }

    (float, float, bool, DensityField, float, int) Shape() =>
        (settings.wind.mapHeightKm, settings.wind.elevationMetresPerUnit, settings.wind.scaleElevationWithMap, settings.detailTerrain, settings.detailScale, _mapHash);

    // The World Domain map (loaded once per settings).
    public WindMapData Map
    {
        get
        {
            if (settings == null || settings.worldDomain == null) return null;
            int hash = WindMapData.HashOf(settings.worldDomain);
            if (_map != null && hash == _mapHash) return _map;
            _map = settings.LoadMap(out string problem);
            _mapHash = hash;
            if (problem != null) Debug.LogWarning("WindSystem: " + problem, this);
            return _map;
        }
    }

    // Puts the scene's origin at map metres, on this terrain. The wind of the old place blows on until the new one is ready, then blends over.
    public void Place(Vector2 mapMetres, IWindTerrain terrain)
    {
        _placed = true;
        OriginX = mapMetres.x; OriginZ = mapMetres.y;
        _terrain = terrain;
        if (Clock == 0.0 && settings != null) _time.Clock = startHour / 24.0 * settings.wind.DaySeconds;
        Rebuild();
    }

    void Rebuild()
    {
        _ready = null;
        _cx = double.NaN;
        PlacementVersion++;
        var map = Map;
        _failed = map == null;
        if (_failed) { Model = null; if (settings != null) _version = settings.version; return; }
        _version = settings.version; _refreshAt = -1f; _shape = Shape();
        Model = new WindModel(map, settings.wind, _terrain);
    }

    // The game terrain changed (digging, a new chunk of map): the wind there is baked again.
    public void InvalidateTerrain(Bounds scene)
    {
        if (Model == null) return;
        Model.InvalidateLocal(OriginX + scene.min.x, OriginZ + scene.min.z, OriginX + scene.max.x, OriginZ + scene.max.z);
        TerrainRevision++;
        PlacementVersion++;
    }

    public void SetClock(double seconds) => _time.Clock = seconds;
    public double Hour => Model == null ? 0.0 : Clock / Model.p.DaySeconds * 24.0 % 24.0;

    void Update()
    {
        if (Active == null) Active = this;
        if (settings == null) return;
        // edits (a dragged slider sends many) are taken over once they rest
        if (settings.version != _version) { _version = settings.version; _refreshAt = UnityEngine.Time.unscaledTime + 0.3f; }
        if (_refreshAt >= 0f && UnityEngine.Time.unscaledTime >= _refreshAt)
        {
            _refreshAt = -1f;
            if (_placed && Map != null && Shape() == _shape) Rebuild(); else (placer ?? PlaceFromSettings)();
        }
        if (_failed || Model == null) return;
        double dt = UnityEngine.Time.deltaTime, tick = Model.p.tickSeconds;
        _time.Clock += dt * timeScale;
        _time.Advance(dt, tick);
        WindStorm.Look(); _turned = Mathf.Min(_turned + (float)dt, 1e6f);
        if (SkyDust.AnyStrength <= 0.01f) _calm = true;      // the storm after it may run another way

        try
        {
            if (_ready == null && _worker.TryTake(out var r))
            {
                LastWindMs = r.windMs; LastGridMs = r.gridMs;
                if (r.req.model == Model) { _ready = r; _row = 0; } else _worker.Recycle(r);
            }
        }
        catch (InvalidOperationException e) { Debug.LogException(e, this); _failed = true; return; }

        // a slider may change the weather every frame: four times a second is enough
        if (_turns != WindStorm.Turns && (_next == null || _turned >= 0.25f)) { _turns = WindStorm.Turns; if (_next != null) Turn(tick); }
        // a few rows a frame, in half the time there is, or what is left of it
        if (_ready != null && _row < GridSize) Prepare(_next == null ? GridSize : Mathf.Max(8, Mathf.CeilToInt((float)(GridSize * dt / Math.Max(0.01, tick * Math.Min(0.5, 1.0 - _time.Blend))))), tick);
        if (_ready != null && _row >= GridSize && _time.CanSwap) Swap();
        if (_ready == null && _worker.Idle) Post(tick);
    }

    // The value shown never jumps: the blend has reached the old next grid, which becomes the start of the new blend.
    void Swap()
    {
        _worker.Recycle(_prev);
        _prev = _next; _next = _ready; _ready = null; _onNext = false;
        _time.Swapped();
        _nextTex ^= 1;
        (_pxPrev, _pxNext, _pxReady) = (_pxNext, _pxReady, _pxPrev); (_stormPrev, _stormNext, _stormReady) = (_stormNext, _stormReady, _stormPrev);
        Upload(_nextTex, _pxNext);
        if (_prev != null) return;
        for (int i = 0; i < _pxPrev.Length; i++) _pxPrev[i] = Before;
        Array.Clear(_stormPrev, 0, _stormPrev.Length);
        Upload(_nextTex ^ 1, _pxPrev);
    }

    // ---- storms (WindStorm.cs): on top of what the grass gets, after all weather is worked out, so nothing of the weather, the snow's drifts or the dust hears of it

    void Prepare(int rows, double tick)
    {
        if (_row == 0) Storms(_ready, _stormReady, _time.Left(tick) + (float)tick);
        int end = Mathf.Min(GridSize, _row + rows);
        for (; _row < end; _row++)
        {
            int at = _row * GridSize;
            for (int i = 0; i < GridSize; i++) _pxReady[at + i] = ForGrass(_ready.samples[at + i]);
            if (_stormy) Amplify(_ready, _stormReady, _pxReady, _row);
        }
    }

    // The weather was set by hand. Two grids are on their way with the old storm in them, two seconds of it: what is shown now becomes the start, the next grid is
    // made again as it will be when it is fully shown, and the ready one too. Some 2 x 16000 pixels, in this one frame.
    void Turn(double tick)
    {
        var was = Behind; var q = _next.req; float b = Blend; bool same = was != null && was.req.SameGrid(q) && was.req.originX == q.originX && was.req.originZ == q.originZ;
        for (int j = 0, c = 0; j < kStormN; j++)
            for (int i = 0; i < kStormN; i++, c++)
            {
                float x = (float)(q.x0 + i * q.cell * q.nx / (kStormN - 1) - q.originX), z = (float)(q.z0 + j * q.cell * q.nz / (kStormN - 1) - q.originZ);
                _stormThen[c] = StormAt.Lerp(was == null ? default : same ? _stormPrev[c] : StormOf(_stormPrev, was.req, x, z), _stormNext[c], b);
            }
        for (int j = 0, c = 0; j < GridSize; j++)
            for (int i = 0; i < GridSize; i++, c++)
            {
                var p = was == null ? Before : same ? _pxPrev[c] : Grid(was, _pxPrev, (float)(q.x0 + (i + 0.5) * q.cell - q.originX), (float)(q.z0 + (j + 0.5) * q.cell - q.originZ));
                _pxReady[c] = Vector4.LerpUnclamped(p, _pxNext[c], b);
            }
        (_pxPrev, _pxReady) = (_pxReady, _pxPrev); Array.Copy(_stormThen, _stormPrev, _stormThen.Length);
        _turnAt = q; _turned = 0f; _onNext = true; _time.Turned(); _row = 0;
        Storms(_next, _stormNext, _time.Left(tick));
        for (int c = 0; c < _pxNext.Length; c++) _pxNext[c] = ForGrass(_next.samples[c]);
        if (_stormy) for (int j = 0; j < GridSize; j++) Amplify(_next, _stormNext, _pxNext, j);
        Upload(_nextTex ^ 1, _pxPrev); Upload(_nextTex, _pxNext);
    }

    // ahead: s until that grid is fully shown
    void Storms(WindWorker.Result r, StormAt[] grid, float ahead)
    {
        float since = _turned + ahead; bool turning = _turned < WindStorm.Seconds;
        var s = WindStorm.Settings; var q = r.req; var map = r.state != null ? r.state.weather : null; _stormy = false;
        float strong = SkyDust.AnyStrength;
        if (strong <= 0.01f || _calm) _hasWay = false;
        _calm = false;
        if (strong > 0.01f && !_hasWay && _next != null)
        {
            // the way the sand or snow runs: the wind aloft when it began, as SkyDust has it
            Vector3 eye = target != null ? target.position : Camera.main != null ? Camera.main.transform.position : transform.position;
            if (Sample(eye, 800f, out var high) && high.Horizontal.sqrMagnitude > 0.25f) { _way = high.Horizontal.normalized; _hasWay = true; }
        }
        for (int j = 0; j < kStormN; j++)
            for (int i = 0; i < kStormN; i++)
            {
                double mx = q.x0 + i * q.cell * q.nx / (kStormN - 1), mz = q.z0 + j * q.cell * q.nz / (kStormN - 1);
                var spot = map != null ? map.At(q.model.frame.UV(mx, mz)) : default; float drop = map != null ? WeatherRules.Lapse * 0.001f * Mathf.Max(0f, q.model.MapElevation(mx, mz)) : 0f;
                var o = WindStorm.Of(map, spot, drop, new Vector3((float)(mx - q.originX), 0f, (float)(mz - q.originZ)), s);
                if (turning) o = WindStorm.Turning(StormOf(_stormThen, _turnAt, (float)(mx - q.originX), (float)(mz - q.originZ)), o, since);
                grid[j * kStormN + i] = o; _stormy |= o.share > 0f;
            }
    }

    void Amplify(WindWorker.Result r, StormAt[] grid, Vector4[] pixels, int row)
    {
        const int block = GridSize / (kStormN - 1); int at = row * GridSize;
        float z = (row + 0.5f) / block; int j = Mathf.Min((int)z, kStormN - 2); z -= j;
        for (int i = 0; i < kStormN; i++) _stormRow[i] = StormAt.Lerp(grid[j * kStormN + i], grid[(j + 1) * kStormN + i], z);
        for (int i = 0; i < GridSize; i++)
        {
            int k = i / block; if (_stormRow[k].share <= 0f && _stormRow[k + 1].share <= 0f) continue;
            var storm = StormAt.Lerp(_stormRow[k], _stormRow[k + 1], (i - k * block + 0.5f) / block); if (storm.share <= 0f) continue;
            ref var p = ref pixels[at + i]; float speed = Mathf.Sqrt(p.x * p.x + p.y * p.y);
            float to = storm.Raise(speed, storm.mean / WindStorm.TextureMean, r.samples[at + i].shelter);
            float x = speed > 0.05f ? p.x / speed : 1f, y = speed > 0.05f ? p.y / speed : 0f;
            if (_hasWay && storm.sand > 0f)
            {
                float w = 0.7f * storm.sand * storm.share; x += (_way.x - x) * w; y += (_way.y - y) * w;
                float l = Mathf.Sqrt(x * x + y * y); if (l > 1e-3f) { x /= l; y /= l; }
            }
            p.x = x * to; p.y = y * to; p.w += (0.6f - p.w) * storm.share;
        }
    }

    static StormAt StormOf(StormAt[] grid, in WindWorker.Request r, float x, float z)
    {
        float fx = Mathf.Clamp((float)((r.originX + x - r.x0) / (r.cell * r.nx)) * (kStormN - 1), 0f, kStormN - 1.001f), fz = Mathf.Clamp((float)((r.originZ + z - r.z0) / (r.cell * r.nz)) * (kStormN - 1), 0f, kStormN - 1.001f);
        int i = (int)fx, c = (int)fz * kStormN + i; fz -= (int)fz; fx -= i;
        return StormAt.Lerp(StormAt.Lerp(grid[c], grid[c + 1], fx), StormAt.Lerp(grid[c + kStormN], grid[c + kStormN + 1], fx), fz);
    }

    // How stormy it is at scene x / z. As the wind has it: a second or two behind the sky.
    public StormAt StormHere(float x, float z)
    {
        if (_next == null) return default;
        var b = StormOf(_stormNext, _next.req, x, z);
        return StormAt.Lerp(Behind == null ? default : StormOf(_stormPrev, Behind.req, x, z), b, Blend);
    }

    // The mean wind near the ground as one feels it, m/s, world x / z: the real wind (Sample, 2 m up), in a storm raised to what the storm blows at. Exactly the real wind
    // without a storm. For what is seen of the wind; what works out weather or drifts keeps to Sample. Zero until the wind is ready. Main thread.
    public Vector2 StormWindAt(Vector3 scene)
    {
        if (!Sample(scene, 2f, out var w)) return Vector2.zero;
        var v = w.Horizontal; var storm = StormHere(scene.x, scene.z); if (storm.share <= 0f) return v;
        float speed = v.magnitude, to = storm.Raise(speed, storm.mean, w.shelter); Vector2 way = speed > 0.05f ? v / speed : _hasWay ? _way : Vector2.right;
        if (_hasWay && storm.sand > 0f) { var d = Vector2.Lerp(way, _way, 0.7f * storm.sand * storm.share); if (d.sqrMagnitude > 1e-4f) way = d.normalized; }
        return way * to;
    }

    // Height of the ground as the scene has it (Ground has the map's land under it).
    public Func<float, float, float> SceneGround => _sceneGround ??= (x, z) => Model != null ? Ground(x, z) - Mathf.Max(0f, Model.MapElevation(OriginX + x, OriginZ + z)) : 0f;
    Func<float, float, float> _sceneGround;

    Vector4 Before => new Vector4(before.x, before.y, 0f, 0.5f);   // turbulence 0.5: WindField's noise as without a WindSystem

    Vector4 ForGrass(in WindSample s)
    {
        float u = Mathf.Sqrt(s.velocity.x * s.velocity.x + s.velocity.z * s.velocity.z), k = WindTimeline.GrassFactor(u, settings.grassSpeed, u < settings.grassSpeed ? settings.grassCalm : settings.grassResponse);
        return new Vector4(s.velocity.x * k, s.velocity.z * k, s.velocity.y, s.turbulence);
    }

    void Upload(int k, Vector4[] pixels)
    {
        if (_tex[k] == null) _tex[k] = new Texture2D(GridSize, GridSize, TextureFormat.RGBAFloat, false, true) { name = "WindBase", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        _tex[k].SetPixelData(pixels, 0);
        _tex[k].Apply(false);
    }

    void Post(double tick)
    {
        Vector3 at = target != null ? target.position : Camera.main != null ? Camera.main.transform.position : transform.position;
        double cell = Model.p.localCell, half = 0.5 * GridSize * cell, mx = OriginX + at.x, mz = OriginZ + at.z;
        if (double.IsNaN(_cx) || Math.Abs(mx - _cx) > half * 0.25 || Math.Abs(mz - _cz) > half * 0.25)
        {
            _cx = Math.Round(mx / cell) * cell; _cz = Math.Round(mz / cell) * cell;
        }
        _worker.Post(new WindWorker.Request
        {
            model = Model, layer = WindLayer.Local, x0 = _cx - half, z0 = _cz - half, cell = cell, nx = GridSize, nz = GridSize,
            time = _time.PostTime(timeScale, tick), height = kHeight, terms = contributions, terrainRevision = TerrainRevision, originX = OriginX, originZ = OriginZ,
        });
    }

    // ---- asking -------------------------------------------------------------------------------------------------------

    // xy horizontal wind (m/s, world x / z), z up, w turbulence, 2 m above the ground: what the grass gets (squeezed: grassResponse; Sample() is the real wind). Clamped to the grid.
    public Vector4 BaseAt(float x, float z)
    {
        if (_next == null) return Vector4.zero;
        Vector4 b = Grid(_next, _pxNext, x, z);
        return Vector4.LerpUnclamped(Behind == null ? Before : Grid(Behind, _pxPrev, x, z), b, Blend);
    }

    static Vector4 Grid(WindWorker.Result r, Vector4[] pixels, float x, float z)
    {
        float fx = Mathf.Clamp((float)((r.req.originX + x - r.req.x0) / r.req.cell) - 0.5f, 0f, r.req.nx - 1.001f);
        float fz = Mathf.Clamp((float)((r.req.originZ + z - r.req.z0) / r.req.cell) - 0.5f, 0f, r.req.nz - 1.001f);
        int i = (int)fx, j = (int)fz, c = j * r.req.nx + i; float tx = fx - i, tz = fz - j;
        return Vector4.LerpUnclamped(Vector4.LerpUnclamped(pixels[c], pixels[c + 1], tx), Vector4.LerpUnclamped(pixels[c + r.req.nx], pixels[c + r.req.nx + 1], tx), tz);
    }

    // Everything about the wind at a scene position, any height above the ground (clouds, gliders, weather). Main thread, never blocks: where the
    // terrain's part is not baked yet the layer above answers.
    public bool Sample(Vector3 scene, float heightAboveGround, out WindSample s)
    {
        s = default;
        if (_next == null) return false;
        s = _next.req.model.Sample(_next.state, _next.req.originX + scene.x, _next.req.originZ + scene.z, heightAboveGround, false, contributions);
        return true;
    }

    // The weather at a scene position: the world's own, whatever a sky was set to by hand (SkyWeather knows that). Main thread, never blocks.
    public bool WeatherAt(Vector3 scene, out WeatherPoint p)
    {
        p = default;
        if (_next == null || _next.state.weather == null) return false;
        var q = _next.req; double mx = q.originX + scene.x, mz = q.originZ + scene.z; var uv = q.model.frame.UV(mx, mz);
        p = WeatherRules.Point(_next.state.weather, uv, q.model.MapElevation(mx, mz), q.model.frame.Latitude(mz), _next.state.Wind(uv).magnitude);
        return true;
    }

    // The hours ahead at a scene position, one entry every two hours of the day, nearest first (WeatherPoint.time). It is what will happen, seen
    // coarsely (9 km). How many of 'into' are known: at the start and after a jump of the clock it fills up over some minutes, a day at most.
    public int Forecast(Vector3 scene, WeatherPoint[] into) =>
        _next == null || _next.forecast == null ? 0 : _next.forecast.Read(_next.req.originX + scene.x, _next.req.originZ + scene.z, Clock, into);

    // Height of the combined terrain (World Domain + game terrain) above sea level, m.
    public float Ground(float x, float z) => Model != null ? Model.Ground(OriginX + x, OriginZ + z, 0f) : 0f;

    // WindLab's ground: the field shifted so that its gentlest part near 0 lies under the scene. The Wind Maps window shows the same. Main thread.
    public static FieldTerrain LabTerrain(DensityField f, Vector2 at, float scale)
    {
        string json = JsonUtility.ToJson(f);
        if (s_gentleOf != f || s_gentleJson != json || s_gentleScale != scale)
        {
            var raw = new FieldTerrain(f, 0.0, 0.0, Vector2.zero, scale);
            s_gentle = WindSite.GentleOffset((x, z) => raw.Height(x, z, 0f), 72f, 0.3f);   // 72 m: half of GrassLab's field
            s_gentleOf = f; s_gentleJson = json; s_gentleScale = scale;
        }
        return new FieldTerrain(f, at.x, at.y, s_gentle, scale);
    }
    static DensityField s_gentleOf; static string s_gentleJson; static float s_gentleScale; static Vector2 s_gentle;

    // The game's terrain field under the map, sampled in scene metres (floats stay fine near the scene's origin). offset: which part of the field.
    public sealed class FieldTerrain : IWindTerrain
    {
        readonly DensityField field; readonly HeightDensityField height; readonly double ox, oz; readonly float lo, hi, scale;

        public FieldTerrain(DensityField f, double originX, double originZ, Vector2 offset, float heightScale = 1f)
        {
            field = f; scale = heightScale; height = f as HeightDensityField;
            ox = originX - offset.x; oz = originZ - offset.y;
            if (height is null && !f.TryGetHeightBounds(out lo, out hi)) { lo = -500f; hi = 1500f; }
        }

        public float Height(double mx, double mz, float filter) => scale * Raw(mx, mz, filter);

        float Raw(double mx, double mz, float filter)
        {
            float x = (float)(mx - ox), z = (float)(mz - oz);
            if (!(height is null)) return height.HeightAt(x, z, filter);
            // any other field: down from the top as PlantScatter walks (density in open air is about the distance to the ground), then between the
            // last two points where the density says the surface is. To a few decimetres: the wind's cells are 32 m.
            float y = hi, b = hi, reach = Mathf.Max(8f, (hi - lo) / 6f), d, db = -1f;
            while ((d = field.SampleMinusIso(new Vector3(x, y, z), filter)) <= 0f && y > lo) { b = y; db = d; y -= Mathf.Clamp(-0.8f * d, 2f, reach); }
            if (d <= 0f) return lo;
            float a = y;   // a solid, b air
            for (int i = 0; i < 3 && b - a > 0.5f; i++)
            {
                float m = a + (b - a) * Mathf.Clamp(d / Mathf.Max(d - db, 1e-6f), 0.1f, 0.9f), dm = field.SampleMinusIso(new Vector3(x, m, z), filter);
                if (dm > 0f) { a = m; d = dm; } else { b = m; db = dm; }
            }
            return a;
        }
    }
}
