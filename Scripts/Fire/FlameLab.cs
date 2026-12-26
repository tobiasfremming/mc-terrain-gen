using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Scenes/FlameLab.unity (Marching Cubes / Labs / Build FlameLab): a campfire, a torch and one burning log, by day, at dusk and at night, in any wind.
// Everything is made on Play. You walk and fly as in GrassLab (GrassLabController).
//   F1 campfire  F2 torch  F3 log  F4 all  F5 the smoke from afar      N day / dusk / night      L light / put out      P pause   O one step      T trunk beside the campfire   Y ring of stones      Tab panel
public sealed class FlameLab : MonoBehaviour
{
    public enum Hour { Day, Dusk, Night }
    public ComputeShader fluid, march; public Shader composite;
    public Hour hour = Hour.Night;
    public FireQuality quality = FireQuality.Medium;

    [Header("The sliders")]
    [Range(0.3f, 2f)] public float size = 1f;
    [Range(0.05f, 1f)] public float fuel = 0.5f;
    [Tooltip("m/s: the mean of a breeze that changes all the time.")] [Range(0f, 14f)] public float breeze = 3f;
    [Tooltip("Degrees it comes from, on the whole.")] [Range(0f, 360f)] public float breezeFrom = 270f;
    [Tooltip("How much it changes, and how gusty it is among the flames. 0: the same wind all the time.")] [Range(0f, 1.5f)] public float gusts = 0.5f;
    // The wind of this moment, m/s and degrees: for all that stands in the lab (Scripts/Items reads it). Setting it sets the breeze.
    [System.NonSerialized] public float wind = 3f, windFrom = 270f;
    [Range(0f, 2f)] public float detail = 1f, heat = 1f, brightness = 1f;
    [Range(0f, 1f)] public float rain = 0f;
    [Tooltip("The wood is not used up.")] public bool endless = true;

    public static float Ground(float x, float z) => 0f;
    public FireSite Campfire { get; private set; } public FireSite Torch { get; private set; } public FireSite Log { get; private set; }

    sealed class Seen { public FireSite site; public int id; public Item item; public Renderer look; }      // id 0: no wood of the site's
    readonly List<Seen> _wood = new List<Seen>(); Seen _head; MaterialPropertyBlock _block; readonly List<Object> _made = new List<Object>(); readonly List<GameObject> _stones = new List<GameObject>();
    Camera _cam; GrassLabController _walker; Light _sun; GameObject _trunk; Material _bark, _stone; bool _panel = true, _paused, _ring, _trunkOn; Hour _shown = (Hour)(-1); FireQuality _built;
    static readonly string[] kPasses = { "Fire fluid", "Fire march", "Fire composite", "Smoke" }; readonly UnityEngine.Profiling.Recorder[] _rec = new UnityEngine.Profiling.Recorder[4]; readonly float[] _ms = new float[4];

    float _toldWind = 3f, _toldFrom = 270f;
    void Breeze()
    {
        if (wind != _toldWind) breeze = Mathf.Clamp(wind, 0f, 14f); if (windFrom != _toldFrom) breezeFrom = Mathf.Repeat(windFrom, 360f);
        // slow swells, and gusts of a second or two
        float t = Time.time, g = Mathf.Min(1f, 2f * gusts), swell = FireNoise.At(t * 0.11f, 3.1f, 0f), gust = Mathf.Max(0f, FireNoise.At(t * 0.42f + 0.5f * FireNoise.At(t * 0.2f, 0f, 7f), 8.7f, 0f)), turn = FireNoise.At(t * 0.07f, 0f, 21f) + 0.4f * FireNoise.At(t * 0.31f, 0f, 33f);
        wind = _toldWind = breeze * Mathf.Max(0.15f, 1f + g * (0.40f * swell + 0.65f * gust - 0.10f)); windFrom = _toldFrom = Mathf.Repeat(breezeFrom + 26f * g * turn, 360f);
    }
    // m/s, world: the wind of this moment.
    public Vector3 Wind { get { float a = (windFrom + 180f) * Mathf.Deg2Rad; return new Vector3(Mathf.Sin(a), 0f, Mathf.Cos(a)) * wind; } }

