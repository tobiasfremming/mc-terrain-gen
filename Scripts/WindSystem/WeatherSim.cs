using System;
using UnityEngine;

// The weather of the whole world, step by step (WEATHER.md: what causes what, with the numbers). The wind of each step is a pure function of seed and clock;
// what is remembered is how much wetter and warmer than usual the air is (the wind carries both), how clouded the last hours were, and what lies on the
// ground. Steps lie at fixed moments, so the same seed and the same start give the same weather whatever the frame rate. No scene, any one thread.
public sealed class WeatherSim
{
    public const int StepsPerCross = 25;        // steps in the time a system takes to travel its radius
    public const int Pieces = 21;               // a step is cut into, some 2 ms each on Unity's Mono
    const int kSpin = 25;                       // steps from a cold start to real weather

    // The numbers of the weather. Spread: one standard deviation of the air's unrest.
    const float
        kMoistNoise = 0.30f, kMoistTau = 0.8f,          // wetter and drier air born by chance; crossings to forget
        kMoistOne = 0.15f,                              // this much more moisture than usual is one spread
        kWarmTauLand = 0.9f, kWarmTauSea = 0.6f, kWarmMost = 14f,
        kBands = 1.1f,                                  // bands of cloud and gaps that drift through
        kLow = 2.3f, kHigh = 1.7f, kFront = 1.0f, kLift = 0.8f,
        kRainDries = 1.6f, kWetGives = 0.10f,           // moisture a crossing of full rain takes, of wet warm ground gives
        kSpent = 2.4f, kSpentHours = 10f,               // unrest that hours of full rain use up, and for how long
        kDustRises = 0.35f, kDustSettles = 1.6f, kDustWashed = 0.2f,    // hours of the day
        kDustCaught = 0.3f,                             // the same over grown land: leaves and grass catch it, and none is raised anew
        kGustRuns = 1.5f, kGustHours = 1.6f,            // the cold air under a storm runs ahead of it, so much faster than the wind, so long
        kMean = -0.07f, kSpread = 1.22f;                 // of the sum: measured (Tools~/WindHarness climate), so the odds come out right

    readonly WindModel m; readonly WeatherClimate clim; readonly WindParams p;
    readonly int w, h; readonly float cellsPerMs;       // cells a 1 m/s wind carries weather in a step
    public readonly double step;                        // s
    readonly float hours;                               // of the day in a step
    readonly WindWorldState air;
    float[] moist, warm, moist2, warm2;                 // wetter, warmer than usual
    float[] dust, gust, dust2, gust2;
    readonly float[] sand, sandTop;                     // what the dust has laid (WeatherSand)
    readonly float[] shade, wet, snow, rainNow, shower, noise, bands, spent, tower;
    readonly float[] table = new float[512];            // Magnus, -80 .. 80 deg C
    long done; int phase; float dayShare, season;

    public double Time => done * step;                  // of the last whole step

    public WeatherSim(WindModel model)
    {
        m = model; p = m.p; clim = m.weather; w = m.world.w; h = m.world.h; int n = w * h;
        double cross = p.stormCrossMinutes * 60.0;
        step = cross / StepsPerCross; hours = (float)(step / p.DaySeconds * 24.0);
        cellsPerMs = p.stormRadius * h / 10f / StepsPerCross;    // a 10 m/s wind crosses a storm's radius in stormCrossMinutes, as the storms do
        air = m.NewState();
        moist = new float[n]; warm = new float[n]; moist2 = new float[n]; warm2 = new float[n];
        sand = new float[n]; sandTop = new float[n];
        dust = new float[n]; gust = new float[n]; dust2 = new float[n]; gust2 = new float[n];
        shade = new float[n]; wet = new float[n]; snow = new float[n]; rainNow = new float[n]; shower = new float[n]; noise = new float[n]; bands = new float[n]; spent = new float[n]; tower = new float[n];
        for (int i = 0; i < table.Length; i++) table[i] = WeatherRules.Vapour(-80f + i * 160f / 511f);
    }

    float Vapour(float t) { float x = Mathf.Clamp((t + 80f) * (511f / 160f), 0f, 510.99f); int i = (int)x; return table[i] + (table[i + 1] - table[i]) * (x - i); }

