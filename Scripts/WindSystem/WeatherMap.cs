using System;
using UnityEngine;

// The six kinds of weather a place can have, in one word (WeatherPoint.kind).
public enum WeatherKind { Clear, Cloudy, Rain, Storm, Snow, Fog }

// The weather at one place and moment: what WindSystem.WeatherAt and Forecast answer.
public struct WeatherPoint
{
    public double time;             // s of the world's clock
    public WeatherKind kind;
    public float temperature;       // deg C at the ground
    public float seaLevelTemperature;
    public float humidity;          // 0..1, against what air of this temperature can hold
    public float dewPoint;          // deg C
    public float cover;             // 0 clear .. 1 overcast
    public float rain, snow;        // falling now, 0..1 each (sleet: both)
    public float millimetres;       // the same as water, mm an hour
    public float thunder;           // 0..1
    public float fog, fogHeight;    // 0..1, m above the ground
    public float snowDepth;         // cm on the ground
    public float wetness;           // 0..1 of the ground
    public float instability;       // 0..1
    public float dust;              // 0..1 in the air: 0.1 haze, 1 one sees 20 m
    public float gust;              // 0..1: the cold air out from under a thunderstorm; with dust, a haboob
    public float front;             // -1 cold front .. 1 warm front
    public Vector3Int cloud;        // kinds (SkyClouds, 1..10) of the low, middle and high clouds; 0: none
    public Vector3 cloudBase;       // km above the sea, the same three
}

// The weather of the whole world at one moment, on the world wind's grid (row 0 = south). Plain arrays, so the wind's thread can write and anyone can read.
public sealed class WeatherMap
{
    public readonly int w, h;
    public double time;
    public readonly float[]
        temperature,    // deg C at sea level
        humidity,       // 0..1 relative
        moisture,       // 0..1, World Domain's vapour as it is now
        cover,          // 0 clear .. 1 overcast
        rain,           // 0..1, whatever falls; snow or rain by the temperature
        thunder,        // 0..1
        fog,            // 0..1
        snow,           // cm lying on the ground, at the cell's mean height
        wet,            // 0..1 of the ground
        front,          // -1 cold .. 1 warm
        instability,    // 0..1
        dust,           // 0..1 blown up from dry ground
        gust,           // 0..1, the cold air that runs out from under a thunderstorm
        sand,           // cm the dust has brought to the ground (WeatherSand)
        sandTop;        // 0..1, how much of the top is that and not snow
    readonly float[][] all;

    public WeatherMap(int w, int h)
    {
        this.w = w; this.h = h; int n = w * h;
        all = new[] { temperature = new float[n], humidity = new float[n], moisture = new float[n], cover = new float[n], rain = new float[n], thunder = new float[n],
            fog = new float[n], snow = new float[n], wet = new float[n], front = new float[n], instability = new float[n], dust = new float[n], gust = new float[n], sand = new float[n], sandTop = new float[n] };
    }

    public void CopyFrom(WeatherMap o)
    {
        time = o.time;
        for (int k = 0; k < all.Length; k++) Array.Copy(o.all[k], all[k], all[k].Length);
    }

    // The moment between two maps.
    public void Between(WeatherMap a, WeatherMap b, float t)
    {
        for (int k = 0; k < all.Length; k++)
        {
            float[] x = a.all[k], y = b.all[k], o = all[k];
            for (int i = 0; i < o.Length; i++) o[i] = x[i] + (y[i] - x[i]) * t;
        }
        time = a.time + (b.time - a.time) * t;
    }

