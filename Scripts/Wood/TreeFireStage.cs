using System;
using System.Collections.Generic;
using UnityEngine;

// Fire on the trees of a WoodStage: steps a TreeFire, tells it where other fires burn, and shows it: flames along all that burns (TreeFlames), a few FireSites in the fluid where most burns, smoke, embers. The stage adds it by itself.
[DefaultExecutionOrder(49)]
public sealed class TreeFireStage : MonoBehaviour, IPlantState
{
    [Tooltip("0 soaked, 0.35 a green summer, 1 a long drought. For all trees here, until the plants tell it themselves.")] [Range(0f, 1f)] public float dryness = 0.35f;
    [Tooltip("Asked instead of the slider, if set.")] public Func<int, float> drynessOf;
    [Range(0f, 1f)] public float rain;
    [Tooltip("Flames in the fluid at once, at most; each costs what a campfire costs at low quality. What burns beyond has the cheap flames of TreeFlames.")] [Range(0, 6)] public int mostSites = 4;
    [Tooltip("m from the camera; farther trees only smoke and glow.")] public float flamesWithin = 70f;
    [Tooltip("Shaders/Wood/WoodFlames.shader; empty: found by name.")] public Shader flameShader;
    public bool panel = true;

    public TreeFire fire { get; private set; } public TreeStrikes strikes { get; private set; } public WoodStage stage { get; private set; }
    sealed class Site { public FireSite site; public Vector3 at, sum; public float kw, cold; }
    readonly List<Site> _sites = new List<Site>(); readonly List<(float kw, TreeFire.Burn b, FireWood.Part p, bool tuft)> _hot = new List<(float, TreeFire.Burn, FireWood.Part, bool)>(); float _next; Func<Vector3, float> _heat; float _ms; readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();
    readonly Dictionary<int, (float kw, Vector3 at, float wide, float wet, float burns)> _smoke = new Dictionary<int, (float, Vector3, float, float, float)>(); FlameLab _lab;
    readonly TreeFlames.Tongue[] _tongues = new TreeFlames.Tongue[TreeFlames.Most]; readonly HashSet<FireWood.Part> _fluid = new HashSet<FireWood.Part>(); int _tongueCount; GraphicsBuffer _tongueBuffer; Material _flames; MaterialPropertyBlock _flameBlock; static readonly int k_tongues = Shader.PropertyToID("_Tongues"), k_look = Shader.PropertyToID("_FlameLook");
    static readonly Comparison<(float kw, TreeFire.Burn b, FireWood.Part p, bool tuft)> s_mostFirst = (x, y) => y.kw.CompareTo(x.kw);

    public float Dryness(int tree) => drynessOf != null ? drynessOf(tree) : dryness;
    public PlantLife PlantLife(int tree) { float d = stage.world.Condition(tree).dead; return d > 0.7f ? global::PlantLife.Dead : d > 0.25f ? global::PlantLife.Dying : global::PlantLife.Alive; }
    public float Flammability(int tree) { var s = stage.Species(tree); return TreeFuel.Of(s != null ? s.name : null); }
    float Rain(Vector3 p) => Mathf.Max(Mathf.Max(rain, _lab != null ? _lab.rain : 0f), SkyWeather.RainAt(p));

    public void Begin(WoodStage s)
    {
        stage = s; fire = new TreeFire(s.world, this) { heat = p => FireHeat.At(p), rain = Rain, bath = Bath }; fire.OnEmber += Ember; strikes = new TreeStrikes(fire); Watch(true); _lab = FindFirstObjectByType<FlameLab>();
        if (_heat == null) { _heat = fire.HeatAt; FireHeat.Others.Add(_heat); }
    }
    // What burns without a FireSite: burning ground, explosions. Not the trees themselves.
    float Bath(Vector3 p) { float sum = 0f; var all = FireHeat.Others; for (int i = 0; i < all.Count; i++) if (all[i] != _heat) sum += all[i](p); return sum; }
    // The weather's lightning, only this way round: the sky knows nothing of trees.
    void Watch(bool on) { if (strikes == null) return; SkyStrike.Draws -= Draws; SkyWeather.Struck -= strikes.Hit; if (on) { SkyStrike.Draws += Draws; SkyWeather.Struck += strikes.Hit; } }
    Vector3? Draws(float id, Vector3 foot, Vector3 eye) => strikes.Draw(id, foot, eye, SkyStrike.Asked);

