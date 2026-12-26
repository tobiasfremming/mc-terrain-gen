using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// One procedural shrub (procedural shrub plan, Task 3): builds a ShrubSpecies seed with ShrubBuild, uploads the branch
// table, leaf volumes and leaves, steps the wind every frame and draws the bark and the leaves with Shrub.shader in
// every pass. Self-contained: drop it on a GameObject with the species, the compute and both materials assigned
// (GrassLab places six in Task 4). Wind comes from the scene's WindField (none: the shrub stands still), trample from
// every enabled GrassBender within reach.
//
// Per frame (ShrubWind.compute):
//   CSStep       one thread group: segment springs, leaf-volume deformation springs, parents-first composition (one
//                pass per chain depth, group barriers between)
//   CSLeafClear / CSLeafCull   per leaf, like the grass: distance thinning per volume, frustum, Hi-Z occlusion against
//                the grass's pyramid (GrassHiZFeature.TryGet, read only), near / far LOD lists + a shadow-caster list
//                (frustum swept along the light, within the shadow distance); counts CopyBuffer'd into the args
//   draws        bark: one of three LOD meshes by distance, two over a short band with complementary dithers (both
//                cast, with the same dithers); leaves: near (18 verts) + far (10 verts) camera draws without shadows,
//                one ShadowsOnly draw of the casters (10 verts)
// The wind steps once per frame (LateUpdate); the leaf cull and the draws run per camera (beginCameraRendering, each draw
// bound to that camera by RenderParams.camera), so the Scene view and a second Game camera cull for their own view; a
// Scene view camera skips Hi-Z (the grass builds no pyramid for it). The A/B toggles (drawBark ... windStep,
// ExtraCameras) and the stats camera's counter copy serve GrassLab's measurement (shrub GPU system plan, Task 2). Plays only: there is no [ExecuteAlways], so the
// shrub draws nothing in Edit mode.
[DisallowMultipleComponent]
public class ShrubRenderer : MonoBehaviour
{
    [Header("Shrub")]
    public ShrubSpecies species;
    [Tooltip("Seed of this variant (species.variantSeeds holds the lab's six).")]
    public uint seed = 23u;
    // The world ground (height at world x, z) for a species with tipClearance > 0 (ground-aware tips, bramble plan
    // 2026-12-22 Task 2): read once at Build with this transform, so set it (and the transform) before enabling. The
    // cane tips are built to end tipClearance above it and the wind clamps segment ends to 0.5 x tipClearance above a
    // 4 x 4 grid of it. Null: the object's y = 0 plane. Ignored by species without tipClearance (the hazel).
    [System.NonSerialized] public System.Func<float, float, float> groundHeight;

    [Header("Rendering")]
    public ComputeShader windCompute;
    [Tooltip("Shrub.shader without keywords (Materials/ShrubBark.mat).")]
    public Material barkMaterial;
    [Tooltip("Shrub.shader with _SHRUB_LEAF (Materials/ShrubLeaf.mat).")]
    public Material leafMaterial;
    [Tooltip("Shrub.shader with _SHRUB_PART (Materials/ShrubPart.mat): the species' berries and flowers (bramble plan 2026-12-22 Task 3), culled, thinned and shadowed with the leaves. Empty, or a species without parts (the hazel): none drawn, no part buffers, no extra dispatch.")]
    public Material partMaterial;
    [Tooltip("Shrub.shader with _SHRUB_CORE (Materials/ShrubCore.mat): the volume cores of a species built with a leaf shell (shrub shell-core plan 2026-12-22; ShrubBuildSettings.shellInner > 0 and ShrubBuild.ShellCoreEnabled). Empty with a shell: the shell's leaves draw without their cores (a warning). No cores built: no core buffers, no extra dispatch.")]
    public Material coreMaterial;
    public ShadowCastingMode shadows = ShadowCastingMode.On;
    [Tooltip("Empty: every Game camera draws the shrub (each culls, thins and LODs for its own eye). Set: only this Game camera (the Scene view always draws).")]
    public Camera targetCamera;
    [Tooltip("Skip leaves behind last frame's depth (the grass's Hi-Z pyramid, when the camera has one).")]
    public bool occlusionCulling = true;
    [Tooltip("m: Hi-Z depth margin (as the grass's occlusionDepthMargin).")]
    public float occlusionDepthMargin = 0.05f;

    [Header("Wind")]
    [Tooltip("x the wind field's speed at the shrub (1 = the scene's wind).")]
    [Range(0f, 3f)] public float windScale = 1f;
    [Tooltip("Benders (GrassBender) push branches; their push x this.")]
    [Range(0f, 3f)] public float trampleScale = 1f;
    [Tooltip("m above a bender's foot over which its push fades out (a person pushes the low branches, not the top).")]
    public float trampleHeight = 1.4f;

    [Header("Leaf distance")]
    [Tooltip("m: volumes start thinning their leaves here...")]
    public float thinStart = 12f;
    [Tooltip("...and keep keepFar of them from here (kept leaves grow to keep the cover).")]
    public float thinEnd = 45f;
    [Range(0.05f, 1f)] public float keepFar = 0.35f;
    [Tooltip("m: volumes farther than this draw the 10-vertex leaf (no petiole, 3 rows).")]
    public float lodDistance = 14f;
    [Tooltip("m: shading flattens toward the volume normals between these.")]
    public Vector2 farShading = new Vector2(4f, 30f);
    [Tooltip("m: leaves turn toward the eye between these (fixed near, so they never swim when walked around).")]
    public Vector2 billboard = new Vector2(8f, 35f);
    [Tooltip("Clump cards (GPU trees Task 7b; a species built with clumpCards): the cards' thinning (start m, end m, keep fraction at the end); kept cards grow by 1 / sqrt(keep), at most 1.7.")]
    public Vector3 cardThin = new Vector3(ShrubTreeScale.CardThinStart, ShrubTreeScale.CardThinEnd, ShrubTreeScale.CardKeepFar);
    [Tooltip("Clump cards: the loose leaves' thinning over them (start, end, keep at the end; replaces thinStart / thinEnd / keepFar).")]
    public Vector3 looseLeafThin = new Vector3(ShrubTreeScale.LooseThinStart, ShrubTreeScale.LooseThinEnd, ShrubTreeScale.LooseKeepFar);
    [Tooltip("Clump cards: m from the eye within which the loose leaves cast shadows (the cards cast to the shadow distance).")]
    public float looseLeafShadowDistance = ShrubTreeScale.LooseShadowDistance;

    [Header("Bark LOD")]
    [Tooltip("m from the eye to the shrub's centre: LOD0 -> LOD1 (~1/3 triangles), LOD1 -> LOD2 (~1/10).")]
    public Vector2 barkLodDistances = new Vector2(10f, 24f);
    [Tooltip("m: width of the dithered cross-fade band around each switch.")]
    public float barkLodFade = 2f;

    [Tooltip("false: no wind step and no draws, but buffers and meshes stay (GrassLab's J toggles this, so there is no rebuild hitch).")]
    public bool drawEnabled = true;

    [Header("Debug")]
    [Tooltip("0 off, 1 colour by branch level (leaves green), 2 the wind response as heat.")]
    [Range(0, 2)] public int debugView;

    // A/B part toggles (shrub GPU system plan, Task 2; GrassLab keys 1-5): each removes one part's cost so the F4 sweep
    // can read it as a GPU ms delta. drawBark false: no bark RenderMesh. drawLeaves false: no leaf cull and no leaf draws.
    // leafShadows false: no ShadowsOnly leaf draw and the cull's shadow sweep is 0 (no caster list). barkShadows false:
    // the bark draws with shadowCastingMode Off. windStep false: one dt = 0 step (prev frames = current), then no CSStep
    // until it is back on (the pose stays frozen).
    [Header("A/B toggles (GrassLab 1-5)")]
    public bool drawBark = true;
    public bool drawLeaves = true;
    public bool leafShadows = true;
    public bool barkShadows = true;
    public bool windStep = true;
    // GrassLab key 6, for every shrub: false = only Game base cameras that render to the screen cull and draw (no Scene
    // view, no reflection / render-texture camera).
    public static bool ExtraCameras = true;
    [Tooltip("The camera whose cull the stats (ReadCounts, BarkVertsSubmitted) come from. Empty: whichever camera culled last.")]
    public Camera statsCamera;

    public ShrubData Data => _data;
    // Last frame's culling result (read back on demand only: ReadCounts), for the lab's stats.
    public int BarkLod0 => _barkLodA;
    // Stats camera, last frame: the vertex count of the bark LOD meshes drawn for it whose bounds pass its frustum.
    public int BarkVertsSubmitted { get; private set; }
    // Stats camera, last frame: bark meshes drawn with shadows on (0 or 1, 2 in a LOD cross-fade).
    public int BarkShadowCasters { get; private set; }
    // Last LateUpdate: whether CSStep ran, and the segments it stepped (0 when frozen or not drawn).
    public int SegmentsStepped { get; private set; }
    // Cameras that ran a shrub cull last frame (any shrub; each camera counted once).
    public static int CamerasCulled => s_culledFrame >= Time.frameCount - 1 ? s_culledCams.Count : 0;
    static readonly List<int> s_culledCams = new List<int>(4);
    static int s_culledFrame = -10;

