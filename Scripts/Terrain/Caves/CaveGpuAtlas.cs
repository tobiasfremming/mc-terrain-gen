using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using UnityEngine;

// The GPU side of the cave carve (Task 4): uploads the cave primitives that
// the region being dispatched can reach, for Shaders/Compute/DensityCaves.hlsl.
//
// Why an upload and not a hash-the-lattice port: CaveNetwork derives its
// primitives from the lattice with per-cell edge rules (EdgesOf -> TryPrimary
// over 18 neighbours, for each of 27 cells), which in HLSL would be a large
// block of code inlined at every density call site of TerrainMesh.compute,
// whose FXC compile time is already the bottleneck. Here the CPU builds the
// primitive list per neighbourhood key (exactly what CaveNetwork.Carve's
// Lookup caches), and the GPU only computes the key, finds its list in an
// open-addressing hash table and loops over it.
//
// Buffers (all bound with the world buffers, see TerrainGpuSampler):
//   _CaveBuf   [1]  CaveGpuParams; enabled = 0 => the carve is a no-op
//   _CaveSlots [2^k] key -> (start, count) into _CaveItems
//   _CaveItems      identity (items[i] = i): a key's primitives are contiguous
//   _CavePrims      primitive pool (positions relative to each key's origin)
//   _CaveNoise      each key's noise channels (CaveNetwork.KeyFrame), at
//                   (pool start / 16) * kNoiseChans: pool ranges are
//                   multiples of 16, so a resident key's start is unique
//
// Streaming without hitches:
//   - A key's primitive list (~1 ms) is built on a dedicated background
//     thread. A non-blocking CommitRegion returns Pending until every key of
//     the region is built, and the async callers keep the batch queued
//     meanwhile (MCChunkManager.GpuCavesReady). A blocking commit (the
//     synchronous bulk paths, and the safety net at every dispatch) builds
//     missing keys inline.
//   - Residency is incremental: a new key gets a pool range of its power-of-
//     two size class (a free list per class, refilled by eviction) and a
//     hash slot; only the touched pool ranges and the slot array are
//     uploaded. Arrays and GPU buffers grow by doubling; the slot table
//     rehashes only when live + tombstone slots pass half its size.
//   - The resident set and the CPU list cache both evict least-recently-used
//     keys, never one the current region wants.
public sealed class CaveGpuAtlas : IDisposable
{
    public enum Region { Ready, Pending, Uncoverable }

    const uint kHashSalt0 = 0x9E3779B9u, kHashSalt1 = 0x85EBCA6Bu;
    const int kMaxResident = 2048;   // keys in the GPU table before LRU eviction
    const int kMaxCached = 512;      // built lists kept on the CPU before LRU eviction (5d review I4: ~180 prims x 120 B a key since 5b; 512 = ~11 MB)
    const int kMinClass = 4;         // smallest pool range: 16 primitives
    const int kMaxClass = 16;
    const int kMaxBoxSteps = 256;    // boundary samples per axis (h = 80 m: ~20 km) before a box is uncoverable
    const long kMaxBoxKeys = 1L << 20;
    // An evicted slot keeps used = 1 (so probes continue past it) under a key
    // no point can produce.
    const int kTomb = int.MinValue;

    sealed class Entry
    {
        public CavePrimGpu[] prims;
        public CaveNoiseGpu[] noise;  // CaveNetwork.kNoiseChans
        public int start = -1;       // pool range; -1 = not resident
        public int cls;
        public long lastUse;
    }

    ComputeBuffer _params, _slotsBuf, _itemsBuf, _primsBuf, _noiseBuf;
    const int kChans = CaveNetwork.kNoiseChans;
    readonly CaveGpuParams[] _paramsOne = new CaveGpuParams[1];
    CaveNetwork _net;
    CaveGpuParams _p;

    // CPU mirrors of the GPU table.
    CaveSlotGpu[] _slots = new CaveSlotGpu[16];
    int _slotLive, _slotTomb;
    CavePrimGpu[] _pool = new CavePrimGpu[4096];
    uint[] _items = new uint[4096];
    CaveNoiseGpu[] _noisePool = new CaveNoiseGpu[4096 / 16 * kChans];
    int _poolTop;
    readonly Stack<int>[] _free = new Stack<int>[kMaxClass + 1];
    readonly List<Vector2Int> _dirty = new List<Vector2Int>();   // (start, count) pool ranges to upload
    bool _slotsDirty, _poolRealloc = true;

