using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// Scenes/World.unity: the generated world, life size, to walk and dig in. Its ground, land to the horizon, SkyLab's sky and weather, the wind and a plain sea; WORLD.md says what comes next. Marching Cubes / World makes the scene.
[DefaultExecutionOrder(110)]     // after SkyLab, before SkySystem
public class WorldScene : MonoBehaviour
{
    [Serializable] public class Place { public string name; [Tooltip("0..1 of the world, east and north.")] public Vector2 at; [Tooltip("Degrees from north.")] public float look; [NonSerialized] public bool close; }     // close: the map writes its name only when it is zoomed in
    public Place[] places =
    {
        new Place { name = "Tjome", at = new Vector2(0.3492f, 0.7672f), look = 200f }, new Place { name = "Svaberg", at = new Vector2(0.2817f, 0.8098f) }, new Place { name = "Beach and dunes", at = new Vector2(0.7864f, 0.24683f), look = 85f }, new Place { name = "Cliffs and stacks", at = new Vector2(0.3999f, 0.35189f), look = 325f },
        new Place { name = "Basalt columns", at = new Vector2(0.8997f, 0.3902f), look = 300f }, new Place { name = "Coral reef", at = new Vector2(0.6838f, 0.5279f) }, new Place { name = "Mild wood", at = new Vector2(0.7337f, 0.84f) }, new Place { name = "Hills", at = new Vector2(0.7206f, 0.2369f) }, new Place { name = "Tree line", at = new Vector2(0.6335f, 0.8587f) },
    };
    public TextAsset world, water, weather; [Tooltip("Where the plates of this world part: Config/Site/Parting.bytes; none: no rifts")] public TextAsset parting; public SiteSettings site; public Shader ground, sea, stone, houses; [Tooltip("Bakes the fine relief of bare rock: Shaders/Compute/RockRelief.compute")] public ComputeShader rockRelief; RockRelief _relief; [Tooltip("Works out the rock of the mountains: Shaders/Compute/WorldRock.compute; none: the processor does")] public ComputeShader rockCard; WorldRockCard _card; [Tooltip("Chooses which stones are drawn: Shaders/Compute/WorldPick.compute; none: the processor does")] public ComputeShader pick; [Tooltip("Fine relief of stones: Textures/Rocks/RockDetail.png")] public Texture2DArray relief; [Tooltip("What loose rocks break like (Config/Break).")] public BreakMaterial granite, sandstone; [Tooltip("How the wind moves things.")] public WindSettings blow; [Tooltip("What stands in the fields: Config/GrassStandSettings.asset, for barley Config/GrassStandAwnSettings.asset; none: bare fields")] public GrassSettings corn, awned; WorldFields _fields;
    public WorldTreeKit trees = new WorldTreeKit(); public PlantSolverParams planting = new PlantSolverParams();
    [Tooltip("Shades of cloth in the hamlets: Shaders/Cloth/Cloth.shader and Branch.shader; none: no shades")] public Shader cloth, branch; WorldAwnings _awnings;
    [Range(2, 7), Tooltip("Rings of ground around you that are whole rock, with overhangs and to dig in, each twice as wide as the one before: 3 reach 190 m, 6 reach 1.5 km. Beyond them the land is a height for each place (WorldFarLand).")] public int solid = 3;
    [Range(0, 2), Tooltip("Finer rings inside those: 0 the ground near you has a point each 0.5 m, 1 each 0.25 m, 2 each 0.125 m.")] public int finer = 1;
    [Tooltip("Each ring reaches twice as far, with one ring less: points each 0.25 m to 48 m from you, 0.5 m to 96 m, 1 m to 192 m. Off: half of that, and the slabs of a wall melt from 48 m on. The rock itself is worked out by the graphics card; the chunks are about three times as many.")] public bool widerRings; [Range(0, 1), Tooltip("How strongly the layers of the Dolomites near you are drawn, on top of their shape")] public float slabStrength = 0.5f; [Range(0, 1), Tooltip("How much is drawn of the Stonecutter's blocks of 2 to 6 m that the cells of the land are too coarse for")] public float blockStrength = 1f; [Range(0, 1), Tooltip("How strongly the walls of the Dolomites are coloured orange and black")] public float wallStain = 1f; [Tooltip("The pattern of those colours: Textures/Rocks/WarpedRockMasks.png")] public Texture2D stainMap;
    static readonly int kSlabs = Shader.PropertyToID("_RockSlabs"), kBlocks = Shader.PropertyToID("_RockBlocks"), kStain = Shader.PropertyToID("_RockStain"), kStainMap = Shader.PropertyToID("_RockStainMap"); int RingChunks => widerRings ? 12 : 6; int RingCount => Mathf.Max(1, solid + finer - (widerRings ? 1 : 0));
    float Finest => 0.5f / (1 << finer);

    SiteModel _sites; volatile SiteModel _read; volatile string _wrong, _doing; Thread _work; int _place; bool _panel = true; float _ms = 16f, _due; string _words = "";
    Camera _cam; GrassLabController _walker; WorldGround _ground; WorldGroundField _field; WorldGroundPaint _paint; WorldConfig _config; Material _mat, _farMat, _seaMat; WorldFarLand _far; SkyLab _lab; SkySystem _sky; WindSystem _wind; WindSystemSettings _windAsset, _windCopy; float _up; bool _made; Vector3 _madeAt; Mesh _seaMesh; GameObject _root; MCChunkManager _land; Func<Vector3, float> _solid, _earth; volatile Villages _villages; volatile RockForms _forms; WorldVillages _huts; WorldHouses _built; WorldCampfires _fires; WorldMasonry _masonry; WorldRocks _rocks; WorldSlides _heaps; Place[] _marks; static Rect kPanel => new Rect(Screen.width - 340, 10, 330, 505);
    const float kSwim = -1.1f;      // your feet never go deeper than this: there is no swimming yet

