using System;
using System.Collections.Generic;
using UnityEngine;

// GPU column extraction for the water field (Shaders/Water/Field/WaterColumns.compute): the same intervals as
// WaterGrid.BuildCpu, but the density comes from TerrainGpuSampler on the GPU. Unedited terrain only: the GPU sampler
// does not see terrain edits (TerrainGpuMesher.CanMesh). An edited tile is still built on the GPU, and the CPU then
// redoes only its edited columns (EditedColumnRect, RectScratch + BuildCpu on a worker, CopyRect; WaterField.FinishTile),
// or the whole tile when they are over kPatchMaxFraction of it (perf Task 8).
// The tile build itself is WaterColumnsGpuBuilder; it stays on the GPU (perf Task 7).
public static class WaterColumnsGpu
{
    public const int TileSize = 64;
    // An edited rect over this fraction of the tile's columns rebuilds the whole tile on the CPU (BuildCpu), as before.
    public const float kPatchMaxFraction = 0.5f;

    // Tile (tileI, tileJ) of an n x n window, in columns (the last row/column of tiles may be partial).
    public static RectInt TileRect(int n, int tileI, int tileJ)
    {
        int i0 = tileI * TileSize, j0 = tileJ * TileSize;
        return new RectInt(i0, j0, Mathf.Max(0, Mathf.Min(TileSize, n - i0)), Mathf.Max(0, Mathf.Min(TileSize, n - j0)));
    }

    // True when rect covers more than kPatchMaxFraction of the tile's columns.
    public static bool PatchTooLarge(RectInt rect, RectInt tile) =>
        (long)rect.width * rect.height > kPatchMaxFraction * ((long)tile.width * tile.height);

    [ThreadStatic] static List<Bounds> s_regions;

    // The columns of tile (tileI, tileJ) that terrain edits can have changed: over the physical and visual caches (the same
    // caches as ColumnsEdited), every occupied edit region overlapping the tile's box (CollectRegionBounds, so each region
    // grown by one voxel), as columns floor((min - Origin) / Cell) - 1 .. floor((max - Origin) / Cell) + 1 (the padding
    // OnTerrainEdited uses), unioned and clipped to the tile. Conservative: outside the rect every sample BuildCpu takes
    // has zero edit delta, so there the modified field's columns are the base field's. False when no region overlaps.
    public static bool EditedColumnRect(TerrainModificationSystem mods, WaterGrid g, int tileI, int tileJ, out RectInt rect)
    {
        rect = default;
        if (mods == null || g == null) return false;
        if (tileI < 0 || tileJ < 0 || tileI * TileSize >= g.N || tileJ * TileSize >= g.N) return false;
        var tile = TileRect(g.N, tileI, tileJ);
        // y: the whole scan; BuildCpu's last sample can lie up to one ScanStep above ScanTop
        var min = new Vector3(g.Origin.x + tile.x * g.Cell, g.Origin.y, g.Origin.z + tile.y * g.Cell);
        var max = new Vector3(min.x + tile.width * g.Cell, g.ScanTop + g.ScanStep, min.z + tile.height * g.Cell);
        var boxes = s_regions ??= new List<Bounds>();
        boxes.Clear();
        mods.physical?.CollectRegionBounds(min, max, boxes);
        mods.visual?.CollectRegionBounds(min, max, boxes);
        if (boxes.Count == 0) return false;
        int i0 = int.MaxValue, j0 = int.MaxValue, i1 = int.MinValue, j1 = int.MinValue;
        foreach (var b in boxes)
        {
            i0 = Mathf.Min(i0, Mathf.FloorToInt((b.min.x - g.Origin.x) / g.Cell) - 1);
            i1 = Mathf.Max(i1, Mathf.FloorToInt((b.max.x - g.Origin.x) / g.Cell) + 1);
            j0 = Mathf.Min(j0, Mathf.FloorToInt((b.min.z - g.Origin.z) / g.Cell) - 1);
            j1 = Mathf.Max(j1, Mathf.FloorToInt((b.max.z - g.Origin.z) / g.Cell) + 1);
        }
        boxes.Clear();
        i0 = Mathf.Max(i0, tile.x); j0 = Mathf.Max(j0, tile.y);
        i1 = Mathf.Min(i1, tile.xMax - 1); j1 = Mathf.Min(j1, tile.yMax - 1);
        if (i1 < i0 || j1 < j0) return false;
        rect = new RectInt(i0, j0, i1 - i0 + 1, j1 - j0 + 1);
        return true;
    }

