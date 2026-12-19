using System;
using System.Collections.Generic;

// One arena range: a vertex block and an index block owned by one chunk mesh.
// Indices stored in the range are ABSOLUTE arena vertex indices (draws use
// baseVertexIndex 0). vertexCount/indexCount are the requested counts; the
// allocator reserves them rounded up to its granularity.
public struct ArenaRange
{
    public uint vertexStart, vertexCount, indexStart, indexCount, generation;
    public bool IsValid => indexCount > 0;
}

// CPU-side range allocator for TerrainArena. Pure bookkeeping, no Unity objects.
// Two address spaces (vertices, indices), best-fit in both, freed blocks held
// back FenceFrames frames so the GPU never reads a range that was reused.
// An allocation either takes a block in BOTH spaces or changes nothing.
public sealed class TerrainArenaAllocator
{
    public const uint VertexGranularity = 256, IndexGranularity = 768;
    public const int FenceFrames = 3;

    struct Block { public uint start, size; }
    struct Fenced { public uint start, size; public int frame; }
    struct Live { public uint vSize, iStart, iSize; }

    sealed class Space
    {
        public uint capacity, used;
        public readonly List<Block> free = new List<Block>();   // sorted by start, never adjacent
        public readonly List<Fenced> fenced = new List<Fenced>();

        public Space(uint cap) { capacity = cap; if (cap > 0) free.Add(new Block { start = 0, size = cap }); }

        // Index of the smallest free block >= size (lowest start on ties), or -1.
        public int BestFit(uint size)
        {
            int best = -1; uint bestSize = uint.MaxValue;
            for (int i = 0; i < free.Count; i++)
            {
                uint s = free[i].size;
                if (s >= size && s < bestSize) { best = i; bestSize = s; }
            }
            return best;
        }

        public uint Take(int idx, uint size)
        {
            Block b = free[idx];
            if (b.size == size) free.RemoveAt(idx);
            else free[idx] = new Block { start = b.start + size, size = b.size - size };
            used += size;
            return b.start;
        }

        public void InsertFree(uint start, uint size)
        {
            int lo = 0, hi = free.Count;
            while (lo < hi) { int m = (lo + hi) >> 1; if (free[m].start < start) lo = m + 1; else hi = m; }
            bool mergePrev = lo > 0 && free[lo - 1].start + free[lo - 1].size == start;
            bool mergeNext = lo < free.Count && start + size == free[lo].start;
            if (mergePrev && mergeNext)
            {
                free[lo - 1] = new Block { start = free[lo - 1].start, size = free[lo - 1].size + size + free[lo].size };
                free.RemoveAt(lo);
            }
            else if (mergePrev) free[lo - 1] = new Block { start = free[lo - 1].start, size = free[lo - 1].size + size };
            else if (mergeNext) free[lo] = new Block { start = start, size = size + free[lo].size };
            else free.Insert(lo, new Block { start = start, size = size });
        }

        // Would a block of `size` exist if every fenced block were free right now?
        public bool FitsAfterReclaim(uint size)
        {
            var all = new List<Block>(free);
            foreach (var f in fenced) all.Add(new Block { start = f.start, size = f.size });
            all.Sort((a, b) => a.start.CompareTo(b.start));
            uint runStart = 0, runSize = 0;
            foreach (var b in all)
            {
                if (runSize > 0 && runStart + runSize == b.start) runSize += b.size;
                else { runStart = b.start; runSize = b.size; }
                if (runSize >= size) return true;
            }
            return false;
        }

        public void Reclaim(int frame)
        {
            int w = 0;
            for (int i = 0; i < fenced.Count; i++)
            {
                var f = fenced[i];
                if (f.frame <= frame - FenceFrames) InsertFree(f.start, f.size);
                else fenced[w++] = f;
            }
            fenced.RemoveRange(w, fenced.Count - w);
        }
    }

    readonly Space _v, _i;
    readonly Dictionary<uint, Live> _live = new Dictionary<uint, Live>(); // key: vertexStart

    public uint Generation { get; private set; }
    public uint VertexCapacity => _v.capacity;
    public uint IndexCapacity => _i.capacity;
    public uint UsedVertices => _v.used;
    public uint UsedIndices => _i.used;
    public int LiveCount => _live.Count;
    public int FencedCount => _v.fenced.Count;

    public TerrainArenaAllocator(uint vertexCapacity, uint indexCapacity)
    {
        _v = new Space(vertexCapacity);
        _i = new Space(indexCapacity);
    }

    static uint RoundUp(uint n, uint g) => (n + g - 1) / g * g;

