using UnityEngine;
using UnityEngine.Rendering;

// The world scene (Marching Cubes / World Lab): the whole generated world at full size, with SkyLab's sky, weather and snow over it.
// Rings of ground round the camera, each twice as coarse as the one inside it, are worked out on the GPU from the saved world (WorldData) whenever the camera has
// moved a cell on. Shape and colour only: nothing here can be dug yet, and there are no colliders. See WORLD_LAB.md.
//   click the map to go there    F fly / walk    M map    wheel speed    SkyLab's keys: Tab panel, C preset, X clock, , . time
[DefaultExecutionOrder(-210)]   // before WindSystem (-200) places itself
public class WorldLab : MonoBehaviour
{
    [Tooltip("Config/WorldLab/World.bytes")] public TextAsset world;
    public ComputeShader tiles;
    public Shader landShader, seaShader;
    [Tooltip("The valleys finer than the saved world's 75 m, 0..2.")] [Range(0f, 2f)] public float valleys = 1f;
    [Tooltip("Bumps of a few metres.")] [Range(0f, 2f)] public float bumps = 1f;
    [Tooltip("Ice that never melts where the climate is that cold. The rest of the snow is the weather's.")] [Range(0f, 1f)] public float lastingIce = 1f;
    [Tooltip("Where to begin, a share of the map: x east, y north.")] public Vector2 start = new Vector2(0.6f, 0.7f);

    [System.Serializable] public struct Place { public string name; public Vector2 at; [Tooltip("m above the ground")] public float up; }
    public Place[] places = new Place[0];
    [Tooltip("Config/WorldLab/Places.txt: the sights of the saved world. Without it the places above are used.")] public TextAsset sights;

    public static WorldLab Active { get; private set; }
    public WorldData Data { get; private set; }
    public double OriginX { get; private set; }     // map metres of the scene's origin
    public double OriginZ { get; private set; }
    public float BaseY { get; private set; }        // m above the sea at y 0, as SkyLab counts it

    const int kCells = 256, kTexels = 2 * kCells + 3, kRings = 10;
    const float kFar = 20000f;                      // m from the origin at which the scene is moved back to it: beyond, floats get coarse

    Material _land, _sea; Mesh _grid, _sheet;
    RenderTexture _heights, _normals;
    readonly Vector4[] _rings = new Vector4[12];
    readonly bool[] _made = new bool[kRings];
    readonly MaterialPropertyBlock[] _blocks = new MaterialPropertyBlock[kRings];
    int _first, _height, _normal; float _valleys = -1f, _bumps = -1f;
    WindSystem _wind; WindSystemSettings _windAsset, _windCopy; SkyLab _sky; Camera _cam; WorldLabCamera _rig;
    Texture2D _picture; bool _map = true, _latitude; string _problem;

    static readonly int kRing = Shader.PropertyToID("_Ring"), kFirst = Shader.PropertyToID("_FirstRing"), kLast = Shader.PropertyToID("_LastRing"), kRingsId = Shader.PropertyToID("_Rings"),
        kOrigin = Shader.PropertyToID("_WorldOrigin"), kIce = Shader.PropertyToID("_WorldIce"), kSea = Shader.PropertyToID("_SeaAt"), kDetail = Shader.PropertyToID("_WorldDetail"),
        kTile = Shader.PropertyToID("_Tile"), kSlice = Shader.PropertyToID("_Slice"), kOctaves = Shader.PropertyToID("_Octaves"), kSize = Shader.PropertyToID("_Size");

    void OnEnable() { Active = this; GrassLabController.PanelAt += OnPanel; }
    void OnDisable() { if (Active == this) Active = null; GrassLabController.PanelAt -= OnPanel; }

