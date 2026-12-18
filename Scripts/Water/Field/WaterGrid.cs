using System.Threading;
using UnityEngine;

// CPU mirror of the water field's column data: N x N columns of `WaterColumns.Layers` stacked open-air intervals.
// Origin is the min corner of the window with y = scan bottom; ScanTop is the top of the scan. BuildCpu samples the
// density per column on dedicated worker threads (never Task.Run) and fills Floor/Ceil/Flags/Links/Manning; the GPU
// buffers are uploaded from these arrays. Index = (j*N + i)*Layers + layer.
public sealed class WaterGrid
{
    public int N;
    public float Cell;
    public Vector3 Origin;
    public float ScanTop;
    public float ScanStep = 0.5f;
    public float[] Floor, Ceil, Manning;
    public uint[] Flags, Links;
    public int[] RawCounts;

    public WaterGrid(Vector3 origin, int n, float cell, float scanTop)
    {
        Origin = origin; N = n; Cell = cell; ScanTop = scanTop;
        int c = n * n * WaterColumns.Layers;
        Floor = new float[c]; Ceil = new float[c]; Flags = new uint[c]; Links = new uint[c];
        Manning = new float[n * n]; RawCounts = new int[n * n];
    }

    public int Index(int i, int j, int l) => (j * N + i) * WaterColumns.Layers + l;

    // The valid layer of p's column with the highest floor <= p.y + 1; -1 if none or outside.
    public int CellLayerAt(Vector3 p)
    {
        int i = Mathf.FloorToInt((p.x - Origin.x) / Cell), j = Mathf.FloorToInt((p.z - Origin.z) / Cell);
        if (i < 0 || j < 0 || i >= N || j >= N) return -1;
        int best = -1; float bestFloor = float.NegativeInfinity;
        for (int l = 0; l < WaterColumns.Layers; l++)
        {
            int idx = Index(i, j, l);
            if ((Flags[idx] & WaterColumns.FlagValid) == 0) continue;
            if (Floor[idx] <= p.y + 1f && Floor[idx] > bestFloor) { bestFloor = Floor[idx]; best = l; }
        }
        return best;
    }

    public static float ManningFor(float hardness) => hardness >= 0.7f ? 0.03f : hardness >= 0.3f ? 0.04f : 0.035f;

    public void BuildCpu(DensityField f, int i0, int j0, int i1, int j1, int threads = 6)
    {
        i0 = Mathf.Max(0, i0); j0 = Mathf.Max(0, j0); i1 = Mathf.Min(N - 1, i1); j1 = Mathf.Min(N - 1, j1);
        if (i1 < i0 || j1 < j0) return;
        int count = Mathf.CeilToInt((ScanTop - Origin.y) / ScanStep) + 1;
        float iso = f.isoLevel;
        threads = Mathf.Max(1, threads);
        var ts = new Thread[threads];
        for (int t = 0; t < threads; t++)
        {
            int tt = t;
            ts[t] = new Thread(() =>
            {
                var col = new float[count];
                for (int j = j0 + tt; j <= j1; j += threads)
                    for (int i = i0; i <= i1; i++)
                    {
                        var p = new Vector3(Origin.x + (i + 0.5f) * Cell, Origin.y, Origin.z + (j + 0.5f) * Cell);
                        f.SampleGrid(p, 1, count, 1, ScanStep, col);
                        bool edge = i == 0 || j == 0 || i == N - 1 || j == N - 1;
                        int dst = Index(i, j, 0);
                        int n = WaterColumns.Extract(col, 0, count, iso, Origin.y, ScanStep, Floor, Ceil, Flags, dst, edge, out int raw);
                        RawCounts[j * N + i] = raw;
                        float hardness = 0f; bool has = n > 0;
                        if (has)
                        {
                            int top = dst + n - 1; // topmost kept interval
                            hardness = f.SurfaceHardness(new Vector3(p.x, Floor[top], p.z));
                        }
                        Manning[j * N + i] = has ? ManningFor(hardness) : 0.035f;
                    }
            }) { IsBackground = true, Name = "WaterGrid.columns" };
            ts[t].Start();
        }
        foreach (var t in ts) t.Join();
        WaterColumns.Link(this, i0 - 1, j0 - 1, i1 + 1, j1 + 1);
    }
}
