using System;

// How an air layer of varying thickness h carries a steady wind over and round the ground (a mass-consistent wind model): find phi with
//   div( h (V0 + grad phi) ) = 0,   open edges (phi = 0 outside)
// for V0 = 1 m/s east and 1 m/s north. The answer is linear in V0, so any wind is a blend of the two: v = x * east + z * north.
// Thin layer (crest) = faster over it, but also harder to cross, so air goes round massifs and through passes.
public static class WindFlowSolver
{
    // response4: per cell (east.x, east.z, north.x, north.z). Returns the worst net flow of a cell, relative to the mean flow.
    public static float Solve(float[] h, int n, int m, float[] response4)
    {
        float worst = Math.Max(One(h, n, m, 1f, 0f, response4, 0), One(h, n, m, 0f, 1f, response4, 2));
        return worst;
    }

    static float One(float[] h, int n, int m, float vx, float vz, float[] resp, int off)
    {
        var phi = new float[n * m];
        float mean = 0f;
        for (int i = 0; i < h.Length; i++) mean += h[i];
        mean /= h.Length;
        float omega = 2f / (1f + (float)Math.Sin(Math.PI / Math.Max(n, m)));
        int max = 6 * Math.Max(n, m);
        float worst = 0f;
        for (int it = 0; it < max; it++)
        {
            worst = 0f;
            for (int colour = 0; colour < 2; colour++)
                for (int j = 0; j < m; j++)
                    for (int i = (j + colour) & 1; i < n; i += 2)
                    {
                        int c = j * n + i;
                        float hc = h[c];
                        float kw = i > 0 ? 0.5f * (hc + h[c - 1]) : hc, ke = i < n - 1 ? 0.5f * (hc + h[c + 1]) : hc;
                        float ks = j > 0 ? 0.5f * (hc + h[c - n]) : hc, kn = j < m - 1 ? 0.5f * (hc + h[c + n]) : hc;
                        float pw = i > 0 ? phi[c - 1] : 0f, pe = i < n - 1 ? phi[c + 1] : 0f;
                        float ps = j > 0 ? phi[c - n] : 0f, pn = j < m - 1 ? phi[c + n] : 0f;
                        float p = phi[c];
                        float net = ke * (vx + pe - p) - kw * (vx + p - pw) + kn * (vz + pn - p) - ks * (vz + p - ps);
                        phi[c] = p + omega * net / (ke + kw + kn + ks);
                        net = Math.Abs(net);
                        if (net > worst) worst = net;
                    }
            if (worst < 5e-4f * mean) break;
        }
        for (int j = 0; j < m; j++)
            for (int i = 0; i < n; i++)
            {
                int c = j * n + i;
                float hc = h[c], p = phi[c];
                float kw = i > 0 ? 0.5f * (hc + h[c - 1]) : hc, ke = i < n - 1 ? 0.5f * (hc + h[c + 1]) : hc;
                float ks = j > 0 ? 0.5f * (hc + h[c - n]) : hc, kn = j < m - 1 ? 0.5f * (hc + h[c + n]) : hc;
                float pw = i > 0 ? phi[c - 1] : 0f, pe = i < n - 1 ? phi[c + 1] : 0f;
                float ps = j > 0 ? phi[c - n] : 0f, pn = j < m - 1 ? phi[c + n] : 0f;
                resp[c * 4 + off] = 0.5f * (ke * (vx + pe - p) + kw * (vx + p - pw)) / hc;
                resp[c * 4 + off + 1] = 0.5f * (kn * (vz + pn - p) + ks * (vz + p - ps)) / hc;
            }
        return worst / mean;
    }
}
