using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

// Poured water that finds its own lakes (Task 12d): fill - spill - merge on a ground-height grid.
//
// After Barnes, Callaghan & Wickert 2020, "Computing water flow through complex landscapes, part 3: Fill-Spill-Merge",
// with Priority-Flood (Barnes et al. 2014) growing each depression. Same model, simpler bookkeeping: instead of
// building the whole depression hierarchy up front, the water surface s = ground + water is kept per cell and every
// parcel of water is routed over it, so merged depressions are simply one flat surface:
//
//   route    from the pour cell, steepest descent (D8, by drop / distance) over s to a cell with no lower neighbour
//            (the pit; a flat lake surface is a pit too). A grid-edge cell, or a column without ground, drains: the
//            water leaves the grid (recorded as outflow).
//   fill     Priority-Flood from the pit over s, 4-CONNECTED like WaterFlood.Fill (a lake does not leak through a
//            diagonal gap in a one-cell crest, in the grid or in the drawn footprint). The lake grows by its lowest
//            boundary cell. Raising the level from L to that cell's s costs area * (s - L); when the volume left
//            cannot pay, the level ends at L + left / area. A boundary cell BELOW the level is the far side of the
//            pour point (the saddle): the lake is full at L, its water is written into s, and what is left spills on
//            from there (route again; routing itself is D8 - water running downhill may cut a corner). A boundary
//            cell at the level (an existing lake's flat surface, a plateau) joins at no cost - that is the merge: when
//            a lake rises to its neighbour's saddle level the two become one surface and rise together.
//   drain    a lake that takes in a grid-edge cell overflows off the grid at that level (an open "sea").
//
// World-generic: the grid lies in the tangent plane of `up` at its centre (WaterSystem.TangentFrame, the frame
// WaterFlood uses), columns are scanned along -up, and heights are kept along up RELATIVE to the grid centre (no
// 1e5 m coordinates on a planet). Over a lab-sized patch the planar approximation is the one WaterBody already makes.
// The axis-aligned SampleGrid fast path is used only when up is +Y; otherwise each column is point-sampled.
//
// Outputs: the lakes (connected wet cells of one level; volume, pit, full / drained) and the spill paths (polylines
// from each pour point downhill to the next lake, off the grid, or to ground that kept no water) - the input of Task
// 13's streams. Each lake worth showing then gets a WaterFootprint from WaterFlood.Fill at its level on the real
// field, so the drawn water matches the field exactly; a lake that reached its spill level is drawn `fullMargin`
// under it. The fine fill must stay inside the lake's grid cells widened by maskDilate cells (and inside the grid):
// anything outside is a gap the coarse grid missed, and the level is bisected down until the drawn water holds.
//
// Deterministic: a pure function of (field, sources, settings); ties break on cell index. Bounded: at most
// `maxParcels` routings. The height grid is the cost (one column scan per cell, seeded from the neighbour's height):
// SampleGroundRoutine samples it on dedicated worker threads (blocks of rows) while the coroutine waits - called by
// WaterPourSource / WaterLab for their grids, or by RunRoutine when it is given no grid; without yielding (tests) it
// runs on the calling thread. Everything else runs on the calling thread; no statics are written.

// A ground-height grid: square cells in the tangent plane of `up` at `centre`; heights along up, relative to the
// centre, at the cell centres (NaN = no ground in the scan).
public sealed class PourHeightGrid
{
    public Vector3 centre, up, tangent, bitangent;
    public Vector2 origin;    // plane coords (along tangent, bitangent; relative to centre) of cell (0,0)'s min corner
    public float cellSize;
    public int nx, nz;
    public float[] ground;    // nx * nz, row-major (x fastest); height along up relative to centre
    public int windowColumns, fullColumns;   // sampling stats: columns found from the neighbour's window / by a full scan

    public int Count => nx * nz;
    public bool AxisAligned => up.y > 1f - 1e-6f;   // up = +Y: tangent = +X, bitangent = +Z
    public float BaseLevel => Vector3.Dot(centre, up);   // the absolute level (WaterBodyDesc.level) of height 0

    public Vector2 CellUV(int i) => new Vector2(origin.x + (i % nx + 0.5f) * cellSize, origin.y + (i / nx + 0.5f) * cellSize);
    public Vector3 PlaneToWorld(Vector2 uv) => centre + tangent * uv.x + bitangent * uv.y;
    public Vector3 ColumnBase(int i) => PlaneToWorld(CellUV(i));
    public Vector3 CellCentre(int i) => ColumnBase(i) + up * (float.IsNaN(ground[i]) ? 0f : ground[i]);
    public bool IsEdge(int i) { int x = i % nx, z = i / nx; return x == 0 || z == 0 || x == nx - 1 || z == nz - 1; }

    public Vector2 ToPlane(Vector3 world)
    {
        Vector3 r = world - centre;
        return new Vector2(Vector3.Dot(r, tangent), Vector3.Dot(r, bitangent));
    }

    public bool TryCell(Vector3 world, out int index)
    {
        Vector2 p = ToPlane(world);
        int x = Mathf.FloorToInt((p.x - origin.x) / cellSize), z = Mathf.FloorToInt((p.y - origin.y) / cellSize);
        index = z * nx + x;
        return x >= 0 && z >= 0 && x < nx && z < nz;
    }

    // Whether two grids lie in (nearly) one frame, so one can stand in for the other.
    public bool SameFrame(Vector3 otherUp) => Vector3.Dot(up, otherUp.normalized) > 0.9999f;

