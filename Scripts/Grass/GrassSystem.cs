using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

// GPU-resident grass. Owns the blade pool, the compute pipeline
// (GrassScatter.compute) and the indirect draws (Grass.shader); knows nothing
// about chunks or biomes beyond "here is a mesh, here are the per-channel
// densities". TerrainGrass feeds it the clipmap, GrassLab feeds it a test
// field.
//
// Data flow, per chunk mesh (once, on build):
//   mesh vertex/index buffers --CSScatter--> _blades[slot range], _slotCounts[slot]
// per frame:
//   CPU: frustum + distance test on ~100 slot bounds -> _visibleSlots
//   GPU: CSSlotCull drops MAIN from slots wholly behind last frame's Hi-Z pyramid (GrassHiZFeature, per camera) and
//        compacts the list -> _culledSlots + CSCull's DispatchIndirect args (_slotCull -> _slotCullArgs)
//        CSCull over the kept slots' blades -> _visibleBlades (2 LOD regions) + instance counts in _args; with
//        bladeOcclusion, blades behind the pyramid are skipped before LOD binning too
//   2 x RenderPrimitivesIndexedIndirect, one per LOD: 7 segments / 15 vertices (morphing toward the low shape over
//   morphRange) and 3 segments / 7 vertices (also the short blades near the camera, two instances each)
//
// Nothing per blade ever crosses the bus; the CPU work per frame is a few
// hundred AABB tests, one small SetData and two draw calls.
public sealed class GrassSystem : System.IDisposable
{
    // Must match GrassCommon.hlsl's Blade (32 bytes; the field packing is
    // documented there). Public so the tests can check its size.
    [StructLayout(LayoutKind.Sequential)]
    public struct Blade
    {
        public Vector3 pos;      // world root
        public uint upOct;       // oct up, 2 x 16 bit
        public uint facingTilt;  // facing 9 bit | tilt azimuth 7 | tilt (sin) 8 | bend 8
        public uint sizeCurve;   // height half | width 8 (x bladeWidth * 2 / 255) | side curve 8 signed
        public uint seed;        // hash 16 | grass type 8 (GrassSettings.types index) | AO 8
        public uint colors;      // RGB565 base | RGB565 tip, sRGB
    }
    public const int BladeStride = 32;

    [StructLayout(LayoutKind.Sequential)]
    struct SlotRef { public uint slot, bladeBase, flags, pad1; }   // flags: SlotMain | SlotShadow (= GRASS_SLOT_*)
    const uint SlotMain = 1u, SlotShadow = 2u;

    // The GPU sampler around the per-frame cull (CSClearArgs, CSCull, CSFinalizeArgs, the args copy): GrassLabPerf reads
    // its Recorder (shrub GPU system plan, Task 1). Every layer records into the same sampler (one total per frame).
    public const string CullSamplerName = "Grass.Cull";
    static CustomSampler s_cullSampler;
    static CustomSampler CullSampler => s_cullSampler ??= CustomSampler.Create(CullSamplerName, true);

    // GoT LOD (grass-ghost Task 6): 0 = high (7 segments, 15 vertices, morphs; GrassSettings.highLodSegments per layer,
    // Task 4), 1 = low (3 segments, 7 vertices).
    // The old 1-triangle LOD is gone (as in GoT; a triangle cannot morph from the 3-segment blade without popping).
    // Offline estimate (Task 6 report): the far ring now dominates the vertex count, ~2x the old scheme in total; if
    // the GPU timing says so, a 1-triangle bin past ~40 m is the first thing to bring back. = GRASS_LOD_COUNT.
    // Meadow pass Task 6: a third bin, 2 = far, filled only by a meadowLod layer (straws, stands, flowers, weeds: full /
    // low / far strips, each its own index range and args); grass and thatch never bin into it and skip its draw.
    public const int LodCount = 3, FarLevel = 2;
    public const int HighSegments = 7, LowSegments = 3;
    // Segments per LOD bin of this instance: the high strip has GrassSettings.highLodSegments (7 for grass; a straw layer
    // more, Task 4), the low one LowSegments (a meadowLod layer: its low strip), the far one a meadowLod layer's far strip
    // (grass: LowSegments, never drawn).
    readonly int[] _lodSegments;
    readonly bool _meadow;
    readonly int _shadowLevel, _shadowRegion;
    // FlowerLodUniforms' cache (fix round 1): computed once per settings.version, for meadowLod layers only
    int _flLodVersion = int.MinValue;
    // Meadow LOD (meadow pass Task 6, GrassSettings.meadowLod): a low or far strip = the stem (its own segment count) +
    // pieces (straw pendants / flower and weed head lobes) of rows rows each (5 the full shape, 3 collapsed to the full
    // piece's rows 0, 2, 4). = Grass.shader _GrassStripLod.
    public struct LodStrip
    {
        public int stem, pieces, rows;
        public int Segments => pieces > 0 ? stem + pieces * rows : stem;
    }
    // Head lobes a flower / weed low or far strip can keep (FlowerLodMap packs 4 x 5 bits into a float).
    public const int MaxLodLobes = 4;
    static LodStrip Strip(int stem, int pieces, int rows) => new LodStrip
    {
        stem = Mathf.Clamp(stem, 2, StrawStemSegments), pieces = Mathf.Clamp(pieces, 0, StrawMaxPieces), rows = rows >= 4 ? StrawPieceSegments : 3,
    };
    // A flower / weed layer (a _GRASS_FLOWER material) keeps at most MaxLodLobes head lobes per level (fix round 1).
    static bool FlowerVariant(GrassSettings s) => s.material != null && s.material.IsKeywordEnabled("_GRASS_FLOWER");
    public static LodStrip LowStrip(GrassSettings s) =>
        Strip(s.lowLodStemSegments, FlowerVariant(s) ? Mathf.Min(s.lowLodPieces, MaxLodLobes) : s.lowLodPieces, s.lowLodPieceRows);
    public static LodStrip FarStrip(GrassSettings s) =>
        Strip(s.farLodStemSegments, FlowerVariant(s) ? Mathf.Min(s.farLodPieces, MaxLodLobes) : s.farLodPieces, s.farLodPieceRows);
    public static int LowSegmentsOf(GrassSettings s) => s.meadowLod ? Mathf.Min(LowStrip(s).Segments, MaxHighSegments) : LowSegments;
    public static int FarSegmentsOf(GrassSettings s) => s.meadowLod ? Mathf.Min(FarStrip(s).Segments, MaxHighSegments) : LowSegments;
    // The level the shadow bin draws: grass the 3-segment low strip (shadowFullStrip: the high one); a meadowLod layer its
    // low strip (shadowFullStrip: collapsed heads still cast) or its far one (the plain straws' 4-segment stem with a 2-row head).
    public static int ShadowLevelOf(GrassSettings s) => s.meadowLod ? (s.shadowFullStrip ? 1 : FarLevel) : (s.shadowFullStrip ? 0 : 1);
    // Vertices of level l's strip (2 x segments + 1).
    public static int LevelVertices(GrassSettings s, int l) =>
        2 * (l == 0 ? HighSegmentsOf(s) : l == 1 ? LowSegmentsOf(s) : FarSegmentsOf(s)) + 1;
    public static int HighSegmentsOf(GrassSettings s) => Mathf.Clamp(s.highLodSegments, LowSegments, MaxHighSegments);
    // The longest high strip (131 vertices) and the flower layer's (Task 6): 5 stem segments + 12 head lobes x 5
    // (= Grass.shader GRASS_FLOWER_SEGS; a shorter strip draws the stems only).
    public const int MaxHighSegments = 65, FlowerSegments = 65;
    // A straw strip with room for n pendant pieces (meadow pass Task 2, Grass.shader GrassStrawRowOf): the 12-segment stem
    // (its top row zero-width) + 5 segments per piece. Below 12 + 5 the strip is all stem, as before.
    public const int StrawStemSegments = 12, StrawPieceSegments = 5, StrawMaxPieces = 10;
    public static int StrawPendantSegments(int pieces) => StrawStemSegments + StrawPieceSegments * Mathf.Clamp(pieces, 0, StrawMaxPieces);
    public static int StrawPiecesOf(int segs) =>
        segs >= StrawStemSegments + StrawPieceSegments ? Mathf.Min((segs - StrawStemSegments) / StrawPieceSegments, StrawMaxPieces) : 0;
    // GrassSettings.shadowFullStrip: the shadow bin draws the high strip (a flower layer's heads), not the 3-segment one.
    readonly bool _shadowFull;
    // Shadow casters (look pass 1 Task 7): a third bin after the LOD bins (= GRASS_SHADOW_BIN), 3 segments, drawn
    // ShadowsOnly; the LOD draws cast nothing. = GRASS_BIN_COUNT.
    public const int ShadowBin = LodCount, BinCount = LodCount + 1;
    // _counters / _args: BinCount x IndirectDrawIndexedArgs (5 uints) + the occluded-blade count (= GRASS_OCCLUDED_INDEX).
    public const int OccludedIndex = BinCount * 5;
    const int kCounterWords = BinCount * 5 + 1;
    // Shrub GPU system plan, Task 4: _slotCull / _slotCullArgs (= GRASS_SLOTCULL_*): [0..2] CSCull's DispatchIndirect
    // groups, [3] kept slots, [4] slots that lost MAIN to Hi-Z, [5] slots dropped, [6] kept slots with MAIN, [7] 0.
    public const int SlotCullWords = 8, SlotCullKept = 3, SlotCullHiZ = 4, SlotCullDropped = 5, SlotCullMain = 6;

    // Which biomes grow grass, how densely, and in what colours. Slot i is
    // BiomeWorld.biomes[i]; the compute shader weights the slots with the
    // biome selection at each triangle (BiomeSelect.hlsl via the shader
    // globals MCChunkManager publishes -- see BIOME_SHADING.md).
    public struct BiomeParams
    {
        public const int MaxBiomes = 8; // = BiomeDensityField.MaxBiomes = MC_MAX_BIOMES

        public Vector4[] table;      // x blades per m^2, y local height where grass stops (radius added), z fade metres
        // sRGB, as authored in the Inspector, and deliberately NOT converted:
        // the scatter packs them into RGB565 in the blade record, where linear
        // dark greens would crush to zero, and Grass.shader decodes them once
        // after unpacking (MC_SrgbToLinear). Do not pass Color.linear here.
        public Vector4[] baseColors;
        public Vector4[] tipColors;
        // False: no biome world (GrassLab, plain heightfields). Slot 0 applies
        // everywhere and the biome globals are never read.
        public bool useBiomeSelect;

        public static BiomeParams Empty()
        {
            var p = new BiomeParams { table = new Vector4[MaxBiomes], baseColors = new Vector4[MaxBiomes], tipColors = new Vector4[MaxBiomes] };
            for (int i = 0; i < MaxBiomes; i++) p.table[i] = new Vector4(0f, 1e9f, 1f, 0f);
            return p;
        }

        public static BiomeParams Uniform(float density, Color baseColor, Color tipColor)
        {
            var p = Empty();
            p.table[0] = new Vector4(density, 1e9f, 1f, 0f);
            p.baseColors[0] = baseColor;
            p.tipColors[0] = tipColor;
            return p;
        }

        public void Set(int slot, float density, float heightLine, float heightBlend, Color baseColor, Color tipColor)
        {
            table[slot] = new Vector4(Mathf.Max(0f, density), heightLine, Mathf.Max(0.01f, heightBlend), 0f);
            baseColors[slot] = baseColor;
            tipColors[slot] = tipColor;
        }
    }

    // One chunk's share of the pool.
    public sealed class Slot
    {
        public int index;
        public int bladeBase;
        public Bounds bounds;      // world-space bounds of the source mesh
        public bool visible = true;
        public int version = -1;   // MarchingChunk.MeshVersion this was scattered from
        public int level;
        public int lastSeen;       // owner's frame stamp
    }

    readonly GrassSettings _settings;
    readonly ComputeShader _cs;
    readonly Material _material;
    readonly int _capacity, _maxSlots, _lodCapacity;

    GraphicsBuffer _blades, _bladeSnow, _slotCounts, _slotExpected, _visibleSlots, _visibleBlades, _counters, _args, _indices;
    // Task 4: the per-slot Hi-Z test's inputs (2 float4 per listed slot: centre, extents + pad), its compacted slot list,
    // its counters (Structured | CopySource) and their IndirectArguments copy (same size; never bound with SetBuffer).
    GraphicsBuffer _slotBounds, _culledSlots, _slotCull, _slotCullArgs;
    readonly Vector4[] _slotBoundsData;
    CommandBuffer _cullCmd;   // Render's cull, reused every frame (inside the Grass.Cull sampler)
    readonly int _kClearSlot, _kMeasure, _kScatter, _kClearArgs, _kCull, _kFinalize, _kSlotCull, _kSlotFinalize;

    readonly Slot[] _slots;
    readonly Stack<int> _free = new();
    readonly SlotRef[] _slotRefs;
    readonly MaterialPropertyBlock[] _mpb = new MaterialPropertyBlock[BinCount];
    readonly Plane[] _planes = new Plane[6];
    readonly Vector4[] _planeVec = new Vector4[6];
    bool _strideWarned, _rawWarned;

