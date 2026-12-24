using System;
using System.Collections.Generic;
using UnityEngine;

// What a square of ground does to any wind: baked once, read for every wind afterwards. Channels of a cell (stride 32):
//   0-3 flow east.x, east.z, north.x, north.z    4-11 shelter 0..1 for wind FROM direction k * 45 deg (0 = from the east, ccw)
//   12-13 valley axis as a double angle x strength    14-15 ground gradient (rise / run)    16 ground, m
//   17 signed distance to the coast, m (land > 0)     18-19 direction inland    20 roughness 0..1 (-1 = sea)
//   21 ruggedness 0..1    22 sun exposure 0..1    23 spare
//   24-31 how far the cell stands above (+) or below (-) the ground toward direction k * 45 deg, as a slope; only the local layer has and reads these
public sealed class WindTerrainTile
{
    public const int N = 128, Stride = 32, Shared = 24;     // Shared: the channels every layer has

    public readonly double x0, z0;   // map metres of the south-west corner
    public readonly float cell;
    public readonly float[] data = new float[N * N * Stride];
    public float flowError;
    internal long used;              // last use, for eviction

    public Func<float[]> exposureBake;
    float[] exposure;                // N/2 x N/2 x (strong, mean, toward x, toward z)
    readonly object exposureLock = new object();
    public float[] Exposure { get { lock (exposureLock) return exposure ??= exposureBake(); } }

