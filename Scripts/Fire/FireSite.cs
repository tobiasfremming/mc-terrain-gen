using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

public enum FireQuality { Low, Medium, High }

// Ways to save, for all fires; each can be switched off alone to time it.
public static class FireCost
{
    public static bool Tiles = true;        // gas is computed only where there is some
    public static bool Leap = false;        // the march leaps over tiles without gas; off until it is timed on the card (no gain on the software device)
    public static bool CalmBox = true;      // a narrower box in calm air
    public static bool HalfRays = true;     // never more than one ray for 2 x 2 pixels
    public static bool TwoFrames = true;    // the two halves of a step fall in different pictures
}

// Something that burns with a flame of its own, world space (a branch): FireSite.flames.
[Serializable] public struct FireFlame { public Vector3 a, b; public float radius, flame; }

// One fire of a scene: a heap of wood and stones that may change while it burns (Put, Move, Take, PutStone), or fixed burning shapes (a torch). It owns the
// fluid in a box round the flames, steps it as often as its distance deserves, and has lamps that follow the flames. FireRenderer draws it. See FIRE.md.
[DefaultExecutionOrder(50)]
public sealed class FireSite : MonoBehaviour
{
    [Tooltip("Shaders/Fire/FireFluid3D.compute and FireMarch.compute, FireComposite.shader. Empty: found in the Editor, or taken from another fire.")]
    public ComputeShader fluidShader, marchShader; public Shader compositeShader;
    public FireQuality quality = FireQuality.Medium;
    public FireFluid3D.Settings fluid = new FireFluid3D.Settings();
    public FireLook look = new FireLook();
    [System.NonSerialized] public Vector3 lampOff;       // m: the lamp stands so far aside, off a wall that burns
    // Walls beside 'flames', in the world: the fluid goes round them. Changed() after a change.
    [System.NonSerialized] public readonly List<FireFluid3D.Shape> walls = new List<FireFluid3D.Shape>();
    // s in which a flame that begins flares up: at first the gas burns faster, or for the first half second one would see dark gas that does not burn yet. 0: slowly, as wood does.
    [System.NonSerialized] public float flare;
    [Tooltip("Burning shapes of its own besides the wood, in this object's space: a torch.")]
    public List<FireFluid3D.Shape> shapes = new List<FireFluid3D.Shape>();
    [Tooltip("Burning things in world space that others look after (the branches of a tree); call Changed() after a change. They only burn here: they give no heat to HeatAt or FireHeat. The strongest 48 are drawn.")]
    public List<FireFlame> flames = new List<FireFlame>();
    [Tooltip("Feeds a column of smoke, and sparks.")]
    public bool smokes = true;
    [Tooltip("The shapes burn.")]
    public bool lit = true;
    [Tooltip("m/s of wind the shapes' flame stands.")]
    public float holds = 7f;
    [Tooltip("Blown out, the shapes catch again whenever the wind lets them, however long it blew. Off: only for ten seconds. PutOut ends it either way.")]
    public bool relights;
    [Tooltip("The box stands on the ground at this object's height. Off: in the open air (a torch).")]
    public bool onGround = true;
    [Tooltip("In the open air: m above the ground (the wind is weaker low down).")]
    public float above = 1.7f;
    [Tooltip("Smallest box, m. It grows with the heap.")]
    public Vector3 box = new Vector3(1.6f, 3.2f, 1.6f);
    [Tooltip("Its width in calm air, m.")]
    public float calmWidth = 1.28f;
    [Tooltip("Share of the wood's skin that burns when it is well alight.")]
    [Range(0f, 1f)] public float cover = 0.5f;
    [Tooltip("Added to the scene's wind, m/s.")]
    public Vector3 wind;
    [Tooltip("Used when there is no sky.")]
    [Range(0f, 1f)] public float rain, wet;

    [Header("Lamp")]
    public bool lamp = true, lampShadows = false;
    [Min(0f)] public float lampStrength = 1f; [Min(0.5f)] public float lampRange = 16f;

    [Header("How often the fluid steps")]
    [Tooltip("Steps a second when near; from Middle metres on two thirds of it, from Far on half. The picture carries the gas on in between; 60 is smoother and costs twice as much.")]
    [Range(15, 120)] public int rate = 30;
    public float middle = 9f, far = 22f, tooFar = 70f;
    [Tooltip("For looking at one step.")]
    public bool paused;

    public FireFluid3D Fluid => _fluid;
    public float Age { get; private set; }                   // s since its fluid began
    internal float Shown => flare > 0f ? Mathf.SmoothStep(0f, 1f, 2.5f * Age / flare) : 1f;      // how much the gas and smoke in the box hide
    public FireWood Wood => _wood;
    public float Late => paused ? 0f : _late;               // s since the last step: the picture carries the gas on by that
    public float Light { get; private set; }                 // red light the flame sends out as it is shown, W/sr, eased: a good campfire in calm air about 0.35
    public float WindOutside { get; private set; }
    public float ShapeFlame => _shapeFlame;
    public bool Visible { get; internal set; }
    public static readonly List<FireSite> All = new List<FireSite>();

    readonly FireWood _wood = new FireWood();
    readonly List<FireStone> _stones = new List<FireStone>();
    FireFluid3D _fluid; CommandBuffer _cmd; Light _lamp, _top; Vector3 _sent; float _away; Action<AsyncGPUReadbackRequest> _onMeasure; bool _asked; int _askedOf;
    readonly float[] _reach = new float[FireFluid3D.MaxEmitters]; float _shelter = 1f, _meanReach;
    // Measured in the shader: the wind among the logs of a bare campfire, as a share of the wind in the open and of the fluid's own wind at that height.
    const float kAtWood = 0.195f, kAtFire = 0.5f;
    float _late, _tick, _cold, _shapeFlame, _shapeWind; bool _dirty = true, _again; Vector3 _lampAt; Vector3 _anchor; int _steps; Vector3 _speed, _was, _sweepFrom; bool _placed, _swept;

    // ---- the heap (Scripts/Items puts it together) ------------------------------------------------------------------------

    public static FireSite Near(Vector3 point, float within)
    {
        FireSite best = null; float d = within;
        foreach (var s in All) { float e = s.DistanceTo(point); if (e <= d) { d = e; best = s; } }
        return best;
    }
    float DistanceTo(Vector3 p)
    {
        float d = Vector3.Distance(p, transform.position);
        foreach (var q in _wood.parts) d = Mathf.Min(d, FireWood.Distance(p, q.log.a, q.log.b) - q.log.Radius);
        return d;
    }
    public static FireSite Create(Vector3 point)
    {
        var go = new GameObject("Fire"); go.transform.position = point; return go.AddComponent<FireSite>();
    }

