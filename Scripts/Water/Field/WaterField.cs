using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

// Host of the unified water field (docs/superpowers/specs/2026-12-18-unified-water-sim-design.md, sections 2b and 3):
// owns the window's WaterGrid and WaterFieldSim, builds the tiles progressively, steps the awake tiles at 50 Hz,
// puts settled tiles to sleep, holds springs and the rain hook, and answers water queries.
//
// Building. Begin(centre) sets the vertical scan band from the window's surface height range (a coarse surface scan)
// and the cave band, then builds tiles nearest-first: at most one GPU tile per frame on the main thread
// (WaterColumnsGpuBuilder: density, extraction, Manning and links stay on the GPU, nothing is read back), and BuildCpu
// on a dedicated worker thread for the rest (no GPU world, or a tile whose edits cover over kPatchMaxFraction of it).
// The GPU ignores terrain edits, so when a GPU tile lands with edit regions in its box (EditedColumnRect, read then),
// the same worker rebuilds only those columns (a patch job); they are copied in, uploaded and relinked (rect + 1), and
// the tile counts as built when that copy lands.
// A tile that is not built yet is all-invalid columns, i.e. a wall; it wakes when it arrives. BuildAllNow finishes
// every pending tile synchronously (tests, loading screens). With columnsShader's CSLink, links are computed only on
// the GPU (WaterColumnsMirror): a CPU-built tile's columns are uploaded, a GPU tile's are extracted in place; either is
// linked on the GPU (tile + 1 ring) and in flight until the ordered async copy lands in the CPU grid (the links, and a
// GPU tile's own columns); then it counts as built and wakes.
// Without the kernels, the tile is linked on the CPU and uploaded at once (WaterColumns.Link, the tests' oracle).
//
// Sleeping. Once per second of water time, CSTileActivity measures each awake tile (max |delta depth|, summed
// volume change = gain, wet border mask) and the result is read back asynchronously. Two tiles are coupled when a cell
// on their shared edge is wet (> 1 mm) and linked across it. A tile is quiet when its depths changed by less than
// sleepThreshold per second and its coupled group passes the gain test: a group holding springs must gain less than
// 1 % of its springs' total rate (a pond fills to its rim, however small the spring); a group without springs uses
// the absolute sleepGain per tile. Tiles quiet for sleepAfter seconds sleep, but an active tile (not quiet, or
// raining) keeps every awake tile coupled to it awake and wakes every sleeping tile coupled to it, transitively in
// the same pass, so a stream sleeps and wakes as a whole and is never cut by a wall. A woken tile's flux is zeroed
// (its old flux would act as inertia). A sleeping tile keeps its depth, flux and velocity, so a steady stream keeps
// rendering its flow. Springs do not keep a tile awake: they are suspended while it sleeps and resume when it wakes;
// adding or removing a spring wakes its tile at once. A spring in a tile not built yet waits for the tile.
//
// Budget. If more than maxAwakeTiles tiles are awake, the nearest maxAwakeTiles step every frame and the rest every
// second frame at 2*dt (the sim's per-tile dt scale; the face exchange and the pressure-term cap stay exact/CFL-safe).
// A per-tile debt keeps far tiles on water time when the step count varies per frame (see StepFrame).
//
// Queries. Sample reads the last readback of depth and velocity over the columns within 64 m of the viewer (one
// gather + async readback per frame). Volume/Drained/Lost/Sourced are cached per-tile sums refreshed once per second.
public sealed class WaterField : MonoBehaviour
{
    public struct WaterSample { public bool valid, sky; public float surface, depth; public Vector2 velocity; }

    [Header("Window")]
    public float windowSize = 512f, cellSize = 1f;
    [Tooltip("Scan band margins below the lowest and above the highest surface found over the window (m).")]
    public float scanBelow = 80f, scanAbove = 80f;
    [Header("Budget")]
    public int maxAwakeTiles = 50;
    public int maxStepsPerFrame = 6;
    public bool FastForward;
    public int fastStepsPerFrame = 200;
    [Header("Sleeping")]
    public float sleepThreshold = 0.002f; // m per s
    public float sleepAfter = 3f;
    [Tooltip("A tile gaining more than this many m^3 per second is not settled (a filling pond).")]
    public float sleepGain = 1e-3f;
    [Header("Shaders")]
    public ComputeShader simShader, columnsShader;
    [Tooltip("Wet ground from the field (WaterFieldWet.compute); null = by path in the Editor. Off with groundWetness = false.")]
    public ComputeShader wetnessShader;
    [Tooltip("Wet ground from the field. Also carries the caustics data (floor/surface heights): off disables caustics too.")]
    public bool groundWetness = true;
    [Tooltip("Seconds between wetness passes.")]
    public float wetnessInterval = 0.5f;
    public const string WetnessPath = "Assets/TerrainGen/Shaders/Water/Field/WaterFieldWet.compute";
    [Header("Caustics")]
    [Tooltip("Strength of the caustic light the water reflects onto rock above and beside it (overhangs, cave ceilings, walls, banks). 0 = off.")]
    public float reflectedCausticStrength = 0.6f;
    [Tooltip("Metres above the water surface by which the reflected caustics are gone.")]
    public float reflectedCausticHeight = 16f;
    [Tooltip("Metres (e-folding) the reflected caustics fade over with horizontal distance from the water (walls and banks beside it).")]
    public float reflectedCausticReach = 6f;
    [Tooltip("Water depth (m) under which no reflected caustics are cast (streams stay dark).")]
    public float causticDepthMin = WaterFieldWetness.DeepMin;
    [Tooltip("Water depth (m) from which the reflected caustics are at full weight (gour pools).")]
    public float causticDepthFull = WaterFieldWetness.DeepFull;
    [Tooltip("Strength of the lamp-lit caustics under CAVE water (the lantern's light, on the pool floor). 0 = off.")]
    public float caveUnderwaterCausticStrength = WaterFieldWetness.CaveUnderwaterStrength;
    [Tooltip("Metres of water over which the underwater caustics fade in from the waterline (shallow margins).")]
    public float underwaterCausticRamp = WaterFieldWetness.UnderwaterRamp;
    [Tooltip("Size of the reflected pattern, as a multiple of the underwater caustic tile (larger = softer).")]
    public float reflectedCausticScale = 2f;
    [Tooltip("Strength of the underwater caustics on the ground under field water (open-sky water only). 0 = off.")]
    public float underwaterCausticStrength = 1f;
    [Tooltip("Metres (e-folding) over which the underwater caustics fade with depth, after full strength down to 2.5 m: 0.8 at 4 m, 0.5 at 6 m, 0.3 at 9 m with 6. The field water's own; WaterSystem's bodies keep their causticDepthFade.")]
    public float underwaterCausticDepthFade = WaterFieldWetness.UnderwaterDepthFade;
    [Tooltip("How much faster the reflected pattern runs on fast water: 0.5 = 1.5x at 2 m/s and above.")]
    public float causticFlowSpeedup = 0.5f;
    [Tooltip("The caustic flipbook, used when no WaterSystem is in the scene (else WaterSystem's). Null = by path in the Editor.")]
    public Texture2DArray causticTexture;
    [Tooltip("Optional: TerrainDensity.compute, for GPU tile builds. Without it every tile is built on the CPU.")]
    public ComputeShader densityShader;
    [Header("Sources")]
    [Tooltip("Optional: the density to build from. Default: MCChunkManager's physics field (with edits).")]
    public DensityField field;
    [Tooltip("Optional: the camera/player for near tiles and queries. Default: Camera.main, else the window centre.")]
    public Transform viewer;
    // Optional (tests, labs): the terrain edits whose columns a GPU tile redoes on the CPU (EditedColumnRect). Default:
    // MCChunkManager.Modifications. Edit notifications (OnTerrainEdited) are not subscribed from it.
    [System.NonSerialized] public TerrainModificationSystem modifications;

    [Header("Terrain edits")]
    [Tooltip("Seconds between the first terrain edit and the rebuild of the touched columns (later edits join it).")]
    public float editDebounce = 0.2f;

    public Func<Vector3, float> RainAt;

    public const float QueryRadius = 64f;
    public const float Wet = 1e-3f;

    public static WaterField Instance { get; private set; }
    public bool Ready => _sim != null && _pendingTiles == 0;
    public int AwakeTiles => _awake.Count;
    public int TileCount => _sim != null ? _sim.TileCount : 0;
    public WaterGrid Grid => _grid;
    public WaterFieldSim Sim => _sim;
    public double Volume { get; private set; }
    public double Drained { get; private set; }
    public double Lost { get; private set; }
    public int Rebuilds { get; private set; }   // terrain-edit rebuilds applied
    public double Sourced { get; private set; }
    // GPU time of the last measured frame's field work (steps, activity, sums, gather), from a CustomSampler recorder.
    public double GpuMsPerFrame { get; private set; }
    public int StepsLastFrame { get; private set; }
    public double SimTime => _waterClock;
    public int PendingTiles => _pendingTiles;
    // Tiles whose build failed twice (walls; they do not hold Ready).
    public int FailedTiles { get; private set; }
    // Tests: the window's mirror (inject apply failures); null without the kernels.
    internal WaterColumnsMirror MirrorForTests => _mirror;
    // Tiles of this window built on the GPU (WaterColumnsGpuBuilder), and the main-thread ms of the last one.
    public int GpuTiles { get; private set; }
    public float LastGpuTileMs => _builder != null ? _builder.LastDispatchMs : 0f;
    // GPU tiles whose edited columns were redone on the CPU (patch jobs applied), and the worker ms of the last one's BuildCpu.
    public int PatchedTiles { get; private set; }
    public float LastPatchMs { get; private set; }
    // Tests: the patch job of a tile this returns true for throws on the worker (WaterColumnsGpuTests.HybridTile_PatchThrows_*).
    internal Func<int, bool> FailPatchForTests;
    // Tests: the whole-tile CPU build of a tile this returns true for throws on the worker (TileBuildThrows_*).
    internal Func<int, bool> FailTileBuildForTests;
    public Vector3 Centre => _centre;
    public int SpringCount { get { int n = 0; foreach (var sp in _springs) if (sp != null) n++; return n; } }

    // ------------------------------------------------------------------ state

    WaterGrid _grid;
    WaterFieldSim _sim;
    WaterFieldWetness _wetness;
    WaterColumnsMirror _mirror;            // null: the kernels are missing, links on the CPU
    WaterColumnsGpuBuilder _builder;       // null: no GPU tiles (no GPU world, or no mirror)
    readonly List<int> _mirrorTags = new List<int>();
    readonly HashSet<int> _mirrorFailed = new HashSet<int>();
    Exception _mirrorError;
    Action<int, Exception> _onMirrorError;
    float _wetAcc;
    CommandBuffer _cb;
    DensityField _field;
    TerrainGpuSampler _sampler;
    TerrainModificationSystem _mods;
    Vector3 _centre;
    int _tiles;

    // Failed: the tile's build or landing threw twice; it stays a wall and no longer holds Ready (TileFailed).
    enum TileState : byte { Unbuilt, InFlight, Built, Failed }
    TileState[] _state;
    byte[] _failures;     // build/landing failures per tile (one retry, then Failed)
    bool[] _cpuManning;   // a GPU tile in flight whose Manning the CPU fills in when it lands (FinishTile)
    bool[] _gpuBuilt;     // the tile's columns came from the GPU, which ignores edits: it reads the edit regions when it lands
    // A GPU tile's patch: None (not started), Running (job on the worker), Applied (columns copied in; its relink's copy
    // is in flight, and the tile is built when it lands).
    enum PatchState : byte { None, Running, Applied }
    PatchState[] _patch;
    sealed class PatchJob { public int tile; public RectInt rect; public WaterGrid scratch; public Exception error; public double ms; }
    bool[] _isAwake;
    readonly List<int> _awake = new List<int>();
    sealed class AwakeCmp : IComparer<int>
    {
        public WaterField F; public Vector3 Pos;
        public int Compare(int a, int b) => F.TileDist2(a, Pos).CompareTo(F.TileDist2(b, Pos));
    }
    AwakeCmp _awakeCmp;
    readonly List<int> _woke = new List<int>();
    float[] _quiet;
    uint[] _border;
    float[] _gainRate;    // m^3/s per tile at its last activity pass
    int[] _framesStepped;
    int _pendingTiles;

    readonly List<int> _gpuQueue = new List<int>();
    readonly ConcurrentQueue<int> _cpuTodo = new ConcurrentQueue<int>();
    // a whole tile back from the worker; error: its BuildCpu threw (the main thread routes it through TileFailed)
    struct CpuTileDone { public int tile; public Exception error; }
    readonly ConcurrentQueue<CpuTileDone> _cpuDone = new ConcurrentQueue<CpuTileDone>();
    readonly ConcurrentQueue<PatchJob> _patchTodo = new ConcurrentQueue<PatchJob>();   // served by the same worker
    readonly ConcurrentQueue<PatchJob> _patchDone = new ConcurrentQueue<PatchJob>();
    Thread _cpuThread;
    volatile bool _stop;

