using System;
using System.Collections.Generic;

namespace WorldBuild
{
    // Row 0 is the south, x runs east: index z * W + x.
    public readonly struct Size
    {
        public readonly int W, H;
        public Size(int w, int h) { W = w; H = h; }
        public int N => W * H;
    }

    // What the prototype used from scipy.ndimage, on float grids.
    public static class Grid
    {
        public static float Smooth(float a, float b, float x) { x = (x - a) / (b - a); x = x < 0f ? 0f : x > 1f ? 1f : x; return x * x * (3f - 2f * x); }

        // The grid read at another spacing; cell centres lie at (i + 0.5) * cell in both. Cubic: a B-spline through the values.
        public static float[] Resample(float[] a, Size from, float fromCell, Size to, float toCell, bool cubic)
        {
            const int pad = 12; int w = from.W, h = from.H; double[] c = null; int pw = w + 2 * pad;
            if (cubic)
            {
                int ph = h + 2 * pad; c = new double[pw * ph];
                for (int z = 0; z < ph; z++) for (int x = 0; x < pw; x++) c[z * pw + x] = a[Clamp(z - pad, h) * w + Clamp(x - pad, w)];
                Rows.Run(ph, (z0, z1) => { for (int z = z0; z < z1; z++) Spline(c, z * pw, 1, pw); });
                Rows.Run(pw, (x0, x1) => { for (int x = x0; x < x1; x++) Spline(c, x, pw, ph); });
            }
            var o = new float[to.N]; double k = (double)toCell / fromCell;
            Rows.Run(to.H, (z0, z1) =>
            {
                var wx = new double[4]; var wz = new double[4];
                for (int z = z0; z < z1; z++)
                {
                    double pz = (z + 0.5) * k - 0.5; if (!cubic) pz = Math.Min(Math.Max(pz, 0), h - 1);   // the spline runs on into its padding
                    for (int x = 0; x < to.W; x++)
                    {
                        double px = (x + 0.5) * k - 0.5; if (!cubic) px = Math.Min(Math.Max(px, 0), w - 1); int ix = (int)Math.Floor(px), iz = (int)Math.Floor(pz); double fx = px - ix, fz = pz - iz, s = 0;
                        if (cubic)
                        {
                            Weights(fx, wx); Weights(fz, wz);
                            for (int j = 0; j < 4; j++) { int row = (iz + j - 1 + pad) * pw + ix - 1 + pad; s += wz[j] * (wx[0] * c[row] + wx[1] * c[row + 1] + wx[2] * c[row + 2] + wx[3] * c[row + 3]); }
                        }
                        else
                        {
                            int i0 = iz * w + ix, dx = ix + 1 < w ? 1 : 0, dz = iz + 1 < h ? w : 0;
                            s = (a[i0] * (1 - fx) + a[i0 + dx] * fx) * (1 - fz) + (a[i0 + dz] * (1 - fx) + a[i0 + dz + dx] * fx) * fz;
                        }
                        o[z * to.W + x] = (float)s;
                    }
                }
            });
            return o;
        }
        static int Clamp(int i, int n) => i < 0 ? 0 : i >= n ? n - 1 : i;
        static void Weights(double f, double[] w) { double g = 1 - f; w[0] = g * g * g / 6; w[1] = (3 * f * f * f - 6 * f * f + 4) / 6; w[2] = (3 * g * g * g - 6 * g * g + 4) / 6; w[3] = f * f * f / 6; }
        // values to B-spline coefficients, in place
        static void Spline(double[] c, int at, int step, int n)
        {
            double p = Math.Sqrt(3) - 2; for (int i = 0; i < n; i++) c[at + i * step] *= 6;
            double s = c[at], q = p; for (int i = 1; i < Math.Min(n, 30); i++, q *= p) s += c[at + i * step] * q;
            c[at] = s; for (int i = 1; i < n; i++) c[at + i * step] += p * c[at + (i - 1) * step];
            int e = at + (n - 1) * step; c[e] = p / (p * p - 1) * (c[e] + p * c[e - step]);
            for (int i = n - 2; i >= 0; i--) c[at + i * step] = p * (c[at + (i + 1) * step] - c[at + i * step]);
        }

        static int Mirror(int i, int n) { int m = 2 * n; i %= m; if (i < 0) i += m; return i < n ? i : m - 1 - i; }

        // Gaussian, edges mirrored, cut off at 4 sigma
        public static float[] Blur(float[] a, Size s, float sigma)
        {
            int r = (int)(4.0 * sigma + 0.5); if (r < 1) return (float[])a.Clone();
            var k = new float[r + 1]; double sum = 0; for (int i = 0; i <= r; i++) sum += (i == 0 ? 1 : 2) * Math.Exp(-0.5 * i * i / ((double)sigma * sigma)); for (int i = 0; i <= r; i++) k[i] = (float)(Math.Exp(-0.5 * i * i / ((double)sigma * sigma)) / sum);
            int w = s.W, h = s.H; var t = new float[s.N]; var o = new float[s.N];
            Rows.Run(h, (z0, z1) =>
            {
                for (int z = z0; z < z1; z++)
                {
                    int row = z * w; for (int x = 0; x < w; x++) t[row + x] = a[row + x] * k[0];
                    for (int i = 1; i <= r; i++) { float f = k[i]; int up = Mirror(z + i, h) * w, dn = Mirror(z - i, h) * w; for (int x = 0; x < w; x++) t[row + x] += f * (a[up + x] + a[dn + x]); }
                }
            });
            Rows.Run(h, (z0, z1) =>
            {
                var b = new float[w + 2 * r];
                for (int z = z0; z < z1; z++)
                {
                    int row = z * w; for (int x = -r; x < w + r; x++) b[x + r] = t[row + (x >= 0 && x < w ? x : Mirror(x, w))];
                    for (int x = 0; x < w; x++) o[row + x] = b[x + r] * k[0];
                    for (int i = 1; i <= r; i++) { float f = k[i]; int hi = r + i, lo = r - i; for (int x = 0; x < w; x++) o[row + x] += f * (b[x + hi] + b[x + lo]); }
                }
            });
            return o;
        }

