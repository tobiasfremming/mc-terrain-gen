using System.Collections;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// Cave lakes that fill their basins (water, caves round 2). A cave basin is not a heightfield (overhangs, tunnels
// under the floor, wall detail, the stream grooves), so the water is flooded in 3D: the carved density (positive =
// solid) is sampled lazily on a lattice in a box about the basin (horizontal spacing `cell`, vertical `layer`), and
// the air points below a level are flooded 6-connected from the basin bottom under the seed. The water LEAKS when
// the flood reaches the box's sides or bottom (a tunnel or shaft leaving the basin below the level); then the level
// is bisected down to the highest layer that holds, and set just under the spill. The surface outline is the
// flooded columns at the top layer, extended in 2D over the shallow shore (air just under the surface, at most
// `shoreReach` m) so the water meets the rock; WaterSystem's footprint mesh adds a cell under the rock.
//
// Everything runs on a worker thread (Pour is thread-safe given a thread-safe field); WaterCaveLakeQueue schedules
// pours nearest the viewer first and applies results on the main thread under a time budget. Flat frames (up = Y).
public static class WaterCaveLakes
{
    public struct Request
    {
        public Vector3 seed;        // over the basin (x, z); y unused
        public float targetLevel;   // the design water level (e.g. the cavern's floor - 0.4); never exceeded
        public float depthBelow;    // how far under the design level the basin may go (m); 0: 12
        public float boxSize;       // lattice box side (m): the basin plus a margin
        public float cell;          // horizontal lattice spacing (m)
        public float layer;         // vertical lattice spacing (m); 0: cell
        public float shoreReach;    // the 2D shore extension's reach (m); 0: 6
        public float airTop;        // unused (kept for callers of the heightfield version)
        public float fineCell;      // unused
        public WaterPreset preset;
        public float darkness;      // WaterBodyDesc.darkness (1: no sky)
        public float rocksPer100m2; // rocks in the water's shallows (< 1.8 m deep) per 100 m^2 of water; 0: none
    }

    public sealed class Result
    {
        public bool ok;
        public WaterBodyDesc desc;
        public bool spilled;        // the design level leaked: the level was lowered to the spill
        public bool excluded;       // no lake can stand here (no air under the design level, or the basin drains): no water, not an error
        public bool covered;        // (with excluded) not poured: the seed lies in a lake already poured at its level (WaterCaveLakeQueue)
        public int attempts;
        public long allocBytes;
        public List<Vector4> rocks;
        // diagnostics: the seed column used (its top and the bottom of its air), and where the last leaking flood
        // left the box (bottom: through the lattice bottom, else a side)
        public Vector3 seedTop, leakAt;
        public float seedBottomY;
        public bool leakBottom; // rocks in the shallows (xyz: the bed + 0.4 size, as HydrologyAsset.RockData; w: size)     // managed bytes this pour allocated on its thread (the field's sampling included)        // lattice depths tried (the basin deeper than depthBelow: deeper)
        public int samples;
        public long ms;
        public string why;
    }

    const float kShoreProbe = 0.05f;

    public static Result Pour(DensityField field, Request q, System.Func<bool> cancelled = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var r = new Result();
        long a0 = System.GC.GetAllocatedBytesForCurrentThread();
        try { PourCore(field, q, r, cancelled); }
        catch (System.Exception e) { r.ok = false; r.why = "exception: " + e.Message; }
        r.ms = watch.ElapsedMilliseconds;
        r.allocBytes = System.GC.GetAllocatedBytesForCurrentThread() - a0;
        return r;
    }

    // Pooled lattice buffers (the great caverns' are megabytes: allocating them per lake made the GC stop the world).
    static System.Buffers.ArrayPool<byte> s_bytes => WaterPools.Bytes;
    static System.Buffers.ArrayPool<int> s_ints => WaterPools.Ints;

