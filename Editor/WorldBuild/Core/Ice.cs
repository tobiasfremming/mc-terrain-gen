using System;

namespace WorldBuild
{
    // The ice age. Snow gathers on cold mountains and runs down the river valleys as ice; the more ice, the deeper and wider it digs.
    // From that one rule: U-shaped valleys, bowls under the peaks with sharp ridges between them, side valleys left hanging, long valley
    // lakes, and fjords where the ice reached the sea.
    public static class Ice
    {
        const float kFull = 4e7f;     // m2 of snowfield whose glacier digs to the full depth
        const float kLeast = 6e5f;      // the smallest glacier
        static float S(float a, float b, float x) => Grid.Smooth(a, b, x);

        public static void Carve(World w, WorldSettings s)
        {
            if (s.ice <= 0f) return; int n = w.size.N; float dx = w.cell; float[] z = w.height; var flow = new float[n];
            // mountains, by the height range within 5 km: polar ranges have long even slopes, which count as calm by their steepness
            int window = (int)(5000f / dx) | 1; var low = new float[n]; for (int i = 0; i < n; i++) low[i] = -Math.Max(z[i], 0f); low = Grid.MaxFilter(low, w.size, window); var relief = Grid.MaxFilter(z, w.size, window); for (int i = 0; i < n; i++) relief[i] = S(120f, 520f, relief[i] + low[i]); relief = Grid.Blur(relief, w.size, 1200f / dx);
            for (int i = 0; i < n; i++) if (!w.outlet[i]) flow[i] = dx * dx * S(s.iceCold + 0.06f, s.iceCold - 0.12f, w.temperature[i]) * relief[i] * (0.4f + w.rain[i]);
            bool any = false;
            for (int t = n - 1; t >= 0; t--)
            {
                int i = w.order[t], r = w.receiver[i]; if (r < 0) continue; any |= flow[i] > kLeast;
                // it melts in warm land and spreads out thin on plains
                float lost = S(s.iceCold - 0.02f, s.iceCold + 0.2f, w.temperature[i]) / 2500f + (1f - relief[i]) / 12000f; flow[r] += flow[i] * (float)Math.Exp(-lost * dx);
            }
            if (!any) return;

            var rock = WorldNoise.Fbm(w.size, 0, 0, dx, 5000f, 3, 41 + s.seed * 1000);    // softer and harder rock along a valley: basins and thresholds
            var edge = WorldNoise.Fbm(w.size, 0, 0, dx, 1600f, 3, 43 + s.seed * 1000);      // no valley is a pipe: its sides come and go
            var coast = Grid.Distance(w.outlet, w.size, null); var z0 = (float[])z.Clone(); var near = new int[n]; float hard = (float)Math.Sqrt(s.ice);
            for (float lo = kLeast; lo < 3e9f; lo *= 3f)
            {
                var m = new bool[n]; bool some = false; for (int i = 0; i < n; i++) some |= m[i] = !w.outlet[i] && flow[i] > lo && flow[i] <= lo * 3.2f; if (!some) continue; var away = Grid.Distance(m, w.size, near);
                Rows.Run(w.size.H, (a, b) =>
                {
                    for (int i = a * w.size.W; i < b * w.size.W; i++)
                    {
                        if (w.outlet[i]) continue; int g = near[i]; float d = away[i] * dx * (1f + 0.55f * edge[i]), size = Math.Min(flow[g] / kFull, 2f), wide = 300f * (float)Math.Pow(size, 0.4) * hard * (1f + 0.5f * rock[g]); if (d > 6f * wide + 1500f) continue;
                        // near the sea the ice was thickest, and it thinned out at the mouth, which leaves a sill
                        float km = coast[g] * dx / 1000f, place = (0.55f + 0.45f * S(45f, 15f, km)) * (0.22f + 0.78f * S(0f, 5f, km)) * (1f + rock[g]) * (0.1f + 0.9f * relief[g]); float dug = Math.Min(s.fjordDepth * s.ice * (float)Math.Pow(size, 0.65) * place, s.fjordDepth * Math.Max(s.ice, 1f));
                        // a flat floor, then a wall that steepens to about 55 degrees
                        float over = Math.Max(d - wide, 0f), bend = 0.8f * wide + 80f, turn = 1.4f * bend, wall = over < turn ? over * over / (2f * bend) : turn * turn / (2f * bend) + 1.4f * (over - turn); z[i] = Math.Min(z[i], z0[g] - dug + wall);
                    }
                });
            }
            Shape.Reroute(w);
        }
    }
}
