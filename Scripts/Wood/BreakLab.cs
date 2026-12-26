using System;
using UnityEngine;

// Scenes/BreakLab.unity: two trees to break. WASD and mouse to walk, F to fly; the cross shows what the hand would take.
[RequireComponent(typeof(WoodStage))]
public sealed class BreakLab : MonoBehaviour
{
    public ShrubSpecies[] species = Array.Empty<ShrubSpecies>();
    [Tooltip("One per species.")] public bool[] pine = Array.Empty<bool>();
    public int first, second = 1; public float apart = 11f;
    [Tooltip("The real trees of the GpuFloraLab (WoodGrove) instead of the stage's own. U in play.")] public bool real;
    public static bool HandsFull;      // something is carried (Scripts/Items): the left mouse is not ours
    public WoodStage Stage { get; private set; }

    int _a = -1, _b = -1, _variant, _tree = -1, _rod; float _wind, _snow, _wet = 0.35f, _gusts = 0.5f, _dead, _dry, _burnt, _hand = 6000f, _blow = 900f, _far, _at, _scan; bool _slow, _held, _panel = true; Mesh _ground; MaterialPropertyBlock _plain; Vector3 _local; string _last = "", _missing = ""; WoodGrove _grove;
    static readonly Rect kPanel = new Rect(10f, 10f, 330f, 452f);

    static float Ground(float x, float z) => 0.5f * Mathf.Sin(x * 0.09f) * Mathf.Cos(z * 0.07f) + 0.12f * Mathf.Sin(x * 0.31f + z * 0.23f) - 0.05f;

    void Start()
    {
        Stage = GetComponent<WoodStage>(); Stage.ground = Ground; Stage.wind = Wind; Stage.wetness = p => _wet; Stage.world.stones.Add(Stone(new Vector3(6f, 0f, -4f), 0.7f)); Stage.world.stones.Add(Stone(new Vector3(-5f, 0f, 3f), 0.5f));
        Stage.world.OnBreak += e => { if (e.kind == WoodEventKind.Uproot) _last = "The roots give: the plate lifts"; else if (e.kind != WoodEventKind.Strike) _last = $"{e.kind}: {e.radius * 200f:F0} cm thick, {e.energy:F0} J"; };
        BuildGround(); Reset(); var cam = Camera.main; if (cam == null) return; var c = cam.GetComponent<GrassLabController>(); if (c == null) c = cam.gameObject.AddComponent<GrassLabController>();
        c.Init(Ground, 70f); c.Teleport(new Vector3(4f, Ground(4f, -17f) + 1.7f, -17f), -6f, -8f, false);
    }
    static WoodCapsule Stone(Vector3 p, float r) { p.y = Ground(p.x, p.z) + 0.2f * r; return new WoodCapsule { a = p - Vector3.right * r * 0.3f, b = p + Vector3.right * r * 0.3f, ra = r, rb = r, tree = -1, rod = -1 }; }
    void OnEnable() => GrassLabController.PanelAt += OnPanel;
    void OnDisable() { GrassLabController.PanelAt -= OnPanel; Time.timeScale = 1f; }
    void OnDestroy() { TreeSnow.Hand = -1f; if (_ground != null) Destroy(_ground); }
    bool OnPanel(Vector2 p) => _panel && kPanel.Contains(p);

    // Gusts that travel with the wind, stronger higher up.
    Vector3 Wind(Vector3 p)
    {
        if (_wind <= 0f) return Vector3.zero; float t = Time.time, s = p.x - _wind * 0.6f * t, g = 1f + _gusts * (0.6f * Mathf.Sin(s * 0.11f) + 0.4f * Mathf.Sin(s * 0.29f + p.z * 0.17f + 1.3f)), h = Mathf.Clamp(0.45f + 0.055f * (p.y - Ground(p.x, p.z)), 0.45f, 1.15f);
        return new Vector3(1f, 0f, 0.18f * Mathf.Sin(t * 0.7f + p.x * 0.05f)) * (_wind * g * h);
    }

