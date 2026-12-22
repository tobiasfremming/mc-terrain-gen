using System.Collections.Generic;
using UnityEngine;

// GPU-driven flora, step 1: every built plot is mirrored into a FloraGpuPool
// (uploaded when its worker result is drained, freed when the plot is evicted,
// dropped wholesale by ClearCache). Rocks are ordinary species here, so rock
// clusters and satellites go in with everything else. Drawing does not read
// the pool yet -- Draw() is unchanged; the GPU cull and indirect draws build on
// it. The hooks in PlantScatter.cs are one line each: EnsureGpuPool (Update),
// GpuUpload (DrainResults), GpuFree (EvictFarPlots), GpuReset (ClearCache),
// DisposeGpuPool (OnDisable/OnDestroy, and when plants are switched off).
//
// A plot whose prototypes are not measurable yet (set not baked, no mesh) is
// NOT uploaded with a guessed radius: it stays non-resident and is retried a
// few per frame until it measures.
public partial class PlantScatter
{
    [Tooltip("Mirror built plots into a GPU instance pool for the GPU-driven cull and draw. Off, or on a device without compute shaders, nothing is allocated and the CPU instanced path is all there is.")]
    public bool gpuInstancePool = true;

    FloraGpuPool _gpuPool;
    bool _gpuPoolFailed, _gpuMismatchWarned, _gpuRefusedRetry;
    FloraGpuPool.FloraInstance[] _gpuScratch = new FloraGpuPool.FloraInstance[0];
    readonly FloraLocalRadii _gpuRadii = new FloraLocalRadii();
    // Plots not measurable yet, retried a few per frame, oldest first.
    readonly FloraRetryQueue _gpuRetry = new FloraRetryQueue();
    // Plots the pool refused when full; re-queued once an eviction frees slots.
    readonly HashSet<long> _gpuRefused = new HashSet<long>();
    const int kGpuRetriesPerFrame = 8;
    readonly long[] _gpuRetryTake = new long[kGpuRetriesPerFrame];

    internal FloraGpuPool GpuPool => _gpuPool;
    public int GpuPoolInstances => _gpuPool != null ? _gpuPool.LiveInstances : 0;
    public long GpuPoolBytes => _gpuPool != null ? _gpuPool.PoolBytes : 0;
    public int GpuPoolOverflows => _gpuPool != null ? _gpuPool.Overflows : 0;
    public int GpuPoolPendingRetries => _gpuRetry.Count;
    public int GpuPoolRefused => _gpuRefused.Count;

    // False: the GPU pool has nothing for this plot (pool off or full, or the
    // plot not measurable yet) and the CPU path must draw it.
    public bool IsGpuResident(long plotKey) => _gpuPool != null && _gpuPool.IsResident(plotKey);

    void EnsureGpuPool(PlantWorld world)
    {
        if (!gpuInstancePool || !SystemInfo.supportsComputeShaders || _gpuPoolFailed) { DisposeGpuPool(); return; }
        if (_gpuPool == null)
        {
            try { _gpuPool = new FloraGpuPool(FloraGpuPool.InitialSlotsFor(Mathf.Max(world.maxCachedPlots, _plots.Count))); }
            catch (System.Exception e)
            {
                _gpuPoolFailed = true;
                Debug.LogWarning("[PlantScatter] GPU instance pool could not be allocated; the CPU instanced path stays on. " + e.Message);
                return;
            }
            _gpuPool.Reset(_generation);
            _gpuRadii.Reset(_table.Length, kMaxVariants);
            ClearGpuQueues();
            // Plots built while the pool was off (or before a re-enable) are
            // uploaded now, so the pool mirrors _plots. Scratch sized once.
            int maxItems = 1024;
            foreach (var kv in _plots) maxItems = Mathf.Max(maxItems, kv.Value.items.Length);
            _gpuScratch = new FloraGpuPool.FloraInstance[maxItems];
            UploadNonResident();
            return;
        }

        // A grow without the copy shader dropped everything: mirror again.
        if (_gpuPool.ContentsLost) UploadNonResident();

        // Last frame's uploads and evictions: one count write (binding SlotCounts also flushes).
        _gpuPool.Commit();

        // Evictions freed slots: give the plots refused when full another go.
        if (_gpuRefusedRetry)
        {
            _gpuRefusedRetry = false;
            foreach (long key in _gpuRefused) _gpuRetry.Enqueue(key);
            _gpuRefused.Clear();
        }

        // Up to 8 from the front; a failure re-queues behind the untried ones,
        // so one never-ready plot cannot starve the rest.
        int n = _gpuRetry.TakeFront(_gpuRetryTake, kGpuRetriesPerFrame);
        for (int i = 0; i < n; i++)
        {
            long key = _gpuRetryTake[i];
            if (_plots.TryGetValue(key, out Plot plot) && !_gpuPool.IsResident(key)) GpuUpload(key, _generation, plot);
        }
    }