    public bool Put(in FireLog log)
    {
        if (log.id <= 0) return false;
        var p = _wood.Find(log.id, log.part); float flame = 0f, whole = 0f; FireLog was = default; if (p == null) _wood.parts.Add(p = new FireWood.Part()); else { flame = p.flame; whole = p.wood0; was = p.log; }
        p.log = log; if (log.heats == Vector4.zero && was.heats != Vector4.zero) { p.log.heats = was.heats; p.log.chars = was.chars; p.log.lefts = was.lefts; p.log.hotSide = was.hotSide; } p.flame = Mathf.Max(flame, log.heat > 420f && log.water < 0.3f ? 0.3f : 0f); p.wood0 = Mathf.Max(whole, log.wood); p.Size(); _dirty = true; return true;
    }
    public bool Move(int id, int part, Vector3 a, Vector3 b) { var p = _wood.Find(id, part); if (p == null) return false; if (p.flame > 0.05f && (p.log.a - a).sqrMagnitude + (p.log.b - b).sqrMagnitude > 0.0015f) Spray(16); p.log.a = a; p.log.b = b; _dirty = true; return true; }
    public bool Take(int id, int part, out FireLog state) { var p = _wood.Find(id, part); state = p != null ? p.log : default; if (p == null) return false; _wood.parts.Remove(p); _dirty = true; return true; }
    public bool Get(int id, int part, out FireLog state) { var p = _wood.Find(id, part); state = p != null ? p.log : default; return p != null; }
    public void PutStone(in FireStone s) { TakeStone(s.id); _stones.Add(s); _dirty = true; }
    public void TakeStone(int id) { for (int i = _stones.Count - 1; i >= 0; i--) if (_stones[i].id == id) { _stones.RemoveAt(i); _dirty = true; } }
    // After changing 'flames', or 'shapes' while the fire stands still.
    public void Changed() { _dirty = true; if (flames.Count > 0) _again = true; }
    public bool Burns { get { if (_wood.Burning || _shapeFlame > 0.01f && shapes.Count > 0) return true; for (int i = 0; i < flames.Count; i++) if (flames[i].flame > 0.01f) return true; return false; } }
    // kW of the wood and the shapes (not of 'flames'), and where they burn.
    public float Power { get; private set; } public Vector3 Heart { get; private set; } public Vector3 WindAtFire { get; private set; }
    public Vector3 Smokes { get; private set; } = new Vector3(1f, 0f, 0f);       // what its smoke is made of: dry, wet, dark
    // W/m^2 that the flames and embers here give a small thing at this point; right in or over a full flame about 55000.
    public float HeatAt(Vector3 point)
    {
        float sum = _wood.HeatAt(point); if (_shapeFlame > 0.01f) foreach (var q in shapes) if (q.burns > 0f) sum += FireWood.HeatOf(point, transform.TransformPoint(q.a), transform.TransformPoint(q.b), q.radius, _shapeFlame);
        return Mathf.Min(sum, 55e3f);
    }
    public float Ignite(Vector3 point, float joules, float radius) => _wood.Ignite(point, joules, radius);
    public void Blow(Vector3 mouth, Vector3 dir, float strength01, float dt) => _wood.Blow(mouth, dir.normalized, Mathf.Clamp01(strength01), dt);
    public FireAir Air(Vector3 point)
    {
        Vector3 w = WindNow(); float k = Mathf.Lerp(_wood.Burning ? _shelter : Shelter(point, w), 1f, Mathf.Clamp01((DistanceTo(point) - 0.8f) / 0.5f)) * FireShelter.At(_outer, point.y - GroundY);
        return new FireAir { wind = w * k, rain = Rain, wet = Mathf.Max(wet, SkyWeather.Wetness) };
    }
    // For labs: lights it at one place, the finest stuff or else the lowest piece in the middle, and lets it spread from there; or puts it all out.
    // all: well alight everywhere, as if lit some minutes ago.
    public void Kindle(bool all = false)
    {
        if (all) { foreach (var p in _wood.parts) { p.log.heats = Vector4.zero; p.log.heat = 700f; p.log.water = Mathf.Min(p.log.water, 0.05f); p.log.charred = Mathf.Max(p.log.charred, 0.9f); p.log.wood = Mathf.Min(p.log.wood, 0.88f * p.wood0); p.flame = 1f; } lit = true; _shapeFlame = 1f; _again = _dirty = true; return; }
        Vector3 mid = Vector3.zero; foreach (var p in _wood.parts) mid += 0.5f * (p.log.a + p.log.b) / _wood.parts.Count; FireWood.Part best = null; float most = float.MinValue;
        foreach (var p in _wood.parts) { if (p.log.wood <= 0.03f * p.wood0) continue; Vector3 to = 0.5f * (p.log.a + p.log.b) - mid; float s = 0.3f * Mathf.Log(Mathf.Max(p.log.fineness, 1f)) - 3f * to.y - new Vector2(to.x, to.z).magnitude; if (s > most) { most = s; best = p; } }
        if (best != null) { best.log.heats = Vector4.zero; best.log.heat = 650f; best.log.water = Mathf.Min(best.log.water, 0.05f); best.log.charred = Mathf.Max(best.log.charred, 0.3f); best.flame = 1f; } lit = true; _shapeFlame = 1f; _again = _dirty = true;
    }
    public void PutOut() { foreach (var p in _wood.parts) { p.log.heat = FireWood.Air; p.log.heats = FireWood.Air * Vector4.one; p.flame = 0f; } lit = false; _shapeFlame = 0f; _dirty = true; _ember = 0f; }

    float Rain => Mathf.Max(rain, SkyWeather.RainAt(transform.position));
    Vector3 WindNow() { var f = WindField.Instance; Vector2 g = f != null ? f.GlobalVector : Vector2.zero; return new Vector3(g.x, 0f, g.y) * fluid.sceneWind + wind; }

    // Before there is a fluid to ask: stones that stand upwind.
    float Shelter(Vector3 at, Vector3 w)
    {
        float speed = w.magnitude; if (speed < 0.1f) return 1f;
        float open = 1f; Vector3 back = -w / speed, side = new Vector3(-back.z, 0f, back.x);
        foreach (var s in _stones)
        {
            Vector3 to = s.centre - at; to.y = 0f; float ahead = Vector3.Dot(to, back), r = Mathf.Max(s.half.x, s.half.z), high = s.half.y; if (ahead < 0f || ahead > kNearStones || ahead > 8f * high + r) continue;
            open *= 1f - 0.75f * Mathf.Clamp01(1.3f - Mathf.Abs(Vector3.Dot(to, side)) / Mathf.Max(0.02f, r)) * Mathf.Clamp01(high / 0.12f) * Mathf.Clamp01(1.2f - ahead / (8f * high + r));
        }
        return Mathf.Max(0.15f, open);
    }