    void Start()
    {
        FillDefaults(); _cam = Camera.main; if (_cam == null) { _wrong = "the scene has no main camera"; return; } if (world == null || water == null || weather == null || site == null || ground == null || sea == null) { _wrong = "a file is missing (Config/WorldLab, Config/Site/Site.asset, Shaders/World)"; return; }
        _walker = _cam.GetComponent<GrassLabController>(); if (_walker == null) _walker = _cam.gameObject.AddComponent<GrassLabController>(); GrassLabController.PanelAt += OnPanel;
        _lab = FindFirstObjectByType<SkyLab>(); _sky = FindFirstObjectByType<SkySystem>(); _wind = FindFirstObjectByType<WindSystem>(); if (_lab == null || _wind == null) Debug.LogWarning("World: no sky or no wind in this scene. Marching Cubes / World adds them.", this);
        if (_wind != null && _wind.settings != null) { _windAsset = _wind.settings; _windCopy = Instantiate(_windAsset); _windCopy.name = _windAsset.name + " (this Play)"; _wind.settings = _windCopy; if (blow != null) { var f = WindField.Ensure(blow); if (f.target == null) f.target = _cam.transform; f.eyeHeight = GemsFooting.Eye; } }
        SkyWeather.GroundHeight = Known; var foot = _cam.GetComponent<GrassBender>(); if (foot == null) { foot = _cam.gameObject.AddComponent<GrassBender>(); foot.footOffset = GemsFooting.Eye; foot.heightAboveGroundFade = 0.75f; foot.groundHeight = (x, z) => { float h = Known(x, z); return float.IsNaN(h) ? _cam.transform.position.y - GemsFooting.Eye : h; }; } Go(0);
    }
    void OnDestroy() { GrassLabController.PanelAt -= OnPanel; if (_wind != null && _windAsset != null) { _wind.settings = _windAsset; _wind.placer = null; } if (_windCopy != null) Destroy(_windCopy); SkyWeather.GroundHeight = null; Shader.SetGlobalFloat(kFormCount, 0f); _relief?.Dispose(); _card?.Dispose(); _map?.Dispose(); _trees?.Dispose(); _huts?.Dispose(); _built?.Dispose(); _fires?.Dispose(); _awnings?.Dispose(); _masonry?.Dispose(); _rocks?.Dispose(); _heaps?.Dispose(); _trees = null; if (_mark != null) Destroy(_mark); Clear(); }
    // The ground there, or the sea over it; NaN: not worked out yet
    float Known(float x, float z) => _ground != null && _ground.Known(x, z, out float h) ? Mathf.Max(h, 0f) : float.NaN;
    bool OnPanel(Vector2 p) => (_map != null && _map.Open) || (_panel && kPanel.Contains(p));

    public void Go(int place)
    {
        _place = Mathf.Clamp(place, 0, places.Length - 1); _to = null; if (_wrong != null) return; if (_sites != null) { Build(); return; } if (_work != null) return;
        byte[] w = world.bytes, q = water.bytes, a = weather.bytes, part = parting != null ? parting.bytes : null; site.Read(out var soils, out var steepest, out var numbers); var stamps = site.Stamps(); var clear = new System.Collections.Generic.List<Vector3>(); float wide = BitConverter.ToInt32(w, 4) * BitConverter.ToSingle(w, 12), deep = BitConverter.ToInt32(w, 8) * BitConverter.ToSingle(w, 12); foreach (var p in places) clear.Add(new Vector3(p.at.x * wide, p.at.y * deep, 400f));      // the places known already stay as they are
        _work = new Thread(() => { try { var s = SiteModel.Read(w, q, a, soils, steepest, numbers, stamps, t => _doing = t, broad: true); _doing = "looking for places to live"; _villages = new Villages(s); _doing = "raising islands, pillars and mesas"; _forms = new RockForms(s, _villages, clear, parting: RockForms.Parting(part, w)); _villages.Settle(_forms); _read = s; } catch (Exception e) { _wrong = e.GetType().Name + ": " + e.Message; Debug.LogException(e); } }) { IsBackground = true, Name = "World" }; _work.Start();
    }

