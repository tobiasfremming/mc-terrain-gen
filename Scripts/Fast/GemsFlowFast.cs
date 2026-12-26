using Unity.Burst;
using Unity.Mathematics;
using static Unity.Mathematics.math;

// The loops of GemsFlow.cs over the cells, four at a time where the order allows it.
[BurstCompile]
public static unsafe class GemsFlowFast
{
    const int Block = 16; const float Film = 0.002f, kG = 9.81f, kDrag = 0.25f, kFastest = 6f, kCalm = 0.0008f, kSlack = 0.03f;   // as in GemsFlow; 1/s: more than real water has, so that it settles instead of sloshing about; m/s; m/s of change that keeps a block awake, and wakes the one next door; m a pond may sink before it is topped up
    public struct Grid
    {
        public int n, blocks; public float cell, dt;
        internal float* ground, source, depth, rough, hold, fed, qx, qz, keep, dry, calm, held; internal bool* awake, wanted;
    }

    public static void Run(Grid g, float[] ground, float[] source, float[] depth, float[] rough, float[] qx, float[] qz, float[] keep, bool[] awake, int[] shut)
    {
        fixed (float* a = ground, b = source, c = depth, d = rough, e = qx, f = qz, h = keep) fixed (bool* w = awake) fixed (int* s = shut)
        { g.ground = a; g.source = b; g.depth = c; g.rough = d; g.qx = e; g.qz = f; g.keep = h; g.awake = w; Runs(ref g, s, shut.Length); }
    }
    public static void Pour(Grid g, float[] ground, float[] source, float[] depth, float[] hold, float[] fed, float[] qx, float[] qz, float[] keep, bool[] awake, bool[] wanted, float[] dry, float[] calm, float[] held)
    {
        fixed (float* a = ground, b = source, c = depth, d = hold, e = qx, f = qz, h = keep, i = fed, j = dry, k = calm, l = held) fixed (bool* w = awake, x = wanted)
        { g.ground = a; g.source = b; g.depth = c; g.hold = d; g.qx = e; g.qz = f; g.keep = h; g.fed = i; g.dry = j; g.calm = k; g.held = l; g.awake = w; g.wanted = x; Pours(ref g); }
    }

    static void Span(in Grid g, int k, out int x0, out int z0, out int x1, out int z1) { x0 = k % g.blocks * Block; z0 = k / g.blocks * Block; x1 = min(x0 + Block, g.n - 1); z1 = min(z0 + Block, g.n - 1); }
    static float4 At(float* p) => *(float4*)p;

    // How the water gets moving: every side of the blocks that are awake; then what each cell can pay for.
    [BurstCompile] static void Runs(ref Grid g, int* shut, int shuts)
    {
        int m = g.blocks * g.blocks, n = g.n;
        for (int k = 0; k < m; k++)
        {
            if (!g.awake[k]) continue; Span(g, k, out int x0, out int z0, out int x1, out int z1);
            for (int z = z0; z < z1; z++)
            {
                // along x one after another: each reads the side before it as it is now. Any other order moves where falls leave the edge
                int row = z * n; for (int x = x0; x < x1; x++) { int q = row + x; float f = g.qx[q]; if (x >= 1 && x < n - 2) f = Calmed(f, g.qx[q - 1], g.qx[q + 1], g.depth[q]); g.qx[q] = Through1(g, q, q + 1, f); }
                bool smooth = z >= 1 && z < n - 2; int xi = x0;
                for (; xi + 4 <= x1; xi += 4)
                {
                    int q = row + xi; float4 w = At(g.qz + q); if (smooth) w = Calmed(w, At(g.qz + q - n), At(g.qz + q + n), At(g.depth + q)); *(float4*)(g.qz + q) = Through(g, q, q + n, w);
                }
                for (; xi < x1; xi++)
                {
                    int q = row + xi; float f = g.qz[q]; if (smooth) f = Calmed(f, g.qz[q - n], g.qz[q + n], g.depth[q]); g.qz[q] = Through1(g, q, q + n, f);
                }
            }
            // the sides it shares with a sleeping block are worked out too: the other two are its own anyway
            if (x0 > 0 && !g.awake[k - 1]) for (int z = z0; z < z1; z++) { int q = z * n + x0 - 1; float f = g.qx[q]; if (x0 - 1 < n - 2) f = Calmed(f, g.qx[q - 1], g.qx[q + 1], g.depth[q]); g.qx[q] = Through1(g, q, q + 1, f); }
            if (z0 > 0 && !g.awake[k - g.blocks]) for (int x = x0; x < x1; x++) { int q = (z0 - 1) * n + x; float f = g.qz[q]; if (z0 - 1 < n - 2) f = Calmed(f, g.qz[q - n], g.qz[q + n], g.depth[q]); g.qz[q] = Through1(g, q, q + n, f); }
        }
        for (int k = 0; k < shuts; k++) { int s = shut[k]; if ((s & 1) == 0) g.qx[s >> 1] = 0f; else g.qz[s >> 1] = 0f; }   // rock between them
        // No cell gives more than it has.
        for (int k = 0; k < m; k++)
        {
            if (!g.awake[k]) continue; Span(g, k, out int x0, out int z0, out int x1, out int z1);
            for (int z = z0; z < z1; z++)
                for (int x = x0; x < x1; x++)
                {
                    int q = z * n + x; float gives = max(g.qx[q], 0f) + max(g.qz[q], 0f) + (x > 0 ? max(-g.qx[q - 1], 0f) : 0f) + (z > 0 ? max(-g.qz[q - n], 0f) : 0f), has = g.depth[q] * g.cell / g.dt;
                    g.keep[q] = g.source[q] > g.ground[q] || !(gives > has) ? 1f : has / gives;
                }
        }
    }

