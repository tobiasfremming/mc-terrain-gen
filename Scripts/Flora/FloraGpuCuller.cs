using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

// GPU-driven flora, step 2: one compute pass per frame over the FloraGpuPool
// that tests every live instance (camera frustum, species cull distance), picks
// its LOD (mesh 0..2 or impostor, by distance from the scatter's VIEWER -- the
// same eye the CPU path and the rock fade use, not the camera), and compacts
// the survivors into per-(species, variant, LOD) ranges of pool indices with
// indirect args per (bucket, submesh). Hi-Z occlusion comes later (Task 5).
//
// Layout, rebuilt when the species table or a species' prototype set changes:
//   bucket = BucketBase[species] + (variant % variantCount) * 4 + lod
//   entry  = bucket * 2 + submesh       (submesh 0 bark / impostor card, 1 leaves)
// Args[entry] is IndirectDrawIndexedArgs { indexCount, instanceCount,
// startIndex, baseVertex, startInstance = 0 }. A draw of entry e reads its
// instances as Visible[BucketOffsets[e / 2] + instanceID]. Empty buckets and
// missing submeshes get instanceCount 0 every frame (never a stale count).
//
// Rocks are ordinary species here (clusters and satellites included). Their
// dithered fade ends at sp.cullDistance (_RockFadeEnd), which is also the cull.
//
// Kernels: Resources/Flora/FloraCull.compute (Resources.Load, like the pool's
// copy kernel). D3D11: the args are written to a Structured mirror and copied
// into the IndirectArguments buffer with Graphics.CopyBuffer.
//
// No allocation per Cull() after the layout is built. Visible lists are rebuilt
// every Cull and never kept across frames (the pool's slot-reuse precondition).
public sealed class FloraGpuCuller : System.IDisposable
{
    public const string ShaderResource = "Flora/FloraCull";
    public const int LodSlots = 4;          // mesh LOD 0..2 + impostor (PlantScatter.kLodSlots)
    public const int ImpostorLod = 3;
    public const int SubmeshesPerBucket = 2;
    public const int ArgsPerEntry = 5;

    // Must match FloraCull.compute SpeciesCull (stride 32).
    [StructLayout(LayoutKind.Sequential)]
    struct SpeciesCull
    {
        public Vector4 dist;          // cull^2, impostor^2, lod1^2, lod2^2
        public uint bucketBase, variantCount, flags, pad;
    }
    const int kSpeciesStride = 32;

    static readonly int kInstances = Shader.PropertyToID("_Instances"), kSlotCounts = Shader.PropertyToID("_SlotCounts"),
        kSpecies = Shader.PropertyToID("_Species"), kDrawStatic = Shader.PropertyToID("_DrawStatic"),
        kBucketCounts = Shader.PropertyToID("_BucketCounts"), kBucketFill = Shader.PropertyToID("_BucketFill"),
        kBucketOffsets = Shader.PropertyToID("_BucketOffsets"), kVisible = Shader.PropertyToID("_Visible"),
        kArgsMirror = Shader.PropertyToID("_ArgsMirror"), kHighWater = Shader.PropertyToID("_HighWater"),
        kRowSize = Shader.PropertyToID("_RowSize"), kSpeciesCount = Shader.PropertyToID("_SpeciesCount"),
        kBucketCount = Shader.PropertyToID("_BucketCount"), kEntryCount = Shader.PropertyToID("_EntryCount"),
        kVisibleCapacity = Shader.PropertyToID("_VisibleCapacity"), kEye = Shader.PropertyToID("_Eye"),
        kFrustumPlanes = Shader.PropertyToID("_FrustumPlanes"), kPlaneCount = Shader.PropertyToID("_PlaneCount"),
        kBucketReach = Shader.PropertyToID("_BucketReach"), kReachMargin = Shader.PropertyToID("_ReachMargin");

    // Resources.Load returns ONE shared asset, so every culler (several
    // PlantScatters, a test) shares its bindings. Safe only because each
    // Set*/Dispatch sequence is immediate and complete before the next; a
    // CommandBuffer or async-compute port must give each culler its own
    // instance (Object.Instantiate) or set everything inside the buffer.
    readonly ComputeShader _cs;
    readonly int _kClear = -1, _kCount = -1, _kScan = -1, _kCompact = -1, _kArgs = -1;

