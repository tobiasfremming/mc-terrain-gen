using System;
using NUnit.Framework;
using UnityEngine;

namespace TerrainGen.Tests
{
// The compiled loops (Scripts/Fast) against the plain C# they were made from, which is kept here as it was on 2026-12-23. When a rule changes, change it here too.
public class FastLoopTests
{
    const float Same = 1e-5f, SameSnow = 2e-5f;   // the snow: 1.05e-5 while Burst is not ready

    [Test] public void Snow_lies_as_in_the_plain_version()
    {
        const int n = SnowLand.N; var h = new float[n * n]; for (int i = 0; i < h.Length; i++) h[i] = 600f * Mathf.PerlinNoise(i % n * 0.03f, i / n * 0.03f) + 60f * Mathf.PerlinNoise(i % n * 0.2f, i / n * 0.2f);
        Vector2 Wind(int i, int j) => new Vector2(9f + 3f * Mathf.Sin(i * 0.02f), 4f * Mathf.Cos(j * 0.03f));
        float[] a = new float[n * n], b = new float[n * n], c = new float[n * n], d = new float[n * n];
        PlainSnow.Lay(h, 16f, Wind, a, b, 0); SnowLand.Lay(h, 16f, Wind, c, d, 0); Equal(a, c, SameSnow); Equal(b, d, SameSnow);
    }
    [Test] public void Wind_that_is_not_a_number_is_calm()
    {
        const int n = SnowLand.N; var h = new float[n * n]; float[] a = new float[n * n], b = new float[n * n], c = new float[n * n], d = new float[n * n];
        SnowLand.Lay(h, 16f, (i, j) => i == 40 ? new Vector2(float.PositiveInfinity, 0f) : j == 9 ? new Vector2(float.NaN, 1f) : Vector2.zero, a, b, 0); SnowLand.Lay(h, 16f, (i, j) => Vector2.zero, c, d, 0); Equal(a, c); Equal(b, d);
    }
    [Test] public void Arrays_that_are_too_short_are_refused()
    {
        const int n = SnowLand.N; Assert.Catch<IndexOutOfRangeException>(() => SnowLand.Lay(new float[n * n], 16f, (i, j) => Vector2.zero, new float[n * n], new float[n * n], 1));
    }
    [Test] public void Wind_runs_as_in_the_plain_version()
    {
        const int n = 128; var h = new float[n * n]; for (int i = 0; i < h.Length; i++) h[i] = 100f + 400f * Mathf.PerlinNoise(i % n * 0.05f, i / n * 0.05f);
        float[] a = new float[n * n * 4], b = new float[n * n * 4]; float x = Plain.Solve(h, n, n, a), y = WindFlowSolver.Solve(h, n, n, b); Equal(a, b); Assert.AreEqual(x, y, 1e-3f);
    }

    static void Equal(float[] a, float[] b, float same = Same) { float worst = 0f; for (int k = 0; k < a.Length; k++) { Assert.IsFalse(float.IsNaN(b[k])); worst = Mathf.Max(worst, Mathf.Abs(a[k] - b[k])); } Assert.LessOrEqual(worst, same); }

static class PlainSnow
{
    const int N = SnowLand.N; const float Cell = SnowLand.Cell;
    static float Smooth(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }
    static readonly int[] kNear = { 1, 2, 3, 5, 8, 13, 20 }, kFar = { 1, 2, 3, 5 };