    static void PourCore(DensityField field, Request q, Result r, System.Func<bool> cancelled)
    {
        float depth0 = q.depthBelow > 0f ? q.depthBelow : 12f;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            r.attempts = attempt + 1;
            if (Lattice(field, q, r, cancelled, depth0 * (1 + attempt), attempt == 2)) return;
        }
    }

    // One lattice depth; false: the flood reached the lattice bottom (the basin is deeper), try deeper.
    static bool Lattice(DensityField field, Request q, Result r, System.Func<bool> cancelled, float depth, bool last)
    {
        var buf = new Buffers();
        try { return LatticeCore(field, q, r, cancelled, depth, last, buf); }
        finally
        {
            if (buf.state != null) s_bytes.Return(buf.state);
            if (buf.stamp != null) s_ints.Return(buf.stamp);
            if (buf.stack != null) s_ints.Return(buf.stack);
            if (buf.queue != null) s_ints.Return(buf.queue);
            if (buf.dist != null) s_ints.Return(buf.dist);
            if (buf.probe != null) s_bytes.Return(buf.probe);
        }
    }

    sealed class Buffers { public byte[] state, probe; public int[] stamp, stack, queue, dist; }

    static bool LatticeCore(DensityField field, Request q, Result r, System.Func<bool> cancelled, float depth, bool last, Buffers buf)
    {
        float h = Mathf.Max(0.1f, q.cell), v = q.layer > 0f ? q.layer : h;
        int half = Mathf.Max(2, Mathf.CeilToInt(0.5f * q.boxSize / h));
        int n = 2 * half + 1;
        int nk = Mathf.Max(2, Mathf.CeilToInt(depth / v));
        int layers = nk + 1;
        float x0 = q.seed.x - half * h, z0 = q.seed.z - half * h;
        // layer k at targetLevel - (nk - k + 0.5) v: the top layer just under the design level
        float Y(int k) => q.targetLevel - (nk - k + 0.5f) * v;
        int total = n * n * layers;
        var state = buf.state = s_bytes.Rent(total);   // 0 unsampled, 1 air, 2 solid
        System.Array.Clear(state, 0, total);
        int Idx(int i, int j, int k) => (k * n + j) * n + i;
        bool Air(int i, int j, int k)
        {
            int id = Idx(i, j, k);
            byte s = state[id];
            if (s == 0)
            {
                r.samples++;
                s = field.Sample(new Vector3(x0 + i * h, Y(k), z0 + j * h), 0f) < 0f ? (byte)1 : (byte)2;
                state[id] = s;
            }
            return s == 1;
        }

        // the seed: the column nearest the centre with air just under the design level, then down its air
        int si = -1, sj = -1;
        int reach = Mathf.Min(half - 1, Mathf.CeilToInt(Mathf.Max(3f, 0.25f * q.boxSize) / h));
        for (int rr = 0; rr <= reach && si < 0; rr++)
        {
            float best = float.MaxValue;
            for (int dj = -rr; dj <= rr; dj++)
                for (int di = -rr; di <= rr; di++)
                {
                    if (Mathf.Max(Mathf.Abs(di), Mathf.Abs(dj)) != rr) continue;
                    if (!Air(half + di, half + dj, nk)) continue;
                    float d = di * di + dj * dj;
                    if (d < best) { best = d; si = half + di; sj = half + dj; }
                }
        }
        if (si < 0) { r.excluded = true; r.why = $"no air under the design level within {reach * h:F0} m of the seed (no basin there: the floor is above the level)"; return true; }
        int sk = nk;
        while (sk > 0 && Air(si, sj, sk - 1)) sk--;

        var stamp = buf.stamp = s_ints.Rent(total);
        System.Array.Clear(stamp, 0, total);
        int pass = 0;
        bool bottom = false;
        var stack = buf.stack = s_ints.Rent(total);   // each point is pushed at most once per flood
        int sp = 0;
        // flood the air at layers <= top from the seed; true when it leaks (box side or bottom reached)
        bool Leaks(int top)
        {
            bool l = Flood(top, out bool atBottom);
            if (atBottom) bottom = true;
            return l;
        }
        int leakId = -1;
        bool Flood(int top, out bool atBottom)
        {
            atBottom = false;
            pass++;
            sp = 0;
            int s0 = Idx(si, sj, sk);
            stamp[s0] = pass;
            stack[sp++] = s0;
            while (sp > 0)
            {
                int id = stack[--sp];
                int i = id % n, j = (id / n) % n, k = id / (n * n);
                if (k == 0) { atBottom = true; leakId = id; return true; }
                if (i == 0 || j == 0 || i == n - 1 || j == n - 1) { leakId = id; return true; }
                if (cancelled != null && (r.samples & 4095) == 0 && cancelled()) throw new System.OperationCanceledException();
                Try(i - 1, j, k); Try(i + 1, j, k); Try(i, j - 1, k); Try(i, j + 1, k); Try(i, j, k - 1);
                if (k < top) Try(i, j, k + 1);
            }
            return false;

            void Try(int i, int j, int k)
            {
                int id = Idx(i, j, k);
                if (stamp[id] == pass || !Air(i, j, k)) return;
                stamp[id] = pass;
                stack[sp++] = id;
            }
        }

        int kTop = nk;
        float level = q.targetLevel;
        r.seedTop = new Vector3(x0 + si * h, Y(nk), z0 + sj * h);
        r.seedBottomY = Y(sk);
        if (sk == 0 && !last) return false;
        if (Leaks(nk))
        {
            if (bottom && !last) return false;
            if (Leaks(sk))
            {
                int li = leakId % n, lj = (leakId / n) % n, lk = leakId / (n * n);
                r.leakAt = new Vector3(x0 + li * h, Y(lk), z0 + lj * h);
                r.leakBottom = lk == 0;
                r.excluded = true;
                r.why = $"the basin drains: the flood from the seed column {r.seedTop} (air down to y {r.seedBottomY:F2}, {r.attempts} lattice depth(s)) " +
                        $"leaves the box at {r.leakAt} ({(r.leakBottom ? "through the bottom" : "a side")}) at its lowest level";
                return true;
            }
            int lo = sk, hi = nk;
            while (hi - lo > 1) { int mid = (lo + hi) / 2; if (Leaks(mid)) hi = mid; else lo = mid; }
            kTop = lo;
            level = Y(lo) + 0.45f * v;
            r.spilled = true;
            if (bottom && !last) return false;
            Leaks(lo);   // leave the stamps of the holding flood
        }

        // rocks in the shallows: hashed flooded columns, seated on the bed under them (the lowest flooded point)
        if (q.rocksPer100m2 > 0f)
        {
            int cols = 0;
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) if (stamp[Idx(i, j, kTop)] == pass) cols++;
            float area = cols * h * h;
            int want = Mathf.Clamp(Mathf.RoundToInt(area / 100f * q.rocksPer100m2), 0, 64);
            if (want > 0)
            {
                r.rocks = new List<Vector4>(want);
                float pk = Mathf.Min(1f, 3f * want / Mathf.Max(1, cols));   // shallows only: oversample
                uint seedH = TerrainNoise.Hash((uint)Mathf.RoundToInt(q.seed.x * 4f), (uint)Mathf.RoundToInt(q.seed.z * 4f), 0x0C4Eu);
                for (int j = 0; j < n && r.rocks.Count < want; j++)
                    for (int i = 0; i < n && r.rocks.Count < want; i++)
                    {
                        if (stamp[Idx(i, j, kTop)] != pass) continue;
                        uint hk = TerrainNoise.Hash(seedH, (uint)i, (uint)j);
                        if ((hk & 0xFFFF) / 65535f >= pk) continue;
                        int kb = kTop;
                        while (kb > 0 && stamp[Idx(i, j, kb - 1)] == pass) kb--;
                        float bed = Y(kb) - 0.5f * v;
                        float depthHere = level - bed;
                        if (depthHere > 1.8f) continue;
                        float size = Mathf.Lerp(0.5f, 1.8f, ((hk >> 16) & 0xFFFF) / 65535f);
                        r.rocks.Add(new Vector4(x0 + i * h, bed + 0.4f * size, z0 + j * h, size));
                    }
            }
        }

        // the outline: flooded columns at the top layer, then the shore: air just under the surface next to them
        WaterSystem.TangentFrame(Vector3.up, out Vector3 t, out Vector3 b);
        var centre = new Vector3(q.seed.x, level, q.seed.z);
        var f = new WaterFootprint
        {
            centre = centre, up = Vector3.up, tangent = t, bitangent = b, cellSize = h, width = n, height = n,
            origin = centre - (t + b) * (0.5f * n * h), wet = new bool[n * n],
        };
        int nn = n * n;
        var shore = buf.queue = s_ints.Rent(nn);   // each cell is queued at most once
        int qh = 0, qt = 0;
        var dist = buf.dist = s_ints.Rent(nn);
        System.Array.Clear(dist, 0, nn);
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
                if (stamp[Idx(i, j, kTop)] == pass) { f.wet[j * n + i] = true; shore[qt++] = j * n + i; }
        int shoreCells = Mathf.RoundToInt((q.shoreReach > 0f ? q.shoreReach : 6f) / h);
        var probe = buf.probe = s_bytes.Rent(nn);   // 0 unsampled, 1 air, 2 solid
        System.Array.Clear(probe, 0, nn);
        while (qh < qt)
        {
            int c = shore[qh++];
            if (dist[c] >= shoreCells) continue;
            int ci = c % n, cj = c / n;
            for (int e = 0; e < 4; e++)
            {
                int i = ci + (e == 0 ? -1 : e == 1 ? 1 : 0), j = cj + (e == 2 ? -1 : e == 3 ? 1 : 0);
                if (i < 0 || j < 0 || i >= n || j >= n) continue;
                int m = j * n + i;
                if (f.wet[m]) continue;
                if (probe[m] == 0)
                {
                    r.samples++;
                    // shore: air just under the surface AND ground under it within 2 m - never water over a drop (an
                    // opening beside the pool), whose underside showed from the passage below
                    Vector3 pp = new Vector3(x0 + i * h, level - kShoreProbe, z0 + j * h);
                    bool open = field.Sample(pp, 0f) < 0f;
                    if (open) { r.samples++; open = field.Sample(pp - new Vector3(0f, 2f, 0f), 0f) > 0f; }
                    probe[m] = open ? (byte)1 : (byte)2;
                }
                if (probe[m] == 2) continue;
                f.wet[m] = true;
                dist[m] = dist[c] + 1;
                shore[qt++] = m;
            }
        }
        int minX = n, minY = n, maxX = -1, maxY = -1;
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                if (!f.wet[j * n + i]) continue;
                f.wetCount++;
                if (i < minX) minX = i; if (i > maxX) maxX = i;
                if (j < minY) minY = j; if (j > maxY) maxY = j;
            }
        if (f.wetCount == 0) { r.why = "no water at the surface"; return true; }
        Vector2 o = f.OriginPlane;
        f.boundsMin = new Vector2(o.x + minX * h, o.y + minY * h);
        f.boundsMax = new Vector2(o.x + (maxX + 1) * h, o.y + (maxY + 1) * h);
        Vector2 ext = 0.5f * (f.boundsMax - f.boundsMin);
        r.desc = new WaterBodyDesc
        {
            centre = centre, up = Vector3.up, radii = new Vector2(Mathf.Max(0.5f, ext.x), Mathf.Max(0.5f, ext.y)),
            level = level, preset = q.preset, footprint = f, darkness = q.darkness,
        };
        WaterSystem.PrecomputeFootprintMesh(f);   // here, not on the main thread at its first draw
        r.ok = true;
        return true;
    }

    // A pour on a worker thread, yielded on from a coroutine (one-off pours; many lakes: WaterCaveLakeQueue).
    public static IEnumerator PourRoutine(DensityField field, Request q, Result result)
    {
        Result res = null;
        var th = new Thread(() => res = Pour(field, q)) { IsBackground = true, Name = "WaterCaveLakes" };
        th.Start();
        while (th.IsAlive) yield return null;
        result.ok = res.ok; result.desc = res.desc; result.spilled = res.spilled; result.samples = res.samples; result.ms = res.ms; result.why = res.why;
    }
}