    // Layout (species table snapshot).
    PlantSpecies[] _species = new PlantSpecies[0];
    PlantPrototypeSet[] _layoutSet = new PlantPrototypeSet[0];
    PlantVariant[][] _layoutVariants = new PlantVariant[0][];
    Mesh[] _bucketMesh = new Mesh[0];          // per bucket: the mesh its draw statics were read from
    uint[] _entryIndexCount = new uint[0];     // per entry: indexCount, 0 = nothing to draw
    int[] _bucketBase = new int[0], _variantCount = new int[0];
    int _bucketCount, _entryCount;
    bool _layoutValid;

    SpeciesCull[] _speciesData = new SpeciesCull[0];
    public const int MaxPlanes = 12;   // FloraCull.compute MAX_PLANES
    readonly Plane[] _planes = new Plane[6];
    readonly Vector4[] _planeVec = new Vector4[MaxPlanes];

    GraphicsBuffer _speciesBuf, _drawStatic, _bucketCounts, _bucketFill, _bucketOffsets, _visible, _argsMirror, _args, _bucketReach;
    int _visibleCapacity;

    // ---- reach readback -------------------------------------------------------
    // CSCount also marks, per bucket, whether any live instance can land in it
    // while the eye stays within ReachMargin of this cull's eye (frustum ignored).
    // That is read back asynchronously (no stall, a few frames late) so the draw
    // can skip buckets nothing can fill. It stays a valid superset for the current
    // frame while: the same layout and species thresholds, the eye within
    // ReachMargin of the readback's eye, and no plot uploaded since (PlantScatter
    // tracks that per species with Serial). Otherwise the caller draws as if
    // everything were reachable.
    public float ReachMargin = 3f;
    public bool ReadbackReach = true;          // off for a secondary culler that borrows another's reach
    int _layoutVersion, _paramsVersion, _serial;
    bool _reqPending, _reachValid;
    int _reqLayout, _reqParams, _reqSerial, _reqBuckets;
    Vector3 _reqEye;
    float _reqMargin;
    uint[] _reach = new uint[0];
    int _reachLayout, _reachParams, _reachSerial;
    Vector3 _reachEye;
    float _reachMargin;
    readonly System.Action<AsyncGPUReadbackRequest> _onReach;
    Vector4[] _prevDist = new Vector4[0];
    uint[] _prevFlags = new uint[0];

    public FloraGpuCuller()
    {
        _onReach = OnReachReadback;
        _cs = Resources.Load<ComputeShader>(ShaderResource);
        if (_cs == null || !_cs.HasKernel("CSCount")) return;
        _kClear = _cs.FindKernel("CSClear");
        _kCount = _cs.FindKernel("CSCount");
        _kScan = _cs.FindKernel("CSScan");
        _kCompact = _cs.FindKernel("CSCompact");
        _kArgs = _cs.FindKernel("CSArgs");
    }

    public bool IsSupported => _kCount >= 0 && SystemInfo.supportsComputeShaders;
    public int SpeciesCount => _species.Length;
    public int BucketCount => _bucketCount;
    public int EntryCount => _entryCount;
    public int VisibleCapacity => _visibleCapacity;

    // Pool indices of the survivors, grouped by bucket.
    public GraphicsBuffer Visible => _visible;
    public GraphicsBuffer BucketCounts => _bucketCounts;
    public GraphicsBuffer BucketOffsets => _bucketOffsets;
    // EntryCount x IndirectDrawIndexedArgs, for Graphics.RenderMeshIndirect.
    public GraphicsBuffer Args => _args;
    // Bind these per draw, never cache them on a material: Visible is
    // reallocated when the pool grows, Args/BucketOffsets/BucketCounts on a
    // layout rebuild, and the pool's Instances buffer on its Grow.

    // Index count of draw entry e (bucket * 2 + submesh); 0 means the entry has
    // no mesh or submesh and never needs a draw call.
    public uint EntryIndexCount(int entry) => entry >= 0 && entry < _entryIndexCount.Length ? _entryIndexCount[entry] : 0u;
    public bool EntryHasMesh(int entry) => EntryIndexCount(entry) != 0u;