    // A coarser copy: means, but rain and thunder lean to the strongest, so a small storm is not averaged away.
    public void Shrink(WeatherMap o)
    {
        int s = o.w / w; time = o.time;
        for (int k = 0; k < all.Length; k++)
        {
            float lean = all[k] == rain || all[k] == thunder || all[k] == dust || all[k] == gust ? 0.5f : 0f;
            for (int j = 0; j < h; j++)
                for (int i = 0; i < w; i++)
                {
                    float sum = 0f, most = float.MinValue; int n = 0;
                    for (int b = j * s; b < Math.Min(o.h, (j + 1) * s); b++)
                        for (int a = i * s; a < (i + 1) * s; a++) { float v = o.all[k][b * o.w + a]; sum += v; most = Mathf.Max(most, v); n++; }
                    all[k][j * w + i] = n == 0 ? 0f : Mathf.Lerp(sum / n, most, lean);
                }
        }
    }

    // Where a place (0..1 of the map) lies on the grid; Read takes any of the arrays there.
    public struct Spot { public int i; public float a, b, c, d; }
    public Spot At(Vector2 uv)
    {
        float x = Mathf.Clamp(uv.x * w - 0.5f, 0f, w - 1.001f), y = Mathf.Clamp(uv.y * h - 0.5f, 0f, h - 1.001f);
        int i = (int)x, j = (int)y; x -= i; y -= j;
        return new Spot { i = j * w + i, a = (1f - x) * (1f - y), b = x * (1f - y), c = (1f - x) * y, d = x * y };
    }
    public float Read(float[] f, in Spot s) => f[s.i] * s.a + f[s.i + 1] * s.b + f[s.i + w] * s.c + f[s.i + w + 1] * s.d;
}

// What follows from the numbers, for the maps, the game and the sky alike.
public static class WeatherRules
{
    public static float Smooth(float a, float b, float x) { x = (x - a) / (b - a); x = x < 0f ? 0f : x > 1f ? 1f : x; return x * x * (3f - 2f * x); }

    // Magnus: the most water air of t deg C can hold, hPa; and the temperature at which e hPa is the most.
    public static float Vapour(float t) => 6.112f * Mathf.Exp(17.62f * t / (243.12f + t));
    public static float DewPoint(float t, float humidity)
    {
        float g = Mathf.Log(Mathf.Clamp(humidity, 0.01f, 1f)) + 17.62f * t / (243.12f + t);
        return 243.12f * g / (17.62f - g);
    }
    public const float BasePerDegree = 125f;    // m of cloud base per degree between temperature and dew point
    public const float Lapse = 6.5f;            // deg C colder per km up

    // 1 = all snow, 0 = all rain, sleet between. temperature: where it lands.
    public static float SnowShare(float temperature) => 1f - Smooth(-1f, 2f, temperature);
    // mm of water an hour at a strength of 0..1: 0.4 is steady rain (1.8), 1 a downpour (9).
    public static float Millimetres(float rain) => 9f * rain * Mathf.Sqrt(rain > 0f ? rain : 0f) * (0.6f + 0.4f * rain);
    public static float FogHeight(float fog) => 30f + 150f * fog;

    // The kind of cloud of layer 0 low, 1 high, 2 between (storm: the strongest thunder in sight).
    public static int Cloud(int layer, float rain, float cover, float storm, float speed, float temperature)
    {
        if (layer == 0) return rain > 0.35f ? 10 : cover > 0.62f ? 2 : cover > 0.50f && speed < 6f && temperature < 12f ? 3 : 1;
        if (layer == 1) return rain > 0.20f || storm > 0.30f ? 9 : cover > 0.45f && cover < 0.60f ? 8 : 5;
        return storm > 0.12f ? 6 : cover > 0.55f ? 7 : 4;
    }

    public static WeatherKind Kind(float cover, float falls, float snowShare, float thunder, float fog) =>
        thunder > 0.25f ? WeatherKind.Storm : falls > 0.08f ? snowShare > 0.5f ? WeatherKind.Snow : WeatherKind.Rain
        : fog > 0.3f ? WeatherKind.Fog : cover > 0.45f ? WeatherKind.Cloudy : WeatherKind.Clear;