    const float kNearStones = 0.8f;     // m: stones nearer than this are in the box; what stands further off is found by its colliders
    Vector4 _outer = Vector4.one; float _look = -10f;
    void LookUpwind(float dt)
    {
        _look -= dt; if (_look > 0f) return; bool first = _look < -5f; _look = 0.4f + 0.05f * (All.IndexOf(this) % 4);
        Vector3 w = WindNow(), at = transform.position; at.y = GroundY; float edge = _fluid != null ? 0.5f * Mathf.Min(_fluid.size.x, _fluid.size.z) : kNearStones;
        _outer = Vector4.Lerp(_outer, FireShelter.Upwind(at, w, edge), first ? 1f : 0.35f);
    }

    // ---- life ---------------------------------------------------------------------------------------------------------------

    void OnEnable()
    {
        All.Add(this); _onMeasure ??= OnMeasure; _shapeFlame = lit ? 1f : 0f; _dirty = true; _placed = false; _speed = Vector3.zero; _look = -10f; FindShaders(); FireRenderer.Attach();
    }
    void OnDisable()
    {
        All.Remove(this); Drop(); _cmd?.Release(); _cmd = null; _riseCmd?.Release(); _riseCmd = null;
        if (_lamp != null) CoreUtils.Destroy(_lamp.gameObject); if (_top != null) CoreUtils.Destroy(_top.gameObject); _lamp = _top = null;
        if (All.Count == 0 && !FireSmoke.Any && !FireBlast.Any && !FireGround.Any) FireRenderer.Detach();
    }
    void Drop() { DropRise(); _fluid?.Dispose(); _fluid = null; _half = false; _seen = Vector3.zero; _late = 0f; _leaveCovers = -1f; _steps++; }

    void FindShaders()
    {
        if (fluidShader == null || marchShader == null || compositeShader == null)
            foreach (var o in All) if (o != this) { if (fluidShader == null) fluidShader = o.fluidShader; if (marchShader == null) marchShader = o.marchShader; if (compositeShader == null) compositeShader = o.compositeShader; }
#if UNITY_EDITOR
        const string dir = "Assets/TerrainGen/Shaders/Fire/";
        if (fluidShader == null) fluidShader = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(dir + "FireFluid3D.compute");
        if (marchShader == null) marchShader = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(dir + "FireMarch.compute");
        if (compositeShader == null) compositeShader = UnityEditor.AssetDatabase.LoadAssetAtPath<Shader>(dir + "FireComposite.shader");
#endif
    }

    // Next frame's step count for looking at single steps.
    public void StepOnce() => _single = true;
    bool _single;

    void LateUpdate()
    {
        float dt = Mathf.Min(Time.deltaTime, 0.1f);
        Vector3 here = transform.position; _speed = _placed && dt > 1e-4f ? Vector3.Lerp(_speed, Vector3.ClampMagnitude((here - _was) / dt, 20f), 1f - Mathf.Exp(-dt / 0.05f)) : Vector3.zero; _was = here; _placed = true;
        if (_wood.Burning || _shapeFlame > 0.01f || _ember > 0f || _wood.parts.Count > 0) LookUpwind(dt);
        if (!paused || _single) Burn(paused ? 1f / 60f : dt);
        bool burns = Burns; if (!paused) Smoke(dt);
        _cold = burns || _fumes > 0.02f ? 0f : _cold + dt;
        // the last flames and smoke still rise a while after it went out
        if (!burns && _cold > 6f || !FireFluid3D.Ready(fluidShader)) { if (_fluid != null) Drop(); WindOutside = (WindNow() * FireWind.Rise(Heart.y - GroundY)).magnitude; Lamp(dt); return; }
        var cam = Camera.main; float away = cam != null ? Vector3.Distance(cam.transform.position, transform.position) : 0f; _away = away;
        if (_fluid == null) WindOutside = (WindNow() * FireWind.Rise(Heart.y - GroundY)).magnitude;
        FarFlame = 0f; if (away > tooFar) { if (_fluid != null) Drop(); FarFlame = Mathf.Clamp01(Power / 30f); Lamp(dt); return; }
        if (_fluid != null && _fluid.Lost) Drop();
        Calm(dt); if (_fluid == null || _built != _calm || _again && !Fits()) Build();
        _again = false; Follow(); Age += dt; _push = Vector3.Lerp(_push, Vector3.ClampMagnitude(FireWind.Blast(Heart), 9f), 1f - Mathf.Exp(-dt / 0.05f));
        if (_dirty || _moving) Shapes();

        // steps
        float step = 1f / Mathf.Max(10f, rate * (away > far ? 0.5f : away > middle ? 2f / 3f : 1f) * (Visible ? 1f : 0.5f));
        int n = 0;
        if (paused) { if (_single) n = 1; _late = 0f; }
        else _late = Mathf.Min(_late + dt, 2f * step);       // a slow picture: the fire slows too
        // Spread out, the air half of a step runs half a step early, so two halves seldom fall in one picture and the gas is never later than otherwise.
        bool begun = false, gas = false; const float eps = 1e-4f;
        for (int i = 0; i < 4; i++)
        {
            bool air = !_half; if (air ? !(n > 0 || _late >= (FireCost.TwoFrames ? 0.5f : 1f) * step - eps) : !(paused || _late >= _halfStep - eps)) break;
            if (paused && !_half && n-- <= 0) break;
            if (!begun) { begun = true; _cmd ??= new CommandBuffer { name = "Fire fluid" }; _cmd.Clear(); _cmd.BeginSample("Fire fluid"); _fluid.wind = wind; _fluid.push = _push; _fluid.moving = _speed; _fluid.shelter = _outer; _fluid.ground = GroundY; _fluid.stress = _stress; _fluid.smokes = _amount; _fluid.quick = !onGround && _wood.Burning ? 1.5f * (1f + 0.35f * Mathf.Min(WindAtFire.magnitude, 10f)) : 1f; if (Age < flare) _fluid.quick *= Mathf.Lerp(4f, 1f, Age / flare); _fluid.tiles = FireCost.Tiles; }
            if (air) { _halfStep = step; _fluid.StepAir(_cmd, step); _half = true; }
            else { _fluid.StepGas(_cmd, _halfStep); _half = false; gas = true; _sweepFrom = here; if (_swept) _dirty = true; _late = paused ? 0f : Mathf.Max(0f, _late - _halfStep); }
        }
        _single = false; Visible = false;       // the renderer says so again
        if (begun)
        {
            bool ask = gas && !_asked && SystemInfo.supportsAsyncGPUReadback; if (ask) _fluid.Measure(_cmd, look);
            _cmd.EndSample("Fire fluid"); Graphics.ExecuteCommandBuffer(_cmd);
            if (ask) { _asked = true; _askedOf = _steps; AsyncGPUReadback.Request(_fluid.Measured, _onMeasure); }
        }
        if (!paused || _single) Rises(dt);
        Lamp(dt);
    }