    // The species table the pool's species indices refer to (PlantScatter's
    // _table order). Call when the table changes; the layout is rebuilt lazily.
    public void SetSpecies(IReadOnlyList<PlantSpecies> species)
    {
        int n = species != null ? species.Count : 0;
        if (_species.Length != n) _species = new PlantSpecies[n];
        for (int i = 0; i < n; i++) _species[i] = species[i];
        _layoutValid = false;
    }

    // Species to cull at all (null = every species). An excluded species gets a
    // negative cull distance, so none of its instances survive -- e.g. the water
    // reflection's list leaves out pebbles, stones and small plants. The array is
    // read every Cull (no copy); same indexing as SetSpecies.
    public void SetSpeciesFilter(bool[] include) => _include = include;
    bool[] _include;

    // Increments per Cull; a plot uploaded before Cull number Serial + 1 is in that cull's reach.
    public int Serial => _serial;
    // The cull the last completed reach readback came from (0: none yet).
    public int ReachSerial => _reachValid ? _reachSerial : 0;

    // True when the last reach readback still bounds this frame (see above).
    public bool ReachUsable(Vector3 eyeNow)
    {
        if (!_reachValid || _reachLayout != _layoutVersion || _reachParams != _paramsVersion || !_layoutValid) return false;
        float m = _reachMargin * 0.9f;   // a little slack under the margin the GPU used
        return (eyeNow - _reachEye).sqrMagnitude < m * m;
    }

    // Only meaningful while ReachUsable: false means no live instance could land in the bucket.
    public bool BucketReachable(int bucket) => bucket >= 0 && bucket < _reach.Length && _reach[bucket] != 0u;

    void OnReachReadback(AsyncGPUReadbackRequest r)
    {
        _reqPending = false;
        if (r.hasError || _bucketReach == null || _reqLayout != _layoutVersion) return;
        NativeArray<uint> data = r.GetData<uint>();
        int n = Mathf.Min(_reqBuckets, data.Length);
        if (_reach.Length < n) _reach = new uint[Mathf.NextPowerOfTwo(n)];   // grows with the layout only
        NativeArray<uint>.Copy(data, 0, _reach, 0, n);
        for (int i = n; i < _reach.Length; i++) _reach[i] = 0u;
        _reachLayout = _reqLayout;
        _reachParams = _reqParams;
        _reachSerial = _reqSerial;
        _reachEye = _reqEye;
        _reachMargin = _reqMargin;
        _reachValid = true;
    }

    // Forces the draw statics (index counts) to be re-read, e.g. after a rebake
    // that kept the same variants array.
    public void InvalidateLayout() => _layoutValid = false;

    // -1 when (species, variant, lod) has no bucket (no set, no variants).
    public int BucketIndex(int species, int variant, int lod)
    {
        if (species < 0 || species >= _variantCount.Length || lod < 0 || lod >= LodSlots) return -1;
        int vc = _variantCount[species];
        if (vc == 0) return -1;
        return _bucketBase[species] + (int)((uint)variant % (uint)vc) * LodSlots + lod;
    }

    public bool TryGetBucket(int bucket, out int species, out int variant, out int lod)
    {
        species = variant = lod = -1;
        if (bucket < 0 || bucket >= _bucketCount) return false;
        for (int s = 0; s < _bucketBase.Length; s++)
        {
            int span = _variantCount[s] * LodSlots;
            if (span == 0 || bucket < _bucketBase[s] || bucket >= _bucketBase[s] + span) continue;
            int local = bucket - _bucketBase[s];
            species = s; variant = local / LodSlots; lod = local % LodSlots;
            return true;
        }
        return false;
    }

    // Frustum from the rendering camera, distances from `eye` (the scatter's viewer).
    public bool Cull(FloraGpuPool pool, Camera camera, Vector3 eye)
    {
        if (camera == null) return false;
        GeometryUtility.CalculateFrustumPlanes(camera, _planes);
        return Cull(pool, _planes, eye);
    }

    public bool Cull(FloraGpuPool pool, Plane[] frustum, Vector3 eye) => Cull(pool, frustum, frustum != null && frustum.Length >= 6 ? 6 : 0, eye);

