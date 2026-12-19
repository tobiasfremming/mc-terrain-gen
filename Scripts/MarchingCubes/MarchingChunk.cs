using System.Collections.Generic;
using System.Threading.Tasks;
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

    void OnEnable() { Active.Add(this); }

    void OnDisable()
    {
        Active.Remove(this);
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

    // Rendering visibility only — colliders stay active. Used by the manager's
    // staged LOD swap: freshly generated replacement chunks stay hidden until
    // the chunk they replace can be removed in the same frame.
    public void SetVisible(bool visible)
    {
        if (_renderer == null) _renderer = GetComponent<MeshRenderer>();
        if (_renderer != null) _renderer.enabled = visible;
    }

    public bool IsVisible
    {
        get
        {
            if (_renderer == null) _renderer = GetComponent<MeshRenderer>();
            return _renderer != null && _renderer.enabled;
        }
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
        EnsureMesh();
        (_mesh, _staged) = (_staged, _mesh);
        GetComponent<MeshFilter>().sharedMesh = _mesh;
        _staged.Clear(); // the old geometry: free its buffers until the next stage
        _hasStaged = false;
        StyleMask = _stagedStyleMask; // the mask travels with its mesh
        StyleMaskVersion = _stagedStyleMaskVersion;
        _stagedStyleMask = 0u;
        _stagedStyleMaskVersion = -1;
        MeshVersion++;
        if (!generateCollider) DisableCollider();
        return true;
    }

    public void DropStaged()
    {
        if (!_hasStaged) return;
        _hasStaged = false;
        _stagedStyleMask = 0u;
        _stagedStyleMaskVersion = -1;
        if (_staged != null) _staged.Clear();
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

        // No collider: fill the spare mesh and swap, so a failed upload leaves
        // the drawn mesh as it was instead of clearing it (a hole until the
        // retry lands). It also supersedes anything staged.
        if (!generateCollider) return StageBuild(job) && CommitStaged();

        // Collider chunks fill in place: a MeshCollider may share the render
        // mesh, and a visual-only edit keeps it bound to that object.
        EnsureMesh();
        DropStaged();
        bool filled = FillRenderMesh(_mesh, job);
        MeshVersion++; // changed either way: a failed fill leaves it empty
        if (!filled) return false; // keep the cooked collider; the rebuild re-cooks it
        StyleMask = job.styleMask;
        StyleMaskVersion = job.styleParamsVersion;
        return ApplyCollider(job);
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
        if (!job.refreshCollider) return true; // visual-only edit: keep the cooked collider

        if (_collider == null)
        {
            _collider = GetComponent<MeshCollider>();
            if (_collider == null) _collider = gameObject.AddComponent<MeshCollider>();
        }

        Mesh colliderMesh;
        if (job.colliderSharesRenderMesh)
        {
            colliderMesh = job.indexCount > 0 ? _mesh : null;
        }
        else
        {
            if (_colliderMesh == null)
            {
                _colliderMesh = new Mesh
                {
                    indexFormat = UnityEngine.Rendering.IndexFormat.UInt32,
                    name = "MC_Collider",
                    hideFlags = HideFlags.DontSaveInEditor, // derived data; see EnsureMesh
                };
                _colliderMesh.MarkDynamic();
            }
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

        if (colliderMesh == null)
        {
            _collider.sharedMesh = null;
            _collider.enabled = false;
            _pendingColliderMesh = null;
            ColliderChanged?.Invoke(this);
            return true;
        }

        if (!job.deferColliderBake)
        {
            _collider.sharedMesh = null; // force PhysX re-cook after mesh change
            _collider.sharedMesh = colliderMesh;
            _collider.enabled = true;
            _pendingColliderMesh = null;
            ColliderChanged?.Invoke(this);
            return true;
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
        return true;
    }

    // Main thread, pumped by MCChunkManager. Returns true once no bake is
    // outstanding (i.e. this chunk can be dropped from the pump list).
    public bool FinishColliderBake()
    {
        if (_bakeTask == null) return true;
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
        return true;
    }

    // The bake's result is no longer wanted (chunk released to the pool /
    // collider turned off). The Task itself is left to run out on its own --
    // it only touches PhysX's cache, and OnDestroy still waits on it before
    // freeing the mesh underneath it.
    public void CancelPendingColliderBake() => _pendingColliderMesh = null;

    void DisableCollider()
    {
        _pendingColliderMesh = null; // don't let an in-flight bake re-enable it
        if (_collider == null) _collider = GetComponent<MeshCollider>();
        if (_collider != null)
        {
            bool was = _collider.enabled; // only a real enabled->disabled transition is a change
            _collider.sharedMesh = null;
            _collider.enabled = false;
            if (was) ColliderChanged?.Invoke(this);
        }
    }

    // Procedural Mesh objects (_mesh/_colliderMesh) aren't owned by the scene
    // graph and aren't freed automatically when this GameObject is destroyed
    // -- without this they leak for the life of the pooled/destroyed chunk.
    // Hit by every ReleaseChunk/ClearAllChunks/CleanupStaleChildren path.
    void OnDestroy()
    {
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
        }
        else
        {
            if (_mesh != null) DestroyImmediate(_mesh);
            if (_staged != null) DestroyImmediate(_staged);
            if (_colliderMesh != null) DestroyImmediate(_colliderMesh);
        }
    }

    void OnDrawGizmosSelected()
    {
        if (!gizmoBounds) return;
        Gizmos.color = new Color(1, 0.6f, 0, 0.25f);
        var size = Vector3.Scale((Vector3)cells, new Vector3(cellSize, cellSize, cellSize));
        Gizmos.DrawWireCube(transform.position + size * 0.5f, size);
    }
}
