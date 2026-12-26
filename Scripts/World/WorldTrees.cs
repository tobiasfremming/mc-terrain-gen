using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

// The woods of the World scene. PlantSolver says where each tree stands; the nearest are the real ones (ShrubSystem), all others pictures of them (WorldTreePictures). WORLD.md, "Trees".
[Serializable]
public sealed class WorldTreeKit
{
    public PlantNeeds[] plants; public ShrubSpecies[] oaks, pines, olives, hazels, brambles; public ComputeShader shrubSystem, pick; public Material treeBark, treeLeaf, treeBarkCut, shrubBark, shrubLeaf, shrubPart, shrubCore, shrubTube; public Shader far, picture;
    [Range(10f, 120f), Tooltip("Metres to where the trees are the real ones. They cost much, their pictures next to nothing.")] public float near = 45f;
    [Range(4, 200), Tooltip("No more real trees than this at once, the nearest first.")] public int most = 36;
    [Range(5f, 80f), Tooltip("Metres to where there are bushes.")] public float bushes = 32f; [Range(10, 600)] public int mostBushes = 120;
    [Range(300f, 3000f), Tooltip("Metres to where there are trees at all.")] public float reach = 1500f; [Range(1, 6), Tooltip("Different trees of each species. More take longer to grow at the start, and memory. Of the pines, which come in six kinds, one each.")] public int variants = 2;

    public bool Whole => plants != null && plants.Length > 0 && shrubSystem != null && treeBark != null && treeLeaf != null && far != null && picture != null;
    public void Fill()
    {
#if UNITY_EDITOR
        const string root = "Assets/TerrainGen/"; T L<T>(T now, string path) where T : UnityEngine.Object => now != null ? now : UnityEditor.AssetDatabase.LoadAssetAtPath<T>(root + path);
        T[] All<T>(T[] now, params string[] names) where T : UnityEngine.Object { if (now != null && now.Length > 0) return now; var l = new List<T>(); foreach (var s in names) { var a = L<T>(null, s + ".asset"); if (a != null) l.Add(a); } return l.ToArray(); }
        string p = "Config/Site/Plants/", s2 = "Config/Shrub/", m = "Materials/"; plants = All(plants, p + "Pine", p + "Oak", p + "Olive", p + "Hazel", p + "Bramble"); shrubSystem = L(shrubSystem, "Shaders/Compute/ShrubSystem.compute"); pick = L(pick, "Shaders/Compute/WorldPick.compute"); far = L(far, "Shaders/World/WorldTree.shader"); picture = L(picture, "Shaders/World/WorldTreePicture.shader");
        oaks = All(oaks, s2 + "OakTree", s2 + "OakTreeCalm"); olives = All(olives, s2 + "OliveTree"); hazels = All(hazels, s2 + "HazelShrub"); brambles = All(brambles, s2 + "BrambleShrub"); pines = All(pines, s2 + "PineFormalUpright", s2 + "PineInformalUpright", s2 + "PineSlanting", s2 + "PineWindswept", s2 + "PineLiterati", s2 + "PineAncient");
        treeBark = L(treeBark, m + "TreeBarkInstanced.mat"); treeLeaf = L(treeLeaf, m + "TreeLeafInstanced.mat"); treeBarkCut = L(treeBarkCut, m + "TreeBarkInstancedCut.mat"); shrubBark = L(shrubBark, m + "ShrubBarkInstanced.mat"); shrubLeaf = L(shrubLeaf, m + "ShrubLeafInstanced.mat"); shrubPart = L(shrubPart, m + "ShrubPartInstanced.mat"); shrubCore = L(shrubCore, m + "ShrubCoreInstanced.mat"); shrubTube = L(shrubTube, m + "ShrubTube.mat");
#endif
    }
}

