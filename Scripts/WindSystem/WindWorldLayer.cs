using System;
using UnityEngine;

// One moment of the world wind on the 256 x 144 grid (row 0 = south).
public sealed class WindWorldState
{
    public readonly int w, h;
    public readonly Vector2[] wind;      // m/s, x east, y north: high above the ground
    public readonly float[] pressure;    // World Domain units (about 0..1)
    public readonly float[] storm;       // 0..1
    public float[] moisture;             // 0..1, from WindMoisture (null: the settled climate)
    public double time;
    public readonly WindEddyField region = new WindEddyField(), local = new WindEddyField();   // the live levels (WindLevels)

    public void CopyFrom(WindWorldState o)
    {
        Array.Copy(o.wind, wind, wind.Length); Array.Copy(o.pressure, pressure, pressure.Length); Array.Copy(o.storm, storm, storm.Length);
        if (o.moisture == null) moisture = null;
        else { if (moisture == null) moisture = new float[o.moisture.Length]; Array.Copy(o.moisture, moisture, moisture.Length); }
        time = o.time; region.CopyFrom(o.region); local.CopyFrom(o.local);
    }

    public WindWorldState(int w, int h)
    {
        this.w = w; this.h = h;
        wind = new Vector2[w * h]; pressure = new float[w * h]; storm = new float[w * h];
    }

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

    public void Evaluate(double t, WindWorldState s, WindTerms terms = WindTerms.All)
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
                s.storm[c] = 0f;
            }
        }
        if ((terms & WindTerms.Weather) != 0)
            for (int k = 0; k < p.stormSlots; k++)
                Stamp(StormAt(k, t, p, map.Aspect), s);

        float cell = map.worldScale / h;   // noise units, as World Domain's gradients
        for (int j = 0; j < h; j++)
        {
            float coriolis = Mathf.Sin(((j + 0.5f) / h * 2f - 1f) * Mathf.PI * 0.5f) * p.coriolisStrength;
            int js = Math.Max(0, j - 1), jn = Math.Min(h - 1, j + 1);
            for (int i = 0; i < w; i++)
            {
                int iw = Math.Max(0, i - 1), ie = Math.Min(w - 1, i + 1);
                float gx = (s.pressure[j * w + ie] - s.pressure[j * w + iw]) / ((ie - iw) * cell);
                float gy = (s.pressure[jn * w + i] - s.pressure[js * w + i]) / ((jn - js) * cell);
                var v = new Vector2(-gx * p.pressureForce - gy * coriolis, -gy * p.pressureForce + gx * coriolis) * p.metresPerSecondPerUnit;
                float len = v.magnitude;
                if (len > 1e-4f) v *= p.maxWorldWind * (float)Math.Tanh(len / p.maxWorldWind) / len;
                int c = j * w + i;
                if ((terms & WindTerms.TerrainFlow) != 0) v = WindComposer.Flow(v, response[c * 4], response[c * 4 + 1], response[c * 4 + 2], response[c * 4 + 3], p.layerSpeedUp);
                s.wind[c] = v;
                s.storm[c] = 1f - Mathf.Exp(-s.storm[c]);
            }
        }
    }

    // 1 = the north's midsummer, -1 its midwinter.
    public float Season(double t) => (float)Math.Sin(2.0 * Math.PI * (t / (p.DaySeconds * Math.Max(1.0, p.yearDays))));

    void Stamp(in Storm st, WindWorldState s)
    {
        if (st.grown <= 0f) return;
        float reach = st.radius * 2.6f;
        int j0 = Math.Max(0, (int)((st.pos.y - reach) * h)), j1 = Math.Min(h - 1, (int)((st.pos.y + reach) * h) + 1);
        int i0 = Math.Max(0, (int)((st.pos.x - reach) * h)), i1 = Math.Min(w - 1, (int)((st.pos.x + reach) * h) + 1);
        float inv = 1f / (st.radius * st.radius);
        for (int j = j0; j <= j1; j++)
            for (int i = i0; i <= i1; i++)
            {
                float dx = (i + 0.5f) / h - st.pos.x, dy = (j + 0.5f) / h - st.pos.y;
                float q = (dx * dx + dy * dy) * inv;
                // gaussian with compact support, so nothing pops at the edge of the stamp
                float edge = Mathf.Clamp01(1f - q / 6.76f);
                float g = Mathf.Exp(-q) * edge * edge * (3f - 2f * edge);
                int c = j * w + i;
                s.pressure[c] += st.strength * g;
                if (st.strength < 0f) s.storm[c] += 1.8f * st.grown * Mathf.Exp(-0.6f * q) * edge;
            }
    }

    // The system in one slot at time t. A slot lives stormLifeRadii crossings, then is reborn elsewhere while its strength is zero.
    public static Storm StormAt(int slot, double t, WindParams p, float aspect)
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
            strength = (low ? -1f : 0.7f) * p.stormDepth * (0.6f + 0.7f * d) * grow,
        };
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
