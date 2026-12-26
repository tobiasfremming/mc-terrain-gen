using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// Knobs of one ShrubSystem (shrub GPU system plan, Task 5). Leaf, LOD and wind values are ShrubRenderer's defaults.
[Serializable]
public class ShrubSystemSettings
{
    [Header("Wind")]
    [Tooltip("m from the eye: instances within it get a wind state (nearest first, kept while in range); farther ones draw the rest pose.")]
    public float windDistance = 40f;
    [Tooltip("Wind states (slots) in the pool: at most this many instances move at once (one CSStep group each).")]
    public int windPool = 16;
    [Tooltip("x the wind field's speed at the shrub (1 = the scene's wind).")]
    [Range(0f, 3f)] public float windScale = 1f;
    [Tooltip("Benders (GrassBender, the 8 nearest the eye) push branches; their push x this.")]
    [Range(0f, 3f)] public float trampleScale = 1f;
    [Tooltip("m above a bender's foot over which its push fades out.")]
    public float trampleHeight = 1.4f;

    [Header("Leaf distance (as ShrubRenderer)")]
    public float thinStart = 12f;
    public float thinEnd = 45f;
    [Range(0.05f, 1f)] public float keepFar = 0.35f;
    public float lodDistance = 14f;
    [Tooltip("Tree leaves: no blade is drawn smaller than this many pixels; fewer, larger ones cover as much instead. 0 = off.")]
    public float leafMinPixels = 0f;
    [Tooltip("Mesh bark: the shadow is drawn from this many LODs coarser than the picture (own shadow draws). 0 = the picture's mesh casts.")]
    [Range(0, 2)] public int barkShadowCoarser = 0;
    [Tooltip("... but not nearer than this, m: there the shadow is the picture's mesh.")]
    public float barkShadowNear = 0f;
    public Vector2 farShading = new Vector2(4f, 30f);
    public Vector2 billboard = new Vector2(8f, 35f);
    [Tooltip("Clump cards (GPU trees Task 7b; variants built with clumpCards): the cards' thinning (start m, end m, keep fraction at the end); kept cards grow by 1 / sqrt(keep), at most 1.7.")]
    public Vector3 cardThin = new Vector3(ShrubTreeScale.CardThinStart, ShrubTreeScale.CardThinEnd, ShrubTreeScale.CardKeepFar);
    [Tooltip("Clump cards: the loose leaves' thinning over them (start, end, keep at the end; replaces thinStart / thinEnd / keepFar).")]
    public Vector3 looseLeafThin = new Vector3(ShrubTreeScale.LooseThinStart, ShrubTreeScale.LooseThinEnd, ShrubTreeScale.LooseKeepFar);
    [Tooltip("Clump cards: m from the eye within which the loose leaves cast shadows (the cards cast to the shadow distance).")]
    public float looseLeafShadowDistance = ShrubTreeScale.LooseShadowDistance;

    [Header("Tree leaves drawn fast (GPU trees Task 7d; _SHRUB_TREELEAF species, ShrubLeafLod)")]
    [Tooltip("Blade pixels from which a kept leaf / card draws near (18 vertices; x) and mid (6, the folded blade; y); below: a 4-vertex quad. Dithered per leaf x 0.8 .. 1.2. The outline is the pixel shader's at every LOD.")]
    public Vector2 leafLodPixels = new Vector2(ShrubLeafLod.NearPixels, ShrubLeafLod.MidPixels);
    [Tooltip("Cheap leaf shadows: the loose leaves' casters are the camera-kept ones of rank < keep x this, grown by 1 / sqrt(keep x this) (same cover), drawn as quads; cards cast all, as quads.")]
    [Range(0.1f, 1f)] public float shadowLeafKeep = ShrubLeafLod.ShadowKeep;
    [Tooltip("Cheap leaf shadows: the casters' largest grow.")]
    public float shadowLeafGrowCap = ShrubLeafLod.ShadowGrowCap;
    [Tooltip("The drawn-leaf record pool (64 B a record) = alive instances x (leaves x (1 + shadow keep) + cards x 2) x this, at most the lists' room; a cull's records past it are not drawn (HUD FULL, one warning).")]
    [Range(1f, 4f)] public float drawnPoolScale = 1.25f;

    [Header("Bark LOD (as ShrubRenderer)")]
    public Vector2 barkLodDistances = new Vector2(10f, 24f);
    public float barkLodFade = 2f;

    [Header("Culling")]
    [Tooltip("m: Hi-Z depth margin for the instance and leaf box tests.")]
    public float occlusionDepthMargin = 0.05f;
    public ShadowCastingMode shadows = ShadowCastingMode.On;
    [Tooltip("Layer the draws go on (cameras must render it).")]
    public int layer = 0;

    [Header("List capacities (counts clamp to these; the HUD shows % full)")]
    [Tooltip("Instances (add / remove; at most 65535: the part pass's dispatch y).")]
    public int instanceCapacity = 1024;
    [Tooltip("Entries per leaf list (near, far, shadow).")]
    public int leafListCapacity = 16384;
    [Tooltip("Instances per mesh-bark list (one per variant x LOD x camera / shadow-only).")]
    public int barkListCapacity = 256;
    [Tooltip("Entries per tube list (bins 0-2 and the shadow list; 0 = no tube lists, barkMode Tubes then draws the mesh bark).")]
    public int tubeListCapacity = 16384;
    [Tooltip("Entries per berry / flower list (near, far, shadow; bramble plan 2026-12-22 Task 3). Allocated only for a species with parts.")]
    public int partListCapacity = 4096;
    [Tooltip("Entries per volume-core list (near, far, shadow; shrub shell-core plan 2026-12-22). Allocated only for variants built with a leaf shell and a coreMaterial.")]
    public int coreListCapacity = 4096;
    [Header("Leaf blobs (species built with leafBlobs; ShrubBlobs)")]
    [Tooltip("m: from here to blobTo the blobs come in and the leaves go, all but some of the outer ones.")] public float blobFrom = 45f;
    public float blobTo = 62f;
    [Tooltip("Share of the outer leaves that stay past blobTo: the outline keeps leafy.")] [Range(0f, 1f)] public float blobOuterLeaves = 0.35f;
    [Tooltip("Entries per clump-card list (near, far, shadow; GPU trees Task 7b). Allocated only for variants built with clumpCards.")]
    public int cardListCapacity = ShrubTreeScale.CardListCapacity;

    [Header("Bark tubes (barkMode Tubes)")]
    [Tooltip("The ring template the tube shadow list is drawn with: 1 (5 sides, 2 rings a segment) or 2 (3 sides, 1 ring; cheaper, coarser shadow).")]
    [Range(1, 2)] public int tubeShadowBin = 1;
    [Tooltip("A strand whose thickest radius covers fewer pixels than this is not drawn (dithered per strand x 0.6 .. 1.4). Default = ShrubTubeCpu.DropPixels (the harness's tVerts use the default). Lower keeps more thin twigs.")]
    public float tubeDropPixels = ShrubTubeCpu.DropPixels;
    [Tooltip("Radius in pixels from which a strand takes bin 0 (8 sides, 4 rings a segment; x) and bin 1 (5 sides, 2 rings; y); below: bin 3 sides, 1 ring. Never more sides than the level allows (ShrubTubeCpu.MinBin). Defaults = ShrubTubeCpu.Bin0Pixels / Bin1Pixels.")]
    public Vector2 tubeBinPixels = new Vector2(ShrubTubeCpu.Bin0Pixels, ShrubTubeCpu.Bin1Pixels);

    // Tree-scale starting values (GPU trees plan 2026-12-23, Task 10; the user tunes): trees are 10-25 m, so the
    // distances stretch past the shrub's, and one species' grove (oak 4 x ~13000 leaves) fits one leaf list. Everything
    // not set here keeps the shrub default. Values live in ShrubTreeScale (ShrubTubeCpu.cs), shared with the harness's
    // TREECOST row. For tree renderers only (never the hazel / bramble).
    // Simpler sooner, by the plant's own height: what a 20 m tree needs at 30 m a bush does not. Only ever cheaper than before
    public ShrubSystemSettings ForSize(float high)
    {
        barkLodDistances = new Vector2(Mathf.Min(barkLodDistances.x, Mathf.Clamp(1.5f * high, 8f, 24f)), Mathf.Min(barkLodDistances.y, Mathf.Clamp(4f * high, 20f, 60f)));
        barkLodFade = Mathf.Min(barkLodFade, 0.25f * barkLodDistances.x);
        barkShadowCoarser = 1; barkShadowNear = 0.5f * barkLodDistances.x; leafMinPixels = 2.2f;
        windDistance = Mathf.Min(windDistance, Mathf.Clamp(5f * high, 25f, 80f));
        return this;
    }
    public ShrubSystemSettings Copy() => JsonUtility.FromJson<ShrubSystemSettings>(JsonUtility.ToJson(this));

    public static ShrubSystemSettings TreeScale() => new ShrubSystemSettings
    {
        windDistance = ShrubTreeScale.WindDistance, windPool = ShrubTreeScale.WindPool,
        thinStart = ShrubTreeScale.ThinStart, thinEnd = ShrubTreeScale.ThinEnd, keepFar = ShrubTreeScale.KeepFar,
        lodDistance = ShrubTreeScale.LodDistance,
        farShading = new Vector2(ShrubTreeScale.FarShadingStart, ShrubTreeScale.FarShadingEnd),
        billboard = new Vector2(ShrubTreeScale.BillboardStart, ShrubTreeScale.BillboardEnd),
        barkLodDistances = new Vector2(ShrubTreeScale.BarkLod1, ShrubTreeScale.BarkLod2), barkLodFade = ShrubTreeScale.BarkLodFade,
        occlusionDepthMargin = ShrubTreeScale.OcclusionDepthMargin,
        leafListCapacity = ShrubTreeScale.LeafListCapacity, barkListCapacity = ShrubTreeScale.BarkListCapacity,
        cardListCapacity = ShrubTreeScale.CardListCapacity,   // a species' grove at its maxClumpCards budget (Task 7b)
    };
}

// Last stats read back (twice a second) from the stats camera's cull.
public struct ShrubSystemStats
{
    public bool valid;
    public int instances, windSlotsActive, segmentsStepped;
    public int instancesVisible, instancesOccluded, instancesFrustum, instancesShadowOnly;
    public int leavesNear, leavesFar, leavesShadow, leavesFrustum, leavesOccluded;
    public int tubesBin0, tubesBin1, tubesBin2, tubesShadow, tubesFrustum, tubesOccluded;
    public int barkVertsSubmitted, barkInstancesDrawn, barkShadowOnlyDrawn;
    // berries + flowers (bramble plan 2026-12-22 Task 3; 0 without parts)
    public int partsNear, partsFar, partsShadow, partsFrustum, partsOccluded;
    public int cardsNear, cardsFar, cardsShadow;   // clump cards (Task 7b)
    // tree leaves drawn fast (Task 7d; 0 for the old path): the mid LOD lists, records written (leaves + cards; > the pool
    // = dropped), pads skipped whole, the leaf + card shadow vertices this cull submits
    public int leavesMid, cardsMid, drawnRecords, drawnPool, padsCulled, leafShadowVerts;
    public bool leafPrep;
    // 0..1: the fullest list of each kind (1 = at capacity, entries may be dropped)
    public float leafListFull, barkListFull, tubeListFull, partListFull, cardListFull;
}

// Every shrub of one species through one instanced system (shrub GPU system plan, Task 5), like a GrassSystem layer:
// a plain class the owner creates, ticks from LateUpdate and disposes. Variants are built once (ShrubBuild) and packed
// into shared buffers (ShrubSystemCpu.Pack); instances (transform + variant) share them.
//
// Frame flow:
//   Tick (owner's LateUpdate)  wind slots for the instances nearest the eye (ShrubSystemCpu.AssignWindSlots), then ONE
//                              CSStep dispatch, one group per active slot ("Shrub.Wind").
//   beginCameraRendering       per camera, in one CommandBuffer timed as "Shrub.Cull": CSShrubClear, CSInstanceCull
//                              (instance box: frustum, Hi-Z, shadow sweep), CopyBuffer the dispatch args, CSLeafCull
//                              (DispatchIndirect, y = listed instance), CSFinalize, CopyBuffer the draw / mesh args (and
//                              the stats copy for the stats camera); then the draws: Graphics.RenderMeshIndirect per
//                              (variant, LOD) camera list (casts) and shadow-only list (ShadowsOnly), leaves near / far /
//                              shadow with RenderPrimitivesIndexedIndirect. Instances holding a cut record (Task 7f fix
//                              round 2) go to a second set of mesh lists, drawn with the _SHRUB_CUT bark variant.
// The old per-shrub ShrubRenderer stays as the F3 baseline (ShrubWind.compute untouched). Instances do not move.
// World-scale hooks (comments only): a far-instance list in CSInstanceCull (impostors), GPU-side slot assignment when
// instance counts outgrow the CPU pass, the per-camera CPU list estimate in DrawBark (O(instances)).
public sealed class ShrubSystem : IDisposable
{
    public enum BarkMode { Mesh, Tubes }

    // ---- counter layout (= ShrubSystem.compute #defines) ----
    public const int DrawWords = 5, Draws = 7;
    public const int DrawTube0 = 0, DrawTubeShadow = 3, DrawLeafNear = 4, DrawLeafFar = 5, DrawLeafShadow = 6;
    public const int CInstVisible = 35, CInstOccluded = 36, CInstFrustum = 37, CInstShadow = 38;
    public const int CLeafFrustum = 39, CLeafOccluded = 40, CTubeFrustum = 41, CTubeOccluded = 42;
    public const int CDrawn = 43, CPadCulled = 44, DrawLeafMid = 9;   // Task 7d: tree-leaf stats, the mid LOD draw (words 45-49)
    public const int CounterWords = 50, DispatchWords = 9, BarkLods = 3;
    const int NearIndexCount = 63, FarIndexCount = 30, MaxBenders = 8;
    const int SegStateStride = 48, SegFrameStride = 96, VolStateStride = 96;

    // ---- public toggles (GrassLab 1-6, F3; Task 7 wires them) ----
    // Tubes (Task 6): the bark as instanced procedural tubes (_SHRUB_TUBE), culled and LOD-binned per strand. Off by default:
    // the mesh bark stays the default until the user's F4 sweep says otherwise. Without a tube material, tube lists or
    // tubes in the variants, Tubes draws the mesh bark.
    public BarkMode barkMode = BarkMode.Mesh;
    public bool drawEnabled = true, drawBark = true, drawLeaves = true, leafShadows = true, barkShadows = true, windStep = true;
    public bool occlusionCulling = true;
    // Tree leaves (Task 7d; GpuFloraLab F5-F8): the per-leaf work once in the cull (records; off = the old CSLeafCull +
    // per-vertex path), the LOD by on-screen size (off: near / far strip by distance), the pad pre-cull, cheap shadows.
    public bool leafPrep = true, leafLod = true, padCull = true, cheapLeafShadows = true;
    [Tooltip("0 off, 1 colour by branch level, 2 the wind response as heat.")]
    public int debugView;
    [Tooltip("The camera whose cull the stats come from, and whose eye picks the wind slots. Empty: stats from whichever camera culled last, slots from Camera.main.")]
    public Camera statsCamera;
    // EditMode tests (Task 7k fix round 1): Tick steps the springs with its dt outside play mode too (default: dt 0 there)
    [NonSerialized] public bool stepWhenNotPlaying;
    [Tooltip("Copy and read back the stats (two small CopyBuffers per frame + a readback twice a second). Off: no stats cost; Stats keeps its last value. GrassLab turns it on while the F1 HUD shows.")]
    public bool collectStats = true;
    // Berries and flowers (bramble plan 2026-12-22 Task 3): Materials/ShrubPartInstanced.mat (_SHRUB_PART + _SHRUB_INSTANCED).
    // Set before the first Tick. Null, or no variant with parts (the hazel): no part buffers, dispatches or draws. Drawn
    // and cast with the leaves (drawLeaves, leafShadows): CSLeafCull runs a second time on the part records (read as
    // leaves) with the part variant table, its own counters and lists.
    public Material partMaterial;
    // Volume cores (shrub shell-core plan 2026-12-22): Materials/ShrubCoreInstanced.mat (_SHRUB_CORE + _SHRUB_INSTANCED). Set
    // before the first Tick. Null, or no variant built with a leaf shell: no core buffers, dispatches or draws (a shell
    // without it draws its leaves without cores). Drawn and cast with the leaves (keys 2, 3): CSLeafCull a third time on
    // the core records with the core variant table, its own counters and lists.
    public Material coreMaterial;
    public bool blobsCast = true;                  // they cast the crown's shadow in place of the leaves, near ones too
    public bool drawBlobs = true;                  // leaf blobs on / off (their shadows too): off = the leaves alone, as before
    Material _blobMat, _blobShadowMat;              // made from the leaf material, so the light is the same
    GraphicsBuffer _coreShape;
    bool HasBlobs => _packed.blobs;
    int CoreCap => Mathf.Max(HasBlobs ? 16384 : 1, _settings.coreListCapacity);      // a tree has some 100 blobs, and a wood casts
    Material CoreMat => HasBlobs ? _blobMat : coreMaterial;
    public int BerryCount { get { int n = 0; foreach (var d in _variants) n += d.BerryCount; return n; } }
    public int FlowerCount { get { int n = 0; foreach (var d in _variants) n += d.FlowerCount; return n; } }

    public ShrubSystemSettings Settings => _settings;
    public ShrubSystemStats Stats => _stats;
    public int VariantCount => _variants.Count;
    public int InstanceCount => _aliveCount;
    public int SegmentsStepped { get; private set; }
    public int WindSlotsActive { get; private set; }
    public ShrubData Variant(int i) => _variants[i];

    static CustomSampler s_windSampler, s_cullSampler;
    static CustomSampler WindSampler => s_windSampler ??= CustomSampler.Create(ShrubRenderer.WindSamplerName, true);
    static CustomSampler CullSampler => s_cullSampler ??= CustomSampler.Create(ShrubRenderer.CullSamplerName, true);

    readonly ShrubSpecies _species;
    readonly ComputeShader _cs;
    readonly Material _barkMat, _leafMat, _tubeMat;
    Material _barkCutMat;   // _barkMat + _SHRUB_CUT (fix round 2): the bark lists of instances holding a cut record
    readonly ShrubSystemSettings _settings;
    readonly int _kStep, _kClear, _kInstCull, _kLeafCull, _kFinalize, _kTubeCull;
    readonly int _kPadArgs = -1, _kPadCull = -1, _kLeafCullTree = -1;   // Task 7d (-1: an old compute without them)
    readonly int _kFramePrev = -1;   // Task 7f fix round 1
    readonly int _kSnowPose = -1;    // Task 7k fix round 1 (CSSnowPose)