public sealed class WorldTrees : IDisposable
{
    // A species that is drawn: its grown variants and what draws them
    sealed class Model { public ShrubSpecies species; public bool tree; public uint[] seeds; public ShrubBuild.BuildJob[] jobs; public ShrubData[] grown; public float[] heights, feet; public int layer; public ShrubSystem system; }
    public struct Tree { public Vector3 at, up; public float height, scale, yaw; public short model, variant; }
    sealed class Tile { public int x, z, slot = -1; public Tree[] trees, low; public int[] real, realLow; public bool asked, askedLow; public volatile Tree[] bushes; public int bushSlot = -1; public bool own; }     // bushes: the scrub of a landform that says itself what grows; own: it has nothing else, and low holds the same bushes
    public const int Slots = 256;       // trees of a tile that have a picture
    const double kTile = PlantSolver.Tile;

    readonly WorldTreeKit _kit; readonly SiteModel _sites; readonly PlantSolver _solver; readonly string[] _names; readonly bool[] _isTree; readonly List<Model> _models = new List<Model>(); readonly Dictionary<string, int> _byName = new Dictionary<string, int>(); readonly Camera _cam; readonly WorldTreePictures _pictures;
    Thread _grow; volatile bool _grown, _over; volatile string _wrong; int _raised, _seen; bool _open;

    // ---- the land we stand on now; null: none
    sealed class Land { public WorldGround ground; public readonly Dictionary<(int, int), Tile> tiles = new Dictionary<(int, int), Tile>(); public readonly Queue<(Tile tile, Tree[] trees, bool low)> done = new Queue<(Tile, Tree[], bool)>(); public readonly List<(Tile tile, bool low)> todo = new List<(Tile, bool)>(); public volatile bool over; public int at; }
    Land _land; readonly Thread[] _planters = new Thread[2]; readonly object _lock = new object(); readonly Stack<int> _free = new Stack<int>(); float _next; (int, int) _middle = (int.MinValue, 0);
    readonly HashSet<(Tile, int)> _want = new HashSet<(Tile, int)>(); readonly List<(float d, Tile t, int i)> _close = new List<(float, Tile, int)>(); readonly List<(Tile t, int i)> _real = new List<(Tile, int)>(), _realLow = new List<(Tile, int)>();

    public string Wrong => _wrong ?? _pictures?.Wrong; public int Real => _real.Count; public int Bushes => _realLow.Count; public int Far { get; private set; } public bool On = true;
    public string Doing => !_grown ? "growing trees ..." : _raised < _models.Count || !_pictures.Ready ? "taking pictures of the trees ..." : _land != null && Waiting > 0 ? $"planting, {Waiting} pieces of land left ..." : null; int Waiting { get { lock (_lock) return _land == null ? 0 : _land.todo.Count + _land.at; } }

