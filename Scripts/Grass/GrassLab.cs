using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// Grass test bench (Assets/Scenes/GrassLab.unity). Builds a field of rolling
// ground tiles with the exact vertex layout a MarchingChunk mesh has, feeds
// them to a GrassSystem, walks or flies the camera, and prints what the GPU is doing.
// No terrain, no streaming: only the grass is being measured.
//
//   WASD move, Shift run, Space jump, F fly (E up / Q down), mouse look
//   (click to lock the cursor, Esc frees it), G gust particles, R re-scatter, F1 stats,
//   O occluder wall (placed in front of the camera), H Hi-Z occlusion culling on/off (for measuring it),
//   B three wandering test benders (rolling spheres that trample the grass like characters; B again clears them),
//   T the thatch layer (short, dense under-grass near the camera; grass ground pass Task 2) on/off,
//   Y the straw layers (sparse tufts of dry stems, five kinds, plus the hanging-head layer: oats, reed plumes, foxtail barley = eight kinds; straws/thatch/ground pass Task 4, meadow pass Task 2) on/off,
//   U the flower layer (sparse patches of simple flowers in eight kinds near the camera; straws/thatch/ground pass Task 6) on/off,
//   I the tall-grass stands (large patches of wheat/rye/barley-like stems and a few wild oats; meadow pass Task 2) on/off,
//   P the meadow weeds (plantain and dandelion leaf rosettes, small ferns, sorrel; meadow pass Task 4) on/off,
//   J the six procedural hazel shrubs (procedural shrub plan Task 4; fixed seeds, in the meadow near the start view) and
//   the three brambles (bramble plan 2026-12-22: arching canes whose tips end just above the ground, seated on its plane) on/off,
//   K the shrub debug view: off -> colour by branch level (leaves green) -> wind response as heat -> off,
//   1-6 A/B part toggles (shrub GPU system plan, Task 2): 1 bark, 2 leaves, 3 leaf shadows, 4 bark shadows, 5 wind step,
//   6 extra cameras (off: shrubs and grass draw for the Game camera only, no Scene view / reflection),
//   7 leaf shell + volume core (shrub shell-core plan 2026-12-22; OFF by default since the user's look pass: the cores read
//   as dark clumps): on rebuilds every shrub with the species' shell + core (for comparison), off as before the plan (leaves
//   fill their volumes, no cores, the old thinning / LOD); a respawn, so a short hitch; F4 row "7 shell+core on",
//   F4 the A/B sweep (every toggle off in turn + H, round robin x3, 1 s settle + 2 s median each; table on the HUD and
//   in the log once; F4 again cancels; the toggles come back as they were; while it runs the load keys 1-6, H, R, O, B, T,
//   Y, U, I, P, J, K, F2 and F3 are ignored; Task 7 adds the rows "shrub path renderers / system mesh / system tubes"),
//   F2 freeze cull (Task 3): the grass and shrub culls keep the camera's eye, planes and Hi-Z pyramid of that moment (the
//   frozen frustum drawn in yellow); fly away to see what was drawn; F2 again releases,
//   F3 the shrub path (Task 7): six ShrubRenderers (status quo) -> one ShrubSystem with the instanced mesh bark -> the
//   ShrubSystem with the procedural tube bark -> back; 1-6, J, K and H follow whichever path draws
public class GrassLab : MonoBehaviour
{
    public GrassSettings settings;

    [Header("Ground")]
    [Tooltip("Tiles per side; each tile is one mesh and one grass slot, like a chunk.")]
    public int tilesPerSide = 9;
    public float tileSize = 16f;
    public int cellsPerTile = 16;
    public float hillHeight = 2.5f;
    public float hillScale = 45f;
    [Tooltip("Empty: GrassSettings.groundMaterial (GrassLabGround: soil near, the grass colour painted in far away), then plain URP Lit.")]
    public Material groundMaterial;
    public Color groundColor = new Color(0.14f, 0.19f, 0.09f);
    [Tooltip("Metres per texel of the baked ground coverage (GrassCoverageBake: the main layer's GrassGroundCoverage over the whole field, rebaked after every main scatter; GrassSettings.groundCoverageBake). 0.1 m resolves the clump border bands; sides are capped at 2048 texels.")]
    public float coverageTexel = GrassCoverageBake.DefaultTexel;

    [Header("Grass")]
    public float density = 60f;
    public Color grassBase = new Color(0.13f, 0.30f, 0.06f);
    public Color grassTip = new Color(0.58f, 0.74f, 0.27f);

    [Header("Wind")]
    [Tooltip("Leaves, grass bits and ribbons the gusts carry (G toggles). Empty: added on Start.")]
    public WindGustParticles gustParticles;

    [Header("Thatch layer (T)")]
    [Tooltip("The short, dense under-grass near the camera (GoT layers short grass under tall), mostly green with ~30% dry straw blades, each record drawn as two stems: a second GrassSystem. Empty: settings.underLayer (Config/GrassThatchSettings.asset).")]
    public GrassSettings thatchSettings;
    [Tooltip("Draw the thatch layer (T toggles).")]
    public bool thatchEnabled = true;
    [Tooltip("Metres. A tile gets its thatch scattered once it is within the thatch's fadeEnd + this of the eye, and gives its slot back past fadeEnd + 2 x this (so only the tiles around the camera hold thatch blades).")]
    public float thatchTileMargin = 6f;

    [Header("Straw layer (Y)")]
    [Tooltip("Sparse tufts of dry stems (wheat ears, plain reeds, foxtail heads, broken straws, timothy; the hanging-head kinds are settings.strawHeadLayer) near the camera, more where the grass is bald: a third GrassSystem in cluster mode, drawn with Materials/GrassStraw.mat. Empty: settings.strawLayer (Config/GrassStrawSettings.asset).")]
    public GrassSettings strawSettings;
    [Tooltip("Draw the straw layer (Y toggles).")]
    public bool strawsEnabled = true;
    [Tooltip("Metres, as thatchTileMargin, for the straw layer.")]
    public float strawTileMargin = 6f;

    [Header("Flower layer (U)")]
    [Tooltip("Sparse patches (0.5-1.5 m) of simple procedural flowers (daisies, buttercups, clustered violet heads, clover, dandelions and seed clocks, poppies and buds, cornflowers, yarrow) near the camera, likeliest where the grass is medium-dense: a fourth GrassSystem in patch mode, drawn with Materials/GrassFlower.mat. Empty: settings.flowerLayer (Config/GrassFlowerSettings.asset).")]
    public GrassSettings flowerSettings;
    [Tooltip("Draw the flower layer (U toggles).")]
    public bool flowersEnabled = true;
    [Tooltip("Metres, as thatchTileMargin, for the flower layer.")]
    public float flowerTileMargin = 6f;

    [Header("Tall-grass stands (I)")]
    [Tooltip("Large patches (1.5-3.2 m) of tall wheat/rye/barley-like stems and a few wild oats that cover areas like a small wild cereal field, likeliest where the grass is bald to medium: a fifth GrassSystem in patch mode, drawn with Materials/GrassStraw.mat. Empty: settings.standLayer (Config/GrassStandSettings.asset).")]
    public GrassSettings standSettings;
    [Tooltip("Draw the stands (I toggles).")]
    public bool standsEnabled = true;
    [Tooltip("Metres, as thatchTileMargin, for the stands.")]
    public float standTileMargin = 6f;

    [Header("Meadow weeds (P)")]
    [Tooltip("Low weeds in loose patches near the camera, likeliest where the grass is thin: plantain rosettes with seed spikes, dandelion leaf rosettes, small ferns, sorrel with rust-red seed panicles. A GrassSystem in patch mode drawn with Materials/GrassFlower.mat (the flower variant's weed heads). Empty: settings.weedLayer (Config/GrassWeedSettings.asset).")]
    public GrassSettings weedSettings;
    [Tooltip("Draw the weeds (P toggles).")]
    public bool weedsEnabled = true;
    [Tooltip("Metres, as thatchTileMargin, for the weeds.")]
    public float weedTileMargin = 6f;

    [Header("Hazel shrubs (J, K)")]
    [Tooltip("Six procedural shrubs (ShrubRenderer) at fixed seeds on the lab ground, grounded at the terrain height. Empty species / compute / materials: found in the Editor under Config/Shrub, Shaders/Compute and Materials (Play in the Editor); in a build assign them.")]
    public ShrubSpecies shrubSpecies;
    public ComputeShader shrubCompute;
    public Material shrubBarkMaterial;
    public Material shrubLeafMaterial;
    [Tooltip("Materials/ShrubPart.mat (_SHRUB_PART): berries and flowers of a species that has them (the brambles; bramble plan 2026-12-22 Task 3), renderers path. Empty: found in the Editor; still empty, none drawn.")]
    public Material shrubPartMaterial;
    [Tooltip("Draw the shrubs (J toggles).")]
    public bool shrubsEnabled = true;
    [Tooltip("x = bearing in degrees from the start view's forward, y = distance in metres from the start camera (z unused). Six entries; a spot on a steep slope slides outward until it is gentle.")]
    public Vector3[] shrubSpots =
    {
        new Vector3(-28f, 9f, 0f), new Vector3(22f, 12f, 0f), new Vector3(-6f, 17f, 0f),
        new Vector3(10f, 22f, 0f), new Vector3(-20f, 26f, 0f), new Vector3(34f, 31f, 0f),
    };
    [Tooltip("Steepest ground (rise over run across 1 m) a shrub may stand on.")]
    public float shrubMaxSlope = 0.22f;

    [Header("Brambles (J, K, F3 with the hazels)")]
    [Tooltip("Config/Shrub/BrambleShrub.asset (empty: found in the Editor). Drawn with the hazels' compute and materials: ShrubRenderers on the renderers path, a second ShrubSystem (one species per system) on the system paths.")]
    public ShrubSpecies brambleSpecies;
    [Tooltip("As shrubSpots (x bearing in degrees from the start view, y distance in metres), for the brambles; seed variantSeeds[i % n]. Between the hazels, clear of them by > 3 m.")]
    public Vector3[] brambleSpots =
    {
        new Vector3(-12f, 11f, 0f), new Vector3(38f, 15f, 0f), new Vector3(-34f, 19f, 0f),
    };
    [Tooltip("A bramble is seated on the least-squares plane of the ground within this radius (its canes root up to ~1.5 m out): origin on the plane, up = the plane normal. With tipClearance the bramble is then built for the real ground under it (cane tips end tipClearance above GroundHeight) and the wind keeps its segment ends above a grid of it.")]
    public float brambleGroundRadius = 1.3f;

    // Shrub GPU system plan, Task 7: the same six shrubs drawn three ways, all built at Start so F3 switches without a
    // hitch. Renderers = six ShrubRenderers (the status quo and the F3 baseline); SystemMesh / SystemTubes = one
    // ShrubSystem (six variants, six instances) with the instanced mesh bark or the procedural tube bark.
    public enum ShrubPath { Renderers, SystemMesh, SystemTubes }

