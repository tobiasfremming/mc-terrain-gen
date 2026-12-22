using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

// GPU-resident copy of every built plant/rock plot: the instance pool the GPU
// cull (Task 2) reads. PlantScatter uploads a plot once, when its worker result
// is drained, and frees it when the plot is evicted; nothing per instance
// crosses the bus after that.
//
// Layout: one structured buffer of FloraInstance cut into fixed-size slots of
// SlotSize (16) instances. A plot takes as many slots as it needs, chained
// through NextSlot (consecutive where the free list allows, which a fresh or
// recently freed pool mostly does). Small slots keep the waste low -- the
// region holds thousands of plots, most of them sparse. SlotCounts[slot] holds
// how many of the slot's entries are live (0 = free), so a dispatch over
// [0, HighWater) slots skips dead ones with one read. Count writes are batched:
// the CPU mirror is flushed as one dirty range by Commit() (SlotCounts calls
// it), once per frame instead of once per slot.
//
// Residency: IsResident(key) is true for every plot the pool holds, empty plots
// included. A plot that was refused (stale generation, pool full at MaxSlots,
// or not uploaded yet) is not resident, and the draw must take the CPU path
// for it (Task 3).
//
// Generation: Reset(generation) frees every plot and adopts the scatter's new
// generation (PlantScatter.ClearCache). Upload refuses a plot built for any
// other generation, so a worker result that was in flight across a clear can
// never land in the pool.
//
// Slot reuse precondition (Tasks 2-4): Free only zeroes the count and leaves
// the data; Upload's writes are queued after every GPU command already issued.
// So any visible list built earlier in the same frame still reads valid data.
// A list kept ACROSS frames (or async compute) must be rebuilt after uploads,
// or a reused slot shows another plot's instance for a frame.
//
// Growth: when the free slots run out the instance buffer doubles (up to
// MaxSlots) and the used front of the old buffer is copied GPU-side by
// Resources/Flora/FloraPoolCopy.compute (no readback, no managed array;
// Graphics.CopyBuffer is whole-buffer only and D3D11 wants equal sizes).
// Without that shader a grow drops every plot instead (ContentsLost, logged
// once) and the owner re-uploads them. Presize from the plot cache size so
// growth is rare.
public sealed class FloraGpuPool : System.IDisposable
{
    // Must match the HLSL side. Declare it there as three float4 ROWS plus the
    // two scalars -- not as a float3x4 member, whose packing (row/column major)
    // depends on compiler flags. StructuredBuffer only (stride 56).
    [StructLayout(LayoutKind.Sequential)]
    public struct FloraInstance
    {
        public Vector4 row0, row1, row2;   // objectToWorld, top three rows (translation in .w)
        public uint speciesVariant;        // species << 16 | variant (PackSpeciesVariant)
        public float radius;               // bounding sphere about the pivot (row*.w), world units

        public static FloraInstance From(in Matrix4x4 m, uint speciesVariant, float radius) => new FloraInstance
        {
            row0 = new Vector4(m.m00, m.m01, m.m02, m.m03),
            row1 = new Vector4(m.m10, m.m11, m.m12, m.m13),
            row2 = new Vector4(m.m20, m.m21, m.m22, m.m23),
            speciesVariant = speciesVariant,
            radius = radius,
        };
    }

    public const int Stride = 56;
    public const int SlotSize = 16;
    // Capacity policy: the pool starts with this many slots per cached plot
    // (64 instances on average), and may grow to DefaultMaxSlots
    // (8.4 M instances, 470 MB) before it refuses plots.
    public const int ExpectedSlotsPerPlot = 4;
    public const int DefaultMaxSlots = 1 << 19;

    public static int InitialSlotsFor(int cachedPlots) => Mathf.Clamp(cachedPlots, 64, DefaultMaxSlots / ExpectedSlotsPerPlot) * ExpectedSlotsPerPlot;

