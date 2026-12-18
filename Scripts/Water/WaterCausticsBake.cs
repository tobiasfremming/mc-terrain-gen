using UnityEngine;

// Offline caustics (water Task 12d, look pass): light refracted through a moving water surface, gathered on planes
// under it. Editor/WaterCausticsBuilder turns the result into the Texture2DArray the terrain and rock shaders
// sample (WaterCaustics.hlsl). Pure and deterministic (no Unity objects): testable, and the builder only stores it.
//
// The surface is a sum of sine waves whose wave vectors are whole numbers of cycles per tile (so the tile wraps
// seamlessly) and whose angular frequencies are whole numbers of cycles per loop (so the animation loops). Parallel
// sunlight falls straight down, refracts at the surface (Snell, n = 1.33) and travels to a plane `depth` below the
// mean level; every photon (a regular grid of `oversample`^2 per texel, deposited bilinearly, wrapped) adds to the
// texel it lands in. Intensity is normalised so the mean is exactly 1 (energy is conserved: the bright filaments are
// paid for by dark gaps), and stored as intensity / MaxIntensity in 0..1.
//
// Units: one tile = 1. The shader maps the tile to world metres (WaterSystem.causticScale), so a depth here is a
// fraction of a tile. Waves near |n| 2..7 cycles per tile with amplitudes ~1/|n|^2 focus light at ~0.25 tile: the
// shallow slice (depth 0.16) shows a softer, just-forming network, the deep slice (0.3) sharp curved filaments
// (offline check: mean 1, median ~0.7 / ~0.5, p99 ~5-6 / ~8; images looked at in the bake harness).
//
// Slice layout of the texture: slice = depthIndex * frames + frame.
//
// 128 frames (192^2): the shader cross-fades neighbouring frames, which reads as motion only when they are alike.
// Consecutive-frame correlation (deep slice): 32 frames 0.42 (a visible stepping cross-fade: the 'choppy' look),
// 64 0.70, 96 0.83, 128 0.90.
public static class WaterCausticsBake
{
    public const float MaxIntensity = 8f;   // stored value = intensity / MaxIntensity (the mean, 1, is stored as 0.125)
    public const float Ior = 1.33f;

    public struct Settings
    {
        public int resolution;     // texels per side
        public int frames;         // animation frames per loop
        public float[] depths;     // plane depths (tile units), one slice set each
        public int waves;          // sine waves in the surface
        public int oversample;     // photons per texel per axis
        public float focus;        // wanted focal length (tile units): sets the wave amplitudes
        public int seed;

        public static Settings Default => new Settings
        {
            resolution = 192, frames = 128, depths = new[] { 0.16f, 0.3f }, waves = 16, oversample = 4, focus = 0.25f, seed = 7,
        };
    }

    public struct Wave { public int nx, ny, cycles; public float amplitude, phase; }

    // The waves: integer wave vectors with 2 <= |n| <= 7 spread over all directions, 1..3 cycles per loop, amplitude
    // a / |n|^2 with `a` chosen so the summed RMS curvature focuses parallel light at `focus`
    // (f ~ n / ((n - 1) kappa) for a thin lens of curvature kappa).
    public static Wave[] MakeWaves(Settings s)
    {
        var rng = new System.Random(s.seed);
        var w = new Wave[Mathf.Max(1, s.waves)];
        for (int i = 0; i < w.Length; i++)
        {
            int nx, ny;
            do { nx = rng.Next(-7, 8); ny = rng.Next(-7, 8); }
            while (nx * nx + ny * ny < 4 || nx * nx + ny * ny > 49);
            w[i] = new Wave { nx = nx, ny = ny, cycles = 1 + rng.Next(3), phase = (float)(rng.NextDouble() * 2.0 * System.Math.PI) };
        }
        // each wave's curvature amplitude is a * (2 pi)^2 (amplitude a / |n|^2 times k^2); random phases add in RMS
        float kappa = Ior / ((Ior - 1f) * Mathf.Max(0.01f, s.focus));
        float a = kappa / (Mathf.Sqrt(w.Length * 0.5f) * 4f * Mathf.PI * Mathf.PI);
        for (int i = 0; i < w.Length; i++) w[i].amplitude = a / (w[i].nx * w[i].nx + w[i].ny * w[i].ny);
        return w;
    }