    // Any convex volume of up to MaxPlanes inward-facing planes (the shadow-caster
    // volume, FloraShadowVolume). An instance survives when its sphere is not
    // entirely behind any plane.
    public bool Cull(FloraGpuPool pool, Plane[] planes, int planeCount, Vector3 eye)
    {
        if (!IsSupported || pool == null || pool.Instances == null || planes == null || planeCount < 1 || planeCount > MaxPlanes || planes.Length < planeCount) return false;
        if (!_layoutValid || LayoutChanged()) BuildLayout();
        EnsureVisible(pool.SlotCapacity * FloraGpuPool.SlotSize);
        UploadSpecies();
        _serial++;
        float margin = Mathf.Max(0.05f, ReachMargin);

        for (int i = 0; i < MaxPlanes; i++)
        {
            if (i >= planeCount) { _planeVec[i] = new Vector4(0f, 0f, 0f, 1f); continue; }
            Vector3 n = planes[i].normal;
            _planeVec[i] = new Vector4(n.x, n.y, n.z, planes[i].distance);
        }

        int threads = pool.HighWater * FloraGpuPool.SlotSize;
        const int kGroup = 64, kMaxGroupsX = 65535;
        int groups = (threads + kGroup - 1) / kGroup;
        int gx = Mathf.Clamp(groups, 1, kMaxGroupsX);
        int gy = (groups + gx - 1) / gx;

        _cs.SetInt(kHighWater, pool.HighWater);
        _cs.SetInt(kRowSize, gx * kGroup);
        _cs.SetInt(kSpeciesCount, _species.Length);
        _cs.SetInt(kBucketCount, _bucketCount);
        _cs.SetInt(kEntryCount, _entryCount);
        _cs.SetInt(kVisibleCapacity, _visibleCapacity);
        _cs.SetVector(kEye, eye);
        _cs.SetVectorArray(kFrustumPlanes, _planeVec);
        _cs.SetInt(kPlaneCount, planeCount);
        _cs.SetFloat(kReachMargin, margin);

        _cs.SetBuffer(_kClear, kBucketCounts, _bucketCounts);
        _cs.SetBuffer(_kClear, kBucketFill, _bucketFill);
        _cs.SetBuffer(_kClear, kBucketReach, _bucketReach);
        _cs.Dispatch(_kClear, Mathf.Max(1, (_bucketCount + kGroup - 1) / kGroup), 1, 1);

        if (groups > 0)
        {
            BindClassify(_kCount, pool);
            _cs.SetBuffer(_kCount, kBucketCounts, _bucketCounts);
            _cs.SetBuffer(_kCount, kBucketReach, _bucketReach);
            _cs.Dispatch(_kCount, gx, gy, 1);
        }

        _cs.SetBuffer(_kScan, kBucketCounts, _bucketCounts);
        _cs.SetBuffer(_kScan, kBucketOffsets, _bucketOffsets);
        _cs.Dispatch(_kScan, 1, 1, 1);

        if (groups > 0)
        {
            BindClassify(_kCompact, pool);
            _cs.SetBuffer(_kCompact, kBucketFill, _bucketFill);
            _cs.SetBuffer(_kCompact, kBucketOffsets, _bucketOffsets);
            _cs.SetBuffer(_kCompact, kVisible, _visible);
            _cs.Dispatch(_kCompact, gx, gy, 1);
        }

        _cs.SetBuffer(_kArgs, kDrawStatic, _drawStatic);
        _cs.SetBuffer(_kArgs, kBucketCounts, _bucketCounts);
        _cs.SetBuffer(_kArgs, kBucketOffsets, _bucketOffsets);
        _cs.SetBuffer(_kArgs, kArgsMirror, _argsMirror);
        _cs.Dispatch(_kArgs, Mathf.Max(1, (_entryCount + kGroup - 1) / kGroup), 1, 1);
        Graphics.CopyBuffer(_argsMirror, _args);

        if (ReadbackReach && !_reqPending && SystemInfo.supportsAsyncGPUReadback)
        {
            _reqPending = true;
            _reqLayout = _layoutVersion; _reqParams = _paramsVersion; _reqSerial = _serial;
            _reqBuckets = _bucketCount; _reqEye = eye; _reqMargin = margin;
            AsyncGPUReadback.Request(_bucketReach, _onReach);
        }
        return true;
    }

