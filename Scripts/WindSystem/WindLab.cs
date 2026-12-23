using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// The wind's test scene (Marching Cubes / Labs / Build WindLab): GrassLab's grass standing on World Domain terrain + the game's terrain field,
// blown by the WindSystem, with 4 km of hills around it and trees that keep out of the wind.
//   V  fluid / cheap wind      M  wind map on / off      N  its next view (the first: the wind round you)      [ ]  slower / faster weather      L  move to the place clicked in the Wind Maps window
[DefaultExecutionOrder(-150)]
[RequireComponent(typeof(WindSystem))]
public class WindLab : MonoBehaviour, IWindShapes, IGroundProbe
{
    public GrassLab grassLab;
    [Tooltip("Hills all round the grass.")]
    public Color hillColor = new Color(0.27f, 0.33f, 0.14f);

    [Header("Trees")]
    public PlantPrototypeSet trees;
    [Tooltip("Strongest long-term wind they stand up to, m/s (0: they grow everywhere).")]
    public float treeMaxWind = 12f;
    public float treeWindSoftness = 4f;
    [Tooltip("Metres between tree spots, and how far out they go.")]
    public float treeSpacing = 13f, treeRadius = 700f;

    [Header("In the wind")]
    public WindMode mode = WindMode.Fluid;
    public Color rockColor = new Color(0.36f, 0.35f, 0.32f);
    [Tooltip("Boulders in the grass.")]
    [Range(0, 20)] public int rocks = 6;
    [Tooltip("They live in the grass: walkers near the start, flyers over the field.")]
    public CreatureSpecies[] creatures;
    public Material creatureMaterial;

    const int kMap = 4;   // screen pixels per grid cell
    static readonly WindMapView[] kViews = { WindMapView.Speed, WindMapView.Pressure, WindMapView.Shelter, WindMapView.Turbulence, WindMapView.Updraft, WindMapView.Elevation };

    WindSystem _wind;
    IWindTerrain _terrain;
    double _ox, _oz;
    float _base;
    // the grass field's heights, 1 m apart (GrassLab asks for each many times)
    float[] _near; int _nearN; float _nearHalf;
    GameObject _hills; Mesh _hillMesh; Material _hillMat;
    bool _showMap = true; int _view = -1;   // -1: the wind round the viewer
    RenderTexture _nearMap;
    readonly List<(Mesh mesh, Matrix4x4 at, Vector3 where, float radius)> _rocks = new List<(Mesh, Matrix4x4, Vector3, float)>(); RockStyle _rockStyle; Material _rockMat;
    CreatureWorld _creatureWorld;
    // the map is computed and painted on its own worker, the main thread only uploads it
    WindWorker _mapWorker; WindWorker.Result _mapOf; int _mapView = -1;
    Texture2D _map, _mapBefore, _streakTex; WindWorker.Result _mapShown; WindWorldState _mapState; float _mapAt, _streakAt;
    readonly WindStreaks _streaks = new WindStreaks(450); Color32[] _streakPixels;

    const float kLod1 = 30f, kLod2 = 80f, kNoCard = 130f;   // m from the camera: LOD1, LOD2, then impostor cards (without cards: nothing past kNoCard)
    volatile List<Matrix4x4>[] _placed;   // by variant; written once by the planting thread
    List<Matrix4x4>[] _trees;             // the same, taken over by the main thread
    List<Matrix4x4>[] _draw;              // variant x (LOD1, LOD2, card), sorted again when the camera has moved
    Vector3 _sortedAt; int _plantedVersion;
    volatile string _treeProblem;
    int _treeJob;
    int _treeCount;