    // terrain edits: pending rect (columns, inclusive) coalesced while a rebuild runs, one dedicated worker thread per rebuild
    bool _editHas, _editBusy;
    int _eI0, _eJ0, _eI1, _eJ1;
    float _editDue;
    Thread _editThread;
    volatile bool _editDone;
    WaterGrid _editScratch;
    RectInt _editRect;
    Exception _editExc;
    double _editLost;   // m^3 of water that an edit buried with no layer above it; counted in Lost
    TerrainModificationSystem _subMods;
    Action<Bounds, bool> _onRegion;

    ComputeBuffer _bAwake, _bReset, _bGather;
    CustomSampler _gpuSampler;
    Recorder _gpuRec;
    uint[] _ids;
    float[] _scale;

    // cell = -1: pending, its tile is not built yet (resolved in Integrate).
    sealed class Spring { public int cell, tile, simId = -1; public float rate; public Vector3 pos; }
    readonly List<Spring> _springs = new List<Spring>();

    float _acc;
    double _waterClock, _lastPass;
    int[] _owed;          // substeps (of dt) each awake tile is behind the water clock
    double[] _waterTime;  // water seconds each tile has been stepped (diagnostics, tests)

    // async readbacks; _gen invalidates requests made before a synchronous pass or a new Begin
    int _gen;
    struct Pending { public bool on; public int gen; public AsyncGPUReadbackRequest a, b, c; public int[] tiles; public double span, spring; public RectInt rect; }
    Pending _act, _sums, _gather, _probe;
    RectInt _gRect;   // columns of the last gather readback
    Vector4[] _gData;
    bool _gValid;
    float _queriedAt = float.NegativeInfinity;   // realtimeSinceStartup of the last Sample / TryGetWaterSurface

    // The column probe (final review Important 2): a gather of at most ProbeMaxSide^2 columns around the columns
    // SampleColumn was asked for since the last one was recorded (grown by ProbeRing), read back asynchronously. A caller
    // that needs a column or two every frame (the underwater view) asks it, so it does not keep the 129 x 129 query
    // gather (~1 MB per frame) alive. Same layout as the gather: ((j - r.y) * r.width + (i - r.x)) * Layers + l.
    public const int ProbeRing = 2, ProbeMaxSide = 16;
    const float kProbeIdleSeconds = 0.25f;   // no ask for this long: the probe's data is dropped (it would go stale)
    ComputeBuffer _bProbe;
    Vector4[] _pData;
    RectInt _pRect;   // columns of the last probe readback
    bool _pValid, _pHas;
    int _pI0, _pJ0, _pI1, _pJ1;   // columns asked for since the last probe was recorded (inclusive)
    float _pAskedAt = float.NegativeInfinity;
    // Probe dispatches recorded by Tick (counter for tests and measurements).
    public int ProbeRequests { get; private set; }

    // The point query (player-ripple-lookup): callers that need a handful of scattered points (the player's ripple
    // contact, creature wakes, cave drips, edit ripples) ask single cell-layers; Tick gathers up to
    // WaterPointQueries.MaxBatch of them per batch with CSPoints (CSGather's float4 per point) and reads that back
    // asynchronously, 16 B a point, <= 4 KB a batch, up to WaterPointQueries.Slots batches in flight (each slot has its own
    // buffers, never refilled while its readback is pending). Every-frame asks go first. Answers lag 1-3 frames (more
    // when both slots are busy) and are kept KeepSeconds.
    readonly WaterPointQueries _pts = new WaterPointQueries();
    readonly ComputeBuffer[] _bPtCells = new ComputeBuffer[WaterPointQueries.Slots], _bPts = new ComputeBuffer[WaterPointQueries.Slots];
    readonly uint[][] _ptIds = NewPointIds();
    readonly Vector4[] _ptVals = new Vector4[WaterPointQueries.MaxBatch];
    readonly int[] _ptN = new int[WaterPointQueries.Slots];
    readonly Pending[] _points = new Pending[WaterPointQueries.Slots];
    static uint[][] NewPointIds()
    {
        var a = new uint[WaterPointQueries.Slots][];
        for (int k = 0; k < a.Length; k++) a[k] = new uint[WaterPointQueries.MaxBatch];
        return a;
    }
    void AbandonPoints() { for (int k = 0; k < _points.Length; k++) _points[k].on = false; }
    // How the point query is asked: None (PeekPoint: never), IfUnknown (only without a landed answer: a polling scan of
    // dry things), Refresh (always: the answer is renewed while asked), EveryFrame (always, served before the others:
    // the player's contact).
    public enum PointAsk { None, IfUnknown, Refresh, EveryFrame }
    // Point asks dropped because the queue was full (debug readout; should stay 0).
    public int PointAsksDropped => _pts.Dropped;
    // Point batches recorded by Tick, and the points they carried (counters for tests and measurements).
    public int PointRequests { get; private set; }
    public int PointsRequested { get; private set; }
    // Bytes of query readbacks (the gather, the column probe and the point batches) requested so far (measurements).
    public long QueryBytesRequested { get; private set; }
    internal WaterPointQueries PointsForTests => _pts;

    // An edit ripple (WaterFieldRipples.EmitForEdit) that found no water data yet: retried for kEditRippleSeconds while
    // the points it asked land (the edit itself is applied editDebounce later, so the answers are still pre-edit).
    const float kEditRippleSeconds = 0.3f;
    Bounds _editRipple;
    float _editRippleAt = float.NegativeInfinity;

    [Tooltip("Query data (the 129 x 129 column gather and its ~1 MB readback) is only refreshed per frame while Sample / TryGetWaterSurface was called within this many seconds.")]
    public float gatherIdleSeconds = 2f;
    [Tooltip("Gather every frame whether anyone asks or not (tests, tools).")]
    public bool alwaysGather;
    // Gather dispatches recorded by Tick (counter for tests and measurements).
    public int GatherRequests { get; private set; }

    // ------------------------------------------------------------------ lifecycle

    void Update()
    {
        if (_sim != null) Tick(Time.deltaTime);
    }

    void OnDisable() => End();
    void OnDestroy() => End();

    public void Begin(Vector3 centre)
    {
        End();
        if (simShader == null) { Debug.LogWarning("[WaterField] no simShader"); return; }
        var mcm = MCChunkManager.Instance;
        _field = field != null ? field : (mcm != null ? mcm.PhysicsField : null);
        if (_field == null) { Debug.LogWarning("[WaterField] no density field"); return; }
        DensityField gpuBase = _field is ModifiedDensityField m ? m.source : _field;
        _mods = null;
        if (field == null && mcm != null)
        {
            _subMods = mcm.Modifications;
            if (_subMods != null) { _onRegion = (b, physics) => { if (physics) OnTerrainEdited(b); }; _subMods.RegionModified += _onRegion; }
        }
        if (densityShader != null && columnsShader != null && TerrainGpuSampler.SupportsCompute)
        {
            _sampler = new TerrainGpuSampler(densityShader);
            _sampler.RefreshWorldParams(gpuBase);
            if (!_sampler.IsWorldGpuCapable) { _sampler.Dispose(); _sampler = null; }
            else _mods = modifications != null ? modifications : (mcm != null ? mcm.Modifications : null);   // GPU tiles patch these
        }

        float cell = Mathf.Max(0.25f, cellSize);
        int n = Mathf.Max(1, Mathf.CeilToInt(windowSize / cell / WaterColumnsGpu.TileSize)) * WaterColumnsGpu.TileSize;
        _centre = centre;
        ScanBand(centre, n, cell, gpuBase, out float lo, out float hi);
        var origin = new Vector3(Mathf.Floor(centre.x / cell) * cell - n / 2 * cell, lo,
                                 Mathf.Floor(centre.z / cell) * cell - n / 2 * cell);
        _grid = new WaterGrid(origin, n, cell, hi);
        _sim = new WaterFieldSim(simShader, _grid, uploadGrid: false) { Dt = 0.02f * cell };
        _cb = new CommandBuffer { name = "WaterField" };
        if (columnsShader != null)
        {
            _mirror = new WaterColumnsMirror(columnsShader);
            if (!_mirror.Available) { _mirror.Dispose(); _mirror = null; }
        }
        if (_sampler != null && _mirror != null)
        {
            _builder = new WaterColumnsGpuBuilder(columnsShader, _sim, _mirror);
            if (!_builder.Available) { _builder.Dispose(); _builder = null; }
        }
        GpuTiles = 0; FailedTiles = 0; PatchedTiles = 0; LastPatchMs = 0f;
        _tiles = _sim.Tiles;
        int T = _sim.TileCount;
        _state = new TileState[T]; _failures = new byte[T]; _cpuManning = new bool[T]; _isAwake = new bool[T]; _quiet = new float[T]; _border = new uint[T];
        _gpuBuilt = new bool[T]; _patch = new PatchState[T];
        _framesStepped = new int[T]; _ids = new uint[T]; _scale = new float[T];
        _owed = new int[T]; _waterTime = new double[T]; _gainRate = new float[T];
        _bAwake = new ComputeBuffer(T, 4); _bReset = new ComputeBuffer(T, 4);
        int side = Mathf.Min(n, 2 * Mathf.CeilToInt(QueryRadius / cell) + 1);
        _bGather = new ComputeBuffer(side * side * WaterColumns.Layers, 16);
        _gData = new Vector4[side * side * WaterColumns.Layers];
        _bProbe = new ComputeBuffer(ProbeMaxSide * ProbeMaxSide * WaterColumns.Layers, 16);
        _pData = new Vector4[ProbeMaxSide * ProbeMaxSide * WaterColumns.Layers];
        for (int k = 0; k < WaterPointQueries.Slots; k++)
        {
            _bPtCells[k] = new ComputeBuffer(WaterPointQueries.MaxBatch, 4);
            _bPts[k] = new ComputeBuffer(WaterPointQueries.MaxBatch, 16);
        }
        _pts.Clear();
        _pendingTiles = T;
        _waterClock = _lastPass = 0; _acc = 0; _gen++;

        var order = new List<int>(T);
        for (int t = 0; t < T; t++) order.Add(t);
        order.Sort((a, b) => TileDist2(a, centre).CompareTo(TileDist2(b, centre)));
        // every tile to the GPU (an edited one patches its edited columns when it lands), except one whose edits already
        // cover over kPatchMaxFraction of it: its GPU build would be thrown away
        foreach (int t in order)
        {
            if (_builder != null && !(EditedRect(t, out _, out bool full) && full)) _gpuQueue.Add(t);
            else _cpuTodo.Enqueue(t);
        }
        EnsureCpuWorker();
        Instance = this;
        Debug.Log($"[WaterField] Begin: {n}x{n} columns ({T} tiles), cell {cell} m, scan {lo:F0}..{hi:F0} m, " +
                  $"{_gpuQueue.Count} GPU / {T - _gpuQueue.Count} CPU tiles");
    }

    public void End()
    {
        _stop = true;
        if (_cpuThread != null) { _cpuThread.Join(); _cpuThread = null; }
        _stop = false; lock (_cpuLock) _cpuRunning = false;
        if (_editThread != null) { _editThread.Join(); _editThread = null; }
        _editBusy = _editHas = false; _editDone = false; _editScratch = null; _editExc = null; _editLost = 0; Rebuilds = 0;
        if (_subMods != null && _onRegion != null) _subMods.RegionModified -= _onRegion;
        _subMods = null; _onRegion = null;
        while (_cpuTodo.TryDequeue(out _)) { }
        while (_cpuDone.TryDequeue(out _)) { }
        while (_patchTodo.TryDequeue(out _)) { }
        while (_patchDone.TryDequeue(out _)) { }
        _gpuQueue.Clear(); _awake.Clear(); _woke.Clear(); _springs.Clear();
        _wetness?.Dispose(); _wetness = null; _wetAcc = 0f;
        _mirror?.Dispose(); _mirror = null; _mirrorTags.Clear();
        _builder?.Dispose(); _builder = null;
        _sim?.Dispose(); _sim = null;
        _sampler?.Dispose(); _sampler = null;
        _bAwake?.Release(); _bReset?.Release(); _bGather?.Release(); _bProbe?.Release();
        _bAwake = _bReset = _bGather = _bProbe = null;
        for (int k = 0; k < WaterPointQueries.Slots; k++) { _bPtCells[k]?.Release(); _bPts[k]?.Release(); _bPtCells[k] = _bPts[k] = null; }
        _cb?.Release(); _cb = null;
        _queriedAt = _pAskedAt = _editRippleAt = float.NegativeInfinity;
        _grid = null; _gValid = _pValid = _pHas = false; _act.on = _sums.on = _gather.on = _probe.on = false;
        AbandonPoints(); _pts.Clear();
        _pendingTiles = 0;
        Volume = Drained = Lost = Sourced = 0;
        if (Instance == this) Instance = null;
    }

