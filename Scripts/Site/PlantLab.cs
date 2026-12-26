using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// Scenes/PlantLab.unity: a piece of the generated world, life size, with the real trees and shrubs where PlantSolver puts them. Marching Cubes / Plant Lab makes the scene. SITE.md, "Plant Lab".
public class PlantLab : MonoBehaviour
{
    [Serializable] public class Place { public string name; [Tooltip("0..1 of the world, east and north.")] public Vector2 at; [Tooltip("Instead: the largest warm oasis in the ice.")] public bool oasis; [Tooltip("Instead of what grows there: one of every generated plant, in rows.")] public bool all; }
    public Place[] places =
    {
        new Place { name = "Mild wood", at = new Vector2(0.7337f, 0.84f) }, new Place { name = "Hills", at = new Vector2(0.7206f, 0.2369f) }, new Place { name = "Tree line", at = new Vector2(0.6335f, 0.8587f) },
        new Place { name = "Windy coast", at = new Vector2(0.2566f, 0.2583f) }, new Place { name = "Oasis in the ice", oasis = true }, new Place { name = "Washed coast", at = new Vector2(0.5641f, 0.8058f) },
        new Place { name = "Svaberg", at = new Vector2(0.2817f, 0.8098f) }, new Place { name = "Windy svaberg", at = new Vector2(0.3661f, 0.1742f) }, new Place { name = "Tjome", at = new Vector2(0.3492f, 0.7672f) }, new Place { name = "Skerries", at = new Vector2(0.3236f, 0.8485f) },
        new Place { name = "Beach and dunes", at = new Vector2(0.7864f, 0.2543f) }, new Place { name = "Cliffs and stacks", at = new Vector2(0.3996f, 0.3531f) }, new Place { name = "Coral reef", at = new Vector2(0.6838f, 0.5279f) }, new Place { name = "Basalt columns", at = new Vector2(0.8997f, 0.3902f) },
    };
    // Added to the scene's own places, for the plants of PlantBook
    static readonly Place[] kMore =
    {
        new Place { name = "Every plant", at = new Vector2(0.7020f, 0.1893f), all = true }, new Place { name = "Cool wood", at = new Vector2(0.6715f, 0.8521f) }, new Place { name = "River bank", at = new Vector2(0.7020f, 0.1893f) }, new Place { name = "Bog", at = new Vector2(0.7720f, 0.1750f) }, new Place { name = "Mountain heath", at = new Vector2(0.4086f, 0.1294f) },
        new Place { name = "Dry hills", at = new Vector2(0.4706f, 0.2862f) }, new Place { name = "Savanna", at = new Vector2(0.1134f, 0.6592f) }, new Place { name = "Tropical garden", at = new Vector2(0.0364f, 0.4069f) },
    };
    [Range(32f, 128f), Tooltip("Metres from the middle to the edge. Twice as far is four times the trees.")] public float half = 64f;
    public PlantSolverParams solver = new PlantSolverParams(); public GrassParams fields = new GrassParams(); [Tooltip("Small stands and more strays, so that a piece of land this size shows many kinds. Off: the solver's own numbers.")] public bool manyKinds = true;

    [Header("The world")] public TextAsset world, water, weather; public SiteSettings site; public PlantNeeds[] plants, grasses;
    [Header("How it is drawn")] public GrassSettings grass, straw, strawHead, stand, standAwn, flower, weed; public float grassDensity = 60f; public Color grassBase = new Color(0.13f, 0.30f, 0.06f), grassTip = new Color(0.58f, 0.74f, 0.27f);
    public ShrubSpecies[] oaks, pines, olives, hazels, brambles; [Tooltip("Bark and leaves the plants of PlantBook start from.")] public ShrubSpecies[] looks; public ComputeShader shrubSystem;
    public Material treeBark, treeLeaf, treeBarkCut, shrubBark, shrubLeaf, shrubPart, shrubCore, shrubTube;

    // ---- worked out on another thread
    sealed class Land { public bool all; public int n; public float[] height; public Color32[] ground; public sbyte[] grass, under; public float[] wide; public Color32[] wideGround; public List<PlantSpot> plants; public double x, z; public float mid; public string words; public float[] fine, ring; public Color32[] fineGround, ringGround; }      // fine, ring: only where there is svaberg, see SvabergPatch
    const float kCell = 0.5f, kSiteCell = 4f, kTile = 16f, kWide = 1000f, kFine = 0.25f, kRing = 256f, kRingCell = 2f; const int kWideN = 64;
    WorldData _data; SiteWater _water; SiteModel _sites; PlantSolver _solver; string _solverOf; PlantKind[] _kinds; Thread _work; volatile Land _done; volatile string _wrong, _doing; Land _land; int _place; bool _again;

    Camera _cam; GrassLabController _ctl; Mesh _mesh, _wideMesh, _ringMesh, _seaMesh; Texture2D _ringTex; Material _ringMat, _seaMat; GameObject _ring, _sea; Texture2D _tex, _wideTex; Material _mat, _wideMat; GameObject _ground, _wide; readonly List<Mesh> _tiles = new List<Mesh>(); sealed class Field { public GrassSystem sys; public GrassSettings copy; public readonly List<GrassSystem.Slot> slots = new List<GrassSystem.Slot>(); } readonly List<Field> _fields = new List<Field>(); PlantKind[] _low; string[] _lowNames;
    readonly Dictionary<ShrubSpecies, ShrubSystem> _systems = new Dictionary<ShrubSpecies, ShrubSystem>(); readonly Dictionary<ShrubSpecies, List<int>> _stands = new Dictionary<ShrubSpecies, List<int>>(); readonly HashSet<string> _missing = new HashSet<string>(); int _drawn; float _ms = 16f;

