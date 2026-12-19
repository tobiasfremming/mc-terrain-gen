using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

// Column links on the GPU and an ordered, asynchronous CPU copy of the sim's column data (perf Task 6).
// Link runs CSLink (Shaders/Water/Field/WaterColumns.compute), the GPU mirror of WaterColumns.Link, over a rect of the
// sim's own buffers. Request packs a rect of the sim's Floor/Ceil/Flags/Links/Manning (and a raw-count buffer) with
// CSPackMirror into a pooled staging buffer and reads it back with AsyncGPUReadback. Requests are applied to the
// WaterGrid strictly in the order they were made (a FIFO), so where two requests overlap the later one wins, exactly as
// the GPU state does. Unpack writes Links over the whole rect, and Floor/Ceil/Flags/Manning (and RawCounts when a raw
// buffer was given) only inside `owned`, which may be empty: the CPU already holds those where it built them itself.
// WaterColumns.Link stays the CPU oracle the tests compare against.
public sealed class WaterColumnsMirror : IDisposable
{
    // uints per column: floor[L], ceil[L], flags[L], links[L], manning, raw (L = WaterColumns.Layers; CSPackMirror's
    // WF_MIRROR_STRIDE)
    public const int Stride = 4 * WaterColumns.Layers + 2;

    readonly ComputeShader _cs;
    readonly int _kLink = -1, _kPack = -1;
    public bool Available { get; }

    struct Req
    {
        public AsyncGPUReadbackRequest rb;
        public ComputeBuffer buf;   // null: an empty rect, nothing to read
        public RectInt rect, owned;
        public bool raw;
        public int tag;
    }
    readonly Queue<Req> _fifo = new Queue<Req>();
    readonly List<ComputeBuffer> _free = new List<ComputeBuffer>();
    ComputeBuffer _dummyRaw;
    uint[] _sync;   // fallback copy when a readback reports an error

    public int Pending => _fifo.Count;

    public WaterColumnsMirror(ComputeShader columns)
    {
        _cs = columns;
        if (columns != null && columns.HasKernel("CSLink") && columns.HasKernel("CSPackMirror"))
        {
            _kLink = columns.FindKernel("CSLink");
            _kPack = columns.FindKernel("CSPackMirror");
            Available = true;
        }
    }

    static RectInt Clamp(RectInt r, int n)
    {
        int x0 = Mathf.Max(0, r.x), y0 = Mathf.Max(0, r.y), x1 = Mathf.Min(n, r.xMax), y1 = Mathf.Min(n, r.yMax);
        return new RectInt(x0, y0, Mathf.Max(0, x1 - x0), Mathf.Max(0, y1 - y0));
    }

    void SetRect(int n, RectInt r)
    {
        _cs.SetInt("_GridN", n);
        _cs.SetInt("_RI0", r.x); _cs.SetInt("_RJ0", r.y);
        _cs.SetInt("_RW", r.width); _cs.SetInt("_RH", r.height);
    }

    // CSLink over the rect (clamped to the grid): the sim's Links from its Floor/Ceil/Flags; 0xffffffff for invalid cells.
    public void Link(WaterFieldSim sim, RectInt rect)
    {
        if (!Available || sim == null) return;
        var r = Clamp(rect, sim.Grid.N);
        if (r.width <= 0 || r.height <= 0) return;
        SetRect(sim.Grid.N, r);
        _cs.SetFloat("_MinGap", WaterColumns.MinGap);
        _cs.SetFloat("_StepUp", WaterColumns.StepUp);
        _cs.SetBuffer(_kLink, "_Floor", sim.FloorBuffer);
        _cs.SetBuffer(_kLink, "_Ceil", sim.CeilBuffer);
        _cs.SetBuffer(_kLink, "_Flags", sim.FlagsBuffer);
        _cs.SetBuffer(_kLink, "_Links", sim.LinksBuffer);
        _cs.Dispatch(_kLink, (r.width + 7) / 8, (r.height + 7) / 8, 1);
    }

    // Packs the rect (clamped) of the sim's column data into a staging buffer and starts its readback. raw: the per-column
    // raw interval counts (N x N ints), or null. owned: where Floor/Ceil/Flags/Manning (and RawCounts) are taken over.
    public void Request(WaterFieldSim sim, ComputeBuffer raw, RectInt rect, RectInt owned, int tag)
    {
        if (!Available || sim == null) throw new InvalidOperationException("WaterColumnsMirror: kernels missing");
        int n = sim.Grid.N;
        var r = Clamp(rect, n);
        var q = new Req { rect = r, owned = owned, raw = raw != null, tag = tag };
        int count = r.width * r.height * Stride;
        if (count > 0)
        {
            q.buf = Take(count);
            if (raw == null)
            {
                _dummyRaw ??= new ComputeBuffer(1, 4);
                raw = _dummyRaw;
            }
            SetRect(n, r);
            _cs.SetInt("_HasRaw", q.raw ? 1 : 0);
            _cs.SetBuffer(_kPack, "_Floor", sim.FloorBuffer);
            _cs.SetBuffer(_kPack, "_Ceil", sim.CeilBuffer);
            _cs.SetBuffer(_kPack, "_Flags", sim.FlagsBuffer);
            _cs.SetBuffer(_kPack, "_Links", sim.LinksBuffer);
            _cs.SetBuffer(_kPack, "_Manning", sim.ManningBuffer);
            _cs.SetBuffer(_kPack, "_Raw", raw);
            _cs.SetBuffer(_kPack, "_Mirror", q.buf);
            _cs.Dispatch(_kPack, (r.width + 7) / 8, (r.height + 7) / 8, 1);
            q.rb = AsyncGPUReadback.Request(q.buf, count * sizeof(uint), 0);
        }
        _fifo.Enqueue(q);
    }

