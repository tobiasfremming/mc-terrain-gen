using System;

namespace WorldBuild
{
    // Gradient noise in world metres with an integer hash: the same on every computer (core2.py: noise, fbm).
    public static class WorldNoise
    {
        public static uint Hash(int x, int z, int seed)
        {
            unchecked { uint h = (uint)x * 374761393u + (uint)z * 668265263u + (uint)seed * 1442695041u; h = (h ^ (h >> 13)) * 1274126177u; return h ^ (h >> 16); }
        }

        static void Add(float[] o, Size s, double x0, double z0, double cell, double wave, int seed, float amount)
        {
            int w = s.W;
            Rows.Run(s.H, (from, to) =>
            {
                for (int z = from; z < to; z++)
                {
                    double pz = (z0 + z * cell) / wave; int iz = (int)Math.Floor(pz), last = int.MinValue; double fz = pz - iz, v = Fade(fz), c00 = 0, s00 = 0, c10 = 0, s10 = 0, c01 = 0, s01 = 0, c11 = 0, s11 = 0;
                    for (int x = 0; x < w; x++)
                    {
                        double px = (x0 + x * cell) / wave; int ix = (int)Math.Floor(px); double fx = px - ix, u = Fade(fx);
                        if (ix != last) { last = ix; Turn(ix, iz, seed, out c00, out s00); Turn(ix + 1, iz, seed, out c10, out s10); Turn(ix, iz + 1, seed, out c01, out s01); Turn(ix + 1, iz + 1, seed, out c11, out s11); }
                        double a = c00 * fx + s00 * fz, b = c10 * (fx - 1) + s10 * fz, c = c01 * fx + s01 * (fz - 1), d = c11 * (fx - 1) + s11 * (fz - 1);
                        o[z * w + x] += amount * (float)(1.5 * ((a * (1 - u) + b * u) * (1 - v) + (c * (1 - u) + d * u) * v));
                    }
                }
            });
        }
        static void Turn(int x, int z, int seed, out double c, out double s) { double a = Hash(x, z, seed) * 1.4629181e-9; c = Math.Cos(a); s = Math.Sin(a); }
        static double Fade(double f) => f * f * f * (f * (f * 6 - 15) + 10);

        // Octaves shorter than two cells are left out
        public static float[] Fbm(Size s, double x0, double z0, float cell, float wave, int octaves, int seed)
        {
            var o = new float[s.N]; double length = wave; float a = 1f, sum = 0f;
            for (int i = 0; i < octaves && !(length < 2.0 * cell); i++, length *= 0.5, a *= 0.5f) { Add(o, s, x0, z0, cell, length, seed + i, a); sum += a; }
            if (sum > 0f) for (int i = 0; i < o.Length; i++) o[i] /= sum;
            return o;
        }
    }
}