    void UploadNonResident()
    {
        _gpuPool.AcknowledgeContentsLost();
        foreach (var kv in _plots)
            if (!_gpuPool.IsResident(kv.Key)) GpuUpload(kv.Key, _generation, kv.Value);
    }

    void ClearGpuQueues()
    {
        _gpuRetry.Clear();
        _gpuRefused.Clear();
        _gpuRefusedRetry = false;
    }

    void DisposeGpuPool()
    {
        DisposeGpuCuller();
        if (_gpuPool == null) return;
        _gpuPool.Dispose();
        _gpuPool = null;
        ClearGpuQueues();
    }

    void GpuReset()
    {
        if (_gpuPool == null) return;
        _gpuPool.Reset(_generation);
        _gpuRadii.Reset(_table.Length, kMaxVariants);
        ClearGpuQueues();
    }

    // The plot was evicted: free its slots and forget any pending retry.
    void GpuFree(long key)
    {
        if (_gpuPool == null) return;
        _gpuRetry.Remove(key);
        _gpuRefused.Remove(key);
        if (_gpuPool.Free(key) && _gpuRefused.Count > 0) _gpuRefusedRetry = true;
    }

    // Main thread only (reads mesh bounds). The pool drops a stale generation.
    void GpuUpload(long key, int generation, Plot plot)
    {
        if (_gpuPool == null || plot == null) return;
        int n = plot.items.Length;
        int[] runs = plot.runStart;
        int speciesCount = _table.Length;
        plot.gpuEpoch = 0;
        if (n == 0) { _gpuPool.Upload(key, generation, _gpuScratch, 0); return; }
        if (runs.Length != speciesCount + 1)
        {
            // ClearCache always follows BuildTable, so this should not happen.
            if (!_gpuMismatchWarned) Debug.LogWarning($"[PlantScatter] plot built for {runs.Length - 1} species, table has {speciesCount}; not uploaded to the GPU pool.");
            _gpuMismatchWarned = true;
            _gpuPool.Free(key);
            return;
        }

        // Rare: a plot bigger than any before (sized from the cached plots at creation).
        if (_gpuScratch.Length < n) _gpuScratch = new FloraGpuPool.FloraInstance[Mathf.NextPowerOfTwo(n)];
        if (_gpuRadii.SpeciesCount != speciesCount) _gpuRadii.Reset(speciesCount, kMaxVariants);

        Instance[] items = plot.items;
        for (int si = 0; si < speciesCount; si++)
        {
            int end = runs[si + 1];
            if (runs[si] == end) continue;
            PlantSpecies sp = _table[si].sp;
            for (int i = runs[si]; i < end; i++)
            {
                int variant = items[i].variant;
                if (!_gpuRadii.TryGet(si, variant, sp, out float r))
                {
                    // Not measurable yet: leave it off the GPU, retry later.
                    _gpuPool.Free(key);
                    _gpuRetry.Enqueue(key);
                    return;
                }
                _gpuScratch[i] = ToFloraInstance(items[i].trs, si, variant, r);
            }
        }
        int overflows = _gpuPool.Overflows;
        if (_gpuPool.Upload(key, generation, _gpuScratch, n)) { plot.gpuEpoch = _gpuPool.Epoch; GpuMarkUploaded(plot); }
        else if (_gpuPool.Overflows > overflows)
            _gpuRefused.Add(key);   // full: retried after an eviction frees slots
    }