    // Vertical band: the surface's height range over the window (9 x 9 downward scans) minus scanBelow / plus
    // scanAbove, lowered to the cave band's floor when the world has caves.
    void ScanBand(Vector3 centre, int n, float cell, DensityField gpuBase, out float lo, out float hi)
    {
        float sBot, sTop;
        if (_field.TryGetHeightBounds(out float mn, out float mx)) { sBot = mn - 2f; sTop = mx + 2f; }
        else { sBot = centre.y - 512f; sTop = centre.y + 512f; }
        int count = Mathf.Clamp(Mathf.CeilToInt(sTop - sBot) + 1, 2, 4096);
        float step = (sTop - sBot) / (count - 1);
        var col = new float[count];
        float iso = _field.isoLevel, half = n * cell * 0.5f;
        float surfMin = float.PositiveInfinity, surfMax = float.NegativeInfinity;
        for (int b = 0; b < 9; b++)
            for (int a = 0; a < 9; a++)
            {
                float x = centre.x - half + (a + 0.5f) * (2f * half / 9f), z = centre.z - half + (b + 0.5f) * (2f * half / 9f);
                _field.SampleGrid(new Vector3(x, sBot, z), 1, count, 1, step, col);
                for (int k = count - 2; k >= 0; k--)
                {
                    float d0 = col[k] - iso, d1 = col[k + 1] - iso;
                    if (d0 > 0f && d1 <= 0f)
                    {
                        float y = sBot + (k + d0 / (d0 - d1)) * step;
                        surfMin = Mathf.Min(surfMin, y); surfMax = Mathf.Max(surfMax, y);
                        break;
                    }
                }
            }
        if (surfMin > surfMax) surfMin = surfMax = centre.y;
        lo = surfMin - scanBelow; hi = surfMax + scanAbove;
        var net = gpuBase is BiomeDensityField bf ? bf.CaveNetworkOrNull() : null;
        if (net != null) lo = Mathf.Min(lo, net.BandLow - 4f);
    }

    float TileDist2(int t, Vector3 p)
    {
        float ts = WaterColumnsGpu.TileSize * _grid.Cell;
        float cx = _grid.Origin.x + (t % _tiles + 0.5f) * ts - p.x, cz = _grid.Origin.z + (t / _tiles + 0.5f) * ts - p.z;
        return cx * cx + cz * cz;
    }

    Vector3 ViewerPos()
    {
        if (viewer != null) return viewer.position;
        var cam = Camera.main;
        return cam != null ? cam.transform.position : _centre;
    }

    // ------------------------------------------------------------------ tile building

    // The worker's "queues empty -> exit" and EnsureCpuWorker's "a queue non-empty -> start a worker unless one runs"
    // meet under _cpuLock, so a tile or patch enqueued while the worker is leaving always gets a (new) worker.
    // The worker serves patch jobs first (small, and each holds a tile that is otherwise done), then whole tiles.
    readonly object _cpuLock = new object();
    bool _cpuRunning;

    void EnsureCpuWorker()
    {
        lock (_cpuLock)
        {
            if (_cpuRunning || (_cpuTodo.IsEmpty && _patchTodo.IsEmpty)) return;
            _cpuRunning = true;
            var grid = _grid; var f = _field; var failPatch = FailPatchForTests; var failTile = FailTileBuildForTests;
            _cpuThread = new Thread(() =>
            {
                for (;;)
                {
                    int t = -1; PatchJob job = null;
                    lock (_cpuLock)
                    {
                        if (_stop || (!_patchTodo.TryDequeue(out job) && !_cpuTodo.TryDequeue(out t))) { _cpuRunning = false; return; }
                    }
                    if (job != null)
                    {
                        // the tile's edited columns from the modified field, into the job's scratch (PatchDone copies them in)
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        try
                        {
                            if (failPatch != null && failPatch(job.tile)) throw new InvalidOperationException("test: patch failure");
                            job.scratch.BuildCpu(f, 0, 0, job.rect.width - 1, job.rect.height - 1, 6, false);
                        }
                        catch (Exception e) { job.error = e; }   // reported on the main thread (PatchDone -> TileFailed)
                        job.ms = sw.Elapsed.TotalMilliseconds;
                        _patchDone.Enqueue(job);
                        continue;
                    }
                    Exception err = null;
                    try
                    {
                        if (failTile != null && failTile(t)) throw new InvalidOperationException("test: tile build failure");
                        int s = WaterColumnsGpu.TileSize;
                        grid.BuildCpu(f, (t % _tiles) * s, (t / _tiles) * s, (t % _tiles) * s + s - 1, (t / _tiles) * s + s - 1, 6, false);
                    }
                    catch (Exception e) { err = e; }   // reported on the main thread (TileFailed: retried once, then a wall)
                    _cpuDone.Enqueue(new CpuTileDone { tile = t, error = err });
                }
            }) { IsBackground = true, Name = "WaterField.build" };
            _cpuThread.Start();
        }
    }

    void PumpBuilds(int gpuBudget)
    {
        while (gpuBudget-- > 0 && _gpuQueue.Count > 0)
        {
            int t = _gpuQueue[0];
            _gpuQueue.RemoveAt(0);
            if (_state[t] != TileState.Unbuilt) continue;
            if (_builder != null && _builder.Dispatch(_sampler, _grid, t % _tiles, t / _tiles, _field, out bool cpuManning))
            {
                // the columns are in the sim's buffers already; the tile lands with its mirror request (FinishTile)
                _cpuManning[t] = cpuManning;
                _gpuBuilt[t] = true;
                _state[t] = TileState.InFlight;
                GpuTiles++;
            }
            else { _cpuTodo.Enqueue(t); EnsureCpuWorker(); }
        }
        while (_cpuDone.TryDequeue(out CpuTileDone d)) CpuTileLanded(d);
        while (_patchDone.TryDequeue(out PatchJob job)) PatchDone(job);
        if (_mirror != null)
        {
            bool any = false;
            while (_mirror.TryApplyNext(_grid, out int t, out Exception e))
            {
                any = true;
                if (t < 0) { if (e != null) Debug.LogError("[WaterField] mirror copy failed: " + e); continue; }
                if (e != null) TileFailed(t, e); else LandTile(t);
            }
            if (any) _sim.MarkRainDirty();
        }
        EnsureCpuWorker();
    }

    void IntegrateSafe(int t)
    {
        try { Integrate(t, true); }
        catch (Exception e) { TileFailed(t, e); }
    }

    // A whole tile back from the worker: a build that threw goes through TileFailed (as a patch job's does), not on
    // into Integrate with partial columns.
    void CpuTileLanded(CpuTileDone d)
    {
        if (d.error != null) TileFailed(d.tile, d.error);
        else IntegrateSafe(d.tile);
    }

    void LandTile(int t)
    {
        try { FinishTile(t); }
        catch (Exception e) { TileFailed(t, e); }
    }

    // A tile whose build, mirror copy or landing threw. Not yet built (a throw after Built changes nothing): the first
    // time it is logged and built again on the CPU worker; the second time it is logged and marked Failed, so it stays a
    // wall but no longer holds Ready (nor, through Ready, the terrain edits).
    void TileFailed(int t, Exception e)
    {
        if (_state[t] == TileState.Built || _state[t] == TileState.Failed) { Debug.LogError($"[WaterField] tile {t}: {e}"); return; }
        _cpuManning[t] = false;
        _gpuBuilt[t] = false; _patch[t] = PatchState.None;   // the retry builds the whole tile from the modified field
        if (++_failures[t] < 2)
        {
            Debug.LogError($"[WaterField] tile {t} failed to build, retrying on the CPU: {e}");
            _state[t] = TileState.Unbuilt;
            _gpuQueue.Remove(t);
            _cpuTodo.Enqueue(t);
            EnsureCpuWorker();
            return;
        }
        Debug.LogError($"[WaterField] tile {t} failed to build twice; it stays a wall: {e}");
        _state[t] = TileState.Failed;
        _pendingTiles--;
        FailedTiles++;
        MakeWall(t);
    }

    // A Failed tile's columns become invalid on the CPU and the GPU, and the tile + 1 ring is relinked, so no neighbour
    // keeps a link (and a flux) into cells that are never stepped. With the mirror, the relink is copied back in order.
    void MakeWall(int t)
    {
        int s = WaterColumnsGpu.TileSize, i0 = (t % _tiles) * s, j0 = (t / _tiles) * s, L = WaterColumns.Layers, n = _grid.N;
        for (int j = j0; j < j0 + s; j++)
            for (int i = i0; i < i0 + s; i++)
            {
                int gc = j * n + i;
                for (int l = 0; l < L; l++) { int k = gc * L + l; _grid.Floor[k] = 0f; _grid.Ceil[k] = 0f; _grid.Flags[k] = 0u; _grid.Links[k] = 0xffffffffu; }
                _grid.Manning[gc] = 0f; _grid.RawCounts[gc] = 0;
            }
        try
        {
            var grown = new RectInt(i0 - 1, j0 - 1, s + 2, s + 2);
            if (_mirror != null)
            {
                _sim.Upload(i0, j0, i0 + s - 1, j0 + s - 1, links: false);
                _mirror.Link(_sim, grown);
                _mirror.Request(_sim, null, grown, default, -1);
            }
            else
            {
                WaterColumns.Link(_grid, i0 - 1, j0 - 1, i0 + s, j0 + s);
                _sim.Upload(i0 - 1, j0 - 1, i0 + s, j0 + s);
            }
        }
        catch (Exception x) { Debug.LogError($"[WaterField] tile {t}: could not wall it off: {x}"); }
    }

    // Waits for every pending mirror copy, in order, and finishes the tiles they belong to.
    void ApplyMirrorNow()
    {
        if (_mirror == null || _mirror.Pending == 0) return;
        _mirrorTags.Clear();
        _mirrorFailed.Clear();
        _mirror.ApplyAllNow(_grid, _mirrorTags, _onMirrorError ??= (t, e) =>
        {
            if (t >= 0) _mirrorFailed.Add(t); else Debug.LogError("[WaterField] mirror copy failed: " + e);
            _mirrorError = e;
        });
        foreach (int t in _mirrorTags)
        {
            if (t < 0) continue;
            if (_mirrorFailed.Contains(t)) TileFailed(t, _mirrorError); else LandTile(t);
        }
        _mirrorTags.Clear(); _mirrorFailed.Clear(); _mirrorError = null;
        _sim.MarkRainDirty();
    }

    // Finishes every pending tile now (blocking).
    public void BuildAllNow()
    {
        if (_sim == null) return;
        PumpBuilds(int.MaxValue);
        for (;;)   // a failed tile is queued again once (TileFailed), so this ends
        {
            if (_cpuThread != null) { _cpuThread.Join(); _cpuThread = null; }
            while (_cpuDone.TryDequeue(out CpuTileDone d)) CpuTileLanded(d);
            while (_patchDone.TryDequeue(out PatchJob job)) PatchDone(job);
            ApplyMirrorNow();
            // a retry or a patch queued above may already be on a new worker (_cpuThread set again); a wall's relink or a
            // patch's copy is pending
            if (_cpuThread == null && _cpuTodo.IsEmpty && _cpuDone.IsEmpty && _patchTodo.IsEmpty && _patchDone.IsEmpty
                && _gpuQueue.Count == 0 && (_mirror == null || _mirror.Pending == 0)) break;
            PumpBuilds(int.MaxValue);
        }
        PumpEdits(true);
    }

    // A tile whose columns are in the CPU grid. GPU links: upload the tile only (never the ring, so a neighbour still in
    // flight keeps its GPU state), link the tile + 1 ring on the GPU and request the ordered copy back; the tile is in
    // flight until it lands (FinishTile). CPU links: relink tile + ring here (relink), upload it, and finish now.
    void Integrate(int t, bool relink)
    {
        if (_state[t] != TileState.Unbuilt) return;
        int s = WaterColumnsGpu.TileSize, i0 = (t % _tiles) * s, j0 = (t / _tiles) * s;
        if (_mirror != null)
        {
            _sim.Upload(i0, j0, i0 + s - 1, j0 + s - 1, links: false);
            var grown = new RectInt(i0 - 1, j0 - 1, s + 2, s + 2);
            _mirror.Link(_sim, grown);
            _mirror.Request(_sim, null, grown, default, t);
            _state[t] = TileState.InFlight;
            return;
        }
        if (relink) WaterColumns.Link(_grid, i0 - 1, j0 - 1, i0 + s, j0 + s);
        _sim.Upload(i0 - 1, j0 - 1, i0 + s, j0 + s);
        LandTile(t);
    }

    // The tile's data is on the GPU and in the CPU grid: it counts as built, its springs resolve, it and its neighbours wake.
    // A GPU tile that could not weigh its biomes on the GPU gets its Manning from the CPU field here, and uploads it.
    // A GPU tile with edit regions in its box does not count as built yet: its edited columns are redone first (StartPatch),
    // and it lands again, built, when the patch's copy does.
    void FinishTile(int t)
    {
        if (_state[t] == TileState.Built) return;
        if (_cpuManning[t])
        {
            _cpuManning[t] = false;
            int s = WaterColumnsGpu.TileSize, i0 = (t % _tiles) * s, j0 = (t / _tiles) * s;
            WaterColumnsGpu.CpuManning(_grid, _field, new RectInt(i0, j0, s, s));
            _sim.Upload(i0, j0, i0 + s - 1, j0 + s - 1, links: false);
        }
        if (_gpuBuilt[t] && _patch[t] == PatchState.None && StartPatch(t)) return;
        _gpuBuilt[t] = false; _patch[t] = PatchState.None;
        _state[t] = TileState.Built;
        _pendingTiles--;
        ResolvePendingSprings(t);
        Wake(t);
        for (int d = 0; d < 4; d++) { int u = Neighbour(t, d); if (u >= 0) Wake(u); }
    }