    // ---- to anywhere: with G to the spot you look at, with M to one on the map. Near by you only move, far off the ground is laid out anew around you
    WorldFarForms _apart; WorldTrees _trees; WorldMap _map; Vector2? _to; float _toLook; bool _aims, _aimed; Vector3 _aim; GameObject _mark; const float kNear = 1500f, kFromMiddle = 4000f;
    public void GoTo(double mx, double mz, float look)
    {
        if (_ground == null || _wrong != null) return; mx = Math.Max(50.0, Math.Min(_sites.world.SizeX - 50.0, mx)); mz = Math.Max(50.0, Math.Min(_sites.world.SizeZ - 50.0, mz)); float x = (float)(mx - _ground.x), z = (float)(mz - _ground.z); var at = _cam.transform.position; _place = -1;
        if (new Vector2(x, z).magnitude > kFromMiddle || new Vector2(x - at.x, z - at.z).magnitude > kNear) { _to = new Vector2((float)mx, (float)mz); _toLook = look; Build(); return; }
        float h = _ground.Exact(x, z, 0f); bool deep = h < kSwim; _walker.Teleport(new Vector3(x, (deep ? 6f : h) + 1.7f, z), look, 4f, deep);
    }
    // To the way in of the nearest settlement; from inside one to the next
    public void ToVillage()
    {
        Vector3 you = _cam.transform.position; var v = _villages.Nearest(_ground.x + you.x, _ground.z + you.z, 120.0); if (v == null) return; var gate = v.plan.gate * (v.plan.yard + 11f); GoTo(v.x + gate.x, v.z + gate.y, Mathf.Atan2(-gate.x, -gate.y) * Mathf.Rad2Deg);
    }
    // To the nearest landform of a kind; from one to the next nearest that you have not just been to
    readonly System.Collections.Generic.HashSet<RockForm> _been = new System.Collections.Generic.HashSet<RockForm>();
    public bool ToPond()
    {
        var all = _forms?.mountains?.ponds; if (all == null || all.Count == 0) return false; double x = _ground.x + _cam.transform.position.x, z = _ground.z + _cam.transform.position.z; for (int turn = 0; turn < 2; turn++)
        {
            int at = -1; double least = 1e30; for (int i = 0; i < all.Count; i++) { double d = (all[i].x - x) * (all[i].x - x) + (all[i].z - z) * (all[i].z - z); if (!_seen.Contains(200000 + i) && d < least) { least = d; at = i; } } if (at >= 0) { _seen.Add(200000 + at); var p = all[at]; if (p.Dry) { turn--; continue; } GoTo(p.x, p.z - 1.75 * p.r, 0f); return true; } _seen.RemoveWhere(i => i >= 200000);
        }
        return false;
    }
    int _shown;       // the Dolomites are shown in turn: a great peak, a valley, a green mountain
    readonly System.Collections.Generic.HashSet<int> _seen = new System.Collections.Generic.HashSet<int>();
    int _shoreShown; readonly System.Collections.Generic.HashSet<Vector4> _shoresSeen = new System.Collections.Generic.HashSet<Vector4>();
    public bool ToForm(RockForm.Kind kind)
    {
        if (kind == RockForm.Kind.MediShore)      // a cliff, a beach, boulders, and round again, each time the nearest not yet seen
        {
            double hx = _ground.x + _cam.transform.position.x, hz = _ground.z + _cam.transform.position.z; for (int n = 0; n < 6 && _forms.shores != null; n++) { var l = _forms.shores.views[_shoreShown++ % 3]; Vector4? to = null; double least = 1e30; foreach (var v in l) { double d = (v.x - hx) * (v.x - hx) + (v.y - hz) * (v.y - hz); if (!_shoresSeen.Contains(v) && d < least) { least = d; to = v; } } if (to == null) { foreach (var v in l) _shoresSeen.Remove(v); continue; } var at = to.Value; _shoresSeen.Add(at); GoTo(at.x, at.y, Mathf.Atan2(at.z - at.x, at.w - at.y) * Mathf.Rad2Deg); return true; } return false;
        }
        double x = _ground.x + _cam.transform.position.x, z = _ground.z + _cam.transform.position.z; var m = _forms.mountains; List<Vector4> views = null; int first = 0; if (kind == RockForm.Kind.Dolomite && m != null) for (int k = 0; k < 3 && (views == null || views.Count == 0); k++) { int what = _shown++ % 3; views = what == 0 ? m.views : what == 1 ? m.valleys : m.plainViews; first = what == 0 ? 0 : what == 1 ? 100000 : 300000; } if (kind == RockForm.Kind.Dolomite && views != null && views.Count > 0)
        {
            for (int turn = 0; turn < 2; turn++) { int at = -1; double least = 1e30; for (int i = 0; i < views.Count; i++) { double d = (views[i].x - x) * (views[i].x - x) + (views[i].y - z) * (views[i].y - z); if (!_seen.Contains(first + i) && d < least) { least = d; at = i; } } if (at >= 0) { _seen.Add(first + at); var v = views[at]; GoTo(v.x, v.y, Mathf.Atan2(v.z - v.x, v.w - v.y) * Mathf.Rad2Deg); return true; } _seen.RemoveWhere(i => i >= first && i < first + 100000); }
        }
        for (int turn = 0; turn < 2; turn++)
        {
            RockForm to = null; double best = 1e30; foreach (var f in _forms.all) { double d = (f.x - x) * (f.x - x) + (f.z - z) * (f.z - z); if (f.kind == kind && !_been.Contains(f) && d < best && (kind != RockForm.Kind.Rift || f.level > 0f)) { best = d; to = f; } }
            if (to != null) { _been.Add(to); var v = RockForms.View(to, (a, b) => _sites.world.Height(to.x + a, to.z + b, 4), out var see); GoTo(to.x + v.x, to.z + v.y, Mathf.Atan2(see.x - v.x, see.y - v.y) * Mathf.Rad2Deg); return true; } _been.RemoveWhere(f => f.kind == kind);
        }
        return false;
    }
    static readonly (RockForm.Kind kind, string name)[] kForms = { (RockForm.Kind.MediIsland, "Med. island"), (RockForm.Kind.ThaiIsland, "Lagoon"), (RockForm.Kind.Mesa, "Mesas"), (RockForm.Kind.Arches, "Arches"), (RockForm.Kind.Dolomite, "Dolomites"), (RockForm.Kind.Pillars, "Pillars"), (RockForm.Kind.Granite, "Granite"), (RockForm.Kind.Karst, "Karst"), (RockForm.Kind.Chalk, "Chalk"), (RockForm.Kind.Rift, "Rift"), (RockForm.Kind.Canyon, "Canyon"), (RockForm.Kind.MediHills, "Med. hills"), (RockForm.Kind.MediShore, "Med. shore") };
    // The landforms nearest to you, for the colours of their rock
    const int kShown = 24; readonly Vector4[] _formAt = new Vector4[kShown], _formLevel = new Vector4[kShown]; System.Collections.Generic.List<RockForm> _sorted; static readonly int kFormAt = Shader.PropertyToID("_RockFormAt"), kFormLevel = Shader.PropertyToID("_RockFormLevel"), kFormCount = Shader.PropertyToID("_RockFormCount");
    // m from a place in a village to its nearest house of wood, straw or clay: those are larger than the stone huts they stand for
    static float Houses(Villages.Village v, Vector2 p) { float o = 1e6f; if (v.built != null) for (int i = 0; i < v.built.Length; i++) if (v.built[i] != null) o = Mathf.Min(o, (p - v.plan.houses[i].at).magnitude - v.built[i].half.magnitude - v.built[i].over); return o; }
    readonly Vector4[] _mesaA = new Vector4[8], _mesaB = new Vector4[8];      // of the nearest mesa
    void ShowForms(Vector3 at)
    {
        if (_forms == null) return; double x = _ground.x + at.x, z = _ground.z + at.z; _sorted ??= new System.Collections.Generic.List<RockForm>(_forms.all); double Far(RockForm f) => ((f.x - x) * (f.x - x) + (f.z - z) * (f.z - z)) * (f.kind == RockForm.Kind.Rift ? 25.0 : 1.0); _sorted.Sort((a, b) => Far(a).CompareTo(Far(b))); int n = Mathf.Min(kShown - 1, _sorted.Count);
        for (int i = 0; i < n; i++) { var f = _sorted[i]; _formAt[i] = new Vector4((float)(f.x - _ground.x), (float)(f.z - _ground.z), f.reach, (int)f.kind); _formLevel[i] = new Vector4(f.level, f.leanX, f.leanZ, 0f); } if (_forms.mountains != null) { _formAt[n] = new Vector4(0f, 0f, 1e9f, (int)RockForm.Kind.Dolomite); _formLevel[n++] = new Vector4(0f, 0f, 0f, 1f); }       // last: bare rock outside all others
        int bodies = 0; foreach (var f in _sorted) if (f is Mesa m) { bodies = m.Show(_mesaA, _mesaB); Shader.SetGlobalVector("_MesaAt", new Vector4((float)(f.x - _ground.x), (float)(f.z - _ground.z), 0f, bodies)); Shader.SetGlobalVectorArray("_MesaA", _mesaA); Shader.SetGlobalVectorArray("_MesaB", _mesaB); break; } if (bodies == 0) Shader.SetGlobalVector("_MesaAt", Vector4.zero);
       
        Shader.SetGlobalVectorArray(kFormAt, _formAt); Shader.SetGlobalVectorArray(kFormLevel, _formLevel); Shader.SetGlobalFloat(kFormCount, n); Shader.SetGlobalVector("_WorldGroundAt", new Vector4((float)_ground.x, (float)_ground.z, 0f, 0f));
    }
    Place[] Marks() { var o = new System.Collections.Generic.List<Place>(places); foreach (var v in _villages.all) if (!v.lone) o.Add(new Place { name = "", at = new Vector2((float)(v.x / _sites.world.SizeX), (float)(v.z / _sites.world.SizeZ)) }); if (_forms != null) foreach (var f in _forms.all) foreach (var (kind, name) in kForms) if (kind == f.kind && kind != RockForm.Kind.Rift && !(f is MediIsland { Small: true })) o.Add(new Place { name = name, at = new Vector2((float)(f.x / _sites.world.SizeX), (float)(f.z / _sites.world.SizeZ)), close = kind != RockForm.Kind.MediIsland && kind != RockForm.Kind.ThaiIsland && kind != RockForm.Kind.MediHills }); return o.ToArray(); }
    void Travel()
    {
        _map?.Update(); if (_map == null) return;
        if (Input.GetKeyDown(KeyCode.M)) { if (_map.Open) _map.Close(); else { _map.Show(_ground.x + _cam.transform.position.x, _ground.z + _cam.transform.position.z); Cursor.lockState = CursorLockMode.None; _aims = false; } } if (_map.Open && Input.GetKeyDown(KeyCode.Escape)) _map.Close(); _walker.enabled = !_map.Open;
        if (Input.GetKeyDown(KeyCode.G) && !_map.Open) _aims = true; if (_aims && (Input.GetMouseButtonDown(1) || Input.GetKeyDown(KeyCode.Escape))) _aims = false;
        if (_aims) _aimed = WorldAim.Meets(_ground.Height, _cam.transform.position, _cam.transform.forward, 48000f, out _aim);
        if (_aims && !Input.GetKey(KeyCode.G)) { _aims = false; if (_aimed) { var way = _cam.transform.forward; var back = new Vector2(way.x, way.z).normalized * 3f; GoTo(_ground.x + _aim.x - back.x, _ground.z + _aim.z - back.y, _cam.transform.eulerAngles.y); } }
        Mark();
    }
    // A pillar of light where you would land
    void Mark()
    {
        bool on = _aims && _aimed; if (_mark == null) { if (!on) return; _mark = GameObject.CreatePrimitive(PrimitiveType.Cylinder); _mark.name = "Where you look"; Destroy(_mark.GetComponent<Collider>()); var m = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { hideFlags = HideFlags.HideAndDontSave }; m.SetColor("_BaseColor", new Color(3f, 1.4f, 0.2f)); var r = _mark.GetComponent<MeshRenderer>(); r.sharedMaterial = m; r.shadowCastingMode = ShadowCastingMode.Off; }
        _mark.SetActive(on); if (!on) return; float away = Vector3.Distance(_aim, _cam.transform.position), w = Mathf.Max(0.05f, 0.004f * away), h = Mathf.Max(2f, 0.09f * away); _mark.transform.position = _aim + Vector3.up * h * 0.5f; _mark.transform.localScale = new Vector3(w, h * 0.5f, w);
    }