    readonly Dictionary<Vector3Int, Entry> _entries = new Dictionary<Vector3Int, Entry>();
    readonly HashSet<Vector3Int> _want = new HashSet<Vector3Int>();
    readonly List<KeyValuePair<Vector3Int, Entry>> _evictScratch = new List<KeyValuePair<Vector3Int, Entry>>();
    static readonly Comparison<KeyValuePair<Vector3Int, Entry>> kOldestFirst = (x, y) => x.Value.lastUse.CompareTo(y.Value.lastUse);
    int _resident;
    long _tick;
    bool _regionFailed, _warnedTooLarge;

    // ---- worker ----
    readonly object _lock = new object();
    readonly Queue<Vector3Int> _todo = new Queue<Vector3Int>();
    readonly HashSet<Vector3Int> _queued = new HashSet<Vector3Int>();
    List<(CaveNetwork net, Vector3Int key, CavePrimGpu[] prims, CaveNoiseGpu[] noise)> _done = new List<(CaveNetwork, Vector3Int, CavePrimGpu[], CaveNoiseGpu[])>();
    List<(CaveNetwork net, Vector3Int key, CavePrimGpu[] prims, CaveNoiseGpu[] noise)> _doneSwap = new List<(CaveNetwork, Vector3Int, CavePrimGpu[], CaveNoiseGpu[])>();
    CaveNetwork _workNet;
    Thread _worker;
    int _workerGen;   // bumped to stop a worker; each thread exits once its own generation is stale

    // Keys whose build threw: never retried (Configure clears them), so their
    // region is Uncoverable and falls back to CPU density, which still carves.
    readonly HashSet<Vector3Int> _failed = new HashSet<Vector3Int>();

    public bool Enabled => _net != null;
    public CaveNetwork Network => _net;

    public CaveGpuAtlas()
    {
        for (int c = 0; c <= kMaxClass; c++) _free[c] = new Stack<int>();
        _params = new ComputeBuffer(1, Marshal.SizeOf<CaveGpuParams>());
        _slotsBuf = new ComputeBuffer(_slots.Length, Marshal.SizeOf<CaveSlotGpu>());
        _itemsBuf = new ComputeBuffer(_items.Length, sizeof(uint));
        _primsBuf = new ComputeBuffer(_pool.Length, Marshal.SizeOf<CavePrimGpu>());
        _noiseBuf = new ComputeBuffer(_noisePool.Length, Marshal.SizeOf<CaveNoiseGpu>());
        ResetTable();
        UploadParams();
        Upload();
    }

    // net == null: caves off (no settings, or disabled). world: the biome
    // world whose Biome.densityPerMetre values scale the gate (null = 1).
    public void Configure(CaveNetwork net, BiomeDensityField world)
    {
        lock (_lock)
        {
            _todo.Clear();
            _queued.Clear();
            _done.Clear();
            _workNet = net;
        }
        _entries.Clear();
        _failed.Clear();
        _net = net;
        _p = default;
        if (net != null)
        {
            net.FillGpuParams(ref _p);
            _p.dpm0 = Dpm(world, 0); _p.dpm1 = Dpm(world, 1); _p.dpm2 = Dpm(world, 2); _p.dpm3 = Dpm(world, 3);
            _p.dpm4 = Dpm(world, 4); _p.dpm5 = Dpm(world, 5); _p.dpm6 = Dpm(world, 6); _p.dpm7 = Dpm(world, 7);
        }
        ResetTable();
        UploadParams();
        Upload();
    }

    // Matches BiomeDensityField.DensityPerMetre, which skips null biomes. A
    // null slot is written as 0 and the shader (MC_CaveRoofScale) skips
    // dpm <= 0; a real biome can never be <= 0 because Biome.densityPerMetre
    // is [Min(0.1f)]. If that attribute is ever relaxed, give the GPU an
    // explicit "empty slot" flag instead, or CPU and GPU roofScale diverge.
    static float Dpm(BiomeDensityField w, int i)
    {
        if (w == null || i >= w.BiomeCount || w.biomes[i] == null) return 0f;
        return w.biomes[i].densityPerMetre;
    }

    public void Bind(ComputeShader shader, int kernel)
    {
        shader.SetBuffer(kernel, "_CaveBuf", _params);
        shader.SetBuffer(kernel, "_CaveSlots", _slotsBuf);
        shader.SetBuffer(kernel, "_CaveItems", _itemsBuf);
        shader.SetBuffer(kernel, "_CavePrims", _primsBuf);
        shader.SetBuffer(kernel, "_CaveNoise", _noiseBuf);
    }