    // New trees, whole again, with the sliders' wood.
    public void Reset()
    {
        if (Stage == null) return; _held = false; Stage.Clear(); if (_grove != null) _grove.Clear(); if (_panel) TreeSnow.Hand = _snow; TreeSnow.Settle(); Stage.chips?.Clear(); FireBlast.ClearAll();      /* smoke stays in the air for over a minute */ _a = _b = _tree = -1; _last = ""; if (species.Length == 0) { Debug.LogError("BreakLab: no species set.", this); enabled = false; return; }
        if (real) { if (_grove == null) _grove = gameObject.AddComponent<WoodGrove>(); if (!_grove.Ready()) { _missing = _grove.Fault; real = false; } } if (!real && _grove != null) _grove.Calm(); Stage.world.evens = real;
        Plant(first % species.Length, 0f, 0, id => _a = id); Plant(second % species.Length, apart, 1, id => _b = id); if (real) _grove.Go();      // the first time they stand there a second or two later
    }
    void Plant(int k, float x, int more, Action<int> then)
    {
        var s = species[k]; uint seed = s.variantSeeds.Length > 0 ? s.variantSeeds[(_variant + more) % s.variantSeeds.Length] : 1u; float z = more * 1.5f; bool p = k < pine.Length && pine[k];
        var foot = new Vector3(x, Ground(x, z) - 0.05f, z); var kind = p ? WoodKind.Pine : WoodKind.Oak; var wood = new WoodCondition { dead = _dead, dry = _dry }; if (real) _grove.Plant(s, seed, foot, kind, wood, more * 1.1f, Stands); else Stage.PlantSoon(s, seed, foot, kind, wood, more * 1.1f, Stands);
        void Stands(int id)
        {
            if (_burnt > 0f) { int n = Stage.Segments(id); for (int i = 0; i < n; i++) Stage.world.Weaken(id, i, _burnt * (0.6f + 0.8f * WoodMath.Hash01((uint)i, 71u))); }
            then(id);
        }
    }

    void Update()
    {
        var cam = Camera.main; if (Stage == null || cam == null || _ground == null || Stage.Material == null) return;
        Graphics.RenderMesh(new RenderParams(Stage.Material) { matProps = _plain, worldBounds = _ground.bounds, receiveShadows = true, shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.On }, _ground, 0, Matrix4x4.identity);
        var w = Stage.world; bool free = Cursor.lockState == CursorLockMode.Locked && !HandsFull; var ray = new Ray(cam.transform.position, cam.transform.forward);
        if (!_held) { _scan -= Time.unscaledDeltaTime; if (_scan <= 0f) { _scan = 0.05f; if (!w.Point(ray, 60f, 0.012f, out _tree, out _rod, out _at, out _far)) _tree = -1; } }
        if (free && _tree >= 0 && !_held && Input.GetMouseButtonDown(0)) { var t = w.Wake(_tree); if (t != null) { _held = true; _local = t.End(_rod) * _at; } }
        if (_held && (!Input.GetMouseButton(0) || !free || w.Tree(_tree) == null)) { _held = false; if (w.Tree(_tree) != null) w.Pull(_tree, -1, default, default, 0f); }
        if (_held) w.Pull(_tree, _rod, _local, ray.origin + ray.direction * _far, _hand);
        else if (_tree >= 0)
        {
            Vector3 p = ray.origin + ray.direction * _far, way = ray.direction; way.y = 0f;
            if (Input.GetKeyDown(KeyCode.H)) w.Strike(_tree, p, ray.direction * _blow);
            if (Input.GetKeyDown(KeyCode.V)) w.Fell(_tree, way);
            if (Input.GetKeyDown(KeyCode.L)) w.Split(_tree, p);
            if (Input.GetKeyDown(KeyCode.X) && w.Aim(ray, 6f, out int tr, out int piece, out Vector3 at)) w.Chop(tr, piece, at);
        }
        if (Input.GetKeyDown(KeyCode.N)) _slow = !_slow; if (Input.GetKeyDown(KeyCode.Tab)) _panel = !_panel; if (Input.GetKeyDown(KeyCode.Backspace)) Reset(); if (Input.GetKeyDown(KeyCode.M)) { _variant++; Reset(); } if (Input.GetKeyDown(KeyCode.K)) { first++; Reset(); }
        if (Input.GetKeyDown(KeyCode.U)) Swap(); if (real) _grove.Blow(Vector3.right, _wind, Ground);
        Time.timeScale = _slow ? 0.12f : 1f;
    }

    void Swap() { real = !real; _missing = ""; Reset(); }

