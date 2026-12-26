using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;


// Clipmap-style chunked LOD world:
//   Level k chunks all have the same cell count but cover 2^k x the base world
//   size (so their cells are 2^k x coarser). Each level maintains a box of
//   chunks around the player; the region covered by the finer level is cut out.
//   Boxes are built bottom-up with even alignment and >= 1-chunk margins, which
//   guarantees every LOD interface is exactly 2:1 and lies on whole chunk faces
//   of both levels -- the configuration the Transvoxel transition cells stitch.
//
// Chunk meshes are BUILT ON WORKER THREADS (ChunkMesher); the main thread only
// dispatches jobs, uploads finished mesh data and swaps LOD rings atomically.
public class MCChunkManager : MonoBehaviour
{
    public Transform target;              // usually the player/camera
    public MarchingChunk chunkPrefab;
    public WorldConfig worldConfig;

    [Header("GPU Acceleration")]
    [Tooltip("Optional. Shaders/Compute/TerrainDensity.compute -- GPU-accelerates base density sampling (see the 'GPU Compute-Shader Acceleration for Terrain Density Fields' plan). Falls back to the original CPU path entirely if unset, unsupported (SystemInfo.supportsComputeShaders), or the active world doesn't resolve every biome to a known GPU leaf type -- never a per-chunk GPU/CPU mix.")]
    public ComputeShader densityCompute;

    [Tooltip("Optional. Shaders/Compute/TerrainMesh.compute -- runs Marching Cubes itself on the GPU for chunks that qualify (see TerrainGpuMesher.CanMesh), so their mesh is never marched on a worker thread. Requires densityCompute. Unset, or for any chunk that does not qualify, the CPU mesher runs exactly as before.")]
    public ComputeShader meshCompute;

    [Tooltip("Master switch for GPU meshing, for A/B comparison against the CPU mesher. Off means every chunk goes through ChunkMesher, as it did before TerrainMesh.compute existed.")]
    public bool gpuMeshing = true;

    [Tooltip("Lets GPU-meshed chunks write straight into their Mesh's graphics buffers instead of being read back and re-uploaded. Off falls back to the readback path -- same geometry, ~260 KB per chunk across the bus in each direction.")]
    public bool gpuMeshDirectUpload = true;
    [Tooltip("Remove floating pieces: rock wholly inside one chunk that touches nothing (TerrainMesh.compute CSFloaters, ChunkMesher.RemoveFloaters). Pieces crossing a chunk face are kept.")]
    public bool removeFloaters = true;
    [Tooltip("Optional. Shaders/Compute/BiomeStyleMask.compute -- computes each GPU-meshed chunk's biome style mask (per-chunk materials). Unset, GPU-meshed chunks get mask 0 and render with the world's union material. In the Editor it is loaded from its default path when unset.")]
    public ComputeShader styleMaskCompute;
    public const string StyleMaskComputePath = "Assets/TerrainGen/Shaders/Compute/BiomeStyleMask.compute";

    [Tooltip("Draw terrain from GPU buffers (vertex pulling) instead of one Mesh per chunk. Play mode only; edit mode always uses meshes. Switching rebuilds every chunk.")]
    public bool vertexPulling = false;
    [Tooltip("Optional. Shaders/Compute/TerrainArena.compute -- grows the shared terrain arena (vertex pulling). In the Editor it is loaded from its default path when unset.")]
    public ComputeShader arenaCompute;
    public const string ArenaComputePath = "Assets/TerrainGen/Shaders/Compute/TerrainArena.compute";

    // Per-chunk biome materials (plan 2026-12-19-per-chunk-biome-materials).
    public enum StyleMaterialMode { PerChunk, WorldUnion }

    [Header("Terrain Material")]
    [Tooltip("PerChunk: each chunk compiles/uses only its own biome styles (fewer registers). WorldUnion: one material with every style of the world (one variant; use while iterating on SandTerrain).")]
    public StyleMaterialMode styleMaterials = StyleMaterialMode.PerChunk;
    [Tooltip("The same choice for the Editor (Play and edit mode); player builds use the field above. WorldUnion by default: PerChunk compiles up to 22 SandTerrain variants per world in the Editor. Set PerChunk here to profile it.")]
    public StyleMaterialMode editorStyleMaterials = StyleMaterialMode.WorldUnion;

    public StyleMaterialMode EffectiveStyleMaterials => Application.isEditor ? editorStyleMaterials : styleMaterials;

    [Header("Pooling")]
    public bool usePooling = true;
    public int prewarm = 16;             // how many chunks to create up-front
    public int maxPoolSize = 2048;       // safety cap

    [Header("Streaming")]
    [Tooltip("Max milliseconds per frame spent uploading finished chunk meshes (colliders included). At least one is applied per frame while results are pending.")]
    public float generationBudgetMs = 6f;
    // Build the 27 chunks round the target in Start, on the main thread, so there is a collider to stand on. A scene whose walker
    // asks the field itself (WorldScene) needs none and sets this false: there it was a pause of up to 3.5 s.
    [System.NonSerialized] public bool groundAtStart = true;
    [Tooltip("Background mesh-building threads. 0 = auto (cores - 2, clamped 1..6).")]
    [Range(0, 16)] public int workerThreads = 0;

    [Header("Terrain modification")]
    [Tooltip("Maximum accumulated lowering per voxel, in meters.")]
    public float modMaxDepth = 30.35f;
    [Tooltip("Seconds an edited voxel stays in the short-term cache after its last touch before moving to the persistent (run-lifetime) cache.")]
    public float modShortTermSeconds = 20f;
    public float modFlushInterval = 5f;
    [Tooltip("Min seconds between rebuilds of a chunk dirtied by VISUAL-only edits (footprints). Coalesces the stamp stream while sprinting; physical edits rebuild immediately.")]
    public float visualEditRebuildInterval = 0.25f;

    public struct ChunkKey : IEquatable<ChunkKey>
    {
        public int level;
        public Vector3Int coord; // in level-sized chunk units

        public bool Equals(ChunkKey o) => level == o.level && coord == o.coord;
        public override bool Equals(object o) => o is ChunkKey k && Equals(k);
        public override int GetHashCode() => (coord.GetHashCode() * 397) ^ level;
    }

    readonly Dictionary<ChunkKey, MarchingChunk> _chunks = new();
    readonly Stack<MarchingChunk> _pool = new();

    // needsMask each chunk was last generated with (level is fixed by the key)
    readonly Dictionary<ChunkKey, uint> _generatedNeeds = new();
    readonly HashSet<ChunkKey> _dirty = new();        // must regenerate even if needs match (terrain edits)
    readonly HashSet<ChunkKey> _dirtyPhysics = new(); // subset whose collider must also re-cook

    readonly HashSet<ChunkKey> _needed = new();
    readonly List<ChunkKey> _jobs = new();
    readonly List<ChunkKey> _dirtyJobs = new();
    readonly List<ChunkKey> _dirtyDeferred = new(); // see DispatchBuilds' IsPendingAnywhere collision handling
    readonly List<ChunkKey> _removeScratch = new();
    int _jobCursor, _dirtyCursor;

    // Async build pipeline. Stages, in order:
    //   _gpuPending         -> admitted (PrepareBuild done), not yet GPU-dispatched
    //   _gpuInFlightBatches -> dispatched, waiting on AsyncGPUReadback (skipped
    //                          entirely for GPU-incapable worlds -- those go
    //                          straight from admission to _readyForMeshing)
    //   _readyForMeshing    -> density filled (or GPU unavailable), waiting for
    //                          a free CPU worker slot -- the dirty/regular
    //                          WorkerCount ratio is enforced HERE, not at
    //                          admission, since this is the only stage that
    //                          competes for the genuinely scarce resource
    //   _inFlight           -> Task.Run(ChunkMesher.Build) in progress (as before)
    class InFlight
    {
        public ChunkKey key;
        public uint needsMask;
        public ChunkMeshJob job;
        public Task task;
        public bool fromDirty;
        public int round; // the edit round it belongs to (StepEditRound), 0 = none
        public bool structural; // true if the chunk itself changed (new/LOD/needs) -- false means this rebuild is edit-only, base terrain unchanged; see _densityCache
        public bool countedInFlightDirty; // true only once PumpMeshingQueue actually incremented _inFlightDirty for this job -- see ApplyBuildResult's decrement
    }
    readonly List<InFlight> _inFlight = new();
    readonly List<InFlight> _gpuPending = new();
    readonly List<InFlight> _readyForMeshing = new();
    class GpuBatch { public readonly List<InFlight> jobs = new(); public int generation; }
    readonly List<GpuBatch> _gpuInFlightBatches = new();
    // Bumped by ClearAllChunks and by the _pendingRefresh (TerrainTuning/
    // Inspector) path -- both rebuild/rebind the GPU world-param buffers a
    // dispatch was recorded against. A batch's AsyncGPUReadback completion
    // callback fires on whatever later frame the GPU finishes on, entirely
    // outside this class's own queue-clearing (SubmitBatchAsync captures the
    // buffer/callback directly, not via _gpuInFlightBatches), so without this
    // check a stale callback can still land and apply density computed under
    // a world config that's since changed. Compared at completion; a
    // mismatch means "drop it, the data may not reflect the current world."
    int _gpuGeneration;
    const int kMaxConcurrentGpuBatches = 3; // AsyncGPUReadback supports multiple in-flight requests; serializing to 1 would create an artificial bubble
    const int kAdmissionCap = 64;           // total jobs allowed ahead of _inFlight -- bounds queue memory, not latency (GPU dispatch is cheap; CPU worker slots are the real throttle, enforced in PumpMeshingQueue)
    readonly Stack<ChunkMeshJob> _meshJobPool = new();
    int _inFlightDirty;
    TerrainGpuSampler _gpuSampler;
    TerrainGpuMesher _gpuMesher;

    // Vertex pulling (Task 3). The shared geometry arena, play mode only
    // (EnsurePulled), and the mode every current chunk and job was built in.
    // A chunk's geometry lives in its Mesh or in an arena range, never both,
    // so the two only change together: ApplyPendingRefresh clears every
    // chunk when UsePulling stops matching _pulledActive.
    TerrainArena _arena;
    bool _pulledActive;

    // Vertex pulling, Task 4: what pulled chunks draw, one record each
    // (MarchingChunk.DrawList). Created with the first arena and kept for the
    // manager's life (chunks hold handles into it); its per-camera GPU
    // buffers go with the arena. Drawn from beginCameraRendering while
    // _pulledActive (SyncCameraHook); with pulling off it never exists.
    TerrainDrawList _drawList;
    [NonSerialized] bool _cameraHooked; // a domain reload drops the subscription; never keep the flag
    // The pulled union material: _runtimeMaterial with the vertex-only
    // keyword MC_TERRAIN_PULLED (SandTerrain, Task 5). Synced in
    // WriteBiomeMaterialProps, destroyed with _runtimeMaterial; the source a
    // pulled TerrainStyleMaterials is built from (per-chunk biome materials Task 7).
    Material _pulledRuntimeMaterial;
    const string kPulledKeyword = "MC_TERRAIN_PULLED";
    Light _fallbackSun;
    float _fallbackSunNextSearch;

    // Pulling is wanted and can run: vertexPulling, Play mode, a valid arena
    // and a mesher that can copy into it.
    internal bool UsePulling => vertexPulling && Application.isPlaying && _arena != null && _arena.IsValid &&
                                _gpuMesher != null && _gpuMesher.CanUploadToArena;

    // Per-chunk raw (pre-edit) base density, cached across rebuilds so an
    // EDIT-ONLY rebuild (footprints/digging -- the chunk itself didn't move
    // in the clipmap, its needsMask didn't change) never has to re-dispatch
    // to the GPU just to re-apply a delta on top of terrain that hasn't
    // actually changed: edits are always re-applied fresh on CPU regardless
    // (see ModifiedDensityField.SampleGridWithRawBase), only the expensive
    // base-noise evaluation is what this avoids repeating. Without this, an
    // edit-driven rebuild still pays the full AsyncGPUReadback round-trip
    // (several frames of latency) for a value that was already computed
    // moments earlier and hasn't changed -- which is what made footprint
    // updates feel slow once base density moved to GPU.
    class DensityCacheEntry
    {
        public uint needsMask; // which shape (regular + which faces) this was computed for; must match exactly to be reusable
        // The arrays are reused across saves and so can be LONGER than the
        // data in them; the counts are the authority.
        public float[] regular;
        public int regularCount;
        public readonly float[][] faces = new float[6][];
        public readonly int[] faceCounts = new int[6];
        public readonly ProbeMemory probes = new ProbeMemory();
    }
    readonly Dictionary<ChunkKey, DensityCacheEntry> _densityCache = new();

    // Coalescing for edit-driven rebuilds: earliest allowed dispatch per key,
    // and when each key last dispatched a dirty rebuild.
    readonly Dictionary<ChunkKey, float> _dirtyNotBefore = new();
    readonly Dictionary<ChunkKey, float> _lastDirtyDispatch = new();

    // Staged LOD swap: chunks replaced by a different level are NOT released
    // immediately (that would show a hole until the replacement streams in).
    // They keep rendering while their replacements generate hidden, and leave
    // in the commit that reveals the replacements.
    class RetiringChunk
    {
        public ChunkKey key;
        public uint needsMask;
        public MarchingChunk chunk;
    }

    // THE LOD-SWAP COMMIT (seam fix, 2026-12-19 -- see LodSwapPlanner and
    // docs/perf-research/2026-12-19-vertex-pulling-lod-seams.md).
    //
    // A chunk's transition faces, secondary offset (Lengyel Eq. 4.2: boundary
    // vertices pulled a quarter cell inward on faces bordering a finer region)
    // and band-limit patch all come from ComputeNeeds, i.e. from the TARGET
    // clipmap, the instant the boxes move. What is drawn around it follows the
    // swap. Any frame that draws a mesh next to neighbours it was not built for
    // has a crack: 0.1 m at LOD0, 1-4 m at levels 3-5.
    //
    // So nothing changes on screen one chunk at a time. Every box move rebuilds
    // the change set (adds, removes, remasks), LodSwapPlanner groups it by
    // touching volumes, and SweepRetiring commits a group in ONE frame once all
    // its builds are current. Until then:
    //   * a new chunk is built hidden (adds);
    //   * a retiring chunk keeps rendering (removes);
    //   * a drawn chunk whose mask changed keeps its old mesh and the rebuild is
    //     STAGED into the chunk's second mesh as it arrives (remasks) -- see
    //     LodSwapPlanner.MustHold for the rule. The commit swaps the meshes,
    //     which cannot fail, and uploads nothing. Collider chunks (LOD0) park
    //     the job instead; their mask never changes while they are drawn, so
    //     that only happens to a drawn chunk with no recorded mesh.
    // Holding never hides anything and nothing times out: a late swap shows
    // stale terrain, never a hole or a crack.
    //
    // Progress while the viewer moves (fix round 1): a box move re-targets the
    // change set, and the hidden adds of a half-built group get new masks and
    // start over. So the boxes do not move while a group that swaps drawn
    // terrain is pending -- for at most kSwapGateSeconds, and only while the
    // viewer is kSwapGateMargin level-0 chunks inside the level-0 box -- and
    // the group with the fewest members left to build is built first.
    readonly Dictionary<ChunkKey, InFlight> _heldBuilds = new(); // completed remask builds waiting for their commit (collider chunks)
    readonly Dictionary<ChunkKey, uint> _stagedMasks = new();    // remasks staged in their chunk's second mesh, by build mask
    readonly List<ChunkKey> _heldScratch = new();
    const float kSwapGateSeconds = 1f;
    const float kSwapGateMargin = 0.5f; // level-0 chunks
    float _gateSince = -1f;
    // Members of swap groups committed in one frame: whole groups, nearest
    // first, the first one always. A commit is mesh swaps, reveals and
    // releases (no uploads); this only spreads a huge burst of them.
    const int kSwapCommitBudget = 64;
    // Stall diagnostics: at most one log line per interval, however many groups wait.
    const float kStallLogInterval = 5f;
    float _lastStallLog = float.NegativeInfinity;
    int _stallsSinceLog;
    // Counters for tests and the profiler overlay.
    internal int directBuildsStaged, directBuildsRequeued;

    readonly Dictionary<ChunkKey, RetiringChunk> _retiring = new();
    readonly List<RetiringChunk> _retireScratch = new();
    readonly LodSwapPlanner _swap = new();
    bool _swapPlanDirty; // the change set no longer describes the state (a commit-time failure, a hold outside any group): rebuild it before the next sweep
    LodSwapPlanner.Readiness _swapReady;
    readonly List<LodSwapPlanner.Member> _swapReleases = new(), _swapReveals = new(), _swapApplies = new();
    readonly List<LodSwapPlanner.Stall> _swapStalls = new();
    // A group that waits this long logs one diagnostic. It does not commit
    // early: a partial commit brings the cracks back.
    const float kSwapStallSeconds = 2f;

    // Apply failures (NaN bounds, a null vertex buffer): the job is requeued
    // at the front and meshed on the CPU, so it is never lost. After this many
    // in a row it goes to slow retry: one attempt at a time, sampled and
    // meshed on the CPU, after 2, 4, 8 ... up to 30 s, logged once. It is
    // never recorded as current without the mesh: that was a crack at a
    // coarse chunk, and a level-0 chunk with no mesh and no collider. Its
    // group waits (stale terrain, not a crack) until it builds -- but after
    // kStuckFailures that group no longer holds the clipmap boxes still.
    const int kMaxApplyFailures = 3;
    const int kStuckFailures = 5;
    const float kSlowRetrySeconds = 2f, kSlowRetryMaxSeconds = 30f;
    readonly Dictionary<ChunkKey, int> _applyFailures = new();   // in a row, before slow retry
    readonly Dictionary<ChunkKey, int> _failTotal = new();       // since its last success
    readonly Dictionary<ChunkKey, int> _slowCycles = new();      // slow retries so far: the backoff exponent
    readonly HashSet<ChunkKey> _forceCpuMesh = new();
    readonly Dictionary<ChunkKey, float> _slowRetry = new(); // key -> realtime it is requeued
    readonly List<ChunkKey> _slowRetryScratch = new();
    Func<ChunkKey, bool> _isStuck;

    // Chunks with an off-thread PhysX cook outstanding (see MarchingChunk's
    // _bakeTask). Pumped once per frame from Update -- deliberately a manager-
    // owned list rather than an Update() on MarchingChunk itself, which would
    // put a per-frame managed->native callback on all ~1300 chunk objects to
    // service the handful that are actually baking.
    // GPU-meshing track, parallel to the density track above. A chunk goes
    // down exactly one of the two: either the GPU produces its finished mesh
    // (and it never touches a worker thread at all), or the GPU fills its
    // density grid and ChunkMesher marches it. TerrainGpuMesher.CanMesh picks.
    //   _gpuMeshPending -> admitted, not yet dispatched
    //   _gpuMeshBatches -> dispatched, waiting on the two-hop readback
    //   _readyToApply   -> mesh data is in the job; nothing left but the upload
    readonly List<InFlight> _gpuMeshPending = new();
    class GpuMeshBatch { public readonly List<InFlight> jobs = new(); public int generation; }
    readonly List<GpuMeshBatch> _gpuMeshBatches = new();
    readonly List<InFlight> _readyToApply = new();