    // A scratch grid standing for rect r of g, to rebuild it on the CPU with BuildCpu(f, 0, 0, r.width - 1, r.height - 1):
    // its (0, 0) column is g's column (r.x, r.y), and only g's real border gets the drain flag (EdgeI/EdgeJ/EdgeN).
    public static WaterGrid RectScratch(WaterGrid g, RectInt r) =>
        new WaterGrid(new Vector3(g.Origin.x + r.x * g.Cell, g.Origin.y, g.Origin.z + r.y * g.Cell), Mathf.Max(r.width, r.height), g.Cell, g.ScanTop)
        { ScanStep = g.ScanStep, EdgeI = r.x, EdgeJ = r.y, EdgeN = g.N };

    // Copies a RectScratch's columns (Floor/Ceil/Flags, RawCounts, Manning) into rect r of g. Links are left alone: the
    // caller relinks r grown by 1.
    public static void CopyRect(WaterGrid sc, WaterGrid g, RectInt r)
    {
        int L = WaterColumns.Layers;
        for (int j = r.y; j < r.yMax; j++)
            for (int i = r.x; i < r.xMax; i++)
            {
                int dst = g.Index(i, j, 0), src = sc.Index(i - r.x, j - r.y, 0);
                for (int l = 0; l < L; l++)
                {
                    g.Floor[dst + l] = sc.Floor[src + l]; g.Ceil[dst + l] = sc.Ceil[src + l]; g.Flags[dst + l] = sc.Flags[src + l];
                }
                int gc = j * g.N + i, sc0 = (j - r.y) * sc.N + (i - r.x);
                g.RawCounts[gc] = sc.RawCounts[sc0];
                g.Manning[gc] = sc.Manning[sc0];
            }
    }

    // The Manning of the tile's columns from the CPU field (the GPU build's fallback when it cannot weigh the biomes
    // itself): WaterGrid.ManningFor of the surface hardness at the topmost kept floor, 0.035 for a column without
    // layers. Needs the tile's Floor and RawCounts in the CPU grid. The rect is clamped to the grid.
    public static void CpuManning(WaterGrid g, DensityField field, RectInt tile)
    {
        int L = WaterColumns.Layers;
        int i0 = Mathf.Max(0, tile.x), j0 = Mathf.Max(0, tile.y);
        int i1 = Mathf.Min(g.N, tile.xMax), j1 = Mathf.Min(g.N, tile.yMax);
        for (int j = j0; j < j1; j++)
            for (int i = i0; i < i1; i++)
            {
                int gc = j * g.N + i, dst = g.Index(i, j, 0);
                int n = Mathf.Min(g.RawCounts[gc], L);
                float hardness = 0f;
                if (field != null && n > 0)
                    hardness = field.SurfaceHardness(new Vector3(g.Origin.x + (i + 0.5f) * g.Cell, g.Floor[dst + n - 1],
                                                                 g.Origin.z + (j + 0.5f) * g.Cell));
                g.Manning[gc] = n > 0 ? WaterGrid.ManningFor(hardness) : 0.035f;
            }
    }

    // True if the physical or visual edit cache has a region overlapping the tile's world box. Uses the caches' own
    // coarse region occupancy (OverlapsBounds), so it is conservative at region granularity.
    public static bool ColumnsEdited(TerrainModificationSystem mods, WaterGrid g, int tileI, int tileJ)
    {
        if (mods == null) return false;
        if (tileI < 0 || tileJ < 0 || tileI * TileSize >= g.N || tileJ * TileSize >= g.N) return false;
        int i0 = tileI * TileSize, j0 = tileJ * TileSize;
        int tw = Mathf.Min(TileSize, g.N - i0), th = Mathf.Min(TileSize, g.N - j0);
        var min = new Vector3(g.Origin.x + i0 * g.Cell, g.Origin.y, g.Origin.z + j0 * g.Cell);
        var max = new Vector3(min.x + tw * g.Cell, g.ScanTop, min.z + th * g.Cell);
        return (mods.physical != null && mods.physical.OverlapsBounds(min, max))
            || (mods.visual != null && mods.visual.OverlapsBounds(min, max));
    }
}