    void Awake()
    {
        _wind = GetComponent<WindSystem>();
        _wind.placer = Move;
        GrassLabController.PanelAt += OnPanel;
        if (grassLab == null) grassLab = FindFirstObjectByType<GrassLab>();
        if (_wind.settings == null || !Settle())
        {
            Debug.LogWarning("WindLab: no World Domain map; GrassLab runs with its own hills and wind.", this);
            _wind.placer = null;
            enabled = false;
            return;
        }
        if (grassLab != null) { grassLab.groundOverride = Height; grassLab.showStats = false; }   // its text lies under ours; F1 shows it
        _wind.timeScale = weatherSpeed;
        _wind.SetClock(BreezyDay());
        DynamicGI.UpdateEnvironment();   // the scene has no baked light: without this the shade is black
        BuildHills();
        PlantTrees();
        PlaceRocks();
        PlaceCreatures();
        WindShapes.Add(this);
        SoftStands.Ask += Stands;
        var cam = Camera.main;
        if (cam != null) cam.farClipPlane = Mathf.Max(cam.farClipPlane, 5000f);
    }

    [Tooltip("Weather speed at Play ([ and ] change it). At 1 the wind takes many minutes to turn.")]
    [Min(0f)] public float weatherSpeed = 8f;

    // The moment to start at: startHour of the day, of twelve over the year, whose wind here is nearest a fresh breeze (a calm day shows little).
    double BreezyDay()
    {
        const float wanted = 9f;   // m/s of the world wind; about 5-6 in the grass
        var m = _wind.Model; var state = m.NewState();
        double start = _wind.Clock, best = start; float bestOff = float.MaxValue;
        for (int k = 0; k < 12; k++)
        {
            double t = start + Mathf.Floor(k * m.p.yearDays / 12f) * m.p.DaySeconds;
            m.world.Evaluate(t, state);
            float off = Mathf.Abs(m.Sample(state, _ox, _oz, 2f, false).world.magnitude - wanted);
            if (off < bestOff) { bestOff = off; best = t; }
        }
        return best;
    }

    // Picks the place and builds the combined terrain there.
    bool Settle()
    {
        var map = _wind.Map;
        if (map == null) return false;
        var s = _wind.settings;
        Vector2 at = WindSite.Place(s.position, s.wind, map);
        _ox = at.x; _oz = at.y;
        _terrain = s.detailTerrain != null ? WindSystem.LabTerrain(s.detailTerrain, at, s.detailScale) : null;
        _wind.Place(at, _terrain);
        _base = _wind.Ground(0f, 0f);
        _nearHalf = FieldHalf + 4f; _nearN = Mathf.CeilToInt(2f * _nearHalf) + 1;
        _near = new float[_nearN * _nearN];
        for (int j = 0; j < _nearN; j++)
            for (int i = 0; i < _nearN; i++) _near[j * _nearN + i] = _wind.Ground(i - _nearHalf, j - _nearHalf) - _base;
        return true;
    }

    float FieldHalf => grassLab != null ? grassLab.FieldHalfExtent : 72f;

    // Scene height of the combined terrain; the scene's origin is at 0.
    float Height(float x, float z)
    {
        float fx = x + _nearHalf, fz = z + _nearHalf;
        int i = Mathf.FloorToInt(fx), j = Mathf.FloorToInt(fz);
        if (i < 0 || j < 0 || i >= _nearN - 1 || j >= _nearN - 1) return _wind.Ground(x, z) - _base;
        int c = j * _nearN + i; fx -= i; fz -= j;
        return Mathf.Lerp(Mathf.Lerp(_near[c], _near[c + 1], fx), Mathf.Lerp(_near[c + _nearN], _near[c + _nearN + 1], fx), fz);
    }