    // Stats (visible counts arrive a few frames late via async readback).
    public readonly int[] VisibleCounts = new int[LodCount];
    // Blades in the shadow-caster list (twins count twice), same readback.
    public int ShadowCasterCount { get; private set; }
    public int ActiveSlots => _maxSlots - _free.Count;
    public int DispatchedSlots { get; private set; }
    // The CPU upper bound: every slot of the CPU list x capacity (what CSCull would run without the slot test).
    public int CulledThreads { get; private set; }
    // Task 4 (async readback of _slotCull, a few frames late): slots CSSlotCull took MAIN from, and the threads the
    // indirect CSCull actually ran (kept slots x capacity).
    public int SlotsOccluded { get; private set; }
    public int CulledThreadsGpu { get; private set; }
    // Task 4: null = GrassSettings.bladeOcclusion; GrassLab's F4 sweep sets it ("blade occlusion on / off"). Never writes the asset.
    public bool? bladeOcclusionOverride;
    bool _slotCullRan;   // the last Render ran CSSlotCull (a pyramid was bound), else CSCull went direct
    // True when the last Render ran the per-blade Hi-Z test (a pyramid bound and bladeOcclusion on).
    public bool BladeOcclusionActive { get; private set; }
    public bool BladeOcclusionSetting => bladeOcclusionOverride ?? _settings.bladeOcclusion;
    public long PoolBytes => (long)_maxSlots * _capacity * BladeStride;
    // Blades that passed thinning and the frustum but were behind last frame's Hi-Z (async readback, a few frames late).
    public int OccludedCount { get; private set; }
    public static int LastDrawnFrame { get; private set; } = -10;   // Time.frameCount when any grass was last drawn (GrassSoftFeature sleeps without)
    // True when the last Render tested against a Hi-Z pyramid (settings and occlusionEnabled on, and the camera has one).
    public bool HiZActive { get; private set; }
    // Per-instance switch on top of GrassSettings.occlusionCulling (GrassLab's H key; never writes the asset).
    public bool occlusionEnabled = true;
    // The one camera this system's draws go to (shrub GPU system plan, Task 2: GrassLab's 6 key turns "extra cameras" off
    // by setting it to the Game camera). Null: every camera draws the list (the Scene view and reflections included).
    public Camera drawCamera;
    // Grass ground pass Task 2 (the thatch layer): the layer whose bald spots this one fills (GrassSettings.baldDensityBoost
    // > 0). Its clump field and type map go to this system's scatter as _GrassMain*. Null, or boost 0: no bald boost.
    public GrassSettings coverageSource;
    int _readbackCooldown;

    static readonly int
        kVerts = Shader.PropertyToID("_Verts"), kIndices = Shader.PropertyToID("_Indices"),
        kBlades = Shader.PropertyToID("_Blades"), kBladeSnow = Shader.PropertyToID("_BladeSnow"), kSlotCounts = Shader.PropertyToID("_SlotCounts"), kSlotExpected = Shader.PropertyToID("_SlotExpected"),
        kTriCount = Shader.PropertyToID("_TriCount"), kIndexBase = Shader.PropertyToID("_IndexBase"), kSlotIndex = Shader.PropertyToID("_SlotIndex"),
        kSlotBase = Shader.PropertyToID("_SlotBase"), kSlotCapacity = Shader.PropertyToID("_SlotCapacity"),
        kLocalToWorld = Shader.PropertyToID("_LocalToWorld"), kPlanetCenter = Shader.PropertyToID("_PlanetCenter"),
        kGrassBiome = Shader.PropertyToID("_GrassBiome"), kGrassBase = Shader.PropertyToID("_GrassBase"),
        kGrassTip = Shader.PropertyToID("_GrassTip"), kGrassUseBiomes = Shader.PropertyToID("_GrassUseBiomes"),
        kSlopeCosStart = Shader.PropertyToID("_SlopeCosStart"),
        kSlopeCosEnd = Shader.PropertyToID("_SlopeCosEnd"), kDensityScale = Shader.PropertyToID("_DensityScale"),
        kUpBlend = Shader.PropertyToID("_UpBlend"), kSeedSalt = Shader.PropertyToID("_SeedSalt"),
        kVisibleSlots = Shader.PropertyToID("_VisibleSlots"), kVisibleSlotCount = Shader.PropertyToID("_VisibleSlotCount"),
        kVisibleSlotBounds = Shader.PropertyToID("_VisibleSlotBounds"), kCulledSlots = Shader.PropertyToID("_CulledSlots"),
        kSlotCull = Shader.PropertyToID("_SlotCull"), kCullSlotCount = Shader.PropertyToID("_CullSlotCount"),
        kGrassHeadReach = Shader.PropertyToID("_GrassHeadReach"),
        kVisibleBlades = Shader.PropertyToID("_VisibleBlades"), kCounters = Shader.PropertyToID("_Counters"),
        kLodCapacity = Shader.PropertyToID("_LodCapacity"), kFrustumPlanes = Shader.PropertyToID("_FrustumPlanes"),
        kCamPos = Shader.PropertyToID("_CamPos"), kThinStart = Shader.PropertyToID("_ThinStart"),
        kFadeEnd = Shader.PropertyToID("_FadeEnd"), kHighLodDist = Shader.PropertyToID("_HighLodDist"),
        kShortBladeHeight = Shader.PropertyToID("_ShortBladeHeight"), kBoundsRadius = Shader.PropertyToID("_BoundsRadius"),
        kGrassLod = Shader.PropertyToID("_GrassLod"), kTipBias = Shader.PropertyToID("_TipBias"), kGrassEye = Shader.PropertyToID("_GrassEye"),
        kLodOffset = Shader.PropertyToID("_LodOffset"), kSegments = Shader.PropertyToID("_Segments"),
        kBladeSize = Shader.PropertyToID("_BladeSize"), kGrassTiltParams = Shader.PropertyToID("_GrassTiltParams"),
        kGrassClumpParams2 = Shader.PropertyToID("_GrassClumpParams2"),
        kFadeParams = Shader.PropertyToID("_FadeParams"), kPixelFloor = Shader.PropertyToID("_PixelFloor"),
        kGrassBladeParams = Shader.PropertyToID("_GrassBladeParams"), kGrassClumpParams = Shader.PropertyToID("_GrassClumpParams"),
        kGrassMapParams = Shader.PropertyToID("_GrassMapParams"), kGrassMap = Shader.PropertyToID("_GrassMap"),
        kGrassTypeParams = Shader.PropertyToID("_GrassTypeParams"), kGrassTypeParams2 = Shader.PropertyToID("_GrassTypeParams2"),
        kGrassTypeMapParams = Shader.PropertyToID("_GrassTypeMapParams"), kGrassTypeMap = Shader.PropertyToID("_GrassTypeMap"),
        kGrassHiZ = Shader.PropertyToID("_GrassHiZ"), kGrassHiZViewProj = Shader.PropertyToID("_GrassHiZViewProj"),
        kGrassHiZSize = Shader.PropertyToID("_GrassHiZSize"), kGrassHiZMips = Shader.PropertyToID("_GrassHiZMips"),
        kGrassHiZParams = Shader.PropertyToID("_GrassHiZParams"), kGrassHiZCamFwd = Shader.PropertyToID("_GrassHiZCamFwd"),
        kShadowParams = Shader.PropertyToID("_ShadowParams"), kShadowSweep = Shader.PropertyToID("_ShadowSweep"),
        kGrassShadow = Shader.PropertyToID("_GrassShadow"),
        kGrassLayer = Shader.PropertyToID("_GrassLayer"), kGrassLayerTint = Shader.PropertyToID("_GrassLayerTint"),
        kGrassLayerDry = Shader.PropertyToID("_GrassLayerDry"),
        kGrassLayerParams = Shader.PropertyToID("_GrassLayerParams"), kMaxPerTri = Shader.PropertyToID("_MaxPerTri"),
        kMainClumpParams = Shader.PropertyToID("_GrassMainClumpParams"), kMainClumpParams2 = Shader.PropertyToID("_GrassMainClumpParams2"),
        kMainTypeMapParams = Shader.PropertyToID("_GrassMainTypeMapParams"), kMainTypeCell = Shader.PropertyToID("_GrassMainTypeCell"),
        kMainTypeDensity = Shader.PropertyToID("_GrassMainTypeDensity"), kMainOffset = Shader.PropertyToID("_GrassMainOffset"),
        kMainTypeMap = Shader.PropertyToID("_GrassMainTypeMap"),
        kCluster = Shader.PropertyToID("_GrassCluster"), kCluster2 = Shader.PropertyToID("_GrassCluster2"),
        kCluster3 = Shader.PropertyToID("_GrassCluster3"), kClusterGreen = Shader.PropertyToID("_GrassClusterGreen"),
        kClusterBleach = Shader.PropertyToID("_GrassClusterBleach"), kKindColor = Shader.PropertyToID("_GrassKindColor"),
        kKindHeadColor = Shader.PropertyToID("_GrassKindHeadColor"),
        kGrassStraw = Shader.PropertyToID("_GrassStraw"), kGrassStrawNode = Shader.PropertyToID("_GrassStrawNode"),
        kKindShape = Shader.PropertyToID("_GrassKindShape"), kKindKink = Shader.PropertyToID("_GrassKindKink"),
        kKindHead = Shader.PropertyToID("_GrassKindHead"),
        kCluster4 = Shader.PropertyToID("_GrassCluster4"), kKindPetal2 = Shader.PropertyToID("_GrassKindPetal2"),
        kFlower = Shader.PropertyToID("_GrassFlower"), kFlower2 = Shader.PropertyToID("_GrassFlower2"), kFlower3 = Shader.PropertyToID("_GrassFlower3"),
        kFlowerKind = Shader.PropertyToID("_GrassFlowerKind"), kFlowerKind2 = Shader.PropertyToID("_GrassFlowerKind2"),
        kFlowerKind3 = Shader.PropertyToID("_GrassFlowerKind3"), kFlowerCentre = Shader.PropertyToID("_GrassFlowerCentre"),
        kFlowerAccent = Shader.PropertyToID("_GrassFlowerAccent"), kWeedKind = Shader.PropertyToID("_GrassWeedKind"), kWeed = Shader.PropertyToID("_GrassWeed"),
        kCluster5 = Shader.PropertyToID("_GrassCluster5"), kCluster6 = Shader.PropertyToID("_GrassCluster6"), kGrassStraw2 = Shader.PropertyToID("_GrassStraw2"),
        kKindPendant = Shader.PropertyToID("_GrassKindPendant"), kKindPendant2 = Shader.PropertyToID("_GrassKindPendant2"),
        kKindPendant3 = Shader.PropertyToID("_GrassKindPendant3"),
        kFarLodDist = Shader.PropertyToID("_FarLodDist"), kLodDither = Shader.PropertyToID("_LodDither"),
        kStripLod = Shader.PropertyToID("_GrassStripLod"), kStripLod2 = Shader.PropertyToID("_GrassStripLod2"),
        kFlowerLod = Shader.PropertyToID("_GrassFlowerLod"), kFlowerLodAlt = Shader.PropertyToID("_GrassFlowerLodAlt"),
        kStripLod3 = Shader.PropertyToID("_GrassStripLod3"), kShadowRegion = Shader.PropertyToID("_ShadowRegion");

    // 1x1 linear fallback (never sRGB-decoded): the neutral grass map (height scale 1.0, dryness 0.5).
    static Texture2D s_neutralGrassMap, s_neutralTypeMap;
    readonly Vector4[] _typeParams = new Vector4[GrassSettings.MaxTypes], _typeParams2 = new Vector4[GrassSettings.MaxTypes];
    readonly Vector4[] _mainTypeParams = new Vector4[GrassSettings.MaxTypes], _mainTypeParams2 = new Vector4[GrassSettings.MaxTypes];   // coverageSource's
    // Cluster layers (Task 4): per kind sRGB stem colour (a = head length) and head colour for CSScatter; per kind shape,
    // node and head uniforms for Grass.shader's _GRASS_STRAW variant.
    readonly Vector4[] _kindColor = new Vector4[GrassSettings.MaxTypes], _kindHeadColor = new Vector4[GrassSettings.MaxTypes];
    readonly Vector4[] _kindShape = new Vector4[GrassSettings.MaxTypes], _kindKink = new Vector4[GrassSettings.MaxTypes], _kindHead = new Vector4[GrassSettings.MaxTypes];
    // Flowers (Task 6): per kind second petal colour for CSScatter; per kind head uniforms for the _GRASS_FLOWER variant.
    readonly Vector4[] _kindPetal2 = new Vector4[GrassSettings.MaxTypes];
    // Straw pendants (meadow pass Task 2): per kind piece uniforms for the _GRASS_STRAW variant.
    readonly Vector4[] _kindPendant = new Vector4[GrassSettings.MaxTypes], _kindPendant2 = new Vector4[GrassSettings.MaxTypes],
        _kindPendant3 = new Vector4[GrassSettings.MaxTypes];
    readonly Vector4[] _flKind = new Vector4[GrassSettings.MaxTypes], _flKind2 = new Vector4[GrassSettings.MaxTypes], _flKind3 = new Vector4[GrassSettings.MaxTypes],
        _flCentre = new Vector4[GrassSettings.MaxTypes], _flAccent = new Vector4[GrassSettings.MaxTypes], _weedKind = new Vector4[GrassSettings.MaxTypes];
    // Meadow LOD (meadow pass Task 6): per kind the low / far lobe maps of a flower / weed layer (FlowerLodUniforms).
    readonly Vector4[] _flLod = new Vector4[GrassSettings.MaxTypes], _flLodAlt = new Vector4[GrassSettings.MaxTypes];