    // A bolt into this tree now. With a sky it is the sky's own, a moment later; a scene without one gets the bolt alone.
    SkyStrike _bolt; float _boltAge = 1e9f, _boltId; Vector3 _boltAt;
    public void Strike(int tree)
    {
        if (!strikes.Aim(tree, out Vector3 top)) return; var sky = SkySystem.Active; if (sky != null && sky.Running && sky.Has("SkyWeather") && sky.settings.weather.enabled) { SkyWeather.TriggerNearStrike(); return; }
        _bolt ??= new SkyStrike(Shader.Find("MarchingCubes/SkyStrike")); _boltAt = top; _boltAge = -0.14f; Vector3 eye = Camera.main != null ? Camera.main.transform.position : stage.world.viewer; _boltId = Time.frameCount % 997; strikes.Draw(_boltId, top, eye); _bolt.Begin(_boltId, top, top.y + 900f, (top - eye).magnitude, true);
    }
    void Bolt(float dt)
    {
        if (_boltAge > 6f) return; float was = _boltAge; _boltAge += dt; var cam = Camera.main; var l = SkyLightning.At(_boltAge, dt, 0.045f, false, 0.55f, _boltId, true); if (cam != null) _bolt.Tick(_boltAge, l, 2f /* against a blue sky */, Rain(_boltAt), cam.transform.position); if (was < 0f && _boltAge >= 0f) strikes.Hit(_boltAt, 1f); Lit(l.land);
    }

    // Without a sky nothing else lights the land from it: a lamp above the crown, as bright as the light of its strokes on the land (Shape.land), four tenths of a second.
    Light _lamp;
    void Lit(float power)
    {
        if (_lamp == null) { if (power < 0.01f) return; var go = new GameObject("Bolt light") { hideFlags = HideFlags.DontSave }; go.transform.SetParent(transform, false); _lamp = go.AddComponent<Light>(); _lamp.type = LightType.Point; _lamp.shadows = LightShadows.None; _lamp.range = 60f; _lamp.color = new Color(0.78f, 0.87f, 1f); }
        _lamp.transform.position = _boltAt + Vector3.up * 4f; _lamp.intensity = 450f * Mathf.Min(1f, power); _lamp.enabled = power > 0.01f;
    }

    void OnEnable() { Watch(true); if (fire != null && _heat == null) { _heat = fire.HeatAt; FireHeat.Others.Add(_heat); } }
    void OnDisable() { Watch(false); _bolt?.Dispose(); _bolt = null; _boltAge = 1e9f; if (_lamp != null) Destroy(_lamp.gameObject); _lamp = null; _tongueBuffer?.Release(); _tongueBuffer = null; if (_flames != null) Destroy(_flames); _flames = null; _tongueCount = 0; if (_heat != null) FireHeat.Others.Remove(_heat); _heat = null; foreach (var s in _sites) if (s.site != null) Destroy(s.site.gameObject); _sites.Clear(); _smoke.Clear(); }

    void Ember(Vector3 from, Vector3 to) { FireSparks.Burst(from, 0.3f, 3); var s = FireSite.Near(to, 0.6f); if (s != null && !s.Burns) s.Ignite(to, 400f, 0.5f); }

    void Update()
    {
        if (fire == null || !(Time.deltaTime > 0f)) return; float dt = Mathf.Min(Time.deltaTime, 0.05f);
        fire.hearths.Clear(); foreach (var s in FireSite.All) if (s.Power > 1f) fire.hearths.Add(s.Heart);
        Bolt(dt); _watch.Restart(); fire.Step(dt); _next -= dt; if (_next <= 0f) { _next = 0.1f; Show(); Light(); } Flames();
        foreach (var s in _smoke.Values) { if (s.kw > 0.5f) FireSmoke.Feed(s.at, s.kw, s.wide, SmokeKind.Dark, dt); if (s.wet > 0.5f) { if (TreeFire.Smokes(s.burns, s.wet)) FireSmoke.Feed(s.at, s.wet, s.wide, SmokeKind.Wet, dt); else Vapour(s.at, s.wet, s.wide); } }
        _watch.Stop(); _ms = Mathf.Lerp(_ms, (float)_watch.Elapsed.TotalMilliseconds, 0.05f);      // all of it
    }