    static void NoteCameraCulled(Camera cam)
    {
        int f = Time.frameCount;
        if (f != s_culledFrame) { s_culledFrame = f; s_culledCams.Clear(); }
        int id = cam.GetInstanceID();
        if (!s_culledCams.Contains(id)) s_culledCams.Add(id);
    }

    // GPU samplers around this renderer's compute (shrub GPU system plan, Task 1; GrassLabPerf reads their Recorders):
    // the wind step (LateUpdate, Graphics.ExecuteCommandBuffer) and the per-camera leaf cull (OnBeginCamera,
    // ctx.ExecuteCommandBuffer before the draws). Every shrub records into the same two (one total per frame);
    // ShrubSystem reuses the names.
    public const string WindSamplerName = "Shrub.Wind", CullSamplerName = "Shrub.Cull";
    static CustomSampler s_windSampler, s_cullSampler;
    static CustomSampler WindSampler => s_windSampler ??= CustomSampler.Create(WindSamplerName, true);
    static CustomSampler CullSampler => s_cullSampler ??= CustomSampler.Create(CullSamplerName, true);

    const int SegStateStride = 48, SegFrameStride = 96, VolStateStride = 96;
    const int NearIndexCount = 63, FarIndexCount = 30;
    public const int PartIndexCount = 30;   // a berry / flower card: 8 body triangles (vertices 0-8) + 2 stalk (9-12)
    const int MaxBenders = 8, CounterWords = 17;   // 15 args words (3 x 5) + 2 stats; _args is the same size (CopyBuffer)

    ShrubData _data;
    bool _ownsData;                 // false: _data is lent (SetShared), its meshes are its owner's to destroy
    ShrubData _shared;              // SetShared: used instead of a build while species / seed are the ones it was built for
    ShrubSpecies _sharedSpecies;
    GraphicsBuffer _segments, _depthStart, _segState, _segFrames, _volumes, _volState, _leaves, _visible, _counters, _args, _leafIndices;
    GraphicsBuffer _lobes;   // Task 7h: the crown-normal centre per volume (ShrubData.VolumeLobes; zeros = none)
    GraphicsBuffer _statsCounters;   // the stats camera's copy of _counters (same size), read by ReadCounts
    // berries and flowers (partMaterial + ShrubData.Parts): their records, visible lists (near | far | shadow, as the
    // leaves'), 17 counter words + the same-size args (CopyBuffer), the card index buffer, the stats copy
    GraphicsBuffer _parts, _partVisible, _partCounters, _partArgs, _partIndices, _statsPartCounters;
    MaterialPropertyBlock _mpbPartNear, _mpbPartFar, _mpbPartShadow;
    // volume cores (coreMaterial + ShrubData.Cores; shrub shell-core plan 2026-12-22): records, binding words, visible
    // lists (near | far | shadow), 17 counter words + the same-size args, the core index buffer (near 240 | far 144)
    GraphicsBuffer _cores, _coreBind, _coreVisible, _coreCounters, _coreArgs, _coreIndices;
    MaterialPropertyBlock _mpbCoreNear, _mpbCoreFar, _mpbCoreShadow;
    readonly int[] _i4Core = new int[4], _i4Card = new int[4];
    // clump cards (ShrubData.Cards; GPU trees Task 7b): records, visible lists (near | far | shadow), 17 counter words +
    // the same-size args; drawn with leafMaterial and the leaf index buffer. _cardBounds: their rest box (object space).
    GraphicsBuffer _cards, _cardVisible, _cardCounters, _cardArgs;
    MaterialPropertyBlock _mpbCardNear, _mpbCardFar, _mpbCardShadow;
    Bounds _cardBounds;
    bool _windFrozen;                // windStep is off and the frozen (dt = 0) step has run
    CommandBuffer _windCmd, _cullCmd;   // reused every frame (Step, Cull)
    MaterialPropertyBlock _mpbNear, _mpbFar, _mpbShadow, _mpbBarkA, _mpbBarkB;
    int _kStep = -1, _kClear = -1, _kCull = -1;
    bool _reset = true;
    bool _freezeNext;   // the first step after drawEnabled comes back: dt = 0 (prev frames = current, no stale motion)
    // this frame's draw state (LateUpdate), used by every camera's OnBeginCamera
    Matrix4x4 _drawO2W, _drawW2O, _drawPrevO2W;
    Bounds _drawBounds;
    bool _hasFrame;
    int _barkLodA;
    readonly Vector4[] _benders = new Vector4[MaxBenders * 2];
    readonly Vector4[] _benderY = new Vector4[MaxBenders];
    readonly Plane[] _planes = new Plane[6];
    readonly Vector4[] _planeVec = new Vector4[6];
    readonly Vector4[] _noMips = new Vector4[GrassHiZCpu.MaxMips];
    ShrubSpecies _builtSpecies;
    uint _builtSeed;
    Vector4[] _ground;     // ShrubGround.Grid (object space) for the tip clamp
    float _groundLift;     // 0.5 x tipClearance; 0 = no clamp (the hazel)

    static readonly int
        kSegments = Shader.PropertyToID("_Segments"), kDepthStart = Shader.PropertyToID("_DepthStart"),
        kSegState = Shader.PropertyToID("_SegState"), kSegFrames = Shader.PropertyToID("_SegFrames"),
        kSegFramesRO = Shader.PropertyToID("_SegFramesRO"),
        kVolumes = Shader.PropertyToID("_Volumes"), kVolState = Shader.PropertyToID("_VolState"), kLobes = Shader.PropertyToID("_ShrubLobes"),
        kLeaves = Shader.PropertyToID("_Leaves"), kVisible = Shader.PropertyToID("_VisibleLeaves"),
        kCounters = Shader.PropertyToID("_LeafCounters"),
        kSegCount = Shader.PropertyToID("_SegCount"), kDepthCount = Shader.PropertyToID("_DepthCount"),
        kVolCount = Shader.PropertyToID("_VolCount"), kLeafCount = Shader.PropertyToID("_LeafCount"),
        kStep = Shader.PropertyToID("_Step"), kO2W = Shader.PropertyToID("_ShrubO2W"), kW2O = Shader.PropertyToID("_ShrubW2O"),
        kO2WPrev = Shader.PropertyToID("_ShrubO2WPrev"), kBenders = Shader.PropertyToID("_ShrubBenders"),
        kBenderY = Shader.PropertyToID("_ShrubBenderY"), kBenderCount = Shader.PropertyToID("_ShrubBenderCount"),
        kEye = Shader.PropertyToID("_ShrubEye"), kEyeObj = Shader.PropertyToID("_ShrubEyeObj"),
        kThin = Shader.PropertyToID("_ShrubThin"), kShade = Shader.PropertyToID("_ShrubShade"),
        kIndexCounts = Shader.PropertyToID("_LeafIndexCounts"), kShrubLeafCount = Shader.PropertyToID("_ShrubLeafCount"),
        kLeafRegion = Shader.PropertyToID("_ShrubLeafRegion"), kLodFade = Shader.PropertyToID("_ShrubLodFade"),
        kFrustum = Shader.PropertyToID("_ShrubFrustum"), kShadowSweep = Shader.PropertyToID("_ShrubShadowSweep"),
        kShadowDist = Shader.PropertyToID("_ShrubShadowDist"),
        kHiZ = Shader.PropertyToID("_ShrubHiZ"), kHiZViewProj = Shader.PropertyToID("_ShrubHiZViewProj"),
        kHiZSize = Shader.PropertyToID("_ShrubHiZSize"), kHiZMips = Shader.PropertyToID("_ShrubHiZMips"),
        kHiZParams = Shader.PropertyToID("_ShrubHiZParams"), kHiZCamFwd = Shader.PropertyToID("_ShrubHiZCamFwd"),
        kDebug = Shader.PropertyToID("_ShrubDebug"),
        kWindTex = Shader.PropertyToID("_WindTex"), kWindOrigin = Shader.PropertyToID("_WindOrigin"),
        kWindGlobal = Shader.PropertyToID("_WindGlobal"), kWindSwayTime = Shader.PropertyToID("_WindSwayTime"),
        kBarkTile = Shader.PropertyToID("_BarkTile"), kBarkTint = Shader.PropertyToID("_BarkTint"),
        kYoungTint = Shader.PropertyToID("_YoungBarkTint"), kLeafTop = Shader.PropertyToID("_LeafTop"),
        kLeafUnder = Shader.PropertyToID("_LeafUnder"), kLeafAutumn = Shader.PropertyToID("_LeafAutumn"),
        kTranslucency = Shader.PropertyToID("_Translucency"), kYellow = Shader.PropertyToID("_YellowFrac"),
        kDamage = Shader.PropertyToID("_DamageFrac"), kWidth = Shader.PropertyToID("_WidthRatio"),
        kTeeth = Shader.PropertyToID("_Teeth"),
        kGround = Shader.PropertyToID("_ShrubGround"), kGroundLift = Shader.PropertyToID("_ShrubGroundLift"),
        kWindBend = Shader.PropertyToID("_ShrubWindBend"), kWindHz = Shader.PropertyToID("_ShrubWindHz"),
        kWindTurb = Shader.PropertyToID("_ShrubWindTurb"), kWindResp = Shader.PropertyToID("_ShrubWindResp"),
        kShParts = Shader.PropertyToID("_ShrubParts"),
        kCoreCull = Shader.PropertyToID("_ShrubCoreCull"), kShCores = Shader.PropertyToID("_ShrubCores"),
        kShCoreBind = Shader.PropertyToID("_ShrubCoreBind"), kShCoreFade = Shader.PropertyToID("_ShrubCoreFade"),
        kShCoreLook = Shader.PropertyToID("_ShrubCoreLook");