    // ---- smoke that has left the box, and sparks ------------------------------------------------------------------------------------

    public float FarFlame { get; private set; }         // 0..1: too far off for a fluid, FireSmokeDraw shows a small flame
    Vector3 _leaves; float _leaveWide, _leaveUp, _leaveCovers = -1f, _spark, _steady, _flare = 1f; Vector3 _glow;       // steady: the light over the last seconds; flare: how far it is from that just now, shown larger on smoke, which else hardly flickers
   
    // As it is shown: a big fire's smoke is dark whatever burns.
    internal Vector3 SmokeLook { get { float s = SmokeColumn.Sooty(Power) * Smokes.x; return new Vector3(Smokes.x - s, Smokes.y, Smokes.z + s); } }
    internal Vector3 Glow => _flare * _glow; internal Vector3 LampAt => _lampAt;          // light of both lamps (candela), and where
    void Smoke(float dt)
    {
        // what burns, where, and what of
        float strength = _wood.Strength, all = 0f, wet = 0f, dull = 0f, half = 0f, lit = 0f, more = 0f; Vector3 heart = Vector3.zero, own = wind;
        foreach (var p in _wood.parts)
        {
            // wood that is hot but has no flame smokes thick and white
            ref var l = ref p.log; float k = p.flame * p.area, s = FireWood.Fumes(p) * p.area, w = k + s;
            all += w; heart += w * 0.5f * (l.a + l.b); wet += k * Mathf.Clamp01((l.water - 0.18f) / 0.3f) + s; dull += s; lit += k; half += k * Mathf.Clamp01((640f - l.heat) / 260f);
        }
        if (_shapeFlame > 0.01f) foreach (var s in shapes) if (s.burns > 0f) { float w = 0.1f * _shapeFlame; all += w; heart += w * transform.TransformPoint(0.5f * (s.a + s.b)); more += 40f * s.radius * s.radius / 0.0405f * 0.05f * _shapeFlame; }
        Power = 30f * strength + more; float feeds = Power;
        foreach (var f in flames) { float w = f.flame * f.radius * (f.b - f.a).magnitude * 6.3f; all += w; heart += w * 0.5f * (f.a + f.b); feeds += 43f * w; }
        Heart = all > 1e-5f ? heart / all : transform.position; WindAtFire = WindNow() * (FireWind.Rise(Heart.y - GroundY) * FireShelter.At(_outer, Heart.y - GroundY));
        if (all > 1e-5f) Smokes = Vector3.Lerp(Smokes, new Vector3(1f - wet / all, wet / all, 0f), 1f - Mathf.Exp(-dt / 1.5f));
        // a fire that burns dry and hot smokes little, a wet or half-lit one much
        _amount = Mathf.Lerp(_amount, Mathf.Lerp(0.55f, 1.4f, lit > 1e-5f ? half / lit : 0f) * (1f + 2f * Smokes.y), 1f - Mathf.Exp(-dt / 2f)); _fumes = Mathf.Lerp(_fumes, Mathf.Min(1.4f, 2.4f * dull), 1f - Mathf.Exp(-dt / 0.7f)); if (!smokes) return;

        float covers = FireSmoke.CoversOf(feeds, new Vector3(1f, 0f, 0f)), size = 0.10f + 0.28f * Mathf.Sqrt(Mathf.Clamp01(feeds / 30f)); Vector3 up = Vector3.up * 1.2f + 0.6f * WindAtFire, from = Heart + up.normalized * (0.25f + 1.5f * size);
        // the fluid knows how much of its smoke fades before its walls, and where: just there the column begins, with as much
        if (_fluid != null && _leaveCovers >= 0f) { from = _leaves - up.normalized * _leaveUp; size = _leaveWide; covers = _leaveCovers; }
        else covers *= _amount;
        // hot wood without a flame smokes by itself, thick and white; wind tears more smoke out of a fire than still air does
        float wide = Mathf.Max(0.3f, 0.12f * Mathf.Pow(feeds, 0.4f)), lee = 1f + 0.12f * Mathf.Min(WindAtFire.magnitude, 8f); covers = covers * lee + _fumes;
        // near by the smoke's own fluid takes it over, and the column begins at its far end
        if (_rise != null) { float high = _riseCovers * lee; if (high > 1e-3f) FireSmoke.Feed(_riseAt, feeds, _riseWide, Smokes, high, wind, fluid.gustiness, GroundY, Vector3.zero, _lampAt, true, this, Heart, wide); covers *= 1f - _riseShare; }
        if (covers > 1e-3f || feeds > 0.05f && _rise == null) FireSmoke.Feed(from, feeds, size, Smokes, covers, wind, fluid.gustiness, GroundY, Glow, _lampAt, false, this, Heart, wide);

        // sparks: a few a second, more in wind and gusts
        _spark += dt * (Mathf.Clamp01(strength * 1.2f) * (14f + 5f * Mathf.Min(WindAtFire.magnitude, 8f)) + 4f * Mathf.Clamp01(more / 3f)) * (_away < 60f ? 1f : 0f) * (1f - 0.8f * Rain);
        for (; _spark > 1f; _spark -= 1f) if (FireNoise.At(Time.time * 0.9f, GetInstanceID() * 0.37f, 0f) > -0.35f) FireSparks.Add(Heart + Vector3.up * 0.12f, 0.35f * size + 0.1f, wind, GroundY, 1f);
        // now and then a log cracks
        _crack -= dt * strength; if (_crack < 0f) { _crack = 4f + 9f * UnityEngine.Random.value; Spray(8 + (int)(14f * UnityEngine.Random.value)); }
    }
    float _crack = 3f, _amount = 1f, _fumes;
    void Spray(int count) { if (!smokes || _away > 60f || !Application.isPlaying) return; for (int i = 0; i < count; i++) FireSparks.Add(Heart + Vector3.up * 0.1f, 0.3f, wind, GroundY, 1.6f); }

    // ---- the smoke's own fluid, for the nearest fires ---------------------------------------------------------------------------------