    void Clear()
    {
        if (_ground != null) _ground.over = true; _card?.Drop(); _trees?.Leave(); _huts?.Leave(); _built?.Leave(); _fires?.Leave(); _awnings?.Leave(); _fields?.Leave(); _rocks?.Leave(); _heaps?.Leave(); _solid = _earth = null; _paint?.Dispose(); _paint = null; _far?.Dispose(); _far = null; _apart?.Dispose(); _apart = null; if (_root != null) { _root.SetActive(false); Destroy(_root); } _root = null; _land = null; foreach (UnityEngine.Object o in new UnityEngine.Object[] { _mat, _farMat, _seaMat, _seaMesh, _pondMesh, _field, _config }) if (o != null) Destroy(o); _mat = _farMat = _seaMat = null; _seaMesh = null; _field = null; _config = null;
    }

    void Build()
    {
        Clear(); _made = false; GC.Collect(); Resources.UnloadUnusedAssets(); float look = _to != null ? _toLook : places[_place].look; double px = _to != null ? _to.Value.x : places[_place].at.x * _sites.world.SizeX, pz = _to != null ? _to.Value.y : places[_place].at.y * _sites.world.SizeZ; _map ??= new WorldMap(_sites, PlantLab._colours, _forms); _ground = new WorldGround(_sites, px, pz, Finest) { villages = _villages, forms = _forms, card = _card ??= rockCard != null && SystemInfo.supportsComputeShaders && SystemInfo.supportsAsyncGPUReadback ? new WorldRockCard(rockCard) : null }; ShowForms(Vector3.zero); _root = new GameObject("World"); _root.transform.SetParent(transform, false);
        _field = ScriptableObject.CreateInstance<WorldGroundField>(); _field.hideFlags = HideFlags.HideAndDontSave; _field.ground = _ground; _field.types = site.grounds; _config = ScriptableObject.CreateInstance<WorldConfig>(); _config.hideFlags = HideFlags.HideAndDontSave;
        _config.cellSize = Finest; _config.cellsPerChunk = new Vector3Int(32, 32, 32); _config.chunksPerLevel = RingChunks; _config.clipmapLevels = RingCount; _config.defaultDensity = _field; _config.demoBootstrap = false; _config.enablePlants = false; _config.showDebugInfo = false;
        if (_relief == null && rockRelief != null) _relief = new RockRelief(rockRelief); _mat = new Material(ground) { name = "World ground", hideFlags = HideFlags.HideAndDontSave }; _farMat = new Material(ground) { name = "World far land", hideFlags = HideFlags.HideAndDontSave }; _seaMat = new Material(sea) { name = "World sea", hideFlags = HideFlags.HideAndDontSave }; _paint = new WorldGroundPaint(_ground, PlantLab._colours, _mat, _farMat, _seaMat); _far = new WorldFarLand(_ground, _farMat); _apart = new WorldFarForms(_ground, _farMat); Air(); if (_trees == null && trees.Whole) { try { _trees = new WorldTrees(trees, _sites, planting, _cam); } catch (Exception e) { Debug.LogException(e); } } _trees?.Stand(_ground); if (_masonry == null && stone != null) _masonry = new WorldMasonry(stone, relief, pick); if (_huts == null && stone != null) _huts = new WorldVillages(_villages, stone, _masonry, relief); _huts?.Stand(_ground); if (_built == null && houses != null) _built = new WorldHouses(_villages, houses, _masonry); _built?.Stand(_ground); if (_fires == null) _fires = new WorldCampfires(_villages); _fires.Stand(_ground); if (_awnings == null && cloth != null && branch != null) _awnings = new WorldAwnings(_villages, cloth, branch) { taken = Houses }; _awnings?.Stand(_ground); if (_fields == null && stone != null) _fields = new WorldFields(stone, _masonry, relief, corn, awned); _fields?.Stand(_ground); if (_rocks == null && stone != null) _rocks = new WorldRocks(stone, relief, pick) { granite = granite, sandstone = sandstone, there = p => _land != null && _land.ShowsLandAt(p) }; if (_heaps == null && _rocks != null) _rocks.heaps = _heaps = new WorldSlides(stone, relief); var forms = _forms; Func<double, double, bool> cleared = (x, z) => _villages.Cleared(x, z) || forms != null && forms.At(x, z, out float a, out float b) is MediHills m && m.Cleared(a, b); var slides = new RockSlides(_ground) { cleared = cleared }; _heaps?.Stand(_ground, slides); _rocks?.Stand(_ground, cleared, slides);

        // first you, then the ground: its first chunks are those around you
        float h = _ground.Exact(0, 0, 0f); bool deep = h < kSwim; h = deep ? 6f : h; _cam.transform.SetPositionAndRotation(new Vector3(0f, h + 1.7f, 0f), Quaternion.Euler(4f, look, 0f)); _cam.nearClipPlane = 0.1f; _cam.farClipPlane = 50000f;
        var store = new GameObject("Chunk pattern"); store.SetActive(false); store.transform.SetParent(_root.transform, false); var one = new GameObject("Chunk"); one.transform.SetParent(store.transform, false); var chunk = one.AddComponent<MarchingChunk>(); chunk.densityField = _field; one.GetComponent<MeshRenderer>().sharedMaterial = _mat;
        var land = new GameObject("Terrain"); land.SetActive(false); land.transform.SetParent(_root.transform, false); _land = land.AddComponent<MCChunkManager>(); _land.target = _cam.transform; _land.chunkPrefab = chunk; _land.worldConfig = _config; _land.groundAtStart = false; _land.workerThreads = Mathf.Clamp(SystemInfo.processorCount - 2, 1, 14); land.SetActive(true); _solid = _land.PhysicsField.Sample; if (_huts != null) _solid = _huts.With(_solid); if (_built != null) _solid = _built.With(_solid); if (_fields != null) _solid = _fields.With(_solid); _earth = _land.PhysicsField.Sample; if (_rocks != null) _solid = _heaps.With(_rocks.With(_solid)); Sea();
        _walker.Init(Floor, 60000f, (a, b) => _solid != null ? GemsFooting.Walls(_solid, a, b, _walker.Flying) : b); _walker.Teleport(_cam.transform.position, look, 4f, deep); _due = 0f;
    }