    // Rebuilds with another species / seed (Task 4's lab calls this, or set the fields before enabling).
    public void Rebuild(ShrubSpecies sp, uint s)
    {
        _shared = null; _sharedSpecies = null;
        species = sp;
        seed = s;
        Release();
        if (isActiveAndEnabled) Build();
    }

    // Copies a system's wind, leaf-distance, bark-LOD and occlusion knobs (e.g. ShrubSystemSettings.TreeScale(), GPU trees
    // plan Task 10) so the F3 per-renderer baseline draws a tree like its system. Call before OnEnable builds; the fields
    // are read per frame, so a later call takes effect on the next frame too. Pool, capacities, shadows, layer: system only.
    public void ApplySettings(ShrubSystemSettings s)
    {
        if (s == null) return;
        windScale = s.windScale; trampleScale = s.trampleScale; trampleHeight = s.trampleHeight;
        thinStart = s.thinStart; thinEnd = s.thinEnd; keepFar = s.keepFar; lodDistance = s.lodDistance;
        farShading = s.farShading; billboard = s.billboard;
        cardThin = s.cardThin; looseLeafThin = s.looseLeafThin; looseLeafShadowDistance = s.looseLeafShadowDistance;
        barkLodDistances = s.barkLodDistances; barkLodFade = s.barkLodFade;
        occlusionDepthMargin = s.occlusionDepthMargin;
    }

    // GPU trees plan Task 7e: draw an already built ShrubData (the same species' build for seed d.Seed, e.g. a ShrubSystem
    // variant) instead of building it again. Lent, not given: Release never destroys its meshes, the owner (the system's
    // Dispose) does, so the owner must outlive this renderer's drawing. Ignored for a build with its own ground
    // (tipClearance > 0: it is built for this renderer's transform) and once species or seed change (a normal build).
    // Call before OnEnable builds.
    public void SetShared(ShrubSpecies sp, ShrubData d)
    {
        _shared = d; _sharedSpecies = d != null ? sp : null;
    }

    void OnEnable()
    {
        Build();
        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
    }

    void OnDisable()
    {
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        Release();
    }

    void OnValidate()
    {
        // a species or seed change in the inspector rebuilds on the next frame (never mid-validate)
        if (_data != null && (species != _builtSpecies || seed != _builtSeed)) _builtSpecies = null;
    }