    public WorldTrees(WorldTreeKit kit, SiteModel sites, PlantSolverParams p, Camera cam)
    {
        _kit = kit; _sites = sites; _cam = cam; _solver = new PlantSolver(Array.ConvertAll(kit.plants, q => q.Kind), new WorldSites(sites), p); _names = Array.ConvertAll(kit.plants, q => q.name); _isTree = Array.ConvertAll(kit.plants, q => q.tree);
        void Add(ShrubSpecies[] of, bool tree) { if (of == null) return; foreach (var s in of) { if (s == null || _byName.ContainsKey(s.name)) continue; var seeds = s.variantSeeds != null && s.variantSeeds.Length > 0 ? s.variantSeeds : new[] { 23u }; int n = of.Length > 3 ? 1 : kit.variants; if (seeds.Length > n) { seeds = (uint[])seeds.Clone(); Array.Resize(ref seeds, n); } _byName[s.name] = _models.Count; _models.Add(new Model { species = s, tree = tree, seeds = seeds, jobs = Array.ConvertAll(seeds, q => ShrubBuild.Job(s, q)) }); } }
        Add(kit.oaks, true); Add(kit.pines, true); Add(kit.olives, true); Add(kit.hazels, false); Add(kit.brambles, false); int layers = 0; foreach (var m in _models) { m.layer = layers; if (m.tree) layers += m.seeds.Length; } _pictures = new WorldTreePictures(kit.far, kit.picture, layers, cam, kit.pick); for (int i = _pictures.Tiles - 1; i >= 0; i--) _free.Push(i);
        _grow = new Thread(() =>
        {
            try
            {
                var all = new List<ShrubBuild.BuildJob>(); foreach (var m in _models) all.AddRange(m.jobs); var built = ShrubBuild.BuildMany(all, Mathf.Clamp(Environment.ProcessorCount / 2, 1, 4), out var errors); int k = 0; foreach (var m in _models) { m.grown = new ShrubData[m.seeds.Length]; m.heights = new float[m.seeds.Length]; m.feet = new float[m.seeds.Length]; for (int i = 0; i < m.seeds.Length; i++, k++) { if (errors[k] != null) throw errors[k]; m.grown[i] = built[k]; m.heights[i] = built[k].Height; m.feet[i] = Foot(built[k].BarkGeometry?.Positions); } } _grown = true; lock (_lock) Monitor.PulseAll(_lock);
            }
            catch (Exception e) { _wrong = "growing the trees: " + e.Message; Debug.LogException(e); }
        }) { IsBackground = true, Name = "World trees grow" }; _grow.Start();
        for (int i = 0; i < _planters.Length; i++) { _planters[i] = new Thread(Planting) { IsBackground = true, Name = "World trees plant", Priority = System.Threading.ThreadPriority.BelowNormal }; _planters[i].Start(); }
    }

    // New ground under you, with another origin
    public void Stand(WorldGround ground) { Leave(); _woods = new WorldWoods(ground, _solver, _names); lock (_lock) { _land = new Land { ground = ground }; _middle = (int.MinValue, 0); } }
    WorldWoods _woods;
    // The colour of the woods where the trees end, on what the land is drawn with
    public void Colour(Vector2 you, params Material[] mats) { _woods?.Update(you, On && _grown ? Mathf.Clamp(Planted(you), 60f, _kit.reach) : 0f, mats); if (_woods?.Wrong != null) _wrong = "woods: " + _woods.Wrong; }
    // Metres round you in which all trees stand: until the planters have been everywhere the colour of the woods begins there
    float Planted(Vector2 you)
    {
        if (!_pictures.Ready) return 0f; lock (_lock)
        {
            if (_land == null || _middle.Item1 == int.MinValue) return 0f; if (_land.todo.Count + _land.at + _land.done.Count == 0) return _kit.reach; float least = _kit.reach; double x = _land.ground.x + you.x, z = _land.ground.z + you.y;
            foreach (var t in _land.tiles.Values) if (t.trees == null) { double dx = Math.Max(0.0, Math.Max(t.x * kTile - x, x - (t.x + 1) * kTile)), dz = Math.Max(0.0, Math.Max(t.z * kTile - z, z - (t.z + 1) * kTile)); least = Mathf.Min(least, (float)Math.Sqrt(dx * dx + dz * dz)); } return least / 0.85f;
        }
    }
    public void Leave()
    {
        _woods?.Dispose(); _woods = null;         Land old; lock (_lock) { old = _land; _land = null; if (old != null) { old.over = true; old.todo.Clear(); } } foreach (var (t, i) in _real) Drawer(t.trees[i])?.RemoveInstance(t.real[i]); foreach (var (t, i) in _realLow) Drawer(t.low[i])?.RemoveInstance(t.realLow[i]); _real.Clear(); _realLow.Clear(); Far = 0; if (old != null) foreach (var t in old.tiles.Values) Free(t);
    }
    ShrubSystem Drawer(in Tree t) => _models[t.model].system;
    void Free(Tile t) { Bare(t); if (t.slot < 0) return; Far -= Math.Min(Slots, t.trees.Length); _pictures.Clear(t.slot); _free.Push(t.slot); t.slot = -1; }