    // One date for all: the weather's clock (snow, rain, warmth) goes to the sky's day at the start and whenever another day is chosen there. In between each runs on.
    public static double ClockAt(float day, float hour, double daySeconds, double yearDays)
    {
        double year = Math.Max(1.0, yearDays), y = (day - 79.615) / 365.2425, at = hour / 24.0; y -= Math.Floor(y);       // at 0 the world has the spring equinox: see SkyCelestial.FromClock
        double days = Math.Round(y * year - at) + at; return (days < 0.0 ? days + Math.Round(year) : days) * daySeconds;
    }
    public static bool OtherDay(float was, float day) => Mathf.Abs(Mathf.DeltaAngle(was * 360f / 366f, day * 360f / 366f)) > 1.1f * 360f / 366f;      // more than midnight does
    float _day = float.NaN, _dayAt = -1f;
    void OneDate()
    {
        if (_lab == null || _windCopy == null) return; float day = _lab.day; if (float.IsNaN(_day) || OtherDay(_day, day)) _dayAt = Time.unscaledTime + 0.4f; _day = day;       // not while the slider is still being pulled
        if (_dayAt < 0f || Time.unscaledTime < _dayAt) return; _dayAt = -1f; _wind.SetClock(ClockAt(day, _lab.hour, _windCopy.wind.DaySeconds, _windCopy.wind.yearDays)); SkyWeather.Jump();
    }

