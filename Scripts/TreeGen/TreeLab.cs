using System.Collections.Generic;
using UnityEngine;

// The tree generator's lab (Scenes/TreeLab.unity): a row of trees grown from one recipe, each with its own seed, built in the
// background while the game runs. The Tree Generator window sends it recipes; the old trees stand until the new are ready.
// Drawn by ShrubSystem (instanced, culled on the graphics card) and broken by WoodStage, as the other trees (WOOD.md).
public class TreeLab : MonoBehaviour
{
    [Tooltip("Gives the bark, leaves, colours and build settings. Copied, never changed.")]
    public ShrubSpecies template;
    [Tooltip("The instanced tree materials: TreeBarkInstanced, TreeLeafInstanced, TreeBarkInstancedCut.")]
    public Material barkMaterial, leafMaterial, cutBarkMaterial;
    public ComputeShader shrubSystem;
    public GrassSettings settings;
    public TreeRecipe recipe = TreePresets.Get("Oak");
    public uint seed = 1u;
    [Range(1, 5)] public int trees = 3;
    [Tooltip("Stand the template's own tree at the end of the row, to compare.")] public bool showTemplate = true;
    [Tooltip("What a recipe may ask for by name (TreeRecipe.look); others wear the template.")] public ShrubSpecies[] looks = new ShrubSpecies[0];
    [Tooltip("More species to stand there, one tree each.")] public ShrubSpecies[] compare = new ShrubSpecies[0];

    public static TreeLab Instance { get; private set; }
    public string Status { get; private set; } = "";

    // Trees of one species being grown
    sealed class Batch
    {
        public ShrubSpecies species;
        public readonly List<TreeBuildTask> tasks = new List<TreeBuildTask>();
        public WoodShape[] shapes;
        public float started, step;
        public bool Done { get { foreach (var t in tasks) if (!t.Done) return false; return true; } }
    }

    // Trees of one species standing. The WoodStage knows it by its place, so its ShrubSystem can be exchanged for that of the next recipe.
    sealed class Row : IDrivenShrubs
    {
        public int place; public ShrubSpecies species; public ShrubSystem system; public ShrubDrivenTrees trees; public float step;
        public readonly List<(int variant, uint seed, WoodShape shape)> grown = new List<(int, uint, WoodShape)>();
        public readonly List<(int tree, int instance)> standing = new List<(int, int)>();
        public bool SetDriven(int i) => trees.SetDriven(i);
        public bool ReserveCut(int i) => trees.ReserveCut(i);
        public void UploadPose(int i, ShrubSegFrame[] pose, int segments, ShrubVolState[] clusters, int volumes, Bounds world) => trees.UploadPose(i, pose, segments, clusters, volumes, world);
        public void SetSegRange(int i, uint[] range, int segments) => trees.SetSegRange(i, range, segments);
        public void ReleaseDriven(int i, bool keepCut) => trees.ReleaseDriven(i, keepCut);
        public void ClearCut(int i) => trees.ClearCut(i);
        public int AddPiece(int i) => trees.AddPiece(i);
        public void RemovePiece(int i) => trees.RemovePiece(i);
        public GraphicsBuffer Frames(int i, out int first) => trees.Frames(i, out first);
        public bool Waits(int i) => trees.Waits(i);
    }

    Batch _building;
    readonly Row _row = new Row();   // the generated trees
    readonly List<Row> _beside = new List<Row>();   // the template's tree and those of `compare`, one each
    readonly List<Batch> _waiting = new List<Batch>();   // theirs, still growing (null: stands)
    DrivenMany _many;
    string _wanted;
    Material _ground;
    WoodStage _stage;
    TreeColliders _solid;
    GrassLabController _walk;
    WindSettings _blows;
    WindField _wind;

    // the hand
    float _speed = 4f, _far, _at, _ms;
    int _tree = -1, _rod;
    bool _held, _slow, _panel = true;
    Vector3 _local;
    static readonly Rect kPanel = new Rect(10f, 10f, 330f, 196f);
    bool OnPanel(Vector2 p) => _panel && kPanel.Contains(p);

