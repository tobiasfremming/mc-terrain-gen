using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

// Shared GPU geometry for every terrain chunk: one vertex buffer (40-byte
// records, Raw so the vertex shader can pull them with ByteAddressBuffer) and
// one index buffer, carved into per-chunk ranges by TerrainArenaAllocator.
//
// Growth: when an allocation fails both buffers double (up to
// SystemInfo.maxGraphicsBufferSize), contents are copied on the GPU, and the old
// buffers are RETIRED, not disposed: frames in flight and readbacks issued
// before the swap may still read them. They are disposed once FenceFrames have
// passed and no readback is outstanding.
public sealed class TerrainArena : IDisposable
{
    public const long InitialVertexBytes = 128L << 20, InitialIndexBytes = 48L << 20; // 3,355,392 verts, 12,582,912 indices
    public const int VertexStride = 40;

    // vertices/indices may be null when only one space was replaced. epoch: the arena
    // epoch the buffers belonged to; readbacks of epochs <= it may still read them.
    struct Retired { public GraphicsBuffer vertices, indices; public int frame, epoch; }

    readonly ComputeShader _compute;
    readonly int _kCopy;
    readonly List<Retired> _retired = new List<Retired>();
    TerrainArenaAllocator _alloc;
    readonly Dictionary<int, int> _readbacks = new Dictionary<int, int>(); // epoch -> outstanding
    bool _loggedGrow, _loggedFull;

    // Incremented on every growth. Vertices/Indices are replaced when it changes.
    public int Epoch { get; private set; }
    public bool IsValid { get; private set; }
    public GraphicsBuffer Vertices { get; private set; }
    public GraphicsBuffer Indices { get; private set; }
    internal TerrainArenaAllocator Allocator => _alloc;
    internal int RetiredCount => _retired.Count;
    // Tests: edit-mode Time.frameCount does not advance on its own.
    internal Func<int> FrameSource = () => Time.frameCount;

    public TerrainArena(ComputeShader arenaCompute)
    {
        _compute = arenaCompute;
        if (arenaCompute == null || !SystemInfo.supportsComputeShaders) return;
        _kCopy = arenaCompute.FindKernel("CSArenaCopy");

        uint vCap = ClampVertexCap((ulong)(InitialVertexBytes / VertexStride));
        uint iCap = ClampIndexCap((ulong)(InitialIndexBytes / 4));
        try
        {
            Vertices = MakeVertexBuffer(vCap);
            Indices = MakeIndexBuffer(iCap);
        }
        catch (Exception e)
        {
            Debug.LogError("TerrainArena: buffer creation failed: " + e.Message);
            DisposeBuffers(Vertices, Indices);
            Vertices = Indices = null;
            return;
        }
        _alloc = new TerrainArenaAllocator(vCap, iCap);
        IsValid = true;
    }

    // Capacities are whole allocator blocks and never exceed maxGraphicsBufferSize.
    static uint ClampVertexCap(ulong verts)
    {
        ulong max = (ulong)SystemInfo.maxGraphicsBufferSize / VertexStride;
        if (verts > max) verts = max;
        if (verts > uint.MaxValue / 2) verts = uint.MaxValue / 2;
        return (uint)(verts / TerrainArenaAllocator.VertexGranularity * TerrainArenaAllocator.VertexGranularity);
    }

    static uint ClampIndexCap(ulong idx)
    {
        ulong max = (ulong)SystemInfo.maxGraphicsBufferSize / 4;
        if (idx > max) idx = max;
        if (idx > uint.MaxValue / 2) idx = uint.MaxValue / 2;
        return (uint)(idx / TerrainArenaAllocator.IndexGranularity * TerrainArenaAllocator.IndexGranularity);
    }

    // Raw: D3D11 forbids Raw together with Structured, so the vertex shader reads
    // 10 words per vertex from a ByteAddressBuffer.
    static GraphicsBuffer MakeVertexBuffer(uint vertexCapacity) =>
        new GraphicsBuffer(GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopySource | GraphicsBuffer.Target.CopyDestination,
            (int)(vertexCapacity * (VertexStride / 4)), 4);

    static GraphicsBuffer MakeIndexBuffer(uint indexCapacity) =>
        new GraphicsBuffer(GraphicsBuffer.Target.Index | GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopySource | GraphicsBuffer.Target.CopyDestination,
            (int)indexCapacity, 4);