    // The sky's latitude and the wind's ground at this place. y here is metres above the sea, for all of them
    void Air()
    {
        if (_lab != null) _lab.latitude = Mathf.Clamp((float)(_ground.z / _sites.world.SizeZ) * 180f - 90f, -89f, 89f); if (_sky != null && _sky.settings != null) _sky.settings.air.worldEnd = WorldFarLand.Reach;     // SkyLab's own copy of the settings
        if (_windCopy == null || _wind.Map == null) return; _windCopy.wind.mapHeightKm = _sites.world.SizeZ / 1000f; var at = new Vector2((float)_ground.x, (float)_ground.z); var land = new WorldGroundWind(_ground, new WindModel(_wind.Map, _windCopy.wind)); _wind.placer = () => _wind.Place(at, land); _wind.Place(at, land); SkyWeather.Jump();
    }

    // The water of the ponds within 5 km: the sea's own sheet, as a round piece each
    Mesh _pondMesh; MaterialPropertyBlock _pondBlock;
    void ShowPonds(Vector3 at)
    {
        var all = _forms?.mountains?.ponds; if (all == null) return; if (_pondMesh == null)
        {
            const int n = 48; var v = new Vector3[n + 1]; var t = new int[3 * n]; for (int i = 0; i < n; i++) { float c = Mathf.Cos(6.2832f * i / n), s = Mathf.Sin(6.2832f * i / n); v[i + 1] = new Vector3(Mathf.Sign(c) * Mathf.Pow(Mathf.Abs(c), 0.25f), 0f, Mathf.Sign(s) * Mathf.Pow(Mathf.Abs(s), 0.25f)); t[3 * i] = 0; t[3 * i + 1] = 1 + (i + 1) % n; t[3 * i + 2] = 1 + i; }      // the shader spreads them: v^4
            _pondMesh = new Mesh { name = "World pond", hideFlags = HideFlags.HideAndDontSave, vertices = v, triangles = t }; _pondBlock = new MaterialPropertyBlock();
        }
        foreach (var p in all) { if (!p.Known || p.Dry) continue; float x = (float)(p.x - _ground.x), z = (float)(p.z - _ground.z), dx = x - at.x, dz = z - at.z; if (dx * dx + dz * dz > 25e6f) continue; _pondBlock.SetVector(kSeaAt, new Vector4(x, p.level, z, 1.15f * p.r)); Graphics.RenderMesh(new RenderParams(_seaMat) { matProps = _pondBlock, worldBounds = new Bounds(new Vector3(x, p.level, z), new Vector3(2.4f * p.r, 2f, 2.4f * p.r)), receiveShadows = false, shadowCastingMode = ShadowCastingMode.Off }, _pondMesh, 0, Matrix4x4.identity); }
    }

    // Fine in the middle, coarse at the horizon: the shader spreads it
    void Sea()
    {
        const int n = 65; var v = new Vector3[n * n]; var t = new int[6 * (n - 1) * (n - 1)]; for (int j = 0, k = 0; j < n; j++) for (int i = 0; i < n; i++) v[k++] = new Vector3(i / 32f - 1f, 0f, j / 32f - 1f); for (int j = 0, k = 0; j < n - 1; j++) for (int i = 0; i < n - 1; i++) { int a = j * n + i; t[k++] = a; t[k++] = a + n; t[k++] = a + 1; t[k++] = a + 1; t[k++] = a + n; t[k++] = a + n + 1; }
        _seaMesh = new Mesh { name = "World sea", hideFlags = HideFlags.HideAndDontSave, vertices = v, triangles = t };
    }

    // How fast you dig: 1 in soil, half as fast again in loose sand, next to nothing in rock
    public static float Ease(float hardness) => Mathf.Max(0.05f, Mathf.Pow((1f - Mathf.Clamp01(hardness)) / 0.7f, 1.5f));

    float Floor(float x, float z)
    {
        float y = _cam.transform.position.y; if (_solid == null) return y - GemsFooting.Eye; if (_walker.Flying) return GemsFooting.Under(_solid, x, y, z);
        float feet = y - GemsFooting.Eye, h = GemsFooting.Under(_solid, x, feet + GemsFooting.StepUp, z); if (h > feet + GemsFooting.StepUp + 1.4f) h = feet; float pond = _forms != null ? _forms.Pond(_ground.x + x, _ground.z + z) : float.NaN; if (!float.IsNaN(pond) && h < pond + kSwim && feet > pond + kSwim - 1.2f) return pond + kSwim; return h < kSwim && feet > kSwim - 0.5f ? kSwim : h;      // a tunnel under the sea is dry
    }