    // h: heights of n x n cells (m); wind at each place. Pure.
    public static void Lay(float[] h, float cell, Func<int, int, Vector2> wind, float[] share, float[] open, int first)
    {
        int n = N; var steps = cell > 2f * Cell ? kFar : kNear;
        float H(float i, float j)
        {
            i = Mathf.Clamp(i, 0f, n - 1.001f); j = Mathf.Clamp(j, 0f, n - 1.001f); int a = (int)i, b = (int)j, k = b * n + a; i -= a; j -= b;
            return Mathf.Lerp(Mathf.Lerp(h[k], h[k + 1], i), Mathf.Lerp(h[k + n], h[k + n + 1], i), j);
        }
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                float here = h[j * n + i]; var v = wind(i, j); float speed = v.magnitude, k = Smooth(2.5f, 11f, speed); var d = speed > 1e-3f ? v / speed : Vector2.right;
                float gx = (H(i + 1, j) - H(i - 1, j)) / (2f * cell), gz = (H(i, j + 1) - H(i, j - 1)) / (2f * cell), steep = Mathf.Sqrt(gx * gx + gz * gz), up = gx * d.x + gz * d.y;
                float shelter = 0f; int from = 1; foreach (int s in steps) { float a = (H(i - d.x * s, j - d.y * s) - here) / (s * cell); if (a > shelter) { shelter = a; from = s; } }
                // it is calm in the lee: what brings the snow is the wind over the crest before it
                float brings = Smooth(2.5f, 11f, Mathf.Max(speed, wind(Mathf.RoundToInt(i - d.x * from), Mathf.RoundToInt(j - d.y * from)).magnitude));
                float Crest(float x, float z) => (H(x, z) - 0.5f * (H(x - 2f * d.x, z - 2f * d.y) + H(x + 2f * d.x, z + 2f * d.y))) / (2f * cell);
                float ring = 0f; for (int a = 0; a < 8; a++) ring += H(i + 2f * Mathf.Cos(a * Mathf.PI / 4f), j + 2f * Mathf.Sin(a * Mathf.PI / 4f));
                float hollow = (0.125f * ring - here) / (2f * cell), crest = Crest(i, j), lee = Smooth(0.10f, 0.55f, shelter);
                float free = Mathf.Clamp01(0.12f + 1.7f * Mathf.Max(up, 0f) + 3.5f * Mathf.Max(crest, 0f)) * (1f - lee) * k;
                float behind = up < 0f ? Smooth(0.06f, 0.25f, Crest(i - 1.5f * d.x, j - 1.5f * d.y)) : 0f;     // the edge that grows over the lee side
                float load = brings * (1.5f * lee + 1.0f * behind) + 0.9f * Smooth(0.03f, 0.22f, hollow);
                // steep faces keep little: it lies at their foot
                float foot = 0f;
                if (steep < 0.9f && steep > 0.03f) for (int s = 1; s <= 3; s++)
                {
                    float x = i + gx / steep * s, z = j + gz / steep * s; float ax = (H(x + 1, z) - H(x - 1, z)) / (2f * cell), az = (H(x, z + 1) - H(x, z - 1)) / (2f * cell);
                    foot = Mathf.Max(foot, Smooth(0.85f, 1.5f, Mathf.Sqrt(ax * ax + az * az)) * (1.2f - 0.3f * s));
                }
                share[first + j * n + i] = Mathf.Clamp((1f - 0.95f * free) * (1f + load + 0.8f * foot * (1f - Smooth(0.6f, 0.9f, steep))) * (1f - 0.9f * Smooth(0.85f, 1.6f, steep)), 0.04f, 3f);
                open[first + j * n + i] = free * (1f - Smooth(1.0f, 1.8f, steep));
            }
        // no edge as sharp as a cell: that would be stairs up every crest. As logarithms, so that thin and deep give way alike
        for (int k = first; k < first + n * n; k++) share[k] = Mathf.Log(share[k]);
        for (int pass = 0; pass < 2; pass++) { Soften(share, first, 1, n); Soften(share, first, n, n); }
        for (int k = first; k < first + n * n; k++) share[k] = Mathf.Exp(share[k]);
    }

    static void Soften(float[] v, int first, int step, int n)
    {
        int across = step == 1 ? n : 1;
        for (int j = 0; j < n; j++)
        {
            int k = first + j * across; float before = v[k];
            for (int i = 0; i < n; i++, k += step) { float here = v[k], next = i < n - 1 ? v[k + step] : here; v[k] = 0.25f * (before + next) + 0.5f * here; before = here; }
        }
    }

}

static class Plain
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
        for (int it = 0; it < max; it++)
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
}
}