    // An empty (all NaN) grid of side `size` (rounded up to whole cells) centred on `centre`, in the tangent plane of
    // `up` (WaterSystem.TangentFrame).
    public static PourHeightGrid Create(Vector3 centre, Vector3 up, float size, float cellSize)
    {
        up = up.sqrMagnitude > 1e-8f ? up.normalized : Vector3.up;
        WaterSystem.TangentFrame(up, out Vector3 t, out Vector3 b);
        cellSize = Mathf.Max(0.05f, cellSize);
        int n = Mathf.Max(3, Mathf.CeilToInt(Mathf.Max(0f, size) / cellSize));
        var g = new PourHeightGrid
        {
            centre = centre, up = up, tangent = t, bitangent = b, cellSize = cellSize, nx = n, nz = n,
            origin = new Vector2(-0.5f * n * cellSize, -0.5f * n * cellSize),
            ground = new float[n * n],
        };
        for (int i = 0; i < g.ground.Length; i++) g.ground[i] = float.NaN;
        return g;
    }

    public static PourHeightGrid Create(Vector3 centre, float size, float cellSize) => Create(centre, Vector3.up, size, cellSize);
}

public struct PourSource
{
    public Vector3 position;   // its projection on the grid plane picks the pour cell
    public double volume;      // m^3
}

[Serializable]
public struct PourSettings
{
    public Vector3 centre;           // grid centre
    public Vector3 up;               // grid up (zero = +Y)
    public float size;               // grid side (m)
    public float cellSize;           // height-grid cell (m): the coarse search
    public float fineCellSize;       // WaterFlood cell (m) of the drawn footprints
    public float scanTop, scanBottom;   // ground scan range as absolute levels along up (dot(p, up)); NaN = the field's
                                        // height bounds when up is +Y, else the centre's level +- DefaultScanHalfRange
    public float fullMargin;         // a lake that reached its spill level is drawn this far under it (m)
    public float minLakeDepth;       // lakes shallower than this (m, at their pit) get no footprint
    public int maxFootprints;        // footprints for at most this many lakes, largest volume first
    public int maxParcels;           // routing bound
    public int maskDilate;           // grid cells the drawn water may reach past the lake's grid cells
    public float frameBudgetMs;      // RunRoutine: work per frame before yielding (single-threaded sampling)
    public int threads;              // ground-sampling worker threads when yielding (0 = cores - 2, 1..8; 1 = main thread)

    public static PourSettings Default(Vector3 centre) => new PourSettings
    {
        centre = centre, up = Vector3.up, size = 1000f, cellSize = 4f, fineCellSize = 0.75f, scanTop = float.NaN, scanBottom = float.NaN,
        fullMargin = 0.15f, minLakeDepth = 0.3f, maxFootprints = 8, maxParcels = 4096, maskDilate = 2, frameBudgetMs = 8f,
    };
}

public sealed class PouredLake
{
    public float poolLevel;          // the level on the height grid (absolute, along up: WaterBodyDesc.level)
    public float level;              // the drawn level: poolLevel, minus fullMargin when full, lowered if the fine fill escaped
    public Vector3 pit;              // the lowest wet grid cell's centre, on its ground
    public Vector3 up;               // the grid's up
    public double volume;            // m^3 held, on the height grid
    public int cells;                // wet grid cells
    public float maxDepth;           // poolLevel - pit ground
    public bool full;                // reached its spill level: water spilled on from it
    public bool drained;             // overflows off the grid edge at that level (an open sea)
    public Vector2 boundsMin, boundsMax;   // the wet grid cells, in grid plane coords (relative to the grid centre)
    public WaterFootprint footprint; // WaterFlood.Fill at `level` (null: too shallow, or beyond maxFootprints)
    public int Index;                // in PourResult.lakes
    public readonly List<int> gridCells = new List<int>();   // its wet cells in PourResult.grid

    public float Width => Mathf.Max(boundsMax.x - boundsMin.x, boundsMax.y - boundsMin.y);

    public WaterBodyDesc ToDesc(WaterPreset preset)
    {
        float r = 0.5f * Mathf.Max(1f, Width) + 1f;
        return new WaterBodyDesc { centre = pit, up = up, radii = new Vector2(r, r), level = level, preset = preset, footprint = footprint };
    }
}

public sealed class SpillPath
{
    public const int OffGrid = -1;   // toLake: the water left the grid (outflow)
    public const int Dry = -2;       // toLake: it ended on ground that kept no water (its volume spread too thin)

    public List<Vector3> points = new List<Vector3>();   // grid cell centres on the ground, downhill
    public int fromLake = -1;     // PourResult.lakes index; -1 = a pour source's own run-off
    public int toLake = OffGrid;  // PourResult.lakes index, OffGrid or Dry
    public double volume;         // m^3 that went down it
}

public sealed class PourResult
{
    public PourHeightGrid grid;
    public readonly List<PouredLake> lakes = new List<PouredLake>();   // largest volume first
    public readonly List<SpillPath> spills = new List<SpillPath>();
    public double poured, held, drained;   // m^3: poured = held + drained (+ lost: sources off the grid)
    public int parcels;
    public bool truncated;                 // maxParcels reached; the remaining water was dropped
    public bool sharedGrid;                // the ground grid came from the caller (sampled once for several sources)
    public long sampleMs, simulateMs, footprintMs;
    public int footprintFills;             // WaterFlood.Fill calls (escape bisection included)

    // The largest lake at least `minDepth` deep (null if none).
    public PouredLake Largest(float minDepth)
    {
        foreach (var l in lakes) if (l.maxDepth >= minDepth) return l;
        return null;
    }

