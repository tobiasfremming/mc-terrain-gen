using UnityEngine;

// Column extraction and neighbour links for the unified water field (docs/superpowers/specs/2026-12-18-unified-water-sim-design.md).
// Water is simulated per (x,z) column on up to `Layers` stacked open-air intervals: the surface and cave levels.
// Extract turns one column of density samples into intervals (floor = solid->air going up, ceiling = air->solid,
// both by linear interpolation of the iso crossing); gaps under MinGap are dropped. A column with more than Layers
// intervals keeps its lowest KeepLow and its topmost Layers - KeepLow (KeepIndex), dropping from the middle: water
// collects at the bottom, in the lakes and halls (and a tunnel may run under a hall), and the top holds the sky and
// the ground under it. History (.superpowers/sdd/water-look-fixes/lake-fill-report.md): 4 layers, the topmost kept -
// a hall under arches lost its lake's interval, a permanent 1 m dry hole (round 1); 4 layers, the lowest 2 and the
// topmost 2 - the holes moved to the middle: a -50 m stream under deeper caves, and a river under a surface arch,
// lost theirs (round 2); 6 layers, the lowest 2 and the topmost 4 (round 3): on the real cave network 1 stream column
// in 22280 loses its interval (3 with an arch over every stream; 8 layers would lose none, at 4/3 of this cost).
// Layers is shared with the GPU: WF_L in WaterColumns.compute must equal it (and the mirror stride follows it).
// Link picks, per direction, which layer of the neighbour column each layer exchanges water with. Pure functions
// over arrays so a worker thread can run them and the GPU kernels can mirror them.
public static class WaterColumns
{
    public const int Layers = 6;   // = WF_L in Shaders/Water/Field/WaterColumns.compute
    public const float MinGap = 1.2f;
    public const float StepUp = 1f;
    public const uint FlagValid = 1u, FlagDrain = 2u, FlagSky = 4u;

    [System.ThreadStatic] static float[] _fl, _ce;
    [System.ThreadStatic] static bool[] _dr;

    static readonly int[] DX = { 1, -1, 0, 0 }, DZ = { 0, 0, 1, -1 };

    // Which interval (bottom up, of cnt) slot l of Layers keeps. Up to Layers: all, in order. More: slots below KeepLow
    // the lowest intervals - from the second when the lowest is open at the scan's bottom (a drain: its water leaves
    // anyway) - and the rest the topmost. CSExtract keeps the same intervals: KeepLow is WF_KEEP_LOW there, and its
    // record of the lowest intervals holds KeepLow + 1 of them, so changing KeepLow means changing both files.
    public const int KeepLow = 2;   // = WF_KEEP_LOW in Shaders/Water/Field/WaterColumns.compute
    public static int KeepIndex(int l, int cnt, bool lowestDrains)
    {
        if (cnt <= Layers) return l;
        if (l < KeepLow) return (lowestDrains ? 1 : 0) + l;
        return cnt - Layers + l;
    }

    // Writes the kept intervals (KeepIndex) into dst..dst+Layers-1, bottom up (unused slots: flags 0); returns how many.
    // rawCount is the interval count before truncation (after dropping thin gaps).
    public static int Extract(float[] density, int offset, int count, float iso, float yBottom, float step,
                              float[] floors, float[] ceils, uint[] flags, int dst, bool edgeColumn, out int rawCount)
    {
        int cap = count / 2 + 2;
        if (_fl == null || _fl.Length < cap) { _fl = new float[cap]; _ce = new float[cap]; _dr = new bool[cap]; }
        float[] fl = _fl, ce = _ce; bool[] dr = _dr;
        int nf = 0, nc = 0;
        bool air = density[offset] - iso <= 0f;
        if (air) { fl[nf] = yBottom; dr[nf] = true; nf++; }
        for (int k = 1; k < count; k++)
        {
            float a = density[offset + k - 1] - iso, b = density[offset + k] - iso;
            bool nowAir = b <= 0f;
            if (nowAir == air) continue;
            float y = yBottom + (k - 1 + a / (a - b)) * step;
            if (nowAir) { fl[nf] = y; dr[nf] = false; nf++; } else ce[nc++] = y;
            air = nowAir;
        }
        if (air) ce[nc++] = 1e6f;

        int cnt = 0;
        for (int k = 0; k < nf; k++)
            if (ce[k] - fl[k] >= MinGap) { fl[cnt] = fl[k]; ce[cnt] = ce[k]; dr[cnt] = dr[k]; cnt++; }
        rawCount = cnt;

        bool lowestDrains = cnt > 0 && dr[0];
        for (int l = 0; l < Layers; l++)
        {
            int src = KeepIndex(l, cnt, lowestDrains), idx = dst + l;
            if (src >= cnt) { flags[idx] = 0; floors[idx] = 0f; ceils[idx] = 0f; continue; }
            floors[idx] = fl[src]; ceils[idx] = ce[src];
            uint f = FlagValid;
            if (dr[src] || edgeColumn) f |= FlagDrain;
            if (ce[src] > 1e5f) f |= FlagSky;
            flags[idx] = f;
        }
        return Mathf.Min(cnt, Layers);
    }

    // Writes g.Links for the rectangle (clamped to the grid). Direction order +x, -x, +z, -z; 8 bits each; 255 = none.
    public static void Link(WaterGrid g, int i0, int j0, int i1, int j1)
    {
        int n = g.N;
        i0 = Mathf.Max(0, i0); j0 = Mathf.Max(0, j0); i1 = Mathf.Min(n - 1, i1); j1 = Mathf.Min(n - 1, j1);
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
                for (int l = 0; l < Layers; l++)
                {
                    int idx = g.Index(i, j, l);
                    uint packed = 0xffffffffu;
                    if ((g.Flags[idx] & FlagValid) != 0)
                        for (int d = 0; d < 4; d++)
                        {
                            int ni = i + DX[d], nj = j + DZ[d];
                            int best = 255;
                            if (ni >= 0 && nj >= 0 && ni < n && nj < n)
                            {
                                float b = g.Floor[idx], c = g.Ceil[idx];
                                float bestBelow = float.NegativeInfinity, lowest = float.PositiveInfinity;
                                int below = -1, low = -1;
                                for (int k = 0; k < Layers; k++)
                                {
                                    int nidx = g.Index(ni, nj, k);
                                    if ((g.Flags[nidx] & FlagValid) == 0) continue;
                                    float nb = g.Floor[nidx], nc = g.Ceil[nidx];
                                    if (Mathf.Min(c, nc) - Mathf.Max(b, nb) < MinGap) continue;
                                    if (nb <= b + StepUp && nb > bestBelow) { bestBelow = nb; below = k; }
                                    if (nb < lowest) { lowest = nb; low = k; }
                                }
                                best = below >= 0 ? below : (low >= 0 ? low : 255);
                            }
                            packed &= ~(255u << (d * 8));
                            packed |= (uint)best << (d * 8);
                        }
                    g.Links[idx] = packed;
                }
    }
}