    readonly List<MarchingChunk> _pendingBakes = new();
    // True only for the duration of BuildBatchSync, which must not defer.
    bool _applyingSync;

    Vector3Int[] _boxMin;      // per level, min corner in level-k chunk units
    Vector3Int[] _boxScratch;
    bool _boxesValid;
    bool _pendingRefresh;
    float _lastFlush;

    // Terrain modification stack. Render field sees all edits; physics field
    // only sees edits stamped with affectsPhysics, so visual-only edits
    // (footprints) never re-cook colliders.
    TerrainModificationSystem _modSystem;
    ModifiedDensityField _renderField;
    ModifiedDensityField _physicsField;

    // Properties that read from worldConfig
    Vector3Int CellsPerChunk => worldConfig ? worldConfig.cellsPerChunk : new Vector3Int(32, 32, 32);
    float CellSize => worldConfig ? worldConfig.cellSize : 0.5f;
    float IsoLevel => worldConfig ? worldConfig.isoLevel : 0f;
    int Levels => Mathf.Clamp(worldConfig ? worldConfig.clipmapLevels : 6, 1, 12);
    // Extent must be even and >= 6 for the box math (margins + even alignment).
    int Extent => Mathf.Max(6, (worldConfig ? worldConfig.chunksPerLevel : 6) & ~1);

    public float ChunkWorldSize => CellsPerChunk.x * CellSize;   // LOD0 chunk edge in metres (also the tile-grid debug view)
    float LevelChunkSize(int k) => ChunkWorldSize * (1 << k);

    MeshWorkers _workers;   // only with workerThreads set: a field that waits for the graphics card lends its place to another chunk
    int WorkerCount => workerThreads > 0 ? Mathf.Clamp(workerThreads, 1, 16) : Mathf.Clamp(SystemInfo.processorCount - 2, 1, 8);

    DensityField BaseField
    {
        get
        {
            if (worldConfig && worldConfig.EffectiveDensity) return worldConfig.EffectiveDensity;
            return chunkPrefab ? chunkPrefab.densityField : null;
        }
    }

    // PlanetField wraps a BiomeWorld rather than being one, so anything that
    // needs to reach the actual biome list (material props, terrain material)
    // must unwrap it first -- otherwise a straight "BaseField as
    // BiomeDensityField" check silently finds nothing once a world is
    // wrapped in a planet.
    PlanetField ActivePlanet => BaseField as PlanetField;
    BiomeDensityField ActiveBiomeWorld => BaseField as BiomeDensityField ?? ActivePlanet?.surface as BiomeDensityField;

    // Public entry point for all terrain edits (StampSphere / StampLine, with
    // an affectsPhysics flag per edit).
    public TerrainModificationSystem Modifications { get { EnsureField(); return _modSystem; } }

    public static MCChunkManager Instance { get; private set; }

    // The field colliders are meshed from: base terrain + physical edits only.
    public DensityField PhysicsField { get { EnsureField(); return _physicsField; } }

    public float Level0ChunkSize => LevelChunkSize(0);
    public Vector3Int Level0Coord(Vector3 worldPos) => FloorCoord(worldPos, LevelChunkSize(0));

    public event Action Level0BoxChanged;

    public bool IsInLevel0Box(Vector3Int coord)
    {
        if (!_boxesValid || _boxMin == null || _boxMin.Length == 0) return false;
        Vector3Int d = coord - _boxMin[0];
        int E = Extent;
        return d.x >= 0 && d.y >= 0 && d.z >= 0 && d.x < E && d.y < E && d.z < E;
    }

    public bool IsLevel0ColliderReady(Vector3Int coord)
    {
        var key = new ChunkKey { level = 0, coord = coord };
        // ColliderPending, not just a bake: a LOD0 chunk is drawn before its
        // collider readback lands, and the collision tiles must keep covering
        // it until then.
        return IsReady(key) && _chunks.TryGetValue(key, out var ch) && ch != null && !ch.ColliderPending;
    }

    // Surface hardness at a world position (0 soft .. 1 hard rock); blends
    // across biome transitions. Used by footprints/tools.
    public float HardnessAt(Vector3 worldPos)
    {
        EnsureField();
        return _renderField != null ? _renderField.SurfaceHardness(worldPos) : 0f;
    }

    // The way out of the ground as it was made (footprints and holes left out, which would turn it at every step)
    Vector3 GroundNormal(Vector3 worldPos)
    {
        Vector3 g = BaseField != null ? BaseField.Gradient(worldPos, 0.5f, 0f) : Vector3.down;
        return g.sqrMagnitude > 1e-12f ? -g.normalized : Vector3.up;
    }

    // How deep a foot sinks into the ground there: 0 leaves no print .. 1 the deepest
    public float PrintAt(Vector3 worldPos)
    {
        EnsureField();
        return _renderField != null ? _renderField.GroundPrint(worldPos, GroundNormal(worldPos)) : 1f;
    }

    // Which ground lies there; null where the land has not said (Biome.land)
    public GroundType GroundAt(Vector3 worldPos)
    {
        EnsureField();
        return _renderField != null ? _renderField.GroundAt(worldPos, GroundNormal(worldPos)) : null;
    }

    // Lets player/gravity code ask "are we on a planet, and if so where's its
    // center/radius" without needing to know about PlanetField or WorldConfig
    // itself -- true exactly when WorldConfig.useGlobe is on.
    public bool TryGetPlanetCenter(out Vector3 center, out float radius)
    {
        if (BaseField is PlanetField p) { center = p.center; radius = p.radius; return true; }
        center = default;
        radius = 0f;
        return false;
    }

    // Where to spawn/drop something onto a planet from: comfortably above
    // the tallest possible terrain (PlanetField.SafeSpawnRadius), not an
    // exact surface find -- see PlayerBootstrap for why.
    public bool TryGetPlanetSpawnPoint(out Vector3 center, out float spawnRadius)
    {
        if (BaseField is PlanetField p) { center = p.center; spawnRadius = p.SafeSpawnRadius(); return true; }
        center = default;
        spawnRadius = 0f;
        return false;
    }

    void OnEnable()
    {
        Instance = this;
        TerrainTuning.Changed += OnTerrainTuningChanged;
        // An editor domain reload destroys _runtimeMaterial (it is DontSave)
        // while the chunks referencing it survive -- they would render with a
        // missing material until something else rebuilt it. Re-create and
        // rebind here, the one callback guaranteed to fire afterwards.
        // The sampler's world first (when there is one): the material refresh
        // pushes the style params version that vouches for its buffers.
        if (_gpuSampler != null) RefreshGpuParams();
        RefreshTerrainMaterial();
#if UNITY_EDITOR
        UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
        UnityEditor.EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
#endif
        SyncCameraHook();
    }

#if UNITY_EDITOR
    // The arena is native GPU memory held by a plain class: never let a
    // domain reload or the end of Play mode orphan it.
    void OnBeforeAssemblyReload() => DisposeArena();

    void OnPlayModeStateChanged(UnityEditor.PlayModeStateChange change)
    {
        if (change == UnityEditor.PlayModeStateChange.ExitingPlayMode) DisposeArena();
    }
#endif

    void OnDisable()
    {
        TerrainTuning.Changed -= OnTerrainTuningChanged;
        // The per-chunk materials are DontSave native objects held by a plain
        // class: a domain reload would orphan them. Free them here (chunks go
        // back to the union, which survives); OnEnable rebuilds lazily.
        if ((_styleMats != null && _styleMats.Count > 0) || _pulledStyleMats != null)
        {
            DisposeStyleMaterials();
            RebindTerrainMaterial();
        }
        _gpuSampler?.StopBackgroundWork(); // the cave atlas worker; see CaveGpuAtlas.StopWorker
#if UNITY_EDITOR
        UnityEditor.AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
        UnityEditor.EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
#endif
        DisposeArena();
        SetCameraHook(false);
        if (Instance == this) Instance = null;
    }

    // Creates the arena when pulling is wanted (Play mode only; edit mode
    // always meshes). Cheap when there is nothing to do.
    void EnsurePulled()
    {
        if (!vertexPulling || !Application.isPlaying || _arena != null) return;
        if (_gpuMesher == null || !_gpuMesher.CanUploadToArena) return;
#if UNITY_EDITOR
        if (arenaCompute == null)
            arenaCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(ArenaComputePath);
#endif
        if (arenaCompute == null) return;
        var arena = new TerrainArena(arenaCompute);
        if (arena.IsValid) _arena = arena;
        else arena.Dispose();
        if (_arena != null && _drawList == null)
            _drawList = new TerrainDrawList { MaterialFor = PulledMaterialFor };
    }

    // Frees the arena once nothing can still read it: every readback lands
    // first (a collider readback's pinned range, a grown arena's retired
    // buffers). Chunks built into it then draw nothing, so the world is
    // rebuilt on the next refresh; their frees into a disposed arena are
    // ignored.
    void DisposeArena()
    {
        if (_arena == null) return;
        _gpuMesher?.SetArena(null); // a counts hop landing in the wait below takes the mesh path
        UnityEngine.Rendering.AsyncGPUReadback.WaitAllRequests();
        _arena.Dispose();
        _arena = null;
        _drawList?.ReleaseBuffers(); // the records stay; ClearAllChunks removes them with their chunks
        if (_pulledActive)
        {
            // Chunks still hold ranges of the disposed arena: rebuild the
            // world (on the next Update, i.e. once re-enabled) in whatever
            // mode applies then.
            _pulledActive = false;
            if (Application.isPlaying) _pendingRefresh = true;
        }
        SyncCameraHook();
    }

    // ------------------------------------------- vertex pulling: drawing --

    // Registered exactly while pulled chunks exist and the manager is
    // enabled: with pulling off no camera pays anything.
    void SyncCameraHook() => SetCameraHook(_pulledActive && isActiveAndEnabled);

    void SetCameraHook(bool on)
    {
        if (on == _cameraHooked) return;
        if (on) UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        else UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
        _cameraHooked = on;
    }

    // Every camera that should see terrain (TerrainDrawList.ShouldDraw: Game,
    // Scene view, the water's planar reflection) culls and draws the pulled
    // chunks for itself, shadow casters included. Gated on _pulledActive (the
    // mode the chunks were BUILT in), not on UsePulling: between an Inspector
    // toggle and the rebuild it triggers, the chunks still draw.
    void OnBeginCameraRendering(UnityEngine.Rendering.ScriptableRenderContext ctx, Camera cam)
    {
        if (!_pulledActive || _drawList == null || _arena == null || !_arena.IsValid) return;
        int layer = worldConfig ? worldConfig.terrainLayer : 0;
        if (!TerrainDrawList.ShouldDraw(cam, layer)) return;
        Light sun = TerrainSun();
        float shadowDistance = ShadowSweepDistance(cam, sun);
        _drawList.Draw(cam, _arena, layer, shadowDistance > 0f ? sun : null, shadowDistance);
    }

    // The main light, chosen as PlantScatter.MainLight chooses it:
    // RenderSettings.sun, else the brightest active directional light,
    // searched at most once a second while none is cached.
    Light TerrainSun()
    {
        if (RenderSettings.sun != null) return RenderSettings.sun;
        if (_fallbackSun != null && _fallbackSun.isActiveAndEnabled && _fallbackSun.type == LightType.Directional) return _fallbackSun;
        if (Time.realtimeSinceStartup < _fallbackSunNextSearch) return null;
        _fallbackSunNextSearch = Time.realtimeSinceStartup + 1f;
        _fallbackSun = null;
        foreach (Light l in FindObjectsByType<Light>(FindObjectsSortMode.None))   // allocates; only while no sun is set
            if (l.isActiveAndEnabled && l.type == LightType.Directional && (_fallbackSun == null || l.intensity > _fallbackSun.intensity))
                _fallbackSun = l;
        return _fallbackSun;
    }

    // URP's shadow distance when `cam` renders main-light shadows from `sun`,
    // else 0 (frustum-only cull), as PlantScatter.BuildSweptCullVolume decides.
    static float ShadowSweepDistance(Camera cam, Light sun)
    {
        if (sun == null || !sun.isActiveAndEnabled || sun.type != LightType.Directional || sun.shadows == LightShadows.None) return 0f;
        if (cam.TryGetComponent(out UnityEngine.Rendering.Universal.UniversalAdditionalCameraData camData) && !camData.renderShadows) return 0f;
        var rpa = QualitySettings.renderPipeline != null ? QualitySettings.renderPipeline : UnityEngine.Rendering.GraphicsSettings.defaultRenderPipeline;
        float d = QualitySettings.shadowDistance;
        if (rpa is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset urp)
        {
            if (!urp.supportsMainLightShadows) return 0f;
            d = urp.shadowDistance;
        }
        return d > 0f ? d : 0f;
    }

    // The material pulled chunks draw with (TerrainDrawList.MaterialFor):
    // made from _runtimeMaterial on first use when no refresh has made it yet.
    internal Material PulledTerrainMaterial
    {
        get
        {
            if (_pulledRuntimeMaterial == null && _runtimeMaterial != null) SyncPulledMaterial(_runtimeMaterial, force: true);
            return _pulledRuntimeMaterial;
        }
    }

    // Properties (and with them the keywords) from the union material, then
    // MC_TERRAIN_PULLED. Only once pulling has been used: with pulling off
    // there is no second material.
    void SyncPulledMaterial(Material m, bool force = false)
    {
        if (m == null || m != _runtimeMaterial) return;
        if (_pulledRuntimeMaterial == null)
        {
            if (!force && !_pulledActive) return;
            _pulledRuntimeMaterial = new Material(m)
            {
                name = m.name.Replace(" (Terrain Runtime)", "") + " (Terrain Pulled)",
                hideFlags = HideFlags.DontSave, // never serialized into the scene
            };
        }
        else
        {
            if (_pulledRuntimeMaterial.shader != m.shader) _pulledRuntimeMaterial.shader = m.shader;
            _pulledRuntimeMaterial.CopyPropertiesFromMaterial(m); // keywords and render queue too
        }
        _pulledRuntimeMaterial.EnableKeyword(kPulledKeyword);
        _pulledStyleMats?.SyncFromSource();
    }

    // The material of one draw bucket (TerrainDrawList.MaterialFor), from its
    // records' shipped mask: 0 is the pulled union, any other mask its own copy
    // of it (so MC_TERRAIN_PULLED comes along) with just that mask's styles.
    internal Material PulledMaterialFor(uint shippedMask)
    {
        var union = PulledTerrainMaterial;
        if (shippedMask == 0u || union == null || _styleMats == null) return union;
        _pulledStyleMats ??= new TerrainStyleMaterials(union, _styleMats.UnionMask);
        var m = _pulledStyleMats.Get(shippedMask);
        return m != null ? m : union;
    }

    void DisposePulledStyleMaterials()
    {
        _pulledStyleMats?.Dispose();
        _pulledStyleMats = null;
    }

    void DestroyPulledMaterial()
    {
        DisposePulledStyleMaterials(); // copies of it
        if (_pulledRuntimeMaterial == null) return;
#if UNITY_EDITOR
        if (!Application.isPlaying) DestroyImmediate(_pulledRuntimeMaterial);
        else Destroy(_pulledRuntimeMaterial);
#else
        Destroy(_pulledRuntimeMaterial);
#endif
        _pulledRuntimeMaterial = null;
    }

    // No chunk and no job exists yet (or any more): the build mode can be
    // chosen without a rebuild.
    bool NothingBuilt() =>
        _chunks.Count == 0 && _retiring.Count == 0 && _inFlight.Count == 0 && _gpuPending.Count == 0 &&
        _readyForMeshing.Count == 0 && _gpuInFlightBatches.Count == 0 && _gpuMeshPending.Count == 0 &&
        _gpuMeshBatches.Count == 0 && _readyToApply.Count == 0 && _heldBuilds.Count == 0;

    // Inspector tweaks to any Biome / density-field asset hot-reload the world.
    void OnTerrainTuningChanged()
    {
        if (Application.isPlaying && isActiveAndEnabled)
            _pendingRefresh = true;
    }

    // A RUNTIME COPY of the terrain material, shared by every chunk renderer.
    //
    // This used to be a MaterialPropertyBlock stamped onto each renderer via
    // SetPropertyBlock. That silently disabled the SRP Batcher for all ~1300
    // chunk renderers: SandTerrain.shader is batcher-compatible (it declares a
    // proper CBUFFER_START(UnityPerMaterial)), but a per-renderer property
    // block forces that renderer off the batched path entirely -- and the
    // block held no per-chunk data at all. Every chunk got the SAME values,
    // so the whole override mechanism was buying nothing and costing the
    // batcher.
    //
    // An instance (not the asset) keeps the original "no asset mutation"
    // property: the .mat on disk is never written to, the copy lives and dies
    // with this manager. Since all chunks share this ONE material, the SRP
    // Batcher can now put them in one batch.
    //
    // PerChunk style materials (StyleMaterialMode) add up to ShippedMasks
    // copies of it, one per style mask (_styleMats), still no property blocks:
    // the batcher then batches per variant. This material stays the union and
    // every fallback, and is what TerrainMaterial returns.
    Material _runtimeMaterial;
    Material _runtimeMaterialSource; // what _runtimeMaterial was copied from, so a changed source is detected

    // Per-chunk style materials: copies of _runtimeMaterial keyed by shipped
    // style mask (TerrainStyleMaterials), created and disposed with it. The
    // union (and every fallback) is _runtimeMaterial itself.
    TerrainStyleMaterials _styleMats;
    // The same per-mask copies of the PULLED union material. Null until a
    // pulled chunk draws with its own mask; disposed with either source.
    TerrainStyleMaterials _pulledStyleMats;
    // The snapshot every job's mask is computed from, and its version. Bumped
    // when the snapshot changes (WriteBiomeMaterialProps); a chunk whose mask
    // carries another version renders with the union. default (invalid) in
    // WorldUnion mode: no mask is computed at all then, on the CPU or the GPU.
    BiomeStyleMaskParams _styleParams;
    int _styleParamsVersion;

    // The material the chunks render with: the runtime copy, else its source (read-only; caves' CaveDripstones
    // draws its baked dripstone/rock meshes with it so they colour-match the terrain).
    public Material TerrainMaterial => _runtimeMaterial != null ? _runtimeMaterial : SourceTerrainMaterial;

    // The material a chunk should render with if we cannot make a runtime
    // copy: the BiomeWorld choice, else whatever the prefab itself carries.
    Material SourceTerrainMaterial
    {
        get
        {
            var world = ActiveBiomeWorld;
            if (world != null && world.terrainMaterial != null) return world.terrainMaterial;
            if (chunkPrefab == null) return null;
            var r = chunkPrefab.GetComponent<MeshRenderer>();
            return r != null ? r.sharedMaterial : null;
        }
    }