// Pours many cave lakes: nearest the viewer first, only within `startRange` (lazily as the viewer approaches), at
// most `maxWorkers` worker threads at once; finished pours are handed to `apply` on the main thread, nearest first,
// while the frame's budget lasts (at least one per Tick). Tick does no pouring itself. Not thread-safe: Tick from one
// thread (the main thread).
// With onePourPerLake (the lab's start lakes; not WaterRepour, which re-pours a body it poured before): one body, one
// pour. A job whose seed lies in a lake already poured at its design level is not poured (Result
// covered + excluded), and it waits while a pour at its level whose box holds its seed runs. A Cavernic hall has a
// seed per patch of water (CaveNetwork.CavernicLakeSeeds, ~25 a hall) and they are all one lake at the hall's level:
// each poured the whole hall again (8-16 s of worker time each, 2026-12-19 Editor batch: the lab's lakes did not
// finish within 120 s) and the duplicates were drawn over each other.
public sealed class WaterCaveLakeQueue
{
    public sealed class Job
    {
        public WaterCaveLakes.Request request;
        public WaterBodyDesc fallback;
        public WaterCaveLakes.Result result;
        public object tag;
        internal volatile int state;   // 0 pending, 1 running, 2 done, 3 applied
        public bool Applied => state == 3;
    }