    // variants (CPU)
    readonly List<ShrubData> _variants = new List<ShrubData>();
    readonly List<ShrubVariant> _variantRest = new List<ShrubVariant>();   // rest AABB only, before packing
    ShrubSystemCpu.Packed _packed;
    bool _variantsDirty;
    int _meshLists;
    int[] _meshVerts;   // per mesh list: the LOD mesh's vertex count (stats)
    // instances (CPU)
    readonly List<ShrubInstance> _instances = new List<ShrubInstance>();
    readonly List<Vector3> _positions = new List<Vector3>();
    readonly List<bool> _alive = new List<bool>();
    readonly List<Vector3> _boxCentre = new List<Vector3>(), _boxHalf = new List<Vector3>();
    readonly List<bool> _far = new List<bool>();   // SetFar: something else draws it
    int _seenFrame = -10; bool _idle; float _bladeSum; int _bladeCount;
    float _bladeMin = float.MaxValue, _bladeMax;
    // What this camera may see (Look): per instance bit 0 itself, bit 1 a shadow of it; the boxes of both; nearest and farthest (m); scale over distance
    byte[] _see = new byte[0]; int[] _seenAt = new int[0];
    Bounds _camBox, _castBox; bool _camAny, _castAny; float _nearest, _farthest, _largest, _smallest, _snowyAt = -1000f;
    Bounds[] _listBox = new Bounds[0];
    readonly Stack<int> _free = new Stack<int>();
    readonly List<int> _dirty = new List<int>();
    int _aliveCount;
    Bounds _allBounds;
    bool _boundsDirty = true;
    // wind slots
    int[] _slotOf, _instanceOfSlot, _slotOfBefore;
    float[] _slotAge, _slotLeave;
    bool[] _slotReset;
    uint[] _windSlotData;
    bool _windFrozen, _freezeNext;
    // driven trees (Task 7f): pinned slots, cut records, pieces (ShrubDrivenBook); per slot: the driven pose was uploaded
    // (the instance draws the slot only from then), the driven world box (centre w 1, extents; _ShrubSlotBox)
    readonly ShrubDrivenBook _book;
    bool[] _slotPosed;
    bool[] _slotBoxPending;   // released: the box is cleared (and the slot drawn) at the Step that resets it, not before
    Vector4[] _slotBoxData;
    GraphicsBuffer _cuts, _slotBox, _segNext, _segRings;
    uint[] _rangeScratch = new uint[0];   // SetSegStart's packed ranges (grown once to the segment stride)
    bool _poseWarned;
    // snow (Task 7k part 1): per-instance loads (ShrubSnowBook) and their GPU records (_ShrubSnow, float4 per instance
    // since fix round 2: + the eased far load)
    readonly ShrubSnowBook _snow;
    GraphicsBuffer _snowBuf;
    // fix round 1: per slot, a hand-back still ramping in (SHRUB_SLOT_FROMPOSE); the far trees' drooped rest poses
    // (CSSnowPose: 3 levels x the total segments x 3 float4; a 3-float4 stub until a tree has snow) with the holds / bends
    // they were built for; this frame's _ShrubSnowFar; the cull boxes' droop pad (m at scale 1) and the load it was made for
    bool[] _slotFromPose;
    // fix round 2: per slot, its frames' weight against the far pose the tree drew (0 -> 1 over SlotDrawSeconds after it
    // is taken, back to 0 before it is freed; _WindSlots word 3, CSStep's drawW)
    float[] _slotDraw;
    GraphicsBuffer _snowPoseBuf;
    bool _snowPosesBuilt;
    float _snowPoseHolds = -1f, _snowPoseBends = -1f, _snowPoseGlobal = -1f, _snowPadLoad, _snowPad;
    Vector4 _snowFar;
    // GPU
    GraphicsBuffer _variantBuf, _segments, _depthStart, _segVolume, _volumes, _leaves, _segState, _segFrames, _volState;
    GraphicsBuffer _instanceBuf, _windSlots, _listed, _partList, _leafIndices, _tubes;
    // ground-aware tips (tipClearance > 0): ShrubGround.Grid per instance, 5 float4 each (5 in all when off)
    GraphicsBuffer _groundBuf;
    Vector4[] _groundData;
    readonly Vector4[] _groundOne = new Vector4[ShrubGround.Grid.Float4s];
    float _groundLift;   // 0.5 x tipClearance; 0 = no clamp (the hazel)
    readonly GraphicsBuffer[] _tubeIdx = new GraphicsBuffer[ShrubTubeCpu.Bins];   // template index buffer per bin
    GraphicsBuffer _counters, _args, _dispatch, _dispatchArgs, _meshCounters, _meshArgs, _meshInit;
    GraphicsBuffer _statsCounters, _statsMesh;
    // berries and flowers: packed records, the part variant table, lists (near | far | shadow), 43 counter words + the
    // same-size args, a scratch dispatch buffer (CSShrubClear writes one; the real one keeps the listed instances), the card
    // indices, the stats copy
    GraphicsBuffer _parts, _partVariantBuf, _berryList, _partCounters, _partArgs, _partDispatch, _partIndices, _statsPartCounters;
    MaterialPropertyBlock _mpbPartNear, _mpbPartFar, _mpbPartShadow;
    readonly int[] _i4PartIdx = new int[4], _i4PartOff = new int[4], _i4PartCaps = new int[4];
    // volume cores: packed records, binding words, the core variant table, lists (near | far | shadow), counters + args,
    // the core index buffer
    GraphicsBuffer _cores, _coreBind, _coreVariantBuf, _coreList, _coreCounters, _coreArgs, _coreIndices;
    MaterialPropertyBlock _mpbCoreNear, _mpbCoreFar, _mpbCoreShadow;
    readonly int[] _i4CoreIdx = new int[4], _i4CoreOff = new int[4], _i4CoreCaps = new int[4];
    // clump cards (GPU trees Task 7b): packed records, the card variant table (rest box = the crown), lists (near | far |
    // shadow), counters + args; drawn with the leaf material and the leaf index buffer (a card has the leaf strip's ids)
    GraphicsBuffer _cards, _cardVariantBuf, _cardList, _cardCounters, _cardArgs;
    MaterialPropertyBlock _mpbCardNear, _mpbCardFar, _mpbCardShadow;
    readonly int[] _i4CardIdx = new int[4], _i4CardOff = new int[4], _i4CardCaps = new int[4];
    bool _cardsCulled, _statsHadCards;
    GraphicsBuffer _statsCardCounters;
    // tree leaves drawn fast (Task 7d): the drawn-leaf record pool (leaves, then cards), per (listed instance, volume) pad
    // flags, the pads' bounds (leaves, cards: ShrubLeafLod.PackPadBounds); the mid LOD list's offset in _partList
    GraphicsBuffer _cells;   // ShrubSystemCpu.PackCells: per variant
    GraphicsBuffer _drawn, _padFlags, _padBoundsLeaf, _padBoundsCard;
    GraphicsBuffer _lobes;   // Task 7h: the crown-normal centre per packed volume (ShrubLeafLod.PackLobes; w 0 = none)
    int _offMid, _drawnLeafCap, _drawnCardCap, _drawnFor;
    bool _cullLod, _cullQuadShadow, _statsQuadShadow, _poolWarned;   // the toggles the last cull used (draws, stats)
    bool _prepCulled, _statsHadPrep;   // this camera's cull wrote records; the stats camera's last one did
    MaterialPropertyBlock _mpbMid, _mpbCardMid;
    uint[] _statsK;
    uint[] _statsP;
    bool _partsCulled, _statsHadParts;   // this camera's cull ran the parts; the stats camera's last one did
    CommandBuffer _windCmd, _cullCmd;
    int _offNear, _offFar, _offShadow, _offTube, _offBark;
    MaterialPropertyBlock _mpbNear, _mpbFar, _mpbShadow;
    MaterialPropertyBlock[] _mpbBark;
    readonly MaterialPropertyBlock[] _mpbTube = new MaterialPropertyBlock[4];   // bins 0-2, shadow
    readonly ShrubInstance[] _one = new ShrubInstance[1];   // UploadDirty's sub-range scratch
    bool[] _listUsed, _listUsedStats;   // this camera's draw estimate; the stats camera's copy (FillStats)
    readonly int[] _i4LeafIdx2 = new int[4], _i4Drawn = new int[4], _i4CardIdx2 = new int[4], _i4CardDrawn = new int[4];
    readonly int[] _i4LeafIdx = new int[4], _i4TubeIdx = new int[4], _i4Offsets = new int[4], _i4TubeOff = new int[4], _i4Caps = new int[4], _i4Dispatch = new int[4];
    readonly Plane[] _planes = new Plane[6];
    readonly Vector4[] _planeVec = new Vector4[6];
    readonly Vector4[] _noMips = new Vector4[GrassHiZCpu.MaxMips];
    readonly Vector4[] _benders = new Vector4[MaxBenders * 2];
    readonly Vector4[] _benderY = new Vector4[MaxBenders];
    readonly List<KeyValuePair<float, int>> _benderCand = new List<KeyValuePair<float, int>>();
    ShrubSystemStats _stats;
    float _nextStats;
    bool _statsPending;
    int _statsGen;
    uint[] _statsC, _statsM;
    bool _disposed;

    static readonly int
        kVariants = Shader.PropertyToID("_Variants"), kInstances = Shader.PropertyToID("_Instances"),
        kSegments = Shader.PropertyToID("_Segments"), kDepthStart = Shader.PropertyToID("_DepthStart"),
        kSegVolume = Shader.PropertyToID("_SegVolume"), kVolumes = Shader.PropertyToID("_Volumes"),
        kLeaves = Shader.PropertyToID("_Leaves"), kWindSlots = Shader.PropertyToID("_WindSlots"),
        kSegState = Shader.PropertyToID("_SegState"), kSegFrames = Shader.PropertyToID("_SegFrames"),
        kVolState = Shader.PropertyToID("_VolState"), kSegFramesRO = Shader.PropertyToID("_SegFramesRO"),
        kCounters = Shader.PropertyToID("_ShrubCounters"), kDispatch = Shader.PropertyToID("_ShrubDispatch"),
        kMeshCounters = Shader.PropertyToID("_ShrubMeshCounters"), kMeshInit = Shader.PropertyToID("_ShrubMeshInit"),
        kPartList = Shader.PropertyToID("_ShrubPartList"), kListed = Shader.PropertyToID("_ShrubListedInstances"),
        kInstanceCount = Shader.PropertyToID("_InstanceCount"), kSegStride = Shader.PropertyToID("_SegStride"),
        kVolStride = Shader.PropertyToID("_VolStride"), kMaxDepth = Shader.PropertyToID("_MaxDepthEntries"),
        kMeshWords = Shader.PropertyToID("_MeshWords"), kLeafIndexCounts = Shader.PropertyToID("_LeafIndexCounts"),
        kTubeIndexCounts = Shader.PropertyToID("_TubeIndexCounts"), kListOffsets = Shader.PropertyToID("_ShrubListOffsets"),
        kTubeOffsets = Shader.PropertyToID("_ShrubTubeOffsets"), kCaps = Shader.PropertyToID("_ShrubCaps"),
        kDispatchInit = Shader.PropertyToID("_ShrubDispatchInit"), kBarkLod = Shader.PropertyToID("_ShrubBarkLod"),
        kStep = Shader.PropertyToID("_Step"), kBenders = Shader.PropertyToID("_ShrubBenders"),
        kBenderY = Shader.PropertyToID("_ShrubBenderY"), kBenderCount = Shader.PropertyToID("_ShrubBenderCount"),
        kEye = Shader.PropertyToID("_ShrubEye"), kThin = Shader.PropertyToID("_ShrubThin"),
        kFrustum = Shader.PropertyToID("_ShrubFrustum"), kSun = Shader.PropertyToID("_ShrubSun"),
        kShadow = Shader.PropertyToID("_ShrubShadow"), kReach0 = Shader.PropertyToID("_ShrubWindReach0"),
        kReachK = Shader.PropertyToID("_ShrubWindReachK"),
        kInstanceGround = Shader.PropertyToID("_InstanceGround"), kGroundLift = Shader.PropertyToID("_ShrubGroundLift"),
        kWindBend = Shader.PropertyToID("_ShrubWindBend"), kWindHz = Shader.PropertyToID("_ShrubWindHz"),
        kWindTurb = Shader.PropertyToID("_ShrubWindTurb"), kWindResp = Shader.PropertyToID("_ShrubWindResp"),
        kSnow = Shader.PropertyToID("_ShrubSnow"), kTreeSnow = Shader.PropertyToID("_TreeSnow"),   // Task 7k
        kSnowPose = Shader.PropertyToID("_ShrubSnowPose"), kSnowPoseRW = Shader.PropertyToID("_ShrubSnowPoseRW"),
        kSnowFar = Shader.PropertyToID("_ShrubSnowFar"),   // Task 7k fix round 1
        kHiZ = Shader.PropertyToID("_ShrubHiZ"), kHiZViewProj = Shader.PropertyToID("_ShrubHiZViewProj"),
        kHiZSize = Shader.PropertyToID("_ShrubHiZSize"), kHiZMips = Shader.PropertyToID("_ShrubHiZMips"),
        kHiZParams = Shader.PropertyToID("_ShrubHiZParams"), kHiZCamFwd = Shader.PropertyToID("_ShrubHiZCamFwd"),
        kWindTex = Shader.PropertyToID("_WindTex"), kWindOrigin = Shader.PropertyToID("_WindOrigin"),
        kWindGlobal = Shader.PropertyToID("_WindGlobal"), kWindSwayTime = Shader.PropertyToID("_WindSwayTime"),
        // shader (property blocks)
        kShVariants = Shader.PropertyToID("_ShrubVariants"), kShInstances = Shader.PropertyToID("_ShrubInstances"),
        kShListOffset = Shader.PropertyToID("_ShrubListOffset"), kShSegStride = Shader.PropertyToID("_ShrubSegStride"),
        kShVolStride = Shader.PropertyToID("_ShrubVolStride"), kShade = Shader.PropertyToID("_ShrubShade"),
        kDebug = Shader.PropertyToID("_ShrubDebug"), kLodFade = Shader.PropertyToID("_ShrubLodFade"),
        kLeafRegion = Shader.PropertyToID("_ShrubLeafRegion"),
        kBarkTile = Shader.PropertyToID("_BarkTile"), kBarkTint = Shader.PropertyToID("_BarkTint"),
        kYoungTint = Shader.PropertyToID("_YoungBarkTint"), kLeafTop = Shader.PropertyToID("_LeafTop"),
        kLeafUnder = Shader.PropertyToID("_LeafUnder"), kLeafAutumn = Shader.PropertyToID("_LeafAutumn"),
        kTranslucency = Shader.PropertyToID("_Translucency"), kYellow = Shader.PropertyToID("_YellowFrac"),
        kDamage = Shader.PropertyToID("_DamageFrac"), kWidth = Shader.PropertyToID("_WidthRatio"),
        kTeeth = Shader.PropertyToID("_Teeth"),
        // tubes (Task 6)
        kTubes = Shader.PropertyToID("_Tubes"), kTubeLod = Shader.PropertyToID("_ShrubTubeLod"),
        kShTubes = Shader.PropertyToID("_ShrubTubes"), kShTubeBin = Shader.PropertyToID("_ShrubTubeBin"),
        kShTubeBark0 = Shader.PropertyToID("_ShrubTubeBark0"), kShTubeBark1 = Shader.PropertyToID("_ShrubTubeBark1"),
        kShParts = Shader.PropertyToID("_ShrubParts"),
        kCoreCull = Shader.PropertyToID("_ShrubCoreCull"), kShCores = Shader.PropertyToID("_ShrubCores"),
        kShCoreBind = Shader.PropertyToID("_ShrubCoreBind"), kShCoreShape = Shader.PropertyToID("_ShrubCoreShape"),
        // tree leaves drawn fast (Task 7d)
        kLeafIndexCounts2 = Shader.PropertyToID("_LeafIndexCounts2"), kDrawnCaps = Shader.PropertyToID("_ShrubDrawnCaps"),
        kPrep = Shader.PropertyToID("_ShrubPrep"), kPrepLook = Shader.PropertyToID("_ShrubPrepLook"),
        kClumpC = Shader.PropertyToID("_ShrubClump"), kLeafLod = Shader.PropertyToID("_ShrubLeafLod"),
        kLeafPx = Shader.PropertyToID("_ShrubLeafPx"), kBarkShadow = Shader.PropertyToID("_ShrubBarkShadow"),
        kShadowLeaf = Shader.PropertyToID("_ShrubShadowLeaf"), kVolStateRO = Shader.PropertyToID("_VolStateRO"),
        kCells = Shader.PropertyToID("_ShrubCells"), kPadBounds = Shader.PropertyToID("_PadBounds"), kPadFlags = Shader.PropertyToID("_ShrubPadFlags"),
        kLobes = Shader.PropertyToID("_ShrubLobes"), kCrownNormalC = Shader.PropertyToID("_ShrubCrownNormal"), kCloudC = Shader.PropertyToID("_ShrubCloud"),
        kDrawn = Shader.PropertyToID("_ShrubDrawn"), kLeafPrepOn = Shader.PropertyToID("_ShrubLeafPrep"),
        kBillboardMax = Shader.PropertyToID("_BillboardMax"), kInnerShade = Shader.PropertyToID("_InnerShade"),
        // driven trees (Task 7f)
        kCuts = Shader.PropertyToID("_ShrubCuts"), kSlotBox = Shader.PropertyToID("_ShrubSlotBox"),
        kFramePrev = Shader.PropertyToID("_FramePrev"), kSegNext = Shader.PropertyToID("_ShrubSegNext"),
        kSegRings = Shader.PropertyToID("_ShrubSegRings"), kBarkLodIndex = Shader.PropertyToID("_ShrubBarkLodIndex");

    // tube: Materials/ShrubTube.mat (_SHRUB_TUBE); may be null (barkMode Tubes then draws the mesh bark).
    public ShrubSystem(ShrubSpecies species, ComputeShader compute, Material barkInstanced, Material leafInstanced, Material tube,
                       ShrubSystemSettings settings)
    {
        _species = species;
        _cs = compute;
        _barkMat = barkInstanced;
        _leafMat = leafInstanced;
        _tubeMat = tube;
        _settings = settings ?? new ShrubSystemSettings();
        _groundLift = species != null && species.build != null && species.build.rootCaneTips && species.build.tipClearance > 0f
            ? 0.5f * species.build.tipClearance : 0f;
        if (_species == null || _species.grammar == null) Debug.LogWarning("ShrubSystem: no species / grammar");
        if (_cs == null || _barkMat == null || _leafMat == null) Debug.LogWarning("ShrubSystem: assign the compute and both instanced materials");
        if (_barkMat != null && !_barkMat.IsKeywordEnabled("_SHRUB_INSTANCED"))
            Debug.LogWarning("ShrubSystem: the bark material has no _SHRUB_INSTANCED (Materials/ShrubBarkInstanced.mat)");
        if (_leafMat != null && !(_leafMat.IsKeywordEnabled("_SHRUB_INSTANCED") && (_leafMat.IsKeywordEnabled("_SHRUB_LEAF") || _leafMat.IsKeywordEnabled("_SHRUB_TREELEAF"))))
            Debug.LogWarning("ShrubSystem: the leaf material needs _SHRUB_LEAF and _SHRUB_INSTANCED (Materials/ShrubLeafInstanced.mat)");
        if (_leafMat != null && _species != null && _species.UsesTreeLeaf != _leafMat.IsKeywordEnabled("_SHRUB_TREELEAF"))
            Debug.LogWarning($"ShrubSystem: species leafShape {_species.leafShape} wants " + (_species.UsesTreeLeaf ? "Materials/TreeLeafInstanced.mat (_SHRUB_TREELEAF)" : "Materials/ShrubLeafInstanced.mat (_SHRUB_LEAF)"));
        if (_tubeMat != null && !_tubeMat.IsKeywordEnabled("_SHRUB_TUBE"))
            Debug.LogWarning("ShrubSystem: the tube material has no _SHRUB_TUBE (Materials/ShrubTube.mat)");
        if (_cs != null)
        {
            _kStep = _cs.FindKernel("CSStep");
            _kClear = _cs.FindKernel("CSShrubClear");
            _kInstCull = _cs.FindKernel("CSInstanceCull");
            _kLeafCull = _cs.FindKernel("CSLeafCull");
            _kFinalize = _cs.FindKernel("CSFinalize");
            _kTubeCull = _cs.FindKernel("CSTubeCull");
            if (_cs.HasKernel("CSLeafCullTree"))
            {
                _kPadArgs = _cs.FindKernel("CSPadArgs");
                _kPadCull = _cs.FindKernel("CSPadCull");
                _kLeafCullTree = _cs.FindKernel("CSLeafCullTree");
            }
            if (_cs.HasKernel("CSFramePrev")) _kFramePrev = _cs.FindKernel("CSFramePrev");
            if (_cs.HasKernel("CSSnowPose")) _kSnowPose = _cs.FindKernel("CSSnowPose");
        }
        int cap = Mathf.Clamp(_settings.instanceCapacity, 1, 65535);
        _slotOf = new int[cap];
        _slotOfBefore = new int[cap];
        for (int i = 0; i < cap; i++) _slotOf[i] = -1;
        int pool = Mathf.Max(1, _settings.windPool);
        _instanceOfSlot = new int[pool];
        for (int s = 0; s < pool; s++) _instanceOfSlot[s] = -1;
        _slotAge = new float[pool];
        _slotLeave = new float[pool];
        for (int s = 0; s < pool; s++) _slotLeave[s] = -1f;
        _slotReset = new bool[pool];
        _windSlotData = new uint[pool * 4];
        _book = new ShrubDrivenBook(cap, pool, 1);
        _snow = new ShrubSnowBook(cap);
        _slotPosed = new bool[pool];
        _slotFromPose = new bool[pool];
        _slotDraw = new float[pool];
        _slotBoxPending = new bool[pool];
        _slotBoxData = new Vector4[pool * 2];
        RenderPipelineManager.beginCameraRendering += OnBeginCamera;
    }

    // ---- variants and instances ------------------------------------------------------------------------------------
    // Builds one variant of the species (once; instances share it). -1 when the build fails.
    // Add every variant before the instances: a variant added later repacks the shared buffers on the next Tick, and
    // every wind slot restarts from rest (one visible settle of every moving shrub).
    // groundObj (tipClearance > 0 only; ShrubGround.ObjectGround of the instance it is built for): the ground in the
    // variant's object space, so the cane tips end tipClearance above it. A variant built for one ground is right only
    // for instances standing on that ground (the lab builds one per bramble); null = flat y = 0.
    public int AddVariant(uint seed, Func<float, float, float> groundObj = null)
    {
        if (_disposed || _species == null || _species.grammar == null) return -1;
        if (_aliveCount > 0 && _segments != null)
            Debug.LogWarning("ShrubSystem: AddVariant after instances were drawn repacks the variants and resets every wind slot to rest; add variants first");
        return AddVariantData(ShrubBuild.Build(_species, seed, groundObj), seed);
    }

    // A variant built elsewhere (GPU trees plan Task 7e: GpuFloraLab builds the grove on worker threads, ShrubBuild.BuildMany
    // + CreateMeshes, and lends the same data to its ShrubRenderers). The system takes ownership: Dispose destroys its
    // Bark / BarkLods meshes, so a renderer that shares it must not (ShrubRenderer.SetShared). It must be this species'
    // build. -1 (and nothing owned: the caller still holds the meshes) when it is empty or the system is gone.
    public int AddVariant(ShrubData built)
    {
        if (_disposed || built == null) return -1;
        if (_aliveCount > 0 && _segments != null)
            Debug.LogWarning("ShrubSystem: AddVariant after instances were drawn repacks the variants and resets every wind slot to rest; add variants first");
        return AddVariantData(built, built.Seed);
    }

    int AddVariantData(ShrubData d, uint seed)
    {
        if (d == null || d.Segments == null || d.Segments.Length == 0) { Debug.LogWarning("ShrubSystem: variant " + seed + " built nothing"); return -1; }
        ShrubSystemCpu.RestBounds(d, out Vector3 c, out Vector3 e);
        _variants.Add(d);
        if (d.Leaves != null) { foreach (ShrubLeaf l in d.Leaves) { float bl = l.BladeLength; _bladeSum += bl; _bladeMin = Mathf.Min(_bladeMin, bl); _bladeMax = Mathf.Max(_bladeMax, bl); } _bladeCount += d.Leaves.Length; }
        _variantRest.Add(new ShrubVariant { restCentre = c, restExtents = e });
        _variantsDirty = true;
        return _variants.Count - 1;
    }

    // A placed shrub (instances do not move). -1 when the variant is unknown or the capacity is full.
    // worldGround (tipClearance > 0 only): the world ground (height at x, z) the wind clamps the segment ends against,
    // gridded once here (ShrubGround.InstanceGrid); null = the instance's own y = 0 plane.
    public int AddInstance(int variant, Vector3 pos, Quaternion rot, float scale, Func<float, float, float> worldGround = null)
    {
        if (_disposed || variant < 0 || variant >= _variants.Count) return -1;
        int id;
        if (_free.Count > 0) id = _free.Pop();
        else
        {
            id = _instances.Count;
            if (id >= _slotOf.Length) { Debug.LogWarning("ShrubSystem: instanceCapacity " + _slotOf.Length + " reached"); return -1; }
            _instances.Add(default); _positions.Add(default); _alive.Add(false); _boxCentre.Add(default); _boxHalf.Add(default); _far.Add(false);
        }
        float n = Mathf.Sqrt(rot.x * rot.x + rot.y * rot.y + rot.z * rot.z + rot.w * rot.w);
        if (!(n > 1e-6f)) rot = Quaternion.identity; else rot = new Quaternion(rot.x / n, rot.y / n, rot.z / n, rot.w / n);
        scale = Mathf.Max(1e-3f, scale);
        _instances[id] = new ShrubInstance
        {
            posScale = new Vector4(pos.x, pos.y, pos.z, scale),
            rotation = new Vector4(rot.x, rot.y, rot.z, rot.w),
            variant = (uint)variant,
            windSlot = ShrubInstance.RestPose,
            hash = WorldHash(pos, (uint)variant),
            flags = ShrubInstance.FlagAlive,
        };
        _positions[id] = pos;
        _alive[id] = true;
        Bounds box = ShrubSystemCpu.InstanceBounds(_variantRest[variant], pos, rot, scale);
        _boxCentre[id] = box.center; _boxHalf[id] = box.extents; _far[id] = false;
        if (_groundLift > 0f)
        {
            _groundData ??= new Vector4[_slotOf.Length * ShrubGround.Grid.Float4s];
            ShrubGround.InstanceGrid(_variants[variant], worldGround, pos, rot, scale).CopyTo(_groundData, id * ShrubGround.Grid.Float4s);
        }
        _slotOf[id] = -1;
        _snow.Reset(id);   // Task 7k: a new instance (or a reused id) reads the global snow
        _aliveCount++;
        _dirty.Add(id);
        _boundsDirty = true;
        return id;
    }

