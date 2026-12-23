using Unity.Burst;

// The sweeps of WindFlowSolver.cs. In plain floats, not float2: just as fast in Burst, and without it 15 times as fast. Returns the worst net flow of a cell in the last one.
[BurstCompile]
public static unsafe class WindFlowFast
{
    public static float Sweep(float[] east, float[] north, float[] inv, float[] a, float[] b, int n, int m, int max, float enough)
    {
        int all = (n + 2) * (m + 2); if (n < 1 || m < 1 || east.Length < all || north.Length < all || inv.Length < all || a.Length < all || b.Length < all) throw new System.IndexOutOfRangeException("WindFlowFast.Sweep: an array is too short.");
        fixed (float* e = east, f = north, i = inv, p = a, q = b) return Sweeps(e, f, i, p, q, n, m, max, enough);
    }
    [BurstCompile] static float Sweeps([NoAlias] float* east, [NoAlias] float* north, [NoAlias] float* inv, [NoAlias] float* a, [NoAlias] float* b, int n, int m, int most, float enough)
    {
        int w = n + 2; float worst = 0f;
        for (int it = 0; it < most; it++)
        {
            worst = 0f;
            for (int colour = 0; colour < 2; colour++)
                for (int j = 1; j <= m; j++)
                    for (int c = j * w + 1 + ((j + colour + 1) & 1), end = j * w + n; c <= end; c += 2)
                    {
                        float ke = east[c], kw = east[c - 1], kn = north[c], ks = north[c - w], pa = a[c], pb = b[c], k = inv[c];
                        float na = ke * (1f + a[c + 1] - pa) - kw * (1f + pa - a[c - 1]) + kn * (a[c + w] - pa) - ks * (pa - a[c - w]);
                        float nb = ke * (b[c + 1] - pb) - kw * (pb - b[c - 1]) + kn * (1f + b[c + w] - pb) - ks * (1f + pb - b[c - w]);
                        a[c] = pa + na * k; b[c] = pb + nb * k;
                        if (na < 0f) na = -na;
                        if (nb < 0f) nb = -nb;
                        if (na > worst) worst = na;
                        if (nb > worst) worst = nb;
                    }
            if (worst < enough) break;
        }
        return worst;
    }
}
