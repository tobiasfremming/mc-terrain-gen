using System;

namespace WorldBuild
{
    // All 0..1 but height (m) and wind. weatherTemperature is the form the weather takes apart again (WeatherClimate, SkyWeather).
    public sealed class ClimateMaps { public Size size; public float[] height, coast, pressure, windX, windZ, vapour, rain, temperature, weatherTemperature; }

    // World Domain's climate on a given height map (fclimate.py; temperature as in sheet2.py). z of the map is latitude: poles at both edges.
    public static class Climate
    {
        const float kUnit = 222.2217f * 450f / 1.75f;       // m of one unit of World Domain's coordinates
        static float S(float a, float b, float x) => Grid.Smooth(a, b, x);
        static float C01(float v) => v < 0f ? 0f : v > 1f ? 1f : v;
        static double C01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;

        static float At(float[] a, int W, int H, float x, float z)
        {
            x = x < 0f ? 0f : x > W - 1 ? W - 1 : x; z = z < 0f ? 0f : z > H - 1 ? H - 1 : z; int i = (int)x, j = (int)z; float fx = x - i, fz = z - j; int k = j * W + i, r = i + 1 < W ? 1 : 0, u = j + 1 < H ? W : 0;
            return (a[k] * (1f - fx) + a[k + r] * fx) * (1f - fz) + (a[k + u] * (1f - fx) + a[k + u + r] * fx) * fz;
        }

        public static ClimateMaps Run(Land land, World w)
        {
            float k = (float)w.size.H / land.size.H; return FromHeight(Grid.Resample(Grid.Blur(w.height, w.size, 0.45f * k), w.size, 1f, land.size, k, false), land);
        }