    void OnEnable()
    {
        wind = _toldWind = breeze; windFrom = _toldFrom = breezeFrom;
        GrassLabController.PanelAt += OnPanel;
        for (int i = transform.childCount - 1; i >= 0; i--) Destroy(transform.GetChild(i).gameObject);      // after a script reload in Play
        _cam = Camera.main; if (_cam == null) { Debug.LogError("FlameLab: the scene has no main camera.", this); enabled = false; return; }
        _wood.Clear(); _stones.Clear(); _shown = (Hour)(-1); _built = quality; _ring = _trunkOn = false;
        Scenery(); Fires(); Post(); Physics.SyncTransforms();      // the camp looks for the ground in this same frame
        _cam.nearClipPlane = 0.05f; _cam.clearFlags = CameraClearFlags.SolidColor; _cam.GetUniversalAdditionalCameraData().renderPostProcessing = true;
        _walker = _cam.GetComponent<GrassLabController>(); if (_walker == null) _walker = _cam.gameObject.AddComponent<GrassLabController>();
        _walker.settings.walkSpeed = 2f; _walker.settings.runSpeed = 5f; _walker.settings.flySpeed = 2.5f; _walker.settings.flyFastSpeed = 8f;
        View(0);
    }
    void OnDisable()
    {
        GrassLabController.PanelAt -= OnPanel; FireWind.Lab = Vector3.zero;
        foreach (var o in _made) if (o != null) Destroy(o); _made.Clear();
    }

    // ---- what stands there -----------------------------------------------------------------------------------------------------