    // Creates/refreshes the shared runtime material and pushes the current
    // biome data into it. Replaces BuildBiomeMaterialProps + ApplyBiomeProps.
    void RefreshTerrainMaterial()
    {
        Material source = SourceTerrainMaterial;
        if (source == null) { DestroyRuntimeMaterial(); SetStyleParams(default); return; }

        // The null test also catches the Unity-destroyed case (editor domain
        // reload), which is why OnEnable calls this.
        if (_runtimeMaterial == null || _runtimeMaterialSource != source)
        {
            DestroyRuntimeMaterial();
            _runtimeMaterial = new Material(source)
            {
                name = source.name + " (Terrain Runtime)",
                hideFlags = HideFlags.DontSave, // never serialized into the scene
            };
            _runtimeMaterialSource = source;
        }

        WriteBiomeMaterialProps(_runtimeMaterial);

        // Existing chunks still point at the previous instance (or a destroyed
        // one, after a domain reload), and with per-chunk materials at a cache
        // that may just have been rebuilt or a mask whose version just went
        // stale. Rebinding is cheap and only happens on field (re)creation,
        // enable and tuning refreshes, never per frame.
        RebindTerrainMaterial();
    }

    void RebindTerrainMaterial()
    {
        foreach (var chunk in _chunks.Values) ApplyTerrainMaterial(chunk);
        foreach (var e in _retiring.Values) if (e.chunk != null) ApplyTerrainMaterial(e.chunk);
    }

    void DestroyRuntimeMaterial()
    {
        DisposeStyleMaterials();
        DestroyPulledMaterial();
        if (_runtimeMaterial == null) { _runtimeMaterialSource = null; return; }
#if UNITY_EDITOR
        if (!Application.isPlaying) DestroyImmediate(_runtimeMaterial);
        else Destroy(_runtimeMaterial);
#else
        Destroy(_runtimeMaterial);
#endif
        _runtimeMaterial = null;
        _runtimeMaterialSource = null;
    }

    // Push biome data for rendering. Two destinations:
    //  - shader GLOBALS (PublishBiomeShadingGlobals): biome selection
    //    parameters and the per-biome table (style, palette, sharpness, height
    //    lines). Globals because the terrain shader, the grass shaders and any
    //    future reader all evaluate "which biome is here" from world position
    //    with the same function (Shaders/Compute/BiomeSelect.hlsl) and none of
    //    it is per-material data. There is no per-vertex biome channel any
    //    more, so there is no channel cap: BiomeDensityField.MaxBiomes is the
    //    only limit. See BIOME_SHADING.md.
    //  - the shared runtime material: the few style-level textures a biome
    //    can supply (sand albedo/normal, alien pebbles, canyon floor tint).
    //    These are per STYLE, not per biome -- the last biome using a style
    //    wins -- which is the remaining known limitation.
    // No asset mutation; the .mat on disk is never touched.
    void WriteBiomeMaterialProps(Material m)
    {
        var world = ActiveBiomeWorld;
        if (m == null) return;
        if (world == null || world.biomes == null)
        {
            // No biome list: one material, no masks (as before, untouched keywords).
            DisposeStyleMaterials();
            SetStyleParams(default);
            SyncPulledMaterial(m);
            return;
        }

        // Planet mode: tell the shader to use radial "up" instead of world Y
        // for slope tinting / sediment banding (see SandTerrain.shader's
        // Frag). Left at the shader's defaults (flat world) otherwise.
        var planet = ActivePlanet;
        // Explicit else: unlike a property block (rebuilt from scratch every
        // time), the material persists, so leaving these unset would strand a
        // stale planet setup on it after switching back to a flat world.
        if (planet != null)
        {
            m.SetFloat("_UseSphericalUp", 1f);
            m.SetVector("_PlanetCenter", new Vector4(planet.center.x, planet.center.y, planet.center.z, 0f));
        }
        else
        {
            m.SetFloat("_UseSphericalUp", 0f);
            m.SetVector("_PlanetCenter", Vector4.zero);
        }

        int n = world.BiomeCount;
        for (int i = 0; i < n; i++)
        {
            var b = world.biomes[i];
            if (b == null) continue;
            switch (b.surfaceStyle)
            {
                case Biome.SurfaceStyle.Sand:
                    if (b.albedo != null) m.SetTexture("_MainTex", b.albedo);
                    if (b.normalMap != null) m.SetTexture("_NormalTex", b.normalMap);
                    break;
                case Biome.SurfaceStyle.Canyon:
                    m.SetColor("_CanyonFloorColor", b.colorFlat);
                    break;
                case Biome.SurfaceStyle.Alien:
                    if (b.albedo != null) m.SetTexture("_PebbleTex", b.albedo);
                    if (b.normalMap != null) m.SetTexture("_PebbleNormal", b.normalMap);
                    break;
                default:
                    break; // Frost, Dolomite, Mountain, DesertMountain: fully driven by the table
            }
        }

        uint union = ApplyStyleKeywords(m, world);
        PublishBiomeShadingGlobals(world, planet);

        // Per-chunk materials: copies of `m` with the chunk's own style keywords.
        // Rebuilt when the union or the source changes, else re-synced with the
        // property values just written.
        if (_styleMats == null || _styleMats.Source != m || _styleMats.UnionMask != union)
        {
            DisposeStyleMaterials();
            _styleMats = new TerrainStyleMaterials(m, union);
        }
        else _styleMats.SyncFromSource();

        // ORDER: the GPU sampler's world buffers must already describe this
        // world (RefreshGpuParams runs first in EnsureField and
        // ApplyPendingRefresh): the mask kernel reads its selection params from
        // them, and the version pushed here vouches for every later dispatch.
        SetStyleParams(EffectiveStyleMaterials == StyleMaterialMode.PerChunk
            ? BiomeStyleMaskParams.From(world, planet) : default);

        // The pulled union material: these properties, then MC_TERRAIN_PULLED.
        SyncPulledMaterial(m);
    }

    // New mask snapshot: bump the version when it changed (masks from the old
    // one then render with the union until rebuilt) and push it to the GPU
    // mesher. Unchanged params keep the version, so the masks already drawn
    // stay valid (an OnEnable or a tuning refresh that does not touch biome
    // selection costs nothing).
    void SetStyleParams(BiomeStyleMaskParams p)
    {
        if (!p.Equals(_styleParams))
        {
            _styleParams = p;
            _styleParamsVersion++;
        }
        _gpuMesher?.SetStyleMaskParams(_styleParams, _styleParamsVersion);
    }

    void DisposeStyleMaterials()
    {
        _styleMats?.Dispose();
        _styleMats = null;
        DisposePulledStyleMaterials(); // same union mask
    }

    // The material a chunk renders with, from its drawn mesh's style mask and
    // the params version that mask was computed under. The union material
    // (_runtimeMaterial) in WorldUnion mode, without a cache, for mask 0 (empty,
    // unknown), for a stale version, and for any mask that ships as the union
    // (more than MaxShippedStyles styles). Null only without a runtime material.
    internal Material StyleMaterialFor(uint chunkMask, int maskVersion)
    {
        uint shipped = ShippedStyleMaskFor(chunkMask, maskVersion);
        if (shipped == 0u) return _runtimeMaterial;
        var m = _styleMats.Get(shipped);
        return m != null ? m : _runtimeMaterial;
    }

    // The style mask a chunk ships with, 0 for every case that means the union
    // (see StyleMaterialFor). Pulled chunks carry it as their bucket key.
    internal uint ShippedStyleMaskFor(uint chunkMask, int maskVersion)
    {
        if (EffectiveStyleMaterials != StyleMaterialMode.PerChunk || _styleMats == null || _runtimeMaterial == null ||
            !TerrainStyleMaterials.MaskIsCurrent(chunkMask, maskVersion, _styleParamsVersion))
            return 0u;
        uint union = _styleMats.UnionMask;
        uint shipped = BiomeStyleMask.ShippedMask(chunkMask, union);
        return shipped == union ? 0u : shipped;
    }

    // Tests only (TerrainStyleMaterialsTests): the state RefreshTerrainMaterial
    // would build, without a world. Takes ownership of both materials.
    internal void SetStyleMaterialsForTest(Material union, TerrainStyleMaterials mats, int version)
    {
        _runtimeMaterial = union;
        _styleMats = mats;
        _styleParamsVersion = version;
    }

    // Enables, on the runtime material copy, only the shading modules this
    // world's biomes use (Biomes/BiomeEvaluate.hlsl): every terrain variant
    // then compiles a fraction of the uber shader. No biomes = no keywords =
    // every module (the shader's fallback). Returns the enabled styles as a
    // mask: the union the per-chunk materials round up to. One definition,
    // TerrainStyleMaterials.WorldUnion, shared with the build carriers: an
    // empty slot counts as Sand, because the shader shades it as style 0.
    internal static uint ApplyStyleKeywords(Material m, BiomeDensityField world)
    {
        var kws = BiomeStyleMask.StyleKeywords;
        uint used = TerrainStyleMaterials.WorldUnion(world);
        if (m == null) return used;
        for (int s = 0; s < kws.Length; s++)
        {
            if ((used & (1u << s)) != 0u) m.EnableKeyword(kws[s]);
            else m.DisableKeyword(kws[s]);
        }
        return used;
    }

    // Publishes the selection parameters and the per-biome shading table as
    // shader globals. Mirrors Shaders/Biomes/BiomeSelectGlobals.hlsl field
    // for field; keep the two in lockstep. Height lines are ABSOLUTE local
    // heights, which in globe mode means distance from the planet centre --
    // hence the radius added here, once, rather than in every shader.
    //
    // Colours: Biome.colorFlat/colorSteep are Inspector colours, authored in
    // sRGB. SetGlobalVectorArray copies floats verbatim (unlike SetColor, which
    // converts in a Linear project), so they are converted here, once, with
    // ShadingColor -- the shaders use _BiomeShadeFlat/Steep as linear albedo
    // next to material colours (_MtnSnowColor, _DoloScreeColor, ...) that Unity
    // has already converted. Here rather than in SandTerrain.shader: the values
    // are full floats (no banding to avoid) and the shader would otherwise pay
    // a pow per biome per pixel.
    public static void PublishBiomeShadingGlobals(BiomeDensityField world, PlanetField planet)
    {
        int max = BiomeDensityField.MaxBiomes;
        int n = world != null ? world.BiomeCount : 0;
        float r = planet != null ? planet.radius : 0f;

        Shader.SetGlobalVector("_BiomeSelParams", world != null
            ? new Vector4(world.seed, world.regionScale, world.sharpness, n)
            : new Vector4(0f, 1f, 1f, 0f));
        Shader.SetGlobalVector("_BiomeSelPlanet", planet != null
            ? new Vector4(planet.center.x, planet.center.y, planet.center.z, planet.radius)
            : Vector4.zero);
        Shader.SetGlobalVector("_BiomeSelFlags", new Vector4(planet != null ? 1f : 0f,
            world != null ? world.edgeBand : 0f, world != null ? world.edgeHeight : 0f, 0f));

        var bias = new float[max];
        var a = new Vector4[max];
        var flat = new Vector4[max];
        var steep = new Vector4[max];
        var lines = new Vector4[max];
        for (int i = 0; i < max; i++)
        {
            var b = world != null && i < n ? world.biomes[i] : null;
            bias[i] = b != null ? b.bias : -10f; // same "unassigned" bias the CPU softmax uses
            if (b == null) { a[i] = new Vector4(0f, 1f, 0f, 0f); continue; }
            a[i] = new Vector4((float)b.surfaceStyle, Mathf.Max(0.01f, b.blendSharpness), b.hardness, (float)b.rockCover);
            flat[i] = ShadingColor(b.colorFlat);
            steep[i] = ShadingColor(b.colorSteep);
            switch (b.surfaceStyle)
            {
                case Biome.SurfaceStyle.Dolomite:
                {
                    // meadow/rock line: DolomiteVolumeField.meadowLine, or an
                    // ErodedHeightField's grassLine (the eroded Dolomites)
                    if (b.terrain is ErodedHeightField eroDolo)
                        lines[i] = new Vector4(r + eroDolo.baseHeight + eroDolo.grassLine, Mathf.Max(1f, eroDolo.grassLineBlend), 0f, 0f);
                    else
                    {
                        var dolo = b.terrain as DolomiteVolumeField;
                        float line = r + (dolo != null ? dolo.baseHeight + dolo.meadowLine : 40f);
                        lines[i] = new Vector4(line, dolo != null ? dolo.meadowLineBlend : 20f, 0f, 0f);
                    }
                    break;
                }
                case Biome.SurfaceStyle.Mountain:
                {
                    var ero = b.terrain as ErodedHeightField;
                    float b0 = r + (ero != null ? ero.baseHeight : 0f);
                    lines[i] = new Vector4(b0 + (ero != null ? ero.snowLine : 140f), ero != null ? ero.snowBlend : 35f,
                                           b0 + (ero != null ? ero.grassLine : 110f), ero != null ? ero.grassLineBlend : 60f);
                    break;
                }
                case Biome.SurfaceStyle.DesertMountain:
                {
                    var ero = b.terrain as ErodedHeightField;
                    bool sand = ero != null && ero.sandEnabled;
                    lines[i] = new Vector4(sand ? r + ero.sandLevel + ero.sandAmp : -1e9f, sand ? Mathf.Max(1f, ero.sandBlend) : 1f, 0f, 0f);
                    break;
                }
                case Biome.SurfaceStyle.PebbleCanyon:
                {
                    // one pebble canyon per world: its texture and scale as globals (BiomePebbleCanyon.hlsl)
                    var pc = b.terrain as PebbleCanyonField;
                    float s = pc != null ? Mathf.Max(0.01f, pc.scale) : 3f;
                    if (b.albedo != null) Shader.SetGlobalTexture("_PCanTex", b.albedo);
                    if (pc != null && pc.pebbleTexture != null) Shader.SetGlobalTexture("_PCanPebble", pc.pebbleTexture);
                    if (pc != null && pc.pebbleDerivTexture != null) Shader.SetGlobalTexture("_PCanPebbleD", pc.pebbleDerivTexture);
                    if (pc != null && pc.organicDerivTexture != null) Shader.SetGlobalTexture("_PCanOrgD", pc.organicDerivTexture);
                    Shader.SetGlobalVector("_PCanParams", new Vector4(s, r, 1f / (6f * s), 0f));
                    Shader.SetGlobalVector("_PCanShade", pc != null ? new Vector4(pc.pebbleNormal, pc.organicBump, pc.crevice, 0f) : new Vector4(0.65f, 1f, 1f, 0f));
                    lines[i] = Vector4.zero;
                    break;
                }
                case Biome.SurfaceStyle.Sulfur:
                {
                    // one sulfur field per world: its ground, rock regions, shading and
                    // colours as globals (BiomeSulfur.hlsl evaluates the field per pixel)
                    if (b.terrain is SulfurField sf) sf.PublishShaderGlobals();
                    lines[i] = Vector4.zero;
                    break;
                }
                default:
                    lines[i] = Vector4.zero;
                    break;
            }
        }
        Shader.SetGlobalVector("_BiomeSelBias0", new Vector4(bias[0], bias[1], bias[2], bias[3]));
        Shader.SetGlobalVector("_BiomeSelBias1", new Vector4(bias[4], bias[5], bias[6], bias[7]));
        // Lab tiles: flat worlds only (planets keep sphere selection), count 0 = off.
        Vector4 tiles = Vector4.zero, tiles0 = new Vector4(-1f, -1f, -1f, -1f), tiles1 = tiles0;
        if (world != null && planet == null) world.GetLabTileVectors(out tiles, out tiles0, out tiles1);
        Shader.SetGlobalVector("_BiomeSelTiles", tiles);
        Shader.SetGlobalVector("_BiomeSelTiles0", tiles0);
        Shader.SetGlobalVector("_BiomeSelTiles1", tiles1);
        Shader.SetGlobalVectorArray("_BiomeShadeA", a);
        Shader.SetGlobalVectorArray("_BiomeShadeFlat", flat);
        Shader.SetGlobalVectorArray("_BiomeShadeSteep", steep);
        Shader.SetGlobalVectorArray("_BiomeShadeLines", lines);
        TerrainMaterialStack.Publish(world, planet);
    }

    // An sRGB-authored Color as the linear value a shader should shade with,
    // exactly what Material.SetColor uploads: converted in a Linear project,
    // passed through in a Gamma one. For colours sent with SetVector(Array).
    public static Vector4 ShadingColor(Color srgb)
    {
        return QualitySettings.activeColorSpace == ColorSpace.Linear ? (Vector4)srgb.linear : (Vector4)srgb;
    }

    // Lets a BiomeWorld asset pick which material (and therefore shader) the
    // whole world renders with, instead of that being fixed on the chunk
    // prefab. Falls back to the prefab's own material when unset.
    void ApplyTerrainMaterial(MarchingChunk chunk)
    {
        if (chunk == null) return;
        // Pulled: the renderer is off and the material is resolved per bucket
        // at draw time (PulledMaterialFor), from the mask set here. A chunk
        // going back to the mesh path gets its material here again
        // (CreateChunk sets Arena first).
        if (chunk.Arena != null)
        {
            chunk.DrawShippedMask = ShippedStyleMaskFor(chunk.StyleMask, chunk.StyleMaskVersion);
            return;
        }
        var r = chunk.GetComponent<MeshRenderer>();
        if (r == null) return;

        // A pooled chunk (or one left over from a previous session) can still
        // be carrying the property block this used to set. One stale block is
        // enough to keep that renderer out of the SRP Batcher, so clear it
        // unconditionally -- a no-op when there is none.
        r.SetPropertyBlock(null);

        // Per-chunk materials: the chunk's drawn style mask picks it (the union
        // material in WorldUnion mode, for mask 0 or a stale mask).
        var mat = StyleMaterialFor(chunk.StyleMask, chunk.StyleMaskVersion);
        // Snow and prints in sand are further materials behind it (Scripts/Snow/SnowOver.cs).
        if (mat != null) TerrainOver.Ground(r, mat);
    }

    void EnsureField()
    {
        if (_modSystem == null)
        {
            _modSystem = new TerrainModificationSystem(CellSize, modShortTermSeconds) { maxDepth = modMaxDepth };
            _modSystem.RegionModified += OnRegionModified;
        }
        if (_modSystem.baseField == null) _modSystem.baseField = BaseField;

        // Wrappers can survive a domain reload (recompile / play transition)
        // with their non-serialized cache references lost, or point at an old
        // base field. Detect and rebuild instead of crashing mid-mesh.
        bool stale = _renderField != null &&
                     (!_renderField.IsValid || _renderField.source != BaseField);
        if (stale || (_physicsField != null && !_physicsField.IsValid))
        {
            DestroyField(ref _renderField);
            DestroyField(ref _physicsField);
        }

        if (_renderField == null && BaseField != null)
        {
            _renderField = ModifiedDensityField.Create(BaseField, _modSystem.visual, _modSystem.physical);
            _physicsField = ModifiedDensityField.Create(BaseField, _modSystem.physical);
            // GPU params first: WriteBiomeMaterialProps pushes a new style
            // version to the mesher, which must find the sampler's world
            // buffers already refreshed (see SetStyleParams).
            RefreshGpuParams();
            RefreshTerrainMaterial();
        }
    }