    [Header("Shrub GPU system (F3)")]
    [Tooltip("Which path draws the shrubs (F3 cycles). Renderers stays the default until the user's F4 sweep (rows 'shrub path ...') says otherwise.")]
    public ShrubPath shrubPath = ShrubPath.Renderers;
    [Tooltip("Shaders/Compute/ShrubSystem.compute. Empty: found in the Editor.")]
    public ComputeShader shrubSystemCompute;
    [Tooltip("Materials/ShrubBarkInstanced.mat (_SHRUB_INSTANCED). Empty: found in the Editor.")]
    public Material shrubBarkInstancedMaterial;
    [Tooltip("Materials/ShrubLeafInstanced.mat (_SHRUB_LEAF + _SHRUB_INSTANCED). Empty: found in the Editor.")]
    public Material shrubLeafInstancedMaterial;
    [Tooltip("Materials/ShrubPartInstanced.mat (_SHRUB_PART + _SHRUB_INSTANCED): berries and flowers on the system paths. Empty: found in the Editor; still empty, none drawn.")]
    public Material shrubPartInstancedMaterial;
    [Tooltip("Materials/ShrubCore.mat (_SHRUB_CORE) / ShrubCoreInstanced.mat (+ _SHRUB_INSTANCED): the volume cores of a species built with a leaf shell (shrub shell-core plan 2026-12-22), renderers / system paths. Empty: found in the Editor; still empty, the shell's leaves draw without their cores.")]
    public Material shrubCoreMaterial;
    public Material shrubCoreInstancedMaterial;
    [Tooltip("Materials/ShrubTube.mat (_SHRUB_TUBE). Empty: found in the Editor; still empty, SystemTubes draws the mesh bark.")]
    public Material shrubTubeMaterial;
    [Tooltip("The ShrubSystem's knobs (wind distance and pool, leaf / bark LOD, Hi-Z margin, list capacities, tube drop / bin pixels). Read when the system is built (Start, or a disable / enable).")]
    public ShrubSystemSettings shrubSystemSettings = new ShrubSystemSettings();

    [Header("Camera")]
    public bool showStats = true;

    [Header("Occlusion test (O)")]
    [Tooltip("The occluder wall O drops in front of the camera: width, height, thickness (m).")]
    public Vector3 occluderSize = new Vector3(40f, 7f, 1.5f);
    [Tooltip("How far in front of the camera the wall stands (m).")]
    public float occluderDistance = 10f;

    [Header("Test benders (B)")]
    [Tooltip("Radius of the rolling test spheres (m).")]
    public float testBenderSize = 0.45f;
    [Tooltip("Their GrassBender radius (m).")]
    public float testBenderRadius = 1.0f;
    [Tooltip("Rolling speed range (m/s).")]
    public Vector2 testBenderSpeed = new Vector2(1.2f, 3.2f);
    [Tooltip("They wander within this distance of where they were dropped (m).")]
    public float testBenderRoam = 10f;

    // Same layout as ChunkMeshJob.PackedVertex / MarchingChunk.kVertexLayout.
    [StructLayout(LayoutKind.Sequential)]
    struct Vert { public Vector3 pos; public Vector3 normal; public Vector4 color; }

    static readonly VertexAttributeDescriptor[] kLayout =
    {
        new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
        new(VertexAttribute.Normal,   VertexAttributeFormat.Float32, 3),
        new(VertexAttribute.Color,    VertexAttributeFormat.Float32, 4),
    };

    static readonly string[] kSharedFloats = { "_TipYellow", "_ColorTile" };

    readonly List<Mesh> _meshes = new();
    readonly List<Transform> _tiles = new();
    readonly List<GrassSystem.Slot> _slots = new();
    GrassSystem _sys;
    // The near layers (thatch, straws): each its own system (own pool, args, property blocks) over the tiles near the eye.
    readonly NearLayer _thatch = new NearLayer(), _straws = new NearLayer(), _flowers = new NearLayer(), _stands = new NearLayer();
    // meadow pass Task 2 fix round 1: the kinds with hanging pieces are their own layers (only they pay the long strip),
    // drawn and toggled with their partners (Y straws, I stands)
    readonly NearLayer _strawHeads = new NearLayer(), _standAwns = new NearLayer();
    readonly NearLayer _weeds = new NearLayer();   // meadow pass Task 4 (P)
    Material _runtimeGround;
    GrassCoverageBake _coverage;   // the ground's baked coverage texture (rebaked with every main scatter)
    Camera _cam;
    GrassLabController _ctl;
    GameObject _occluder;
    Material _occluderMat;
    GrassBender _rigBender;   // the player's trample: a GrassBender on the camera rig

    // B: wandering spheres with a GrassBender each
    class TestBender { public Transform t; public Vector2 home; public float heading, speed, phase; }
    readonly List<TestBender> _testBenders = new();
    Material _testBenderMat;
    System.Random _testRng = new System.Random(1);
    // Median of the last 120 frames: immune to the one huge frame an Editor
    // stall or a domain reload leaves behind, unlike a running average.
    readonly float[] _frameMs = new float[120];
    int _frameCursor;
    // GPU / CPU thread times + our compute's and URP's pass samplers (shrub GPU system plan, Task 1): ticked at the end
    // of Update, printed under the HUD's first line.
    GrassLabPerf _perf;
    bool _needScatter = true;
    int _settingsVersion = int.MinValue;   // GrassSettings.version last scattered with

    public float MedianMs
    {
        get
        {
            var tmp = (float[])_frameMs.Clone();
            System.Array.Sort(tmp);
            return tmp[tmp.Length / 2];
        }
    }

    bool _started;

    // A disable/enable cycle rebuilds the ground (OnDisable destroys it) and respawns the shrubs.
    void OnEnable()
    {
        if (!_started) return;
        if (_tiles.Count == 0) BuildGround();
        ShrubBuild.ShellCoreEnabled = _tShellCore;   // OnDisable put the static back
        if (_shrubRoot == null) SpawnShrubs();
    }

    void Start()
    {
        _started = true;
        ShrubBuild.ShellCoreEnabled = _tShellCore;   // a static: key 7's state from the start (it survives a play session)
        _cam = Camera.main;
        BuildGround();
        if (_cam != null)
        {
            var ctl = _cam.GetComponent<GrassLabController>();
            if (ctl == null) ctl = _cam.gameObject.AddComponent<GrassLabController>();
            ctl.Init(GroundHeight, FieldHalfExtent);
            _ctl = ctl;
            // The player tramples through a GrassBender on the rig like every other character; its foot is eyeHeight
            // below the camera and its push fades out over the first 0.75 m above the ground (jump, fly).
            _rigBender = _cam.GetComponent<GrassBender>();
            if (_rigBender == null) _rigBender = _cam.gameObject.AddComponent<GrassBender>();
            _rigBender.groundHeight = GroundHeight;
            _rigBender.heightAboveGroundFade = 0.75f;
        }
        if (gustParticles == null) gustParticles = GetComponent<WindGustParticles>();
        if (gustParticles == null) gustParticles = gameObject.AddComponent<WindGustParticles>();
        if (settings != null) EnsureWind();
        SpawnShrubs();
    }

    // ---- hazel shrubs (J, K) ----
    readonly List<ShrubRenderer> _shrubs = new();
    ShrubSystem _shrubSystem;   // the F3 system paths (null when its compute / materials are missing)
    ShrubSystem _brambleSystem; // the brambles' system (one species per ShrubSystem); null without a bramble species

    // Every ShrubSystem the lab owns (hazel, bramble): the toggles, F3, H, K and the tick go to all of them.
    void ForSystems(System.Action<ShrubSystem> a)
    {
        if (_shrubSystem != null) a(_shrubSystem);
        if (_brambleSystem != null) a(_brambleSystem);
    }
    GameObject _shrubRoot;
    int _shrubDebug;
    float _shrubStatsAt = -10f;
    int[] _shrubCounts = new int[5];
    int[] _shrubPartCounts = new int[5];   // berries + flowers (renderers path): near, far, casters, frustum culled, occluded
    string _shrubLods = "";
    int _shrubBarkVerts, _shrubBarkCasters, _shrubSegsStepped, _shrubCamsCulled;
    // A/B part toggles (shrub GPU system plan, Task 2): keys 1-6, kept across a respawn; F4 sweeps them.
    bool _tBark = true, _tLeaves = true, _tLeafShadows = true, _tBarkShadows = true, _tWind = true, _tExtraCams = true;
    // Key 7 (shrub shell-core plan 2026-12-22): leaf shell + volume core (ShrubBuild.ShellCoreEnabled, read at build);
    // off by default (the plain build), on = the comparison.
    bool _tShellCore = false;

    // Key 7 / the F4 row: a change rebuilds every shrub (both paths) with the other build; the other toggles are kept.
    void SetShellCore(bool on)
    {
        _tShellCore = on;
        if (ShrubBuild.ShellCoreEnabled == on) return;
        ShrubBuild.ShellCoreEnabled = on;
        if (_shrubRoot == null) return;
        DestroyShrubs();
        SpawnShrubs();
    }

    // Keys 1-6 -> every shrub (and 6 -> the grass systems' drawCamera, applied each frame in Update / NearLayer.Update).
    // Both shrub paths get them (the inactive one does not draw), so F3 switches with the toggles as they are; the
    // ShrubSystem reads 6 from the same static (ShrubRenderer.ExtraCameras).
    void ApplyShrubToggles()
    {
        ShrubRenderer.ExtraCameras = _tExtraCams;
        foreach (var s in _shrubs) if (s != null) ApplyShrubToggles(s);
        ForSystems(sys =>
        {
            sys.drawBark = _tBark;
            sys.drawLeaves = _tLeaves;
            sys.leafShadows = _tLeafShadows;
            sys.barkShadows = _tBarkShadows;
            sys.windStep = _tWind;
        });
    }

    void ApplyShrubToggles(ShrubRenderer s)
    {
        s.drawBark = _tBark;
        s.drawLeaves = _tLeaves;
        s.leafShadows = _tLeafShadows;
        s.barkShadows = _tBarkShadows;
        s.windStep = _tWind;
    }

    // F3 / J: only the selected path draws (inactive renderers and an inactive system get drawEnabled = false: no wind
    // step, no cull, no draws; their buffers stay, so switching back is instant).
    bool SystemPath => shrubPath != ShrubPath.Renderers;

    void ApplyShrubPath()
    {
        bool renderers = shrubsEnabled && !SystemPath;
        foreach (var s in _shrubs) if (s != null) s.drawEnabled = renderers;
        ForSystems(sys =>
        {
            sys.drawEnabled = shrubsEnabled && SystemPath;
            sys.barkMode = shrubPath == ShrubPath.SystemTubes ? ShrubSystem.BarkMode.Tubes : ShrubSystem.BarkMode.Mesh;
        });
    }