// One GPU tile build, resident on the GPU (perf Task 7): the terrain density of the tile's columns (TerrainGpuSampler,
// one 1 x count x 1 request per column, into a grow-only buffer), CSExtract straight into the sim's Floor/Ceil/Flags/
// Manning and this builder's raw counts, CSLink over the tile grown by 1, and the ordered async copy of the grown rect
// (WaterColumnsMirror.Request, owned = the tile, tag = the tile index). Nothing is read back here; the tile's CPU
// columns arrive when its mirror request lands. Manning: from the biome weights the sampler's flat column cache holds
// for each column, against BiomeHardness; where either is missing (a planet, the cache off, not a biome world) CSExtract
// writes 0.035 and `cpuManning` tells the caller to run WaterColumnsGpu.CpuManning once the tile's columns are on the
// CPU, then upload the tile.
public sealed class WaterColumnsGpuBuilder : IDisposable
{
    readonly ComputeShader _cs;
    readonly WaterFieldSim _sim;
    readonly WaterColumnsMirror _mirror;
    readonly int _kExtract = -1;
    readonly List<TerrainGpuSampler.Request> _reqs = new List<TerrainGpuSampler.Request>(WaterColumnsGpu.TileSize * WaterColumnsGpu.TileSize);
    readonly float[] _hardness = new float[TerrainGpuSampler.MaxBiomes];
    ComputeBuffer _dens, _hardnessBuf, _dummyCache;

    // N x N ints, the raw interval count of every column CSExtract wrote (zero elsewhere).
    public ComputeBuffer RawBuffer { get; private set; }
    // Main-thread ms of the last Dispatch (requests, density, extract, link, mirror request).
    public float LastDispatchMs { get; private set; }
    public bool Available => _kExtract >= 0 && _sim != null && _mirror != null && _mirror.Available && RawBuffer != null;

    public WaterColumnsGpuBuilder(ComputeShader columns, WaterFieldSim sim, WaterColumnsMirror mirror)
    {
        _cs = columns; _sim = sim; _mirror = mirror;
        if (columns == null || sim == null || !columns.HasKernel("CSExtract")) return;
        _kExtract = columns.FindKernel("CSExtract");
        int n = sim.Grid.N;
        RawBuffer = new ComputeBuffer(n * n, sizeof(int));
        RawBuffer.SetData(new int[n * n]);
        _hardnessBuf = new ComputeBuffer(TerrainGpuSampler.MaxBiomes, sizeof(float));
        _hardnessBuf.SetData(_hardness);
        _dummyCache = new ComputeBuffer(1, sizeof(float));
    }

    // Hardness of the field's biomes, by slot (0 for a null slot), of a BiomeDensityField or of a ModifiedDensityField
    // whose source is one; null for any other field. At most TerrainGpuSampler.MaxBiomes slots, as the GPU blend.
    public static float[] BiomeHardness(DensityField field)
    {
        var bdf = field as BiomeDensityField;
        if (bdf == null && field is ModifiedDensityField m) bdf = m.source as BiomeDensityField;
        if (bdf == null) return null;
        int n = bdf.biomes != null ? Mathf.Min(bdf.biomes.Length, TerrainGpuSampler.MaxBiomes) : 0;
        var h = new float[n];
        for (int i = 0; i < n; i++) h[i] = bdf.biomes[i] != null ? bdf.biomes[i].hardness : 0f;
        return h;
    }