    // ground: full height; broad: the part the layer above already handled. Both N*N, metres.
    public WindTerrainTile(double x0, double z0, float cell, float[] ground, float[] broad, float depth, WindParams p, bool small = false)      // small: the layer that sees small ground
    {
        this.x0 = x0; this.z0 = z0; this.cell = cell;
        var rise = new float[N * N];
        for (int i = 0; i < rise.Length; i++) rise[i] = ground[i] - broad[i];

        var layer = new float[N * N];
        for (int i = 0; i < rise.Length; i++) layer[i] = WindWorldLayer.LayerThickness(depth, rise[i], p.minLayer);
        var flow = new float[N * N * 4];
        flowError = WindFlowSolver.Solve(layer, N, N, flow);

        var smooth = (float[])rise.Clone();   // valleys are read off smoothed ground, not single samples
        WindWorldLayer.Blur(smooth, N, N, 2);
        WindWorldLayer.Blur(smooth, N, N, 2);

        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                int c = j * N + i, o = c * Stride;
                for (int k = 0; k < 4; k++) data[o + k] = flow[c * 4 + k];
                float sun = 0f;
                for (int k = 0; k < 8; k++)
                {
                    float up = Horizon(rise, i, j, k);
                    data[o + 4 + k] = Smooth(p.shelterSlope.x, p.shelterSlope.y, up);
                    sun += Mathf.Clamp01(up);
                }
                Valley(smooth, i, j, depth, out data[o + 12], out data[o + 13]);
                data[o + 14] = Diff(ground, i, j, 1, 0);
                data[o + 15] = Diff(ground, i, j, 0, 1);
                data[o + 16] = ground[c];
                float rx = Diff(rise, i, j, 1, 0), rz = Diff(rise, i, j, 0, 1);
                data[o + 21] = Mathf.Clamp01(1.5f * Mathf.Sqrt(rx * rx + rz * rz));
                data[o + 22] = 1f - sun / 8f;
            }
        if (small) for (int j = 0; j < N; j++) for (int i = 0; i < N; i++) for (int k = 0; k < 8; k++) data[(j * N + i) * Stride + 24 + k] = Above(ground, i, j, k);
    }

    float Diff(float[] a, int i, int j, int di, int dj)
    {
        int i0 = Math.Max(0, i - di), i1 = Math.Min(N - 1, i + di), j0 = Math.Max(0, j - dj), j1 = Math.Min(N - 1, j + dj);
        return (a[j1 * N + i1] - a[j0 * N + i0]) / ((i1 - i0 + j1 - j0) * cell);
    }

    static readonly int[] kStep = { 1, 2, 3, 5, 8, 12, 18, 26 };

    // The steepest rise / run toward direction k; far ground counts less (its lee has partly refilled).
    float Horizon(float[] a, int i, int j, int k)
    {
        float ang = k * Mathf.PI / 4f, dx = Mathf.Cos(ang), dz = Mathf.Sin(ang), here = a[j * N + i], best = 0f;
        foreach (int s in kStep)
        {
            int x = i + Mathf.RoundToInt(dx * s), z = j + Mathf.RoundToInt(dz * s);
            if (x < 0 || z < 0 || x >= N || z >= N) break;
            float slope = (a[z * N + x] - here) / (s * cell) * (s <= 8 ? 1f : 0.8f);
            if (slope > best) best = slope;
        }
        return best;
    }

    static readonly int[] kUpwind = { 2, 4, 8 }, kUpwindX = Steps(Mathf.Cos), kUpwindZ = Steps(Mathf.Sin);
    static int[] Steps(Func<float, float> f) { var o = new int[24]; for (int k = 0; k < 8; k++) for (int q = 0; q < 3; q++) o[k * 3 + q] = Mathf.RoundToInt(f(k * Mathf.PI / 4f) * (2 << q)); return o; }

    // The mean over the nearest few hundred metres (64, 128 and 256 m on the local layer)
    float Above(float[] ground, int i, int j, int k)
    {
        float here = ground[j * N + i], sum = 0f; int n = 0;
        for (int q = 0; q < kUpwind.Length; q++)
        {
            int s = kUpwind[q], x = i + kUpwindX[k * 3 + q], z = j + kUpwindZ[k * 3 + q]; if (x < 0 || z < 0 || x >= N || z >= N) break;
            sum += (here - ground[z * N + x]) / (s * cell); n++;
        }
        return n > 0 ? sum / n : 0f;
    }

    // Curvature of the smoothed ground: a valley is hollow one way (across) and flatter the other (its axis).
    void Valley(float[] a, int i, int j, float depth, out float c2, out float s2)
    {
        const int r = 4;
        c2 = s2 = 0f;
        if (i < r || j < r || i >= N - r || j >= N - r) return;
        int c = j * N + i;
        float xx = a[c + r] + a[c - r] - 2f * a[c], zz = a[c + r * N] + a[c - r * N] - 2f * a[c];
        float xz = 0.25f * (a[c + r * N + r] + a[c - r * N - r] - a[c + r * N - r] - a[c - r * N + r]);
        float mean = 0.5f * (xx + zz), dev = Mathf.Sqrt(0.25f * (xx - zz) * (xx - zz) + xz * xz);
        float across = mean + dev, along = mean - dev;   // metres of hollow over 2 r cells
        float wall = across - Mathf.Abs(along);          // a round pit or a saddle confines nothing
        if (wall <= 0f || dev < 1e-6f) return;
        float strength = Smooth(0.02f * depth, 0.3f * depth, wall);
        // double angle of the across direction = atan2(2 xz, xx - zz); the axis is at right angles: negate
        c2 = -0.5f * (xx - zz) / dev * strength;
        s2 = -xz / dev * strength;
    }

    public static float Smooth(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / Mathf.Max(1e-6f, b - a));
        return t * t * (3f - 2f * t);
    }

    // Adds weight * the bilinear cell at (mx, mz) to dst, as many channels as dst has.
    public void Add(double mx, double mz, float weight, Span<float> dst)
    {
        Locate(mx, mz, cell, N, out int i, out int j, out float fx, out float fz);
        int o = (j * N + i) * Stride;
        float a = weight * (1f - fx) * (1f - fz), b = weight * fx * (1f - fz), c = weight * (1f - fx) * fz, d = weight * fx * fz;
        int up = N * Stride;
        for (int k = 0; k < dst.Length; k++)
            dst[k] += a * data[o + k] + b * data[o + Stride + k] + c * data[o + up + k] + d * data[o + up + Stride + k];
    }

    public Vector4 ExposureAt(double mx, double mz)
    {
        var e = Exposure;
        const int n = N / 2;
        Locate(mx, mz, cell * 2f, n, out int i, out int j, out float fx, out float fz);
        Vector4 At(int c) => new Vector4(e[c * 4], e[c * 4 + 1], e[c * 4 + 2], e[c * 4 + 3]);
        int o = j * n + i;
        return (At(o) * (1f - fx) + At(o + 1) * fx) * (1f - fz) + (At(o + n) * (1f - fx) + At(o + n + 1) * fx) * fz;
    }

    void Locate(double mx, double mz, float size, int n, out int i, out int j, out float fx, out float fz)
    {
        float x = Mathf.Clamp((float)((mx - x0) / size) - 0.5f, 0f, n - 1), z = Mathf.Clamp((float)((mz - z0) / size) - 0.5f, 0f, n - 1);
        i = Math.Min((int)x, n - 2); j = Math.Min((int)z, n - 2);
        fx = x - i; fz = z - j;
    }
}

// Tiles fixed to the world: spaced half a tile apart, so four cover every point and are blended with weights that sum to 1. A place
// gets the same answer whoever asks, from wherever, in any order. Any thread; a tile is baked once.
public sealed class WindTileCache
{
    readonly Func<double, double, WindTerrainTile> bake;   // south-west corner -> tile
    readonly Dictionary<(int, int), Lazy<WindTerrainTile>> tiles = new Dictionary<(int, int), Lazy<WindTerrainTile>>();
    readonly int capacity;
    readonly double spacing;
    long clock;
    int baked;

    public int Baked => baked;
    public double Spacing => spacing;

    public WindTileCache(float cell, int capacity, Func<double, double, WindTerrainTile> bake)
    {
        spacing = cell * WindTerrainTile.N * 0.5;
        this.capacity = Math.Max(9, capacity);
        this.bake = bake;
    }