    Material Paint(Color c, float smooth = 0.1f)
    {
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = c }; m.SetFloat("_Smoothness", smooth); m.EnableKeyword("_EMISSION"); m.SetColor("_EmissionColor", Color.black); _made.Add(m); return m;
    }
    // Keeps its collider: things from the camp (Scripts/Items) lie on it and against it. The player goes by the height of the ground alone.
    GameObject Thing(PrimitiveType type, string name, Vector3 at, Quaternion turn, Vector3 scale, Material m)
    {
        var go = GameObject.CreatePrimitive(type); go.name = name; go.transform.SetParent(transform, false); go.transform.SetPositionAndRotation(at, turn); go.transform.localScale = scale; go.GetComponent<Renderer>().sharedMaterial = m; return go;
    }
    GameObject Stick(string name, Vector3 a, Vector3 b, float r, Material m) => Thing(PrimitiveType.Cylinder, name, 0.5f * (a + b), Quaternion.FromToRotation(Vector3.up, b - a), new Vector3(2f * r, 0.5f * Vector3.Distance(a, b) + 0.3f * r, 2f * r), m);

    // A piece of the camp's wood (Scripts/Items, Shaders/Items/WoodLook.hlsl): bark, char, glow in the cracks, ash. It only shows; nobody can pick it up.
    Seen Piece(string name, Vector3 a, Vector3 b, float r, uint seed)
    {
        float length = Vector3.Distance(a, b) + 0.6f * r; var it = Item.Wood(length, r, r, 0.14f, seed); ItemMeshes.Dress(it); if (it.ownsMesh) _made.Add(it.mesh);
        var go = new GameObject(name); go.transform.SetParent(transform, false); go.transform.SetPositionAndRotation(0.5f * (a + b), Quaternion.FromToRotation(Vector3.up, b - a));
        go.AddComponent<MeshFilter>().sharedMesh = it.mesh; var look = go.AddComponent<MeshRenderer>(); look.sharedMaterial = ItemWorld.Ensure().MaterialOf(it); var c = go.AddComponent<CapsuleCollider>(); c.direction = 1; c.radius = r; c.height = length;
        return new Seen { item = it, look = look };
    }
    void Show(Seen o, FireSite site)
    {
        _block ??= new MaterialPropertyBlock(); ItemBody.Fill(_block, o.item, 0f, 0f, o.item.state.heat > 300f ? site.Air(o.look.transform.position).wind : Vector3.zero); o.look.SetPropertyBlock(_block);
    }

    void Scenery()
    {
        _bark = Paint(new Color(0.23f, 0.17f, 0.12f)); _stone = Paint(new Color(0.36f, 0.35f, 0.33f));
        // solid all the way down, so that nothing thrown goes through the plane
        var land = Thing(PrimitiveType.Plane, "Ground", Vector3.zero, Quaternion.identity, Vector3.one * 6f, Paint(new Color(0.30f, 0.27f, 0.20f))); DestroyImmediate(land.GetComponent<Collider>()); var box = land.AddComponent<BoxCollider>(); box.center = new Vector3(0f, -0.5f, 0f); box.size = new Vector3(10f, 1f, 10f);
        Thing(PrimitiveType.Cube, "Wall", new Vector3(0f, 1.4f, 3f), Quaternion.identity, new Vector3(9f, 2.8f, 0.25f), Paint(new Color(0.46f, 0.43f, 0.40f)));
        _trunk = Stick("Trunk", new Vector3(0.62f, -0.1f, 0.10f), new Vector3(0.66f, 3.4f, 0.14f), 0.13f, _bark); _trunk.SetActive(false);
        var old = FindFirstObjectByType<Light>(); if (old != null && old.type == LightType.Directional) _sun = old;
        if (_sun == null) { var go = new GameObject("Sun"); go.transform.SetParent(transform, false); _sun = go.AddComponent<Light>(); _sun.type = LightType.Directional; }
        _sun.shadows = LightShadows.Soft; RenderSettings.sun = _sun; RenderSettings.fog = false; RenderSettings.ambientMode = AmbientMode.Flat;
    }

    FireSite Site(string name, Vector3 at)
    {
        var go = new GameObject(name); go.SetActive(false); go.transform.SetParent(transform, false); go.transform.position = at;
        var s = go.AddComponent<FireSite>(); s.fluidShader = fluid; s.marchShader = march; s.compositeShader = composite; s.quality = quality; s.lampShadows = true; return s;
    }
    int _id; float _lookAt;
    void Wood(FireSite s, Vector3 a, Vector3 b, float r)
    {
        a += s.transform.position; b += s.transform.position; int id = ++_id; var o = Piece("Log", a, b, r, (uint)id * 37u); var l = FireLog.Of(id, a, b, r);
        o.item.woodAtFirst = l.wood; o.site = s; o.id = id; s.Put(l); _wood.Add(o);
    }
    void Fires()
    {
        Campfire = Site("Campfire", Vector3.zero);
        Wood(Campfire, new Vector3(-.34f, .07f, -.10f), new Vector3(.30f, .06f, .12f), .055f); Wood(Campfire, new Vector3(-.10f, .07f, .33f), new Vector3(.12f, .06f, -.32f), .055f); Wood(Campfire, new Vector3(.27f, .06f, .26f), new Vector3(-.06f, .33f, -.03f), .045f);
        Wood(Campfire, new Vector3(-.29f, .06f, .22f), new Vector3(.04f, .36f, 0f), .045f); Wood(Campfire, new Vector3(.02f, .06f, -.36f), new Vector3(0f, .34f, .03f), .045f);
        Campfire.gameObject.SetActive(true); Campfire.Kindle(true);

        Torch = Site("Torch", new Vector3(3.2f, 1.75f, 0f)); Torch.onGround = false; Torch.box = new Vector3(1f, 1.8f, 1f);
        Torch.fluid.turbulenceFineness = 2f; Torch.fluid.burnRate = 1.6f; Torch.fluid.tear = 0f; Torch.look.detailFineness = 3f; Torch.fluid.gustSize = 0.9f;
        Torch.shapes.Add(new FireFluid3D.Shape { a = Vector3.zero, b = new Vector3(0f, .08f, 0f), radius = .045f, solid = true, burns = .8f, skin = .025f, patch = .07f, speed = .5f, upperSide = .2f });
        Show(Piece("Torch pole", new Vector3(3.2f, 0f, 0f), new Vector3(3.2f, 1.72f, 0f), 0.022f, 5u), Torch); _head = Piece("Torch head", new Vector3(3.2f, 1.72f, 0f), new Vector3(3.2f, 1.86f, 0f), 0.044f, 9u);
        _head.item.state.charred = 0.95f; _head.item.state.wood = 0.7f * _head.item.woodAtFirst; _head.item.state.heat = 640f;
        Torch.gameObject.SetActive(true);

        Log = Site("Burning log", new Vector3(-3.4f, 0f, 0f)); Log.box = new Vector3(2.4f, 2f, 1.2f);
        Wood(Log, new Vector3(-.75f, .13f, 0f), new Vector3(.75f, .13f, .05f), .12f);
        // embers and twigs under it, or one log alone would go out
        for (int i = 0; i < 4; i++) Wood(Log, new Vector3(-.5f + .33f * i, .025f, -.17f), new Vector3(-.4f + .33f * i, .025f, .2f), .025f);
        Log.gameObject.SetActive(true); Log.Kindle(true);
    }

    public void Ring(bool on)
    {
        foreach (var g in _stones) Destroy(g); _stones.Clear(); for (int i = 0; i < 13; i++) Campfire.TakeStone(1000 + i); _ring = on; if (!on) return;
        for (int i = 0; i < 13; i++)
        {
            float a = 2f * Mathf.PI * i / 13f, k = 1f + 0.15f * Mathf.Sin(i * 2.7f); var at = new Vector3(0.58f * Mathf.Cos(a), 0.10f, 0.58f * Mathf.Sin(a)); var half = new Vector3(0.13f, 0.14f * k, 0.12f); var turn = Quaternion.Euler(12f * Mathf.Sin(i * 5f), -a * Mathf.Rad2Deg, 9f * Mathf.Cos(i * 3f));
            _stones.Add(Thing(PrimitiveType.Sphere, "Stone", at, turn, 2f * half, _stone)); Campfire.PutStone(new FireStone { id = 1000 + i, centre = at, half = half, turn = turn });
        }
    }
    public void Trunk(bool on)
    {
        _trunkOn = on; _trunk.SetActive(on); if (on) Campfire.PutStone(new FireStone { id = 999, centre = new Vector3(0.64f, 1.65f, 0.12f), half = new Vector3(0.13f, 1.75f, 0.13f), turn = Quaternion.identity }); else Campfire.TakeStone(999);
    }

    void Post()
    {
        var go = new GameObject("Post"); go.transform.SetParent(transform, false); var v = go.AddComponent<Volume>(); v.isGlobal = true; v.priority = 10f;
        var p = ScriptableObject.CreateInstance<VolumeProfile>(); _made.Add(p); v.sharedProfile = p;
        p.Add<Tonemapping>(true).mode.value = TonemappingMode.ACES; var b = p.Add<Bloom>(true); b.threshold.value = 1f; b.intensity.value = 0.25f; b.scatter.value = 0.6f; b.clamp.value = 60f; p.Add<Vignette>(true).intensity.value = 0f;
        foreach (var c in p.components) _made.Add(c);
    }

    void Light()
    {
        if (_shown == hour) return; _shown = hour; bool day = hour == Hour.Day, dusk = hour == Hour.Dusk;
        _sun.transform.rotation = Quaternion.Euler(day ? 48f : dusk ? 14f : 40f, day ? -35f : 60f, 0f); _sun.intensity = day ? 1.4f : dusk ? 0.12f : 0.012f; _sun.color = day ? new Color(1f, 0.96f, 0.90f) : dusk ? new Color(1f, 0.72f, 0.5f) : new Color(0.65f, 0.78f, 1f);
        Color sky = day ? new Color(0.35f, 0.45f, 0.60f) : dusk ? new Color(0.06f, 0.07f, 0.11f) : new Color(0.004f, 0.006f, 0.011f);        // linear
        RenderSettings.ambientLight = sky.gamma; _cam.backgroundColor = sky.gamma;
    }

    // ---- every frame --------------------------------------------------------------------------------------------------------------

    public void View(int i)
    {
        (Vector3 at, float yaw, float pitch) = i switch { 1 => (new Vector3(3.2f, 1.6f, -1.7f), 0f, -10f), 2 => (new Vector3(-3.0f, 1.6f, -2.9f), -8f, 20f), 3 => (new Vector3(0f, 1.6f, -7f), 0f, 5f), 4 => (new Vector3(4f, 1.7f, -26f), 0f, -18f), _ => (new Vector3(0f, 1.6f, -2.7f), 0f, 19f) };
        _walker.Init(Ground, 28f); _walker.Teleport(at, yaw, pitch, false);
    }
    void Update()
    {
        for (int i = 0; i < 5; i++) if (Input.GetKeyDown(KeyCode.F1 + i)) View(i);
        if (Input.GetKeyDown(KeyCode.N)) hour = (Hour)(((int)hour + 1) % 3);
        if (Input.GetKeyDown(KeyCode.Tab)) _panel = !_panel;
        if (Input.GetKeyDown(KeyCode.P)) _paused = !_paused;
        if (Input.GetKeyDown(KeyCode.L)) Toggle();
        if (Input.GetKeyDown(KeyCode.T)) Trunk(!_trunkOn);
        if (Input.GetKeyDown(KeyCode.Y)) Ring(!_ring);
        if (_built != quality) { _built = quality; Each(s => { s.quality = quality; s.enabled = false; s.enabled = true; }); }
        bool one = Input.GetKeyDown(KeyCode.O); if (one) _paused = true;
        Light();
        if (!_paused) Breeze(); var w = Wind; FireWind.Lab = w;
        for (int i = 0; i < 3; i++)
        {
            var s = i == 0 ? Campfire : i == 1 ? Torch : Log;
            s.wind = w; s.rain = rain; s.Wood.endless = endless; s.relights = endless; s.paused = _paused; if (one) s.StepOnce(); s.cover = fuel; s.fluid.length = size; s.fluid.gustiness = gusts; s.fluid.heat = 1.5f * Mathf.Lerp(0.7f, 1.3f, 0.5f * heat); s.fluid.lift = 14f * Mathf.Lerp(0.6f, 1.4f, 0.5f * heat);
            s.look.hottest = Mathf.Lerp(1500f, 1900f, 0.5f * heat); s.look.brightness = 700f * brightness; s.look.detail = 0.32f * detail; s.look.detailMove = 0.03f * detail;
        }
        bool look = Time.time >= _lookAt; if (look) _lookAt = Time.time + 0.2f;      // as often as the camp looks at its wood
        foreach (var o in _wood)
        {
            if (!o.site.Get(o.id, 0, out var l)) continue; ref var now = ref o.item.state; now.wood = l.wood; now.water = l.water; now.heat = l.heat; now.charred = l.charred;
            // hottest where the flames are
            if (look && l.heats != Vector4.zero) { var back = Quaternion.Inverse(o.look.transform.rotation); o.item.Burnt(l.heats, l.chars, l.state == FireState.Flaming, back * l.hotSide, back * Vector3.up); if (o.item.skin != null) o.look.localBounds = ItemBody.Box(o.item); }
            Show(o, o.site);
        }
        // the torch burns a shape, no wood: its head is hot while the flame stands and cools when it is out
        ref var h = ref _head.item.state; h.heat = Mathf.Lerp(h.heat, Mathf.Lerp(FireWood.Air, 640f, Torch.ShapeFlame), 1f - Mathf.Exp(-Time.deltaTime / (Torch.ShapeFlame > 0.5f ? 2f : 9f))); Show(_head, Torch);
        for (int i = 0; i < 4; i++)
        {
            if (_rec[i] == null || !_rec[i].isValid) { if (Time.frameCount % 30 == i) { _rec[i] = UnityEngine.Profiling.Recorder.Get(kPasses[i]); if (_rec[i].isValid) _rec[i].enabled = true; } continue; }
            _ms[i] = Mathf.Lerp(_ms[i], _rec[i].gpuElapsedNanoseconds * 1e-6f, 0.05f);
        }
    }
    void Each(System.Action<FireSite> f) { f(Campfire); f(Torch); f(Log); }
    void Toggle()
    {
        bool any = Campfire.Wood.Burning || Torch.lit || Log.Wood.Burning; Each(s => { if (any) s.PutOut(); else s.Kindle(); });
    }

    // ---- panel -----------------------------------------------------------------------------------------------------------------------

    static readonly Rect kPanel = new Rect(10f, 10f, 400f, 494f);
    bool OnPanel(Vector2 p) => _panel && kPanel.Contains(p);
    void OnGUI()
    {
        if (!_panel || Campfire == null) return; GUI.Box(kPanel, GUIContent.none); long bytes = 0; Each(s => bytes += s.Fluid != null ? s.Fluid.Bytes : 0);
        GUI.Label(new Rect(18f, 14f, 384f, 74f), $"fire GPU  fluid {_ms[0]:F2}  march {_ms[1]:F2}  laid over {_ms[2]:F2}  smoke {_ms[3]:F2} ms     {bytes >> 20} MB     {1f / Mathf.Max(1e-4f, Time.smoothDeltaTime):F0} fps\n" +
            $"campfire {(Campfire.Wood.Burning ? "burns" : "out")}, wind now {wind:F1} m/s, it stands {FireWood.Holds(Campfire.Wood.Strength):F0}   torch {(Torch.ShapeFlame > 0.02f ? "burns" : Torch.Ember > 0f ? "blown out, still glows" : "out: L lights it")}\nF1 campfire  F2 torch  F3 log  F4 all  F5 smoke    N hour  L light / put out\nP pause  O one step  T trunk  Y stones  Tab panel  Esc frees the mouse");
        float y = 88f; Row(ref y, "size", ref size, 0.3f, 2f); Row(ref y, "fuel", ref fuel, 0.05f, 1f); Row(ref y, "wind, m/s", ref breeze, 0f, 14f); Row(ref y, "wind from, deg", ref breezeFrom, 0f, 360f); Row(ref y, "gusts", ref gusts, 0f, 1.5f);
        Row(ref y, "detail", ref detail, 0f, 2f); Row(ref y, "heat", ref heat, 0f, 2f); Row(ref y, "brightness", ref brightness, 0f, 2f); Row(ref y, "rain", ref rain, 0f, 1f); y += 6f;
        for (int i = 0; i < 3; i++) if (GUI.Button(new Rect(18f + i * 126f, y, 122f, 24f), (int)hour == i ? $"[{(Hour)i}]" : ((Hour)i).ToString())) hour = (Hour)i; y += 28f;
        for (int i = 0; i < 3; i++) if (GUI.Button(new Rect(18f + i * 126f, y, 122f, 24f), (int)quality == i ? $"[{(FireQuality)i}]" : ((FireQuality)i).ToString())) quality = (FireQuality)i; y += 28f;
        if (GUI.Button(new Rect(18f, y, 122f, 24f), "light / put out")) Toggle(); if (GUI.Button(new Rect(144f, y, 122f, 24f), _ring ? "[stones]" : "stones")) Ring(!_ring); if (GUI.Button(new Rect(270f, y, 122f, 24f), _trunkOn ? "[trunk]" : "trunk")) Trunk(!_trunkOn); y += 28f;
        endless = GUI.Toggle(new Rect(18f, y, 300f, 22f), endless, " the wood lasts for ever"); y += 24f;
        GUI.Label(new Rect(18f, y, 384f, 22f), "cost: each saves, none should show"); y += 20f;
        FireCost.Tiles = GUI.Toggle(new Rect(18f, y, 62f, 22f), FireCost.Tiles, " tiles"); FireCost.Leap = GUI.Toggle(new Rect(84f, y, 60f, 22f), FireCost.Leap, " leap"); FireCost.CalmBox = GUI.Toggle(new Rect(148f, y, 80f, 22f), FireCost.CalmBox, " calm box");
        FireCost.HalfRays = GUI.Toggle(new Rect(234f, y, 78f, 22f), FireCost.HalfRays, " half rays"); FireCost.TwoFrames = GUI.Toggle(new Rect(316f, y, 86f, 22f), FireCost.TwoFrames, " 2 frames");
    }
    static void Row(ref float y, string name, ref float v, float lo, float hi)
    {
        GUI.Label(new Rect(18f, y, 110f, 22f), name); v = GUI.HorizontalSlider(new Rect(130f, y + 6f, 210f, 18f), v, lo, hi); GUI.Label(new Rect(350f, y, 50f, 22f), v.ToString("0.##")); y += 26f;
    }
}