    public bool TryAllocate(uint v, uint n, out ArenaRange r)
    {
        r = default;
        if (!IsValid) return false;
        if (v == 0 || n == 0) return false;
        // A request above what the buffers can ever hold: fail fast, never grow.
        if (TerrainArenaAllocator.RoundedVertices(v) > ClampVertexCap(ulong.MaxValue)
            || TerrainArenaAllocator.RoundedIndices(n) > ClampIndexCap(ulong.MaxValue))
        {
            Debug.LogError($"TerrainArena: request of {v} verts / {n} indices can never fit (buffer size cap).");
            return false;
        }
        if (_alloc.TryAllocate(v, n, out r)) return true;
        // Would fit once the fenced frees expire: do not grow, the caller retries.
        if (_alloc.FitsAfterReclaim(v, n)) return false;
        while (Grow())
            if (_alloc.TryAllocate(v, n, out r)) return true;
        if (!_loggedFull)
        {
            _loggedFull = true;
            Debug.LogError($"TerrainArena full at the buffer size cap: vertices {_alloc.UsedVertices}/{_alloc.VertexCapacity}, " +
                           $"indices {_alloc.UsedIndices}/{_alloc.IndexCapacity}, live {_alloc.LiveCount}, fenced {_alloc.FencedCount}; " +
                           $"request {v} verts / {n} indices.");
        }
        r = default;
        return false;
    }

    public void Free(in ArenaRange r)
    {
        if (!IsValid) return;
        _alloc.Free(in r, FrameSource());
    }

    public void BeginFrame()
    {
        if (!IsValid) return;
        int frame = FrameSource();
        _alloc.Reclaim(frame);
        for (int i = _retired.Count - 1; i >= 0; i--)
        {
            var rt = _retired[i];
            if (rt.frame > frame - TerrainArenaAllocator.FenceFrames) continue;
            if (OutstandingUpTo(rt.epoch) > 0) continue;
            DisposeBuffers(rt.vertices, rt.indices);
            _retired.RemoveAt(i);
        }
    }

    int OutstandingUpTo(int epoch)
    {
        int sum = 0;
        foreach (var kv in _readbacks) if (kv.Key <= epoch) sum += kv.Value;
        return sum;
    }

    // Returns the token (the current Epoch) to hand back to ReadbackDone. Call it
    // right after reading arena.Vertices/Indices for the readback.
    public int ReadbackIssued()
    {
        _readbacks.TryGetValue(Epoch, out int c);
        _readbacks[Epoch] = c + 1;
        return Epoch;
    }

    public void ReadbackDone(int token)
    {
        if (!_readbacks.TryGetValue(token, out int c)) return;
        if (c <= 1) _readbacks.Remove(token); else _readbacks[token] = c - 1;
    }

    public void Reset()
    {
        if (!IsValid) return;
        _alloc.Reset(FrameSource());
    }

    // Doubles whichever space is below its cap; a space already at its cap is not touched.
    bool Grow()
    {
        uint oldV = _alloc.VertexCapacity, oldI = _alloc.IndexCapacity;
        uint newV = Math.Max(oldV, ClampVertexCap((ulong)oldV * 2)), newI = Math.Max(oldI, ClampIndexCap((ulong)oldI * 2));
        bool growV = newV > oldV, growI = newI > oldI;
        if (!growV && !growI) return false;

        GraphicsBuffer nv = null, ni = null;
        try
        {
            if (growV) nv = MakeVertexBuffer(newV);
            if (growI) ni = MakeIndexBuffer(newI);
        }
        catch (Exception e)
        {
            Debug.LogError("TerrainArena: grow failed to allocate: " + e.Message);
            DisposeBuffers(nv, ni);
            return false;
        }

        if (growV) CopyWords(Vertices, nv, oldV * (VertexStride / 4));
        if (growI) CopyWords(Indices, ni, oldI);

        _retired.Add(new Retired
        {
            vertices = growV ? Vertices : null, indices = growI ? Indices : null,
            frame = FrameSource(), epoch = Epoch
        });
        if (growV) Vertices = nv;
        if (growI) Indices = ni;
        Epoch++;
        _alloc.Grow(newV, newI);
        if (!_loggedGrow)
        {
            _loggedGrow = true;
            Debug.Log($"TerrainArena grew: {oldV} -> {newV} vertices, {oldI} -> {newI} indices.");
        }
        return true;
    }

    // Contents are copied from the old buffer (the whole old extent), in pieces of
    // at most 65535 groups.
    void CopyWords(GraphicsBuffer src, GraphicsBuffer dst, uint words)
    {
        const uint groupSize = 64, maxGroups = 65535, pieceWords = groupSize * maxGroups;
        _compute.SetBuffer(_kCopy, "_Src", src);
        _compute.SetBuffer(_kCopy, "_Dst", dst);
        for (uint offset = 0; offset < words; offset += pieceWords)
        {
            uint n = Math.Min(pieceWords, words - offset);
            _compute.SetInt("_CopyWords", (int)n);
            _compute.SetInt("_CopyWordOffset", (int)offset);
            _compute.Dispatch(_kCopy, (int)((n + groupSize - 1) / groupSize), 1, 1);
        }
    }

    static void DisposeBuffers(GraphicsBuffer v, GraphicsBuffer i)
    {
        v?.Dispose(); i?.Dispose();
    }

    public void Dispose()
    {
        DisposeBuffers(Vertices, Indices);
        Vertices = Indices = null;
        foreach (var r in _retired) DisposeBuffers(r.vertices, r.indices);
        _retired.Clear();
        IsValid = false;
    }
}
