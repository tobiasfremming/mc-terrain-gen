using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using UnityEngine;

// Computes one wind grid at a time on its own thread, newest request first: the runtime (WindSystem) and the Wind Maps window share it.
// A dedicated Thread, not Task.Run: long-lived pool tasks crash Unity's Mono. No Unity externs in here.
public sealed class WindWorker : IDisposable
{
    public struct Request
    {
        public WindModel model;
        public WindLayer layer;
        public double x0, z0, cell;   // map metres of the south-west corner
        public int nx, nz;
        public double time;
        public float height;          // m above the ground
        public WindTerms terms;
        public bool longTerm;         // also the long-term wind (local layer only)
        public int terrainRevision;   // raised when tiles were invalidated, so the grid is fetched again
        public double originX, originZ;   // the asker's scene origin on the map; only handed back
        public int forecastWork;      // extra pieces of work on the forecast in this update (0: at the clock's own pace)
        public WindMapPaint paint;
        public WindWorldState given;      // draw this moment instead of working one out (not written to; keep it still meanwhile)

        public bool SameGrid(in Request o) => model == o.model && layer == o.layer && x0 == o.x0 && z0 == o.z0 && cell == o.cell && nx == o.nx && nz == o.nz && terrainRevision == o.terrainRevision;
    }

    public sealed class Result
    {
        public Request req;
        public WindWorldState state;
        public WindSample[] samples;
        public Vector2[] longTerm;   // x strong, y mean; null unless asked for
        public Color32[] pixels;     // the picture, row 0 = south; only current when req.paint.scale > 0
        public WeatherForecast forecast;   // the hours ahead; goes on filling
        public float gridMs, windMs, weatherMs; // fetching (baking) the terrain cells / the wind itself, weather included / the weather alone
    }

    readonly object gate = new object();
    readonly Stack<Result> pool = new Stack<Result>();
    readonly Thread thread;
    Request pending;
    bool has, busy, quit;
    Result done;
    Exception error;

    public WindWorker()
    {
        thread = new Thread(Loop) { IsBackground = true, Name = "Wind", Priority = System.Threading.ThreadPriority.BelowNormal };
        thread.Start();
    }

    public bool Idle { get { lock (gate) return !has && !busy && done == null; } }

    // Replaces a request that has not started yet.
    public void Post(in Request r)
    {
        lock (gate) { pending = r; has = true; Monitor.Pulse(gate); }
    }

    // The newest finished grid, once. Throws what the worker threw.
    public bool TryTake(out Result r)
    {
        lock (gate)
        {
            if (error != null) { var e = error; error = null; throw new InvalidOperationException("Wind worker: " + e.Message, e); }
            r = done; done = null;
            return r != null;
        }
    }

    // Hands back a result nobody reads any more, so its arrays are used again.
    public void Recycle(Result r)
    {
        if (r == null) return;
        lock (gate) if (pool.Count < 4) pool.Push(r);
    }

    public void Dispose()
    {
        lock (gate) { quit = true; has = false; Monitor.Pulse(gate); }   // a running bake finishes on its own; nobody takes its result
    }

    void Loop()
    {
        var sw2 = new Stopwatch(); WindGrid grid = null; WeatherRun weather = null; WindLevels levels = null; Request last = default;
        while (true)
        {
            Request q; Result r;
            lock (gate)
            {
                busy = false;
                while (!has && !quit) Monitor.Wait(gate);
                if (quit) return;
                q = pending; has = false; busy = true;
                pending = default;
                r = pool.Count > 0 ? pool.Pop() : new Result();
            }
            try
            {
                var sw = Stopwatch.StartNew();
                if (grid == null || !q.SameGrid(last)) grid = new WindGrid(q.model, q.layer, q.x0, q.z0, q.cell, q.nx, q.nz);
                if (weather == null || last.model != q.model) weather = new WeatherRun(q.model);
                if (levels == null || last.model != q.model) levels = new WindLevels(q.model);
                last = q;
                r.gridMs = (float)sw.Elapsed.TotalMilliseconds; sw.Restart();
                if (r.state == null || r.state.w != q.model.world.w || r.state.h != q.model.world.h) r.state = q.model.NewState();
                if (r.samples == null || r.samples.Length != q.nx * q.nz) r.samples = new WindSample[q.nx * q.nz];
                r.forecast = null;
                if (q.given == null)
                {
                    q.model.world.Evaluate(q.time, r.state, q.terms);
                    r.state.weather ??= r.state.NewWeather();
                    sw2.Restart(); weather.Advance(q.time, r.state.weather, q.forecastWork); r.weatherMs = (float)sw2.Elapsed.TotalMilliseconds;
                    r.forecast = weather.forecast;
                    levels.Advance(r.state, q.x0 + 0.5 * q.nx * q.cell, q.z0 + 0.5 * q.nz * q.cell, q.layer, q.terms);
                }
                grid.Compose(q.given ?? r.state, q.height, r.samples, q.terms);
                r.windMs = (float)sw.Elapsed.TotalMilliseconds;
                r.longTerm = null;
                if (q.longTerm && q.layer == WindLayer.Local)
                {
                    q.model.Prewarm(q.x0, q.z0, q.x0 + q.nx * q.cell, q.z0 + q.nz * q.cell, WindLayer.Local, true);
                    r.longTerm = new Vector2[q.nx * q.nz];
                    for (int j = 0; j < q.nz; j++)
                        for (int i = 0; i < q.nx; i++) r.longTerm[j * q.nx + i] = q.model.LongTermWind(q.x0 + (i + 0.5) * q.cell, q.z0 + (j + 0.5) * q.cell);
                }
                r.req = q;
                if (q.paint.scale > 0)
                {
                    int k = q.paint.scale, count = q.nx * k * q.nz * k;
                    if (r.pixels == null || r.pixels.Length != count) r.pixels = new Color32[count];
                    var view = r.longTerm == null && (q.paint.view == WindMapView.StrongWind || q.paint.view == WindMapView.TreeSuitability) ? WindMapView.Speed : q.paint.view;
                    WindMapPainter.Paint(r, view, k, r.pixels, q.paint.maxWind, q.paint.softness);
                    if (q.paint.arrowSpacing > 0) WindMapPainter.Arrows(r, k, r.pixels, q.paint.arrowSpacing, q.paint.arrowFull);
                }
                lock (gate) { if (done != null && pool.Count < 4) pool.Push(done); done = r; }
            }
            catch (Exception e) { grid = null; weather = null; levels = null; last = default; lock (gate) error = e; }
        }
    }
}