    // Rebuilds the GPU sampler's persistent per-world parameter buffers.
    // Cheap to call speculatively (no-ops if densityCompute is unset); a
    // stale buffer would mean the GPU path silently drifts from whatever
    // the CPU fields' current Inspector values are, so this has to run
    // whenever those can have changed -- field (re)creation here, and
    // TerrainTuning changes (see the _pendingRefresh handling in Update()).
    void RefreshGpuParams()
    {
        if (_gpuSampler == null)
        {
            if (densityCompute == null) return;
            _gpuSampler = new TerrainGpuSampler(densityCompute);
        }
        _gpuSampler.RefreshWorldParams(BaseField);

        // Created once and kept: its own availability check consults the
        // sampler every call, so a world that only becomes GPU-capable later
        // still picks it up.
        if (_gpuMesher == null && meshCompute != null)
        {
#if UNITY_EDITOR
            if (styleMaskCompute == null)
                styleMaskCompute = UnityEditor.AssetDatabase.LoadAssetAtPath<ComputeShader>(StyleMaskComputePath);
#endif
            _gpuMesher = new TerrainGpuMesher(meshCompute, _gpuSampler, styleMaskCompute);
            // The current snapshot; the RefreshTerrainMaterial that follows
            // every call of this pushes (and if need be bumps) it again.
            _gpuMesher.SetStyleMaskParams(_styleParams, _styleParamsVersion);
        }

        // Vertex pulling: the mode is chosen here only while nothing is built
        // (the first refresh); afterwards a change goes through
        // ApplyPendingRefresh, which rebuilds the world.
        EnsurePulled();
        if (UsePulling != _pulledActive && NothingBuilt()) _pulledActive = UsePulling;
        _gpuMesher?.SetArena(_pulledActive ? _arena : null);
        SyncCameraHook();
    }

    static void DestroyField(ref ModifiedDensityField f)
    {
        if (f == null) { return; }
#if UNITY_EDITOR
        if (!Application.isPlaying) DestroyImmediate(f);
        else Destroy(f);
#else
        Destroy(f);
#endif
        f = null;
    }