    public void CopyFrom(WeatherSim o)
    {
        done = o.done; phase = 0;
        int n = w * h;
        Array.Copy(o.moist, moist, n); Array.Copy(o.warm, warm, n); Array.Copy(o.shade, shade, n);
        Array.Copy(o.wet, wet, n); Array.Copy(o.snow, snow, n); Array.Copy(o.sand, sand, n); Array.Copy(o.sandTop, sandTop, n); Array.Copy(o.rainNow, rainNow, n); Array.Copy(o.spent, spent, n); Array.Copy(o.tower, tower, n); Array.Copy(o.dust, dust, n); Array.Copy(o.gust, gust, n);
    }

    // The weather up to just before t, from nothing: drawn by chance from the odds, then blown about for one crossing.
    public void Start(double t, WeatherMap into)
    {
        done = (long)Math.Floor(t / step) - kSpin; phase = 0;
        Season(done * step); Noise(done * step);
        float late = m.world.Season(Time - p.yearDays * p.DaySeconds / 12.0);
        for (int c = 0; c < moist.Length; c++)
        {
            ref readonly WeatherClimate.Cell k = ref clim.cells[c];
            moist[c] = noise[c] * kMoistNoise; warm[c] = 0f; shade[c] = 0.3f; rainNow[c] = spent[c] = tower[c] = dust[c] = gust[c] = sand[c] = sandTop[c] = 0f; wet[c] = 0.5f * k.rainfall;
            snow[c] = k.land < 0.5f ? 0f : 90f * WeatherRules.Smooth(1f, -14f, k.warm + k.season * late - WeatherRules.Lapse * 0.001f * k.height) * WeatherRules.Smooth(0.05f, 0.5f, k.rainfall);
        }
        for (int i = 0; i < kSpin; i++) while (!Work(into)) { }
    }

    // One piece of the next step (a few ms at most). True: the step is whole and 'into' holds its weather.
    public bool Work(WeatherMap into)
    {
        double t = (done + 1) * step;
        switch (phase)
        {
            case 0: m.world.Pressure(t, air, WindTerms.All); m.world.Systems(t, air, WindTerms.All, 0, p.stormSlots / 3); break;
            case 1: m.world.Systems(t, air, WindTerms.All, p.stormSlots / 3, 2 * p.stormSlots / 3); break;
            case 2: m.world.Systems(t, air, WindTerms.All, 2 * p.stormSlots / 3, p.stormSlots); break;
            case 3: m.world.Blow(air, WindTerms.All, 0, h / 2); break;
            case 4: m.world.Blow(air, WindTerms.All, h / 2, h); Season(t); break;
            case 5: Noise(t); break;
            case 6: Carry(0, h / 2); break;
            case 7: Carry(h / 2, h); (moist, moist2) = (moist2, moist); (warm, warm2) = (warm2, warm); (dust, dust2) = (dust2, dust); (gust, gust2) = (gust2, gust); break;
            case 8: Array.Clear(bands, 0, bands.Length); Bands(t, 0); break;
            case 9: case 10: case 11: Bands(t, phase - 8); break;
            case 12: Showers(t); break;
            default: Weather(into, (phase - 13) * h / 8, (phase - 12) * h / 8); break;
        }
        if (++phase < Pieces) return false;
        phase = 0; done++; into.time = t;
        return true;
    }

    int seasonA, seasonB; float seasonF;
    void Season(double t)
    {
        season = m.world.Season(t);
        double day = t / p.DaySeconds; dayShare = (float)(day - Math.Floor(day));
        double y = day / Math.Max(1.0, p.yearDays); y = (y - Math.Floor(y)) * 4.0 - 0.5; int k = (int)Math.Floor(y);
        seasonF = (float)(y - k); seasonA = (k + 4) & 3; seasonB = (k + 5) & 3;
    }