    readonly DensityField _field;
    readonly List<Job> _jobs = new List<Job>();
    volatile bool _cancel;
    int _running;
    Job _uploading;
    public int maxWorkers = Mathf.Clamp(System.Environment.ProcessorCount - 2, 1, 4);
    public float startRange = 400f;
    public bool onePourPerLake;

    readonly System.Func<bool> _cancelled;   // cached: no allocation per start

    public WaterCaveLakeQueue(DensityField field)
    {
        _field = field;
        _cancelled = () => _cancel;
        WaterCaveLakeWorkers.EnsureStarted();
        WaterSystem.WarmFootprintUpload();   // the upload path's one-time first-use cost, here and not in a frame
    }

    // Worker side (WaterCaveLakeWorkers): pour one job.
    internal void Run(Job j)
    {
        try { j.result = _cancel ? new WaterCaveLakes.Result { why = "cancelled" } : WaterCaveLakes.Pour(_field, j.request, _cancelled); }
        finally { Interlocked.Decrement(ref _running); j.state = 2; }
    }

    public IReadOnlyList<Job> Jobs => _jobs;
    public Job Add(WaterCaveLakes.Request q, WaterBodyDesc fallback, object tag = null)
    {
        var j = new Job { request = q, fallback = fallback, tag = tag };
        _jobs.Add(j);
        return j;
    }

