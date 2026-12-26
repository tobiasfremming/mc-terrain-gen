using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

// The GPU flora garden (Assets/Scenes/GpuFloraLab.unity; how to use it: Scripts/Flora/GpuFloraLab.md). Every GPU plant
// this repo draws, one labelled bed per meadow kind, laid out like a botanical trial field (GpuFloraLayout): flowers,
// weeds, straws, hanging-head straws and cereal stands in raised soil beds along a meandering path, a mixed-meadow plot
// with every GrassLab layer together, and a shrub row (six hazel seeds, four bramble seeds). The ground is GrassLab's:
// rolling tiles with the main grass (none on beds and paths) and the thatch (none on beds). Round the garden, a grove (GPU
// trees plan 2026-12-23, Task 11): four oaks west, the pines of seven styles east (HighCrown: Task 7h), each species through its own
// ShrubSystem / ShrubRenderer set with tree-scale settings (ShrubSystemSettings.TreeScale()).
//
// A bed is its own GrassSystem over its own soil mesh, drawn from a runtime copy of its layer's GrassSettings
// (ScriptableObject.Instantiate) whose types hold that one kind and whose cluster / patch knobs fill the bed (BedFill); no
// shader or compute change. The mixed plot draws the layer assets themselves (copies with a one-slot pool, same look).
//
//   WASD move, Shift run, Space jump, F fly (E up / Q down), mouse look (click to lock, Esc frees),
//   0 / Home overview, 1-9 jump to a group (Flowers, Weeds, Straws, Hanging-head straws, Cereal stands, Mixed meadow,
//   Shrubs, Oaks, Pines), Tab next group, L labels, F1 stats (GPU ms), F2 freeze cull, H Hi-Z occlusion, J shrubs and
//   trees, K shrub debug, F3 shrub path, O oaks (Shift+O the old / new ones), P pines (A/B for GPU ms), V olives (Task 13; Shift+V on / off), C the Tree Generator's trees, olives, shrubs in turn (Shift+C on / off), T thatch, M mixed plot, G gust particles, U lab light,
//   Y lab snow on the trees (Task 7k: off / 0 / 4 / 12 / 25 kg/m2, ShrubSystem.SetSnow per tree instance; system path),
//   R rebuild every bed from the current assets, Shift+B cut a big limb off the nearest oak (again: undo; Task 7f),
//   X the sea and pond views in turn (Shift+X water plants on / off; GpuFloraLab.Sea.cs),
//   N write a note on the plant in view (GpuFloraLab.Notes.cs; notes land in Captures/PlantNotes/notes.txt)
public partial class GpuFloraLab : MonoBehaviour
{
    [Tooltip("The main grass (Config/GrassSettings.asset). Its layer references (strawLayer, strawHeadLayer, standLayer, standAwnLayer, flowerLayer, weedLayer, underLayer) are the beds' sources. Empty: found in the Editor.")]
    public GrassSettings settings;

    [Header("Ground")]
    [Tooltip("8 x 16 m = +-64 m: the garden is within +-48 m, the grove's crowns reach the outer ring (GpuFloraLayout.FieldHalf).")]
    public int tilesPerSide = 8;
    [Tooltip("More rows of ground to the north, for the plants of PlantBook and the wild flowers (GpuFloraLayout.FieldNorth). The grass has room for 96 tiles in all; tiles without any grass (the tropics' forest floor) need none of it.")]
    public int tilesNorth = 8;
    public float tileSize = 16f;
    [Tooltip("Grid cells per tile side (32 = 0.5 m): the main grass and thatch skip whole cells on beds and paths, so finer cells follow the bed outlines closer.")]
    public int cellsPerTile = 32;
    public float hillHeight = 1.2f;
    public float hillScale = 55f;
    public Color groundColor = new Color(0.14f, 0.19f, 0.09f);
    public float coverageTexel = GrassCoverageBake.DefaultTexel;

    [Header("Grass")]
    public float density = 60f;
    public Color grassBase = new Color(0.13f, 0.30f, 0.06f);
    public Color grassTip = new Color(0.58f, 0.74f, 0.27f);
    [Tooltip("The thatch (settings.underLayer) on the ground near the eye (T toggles). Paths keep it: they read as mown strips.")]
    public bool thatchEnabled = true;
    public float thatchTileMargin = 6f;

    [Header("Beds")]
    [Tooltip("Metres: a bed's copy draws out to at least this (the layer assets fade at 22-36 m, too short to see the garden from the overview). The far strip and the thinning do the rest.")]
    public float bedFadeEnd = 70f;
    public Color soilColor = new Color(0.22f, 0.15f, 0.10f);
    [Tooltip("Metres: the soil's mound at a bed's centre (its rim sits at 45 % of it, then a skirt dips under the lawn).")]
    public float bedRaise = 0.07f;

    [Header("Mixed meadow plot (M)")]
    public bool plotEnabled = true;

    [Header("Shrubs (J, K, F3)")]
    public ShrubSpecies hazelSpecies;
    public ShrubSpecies brambleSpecies;
    public ComputeShader shrubCompute;
    public Material shrubBarkMaterial, shrubLeafMaterial, shrubPartMaterial, shrubCoreMaterial;
    public ComputeShader shrubSystemCompute;
    public Material shrubBarkInstancedMaterial, shrubLeafInstancedMaterial, shrubPartInstancedMaterial, shrubCoreInstancedMaterial, shrubTubeMaterial;
    public bool shrubsEnabled = true;
    [Tooltip("How trees and shrubs are drawn: together (SystemMesh; instanced, simpler with the distance) or each by itself (Renderers, the old way, for comparing).")]
    public GrassLab.ShrubPath plantPath = GrassLab.ShrubPath.SystemMesh;
    public ShrubSystemSettings shrubSystemSettings = new ShrubSystemSettings();
    public float brambleGroundRadius = 1.3f;

    [Header("Trees (O oaks, P pines; J, K, F3 as the shrubs)")]
    public ShrubSpecies oakSpecies;
    [Tooltip("The calmer, straighter oak (look round 1): stands with the oaks (O).")]
    public ShrubSpecies oakCalmSpecies;
    [Tooltip("The same two oaks with separate leaves along every shoot (SummerOak, SummerOakCalm): these stand unless oldOaks is on.")]
    public ShrubSpecies summerOakSpecies, summerOakCalmSpecies;
    [Tooltip("The high-crowned pine with separate needle sprays along every shoot (PineHighCrownSprays): stands in PineHighCrown's places unless oldOaks is on.")]
    public ShrubSpecies newHighPineSpecies;
    [Tooltip("Shift+O: stand the old oaks and the old high-crowned pine (leaf-cluster cards) in the same places, to compare. Builds the shrubs and trees again (a short wait).")]
    public bool oldOaks;
    [Tooltip("The seven pine styles in GpuFloraLayout.TreeNames order: FormalUpright, InformalUpright, Slanting, Windswept, Literati, Ancient, HighCrown (Task 7h).")]
    public ShrubSpecies[] pineSpecies = new ShrubSpecies[GpuFloraLayout.PineSpeciesEnd - GpuFloraLayout.OakSpeciesCount];
    [Tooltip("The olive (Task 13): young orchard trees to ancient ones, its own stand (V jumps there, Shift+V draws it on / off).")]
    public ShrubSpecies oliveSpecies;
    public Material treeBarkMaterial, treeLeafMaterial, treeBarkInstancedMaterial, treeLeafInstancedMaterial;
    // Task 7f fix round 3: the cut tree bark variant (_SHRUB_CUT), referenced so a player build keeps it (ShrubSystem.CutBarkTemplate)
    public Material treeBarkCutMaterial;
    [Tooltip("The tree systems' settings (and, via ShrubRenderer.ApplySettings, the tree renderers'). Trees only: never the hazel / bramble.")]
    public ShrubSystemSettings treeSystemSettings = ShrubSystemSettings.TreeScale();
    public bool oaksDrawn = true, pinesDrawn = true, olivesDrawn = true, newTreesDrawn = true;
    [Tooltip("Tree leaves drawn fast (GPU trees Task 7d), the tree systems only: F5 per-leaf work once in the cull (off = the old per-vertex path), F6 leaf LOD by pixels, F7 pad pre-cull, F8 cheap leaf shadows.")]
    public bool treeLeafPrep = true, treeLeafLod = true, treePadCull = true, treeCheapShadows = true;
    [Tooltip("Degrees from +X toward +Z the windswept pines face when the scene has no wind to read (WindField global vector, then the wind settings' globalDirection come first).")]
    public float groveWindAzimuthDeg = 0f;
    [Tooltip("Metres: tree labels (and tree notes) within this distance of the camera.")]
    public float treeLabelDistance = 90f;

    [Header("Lab light (U): softer shade under the crowns, Play only")]
    [Tooltip("U toggles. On: the sun's shadows lighter and a sky fill added to the ambient, so trunks and the ground under the crowns stay readable. Restored when Play ends; the scene file is untouched.")]
    public bool labLight = true;
    [Tooltip("Sun shadow strength while the lab light is on (the scene's light has 1).")]
    [Range(0f, 1f)] public float labShadowStrength = 0.6f;
    [Tooltip("Extra ambient (linear colour) added to the scene's ambient probe while the lab light is on.")]
    public Color labAmbientFill = new Color(0.16f, 0.17f, 0.18f, 1f);

    [Header("Lab snow (Y): the trees' snow load, system path (Task 7k)")]
    [Tooltip("kg/m2 of crown from above on every tree instance of the lab (ShrubSystem.SetSnow); -1 = off (each tree reads the global _TreeSnow, the weather session's, 0 without it). Y cycles off / 0 / 4 / 12 / 25. Undriven trees droop by ShrubSnowDroop (thin twigs most, thick limbs hardly) and spring back when it drops.")]
    public float labSnow = -1f;

    [Header("Labels (L) and HUD (F1)")]
    public bool showLabels = true;
    [Tooltip("Metres: bed labels show within this distance of the camera.")]
    public float labelDistance = 32f;
    [Tooltip("Metres: group labels show within this distance.")]
    public float groupLabelDistance = 150f;
    public bool showStats = false;

    // ---- the cluster / patch knobs that fill a bed with one kind (per layer) ----
    public struct BedFill
    {
        public float cell, rMin, rMax, perM2, ragged, falloff, stray, strayReach;
        public int stemsMin, stemsMax, capacity;
    }

    // Straws and hanging heads are tufts (a triangle under the centre emits the tuft); stands, flowers and weeds are patches
    // (each stem owned by the triangle under its own root, so the bed's outline clips them).
    public static BedFill FillFor(GpuFloraLayout.Layer l) => l switch
    {
        GpuFloraLayout.Layer.Straw => new BedFill { cell = 0.7f, rMin = 0.12f, rMax = 0.28f, stemsMin = 6, stemsMax = 16, capacity = 1024 },
        GpuFloraLayout.Layer.StrawHead => new BedFill { cell = 0.8f, rMin = 0.12f, rMax = 0.3f, stemsMin = 6, stemsMax = 14, capacity = 1024 },
        GpuFloraLayout.Layer.Stand => new BedFill { cell = 2f, rMin = 1.2f, rMax = 1.6f, perM2 = 18f, stemsMin = 40, stemsMax = 400, ragged = 0.25f, falloff = 0.3f, stray = 0.1f, strayReach = 1.6f, capacity = 4096 },
        GpuFloraLayout.Layer.StandAwn => new BedFill { cell = 2f, rMin = 1.2f, rMax = 1.6f, perM2 = 16f, stemsMin = 40, stemsMax = 400, ragged = 0.25f, falloff = 0.3f, stray = 0.1f, strayReach = 1.6f, capacity = 4096 },
        GpuFloraLayout.Layer.Flower => new BedFill { cell = 1f, rMin = 0.4f, rMax = 0.65f, stemsMin = 8, stemsMax = 14, ragged = 0.2f, falloff = 0.3f, stray = 0.1f, strayReach = 1.6f, capacity = 1024 },
        _ => new BedFill { cell = 0.9f, rMin = 0.3f, rMax = 0.55f, stemsMin = 3, stemsMax = 7, ragged = 0.4f, falloff = 0.5f, stray = 0.3f, strayReach = 2f, capacity = 512 },
    };

