using Unity.Burst;
using Unity.Mathematics;
using static Unity.Mathematics.math;

// SnowLand.Lay: where the wind lays the snow over n x n heights. wind: x and z of it at each cell, and Margin cells further on every side: (n + 2 Margin) squared of them.
[BurstCompile]
public static unsafe class SnowLayFast
{
    public const int Margin = 21;
    public static void Lay(float[] h, float cell, bool far, UnityEngine.Vector2[] wind, float[] share, float[] open, int first, int n)
    {
        int wide = n + 2 * Margin; if (n < 2 || first < 0 || h.Length < n * n || wind.Length < wide * wide || share.Length < first + n * n || open.Length < first + n * n) throw new System.IndexOutOfRangeException("SnowLayFast.Lay: an array is too short.");
        fixed (float* a = h, c = share, d = open) fixed (UnityEngine.Vector2* b = wind) Lays(a, cell, far, (float2*)b, c + first, d + first, n);
    }

    static float H([NoAlias] float* h, int n, float i, float j)
    {
        i = clamp(i, 0f, n - 1.001f); j = clamp(j, 0f, n - 1.001f); int a = clamp((int)i, 0, n - 2), b = clamp((int)j, 0, n - 2), k = b * n + a; i -= a; j -= b;
        return lerp(lerp(h[k], h[k + 1], i), lerp(h[k + n], h[k + n + 1], i), j);
    }
    static float Smooth(float a, float b, float x) { x = saturate((x - a) / (b - a)); return x * x * (3f - 2f * x); }
    [BurstCompile] static void Lays([NoAlias] float* h, float cell, [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.U1)] bool far, [NoAlias] float2* wind, [NoAlias] float* share, [NoAlias] float* open, int n)
    {
        int wide = n + 2 * Margin; int* steps = stackalloc int[7]; steps[0] = 1; steps[1] = 2; steps[2] = 3; steps[3] = 5; steps[4] = 8; steps[5] = 13; steps[6] = 20; int count = far ? 4 : 7;
        float2* round = stackalloc float2[8]; for (int a = 0; a < 8; a++) round[a] = 2f * float2(cos(a * PI / 4f), sin(a * PI / 4f));
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                float here = h[j * n + i]; float2 v = Blows(wind, wide, i, j); float speed = length(v), k = Smooth(2.5f, 11f, speed); float2 d = speed > 1e-3f ? v / speed : float2(1f, 0f);
                float gx = (H(h, n, i + 1, j) - H(h, n, i - 1, j)) / (2f * cell), gz = (H(h, n, i, j + 1) - H(h, n, i, j - 1)) / (2f * cell), steep = sqrt(gx * gx + gz * gz), up = gx * d.x + gz * d.y;
                float shelter = 0f; int from = 1; for (int o = 0; o < count; o++) { int s = steps[o]; float a = (H(h, n, i - d.x * s, j - d.y * s) - here) / (s * cell); if (a > shelter) { shelter = a; from = s; } }
                // it is calm in the lee: what brings the snow is the wind over the crest before it
                float brings = Smooth(2.5f, 11f, max(speed, length(Blows(wind, wide, (int)round_(i - d.x * from), (int)round_(j - d.y * from)))));
                float ring = 0f; for (int a = 0; a < 8; a++) ring += H(h, n, i + round[a].x, j + round[a].y);
                float hollow = (0.125f * ring - here) / (2f * cell), crest = Crest(h, n, cell, d, i, j), lee = Smooth(0.10f, 0.55f, shelter);
                float free = saturate(0.12f + 1.7f * max(up, 0f) + 3.5f * max(crest, 0f)) * (1f - lee) * k;
                float behind = up < 0f ? Smooth(0.06f, 0.25f, Crest(h, n, cell, d, i - 1.5f * d.x, j - 1.5f * d.y)) : 0f;   // the edge that grows over the lee side
                float load = brings * (1.5f * lee + 1.0f * behind) + 0.9f * Smooth(0.03f, 0.22f, hollow), foot = 0f;
                // steep faces keep little: it lies at their foot
                if (steep < 0.9f && steep > 0.03f) for (int s = 1; s <= 3; s++)
                {
                    float x = i + gx / steep * s, z = j + gz / steep * s, ax = (H(h, n, x + 1, z) - H(h, n, x - 1, z)) / (2f * cell), az = (H(h, n, x, z + 1) - H(h, n, x, z - 1)) / (2f * cell);
                    foot = max(foot, Smooth(0.85f, 1.5f, sqrt(ax * ax + az * az)) * (1.2f - 0.3f * s));
                }
                share[j * n + i] = log(clamp((1f - 0.95f * free) * (1f + load + 0.8f * foot * (1f - Smooth(0.6f, 0.9f, steep))) * (1f - 0.9f * Smooth(0.85f, 1.6f, steep)), 0.04f, 3f));
                open[j * n + i] = free * (1f - Smooth(1.0f, 1.8f, steep));
            }
        // no edge as sharp as a cell: that would be stairs up every crest. As logarithms, so that thin and deep give way alike
        for (int pass = 0; pass < 2; pass++) { Soften(share, 1, n); Soften(share, n, n); }
        for (int k = 0; k < n * n; k++) share[k] = exp(share[k]);
    }
    // No bounds are checked in here: a bad number must not become a bad address. Wind that is not a number is calm.
    static float2 Blows(float2* wind, int wide, int i, int j) { float2 v = wind[clamp(j + Margin, 0, wide - 1) * wide + clamp(i + Margin, 0, wide - 1)]; return all(isfinite(v)) ? v : 0f; }
    static float round_(float x) => round(x);
    static float Crest(float* h, int n, float cell, float2 d, float x, float z) => (H(h, n, x, z) - 0.5f * (H(h, n, x - 2f * d.x, z - 2f * d.y) + H(h, n, x + 2f * d.x, z + 2f * d.y))) / (2f * cell);
    static void Soften(float* v, int step, int n)
    {
        int across = step == 1 ? n : 1;
        for (int j = 0; j < n; j++) { int k = j * across; float before = v[k]; for (int i = 0; i < n; i++, k += step) { float here = v[k], next = i < n - 1 ? v[k + step] : here; v[k] = 0.25f * (before + next) + 0.5f * here; before = here; } }
    }
}
