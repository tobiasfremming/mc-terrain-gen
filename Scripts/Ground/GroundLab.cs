using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

// The Ground Lab: one ground at a time on a land it belongs to, made by that land's own generator, with its rocks; or the land itself from above, with its settings. Another ground or land
// loads the scene again. The panel is GroundLabPanel. GROUND.md.
[DefaultExecutionOrder(-10000)]     // the world must be the right one before MCChunkManager, PlantScatter and TerrainGrass wake
public sealed class GroundLab : MonoBehaviour
{
    public GroundType[] grounds = new GroundType[0];
    public LandType[] lands = new LandType[0];
    public RockPrototypeSet[] rockSets = new RockPrototypeSet[0];
    public Shader mapShader;

    public static GroundLab Active { get; private set; }
    static GroundType s_ground; static LandType s_land; static bool s_over; static int s_seed = 1; static float s_rocks = 1f; static LandMap.Kind s_map; static bool s_plants;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Fresh() { s_ground = null; s_land = null; s_over = false; s_seed = 1; s_rocks = 1f; s_map = LandMap.Kind.Off; s_plants = false; s_trail.Clear(); s_mouseFree = false; }

    public GroundType Ground => s_ground;
    public LandType Land => s_land;
    public bool FromAbove => s_over;
    public GroundSpot.Spot Spot { get; private set; }
    public LandMap.Kind Map { get => s_map; set { s_map = value; _map?.Show(s_land, value); } }
    public float Rocks { get => s_rocks; set { s_rocks = value; SetRocks(); } }
    public bool Plants { get => s_plants; set { s_plants = value; SetRocks(); SetGrass(); } }       // off at first: they hide the ground
    public SimplePlayerController Player { get; private set; }

    LandMap _map; Biome _biome; PlantSpecies[] _plants, _everywhere; WorldConfig _config; BiomeDensityField _world;

    // ---- the way back ----------------------------------------------------------------------------------

    public struct View { public GroundType ground; public LandType land; public bool above; public int seed; }
    public sealed class Trail
    {
        const int kMost = 100; readonly List<View> _seen = new List<View>(); public int Count => _seen.Count;
        public void Left(View v) { _seen.Add(v); if (_seen.Count > kMost) _seen.RemoveAt(0); }
        public bool Back(out View v) { v = default; if (_seen.Count == 0) return false; v = _seen[_seen.Count - 1]; _seen.RemoveAt(_seen.Count - 1); return true; }
        public void Clear() => _seen.Clear();
    }
    static readonly Trail s_trail = new Trail(); static bool s_mouseFree; int _freeFor;
    static void Leave() => s_trail.Left(new View { ground = s_ground, land = s_land, above = s_over, seed = s_seed });
    public static bool CanGoBack => s_trail.Count > 0;
    public static void Back() { if (Active == null || !s_trail.Back(out var v)) return; s_ground = v.ground; s_land = v.land; s_over = v.above; s_seed = v.seed; Again(); }

    // Each land has a version of the terrain shader of its own. The Editor builds one the first time it is seen and draws blue and cyan pieces until it is there
    public static bool LookIsBeingBuilt =>
#if UNITY_EDITOR
        UnityEditor.ShaderUtil.anythingCompiling;
#else
        false;
#endif

    // ---- another one -----------------------------------------------------------------------------------

    // land null: the one with most of it
    public static void Open(GroundType g, LandType land = null)
    {
        if (Active == null || g == null) return; if (land == null) land = GroundSpot.Best(g, Active.lands, s_seed, out _); if (land == null) { Debug.LogWarning($"[GroundLab] No land has {g.displayName} yet."); return; }
        Leave(); s_ground = g; s_land = land; s_over = false; s_map = LandMap.Kind.Off; Again();
    }
    public static void OpenLand(LandType land) { if (Active == null || land == null || !land.Whole) return; Leave(); if (s_ground != land.steep && s_ground != land.middle && s_ground != land.flat) s_ground = land.flat; s_land = land; s_over = true; Again(); }
    public static void OtherPlace() { Leave(); s_seed++; Again(); }
    public static List<LandType> LandsOf(GroundType g) => GroundSpot.LandsOf(g, Active != null ? Active.lands : new LandType[0]);

    // The next one that is whole, round the end; null: there is none
    public static LandType Next(LandType[] all, LandType now, int by) { int n = all.Length, k = Array.IndexOf(all, now); for (int s = 1; s <= n; s++) { var l = all[((k + s * by) % n + n) % n]; if (l != null && l.Whole) return l; } return null; }

    static void Again()
    {
        s_mouseFree = Cursor.lockState != CursorLockMode.Locked; var scene = SceneManager.GetActiveScene();
#if UNITY_EDITOR
        UnityEditor.SceneManagement.EditorSceneManager.LoadSceneInPlayMode(scene.path, new LoadSceneParameters(LoadSceneMode.Single));      // it is in no build list
#else
        SceneManager.LoadScene(scene.buildIndex);
#endif
    }

    // ---- setting up ------------------------------------------------------------------------------------

    // A compile during Play empties the statics but not a component's own fields: with these the scene loads again as it was
    [SerializeField, HideInInspector] GroundType _keptGround; [SerializeField, HideInInspector] LandType _keptLand; [SerializeField, HideInInspector] bool _keptOver; [SerializeField, HideInInspector] int _keptSeed;
    void Update()
    {
        if (_freeFor > 0) { _freeFor--; Cursor.lockState = CursorLockMode.None; Cursor.visible = true; }     // the new player takes the mouse in its first frames; whoever clicked a button still needs it
        if (s_land != null || _keptLand == null) return; Active = this; s_ground = _keptGround; s_land = _keptLand; s_over = _keptOver; s_seed = _keptSeed; Again();
    }