    // A runtime copy of `src` that draws kind `kind` only, filling its bed (no coverage source, no legacy kinds, no mixing).
    public static GrassSettings BedCopy(GrassSettings src, int kind, BedFill f, float fadeEnd)
    {
        var c = Object.Instantiate(src);
        c.hideFlags = HideFlags.HideAndDontSave;
        c.name = src.name + " (" + src.TypeAt(kind).name + " bed)";
        c.types = new[] { c.TypeAt(kind) };
        c.types[0].density = 1f;
        c.typeMap = null;
        c.clusterCellSize = f.cell;
        c.clusterChance = 1f;
        c.clusterRadius = new Vector2(f.rMin, f.rMax);
        c.clusterStems = new Vector2Int(f.stemsMin, f.stemsMax);
        if (c.clusterOwnEachStem)
        {
            c.clusterStemsPerM2 = f.perM2;
            c.clusterRagged = f.ragged;
            c.clusterFalloff = f.falloff;
            c.clusterStrayFraction = f.stray;
            c.clusterStrayReach = Mathf.Max(1f, f.strayReach);
        }
        c.clusterCoverageWidth = 0f;
        c.clusterKindMix = 0f;
        c.clusterMixedPatchChance = 0f;
        c.clusterLegacyKinds = 0;
        c.clusterLegacyChance = 0f;
        c.clusterLegacyMixed = false;
        c.baldDensityBoost = 0f;
        c.fadeEnd = Mathf.Max(c.fadeEnd, fadeEnd);
        c.maxSlots = 1;
        c.slotCapacity = f.capacity;
        c.maxVisiblePerLod = Mathf.Max(1024, f.capacity);
        return c;
    }

    // ---- ground (GrassLab's layout: MarchingChunk vertex format, Raw buffers) ----
    [StructLayout(LayoutKind.Sequential)]
    struct Vert { public Vector3 pos; public Vector3 normal; public Vector4 color; }

    static readonly VertexAttributeDescriptor[] kLayout =
    {
        new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
        new(VertexAttribute.Normal,   VertexAttributeFormat.Float32, 3),
        new(VertexAttribute.Color,    VertexAttributeFormat.Float32, 4),
    };

    static readonly string[] kSharedFloats = { "_TipYellow", "_ColorTile" };

    GpuFloraLayout.Plan _plan;
    readonly List<Mesh> _meshes = new();              // the ground's meshes (destroyed on disable)
    readonly List<Mesh> _bedMeshes = new();           // the beds' and the plot's (R rebuilds them)
    readonly List<Transform> _tiles = new();
    readonly List<Mesh> _grassMesh = new(), _thatchMesh = new();   // per tile: the scatter-only meshes
    readonly List<GrassSystem.Slot> _slots = new();
    GrassSystem _sys;
    Material _runtimeGround, _soilMat, _freezeLineMat;
    GrassCoverageBake _coverage;
    Camera _cam;
    GrassLabController _ctl;
    GrassBender _rigBender;
    WindGustParticles _gusts;
    GrassLabPerf _perf;
    bool _started, _occlusion = true, _frozeCull;
    int _view;   // 0 overview, 1..7 groups (Tab cycles)
    readonly Vector3[] _freezeCorners = new Vector3[8];
    readonly float[] _frameMs = new float[120];
    int _frameCursor;

    // thatch: scattered on the tiles near the eye, like GrassLab's NearLayer
    GrassSystem _thatchSys;
    GrassSettings _thatchFor;
    GrassSystem.Slot[] _thatchSlotOf;
    readonly List<GrassSystem.Slot> _thatchSlots = new();

    sealed class Run
    {
        public string label, group;
        public string noteKey, noteDetails;   // plant notes: the name a note is filed under, and what it is
        public GpuFloraLayout.Layer layer;
        public GrassSettings copy;
        public GrassSystem sys;
        public readonly List<GrassSystem.Slot> slots = new(1);
        public Mesh scatter;
        public Matrix4x4 toWorld;
        public Bounds bounds;
        public Vector3 labelPos;
        public bool drawn;
    }
    readonly List<Run> _beds = new();
    readonly List<Run> _plot = new();
    Mesh _plotMesh;
    GameObject _bedRoot;

    public float FieldHalfExtent => tilesPerSide * tileSize * 0.5f;

    public float GroundHeight(float x, float z)
    {
        float s = 1f / Mathf.Max(1f, hillScale);
        float h = Mathf.PerlinNoise(x * s + 11.3f, z * s + 7.1f) * 2f - 1f;
        h += (Mathf.PerlinNoise(x * s * 2.7f + 3.3f, z * s * 2.7f + 1.9f) * 2f - 1f) * 0.35f;
        return GpuFloraLayout.Shore(x, z, h * hillHeight);   // the beach, sea floor and pond on the south side
    }

    Vector3 GroundNormal(float x, float z)
    {
        const float e = 0.25f;
        float dx = GroundHeight(x + e, z) - GroundHeight(x - e, z), dz = GroundHeight(x, z + e) - GroundHeight(x, z - e);
        return new Vector3(-dx, 2f * e, -dz).normalized;
    }

    void FillDefaults()
    {
#if UNITY_EDITOR
        const string root = "Assets/TerrainGen/";
        T Load<T>(T cur, string path) where T : Object => cur != null ? cur : UnityEditor.AssetDatabase.LoadAssetAtPath<T>(root + path);
        settings = Load(settings, "Config/GrassSettings.asset");
        hazelSpecies = Load(hazelSpecies, "Config/Shrub/HazelShrub.asset");
        brambleSpecies = Load(brambleSpecies, "Config/Shrub/BrambleShrub.asset");
        shrubCompute = Load(shrubCompute, "Shaders/Compute/ShrubWind.compute");
        shrubBarkMaterial = Load(shrubBarkMaterial, "Materials/ShrubBark.mat");
        shrubLeafMaterial = Load(shrubLeafMaterial, "Materials/ShrubLeaf.mat");
        shrubPartMaterial = Load(shrubPartMaterial, "Materials/ShrubPart.mat");
        shrubCoreMaterial = Load(shrubCoreMaterial, "Materials/ShrubCore.mat");
        shrubSystemCompute = Load(shrubSystemCompute, "Shaders/Compute/ShrubSystem.compute");
        shrubBarkInstancedMaterial = Load(shrubBarkInstancedMaterial, "Materials/ShrubBarkInstanced.mat");
        shrubLeafInstancedMaterial = Load(shrubLeafInstancedMaterial, "Materials/ShrubLeafInstanced.mat");
        shrubPartInstancedMaterial = Load(shrubPartInstancedMaterial, "Materials/ShrubPartInstanced.mat");
        shrubCoreInstancedMaterial = Load(shrubCoreInstancedMaterial, "Materials/ShrubCoreInstanced.mat");
        shrubTubeMaterial = Load(shrubTubeMaterial, "Materials/ShrubTube.mat");
        oakSpecies = Load(oakSpecies, "Config/Shrub/OakTree.asset");
        oakCalmSpecies = Load(oakCalmSpecies, "Config/Shrub/OakTreeCalm.asset");
        if (newLooks == null || newLooks.Length != kLooks.Length) System.Array.Resize(ref newLooks, kLooks.Length);
        for (int i = 0; i < kLooks.Length; i++) newLooks[i] = Load(newLooks[i], "Config/Shrub/" + kLooks[i] + ".asset");
        summerOakSpecies = Load(summerOakSpecies, "Config/Shrub/SummerOak.asset");
        summerOakCalmSpecies = Load(summerOakCalmSpecies, "Config/Shrub/SummerOakCalm.asset");
        newHighPineSpecies = Load(newHighPineSpecies, "Config/Shrub/PineHighCrownSprays.asset");
        string[] pines = { "PineFormalUpright", "PineInformalUpright", "PineSlanting", "PineWindswept", "PineLiterati", "PineAncient", "PineHighCrown" };
        if (pineSpecies == null || pineSpecies.Length != pines.Length)
        {
            var old = pineSpecies;
            pineSpecies = new ShrubSpecies[pines.Length];
            if (old != null) System.Array.Copy(old, pineSpecies, Mathf.Min(old.Length, pines.Length));
        }
        for (int i = 0; i < pines.Length; i++) pineSpecies[i] = Load(pineSpecies[i], "Config/Shrub/" + pines[i] + ".asset");
        oliveSpecies = Load(oliveSpecies, "Config/Shrub/OliveTree.asset");
        treeBarkMaterial = Load(treeBarkMaterial, "Materials/TreeBark.mat");
        treeLeafMaterial = Load(treeLeafMaterial, "Materials/TreeLeaf.mat");
        treeBarkInstancedMaterial = Load(treeBarkInstancedMaterial, "Materials/TreeBarkInstanced.mat");
        treeLeafInstancedMaterial = Load(treeLeafInstancedMaterial, "Materials/TreeLeafInstanced.mat");
        treeBarkCutMaterial = Load(treeBarkCutMaterial, "Materials/TreeBarkInstancedCut.mat");
#endif
    }

    void Start()
    {
        _started = true;
        NotesEnable();
        FillDefaults();
        _plan = GpuFloraLayout.Build();
        _cam = Camera.main;
        BuildAll();
        if (_cam != null)
        {
            _ctl = _cam.GetComponent<GrassLabController>();
            if (_ctl == null) _ctl = _cam.gameObject.AddComponent<GrassLabController>();
            _ctl.Init(WalkGround, -GpuFloraLayout.CoastZMin);   // LabSwimmer holds it inside GpuFloraLayout.KeepIn
            _rigBender = _cam.GetComponent<GrassBender>();
            if (_rigBender == null) _rigBender = _cam.gameObject.AddComponent<GrassBender>();
            _rigBender.groundHeight = GroundHeight;
            _rigBender.heightAboveGroundFade = 0.75f;
            BuildSwimmer();
            JumpTo(0);
        }
        _gusts = GetComponent<WindGustParticles>();
        if (_gusts == null) _gusts = gameObject.AddComponent<WindGustParticles>();
        if (settings != null) EnsureWind();
        SpawnShrubs();
    }

    void OnEnable()
    {
        if (!_started) return;
        NotesEnable();
        if (_tiles.Count == 0) BuildAll();
        if (_shrubRoot == null) SpawnShrubs();
    }

    void BuildAll()
    {
        BuildGround();
        BuildBeds();
        BuildPlot();
        BuildReeds();
        BuildSea();
    }

