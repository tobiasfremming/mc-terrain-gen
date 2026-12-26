using System;
using UnityEngine;

// What the world map says about the weather of every cell of the world wind's grid, worked out once: its usual temperature and moisture, how they change
// from place to place (the wind carries that), and the odds of clear sky, long rain and showers, summer and winter. WEATHER.md has the numbers.
public sealed class WeatherClimate
{
    public struct Cell
    {
        public float warm, land, inland, near, height;    // deg C yearly mean at sea level; 0..1; the same some km wide; some 20 km wide; m, smoothed
        public float moist;                     // 0..1, World Domain's vapour
        public float rainfall;                  // 0..1, World Domain's precipitation
        public float season, day;               // deg C, half the swing over the year (north: warmest in its summer) and over the day
        public float warmX, warmY, moistX, moistY, upX, upY;    // change per cell, east and north: deg C, moisture, m
        public float dusty;                     // 0..1: dry, bare ground the wind can take dust from
        public float grown;                     // 0..1: land with so much rain for its warmth that grass or a wood holds the soil
        public float fog;                       // -1 hilltop .. 1 valley floor or shore
        // how far above the usual (in spreads) the air's unrest must be: summer and winter
        public float cloudS, cloudW, rainS, rainW, showerS, showerW;
        public float rainOddsS, rainOddsW, showerOddsS, showerOddsW, clearS, clearW;     // share of all hours
    }

    public readonly int w, h;
    public readonly Cell[] cells;
    readonly float[] smooth;

    // Yearly mean at sea level, deg C, from World Domain's 0..1 temperature: 28 at the equator, -22 at the poles.
    public static float MeanTemperature(float latitude, float anomaly)
    {
        float t = Mathf.Lerp(1f, 0.2f, Mathf.Pow(Mathf.Clamp01(Mathf.Abs(latitude)), 1.2f)) + anomaly;
        float cold = Mathf.Clamp(1f - (t - 0.2f) / 0.8f, 0f, 1.3f);
        return 28f - 50f * cold * Mathf.Sqrt(cold);
    }
    // World Domain's temperature without its latitude and mountains: a place's own warmth. rise: height above the sea in World Domain units.
    public static float Anomaly(float temperature, float latitude, float rise)
    {
        float k = Mathf.Clamp01(rise / 0.25f);
        return Mathf.Clamp(temperature - Mathf.Lerp(1f, 0.2f, Mathf.Pow(Mathf.Abs(latitude), 1.2f)) + 0.85f * k * k * k, -0.15f, 0.15f);
    }

    // 0 desert .. 1 grown over: the rain of a year against what the warmth could dry out (Holdridge's 59 mm per degree above freezing), as SiteRules has it for the plants and
    // the ground. A cool land with little rain carries a wood, a hot one with the same rain is bare. rain 0..1; mean, swing: deg C at the ground.
    public static float Grown(float rain, float mean, float swing)
    {
        swing = Mathf.Abs(swing); float warm = 0.25f * (Mathf.Clamp(mean - 0.92f * swing, 0f, 32f) + Mathf.Clamp(mean - 0.38f * swing, 0f, 32f) + Mathf.Clamp(mean + 0.38f * swing, 0f, 32f) + Mathf.Clamp(mean + 0.92f * swing, 0f, 32f));
        float moist = 1f - Mathf.Exp(-0.9f * WetShare(rain) * 8760f * 0.7f / Mathf.Max(40f, 58.9f * warm));      // 0.7 mm in an hour of rain
        return WeatherRules.Smooth(0.28f, 0.38f, moist);        // SiteParams.desert is 0.31
    }

    // The share of the hours it rains or snows, from World Domain's precipitation P (0..1).
    public static float WetShare(float p) => Mathf.Clamp(0.60f * Mathf.Pow(Mathf.Max(0f, p - 0.09f), 1.15f), 0.003f, 0.42f);
    public static float ClearShare(float p) => Mathf.Clamp(1.10f - 1.5f * p + 0.14f * (1f - WeatherRules.Smooth(0.16f, 0.30f, p)), 0.15f, 0.985f);