    void Start()
    {
        _cam = Camera.main; _wind = FindFirstObjectByType<WindSystem>(); _sky = FindFirstObjectByType<SkyLab>();
        Data = WorldData.Load(world);
        if (Data == null) _problem = "There is no world file (Assets/TerrainGen/Config/WorldLab/World.bytes): make one with Marching Cubes / World Build.";
        else if (tiles == null || landShader == null || seaShader == null || _cam == null) _problem = "Something is missing in this scene: run Marching Cubes / World Lab again.";
        else if (!SystemInfo.supportsComputeShaders) _problem = "This graphics card cannot run compute shaders.";
        if (_problem != null) { Debug.LogError("WorldLab: " + _problem, this); return; }

        _land = new Material(landShader) { hideFlags = HideFlags.HideAndDontSave }; _sea = new Material(seaShader) { hideFlags = HideFlags.HideAndDontSave };
        _heights = Array(RenderTextureFormat.RGFloat, FilterMode.Point); _normals = Array(RenderTextureFormat.RGHalf, FilterMode.Bilinear);
        _height = tiles.FindKernel("CSHeight"); _normal = tiles.FindKernel("CSNormal");
        var size = new Vector4(Data.width, Data.depth, Data.cell, 0f); var range = new Vector4(Data.low, Data.high, 0f, 0f);
        foreach (var m in new[] { _land, _sea })
        {
            m.SetVector("_WorldSize", size); m.SetVector("_WorldRange", range); m.SetTexture("_WorldHeight", Data.height); m.SetTexture("_WorldA", Data.a); m.SetTexture("_WorldB", Data.b);
        }
        _land.SetTexture("_Heights", _heights); _land.SetTexture("_Normals", _normals);
        tiles.SetVector("_WorldSize", size); tiles.SetVector("_WorldRange", range);
        tiles.SetTexture(_height, "_WorldHeight", Data.height); tiles.SetTexture(_height, "_WorldA", Data.a); tiles.SetTexture(_height, "_WorldB", Data.b); tiles.SetTexture(_height, "_HeightOut", _heights);
        tiles.SetTexture(_normal, "_HeightIn", _heights); tiles.SetTexture(_normal, "_NormalOut", _normals);
        _grid = Grid(kCells, false); _sheet = Grid(96, true);
        for (int i = 0; i < kRings; i++) _blocks[i] = new MaterialPropertyBlock();
        _picture = Data.Picture(400);

        if (_wind != null && _wind.settings != null)
        {
            _windAsset = _wind.settings; _windCopy = Instantiate(_windAsset); _windCopy.name = _windAsset.name + " (this Play)"; _wind.settings = _windCopy;   // Play writes nothing into the asset
            _wind.placer = () => _wind.Place(new Vector2((float)OriginX, (float)OriginZ), null);
        }
        _rig = _cam.GetComponent<WorldLabCamera>(); if (_rig == null) _rig = _cam.gameObject.AddComponent<WorldLabCamera>();
        SkyWeather.GroundHeight = GroundOrSea;
        if (sights != null) { var own = Places(sights.text); if (own.Length > 0) places = own; }
        if (places.Length > 0) Go(places[0].at, places[0].up); else Go(start, 300f);
    }

    // One a line: name;share of the map east;north;m above the ground (World Build writes it)
    static Place[] Places(string text)
    {
        var l = new System.Collections.Generic.List<Place>(); var c = System.Globalization.CultureInfo.InvariantCulture; const System.Globalization.NumberStyles f = System.Globalization.NumberStyles.Float;
        foreach (var line in text.Split('\n')) { var p = line.Trim().Split(';'); if (p.Length == 4 && float.TryParse(p[1], f, c, out float x) && float.TryParse(p[2], f, c, out float z) && float.TryParse(p[3], f, c, out float up)) l.Add(new Place { name = p[0], at = new Vector2(x, z), up = up }); }
        return l.ToArray();
    }

    void OnDestroy()
    {
        if (_wind != null && _windAsset != null) { _wind.settings = _windAsset; _wind.placer = null; }
        if (_windCopy != null) Destroy(_windCopy);
        SkyWeather.GroundHeight = null;
        Data?.Dispose();
        foreach (var o in new Object[] { _land, _sea, _grid, _sheet, _picture }) if (o != null) Destroy(o);
        foreach (var t in new[] { _heights, _normals }) if (t != null) { t.Release(); Destroy(t); }
    }