    // ---- ground tiles: one rendered mesh each, plus two scatter-only meshes (main grass: off beds and paths; thatch: off beds) ----
    void BuildGround()
    {
        Material mat = null;
        if (settings != null && settings.groundMaterial != null)
        {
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
            _runtimeGround = new Material(LitShader()) { color = groundColor };
            _runtimeGround.SetFloat("_Smoothness", 0.05f);
            mat = _runtimeGround;
        }

        int n = Mathf.Max(1, cellsPerTile);
        float half = FieldHalfExtent;
        var verts = new Vert[(n + 1) * (n + 1)];
        var all = new List<uint>(n * n * 6);
        var grass = new List<uint>(n * n * 6);
        var thatch = new List<uint>(n * n * 6);
        var shore = new List<uint>();      // all beach or mud: drawn by SeaBed.shader instead of the lawn's ground
        var shoreEdge = new List<uint>();  // partly: SeaBed laid softly over it
        var soil = new List<uint>();       // the tropics' forest floor
        var cover = new float[(n + 1) * (n + 1)];
        for (int tz = 0; tz < tilesPerSide + tilesNorth; tz++)
            for (int tx = 0; tx < tilesPerSide; tx++)
            {
                var origin = new Vector3(tx * tileSize - half, 0f, tz * tileSize - half);
                float minY = float.MaxValue, maxY = float.MinValue;
                for (int z = 0; z <= n; z++)
                    for (int x = 0; x <= n; x++)
                    {
                        float lx = x * tileSize / n, lz = z * tileSize / n;
                        float y = GroundHeight(origin.x + lx, origin.z + lz);
                        verts[z * (n + 1) + x] = new Vert { pos = new Vector3(lx, y, lz), normal = GroundNormal(origin.x + lx, origin.z + lz), color = new Vector4(0f, 0f, 0f, 1f) };
                        minY = Mathf.Min(minY, y); maxY = Mathf.Max(maxY, y);
                    }
                all.Clear(); grass.Clear(); thatch.Clear(); shore.Clear(); shoreEdge.Clear(); soil.Clear();
                float cs = tileSize / n;
                bool coastal = origin.z < GpuFloraLayout.PondCentre.y + 14f;
                if (coastal)
                    for (int i = 0; i < cover.Length; i++) cover[i] = Mathf.Max(GpuFloraLayout.Sand(origin.x + verts[i].pos.x, origin.z + verts[i].pos.z), GpuFloraLayout.Mud(origin.x + verts[i].pos.x, origin.z + verts[i].pos.z));
                for (int z = 0; z < n; z++)
                    for (int x = 0; x < n; x++)
                    {
                        uint a = (uint)(z * (n + 1) + x), b = a + 1, c = a + (uint)(n + 1), d = c + 1;
                        float x0 = origin.x + x * cs, z0 = origin.z + z * cs;
                        // triangle centroids: (a, c, b) and (b, c, d)
                        for (int t = 0; t < 2; t++)
                        {
                            float cx = x0 + cs * (t == 0 ? 1f / 3f : 2f / 3f), cz = z0 + cs * (t == 0 ? 1f / 3f : 2f / 3f);
                            uint i0 = t == 0 ? a : b, i1 = c, i2 = t == 0 ? b : d;
                            float least = coastal ? Mathf.Min(cover[i0], Mathf.Min(cover[i1], cover[i2])) : 0f, most = coastal ? Mathf.Max(cover[i0], Mathf.Max(cover[i1], cover[i2])) : 0f;
                            if (GpuFloraLayout.ForestFloor(cx, cz)) { soil.Add(i0); soil.Add(i1); soil.Add(i2); continue; }
                            if (least > 0.999f) { shore.Add(i0); shore.Add(i1); shore.Add(i2); continue; }
                            all.Add(i0); all.Add(i1); all.Add(i2);
                            if (most > 0.001f) { shoreEdge.Add(i0); shoreEdge.Add(i1); shoreEdge.Add(i2); if (!GpuFloraLayout.Lawn(cx, cz)) continue; }
                            bool bed = GpuFloraLayout.InAnyBed(_plan, cx, cz, -0.15f);
                            if (!bed) { thatch.Add(i0); thatch.Add(i1); thatch.Add(i2); }
                            if (!bed && !GpuFloraLayout.OnPath(cx, cz)) { grass.Add(i0); grass.Add(i1); grass.Add(i2); }
                        }
                    }
                var bounds = new Bounds(new Vector3(tileSize * 0.5f, (minY + maxY) * 0.5f, tileSize * 0.5f), new Vector3(tileSize, maxY - minY + 0.01f, tileSize));
                var render = MakeMesh($"GpuFloraTile_{tx}_{tz}", verts, all, bounds);
                _grassMesh.Add(MakeMesh("GpuFloraTileGrass", verts, grass, bounds));
                _thatchMesh.Add(MakeMesh("GpuFloraTileThatch", verts, thatch, bounds));
                var go = new GameObject($"Tile_{tx}_{tz}");
                go.transform.SetParent(transform, false);
                go.transform.position = origin;
                go.AddComponent<MeshFilter>().sharedMesh = render;
                go.AddComponent<MeshRenderer>().sharedMaterial = mat;
                _tiles.Add(go.transform);
                AddBedLayer(go.transform, verts, shore, shoreEdge, bounds);
                if (soil.Count == 0) continue;
                var floor = new GameObject("Forest floor");
                floor.transform.SetParent(go.transform, false);
                floor.AddComponent<MeshFilter>().sharedMesh = MakeMesh("GpuFloraForestFloor", verts, soil, bounds);
                floor.AddComponent<MeshRenderer>().sharedMaterial = SoilMaterial();
            }
    }