    // Tile t's edited columns (EditedColumnRect against _mods); full: they cover over kPatchMaxFraction of the tile.
    bool EditedRect(int t, out RectInt rect, out bool full)
    {
        full = false;
        if (!WaterColumnsGpu.EditedColumnRect(_mods, _grid, t % _tiles, t / _tiles, out rect)) return false;
        full = WaterColumnsGpu.PatchTooLarge(rect, WaterColumnsGpu.TileRect(_grid.N, t % _tiles, t / _tiles));
        return true;
    }

    // A GPU tile landing: true when it is not built yet because edits touch it. Its edited columns go to the CPU worker as
    // a patch job (PatchDone), or, over kPatchMaxFraction of the tile, the whole tile goes to the worker's tile queue
    // (BuildCpu, then Integrate, as a CPU tile).
    bool StartPatch(int t)
    {
        if (!EditedRect(t, out RectInt r, out bool full)) return false;
        if (full)
        {
            _gpuBuilt[t] = false;
            _state[t] = TileState.Unbuilt;
            _cpuTodo.Enqueue(t);
        }
        else
        {
            _patch[t] = PatchState.Running;
            _patchTodo.Enqueue(new PatchJob { tile = t, rect = r, scratch = WaterColumnsGpu.RectScratch(_grid, r) });
        }
        EnsureCpuWorker();
        return true;
    }

    // A patch job back from the worker (main thread): its columns go into the rect of the CPU grid, the rect is uploaded,
    // linked grown by 1 on the GPU (neighbouring columns link into it) and copied back in FIFO order (links only; the CPU
    // holds the columns). The tile lands, built, with that copy (FinishTile). A job that threw, or a throw here, goes
    // through TileFailed (retried once as a whole CPU tile), so the tile is never stranded in flight.
    void PatchDone(PatchJob job)
    {
        int t = job.tile;
        if (_state == null || t < 0 || t >= _state.Length || _state[t] != TileState.InFlight || _patch[t] != PatchState.Running) return;
        LastPatchMs = (float)job.ms;
        if (job.error != null) { TileFailed(t, job.error); return; }
        try
        {
            var r = job.rect;
            WaterColumnsGpu.CopyRect(job.scratch, _grid, r);
            _sim.Upload(r.x, r.y, r.xMax - 1, r.yMax - 1, links: false);
            var grown = new RectInt(r.x - 1, r.y - 1, r.width + 2, r.height + 2);
            _mirror.Link(_sim, grown);
            _patch[t] = PatchState.Applied;
            _mirror.Request(_sim, null, grown, default, t);
            PatchedTiles++;
        }
        catch (Exception e) { TileFailed(t, e); }
    }

    // ------------------------------------------------------------------ terrain edits

    // A terrain edit with these world bounds: the touched columns + 1 ring are rebuilt from the density field on a worker
    // (BuildCpu, so edits are seen; the GPU sampler ignores them) editDebounce seconds after the first edit; edits that
    // arrive meanwhile, or while a rebuild runs, coalesce into one pending rectangle. On the main thread the old water is
    // remapped onto the new layers (volume kept), the rectangle is relinked and uploaded, and the touched tiles and
    // their neighbours wake (the activity pass then wakes whatever they are coupled to).
    public void OnTerrainEdited(Bounds b)
    {
        if (_sim == null) return;
        // the dig disturbs the water it touches; without data for it yet, retried from Tick as the asked points land (a
        // retry still waiting keeps its edit: the two are merged)
        if (!WaterFieldRipples.EmitForEdit(this, b))
        {
            if (_editRippleAt > float.NegativeInfinity) _editRipple.Encapsulate(b); else _editRipple = b;
            _editRippleAt = Time.realtimeSinceStartup;
        }
        float c = _grid.Cell;
        int i0 = Mathf.FloorToInt((b.min.x - _grid.Origin.x) / c) - 1, i1 = Mathf.FloorToInt((b.max.x - _grid.Origin.x) / c) + 1;
        int j0 = Mathf.FloorToInt((b.min.z - _grid.Origin.z) / c) - 1, j1 = Mathf.FloorToInt((b.max.z - _grid.Origin.z) / c) + 1;
        i0 = Mathf.Max(0, i0); j0 = Mathf.Max(0, j0); i1 = Mathf.Min(_grid.N - 1, i1); j1 = Mathf.Min(_grid.N - 1, j1);
        if (i1 < i0 || j1 < j0) return;
        if (!_editHas) { _eI0 = i0; _eJ0 = j0; _eI1 = i1; _eJ1 = j1; _editHas = true; _editDue = Time.realtimeSinceStartup + editDebounce; }
        else { _eI0 = Mathf.Min(_eI0, i0); _eJ0 = Mathf.Min(_eJ0, j0); _eI1 = Mathf.Max(_eI1, i1); _eJ1 = Mathf.Max(_eJ1, j1); }
    }

    // force: start the pending rebuild now and wait for every rebuild (tests, loading screens).
    void PumpEdits(bool force)
    {
        for (;;)
        {
            if (_editBusy)
            {
                if (!_editDone) { if (!force) return; _editThread.Join(); }
                FinishEdit();
            }
            // not while a tile is still to be built: one built from the unedited field would stay stale (waits, rect kept)
            if (_editHas && (force || (_pendingTiles == 0 && Time.realtimeSinceStartup >= _editDue))) StartEdit();
            else return;
        }
    }

    void StartEdit()
    {
        var r = new RectInt(_eI0, _eJ0, _eI1 - _eI0 + 1, _eJ1 - _eJ0 + 1);
        _editHas = false;
        // a GPU tile still queued or in flight stays on the GPU: it reads the edit regions when it lands (StartPatch)
        var sc = WaterColumnsGpu.RectScratch(_grid, r);
        _editScratch = sc; _editRect = r; _editExc = null; _editDone = false; _editBusy = true;
        var f = _field; int w = r.width, h = r.height;
        _editThread = new Thread(() =>
        {
            try { sc.BuildCpu(f, 0, 0, w - 1, h - 1, 6, false); }
            catch (Exception e) { _editExc = e; }   // reported on the main thread (FinishEdit)
            _editDone = true;
        }) { IsBackground = true, Name = "WaterField.edit" };
        _editThread.Start();
    }

    void FinishEdit()
    {
        _editBusy = false;
        if (_editThread != null) { _editThread.Join(); _editThread = null; }
        var sc = _editScratch; _editScratch = null;
        if (_editExc != null) { Debug.LogError("[WaterField] terrain edit rebuild failed, columns left as they were: " + _editExc); _editExc = null; return; }
        if (_sim == null || sc == null) return;
        ApplyEdit(sc, _editRect);
        Rebuilds++;
    }

    const float LayerTol = 0.05f;

    // Old layers' water -> new layers of the same column. A layer whose interval contains the old water surface takes it;
    // else the one containing the old floor; else (the layer vanished into rock) the nearest new layer above; else it is
    // booked as Lost. Layers that map to the same new layer add up, so volume is kept.
    static int TargetLayer(WaterGrid g, int dst, float oldFloor, float surface)
    {
        int best = -1; float bestFloor = float.NegativeInfinity;
        for (int pass = 0; pass < 2 && best < 0; pass++)
        {
            float y = pass == 0 ? surface : oldFloor;
            for (int l = 0; l < WaterColumns.Layers; l++)
            {
                int k = dst + l;
                if ((g.Flags[k] & WaterColumns.FlagValid) == 0) continue;
                if (y >= g.Floor[k] - LayerTol && y <= g.Ceil[k] + LayerTol && g.Floor[k] > bestFloor) { bestFloor = g.Floor[k]; best = l; }
            }
        }
        if (best >= 0) return best;
        float lowestAbove = float.PositiveInfinity;
        for (int l = 0; l < WaterColumns.Layers; l++)
        {
            int k = dst + l;
            if ((g.Flags[k] & WaterColumns.FlagValid) == 0) continue;
            if (g.Floor[k] >= oldFloor && g.Floor[k] < lowestAbove) { lowestAbove = g.Floor[k]; best = l; }
        }
        return best;
    }

    void ApplyEdit(WaterGrid sc, RectInt r)
    {
        ApplyMirrorNow();   // nothing may land on the CPU grid after the edit's own columns (normally none pending)
        var g = _grid; int L = WaterColumns.Layers, s = WaterColumnsGpu.TileSize;
        var old = _sim.ReadDepthRect(r);               // rect-local: ((j - r.y) * r.width + (i - r.x)) * L + l
        var nd = new float[old.Length];
        double lostDepth = 0;
        int tI0 = int.MaxValue, tJ0 = int.MaxValue, tI1 = -1, tJ1 = -1;
        for (int j = r.y; j < r.yMax; j++)
            for (int i = r.x; i < r.xMax; i++)
            {
                int ti = i / s, tj = j / s;
                if (_state[tj * _tiles + ti] != TileState.Built)   // cannot happen (edits wait for the builds); defensive: keep the water
                {
                    int rk = ((j - r.y) * r.width + (i - r.x)) * L;
                    for (int l = 0; l < L; l++) nd[rk + l] = old[rk + l];
                    continue;
                }
                tI0 = Mathf.Min(tI0, ti); tI1 = Mathf.Max(tI1, ti); tJ0 = Mathf.Min(tJ0, tj); tJ1 = Mathf.Max(tJ1, tj);
                int dst = g.Index(i, j, 0), src = sc.Index(i - r.x, j - r.y, 0);
                int rl = ((j - r.y) * r.width + (i - r.x)) * L;
                for (int l = 0; l < L; l++)
                {
                    float d = old[rl + l];
                    if (!(d > 0f)) continue;
                    int target = -1;
                    if ((g.Flags[dst + l] & WaterColumns.FlagValid) != 0)
                    {
                        float fl = g.Floor[dst + l];
                        float surface = fl + Mathf.Min(d, g.Ceil[dst + l] - fl);
                        // search the new column (scratch indices)
                        target = TargetLayer(sc, src, fl, surface);
                    }
                    if (target < 0) lostDepth += d; else nd[rl + target] += d;
                }
                for (int l = 0; l < L; l++)
                {
                    g.Floor[dst + l] = sc.Floor[src + l]; g.Ceil[dst + l] = sc.Ceil[src + l]; g.Flags[dst + l] = sc.Flags[src + l];
                }
                g.RawCounts[j * g.N + i] = sc.RawCounts[(j - r.y) * sc.N + (i - r.x)];
                g.Manning[j * g.N + i] = sc.Manning[(j - r.y) * sc.N + (i - r.x)];
            }
        if (_mirror != null)
        {
            // links on the GPU, copied back at once (blocking, but rect-sized; every tile is built by now). Relinked grown
            // by 1: r's outer ring is rebuilt too, and where it was GPU-built its floors can differ in the low bits, which
            // can flip a neighbour's link into it
            var grown = new RectInt(r.x - 1, r.y - 1, r.width + 2, r.height + 2);
            _sim.Upload(r.x, r.y, r.xMax - 1, r.yMax - 1, links: false);
            _mirror.Link(_sim, grown);
            _mirror.Request(_sim, null, grown, default, -1);
            ApplyMirrorNow();
        }
        else
        {
            WaterColumns.Link(g, r.x - 1, r.y - 1, r.xMax, r.yMax);
            _sim.Upload(r.x - 1, r.y - 1, r.xMax, r.yMax);
        }
        _sim.UploadDepthRect(nd, r);
        _editLost += lostDepth * g.Cell * g.Cell;
        // drop in-flight async results: a pre-edit activity snapshot must not put the woken tiles back to sleep. The query
        // data too: its depths are indexed by the old layers, and Peek/Sample would pair them with the new geometry
        // (callers hold their last answer through HasQueryData / HasColumnData / HasPointData until the next readback lands)
        _gen++; _act.on = _sums.on = _gather.on = _probe.on = false;
        _gValid = _pValid = false;
        AbandonPoints(); _pts.Clear();
        if (tI1 < 0) return;
        for (int tj = tJ0; tj <= tJ1; tj++)
            for (int ti = tI0; ti <= tI1; ti++)
            {
                int t = tj * _tiles + ti;
                Wake(t);
                for (int d = 0; d < 4; d++) { int u = Neighbour(t, d); if (u >= 0) Wake(u); }
            }
    }