    // ---- threads: the nearest piece of land first, its trees before its bushes
    void Planting()
    {
        while (true)
        {
            Land land; Tile tile = null; bool low = false;
            lock (_lock)
            {
                while (!_over && (_land == null || !_grown || _land.todo.Count == 0)) Monitor.Wait(_lock, 500); if (_over) return; land = _land; int best = 0; long least = long.MaxValue;
                for (int i = 0; i < land.todo.Count; i++) { var (t, l) = land.todo[i]; long dx = t.x - _middle.Item1, dz = t.z - _middle.Item2, d = 2 * (dx * dx + dz * dz) + (l ? 5 : 0); if (d < least) { least = d; best = i; } } (tile, low) = land.todo[best]; land.todo.RemoveAt(best); land.at++;
            }
            Tree[] o = null; try { o = Standing(land.ground, tile, low); } catch (Exception e) { _wrong = "planting: " + e.Message; Debug.LogException(e); }
            lock (_lock) { land.at--; if (o != null && !land.over) land.done.Enqueue((tile, o, low)); } if (_wrong != null) return;
        }
    }
    // The landform that says itself what grows there
    static RockForm Own(WorldGround g, double x, double z, out float lx, out float lz) { lx = lz = 0f; return g.forms?.At(x, z, out lx, out lz) is IPlanted m && m.Self(lx, lz) ? (RockForm)m : null; }
    static float U(uint id, uint s) => (TerrainNoise.Hash(id, s, 7002u) >> 8) * (1f / 16777216f);
    // Its plants on a tile, one at the most in each cell: every cell has the same one for whoever asks
    List<Tree> Hills(WorldGround g, int tx, int tz, int side, uint salt, Func<IPlanted, float, float, uint, (string name, float tall)> what, float sunk)
    {
        var o = new List<Tree>(); double cell = kTile / side; for (int k = 0; k < side * side; k++)
        {
            long ix = (long)tx * side + k % side, iz = (long)tz * side + k / side; uint id = TerrainNoise.Hash(unchecked((uint)ix), unchecked((uint)iz), salt); double x = (ix + 0.15 + 0.7 * U(id, 1)) * cell, z = (iz + 0.15 + 0.7 * U(id, 2)) * cell; var f = Own(g, x, z, out float lx, out float lz); if (f == null || g.villages != null && g.villages.Cleared(x, z)) continue;
            var (name, tall) = what((IPlanted)f, lx, lz, id); if (name == null || !_byName.TryGetValue(name, out int m)) continue; int v = Variant(_models[m].heights, tall, id); float scale = tall / Mathf.Max(0.1f, _models[m].heights[v] * (1f - sunk)), y = 1e9f; for (int i = 0; i < 5; i++) { float a = lx + (i == 1 ? 0.4f : i == 2 ? -0.4f : 0f), b = lz + (i == 3 ? 0.4f : i == 4 ? -0.4f : 0f); y = Mathf.Min(y, f.Level(a, b) + ((IPlanted)f).Foot(a, b)); }
            if (y < 0.3f) continue; o.Add(new Tree { at = new Vector3((float)(x - g.x), y - sunk * _models[m].heights[v] * scale, (float)(z - g.z)), up = Vector3.up, height = tall, scale = scale, yaw = (id >> 3) % 360u, model = (short)m, variant = (short)v });
        }
        return o;
    }
    const int kGrove = 17, kScrub = 36;       // 7.5 and 3.6 m from plant to plant, as in the picture the hills were made after
    Tree[] Standing(WorldGround g, Tile tile, bool low)
    {
        int tx = tile.x, tz = tile.z; bool any = false, whole = true, sea = false; for (int k = 0; k < 4; k++) { bool here = Own(g, (tx + (k & 1)) * kTile, (tz + (k >> 1)) * kTile, out _, out _) != null; any |= here; whole &= here; if (g.forms?.At((tx + 0.5) * kTile, (tz + 0.5) * kTile, out _, out _) is MediIsland) sea = true; } if (sea) any = whole = true;      // round an island there is only water
        if (whole && low) return Hills(g, tx, tz, kScrub, 7003u, (f, a, b, id) => f.Bush(a, b, U(id, 3), U(id, 4), out float t) ? (U(id, 5) < 0.6f ? "HazelShrub" : "BrambleShrub", t) : (null, 0f), 0f).ToArray();      // in the order of the cells: the same number is the same bush
        if (any && !low) { tile.own = whole; tile.bushes = Hills(g, tx, tz, kScrub, 7003u, (f, a, b, id) => f.Bush(a, b, U(id, 3), U(id, 4), out float t) ? (U(id, 5) < 0.55f ? "OliveTree" : U(id, 6) < 0.5f ? "OakTree" : "OakTreeCalm", t) : (null, 0f), 0.35f).ToArray(); }      // small crowns, their trunks in the ground
        var o = any && !low ? Hills(g, tx, tz, kGrove, 7001u, (f, a, b, id) => { var w = f.Tree(a, b, U(id, 3), U(id, 4), out float t); return (w == MediHills.Plant.Olive ? "OliveTree" : w == MediHills.Plant.Oak ? U(id, 6) < 0.5f ? "OakTree" : "OakTreeCalm" : null, t); }, 0f) : new List<Tree>();
        if (!whole) foreach (var p in low ? _solver.Low(tx, tz) : _solver.Trees(tx, tz)) if (!(any && !low && Own(g, p.x, p.z, out _, out _) != null) && Of(p, g, out var t)) o.Add(t); o.Sort((a, b) => b.height.CompareTo(a.height)); return o.ToArray();      // if a tile has too many for its pictures the small ones go without
    }
    // The species, the grown tree of about its size and where its foot is
    bool Of(in PlantSpot p, WorldGround g, out Tree t)
    {
        t = default; if (g.villages != null && g.villages.Cleared(p.x, p.z) || g.forms != null && !float.IsNaN(g.forms.Pond(p.x, p.z))) return false; string name = Species(_names[p.kind], p); if (name == null || !_byName.TryGetValue(name, out int k)) return false; var m = _models[k]; int v = Variant(m.heights, p.height, p.seed); float x = (float)(p.x - g.x), z = (float)(p.z - g.z), scale = Mathf.Clamp(p.height / Mathf.Max(0.1f, m.heights[v]), 0.7f, 1.3f), y = g.Exact(x, z, 0f); var up = Vector3.up; if (g.Ledge(x, z)) return false;
        if (m.tree) y = Stand((a, b) => g.Exact(a, b, 0f), x, z, m.feet[v] * scale); else ShrubGround.FitPlane((a, b) => g.Exact(a, b, 0f), x, z, 1.2f, 8, out y, out up);
        if (y < 0.3f) return false; float yaw = (p.seed >> 3) % 360u; if (m.tree && m.species.build != null && m.species.build.windBias > 0f) { var f = GpuFloraLayout.WindsweptRotation(p.toward, m.species.build.windDirDeg); yaw = 2f * Mathf.Atan2(f.y, f.w) * Mathf.Rad2Deg; }
        t = new Tree { at = new Vector3(x, y, z), up = up, height = p.height, scale = scale, yaw = yaw, model = (short)k, variant = (short)v }; return true;
    }
    // How wide the trunk is at the ground, metres from its middle
    public static float Foot(Vector3[] bark) { float r = 0.6f; if (bark != null) foreach (var p in bark) if (Mathf.Abs(p.y) < 0.25f) r = Mathf.Max(r, Mathf.Sqrt(p.x * p.x + p.z * p.z)); return Mathf.Min(r, 4f); }
    // As low as the lowest ground under its foot, so that nothing of it hangs in the air
    public static float Stand(Func<float, float, float> ground, float x, float z, float r) { float y = ground(x, z); for (int i = 0; i < 12; i++) { float a = i * Mathf.PI / 6f; y = Mathf.Min(y, ground(x + r * Mathf.Cos(a), z + r * Mathf.Sin(a))); } return y; }
    // Which of the models; PineHighCrown waits for its new look
    public static string Species(string plant, in PlantSpot p)
    {
        switch (plant) { case "Pine": { string s = PlantLab.PineStyle(p); return s == "PineHighCrown" ? p.strong < 6f ? "PineFormalUpright" : "PineInformalUpright" : s; } case "Oak": return (p.seed >> 7) % 2u == 0u ? "OakTree" : "OakTreeCalm"; case "Olive": return "OliveTree"; case "Hazel": return "HazelShrub"; case "Bramble": return "BrambleShrub"; } return null;
    }
    // Of about its size, and not always the same one
    public static int Variant(float[] heights, float height, uint seed) { int best = 0; float off = 1e9f; for (int i = 0; i < heights.Length; i++) { int v = (int)((seed + (uint)i) % (uint)heights.Length); float d = Mathf.Abs(Mathf.Log(height / Mathf.Max(0.1f, heights[v]))); if (d < off - 0.12f) { off = d; best = v; } } return best; }