    static readonly Unity.Profiling.ProfilerMarker kMarkCard = new Unity.Profiling.ProfilerMarker("World.Card"), kMarkTravel = new Unity.Profiling.ProfilerMarker("World.Travel"), kMarkTrees = new Unity.Profiling.ProfilerMarker("World.Trees"), kMarkPaint = new Unity.Profiling.ProfilerMarker("World.Paint"), kMarkWords = new Unity.Profiling.ProfilerMarker("World.Words");
    void Update()
    {
        _ms = Mathf.Lerp(_ms, Time.unscaledDeltaTime * 1000f, 0.05f); kMarkCard.Begin(); _card?.Step(); kMarkCard.End(); if (_read != null) { _sites = _read; _read = null; _work = null; Build(); } OneDate(); if (_land == null) return; kMarkTravel.Begin(); Travel(); kMarkTravel.End(); if (_land == null) return; kMarkTrees.Begin(); _trees?.Update(); kMarkTrees.End();
        Vector3 at = _cam.transform.position; kMarkPaint.Begin(); _paint.Update(new Vector2(at.x, at.z), _land.TerrainMaterial); _trees?.Colour(new Vector2(at.x, at.z), _mat, _farMat, _land.TerrainMaterial); kMarkPaint.End(); if (_paint.Wrong != null) _wrong = _paint.Wrong; 
        if (Input.GetKey(KeyCode.R) || Input.GetKey(KeyCode.T)) { _due += Time.unscaledDeltaTime; if (_due >= 0.1f) { _due = 0f; Vector3 go = _cam.transform.forward; float hit = 9f; for (float k = 0.4f; k < 9f; k += 0.1f) if (_earth(at + go * k) > 0f) { hit = k + 0.3f; break; } if (!(Input.GetKey(KeyCode.R) && _rocks != null && _rocks.On && _rocks.Strike(at, go, hit))) for (float s = 0.4f; s < 9f; s += 0.1f) if (_earth(at + go * s) > 0f) { _land.Modifications.Shape(at + go * s, 1.3f, Input.GetKey(KeyCode.R) ? 0.22f * Ease(_field.SurfaceHardness(at + go * (s + 0.1f))) : -0.22f); if (Input.GetKey(KeyCode.R)) { _rocks?.Dug(at + go * s, 1.6f); _fields?.Dug(at + go * s, 1.3f); } break; } } }
        if (Time.frameCount % 20 == 0) { kMarkWords.Begin(); double mx = _ground.x + at.x, mz = _ground.z + at.z; var c = _sites.At(mx, mz); var under = _ground.KindAt(new Vector3(at.x, at.y - GemsFooting.Eye - 0.05f, at.z)); _words = $"{at.y - GemsFooting.Eye:0} m above the sea, {mx / 1000.0:0.0} km east, {mz / 1000.0:0.0} km north\n{c.summer:0} deg in summer, {c.winter:0} in winter, {c.rain:0} mm of rain\n{under}, {c.soilDepth:0.0} m of soil here"; kMarkWords.End(); }
    }

    // After you have moved
    void LateUpdate()
    {
        _card?.Step(); if (_land == null) return; Shader.SetGlobalFloat(kSlabs, slabStrength); Shader.SetGlobalFloat(kBlocks, blockStrength); Shader.SetGlobalFloat(kStain, stainMap != null ? wallStain : 0f); if (stainMap != null) Shader.SetGlobalTexture(kStainMap, stainMap); if (_sky != null) _sky.seaLevel = 0f; Vector3 at = _cam.transform.position; if (Time.frameCount % 60 == 0) ShowForms(at); if (_ground.Known(at.x, at.z, out float h)) _up = at.y - Mathf.Max(h, 0f);
        _huts?.Draw(_cam); _fires?.Step(at); _awnings?.Step(at); if (_awnings?.Wrong != null) _wrong = _awnings.Wrong; if (_huts?.Wrong != null) _wrong = _huts.Wrong; _built?.Draw(_cam); if (_built?.Wrong != null) _wrong = _built.Wrong; _fields?.Draw(_cam); if (_fields?.Wrong != null) _wrong = _fields.Wrong; _masonry?.Draw(_cam); if (_masonry?.Wrong != null) _wrong = _masonry.Wrong; _rocks?.Step(_earth); _rocks?.Draw(_cam); if (_heaps != null && _rocks.On) _heaps.Draw(at); if (_heaps?.Wrong != null) _wrong = _heaps.Wrong; if (_rocks?.Wrong != null) _wrong = _rocks.Wrong; _trees?.LateUpdate(); float chunk = _config.cellSize * _config.cellsPerChunk.x; var box = WorldFarLand.Chunks(at, _config.clipmapLevels, _config.chunksPerLevel, chunk); var tall = WorldFarLand.Chunks(new Vector3(at.y, 0f, at.y), _config.clipmapLevels, _config.chunksPerLevel, chunk);
        if (!_made || (at - _madeAt).magnitude > 0.4f * box.z) { _made = _ground.Quiet(1000); if (_made) _madeAt = at; } else if (_ground.Quiet(300)) _madeAt = at; _far.Draw(at, box, new Vector2(tall.x, tall.z), _made); if (_far.Wrong != null) _wrong = _far.Wrong; _apart.Draw(at, box, new Vector2(tall.x, tall.z), _made, _far); if (_apart.Wrong != null) _wrong = _apart.Wrong;
        _seaMat.SetVector(kSeaAt, new Vector4(at.x, 0f, at.z, 90000f)); Graphics.RenderMesh(new RenderParams(_seaMat) { worldBounds = new Bounds(at, new Vector3(2e5f, 2e4f, 2e5f)), receiveShadows = false, shadowCastingMode = ShadowCastingMode.Off }, _seaMesh, 0, Matrix4x4.identity); ShowPonds(at);
    }
    static readonly int kSeaAt = Shader.PropertyToID("_SeaAt");