    void OnGUI()
    {
        if (Stage == null || Stage.world == null || species.Length == 0) return; var mid = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter }; GUI.Label(new Rect(Screen.width * 0.5f - 30f, Screen.height * 0.5f - 12f, 60f, 24f), _held ? "( + )" : _tree >= 0 ? "[ + ]" : "+", mid);
        if (!_panel) return; GUI.Box(kPanel, GUIContent.none); float y = 14f; Line("Left mouse pulls a branch   H hit   V fell"); Line("L lightning   X chop lying wood   N slow motion"); Line("M other seed   K other species   Backspace reset"); Line("F fly   Esc frees the mouse   Tab hides this"); if (GUI.Button(new Rect(18f, y, 312f, 20f), real ? "U  the real trees (back to the lab's own)" : "U  the lab's own trees (to the real ones)")) Swap(); y += 22f;
        Slide("wind, m/s", ref _wind, 0f, 65f, "F0"); Slide("snow, kg/m2", ref _snow, 0f, 32f, "F0"); TreeSnow.Hand = _snow; Slide("wet ground", ref _wet, 0f, 1f, "F2"); Slide("gusts", ref _gusts, 0f, 1f, "F2"); Slide("hand, N", ref _hand, 200f, 60000f, "F0"); Slide("blow, N s", ref _blow, 50f, 8000f, "F0");
        GUI.changed = false; Slide("dead", ref _dead, 0f, 1f, "F2"); Slide("dry", ref _dry, 0f, 1f, "F2"); Slide("burnt", ref _burnt, 0f, 0.6f, "F2"); if (GUI.changed) _last = "Reset plants trees of this wood";
        if (GUI.Button(new Rect(18f, y, 90f, 22f), "Reset")) Reset(); if (GUI.Button(new Rect(114f, y, 104f, 22f), "Fell the first") && _a >= 0) Stage.world.Fell(_a, Vector3.right); if (GUI.Button(new Rect(224f, y, 106f, 22f), _slow ? "Full speed" : "Slow motion")) _slow = !_slow; y += 26f;
        Line($"awake {Stage.world.Awake()}   danger {(_a < 0 ? 0f : Stage.world.Danger(_a)):F2} / {(_b < 0 ? 0f : Stage.world.Danger(_b)):F2}   step {Stage.StepMs:F2} ms"); if (_missing != "" || real) { string wrong = _missing != "" ? _missing : _grove.Fault; var was = GUI.color; if (wrong != "") GUI.color = new Color(1f, 0.45f, 0.35f); Line(wrong != "" ? wrong : _grove.Told()); GUI.color = was; } Line(_last);
        void Line(string s) { GUI.Label(new Rect(18f, y, 314f, 20f), s); y += 19f; }
        void Slide(string name, ref float v, float lo, float hi, string f) { GUI.Label(new Rect(18f, y, 120f, 20f), name + "  " + v.ToString(f)); v = GUI.HorizontalSlider(new Rect(142f, y + 5f, 186f, 16f), v, lo, hi); y += 21f; }
    }

    void BuildGround()
    {
        var s = new WoodSkin(); const int N = 100; const float H = 80f;
        for (int j = 0; j <= N; j++) for (int i = 0; i <= N; i++)
        {
            float x = (i * 2f / N - 1f) * H, z = (j * 2f / N - 1f) * H, c = 0.85f + 0.3f * Mathf.PerlinNoise(x * 0.35f + 50f, z * 0.35f + 50f); var n = new Vector3(Ground(x - 0.2f, z) - Ground(x + 0.2f, z), 0.4f, Ground(x, z - 0.2f) - Ground(x, z + 0.2f)).normalized;
            int k = s.Point(default, default, 0f, 0f, new Color(0.17f * c, 0.22f * c, 0.09f * c)); s.at[k] = new Vector3(x, Ground(x, z), z); s.dir[k] = n;
        }
        for (int j = 0; j < N; j++) for (int i = 0; i < N; i++) { int a = j * (N + 1) + i; s.Quad(a, a + N + 1, a + N + 2, a + 1); }
        foreach (var c in Stage.world.stones) Ball((c.a + c.b) * 0.5f, new Vector3(1.3f * c.ra, c.ra, c.ra));
        void Ball(Vector3 m, Vector3 r)
        {
            int f = s.points; for (int j = 0; j <= 10; j++) for (int i = 0; i <= 16; i++) { float v = j * Mathf.PI / 10f, u = i * Mathf.PI / 8f; var d = new Vector3(Mathf.Sin(v) * Mathf.Cos(u), Mathf.Cos(v), Mathf.Sin(v) * Mathf.Sin(u)); int k = s.Point(default, default, 0f, 0f, new Color(0.35f, 0.34f, 0.32f)); s.at[k] = m + Vector3.Scale(d, r); s.dir[k] = d; }
            for (int j = 0; j < 10; j++) for (int i = 0; i < 16; i++) { int a = f + j * 17 + i; s.Quad(a, a + 1, a + 18, a + 17); }
        }
        _ground = s.ToMesh(); _plain = new MaterialPropertyBlock(); _plain.SetInt("_WoodMode", 0);
    }
}