    static Texture2D Solid1x1(string name, Color c)
    {
        var t = new Texture2D(1, 1, TextureFormat.RGBA32, false, true)
        {
            name = name, hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear,
        };
        t.SetPixel(0, 0, c);
        t.Apply(false, true);
        return t;
    }

    public static Texture2D NeutralGrassMap => s_neutralGrassMap != null ? s_neutralGrassMap
        : (s_neutralGrassMap = Solid1x1("GrassMapNeutral", new Color(0.5f, 0.5f, 0f, 1f)));

    // 1x1 type map: all type 0 (meadow).
    public static Texture2D NeutralTypeMap => s_neutralTypeMap != null ? s_neutralTypeMap
        : (s_neutralTypeMap = Solid1x1("GrassTypeMapNeutral", new Color(1f, 0f, 0f, 0f)));

    // Task 4 fix round 1: metres a layer's parts reach past the plain blade the pads assume (0 for grass): a straw kind's
    // pendant pieces (pedicel + body, +15 %) and seed-head width, a flower kind's head (lobes reach ~3 head radii: the
    // clustered side heads on pedicels, umbels, +15 %, x flowerSizeScale), a weed kind's rosette leaves (+15 % per
    // plant and per leaf, x the 1.4 widen cap, x flowerSizeScale). Absolute, so short stems carrying big heads stay inside.
    public const float FlowerHeadReachRadii = 3.5f;
    public static float MaxHeadReach(GrassSettings s)
    {
        if (s == null || s.material == null) return 0f;
        bool flower = FlowerVariant(s), straw = s.material.IsKeywordEnabled("_GRASS_STRAW");
        if (!flower && !straw) return 0f;
        float r = 0f;
        // far heads are widened by sqrt(GrassFarWiden), and GrassFarWiden reaches max(maxPixelWiden, 4)
        float headWiden = Mathf.Sqrt(Mathf.Max(4f, s.maxPixelWiden));
        for (int i = 0; i < s.TypeCount; i++)
        {
            var t = s.TypeAt(i);
            if (straw)
            {
                if (t.pendantCount > 0) r = Mathf.Max(r, 1.15f * (t.pendantPedicel + t.pendantLength) + t.pendantWidth);
                if (t.headLength > 0f) r = Mathf.Max(r, 0.5f * t.headWidth * s.bladeWidth * t.widthScale * (1f + s.widthVariation) * headWiden);
            }
            if (flower)
            {
                float size = Mathf.Max(0.5f, s.flowerSizeScale);
                if (t.flowerHead >= FlowerHead.Plantain) r = Mathf.Max(r, 1.15f * 1.15f * 1.4f * t.weedLeafLength * size);
                // white clover (bramble + clover plan Task 2): the head ball (radius weedSpikeRadius) sits on the stalk's top,
                // its centre 0.75 radii past it: 1.75 radii, far-widened as the spikes
                if (t.flowerHead == FlowerHead.WhiteClover) r = Mathf.Max(r, 1.15f * 1.75f * t.weedSpikeRadius * size * headWiden);
                r = Mathf.Max(r, FlowerHeadReachRadii * 1.15f * t.flowerHeadRadius * size * headWiden);
            }
        }
        return r;
    }

    // The tallest blade the scatter can write: base x clump x grass map (1.4) x jitter x the tallest grass type.
    public static float MaxBladeHeight(GrassSettings s) =>
        s.bladeHeight * (1f + s.heightVariation) * (1f + s.clumpHeightVariation) * 1.4f * Mathf.Max(1f, s.MaxTypeHeightScale);

    // The pixel floor (Grass.shader + CSCull, AntiAliasing.hlsl): x = 2 tan(fov / 2) / pixel height (world size of a
    // pixel per metre of distance), y = min blade pixels, z = max widen, w = the mean blade width. Zero (off) for an
    // orthographic or missing camera, or minBladePixels 0.
    public static Vector4 PixelFloor(Camera cam, GrassSettings settings)
    {
        if (cam == null || settings == null || cam.orthographic || settings.minBladePixels <= 0f) return Vector4.zero;
        float pixelAngle = 2f * Mathf.Tan(0.5f * cam.fieldOfView * Mathf.Deg2Rad) / Mathf.Max(1, cam.pixelHeight);
        return new Vector4(pixelAngle, settings.minBladePixels, Mathf.Max(1f, settings.maxPixelWiden), settings.bladeWidth);
    }