    Mesh MakeMesh(string name, Vert[] verts, List<uint> idx, Bounds bounds, List<Mesh> owner = null)
    {
        var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32 };
        mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
        mesh.indexBufferTarget |= GraphicsBuffer.Target.Raw;
        mesh.SetVertexBufferParams(verts.Length, kLayout);
        mesh.SetVertexBufferData(verts, 0, 0, verts.Length);
        mesh.SetIndexBufferParams(idx.Count, IndexFormat.UInt32);
        if (idx.Count > 0) mesh.SetIndexBufferData(idx, 0, 0, idx.Count);
        mesh.subMeshCount = 1;
        mesh.SetSubMesh(0, new SubMeshDescriptor(0, idx.Count) { bounds = bounds, vertexCount = verts.Length }, MeshUpdateFlags.DontRecalculateBounds);
        mesh.bounds = bounds;
        (owner ?? _meshes).Add(mesh);
        return mesh;
    }

    static Shader LitShader()
    {
        var sh = Shader.Find("MarchingCubes/Sky Lit");
        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        return sh;
    }

    GrassSettings LayerAsset(GpuFloraLayout.Layer l)
    {
        if (settings == null) return null;
        return l switch
        {
            GpuFloraLayout.Layer.Straw => settings.strawLayer,
            GpuFloraLayout.Layer.StrawHead => settings.strawHeadLayer,
            GpuFloraLayout.Layer.Stand => settings.standLayer,
            GpuFloraLayout.Layer.StandAwn => settings.standAwnLayer,
            GpuFloraLayout.Layer.Flower => settings.flowerLayer,
            _ => settings.weedLayer,
        };
    }

    // ---- beds: a raised soil mound per bed (rendered; also the bed's scatter mesh without its skirt) ----
    const int kRings = 7, kSectors = 40;

    Material SoilMaterial()
    {
        if (_soilMat != null) return _soilMat;
        _soilMat = new Material(LitShader()) { color = soilColor, name = "GpuFloraSoil" };
        _soilMat.SetFloat("_Smoothness", 0.04f);
        return _soilMat;
    }

    void BuildBeds()
    {
        _bedRoot = new GameObject("GpuFloraBeds");
        _bedRoot.transform.SetParent(transform, false);
        SoilMaterial();
        foreach (var bed in _plan.beds)
        {
            var src = LayerAsset(bed.layer);
            var wild = src != null && bed.layer == GpuFloraLayout.Layer.Flower && bed.kind >= src.TypeCount ? WildFlowers.Settings(src, bed.name) : null; int kind = wild != null ? 0 : bed.kind; if (wild != null) src = wild;
            BuildSoil(bed, out Mesh render, out Mesh scatter, out Vector3 origin, out float top);
            var go = new GameObject("Bed " + bed.name);
            go.transform.SetParent(_bedRoot.transform, false);
            go.transform.position = origin;
            go.AddComponent<MeshFilter>().sharedMesh = render;
            go.AddComponent<MeshRenderer>().sharedMaterial = _soilMat;
            var run = new Run
            {
                label = bed.name, group = _plan.groups[bed.group].name, layer = bed.layer, scatter = scatter,
                toWorld = Matrix4x4.Translate(origin),
                labelPos = new Vector3(bed.centre.x, top, bed.centre.y),
            };
            if (src != null && src.compute != null && src.material != null && kind < src.TypeCount)
            {
                run.copy = BedCopy(src, kind, FillFor(bed.layer), bedFadeEnd);
                string assetName = src.TypeAt(kind).name;
                if (!string.IsNullOrEmpty(assetName)) run.label = assetName;
                run.labelPos.y += GrassSystem.MaxBladeHeight(run.copy) + 0.3f;
            }
            else run.labelPos.y += 1f;
            run.noteKey = run.group + ": " + Cap(run.label);
            run.noteDetails = src != null ? $"{run.group} bed, settings {src.name} kind {bed.kind}" : run.group + " bed, no settings";
            var b = scatter.bounds;
            b.center += origin;
            if (run.copy != null) b.Expand(new Vector3(0f, 2f * GrassSystem.MaxBladeHeight(run.copy), 0f));
            run.bounds = b;
            _beds.Add(run); if (wild != null) Destroy(wild);
        }
    }

    // Polar mound: centre + kRings rings to the ragged edge (height bedRaise x (1 - 0.55 f^2) above the ground), then a skirt
    // ring 0.12 m out, 3 cm under the ground. Winding clockwise seen from above (as the tiles). The scatter mesh drops the skirt.
    void BuildSoil(in GpuFloraLayout.Bed bed, out Mesh render, out Mesh scatter, out Vector3 origin, out float top)
    {
        origin = new Vector3(bed.centre.x, 0f, bed.centre.y);
        int ringVerts = kSectors;
        var verts = new Vert[1 + (kRings + 1) * ringVerts];
        float gc = GroundHeight(bed.centre.x, bed.centre.y);
        top = gc + bedRaise;
        verts[0] = new Vert { pos = new Vector3(0f, gc + bedRaise, 0f), normal = GroundNormal(bed.centre.x, bed.centre.y), color = new Vector4(0, 0, 0, 1) };
        float minY = verts[0].pos.y, maxY = minY;
        for (int r = 1; r <= kRings + 1; r++)
            for (int s = 0; s < kSectors; s++)
            {
                float th = s * (2f * Mathf.PI / kSectors);
                float edge = GpuFloraLayout.EdgeRadius(bed, th);
                bool skirt = r > kRings;
                float f = skirt ? 1f : (float)r / kRings;
                float rad = skirt ? edge + 0.12f : edge * f;
                Vector2 w = GpuFloraLayout.ToWorld(bed, new Vector2(rad * Mathf.Cos(th), rad * Mathf.Sin(th)));
                float g = GroundHeight(w.x, w.y);
                float y = skirt ? g - 0.03f : g + bedRaise * (1f - 0.55f * f * f);
                verts[1 + (r - 1) * ringVerts + s] = new Vert { pos = new Vector3(w.x - origin.x, y, w.y - origin.z), normal = GroundNormal(w.x, w.y), color = new Vector4(0, 0, 0, 1) };
                minY = Mathf.Min(minY, y); maxY = Mathf.Max(maxY, y);
            }
        var all = new List<uint>();
        int scatterCount = 0;
        for (int s = 0; s < kSectors; s++)
        {
            uint s1 = (uint)((s + 1) % kSectors);
            all.Add(0); all.Add(1 + s1); all.Add(1 + (uint)s);   // centre fan, clockwise from above
        }
        for (int r = 1; r <= kRings; r++)
        {
            if (r == kRings) scatterCount = all.Count;   // the skirt quads come last
            uint inner = (uint)(1 + (r - 1) * ringVerts), outer = (uint)(1 + r * ringVerts);
            for (int s = 0; s < kSectors; s++)
            {
                uint s1 = (uint)((s + 1) % kSectors);
                uint a = inner + (uint)s, b = inner + s1, c = outer + (uint)s, d = outer + s1;
                all.Add(a); all.Add(d); all.Add(c);
                all.Add(a); all.Add(b); all.Add(d);
            }
        }
        float rb = GpuFloraLayout.BoundRadius(bed) + 0.2f;
        var bounds = new Bounds(new Vector3(0f, (minY + maxY) * 0.5f, 0f), new Vector3(2f * rb, maxY - minY + 0.02f, 2f * rb));
        render = MakeMesh("GpuFloraSoil", verts, all, bounds, _bedMeshes);
        scatter = MakeMesh("GpuFloraBedScatter", verts, all.GetRange(0, scatterCount), bounds, _bedMeshes);
    }

    // ---- the mixed plot: every GrassLab meadow layer over one plot (scatter-only cells of the tile grid) ----
    void BuildPlot()
    {
        var p = _plan.plot;
        float cs = tileSize / Mathf.Max(1, cellsPerTile);
        float rb = GpuFloraLayout.BoundRadius(p);
        float x0 = Mathf.Floor((p.centre.x - rb) / cs) * cs, z0 = Mathf.Floor((p.centre.y - rb) / cs) * cs;
        int nx = Mathf.CeilToInt(2f * rb / cs) + 1, nz = nx;
        var verts = new Vert[(nx + 1) * (nz + 1)];
        float minY = float.MaxValue, maxY = float.MinValue;
        for (int z = 0; z <= nz; z++)
            for (int x = 0; x <= nx; x++)
            {
                float wx = x0 + x * cs, wz = z0 + z * cs, y = GroundHeight(wx, wz);
                verts[z * (nx + 1) + x] = new Vert { pos = new Vector3(x * cs, y, z * cs), normal = GroundNormal(wx, wz), color = new Vector4(0, 0, 0, 1) };
                minY = Mathf.Min(minY, y); maxY = Mathf.Max(maxY, y);
            }
        var idx = new List<uint>();
        for (int z = 0; z < nz; z++)
            for (int x = 0; x < nx; x++)
            {
                uint a = (uint)(z * (nx + 1) + x), b = a + 1, c = a + (uint)(nx + 1), d = c + 1;
                for (int t = 0; t < 2; t++)
                {
                    float cx = x0 + cs * (x + (t == 0 ? 1f / 3f : 2f / 3f)), cz = z0 + cs * (z + (t == 0 ? 1f / 3f : 2f / 3f));
                    if (!GpuFloraLayout.InBed(p, cx, cz) || GpuFloraLayout.OnPath(cx, cz)) continue;
                    if (t == 0) { idx.Add(a); idx.Add(c); idx.Add(b); } else { idx.Add(b); idx.Add(c); idx.Add(d); }
                }
            }
        var bounds = new Bounds(new Vector3(nx * cs * 0.5f, (minY + maxY) * 0.5f, nz * cs * 0.5f), new Vector3(nx * cs, maxY - minY + 0.01f, nz * cs));
        _plotMesh = MakeMesh("GpuFloraPlot", verts, idx, bounds, _bedMeshes);
        var origin = new Vector3(x0, 0f, z0);
        for (int l = 0; l < GpuFloraLayout.LayerCount; l++)
        {
            var src = LayerAsset((GpuFloraLayout.Layer)l);
            if (src == null || src.compute == null || src.material == null) continue;
            var c = Object.Instantiate(src);   // the layer as GrassLab draws it; only the pool shrinks to one slot
            c.hideFlags = HideFlags.HideAndDontSave;
            c.maxSlots = 1;
            var b = bounds;
            b.center += origin;
            b.Expand(new Vector3(0f, 2f * GrassSystem.MaxBladeHeight(c), 0f));
            _plot.Add(new Run
            {
                label = "mixed " + src.name, group = "Mixed meadow", layer = (GpuFloraLayout.Layer)l, copy = c, scatter = _plotMesh,
                toWorld = Matrix4x4.Translate(origin), bounds = b,
            });
        }
    }

    // ---- per frame ----
    void Update()
    {
        UpdateNotes();
        UpdateShrubKeys();
        if (_cam == null) return;
        UpdateViewKeys();
        UpdateSeaKeys();
        if (KeyDown(KeyCode.L)) showLabels = !showLabels;
        if (KeyDown(KeyCode.F1)) showStats = !showStats;
        if (KeyDown(KeyCode.U)) labLight = !labLight;
        ApplyLabLight();
        if (KeyDown(KeyCode.Y)) labSnow = NextLabSnow(labSnow);
        ApplyLabSnow();
        if (settings == null || settings.compute == null || settings.material == null) return;
        if (KeyDown(KeyCode.F2)) ToggleFreezeCull();
        if (KeyDown(KeyCode.H)) SetOcclusion(!_occlusion);
        if (KeyDown(KeyCode.T)) thatchEnabled = !thatchEnabled;
        if (KeyDown(KeyCode.M)) plotEnabled = !plotEnabled;
        if (KeyDown(KeyCode.G) && _gusts != null) _gusts.enabled = !_gusts.enabled;
        if (KeyDown(KeyCode.R)) Rebuild();

        var biome = GrassSystem.BiomeParams.Uniform(density, grassBase, grassTip);
        if (_sys == null)
        {
            _sys = new GrassSystem(settings);
            _slots.Clear();
            for (int i = 0; i < _tiles.Count; i++)
            {
                if (_grassMesh[i].GetIndexCount(0) == 0) continue;
                var s = _sys.Acquire();
                if (s == null) break;
                var b = _grassMesh[i].bounds;
                b.center += _tiles[i].position;
                s.bounds = b;
                s.visible = true;
                _sys.Scatter(s, _grassMesh[i], _tiles[i].localToWorldMatrix, 0, biome, Vector4.zero);
                s.version = 1;
                _slots.Add(s);
            }
            _sys.PublishGroundGlobals();
            if (settings.groundCoverageBake != null)
            {
                _coverage ??= new GrassCoverageBake();
                float half = FieldHalfExtent;
                _coverage.Bake(_sys, settings.groundCoverageBake, new Vector2(-half, -half), new Vector2(2f * half, 2f * half + tilesNorth * tileSize), coverageTexel);
            }
            else GrassCoverageBake.ClearGlobals();
        }
        _sys.occlusionEnabled = _occlusion;

        EnsureWind();
        PublishFarColor();
        Vector3 eye = PlantCullFreeze.CullEye(_cam, _cam.transform.position);
        _sys.Render(_cam, eye, Vector4.zero, biome, _slots);
        UpdateThatch(biome, eye);
        foreach (var r in _beds) DrawRun(r, biome, eye, true);
        foreach (var r in _plot) DrawRun(r, biome, eye, plotEnabled);
        UpdateSea(biome, eye);

        _frameMs[_frameCursor++ % _frameMs.Length] = Time.unscaledDeltaTime * 1000f;
        if (showStats) (_perf ??= new GrassLabPerf()).Tick();
        else if (_perf != null) { _perf.Dispose(); _perf = null; }
    }

    // A bed or plot layer: built and scattered once (on first sight), drawn while its bounds are within its fadeEnd of the eye.
    void DrawRun(Run r, in GrassSystem.BiomeParams biome, Vector3 eye, bool enabled)
    {
        r.drawn = false;
        if (!enabled || r.copy == null) return;
        if (Mathf.Sqrt(r.bounds.SqrDistance(eye)) > r.copy.fadeEnd) return;
        if (r.sys == null)
        {
            r.sys = new GrassSystem(r.copy);
            if (r.group == "Mixed meadow") r.sys.coverageSource = settings;   // as in GrassLab (bald boost, patch preference)
            var s = r.sys.Acquire();
            s.bounds = r.bounds;
            s.visible = true;
            r.sys.Scatter(s, r.scatter, r.toWorld, 0, biome, Vector4.zero);
            s.version = 1;
            r.slots.Clear();
            r.slots.Add(s);
        }
        r.sys.occlusionEnabled = _occlusion;
        r.sys.Render(_cam, eye, Vector4.zero, biome, r.slots);
        r.drawn = true;
    }

    void UpdateThatch(in GrassSystem.BiomeParams biome, Vector3 eye)
    {
        var ls = settings.underLayer;
        if (!thatchEnabled || ls == null || ls.compute == null || ls.material == null) return;
        if (_thatchSys != null && (_thatchFor != ls || !_thatchSys.MatchesBudget(ls))) DisposeThatch();
        if (_thatchSys == null)
        {
            _thatchSys = new GrassSystem(ls) { coverageSource = settings };
            _thatchFor = ls;
            _thatchSlotOf = new GrassSystem.Slot[_tiles.Count];
        }
        _thatchSys.occlusionEnabled = _occlusion;
        float margin = Mathf.Max(0f, thatchTileMargin), keep = ls.fadeEnd + margin, drop = ls.fadeEnd + 2f * margin;
        int budget = Mathf.Max(1, ls.scattersPerFrame);
        bool dirty = false;
        for (int i = 0; i < _thatchSlotOf.Length; i++)
        {
            var b = _thatchMesh[i].bounds;
            b.center += _tiles[i].position;
            float d = Mathf.Sqrt(b.SqrDistance(eye));
            var s = _thatchSlotOf[i];
            if (s != null && d > drop) { _thatchSys.Release(s); _thatchSlotOf[i] = null; dirty = true; continue; }
            if (s != null || d > keep || budget <= 0 || _thatchMesh[i].GetIndexCount(0) == 0) continue;
            s = _thatchSys.Acquire();
            if (s == null) continue;
            s.bounds = b;
            s.visible = true;
            _thatchSys.Scatter(s, _thatchMesh[i], _tiles[i].localToWorldMatrix, 0, biome, Vector4.zero);
            s.version = 1;
            _thatchSlotOf[i] = s;
            budget--;
            dirty = true;
        }
        if (dirty)
        {
            _thatchSlots.Clear();
            foreach (var s in _thatchSlotOf) if (s != null) _thatchSlots.Add(s);
        }
        if (_thatchSlots.Count > 0) _thatchSys.Render(_cam, eye, Vector4.zero, biome, _thatchSlots);
    }

    void DisposeThatch()
    {
        _thatchSys?.Dispose(); _thatchSys = null;
        _thatchFor = null;
        _thatchSlotOf = null;
        _thatchSlots.Clear();
    }

    void DisposeRuns(List<Run> runs)
    {
        foreach (var r in runs)
        {
            r.sys?.Dispose(); r.sys = null;
            if (r.copy != null) Destroy(r.copy);
            r.copy = null;
        }
        runs.Clear();
    }

    // R: every grass system rebuilt from the current assets (an inspector edit of a layer asset shows in its beds).
    void Rebuild()
    {
        _sys?.Dispose(); _sys = null;
        DisposeThatch();
        DisposeRuns(_beds);
        DisposeRuns(_plot);
        DisposeRuns(_reeds);
        if (_bedRoot != null) Destroy(_bedRoot);
        _bedRoot = null;
        foreach (var m in _bedMeshes) if (m != null) Destroy(m);
        _bedMeshes.Clear();
        BuildBeds();
        BuildPlot();
        BuildReeds();
        BuildWaterPlants();
    }

    void SetOcclusion(bool on)
    {
        _occlusion = on;
        foreach (var s in _shrubs) if (s != null) s.occlusionCulling = on;
        foreach (var t in _trees) if (t.sr != null) t.sr.occlusionCulling = on;
        ForSystems(sys => sys.occlusionCulling = on);
    }

    // ---- views ----
    void UpdateViewKeys()
    {
        int n = _plan.groups.Count;
        if (KeyDown(KeyCode.Alpha0) || KeyDown(KeyCode.Keypad0) || KeyDown(KeyCode.Home)) JumpTo(0);
        for (int g = 0; g < n && g < 9; g++)
            if (KeyDown(KeyCode.Alpha1 + g) || KeyDown(KeyCode.Keypad1 + g)) JumpTo(g + 1);
        if (KeyDown(KeyCode.Tab)) JumpTo((_view + 1) % (n + 1));
        // Task 13: the olive stand is group 10 (past the digit keys): V jumps there (Shift+V is its draw toggle)
        if (KeyDown(KeyCode.V) && !(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)))
            for (int g = 0; g < n; g++) if (_plan.groups[g].name == "Olives") { JumpTo(g + 1); break; }
        if (KeyDown(KeyCode.C) && !(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)))
        {   // again and again: the new trees, olives, shrubs
            int first = _plan.groups.FindIndex(g => g.name == GpuFloraLayout.NewStands[0]), many = GpuFloraLayout.NewStands.Length, at = _view - 1 - first;
            JumpTo(first + 1 + (at >= 0 && at < many ? (at + 1) % many : 0));
        }
    }

    void JumpTo(int view)
    {
        if (_ctl == null || _plan == null) return;
        _view = view;
        Vector2 from, at;
        float h, aimUp = 0.4f;
        if (view <= 0) { from = _plan.overviewFrom; at = new Vector2(0f, -6f); h = _plan.overviewHeight; }
        else
        {
            var g = _plan.groups[Mathf.Min(view - 1, _plan.groups.Count - 1)];
            from = g.viewFrom; at = g.centre; h = g.viewHeight;
            if (g.name == "Oaks" || g.name == "Pines") aimUp = 8f;   // the crowns, not the trunks' feet
            else if (g.name == "Olives") aimUp = 3f;
            else if (g.name == "Kelp forest") aimUp = 4f;
            else if (view > GpuFloraLayout.FirstShoreGroup) aimUp = 0.8f;
        }
        var pos = new Vector3(from.x, GroundHeight(from.x, from.y) + h, from.y);
        var target = new Vector3(at.x, GroundHeight(at.x, at.y) + aimUp, at.y);
        Vector3 dir = (target - pos).normalized;
        float yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg, pitch = Mathf.Asin(Mathf.Clamp(-dir.y, -1f, 1f)) * Mathf.Rad2Deg;
        PlaceCamera(pos, yaw, pitch);
    }

    // ---- wind and far colour (as GrassLab) ----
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
        if (_gusts != null)
        {
            if (_gusts.settings == null) _gusts.settings = settings.wind;
            if (_gusts.target == null && _cam != null) _gusts.target = _cam.transform;
            _gusts.eyeHeight = eye;
            _gusts.groundHeight ??= GustGround;
            _gusts.grassBase = grassBase;
            _gusts.grassTip = grassTip;
        }
    }

    void PublishFarColor()
    {
        SnowSystem.Grass(settings.thinStart, settings.fadeEnd, settings.bladeHeight, settings.heightVariation, density * settings.densityScale, settings.bladeWidth);
        Shader.SetGlobalVector("_GrassFarBase", new Vector4(grassBase.r, grassBase.g, grassBase.b, 1f));
        Shader.SetGlobalVector("_GrassFarTip", new Vector4(grassTip.r, grassTip.g, grassTip.b, 1f));
        Shader.SetGlobalVector("_GrassFarRange", new Vector4(settings.thinStart, settings.fadeEnd, 0f, 0f));
        Shader.SetGlobalTexture("_GrassFarMap", settings.grassMap != null ? settings.grassMap : GrassSystem.NeutralGrassMap);
        Shader.SetGlobalVector("_GrassFarMapParams", new Vector4(1f / Mathf.Max(0.01f, settings.grassMapTile), 0f, 0f, 0f));
    }

    // ---- F2 freeze cull (as GrassLab) ----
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
            GL.Vertex(_freezeCorners[i]); GL.Vertex(_freezeCorners[j]);
            GL.Vertex(_freezeCorners[4 + i]); GL.Vertex(_freezeCorners[4 + j]);
            GL.Vertex(_freezeCorners[i]); GL.Vertex(_freezeCorners[4 + i]);
        }
        GL.End();
        GL.PopMatrix();
    }

    // ---- shrubs: GrassLab's two paths (six hazel seeds + four bramble seeds; renderers, or two ShrubSystems on F3) ----
    readonly List<ShrubRenderer> _shrubs = new();
    ShrubSystem _hazelSystem, _brambleSystem;
    GameObject _shrubRoot;
    int _shrubDebug;
    float _shrubStatsAt = -10f;
    readonly int[] _shrubCounts = new int[5];

    void ForSystems(System.Action<ShrubSystem> a)
    {
        if (_hazelSystem != null) a(_hazelSystem);
        if (_brambleSystem != null) a(_brambleSystem);
        foreach (var t in _treeSystems) if (t != null) a(t);
    }

    bool SystemPath => plantPath != GrassLab.ShrubPath.Renderers;

    void ApplyShrubPath()
    {
        bool renderers = shrubsEnabled && !SystemPath;
        if (renderers) foreach (var t in _trees) if (t.sr == null && t.data != null) StandAlone(t);   // the old way: only built once it is asked for
        if (_pictures != null) _pictures.on = SystemPath && farPictures;
        foreach (var s in _shrubs) if (s != null) s.drawEnabled = renderers;
        ForSystems(sys =>
        {
            sys.drawEnabled = shrubsEnabled && SystemPath;
            sys.barkMode = plantPath == GrassLab.ShrubPath.SystemTubes ? ShrubSystem.BarkMode.Tubes : ShrubSystem.BarkMode.Mesh;
        });
        // trees: the same path, and O / P per set
        foreach (var t in _trees) if (t.sr != null) t.sr.drawEnabled = renderers && TreeDrawn(t.tree.species);
        for (int i = 0; i < _treeSystems.Length; i++)
            if (_treeSystems[i] != null) _treeSystems[i].drawEnabled = shrubsEnabled && SystemPath && TreeDrawn(i) && NearEnough(i);
    }

    // The shrubs are many species of one plant each, and a system costs a little even with nothing in view: off when far
    [Tooltip("Metres: the new shrubs are drawn within this distance.")] public float bushDrawDistance = 80f;
    // Far plants as pictures (Shift+F3)
    public bool farPictures = true;
    // Beech and box: lumpy balls for the far leaves (F9) and for all their shadows (Shift+F9)
    public bool leafBlobs = true, blobShadows = true;
    PlantPictures _pictures;
    bool NearEnough(int species)
    {
        if (_pictures != null && _pictures.on) return true;      // out of view a system costs nothing, and far off it is a picture
        if (_cam == null || !GpuFloraLayout.IsBush(species)) return true; Vector3 e = _cam.transform.position; var at = new Vector2(e.x, e.z);
        foreach (var s in GpuFloraLayout.NewPlants[species - GpuFloraLayout.TreeSpeciesCount].spots) if ((s - at).sqrMagnitude < bushDrawDistance * bushDrawDistance) return true; return false;
    }

    void SpawnShrubs()
    {
        if (_cam == null || _plan == null) return;
        bool renderers = shrubCompute != null && shrubBarkMaterial != null && shrubLeafMaterial != null;
        bool system = shrubSystemCompute != null && shrubBarkInstancedMaterial != null && shrubLeafInstancedMaterial != null;
        if (!renderers && !system) { Debug.LogWarning("GpuFloraLab: shrubs need ShrubWind.compute + ShrubBark/ShrubLeaf.mat or the ShrubSystem compute + instanced materials (not found).", this); return; }
        _shrubRoot = new GameObject("GpuFloraShrubs");
        _shrubRoot.transform.SetParent(transform, false);
        SpawnSpecies(hazelSpecies, false, renderers, system, ref _hazelSystem);
        SpawnSpecies(brambleSpecies, true, renderers, system, ref _brambleSystem);
        SpawnTrees();
        ApplyShrubPath();
    }

    // ---- the grove: one ShrubSystem per tree species + one ShrubRenderer per tree, both with treeSystemSettings ----
    sealed class TreeRun
    {
        public GpuFloraLayout.Tree tree;
        public ShrubSpecies species;
        public uint seed;
        public Vector3 pos;
        public ShrubRenderer sr;
        public ShrubData data;   // its build, shared with the system
        public int inst = -1, variant = -1;   // its ShrubSystem instance and variant (system path; Task 7f cut key)
        public Quaternion rot = Quaternion.identity;
    }
    readonly List<TreeRun> _trees = new();
    readonly ShrubSystem[] _treeSystems = new ShrubSystem[GpuFloraLayout.AllTreeSpecies];
    readonly int[] _treeVisible = new int[GpuFloraLayout.AllTreeSpecies];
    readonly long[] _treeLeafNear = new long[GpuFloraLayout.AllTreeSpecies], _treeLeafFar = new long[GpuFloraLayout.AllTreeSpecies],
                    _treeLeafShadow = new long[GpuFloraLayout.AllTreeSpecies], _treeBark = new long[GpuFloraLayout.AllTreeSpecies];
    GameObject _treeRoot;
    const int NearLeafVerts = 18, FarLeafVerts = 10;   // per drawn leaf, as the harness's TREECOST row counts them
    const int OldOakVerts = 27000;                     // the old oak's LOD0 (the plan's cost reference)

    ShrubSpecies TreeSpecies(int i) => i == 0 ? (oldOaks || summerOakSpecies == null ? oakSpecies : summerOakSpecies)
        : i == 1 ? (oldOaks || summerOakCalmSpecies == null ? oakCalmSpecies : summerOakCalmSpecies)
        : i >= GpuFloraLayout.TreeSpeciesCount ? NewTreeSpecies(i - GpuFloraLayout.TreeSpeciesCount)
        : i >= GpuFloraLayout.PineSpeciesEnd ? oliveSpecies
        : i == GpuFloraLayout.PineSpeciesEnd - 1 && !oldOaks && newHighPineSpecies != null ? newHighPineSpecies   // PineHighCrown
        : pineSpecies != null && i - GpuFloraLayout.OakSpeciesCount < pineSpecies.Length ? pineSpecies[i - GpuFloraLayout.OakSpeciesCount] : null;
    bool TreeDrawn(int i) => i < GpuFloraLayout.OakSpeciesCount ? oaksDrawn : i < GpuFloraLayout.PineSpeciesEnd ? pinesDrawn : i < GpuFloraLayout.TreeSpeciesCount ? olivesDrawn : newTreesDrawn;

    // The new plants: the Tree Generator's presets in the bark and leaves each names. Made once, given back in OnDestroy.
    [Tooltip("The looks the new plants wear (Config/Shrub/New*.asset; TreeRecipe.look is the name). Empty: found in the Editor.")]
    public ShrubSpecies[] newLooks;
    static string[] kLooks => PlantBook.Looks;
    readonly ShrubSpecies[] _newTrees = new ShrubSpecies[GpuFloraLayout.NewPlantCount];
    // PlantBook's plants stand alone: lists for the plant itself, not for a grove (a grove's take about 10 MB of graphics memory each)
    ShrubSystemSettings SettingsFor(int species, ShrubData d)
    {
        int i = species - GpuFloraLayout.TreeSpeciesCount; if (i < 0 || GpuFloraLayout.NewPlants[i].book == null) return treeSystemSettings.Copy().ForSize(d.Height);
        var set = treeSystemSettings.Copy().ForSize(d.Height); int many = GpuFloraLayout.NewPlants[i].spots.Length;
        set.leafListCapacity = Mathf.Clamp(Mathf.NextPowerOfTwo(d.Leaves.Length * many), 4096, Mathf.Max(4096, set.leafListCapacity)); set.partListCapacity = Mathf.Max(256, Mathf.NextPowerOfTwo(d.Parts.Length * many)); set.windPool = Mathf.Min(set.windPool, many + 2); set.instanceCapacity = Mathf.Max(256, 4 * many);   // its flags take a word for each instance and leaf volume
        return set;
    }
    ShrubSpecies NewTreeSpecies(int i)
    {
        if (_newTrees[i] == null && oakSpecies != null)
        {
            var plant = GpuFloraLayout.NewPlants[i];
            if (plant.book != null)
            {
                var m = PlantBook.Find(plant.book); if (m == null) { Debug.LogWarning("GpuFloraLab: no plant \"" + plant.book + "\" in PlantBook", this); return null; }
                _newTrees[i] = m.Create(newLooks, oakSpecies); return _newTrees[i];
            }
            TreeRecipe r = TreePresets.Get(plant.preset);
            r.age = plant.age;
            _newTrees[i] = TreeGenerator.CreateSpecies(TreeGenerator.Look(newLooks, r.look, oakSpecies), r, plant.name);
            _newTrees[i].variantSeeds = new[] { (uint)plant.seed, (uint)plant.seed + 1u };
        }
        return _newTrees[i];
    }

    // The world azimuth the windswept pines face (degrees from +X toward +Z, the way the wind blows): the scene wind's
    // global vector (read once, read only), else the wind settings' globalDirection, else groveWindAzimuthDeg.
    float GroveWindAzimuth()
    {
        var wf = WindField.Instance;
        Vector2 g = wf != null ? wf.GlobalVector : Vector2.zero;
        if (g.sqrMagnitude > 1e-8f) return GpuFloraLayout.Azimuth(g);
        var ws = settings != null ? settings.wind : null;
        if (ws != null && new Vector2(ws.globalDirection.x, ws.globalDirection.z).sqrMagnitude > 1e-8f)
            return GpuFloraLayout.Azimuth(new Vector2(ws.globalDirection.x, ws.globalDirection.z));
        return groveWindAzimuthDeg;
    }

    // Task 7e: every distinct (species, seed) of the grove is built ONCE, its maths on worker threads (ShrubBuild.BuildMany:
    // dedicated Threads, the main thread waits), its bark meshes here on the main thread; the species' ShrubSystem owns the
    // build (AddVariant(ShrubData): Dispose destroys the meshes) and every ShrubRenderer of that tree only borrows it
    // (SetShared). Without a system (no instanced materials) the lab owns the builds (_groveBuilds, DestroyShrubs).
    // Trees have no ground-aware tips (tipClearance), so no build here is per-instance.
    readonly List<ShrubData> _groveBuilds = new();

    void SpawnTrees()
    {
        bool renderers = shrubCompute != null && treeBarkMaterial != null && treeLeafMaterial != null;
        bool system = shrubSystemCompute != null && treeBarkInstancedMaterial != null && treeLeafInstancedMaterial != null;
        if (!renderers && !system) { Debug.LogWarning("GpuFloraLab: trees need TreeBark/TreeLeaf(.Instanced).mat (not found).", this); return; }
        var watch = System.Diagnostics.Stopwatch.StartNew();   // the builds run while the main thread waits (a visible wait at Play)
        _treeRoot = new GameObject("GpuFloraTrees");
        _treeRoot.transform.SetParent(transform, false);
        float windAz = GroveWindAzimuth();

        // 1. the placements, and one build job per distinct (species, seed), in plan order (main thread: ground, assets)
        var runs = new List<(TreeRun run, Quaternion rot, int job)>();
        var jobOf = new Dictionary<(int, uint), int>();
        var jobs = new List<ShrubBuild.BuildJob>();
        var jobSpecies = new List<int>();
        foreach (var t in _plan.trees)
        {
            var sp = TreeSpecies(t.species);
            if (sp == null || sp.grammar == null) continue;
            var seeds = sp.variantSeeds != null && sp.variantSeeds.Length > 0 ? sp.variantSeeds : new[] { 23u };
            uint seed = seeds[t.variant % seeds.Length];
            // seated on the lowest ground under the trunk (no lip floating on the downhill side)
            float y = GroundHeight(t.pos.x, t.pos.y), rr = 0.8f * t.scale;
            for (int k = 0; k < 8; k++)
            {
                float a = k * (Mathf.PI / 4f);
                y = Mathf.Min(y, GroundHeight(t.pos.x + rr * Mathf.Cos(a), t.pos.y + rr * Mathf.Sin(a)));
            }
            var pos = new Vector3(t.pos.x, y, t.pos.y);
            bool windswept = sp.build != null && sp.build.windBias > 0f;
            Quaternion rot = windswept ? GpuFloraLayout.WindsweptRotation(windAz, sp.build.windDirDeg) : Quaternion.AngleAxis(t.yawDeg, Vector3.up);
            if (!jobOf.TryGetValue((t.species, seed), out int j))
            {
                j = -1;
                try { jobs.Add(ShrubBuild.Job(sp, seed)); jobSpecies.Add(t.species); j = jobs.Count - 1; }
                catch (System.Exception e) { Debug.LogException(e, this); }
                jobOf[(t.species, seed)] = j;
            }
            runs.Add((new TreeRun { tree = t, species = sp, seed = seed, pos = pos }, rot, j));
        }

        // 2. the maths on worker threads, 3. the meshes here
        int threads = Mathf.Max(1, Mathf.Min(System.Environment.ProcessorCount - 1, jobs.Count));
        ShrubData[] built = ShrubBuild.BuildMany(jobs, threads, out System.Exception[] errors);
        double mathsS = watch.Elapsed.TotalSeconds;
        ShrubBuildTimes times = default;
        double meshS = 0;
        var variantOf = new int[jobs.Count];
        var owned = new bool[jobs.Count];   // handed to a system or to _groveBuilds (their teardown destroys the meshes)
        try
        {
            for (int j = 0; j < built.Length; j++)
            {
                if (errors[j] != null) { Debug.LogException(errors[j], this); built[j] = null; continue; }
                ShrubBuild.CreateMeshes(built[j], jobs[j].name);
                times.Add(built[j].Times);
            }
            meshS = watch.Elapsed.TotalSeconds - mathsS;

            // 4. variants (the system owns them), instances, renderers (they borrow the same build)
            for (int j = 0; j < jobs.Count; j++)
            {
                variantOf[j] = -1;
                ShrubData d = built[j];
                if (d == null) continue;
                if (system)
                {
                    int si = jobSpecies[j];
                    ref var sys = ref _treeSystems[si];
                    if (sys == null)
                    {
                        sys = new ShrubSystem(TreeSpecies(si), shrubSystemCompute, treeBarkInstancedMaterial, treeLeafInstancedMaterial, shrubTubeMaterial, SettingsFor(si, d));
                        sys.CutBarkTemplate = treeBarkCutMaterial;
                        sys.partMaterial = shrubPartInstancedMaterial;   // flowers and berries; nothing where a plant has none
                        sys.statsCamera = _cam;
                        sys.debugView = _shrubDebug;
                        sys.occlusionCulling = _occlusion;
                    }
                    variantOf[j] = sys.AddVariant(d);
                }
                if (variantOf[j] < 0) _groveBuilds.Add(d);   // no system took it: the lab destroys its meshes
                owned[j] = true;
            }
        }
        catch
        {
            // a throw mid hand-over (CreateMeshes, new ShrubSystem): the meshes nobody owns yet must not leak
            for (int j = 0; j < built.Length; j++)
            {
                if (owned[j] || built[j] == null) continue;
                DestroyGroveMesh(built[j].Bark);
                if (built[j].BarkLods != null) foreach (var m in built[j].BarkLods) DestroyGroveMesh(m);
            }
            throw;
        }
        bool inst0 = system; _pictures ??= system ? PlantPictures.Make(_cam) : null;
        foreach (var (run, rot, j) in runs)
        {
            ShrubData d = j >= 0 ? built[j] : null;
            if (d == null) { Debug.LogWarning($"GpuFloraLab: {GpuFloraLayout.TreeName(run.tree.species)} seed {run.seed} not placed (its build failed, see the exception above)", this); continue; }
            if (system && j >= 0 && variantOf[j] >= 0)
            {
                run.variant = variantOf[j];
                run.rot = rot;
                run.inst = _treeSystems[run.tree.species].AddInstance(variantOf[j], run.pos, rot, run.tree.scale);
            }
            run.rot = rot;
            run.data = d;
            if (inst0 && run.inst >= 0) _pictures?.Stand(_treeSystems[run.tree.species], run.inst, run.variant, run.pos, rot, run.tree.scale);
            if (renderers && !SystemPath) StandAlone(run);
            _trees.Add(run);
        }
        watch.Stop();
        int builds = 0;
        foreach (var d in built) if (d != null) builds++;
        string msg = $"GpuFloraLab: grove built {builds} trees in {watch.Elapsed.TotalSeconds:F1} s ({runs.Count} placed; maths {mathsS:F1} s on {threads} threads, meshes {meshS:F1} s)";
        Debug.Log(msg, this);
        Debug.Log($"GpuFloraLab: grove build stages, summed over {builds} builds: {times}", this);
        NoteStatus(msg);
    }

    // The old way: a renderer for this tree alone
    void StandAlone(TreeRun run)
    {
        if (shrubCompute == null || treeBarkMaterial == null || treeLeafMaterial == null || _treeRoot == null) return;
        var t = run.tree;
        var go = new GameObject(GpuFloraLayout.TreeName(t.species) + " " + run.seed);
        go.transform.SetParent(_treeRoot.transform, false);
        go.transform.SetPositionAndRotation(run.pos, run.rot);
        go.transform.localScale = Vector3.one * t.scale;
        go.SetActive(false);   // fields first, then OnEnable builds (here: takes the shared build)
        var sr = go.AddComponent<ShrubRenderer>();
        sr.species = run.species;
        sr.seed = run.seed;
        sr.SetShared(run.species, run.data);
        sr.windCompute = shrubCompute;
        sr.barkMaterial = treeBarkMaterial;
        sr.leafMaterial = treeLeafMaterial;
        sr.partMaterial = shrubPartMaterial;
        sr.ApplySettings(treeSystemSettings);
        sr.drawEnabled = shrubsEnabled && !SystemPath && TreeDrawn(t.species);
        sr.debugView = _shrubDebug;
        sr.occlusionCulling = _occlusion;
        sr.statsCamera = _cam;
        go.SetActive(true);
        run.sr = sr;
    }

    float TreeTop(TreeRun t)
    {
        if (t.data != null) return t.pos.y + t.data.Height * t.tree.scale;
        var b = t.species != null ? t.species.build : null;
        return t.pos.y + (b != null ? 0.5f * (b.heightRange.x + b.heightRange.y) : 15f) * t.tree.scale;
    }

    Vector3 TreeLabelPos(TreeRun t) => new Vector3(t.pos.x, TreeTop(t) + 1f, t.pos.z);
    string TreeName(TreeRun t) => (t.species != null && t.species == (t.tree.species == 0 ? summerOakSpecies : summerOakCalmSpecies) ? t.species.name : GpuFloraLayout.TreeName(t.tree.species)) + " seed " + t.seed;
    string TreeNoteKey(TreeRun t) => "Trees: " + TreeName(t);

    string TreeDamage(TreeRun t)
    {
        var d = t.data;
        if (d == null) return "damage not known (renderer not built)";
        if (d.ShariStrips == 0 && d.BrokenBranches == 0 && d.JinBranches == 0) return "damage none";
        return $"damage shari {d.ShariStrips}, broken {d.BrokenBranches}, jin {d.JinBranches}";
    }

    void SpawnSpecies(ShrubSpecies species, bool bramble, bool renderers, bool system, ref ShrubSystem sys)
    {
        if (species == null) return;
        var seeds = species.variantSeeds != null && species.variantSeeds.Length > 0 ? species.variantSeeds : new[] { 23u };
        // brambles: seated on the ground plane under their footprint; with ground-aware tips each is built for its own ground
        bool groundTips = bramble && species.build != null && species.build.rootCaneTips && species.build.tipClearance > 0f;
        if (system)
        {
            sys = new ShrubSystem(species, shrubSystemCompute, shrubBarkInstancedMaterial, shrubLeafInstancedMaterial, shrubTubeMaterial, shrubSystemSettings);
            sys.partMaterial = shrubPartInstancedMaterial;
            sys.coreMaterial = shrubCoreInstancedMaterial;
            sys.statsCamera = _cam;
            sys.debugView = _shrubDebug;
            sys.occlusionCulling = _occlusion;
        }
        var variantOfSeed = new Dictionary<int, int>();
        foreach (var spot in _plan.shrubs)
        {
            if (spot.bramble != bramble) continue;
            uint seed = seeds[spot.variant % seeds.Length];
            Vector3 pos = new Vector3(spot.pos.x, GroundHeight(spot.pos.x, spot.pos.y), spot.pos.y);
            Quaternion rot = Quaternion.identity;
            if (bramble)
            {
                ShrubGround.FitPlane(GroundHeight, spot.pos.x, spot.pos.y, brambleGroundRadius, 8, out float y0, out Vector3 nrm);
                pos.y = y0;
                rot = ShrubGround.TiltTo(nrm);
            }
            if (renderers)
            {
                var go = new GameObject((bramble ? "Bramble " : "Hazel ") + spot.variant);
                go.transform.SetParent(_shrubRoot.transform, false);
                go.transform.SetPositionAndRotation(pos, rot);
                go.SetActive(false);   // fields first, then OnEnable builds
                var sr = go.AddComponent<ShrubRenderer>();
                sr.species = species;
                sr.seed = seed;
                if (bramble) sr.groundHeight = GroundHeight;
                sr.windCompute = shrubCompute;
                sr.barkMaterial = shrubBarkMaterial;
                sr.leafMaterial = shrubLeafMaterial;
                sr.partMaterial = shrubPartMaterial;
                sr.coreMaterial = shrubCoreMaterial;
                sr.drawEnabled = shrubsEnabled && !SystemPath;
                sr.debugView = _shrubDebug;
                sr.occlusionCulling = _occlusion;
                sr.statsCamera = _cam;
                go.SetActive(true);
                _shrubs.Add(sr);
            }
            if (sys != null)
            {
                int v;
                if (groundTips) v = sys.AddVariant(seed, ShrubGround.ObjectGround(GroundHeight, pos, rot, 1f));
                else if (!variantOfSeed.TryGetValue((int)seed, out v)) { v = sys.AddVariant(seed); variantOfSeed[(int)seed] = v; }
                if (v >= 0)
                {
                    if (bramble) sys.AddInstance(v, pos, rot, 1f, GroundHeight);
                    else sys.AddInstance(v, pos, rot, 1f);
                }
            }
        }
    }

    void DestroyShrubs()
    {
        _pictures?.Dispose(); _pictures = null;
        if (_shrubRoot != null) Destroy(_shrubRoot);
        _shrubRoot = null;
        _shrubs.Clear();
        _hazelSystem?.Dispose(); _hazelSystem = null;
        _brambleSystem?.Dispose(); _brambleSystem = null;
        if (_treeRoot != null) Destroy(_treeRoot);
        _treeRoot = null;
        _trees.Clear();
        _cutRun = null; _cutPiece = -1;   // the systems go with them (Task 7f cut key)
        for (int i = 0; i < _treeSystems.Length; i++) { _treeSystems[i]?.Dispose(); _treeSystems[i] = null; }
        foreach (var d in _groveBuilds)   // builds no system owns (Task 7e): their renderers are gone with _treeRoot
        {
            DestroyGroveMesh(d.Bark);
            if (d.BarkLods != null) foreach (var m in d.BarkLods) DestroyGroveMesh(m);
        }
        _groveBuilds.Clear();
    }

    static void DestroyGroveMesh(Mesh m)
    {
        if (m == null) return;
        if (Application.isPlaying) Destroy(m); else DestroyImmediate(m);
    }

    void LateUpdate()
    {
        _hazelSystem?.Tick(Time.deltaTime);
        _brambleSystem?.Tick(Time.deltaTime);
        _pictures?.Update();   // before the systems: who is far is known this frame
        for (int i = 0; i < _treeSystems.Length; i++)
        {
            var t = _treeSystems[i]; if (t == null) continue; if (GpuFloraLayout.IsBush(i)) t.drawEnabled = shrubsEnabled && SystemPath && TreeDrawn(i) && NearEnough(i);
            t.Tick(Time.deltaTime);
        }
    }

    void UpdateShrubKeys()
    {
        if (_shrubRoot == null) return;
        if (KeyDown(KeyCode.J)) { shrubsEnabled = !shrubsEnabled; ApplyShrubPath(); }
        if (KeyDown(KeyCode.F3) && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))) { farPictures = !farPictures; ApplyShrubPath(); }
        else if (KeyDown(KeyCode.F3)) { plantPath = (GrassLab.ShrubPath)(((int)plantPath + 1) % 3); ApplyShrubPath(); }
        if (KeyDown(KeyCode.O))
        {
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) { oldOaks = !oldOaks; oaksDrawn = true; DestroyShrubs(); SpawnShrubs(); return; }   // built again, as at the start: a short wait
            oaksDrawn = !oaksDrawn; ApplyShrubPath();
        }
        if (KeyDown(KeyCode.P)) { pinesDrawn = !pinesDrawn; ApplyShrubPath(); }
        if (KeyDown(KeyCode.V) && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))) { olivesDrawn = !olivesDrawn; ApplyShrubPath(); }   // Task 13
        if (KeyDown(KeyCode.C) && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))) { newTreesDrawn = !newTreesDrawn; ApplyShrubPath(); }
        // Task 7d A/B (F4 sweep rows: one toggle at a time, the HUD's verts and the GPU ms)
        if (KeyDown(KeyCode.F5)) treeLeafPrep = !treeLeafPrep;
        if (KeyDown(KeyCode.F6)) treeLeafLod = !treeLeafLod;
        if (KeyDown(KeyCode.F7)) treePadCull = !treePadCull;
        if (KeyDown(KeyCode.F8)) treeCheapShadows = !treeCheapShadows;
        UpdateCutKey();   // Shift+B: cut a limb off the nearest oak (Task 7f, GpuFloraLab.Cut.cs)
        if (KeyDown(KeyCode.F9)) { if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) blobShadows = !blobShadows; else leafBlobs = !leafBlobs; }
        foreach (var t in _treeSystems)
            if (t != null) { t.drawBlobs = leafBlobs; t.blobsCast = blobShadows; t.leafPrep = treeLeafPrep; t.leafLod = treeLeafLod; t.padCull = treePadCull; t.cheapLeafShadows = treeCheapShadows; }
        if (KeyDown(KeyCode.K))
        {
            _shrubDebug = (_shrubDebug + 1) % 3;
            foreach (var s in _shrubs) if (s != null) s.debugView = _shrubDebug;
            foreach (var t in _trees) if (t.sr != null) t.sr.debugView = _shrubDebug;
            ForSystems(sys => sys.debugView = _shrubDebug);
        }
        ForSystems(sys => sys.collectStats = showStats);
        if (showStats && shrubsEnabled && !SystemPath && Time.unscaledTime - _shrubStatsAt > 0.5f)
        {
            _shrubStatsAt = Time.unscaledTime;
            System.Array.Clear(_shrubCounts, 0, _shrubCounts.Length);
            foreach (var s in _shrubs)
            {
                var c = s != null ? s.ReadCounts() : null;
                if (c != null) for (int i = 0; i < c.Length && i < _shrubCounts.Length; i++) _shrubCounts[i] += c[i];
            }
            // trees on the renderer path: summed per species (a tree counts as visible when it drew bark or leaves)
            for (int i = 0; i < _treeVisible.Length; i++) { _treeVisible[i] = 0; _treeLeafNear[i] = _treeLeafFar[i] = _treeLeafShadow[i] = _treeBark[i] = 0; }
            foreach (var t in _trees)
            {
                if (t.sr == null) continue;
                int i = t.tree.species;
                var c = t.sr.ReadCounts();
                int near = c != null ? c[0] : 0, far = c != null ? c[1] : 0;
                if (c != null) { _treeLeafNear[i] += near; _treeLeafFar[i] += far; _treeLeafShadow[i] += c[2]; }
                _treeBark[i] += t.sr.BarkVertsSubmitted;
                if (near + far > 0 || t.sr.BarkVertsSubmitted > 0) _treeVisible[i]++;
            }
        }
    }

    // ---- lab snow (Y; Task 7k): every tree instance's load, every frame (SetSnow is free when unchanged; a rebuilt grove
    // or a new piece picks it up at once) ----
    static readonly float[] LabSnowSteps = { -1f, 0f, 4f, 12f, 25f };

    // the next step after now (an Inspector value between steps goes to the next one up; past 25: off)
    static float NextLabSnow(float now)
    {
        float v = now < 0f ? -1f : now;
        foreach (float step in LabSnowSteps) if (step > v + 1e-3f) return step;
        return LabSnowSteps[0];
    }

    void ApplyLabSnow()
    {
        float kg = labSnow < 0f ? ShrubSystem.SnowGlobal : labSnow;
        foreach (var t in _trees)
        {
            if (t.inst < 0) continue;
            var sys = _treeSystems[t.tree.species];
            sys?.SetSnow(t.inst, kg);
        }
        if (_cutPiece >= 0 && _cutRun != null) _treeSystems[_cutRun.tree.species]?.SetSnow(_cutPiece, kg);
    }

    string LabSnowText => labSnow < 0f ? "off" : labSnow.ToString("0.#") + " kg/m2";

    // ---- teardown ----
    // ---- lab light (U): a lighter sun shadow + an ambient fill, applied while on, restored when off / Play ends ----
    bool _labLightApplied, _labLightSaved;
    Light _labSun;
    float _labSunStrength;
    UnityEngine.Rendering.SphericalHarmonicsL2 _labProbe;
    float _labAppliedStrength; Color _labAppliedFill;

    void ApplyLabLight()
    {
        bool want = labLight;
        if (want && _labLightApplied && _labAppliedStrength == labShadowStrength && _labAppliedFill == labAmbientFill) return;
        if (!want && !_labLightApplied) return;
        RestoreLabLight();
        if (!want) return;
        _labSun = RenderSettings.sun;
        if (_labSun == null)
            foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l.type == LightType.Directional) { _labSun = l; break; }
        _labProbe = RenderSettings.ambientProbe;
        _labLightSaved = true;
        if (_labSun != null) { _labSunStrength = _labSun.shadowStrength; _labSun.shadowStrength = labShadowStrength; }
        var probe = _labProbe;
        probe.AddAmbientLight(labAmbientFill);
        RenderSettings.ambientProbe = probe;
        _labLightApplied = true;
        _labAppliedStrength = labShadowStrength; _labAppliedFill = labAmbientFill;
    }

    void RestoreLabLight()
    {
        if (!_labLightSaved) return;
        if (_labSun != null) _labSun.shadowStrength = _labSunStrength;
        RenderSettings.ambientProbe = _labProbe;
        _labLightSaved = false; _labLightApplied = false;
    }

    void OnDestroy()   // after OnDisable: nothing draws them any more
    {
        for (int i = 0; i < _newTrees.Length; i++) { TreeGenerator.Release(_newTrees[i]); _newTrees[i] = null; }
    }

    void OnDisable()
    {
        RestoreLabLight();
        NotesDisable();
        _perf?.Dispose(); _perf = null;
        ReleaseFreezeCull();
        DestroySea();
        if (_freezeLineMat != null) { Destroy(_freezeLineMat); _freezeLineMat = null; }
        DestroyShrubs();
        _sys?.Dispose(); _sys = null;
        _slots.Clear();
        DisposeThatch();
        DisposeRuns(_beds);
        DisposeRuns(_plot);
        _coverage?.Dispose(); _coverage = null;
        if (_bedRoot != null) Destroy(_bedRoot);
        _bedRoot = null;
        foreach (var t in _tiles) if (t != null) Destroy(t.gameObject);
        _tiles.Clear();
        _grassMesh.Clear();
        _thatchMesh.Clear();
        foreach (var m in _meshes) if (m != null) Destroy(m);
        _meshes.Clear();
        foreach (var m in _bedMeshes) if (m != null) Destroy(m);
        _bedMeshes.Clear();
        _plotMesh = null;
        if (_runtimeGround != null) Destroy(_runtimeGround);
        if (_soilMat != null) Destroy(_soilMat);
        _soilMat = null;
    }

    // ---- HUD and labels ----
    GUIStyle _labelStyle, _groupStyle, _shadowStyle, _groupShadowStyle;

    void EnsureStyles()
    {
        if (_labelStyle != null) return;
        _labelStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 13, fontStyle = FontStyle.Bold };
        _labelStyle.normal.textColor = new Color(1f, 0.98f, 0.9f);
        _shadowStyle = new GUIStyle(_labelStyle);
        _shadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.85f);
        _groupStyle = new GUIStyle(_labelStyle) { fontSize = 20 };
        _groupStyle.normal.textColor = new Color(1f, 0.9f, 0.55f);
        _groupShadowStyle = new GUIStyle(_groupStyle);
        _groupShadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.85f);
    }

    void Label(Vector3 world, string text, float maxDist, GUIStyle style, GUIStyle shadow)
    {
        Vector3 sp = _cam.WorldToScreenPoint(world);
        if (sp.z <= 0.2f || sp.z > maxDist) return;
        var r = new Rect(sp.x - 150f, Screen.height - sp.y - 14f, 300f, 28f);
        if (r.yMax < 0f || r.y > Screen.height || r.xMax < 0f || r.x > Screen.width) return;
        var rs = r; rs.x += 1.5f; rs.y += 1.5f;
        GUI.Label(rs, text, shadow);
        GUI.Label(r, text, style);
    }

    static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);

    void OnGUI()
    {
        if (_cam == null || _plan == null || _noteShotPending) return;   // nothing over the note's screenshot
        EnsureStyles();
        if (showLabels)
        {
            foreach (var r in _beds) Label(r.labelPos, Cap(r.label) + NoteSuffix(r.noteKey), labelDistance, _labelStyle, _shadowStyle);
            for (int g = 0; g < _plan.groups.Count && g < GpuFloraLayout.FirstShoreGroup; g++)
            {
                var gr = _plan.groups[g];
                var p = GroupLabelPos(g);
                Label(p, $"{g + 1}  {gr.name}" + (gr.name == "Mixed meadow" ? NoteSuffix("Mixed meadow") : ""), groupLabelDistance, _groupStyle, _groupShadowStyle);
            }
            foreach (var s in _plan.shrubs)
                Label(ShrubLabelPos(s), (s.bramble ? "Bramble seed " : "Hazel seed ") + SeedOf(s) + NoteSuffix(ShrubNoteKey(s)), labelDistance, _labelStyle, _shadowStyle);
            foreach (var t in _trees)
                Label(TreeLabelPos(t), TreeName(t) + NoteSuffix(TreeNoteKey(t)), treeLabelDistance, _labelStyle, _shadowStyle);
            DrawSeaLabels();
        }
        DrawNotes();
        string keys = $"0 overview  1-9 groups  Tab next  L labels  U lab light  Y snow {LabSnowText}  F1 stats  F2 freeze  H occlusion  J shrubs+trees  K shrub debug  F3 shrub path  O oaks (Shift+O {(oldOaks ? "new" : "old")} ones)  P pines  V olives (Shift+V on/off)  C new trees, olives, shrubs (Shift+C on/off)  X sea and pond (Shift+X plants on/off; swim WASD, Space/E up, Q down)  F5-F8 tree leaf prep/LOD/pads/shadows  T thatch  M mixed plot  G gusts  R rebuild  N note  |  WASD, F fly (E/Q), Shift fast, click look, Esc cursor";
        if (!showStats)
        {
            GUI.Label(new Rect(10, Screen.height - 26, Screen.width - 20, 22), keys, _shadowStyle);
            GUI.Label(new Rect(9, Screen.height - 27, Screen.width - 20, 22), keys);
            return;
        }
        string s2 = StatsText() + "\n" + keys;
        float h = GUI.skin.label.CalcHeight(new GUIContent(s2), 890f);
        GUI.Box(new Rect(8, 8, 900, h + 12f), "");
        GUI.Label(new Rect(16, 12, 890, h), s2);
    }

    string SeedOf(GpuFloraLayout.Shrub s)
    {
        var sp = s.bramble ? brambleSpecies : hazelSpecies;
        var seeds = sp != null ? sp.variantSeeds : null;
        return seeds != null && seeds.Length > 0 ? seeds[s.variant % seeds.Length].ToString() : s.variant.ToString();
    }

    static long Vertices(GrassSystem sys, GrassSettings st, out int visible)
    {
        visible = 0;
        if (sys == null || st == null) return 0;
        long v = 0;
        for (int l = 0; l < GrassSystem.LodCount; l++) { visible += sys.VisibleCounts[l]; v += (long)sys.VisibleCounts[l] * GrassSystem.LevelVertices(st, l); }
        return v;
    }

    string StatsText()
    {
        var tmp = (float[])_frameMs.Clone();
        System.Array.Sort(tmp);
        float ms = tmp[tmp.Length / 2];
        var sb = new System.Text.StringBuilder();
        sb.Append($"GpuFloraLab  CPU {ms:F2} ms/frame median ({1000f / Mathf.Max(0.01f, ms):F0} fps)\n");
        if (_perf != null) sb.Append(_perf.HudLines()).Append('\n');
        long total = 0;
        long gv = Vertices(_sys, settings, out int gvis);
        total += gv;
        sb.Append($"main grass: {gvis:N0} blades ({gv / 1000}k vertices), {_slots.Count} tiles   occlusion {(_occlusion ? "on" : "off")} (H){(_sys != null && _sys.HiZActive ? "" : ", no Hi-Z yet")}\n");
        long tv = Vertices(_thatchSys, settings.underLayer, out int tvis);
        total += tv;
        sb.Append($"thatch {(thatchEnabled ? "on" : "off")} (T): {tvis:N0} ({tv / 1000}k), {_thatchSlots.Count} tiles\n");
        // beds per group
        for (int g = 0; g < 5 && g < _plan.groups.Count; g++)
        {
            string gn = _plan.groups[g].name;
            int systems = 0, drawn = 0, vis = 0;
            long v = 0;
            foreach (var r in _beds)
            {
                if (r.group != gn) continue;
                if (r.sys != null) systems++;
                if (!r.drawn) continue;
                drawn++;
                v += Vertices(r.sys, r.copy, out int n);
                vis += n;
            }
            total += v;
            sb.Append($"{g + 1} {gn}: beds drawn {drawn}, systems {systems}, plants {vis:N0} ({v / 1000}k vertices)\n");
        }
        {
            int drawn = 0, vis = 0;
            long v = 0;
            foreach (var r in _plot) { if (!r.drawn) continue; drawn++; v += Vertices(r.sys, r.copy, out int n); vis += n; }
            total += v;
            sb.Append($"6 Mixed meadow {(plotEnabled ? "on" : "off")} (M): layers drawn {drawn}/{_plot.Count}, plants {vis:N0} ({v / 1000}k vertices)\n");
        }
        sb.Append($"grass-type total {total / 1000}k vertices\n");
        sb.Append(ShrubLine());
        TreeLines(sb);
        sb.Append(SeaLine());
        if (PlantCullFreeze.Active) sb.Append("\ncull frozen (F2): fly out to see what was drawn; F2 releases");
        return sb.ToString();
    }

    string ShrubLine()
    {
        string path = plantPath == GrassLab.ShrubPath.Renderers ? "renderers" : plantPath == GrassLab.ShrubPath.SystemMesh ? "system mesh bark" : "system tubes";
        string[] dbg = { "off", "branch level", "wind response" };
        if (!shrubsEnabled) return $"7 Shrubs off (J), path {path} (F3)";
        if (!SystemPath)
        {
            int built = 0, verts = 0, berries = 0;
            foreach (var s in _shrubs)
            {
                if (s == null || s.Data == null) continue;
                built += s.Data.Leaves.Length;
                verts += s.BarkVertsSubmitted;
                berries += s.Data.BerryCount;
            }
            return $"7 Shrubs on (J), path {path} (F3): {_shrubs.Count} shrubs, leaves built {built:N0} -> drawn near {_shrubCounts[0]:N0} / far {_shrubCounts[1]:N0}, bark verts {verts:N0}, berries {berries}   debug (K) {dbg[_shrubDebug]}";
        }
        string Sys(string name, ShrubSystem sys) => sys == null ? $"{name}: none" : sys.Stats.valid
            ? $"{name}: {sys.Stats.instancesVisible}/{sys.Stats.instances} visible, leaves near/far {sys.Stats.leavesNear:N0}/{sys.Stats.leavesFar:N0}, bark verts {sys.Stats.barkVertsSubmitted:N0}"
            : $"{name}: {sys.InstanceCount} instances, waiting for stats";
        return $"7 Shrubs on (J), path {path} (F3): {Sys("hazel", _hazelSystem)}   {Sys("bramble", _brambleSystem)}   debug (K) {dbg[_shrubDebug]}";
    }

    // One line per tree species: visible / placed, leaves near / far / shadow, bark verts, and the camera vertices per
    // visible tree (bark + 18 per near leaf + 10 per far leaf, as TREECOST) against the old oak's 27k.
    void TreeLines(System.Text.StringBuilder sb)
    {
        if (_trees.Count == 0) { sb.Append("\n8 Oaks / 9 Pines: no trees (species or tree materials missing)"); return; }
        sb.Append($"\n8 Oaks {(oaksDrawn ? "on" : "off")} (O), 9 Pines {(pinesDrawn ? "on" : "off")} (P), V Olives {(olivesDrawn ? "on" : "off")} (Shift+V), C New plants {(newTreesDrawn ? "on" : "off")} (Shift+C), path as the shrubs (F3, J)");
        sb.Append($"\ntree leaves: prep {(treeLeafPrep ? "on" : "off")} (F5), LOD {(treeLeafLod ? "on" : "off")} (F6), pads {(treePadCull ? "on" : "off")} (F7), cheap shadows {(treeCheapShadows ? "on" : "off")} (F8)");
        sb.Append($"\nleaf blobs (dense trees far away; their and many shrubs' shadows) {(leafBlobs ? "on" : "off")} (F9), their shadows {(leafBlobs && blobShadows ? "from blobs" : "from leaves")} (Shift+F9)");
        if (_pictures != null) sb.Append($"\nfar plants as pictures {(_pictures.on ? "on" : "off")} (Shift+F3): {_pictures.Away} of {_pictures.Plants}" + (_pictures.Waiting > 0 ? $", {_pictures.Waiting} kinds still to be photographed" : ""));
        if (!shrubsEnabled) return;
        for (int i = 0; i < GpuFloraLayout.AllTreeSpecies; i++)
        {
            int placed = 0;
            foreach (var t in _trees) if (t.tree.species == i) placed++;
            if (placed == 0) continue;
            string name = GpuFloraLayout.TreeName(i).ToLowerInvariant();
            if (i >= GpuFloraLayout.TreeSpeciesCount && SystemPath && (_treeSystems[i] == null || !_treeSystems[i].drawEnabled || _treeSystems[i].Stats.instancesVisible == 0)) continue;   // many: only those in view
            if (!TreeDrawn(i)) { sb.Append($"\n{name}: off"); continue; }
            int vis; long near, far, shadow, bark;
            string extra = "";
            if (SystemPath)
            {
                var sys = _treeSystems[i];
                if (sys == null) { sb.Append($"\n{name}: no system"); continue; }
                if (!sys.Stats.valid) { sb.Append($"\n{name}: {sys.InstanceCount} instances, waiting for stats"); continue; }
                vis = sys.Stats.instancesVisible; placed = sys.Stats.instances;
                near = sys.Stats.leavesNear; far = sys.Stats.leavesFar; shadow = sys.Stats.leavesShadow; bark = sys.Stats.barkVertsSubmitted;
                var st = sys.Stats;
                if (st.leafPrep)
                {
                    // Task 7d: near 18 / mid 6 / far 4 (quad; 10 with the LOD off), leaves + cards; shadow casters' vertices
                    int farV = treeLeafLod ? ShrubLeafLod.QuadVertices : ShrubLeafLod.OldFarVertices;
                    long leafV = 18L * (near + st.cardsNear) + 6L * (st.leavesMid + st.cardsMid) + farV * (far + st.cardsFar);
                    float perP = vis > 0 ? (bark + leafV) / (float)vis / 1000f : 0f;
                    extra = $"\n   records {st.drawnRecords:N0}/{st.drawnPool:N0}{(st.drawnRecords > st.drawnPool ? " FULL" : "")}, mid {st.leavesMid:N0}, cards near/mid/far/shadow {st.cardsNear:N0}/{st.cardsMid:N0}/{st.cardsFar:N0}/{st.cardsShadow:N0}, pads culled {st.padsCulled:N0}, shadow verts {st.leafShadowVerts:N0}, verts per visible tree {perP:F0}k (leaves + cards)";
                }
                else extra = $"\n   old path: cards near/far/shadow {st.cardsNear:N0}/{st.cardsFar:N0}/{st.cardsShadow:N0}, shadow verts {(shadow + st.cardsShadow) * FarLeafVerts:N0}";
            }
            else { vis = _treeVisible[i]; near = _treeLeafNear[i]; far = _treeLeafFar[i]; shadow = _treeLeafShadow[i]; bark = _treeBark[i]; }
            float per = vis > 0 ? (bark + NearLeafVerts * near + FarLeafVerts * far) / (float)vis / 1000f : 0f;
            sb.Append($"\n{name}: {vis}/{placed} visible, leaves near/far/shadow {near:N0}/{far:N0}/{shadow:N0}, bark verts {bark:N0}, verts per visible tree {per:F0}k (old oak {OldOakVerts / 1000}k)");
            sb.Append(extra);
        }
    }
}
