using System;
using UnityEngine;

// One moment of the world wind on the 256 x 144 grid (row 0 = south).
public sealed class WindWorldState
{
    public readonly int w, h;
    public readonly Vector2[] wind;      // m/s, x east, y north: high above the ground
    public readonly float[] pressure;    // World Domain units (about 0..1)
    public readonly float[] storm;       // 0..1
    public readonly float[] high;        // 0..1, how deep in a moving high
    public WeatherMap weather;           // WeatherRun (null: only the wind was asked for)
    public float[] moisture => weather?.moisture;   // 0..1 (null: the settled climate)
    public double time;
    public readonly WindEddyField region = new WindEddyField(), local = new WindEddyField();   // the live levels (WindLevels)

    public void CopyFrom(WindWorldState o)
    {
        Array.Copy(o.wind, wind, wind.Length); Array.Copy(o.pressure, pressure, pressure.Length); Array.Copy(o.storm, storm, storm.Length); Array.Copy(o.high, high, high.Length);
        if (o.weather == null) weather = null;
        else { weather ??= new WeatherMap(w, h); weather.CopyFrom(o.weather); }
        time = o.time; region.CopyFrom(o.region); local.CopyFrom(o.local);
    }

    public WindWorldState(int w, int h)
    {
        this.w = w; this.h = h;
        wind = new Vector2[w * h]; pressure = new float[w * h]; storm = new float[w * h]; high = new float[w * h];
    }

    public WeatherMap NewWeather() => new WeatherMap(w, h);

    public Vector2 Wind(Vector2 uv)
    {
        float x = Mathf.Clamp(uv.x * w - 0.5f, 0f, w - 1), y = Mathf.Clamp(uv.y * h - 0.5f, 0f, h - 1);
        int x0 = Math.Min((int)x, w - 2), y0 = Math.Min((int)y, h - 2), i = y0 * w + x0;
        float fx = x - x0, fy = y - y0;
        return (wind[i] * (1f - fx) + wind[i + 1] * fx) * (1f - fy) + (wind[i + w] * (1f - fx) + wind[i + w + 1] * fx) * fy;
    }
}

// The giant wind system. pressure = World Domain's climate pressure + the season's land/sea swing + moving highs and lows, then World Domain's
// Buffer C formula (pressure gradient + Coriolis) in m/s, then bent round whole mountain ranges by one map-wide flow solve.
// Everything is a pure function of (map, params, time): no frame-to-frame state, so any moment can be evaluated directly.
//
// The circulation and moisture model of World Domain, which this builds on, was inspired by David A. Roberts:
// https://davidar.io/post/sim-glsl
public sealed class WindWorldLayer
{
    public const int W = 256;

    public struct Storm
    {
        public Vector2 pos;       // map-height units: x 0..aspect, y 0..1
        public float radius;      // map-height units
        public float strength;    // signed pressure at the centre now (low < 0)
        public float grown;       // 0..1 how grown it is
    }

    public readonly int w = W, h;
    readonly WindMapData map;
    readonly WindParams p;
    readonly float[] basePressure, land, response;