        // The highest value in a square of window x window cells (odd)
        public static float[] MaxFilter(float[] a, Size s, int window)
        {
            int r = window / 2, w = s.W, h = s.H; var t = new float[s.N]; var o = new float[s.N];
            Rows.Run(h, (z0, z1) => { var q = new int[w]; for (int z = z0; z < z1; z++) MaxLine(a, t, z * w, 1, w, r, q); });
            Rows.Run(w, (x0, x1) => { var q = new int[h]; for (int x = x0; x < x1; x++) MaxLine(t, o, x, w, h, r, q); });
            return o;
        }
        static void MaxLine(float[] a, float[] o, int at, int step, int n, int r, int[] q)
        {
            int head = 0, tail = 0;
            for (int i = 0; i < n + r; i++)
            {
                if (i < n) { float v = a[at + i * step]; while (tail > head && a[at + q[tail - 1] * step] <= v) tail--; q[tail++] = i; }
                int c = i - r; if (c < 0) continue; while (q[head] < c - r) head++; o[at + c * step] = a[at + q[head] * step];
            }
        }

        // Cells to the nearest target, and which one it is (Felzenszwalb and Huttenlocher). Without any target: very far, -1.
        public static float[] Distance(bool[] target, Size s, int[] nearest)
        {
            int w = s.W, h = s.H; const float none = 1e9f; var up = new int[s.N];
            Rows.Run(w, (x0, x1) =>
            {
                for (int x = x0; x < x1; x++)
                {
                    int last = -1; for (int z = 0; z < h; z++) { if (target[z * w + x]) last = z; up[z * w + x] = last; }
                    last = -1; for (int z = h - 1; z >= 0; z--) { int i = z * w + x; if (target[i]) last = z; if (last >= 0 && (up[i] < 0 || last - z < z - up[i])) up[i] = last; }
                }
            });
            var d = new float[s.N];
            Rows.Run(h, (z0, z1) =>
            {
                var v = new int[w]; var b = new double[w + 1]; var f = new double[w];
                for (int z = z0; z < z1; z++)
                {
                    int row = z * w, k = -1;
                    for (int x = 0; x < w; x++)
                    {
                        if (up[row + x] < 0) continue; double g = up[row + x] - z; f[x] = g * g; double at = double.NegativeInfinity;
                        while (k >= 0) { at = (f[x] + (double)x * x - f[v[k]] - (double)v[k] * v[k]) / (2.0 * (x - v[k])); if (at > b[k]) break; k--; }
                        if (k < 0) at = double.NegativeInfinity; v[++k] = x; b[k] = at;
                    }
                    int c = 0;
                    for (int x = 0; x < w; x++)
                    {
                        if (k < 0) { d[row + x] = none; if (nearest != null) nearest[row + x] = -1; continue; }
                        while (c < k && b[c + 1] < x) c++; double dx = x - v[c]; d[row + x] = (float)Math.Sqrt(dx * dx + f[v[c]]); if (nearest != null) nearest[row + x] = up[row + v[c]] * w + v[c];
                    }
                }
            });
            return d;
        }

        // Numbers the connected bodies (4 neighbours) from 1 in reading order; areas[k] in cells, areas[0] unused
        public static int Label(bool[] mask, Size s, int[] labels, List<int> areas)
        {
            Array.Clear(labels, 0, s.N); areas.Clear(); areas.Add(0); var stack = new int[1024]; int w = s.W;
            for (int i = 0; i < s.N; i++)
            {
                if (!mask[i] || labels[i] != 0) continue;
                int k = areas.Count, top = 0, count = 0; stack[top++] = i; labels[i] = k;
                while (top > 0)
                {
                    int j = stack[--top], x = j % w; count++; if (top + 4 > stack.Length) Array.Resize(ref stack, stack.Length * 2);
                    if (x > 0 && mask[j - 1] && labels[j - 1] == 0) { labels[j - 1] = k; stack[top++] = j - 1; }
                    if (x < w - 1 && mask[j + 1] && labels[j + 1] == 0) { labels[j + 1] = k; stack[top++] = j + 1; }
                    if (j >= w && mask[j - w] && labels[j - w] == 0) { labels[j - w] = k; stack[top++] = j - w; }
                    if (j + w < s.N && mask[j + w] && labels[j + w] == 0) { labels[j + w] = k; stack[top++] = j + w; }
                }
                areas.Add(count);
            }
            return areas.Count - 1;
        }
    }
}