    // Where wet and dry air is born: fixed to the map, changing over a crossing and a half. The wind does the rest.
    void Noise(double t)
    {
        Array.Clear(noise, 0, noise.Length);
        double cross = step * StepsPerCross;
        Octave(0.24f * h, t / (1.5 * cross), 31, 1.05f); Octave(0.105f * h, t / cross, 32, 0.75f);
    }
    readonly float[] lattice = new float[64 * 64];
    void Octave(float size, double phase01, int salt, float amount)
    {
        long g = (long)Math.Floor(phase01); float f = (float)(phase01 - g); f = f * f * (3f - 2f * f);
        int mx = Math.Min(64, (int)(w / size) + 2), my = Math.Min(64, (int)(h / size) + 2);
        // two sets of chances, one going and one coming; the squares keep the contrast even between them
        float a = Mathf.Cos(f * 0.5f * Mathf.PI) * amount, b = Mathf.Sin(f * 0.5f * Mathf.PI) * amount;
        for (int j = 0; j < my; j++)
            for (int i = 0; i < mx; i++)
                lattice[j * 64 + i] = a * (2f * WindWorldLayer.Hash(p.seed + salt * 7919, i, j, (int)g) - 1f) + b * (2f * WindWorldLayer.Hash(p.seed + salt * 7919, i, j, (int)g + 1) - 1f);
        for (int j = 0; j < h; j++)
        {
            float y = j / size; int v = Math.Min((int)y, my - 2); y -= v; y = y * y * (3f - 2f * y); int o = v * 64;
            for (int i = 0; i < w; i++)
            {
                float x = i / size; int u = Math.Min((int)x, mx - 2); x -= u; x = x * x * (3f - 2f * x);
                float s = lattice[o + u] + (lattice[o + u + 1] - lattice[o + u]) * x, n = lattice[o + 64 + u] + (lattice[o + 65 + u] - lattice[o + 64 + u]) * x;
                noise[j * w + i] += s + (n - s) * y;
            }
        }
    }

    // The wind carries the wet and the warm air on. A wind other than the usual one also brings what is usual where it comes from: wet air off the sea,
    // cold air from the poles.
    void Carry(int j0, int j1)
    {
        const float one = 1f / StepsPerCross;
        Vector2[] usualA = m.SeasonWind(seasonA), usualB = m.SeasonWind(seasonB), wind = air.wind;
        float forget = 1f - Mathf.Exp(-one / kMoistTau), land = 1f - Mathf.Exp(-one / kWarmTauLand), sea = 1f - Mathf.Exp(-one / kWarmTauSea), lasts = Mathf.Exp(-hours / kGustHours);
        for (int j = j0; j < j1; j++)
            for (int i = 0; i < w; i++)
            {
                int c = j * w + i; ref readonly WeatherClimate.Cell k = ref clim.cells[c];
                float vx = wind[c].x * cellsPerMs, vy = wind[c].y * cellsPerMs, x = i - vx, y = j - vy;
                x = x < 0f ? 0f : x > w - 1.001f ? w - 1.001f : x; y = y < 0f ? 0f : y > h - 1.001f ? h - 1.001f : y;
                int a = (int)x, b = (int)y, o = b * w + a; x -= a; y -= b;
                float k00 = (1f - x) * (1f - y), k10 = x * (1f - y), k01 = (1f - x) * y, k11 = x * y;
                float q = moist[o] * k00 + moist[o + 1] * k10 + moist[o + w] * k01 + moist[o + w + 1] * k11;
                float t = warm[o] * k00 + warm[o + 1] * k10 + warm[o + w] * k01 + warm[o + w + 1] * k11;
                float d = dust[o] * k00 + dust[o + 1] * k10 + dust[o + w] * k01 + dust[o + w + 1] * k11; dust2[c] = d > 0.002f ? d : 0f;
                float gx = i - kGustRuns * vx, gy = j - kGustRuns * vy; gx = gx < 0f ? 0f : gx > w - 1.001f ? w - 1.001f : gx; gy = gy < 0f ? 0f : gy > h - 1.001f ? h - 1.001f : gy;
                int gi = (int)gx, go = (int)gy; gx -= gi; gy -= go; go = go * w + gi;
                float g = gust[go], g1 = gust[go + 1], g2 = gust[go + w], g3 = gust[go + w + 1]; if (g1 > g) g = g1; if (g2 > g) g = g2; if (g3 > g) g = g3; g *= lasts;      // the strongest near, so it also runs out to the sides
                gust2[c] = g > 0.01f ? g : 0f;
                float dx = vx - (usualA[c].x + (usualB[c].x - usualA[c].x) * seasonF) * cellsPerMs, dy = vy - (usualA[c].y + (usualB[c].y - usualA[c].y) * seasonF) * cellsPerMs;
                q -= dx * k.moistX + dy * k.moistY;
                t -= dx * k.warmX + dy * (k.warmY + SeasonSlope(j) * k.land);
                q += (noise[c] * kMoistNoise - q) * forget;
                q += one * (kWetGives * wet[c] * k.land - kRainDries * rainNow[c]);
                t -= t * (land * k.land + sea * (1f - k.land));
                moist2[c] = q < -0.6f ? -0.6f : q > 0.6f ? 0.6f : q;
                warm2[c] = t < -kWarmMost ? -kWarmMost : t > kWarmMost ? kWarmMost : t;
            }
    }
    // Change of the season's warmth per row, land.
    float SeasonSlope(int j) => 14f * season * Mathf.Cos(((j + 0.5f) / h * 2f - 1f) * 0.5f * Mathf.PI) * Mathf.PI / h;