    FireRise _rise; float _riseShare, _riseLate, _riseCovers, _riseWide = 1f; Vector3 _riseAt; bool _riseAsked, _riseKnown; int _riseOf; Action<AsyncGPUReadbackRequest> _onRise; CommandBuffer _riseCmd;
    internal FireRise Rise => _rise;
    bool RiseWanted()
    {
        if (!smokes || !onGround || quality == FireQuality.Low || _wood.parts.Count == 0 && flames.Count == 0 || _away > FireRise.Near * (_rise != null ? 1.2f : 1f) || !FireRise.Ready(fluidShader)) return false; int nearer = 0;
        // one that has it is a little nearer than it is: two fires as far off do not take it from each other all the time
        for (int i = 0; i < All.Count; i++) { var o = All[i]; if (o == this || o._fluid == null || !o.onGround || !o.smokes) continue; if (o._away - (o._rise != null ? 2f : 0f) < _away - (_rise != null ? 2f : 0f)) nearer++; }
        return nearer < FireRise.Most;
    }
    void Rises(float dt)
    {
        if (_rise != null && _rise.Lost) DropRise(); bool want = RiseWanted();
        // it takes the smoke over within some seconds, and gives it back the same way
        _riseShare = Mathf.MoveTowards(_riseShare, want ? 1f : 0f, dt / 3f); if (_rise == null) { if (!want) { _riseShare = 0f; return; } _rise = new FireRise(fluidShader, Heart, WindAtFire); _riseOf++; _riseLate = 1f; }
        if (!want && _riseShare <= 0f) { _riseGone += dt; if (_riseGone > 6f) { DropRise(); return; } } else _riseGone = 0f;
        float step = 1f / Mathf.Max(5f, FireRise.Rate); _riseLate += dt; _rise.Late = _riseLate; if (_riseLate < step) return; float by = Mathf.Min(_riseLate, 2f * step); _riseLate = 0f;
        _riseCmd ??= new CommandBuffer { name = "Smoke fluid" }; _riseCmd.Clear(); _riseCmd.BeginSample("Smoke fluid"); _rise.Step(_riseCmd, _fluid, by, Heart, WindAtFire, _riseShare, _fumes * _riseShare, look.smoke, FireSmokeDraw.ToSun);
        bool ask = !_riseAsked && SystemInfo.supportsAsyncGPUReadback; if (ask) _rise.Measure(_riseCmd, _fluid); _riseCmd.EndSample("Smoke fluid"); Graphics.ExecuteCommandBuffer(_riseCmd);
        if (ask) { _riseAsked = true; _riseAskedOf = _riseOf; _onRise ??= OnRise; AsyncGPUReadback.Request(_rise.Measured, _onRise); }
    }
    float _riseGone; int _riseAskedOf;
    void OnRise(AsyncGPUReadbackRequest r)
    {
        _riseAsked = false; if (r.hasError || this == null || _rise == null || _riseAskedOf != _riseOf) return;
        float covers = _rise.Leaves(r.GetData<uint>(), look.smoke, out var at, out float wide); float k = _riseKnown ? 0.15f : 1f; _riseCovers = Mathf.Lerp(_riseCovers, covers, k); if (covers > 1e-4f) { _riseAt = Vector3.Lerp(_riseAt, at, k); _riseWide = Mathf.Lerp(_riseWide, 0.8f * wide, k); _riseKnown = true; }
    }
    void DropRise() { _rise?.Dispose(); _rise = null; _riseShare = _riseCovers = _riseGone = 0f; _riseKnown = false; _riseOf++; }

    // ---- wood and wind on the CPU ----------------------------------------------------------------------------------------------

    void Burn(float dt)
    {
        _tick += dt;
        for (; _tick >= 0.1f; _tick -= 0.1f)
        {
            Vector3 w = WindNow(); float outside = w.magnitude, r = Rain;
            foreach (var p in _wood.parts)
            {
                // as wind in the open that reaches a bare heap as strongly; round burning wood the fluid knows it
                Vector3 mid = 0.5f * (p.log.a + p.log.b); float open = outside * FireShelter.At(_outer, mid.y - GroundY), now = p.emitter >= 0 && _fluid != null && _known ? AtWood(Mathf.Lerp(_meanReach, _reach[p.emitter], 0.3f), open, _fluid.settings.maxSpeed) : open * Shelter(mid, w); p.wind = Mathf.Lerp(p.wind, now, 0.3f);
            }
            float hold = _wood.Holding, blown = 0f, share = 0f; foreach (var p in _wood.parts) { float k = p.flame * p.area; blown += k * p.wind; share += k; } if (!relights) _ember = Mathf.Max(0f, _ember - 0.1f);
            _stress = Mathf.Lerp(_stress, share > 1e-5f ? blown / share / hold : shapes.Count > 0 ? _shapeWind / Mathf.Max(0.1f, holds) : 0f, 0.3f);
            float before = 0f, after = 0f; foreach (var p in _wood.parts) before += p.flame;
            _wood.Tick(0.1f, r);
            foreach (var p in _wood.parts) after += p.flame;
            if (Mathf.Abs(after - before) > 1e-4f) _dirty = true;
            if (shapes.Count > 0)
            {
                _shapeWind = Mathf.Lerp(_shapeWind, (w * FireShelter.At(_outer, transform.position.y - GroundY) - _speed).magnitude, 0.3f); float was = _shapeFlame;
                if (_shapeWind > holds) { _shapeFlame = Mathf.Max(0f, _shapeFlame - 0.15f * _shapeWind / holds); if (_shapeFlame <= 0f && lit) { lit = false; _ember = 10f; } }
                // blown out a moment ago: the ember catches again when the wind lets it
                else if (!lit && _ember > 0f && _shapeWind < 0.7f * holds && Rain < 0.3f) { lit = true; _ember = 0f; }
                else _shapeFlame = Mathf.MoveTowards(_shapeFlame, lit ? 1f : 0f, 0.08f);
                if (was != _shapeFlame) _dirty = true;
            }
            if (!_wood.Burning) _known = false; if (!_known) foreach (var p in _wood.parts) p.gasKnown = false;
        }
    }
    bool _known; float _stress, _ember;
    // s the ember of a blown out shape still lives: until then it catches again by itself.
    public float Ember => _ember;
    // From the fluid's wind among the logs to the wind in the open that would blow on them as hard. The fluid holds its speeds under a limit, which flattens a strong wind: taken out again.
    // Never more than the wind there is: the gusts of a bare heap do not count twice.
    public static float AtWood(float reach, float open, float limit)
    {
        float over = 0.64f * open / Mathf.Max(1f, limit); over *= over; return Mathf.Min(open, reach / kAtWood * Mathf.Sqrt(Mathf.Sqrt(1f + over * over)));
    }

    // ---- the box ------------------------------------------------------------------------------------------------------------------