    void Start()
    {
        FillDefaults(); { var l = new List<Place>(places); foreach (var q in kMore) if (!l.Exists(o => o.name == q.name)) l.Add(q); places = l.ToArray(); } _cam = Camera.main; if (_cam == null) { _wrong = "no camera"; return; } _ctl = _cam.GetComponent<GrassLabController>(); if (_ctl == null) _ctl = _cam.gameObject.AddComponent<GrassLabController>(); GrassLabController.PanelAt += OnPanel; Go(0);
    }
    void OnDestroy()
    {
        GrassLabController.PanelAt -= OnPanel; _work?.Join(20000); _queue.Clear(); foreach (var g in _growing) g.work.Join(20000); _growing.Clear(); _pictures?.Dispose(); _pictures = null; foreach (var s in _systems.Values) s.Dispose(); _systems.Clear(); foreach (var s in _made) TreeGenerator.Release(s); _made.Clear(); ClearLand();
    }
    void FillDefaults()
    {
#if UNITY_EDITOR
        const string root = "Assets/TerrainGen/"; T L<T>(T now, string path) where T : UnityEngine.Object => now != null ? now : UnityEditor.AssetDatabase.LoadAssetAtPath<T>(root + path);
        T[] All<T>(T[] now, params string[] names) where T : UnityEngine.Object { if (now != null && now.Length > 0) return now; var l = new List<T>(); foreach (var s in names) { var a = L<T>(null, s + ".asset"); if (a != null) l.Add(a); } return l.ToArray(); }
        world = L(world, "Config/WorldLab/World.bytes"); water = L(water, "Config/WorldLab/Water.bytes"); weather = L(weather, "Config/WorldLab/Weather.bytes"); site = L(site, "Config/Site/Site.asset"); grass = L(grass, "Config/GrassSettings.asset"); shrubSystem = L(shrubSystem, "Shaders/Compute/ShrubSystem.compute");
        string p = "Config/Site/Plants/", s2 = "Config/Shrub/", m = "Materials/"; { var l = new List<string> { p + "Pine", p + "Oak", p + "Olive", p + "Hazel", p + "Bramble" }; foreach (var q in PlantBook.All) if (!l.Contains(p + q.plant)) l.Add(p + q.plant); plants = All(plants, l.ToArray()); } looks = All(looks, Array.ConvertAll(PlantBook.Looks, q => s2 + q)); if (grasses == null || grasses.Length == 0) { var l = new List<PlantNeeds>(); foreach (var k in kLooks) { var a = L<PlantNeeds>(null, "Config/Site/Grasses/" + k.name + ".asset"); if (a != null) l.Add(a); } foreach (var k in WildFlowers.Names) { var a = L<PlantNeeds>(null, "Config/Site/Grasses/" + k + ".asset"); if (a != null) l.Add(a); } grasses = l.ToArray(); }
        GrassSettings G(GrassSettings now, string s) => L(now, "Config/Grass" + s + "Settings.asset"); straw = G(straw, "Straw"); strawHead = G(strawHead, "StrawHead"); stand = G(stand, "Stand"); standAwn = G(standAwn, "StandAwn"); flower = G(flower, "Flower"); weed = G(weed, "Weed");
        oaks = All(oaks, s2 + "OakTree", s2 + "OakTreeCalm", s2 + "SummerOak", s2 + "SummerOakCalm"); olives = All(olives, s2 + "OliveTree"); hazels = All(hazels, s2 + "HazelShrub"); brambles = All(brambles, s2 + "BrambleShrub"); pines = All(pines, s2 + "PineFormalUpright", s2 + "PineInformalUpright", s2 + "PineSlanting", s2 + "PineWindswept", s2 + "PineLiterati", s2 + "PineAncient", s2 + "PineHighCrown");
        treeBark = L(treeBark, m + "TreeBarkInstanced.mat"); treeLeaf = L(treeLeaf, m + "TreeLeafInstanced.mat"); treeBarkCut = L(treeBarkCut, m + "TreeBarkInstancedCut.mat"); shrubBark = L(shrubBark, m + "ShrubBarkInstanced.mat"); shrubLeaf = L(shrubLeaf, m + "ShrubLeafInstanced.mat"); shrubPart = L(shrubPart, m + "ShrubPartInstanced.mat"); shrubCore = L(shrubCore, m + "ShrubCoreInstanced.mat"); shrubTube = L(shrubTube, m + "ShrubTube.mat");
#endif
    }

    // Which layer and kind of it draws a low plant
    struct Look { public string name, type; public GpuFloraLayout.Layer layer; public bool blades; }
    static Look K(string name, GpuFloraLayout.Layer layer, string type) => new Look { name = name, layer = layer, type = type };
    static readonly Look[] kLooks =
    {
        new Look { name = "Meadow", type = "meadow", blades = true }, new Look { name = "ShortDry", type = "short dry", blades = true },
        K("Timothy", GpuFloraLayout.Layer.Straw, "timothy"), K("Foxtail", GpuFloraLayout.Layer.Straw, "foxtail"), K("DryReed", GpuFloraLayout.Layer.Straw, "dry reed"), K("ReedPlume", GpuFloraLayout.Layer.StrawHead, "reed plume"), K("NoddingOat", GpuFloraLayout.Layer.StrawHead, "nodding oat"), K("FoxtailBarley", GpuFloraLayout.Layer.StrawHead, "foxtail barley"),
        K("WildOat", GpuFloraLayout.Layer.StandAwn, "wild oat"), K("WildBarley", GpuFloraLayout.Layer.StandAwn, "barley"), K("WildWheat", GpuFloraLayout.Layer.Stand, "wheat"), K("WildRye", GpuFloraLayout.Layer.Stand, "rye"),
        K("Daisy", GpuFloraLayout.Layer.Flower, "daisy"), K("Buttercup", GpuFloraLayout.Layer.Flower, "buttercup"), K("Violet", GpuFloraLayout.Layer.Flower, "violet cluster"), K("Poppy", GpuFloraLayout.Layer.Flower, "poppy"), K("Cornflower", GpuFloraLayout.Layer.Flower, "cornflower"), K("Yarrow", GpuFloraLayout.Layer.Flower, "yarrow"), K("Dandelion", GpuFloraLayout.Layer.Flower, "dandelion"),
        K("Clover", GpuFloraLayout.Layer.Weed, "white clover"), K("Plantain", GpuFloraLayout.Layer.Weed, "plantain"), K("Fern", GpuFloraLayout.Layer.Weed, "fern"), K("Sorrel", GpuFloraLayout.Layer.Weed, "sorrel"),
    };
    GrassSettings Layer(in Look k) => k.blades ? grass : k.layer == GpuFloraLayout.Layer.Straw ? straw : k.layer == GpuFloraLayout.Layer.StrawHead ? strawHead : k.layer == GpuFloraLayout.Layer.Stand ? stand : k.layer == GpuFloraLayout.Layer.StandAwn ? standAwn : k.layer == GpuFloraLayout.Layer.Flower ? flower : weed;