    // ---- region ----

    public void BeginRegion()
    {
        _want.Clear();
        _regionFailed = false;
        _tick++;
    }

    // Every neighbourhood key a point of the box can have (a superset).
    // Flat: the key column range of the box's x, z. Planet: a key is the cell
    // of the point's projection onto the shell sphere; every point projects
    // like some point of the box's boundary (the planet centre lies outside
    // any chunk box), so only the six faces are sampled, at spacing <= h =
    // cellSize / 2, and the projections' bounding range is padded by h times
    // the projection's Lipschitz bound. Keys whose cell never meets the shell
    // are dropped. A box entirely outside [bandLo, skyHi] needs no key. A box
    // too large to list (~20 km) marks the region Uncoverable, loudly.
    public void AddBox(Vector3 mn, Vector3 mx)
    {
        if (_net == null || _regionFailed) return;
        float inv = _p.invCell;
        Vector3 lo, hi;
        float pad;
        if (_p.planet == 0)
        {
            // flat: alt = y, and the projection is (x, shellAlt, z)
            if (mx.y < _p.bandLo || mn.y > _p.skyHi) return;
            lo = new Vector3(mn.x, _p.shellAlt, mn.z);
            hi = new Vector3(mx.x, _p.shellAlt, mx.z);
            pad = 1f; // float slack of p.y + (shellAlt - p.y)
        }
        else
        {
            Vector3 c = _p.center;
            Vector3 near = Vector3.Max(Vector3.Max(mn - c, c - mx), Vector3.zero);
            Vector3 far = Vector3.Max(new Vector3(Mathf.Abs(c.x - mn.x), Mathf.Abs(c.y - mn.y), Mathf.Abs(c.z - mn.z)),
                                      new Vector3(Mathf.Abs(c.x - mx.x), Mathf.Abs(c.y - mx.y), Mathf.Abs(c.z - mx.z)));
            float altLo = near.magnitude - _p.radius, altHi = far.magnitude - _p.radius;
            if (altHi < _p.bandLo || altLo > _p.skyHi) return;

            float h = 0.5f * _net.CellSize;
            int nx = Mathf.Max(1, Mathf.CeilToInt((mx.x - mn.x) / h));
            int ny = Mathf.Max(1, Mathf.CeilToInt((mx.y - mn.y) / h));
            int nz = Mathf.Max(1, Mathf.CeilToInt((mx.z - mn.z) / h));
            // near == 0: the box holds the planet centre, and the boundary
            // argument no longer holds.
            if (near.sqrMagnitude <= 0f || nx > kMaxBoxSteps || ny > kMaxBoxSteps || nz > kMaxBoxSteps)
            {
                FailRegion(mn, mx);
                return;
            }
            float lip = Mathf.Max(1f, (_p.radius + _p.shellAlt) / Mathf.Max(1f, _p.radius + altLo));
            pad = h * lip + 1f;
            lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            hi = -lo;
            for (int axis = 0; axis < 3; axis++)
            {
                // the face's two in-plane axes: x-faces span (y, z), y-faces (x, z), z-faces (x, y)
                int na = axis == 0 ? ny : nx, nb = axis == 2 ? ny : nz;
                for (int side = 0; side < 2; side++)
                    for (int b = 0; b <= nb; b++)
                        for (int a = 0; a <= na; a++)
                        {
                            float ta = a / (float)na, tb = b / (float)nb;
                            Vector3 p;
                            if (axis == 0) p = new Vector3(side == 0 ? mn.x : mx.x, Mathf.Lerp(mn.y, mx.y, ta), Mathf.Lerp(mn.z, mx.z, tb));
                            else if (axis == 1) p = new Vector3(Mathf.Lerp(mn.x, mx.x, ta), side == 0 ? mn.y : mx.y, Mathf.Lerp(mn.z, mx.z, tb));
                            else p = new Vector3(Mathf.Lerp(mn.x, mx.x, ta), Mathf.Lerp(mn.y, mx.y, tb), side == 0 ? mn.z : mx.z);
                            Vector3 sp = _net.ShellPoint(p, out _);
                            lo = Vector3.Min(lo, sp);
                            hi = Vector3.Max(hi, sp);
                        }
            }
        }
        int x0 = Mathf.FloorToInt((lo.x - pad) * inv), x1 = Mathf.FloorToInt((hi.x + pad) * inv);
        int y0 = Mathf.FloorToInt((lo.y - pad) * inv), y1 = Mathf.FloorToInt((hi.y + pad) * inv);
        int z0 = Mathf.FloorToInt((lo.z - pad) * inv), z1 = Mathf.FloorToInt((hi.z + pad) * inv);
        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > kMaxBoxKeys)
        {
            FailRegion(mn, mx);
            return;
        }
        for (int z = z0; z <= z1; z++)
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    var key = new Vector3Int(x, y, z);
                    if (_want.Contains(key)) continue;
                    if (_net.KeyTouchesShell(key, 1f)) _want.Add(key);
                }
    }

    void FailRegion(Vector3 mn, Vector3 mx)
    {
        _regionFailed = true;
        if (_warnedTooLarge) return;
        _warnedTooLarge = true;
        Debug.LogError($"[CaveGpuAtlas] grid box {mn}..{mx} is too large to list its cave keys; " +
                       "its batch falls back to CPU density (caves are still carved there, on the CPU).");
    }

    // Makes every wanted key resident. Non-blocking (block = false): keys not
    // built yet are queued on the worker and the result is Pending; nothing
    // changes on the GPU until the whole region is ready. Blocking: missing
    // keys are built on this thread. Uncoverable: AddBox gave up on a box, or
    // a wanted key's build threw; the caller falls back to CPU density.
    public Region CommitRegion(bool block)
    {
        if (_net == null) return Region.Ready;
        if (_regionFailed) return Region.Uncoverable;
        DrainWorker();

        bool ready = true;
        foreach (var key in _want)
        {
            if (_failed.Contains(key)) return Region.Uncoverable;
            if (!_entries.TryGetValue(key, out var e))
            {
                if (!block) { Enqueue(key); ready = false; continue; }
                CavePrimGpu[] prims;
                var noise = new CaveNoiseGpu[kChans];
                try { prims = _net.GpuPrimsForKey(key, noise); }
                catch (Exception ex)
                {
                    Debug.LogException(ex);   // once: the key is never retried
                    _failed.Add(key);
                    return Region.Uncoverable;
                }
                e = new Entry { prims = prims, noise = noise };
                _entries.Add(key, e);
            }
            e.lastUse = _tick;
        }
        if (!ready) return Region.Pending;

        foreach (var key in _want)
        {
            var e = _entries[key];
            if (e.start < 0) MakeResident(key, e);
        }
        if (_resident > kMaxResident) EvictResident();
        if (_entries.Count > kMaxCached) EvictCached();
        Upload();
        return Region.Ready;
    }

    // ---- table ----

    void ResetTable()
    {
        Array.Clear(_slots, 0, _slots.Length);
        _slotLive = _slotTomb = 0;
        _poolTop = 0;
        for (int c = 0; c <= kMaxClass; c++) _free[c].Clear();
        _dirty.Clear();
        _resident = 0;
        _slotsDirty = true;
        _p.slotMask = (uint)(_slots.Length - 1);
    }

    static int ClassOf(int n)
    {
        int c = kMinClass;
        while ((1 << c) < n) c++;
        return c;
    }

    void MakeResident(Vector3Int key, Entry e)
    {
        int n = e.prims.Length;
        int cls = ClassOf(Mathf.Max(1, n));
        if (cls > kMaxClass) throw new InvalidOperationException($"[CaveGpuAtlas] key {key} has {n} primitives");
        int start;
        if (_free[cls].Count > 0) start = _free[cls].Pop();
        else
        {
            int size = 1 << cls;
            if (_poolTop + size > _pool.Length)
            {
                int cap = _pool.Length;
                while (_poolTop + size > cap) cap *= 2;
                Array.Resize(ref _pool, cap);
                Array.Resize(ref _items, cap);
                Array.Resize(ref _noisePool, cap / 16 * kChans);
                _poolRealloc = true;
            }
            start = _poolTop;
            _poolTop += size;
        }
        Array.Copy(e.prims, 0, _pool, start, n);
        Array.Copy(e.noise, 0, _noisePool, (start >> 4) * kChans, kChans);
        _dirty.Add(new Vector2Int(start, n));

        // Rehash BEFORE e.start is set: Rehash re-inserts every resident entry.
        if ((_slotLive + _slotTomb + 1) * 2 > _slots.Length) Rehash(_slotLive + 1);
        e.start = start;
        e.cls = cls;
        InsertSlot(key, (uint)start, (uint)n);
        _slotLive++;
        _resident++;
        _slotsDirty = true;
    }

    void InsertSlot(Vector3Int key, uint start, uint count)
    {
        uint mask = (uint)(_slots.Length - 1);
        uint s = SlotHash(key) & mask;
        while (_slots[s].used != 0 && _slots[s].kx != kTomb) s = (s + 1) & mask;
        if (_slots[s].used != 0) _slotTomb--; // reusing a tombstone
        _slots[s] = new CaveSlotGpu { kx = key.x, ky = key.y, kz = key.z, start = start, count = count, used = 1 };
    }

    void RemoveSlot(Vector3Int key)
    {
        uint mask = (uint)(_slots.Length - 1);
        uint s = SlotHash(key) & mask;
        while (_slots[s].used != 0)
        {
            if (_slots[s].kx == key.x && _slots[s].ky == key.y && _slots[s].kz == key.z)
            {
                _slots[s] = new CaveSlotGpu { kx = kTomb, ky = kTomb, kz = kTomb, used = 1 };
                _slotLive--;
                _slotTomb++;
                _slotsDirty = true;
                return;
            }
            s = (s + 1) & mask;
        }
    }

    // Rebuilds the slot array at <= 1/2 load for `live` keys, dropping the
    // tombstones; grows only when the live keys need it.
    void Rehash(int live)
    {
        int cap = _slots.Length;
        while (live * 2 > cap) cap *= 2;
        _slots = new CaveSlotGpu[cap];
        _slotTomb = 0;
        foreach (var kv in _entries)
            if (kv.Value.start >= 0) InsertSlot(kv.Key, (uint)kv.Value.start, (uint)kv.Value.prims.Length);
        _p.slotMask = (uint)(cap - 1);
        _slotsDirty = true;
    }

    void Evict(Vector3Int key, Entry e)
    {
        RemoveSlot(key);
        _free[e.cls].Push(e.start);
        e.start = -1;
        _resident--;
    }

    void EvictResident()
    {
        _evictScratch.Clear();
        foreach (var kv in _entries)
            if (kv.Value.start >= 0 && kv.Value.lastUse != _tick) _evictScratch.Add(kv);
        _evictScratch.Sort(kOldestFirst);
        int target = kMaxResident * 3 / 4;
        for (int i = 0; i < _evictScratch.Count && _resident > target; i++)
            Evict(_evictScratch[i].Key, _evictScratch[i].Value);
        _evictScratch.Clear();
    }

    void EvictCached()
    {
        _evictScratch.Clear();
        foreach (var kv in _entries)
            if (kv.Value.lastUse != _tick) _evictScratch.Add(kv);
        _evictScratch.Sort(kOldestFirst);
        int target = kMaxCached * 3 / 4;
        for (int i = 0; i < _evictScratch.Count && _entries.Count > target; i++)
        {
            var kv = _evictScratch[i];
            if (kv.Value.start >= 0) Evict(kv.Key, kv.Value);
            _entries.Remove(kv.Key);
        }
        _evictScratch.Clear();
    }

    // Same hash as MC_CaveFindKey in DensityCaves.hlsl.
    static uint SlotHash(Vector3Int k)
        => TerrainNoise.Hash(unchecked((uint)k.x), TerrainNoise.Hash(unchecked((uint)k.y), unchecked((uint)k.z), kHashSalt0), kHashSalt1);

    // ---- upload ----

    void UploadParams()
    {
        _paramsOne[0] = _p;
        _params.SetData(_paramsOne);
    }

    void Upload()
    {
        if (_poolRealloc)
        {
            if (_primsBuf.count < _pool.Length)
            {
                _primsBuf.Dispose();
                _itemsBuf.Dispose();
                _noiseBuf.Dispose();
                _primsBuf = new ComputeBuffer(_pool.Length, Marshal.SizeOf<CavePrimGpu>());
                _itemsBuf = new ComputeBuffer(_items.Length, sizeof(uint));
                _noiseBuf = new ComputeBuffer(_noisePool.Length, Marshal.SizeOf<CaveNoiseGpu>());
            }
            for (int i = 0; i < _items.Length; i++) _items[i] = (uint)i;
            _itemsBuf.SetData(_items);
            _primsBuf.SetData(_pool, 0, 0, Mathf.Max(1, _poolTop));
            _noiseBuf.SetData(_noisePool, 0, 0, Mathf.Max(1, _poolTop / 16 * kChans));
            _dirty.Clear();
            _poolRealloc = false;
        }
        for (int i = 0; i < _dirty.Count; i++)
        {
            if (_dirty[i].y > 0) _primsBuf.SetData(_pool, _dirty[i].x, _dirty[i].x, _dirty[i].y);
            int nb = (_dirty[i].x >> 4) * kChans;
            _noiseBuf.SetData(_noisePool, nb, nb, kChans);
        }
        _dirty.Clear();

        if (_slotsDirty)
        {
            if (_slotsBuf.count != _slots.Length)
            {
                _slotsBuf.Dispose();
                _slotsBuf = new ComputeBuffer(_slots.Length, Marshal.SizeOf<CaveSlotGpu>());
            }
            _slotsBuf.SetData(_slots);
            if (_paramsOne[0].slotMask != _p.slotMask) UploadParams();
            _slotsDirty = false;
        }
    }

    // ---- worker ----

    void Enqueue(Vector3Int key)
    {
        lock (_lock)
        {
            if (!_queued.Add(key)) return;
            _todo.Enqueue(key);
            if (_worker == null)
            {
                int gen = ++_workerGen;
                _worker = new Thread(() => WorkerLoop(gen)) { IsBackground = true, Name = "CaveGpuAtlas" };
                _worker.Start();
                // Same belt and braces as PlantScatter: a domain reload during
                // play ("Recompile And Continue Playing") skips OnDestroy, and a
                // parked thread must not outlive the domain that owns it.
                AppDomain.CurrentDomain.DomainUnload -= OnDomainUnload;
                AppDomain.CurrentDomain.DomainUnload += OnDomainUnload;
            }
            Monitor.Pulse(_lock);
        }
    }

    void OnDomainUnload(object sender, EventArgs e) => StopWorker();

    // Stops the worker (it restarts lazily on the next non-blocking commit).
    // Never joins for long: the thread exits after the key it is building.
    public void StopWorker()
    {
        Thread t;
        lock (_lock)
        {
            _workerGen++;
            _todo.Clear();
            _queued.Clear();
            t = _worker;
            _worker = null;
            Monitor.PulseAll(_lock);
        }
        AppDomain.CurrentDomain.DomainUnload -= OnDomainUnload;
        t?.Join(50);
    }

    void WorkerLoop(int gen)
    {
        try
        {
            while (true)
            {
                Vector3Int key;
                CaveNetwork net;
                lock (_lock)
                {
                    while (_todo.Count == 0 && gen == _workerGen) Monitor.Wait(_lock, 1000);
                    if (gen != _workerGen) return;
                    key = _todo.Dequeue();
                    net = _workNet;
                }
                CavePrimGpu[] prims = null;
                var noise = new CaveNoiseGpu[kChans];
                try
                {
                    if (net != null) prims = net.GpuPrimsForKey(key, noise);
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);   // once: DrainWorker marks the key failed
                }
                lock (_lock)
                {
                    _queued.Remove(key);
                    if (net == _workNet) _done.Add((net, key, prims, noise));
                }
            }
        }
        catch (Exception ex)
        {
            Debug.LogException(ex);
        }
        finally
        {
            // A dead or stopped thread clears its slot, so the next Enqueue
            // starts a fresh one instead of waiting on nothing.
            lock (_lock)
            {
                if (gen == _workerGen) _worker = null;
            }
        }
    }

    void DrainWorker()
    {
        lock (_lock)
        {
            if (_done.Count == 0) return;
            (_done, _doneSwap) = (_doneSwap, _done);
        }
        for (int i = 0; i < _doneSwap.Count; i++)
        {
            var d = _doneSwap[i];
            if (d.net != _net || _entries.ContainsKey(d.key)) continue;
            if (d.prims == null) { _failed.Add(d.key); continue; }   // the build threw (logged by the worker)
            _entries.Add(d.key, new Entry { prims = d.prims, noise = d.noise, lastUse = _tick });
        }
        _doneSwap.Clear();
    }

    public void Dispose()
    {
        StopWorker();
        _params?.Dispose();
        _slotsBuf?.Dispose();
        _itemsBuf?.Dispose();
        _primsBuf?.Dispose();
        _noiseBuf?.Dispose();
    }
}