    Bounds Heap()
    {
        var b = new Bounds(transform.position, Vector3.zero); bool any = false;
        foreach (var p in _wood.parts) { Grow(p.log.a, p.log.Radius); Grow(p.log.b, p.log.Radius); }
        foreach (var f in flames) if (f.flame > 0.01f) { Grow(f.a, f.radius); Grow(f.b, f.radius); }
        foreach (var s in shapes) if (s.burns > 0f) { Grow(transform.TransformPoint(s.a), s.radius); Grow(transform.TransformPoint(s.b), s.radius); }
        return b;
        void Grow(Vector3 at, float r) { var c = new Bounds(at, 2f * r * Vector3.one); if (!any) { b = c; any = true; } else b.Encapsulate(c); }
    }
    float _spare;       // m the box may lean downwind before the heap comes too near its side
    // The heap still lies well inside. Judged without the lean, or a wind would make a new box again and again.
    bool Fits()
    {
        float side = onGround ? 0.18f : 0.1f; var h = Heap(); Vector3 at = _anchor + Focus(), lo = h.min - at, hi = at + _fluid.size - h.max; _spare = Mathf.Max(0f, Mathf.Min(Mathf.Min(lo.x, lo.z), Mathf.Min(hi.x, hi.z)) - side);
        return Mathf.Min(lo.x, lo.z) > side && Mathf.Min(hi.x, hi.z) > side && hi.y > Mathf.Min(0.8f, 0.45f * _fluid.size.y);
    }
    void Build()
    {
        var old = _fluid != null && !_fluid.Lost ? _fluid : null;
        var h = Heap(); float cell = quality == FireQuality.Low ? 0.055f : quality == FireQuality.High ? 0.032f : 0.04f; if (!onGround) cell *= 0.625f;
        // in calm air the flames stand upright: a narrower box holds them
        float room = _calm ? 0.5f : 0.9f; Vector3 least = _calm ? new Vector3(Mathf.Min(box.x, calmWidth), box.y, Mathf.Min(box.z, calmWidth)) : box, size = Vector3.Max(least, h.size + (onGround ? new Vector3(room, 1.6f, room) : new Vector3(0.36f, 0.6f, 0.36f)));
        // a big heap gets bigger cells, never more of them than this
        float most = quality == FireQuality.Low ? 5.5e4f : quality == FireQuality.High ? 2.4e5f : 1.25e5f, n = size.x * size.y * size.z / (cell * cell * cell * 1.125f); if (n > most) cell *= Mathf.Pow(n / most, 1f / 3f);
        var cells = new Vector3(cell, cell * 1.125f, cell); var count = new Vector3Int(Mathf.CeilToInt(size.x / cells.x - 0.5f), Mathf.CeilToInt(size.y / cells.y - 0.5f), Mathf.CeilToInt(size.z / cells.z - 0.5f));
        Vector3 real = Vector3.Scale(new Vector3((count.x + 3) / 4 * 4, 0f, (count.z + 3) / 4 * 4), cells), mid = h.center;
        var corner = new Vector3(mid.x - 0.5f * real.x, onGround ? transform.position.y : h.min.y - Mathf.Min(0.3f, 0.2f * size.y), mid.z - 0.5f * real.z); _anchor = corner - Focus();
        // the same cells: the new box takes the burning gas over, whole cells apart
        bool same = old != null && old.floor == onGround && (old.cell - cells).sqrMagnitude < 1e-10f;
        if (same) { Vector3 off = corner + _lean - old.Corner; corner = old.Corner + new Vector3(Mathf.Round(off.x / cells.x) * cells.x, Mathf.Round(off.y / cells.y) * cells.y, Mathf.Round(off.z / cells.z) * cells.z); }
        _fluid = new FireFluid3D(fluidShader, corner, count, cells, 2, fluid) { floor = onGround, ground = GroundY, wind = wind };
        if (same) { _cmd ??= new CommandBuffer { name = "Fire fluid" }; _cmd.Clear(); same = _fluid.TakeOver(_cmd, old); if (same) Graphics.ExecuteCommandBuffer(_cmd); }
        old?.Dispose(); if (!same) { _seen = Vector3.zero; _late = 0f; _known = false; Age = 0f; }
        _steps++; _half = false; _dirty = true; _built = _calm; _sweepFrom = transform.position; Fits();
    }
    Vector3 _push; bool _calm, _built, _half; float _halfStep, _quiet;
    // Wind makes the box wide at once, calm makes it narrow only after a while.
    void Calm(float dt)
    {
        float w = WindNow().magnitude; _quiet = w > 1.2f ? 0f : _quiet + dt;
        if (!FireCost.CalmBox || !onGround || w > 2f) _calm = false; else if (_quiet > 6f || _fluid == null && _quiet > 0f) _calm = true;
    }
    float GroundY => transform.position.y - (onGround ? 0f : above);
    Vector3 Focus() => shapes.Count > 0 && _wood.parts.Count == 0 ? transform.position : Vector3.zero;       // what the box goes with: a carried torch

    // The box follows a carried fire, and gives the flames room downwind; by whole cells, so nothing swims.
    bool _moving; Vector3 _lastAt; Quaternion _lastTurn; Vector3 _lean;
    void Follow()
    {
        var t = transform; _moving = shapes.Count > 0 && (t.position != _lastAt || t.rotation != _lastTurn); _lastAt = t.position; _lastTurn = t.rotation;
        Vector3 w = WindNow(); _lean = Vector3.Lerp(_lean, Vector3.ClampMagnitude(new Vector3(w.x, 0f, w.z) * 0.08f, Mathf.Min(_spare, (onGround ? 0.18f : 0.36f) * _fluid.size.x)), 0.03f);
        Vector3 want = _anchor + Focus() + _lean - _fluid.NextCorner; var by = Vector3Int.zero;
        for (int i = 0; i < 3; i++) { if (i == 1 && onGround) continue; float c = want[i] / _fluid.cell[i]; if (Mathf.Abs(c) > 0.75f) by[i] = Mathf.RoundToInt(c); }
        if (by == Vector3Int.zero) return;
        _fluid.MoveBy(by);
        // it was carried off at once: begins anew there
        if (shapes.Count > 0 && (Mathf.Abs(by.x) > _fluid.cells.x / 2 || Mathf.Abs(by.y) > _fluid.cells.y / 2 || Mathf.Abs(by.z) > _fluid.cells.z / 2)) { _fluid.Restart(); _half = false; _late = 0f; _speed = Vector3.zero; _sweepFrom = t.position; _dirty = true; }
    }