    public GrassSystem(GrassSettings settings)
    {
        _settings = settings;
        _cs = settings.compute;
        _material = settings.material;
        _capacity = Mathf.Clamp(settings.slotCapacity, 64, 1 << 18);
        _maxSlots = Mathf.Clamp(settings.maxSlots, 1, 2048);
        _lodCapacity = Mathf.Clamp(settings.maxVisiblePerLod, 1024, 1 << 22);
        _lodSegments = new[] { HighSegmentsOf(settings), LowSegmentsOf(settings), FarSegmentsOf(settings) };
        _shadowFull = settings.shadowFullStrip;
        _meadow = settings.meadowLod;
        _shadowLevel = ShadowLevelOf(settings);
        // meadow pass Task 6 fix round 1: the shadow list's region; grass / thatch never fill the far bin, so they get no
        // far region (high, low, shadow)
        _shadowRegion = _meadow ? ShadowBin : FarLevel;

        _kClearSlot = _cs.FindKernel("CSClearSlot");
        _kMeasure = _cs.FindKernel("CSMeasure");
        _kScatter = _cs.FindKernel("CSScatter");
        _kClearArgs = _cs.FindKernel("CSClearArgs");
        _kCull = _cs.FindKernel("CSCull");
        _kFinalize = _cs.FindKernel("CSFinalizeArgs");
        _kSlotCull = _cs.FindKernel("CSSlotCull");
        _kSlotFinalize = _cs.FindKernel("CSSlotFinalize");

        _blades = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _maxSlots * _capacity, BladeStride);
        _bladeSnow = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _maxSlots * _capacity, 4);     // what snow does to each blade (Shaders/Snow/SnowGrass.hlsl)
        _slotCounts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _maxSlots, 4);
        _slotCounts.SetData(new uint[_maxSlots]);
        _slotExpected = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _maxSlots, 4);
        _slotExpected.SetData(new uint[_maxSlots]);
        _visibleSlots = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _maxSlots, 16);
        _slotBounds = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _maxSlots * 2, 16);
        _slotBoundsData = new Vector4[_maxSlots * 2];
        _culledSlots = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _maxSlots, 16);
        // D3D11 indirect rule: the kernels write _slotCull, Render copies it into _slotCullArgs (same size) for the
        // DispatchIndirect of CSCull.
        var slotCullInit = new uint[SlotCullWords];
        slotCullInit[1] = 1u; slotCullInit[2] = 1u;
        _slotCull = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, SlotCullWords, 4);
        _slotCull.SetData(slotCullInit);
        _slotCullArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, SlotCullWords, 4);
        _slotCullArgs.SetData(slotCullInit);
        _visibleBlades = new GraphicsBuffer(GraphicsBuffer.Target.Structured, (_shadowRegion + 1) * _lodCapacity, 4);
        // D3D11 refuses raw/structured compute views on an indirect-args
        // buffer, so the kernels write a plain structured mirror and Render
        // copies it across (84 bytes: 4 bins x 5 args + the occluded count) once the cull has run.
        // One extra word past the draw args holds the occluded count; both buffers keep the same size for CopyBuffer.
        _counters = new GraphicsBuffer(GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource, kCounterWords, 4);
        _args = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination, kCounterWords, 4);

        // One index buffer holding the strip pattern for every LOD; the args
        // point each draw at its own range.
        var idx = new List<ushort>();
        var args = new uint[kCounterWords];
        for (int l = 0; l < LodCount; l++)
        {
            int segs = _lodSegments[l];
            int start = idx.Count;
            for (int s = 0; s < segs - 1; s++)
            {
                ushort a = (ushort)(2 * s), b = (ushort)(2 * s + 1), c = (ushort)(2 * s + 2), d = (ushort)(2 * s + 3);
                idx.Add(a); idx.Add(b); idx.Add(c);
                idx.Add(b); idx.Add(d); idx.Add(c);
            }
            idx.Add((ushort)(2 * (segs - 1))); idx.Add((ushort)(2 * (segs - 1) + 1)); idx.Add((ushort)(2 * segs));
            args[l * 5 + 0] = (uint)(idx.Count - start); // indexCountPerInstance
            args[l * 5 + 1] = 0;                          // instanceCount (GPU-written)
            args[l * 5 + 2] = (uint)start;                // startIndex
            args[l * 5 + 3] = 0;                          // baseVertex
            args[l * 5 + 4] = 0;                          // startInstance
        }
        // The shadow bin draws the low LOD's strip (a shadowFullStrip layer: the high one; ShadowLevelOf).
        for (int w = 0; w < 5; w++) args[ShadowBin * 5 + w] = args[_shadowLevel * 5 + w];
        _indices = new GraphicsBuffer(GraphicsBuffer.Target.Index, idx.Count, 2);
        _indices.SetData(idx.ToArray());
        _args.SetData(args);
        _counters.SetData(args);

        _slots = new Slot[_maxSlots];
        _slotRefs = new SlotRef[_maxSlots];
        for (int i = _maxSlots - 1; i >= 0; i--)
        {
            _slots[i] = new Slot { index = i, bladeBase = i * _capacity };
            _free.Push(i);
        }
        for (int l = 0; l < BinCount; l++) _mpb[l] = new MaterialPropertyBlock();
    }

    // True while the settings' budget fields still match what this instance
    // allocated. A mismatch means the owner should Dispose and rebuild.
    public bool MatchesBudget(GrassSettings s) =>
        s != null && s.compute == _cs && s.material == _material &&
        Mathf.Clamp(s.slotCapacity, 64, 1 << 18) == _capacity &&
        Mathf.Clamp(s.maxSlots, 1, 2048) == _maxSlots &&
        Mathf.Clamp(s.maxVisiblePerLod, 1024, 1 << 22) == _lodCapacity &&
        HighSegmentsOf(s) == _lodSegments[0] && s.shadowFullStrip == _shadowFull &&
        s.meadowLod == _meadow && LowSegmentsOf(s) == _lodSegments[1] && FarSegmentsOf(s) == _lodSegments[2];

    public Slot Acquire()
    {
        if (_free.Count == 0) return null;
        var s = _slots[_free.Pop()];
        s.version = -1;
        s.visible = true;
        return s;
    }

    public void Release(Slot s)
    {
        if (s == null) return;
        s.version = -1;
        _free.Push(s.index);
    }

    // Scatter blades over `mesh` into `slot`. The mesh must use MarchingChunk's
    // vertex layout (pos, normal, color, 40 bytes) with Raw buffer targets and
    // a UInt32 index buffer -- which every chunk mesh does. Cheap enough to
    // call for every rebuild: one small dispatch, no readback.
    public void Scatter(Slot slot, Mesh mesh, Matrix4x4 localToWorld, int level, in BiomeParams biome, Vector4 planetCenter)
    {
        if (slot == null || mesh == null || mesh.subMeshCount == 0) return;
        int triCount = (int)(mesh.GetIndexCount(0) / 3);
        if (triCount == 0 || mesh.vertexCount == 0)
        {
            _cs.SetInt(kSlotIndex, slot.index);
            _cs.SetBuffer(_kClearSlot, kSlotCounts, _slotCounts);
            _cs.SetBuffer(_kClearSlot, kSlotExpected, _slotExpected);
            _cs.Dispatch(_kClearSlot, 1, 1, 1);
            return;
        }
        if (mesh.GetVertexBufferStride(0) != 40)
        {
            if (!_strideWarned) Debug.LogWarning($"[GrassSystem] '{mesh.name}' has a {mesh.GetVertexBufferStride(0)}-byte vertex; grass expects the 40-byte chunk layout. Skipping.");
            _strideWarned = true;
            return;
        }
        if ((mesh.vertexBufferTarget & GraphicsBuffer.Target.Raw) == 0 || (mesh.indexBufferTarget & GraphicsBuffer.Target.Raw) == 0)
        {
            if (!_rawWarned) Debug.LogWarning($"[GrassSystem] '{mesh.name}' buffers are not Raw-addressable (set vertexBufferTarget/indexBufferTarget |= Raw before filling). Skipping.");
            _rawWarned = true;
            return;
        }

        var vb = mesh.GetVertexBuffer(0);
        var ib = mesh.GetIndexBuffer();
        if (vb == null || ib == null) { vb?.Dispose(); ib?.Dispose(); return; }
        Scatter(slot, vb, ib, 0, (uint)(triCount * 3), localToWorld, level, biome, planetCenter);
        vb.Dispose();
        ib.Dispose();
    }

    // Scatter from raw buffers: a chunk Mesh's, or a range of the shared
    // terrain arena (indices are absolute vertex indices there). Callers must
    // not keep the buffers: an arena that grows replaces them.
    public void Scatter(Slot slot, GraphicsBuffer vb, GraphicsBuffer ib, uint firstIndex, uint indexCount,
                        Matrix4x4 localToWorld, int level, in BiomeParams biome, Vector4 planetCenter)
    {
        if (slot == null) return;
        int triCount = (int)(indexCount / 3);
        if (triCount == 0 || vb == null || ib == null)
        {
            _cs.SetInt(kSlotIndex, slot.index);
            _cs.SetBuffer(_kClearSlot, kSlotCounts, _slotCounts);
            _cs.SetBuffer(_kClearSlot, kSlotExpected, _slotExpected);
            _cs.Dispatch(_kClearSlot, 1, 1, 1);
            return;
        }

        float levelScale = level < _settings.levelDensity.Length ? _settings.levelDensity[level] : _settings.levelDensity[^1];

        _cs.SetInt(kSlotIndex, slot.index);
        _cs.SetBuffer(_kClearSlot, kSlotCounts, _slotCounts);
        _cs.SetBuffer(_kClearSlot, kSlotExpected, _slotExpected);
        _cs.Dispatch(_kClearSlot, 1, 1, 1);

        _cs.SetBuffer(_kMeasure, kVerts, vb);
        _cs.SetBuffer(_kMeasure, kIndices, ib);
        _cs.SetBuffer(_kMeasure, kSlotExpected, _slotExpected);
        _cs.SetBuffer(_kScatter, kVerts, vb);
        _cs.SetBuffer(_kScatter, kIndices, ib);
        _cs.SetBuffer(_kScatter, kBlades, _blades);
        _cs.SetBuffer(_kScatter, kSlotCounts, _slotCounts);
        _cs.SetBuffer(_kScatter, kSlotExpected, _slotExpected);
        _cs.SetInt(kTriCount, triCount);
        _cs.SetInt(kIndexBase, (int)firstIndex);
        _cs.SetInt(kSlotBase, slot.bladeBase);
        _cs.SetInt(kSlotCapacity, _capacity);
        _cs.SetMatrix(kLocalToWorld, localToWorld);
        _cs.SetVector(kPlanetCenter, planetCenter);
        _cs.SetVectorArray(kGrassBiome, biome.table);
        _cs.SetVectorArray(kGrassBase, biome.baseColors);
        _cs.SetVectorArray(kGrassTip, biome.tipColors);
        _cs.SetFloat(kGrassUseBiomes, biome.useBiomeSelect ? 1f : 0f);
        _cs.SetFloat(kSlopeCosStart, Mathf.Cos(_settings.slopeStartDeg * Mathf.Deg2Rad));
        _cs.SetFloat(kSlopeCosEnd, Mathf.Cos(_settings.slopeEndDeg * Mathf.Deg2Rad));
        _cs.SetFloat(kDensityScale, _settings.densityScale * levelScale);
        _cs.SetFloat(kUpBlend, _settings.upBlend);
        _cs.SetFloat(kSeedSalt, SeedSalt(_settings));
        _cs.SetVector(kGrassBladeParams, new Vector4(_settings.bladeHeight, _settings.bladeWidth, _settings.heightVariation, _settings.widthVariation));
        _cs.SetVector(kGrassClumpParams, ClumpParams(_settings));
        _cs.SetVector(kGrassClumpParams2, ClumpParams2(_settings));
        _cs.SetVector(kGrassTiltParams, new Vector4(_settings.lean, _settings.slopeBend, 0f, 0f));
        _cs.SetVector(kGrassMapParams, new Vector4(1f / Mathf.Max(0.01f, _settings.grassMapTile), 0f, 0f, 0f));
        // No map: linear (0.5, 0.5) = height scale 1.0, dryness 0.5.
        _cs.SetTexture(_kScatter, kGrassMap, _settings.grassMap != null ? _settings.grassMap : NeutralGrassMap);
        // Grass types (look pass 1 Task 2): per-type params by type id, and the RGBA type-weight map both passes read
        // (CSMeasure for the type density, CSScatter for the density and the per-blade pick).
        int mapTypes = _settings.FillTypeParams(_typeParams, _typeParams2);
        _cs.SetVectorArray(kGrassTypeParams, _typeParams);
        _cs.SetVectorArray(kGrassTypeParams2, _typeParams2);
        Texture2D typeMap = TypeMapOrNeutral(_settings);
        _cs.SetVector(kGrassTypeMapParams, TypeMapParams(_settings, typeMap, mapTypes));
        _cs.SetTexture(_kMeasure, kGrassTypeMap, typeMap);
        _cs.SetTexture(_kScatter, kGrassTypeMap, typeMap);
        BindLayer();
        int groups = (triCount + 63) / 64;
        _cs.Dispatch(_kMeasure, groups, 1, 1);   // pass 1: total demand
        _cs.Dispatch(_kScatter, groups, 1, 1);   // pass 2: place, thinned to fit the slot
    }

    // Layers (Task 2): the per-triangle seed salt and the clump lookup shift of GrassSettings.layerSeed (0: the main
    // layer's exact old values, 0.37 and no shift).
    public static float SeedSalt(GrassSettings s) => 0.37f + 1.618034f * Mathf.Max(0, s.layerSeed);
    public static Vector3 ClumpOffset(GrassSettings s) => s.layerSeed <= 0 ? Vector3.zero : new Vector3(131.7f, 97.3f, 71.9f) * s.layerSeed;

    // The per-triangle blade cap (_MaxPerTri): 96 for a main layer (layerSeed 0, no bald boost: its old fixed cap, so it
    // scatters bit for bit as before), 192 for an under-layer (the thatch reaches ~120 on 0.5 m^2 triangles in bald spots).
    public const float MainMaxPerTriangle = 96f, LayerMaxPerTriangle = 192f;
    public static float MaxPerTriangle(GrassSettings s, float boost) =>
        s.layerSeed > 0 || boost > 0f ? LayerMaxPerTriangle : MainMaxPerTriangle;

    // The layer uniforms CSMeasure / CSScatter read. Set on every scatter by every system: the compute shader asset is
    // shared, so a value one system leaves behind must never reach the other's dispatch.
    void BindLayer()
    {
        var src = coverageSource;
        bool hasSource = src != null && src != _settings;
        float boost = hasSource ? Mathf.Max(0f, _settings.baldDensityBoost) : 0f;
        // the main layer's coverage is read for the bald boost and for a patch layer's coverage preference (Task 6)
        var c4 = ClusterParams4(_settings, hasSource);
        bool needMain = boost > 0f || c4.z > 0f;
        Vector3 off = ClumpOffset(_settings);
        _cs.SetVector(kGrassLayerParams, new Vector4(off.x, off.y, off.z, boost));
        _cs.SetFloat(kMaxPerTri, MaxPerTriangle(_settings, boost));
        Texture2D mainMap = NeutralTypeMap;
        if (needMain)
        {
            var b = _mainTypeParams2;
            int mapTypes = src.FillTypeParams(_mainTypeParams, b);
            mainMap = TypeMapOrNeutral(src);
            Vector3 mo = ClumpOffset(src);
            _cs.SetVector(kMainClumpParams, ClumpParams(src));
            _cs.SetVector(kMainClumpParams2, ClumpParams2(src));
            _cs.SetVector(kMainTypeMapParams, TypeMapParams(src, mainMap, mapTypes));
            _cs.SetVector(kMainTypeCell, new Vector4(b[0].y, b[1].y, b[2].y, b[3].y));
            _cs.SetVector(kMainTypeDensity, new Vector4(b[0].z, b[1].z, b[2].z, b[3].z));
            _cs.SetVector(kMainOffset, new Vector4(mo.x, mo.y, mo.z, 0f));
        }
        // The kernels always need a texture bound, boost or not.
        _cs.SetTexture(_kMeasure, kMainTypeMap, mainMap);
        _cs.SetTexture(_kScatter, kMainTypeMap, mainMap);

        // Cluster scatter (Task 4): x = 0 for every grass layer (off), set on every scatter like the rest.
        ClusterParams(_settings, out var c1, out var c2, out var c3);
        _cs.SetVector(kCluster, c1);
        _cs.SetVector(kCluster2, c2);
        _cs.SetVector(kCluster3, c3);
        Color g = _settings.clusterGreenColor, w = _settings.clusterBleachColor;   // sRGB, as the record stores colours
        _cs.SetVector(kClusterGreen, new Vector4(g.r, g.g, g.b, 1f));
        _cs.SetVector(kClusterBleach, new Vector4(w.r, w.g, w.b, 1f));
        KindColors(_settings, _kindColor, _kindHeadColor);
        _cs.SetVectorArray(kKindColor, _kindColor);
        _cs.SetVectorArray(kKindHeadColor, _kindHeadColor);
        // Patches (Task 6): x = 0 for every grass and straw layer (off).
        _cs.SetVector(kCluster4, c4);
        // Stands (meadow pass Task 2): zero for every layer but a stand-like patch layer.
        _cs.SetVector(kCluster5, ClusterParams5(_settings));
        // Loose patches (meadow pass Task 3): zero for every layer but a loose patch layer.
        _cs.SetVector(kCluster6, ClusterParams6(_settings));
        FlowerPetalColors(_settings, _kindPetal2);
        _cs.SetVectorArray(kKindPetal2, _kindPetal2);
    }

    // The patch uniform (_GrassCluster4, GrassScatter.compute): x 1 = per-stem ownership (clusterOwnEachStem on a cluster
    // layer; 2 = the same, and the legacy patches keep their mixed-patch draw, clusterLegacyMixed: bramble + clover plan
    // Task 2), y preferred main coverage, z its width (0 = off; also 0 without a coverage source), w the kind mix. Every
    // grass layer (clusterCellSize 0) and the straws: x = 0.
    public static Vector4 ClusterParams4(GrassSettings s, bool hasCoverageSource)
    {
        bool on = s.clusterOwnEachStem && s.clusterCellSize > 0f;
        if (!on) return Vector4.zero;
        float width = hasCoverageSource ? Mathf.Clamp01(s.clusterCoverageWidth) : 0f;
        return new Vector4(s.clusterLegacyMixed ? 2f : 1f, Mathf.Clamp01(s.clusterCoveragePreferred), width, Mathf.Clamp(s.clusterKindMix, 0f, 0.5f));
    }

    // _GrassCluster5 (GrassScatter.compute): x stems per m^2 of patch disc, y the rim height (patch layers only; 0 = off:
    // the flowers' stem count and linear edge), z the layer's original kind count (cluster and patch layers; 0 = off),
    // w the chance a patch is a mixed one (patch layers, meadow pass Task 3; 0 = off).
    public static Vector4 ClusterParams5(GrassSettings s)
    {
        if (s.clusterCellSize <= 0f) return Vector4.zero;
        bool patch = s.clusterOwnEachStem;
        int legacy = Mathf.Clamp(s.clusterLegacyKinds, 0, GrassSettings.MaxTypes);
        return new Vector4(patch ? Mathf.Max(0f, s.clusterStemsPerM2) : 0f, patch ? Mathf.Clamp01(s.clusterEdgeHeight) : 0f,
            legacy < s.TypeCount ? legacy : 0, patch ? Mathf.Clamp01(s.clusterMixedPatchChance) : 0f);
    }

    // _GrassCluster6 (GrassScatter.compute, meadow pass Task 3): loose patches - x ragged outline, y radial falloff, z stray
    // fraction, w the strays' outer radius (x the patch radius). Zero for every layer that is not a patch layer or has
    // all three off (the hard disc).
    public static Vector4 ClusterParams6(GrassSettings s)
    {
        if (s.clusterCellSize <= 0f || !s.clusterOwnEachStem) return Vector4.zero;
        var v = new Vector4(Mathf.Clamp(s.clusterRagged, 0f, 0.6f), Mathf.Clamp01(s.clusterFalloff), Mathf.Clamp(s.clusterStrayFraction, 0f, 0.5f), 0f);
        if (v.x + v.y + v.z <= 0f) return Vector4.zero;
        v.w = Mathf.Clamp(s.clusterStrayReach, 1f, 3f);
        return v;
    }

    // How far past its radius a patch's stems reach (= GrassPatchExtent): 1 + ragged, or the strays' reach if larger.
    public static float PatchExtent(GrassSettings s)
    {
        var v = ClusterParams6(s);
        return Mathf.Max(1f + v.x, v.z > 0f ? Mathf.Max(v.w, 1f) : 1f);
    }

    // Per kind sRGB second petal colour (CSScatter: each patch's petals between headColor and this).
    public static void FlowerPetalColors(GrassSettings s, Vector4[] petal2)
    {
        for (int i = 0; i < GrassSettings.MaxTypes; i++)
        {
            var t = s.TypeAt(i < s.TypeCount ? i : 0);
            petal2[i] = new Vector4(t.flowerPetalColor2.r, t.flowerPetalColor2.g, t.flowerPetalColor2.b, 1f);
        }
    }

    // The flower uniforms of Grass.shader's _GRASS_FLOWER variant (per draw; the grass and straw variants read none):
    //   _GrassFlower       xyz unit direction toward the sun, w sun facing
    //   _GrassFlower2      x far turn toward the camera, y head bob calm (rad), z bob added at full wind (rad), w bob Hz
    //   _GrassFlower3      x stem wind share on p2, y stem smoothness, z sway slowdown, w ShadowCaster min stem width (m)
    //   _GrassFlowerKind   per kind: head type, head radius (m, x the layer's flowerSizeScale), petals / heads, cup angle (rad)
    //   _GrassFlowerKind2  per kind: petal smoothness, petal translucency, random head tilt (sin), accent chance
    //   _GrassFlowerKind3  per kind: petal half width (x radius), centre radius (x radius), ball bulge, 0
    //   _GrassFlowerCentre / _GrassFlowerAccent  per kind: sRGB rgb, a 0
    //   _GrassWeedKind     per kind (meadow pass Task 4; weed heads only, may be null): spike radius / seed branch half width
    //                      (m, x flowerSizeScale), leaf sag, ribs, second stalk / frond chance. A weed's _GrassFlowerKind.y is
    //                      its leaf length (weedLeafLength x flowerSizeScale) instead of a head radius. White clover
    //                      (bramble + clover plan Task 2): x is its head radius.
    // Weeds: Plantain (8) and every id after it (WhiteClover 12 included) = the shader's _GrassFlowerKind.x > 7.5.
    public static bool IsWeed(FlowerHead h) => (int)h >= (int)FlowerHead.Plantain;

    // _GrassWeed (weed heads; meadow pass Task 4 fix round 1): x the layer's upBlend (the shader recovers the ground normal
    // from the record's up for the rosette leaves), y the rosette leaf / pinna widen cap.
    public static Vector4 WeedUniform(GrassSettings s) =>
        new Vector4(Mathf.Clamp01(s.upBlend), Mathf.Clamp(s.weedLeafWidenCap, 1f, 2f), 0f, 0f);

    public static void FlowerUniforms(GrassSettings s, Vector3 towardSun, out Vector4 f1, out Vector4 f2, out Vector4 f3,
        Vector4[] kind, Vector4[] kind2, Vector4[] kind3, Vector4[] centre, Vector4[] accent, Vector4[] weed = null)
    {
        Vector3 sun = towardSun.sqrMagnitude > 1e-8f ? towardSun.normalized : Vector3.up;
        f1 = new Vector4(sun.x, sun.y, sun.z, Mathf.Clamp01(s.flowerSunFacing));
        f2 = new Vector4(Mathf.Clamp01(s.flowerFarFaceCamera), Mathf.Max(0f, s.flowerHeadBob.x), Mathf.Max(0f, s.flowerHeadBob.y), Mathf.Max(0.01f, s.flowerHeadBobHz));
        f3 = new Vector4(Mathf.Clamp01(s.flowerStemWindMid), Mathf.Clamp(s.flowerStemSmoothness, 0f, 0.9f), Mathf.Clamp(s.flowerSwaySlowdown, 0f, 0.9f), Mathf.Max(0f, s.flowerShadowMinWidth));
        for (int i = 0; i < GrassSettings.MaxTypes; i++)
        {
            var t = s.TypeAt(i < s.TypeCount ? i : 0);
            float size = Mathf.Clamp(s.flowerSizeScale, 0.5f, 2f);
            bool isWeed = IsWeed(t.flowerHead);
            kind[i] = new Vector4((int)t.flowerHead, Mathf.Max(0.001f, (isWeed ? t.weedLeafLength : t.flowerHeadRadius) * size), Mathf.Clamp(t.flowerPetals, 1, 11), t.flowerCupDeg * Mathf.Deg2Rad);
            if (weed != null)
                weed[i] = isWeed ? new Vector4(Mathf.Max(0.0005f, t.weedSpikeRadius * size), Mathf.Clamp01(t.weedLeafSag), Mathf.Clamp(t.weedRibs, 0, 7), Mathf.Clamp01(t.weedSecondChance)) : Vector4.zero;
            kind2[i] = new Vector4(Mathf.Clamp(t.headSmoothness, 0f, 0.9f), Mathf.Max(0f, t.headTranslucency),
                Mathf.Sin(Mathf.Clamp(t.flowerHeadTiltDeg, 0f, 60f) * Mathf.Deg2Rad), Mathf.Clamp01(t.flowerAccentChance));
            kind3[i] = new Vector4(Mathf.Max(0.01f, t.flowerPetalWidth), Mathf.Max(0.05f, t.flowerCentreSize), Mathf.Max(0f, t.flowerBallBulge), 0f);
            centre[i] = new Vector4(t.flowerCentreColor.r, t.flowerCentreColor.g, t.flowerCentreColor.b, 0f);
            accent[i] = new Vector4(t.flowerAccentColor.r, t.flowerAccentColor.g, t.flowerAccentColor.b, 0f);
        }
    }

    // Meadow LOD strip uniforms (meadow pass Task 6; Grass.shader's straw / flower variants, per draw):
    //   _GrassStripLod   x stem segments, y pieces / lobes, z rows per piece (3 or 5), w level; zero for level 0 (the full
    //                    strip, read from _Segments exactly as before) and for every layer without meadowLod
    //   _GrassStripLod2  x the full strip's pendant room (straws), y the next level's pieces / lobes, z its rows, w its switch
    //                    distance (m); w 0 = no next level, no morph (the far level, the shadow bin, no meadowLod)
    public static Vector4 StripLodUniform(GrassSettings s, int level)
    {
        if (!s.meadowLod || level <= 0) return Vector4.zero;
        var st = level == 1 ? LowStrip(s) : FarStrip(s);
        return new Vector4(st.stem, st.pieces, st.rows, level);
    }

    // _GrassStripLod3 (fix round 1): x the next level's stem segments (its seed head's rows), 0 where _GrassStripLod2.w is 0
    public static Vector4 StripLodUniform3(GrassSettings s, int level, bool shadowBin)
    {
        if (!s.meadowLod || shadowBin || level >= FarLevel) return Vector4.zero;
        return new Vector4(level == 0 ? LowStrip(s).stem : FarStrip(s).stem, 0f, 0f, 0f);
    }

    public static Vector4 StripLodUniform2(GrassSettings s, int level, bool shadowBin)
    {
        float room = StrawPiecesOf(HighSegmentsOf(s));
        if (!s.meadowLod || shadowBin || level >= FarLevel) return new Vector4(room, 0f, 0f, 0f);
        var nx = level == 0 ? LowStrip(s) : FarStrip(s);
        float sw = level == 0 ? s.highLodDistance : Mathf.Max(s.farLodDistance, s.highLodDistance);
        return new Vector4(room, nx.pieces, nx.rows, Mathf.Max(sw, 1e-3f));
    }

    // Meadow LOD lobe maps (meadow pass Task 6; Grass.shader GrassFlowerLodLobe), per kind: x / y the low / far strip's
    // lobes, 5 bits each (bits 0-3 the head lobe that strip lobe draws, 15 = none; bit 4: its flat parts widen by z / w,
    // the level's widen, to cover the dropped neighbours). _GrassFlowerLodAlt: the same for the kind's accent geometry
    // (dandelion seed clocks, poppy buds: hash < flowerAccentChance); kinds without one repeat the normal maps.
    public static void FlowerLodUniforms(GrassSettings s, Vector4[] lod, Vector4[] alt)
    {
        int lowRoom = Mathf.Min(LowStrip(s).pieces, MaxLodLobes), farRoom = Mathf.Min(FarStrip(s).pieces, MaxLodLobes);
        for (int i = 0; i < GrassSettings.MaxTypes; i++)
        {
            var t = s.TypeAt(i < s.TypeCount ? i : 0);
            for (int a = 0; a < 2; a++)
            {
                float lowMap = PackLodMap(FlowerLodLobes(t, lowRoom, a == 1, out float lowW));
                float farMap = PackLodMap(FlowerLodLobes(t, farRoom, a == 1, out float farW));
                (a == 0 ? lod : alt)[i] = new Vector4(lowMap, farMap, lowW, farW);
            }
        }
    }

    public static float PackLodMap(List<(int lobe, bool widen)> lobes)
    {
        uint m = 0u;
        for (int j = 0; j < MaxLodLobes; j++)
        {
            uint e = j < lobes.Count ? (uint)(Mathf.Clamp(lobes[j].lobe, 0, 14) | (lobes[j].widen ? 16 : 0)) : 15u;
            m |= e << (5 * j);
        }
        return m;   // < 2^20: exact in a float
    }

    // n of count lobes from first on, evenly spaced (first, first + count / n, ...), each once.
    static void AddEven(List<(int, bool)> list, int first, int count, int n, bool widen)
    {
        for (int i = 0; i < n && count > 0; i++)
        {
            int l = first + Mathf.Min(Mathf.RoundToInt(i * (float)count / n), count - 1);
            if (!list.Contains((l, widen))) list.Add((l, widen));
        }
    }

    // n of the nMax lobes AddEven(first, count, nMax) picks, evenly spaced among them (bramble + clover plan Task 2 fix
    // round 1): a smaller room keeps a subset of a larger one's lobes, so the far strip's petals are low's (nothing pops
    // in at the far switch). n == nMax: exactly AddEven.
    static void AddEvenNested(List<(int, bool)> list, int first, int count, int n, int nMax, bool widen)
    {
        nMax = Mathf.Max(nMax, n);
        var all = new List<(int, bool)>();
        AddEven(all, first, count, nMax, widen);
        int m = all.Count;
        for (int i = 0; i < n && m > 0; i++)
        {
            var e = all[Mathf.Min(Mathf.RoundToInt(i * (float)m / n), m - 1)];
            if (!list.Contains(e)) list.Add(e);
        }
    }

    // The head lobes (Grass.shader GrassFlowerHeadPt / GrassWeedPoint numbering) a low / far strip with room lobes keeps,
    // per head type, and how much their flat parts widen: the centre disc unwidened plus evenly spaced petals / florets
    // widened by their share of the dropped ones (a little less: petals overlap); balls keep their crossed discs; weeds
    // keep their spike / panicle and evenly spaced leaves or pinna pairs (the dandelion rosette's two segments of a leaf
    // together). Public for the tests.
    public static List<(int lobe, bool widen)> FlowerLodLobes(GrassType t, int room, bool alt, out float widen)
    {
        var list = new List<(int, bool)>();
        widen = 1f;
        int r = Mathf.Clamp(room, 0, MaxLodLobes);
        if (r == 0) return list;
        int n;
        switch (t.flowerHead)
        {
            case FlowerHead.Daisy:
            case FlowerHead.Cup:
            case FlowerHead.Cornflower:
            {
                int p = t.flowerHead == FlowerHead.Cornflower ? Mathf.Clamp(t.flowerPetals, 5, 9) : Mathf.Clamp(t.flowerPetals, 3, 11);
                float k = t.flowerHead == FlowerHead.Cup ? 0.75f : 0.62f;
                list.Add((0, false));
                n = Mathf.Max(r - 1, 1);
                AddEvenNested(list, 1, p, n, MaxLodLobes - 1, true);
                widen = Mathf.Clamp(k * p / n, 1f, 3.5f);
                break;
            }
            case FlowerHead.Clustered:
            {
                // the top head's discs first; a side head only with its pedicel (lobes 3 pedicel, 4..6 its discs), so
                // nothing floats (fix round 1)
                int heads = Mathf.Clamp(t.flowerPetals, 1, 3);
                // far must be a subset of low (a lobe low lacks has nothing to grow from: it would pop in at the switch)
                int[] order = heads < 2 ? new[] { 0, 1, 2 } : r >= 4 ? new[] { 0, 1, 3, 4 } : r == 3 ? new[] { 0, 3, 4 } : new[] { 0, 1 };
                foreach (int l in order)
                    if (list.Count < r) list.Add((l, false));
                break;
            }
            case FlowerHead.Ball:
                for (int l = 0; l < r; l++) list.Add((l, false));
                break;
            case FlowerHead.Dandelion:
                if (alt) { foreach (int l in new[] { 0, 2, 4, 1 }) if (list.Count < r) list.Add((l, false)); break; }
                list.Add((0, false));
                n = Mathf.Max(r - 1, 1);
                AddEvenNested(list, 1, 8, n, MaxLodLobes - 1, true);
                widen = Mathf.Clamp(0.6f * 8f / n, 1f, 3.5f);
                break;
            case FlowerHead.Poppy:
                if (alt) { for (int l = 0; l < Mathf.Min(r, 5); l++) list.Add((l, false)); break; }
                list.Add((1, false));
                n = Mathf.Max(r - 1, 1);
                AddEvenNested(list, 2, 4, n, MaxLodLobes - 1, true);
                widen = Mathf.Clamp(0.7f * 4f / n, 1f, 3.5f);
                break;
            case FlowerHead.Yarrow:
                list.Add((0, true));
                n = Mathf.Max(r - 1, 1);
                AddEvenNested(list, 1, 8, n, MaxLodLobes - 1, true);
                widen = Mathf.Clamp(0.55f * 9f / r, 1f, 3f);
                break;
            case FlowerHead.Plantain:
            {
                int leaves = Mathf.Clamp(t.flowerPetals, 1, 9);
                list.Add((9, false));
                n = Mathf.Max(r - 1, 1);
                AddEvenNested(list, 0, leaves, n, MaxLodLobes - 1, true);
                widen = Mathf.Clamp(0.6f * leaves / n, 1f, 2.2f);
                break;
            }
            case FlowerHead.DandelionRosette:
            {
                int leaves = Mathf.Clamp(t.flowerPetals, 1, 6);
                n = Mathf.Max(r / 2, 1);
                for (int i = 0; i < n; i++)
                {
                    int leaf = Mathf.Min(Mathf.RoundToInt(i * (float)leaves / n), leaves - 1);
                    if (list.Count + 2 <= r) { list.Add((2 * leaf, true)); list.Add((2 * leaf + 1, true)); }
                }
                widen = Mathf.Clamp(0.6f * leaves / n, 1f, 2.2f);
                break;
            }
            case FlowerHead.Fern:
            {
                // the main frond's pinna pairs (its rachis is the stem rows); with room for 3+, the second frond's rachis
                // (lobe 6) and its middle pinna pair, so its pinnae never float (fix round 1)
                int n1 = r >= 3 ? r - 2 : r;
                AddEven(list, 0, 6, n1, true);
                if (r >= 3) { list.Add((6, false)); list.Add((9, true)); }
                widen = Mathf.Clamp(0.6f * 6f / n1, 1f, 2.5f);
                break;
            }
            case FlowerHead.Sorrel:
            {
                int leaves = Mathf.Clamp(t.flowerPetals, 1, 4);
                int n1 = Mathf.Max(r / 2, 1);
                AddEven(list, 0, leaves, n1, true);
                AddEven(list, 4, 8, r - n1, true);   // rust seed branches up the panicle
                widen = Mathf.Clamp(0.4f * 8f / Mathf.Max(r - n1, 1), 1f, 2.2f);
                break;
            }
            case FlowerHead.WhiteClover:
            {
                // bramble + clover plan Task 2. Leaf i is lobes 3i .. 3i + 2 (its three leaflets); a flowering plant (alt:
                // the shader's hash < flowerAccentChance) has its head in lobes 9 (the camera-facing disc) .. 11. Kept: the
                // head's camera-facing disc (so a head shows from every side at one lobe), then one leaflet of evenly
                // spaced leaves (leaflet i % 3, so the kept ones point different ways), widened to cover the trefoil.
                // Low and far have the same room on the weed layer, so far == low (a subset, nothing pops in).
                int leaves = Mathf.Clamp(t.flowerPetals, 1, 3) + (alt ? 0 : 1);
                if (alt) list.Add((9, false));
                n = Mathf.Min(Mathf.Max(r - list.Count, 1), leaves);
                for (int i = 0; i < n && list.Count < r; i++)
                {
                    int leaf = Mathf.Min(Mathf.RoundToInt(i * (float)leaves / n), leaves - 1);
                    int l = 3 * leaf + leaf % 3;
                    if (!list.Contains((l, true))) list.Add((l, true));
                }
                widen = Mathf.Clamp(0.55f * 3f * leaves / n, 1f, 1.8f);
                break;
            }
        }
        if (list.Count > r) list.RemoveRange(r, list.Count - r);
        return list;
    }

    // Toward the sun for the flower heads: the main light, else a default morning sun.
    static Vector3 TowardSun()
    {
        var sun = MainLight();
        if (sun == null) sun = RenderSettings.sun;
        return sun != null ? -sun.transform.forward : new Vector3(0.35f, 0.85f, 0.4f);
    }

    // The cluster scatter's uniforms (GrassScatter.compute): a = (cell size, keep chance, radius min, radius max),
    // b = (stems min, stems max, tilt at the centre, tilt at the edge), c = (kinds, colour variation, biome tint, 0).
    // clusterCellSize 0 (every grass layer): a.x = 0, the per-triangle scatter as before.
    public static void ClusterParams(GrassSettings s, out Vector4 a, out Vector4 b, out Vector4 c)
    {
        float cell = Mathf.Max(0f, s.clusterCellSize);
        a = new Vector4(cell, Mathf.Clamp01(s.clusterChance), Mathf.Max(0f, s.clusterRadius.x), Mathf.Max(s.clusterRadius.x, s.clusterRadius.y));
        int sMin = Mathf.Clamp(s.clusterStems.x, 1, GrassSettings.MaxClusterStems);
        b = new Vector4(sMin, Mathf.Clamp(s.clusterStems.y, sMin, GrassSettings.MaxClusterStems), Mathf.Clamp01(s.clusterTilt.x), Mathf.Clamp01(s.clusterTilt.y));
        // w: the legacy chance (meadow pass Task 3 fix round 1), patch layers whose legacy kinds are on only
        int legacy = Mathf.Clamp(s.clusterLegacyKinds, 0, GrassSettings.MaxTypes);
        bool legacyOn = s.clusterOwnEachStem && cell > 0f && legacy > 0 && legacy < s.TypeCount;
        c = new Vector4(s.TypeCount, Mathf.Clamp01(s.clusterColorVariation), Mathf.Clamp01(s.clusterBiomeTint), legacyOn ? Mathf.Clamp01(s.clusterLegacyChance) : 0f);
    }

    // Per kind (type) sRGB stem colour with a = head length, and sRGB head colour (CSScatter bakes them into the record).
    public static void KindColors(GrassSettings s, Vector4[] stem, Vector4[] head)
    {
        for (int i = 0; i < GrassSettings.MaxTypes; i++)
        {
            var t = s.TypeAt(i < s.TypeCount ? i : 0);
            stem[i] = new Vector4(t.strawColor.r, t.strawColor.g, t.strawColor.b, Mathf.Clamp(t.headLength, 0f, 0.5f));
            head[i] = new Vector4(t.headColor.r, t.headColor.g, t.headColor.b, 1f);
        }
    }

    // The straw uniforms of Grass.shader's _GRASS_STRAW variant (per draw; a grass variant reads none of them):
    //   _GrassStraw      x roundness (rad), y sway slowdown, z wind share on p2, w stem smoothness
    //   _GrassStrawNode  x node widen, y node darkening, z root darkening, w ShadowCaster min width (m)
    //   _GrassKindShape  per kind: head length, head width, head shape, top taper
    //   _GrassKindKink   per kind: node kink (rad), second-node chance, broken chance, broken fold (rad)
    //   _GrassKindHead   per kind: head smoothness, head translucency, 0, 0
    public static void StrawUniforms(GrassSettings s, out Vector4 straw, out Vector4 node, Vector4[] shape, Vector4[] kink, Vector4[] head)
    {
        StrawUniforms(s, out straw, out node, out _, shape, kink, head, null, null, null);
    }

    // + the pendant uniforms (meadow pass Task 2; arrays may be null):
    //   _GrassStraw2       x sway coherence, y its phase wave (cycles/m), z piece flutter Hz, w 0
    //   _GrassKindPendant  per kind: pieces, start t, splay (rad), droop
    //   _GrassKindPendant2 per kind: pedicel length (m), body length (m), body width (m), azimuth spread
    //   _GrassKindPendant3 per kind: wind swing, flutter amplitude, body curve, 0
    public static void StrawUniforms(GrassSettings s, out Vector4 straw, out Vector4 node, out Vector4 straw2, Vector4[] shape, Vector4[] kink,
        Vector4[] head, Vector4[] pendant, Vector4[] pendant2, Vector4[] pendant3)
    {
        straw2 = new Vector4(Mathf.Clamp01(s.strawSwayCoherence), Mathf.Max(0f, s.strawSwayWave), Mathf.Max(0.01f, s.pendantFlutterHz), 0f);
        for (int i = 0; pendant != null && i < GrassSettings.MaxTypes; i++)
        {
            var t = s.TypeAt(i < s.TypeCount ? i : 0);
            pendant[i] = new Vector4(Mathf.Clamp(t.pendantCount, 0, StrawMaxPieces), Mathf.Clamp(t.pendantStart, 0.5f, 1f),
                Mathf.Clamp(t.pendantSplayDeg, 0f, 90f) * Mathf.Deg2Rad, Mathf.Clamp01(t.pendantDroop));
            pendant2[i] = new Vector4(Mathf.Max(0f, t.pendantPedicel), Mathf.Max(0.001f, t.pendantLength), Mathf.Max(0.0001f, t.pendantWidth), Mathf.Clamp01(t.pendantSpread));
            pendant3[i] = new Vector4(Mathf.Max(0f, t.pendantSwing), Mathf.Max(0f, t.pendantFlutter), Mathf.Clamp01(t.pendantCurve), 0f);
        }
        straw = new Vector4(Mathf.Clamp(s.strawRoundness, 0f, 1.55f), Mathf.Clamp(s.strawSwaySlowdown, 0f, 0.9f),
            Mathf.Clamp01(s.strawWindMid), Mathf.Clamp(s.strawSmoothness, 0f, 0.9f));
        node = new Vector4(Mathf.Max(0f, s.strawNodeWiden), Mathf.Clamp01(s.strawNodeDarken), Mathf.Clamp01(s.strawRootDarken), Mathf.Max(0f, s.strawShadowMinWidth));
        for (int i = 0; i < GrassSettings.MaxTypes; i++)
        {
            var t = s.TypeAt(i < s.TypeCount ? i : 0);
            shape[i] = new Vector4(Mathf.Clamp(t.headLength, 0f, 0.5f), Mathf.Max(0f, t.headWidth), Mathf.Clamp01(t.headShape), Mathf.Clamp01(t.tipTaper));
            kink[i] = new Vector4(t.nodeKinkDeg * Mathf.Deg2Rad, Mathf.Clamp01(t.secondNodeChance), Mathf.Clamp01(t.brokenChance), t.brokenFoldDeg * Mathf.Deg2Rad);
            head[i] = new Vector4(Mathf.Clamp(t.headSmoothness, 0f, 0.9f), Mathf.Max(0f, t.headTranslucency), 0f, 0f);
        }
    }

    // The scatter's clump / type-map uniforms (_GrassClumpParams, _GrassClumpParams2, _GrassTypeMapParams), one source for
    // CSScatter and the ground globals below.
    public static Vector4 ClumpParams(GrassSettings s) =>
        new Vector4(Mathf.Max(0.05f, s.clumpCellSize), s.clumpFacingStrength, s.clumpPull, s.clumpHeightVariation);
    public static Vector4 ClumpParams2(GrassSettings s) =>
        new Vector4(s.clumpWarp, s.clumpEdgeHeight, s.clumpAwayStrength, s.clumpEdgeBand);
    public static Texture2D TypeMapOrNeutral(GrassSettings s) => s.typeMap != null ? s.typeMap : NeutralTypeMap;
    public static Vector4 TypeMapParams(GrassSettings s, Texture2D typeMap, int mapTypes) =>
        new Vector4(1f / Mathf.Max(0.01f, s.typeMapTile), typeMap.width, typeMap.height, mapTypes);

    static readonly int
        kGroundClumpParams = Shader.PropertyToID("_GrassGroundClumpParams"),
        kGroundClumpParams2 = Shader.PropertyToID("_GrassGroundClumpParams2"),
        kGroundTypeParams2 = Shader.PropertyToID("_GrassGroundTypeParams2"),
        kGroundTypeMapParams = Shader.PropertyToID("_GrassGroundTypeMapParams"),
        kGroundTypeMap = Shader.PropertyToID("_GrassGroundTypeMap");

    // Grass ground pass Task 1: publish this system's clump field and type map as globals for a ground shader that
    // follows the grass (GrassLabGround.shader's GrassGroundCoverage): the same vectors CSScatter gets, under
    // _GrassGround* names so a second system (the thatch layer) never overwrites them by scattering. Call it for the
    // one system the ground should follow, whenever its settings change (GrassLab: with every scatter).
    public void PublishGroundGlobals()
    {
        int mapTypes = _settings.FillTypeParams(_typeParams, _typeParams2);
        Texture2D typeMap = TypeMapOrNeutral(_settings);
        Shader.SetGlobalVector(kGroundClumpParams, ClumpParams(_settings));
        Shader.SetGlobalVector(kGroundClumpParams2, ClumpParams2(_settings));
        Shader.SetGlobalVectorArray(kGroundTypeParams2, _typeParams2);
        Shader.SetGlobalVector(kGroundTypeMapParams, TypeMapParams(_settings, typeMap, mapTypes));
        Shader.SetGlobalTexture(kGroundTypeMap, typeMap);
    }

    // Straws/thatch/ground pass Task 3: the same clump field and type map as PublishGroundGlobals, set on a compute
    // kernel (GrassCoverageBake.compute bakes GrassGroundCoverage into a texture from them).
    public void BindGroundCoverage(ComputeShader cs, int kernel)
    {
        int mapTypes = _settings.FillTypeParams(_typeParams, _typeParams2);
        Texture2D typeMap = TypeMapOrNeutral(_settings);
        cs.SetVector(kGroundClumpParams, ClumpParams(_settings));
        cs.SetVector(kGroundClumpParams2, ClumpParams2(_settings));
        cs.SetVectorArray(kGroundTypeParams2, _typeParams2);
        cs.SetVector(kGroundTypeMapParams, TypeMapParams(_settings, typeMap, mapTypes));
        cs.SetTexture(kernel, kGroundTypeMap, typeMap);
    }

    public static bool skipEmpty = true;      // off: a detail level is drawn also where none of its blades can be (to compare)
    // Can level l hold a blade (= CSCull's pick), for slots between near and far metres from the eye. Twins of short blades go to level 1 however near.
    public static bool LevelHolds(int l, float near, float far, float high, float low, float dither, bool twins) =>
        l == 0 ? near < high + dither : l == 1 ? near < low + dither && (twins || far > high - dither) : far > low - dither;
    // m: how far a cluster's stems may stand outside its slot's box
    static float BesidePatch(GrassSettings s) => 1f + 2f * Mathf.Max(1f, s.clusterRadius.y * Mathf.Max(1f, s.clusterStrayReach));

    // Cull and draw every slot in `slots` that is visible and inside the
    // camera's frustum and the fade distance. `eye` is where distances are
    // measured from (the player, not necessarily the camera). Wind and trample
    // are not per draw: Grass.shader reads the WindField's shader globals
    // (WindCommon.hlsl); with no WindField in the scene the grass stands still.
    public void Render(Camera cam, Vector3 eye, Vector4 planetCenter, in BiomeParams biome, IReadOnlyList<Slot> slots, int layer = 0)
    {
        if (cam == null || _material == null) return;

        float fadeEnd = _settings.fadeEnd;
        Vector4 pixelFloor = PixelFloor(cam, _settings);
        float pad = MaxBladeHeight(_settings) * 1.2f;   // tallest blade plus its lean
        // Task 4 fix round 1: the slot box (CSSlotCull only) also holds the drawn far-widened width, the twin offset
        // and the layer's heads / pieces; the CPU frustum test keeps `pad` as before.
        float headReach = MaxHeadReach(_settings);
        float slotPad = 0.5f * Mathf.Max(4f, _settings.maxPixelWiden) * _settings.bladeWidth + GrassBladeCpu.SecondOffset + headReach;
        // F2 freeze cull: the frozen camera keeps its eye (cull, LOD, thinning, draw bounds) and planes; else live.
        eye = PlantCullFreeze.CullEye(cam, eye);
        PlantCullFreeze.CullPlanes(cam, _planes);
        for (int i = 0; i < 6; i++)
        {
            var pn = _planes[i].normal;
            _planeVec[i] = new Vector4(pn.x, pn.y, pn.z, _planes[i].distance);
        }

        // Shadow casters (Task 7): the sun's forward and how far a blade's shadow can travel along it before it reaches
        // the ground (the tallest blade over the sun's elevation, capped at 2 x shadowDistance). No sun: no sweep
        // test, distance only (conservative).
        bool shadows = _settings.castShadows && _settings.shadowDistance > 0f;
        Vector3 shadowDir = Vector3.down;
        float sweep = 0f;
        if (shadows)
        {
            Vector3 up = planetCenter.w > 0.5f ? (eye - (Vector3)planetCenter).normalized : Vector3.up;
            var sun = MainLight();
            if (sun != null)
            {
                shadowDir = sun.transform.forward;
                sweep = ShadowSweepLength(pad, Vector3.Dot(-shadowDir, up), _settings.shadowDistance);
            }
        }
        float shadowReach = _settings.shadowDistance + pad;

        // Dispatch limit: 65535 groups of 64 threads.
        int maxSlotsPerDispatch = Mathf.Max(1, (65535 * 64) / _capacity);
        int n = 0;
        float beside = BesidePatch(_settings);
        float nearest = float.MaxValue, farthest = 0f; bool anyShadow = false; Bounds shadowBox = default;
        for (int i = 0; i < slots.Count && n < maxSlotsPerDispatch; i++)
        {
            var s = slots[i];
            if (s == null || !s.visible || s.version < 0) continue;
            var b = s.bounds;
            b.Expand(pad * 2f);
            uint flags = 0u;
            if (b.SqrDistance(eye) <= fadeEnd * fadeEnd && GeometryUtility.TestPlanesAABB(_planes, b)) flags |= SlotMain;
            if (shadows && ShadowSlotVisible(_planes, b, eye, shadowReach, shadowDir, sweep)) flags |= SlotShadow;
            if (flags == 0u) continue;
            if ((flags & SlotMain) != 0u)
            {
                nearest = Mathf.Min(nearest, Mathf.Sqrt(b.SqrDistance(eye)) - beside);
                farthest = Mathf.Max(farthest, Vector3.Distance(b.center, eye) + b.extents.magnitude + beside);
            }
            if ((flags & SlotShadow) != 0u)
            {
                var c = b; c.Expand(2f * (slotPad + beside));
                if (anyShadow) shadowBox.Encapsulate(c); else { shadowBox = c; anyShadow = true; }
            }
            // Task 4: CSSlotCull's box = the same padded bounds (centre, extents + pad)
            _slotBoundsData[2 * n] = b.center;
            _slotBoundsData[2 * n + 1] = b.extents + new Vector3(slotPad, slotPad, slotPad);
            _slotRefs[n++] = new SlotRef { slot = (uint)s.index, bladeBase = (uint)s.bladeBase, flags = flags };
        }
        DispatchedSlots = n;
        CulledThreads = n * _capacity;

        // The cull, recorded into one reused CommandBuffer inside the Grass.Cull GPU sampler and executed right away
        // (Graphics.ExecuteCommandBuffer: the same kernels in the same order as the direct dispatches it replaces).
        var cmd = _cullCmd ??= new CommandBuffer { name = CullSamplerName + " cmd" };   // not the sampler's name: no nested same-named scope
        cmd.Clear();
        cmd.BeginSample(CullSampler);
        cmd.SetComputeBufferParam(_cs, _kClearArgs, kCounters, _counters);
        cmd.SetComputeBufferParam(_cs, _kClearArgs, kSlotCull, _slotCull);
        cmd.DispatchCompute(_cs, _kClearArgs, 1, 1, 1);

        if (n > 0)
        {
            cmd.SetBufferData(_visibleSlots, _slotRefs, 0, 0, n);
            cmd.SetComputeBufferParam(_cs, _kCull, kSlotCull, _slotCull);
            cmd.SetComputeFloatParam(_cs, kGrassHeadReach, headReach);
            cmd.SetComputeBufferParam(_cs, _kCull, kSlotCounts, _slotCounts);
            cmd.SetComputeBufferParam(_cs, _kCull, kBlades, _blades); cmd.SetComputeBufferParam(_cs, _kCull, kBladeSnow, _bladeSnow);
            cmd.SetComputeBufferParam(_cs, _kCull, kVisibleBlades, _visibleBlades);
            cmd.SetComputeBufferParam(_cs, _kCull, kCounters, _counters);
            cmd.SetComputeIntParam(_cs, kVisibleSlotCount, n);
            cmd.SetComputeIntParam(_cs, kSlotCapacity, _capacity);
            cmd.SetComputeIntParam(_cs, kLodCapacity, _lodCapacity);
            cmd.SetComputeVectorArrayParam(_cs, kFrustumPlanes, _planeVec);
            cmd.SetComputeVectorParam(_cs, kCamPos, eye);
            cmd.SetComputeFloatParam(_cs, kThinStart, _settings.thinStart);
            cmd.SetComputeFloatParam(_cs, kFadeEnd, fadeEnd);
            cmd.SetComputeFloatParam(_cs, kHighLodDist, _settings.highLodDistance);
            // meadow pass Task 6: grass never reaches the far bin (no dither: its binning is exactly as before)
            cmd.SetComputeFloatParam(_cs, kFarLodDist, _meadow ? Mathf.Max(_settings.farLodDistance, _settings.highLodDistance) : 1e30f);
            cmd.SetComputeFloatParam(_cs, kLodDither, _meadow ? Mathf.Max(0f, _settings.lodDither) : 0f);
            cmd.SetComputeIntParam(_cs, kShadowRegion, _shadowRegion);
            cmd.SetComputeFloatParam(_cs, kShortBladeHeight, _settings.shortBladeHeight);
            cmd.SetComputeFloatParam(_cs, kBoundsRadius, pad);
            cmd.SetComputeVectorParam(_cs, kPixelFloor, pixelFloor);
            cmd.SetComputeVectorParam(_cs, kShadowParams, new Vector4(shadows ? _settings.shadowDistance : 0f, _settings.shadowFadeBand, 0f, 0f));
            cmd.SetComputeVectorParam(_cs, kShadowSweep, new Vector4(shadowDir.x, shadowDir.y, shadowDir.z, sweep));
            BindHiZ(cmd, cam);

            _slotCullRan = HiZActive;
            if (HiZActive)
            {
                // Task 4: the per-slot Hi-Z test compacts the list, then CSCull runs indirect over the kept slots only.
                cmd.SetBufferData(_slotBounds, _slotBoundsData, 0, 0, 2 * n);
                cmd.SetComputeBufferParam(_cs, _kSlotCull, kVisibleSlots, _visibleSlots);
                cmd.SetComputeBufferParam(_cs, _kSlotCull, kVisibleSlotBounds, _slotBounds);
                cmd.SetComputeBufferParam(_cs, _kSlotCull, kCulledSlots, _culledSlots);
                cmd.SetComputeBufferParam(_cs, _kSlotCull, kSlotCull, _slotCull);
                cmd.DispatchCompute(_cs, _kSlotCull, (n + 63) / 64, 1, 1);
                cmd.SetComputeBufferParam(_cs, _kSlotFinalize, kSlotCull, _slotCull);
                cmd.DispatchCompute(_cs, _kSlotFinalize, 1, 1, 1);
                cmd.CopyBuffer(_slotCull, _slotCullArgs);
                cmd.SetComputeBufferParam(_cs, _kCull, kCulledSlots, _culledSlots);
                cmd.SetComputeIntParam(_cs, kCullSlotCount, 0);
                cmd.DispatchCompute(_cs, _kCull, _slotCullArgs, 0);
            }
            else
            {
                // Fix round 1 (anti-goal): no pyramid (occlusion off, H off, first frame, no feature): no slot test, CSCull
                // straight over the CPU list as before Task 4.
                cmd.SetComputeBufferParam(_cs, _kCull, kCulledSlots, _visibleSlots);
                cmd.SetComputeIntParam(_cs, kCullSlotCount, n);
                cmd.DispatchCompute(_cs, _kCull, (n * _capacity + 63) / 64, 1, 1);
            }

            cmd.SetComputeBufferParam(_cs, _kFinalize, kCounters, _counters);
            cmd.SetComputeIntParam(_cs, kLodCapacity, _lodCapacity);
            cmd.DispatchCompute(_cs, _kFinalize, 1, 1, 1);
            cmd.CopyBuffer(_counters, _args);
        }
        cmd.EndSample(CullSampler);
        Graphics.ExecuteCommandBuffer(cmd);

        if (n == 0) { for (int l = 0; l < LodCount; l++) VisibleCounts[l] = 0; OccludedCount = 0; ShadowCasterCount = 0; SlotsOccluded = 0; CulledThreadsGpu = 0; return; }

        LastDrawnFrame = Time.frameCount;
        var rp = new RenderParams(_material)
        {
            camera = drawCamera,   // null: every camera
            worldBounds = new Bounds(eye, Vector3.one * (fadeEnd * 2f + 100f)),
            // the LOD draws never cast: the shadow bin below does (blades the camera cannot see still cast)
            shadowCastingMode = ShadowCastingMode.Off,
            receiveShadows = _settings.receiveShadows,
            layer = layer,
            // the wind moves the blades: Grass.shader's MotionVectors pass (with its AlwaysRenderMotionVectors tag)
            motionVectorMode = MotionVectorGenerationMode.Object,
        };
        var bladeSize = new Vector4(_settings.bladeHeight, _settings.bladeWidth, _settings.heightVariation, _settings.widthVariation);
        var fade = new Vector4(_settings.thinStart, fadeEnd, 0, 0);
        var eyeVec = new Vector4(eye.x, eye.y, eye.z, 0f);
        // _GrassShadow (Grass.shader): x shadowDistance, y fade band, z the far fake's strength (Forward), w the
        // shadow pass' depth offset (m away from the light).
        var grassShadow = new Vector4(_settings.shadowDistance, Mathf.Max(1e-3f, _settings.shadowFadeBand),
            shadows ? _settings.shadowFakeStrength : 0f, _settings.shadowDepthOffset);

        // Layers (Task 2), per draw so two systems sharing Grass.mat never see each other's: _GrassLayer x wind scale (bob,
        // flutter, push), y spec scale; _GrassLayerTint linear rgb x the blade colours (= the sRGB colour x the sRGB tint).
        LayerUniforms(_settings, out var layer4, out var layerTint, out var layerDry);
        // Straws (Task 4): read only by the _GRASS_STRAW variant (a straw layer's material).
        StrawUniforms(_settings, out var straw4, out var strawNode, out var straw2, _kindShape, _kindKink, _kindHead, _kindPendant, _kindPendant2, _kindPendant3);
        // Flowers (Task 6): read only by the _GRASS_FLOWER variant (a flower layer's material).
        FlowerUniforms(_settings, TowardSun(), out var fl1, out var fl2, out var fl3, _flKind, _flKind2, _flKind3, _flCentre, _flAccent, _weedKind);
        // Meadow LOD (Task 6): read only by the straw / flower variants.
        if (_meadow && _flLodVersion != _settings.version)
        {
            FlowerLodUniforms(_settings, _flLod, _flLodAlt);
            _flLodVersion = _settings.version;
        }
        float lodDither = _meadow ? Mathf.Max(0f, _settings.lodDither) : 0f;

        // Shadow casters: the low LOD's strip, never morphing (_GrassLod.z 0), ShadowsOnly, bounded by the cast reach
        // so cascades that cannot hold a caster skip it.
        var srp = new RenderParams(_material)
        {
            camera = drawCamera,
            worldBounds = skipEmpty && anyShadow ? shadowBox : new Bounds(eye, Vector3.one * (2f * shadowReach)),
            shadowCastingMode = ShadowCastingMode.ShadowsOnly,
            receiveShadows = false,
            layer = layer,
        };

        for (int l = 0; l < (shadows ? BinCount : LodCount); l++)
        {
            if (l == FarLevel && !_meadow) continue;   // grass / thatch: the far bin stays empty
            bool shadowBin = l == ShadowBin;
            if (skipEmpty && (shadowBin ? !anyShadow : !LevelHolds(l, nearest, farthest, _settings.highLodDistance,
                    _meadow ? Mathf.Max(_settings.farLodDistance, _settings.highLodDistance) : 1e30f, lodDither, _settings.shortBladeHeight > 0f))) continue;
            int level = shadowBin ? _shadowLevel : l;
            var m = _mpb[l];
            m.SetBuffer(kBlades, _blades); m.SetBuffer(kBladeSnow, _bladeSnow);
            m.SetBuffer(kVisibleBlades, _visibleBlades);
            m.SetInt(kLodOffset, (shadowBin ? _shadowRegion : l) * _lodCapacity);
            m.SetInt(kSegments, _lodSegments[level]);
            m.SetVector(kBladeSize, bladeSize);
            m.SetVector(kFadeParams, fade);
            m.SetVector(kGrassLod, new Vector4(_settings.highLodDistance, _settings.morphRange, l == 0 ? 1f : 0f, lodDither));
            m.SetVector(kStripLod, StripLodUniform(_settings, level));
            m.SetVector(kStripLod2, StripLodUniform2(_settings, level, shadowBin));
            m.SetVector(kStripLod3, StripLodUniform3(_settings, level, shadowBin));
            m.SetVectorArray(kFlowerLod, _flLod);
            m.SetVectorArray(kFlowerLodAlt, _flLodAlt);
            m.SetFloat(kTipBias, _settings.vertexTipBias);
            m.SetVector(kGrassEye, eyeVec);
            m.SetVector(kPixelFloor, pixelFloor);
            m.SetVector(kPlanetCenter, planetCenter);
            m.SetVector(kGrassShadow, grassShadow);
            m.SetVector(kGrassLayer, layer4);
            m.SetVector(kGrassLayerTint, layerTint);
            m.SetVector(kGrassLayerDry, layerDry);
            m.SetVector(kGrassStraw, straw4);
            m.SetVector(kGrassStrawNode, strawNode);
            m.SetVectorArray(kKindShape, _kindShape);
            m.SetVectorArray(kKindKink, _kindKink);
            m.SetVectorArray(kKindHead, _kindHead);
            m.SetVector(kGrassStraw2, straw2);
            m.SetVectorArray(kKindPendant, _kindPendant);
            m.SetVectorArray(kKindPendant2, _kindPendant2);
            m.SetVectorArray(kKindPendant3, _kindPendant3);
            m.SetVector(kFlower, fl1);
            m.SetVector(kFlower2, fl2);
            m.SetVector(kFlower3, fl3);
            m.SetVectorArray(kFlowerKind, _flKind);
            m.SetVectorArray(kFlowerKind2, _flKind2);
            m.SetVectorArray(kFlowerKind3, _flKind3);
            m.SetVectorArray(kFlowerCentre, _flCentre);
            m.SetVectorArray(kFlowerAccent, _flAccent);
            m.SetVectorArray(kWeedKind, _weedKind);
            m.SetVector(kWeed, WeedUniform(_settings));
            if (shadowBin) { srp.matProps = m; Graphics.RenderPrimitivesIndexedIndirect(srp, MeshTopology.Triangles, _indices, _args, 1, l); }
            else { rp.matProps = m; Graphics.RenderPrimitivesIndexedIndirect(rp, MeshTopology.Triangles, _indices, _args, 1, l); }
        }

        PumpStats();
    }

    // How far (m, along the light's forward) a blade's shadow can travel before it reaches the ground: the blade's
    // bound pad (tallest blade + lean) over sin(sun elevation), x ShadowSweepMargin (shadows falling downhill or onto
    // ledges below travel farther than to the blade's own ground plane), capped at 2 x shadowDistance (and for a sun
    // at or below the horizon). Public for the tests.
    public const float ShadowSweepMargin = 1.5f;
    public static float ShadowSweepLength(float pad, float sinElevation, float shadowDistance)
    {
        float cap = 2f * Mathf.Max(0f, shadowDistance);
        if (sinElevation <= 1e-3f) return cap;
        return Mathf.Min(ShadowSweepMargin * pad / sinElevation, cap);
    }

    // The CPU slot test of the shadow list (CSCull repeats it per blade): within reach of the eye, and the bounds
    // swept along the shadow direction by sweep metres still touch the camera frustum (its shadow can land in view).
    // sweep 0 = distance only. Public for the tests.
    public static bool ShadowSlotVisible(Plane[] planes, Bounds b, Vector3 eye, float reach, Vector3 shadowDir, float sweep)
    {
        if (b.SqrDistance(eye) > reach * reach) return false;
        if (sweep <= 0f) return true;
        var swept = b;
        swept.Encapsulate(new Bounds(b.center + shadowDir * sweep, b.size));
        return GeometryUtility.TestPlanesAABB(planes, swept);
    }

    // The light URP casts main-light shadows from: RenderSettings.sun, else the brightest shadow-casting directional
    // light (looked up once and cached; the lab scenes do not always set the sun).
    static Light s_cachedSun;
    static int s_sunSearchFrame = -1000;
    static Light MainLight()
    {
        var rs = RenderSettings.sun;
        if (rs != null && rs.isActiveAndEnabled && rs.shadows != LightShadows.None) return rs;
        if (s_cachedSun != null && s_cachedSun.isActiveAndEnabled) return s_cachedSun;
        if (Time.frameCount - s_sunSearchFrame < 120) return null;
        s_sunSearchFrame = Time.frameCount;
        float best = -1f;
        s_cachedSun = null;
        foreach (var l in Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
        {
            if (l.type != LightType.Directional || !l.isActiveAndEnabled || l.shadows == LightShadows.None) continue;
            if (l.intensity > best) { best = l.intensity; s_cachedSun = l; }
        }
        return s_cachedSun;
    }

    // Last frame's pyramid for this camera (GrassHiZFeature), or _GrassHiZSize = 0 so CSCull skips occlusion. The
    // kernel always needs a texture bound, so the off case binds a 1x1 stand-in.
    void BindHiZ(CommandBuffer cmd, Camera cam)
    {
        SnowField.BindGrass(cmd, _cs, _kCull);      // no blades through the soft snow (Scripts/Snow)
        GrassHiZFeature.Pyramid p = null;
        bool on = _settings.occlusionCulling && occlusionEnabled && GrassHiZFeature.TryGet(cam, out p);
        HiZActive = on;
        BladeOcclusionActive = on && BladeOcclusionSetting;
        if (!on)
        {
            cmd.SetComputeTextureParam(_cs, _kCull, kGrassHiZ, Texture2D.whiteTexture);
            cmd.SetComputeTextureParam(_cs, _kSlotCull, kGrassHiZ, Texture2D.whiteTexture);
            cmd.SetComputeVectorParam(_cs, kGrassHiZSize, Vector4.zero);
            return;
        }
        cmd.SetComputeTextureParam(_cs, _kCull, kGrassHiZ, p.atlas);
        cmd.SetComputeTextureParam(_cs, _kSlotCull, kGrassHiZ, p.atlas);
        cmd.SetComputeMatrixParam(_cs, kGrassHiZViewProj, p.viewProj);
        // w: CSCull's per-blade test (bladeOcclusion); the slot test in CSSlotCull always runs with a pyramid
        cmd.SetComputeVectorParam(_cs, kGrassHiZSize, new Vector4(p.depthWidth * 0.5f, p.depthHeight * 0.5f, p.mipCount, BladeOcclusionActive ? 1f : 0f));
        cmd.SetComputeVectorArrayParam(_cs, kGrassHiZMips, p.mips);
        cmd.SetComputeVectorParam(_cs, kGrassHiZParams, new Vector4(p.reversedZ ? 1f : 0f, Mathf.Max(0f, _settings.occlusionDepthMargin), p.flipY ? 1f : 0f, _settings.bladeWidth));
        cmd.SetComputeVectorParam(_cs, kGrassHiZCamFwd, p.camForward);
    }

    // The per-draw layer uniforms (Grass.shader), shared by every bin:
    //   _GrassLayer     x wind scale, y spec scale, z olive variation, w twin second-blade height variation
    //   _GrassLayerTint linear rgb green tint x the blade colours (= the sRGB colour x the sRGB tint), a 1
    //   _GrassLayerDry  linear rgb dry straw colour, a dry fraction (0 = no blade is dry)
    // A main layer (defaults: wind/spec 1, tint white, olive/twin/dry 0) is exactly neutral: x 1, + 0, never dry.
    public static void LayerUniforms(GrassSettings s, out Vector4 layer, out Vector4 tint, out Vector4 dry)
    {
        layer = new Vector4(Mathf.Max(0f, s.layerWindScale), Mathf.Max(0f, s.layerSpecScale),
            Mathf.Clamp01(s.layerOliveVariation), Mathf.Clamp(s.layerTwinHeightVariation, 0f, 0.9f));
        Color lt = s.layerTint.linear;
        tint = new Vector4(lt.r, lt.g, lt.b, 1f);
        Color dc = s.layerDryColor.linear;
        dry = new Vector4(dc.r, dc.g, dc.b, Mathf.Clamp01(s.layerDryFraction));
    }

    void PumpStats()
    {
        if (--_readbackCooldown > 0) return;
        _readbackCooldown = 8;
        AsyncGPUReadback.Request(_counters, req =>
        {
            if (req.hasError || _counters == null || !_counters.IsValid()) return;
            var data = req.GetData<uint>();
            for (int l = 0; l < LodCount && l * 5 + 1 < data.Length; l++) VisibleCounts[l] = (int)data[l * 5 + 1];
            if (OccludedIndex < data.Length) OccludedCount = (int)data[OccludedIndex];
            if (ShadowBin * 5 + 1 < data.Length) ShadowCasterCount = (int)data[ShadowBin * 5 + 1];
        });
        bool ran = _slotCullRan;
        AsyncGPUReadback.Request(_slotCull, req =>
        {
            if (req.hasError || _slotCull == null || !_slotCull.IsValid()) return;
            if (!ran) { SlotsOccluded = 0; CulledThreadsGpu = CulledThreads; return; }   // direct dispatch: every listed slot
            var data = req.GetData<uint>();
            if (data.Length < SlotCullWords) return;
            SlotsOccluded = (int)data[SlotCullHiZ];
            CulledThreadsGpu = (int)System.Math.Min((long)data[SlotCullKept] * _capacity, int.MaxValue);
        });
    }

    // Test hook: a slot's blade count and its blade words (synchronous readback).
    public uint ReadSlotForTest(Slot slot, out uint[] bladeWords)
    {
        var count = new uint[_maxSlots];
        _slotCounts.GetData(count);
        uint n = System.Math.Min(count[slot.index], (uint)_capacity);
        bladeWords = new uint[n * (BladeStride / 4)];
        if (n > 0) _blades.GetData(bladeWords, 0, slot.bladeBase * (BladeStride / 4), bladeWords.Length);
        return n;
    }

    // Test hooks (GrassLayerTests): this instance's own GPU buffers.
    public GraphicsBuffer BladesForTest => _blades;
    public GraphicsBuffer ArgsForTest => _args;
    public GraphicsBuffer VisibleBladesForTest => _visibleBlades;

    public void Dispose()
    {
        _blades?.Dispose(); _blades = null; _bladeSnow?.Dispose(); _bladeSnow = null;
        _slotCounts?.Dispose(); _slotCounts = null;
        _slotExpected?.Dispose(); _slotExpected = null;
        _visibleSlots?.Dispose(); _visibleSlots = null;
        _slotBounds?.Dispose(); _slotBounds = null;
        _culledSlots?.Dispose(); _culledSlots = null;
        _slotCull?.Dispose(); _slotCull = null;
        _slotCullArgs?.Dispose(); _slotCullArgs = null;
        _visibleBlades?.Dispose(); _visibleBlades = null;
        _counters?.Dispose(); _counters = null;
        _args?.Dispose(); _args = null;
        _indices?.Dispose(); _indices = null;
        _cullCmd?.Release(); _cullCmd = null;
    }
}