    // ---- main thread
    public void Update()
    {
        if (_wrong != null) return; if (!_grown) return; if (_raised < _models.Count) { Raise(_models[_raised++]); return; } if (!_pictures.Ready) { Picture(); return; }
        var land = _land; if (land == null || !On) return; Vector3 you = _cam.transform.position; double mx = land.ground.x + you.x, mz = land.ground.z + you.z; var middle = ((int)Math.Floor(mx / kTile), (int)Math.Floor(mz / kTile)); if (middle != _middle) { _middle = middle; Ask(land, mx, mz); }
        for (int n = 0; n < 6; n++) { (Tile tile, Tree[] trees, bool low) d; lock (_lock) { if (land.done.Count == 0) break; d = land.done.Dequeue(); } if (!land.tiles.TryGetValue((d.tile.x, d.tile.z), out var now) || now != d.tile) continue; if (d.low) { d.tile.low = d.trees; d.tile.realLow = None(d.trees.Length); } else { d.tile.trees = d.trees; d.tile.real = None(d.trees.Length); if (_free.Count > 0) { d.tile.slot = _free.Pop(); Far += Math.Min(Slots, d.trees.Length); _pictures.Set(d.tile.slot, d.trees, t => _models[t.model].layer + t.variant); } } _next = 0f; }
        if (Time.unscaledTime >= _next) { _next = Time.unscaledTime + 0.15f; Choose(land, you, false, _kit.near, _kit.most, _real); Choose(land, you, true, _kit.bushes, _kit.mostBushes, _realLow); Scrub(land, mx, mz); }
    }
    // Only pieces of land near you have their scrub drawn
    readonly Stack<int> _freeLow = new Stack<int>();
    void Scrub(Land land, double mx, double mz)
    {
        if (_lowSlots == 0) { _lowSlots = WorldTreePictures.BushTiles; for (int i = _lowSlots - 1; i >= 0; i--) _freeLow.Push(i); }
        foreach (var t in land.tiles.Values) if (t.bushSlot >= 0 && Away(t, mx, mz) > WorldTreePictures.BushReach + 160f) Bare(t);
        int n = 0; foreach (var t in land.tiles.Values)
        {
            if (t.bushSlot >= 0 || t.trees == null || t.bushes == null || t.bushes.Length == 0 || _freeLow.Count == 0 || Away(t, mx, mz) > WorldTreePictures.BushReach + 91f) continue; t.bushSlot = _freeLow.Pop(); _pictures.SetBushes(t.bushSlot, t.bushes, q => _models[q.model].layer + q.variant);
            if (t.own && t.realLow != null) for (int i = 0; i < t.realLow.Length; i++) if (t.realLow[i] >= 0) _pictures.HideBush(t.bushSlot, i, true); if (++n >= 6) break;
        }
    }
    int _lowSlots; void Bare(Tile t) { if (t.bushSlot < 0) return; _pictures.SetBushes(t.bushSlot, null, null); _freeLow.Push(t.bushSlot); t.bushSlot = -1; }
    static int[] None(int n) { var o = new int[n]; for (int i = 0; i < n; i++) o[i] = -1; return o; }

