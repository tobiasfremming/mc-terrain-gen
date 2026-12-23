using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Prints in the sand of the generated terrain: whoever leaves them in snow (SnowTracks) leaves them here, with what they push away in a wall round them. Only on ground that is
// nothing but the Sand style. Installs itself on Play; without prints it costs next to nothing. SNOW.md.
[DefaultExecutionOrder(610)]        // after SnowSystem
public sealed class SandSystem : MonoBehaviour, ISoftGround
{
    public static SandSystem Active { get; private set; }

    struct Wish { public Vector3 under; public float radius; public Vector2 along; public SnowShape shape; public int side, toes; public bool stands; }

    const int kAFrame = 8;          // prints worked out in one frame, the rest in the next ones
    const float kFade = 2.5f;       // of the wear: where it wears slowest (SandField.Known) nothing is to be seen after that
    SandSettings _s; SandField _field; readonly SnowPrints _prints = new SnowPrints(SnowPrints.Most, true); SandShape _shape; readonly SnowTracks _tracks = new SnowTracks(true);
    readonly Queue<Wish> _wishes = new Queue<Wish>(256);
    CommandBuffer _cmd; Material _pulled, _meshed; int _crc; float _lookAt, _wet; double _days; bool _hasDays;
    MCChunkManager _world; BiomeDensityField _biomes; int _layer; Vector3 _viewer;
    readonly Stopwatch _watch = new Stopwatch();