    public bool AllApplied { get { foreach (var j in _jobs) if (j.state != 3) return false; return true; } }
    public void Cancel() => _cancel = true;

    static float Dist2(in Job j, Vector3 p) { float dx = j.request.seed.x - p.x, dz = j.request.seed.z - p.z; return dx * dx + dz * dz; }

    // The last Tick's time split (ms): starting workers, uploading meshes (and how many upload steps), applying.
    public double lastStartMs, lastUploadMs, lastApplyMs;
    public int lastUploadSteps, lastApplied;
    int _upPhase, _upVerts, _upIdx; Vector3 _upAt;
    public string LastBreakdown => $"start {lastStartMs:F2} ms, upload {lastUploadMs:F2} ms ({lastUploadSteps} steps; last: phase {_upPhase} of lake at {_upAt}, {_upVerts} verts, {_upIdx} indices), apply {lastApplyMs:F2} ms ({lastApplied} lakes)";
    static double Ms(long a, long b) => (b - a) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    public void Tick(Vector3 viewer, System.Action<Job> apply, float budgetMs = 2f)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        lastUploadMs = lastApplyMs = 0; lastUploadSteps = lastApplied = 0;
        // start the nearest pending pours within range (none in a lake poured at its level, none behind a running pour)
        while (_running < maxWorkers)
        {
            Job best = null; float bd = startRange * startRange;
            foreach (var j in _jobs) if (j.state == 0 && !(onePourPerLake && Waits(j))) { float d = Dist2(j, viewer); if (d <= bd) { bd = d; best = j; } }
            if (best == null) break;
            if (onePourPerLake && Covered(best)) { best.result = CoveredResult(); best.state = 2; continue; }
            Start(best);
        }
        lastStartMs = Ms(t0, System.Diagnostics.Stopwatch.GetTimestamp());
        // finish finished ones, nearest first, within the budget: upload the footprint mesh in chunks (over as
        // many frames as it takes), then apply
        long deadline = t0 + (long)(budgetMs * 0.001 * System.Diagnostics.Stopwatch.Frequency);
        while (System.Diagnostics.Stopwatch.GetTimestamp() < deadline)
        {
            Job best = _uploading;
            if (best == null)
            {
                float bd = float.MaxValue;
                foreach (var j in _jobs) if (j.state == 2) { float d = Dist2(j, viewer); if (d < bd) { bd = d; best = j; } }
                if (best == null) break;
                _uploading = best;
            }
            var res = best.result;
            long u0 = System.Diagnostics.Stopwatch.GetTimestamp();
            bool uploaded = res == null || !res.ok || res.desc.footprint == null || WaterSystem.UploadFootprintMeshStep(res.desc.footprint, deadline);
            long u1 = System.Diagnostics.Stopwatch.GetTimestamp();
            lastUploadMs += Ms(u0, u1); lastUploadSteps++;
            _upPhase = WaterSystem.LastUploadPhase; _upVerts = WaterSystem.LastUploadVerts; _upIdx = WaterSystem.LastUploadIndices; _upAt = best.request.seed;
            if (!uploaded) break;
            // the apply (registering the body) in this frame only while the budget lasts; else the next frame
            if (System.Diagnostics.Stopwatch.GetTimestamp() >= deadline) break;
            _uploading = null;
            best.state = 3;
            apply?.Invoke(best);
            lastApplyMs += Ms(u1, System.Diagnostics.Stopwatch.GetTimestamp()); lastApplied++;
        }
    }

    // A result of its own per covered job (a shared instance would let one consumer's edit show in every other's).
    static WaterCaveLakes.Result CoveredResult() => new WaterCaveLakes.Result
    {
        excluded = true, covered = true, why = "its seed is in a lake already poured at its level",
    };
    const float kSameLevel = 0.05f;   // m: design levels this close are one lake's

    // A pour at j's design level is running, and one of the two boxes (each a square of boxSize round its seed) holds
    // the other's seed: j may be in that lake (Covered, once it lands). Symmetric: a small box beside a big one waits
    // for it as the big one would for the small.
    bool Waits(Job j)
    {
        foreach (var o in _jobs)
        {
            if (o.state == 1 && WaitsFor(j.request, o.request)) return true;
        }
        return false;
    }

    internal static bool WaitsFor(in WaterCaveLakes.Request j, in WaterCaveLakes.Request o)
    {
        if (Mathf.Abs(o.targetLevel - j.targetLevel) > kSameLevel) return false;
        float h = 0.5f * Mathf.Max(o.boxSize, j.boxSize);
        return Mathf.Abs(o.seed.x - j.seed.x) <= h && Mathf.Abs(o.seed.z - j.seed.z) <= h;
    }

    // j's seed lies in the water of a lake poured (and landed) from the same design level that stands at that level:
    // a pour that spilled was lowered to its spill, so it is a different (smaller) lake unless the spill is within
    // kSameLevel of j's level - j's own pour may still hold water there, behind the spill's rim.
    bool Covered(Job j)
    {
        foreach (var o in _jobs)
        {
            if (o != j && o.state >= 2 && CoveredBy(j.request, o.request, o.result)) return true;
        }
        return false;
    }

    internal static bool CoveredBy(in WaterCaveLakes.Request j, in WaterCaveLakes.Request o, WaterCaveLakes.Result r)
    {
        if (r == null || !r.ok || r.desc.footprint == null) return false;
        if (Mathf.Abs(o.targetLevel - j.targetLevel) > kSameLevel) return false;
        if (r.spilled && Mathf.Abs(r.desc.level - j.targetLevel) > kSameLevel) return false;
        return r.desc.footprint.Contains(j.seed);
    }

    void Start(Job j)
    {
        j.state = 1;
        Interlocked.Increment(ref _running);
        WaterCaveLakeWorkers.Post(this, j);
    }
}