    public string Describe(float minDepth)
    {
        int deep = 0;
        foreach (var l in lakes) if (l.maxDepth >= minDepth) deep++;
        var big = Largest(minDepth);
        string s = $"poured {poured:F0} m3: {deep} lake(s) >= {minDepth} m deep of {lakes.Count}, held {held:F0} m3, drained off the grid {drained:F0} m3, " +
                   $"{spills.Count} spill path(s), {parcels} routing(s){(truncated ? " (TRUNCATED)" : "")}";
        if (big != null)
            s += $"; largest at {big.pit} level {big.level:F2} (pool {big.poolLevel:F2}), {big.maxDepth:F1} m deep, {big.Width:F0} m wide, " +
                 $"{big.volume:F0} m3{(big.full ? ", full" : "")}{(big.drained ? ", drained at the grid edge" : "")}";
        string g = grid != null ? $"{grid.nx}x{grid.nz} cells of {grid.cellSize} m" : "no grid";
        string cols = grid != null ? $", {grid.windowColumns} windowed + {grid.fullColumns} full column scans" : "";
        return s + $". Ground ({g}{(sharedGrid ? ", shared" : "")}{cols}) {sampleMs} ms, routing {simulateMs} ms, " +
                   $"footprints ({footprintFills} fills) {footprintMs} ms.";
    }
}

// The ground-sampling workers of one pour (or shared grid), so their owner can stop them: Stop() sets the cancel
// flag (checked per row) and joins them briefly, as PlantScatter.StopWorkers does. Owners call it from OnDisable; a
// domain reload calls it through the DomainUnload hook while workers run.
public sealed class PourJob
{
    volatile bool _cancel;
    System.Threading.Thread[] _workers;
    public bool Cancelled => _cancel;

    internal void Begin(System.Threading.Thread[] workers)
    {
        _workers = workers;
        System.AppDomain.CurrentDomain.DomainUnload += OnDomainUnload;
    }

    internal void End()
    {
        System.AppDomain.CurrentDomain.DomainUnload -= OnDomainUnload;
        _workers = null;
    }

    void OnDomainUnload(object sender, System.EventArgs e) => Stop();

    public void Stop()
    {
        _cancel = true;
        var w = _workers;
        if (w == null) return;
        foreach (var t in w) if (t != null && t.IsAlive) t.Join(200);   // they stop at the next row; never hang the Editor
        End();
    }
}

public static class WaterPour
{
    const float kScanStep = 2f;      // column scan (m); refined by bisection
    const int kRefine = 7;           // bracket / 2^7: ~1.6 cm against the 2 m-filtered scan's bracket (see SampleGroundRoutine)
    const float kWindow = 12f;       // seeded scan: +- this around the neighbour's height (m)
    const float kFlat = 1e-4f;       // levels within this are one surface
    public const float DefaultScanHalfRange = 300f;

    // ---- one call ------------------------------------------------------------------------------------------

    public static PourResult Run(DensityField field, PourSettings settings, IList<PourSource> sources)
    {
        var result = new PourResult();
        var it = RunRoutine(field, settings, sources, result, false);
        while (it.MoveNext()) { }
        return result;
    }

    // Run, yielding (null) whenever frameBudgetMs of ground sampling is done and after every WaterFlood.Fill
    // (`yieldFrames` false: never yields). `grid`: an already sampled ground grid to use instead of sampling one
    // (shared between several sources); settings.centre / size / cellSize / up are then ignored.
    public static IEnumerator RunRoutine(DensityField field, PourSettings settings, IList<PourSource> sources, PourResult result,
                                         bool yieldFrames = true, PourHeightGrid grid = null, PourJob job = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        if (grid == null)
        {
            grid = PourHeightGrid.Create(settings.centre, settings.up, settings.size, settings.cellSize);
            var sampler = SampleGroundRoutine(field, grid, settings, yieldFrames, job);
            while (sampler.MoveNext()) yield return null;
        }
        else result.sharedGrid = true;
        result.grid = grid;
        result.sampleMs = watch.ElapsedMilliseconds;

        watch.Restart();
        Simulate(grid, sources, settings, result);
        result.simulateMs = watch.ElapsedMilliseconds;
        if (yieldFrames) yield return null;

        watch.Restart();
        var fp = BuildFootprintsRoutine(field, result, settings, yieldFrames);
        while (fp.MoveNext()) yield return null;
        result.footprintMs = watch.ElapsedMilliseconds;
    }

    // ---- ground heights ------------------------------------------------------------------------------------