    // Builds tile (tileI, tileJ) of g (the sim's grid) on the GPU. False when the world is not GPU-capable or a
    // dispatch fails: build the tile on the CPU (nothing was requested from the mirror then).
    public bool Dispatch(TerrainGpuSampler sampler, WaterGrid g, int tileI, int tileJ, DensityField field, out bool cpuManning)
    {
        cpuManning = true;
        if (!Available || sampler == null || g == null || g != _sim.Grid || !sampler.IsWorldGpuCapable) return false;
        int S = WaterColumnsGpu.TileSize;
        int i0 = tileI * S, j0 = tileJ * S;
        if (i0 < 0 || j0 < 0 || i0 >= g.N || j0 >= g.N) return false;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int tw = Mathf.Min(S, g.N - i0), th = Mathf.Min(S, g.N - j0);
        int cols = tw * th;
        int count = Mathf.CeilToInt((g.ScanTop - g.Origin.y) / g.ScanStep) + 1;

        _reqs.Clear();
        for (int j = 0; j < th; j++)
            for (int i = 0; i < tw; i++)
                _reqs.Add(new TerrainGpuSampler.Request
                {
                    origin = new Vector3(g.Origin.x + (i0 + i + 0.5f) * g.Cell, g.Origin.y, g.Origin.z + (j0 + j + 0.5f) * g.Cell),
                    step = g.ScanStep, countX = 1, countY = count, countZ = 1,
                });
        try
        {
            int need = cols * count;
            if (_dens == null || _dens.count < need)
            {
                _dens?.Release();
                _dens = new ComputeBuffer(need, sizeof(float));
            }
            if (!sampler.DispatchGrids(_reqs, _dens, out _)) return false;

            ComputeBuffer cache = sampler.LastFlatColumnCache;
            float[] hard = cache != null ? BiomeHardness(field) : null;
            bool gpuManning = cache != null && hard != null;
            int hn = 0;
            if (gpuManning)
            {
                Array.Clear(_hardness, 0, _hardness.Length);
                hn = Mathf.Min(hard.Length, _hardness.Length);
                Array.Copy(hard, _hardness, hn);
                _hardnessBuf.SetData(_hardness);
            }

            RunExtract(_dens, gpuManning ? cache : null, hn, g, i0, j0, tw, th, count, field != null ? field.isoLevel : 0f);

            var tile = new RectInt(i0, j0, tw, th);
            var grown = new RectInt(i0 - 1, j0 - 1, tw + 2, th + 2);
            _mirror.Link(_sim, grown);
            _mirror.Request(_sim, RawBuffer, grown, tile, tileJ * _sim.Tiles + tileI);
            cpuManning = !gpuManning;
            return true;
        }
        catch (Exception e)
        {
            Debug.LogException(e);
            return false;
        }
        finally
        {
            LastDispatchMs = (float)sw.Elapsed.TotalMilliseconds;
        }
    }

    // CSExtract over `dens` (tw * th columns of `count` samples, bottom to top at g.ScanStep from g.Origin.y, one column
    // after another, row by row) into the sim's Floor/Ceil/Flags/Manning at columns (i0.., j0..) and RawBuffer.
    // cache null: no biome weights, Manning 0.035.
    void RunExtract(ComputeBuffer dens, ComputeBuffer cache, int hardnessCount, WaterGrid g, int i0, int j0, int tw, int th,
                    int count, float iso)
    {
        int k = _kExtract, cols = tw * th;
        _cs.SetBuffer(k, "_Density", dens);
        _cs.SetBuffer(k, "_ColumnCache", cache != null ? cache : _dummyCache);
        _cs.SetBuffer(k, "_BiomeHardness", _hardnessBuf);
        _cs.SetBuffer(k, "_Floor", _sim.FloorBuffer);
        _cs.SetBuffer(k, "_Ceil", _sim.CeilBuffer);
        _cs.SetBuffer(k, "_Flags", _sim.FlagsBuffer);
        _cs.SetBuffer(k, "_Manning", _sim.ManningBuffer);
        _cs.SetBuffer(k, "_Raw", RawBuffer);
        _cs.SetInt("_Count", count);
        _cs.SetInt("_Columns", cols);
        _cs.SetInt("_TileW", tw);
        _cs.SetInt("_I0", i0);
        _cs.SetInt("_J0", j0);
        _cs.SetInt("_GridN", g.N);
        _cs.SetInt("_GpuManning", cache != null ? 1 : 0);
        _cs.SetInt("_HardnessCount", cache != null ? hardnessCount : 0);
        _cs.SetFloat("_Iso", iso);
        _cs.SetFloat("_YBottom", g.Origin.y);
        _cs.SetFloat("_Step", g.ScanStep);
        _cs.SetFloat("_MinGap", WaterColumns.MinGap);
        _cs.Dispatch(k, (cols + 63) / 64, 1, 1);
    }

    // Tests: CSExtract alone over density columns the caller wrote into `dens` (RunExtract's layout), no links, no mirror
    // request. Read the result from the sim's buffers and RawBuffer.
    internal bool ExtractNow(ComputeBuffer dens, WaterGrid g, int i0, int j0, int tw, int th, int count, float iso)
    {
        if (!Available || dens == null || g != _sim.Grid || dens.count < tw * th * count) return false;
        RunExtract(dens, null, 0, g, i0, j0, tw, th, count, iso);
        return true;
    }

    public void Dispose()
    {
        _dens?.Release(); _dens = null;
        _hardnessBuf?.Release(); _hardnessBuf = null;
        _dummyCache?.Release(); _dummyCache = null;
        RawBuffer?.Release(); RawBuffer = null;
    }
}