    void BindClassify(int kernel, FloraGpuPool pool)
    {
        _cs.SetBuffer(kernel, kInstances, pool.Instances);
        _cs.SetBuffer(kernel, kSlotCounts, pool.SlotCounts);   // flushes the pool's pending count writes
        _cs.SetBuffer(kernel, kSpecies, _speciesBuf);
    }

    public void Dispose()
    {
        Release(ref _speciesBuf); Release(ref _drawStatic); Release(ref _bucketCounts); Release(ref _bucketFill);
        Release(ref _bucketOffsets); Release(ref _visible); Release(ref _argsMirror); Release(ref _args);
        Release(ref _bucketReach);
        _reachValid = false;
        _layoutVersion++;   // a readback still in flight is dropped
        _visibleCapacity = 0;
        _layoutValid = false;
    }

    static void Release(ref GraphicsBuffer b) { b?.Release(); b = null; }

    // ---- layout ---------------------------------------------------------------

    static PlantPrototypeSet SetOf(PlantSpecies sp) => sp != null ? sp.prototypes : null;

    // Cheap per-frame check: a new set or a rebake (new variants array) moves buckets.
    // Also compares every bucket's mesh reference: the impostor bake writes
    // variants[v].impostor into the SAME array, and a LOD mesh can be swapped in
    // place. Plain reference compares, a few hundred per frame. (A mesh edited
    // in place under the same reference still needs InvalidateLayout.)
    bool LayoutChanged()
    {
        for (int i = 0; i < _species.Length; i++)
        {
            PlantPrototypeSet set = SetOf(_species[i]);
            if (!ReferenceEquals(set, _layoutSet[i])) return true;
            PlantVariant[] v = set != null ? set.variants : null;
            if (!ReferenceEquals(v, _layoutVariants[i])) return true;
            if ((v != null ? v.Length : 0) != _variantCount[i]) return true;
            for (int vi = 0; vi < _variantCount[i]; vi++)
            {
                PlantVariant pv = v[vi];
                int bucket = _bucketBase[i] + vi * LodSlots;
                for (int lod = 0; lod < LodSlots; lod++)
                    if (!ReferenceEquals(BucketMesh(pv, lod), _bucketMesh[bucket + lod])) return true;
            }
        }
        return false;
    }

    // The mesh a bucket draws, as PlantScatter.Draw picks it (null: draws nothing).
    static Mesh BucketMesh(PlantVariant pv, int lod) => pv == null ? null : lod == ImpostorLod ? pv.impostor : pv.Lod(lod);