    // Tile in direction d (0 +x, 1 -x, 2 +z, 3 -z), or -1.
    int Neighbour(int t, int d)
    {
        int ti = t % _tiles, tj = t / _tiles;
        ti += d == 0 ? 1 : d == 1 ? -1 : 0; tj += d == 2 ? 1 : d == 3 ? -1 : 0;
        return ti < 0 || tj < 0 || ti >= _tiles || tj >= _tiles ? -1 : tj * _tiles + ti;
    }

    // ------------------------------------------------------------------ awake / asleep

    public bool IsTileAwake(int tile) => _isAwake != null && tile >= 0 && tile < _isAwake.Length && _isAwake[tile];
    public int FramesStepped(int tile) => _framesStepped != null && tile >= 0 && tile < _framesStepped.Length ? _framesStepped[tile] : 0;
    public double TileWaterTime(int tile) => _waterTime != null && tile >= 0 && tile < _waterTime.Length ? _waterTime[tile] : 0;

    public int TileOf(Vector3 p)
    {
        if (_grid == null) return -1;
        int i = Mathf.FloorToInt((p.x - _grid.Origin.x) / _grid.Cell), j = Mathf.FloorToInt((p.z - _grid.Origin.z) / _grid.Cell);
        if (i < 0 || j < 0 || i >= _grid.N || j >= _grid.N) return -1;
        return (j / WaterColumnsGpu.TileSize) * _tiles + i / WaterColumnsGpu.TileSize;
    }

    void Wake(int t)
    {
        if (_state[t] != TileState.Built) return;
        _quiet[t] = 0f;
        if (_isAwake[t]) return;
        _isAwake[t] = true;
        _awake.Add(t);
        _woke.Add(t);
        _owed[t] = 0;   // time asleep is not owed: the tile was settled
        _gainRate[t] = 0f;
        foreach (var sp in _springs)
            if (sp != null && sp.tile == t && sp.cell >= 0 && sp.simId < 0) sp.simId = _sim.AddSource(sp.cell, sp.rate);
    }

    void Sleep(int t)
    {
        if (!_isAwake[t]) return;
        _isAwake[t] = false;
        _awake.Remove(t);
        _woke.Remove(t);
        // Springs do not keep a tile awake: a settled tile's spring is suspended (its steady outflow is already in the
        // frozen state) and resumes when the tile wakes (brief + controller ruling).
        foreach (var sp in _springs)
            if (sp != null && sp.tile == t && sp.simId >= 0) { _sim.RemoveSource(sp.simId); sp.simId = -1; }
    }

    bool Coupled(int t, int d, int u) => (_border[t] & (1u << d)) != 0 || (_border[u] & (1u << (d ^ 1))) != 0;

    // One activity pass: tiles = the awake list the pass measured, span = water seconds it covers.
    // Quiet = depths changed less than sleepThreshold per second AND the gain test passes. The gain test is per coupled
    // group of awake tiles: a group holding springs is settled only when its total gain is under 1 % of its springs'
    // total rate (a pond fills to its rim, however small the spring); a group without springs uses the absolute
    // sleepGain per tile. Then active tiles keep every awake tile coupled to them awake and wake every sleeping tile
    // coupled to them, transitively, in this same pass.
    void ProcessActivity(float[] act, float[] gain, uint[] border, int[] tiles, double span)
    {
        int T = _sim.TileCount;
        float thr = sleepThreshold * (float)span;
        var measured = new bool[T];
        foreach (int t in tiles)
        {
            _border[t] = border[t];
            if (_isAwake[t]) { measured[t] = true; _gainRate[t] = gain[t] / (float)Math.Max(span, 1e-6); }
        }

        // coupled groups of awake tiles
        var group = new int[T];
        for (int t = 0; t < T; t++) group[t] = -1;
        var members = new List<int>();
        var stack = new Stack<int>();
        int g = 0;
        foreach (int seed in _awake)
        {
            if (group[seed] >= 0) continue;
            members.Clear();
            group[seed] = g; stack.Push(seed);
            while (stack.Count > 0)
            {
                int t = stack.Pop();
                members.Add(t);
                for (int d = 0; d < 4; d++)
                {
                    int u = Neighbour(t, d);
                    if (u < 0 || group[u] >= 0 || !_isAwake[u] || !Coupled(t, d, u)) continue;
                    group[u] = g; stack.Push(u);
                }
            }
            double springRate = 0, groupGain = 0;
            foreach (int t in members) { springRate += SpringRateIn(t); groupGain += _gainRate[t]; }
            foreach (int t in members)
            {
                if (!measured[t]) continue;
                bool gainOk = springRate > 0 ? groupGain < 0.01 * springRate : _gainRate[t] < sleepGain;
                _quiet[t] = act[t] < thr && gainOk ? _quiet[t] + (float)span : 0f;
            }
            g++;
        }

        // Rain: Step refreshes the rain map every second of water time while anything steps; refresh here only
        // when nothing stepped during this pass.
        bool raining = RainAt != null;
        if (raining && tiles.Length == 0) _sim.RefreshRainNow();
        var active = new bool[T];
        var queue = new Queue<int>();
        for (int t = 0; t < T; t++)
        {
            if (_state[t] != TileState.Built) continue;
            bool rain = raining && _sim.TileRaining(t);
            if (!_isAwake[t] && rain) Wake(t);
            if (_isAwake[t] && (_quiet[t] < sleepAfter || rain)) { active[t] = true; queue.Enqueue(t); }
        }
        while (queue.Count > 0)
        {
            int t = queue.Dequeue();
            for (int d = 0; d < 4; d++)
            {
                int u = Neighbour(t, d);
                if (u < 0 || active[u] || _state[u] != TileState.Built || !Coupled(t, d, u)) continue;
                if (!_isAwake[u]) Wake(u);
                active[u] = true;
                queue.Enqueue(u);
            }
        }
        for (int k = _awake.Count - 1; k >= 0; k--)
        {
            int t = _awake[k];
            if (!active[t]) Sleep(t);
        }
    }

    double SpringRateIn(int t)
    {
        double r = 0;
        foreach (var sp in _springs) if (sp != null && sp.tile == t && sp.simId >= 0) r += sp.rate;
        return r;
    }

    // ------------------------------------------------------------------ start lakes

    // True once FillBasin has put water in (labs prefill their lakes after Ready).
    public bool Prefilled { get; private set; }
    public event Action PrefilledChanged;

    // Floods from the cell-layer at `seed` across links (both ways, see Adjacent) to every connected cell-layer with
    // floor < level, and sets its depth to level - floor (never lowering existing water): in a cell-layer under rock below
    // the level that is past its ceiling, the pressure head the sim's own rest state stores there (head = floor + depth,
    // uncapped: WaterFieldSim.compute's ceiling rule). Filled only to the ceiling, those cells drew the lake down until
    // their heads matched it (a Cavernic hall: 0.36 m, the pockets in the Editor 0.14-0.70 m within 70 s; round 2 of
    // .superpowers/sdd/water-look-fixes/lake-fill-report.md). Drawn surfaces and queries clamp to the ceiling. The level is the
    // design's unless the water would really leave the basin (2026-12-19, bug 1 "lakes too shallow"):
    //  1. Holds? A priority flood from the seed (keyed on the highest floor along the path) looks for a way out below
    //     the level: a drain cell (the window's edge, the scan's bottom) or a cell outside the design's box (maxRadius: its half side; the
    //     labs' lake pours also call a flood that reaches the box a leak, WaterCaveLakes.Pour). None: the design level
    //     is filled whole, every sub-basin and pothole of the lake included.
    //  2. Leaks: the level is capped 0.02 m under the spill: the way out found in 1, or a rim found first - a crest
    //     within RimBand under the requested level with a pocket behind it that is deep (> SpillDepth under the crest)
    //     or itself leaks. That is the gour pools' case: the 1 m field samples their rims a few cm to 0.3 m under the
    //     design level, and the next pool down is a separate basin, not more lake.
    // Cells in unbuilt tiles are skipped (no spill there). Drain cells are not filled. Works on built tiles only (call
    // after Ready). The added volume is booked as sourced so the mass balance holds; the touched tiles are woken.
    // Returns m^3 added; LastFill has the diagnostics.
    public double FillBasin(Vector3 seed, float level) => FillBasin(seed, level, out _, float.PositiveInfinity);
    public double FillBasin(Vector3 seed, float level, float maxRadius) => FillBasin(seed, level, out _, maxRadius);

    // What the last FillBasin did: the requested level, the lowest way out below it (= requested when it holds), the
    // level filled to, where the cap was found (the spill cell's centre at its floor), the start cell-layer, m^3 added.
    // skipped: why nothing was looked at (the seed outside the window, its tile not built, no open cell under the level
    // at it); null when the basin was searched (holds / escape / used are then meaningful).
    public struct FillReport
    {
        public float requested, escape, used;
        public bool holds;
        public string skipped;
        public Vector3 spillAt, start;
        public int startCell;
        public double added;
    }
    public FillReport LastFill { get; private set; }
    bool[] _fillSeen;                                        // pooled FillBasin visited set; cleared via the list below
    readonly List<int> _fillSeenSet = new List<int>();

    // A crest is a rim (stage 2) only within RimBand under the requested level: the 1 m field's gour rims sit p10 0.30 m
    // under their design level (gour_leak.py), and a ridge deeper under the lake's surface than that is the lake's own.
    const float RimBand = 0.4f;

    // As above; usedLevel is the level actually filled to (the requested level, or the spill minus 0.02 when lower).
    // maxRadius is the design's box: HALF THE SIDE of an axis-aligned square round the seed, as the callers mean it
    // (CaveLab passes WaterCaveLakes.Request.boxSize / 2, Pour's lattice; WaterLab a radius the square contains). Cells
    // outside it are neither searched nor filled; reaching one below the level is a way out. (It was a circle of that
    // radius: a hall whose corners lie past the inscribed circle leaked at its own floor and was capped under it, and
    // whole lakes stayed empty - .superpowers/sdd/water-look-fixes/lake-fill-report.md.)
    public double FillBasin(Vector3 seed, float level, out float usedLevel, float maxRadius = float.PositiveInfinity)
    {
        usedLevel = level;
        LastFill = new FillReport { requested = level, escape = level, used = level, startCell = -1, skipped = "no sim" };
        if (_sim == null) return 0;
        int t0 = TileOf(seed);
        if (t0 < 0 || _state[t0] != TileState.Built)
        {
            LastFill = new FillReport { requested = level, escape = level, used = level, startCell = -1, skipped = t0 < 0 ? "outside the window" : "its tile is not built" };
            return 0;
        }
        int start = CellFor(seed);
        var g = _grid; int L = WaterColumns.Layers, n = g.N, ts = WaterColumnsGpu.TileSize;
        if (start < 0 || !(g.Floor[start] < level))
        {
            // the seed sits on an island or a crescent lake's centroid (above the water, or in rock): take the lowest valid cell-layer below the level in
            // the 5 x 5 columns around it (within 3 m under the seed's height, so a cave below is not picked)
            int si = Mathf.FloorToInt((seed.x - g.Origin.x) / g.Cell), sj = Mathf.FloorToInt((seed.z - g.Origin.z) / g.Cell), best = -1;
            for (int dj = -2; dj <= 2; dj++)
                for (int di = -2; di <= 2; di++)
                {
                    int ci = si + di, cj = sj + dj;
                    if (ci < 0 || cj < 0 || ci >= n || cj >= n || _state[(cj / ts) * _tiles + ci / ts] != TileState.Built) continue;
                    for (int l = 0; l < L; l++)
                    {
                        int k = (cj * n + ci) * L + l;
                        if ((g.Flags[k] & WaterColumns.FlagValid) == 0 || !(g.Floor[k] < level) || g.Floor[k] < seed.y - 3f) continue;
                        if (best < 0 || g.Floor[k] < g.Floor[best]) best = k;
                    }
                }
            if (best < 0)
            {
                LastFill = new FillReport { requested = level, escape = level, used = level, startCell = -1, skipped = "no open cell under the level at the seed" };
                return 0;
            }
            start = best;
        }
        bool Within(int ni, int nj)
        {
            if (float.IsPositiveInfinity(maxRadius)) return true;
            float dx = g.Origin.x + (ni + 0.5f) * g.Cell - seed.x, dz = g.Origin.z + (nj + 0.5f) * g.Cell - seed.z;
            return Mathf.Abs(dx) <= maxRadius && Mathf.Abs(dz) <= maxRadius;
        }
        var rep = new FillReport { requested = level, startCell = start, start = CellCentre(start) };
        float escape = SpillHeight(start, level, Within, 0f, out int escAt);
        rep.escape = escape;
        rep.holds = !(escape < level);
        if (!rep.holds)
        {
            float spill = SpillHeight(start, level, Within, RimBand, out int spillAt);
            rep.spillAt = CellCentre(spillAt);
            level = spill - 0.02f;
        }
        usedLevel = rep.used = level;
        LastFill = rep;
        if (!(g.Floor[start] < level)) return 0;
        // Phase 1: the flood walks geometry only (no depth read) and collects (cell-layer, target depth) for the cells it fills.
        if (_fillSeen == null || _fillSeen.Length < _sim.Count) _fillSeen = new bool[_sim.Count];
        var seen = _fillSeen; var seenSet = _fillSeenSet; seenSet.Clear();
        var stack = new Stack<int>();
        var touched = new HashSet<int>();
        var adj = new List<(int nb, int ni, int nj)>(8);
        var fills = new List<(int idx, float target)>();
        stack.Push(start); seen[start] = true; seenSet.Add(start);
        double added = 0;
        int i0 = n, j0 = n, i1 = -1, j1 = -1;
        float area = g.Cell * g.Cell;
        while (stack.Count > 0)
        {
            int idx = stack.Pop();
            uint fl = g.Flags[idx];
            int col = idx / L, i = col % n, j = col / n;
            if ((fl & WaterColumns.FlagValid) != 0 && (fl & WaterColumns.FlagDrain) == 0)
            {
                fills.Add((idx, level - g.Floor[idx]));   // past the ceiling: the pressure head (see above)
                i0 = Mathf.Min(i0, i); i1 = Mathf.Max(i1, i); j0 = Mathf.Min(j0, j); j1 = Mathf.Max(j1, j);
            }
            if ((fl & WaterColumns.FlagValid) == 0) continue;
            Adjacent(idx, adj);
            foreach (var (nb, ni, nj) in adj)
            {
                if (_state[(nj / ts) * _tiles + ni / ts] != TileState.Built) continue;
                if (seen[nb] || !(g.Floor[nb] < level) || !Within(ni, nj)) continue;
                seen[nb] = true; seenSet.Add(nb); stack.Push(nb);
            }
        }
        foreach (int k in seenSet) seen[k] = false;
        seenSet.Clear();
        if (i1 < 0) { LastFill = rep; return 0; }
        // Phase 2: read the depth of the flood's bounding rect only, raise it, and write back just the rect that changed.
        var rr = new RectInt(i0, j0, i1 - i0 + 1, j1 - j0 + 1);
        var depth = _sim.ReadDepthRect(rr);
        int ci0 = n, cj0 = n, ci1 = -1, cj1 = -1;
        foreach (var (idx, target) in fills)
        {
            int col = idx / L, i = col % n, j = col / n;
            int k = ((j - rr.y) * rr.width + (i - rr.x)) * L + idx % L;
            if (!(target > depth[k])) continue;
            added += (target - depth[k]) * area;
            depth[k] = target;
            touched.Add((j / ts) * _tiles + i / ts);
            ci0 = Mathf.Min(ci0, i); ci1 = Mathf.Max(ci1, i); cj0 = Mathf.Min(cj0, j); cj1 = Mathf.Max(cj1, j);
        }
        rep.added = added;
        LastFill = rep;
        if (ci1 < 0) return 0;
        var up = new RectInt(ci0, cj0, ci1 - ci0 + 1, cj1 - cj0 + 1);
        if (up.width == rr.width && up.height == rr.height) _sim.UploadDepthRect(depth, rr);
        else
        {
            var sub = new float[up.width * up.height * L];
            for (int j = up.y; j < up.yMax; j++)
                System.Array.Copy(depth, ((j - rr.y) * rr.width + (up.x - rr.x)) * L, sub, (j - up.y) * up.width * L, up.width * L);
            _sim.UploadDepthRect(sub, up);
        }
        _sim.BookSourced(added);
        Sourced += added;
        AbandonPoints(); _pts.DropFlights(); _pts.ClearAnswers();   // pre-fill point answers would say "dry" a while
        foreach (int t in touched) { Wake(t); for (int d = 0; d < 4; d++) { int u = Neighbour(t, d); if (u >= 0) Wake(u); } }
        Prefilled = true;
        PrefilledChanged?.Invoke();
        return added;
    }