    // Bands: chances some 25 and 12 km across that lie still in the air. Two sets, each followed back along the wind to where it was born and faded out before the
    // wind has pulled it to threads.
    void Bands(double t, int set)
    {
        double life = step * StepsPerCross * 1.4; int seed = p.seed + 77003;
        // the lattices are turned against each other, else the gaps come out square
        float inv = 1f / ((set < 2 ? 0.085f : 0.043f) * h), turn = 0.45f + 1.1f * set, ca = Mathf.Cos(turn) * inv, sa = Mathf.Sin(turn) * inv;
        double at = t / life + 0.5 * set; int gen = (int)Math.Floor(at); float u = (float)(at - gen), amount = (set < 2 ? 1.7f : 0.85f) * Mathf.Sin(Mathf.PI * u), age = (float)((u - 0.5) * life / step) * cellsPerMs;
        for (int j = 0; j < 64; j++) for (int i = 0; i < 64; i++) lattice[j * 64 + i] = amount * (2f * WindWorldLayer.Hash(seed + set, i, j, gen) - 1f);
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                int c = j * w + i; Vector2 v = air.wind[c]; float px = i - 0.5f * w - v.x * age, py = j - 0.5f * h - v.y * age, x = px * ca - py * sa + 32f, y = px * sa + py * ca + 32f;
                x = x < 0f ? 0f : x > 62.99f ? 62.99f : x; y = y < 0f ? 0f : y > 62.99f ? 62.99f : y;
                int a = (int)x, b = (int)y, o = b * 64 + a; x -= a; y -= b; x = x * x * (3f - 2f * x); y = y * y * (3f - 2f * y);
                float s = lattice[o] + (lattice[o + 1] - lattice[o]) * x, n = lattice[o + 64] + (lattice[o + 65] - lattice[o + 64]) * x;
                bands[c] += s + (n - s) * y;
            }
    }

    // Showers and storm cells: one after the other in every tile of the map, each at its own place, time and size, drifting with the wind. Whether one comes
    // to anything is up to the air it meets (Weather): the least ready of them need the most unstable air. shower = 1 - what it needs, 0 where there is none.
    void Showers(double t)
    {
        Array.Clear(shower, 0, shower.Length);
        double cross = step * StepsPerCross; float tile = 0.085f * h; int nx = (int)(w / tile) + 1, ny = (int)(h / tile) + 1;
        for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
                for (int k = 0; k < 2; k++)
                {
                    int id = (j * 97 + i) * 2 + k; int seed = p.seed + 501;
                    double life = cross * (0.32 + 0.22 * WindWorldLayer.Hash(seed, id, 0, 1)), at = t / life + WindWorldLayer.Hash(seed, id, 0, 2); int gen = (int)Math.Floor(at); float u = (float)(at - gen);
                    float x = (i + WindWorldLayer.Hash(seed, id, gen, 3)) * tile, y = (j + WindWorldLayer.Hash(seed, id, gen, 4)) * tile, needs = WindWorldLayer.Hash(seed, id, gen, 5), size = WindWorldLayer.Hash(seed, id, gen, 6);
                    int c = Mathf.Clamp((int)y, 0, h - 1) * w + Mathf.Clamp((int)x, 0, w - 1);
                    Vector2 move = air.wind[c] * (cellsPerMs * (float)((u - 0.5) * life / step));
                    x += move.x; y += move.y;
                    float r = h * (0.024f + 0.034f * size * size), grown = Mathf.Sin(Mathf.PI * u); grown = Mathf.Min(1f, 1.5f * grown);
                    float ready = (1f - needs) * grown;
                    int i0 = Math.Max(0, (int)(x - r)), i1 = Math.Min(w - 1, (int)(x + r) + 1), j0 = Math.Max(0, (int)(y - r)), j1 = Math.Min(h - 1, (int)(y + r) + 1);
                    for (int b = j0; b <= j1; b++)
                        for (int a = i0; a <= i1; a++)
                        {
                            float q = ((a - x) * (a - x) + (b - y) * (b - y)) / (r * r);
                            if (q >= 1f) continue;
                            float v = ready * (1f - q * q); int o = b * w + a;
                            if (v > shower[o]) shower[o] = v;
                        }
                }
    }

    static float Smooth(float a, float b, float x) { x = (x - a) / (b - a); x = x < 0f ? 0f : x > 1f ? 1f : x; return x * x * (3f - 2f * x); }

    // Rows j0..j1: clouds, rain, thunder, fog and the ground, from the air as it is.
    void Weather(WeatherMap o, int j0, int j1)
    {
        float clock = dayShare * 2f * Mathf.PI, warmest = Mathf.Cos(clock - 15f / 12f * Mathf.PI), noon = Mathf.Cos(clock - 15f / 12f * Mathf.PI), late = Mathf.Cos(clock - 17f / 12f * Mathf.PI), dawn = 0.5f + 0.5f * Mathf.Cos(clock - 5f / 12f * Mathf.PI);
        float tilt = 0.409f * season, grows = 1f - Mathf.Exp(-hours / 0.7f), fades = 1f - Mathf.Exp(-hours / 1.2f), shadeIn = 1f - Mathf.Exp(-hours / 2f), tire = 1f - Mathf.Exp(-hours / kSpentHours), radius = cellsPerMs * 10f * StepsPerCross;      // cells
        float raise = 1f - Mathf.Exp(-hours / kDustRises), settled = Mathf.Exp(-hours / kDustSettles), caught = Mathf.Exp(-hours / kDustCaught), washed = Mathf.Exp(-hours / kDustWashed);
        float drying = hours / 7f, settle = Mathf.Exp(-hours / 24f * 0.12f);
        Vector2[] usualA = m.SeasonWind(seasonA), usualB = m.SeasonWind(seasonB), wind = air.wind;
        for (int j = j0; j < j1; j++)
        {
            float lat = ((j + 0.5f) / h * 2f - 1f) * 0.5f * Mathf.PI, high = Mathf.Sin(lat) * Mathf.Sin(tilt) + Mathf.Cos(lat) * Mathf.Cos(tilt) * noon;     // the ground lags the sun by three hours
            float tall = high + Mathf.Cos(lat) * Mathf.Cos(tilt) * (late - noon);     // towers need two hours more to grow
            tall = tall > 0f ? tall : 0f; tall *= 0.45f + 0.55f * tall;
            float sun = high > 0f ? high : 0f, summer = 0.5f + 0.5f * season * Mathf.Clamp(lat * 5f, -1f, 1f);     // of this hemisphere
            int js = Math.Max(j - 1, 0) * w, jn = Math.Min(j + 1, h - 1) * w, row = j * w;
            for (int i = 0; i < w; i++)
            {
                int c = row + i, iw = i > 0 ? i - 1 : 0, ie = i < w - 1 ? i + 1 : w - 1; ref readonly WeatherClimate.Cell k = ref clim.cells[c];
                Vector2 v = wind[c]; float speed = Mathf.Sqrt(v.x * v.x + v.y * v.y), low = air.storm[c], up = air.high[c], q = moist[c], t = warm[c];

                // --- fronts: where the temperature changes fast from place to place and the wind squeezes that together
                float tx = 0.5f * (warm[row + ie] - warm[row + iw]), ty = 0.5f * (warm[jn + i] - warm[js + i]), g2 = tx * tx + ty * ty, front = 0f;
                float steep = Mathf.Sqrt(g2) * radius;      // deg C over a storm's radius
                if (steep > 6f)
                {
                    Vector2 vx = wind[row + ie] - wind[row + iw], vy = wind[jn + i] - wind[js + i];
                    float squeeze = -0.5f * (tx * tx * vx.x + tx * ty * (vx.y + vy.x) + ty * ty * vy.y) / g2 * radius / 10f;
                    front = Smooth(6f, 18f, steep) * Smooth(-0.5f, 0.9f, squeeze);
                }
                float brings = -(v.x * tx + v.y * ty) * radius / 10f;      // deg C a crossing: > 0 warmer air is coming
                float coldFront = brings < 0f ? front * Smooth(0f, 4f, -brings) : 0f;

                // --- the air's unrest, in spreads
                float dx = v.x - (usualA[c].x + (usualB[c].x - usualA[c].x) * seasonF), dy = v.y - (usualA[c].y + (usualB[c].y - usualA[c].y) * seasonF);
                float lift = (dx * k.upX + dy * k.upY) * (radius / 10f / 400f);      // 400 m up over a storm's radius in 10 m/s: 1
                lift = lift / (1f + (lift < 0f ? -lift : lift));
                float wetter = q / kMoistOne; wetter = 2.2f * wetter / (2.2f + (wetter < 0f ? -wetter : wetter));
                float air1 = (wetter + kBands * bands[c] + kLow * low - kHigh * up + kFront * front + kLift * lift - kSpent * spent[c] - kMean) / kSpread;

                // --- long rain and cover, against this place's odds
                float zc = k.cloudW + (k.cloudS - k.cloudW) * summer, zr = k.rainW + (k.rainS - k.rainW) * summer, zs = k.showerW + (k.showerS - k.showerW) * summer;
                float over = air1 - zr, rain = Smooth(-0.05f, 0.22f, over) * (0.30f + 0.70f * Smooth(0f, 1.7f, over));
                float cover = air1 < zc ? 0.45f + (air1 - zc) * 0.50f : 0.45f + 0.33f * (air1 - zc) / (zr - zc);

                // --- temperature: the season's, the air's, the hour's; clouds and rain take the day's warmth, clouds keep the night's
                float mean = k.warm + k.season * season + t, hour = k.day * warmest, temp = mean + hour * (1f - 0.65f * shade[c]) - 3.0f * rainNow[c] * k.land;
                float moisture = k.moist + q; moisture = moisture < 0.03f ? 0.03f : moisture > 1f ? 1f : moisture;

                // --- showers: sun on the ground, moist air, cold air coming in above
                float heat = sun * k.inland * (1f - 0.7f * shade[c]), sea = 1f - k.near;
                float dampness = Smooth(0.25f, 0.65f, moisture);
                // storms: the sun on the land, felt some 20 km out to sea; over a warm sea a little before dawn; and only on days when the air is restless
                float storms = tall * k.near * (1f - 0.5f * shade[c]) + 0.15f * dawn * sea * Smooth(19f, 26f, mean);
                float unstable = Smooth(4f, 30f, mean + 5f * storms) * (0.25f + 0.75f * dampness) * (0.15f + 0.85f * storms + 0.25f * (air1 < -1.5f ? -1.5f : air1 > 1.5f ? 1.5f : air1)) + 0.30f * coldFront * dampness + 0.15f * low;
                unstable = unstable > 1f ? 1f : unstable < 0f ? 0f : unstable;
                float ready = 0.75f * air1 + 1.8f * (storms - 0.27f * k.near) + 0.9f * coldFront + 0.3f * lift - zs, shower1 = 0f, thunder = 0f;
                if (shower[c] > 0f && ready > -0.4f) shower1 = Smooth(0f, 0.35f, Smooth(-0.4f, 1.3f, ready) + shower[c] - 1f);
                float had = tower[c]; tower[c] = shower1 = had + (shower1 - had) * (shower1 > had ? grows : fades);      // a tower takes its time to rise and to rain out
                if (shower1 > 0.01f) { thunder = shower1 * Smooth(0.40f, 0.66f, unstable); shower1 *= 0.45f + 0.55f * (unstable + (1f - unstable) * 0.4f * dampness * k.near); } else shower1 = 0f;
                float fair = 0.22f * heat * dampness * (1f - Smooth(0.35f, 0.7f, cover)); cover += fair;     // puffs over warm ground
                if (shower1 > 0f) { float needs = 0.50f + 0.42f * shower1; if (cover < needs) cover += (needs - cover) * Smooth(0f, 0.25f, shower1); }
                float dries = rain + 0.35f * shower1; rain = 1f - (1f - rain) * (1f - shower1); dries = dries > rain ? rain : dries;
                cover = cover < 0f ? 0f : cover > 1f ? 1f : cover;

                // --- humidity: what the air holds against what it can hold now
                float full = 0.28f + 0.66f * moisture; full += (0.96f - full) * 0.8f * (rain < 0.4f ? rain * 2.5f : 1f);
                float humid = full * Vapour(mean) / Vapour(temp); if (humid > 1f) humid = 1f;

                // --- fog: a calm, clear, damp night; or mild air over a cold sea
                float fog = 0f, calm = 1f - Smooth(5f, 12f, speed);
                if (rain < 0.15f)
                {
                    float night = 1f - Smooth(0.02f, 0.30f, sun), damp = humid + 0.045f * k.fog + 0.03f * wet[c];
                    fog = k.land * night * calm * (1f - Smooth(0.45f, 0.75f, cover)) * Smooth(0.85f, 0.96f, damp);
                    float offSea = (1f - 0.75f * k.land) * Smooth(2.5f, 6f, t) * Smooth(0.72f, 0.86f, moisture) * (1f - Smooth(9f, 16f, speed)) * 0.9f;
                    if (offSea > fog) fog = offSea;
                    fog *= 1f - Smooth(0.05f, 0.15f, rain);
                }

                // --- the ground
                float ground = temp - WeatherRules.Lapse * 0.001f * k.height, share = 1f - Smooth(-1f, 2f, ground), mm = rain > 0.01f ? WeatherRules.Millimetres(rain) * hours : 0f;
                float falls = rain * (share + (1f - share) * 1f);
                float melt = ground > 0f ? (0.10f * ground + 0.25f * mm * (1f - share)) * hours : 0f;
                float lies = k.land > 0.5f ? snow[c] * settle + mm * share - melt : 0f; lies = lies < 0f ? 0f : lies > 250f ? 250f : lies;
                float soaked = wet[c], end = falls * (1f - share) > 0.02f || melt > 0.01f && snow[c] > 0.5f ? Mathf.Min(1f, 0.35f + 1.3f * rain * (1f - share) + 0.3f) : 0f;
                soaked = soaked < end ? soaked + (end - soaked) * Mathf.Min(1f, 2f * hours) : Mathf.Max(end, soaked - drying * (0.35f + 0.65f * Smooth(0f, 22f, ground)) * (0.6f + 0.8f * sun));

                // --- dust: from dry, bare ground, in a strong wind (more by day, when the air is mixed down to it) or where the cold air of a thunderstorm runs out
                if (thunder > gust[c]) gust[c] = thunder;
                float gusts = gust[c], dusts = dust[c], settles = settled + (caught - settled) * k.grown;
                if (k.dusty > 0.01f && soaked < 0.5f && lies < 1f && rain < 0.12f)
                {
                    float from = p.dustWind + 3f * (1f - Smooth(0f, 0.35f, sun)), wide = 0.75f * Smooth(from, from + 7f, speed) * k.dusty, wall = p.haboobs * Smooth(0.03f, 0.30f, gusts) * Mathf.Sqrt(k.dusty);
                    float to = (wide > wall ? wide : wall) * Smooth(-3f, 4f, ground) * (1f - Smooth(0.2f, 0.5f, soaked)) * (1f - lies) * (1f - Smooth(0.03f, 0.12f, rain)); to = to > 1f ? 1f : to;
                    if (to > dusts) dusts += (to - dusts) * raise; else dusts = to + (dusts - to) * settles;
                }
                else dusts *= settles;
                if (rain > 0.03f) dusts += dusts * (washed - 1f) * Smooth(0.03f, 0.25f, rain);
                dust[c] = dusts;
                if (dusts > WeatherSand.Haze && k.land > 0.5f || sand[c] > 0f) WeatherSand.Step(ref sand[c], ref sandTop[c], dusts, speed, rain * (1f - share), lies, lies - snow[c], hours);

                snow[c] = lies; wet[c] = soaked; rainNow[c] += (dries - rainNow[c]) * grows; spent[c] += (rain - spent[c]) * tire; shade[c] += (cover - shade[c]) * shadeIn;
                o.temperature[c] = temp; o.humidity[c] = humid; o.moisture[c] = moisture; o.cover[c] = cover; o.rain[c] = rain; o.thunder[c] = thunder; o.fog[c] = fog;
                o.snow[c] = lies; o.wet[c] = soaked; o.front[c] = brings < 0f ? -front : front; o.instability[c] = unstable; o.dust[c] = dusts; o.gust[c] = gusts; o.sand[c] = sand[c]; o.sandTop[c] = sandTop[c];
                unrest?.Invoke(c, air1);
            }
        }
    }
    public Action<int, float> unrest;    // the harness measures the spread of the unrest with this
}