    void SetShrubPath(ShrubPath p)
    {
        shrubPath = p;
        ApplyShrubPath();
    }

    static string PathName(ShrubPath p) => p == ShrubPath.Renderers ? "renderers" : p == ShrubPath.SystemMesh ? "system mesh bark" : "system tubes";

    // H: Hi-Z occlusion of the grass and the shrubs (the near layers follow _sys every frame).
    bool OcclusionOn => _sys != null ? _sys.occlusionEnabled
        : _shrubSystem != null ? _shrubSystem.occlusionCulling
        : _shrubs.Count == 0 || _shrubs[0] == null || _shrubs[0].occlusionCulling;

    void SetOcclusion(bool on)
    {
        if (_sys != null) _sys.occlusionEnabled = on;
        foreach (var s in _shrubs) if (s != null) s.occlusionCulling = on;   // the O wall measures both
        ForSystems(sys => sys.occlusionCulling = on);
    }

    void SetToggles(bool bark, bool leaves, bool leafShadows, bool barkShadows, bool wind, bool extraCams)
    {
        _tBark = bark; _tLeaves = leaves; _tLeafShadows = leafShadows; _tBarkShadows = barkShadows; _tWind = wind; _tExtraCams = extraCams;
        ApplyShrubToggles();
    }

    // Task 4: the per-blade Hi-Z test's override on every grass system (the near layers copy _sys's each frame); null =
    // each layer's GrassSettings.bladeOcclusion.
    void SetBladeOcclusion(bool? on)
    {
        if (_sys != null) _sys.bladeOcclusionOverride = on;
    }

    // The F4 rows: every part on (the base row), then one part off per row, then Hi-Z occlusion off, then the per-blade
    // test on / off over the slot test (Task 4: the cheaper of the two at all four views becomes bladeOcclusion's default),
    // then the three shrub paths (Task 7: a system path becomes the default only if its row is <= "shrub path renderers"
    // at all four views). The other rows run on the path selected when F4 was pressed.
    List<GrassLabPerf.SweepConfig> BuildSweepConfigs(ShrubPath basePath, bool baseShellCore = false)
    {
        var list = new List<GrassLabPerf.SweepConfig>(14);
        void Add(string name, bool bark, bool leaves, bool leafSh, bool barkSh, bool wind, bool cams, bool occ, bool? blade = null, ShrubPath? path = null, bool? shellCore = null)
        {
            ShrubPath p = path ?? basePath;
            bool sc = shellCore ?? baseShellCore;
            list.Add(new GrassLabPerf.SweepConfig { name = name, apply = () => { SetShellCore(sc); SetToggles(bark, leaves, leafSh, barkSh, wind, cams); SetOcclusion(occ); SetBladeOcclusion(blade); SetShrubPath(p); } });
        }
        Add("all on",            true,  true,  true,  true,  true,  true,  true);
        Add("1 bark off",        false, true,  true,  true,  true,  true,  true);
        Add("2 leaves off",      true,  false, true,  true,  true,  true,  true);
        Add("3 leaf shadows off", true, true,  false, true,  true,  true,  true);
        Add("4 bark shadows off", true, true,  true,  false, true,  true,  true);
        Add("5 wind off",        true,  true,  true,  true,  false, true,  true);
        Add("6 extra cameras off", true, true, true,  true,  true,  false, true);
        Add("H occlusion off",   true,  true,  true,  true,  true,  true,  false);
        Add("blade occlusion on",  true, true, true,  true,  true,  true,  true,  true);
        Add("blade occlusion off", true, true, true,  true,  true,  true,  true,  false);
        Add("shrub path renderers",   true, true, true, true, true, true, true, null, ShrubPath.Renderers);
        Add("shrub path system mesh", true, true, true, true, true, true, true, null, ShrubPath.SystemMesh);
        Add("shrub path system tubes", true, true, true, true, true, true, true, null, ShrubPath.SystemTubes);
        // shrub shell-core plan 2026-12-22: shell + core (the comparison) against "all on" with the plain build, the default
        // (a rebuild: the 1 s settle absorbs the respawn hitch)
        Add("7 shell+core on", true, true, true, true, true, true, true, null, null, true);
        return list;
    }

    void ToggleSweep()
    {
        _perf ??= new GrassLabPerf();
        if (_perf.Sweeping) { _perf.CancelSweep(); return; }
        // Task 3 review: the sweep measures the live view, so F4 releases an F2 freeze first (a frozen cull would time
        // the frozen eye's work at every view).
        ReleaseFreezeCull();
        bool b = _tBark, l = _tLeaves, ls = _tLeafShadows, bs = _tBarkShadows, w = _tWind, c = _tExtraCams, occ = OcclusionOn;
        bool? blade = _sys != null ? _sys.bladeOcclusionOverride : null;
        ShrubPath path = shrubPath;
        bool shell = _tShellCore;
        _perf.StartSweep(BuildSweepConfigs(path, shell), () => { SetShellCore(shell); SetToggles(b, l, ls, bs, w, c); SetOcclusion(occ); SetBladeOcclusion(blade); SetShrubPath(path); });
    }

    static string OnOff(bool v) => v ? "on" : "off";

    // ---- F2 freeze cull (shrub GPU system plan, Task 3): the grass and shrub culls keep _cam's view; fly out and look ----
    bool _frozeCull;   // this lab froze PlantCullFreeze (so only it releases it)
    Material _freezeLineMat;
    readonly Vector3[] _freezeCorners = new Vector3[8];

    void ToggleFreezeCull()
    {
        if (_frozeCull) { ReleaseFreezeCull(); return; }
        PlantCullFreeze.Freeze(_cam);
        _frozeCull = PlantCullFreeze.Active;
        if (_frozeCull) RenderPipelineManager.endCameraRendering += DrawFrozenFrustum;
    }

    void ReleaseFreezeCull()
    {
        if (!_frozeCull) return;
        _frozeCull = false;
        RenderPipelineManager.endCameraRendering -= DrawFrozenFrustum;
        if (PlantCullFreeze.Camera == _cam) PlantCullFreeze.Release();
    }

    // The frozen frustum's 12 edges as GL lines, over every Game / Scene view camera's finished frame (no depth test).
    void DrawFrozenFrustum(ScriptableRenderContext ctx, Camera cam)
    {
        if (!PlantCullFreeze.Active || cam == null) return;
        if (cam.cameraType != CameraType.Game && cam.cameraType != CameraType.SceneView) return;
        if (_freezeLineMat == null)
        {
            var sh = Shader.Find("Hidden/Internal-Colored");
            if (sh == null) return;
            _freezeLineMat = new Material(sh) { hideFlags = HideFlags.HideAndDontSave };
            _freezeLineMat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            _freezeLineMat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            _freezeLineMat.SetInt("_Cull", (int)CullMode.Off);
            _freezeLineMat.SetInt("_ZWrite", 0);
            _freezeLineMat.SetInt("_ZTest", (int)CompareFunction.Always);
        }
        PlantCullFreeze.FrustumCorners(_freezeCorners);
        GL.PushMatrix();
        GL.LoadProjectionMatrix(cam.projectionMatrix);
        GL.modelview = cam.worldToCameraMatrix;
        _freezeLineMat.SetPass(0);
        GL.Begin(GL.LINES);
        GL.Color(new Color(1f, 0.85f, 0.1f, 0.9f));
        for (int i = 0; i < 4; i++)
        {
            int j = (i + 1) & 3;
            GL.Vertex(_freezeCorners[i]); GL.Vertex(_freezeCorners[j]);           // near rectangle
            GL.Vertex(_freezeCorners[4 + i]); GL.Vertex(_freezeCorners[4 + j]);   // far rectangle
            GL.Vertex(_freezeCorners[i]); GL.Vertex(_freezeCorners[4 + i]);       // side edge
        }
        GL.End();
        GL.PopMatrix();
    }

    void FillShrubDefaults()
    {
#if UNITY_EDITOR
        const string root = "Assets/TerrainGen/";
        if (shrubSpecies == null) shrubSpecies = UnityEditor.AssetDatabase.LoadAssetAtPath<ShrubSpecies>(root + "Config/Shrub/HazelShrub.asset");
        if (shrubCompute == null) shrubCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(root + "Shaders/Compute/ShrubWind.compute");
        if (shrubBarkMaterial == null) shrubBarkMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(root + "Materials/ShrubBark.mat");
        if (shrubLeafMaterial == null) shrubLeafMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(root + "Materials/ShrubLeaf.mat");
        // the ShrubSystem paths (F3)
        if (shrubSystemCompute == null) shrubSystemCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(root + "Shaders/Compute/ShrubSystem.compute");
        if (shrubBarkInstancedMaterial == null) shrubBarkInstancedMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(root + "Materials/ShrubBarkInstanced.mat");
        if (shrubLeafInstancedMaterial == null) shrubLeafInstancedMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(root + "Materials/ShrubLeafInstanced.mat");
        if (shrubTubeMaterial == null) shrubTubeMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(root + "Materials/ShrubTube.mat");
        if (brambleSpecies == null) brambleSpecies = UnityEditor.AssetDatabase.LoadAssetAtPath<ShrubSpecies>(root + "Config/Shrub/BrambleShrub.asset");
        if (shrubPartMaterial == null) shrubPartMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(root + "Materials/ShrubPart.mat");
        if (shrubPartInstancedMaterial == null) shrubPartInstancedMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(root + "Materials/ShrubPartInstanced.mat");
        if (shrubCoreMaterial == null) shrubCoreMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(root + "Materials/ShrubCore.mat");
        if (shrubCoreInstancedMaterial == null) shrubCoreInstancedMaterial = UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(root + "Materials/ShrubCoreInstanced.mat");
#endif
    }

    // Spot i of shrubSpots: along its bearing from the start view at its distance, at the terrain height; a steep spot
    // slides outward in 1.5 m steps, then the field-edge clamp. False (with a warning) when it still stands too steep or
    // was clamped; pos is set either way.
    bool ShrubSpot(int i, Vector3 o, Vector3 fwd, out Vector3 pos) => ShrubSpot(shrubSpots, i, o, fwd, out pos);