    // null when the tile is not there yet and mayBake is false.
    WindTerrainTile Get(int kx, int kz, bool mayBake)
    {
        Lazy<WindTerrainTile> lazy;
        lock (tiles)
        {
            if (!tiles.TryGetValue((kx, kz), out lazy))
            {
                if (!mayBake) return null;
                lazy = new Lazy<WindTerrainTile>(() =>
                {
                    System.Threading.Interlocked.Increment(ref baked);
                    return bake(kx * spacing, kz * spacing);
                });
                tiles.Add((kx, kz), lazy);
                if (tiles.Count > capacity) EvictOldest((kx, kz));
            }
        }
        if (!lazy.IsValueCreated && !mayBake) return null;
        WindTerrainTile t;
        try { t = lazy.Value; }
        catch
        {
            lock (tiles) if (tiles.TryGetValue((kx, kz), out var now) && now == lazy) tiles.Remove((kx, kz));   // a Lazy remembers its failure: try afresh next time
            throw;
        }
        t.used = System.Threading.Interlocked.Increment(ref clock);
        return t;
    }

    void EvictOldest((int, int) keep)
    {
        var oldest = keep; long best = long.MaxValue;
        foreach (var kv in tiles)
            if (kv.Key != keep && kv.Value.IsValueCreated && kv.Value.Value.used < best) { best = kv.Value.Value.used; oldest = kv.Key; }
        if (oldest != keep) tiles.Remove(oldest);
    }

    void Corner(double mx, double mz, out int kx, out int kz, out float wx, out float wz)
    {
        // tile k covers [k, k + 2] spacings; the two over a point start at floor - 1 and floor
        double fx = mx / spacing, fz = mz / spacing;
        kx = (int)Math.Floor(fx); kz = (int)Math.Floor(fz);
        wx = Ease((float)(fx - kx)); wz = Ease((float)(fz - kz));   // weight of tile k; tile k - 1 has the rest
    }

    static float Ease(float t) => t * t * (3f - 2f * t);

    // The blended cell at a point. False (dst untouched) when a tile is missing and mayBake is false.
    public bool Sample(double mx, double mz, Span<float> dst, bool mayBake)
    {
        Corner(mx, mz, out int kx, out int kz, out float wx, out float wz);
        var a = Get(kx - 1, kz - 1, mayBake); var b = Get(kx, kz - 1, mayBake);
        var c = Get(kx - 1, kz, mayBake); var d = Get(kx, kz, mayBake);
        if (a == null || b == null || c == null || d == null) return false;
        dst.Clear();
        a.Add(mx, mz, (1f - wx) * (1f - wz), dst); b.Add(mx, mz, wx * (1f - wz), dst);
        c.Add(mx, mz, (1f - wx) * wz, dst); d.Add(mx, mz, wx * wz, dst);
        return true;
    }

    // x strong wind, y mean wind (m/s) over the years.
    public Vector4 Exposure(double mx, double mz)
    {
        Corner(mx, mz, out int kx, out int kz, out float wx, out float wz);
        return Get(kx - 1, kz - 1, true).ExposureAt(mx, mz) * ((1f - wx) * (1f - wz)) + Get(kx, kz - 1, true).ExposureAt(mx, mz) * (wx * (1f - wz))
             + Get(kx - 1, kz, true).ExposureAt(mx, mz) * ((1f - wx) * wz) + Get(kx, kz, true).ExposureAt(mx, mz) * (wx * wz);
    }

    // Bakes every tile a rectangle needs, a few at a time on their own threads (blocks until done). exposure: their long-term wind too.
    // Tiles do not depend on each other, so the result is the same as asking one by one.
    public void Prewarm(double minX, double minZ, double maxX, double maxZ, bool exposure = false)
    {
        var todo = new List<(int, int)>();
        lock (tiles)
            for (int kz = (int)Math.Floor(minZ / spacing) - 1; kz <= (int)Math.Floor(maxZ / spacing); kz++)
                for (int kx = (int)Math.Floor(minX / spacing) - 1; kx <= (int)Math.Floor(maxX / spacing); kx++)
                    if (exposure || !tiles.TryGetValue((kx, kz), out var t) || !t.IsValueCreated) todo.Add((kx, kz));
        if (todo.Count == 0 || todo.Count > capacity) return;   // more than fits: baked as they are asked for
        int next = -1;
        void Work()
        {
            for (int i; (i = System.Threading.Interlocked.Increment(ref next)) < todo.Count;)
                try { var t = Get(todo[i].Item1, todo[i].Item2, true); if (exposure) _ = t.Exposure; }
                catch { }   // whoever asks for the tile gets the error
        }
        var threads = new System.Threading.Thread[Math.Min(todo.Count, Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2))) - 1];
        for (int i = 0; i < threads.Length; i++)
        {
            threads[i] = new System.Threading.Thread(Work) { IsBackground = true, Name = "Wind bake", Priority = System.Threading.ThreadPriority.BelowNormal };
            threads[i].Start();
        }
        Work();
        foreach (var t in threads) t.Join();
    }

    public void Invalidate(double minX, double minZ, double maxX, double maxZ)
    {
        lock (tiles)
        {
            var drop = new List<(int, int)>();
            foreach (var k in tiles.Keys)
                if ((k.Item1 + 2) * spacing >= minX && k.Item1 * spacing <= maxX && (k.Item2 + 2) * spacing >= minZ && k.Item2 * spacing <= maxZ) drop.Add(k);
            foreach (var k in drop) tiles.Remove(k);
        }
    }
}