    // One mesh, fine next to the grass and coarse far out, with a hole where the grass field is.
    void BuildHills()
    {
        float half = FieldHalf;
        var axis = new List<float>();
        for (float v = -half; v < half - 0.5f; v += 2f) axis.Add(v);
        axis.Add(half);
        for (float v = half, step = 3f; v < 2200f; step = Mathf.Min(step * 1.25f, 32f)) { v += step; axis.Add(v); axis.Insert(0, -v); }
        int n = axis.Count;
        var verts = new Vector3[n * n]; var idx = new List<int>(n * n * 6);
        for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) verts[j * n + i] = new Vector3(axis[i], Height(axis[i], axis[j]), axis[j]);
        for (int j = 0; j < n - 1; j++)
            for (int i = 0; i < n - 1; i++)
            {
                float cx = 0.5f * (axis[i] + axis[i + 1]), cz = 0.5f * (axis[j] + axis[j + 1]);
                if (Mathf.Abs(cx) < half && Mathf.Abs(cz) < half) continue;
                int a = j * n + i;
                idx.Add(a); idx.Add(a + n); idx.Add(a + 1); idx.Add(a + 1); idx.Add(a + n); idx.Add(a + n + 1);
            }
        if (_hills == null)
        {
            _hills = new GameObject("WindLabHills");
            _hills.transform.SetParent(transform, false);
            _hillMesh = new Mesh { name = "WindLabHills", indexFormat = IndexFormat.UInt32 };
            _hills.AddComponent<MeshFilter>().sharedMesh = _hillMesh;
            _hillMat = new Material(Shader.Find("MarchingCubes/Sky Lit") ?? Shader.Find("Universal Render Pipeline/Lit")) { color = hillColor };
            _hillMat.SetFloat("_Smoothness", 0.05f);
            _hillMat.EnableKeyword("_MEADOW");     // the grass ends at the field's edge, under snow no line may show there
            _hills.AddComponent<MeshRenderer>().sharedMaterial = _hillMat;
        }
        _hillMesh.Clear();
        _hillMesh.SetVertices(verts);
        _hillMesh.SetTriangles(idx, 0);
        _hillMesh.RecalculateNormals();
        _hillMesh.RecalculateBounds();
    }

    // Trees where the long-term wind lets them stand, decided on a thread (it bakes the wind there first).
    void PlantTrees()
    {
        _placed = null; _trees = _draw = null; _treeCount = 0; _treeProblem = null; _plantedVersion = _wind.PlacementVersion;
        int job = Interlocked.Increment(ref _treeJob);
        if (trees == null || trees.variants == null || trees.variants.Length == 0) { _treeProblem = "no baked tree prototypes (bake a PlantProfile and set WindLab.trees)"; return; }
        if (trees.barkMaterial == null || !trees.barkMaterial.enableInstancing) { _treeProblem = "the tree set's materials cannot be instanced: bake it again"; return; }
        var model = _wind.Model; double ox = _ox, oz = _oz; float b = _base, radius = treeRadius, spacing = Mathf.Max(4f, treeSpacing), max = treeMaxWind, soft = treeWindSoftness;
        int variants = trees.variants.Length;
        new Thread(() =>
        {
            try
            {
                var o = new List<Matrix4x4>[variants];
                for (int i = 0; i < o.Length; i++) o[i] = new List<Matrix4x4>();
                var rng = new System.Random(7);
                int n = Mathf.CeilToInt(radius / spacing);
                if (max > 0f) model.Prewarm(ox - radius, oz - radius, ox + radius, oz + radius, WindLayer.Local, true);
                for (int j = -n; j <= n; j++)
                    for (int i = -n; i <= n; i++)
                    {
                        float x = (i + (float)rng.NextDouble() * 0.8f) * spacing, z = (j + (float)rng.NextDouble() * 0.8f) * spacing;
                        float roll = (float)rng.NextDouble(), yaw = (float)rng.NextDouble() * 6.2831853f, scale = 0.8f + 0.5f * (float)rng.NextDouble();
                        int variant = rng.Next(variants);
                        float r = Mathf.Sqrt(x * x + z * z);
                        if (r > radius || r < 14f || roll > 0.85f) continue;
                        if (Volatile.Read(ref _treeJob) != job) return;
                        if (model.MapElevation(ox + x, oz + z) < 2f || roll >= 0.85f * model.Suitability(ox + x, oz + z, max, soft)) continue;
                        float y = model.Ground(ox + x, oz + z, 0f);
                        if (Mathf.Abs(model.Ground(ox + x + 2f, oz + z, 0f) - y) > 1.6f || Mathf.Abs(model.Ground(ox + x, oz + z + 2f, 0f) - y) > 1.6f) continue;   // cliffs
                        float c = Mathf.Cos(yaw) * scale, s = Mathf.Sin(yaw) * scale;
                        var m = Matrix4x4.identity;
                        m.m00 = c; m.m02 = s; m.m11 = scale; m.m20 = -s; m.m22 = c;
                        m.m03 = x; m.m13 = y - b - 0.2f; m.m23 = z;
                        o[variant].Add(m);
                    }
                if (Volatile.Read(ref _treeJob) == job) _placed = o;
            }
            catch (System.Exception e) { _treeProblem = e.Message; }
        }) { IsBackground = true, Name = "WindLab trees", Priority = System.Threading.ThreadPriority.BelowNormal }.Start();
    }

    // ---- what stands and moves in the wind ----------------------------------------------------------------------------------

    void PlaceRocks()
    {
        foreach (var r in _rocks) Destroy(r.mesh);
        _rocks.Clear(); _stones.Clear(); var corners = new List<Vector3>();
        if (_rockMat == null)   // Config/Rocks/Rock.mat takes its look from the terrain's biomes: black here
        {
            _rockMat = new Material(Shader.Find("MarchingCubes/Sky Lit") ?? Shader.Find("Universal Render Pipeline/Lit")) { color = rockColor };
            _rockMat.SetFloat("_Smoothness", 0.08f);
        }
        if (_rockStyle == null) _rockStyle = RockStylePresets.Create(RockStylePresets.Names[0]);
        var rng = new System.Random(11); float R() => (float)rng.NextDouble();
        for (int i = 0; i < rocks; i++)
        {
            float a = (i + 0.6f * R()) / Mathf.Max(1, rocks) * 6.2831853f, d = Mathf.Lerp(7f, 26f, R()), radius = Mathf.Lerp(1.2f, 2.4f, R());
            float x = Mathf.Sin(a) * d, z = Mathf.Cos(a) * d - 8f;
            var mesh = RockMeshBuilder.BuildMesh(_rockStyle, (uint)(i + 1), 0, RockSizeClass.Boulder);
            float low = Mathf.Min(Mathf.Min(Height(x - radius, z), Height(x + radius, z)), Mathf.Min(Height(x, z - radius), Height(x, z + radius)));
            var at = new Vector3(x, Mathf.Min(low, Height(x, z)) - (mesh.bounds.min.y + 0.25f * mesh.bounds.size.y) * radius, z);   // a quarter in the ground
            var place = Matrix4x4.TRS(at, Quaternion.Euler(0f, 360f * R(), 0f), Vector3.one * radius);
            _rocks.Add((mesh, place, at, radius));
            mesh.GetVertices(corners); for (int k = 0; k < corners.Count; k++) corners[k] = place.MultiplyPoint3x4(corners[k]);
            SoftStands.Stone(_stones, corners, Height);
        }
    }

    // Behind these the sand of a storm drifts: they are drawn without a collider (Scripts/Snow/SoftStands.cs)
    readonly List<SoftStands.Stand> _stones = new List<SoftStands.Stand>(); float[] _trunk;
    void Stands(List<SoftStands.Stand> to, Vector2 middle, float half)
    {
        bool Near(Vector2 p) => Mathf.Abs(p.x - middle.x) < half && Mathf.Abs(p.y - middle.y) < half;
        foreach (var s in _stones) if (Near(s.at)) to.Add(s);
        foreach (var r in FindObjectsByType<ShrubRenderer>(FindObjectsSortMode.None))
        {
            Vector3 p = r.transform.position; var at = new Vector2(p.x, p.z);
            if (Near(at)) to.Add(new SoftStands.Stand { at = at, foot = p.y, radius = 0.5f, high = 0.45f });
        }
        if (_trees == null) return;
        if (_trunk == null || _trunk.Length != trees.variants.Length) { _trunk = new float[trees.variants.Length]; for (int v = 0; v < _trunk.Length; v++) { float r = SoftStands.Trunk(trees.variants[v].Lod(0)); _trunk[v] = r > 0f ? r : 0.02f * trees.variants[v].bounds.size.y; } }
        for (int v = 0; v < _trees.Length; v++)
            foreach (var m in _trees[v])
            {
                var at = new Vector2(m.m03, m.m23); float r = _trunk[v] * m.m11;
                if (Near(at)) to.Add(new SoftStands.Stand { at = at, foot = Height(at.x, at.y), radius = r, high = SoftStands.TrunkHigh(r, 5f) });
            }
    }

    void PlaceCreatures()
    {
        if (_creatureWorld != null) Destroy(_creatureWorld.gameObject);
        if (creatures == null || creatures.Length == 0 || creatureMaterial == null) return;
        var go = new GameObject("WindLabCreatures");
        _creatureWorld = go.AddComponent<CreatureWorld>();
        _creatureWorld.creatureMaterial = creatureMaterial;
        _creatureWorld.SetGround(this, _ => Vector3.up);
        for (int i = 0; i < creatures.Length; i++)
        {
            if (creatures[i] == null) continue;
            bool flies = creatures[i].Compiled.Runtime.CanFly;
            float reach = flies ? FieldHalf - 14f : 13f; var c = new Vector3(flies ? 0f : -3f, 0f, flies ? 10f : 4f); c.y = Height(c.x, c.z);
            var keep = new Vector3[_rocks.Count]; var keepR = new float[_rocks.Count];
            for (int k = 0; k < keep.Length; k++) { keep[k] = _rocks[k].where; keepR[k] = _rocks[k].radius; }
            var area = new EnclosureArea { center = c, up = Vector3.up, radius = reach + 2f, safeRadius = reach, maxHeight = flies ? 22f : 0f, obstacleCenters = keep, obstacleRadii = keepR, keepOut = 0.8f };
            _creatureWorld.SpawnCreature(creatures[i], c, Quaternion.Euler(0f, 70f * i, 0f), area, 5 + i);
        }
    }

    bool IGroundProbe.Probe(Vector3 near, Vector3 up, float window, out Vector3 point, out Vector3 normal)
    {
        const float e = 0.4f;
        point = new Vector3(near.x, Height(near.x, near.z), near.z);
        normal = new Vector3(Height(near.x - e, near.z) - Height(near.x + e, near.z), 2f * e, Height(near.x, near.z - e) - Height(near.x, near.z + e)).normalized;
        return true;
    }

    void IWindShapes.AddWindShapes(List<WindShape> to, Vector2 centre, float half, WindFluidSettings s)
    {
        foreach (var r in _rocks) to.Add(WindShape.Solid(new Vector2(r.where.x, r.where.z), 0.9f * r.radius));
        if (_trees == null) return;
        for (int v = 0; v < _trees.Length; v++)
        {
            Vector3 e = trees.variants[v].bounds.extents;
            float crown = 0.4f * (e.x + e.z);   // a little inside the longest branches
            foreach (var m in _trees[v])
                if (Mathf.Abs(m.m03 - centre.x) < half + crown && Mathf.Abs(m.m23 - centre.y) < half + crown)
                    to.Add(WindShape.Soft(new Vector2(m.m03, m.m23), crown * m.m11, s.treeDrag));
        }
    }

    void OnDestroy()
    {
        WindShapes.Remove(this);
        SoftStands.Ask -= Stands;
        GrassLabController.PanelAt -= OnPanel;
        if (_nearMap != null) { _nearMap.Release(); Destroy(_nearMap); }
        foreach (var r in _rocks) Destroy(r.mesh);
        if (_rockStyle != null) Destroy(_rockStyle);
        if (_rockMat != null) Destroy(_rockMat);
        Interlocked.Increment(ref _treeJob);
        if (_hillMesh != null) Destroy(_hillMesh);
        if (_hillMat != null) Destroy(_hillMat);
        foreach (var t in new[] { _map, _mapBefore, _streakTex }) if (t != null) Destroy(t);
        _mapWorker?.Dispose(); _mapWorker = null;
        if (_wind != null) _wind.placer = null;
    }

    void Update()
    {
        if (Input.GetKeyDown(KeyCode.M)) _showMap = !_showMap;
        if (Input.GetKeyDown(KeyCode.N)) _view = _view + 1 < kViews.Length ? _view + 1 : -1;
        if (Input.GetKeyDown(KeyCode.V)) mode = mode == WindMode.Fluid ? WindMode.Cheap : WindMode.Fluid;
        if (WindField.Instance != null) { WindField.Instance.mode = mode; WindField.Instance.ground = Height; }
        if (Input.GetKeyDown(KeyCode.LeftBracket)) _wind.timeScale = Mathf.Max(0.25f, _wind.timeScale * 0.5f);
        if (Input.GetKeyDown(KeyCode.RightBracket)) _wind.timeScale = Mathf.Min(64f, _wind.timeScale * 2f);
        if (Input.GetKeyDown(KeyCode.L)) Move();
        if (_wind.Model != null && _wind.PlacementVersion != _plantedVersion) PlantTrees();   // the wind settings changed
        UpdateMap();
        DrawTrees();
        foreach (var r in _rocks) Graphics.RenderMesh(new RenderParams(_rockMat) { shadowCastingMode = ShadowCastingMode.On, receiveShadows = true }, r.mesh, 0, r.at);
    }

    void Move()
    {
        if (!Settle()) return;
        BuildHills();
        PlantTrees();
        PlaceRocks();
        PlaceCreatures();
        if (grassLab != null && grassLab.enabled) { grassLab.enabled = false; grassLab.enabled = true; }   // rebuilds its ground on Height
        if (grassLab != null && grassLab.gustParticles != null) grassLab.gustParticles.Dispose();   // what flies there knows the old ground
    }

    void DrawTrees()
    {
        var cam = Camera.main;
        if (cam == null) return;
        Vector3 eye = cam.transform.position;
        var placed = _placed;
        if (placed != null)
        {
            _placed = null; _trees = placed; _treeCount = 0;
            foreach (var l in placed) _treeCount += l.Count;
            _draw = new List<Matrix4x4>[placed.Length * 3];
            for (int i = 0; i < _draw.Length; i++) _draw[i] = new List<Matrix4x4>();
            _sortedAt = eye + Vector3.up * 1e4f;
        }
        if (_trees == null) return;
        bool cards = trees.HasImpostor && trees.impostorMaterial.enableInstancing;
        if ((eye - _sortedAt).sqrMagnitude > 16f)
        {
            _sortedAt = eye;
            foreach (var l in _draw) l.Clear();
            for (int v = 0; v < _trees.Length; v++)
                foreach (var m in _trees[v])
                {
                    float dx = m.m03 - eye.x, dy = m.m13 - eye.y, dz = m.m23 - eye.z, d2 = dx * dx + dy * dy + dz * dz;
                    if (!cards && d2 > kNoCard * kNoCard) continue;
                    _draw[v * 3 + (d2 < kLod1 * kLod1 ? 0 : d2 < kLod2 * kLod2 || !cards ? 1 : 2)].Add(m);
                }
        }
        float near = 2f * (cards ? kLod2 : kNoCard) + 40f, far = 2f * treeRadius + 40f;
        var nearBounds = new Bounds(_sortedAt, new Vector3(near, near, near));
        var farBounds = new Bounds(Vector3.zero, new Vector3(far, 4000f, far));
        for (int i = 0; i < _draw.Length; i++)
        {
            if (_draw[i].Count == 0) continue;
            var variant = trees.variants[i / 3];
            if (i % 3 == 2) { DrawTrees(variant.impostor, 0, trees.impostorMaterial, _draw[i], farBounds, false); continue; }
            var mesh = variant.Lod(1 + i % 3);
            if (mesh == null) continue;
            DrawTrees(mesh, 0, trees.barkMaterial, _draw[i], nearBounds, true);
            if (mesh.subMeshCount > 1) DrawTrees(mesh, 1, trees.leafMaterial, _draw[i], nearBounds, true);
        }
    }

    static void DrawTrees(Mesh mesh, int sub, Material mat, List<Matrix4x4> at, Bounds bounds, bool shadows)
    {
        if (mesh == null || mat == null || !mat.enableInstancing) return;
        var rp = new RenderParams(mat) { worldBounds = bounds, shadowCastingMode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off, receiveShadows = true };
        for (int k = 0; k < at.Count; k += 1023) Graphics.RenderMeshInstanced(rp, mesh, sub, at, Mathf.Min(1023, at.Count - k), k);
    }

    bool Near => _view < 0 && WindField.Instance != null && WindField.Instance.Fluid != null;

    void UpdateMap()
    {
        if (!_showMap) return;
        if (Near)
        {
            if (_nearMap == null) { _nearMap = new RenderTexture(512, 512, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { enableRandomWrite = true, hideFlags = HideFlags.HideAndDontSave }; _nearMap.Create(); }
            WindField.Instance.Fluid.Draw(_nearMap, WindField.Instance.WindTexture);
            return;
        }
        if (_wind.Latest == null) return;
        _mapWorker ??= new WindWorker();
        try
        {
            if (_mapWorker.TryTake(out var r))
            {
                int w = r.req.nx * kMap, h = r.req.nz * kMap;
                Texture2D New() => new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                bool cut = _mapShown == null || _mapShown.req.paint.view != r.req.paint.view;
                if (_map == null) { _map = New(); _mapBefore = New(); _streakTex = New(); _streakPixels = new Color32[w * h]; }
                (_map, _mapBefore) = (_mapBefore, _map);   // the picture before fades into the new one
                _map.SetPixelData(r.pixels, 0);
                _map.Apply(false);
                _mapAt = cut ? -10f : Time.unscaledTime;
                _mapWorker.Recycle(_mapShown);
                _mapShown = r;
            }
        }
        catch (System.InvalidOperationException e) { Debug.LogException(e, this); _showMap = false; return; }
        if (_mapShown != null && Time.unscaledTime - _streakAt > 0.033f)
        {
            float dt = Mathf.Min(Time.unscaledTime - _streakAt, 0.1f); _streakAt = Time.unscaledTime;
            System.Array.Clear(_streakPixels, 0, _streakPixels.Length);
            _streaks.Draw(_mapShown, kMap, dt, 5f, _streakPixels, Color.white);
            _streakTex.SetPixelData(_streakPixels, 0);
            _streakTex.Apply(false);
        }
        if (!_mapWorker.Idle || _mapOf == _wind.Latest && _mapView == _view) return;
        _mapOf = _wind.Latest; _mapView = _view;
        var q = _mapOf.req;
        q.paint = new WindMapPaint { scale = kMap, view = kViews[Mathf.Max(0, _view)], arrowSpacing = 0, arrowFull = 12f };
        _mapState ??= _wind.Model.NewState();
        if (_mapState.w != _mapOf.state.w || _mapState.h != _mapOf.state.h) _mapState = _mapOf.req.model.NewState();
        _mapState.CopyFrom(_mapOf.state);   // the very wind the grass gets
        q.given = _mapState;
        _mapWorker.Post(q);
    }

    static bool Slider(float x, float y, string name, ref float v, float max, float min = 0f)
    {
        GUI.Label(new Rect(x + 8f, y, 110f, 22f), name);
        float n = GUI.HorizontalSlider(new Rect(x + 120f, y + 6f, 240f, 18f), v, min, max);
        GUI.Label(new Rect(x + 370f, y, 45f, 22f), n.ToString("0.##"));
        if (n == v) return false;
        v = n; return true;
    }

    public bool MapShown { get => _showMap; set => _showMap = value; }
    bool OnPanel(Vector2 p) => _showMap && p.x > Screen.width - 430f;     // the map and its sliders; the box above has nothing to press

    void OnGUI()
    {
        const float pad = 10f;
        var box = new Rect(Screen.width - 420f - pad, pad, 420f, 92f);
        GUI.Box(box, GUIContent.none);
        string text = "Wind is being computed...";
        var cam = Camera.main;
        if (cam != null && _wind.Sample(cam.transform.position, 2f, out var s))
        {
            float from = Mathf.Repeat(Mathf.Atan2(-s.velocity.x, -s.velocity.z) * Mathf.Rad2Deg, 360f);
            string[] names = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
            text = $"{s.Speed:F1} m/s from {names[Mathf.RoundToInt(from / 45f) % 8]}   (region {s.region.magnitude:F1}, world {s.world.magnitude:F1})\n" +
                   $"storm {s.storm:P0}   shelter {s.shelter:P0}   turbulence {s.turbulence:P0}   {(int)_wind.Hour:00}:{(int)(_wind.Hour * 60 % 60):00}  x{_wind.timeScale:0.##}\n" +
                   $"trees {(_treeProblem ?? (_trees == null ? "being placed" : _treeCount.ToString()))}   worker {_wind.LastWindMs:F0} ms, last terrain {_wind.LastGridMs:F0} ms\n" +
                   $"V {(mode == WindMode.Fluid ? "FLUID / cheap" : "fluid / CHEAP")}   M map   N view   [ ] weather speed   L go there   B balls   F1 stats   Esc mouse";
        }
        GUI.Label(new Rect(box.x + 8f, box.y + 6f, box.width - 16f, box.height - 8f), text);
        float size = Mathf.Clamp(Screen.height - box.yMax - 110f, 160f, 420f);   // the sliders fit below
        var r = new Rect(Screen.width - size - pad, box.yMax + 6f, size, size);
        if (_showMap && Near && _nearMap != null)
        {
            GUI.DrawTexture(r, _nearMap);
            var o = WindField.Instance.Origin;
            if (cam != null) GUI.Label(new Rect(r.x + (cam.transform.position.x - o.x) / o.w * size - 5f, r.y + (1f - (cam.transform.position.z - o.y) / o.w) * size - 11f, 20f, 22f), "+");
            GUI.Label(new Rect(r.x + 6f, r.y + 4f, size, 20f), $"The wind round you, {o.w:F0} m, north up   ({WindField.Instance.Fluid.ShapeCount} things in it)");
            // the asset itself, as its inspector would: what you find stays
            var ws = WindField.Instance.settings; var fl = ws.fluid; float y = r.yMax + 6f;
            GUI.Box(new Rect(box.x, y, 420f, 88f), GUIContent.none);
            bool changed = Slider(box.x, y + 5f, "swirls", ref fl.swirl, 3f) | Slider(box.x, y + 31f, "drifting eddies", ref fl.eddies, 30f) | Slider(box.x, y + 57f, "wake, seconds", ref fl.wakeSeconds, 20f, 0.5f);
#if UNITY_EDITOR
            if (changed) UnityEditor.EditorUtility.SetDirty(ws);
#endif
            return;
        }
        if (!_showMap || _map == null || _mapShown == null) return;
        float fade = Mathf.Clamp01((Time.unscaledTime - _mapAt) / Mathf.Max(0.05f, _wind.settings.wind.tickSeconds));
        GUI.DrawTexture(r, fade < 1f ? _mapBefore : _map);
        if (fade < 1f) { GUI.color = new Color(1f, 1f, 1f, fade); GUI.DrawTexture(r, _map); GUI.color = Color.white; }
        GUI.DrawTexture(r, _streakTex);
        if (cam != null)
        {
            var q = _mapShown.req; float ext = (float)(q.cell * q.nx);
            float u = (float)(q.originX + cam.transform.position.x - q.x0) / ext, v = (float)(q.originZ + cam.transform.position.z - q.z0) / ext;
            GUI.Label(new Rect(r.x + u * size - 5f, r.y + (1f - v) * size - 11f, 20f, 22f), "+");
        }
        GUI.Label(new Rect(r.x + 6f, r.y + 4f, size, 20f), _mapShown.req.paint.view + (_mapShown.req.paint.view == WindMapView.Pressure ? " (local lows blue, highs red)" : "") + ", 4 km, north up");
    }
}