    bool ShrubSpot(Vector3[] spots, int i, Vector3 o, Vector3 fwd, out Vector3 pos)
    {
        float half = FieldHalfExtent - 4f;
        float ang = spots[i].x, dist = spots[i].y;
        Vector3 dir = Quaternion.Euler(0f, ang, 0f) * fwd;
        float x = o.x, z = o.z;
        for (int tries = 0; tries < 10; tries++)
        {
            x = o.x + dir.x * dist;
            z = o.z + dir.z * dist;
            float gx = GroundHeight(x + 1f, z) - GroundHeight(x - 1f, z), gz = GroundHeight(x, z + 1f) - GroundHeight(x, z - 1f);
            if (Mathf.Sqrt(gx * gx + gz * gz) * 0.5f <= shrubMaxSlope) break;
            dist += 1.5f;
        }
        float cx = Mathf.Clamp(x, -half, half), cz = Mathf.Clamp(z, -half, half);
        bool clamped = cx != x || cz != z;
        x = cx; z = cz;
        float sx = GroundHeight(x + 1f, z) - GroundHeight(x - 1f, z), sz = GroundHeight(x, z + 1f) - GroundHeight(x, z - 1f);
        float slope = Mathf.Sqrt(sx * sx + sz * sz) * 0.5f;
        pos = new Vector3(x, GroundHeight(x, z), z);
        if (slope > shrubMaxSlope || clamped)
        {
            Debug.LogWarning($"GrassLab: {(spots == brambleSpots ? "bramble" : "shrub")} {i} stands on a slope of {slope:F2} (max {shrubMaxSlope:F2}){(clamped ? " after the field-edge clamp" : "")}; adjust {(spots == brambleSpots ? "brambleSpots" : "shrubSpots")}.", this);
            return false;
        }
        return true;
    }

    // Both shrub paths are built here (F3 switches without a hitch): six ShrubRenderers (one per spot, seed
    // variantSeeds[i % n]) and one ShrubSystem (one variant per seed, one instance per spot at the same place, identity
    // rotation, scale 1). Only the path shrubPath selects draws.
    void SpawnShrubs()
    {
        FillShrubDefaults();
        if (_cam == null || shrubSpecies == null)
        {
            Debug.LogWarning("GrassLab: shrubs need a species (none found).", this);
            return;
        }
        bool renderers = shrubCompute != null && shrubBarkMaterial != null && shrubLeafMaterial != null;
        bool system = shrubSystemCompute != null && shrubBarkInstancedMaterial != null && shrubLeafInstancedMaterial != null;
        if (!renderers) Debug.LogWarning("GrassLab: the ShrubRenderer path (F3 renderers) needs ShrubWind.compute, ShrubBark.mat and ShrubLeaf.mat (not found).", this);
        if (!system) Debug.LogWarning("GrassLab: the ShrubSystem paths (F3 system mesh / tubes) need ShrubSystem.compute, ShrubBarkInstanced.mat and ShrubLeafInstanced.mat (not found).", this);
        if (!renderers && !system) return;
        Vector3 o = _cam.transform.position;
        Vector3 fwd = _cam.transform.forward;
        fwd.y = 0f;
        fwd = fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
        _shrubRoot = new GameObject("GrassLabShrubs");
        _shrubRoot.transform.SetParent(transform, false);
        var seeds = shrubSpecies.variantSeeds != null && shrubSpecies.variantSeeds.Length > 0 ? shrubSpecies.variantSeeds : new[] { 23u };
        int[] variantOfSeed = null;
        if (system)
        {
            _shrubSystem = new ShrubSystem(shrubSpecies, shrubSystemCompute, shrubBarkInstancedMaterial, shrubLeafInstancedMaterial,
                                           shrubTubeMaterial, shrubSystemSettings);
            _shrubSystem.coreMaterial = shrubCoreInstancedMaterial;   // volume cores (shrub shell-core plan 2026-12-22)
            variantOfSeed = new int[seeds.Length];
            for (int k = 0; k < seeds.Length; k++) variantOfSeed[k] = _shrubSystem.AddVariant(seeds[k]);   // variants before instances
            _shrubSystem.statsCamera = _cam;                                 // stats and wind slots from the Game camera
            _shrubSystem.debugView = _shrubDebug;
            if (_sys != null) _shrubSystem.occlusionCulling = _sys.occlusionEnabled;
        }
        for (int i = 0; i < shrubSpots.Length; i++)
        {
            ShrubSpot(i, o, fwd, out Vector3 pos);
            if (renderers)
            {
                var go = new GameObject("Shrub" + i);
                go.transform.SetParent(_shrubRoot.transform, false);
                go.transform.position = pos;
                go.SetActive(false);   // so the fields are set before OnEnable builds
                var sr = go.AddComponent<ShrubRenderer>();
                sr.species = shrubSpecies;
                sr.seed = seeds[i % seeds.Length];
                sr.windCompute = shrubCompute;
                sr.barkMaterial = shrubBarkMaterial;
                sr.leafMaterial = shrubLeafMaterial;
                sr.coreMaterial = shrubCoreMaterial;                             // volume cores (shell-core plan)
                sr.drawEnabled = shrubsEnabled && !SystemPath;
                sr.debugView = _shrubDebug;                                      // keep K and H across a respawn
                if (_sys != null) sr.occlusionCulling = _sys.occlusionEnabled;
                sr.statsCamera = _cam;                                           // stats from the Game camera's cull only
                ApplyShrubToggles(sr);                                           // keep 1-5 across a respawn
                go.SetActive(true);
                _shrubs.Add(sr);
            }
            if (system)
            {
                int v = variantOfSeed[i % seeds.Length];
                if (v >= 0) _shrubSystem.AddInstance(v, pos, Quaternion.identity, 1f);
            }
        }
        SpawnBrambles(renderers, system, o, fwd);
        ApplyShrubToggles();
        ApplyShrubPath();
    }

    // The brambles (bramble plan 2026-12-22): the same two paths as the hazels, a ShrubRenderer per spot (in _shrubs, so
    // every key reaches them) and a second ShrubSystem. Each is seated on the ground plane under its footprint
    // (ShrubGround). Ground-aware tips (tipClearance > 0, Task 2): every bramble is built for the lab ground under it
    // (ShrubGround.ObjectGround: its cane tips end tipClearance above GroundHeight), so the system gets one variant per
    // spot (seeds still variantSeeds[i % n]) and each instance its own ground grid for the wind's tip clamp; the
    // renderers look the ground up themselves (ShrubRenderer.groundHeight). Without tipClearance: buried tips, shared
    // variants per seed (the earlier behaviour).
    void SpawnBrambles(bool renderers, bool system, Vector3 o, Vector3 fwd)
    {
        if (brambleSpecies == null || brambleSpots == null || brambleSpots.Length == 0) return;
        var seeds = brambleSpecies.variantSeeds != null && brambleSpecies.variantSeeds.Length > 0 ? brambleSpecies.variantSeeds : new[] { 5u };
        bool groundTips = brambleSpecies.build != null && brambleSpecies.build.rootCaneTips && brambleSpecies.build.tipClearance > 0f;
        int n = brambleSpots.Length;
        var pos = new Vector3[n];
        var tilt = new Quaternion[n];
        for (int i = 0; i < n; i++)
        {
            ShrubSpot(brambleSpots, i, o, fwd, out Vector3 spot);
            ShrubGround.FitPlane(GroundHeight, spot.x, spot.z, brambleGroundRadius, 8, out float y0, out Vector3 nrm);
            pos[i] = new Vector3(spot.x, y0, spot.z);
            tilt[i] = ShrubGround.TiltTo(nrm);
        }
        int[] variantOf = null;
        if (system)
        {
            _brambleSystem = new ShrubSystem(brambleSpecies, shrubSystemCompute, shrubBarkInstancedMaterial, shrubLeafInstancedMaterial,
                                             shrubTubeMaterial, shrubSystemSettings);
            _brambleSystem.partMaterial = shrubPartInstancedMaterial;   // berries and flowers (bramble plan 2026-12-22 Task 3)
            _brambleSystem.coreMaterial = shrubCoreInstancedMaterial;   // volume cores (shrub shell-core plan 2026-12-22)
            variantOf = new int[n];
            if (groundTips)
                for (int i = 0; i < n; i++)
                    variantOf[i] = _brambleSystem.AddVariant(seeds[i % seeds.Length], ShrubGround.ObjectGround(GroundHeight, pos[i], tilt[i], 1f));
            else
            {
                var variantOfSeed = new int[seeds.Length];
                for (int k = 0; k < seeds.Length; k++) variantOfSeed[k] = _brambleSystem.AddVariant(seeds[k]);
                for (int i = 0; i < n; i++) variantOf[i] = variantOfSeed[i % seeds.Length];
            }
            _brambleSystem.statsCamera = _cam;
            _brambleSystem.debugView = _shrubDebug;
            if (_sys != null) _brambleSystem.occlusionCulling = _sys.occlusionEnabled;
        }
        for (int i = 0; i < n; i++)
        {
            if (renderers)
            {
                var go = new GameObject("Bramble" + i);
                go.transform.SetParent(_shrubRoot.transform, false);
                go.transform.SetPositionAndRotation(pos[i], tilt[i]);
                go.SetActive(false);   // so the fields are set before OnEnable builds
                var sr = go.AddComponent<ShrubRenderer>();
                sr.species = brambleSpecies;
                sr.seed = seeds[i % seeds.Length];
                sr.groundHeight = GroundHeight;
                sr.windCompute = shrubCompute;
                sr.barkMaterial = shrubBarkMaterial;
                sr.leafMaterial = shrubLeafMaterial;
                sr.partMaterial = shrubPartMaterial;   // berries and flowers
                sr.coreMaterial = shrubCoreMaterial;   // volume cores
                sr.drawEnabled = shrubsEnabled && !SystemPath;
                sr.debugView = _shrubDebug;
                if (_sys != null) sr.occlusionCulling = _sys.occlusionEnabled;
                sr.statsCamera = _cam;
                ApplyShrubToggles(sr);
                go.SetActive(true);
                _shrubs.Add(sr);
            }
            if (system)
            {
                int v = variantOf[i];
                if (v >= 0) _brambleSystem.AddInstance(v, pos[i], tilt[i], 1f, GroundHeight);
            }
        }
    }

    void DestroyShrubs()
    {
        if (_shrubRoot != null) Destroy(_shrubRoot);
        _shrubRoot = null;
        _shrubs.Clear();
        _shrubSystem?.Dispose(); _shrubSystem = null;
        _brambleSystem?.Dispose(); _brambleSystem = null;
    }

    // The ShrubSystem's wind step, once a frame after every Update (ShrubRenderer steps in its own LateUpdate). Inactive
    // (drawEnabled false) it returns at once.
    void LateUpdate()
    {
        _shrubSystem?.Tick(Time.deltaTime);
        _brambleSystem?.Tick(Time.deltaTime);
    }