    void Go(int place)
    {
        if (_work != null) { _again = true; _place = place; return; } _place = place; _wrong = null;
        if (world == null || water == null || weather == null || site == null || plants == null || plants.Length == 0) { _wrong = "The world or the plant files are missing (Config/WorldLab, Config/Site/Plants)."; return; }
        byte[] w = null, q = null, a = null; if (_data == null) { w = world.bytes; q = water.bytes; a = weather.bytes; site.Read(out var soils, out var steep, out var numbers); _kinds = Array.ConvertAll(plants, p => p.Kind); _names = Array.ConvertAll(plants, p => p.name); _low = Array.ConvertAll(grasses, p => p.Kind); _lowNames = Array.ConvertAll(grasses, p => p.name); _soils = soils; _steep = steep; _numbers = numbers; _stamps = site.Stamps(); }
        var at = places[Mathf.Clamp(place, 0, places.Length - 1)]; var use = solver.Copy(); if (manyKinds) { use.standSize = Mathf.Min(use.standSize, 45f); use.strays = Mathf.Max(use.strays, 0.3f); } string of = JsonUtility.ToJson(use); float h = Mathf.Round(half / (kTile / 2f)) * (kTile / 2f); var sown = fields.Copy();
        _work = new Thread(() => { try { _done = Work(w, q, a, at, use, of, h, sown); } catch (Exception e) { _wrong = e.GetType().Name + ": " + e.Message; Debug.LogException(e); } }) { IsBackground = true, Name = "PlantLab" }; _work.Start();
    }
    // One of each model of PlantBook: shrubs in front (south), the trees behind them. seed: which one
    List<PlantSpot> Rows(Land l, float h)
    {
        var o = new List<PlantSpot>(); foreach (bool tree in new[] { false, true })
        {
            var some = new List<int>(); for (int i = 0; i < PlantBook.All.Length; i++) if (KindOf(PlantBook.All[i].plant) >= 0 && _kinds[KindOf(PlantBook.All[i].plant)].tree == tree) some.Add(i); int across = tree ? 7 : 12; float step = 2f * h * 0.94f / across, deep = tree ? 17f : 6f, z0 = tree ? h - 10f : -0.42f * h;
            for (int i = 0; i < some.Count; i++) { var m = PlantBook.All[some[i]]; int k = KindOf(m.plant); float high = m.Height; o.Add(new PlantSpot { x = l.x + h + (i % across - (across - 1) * 0.5f) * step + (i / across % 2 - 0.5f) * step * 0.4f, z = l.z + h + z0 - (i / across) * deep, kind = k, height = high, crown = _kinds[k].form.crown * high / _kinds[k].form.height, room = 1f, fit = 1f, age = 1f, strong = 5f, seed = (uint)some[i] }); }
        }
        return o;
    }
    int KindOf(string plant) => Array.IndexOf(_names, plant); string[] _names;
    SoilTraits[] _soils; float[] _steep; SiteParams _numbers; IslandStamp[] _stamps;