    // The centre of cell-layer idx's column at its floor (diagnostics); zero for -1.
    Vector3 CellCentre(int idx)
    {
        if (idx < 0) return Vector3.zero;
        var g = _grid; int col = idx / WaterColumns.Layers;
        return new Vector3(g.Origin.x + (col % g.N + 0.5f) * g.Cell, g.Floor[idx], g.Origin.z + (col / g.N + 0.5f) * g.Cell);
    }

    // The valid cell-layers water at idx can share a face with: per direction, the layer idx links to, and every layer
    // of that neighbour column whose own link points back at idx. Links are not symmetric: a tall layer (a lake column,
    // floor to roof) links to ONE layer of a column with two facing it - the one under a submerged ledge (floor within
    // StepUp) - and the layer over the ledge reaches the lake only through its own link. A flood that follows forward
    // links only never reaches the ledge's top (2026-12-19, bug 2). Off-grid neighbours are left out; unbuilt tiles are
    // the caller's to skip.
    void Adjacent(int idx, List<(int nb, int ni, int nj)> adj)
    {
        adj.Clear();
        var g = _grid; int L = WaterColumns.Layers, n = g.N;
        int col = idx / L, i = col % n, j = col / n, l = idx % L;
        uint links = g.Links[idx];
        for (int d = 0; d < 4; d++)
        {
            int ni = i + (d == 0 ? 1 : d == 1 ? -1 : 0), nj = j + (d == 2 ? 1 : d == 3 ? -1 : 0);
            if (ni < 0 || nj < 0 || ni >= n || nj >= n) continue;
            int nl = (int)((links >> (d * 8)) & 255u), back = d ^ 1;
            for (int k = 0; k < L; k++)
            {
                int nb = (nj * n + ni) * L + k;
                if ((g.Flags[nb] & WaterColumns.FlagValid) == 0) continue;
                if (k != nl && (int)((g.Links[nb] >> (back * 8)) & 255u) != l) continue;
                adj.Add((nb, ni, nj));
            }
        }
    }

    // A pocket below a crest is the lake's own (a pothole) unless it is a way out: it reaches a drain cell, a cell past
    // the box (`within`) below w, or a floor more than SpillDepth under the water level w. 0.2 m is deeper than the
    // roughness of a floor the 1 m field samples (gour lips, rock-block relief, pits of a few cm to ~10 cm), and
    // shallower than any real step down to another basin. Visits the unvisited connected cells with floor < w from
    // `from` (inside `within`); if it does not spill, they are marked seen and returned in `pocket`. A region over
    // 50000 cells counts as a spill (it is open terrain).
    const float SpillDepth = 0.2f;
    bool PocketSpills(int from, float w, HashSet<int> seen, Func<int, int, bool> within, List<int> pocket)
    {
        var g = _grid; int ts = WaterColumnsGpu.TileSize;
        var local = new HashSet<int> { from };
        var stack = new Stack<int>(); stack.Push(from);
        var adj = new List<(int nb, int ni, int nj)>(8);
        while (stack.Count > 0)
        {
            int idx = stack.Pop();
            uint fl = g.Flags[idx];
            if ((fl & WaterColumns.FlagDrain) != 0 || g.Floor[idx] < w - SpillDepth || local.Count > 50000) return true;
            pocket.Add(idx);
            Adjacent(idx, adj);
            foreach (var (nb, ni, nj) in adj)
            {
                if (_state[(nj / ts) * _tiles + ni / ts] != TileState.Built) continue;
                if (seen.Contains(nb) || !(g.Floor[nb] < w)) continue;
                if (!within(ni, nj)) return true;
                if (!local.Add(nb)) continue;
                stack.Push(nb);
            }
        }
        foreach (int c in pocket) seen.Add(c);
        return false;
    }

    // The height at which water poured at cell-layer `start` first leaves its basin, or `cap` if it does not below
    // cap: a priority flood in rim order, keyed on w = the highest floor along the path from the seed (ties: lower
    // floor first). It ends, returning w, at the first drain cell popped or the first cell past the box (`within`)
    // reached below cap (its key: max(w, its floor)). With rimBand > 0 it also ends at a crest (a cell whose floor is w)
    // within rimBand under cap that has an unvisited neighbour clearly lower than it whose pocket spills (PocketSpills):
    // past that rim the water runs down into another basin. spillAt: the cell where it ended (-1: none). Cells in
    // unbuilt tiles or off the grid are not ways out.
    float SpillHeight(int start, float cap, Func<int, int, bool> within, float rimBand, out int spillAt)
    {
        spillAt = -1;
        var g = _grid; int ts = WaterColumnsGpu.TileSize;
        var seen = new HashSet<int>();
        var outside = new HashSet<int>();
        var heap = new SortedSet<(float w, float floor, int idx)>();
        var adj = new List<(int nb, int ni, int nj)>(8);
        heap.Add((g.Floor[start], g.Floor[start], start)); seen.Add(start);
        while (heap.Count > 0)
        {
            var top = heap.Min; heap.Remove(top);
            if (top.w >= cap) return cap;
            if (top.idx < 0) { spillAt = ~top.idx; return top.w; }   // past the box
            int idx = top.idx;
            uint fl = g.Flags[idx];
            if ((fl & WaterColumns.FlagValid) == 0) continue;
            if ((fl & WaterColumns.FlagDrain) != 0) { spillAt = idx; return top.w; }
            bool crest = rimBand > 0f && idx != start && g.Floor[idx] >= top.w - 1e-4f && top.w >= cap - rimBand;
            Adjacent(idx, adj);
            foreach (var (nb, ni, nj) in adj)
            {
                if (_state[(nj / ts) * _tiles + ni / ts] != TileState.Built) continue;
                if (!within(ni, nj))
                {
                    if (g.Floor[nb] < cap && outside.Add(nb)) heap.Add((Mathf.Max(top.w, g.Floor[nb]), g.Floor[nb], ~nb));
                    continue;
                }
                if (seen.Contains(nb)) continue;
                if (crest && g.Floor[nb] < g.Floor[idx] - 0.01f)
                {
                    // downhill past a crest just under the design surface: a spill if the lower region drains, leaves the
                    // box or is clearly deeper than the crest; a shallow pocket is part of our own lake, flood it at this
                    // level and carry on
                    var pocket = new List<int>();
                    if (PocketSpills(nb, top.w, seen, within, pocket)) { spillAt = idx; return top.w; }
                    foreach (int pc in pocket) heap.Add((top.w, g.Floor[pc], pc));
                    continue;
                }
                seen.Add(nb);
                heap.Add((Mathf.Max(top.w, g.Floor[nb]), g.Floor[nb], nb));
            }
        }
        return cap;
    }

    // ------------------------------------------------------------------ springs

    // A steady source of `rate` m^3/s at the open-air cell-layer containing p (the layer whose floor is the highest at
    // or below p.y + 1, with p under its ceiling). -1 if not begun, outside the window, in rock, the rate is not a
    // positive number, or all WaterFieldSim.MaxSources slots are taken. A spring in a tile that is not built yet is
    // kept pending and gets a valid id; it starts when the tile arrives, or is dropped with one warning if the point
    // turns out to be in rock.
    public int AddSpring(Vector3 p, float rate)
    {
        if (_sim == null || !(rate > 0f) || float.IsInfinity(rate)) return -1;
        int t = TileOf(p);
        if (t < 0) return -1;
        int idx = -1;
        if (_state[t] == TileState.Built && (idx = CellFor(p)) < 0) return -1;
        int id = _springs.IndexOf(null);
        if (id < 0)
        {
            int used = 0;
            foreach (var s in _springs) if (s != null) used++;
            if (used >= WaterFieldSim.MaxSources) return -1;
            id = _springs.Count; _springs.Add(null);
        }
        var sp = new Spring { cell = idx, tile = t, rate = rate, pos = p };
        _springs[id] = sp;
        if (idx < 0) return id;   // pending
        if (_isAwake[t]) { sp.simId = _sim.AddSource(idx, rate); _quiet[t] = 0f; }
        else Wake(t);
        if (sp.simId < 0) { _springs[id] = null; return -1; }
        return id;
    }

    // The cell-layer index for a spring at p, or -1 (outside, in rock, above the layer's ceiling).
    int CellFor(Vector3 p)
    {
        int l = _grid.CellLayerAt(p);
        if (l < 0) return -1;
        int i = Mathf.FloorToInt((p.x - _grid.Origin.x) / _grid.Cell), j = Mathf.FloorToInt((p.z - _grid.Origin.z) / _grid.Cell);
        int idx = _grid.Index(i, j, l);
        return p.y > _grid.Ceil[idx] ? -1 : idx;
    }

    void ResolvePendingSprings(int t)
    {
        for (int id = 0; id < _springs.Count; id++)
        {
            var sp = _springs[id];
            if (sp == null || sp.tile != t || sp.cell >= 0) continue;
            sp.cell = CellFor(sp.pos);
            if (sp.cell < 0)
            {
                Debug.LogWarning($"[WaterField] spring {id} at {sp.pos} is in rock now that its tile is built; dropped");
                _springs[id] = null;
            }
        }
    }

    public bool IsSpringPending(int id) => id >= 0 && id < _springs.Count && _springs[id] != null && _springs[id].cell < 0;

    public void RemoveSpring(int id)
    {
        if (_sim == null || id < 0 || id >= _springs.Count || _springs[id] == null) return;
        var sp = _springs[id];
        if (sp.simId >= 0) _sim.RemoveSource(sp.simId);
        _springs[id] = null;
        if (sp.cell >= 0) Wake(sp.tile);
    }

