using System;
using System.Threading;

// Works a map of site conditions out on threads of its own (the thread pool has crashed Mono in this project). Row 0 is the south.
public sealed class SiteMapJob
{
    public readonly int w, h; public readonly double x0, z0, cell; public readonly SiteConditions[] sites; public Exception Fault => _fault;
    readonly Thread[] _threads; readonly SiteModel _model; int _next = -1, _rows; volatile bool _stop; Exception _fault;

    public SiteMapJob(SiteModel model, double x0, double z0, double cell, int w, int h, int threads = 0)
    {
        _model = model; this.x0 = x0; this.z0 = z0; this.cell = cell; this.w = w; this.h = h; sites = new SiteConditions[w * h]; if (threads <= 0) threads = Math.Max(1, Math.Min(6, Environment.ProcessorCount / 2));
        _threads = new Thread[threads]; for (int i = 0; i < threads; i++) { _threads[i] = new Thread(Work) { IsBackground = true, Name = "Site map", Priority = ThreadPriority.BelowNormal }; _threads[i].Start(); }
    }

    void Work()
    {
        try
        {
            for (int j; !_stop && (j = Interlocked.Increment(ref _next)) < h;) { for (int i = 0; i < w && !_stop; i++) sites[j * w + i] = _model.At(x0 + (i + 0.5) * cell, z0 + (j + 0.5) * cell); Interlocked.Increment(ref _rows); }
        }
        catch (Exception e) { Interlocked.CompareExchange(ref _fault, e, null); _stop = true; }
    }

    public float Progress => (float)Volatile.Read(ref _rows) / h;
    public bool Ended { get { foreach (var t in _threads) if (t.IsAlive) return false; return true; } }
    public bool Whole => Ended && _fault == null && Volatile.Read(ref _rows) >= h;
    public void Stop() { _stop = true; foreach (var t in _threads) t.Join(); }
}