    Land Work(byte[] w, byte[] q, byte[] a, Place at, PlantSolverParams use, string of, float h, GrassParams sown)
    {
        if (w != null)
        {
            _sites = SiteModel.Read(w, q, a, _soils, _steep, _numbers, _stamps, t => _doing = t); _data = _sites.world; _water = _sites.water;
        }
        if (_solver == null || of != _solverOf) { _solver = new PlantSolver(_kinds, new WorldSites(_sites), use); _solverOf = of; }
        double cx = at.at.x * _data.SizeX, cz = at.at.y * _data.SizeZ;
        if (at.oasis) { float most = 0f; foreach (var o in _sites.warmth.Within(0, 0, _data.SizeX, _data.SizeZ)) if (o.size > most && _sites.SummerWithoutWarmth(o.x, o.z) < -3f) { most = o.size; cx = o.x; cz = o.z; } if (most == 0f) throw new Exception("this world has no oasis in the ice"); }
        var l = new Land { n = Mathf.RoundToInt(2f * h / kCell) + 1, x = cx - h, z = cz - h }; _doing = "shaping the ground"; l.mid = _data.Height(cx, cz); l.height = new float[l.n * l.n]; for (int j = 0; j < l.n; j++) for (int i = 0; i < l.n; i++) l.height[j * l.n + i] = _data.Height(l.x + i * kCell, l.z + j * kCell) - l.mid;
        SvabergPatch rock = null; float covered = h; { bool any = false; for (int i = 0; i < 81 && !any; i++) { var c = _sites.At(cx + (i % 9 - 4) * h / 4, cz + (i / 9 - 4) * h / 4); any = c.raised.washed > 0.05f || c.shore.on > 0.05f; } if (any) {
            _doing = "splitting the rock"; float Own(double ox, double oz) => _data.Height(ox, oz); Color32 Rest(SiteConditions c) => Colour(c); rock = new SvabergPatch(_sites, Own, Rest, l.x, l.z, 2f * h, kFine); l.fine = Array.ConvertAll(rock.height, v => v - l.mid); for (int j = 0; j < l.n; j++) for (int i = 0; i < l.n; i++) l.height[j * l.n + i] = l.fine[2 * j * rock.n + 2 * i];
            _doing = "colouring the rock"; l.fineGround = rock.Picture(2048);
            covered = Mathf.Max(kRing, h + 32f); var round = new SvabergPatch(_sites, Own, Rest, cx - covered, cz - covered, 2f * covered, kRingCell); l.ringGround = round.Picture(1024); l.ring = new float[round.height.Length]; for (int i = 0; i < l.ring.Length; i++) { double ox = round.x + i % round.n * kRingCell - cx, oz = round.z + i / round.n * kRingCell - cz; l.ring[i] = round.height[i] - l.mid - (Math.Abs(ox) < h - 2f && Math.Abs(oz) < h - 2f ? 8f : 0.25f); } } }
        l.wide = new float[(kWideN + 1) * (kWideN + 1)]; l.wideGround = new Color32[l.wide.Length]; for (int j = 0; j <= kWideN; j++) for (int i = 0; i <= kWideN; i++) { double x = cx + (i * 2.0 / kWideN - 1.0) * kWide, z = cz + (j * 2.0 / kWideN - 1.0) * kWide; bool under = Math.Abs(x - cx) < covered + 1f && Math.Abs(z - cz) < covered + 1f; l.wide[j * (kWideN + 1) + i] = _data.Height(x, z) - l.mid - (under ? 8f : 0.4f); l.wideGround[j * (kWideN + 1) + i] = Colour(_sites.At(x, z)); }

        _doing = "planting"; l.all = at.all; l.plants = at.all ? Rows(l, h) : _solver.Within(l.x, l.z, l.x + 2 * h, l.z + 2 * h);

        _doing = "sowing grass"; int m = Mathf.RoundToInt(2f * h / kSiteCell) + 1; var at4 = new SiteConditions[m * m]; l.ground = new Color32[m * m]; for (int j = 0; j < m; j++) for (int i = 0; i < m; i++) { var c = _sites.At(l.x + i * kSiteCell, l.z + j * kSiteCell); l.ground[j * m + i] = Colour(c); at4[j * m + i] = c; }
        int g = l.n - 1; var light = new float[g * g]; for (int i = 0; i < light.Length; i++) light[i] = 1f;
        foreach (var t in l.plants)      // shade, and nothing at a trunk
        {
            float tx = (float)(t.x - l.x) / kCell, tz = (float)(t.z - l.z) / kCell, r = t.crown / kCell; for (int j = Mathf.Max(0, (int)(tz - r)); j <= Mathf.Min(g - 1, (int)(tz + r)); j++) for (int i = Mathf.Max(0, (int)(tx - r)); i <= Mathf.Min(g - 1, (int)(tx + r)); i++) { float d = Mathf.Sqrt((i + 0.5f - tx) * (i + 0.5f - tx) + (j + 0.5f - tz) * (j + 0.5f - tz)) * kCell; light[j * g + i] *= d < 0.25f + 0.03f * t.height ? 0f : 1f - _kinds[t.kind].form.casts * SiteRules.Smooth(t.crown, 0.6f * t.crown, d); }
        }
        var low = new GrassSolver(_low, sown); l.grass = new sbyte[g * g]; l.under = new sbyte[g * g]; int lawn = Array.IndexOf(_lowNames, "Meadow"), dry = Array.IndexOf(_lowNames, "ShortDry");
        for (int j = 0; j < g; j += 2)       // the mixture every metre, the kind on every half
            for (int i = 0; i < g; i += 2)
            {
                float x = (i + 1f) * kCell / kSiteCell, z = (j + 1f) * kCell / kSiteCell; int u = Mathf.Min((int)x, m - 2), v = Mathf.Min((int)z, m - 2); var c = Blend(Blend(at4[v * m + u], at4[v * m + u + 1], x - u), Blend(at4[(v + 1) * m + u], at4[(v + 1) * m + u + 1], x - u), z - v); int o = j * g + i; var on = new Svaberg.Shape(); float washed = 0f; if (rock != null) { washed = rock.At(l.x + (i + 1) * kCell, l.z + (j + 1) * kCell).washed; on = rock.shape[(2 * j + 2) * rock.n + 2 * i + 2]; float deepest = 0f; for (int b = 0; b < 9; b++) deepest = Mathf.Max(deepest, rock.shape[(2 * j + 1 + b / 3) * rock.n + 2 * i + 1 + b % 3].soil); c.soilDepth = Mathf.Lerp(c.soilDepth, deepest, washed); }
                var mix = low.At(l.x + (i + 1) * kCell, l.z + (j + 1) * kCell, c, 1f - 0.25f * (light[o] + light[o + 1] + light[o + g] + light[o + g + 1])); int under = c.moisture > 0.32f ? lawn : dry; bool bare = false; if (_data.shores != null) { var sh = _data.ShoreAt(l.x + (i + 1) * kCell, l.z + (j + 1) * kCell); bare = sh.on > 0.3f && (sh.rock > 0.5f || sh.coral > 0.3f || l.height[(j + 1) * l.n + i + 1] + l.mid < 2.2f); }
                for (int b = 0; b < 2; b++) for (int q2 = 0; q2 < 2; q2++) { int e = o + b * g + q2, k = light[e] <= 0f || bare || (washed > 0.5f && !Roots(rock, i + q2, j + b)) ? -1 : low.On(l.x + (i + q2 + 0.5) * kCell, l.z + (j + b + 0.5) * kCell, mix); l.grass[e] = (sbyte)k; bool blades = k >= 0 && (k == lawn || k == dry); l.under[e] = (sbyte)(k < 0 || blades || c.moisture > 0.85f || (TerrainNoise.Hash((uint)(i + q2), (uint)(j + b), 91u) & 255u) > 140u ? -1 : under); }
            }
        var s = _sites.At(cx, cz); l.words = $"{s.ground}, {s.height:0} m high; summer {s.summer:0} C, winter {s.winter:0} C; moisture {s.moisture:0.00}, soil {s.soilDepth:0.0} m, rich {s.richness:0.00}; strong wind {s.wind.strong:0} m/s"; _doing = null; return l;
    }
    static bool Roots(SvabergPatch r, int i, int j) { var s = r.shape[(2 * j + 1) * r.n + 2 * i + 1]; return s.soil > 0.05f && s.gravel < 0.6f; }      // the half metre's middle
    // As they look, in the order of SiteGround; GroundType.mapColour is for telling them apart on a map
    internal static readonly Color32[] _colours = { C(201, 178, 134), C(176, 128, 88), C(186, 178, 163), C(122, 118, 112), C(158, 98, 70), C(140, 134, 124), C(92, 70, 50), C(84, 96, 48), C(214, 228, 236), C(190, 178, 92) };
    static Color32 C(byte r, byte g, byte b) => new Color32(r, g, b, 255);
    static SiteConditions Blend(in SiteConditions a, in SiteConditions b, float t)
    {
        var c = t < 0.5f ? a : b; c.summer = Mathf.Lerp(a.summer, b.summer, t); c.winter = Mathf.Lerp(a.winter, b.winter, t); c.moisture = Mathf.Lerp(a.moisture, b.moisture, t); c.soilDepth = Mathf.Lerp(a.soilDepth, b.soilDepth, t); c.richness = Mathf.Lerp(a.richness, b.richness, t); c.degrees = Mathf.Lerp(a.degrees, b.degrees, t); c.salt = Mathf.Lerp(a.salt, b.salt, t); c.wind.strong = Mathf.Lerp(a.wind.strong, b.wind.strong, t); return c;
    }
    Color32 Colour(in SiteConditions s) => s.Colour(_colours);