    void UpdateShrubs()
    {
        if (_shrubRoot == null) return;
        bool sweeping = Sweeping;   // F4 running: J, K and F3 (load changes) are ignored
        if (Input.GetKeyDown(KeyCode.J) && !sweeping)
        {
            shrubsEnabled = !shrubsEnabled;
            ApplyShrubPath();   // buffers and meshes stay: no rebuild hitch
        }
        ForSystems(sys => sys.collectStats = showStats);   // no stats copies / readbacks with the HUD off
        if (Input.GetKeyDown(KeyCode.F3) && !sweeping)
            SetShrubPath((ShrubPath)(((int)shrubPath + 1) % 3));
        if (Input.GetKeyDown(KeyCode.K) && !sweeping)
        {
            _shrubDebug = (_shrubDebug + 1) % 3;
            foreach (var s in _shrubs) if (s != null) s.debugView = _shrubDebug;
            ForSystems(sys => sys.debugView = _shrubDebug);
        }
        // stats: a few small GPU readbacks, twice a second and only while the HUD is up (all from the Game camera:
        // statsCamera = _cam). Only the renderer path is read here; the ShrubSystem reads its own back in Tick.
        if (showStats && shrubsEnabled && !SystemPath && Time.unscaledTime - _shrubStatsAt > 0.5f)
        {
            _shrubStatsAt = Time.unscaledTime;
            System.Array.Clear(_shrubCounts, 0, _shrubCounts.Length);
            System.Array.Clear(_shrubPartCounts, 0, _shrubPartCounts.Length);
            _shrubBarkVerts = _shrubBarkCasters = _shrubSegsStepped = 0;
            var lods = new System.Text.StringBuilder();
            foreach (var s in _shrubs)
            {
                if (s == null) continue;
                var c = s.ReadCounts();
                if (c != null) for (int i = 0; i < c.Length; i++) _shrubCounts[i] += c[i];
                var pc = s.ReadPartCounts();
                if (pc != null) for (int i = 0; i < pc.Length; i++) _shrubPartCounts[i] += pc[i];
                lods.Append(lods.Length > 0 ? "," : "").Append(s.BarkLod0);
                _shrubBarkVerts += s.BarkVertsSubmitted;
                _shrubBarkCasters += s.BarkShadowCasters;
                _shrubSegsStepped += s.SegmentsStepped;
            }
            _shrubLods = lods.ToString();
            _shrubCamsCulled = ShrubRenderer.CamerasCulled;
        }
    }

    // 1-6: A/B part toggles (ignored while the F4 sweep drives them). Works without shrubs (6 also drives the grass).
    void UpdateToggleKeys()
    {
        if (_perf != null && _perf.Sweeping) return;
        bool changed = true;
        if (Input.GetKeyDown(KeyCode.Alpha1)) _tBark = !_tBark;
        else if (Input.GetKeyDown(KeyCode.Alpha2)) _tLeaves = !_tLeaves;
        else if (Input.GetKeyDown(KeyCode.Alpha3)) _tLeafShadows = !_tLeafShadows;
        else if (Input.GetKeyDown(KeyCode.Alpha4)) _tBarkShadows = !_tBarkShadows;
        else if (Input.GetKeyDown(KeyCode.Alpha5)) _tWind = !_tWind;
        else if (Input.GetKeyDown(KeyCode.Alpha6)) _tExtraCams = !_tExtraCams;
        else if (Input.GetKeyDown(KeyCode.Alpha7)) { SetShellCore(!_tShellCore); changed = false; }   // rebuilds the shrubs
        else changed = false;
        if (changed) ApplyShrubToggles();
        ShrubRenderer.ExtraCameras = _tExtraCams;   // a static: re-asserted every frame (OnDisable puts it back to true)
    }

    string ToggleLine() =>
        $"toggles: 1 bark {OnOff(_tBark)}  2 leaves {OnOff(_tLeaves)}  3 leaf shadows {OnOff(_tLeafShadows)}  4 bark shadows {OnOff(_tBarkShadows)}  5 wind {OnOff(_tWind)}  6 extra cameras {OnOff(_tExtraCams)}  7 shell+core {OnOff(_tShellCore)}  F4 sweep{(_perf != null && _perf.Sweeping ? " (running, F4 cancels)" : "")}";

    string ShrubStats()
    {
        if (!shrubsEnabled) return $"shrubs off (J), path {PathName(shrubPath)} (F3)";
        if (SystemPath) return ShrubSystemStatsLine();
        if (_shrubs.Count == 0) return "shrubs, path renderers (F3): none built (species / ShrubWind.compute / materials missing)";
        int built = 0, tris = 0;
        foreach (var s in _shrubs)
        {
            var dt = s != null ? s.Data : null;
            if (dt == null) continue;
            built += dt.Leaves.Length;
            if (dt.Bark != null) tris += (int)(dt.Bark.GetIndexCount(0) / 3);
        }
        string[] dbg = { "off", "branch level", "wind response" };
        string leaves = _tLeaves
            ? $"leaves built {built:N0} -> drawn near {_shrubCounts[0]:N0} / far {_shrubCounts[1]:N0}, frustum culled {_shrubCounts[3]:N0}, occluded {_shrubCounts[4]:N0}"
            : $"leaves built {built:N0}, not culled or drawn (2)";
        string leafCasters = !_tLeaves ? "0 (leaves off)" : !_tLeafShadows ? "0 (3 off)" : _shrubCounts[2].ToString("N0");
        string bark = _tBark ? $"bark verts submitted {_shrubBarkVerts:N0}" : "bark off (1)";
        int berries = 0, flowers = 0;
        foreach (var s in _shrubs) if (s != null && s.Data != null && s.partMaterial != null) { berries += s.Data.BerryCount; flowers += s.Data.FlowerCount; }
        string parts = berries + flowers == 0 ? "" : _tLeaves
            ? $"   berries {berries} + flowers {flowers} -> drawn near {_shrubPartCounts[0]:N0} / far {_shrubPartCounts[1]:N0}, casters {_shrubPartCounts[2]:N0}, frustum culled {_shrubPartCounts[3]:N0}, occluded {_shrubPartCounts[4]:N0}\n"
            : $"   berries {berries} + flowers {flowers}, not drawn (2)\n";
        return $"shrubs on (J), path renderers (F3): {_shrubs.Count}, {leaves}   {bark}, LOD per shrub [{_shrubLods}] (LOD0 {tris:N0} tris total)\n" + parts +
               $"   shadow casters: leaves {leafCasters}, bark meshes {_shrubBarkCasters}   wind {OnOff(_tWind)}, {_shrubSegsStepped:N0} segments stepped   cameras culled {_shrubCamsCulled}   occlusion {(_shrubs[0] != null && _shrubs[0].occlusionCulling ? "on" : "off")} (H)   debug (K): {dbg[_shrubDebug]}";
    }

    // F3 system paths: the ShrubSystem's own stats (Game camera's cull, read back twice a second in Tick).
    string ShrubSystemStatsLine()
    {
        string path = PathName(shrubPath);
        if (_shrubSystem == null) return $"shrubs, path {path} (F3): no ShrubSystem (ShrubSystem.compute / ShrubBarkInstanced.mat / ShrubLeafInstanced.mat missing)";
        var st = _shrubSystem.Stats;
        if (!st.valid) return $"shrubs on (J), path {path} (F3): {_shrubSystem.InstanceCount} instances, waiting for the first stats readback";
        string[] dbg = { "off", "branch level", "wind response" };
        bool tubes = shrubPath == ShrubPath.SystemTubes;
        string tubeNote = tubes && (shrubTubeMaterial == null || shrubSystemSettings == null || shrubSystemSettings.tubeListCapacity <= 0)
            ? " (no ShrubTube.mat / tube lists: mesh bark drawn)" : "";
        string leaves = _tLeaves
            ? $"leaves drawn near {st.leavesNear:N0} / far {st.leavesFar:N0}, frustum culled {st.leavesFrustum:N0}, occluded {st.leavesOccluded:N0}"
            : "leaves not culled or drawn (2)";
        string bark = !_tBark ? "bark off (1)"
            : tubes && tubeNote.Length == 0
                ? $"tubes drawn bin0/1/2 {st.tubesBin0:N0}/{st.tubesBin1:N0}/{st.tubesBin2:N0}, frustum culled {st.tubesFrustum:N0}, occluded {st.tubesOccluded:N0}"
                : $"bark instances drawn {st.barkInstancesDrawn}, shadow-only {st.barkShadowOnlyDrawn}";
        string leafCasters = !_tLeaves ? "0 (leaves off)" : !_tLeafShadows ? "0 (3 off)" : st.leavesShadow.ToString("N0");
        string barkCasters = tubes && tubeNote.Length == 0 ? $"tube strands {st.tubesShadow:N0}" : $"shadow-only bark instances {st.barkShadowOnlyDrawn}";
        // the brambles' own system, one line under the header (bramble plan 2026-12-22)
        string brambles = _brambleSystem == null ? "" : _brambleSystem.Stats.valid
            ? $"   brambles (own system): instances {_brambleSystem.Stats.instances}, visible {_brambleSystem.Stats.instancesVisible}, leaves near/far {_brambleSystem.Stats.leavesNear:N0}/{_brambleSystem.Stats.leavesFar:N0}, berries {_brambleSystem.BerryCount} + flowers {_brambleSystem.FlowerCount} drawn near/far {_brambleSystem.Stats.partsNear:N0}/{_brambleSystem.Stats.partsFar:N0} (casters {_brambleSystem.Stats.partsShadow:N0}, list {_brambleSystem.Stats.partListFull * 100f:F0}%), slots {_brambleSystem.WindSlotsActive}\n"
            : $"   brambles (own system): {_brambleSystem.InstanceCount} instances, waiting for stats\n";
        return $"shrubs on (J), path {path} (F3){tubeNote}: instances {st.instances}, visible {st.instancesVisible}, frustum culled {st.instancesFrustum}, occluded {st.instancesOccluded}, shadow only {st.instancesShadowOnly}\n" + brambles +
               $"   parts: {leaves}   {bark}   bark verts submitted {st.barkVertsSubmitted:N0}\n" +
               $"   shadow casters: leaves {leafCasters}, {barkCasters}   wind {OnOff(_tWind)}, slots {_shrubSystem.WindSlotsActive}, {_shrubSystem.SegmentsStepped:N0} segments stepped   lists full: leaf {st.leafListFull * 100f:F0}%  bark {st.barkListFull * 100f:F0}%  tube {st.tubeListFull * 100f:F0}%   occlusion {OnOff(_shrubSystem.occlusionCulling)} (H)   debug (K): {dbg[Mathf.Clamp(_shrubDebug, 0, 2)]}";
    }

    void OnDisable()
    {
        _perf?.Dispose(); _perf = null;   // a running sweep is cancelled (toggles restored)
        ReleaseFreezeCull();   // F2: live culls and the Hi-Z freshness rule back
        if (_freezeLineMat != null) { Destroy(_freezeLineMat); _freezeLineMat = null; }
        ShrubRenderer.ExtraCameras = true;   // the static outlives the lab: leave other scenes' shrubs drawing everywhere
        DestroyShrubs();
        ShrubBuild.ShellCoreEnabled = false; // key 7's static too: other scenes build their shrubs with the default (no shell)
        _sys?.Dispose(); _sys = null;
        _coverage?.Dispose(); _coverage = null;
        _thatch.Dispose();
        _straws.Dispose();
        _flowers.Dispose();
        _stands.Dispose();
        _strawHeads.Dispose();
        _standAwns.Dispose();
        _weeds.Dispose();
        _slots.Clear();
        foreach (var m in _meshes) if (m != null) Destroy(m);
        _meshes.Clear();
        foreach (var t in _tiles) if (t != null) Destroy(t.gameObject);
        _tiles.Clear();
        if (_runtimeGround != null) Destroy(_runtimeGround);
        if (_occluder != null) Destroy(_occluder);
        if (_occluderMat != null) Destroy(_occluderMat);
        ClearTestBenders();
        if (_testBenderMat != null) Destroy(_testBenderMat);
    }