    // ------------------------------------------------------------------ stepping

    // One wetness pass (also called by Tick every wetnessInterval s): dt = seconds since the last one (the drying).
    public void UpdateWetnessNow(float dt)
    {
        _wetAcc = 0f;
        if (_sim == null || _grid == null) return;
#if UNITY_EDITOR
        if (wetnessShader == null) wetnessShader = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(WetnessPath);
#endif
        if (wetnessShader == null) return;
        _wetness ??= new WaterFieldWetness(wetnessShader);
        _wetness.Run(_sim, _grid, dt);
    }

    public WaterFieldWetness Wetness => _wetness;

    // The caustic globals (Task F; WaterFieldWetness.PublishCaustics): every frame, the flipbook's clock runs on.
    public void PublishCausticsNow()
    {
#if UNITY_EDITOR
        if (causticTexture == null) causticTexture = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2DArray>(WaterSystem.CausticTexturePath);
#endif
        WaterFieldWetness.PublishCaustics(reflectedCausticStrength, reflectedCausticHeight, reflectedCausticReach,
                                          reflectedCausticScale, underwaterCausticStrength, causticFlowSpeedup, causticTexture,
                                          causticDepthMin, causticDepthFull, underwaterCausticRamp, caveUnderwaterCausticStrength, HasCaveLayers(),
                                          underwaterCausticDepthFade);
    }

    // Any valid non-sky (cave) layer in the grid: gates the shaders' cave-underwater caustics. Rescanned once a second.
    bool _hasCave = true; float _caveScanAt = -1f;
    bool HasCaveLayers()
    {
        if (_grid == null) return false;
        if (Time.unscaledTime < _caveScanAt) return _hasCave;
        _caveScanAt = Time.unscaledTime + 1f;
        var fl = _grid.Flags; bool any = false;
        for (int i = 0; i < fl.Length && !any; i++) any = (fl[i] & (WaterColumns.FlagValid | WaterColumns.FlagSky)) == WaterColumns.FlagValid;
        return _hasCave = any;
    }

    public void Tick(float dt)
    {
        if (_sim == null) return;
        _sim.RainAt = RainAt;
        PumpBuilds(1);
        PumpEdits(false);
        PollReadbacks();
        if (_editRippleAt > float.NegativeInfinity)
        {
            if (Time.realtimeSinceStartup - _editRippleAt > kEditRippleSeconds || WaterFieldRipples.EmitForEdit(this, _editRipple))
                _editRippleAt = float.NegativeInfinity;
        }

        int steps;
        if (FastForward) steps = Mathf.Max(0, fastStepsPerFrame);
        else
        {
            _acc += Mathf.Max(0f, dt);
            steps = Mathf.FloorToInt(_acc / _sim.Dt);
            if (steps > maxStepsPerFrame) { steps = maxStepsPerFrame; _acc = 0f; }   // drop the backlog
            else _acc -= steps * _sim.Dt;
        }

        _cb.Clear();
        if (_gpuSampler == null)
        {
            _gpuSampler = CustomSampler.Create("WaterField.GPU", true);
            _gpuRec = _gpuSampler.GetRecorder();
            _gpuRec.enabled = true;
        }
        if (_gpuRec.isValid && _gpuRec.gpuElapsedNanoseconds > 0) GpuMsPerFrame = _gpuRec.gpuElapsedNanoseconds / 1e6;
        StepsLastFrame = steps;
        _cb.BeginSample(_gpuSampler);
        StepFrame(steps, true);
        bool pass = _waterClock - _lastPass >= 1.0 - 1e-6 && !_act.on;
        int[] measured = null; double span = 0;
        if (pass) measured = RecordActivity(out span);
        if (pass) _sim.MeasureSums(_cb);
        bool gather = !_gather.on && (alwaysGather || Time.realtimeSinceStartup - _queriedAt < gatherIdleSeconds);
        if (!gather && !_gather.on) _gValid = false;   // nobody asked lately: query data would go stale, so Sample says invalid
        if (gather) GatherRequests++;
        RectInt gRect = gather ? RecordGather() : default;
        bool probe = !_probe.on && _pHas;
        if (!_probe.on && !_pHas && Time.realtimeSinceStartup - _pAskedAt > kProbeIdleSeconds) _pValid = false;
        RectInt pRect = probe ? RecordProbe() : default;
        for (int k = 0; k < WaterPointQueries.Slots; k++)
        {
            int np = _ptN[k] = _points[k].on ? 0 : _pts.TakeBatch(k, _ptIds[k]);
            if (np <= 0) continue;
            _cb.SetBufferData(_bPtCells[k], _ptIds[k], 0, 0, np);
            _sim.GatherPoints(_cb, _bPtCells[k], np, _bPts[k]);
            PointRequests++; PointsRequested += np;
        }
        _cb.EndSample(_gpuSampler);
        Graphics.ExecuteCommandBuffer(_cb);
        _wetAcc += Mathf.Max(0f, dt);
        if (groundWetness && _wetAcc >= wetnessInterval) UpdateWetnessNow(_wetAcc);
        if (_wetness != null) PublishCausticsNow();

        if (pass)
        {
            _act = new Pending
            {
                on = true, gen = _gen, tiles = measured, span = span,
                a = AsyncGPUReadback.Request(_sim.TileActivityBuffer),
                b = AsyncGPUReadback.Request(_sim.TileGainBuffer),
                c = AsyncGPUReadback.Request(_sim.TileBorderBuffer),
            };
            _sums = new Pending { on = true, gen = _gen, spring = _sim.SpringSourced, a = AsyncGPUReadback.Request(_sim.TileSumsBuffer) };
        }
        if (gather)
        {
            _gather = new Pending { on = true, gen = _gen, rect = gRect, a = AsyncGPUReadback.Request(_bGather) };
            QueryBytesRequested += (long)_bGather.count * 16;
        }
        if (probe)
        {
            int bytes = pRect.width * pRect.height * WaterColumns.Layers * 16;
            _probe = new Pending { on = true, gen = _gen, rect = pRect, a = AsyncGPUReadback.Request(_bProbe, bytes, 0) };
            QueryBytesRequested += bytes;
        }
        for (int k = 0; k < WaterPointQueries.Slots; k++)
        {
            if (_ptN[k] <= 0) continue;
            _points[k] = new Pending { on = true, gen = _gen, a = AsyncGPUReadback.Request(_bPts[k], _ptN[k] * 16, 0) };
            QueryBytesRequested += _ptN[k] * 16;
        }
    }

    // Records `steps` substeps over the awake tiles into _cb. budget: apply the maxAwakeTiles half rate.
    // Every awake tile is owed the frame's substeps (_owed, in dt). A tile owed at least 2*steps steps this frame at
    // 2*dt (pays 2*steps); otherwise a near tile steps at dt and a far tile waits. With a constant step count far
    // tiles step every second frame; with a varying count they still keep water time: the debt stays below
    // 3*maxStepsPerFrame substeps and is paid back exactly, so rain and springs in far tiles are never short.
    void StepFrame(int steps, bool budget)
    {
        if (steps <= 0) return;
        _waterClock += steps * (double)_sim.Dt;
        if (_awake.Count == 0) return;
        if (_woke.Count > 0)
        {
            for (int k = 0; k < _woke.Count; k++) _ids[k] = (uint)_woke[k];
            _cb.SetBufferData(_bReset, _ids, 0, 0, _woke.Count);
            _sim.ResetFlux(_cb, _bReset, _woke.Count);
            _woke.Clear();
        }
        var vp = ViewerPos();
        _awakeCmp ??= new AwakeCmp { F = this };
        _awakeCmp.Pos = vp;
        _awake.Sort(_awakeCmp);
        Array.Clear(_scale, 0, _scale.Length);
        int near = budget ? Mathf.Max(1, maxAwakeTiles) : int.MaxValue, count = 0;
        for (int k = 0; k < _awake.Count; k++)
        {
            int t = _awake[k];
            _owed[t] += steps;
            int sc = _owed[t] >= 2 * steps ? 2 : k < near ? 1 : 0;
            if (sc == 0) continue;
            _owed[t] -= sc * steps;
            _scale[t] = sc;
            _framesStepped[t]++;
            _waterTime[t] += sc * steps * (double)_sim.Dt;
            _ids[count++] = (uint)t;
        }
        _cb.SetBufferData(_bAwake, _ids, 0, 0, count);
        _sim.Step(_cb, steps, _bAwake, count, _scale);
    }

    int[] RecordActivity(out double span)
    {
        span = _waterClock - _lastPass;
        _lastPass = _waterClock;
        var tiles = _awake.ToArray();
        if (tiles.Length > 0)
        {
            for (int k = 0; k < tiles.Length; k++) _ids[k] = (uint)tiles[k];
            _cb.SetBufferData(_bAwake, _ids, 0, 0, tiles.Length);
            _sim.MeasureActivity(_cb, _bAwake, tiles.Length);
        }
        return tiles;
    }

    RectInt RecordGather()
    {
        var vp = ViewerPos();
        float c = _grid.Cell;
        int side = Mathf.Min(_grid.N, 2 * Mathf.CeilToInt(QueryRadius / c) + 1);
        int i0 = Mathf.Clamp(Mathf.FloorToInt((vp.x - _grid.Origin.x) / c) - side / 2, 0, _grid.N - side);
        int j0 = Mathf.Clamp(Mathf.FloorToInt((vp.z - _grid.Origin.z) / c) - side / 2, 0, _grid.N - side);
        _sim.Gather(_cb, i0, j0, side, side, _bGather);
        return new RectInt(i0, j0, side, side);
    }

    // The asked columns grown by ProbeRing, clamped to the window (AskProbe keeps the side <= ProbeMaxSide).
    RectInt RecordProbe()
    {
        _pHas = false;
        int n = _grid.N;
        int i0 = Mathf.Clamp(_pI0 - ProbeRing, 0, n - 1), j0 = Mathf.Clamp(_pJ0 - ProbeRing, 0, n - 1);
        int i1 = Mathf.Clamp(_pI1 + ProbeRing, 0, n - 1), j1 = Mathf.Clamp(_pJ1 + ProbeRing, 0, n - 1);
        var r = new RectInt(i0, j0, i1 - i0 + 1, j1 - j0 + 1);
        _sim.Gather(_cb, r.x, r.y, r.width, r.height, _bProbe);
        ProbeRequests++;
        return r;
    }

    // Adds column (i, j) to what the next probe gathers. A column that would make the asked box wider than the probe
    // holds is left out (answered from the query gather only, if that is live).
    void AskProbe(int i, int j)
    {
        _pAskedAt = Time.realtimeSinceStartup;
        if (i < 0 || j < 0 || i >= _grid.N || j >= _grid.N) return;   // outside the window: no water here
        if (!_pHas) { _pI0 = _pI1 = i; _pJ0 = _pJ1 = j; _pHas = true; return; }
        int a0 = Mathf.Min(_pI0, i), a1 = Mathf.Max(_pI1, i), b0 = Mathf.Min(_pJ0, j), b1 = Mathf.Max(_pJ1, j);
        int max = ProbeMaxSide - 2 * ProbeRing;
        if (a1 - a0 + 1 > max || b1 - b0 + 1 > max) return;
        _pI0 = a0; _pI1 = a1; _pJ0 = b0; _pJ1 = b1;
    }

    void PollReadbacks()
    {
        if (_act.on && _act.a.done && _act.b.done && _act.c.done)
        {
            _act.on = false;
            if (_act.gen == _gen && !_act.a.hasError && !_act.b.hasError && !_act.c.hasError)
                ProcessActivity(_act.a.GetData<float>().ToArray(), _act.b.GetData<float>().ToArray(),
                                _act.c.GetData<uint>().ToArray(), _act.tiles, _act.span);
        }
        if (_sums.on && _sums.a.done)
        {
            _sums.on = false;
            if (_sums.gen == _gen && !_sums.a.hasError) ApplySums(_sums.a.GetData<Vector4>().ToArray(), _sums.spring);
        }
        if (_gather.on && _gather.a.done)
        {
            _gather.on = false;
            if (_gather.gen == _gen && !_gather.a.hasError)
            {
                _gather.a.GetData<Vector4>().CopyTo(_gData);
                _gRect = _gather.rect; _gValid = true;
            }
        }
        if (_probe.on && _probe.a.done)
        {
            _probe.on = false;
            if (_probe.gen == _gen && !_probe.a.hasError)
            {
                var src = _probe.a.GetData<Vector4>();
                int n = Mathf.Min(src.Length, _pData.Length);
                for (int k = 0; k < n; k++) _pData[k] = src[k];
                _pRect = _probe.rect; _pValid = true;
            }
        }
        for (int sl = 0; sl < WaterPointQueries.Slots; sl++)
        {
            if (!_points[sl].on || !_points[sl].a.done) continue;
            _points[sl].on = false;
            if (_points[sl].gen == _gen && !_points[sl].a.hasError)
            {
                var src = _points[sl].a.GetData<Vector4>();
                int n = Mathf.Min(src.Length, _ptVals.Length);
                for (int k = 0; k < n; k++) _ptVals[k] = src[k];
                _pts.Land(sl, _ptVals, n, Time.realtimeSinceStartup);
            }
            else _pts.DropFlight(sl);
        }
    }