    public void RemoveInstance(int id)
    {
        if (_disposed || id < 0 || id >= _instances.Count || !_alive[id]) return;
        // driven trees (Task 7f): its pinned slot, cut record and piece links go with it
        int ds = _book.Unpin(id, _slotOf);
        if (ds >= 0) { _slotPosed[ds] = false; SetSlotBox(ds, false, default); }
        {
            int ws = _slotOf[id];   // a released slot whose box was still pending
            if (ws >= 0 && ws < _slotBoxPending.Length && _slotBoxPending[ws]) { _slotBoxPending[ws] = false; SetSlotBox(ws, false, default); }
        }
        _book.Forget(id);
        _snow.Reset(id);
        _alive[id] = false;
        var r = _instances[id];
        r.flags = 0u;
        r.windSlot = ShrubInstance.RestPose;
        _instances[id] = r;
        int s = _slotOf[id];
        if (s >= 0 && s < _instanceOfSlot.Length && _instanceOfSlot[s] == id) _instanceOfSlot[s] = -1;
        _slotOf[id] = -1;
        _free.Push(id);
        _aliveCount--;
        _dirty.Add(id);
        _boundsDirty = true;
    }

    // Far away something simpler stands for it (PlantPictures): the instance keeps its place but costs nothing here. A driven,
    // cut or removed one stays (false). Takes effect with the next Tick.
    public bool SetFar(int instance, bool far)
    {
        if (_disposed || !Alive(instance)) return false;
        if (far && (_book.CutOf(instance) >= 0 || (_slotOf[instance] >= 0 && _book.Pinned(_slotOf[instance])))) far = false;
        if (_far[instance] == far) return far;
        _far[instance] = far;
        var r = _instances[instance];
        r.flags = far ? r.flags & ~ShrubInstance.FlagAlive : r.flags | ShrubInstance.FlagAlive;
        _instances[instance] = r;
        _dirty.Add(instance);
        return far;
    }
    public bool Stands(int instance) => !_disposed && Alive(instance);
    // Would this camera see any of them, or a shadow of one? No wider than CSInstanceCull's own tests, so nothing is lost
    public static bool skipEmpty = true;      // off: all draws of a system in view are sent and all its slots stepped (to compare)
    // For each of them as well: draws that cannot hold anything are not sent, and the ones that are have a box no larger than what is in them
    // (URP then leaves out the shadow cascades it does not touch)
    bool AnyInView(Vector3 eye)
    {
        _camAny = _castAny = false; _nearest = float.MaxValue; _farthest = 0f; _largest = 0f; _smallest = float.MaxValue;
        if (_see.Length < _instances.Count) { int n = Mathf.Max(16, 2 * _instances.Count); Array.Resize(ref _see, n); Array.Resize(ref _seenAt, n); }
        int now = Time.frameCount;
        float shadow = ShadowDistance(); Vector3 sun = SunDirection();
        bool casts = _settings.shadows != ShadowCastingMode.Off && shadow > 0f && sun != Vector3.zero && (leafShadows || barkShadows);
        Vector3 sweep = 15f * sun, wide = new Vector3(Mathf.Abs(sweep.x), Mathf.Abs(sweep.y), Mathf.Abs(sweep.z));
        for (int i = 0; i < _instances.Count; i++)
        {
            _see[i] = 0;
            if (!_alive[i] || _far[i]) continue;
            Vector3 c = _boxCentre[i], e = _boxHalf[i];
            if (_snowPad > 0f) e += _snowPad * _instances[i].posScale.w * Vector3.one;
            e += 0.05f * Vector3.one;      // the card's floats are not these
            var box = new Bounds(c, 2f * e); float d = (c - eye).magnitude, r = e.magnitude; int see = 0;
            if (GeometryUtility.TestPlanesAABB(_planes, box))
            {
                see = 1; float near = Mathf.Max(d - r, 1e-3f), scale = _instances[i].posScale.w;
                if (_camAny) _camBox.Encapsulate(box); else { _camBox = box; _camAny = true; }
                _nearest = Mathf.Min(_nearest, near); _farthest = Mathf.Max(_farthest, d + r); _largest = Mathf.Max(_largest, scale / near); _smallest = Mathf.Min(_smallest, scale / (d + r));
            }
            if (casts && d < shadow + r && GeometryUtility.TestPlanesAABB(_planes, new Bounds(c + sweep, 2f * (e + wide))))
            {
                see |= 2; if (_castAny) _castBox.Encapsulate(box); else { _castBox = box; _castAny = true; }
            }
            if (see == 0) continue;
            _see[i] = (byte)see; _seenAt[i] = now;
        }
        if (!skipEmpty && (_camAny || _castAny))
        {
            // as before 2026-12-26, to compare: everything is sent, with the box of all plants
            _castAny |= casts; _camAny = true; _camBox = _castBox = _allBounds; _nearest = 0f; _farthest = float.MaxValue; _largest = float.MaxValue; _smallest = 0f;
            for (int i = 0; i < _instances.Count; i++) if (_alive[i] && !_far[i]) { _see[i] = 3; _seenAt[i] = now; }
            return true;
        }
        // a driven plant's leaves pick their detail where they grew, not where they lie: no guess about distances then
        if (_book.PinnedCount > 0) { _nearest = 0f; _farthest = float.MaxValue; _largest = float.MaxValue; _smallest = 0f; }
        return _camAny || _castAny;
    }
    // Can a list switched at z metres (dithered over +-1.5) hold a near / a far one
    bool NearList(float z) => _nearest < z + 2f;
    bool FarList(float z) => _farthest > z - 2f;
    // = CSLeafCullTree's pick of 0 near, 1 far, 2 mid by the blade's pixels, dithered +-20 %; the largest that is kept grows by LeafPxGrow
    bool LeafList(Camera cam, int lod)
    {
        if (!(_prepCulled && _cullLod) || cam == null) { float z = ThinParams().z; return lod == 0 ? NearList(z) : lod == 1 && FarList(z); }
        float focal = ShrubLeafLod.FocalPixels(!cam.orthographic ? cam.fieldOfView : 60f, cam.pixelHeight);
        Vector2 px = ShrubLeafLod.CardLodPixels(_settings.leafLodPixels, _species != null ? _species.build : null, ShrubCardKind.None);
        float y = px.x, z2 = Mathf.Min(px.y, px.x), most = 1.02f * _bladeMax * LeafPxGrow * _largest * focal, least = 0.98f * _bladeMin * _smallest * focal;
        return lod == 0 ? most >= 0.8f * y : lod == 1 ? least < 1.2f * z2 : most >= 0.8f * z2 && least < 1.2f * y;
    }
    // The blobs a camera sees: near and far mesh
    float CoreSwitch => HasBlobs ? 90f : ThinParams().z;
    bool CoreSeen => _camAny && (!HasBlobs || (_species.build.blobsSeen && _farthest > BlobFrom - 0.5f));
    // Blobs cast for every leaf (= CSPadCull's blobs)
    bool BlobsCastAll => skipEmpty && HasBlobs && blobsCast && CoresActive && _prepCulled && padCull && _book.CutsUsed == 0;
    // A slot nobody has stepped yet must be, seen or not: its frames are another's
    bool AnyFreshSlot()
    {
        for (int s = 0; s < _instanceOfSlot.Length; s++) if (_instanceOfSlot[s] >= 0 && (_slotReset[s] || _slotBoxPending[s])) return true;
        return false;
    }

    public void SetWindDistance(float m) => _settings.windDistance = Mathf.Max(0f, m);

    // ---- driven trees (GPU trees plan 2026-12-23, Task 7f: the fire / wood-breaking tool) ---------------------------
    // Agreed with the wind/sky session (their consumer is written against these names). CPU bookkeeping in ShrubDrivenBook
    // (ShrubDriven.cs, harness-tested); the GPU side here, in ShrubSystem.compute and in Shrub.shader's tree bark.
    //   SetDriven / ReleaseDriven  pin / unpin the instance's wind slot (CSStep then leaves it to UploadPose)
    //   UploadPose                 the tool's frames + volume states into that slot, and its world box (cull, Hi-Z, shadow)
    //   ReserveCut / SetSegRange / SetSegStart / ClearCut  a cut record per instance (not per slot): one packed range
    //                              per local segment (PackRange); bark clamps t into it, leaves / cards / fronds outside it
    //                              are not kept, tube strands with every segment hidden are dropped
    //   AddPiece / RemovePiece     the fallen part: a second instance of the same variant, at the same transform
    //   Frames                     the frame buffer an instance is drawn with now
    // Not covered (known gaps): impostors ignore cuts; ShrubRenderer has none of this; the old leaf path (leafPrep off,
    // F5) ignores leaf cuts; tubes are dropped per whole strand only.
    public const int CutPool = ShrubDrivenBook.CutPool;

    // Pins a wind slot for the instance: its own, a free one, or (fix round 1) the slot of the unpinned instance farthest
    // from the wind eye, which drops to the rest pose. The allocator keeps it with the instance at any distance and CSStep
    // no longer steps it. A newly taken slot draws the rest pose until the first UploadPose. False only when every slot is
    // pinned (or the instance is unknown).
    public bool SetDriven(int instance)
    {
        if (_disposed || !Alive(instance)) return false;
        int before = _slotOf[instance];
        Camera cam = WindCamera();
        Vector3 eye = cam != null ? PlantCullFreeze.CullEye(cam, cam.transform.position) : _positions[instance];
        int s = _book.Pin(instance, _slotOf, _instanceOfSlot, _positions, eye, out int evicted);
        if (s < 0) return false;
        if (evicted >= 0)
        {
            // fix round 1 (review B): the farthest swaying instance gave up its slot; it draws the rest pose from now
            var e = _instances[evicted]; e.windSlot = ShrubInstance.RestPose; _instances[evicted] = e;
            if (_instanceBuf != null) { _one[0] = e; _instanceBuf.SetData(_one, 0, evicted, 1); } else _dirty.Add(evicted);
        }
        _slotLeave[s] = -1f;
        if (_slotBoxPending[s]) { _slotBoxPending[s] = false; SetSlotBox(s, false, default); }   // re-driven before the reset Step
        if (before != s)
        {
            _slotAge[s] = 0f;
            _slotPosed[s] = false;   // the slot's frames are a previous occupant's: rest until UploadPose
        }
        else
        {
            // its live wind frames: the tool takes over from them, held still (Prev = now: no motion-vector smear)
            _slotPosed[s] = _instances[instance].windSlot == (uint)s;
            if (_slotPosed[s]) FreezePrev(s, instance);
        }
        _snow.Refresh(instance, PoseCarries(instance));   // Task 7k: only a posed slot carries a load (fix round 1)
        return true;
    }

    // Unpins the instance's slot: it goes back to the wind from rest (the slot's reset flag is set; the wind ramps in, or
    // out and the slot is freed when the instance is past the wind distance). keepCut false also clears its cut.
    public void ReleaseDriven(int instance, bool keepCut)
    {
        if (_disposed || !Alive(instance)) return;
        int s = _book.Unpin(instance, _slotOf);
        if (s >= 0)
        {
            _slotReset[s] = true;
            _slotAge[s] = 0f;
            _slotLeave[s] = -1f;
            _slotFromPose[s] = _slotPosed[s];   // Task 7k fix round 1: the driven pose is in the frames: seed from it
            _slotDraw[s] = _slotPosed[s] ? 1f : 0f;   // fix round 2: a hand-back starts from its pose, not the far one
            _slotPosed[s] = false;
            // fix round 1: the box, the instance's slot and the bark-LOD centre change together at the Step that resets
            // the slot to rest (until then the slot still holds the driven pose, which the driven box covers)
            _slotBoxPending[s] = true;
        }
        if (!keepCut) ClearCut(instance);
        _snow.Refresh(instance, false);   // Task 7k: back in the wind, no pose carries the load (fix round 1)
    }

    // The driven pose: frames[0..frameCount) = the variant's local segments 0.., vols[0..volCount) its volumes (caller-owned
    // arrays, copied by sub-range SetData: no allocation). Prev fields = last frame's (motion vectors; a still pose: = now).
    // aabb (world) replaces the instance box for the cull, Hi-Z, shadow lists and the bark LOD while driven. Ignored (one
    // warning) when the instance is not driven; counts are clamped to the variant's.
    public void UploadPose(int instance, ShrubSegFrame[] frames, int frameCount, ShrubVolState[] vols, int volCount, Bounds aabb)
    {
        if (_disposed || !Alive(instance)) return;
        int s = _slotOf[instance];
        if (!_book.Pinned(s))
        {
            if (!_poseWarned) { _poseWarned = true; Debug.LogWarning("ShrubSystem.UploadPose: instance " + instance + " is not driven (SetDriven first)"); }
            return;
        }
        if (!EnsureGpu() || _segFrames == null) return;
        var d = _variants[(int)_instances[instance].variant];
        int nf = Mathf.Min(Mathf.Min(frameCount, frames != null ? frames.Length : 0), Mathf.Min(d.Segments.Length, _packed.segStride));
        int nv = Mathf.Min(Mathf.Min(volCount, vols != null ? vols.Length : 0), Mathf.Min(d.Volumes != null ? d.Volumes.Length : 0, _packed.volStride));
        if (nf > 0) _segFrames.SetData(frames, 0, s * _packed.segStride, nf);
        if (nv > 0) _volState.SetData(vols, 0, s * _packed.volStride, nv);
        SetSlotBox(s, true, aabb);
        _boxCentre[instance] = aabb.center; _boxHalf[instance] = aabb.extents;
        _allBounds.Encapsulate(aabb);
        if (!_slotPosed[s] || _instances[instance].windSlot != (uint)s)
        {
            _slotPosed[s] = true;
            var r = _instances[instance]; r.windSlot = (uint)s; _instances[instance] = r;
            _one[0] = r;
            _instanceBuf.SetData(_one, 0, instance, 1);   // now: this frame's cull already draws the pose
        }
        _snow.Refresh(instance, true);   // Task 7k fix round 1: posed now, so the pose may carry the load
    }

    // A cut record for the instance (its own if it has one), every range (0, 1). False when the pool (CutPool) is full.
    public bool ReserveCut(int instance)
    {
        if (_disposed || !Alive(instance)) return false;
        if (_cuts == null || _variantsDirty) EnsureGpu();   // the records' stride is the packed variants' (first Tick)
        bool had = _book.CutOf(instance) >= 0;
        if (!_book.ReserveCut(instance, out int rec)) return false;
        if (!had)
        {
            UploadCut(rec, _book.SegStride);
            SetInstanceCut(instance, rec);
        }
        return true;
    }

    // packed[0..count) = the ranges of the variant's local segments 0.. (PackRange); the rest keep theirs. False without
    // a cut record (ReserveCut) or when count is past the segment stride. No allocation (sub-range SetData).
    public bool SetSegRange(int instance, uint[] packed, int count)
    {
        if (_disposed || !Alive(instance)) return false;
        if (_cuts == null || _variantsDirty) EnsureGpu();
        if (!_book.SetRanges(instance, packed, count, out int rec)) return false;
        UploadCut(rec, count);
        return true;
    }

    // SetSegRange with (start[i], 1) per segment.
    public bool SetSegStart(int instance, float[] start)
    {
        if (start == null) return false;
        if (_rangeScratch.Length < start.Length) _rangeScratch = new uint[Mathf.Max(start.Length, _book.SegStride)];
        for (int i = 0; i < start.Length; i++) _rangeScratch[i] = PackRange(start[i], 1f);
        return SetSegRange(instance, _rangeScratch, start.Length);
    }

    // Frees the instance's cut record (it draws whole again).
    public void ClearCut(int instance)
    {
        if (_disposed || !Alive(instance)) return;
        int rec = _book.ClearCut(instance);
        if (rec < 0) return;
        UploadCut(rec, _book.SegStride);
        SetInstanceCut(instance, -1);
    }

    // The range word (fix round 2): from 12 bits | to 12 bits | run 8 bits (ShrubCut: q 0..4094 = q / 4096, 4095 = 1;
    // run 0 at the axis start, +1 after every gap). PackRange(start, end) = run 0.
    public static uint PackRange(float start, float end, int run = 0) => ShrubCut.PackRange(start, end, run);

    // The fallen part of instance: a new instance of the same variant at the same position, rotation and scale (same
    // ground grid), with its own cut record (set its inverse range, SetDriven + UploadPose it). At most
    // ShrubDrivenBook.MaxPiecesPerSource per source. The new id, or -1 (limit, instance or cut pool full, capacity).
    public int AddPiece(int instance)
    {
        if (_disposed || !Alive(instance) || !_book.CanAddPiece(instance)) return -1;
        var r = _instances[instance];
        var rot = new Quaternion(r.rotation.x, r.rotation.y, r.rotation.z, r.rotation.w);
        int id = AddInstance((int)r.variant, _positions[instance], rot, r.posScale.w);
        if (id < 0) return -1;
        if (_groundLift > 0f && _groundData != null)
            Array.Copy(_groundData, instance * ShrubGround.Grid.Float4s, _groundData, id * ShrubGround.Grid.Float4s, ShrubGround.Grid.Float4s);
        if (!ReserveCut(id)) { RemoveInstance(id); return -1; }
        _book.AddPiece(instance, id);
        _snow.Copy(instance, id, false);   // Task 7k: the piece keeps its source's snow; no pose yet (fix round 1)
        return id;
    }

    // Frees a piece (AddPiece): its instance, its driven slot and its cut record, also when its source was removed first
    // (an orphan; fix round 1). Not a piece: nothing.
    public void RemovePiece(int piece)
    {
        if (_disposed || !_book.IsPiece(piece) || !Alive(piece)) return;
        RemoveInstance(piece);
    }

    // The segment-frame buffer (ShrubSegFrame, 96 B) the instance is drawn with right now and its first frame (local
    // segment k at first + k): its wind slot or its posed driven slot. Rest pose: null, first = -1. Valid only until the
    // next Tick or variant rebuild (slots move, the pool is reallocated on a repack). ReserveCut, SetSegRange,
    // SetSegStart, UploadPose and AddPiece may run EnsureGpu, which repacks when a variant was added since the last
    // pack: call Frames again after any of them. A repack does not keep a driven pose: Frames returns null for a driven
    // instance after it, until the next UploadPose (the instance draws the rest pose meanwhile).
    public GraphicsBuffer Frames(int instance, out int first)
    {
        first = -1;
        if (_disposed || !Alive(instance) || _segFrames == null) return null;
        uint w = _instances[instance].windSlot;
        if (w == ShrubInstance.RestPose) return null;
        first = (int)w * _packed.segStride;
        return _segFrames;
    }

    public bool IsDriven(int instance) => Alive(instance) && _book.IsDriven(instance, _slotOf);
    public int PieceSource(int instance) => _book.SourceOf(instance);

    // ---- snow on trees (GPU trees plan Task 7k part 1; agreed with the weather session, SNOW_RULES.md) ----------------
    // SetSnow           the instance's load, kg/m2 of crown from above (what the plant holds, already limited by the
    //                   caller); negative = the global shader float _TreeSnow (the weather session sets it; this class only
    //                   reads it). Every instance starts at the global. Standing instances and pieces (AddPiece) alike; a
    //                   piece starts with its source's value. Unknown / removed ids and non-finite values are ignored.
    //                   Call on change (it is free when the value is the same); uploaded once per Tick.
    // SetSnowFromPose   on: while the instance is driven (SetDriven) or a piece, each segment's load is its uploaded
    //                   frame's pivotPrev.w (0 is a valid load: a limb that has shed), in place of SetSnow's. The record
    //                   layout is unchanged. Off (default): SetSnow's.
    // Undriven trees droop by ShrubSnowDroop in CSStep (one more wind-spring target, eased in, springs back); driven
    // instances get no droop from here (their pose carries it). ShrubSpecies.snowBends is the species' bends.
    public const float SnowGlobal = ShrubSnowBook.Global;

    public void SetSnow(int instance, float kgPerM2)
    {
        if (_disposed || !Alive(instance)) return;
        _snow.Set(instance, kgPerM2);
    }

    public void SetSnowFromPose(int instance, bool on)
    {
        if (_disposed || !Alive(instance)) return;
        _snow.SetFromPose(instance, on, PoseCarries(instance));
    }

    // As set (kg/m2, or SnowGlobal) / as asked; the GPU record (x load, y 1 = the pose carries it now).
    public float SnowOf(int instance) => Alive(instance) ? _snow.Load(instance) : SnowGlobal;
    public bool SnowFromPose(int instance) => Alive(instance) && _snow.FromPose(instance);
    public Vector2 SnowRecord(int instance) => Alive(instance) ? (Vector2)_snow.Records[instance] : new Vector2(SnowGlobal, 0f);
    // fix round 2: the whole GPU record (z the far load as eased, < 0 = settled on the global; w its rate)
    public Vector4 SnowFarRecord(int instance) => Alive(instance) ? _snow.Records[instance] : ShrubSnowBook.Default;
    public int SnowEasing => _snow.Easing;   // far loads still easing (tests / stats)

    void UploadSnow()
    {
        if (_snowBuf == null || _snow.Dirty.Count == 0) return;
        if (_snow.Dirty.Count > 64) _snowBuf.SetData(_snow.Records);
        else foreach (int i in _snow.Dirty) _snowBuf.SetData(_snow.Records, i, i, 1);
        _snow.ClearDirty();
    }

    bool Alive(int instance) => instance >= 0 && instance < _instances.Count && _alive[instance];

    // Task 7k fix round 1: the instance's frames are its driven pose (pinned and uploaded): only then can its pose carry
    // the load. A newly taken slot holds the previous occupant's frames until the first UploadPose; a piece whose
    // SetDriven failed has no frames.
    bool PoseCarries(int instance)
    {
        if (!Alive(instance)) return false;
        int s = _slotOf[instance];
        return s >= 0 && _book.Pinned(s) && _slotPosed[s];
    }

    // ---- far trees under snow (Task 7k fix round 1) -------------------------------------------------------------------
    // A tree without a wind slot draws its variant's drooped rest pose (CSSnowPose: levels 1..3 at holds x 1/3, 2/3, 1 and
    // level 4 at the global, scale 1, object -y down; Shrub.shader / ShrubSlotFrameRO: a tree on the global draws level 4,
    // one with its own load blends the two stored levels around its eased far load, fix round 2). Built on the GPU once a tree has snow; all four
    // rebuilt when the species' holds or bends change (> 1 %) or the variants are repacked, level 4 alone when the global
    // moves by more than SnowPoseGlobalStep kg/m2 (one small dispatch); the cull pad (the largest drooped end shift, CPU
    // ShrubWindModel.SnowPoseShift at 2 x the heaviest load seen) when that load grows past 10 %. No snow anywhere (the
    // global and every record 0): _ShrubSnowFar.x = 0, nothing is built or read.
    public const float SnowPoseGlobalStep = 0.05f;   // kg/m2 (~1 cm at a 25 kg pine's tips): what a slot may start off by
    public const uint SlotFromPose = 4u;   // = SHRUB_SLOT_FROMPOSE (_WindSlots word 1)
    float SnowBends => _species != null ? Mathf.Clamp01(_species.snowBends) : 0f;
    float SnowHolds => _species != null ? Mathf.Max(0f, _species.snowHolds) : 0f;

    // The global _TreeSnow as this species takes it (ShrubSnowDroop.GlobalLoad; bare 0 for now), kg/m2.
    public float GlobalSnowLoad
    {
        get
        {
            float raw = Shader.GetGlobalFloat(kTreeSnow);
            return raw > 0f && raw < 1e6f ? ShrubSnowDroop.GlobalLoad(raw, SnowHolds, 0f) : 0f;   // unset / NaN / absurd = 0
        }
    }