// A few long-lived worker threads for the cave lake pours (started once per domain; waiting on a Monitor), so
// starting a pour costs the main thread no thread creation and no allocation (the jobs are made at Add time).
// Not Task.Run: thread-pool workers crash Mono in this project.
static class WaterCaveLakeWorkers
{
    struct Item { public WaterCaveLakeQueue owner; public WaterCaveLakeQueue.Job job; }
    static readonly object s_gate = new object();
    static readonly Queue<Item> s_items = new Queue<Item>(256);
    static Thread[] s_threads;

    public static void EnsureStarted()
    {
        lock (s_gate)
        {
            if (s_threads != null) return;
            int n = Mathf.Clamp(System.Environment.ProcessorCount - 2, 1, 4);
            s_threads = new Thread[n];
            for (int i = 0; i < n; i++)
            {
                s_threads[i] = new Thread(Loop) { IsBackground = true, Name = "WaterCaveLakes " + i };
                s_threads[i].Start();
            }
        }
    }

    public static void Post(WaterCaveLakeQueue owner, WaterCaveLakeQueue.Job job)
    {
        lock (s_gate)
        {
            s_items.Enqueue(new Item { owner = owner, job = job });
            Monitor.Pulse(s_gate);
        }
    }

    static void Loop()
    {
        while (true)
        {
            Item it;
            lock (s_gate)
            {
                while (s_items.Count == 0) Monitor.Wait(s_gate);
                it = s_items.Dequeue();
            }
            try { it.owner.Run(it.job); }
            catch (System.Exception e) { Debug.LogException(e); }
        }
    }
}
