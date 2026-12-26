using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Scenes/SmashLab.unity (Marching Cubes / Labs / Build SmashLab): a house, walls, slabs, boulders, pots and glass to break, by day. Everything is made on Play.
// You walk and fly as in GrassLab (GrassLabController; Space only jumps). Stones that lie about can be picked up and swung (Scripts/Items/Hands: E, left mouse).
//   1 stone  2 stone axe  3 sledgehammer  4 5 6 dynamite  7 powder keg  8 crate  9 a row of 1, 10 and 100 sticks  0 a charge as strong as the slider says  T a bottle: SmashTools
//   click  put a charge down, its fuse burns      right mouse  throw it, or a stone      H  hammer blow where you look      X  explosion there      P  pull out the part you look at
//   Backspace  put everything back      L  show the load      K  slow motion      Tab  panel
public sealed class SmashLab : MonoBehaviour
{
    public BreakMaterial[] materials = new BreakMaterial[0]; public Material itemMaterial; public Explosive[] explosives = new Explosive[0]; public Shader shader, glassShader, treeShader; public ShrubSpecies oak, pine; public Texture2D stone, stoneNormal, wood, woodNormal;
    [Header("The sliders")]
    [Range(0.1f, 5f)] public float force = 1f;              // times the speed of a throw and a blow
    [Range(0.1f, 5f)] public float strength = 1f;           // times the strength of everything
    [Range(0.5f, 40f)] public float stoneMass = 5f; [Range(0.1f, 1000f)] public float sticks = 5f; [Range(0.5f, 20f)] public float hammerMass = 6f;

    readonly Dictionary<string, BreakMaterial> _used = new Dictionary<string, BreakMaterial>(); readonly Dictionary<string, BreakMaterial> _saved = new Dictionary<string, BreakMaterial>(); readonly List<Object> _made = new List<Object>(); readonly List<ItemBody> _stones = new List<ItemBody>(); readonly int[] _standing = { -1, -1, -1, -1 }; Coroutine _putting;
    Camera _cam; GrassLabController _walker; BreakWorld _world; Hands _hands; SmashTools _tools; BlastPush _push; WoodStage _wood; WoodLink _link; BreakTrees _trees; BreakWood _falls; bool _panel = true, _slow; int _chosen; float _fixed; string _told = ""; uint _seed = 1; float _frame = 16f;
    static float Ground(float x, float z) => 0f;

    void OnEnable()
    {
        GrassLabController.PanelAt += OnPanel; for (int i = transform.childCount - 1; i >= 0; i--) Destroy(transform.GetChild(i).gameObject); _cam = Camera.main; if (_cam == null) { Debug.LogError("SmashLab: the scene has no main camera.", this); enabled = false; return; } _fixed = Time.fixedDeltaTime;
        _used.Clear(); _saved.Clear(); foreach (var n in BreakMaterial.Names) { BreakMaterial a = null; foreach (var m in materials) if (m != null && m.name == n) a = m; var own = a != null ? Instantiate(a) : BreakMaterial.Make(n); own.name = n; own.version = 1; _used[n] = own; _saved[n] = a; _made.Add(own); }
        _world = BreakWorld.Ensure(); _world.transform.SetParent(transform, false); if (shader != null) _world.shader = shader; if (glassShader != null) _world.glassShader = glassShader; _world.stone = stone; _world.stoneNormal = stoneNormal; _world.wood = wood; _world.woodNormal = woodNormal; _world.Done += Told;
        Scenery(); _cam.nearClipPlane = 0.05f; _cam.GetUniversalAdditionalCameraData().renderPostProcessing = true; if (!_cam.TryGetComponent(out _walker)) _walker = _cam.gameObject.AddComponent<GrassLabController>(); _walker.settings.walkSpeed = 3f; _walker.settings.runSpeed = 7f; _walker.settings.flySpeed = 4f; _walker.settings.flyFastSpeed = 14f; _walker.Init(Ground, 90f)      /* as far as the ground patch at z = 60 (menu Add Ground Patch To Scene) */; _walker.Teleport(new Vector3(0f, 1.6f, -5.5f), 0f, 4f, false);
        ItemWorld.Ensure(itemMaterial); _hands = Hands.Ensure(_cam); _tools = new SmashTools(_hands, _cam, explosives); _push = BlastPush.Ensure(_cam); if (BottleFires.Instance == null) BottleFires.Ensure(ItemWorld.Instance, null); Woods(); var all = Parts(); while (all.MoveNext()) { }
    }
    void OnDisable() { if (_putting != null) StopCoroutine(_putting); _putting = null; GrassLabController.PanelAt -= OnPanel; if (_world != null) _world.Done -= Told; _tools?.Close(); _tools = null; _trees?.Close(); _trees = null; _falls = null; BreakTrees.Torn = null; _link?.Close(); if (_link != null && ItemWorld.Instance != null) ItemWorld.Instance.sources.Remove(_link); _link = null; if (_slow) { _slow = false; Time.timeScale = 1f; Time.fixedDeltaTime = _fixed; } BreakGraph.Strength = 1f; foreach (var o in _made) if (o != null) Destroy(o); _made.Clear(); }
    void Told(BreakWorld.Told t) { _told = $"{t.what}: worked out in {t.ms:0.0} ms, seen after {t.wait:0} ms ({t.frames} frames), at most {t.slowest:0.0} ms of a frame; {t.rounds} rounds, {t.broken} cracks, {t.pieces} pieces"; }

