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

        // World Domain's own noise (WorldDomain.compute), with an integer hash in place of its sine, so a seed gives the same map everywhere.
        // One unit is 450 / 1.75 cells of 222 m.
        public const double kMapUnit = 149333.0 / 672 * 450 / 1.75;
        static double Knot(int x, int z, int seed, double dx, double dz) { uint h = Hash(x, z, seed); return ((h & 0xffff) / 32767.5 - 1) * dx + ((h >> 16) / 32767.5 - 1) * dz; }
        static double Patch(double x, double z, int seed)
        {
            int ix = (int)Math.Floor(x), iz = (int)Math.Floor(z); double u = x - ix, v = z - iz;
            return (Knot(ix, iz, seed, u, v) * (1 - u) + Knot(ix + 1, iz, seed, u - 1, v) * u) * (1 - v) + (Knot(ix, iz + 1, seed, u, v - 1) * (1 - u) + Knot(ix + 1, iz + 1, seed, u - 1, v - 1) * u) * v;
        }
        static double Octaves(double x, double z, int seed) { double t = 0, m = 0, a = 1, f = 2; for (int i = 0; i < 6; i++) { t += Patch(x * f, z * f, seed) * a; m += a; a *= 0.5; f *= 2.25; } return t / m; }

        // The twice-bent map, as height in m
        public static float[] WorldMap(Size s, float cell, int seed)
        {
            var o = new float[s.N]; const double c = 0.63;
            Rows.Run(s.H, (a, b) =>
            {
                for (int i = a * s.W; i < b * s.W; i++)
                {
                    double x = (i % s.W + 0.5) * cell / kMapUnit, z = (i / s.W + 0.5) * cell / kMapUnit, hx = Octaves(x, z, seed) + c, hz = Octaves(x + 2, z + 4, seed) + c, gx = Octaves(x + hx + 2, z + hz + 6, seed) + c, gz = Octaves(x + hx + 0.2, z + hz + 0.6, seed) + c;
                    o[i] = (float)((Octaves(x - 0.1 + gx, z - 0.1 + gz, seed) + c - 0.67) * 1e6 / 314);
                }
            });
            return o;
        }

        // The slow noises of its climate: heat, rain, pressure
        public static void ClimateNoises(Size s, float cell, int seed, float[] heat, float[] rain, float[] pressure)
        {
            Rows.Run(s.H, (a, b) =>
            {
                for (int i = a * s.W; i < b * s.W; i++)
                {
                    double x = (i % s.W + 0.5) * cell / kMapUnit, z = (i / s.W + 0.5) * cell / kMapUnit, px = x * 0.75 + 19.5, pz = z * 0.75 + 81.3;
                    heat[i] = (float)Octaves(x * 0.45 + 17.2, z * 0.45 + 83.1, seed); rain[i] = (float)Octaves(x * 0.65 + 61.2, z * 0.65 + 19.7, seed); pressure[i] = (float)((Patch(px, pz, seed) + 0.4 * Patch(px * 2.25, pz * 2.25, seed)) / 1.4);
                }
            });
        }
    }
}