    void Start()
    {
        if (Application.isPlaying)
        {
            CleanupStaleChildren();
            if (usePooling) PrewarmPool();
        }

        RecomputeTargets();

        // Generate the player's immediate surroundings synchronously so there
        // is ground (and a collider) to stand on; the rest streams in.
        if (groundAtStart && _boxesValid && target)
        {
            float s0 = LevelChunkSize(0);
            var c = FloorCoord(target.position, s0);
            var keys = new List<ChunkKey>();
            for (int dz = -1; dz <= 1; dz++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        keys.Add(new ChunkKey { level = 0, coord = c + new Vector3Int(dx, dy, dz) });
            BuildBatchSync(keys);
            SweepRetiring(); // show it now: it was built hidden, and nothing it replaces is drawn
        }
    }

    void OnDestroy()
    {
        DestroyRuntimeMaterial();
        // Let in-flight tasks finish so pooled jobs aren't mutated mid-build.
        _workers?.Dispose(); _workers = null;   // chunks not begun are dropped
        foreach (var f in _inFlight)
        {
            try { f.task?.Wait(1000); } catch { }
        }
        _inFlight.Clear();

        DestroyField(ref _renderField);
        DestroyField(ref _physicsField);
        _gpuMesher?.Dispose();
        DisposeArena(); // after every readback (it waits on them); OnDisable normally did it already
        SetCameraHook(false);
        _drawList?.Dispose();
        _gpuSampler?.Dispose();
    }

    void CleanupStaleChildren()
    {
        // Chunks serialized into the scene from edit mode aren't tracked at
        // play start; destroy them so they don't overlap fresh terrain.
        var stale = GetComponentsInChildren<MarchingChunk>(true);
        foreach (var ch in stale)
            if (ch) Destroy(ch.gameObject);
    }

    void OnValidate()
    {
        if (isActiveAndEnabled) _pendingRefresh = true;
    }

    // Rebuilds every chunk in place. It used to clear _generatedNeeds, but
    // that now means "no current mesh": every drawn chunk would turn into a
    // remask and the whole world into one swap group, held until all of it
    // had rebuilt. Dirty keeps the recorded masks, so each rebuild applies the
    // moment it lands, as before; _dirtyPhysics re-cooks the colliders the way
    // a structural rebuild did.
    void MarkAllForRebuild()
    {
        foreach (var key in _chunks.Keys)
        {
            _dirtyPhysics.Add(key);
            _dirtyNotBefore[key] = 0f;
            if (_dirty.Add(key)) _dirtyJobs.Add(key);
        }
    }

    // Full-regen path shared by OnValidate/TerrainTuning changes. Everything
    // here is idempotent, so it is safe to call speculatively.
    void ApplyPendingRefresh()
    {
        _pendingRefresh = false;
        // Vertex pulling switched (or its arena was lost): every chunk and
        // job of the old mode goes, and the world streams back in the new
        // one (Update recomputes the targets: the boxes are invalid now).
        EnsurePulled();
        if (UsePulling != _pulledActive)
        {
            ClearAllChunks();
            _pulledActive = UsePulling;
            if (!_pulledActive) DisposeArena();
            SyncCameraHook();
        }
        MarkAllForRebuild(); // settings may have changed: regenerate all (streamed)
        _boxesValid = false;
        RefreshGpuParams(); // keep GPU tunables in sync with whatever triggered this
        RefreshTerrainMaterial(); // ditto for the shader-side biome palette / planet params
        _densityCache.Clear(); // base density itself may have changed -- every cached entry is now potentially stale
        _gpuGeneration++; // any already-dispatched batch's readback now reflects the pre-refresh params -- see field comment
    }

    void Update()
    {
        _arena?.BeginFrame(); // fenced ranges come back, retired buffers go
        if (!target) return;
        TerrainMaterialStack.UpdateUVOrigin(target.position); // globe-precision texture coordinates

        if (_pendingRefresh) ApplyPendingRefresh();

        if (BoxesChanged())
        {
            RecomputeTargets(); // only when the player crosses a clipmap boundary
            Level0BoxChanged?.Invoke();
        }

        PrefetchCaveMouths();
        ApplyCompletedBuilds();
        PumpColliderBakes();
        DispatchBuilds();
        StageGpuBatch();
        StageGpuMeshBatch();
        PumpMeshingQueue();
        SweepRetiring();

        if (_modSystem != null && Time.time - _lastFlush > modFlushInterval)
        {
            _lastFlush = Time.time;
            _modSystem.SetShortTermSeconds(modShortTermSeconds);
            _modSystem.maxDepth = modMaxDepth;
            _modSystem.Flush(Time.time);
        }
    }

    // Caves (Task 5 fix): cliff mouths are found by a search on the uncarved
    // ground (~1300 samples each). Queue the ones round the viewer for the
    // network's background thread whenever the viewer enters a new cave
    // cell, so the main thread's own samples (colliders, probes) find them
    // built. Hashing only when nothing is missing.
    Vector3Int _caveViewerCell = new Vector3Int(int.MinValue, 0, 0);
    CaveNetwork _caveNet;

    void PrefetchCaveMouths()
    {
        var net = BaseField is BiomeDensityField bf ? bf.CaveNetworkOrNull()
                : BaseField is PlanetField pf ? pf.CaveNetworkOrNull() : null;
        if (net == null) return;
        if (net != _caveNet) { _caveNet = net; _caveViewerCell = new Vector3Int(int.MinValue, 0, 0); }   // a replaced network starts unprefetched
        Vector3 p = target.position;
        var cell = Vector3Int.FloorToInt(p / net.CellSize);
        if (cell == _caveViewerCell) return;
        if (net.PrefetchMouths(p, 2)) _caveViewerCell = cell;   // retried each frame until all are resolved
    }

    // Convenience wrapper; prefer Modifications.StampSphere/StampLine directly.
    // depth > 0 lowers the terrain around center (visual-only by default).
    public void ModifyTerrain(Vector3 center, float radius, float depth, bool affectsPhysics = false)
    {
        Modifications.StampSphere(center, radius, depth, affectsPhysics);
    }

    // Remesh every generated chunk (at every level) whose samples or gradients
    // can see the edit. Coarser levels must be included: they sample the same
    // field, and skipping them would open seams at LOD boundaries crossing the
    // edit. Colliders only re-cook for physics-affecting edits.
    void OnRegionModified(Bounds bounds, bool affectsPhysics)
    {
        for (int k = 0; k < Levels; k++)
        {
            float S = LevelChunkSize(k);
            float cellK = S / CellsPerChunk.x;
            float pad = CellSize /* trilinear support */ + 0.5f * cellK /* gradient eps */;

            Vector3Int qMin = FloorCoord(bounds.min - Vector3.one * pad, S);
            Vector3Int qMax = FloorCoord(bounds.max + Vector3.one * pad, S);
            for (int z = qMin.z; z <= qMax.z; z++)
                for (int y = qMin.y; y <= qMax.y; y++)
                    for (int x = qMin.x; x <= qMax.x; x++)
                    {
                        var key = new ChunkKey { level = k, coord = new Vector3Int(x, y, z) };
                        // Generated chunks need a remesh; so do chunks whose
                        // FIRST build is currently anywhere in the pipeline
                        // (GPU-pending, GPU-in-flight, ready-for-meshing, or
                        // CPU-in-flight) -- it may have already sampled
                        // pre-edit data at whatever stage it's at, and
                        // without this the edit is silently lost for that
                        // chunk: a permanent crack.
                        if (!_generatedNeeds.ContainsKey(key) && !IsPendingAnywhere(key)) continue;
                        if (affectsPhysics) { _dirtyPhysics.Add(key); if (Application.isPlaying) _editKeys.Add(key); }
                        if (_dirty.Add(key))
                        {
                            _dirtyJobs.Add(key);
                            // Visual-only edits coalesce: rebuild at most every
                            // visualEditRebuildInterval per chunk, so a sprint's
                            // stamp stream (30+/s) batches instead of flooding
                            // the workers. Physical edits rebuild immediately.
                            float notBefore = 0f;
                            if (!affectsPhysics && _lastDirtyDispatch.TryGetValue(key, out float last))
                                notBefore = last + visualEditRebuildInterval;
                            _dirtyNotBefore[key] = notBefore;
                        }
                        else if (affectsPhysics)
                        {
                            _dirtyNotBefore[key] = 0f; // upgrade pending visual to immediate
                        }
                    }
        }
    }

    // ========================================================================
    // Clipmap boxes. Built bottom-up: level 0 tracks the player (snapped to
    // 2-chunk alignment); each parent box wraps the child with >= 1-chunk
    // margins on an even-aligned position. Verified: parity, margins and
    // player containment hold for all positions with Extent >= 6.
    // ========================================================================
    void ComputeBoxes(Vector3 p, Vector3Int[] dst)
    {
        int L = Levels, E = Extent;
        float s1 = LevelChunkSize(1);
        Vector3Int c0 = FloorCoord(p + Vector3.one * (0.5f * s1), s1);
        int half = 2 * (E / 4);
        dst[0] = 2 * c0 - new Vector3Int(half, half, half);

        for (int k = 1; k < L; k++)
        {
            Vector3Int c = dst[k - 1];
            dst[k] = new Vector3Int(
                ParentAxis(c.x, E),
                ParentAxis(c.y, E),
                ParentAxis(c.z, E));
        }
    }

    static int ParentAxis(int childMin, int E)
    {
        int c = childMin >> 1;            // hole min in parent-level units (childMin is even)
        int lo = c - E / 2 + 1, hi = c - 1;
        int mn = Mathf.Clamp(c - E / 4, lo, hi);
        if ((mn & 1) != 0) mn = (mn + 1 <= hi) ? mn + 1 : mn - 1;
        return mn;
    }

    bool BoxesChanged()
    {
        if (_boxMin == null || _boxMin.Length != Levels)
        {
            _boxMin = new Vector3Int[Levels];
            _boxScratch = new Vector3Int[Levels];
            _boxesValid = false;
        }
        ComputeBoxes(target.position, _boxScratch);
        bool changed = !_boxesValid;
        for (int k = 0; k < Levels && !changed; k++)
            if (_boxScratch[k] != _boxMin[k]) changed = true;
        if (!changed) { _gateSince = -1f; return false; }
        if (_boxesValid && HoldBoxes()) return false;
        _gateSince = -1f;
        _boxScratch.CopyTo(_boxMin, 0);
        _boxesValid = true;
        return true;
    }

    // Keep the current boxes for now? Only while a group that swaps drawn
    // terrain is pending, the viewer is still well inside the level-0 box,
    // and not for longer than kSwapGateSeconds.
    bool HoldBoxes()
    {
        if (_swap.PendingStrict == 0) return false;
        // A group waiting on a chunk that keeps failing is not worth holding
        // for: it may never commit, and the clipmap must not freeze for it.
        int pending = _swap.PendingStrict;
        if (_slowCycles.Count > 0)
        {
            _isStuck ??= k => _failTotal.TryGetValue(k, out int n) && n >= kStuckFailures;
            pending = _swap.PendingStrictWithout(_isStuck);
            if (pending == 0) return false;
        }
        float now = Time.realtimeSinceStartup;
        if (_gateSince < 0f) _gateSince = now;
        Vector3 v = target.position / LevelChunkSize(0) - (Vector3)_boxMin[0];
        return LodSwapPlanner.HoldBoxes(pending, now - _gateSince, kSwapGateSeconds, v, kSwapGateMargin, Extent);
    }

    bool InBox(int level, Vector3Int q)
    {
        var d = q - _boxMin[level];
        int E = Extent;
        return d.x >= 0 && d.x < E && d.y >= 0 && d.y < E && d.z >= 0 && d.z < E;
    }

    // Is the land drawn at this place, as fine as it belongs there now? For what lies on it (WorldRocks): until then it would
    // hang in the air. Outside all boxes nothing is ever built here: true.
    public bool ShowsLandAt(Vector3 worldPos)
    {
        if (!_boxesValid || _boxMin == null || _boxMin.Length != Levels) return false;
        for (int k = 0; k < Levels; k++)
        {
            var key = new ChunkKey { level = k, coord = FloorCoord(worldPos, LevelChunkSize(k)) };
            if (InBox(k, key.coord)) return _generatedNeeds.ContainsKey(key) && _chunks.TryGetValue(key, out var c) && c != null && c.IsVisible;
        }
        return true;
    }

    // Is this level-k cell covered by the finer level's box?
    bool CoveredByFiner(int level, Vector3Int q)
    {
        if (level == 0) return false;
        var holeMin = _boxMin[level - 1] / 2; // exact: box mins are even
        var d = q - holeMin;
        int h = Extent / 2;
        return d.x >= 0 && d.x < h && d.y >= 0 && d.y < h && d.z >= 0 && d.z < h;
    }

    bool IsDesired(ChunkKey key) => InBox(key.level, key.coord) && !CoveredByFiner(key.level, key.coord);

    // ========================================================================
    // Target computation. Runs only when a clipmap box moves (or settings
    // change): releases out-of-range chunks and queues changed ones near-first.
    // ========================================================================
    void RecomputeTargets()
    {
        if (!worldConfig || !chunkPrefab || !target) return;
        EnsureField();
        if (_renderField == null)
        {
            Debug.LogWarning("[MCChunkManager] No density field assigned (worldConfig.defaultDensity or chunk prefab).");
            return;
        }
        if (!_boxesValid) BoxesChanged();

        int L = Levels, E = Extent;

        _needed.Clear();
        for (int k = 0; k < L; k++)
            for (int z = 0; z < E; z++)
                for (int y = 0; y < E; y++)
                    for (int x = 0; x < E; x++)
                    {
                        var q = _boxMin[k] + new Vector3Int(x, y, z);
                        if (!CoveredByFiner(k, q))
                            _needed.Add(new ChunkKey { level = k, coord = q });
                    }

        // Retire chunks that fell out of the target set. They stay visible
        // until the commit that reveals what covers them (see SweepRetiring).
        _removeScratch.Clear();
        foreach (var kv in _chunks)
            if (!_needed.Contains(kv.Key)) _removeScratch.Add(kv.Key);
        foreach (var key in _removeScratch)
        {
            var e = new RetiringChunk { key = key, chunk = _chunks[key] };
            _generatedNeeds.TryGetValue(key, out e.needsMask);
            _retiring[key] = e;
            _chunks.Remove(key);
            _generatedNeeds.Remove(key);
            _dirty.Remove(key);
            _dirtyPhysics.Remove(key);
            _dirtyNotBefore.Remove(key);
            _lastDirtyDispatch.Remove(key);
            ForgetFailures(key);
            _slowRetry.Remove(key);
        }

        // Resurrect retiring chunks whose key became desired again (fast
        // back-and-forth movement): they still hold valid geometry. Visibility
        // is NOT touched (task 1.6.3). A drawn one is drawn already -- if its
        // mask is stale it becomes a remask like any other; a hidden one stays
        // hidden until a commit shows it. Showing it here drew it on top of
        // the chunk it was about to replace whenever that one still waited on
        // other replacements: a real overlap.
        _retireScratch.Clear();
        foreach (var e in _retiring.Values)
            if (_needed.Contains(e.key) && !_chunks.ContainsKey(e.key)) _retireScratch.Add(e);
        foreach (var e in _retireScratch)
        {
            _chunks[e.key] = e.chunk;
            _generatedNeeds[e.key] = e.needsMask;
            _retiring.Remove(e.key);
        }

        // A retiring chunk that was never shown is drawn by nothing and waits
        // for nothing.
        _retireScratch.Clear();
        foreach (var e in _retiring.Values)
            if (e.chunk == null || !e.chunk.IsVisible) _retireScratch.Add(e);
        foreach (var e in _retireScratch) ReleaseRetired(e);

        DropStaleHeldBuilds();
        RebuildSwapPlan();

        // Groups the player can see up close first; then groups that hold
        // stale terrain on screen (strict) before new ground filling in; then
        // the group with the fewest members left to build (one group finishes
        // rather than all of them staying half-built); then the nearest
        // group, then the nearest chunk. Ordering affects latency only.
        Vector3 p = target.position;
        _jobs.Clear();
        _jobCursor = 0;
        foreach (var key in _needed)
            if (NeedsWork(key)) _jobs.Add(key);
        _swapReady ??= SwapMemberReady;
        _swap.CountNotReady(_swapReady);
        _jobs.Sort((a, b) =>
        {
            bool pa = _swap.IsPriority(a), pb = _swap.IsPriority(b);
            if (pa != pb) return pa ? -1 : 1;
            bool sa = _swap.InStrictGroup(a), sb = _swap.InStrictGroup(b);
            if (sa != sb) return sa ? -1 : 1;
            int c = _swap.ComponentNotReady(a).CompareTo(_swap.ComponentNotReady(b));
            if (c != 0) return c;
            c = _swap.ComponentDistSq(a).CompareTo(_swap.ComponentDistSq(b));
            if (c != 0) return c;
            return ChunkDistSq(a, p).CompareTo(ChunkDistSq(b, p));
        });

        // dirty jobs get folded into the regular queue on recompute
        _dirtyJobs.Clear();
        _dirtyCursor = 0;
    }

    // The change set: what is drawn versus the target. Adds are desired keys
    // without a drawn chunk, removes are drawn retiring chunks, remasks are
    // drawn desired chunks whose mesh was built for another mask.
    void RebuildSwapPlan()
    {
        _swapPlanDirty = false;
        _swap.Begin();
        foreach (var key in _needed)
        {
            uint want = ComputeNeeds(key).Mask;
            if (!_chunks.TryGetValue(key, out var c) || c == null || !c.IsVisible)
                _swap.Add(key, LodSwapPlanner.Kind.Add, want);
            else if (!_generatedNeeds.TryGetValue(key, out uint have) || have != want)
                _swap.Add(key, LodSwapPlanner.Kind.Remask, want);
        }
        foreach (var e in _retiring.Values)
            _swap.Add(e.key, LodSwapPlanner.Kind.Remove, 0);
        Vector3 viewer = target ? target.position / ChunkWorldSize : Vector3.zero;
        _swap.Build(viewer, Time.realtimeSinceStartup);
    }

    // A parked build whose key retired, or whose mask is no longer the target
    // (the boxes moved again), can never commit. Drop it; NeedsWork queues the
    // key again with fresh inputs.
    void DropStaleHeldBuilds()
    {
        if (_stagedMasks.Count > 0)
        {
            _heldScratch.Clear();
            foreach (var kv in _stagedMasks)
            {
                var key = kv.Key;
                if (!IsDesired(key) || !_chunks.TryGetValue(key, out var c) || c == null || !c.IsVisible ||
                    !c.HasStagedMesh || kv.Value != ComputeNeeds(key).Mask)
                    _heldScratch.Add(key);
            }
            foreach (var key in _heldScratch) DropStaged(key);
        }
        if (_heldBuilds.Count == 0) return;
        _heldScratch.Clear();
        foreach (var kv in _heldBuilds)
        {
            var key = kv.Key;
            if (!IsDesired(key) || !_chunks.TryGetValue(key, out var c) || c == null || !c.IsVisible ||
                kv.Value.needsMask != ComputeNeeds(key).Mask)
                _heldScratch.Add(key);
        }
        foreach (var key in _heldScratch)
        {
            var f = _heldBuilds[key];
            _heldBuilds.Remove(key);
            RecycleJob(f.job);
        }
    }

    void DropStaged(ChunkKey key)
    {
        _stagedMasks.Remove(key);
        if (_chunks.TryGetValue(key, out var c) && c != null) c.DropStaged();
        else if (_retiring.TryGetValue(key, out var e) && e.chunk != null) e.chunk.DropStaged();
    }

    float ChunkDistSq(ChunkKey key, Vector3 p)
    {
        float S = LevelChunkSize(key.level);
        Vector3 center = ((Vector3)key.coord + Vector3.one * 0.5f) * S;
        return (center - p).sqrMagnitude;
    }

    bool NeedsWork(ChunkKey key)
    {
        if (IsPendingAnywhere(key)) return false;
        if (_slowRetry.ContainsKey(key)) return false; // its backoff decides when (PumpSlowRetries)
        if (!_chunks.ContainsKey(key)) return true;
        if (_dirty.Contains(key)) return true;
        if (!_generatedNeeds.TryGetValue(key, out uint prev)) return true;
        return prev != ComputeNeeds(key).Mask;
    }

    // Generated for the CURRENT mask -- not merely generated at some point
    // (task 1.6.2). A hidden replacement built under an earlier box move used
    // to count as ready and was revealed with that older mask.
    bool IsReady(ChunkKey key) =>
        _chunks.ContainsKey(key) && _generatedNeeds.TryGetValue(key, out uint m) && m == ComputeNeeds(key).Mask;

    // Would a build of `key` for `mask` be held (staged or parked) on arrival?
    bool WouldHold(ChunkKey key, uint mask)
    {
        bool visible = _chunks.TryGetValue(key, out var c) && c != null && c.IsVisible;
        bool hasMesh = _generatedNeeds.TryGetValue(key, out uint have);
        return LodSwapPlanner.MustHold(visible, hasMesh, have, mask);
    }

    bool SwapMemberReady(ChunkKey key, LodSwapPlanner.Kind kind, uint targetMask)
    {
        bool exists = _chunks.TryGetValue(key, out var c) && c != null;
        bool hasMesh = _generatedNeeds.TryGetValue(key, out uint have);
        switch (kind)
        {
            case LodSwapPlanner.Kind.Add:
                return LodSwapPlanner.AddReady(exists, exists && c.IsVisible, hasMesh, have, targetMask);
            case LodSwapPlanner.Kind.Remask:
                if (_stagedMasks.TryGetValue(key, out uint staged) && exists && c.HasStagedMesh)
                    return LodSwapPlanner.RemaskReady(true, staged, hasMesh, have, targetMask);
                bool parked = _heldBuilds.TryGetValue(key, out var f);
                return LodSwapPlanner.RemaskReady(parked, parked ? f.needsMask : 0u, hasMesh, have, targetMask);
            default:
                return true;
        }
    }

    void ApplyHeldBuild(ChunkKey key)
    {
        if (!_heldBuilds.TryGetValue(key, out var f)) return;
        _heldBuilds.Remove(key);
        ApplyBuildResult(f, allowHold: false);
        RequeueDirtyEdit(key);
    }

    // An edit that landed while the key was held could not dispatch (the key
    // was pending), and a box move since then cleared the dirty queue: put
    // it back now that the commit made the key buildable again.
    void RequeueDirtyEdit(ChunkKey key)
    {
        if (_dirty.Contains(key) && !_dirtyJobs.Contains(key)) _dirtyJobs.Add(key);
    }

    // A retiring chunk is gone for good (not just retired-but-resurrectable).
    void ReleaseRetired(RetiringChunk e)
    {
        _retiring.Remove(e.key);
        ReleaseChunk(e.chunk);
        _densityCache.Remove(e.key); // stop holding its cached density
    }

    // Commits every group of the change set whose builds are all current, each
    // in this one frame: its parked remasks are applied, its adds are shown and
    // its removes released. Pure-add groups (nothing drawn changes) fill in
    // chunk by chunk.
    void SweepRetiring()
    {
        PumpSlowRetries();
        if (_swapPlanDirty && _boxesValid && target) RebuildSwapPlan();
        if (_swap.PendingComponents == 0) return;

        _swapReady ??= SwapMemberReady;
        _swapReleases.Clear();
        _swapReveals.Clear();
        _swapApplies.Clear();
        _swapStalls.Clear();
        _swap.Sweep(_swapReady, Time.realtimeSinceStartup, kSwapStallSeconds,
                    _swapReleases, _swapReveals, _swapApplies, _swapStalls, kSwapCommitBudget);

        foreach (var m in _swapApplies)
        {
            if (_stagedMasks.TryGetValue(m.key, out uint staged))
            {
                // The swap: uploaded when it arrived, so nothing can fail here.
                _stagedMasks.Remove(m.key);
                bool current = staged == ComputeNeeds(m.key).Mask; // guard: readiness checked this, same frame
                if (current && _chunks.TryGetValue(m.key, out var sc) && sc != null && sc.CommitStaged())
                {
                    // Same frame as the mesh swap: CommitStaged moved the staged
                    // build's style mask onto the chunk with its mesh.
                    ApplyTerrainMaterial(sc);
                    _generatedNeeds[m.key] = staged;
                    RequeueDirtyEdit(m.key);
                    continue;
                }
                // Unreachable today; if it ever happens the key rebuilds and
                // the change set is planned again.
                DropStaged(m.key);
                _swapPlanDirty = true;
                RequeueDirtyEdit(m.key);
                if (NeedsWork(m.key)) RequeueFront(m.key);
                continue;
            }
            if (!_heldBuilds.ContainsKey(m.key)) continue; // already current
            ApplyHeldBuild(m.key);
            // Only collider (level-0) chunks park, and a level-0 mask is
            // always 0, so a failure here is not a crack -- but the group
            // committed without this build: re-plan so the key still lands.
            if (!IsReady(m.key))
            {
                Debug.LogFormat(LogType.Warning, LogOption.NoStacktrace, null,
                    "[MCChunkManager] LOD swap commit: the parked build of {0} failed to apply; it rebuilds now.", Describe(m.key));
                _swapPlanDirty = true;
            }
        }
        foreach (var m in _swapReveals)
            if (_chunks.TryGetValue(m.key, out var c) && c != null) c.SetVisible(true);
        foreach (var m in _swapReleases)
            if (_retiring.TryGetValue(m.key, out var e)) ReleaseRetired(e);

        // One line per kStallLogInterval at most, however many groups wait.
        _stallsSinceLog += _swapStalls.Count;
        float now = Time.realtimeSinceStartup;
        if (_swapStalls.Count > 0 && now - _lastStallLog >= kStallLogInterval)
        {
            var st = _swapStalls[0];
            Debug.LogFormat(LogType.Log, LogOption.NoStacktrace, null,
                "[MCChunkManager] {0} LOD swap group(s) waited over {1:F0}s since the last report. E.g. {2} chunks, " +
                "waited {3:F1}s, {4} not built for the current mask yet ({5}). The old terrain stays drawn until " +
                "they are; queue {6} jobs.",
                _stallsSinceLog, kSwapStallSeconds, st.members, st.waited, st.notReady, Describe(st.example),
                _jobs.Count - _jobCursor);
            _lastStallLog = now;
            _stallsSinceLog = 0;
        }
    }

    // Keys that failed kMaxApplyFailures times in a row come back here at a
    // slow cadence (OnApplyFailed), meshed on the CPU.
    void PumpSlowRetries()
    {
        if (_slowRetry.Count == 0) return;
        float now = Time.realtimeSinceStartup;
        _slowRetryScratch.Clear();
        foreach (var kv in _slowRetry) if (now >= kv.Value) _slowRetryScratch.Add(kv.Key);
        foreach (var key in _slowRetryScratch)
        {
            _slowRetry.Remove(key);
            if (!IsDesired(key)) { ForgetFailures(key); continue; }
            if (IsPendingAnywhere(key)) continue; // that build resolves it either way
            _forceCpuMesh.Add(key);
            _dirty.Add(key); // PrepareBuild skips a key whose recorded mask is current unless it is dirty
            RequeueFront(key);
        }
    }

    void ForgetFailures(ChunkKey key)
    {
        _applyFailures.Remove(key);
        _failTotal.Remove(key);
        _slowCycles.Remove(key);
        _forceCpuMesh.Remove(key);
    }

    static string Describe(ChunkKey k) => $"L{k.level} ({k.coord.x},{k.coord.y},{k.coord.z})";

    public TransitionNeeds ComputeNeeds(ChunkKey key)
    {
        int k = key.level;
        var q = key.coord;
        int neighbors = 0;
        for (int dz = -1; dz <= 1; dz++)
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0 && dz == 0) continue;
                    if (CoveredByFiner(k, q + new Vector3Int(dx, dy, dz)))
                        neighbors |= 1 << TransitionNeeds.NeighborBit(dx, dy, dz);
                }
        return new TransitionNeeds
        {
            px = CoveredByFiner(k, q + FaceDirs[0]),
            nx = CoveredByFiner(k, q + FaceDirs[1]),
            py = CoveredByFiner(k, q + FaceDirs[2]),
            ny = CoveredByFiner(k, q + FaceDirs[3]),
            pz = CoveredByFiner(k, q + FaceDirs[4]),
            nz = CoveredByFiner(k, q + FaceDirs[5]),
            neighbors = neighbors,
        };
    }

    // ========================================================================
    // Async build pipeline: worker threads run ChunkMesher.Build; the main
    // thread uploads finished results under a time budget. Ordering only
    // affects latency, never correctness (validated at apply time).
    // ========================================================================
    bool IsInFlight(ChunkKey key)
    {
        for (int i = 0; i < _inFlight.Count; i++)
            if (_inFlight[i].key.Equals(key)) return true;
        return false;
    }

    // Is this key anywhere in the pipeline -- any of the GPU staging queues,
    // or already CPU-meshing? Same idea as IsInFlight, extended to the new
    // intermediate stages the GPU path inserts.
    bool IsPendingAnywhere(ChunkKey key)
    {
        if (IsInFlight(key)) return true;
        for (int i = 0; i < _gpuPending.Count; i++)
            if (_gpuPending[i].key.Equals(key)) return true;
        for (int i = 0; i < _readyForMeshing.Count; i++)
            if (_readyForMeshing[i].key.Equals(key)) return true;
        if (_heldBuilds.ContainsKey(key)) return true; // parked, not lost
        for (int i = 0; i < _roundBuilt.Count; i++)
            if (_roundBuilt[i].key.Equals(key)) return true;
        if (_stagedMasks.ContainsKey(key)) return true; // staged, waiting for its commit
        for (int i = 0; i < _gpuMeshPending.Count; i++)
            if (_gpuMeshPending[i].key.Equals(key)) return true;
        for (int i = 0; i < _readyToApply.Count; i++)
            if (_readyToApply[i].key.Equals(key)) return true;
        for (int b = 0; b < _gpuMeshBatches.Count; b++)
        {
            var mjobs = _gpuMeshBatches[b].jobs;
            for (int i = 0; i < mjobs.Count; i++)
                if (mjobs[i].key.Equals(key)) return true;
        }
        for (int b = 0; b < _gpuInFlightBatches.Count; b++)
        {
            var jobs = _gpuInFlightBatches[b].jobs;
            for (int i = 0; i < jobs.Count; i++)
                if (jobs[i].key.Equals(key)) return true;
        }
        return false;
    }

    ChunkMeshJob GetMeshJob() => _meshJobPool.Count > 0 ? _meshJobPool.Pop() : new ChunkMeshJob();

    // Sends a prepared build down the way it has to go.
    void Route(InFlight inflight)
    {
        var key = inflight.key;
        // Hoisted empty-chunk skip (used to run only inside
        // ChunkMesher.Build): finishing here means a provably-empty
        // chunk never costs a GPU batch slot at all.
        if (TryFastEmptySkip(inflight))
        {
            FinishEmptyBuild(inflight);
        }
        else if (!inflight.structural && KnowsItsRock(inflight.job) &&
                 _densityCache.TryGetValue(key, out var cached) && cached.needsMask == inflight.needsMask)
        {
            // Edit-only rebuild (footprint/dig) with a matching cached
            // base density already in hand -- skip the GPU dispatch
            // entirely. (Digging too: see KnowsItsRock.)
            ApplyDensityCache(inflight.job, cached);
            _readyForMeshing.Add(inflight);
        }
        else if (UseGpuMeshing && !_forceCpuMesh.Contains(key) && TerrainGpuMesher.CanMesh(inflight.job))
        {
            // Skips the density readback AND ChunkMesher entirely.
            _gpuMeshPending.Add(inflight);
        }
        else if (_gpuSampler != null && _gpuSampler.IsWorldGpuCapable && !_slowCycles.ContainsKey(key))
        {
            // (A key in slow retry samples on the CPU too: the GPU
            // sampling may be what fails.)
            _gpuPending.Add(inflight);
        }
        else
        {
            _readyForMeshing.Add(inflight);
        }
    }

    // ---- THE EDIT ROUND. Chunks that lie side by side and are changed by one edit are built from the same ground and shown in the same
    // frame. One by one, as each is ready, a crack opens between them for a frame or more, again at every bite. While a round is on its
    // way, further digging waits in the TerrainModificationSystem. A round that does not come to an end is let go after kRoundSeconds.
    readonly HashSet<ChunkKey> _editKeys = new();                // dug, not yet in a round
    readonly HashSet<ChunkKey> _roundWaits = new();              // of the round on its way: not built yet
    readonly List<InFlight> _roundBuilt = new();                 // of the round on its way: built, not shown yet
    readonly List<ChunkKey> _editScratch = new();
    int _round; bool _roundOpen; float _roundSince, _editsSince = -1f; const float kRoundSeconds = 0.5f;
    internal int roundsShown, roundsLetGo;                       // for tests and measuring

    void StepEditRound()
    {
        float now = Time.realtimeSinceStartup;
        if (_roundOpen) { if (_roundWaits.Count == 0) ShowRound(); else if (now - _roundSince > kRoundSeconds) { roundsLetGo++; ShowRound(); } else return; }
        if (_editKeys.Count == 0) { _editsSince = -1f; return; }
        if (_editsSince < 0f) _editsSince = now;
        // a chunk that is still being built for another reason would be left out: wait for it, but not for ever
        if (now - _editsSince < kRoundSeconds) foreach (var key in _editKeys) if (IsDesired(key) && IsPendingAnywhere(key)) return;
        _editScratch.Clear(); foreach (var key in _editKeys) if (!IsPendingAnywhere(key)) _editScratch.Add(key);
        _editKeys.Clear(); _editsSince = -1f;                    // (one that is still being built follows by itself: it is dirty)
        _round++; _roundOpen = true; _roundSince = now; _modSystem.Hold();
        foreach (var key in _editScratch)
        {
            var f = PrepareBuild(key); if (f == null) continue;
            f.fromDirty = true; f.round = _round; _roundWaits.Add(key); Route(f);
        }
        if (_roundWaits.Count == 0) ShowRound();
    }

    // A build of the round is ready: kept until all of them are. True if it was taken.
    bool TakeForRound(InFlight f)
    {
        if (!_roundOpen || f.round != _round || !_roundWaits.Remove(f.key)) return false;
        _roundBuilt.Add(f); return true;
    }
    void LeaveRound(InFlight f) { if (_roundOpen && f.round == _round) _roundWaits.Remove(f.key); }

    void ShowRound()
    {
        _roundOpen = false; _roundWaits.Clear(); roundsShown++;
        foreach (var f in _roundBuilt) ApplyBuildResult(f);      // (the round is closed: they are not taken again)
        _roundBuilt.Clear(); _modSystem.Release();
    }
    void DropRound()
    {
        foreach (var f in _roundBuilt) { f.job.ReleaseGpuMesh(); f.job.ReleaseArenaRange(); }
        _roundOpen = false; _roundWaits.Clear(); _roundBuilt.Clear(); _editKeys.Clear(); _editsSince = -1f; _modSystem?.Release();
    }

    // Admission only: pulls keys off the pre-sorted priority/nearest-first
    // queues (unchanged) and routes each into the pipeline. Deliberately NOT
    // gated by the dirty/regular WorkerCount ratio here -- GPU dispatch
    // isn't CPU-thread-scarce, so admission can freely let dirty jobs
    // through; the ratio is enforced once, at PumpMeshingQueue's promotion
    // into _inFlight, which is the only stage that actually competes for
    // the scarce WorkerCount slots.
    void DispatchBuilds()
    {
        StepEditRound();
        int pipelineDepth = _gpuPending.Count + _readyForMeshing.Count + _inFlight.Count +
                            _gpuMeshPending.Count + _readyToApply.Count;
        foreach (var batch in _gpuInFlightBatches) pipelineDepth += batch.jobs.Count;
        foreach (var batch in _gpuMeshBatches) pipelineDepth += batch.jobs.Count;

        while (pipelineDepth < kAdmissionCap)
        {
            bool dirtyReady = _dirtyCursor < _dirtyJobs.Count &&
                              (!_dirtyNotBefore.TryGetValue(_dirtyJobs[_dirtyCursor], out float nb) || Time.time >= nb);
            bool regularPending = _jobCursor < _jobs.Count;

            ChunkKey key;
            bool fromDirty;
            if (dirtyReady)
            {
                key = _dirtyJobs[_dirtyCursor++];
                fromDirty = true;
            }
            else if (regularPending)
            {
                key = _jobs[_jobCursor++];
                fromDirty = false;
            }
            else break;

            if (fromDirty && _editKeys.Contains(key)) { _dirtyDeferred.Add(key); continue; }   // dug: goes with its neighbours (StepEditRound)
            if (IsPendingAnywhere(key))
            {
                // A dirty (edit) request for a chunk whose EARLIER rebuild is
                // still somewhere in the pipeline (GPU has multi-frame
                // latency, so this is common -- e.g. a rapid footprint
                // stream while walking across one chunk). PrepareBuild
                // already claimed/cleared this chunk's dirty flag when that
                // earlier rebuild was admitted, on the promise that any edit
                // landing afterward would "re-add and re-queue" it -- but
                // just dropping it here (as this used to do) breaks that
                // promise: the cursor consumes it and nothing ever retries,
                // so the edit is silently lost until some unrelated later
                // edit happens to re-dirty the same chunk. Defer it instead
                // (spliced back into _dirtyJobs after this loop, so it's
                // retried next frame, not immediately -- re-trying inside
                // THIS same pass would just collide again and spin).
                // Regular (non-dirty) collisions don't need this: they
                // self-heal on the next RecomputeTargets rescan.
                if (fromDirty) _dirtyDeferred.Add(key);
                continue;
            }
            var inflight = PrepareBuild(key);
            if (inflight == null) continue;

            inflight.fromDirty = fromDirty;
            pipelineDepth++;

            Route(inflight);
        }

        // Splice deferred dirty collisions back in for next frame's pass --
        // done here, outside the while loop, so they can't be immediately
        // re-examined (and re-collide) within this same call.
        if (_dirtyDeferred.Count > 0)
        {
            _dirtyJobs.AddRange(_dirtyDeferred);
            _dirtyDeferred.Clear();
        }
    }

    // A collider needs a grid of its own, which is not kept, only where edits that are just for the eye lie near (footprints);
    // after digging it is the mesh that is drawn.
    static bool KnowsItsRock(ChunkMeshJob job) => !job.refreshCollider || !job.physicsDiffersNearby;

    // Copies the cache's density INTO the job's own buffers. It used to hand
    // out Clone()s of the cached arrays, which allocated a fresh ~171 KB
    // regular grid (plus face grids) on every edit-driven rebuild -- i.e. on
    // every footprint, several times a second while walking.
    //
    // Copying rather than aliasing is still required: the job's buffers are
    // reused and the cached ones must stay pristine for the next rebuild.
    static void ApplyDensityCache(ChunkMeshJob job, DensityCacheEntry cached)
    {
        job.ClearGpuRawFlags(); job.probes = cached.probes;

        // Guard against a cache entry from a different grid shape (someone
        // edited cellsPerChunk, say). needsMask matching does not cover size,
        // and ChunkMesher copies the CURRENT grid's element count out of
        // whatever buffer it is handed -- a short one would be read past the
        // end. Leaving every flag false just makes it re-sample on the CPU.
        ChunkMesher.GetEffectiveGrid(job, out int nx, out int ny, out int nz, out _);
        int need = ChunkMesher.RegularGridCount(nx) * ChunkMesher.RegularGridCount(ny) *
                   ChunkMesher.RegularGridCount(nz);
        if (cached.regularCount != need) return; // face grids derive from the same shape, so they match too

        Array.Copy(cached.regular, job.RentGpuRawRegular(cached.regularCount), cached.regularCount);
        for (int i = 0; i < 6; i++)
        {
            if (cached.faces[i] == null) continue;
            Array.Copy(cached.faces[i], job.RentGpuRawFace(i, cached.faceCounts[i]), cached.faceCounts[i]);
        }
    }

    // Snapshots a job's freshly GPU-filled raw density into the cache, for
    // future edit-only rebuilds of this same chunk to reuse. Call right
    // after a successful GPU fill, before ChunkMesher.Build consumes (nulls)
    // the job's own gpuRaw* buffers.
    void SaveDensityCache(InFlight inflight)
    {
        var job = inflight.job;
        if (!job.hasGpuRawRegular) return; // GPU wasn't used/failed for this job

        ChunkMesher.GetEffectiveGrid(job, out int nx, out int ny, out int nz, out _);
        int regularCount = ChunkMesher.RegularGridCount(nx) * ChunkMesher.RegularGridCount(ny) *
                           ChunkMesher.RegularGridCount(nz);

        // Reuse the entry (and its arrays) already sitting under this key --
        // the overwhelmingly common case is the SAME chunk being rebuilt
        // repeatedly at the same size, and re-allocating its cache arrays
        // every time is the other half of the churn ApplyDensityCache just
        // stopped paying.
        if (!_densityCache.TryGetValue(inflight.key, out var entry))
            _densityCache[inflight.key] = entry = new DensityCacheEntry();
        entry.needsMask = inflight.needsMask; job.probes = entry.probes;

        CopyIntoCache(ref entry.regular, job.gpuRawRegular, regularCount);
        entry.regularCount = regularCount;

        // A face grid's length is whatever the planner asked for, and the job
        // buffer may be longer than that, so cache exactly what was requested.
        // Planned ONCE for all six faces -- per-face planning would rebuild
        // the whole request list six times over.
        for (int i = 0; i < 6; i++) { entry.faces[i] = null; entry.faceCounts[i] = 0; }
        ChunkMesher.PlanGridRequests(job, _planScratch);
        foreach (var r in _planScratch)
        {
            if (r.kind != ChunkMesher.PlannedRequest.Kind.Face) continue;
            if (!job.hasGpuRawFace[r.face]) continue;
            int n = r.countX * r.countY * r.countZ;
            CopyIntoCache(ref entry.faces[r.face], job.gpuRawFaces[r.face], n);
            entry.faceCounts[r.face] = n;
        }
    }

    static void CopyIntoCache(ref float[] dst, float[] src, int count)
    {
        if (dst == null || dst.Length < count) dst = new float[count];
        Array.Copy(src, dst, count);
    }

    // Scratch for the PlanGridRequests overload that does not allocate.
    // Main-thread only, and every user consumes it fully before returning.
    readonly List<ChunkMesher.PlannedRequest> _planScratch = new();

    bool TryFastEmptySkip(InFlight inflight)
    {
        var job = inflight.job;
        if (job.modsOverlapChunk) return false; // a carved cave inside "solid" rock must still be meshed
        ChunkMesher.GetEffectiveGrid(job, out int nx, out int ny, out int nz, out float step);
        Vector3 boxMin = job.origin;
        Vector3 boxMax = job.origin + new Vector3(nx, ny, nz) * step;
        return job.renderField.TryGetEmptySkip(boxMin, boxMax);
    }

    void FinishEmptyBuild(InFlight inflight)
    {
        inflight.job.ResetOutputs();
        inflight.job.colliderSharesRenderMesh = true; // matches ChunkMesher.Build's own skip path exactly
        ApplyBuildResult(inflight);
    }

    // Only the flags: the arrays themselves are the job's own reusable
    // scratch now (see ChunkMeshJob's gpuRaw comment), so throwing them away
    // here would reintroduce exactly the per-rebuild allocation they exist to
    // avoid.
    static void ClearGpuRaw(ChunkMeshJob job)
    {
        job.ClearGpuRawFlags();
        // Every completion path routes through here, which is exactly the
        // property the GPU output slot's reference counting needs -- and an
        // arena range the job still owns (vertex pulling) needs the same.
        job.ReleaseGpuMesh();
        job.ReleaseArenaRange();
    }

    // Shared staleness handling for the two new pre-CPU-meshing gates (GPU
    // admission in StageGpuBatch, GPU-done promotion in StageGpuBatch's
    // readback callback). Deliberately simpler than ApplyBuildResult's own
    // stale-branch (which also calls NeedsWork): NeedsWork's IsPendingAnywhere
    // check would see this job still sitting in the very queue we're in the
    // middle of clearing, which risks a false "already pending" negative --
    // IsDesired alone is a safe, if slightly less precise, substitute here.
    // Nothing is ever truly lost either way: RecomputeTargets/OnRegionModified
    // always repopulate _jobs/_dirtyJobs for anything still desired.
    void RequeueOrDrop(InFlight f)
    {
        LeaveRound(f);
        var job = f.job;
        job.ResetOutputs();
        ClearGpuRaw(job);
        _meshJobPool.Push(job);

        if (IsDesired(f.key))
            _jobs.Insert(Mathf.Min(_jobCursor, _jobs.Count), f.key);
    }

    // Batches every pending job's grid-fill requests into one dispatch (up
    // to kMaxConcurrentGpuBatches outstanding at once -- AsyncGPUReadback
    // supports multiple in-flight requests, so this isn't serialized to one
    // at a time). On completion, jobs move to _readyForMeshing for
    // PumpMeshingQueue to promote into actual CPU meshing.
    void StageGpuBatch()
    {
        if (_gpuSampler == null || !_gpuSampler.IsWorldGpuCapable) return;
        if (_gpuPending.Count == 0) return;
        if (_gpuInFlightBatches.Count >= kMaxConcurrentGpuBatches) return;

        // Caves: stay queued until the atlas worker has built every cave key
        // this batch can sample (dispatching without them would mesh no caves).
        if (!GpuCavesReady(_gpuPending, null)) return;

        var batch = new GpuBatch { generation = _gpuGeneration };
        var requests = new List<TerrainGpuSampler.Request>();

        foreach (var inflight in _gpuPending)
        {
            // Re-validate: staleness can only have grown since admission.
            if (!_boxesValid || !IsDesired(inflight.key)) { RequeueOrDrop(inflight); continue; }

            var job = inflight.job;
            ChunkMesher.PlanGridRequests(job, _planScratch);
            foreach (var req in _planScratch)
            {
                int len = req.countX * req.countY * req.countZ;
                float[] dest = req.kind switch
                {
                    ChunkMesher.PlannedRequest.Kind.Regular => job.RentGpuRawRegular(len),
                    ChunkMesher.PlannedRequest.Kind.Face => job.RentGpuRawFace(req.face, len),
                    _ => job.RentGpuRawCollision(len),
                };
                requests.Add(new TerrainGpuSampler.Request
                {
                    origin = req.origin,
                    step = req.step,
                    countX = req.countX,
                    countY = req.countY,
                    countZ = req.countZ,
                    dest = dest,
                });
            }
            batch.jobs.Add(inflight);
        }

        _gpuPending.Clear();
        if (batch.jobs.Count == 0) return;

        _gpuInFlightBatches.Add(batch);
        _gpuSampler.SubmitBatchAsync(requests, ok =>
        {
            _gpuInFlightBatches.Remove(batch);

            // The world was cleared/regenerated or its GPU params were
            // rebuilt after this batch was dispatched -- the buffers this
            // readback reflects may no longer match the current world.
            // Drop it rather than risk applying stale density.
            if (batch.generation != _gpuGeneration)
            {
                foreach (var inflight in batch.jobs)
                {
                    ClearGpuRaw(inflight.job);
                    RequeueOrDrop(inflight);
                }
                return;
            }

            foreach (var inflight in batch.jobs)
            {
                if (!ok) ClearGpuRaw(inflight.job); // GPU failed for the whole batch -- ChunkMesher falls back to its own CPU SampleGrid since the raw buffers are null
                else SaveDensityCache(inflight); // let future edit-only rebuilds of this chunk skip GPU entirely
                if (!_boxesValid || !IsDesired(inflight.key)) { RequeueOrDrop(inflight); continue; }
                _readyForMeshing.Add(inflight);
            }
        });
    }

    // Dispatches one GPU-meshing batch, if there is work and a free output
    // slot. Deliberately not gated by WorkerCount: this path never occupies a
    // CPU worker at all, which is the entire point of it.
    void StageGpuMeshBatch()
    {
        if (!UseGpuMeshing || _gpuMeshPending.Count == 0) return;
        if (!_gpuMesher.HasFreeSlot) return;

        int take = GatherHomogeneous(_gpuMeshPending, 0, _batchIdxScratch, out bool needsReadback);
        if (take == 0) return;
        // Caves: the gathered jobs stay in _gpuMeshPending until their cave
        // keys are built (see GpuCavesReady).
        if (!GpuCavesReady(_gpuMeshPending, _batchIdxScratch)) return;
        var batch = new GpuMeshBatch { generation = _gpuGeneration };
        _meshJobsScratch.Clear();
        for (int i = 0; i < take; i++)
        {
            var f = _gpuMeshPending[_batchIdxScratch[i]];
            // Re-validate: staleness can only have grown since admission.
            // RequeueOrDrop touches _jobs and the job pool, never
            // _gpuMeshPending, so the gathered indices stay valid.
            if (!_boxesValid || !IsDesired(f.key)) { RequeueOrDrop(f); continue; }
            batch.jobs.Add(f);
            _meshJobsScratch.Add(f.job);
        }
        RemoveGathered(_gpuMeshPending, _batchIdxScratch);
        if (batch.jobs.Count == 0) return;

        _gpuMeshBatches.Add(batch);
        // SubmitBatchAsync copies the job list before returning, so reusing
        // _meshJobsScratch afterwards is safe.
        // Streaming collider chunks upload direct too: they draw at once and
        // read their collider back from the drawn mesh (NeedsReadback).
        bool direct = gpuMeshDirectUpload && !needsReadback;
        _gpuMesher.removeFloaters = removeFloaters;
        ChunkMesher.RemoveFloatersEnabled = removeFloaters;
        if (!_gpuMesher.SubmitBatchAsync(_meshJobsScratch, direct,
                                         meshed => OnGpuMeshBatchDone(batch, meshed)))
        {
            _gpuMeshBatches.Remove(batch);
            foreach (var f in batch.jobs) _readyForMeshing.Add(f); // never started: mesh it on the CPU
        }
    }

    void OnGpuMeshBatchDone(GpuMeshBatch batch, bool[] meshed)
    {
        _gpuMeshBatches.Remove(batch);

        // Same staleness rule as StageGpuBatch's readback: the world was
        // cleared or its GPU params rebuilt after this batch was dispatched,
        // so the geometry it produced may not reflect the current world.
        if (batch.generation != _gpuGeneration)
        {
            foreach (var f in batch.jobs) RequeueOrDrop(f);
            return;
        }

        for (int i = 0; i < batch.jobs.Count; i++)
        {
            var f = batch.jobs[i];
            // Per-chunk fallback: one chunk can overflow the kernel's output
            // capacity while the rest of the batch is fine. Its gpuRaw*
            // buffers are null, so ChunkMesher re-samples the grid itself.
            if (!meshed[i]) { _readyForMeshing.Add(f); continue; }
            if (!_boxesValid || !IsDesired(f.key)) { RequeueOrDrop(f); continue; }
            _readyToApply.Add(f);
        }
    }

    // Promotes _readyForMeshing jobs into actual CPU meshing (_inFlight),
    // respecting WorkerCount and the dirty/regular ratio -- this is the one
    // place that still needs that ratio (see DispatchBuilds' comment).
    void PumpMeshingQueue()
    {
        if (workerThreads > 0 && Application.isPlaying) _workers ??= new MeshWorkers(WorkerCount, WorkerCount * 2);
        int max = _workers != null ? _workers.Threads + _workers.Places / 2 : WorkerCount;   // a few wait in line, so no thread is idle until the next frame
        // Edit rebuilds may not crowd out streaming work (new terrain, LOD
        // swaps): while regular jobs are pending, dirty jobs get half the
        // slots at most. Without this, sprinting (a continuous footprint
        // stream) starves streaming completely and the world stops updating.
        int maxDirty = Mathf.Max(1, max / 2);

        int i = 0;
        while (_inFlight.Count < max && i < _readyForMeshing.Count)
        {
            var f = _readyForMeshing[i];
            if (f.fromDirty && _inFlightDirty >= maxDirty)
            {
                i++; // leave this dirty job queued; a regular job further down may still go through
                continue;
            }

            _readyForMeshing.RemoveAt(i); // don't advance i: next entry slides in

            if (!_boxesValid || !IsDesired(f.key)) { RequeueOrDrop(f); continue; }

            if (f.fromDirty)
            {
                f.countedInFlightDirty = true;
                _inFlightDirty++;
                _lastDirtyDispatch[f.key] = Time.time;
            }
            var job = f.job;
            f.task = _workers != null ? _workers.Run(() => ChunkMesher.Build(job)) : Task.Run(() => ChunkMesher.Build(job));
            _inFlight.Add(f);
        }
    }

    // Validates the key still needs work and snapshots all build inputs.
    InFlight PrepareBuild(ChunkKey key)
    {
        if (!_boxesValid || !IsDesired(key)) return null;

        TransitionNeeds needs = ComputeNeeds(key);
        bool dirty = _dirty.Contains(key);
        bool structural = !_generatedNeeds.TryGetValue(key, out uint prev) || prev != needs.Mask;
        bool exists = _chunks.ContainsKey(key);
        if (!dirty && !structural && exists) return null; // up to date

        // Claim the dirty flags now; edits landing during the build re-add
        // them (and re-queue), so nothing is lost.
        _dirty.Remove(key);
        bool physicsDirty = _dirtyPhysics.Remove(key);

        float S = LevelChunkSize(key.level);
        var job = GetMeshJob();
        job.origin = (Vector3)key.coord * S;
        job.cells = CellsPerChunk;
        job.cellSize = S / CellsPerChunk.x;
        job.isoLevel = IsoLevel;
        job.densitySampling = 1;
        job.renderField = _renderField;
        job.physicsField = _physicsField;
        job.styleParams = _styleParams;               // the CPU mesher computes the mask from these...
        job.styleParamsVersion = _styleParamsVersion; // ...and the GPU mesher re-stamps it at dispatch
        job.needs = needs;
        job.buildCollider = key.level == 0;
        // Colliders re-cook only when the chunk itself changed (new/LOD/needs)
        // or a physics-affecting edit touched it — never for visual-only edits.
        job.refreshCollider = structural || !exists || physicsDirty;

        Vector3 padVec = Vector3.one * (CellSize + 0.5f * job.cellSize);
        Vector3 bMin = job.origin - padVec;
        Vector3 bMax = job.origin + Vector3.one * S + padVec;
        job.physicsDiffersNearby = job.buildCollider && _modSystem.visual.OverlapsBounds(bMin, bMax);
        // Edits near this chunk disable the all-air/all-solid skip (a carved
        // cave inside "solid" rock must still be meshed).
        job.modsOverlapChunk = _modSystem.visual.OverlapsBounds(bMin, bMax) ||
                               _modSystem.physical.OverlapsBounds(bMin, bMax);

        return new InFlight { key = key, needsMask = needs.Mask, job = job, structural = structural };
    }

    void ApplyCompletedBuilds()
    {
        float t0 = Time.realtimeSinceStartup;
        int done = 0;

        // GPU-meshed chunks first: their data is already sitting in the job,
        // so there is nothing to wait on and they are the cheapest thing the
        // budget can spend itself on. They share the budget with the CPU
        // results below rather than getting their own -- the point of the
        // budget is a frame-time ceiling, and it does not care which half of
        // the pipeline the work came from.
        while (_readyToApply.Count > 0)
        {
            if (done > 0 && (Time.realtimeSinceStartup - t0) * 1000f >= generationBudgetMs) break;
            var g = _readyToApply[0];
            _readyToApply.RemoveAt(0); // oldest-first, same fairness rule as below
            ApplyBuildResult(g);
            done++;
        }

        if (_inFlight.Count == 0) return;

        // OLDEST-FIRST (FIFO). New dispatches append at the end, so iterating
        // from the back would apply the newest completions first — with a tight
        // budget and a steady stream of fast dirty-rebuilds (footprints while
        // walking), the oldest entry starves and its chunk stays stale for a
        // long time. Forward iteration guarantees fairness.
        int i = 0;
        while (i < _inFlight.Count)
        {
            var f = _inFlight[i];
            if (f.task == null || !f.task.IsCompleted) { i++; continue; }
            if (done > 0 && (Time.realtimeSinceStartup - t0) * 1000f >= generationBudgetMs) break;

            _inFlight.RemoveAt(i); // don't advance: next entry slides into i
            ApplyBuildResult(f);
            done++;
        }
    }

    // Binds finished off-thread collider cooks. Unbudgeted on purpose: the
    // work here is the cheap half (a cache-warm sharedMesh assignment); the
    // expensive half already happened on a worker thread. Also where a failed
    // LOD0 collider readback is turned into a collision rebuild.
    void PumpColliderBakes()
    {
        for (int i = _pendingBakes.Count - 1; i >= 0; i--)
        {
            var ch = _pendingBakes[i];
            if (ch != null && ch.ColliderReadbackFailed)
            {
                ch.ColliderReadbackFailed = false;
                // The chunk's centre, not its corner: a floor of the exact
                // corner can land one chunk low in float.
                var key = new ChunkKey { level = 0, coord = Level0Coord(ch.WorldBounds.center) };
                if (_chunks.TryGetValue(key, out var owner) && owner == ch && IsDesired(key))
                {
                    _dirtyPhysics.Add(key);
                    // Rebuilt on the CPU: its collider then comes from the
                    // build itself, so a readback that keeps failing cannot
                    // loop. Forgotten on the next successful apply.
                    _forceCpuMesh.Add(key);
                    if (_dirty.Add(key)) _dirtyJobs.Add(key);
                    Debug.LogWarningFormat("[MCChunkManager] {0}: collider readback failed; rebuilding its collision on the CPU.", Describe(key));
                }
                else
                    Debug.LogWarningFormat("[MCChunkManager] {0}: collider readback failed on a chunk no longer at that key; its collision waits for its next rebuild.", Describe(key));
            }
            if (ch == null || ch.FinishColliderBake())
            {
                if (ch != null) ch.bakeTracked = false;
                _pendingBakes.RemoveAt(i);
            }
        }
    }

    // Every finished build ends here exactly once. Whatever happens -- applied,
    // parked, stale, failed, or an exception -- the job either moves into
    // _heldBuilds or is recycled (which releases its GPU output slot), and a
    // key that still needs work is requeued. Nothing escapes into Update.
    void ApplyBuildResult(InFlight f, bool allowHold = true)
    {
        // NOT f.fromDirty: jobs that finished via the hoisted empty-chunk
        // skip (FinishEmptyBuild) never went through PumpMeshingQueue's
        // promotion, so _inFlightDirty was never incremented for them --
        // decrementing based on fromDirty alone would corrupt the count.
        if (f.countedInFlightDirty) _inFlightDirty = Mathf.Max(0, _inFlightDirty - 1);
        f.countedInFlightDirty = false;
        if (TakeForRound(f)) return; // shown together with its neighbours

        bool parked = false;
        try
        {
            parked = ApplyOrPark(f, allowHold);
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            try { OnApplyFailed(f, "exception"); } catch (Exception e2) { Debug.LogException(e2); }
        }
        finally
        {
            if (!parked) RecycleJob(f.job);
        }
    }

    // True when the job was parked (ownership moved to _heldBuilds).
    bool ApplyOrPark(InFlight f, bool allowHold)
    {
        var job = f.job;
        bool ok = job.error == null;
        if (!ok) Debug.LogException(job.error);

        // Stale? (boxes moved or needs changed while building) -> drop; the
        // queue rebuild / NeedsWork picks it up again with fresh inputs.
        bool stale = !_boxesValid || !IsDesired(f.key) || ComputeNeeds(f.key).Mask != f.needsMask;

        // Hold it: its chunk is drawn and this mesh is built for a mask the
        // drawn neighbours do not show yet. The chunk keeps drawing its
        // previous mesh until the commit of its group swaps this one in.
        if (ok && !stale && allowHold && WouldHold(f.key, f.needsMask))
        {
            if (f.key.level > 0 && _chunks.TryGetValue(f.key, out var held) && held != null)
            {
                // Stage it: uploaded now (a direct-upload build copies
                // straight from its GPU slot, which is freed as usual), swapped
                // in by the commit. A failed upload is caught HERE, before the
                // group can count the member as ready.
                if (job.gpuMeshOwner != null || job.HoldsArenaRange) directBuildsStaged++;
                if (!HasUsableBounds(job) || !held.StageBuild(job))
                {
                    _stagedMasks.Remove(f.key);
                    OnApplyFailed(f, "staging upload failed");
                    return false;
                }
                if (_heldBuilds.TryGetValue(f.key, out var parkedBefore))
                {
                    _heldBuilds.Remove(f.key);
                    RecycleJob(parkedBefore.job);
                }
                _stagedMasks[f.key] = f.needsMask;
                ForgetFailures(f.key);
                if (!_swap.TryGetMember(f.key, out var sm) || sm.done) _swapPlanDirty = true;
                return false; // the job itself is done
            }
            if (job.gpuMeshOwner != null || job.HoldsArenaRange)
            {
                // Only a guard: a level-0 chunk does mesh direct now, but its
                // transition mask is always 0, so it is never held. Parking
                // would pin one of three GPU output slots for the whole hold,
                // applying would open the seam. Drop it and rebuild at the front.
                directBuildsRequeued++;
                RequeueFront(f.key);
                return false;
            }
            if (!HasUsableBounds(job))
            {
                OnApplyFailed(f, "non-finite bounds");
                return false;
            }
            if (_heldBuilds.TryGetValue(f.key, out var prev) && prev != f)
                RecycleJob(prev.job); // a newer build superseded one already parked for this key
            _heldBuilds[f.key] = f;
            // Parked outside every pending group: the change set is out of
            // date (the group already committed). Re-plan so it still commits.
            if (!_swap.TryGetMember(f.key, out var m) || m.done) _swapPlanDirty = true;
            return true;
        }

        if (ok && !stale)
        {
            if (!_chunks.TryGetValue(f.key, out var chunk) || chunk == null)
            {
                chunk = CreateChunk(f.key);
                _chunks[f.key] = chunk;
            }
            ApplyLevelSettings(chunk, f.key);
            // Only the streaming path defers: BuildBatchSync's callers expect
            // collision to be live the moment it returns, and edit mode never
            // reaches Update() to pump the bakes anyway.
            job.deferColliderBake = !_applyingSync && Application.isPlaying;
            _stagedMasks.Remove(f.key); // ApplyBuild supersedes anything staged
            if (!HasUsableBounds(job) || !chunk.ApplyBuild(job))
            {
                OnApplyFailed(f, "mesh upload failed");
                return false;
            }
            // Same call as the mesh: ApplyBuild set chunk.StyleMask from the job.
            ApplyTerrainMaterial(chunk);
            // ColliderPending: a direct-upload LOD0 chunk is waiting for its
            // collider readback (then its bake), not only for a bake.
            if (chunk.ColliderPending && !chunk.bakeTracked)
            {
                chunk.bakeTracked = true;
                _pendingBakes.Add(chunk);
            }
            _generatedNeeds[f.key] = f.needsMask;
            ForgetFailures(f.key);
            // No reveal here: a hidden chunk is shown only by a commit
            // (SweepRetiring), together with whatever it replaces.
        }
        else if (!ok && IsDesired(f.key))
        {
            // Build threw: force a retry (the dirty claim was consumed at
            // dispatch, so without this the chunk would stay stale forever).
            if (job.refreshCollider) _dirtyPhysics.Add(f.key);
            if (_dirty.Add(f.key)) _dirtyJobs.Add(f.key);
        }
        else if (ok && stale && IsDesired(f.key) && NeedsWork(f.key))
        {
            // Rebuild with fresh inputs -- at the FRONT of the remaining queue.
            // These are usually swap-critical chunks near LOD boundaries;
            // appending at the end would park them behind far-away work.
            RequeueFront(f.key);
        }
        return false;
    }

    void RequeueFront(ChunkKey key) => _jobs.Insert(Mathf.Min(_jobCursor, _jobs.Count), key);

    // Returns the job to the pool. ClearGpuRaw releases its GPU output slot
    // reference, if it still holds one.
    void RecycleJob(ChunkMeshJob job)
    {
        ClearGpuRaw(job); // insurance: normally already null (one-shot-consumed inside ChunkMesher.Build), but Build() can exit early on an exception
        job.ResetOutputs();
        _meshJobPool.Push(job);
    }

    // NaN or infinite bounds (seen from the GPU mesher's counts right after a
    // shader-compiler restart) make Unity refuse the mesh's buffers, which is
    // the "vertex buffer #0 is null" exception in ApplyBuild. Rejected before
    // anything is uploaded. Empty meshes have no bounds to check.
    static bool HasUsableBounds(ChunkMeshJob job) =>
        job.vertexCount <= 0 || job.indexCount <= 0 || MarchingChunk.IsFinite(job.bounds);

    // The job is never lost (task 1.6.7): the key goes back to the front of
    // the queue, meshed on the CPU next time (the GPU result is what failed).
    // After kMaxApplyFailures in a row it goes to slow retry (see the fields).
    void OnApplyFailed(InFlight f, string reason)
    {
        var key = f.key;
        if (!IsDesired(key)) { ForgetFailures(key); return; }
        _failTotal[key] = _failTotal.TryGetValue(key, out int total) ? total + 1 : 1;
        int n = _applyFailures.TryGetValue(key, out int prev) ? prev + 1 : 1;
        bool slow = _slowCycles.TryGetValue(key, out int cycles);
        if (n >= kMaxApplyFailures || slow)
        {
            // No give-up: one attempt at a time, backing off, all on the CPU.
            _applyFailures.Remove(key);
            _forceCpuMesh.Add(key);
            _slowCycles[key] = cycles + 1;
            float delay = Mathf.Min(kSlowRetrySeconds * (1 << Mathf.Min(cycles, 10)), kSlowRetryMaxSeconds);
            _slowRetry[key] = Time.realtimeSinceStartup + delay;
            if (f.job.refreshCollider) _dirtyPhysics.Add(key);
            if (!slow)
                Debug.LogFormat(LogType.Error, LogOption.NoStacktrace, null,
                    "[MCChunkManager] {0}: {1}, {2} times in a row; retrying on the CPU after 2 s, backing off to " +
                    "{3:F0} s (not logged again). What it replaces stays drawn until it builds.",
                    Describe(key), reason, n, kSlowRetryMaxSeconds);
            return;
        }
        _applyFailures[key] = n;
        _forceCpuMesh.Add(key);
        Debug.LogFormat(LogType.Warning, LogOption.NoStacktrace, null,
            "[MCChunkManager] {0}: {1}; requeued on the CPU mesher (attempt {2}).", Describe(key), reason, n + 1);
        if (f.job.refreshCollider) _dirtyPhysics.Add(key);
        _dirty.Add(key); // PrepareBuild skips a key whose mask did not change unless it is dirty
        RequeueFront(key);
    }

    // Synchronous build+apply for a batch of chunks -- the initial ground
    // under the player at Start(), and bulk regeneration (ProcessAllJobsNow).
    // Batches ALL of them through one (or a couple of) blocking GPU dispatch
    // instead of one per chunk: GetData()/pipeline-flush overhead is
    // nontrivial per call regardless of payload size, so doing this
    // per-chunk in a tight loop -- as a naive single-key BuildSync would --
    // turns bulk regeneration into a stall-per-chunk fest.
    // Chunk-count cap per GPU sub-batch: bounds how large a single dispatch's
    // buffers get for a big bulk regen (hundreds of chunks), independent of
    // TerrainGpuSampler's own 65535-groups-per-axis handling -- that removes
    // the hard failure, this keeps memory/copy-out cost sane regardless.
    const int kMaxChunksPerSyncBatch = 32;

    void BuildBatchSync(List<ChunkKey> keys)
    {
        _applyingSync = true;
        try { BuildBatchSyncInner(keys); }
        finally { _applyingSync = false; }
    }

    void BuildBatchSyncInner(List<ChunkKey> keys)
    {
        // Same admission checks DispatchBuilds applies to the async path --
        // without these, every chunk in a sync batch (initial spawn burst,
        // "Generate/Refresh All Chunks") paid full GPU dispatch cost even
        // when provably empty or already covered by a cached base density,
        // which the async streaming path has skipped since the GPU port.
        var toGpu = new List<InFlight>();
        var toGpuMesh = new List<InFlight>();
        foreach (var key in keys)
        {
            var f = PrepareBuild(key);
            if (f == null) continue;

            if (TryFastEmptySkip(f))
            {
                FinishEmptyBuild(f);
                continue;
            }
            if (!f.structural && KnowsItsRock(f.job) &&
                _densityCache.TryGetValue(key, out var cached) && cached.needsMask == f.needsMask)
            {
                ApplyDensityCache(f.job, cached);
                ChunkMesher.Build(f.job);
                ApplyBuildResult(f);
                continue;
            }
            // Chunks the GPU can take end to end skip BOTH the density
            // readback and ChunkMesher. Everything else keeps the existing
            // "GPU fills the grid, CPU marches it" path.
            if (UseGpuMeshing && !_forceCpuMesh.Contains(key) && TerrainGpuMesher.CanMesh(f.job)) toGpuMesh.Add(f);
            else toGpu.Add(f);
        }

        // Drains by gathering, for the same reason as the async path: a bulk
        // regen interleaves collider and non-collider chunks, and taking
        // contiguous runs would submit one-chunk batches through most of it.
        while (toGpuMesh.Count > 0)
        {
            int count = GatherHomogeneous(toGpuMesh, 0, _batchIdxScratch, out bool syncReadback);
            if (count == 0) break;
            _batchPickScratch.Clear();
            for (int i = 0; i < count; i++) _batchPickScratch.Add(toGpuMesh[_batchIdxScratch[i]]);
            RemoveGathered(toGpuMesh, _batchIdxScratch);
            RunGpuMeshSync(_batchPickScratch, syncReadback);
        }

        for (int start = 0; start < toGpu.Count; start += kMaxChunksPerSyncBatch)
        {
            int count = Mathf.Min(kMaxChunksPerSyncBatch, toGpu.Count - start);
            var sub = toGpu.GetRange(start, count);
            RunGpuSyncIfAvailable(sub);
            foreach (var f in sub)
            {
                ChunkMesher.Build(f.job);
                ApplyBuildResult(f);
            }
        }
    }

    bool UseGpuMeshing => gpuMeshing && _gpuMesher != null && _gpuMesher.IsAvailable;

    // How many entries starting at `from` share the first one's buildCollider,
    // capped at one batch. Batches have to be homogeneous in it: collider
    // chunks take the readback path and everything else direct upload, and a
    // mixed batch would mean tracking two different output-slot lifetimes at
    // once. Admission order is nearest-first, so LOD0 clusters anyway and the
    // usual cost of this is nothing.
    // How many entries starting at `from` share the first one's readback
    // requirement, capped at one batch. Batches must be homogeneous in it:
    // direct upload leaves the geometry in a GPU output slot, and mixing that
    // with readback chunks in one batch would mean two different slot
    // lifetimes at once.
    //
    // A chunk needs readback when it builds a COLLIDER synchronously -- PhysX
    // cooks from CPU-side data, which a compute-written mesh does not have,
    // and BuildBatchSync cannot wait for an async one (NeedsReadback). (Held builds
    // used to need it too, to park without pinning a GPU slot; since fix
    // round 1 they stage straight from the slot into the chunk's second mesh.)
    // GATHERS one batch of entries sharing the head's readback requirement,
    // scanning the whole queue, and reports their indices in `into` (ascending).
    //
    // It gathers rather than taking a contiguous run, and that distinction is
    // the whole point. Homogeneity used to be keyed on buildCollider alone,
    // which clusters -- colliders are LOD0-only and admission is nearest-first
    // -- so a contiguous run reliably returned a full batch. Keying it on
    // NeedsReadback (when it still included held keys) broke that: held keys
    // were scattered through the queue by construction, so held and unheld
    // interleaved. A run stopping at
    // the first mismatch then returns 1 whenever anything is retiring -- the
    // entire time the player moves -- and since StageGpuMeshBatch dispatches
    // exactly one batch per Update, GPU meshing collapsed from 4 chunks/frame
    // to 1. Gathering keeps batches full without giving up homogeneity.
    int GatherHomogeneous(List<InFlight> src, int from, List<int> into, out bool needsReadback)
    {
        into.Clear();
        needsReadback = false;
        if (from >= src.Count) return 0;
        needsReadback = NeedsReadback(src[from]);
        for (int i = from; i < src.Count && into.Count < TerrainGpuMesher.MaxChunksPerBatch; i++)
            if (NeedsReadback(src[i]) == needsReadback) into.Add(i);
        return into.Count;
    }

    // Caves (Task 4): true once the GPU cave atlas holds every key the jobs'
    // grids can sample. The keys are built on the atlas's worker thread (about
    // 1 ms each), so the first batch in a new area waits a frame or two
    // instead of costing main-thread time; it must not dispatch without its
    // caves. Never blocks. idx: the gathered subset of src, or null for all.
    bool GpuCavesReady(List<InFlight> src, List<int> idx)
    {
        if (_gpuSampler == null || !_gpuSampler.HasCaves) return true;
        _gpuSampler.BeginCaveRegion();
        int n = idx != null ? idx.Count : src.Count;
        for (int i = 0; i < n; i++)
        {
            var f = src[idx != null ? idx[i] : i];
            if (!_boxesValid || !IsDesired(f.key)) continue; // dropped at dispatch anyway
            ChunkMesher.PlanGridRequests(f.job, _planScratch);
            foreach (var pr in _planScratch)
                _gpuSampler.AddCaveGrid(pr.origin, pr.step, pr.countX, pr.countY, pr.countZ);
        }
        return !_gpuSampler.CaveRegionPending();
    }

    // Back to front, so the indices still to be removed stay valid.
    static void RemoveGathered(List<InFlight> src, List<int> idx)
    {
        for (int i = idx.Count - 1; i >= 0; i--) src.RemoveAt(idx[i]);
    }

    readonly List<int> _batchIdxScratch = new();
    readonly List<InFlight> _batchPickScratch = new();

    // Only a SYNCHRONOUS collider build needs the CPU copy before it applies:
    // BuildBatchSync's callers (the initial ground under the player, editor
    // Generate/Refresh) expect collision the moment it returns. A streaming
    // LOD0 chunk uploads direct and is drawn at once; its collider is read
    // back from the drawn mesh and bound a few frames later, while
    // IsLevel0ColliderReady keeps the collision tiles under it (vertex
    // pulling, Task 1). A build that will be held does not need it either: it
    // stages straight from its GPU slot (fix round 1).
    bool NeedsReadback(InFlight f) => NeedsReadbackFor(_applyingSync, f.job.buildCollider);

    internal static bool NeedsReadbackFor(bool applyingSync, bool buildCollider) => applyingSync && buildCollider;

    // Scratch for RunGpuMeshSync -- this runs in a loop over hundreds of
    // chunks during a bulk regen, so it does not allocate per batch.
    readonly List<ChunkMeshJob> _meshJobsScratch = new();
    bool[] _meshedScratch;

    void RunGpuMeshSync(List<InFlight> inflights, bool needsReadback)
    {
        _meshJobsScratch.Clear();
        foreach (var f in inflights) _meshJobsScratch.Add(f.job);
        if (_meshedScratch == null || _meshedScratch.Length < inflights.Count)
            _meshedScratch = new bool[TerrainGpuMesher.MaxChunksPerBatch];
        Array.Clear(_meshedScratch, 0, _meshedScratch.Length);

        // Direct upload is safe here even though this path is synchronous: every
        // chunk is applied (and so releases its slot reference) before this
        // method returns.
        _gpuMesher.removeFloaters = removeFloaters;
        ChunkMesher.RemoveFloatersEnabled = removeFloaters;
        bool ok = _gpuMesher.MeshBatchSync(_meshJobsScratch, _meshedScratch,
                                           gpuMeshDirectUpload && !needsReadback);

        for (int i = 0; i < inflights.Count; i++)
        {
            // Per-chunk fallback, not per-batch: a single chunk can overflow
            // the kernel's output capacity while the rest of the batch is
            // fine. ChunkMesher.Build re-samples the grid itself (gpuRaw* are
            // null here), so the fallback is correct, just slower.
            if (!ok || !_meshedScratch[i]) ChunkMesher.Build(inflights[i].job);
            ApplyBuildResult(inflights[i]);
        }
    }

    // Blocking GPU fill for a batch of already-prepared jobs (BuildBatchSync
    // only) -- ComputeBuffer.GetData() stalls the calling thread, which is
    // fine here: these paths (initial spawn, editor "Generate/Refresh All
    // Chunks") already tolerate it, and GetData() works identically in and
    // out of Play mode with no player-loop dependency (unlike pumping
    // AsyncGPUReadback.Update() manually would need).
    void RunGpuSyncIfAvailable(List<InFlight> inflights)
    {
        if (_gpuSampler == null || !_gpuSampler.IsWorldGpuCapable || inflights.Count == 0) return;

        var requests = new List<TerrainGpuSampler.Request>();
        foreach (var f in inflights)
        {
            var job = f.job;
            ChunkMesher.PlanGridRequests(job, _planScratch);
            foreach (var req in _planScratch)
            {
                int len = req.countX * req.countY * req.countZ;
                float[] dest = req.kind switch
                {
                    ChunkMesher.PlannedRequest.Kind.Regular => job.RentGpuRawRegular(len),
                    ChunkMesher.PlannedRequest.Kind.Face => job.RentGpuRawFace(req.face, len),
                    _ => job.RentGpuRawCollision(len),
                };
                requests.Add(new TerrainGpuSampler.Request
                {
                    origin = req.origin,
                    step = req.step,
                    countX = req.countX,
                    countY = req.countY,
                    countZ = req.countZ,
                    dest = dest,
                });
            }
        }
        if (requests.Count == 0) return;

        bool ok = _gpuSampler.SubmitBatchSync(requests);
        foreach (var f in inflights)
        {
            if (!ok) ClearGpuRaw(f.job);
            else SaveDensityCache(f); // let future edit-only rebuilds of this chunk skip GPU entirely
        }
    }

    void ProcessAllJobsNow()
    {
        var keys = new List<ChunkKey>();
        while (_dirtyCursor < _dirtyJobs.Count) keys.Add(_dirtyJobs[_dirtyCursor++]);
        while (_jobCursor < _jobs.Count) keys.Add(_jobs[_jobCursor++]);
        BuildBatchSync(keys);
        _dirtyJobs.Clear();
        _dirtyCursor = 0;
        SweepRetiring();
    }

    void ApplyLevelSettings(MarchingChunk chunk, ChunkKey key)
    {
        float S = LevelChunkSize(key.level);
        chunk.transform.position = (Vector3)key.coord * S;
        chunk.lodLevel = key.level;
        chunk.cells = CellsPerChunk;
        chunk.cellSize = S / CellsPerChunk.x;
        chunk.densitySampling = 1;
        chunk.isoLevel = IsoLevel;
        chunk.densityField = _renderField;
        chunk.physicsDensityField = _physicsField;

        // Only full-detail chunks need physics; the player can't reach coarser
        // rings before their region is re-generated at level 0.
        chunk.generateCollider = key.level == 0;
        chunk.gameObject.layer = worldConfig ? worldConfig.terrainLayer : 0;
        // Vertex pulling: where this chunk's geometry goes (null: its Mesh).
        chunk.Uploader = _pulledActive ? _gpuMesher : null;
        chunk.Arena = _pulledActive ? _arena : null;
        chunk.DrawList = _pulledActive ? _drawList : null; // after Arena: the record needs both
    }

    MarchingChunk CreateChunk(ChunkKey key)
    {
        var go = AcquireChunk();
        go.gameObject.name = $"Chunk_L{key.level}_{key.coord.x}_{key.coord.y}_{key.coord.z}";
        // A chunk is derived data: it is rebuilt from the density field
        // whenever the clipmap wants it, so serializing it into the scene
        // stores nothing that cannot be regenerated -- and it stores a LOT.
        // Generating in the editor and saving once left 2859 chunk meshes in
        // SampleScene.unity, 203 MB, which costs frame rate forever after; and
        // because chunk throughput is frame-rate bound (one GPU batch per
        // Update, a 6 ms apply budget), a heavy scene slows GENERATION too.
        //
        // DontSaveInEditor, not DontSave: the latter also opts the object out
        // of being destroyed on scene load, which would leak chunks instead.
        go.gameObject.hideFlags = HideFlags.DontSaveInEditor;
        go.autoRegenerate = false;
        // A pooled chunk carries whatever renderer state it was released with,
        // and visibility is only ever raised after this point (by a commit in
        // SweepRetiring) -- so this is the one place it gets lowered, while
        // the chunk still has no mesh to show.
        go.SetVisible(false);
        ApplyLevelSettings(go, key);
        go.StyleMask = 0u; // a pooled chunk's mask belongs to its previous mesh
        go.StyleMaskVersion = -1;
        ApplyTerrainMaterial(go);
        go.gameObject.SetActive(true);
        return go;
    }

    [ContextMenu("Refresh All Chunks")]
    void RefreshExistingChunks()
    {
        if (!target)
        {
            Debug.LogWarning("No target set for chunk generation!");
            return;
        }
        SnapTargetToPlanetSurfaceIfStranded(); // same globe trap as GenerateAllChunks -- see its comment
        MarkAllForRebuild();
        _boxesValid = false;
        if (BoxesChanged()) { }
        RecomputeTargets();
        ProcessAllJobsNow();
    }

    // The clipmap is centred on `target`, so on a globe the target has to be
    // near the surface or generation produces nothing: every level whose box
    // fits inside the shell is (correctly) skipped as all-solid by
    // PlanetField.TryGetEmptySkip, and every level beyond it as all-air.
    //
    // In Play mode this never comes up, because PlayerBootstrap teleports the
    // player to center + up * SafeSpawnRadius before anything generates. In
    // the Editor nothing does that, and a player parked at a perfectly
    // sensible flat-world position -- near the origin -- is sitting at the
    // PLANET'S CENTRE, a full radius of solid rock away from any surface.
    // That is why "Generate All Chunks" appears to do nothing on a globe
    // while working fine both in Play mode and with useGlobe off.
    //
    // Editor-only, and only when the target is genuinely stranded: a target
    // legitimately above the peaks or inside a cave is left alone.
    void SnapTargetToPlanetSurfaceIfStranded()
    {
        if (Application.isPlaying || !target) return;
        var planet = BaseField as PlanetField;
        if (planet == null) return;
        if (!planet.TryGetSurfaceBand(out float rLo, out float rHi)) return;

        // Criterion: can LEVEL 0 -- the only full-detail, collider-bearing
        // level -- reach the shell at all? If not, the clipmap pyramid is
        // centred in the wrong place and at best a few coarse fragments come
        // out, which is not what anyone pressing this button wants.
        float reach = LevelChunkSize(0) * Extent * 0.5f;
        Vector3 rel = target.position - planet.center;
        float dist = rel.magnitude;
        if (dist > rLo - reach && dist < rHi + reach) return; // level 0 can reach ground; leave the target alone

        Vector3 dir = dist > 1e-6f ? rel / dist : Vector3.up;
        Vector3 dst = planet.center + dir * planet.SafeSpawnRadius();
#if UNITY_EDITOR
        UnityEditor.Undo.RecordObject(target, "Snap terrain target to planet surface");
#endif
        target.position = dst;
        Debug.Log($"[MCChunkManager] Target sat {dist:F0}m from the planet centre, outside the " +
                  $"{rLo:F0}..{rHi:F0}m surface shell, so level-0 chunks had no ground to find and every " +
                  $"chunk was skipped as all-solid or all-air. Moved it to {dst} -- the same place " +
                  $"PlayerBootstrap drops the player in Play mode, which is why this only ever broke in the " +
                  $"Editor. Undo to put it back.", target);
    }

    [ContextMenu("Generate All Chunks")]
    public void GenerateAllChunks()
    {
        if (!target)
        {
            Debug.LogWarning("No target set for chunk generation!");
            return;
        }
        SnapTargetToPlanetSurfaceIfStranded();
        ClearAllChunks();
        if (BoxesChanged()) { }
        RecomputeTargets();
        ProcessAllJobsNow();
    }

    [ContextMenu("Clear All Chunks")]
    public void ClearAllChunks()
    {
        _workers?.Dispose(); _workers = null;   // chunks not begun are dropped
        foreach (var f in _inFlight)
        {
            try { f.task?.Wait(1000); } catch { }
        }
        _inFlight.Clear();
        // GPU-pipeline jobs never reached Task.Run, so there's nothing to
        // wait on -- just drop them (their pooled ChunkMeshJobs are simply
        // not returned to _meshJobPool, which is harmless; GetMeshJob()
        // allocates fresh ones on demand).
        _gpuPending.Clear();
        _readyForMeshing.Clear();
        _gpuInFlightBatches.Clear();
        // Same treatment for the GPU-meshing track: its in-flight readbacks
        // are dropped by the _gpuGeneration bump below, exactly like the
        // density track's.
        foreach (var f in _readyToApply) { f.job.ReleaseGpuMesh(); f.job.ReleaseArenaRange(); }
        _gpuMeshPending.Clear();
        _gpuMeshBatches.Clear();
        _readyToApply.Clear();
        DropRound();
        foreach (var kv in _heldBuilds) { kv.Value.job.ReleaseGpuMesh(); kv.Value.job.ReleaseArenaRange(); }
        _heldBuilds.Clear();
        _stagedMasks.Clear(); // the chunks themselves are released below
        _swap.Clear();
        _swapPlanDirty = false;
        _gateSince = -1f;
        _applyFailures.Clear();
        _forceCpuMesh.Clear();
        _slowRetry.Clear();
        _failTotal.Clear();
        _slowCycles.Clear();
        // Anything still holding an output slot is gone now; force them free
        // rather than wait for reference counts that will never be decremented.
        _gpuMesher?.ResetSlots();
        _densityCache.Clear();
        _gpuGeneration++; // any already-dispatched batch's readback callback is now stale -- see field comment

        foreach (var ch in _pendingBakes)
            if (ch != null) ch.bakeTracked = false;
        _pendingBakes.Clear();

        foreach (var chunk in _chunks.Values)
            if (chunk != null) ReleaseChunk(chunk);
        foreach (var e in _retiring.Values)
            if (e.chunk != null) ReleaseChunk(e.chunk);
        _chunks.Clear();
        _retiring.Clear();
        // Vertex pulling: every range above was freed; anything that escaped
        // is fenced here too (a later free of it is ignored, never a throw).
        _arena?.Reset();
        _generatedNeeds.Clear();
        _dirty.Clear();
        _dirtyPhysics.Clear();
        _dirtyNotBefore.Clear();
        _lastDirtyDispatch.Clear();
        _inFlightDirty = 0;
        _jobs.Clear();
        _dirtyJobs.Clear();
        _jobCursor = _dirtyCursor = 0;
        _boxesValid = false;

        var allChildChunks = GetComponentsInChildren<MarchingChunk>();
        foreach (var chunk in allChildChunks)
        {
            if (chunk != null)
            {
#if UNITY_EDITOR
                DestroyImmediate(chunk.gameObject);
#else
                Destroy(chunk.gameObject);
#endif
            }
        }
    }

    void PrewarmPool()
    {
        int count = Mathf.Clamp(prewarm, 0, maxPoolSize);
        for (int i = 0; i < count; i++)
        {
            var ch = Instantiate(chunkPrefab, transform);
            ch.gameObject.name = $"PooledChunk_{i}";
            ch.gameObject.SetActive(false);
            _pool.Push(ch);
        }
    }

    MarchingChunk AcquireChunk()
    {
        if (usePooling && Application.isPlaying && _pool.Count > 0)
            return _pool.Pop();
        return Instantiate(chunkPrefab, transform);
    }

    void ReleaseChunk(MarchingChunk ch)
    {
        if (!ch) return;
        // Anything still baking for this chunk is for terrain it no longer
        // represents; drop the result (the Task itself is harmless and runs
        // out on its own -- see MarchingChunk.CancelPendingColliderBake).
        ch.CancelPendingColliderBake();
        ch.DropStaged();
        ch.ReleasePulled(); // its arena ranges (a readback in flight keeps its own until it lands)

        if (usePooling && Application.isPlaying && _pool.Count < maxPoolSize)
        {
            ch.gameObject.SetActive(false);
            ch.gameObject.name = "PooledChunk";
            _pool.Push(ch);
        }
        else
        {
#if UNITY_EDITOR
            DestroyImmediate(ch.gameObject);
#else
            Destroy(ch.gameObject);
#endif
        }
    }

    static Vector3Int FloorCoord(Vector3 worldPos, float size)
    {
        return new Vector3Int(
            Mathf.FloorToInt(worldPos.x / size),
            Mathf.FloorToInt(worldPos.y / size),
            Mathf.FloorToInt(worldPos.z / size));
    }

    static readonly Vector3Int[] FaceDirs =
    {
        new Vector3Int( 1, 0, 0), new Vector3Int(-1, 0, 0),
        new Vector3Int( 0, 1, 0), new Vector3Int( 0,-1, 0),
        new Vector3Int( 0, 0, 1), new Vector3Int( 0, 0,-1),
    };

    // Which of the 6 faces border FINER terrain? The coarse chunk owns the
    // transition cells (Transvoxel). Face order: +X, -X, +Y, -Y, +Z, -Z.
    public struct TransitionNeeds
    {
        public bool px, nx, py, ny, pz, nz;
        public bool Any => px || nx || py || ny || pz || nz;

        public bool Face(int f) => f switch
        {
            0 => px, 1 => nx, 2 => py, 3 => ny, 4 => pz, 5 => nz, _ => false
        };

        // Which of the 26 surrounding chunks are covered by a finer level, as
        // a bitmask indexed by NeighborBit(dx,dy,dz). The six face bits above
        // are the axis-aligned subset of this and drive transition CELLS; the
        // edge and corner bits drive nothing geometric -- they exist purely so
        // ChunkMesher can answer "is this boundary grid point also touched by
        // a finer chunk?", which is what decides its band-limiting filter
        // width. See ChunkMesher.PatchRegularBoundaryPlanes.
        public int neighbors;

        public static int NeighborBit(int dx, int dy, int dz) =>
            (dz + 1) * 9 + (dy + 1) * 3 + (dx + 1);

        public bool Neighbor(int dx, int dy, int dz) =>
            (neighbors & (1 << NeighborBit(dx, dy, dz))) != 0;

        // A boundary grid point is identified by which side of the chunk it
        // sits on per axis: -1 = at the minimum face, +1 = at the maximum,
        // 0 = interior to that axis. A neighbour touches the point when, on
        // every axis, it either shares that axis (d == 0) or lies on the same
        // side the point is on.
        public bool FinerTouches(int sx, int sy, int sz)
        {
            for (int dz = -1; dz <= 1; dz++)
            {
                if (dz != 0 && dz != sz) continue;
                for (int dy = -1; dy <= 1; dy++)
                {
                    if (dy != 0 && dy != sy) continue;
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx != 0 && dx != sx) continue;
                        if (dx == 0 && dy == 0 && dz == 0) continue;
                        if (Neighbor(dx, dy, dz)) return true;
                    }
                }
            }
            return false;
        }

        // Enough face grids to cover every point FinerTouches reports: for each
        // finer neighbour, one face on an axis it actually differs along. Any
        // point that neighbour touches shares that side, so it lands on that
        // face's plane.
        public bool NeedsFaceGrid(int f)
        {
            if (Face(f)) return true;
            for (int dz = -1; dz <= 1; dz++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if ((dx == 0 && dy == 0 && dz == 0) || !Neighbor(dx, dy, dz)) continue;
                        int sf = dx != 0 ? (dx > 0 ? 0 : 1)
                               : dy != 0 ? (dy > 0 ? 2 : 3)
                                         : (dz > 0 ? 4 : 5);
                        if (sf == f) return true;
                    }
            return false;
        }

        public bool AnyFaceGrid
        {
            get
            {
                for (int f = 0; f < 6; f++) if (NeedsFaceGrid(f)) return true;
                return false;
            }
        }

        public uint Mask => (uint)neighbors; // faces are a subset, so this covers both
    }
}