    void Shapes()
    {
        _fluid.ClearShapes();
        float least = Weakest();
        // a stick in the hand has only so much gas to give, however hard it blows
        float stick = onGround ? 1f : 1f / (1f + 0.17f * Mathf.Min(WindAtFire.magnitude, 6f));
        foreach (var p in _wood.parts)
        {
            float r = p.log.Radius; var s = FireFluid3D.Shape.Wood(p.log.a, p.log.b, r, p.log.fineness > 4f ? 0.75f : cover); s.solid = p.log.fineness < 4f && p.log.state != FireState.Ash; s.skin = Mathf.Clamp(0.5f * r + 0.012f, 0.02f, 0.04f);
            p.emitter = _fluid.Add(s, p.flame * p.area >= least ? p.flame * stick : 0f);
        }
        // the middle of the heap: gas from all of them
        if (_wood.Strength > 0.1f && _wood.parts.Count > 2)
        {
            Vector3 mid = Vector3.zero; float all = 0f; foreach (var p in _wood.parts) { float k = p.flame * p.area; mid += k * 0.5f * (p.log.a + p.log.b); all += k; }
            mid /= Mathf.Max(1e-4f, all); mid.y = Mathf.Max(transform.position.y + 0.05f, mid.y - 0.10f); float w = 0.14f * Mathf.Sqrt(_wood.Strength);
            _fluid.Add(new FireFluid3D.Shape { a = mid + Vector3.left * w, b = mid + Vector3.right * w, radius = 0.07f, burns = cover + 0.05f, skin = 0.05f, patch = 0.16f, speed = 0.7f, upperSide = 1f }, Mathf.Clamp01(2f * _wood.Strength));
        }
        foreach (var s in _stones)
        {
            // a capsule along its longest side
            int k = s.half.x > s.half.y ? (s.half.x > s.half.z ? 0 : 2) : s.half.y > s.half.z ? 1 : 2; float r = 0.5f * (s.half[(k + 1) % 3] + s.half[(k + 2) % 3]); Vector3 along = Vector3.zero; along[k] = Mathf.Max(0f, s.half[k] - r); along = s.turn * along;
            _fluid.Add(FireFluid3D.Shape.Solid(s.centre - along, s.centre + along, r));
        }
        foreach (var w in walls) _fluid.Add(w);
        foreach (var f in flames) if (Size(f) >= least && f.flame > 0.01f) _fluid.Add(new FireFluid3D.Shape { a = f.a, b = f.b, radius = f.radius, burns = cover, skin = Mathf.Clamp(0.5f * f.radius + 0.02f, 0.03f, 0.06f), patch = 0.16f, speed = 0.6f, upperSide = 0.5f }, f.flame);
        // a flame that is swung burns along its whole way since the last step, or it would leave single puffs
        Vector3 back = _sweepFrom - transform.position; _swept = shapes.Count > 0 && back.sqrMagnitude > 1e-6f;
        foreach (var s in shapes)
        {
            var q = s; q.a = transform.TransformPoint(s.a); q.b = transform.TransformPoint(s.b); _fluid.Add(q, _shapeFlame); if (!_swept || !(s.burns > 0f)) continue;
            int n = Mathf.Min(6, (int)(back.magnitude / Mathf.Max(0.02f, s.radius + s.skin))); q.solid = false; Vector3 a = q.a, b = q.b;
            for (int i = 1; i <= n; i++) { Vector3 d = back * (i / (n + 1f)); q.a = a + d; q.b = b + d; _fluid.Add(q, _shapeFlame); }
        }
        if (_dirty && _wood.parts.Count > 0) _again = true;
        _dirty = false;
    }
    static float Size(in FireFlame f) => f.flame * 2f * Mathf.PI * f.radius * ((f.b - f.a).magnitude + f.radius);
    // The fluid has room for so many burning things: the size of the smallest that still gets a flame.
    static readonly List<float> s_sizes = new List<float>();
    float Weakest()
    {
        int room = FireFluid3D.MaxEmitters - 1 - Mathf.Min(8, 7 * shapes.Count); if (_wood.parts.Count + flames.Count <= room) return 0f;
        s_sizes.Clear(); foreach (var p in _wood.parts) if (p.flame > 0.01f) s_sizes.Add(p.flame * p.area); foreach (var f in flames) if (f.flame > 0.01f) s_sizes.Add(Size(f)); if (s_sizes.Count <= room) return 0f;
        s_sizes.Sort(); return s_sizes[s_sizes.Count - room];
    }

    // ---- what the fluid tells back: brightness, place, wind that gets through -------------------------------------------------------

    void OnMeasure(AsyncGPUReadbackRequest r)
    {
        _asked = false; if (r.hasError || this == null || _fluid == null || _askedOf != _steps) return;
        NativeArray<uint> d = r.GetData<uint>(); if (d.Length < FireFluid3D.MeasureWords) return;
        _seen = new Vector3(d[0], d[5], d[6]) * (_fluid.cell.x * _fluid.cell.y * _fluid.cell.z / 4096f * look.brightness * kShown);
        if (d[0] > 0) _lampTo = _fluid.Corner + Vector3.Scale(new Vector3(d[1], d[2], d[3]) / d[0], _fluid.size);
        float loses = d[8] / 256f; if (loses > 0f)
        {
            Vector3 u = new Vector3(d[9], d[10], d[11]) / d[8]; float covers = loses * _fluid.cell.x * _fluid.cell.y * _fluid.cell.z * look.smoke, dx = (u.x - 0.5f) * _fluid.size.x, dz = (u.z - 0.5f) * _fluid.size.z, y = u.y * _fluid.size.y; bool first = _leaveCovers < 0f; float k = first ? 1f : 0.12f;
            _leaves = Vector3.Lerp(_leaves, _fluid.Corner + Vector3.Scale(u, _fluid.size), k); _leaveCovers = Mathf.Lerp(_leaveCovers, covers, k); _leaveWide = Mathf.Lerp(_leaveWide, Mathf.Sqrt(Mathf.Max(0.004f, 0.5f * ((float)d[12] / d[8] - dx * dx - dz * dz))), k); _leaveUp = Mathf.Lerp(_leaveUp, Mathf.Sqrt(Mathf.Max(0.004f, (float)d[13] / d[8] - y * y)), k);
        }
        else if (_leaveCovers > 0f) _leaveCovers *= 0.9f;
        WindOutside = d[4] / 256f; float reach = 0f; int n = 0;
        for (int i = 0; i < _reach.Length; i++) { _reach[i] = d[FireFluid3D.MeasureHead + i] / 256f; if (i < _fluid.Emitters) { reach += _reach[i]; n++; } }
        // how hot the gas is along each piece, and on which side
        foreach (var p in _wood.parts)
        {
            p.gasKnown = p.emitter >= 0 && p.emitter < FireFluid3D.MaxEmitters; if (!p.gasKnown) continue; int at = FireFluid3D.MeasureHead + FireFluid3D.MaxEmitters + 4 * p.emitter; uint u = d[at], v = d[at + 1], x = d[at + 2], z = d[at + 3];
            p.gas = Vector4.Lerp(p.gas, new Vector4(u & 0xFFFF, u >> 16, v & 0xFFFF, v >> 16) / 4096f, 0.15f); p.gasFrom = Vector3.Lerp(p.gasFrom, Vector3.ClampMagnitude(new Vector3(x & 0xFFFF, x >> 16, z & 0xFFFF) / 32767.5f - Vector3.one, 1f), 0.15f);
        }
        if (n > 0) { _shelter = Mathf.Lerp(_shelter, Mathf.Clamp(reach / n / Mathf.Max(0.2f, kAtFire * WindOutside), 0.1f, 1f), 0.1f); _meanReach = reach / n; _known = true; }
    }
    Vector3 _seen, _lampTo;
    const float kShown = 0.62f;         // the flame hides part of itself: sent out / summed up (0.55 to 0.67 from calm to 14 m/s)