    // The topmost air -> solid crossing of each cell's column along -up, as a height relative to the grid centre;
    // NaN where the column has no ground in range. Each column first scans a window of +-kWindow around its
    // neighbour's height (the previous cell in the row, else the one before it in the column) and takes the topmost
    // crossing there when the window's top is air; otherwise (no seed, solid at the window top, or no crossing in it)
    // the whole range is scanned from the top. A windowed column misses ground only if solid rock floats more than
    // kWindow above its neighbour's ground with air between (an arch) - fine for the open terrain water pours on.
    // The scan samples with filterWidth = the 2 m step (SampleGrid's band limit); the bracket it finds is bisected
    // on the unfiltered field, so the height is exact to ~1.6 cm where the two agree and off by at most the detail
    // finer than 2 m where they do not.
    public static IEnumerator SampleGroundRoutine(DensityField field, PourHeightGrid grid, PourSettings s, bool yieldFrames,
                                                  PourJob job = null)
    {
        if (field == null || !ScanRange(field, grid, s, out float top, out float bottom)) yield break;
        int threads = !yieldFrames ? 1 : s.threads > 0 ? s.threads : Mathf.Clamp(SystemInfo.processorCount - 2, 1, 8);
        float budget = s.frameBudgetMs > 0f ? s.frameBudgetMs : 8f;
        if (!yieldFrames || threads <= 1 || grid.nz < 2 * threads)
        {
            // on the calling thread, in slices of frameBudgetMs (or all at once)
            var it = SampleRowsRoutine(field, grid, top, bottom, 0, grid.nz, budget, yieldFrames, job);
            while (it.MoveNext()) yield return null;
            yield break;
        }

        // dedicated worker threads (not the thread pool: Task.Run workers crash Mono in this project), one block of
        // rows each; the field is sampled concurrently, as PlantScatter's workers do. The coroutine just waits.
        // `job` lets the owner cancel and join them (OnDisable, domain reload).
        job ??= new PourJob();
        var workers = new System.Threading.Thread[threads];
        var errors = new System.Exception[threads];
        var wins = new int[threads];
        var fulls = new int[threads];
        for (int k = 0; k < threads; k++)
        {
            int z0 = grid.nz * k / threads, z1 = grid.nz * (k + 1) / threads, slot = k;
            workers[k] = new System.Threading.Thread(() =>
            {
                try { SampleRows(field, grid, top, bottom, z0, z1, false, out wins[slot], out fulls[slot], job); }
                catch (System.Exception e) { errors[slot] = e; }
            }) { IsBackground = true, Name = "WaterPour ground " + k };
        }
        job.Begin(workers);
        try
        {
            foreach (var w in workers) w.Start();
            while (true)
            {
                bool alive = false;
                foreach (var w in workers) alive |= w.IsAlive;
                if (!alive) break;
                yield return null;
            }
            foreach (var w in workers) w.Join();   // formal happens-before for ground[], wins and fulls
        }
        finally { job.End(); }
        if (job.Cancelled) yield break;

        for (int k = 0; k < threads; k++)
        {
            grid.windowColumns += wins[k]; grid.fullColumns += fulls[k];
            if (errors[k] == null) continue;
            // a worker failed: redo its rows here, over frames; a repeat failure leaves them without ground (they drain)
            Debug.LogWarning($"[WaterPour] Ground worker {k} failed ({errors[k].GetType().Name}: {errors[k].Message}); sampling its rows on the main thread.");
            var it = SampleRowsRoutine(field, grid, grid.nz * k / threads, grid.nz * (k + 1) / threads, top, bottom, budget, job);
            while (it.MoveNext()) yield return null;
        }
    }