    // A sphere about the mesh's pivot that holds its bounds.
    internal static float LocalRadiusOf(Bounds b) => b.center.magnitude + b.extents.magnitude;

    // The instance as the pool stores it: its matrix, species/variant, and the
    // local radius scaled by the matrix's largest axis.
    internal static FloraGpuPool.FloraInstance ToFloraInstance(in Matrix4x4 trs, int species, int variant, float localRadius)
    {
        float sx = trs.m00 * trs.m00 + trs.m10 * trs.m10 + trs.m20 * trs.m20;
        float sy = trs.m01 * trs.m01 + trs.m11 * trs.m11 + trs.m21 * trs.m21;
        float sz = trs.m02 * trs.m02 + trs.m12 * trs.m12 + trs.m22 * trs.m22;
        float scale = Mathf.Sqrt(Mathf.Max(sx, Mathf.Max(sy, sz)));
        return FloraGpuPool.FloraInstance.From(trs, FloraGpuPool.PackSpeciesVariant(species, variant), localRadius * scale);
    }
}

// Per (species, variant) bounding radius about the pivot at scale 1, measured
// from LOD0's mesh bounds (or the variant's baked bounds). Only a real
// measurement is cached; an unready species (no set, no variant, empty bounds)
// stays unmeasured and is asked again next time.
internal sealed class FloraLocalRadii
{
    const float kUnmeasured = -1f;
    float[] _r = new float[0];
    int _variants = 1;

    public int SpeciesCount { get; private set; }

    public void Reset(int speciesCount, int variantsPerSpecies)
    {
        SpeciesCount = speciesCount;
        _variants = Mathf.Max(1, variantsPerSpecies);
        int len = speciesCount * _variants;
        if (_r.Length != len) _r = new float[len];
        for (int i = 0; i < len; i++) _r[i] = kUnmeasured;
    }

    // False: the species has a prototype set but it is not measurable yet
    // (no variants baked, empty bounds); retry later. A species with no set at
    // all draws nothing on either path, so it answers 0 -- uncached, so a set
    // assigned later is measured then.
    public bool TryGet(int species, int variant, PlantSpecies sp, out float radius)
    {
        int idx = species * _variants + (int)((uint)variant % (uint)_variants);
        radius = _r[idx];
        if (radius >= 0f) return true;
        if (sp == null || sp.prototypes == null) { radius = 0f; return true; }
        if (!TryMeasure(sp, variant, out radius)) return false;
        _r[idx] = radius;
        return true;
    }

    public static bool TryMeasure(PlantSpecies sp, int variant, out float radius)
    {
        radius = 0f;
        PlantPrototypeSet set = sp != null ? sp.prototypes : null;
        PlantVariant pv = set != null ? set.Variant(variant) : null;
        if (pv == null) return false;
        Mesh mesh = pv.Lod(0);
        Bounds b = mesh != null ? mesh.bounds : pv.bounds;
        if (b.extents.sqrMagnitude <= 0f) return false;
        radius = PlantScatter.LocalRadiusOf(b);
        return true;
    }
}

// FIFO of plot keys with set semantics: a key is queued at most once.
internal sealed class FloraRetryQueue
{
    readonly List<long> _list = new List<long>(64);
    readonly HashSet<long> _set = new HashSet<long>();

    public int Count => _list.Count;
    public bool Contains(long key) => _set.Contains(key);
    public void Enqueue(long key) { if (_set.Add(key)) _list.Add(key); }
    public void Remove(long key) { if (_set.Remove(key)) _list.Remove(key); }
    public void Clear() { _list.Clear(); _set.Clear(); }

    // Moves up to `max` keys from the front into `into` and returns how many.
    // Keys the caller re-enqueues land behind every key not yet taken.
    public int TakeFront(long[] into, int max)
    {
        int n = Mathf.Min(Mathf.Min(max, into.Length), _list.Count);
        for (int i = 0; i < n; i++) { into[i] = _list[i]; _set.Remove(into[i]); }
        _list.RemoveRange(0, n);
        return n;
    }
}