    // A little of the flow before and behind (de Almeida et al. 2012): takes the ringing out from cell to cell.
    // Thin water that runs fast does so in pulses, and flickers: more there. Not in slow water, which would never come to rest.
    static float4 Calmed(float4 f, float4 before, float4 behind, float4 d) => f + (0.05f + select(0f, 0.15f * saturate(2f - 10f * d) * saturate(2f * abs(f) / max(d, 0.01f) - 1f), d < 0.2f & d > Film)) * (before - 2f * f + behind);
    static float Calmed(float f, float before, float behind, float d) => f + (0.05f + select(0f, 0.15f * saturate(2f - 10f * d) * saturate(2f * abs(f) / max(d, 0.01f) - 1f), d < 0.2f & d > Film)) * (before - 2f * f + behind);

    static float4 Through(in Grid g, int a, int b, float4 q)
    {
        float4 da = At(g.depth + a), db = At(g.depth + b), ga = At(g.ground + a), gb = At(g.ground + b), la = ga + da, lb = gb + db, h = max(la, lb) - max(ga, gb); bool4 none = da <= Film & db <= Film | At(g.source + a) > ga & At(g.source + b) > gb | h <= Film;
        if (all(none)) return 0f;
        h = max(h, Film); float4 bed = max(At(g.rough + a), At(g.rough + b)); float dt = g.dt;
        q = (q + dt * kG * h * (la - lb) / g.cell) / (1f + dt * kDrag + dt * kG * bed * bed * abs(q) / (h * h * Cube(h)));
        float4 most = h * min(kFastest, 0.2f * g.cell / dt); return select(clamp(q, -most, most), 0f, none);
    }
    static float Through1(in Grid g, int a, int b, float q)
    {
        float da = g.depth[a], db = g.depth[b], ga = g.ground[a], gb = g.ground[b]; if (da <= Film && db <= Film || g.source[a] > ga && g.source[b] > gb) return 0f;
        float la = ga + da, lb = gb + db, h = max(la, lb) - max(ga, gb); if (h <= Film) return 0f;
        float bed = max(g.rough[a], g.rough[b]), dt = g.dt;
        q = (q + dt * kG * h * (la - lb) / g.cell) / (1f + dt * kDrag + dt * kG * bed * bed * abs(q) / (h * h * Cube(h).x));
        float most = h * min(kFastest, 0.2f * g.cell / dt); return clamp(q, -most, most);
    }
    // The cube root, to 1 in 500: the friction needs no more.
    static float4 Cube(float4 x) { float4 y = asfloat(asint(x) / 3 + 0x2A514067); return (2f * y + x / (y * y)) * (1f / 3f); }

    // What really goes through a side: as much as the cell it comes from can pay for.
    static float Real(in Grid g, float q, int from, int to) { int o = q > 0f ? from : to; return g.source[o] > g.ground[o] ? q : q * g.keep[o]; }

    [BurstCompile] static void Pours(ref Grid g)
    {
        int m = g.blocks * g.blocks, n = g.n; float dt = g.dt;
        for (int k = 0; k < m; k++)
        {
            if (!g.awake[k]) continue; Span(g, k, out int x0, out int z0, out int x1, out int z1); g.dry[k] += dt; float most = 0f, held = 0f; bool any = false, west = false, east = false, south = false, north = false;
            for (int z = z0; z < z1; z++)
                for (int x = x0; x < x1; x++)
                {
                    int q = z * n + x; if (g.source[q] > g.ground[q]) continue;
                    float into = -Real(g, g.qx[q], q, q + 1) - Real(g, g.qz[q], q, q + n);
                    if (x > 0) into += Real(g, g.qx[q - 1], q - 1, q);
                    if (z > 0) into += Real(g, g.qz[q - n], q - n, q);
                    into = into / g.cell + g.fed[q];
                    float lack = g.hold[q] - kSlack - g.ground[q] - g.depth[q]; if (lack > 0f) { lack = min(2f * lack, 0.05f); into += lack; held += lack; }   // (never for NaN)
                    float now = g.depth[q] + into * dt, by = abs(into); most = max(most, by);
                    if (now < 0.012f) now -= 0.0005f * dt;   // the last of it sinks into the ground
                    g.depth[q] = max(now, 0f);
                    if (now <= Film) continue;
                    any = true; if (by < kCalm) continue;
                    west |= x == x0; east |= x == x1 - 1; south |= z == z0; north |= z == z1 - 1;
                }
            if (any) { g.wanted[k] = true; g.dry[k] = 0f; }
            if (west && x0 > 0) g.wanted[k - 1] = true; if (east && x1 < n - 1) g.wanted[k + 1] = true; if (south && z0 > 0) g.wanted[k - g.blocks] = true; if (north && z1 < n - 1) g.wanted[k + g.blocks] = true;
            g.held[k] = held; g.calm[k] = most > kCalm ? 0f : g.calm[k] + dt;
        }
    }
}
