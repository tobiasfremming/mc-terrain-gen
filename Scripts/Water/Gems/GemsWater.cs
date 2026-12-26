using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// All the water of a place, as ONE surface, after GPU Gems 1, chapters 1 and 2: big waves that move the vertices, small waves summed into a tiling map each
// frame, a mirror of the surroundings, foam that drifts, and caustics for the ground below. Sea, pools and streams are told apart only by the map of still
// water (GemsStill: how high it stands, how it runs), so there are no seams. Where water goes over an edge the surface goes on as GemsFall's mesh.
// What answers to you (digging, bodies in the water, the eye under water) is in GemsWaterLive.cs. Maths: GemsWaves, GemsFlow. Look: Shaders/Water/Gems. Separate from WaterSystem and WaterField.
// Call Build once with the ground and the still water. Whoever draws that ground calls FillGround every frame.
//
// Cost is kept down by: tiles of the sea that follow the camera, fine near it and coarse far off, and are culled one by one; a small patch mesh over the
// inland water only; one set of maps for all the water; no foam worked out over dry land.
public sealed partial class GemsWater : MonoBehaviour
{
    public const int WaterLayer = 4;   // Unity's built-in "Water" layer: the capture leaves it out

    public const int MapSize = 2 * GemsWaves.TexSize;   // two texels for each of the chapter's: its shortest waves (4 texels) show corners from close by

    public enum View { Water, BigWavesOnly, SmallWavesOnly, Normals, CoverByDepth, ReflectionOnly, FoamOnly }

    public Shader surface, normals, foamMaps, causticMap;
    public GemsWaveSettings waves = new GemsWaveSettings();
    public int seed = 4;

    [Tooltip("Height (m, world) of the sea. Water at this height is the sea, with its waves; all other water is fresh. Read when it is built.")]
    public float seaLevel;
    public const float NoSea = 1e5f;   // as seaLevel: there is no sea here, all the water is fresh
    [Tooltip("Middle (world x, z) of the square that Build reads. Read when it is built.")]
    public Vector2 middle;
    [Tooltip("1 = no daylight comes here, as in a cave: only lamps light the water.")]
    [Range(0f, 1f)] public float dark;

    [Header("Depth (m of still water)")]
    [Tooltip("Where the waves come to rest. Below 0 they still lap a little up the shore.")]
    [Range(-1f, 0f)] public float calmDepth = -0.5f;
    [Tooltip("From here on the waves have their full height.")]
    [Range(0.1f, 20f)] public float fullWaveDepth = 3f;
    [Tooltip("From here on the ground is covered: at sea, and inland.")]
    [Range(0.05f, 20f)] public float opaqueDepth = 3.5f;
    [Range(0.05f, 20f)] public float freshOpaqueDepth = 1.8f;
    [Range(0.01f, 2f)] public float fullReflectionDepth = 0.25f;

    [Header("Look")]
    public Color waterColour = new Color(0.03f, 0.21f, 0.23f);
    [Tooltip("Pools and streams.")]
    public Color freshColour = new Color(0.05f, 0.22f, 0.18f);
    [Range(0f, 1.5f)] public float reflection = 1f;
    [Tooltip("Share of the second sample of the small waves, turned and 2.7 times as large. 0 = one sample, as in the chapter.")]
    [Range(0f, 1f)] public float secondSample = 0.6f;
    [Range(0f, 2f)] public float rippleStrength = 1f;
    [Tooltip("Radius (m) of the sphere the surroundings are taken to lie on.")]
    [Min(1f)] public float surroundingsRadius = 110f;
    public bool correctMirror = true;
    [Tooltip("How fast red, green and blue go as the ground gets deeper.")]
    public Vector3 absorb = new Vector3(1.9f, 0.75f, 0.85f);
    [Tooltip("Patches where the wind presses the small waves up, and calm ones between. 0 = the same everywhere.")]
    [Range(0f, 1f)] public float windPatches = 0.8f;
    [Tooltip("Sunlight through the raised crests.")]
    [Range(0f, 2f)] public float crestLight = 0.8f;

    [Tooltip("How much sunlight the water throws up on the things beside and over it. Real water: about 0.03.")]
    [Range(0f, 2f)] public float bounce = 0.5f;

    [Header("Foam")]
    [Range(0f, 1.5f)] public float foam = 1f;
    [Tooltip("How easily the crests foam.")]
    [Range(0f, 1f)] public float whitecaps = 0.5f;
    [Range(0f, 1f)] public float shoreFoam = 0.8f;
    [Tooltip("Seconds until foam has mostly gone.")]
    [Range(0.2f, 15f)] public float foamLife = 3.5f;
    [Tooltip("The same in pools and streams.")]
    [Range(0.2f, 15f)] public float freshFoamLife = 3.5f;
    [Tooltip("How fast the wind drives foam along (m/s).")]
    [Range(0f, 2f)] public float foamDrift = 0.45f;
    [Tooltip("Metres per repeat of the web of bubbles.")]
    [Min(0.2f)] public float foamTile = 5f;
    [Tooltip("Where a fall lands: world x, z and its radius (0 = none).")]
    public Vector3 landing;