    ComputeBuffer Take(int count)
    {
        int best = -1;
        for (int k = 0; k < _free.Count; k++)
            if (_free[k].count >= count && (best < 0 || _free[k].count < _free[best].count)) best = k;
        if (best < 0) return new ComputeBuffer(count, sizeof(uint));
        var b = _free[best];
        _free.RemoveAt(best);
        return b;
    }

    // Tests: a request whose tag this returns true for throws while it is applied (WaterFieldTests.MirrorFailure_*).
    internal Func<int, bool> FailApplyForTests;

    // Applies the oldest request if its readback is done; false (nothing applied) otherwise or when none is pending.
    // An exception while applying is logged; the request is still consumed (use the overload to handle it).
    public bool TryApplyNext(WaterGrid g, out int tag)
    {
        bool any = TryApplyNext(g, out tag, out Exception e);
        if (e != null) Debug.LogException(e);
        return any;
    }

    // As above; error: the exception applying the request threw (the request is consumed, its tag returned, the CPU
    // grid may hold part of it), else null.
    public bool TryApplyNext(WaterGrid g, out int tag, out Exception error)
    {
        tag = -1; error = null;
        if (_fifo.Count == 0) return false;
        var h = _fifo.Peek();
        if (h.buf != null && !h.rb.done)
        {
            h.rb.Update();   // a synchronous caller (EditMode tests, loading loops) has no frame to advance it
            if (!h.rb.done) return false;
        }
        _fifo.Dequeue();
        tag = h.tag;
        error = TryApply(g, h);
        return true;
    }

    // Waits for and applies every pending request, in order; their tags go to `tags` (may be null). A request that
    // throws is still consumed and its tag still listed; the exception goes to onError (tag, exception), else the log.
    public void ApplyAllNow(WaterGrid g, List<int> tags, Action<int, Exception> onError = null)
    {
        while (_fifo.Count > 0)
        {
            var h = _fifo.Peek();
            if (h.buf != null && !h.rb.done) h.rb.WaitForCompletion();
            _fifo.Dequeue();
            var e = TryApply(g, h);
            tags?.Add(h.tag);
            if (e == null) continue;
            if (onError != null) onError(h.tag, e); else Debug.LogException(e);
        }
    }

    Exception TryApply(WaterGrid g, Req h)
    {
        try { Apply(g, h); return null; }
        catch (Exception e) { return e; }
    }

    void Apply(WaterGrid g, Req h)
    {
        if (h.buf == null) return;
        var r = h.rect;
        int count = r.width * r.height * Stride;
        try
        {
            if (FailApplyForTests != null && FailApplyForTests(h.tag))
                throw new InvalidOperationException($"[WaterColumnsMirror] injected apply failure, tag {h.tag}");
            if (h.rb.hasError)
            {
                // the readback failed: the staging buffer still holds the packed data, copy it the slow way
                Debug.LogWarning("[WaterColumnsMirror] async readback failed; copying synchronously");
                if (_sync == null || _sync.Length < count) _sync = new uint[count];
                h.buf.GetData(_sync, 0, 0, count);
                Unpack(g, h, new NativeArray<uint>(_sync, Allocator.Temp));
                return;
            }
            Unpack(g, h, h.rb.GetData<uint>());
        }
        finally { _free.Add(h.buf); }
    }

    static void Unpack(WaterGrid g, Req h, NativeArray<uint> d)
    {
        var r = h.rect; var o = h.owned;
        int L = WaterColumns.Layers, n = g.N;
        for (int j = r.y; j < r.yMax; j++)
        {
            bool rowOwned = j >= o.y && j < o.yMax;
            for (int i = r.x; i < r.xMax; i++)
            {
                int s = ((j - r.y) * r.width + (i - r.x)) * Stride, dst = (j * n + i) * L;
                for (int l = 0; l < L; l++) g.Links[dst + l] = d[s + 3 * L + l];
                if (!rowOwned || i < o.x || i >= o.xMax) continue;
                for (int l = 0; l < L; l++)
                {
                    g.Floor[dst + l] = BitConverter.Int32BitsToSingle((int)d[s + l]);
                    g.Ceil[dst + l] = BitConverter.Int32BitsToSingle((int)d[s + L + l]);
                    g.Flags[dst + l] = d[s + 2 * L + l];
                }
                g.Manning[j * n + i] = BitConverter.Int32BitsToSingle((int)d[s + 4 * L]);
                if (h.raw) g.RawCounts[j * n + i] = (int)d[s + 4 * L + 1];
            }
        }
    }

    public void Dispose()
    {
        while (_fifo.Count > 0)
        {
            var h = _fifo.Dequeue();
            if (h.buf == null) continue;
            if (!h.rb.done) h.rb.WaitForCompletion();
            h.buf.Release();
        }
        foreach (var b in _free) b.Release();
        _free.Clear();
        _dummyRaw?.Release(); _dummyRaw = null;
    }
}