    // B: three spheres dropped in front of the camera that roll around on their own, each a GrassBender, so trampling
    // by characters other than the player can be seen. Pressing B again removes them.
    void ToggleTestBenders()
    {
        if (_testBenders.Count > 0) { ClearTestBenders(); return; }
        if (_cam == null) return;
        Vector3 fwd = _cam.transform.forward;
        fwd.y = 0f;
        fwd = fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
        Vector3 c = _cam.transform.position + fwd * 8f;
        if (_testBenderMat == null)
        {
            var sh = Shader.Find("MarchingCubes/Sky Lit") ?? Shader.Find("Universal Render Pipeline/Lit");
            if (sh != null) { _testBenderMat = new Material(sh) { color = new Color(0.62f, 0.22f, 0.16f) }; _testBenderMat.SetFloat("_Smoothness", 0.3f); }
        }
        float R() => (float)_testRng.NextDouble();
        for (int i = 0; i < 3; i++)
        {
            float a = i * 2.0944f + R();
            var home = new Vector2(c.x + Mathf.Cos(a) * 2.5f, c.z + Mathf.Sin(a) * 2.5f);
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = "GrassLabTestBender" + i;
            var col = go.GetComponent<Collider>();
            if (col != null) Destroy(col);
            go.transform.localScale = Vector3.one * (2f * testBenderSize);
            go.transform.position = new Vector3(home.x, GroundHeight(home.x, home.y) + testBenderSize, home.y);
            if (_testBenderMat != null) go.GetComponent<MeshRenderer>().sharedMaterial = _testBenderMat;
            var b = go.AddComponent<GrassBender>();
            b.radius = testBenderRadius;
            b.footOffset = testBenderSize;
            b.groundHeight = GroundHeight;
            _testBenders.Add(new TestBender
            {
                t = go.transform, home = home, heading = R() * 6.2832f,
                speed = Mathf.Lerp(testBenderSpeed.x, testBenderSpeed.y, R()), phase = R() * 100f,
            });
        }
    }

    void ClearTestBenders()
    {
        foreach (var tb in _testBenders) if (tb.t != null) Destroy(tb.t.gameObject);
        _testBenders.Clear();
    }

    // Wander: the heading drifts with a slow noise and turns home once past testBenderRoam; the sphere rolls without
    // slipping (rotation = distance / radius about the axis across its motion) and stays on the ground.
    void MoveTestBenders(float dt)
    {
        float time = Time.time;
        foreach (var tb in _testBenders)
        {
            if (tb.t == null) continue;
            Vector3 p = tb.t.position;
            var xz = new Vector2(p.x, p.z);
            tb.heading += (Mathf.PerlinNoise(time * 0.35f + tb.phase, tb.phase) - 0.5f) * 4f * dt;
            Vector2 toHome = tb.home - xz;
            if (toHome.magnitude > testBenderRoam)
            {
                float want = Mathf.Atan2(toHome.y, toHome.x);
                tb.heading += Mathf.DeltaAngle(tb.heading * Mathf.Rad2Deg, want * Mathf.Rad2Deg) * Mathf.Deg2Rad * Mathf.Min(1f, 1.5f * dt);
            }
            var dir = new Vector2(Mathf.Cos(tb.heading), Mathf.Sin(tb.heading));
            float step = tb.speed * dt;
            xz += dir * step;
            tb.t.position = new Vector3(xz.x, GroundHeight(xz.x, xz.y) + testBenderSize, xz.y);
            var axis = Vector3.Cross(Vector3.up, new Vector3(dir.x, 0f, dir.y));
            tb.t.rotation = Quaternion.AngleAxis(step / Mathf.Max(0.01f, testBenderSize) * Mathf.Rad2Deg, axis) * tb.t.rotation;
        }
    }

    // O: a wall across the view, sunk into the ground, so the grass behind it is hidden and the Hi-Z cull can be
    // measured (H turns the culling off for the A/B). Pressing O again removes it.
    void ToggleOccluder()
    {
        if (_occluder != null) { Destroy(_occluder); _occluder = null; return; }
        if (_cam == null) return;
        Vector3 fwd = _cam.transform.forward;
        fwd.y = 0f;
        fwd = fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.forward;
        Vector3 p = _cam.transform.position + fwd * occluderDistance;
        float ground = GroundHeight(p.x, p.z);
        float sink = hillHeight;   // the ground under a 40 m wall varies; sink it so no gap shows underneath
        _occluder = GameObject.CreatePrimitive(PrimitiveType.Cube);
        _occluder.name = "GrassLabOccluder";
        var col = _occluder.GetComponent<Collider>();
        if (col != null) Destroy(col);
        _occluder.transform.SetPositionAndRotation(new Vector3(p.x, ground + 0.5f * (occluderSize.y - sink), p.z), Quaternion.LookRotation(fwd, Vector3.up));
        _occluder.transform.localScale = new Vector3(occluderSize.x, occluderSize.y + sink, occluderSize.z);
        if (_occluderMat == null)
        {
            var sh = Shader.Find("MarchingCubes/Sky Lit") ?? Shader.Find("Universal Render Pipeline/Lit");
            if (sh != null) { _occluderMat = new Material(sh) { color = new Color(0.45f, 0.43f, 0.40f) }; _occluderMat.SetFloat("_Smoothness", 0.1f); }
        }
        if (_occluderMat != null) _occluder.GetComponent<MeshRenderer>().sharedMaterial = _occluderMat;
    }

    public float FieldHalfExtent => tilesPerSide * tileSize * 0.5f;

    // Another scene's ground instead of the lab's hills (WindLab); set before Start.
    public System.Func<float, float, float> groundOverride;

    public float GroundHeight(float x, float z)
    {
        if (groundOverride != null) return groundOverride(x, z);
        float s = 1f / Mathf.Max(1f, hillScale);
        float h = Mathf.PerlinNoise(x * s + 11.3f, z * s + 7.1f) * 2f - 1f;
        h += (Mathf.PerlinNoise(x * s * 2.7f + 3.3f, z * s * 2.7f + 1.9f) * 2f - 1f) * 0.35f;
        return h * hillHeight;
    }

    void BuildGround()
    {
        Material mat = groundMaterial;
        if (mat == null && settings != null && settings.groundMaterial != null)
        {
            // A per-run copy: the soil colour comes from this lab, the colour map, tile and tip yellow from the Grass material
            // so the painted ground and the blades' far colour read the same inputs.
            _runtimeGround = new Material(settings.groundMaterial);
            _runtimeGround.SetColor("_SoilColor", groundColor);
            var gm = settings.material;
            if (gm != null)
            {
                foreach (var f in kSharedFloats) if (gm.HasProperty(f) && _runtimeGround.HasProperty(f)) _runtimeGround.SetFloat(f, gm.GetFloat(f));
                if (gm.HasProperty("_GrassColorTex")) _runtimeGround.SetTexture("_GrassColorTex", gm.GetTexture("_GrassColorTex"));
            }
            mat = _runtimeGround;
        }
        if (mat == null)
        {
            var sh = Shader.Find("MarchingCubes/Sky Lit") ?? Shader.Find("Universal Render Pipeline/Lit");
            if (sh == null) sh = Shader.Find("Standard");
            _runtimeGround = new Material(sh) { color = groundColor };
            _runtimeGround.SetFloat("_Smoothness", 0.05f);
            mat = _runtimeGround;
        }

        int n = Mathf.Max(1, cellsPerTile);
        float half = tilesPerSide * tileSize * 0.5f;
        var verts = new Vert[(n + 1) * (n + 1)];
        var idx = new uint[n * n * 6];
        float eps = 0.25f;

        for (int tz = 0; tz < tilesPerSide; tz++)
            for (int tx = 0; tx < tilesPerSide; tx++)
            {
                var origin = new Vector3(tx * tileSize - half, 0f, tz * tileSize - half);
                float minY = float.MaxValue, maxY = float.MinValue;
                for (int z = 0; z <= n; z++)
                    for (int x = 0; x <= n; x++)
                    {
                        float lx = x * tileSize / n, lz = z * tileSize / n;
                        float wx = origin.x + lx, wz = origin.z + lz;
                        float y = GroundHeight(wx, wz);
                        // Analytic-ish normal from central differences.
                        float dx = GroundHeight(wx + eps, wz) - GroundHeight(wx - eps, wz);
                        float dz = GroundHeight(wx, wz + eps) - GroundHeight(wx, wz - eps);
                        var nrm = new Vector3(-dx, 2f * eps, -dz).normalized;
                        verts[z * (n + 1) + x] = new Vert
                        {
                            pos = new Vector3(lx, y, lz),
                            normal = nrm,
                            color = new Vector4(0f, 0f, 0f, 1f), // channel 0, no AO
                        };
                        minY = Mathf.Min(minY, y); maxY = Mathf.Max(maxY, y);
                    }
                int k = 0;
                for (int z = 0; z < n; z++)
                    for (int x = 0; x < n; x++)
                    {
                        uint a = (uint)(z * (n + 1) + x), b = a + 1, c = a + (uint)(n + 1), d = c + 1;
                        idx[k++] = a; idx[k++] = c; idx[k++] = b;
                        idx[k++] = b; idx[k++] = c; idx[k++] = d;
                    }

                var mesh = new Mesh { name = "GrassLabTile", indexFormat = IndexFormat.UInt32 };
                mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
                mesh.indexBufferTarget |= GraphicsBuffer.Target.Raw;
                mesh.SetVertexBufferParams(verts.Length, kLayout);
                mesh.SetVertexBufferData(verts, 0, 0, verts.Length);
                mesh.SetIndexBufferParams(idx.Length, IndexFormat.UInt32);
                mesh.SetIndexBufferData(idx, 0, 0, idx.Length);
                mesh.subMeshCount = 1;
                var bounds = new Bounds(new Vector3(tileSize * 0.5f, (minY + maxY) * 0.5f, tileSize * 0.5f),
                                        new Vector3(tileSize, maxY - minY + 0.01f, tileSize));
                mesh.SetSubMesh(0, new SubMeshDescriptor(0, idx.Length) { bounds = bounds, vertexCount = verts.Length });
                mesh.bounds = bounds;
                _meshes.Add(mesh);

                var go = new GameObject($"Tile_{tx}_{tz}");
                go.transform.SetParent(transform, false);
                go.transform.position = origin;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                _tiles.Add(go.transform);
            }
        _needScatter = true;
    }

    bool Sweeping => _perf != null && _perf.Sweeping;