    // Intensity (mean 1) of frame `frame` on every depth plane: result[d][y * res + x].
    public static float[][] BakeFrame(Settings s, Wave[] waves, int frame)
    {
        int res = s.resolution, os = Mathf.Max(1, s.oversample), n = res * os;
        int nd = s.depths.Length;
        var acc = new float[nd][];
        for (int d = 0; d < nd; d++) acc[d] = new float[res * res];
        float tau = (float)frame / Mathf.Max(1, s.frames);
        const float twoPi = 2f * Mathf.PI;
        float eta = 1f / Ior;
        int wc = waves.Length;
        var kx = new float[wc]; var ky = new float[wc]; var amp = new float[wc]; var ph = new float[wc];
        for (int i = 0; i < wc; i++)
        {
            kx[i] = twoPi * waves[i].nx; ky[i] = twoPi * waves[i].ny; amp[i] = waves[i].amplitude;
            ph[i] = waves[i].phase - twoPi * waves[i].cycles * tau;
        }
        for (int j = 0; j < n; j++)
        {
            float y = (j + 0.5f) / n;
            for (int i = 0; i < n; i++)
            {
                float x = (i + 0.5f) / n;
                float h = 0f, hx = 0f, hy = 0f;
                for (int k = 0; k < wc; k++)
                {
                    float th = kx[k] * x + ky[k] * y + ph[k];
                    float c = Mathf.Cos(th), sn = Mathf.Sin(th);
                    h += amp[k] * c;
                    hx -= amp[k] * kx[k] * sn;
                    hy -= amp[k] * ky[k] * sn;
                }
                // normal (z up), light straight down L = (0, 0, -1): Snell, T = eta L + (eta c1 - c2) N
                float inv = 1f / Mathf.Sqrt(hx * hx + hy * hy + 1f);
                float nxv = -hx * inv, nyv = -hy * inv, nzv = inv;
                float c1 = nzv;
                float c2 = Mathf.Sqrt(Mathf.Max(0f, 1f - eta * eta * (1f - c1 * c1)));
                float f = eta * c1 - c2;
                float tx = f * nxv, ty = f * nyv, tz = -eta + f * nzv;   // tz < 0
                for (int d = 0; d < nd; d++)
                {
                    float t = (h + s.depths[d]) / -tz;
                    Splat(acc[d], res, x + tx * t, y + ty * t);
                }
            }
        }
        float norm = (float)res * res / ((float)n * n);   // photons per texel -> mean 1
        for (int d = 0; d < nd; d++)
            for (int p = 0; p < acc[d].Length; p++) acc[d][p] *= norm;
        return acc;
    }

    // Bilinear deposit of one photon at (u, v) in tile units, wrapped.
    static void Splat(float[] a, int res, float u, float v)
    {
        float fx = u * res - 0.5f, fy = v * res - 0.5f;
        int x0 = Mathf.FloorToInt(fx), y0 = Mathf.FloorToInt(fy);
        float wx = fx - x0, wy = fy - y0;
        int xa = ((x0 % res) + res) % res, xb = (xa + 1) % res;
        int ya = ((y0 % res) + res) % res, yb = (ya + 1) % res;
        a[ya * res + xa] += (1f - wx) * (1f - wy);
        a[ya * res + xb] += wx * (1f - wy);
        a[yb * res + xa] += (1f - wx) * wy;
        a[yb * res + xb] += wx * wy;
    }

    // The stored byte for an intensity (linear: the texture's mips then average intensity, so distance fades to 1).
    public static byte Encode(float intensity) => (byte)Mathf.Clamp(Mathf.RoundToInt(intensity / MaxIntensity * 255f), 0, 255);
    public static float Decode(byte b) => b / 255f * MaxIntensity;
}