    // After everything has moved
    public void LateUpdate() { if (!On || _raised < _models.Count) return; for (int i = 0; i < _models.Count; i++) if (_models[i].system.InstanceCount > 0) _models[i].system.Tick(Time.deltaTime); if (_land != null && _pictures.Ready) { _pictures.Draw(_cam.transform.position, _kit.reach); _pictures.DrawBushes(_cam.transform.position); } }

    void Ask(Land land, double mx, double mz)
    {
        int r = Mathf.CeilToInt((float)(_kit.reach / kTile)); lock (_lock)
        {
            var gone = new List<(int, int)>(); foreach (var t in land.tiles.Values) if (Away(t, mx, mz) > _kit.reach + 1.5 * kTile) gone.Add((t.x, t.z)); foreach (var k in gone) { var t = land.tiles[k]; land.todo.RemoveAll(q => q.tile == t); Drop(t, false, _real); Drop(t, true, _realLow); Free(t); land.tiles.Remove(k); }
            for (int j = -r; j <= r; j++) for (int i = -r; i <= r; i++)
            {
                var key = (_middle.Item1 + i, _middle.Item2 + j); if (!land.tiles.TryGetValue(key, out var t)) { t = new Tile { x = key.Item1, z = key.Item2 }; if (Away(t, mx, mz) > _kit.reach || key.Item1 < 0 || key.Item2 < 0 || (key.Item1 + 1) * kTile > _sites.world.SizeX || (key.Item2 + 1) * kTile > _sites.world.SizeZ) continue; land.tiles[key] = t; }
                if (!t.asked) { t.asked = true; land.todo.Add((t, false)); } if (!t.askedLow && Math.Abs(i) <= 1 && Math.Abs(j) <= 1) { t.askedLow = true; land.todo.Add((t, true)); }
            }
            Monitor.PulseAll(_lock);
        }
    }
    static double Away(Tile t, double mx, double mz) { double dx = (t.x + 0.5) * kTile - mx, dz = (t.z + 0.5) * kTile - mz; return Math.Sqrt(dx * dx + dz * dz); }
    void Drop(Tile t, bool low, List<(Tile t, int i)> real) { for (int k = real.Count - 1; k >= 0; k--) if (real[k].t == t) { int i = real[k].i; Drawer(low ? t.low[i] : t.trees[i])?.RemoveInstance(low ? t.realLow[i] : t.real[i]); real.RemoveAt(k); } }