    public static uint PackSpeciesVariant(int species, int variant) => ((uint)species << 16) | ((uint)variant & 0xFFFFu);
    public static int SpeciesOf(uint packed) => (int)(packed >> 16);
    public static int VariantOf(uint packed) => (int)(packed & 0xFFFFu);

    struct PlotRecord { public int firstSlot, slotCount, count; }

    const GraphicsBuffer.Target kInstanceTarget = GraphicsBuffer.Target.Structured;
    public const string CopyShaderResource = "Flora/FloraPoolCopy";
    static readonly int kSrc = Shader.PropertyToID("_Src"), kDst = Shader.PropertyToID("_Dst"), kCountId = Shader.PropertyToID("_Count"), kRowSize = Shader.PropertyToID("_RowSize");

    readonly int _maxSlots;
    int _slotCapacity;
    GraphicsBuffer _instances, _slotCounts;
    uint[] _count = new uint[0];     // CPU mirror of SlotCounts
    int[] _next = new int[0];        // slot chain, -1 ends a plot
    int[] _chain = new int[64];      // scratch: one plot's slots, for freeing in order
    readonly Stack<int> _free = new Stack<int>();
    readonly Dictionary<long, PlotRecord> _plots;
    int _generation;
    int _liveInstances;
    int _highWater;
    int _dirtyMin = int.MaxValue, _dirtyMax = -1;
    bool _overflowWarned, _copyWarned;
    readonly ComputeShader _copy;
    readonly int _copyKernel = -1;

    public FloraGpuPool(int initialSlots = 4096, int maxSlots = DefaultMaxSlots)
    {
        _maxSlots = Mathf.Max(1, maxSlots);
        _copy = Resources.Load<ComputeShader>(CopyShaderResource);
        if (_copy != null && _copy.HasKernel("CSCopy")) _copyKernel = _copy.FindKernel("CSCopy");
        _plots = new Dictionary<long, PlotRecord>(4096);
        Allocate(Mathf.Clamp(initialSlots, 1, _maxSlots));
    }

    // Read by the cull: instances [slot * SlotSize, slot * SlotSize + SlotCounts[slot]).
    public GraphicsBuffer Instances => _instances;
    // Flushes pending count writes first, so whoever binds it sees this frame's plots.
    public GraphicsBuffer SlotCounts { get { Commit(); return _slotCounts; } }
    public int Generation => _generation;
    // Changes, to a value no pool has had, whenever every plot is dropped at once. Between two changes a plot stays
    // resident from its Upload to its Free. Never 0.
    public int Epoch { get; private set; } = ++s_epoch;
    static int s_epoch;
    public int SlotCapacity => _slotCapacity;
    public int MaxSlots => _maxSlots;
    public int LiveSlots => _slotCapacity - _free.Count;
    public int LivePlots => _plots.Count;
    public int LiveInstances => _liveInstances;
    // One past the highest slot ever used since the last Reset: the dispatch range.
    public int HighWater => _highWater;
    // Plots refused because the pool was full at MaxSlots (cumulative).
    public int Overflows { get; private set; }
    public int Grows { get; private set; }
    // Set when a grow had no copy shader and dropped every plot; the owner
    // re-uploads its plots and clears it (AcknowledgeContentsLost).
    public bool ContentsLost { get; private set; }
    public bool CanCopyOnGrow => _copyKernel >= 0;
    public void AcknowledgeContentsLost() => ContentsLost = false;
    public long PoolBytes => (long)_slotCapacity * SlotSize * Stride;

    // True when the pool holds this plot (an empty plot counts). False means
    // the GPU path has nothing for it: draw it on the CPU.
    public bool IsResident(long key) => _plots.ContainsKey(key);

    public bool TryGetPlot(long key, out int firstSlot, out int slotCount, out int instanceCount)
    {
        if (_plots.TryGetValue(key, out PlotRecord r)) { firstSlot = r.firstSlot; slotCount = r.slotCount; instanceCount = r.count; return true; }
        firstSlot = -1; slotCount = 0; instanceCount = 0;
        return false;
    }