        public static ClimateMaps FromHeight(float[] E, Land land)
        {
            Size size = land.size; int W = size.W, H = size.H, n = size.N; float N = kUnit * land.scale / land.cell; float[] heat = land.noiseHeat, wet = land.noiseRain, press = land.noisePressure;
            void Cells(Action<int, int, int> body) => Rows.Run(H, (a, b) => { for (int z = a; z < b; z++) for (int x = 0; x < W; x++) body(z * W + x, x, z); });
            float Lat(int z) => Math.Abs(2f * (z + 0.5f) / H - 1f);
            var sea = new bool[n]; var dry = new bool[n]; var h = new float[n]; for (int i = 0; i < n; i++) { h[i] = E[i] * 314f / 1e6f; sea[i] = E[i] < 0f; dry[i] = !sea[i]; }
            float[] toLand = Grid.Distance(dry, size, null), toSea = Grid.Distance(sea, size, null); var coast = new float[n]; for (int i = 0; i < n; i++) coast[i] = C01((sea[i] ? toLand[i] : toSea[i]) / N / 0.35f);

            // pressure belts by latitude, land against sea; the wind blows from high to low and is turned by the earth's spin
            var p0 = new float[n]; var pressure = new float[n]; Cells((i, x, z) => { float lat = Lat(z); p0[i] = C01(0.5f - 0.17f * (float)Math.Cos(3 * Math.PI * lat) + (S(-0.025f, 0.025f, h[i]) - 0.5f) * (-0.28f + 0.53f * S(0.15f, 0.78f, lat)) + 0.42f * press[i]); });
            var sx = new float[32]; var sz = new float[32]; var sw = new float[32]; float total = 1f; for (int i = 0; i < 32; i++) { double a = i * 2.39996323, r = Math.Sqrt((i + 0.5) / 32); sx[i] = (float)(Math.Cos(a) * r * 0.2 * N); sz[i] = (float)(Math.Sin(a) * r * 0.2 * N); total += sw[i] = (float)Math.Exp(-2 * r * r); }
            Cells((i, x, z) => { float p = p0[i]; for (int k = 0; k < 32; k++) p += sw[k] * At(p0, W, H, x + sx[k], z + sz[k]); pressure[i] = p / total; });
            float[] u = new float[n], v = new float[n]; float g = 0.04f * N;
            Cells((i, x, z) =>
            {
                float gx = (At(pressure, W, H, x + g, z) - At(pressure, W, H, x - g, z)) / 0.08f, gz = (At(pressure, W, H, x, z + g) - At(pressure, W, H, x, z - g)) / 0.08f, turn = (float)Math.Sin((2.0 * (z + 0.5) / H - 1) * Math.PI / 2) * 2f;
                float a = -gx * 0.4f - gz * turn, b = -gz * 0.4f + gx * turn, l = 1f + (float)Math.Sqrt(a * a + b * b); u[i] = a / l; v[i] = b / l;
            });

            // vapour carried by the wind, refilled by the sea, wrung out where the ground rises
            var from = new float[2][]; from[0] = new float[n]; from[1] = new float[n]; float dt = 0.065f / 3f * N; var ground = new float[n]; for (int i = 0; i < n; i++) ground[i] = Math.Max(h[i], 0f);
            float[] rain0 = new float[n], gain = new float[n], loss = new float[n], start = new float[n];
            Cells((i, x, z) =>
            {
                float X = x, Z = z; for (int k = 0; k < 3; k++) { float mz = Math.Min(Math.Max(Z - At(v, W, H, X, Z) * dt * 0.5f, 0f), H - 1), mx = Math.Min(Math.Max(X - At(u, W, H, X, Z) * dt * 0.5f, 0f), W - 1), dz = At(v, W, H, mx, mz) * dt, dx = At(u, W, H, mx, mz) * dt; Z = Math.Min(Math.Max(Z - dz, 0f), H - 1); X = Math.Min(Math.Max(X - dx, 0f), W - 1); }
                from[0][i] = X; from[1][i] = Z; double lat = Lat(z), hi = C01(ground[i] / 0.25), deep = C01(Math.Max(-h[i], 0f) / 0.3);
                double warm = C01(1 - 0.8 * Math.Pow(lat, 1.2) - hi * hi * hi * 0.85 - (sea[i] ? 0.3 + deep * deep * 0.6 : 0) + 0.45 * heat[i]), a = lat / 0.24, b = (lat - 0.34) / 0.14, c = (lat - 0.65) / 0.2;
                double r = 0.28 + 0.27 * Math.Exp(-a * a) - 0.18 * Math.Exp(-b * b) + 0.10 * Math.Exp(-c * c) + 0.30 * (sea[i] ? 1 : Math.Exp(-coast[i] * 3.5)) + 1.25 * wet[i]; r = C01(r * (1 - 0.35 * S(0.75f, 1f, (float)lat)));
                float lift = sea[i] ? 0f : (float)(1 - Math.Exp(-28 * Math.Max(ground[i] - At(ground, W, H, X, Z), 0f))) * S(0.02f, 0.25f, (float)Math.Sqrt(u[i] * u[i] + v[i] * v[i]));
                rain0[i] = (float)r; gain[i] = (float)(sea[i] ? 0.10 + 0.15 * (1 - lat) : 0.003 + r * 0.015 * (0.25 + 0.75 * warm)); loss[i] = (float)(0.012 + 0.022 * r + 0.16 * lift); start[i] = sea[i] ? 0.95f : (float)(0.1 + 0.25 * r);
            });
            int s = W > 900 ? 2 : 1, w2 = (W + s - 1) / s, h2 = (H + s - 1) / s; var vap = new float[w2 * h2]; var next = new float[vap.Length];      // moisture is smooth: every second cell of big maps will do
            for (int z = 0; z < h2; z++) for (int x = 0; x < w2; x++) vap[z * w2 + x] = start[z * s * W + x * s];
            for (int f = 0; f < 400; f++)
            {
                Rows.Run(h2, (a, b) => { for (int z = a; z < b; z++) for (int x = 0; x < w2; x++) { int i = z * s * W + x * s; float q = At(vap, w2, h2, from[0][i] / s, from[1][i] / s); q += (1f - q) * gain[i]; next[z * w2 + x] = q - q * loss[i]; } }); (vap, next) = (next, vap);
            }
            var o = new ClimateMaps { size = size, height = E, coast = coast, pressure = pressure, windX = u, windZ = v, vapour = new float[n], rain = new float[n], temperature = new float[n], weatherTemperature = new float[n] };
            Cells((i, x, z) =>
            {
                float q = C01(At(vap, w2, h2, (float)x / s, (float)z / s) / Math.Max(1f - loss[i], 0.5f)); o.vapour[i] = q; o.rain[i] = rain0[i] + (float)(1 - Math.Exp(-q * loss[i] * 15) - rain0[i]) * 0.72f;
                double lat = Math.Abs(-1 + 2.0 * z / (H - 1)), deep = C01(-h[i] / 0.3), hill = C01(E[i] / 3000.0), common = 1 - 0.8 * Math.Pow(lat, 1.2) + 0.45 * heat[i]; float pole = S(0.74f, 0.96f, (float)lat);
                o.temperature[i] = (float)C01(common - (sea[i] ? 0.12 + deep * deep * 0.6 : Math.Pow(hill, 1.3) * 0.85) - 0.34 * pole);
                double old = C01(E[i] / 2500.0), bed = C01(-E[i] / 3000.0); o.weatherTemperature[i] = (float)C01(common - 0.85 * old * old * old - (sea[i] ? 0.3 + bed * bed * 0.6 : 0) - 0.34 * C01((lat - 0.74) / 0.22));
            });
            return o;
        }
    }
}