    void BuildLayout()
    {
        int n = _species.Length;
        if (_bucketBase.Length != n)
        {
            _bucketBase = new int[n]; _variantCount = new int[n];
            _layoutSet = new PlantPrototypeSet[n]; _layoutVariants = new PlantVariant[n][];
            _speciesData = new SpeciesCull[n];
        }
        int buckets = 0;
        for (int i = 0; i < n; i++)
        {
            PlantPrototypeSet set = SetOf(_species[i]);
            PlantVariant[] v = set != null ? set.variants : null;
            _layoutSet[i] = set;
            _layoutVariants[i] = v;
            // Unity-null sets count as none (the CPU path draws nothing for them either).
            _variantCount[i] = set != null && v != null ? v.Length : 0;
            _bucketBase[i] = buckets;
            buckets += _variantCount[i] * LodSlots;
        }
        _bucketCount = buckets;
        _entryCount = buckets * SubmeshesPerBucket;

        // Per entry: indexCount, startIndex, baseVertex -- what the CPU path draws.
        var statics = new uint[Mathf.Max(1, _entryCount) * 4];
        _bucketMesh = new Mesh[_bucketCount];
        _entryIndexCount = new uint[_entryCount];
        for (int s = 0; s < n; s++)
        {
            PlantPrototypeSet set = _layoutSet[s];
            for (int v = 0; v < _variantCount[s]; v++)
            {
                PlantVariant pv = set.Variant(v);
                for (int lod = 0; lod < LodSlots; lod++)
                {
                    int bucket = _bucketBase[s] + v * LodSlots + lod;
                    Mesh mesh = BucketMesh(pv, lod);
                    _bucketMesh[bucket] = mesh;
                    if (mesh == null) continue;
                    int subs = lod == ImpostorLod ? 1 : Mathf.Min(SubmeshesPerBucket, mesh.subMeshCount);
                    for (int sub = 0; sub < subs; sub++)
                    {
                        int e = (bucket * SubmeshesPerBucket + sub) * 4;
                        statics[e + 0] = mesh.GetIndexCount(sub);
                        statics[e + 1] = mesh.GetIndexStart(sub);
                        statics[e + 2] = unchecked((uint)(int)mesh.GetBaseVertex(sub));
                        _entryIndexCount[bucket * SubmeshesPerBucket + sub] = statics[e + 0];
                    }
                }
            }
        }

        int bucketLen = Mathf.Max(1, _bucketCount), entryLen = Mathf.Max(1, _entryCount);
        Resize(ref _bucketCounts, bucketLen, 4, GraphicsBuffer.Target.Structured);
        Resize(ref _bucketFill, bucketLen, 4, GraphicsBuffer.Target.Structured);
        Resize(ref _bucketOffsets, bucketLen, 4, GraphicsBuffer.Target.Structured);
        Resize(ref _bucketReach, bucketLen, 4, GraphicsBuffer.Target.Structured);
        Resize(ref _drawStatic, entryLen, 16, GraphicsBuffer.Target.Structured);
        Resize(ref _argsMirror, entryLen * ArgsPerEntry, 4, GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.CopySource);
        Resize(ref _args, entryLen * ArgsPerEntry, 4, GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.CopyDestination);
        Resize(ref _speciesBuf, Mathf.Max(1, n), kSpeciesStride, GraphicsBuffer.Target.Structured);
        _drawStatic.SetData(statics);
        // A fresh buffer holds garbage until the first CSArgs; start the args at zero.
        var zeros = new uint[entryLen * ArgsPerEntry];
        _args.SetData(zeros);
        _argsMirror.SetData(zeros);   // with no entries CSArgs writes nothing; copy zeros, not garbage
        _layoutValid = true;
        _layoutVersion++;
    }

    // The draw distances are live-tunable (not in the placement hash), so they
    // are re-read every Cull, like PlantScatter.PrepareSpecies.
    void UploadSpecies()
    {
        int n = _species.Length;
        for (int i = 0; i < n; i++)
        {
            PlantScatter.SpeciesThresholds(_species[i], out _, out float cull2, out float imp2, out float l1, out float l2, out bool useLod, out bool hasImpostor);
            _speciesData[i] = new SpeciesCull
            {
                dist = new Vector4(_include != null && (i >= _include.Length || !_include[i]) ? -1f : cull2, imp2, l1, l2),
                bucketBase = (uint)_bucketBase[i],
                variantCount = (uint)_variantCount[i],
                flags = (useLod ? 1u : 0u) | (hasImpostor ? 2u : 0u),
            };
        }
        if (n > 0) _speciesBuf.SetData(_speciesData, 0, 0, n);

        // Thresholds are live-tunable: a change invalidates the reach readback.
        if (_prevDist.Length != n) { _prevDist = new Vector4[n]; _prevFlags = new uint[n]; _paramsVersion++; }
        for (int i = 0; i < n; i++)
        {
            if (_prevDist[i] == _speciesData[i].dist && _prevFlags[i] == _speciesData[i].flags) continue;
            _prevDist[i] = _speciesData[i].dist;
            _prevFlags[i] = _speciesData[i].flags;
            _paramsVersion++;
        }
    }

    // Visible capacity = every pool element, so the compaction never overflows.
    void EnsureVisible(int poolElements)
    {
        int need = Mathf.Max(1, poolElements);
        if (_visible != null && _visibleCapacity == need) return;
        Release(ref _visible);
        _visible = new GraphicsBuffer(GraphicsBuffer.Target.Structured, need, 4);
        _visibleCapacity = need;
    }

    static void Resize(ref GraphicsBuffer b, int count, int stride, GraphicsBuffer.Target target)
    {
        if (b != null && b.count == count && b.stride == stride) return;
        Release(ref b);
        b = new GraphicsBuffer(target, count, stride);
    }
}