    // The nearest become real, a few at a time; a tree stays so until it is a tenth further off, or it would flicker as you sway
    void Choose(Land land, Vector3 you, bool low, float reach, int most, List<(Tile t, int i)> real)
    {
        _close.Clear(); int r = Mathf.CeilToInt((float)((reach * 1.1f) / kTile)); for (int z = -r; z <= r; z++) for (int x = -r; x <= r; x++)
        {
            if (!land.tiles.TryGetValue((_middle.Item1 + x, _middle.Item2 + z), out var t)) continue; var of = low ? t.low : t.trees; if (of == null) continue; var id = low ? t.realLow : t.real;
            for (int i = 0; i < of.Length; i++) { float dx = of[i].at.x - you.x, dz = of[i].at.z - you.z, dy = of[i].at.y - you.y, d = Mathf.Sqrt(dx * dx + dz * dz + dy * dy) / (id[i] >= 0 ? 1.1f : 1f); if (d < reach) _close.Add((d, t, i)); }
        }
        _close.Sort((a, b) => a.d.CompareTo(b.d)); if (_close.Count > most) _close.RemoveRange(most, _close.Count - most); _want.Clear(); foreach (var c in _close) _want.Add((c.t, c.i));
        for (int k = real.Count - 1; k >= 0; k--) { var (t, i) = real[k]; if (_want.Contains((t, i))) continue; Take(t, i, low); real.RemoveAt(k); }
        int added = 0; foreach (var c in _close) { if ((low ? c.t.realLow : c.t.real)[c.i] >= 0) continue; if (!Put(c.t, c.i, low)) continue; real.Add((c.t, c.i)); if (++added >= 12) { _next = 0f; break; } }
    }
    bool Put(Tile t, int i, bool low)
    {
        var p = (low ? t.low : t.trees)[i]; var s = Drawer(p); if (s == null) return false; var rot = Quaternion.AngleAxis(p.yaw, Vector3.up); if (low) rot = ShrubGround.TiltTo(p.up) * rot; int id = s.AddInstance(p.variant, p.at, rot, p.scale); if (id < 0) return false; (low ? t.realLow : t.real)[i] = id; if (!low && t.slot >= 0 && i < Slots) _pictures.Hide(t.slot, i, true); if (low && t.own && t.bushSlot >= 0) _pictures.HideBush(t.bushSlot, i, true); return true;
    }
    void Take(Tile t, int i, bool low) { var id = low ? t.realLow : t.real; Drawer((low ? t.low : t.trees)[i])?.RemoveInstance(id[i]); id[i] = -1; if (!low && t.slot >= 0 && i < Slots) _pictures.Hide(t.slot, i, false); if (low && t.own && t.bushSlot >= 0) _pictures.HideBush(t.bushSlot, i, false); }