    // ---- what stands there ----------------------------------------------------------------------------------------------------------

    Material Paint(Color c) { var m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = c }; m.SetFloat("_Smoothness", 0.1f); _made.Add(m); return m; }
    void Scenery()
    {
        var land = GameObject.CreatePrimitive(PrimitiveType.Plane); land.name = "Ground"; land.hideFlags = HideFlags.DontSave; land.transform.SetParent(transform, false); land.transform.localScale = Vector3.one * 6f; land.GetComponent<Renderer>().sharedMaterial = Paint(new Color(0.33f, 0.31f, 0.22f)); DestroyImmediate(land.GetComponent<Collider>()); var box = land.AddComponent<BoxCollider>(); box.center = new Vector3(0f, -0.5f, 0f); box.size = new Vector3(10f, 1f, 10f);
        var table = GameObject.CreatePrimitive(PrimitiveType.Cube); table.name = "Table"; table.hideFlags = HideFlags.DontSave; table.transform.SetParent(transform, false); table.transform.position = new Vector3(2.9f, 0.35f, -1.2f); table.transform.localScale = new Vector3(2.8f, 0.7f, 0.7f); table.GetComponent<Renderer>().sharedMaterial = Paint(new Color(0.30f, 0.22f, 0.15f));
        Light sun = null; foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) if (l.type == LightType.Directional) sun = l; if (sun == null) { var go = new GameObject("Sun") { hideFlags = HideFlags.DontSave }; go.transform.SetParent(transform, false); sun = go.AddComponent<Light>(); sun.type = LightType.Directional; } sun.transform.rotation = Quaternion.Euler(46f, 38f, 0f); sun.intensity = 1.4f; sun.color = new Color(1f, 0.96f, 0.9f); sun.shadows = LightShadows.Soft;
        RenderSettings.ambientMode = AmbientMode.Trilight; RenderSettings.ambientSkyColor = new Color(0.52f, 0.62f, 0.78f); RenderSettings.ambientEquatorColor = new Color(0.48f, 0.50f, 0.50f); RenderSettings.ambientGroundColor = new Color(0.26f, 0.23f, 0.18f); RenderSettings.fog = false; Physics.SyncTransforms();
    }
    // Trees have their own way of breaking (Scripts/Wood).
    void Woods()
    {
        for (int i = 0; i < _standing.Length; i++) _standing[i] = -1;
#if UNITY_EDITOR
        if (oak == null) oak = WoodStage.Find("OakTree"); if (pine == null) pine = WoodStage.Find("PineFormalUpright");      // a scene made before there were trees
#endif
        if (oak == null && pine == null) return; var go = new GameObject("Trees") { hideFlags = HideFlags.DontSave }; go.SetActive(false); go.transform.SetParent(transform, false); _wood = go.AddComponent<WoodStage>(); if (treeShader != null) _wood.shader = treeShader; _wood.ground = Ground; go.SetActive(true); if (_wood.world == null) { _wood = null; return; }
        _link = new WoodLink(_wood.world, ItemWorld.Instance); _trees = new BreakTrees(_wood.world) { say = s => _hands.Say(s) }; BreakTrees.Torn = (w, t, from, way, over) => w.Blast(t, from, way, over); _falls = new BreakWood(_wood.world); _link.AddStill(new Vector3(2.9f, 0.35f, -1.2f), new Vector3(1.4f, 0.35f, 0.35f));   // the table; after the link: a blow wakes the tree first
    }
    // A thread grows it the first time (WoodStage.PlantSoon), so it may come a second later. The old one stands until then and goes in the same frame. Asked twice before that, the later one takes the earlier one's place.
    void Plant(int k, ShrubSpecies s, WoodKind kind, Vector3 at)
    {
        var stage = _wood; if (s == null) { Stands(-1); return; } stage.PlantSoon(s, s.variantSeeds != null && s.variantSeeds.Length > 0 ? s.variantSeeds[0] : 1u, at + Vector3.down * 0.05f, kind, default, 0f, Stands);
        void Stands(int id)
        {
            if (this == null || stage != _wood || _trees == null) return; int old = _standing[k]; _standing[k] = id; if (old >= 0) stage.Remove(old); _trees.Clear(); foreach (int t in _standing) if (t >= 0) _trees.Add(t);
        }
    }
    // One part a frame, so that none of them is long. Asked again meanwhile it begins anew.
    void Build() { if (_putting != null) StopCoroutine(_putting); _putting = StartCoroutine(Parts()); }
    IEnumerator Parts()
    {
        Step("what lies about", _world.Sweep); if (_wood != null && _wood.chips != null) Step("chips", () => { var c = _wood.chips; for (int i = 0; i < c.shown.Length; i++) c.shown[i].w = 2f; c.changed = true; }); var items = ItemWorld.Ensure(itemMaterial); items.bodies.RemoveAll(b => b == null);
        // charges first: none may go off on what is put there now
        Step("charges", () => { foreach (var b in items.bodies.ToArray()) if (b != null && Charge.Of(b.item) != null) Off(b); }); yield return null; Step("stones", () => { foreach (var b in _stones) Off(b); }); _stones.Clear(); yield return null;
        if (_wood != null) for (int i = 0; i < 4; i++) { int k = i; bool leafy = k == 0 || k == 3; Step("a tree", () => Plant(k, leafy ? oak : pine, leafy ? WoodKind.Oak : WoodKind.Pine, k == 0 ? new Vector3(17f, 0f, 6f) : k == 1 ? new Vector3(-18f, 0f, 9f) : k == 2 ? new Vector3(-8.5f, 0f, 11f) : new Vector3(8.5f, 0f, 11f))); yield return null; }
        Random.InitState(7); _world.spares = true; Step("things", () => _world.Renew(Things)); yield return null; void Off(ItemBody b) { if (b != null && items.bodies.Contains(b)) Step("taking away " + b.name, () => ItemWorld.Discard(items.Lift(b))); } void Things()
        {
        BreakSets S() => new BreakSets((d, n) => d.material = _used[n]); void Stand(string n, System.Func<BreakSets, List<BreakPartDef>> make, Vector3 at, float yaw = 0f) { var s = S(); _world.Make(n, () => make(s), at, Quaternion.Euler(0f, yaw, 0f), Ground); } void Loose(string n, System.Func<BreakSets, BreakPartDef> make, Vector3 at, float yaw = 0f) { var s = S(); _world.Make(n, () => new List<BreakPartDef> { make(s) }, at, Quaternion.Euler(0f, yaw, 0f), null); }
        Stand("house", s => s.House(), new Vector3(0f, 0f, 9f), 180f); Stand("wall", s => s.Wall(new Vector3(4f, 2.2f, 0.3f), true), new Vector3(-7f, 0f, 5f), -20f); Stand("brick wall", s => s.Wall(new Vector3(2.4f, 1.8f, 0.12f), false, "Brick", true), new Vector3(-11f, 0f, 2.5f), -35f);
        Stand("slab", s => s.Slab(), new Vector3(6.2f, 0f, 3.6f)); Stand("shelf", s => s.Shelf(), new Vector3(9.3f, 0f, 3f), 10f); Stand("plank", s => s.Plank(), new Vector3(8.8f, 0f, 0.6f), 20f); Stand("window", s => s.Window(), new Vector3(6.2f, 0f, 0.4f), 15f);
        Loose("small boulder", s => s.Boulder("Granite", 0.22f, 11), new Vector3(-1.6f, 0f, 0.4f)); Loose("boulder", s => s.Boulder("Granite", 0.55f, 5), new Vector3(-3.3f, 0f, 1f), 40f); Loose("big boulder", s => s.Boulder("Granite", 1.15f, 23), new Vector3(-6.2f, 0f, -0.6f), 80f); Loose("sandstone", s => s.Boulder("Sandstone", 0.55f, 9), new Vector3(-3.4f, 0f, -1.6f)); Loose("ice", s => s.Boulder("Ice", 0.4f, 31), new Vector3(-1.7f, 0f, -1.4f));
        string[] pots = { "pot", "bowl", "plate" }; for (int i = 0; i < 3; i++) { string k = pots[i]; Loose(k, s => s.Pot(k), new Vector3(1.85f + 0.5f * i, 0.702f, -1.2f)); } Loose("tile", s => { var t = s.Tile(); t.turn = BreakMath.Turn(0f, 90f); t.at = new Vector3(0f, 0.007f, 0f); return t; }, new Vector3(3.4f, 0.702f, -1.2f)); Loose("big pot", s => { var p = s.Pot("pot"); for (int i = 0; i < p.profile.Length; i++) p.profile[i] *= 1.6f; p.at.y = 0.302f; p.size.z = 0.014f; return p; }, new Vector3(3.95f, 0.702f, -1.2f));
        for (int j = 0; j < 4; j++) for (int i = 0; i < 3; i++) { float x = 0.25f * (i - 1) + (j % 2) * 0.06f, y = 0.0355f + 0.0715f * j; Loose("brick", s => s.Brick(new Vector3(0f, 0f, 0f), 0f), new Vector3(1.2f + x, y, 1.6f)); }
        }
        for (int n = 0; n < 5; n++) { int i = n; Step("a new stone", () => { float k = 0.8f + 0.12f * i; var b = items.Spawn(Item.Stone(new Vector3(0.085f, 0.065f, 0.075f) * k, (uint)(3 + 7 * i)), new Vector3(-0.6f + 0.35f * i, 0.09f, -2.8f), Quaternion.Euler(0f, 50f * i, 0f)); _stones.Add(b); }); yield return null; }
        _putting = null;
    }
    // One part of putting back: if it fails, that is logged with its name and its cause, and the rest is still done.
    void Step(string what, System.Action a) { try { a(); } catch (System.Exception e) { Debug.LogError("SmashLab, putting back: " + what + " failed", this); Debug.LogException(e, this); } }

    // ---- what one can do to it ---------------------------------------------------------------------------------------------------------

    bool Look(out RaycastHit h) => Physics.Raycast(_cam.transform.position, _cam.transform.forward, out h, 40f);
    void Throw() { float r = Mathf.Pow(stoneMass / (2500f * 0.68f * 4.18879f * 0.8f), 1f / 3f); var it = Item.Stone(new Vector3(1.05f, 0.85f, 0.9f) * r, _seed++ * 13u); Vector3 f = _cam.transform.forward; var b = ItemWorld.Instance.Spawn(it, _cam.transform.position + f * (0.5f + r), Random.rotation); b.rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic; b.rb.linearVelocity = f * (14f * force) + Vector3.up; _stones.Add(b); }
    void Hammer() { if (!Look(out var h) || h.distance > 6f) return; Vector3 f = _cam.transform.forward; var t = BreakThing.Of(h.collider); if (t != null) t.Hit(h.point, f, hammerMass, 11f * force); if (h.rigidbody != null) h.rigidbody.AddForceAtPosition(f * Mathf.Min(hammerMass * 11f * force, 6f * h.rigidbody.mass), h.point, ForceMode.Impulse); }
    void Pull() { if (!Look(out var h)) return; var t = BreakThing.Of(h.collider); if (t == null || t.loose) return; var p = t.PartOf(h.collider); if (p != null) { Vector3 way = -_cam.transform.forward; way.y = 0f; t.Take(p, way); } }

    void Update()
    {
        using var clocked = BlastClock.Of("SmashLab.Update");
        BreakGraph.Strength = strength; _world.force = force; _frame = Mathf.Lerp(_frame, Time.unscaledDeltaTime * 1000f, 0.05f); if (Input.GetKeyDown(KeyCode.Tab)) { _panel = !_panel; if (_panel) Cursor.lockState = CursorLockMode.None; } if (Input.GetKeyDown(KeyCode.Backspace)) Build(); if (Input.GetKeyDown(KeyCode.L)) _world.ShowLoad(!_world.showLoad); if (Input.GetKeyDown(KeyCode.K)) Slow(!_slow);
        if (Cursor.lockState == CursorLockMode.Locked && Input.GetMouseButtonDown(1) && !_tools.Throw()) Throw(); _tools.own = sticks; _tools.force = force; _tools.Update(true); if (_trees != null) _trees.force = force; _link?.Step(); _falls?.Step(Time.deltaTime); if (Input.GetKeyDown(KeyCode.H)) Hammer(); if (Input.GetKeyDown(KeyCode.P)) Pull(); if (Input.GetKeyDown(KeyCode.X) && Look(out var h)) Explosion.At(h.point + h.normal * 0.06f, sticks * Explosion.Stick);
    }
    void Slow(bool on) { _slow = on; Time.timeScale = on ? 0.15f : 1f; Time.fixedDeltaTime = on ? Mathf.Max(_fixed * 0.15f, 0.003f) : _fixed; }

    // ---- the panel ------------------------------------------------------------------------------------------------------------------------

    static readonly (float to, string word)[] kStrength = { (0.4f, "very weak"), (2f, "weak"), (8f, "middling"), (30f, "strong"), (1e9f, "very strong") }, kBrittle = { (0.15f, "tough"), (0.45f, "gives a little"), (0.65f, "brittle"), (1e9f, "very brittle") }, kLasts = { (0.6f, "soon worn"), (2f, "usual"), (6f, "lasting"), (1e9f, "very lasting") };
    static string Word(float v, (float to, string word)[] of) { foreach (var (to, word) in of) if (v < to) return word; return ""; }
    bool _more; const float kW = 380f, kH = 832f; bool OnPanel(Vector2 p) => _panel && p.x < kW + 10f && p.y < kH + 10f; float _y;
    float Row(string name, float v, float a, float b, bool log = false, string unit = "")
    {
        GUI.Label(new Rect(20f, _y, 120f, 22f), name); float w = GUI.HorizontalSlider(new Rect(140f, _y + 5f, 120f, 18f), log ? Mathf.Log(Mathf.Max(v, a)) : v, log ? Mathf.Log(a) : a, log ? Mathf.Log(b) : b); if (log) w = Mathf.Exp(w); if (Mathf.Abs(w - v) < 1e-4f * Mathf.Max(Mathf.Abs(v), 0.01f)) w = v; GUI.Label(new Rect(265f, _y, 120f, 22f), (w < 10f ? w.ToString("0.##") : w.ToString("0")) + unit); _y += 21f; return w;
    }
    bool Button(string name, float x, float w) => GUI.Button(new Rect(x, _y, w, 22f), name);
    void OnGUI()
    {
        GUI.Label(new Rect(Screen.width * 0.5f - 4f, Screen.height * 0.5f - 11f, 20f, 22f), "+"); if (!_panel) return; GUI.Box(new Rect(10f, 10f, kW, kH), "SmashLab"); _y = 34f;
        GUI.Label(new Rect(20f, _y, kW - 20f, 140f), SmashTools.Keys + "\nHold left mouse and move it: swing. Click: put a charge down, lit\nRight mouse throw. E pick up (puts the fuse out), G drop\nH hammer, X explosion at once, P pull a part out\nBackspace all back, L load, K slow, F fly, Tab panel"); _y += 138f;
        force = Row("Force", force, 0.1f, 5f, true, " x"); strength = Row("Strength of all", strength, 0.1f, 5f, true, " x"); stoneMass = Row("Thrown stone", stoneMass, 0.5f, 40f, true, " kg"); hammerMass = Row("Hammer", hammerMass, 0.5f, 20f, true, " kg"); sticks = Row("Your charge", sticks, 0.1f, 1000f, true, " sticks"); if (Button(_push.push ? "Blast pushes you: on" : "Blast pushes you: off", 20f, 170f)) _push.push = !_push.push; if (Button(_push.shake ? "Shakes the view: on" : "Shakes the view: off", 195f, 170f)) _push.shake = !_push.shake; _y += 26f; if (Button(BottleBreak.Full ? "Bottles: with water" : "Bottles: empty", 20f, 170f)) BottleBreak.Full = !BottleBreak.Full; _y += 26f;
        if (Button("All back", 20f, 90f)) Build(); if (Button(_world.showLoad ? "Load: on" : "Load: off", 115f, 90f)) _world.ShowLoad(!_world.showLoad); if (Button(_slow ? "Slow: on" : "Slow: off", 210f, 90f)) Slow(!_slow); _y += 30f;
        string name = BreakMaterial.Names[_chosen]; var m = _used[name]; if (Button("<", 20f, 30f)) _chosen = (_chosen + BreakMaterial.Names.Length - 1) % BreakMaterial.Names.Length; GUI.Label(new Rect(60f, _y, 180f, 22f), "Material: " + name); if (Button(">", 270f, 30f)) _chosen = (_chosen + 1) % BreakMaterial.Names.Length; _y += 26f;
        GUI.changed = false; ref var s = ref m.stuff; float hold = Mathf.Sqrt(s.pull * s.shear), now = Row("Strength", hold, 0.03f, 500f, true, "  " + Word(hold, kStrength)); if (now != hold) { float k = now / Mathf.Max(hold, 1e-3f); s.pull *= k; s.press *= k; s.shear *= k; }
        float b0 = Mathf.Clamp01(1f - Mathf.Log10(Mathf.Max(s.tough, 1f)) / 5f), b1 = Row("Brittleness", b0, 0f, 1f, false, "  " + Word(b0, kBrittle)); if (b1 != b0) s.tough = Mathf.Pow(10f, 5f * (1f - b1)); s.lasts = Row("Durability", s.Lasts, 0.1f, 20f, true, "  " + Word(s.Lasts, kLasts));
        GUI.Label(new Rect(20f, _y, kW - 20f, 54f), "Strength: how hard a blow must be. Brittleness: how far a crack\nruns, how many pieces. Durability: how many blows that are\na little too weak it stands."); _y += 54f; if (Button(_more ? "Fewer numbers" : "More numbers", 20f, 140f)) { _more = !_more; GUI.changed = false; } _y += 26f;
        if (_more) { s.pull = Row("Holds pulling", s.pull, 0.02f, 600f, true, " MPa"); s.press = Row("Holds pressing", s.press, 0.2f, 1000f, true, " MPa"); s.shear = Row("Holds shearing", s.shear, 0.02f, 400f, true, " MPa"); s.tough = Row("Toughness", s.tough, 1f, 200000f, true, " J/m2"); s.stiff = Row("Stiffness", s.stiff, 0.1f, 300f, true, " GPa"); s.density = Row("Density", s.density, 200f, 9000f, true, " kg/m3"); if (s.Grain) s.across = Row("Across the grain", s.across, 0.02f, 0.9f, true, " x"); s.crumble = Row("Crumbles", s.crumble, 0f, 1f); }
        if (GUI.changed) m.version++;
        if (Button("Does it still stand?", 20f, 140f)) _world.Recheck(); if (Button("As saved", 165f, 75f)) { m.stuff = _saved[name] != null ? _saved[name].stuff : BreakMaterial.Usual(name, out _, out _); m.version++; }
#if UNITY_EDITOR
        if (_saved[name] != null && Button("Save", 245f, 60f)) { UnityEditor.Undo.RecordObject(_saved[name], "Break material"); _saved[name].stuff = m.stuff; UnityEditor.EditorUtility.SetDirty(_saved[name]); UnityEditor.AssetDatabase.SaveAssetIfDirty(_saved[name]); }
#endif
        _y += 30f; GUI.Label(new Rect(20f, _y, kW - 20f, 90f), _told + $"\nloose pieces {_world.Pieces}, frame {_frame:0.0} ms");
    }
}