    // The slot after `slot` in its plot's chain, -1 at the end.
    public int NextSlot(int slot) => _next[slot];
    public int SlotCount(int slot) => (int)_count[slot];

    // Uploads `count` instances of plot `key` (replacing whatever that key held).
    // False, and the key not resident, when the generation is stale or even
    // MaxSlots cannot hold it.
    public bool Upload(long key, int generation, FloraInstance[] data, int count)
    {
        Free(key);
        if (generation != _generation || _instances == null) return false;
        if (count <= 0 || data == null)
        {
            _plots.Add(key, new PlotRecord { firstSlot = -1, slotCount = 0, count = 0 });
            return true;
        }

        int need = (count + SlotSize - 1) / SlotSize;
        if (need > _free.Count && !Grow(LiveSlots + need))
        {
            Overflows++;
            if (!_overflowWarned) Debug.LogWarning($"[FloraGpuPool] full: {_maxSlots} slots of {SlotSize} instances. Plots that do not fit stay on the CPU draw path.");
            _overflowWarned = true;
            return false;
        }

        // Pop the slots, chain them, and upload the data in runs of
        // consecutive slots (one SetData per run, usually one per plot).
        int first = -1, prev = -1, runSlot = -1, runSrc = 0, runLen = 0;
        for (int s = 0, done = 0; s < need; s++)
        {
            int slot = _free.Pop();
            int n = Mathf.Min(SlotSize, count - done);
            if (runLen > 0 && slot == runSlot + runLen / SlotSize && runLen % SlotSize == 0) runLen += n;
            else
            {
                if (runLen > 0) _instances.SetData(data, runSrc, runSlot * SlotSize, runLen);
                runSlot = slot; runSrc = done; runLen = n;
            }
            _count[slot] = (uint)n;
            MarkDirty(slot);
            _next[slot] = -1;
            if (prev >= 0) _next[prev] = slot; else first = slot;
            prev = slot;
            done += n;
            if (slot + 1 > _highWater) _highWater = slot + 1;
        }
        if (runLen > 0) _instances.SetData(data, runSrc, runSlot * SlotSize, runLen);

        _plots.Add(key, new PlotRecord { firstSlot = first, slotCount = need, count = count });
        _liveInstances += count;
        return true;
    }

    public bool Free(long key)
    {
        if (!_plots.TryGetValue(key, out PlotRecord r)) return false;
        _plots.Remove(key);
        if (r.slotCount > 0)
        {
            if (_chain.Length < r.slotCount) _chain = new int[Mathf.NextPowerOfTwo(r.slotCount)];
            int n = 0;
            for (int slot = r.firstSlot; slot >= 0; slot = _next[slot]) _chain[n++] = slot;
            // Pushed last-to-first, so the next Upload pops them in their old
            // (mostly consecutive) order and uploads them in one run.
            for (int i = n - 1; i >= 0; i--)
            {
                int slot = _chain[i];
                _count[slot] = 0;
                MarkDirty(slot);
                _next[slot] = -1;
                _free.Push(slot);
            }
        }
        _liveInstances -= r.count;
        return true;
    }

    // Flushes the count writes since the last Commit as one SetData.
    public void Commit()
    {
        if (_dirtyMax < 0 || _slotCounts == null) return;
        _slotCounts.SetData(_count, _dirtyMin, _dirtyMin, _dirtyMax - _dirtyMin + 1);
        _dirtyMin = int.MaxValue; _dirtyMax = -1;
    }

    // Drops every plot and adopts `generation` (the scatter's ClearCache).
    public void Reset(int generation)
    {
        _generation = generation;
        Epoch = ++s_epoch;
        _plots.Clear();
        System.Array.Clear(_count, 0, _count.Length);
        if (_slotCounts != null) _slotCounts.SetData(_count);
        _dirtyMin = int.MaxValue; _dirtyMax = -1;
        RefillFree();
        _liveInstances = 0;
        _highWater = 0;
    }