    [Header("Caustics")]
    [Range(0f, 1.5f)] public float caustics = 0.8f;
    [Tooltip("Slopes the caustics are made with, against the ones you see. More = the light gathers in shallower water.")]
    [Range(0.2f, 3f)] public float causticFocus = 1f;
    [Tooltip("How far the colours of the light part. Real water: about 0.02.")]
    [Range(0f, 1f)] public float causticColour = 0.6f;

    public View view;
    public bool paused;

    [Tooltip("Where the upper storey ends: world x, z and the unit vector back up from there.")]
    public Vector4 lip = new Vector4(0f, 1e6f, 0f, 1f);
    [Tooltip("The fall there: half its width (m) and how fast the water leaves (m/s). 0 = none.")]
    public Vector2 falls;
    [Tooltip("The square with a foam map: world x, z of its centre and its size (m). Beyond it no foam.")]
    public Vector3 foamArea = new Vector3(0f, 0f, 200f);
    [Tooltip("Up to two pools that mirror what stands round them: where to look from, and w the radius (m).")]
    public Vector4[] pools = Array.Empty<Vector4>();

    public RenderTexture SlopeMap => _slopes;

    GemsWave[] _big, _small; System.Random _random;
    Material _mat, _normalsMat; Texture2D _ground, _levels, _flow; RenderTexture _slopes, _env, _sky, _web, _caustic; Camera _eye; Transform _sea; float _edge;
    readonly RenderTexture[] _poolEnv = new RenderTexture[2]; Material _patchMat, _fallMat, _bounceMat; readonly System.Collections.Generic.List<Mesh> _meshes = new System.Collections.Generic.List<Mesh>();
    readonly RenderTexture[] _foam = new RenderTexture[2]; Material _foamMat; readonly Material[] _causticMat = new Material[9]; readonly Mesh[] _rays = new Mesh[3]; float _foamDue, _longest; CommandBuffer _cmd; float _time; double _bunch; int _webAge;
    Func<Vector2, float> _height; Func<Vector2, GemsStill> _still; Vector4 _groundRect, _foamRect; Vector3 _from;
    readonly Vector4[] _a = new Vector4[GemsWaves.BigCount], _b = new Vector4[GemsWaves.BigCount], _d = new Vector4[GemsWaves.BigCount], _s = new Vector4[GemsWaves.SmallCount];

    static int Id(string n) => Shader.PropertyToID(n);
    static readonly int kA = Id("_GemsWaveA"), kB = Id("_GemsWaveB"), kD = Id("_GemsWaveD"), kSmall = Id("_GemsSmall"), kSharp = Id("_GemsSharpness"), kLevels = Id("_GemsLevels"), kFlow = Id("_GemsFlow"), kLip = Id("_GemsLip"), kFoamRect = Id("_GemsFoamRect"), kStay = Id("_GemsFoamStay"), kStill = Id("_GemsStill"), kSea = Id("_GemsSea"), kFresh = Id("_GemsFreshColour"), kFreshCover = Id("_GemsFreshCover"), kLocal = Id("_GemsLocal"),
        kEnv1 = Id("_GemsEnv1"), kEnv2 = Id("_GemsEnv2"), kSpread = Id("_GemsSpread"), kCaustics = Id("_GemsCaustics"), kCausticLook = Id("_GemsCausticLook"), kTint = Id("_GemsCausticTint"), kBounce = Id("_GemsBounce"), kLongest = Id("_GemsLongest"),
        kRect = Id("_GemsGroundRect"), kDepths = Id("_GemsDepths"), kTile = Id("_GemsTile"), kProbe = Id("_GemsProbe"), kProbeInfo = Id("_GemsProbeInfo"),
        kColour = Id("_GemsWaterColour"), kReflect = Id("_GemsReflect"), kView = Id("_GemsView"), kGround = Id("_GemsGround"), kSlopes = Id("_GemsSlopes"), kEnv = Id("_GemsEnv"), kSky = Id("_GemsSky"), kWind = Id("_GemsWind"), kFoam = Id("_GemsFoam"), kWeb = Id("_GemsWeb"), kFoamLook = Id("_GemsFoamLook"), kAbsorb = Id("_GemsAbsorb"),
        kCrest = Id("_GemsCrest"), kGlare = Id("_GemsGlare"), kFoamStep = Id("_GemsFoamStep"), kFoamMake = Id("_GemsFoamMake"), kFoamAt = Id("_GemsFoamAt"), kCaustic = Id("_GemsCaustic"), kMask = Id("_Mask");
    static readonly float[] kCausticDepths = { 0.5f, 1.5f, 4f };   // m: the map's three slices (AtDepth in GemsGround.shader)
    static readonly int[] kRays = { 200, 144, 104 };   // rays per side: the deeper slices only gather the longer waves
    const float kSmallShare = 0.61f;   // sqrt(15 / 40): the small waves' heights are set as for the chapter's 15