// The weather for one wind worker: the map before and after the moment asked for, one in the making, and a second run a day ahead for the forecast.
// Work is spread: a piece of a step an update, so a slow clock costs little and a fast one takes what it needs.
public sealed class WeatherRun
{
    readonly WeatherSim now, ahead;
    WeatherMap a, b, c; bool cReady;
    readonly WeatherMap scratch;
    public readonly WeatherForecast forecast;
    readonly double step, cross, horizon; double nextSlot, last; bool any;

    public WeatherRun(WindModel m)
    {
        now = new WeatherSim(m); ahead = new WeatherSim(m); int w = m.world.w, h = m.world.h;
        a = new WeatherMap(w, h); b = new WeatherMap(w, h); c = new WeatherMap(w, h); scratch = new WeatherMap(w, h);
        forecast = new WeatherForecast(m); step = now.step; cross = m.p.stormCrossMinutes * 60.0; horizon = forecast.SlotSeconds * (WeatherForecast.Slots - 2);
    }

    // The weather at time t into 'into'. A jump of the clock (back, or more than two crossings) starts afresh.
    // extra: more pieces of work for the forecast than the clock alone would get (a window that stands still).
    public void Advance(double t, WeatherMap into, int extra = 0)
    {
        if (!any || t < a.time || t > b.time + 2.0 * cross)
        {
            now.Start(t, a); while (!now.Work(b)) { }
            cReady = false; any = true;
            ahead.CopyFrom(now); forecast.Clear(); nextSlot = Math.Ceiling(b.time / forecast.SlotSeconds) * forecast.SlotSeconds;
        }
        bool worked = false;
        while (t > b.time)
        {
            while (!cReady) { cReady = now.Work(c); worked = true; }
            (a, b, c) = (b, c, a); cReady = false;
        }
        // two pieces (some 2 ms each on Unity's Mono) an update, more when the clock runs fast: first what is needed next, then the hours ahead
        int pieces = Mathf.Clamp((int)(2.2 * WeatherSim.Pieces * (t - last) / step) + 1, 2, 12) - (worked ? 8 : 0) + extra; last = t;
        for (; pieces > 0; pieces--)
        {
            if (!cReady) { cReady = now.Work(c); continue; }
            if (ahead.Time >= t + horizon) break;
            if (!ahead.Work(scratch) || ahead.Time <= nextSlot - 0.5 * step) continue;
            scratch.time = nextSlot; forecast.Put(scratch); nextSlot += forecast.SlotSeconds;
        }
        into.Between(a, b, Mathf.Clamp01((float)((t - a.time) / (b.time - a.time))));
        into.time = t;
    }
}