    public void Dispose()
    {
        _instances?.Release(); _instances = null;
        _slotCounts?.Release(); _slotCounts = null;
        _plots.Clear();
        _free.Clear();
    }

    // ---- allocation -----------------------------------------------------------

    void MarkDirty(int slot)
    {
        if (slot < _dirtyMin) _dirtyMin = slot;
        if (slot > _dirtyMax) _dirtyMax = slot;
    }

    bool Grow(int slotsNeeded)
    {
        if (slotsNeeded > _maxSlots) return false;
        int oldCap = _slotCapacity;
        int n = oldCap;
        while (n < slotsNeeded) n = Mathf.Min(_maxSlots, n * 2);

        var bigger = new GraphicsBuffer(kInstanceTarget, n * SlotSize, Stride);
        bool copied = CopyUsed(_instances, bigger, _highWater * SlotSize);
        _instances.Release();
        _instances = bigger;

        _slotCounts.Release();
        _slotCounts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, n, 4);
        System.Array.Resize(ref _count, n);
        _slotCounts.SetData(_count);
        _dirtyMin = int.MaxValue; _dirtyMax = -1;

        int oldNextLen = _next.Length;
        System.Array.Resize(ref _next, n);
        for (int i = oldNextLen; i < n; i++) _next[i] = -1;
        _slotCapacity = n;

        // The new slots go UNDER the old free ones, so low slots are still
        // reused first and the high-water mark stays low.
        var oldFree = _free.ToArray();   // top first
        _free.Clear();
        for (int i = n - 1; i >= oldCap; i--) _free.Push(i);
        for (int i = oldFree.Length - 1; i >= 0; i--) _free.Push(oldFree[i]);
        Grows++;

        if (!copied)
        {
            // No copy shader: the new buffer holds nothing, so nothing is resident.
            if (!_copyWarned) Debug.LogWarning($"[FloraGpuPool] Resources/{CopyShaderResource}.compute missing: the pool grew by dropping every plot; they are re-uploaded.");
            _copyWarned = true;
            Epoch = ++s_epoch;
            _plots.Clear();
            System.Array.Clear(_count, 0, _count.Length);
            _slotCounts.SetData(_count);
            RefillFree();
            _liveInstances = 0;
            _highWater = 0;
            ContentsLost = true;
        }
        return true;
    }

    // dst[0, count) = src[0, count), on the GPU. False when there is no copy shader.
    bool CopyUsed(GraphicsBuffer src, GraphicsBuffer dst, int count)
    {
        if (count <= 0) return true;
        if (_copyKernel < 0) return false;
        const int kGroup = 64, kMaxGroupsX = 65535;
        int groups = (count + kGroup - 1) / kGroup;
        int gx = Mathf.Min(groups, kMaxGroupsX);
        int gy = (groups + gx - 1) / gx;
        _copy.SetBuffer(_copyKernel, kSrc, src);
        _copy.SetBuffer(_copyKernel, kDst, dst);
        _copy.SetInt(kCountId, count);
        _copy.SetInt(kRowSize, gx * kGroup);
        _copy.Dispatch(_copyKernel, gx, gy, 1);
        return true;
    }

    void Allocate(int slots)
    {
        _slotCapacity = slots;
        _instances = new GraphicsBuffer(kInstanceTarget, slots * SlotSize, Stride);
        _slotCounts = new GraphicsBuffer(GraphicsBuffer.Target.Structured, slots, 4);
        _count = new uint[slots];
        _next = new int[slots];
        _slotCounts.SetData(_count);
        RefillFree();
    }

    // Lowest slot on top, so a freshly reset pool fills from slot 0 up.
    void RefillFree()
    {
        _free.Clear();
        for (int i = _slotCapacity - 1; i >= 0; i--) _free.Push(i);
        for (int i = 0; i < _next.Length; i++) _next[i] = -1;
    }
}