    // Rows [z0, z1) on the calling thread, yielding after `budget` ms (when yieldFrames). An exception is logged and
    // the remaining rows are left without ground (NaN: they drain) - it never escapes to the caller's coroutine.
    static IEnumerator SampleRowsRoutine(DensityField field, PourHeightGrid grid, float top, float bottom, int z0, int z1,
                                         float budget, bool yieldFrames, PourJob job)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int z = z0; z < z1; z++)
        {
            if (job != null && job.Cancelled) yield break;
            bool failed = false;
            try
            {
                SampleRows(field, grid, top, bottom, z, z + 1, z > 0, out int w, out int f, null);
                grid.windowColumns += w; grid.fullColumns += f;
            }
            catch (System.Exception e)
            {
                Debug.LogException(e);
                Debug.LogWarning($"[WaterPour] Ground sampling failed at row {z}; rows {z}..{z1 - 1} keep no ground (water drains there).");
                failed = true;
            }
            if (failed) yield break;
            if (yieldFrames && watch.Elapsed.TotalMilliseconds > budget) { yield return null; watch.Restart(); }
        }
    }

    static IEnumerator SampleRowsRoutine(DensityField field, PourHeightGrid grid, int z0, int z1, float top, float bottom, float budget, PourJob job) =>
        SampleRowsRoutine(field, grid, top, bottom, z0, z1, budget, true, job);

    // The scan range along up, relative to the grid centre (see PourSettings.scanTop / scanBottom).
    static bool ScanRange(DensityField field, PourHeightGrid grid, PourSettings s, out float top, out float bottom)
    {
        float baseLevel = grid.BaseLevel;
        top = s.scanTop; bottom = s.scanBottom;
        if (float.IsNaN(top) || float.IsNaN(bottom))
        {
            float lo = baseLevel - DefaultScanHalfRange, hi = baseLevel + DefaultScanHalfRange;
            if (grid.AxisAligned)
            {
                lo = -100f; hi = 300f;
                if (field.TryGetHeightBounds(out float minH, out float maxH))
                {
                    lo = Mathf.Max(minH - 2f, -600f);
                    hi = Mathf.Min(maxH + 2f, 600f);
                }
            }
            if (float.IsNaN(top)) top = hi;
            if (float.IsNaN(bottom)) bottom = lo;
        }
        top -= baseLevel; bottom -= baseLevel;   // relative to the grid centre
        return top > bottom;
    }

    // Rows [z0, z1) of the grid. Each column is seeded from the previous cell in its row, a row's first cell from
    // the cell above it (when z > z0, or seedFromAbove), else it gets a full scan. Writes only its own rows.
    static void SampleRows(DensityField field, PourHeightGrid grid, float top, float bottom, int z0, int z1, bool seedFromAbove,
                           out int windowed, out int full, PourJob job)
    {
        windowed = full = 0;
        int fullCount = Mathf.CeilToInt((top - bottom) / kScanStep) + 1;
        int winCount = Mathf.CeilToInt(2f * kWindow / kScanStep) + 2;   // +1: the lattice-aligned start may sit up to a step lower
        var col = new float[Mathf.Max(fullCount, winCount)];
        for (int z = z0; z < z1; z++)
        {
            if (job != null && job.Cancelled) return;
            for (int x = 0; x < grid.nx; x++)
            {
                int i = z * grid.nx + x;
                float seed = x > 0 ? grid.ground[i - 1] : (z > z0 || seedFromAbove) && z > 0 ? grid.ground[i - grid.nx] : float.NaN;
                float h = float.NaN;
                bool done = false;
                if (!float.IsNaN(seed))
                {
                    // on the full scan's lattice, so a windowed column brackets (and bisects) exactly as a full scan
                    // would: the heights do not depend on which neighbour seeded them (or on the thread count)
                    float lo = bottom + Mathf.Max(0, Mathf.FloorToInt((seed - kWindow - bottom) / kScanStep)) * kScanStep;
                    int count = Mathf.Min(winCount, Mathf.CeilToInt((top - lo) / kScanStep) + 1);
                    if (count >= 2)
                    {
                        SampleColumn(field, grid, i, lo, count, col);
                        if (!(col[count - 1] > 0f) && TopCrossing(field, grid, i, lo, count, col, out h)) { done = true; windowed++; }
                    }
                }
                if (!done)
                {
                    SampleColumn(field, grid, i, bottom, fullCount, col);
                    if (col[fullCount - 1] > 0f) h = bottom + (fullCount - 1) * kScanStep;   // solid at the top of the scan: a wall
                    else if (!TopCrossing(field, grid, i, bottom, fullCount, col, out h)) h = float.NaN;
                    full++;
                }
                grid.ground[i] = h;
            }
        }
    }

    // col[k] = the field at height lo + k * kScanStep along the column (filterWidth = the step).
    static void SampleColumn(DensityField field, PourHeightGrid g, int i, float lo, int count, float[] col)
    {
        Vector3 b = g.ColumnBase(i);
        if (g.AxisAligned) { field.SampleGrid(new Vector3(b.x, b.y + lo, b.z), 1, count, 1, kScanStep, col); return; }
        for (int k = 0; k < count; k++) col[k] = field.Sample(b + g.up * (lo + k * kScanStep), kScanStep);
    }

    // The topmost solid-under-air pair in col[0..count), bisected on the unfiltered field.
    static bool TopCrossing(DensityField field, PourHeightGrid g, int i, float lo0, int count, float[] col, out float h)
    {
        h = float.NaN;
        Vector3 b = g.ColumnBase(i);
        for (int k = count - 2; k >= 0; k--)
        {
            if (!(col[k] > 0f) || col[k + 1] > 0f) continue;
            float lo = lo0 + k * kScanStep, hi = lo + kScanStep;   // lo solid, hi air
            for (int r = 0; r < kRefine; r++)
            {
                float mid = 0.5f * (lo + hi);
                if (field.Sample(b + g.up * mid, 0f) > 0f) lo = mid; else hi = mid;
            }
            h = 0.5f * (lo + hi);
            return true;
        }
        return false;
    }

    // ---- fill - spill - merge ------------------------------------------------------------------------------

    struct Heap
    {
        float[] _k; int[] _v; int _n;
        public int Count => _n;
        public void Init(int cap) { _k = new float[Mathf.Max(16, cap)]; _v = new int[_k.Length]; _n = 0; }
        public void Clear() => _n = 0;
        static bool Less(float ka, int va, float kb, int vb) => ka < kb || (ka == kb && va < vb);
        public void Push(float k, int v)
        {
            if (_n == _k.Length) { Array.Resize(ref _k, _n * 2); Array.Resize(ref _v, _n * 2); }
            int i = _n++;
            while (i > 0)
            {
                int p = (i - 1) >> 1;
                if (!Less(k, v, _k[p], _v[p])) break;
                _k[i] = _k[p]; _v[i] = _v[p]; i = p;
            }
            _k[i] = k; _v[i] = v;
        }
        public void Pop(out float k, out int v)
        {
            k = _k[0]; v = _v[0];
            float lk = _k[--_n]; int lv = _v[_n];
            int i = 0;
            while (true)
            {
                int c = 2 * i + 1;
                if (c >= _n) break;
                if (c + 1 < _n && Less(_k[c + 1], _v[c + 1], _k[c], _v[c])) c++;
                if (!Less(_k[c], _v[c], lk, lv)) break;
                _k[i] = _k[c]; _v[i] = _v[c]; i = c;
            }
            _k[i] = lk; _v[i] = lv;
        }
    }

    // D8 for routing; the first four (the 4-neighbourhood) for filling and lake labels
    static readonly int[] kDx = { 0, -1, 1, 0, -1, 1, -1, 1 };
    static readonly int[] kDz = { -1, 0, 0, 1, -1, -1, 1, 1 };
    static readonly float[] kDist = { 1f, 1f, 1f, 1f, 1.41421356f, 1.41421356f, 1.41421356f, 1.41421356f };
    const int kFill = 4;

    sealed class Sim
    {
        public PourHeightGrid g;
        public float[] s;           // water surface (ground where dry), relative to the grid centre; NaN columns stay NaN
        public int[] stamp, parent;
        public int stampNow;
        public Heap heap;
        public List<int> lake = new List<int>();
        public double cellArea;
        public List<Event> events = new List<Event>();
        public List<(int pit, float level)> drains = new List<(int, float)>();   // the draining lake's pit
    }

    // One routing: the path from `from` (a lake's saddle cell, or -1 with the source cell first) to a pit or off grid.
    struct Event
    {
        public int source;         // which source's water
        public int fromCell;       // saddle (a lake cell), -1 = a source
        public int fromPit;        // the pit of the lake it spills from (wet at fromLevel while that lake stands)
        public float fromLevel;
        public List<int> path;     // cells, first = the start
        public int endCell;        // the pit, -1 = off the grid
        public double volume;
    }

    enum FloodEnd { Done, Spill, Drain }

    public static void Simulate(PourHeightGrid g, IList<PourSource> sources, PourSettings settings, PourResult result)
    {
        result.grid = g;
        var sim = new Sim
        {
            g = g, s = (float[])g.ground.Clone(), stamp = new int[g.Count], parent = new int[g.Count],
            cellArea = (double)g.cellSize * g.cellSize,
        };
        sim.heap.Init(1024);
        int maxParcels = settings.maxParcels > 0 ? settings.maxParcels : 4096;

        if (sources != null)
            for (int si = 0; si < sources.Count; si++)
            {
                var src = sources[si];
                if (src.volume <= 0) continue;
                result.poured += src.volume;
                if (!g.TryCell(src.position, out int start))
                {
                    Debug.LogWarning($"[WaterPour] Source at {src.position} is outside the grid; its {src.volume:F0} m3 are lost.");
                    continue;
                }
                int cell = start, fromCell = -1, fromPit = -1;
                float fromLevel = float.NaN;
                double v = src.volume;
                while (v > 0)
                {
                    if (result.parcels >= maxParcels) { result.truncated = true; break; }
                    result.parcels++;
                    var path = Descend(sim, cell, out bool offGrid);
                    if (fromCell >= 0) path.Insert(0, fromCell);
                    var ev = new Event { source = si, fromCell = fromCell, fromPit = fromPit, fromLevel = fromLevel, path = path,
                                         endCell = offGrid ? -1 : path[path.Count - 1], volume = v };
                    sim.events.Add(ev);
                    if (offGrid) { result.drained += v; break; }

                    var end = Flood(sim, ev.endCell, ref v, out int saddle, out int outCell, out float level);
                    if (end == FloodEnd.Done) break;
                    if (end == FloodEnd.Drain)
                    {
                        sim.drains.Add((ev.endCell, level));
                        sim.events.Add(new Event { source = si, fromCell = saddle, fromPit = ev.endCell, fromLevel = level,
                                                   path = new List<int> { saddle }, endCell = -1, volume = v });
                        result.drained += v;
                        break;
                    }
                    fromCell = saddle; fromPit = ev.endCell; fromLevel = level; cell = outCell;   // spill on from the saddle
                }
            }

        Collect(sim, result);
    }

    // Steepest descent (D8) over the surface from `cell` (included) to a cell with no lower neighbour; offGrid when it
    // reaches an edge cell or a column without ground.
    static List<int> Descend(Sim sim, int cell, out bool offGrid)
    {
        var g = sim.g;
        var path = new List<int> { cell };
        offGrid = false;
        for (int guard = 0; guard < g.Count; guard++)
        {
            if (g.IsEdge(cell) || float.IsNaN(sim.s[cell])) { offGrid = true; return path; }
            int x = cell % g.nx, z = cell / g.nx;
            float sc = sim.s[cell], best = 0f;
            int next = -1;
            for (int k = 0; k < 8; k++)
            {
                int n = (z + kDz[k]) * g.nx + x + kDx[k];   // interior cell: all 8 neighbours exist
                float sn = sim.s[n];
                float slope = float.IsNaN(sn) ? float.PositiveInfinity : (sc - sn) / kDist[k];
                if (slope > best + 1e-7f) { best = slope; next = n; }
            }
            if (next < 0) return path;   // the pit
            cell = next;
            path.Add(cell);
        }
        return path;
    }

    // Priority-Flood (4-connected) from `pit` over the surface with `volume` of water. Done: the volume is stored
    // (volume = 0). Spill: the lake is full at `level`; `saddle` is the lake cell the water leaves over, `outCell`
    // the lower cell beyond it, `volume` what is left. Drain: the lake took in an edge cell (`saddle`) and overflows
    // off the grid at `level` with `volume` left. The lake's water is written into the surface in every case.
    static FloodEnd Flood(Sim sim, int pit, ref double volume, out int saddle, out int outCell, out float level)
    {
        var g = sim.g;
        saddle = outCell = -1;
        int st = ++sim.stampNow;
        sim.heap.Clear();
        sim.lake.Clear();
        sim.heap.Push(sim.s[pit], pit);
        sim.stamp[pit] = st;
        sim.parent[pit] = -1;
        double L = sim.s[pit], left = volume;
        FloodEnd end = FloodEnd.Done;
        while (sim.heap.Count > 0)
        {
            sim.heap.Pop(out float sc, out int c);
            if (sc < L - kFlat)   // lower than the water: it runs out over the parent cell
            {
                saddle = sim.parent[c]; outCell = c;
                end = FloodEnd.Spill;
                break;
            }
            if (sc > L && sim.lake.Count > 0)
            {
                double need = sim.lake.Count * sim.cellArea * (sc - L);
                if (left <= need) { L += left / (sim.lake.Count * sim.cellArea); left = 0; break; }
                left -= need;
            }
            if (sc > L) L = sc;
            sim.lake.Add(c);
            if (g.IsEdge(c)) { saddle = c; end = FloodEnd.Drain; break; }
            int x = c % g.nx, z = c / g.nx;
            for (int k = 0; k < kFill; k++)
            {
                int n = (z + kDz[k]) * g.nx + x + kDx[k];   // c is interior (edges end the flood above)
                if (sim.stamp[n] == st) continue;
                sim.stamp[n] = st;
                sim.parent[n] = c;
                sim.heap.Push(float.IsNaN(sim.s[n]) ? float.NegativeInfinity : sim.s[n], n);
            }
        }
        level = (float)L;
        foreach (int i in sim.lake) sim.s[i] = level;   // every lake cell is at or under L
        volume = left;
        return end;
    }

    // Lakes = 4-connected wet cells of one level; spill paths from the routing events. A routing that ends on ground
    // which kept no water (a flat it crossed) is spliced into the routing that leaves it; paths a later merge put
    // under water are dropped; repeated spills over one saddle into one lake are summed.
    static void Collect(Sim sim, PourResult result)
    {
        var g = sim.g;
        int n = g.Count;
        float baseLevel = g.BaseLevel;
        var label = new int[n];
        for (int i = 0; i < n; i++) label[i] = -1;
        bool Wet(int i) => !float.IsNaN(g.ground[i]) && sim.s[i] > g.ground[i] + kFlat;
        var lakes = new List<PouredLake>();
        var stack = new Stack<int>();
        for (int i = 0; i < n; i++)
        {
            if (label[i] >= 0 || !Wet(i)) continue;
            float lvl = sim.s[i];
            var lake = new PouredLake { Index = lakes.Count, up = g.up };
            int id = lakes.Count;
            float minU = float.MaxValue, minV = float.MaxValue, maxU = float.MinValue, maxV = float.MinValue;
            int pit = i;
            label[i] = id; stack.Push(i);
            while (stack.Count > 0)
            {
                int c = stack.Pop();
                lake.cells++;
                lake.gridCells.Add(c);
                lake.volume += (lvl - g.ground[c]) * sim.cellArea;
                if (g.ground[c] < g.ground[pit] || (g.ground[c] == g.ground[pit] && c < pit)) pit = c;
                Vector2 uv = g.CellUV(c);
                float h = 0.5f * g.cellSize;
                minU = Mathf.Min(minU, uv.x - h); maxU = Mathf.Max(maxU, uv.x + h);
                minV = Mathf.Min(minV, uv.y - h); maxV = Mathf.Max(maxV, uv.y + h);
                int x = c % g.nx, z = c / g.nx;
                for (int k = 0; k < kFill; k++)
                {
                    int xx = x + kDx[k], zz = z + kDz[k];
                    if (xx < 0 || zz < 0 || xx >= g.nx || zz >= g.nz) continue;
                    int m = zz * g.nx + xx;
                    if (label[m] >= 0 || !Wet(m) || Mathf.Abs(sim.s[m] - lvl) > kFlat) continue;
                    label[m] = id; stack.Push(m);
                }
            }
            lake.gridCells.Sort();
            lake.pit = g.CellCentre(pit);
            lake.maxDepth = lvl - g.ground[pit];
            lake.poolLevel = baseLevel + lvl;
            lake.level = lake.poolLevel;
            lake.boundsMin = new Vector2(minU, minV);
            lake.boundsMax = new Vector2(maxU, maxV);
            lakes.Add(lake);
            result.held += lake.volume;
        }

        // the lake that spilled at `lvl` (relative) from the flood of `pit`: the pit's lake while it still stands at
        // that level (-1 when a later merge raised it - the saddle is under water now - or it held no water)
        int LakeAt(int pit, float lvl) =>
            pit >= 0 && label[pit] >= 0 && Mathf.Abs(sim.s[pit] - lvl) <= kFlat ? label[pit] : -1;

        foreach (var (pit, lvl) in sim.drains)
        {
            int l = LakeAt(pit, lvl);
            if (l >= 0) { lakes[l].drained = true; lakes[l].full = true; }
        }

        var bySaddle = new Dictionary<long, SpillPath>();
        List<int> carry = null;       // a routing that ended on a dry flat, waiting for the routing that leaves it
        int carryFrom = -1, carryEnd = -1, carrySource = -1;
        double carryVolume = 0;

        void Emit(List<int> path, int from, int to, double volume, long key)
        {
            if (from >= 0 && to == from) return;   // merged: the path is inside its own lake
            if (from >= 0) lakes[from].full = true;
            if (bySaddle.TryGetValue(key, out var existing) && existing.toLake == to)
            {
                existing.volume += volume;
                return;
            }
            var sp = new SpillPath { fromLake = from, toLake = to, volume = volume };
            foreach (int c in path) sp.points.Add(g.CellCentre(c));
            if (to == SpillPath.OffGrid) sp.points.Add(OffGridPoint(g, path[path.Count - 1]));
            bySaddle[key] = sp;
            result.spills.Add(sp);
        }
        void FlushCarry()
        {
            if (carry != null) Emit(carry, carryFrom, SpillPath.Dry, carryVolume, -1L - carry[0]);
            carry = null;
        }

        foreach (var ev in sim.events)
        {
            int from = -1;
            bool spliced = false;
            var path = ev.path;
            if (ev.fromCell >= 0)
            {
                from = LakeAt(ev.fromPit, ev.fromLevel);
                if (from < 0 && carry != null && carrySource == ev.source && ev.fromPit == carryEnd)
                {
                    // leaving the dry flat the previous routing ended on: one path from where that one started
                    path = new List<int>(carry);
                    path.AddRange(ev.path);
                    from = carryFrom;
                    spliced = true;
                }
                else if (from < 0 && label[ev.fromPit] >= 0) { FlushCarry(); continue; }   // raised past this saddle later: under water
            }
            if (!spliced) FlushCarry();
            carry = null;
            long key = spliced ? -1L - path[0] : ev.fromCell >= 0 ? ev.fromCell : -1L - path[0];
            if (ev.endCell >= 0 && label[ev.endCell] < 0)
            {
                carry = path; carryFrom = from; carryEnd = ev.endCell; carrySource = ev.source; carryVolume = ev.volume;
                continue;
            }
            int to = ev.endCell >= 0 ? label[ev.endCell] : SpillPath.OffGrid;
            Emit(path, from, to, ev.volume, key);
        }
        FlushCarry();

        // largest first (stable on the scan order), then re-index the paths
        var order = new List<PouredLake>(lakes);
        order.Sort((a, b) => a.volume != b.volume ? b.volume.CompareTo(a.volume) : a.Index.CompareTo(b.Index));
        var remap = new int[lakes.Count];
        for (int i = 0; i < order.Count; i++) { remap[order[i].Index] = i; order[i].Index = i; }
        foreach (var sp in result.spills)
        {
            if (sp.fromLake >= 0) sp.fromLake = remap[sp.fromLake];
            if (sp.toLake >= 0) sp.toLake = remap[sp.toLake];
        }
        result.lakes.AddRange(order);
    }

    // Where a path leaving the grid at `cell` goes: one cell further out over the nearest edge (on the same ground).
    static Vector3 OffGridPoint(PourHeightGrid g, int cell)
    {
        Vector3 p = g.CellCentre(cell);
        int x = cell % g.nx, z = cell / g.nx;
        int dx = x == 0 ? -1 : x == g.nx - 1 ? 1 : 0, dz = z == 0 ? -1 : z == g.nz - 1 ? 1 : 0;
        if (dx == 0 && dz == 0) return p;   // a column without ground inside the grid
        return p + (g.tangent * dx + g.bitangent * dz) * g.cellSize;
    }

    // ---- footprints on the real field ----------------------------------------------------------------------

    // WaterFlood.Fill at each lake's level, for the largest maxFootprints lakes at least minLakeDepth deep, yielding
    // after every fill. A full lake is drawn fullMargin under its spill level. The drawn water must stay inside the
    // lake's mask - its grid cells widened by maskDilate cells, clipped to the grid - drained lakes included; a fine
    // wet cell outside it means the fill escaped through a gap the coarse grid missed, and the level is bisected down
    // (to 5 cm) until it holds.
    public static IEnumerator BuildFootprintsRoutine(DensityField field, PourResult result, PourSettings s, bool yieldFrames)
    {
        if (field == null || result.grid == null) yield break;
        int built = 0, max = s.maxFootprints > 0 ? s.maxFootprints : 8;
        float fine = s.fineCellSize > 0f ? s.fineCellSize : WaterFlood.DefaultCellSize;
        int dilate = Mathf.Max(0, s.maskDilate);
        foreach (var lake in result.lakes)
        {
            if (built >= max) break;
            if (lake.maxDepth < s.minLakeDepth) continue;
            built++;
            var it = BuildFootprintRoutine(field, result, lake, s.fullMargin, fine, dilate);
            while (it.MoveNext()) if (yieldFrames) yield return null;
        }
    }

    // The lake's mask on the grid: its cells dilated by `dilate` (Chebyshev), clipped to the grid.
    public static bool[] LakeMask(PourHeightGrid g, PouredLake lake, int dilate)
    {
        var mask = new bool[g.Count];
        foreach (int c in lake.gridCells)
        {
            int x = c % g.nx, z = c / g.nx;
            for (int dz = -dilate; dz <= dilate; dz++)
                for (int dx = -dilate; dx <= dilate; dx++)
                {
                    int xx = x + dx, zz = z + dz;
                    if (xx >= 0 && zz >= 0 && xx < g.nx && zz < g.nz) mask[zz * g.nx + xx] = true;
                }
        }
        return mask;
    }

    // Whether any wet cell of `f` lies outside the mask (or off the grid).
    public static bool Escapes(PourHeightGrid g, bool[] mask, WaterFootprint f)
    {
        float c = f.cellSize;
        for (int y = 0; y < f.height; y++)
            for (int x = 0; x < f.width; x++)
            {
                if (!f.wet[y * f.width + x]) continue;
                Vector3 p = f.origin + f.tangent * ((x + 0.5f) * c) + f.bitangent * ((y + 0.5f) * c);
                if (!g.TryCell(p, out int i) || !mask[i]) return true;
            }
        return false;
    }

    // One lake's footprint; yields after every WaterFlood.Fill.
    static IEnumerator BuildFootprintRoutine(DensityField field, PourResult result, PouredLake lake, float fullMargin, float fine, int dilate)
    {
        var g = result.grid;
        var mask = LakeMask(g, lake, dilate);
        // the fill's half-size: far enough from the pit to cover the whole mask, plus one fine cell
        Vector2 pit = g.ToPlane(lake.pit);
        float d = g.cellSize * (dilate + 0.5f);
        float ext = Mathf.Max(Mathf.Max(pit.x - lake.boundsMin.x, lake.boundsMax.x - pit.x),
                              Mathf.Max(pit.y - lake.boundsMin.y, lake.boundsMax.y - pit.y)) + d + fine;
        float pitLevel = Vector3.Dot(lake.pit, lake.up);
        float level = lake.full ? lake.poolLevel - Mathf.Max(0f, fullMargin) : lake.poolLevel;
        if (level <= pitLevel + 0.05f) level = Mathf.Min(lake.poolLevel, pitLevel + 0.06f);
        var body = new WaterBodyDesc { centre = lake.pit, up = lake.up, radii = new Vector2(ext, ext) / WaterFlood.DefaultExtentPerRadius };

        WaterFootprint Fill(float lvl) { body.level = lvl; result.footprintFills++; return WaterFlood.Fill(field, body, fine, ext); }

        var fp = Fill(level);
        yield return null;
        if (fp.wetCount > 0 && Escapes(g, mask, fp))
        {
            float lo = pitLevel, hi = level;   // lo holds (no water), hi escapes
            WaterFootprint good = null;
            for (int i = 0; i < 12 && hi - lo > 0.05f; i++)
            {
                float mid = 0.5f * (lo + hi);
                var f = Fill(mid);
                yield return null;
                if (f.wetCount > 0 && !Escapes(g, mask, f)) { lo = mid; good = f; } else hi = mid;
            }
            if (good == null)
            {
                Debug.LogWarning($"[WaterPour] Lake at {lake.pit} ({lake.cells} grid cells, {lake.maxDepth:F2} m deep): the drawn water escapes its " +
                                 $"{g.cellSize} m grid cells at every level down to its bed; not drawn. A finer grid (smaller cell size) would resolve it.");
                lake.footprint = null;
                yield break;
            }
            Debug.Log($"[WaterPour] Lake at {lake.pit}: the drawn water escaped its {g.cellSize} m grid cells at level {level:F2} " +
                      $"(a gap between grid samples{(lake.drained ? ", or the ground falling away past the grid edge" : "")}); drawn at {lo:F2}.");
            level = lo; fp = good;
        }
        lake.level = level;
        lake.footprint = fp.wetCount > 0 ? fp : null;
    }
}