    public SnowPrints Prints => _prints;
    public SandField Field => _field;
    public float CpuMs { get; private set; }
    public float PrintMs { get; private set; }      // the last frame that had any, for one

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        if (Active != null) return;
        var s = Resources.Load<SandSettings>("Snow/Sand"); if (s == null) return;
        var go = new GameObject("Sand"); DontDestroyOnLoad(go); go.AddComponent<SandSystem>()._s = s;
    }
    void OnEnable() { Active = this; RenderPipelineManager.beginCameraRendering += Seen; FootprintEmitter.Elsewhere = Quiet; }
    void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= Seen; FootprintEmitter.Elsewhere = null; Off(); _cmd?.Release(); _cmd = null; if (Active == this) Active = null;
    }
    void Off()
    {
        TerrainDrawList.Prints = null; TerrainDrawList.HasPrints = null; TerrainOver.Sand = null; _picked = -1; _field?.Dispose(); _field = null; _wishes.Clear();
        if (_pulled != null) { Destroy(_pulled); Destroy(_meshed); _pulled = _meshed = null; }
    }

    // Where sand takes prints of its own the terrain is not carved
    bool Quiet(Vector3 foot) => _s != null && _s.on && _s.quietTerrainPrints && _biomes != null && Softness(_biomes, foot) > 0f;

    static readonly System.Func<GroundType, float> kPrint = g => g.Print;

    // How soft the ground is that takes prints: 0 anywhere but on ground that is all Sand style, and there what the land's flat ground says, else 1 - hardness. Its weights as the terrain's shader has them (MC_BiomeShadeWeights).
    public static float Softness(BiomeDensityField f, Vector3 p)
    {
        int n = f != null && f.biomes != null ? Mathf.Min(f.biomes.Length, BiomeDensityField.MaxBiomes) : 0; if (n == 0) return 0f;
        System.Span<float> w = stackalloc float[BiomeDensityField.MaxBiomes]; f.ComputeWeights(p.x, p.z, w, n); float all = 0f, sand = 0f, hard = 0f;
        for (int i = 0; i < n; i++)
        {
            var b = f.biomes[i]; float a = Mathf.Pow(Mathf.Max(w[i], 0.0001f), 1f / Mathf.Max(b != null ? b.blendSharpness : 1f, 0.01f)); all += a;
            if (b != null && b.surfaceStyle == Biome.SurfaceStyle.Sand) { sand += a; hard += a * (b.land != null && b.land.Blend(1f, p.y, kPrint, out float print) ? 1f - print : b.hardness); }
        }
        return sand >= 0.99f * all ? Mathf.Clamp01(1f - hard / all) : 0f;
    }

    // ISoftGround. leave and rim are the snow's. stands: whoever presses knows that it touches the ground, also where the terrain has no collider
    public bool Press(Vector3 under, float radius, Vector2 along, float leave, float rim, SnowShape shape = SnowShape.Round, int side = 1, int toes = 0, bool stands = false)
    {
        if (_wishes.Count >= 256 || radius < 0.012f) return false;
        _wishes.Enqueue(new Wish { under = under, radius = Mathf.Min(radius, 1f), along = Vector2.ClampMagnitude(along, 1f), shape = shape, side = side < 0 ? -1 : 1, toes = Mathf.Clamp(toes, 0, 6), stands = stands }); return true;
    }

    void LateUpdate()
    {
        var world = MCChunkManager.Instance;
        if (_s == null || !_s.on || _s.compute == null || _s.shader == null || world == null || PlanetGravity.TryGetCenter(out _, out _)) { if (_field != null) Off(); _biomes = null; return; }
        if (world != _world || _biomes == null) { _world = world; _biomes = world.worldConfig != null ? world.worldConfig.EffectiveDensity as BiomeDensityField : null; _layer = world.worldConfig != null ? 1 << world.worldConfig.terrainLayer : 1; }
        if (_biomes == null) return;
        _watch.Restart();
        var sky = SkySystem.Active; float dt = Time.deltaTime, t = dt, leapt = 0f; bool weather = sky != null && sky.Running;
        if (weather) { var f = sky.Frame; _viewer = f.camera; t = Mathf.Clamp(f.worldDt, f.dt, 8f * f.dt); if (_hasDays && f.jumped) leapt = Mathf.Clamp((float)(f.days - _days) * 24f, 0f, 1000f); _days = f.days; _hasDays = true; }
        else { var cam = Camera.main; if (cam == null) { _watch.Stop(); return; } _viewer = cam.transform.position; }

        _tracks.Tick(this, 0f, 0f, _viewer, 0.03f, dt);
        _prints.Fill += Wear(weather) * (t / 60f + leapt); _prints.Forget(kFade, null, 0.001f);
        _wet = weather ? Mathf.SmoothStep(0f, 1f, (SkyWeather.Wetness - 0.1f) / 0.5f) : 0f;
        if (_wishes.Count > 0) MakeSome();
        if (_field == null && _prints.Count > 0) _field = new SandField(_s.compute, _prints, Wears);       // switched off and on again: they are still known
        if (_prints.Count == 0) { if (_field != null) Off(); _watch.Stop(); return; }

        _cmd ??= new CommandBuffer { name = "Sand prints" }; _cmd.Clear();
        _field.Tick(_cmd, _viewer, _s.reach, _s.wallsHide && !SnowSystem.Lies, dt);       // the snow lies on the ground's own depth
        Graphics.ExecuteCommandBuffer(_cmd); Draw();
        _watch.Stop(); CpuMs = Mathf.Lerp(CpuMs, (float)_watch.Elapsed.TotalMilliseconds, 0.05f);
    }

    // A game hour's worth, 1 is what leaves a third of a print on level ground. Sand begins to run at 5 m/s or so; wet it does not
    float Wear(bool weather)
    {
        float wind = 3f, rain = 0f; if (WindSystem.Active != null && WindSystem.Active.Sample(_viewer, 2f, out var w)) wind = new Vector2(w.velocity.x, w.velocity.z).magnitude;
        if (weather) rain = SkyWeather.RainAt(_viewer);
        wind += 8f * SkyDust.Here;       // the sand itself is on the move
        return _s.wear * (WindWear(wind) + 1.5f * SkyDust.Here) * (1f - 0.9f * _wet)      // a strong storm levels them in a minute or two
            + _s.rainWear * 0.6f * rain;
    }
    public static float WindWear(float wind) { float runs = Mathf.Max(0f, wind - 4.5f) / 6f; return 0.04f + 0.75f * runs * runs; }

    void MakeSome()
    {
        var watch = Stopwatch.StartNew(); int made = 0; _shape ??= new SandShape();
        for (int i = 0; i < kAFrame && _wishes.Count > 0 && (_field == null || _field.Room); i++) if (Make(_wishes.Dequeue())) made++;
        if (made > 0) PrintMs = (float)watch.Elapsed.TotalMilliseconds / made;
    }
    bool Make(in Wish w)
    {
        // on the terrain, and touching it
        var at = w.under; float reach = w.shape == SnowShape.Drag ? 0.15f : 0.12f;
        if (Physics.Raycast(new Vector3(at.x, at.y + 0.5f, at.z), Vector3.down, out var hit, 0.5f + reach, ~0 & ~(1 << 2), QueryTriggerInteraction.Ignore) && !Own(hit)) { if (!Below(at, reach, w.stands, out hit)) return false; at.y = hit.point.y; }
        else if (hit.collider != null) { if (hit.normal.y < 0.6f) return false; at.y = hit.point.y; }
        else if (!w.stands) return false;
        float soft = Softness(_biomes, at); if (soft < 0.05f || SnowSystem.DepthAt(at) > _s.snowKeepsOff) return false;

        float deep = _s.depth * soft * Mathf.Lerp(1f, 0.85f, _wet), sink = w.shape switch
        {
            SnowShape.Boot => deep, SnowShape.Paw => Mathf.Min(0.55f * deep, 0.4f * w.radius),
            SnowShape.Drag => Mathf.Min(w.radius > 0.05f ? 0.62f * deep : 0.82f * deep, 1.3f * w.radius), _ => Mathf.Min(1.2f * deep * Mathf.Sqrt(Mathf.Min(1f, 0.18f / w.radius)), 0.5f * w.radius),       // what is broad does not go as deep
        };
        int own = Mathf.FloorToInt(at.x * 16f) * 73856093 ^ Mathf.FloorToInt(at.z * 16f) * 19349663; if (w.shape != SnowShape.Drag) sink *= 0.85f + 0.3f * ((own >> 3 & 255) / 255f);
        var p = new SandShape.Print { at = new Vector2(at.x, at.z), along = w.along, radius = w.radius, shape = w.shape, side = w.side, toes = w.toes, wet = _wet, sink = sink };
        if (!_shape.Press(ref p, _s.keep, _prints.Fill, 1f)) return false;
        int n = _prints.Add(new SnowPrint
        {
            under = at, radius = w.radius, along = w.along, shape = (sbyte)w.shape, side = (sbyte)w.side, toes = (byte)w.toes, own = (byte)Mathf.RoundToInt(255f * _wet), leave = p.round, depth = p.round - p.bottom, rim = p.wall, fill = (float)_prints.Fill,
        });
        (_field ??= new SandField(_s.compute, _prints, Wears)).Add(n); return true;
    }
    bool Own(in RaycastHit hit) => (1 << hit.collider.gameObject.layer & _layer) != 0 && hit.collider.TryGetComponent<MarchingChunk>(out _);
    // Something else was hit first: a body itself, or a stone, a plank. Only a body that lies on the terrain counts
    readonly RaycastHit[] _hits = new RaycastHit[8];
    bool Below(Vector3 at, float reach, bool stands, out RaycastHit ground)
    {
        int n = Physics.RaycastNonAlloc(new Vector3(at.x, at.y + 0.5f, at.z), Vector3.down, _hits, 0.5f + reach, ~0 & ~(1 << 2), QueryTriggerInteraction.Ignore); ground = default; bool found = false;
        for (int i = 0; i < n; i++) if (Own(_hits[i]) && _hits[i].normal.y >= 0.6f && (!found || _hits[i].distance < ground.distance)) { ground = _hits[i]; found = true; }
        if (!found || stands) return found;
        for (int i = 0; i < n; i++)
        {
            var c = _hits[i].collider; if (_hits[i].distance >= ground.distance || Own(_hits[i])) continue;
            if (!(c is CharacterController) && (c.attachedRigidbody == null || c.attachedRigidbody.isKinematic) && c.GetComponentInParent<CharacterController>() == null) return false;      // a thing that stands there
        }
        return true;
    }

    // How fast the wind wears a place: more on what stands out of the ground round it, less in hollows
    static float Wears(float x, float z)
    {
        var wind = WindSystem.Active; if (wind == null || !wind.Ready || wind.Model == null) return 1f;
        var m = wind.Model; double ox = wind.OriginX + x, oz = wind.OriginZ + z; const float d = 12f;
        return 1f + 1.0f * (m.Ground(ox, oz, 4f) - 0.25f * (m.Ground(ox - d, oz, 4f) + m.Ground(ox + d, oz, 4f) + m.Ground(ox, oz - d, 4f) + m.Ground(ox, oz + d, 4f)));
    }

    // ---- drawing ----

    void Draw()
    {
        var from = _world.TerrainMaterial; if (from == null) return;
        if (_pulled == null) { _pulled = new Material(_s.shader) { name = "Sand prints, pulled", hideFlags = HideFlags.HideAndDontSave }; _meshed = new Material(_s.shader) { name = "Sand prints", hideFlags = HideFlags.HideAndDontSave }; _crc = 0; _lookAt = 0f; }
        if (Time.unscaledTime >= _lookAt)
        {
            _lookAt = Time.unscaledTime + 0.5f; int crc = from.ComputeCRC();
            if (crc != _crc) { _crc = crc; foreach (var m in new[] { _pulled, _meshed }) { m.CopyPropertiesFromMaterial(from); m.renderQueue = _s.shader.renderQueue; m.DisableKeyword("MC_TERRAIN_PULLED"); } _pulled.EnableKeyword("MC_TERRAIN_PULLED"); }
        }
        TerrainDrawList.Prints = _pulled; TerrainDrawList.HasPrints = _near ??= b => _field != null && _field.Near(b);
        // chunks with a mesh of their own: asked for again when there are prints where there were none, or the viewer is somewhere else
        if (_world.UsePulling) { TerrainOver.Sand = null; _picked = -1; return; }
        TerrainOver.Sand = _meshed;
        bool all = _picked != _field.Places || Mathf.Abs(_field.FarReach - _pickedReach) > 0.5f * kMore || (_viewer - _pickedAt).sqrMagnitude > 0.25f * kMore * kMore;
        if (all) { _picked = _field.Places; _pickedReach = _field.FarReach; _pickedAt = _viewer; }
        TerrainOver.Pick(_nearly ??= b => _field.Near(b, kMore), all);
    }
    System.Func<Bounds, bool> _near, _nearly;
    const float kMore = 6f; int _picked = -1; float _pickedReach; Vector3 _pickedAt;       // m further than needed

    // Whether this camera lays the depth first (URP decides it out of sight: PC_Renderer's SSAO asks for it). Only then may a wall in the depth be drawn onto.
    void Seen(ScriptableRenderContext context, Camera cam)
    {
        if (_field == null) return; var urp = UniversalRenderPipeline.asset; var r = (cam.TryGetComponent(out UniversalAdditionalCameraData data) ? data.scriptableRenderer : urp != null ? urp.scriptableRenderer : null) as UniversalRenderer;
        _field.See(r != null && r.depthPrimingMode != DepthPrimingMode.Disabled && (urp == null || urp.msaaSampleCount <= 1 || !cam.allowMSAA));
    }
}