    void Update()
    {
        UpdateToggleKeys();   // 1-6
        UpdateShrubs();   // J / K work without grass settings
        if (settings == null || settings.compute == null || settings.material == null || _cam == null)
        {
            if (Sweeping) _perf.CancelSweep();   // Tick below cannot run: a sweep would stall with keys 1-6 locked
            return;
        }
        if (Input.GetKeyDown(KeyCode.F4)) ToggleSweep();   // only here: the sweep needs the Tick at the end of Update
        if (_sys != null && !_sys.MatchesBudget(settings)) { _sys.Dispose(); _sys = null; _slots.Clear(); _needScatter = true; }
        _sys ??= new GrassSystem(settings);

        // While the F4 sweep runs, every key that changes the load is ignored (1-6 and H too): the rows stay comparable.
        bool sweeping = Sweeping;
        if (Input.GetKeyDown(KeyCode.R) && !sweeping) _needScatter = true;
        // The scatter bakes height/width/facing/tilt into the blades: an inspector edit of the settings rescatters.
        if (settings.version != _settingsVersion) { _settingsVersion = settings.version; _needScatter = true; }
        if (Input.GetKeyDown(KeyCode.F1)) showStats = !showStats;
        if (Input.GetKeyDown(KeyCode.F2) && !sweeping) ToggleFreezeCull();
        if (Input.GetKeyDown(KeyCode.G) && gustParticles != null) gustParticles.enabled = !gustParticles.enabled;
        if (Input.GetKeyDown(KeyCode.O) && !sweeping) ToggleOccluder();
        if (Input.GetKeyDown(KeyCode.H) && !sweeping) SetOcclusion(!_sys.occlusionEnabled);
        _sys.drawCamera = _tExtraCams ? null : _cam;   // key 6 (the near layers copy it)
        if (!sweeping)
        {
            if (Input.GetKeyDown(KeyCode.B)) ToggleTestBenders();
            if (Input.GetKeyDown(KeyCode.T)) thatchEnabled = !thatchEnabled;
            if (Input.GetKeyDown(KeyCode.Y)) strawsEnabled = !strawsEnabled;
            if (Input.GetKeyDown(KeyCode.U)) flowersEnabled = !flowersEnabled;
            if (Input.GetKeyDown(KeyCode.I)) standsEnabled = !standsEnabled;
            if (Input.GetKeyDown(KeyCode.P)) weedsEnabled = !weedsEnabled;
        }
        MoveTestBenders(Time.deltaTime);

        var biome = GrassSystem.BiomeParams.Uniform(density, grassBase, grassTip);
        if (_needScatter)
        {
            _needScatter = false;
            _thatch.rescatter = true;
            _straws.rescatter = true;
            _flowers.rescatter = true;
            _stands.rescatter = true;
            _strawHeads.rescatter = true;
            _standAwns.rescatter = true;
            _weeds.rescatter = true;
            while (_slots.Count < _meshes.Count)
            {
                var s = _sys.Acquire();
                if (s == null) break;
                _slots.Add(s);
            }
            for (int i = 0; i < _slots.Count; i++)
            {
                var slot = _slots[i];
                var t = _tiles[i];
                var b = _meshes[i].bounds;
                b.center += t.position;
                slot.bounds = b;
                slot.visible = true;
                _sys.Scatter(slot, _meshes[i], t.localToWorldMatrix, 0, biome, Vector4.zero);
                slot.version = 1;
            }
            // The ground (GrassLabGround.shader) follows the clump field and type map this scatter used.
            _sys.PublishGroundGlobals();
            BakeGroundCoverage();
        }

        EnsureWind();
        PublishFarColor();
        // F2: the frozen eye, also for the near layers' keep / drop, so the frozen view keeps its tiles while you fly out
        Vector3 eye = PlantCullFreeze.CullEye(_cam, _cam.transform.position);
        _sys.Render(_cam, eye, Vector4.zero, biome, _slots);
        _thatch.Update(this, Thatch, thatchEnabled, thatchTileMargin, biome, eye);
        _straws.Update(this, Straws, strawsEnabled, strawTileMargin, biome, eye);
        _flowers.Update(this, Flowers, flowersEnabled, flowerTileMargin, biome, eye);
        _stands.Update(this, Stands, standsEnabled, standTileMargin, biome, eye);
        _strawHeads.Update(this, StrawHeads, strawsEnabled, strawTileMargin, biome, eye);
        _standAwns.Update(this, StandAwns, standsEnabled, standTileMargin, biome, eye);
        _weeds.Update(this, Weeds, weedsEnabled, weedTileMargin, biome, eye);

        _frameMs[_frameCursor++ % _frameMs.Length] = Time.unscaledDeltaTime * 1000f;
        if (showStats || (_perf != null && _perf.Sweeping)) (_perf ??= new GrassLabPerf()).Tick();   // a sweep keeps ticking with F1 off
        else if (_perf != null) { _perf.Dispose(); _perf = null; }   // HUD off (F1): no recorders, no ticking
    }

    // The ground's coverage texture (straws/thatch/ground pass Task 3): the main layer's GrassGroundCoverage baked over
    // the whole field, so GrassLabGround.shader samples it instead of searching the clump field per pixel. Called with
    // every main scatter (R, a settings edit, a rebuilt system), so it always matches the blades on the ground.
    void BakeGroundCoverage()
    {
        var cs = settings.groundCoverageBake;
        if (cs == null) { GrassCoverageBake.ClearGlobals(); return; }
        _coverage ??= new GrassCoverageBake();
        float half = FieldHalfExtent;
        _coverage.Bake(_sys, cs, new Vector2(-half, -half), new Vector2(2f * half, 2f * half), coverageTexel);
    }

    GrassSettings Thatch => thatchSettings != null ? thatchSettings : settings != null ? settings.underLayer : null;
    GrassSettings Straws => strawSettings != null ? strawSettings : settings != null ? settings.strawLayer : null;
    GrassSettings Flowers => flowerSettings != null ? flowerSettings : settings != null ? settings.flowerLayer : null;
    GrassSettings Stands => standSettings != null ? standSettings : settings != null ? settings.standLayer : null;
    GrassSettings StrawHeads => settings != null ? settings.strawHeadLayer : null;
    GrassSettings StandAwns => settings != null ? settings.standAwnLayer : null;
    GrassSettings Weeds => weedSettings != null ? weedSettings : settings != null ? settings.weedLayer : null;

    // A near layer (grass ground pass Task 2, the thatch; straws/thatch/ground pass Task 4, the straws): a GrassSystem with
    // its own settings, scattered only on the tiles near the eye (it fades out by its fadeEnd) and drawn after the main
    // grass. Its scatter can follow the main layer's bald spots (coverageSource = the main settings), so it rescatters
    // when either asset changes.
    sealed class NearLayer
    {
        public GrassSystem sys;
        GrassSettings _for;                          // the asset sys was built from
        GrassSystem.Slot[] _slotOf;                  // per tile, null = nothing scattered there yet
        public readonly List<GrassSystem.Slot> slots = new();
        int _version = int.MinValue, _mainVersion = int.MinValue;   // versions it was scattered with
        public bool rescatter;

        public void Dispose()
        {
            sys?.Dispose(); sys = null;
            _for = null;
            _slotOf = null;
            slots.Clear();
        }

        public void Update(GrassLab lab, GrassSettings ls, bool enabled, float margin, in GrassSystem.BiomeParams biome, Vector3 eye)
        {
            var main = lab.settings;
            bool usable = enabled && ls != null && ls != main && ls.compute != null && ls.material != null;
            if (sys != null && (ls != _for || !sys.MatchesBudget(ls))) Dispose();
            if (!usable) return;
            if (sys == null)
            {
                sys = new GrassSystem(ls);
                _for = ls;
                _slotOf = new GrassSystem.Slot[lab._meshes.Count];
                rescatter = true;
            }
            sys.coverageSource = main;
            sys.occlusionEnabled = lab._sys.occlusionEnabled;
            sys.bladeOcclusionOverride = lab._sys.bladeOcclusionOverride;   // Task 4: the F4 sweep's blade occlusion rows
            sys.drawCamera = lab._sys.drawCamera;   // key 6

            bool dirty = false;
            if (rescatter || ls.version != _version || main.version != _mainVersion)
            {
                rescatter = false;
                _version = ls.version;
                _mainVersion = main.version;
                for (int i = 0; i < _slotOf.Length; i++)
                    if (_slotOf[i] != null) { sys.Release(_slotOf[i]); _slotOf[i] = null; }
                dirty = true;
            }

            float keep = ls.fadeEnd + Mathf.Max(0f, margin), drop = ls.fadeEnd + 2f * Mathf.Max(0f, margin);
            int budget = Mathf.Max(1, ls.scattersPerFrame);
            for (int i = 0; i < _slotOf.Length && i < lab._tiles.Count; i++)
            {
                var b = lab._meshes[i].bounds;
                b.center += lab._tiles[i].position;
                float d = Mathf.Sqrt(b.SqrDistance(eye));
                var s = _slotOf[i];
                if (s != null && d > drop) { sys.Release(s); _slotOf[i] = null; dirty = true; continue; }
                if (s != null || d > keep || budget <= 0) continue;
                s = sys.Acquire();
                if (s == null) continue;   // pool full (maxSlots): this tile waits until one is released
                s.bounds = b;
                s.visible = true;
                sys.Scatter(s, lab._meshes[i], lab._tiles[i].localToWorldMatrix, 0, biome, Vector4.zero);
                s.version = 1;
                _slotOf[i] = s;
                budget--;
                dirty = true;
            }
            if (dirty)
            {
                slots.Clear();
                foreach (var s in _slotOf) if (s != null) slots.Add(s);
            }
            if (slots.Count > 0) sys.Render(lab._cam, eye, Vector4.zero, biome, slots);
        }

        public int Visible
        {
            get
            {
                int v = 0;
                if (sys != null) for (int l = 0; l < GrassSystem.LodCount; l++) v += sys.VisibleCounts[l];
                return v;
            }
        }
    }

    // What GrassLabGround.shader paints into the far ground: the biome's sRGB base/tip (the same ones the blades carry),
    // the thinning range and the scatter's grass map (for the dryness). Vectors, not colours: the shader decodes sRGB itself.
    void PublishFarColor()
    {
        SnowSystem.Grass(settings.thinStart, settings.fadeEnd, settings.bladeHeight, settings.heightVariation, density * settings.densityScale, settings.bladeWidth);
        Shader.SetGlobalVector("_GrassFarBase", new Vector4(grassBase.r, grassBase.g, grassBase.b, 1f));
        Shader.SetGlobalVector("_GrassFarTip", new Vector4(grassTip.r, grassTip.g, grassTip.b, 1f));
        Shader.SetGlobalVector("_GrassFarRange", new Vector4(settings.thinStart, settings.fadeEnd, 0f, 0f));
        Shader.SetGlobalTexture("_GrassFarMap", settings.grassMap != null ? settings.grassMap : GrassSystem.NeutralGrassMap);
        Shader.SetGlobalVector("_GrassFarMapParams", new Vector4(1f / Mathf.Max(0.01f, settings.grassMapTile), 0f, 0f, 0f));
    }