    // Steam goes up quicker than smoke and hides less, for it dries away. No heart given: not a fire.
    static void Vapour(Vector3 at, float kw, float wide)
    {
        Vector3 kind = Vector3.up; at.y += Mathf.Max(0f, wide - SmokeColumn.Widest(kw)) + 0.05f * Mathf.Pow(kw, 0.4f); FireSmoke.Feed(at, 2f * kw, wide, kind, 0.4f * FireSmoke.CoversOf(kw, kind), FireWind.Lab, 0.5f, at.y - 3f, Vector3.zero, at);
    }

    // The tongues along the limbs. Where they stand is worked out in Show, and every other frame while a burning tree moves.
    void Flames()
    {
        if (fire.burns.Count == 0) { _tongueCount = 0; return; } bool moves = false; if ((Time.frameCount & 1) == 0) foreach (var b in fire.burns) if (b.kw > 1f && stage.world.Tree(b.tree) is WoodTree t && t.awake > 0) { moves = true; break; }
        if (moves || _next == 0.1f) { var cam = Camera.main; _tongueCount = TreeFlames.Fill(fire, cam != null ? cam.transform.position : stage.world.viewer, flamesWithin, _fluid, _tongues); if (_tongueCount > 0) { _tongueBuffer ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, TreeFlames.Most, TreeFlames.Stride); _tongueBuffer.SetData(_tongues, 0, 0, _tongueCount); } }
        if (_tongueCount == 0) return;
        if (_flames == null) { if (flameShader == null) flameShader = Shader.Find("Wood/Flames"); if (flameShader == null) return; _flames = new Material(flameShader) { hideFlags = HideFlags.HideAndDontSave }; _flameBlock = new MaterialPropertyBlock(); }
        FireEye.Look(); _flameBlock.SetBuffer(k_tongues, _tongueBuffer); _flameBlock.SetVector(k_look, new Vector4(1f / FireEye.Exposure, Time.time % 600f, 0f, 0f));
        Vector3 mid = _tongues[0].at; Graphics.RenderPrimitives(new RenderParams(_flames) { matProps = _flameBlock, worldBounds = new Bounds(mid, Vector3.one * (4f * flamesWithin)), shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off, receiveShadows = false, layer = gameObject.layer }, MeshTopology.Triangles, 6, _tongueCount);
    }

    // A heap of cold wood under a burning branch.
    void Light() { if (fire.burns.Count > 0) foreach (var s in FireSite.All) if (s.Power < 1f && s.Wood.parts.Count > 0) { Vector3 at = s.Wood.parts[0].log.a; float w = fire.HeatAt(at); if (w > 8000f) s.Ignite(at, 0.002f * w, 0.5f); } }

    // Ten times a second: which flames get a fluid. The sites follow what burns, like the middles of heaps.
    void Show()
    {
        _hot.Clear(); _smoke.Clear(); _fluid.Clear(); var cam = Camera.main; Vector3 eye = cam != null ? cam.transform.position : stage.world.viewer;
        foreach (var b in fire.burns)
        {
            if (!b.hot) continue; Vector3 at = Vector3.zero, lo = Vector3.one * 1e9f, hi = -lo; float sum = 0f, wet = 0f;
            foreach (var p in b.all.parts)
            {
                bool tuft = p.log.part == 1; float kw = TreeFire.Power(p, tuft); Vector3 m = 0.5f * (p.log.a + p.log.b); if (kw > 1f && (m - eye).magnitude < flamesWithin) _hot.Add((kw, b, p, tuft)); else if (kw > 0f) sum += kw;
                if (TreeFire.Steam(b, p.log.id - 1 + (tuft ? b.wood.Length : 0), p) is var w && w > 0f) { wet += w; kw += w; } if (kw > 0f) { at += kw * m; lo = Vector3.Min(lo, m); hi = Vector3.Max(hi, m); }
            }
            float all = b.kw + wet; if (all > 0.5f) _smoke[b.tree] = (sum, at / all, Mathf.Clamp(0.35f * (hi - lo).magnitude, 0.2f, 3f), wet, b.kw);
        }
        _hot.Sort(s_mostFirst); foreach (var s in _sites) { s.kw = 0f; s.sum = Vector3.zero; s.site.flames.Clear(); }
        foreach (var h in _hot)
        {
            Vector3 m = 0.5f * (h.p.log.a + h.p.log.b); Site best = null; float near = 2.6f; foreach (var s in _sites) { float d = (s.at - m).magnitude; if (d < near && s.site.flames.Count < 24) { near = d; best = s; } }
            if (best == null && _sites.Count < mostSites)
            {
                best = new Site { site = FireSite.Create(m), at = m }; _sites.Add(best); var f = best.site; f.name = "Tree fire"; f.quality = FireQuality.Low; f.onGround = false; f.box = new Vector3(1.4f, 2.6f, 1.4f); f.rate = 20; f.tooFar = flamesWithin + 10f; f.transform.SetParent(transform, true);
                if (_lab != null) { f.fluidShader = _lab.fluid; f.marchShader = _lab.march; f.compositeShader = _lab.composite; }
            }
            if (best == null) { if (_smoke.TryGetValue(h.b.tree, out var sm)) { sm.kw += h.kw; _smoke[h.b.tree] = sm; } continue; }
            float r = h.tuft ? Mathf.Min(h.p.log.Radius, 0.3f) : h.p.log.Radius; best.site.flames.Add(new FireFlame { a = h.p.log.a, b = h.p.log.b, radius = r, flame = h.p.flame }); best.kw += h.kw; best.sum += h.kw * m; if (best.site.Fluid != null) _fluid.Add(h.p);
        }
        for (int i = _sites.Count - 1; i >= 0; i--)
        {
            var s = _sites[i]; if (s.site == null) { _sites.RemoveAt(i); continue; } if (s.kw < 0.5f) { s.cold += 0.1f; if (s.cold > 4f) { Destroy(s.site.gameObject); _sites.RemoveAt(i); } } else { s.cold = 0f; s.at = Vector3.Lerp(s.at, s.sum / s.kw, 0.25f); }
            if ((s.site.transform.position - s.at).sqrMagnitude > 1f) s.site.transform.position = s.at; s.site.above = Mathf.Max(0.2f, s.site.transform.position.y - stage.world.ground(s.at.x, s.at.z)); s.site.rain = rain;
            s.site.wind = WindField.Instance == null ? stage.wind(s.at) : Vector3.zero; s.site.Changed();
        }
    }

    void OnGUI()
    {
        if (!panel || fire == null) return; float w = 236f, x = Screen.width - w - 12f, y = Screen.height - 158f; GUI.Box(new Rect(x, y, w, 146f), "Trees and fire"); x += 10f; w -= 20f; y += 24f;
        GUI.Label(new Rect(x, y, w, 20f), $"Dryness {dryness:f2}  {(dryness < 0.15f ? "soaked" : dryness < 0.5f ? "green summer" : dryness < 0.75f ? "dry" : "drought")}"); y += 20f; dryness = GUI.HorizontalSlider(new Rect(x, y, w, 16f), dryness, 0f, 1f); y += 20f;
        int near = Nearest(); GUI.enabled = near >= 0; if (GUI.Button(new Rect(x, y, 104f, 22f), "Light nearest")) fire.Force(near); if (GUI.Button(new Rect(x + 112f, y, 104f, 22f), "Lightning")) Strike(near); GUI.enabled = true; y += 26f;
        if (GUI.Button(new Rect(x, y, 104f, 22f), "All out")) fire.PutOut(); panel = !GUI.Button(new Rect(x + 112f, y, 104f, 22f), "Hide this"); y += 26f; float kw = 0f; int lit = 0; foreach (var b in fire.burns) { kw += b.kw; if (b.kw > 1f) lit++; } GUI.Label(new Rect(x, y, w, 20f), $"{lit} burning, {kw / 1000f:f1} MW, {_ms:f2} ms");
    }
    int Nearest() { int best = -1; float near = 1e9f; for (int i = 0; i < stage.world.Count; i++) { if (!stage.world.Exists(i)) continue; stage.world.Place(i, out var f, out _, out _); float d = (f - stage.world.viewer).sqrMagnitude; if (d < near) { near = d; best = i; } } return best; }
}