    // Two lamps stand in for one tall flame: one in it, that throws the shadows, and one at its top, without which the light would only graze the ground a few metres off.
    void Lamp(float dt)
    {
        if (_fluid == null) { _seen = FarFlame > 0f ? new Vector3(0.35f, 0.13f, 0.025f) * FarFlame : Vector3.zero; if (FarFlame > 0f) { _lampTo = Heart + Vector3.up * 0.35f; _leaveCovers = -1f; } } _sent = Vector3.Lerp(_sent, _seen, 1f - Mathf.Exp(-dt / 0.035f)); Light = _sent.x;
        bool on = lamp && Light > 1e-3f;
        if (_lamp == null || _top == null) { if (!on) return; _lamp = NewLamp("Fire lamp"); _top = NewLamp("Fire lamp, top"); _lampAt = _lampTo; }
        _lamp.enabled = _top.enabled = on; if (!on) { _glow = Vector3.zero; return; }
        FireEye.Look(); _lampAt = Vector3.Lerp(_lampAt, _lampTo, 1f - Mathf.Exp(-dt / 0.09f));
        // the scene's exposure lies over the lamps too, but not over the flame as shown
        // A small flame in the hand has a tenth of a campfire's light: it is given more, or it would not show the way.
        float carried = onGround ? 1f : 1f + 6f / (1f + Light / 0.06f);
        float all = carried * lampStrength * look.eye * Light / Mathf.PI * FireEye.Opens(FireEye.Scene, Light) / FireEye.Exposure, high = Mathf.Max(0f, _lampAt.y - GroundY);
        // A flat or long fire: the light sits over what burns, not on the ground downwind of it, and the two lamps stand along it.
        // The lamp is a point: well above the wood that burns, or it would light the nearest stick as bright as day.
        Middle(out Vector3 mid, out Vector3 along); float flat = Mathf.Clamp01((along.magnitude - 0.25f) / 0.25f); Vector3 at = _lampAt + lampOff + Vector3.up * (carried > 1f ? 0.9f : 0.25f);
        if (_wood.Burning) { at.x = Mathf.Lerp(at.x, mid.x, 0.6f); at.z = Mathf.Lerp(at.z, mid.z, 0.6f); at.y = Mathf.Max(at.y, Mathf.Max(GroundY + 0.6f, WoodTop() + kClear)); }
        float calm = Mathf.Clamp01(1f - WindNow().magnitude / 12f), up = Mathf.Clamp(2.2f - high, 0f, 1.7f) * Mathf.Lerp(0.5f, 1f, calm), share = up > 0.3f ? Mathf.Lerp(0.6f, 0.5f, flat) : 0f;
        // a little paler than what is sent: the eye takes the light of a fire for less red than it is
        Vector3 c = _sent / Mathf.Max(1e-5f, _sent.x); var colour = new Color(1f, Mathf.Lerp(c.y, 1f, 0.18f), Mathf.Lerp(c.z, 1f, 0.09f)).gamma;
        { Color l = colour.linear; _glow = new Vector3(l.r, l.g, l.b) * all; _steady = _steady > 0f ? Mathf.Lerp(_steady, all, 1f - Mathf.Exp(-Time.deltaTime / 1.5f)) : all; _flare = Mathf.Clamp(Mathf.Pow(all / Mathf.Max(1e-5f, _steady), 4f), 0.7f, 1.4f); }
        Vector3 half = along * (0.87f * flat); Set(_lamp, at - half, all * (1f - share)); Vector3 over = at + half; over.y = Mathf.Max(at.y + 0.3f, at.y + Mathf.Max(0.05f, up - 0.25f)); over.y = Mathf.Lerp(over.y, at.y + 0.15f, flat); Set(_top, over, all * share);
        _lamp.shadows = _away < lampRange && (lampShadows || NearOne()) ? LightShadows.Soft : LightShadows.None;
        void Set(Light l, Vector3 at, float strength) { l.transform.position = at; l.intensity = strength; l.color = colour; l.range = lampRange; }
    }
    const float kClear = 0.5f;      // m from the top of the burning wood to its lamp
    float WoodTop() { float y = GroundY; foreach (var p in _wood.parts) if (p.flame > 0.01f) y = Mathf.Max(y, Mathf.Max(p.log.a.y, p.log.b.y) + p.log.Radius); return y; }
    // So many fires on the ground, the nearest ones, throw shadows without being told to. Each costs six small shadow pictures.
    public static int ShadowFires = 2;
    bool NearOne()
    {
        if (!onGround) return false; int nearer = 0;
        for (int i = 0; i < All.Count; i++) { var o = All[i]; if (o == this || !o.onGround || !(o.Light > 1e-3f)) continue; if (o._away < _away || o._away == _away && i < All.IndexOf(this)) nearer++; }
        return nearer < ShadowFires;
    }
    // The middle of the burning wood, and the way it is long: the spread (one deviation) along that way.
    void Middle(out Vector3 mid, out Vector3 along)
    {
        mid = transform.position; along = Vector3.zero; float all = 0f; Vector3 sum = Vector3.zero;
        foreach (var p in _wood.parts) { float k = p.flame * p.area; all += k; sum += 0.5f * k * (p.log.a + p.log.b); }
        if (all <= 1e-5f) return; mid = sum / all; float xx = 0f, zz = 0f, xz = 0f;
        foreach (var p in _wood.parts) { float k = p.flame * p.area / all; Vector3 c = 0.5f * (p.log.a + p.log.b) - mid, h = p.log.b - p.log.a; xx += k * (c.x * c.x + h.x * h.x / 12f); zz += k * (c.z * c.z + h.z * h.z / 12f); xz += k * (c.x * c.z + h.x * h.z / 12f); }
        float turn = 0.5f * Mathf.Atan2(2f * xz, xx - zz), most = 0.5f * (xx + zz) + Mathf.Sqrt(0.25f * (xx - zz) * (xx - zz) + xz * xz); along = new Vector3(Mathf.Cos(turn), 0f, Mathf.Sin(turn)) * Mathf.Sqrt(Mathf.Max(0f, most));
    }
    static Light NewLamp(string name)
    {
        var l = FireRoot.New(name).AddComponent<Light>(); l.type = LightType.Point; l.shadows = LightShadows.None; l.shadowStrength = 0.9f; l.shadowBias = 0.03f; l.shadowNormalBias = 0.2f; l.shadowNearPlane = 0.05f; return l;
    }
}