    // The scene's wind (WindSettings via GrassSettings.wind): centred on the camera; the rig's GrassBender tramples.
    void EnsureWind()
    {
        var wf = WindField.Ensure(settings.wind);
        if (wf.target == null && _cam != null) wf.target = _cam.transform;
        float eye = _ctl != null ? _ctl.settings.eyeHeight : 1.6f;
        wf.eyeHeight = eye;
        if (_rigBender != null)
        {
            _rigBender.footOffset = eye;
            _rigBender.radius = settings.trampleRadius;
        }

        if (gustParticles != null)
        {
            if (gustParticles.settings == null) gustParticles.settings = settings.wind;
            if (gustParticles.target == null && _cam != null) gustParticles.target = _cam.transform;
            gustParticles.eyeHeight = eye;
            gustParticles.groundHeight ??= GroundHeight;
            gustParticles.grassBase = grassBase;
            gustParticles.grassTip = grassTip;
        }
    }

    float _hudHeight, _hudHeightAt = -10f;   // HUD box height from the wrapped text, refreshed 4x a second

    void OnGUI()
    {
        if (!showStats || _sys == null) return;
        int vis = 0;
        for (int l = 0; l < GrassSystem.LodCount; l++) vis += _sys.VisibleCounts[l];
        float ms = MedianMs;
        string s =
            $"GrassLab  CPU {ms:F2} ms/frame median ({(1000f / Mathf.Max(0.01f, ms)):F0} fps)\n" +
            (_perf != null ? _perf.HudLines() + "\n" : "") +
            $"tiles {_slots.Count}  dispatched slots {_sys.DispatchedSlots}, Hi-Z occluded {_sys.SlotsOccluded}  cull threads {_sys.CulledThreadsGpu / 1000}k (CPU bound {_sys.CulledThreads / 1000}k)  blade test {OnOff(_sys.BladeOcclusionActive)}  margin {settings.occlusionDepthMargin} m\n" +
            $"visible blades {vis:N0}   (7-seg {_sys.VisibleCounts[0]:N0} / 3-seg {_sys.VisibleCounts[1]:N0}, short blades count twice)   shadow casters {(settings.castShadows ? _sys.ShadowCasterCount.ToString("N0") : "off")}\n" +
            $"pool {_sys.PoolBytes / (1024 * 1024)} MB, {settings.slotCapacity:N0} blades/slot, density {density}/m^2\n" +
            $"gust particles {(gustParticles != null && gustParticles.enabled ? "on" : "off")}\n" +
            $"benders {(WindField.Instance != null ? WindField.Instance.BenderCount : 0)} uploaded, {_testBenders.Count} test (B)\n" +
            $"occlusion {(!settings.occlusionCulling ? "off (settings)" : !_sys.occlusionEnabled ? "off (H)" : _sys.HiZActive ? "on" : "on, no Hi-Z yet (GrassHiZFeature on the renderer?)")}" +
            $"   culled by occlusion {_sys.OccludedCount:N0}   occluder wall {(_occluder != null ? "up" : "none")} (O)\n" +
            ThatchStats() + "\n" +
            StrawStats() + "\n" +
            FlowerStats() + "\n" +
            StandStats() + "\n" +
            WeedStats() + "\n" +
            MeadowLodStats() + "\n" +
            ShrubStats() + "\n" +
            ToggleLine() + "\n" +
            (PlantCullFreeze.Active ? "cull frozen (F2): grass and shrubs keep the frozen eye, planes and Hi-Z pyramid (yellow frustum); F2 releases\n" : "") +
            (_perf != null && !string.IsNullOrEmpty(_perf.SweepTable) ? "F4 sweep:\n" + _perf.SweepTable + "\n" : "") +
            "WASD move, Shift run, Space jump, F fly (E up / Q down), mouse look, Esc free cursor, G gust particles, O occluder, H occlusion, B test benders, T thatch, Y straws, U flowers, I stands, P weeds, J shrubs, K shrub debug view, 1-6 part toggles, F2 freeze cull, F3 shrub path, F4 sweep (load keys ignored while it runs), R rescatter, F1 stats";
        if (Time.unscaledTime - _hudHeightAt > 0.25f || _hudHeight <= 0f)
        {
            _hudHeight = GUI.skin.label.CalcHeight(new GUIContent(s), 890f);
            _hudHeightAt = Time.unscaledTime;
        }
        GUI.Box(new Rect(8, 8, 900, _hudHeight + 12f), "");
        GUI.Label(new Rect(16, 12, 890, _hudHeight), s);
    }

    string ThatchStats()
    {
        if (!thatchEnabled) return "thatch off (T)";
        if (Thatch == null) return "thatch: no settings (GrassLab.thatchSettings or GrassSettings.underLayer)";
        var sys = _thatch.sys;
        if (sys == null) return "thatch: not built";
        // twins: every short record within highLodDistance takes 2 entries of bin 1 (capped at maxVisiblePerLod)
        return $"thatch on (T): visible {_thatch.Visible:N0} stems (bin 1 {sys.VisibleCounts[1] * 100f / Mathf.Max(1, Thatch.maxVisiblePerLod):F0}% full)   tiles {_thatch.slots.Count}   pool {sys.PoolBytes / (1024 * 1024)} MB, {Thatch.slotCapacity:N0} blades/slot, x{Thatch.densityScale} density";
    }

    string StrawStats()
    {
        if (!strawsEnabled) return "straws off (Y)";
        var st = Straws;
        if (st == null) return "straws: no settings (GrassLab.strawSettings or GrassSettings.strawLayer)";
        var sys = _straws.sys;
        if (sys == null) return "straws: not built";
        int main = 0;
        for (int l = 0; l < GrassSystem.LodCount; l++) main += _sys.VisibleCounts[l];
        var hd = StrawHeads;
        string heads = hd != null && _strawHeads.sys != null ? $" + hanging heads {_strawHeads.Visible:N0} ({2 * GrassSystem.HighSegmentsOf(hd) + 1} vertices each)" : "";
        return $"straws on (Y){heads}: visible {_straws.Visible:N0} stems ({_straws.Visible * 100f / Mathf.Max(1, main):F1}% of the grass blades, {2 * GrassSystem.HighSegmentsOf(st) + 1} vertices each)   shadow casters {(st.castShadows ? sys.ShadowCasterCount.ToString("N0") : "off")}   tiles {_straws.slots.Count}   pool {sys.PoolBytes / (1024 * 1024)} MB   clusters every {st.clusterCellSize:F1} m x {st.clusterChance:F2}";
    }

    string StandStats()
    {
        if (!standsEnabled) return "stands off (I)";
        var st = Stands;
        if (st == null) return "stands: no settings (GrassLab.standSettings or GrassSettings.standLayer)";
        var sys = _stands.sys;
        if (sys == null) return "stands: not built";
        var aw = StandAwns;
        string awns = aw != null && _standAwns.sys != null ? $" + awned {_standAwns.Visible:N0} ({2 * GrassSystem.HighSegmentsOf(aw) + 1} vertices each)" : "";
        return $"stands on (I): visible {_stands.Visible:N0} stems ({2 * GrassSystem.HighSegmentsOf(st) + 1} vertices each){awns}   shadow casters {(st.castShadows ? sys.ShadowCasterCount.ToString("N0") : "off")}   tiles {_stands.slots.Count}   pool {sys.PoolBytes / (1024 * 1024)} MB   patches every {st.clusterCellSize:F1} m x {st.clusterChance:F2}, {st.clusterStemsPerM2:F0} stems/m^2";
    }

    string WeedStats()
    {
        if (!weedsEnabled) return "weeds off (P)";
        var wd = Weeds;
        if (wd == null) return "weeds: no settings (GrassLab.weedSettings or GrassSettings.weedLayer)";
        var sys = _weeds.sys;
        if (sys == null) return "weeds: not built";
        return $"weeds on (P): visible {_weeds.Visible:N0} ({2 * GrassSystem.HighSegmentsOf(wd) + 1} vertices each)   shadow casters {(wd.castShadows ? sys.ShadowCasterCount.ToString("N0") : "off")}   tiles {_weeds.slots.Count}   pool {sys.PoolBytes / (1024 * 1024)} MB   patches every {wd.clusterCellSize:F1} m x {wd.clusterChance:F2}, {wd.clusterStems.x}-{wd.clusterStems.y} plants";
    }

    // Meadow LOD (task 6): per layer the visible counts per level (full / low / far, from the existing readback, no new
    // GetData) and the vertex total sum(VisibleCounts[l] x LevelVertices(settings, l)). The grass bins stay "7-seg / 3-seg".
    string MeadowLodStats()
    {
        var sb = new System.Text.StringBuilder("meadow LOD full/low/far (vertices): ");
        long total = 0;
        bool any = false;
        void Add(string name, bool on, NearLayer nl, GrassSettings st)
        {
            if (!on || st == null || nl.sys == null) return;
            long v = 0;
            for (int l = 0; l < GrassSystem.LodCount; l++) v += (long)nl.sys.VisibleCounts[l] * GrassSystem.LevelVertices(st, l);
            total += v;
            if (any) sb.Append("   ");
            any = true;
            var c = nl.sys.VisibleCounts;
            sb.Append(name).Append(' ').Append(c[0]).Append('/').Append(c[1]).Append('/').Append(c[2]).Append(" (").Append(v / 1000).Append("k)");
        }
        Add("straws", strawsEnabled, _straws, Straws);
        Add("heads", strawsEnabled, _strawHeads, StrawHeads);
        Add("stands", standsEnabled, _stands, Stands);
        Add("awned", standsEnabled, _standAwns, StandAwns);
        Add("flowers", flowersEnabled, _flowers, Flowers);
        Add("weeds", weedsEnabled, _weeds, Weeds);
        if (!any) return "meadow LOD: no layer on";
        return sb.Append("   total ").Append(total / 1000).Append("k").ToString();
    }

    string FlowerStats()
    {
        if (!flowersEnabled) return "flowers off (U)";
        var fl = Flowers;
        if (fl == null) return "flowers: no settings (GrassLab.flowerSettings or GrassSettings.flowerLayer)";
        var sys = _flowers.sys;
        if (sys == null) return "flowers: not built";
        return $"flowers on (U): visible {_flowers.Visible:N0} ({2 * GrassSystem.HighSegmentsOf(fl) + 1} vertices each)   shadow casters {(fl.castShadows ? sys.ShadowCasterCount.ToString("N0") : "off")}   tiles {_flowers.slots.Count}   pool {sys.PoolBytes / (1024 * 1024)} MB   patches every {fl.clusterCellSize:F1} m x {fl.clusterChance:F2}, {fl.clusterStems.x}-{fl.clusterStems.y} flowers";
    }
}