    // _ShrubSnowFar for this frame: x holds (0 = off), y the capped global, z total segments, w the cull pad (m at scale 1).
    Vector4 SnowFar()
    {
        float holds = SnowHolds, bends = SnowBends, global = GlobalSnowLoad;
        bool on = bends > 0f && holds > 0f && (global > 0f || _snow.Loaded > 0) && _kSnowPose >= 0 && _segments != null
                  && _variantBuf != null && _snowPoseBuf != null && EnsureSnowPoses(holds, bends, global);
        _snowFar = new Vector4(on ? holds : 0f, on ? _snowPoseGlobal : 0f, on ? _segments.count : 0f, on ? _snowPad : 0f);
        return _snowFar;
    }

    // = CSStep's s_farOn for instance i this frame (ShrubSnowFarBindRec on its record and _ShrubSnowFar)
    bool SlotFarOn(int i) => _snowFar.x > 0f && i >= 0 && i < _snow.Capacity
                             && ShrubSnowDroop.FarBindRec(_snow.Records[i], _snowFar.y, _snowFar.x, out _, out _, out _);

    public bool SnowPosesBuilt => _snowPosesBuilt;   // tests / stats
    public GraphicsBuffer SnowPoses => _snowPosesBuilt ? _snowPoseBuf : null;   // 3 float4 per (level, segment); tests
    public float SnowPad => _snowPad;
    public int SnowPoseBytes => _snowPosesBuilt && _snowPoseBuf != null ? _snowPoseBuf.count * 16 : 0;