    // Tests: waits for every async readback in flight (the next Tick lands them).
    internal void WaitReadbacksForTests()
    {
        if (_act.on) { _act.a.WaitForCompletion(); _act.b.WaitForCompletion(); _act.c.WaitForCompletion(); }
        if (_sums.on) _sums.a.WaitForCompletion();
        if (_gather.on) _gather.a.WaitForCompletion();
        if (_probe.on) _probe.a.WaitForCompletion();
        for (int k = 0; k < WaterPointQueries.Slots; k++) if (_points[k].on) _points[k].a.WaitForCompletion();
    }


    void ApplySums(Vector4[] s, double spring)
    {
        double v = 0, dr = 0, lo = 0, ra = 0;
        foreach (var x in s) { v += x.x; dr += x.y; lo += x.z; ra += x.w; }
        Volume = v * _grid.Cell * _grid.Cell; Drained = dr; Lost = lo + _editLost; Sourced = spring + ra;
    }

    // Blocking fast-forward of `waterSeconds` of water time: builds what is pending, then steps every awake tile at
    // dt (no budget) with a synchronous activity pass each second. Ends with fresh stats and query data.
    public void SettleNow(float waterSeconds)
    {
        if (_sim == null) return;
        BuildAllNow();
        _sim.RainAt = RainAt;
        _gen++;   // drop in-flight async results; the passes below reset the activity snapshot
        _act.on = _sums.on = _gather.on = _probe.on = false;
        AbandonPoints(); _pts.Clear();
        int total = Mathf.RoundToInt(waterSeconds / _sim.Dt), perPass = Mathf.Max(1, Mathf.RoundToInt(1f / _sim.Dt));
        while (total > 0)
        {
            int due = Mathf.Max(1, Mathf.RoundToInt((float)((_lastPass + 1.0 - _waterClock) / _sim.Dt)));
            int n = Mathf.Min(Mathf.Min(perPass, due), total);
            total -= n;
            _cb.Clear();
            StepFrame(n, false);
            if (_waterClock - _lastPass >= 1.0 - 1e-6)
            {
                int[] tiles = RecordActivity(out double span);
                Graphics.ExecuteCommandBuffer(_cb);
                int T = _sim.TileCount;
                var act = new float[T]; var gain = new float[T]; var border = new uint[T];
                if (tiles.Length > 0)
                {
                    _sim.TileActivityBuffer.GetData(act); _sim.TileGainBuffer.GetData(gain); _sim.TileBorderBuffer.GetData(border);
                }
                ProcessActivity(act, gain, border, tiles, span);
            }
            else Graphics.ExecuteCommandBuffer(_cb);
        }
        RefreshNow();
    }

    // Blocking refresh of the cached stats and the query readback (tests, tools). Not for per-frame use.
    public void RefreshNow()
    {
        if (_sim == null) return;
        _cb.Clear();
        _sim.MeasureSums(_cb);
        var rect = RecordGather();
        Graphics.ExecuteCommandBuffer(_cb);
        var sums = new Vector4[_sim.TileCount];
        _sim.TileSumsBuffer.GetData(sums);
        ApplySums(sums, _sim.SpringSourced);
        _bGather.GetData(_gData);
        _gRect = rect; _gValid = true;
        _pValid = false;   // older than this: the column queries answer from the fresh gather until the next probe lands
        // the point answers too (a batch in flight carries pre-refresh water: dropped, its points may be asked again)
        AbandonPoints(); _pts.DropFlights(); _pts.ClearAnswers();
    }

    // ------------------------------------------------------------------ queries

    // Water at p's column, on the open-air layer p is in (highest floor at or below p.y + 1), from the last readback.
    // valid = false outside the readback (columns within 64 m of the viewer), in rock, or where the cell is dry.
    public WaterSample Sample(Vector3 p)
    {
        _queriedAt = Time.realtimeSinceStartup;
        return Peek(p);
    }

    // Sample that does not ask for the gather: only answers where the gather is already live (something else keeps it
    // running). Invalid with no data. Per-frame and polling callers use the point query (SamplePoint) instead.
    public WaterSample Peek(Vector3 p)
    {
        if (_sim == null || !_gValid) return new WaterSample();
        return Decode(_grid, _gData, _gRect, p);
    }

    // One column for a caller that asks every frame (the underwater view): asks the column probe (at most ProbeMaxSide^2
    // columns, ~16 KB, read back asynchronously) instead of the query gather, so it never keeps that gather alive.
    // Answers like PeekColumn: 1-3 frames behind the asking; invalid with no data (HasColumnData tells "no data" from "dry").
    public WaterSample SampleColumn(Vector3 p)
    {
        if (_sim == null) return new WaterSample();
        ColumnOf(p, out int i, out int j);
        AskProbe(i, j);
        return PeekColumn(p);
    }

    // Asks for nothing: the probe's last readback where it covers p's column, else the query gather (Peek) where something
    // else keeps it live.
    public WaterSample PeekColumn(Vector3 p)
    {
        if (_sim == null) return new WaterSample();
        ColumnOf(p, out int i, out int j);
        if (_pValid && _pRect.Contains(new Vector2Int(i, j))) return Decode(_grid, _pData, _pRect, p);
        return Peek(p);
    }

    // Whether PeekColumn has data for p's column (the probe's or the query gather's).
    public bool HasColumnData(Vector3 p)
    {
        if (_sim == null) return false;
        ColumnOf(p, out int i, out int j);
        return (_pValid && _pRect.Contains(new Vector2Int(i, j))) || HasQueryData(p);
    }

    // Water at p for a caller that needs a few scattered points, not a window (the player's ripple contact, creature
    // wakes, cave drips, edit ripples): asks the point query for p's cell-layer (16 B, read back asynchronously with the
    // next batch) and never the query gather or the column probe. Answers 1-3 frames behind the first ask, then from
    // the last landed answer (<= WaterPointQueries.KeepSeconds old, refreshed while asked); where the gather or the
    // probe is live and covers p, from them, without asking. Invalid with no data: TrySamplePoint / HasPointData tell
    // "no data" from "dry".
    public WaterSample SamplePoint(Vector3 p, PointAsk ask = PointAsk.Refresh) { PointLookup(p, ask, out var s); return s; }

    // SamplePoint that says whether it had data for p (true: s is the answer, valid or dry; false: no data yet).
    public bool TrySamplePoint(Vector3 p, out WaterSample s, PointAsk ask = PointAsk.Refresh) => PointLookup(p, ask, out s);

    // Asks for nothing: the gather, the probe or a landed point answer, where one covers p (as Peek / PeekColumn).
    public WaterSample PeekPoint(Vector3 p) { PointLookup(p, PointAsk.None, out var s); return s; }

    // Whether PeekPoint has data for p (rock, or no open layer at p, counts as data: there is no water there).
    public bool HasPointData(Vector3 p) => PointLookup(p, PointAsk.None, out _);

    // Asks the 8 columns around p's (at p's height) every frame, so a contact that walks into a neighbouring column
    // finds its answer already there (9 points with p's own: 144 B a round trip). Nothing where the gather covers p.
    public void PrefetchPointsAround(Vector3 p)
    {
        if (_sim == null) return;
        ColumnOf(p, out int i, out int j);
        if (_gValid && _gRect.Contains(new Vector2Int(i, j))) return;
        PrefetchAround(_grid, _pts, p);
    }

    bool PointLookup(Vector3 p, PointAsk ask, out WaterSample s)
    {
        s = new WaterSample();
        if (_sim == null) return false;
        ColumnOf(p, out int i, out int j);
        if (i < 0 || j < 0 || i >= _grid.N || j >= _grid.N) return false;   // outside the window: no data
        var col = new Vector2Int(i, j);
        if (_gValid && _gRect.Contains(col)) { s = Decode(_grid, _gData, _gRect, p); return true; }
        if (_pValid && _pRect.Contains(col)) { s = Decode(_grid, _pData, _pRect, p); return true; }
        return PointAnswer(_grid, _pts, p, ask, Time.realtimeSinceStartup, out s);
    }

    // p's answer from the point query alone (the GPU-free part of SamplePoint; the tests drive it with simulated
    // readbacks): asks per `ask`; true when it had data (rock or no open layer counts: no water there).
    internal static bool PointAnswer(WaterGrid g, WaterPointQueries q, Vector3 p, PointAsk ask, float now, out WaterSample s)
    {
        s = new WaterSample();
        ColumnOf(g, p, out int i, out int j);
        if (i < 0 || j < 0 || i >= g.N || j >= g.N) return false;
        int l = g.CellLayerAt(p);
        if (l < 0) return true;
        int idx = g.Index(i, j, l);
        bool has = q.TryGet(idx, now, out Vector4 v);
        if (ask == PointAsk.Refresh || ask == PointAsk.EveryFrame || (ask == PointAsk.IfUnknown && !has))
            q.Ask(idx, ask == PointAsk.EveryFrame);
        if (!has) return false;
        s = DecodeCell(g, idx, v);
        return true;
    }

    // The every-frame asks for the 8 columns around p's (see PrefetchPointsAround).
    internal static void PrefetchAround(WaterGrid g, WaterPointQueries q, Vector3 p)
    {
        for (int dj = -1; dj <= 1; dj++)
            for (int di = -1; di <= 1; di++)
            {
                if (di == 0 && dj == 0) continue;
                var c = new Vector3(p.x + di * g.Cell, p.y, p.z + dj * g.Cell);
                ColumnOf(g, c, out int i, out int j);
                if (i < 0 || j < 0 || i >= g.N || j >= g.N) continue;
                int l = g.CellLayerAt(c);
                if (l >= 0) q.Ask(g.Index(i, j, l), true);
            }
    }

    void ColumnOf(Vector3 p, out int i, out int j) => ColumnOf(_grid, p, out i, out j);

    static void ColumnOf(WaterGrid g, Vector3 p, out int i, out int j)
    {
        i = Mathf.FloorToInt((p.x - g.Origin.x) / g.Cell); j = Mathf.FloorToInt((p.z - g.Origin.z) / g.Cell);
    }

    // p's sample from a readback of `rect` (the gather's or the probe's layout).
    internal static WaterSample Decode(WaterGrid g, Vector4[] data, RectInt rect, Vector3 p)
    {
        ColumnOf(g, p, out int i, out int j);
        if (!rect.Contains(new Vector2Int(i, j))) return new WaterSample();
        int l = g.CellLayerAt(p);
        if (l < 0) return new WaterSample();
        return DecodeCell(g, g.Index(i, j, l), data[((j - rect.y) * rect.width + (i - rect.x)) * WaterColumns.Layers + l]);
    }

    // One cell-layer's sample from its CSGather / CSPoints float4 (depth, vel.x, vel.z, 0): the gather, the probe and the
    // point query all decode through here, so the same water gives the same answer whichever read it.
    internal static WaterSample DecodeCell(WaterGrid g, int idx, Vector4 v)
    {
        var r = new WaterSample();
        if (!(v.x > Wet)) return r;
        r.valid = true;
        r.depth = Mathf.Min(v.x, g.Ceil[idx] - g.Floor[idx]);
        r.surface = WaterFieldSim.SurfaceOf(g, idx, v.x);
        r.velocity = new Vector2(v.y, v.z);
        r.sky = (g.Flags[idx] & WaterColumns.FlagSky) != 0;
        return r;
    }

    // Whether the last query readback covers p's column (false while the gather restarts after idle or after Begin:
    // Sample's invalid answer then means "no data", not "dry").
    public bool HasQueryData(Vector3 p)
    {
        if (_sim == null || !_gValid) return false;
        int i = Mathf.FloorToInt((p.x - _grid.Origin.x) / _grid.Cell), j = Mathf.FloorToInt((p.z - _grid.Origin.z) / _grid.Cell);
        return _gRect.Contains(new Vector2Int(i, j));
    }

    bool Under(Vector3 q) { var s = Sample(q); return s.valid && q.y <= s.surface; }

    // First crossing of the water surface along the ray (from above or, starting under water, from below).
    public bool TryGetWaterSurface(Ray r, float maxDistance, out Vector3 hit)
    {
        hit = default;
        _queriedAt = Time.realtimeSinceStartup;
        if (_sim == null || !_gValid || !(maxDistance > 0f)) return false;
        float step = 0.5f * _grid.Cell;
        bool start = Under(r.origin);
        float prev = 0f;
        for (float t = step; t <= maxDistance + 1e-4f; t += step)
        {
            if (Under(r.GetPoint(t)) == start) { prev = t; continue; }
            float a = prev, b = t;
            for (int k = 0; k < 12; k++)
            {
                float m = 0.5f * (a + b);
                if (Under(r.GetPoint(m)) == start) a = m; else b = m;
            }
            hit = r.GetPoint(0.5f * (a + b));
            return true;
        }
        return false;
    }
}