    public bool TryAllocate(uint vertexCount, uint indexCount, out ArenaRange r)
    {
        r = default;
        if (vertexCount == 0 || indexCount == 0) return false;
        uint vs = RoundUp(vertexCount, VertexGranularity), isz = RoundUp(indexCount, IndexGranularity);
        int vi = _v.BestFit(vs), ii = _i.BestFit(isz);
        if (vi < 0 || ii < 0) return false;
        uint vStart = _v.Take(vi, vs), iStart = _i.Take(ii, isz);
        _live[vStart] = new Live { vSize = vs, iStart = iStart, iSize = isz };
        r = new ArenaRange { vertexStart = vStart, vertexCount = vertexCount, indexStart = iStart, indexCount = indexCount, generation = Generation };
        return true;
    }

    public void Free(in ArenaRange r, int frame)
    {
        if (!r.IsValid) return;
        if (r.generation != Generation) return;               // Reset already fenced it
        if (!_live.TryGetValue(r.vertexStart, out Live l) || l.iStart != r.indexStart)
            throw new InvalidOperationException($"TerrainArena double free or foreign range (v {r.vertexStart}, i {r.indexStart})");
        _live.Remove(r.vertexStart);
        _v.used -= l.vSize; _i.used -= l.iSize;
        _v.fenced.Add(new Fenced { start = r.vertexStart, size = l.vSize, frame = frame });
        _i.fenced.Add(new Fenced { start = l.iStart, size = l.iSize, frame = frame });
    }

    // True when the request would fit once every fenced block is reclaimed (so a
    // retry after the fence works and growing would be wasted).
    public bool FitsAfterReclaim(uint vertexCount, uint indexCount)
    {
        if (vertexCount == 0 || indexCount == 0) return false;
        return _v.FitsAfterReclaim(RoundUp(vertexCount, VertexGranularity))
            && _i.FitsAfterReclaim(RoundUp(indexCount, IndexGranularity));
    }

    public static uint RoundedVertices(uint n) => RoundUp(n, VertexGranularity);
    public static uint RoundedIndices(uint n) => RoundUp(n, IndexGranularity);

    public void Reclaim(int frame) { _v.Reclaim(frame); _i.Reclaim(frame); }

    public void Reset(int frame)
    {
        foreach (var kv in _live)
        {
            _v.fenced.Add(new Fenced { start = kv.Key, size = kv.Value.vSize, frame = frame });
            _i.fenced.Add(new Fenced { start = kv.Value.iStart, size = kv.Value.iSize, frame = frame });
        }
        _v.used = 0; _i.used = 0;
        _live.Clear();
        Generation++;
    }

    public void Grow(uint vertexCapacity, uint indexCapacity)
    {
        GrowSpace(_v, vertexCapacity);
        GrowSpace(_i, indexCapacity);
    }

    static void GrowSpace(Space s, uint newCap)
    {
        if (newCap <= s.capacity) return;
        s.InsertFree(s.capacity, newCap - s.capacity);
        s.capacity = newCap;
    }

    public bool CheckInvariants(out string why)
    {
        why = null;
        // Live blocks per space, derived from the live table.
        var vLive = new List<Block>(); var iLive = new List<Block>();
        uint vSum = 0, iSum = 0;
        foreach (var kv in _live)
        {
            vLive.Add(new Block { start = kv.Key, size = kv.Value.vSize });
            iLive.Add(new Block { start = kv.Value.iStart, size = kv.Value.iSize });
            vSum += kv.Value.vSize; iSum += kv.Value.iSize;
        }
        if (vSum != _v.used) { why = $"vertex used {_v.used} != live sum {vSum}"; return false; }
        if (iSum != _i.used) { why = $"index used {_i.used} != live sum {iSum}"; return false; }
        return CheckSpace("vertex", _v, vLive, out why) && CheckSpace("index", _i, iLive, out why);
    }

    static bool CheckSpace(string name, Space s, List<Block> live, out string why)
    {
        why = null;
        var all = new List<Block>(live);
        uint freeSum = 0, fencedSum = 0;
        for (int k = 0; k < s.free.Count; k++)
        {
            var b = s.free[k];
            freeSum += b.size; all.Add(b);
            if (b.size == 0) { why = $"{name}: empty free block"; return false; }
            if (k > 0 && s.free[k - 1].start + s.free[k - 1].size >= b.start)
            { why = $"{name}: free blocks overlap or touch at {b.start}"; return false; }
        }
        foreach (var f in s.fenced) { fencedSum += f.size; all.Add(new Block { start = f.start, size = f.size }); }
        if (s.used + freeSum + fencedSum != s.capacity)
        { why = $"{name}: used {s.used} + free {freeSum} + fenced {fencedSum} != capacity {s.capacity}"; return false; }
        all.Sort((a, b) => a.start.CompareTo(b.start));
        uint end = 0;
        foreach (var b in all)
        {
            if (b.start < end) { why = $"{name}: overlap at {b.start}"; return false; }
            end = b.start + b.size;
        }
        if (end > s.capacity) { why = $"{name}: block past capacity"; return false; }
        return true;
    }
}