    void Raise(Model m)
    {
        var set = m.tree ? ShrubSystemSettings.TreeScale() : new ShrubSystemSettings(); set.instanceCapacity = 1024; set.barkListCapacity = 256; if (m.tree) { set.leafListCapacity *= 2; set.cardListCapacity *= 4; } else { set.leafListCapacity = 131072; set.coreListCapacity = 16384; set.partListCapacity = 16384; }
        var k = _kit; m.system = new ShrubSystem(m.species, k.shrubSystem, m.tree ? k.treeBark : k.shrubBark, m.tree ? k.treeLeaf : k.shrubLeaf, k.shrubTube, set) { statsCamera = _cam, collectStats = false }; if (m.tree) m.system.CutBarkTemplate = k.treeBarkCut; else { m.system.partMaterial = k.shrubPart; m.system.coreMaterial = k.shrubCore; }
        for (int i = 0; i < m.grown.Length; i++) { ShrubBuild.CreateMeshes(m.grown[i], m.species.name); m.system.AddVariant(m.grown[i]); }
    }

    // One tree after the other is set up far below the ground and taken from all sides
    int _model, _variant, _view, _standing = -1;
    void Picture()
    {
        while (_model < _models.Count && !_models[_model].tree) _model++; if (_model >= _models.Count) { _pictures.Finish(); return; } var m = _models[_model]; var d = m.grown[_variant]; int layer = m.layer + _variant;
        if (_standing < 0) { _standing = m.system.AddInstance(_variant, WorldTreePictures.Studio, Quaternion.identity, 1f); _pictures.Frame(layer, d.Bounds); m.system.Tick(0f); _view = 0; return; }
        for (int i = 0; i < 4 && _view < WorldTreePictures.Views * WorldTreePictures.Rows; i++, _view++) _pictures.Take(layer, _view % WorldTreePictures.Views, _view / WorldTreePictures.Views); if (_view < WorldTreePictures.Views * WorldTreePictures.Rows) return;
        m.system.RemoveInstance(_standing); m.system.Tick(0f); _standing = -1; if (++_variant >= m.grown.Length) { _variant = 0; _model++; }
    }

    public void Dispose() { Leave(); _over = true; lock (_lock) Monitor.PulseAll(_lock); foreach (var m in _models) m.system?.Dispose(); _pictures.Dispose(); }
}