    public WindWorldLayer(WindMapData map, WindParams p)
    {
        this.map = map; this.p = p;
        h = Math.Max(8, Mathf.RoundToInt(W / map.Aspect));
        int n = w * h;
        basePressure = new float[n]; land = new float[n]; response = new float[n * 4];
        var ground = new float[n];
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                var uv = new Vector2((i + 0.5f) / w, (j + 0.5f) / h);
                int c = j * w + i;
                basePressure[c] = map.Bilinear(map.pressure, uv);
                float e = map.Bilinear(map.elevation, uv) - map.seaLevel;
                land[c] = Mathf.Clamp01(e / 0.05f + 0.5f);
                ground[c] = Mathf.Max(0f, e) * p.ElevationScale;
            }
        // the same reach as World Domain's pressure smoothing, so the season does not blow a jet along every coast
        for (int k = 0; k < 3; k++) Blur(land, w, h, 7);
        for (int k = 0; k < 2; k++) Blur(ground, w, h, GroundBlurCells);
        for (int k = 0; k < 2; k++) Blur(basePressure, w, h, 2);   // World Domain smooths with 32 taps: fine to look at, grainy once differentiated
        for (int c = 0; c < n; c++) ground[c] = LayerThickness(p.layerDepth.x, ground[c], p.minLayer);
        WindFlowSolver.Solve(ground, w, h, response);
    }

    public const int GroundBlurCells = 2;
    // The width of terrain this layer resolves: what the region layer leaves out (metres).
    public double BroadScale => p.MapHeightM / (double)h * GroundBlurCells * 1.5;

    public static float LayerThickness(float depth, float rise, float min) => Mathf.Clamp(depth - rise, depth * min, depth * 1.6f);

    public void Evaluate(double t, WindWorldState s, WindTerms terms = WindTerms.All) { Pressure(t, s, terms); Systems(t, s, terms, 0, p.stormSlots); Blow(s, terms, 0, h); }

    // The parts of Evaluate in their order, for those who spread the work: the climate's pressure, the highs and lows on it, the wind that makes (by rows).
    public void Pressure(double t, WindWorldState s, WindTerms terms)
    {
        s.time = t;
        float season = (terms & WindTerms.Season) != 0 ? Season(t) * p.seasonStrength : 0f;
        for (int j = 0; j < h; j++)
        {
            float lat = (j + 0.5f) / h * 2f - 1f;
            // summer: the land is warm, its pressure low; the other hemisphere has winter; nothing at the equator
            float swing = -season * Mathf.Clamp(lat * 2.5f, -1f, 1f);
            for (int i = 0; i < w; i++)
            {
                int c = j * w + i;
                s.pressure[c] = basePressure[c] + swing * (land[c] * 2f - 1f);
                s.storm[c] = 0f; s.high[c] = 0f;
            }
        }
    }

    public void Systems(double t, WindWorldState s, WindTerms terms, int from, int to)
    {
        if ((terms & WindTerms.Weather) != 0)
            for (int k = from; k < to; k++)
                Stamp(StormAt(k, t, p, map.Aspect, map), s);
    }

    public void Blow(WindWorldState s, WindTerms terms, int j0, int j1)
    {
        // World Domain's formula in plain floats: this runs for every cell once a second
        float cell = map.worldScale / h;   // noise units, as World Domain's gradients
        bool flow = (terms & WindTerms.TerrainFlow) != 0; float most = p.maxWorldWind, cap = p.layerSpeedUp, unit = p.metresPerSecondPerUnit; float[] press = s.pressure, bend = response, low = s.storm, high = s.high; Vector2[] wind = s.wind; float perX = 0.5f / cell;
        for (int j = j0; j < j1; j++)
        {
            float turn = Mathf.Sin(((j + 0.5f) / h * 2f - 1f) * Mathf.PI * 0.5f) * p.coriolisStrength * unit, push = p.pressureForce * unit;
            int row = j * w, js = Math.Max(0, j - 1), jn = Math.Min(h - 1, j + 1); float perY = 1f / ((jn - js) * cell); js *= w; jn *= w;
            for (int i = 0; i < w; i++)
            {
                int c = row + i, iw = i > 0 ? i - 1 : 0, ie = i < w - 1 ? i + 1 : w - 1;
                float gx = (press[row + ie] - press[row + iw]) * (ie - iw == 2 ? perX : 2f * perX), gy = (press[jn + i] - press[js + i]) * perY;
                float x = -gx * push - gy * turn, y = -gy * push + gx * turn, len = (float)Math.Sqrt(x * x + y * y);
                float k = len / most;
                if (k > 0.03f) { k = Tanh(k) / k; x *= k; y *= k; len *= k; }
                if (flow)
                {
                    int o = c * 4; float fx = x * bend[o] + y * bend[o + 2], fy = x * bend[o + 1] + y * bend[o + 3], to = (float)Math.Sqrt(fx * fx + fy * fy);     // WindComposer.Flow
                    if (len >= 1e-4f && to > len && cap > 1f) { float r = to / len; r = (1f + (cap - 1f) * Tanh((r - 1f) / (cap - 1f))) / r; fx *= r; fy *= r; }
                    x = fx; y = fy;
                }
                wind[c] = new Vector2(x, y);
                if (low[c] > 0f) low[c] = 1f - (float)Math.Exp(-low[c]);
                if (high[c] > 1f) high[c] = 1f;
            }
        }
    }

    // tanh for x >= 0 from a table, right to 2e-6: Mono takes 60 ns for the real one.
    static readonly float[] s_tanh = TanhTable();
    static float[] TanhTable() { var o = new float[2050]; for (int i = 0; i < o.Length; i++) o[i] = (float)Math.Tanh(i / 256.0); return o; }
    static float Tanh(float x) { if (x >= 8f) return 1f; x *= 256f; int i = (int)x; var t = s_tanh; return t[i] + (t[i + 1] - t[i]) * (x - i); }

    // 1 = the north's midsummer, -1 its midwinter.
    public float Season(double t) => (float)Math.Sin(2.0 * Math.PI * (t / (p.DaySeconds * Math.Max(1.0, p.yearDays))));

    // The shape of a system by (distance / radius) squared: its pressure, the unrest in a low, the calm in a high. Compact support, so nothing pops at the
    // edge of the stamp. From a table: 24 systems cover the map several times over.
    const float kReach2 = 6.76f; const int kShape = 1024;
    static readonly float[][] s_shape = Shape();
    static float[][] Shape()
    {
        var o = new[] { new float[kShape + 2], new float[kShape + 2], new float[kShape + 2] };
        for (int i = 0; i < kShape + 2; i++)
        {
            float q = i * kReach2 / kShape, edge = Mathf.Clamp01(1f - q / kReach2);
            o[0][i] = Mathf.Exp(-q) * edge * edge * (3f - 2f * edge); o[1][i] = 1.8f * Mathf.Exp(-0.6f * q) * edge; o[2][i] = Mathf.Exp(-0.7f * q) * edge;
        }
        return o;
    }

    void Stamp(in Storm st, WindWorldState s)
    {
        if (st.grown <= 0f) return;
        float reach = st.radius * 2.6f;
        int j0 = Math.Max(0, (int)((st.pos.y - reach) * h)), j1 = Math.Min(h - 1, (int)((st.pos.y + reach) * h) + 1);
        float scale = kShape / kReach2 / (st.radius * st.radius), strength = st.strength, grown = st.grown; bool low = strength < 0f;
        float[] pressure = s.pressure, storm = low ? s.storm : s.high, press = s_shape[0], shape = s_shape[low ? 1 : 2]; float inv = 1f / h;
        for (int j = j0; j <= j1; j++)
        {
            float dy = (j + 0.5f) / h - st.pos.y; dy *= dy;
            int row = j * w; float px = st.pos.x, half = Mathf.Sqrt(Mathf.Max(0f, reach * reach - dy));
            int i0 = Math.Max(0, (int)((st.pos.x - half) * h)), i1 = Math.Min(w - 1, (int)((st.pos.x + half) * h) + 1);
            for (int i = i0; i <= i1; i++)
            {
                float dx = (i + 0.5f) * inv - px, x = (dx * dx + dy) * scale;
                if (x >= kShape) continue;
                int k = (int)x, c = row + i; float f = x - k, a = press[k], b = shape[k];
                pressure[c] += strength * (a + (press[k + 1] - a) * f);
                storm[c] += grown * (b + (shape[k + 1] - b) * f);
            }
        }
    }

    // The system in one slot at time t. A slot lives stormLifeRadii crossings, then is reborn elsewhere while its strength is zero. With a map its place
    // is one of six drawn by chance, weighted by the climate: lows where World Domain has rain, highs where it is dry.
    public static Storm StormAt(int slot, double t, WindParams p, float aspect, WindMapData map = null)
    {
        float vary = 0.75f + 0.5f * Hash(p.seed, slot, 0, 1);
        double life = p.stormCrossMinutes * 60.0 * p.stormLifeRadii * vary;
        double phase = t / life + Hash(p.seed, slot, 0, 2);
        int gen = (int)Math.Floor(phase);
        float u = (float)(phase - gen);
        float a = Hash(p.seed, slot, gen, 3), b = Hash(p.seed, slot, gen, 4), c = Hash(p.seed, slot, gen, 5);
        float d = Hash(p.seed, slot, gen, 6), e = Hash(p.seed, slot, gen, 7), f = Hash(p.seed, slot, gen, 8);
        bool low = c < 0.6f;
        float radius = p.stormRadius * (0.7f + 0.6f * d) * (low ? 1f : 1.35f);
        float lat = 0.2f + 0.65f * a;                                   // storms avoid the equator (no Coriolis there)
        float y0 = b < 0.5f ? 0.5f + 0.5f * lat : 0.5f - 0.5f * lat;
        float x0 = -0.05f + (aspect + 0.1f) * e;                        // where it is at half life
        float deep = 1f;
        if (map != null)
        {
            const int tries = 6; Span<float> weight = stackalloc float[tries]; float sum = 0f;
            for (int k = 0; k < tries; k++)
            {
                Place(p.seed, slot, gen, k, aspect, out float tx, out float ty, out _);
                float wet = map.Bilinear(map.precipitation, new Vector2(tx / aspect, ty)) - 0.12f;
                sum += weight[k] = low ? 0.02f + Mathf.Max(0f, wet) * Mathf.Max(0f, wet) : 0.02f + Mathf.Max(0f, 0.55f - wet) * Mathf.Max(0f, 0.55f - wet);
            }
            float pick = Hash(p.seed, slot, gen, 9) * sum; int won = 0;
            while (won < tries - 1 && pick > weight[won]) pick -= weight[won++];
            Place(p.seed, slot, gen, won, aspect, out x0, out y0, out lat);
            // winter lows are deeper, and one low in ten is a great storm
            double born = (gen + 0.5 - Hash(p.seed, slot, 0, 2)) * life;
            float winter = -(float)Math.Sin(2.0 * Math.PI * (born / (p.DaySeconds * Math.Max(1.0, p.yearDays)))) * (y0 > 0.5f ? 1f : -1f);
            if (low) { deep = 1f + 0.2f * winter; if (Hash(p.seed, slot, gen, 10) < 0.1f) { deep *= 1.6f; radius *= 1.25f; } }
        }
        float zonal = lat < 0.36f ? -1f : 1f;                           // trade winds carry systems west, the westerlies east
        float travel = (u - 0.5f) * p.stormLifeRadii * vary * p.stormRadius;
        float poleward = (y0 > 0.5f ? 1f : -1f) * 0.25f * (0.4f + f);
        float wobble = Mathf.Sin(u * 9.4f + 6.28f * f) * 0.35f * p.stormRadius;
        float grow = Mathf.Sin(Mathf.PI * u); grow *= grow;
        return new Storm
        {
            pos = new Vector2(x0 + zonal * travel, y0 + poleward * travel + wobble),
            radius = radius,
            grown = grow,
            strength = (low ? -1f : 0.7f) * p.stormDepth * (0.6f + 0.7f * d) * deep * grow,
        };
    }

    static void Place(int seed, int slot, int gen, int k, float aspect, out float x, out float y, out float lat)
    {
        lat = 0.2f + 0.65f * Hash(seed, slot, gen, 20 + 3 * k);
        y = Hash(seed, slot, gen, 21 + 3 * k) < 0.5f ? 0.5f + 0.5f * lat : 0.5f - 0.5f * lat;
        x = -0.05f + (aspect + 0.1f) * Hash(seed, slot, gen, 22 + 3 * k);
    }

    // 0..1 from integers (the same everywhere).
    public static float Hash(int seed, int a, int b, int c)
    {
        unchecked
        {
            uint x = (uint)seed * 0x9E3779B9u ^ (uint)a * 0x85EBCA6Bu ^ (uint)b * 0xC2B2AE35u ^ (uint)c * 0x27D4EB2Fu;
            x ^= x >> 15; x *= 0x2C1B3C6Du; x ^= x >> 12; x *= 0x297A2D39u; x ^= x >> 15;
            return (x >> 8) * (1f / 16777216f);
        }
    }

    // Box blur, edges clamped.
    public static void Blur(float[] a, int w, int h, int r)
    {
        var t = new float[a.Length];
        float inv = 1f / (2 * r + 1);
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                float s = 0f;
                for (int k = -r; k <= r; k++) s += a[j * w + Math.Min(w - 1, Math.Max(0, i + k))];
                t[j * w + i] = s * inv;
            }
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                float s = 0f;
                for (int k = -r; k <= r; k++) s += t[Math.Min(h - 1, Math.Max(0, j + k)) * w + i];
                a[j * w + i] = s * inv;
            }
    }
}