    static RenderTexture Array(RenderTextureFormat f, FilterMode filter)
    {
        var t = new RenderTexture(kTexels, kTexels, 0, f, RenderTextureReadWrite.Linear) { dimension = TextureDimension.Tex2DArray, volumeDepth = kRings, enableRandomWrite = true, filterMode = filter, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        t.Create(); return t;
    }

    // cells x cells squares; middle: from -1 to 1, else counted from 0
    static Mesh Grid(int cells, bool middle)
    {
        int n = cells + 1; var v = new Vector3[n * n]; var t = new int[6 * cells * cells];
        for (int z = 0, k = 0; z < n; z++) for (int x = 0; x < n; x++) v[k++] = middle ? new Vector3(2f * x / cells - 1f, 0f, 2f * z / cells - 1f) : new Vector3(x, 0f, z);
        for (int z = 0, k = 0; z < cells; z++)
            for (int x = 0; x < cells; x++) { int a = z * n + x; t[k++] = a; t[k++] = a + n; t[k++] = a + 1; t[k++] = a + 1; t[k++] = a + n; t[k++] = a + n + 1; }
        var m = new Mesh { indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave }; m.vertices = v; m.triangles = t; m.UploadMeshData(true); return m;
    }

    // Scene metres. The ground, also under the sea
    public float Ground(float x, float z) => Data != null ? Data.Height(OriginX + x, OriginZ + z) - BaseY : 0f;
    public float GroundOrSea(float x, float z) => Mathf.Max(Ground(x, z), -BaseY);

    // The scene's origin to a place of the map, everything that counts from it with it.
    void MoveOrigin(double mx, double mz)
    {
        OriginX = System.Math.Round(mx); OriginZ = System.Math.Round(mz); BaseY = Data.Base(OriginX, OriginZ).x;
        if (_wind == null || _windCopy == null) return;
        _wind.Place(new Vector2((float)OriginX, (float)OriginZ), null);
        if (_wind.Model != null) BaseY = _wind.Ground(0f, 0f);      // SkyLab sets the sea by it
    }

    public void Go(Vector2 share, float up)
    {
        MoveOrigin(Mathf.Clamp01(share.x) * Data.SizeX, Mathf.Clamp01(share.y) * Data.SizeZ);
        _rig.Put(new Vector3(0f, GroundOrSea(0f, 0f) + up, 0f), up > 20f); _latitude = true;
    }

    void Update()
    {
        if (_problem != null) return;
        if (Input.GetKeyDown(KeyCode.M)) _map = !_map;
        var p = _cam.transform.position;
        if (Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.z)) > kFar)
        {
            float before = BaseY; double x = OriginX, z = OriginZ; MoveOrigin(OriginX + p.x, OriginZ + p.z);
            _cam.transform.position = new Vector3((float)(x + p.x - OriginX), p.y + before - BaseY, (float)(z + p.z - OriginZ));
        }
    }

    // After the camera has moved
    void LateUpdate()
    {
        if (_problem != null) return;
        if (_latitude && _sky != null) { _latitude = false; _sky.latitude = Mathf.Clamp((float)(OriginZ / Data.SizeZ) * 180f - 90f, -89f, 89f); }
        if (valleys != _valleys || bumps != _bumps) { _valleys = Data.valleys = valleys; _bumps = Data.bumps = bumps; System.Array.Clear(_made, 0, kRings); }
        var p = _cam.transform.position; double cx = OriginX + p.x, cz = OriginZ + p.z;
        float up = Mathf.Max(p.y - GroundOrSea(p.x, p.z), 1f), want = Mathf.Log(up / 120f, 2f);      // from high up the finest rings would be smaller than a pixel
        if (want > _first + 1.1f || want < _first - 0.1f) _first = Mathf.Clamp(Mathf.FloorToInt(want), 0, 5);

        tiles.SetVector(kDetail, new Vector4(valleys, bumps, 0f, 0f)); tiles.SetInt(kSize, kTexels); int groups = (kTexels + 7) / 8;
        for (int i = _first; i < kRings; i++)
        {
            double cell = 1 << i, step = 2.0 * cell; var at = new Vector4((float)((System.Math.Round(cx / step) - kCells / 4) * step), (float)((System.Math.Round(cz / step) - kCells / 4) * step), (float)cell, 1f);
            if (_made[i] && _rings[i] == at) continue;
            _rings[i] = at; _made[i] = true;
            tiles.SetVector(kTile, new Vector4(at.x - 0.5f * at.z, at.y - 0.5f * at.z, 0.5f * at.z, 0f)); tiles.SetInt(kSlice, i);
            tiles.SetInt(kOctaves, Mathf.Clamp(1 + Mathf.FloorToInt(Mathf.Log(160f / at.z, 2f)), 0, 7));
            tiles.Dispatch(_height, groups, groups, 1); tiles.Dispatch(_normal, groups, groups, 1);
        }

        var origin = new Vector4((float)OriginX, (float)OriginZ, BaseY, 0f);
        _land.SetVectorArray(kRingsId, _rings); _land.SetVector(kOrigin, origin); _land.SetFloat(kIce, lastingIce); _sea.SetVector(kOrigin, origin);
        var all = new Bounds(p, new Vector3(3e5f, 3e4f, 3e5f));
        for (int i = _first; i < kRings; i++)
        {
            var b = _blocks[i]; b.SetInteger(kRing, i); b.SetInteger(kFirst, _first); b.SetInteger(kLast, kRings - 1);
            var r = new RenderParams(_land) { matProps = b, worldBounds = all, receiveShadows = true, shadowCastingMode = i < _first + 2 ? ShadowCastingMode.On : ShadowCastingMode.Off };
            Graphics.RenderMesh(r, _grid, 0, Matrix4x4.identity);
        }
        _sea.SetVector(kSea, new Vector4(p.x, 0f, p.z, 100000f));
        Graphics.RenderMesh(new RenderParams(_sea) { worldBounds = all, receiveShadows = false, shadowCastingMode = ShadowCastingMode.Off }, _sheet, 0, Matrix4x4.identity);
    }

    // ---- panel --------------------------------------------------------------------------------------------------------

    Rect MapBox { get { float h = _picture != null ? _picture.height : 224f; return new Rect(Screen.width - 420f, 10f, 410f, h + 52f + (places.Length + 3) / 4 * 26f); } }
    bool OnPanel(Vector2 p) => _map && MapBox.Contains(p);

    void OnGUI()
    {
        if (_problem != null) { GUI.Box(new Rect(20f, Screen.height - 60f, 900f, 40f), _problem); return; }
        if (!_map || _picture == null) return;
        var box = MapBox; GUI.Box(box, GUIContent.none); var pic = new Rect(box.x + 5f, box.y + 5f, _picture.width, _picture.height); GUI.DrawTexture(pic, _picture);
        var p = _cam.transform.position; float u = (float)((OriginX + p.x) / Data.SizeX), v = (float)((OriginZ + p.z) / Data.SizeZ);
        var old = GUI.color; GUI.color = Color.red; GUI.DrawTexture(new Rect(pic.x + u * pic.width - 3f, pic.y + (1f - v) * pic.height - 3f, 6f, 6f), Texture2D.whiteTexture); GUI.color = old;
        GUI.Label(new Rect(box.x + 8f, pic.yMax + 2f, 400f, 44f), $"{u * Data.SizeX / 1000f:F1} km east, {v * Data.SizeZ / 1000f:F1} km north   {p.y + BaseY:F0} m above the sea   {_rig.Describe}\nclick the map to go there   F fly / walk   wheel speed   Shift fast   M map");
        for (int i = 0; i < places.Length; i++)
            if (GUI.Button(new Rect(box.x + 5f + i % 4 * 101f, pic.yMax + 46f + i / 4 * 26f, 98f, 24f), places[i].name)) Go(places[i].at, places[i].up);
        var e = Event.current;
        if (e.type == EventType.MouseDown && e.button == 0 && pic.Contains(e.mousePosition))
        {
            Go(new Vector2((e.mousePosition.x - pic.x) / pic.width, 1f - (e.mousePosition.y - pic.y) / pic.height), 400f); e.Use();
        }
    }
}