    // Everything about a place. height: of the ground, m above the sea; latitude -1..1; speed: of the wind aloft, m/s.
    public static WeatherPoint Point(WeatherMap m, Vector2 uv, float height, float latitude, float speed)
    {
        var s = m.At(uv);
        var p = new WeatherPoint
        {
            time = m.time, seaLevelTemperature = m.Read(m.temperature, s), humidity = m.Read(m.humidity, s), cover = m.Read(m.cover, s), thunder = m.Read(m.thunder, s),
            fog = m.Read(m.fog, s), snowDepth = m.Read(m.snow, s), wetness = m.Read(m.wet, s), instability = m.Read(m.instability, s), front = m.Read(m.front, s), dust = m.Read(m.dust, s), gust = m.Read(m.gust, s),
        };
        float falls = m.Read(m.rain, s);
        p.temperature = p.seaLevelTemperature - Lapse * 0.001f * Mathf.Max(0f, height);
        float share = SnowShare(p.temperature);
        p.snow = falls * share; p.rain = falls - p.snow; p.millimetres = Millimetres(falls);
        p.dewPoint = DewPoint(p.temperature, p.humidity);
        p.fogHeight = FogHeight(p.fog);
        p.kind = Kind(p.cover, falls, share, p.thunder, p.fog);
        if (p.cover > 0.05f)
        {
            p.cloud = new Vector3Int(Cloud(0, falls, p.cover, p.thunder, speed, p.temperature), Cloud(2, falls, p.cover, p.thunder, speed, p.temperature), Cloud(1, falls, p.cover, p.thunder, speed, p.temperature));
            float sea = 0.001f * Mathf.Max(0f, height), low = sea + 0.001f * Mathf.Clamp(BasePerDegree * (p.temperature - p.dewPoint), 150f, 3000f), up = Mathf.Lerp(1.15f, 0.65f, Mathf.Abs(latitude));
            p.cloudBase = new Vector3(low, p.cloud.y == 6 ? low : Mathf.Max(low + 0.8f, (p.cloud.y == 7 ? 3.1f : 3.8f) * up), 8f * up);
        }
        return p;
    }
}

// The hours ahead, coarse in space (a sixteenth of the grid's cells) and time. The wind's thread fills it slot by slot, any thread reads.
public sealed class WeatherForecast
{
    public const float SlotHours = 2f;
    public const int Slots = 14;
    public readonly WindModel model;
    readonly WeatherMap[] slots = new WeatherMap[Slots];
    readonly double[] of = new double[Slots];
    readonly object gate = new object();

    public WeatherForecast(WindModel m)
    {
        model = m;
        for (int i = 0; i < Slots; i++) { slots[i] = new WeatherMap(m.world.w / 4, m.world.h / 4); of[i] = double.NaN; }
    }

    public double SlotSeconds => model.p.DaySeconds / 24.0 * SlotHours;
    static int Slot(long k) => (int)((k % Slots + Slots) % Slots);
    public void Clear() { lock (gate) for (int i = 0; i < Slots; i++) of[i] = double.NaN; }
    public void Put(WeatherMap m)
    {
        long k = (long)Math.Round(m.time / SlotSeconds);
        lock (gate) { slots[Slot(k)].Shrink(m); of[Slot(k)] = k; }
    }

    // The weather at a place (map metres) every two hours after 'from', nearest first; how many are known already. Within the wind's step of the hour.
    public int Read(double mx, double mz, double from, WeatherPoint[] into)
    {
        long k = (long)Math.Floor(from / SlotSeconds) + 1; int n = 0;
        Vector2 uv = model.frame.UV(mx, mz); float height = Mathf.Max(0f, model.MapElevation(mx, mz)), lat = model.frame.Latitude(mz);
        lock (gate)
            while (n < into.Length && of[Slot(k)] == k) { into[n++] = WeatherRules.Point(slots[Slot(k)], uv, height, lat, 6f); k++; }
        return n;
    }
}