    void OnEnable() { Instance = this; GrassLabController.PanelAt += OnPanel; }
    void OnDisable() { if (Instance == this) Instance = null; GrassLabController.PanelAt -= OnPanel; Time.timeScale = 1f; }

    void Start()
    {
        var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
        floor.name = "Ground";
        floor.transform.SetParent(transform, false);
        floor.transform.localScale = Vector3.one * 30f;
        _ground = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.20f, 0.22f, 0.13f) };
        _ground.SetFloat("_Smoothness", 0.05f);
        floor.GetComponent<MeshRenderer>().sharedMaterial = _ground;

        var wood = new GameObject("Wood");
        wood.transform.SetParent(transform, false);
        _stage = wood.AddComponent<WoodStage>();
        _stage.wind = Wind;
        _many = new DrivenMany();
        _row.place = _many.Add(_row);
        _stage.Use(_many).Fell += (instance, tree) =>
        {
            int place = DrivenMany.Place(instance);
            Row row = place == _row.place ? _row : _beside.Find(r => r.place == place);
            row.trees.RemoveInstance(DrivenMany.Own(instance));
            row.standing.RemoveAll(s => s.tree == tree);
            _solid.Remove(tree);
        };
        _solid = wood.AddComponent<TreeColliders>();
        _solid.world = _stage.world;

        Camera cam = Camera.main;
        if (cam != null)
        {
            if (!cam.TryGetComponent(out _walk)) _walk = cam.gameObject.AddComponent<GrassLabController>();
            _walk.Init((x, z) => 0f, 140f, (from, to) => _walk.Flying ? to : _solid.Walk(to, _walk.settings.eyeHeight));
        }
        if (settings != null && settings.wind != null)
        {
            _blows = Instantiate(settings.wind);   // the slider must not change the asset
            _blows.hideFlags = HideFlags.DontSave;
            _speed = _blows.globalSpeed;
            _wind = WindField.Ensure(_blows);
            _wind.settings = _blows;
            if (_wind.target == null && cam != null) _wind.target = cam.transform;
            _wind.eyeHeight = 1.6f;
        }
        if (showTemplate) Beside(template);
        foreach (ShrubSpecies s in compare) Beside(s);
    }

    void Beside(ShrubSpecies s)
    {
        if (s == null) return;
        var row = new Row();
        row.place = _many.Add(row);
        if (row.place < 0) return;   // DrivenMany.kMost
        var b = new Batch { species = s, shapes = new WoodShape[1] };
        _beside.Add(row);
        _waiting.Add(b);
        Begin(b, 0, s.variantSeeds != null && s.variantSeeds.Length > 0 ? s.variantSeeds[0] : 13u);
    }

    // What the rods of a tree in danger feel: gusts that travel with the wind, stronger higher up (as BreakLab).
    Vector3 Wind(Vector3 p)
    {
        if (_speed <= 0f) return Vector3.zero;
        Vector3 way = _blows != null ? _blows.globalDirection : Vector3.right;
        way.y = 0f;
        way = way.sqrMagnitude > 1e-6f ? way.normalized : Vector3.right;
        float s = Vector3.Dot(p, way) - _speed * 0.6f * Time.time;
        float gust = 1f + 0.5f * (0.6f * Mathf.Sin(s * 0.11f) + 0.4f * Mathf.Sin(s * 0.29f + p.z * 0.17f + 1.3f));
        return way * (_speed * gust * Mathf.Clamp(0.45f + 0.055f * p.y, 0.45f, 1.15f));
    }

    void Begin(Batch b, int i, uint treeSeed)
    {
        WoodSettings wood = _stage.settings;
        b.tasks.Add(TreeBuildTask.Start(b.species, treeSeed, d =>
        {   // what the breaking needs of it, on the tree's own thread
            var shape = new WoodShape(d, WoodKind.Oak, wood);
            _ = shape.Limbs; _ = shape.Limber;
            b.shapes[i] = shape;
        }));
    }

    // Takes a copy. Dragging a slider calls this many times: only the newest recipe is built once the running build is done.
    public void Show(TreeRecipe r, uint firstSeed)
    {
        recipe = r.Copy();
        seed = firstSeed;
    }

    void Update()
    {
        if (template == null || barkMaterial == null || leafMaterial == null || cutBarkMaterial == null || shrubSystem == null) { Status = "TreeLab: a reference is missing"; return; }
        string now = JsonUtility.ToJson(recipe) + seed + "/" + trees;
        if (_building == null && now != _wanted)
        {
            _wanted = now;
            _building = new Batch { started = Time.realtimeSinceStartup, step = 2f * recipe.spread * recipe.Grown().height + 5f, shapes = new WoodShape[trees] };
            _building.species = TreeGenerator.CreateSpecies(TreeGenerator.Look(looks, recipe.look, template), recipe, "Tree lab");
            for (int i = 0; i < trees; i++) Begin(_building, i, seed + (uint)i);
            Status = "Growing...";
        }
        if (_building != null && _building.Done)
        {
            Batch b = _building;
            _building = null;
            Exchange(_row, b);
            foreach (Row r in _beside) { Clear(r); Stand(r); }   // they move with the end of the row
            Status = _row.standing.Count + " trees grown in " + (Time.realtimeSinceStartup - b.started).ToString("F1") + " s";
        }
        for (int i = 0; i < _beside.Count; i++)
            if (_waiting[i] != null && _waiting[i].Done && _row.system != null) { Exchange(_beside[i], _waiting[i]); _waiting[i] = null; }
        if (_blows != null) _blows.globalSpeed = _speed;
        _ms = Mathf.Lerp(_ms, Time.unscaledDeltaTime * 1000f, 0.05f);
        Hand();
    }

    // The new trees in the place of the old
    void Exchange(Row row, Batch b)
    {
        Close(row);
        row.species = b.species;
        row.step = b.step;
        var s = ShrubSystemSettings.TreeScale();
        if (b.species.build != null) s.ForSize(b.species.build.heightRange.y);
        s.leafListCapacity = Mathf.Max(s.leafListCapacity, b.tasks.Count * b.species.build.maxLeaves);
        row.system = new ShrubSystem(b.species, shrubSystem, barkMaterial, leafMaterial, null, s) { CutBarkTemplate = cutBarkMaterial, statsCamera = Camera.main };
        row.trees = new ShrubDrivenTrees(row.system);
        for (int i = 0; i < b.tasks.Count; i++)
        {
            ShrubData d;
            try { d = b.tasks[i].Take(); }
            catch (System.Exception e) { Debug.LogException(e, this); continue; }
            int variant = row.system.AddVariant(d);   // the meshes are the system's now
            if (variant >= 0) { row.grown.Add((variant, d.Seed, b.shapes[i])); continue; }
            if (d.Bark != null) Destroy(d.Bark);
            if (d.BarkLods != null) foreach (var m in d.BarkLods) if (m != null) Destroy(m);
        }
        Stand(row);
    }

    // Whole trees, one of each build
    void Stand(Row row)
    {
        if (row.system == null) return;
        int n = row.grown.Count;
        for (int i = 0; i < n; i++)
        {
            float x = row == _row ? (i - (n - 1) * 0.5f) * row.step : (_row.grown.Count - 1) * 0.5f * _row.step + Mathf.Max(_row.step, 16f) + 24f * _beside.IndexOf(row);
            var (variant, treeSeed, shape) = row.grown[i];
            var foot = new Vector3(x, 0f, 0f);
            int own = row.system.AddInstance(variant, foot, Quaternion.identity, 1f);
            if (own < 0) continue;
            int tree = _stage.Follow(DrivenMany.Number(row.place, own), shape, foot, Quaternion.identity, 1f, treeSeed, default, row.species);
            row.standing.Add((tree, own));
            _solid.Add(tree, shape);
        }
    }

    void Clear(Row row)
    {
        Drop();
        foreach (var (tree, instance) in row.standing)
        {
            _stage.Remove(tree);
            row.trees.RemoveInstance(instance);
            _solid.Remove(tree);
        }
        row.standing.Clear();
    }

    void Close(Row row)
    {
        Clear(row);
        row.system?.Dispose();
        row.system = null;
        row.grown.Clear();
        if (row == _row) TreeGenerator.Release(row.species);   // the others are assets
        row.species = null;
    }

    // After everything has moved; the torn ends come later (WoodStage)
    void LateUpdate()
    {
        _row.system?.Tick(Time.deltaTime);
        foreach (Row r in _beside) r.system?.Tick(Time.deltaTime);
    }

    // ---- the hand: BreakLab's keys
    void Drop()
    {
        if (_held && _tree >= 0 && _stage.world.Tree(_tree) != null) _stage.world.Pull(_tree, -1, default, default, 0f);
        _held = false;
        _tree = -1;
    }

    void Hand()
    {
        Camera cam = Camera.main;
        if (cam == null) return;
        if (Input.GetKeyDown(KeyCode.Tab)) _panel = !_panel;
        if (Input.GetKeyDown(KeyCode.N)) _slow = !_slow;
        Time.timeScale = _slow ? 0.12f : 1f;
        if (Input.GetKeyDown(KeyCode.Backspace)) 
        {
            Clear(_row);
            foreach (Row r in _beside) Clear(r);
            _stage.chips?.Clear();
            Stand(_row);
            foreach (Row r in _beside) Stand(r);
        }
        WoodWorld w = _stage.world;
        bool free = Cursor.lockState == CursorLockMode.Locked;
        var ray = new Ray(cam.transform.position, cam.transform.forward);
        if (!_held && !w.Point(ray, 60f, 0.012f, out _tree, out _rod, out _at, out _far)) _tree = -1;
        if (free && _tree >= 0 && !_held && Input.GetMouseButtonDown(0))
        {
            WoodTree t = w.Wake(_tree);
            if (t != null) { _held = true; _local = t.End(_rod) * _at; }
        }
        if (_held && (!Input.GetMouseButton(0) || !free || w.Tree(_tree) == null)) Drop();
        if (_held) { w.Pull(_tree, _rod, _local, ray.origin + ray.direction * _far, 6000f); return; }
        if (_tree < 0) return;
        Vector3 p = ray.origin + ray.direction * _far, way = ray.direction;
        way.y = 0f;
        if (Input.GetKeyDown(KeyCode.H)) w.Strike(_tree, p, ray.direction * 900f);
        if (Input.GetKeyDown(KeyCode.V)) w.Fell(_tree, way);
        if (Input.GetKeyDown(KeyCode.L)) w.Split(_tree, p);
        if (Input.GetKeyDown(KeyCode.X) && w.Aim(ray, 6f, out int lying, out int piece, out Vector3 at)) w.Chop(lying, piece, at);
    }

    void OnGUI()
    {
        var mid = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter };
        GUI.Label(new Rect(Screen.width * 0.5f - 30f, Screen.height * 0.5f - 12f, 60f, 24f), _held ? "( + )" : _tree >= 0 ? "[ + ]" : "+", mid);
        if (!_panel) return;
        GUILayout.BeginArea(kPanel, GUI.skin.box);
        GUILayout.Label("Left mouse pulls a branch   H hit   V fell");
        GUILayout.Label("L lightning   X chop lying wood   N slow motion");
        GUILayout.Label("Backspace: whole again   F fly   Tab hides this");
        GUILayout.BeginHorizontal();
        GUILayout.Label("wind " + _speed.ToString("F0") + " m/s", GUILayout.Width(90f));
        _speed = GUILayout.HorizontalSlider(_speed, 0f, 80f);
        GUILayout.EndHorizontal();
        GUILayout.Label(Status);
        GUILayout.Label(_ms.ToString("F1") + " ms a frame, breaking " + _stage.StepMs.ToString("F2") + " ms");
        if (_row.system != null)
        {
            ShrubSystemStats s = _row.system.Stats;
            int all = 0;
            foreach (var g in _row.grown) all += _row.system.Variant(g.variant).Leaves.Length;
            if (s.valid) GUILayout.Label("leaves drawn " + (s.leavesNear + s.leavesMid + s.leavesFar) + " of " + all + " (new trees)");
        }
        GUILayout.EndArea();
    }

    void OnDestroy()
    {
        if (_stage != null) { Close(_row); foreach (Row r in _beside) Close(r); }
        if (_building != null) TreeGenerator.Release(_building.species);   // its threads finish on their own data and are dropped
        if (_ground != null) Destroy(_ground);
        if (_blows != null) Destroy(_blows);
    }
}