    // ground: world height (m) at world (x, z). solid: the same with the rocks in it, for the foam (null = no rocks). still: the still water there.
    // All three are read once, over a square of `size` metres round `middle`; past it its edge goes on. They run on several threads: no Unity objects in them.
    // The sea has edges of `edge` metres within `fine` metres of the camera, then wider and wider ones out to `reach`. captureFrom: where the mirror looks from.
    public void Build(Func<Vector2, float> ground, Func<Vector2, float> solid, Func<Vector2, GemsStill> still, float size, float edge, float fine, float reach, Vector3 captureFrom)
    {
        Release(); _falls.Clear(); _first = null; _fallsDue = 0f; _causticTurn = 0;
        if (surface == null || normals == null || foamMaps == null || causticMap == null || under == null || splash == null) { Debug.LogError("GemsWater: its shaders are not set.", this); enabled = false; return; }
        _height = ground; _still = still; _edge = edge; _from = captureFrom;
        _mat = Made(surface); _patchMat = Made(surface); _fallMat = Made(surface); _fallMat.renderQueue = (int)RenderQueue.Transparent - 8; _fallMat.SetFloat(Id("_GemsCull"), 0f); _fallMat.SetShaderPassEnabled("SRPDefaultUnlit", false); _fallMat.SetShaderPassEnabled(kUnderPass, false); _normalsMat = Made(normals); _foamMat = Made(foamMaps);
        _slopes = Map(MapSize, RenderTextureFormat.ARGBHalf, true);
        _web = Map(512, RenderTextureFormat.R8, true);
        if (moving) { _height = _ => 0f; _still = _ => new GemsStill { level = kNoWater, upper = kNoWater }; solid = _height; }   // nothing yet: Follow reads the land, while you look at it
        var heights = Bake(size, solid ?? ground, out var stills, out int n); _height = ground; _still = still; if (moving) StartMove();

        int foamSize = Mathf.Clamp(Mathf.CeilToInt(foamArea.z / 0.2f), 192, 2048);
        _foamRect = new Vector4(foamArea.x - foamArea.z * 0.5f, foamArea.y - foamArea.z * 0.5f, 1f / foamArea.z, 0f);
        for (int i = 0; i < 2; i++)
        {
            _foam[i] = Map(foamSize, RenderTextureFormat.RGHalf, false); _foam[i].wrapMode = TextureWrapMode.Clamp;
            var was = RenderTexture.active; RenderTexture.active = _foam[i]; GL.Clear(false, true, Color.clear); RenderTexture.active = was;
        }
        _caustic = new RenderTexture(512, 512, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            { dimension = TextureDimension.Tex2DArray, volumeDepth = 3, useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 4, hideFlags = HideFlags.HideAndDontSave };
        _caustic.Create();
        for (int i = 0; i < 9; i++)
        {
            _causticMat[i] = Made(causticMap);
            _causticMat[i].SetFloat(kMask, (float)(i % 3 == 0 ? ColorWriteMask.Red : i % 3 == 1 ? ColorWriteMask.Green : ColorWriteMask.Blue));
        }
        for (int i = 0; i < 3; i++) _rays[i] = Rays(kRays[i]); _cmd = new CommandBuffer { name = "Gems caustics" };

        _sea = new GameObject("Sea") { hideFlags = HideFlags.DontSave }.transform; _sea.SetParent(transform, false);
        if (seaLevel < NoSea) Tiles(edge, fine, reach);
        Patch(heights, stills, n, size); StartShore();
        Bouncing(size); Near(); StartEye(_meshes.Find(m => m.name == "Whole screen")); StartStir();

        var pg = new GameObject("Surroundings") { hideFlags = HideFlags.DontSave };
        pg.transform.SetParent(transform, false);
        // A camera, not a ReflectionProbe: the project's quality settings turn realtime probes off.
        _eye = pg.AddComponent<Camera>();
        _eye.enabled = false; if (dark > 0f) { _eye.clearFlags = CameraClearFlags.SolidColor; _eye.backgroundColor = Color.black; } _eye.nearClipPlane = 0.1f; _eye.farClipPlane = 1000f; _eye.allowHDR = true;
        _env = Cube(256); _sky = Cube(64); for (int i = 0; i < Mathf.Min(pools.Length, 2); i++) _poolEnv[i] = Cube(128);
        Capture(); _lit = Lit();
        Restart();
    }
    static Material Made(Shader s) => new Material(s) { hideFlags = HideFlags.HideAndDontSave };

    // Look at the surroundings again (after the light or the ground changed).
    // Water far outside the sphere would smear the shore over the open sea, so it mirrors a second capture with only the sky in it.
    public void Capture()
    {
        if (_eye == null) return;
        _turn = -1; _changed = false;
        void Look(Vector3 at, int layers, RenderTexture into) { _eye.transform.position = at; _eye.cullingMask = layers; if (_eye.RenderToCubemap(into)) into.GenerateMips(); }
        Look(_from, ~(1 << WaterLayer), _env); Look(_from, 0, _sky);
        for (int i = 0; i < 2; i++) if (_poolEnv[i] != null) Look(pools[i], ~(1 << WaterLayer), _poolEnv[i]);
    }

    // By itself, when the light has turned or somebody has dug: one side of one cube a frame, into a spare that then takes its place, so nobody waits for it.
    Vector3 _lampAt = Vector3.one * 1e6f;
    const float kRelook = 3f;   // s between two of these
    int _turn = -1; bool _changed; float _relookAt; Vector4 _lit; readonly RenderTexture[] _spare = new RenderTexture[4];
    static Vector4 Lit() { var s = RenderSettings.sun; if (s == null) return Vector4.zero; Vector3 d = s.transform.forward; return new Vector4(d.x, d.y, d.z, s.isActiveAndEnabled ? s.intensity * s.color.linear.grayscale : 0f); }
    void Relook()
    {
        if (_turn < 0)
        {
            if (Time.unscaledTime < _relookAt) return;
            Vector4 now = Lit(); var c = dark > 0f ? Camera.main : null; if (c != null && (c.transform.position - _lampAt).sqrMagnitude > 9f) { _lampAt = c.transform.position; _changed = true; }   // the lamp is carried about
            if (!_changed && Vector3.Angle(now, _lit) < 2f && Mathf.Abs(now.w - _lit.w) < 0.05f * Mathf.Max(_lit.w, 0.1f)) return;
            _lit = now; _changed = false; _turn = 0;
        }
        int k = _turn / 6, side = _turn % 6; var into = k == 0 ? _env : k == 1 ? _sky : _poolEnv[k - 2];
        if (into == null) { _turn = k >= 3 ? -1 : (k + 1) * 6; if (_turn < 0) _relookAt = Time.unscaledTime + kRelook; return; }
        if (_spare[k] == null) _spare[k] = Cube(into.width);
        _eye.transform.position = k < 2 ? _from : (Vector3)pools[k - 2]; _eye.cullingMask = k == 1 ? 0 : ~(1 << WaterLayer);
        if (!_eye.RenderToCubemap(_spare[k], 1 << side)) { _turn = -1; _relookAt = Time.unscaledTime + kRelook; return; }
        if (side == 5) { _spare[k].GenerateMips(); Graphics.CopyTexture(_spare[k], into); }
        if (++_turn == 24) { _turn = -1; _relookAt = Time.unscaledTime + kRelook; }
    }

    static RenderTexture Map(int size, RenderTextureFormat format, bool mips, bool byItself = true)
    {
        var t = new RenderTexture(size, size, 0, format, RenderTextureReadWrite.Linear)
            { useMipMap = mips, autoGenerateMips = mips && byItself, wrapMode = TextureWrapMode.Repeat, filterMode = mips ? FilterMode.Trilinear : FilterMode.Bilinear, anisoLevel = mips ? 8 : 0, hideFlags = HideFlags.HideAndDontSave };
        t.Create(); return t;
    }

    static void Blit(Texture from, RenderTexture to, Material with, int pass) { var was = RenderTexture.active; Graphics.Blit(from, to, with, pass); RenderTexture.active = was; }

    // The caustics' rays: a grid over one tile and a little of its neighbours, whose light falls in too.
    static Mesh Rays(int n)
    {
        var v = new Vector3[(n + 1) * (n + 1)]; var t = new int[n * n * 6];
        for (int j = 0, q = 0; j <= n; j++) for (int i = 0; i <= n; i++) v[q++] = new Vector3(-0.06f + 1.12f * i / n, -0.06f + 1.12f * j / n, 0f);
        for (int j = 0, k = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                int q = j * (n + 1) + i;
                t[k++] = q; t[k++] = q + n + 1; t[k++] = q + 1; t[k++] = q + 1; t[k++] = q + n + 1; t[k++] = q + n + 2;
            }
        return new Mesh { name = "Gems caustic rays", indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave, vertices = v, triangles = t };
    }

    static RenderTexture Cube(int size)
    {
        var t = new RenderTexture(size, size, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            { dimension = TextureDimension.Cube, useMipMap = true, autoGenerateMips = false, filterMode = FilterMode.Trilinear, hideFlags = HideFlags.HideAndDontSave };
        t.Create(); return t;
    }

    // New waves at once, instead of one by one as the old ones die.
    public void Restart()
    {
        _random = new System.Random(seed);
        _big = GemsWaves.Begin(waves, _random, false);
        _small = GemsWaves.Begin(waves, _random, true); Blow(0f); _lake = GemsWaves.Begin(_lakeLook, _random, false);
        Push();
    }

    // The water's height (m, world) over world (x, z), on the lower storey.
    public float HeightAt(Vector2 xz) { float l = LevelsAt(xz, out bool live).x; return Waved(xz, live ? l : _still(xz).level); }

    void Update()
    {
        if (_mat == null) return;
        Tick(paused ? 0f : Mathf.Min(Time.deltaTime, 0.1f)); if (!paused) Relook();
    }
    public void Tick(float dt)
    {
        bool rests = dt <= 0f && !_busy;
        if (dt > 0f) { Advance(dt); rests = StepRun(dt); StepBodies(dt); Slap(dt); if (rests) Pelt(dt); }
        if (rests) { Upload(); UploadStorey(); if (dt > 0f) Onward(); }
        Push(dt); _splash?.Show(_time);
    }

    // The sea's tiles follow the camera in steps of their finest edge, so that the vertices near it stay where they are in the world.
    void LateUpdate() => Follow(Camera.main, Time.deltaTime);
    public void Follow(Camera c, float dt = 0f)
    {
        if (c == null || _sea == null) return;
        Vector3 p = c.transform.position, had = _sea.position; _sea.position = new Vector3(Mathf.Round(p.x / _edge) * _edge, seaLevel, Mathf.Round(p.z / _edge) * _edge);
        FollowNear(p); HideTiles(p, _sea.position != had, dt); Eye(c, dt);
    }

    public void Advance(float dt)
    {
        _time += dt;
        Blow(dt); StepShore(dt); GemsWaves.Step(_big, waves, _random, false, dt); GemsWaves.Step(_lake, _lakeLook, _random, false, dt);
        GemsWaves.Step(_small, waves, _random, true, dt);
    }

    // Hand the waves to the GPU and draw this frame's maps; dt (s) is how much older the foam gets.
    public void Push(float dt = 0f)
    {
        _bunch = 0.0; _longest = 0f;
        for (int i = 0; i < _big.Length; i++)
        {
            ref var w = ref _big[i]; _longest = Mathf.Max(_longest, w.length); float k = GemsWaves.K(w.length), keep = w.Envelope(waves.fade), a = SeaLook.ampOverLen * w.length * keep;
            float qa = Mathf.Min(waves.steepness / (k * _big.Length) * keep, GemsWaves.MaxSideways * a);
            _a[i] = new Vector4(w.dir.x, w.dir.y, k, w.phase); _b[i] = new Vector4(a, qa, w.length, 0f); _d[i] = w.group;
            _bunch += 0.18 * k * qa * k * qa;   // the mean square of g sin: (0.55^2 + 0.45^2 / 4) / 2
        }
        for (int i = 0; i < _lake.Length; i++)
        {
            ref var w = ref _lake[i]; float k = GemsWaves.K(w.length), keep = w.Envelope(_lakeLook.fade), a = _lakeLook.ampOverLen * w.length * keep, qa = Mathf.Min(_lakeLook.steepness / (k * _lake.Length) * keep, GemsWaves.MaxSideways * a);
            _la[i] = new Vector4(w.dir.x, w.dir.y, k, w.phase); _lb[i] = new Vector4(a, qa, w.length, 0f); _ld[i] = w.group;
        }
        for (int i = 0; i < _small.Length; i++)
        {
            ref var w = ref _small[i];
            _s[i] = new Vector4(w.cycles.x, w.cycles.y, w.phase, kSmallShare * waves.rippleSharpness * GemsWaves.TwoPi * waves.rippleAmpOverLen * w.Envelope(waves.fade));
        }
        _normalsMat.SetVectorArray(kSmall, _s); _normalsMat.SetFloat(kSharp, waves.rippleSharpness);
        LookOut(dt); bool any = _seen || _lightSeen;
        if (any) Blit(null, _slopes, _normalsMat, 0);
        if (dt > 0f) { if (!restUnseen || _sight.Near(new Vector2(_sea.position.x, _sea.position.z), 0.5f * kStir * kStirCell + 1f)) { _stirRests = false; StepStir(dt); } else RestStir(); }
        // Never changes, but the Editor draws nothing with a shader it is still compiling: once at the start could leave it empty for good.
        if (_webAge++ % 60 == 0) Blit(null, _web, _foamMat, 0);
        _foamDue += dt;
        if (_foamDue > (_seen ? 0.032f : 0.099f) && _unseen < 20f) { StepFoam(Mathf.Min(_foamDue, 0.1f)); _foamDue = 0f; }   // 30 times a second: in that time it moves less than a texel. Out of sight 10 times, so that it is not stale when you look again; after 20 s not at all
        if (caustics > 0f && any) DrawCaustics();
        _bouncing = bounce > 0f && caustics > 0f && _lightSeen;
        if (_bouncing) { FillGround(_bounceMat); _bounceMat.SetTexture(kGround, _ground); _bounceMat.SetFloat(kBounce, bounce); }
        Fill(_mat); Fill(_patchMat); _patchMat.SetFloat(kStill, 1f); Fill(_nearMat); _nearMat.SetFloat(kStill, 2f); Fill(_fallMat); _fallMat.SetFloat(kStill, 1f);
        if (_overMat != null) { Fill(_overMat); FillStorey(_overMat); Fill(_overFallMat); FillStorey(_overFallMat); }
    }

    void Waves(Material m)
    {
        m.SetFloat(kWalls, slop); FillShore(m);
        m.SetVectorArray(kA, _a); m.SetVectorArray(kB, _b); m.SetVectorArray(kD, _d); m.SetVectorArray(kLa, _la); m.SetVectorArray(kLb, _lb); m.SetVectorArray(kLd, _ld); m.SetVector(kBlow, new Vector4(_blowTo.x, _blowTo.y, LakeGrowth, 0f));
        Place(m); m.SetTexture(kGround, _ground); m.SetVector(kFoamRect, _foamRect); m.SetVector(kFoamAt, new Vector4(landing.x, landing.y, _first == null ? landing.z : _first.Strength > 0.05f ? landing.z * Mathf.Sqrt(_first.Strength) : 0f, 0f));
        float a = waves.windAngle * Mathf.Deg2Rad; m.SetVector(kWind, new Vector4(Mathf.Cos(a), Mathf.Sin(a), _time, 0f));
        m.SetVector(kDepths, new Vector4(calmDepth, fullWaveDepth, opaqueDepth, fullReflectionDepth));
    }

    static readonly int kDark = Id("_GemsDark");
    void Place(Material m) { m.SetFloat(kDark, dark); m.SetFloat(kSea, seaLevel); m.SetVector(kRect, _groundRect); m.SetTexture(kLevels, _levels); m.SetTexture(kFlow, _flow); m.SetVector(kLip, lip); m.SetTexture(kStirMap, _stir[0]); m.SetVector(kStirRect, StirRect(_stirAt)); m.SetVector(kNear, _nearAt); }

    // The speed (m/s) of a breaking crest's foam: over half that of the middle wave.
    float CrestSpeed => 0.55f * Mathf.Sqrt(GemsWaves.Gravity * waves.medianLength / GemsWaves.TwoPi);

    void StepFoam(float dt)
    {
        Waves(_foamMat);
        // A crest foams when the water bunches up far more than it usually does: `usual` is the spread of that over all water, now.
        float usual = Mathf.Sqrt((float)_bunch), start = usual * Mathf.Lerp(3.2f, 0.8f, whitecaps);
        _foamMat.SetVector(kFoamStep, new Vector4(Mathf.Exp(-2f * dt / foamLife), dt, start, 1f / Mathf.Max(usual * 1.1f, 1e-4f)));
        float rough = Mathf.Clamp01((SeaLook.ampOverLen - 0.004f) / 0.01f);   // low waves do not break
        _foamMat.SetVector(kFoamMake, new Vector4(whitecaps > 0f ? rough : 0f, shoreFoam, CrestSpeed, foamDrift)); _foamMat.SetFloat(kStay, Mathf.Exp(-2f * dt / freshFoamLife));
        Blit(_foam[0], _foam[1], _foamMat, 1);
        (_foam[0], _foam[1]) = (_foam[1], _foam[0]);
    }

    int _causticTurn;
    void DrawCaustics()
    {
        _cmd.Clear();
        // One depth a frame: the shallow light, that dances fastest, every other frame, the two deeper ones in turn. All of them at the start.
        int now = _causticTurn % 4 == 1 ? 1 : _causticTurn % 4 == 3 ? 2 : 0; bool all = _causticTurn++ < 3;
        for (int i = 0; i < 9; i++)
        {
            int slice = i / 3; if (!all && slice != now) continue;
            if (i % 3 == 0) { _cmd.SetRenderTarget(_caustic, 0, CubemapFace.Unknown, slice); _cmd.ClearRenderTarget(false, true, Color.clear); }
            _causticMat[i].SetTexture(kSlopes, _slopes); _causticMat[i].SetFloat(kSpread, 1f + 0.5f * causticColour * (i % 3 - 1));   // red bends least, blue most
            _causticMat[i].SetVector(kCaustic, new Vector4(kCausticDepths[slice], waves.tileMetres, rippleStrength * causticFocus, slice));   // deeper: only the longer waves still gather light
            _cmd.DrawMesh(_rays[slice], Matrix4x4.identity, _causticMat[i], 0, 0);
        }
        _cmd.GenerateMips(_caustic);
        Graphics.ExecuteCommandBuffer(_cmd);
    }

    readonly Vector4[] _local = new Vector4[2];
    // Everything GemsWater.shader needs.
    void Fill(Material m)
    {
        Waves(m);
        m.SetVector(kTile, new Vector4(1f / Mathf.Max(waves.tileMetres, 0.1f), secondSample, rippleStrength, windPatches));
        Vector3 c = _from;
        m.SetVector(kProbe, new Vector4(c.x, c.y, c.z, correctMirror ? surroundingsRadius : 0f));
        for (int i = 0; i < 2; i++) _local[i] = _poolEnv[i] != null ? pools[i] : Vector4.zero;
        m.SetVectorArray(kLocal, _local); m.SetTexture(kEnv1, _poolEnv[0] != null ? _poolEnv[0] : _env); m.SetTexture(kEnv2, _poolEnv[1] != null ? _poolEnv[1] : _env);
        m.SetFloat(kWindy, Windy); m.SetFloat(kRestless, restless); m.SetVector(kFresh, freshColour.linear); m.SetFloat(kFreshCover, freshOpaqueDepth); m.SetFloat(kLongest, _longest);
        m.SetVector(kProbeInfo, new Vector4(surroundingsRadius, 6f, 4f, 0f));
        m.SetVector(kColour, waterColour.linear); m.SetVector(kAbsorb, absorb); m.SetFloat(kCrest, crestLight); m.SetFloat(kGlare, glare);
        m.SetFloat(kReflect, reflection); m.SetFloat(kView, (float)view);
        m.SetTexture(kSlopes, _slopes); m.SetTexture(kEnv, _env); m.SetTexture(kSky, _sky);
        m.SetTexture(kFoam, _foam[0]); m.SetTexture(kWeb, _web); m.SetVector(kFoamLook, new Vector4(foam, 1f / (0.45f * foamTile), CrestSpeed, foamDrift));
    }

    // The caustics, for the material of the ground under the water.
    public void FillGround(Material ground)
    {
        Place(ground); Above(ground, _storey != null && _storey.Any); ground.SetTexture(kCaustics, _caustic); ground.SetFloat(kTint, 1f + 1.6f * causticColour);
        ground.SetVector(kCausticLook, new Vector4(1f / Mathf.Max(waves.tileMetres, 0.1f), caustics, secondSample, _time));
    }

    // The light off the water, laid on the solid things before the water is drawn (GemsWaterSight.cs), and the triangle over the whole screen that the view under water uses.
    void Bouncing(float size)
    {
        _bounceMat = Made(causticMap);
        var mesh = new Mesh { name = "Whole screen", hideFlags = HideFlags.HideAndDontSave, vertices = new[] { new Vector3(-1f, -1f), new Vector3(-1f, 3f), new Vector3(3f, -1f) }, triangles = new[] { 0, 1, 2 } };
        mesh.bounds = new Bounds(new Vector3(middle.x, 0f, middle.y), new Vector3(size, 4000f, size)); _meshes.Add(mesh);
        _bouncePass = new BouncePass { material = _bounceMat, renderPassEvent = RenderPassEvent.BeforeRenderingTransparents, requiresIntermediateTexture = true };
    }

    // Do(0..n-1) on all cores. Threads of our own: long work on the thread pool has crashed Mono here before.
    public static void Rows(int n, Action<int> Do)
    {
        int next = -1; Exception wrong = null; var t = new System.Threading.Thread[Mathf.Clamp(Environment.ProcessorCount - 1, 1, 16)];
        for (int i = 0; i < t.Length; i++)
        {
            t[i] = new System.Threading.Thread(() => { try { for (int j; (j = System.Threading.Interlocked.Increment(ref next)) < n;) Do(j); } catch (Exception e) { wrong = e; } });
            t[i].Start();
        }
        foreach (var x in t) x.Join();
        if (wrong != null) throw wrong;
    }

    float[] Bake(float size, Func<Vector2, float> solid, out GemsStill[] stills, out int cells)
    {
        int n = Mathf.Clamp(Mathf.CeilToInt(size / 0.3f), 64, 1024); float x0 = middle.x - size * 0.5f, z0 = middle.y - size * 0.5f;
        var h = new Vector2[n * n]; var g = new float[n * n]; var s = new GemsStill[n * n];
        _still(middle);   // whatever it works out once, before the threads ask
        Rows(n, j =>
        {
            for (int i = 0; i < n; i++)
            {
                var p = new Vector2(x0 + (i + 0.5f) * size / n, z0 + (j + 0.5f) * size / n); int q = j * n + i;
                g[q] = _height(p); h[q] = new Vector2(g[q], Mathf.Max(g[q], solid(p))); s[q] = _still(p);
            }
        });
        var level = new Vector2[n * n]; var flow = new ushort[n * n * 4];
        for (int q = 0; q < s.Length; q++)
        {
            level[q] = new Vector2(s[q].level, s[q].upper);
            if (s[q].flow == Vector2.zero && s[q].steep == 0f) continue;
            flow[q * 4] = Mathf.FloatToHalf(s[q].flow.x); flow[q * 4 + 1] = Mathf.FloatToHalf(s[q].flow.y); flow[q * 4 + 2] = Mathf.FloatToHalf(s[q].steep);
        }
        _ground = Texture(n, TextureFormat.RGFloat, h); _levels = Texture(n, TextureFormat.RGFloat, level); _flow = Texture(n, TextureFormat.RGBAHalf, flow);
        _groundRect = new Vector4(x0, z0, 1f / size, 0f);
        Keep(n, size, h, level, flow, g); for (int q = 0; q < s.Length; q++) if (s[q].pond && !float.IsNaN(Bed(q))) _run.hold[q] = Bed(q); stills = s; cells = n; return g;
    }

    static Texture2D Texture<T>(int n, TextureFormat format, T[] data, bool final = true) where T : struct
    {
        var t = new Texture2D(n, n, format, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave };
        t.SetPixelData(data, 0); t.Apply(false, final); return t;
    }

    void Draw(string name, Transform under, Material mat, Vector3[] v, Vector2[] uv, int[] t, float raise = 0f)
    {
        var mesh = new Mesh { name = name, indexFormat = IndexFormat.UInt32, hideFlags = HideFlags.HideAndDontSave, vertices = v, uv = uv, triangles = t };
        mesh.RecalculateBounds(); var b = mesh.bounds; b.Expand(new Vector3(8f, 12f, 8f)); b.center += Vector3.up * raise; mesh.bounds = b;   // the waves move the vertices
        mesh.UploadMeshData(true); _meshes.Add(mesh);
        var go = new GameObject(name) { layer = WaterLayer, hideFlags = HideFlags.DontSave }; go.transform.SetParent(under, false);
        go.AddComponent<MeshFilter>().sharedMesh = mesh;
        var r = go.AddComponent<MeshRenderer>(); r.sharedMaterial = mat; r.shadowCastingMode = ShadowCastingMode.Off; r.lightProbeUsage = LightProbeUsage.Off;
    }

    // The sea: a square grid of lines that are `edge` apart round the camera and spread out beyond `fine`, cut into tiles the camera culls one by one.
    // uv.x is the longest edge at the vertex: waves too short for it stay flat (section 1.3.3), so nothing jumps as the grid follows the camera.
    void Tiles(float edge, float fine, float reach)
    {
        var half = new System.Collections.Generic.List<float> { 0f };
        for (float step = edge, x = 0f; x < reach; x += step, half.Add(Mathf.Min(x, reach)))
            if (x >= fine) step *= 1.1f;
        int m = half.Count - 1, n = 2 * m + 1; const int tiles = 6;
        var line = new float[n]; var wide = new float[n];
        for (int i = 0; i < n; i++) line[i] = i < m ? -half[m - i] : half[i - m];
        for (int i = 0; i < n; i++) wide[i] = Mathf.Max(i > 0 ? line[i] - line[i - 1] : 0f, i < n - 1 ? line[i + 1] - line[i] : 0f);
        for (int b = 0; b < tiles; b++)
            for (int a = 0; a < tiles; a++)
            {
                int i0 = a * (n - 1) / tiles, i1 = (a + 1) * (n - 1) / tiles, j0 = b * (n - 1) / tiles, j1 = (b + 1) * (n - 1) / tiles, w = i1 - i0 + 1, d = j1 - j0 + 1;
                var v = new Vector3[w * d]; var uv = new Vector2[v.Length]; var t = new int[(w - 1) * (d - 1) * 6];
                for (int j = 0, k = 0; j < d; j++)
                    for (int i = 0; i < w; i++)
                    {
                        int q = j * w + i; v[q] = new Vector3(line[i0 + i], 0f, line[j0 + j]); uv[q] = new Vector2(Mathf.Max(wide[i0 + i], wide[j0 + j]), 0f);
                        if (i == w - 1 || j == d - 1) continue;
                        t[k++] = q; t[k++] = q + w; t[k++] = q + 1; t[k++] = q + 1; t[k++] = q + w; t[k++] = q + w + 1;
                    }
                Draw("Sea tile", _sea, _mat, v, uv, t);
            }
    }

    // The inland water: cells only where a pool or a stream stands above the ground, on either storey, in blocks the camera can cull.
    void Patch(float[] ground, GemsStill[] s, int n, float size)
    {
        const int block = 80; float cell = size / n;
        for (int storey = 0; storey < 2; storey++)
            for (int by = 0; by < n - 1; by += block)
                for (int bx = 0; bx < n - 1; bx += block)
                {
                    var v = new System.Collections.Generic.List<Vector3>(); var uv = new System.Collections.Generic.List<Vector2>(); var t = new System.Collections.Generic.List<int>();
                    var at = new System.Collections.Generic.Dictionary<int, int>();
                    float Level(int q) => storey == 0 ? s[q].level : s[q].upper;
                    bool Wet(int q) => (storey == 1 || Level(q) - seaLevel > 0.005f || Level(q) - seaLevel < -0.02f) && Level(q) > ground[q] - 0.05f;
                    int Vertex(int q)
                    {
                        if (at.TryGetValue(q, out int k)) return k;
                        at.Add(q, k = v.Count); uv.Add(new Vector2(cell, storey));
                        v.Add(new Vector3(middle.x + (q % n + 0.5f) * cell - size * 0.5f, Level(q), middle.y + (q / n + 0.5f) * cell - size * 0.5f)); return k;
                    }
                    for (int j = by; j < Mathf.Min(by + block, n - 1); j++)
                        for (int i = bx; i < Mathf.Min(bx + block, n - 1); i++)
                        {
                            int q = j * n + i; if (!Wet(q) && !Wet(q + 1) && !Wet(q + n) && !Wet(q + n + 1)) continue;
                            int a = Vertex(q), b = Vertex(q + 1), c = Vertex(q + n), d = Vertex(q + n + 1);
                            t.Add(a); t.Add(c); t.Add(b); t.Add(b); t.Add(c); t.Add(d);
                        }
                    if (t.Count > 0) Draw(storey == 0 ? "Inland water" : "Upper water", transform, _patchMat, v.ToArray(), uv.ToArray(), t.ToArray());
                }
    }

    void Release()
    {
        Dismiss(); EndMove(); CloseStorey(); _storey = null; EndShore(); _worn.Clear(); _hits.Clear(); _bare0.Clear(); _showing = false;
        for (int i = transform.childCount - 1; i >= 0; i--) Kill(transform.GetChild(i).gameObject);
        foreach (var m in new[] { _slopes, _env, _sky, _web, _caustic, _foam[0], _foam[1], _poolEnv[0], _poolEnv[1], _spare[0], _spare[1], _spare[2], _spare[3] }) if (m != null) { m.Release(); Kill(m); }
        Kill(_ground); Kill(_levels); Kill(_flow); foreach (var m in _rays) Kill(m); Kill(_mat); Kill(_patchMat); Kill(_fallMat); Kill(_bounceMat); Kill(_normalsMat); Kill(_foamMat); foreach (var m in _causticMat) Kill(m);
        foreach (var m in _meshes) Kill(m); _meshes.Clear();
        ReleaseLive(); _cmd?.Release(); _cmd = null;
        _slopes = _env = _sky = _web = _caustic = _foam[0] = _foam[1] = _poolEnv[0] = _poolEnv[1] = _spare[0] = _spare[1] = _spare[2] = _spare[3] = null; _turn = -1; _ground = _levels = _flow = null;
        _mat = _patchMat = _fallMat = _normalsMat = _foamMat = null; _eye = null; _sea = null; _sight = null; _seaTiles = null; _depths = null; _bouncePass = null; _bouncing = false; _seen = _lightSeen = true; _unseen = _tilesDue = 0f;
    }
    static void Kill(UnityEngine.Object o) { if (o == null) return; if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }
    void OnDestroy() => Release();
}
