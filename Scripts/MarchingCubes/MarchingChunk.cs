using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

// One terrain chunk: holds the Unity-side objects (mesh, collider, renderer)
// and applies mesh data built by ChunkMesher (usually on a worker thread).
// All configuration lives on MCChunkManager; the fields here are set by it.
[RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
public class MarchingChunk : MonoBehaviour
{
    [Header("Grid")]
    public Vector3Int cells = new(32, 32, 32);  // cells per axis
    public float cellSize = 0.5f;               // world units per cell
    public float isoLevel = 0f;

    public int densitySampling = 1;             // 1=full resolution, higher=lower poly

    [Header("Generation")]
    public bool autoRegenerate = false;
    public bool gizmoBounds = true;

    [Header("Physics")]
    public bool generateCollider = false; // set by MCChunkManager for LOD0 chunks

    public DensityField densityField;

    // Clipmap level this chunk was generated for (0 = finest ring). Set by
    // MCChunkManager.ApplyLevelSettings; consumers such as TerrainGrass use
    // it to decide which rings deserve per-blade detail.
    [System.NonSerialized] public int lodLevel;

    // Every enabled chunk, so systems that decorate the terrain (grass) can
    // walk the live set without MCChunkManager exposing its bookkeeping.
    // Pooled chunks are inactive and therefore absent; retiring chunks stay
    // until they are actually released, which is exactly when their
    // decoration should go too.
    public static readonly List<MarchingChunk> Active = new();

    // Raised (main thread) when this chunk's collision changes: a new cooked
    // collider bound, or the collider turned off. Collision tiles, the
    // NavMesh baker and the Rigidbody waker listen; nothing in the mesher does.
    public static event System.Action<MarchingChunk> ColliderChanged;

    public Mesh ColliderMesh => _collider != null && _collider.enabled ? _collider.sharedMesh : null;

    public Bounds WorldBounds
    {
        get
        {
            var size = Vector3.Scale((Vector3)cells, new Vector3(cellSize, cellSize, cellSize));
            return new Bounds(transform.position + size * 0.5f, size);
        }
    }

    // Bumped every time ApplyBuild or CommitStaged changes what the render
    // mesh holds. A consumer that caches derived data per chunk compares this
    // to know it is stale.
    public int MeshVersion { get; private set; }

    // The render mesh (null until the first build). Its vertex/index buffers
    // are Raw-addressable, see EnsureMesh.
    public Mesh RenderMesh => _mesh;

    // Biome style mask of the DRAWN mesh (BiomeStyleMask bits) and the style
    // params version it was computed under (MCChunkManager._styleParamsVersion;
    // -1 = none). MCChunkManager picks this chunk's material from the pair
    // (StyleMaterialFor), so it changes exactly when the drawn mesh does: set
    // by ApplyBuild, and by CommitStaged from the staged build's own mask. A
    // staged build's mask waits beside the staged mesh until then.
    // NonSerialized: the manager's version counter restarts on a domain reload.
    [System.NonSerialized] public uint StyleMask;
    [System.NonSerialized] public int StyleMaskVersion = -1;
    uint _stagedStyleMask;
    int _stagedStyleMaskVersion = -1;

    void OnEnable()
    {
        Active.Add(this);
        _drawEnabled = true;
        SyncDrawRecord();
    }

    /// <summary>Edit mode never calls OnEnable/OnDisable on this component, so the
    /// EditMode tests drive the draw half of them here.</summary>
    internal void SetDrawEnabledForTest(bool on)
    {
        _drawEnabled = on;
        SyncDrawRecord();
    }

    void OnDisable()
    {
        Active.Remove(this);
        _drawEnabled = false;
        SyncDrawRecord(); // a disabled chunk draws nothing, pulled or not
        if (_collider != null && _collider.enabled) ColliderChanged?.Invoke(this); // collision leaves with the chunk
    }

    // Optional separate field for collision. When set, the collider is meshed
    // from THIS field instead of sharing the render mesh — used to keep
    // visual-only terrain edits (footprints) out of physics.
    public DensityField physicsDensityField;

    Mesh _mesh;
    Mesh _colliderMesh;

    // LOD-swap staging (fix round 1). A drawn chunk's rebuild for a new
    // transition mask must not show before its swap group commits. It is
    // uploaded here, into a second mesh, when it arrives -- upload cost
    // spread over arrivals, failures caught before the group counts it as
    // ready -- and the commit only swaps the two meshes. Collider chunks
    // (LOD0) never stage: their masks never change while drawn.
    Mesh _staged;
    bool _hasStaged;
    MeshCollider _collider;
    MeshRenderer _renderer;

    // Deferred PhysX cook. Assigning MeshCollider.sharedMesh cooks the
    // collision data INLINE on the main thread, and for a 32^3 marching-cubes
    // mesh that is one of the largest single main-thread costs in the whole
    // streaming pipeline -- paid for every LOD0 chunk, and (unlike meshing)
    // not covered by MCChunkManager.generationBudgetMs. Physics.BakeMesh
    // performs the identical cook, is explicitly safe to call off the main
    // thread, and writes the result into PhysX's cache keyed on the mesh; the
    // later sharedMesh assignment then finds it warm and returns almost
    // immediately.
    //
    // The cache entry reflects the mesh's CONTENTS at bake time, and
    // _mesh/_colliderMesh are reused across rebuilds. If this chunk is
    // remeshed before its bake lands, the assignment simply cooks
    // synchronously the way it always did -- slower for that one chunk, never
    // wrong.
    Task _bakeTask;
    Mesh _pendingColliderMesh;

    // LOD0 collider from an async readback of the drawn geometry (vertex
    // pulling, Task 1). A direct-upload LOD0 build draws at once; its
    // collider is read back from the GPU buffers it was copied into, landed
    // into _colliderMesh (full kVertexLayout: creatures read its smooth
    // normals, see SurfaceMeshCache) and then bound or baked exactly as
    // ApplyCollider would. The old cooked collider stays bound until then.
    //
    // _readbackSerial is bumped by every request AND by every later collider
    // decision (a CPU build, a disable, a release), so a readback that lands
    // after any of those is dropped: a late result never binds an older
    // collider over a newer build.
    int _readbackSerial;
    bool _readbackPending;      // the current serial's readback has not landed yet
    // The current readback failed and nothing has replaced it yet. Counts as
    // pending, so IsLevel0ColliderReady stays false and the collision tiles
    // keep covering the chunk until the manager's rebuild binds a collider.
    bool _readbackFailedWaiting;

    // A former render mesh the collider is still bound to. A GPU fill leaves
    // a mesh with no CPU copy of its geometry, so it never goes into the mesh
    // object the collider (and the creature probes and NavMesh that read the
    // collider's mesh) uses: ApplyBuild fills another object and leaves this
    // one with the collider until the collider binds something else. It then
    // becomes the spare (_staged). See ApplyBuild, ReleaseHeldRenderMesh.
    Mesh _heldByCollider;

    // Vertex pulling (Task 3, MCChunkManager.vertexPulling). With an arena
    // the chunk's geometry lives in one range of the shared TerrainArena,
    // not in _mesh: the drawn range and, for a LOD-swap remask, the staged
    // one. The chunk OWNS both and frees each exactly once (FreeRange): on a
    // commit (the old drawn one), a drop, a superseding apply, ReleasePulled
    // and OnDestroy. The MeshFilter/MeshRenderer stay (decision D2); the
    // renderer is disabled while pulling, and _mesh is never filled.
    TerrainArena _arena;
    ArenaRange _drawnRange, _stagedRange;
    Bounds _drawnBounds, _stagedBounds;   // local space, from the job (no Mesh to carry them)

    // A range a collider readback in flight reads: the readback snapshots it
    // in GPU order, but the range must still not be freed (and so never
    // reused) before it lands. FreeRange hands such a range to its pin
    // instead, and the readback's completion frees it. The pin also holds
    // the arena readback token (TerrainArena.ReadbackIssued/Done), which
    // keeps a grown arena's retired buffers alive until it lands.
    sealed class ArenaPin
    {
        public TerrainArena arena;
        public ArenaRange range;
        public int token;
        public bool freeOnDone;
    }
    readonly List<ArenaPin> _pins = new();

    // Vertex pulling, Task 4: this chunk's record in the manager's
    // TerrainDrawList (DrawList, set with Arena). Exactly one while the chunk
    // is enabled, visible and has a drawn range; SyncDrawRecord adds, edits or
    // removes it in the same call that changes any of those (SetVisible,
    // CommitStaged, a pulled ApplyBuild, ReleasePulled, OnEnable/OnDisable).
    // On the mesh path DrawList is null and none of this runs.
    // NonSerialized: an Editor domain reload must not keep a handle whose list is gone.
    [System.NonSerialized] TerrainDrawList _drawList;        // where the record should be
    [System.NonSerialized] TerrainDrawList _drawHandleList;  // where DrawHandle lives (differs only mid-switch)
    [System.NonSerialized] uint _drawShippedMask;
    [System.NonSerialized] bool _drawEnabled;
    [System.NonSerialized] int _drawHandle = -1;

    // The record's handle in DrawList; -1: not drawn from the arena.
    public int DrawHandle => _drawHandle;

    internal TerrainDrawList DrawList
    {
        get => _drawList;
        set
        {
            if (value == _drawList) return;
            _drawList = value;
            SyncDrawRecord();
        }
    }

    // The record's bucket key (TerrainDrawList.Record.shippedMask). Kept on
    // the chunk, so a record removed while hidden comes back with it. 0
    // is the union material; MCChunkManager.ApplyTerrainMaterial sets it.
    internal uint DrawShippedMask
    {
        get => _drawShippedMask;
        set
        {
            if (value == _drawShippedMask) return;
            _drawShippedMask = value;
            if (_drawHandle >= 0) _drawHandleList?.SetShippedMask(_drawHandle, value);
        }
    }

    void SyncDrawRecord()
    {
        if (_drawList == null && _drawHandle < 0) return; // the mesh path: nothing, ever
        bool want = _drawList != null && _arena != null && _drawEnabled && _drawnRange.IsValid && IsVisible;
        if (_drawHandle >= 0 && (!want || _drawHandleList != _drawList))
        {
            _drawHandleList?.Remove(_drawHandle);
            _drawHandle = -1;
            _drawHandleList = null;
        }
        if (!want) return;
        Vector3 origin = transform.position;
        var rec = new TerrainDrawList.Record
        {
            firstIndex = _drawnRange.indexStart,
            indexCount = _drawnRange.indexCount,
            origin = origin,
            level = lodLevel,
            worldBounds = new Bounds(origin + _drawnBounds.center, _drawnBounds.size),
            shippedMask = _drawShippedMask,
        };
        if (_drawHandle >= 0) _drawList.Set(_drawHandle, in rec);
        else
        {
            _drawHandle = _drawList.Add(in rec);
            _drawHandleList = _drawList;
        }
    }

    // Rendering visibility as the manager set it (SetVisible). A field, not
    // the renderer's state: in pulled mode the renderer is off whatever the
    // visibility. Resolved from the renderer until the first SetVisible (a
    // prefab instance, or after a domain reload in edit mode).
    bool _visible, _visibleKnown;

    sealed class ColliderReadback
    {
        public int serial;
        public int vertexCount, indexCount;
        public uint indexBase;
        public bool defer;                     // job.deferColliderBake at request time
        public GraphicsBuffer verts, indices;  // disposed once both callbacks fired, when owned
        public bool ownsBuffers;
        public bool vertsDone, indicesDone, failed;
        public ChunkMeshJob.PackedVertex[] vertData; // landed halves, rented from the pools below
        public int[] indexData;
        public System.Action onDone;           // fired once, on every completion path (RequestColliderReadback's hook)
    }

    // Landing arrays, shared by every chunk (main thread only): a readback's
    // two halves land in separate callbacks, in either order, so each is
    // copied out on arrival and held until the other arrives. Rented per
    // readback and returned when it finishes, so the memory is the few in
    // flight, not one CPU copy more per LOD0 chunk.
    static readonly List<ChunkMeshJob.PackedVertex[]> s_vertPool = new();
    static readonly List<int[]> s_indexPool = new();
    const int kLandingPoolMax = 8;

    static T[] RentLanding<T>(List<T[]> pool, int n)
    {
        for (int i = pool.Count - 1; i >= 0; i--)
        {
            if (pool[i].Length < n) continue;
            T[] a = pool[i];
            pool.RemoveAt(i);
            return a;
        }
        return new T[(n + 4095) & ~4095]; // rounded up so later, slightly larger chunks reuse it
    }

    static void ReturnLanding<T>(List<T[]> pool, T[] a)
    {
        if (a != null && pool.Count < kLandingPoolMax) pool.Add(a);
    }

    // Must match ChunkMeshJob.PackedVertex field-for-field. Colors stay
    // Float32x4 rather than the packed UNorm8x4 a mesh often defaults to:
    // channel .a carries baked AO and .rgb carries biome blend weights that
    // the shader feeds into a sharpened blend, so 8-bit quantisation there is
    // visible as banding, not a rounding detail.
    static readonly VertexAttributeDescriptor[] kVertexLayout =
    {
        new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
        new(VertexAttribute.Normal,   VertexAttributeFormat.Float32, 3),
        new(VertexAttribute.Color,    VertexAttributeFormat.Float32, 4),
    };

    // The collider never needs normals or colors.
    static readonly VertexAttributeDescriptor[] kColliderLayout =
    {
        new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
    };

    // DontValidateIndices: the mesher emits indices it just created and
    // bounds-checked itself; Unity re-checking every one of them against the
    // vertex count is pure duplicated work on the main thread.
    // DontRecalculateBounds: PackForUpload already computed them on a worker.
    const MeshUpdateFlags kUploadFlags = MeshUpdateFlags.DontValidateIndices |
                                         MeshUpdateFlags.DontRecalculateBounds |
                                         MeshUpdateFlags.DontResetBoneBounds;

    // Set by MCChunkManager so one chunk can't be queued twice in its pump
    // list (a pooled chunk can be rebuilt while a previous bake is still
    // outstanding). Owned by the manager; meaningless here.
    [System.NonSerialized] public bool bakeTracked;

    public bool ColliderBakePending => _bakeTask != null;

    // Collision that the drawn mesh is still waiting for: a collider readback
    // in flight (or failed and not yet replaced), or a bake. While true the
    // chunk is drawn but its collider may be older than its mesh, or absent.
    public bool ColliderPending => _readbackPending || _readbackFailedWaiting || _bakeTask != null;

    // The last collider readback failed (GPU readback error). The manager
    // clears it and rebuilds the chunk's collision; until a newer collider
    // decision lands, ColliderPending stays true.
    public bool ColliderReadbackFailed { get; internal set; }

    // Rendering visibility only — colliders stay active. Used by the manager's
    // staged LOD swap: freshly generated replacement chunks stay hidden until
    // the chunk they replace can be removed in the same frame.
    public void SetVisible(bool visible)
    {
        _visible = visible;
        _visibleKnown = true;
        ApplyRendererState();
        SyncDrawRecord();
    }

    public bool IsVisible
    {
        get
        {
            if (!_visibleKnown)
            {
                if (_renderer == null) _renderer = GetComponent<MeshRenderer>();
                _visible = _renderer != null && _renderer.enabled;
                _visibleKnown = true;
            }
            return _visible;
        }
    }

    // The renderer draws only on the mesh path; pulled chunks are drawn from
    // the arena (Task 4's draw list).
    void ApplyRendererState()
    {
        bool visible = IsVisible;
        if (_renderer == null) _renderer = GetComponent<MeshRenderer>();
        if (_renderer != null) _renderer.enabled = visible && _arena == null;
    }

    // The arena this chunk's geometry goes into (null: the mesh path). Set by
    // MCChunkManager.ApplyLevelSettings. A change frees whatever the chunk
    // held in the previous one (the manager clears every chunk on a switch
    // anyway, so this is only a guard).
    internal TerrainArena Arena
    {
        get => _arena;
        set
        {
            if (value == _arena) return;
            DropStaged();
            ReleasePulled();
            _arena = value;
            ApplyRendererState();
        }
    }

    // Uploads CPU-packed builds into the arena (TerrainGpuMesher.UploadToArena).
    // Set with Arena; a direct GPU build brings its own range and needs none.
    internal TerrainGpuMesher Uploader { get; set; }

    // The drawn geometry in pulled mode (default: none, or the mesh path).
    // Indices in it are absolute arena vertex indices; positions are
    // chunk-local, so Origin places them.
    public ArenaRange DrawnRange => _drawnRange;
    public Bounds DrawnBounds => _drawnBounds; // local space
    public Vector3 Origin => transform.position;

    // Whether TryGetDrawnGeometry has something to give, and its local bounds.
    // Makes no buffer handle, so it is fine to ask every frame.
    public bool HasDrawnGeometry(out Bounds localBounds)
    {
        localBounds = default;
        if (_arena != null)
        {
            if (!_drawnRange.IsValid || !_arena.IsValid) return false;
            localBounds = _drawnBounds;
            return true;
        }
        Mesh m = _mesh;
        if (m == null || m.vertexCount == 0 || m.subMeshCount == 0 || m.GetIndexCount(0) == 0) return false;
        localBounds = m.bounds;
        return true;
    }

    // What grass scatters from: the buffers of whatever this chunk draws. The
    // arena's buffers are replaced when it grows, so use them in the same
    // call and never keep them. A mesh path's buffers are fresh handles the
    // caller disposes.
    public bool TryGetDrawnGeometry(out DrawnGeometry g)
    {
        g = default;
        if (!HasDrawnGeometry(out Bounds bounds)) return false;
        if (_arena != null)
        {
            g = new DrawnGeometry(_arena.Vertices, _arena.Indices, _drawnRange.indexStart, _drawnRange.indexCount, bounds, false);
            return true;
        }
        Mesh m = _mesh;
        var vb = m.GetVertexBuffer(0);
        var ib = m.GetIndexBuffer();
        if (vb == null || ib == null) { vb?.Dispose(); ib?.Dispose(); return false; }
        g = new DrawnGeometry(vb, ib, 0, m.GetIndexCount(0), bounds, true);
        return true;
    }

    void EnsureMesh()
    {
        if (_mesh == null)
        {
            _mesh = NewRenderMesh();
            GetComponent<MeshFilter>().sharedMesh = _mesh;
        }
    }

    static Mesh NewRenderMesh()
    {
        // A chunk mesh is derived data, regenerated from the density field
        // on demand. Without a hide flag the editor serializes one per
        // chunk into the scene -- 2859 of them and 203 MB, last time.
        var mesh = new Mesh
        {
            indexFormat = UnityEngine.Rendering.IndexFormat.UInt32,
            name = "MC_Chunk",
            // DontSaveInEditor rather than DontSave: the latter also implies
            // DontUnloadUnusedAsset, so a mesh that ever escapes Release()
            // would be pinned for the life of the process.
            hideFlags = HideFlags.DontSaveInEditor,
        };
        // Deliberately NOT MarkDynamic. It puts the mesh in a CPU-writable
        // heap that Unity may re-upload from its own system-memory copy,
        // which for a compute-written mesh means silently wiping what
        // CSCopyOut just wrote -- uninitialized buffer memory drawn as
        // terrain. It also bought nothing here any more: the hint is for
        // repeated CPU writes into an existing buffer, and every rebuild
        // reallocates via SetVertexBufferParams regardless.
        // (_colliderMesh below keeps it -- nothing ever computes into it.)
        //
        // The Raw targets are what let a compute shader address these
        // buffers at all, and must be set before SetVertexBufferParams
        // creates them. They cost nothing for meshes that never take that
        // path. See TerrainGpuMesher.CopyInto.
        mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
        mesh.indexBufferTarget |= GraphicsBuffer.Target.Raw;
        return mesh;
    }

    public bool HasStagedMesh => _hasStaged;

    // Uploads a build into the staging mesh; the drawn mesh is untouched.
    // False when it could not be filled (nothing is staged then).
    public bool StageBuild(ChunkMeshJob job)
    {
        if (_arena != null) return StagePulled(job);
        _hasStaged = false;
        bool hasGeometry = job.vertexCount > 0 && job.indexCount > 0;
        if (hasGeometry && !IsFinite(job.bounds)) return false;
        if (_staged == null) _staged = NewRenderMesh();
        if (!FillRenderMesh(_staged, job)) return false;
        _hasStaged = true;
        _stagedStyleMask = job.styleMask;
        _stagedStyleMaskVersion = job.styleParamsVersion;
        return true;
    }

    // The swap itself: the staged mesh becomes the drawn one. Cannot fail.
    public bool CommitStaged()
    {
        if (!_hasStaged) return false;
        if (_arena != null)
        {
            // Swap the ranges; the old drawn one is freed (fenced, or pinned
            // by a readback in flight). FreeRange never throws.
            ArenaRange old = _drawnRange;
            _drawnRange = _stagedRange;
            _drawnBounds = _stagedBounds;
            _stagedRange = default;
            _stagedBounds = default;
            FreeRange(old);
        }
        else
        {
            EnsureMesh();
            (_mesh, _staged) = (_staged, _mesh);
            GetComponent<MeshFilter>().sharedMesh = _mesh;
            _staged.Clear(); // the old geometry: free its buffers until the next stage
        }
        _hasStaged = false;
        StyleMask = _stagedStyleMask; // the mask travels with its mesh
        StyleMaskVersion = _stagedStyleMaskVersion;
        _stagedStyleMask = 0u;
        _stagedStyleMaskVersion = -1;
        MeshVersion++;
        SyncDrawRecord(); // the record follows the swap in the same call
        if (!generateCollider) DisableCollider();
        return true;
    }

    public void DropStaged()
    {
        if (!_hasStaged) return;
        _hasStaged = false;
        _stagedStyleMask = 0u;
        _stagedStyleMaskVersion = -1;
        if (_arena != null)
        {
            ArenaRange r = _stagedRange;
            _stagedRange = default;
            _stagedBounds = default;
            FreeRange(r);
        }
        else if (_staged != null) _staged.Clear();
    }

    // ------------------------------------------------- vertex pulling --

    // Pulled StageBuild: the build's range becomes the staged one; the drawn
    // range is untouched. A previous staged range is freed first.
    bool StagePulled(ChunkMeshJob job)
    {
        DropStaged();
        bool hasGeometry = job.vertexCount > 0 && job.indexCount > 0;
        if (hasGeometry && !IsFinite(job.bounds)) return false;
        ArenaRange r = default;
        if (hasGeometry && !AcquireRange(job, out r)) return false;
        _stagedRange = r;
        _stagedBounds = hasGeometry ? job.bounds : default;
        _hasStaged = true;
        _stagedStyleMask = job.styleMask;
        _stagedStyleMaskVersion = job.styleParamsVersion;
        return true;
    }

    // The job's geometry as a range of this chunk's arena, owned by the
    // caller: the job's own range (a direct GPU build), else its CPU-packed
    // data uploaded into a fresh one. A range from another arena, or one that
    // does not match the job's counts, is freed and never drawn.
    bool AcquireRange(ChunkMeshJob job, out ArenaRange r)
    {
        r = default;
        if (job.HoldsArenaRange)
        {
            if (job.arenaOwner == _arena &&
                job.arenaRange.vertexCount == (uint)job.vertexCount &&
                job.arenaRange.indexCount == (uint)job.indexCount)
                return job.TakeArenaRange(out r);
            // Only a direct GPU build holds a range, and it has no CPU data:
            // its packed arrays are a pooled job's leftovers from an earlier
            // build. Fail the apply (the manager re-meshes it) rather than
            // upload another chunk's geometry.
            job.ReleaseArenaRange();
            return false;
        }
        // Likewise a direct GPU build on the mesh path's slot (gpuMeshOwner),
        // or a LOD0 one whose collider was to be read back: neither ever
        // filled packedVerts for THIS build.
        if (job.gpuMeshOwner != null || job.colliderFromGpu) return false;
        return Uploader != null && Uploader.UploadToArena(job, _arena, out r);
    }

    static bool SameRange(in ArenaRange a, in ArenaRange b) =>
        a.vertexStart == b.vertexStart && a.indexStart == b.indexStart && a.generation == b.generation;

    // Frees a range this chunk owned, exactly once. A range a collider
    // readback in flight is reading is handed to its pin instead (freed when
    // the readback lands). Never throws: a bookkeeping error is logged, so a
    // commit stays impossible to fail.
    void FreeRange(ArenaRange r)
    {
        if (!r.IsValid || _arena == null) return;
        for (int i = 0; i < _pins.Count; i++)
        {
            var pin = _pins[i];
            if (pin.freeOnDone || pin.arena != _arena || !SameRange(pin.range, r)) continue;
            pin.freeOnDone = true;
            return;
        }
        try { _arena.Free(in r); }
        catch (System.Exception e) { Debug.LogException(e); }
    }

    // The readback reading pin.range has landed (or failed, or was never
    // issued): its token is returned and, if the chunk let go of the range
    // meanwhile, the range is freed now.
    void Unpin(ArenaPin pin)
    {
        _pins.Remove(pin);
        pin.arena.ReadbackDone(pin.token);
        if (!pin.freeOnDone) return;
        pin.freeOnDone = false;
        try { pin.arena.Free(in pin.range); }
        catch (System.Exception e) { Debug.LogException(e); }
    }

    // Frees the drawn and staged ranges (MCChunkManager.ReleaseChunk, a
    // switch of arena, OnDestroy). The chunk draws nothing afterwards.
    internal void ReleasePulled()
    {
        if (_arena != null && _hasStaged)
        {
            _hasStaged = false;
            _stagedStyleMask = 0u;
            _stagedStyleMaskVersion = -1;
        }
        ArenaRange staged = _stagedRange, drawn = _drawnRange;
        _stagedRange = _drawnRange = default;
        _stagedBounds = _drawnBounds = default;
        SyncDrawRecord(); // no drawn range: the record goes before the range is freed
        FreeRange(staged);
        FreeRange(drawn);
    }

    // Pulled ApplyBuild. L >= 1: stage + commit. A collider chunk takes the
    // new range, swaps it in and frees the old one in the same call; a
    // failure leaves the drawn range and the collider as they were.
    bool ApplyBuildPulled(ChunkMeshJob job)
    {
        if (!generateCollider) return StagePulled(job) && CommitStaged();

        DropStaged();
        bool hasGeometry = job.vertexCount > 0 && job.indexCount > 0;
        ArenaRange r = default;
        if (hasGeometry && !AcquireRange(job, out r)) return false;
        ArenaRange old = _drawnRange;
        _drawnRange = r;
        _drawnBounds = hasGeometry ? job.bounds : default;
        FreeRange(old);
        MeshVersion++;
        SyncDrawRecord(); // the record follows the new range in the same call
        StyleMask = job.styleMask;
        StyleMaskVersion = job.styleParamsVersion;

        if (!job.refreshCollider) return true; // visual-only edit: keep the cooked collider
        if (job.colliderFromGpu) { RequestColliderFromArena(job); return true; }
        if (job.colliderSharesRenderMesh) { ColliderFromPacked(job); return true; }
        // A separate physics mesh: exactly as on the mesh path. The render
        // mesh is empty here, so a new collider component must not adopt it.
        EnsureColliderComponent(adoptRenderMesh: false);
        return ApplyCollider(job);
    }

    // Direct GPU LOD0: the collider is read back from the drawn range. The
    // range is pinned until the readback lands.
    void RequestColliderFromArena(ChunkMeshJob job)
    {
        ArenaRange r = _drawnRange;
        if (!r.IsValid)
        {
            // Empty chunk: no geometry, no collider. Nothing to read back.
            InvalidateColliderReadback();
            EnsureColliderComponent(adoptRenderMesh: false);
            BindColliderMesh(null, job.deferColliderBake);
            return;
        }
        TerrainArena arena = _arena;
        GraphicsBuffer vb = arena.Vertices, ib = arena.Indices; // re-read: a grow replaces them
        var pin = new ArenaPin { arena = arena, range = r, token = arena.ReadbackIssued() };
        _pins.Add(pin);
        RequestColliderReadback(vb, (int)r.vertexStart, (int)r.vertexCount,
                                ib, (int)r.indexStart, (int)r.indexCount,
                                r.vertexStart, job.deferColliderBake, () => Unpin(pin));
    }

    // CPU-meshed LOD0 whose collider shares the render geometry: there is no
    // render Mesh to share in pulled mode, so _colliderMesh gets the packed
    // data itself, in the full kVertexLayout (creatures read its normals).
    void ColliderFromPacked(ChunkMeshJob job)
    {
        InvalidateColliderReadback();
        EnsureColliderComponent(adoptRenderMesh: false);
        int v = job.vertexCount, n = job.indexCount;
        bool hasData = v > 0 && n > 0 && job.packedVerts != null && job.packedIndices != null &&
                       job.packedVerts.Length >= v && job.packedIndices.Length >= n;
        if (!hasData)
        {
            BindColliderMesh(null, job.deferColliderBake);
            return;
        }
        EnsureColliderMesh();
        // A chained bake may still be reading _colliderMesh on a worker;
        // never reallocate it under one (rare, short).
        if (_bakeTask != null && !_bakeTask.IsCompleted) { try { _bakeTask.Wait(); } catch { /* reported in FinishColliderBake */ } }
        _colliderMesh.SetVertexBufferParams(v, kVertexLayout);
        _colliderMesh.SetVertexBufferData(job.packedVerts, 0, 0, v, 0, kUploadFlags);
        _colliderMesh.SetIndexBufferParams(n, IndexFormat.UInt32);
        _colliderMesh.SetIndexBufferData(job.packedIndices, 0, 0, n, kUploadFlags);
        _colliderMesh.subMeshCount = 1;
        _colliderMesh.SetSubMesh(0, new SubMeshDescriptor(0, n, MeshTopology.Triangles)
        {
            bounds = job.bounds,
            firstVertex = 0,
            vertexCount = v,
        }, kUploadFlags);
        _colliderMesh.bounds = job.bounds;
        BindColliderMesh(_colliderMesh, job.deferColliderBake);
    }

    public static bool IsFinite(Bounds b) =>
        float.IsFinite(b.center.x) && float.IsFinite(b.center.y) && float.IsFinite(b.center.z) &&
        float.IsFinite(b.extents.x) && float.IsFinite(b.extents.y) && float.IsFinite(b.extents.z);

    // Main-thread half: upload the built mesh data and update the collider.
    // False means the render mesh could not be filled; the manager requeues
    // the build. A rejected build (non-finite bounds) leaves the previous mesh
    // and collider exactly as they were; so does any failed upload on a chunk
    // without a collider.
    public bool ApplyBuild(ChunkMeshJob job)
    {
        bool hasGeometry = job.vertexCount > 0 && job.indexCount > 0;
        // NaN bounds (GPU counts decoded garbage) make Unity log "abnormal
        // mesh bounds" and then refuse the buffers: GetVertexBuffer threw
        // "vertex buffer #0 is null" below, out through the manager's Update.
        if (hasGeometry && !IsFinite(job.bounds)) return false;

        if (_arena != null) return ApplyBuildPulled(job);

        // No collider: fill the spare mesh and swap, so a failed upload leaves
        // the drawn mesh as it was instead of clearing it (a hole until the
        // retry lands). It also supersedes anything staged.
        if (!generateCollider) return StageBuild(job) && CommitStaged();

        // Collider chunks fill in place: a MeshCollider may share the render
        // mesh, and a visual-only edit keeps it bound to that object.
        EnsureMesh();
        DropStaged();
        // A deferred CPU bake about to bind _mesh (a shared-collider build
        // still cooking) would otherwise see the GPU fill below reallocate
        // its mesh, then bind it from a zeroed CPU copy. Finish it now (rare,
        // short): bound, the collider moves onto _mesh and the held branch
        // keeps that mesh, CPU copy intact.
        if (job.gpuMeshOwner != null && _pendingColliderMesh != null && _pendingColliderMesh == _mesh)
        {
            if (_bakeTask != null) { try { _bakeTask.Wait(); } catch { /* reported in FinishColliderBake */ } }
            FinishColliderBake();
        }
        bool filled;
        if (job.gpuMeshOwner != null && ColliderBoundTo(_mesh))
        {
            // Except a GPU fill into the mesh the collider is bound to: it
            // would leave that mesh with no CPU copy of the geometry the
            // collider was cooked from, which creature probes and the NavMesh
            // read through the collider. Fill another mesh object and draw
            // that; the collider keeps the old one until it binds a newer
            // collider (ReleaseHeldRenderMesh).
            // A previous held mesh is unbound by now (the collider is on
            // _mesh); free it first so this one does not overwrite it.
            if (_heldByCollider != null) ReleaseHeldRenderMesh(waitForBake: true);
            Mesh spare = _staged != null ? _staged : NewRenderMesh();
            _staged = null;
            filled = FillRenderMesh(spare, job);
            if (filled)
            {
                _heldByCollider = _mesh;
                _mesh = spare;
                GetComponent<MeshFilter>().sharedMesh = _mesh;
            }
            else _staged = spare; // left empty; the drawn mesh is untouched
        }
        else filled = FillRenderMesh(_mesh, job);
        MeshVersion++; // changed either way: a failed fill leaves it empty
        if (!filled) return false; // keep the cooked collider; the rebuild re-cooks it
        StyleMask = job.styleMask;
        StyleMaskVersion = job.styleParamsVersion;
        if (job.colliderFromGpu && generateCollider && job.refreshCollider)
            return RequestColliderFromRenderMesh(job);
        return ApplyCollider(job);
    }

    bool ColliderBoundTo(Mesh m)
    {
        if (m == null) return false;
        if (_collider == null) _collider = GetComponent<MeshCollider>();
        return _collider != null && _collider.sharedMesh == m;
    }

    // Direct-upload LOD0: the geometry is drawn already; read the collider
    // back from the render mesh's own buffers. True whatever the readback
    // does later (the drawn mesh is fine); a readback that cannot even be
    // issued is reported like a failed one, through ColliderReadbackFailed.
    bool RequestColliderFromRenderMesh(ChunkMeshJob job)
    {
        if (job.vertexCount <= 0 || job.indexCount <= 0)
        {
            // Empty chunk: no geometry, no collider. Nothing to read back.
            InvalidateColliderReadback();
            EnsureColliderComponent(adoptRenderMesh: false);
            BindColliderMesh(null, job.deferColliderBake);
            return true;
        }
        GraphicsBuffer vb = null, ib = null;
        try
        {
            vb = _mesh.GetVertexBuffer(0);
            ib = _mesh.GetIndexBuffer();
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
        }
        if (vb == null || ib == null)
        {
            vb?.Dispose();
            ib?.Dispose();
            InvalidateColliderReadback();
            MarkColliderReadbackFailed();
            return true;
        }
        IssueColliderReadback(vb, 0, job.vertexCount, ib, 0, job.indexCount, 0u,
                              job.deferColliderBake, ownsBuffers: true);
        return true;
    }

    // Uploads the job's render geometry into `mesh`. False when it could not
    // be filled; the mesh is then left empty, never holding unwritten buffers.
    bool FillRenderMesh(Mesh mesh, ChunkMeshJob job)
    {
        bool hasGeometry = job.vertexCount > 0 && job.indexCount > 0;

        // Two memcpys into buffers whose sizes we already know, instead of
        // SetVertices/SetNormals/SetColors/SetTriangles (four walks, three
        // format conversions, one full index validation) plus a
        // RecalculateBounds pass. The interleaving and the bounds were done on
        // the worker thread -- see ChunkMesher.PackForUpload.
        bool filled = true;
        if (hasGeometry)
        {
            mesh.SetVertexBufferParams(job.vertexCount, kVertexLayout);
            mesh.SetIndexBufferParams(job.indexCount, IndexFormat.UInt32);

            // Shape first, bytes second. SetSubMesh is not obviously inert on a
            // mesh that still carries an empty CPU-side copy, and if it ever
            // re-uploads from that copy it would land after a compute write and
            // wipe it. Declaring the shape up front removes the question
            // entirely; the CPU path below does not care about the order.
            mesh.subMeshCount = 1;
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, job.indexCount, MeshTopology.Triangles)
            {
                bounds = job.bounds,
                firstVertex = 0,
                vertexCount = job.vertexCount,
            }, kUploadFlags);
            mesh.bounds = job.bounds;

            if (job.gpuMeshOwner != null)
            {
                // The geometry is already in video memory; hand the mesh's own
                // buffers to a compute shader rather than pulling it down and
                // pushing it straight back up. GetVertexBuffer throws rather
                // than returning null when Unity refused the buffers; caught,
                // so the caller still releases the GPU slot and requeues.
                GraphicsBuffer vb = null, ib = null;
                try
                {
                    vb = mesh.GetVertexBuffer(0);
                    ib = mesh.GetIndexBuffer();
                    filled = vb != null && ib != null && job.gpuMeshOwner.CopyInto(job, vb, ib);
                }
                catch (System.Exception e)
                {
                    Debug.LogException(e);
                    filled = false;
                }
                finally
                {
                    vb?.Dispose();
                    ib?.Dispose();
                }
            }
            else if (job.packedVerts != null && job.packedIndices != null &&
                     job.packedVerts.Length >= job.vertexCount && job.packedIndices.Length >= job.indexCount)
            {
                mesh.SetVertexBufferData(job.packedVerts, 0, 0, job.vertexCount, 0, kUploadFlags);
                mesh.SetIndexBufferData(job.packedIndices, 0, 0, job.indexCount, kUploadFlags);
                filled = true;
            }
            else
            {
                // Neither source has data. Only reachable if a job reached here
                // with counts set but nothing behind them; render nothing
                // rather than whatever the freshly allocated buffers hold.
                filled = false;
            }

            if (!filled)
            {
                // Buffers sized but never written -- uninitialized GPU memory
                // drawn as triangles is the worst possible failure here, so
                // clear rather than leave it.
                mesh.Clear();
            }
        }
        else
        {
            mesh.Clear(); // empty chunk: no buffers to size
        }
        return filled;
    }

    bool ApplyCollider(ChunkMeshJob job)
    {

        if (!generateCollider)
        {
            DisableCollider();
            return true;
        }
        // Direct-upload LOD0 reads its collider back from the drawn mesh
        // (RequestColliderFromRenderMesh); there is no CPU data here for it.
        if (job.colliderFromGpu) return true;
        if (!job.refreshCollider) return true; // visual-only edit: keep the cooked collider

        // A newer collider decision: a readback still in flight is for older
        // geometry and must not land over this one.
        InvalidateColliderReadback();
        EnsureColliderComponent();

        Mesh colliderMesh;
        if (job.colliderSharesRenderMesh)
        {
            colliderMesh = job.indexCount > 0 ? _mesh : null;
        }
        else
        {
            EnsureColliderMesh();
            if (job.colVertexCount > 0 && job.colIndexCount > 0)
            {
                _colliderMesh.SetVertexBufferParams(job.colVertexCount, kColliderLayout);
                _colliderMesh.SetVertexBufferData(job.packedColVerts, 0, 0, job.colVertexCount, 0, kUploadFlags);
                _colliderMesh.SetIndexBufferParams(job.colIndexCount, IndexFormat.UInt32);
                _colliderMesh.SetIndexBufferData(job.packedColIndices, 0, 0, job.colIndexCount, kUploadFlags);
                _colliderMesh.subMeshCount = 1;
                _colliderMesh.SetSubMesh(0, new SubMeshDescriptor(0, job.colIndexCount, MeshTopology.Triangles)
                {
                    bounds = job.colBounds,
                    firstVertex = 0,
                    vertexCount = job.colVertexCount,
                }, kUploadFlags);
                _colliderMesh.bounds = job.colBounds;
                colliderMesh = _colliderMesh;
            }
            else
            {
                _colliderMesh.Clear();
                colliderMesh = null;
            }
        }

        BindColliderMesh(colliderMesh, job.deferColliderBake);
        return true;
    }

    // `adoptRenderMesh` false: a NEW MeshCollider must not bind the drawn
    // mesh. Unity binds (and cooks, inline) the MeshFilter's mesh into a
    // freshly added MeshCollider, and a direct-upload render mesh has no CPU
    // copy of its geometry to cook, so the collider-readback paths hide it
    // from the new component for the one call.
    void EnsureColliderComponent(bool adoptRenderMesh = true)
    {
        if (_collider == null) _collider = GetComponent<MeshCollider>();
        if (_collider != null) return;
        if (adoptRenderMesh) { _collider = gameObject.AddComponent<MeshCollider>(); return; }
        var mf = GetComponent<MeshFilter>();
        Mesh drawn = mf != null ? mf.sharedMesh : null;
        if (drawn != null) mf.sharedMesh = null;
        try { _collider = gameObject.AddComponent<MeshCollider>(); }
        finally { if (drawn != null) mf.sharedMesh = drawn; }
    }

    void EnsureColliderMesh()
    {
        if (_colliderMesh != null) return;
        _colliderMesh = new Mesh
        {
            indexFormat = UnityEngine.Rendering.IndexFormat.UInt32,
            name = "MC_Collider",
            hideFlags = HideFlags.DontSaveInEditor, // derived data; see EnsureMesh
        };
        _colliderMesh.MarkDynamic();
    }

    // Binds `colliderMesh` (null: no collision) now, or cooks it off the main
    // thread first and binds it in FinishColliderBake. Shared by the CPU
    // collider path and the landing of a collider readback.
    void BindColliderMesh(Mesh colliderMesh, bool deferBake)
    {
        if (colliderMesh == null)
        {
            _collider.sharedMesh = null;
            _collider.enabled = false;
            _pendingColliderMesh = null;
            ReleaseHeldRenderMesh();
            ColliderChanged?.Invoke(this);
            return;
        }

        if (!deferBake)
        {
            _collider.sharedMesh = null; // force PhysX re-cook after mesh change
            _collider.sharedMesh = colliderMesh;
            _collider.enabled = true;
            _pendingColliderMesh = null;
            ReleaseHeldRenderMesh();
            ColliderChanged?.Invoke(this);
            return;
        }

        // Deliberately NOT clearing sharedMesh here. Clearing is what forces
        // the re-cook, so doing it now would leave this chunk with no
        // collision at all for the frames the bake takes -- and a full
        // regenerate (TerrainTuning / Inspector change) can hit the chunk the
        // player is standing on, dropping them through the world. Leaving the
        // previous cooked data bound means the worst case is collision that
        // lags the visual mesh by a frame or two, which is what a streaming
        // world does everywhere else anyway. FinishColliderBake does the
        // null-then-assign once the cook is actually ready.
        int meshId = colliderMesh.GetInstanceID(); // Unity object access: must happen here, on the main thread
        _pendingColliderMesh = colliderMesh;

        // CHAINED, not just overwritten: a rebuild can land while an earlier
        // bake for this chunk is still running, and both read the same reused
        // Mesh. Chaining keeps them serialized (they target the same PhysX
        // cache entry anyway) and, more importantly, makes "_bakeTask has
        // completed" imply "every bake this chunk ever started has completed"
        // -- which is what lets OnDestroy free the mesh safely after a single
        // Wait().
        Task prev = _bakeTask;
        _bakeTask = (prev == null || prev.IsCompleted)
            ? Task.Run(() => Physics.BakeMesh(meshId, false))
            : prev.ContinueWith(_ => Physics.BakeMesh(meshId, false));
    }

    // ------------------------------------------------- collider readback --

    // Reads a LOD0 collider back from GPU geometry: `vertexCount` 40-byte
    // kVertexLayout vertices at `firstVertex` of `verts`, `indexCount` UInt32
    // indices at `firstIndex` of `indices`, each minus `indexBase` (the range's
    // first vertex in a shared buffer). On landing, if no newer collider
    // decision came in between, the result fills _colliderMesh and is bound
    // or baked like ApplyCollider's (`deferBake`, captured now; the streaming
    // path defers). A GPU error sets ColliderReadbackFailed.
    //
    // The buffers are the CALLER's: they must stay alive (and the ranges
    // unchanged) until the readback has landed. `onDone` (main thread) fires
    // exactly once when it has -- landed, failed, stale or never issued -- so
    // the caller knows when it may let go (the arena path: Unpin).
    internal void RequestColliderReadback(GraphicsBuffer verts, int firstVertex, int vertexCount,
                                          GraphicsBuffer indices, int firstIndex, int indexCount,
                                          uint indexBase, bool deferBake = true, System.Action onDone = null)
    {
        if (verts == null || indices == null || vertexCount <= 0 || indexCount <= 0)
        {
            InvalidateColliderReadback();
            MarkColliderReadbackFailed();
            InvokeDone(onDone);
            return;
        }
        IssueColliderReadback(verts, firstVertex, vertexCount, indices, firstIndex, indexCount,
                              indexBase, deferBake, ownsBuffers: false, onDone);
    }

    static void InvokeDone(System.Action onDone)
    {
        if (onDone == null) return;
        try { onDone(); }
        catch (System.Exception e) { Debug.LogException(e); }
    }

    void IssueColliderReadback(GraphicsBuffer verts, int firstVertex, int vertexCount,
                               GraphicsBuffer indices, int firstIndex, int indexCount,
                               uint indexBase, bool deferBake, bool ownsBuffers, System.Action onDone = null)
    {
        InvalidateColliderReadback(); // supersedes anything in flight
        var rb = new ColliderReadback
        {
            serial = _readbackSerial,
            vertexCount = vertexCount,
            indexCount = indexCount,
            indexBase = indexBase,
            defer = deferBake,
            verts = verts,
            indices = indices,
            ownsBuffers = ownsBuffers,
            onDone = onDone,
        };
        _readbackPending = true;
        const int kStride = 40; // kVertexLayout: float3 position, float3 normal, float4 color
        try
        {
            AsyncGPUReadback.Request(verts, vertexCount * kStride, firstVertex * kStride,
                r => OnColliderReadback(rb, r, true));
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            rb.vertsDone = rb.failed = true;
        }
        try
        {
            AsyncGPUReadback.Request(indices, indexCount * sizeof(int), firstIndex * sizeof(int),
                r => OnColliderReadback(rb, r, false));
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            rb.indicesDone = rb.failed = true;
        }
        // Both failed to issue: nothing will call back.
        if (rb.vertsDone && rb.indicesDone) FinishColliderReadback(rb);
    }

    // Main thread (AsyncGPUReadback callbacks run in the player loop).
    void OnColliderReadback(ColliderReadback rb, AsyncGPUReadbackRequest req, bool isVerts)
    {
        if (isVerts) rb.vertsDone = true; else rb.indicesDone = true;
        if (req.hasError) rb.failed = true;
        else if (!rb.failed && rb.serial == _readbackSerial && _readbackPending)
        {
            // Copied out now: the request's data is only valid in this callback.
            try
            {
                if (isVerts)
                {
                    NativeArray<ChunkMeshJob.PackedVertex> src = req.GetData<ChunkMeshJob.PackedVertex>();
                    if (src.Length < rb.vertexCount) rb.failed = true;
                    else
                    {
                        rb.vertData = RentLanding(s_vertPool, rb.vertexCount);
                        NativeArray<ChunkMeshJob.PackedVertex>.Copy(src, 0, rb.vertData, 0, rb.vertexCount);
                    }
                }
                else
                {
                    NativeArray<int> src = req.GetData<int>();
                    if (src.Length < rb.indexCount) rb.failed = true;
                    else
                    {
                        rb.indexData = RentLanding(s_indexPool, rb.indexCount);
                        NativeArray<int>.Copy(src, 0, rb.indexData, 0, rb.indexCount);
                        if (rb.indexBase != 0u)
                        {
                            int b = (int)rb.indexBase;
                            int[] d = rb.indexData;
                            for (int i = 0; i < rb.indexCount; i++)
                                if ((uint)(d[i] -= b) >= (uint)rb.vertexCount) rb.failed = true; // outside its range
                        }
                    }
                }
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                rb.failed = true;
            }
        }
        if (rb.vertsDone && rb.indicesDone) FinishColliderReadback(rb);
    }

    void FinishColliderReadback(ColliderReadback rb)
    {
        if (rb.ownsBuffers)
        {
            rb.verts?.Dispose();
            rb.indices?.Dispose();
        }
        rb.verts = rb.indices = null;
        try { LandColliderReadback(rb); }
        finally
        {
            ReturnLanding(s_vertPool, rb.vertData);
            ReturnLanding(s_indexPool, rb.indexData);
            rb.vertData = null;
            rb.indexData = null;
            var done = rb.onDone;
            rb.onDone = null;
            InvokeDone(done);
        }
    }

    void LandColliderReadback(ColliderReadback rb)
    {
        // Stale: a newer request or collider decision superseded it, or the
        // chunk was released or destroyed.
        if (rb.serial != _readbackSerial || !_readbackPending) return;
        _readbackPending = false;
        if (!this) return; // destroyed; OnDestroy already invalidated, kept as a guard

        if (rb.failed || rb.vertData == null || rb.indexData == null) { MarkColliderReadbackFailed(); return; }
        if (!generateCollider) return;

        EnsureColliderComponent(adoptRenderMesh: false);
        EnsureColliderMesh();
        // An earlier chained bake may still be reading _colliderMesh on a
        // worker; never reallocate it under one (rare, short).
        if (_bakeTask != null && !_bakeTask.IsCompleted) { try { _bakeTask.Wait(); } catch { /* reported in FinishColliderBake */ } }
        try
        {
            _colliderMesh.SetVertexBufferParams(rb.vertexCount, kVertexLayout);
            _colliderMesh.SetVertexBufferData(rb.vertData, 0, 0, rb.vertexCount, 0, kUploadFlags);
            _colliderMesh.SetIndexBufferParams(rb.indexCount, IndexFormat.UInt32);
            // Validated, unlike the render upload: PhysX cooks from these, and
            // an out-of-range index there is a crash, not a stray triangle.
            _colliderMesh.SetIndexBufferData(rb.indexData, 0, 0, rb.indexCount,
                                             MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontResetBoneBounds);
            _colliderMesh.subMeshCount = 1;
            // Bounds recalculated here (no DontRecalculateBounds): the
            // readback carries none.
            _colliderMesh.SetSubMesh(0, new SubMeshDescriptor(0, rb.indexCount, MeshTopology.Triangles)
            {
                firstVertex = 0,
                vertexCount = rb.vertexCount,
            }, MeshUpdateFlags.DontValidateIndices | MeshUpdateFlags.DontResetBoneBounds);
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            _colliderMesh.Clear();
            MarkColliderReadbackFailed();
            return;
        }
        BindColliderMesh(_colliderMesh, rb.defer);
    }

    void MarkColliderReadbackFailed()
    {
        ColliderReadbackFailed = true;
        _readbackFailedWaiting = true;
    }

    // Any newer collider decision (a request, a CPU collider, a disable, a
    // release) makes every readback in flight stale.
    void InvalidateColliderReadback()
    {
        _readbackSerial++;
        _readbackPending = false;
        _readbackFailedWaiting = false;
        ColliderReadbackFailed = false;
    }

    // Frees the former render mesh the collider was holding, once the
    // collider is off it and no bake can still be reading it. It becomes the
    // spare mesh (_staged) when there is none. `waitForBake`: block on a bake
    // still in flight instead of trying again later (rare; see ApplyBuild).
    void ReleaseHeldRenderMesh(bool waitForBake = false)
    {
        Mesh held = _heldByCollider;
        if (held == null) return;
        if (_collider != null && _collider.sharedMesh == held) return; // still bound
        if (_bakeTask != null && !_bakeTask.IsCompleted)
        {
            if (!waitForBake) return; // FinishColliderBake tries again
            try { _bakeTask.Wait(); } catch { /* faults are reported in FinishColliderBake */ }
        }
        if (_pendingColliderMesh == held) _pendingColliderMesh = null;
        _heldByCollider = null;
        if (_staged == null && !_hasStaged)
        {
            held.Clear();
            _staged = held;
        }
        else DestroyMesh(held);
    }

    static void DestroyMesh(Mesh m)
    {
        if (m == null) return;
        if (Application.isPlaying) Destroy(m);
        else DestroyImmediate(m);
    }

    // Main thread, pumped by MCChunkManager. Returns true once no bake and no
    // collider readback is outstanding (i.e. this chunk can be dropped from
    // the pump list).
    public bool FinishColliderBake()
    {
        if (_bakeTask != null)
        {
            if (!_bakeTask.IsCompleted) return false;

            if (_bakeTask.IsFaulted) Debug.LogException(_bakeTask.Exception);
            _bakeTask = null;

            // _pendingColliderMesh is nulled by DisableCollider/ReleaseChunk when
            // the result stopped being wanted mid-bake.
            if (_collider != null && _pendingColliderMesh != null && generateCollider)
            {
                _collider.sharedMesh = null; // force the lookup; the cook is cached now, so this pair is cheap
                _collider.sharedMesh = _pendingColliderMesh;
                _collider.enabled = true;
                ColliderChanged?.Invoke(this);
            }
            _pendingColliderMesh = null;
        }
        ReleaseHeldRenderMesh();
        // A readback in flight (or failed, awaiting the manager's rebuild)
        // keeps the chunk pending: its collider is older than its mesh.
        return !_readbackPending && !_readbackFailedWaiting;
    }

    // The bake's result is no longer wanted (chunk released to the pool /
    // collider turned off). The Task itself is left to run out on its own --
    // it only touches PhysX's cache, and OnDestroy still waits on it before
    // freeing the mesh underneath it. A collider readback in flight is
    // dropped when it lands.
    public void CancelPendingColliderBake()
    {
        _pendingColliderMesh = null;
        InvalidateColliderReadback();
    }

    void DisableCollider()
    {
        _pendingColliderMesh = null; // don't let an in-flight bake re-enable it
        InvalidateColliderReadback(); // nor a collider readback
        if (_collider == null) _collider = GetComponent<MeshCollider>();
        if (_collider != null)
        {
            bool was = _collider.enabled; // only a real enabled->disabled transition is a change
            _collider.sharedMesh = null;
            _collider.enabled = false;
            ReleaseHeldRenderMesh();
            if (was) ColliderChanged?.Invoke(this);
        }
    }

    // Procedural Mesh objects (_mesh/_colliderMesh) aren't owned by the scene
    // graph and aren't freed automatically when this GameObject is destroyed
    // -- without this they leak for the life of the pooled/destroyed chunk.
    // Hit by every ReleaseChunk/ClearAllChunks/CleanupStaleChildren path.
    void OnDestroy()
    {
        // A collider readback still in flight lands as stale and only
        // disposes its buffer handles (an arena one also frees its pinned range).
        InvalidateColliderReadback();
        if (_arena != null) ReleasePulled(); // a disposed arena ignores the frees

        // A background Physics.BakeMesh is reading the mesh we are about to
        // free. It captured only an instance ID, so it cannot be cancelled --
        // block until it is done rather than pull the mesh out from under it.
        // Rare (chunks are normally pooled, not destroyed) and short.
        if (_bakeTask != null)
        {
            try { _bakeTask.Wait(); } catch { /* faults are reported in FinishColliderBake */ }
            _bakeTask = null;
            _pendingColliderMesh = null;
        }

        if (Application.isPlaying)
        {
            if (_mesh != null) Destroy(_mesh);
            if (_staged != null) Destroy(_staged);
            if (_colliderMesh != null) Destroy(_colliderMesh);
            if (_heldByCollider != null) Destroy(_heldByCollider);
        }
        else
        {
            if (_mesh != null) DestroyImmediate(_mesh);
            if (_staged != null) DestroyImmediate(_staged);
            if (_colliderMesh != null) DestroyImmediate(_colliderMesh);
            if (_heldByCollider != null) DestroyImmediate(_heldByCollider);
        }
        _heldByCollider = null;
    }

    void OnDrawGizmosSelected()
    {
        if (!gizmoBounds) return;
        Gizmos.color = new Color(1, 0.6f, 0, 0.25f);
        var size = Vector3.Scale((Vector3)cells, new Vector3(cellSize, cellSize, cellSize));
        Gizmos.DrawWireCube(transform.position + size * 0.5f, size);
    }
}

// A chunk's drawn geometry as raw buffers (MarchingChunk.TryGetDrawnGeometry).
// Indices of the arena variant are absolute vertex indices.
public readonly struct DrawnGeometry
{
    public readonly GraphicsBuffer vertices, indices;
    public readonly uint firstIndex, indexCount;
    public readonly Bounds localBounds;
    public readonly bool callerDisposes;

    public DrawnGeometry(GraphicsBuffer vertices, GraphicsBuffer indices, uint firstIndex, uint indexCount, Bounds localBounds, bool callerDisposes)
    {
        this.vertices = vertices; this.indices = indices; this.firstIndex = firstIndex;
        this.indexCount = indexCount; this.localBounds = localBounds; this.callerDisposes = callerDisposes;
    }
}
