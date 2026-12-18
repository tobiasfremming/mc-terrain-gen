using System.Collections.Generic;
using UnityEngine;

// GPU column extraction for the water field (Shaders/Water/Field/WaterColumns.compute): the same intervals as
// WaterGrid.BuildCpu, but the density comes from TerrainGpuSampler on the GPU. Unedited terrain only: the GPU sampler
// does not see terrain edits (TerrainGpuMesher.CanMesh), so a tile an edit touches takes BuildCpu (ColumnsEdited).
public static class WaterColumnsGpu
{
    public const int TileSize = 64;

    // Diagnostics of the last BuildTile: density dispatch, extract + readback, CPU hardness + link (ms).
    public static float LastDensityMs, LastExtractMs, LastTailMs;

    // Fills one tile's Floor/Ceil/Flags/RawCounts (and Manning when `field` is given) and relinks the tile grown by 1.
    // Each column is its own 1 x count x 1 request (the grid spacing in x/z differs from the scan step in y), so one
    // dispatch holds up to 64*64*count samples (~7 MB at 0.5 m over 100 m of height); no vertical split is needed
    // for any realistic scan height. False when the world is not GPU-capable or the dispatch fails: use BuildCpu.
    public static bool BuildTile(TerrainGpuSampler sampler, ComputeShader extract, WaterGrid g, int tileI, int tileJ,
                                 DensityField field = null)
    {
        if (sampler == null || extract == null || g == null || !sampler.IsWorldGpuCapable || !extract.HasKernel("CSExtract")) return false;
        int i0 = tileI * TileSize, j0 = tileJ * TileSize;
        if (i0 < 0 || j0 < 0 || i0 >= g.N || j0 >= g.N) return false;
        int tw = Mathf.Min(TileSize, g.N - i0), th = Mathf.Min(TileSize, g.N - j0);
        int cols = tw * th;
        int count = Mathf.CeilToInt((g.ScanTop - g.Origin.y) / g.ScanStep) + 1;

        var reqs = new List<TerrainGpuSampler.Request>(cols);
        for (int j = 0; j < th; j++)
            for (int i = 0; i < tw; i++)
                reqs.Add(new TerrainGpuSampler.Request
                {
                    origin = new Vector3(g.Origin.x + (i0 + i + 0.5f) * g.Cell, g.Origin.y, g.Origin.z + (j0 + j + 0.5f) * g.Cell),
                    step = g.ScanStep, countX = 1, countY = count, countZ = 1,
                });

        int L = WaterColumns.Layers;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        ComputeBuffer dens = null, oFloor = null, oCeil = null, oFlags = null, oRaw = null;
        var fl = new float[cols * L]; var ce = new float[cols * L]; var fg = new uint[cols * L]; var raw = new int[cols];
        try
        {
            dens = new ComputeBuffer(cols * count, sizeof(float));
            if (!sampler.DispatchGrids(reqs, dens, out _)) return false;
            LastDensityMs = (float)sw.Elapsed.TotalMilliseconds; sw.Restart();
            oFloor = new ComputeBuffer(cols * L, sizeof(float));
            oCeil = new ComputeBuffer(cols * L, sizeof(float));
            oFlags = new ComputeBuffer(cols * L, sizeof(uint));
            oRaw = new ComputeBuffer(cols, sizeof(int));
            int k = extract.FindKernel("CSExtract");
            extract.SetBuffer(k, "_Density", dens);
            extract.SetBuffer(k, "_OutFloor", oFloor);
            extract.SetBuffer(k, "_OutCeil", oCeil);
            extract.SetBuffer(k, "_OutFlags", oFlags);
            extract.SetBuffer(k, "_OutRaw", oRaw);
            extract.SetInt("_Count", count);
            extract.SetInt("_Columns", cols);
            extract.SetInt("_TileW", tw);
            extract.SetInt("_I0", i0);
            extract.SetInt("_J0", j0);
            extract.SetInt("_GridN", g.N);
            extract.SetFloat("_Iso", field != null ? field.isoLevel : 0f);
            extract.SetFloat("_YBottom", g.Origin.y);
            extract.SetFloat("_Step", g.ScanStep);
            extract.SetFloat("_MinGap", WaterColumns.MinGap);
            extract.Dispatch(k, (cols + 63) / 64, 1, 1);
            oFloor.GetData(fl); oCeil.GetData(ce); oFlags.GetData(fg); oRaw.GetData(raw); // blocking
            LastExtractMs = (float)sw.Elapsed.TotalMilliseconds; sw.Restart();
        }
        catch (System.Exception e)
        {
            Debug.LogException(e);
            return false;
        }
        finally
        {
            dens?.Dispose(); oFloor?.Dispose(); oCeil?.Dispose(); oFlags?.Dispose(); oRaw?.Dispose();
        }

        for (int j = 0; j < th; j++)
            for (int i = 0; i < tw; i++)
            {
                int c = j * tw + i, gc = (j0 + j) * g.N + i0 + i;
                int dst = g.Index(i0 + i, j0 + j, 0);
                System.Array.Copy(fl, c * L, g.Floor, dst, L);
                System.Array.Copy(ce, c * L, g.Ceil, dst, L);
                System.Array.Copy(fg, c * L, g.Flags, dst, L);
                g.RawCounts[gc] = raw[c];
                float hardness = 0f;
                int n = Mathf.Min(raw[c], L);
                if (field != null && n > 0)
                    hardness = field.SurfaceHardness(new Vector3(g.Origin.x + (i0 + i + 0.5f) * g.Cell, g.Floor[dst + n - 1],
                                                                 g.Origin.z + (j0 + j + 0.5f) * g.Cell));
                g.Manning[gc] = n > 0 ? WaterGrid.ManningFor(hardness) : 0.035f;
            }
        WaterColumns.Link(g, i0 - 1, j0 - 1, i0 + tw, j0 + th);
        LastTailMs = (float)sw.Elapsed.TotalMilliseconds;
        return true;
    }

    // A conservative vertical scan band for a grid over this world: the surface's own height bounds (when the field
    // reports them) down to the cave band's floor when caves are enabled. World-wide, not per tile; falls back to
    // false (caller keeps the grid's own range) when the field gives no bounds.
    public static bool ScanRange(DensityField field, CaveSettings caves, out float lo, out float hi, float margin = 4f)
    {
        lo = hi = 0f;
        if (field == null || !field.TryGetHeightBounds(out float minH, out float maxH)) return false;
        lo = minH - margin; hi = maxH + margin;
        if (caves != null && caves.enabled)
        {
            var net = caves.Network(CaveFrame.Flat, field as ICaveGround);
            if (net != null) lo = Mathf.Min(lo, net.BandLow - margin);
        }
        return true;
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
