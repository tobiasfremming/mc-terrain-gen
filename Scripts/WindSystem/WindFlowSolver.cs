using System;

// How an air layer of varying thickness h carries a steady wind over and round the ground (a mass-consistent wind model): find phi with
//   div( h (V0 + grad phi) ) = 0,   open edges (phi = 0 outside)
// for V0 = 1 m/s east and 1 m/s north. The answer is linear in V0, so any wind is a blend of the two: v = x * east + z * north.
// Thin layer (crest) = faster over it, but also harder to cross, so air goes round massifs and through passes.
public static class WindFlowSolver
{
    // response4: per cell (east.x, east.z, north.x, north.z). Returns the worst net flow of a cell, relative to the mean flow.
    // Both winds in one red-black sweep; arrays padded by a cell all round (phi = 0 there), so the loop has no edges.
    public static float Solve(float[] h, int n, int m, float[] response4)
    {
        int w = n + 2, size = w * (m + 2);
        var east = new float[size]; var north = new float[size]; var inv = new float[size];   // face thickness toward +x, +z; 1 / sum of the four
        var a = new float[size]; var b = new float[size];                                     // phi for the east and the north wind
        float mean = 0f;
        for (int j = 0; j < m; j++)
            for (int i = 0; i < n; i++)
            {
                int c = (j + 1) * w + i + 1; float hc = h[j * n + i];
                mean += hc;
                east[c] = i < n - 1 ? 0.5f * (hc + h[j * n + i + 1]) : hc;
                north[c] = j < m - 1 ? 0.5f * (hc + h[(j + 1) * n + i]) : hc;
                if (i == 0) east[c - 1] = hc;
                if (j == 0) north[c - w] = hc;
            }
        mean /= n * m;
        float omega = 2f / (1f + (float)Math.Sin(Math.PI / Math.Max(n, m)));
        for (int j = 1; j <= m; j++)
            for (int i = 1; i <= n; i++) { int c = j * w + i; inv[c] = omega / (east[c] + east[c - 1] + north[c] + north[c - w]); }

        int max = 6 * Math.Max(n, m);
        float worst = 0f, enough = 5e-4f * mean;
        worst = WindFlowFast.Sweep(east, north, inv, a, b, n, m, max, enough);
        for (int j = 0; j < m; j++)
            for (int i = 0; i < n; i++)
            {
                int c = (j + 1) * w + i + 1, o = (j * n + i) * 4; float half = 0.5f / h[j * n + i];
                response4[o] = half * (east[c] * (1f + a[c + 1] - a[c]) + east[c - 1] * (1f + a[c] - a[c - 1]));
                response4[o + 1] = half * (north[c] * (a[c + w] - a[c]) + north[c - w] * (a[c] - a[c - w]));
                response4[o + 2] = half * (east[c] * (b[c + 1] - b[c]) + east[c - 1] * (b[c] - b[c - 1]));
                response4[o + 3] = half * (north[c] * (1f + b[c + w] - b[c]) + north[c - w] * (1f + b[c] - b[c - w]));
            }
        return worst / mean;
    }
}