    void OnGUI()
    {
        if (_map != null && _map.Open) { var you = _cam.transform; if (_map.Draw(new Vector2((float)_ground.x + you.position.x, (float)_ground.z + you.position.z), you.eulerAngles.y, _marks ??= Marks(), out var go)) { Cursor.lockState = CursorLockMode.Locked; GoTo(go.x, go.y, you.eulerAngles.y); } return; }
        if (_aims) { float cx = Screen.width * 0.5f, cy = Screen.height * 0.5f; GUI.DrawTexture(new Rect(cx - 2f, cy - 2f, 4f, 4f), Texture2D.whiteTexture); float away = Vector3.Distance(_aim, _cam.transform.position); GUI.Label(new Rect(cx + 12f, cy + 8f, 420f, 44f), _aimed ? (away < 1000f ? $"{away:0} m" : $"{away / 1000f:0.0} km") + $" away, {Mathf.Max(0f, _aim.y):0} m high\nLet go of G: go there.  Right click: stay" : "Look at the ground"); }
        if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.F1) _panel = !_panel; if (!_panel) return; GUILayout.BeginArea(kPanel, GUI.skin.box); GUILayout.Label("World   (F1 hides this, Esc frees the mouse)");
        for (int i = 0; i < places.Length; i++) { if (i % 2 == 0) GUILayout.BeginHorizontal(); GUI.color = i == _place ? Color.yellow : Color.white; if (GUILayout.Button(places[i].name)) Go(i); GUI.color = Color.white; if (i % 2 == 1 || i == places.Length - 1) GUILayout.EndHorizontal(); }
        if (_forms != null && _ground != null) for (int i = 0; i < kForms.Length; i++) { if (i % 4 == 0) GUILayout.BeginHorizontal(); if (GUILayout.Button(kForms[i].name)) ToForm(kForms[i].kind); if (i % 4 == 3 || i == kForms.Length - 1) GUILayout.EndHorizontal(); }
        if (_villages != null && _ground != null && _villages.all.Count > 0 && GUILayout.Button("Nearest stone village")) ToVillage(); if (_forms?.mountains != null && _forms.mountains.ponds.Count > 0 && GUILayout.Button("Mountain pond")) ToPond(); GUILayout.Label("F fly or walk, Shift faster, R dig or break a rock, T build up\nHold G: go where you look.   M: map\nTab sky and weather, C next sky, X clock, , . time"); GUILayout.Label(_wrong != null ? "Problem: " + _wrong : _land == null ? (_doing ?? "starting") + " ..." : _words + $"\n{_ms:0.0} ms a frame" + (_paint.Ready && _far.Ready ? "" : ", making the far land ...") + (_trees == null ? "\nNo trees: a file is missing" : _trees.Wrong != null ? "\nTrees: " + _trees.Wrong : "\n" + (_trees.Doing ?? $"{_trees.Real} trees and {_trees.Bushes} bushes near you, {_trees.Far} trees in sight"))); if (_rocks != null) _rocks.On = GUILayout.Toggle(_rocks.On, $"loose rocks: {_rocks.Shown}, {_rocks.Triangles / 1000} thousand triangles; in heaps {_heaps.Rocks}, {_heaps.Triangles / 1000}"); if (_trees != null) { GUILayout.BeginHorizontal(); _trees.On = GUILayout.Toggle(_trees.On, "trees", GUILayout.Width(60f)); GUILayout.Label($"real to {trees.near:0} m, {trees.most} at most", GUILayout.Width(150f)); trees.near = GUILayout.HorizontalSlider(trees.near, 10f, 120f); trees.most = Mathf.RoundToInt(trees.near * 0.8f); GUILayout.EndHorizontal(); } GUILayout.EndArea();
    }

    void Reset() => FillDefaults();
    void FillDefaults()
    {
#if UNITY_EDITOR
        const string root = "Assets/TerrainGen/"; T L<T>(T now, string path) where T : UnityEngine.Object => now != null ? now : UnityEditor.AssetDatabase.LoadAssetAtPath<T>(root + path);
        world = L(world, "Config/WorldLab/World.bytes"); water = L(water, "Config/WorldLab/Water.bytes"); weather = L(weather, "Config/WorldLab/Weather.bytes"); site = L(site, "Config/Site/Site.asset"); parting = L(parting, "Config/Site/Parting.bytes"); ground = L(ground, "Shaders/World/WorldGround.shader"); sea = L(sea, "Shaders/World/WorldWater.shader"); stone = L(stone, "Shaders/World/WorldStone.shader"); cloth = L(cloth, "Shaders/Cloth/Cloth.shader"); branch = L(branch, "Shaders/Cloth/Branch.shader"); houses = L(houses, "Shaders/World/WorldBuilt.shader"); relief = L(relief, "Textures/Rocks/RockDetail.png"); stainMap = L(stainMap, "Textures/Rocks/WarpedRockMasks.png"); rockRelief = L(rockRelief, "Shaders/Compute/RockRelief.compute"); rockCard = L(rockCard, "Shaders/Compute/WorldRock.compute"); pick = L(pick, "Shaders/Compute/WorldPick.compute"); granite = L(granite, "Config/Break/Granite.asset"); sandstone = L(sandstone, "Config/Break/Sandstone.asset"); blow = L(blow, "Config/WindSettings.asset"); corn = L(corn, "Config/GrassStandSettings.asset"); awned = L(awned, "Config/GrassStandAwnSettings.asset"); trees.Fill();
#endif
    }
}