    void Build()
    {
        if (_data != null) return;
        if (species == null || species.grammar == null) { Debug.LogWarning($"ShrubRenderer {name}: no species / grammar", this); return; }
        if (windCompute == null || barkMaterial == null || leafMaterial == null)
        {
            Debug.LogWarning($"ShrubRenderer {name}: assign windCompute, barkMaterial and leafMaterial", this);
            return;
        }
        if (!leafMaterial.IsKeywordEnabled("_SHRUB_LEAF") && !leafMaterial.IsKeywordEnabled("_SHRUB_TREELEAF"))
            Debug.LogWarning($"ShrubRenderer {name}: leafMaterial has no _SHRUB_LEAF keyword (its leaves draw as bark)", this);
        if (species.UsesTreeLeaf != leafMaterial.IsKeywordEnabled("_SHRUB_TREELEAF"))
            Debug.LogWarning($"ShrubRenderer {name}: species leafShape {species.leafShape} wants " + (species.UsesTreeLeaf ? "Materials/TreeLeaf.mat (_SHRUB_TREELEAF)" : "Materials/ShrubLeaf.mat (_SHRUB_LEAF)"), this);
        float clearance = species.build != null && species.build.rootCaneTips ? species.build.tipClearance : 0f;
        System.Func<float, float, float> groundObj = null;
        if (clearance > 0f)
            groundObj = ShrubGround.ObjectGround(groundHeight, transform.position, transform.rotation, transform.lossyScale.x);
        bool shared = _shared != null && clearance <= 0f && _sharedSpecies == species && _shared.Seed == seed;
        _data = shared ? _shared : ShrubBuild.Build(species, seed, groundObj);
        _ownsData = !shared;
        _groundLift = clearance > 0f ? 0.5f * clearance : 0f;
        _ground ??= new Vector4[ShrubGround.Grid.Float4s];
        if (_groundLift > 0f && _data != null && _data.Segments != null)
        {
            ShrubGround.Footprint(_data, 0.5f, out Vector2 fmin, out Vector2 fmax);
            ShrubGround.Grid.Build(groundObj, fmin, fmax).CopyTo(_ground, 0);
        }
        _builtSpecies = species;
        _builtSeed = seed;
        if (_data == null || _data.Segments == null || _data.Segments.Length == 0) { _data = null; return; }

        int n = _data.Segments.Length, nv = Mathf.Max(1, _data.Volumes.Length), nl = Mathf.Max(1, _data.Leaves.Length);
        _segments = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, ShrubSegment.Stride);
        _segments.SetData(_data.Segments);
        _depthStart = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _data.DepthStart.Length, 4);
        _depthStart.SetData(_data.DepthStart);

        // spring state with each segment's volume ownership (the CPU mirror's ShrubWindModel.SegmentVolumes)
        ShrubWindModel.SegmentVolumes(_data, out int[] segVol, out float[] segDist);
        var st = new Vector4[n * 3];
        for (int i = 0; i < n; i++) st[3 * i + 2] = new Vector4(segVol[i], segDist[i], 0f, 0f);
        _segState = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, SegStateStride);
        _segState.SetData(st);
        // frames start at the rest pose (CSStep's reset reads them for the volumes' attach points)
        var fr = new Vector4[n * 6];
        var qi = new Vector4(0f, 0f, 0f, 1f);
        for (int i = 0; i < n; i++)
        {
            Vector3 p = _data.Segments[i].Pivot;
            fr[6 * i + 0] = qi; fr[6 * i + 1] = qi; fr[6 * i + 2] = p;
            fr[6 * i + 3] = qi; fr[6 * i + 4] = qi; fr[6 * i + 5] = p;
        }
        _segFrames = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, SegFrameStride);
        _segFrames.SetData(fr);

        _volumes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nv, ShrubLeafVolume.Stride);
        _volumes.SetData(_data.Volumes.Length > 0 ? _data.Volumes : new ShrubLeafVolume[1]);
        _lobes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nv, 16);
        _lobes.SetData(ShrubLeafLod.PackLobes(new[] { _data }));
        _volState = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nv, VolStateStride);
        _volState.SetData(new Vector4[nv * 6]);
        _leaves = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nl, ShrubLeaf.Stride);
        _leaves.SetData(_data.Leaves.Length > 0 ? _data.Leaves : new ShrubLeaf[1]);
        _visible = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3 * nl, 4);
        _counters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, CounterWords, 4);
        // CopyBuffer needs equal sizes: the args buffer mirrors all 17 counter words (the last 2 are never read as args)
        _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
        _args.SetData(new uint[CounterWords]);
        _statsCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
        _statsCounters.SetData(new uint[CounterWords]);
        _leafIndices = new GraphicsBuffer(GraphicsBuffer.Target.Index, NearIndexCount + FarIndexCount, 2);
        _leafIndices.SetData(LeafIndices());

        if (_data.Parts.Length > 0 && partMaterial != null)
        {
            if (!partMaterial.IsKeywordEnabled("_SHRUB_PART"))
                Debug.LogWarning($"ShrubRenderer {name}: partMaterial has no _SHRUB_PART keyword (Materials/ShrubPart.mat)", this);
            int np = _data.Parts.Length;
            _parts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, np, ShrubPart.Stride);
            _parts.SetData(_data.Parts);
            _partVisible = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3 * np, 4);
            _partCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, CounterWords, 4);
            _partArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
            _partArgs.SetData(new uint[CounterWords]);
            _statsPartCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
            _statsPartCounters.SetData(new uint[CounterWords]);
            _partIndices = new GraphicsBuffer(GraphicsBuffer.Target.Index, PartIndexCount, 2);
            _partIndices.SetData(PartIndices());
            _mpbPartNear = new MaterialPropertyBlock(); _mpbPartFar = new MaterialPropertyBlock(); _mpbPartShadow = new MaterialPropertyBlock();
        }

        if (Cores.Length > 0 && coreMaterial == null)
            Debug.LogWarning($"ShrubRenderer {name}: the species is built with a leaf shell but coreMaterial is empty (Materials/ShrubCore.mat): its cores are not drawn", this);
        if (Cores.Length > 0 && coreMaterial != null)
        {
            if (!coreMaterial.IsKeywordEnabled("_SHRUB_CORE"))
                Debug.LogWarning($"ShrubRenderer {name}: coreMaterial has no _SHRUB_CORE keyword (Materials/ShrubCore.mat)", this);
            int nc = Cores.Length;
            _cores = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nc, ShrubLeaf.Stride);
            _cores.SetData(Cores);
            _coreBind = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _data.CoreBind.Length, 4);
            _coreBind.SetData(_data.CoreBind);
            _coreVisible = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3 * nc, 4);
            _coreCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, CounterWords, 4);
            _coreArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
            _coreArgs.SetData(new uint[CounterWords]);
            _coreIndices = new GraphicsBuffer(GraphicsBuffer.Target.Index, ShrubCore.NearIndexCount + ShrubCore.FarIndexCount, 2);
            _coreIndices.SetData(ShrubCore.Indices());
            _mpbCoreNear = new MaterialPropertyBlock(); _mpbCoreFar = new MaterialPropertyBlock(); _mpbCoreShadow = new MaterialPropertyBlock();
        }

        if (_data.Cards.Length > 0)
        {
            int nk = _data.Cards.Length;
            _cards = new GraphicsBuffer(GraphicsBuffer.Target.Structured, nk, ShrubLeaf.Stride);
            _cards.SetData(_data.Cards);
            _cardVisible = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3 * nk, 4);
            _cardCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, CounterWords, 4);
            _cardArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
            _cardArgs.SetData(new uint[CounterWords]);
            _mpbCardNear = new MaterialPropertyBlock(); _mpbCardFar = new MaterialPropertyBlock(); _mpbCardShadow = new MaterialPropertyBlock();
            ShrubSystemCpu.RestBounds(_data, out Vector3 bc, out Vector3 be);
            _cardBounds = new Bounds(bc, 2f * be);
        }

        _kStep = windCompute.FindKernel("CSStep");
        _kClear = windCompute.FindKernel("CSLeafClear");
        _kCull = windCompute.FindKernel("CSLeafCull");
        _mpbNear = new MaterialPropertyBlock(); _mpbFar = new MaterialPropertyBlock(); _mpbShadow = new MaterialPropertyBlock();
        _mpbBarkA = new MaterialPropertyBlock(); _mpbBarkB = new MaterialPropertyBlock();
        _reset = true;
        _freezeNext = false;
        _windFrozen = false;
        _hasFrame = false;
    }

    void Release()
    {
        _countsGen++; _countsPending = false; _countsCache = null;
        void R(ref GraphicsBuffer b) { b?.Release(); b = null; }
        R(ref _segments); R(ref _depthStart); R(ref _segState); R(ref _segFrames); R(ref _volumes); R(ref _lobes); R(ref _volState);
        R(ref _leaves); R(ref _visible); R(ref _counters); R(ref _args); R(ref _leafIndices); R(ref _statsCounters);
        R(ref _parts); R(ref _partVisible); R(ref _partCounters); R(ref _partArgs); R(ref _partIndices); R(ref _statsPartCounters);
        R(ref _cores); R(ref _coreBind); R(ref _coreVisible); R(ref _coreCounters); R(ref _coreArgs); R(ref _coreIndices);
        R(ref _cards); R(ref _cardVisible); R(ref _cardCounters); R(ref _cardArgs);
        _partCountsCache = null; _partCountsPending = false;
        BarkVertsSubmitted = 0; BarkShadowCasters = 0; SegmentsStepped = 0;
        _windCmd?.Release(); _windCmd = null;
        _cullCmd?.Release(); _cullCmd = null;
        if (_data != null && _ownsData)
        {
            DestroyMesh(_data.Bark);
            if (_data.BarkLods != null) foreach (var m in _data.BarkLods) DestroyMesh(m);
        }
        _data = null;
        _ownsData = false;
    }

    static void DestroyMesh(Mesh m)
    {
        if (m == null) return;
        if (Application.isPlaying) Destroy(m); else DestroyImmediate(m);
    }

    // The leaf strip triangles (Shrub.shader, ShrubLeafVertexXY): near 21 triangles over vertex ids 0..17, far 10 over 32..41.
    public static ushort[] LeafIndices()
    {
        var idx = new List<ushort>(NearIndexCount + FarIndexCount);
        void T(int a, int b, int c) { idx.Add((ushort)a); idx.Add((ushort)b); idx.Add((ushort)c); }
        // petiole: base pair 0, 1 into row 0 (2 left, 3 midrib, 4 right)
        T(0, 1, 3); T(0, 3, 2); T(1, 4, 3);
        for (int r = 0; r < 4; r++)
        {
            int a = 2 + 3 * r, b = a + 3;
            T(a, a + 1, b + 1); T(a, b + 1, b); T(a + 1, a + 2, b + 2); T(a + 1, b + 2, b + 1);
        }
        T(14, 15, 17); T(15, 16, 17);
        for (int r = 0; r < 2; r++)
        {
            int a = 32 + 3 * r, b = a + 3;
            T(a, a + 1, b + 1); T(a, b + 1, b); T(a + 1, a + 2, b + 2); T(a + 1, b + 2, b + 1);
        }
        T(38, 39, 41); T(39, 40, 41);
        return idx.ToArray();
    }

    // The berry / flower card (Shrub.shader _SHRUB_PART): an octagon fan around vertex 0 (1-8), the stalk ribbon 9-12.
    public static ushort[] PartIndices()
    {
        var idx = new ushort[PartIndexCount];
        for (int k = 0; k < 8; k++) { idx[3 * k] = 0; idx[3 * k + 1] = (ushort)(1 + k); idx[3 * k + 2] = (ushort)(1 + (k + 1) % 8); }
        idx[24] = 9; idx[25] = 10; idx[26] = 11;
        idx[27] = 10; idx[28] = 12; idx[29] = 11;
        return idx;
    }

    bool PartsActive => _parts != null && partMaterial != null;
    // Built with a leaf shell (cores in the data): the species' core thinning / takeover / shadow thinning apply (also
    // when the core material is missing), and the cores draw when they have a material.
    ShrubLeaf[] Cores => _data.Blobs ? System.Array.Empty<ShrubLeaf>() : _data.Cores;   // leaf blobs are ShrubSystem's only: here the leaves stay
    bool ShellOn => _data != null && Cores.Length > 0;
    bool CoresActive => _cores != null && coreMaterial != null;
    bool CardsActive => _cards != null;

    void LateUpdate()
    {
        if (_data != null && _builtSpecies == null) { Release(); Build(); }   // inspector change
        if (_data == null || _segments == null) return;
        if (!drawEnabled) { _hasFrame = false; _freezeNext = true; SegmentsStepped = 0; return; }   // OnBeginCamera needs _hasFrame
        Matrix4x4 o2w = transform.localToWorldMatrix, w2o = transform.worldToLocalMatrix;
        _drawPrevO2W = _hasFrame ? _drawO2W : o2w;   // the matrix the last frame drew with (motion vectors)
        _drawO2W = o2w;
        _drawW2O = w2o;
        _hasFrame = true;

        // the farthest the wind can carry a tip (composed bends up to ~2 rad at the top): Expand grows the size, so this is 1 x reach on every side
        Bounds lb = _data.Bounds;
        if (CardsActive) lb.Encapsulate(_cardBounds);   // a card's corner can stand past its volume
        float reach = 0.35f * _data.Height + 0.5f + Mathf.Max(0f, _data.BarkPad);   // + the bark displacement (Task 7i)
        lb.Expand(2f * reach);
        _drawBounds = TransformBounds(o2w, lb);
        // windStep off (key 5): one frozen step on the transition (dt = 0: every Prev = now, so no stale motion
        // vectors), then none until it is back on. A drawEnabled resume while frozen takes the frozen step again.
        if (windStep || !_windFrozen || _freezeNext)
        {
            if (!windStep) _freezeNext = true;
            Step(o2w, w2o);
            _windFrozen = !windStep;
            SegmentsStepped = _data.Segments.Length;
        }
        else SegmentsStepped = 0;
    }

    // Per camera: cull the leaves for this view and draw (the wind already stepped this frame).
    void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
    {
        if (_data == null || _segments == null || !_hasFrame || cam == null) return;
        bool scene = cam.cameraType == CameraType.SceneView;
        if (!scene && cam.cameraType != CameraType.Game) return;   // previews, reflection probes
        if (!ExtraCameras && !IsBaseScreenCamera(cam)) return;     // key 6 off: no Scene view, reflection or RT camera
        if (!scene && targetCamera != null && cam != targetCamera) return;
        if ((cam.cullingMask & (1 << gameObject.layer)) == 0) return;
        // F2 freeze cull: the frozen camera keeps its eye (cull, thinning, LOD) and planes; every other camera is live.
        Vector3 eye = PlantCullFreeze.CullEye(cam, cam.transform.position);
        bool stats = statsCamera == null || cam == statsCamera;
        PlantCullFreeze.CullPlanes(cam, _planes);
        NoteCameraCulled(cam);   // counts the camera this shrub culls and draws for, leaves on or off
        if (drawLeaves)
        {
            var cmd = _cullCmd ??= new CommandBuffer { name = CullSamplerName + " cmd" };   // not the sampler's name
            cmd.Clear();
            cmd.BeginSample(CullSampler);
            Cull(cmd, cam, eye, _drawBounds, !scene);
            cmd.EndSample(CullSampler);
            if (stats) cmd.CopyBuffer(_counters, _statsCounters);   // this camera's counts for ReadCounts
            if (stats && PartsActive) cmd.CopyBuffer(_partCounters, _statsPartCounters);
            ctx.ExecuteCommandBuffer(cmd);   // runs in this camera's submit, before its passes draw the leaves
            cmd.Clear();
        }
        Draw(cam, eye, _drawO2W, _drawW2O, _drawBounds, stats, PlantCullFreeze.IsFrozen(cam));
    }

    // A Game camera that renders to the screen as a base camera (not an overlay, not into a render texture such as the
    // water's planar reflection).
    static bool IsBaseScreenCamera(Camera cam)
    {
        if (cam.cameraType != CameraType.Game || cam.targetTexture != null) return false;
        return !cam.TryGetComponent<UniversalAdditionalCameraData>(out var data) || data.renderType == CameraRenderType.Base;
    }

    void Step(Matrix4x4 o2w, Matrix4x4 w2o)
    {
        var cs = windCompute;
        var cmd = _windCmd ??= new CommandBuffer { name = WindSamplerName + " cmd" };   // not the sampler's name
        cmd.Clear();
        cmd.BeginSample(WindSampler);
        int n = _data.Segments.Length;
        // resuming after drawEnabled was off: one frozen step (no reset) so every Prev (frames, volume wind) = now
        float dt = Application.isPlaying && !_freezeNext ? Time.deltaTime : 0f;
        _freezeNext = false;
        Vector4 sway = Shader.GetGlobalVector(kWindSwayTime);
        Texture windTex = Shader.GetGlobalTexture(kWindTex);
        Vector4 windOrigin = Shader.GetGlobalVector(kWindOrigin);
        if (windTex == null) { windTex = Texture2D.blackTexture; windOrigin = Vector4.zero; }

        cmd.SetComputeIntParam(cs, kSegCount, n);
        cmd.SetComputeIntParam(cs, kDepthCount, _data.DepthStart.Length - 1);
        cmd.SetComputeIntParam(cs, kVolCount, _data.Volumes.Length);
        cmd.SetComputeIntParam(cs, kLeafCount, _data.Leaves.Length);
        cmd.SetComputeVectorParam(cs, kStep, new Vector4(dt, _reset ? 1f : 0f, windScale, sway.x));
        cmd.SetComputeMatrixParam(cs, kO2W, o2w);
        cmd.SetComputeMatrixParam(cs, kW2O, w2o);
        cmd.SetComputeVectorParam(cs, kWindOrigin, windOrigin);
        cmd.SetComputeVectorParam(cs, kWindGlobal, Shader.GetGlobalVector(kWindGlobal));
        int nb = GatherBenders();
        cmd.SetComputeVectorArrayParam(cs, kBenders, _benders);
        cmd.SetComputeVectorArrayParam(cs, kBenderY, _benderY);
        cmd.SetComputeIntParam(cs, kBenderCount, nb);
        // every renderer sets both (the compute asset is shared by the hazels and the brambles): 0 = no tip clamp
        cmd.SetComputeFloatParam(cs, kGroundLift, _groundLift);
        if (_groundLift > 0f) cmd.SetComputeVectorArrayParam(cs, kGround, _ground);
        // and the species' wind response (bramble wind pass 2026-12-22): 0, 0 = the shared constants (the hazel)
        _data.Wind.Uniforms(out Vector4 windBend, out Vector4 windHz, out Vector4 windTurb, out Vector4 windResp);
        cmd.SetComputeVectorParam(cs, kWindBend, windBend);
        cmd.SetComputeVectorParam(cs, kWindHz, windHz);
        cmd.SetComputeVectorParam(cs, kWindTurb, windTurb);
        cmd.SetComputeVectorParam(cs, kWindResp, windResp);

        cmd.SetComputeTextureParam(cs, _kStep, kWindTex, windTex);
        cmd.SetComputeBufferParam(cs, _kStep, kSegments, _segments);
        cmd.SetComputeBufferParam(cs, _kStep, kDepthStart, _depthStart);
        cmd.SetComputeBufferParam(cs, _kStep, kSegState, _segState);
        cmd.SetComputeBufferParam(cs, _kStep, kSegFrames, _segFrames);
        cmd.SetComputeBufferParam(cs, _kStep, kVolumes, _volumes);
        cmd.SetComputeBufferParam(cs, _kStep, kVolState, _volState);
        cmd.DispatchCompute(cs, _kStep, 1, 1, 1);
        cmd.EndSample(WindSampler);
        Graphics.ExecuteCommandBuffer(cmd);
        _reset = false;
    }

    // The leaf cull for one camera (hiZ: may use the grass's pyramid; the Scene view has none). _planes hold this
    // camera's frustum (OnBeginCamera).
    void Cull(CommandBuffer cmd, Camera cam, Vector3 eye, Bounds wb, bool hiZ)
    {
        var cs = windCompute;
        cmd.SetComputeMatrixParam(cs, kO2W, _drawO2W);
        cmd.SetComputeMatrixParam(cs, kW2O, _drawW2O);
        cmd.SetComputeIntParam(cs, kLeafCount, _data.Leaves.Length);
        cmd.SetComputeIntParams(cs, kIndexCounts, NearIndexCount, FarIndexCount, NearIndexCount, 0);
        cmd.SetComputeBufferParam(cs, _kClear, kCounters, _counters);
        cmd.DispatchCompute(cs, _kClear, 1, 1, 1);

        bool camVisible = true;
        if (cam != null)
        {
            for (int i = 0; i < 6; i++) _planeVec[i] = new Vector4(_planes[i].normal.x, _planes[i].normal.y, _planes[i].normal.z, _planes[i].distance);
            camVisible = GeometryUtility.TestPlanesAABB(_planes, wb);
        }
        else
        {
            for (int i = 0; i < 6; i++) _planeVec[i] = new Vector4(0f, 0f, 0f, 1f);   // everything inside
        }
        float shadowDist = ShadowDistance();
        Vector3 sunDir = SunDirection();
        float sweep = 0f;
        if (leafShadows && shadows != ShadowCastingMode.Off && shadowDist > 0f && sunDir != Vector3.zero)
            sweep = Mathf.Min(30f, (_data.Height + 1f) / Mathf.Max(0.15f, -sunDir.y));
        bool shadowVisible = sweep > 0f && Vector3.Distance(wb.center, eye) < shadowDist + wb.extents.magnitude;
        if (shadowVisible && cam != null)
        {
            var sb = wb;
            sb.Encapsulate(wb.center + sunDir * sweep);
            shadowVisible = GeometryUtility.TestPlanesAABB(_planes, sb);
        }

        if (_data.Leaves.Length > 0 && (camVisible || shadowVisible))
        {
            cmd.SetComputeVectorParam(cs, kEye, eye);
            cmd.SetComputeVectorParam(cs, kThin, ThinParams());
            cmd.SetComputeVectorArrayParam(cs, kFrustum, _planeVec);
            cmd.SetComputeVectorParam(cs, kShadowSweep, new Vector4(sunDir.x, sunDir.y, sunDir.z, shadowVisible ? sweep : 0f));
            // clump cards: the loose leaves cast only near (the cards cast to the shadow distance)
            cmd.SetComputeFloatParam(cs, kShadowDist, CardsActive ? Mathf.Min(shadowDist, Mathf.Max(0f, looseLeafShadowDistance)) : shadowDist);
            cmd.SetComputeVectorParam(cs, kCoreCull, CoreCullParams());
            BindHiZ(cmd, cam, camVisible && hiZ);
            cmd.SetComputeBufferParam(cs, _kCull, kLeaves, _leaves);
            cmd.SetComputeBufferParam(cs, _kCull, kVolumes, _volumes);
            cmd.SetComputeBufferParam(cs, _kCull, kSegments, _segments);
            cmd.SetComputeBufferParam(cs, _kCull, kSegFramesRO, _segFrames);
            cmd.SetComputeBufferParam(cs, _kCull, kVisible, _visible);
            cmd.SetComputeBufferParam(cs, _kCull, kCounters, _counters);
            cmd.DispatchCompute(cs, _kCull, (_data.Leaves.Length + 63) / 64, 1, 1);
        }
        cmd.CopyBuffer(_counters, _args);   // D3D11: the args buffer has no structured view (the first 15 words)

        // berries and flowers: the same kernels on the part records (a ShrubPart is read as a leaf: the moved stalk base,
        // stalk + reach, its volume's thinning), into their own lists and counters; the uniforms above stay bound
        if (PartsActive)
        {
            int np = _data.Parts.Length;
            cmd.SetComputeIntParam(cs, kLeafCount, np);
            cmd.SetComputeIntParams(cs, kIndexCounts, PartIndexCount, PartIndexCount, 0, 0);
            cmd.SetComputeBufferParam(cs, _kClear, kCounters, _partCounters);
            cmd.DispatchCompute(cs, _kClear, 1, 1, 1);
            if (camVisible || shadowVisible)
            {
                if (_data.Leaves.Length == 0)
                {
                    cmd.SetComputeVectorParam(cs, kEye, eye);
                    cmd.SetComputeVectorParam(cs, kThin, ThinParams());
                    cmd.SetComputeVectorArrayParam(cs, kFrustum, _planeVec);
                    cmd.SetComputeVectorParam(cs, kShadowSweep, new Vector4(sunDir.x, sunDir.y, sunDir.z, shadowVisible ? sweep : 0f));
                    cmd.SetComputeFloatParam(cs, kShadowDist, shadowDist);
                    BindHiZ(cmd, cam, camVisible && hiZ);
                }
                cmd.SetComputeVectorParam(cs, kCoreCull, CoreCullParams());   // berries and flowers hand over with the leaves
                cmd.SetComputeBufferParam(cs, _kCull, kLeaves, _parts);
                cmd.SetComputeBufferParam(cs, _kCull, kVolumes, _volumes);
                cmd.SetComputeBufferParam(cs, _kCull, kSegments, _segments);
                cmd.SetComputeBufferParam(cs, _kCull, kSegFramesRO, _segFrames);
                cmd.SetComputeBufferParam(cs, _kCull, kVisible, _partVisible);
                cmd.SetComputeBufferParam(cs, _kCull, kCounters, _partCounters);
                cmd.DispatchCompute(cs, _kCull, (np + 63) / 64, 1, 1);
            }
            cmd.CopyBuffer(_partCounters, _partArgs);
        }

        // volume cores: the same kernels on the core records (a core is read as a leaf: the moved attach point, reach),
        // never thinned (rank 0) nor handed over (_ShrubCoreCull 0), near / far / shadow lists of the core meshes
        if (CoresActive)
        {
            int nc = Cores.Length;
            cmd.SetComputeIntParam(cs, kLeafCount, nc);
            _i4Core[0] = ShrubCore.NearIndexCount; _i4Core[1] = ShrubCore.FarIndexCount; _i4Core[2] = ShrubCore.NearIndexCount; _i4Core[3] = 0;
            cmd.SetComputeIntParams(cs, kIndexCounts, _i4Core);   // cached (params would allocate per call)
            cmd.SetComputeBufferParam(cs, _kClear, kCounters, _coreCounters);
            cmd.DispatchCompute(cs, _kClear, 1, 1, 1);
            if (camVisible || shadowVisible)
            {
                cmd.SetComputeVectorParam(cs, kEye, eye);
                cmd.SetComputeVectorParam(cs, kThin, ThinParams());
                cmd.SetComputeVectorArrayParam(cs, kFrustum, _planeVec);
                cmd.SetComputeVectorParam(cs, kShadowSweep, new Vector4(sunDir.x, sunDir.y, sunDir.z, shadowVisible ? sweep : 0f));
                cmd.SetComputeFloatParam(cs, kShadowDist, shadowDist);
                cmd.SetComputeVectorParam(cs, kCoreCull, Vector4.zero);
                BindHiZ(cmd, cam, camVisible && hiZ);
                cmd.SetComputeBufferParam(cs, _kCull, kLeaves, _cores);
                cmd.SetComputeBufferParam(cs, _kCull, kVolumes, _volumes);
                cmd.SetComputeBufferParam(cs, _kCull, kSegments, _segments);
                cmd.SetComputeBufferParam(cs, _kCull, kSegFramesRO, _segFrames);
                cmd.SetComputeBufferParam(cs, _kCull, kVisible, _coreVisible);
                cmd.SetComputeBufferParam(cs, _kCull, kCounters, _coreCounters);
                cmd.DispatchCompute(cs, _kCull, (nc + 63) / 64, 1, 1);
            }
            cmd.CopyBuffer(_coreCounters, _coreArgs);
        }

        // clump cards (Task 7b): the same kernels on the card records (read as leaves: the moved twig point, reach +
        // bend) with the cards' own thinning, into their near / far / shadow lists; cast to the full shadow distance
        if (CardsActive)
        {
            int nk = _data.Cards.Length;
            cmd.SetComputeIntParam(cs, kLeafCount, nk);
            _i4Card[0] = NearIndexCount; _i4Card[1] = FarIndexCount; _i4Card[2] = NearIndexCount; _i4Card[3] = 0;
            cmd.SetComputeIntParams(cs, kIndexCounts, _i4Card);   // cached (params would allocate per call)
            cmd.SetComputeBufferParam(cs, _kClear, kCounters, _cardCounters);
            cmd.DispatchCompute(cs, _kClear, 1, 1, 1);
            if (camVisible || shadowVisible)
            {
                cmd.SetComputeVectorParam(cs, kEye, eye);
                cmd.SetComputeVectorParam(cs, kThin, CardThinParams());
                cmd.SetComputeVectorArrayParam(cs, kFrustum, _planeVec);
                cmd.SetComputeVectorParam(cs, kShadowSweep, new Vector4(sunDir.x, sunDir.y, sunDir.z, shadowVisible ? sweep : 0f));
                cmd.SetComputeFloatParam(cs, kShadowDist, shadowDist);
                cmd.SetComputeVectorParam(cs, kCoreCull, Vector4.zero);
                BindHiZ(cmd, cam, camVisible && hiZ);
                cmd.SetComputeBufferParam(cs, _kCull, kLeaves, _cards);
                cmd.SetComputeBufferParam(cs, _kCull, kVolumes, _volumes);
                cmd.SetComputeBufferParam(cs, _kCull, kSegments, _segments);
                cmd.SetComputeBufferParam(cs, _kCull, kSegFramesRO, _segFrames);
                cmd.SetComputeBufferParam(cs, _kCull, kVisible, _cardVisible);
                cmd.SetComputeBufferParam(cs, _kCull, kCounters, _cardCounters);
                cmd.DispatchCompute(cs, _kCull, (nk + 63) / 64, 1, 1);
            }
            cmd.CopyBuffer(_cardCounters, _cardArgs);
        }
    }

    // The compute's _ShrubCoreCull for leaves and parts: the species' takeover band and shadow thinning when the cores
    // draw (built with a shell and a core material), else 0 (the old cull: nothing would stand in for dropped leaves).
    Vector4 CoreCullParams()
    {
        if (!CoresActive) return Vector4.zero;
        var b = species.build;
        return new Vector4(b.coreTakeover.x, Mathf.Max(b.coreTakeover.y, b.coreTakeover.x + 0.01f), Mathf.Clamp(b.coreShadowThin, 0f, 0.95f), 0f);
    }

    // The grass's Hi-Z pyramid for this camera (last frame's depth), or none: _ShrubHiZSize.x = 0 skips occlusion.
    void BindHiZ(CommandBuffer cmd, Camera cam, bool camVisible)
    {
        var cs = windCompute;
        GrassHiZFeature.Pyramid p = null;
        if (!(occlusionCulling && camVisible && cam != null && GrassHiZFeature.TryGet(cam, out p)))
        {
            cmd.SetComputeTextureParam(cs, _kCull, kHiZ, Texture2D.whiteTexture);
            cmd.SetComputeVectorParam(cs, kHiZSize, Vector4.zero);
            cmd.SetComputeVectorArrayParam(cs, kHiZMips, _noMips);
            return;
        }
        cmd.SetComputeTextureParam(cs, _kCull, kHiZ, p.atlas);
        cmd.SetComputeMatrixParam(cs, kHiZViewProj, p.viewProj);
        cmd.SetComputeVectorParam(cs, kHiZSize, new Vector4(p.depthWidth * 0.5f, p.depthHeight * 0.5f, p.mipCount, 0f));
        cmd.SetComputeVectorArrayParam(cs, kHiZMips, p.mips);
        cmd.SetComputeVectorParam(cs, kHiZParams, new Vector4(p.reversedZ ? 1f : 0f, Mathf.Max(0f, occlusionDepthMargin), p.flipY ? 1f : 0f, 0f));
        cmd.SetComputeVectorParam(cs, kHiZCamFwd, p.camForward);
    }

    static float ShadowDistance()
    {
        var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        return urp != null ? urp.shadowDistance : QualitySettings.shadowDistance;
    }

    // The direction shadows fall: the sun (RenderSettings.sun), else the brightest directional light; zero: none.
    static Vector3 SunDirection()
    {
        Light sun = RenderSettings.sun;
        if (sun == null || !sun.isActiveAndEnabled)
        {
            sun = null;
            foreach (var l in Light.GetLights(LightType.Directional, 0))
                if (l.isActiveAndEnabled && l.shadows != LightShadows.None && (sun == null || l.intensity > sun.intensity)) sun = l;
        }
        if (sun == null || sun.shadows == LightShadows.None) return Vector3.zero;
        return sun.transform.forward;
    }

    // With a leaf shell the species' coreThinning (start, end, keep) replaces thinStart / thinEnd / keepFar; with clump
    // cards the loose leaves' looseLeafThin does.
    Vector4 ThinParams()
    {
        if (CardsActive)
            return new Vector4(looseLeafThin.x, Mathf.Max(looseLeafThin.y, looseLeafThin.x + 0.01f), lodDistance, Mathf.Clamp01(looseLeafThin.z));
        if (ShellOn)
        {
            Vector3 c = species.build.coreThinning;
            return new Vector4(c.x, Mathf.Max(c.y, c.x + 0.01f), lodDistance, Mathf.Clamp(c.z, 0.05f, 1f));
        }
        return new Vector4(thinStart, Mathf.Max(thinEnd, thinStart + 0.01f), lodDistance, keepFar);
    }

    // the clump cards' own thinning (kept cards grow by 1 / sqrt(keep))
    Vector4 CardThinParams() =>
        new Vector4(cardThin.x, Mathf.Max(cardThin.y, cardThin.x + 0.01f), lodDistance, Mathf.Clamp(cardThin.z, 0.05f, 1f));

    // Enabled GrassBenders whose push reaches this shrub, in GrassBender.Gather's layout: (foot x, z, radius, push),
    // (trail x, z, drag x, z), plus the foot height. Reads the registry without stepping the benders' velocity
    // (WindField owns that).
    int GatherBenders()
    {
        for (int i = 0; i < _benders.Length; i++) _benders[i] = Vector4.zero;
        if (!(trampleScale > 0f)) return 0;
        var list = GrassBender.Active;
        Vector3 c = transform.position;
        float reachShrub = 0.5f * Mathf.Max(_data.Width, 0.5f) + 0.5f;
        int count = 0;
        for (int i = 0; i < list.Count && count < MaxBenders; i++)
        {
            var b = list[i];
            if (b == null || !b.isActiveAndEnabled || !(b.radius > 0f) || !(b.strength > 0f)) continue;
            Vector3 foot = b.Foot;
            Vector3 v = b.Velocity;
            Vector2 trail = -new Vector2(v.x, v.z) * 0.25f;
            if (trail.magnitude > 1.5f * b.radius) trail = trail.normalized * (1.5f * b.radius);
            float reach = reachShrub + b.radius + trail.magnitude;
            if (new Vector2(foot.x - c.x, foot.z - c.z).sqrMagnitude > reach * reach) continue;
            if (foot.y > c.y + _data.Height + 0.5f) continue;
            float w = b.GroundWeight();
            if (!(w > 0f)) continue;
            float speed = new Vector2(v.x, v.z).magnitude;
            float sf = Mathf.Clamp01(speed / 3f);
            Vector2 drag = speed > 1e-4f ? new Vector2(v.x, v.z) / speed * (0.4f * sf) : Vector2.zero;
            _benders[2 * count] = new Vector4(foot.x, foot.z, b.radius, b.strength * w * trampleScale * (1f + 0.5f * sf));
            _benders[2 * count + 1] = new Vector4(trail.x, trail.y, drag.x, drag.y);
            _benderY[count] = new Vector4(foot.y, trampleHeight, 0f, 0f);
            count++;
        }
        return count;
    }

    void SetCommon(MaterialPropertyBlock m, Vector3 eye, Matrix4x4 o2w, Matrix4x4 w2o)
    {
        m.SetBuffer(kSegments, _segments);
        m.SetBuffer(kSegFrames, _segFrames);
        m.SetBuffer(kVolumes, _volumes);
        m.SetBuffer(kVolState, _volState);
        m.SetBuffer(kLeaves, _leaves);
        m.SetBuffer(kLobes, _lobes);   // Task 7h crown normals (tree leaves only read it)
        m.SetBuffer(kVisible, _visible);
        m.SetInteger(kShrubLeafCount, _data.Leaves.Length);
        m.SetMatrix(kO2W, o2w);
        m.SetMatrix(kO2WPrev, _drawPrevO2W);
        m.SetVector(kEye, eye);
        m.SetVector(kEyeObj, w2o.MultiplyPoint3x4(eye));
        m.SetVector(kThin, ThinParams());
        m.SetVector(kShade, new Vector4(farShading.x, Mathf.Max(farShading.y, farShading.x + 0.01f), billboard.x, Mathf.Max(billboard.y, billboard.x + 0.01f)));
        m.SetFloat(kDebug, debugView);
        // the species' look knobs win over the materials'
        m.SetFloat(kBarkTile, Mathf.Max(0.01f, species.barkTileMetres));
        m.SetColor(kBarkTint, species.barkTint);
        m.SetColor(kYoungTint, species.youngBarkTint);
        m.SetColor(kLeafTop, species.leafTop);
        m.SetColor(kLeafUnder, species.leafUnder);
        m.SetColor(kLeafAutumn, species.leafAutumn);
        m.SetFloat(kTranslucency, species.translucency);
        m.SetFloat(kYellow, species.yellowingFraction);
        m.SetFloat(kDamage, species.damageFraction);
        m.SetFloat(kWidth, species.bladeWidthRatio);
        m.SetFloat(kTeeth, species.teethPerSide);
        m.SetInteger(kLeafRegion, 0);
        m.SetVector(kLodFade, Vector4.zero);
        ShrubLook.SetBark(m, species);   // the species' own bark set, if it has one (nothing for the hazel)
    }

    // Tree bark (_SHRUB_DRYWOOD, GPU trees plan Task 6): the dry-wood set and tints, and this tree's deadwood hue from
    // its seed. Nothing for a species without dry wood (the hazel, the bramble).
    void SetTreeBark(MaterialPropertyBlock m)
    {
        ShrubLook.SetTree(m, species);
        ShrubLook.SetTreeHue(m, species, _builtSeed);
    }

    // Bark LOD by distance: a, b the LODs to draw (b = -1: one), f the share of a in the dither (a keeps dither < f).
    void BarkLodPick(float d, out int a, out int b, out float f)
    {
        float half = 0.5f * Mathf.Max(0.01f, barkLodFade);
        float d1 = barkLodDistances.x, d2 = Mathf.Max(barkLodDistances.y, d1 + 2f * half);
        a = d < d1 ? 0 : d < d2 ? 1 : 2;
        b = -1;
        f = 1f;
        if (Mathf.Abs(d - d1) < half) { a = 0; b = 1; f = (d1 + half - d) / (2f * half); }
        else if (Mathf.Abs(d - d2) < half) { a = 1; b = 2; f = (d2 + half - d) / (2f * half); }
    }

    Mesh BarkMesh(int lod) =>
        lod <= 0 ? (_data.Bark != null || _data.BarkLods == null || _data.BarkLods.Length == 0 ? _data.Bark : _data.BarkLods[0]) : (_data.BarkLods != null && lod - 1 < _data.BarkLods.Length ? _data.BarkLods[lod - 1] : _data.Bark);

    // stats: this is the stats camera (BarkVertsSubmitted / BarkShadowCasters); _planes hold its frustum.
    // frozen (F2): Unity culls the bark against the live camera, so outside the frozen frustum (_planes) the bark draws
    // as a shadow caster only (what the frozen view would still have drawn), or not at all with its shadows off.
    void Draw(Camera cam, Vector3 eye, Matrix4x4 o2w, Matrix4x4 w2o, Bounds wb, bool stats, bool frozen)
    {
        var barkCast = barkShadows ? shadows : ShadowCastingMode.Off;   // key 4
        bool barkFrozenOut = frozen && !GeometryUtility.TestPlanesAABB(_planes, wb);
        var rp = new RenderParams(barkMaterial)
        {
            camera = cam,   // this camera only: its own cull (the args) and LOD
            worldBounds = wb,
            shadowCastingMode = barkFrozenOut && barkCast != ShadowCastingMode.Off ? ShadowCastingMode.ShadowsOnly : barkCast,
            receiveShadows = true,
            layer = gameObject.layer,
            motionVectorMode = MotionVectorGenerationMode.Object,
        };

        // --- bark: one LOD, or two cross-fading (the nearer one casts)
        int barkVerts = 0, barkCasters = 0;
        if (drawBark && !(barkFrozenOut && barkCast == ShadowCastingMode.Off))   // key 1
        {
            BarkLodPick(Vector3.Distance(wb.center, eye), out int la, out int lb, out float f);
            if (stats) _barkLodA = la;
            SetCommon(_mpbBarkA, eye, o2w, w2o);
            SetTreeBark(_mpbBarkA);
            Mesh ma = BarkMesh(la), mb = null;
            if (lb < 0)
            {
                rp.matProps = _mpbBarkA;
                if (ma != null) Graphics.RenderMesh(rp, ma, 0, o2w, _drawPrevO2W);
            }
            else
            {
                SetCommon(_mpbBarkB, eye, o2w, w2o);
                SetTreeBark(_mpbBarkB);
                _mpbBarkA.SetVector(kLodFade, new Vector4(f, 1f, 0f, 0f));
                _mpbBarkB.SetVector(kLodFade, new Vector4(f, 2f, 0f, 0f));
                mb = BarkMesh(lb);
                // both cast: the ShadowCaster applies the same complementary dithers (one full shadow, no pop)
                rp.matProps = _mpbBarkA;
                if (ma != null) Graphics.RenderMesh(rp, ma, 0, o2w, _drawPrevO2W);
                rp.matProps = _mpbBarkB;
                if (mb != null) Graphics.RenderMesh(rp, mb, 0, o2w, _drawPrevO2W);
            }
            if (stats)
            {
                int meshes = (ma != null ? 1 : 0) + (mb != null ? 1 : 0);
                if (GeometryUtility.TestPlanesAABB(_planes, wb))
                    barkVerts = (ma != null ? ma.vertexCount : 0) + (mb != null ? mb.vertexCount : 0);
                barkCasters = barkCast != ShadowCastingMode.Off ? meshes : 0;
            }
        }
        if (stats) { BarkVertsSubmitted = barkVerts; BarkShadowCasters = barkCasters; }

        // --- leaves: near + far camera lists without shadows, then the shadow casters; then the berries and flowers
        // (also for a species without leaves: they follow key 2 all the same)
        if (!drawLeaves) return;   // key 2
        if (_data.Leaves.Length > 0) DrawLeaves(rp, eye, o2w, w2o);
        if (PartsActive) DrawParts(rp, eye, o2w, w2o);
        if (CoresActive) DrawCores(rp, eye, o2w, w2o);
        if (CardsActive) DrawCards(rp, eye, o2w, w2o);
    }

    // Clump cards (Task 7b): near + far camera lists without shadows, then the casters; the leaf material and index
    // buffer, shape 2 (_ShrubTreeLeaf.x), the cards' thinning and the crown box on the block (keys 2 and 3).
    void DrawCards(RenderParams rp, Vector3 eye, Matrix4x4 o2w, Matrix4x4 w2o)
    {
        int nk = _data.Cards.Length;
        void Bind(MaterialPropertyBlock m, int region)
        {
            SetCommon(m, eye, o2w, w2o);
            m.SetBuffer(kLeaves, _cards);
            m.SetBuffer(kVisible, _cardVisible);
            m.SetInteger(kShrubLeafCount, nk);
            m.SetInteger(kLeafRegion, region);
            m.SetVector(kThin, CardThinParams());
            ShrubLook.SetTree(m, species);
            ShrubLook.SetClump(m, species, _data.Crown);
            ShrubLook.SetBuilt(m, species, _data.LeafOffsets, _data.CardKind, true);   // Task 7c fix 6
        }
        var lp = rp;
        lp.material = leafMaterial;
        lp.shadowCastingMode = ShadowCastingMode.Off;
        Bind(_mpbCardNear, 0);
        lp.matProps = _mpbCardNear;
        Graphics.RenderPrimitivesIndexedIndirect(lp, MeshTopology.Triangles, _leafIndices, _cardArgs, 1, 0);
        Bind(_mpbCardFar, nk);
        lp.matProps = _mpbCardFar;
        Graphics.RenderPrimitivesIndexedIndirect(lp, MeshTopology.Triangles, _leafIndices, _cardArgs, 1, 1);
        if (shadows != ShadowCastingMode.Off && leafShadows)
        {
            Bind(_mpbCardShadow, 2 * nk);
            lp.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            lp.matProps = _mpbCardShadow;
            Graphics.RenderPrimitivesIndexedIndirect(lp, MeshTopology.Triangles, _leafIndices, _cardArgs, 1, 2);
        }
    }

    // Volume cores: near (42 vertices) + far (26) camera lists without shadows, then the casters (far mesh); keys 2 and 3.
    void DrawCores(RenderParams rp, Vector3 eye, Matrix4x4 o2w, Matrix4x4 w2o)
    {
        int nc = Cores.Length;
        void Bind(MaterialPropertyBlock m, int region)
        {
            SetCommon(m, eye, o2w, w2o);
            m.SetBuffer(kShCores, _cores);
            m.SetBuffer(kShCoreBind, _coreBind);
            m.SetBuffer(kVisible, _coreVisible);
            m.SetInteger(kShrubLeafCount, nc);
            m.SetInteger(kLeafRegion, region);
            ShrubLook.SetCore(m, species);
        }
        var cp = rp;
        cp.material = coreMaterial;
        cp.shadowCastingMode = ShadowCastingMode.Off;
        Bind(_mpbCoreNear, 0);
        cp.matProps = _mpbCoreNear;
        Graphics.RenderPrimitivesIndexedIndirect(cp, MeshTopology.Triangles, _coreIndices, _coreArgs, 1, 0);
        Bind(_mpbCoreFar, nc);
        cp.matProps = _mpbCoreFar;
        Graphics.RenderPrimitivesIndexedIndirect(cp, MeshTopology.Triangles, _coreIndices, _coreArgs, 1, 1);
        if (shadows != ShadowCastingMode.Off && leafShadows)
        {
            Bind(_mpbCoreShadow, 2 * nc);
            cp.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            cp.matProps = _mpbCoreShadow;
            Graphics.RenderPrimitivesIndexedIndirect(cp, MeshTopology.Triangles, _coreIndices, _coreArgs, 1, 2);
        }
    }

    void DrawLeaves(RenderParams rp, Vector3 eye, Matrix4x4 o2w, Matrix4x4 w2o)
    {
        int N = _data.Leaves.Length;
        SetCommon(_mpbNear, eye, o2w, w2o);
        SetCommon(_mpbFar, eye, o2w, w2o);
        ShrubLook.SetTree(_mpbNear, species);   // tree leaves (lobed / needle card; nothing for a Blade species)
        ShrubLook.SetTree(_mpbFar, species);
        ShrubLook.SetBuilt(_mpbNear, species, _data.LeafOffsets, _data.CardKind, false);   // Task 7c fix 6
        ShrubLook.SetBuilt(_mpbFar, species, _data.LeafOffsets, _data.CardKind, false);
        _mpbFar.SetInteger(kLeafRegion, N);
        var lp = rp;
        lp.material = leafMaterial;
        lp.shadowCastingMode = ShadowCastingMode.Off;
        lp.matProps = _mpbNear;
        Graphics.RenderPrimitivesIndexedIndirect(lp, MeshTopology.Triangles, _leafIndices, _args, 1, 0);
        lp.matProps = _mpbFar;
        Graphics.RenderPrimitivesIndexedIndirect(lp, MeshTopology.Triangles, _leafIndices, _args, 1, 1);
        if (shadows != ShadowCastingMode.Off && leafShadows)   // key 3
        {
            SetCommon(_mpbShadow, eye, o2w, w2o);
            ShrubLook.SetTree(_mpbShadow, species);
            ShrubLook.SetBuilt(_mpbShadow, species, _data.LeafOffsets, _data.CardKind, false);
            _mpbShadow.SetInteger(kLeafRegion, 2 * N);
            lp.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            lp.matProps = _mpbShadow;
            Graphics.RenderPrimitivesIndexedIndirect(lp, MeshTopology.Triangles, _leafIndices, _args, 1, 2);
        }
    }

    // Berries and flowers: near + far camera lists without shadows, then their casters (keys 2 and 3, as the leaves).
    void DrawParts(RenderParams rp, Vector3 eye, Matrix4x4 o2w, Matrix4x4 w2o)
    {
        int np = _data.Parts.Length;
        void Bind(MaterialPropertyBlock m, int region)
        {
            SetCommon(m, eye, o2w, w2o);
            m.SetBuffer(kShParts, _parts);
            m.SetBuffer(kVisible, _partVisible);
            m.SetInteger(kShrubLeafCount, np);
            m.SetInteger(kLeafRegion, region);
            ShrubLook.SetParts(m, species);
        }
        var pp = rp;
        pp.material = partMaterial;
        pp.shadowCastingMode = ShadowCastingMode.Off;
        Bind(_mpbPartNear, 0);
        pp.matProps = _mpbPartNear;
        Graphics.RenderPrimitivesIndexedIndirect(pp, MeshTopology.Triangles, _partIndices, _partArgs, 1, 0);
        Bind(_mpbPartFar, np);
        pp.matProps = _mpbPartFar;
        Graphics.RenderPrimitivesIndexedIndirect(pp, MeshTopology.Triangles, _partIndices, _partArgs, 1, 1);
        if (shadows != ShadowCastingMode.Off && leafShadows)
        {
            Bind(_mpbPartShadow, 2 * np);
            pp.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            pp.matProps = _mpbPartShadow;
            Graphics.RenderPrimitivesIndexedIndirect(pp, MeshTopology.Triangles, _partIndices, _partArgs, 1, 2);
        }
    }

    // Berries + flowers of the stats camera's last cull (async readback, as ReadCounts): near, far, shadow casters,
    // frustum culled, occluded; null until one lands or without parts.
    int[] _partCountsCache;
    bool _partCountsPending;
    public int[] ReadPartCounts()
    {
        if (_statsPartCounters == null) return null;
        if (!_partCountsPending)
        {
            _partCountsPending = true;
            int gen = _countsGen;
            AsyncGPUReadback.Request(_statsPartCounters, req =>
            {
                if (gen != _countsGen) return;
                _partCountsPending = false;
                if (req.hasError) return;
                var c = req.GetData<uint>();
                if (c.Length < CounterWords) return;
                _partCountsCache = new[] { (int)c[1], (int)c[6], (int)c[11], (int)c[15], (int)c[16] };
            });
        }
        return _partCountsCache;
    }

    // Counts of the last cull (a GPU readback: debug / lab stats only): near, far, shadow casters, frustum culled, occluded.
    // Asynchronous (no GPU flush): requests a readback if none is pending and returns the last completed result
    // (null until the first one lands; a few frames old).
    int[] _countsCache;
    bool _countsPending;
    int _countsGen;
    // Reads the stats camera's copy (statsCamera; empty: the camera that culled last), not the live counters.
    public int[] ReadCounts()
    {
        if (_statsCounters == null) return null;
        if (!_countsPending)
        {
            _countsPending = true;
            int gen = _countsGen;
            AsyncGPUReadback.Request(_statsCounters, req =>
            {
                if (gen != _countsGen) return;   // released / rebuilt meanwhile
                _countsPending = false;
                if (req.hasError) return;
                var c = req.GetData<uint>();
                if (c.Length < CounterWords) return;
                _countsCache = new[] { (int)c[1], (int)c[6], (int)c[11], (int)c[15], (int)c[16] };
            });
        }
        return _countsCache;
    }

    static Bounds TransformBounds(Matrix4x4 m, Bounds b)
    {
        Vector3 c = m.MultiplyPoint3x4(b.center), e = b.extents;
        var ax = new Vector3(Mathf.Abs(m.m00), Mathf.Abs(m.m10), Mathf.Abs(m.m20)) * e.x;
        var ay = new Vector3(Mathf.Abs(m.m01), Mathf.Abs(m.m11), Mathf.Abs(m.m21)) * e.y;
        var az = new Vector3(Mathf.Abs(m.m02), Mathf.Abs(m.m12), Mathf.Abs(m.m22)) * e.z;
        return new Bounds(c, 2f * (ax + ay + az));
    }
}