    public WeatherClimate(WindMapData map, WindParams p, int w, int h)
    {
        this.w = w; this.h = h; int n = w * h;
        cells = new Cell[n]; smooth = new float[n];
        float[] warm = new float[n], moist = new float[n], up = new float[n], broad = new float[n], odds = new float[n], wide = new float[n], inner = new float[n], near = new float[n], shore = new float[n];
        float coastScale = map.maxCoastDistance / map.worldScale;      // to shares of the map's height
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                int c = j * w + i; var uv = new Vector2((i + 0.5f) / w, (j + 0.5f) / h); float lat = uv.y * 2f - 1f;
                float e = 0f, rain = 0f, vapour = 0f, temp = 0f;
                for (int k = 0; k < 4; k++)
                {
                    var q = uv + new Vector2(((k & 1) - 0.5f) * 0.5f / w, ((k >> 1) - 0.5f) * 0.5f / h);
                    e += 0.25f * map.Bilinear(map.elevation, q); rain += 0.25f * map.Bilinear(map.precipitation, q); vapour += 0.25f * map.Bilinear(map.vapour, q); temp += 0.25f * map.Bilinear(map.temperature, q);
                }
                float rise = e - map.seaLevel, land = Mathf.Clamp01(rise / 0.01f + 0.5f);
                warm[c] = MeanTemperature(lat, Anomaly(temp, lat, rise) * land);
                moist[c] = vapour; up[c] = broad[c] = Mathf.Max(0f, rise) * p.ElevationScale;
                shore[c] = Mathf.Exp(-map.Bilinear(map.coast, uv) * coastScale / 0.02f);
                cells[c].land = inner[c] = near[c] = land; odds[c] = wide[c] = rain;
            }
        for (int k = 0; k < 2; k++) { WindWorldLayer.Blur(warm, w, h, 3); WindWorldLayer.Blur(moist, w, h, 3); WindWorldLayer.Blur(odds, w, h, 1); }
        for (int k = 0; k < 2; k++) WindWorldLayer.Blur(wide, w, h, 5);     // clouds are wider than the rain under them
        WindWorldLayer.Blur(inner, w, h, 2); for (int k = 0; k < 2; k++) WindWorldLayer.Blur(near, w, h, 4); WindWorldLayer.Blur(up, w, h, 1);
        for (int k = 0; k < 2; k++) WindWorldLayer.Blur(broad, w, h, 3);
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                int c = j * w + i, a = j * w + Math.Max(i - 1, 0), b = j * w + Math.Min(i + 1, w - 1), s = Math.Max(j - 1, 0) * w + i, o = Math.Min(j + 1, h - 1) * w + i;
                float lat = (j + 0.5f) / h * 2f - 1f, away = Mathf.Abs(lat), polar = Mathf.Sin(lat * 0.5f * Mathf.PI);
                ref Cell k = ref cells[c];
                k.warm = warm[c]; k.moist = moist[c]; k.height = up[c]; k.rainfall = odds[c]; k.inland = inner[c]; k.near = WeatherRules.Smooth(0f, 0.7f, near[c]);     // showers born over the land drift out over the water
                k.warmX = 0.5f * (warm[b] - warm[a]); k.warmY = 0.5f * (warm[o] - warm[s]);
                k.moistX = 0.5f * (moist[b] - moist[a]); k.moistY = 0.5f * (moist[o] - moist[s]);
                k.upX = 0.5f * (up[b] - up[a]); k.upY = 0.5f * (up[o] - up[s]);
                k.season = Mathf.Lerp(5f, 14f, k.land) * polar;
                k.grown = k.land * Grown(wide[c], k.warm - WeatherRules.Lapse * 0.001f * k.height, k.season);     // the rain of some km round: woods are no islands of a kilometre
                k.dusty = inner[c] * (1f - WeatherRules.Smooth(0.15f, 0.26f, odds[c])) * (1f - k.grown);
                k.day = Mathf.Lerp(0.6f, 3.5f * (1f + 0.7f * (1f - WeatherRules.Smooth(0.15f, 0.5f, k.rainfall))), k.land) * Mathf.Lerp(1.1f, 0.6f, away);
                k.fog = Mathf.Clamp((broad[c] - up[c]) / 250f, -1f, 1f) * k.land + 0.6f * shore[c] - 0.3f * WeatherRules.Smooth(900f, 2200f, up[c]);

                // --- the odds. In the tropics the rain comes with the sun, on temperate coasts in winter, inland in summer.
                float wet = WetShare(k.rainfall), inland = 1f - shore[c], tropic = 1f - WeatherRules.Smooth(0.22f, 0.42f, away);
                float swing = Mathf.Lerp(Mathf.Lerp(-0.25f, 0.30f, inland), 0.60f, tropic);
                for (int q = 0; q < 2; q++)
                {
                    float side = q == 0 ? 1f : -1f;                     // q 0: this hemisphere's summer
                    float t = k.warm + Mathf.Abs(k.season) * side - WeatherRules.Lapse * 0.001f * k.height;
                    float hours = Mathf.Min(0.6f, Loss * wet * (1f + swing * side));
                    float showers = Mathf.Lerp(0.10f, 0.70f, WeatherRules.Smooth(4f, 24f, t)) * Mathf.Lerp(0.55f, 1f, k.near);     // what share of it falls as showers
                    float clear = Mathf.Clamp(ClearShare(Mathf.Min(0.25f * k.rainfall + 0.75f * wide[c], k.rainfall + 0.03f)) - 0.12f * swing * side, 0.12f, 0.985f);
                    float longRain = hours * (1f - showers), shower = hours * showers;
                    float zc = Quantile(clear), zr = Mathf.Max(zc + 0.45f, Quantile(1f - longRain)), zs = Quantile(1f - Mathf.Min(0.9f, shower * ShowerSpread));
                    if (q == 0) { k.cloudS = zc; k.rainS = zr; k.showerS = zs; k.rainOddsS = longRain; k.showerOddsS = shower; k.clearS = clear; }
                    else { k.cloudW = zc; k.rainW = zr; k.showerW = zs; k.rainOddsW = longRain; k.showerOddsW = shower; k.clearW = clear; }
                }
            }
    }
    // Showers stand apart: where they may stand, a place is under one a part of the time.
    public const float Loss = 1.4f;     // rain uses its own air up: that much more must be begun
    public const float ShowerSpread = 2.8f;

    // How far above the middle (in spreads) a share p of all moments lies below: the normal distribution's inverse, to 0.005.
    public static float Quantile(float p)
    {
        p = Mathf.Clamp(p, 0.0005f, 0.9995f);
        float q = p < 0.5f ? p : 1f - p, t = Mathf.Sqrt(-2f * Mathf.Log(q));
        float z = t - (2.515517f + 0.802853f * t + 0.010328f * t * t) / (1f + 1.432788f * t + 0.189269f * t * t + 0.001308f * t * t * t);
        return p < 0.5f ? -z : z;
    }
}