    bool EnsureSnowPoses(float holds, float bends, float global)
    {
        int total = _segments.count;
        int need = Mathf.Max(3, ShrubSnowDroop.PoseStored * total * 3);
        bool rebuild = !_snowPosesBuilt || _snowPoseBuf.count != need
                       || Mathf.Abs(holds - _snowPoseHolds) > 0.01f * Mathf.Max(1f, _snowPoseHolds) || Mathf.Abs(bends - _snowPoseBends) > 0.01f;
        bool globalOnly = !rebuild && Mathf.Abs(global - _snowPoseGlobal) > SnowPoseGlobalStep;
        if (rebuild || globalOnly)
        {
            if (_snowPoseBuf.count != need) { _snowPoseBuf.Release(); _snowPoseBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, need, 16); }
            int maxDepth = 0;
            foreach (var v in _packed.variants) maxDepth = Mathf.Max(maxDepth, v.depthCount);
            var cmd = _snowCmd ??= new CommandBuffer { name = "ShrubSystem snow poses" };
            cmd.Clear();
            cmd.SetComputeIntParam(_cs, kMaxDepth, maxDepth);
            cmd.SetComputeVectorParam(_cs, kWindResp, new Vector4(0f, 0f, 0f, bends));   // SHRUB_SNOW_BENDS
            // w: the first level to build (4 = the global level alone)
            cmd.SetComputeVectorParam(_cs, kSnowFar, new Vector4(holds, global, total, globalOnly ? ShrubSnowDroop.PoseGlobal : 1f));
            cmd.SetComputeBufferParam(_cs, _kSnowPose, kVariants, _variantBuf);
            cmd.SetComputeBufferParam(_cs, _kSnowPose, kSegments, _segments);
            cmd.SetComputeBufferParam(_cs, _kSnowPose, kDepthStart, _depthStart);
            cmd.SetComputeBufferParam(_cs, _kSnowPose, kSnowPoseRW, _snowPoseBuf);
            cmd.DispatchCompute(_cs, _kSnowPose, _packed.variants.Length, 1, 1);   // one group per variant
            Graphics.ExecuteCommandBuffer(cmd);
            _snowPosesBuilt = true;
            _snowPoseHolds = holds; _snowPoseBends = bends; _snowPoseGlobal = global;
            SnowPoseBuilds++;
        }
        float padLoad = 2f * Mathf.Max(holds, Mathf.Max(_snow.MaxLoadSet, global));
        if (rebuild || padLoad > _snowPadLoad * 1.1f)
        {
            float pad = 0f;
            foreach (var d in _variants) pad = Mathf.Max(pad, ShrubWindModel.SnowPoseShift(d, padLoad, bends));
            if (pad != _snowPad) _boundsDirty = true;
            _snowPad = pad; _snowPadLoad = padLoad;
        }
        return true;
    }
    CommandBuffer _snowCmd;
    public int SnowPoseBuilds { get; private set; }

    void BindSnow(CommandBuffer cmd, int k)
    {
        cmd.SetComputeBufferParam(_cs, k, kSnow, _snowBuf);
        cmd.SetComputeBufferParam(_cs, k, kSnowPose, _snowPoseBuf);
    }

    Bounds RestBox(int instance)
    {
        var r = _instances[instance];
        return ShrubSystemCpu.InstanceBounds(_variantRest[(int)r.variant], _positions[instance],
            new Quaternion(r.rotation.x, r.rotation.y, r.rotation.z, r.rotation.w), r.posScale.w);
    }

    // the slot's frames and volume winds: Prev = now (CSFramePrev, dispatched now; the slot is no longer stepped)
    void FreezePrev(int s, int instance)
    {
        if (_kFramePrev < 0 || _segFrames == null || _volState == null) return;
        var d = _variants[(int)_instances[instance].variant];
        int nseg = Mathf.Min(d.Segments.Length, _packed.segStride), nvol = Mathf.Min(d.Volumes != null ? d.Volumes.Length : 0, _packed.volStride);
        _cs.SetInt(kSegStride, _packed.segStride);
        _cs.SetInt(kVolStride, _packed.volStride);
        _cs.SetInts(kFramePrev, Set4(_i4FramePrev, s, nseg, nvol, 0));
        _cs.SetBuffer(_kFramePrev, kSegFrames, _segFrames);
        _cs.SetBuffer(_kFramePrev, kVolState, _volState);
        _cs.Dispatch(_kFramePrev, Mathf.Max(1, (Mathf.Max(nseg, nvol) + 63) / 64), 1, 1);
    }
    readonly int[] _i4FramePrev = new int[4];

    void SetSlotBox(int s, bool on, Bounds b)
    {
        _slotBoxData[2 * s] = on ? new Vector4(b.center.x, b.center.y, b.center.z, 1f) : Vector4.zero;
        _slotBoxData[2 * s + 1] = on ? new Vector4(b.extents.x, b.extents.y, b.extents.z, 0f) : Vector4.zero;
        _slotBox?.SetData(_slotBoxData, 2 * s, 2 * s, 2);
    }

    void UploadCut(int rec, int count)
    {
        if (_cuts == null || rec < 0) return;   // before the first Tick: RebuildVariantBuffers uploads every record
        int stride = _book.SegStride;
        if (_cuts.count != _book.Ranges.Length) return;   // a repack is pending (it uploads all)
        _cuts.SetData(_book.Ranges, rec * stride, rec * stride, Mathf.Clamp(count, 0, stride));
    }

    void SetInstanceCut(int instance, int rec)
    {
        var r = _instances[instance];
        r.flags = ShrubCut.FlagsWithCut(r.flags, rec);
        _instances[instance] = r;
        if (_instanceBuf != null) { _one[0] = r; _instanceBuf.SetData(_one, 0, instance, 1); }
        else _dirty.Add(instance);
    }

    // World-keyed (review fix 2): the position quantised to 1 cm (+ the variant), never the insertion order, so a
    // shrub keeps its leaf LOD dither whatever order a scatter or a stream adds it in.
    static uint WorldHash(Vector3 p, uint variant)
    {
        uint h = Hash((uint)Mathf.RoundToInt(p.x * 100f) * 0x9E3779B1u);
        h = Hash(h ^ (uint)Mathf.RoundToInt(p.y * 100f) * 0x85EBCA77u);
        h = Hash(h ^ (uint)Mathf.RoundToInt(p.z * 100f) * 0xC2B2AE3Du);
        return Hash(h ^ variant * 0x27D4EB2Fu);
    }

    static uint Hash(uint h)
    {
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return h;
    }

    // ---- GPU resources -----------------------------------------------------------------------------------------------
    bool EnsureGpu()
    {
        if (_disposed || _cs == null || _barkMat == null || _leafMat == null || _variants.Count == 0) return false;
        int cap = _slotOf.Length;
        if (_instanceBuf == null)
        {
            _instanceBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cap, ShrubInstance.Stride);
            _instanceBuf.SetData(new ShrubInstance[cap]);
            _listed = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cap, 8);
            _windSlots = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _instanceOfSlot.Length, 16);
            _slotBox = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _slotBoxData.Length, 16);   // Task 7f
            _slotBox.SetData(_slotBoxData);
            _snowBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _snow.Capacity, 16);   // Task 7k (float4: fix round 2)
            _snowBuf.SetData(_snow.Records);
            _snow.ClearDirty();
            _snowPoseBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, 16);   // fix round 1: a stub until snow
            _snowPoseBuf.SetData(new Vector4[3]);
            // the tip clamp's ground grids (a 5-float4 stub when the species has none: bound, never read)
            int groundN = _groundLift > 0f ? cap * ShrubGround.Grid.Float4s : ShrubGround.Grid.Float4s;
            _groundBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, groundN, 16);
            if (_groundLift > 0f) _groundBuf.SetData(_groundData ??= new Vector4[groundN]);
            else _groundBuf.SetData(new Vector4[groundN]);
            _counters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, CounterWords, 4);
            // CopyBuffer needs equal sizes: the args mirror all 43 words (the last 8 are never read as args)
            _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
            _args.SetData(new uint[CounterWords]);
            _statsCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
            _statsCounters.SetData(new uint[CounterWords]);
            _dispatch = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, DispatchWords, 4);
            _dispatchArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, DispatchWords, 4);
            _dispatchArgs.SetData(new uint[DispatchWords]);
            // the leaf strip (near 63, far 30) + the tree leaves' mid (12) and quad (6) LODs (Task 7d; unused by the hazel)
            _leafIndices = new GraphicsBuffer(GraphicsBuffer.Target.Index, ShrubLeafLod.IndexCount, 2);
            var li = new List<ushort>(ShrubRenderer.LeafIndices());
            li.AddRange(ShrubLeafLod.MidQuadIndices());
            _leafIndices.SetData(li.ToArray());
            for (int b = 0; b < ShrubTubeCpu.Bins; b++)
            {
                _tubeIdx[b] = new GraphicsBuffer(GraphicsBuffer.Target.Index, ShrubTubeCpu.IndexCount(b), 2);
                _tubeIdx[b].SetData(ShrubTubeCpu.TemplateIndices(b));
            }
            _mpbNear = new MaterialPropertyBlock(); _mpbFar = new MaterialPropertyBlock(); _mpbShadow = new MaterialPropertyBlock();
        }
        if (_variantsDirty) RebuildVariantBuffers();
        if (_boundsDirty) RecomputeBounds();
        UploadDirty();
        UploadSnow();
        EnsureDrawnPool();
        return _segments != null;
    }

    void RebuildVariantBuffers()
    {
        _snowPosesBuilt = false;   // Task 7k fix round 1: the drooped rest poses follow the variants
        _variantsDirty = false;
        void R(ref GraphicsBuffer b) { b?.Release(); b = null; }
        R(ref _variantBuf); R(ref _segments); R(ref _depthStart); R(ref _segVolume); R(ref _volumes); R(ref _leaves); R(ref _lobes);
        R(ref _segState); R(ref _segFrames); R(ref _volState); R(ref _partList); R(ref _tubes);
        R(ref _meshCounters); R(ref _meshArgs); R(ref _meshInit); R(ref _statsMesh);
        R(ref _parts); R(ref _partVariantBuf); R(ref _berryList); R(ref _partCounters); R(ref _partArgs); R(ref _partDispatch);
        R(ref _partIndices); R(ref _statsPartCounters);
        R(ref _cores); R(ref _coreBind); R(ref _coreShape); R(ref _coreVariantBuf); R(ref _coreList); R(ref _coreCounters); R(ref _coreArgs); R(ref _coreIndices);
        R(ref _cards); R(ref _cardVariantBuf); R(ref _cardList); R(ref _cardCounters); R(ref _cardArgs); R(ref _statsCardCounters);
        R(ref _cells); R(ref _drawn); R(ref _padFlags); R(ref _padBoundsLeaf); R(ref _padBoundsCard); R(ref _cuts); R(ref _segNext); R(ref _segRings);
        _statsGen++; _statsPending = false;

        _packed = ShrubSystemCpu.Pack(_variants);
        var p = _packed;
        int pool = _instanceOfSlot.Length;
        _variantBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, p.variants.Length, ShrubVariant.Stride);
        _variantBuf.SetData(p.variants);
        _segments = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, p.segments.Length), ShrubSegment.Stride);
        _segments.SetData(p.segments);
        _depthStart = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, p.depthStart.Length), 4);
        _depthStart.SetData(p.depthStart);
        // each segment's volume ownership (ShrubWindModel.SegmentVolumes), static per variant (ShrubRenderer kept it in
        // the spring state; a slot changes variants here)
        var sv = new Vector2[Mathf.Max(1, p.segments.Length)];
        for (int k = 0; k < _variants.Count; k++)
        {
            ShrubWindModel.SegmentVolumes(_variants[k], out int[] vol, out float[] dist);
            int o = p.variants[k].firstSegment;
            for (int i = 0; i < vol.Length; i++) sv[o + i] = new Vector2(vol[i], dist[i]);
        }
        _segVolume = new GraphicsBuffer(GraphicsBuffer.Target.Structured, sv.Length, 8);
        _segVolume.SetData(sv);
        _volumes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, p.volumes.Length), ShrubLeafVolume.Stride);
        if (p.volumes.Length > 0) _volumes.SetData(p.volumes);
        _lobes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, p.volumes.Length), 16);
        _lobes.SetData(ShrubLeafLod.PackLobes(_variants));
        _leaves = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, p.leaves.Length), ShrubLeaf.Stride);
        if (p.leaves.Length > 0) _leaves.SetData(p.leaves);
        _tubes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, p.tubes.Length), ShrubTube.Stride);
        if (p.tubes.Length > 0) _tubes.SetData(p.tubes);
        // berries and flowers (only a species with them and a part material, set before the first Tick: nothing for the hazel)
        if (p.maxParts > 0 && _settings.partListCapacity > 0 && partMaterial != null)
        {
            _parts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, p.parts.Length, ShrubPart.Stride);
            _parts.SetData(p.parts);
            _partVariantBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, p.partVariants.Length, ShrubVariant.Stride);
            _partVariantBuf.SetData(p.partVariants);
            _berryList = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3 * _settings.partListCapacity, 8);
            _partCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, CounterWords, 4);
            _partArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
            _partArgs.SetData(new uint[CounterWords]);
            _partDispatch = new GraphicsBuffer(GraphicsBuffer.Target.Structured, DispatchWords, 4);
            _statsPartCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
            _statsPartCounters.SetData(new uint[CounterWords]);
            _partIndices = new GraphicsBuffer(GraphicsBuffer.Target.Index, ShrubRenderer.PartIndexCount, 2);
            _partIndices.SetData(ShrubRenderer.PartIndices());
            _mpbPartNear ??= new MaterialPropertyBlock(); _mpbPartFar ??= new MaterialPropertyBlock(); _mpbPartShadow ??= new MaterialPropertyBlock();
        }
        if (p.blobs && _blobMat == null)
        {
            _blobMat = new Material(_leafMat) { name = "Leaf blobs", hideFlags = HideFlags.HideAndDontSave, shaderKeywords = new[] { "_SHRUB_CORE", "_SHRUB_INSTANCED" } };
            _blobMat.SetFloat("_Cull", (float)CullMode.Back);
            // one side of a blob is enough for its shadow (the shader lays it flat through the middle)
            _blobShadowMat = new Material(_blobMat) { name = "Leaf blob shadows", hideFlags = HideFlags.HideAndDontSave };
            _blobShadowMat.SetFloat("_Cull", (float)CullMode.Front);
        }
        // volume cores (variants built with a leaf shell and a core material, set before the first Tick)
        if (p.maxCores > 0 && CoreMat == null)
            Debug.LogWarning("ShrubSystem: the variants are built with a leaf shell but coreMaterial is empty (Materials/ShrubCoreInstanced.mat): no cores drawn");
        if (p.maxCores > 0 && _settings.coreListCapacity > 0 && CoreMat != null)
        {
            _cores = new GraphicsBuffer(GraphicsBuffer.Target.Structured, p.cores.Length, ShrubLeaf.Stride);
            _cores.SetData(p.cores);
            _coreBind = new GraphicsBuffer(GraphicsBuffer.Target.Structured, p.coreBind.Length, 4);
            _coreBind.SetData(p.coreBind);
            _coreShape = new GraphicsBuffer(GraphicsBuffer.Target.Structured, p.coreShape.Length, 4);
            _coreShape.SetData(p.coreShape);
            _coreVariantBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, p.coreVariants.Length, ShrubVariant.Stride);
            _coreVariantBuf.SetData(p.coreVariants);
            _coreList = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3 * CoreCap, 8);
            _coreCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, CounterWords, 4);
            _coreArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
            _coreArgs.SetData(new uint[CounterWords]);
            _coreIndices = new GraphicsBuffer(GraphicsBuffer.Target.Index, ShrubCore.NearIndexCount + ShrubCore.FarIndexCount, 2);
            _coreIndices.SetData(ShrubCore.Indices());
            _partDispatch ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, DispatchWords, 4);   // the clear's scratch dispatch
            _mpbCoreNear ??= new MaterialPropertyBlock(); _mpbCoreFar ??= new MaterialPropertyBlock(); _mpbCoreShadow ??= new MaterialPropertyBlock();
        }
        // clump cards (variants built with clumpCards; the leaf material draws them)
        if (p.maxCards > 0 && _settings.cardListCapacity > 0)
        {
            _cards = new GraphicsBuffer(GraphicsBuffer.Target.Structured, p.cards.Length, ShrubLeaf.Stride);
            _cards.SetData(p.cards);
            _cardVariantBuf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, p.cardVariants.Length, ShrubVariant.Stride);
            _cardVariantBuf.SetData(p.cardVariants);
            _cardList = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 4 * _settings.cardListCapacity, 8);   // near | far | shadow | mid (Task 7d)
            _cardCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, CounterWords, 4);
            _cardArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
            _cardArgs.SetData(new uint[CounterWords]);
            _statsCardCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource | GraphicsBuffer.Target.CopyDestination, CounterWords, 4);
            _statsCardCounters.SetData(new uint[CounterWords]);
            _partDispatch ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, DispatchWords, 4);   // the clear's scratch dispatch
            _mpbCardNear ??= new MaterialPropertyBlock(); _mpbCardFar ??= new MaterialPropertyBlock(); _mpbCardShadow ??= new MaterialPropertyBlock();
        }
        // wind pools (zeroed: CSStep resets a slot when it is assigned; the compose's fresh test handles zero frames)
        _segState = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pool * p.segStride, SegStateStride);
        _segState.SetData(new Vector4[pool * p.segStride * 3]);
        _segFrames = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pool * p.segStride, SegFrameStride);
        _segFrames.SetData(new Vector4[pool * p.segStride * 6]);
        _volState = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pool * p.volStride, VolStateStride);
        _volState.SetData(new Vector4[pool * p.volStride * 6]);
        // cut records (Task 7f): the book's ranges at this stride (bound for every bark draw and the tree culls)
        _book.Restride(p.segStride);
        _cuts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _book.Ranges.Length, 4);
        _cuts.SetData(_book.Ranges);
        // the next segment on each axis (fix round 1: the cut bark's neighbour walk), variant-local, per packed segment
        var next = new uint[Mathf.Max(1, p.segments.Length)];
        for (int k = 0; k < _variants.Count; k++)
        {
            var nk = ShrubCut.NextOnAxis(_variants[k].Segments);
            Array.Copy(nk, 0, next, p.variants[k].firstSegment, nk.Length);
        }
        _segNext = new GraphicsBuffer(GraphicsBuffer.Target.Structured, next.Length, 4);
        _segNext.SetData(next);
        // per packed segment x 3 bark LODs: the ring spans of the LOD mesh drawn (fix round 3: the crack-joint rule)
        var rings = new Vector2[Mathf.Max(1, p.segments.Length * BarkLods)];
        for (int k = 0; k < _variants.Count; k++)
        {
            var d = _variants[k]; int nk = d.Segments.Length, f = p.variants[k].firstSegment;
            for (int lod = 0; lod < BarkLods; lod++)
            {
                // the geometry of the mesh BarkMesh draws for this LOD
                ShrubBarkGeometry g = lod > 0 && d.BarkLods != null && lod - 1 < d.BarkLods.Length && d.BarkLods[lod - 1] != null
                                      && d.BarkLodGeometry != null && lod - 1 < d.BarkLodGeometry.Length ? d.BarkLodGeometry[lod - 1] : d.BarkGeometry;
                var r = d.KeptRings != null ? d.KeptRings[Mathf.Min(lod, d.KeptRings.Length - 1)] : ShrubCut.RingSpans(g, nk);
                for (int j = 0; j < nk; j++) rings[(f + j) * BarkLods + lod] = r[j];
            }
        }
        _segRings = new GraphicsBuffer(GraphicsBuffer.Target.Structured, rings.Length, 8);
        _segRings.SetData(rings);

        // part lists: leaf near | far | shadow | tube bins 0-2 | tube shadow | mesh-bark lists
        int leafCap = Mathf.Max(1, _settings.leafListCapacity), tubeCap = Mathf.Max(0, _settings.tubeListCapacity);
        int barkCap = Mathf.Max(1, _settings.barkListCapacity);
        // (variant, LOD, camera / shadow-only) lists, then the same again for the instances holding a cut record (Task
        // 7f fix round 2: drawn with the _SHRUB_CUT bark variant; CSInstanceCull adds _MeshWords / 10 for them)
        _meshLists = _variants.Count * BarkLods * 2 * 2;
        _offNear = 0; _offFar = leafCap; _offShadow = 2 * leafCap; _offTube = 3 * leafCap; _offBark = _offTube + 4 * tubeCap;
        // tree leaves (Task 7d): + the mid LOD list after the mesh-bark lists, the record pool, pad flags and bounds
        bool prep = TreeLeafSpecies && _kLeafCullTree >= 0;
        _offMid = _offBark + _meshLists * barkCap;
        _partList = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _offMid + (prep ? leafCap : 0), 8);
        if (prep)
        {
            _drawnFor = -1;   // the pool: EnsureDrawnPool, sized from the instances
            _padFlags = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, _slotOf.Length * p.volStride), 4);
            _padBoundsLeaf = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, p.volumes.Length), 8);
            _padBoundsLeaf.SetData(ShrubLeafLod.PackPadBounds(_variants, false));
            _padBoundsCard = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, p.volumes.Length), 8);
            _padBoundsCard.SetData(ShrubLeafLod.PackPadBounds(_variants, true));
            _mpbMid ??= new MaterialPropertyBlock(); _mpbCardMid ??= new MaterialPropertyBlock();
        }
        else { _drawnLeafCap = 0; _drawnCardCap = 0; _drawnFor = 0; }

        _cells?.Release();
        var cells = new Vector4[_variants.Count * 2 * ShrubSystemCpu.Cells];
        for (int v = 0; v < _variants.Count; v++) ShrubSystemCpu.PackCells(_variants[v], cells, v * 2 * ShrubSystemCpu.Cells);
        _cells = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cells.Length, 16);
        _cells.SetData(cells);

        int words = _meshLists * DrawWords;
        var init = MeshArgs();
        _meshInit = new GraphicsBuffer(GraphicsBuffer.Target.Structured, words, 4);
        _meshInit.SetData(init);
        _meshCounters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, words, 4);
        _meshArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, words, 4);
        _meshArgs.SetData(new uint[words]);
        _statsMesh = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource | GraphicsBuffer.Target.CopyDestination, words, 4);
        _statsMesh.SetData(new uint[words]);
        _mpbBark = new MaterialPropertyBlock[_meshLists];
        _listUsed = new bool[_meshLists];
        _listUsedStats = new bool[_meshLists];

        // every slot restarts from rest (the strides may have changed). A driven instance keeps its pinned slot but draws
        // the rest pose until its next UploadPose (the pools were zeroed).
        for (int i = 0; i < _instances.Count; i++)
        {
            if (_slotOf[i] < 0) continue;
            // a driven pose is NOT kept (agreed with the consumer): Frames returns null for the driven instance until its
            // next UploadPose, which is the tool's signal to upload again
            int ps = _slotOf[i];
            if (_book.Pinned(ps)) { _slotPosed[ps] = false; _snow.Refresh(i, false); }
            else _slotOf[i] = -1;
            var r = _instances[i]; r.windSlot = ShrubInstance.RestPose; _instances[i] = r;
            _dirty.Add(i);
        }
        for (int s = 0; s < _instanceOfSlot.Length; s++)
        {
            _slotAge[s] = 0f; _slotLeave[s] = -1f; _slotReset[s] = false; _slotFromPose[s] = false; _slotDraw[s] = 0f;
            if (!_book.Pinned(s)) _instanceOfSlot[s] = -1;
        }
    }

    static int MeshList(int variant, int lod, bool shadowOnly) => (variant * BarkLods + lod) * 2 + (shadowOnly ? 1 : 0);

    Mesh BarkMesh(int v, int lod)
    {
        var d = _variants[v];
        if (lod <= 0 || d.BarkLods == null || lod - 1 >= d.BarkLods.Length || d.BarkLods[lod - 1] == null)
            return d.Bark != null || d.BarkLods == null || d.BarkLods.Length == 0 ? d.Bark : d.BarkLods[0];   // the finest is not here now
        return d.BarkLods[lod - 1];
    }

    // The finest bark is the largest thing a tree has on the graphics card and is only seen within the first of barkLodDistances: the
    // owner may build without it (ShrubBuild.CreateMeshes near: false), bring it when somebody comes near, and take it away (null).
    // The system owns the mesh. Until it is there the next LOD is drawn in its place.
    public void SetNearBark(int variant, Mesh mesh)
    {
        if (_disposed || variant < 0 || variant >= _variants.Count) { DestroyMesh(mesh); return; }
        var d = _variants[variant]; if (d.Bark == mesh) return;
        if (mesh == null && (d.BarkLods == null || d.BarkLods.Length == 0 || d.BarkLods[0] == null)) return;   // nothing else to draw
        DestroyMesh(d.Bark); d.Bark = mesh;
        if (_meshInit != null && !_variantsDirty) _meshInit.SetData(MeshArgs());
    }

    // mesh-bark args: per list (index count, 0, start index, base vertex, 0) of its LOD mesh's submesh 0
    uint[] MeshArgs()
    {
        var init = new uint[_meshLists * DrawWords];
        _meshVerts = new int[_meshLists];
        for (int v = 0; v < 2 * _variants.Count; v++)
            for (int lod = 0; lod < BarkLods; lod++)
            {
                Mesh m = BarkMesh(v % _variants.Count, lod);
                for (int kind = 0; kind < 2; kind++)
                {
                    int list = MeshList(v, lod, kind == 1);
                    if (m == null) continue;
                    init[list * DrawWords + 0] = m.GetIndexCount(0);
                    init[list * DrawWords + 2] = m.GetIndexStart(0);
                    init[list * DrawWords + 3] = m.GetBaseVertex(0);
                    _meshVerts[list] = m.vertexCount;
                }
            }
        return init;
    }

    void RecomputeBounds()
    {
        _boundsDirty = false;
        bool any = false;
        for (int i = 0; i < _instances.Count; i++)
        {
            if (!_alive[i]) continue;
            var r = _instances[i];
            var b = ShrubSystemCpu.InstanceBounds(_variantRest[(int)r.variant], _positions[i],
                new Quaternion(r.rotation.x, r.rotation.y, r.rotation.z, r.rotation.w), r.posScale.w);
            if (_snowPad > 0f) b.Expand(2f * _snowPad * r.posScale.w);   // Task 7k fix round 1: the droop (= CSInstanceCull)
            if (!any) { _allBounds = b; any = true; } else _allBounds.Encapsulate(b);
        }
        // driven poses (Task 7f fix round 1): their boxes, not only the rest ones, or worldBounds could cull the draw
        for (int s = 0; s < _slotBoxData.Length / 2; s++)
        {
            Vector4 c = _slotBoxData[2 * s];
            if (!(c.w > 0.5f)) continue;
            Vector4 e = _slotBoxData[2 * s + 1];
            var b = new Bounds(new Vector3(c.x, c.y, c.z), 2f * new Vector3(e.x, e.y, e.z));
            if (!any) { _allBounds = b; any = true; } else _allBounds.Encapsulate(b);
        }
        if (!any) _allBounds = new Bounds(Vector3.zero, Vector3.one);
    }

    // sub-range SetData per changed instance
    void UploadDirty()
    {
        if (_instanceBuf == null || _dirty.Count == 0) return;
        foreach (int id in _dirty)
        {
            if (id < 0 || id >= _instances.Count) continue;
            _one[0] = _instances[id];
            _instanceBuf.SetData(_one, 0, id, 1);
            if (_groundLift > 0f && _groundData != null)
            {
                Array.Copy(_groundData, id * ShrubGround.Grid.Float4s, _groundOne, 0, ShrubGround.Grid.Float4s);
                _groundBuf.SetData(_groundOne, 0, id * ShrubGround.Grid.Float4s, ShrubGround.Grid.Float4s);
            }
        }
        _dirty.Clear();
    }

    // ---- wind (once per frame) -------------------------------------------------------------------------------------
    // The owner's LateUpdate: wind slots, then one CSStep dispatch for every slotted instance.
    public void Tick(float dt)
    {
        if (_disposed) return;
        if (!drawEnabled) { _freezeNext = true; SegmentsStepped = 0; return; }
        if (!EnsureGpu()) return;
        // fix round 2: the far trees' own loads ease as the slots' do (by the step's dt; none this frame = land at once)
        bool stepping = windStep && !_freezeNext && (Application.isPlaying || stepWhenNotPlaying);
        _snow.Ease(stepping ? Mathf.Min(Mathf.Max(0f, dt), ShrubWindModel.MaxDt) : 0f, GlobalSnowLoad);   // O(easing)
        SnowFar();   // Task 7k fix round 1: builds the far trees' poses once a tree has snow (also without wind slots)
        // windStep off (key 5): one frozen step (dt = 0: every Prev = now), then none until it is back on; slots stay put
        if (windStep || !_windFrozen || _freezeNext)
        {
            if (windStep) AssignSlots(dt);
            UploadDirty();
            if (Time.frameCount - _seenFrame > 2 && !AnyFreshSlot()) { _freezeNext = true; SegmentsStepped = 0; PumpStats(); return; }   // nobody looks: no wind
            Step(windStep && !_freezeNext && (Application.isPlaying || stepWhenNotPlaying) ? dt : 0f);
            _freezeNext = false;
            _windFrozen = !windStep;
        }
        else SegmentsStepped = 0;
        PumpStats();
    }

    Camera WindCamera() => statsCamera != null ? statsCamera : Camera.main;

    void AssignSlots(float dt)
    {
        Camera cam = WindCamera();
        if (cam == null) return;
        Vector3 eye = PlantCullFreeze.CullEye(cam, cam.transform.position);
        int n = _instances.Count;
        Array.Copy(_slotOf, _slotOfBefore, n);
        ShrubSystemCpu.AssignWindSlots(eye, _positions, _alive, _settings.windDistance, _instanceOfSlot.Length,
                                       _slotOf, _instanceOfSlot, _slotAge, _slotLeave, Mathf.Max(0f, dt), _book.PinnedSlots);
        for (int i = 0; i < n; i++)
        {
            int s = _slotOf[i];
            // Unchanged, which includes an instance that took back its own just-released slot in the same call (it was
            // freed ReleaseSeconds after leaving, then was the nearest unslotted in-range one). That one is NOT reset
            // (review minor b): the slot's state is still its own (same variant and strides), its ramp is 0 on both sides
            // of the hand-over (SlotRamp is 0 past RampOutSeconds, WindRamp(0) = 0), so it continues from its settled
            // pose; a reset would snap the residual settle to rest.
            if (s == _slotOfBefore[i]) continue;
            var r = _instances[i];
            r.windSlot = s >= 0 ? (uint)s : ShrubInstance.RestPose;
            _instances[i] = r;
            _dirty.Add(i);
            if (s >= 0)
            {
                // a new occupant starts from its far pose: the frames ease from it first, then the wind ramps in (snow
                // fix round 2, ShrubSystemCpu.SlotStartAge)
                _slotReset[s] = true; _slotFromPose[s] = false; _slotDraw[s] = 0f;
                _slotAge[s] = ShrubSystemCpu.SlotStartAge(SlotFarOn(i));
            }
        }
    }

    void Step(float dt)
    {
        int active = 0, segs = 0;
        // snow coming or going bends every plant in its own time, seen or not (it must not sag when one turns round)
        if (SnowBends > 0f && (GlobalSnowLoad > 0f || _snow.Loaded > 0)) _snowyAt = Time.time;
        bool snowy = Time.time - _snowyAt < 30f;
        for (int s = 0; s < _instanceOfSlot.Length; s++)
        {
            int i = _instanceOfSlot[s];
            if (i < 0 || _book.Pinned(s)) continue;   // a driven slot (Task 7f) holds the tool's pose: not stepped
            if (_slotBoxPending[s])
            {
                // released (Task 7f fix round 1): this step resets the slot to rest; the rest box and the slot binding
                // go to the GPU now, before the dispatch (CSStep reads the instance's windSlot)
                _slotBoxPending[s] = false;
                SetSlotBox(s, false, default);
                var r = _instances[i];
                if (r.windSlot != (uint)s) { r.windSlot = (uint)s; _instances[i] = r; _one[0] = r; _instanceBuf.SetData(_one, 0, i, 1); }
                Bounds rest = RestBox(i); _boxCentre[i] = rest.center; _boxHalf[i] = rest.extents;
                _boundsDirty = true;
                _slotReset[s] = true;
            }
            float ramp = ShrubSystemCpu.SlotRamp(_slotAge[s], _slotLeave[s]);   // in over 1 s, out over 1 s before release
            // snow fix round 2: the frames' ease from the far pose (word 3)
            _slotDraw[s] = ShrubSystemCpu.SlotDrawStep(_slotDraw[s], _slotLeave[s], dt);
            float drawW = ShrubSystemCpu.SlotDrawWeight(_slotDraw[s]);
            // behind one's back: now and then is enough, it goes on from there when it is seen (it or its shadow)
            if (dt > 0f && !snowy && !_slotReset[s] && !_slotFromPose[s] && drawW >= 1f && (i >= _seenAt.Length || Time.frameCount - _seenAt[i] > 2) && ((Time.frameCount + s) & 7) != 0) continue;
            _windSlotData[4 * active + 0] = (uint)i;
            _windSlotData[4 * active + 1] = (_slotReset[s] ? ShrubDrivenBook.SlotReset : 0u)   // flags (SlotDriven: never listed)
                                          | (_slotFromPose[s] ? SlotFromPose : 0u);
            // a hand-back takes the exact droop until its wind is in (then far / exact blend by the ramp, as any slot)
            if (_slotFromPose[s] && (ramp >= 1f || _slotLeave[s] >= 0f)) _slotFromPose[s] = false;
            _windSlotData[4 * active + 2] = (uint)BitConverter.SingleToInt32Bits(ramp);
            _windSlotData[4 * active + 3] = (uint)BitConverter.SingleToInt32Bits(drawW);
            _slotReset[s] = false;
            segs += _variants[(int)_instances[i].variant].Segments.Length;
            active++;
        }
        WindSlotsActive = active;
        SegmentsStepped = segs;
        if (active == 0) return;
        _windSlots.SetData(_windSlotData, 0, 0, 4 * active);

        var cs = _cs;
        var cmd = _windCmd ??= new CommandBuffer { name = "ShrubSystem wind cmd" };   // not the sampler's name
        cmd.Clear();
        cmd.BeginSample(WindSampler);
        Vector4 sway = Shader.GetGlobalVector(kWindSwayTime);
        Texture windTex = Shader.GetGlobalTexture(kWindTex);
        Vector4 windOrigin = Shader.GetGlobalVector(kWindOrigin);
        if (windTex == null) { windTex = Texture2D.blackTexture; windOrigin = Vector4.zero; }
        int maxDepth = 0;
        foreach (var v in _packed.variants) maxDepth = Mathf.Max(maxDepth, v.depthCount);
        cmd.SetComputeIntParam(cs, kSegStride, _packed.segStride);
        cmd.SetComputeIntParam(cs, kVolStride, _packed.volStride);
        cmd.SetComputeIntParam(cs, kMaxDepth, maxDepth);
        cmd.SetComputeVectorParam(cs, kStep, new Vector4(dt, 0f, _settings.windScale, sway.x));
        cmd.SetComputeVectorParam(cs, kWindOrigin, windOrigin);
        cmd.SetComputeVectorParam(cs, kWindGlobal, Shader.GetGlobalVector(kWindGlobal));
        int nb = GatherBenders();
        cmd.SetComputeVectorArrayParam(cs, kBenders, _benders);
        cmd.SetComputeVectorArrayParam(cs, kBenderY, _benderY);
        cmd.SetComputeIntParam(cs, kBenderCount, nb);
        // every system sets it (the compute asset is shared by the hazel and bramble systems): 0 = no tip clamp
        cmd.SetComputeFloatParam(cs, kGroundLift, _groundLift);
        // and the species' wind response (bramble wind pass 2026-12-22): 0, 0 = the shared constants (the hazel)
        ShrubWindResponse.From(_species != null ? _species.build : null).Uniforms(out Vector4 windBend, out Vector4 windHz, out Vector4 windTurb, out Vector4 windResp);
        // snow (Task 7k) in the spare lanes: z the global load (the weather session's _TreeSnow, read here), w the bends
        Vector4 far = SnowFar();
        // the global, capped by the species' holds (fix round 1); with the far poses on, the one their level 4 was built at
        // (within SnowPoseGlobalStep of it), so a slot and a far tree on the global agree
        windResp.z = far.x > 0f ? far.y : GlobalSnowLoad;
        windResp.w = SnowBends;
        UploadSnow();
        cmd.SetComputeVectorParam(cs, kSnowFar, far);
        cmd.SetComputeBufferParam(cs, _kStep, kSnowPose, _snowPoseBuf);
        cmd.SetComputeVectorParam(cs, kWindBend, windBend);
        cmd.SetComputeVectorParam(cs, kWindHz, windHz);
        cmd.SetComputeVectorParam(cs, kWindTurb, windTurb);
        cmd.SetComputeVectorParam(cs, kWindResp, windResp);
        cmd.SetComputeBufferParam(cs, _kStep, kInstanceGround, _groundBuf);
        cmd.SetComputeBufferParam(cs, _kStep, kSnow, _snowBuf);
        cmd.SetComputeTextureParam(cs, _kStep, kWindTex, windTex);
        cmd.SetComputeBufferParam(cs, _kStep, kWindSlots, _windSlots);
        cmd.SetComputeBufferParam(cs, _kStep, kInstances, _instanceBuf);
        cmd.SetComputeBufferParam(cs, _kStep, kVariants, _variantBuf);
        cmd.SetComputeBufferParam(cs, _kStep, kSegments, _segments);
        cmd.SetComputeBufferParam(cs, _kStep, kDepthStart, _depthStart);
        cmd.SetComputeBufferParam(cs, _kStep, kSegVolume, _segVolume);
        cmd.SetComputeBufferParam(cs, _kStep, kVolumes, _volumes);
        cmd.SetComputeBufferParam(cs, _kStep, kSegState, _segState);
        cmd.SetComputeBufferParam(cs, _kStep, kSegFrames, _segFrames);
        cmd.SetComputeBufferParam(cs, _kStep, kVolState, _volState);
        cmd.DispatchCompute(cs, _kStep, active, 1, 1);   // one group per slotted instance
        cmd.EndSample(WindSampler);
        Graphics.ExecuteCommandBuffer(cmd);
    }

    // The 8 enabled GrassBenders nearest the wind eye, in GrassBender.Gather's layout (one list for every instance; each
    // segment tests its own reach, as ShrubWind.compute).
    int GatherBenders()
    {
        for (int i = 0; i < _benders.Length; i++) _benders[i] = Vector4.zero;
        for (int i = 0; i < _benderY.Length; i++) _benderY[i] = Vector4.zero;
        if (!(_settings.trampleScale > 0f)) return 0;
        Camera cam = WindCamera();
        Vector3 eye = cam != null ? PlantCullFreeze.CullEye(cam, cam.transform.position) : Vector3.zero;
        var list = GrassBender.Active;
        _benderCand.Clear();
        for (int i = 0; i < list.Count; i++)
        {
            var b = list[i];
            if (b == null || !b.isActiveAndEnabled || !(b.radius > 0f) || !(b.strength > 0f)) continue;
            _benderCand.Add(new KeyValuePair<float, int>((b.Foot - eye).sqrMagnitude, i));
        }
        _benderCand.Sort((a, c) => a.Key.CompareTo(c.Key));
        int count = 0;
        for (int k = 0; k < _benderCand.Count && count < MaxBenders; k++)
        {
            var b = list[_benderCand[k].Value];
            float w = b.GroundWeight();
            if (!(w > 0f)) continue;
            Vector3 foot = b.Foot;
            Vector3 v = b.Velocity;
            Vector2 trail = -new Vector2(v.x, v.z) * 0.25f;
            if (trail.magnitude > 1.5f * b.radius) trail = trail.normalized * (1.5f * b.radius);
            float speed = new Vector2(v.x, v.z).magnitude;
            float sf = Mathf.Clamp01(speed / 3f);
            Vector2 drag = speed > 1e-4f ? new Vector2(v.x, v.z) / speed * (0.4f * sf) : Vector2.zero;
            _benders[2 * count] = new Vector4(foot.x, foot.z, b.radius, b.strength * w * _settings.trampleScale * (1f + 0.5f * sf));
            _benders[2 * count + 1] = new Vector4(trail.x, trail.y, drag.x, drag.y);
            _benderY[count] = new Vector4(foot.y, _settings.trampleHeight, 0f, 0f);
            count++;
        }
        return count;
    }

    // ---- per camera: cull + draw -------------------------------------------------------------------------------------
    void OnBeginCamera(ScriptableRenderContext ctx, Camera cam)
    {
        if (_disposed || !drawEnabled || cam == null || _segments == null || _instanceBuf == null || _aliveCount == 0) return;
        bool scene = cam.cameraType == CameraType.SceneView;
        if (!scene && cam.cameraType != CameraType.Game) return;   // previews, reflection probes
        if (!ShrubRenderer.ExtraCameras && !IsBaseScreenCamera(cam)) return;   // key 6 off
        if ((cam.cullingMask & (1 << _settings.layer)) == 0) return;
        if (!drawBark && !drawLeaves) return;
        // F2 freeze cull: the frozen camera keeps its eye (cull, thinning, LOD) and planes; every other camera is live
        Vector3 eye = PlantCullFreeze.CullEye(cam, cam.transform.position);
        PlantCullFreeze.CullPlanes(cam, _planes);
        bool stats = collectStats && (statsCamera == null || cam == statsCamera);
        bool inView = AnyInView(eye);
        if (stats) _idle = !inView;
        if (!inView) return;   // no cull, no draws
        _seenFrame = Time.frameCount;
        var cmd = _cullCmd ??= new CommandBuffer { name = "ShrubSystem cull cmd" };   // not the sampler's name
        cmd.Clear();
        cmd.BeginSample(CullSampler);
        Cull(cmd, cam, eye, !scene);
        cmd.EndSample(CullSampler);
        if (stats) { cmd.CopyBuffer(_counters, _statsCounters); cmd.CopyBuffer(_meshCounters, _statsMesh); }
        if (stats)
        {
            // the stats readback includes the parts only when this cull ran them (key 2 off: no part stats, not stale ones)
            _statsHadParts = _partsCulled;
            if (_partsCulled) cmd.CopyBuffer(_partCounters, _statsPartCounters);
            _statsHadPrep = _prepCulled;
            _statsQuadShadow = _cullQuadShadow;
            _statsHadCards = _cardsCulled;
            if (_cardsCulled && _statsCardCounters != null) cmd.CopyBuffer(_cardCounters, _statsCardCounters);
        }
        ctx.ExecuteCommandBuffer(cmd);   // in this camera's submit, before its passes draw
        cmd.Clear();
        Draw(cam, eye);
        if (stats && _listUsed != null) Array.Copy(_listUsed, _listUsedStats, _listUsed.Length);
    }

    static bool IsBaseScreenCamera(Camera cam)
    {
        if (cam.cameraType != CameraType.Game || cam.targetTexture != null) return false;
        return !cam.TryGetComponent<UniversalAdditionalCameraData>(out var data) || data.renderType == CameraRenderType.Base;
    }

    // Variants built with a leaf shell (shrub shell-core plan 2026-12-22): the species' coreThinning replaces the settings'
    // thinStart / thinEnd / keepFar, and the leaves / parts hand over to the cores across coreTakeover (_ShrubCoreCull).
    bool ShellOn => _packed.maxCores > 0 && !_packed.blobs && _species != null && _species.build != null;

    Vector4 ThinParams()
    {
        if (CardsActive)
        {
            // clump cards (Task 7b): the loose leaves over the cards thin by their own curve (the cards carry the cover)
            Vector3 c = _settings.looseLeafThin;
            return new Vector4(c.x, Mathf.Max(c.y, c.x + 0.01f), _settings.lodDistance, Mathf.Clamp01(c.z));
        }
        if (ShellOn)
        {
            Vector3 c = _species.build.coreThinning;
            return new Vector4(c.x, Mathf.Max(c.y, c.x + 0.01f), _settings.lodDistance, Mathf.Clamp(c.z, 0.05f, 1f));
        }
        // a few large leaves are the plant's shape: most of them stay, and each is simplified as late as its size asks
        if (_species != null && _species.build != null && _species.build.placedLeaves)
        {
            float blade = Mathf.Max(_species.build.bladeLength.x, _species.build.bladeLength.y), from = Mathf.Max(_settings.thinStart, 30f * blade);
            return new Vector4(from, Mathf.Max(_settings.thinEnd, 2f * from), Mathf.Max(_settings.lodDistance, 35f * blade), Mathf.Max(0.8f, _settings.keepFar));
        }
        return new Vector4(_settings.thinStart, Mathf.Max(_settings.thinEnd, _settings.thinStart + 0.01f), _settings.lodDistance, _settings.keepFar);
    }

    // the clump cards' own thinning (kept cards grow by 1 / sqrt(keep): keep >= 1 / 1.7^2 holds the cover)
    Vector4 CardThinParams()
    {
        Vector3 c = _settings.cardThin;
        return new Vector4(c.x, Mathf.Max(c.y, c.x + 0.01f), _settings.lodDistance, Mathf.Clamp(c.z, 0.05f, 1f));
    }

    bool CardsActive => _cards != null && _packed.maxCards > 0;

    // ---- tree leaves drawn fast (Task 7d) ----------------------------------------------------------------------------
    // Task 7d fix 2: the record pool from what can be drawn, not the list capacities: every alive instance's leaves (and
    // cards) once in a camera list + the shadow casters' share, x drawnPoolScale; never more than the lists hold. Grows
    // or shrinks (below half) with the instance count; the draws bind the buffer each frame.
    public static int DrawnPoolRecords(int instances, int leavesPerInstance, float shadowShare, float scale, int listCap) =>
        instances <= 0 || leavesPerInstance <= 0 ? 0
        : Mathf.Min(Mathf.CeilToInt(instances * (float)leavesPerInstance * (1f + Mathf.Clamp01(shadowShare)) * Mathf.Max(1f, scale)), 4 * listCap);

    void EnsureDrawnPool()
    {
        if (_packed.variants == null || _padFlags == null || _drawnFor == _aliveCount) return;
        int leafCap = Mathf.Max(1, _settings.leafListCapacity), cardCap = Mathf.Max(1, _settings.cardListCapacity);
        float share = cheapLeafShadows ? Mathf.Clamp(_settings.shadowLeafKeep, 0.1f, 1f) : 1f;
        int nl = DrawnPoolRecords(_aliveCount, _packed.maxLeaves, share, _settings.drawnPoolScale, leafCap);
        int nc = _cards != null ? DrawnPoolRecords(_aliveCount, _packed.maxCards, 1f, _settings.drawnPoolScale, cardCap) : 0;
        int need = Mathf.Max(1, nl + nc);
        bool fits = _drawn != null && _drawn.count >= need && _drawn.count <= 2 * need;
        _drawnFor = _aliveCount;
        if (fits) { _drawnLeafCap = nl; _drawnCardCap = _drawn.count - nl; return; }
        _drawn?.Release();
        _drawn = new GraphicsBuffer(GraphicsBuffer.Target.Structured, need, ShrubLeafLod.DrawnLeafStride);
        _drawnLeafCap = nl; _drawnCardCap = nc;
        _poolWarned = false;
    }

    bool TreeLeafSpecies => _species != null && _species.UsesTreeLeaf && _leafMat != null && _leafMat.IsKeywordEnabled("_SHRUB_TREELEAF");
    bool PrepActive => leafPrep && _drawn != null && _kLeafCullTree >= 0;

    // _LeafIndexCounts (near, far, far start) and _LeafIndexCounts2 (mid, mid start, shadow, shadow start) for a leaf /
    // card clear: the hazel / old path keeps the strip (no mid, the far strip casts); records: far = the quad with the LOD
    // on (else the old far strip), mid, the casters as quads when cheap (else as the far draw)
    void SetLeafIndexCounts(CommandBuffer cmd, bool prep, int[] a, int[] b)
    {
        bool lod = prep && leafLod;
        cmd.SetComputeIntParams(_cs, kLeafIndexCounts, Set4(a, NearIndexCount, lod ? ShrubLeafLod.QuadIndexCount : FarIndexCount,
                                                                lod ? ShrubLeafLod.QuadIndexStart : NearIndexCount, 0));
        bool quadShadow = prep && cheapLeafShadows;
        cmd.SetComputeIntParams(_cs, kLeafIndexCounts2, Set4(b, lod ? ShrubLeafLod.MidIndexCount : 0, ShrubLeafLod.MidIndexStart,
                                                                 quadShadow ? ShrubLeafLod.QuadIndexCount : 0, ShrubLeafLod.QuadIndexStart));
    }

    // CSPadCull (pad flags) then CSLeafCullTree (records + lists) on the leaves or the cards; the prep's uniforms here
    // (the compute's are shared by every system: all of them set). drawnCaps: first record, capacity, mid list offset.
    const float LeafPxGrow = 4.4721f;   // 1 / sqrt(0.05), the least that is kept
    void CullTreeLeaves(CommandBuffer cmd, Camera cam, bool hiZ, bool cards, GraphicsBuffer records, GraphicsBuffer variants,
                        GraphicsBuffer counters, GraphicsBuffer list, GraphicsBuffer padBounds, int[] drawnCaps)
    {
        var cs = _cs;
        BuiltKinds(out bool leafOffsets, out ShrubCardKind cardKind);
        Vector4 tl = ShrubLook.TreeLeafVector(_species);
        // = the card blocks' _ShrubTreeLeaf.x: SetBuilt's kind, or SetClump's when the builds report none (fix 6)
        float kind = cards ? (ShrubCardKinds.FrondLike(cardKind) || (cardKind == ShrubCardKind.None && (ShrubLook.UsesFronds(_species) || ShrubLook.UsesTwigs(_species))) ? 3f : 2f) : tl.x;
        cmd.SetComputeVectorParam(cs, kPrep, new Vector4(kind, !cards && leafOffsets ? 1f : 0f, cards && cardKind == ShrubCardKind.Crown ? 1f : 0f, 0f));
        cmd.SetComputeVectorParam(cs, kPrepLook, new Vector4(_leafMat.HasProperty(kBillboardMax) ? _leafMat.GetFloat(kBillboardMax) : 0.75f,
                                                             _leafMat.HasProperty(kInnerShade) ? _leafMat.GetFloat(kInnerShade) : 0.5f, 0f, 0f));
        cmd.SetComputeVectorParam(cs, kClumpC, ShrubLook.ClumpVector(_species));
        cmd.SetComputeVectorParam(cs, kShade, ShadeParams());
        cmd.SetComputeVectorParam(cs, kWindSwayTime, Shader.GetGlobalVector(kWindSwayTime));
        float focal = ShrubLeafLod.FocalPixels(cam != null && !cam.orthographic ? cam.fieldOfView : 60f, cam != null ? cam.pixelHeight : 1080);
        Vector2 px = ShrubLeafLod.CardLodPixels(_settings.leafLodPixels, _species != null ? _species.build : null, cards ? cardKind : ShrubCardKind.None);
        cmd.SetComputeVectorParam(cs, kLeafLod, leafLod ? new Vector4(focal, px.x, Mathf.Min(px.y, px.x), 0f) : Vector4.zero);
        // no blade smaller than so many pixels (not for the pictures' level camera, nor where clump cards carry the cover)
        float leafPx = cards || CardsActive || _bladeCount == 0 || cam == null || cam.orthographic || !(_settings.leafMinPixels > 0f) ? 0f : _bladeSum / _bladeCount * focal / _settings.leafMinPixels;
        cmd.SetComputeVectorParam(cs, kLeafPx, new Vector4(leafPx, LeafPxGrow, 0f, 0f));
        bool cheap = cheapLeafShadows && !cards;
        cmd.SetComputeVectorParam(cs, kShadowLeaf, new Vector4(cheap ? Mathf.Clamp(_settings.shadowLeafKeep, 0.1f, 1f) : 1f,
                                                               cheap ? Mathf.Max(ShrubLeafLod.GrowMax, _settings.shadowLeafGrowCap, leafPx > 0f ? LeafPxGrow : 0f) : leafPx > 0f ? LeafPxGrow : ShrubLeafLod.GrowMax,
                                                               padCull ? 1f : 0f, 0f));
        cmd.SetComputeIntParams(cs, kDrawnCaps, drawnCaps);
        if (padCull)
        {
            BindHiZ(cmd, cam, _kPadCull, hiZ);
            cmd.SetComputeBufferParam(cs, _kPadCull, kVariants, variants);
            cmd.SetComputeBufferParam(cs, _kPadCull, kInstances, _instanceBuf);
            cmd.SetComputeBufferParam(cs, _kPadCull, kSegments, _segments);
            cmd.SetComputeBufferParam(cs, _kPadCull, kVolumes, _volumes);
            cmd.SetComputeBufferParam(cs, _kPadCull, kSegFramesRO, _segFrames);
            BindSnow(cmd, _kPadCull);
            cmd.SetComputeBufferParam(cs, _kPadCull, kCounters, counters);
            cmd.SetComputeBufferParam(cs, _kPadCull, kListed, _listed);
            cmd.SetComputeBufferParam(cs, _kPadCull, kPadBounds, padBounds);
            cmd.SetComputeBufferParam(cs, _kPadCull, kPadFlags, _padFlags);
            cmd.DispatchCompute(cs, _kPadCull, _dispatchArgs, 6 * 4);   // byte offset of word 6
        }
        int k = _kLeafCullTree;
        BindHiZ(cmd, cam, k, hiZ);
        cmd.SetComputeBufferParam(cs, k, kVariants, variants);
        cmd.SetComputeBufferParam(cs, k, kInstances, _instanceBuf);
        cmd.SetComputeBufferParam(cs, k, kSegments, _segments);
        cmd.SetComputeBufferParam(cs, k, kVolumes, _volumes);
        cmd.SetComputeBufferParam(cs, k, kLeaves, records);
        cmd.SetComputeBufferParam(cs, k, kSegFramesRO, _segFrames);
        BindSnow(cmd, k);
        cmd.SetComputeBufferParam(cs, k, kVolStateRO, _volState);
        cmd.SetComputeBufferParam(cs, k, kCounters, counters);
        cmd.SetComputeBufferParam(cs, k, kPartList, list);
        cmd.SetComputeBufferParam(cs, k, kListed, _listed);
        cmd.SetComputeBufferParam(cs, k, kPadFlags, _padFlags);
        cmd.SetComputeBufferParam(cs, k, kDrawn, _drawn);
        cmd.SetComputeBufferParam(cs, k, kCuts, _cuts);   // Task 7f: leaves / cards / fronds outside a cut range are not kept
        cmd.SetComputeBufferParam(cs, k, kLobes, _lobes);   // Task 7h crown normals (read only with _ShrubCrownNormal on)
        cmd.SetComputeVectorParam(cs, kCrownNormalC, ShrubLook.CrownNormalVector(_species));
        cmd.SetComputeVectorParam(cs, kCloudC, ShrubLook.CloudVector(_species));   // Task 7j
        cmd.DispatchCompute(cs, k, _dispatchArgs, 0);
    }

    Vector4 ShadeParams()
    {
        var s = _settings;
        // a palm frond or a monstera leaf that turned toward the eye would be seen turning
        if (_species != null && _species.build != null && _species.build.placedLeaves) return new Vector4(s.farShading.x, Mathf.Max(s.farShading.y, s.farShading.x + 0.01f), 1e5f, 2e5f);
        return new Vector4(s.farShading.x, Mathf.Max(s.farShading.y, s.farShading.x + 0.01f), s.billboard.x, Mathf.Max(s.billboard.y, s.billboard.x + 0.01f));
    }

    // only while the cores draw (a shell without its core material keeps every leaf, as the old cull)
    Vector4 CoreCullParams()
    {
        if (!CoresActive) return Vector4.zero;
        // blobs: they are there a little before the leaves are gone
        if (HasBlobs) return new Vector4(Mathf.Lerp(BlobFrom, BlobTo, 0.3f), BlobTo, blobsCast ? 1f : 0f, Mathf.Clamp(_settings.blobOuterLeaves, 0.001f, 1f));
        var b = _species.build;
        return new Vector4(b.coreTakeover.x, Mathf.Max(b.coreTakeover.y, b.coreTakeover.x + 0.01f), Mathf.Clamp(b.coreShadowThin, 0f, 0.95f), 0f);
    }

    float BlobFrom => _species.build.blobsSeen ? _settings.blobFrom : 1e6f;
    float BlobTo => Mathf.Max(_settings.blobTo, BlobFrom + 0.1f);

    // (d1, d2, half band) as ShrubRenderer.BarkLodPick
    Vector4 BarkLodParams()
    {
        float half = 0.5f * Mathf.Max(0.01f, _settings.barkLodFade);
        float d1 = _settings.barkLodDistances.x, d2 = Mathf.Max(_settings.barkLodDistances.y, d1 + 2f * half);
        return new Vector4(d1, d2, half, 0f);
    }

    void Cull(CommandBuffer cmd, Camera cam, Vector3 eye, bool hiZ)
    {
        var cs = _cs;
        var p = _packed;
        int leafCap = Mathf.Max(1, _settings.leafListCapacity), tubeCap = Mathf.Max(0, _settings.tubeListCapacity);
        int barkCap = Mathf.Max(1, _settings.barkListCapacity);
        for (int i = 0; i < 6; i++) _planeVec[i] = new Vector4(_planes[i].normal.x, _planes[i].normal.y, _planes[i].normal.z, _planes[i].distance);
        float shadowDist = ShadowDistance();
        Vector3 sun = SunDirection();
        bool casts = _settings.shadows != ShadowCastingMode.Off && shadowDist > 0f && sun != Vector3.zero;
        bool leafCast = casts && leafShadows && drawLeaves;
        bool barkCast = casts && barkShadows && drawBark;
        bool leaves = drawLeaves && p.maxLeaves > 0;
        bool parts = leaves && PartsActive;   // berries and flowers go with the leaves (key 2)
        _partsCulled = parts;
        bool coresOn = leaves && CoresActive && (CoreSeen || (leafCast && _castAny && (!HasBlobs || blobsCast)));   // volume cores too
        _coresCulled = coresOn;
        bool cardsOn = drawLeaves && CardsActive;   // clump cards (key 2, with the leaves)
        _cardsCulled = cardsOn;
        bool tubes = drawBark && TubesActive;
        bool tubeCast = tubes && barkCast;
        int shadowBin = Mathf.Clamp(_settings.tubeShadowBin, 1, 2);

        cmd.SetComputeIntParam(cs, kInstanceCount, _instances.Count);
        cmd.SetComputeIntParam(cs, kSegStride, p.segStride);
        cmd.SetComputeIntParam(cs, kVolStride, p.volStride);
        cmd.SetComputeIntParam(cs, kMeshWords, _meshLists * DrawWords);
        // cached int[4]s (SetComputeIntParams' params array would allocate every call)
        bool prep = PrepActive;
        _prepCulled = prep;
        _cullLod = prep && leafLod;
        _cullQuadShadow = prep && (cheapLeafShadows || leafLod);
        SetLeafIndexCounts(cmd, prep, _i4LeafIdx, _i4LeafIdx2);
        if (tubes)
            cmd.SetComputeIntParams(cs, kTubeIndexCounts, Set4(_i4TubeIdx, ShrubTubeCpu.IndexCount(0), ShrubTubeCpu.IndexCount(1),
                                                              ShrubTubeCpu.IndexCount(2), ShrubTubeCpu.IndexCount(shadowBin)));
        else cmd.SetComputeIntParams(cs, kTubeIndexCounts, Set4(_i4TubeIdx, 0, 0, 0, 0));
        cmd.SetComputeIntParams(cs, kListOffsets, Set4(_i4Offsets, _offNear, _offFar, _offShadow, _offBark));
        cmd.SetComputeIntParams(cs, kTubeOffsets, Set4(_i4TubeOff, _offTube, _offTube + tubeCap, _offTube + 2 * tubeCap, _offTube + 3 * tubeCap));
        cmd.SetComputeIntParams(cs, kCaps, Set4(_i4Caps, leafCap, tubeCap, barkCap, _slotOf.Length));
        // the leaf dispatch's x also covers the parts' second CSLeafCull (threads past a variant's count exit)
        int leafGroups = leaves || cardsOn ? (Mathf.Max(Mathf.Max(leaves ? p.maxLeaves : 0, parts ? p.maxParts : 0), Mathf.Max(coresOn ? p.maxCores : 0, cardsOn ? p.maxCards : 0)) + 63) / 64 : 0;
        cmd.SetComputeIntParams(cs, kDispatchInit, Set4(_i4Dispatch, leafGroups, tubes ? (p.maxTubes + 63) / 64 : 0, (p.volStride + 63) / 64, 0));
        cmd.SetComputeVectorParam(cs, kBarkLod, BarkLodParams());
        cmd.SetComputeVectorParam(cs, kBarkShadow, new Vector4(BarkShadowApart(barkCast) ? _settings.barkShadowCoarser : 0f, _settings.barkShadowNear, _settings.barkShadowCoarser > 0 && hiZ ? 1f : 0f, 0f));
        cmd.SetComputeVectorParam(cs, kEye, eye);
        cmd.SetComputeVectorParam(cs, kSnowFar, SnowFar());   // Task 7k fix round 1 (x 0: off, nothing read)
        cmd.SetComputeVectorParam(cs, kThin, ThinParams());
        cmd.SetComputeVectorArrayParam(cs, kFrustum, _planeVec);
        cmd.SetComputeVectorParam(cs, kSun, new Vector4(sun.x, sun.y, sun.z, leafCast || barkCast ? 1f : 0f));
        var shadowVec = new Vector4(shadowDist, leafCast ? 1f : 0f, tubeCast ? 1f : 0f, 0f);
        cmd.SetComputeVectorParam(cs, kShadow, shadowVec);
        // the tube bin pick in pixels (ShrubTubeCpu.PickBin); an orthographic camera is binned as a 60 deg one
        float pixelAngle = ShrubTubeCpu.PixelAngle(cam != null && !cam.orthographic ? cam.fieldOfView : 60f, cam != null ? cam.pixelHeight : 1080);
        cmd.SetComputeVectorParam(cs, kTubeLod, new Vector4(pixelAngle, Mathf.Max(0f, _settings.tubeDropPixels),
                                                            _settings.tubeBinPixels.x, Mathf.Min(_settings.tubeBinPixels.y, _settings.tubeBinPixels.x)));
        cmd.SetComputeVectorParam(cs, kCoreCull, CoreCullParams());   // leaves and parts (the core cull sets 0)
        cmd.SetComputeFloatParam(cs, kReach0, ShrubSystemCpu.WindReach(0f));
        cmd.SetComputeFloatParam(cs, kReachK, ShrubSystemCpu.WindReach(1f) - ShrubSystemCpu.WindReach(0f));

        // clear
        cmd.SetComputeBufferParam(cs, _kClear, kCounters, _counters);
        cmd.SetComputeBufferParam(cs, _kClear, kDispatch, _dispatch);
        cmd.SetComputeBufferParam(cs, _kClear, kMeshCounters, _meshCounters);
        cmd.SetComputeBufferParam(cs, _kClear, kMeshInit, _meshInit);
        cmd.DispatchCompute(cs, _kClear, (Mathf.Max(1, _meshLists * DrawWords) + 63) / 64, 1, 1);

        // instances
        BindHiZ(cmd, cam, _kInstCull, hiZ);
        cmd.SetComputeBufferParam(cs, _kInstCull, kVariants, _variantBuf);
        cmd.SetComputeBufferParam(cs, _kInstCull, kInstances, _instanceBuf);
        cmd.SetComputeBufferParam(cs, _kInstCull, kCounters, _counters);
        cmd.SetComputeBufferParam(cs, _kInstCull, kDispatch, _dispatch);
        cmd.SetComputeBufferParam(cs, _kInstCull, kMeshCounters, _meshCounters);
        cmd.SetComputeBufferParam(cs, _kInstCull, kPartList, _partList);
        cmd.SetComputeBufferParam(cs, _kInstCull, kListed, _listed);
        cmd.SetComputeBufferParam(cs, _kInstCull, kSlotBox, _slotBox);   // driven boxes (Task 7f)
        cmd.SetComputeBufferParam(cs, _kInstCull, kCells, _cells);
        cmd.SetComputeBufferParam(cs, _kInstCull, kSegments, _segments);
        cmd.SetComputeBufferParam(cs, _kInstCull, kSegFramesRO, _segFrames);
        BindSnow(cmd, _kInstCull);   // Task 7k fix round 1: the droop pad
        cmd.DispatchCompute(cs, _kInstCull, (_instances.Count + 63) / 64, 1, 1);
        if (prep && (leaves || cardsOn))
        {
            // the pad cull's dispatch words 6-8 (Task 7d)
            cmd.SetComputeBufferParam(cs, _kPadArgs, kDispatch, _dispatch);
            cmd.DispatchCompute(cs, _kPadArgs, 1, 1, 1);
        }
        cmd.CopyBuffer(_dispatch, _dispatchArgs);   // D3D11: the args buffer has no structured view

        // leaves of the listed instances
        if (leaves && prep)
        {
            // tree leaves (Task 7d): the pads, then the leaves' records (the loose leaves cast only near when there are cards)
            if (cardsOn) cmd.SetComputeVectorParam(cs, kShadow, new Vector4(Mathf.Min(shadowDist, Mathf.Max(0f, _settings.looseLeafShadowDistance)), shadowVec.y, shadowVec.z, 0f));
            CullTreeLeaves(cmd, cam, hiZ, false, _leaves, _variantBuf, _counters, _partList, _padBoundsLeaf,
                           Set4(_i4Drawn, 0, _drawnLeafCap, _offMid, 0));
            if (cardsOn) cmd.SetComputeVectorParam(cs, kShadow, shadowVec);
        }
        else if (leaves)
        {
            BindHiZ(cmd, cam, _kLeafCull, hiZ);
            cmd.SetComputeBufferParam(cs, _kLeafCull, kVariants, _variantBuf);
            cmd.SetComputeBufferParam(cs, _kLeafCull, kInstances, _instanceBuf);
            cmd.SetComputeBufferParam(cs, _kLeafCull, kSegments, _segments);
            cmd.SetComputeBufferParam(cs, _kLeafCull, kVolumes, _volumes);
            cmd.SetComputeBufferParam(cs, _kLeafCull, kLeaves, _leaves);
            cmd.SetComputeBufferParam(cs, _kLeafCull, kSegFramesRO, _segFrames);
            BindSnow(cmd, _kLeafCull);
            cmd.SetComputeBufferParam(cs, _kLeafCull, kCounters, _counters);
            cmd.SetComputeBufferParam(cs, _kLeafCull, kPartList, _partList);
            cmd.SetComputeBufferParam(cs, _kLeafCull, kListed, _listed);
            // clump cards: the loose leaves cast only near (the instance cull above listed casters to the full distance)
            if (cardsOn) cmd.SetComputeVectorParam(cs, kShadow, new Vector4(Mathf.Min(shadowDist, Mathf.Max(0f, _settings.looseLeafShadowDistance)), shadowVec.y, shadowVec.z, 0f));
            cmd.DispatchCompute(cs, _kLeafCull, _dispatchArgs, 0);
            if (cardsOn) cmd.SetComputeVectorParam(cs, kShadow, shadowVec);
        }

        // bark tube strands of the listed instances (dispatch words 3-5: x = tube groups, y = listed instances)
        if (tubes)
        {
            BindHiZ(cmd, cam, _kTubeCull, hiZ);
            cmd.SetComputeBufferParam(cs, _kTubeCull, kVariants, _variantBuf);
            cmd.SetComputeBufferParam(cs, _kTubeCull, kInstances, _instanceBuf);
            cmd.SetComputeBufferParam(cs, _kTubeCull, kSegments, _segments);
            cmd.SetComputeBufferParam(cs, _kTubeCull, kTubes, _tubes);
            cmd.SetComputeBufferParam(cs, _kTubeCull, kSegFramesRO, _segFrames);
            BindSnow(cmd, _kTubeCull);
            cmd.SetComputeBufferParam(cs, _kTubeCull, kCounters, _counters);
            cmd.SetComputeBufferParam(cs, _kTubeCull, kPartList, _partList);
            cmd.SetComputeBufferParam(cs, _kTubeCull, kListed, _listed);
            cmd.SetComputeBufferParam(cs, _kTubeCull, kCuts, _cuts);   // Task 7f
            cmd.DispatchCompute(cs, _kTubeCull, _dispatchArgs, 3 * 4);   // byte offset of word 3
        }

        cmd.SetComputeBufferParam(cs, _kFinalize, kCounters, _counters);
        cmd.SetComputeBufferParam(cs, _kFinalize, kMeshCounters, _meshCounters);
        cmd.DispatchCompute(cs, _kFinalize, (Mathf.Max(Draws, _meshLists) + 63) / 64, 1, 1);
        cmd.CopyBuffer(_counters, _args);
        cmd.CopyBuffer(_meshCounters, _meshArgs);

        if (parts) CullParts(cmd, cam, hiZ, tubeCap, barkCap);
        if (coresOn) CullCores(cmd, cam, hiZ, tubeCap, barkCap);
        if (cardsOn) CullCards(cmd, cam, hiZ, tubeCap, barkCap);
    }

    // Clump cards (GPU trees Task 7b), last: CSLeafCull once more on the card records (read as leaves: the moved twig
    // point, reach + bend) with the card variant table and the cards' thinning, into their own counters and lists (as
    // CullCores); they cast to the full shadow distance. The next cull sets _ShrubThin again.
    void CullCards(CommandBuffer cmd, Camera cam, bool hiZ, int tubeCap, int barkCap)
    {
        var cs = _cs;
        int cap = Mathf.Max(1, _settings.cardListCapacity);
        cmd.SetComputeIntParam(cs, kMeshWords, 0);
        cmd.SetComputeVectorParam(cs, kCoreCull, Vector4.zero);
        cmd.SetComputeVectorParam(cs, kThin, CardThinParams());
        bool prep = _prepCulled;
        SetLeafIndexCounts(cmd, prep, _i4CardIdx, _i4CardIdx2);
        cmd.SetComputeIntParams(cs, kListOffsets, Set4(_i4CardOff, 0, cap, 2 * cap, 0));
        cmd.SetComputeIntParams(cs, kCaps, Set4(_i4CardCaps, cap, tubeCap, barkCap, _slotOf.Length));
        cmd.SetComputeBufferParam(cs, _kClear, kCounters, _cardCounters);
        cmd.SetComputeBufferParam(cs, _kClear, kDispatch, _partDispatch);
        cmd.SetComputeBufferParam(cs, _kClear, kMeshCounters, _meshCounters);
        cmd.SetComputeBufferParam(cs, _kClear, kMeshInit, _meshInit);
        cmd.DispatchCompute(cs, _kClear, 1, 1, 1);

        if (prep)
            CullTreeLeaves(cmd, cam, hiZ, true, _cards, _cardVariantBuf, _cardCounters, _cardList, _padBoundsCard,
                           Set4(_i4CardDrawn, _drawnLeafCap, _drawnCardCap, 3 * cap, 0));
        else
        {
        BindHiZ(cmd, cam, _kLeafCull, hiZ);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kVariants, _cardVariantBuf);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kInstances, _instanceBuf);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kSegments, _segments);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kVolumes, _volumes);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kLeaves, _cards);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kSegFramesRO, _segFrames);
        BindSnow(cmd, _kLeafCull);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kCounters, _cardCounters);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kPartList, _cardList);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kListed, _listed);
        cmd.DispatchCompute(cs, _kLeafCull, _dispatchArgs, 0);
        }

        cmd.SetComputeBufferParam(cs, _kFinalize, kCounters, _cardCounters);
        cmd.SetComputeBufferParam(cs, _kFinalize, kMeshCounters, _meshCounters);
        cmd.DispatchCompute(cs, _kFinalize, 1, 1, 1);
        cmd.CopyBuffer(_cardCounters, _cardArgs);   // D3D11: no structured view on the args
    }

    // Volume cores of the listed instances (shrub shell-core plan 2026-12-22), last: CSLeafCull once more on the core
    // records (read as leaves: the moved attach point, reach; rank 0 and _ShrubCoreCull 0, so never thinned or handed
    // over) with the core variant table, into their own counters (draws 4-6) and lists; as CullParts.
    void CullCores(CommandBuffer cmd, Camera cam, bool hiZ, int tubeCap, int barkCap)
    {
        var cs = _cs;
        int coreCap = CoreCap;
        cmd.SetComputeIntParam(cs, kMeshWords, 0);
        // blobs: w < 0, a camera sees them only past -w; near, they only cast. The far mesh from 90 m
        cmd.SetComputeVectorParam(cs, kCoreCull, HasBlobs ? new Vector4(0f, 0f, 0f, -Mathf.Max(0.01f, BlobFrom)) : Vector4.zero);
        if (HasBlobs) cmd.SetComputeVectorParam(cs, kThin, new Vector4(0f, 1f, 90f, 1f));
        cmd.SetComputeIntParams(cs, kLeafIndexCounts, Set4(_i4CoreIdx, ShrubCore.NearIndexCount, ShrubCore.FarIndexCount, ShrubCore.NearIndexCount, 0));
        cmd.SetComputeIntParams(cs, kLeafIndexCounts2, Set4(_i4LeafIdx2, 0, 0, 0, 0));   // no mid draw, the far strip casts (Task 7d)
        cmd.SetComputeIntParams(cs, kListOffsets, Set4(_i4CoreOff, 0, coreCap, 2 * coreCap, 0));
        cmd.SetComputeIntParams(cs, kCaps, Set4(_i4CoreCaps, coreCap, tubeCap, barkCap, _slotOf.Length));
        cmd.SetComputeBufferParam(cs, _kClear, kCounters, _coreCounters);
        cmd.SetComputeBufferParam(cs, _kClear, kDispatch, _partDispatch);
        cmd.SetComputeBufferParam(cs, _kClear, kMeshCounters, _meshCounters);
        cmd.SetComputeBufferParam(cs, _kClear, kMeshInit, _meshInit);
        cmd.DispatchCompute(cs, _kClear, 1, 1, 1);

        BindHiZ(cmd, cam, _kLeafCull, hiZ);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kVariants, _coreVariantBuf);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kInstances, _instanceBuf);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kSegments, _segments);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kVolumes, _volumes);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kLeaves, _cores);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kSegFramesRO, _segFrames);
        BindSnow(cmd, _kLeafCull);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kCounters, _coreCounters);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kPartList, _coreList);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kListed, _listed);
        cmd.DispatchCompute(cs, _kLeafCull, _dispatchArgs, 0);

        cmd.SetComputeBufferParam(cs, _kFinalize, kCounters, _coreCounters);
        cmd.SetComputeBufferParam(cs, _kFinalize, kMeshCounters, _meshCounters);
        cmd.DispatchCompute(cs, _kFinalize, 1, 1, 1);
        cmd.CopyBuffer(_coreCounters, _coreArgs);   // D3D11: no structured view on the args
    }

    bool CoresActive => CoreMat != null && (drawBlobs || !HasBlobs) && _cores != null && _packed.maxCores > 0;
    bool _coresCulled;

    // Berries and flowers of the listed instances, after everything else (bramble plan 2026-12-22 Task 3): the leaf
    // kernels again, unchanged, on the part records (a ShrubPart is read as a leaf: moved stalk base, stalk + reach,
    // its volume's thinning, frustum, Hi-Z box, the sun-swept shadow test without Hi-Z) with the part variant table
    // (firstLeaf / leafCount = the parts'), into their own counters (draws 4-6 = near / far / shadow) and lists.
    // _MeshWords 0 keeps CSShrubClear / CSFinalize off the mesh-bark counters; the clear writes a scratch dispatch
    // buffer, so the real one keeps this frame's listed instances (the part cull's y).
    void CullParts(CommandBuffer cmd, Camera cam, bool hiZ, int tubeCap, int barkCap)
    {
        var cs = _cs;
        int partCap = Mathf.Max(1, _settings.partListCapacity);
        cmd.SetComputeIntParam(cs, kMeshWords, 0);
        cmd.SetComputeIntParams(cs, kLeafIndexCounts, Set4(_i4PartIdx, ShrubRenderer.PartIndexCount, ShrubRenderer.PartIndexCount, 0, 0));
        cmd.SetComputeIntParams(cs, kLeafIndexCounts2, Set4(_i4LeafIdx2, 0, 0, 0, 0));   // no mid draw, the far strip casts (Task 7d)
        cmd.SetComputeIntParams(cs, kListOffsets, Set4(_i4PartOff, 0, partCap, 2 * partCap, 0));
        cmd.SetComputeIntParams(cs, kCaps, Set4(_i4PartCaps, partCap, tubeCap, barkCap, _slotOf.Length));
        cmd.SetComputeBufferParam(cs, _kClear, kCounters, _partCounters);
        cmd.SetComputeBufferParam(cs, _kClear, kDispatch, _partDispatch);
        cmd.SetComputeBufferParam(cs, _kClear, kMeshCounters, _meshCounters);
        cmd.SetComputeBufferParam(cs, _kClear, kMeshInit, _meshInit);
        cmd.DispatchCompute(cs, _kClear, 1, 1, 1);

        BindHiZ(cmd, cam, _kLeafCull, hiZ);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kVariants, _partVariantBuf);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kInstances, _instanceBuf);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kSegments, _segments);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kVolumes, _volumes);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kLeaves, _parts);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kSegFramesRO, _segFrames);
        BindSnow(cmd, _kLeafCull);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kCounters, _partCounters);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kPartList, _berryList);
        cmd.SetComputeBufferParam(cs, _kLeafCull, kListed, _listed);
        cmd.DispatchCompute(cs, _kLeafCull, _dispatchArgs, 0);

        cmd.SetComputeBufferParam(cs, _kFinalize, kCounters, _partCounters);
        cmd.SetComputeBufferParam(cs, _kFinalize, kMeshCounters, _meshCounters);
        cmd.DispatchCompute(cs, _kFinalize, 1, 1, 1);
        cmd.CopyBuffer(_partCounters, _partArgs);   // D3D11: no structured view on the args
    }

    // Parts are culled and drawn: a material, part records and lists.
    bool PartsActive => partMaterial != null && _parts != null && _packed.maxParts > 0;

    // The grass's Hi-Z pyramid for this camera (last frame's depth), bound to this kernel, or none (_ShrubHiZSize.x = 0).
    void BindHiZ(CommandBuffer cmd, Camera cam, int kernel, bool allowed)
    {
        var cs = _cs;
        GrassHiZFeature.Pyramid p = null;
        if (!(occlusionCulling && allowed && cam != null && GrassHiZFeature.TryGet(cam, out p)))
        {
            cmd.SetComputeTextureParam(cs, kernel, kHiZ, Texture2D.whiteTexture);
            cmd.SetComputeVectorParam(cs, kHiZSize, Vector4.zero);
            cmd.SetComputeVectorArrayParam(cs, kHiZMips, _noMips);
            return;
        }
        cmd.SetComputeTextureParam(cs, kernel, kHiZ, p.atlas);
        cmd.SetComputeMatrixParam(cs, kHiZViewProj, p.viewProj);
        cmd.SetComputeVectorParam(cs, kHiZSize, new Vector4(p.depthWidth * 0.5f, p.depthHeight * 0.5f, p.mipCount, 0f));
        cmd.SetComputeVectorArrayParam(cs, kHiZMips, p.mips);
        cmd.SetComputeVectorParam(cs, kHiZParams, new Vector4(p.reversedZ ? 1f : 0f, Mathf.Max(0f, _settings.occlusionDepthMargin), p.flipY ? 1f : 0f, 0f));
        cmd.SetComputeVectorParam(cs, kHiZCamFwd, p.camForward);
    }

    static float ShadowDistance()
    {
        var urp = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
        return urp != null ? urp.shadowDistance : QualitySettings.shadowDistance;
    }

    static int[] Set4(int[] a, int x, int y, int z, int w) { a[0] = x; a[1] = y; a[2] = z; a[3] = w; return a; }

    // Tubes are drawn this frame (else the mesh bark): the mode, a tube material, tubes in the variants, tube lists.
    bool TubesActive => barkMode == BarkMode.Tubes && _tubeMat != null && _tubes != null && _packed.maxTubes > 0 && _settings.tubeListCapacity > 0;

    // Without RenderSettings.sun the brightest shadowed directional light, searched once a second (Light.GetLights
    // allocates an array), also when there is none (review minor c: no search every frame in a scene without one); at
    // once only when the cached light was disabled.
    static Light s_sunCache;
    static float s_sunCacheTime = -10f;

    static Vector3 SunDirection()
    {
        Light sun = RenderSettings.sun;
        if (sun == null || !sun.isActiveAndEnabled)
        {
            bool lost = s_sunCache != null && !s_sunCache.isActiveAndEnabled;
            if (Time.unscaledTime - s_sunCacheTime > 1f || lost)
            {
                s_sunCacheTime = Time.unscaledTime;
                s_sunCache = null;
                foreach (var l in Light.GetLights(LightType.Directional, 0))
                    if (l.isActiveAndEnabled && l.shadows != LightShadows.None && (s_sunCache == null || l.intensity > s_sunCache.intensity)) s_sunCache = l;
            }
            sun = s_sunCache;
        }
        if (sun == null || sun.shadows == LightShadows.None) return Vector3.zero;
        return sun.transform.forward;
    }

    void SetCommon(MaterialPropertyBlock m, Vector3 eye)
    {
        m.SetBuffer(kSegments, _segments);
        m.SetBuffer(kSegFrames, _segFrames);
        m.SetBuffer(kVolumes, _volumes);
        m.SetBuffer(kVolState, _volState);
        m.SetBuffer(kLeaves, _leaves);
        m.SetBuffer(kLobes, _lobes);   // Task 7h (tree leaves' per-vertex path; the prep path reads it in the cull)
        m.SetBuffer(kShVariants, _variantBuf);
        m.SetBuffer(kShInstances, _instanceBuf);
        m.SetBuffer(kPartList, _partList);
        m.SetBuffer(kCuts, _cuts);   // tree bark (Task 7f; read only by _SHRUB_DRYWOOD + _SHRUB_INSTANCED)
        m.SetBuffer(kSegNext, _segNext);
        m.SetBuffer(kSegRings, _segRings);
        m.SetBuffer(kSnow, _snowBuf);          // Task 7k fix round 1: the far trees' drooped rest poses
        m.SetBuffer(kSnowPose, _snowPoseBuf);
        m.SetVector(kSnowFar, _snowFar);
        m.SetInteger(kShSegStride, _packed.segStride);
        m.SetInteger(kShVolStride, _packed.volStride);
        m.SetVector(kEye, eye);
        m.SetVector(kThin, ThinParams());
        m.SetVector(kShade, ShadeParams());
        m.SetFloat(kDebug, debugView);
        m.SetFloat(kBarkTile, Mathf.Max(0.01f, _species.barkTileMetres));
        m.SetColor(kBarkTint, _species.barkTint);
        m.SetColor(kYoungTint, _species.youngBarkTint);
        m.SetColor(kLeafTop, _species.leafTop);
        m.SetColor(kLeafUnder, _species.leafUnder);
        m.SetColor(kLeafAutumn, _species.leafAutumn);
        m.SetFloat(kTranslucency, _species.translucency);
        m.SetFloat(kYellow, _species.yellowingFraction);
        m.SetFloat(kDamage, _species.damageFraction);
        m.SetFloat(kWidth, _species.bladeWidthRatio);
        m.SetFloat(kTeeth, _species.teethPerSide);
        m.SetInteger(kLeafRegion, 0);
        m.SetVector(kLodFade, Vector4.zero);
        ShrubLook.SetBark(m, _species);   // the species' own bark set, if it has one (nothing for the hazel)
    }

    void Draw(Camera cam, Vector3 eye)
    {
        var rp = new RenderParams(_barkMat)
        {
            camera = cam,   // this camera only: its own cull (the args)
            worldBounds = _camAny ? _camBox : _castBox,
            receiveShadows = true,
            layer = _settings.layer,
            motionVectorMode = MotionVectorGenerationMode.Object,
        };
        bool casts = _settings.shadows != ShadowCastingMode.Off && _castAny;
        if (drawBark)
        {
            if (TubesActive) DrawTubes(rp, eye, casts && barkShadows);
            else DrawBark(rp, eye, casts && barkShadows);
        }

        if (!drawLeaves || (_packed.maxLeaves == 0 && !CardsActive)) return;
        SetCommon(_mpbNear, eye); _mpbNear.SetInteger(kShListOffset, _offNear);
        SetCommon(_mpbFar, eye); _mpbFar.SetInteger(kShListOffset, _offFar);
        ShrubLook.SetTree(_mpbNear, _species);   // tree leaves (lobed / needle card; nothing for a Blade species)
        ShrubLook.SetTree(_mpbFar, _species);
        BuiltKinds(out bool leafOffsets, out ShrubCardKind cardKind);   // Task 7c fix 6: what the builds chose
        ShrubLook.SetBuilt(_mpbNear, _species, leafOffsets, cardKind, false);
        ShrubLook.SetBuilt(_mpbFar, _species, leafOffsets, cardKind, false);
        var lp = rp;
        lp.material = _leafMat;
        lp.shadowCastingMode = ShadowCastingMode.Off;
        // Task 7d fix 1: the block is copied at the draw call, so the records go on it first
        bool prep = _prepCulled && _drawn != null;
        SetPrep(_mpbNear, prep); SetPrep(_mpbFar, prep);
        lp.matProps = _mpbNear;
        if (_camAny && LeafList(cam, 0)) Send(0, lp, _leafIndices, _args, DrawLeafNear);
        lp.matProps = _mpbFar;
        if (_camAny && LeafList(cam, 1)) Send(0, lp, _leafIndices, _args, DrawLeafFar);
        if (prep && _cullLod && _camAny && LeafList(cam, 2))
        {
            // Task 7d: the mid LOD (6 vertices)
            SetCommon(_mpbMid, eye); _mpbMid.SetInteger(kShListOffset, _offMid);
            ShrubLook.SetTree(_mpbMid, _species);
            ShrubLook.SetBuilt(_mpbMid, _species, leafOffsets, cardKind, false);
            SetPrep(_mpbMid, true);
            lp.matProps = _mpbMid;
            Send(0, lp, _leafIndices, _args, DrawLeafMid);
        }
        if (casts && leafShadows && !BlobsCastAll)
        {
            lp.worldBounds = _castBox;
            SetCommon(_mpbShadow, eye); _mpbShadow.SetInteger(kShListOffset, _offShadow);
            ShrubLook.SetTree(_mpbShadow, _species);
            ShrubLook.SetBuilt(_mpbShadow, _species, leafOffsets, cardKind, false);
            SetPrep(_mpbShadow, prep);
            lp.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            lp.matProps = _mpbShadow;
            Send(0, lp, _leafIndices, _args, DrawLeafShadow);
        }
        if (PartsActive) DrawParts(rp, eye, casts && leafShadows);
        if (CoresActive && _coresCulled) DrawCores(rp, eye, casts && leafShadows);
        if (CardsActive && _cardsCulled) DrawCards(rp, eye, casts && leafShadows);
    }

    // Task 7d: the drawn-leaf records on a tree leaf / card block (_ShrubLeafPrep 0 = the old per-vertex path)
    void SetPrep(MaterialPropertyBlock m, bool prep)
    {
        if (_drawn == null) return;   // the hazel / bramble: their blocks stay as they were
        m.SetBuffer(kDrawn, _drawn);
        m.SetFloat(kLeafPrepOn, prep ? 1f : 0f);
    }

    // Task 7c fix 6: the leaf / card kind the variants' builds chose (one draw holds every variant: a variant that fell
    // back from the merged crown has zero leaf offsets, so offsets on is harmless for it; the frond kind wins, then the crown)
    void BuiltKinds(out bool leafOffsets, out ShrubCardKind kind)
    {
        leafOffsets = false; kind = ShrubCardKind.None;
        foreach (ShrubData d in _variants)
        {
            if (d == null) continue;
            leafOffsets |= d.LeafOffsets;
            if (ShrubCardKinds.FrondLike(d.CardKind) || (d.CardKind == ShrubCardKind.Crown && !ShrubCardKinds.FrondLike(kind))
                || (d.CardKind == ShrubCardKind.Clump && kind == ShrubCardKind.None)) kind = d.CardKind;
        }
    }

    // Clump cards: near / far camera lists (no shadows) + the casters, the leaf material and index buffer, one draw each;
    // the block carries the cards' records, variant table (its rest box = the crown), lists and thinning, shape 2.
    void DrawCards(RenderParams rp, Vector3 eye, bool cast)
    {
        int cap = Mathf.Max(1, _settings.cardListCapacity);
        void Bind(MaterialPropertyBlock m, int offset)
        {
            SetCommon(m, eye);
            m.SetBuffer(kLeaves, _cards);
            m.SetBuffer(kShVariants, _cardVariantBuf);
            m.SetBuffer(kPartList, _cardList);
            m.SetInteger(kShListOffset, offset);
            m.SetVector(kThin, CardThinParams());
            ShrubLook.SetTree(m, _species);
            ShrubLook.SetClump(m, _species, default);   // (the instanced shader reads the crown from the variant table)
            BuiltKinds(out bool lo, out ShrubCardKind ck);
            ShrubLook.SetBuilt(m, _species, lo, ck, true);   // Task 7c fix 6
            SetPrep(m, _prepCulled);
        }
        var lp = rp;
        lp.material = _leafMat;
        lp.shadowCastingMode = ShadowCastingMode.Off;
        if (_camAny)
        {
        Bind(_mpbCardNear, 0);
        lp.matProps = _mpbCardNear;
        Send(1, lp, _leafIndices, _cardArgs, DrawLeafNear);
        Bind(_mpbCardFar, cap);
        lp.matProps = _mpbCardFar;
        Send(1, lp, _leafIndices, _cardArgs, DrawLeafFar);
        if (_prepCulled && _drawn != null && _cullLod)
        {
            Bind(_mpbCardMid, 3 * cap);   // Task 7d: the cards' mid LOD
            lp.matProps = _mpbCardMid;
            Send(1, lp, _leafIndices, _cardArgs, DrawLeafMid);
        }
        }
        if (cast)
        {
            lp.worldBounds = _castBox;
            Bind(_mpbCardShadow, 2 * cap);
            lp.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            lp.matProps = _mpbCardShadow;
            Send(1, lp, _leafIndices, _cardArgs, DrawLeafShadow);
        }
    }

    // Volume cores: near (42 vertices) / far (26) camera lists (no shadows) + the casters (far mesh), one draw each.
    void DrawCores(RenderParams rp, Vector3 eye, bool cast)
    {
        int coreCap = CoreCap;
        void Bind(MaterialPropertyBlock m, int offset)
        {
            SetCommon(m, eye);
            m.SetBuffer(kShCores, _cores);
            m.SetBuffer(kShCoreBind, _coreBind);
            m.SetBuffer(kShVariants, _coreVariantBuf);
            m.SetBuffer(kPartList, _coreList);
            m.SetInteger(kShListOffset, offset);
            m.SetBuffer(kShCoreShape, _coreShape);
            if (HasBlobs) ShrubLook.SetBlobs(m, _species, BlobFrom, Mathf.Lerp(BlobFrom, BlobTo, 0.7f), offset == 2 * coreCap);
            else ShrubLook.SetCore(m, _species);
        }
        var cp = rp;
        cp.material = CoreMat;
        cp.shadowCastingMode = ShadowCastingMode.Off;
        if (CoreSeen && NearList(CoreSwitch))
        {
            Bind(_mpbCoreNear, 0);
            cp.matProps = _mpbCoreNear;
            Send(2, cp, _coreIndices, _coreArgs, DrawLeafNear);
        }
        if (CoreSeen && FarList(CoreSwitch))
        {
            Bind(_mpbCoreFar, coreCap);
            cp.matProps = _mpbCoreFar;
            Send(2, cp, _coreIndices, _coreArgs, DrawLeafFar);
        }
        if (cast && (!HasBlobs || blobsCast))
        {
            cp.worldBounds = _castBox;
            Bind(_mpbCoreShadow, 2 * coreCap);
            if (HasBlobs) cp.material = _blobShadowMat;
            cp.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            cp.matProps = _mpbCoreShadow;
            Send(2, cp, _coreIndices, _coreArgs, DrawLeafShadow);
        }
    }

    // Berries and flowers: near / far camera lists (no shadows) + the casters, one indirect draw each over every instance.
    void DrawParts(RenderParams rp, Vector3 eye, bool cast)
    {
        int partCap = Mathf.Max(1, _settings.partListCapacity);
        void Bind(MaterialPropertyBlock m, int offset)
        {
            SetCommon(m, eye);
            m.SetBuffer(kShParts, _parts);
            m.SetBuffer(kShVariants, _partVariantBuf);
            m.SetBuffer(kPartList, _berryList);
            m.SetInteger(kShListOffset, offset);
            ShrubLook.SetParts(m, _species);
        }
        var pp = rp;
        pp.material = partMaterial;
        pp.shadowCastingMode = ShadowCastingMode.Off;
        float z = ThinParams().z;
        if (_camAny && NearList(z))
        {
            Bind(_mpbPartNear, 0);
            pp.matProps = _mpbPartNear;
            Send(3, pp, _partIndices, _partArgs, DrawLeafNear);
        }
        if (_camAny && FarList(z))
        {
            Bind(_mpbPartFar, partCap);
            pp.matProps = _mpbPartFar;
            Send(3, pp, _partIndices, _partArgs, DrawLeafFar);
        }
        if (cast)
        {
            pp.worldBounds = _castBox;
            Bind(_mpbPartShadow, 2 * partCap);
            pp.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            pp.matProps = _mpbPartShadow;
            Send(3, pp, _partIndices, _partArgs, DrawLeafShadow);
        }
    }

    // One RenderMeshIndirect per (variant, LOD) list that can hold an instance this frame. Which lists those are is
    // estimated on the CPU from each instance's distance (the GPU decides the actual content; an unused list would be an
    // empty draw). World-scale hook: this pass is O(instances) per camera.
    const float LodEdgeEpsilon = 0.05f;   // m

    // = ShrubSystem.compute ShrubBarkLodPick (lp = BarkLodParams)
    static void LodPick(float d, Vector4 lp, out int a, out int b)
    {
        a = d < lp.x ? 0 : d < lp.y ? 1 : 2;
        b = -1;
        if (Mathf.Abs(d - lp.x) < lp.z) { a = 0; b = 1; }
        else if (Mathf.Abs(d - lp.y) < lp.z) { a = 1; b = 2; }
    }

    bool BarkShadowApart(bool cast) => cast && _settings.barkShadowCoarser > 0;
    void Use(int list, in Bounds box)
    {
        if (_listUsed[list]) _listBox[list].Encapsulate(box); else { _listUsed[list] = true; _listBox[list] = box; }
    }
    void DrawBark(RenderParams rp, Vector3 eye, bool cast)
    {
        bool apart = BarkShadowApart(cast);   // the shadow-only lists hold every caster, the camera's draws cast none
        Array.Clear(_listUsed, 0, _listUsed.Length);
        if (_listBox.Length < _listUsed.Length) _listBox = new Bounds[_listUsed.Length];
        Vector4 lp = BarkLodParams();
        for (int i = 0; i < _instances.Count; i++)
        {
            int see = i < _see.Length ? _see[i] : 0;
            if (!_alive[i] || _far[i] || see == 0) continue;
            int v = (int)_instances[i].variant;
            if (v >= _packed.variants.Length) continue;   // added since the last pack (uploaded with the next Tick)
            bool cutI = ShrubCut.RecordOf(_instances[i].flags) >= 0;
            if (cutI) v += _variants.Count;   // the cut lists (fix round 2)
            float d = Vector3.Distance(_boxCentre[i], eye);
            var box = new Bounds(_boxCentre[i], 2f * (_boxHalf[i] + (0.05f + _snowPad * _instances[i].posScale.w) * Vector3.one));
            // the GPU picks from its own float distance: near a band edge (CPU vs GPU rounding, review fix 4) the
            // neighbouring LOD's lists are drawn too (an empty list is a no-op draw; a missing one would lose the shrub)
            for (int k = -1; k <= 1; k++)
            {
                LodPick(d + k * LodEdgeEpsilon, lp, out int a, out int b);
                if (cutI) { a = Mathf.Min(a, 1); if (b > 1) b = -1; }   // a cut instance: LOD1 at the coarsest (= CSInstanceCull)
                if ((see & 1) != 0)
                {
                Use(MeshList(v, a, false), box);
                if (b >= 0) Use(MeshList(v, b, false), box);
                else if (_settings.barkShadowCoarser > 0 && a < 2 && !cutI) Use(MeshList(v, a + 1, false), box);   // mostly hidden: a coarser one
                }
                if (cast && (see & 2) != 0) Use(MeshList(v, apart && d + k * LodEdgeEpsilon >= _settings.barkShadowNear ? Mathf.Min(a + _settings.barkShadowCoarser, cutI ? 1 : 2) : a, true), box);
            }
        }
        int barkCap = Mathf.Max(1, _settings.barkListCapacity);
        for (int list = 0; list < _meshLists; list++)
        {
            if (!_listUsed[list]) continue;
            int v = list / (BarkLods * 2), lod = (list / 2) % BarkLods;
            bool shadowOnly = (list & 1) != 0;
            bool cutList = v >= _variants.Count;
            Mesh mesh = BarkMesh(v % _variants.Count, lod);
            if (mesh == null) continue;
            rp.material = cutList ? CutBarkMaterial() : _barkMat;
            var mpb = _mpbBark[list] ??= new MaterialPropertyBlock();
            SetCommon(mpb, eye);
            ShrubLook.SetTree(mpb, _species);   // tree dry wood (nothing unless the species uses it; hue per instance hash)
            mpb.SetInteger(kShListOffset, _offBark + list * barkCap);
            mpb.SetInteger(kBarkLodIndex, lod);   // the cut variant's ring spans (fix round 3)
            rp.matProps = mpb;
            rp.worldBounds = _listBox[list];
            rp.shadowCastingMode = shadowOnly ? ShadowCastingMode.ShadowsOnly : cast && !apart ? ShadowCastingMode.On : ShadowCastingMode.Off;
            Count(4, rp); Graphics.RenderMeshIndirect(rp, mesh, _meshArgs, 1, list);
        }
    }

    // What is sent to Unity, by kind (F1): each is drawn once for every pass of the camera, or for every shadow cascade its box touches
    public static readonly string[] SentKinds = { "leaves", "cards", "blobs", "flowers and fruit", "bark", "tubes" };
    static readonly int[,] s_sent = new int[6, 2], s_sentLast = new int[6, 2];
    static int s_sentFrame = -1;
    static void Count(int kind, in RenderParams rp)
    {
        if (s_sentFrame != Time.frameCount) { Array.Copy(s_sent, s_sentLast, s_sent.Length); Array.Clear(s_sent, 0, s_sent.Length); s_sentFrame = Time.frameCount; }
        s_sent[kind, rp.shadowCastingMode == ShadowCastingMode.ShadowsOnly ? 1 : 0]++;
    }
    static void Send(int kind, in RenderParams rp, GraphicsBuffer indices, GraphicsBuffer args, int command)
    {
        Count(kind, rp);
        Graphics.RenderPrimitivesIndexedIndirect(rp, MeshTopology.Triangles, indices, args, 1, command);
    }
    // The whole last frame, all systems and cameras: seen, shadow
    public static Vector2Int SentLastFrame(int kind) => new Vector2Int(s_sentLast[kind, 0], s_sentLast[kind, 1]);

    // The cut bark material asset (fix round 3: Materials/TreeBarkInstancedCut.mat, _SHRUB_DRYWOOD + _SHRUB_INSTANCED +
    // _SHRUB_CUT). Its only job is to keep the cut variant in a player build (shader_feature_local: a build keeps the
    // keyword sets of the materials it includes, so the scene or asset that makes this system must reference it, as
    // GpuFloraLab.treeBarkCutMaterial does). Set before the first cut draws; its properties are not used (the copy takes
    // the bark material's). Null: the copy is made from the bark material (fine in the Editor, stripped in a build).
    public Material CutBarkTemplate { get; set; }

    // The cut bark material (fix round 2): _barkMat's properties + _SHRUB_CUT, refreshed whenever it is drawn (only frames
    // with a cut instance in view). Created on first use, from CutBarkTemplate when set.
    Material CutBarkMaterial()
    {
        if (_barkCutMat == null) _barkCutMat = new Material(CutBarkTemplate != null ? CutBarkTemplate : _barkMat) { name = _barkMat.name + " (cut)", hideFlags = HideFlags.DontSave };
        _barkCutMat.CopyPropertiesFromMaterial(_barkMat);
        if (!_barkCutMat.IsKeywordEnabled("_SHRUB_CUT")) _barkCutMat.EnableKeyword("_SHRUB_CUT");
        return _barkCutMat;
    }

    // Tube bins 0-2 (camera lists; they do not cast: the swept shadow list does) and the tube shadow list, one indirect
    // draw each over every instance (args commands 0-3). The species' bark build constants go to the tube shader here
    // (one species per system), so the rings are rebuilt with the same lumps, collar and flare as the mesh.
    void DrawTubes(RenderParams rp, Vector3 eye, bool cast)
    {
        int tubeCap = Mathf.Max(0, _settings.tubeListCapacity);
        var b = _species != null && _species.build != null ? _species.build : new ShrubBuildSettings();
        var bark0 = new Vector4(b.lumpAmplitude, b.lumpLength, b.ovality, b.collar);
        var bark1 = new Vector4(b.collarLength, b.rootFlare, b.minRadius, 0f);
        rp.material = _tubeMat;
        int shadowBin = Mathf.Clamp(_settings.tubeShadowBin, 1, 2);
        for (int k = 0; k < 4; k++)
        {
            bool shadow = k == DrawTubeShadow;
            if (shadow ? !cast : !_camAny) continue;
            rp.worldBounds = shadow ? _castBox : _camBox;
            int bin = shadow ? shadowBin : k;
            var mpb = _mpbTube[k] ??= new MaterialPropertyBlock();
            SetCommon(mpb, eye);
            ShrubLook.SetTree(mpb, _species);   // dead strand segments in the deadwood tints (nothing unless the species uses dry wood)
            mpb.SetBuffer(kShTubes, _tubes);
            mpb.SetInteger(kShTubeBin, bin);
            mpb.SetVector(kShTubeBark0, bark0);
            mpb.SetVector(kShTubeBark1, bark1);
            mpb.SetInteger(kShListOffset, _offTube + k * tubeCap);
            rp.matProps = mpb;
            rp.shadowCastingMode = shadow ? ShadowCastingMode.ShadowsOnly : ShadowCastingMode.Off;
            Send(5, rp, _tubeIdx[bin], _args, DrawTube0 + k);
        }
    }

    // ---- stats (async readback of the stats camera's copy, twice a second) ------------------------------------------
    void PumpStats()
    {
        if (!collectStats || _statsCounters == null || _statsMesh == null || _statsPending || Time.unscaledTime < _nextStats) return;
        _nextStats = Time.unscaledTime + 0.5f;
        if (_idle) { _stats = new ShrubSystemStats { valid = true, instances = _aliveCount, windSlotsActive = WindSlotsActive, segmentsStepped = SegmentsStepped }; return; }
        _statsPending = true;
        int gen = _statsGen;
        bool withParts = _statsPartCounters != null && PartsActive && _statsHadParts;
        bool withCards = _statsCardCounters != null && CardsActive && _statsHadCards;
        int pending = 2 + (withParts ? 1 : 0) + (withCards ? 1 : 0);
        if (!withParts) _statsP = null;
        if (!withCards) _statsK = null;
        void Done()
        {
            if (--pending > 0 || gen != _statsGen) return;
            _statsPending = false;
            if (_statsC != null && _statsM != null) FillStats(_statsC, _statsM);
        }
        if (withParts)
            AsyncGPUReadback.Request(_statsPartCounters, req =>
            {
                if (gen != _statsGen) return;
                _statsP = !req.hasError ? req.GetData<uint>().ToArray() : null;
                Done();
            });
        if (withCards)
            AsyncGPUReadback.Request(_statsCardCounters, req =>
            {
                if (gen != _statsGen) return;
                _statsK = !req.hasError ? req.GetData<uint>().ToArray() : null;
                Done();
            });
        AsyncGPUReadback.Request(_statsCounters, req =>
        {
            if (gen != _statsGen) return;
            _statsC = !req.hasError ? req.GetData<uint>().ToArray() : null;
            Done();
        });
        AsyncGPUReadback.Request(_statsMesh, req =>
        {
            if (gen != _statsGen) return;
            _statsM = !req.hasError ? req.GetData<uint>().ToArray() : null;
            Done();
        });
    }

    void FillStats(uint[] c, uint[] m)
    {
        if (c.Length < CounterWords) return;
        int leafCap = Mathf.Max(1, _settings.leafListCapacity), tubeCap = Mathf.Max(0, _settings.tubeListCapacity);
        int barkCap = Mathf.Max(1, _settings.barkListCapacity);
        int Cnt(int draw) => (int)c[draw * DrawWords + 1];
        var s = new ShrubSystemStats
        {
            valid = true,
            instances = _aliveCount, windSlotsActive = WindSlotsActive, segmentsStepped = SegmentsStepped,
            instancesVisible = (int)c[CInstVisible], instancesOccluded = (int)c[CInstOccluded],
            instancesFrustum = (int)c[CInstFrustum], instancesShadowOnly = (int)c[CInstShadow],
            leavesNear = Cnt(DrawLeafNear), leavesFar = Cnt(DrawLeafFar), leavesShadow = Cnt(DrawLeafShadow),
            leavesFrustum = (int)c[CLeafFrustum], leavesOccluded = (int)c[CLeafOccluded],
            tubesBin0 = Cnt(DrawTube0), tubesBin1 = Cnt(DrawTube0 + 1), tubesBin2 = Cnt(DrawTube0 + 2), tubesShadow = Cnt(DrawTubeShadow),
            tubesFrustum = (int)c[CTubeFrustum], tubesOccluded = (int)c[CTubeOccluded],
        };
        s.leafPrep = _statsHadPrep;
        if (_statsHadPrep)
        {
            s.leavesMid = Cnt(DrawLeafMid);
            s.drawnRecords = (int)c[CDrawn]; s.padsCulled = (int)c[CPadCulled];
            s.drawnPool = _drawnLeafCap + _drawnCardCap;
        }
        s.leafListFull = Mathf.Max(Mathf.Max(s.leavesNear, s.leavesMid), Mathf.Max(s.leavesFar, s.leavesShadow)) / (float)leafCap;
        // the casters' vertices: quads when cheap (records), else the far strip's 10 (or the quad with the LOD on)
        int shadowV = _statsQuadShadow ? ShrubLeafLod.QuadVertices : ShrubLeafLod.OldFarVertices;   // the reported cull's toggles
        if (_statsP != null && _statsP.Length >= CounterWords)
        {
            uint[] q = _statsP;
            s.partsNear = (int)q[DrawLeafNear * DrawWords + 1]; s.partsFar = (int)q[DrawLeafFar * DrawWords + 1];
            s.partsShadow = (int)q[DrawLeafShadow * DrawWords + 1];
            s.partsFrustum = (int)q[CLeafFrustum]; s.partsOccluded = (int)q[CLeafOccluded];
            s.partListFull = Mathf.Max(s.partsNear, Mathf.Max(s.partsFar, s.partsShadow)) / (float)Mathf.Max(1, _settings.partListCapacity);
        }
        if (_statsK != null && _statsK.Length >= CounterWords)
        {
            uint[] q = _statsK;
            s.cardsNear = (int)q[DrawLeafNear * DrawWords + 1]; s.cardsFar = (int)q[DrawLeafFar * DrawWords + 1];
            s.cardsShadow = (int)q[DrawLeafShadow * DrawWords + 1];
            if (_statsHadPrep) { s.cardsMid = (int)q[DrawLeafMid * DrawWords + 1]; s.drawnRecords += (int)q[CDrawn]; s.padsCulled += (int)q[CPadCulled]; }
            s.cardListFull = Mathf.Max(Mathf.Max(s.cardsNear, s.cardsMid), Mathf.Max(s.cardsFar, s.cardsShadow)) / (float)Mathf.Max(1, _settings.cardListCapacity);
        }
        s.leafShadowVerts = (s.leavesShadow + s.cardsShadow) * shadowV;
        if (s.drawnRecords > s.drawnPool && s.drawnPool > 0 && !_poolWarned)
        {
            _poolWarned = true;   // once per pool (the HUD keeps showing FULL)
            Debug.LogWarning($"ShrubSystem {(_species != null ? _species.name : "?")}: {s.drawnRecords} drawn-leaf records wanted, the pool holds {s.drawnPool} (drawnPoolScale {_settings.drawnPoolScale}); the rest are not drawn");
        }
        s.tubeListFull = tubeCap > 0 ? Mathf.Max(Mathf.Max(s.tubesBin0, s.tubesBin1), Mathf.Max(s.tubesBin2, s.tubesShadow)) / (float)tubeCap : 0f;
        int maxList = 0;
        if (_meshVerts != null)
            for (int list = 0; list < _meshLists && list * DrawWords + 1 < m.Length; list++)
            {
                int n = (int)m[list * DrawWords + 1];
                maxList = Mathf.Max(maxList, n);
                if ((list & 1) == 0)
                {
                    if (drawBark && _listUsedStats != null && _listUsedStats[list]) s.barkVertsSubmitted += n * _meshVerts[list];
                    s.barkInstancesDrawn += n;
                }
                else s.barkShadowOnlyDrawn += n;
            }
        s.barkListFull = maxList / (float)barkCap;
        if (barkMode == BarkMode.Tubes && TubesActive)
        {
            // tube vertices per pass: each camera bin's strands x its template (unused template rings included: the
            // vertex shader runs them, as NaN)
            s.barkVertsSubmitted = drawBark ? s.tubesBin0 * ShrubTubeCpu.VerticesPerInstance(0) + s.tubesBin1 * ShrubTubeCpu.VerticesPerInstance(1)
                                              + s.tubesBin2 * ShrubTubeCpu.VerticesPerInstance(2) : 0;
        }
        _stats = s;
    }

    // ---- teardown ----------------------------------------------------------------------------------------------------
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RenderPipelineManager.beginCameraRendering -= OnBeginCamera;
        _statsGen++;
        void M(ref Material m) { if (m != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(m); else UnityEngine.Object.DestroyImmediate(m); m = null; } }
        M(ref _blobMat); M(ref _blobShadowMat);
        void R(ref GraphicsBuffer b) { b?.Release(); b = null; }
        if (_barkCutMat != null) { if (Application.isPlaying) UnityEngine.Object.Destroy(_barkCutMat); else UnityEngine.Object.DestroyImmediate(_barkCutMat); _barkCutMat = null; }
        R(ref _variantBuf); R(ref _segments); R(ref _depthStart); R(ref _segVolume); R(ref _volumes); R(ref _leaves); R(ref _lobes);
        R(ref _segState); R(ref _segFrames); R(ref _volState); R(ref _instanceBuf); R(ref _windSlots); R(ref _listed); R(ref _groundBuf); R(ref _snowBuf); R(ref _snowPoseBuf);
        R(ref _partList); R(ref _leafIndices); R(ref _tubes); R(ref _counters);
        for (int b = 0; b < _tubeIdx.Length; b++) R(ref _tubeIdx[b]);
        R(ref _args); R(ref _dispatch); R(ref _dispatchArgs);
        R(ref _meshCounters); R(ref _meshArgs); R(ref _meshInit); R(ref _statsCounters); R(ref _statsMesh);
        R(ref _parts); R(ref _partVariantBuf); R(ref _berryList); R(ref _partCounters); R(ref _partArgs); R(ref _partDispatch);
        R(ref _partIndices); R(ref _statsPartCounters);
        R(ref _cores); R(ref _coreBind); R(ref _coreShape); R(ref _coreVariantBuf); R(ref _coreList); R(ref _coreCounters); R(ref _coreArgs); R(ref _coreIndices);
        R(ref _cards); R(ref _cardVariantBuf); R(ref _cardList); R(ref _cardCounters); R(ref _cardArgs); R(ref _statsCardCounters);
        R(ref _cells); R(ref _drawn); R(ref _padFlags); R(ref _padBoundsLeaf); R(ref _padBoundsCard); R(ref _cuts); R(ref _slotBox); R(ref _segNext); R(ref _segRings);
        _windCmd?.Release(); _windCmd = null; _snowCmd?.Release(); _snowCmd = null;
        _cullCmd?.Release(); _cullCmd = null;
        foreach (var d in _variants)
        {
            DestroyMesh(d.Bark);
            if (d.BarkLods != null) foreach (var m in d.BarkLods) DestroyMesh(m);
        }
        _variants.Clear();
    }

    static void DestroyMesh(Mesh m)
    {
        if (m == null) return;
        if (Application.isPlaying) UnityEngine.Object.Destroy(m); else UnityEngine.Object.DestroyImmediate(m);
    }
}