    // ---- ground and grass
    float Height(float x, float z)
    {
        var l = _land; if (l == null) return 0f; float h = (l.n - 1) * kCell * 0.5f, cell = l.fine != null ? kFine : kCell; var g = l.fine ?? l.height; int n = l.fine != null ? (l.n - 1) * 2 + 1 : l.n; float u = Mathf.Clamp((x + h) / cell, 0f, n - 1.001f), v = Mathf.Clamp((z + h) / cell, 0f, n - 1.001f); int i = (int)u, j = (int)v, c = j * n + i; return Mathf.Lerp(Mathf.Lerp(g[c], g[c + 1], u - i), Mathf.Lerp(g[c + n], g[c + n + 1], u - i), v - j);
    }
    void ClearLand()
    {
        foreach (var f in _fields) { f.sys.Dispose(); Destroy(f.copy); } _fields.Clear(); _sown = false; foreach (var o in _tiles) Destroy(o); _tiles.Clear(); foreach (var o in new UnityEngine.Object[] { _mesh, _wideMesh, _tex, _wideTex, _mat, _wideMat, _ground, _wide, _ringMesh, _ringTex, _ringMat, _ring, _seaMesh, _seaMat, _sea }) if (o != null) Destroy(o); _mesh = _wideMesh = null; _tex = _wideTex = null; _mat = _wideMat = null; _ground = _wide = null; _ringMesh = _seaMesh = null; _ringTex = null; _ringMat = _seaMat = null; _ring = _sea = null;
    }
    static Mesh Grid(string name, int n, float half, float[] height, float hole = 0f)      // hole: nothing inside this distance, finer ground lies there
    {
        var v = new Vector3[n * n]; var uv = new Vector2[n * n]; var t = new List<int>((n - 1) * (n - 1) * 6); float c = 2f * half / (n - 1);
        for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) { v[j * n + i] = new Vector3(i * c - half, height[j * n + i], j * c - half); uv[j * n + i] = new Vector2(i / (n - 1f), j / (n - 1f)); if (i == n - 1 || j == n - 1) continue; float bx = i * c - half, bz = j * c - half; if (Mathf.Min(bx, bz) >= -hole - 0.01f && Mathf.Max(bx, bz) + c <= hole + 0.01f) continue; int a = j * n + i; t.Add(a); t.Add(a + n); t.Add(a + 1); t.Add(a + 1); t.Add(a + n); t.Add(a + n + 1); }
        var m = new Mesh { name = name, indexFormat = IndexFormat.UInt32, vertices = v, uv = uv }; m.SetTriangles(t, 0); m.RecalculateNormals(); m.RecalculateBounds(); return m;
    }
    Color _tint;      // the ground is dimmed to go with the lawns; bare rock is not
    GameObject Show(string name, Mesh mesh, Color32[] colours, out Texture2D tex, out Material mat)
    {
        int n = Mathf.RoundToInt(Mathf.Sqrt(colours.Length)); tex = new Texture2D(n, n, TextureFormat.RGBA32, true, false) { wrapMode = TextureWrapMode.Clamp, name = name }; tex.SetPixels32(colours); tex.Apply(true, true); var sh = Shader.Find("MarchingCubes/Sky Lit"); if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit"); mat = new Material(sh); if (mat.HasProperty("_BaseMap")) mat.SetTexture("_BaseMap", tex); if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", _tint); if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0.05f);
        var g = new GameObject(name); g.transform.SetParent(transform, false); g.AddComponent<MeshFilter>().sharedMesh = mesh; g.AddComponent<MeshRenderer>().sharedMaterial = mat; return g;
    }

    [StructLayout(LayoutKind.Sequential)] struct Vert { public Vector3 pos, normal; public Vector4 color; }
    static readonly VertexAttributeDescriptor[] kLayout = { new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3), new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3), new VertexAttributeDescriptor(VertexAttribute.Color, VertexAttributeFormat.Float32, 4) };
    // Each kind has its own GrassSystem over the triangles it stands on, a tile of 16 m at a time (the layout GrassSystem reads)
    bool _sown;
    void Sow(in GrassSystem.BiomeParams biome)
    {
        _sown = true; bool first = true; for (int k = 0; k < _lowNames.Length; k++)
        {
            int look = Array.FindIndex(kLooks, q => q.name == _lowNames[k]); var wild = look < 0 ? WildFlowers.Settings(flower, _lowNames[k]) : null; if (look < 0 && wild == null) continue; var L = look >= 0 ? kLooks[look] : K(_lowNames[k], GpuFloraLayout.Layer.Flower, _lowNames[k]); var from = wild != null ? wild : Layer(L); if (from == null || from.types == null) { _missing.Add(L.name); continue; } int type = Array.FindIndex(from.types, q => q.name == L.type); if (type < 0) { _missing.Add(L.name); continue; }
            var tiles = Tiles(k); if (tiles.Count == 0) { if (wild != null) Destroy(wild); continue; } GrassSettings copy;
            if (L.blades) { copy = Instantiate(from); copy.hideFlags = HideFlags.HideAndDontSave; copy.types = new[] { from.types[type] }; copy.typeMap = null; } else { var fill = GpuFloraLab.FillFor(L.layer); fill.capacity = Room(tiles); copy = GpuFloraLab.BedCopy(from, type, fill, 40f); copy.maxVisiblePerLod = wild != null ? 16384 : 32768; if (wild != null) Destroy(wild); }
            copy.maxSlots = tiles.Count; var f = new Field { copy = copy, sys = new GrassSystem(copy) }; _fields.Add(f);
            foreach (var (mesh, at) in tiles) { var slot = f.sys.Acquire(); if (slot == null) break; var box = mesh.bounds; box.center += at; slot.bounds = box; slot.visible = true; f.sys.Scatter(slot, mesh, Matrix4x4.Translate(at), 0, biome, Vector4.zero); slot.version = 1; f.slots.Add(slot); }
            if (L.blades && first) { f.sys.PublishGroundGlobals(); first = false; }
        }
        GrassCoverageBake.ClearGlobals();
    }
    // Stems a tile must hold: 8192 for a full one, less where the kind has only a corner of each
    static int Room(List<(Mesh, Vector3)> tiles) { uint most = 0; foreach (var (m, _) in tiles) most = Math.Max(most, m.GetIndexCount(0)); return Mathf.Clamp(Mathf.CeilToInt(8192f * 1.5f * (most / 6) * kCell * kCell / (kTile * kTile)), 512, 8192); }
    List<(Mesh, Vector3)> Tiles(int kind)
    {
        int per = Mathf.RoundToInt(kTile / kCell), side = (_land.n - 1) / per; float half = (_land.n - 1) * kCell * 0.5f; var o = new List<(Mesh, Vector3)>(); var idx = new List<uint>(); var v = new Vert[(per + 1) * (per + 1)];
        for (int tz = 0; tz < side; tz++)
            for (int tx = 0; tx < side; tx++)
            {
                idx.Clear(); for (int j = 0; j < per; j++) for (int i = 0; i < per; i++) { int e = (tz * per + j) * (_land.n - 1) + tx * per + i; if (_land.grass[e] != kind && _land.under[e] != kind) continue; uint a = (uint)(j * (per + 1) + i), b = a + 1, c = a + (uint)per + 1, d = c + 1; idx.Add(a); idx.Add(c); idx.Add(b); idx.Add(b); idx.Add(c); idx.Add(d); } if (idx.Count == 0) continue;
                float lo = 1e9f, hi = -1e9f; var at = new Vector3(tx * kTile - half, 0f, tz * kTile - half); for (int j = 0; j <= per; j++) for (int i = 0; i <= per; i++) { float x = at.x + i * kCell, z = at.z + j * kCell, y = Height(x, z); v[j * (per + 1) + i] = new Vert { pos = new Vector3(i * kCell, y, j * kCell), normal = new Vector3(Height(x - kCell, z) - Height(x + kCell, z), 2f * kCell, Height(x, z - kCell) - Height(x, z + kCell)).normalized, color = new Vector4(0f, 0f, 0f, 1f) }; lo = Mathf.Min(lo, y); hi = Mathf.Max(hi, y); }
                var box = new Bounds(new Vector3(kTile / 2f, (lo + hi) / 2f, kTile / 2f), new Vector3(kTile, hi - lo + 0.01f, kTile)); var m = new Mesh { name = "PlantLab grass", indexFormat = IndexFormat.UInt32 }; m.vertexBufferTarget |= GraphicsBuffer.Target.Raw; m.indexBufferTarget |= GraphicsBuffer.Target.Raw; m.SetVertexBufferParams(v.Length, kLayout); m.SetVertexBufferData(v, 0, 0, v.Length); m.SetIndexBufferParams(idx.Count, IndexFormat.UInt32); m.SetIndexBufferData(idx, 0, 0, idx.Count);
                m.subMeshCount = 1; m.SetSubMesh(0, new SubMeshDescriptor(0, idx.Count) { bounds = box, vertexCount = v.Length }, MeshUpdateFlags.DontRecalculateBounds); m.bounds = box; _tiles.Add(m); o.Add((m, at));
            }
        return o;
    }

    // ---- trees and shrubs
    // Each species is built on threads of its own, some at a time, and stands as soon as it is ready
    sealed class Growing { public ShrubSpecies sp; public bool tree, ended; public List<ShrubBuild.BuildJob> jobs; public ShrubData[] built; public Exception[] errors; public Thread work; }
    readonly Queue<(ShrubSpecies sp, bool tree)> _queue = new Queue<(ShrubSpecies, bool)>(); readonly List<Growing> _growing = new List<Growing>(); readonly Dictionary<ShrubSpecies, List<PlantSpot>> _wanted = new Dictionary<ShrubSpecies, List<PlantSpot>>(); readonly HashSet<ShrubSpecies> _failed = new HashSet<ShrubSpecies>();
    void Grow()
    {
        for (int i = 0; i < _growing.Count; i++) { var g = _growing[i]; if (!g.work.Join(0)) continue; _growing.RemoveAt(i); Ready(g); break; }      // one a frame
        while (_queue.Count > 0 && _growing.Count < Mathf.Clamp(SystemInfo.processorCount / 4, 1, 4))
        {
            var (sp, tree) = _queue.Dequeue(); if (!_wanted.ContainsKey(sp)) continue; var g = new Growing { sp = sp, tree = tree, jobs = new List<ShrubBuild.BuildJob>() };
            try { foreach (uint seed in sp.variantSeeds != null && sp.variantSeeds.Length > 0 ? sp.variantSeeds : new[] { 23u }) g.jobs.Add(ShrubBuild.Job(sp, seed)); } catch (Exception e) { Debug.LogException(e, this); _failed.Add(sp); _missing.Add(sp.name); continue; }
            g.work = new Thread(() => g.built = ShrubBuild.BuildMany(g.jobs, 3, out g.errors), 16 * 1024 * 1024) { IsBackground = true, Name = "PlantLab plants" }; g.work.Start(); _growing.Add(g);
        }
    }
    void Ready(Growing g)
    {
        if (!_wanted.TryGetValue(g.sp, out var spots) || _systems.ContainsKey(g.sp)) return; var s = System(g.sp, g.tree); if (s == null) { _failed.Add(g.sp); _missing.Add(g.sp.name); return; }
        for (int i = 0; i < g.built.Length; i++) { if (g.errors[i] != null || g.built[i] == null) { if (g.errors[i] != null) Debug.LogException(g.errors[i], this); continue; } ShrubBuild.CreateMeshes(g.built[i], g.jobs[i].name); s.AddVariant(g.built[i]); }
        if (s.VariantCount == 0) { s.Dispose(); _failed.Add(g.sp); _missing.Add(g.sp.name); return; } _systems[g.sp] = s; _stands[g.sp] = new List<int>(); foreach (var p in spots) Stand(g.sp, p);
    }
    ShrubSystem System(ShrubSpecies sp, bool tree)
    {
        bool leafy = sp.UsesTreeLeaf; var bark = leafy ? treeBark : shrubBark; var leaf = leafy ? treeLeaf : shrubLeaf; if (shrubSystem == null || bark == null || leaf == null) return null;
        var set = tree ? ShrubSystemSettings.TreeScale() : new ShrubSystemSettings(); set.instanceCapacity = 4096; set.barkListCapacity = 512; if (tree) { set.leafListCapacity *= _made.Contains(sp) ? 2 : 4; set.cardListCapacity *= 4; } else { set.leafListCapacity = 131072; set.coreListCapacity = 32768; } set.partListCapacity = 32768;
        if (leafy && !tree) { float high = sp.build.heightRange.y; set.thinStart = 6f; set.thinEnd = 40f; set.keepFar = 0.3f; set.barkLodDistances = new Vector2(Mathf.Clamp(4f * high, 2.5f, 10f), Mathf.Clamp(9f * high, 6f, 24f)); set.barkLodFade = 1f; }      // many small ones close together
        if (sp.build != null) set.ForSize(sp.build.heightRange.y);      // simpler sooner, by its height
        var s = new ShrubSystem(sp, shrubSystem, bark, leaf, shrubTube, set) { statsCamera = _cam }; if (leafy) s.CutBarkTemplate = treeBarkCut; else s.coreMaterial = shrubCore; s.partMaterial = shrubPart; return s;
    }

    // Which of the pines: bent on windy ground, leaning where it blows a good deal, gnarled where it has it hard, straight in a wood
    public static string PineStyle(in PlantSpot p)
    {
        uint h = p.seed >> 5; if (p.strong > 11f) return "PineWindswept"; if (p.strong > 8.5f && h % 3 == 0) return "PineSlanting"; if (p.fit < 0.4f) return h % 2 == 0 ? "PineAncient" : "PineLiterati"; if (p.strong < 6f) return h % 2 == 0 ? "PineHighCrown" : "PineFormalUpright"; return h % 3 == 0 ? "PineHighCrown" : "PineInformalUpright";
    }
    // A look of a plant: an asset, or a model of PlantBook with all, half or a quarter of its leaves. All looks of a plant are equal, by how many shapes each has
    sealed class Form { public ShrubSpecies asset; public PlantModel model; public readonly ShrubSpecies[] made = new ShrubSpecies[3]; public float low, high; public int shapes; }
    readonly Dictionary<string, List<Form>> _forms = new Dictionary<string, List<Form>>(); readonly List<ShrubSpecies> _made = new List<ShrubSpecies>();
    List<Form> Forms(string kind)
    {
        if (_forms.TryGetValue(kind, out var l)) return l; _forms[kind] = l = new List<Form>(); var from = kind == "Pine" ? pines : kind == "Oak" ? oaks : kind == "Olive" ? olives : kind == "Hazel" ? hazels : kind == "Bramble" ? brambles : null;
        if (from != null) foreach (var s in from) if (s != null) l.Add(new Form { asset = s, low = s.build.heightRange.x, high = s.build.heightRange.y, shapes = s.variantSeeds != null ? Mathf.Max(1, s.variantSeeds.Length) : 1 });
        foreach (var m in PlantBook.Of(kind)) l.Add(new Form { model = m, low = 0.9f * m.Height, high = 1.1f * m.Height, shapes = m.seeds.Length }); return l;
    }
    Form FormOf(in PlantSpot p)
    {
        string kind = plants[p.kind].name; var l = Forms(kind); if (l.Count == 0) return null; if (_land.all) { var m = PlantBook.All[p.seed]; return l.Find(f => f.model == m); }
        if (kind == "Pine") { string want = PineStyle(p); foreach (var f in l) if (f.asset != null && f.asset.name == want) return f; }
        int all = 0; Form near = null; float off = 1e9f; foreach (var f in l) { if (Suits(f, p.height)) all += f.shapes; float d = Mathf.Abs(Mathf.Log(p.height * 2f / (f.low + f.high))); if (d < off) { off = d; near = f; } } if (all == 0) return near;
        int pick = (int)((p.seed >> 7) % (uint)all); foreach (var f in l) if (Suits(f, p.height)) { pick -= f.shapes; if (pick < 0) return f; } return near;
    }
    static bool Suits(Form f, float height) => height >= 0.75f * f.low && height <= 1.25f * f.high;
    ShrubSpecies Species(Form f, bool tree, int count)      // so many of one look: fewer, larger leaves
    {
        if (f.asset != null) return f.asset; int t = count > (tree ? 54 : 90) ? 2 : count > (tree ? 26 : 35) ? 1 : 0; if (f.made[t] != null) return f.made[t]; var plain = oaks != null && oaks.Length > 0 && oaks[0] != null ? oaks[0] : looks != null && looks.Length > 0 ? looks[0] : null; if (plain == null) return null;
        try { var s = f.model.Create(looks, plain, t == 0 ? 1f : t == 1 ? 0.5f : 0.25f); _made.Add(s); return f.made[t] = s; } catch (Exception e) { Debug.LogException(e, this); return null; }
    }
    string _grows = "";
    void Plant()
    {
        _pictures?.Clear(); foreach (var k in _stands) { foreach (int id in k.Value) _systems[k.Key].RemoveInstance(id); k.Value.Clear(); } _missing.Clear(); _drawn = 0; _wanted.Clear(); _queue.Clear();
        var by = new Dictionary<Form, List<PlantSpot>>(); foreach (var p in _land.plants) { var f = FormOf(p); if (f == null) { _missing.Add(plants[p.kind].displayName); continue; } if (!by.TryGetValue(f, out var l)) by[f] = l = new List<PlantSpot>(); l.Add(p); }
        var count = new int[plants.Length]; foreach (var p in _land.plants) count[p.kind]++; var order = new List<int>(); for (int i = 0; i < count.Length; i++) if (count[i] > 0) order.Add(i); order.Sort((a, b) => count[b].CompareTo(count[a])); _grows = string.Join(", ", order.ConvertAll(i => plants[i].displayName + " " + count[i]));
        foreach (var k in by) { bool tree = plants[k.Value[0].kind].tree; var sp = Species(k.Key, tree, k.Value.Count); if (sp == null || _failed.Contains(sp)) { _missing.Add(plants[k.Value[0].kind].displayName); continue; } _wanted[sp] = k.Value; if (_systems.ContainsKey(sp)) foreach (var p in k.Value) Stand(sp, p); else if (!_growing.Exists(g => g.sp == sp)) _queue.Enqueue((sp, tree)); }
        if (_systems.Count > 24) foreach (var sp in new List<ShrubSpecies>(_systems.Keys)) if (!_wanted.ContainsKey(sp)) { _pictures?.Drop(_systems[sp]); _systems[sp].Dispose(); _systems.Remove(sp); _stands.Remove(sp); }      // the card's memory
    }
    void Stand(ShrubSpecies sp, in PlantSpot p)
    {
        var sys = _systems[sp]; bool tree = plants[p.kind].tree; float half = (_land.n - 1) * kCell * 0.5f;
        int best = 0; float off = 1e9f; for (int i = 0; i < sys.VariantCount; i++) { int v = (int)((p.seed + (uint)i) % (uint)sys.VariantCount); float d = Mathf.Abs(Mathf.Log(p.height / Mathf.Max(0.1f, sys.Variant(v).Height))); if (d < off - 0.12f) { off = d; best = v; } }      // the variant of about its size, never a big one shrunk far
        float scale = Mathf.Clamp(p.height / Mathf.Max(0.1f, sys.Variant(best).Height), _made.Contains(sp) ? 0.5f : 0.75f, 1.25f), x = (float)(p.x - _land.x) - half, z = (float)(p.z - _land.z) - half, y = Height(x, z), yaw = (p.seed >> 3) % 360u; Quaternion rot;
        if (tree) { float r = 0.6f * scale; for (int i = 0; i < 8; i++) y = Mathf.Min(y, Height(x + r * Mathf.Cos(i * 0.785f), z + r * Mathf.Sin(i * 0.785f))); rot = sp.build != null && sp.build.windBias > 0f ? GpuFloraLayout.WindsweptRotation(p.toward, sp.build.windDirDeg) : Quaternion.AngleAxis(yaw, Vector3.up); }
        else { ShrubGround.FitPlane(Height, x, z, 1.2f, 8, out y, out var up); rot = ShrubGround.TiltTo(up) * Quaternion.AngleAxis(yaw, Vector3.up); }
        int id = sys.AddInstance(best, new Vector3(x, y, z), rot, scale); if (id >= 0) { _stands[sp].Add(id); _drawn++; if (_pictures == null && !_noPictures) { _pictures = PlantPictures.Make(_cam); _noPictures = _pictures == null; } _pictures?.Stand(sys, id, best, new Vector3(x, y, z), rot, scale); }
    }

    void Update()
    {
        _ms = Mathf.Lerp(_ms, Time.unscaledDeltaTime * 1000f, 0.05f); if (_work != null && !_work.IsAlive) { _work = null; _doing = null; if (_done != null) { var l = _done; _done = null; Build(l); } if (_again) { _again = false; Go(_place); } } if (_land != null) Grow(); if (_land == null || grass == null || grass.compute == null || grass.material == null) return;
        var biome = GrassSystem.BiomeParams.Uniform(grassDensity, grassBase, grassTip); if (!_sown) Sow(biome); var wf = WindField.Ensure(grass.wind); if (wf.target == null) wf.target = _cam.transform; wf.eyeHeight = _ctl.settings.eyeHeight;
        SnowSystem.Grass(grass.thinStart, grass.fadeEnd, grass.bladeHeight, grass.heightVariation, grassDensity * grass.densityScale, grass.bladeWidth); foreach (var f in _fields) f.sys.Render(_cam, _cam.transform.position, Vector4.zero, biome, f.slots);
    }
    PlantPictures _pictures; bool _noPictures;      // the far ones
    void LateUpdate() { _pictures?.Update(); foreach (var s in _systems.Values) s.Tick(Time.deltaTime); }

    void Build(Land l)
    {
        ClearLand(); _land = l; float half = (l.n - 1) * kCell * 0.5f; bool rock = l.fine != null; _tint = rock ? Color.white : new Color(0.62f, 0.62f, 0.62f); _mesh = Grid("PlantLab ground", rock ? (l.n - 1) * 2 + 1 : l.n, half, rock ? l.fine : l.height); _ground = Show("Ground", _mesh, rock ? l.fineGround : l.ground, out _tex, out _mat); if (rock) { int rn = Mathf.RoundToInt(Mathf.Sqrt(l.ring.Length)); _ringMesh = Grid("PlantLab rock round it", rn, (rn - 1) * kRingCell * 0.5f, l.ring, half - 2f); _ring = Show("Rock round it", _ringMesh, l.ringGround, out _ringTex, out _ringMat); } Sea(l); _wideMesh = Grid("PlantLab land round it", kWideN + 1, kWide, l.wide, rock ? kRing : half); _lead = Leading(l); _wide = Show("Land round it", _wideMesh, l.wideGround, out _wideTex, out _wideMat); Plant();
        _ctl.Init(Height, half); var at = Start(l, half); _ctl.Teleport(new Vector3(at.x, Height(at.x, at.y) + _ctl.settings.eyeHeight, at.y), Mathf.Atan2(-at.x, -at.y) * Mathf.Rad2Deg, 0f, false);
    }

    // A still sea at its level, to see where the land ends: a stand-in, not the game's water
    void Sea(Land l)
    {
        bool any = false; foreach (float y in l.wide) any |= y + l.mid < -1f; if (!any) return; var sh = Shader.Find("Universal Render Pipeline/Lit"); if (sh == null) return; _seaMesh = Grid("PlantLab sea", 2, kWide, new[] { -l.mid, -l.mid, -l.mid, -l.mid }); _seaMat = new Material(sh) { renderQueue = (int)RenderQueue.Transparent };
        _seaMat.SetFloat("_Surface", 1f); _seaMat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha); _seaMat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha); _seaMat.SetFloat("_ZWrite", 0f); _seaMat.SetOverrideTag("RenderType", "Transparent"); _seaMat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT"); _seaMat.SetColor("_BaseColor", new Color(0.03f, 0.13f, 0.17f, 0.82f)); _seaMat.SetFloat("_Smoothness", 0.93f);
        _sea = new GameObject("Sea"); _sea.transform.SetParent(transform, false); _sea.AddComponent<MeshFilter>().sharedMesh = _seaMesh; var r = _sea.AddComponent<MeshRenderer>(); r.sharedMaterial = _seaMat; r.shadowCastingMode = ShadowCastingMode.Off;
    }

    string _lead = "";
    string Leading(Land l)
    {
        var n = new int[_lowNames.Length]; int all = 0; foreach (var k in l.grass) if (k >= 0) { n[k]++; all++; } if (all == 0) return "no grass"; var by = new int[n.Length]; for (int i = 0; i < by.Length; i++) by[i] = i; Array.Sort(by, (a, b) => n[b].CompareTo(n[a])); string s = $"{100f * all / l.grass.Length:0} % covered:"; for (int i = 0; i < 5 && i < by.Length; i++) if (n[by[i]] > 0) s += $" {_lowNames[by[i]]} {100f * n[by[i]] / all:0} %"; return s;
    }

    // The most open spot on the south side: not in a trunk or a bush
    static Vector2 Start(Land l, float half)
    {
        var best = Vector2.zero; float most = -0.4f; for (int j = 0; j < 41 && (j < 9 || most < 0f); j++) for (int i = 0; i < 17; i++) { var p = new Vector2((i / 8f - 1f) * 0.6f, -0.8f + j * 0.04f) * half; float free = 12f; foreach (var t in l.plants) free = Mathf.Min(free, Vector2.Distance(p, new Vector2((float)(t.x - l.x) - half, (float)(t.z - l.z) - half)) - 0.08f * t.height); { int a = Mathf.Clamp((int)((p.x + half) / kCell), 0, l.n - 1), b = Mathf.Clamp((int)((p.y + half) / kCell), 0, l.n - 1); if (l.height[b * l.n + a] + l.mid < 1f) free = -0.5f; } if (free > most + 0.01f) { most = free; best = p; } } return best;
    }

    // ---- panel
    static readonly Rect kPanel = new Rect(8f, 8f, 320f, 760f); bool _panel = true; bool OnPanel(Vector2 p) => _panel && kPanel.Contains(p);
    void OnGUI()
    {
        if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.F1) _panel = !_panel; if (!_panel) return; GUILayout.BeginArea(kPanel, GUI.skin.box); GUILayout.Label("Plant Lab   (F1 hides this, Esc frees the mouse)"); manyKinds = GUILayout.Toggle(manyKinds, " many kinds close together");
        for (int i = 0; i < places.Length; i++) { if (i % 2 == 0) GUILayout.BeginHorizontal(); GUI.color = i == _place ? Color.yellow : Color.white; if (GUILayout.Button(places[i].name)) Go(i); GUI.color = Color.white; if (i % 2 == 1 || i == places.Length - 1) GUILayout.EndHorizontal(); }
        float S(string n, float v, float a, float b, string f = "0.00") { GUILayout.BeginHorizontal(); GUILayout.Label($"{n} {v.ToString(f)}", GUILayout.Width(140f)); v = GUILayout.HorizontalSlider(v, a, b); GUILayout.EndHorizontal(); return v; }
        solver.grazing = S("meadows (grazing)", solver.grazing, 0f, 1f); solver.fires = S("fires", solver.fires, 0f, 1f); solver.storms = S("storms", solver.storms, 0f, 1f); solver.thickets = S("shrubs", solver.thickets, 0f, 1f); solver.room = S("room between crowns", solver.room, 0.4f, 1.2f); solver.standSize = S("size of stands, m", solver.standSize, 20f, 300f, "0"); solver.seed = (uint)Mathf.RoundToInt(S("seed", solver.seed, 1f, 50f, "0")); fields.fieldSize = S("size of fields, m", fields.fieldSize, 8f, 200f, "0"); half = S("patch, m from middle", half, 32f, 128f, "0"); grassDensity = S("grass", grassDensity, 0f, 120f, "0");
        if (GUILayout.Button("Plant again with these")) Go(_place);
        GUILayout.Label(_wrong != null ? "Problem: " + _wrong : _work != null ? (_doing ?? "working") + " ..." : _land != null ? $"{_drawn} trees and shrubs, {_ms:0.0} ms a frame" + (_queue.Count + _growing.Count > 0 ? $"; {_queue.Count + _growing.Count} kinds still growing ..." : "") + $"\n{_land.words}\n{_grows}\n{_lead}" + (_missing.Count > 0 ? "\nNo model yet: " + string.Join(", ", _missing) : "") : ""); GUILayout.EndArea();
    }
}