    void Awake()
    {
        Active = this; _freeFor = s_mouseFree ? 5 : 0;
        GroundSpot.Spot spot = default; if (s_ground == null) foreach (var g in grounds) { s_land = GroundSpot.Best(g, lands, s_seed, out spot); if (s_land != null) { s_ground = g; break; } }
        if (s_land == null || s_land.world == null) { Debug.LogError("[GroundLab] No ground has a land: run Marching Cubes/Build/Ground Assets.", this); enabled = false; return; }
        if (!spot.found) spot = GroundSpot.Find(s_land.world.defaultDensity, s_land, s_ground, s_seed); Spot = spot; _keptGround = s_ground; _keptLand = s_land; _keptOver = s_over; _keptSeed = s_seed;
        MakeWorld(); Vector3 at = Where(); foreach (var n in new[] { "Player", "TargetTransform" }) { var o = GameObject.Find(n); if (o != null) o.transform.position = at; }
        _map = new LandMap(mapShader); _map.Show(s_land, s_map); gameObject.AddComponent<GroundLabPanel>();
    }

    // The land's own world, in copies as far down as its biome, whose rocks are set here. The generator, the grounds and the land are the files themselves: they are what you edit
    void MakeWorld()
    {
        _config = Instantiate(s_land.world); if (_config.plantWorld != null) { _everywhere = _config.plantWorld.species; _config.plantWorld = Instantiate(_config.plantWorld); } _world = Instantiate((BiomeDensityField)_config.defaultDensity); _biome = Instantiate(_world.biomes[0]); _world.biomes = new[] { _biome }; _config.defaultDensity = _world;
        _biome.name = s_land.Biome.name; _plants = _biome.flora ?? new PlantSpecies[0]; if (RockGround(s_land, s_over ? null : s_ground) != null) _config.enablePlants = true; SetRocks(); SetGrass();
        foreach (var m in FindObjectsByType<MCChunkManager>(FindObjectsInactive.Include, FindObjectsSortMode.None)) m.worldConfig = _config;
        foreach (var m in FindObjectsByType<PlantScatter>(FindObjectsInactive.Include, FindObjectsSortMode.None)) m.worldConfig = _config;
        foreach (var m in FindObjectsByType<TerrainGrass>(FindObjectsInactive.Include, FindObjectsSortMode.None)) m.worldConfig = _config;
    }

    // Whose rocks lie there: the ground's you look at, else those of the land's steepest ground that has some
    public static GroundType RockGround(LandType l, GroundType g) { foreach (var o in new[] { g, l.steep, l.middle, l.flat }) if (o != null && o.rocks != null) return o; return null; }

    // How many of each size: the biome's row in RockLabSetup, a canyon's for a land without one; the ground says which rock
    public static RockLabSetup.BiomeRocks RocksOf(LandType l, GroundType g)
    {
        string b = l.Biome != null ? l.Biome.name.Replace("Biome", "") : ""; var row = Array.Find(RockLabSetup.Table, r => r.biome == b); if (row.biome == null) row = Array.Find(RockLabSetup.Table, r => r.biome == "Canyon"); row.style = g.rocks.name; return row;
    }

    void SetRocks()
    {
        if (_biome == null) return; if (_config.plantWorld != null) _config.plantWorld.species = WorldPlants(_everywhere, s_plants); _biome.flora = s_plants ? _plants : new PlantSpecies[0]; var g = RockGround(s_land, s_over ? null : s_ground); _biome.rockClusters = new RockClusterSettings(); if (g == null || s_rocks < 0.05f) return;
        RockLabSetup.AddRocks(_biome, RocksOf(s_land, g), (style, size) => Array.Find(rockSets, r => r != null && r.name == style + "_" + size)); _biome.rockClusters.clusterCell /= Mathf.Sqrt(s_rocks);
    }

    public static PlantSpecies[] WorldPlants(PlantSpecies[] all, bool on) => on && all != null ? all : new PlantSpecies[0];     // those that stand in every biome
    static void SetGrass() { foreach (var g in FindObjectsByType<TerrainGrass>(FindObjectsInactive.Include, FindObjectsSortMode.None)) g.enabled = s_plants; }

    Vector3 Where() => Spot.found ? Spot.stand + Vector3.up * (s_over ? 60f : 1.1f) : new Vector3(0f, 200f, 0f);

    void Start()
    {
        // these run by themselves only when Play begins; the scene loads again with every other ground
        PlayerBootstrap.EnsurePlayer(); DesertAtmosphere.Setup(); SulfurSprings.Bootstrap();
        Player = FindFirstObjectByType<SimplePlayerController>(); if (Player == null) return; var cc = Player.GetComponent<CharacterController>(); cc.enabled = false;
        Player.transform.SetPositionAndRotation(Where(), Quaternion.Euler(0f, Spot.yaw, 0f)); cc.enabled = true; if (Player.TryGetComponent(out GravityAligner g)) g.ResetOrientation();
        Player.flyMode = s_over; Player.flySpeed = s_over ? 20f : 4f; Player.SetPitch(s_over ? 25f : 12f);
    }

    public void MapAgain() => _map?.Show(s_land, s_map);     // a colour, a hardness or a line has changed

    void OnDestroy() { _map?.Dispose(); if (Active == this) Active = null; Destroy(_biome); Destroy(_world); if (_config != null) Destroy(_config.plantWorld); Destroy(_config); }
}
