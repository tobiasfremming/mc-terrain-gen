using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

// Weather set by hand: one choice for all of it, single values over that, and what belongs together kept together, whoever set it: no rain without a cloud, no
// storm under a clear sky. -1: the world decides.
public struct SkyHandWeather
{
    public float cover, storm, rain, snow, fog;
    public float dust;       // SkyDust; the other weather goes on as it is
    public float blizzard;   // SkyDust too, with snow: one of the two at a time
    public bool Any => cover >= 0f || storm >= 0f || rain >= 0f || snow >= 0f || fog >= 0f;
    public float Falls => Mathf.Max(rain, snow);
    // The least cover that goes with the rest. A storm alone needs little: its tower may stand in a clear sky.
    public float LeastCover => Mathf.Max(storm > 0f ? 0.14f * storm : 0f, Falls > 0f ? 0.60f + 0.20f * Falls : 0f);

    static SkyHandWeather H(float cover, float storm, float rain, float snow, float fog, float dust = 0f) => new SkyHandWeather { dust = dust, cover = cover, storm = storm, rain = rain, snow = snow, fog = fog };
    public static SkyHandWeather Of(SkyWeatherSettings s)
    {
        var h = s.choice switch
        {
            SkyWeatherSettings.Choice.Clear => H(0.06f, 0f, 0f, 0f, 0f), SkyWeatherSettings.Choice.Cloudy => H(0.58f, 0f, 0f, 0f, 0f), SkyWeatherSettings.Choice.Rain => H(0.95f, 0f, 0.7f, 0f, 0f),
            SkyWeatherSettings.Choice.Storm => H(0.72f, 1f, 0.9f, 0f, 0f), SkyWeatherSettings.Choice.Snow => H(0.92f, 0f, 0f, 0.7f, 0f), SkyWeatherSettings.Choice.Fog => H(0.20f, 0f, 0f, 0f, 1f), SkyWeatherSettings.Choice.Dust => H(0.25f, 0f, 0f, 0f, 0f, 0.6f),
            _ => H(-1f, -1f, -1f, -1f, -1f, -1f),
        };
        if (s.choice == SkyWeatherSettings.Choice.World) h.blizzard = -1f;
        if (s.overrideCoverage >= 0f) h.cover = s.overrideCoverage;
        if (s.overrideStorm >= 0f) h.storm = s.overrideStorm;
        if (s.overrideRain >= 0f) h.rain = s.overrideRain;
        if (s.overrideSnow >= 0f) h.snow = s.overrideSnow;
        if (s.overrideFog >= 0f) h.fog = s.overrideFog;
        if (s.overrideDust >= 0f) h.dust = s.overrideDust;
        if (s.overrideBlizzard >= 0f) h.blizzard = s.overrideBlizzard;
        if (h.cover >= 0f) h.cover = Mathf.Max(h.cover, h.LeastCover);
        return h;
    }
}

// The weather round the camera on a coarse grid: the world's weather (WeatherSim, worked out by the wind's thread) read for the sky, with what was set by hand on
// top. Worked out a few rows a frame into a second copy, which takes over when it is whole. Plain maths, no scene.
public sealed class SkyWeatherGrid
{
    public const int N = 64;

    // What it reads: WindSystem's model and the state of its last update. Null model: the settings' own weather, the same everywhere.
    public struct Input
    {
        public WindModel model;
        public WindWorldState state;
        public double originX, originZ;     // map metres of the scene's origin
        public float latitude, day, hour;   // at the camera
    }

    public struct Point { public float saturation, storm, rain, temperature, fog; }   // temperature: at sea level, deg C

    sealed class Map
    {
        public readonly Vector4[] cloud = new Vector4[N * N];   // r coverage x, g density x, b storm, a top x
        public readonly Vector4[] rain = new Vector4[N * N];    // x how ready it is to rain, y temperature at sea level, z saturation, w storm
        public readonly Vector4[] ground = new Vector4[N * N];  // x fog 0..1, y its height above the ground (m), z snow on the ground (cm), w wetness of the ground 0..1
        public readonly Vector2[] sand = new Vector2[N * N];    // cm the dust has brought, and how much of the top is that
        public readonly Vector4[] kinds = new Vector4[N * N];   // kinds of the low, middle, high clouds (SkyClouds 1..10, 0 none), w base of the low ones above the sea (km)
        public Vector2 corner;                                  // world km
        public float size;
        public bool raw;                                        // kinds holds what they follow from: wind aloft, humidity, height of the ground (km)
    }

    Map _front = new Map(), _back = new Map();
    readonly float[] _raw = new float[N * N], _height = new float[N * N], _warm = new float[N * N], _land = new float[N * N];
    Vector2 _groundCorner;
    float _groundSize;
    WindModel _groundOf;
    int _row;                      // 0..N the ground, ..2N the air over it
    bool _groundReady;
    double _groundX, _groundZ;

    public Vector4[] Cloud => _front.cloud;
    public Vector4[] Rain => _front.rain;
    public Vector4[] Ground => _front.ground;
    public Vector4[] Kinds { get { if (_front.raw) Name(_front); return _front.kinds; } }      // worked out when somebody asks
    public Vector2 Corner => _front.corner;
    public float Size => _front.size;
    public int Version { get; private set; }     // counts the finished sweeps
    // The most any value may change in this sweep, as a share of its range: weather set by hand comes in over some seconds. The world's own is slower than this.
    public float Share { get; set; } = float.MaxValue;
    // Whether towers are places of their own (SkyClouds.TowersOwn), and the cover at which low clouds close: for Shows.
    public float TowersOwn { get; set; }
    public float SheetCover { get; set; } = 0.62f;
    public float Wettest { get; private set; }   // the highest readiness to rain on the map
    public float Stormiest { get; private set; }
    public float Soaked { get; private set; }    // the wettest ground on it
    // The most of a layer of SkyClouds that stands anywhere on the map, 0..1.
    public float Shows(int layer) => _shows[layer];
    float[] _shows = new float[SkyClouds.LayerCount], _showsBack = new float[SkyClouds.LayerCount];

    static float Step01(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }

    // The world's temperature by latitude (World Domain: 1 at the equator, 0.2 at the poles) as deg C at sea level, with the season and the time of day.
    public static float Temperature(float anomaly, float latitude, float land, float day, float hour) => new Season(latitude, day, hour).At(anomaly, land);
    // What of it is the same along a parallel.
    readonly struct Season
    {
        readonly float mean, north, year, noon;
        public Season(float latitude, float day, float hour)
        {
            mean = Mathf.Lerp(1f, 0.2f, Mathf.Pow(Mathf.Clamp01(Mathf.Abs(latitude) / 90f), 1.2f)); north = Mathf.Sin(latitude * Mathf.Deg2Rad);
            year = Mathf.Sin(2f * Mathf.PI * (day - 109f) / 365f);   // warmest about 20 July in the north
            noon = Mathf.Cos(2f * Mathf.PI * (hour - 15f) / 24f);
        }
        public float At(float anomaly, float land)
        {
            float cold = Mathf.Clamp(1f - (mean + anomaly - 0.2f) / 0.8f, 0f, 1.3f);
            return 28f - 50f * cold * Mathf.Sqrt(cold) + Mathf.Lerp(5f, 14f, land) * north * year + Mathf.Lerp(0.6f, 3.5f, land) * noon;
        }
        // The same without the hour: what the last weeks were like, for 'year' is a month behind the sun.
        public float Lately(float anomaly, float land) => At(anomaly, land) - Mathf.Lerp(0.6f, 3.5f, land) * noon;
    }
    // How much of the snow that lies on the world's date is left on the sky's, where a lab or a slider has set another: from what the last weeks were like at that height
    // on each of the two, deg C. Only ever less. The rule is WeatherSim.Start's, with a thin end where it is mild, so that it does not stop at a line.
    public static float SnowLeft(float world, float sky)
    {
        float was = Keeps(world), now = Keeps(sky); return now >= was ? 1f : now / was;
    }
    static float Keeps(float degrees) => 1f - Step01(-14f, 1f, degrees) + 0.02f * (1f - Step01(0f, 8f, degrees));
    // 1 = all snow, 0 = all rain, sleet between (PRECIP_MODE 1 of the prototype). altitude in km.
    public static float SnowShare(float seaLevelTemperature, float altitude) => 1f - Step01(-1f, 2f, seaLevelTemperature - 6.5f * altitude);

    // Of a wind without its weather (tests, old callers): how full of cloud the air is, 0 clear .. 1 overcast. lift: how fast the wind climbs the land, m/s; lee: m of mountain just upwind that stand higher.
    public static float Saturation(float moisture, float pressure, float storm, float lift, float lee, float mountain) =>
        0.40f + 0.95f * (moisture - 0.70f) + 0.55f * storm - 1.10f * (pressure - 0.53f)
        + mountain * (0.35f * lift / (0.8f + Mathf.Abs(lift)) - 0.40f * Step01(150f, 1500f, lee));

    public static void Clouds(float saturation, float storm, float warmth, out Vector4 cloud, out float rain)
    {
        float s = Step01(0.05f, 0.95f, saturation), b = Step01(0.42f, 0.90f, storm) * Mathf.Lerp(0.35f, 1f, warmth);
        cloud = new Vector4(2f * s, Mathf.Lerp(0.55f, 1.35f, Mathf.Clamp01(saturation)), b, Mathf.Lerp(0.55f, 1f, Mathf.Max(s, b)));
        rain = Mathf.Max(Step01(0.60f, 0.92f, saturation), b);
    }

    // A few rows more. True when a new map is ready. now: all of it at once.
    public bool Step(in Input w, SkyWeatherSettings s, Vector2 cameraKm, int rows, bool now)
    {
        float size = Mathf.Max(40f, s.areaKm);
        if (w.model != null) size = Mathf.Min(size, 0.64f * w.model.frame.heightM * 0.001f);
        float cell = size / N;
        if (_row == 0 || now)
        {
            var corner = new Vector2(Mathf.Round(cameraKm.x / cell) * cell - 0.5f * size, Mathf.Round(cameraKm.y / cell) * cell - 0.5f * size);
            // the ground stays while the camera is within two cells of the middle
            bool same = _groundReady && _groundOf == w.model && _groundSize == size && _groundX == w.originX && _groundZ == w.originZ
                && Mathf.Max(Mathf.Abs(corner.x - _groundCorner.x), Mathf.Abs(corner.y - _groundCorner.y)) < 2.5f * cell;
            _row = same ? N : 0;
            if (!same) { _groundReady = false; _groundOf = w.model; _groundCorner = corner; _groundSize = size; _groundX = w.originX; _groundZ = w.originZ; }
        }
        else if (_groundOf != w.model || _groundX != w.originX || _groundZ != w.originZ) { _row = 0; _groundReady = false; return false; }

        var hand = SkyHandWeather.Of(s);
        for (int n = now ? 2 * N : rows; n > 0 && _row < 2 * N; n--, _row++)
        {
            if (_row < N) GroundRow(w, _row, cell);
            else
            {
                if (_row == N) { Array.Clear(_showsBack, 0, _showsBack.Length); _wettest = _stormiest = _soaked = 0f; _colOf = 0; }
                AirRow(w, s, hand, _row - N, cell); Ease(_row - N, cell, now);
            }
            if (_row == N - 1) { Smooth(); _groundReady = true; }
        }
        if (_row < 2 * N) return false;
        _row = 0;
        _back.corner = _groundCorner; _back.size = _groundSize;
        (_front, _back) = (_back, _front); (_shows, _showsBack) = (_showsBack, _shows);
        Wettest = _wettest; Stormiest = _stormiest; Soaked = _soaked;
        Version++;
        return true;
    }

    void GroundRow(in Input w, int j, float cell)
    {
        for (int i = 0; i < N; i++)
        {
            int c = j * N + i;
            if (w.model == null) { _raw[c] = 0f; _warm[c] = 0f; _land[c] = 1f; continue; }
            var m = w.model; var map = m.map;
            double mx = w.originX + (_groundCorner.x + (i + 0.5) * cell) * 1000.0, mz = w.originZ + (_groundCorner.y + (j + 0.5) * cell) * 1000.0, q = 250.0 * cell;
            _raw[c] = 0.25f * (Mathf.Max(0f, m.MapElevation(mx - q, mz - q)) + Mathf.Max(0f, m.MapElevation(mx + q, mz - q))
                + Mathf.Max(0f, m.MapElevation(mx - q, mz + q)) + Mathf.Max(0f, m.MapElevation(mx + q, mz + q)));
            var uv = m.frame.UV(mx, mz);
            float e = map.Bilinear(map.elevation, uv) - map.seaLevel, land = Mathf.Clamp01(e / 0.01f + 0.5f), h = Mathf.Clamp01(e / 0.25f);
            // the map's temperature without its latitude and mountains: what is left is this place's own warmth
            float own = map.Bilinear(map.temperature, uv) - Mathf.Lerp(1f, 0.2f, Mathf.Pow(Mathf.Abs(m.frame.Latitude(mz)), 1.2f)) + 0.85f * h * h * h;
            _land[c] = land;
            _warm[c] = Mathf.Clamp(own, -0.15f, 0.15f) * land;
        }
    }

    void Smooth()
    {
        for (int j = 0; j < N; j++)
            for (int i = 0; i < N; i++)
            {
                int a = Math.Max(i - 1, 0), b = Math.Min(i + 1, N - 1), s = Math.Max(j - 1, 0) * N, n = Math.Min(j + 1, N - 1) * N, o = j * N;
                _height[o + i] = 0.25f * _raw[o + i] + 0.125f * (_raw[o + a] + _raw[o + b] + _raw[s + i] + _raw[n + i]) + 0.0625f * (_raw[s + a] + _raw[s + b] + _raw[n + a] + _raw[n + b]);
            }
    }
    float Height(float x, float y)
    {
        x = Mathf.Clamp(x, 0f, N - 1.001f); y = Mathf.Clamp(y, 0f, N - 1.001f);
        int i = (int)x, j = (int)y, c = j * N + i; x -= i; y -= j;
        return (_height[c] * (1f - x) + _height[c + 1] * x) * (1f - y) + (_height[c + N] * (1f - x) + _height[c + N + 1] * x) * y;
    }

    // Day of the year (1..366) and hour of the world's clock, as SkyCelestial.FromClock has them.
    static void Calendar(WindParams p, double t, out float day, out float hour)
    {
        double d = t / p.DaySeconds, y = d / Math.Max(1.0, p.yearDays);
        hour = (float)((d - Math.Floor(d)) * 24.0); day = (float)((79.615 + (y - Math.Floor(y)) * 365.2425) % 365.2425);
    }

    // Where the columns lie on the world's grid: the same in every row.
    readonly int[] _colAt = new int[N];
    readonly float[] _colIn = new float[N];
    int _colOf;      // the width they were worked out for
    void Columns(in Input w, float cell)
    {
        int width = _colOf = w.state.w;
        for (int i = 0; i < N; i++)
        {
            float x = Mathf.Clamp(w.model.frame.UV(w.originX + (_groundCorner.x + (i + 0.5) * cell) * 1000.0, 0.0).x * width - 0.5f, 0f, width - 1.001f);
            _colAt[i] = (int)x; _colIn[i] = x - (int)x;
        }
    }

    void AirRow(in Input w, SkyWeatherSettings s, in SkyHandWeather hand, int j, float cell)
    {
        var st = w.model != null ? w.state : null; var world = st?.weather;
        float worldDay = 0f, worldHour = 0f, worldLat = w.latitude; bool elsewhere = false;     // the sky stands at another hour, day or latitude than the world (labs)
        if (world != null)
        {
            Calendar(w.model.p, st.time, out worldDay, out worldHour);
            worldLat = 90f * w.model.frame.Latitude(w.originZ + (_groundCorner.y + 0.5f * _groundSize) * 1000.0);
            float hours = Mathf.Abs(Mathf.DeltaAngle(worldHour * 15f, w.hour * 15f)) / 15f, days = Mathf.Abs(Mathf.DeltaAngle(worldDay, w.day));
            elsewhere = hours > 0.25f || days > 9f || Mathf.Abs(worldLat - w.latitude) > 1f;    // a day of the world is 7.6 of the sky's
        }
        bool lands = world == null || Mathf.Abs(s.mountainEffect - 1f) > 0.01f;     // the world's weather has its mountains already
        bool plain = !hand.Any && s.moistureBias == 0f;                             // nobody's hand on it
        int rowAt = 0; float fy = 0f, lat = w.latitude;
        if (st != null)
        {
            if (_colOf != st.w) Columns(w, cell);
            double mz = w.originZ + (_groundCorner.y + (j + 0.5) * cell) * 1000.0;
            float y = Mathf.Clamp(w.model.frame.UV(0.0, mz).y * st.h - 0.5f, 0f, st.h - 1.001f);
            rowAt = (int)y * st.w; fy = y - (int)y;
            lat = w.latitude + 90f * (w.model.frame.Latitude(mz) - w.model.frame.Latitude(w.originZ + (_groundCorner.y + 0.5f * _groundSize) * 1000.0));
        }
        Season here = world == null || elsewhere ? new Season(lat, w.day, w.hour) : default, there = elsewhere ? new Season(worldLat + lat - w.latitude, worldDay, worldHour) : default;
        _back.raw = true;
        for (int i = 0; i < N; i++)
        {
            int c = j * N + i;
            float sat, storm, falls = -1f, temperature = float.NaN, fog = 0f, lies = 0f, soaked = 0f, speed = 6f, damp = 0.6f; Vector2 sand = default;
            if (st != null)
            {
                int k = rowAt + _colAt[i], k2 = k + st.w; float fx = _colIn[i];
                float w0 = (1f - fx) * (1f - fy), w1 = fx * (1f - fy), w2 = (1f - fx) * fy, w3 = fx * fy;
                Vector2 v0 = st.wind[k], v1 = st.wind[k + 1], v2 = st.wind[k2], v3 = st.wind[k2 + 1];
                float vx = v0.x * w0 + v1.x * w1 + v2.x * w2 + v3.x * w3, vy = v0.y * w0 + v1.y * w1 + v2.y * w2 + v3.y * w3, lift = 0f, lee = 0f;
                speed = Mathf.Sqrt(vx * vx + vy * vy);
                if (lands && speed > 0.1f)
                {
                    float dx = vx / speed, dy = vy / speed, reach = 6f / cell;     // 12 km across: the scale at which clouds answer
                    lift = (Height(i + dx * reach, j + dy * reach) - Height(i - dx * reach, j - dy * reach)) / 12000f * speed;
                    float up = Mathf.Max(Height(i - dx * 2f * reach, j - dy * 2f * reach), Height(i - dx * 3.5f * reach, j - dy * 3.5f * reach));
                    lee = up - Height(i, j);
                }
                if (world == null)
                {
                    storm = Mix(st.storm, k, k2, w0, w1, w2, w3);
                    float moisture = st.moisture != null ? Mix(st.moisture, k, k2, w0, w1, w2, w3)
                        : w.model.map.Bilinear(w.model.map.vapour, w.model.frame.UV(w.originX + (_groundCorner.x + (i + 0.5) * cell) * 1000.0, w.originZ + (_groundCorner.y + (j + 0.5) * cell) * 1000.0));
                    sat = Saturation(moisture, Mix(st.pressure, k, k2, w0, w1, w2, w3), storm, lift, lee * Step01(1f, 6f, speed), s.mountainEffect);
                }
                else
                {
                    sat = Mix(world.cover, k, k2, w0, w1, w2, w3); falls = Mix(world.rain, k, k2, w0, w1, w2, w3); fog = Mix(world.fog, k, k2, w0, w1, w2, w3);
                    lies = Mix(world.snow, k, k2, w0, w1, w2, w3); soaked = Mix(world.wet, k, k2, w0, w1, w2, w3);
                    sand = new Vector2(Mix(world.sand, k, k2, w0, w1, w2, w3), Mix(world.sandTop, k, k2, w0, w1, w2, w3));
                    temperature = Mix(world.temperature, k, k2, w0, w1, w2, w3); damp = Mix(world.humidity, k, k2, w0, w1, w2, w3);
                    if (lands) sat += (s.mountainEffect - 1f) * (0.35f * lift / (0.8f + Mathf.Abs(lift)) - 0.40f * Step01(150f, 1500f, lee * Step01(1f, 6f, speed)));
                    storm = Wide(world, k, st.w, st.h);
                }
            }
            else { sat = s.cloudiness >= 0f ? s.cloudiness : 0.45f; storm = s.storminess; }
            sat += s.moistureBias;
            if (hand.storm >= 0f) { storm = hand.storm; sat = Mathf.Max(sat, 0.60f * storm); }
            if (hand.cover >= 0f) sat = hand.cover; else sat = Mathf.Max(sat, hand.LeastCover);
            if (float.IsNaN(temperature)) temperature = here.At(_warm[c], _land[c]);
            else if (elsewhere)
            {
                temperature += here.At(_warm[c], _land[c]) - there.At(_warm[c], _land[c]);
                if (lies > 0f) { float up = WeatherRules.Lapse * 0.001f * _height[c]; lies *= SnowLeft(there.Lately(_warm[c], _land[c]) - up, here.Lately(_warm[c], _land[c]) - up); }     // else March's snow lies in June's warmth
            }
            temperature += s.warmer;
            Vector4 cloud; float rain;
            if (plain && falls >= 0f)
            {
                // the world's weather as it is: Clouds without its guess of the rain
                float full = Step01(0.05f, 0.95f, sat);
                cloud = new Vector4(2f * full, Mathf.Lerp(0.55f, 1.35f, Mathf.Clamp01(sat)), storm, Mathf.Max(Mathf.Lerp(0.55f, 1f, full), Mathf.Lerp(0.55f, 1f, storm)));
                rain = Mathf.Clamp01(falls);
            }
            else
            {
                bool own = falls >= 0f && hand.cover < 0f && hand.storm < 0f;     // rain and thunder as the world has them, not guessed from the cover
                Clouds(sat, own ? 0f : storm, Step01(-2f, 16f, temperature), out cloud, out rain);
                if (own)
                {
                    cloud.z = storm; cloud.w = Mathf.Max(cloud.w, Mathf.Lerp(0.55f, 1f, storm));
                    rain = Mathf.Clamp01(falls + (s.moistureBias != 0f ? rain - Step01(0.60f, 0.92f, sat - s.moistureBias) : 0f));
                }
                if (hand.storm >= 0f) cloud.z = storm;     // by hand: a tower whatever the season
                float byHand = hand.Falls;
                if (byHand >= 0f)
                {
                    rain = byHand;
                    if (byHand > 0f)
                    {
                        temperature = Mathf.Lerp(-8f, 12f, Mathf.Max(0f, hand.rain) / (Mathf.Max(0f, hand.rain) + Mathf.Max(0f, hand.snow)));
                        if (hand.cover < 0f) { sat = Mathf.Max(sat, 0.60f + 0.35f * byHand); Clouds(sat, storm, 1f, out Vector4 wet, out _); wet.z = cloud.z; cloud = wet; }
                    }
                }
            }
            cloud.x = Mathf.Min(2f, cloud.x * s.cloudGain.x); cloud.y = Mathf.Min(2f, cloud.y * s.cloudGain.y);
            _back.cloud[c] = cloud;
            _back.rain[c] = new Vector4(rain, temperature, Mathf.Clamp01(sat), Mathf.Clamp01(storm));
            if (hand.fog >= 0f) fog = hand.fog; else if (rain > 0.15f) fog = 0f;
            _back.ground[c] = new Vector4(fog, WeatherRules.FogHeight(fog), lies, soaked); _back.sand[c] = sand;
            _back.kinds[c] = new Vector4(speed, damp, 0.001f * _height[c], 0f);
        }
    }
    static float Mix(float[] f, int k, int k2, float a, float b, float c, float d) => f[k] * a + f[k + 1] * b + f[k2] * c + f[k2 + 1] * d;

    // The kinds of cloud of a finished map, by the rules.
    static void Name(Map m)
    {
        for (int c = 0; c < N * N; c++)
        {
            Vector4 from = m.kinds[c], air = m.rain[c]; float rain = air.x, sat = air.z, thunder = m.cloud[c].z, speed = from.x;
            float at = air.y - WeatherRules.Lapse * from.z, low = from.z + 0.001f * Mathf.Clamp(WeatherRules.BasePerDegree * (at - WeatherRules.DewPoint(at, from.y)), 150f, 3000f);
            m.kinds[c] = sat <= 0.05f && thunder <= 0.05f ? new Vector4(0f, 0f, 0f, low)
                : new Vector4(WeatherRules.Cloud(0, rain, sat, thunder, speed, at), WeatherRules.Cloud(2, rain, sat, thunder, speed, at), WeatherRules.Cloud(1, rain, sat, thunder, speed, at), low);
        }
        m.raw = false;
    }

    // A finished row no further from the map in use than Share allows; what kinds stand in it, and the most of its rain, thunder and wet ground.
    float _wettest, _stormiest, _soaked;
    void Ease(int j, float cell, bool now)
    {
        bool ease = !now && Share < 1f && Version > 0 && Mathf.Abs(_front.size - _groundSize) < 0.01f;
        int di = ease ? Mathf.RoundToInt((_groundCorner.x - _front.corner.x) / cell) : 0, dj = j + (ease ? Mathf.RoundToInt((_groundCorner.y - _front.corner.y) / cell) : 0);
        ease &= dj >= 0 && dj < N;
        for (int i = 0; i < N; i++)
        {
            int c = j * N + i, o = i + di;
            if (ease && o >= 0 && o < N)
            {
                o += dj * N;
                Toward(ref _back.cloud[c], _front.cloud[o], new Vector4(2f, 2f, 1f, 1f) * Share); Toward(ref _back.rain[c], _front.rain[o], new Vector4(1f, 20f, 1f, 1f) * Share);
            }
            Vector4 r = _back.rain[c]; float thunder = _back.cloud[c].z, rain = r.x, cover = r.z;
            if (rain > _wettest) _wettest = rain;
            if (thunder > _stormiest) _stormiest = thunder;
            if (_back.ground[c].w > _soaked) _soaked = _back.ground[c].w;
            BesideTowers(ref rain, ref cover, thunder, TowersOwn);
            for (int k = 0; k < _showsBack.Length; k++) if (_showsBack[k] < 1f) _showsBack[k] = Mathf.Max(_showsBack[k], k == SkyClouds.StormLayer ? Step01(0.05f, 0.45f, thunder) : PlaceOf(k, rain, cover, thunder, SheetCover, TowersOwn));
        }
    }
    static void Toward(ref Vector4 a, Vector4 from, Vector4 most)
    {
        a.x = Mathf.Clamp(a.x, from.x - most.x, from.x + most.x); a.y = Mathf.Clamp(a.y, from.y - most.y, from.y + most.y);
        a.z = Mathf.Clamp(a.z, from.z - most.z, from.z + most.z); a.w = Mathf.Clamp(a.w, from.w - most.w, from.w + most.w);
    }

    // How much of a layer of SkyClouds stands where the weather has this much rain, cover and thunder: ClPlace of SkyCloudDensity.hlsl. The middles are the limits of
    // WeatherRules.Cloud; two neighbours overlap, so between them there is no gap.
    public static float Place(int layer, float rain, float cover, float thunder, float sheetCover, float towersOwn)
    {
        BesideTowers(ref rain, ref cover, thunder, towersOwn);
        return PlaceOf(layer, rain, cover, thunder, sheetCover, towersOwn);
    }
    // What is left for the other clouds where a tower brings its own.
    static void BesideTowers(ref float rain, ref float cover, float thunder, float towersOwn)
    {
        rain = Mathf.Lerp(rain, Mathf.Clamp01(1f - (1f - rain) / Mathf.Max(0.05f, 1f - 0.95f * thunder)), towersOwn);
        cover *= 1f - 0.50f * Step01(0f, 0.25f, thunder) * towersOwn;
    }
    static float PlaceOf(int layer, float rain, float cover, float thunder, float sheetCover, float towersOwn)
    {
        switch (layer)
        {
            case 0: return Over(Step01(0.28f, 0.42f, rain));
            case 1: return Over(Step01(sheetCover - 0.03f, sheetCover + 0.04f, cover)) * Over(1f - Step01(0.28f, 0.42f, rain));
            case 2: return Over(1f - Step01(sheetCover - 0.03f, sheetCover + 0.04f, cover)) * Over(1f - Step01(0.28f, 0.42f, rain));
            case 3: return Over(1f - Step01(0.51f, 0.575f, cover)) * (1f - Step01(0.04f, 0.12f, thunder));
            case 4: return Over(Step01(0.51f, 0.575f, cover)) * (1f - Step01(0.04f, 0.12f, thunder));
            case 6: case 7:
                float high = Mathf.Max(Step01(0.14f, 0.26f, rain), Step01(0.20f, 0.40f, thunder) * (1f - towersOwn));
                return Over(layer == 7 ? high : 1f - high);
            default: return 1f;
        }
    }
    static float Over(float x) => Mathf.Min(1f, 1.6f * x);

    // A tower and its anvil are wider than the core that thunders: the strongest within some 9 km.
    static float Wide(WeatherMap m, int k, int w, int h)
    {
        float[] t = m.thunder; int i = k % w, j = k / w, a = Math.Max(i - 4, 0) + j * w, b = Math.Min(i + 4, w - 1) + j * w, c = Math.Max(j - 4, 0) * w + i, d = Math.Min(j + 4, h - 1) * w + i;
        return Mathf.Max(t[k], 0.8f * Mathf.Max(Mathf.Max(t[a], t[b]), Mathf.Max(t[c], t[d])));
    }

    // Fog, its height, snow and wetness at a place of the world, km.
    public Vector4 GroundAt(Vector2 km) => Read(_front.ground, km);
    public Vector2 SandAt(Vector2 km)
    {
        if (_front.size <= 0f) return Vector2.zero;
        float x = Mathf.Clamp((km.x - _front.corner.x) / _front.size * N - 0.5f, 0f, N - 1.001f), y = Mathf.Clamp((km.y - _front.corner.y) / _front.size * N - 0.5f, 0f, N - 1.001f);
        int i = (int)x, j = (int)y, c = j * N + i; var a = _front.sand; return Vector2.Lerp(Vector2.Lerp(a[c], a[c + 1], x - i), Vector2.Lerp(a[c + N], a[c + N + 1], x - i), y - j);
    }
    // At a place of the world, km.
    public Point At(Vector2 km)
    {
        Vector4 r = Read(_front.rain, km), c = Read(_front.cloud, km);
        return new Point { rain = r.x, temperature = r.y, saturation = r.z, storm = c.z, fog = Read(_front.ground, km).x };
    }
    Vector4 Read(Vector4[] a, Vector2 km)
    {
        if (_front.size <= 0f) return Vector4.zero;
        float x = Mathf.Clamp((km.x - _front.corner.x) / _front.size * N - 0.5f, 0f, N - 1.001f), y = Mathf.Clamp((km.y - _front.corner.y) / _front.size * N - 0.5f, 0f, N - 1.001f);
        int i = (int)x, j = (int)y, c = j * N + i; x -= i; y -= j;
        return (a[c] * (1f - x) + a[c + 1] * x) * (1f - y) + (a[c + N] * (1f - x) + a[c + N + 1] * x) * y;
    }
    // The strongest storm within km of a place, less with the distance; where: its middle, world km.
    public float StormNear(Vector2 at, float km) => StormNear(at, km, out _);
    public float StormNear(Vector2 at, float km, out Vector2 where)
    {
        float cell = _front.size / N, most = 0f; where = at;
        if (cell <= 0f) return 0f;
        for (int j = 0; j < N; j += 2)
            for (int i = 0; i < N; i += 2)
            {
                float b = _front.cloud[j * N + i].z;
                if (b <= most) continue;
                var d = _front.corner + new Vector2(i + 0.5f, j + 0.5f) * cell - at;
                b *= Mathf.Clamp01(2f - 2f * d.magnitude / km);
                if (b > most) { most = b; where = at + d; }
            }
        return most;
    }
}

// One layer of clouds. Two of them have a choice of kinds: it follows the weather at the camera, but only through nothing: the layer fades out, changes, fades in.
public struct SkyDeck
{
    public const float Hold = 8f;   // s another kind must have been wanted
    public int kind;                // the prototype's CLOUD_TYPE, 1..10
    public float shown;             // 0..1
    public Vector2 wind;            // km/s
    float _wanted; int _next;

    // coverage, density, scale of the prototype's kinds, 1..10 (its presets)
    static readonly Vector3[] s_kinds =
    {
        new(0.30f, 1.1f, 0.85f), new(0.30f, 1.1f, 0.85f), new(0.71f, 1.0f, 0.85f), new(0.95f, 1.4f, 1f), new(0.42f, 0.95f, 0.9f), new(0.32f, 0.6f, 0.95f),
        new(0.68f, 1.4f, 1f), new(0.75f, 0.9f, 1f), new(0.50f, 1.2f, 1f), new(0.86f, 1.0f, 1f), new(0.94f, 1.6f, 1f),
    };
    public float Coverage => s_kinds[kind].x * shown;
    public float Density => s_kinds[kind].y * Mathf.Clamp01(shown * 2f);
    public float Scale => s_kinds[kind].z;

    // What the weather's rules want over a place. Layer 0 low, 1 high, 2 between, or the storm. storm: the strongest one in sight.
    public static int Choose(int layer, in SkyWeatherGrid.Point w, float storm, float speed)
        => WeatherRules.Cloud(layer, w.rain, w.saturation, storm, speed, w.temperature);

    // The kinds of SkyClouds' layers; 0: one of the two below.
    static readonly int[] s_fixed = { 10, 0, 1, 4, 7, 6, 0, 9 };
    // What a layer of SkyClouds is to be, seen from here: stratus or stratocumulus, cirrus or cirrocumulus; where the weather here says neither, it stays.
    public static int Wanted(int layer, int now, in SkyWeatherGrid.Point here, float speed)
    {
        if (s_fixed[layer] > 0) return s_fixed[layer];
        int kind = Choose(layer == 1 ? 0 : 1, here, 0f, speed);
        return layer == 1 ? kind == 2 || kind == 3 ? kind : now > 0 ? now : 2 : kind == 5 || kind == 8 ? kind : now > 0 ? now : 5;
    }

    public void Follow(int want, float dt, float seconds, bool now)
    {
        if (now || kind == 0) { kind = _next = want; shown = 1f; _wanted = 0f; return; }
        if (want != _next) { _next = want; _wanted = 0f; }
        else _wanted += dt;
        bool leave = _next != kind && _wanted > Hold;
        shown = Mathf.MoveTowards(shown, leave ? 0f : 1f, dt / Mathf.Max(0.1f, seconds));
        if (leave && shown <= 0f) kind = _next;
    }
}

// The weather of the sky: what clouds stand where and how they drift (for SkyClouds), rain and snow (SkyPrecip), lightning (SkyLightning). All of it follows from
// WindSystem's world, so the weather the wind maps show is the weather you see.
[UnityEngine.Scripting.Preserve]     // SkySystem finds it by name
public sealed class SkyWeather : ISkyModule
{
    [UnityEngine.Scripting.Preserve]
    public static ISkyModule Create(SkySettings settings)
    {
        ComputeShader compute = null; Shader drops = null, strike = null;
        if (settings.shaders != null)
            foreach (var o in settings.shaders)
            {
                if (o is ComputeShader c && c.name == "SkyPrecip") compute = c;
                else if (o is Shader s && s.name == "MarchingCubes/SkyPrecip") drops = s;
                else if (o is Shader b && b.name == "MarchingCubes/SkyStrike") strike = b;
            }
        return new SkyWeather(compute, drops, strike);
    }

    static SkyWeather s_active;

    // ---- for the rest of the game -------------------------------------------------------------------------------------

    // How hard it rains, snows at a place of the world (m), 0..1. Good within some km of the camera, an estimate from the weather further off.
    public static float RainAt(Vector3 world) => s_active != null ? s_active._precip.At(world, s_active._grid).x : 0f;
    public static float SnowAt(Vector3 world) => s_active != null ? s_active._precip.At(world, s_active._grid).y : 0f;
    // How wet the ground round the camera is, 0..1: half a minute of rain to get wet, four to dry. In shaders: _SkyRain.z, and Shaders/Sky/SkyWet.hlsl for the look.
    public static float Wetness { get; private set; }
    // Soaked (1) or dry (0) at once; from there the weather goes on.
    public static void Soak(float wet) { if (s_active != null) Wetness = Mathf.Clamp01(wet); }
    // Fog at a place (m): how thick, 0..1, and how high above the ground, m.
    public static Vector2 FogAt(Vector3 world) { if (s_active == null) return Vector2.zero; Vector4 g = s_active._grid.GroundAt(new Vector2(world.x, world.z) * 0.001f); return new Vector2(g.x, g.y); }
    // Snow lying at a place, cm, as the world's weather has it (Scripts/Snow draws it).
    // Sand from sandstorms, the same: x cm, y how much of the top is sand 0..1.
    public static Vector2 SandAt(Vector3 world) => s_active != null ? s_active._grid.SandAt(new Vector2(world.x, world.z) * 0.001f) : Vector2.zero;
    public static float SnowDepthAt(Vector3 world) => s_active != null ? s_active._grid.GroundAt(new Vector2(world.x, world.z) * 0.001f).z : 0f;
    // Air temperature, deg C.
    public static float TemperatureAt(Vector3 world) => s_active != null && s_active._grid.Version > 0 ? s_active._grid.At(new Vector2(world.x, world.z) * 0.001f).temperature - 0.0065f * (world.y - s_active._seaLevel) : 15f;
    // A strike: where (world, m: the foot of the bolt, or the light in the cloud) and how strong 0..1, in the frame its light comes. Sound is 1 s later per 340 m.
    public static event Action<Vector3, float> Struck;
    // Height of the ground (m) at world x, z where there are no colliders; NaN: not known.
    public static Func<float, float, float> GroundHeight { get => SkyPrecip.groundHeight; set => SkyPrecip.groundHeight = value; }
    // What the settings ask for now, in two seconds instead of changeSeconds, for buttons and sliders: the picture of these clouds dissolves into that of the others. Nothing starts afresh.
    public static void Hurry() { if (s_active != null) s_active._go = true; }
    // The same in the next frame, all of it. For a cut: another hour, another place.
    public static void Jump() { if (s_active != null) s_active._jump = true; }
    // Dust, wetness, drops and the light of a covered sky hurry too, for a moment after it.
    public bool Hurried => _hurry > 0f;
    // What comes straight from the clouds and has no picture of its own that could dissolve (their shadow on the land, the curtains) goes out before the change and comes back after it, 0..1.
    public static float Through { get; private set; } = 1f;
    // One strike now, whatever the weather.
    public static void TriggerLightning() => s_active?._lightning.Trigger();
    // The same close to the camera, where it finds ground.
    public static void TriggerNearStrike() => s_active?._lightning.Trigger(true);

    // ---- state --------------------------------------------------------------------------------------------------------

    public SkyWeatherGrid Grid => _grid;
    public SkyLightning Lightning => _lightning;
    public SkyPrecip Precipitation => _precip;
    public SkyDeck Deck(int layer) => _decks[layer];
    public SkyHandWeather Hand { get; private set; }     // what the settings fix
    public Vector3 Wind(int layer) => new Vector3(_decks[layer].wind.x, 0f, _decks[layer].wind.y) * 1000f;     // m/s
    public Texture2D CloudMap => _cloudMaps[_shown];     // r coverage x, g density x, b storm, a top x
    public Texture2D RainMap => _airMaps[_shown];        // x how ready it is to rain, y temperature at sea level, z cover, w storm
    // Over the same area as CloudMap (Grid.Corner, Grid.Size), made when first asked for: x fog, y its height (m), z snow (cm), w wetness; and the kinds of cloud by place.
    public Texture2D GroundMap { get { if (_groundMap == null) { _groundMap = NewMap("Sky weather, ground"); _groundMap.SetPixelData(_grid.Ground, 0); _groundMap.Apply(false); } return _groundMap; } }
    public Texture2D KindMap { get { if (_kindMap == null) { _kindMap = NewMap("Sky weather, kinds of cloud"); _kindMap.filterMode = FilterMode.Point; _kindMap.SetPixelData(_grid.Kinds, 0); _kindMap.Apply(false); } return _kindMap; } }
    Texture2D _groundMap, _kindMap;
    public SkyWeatherGrid.Point Here { get; private set; }
    // The way to the nearest storm tower, km east and north.
    public bool NearestStorm(out Vector2 way)
    {
        way = Vector2.zero; float best = float.MaxValue;
        for (int i = 0; i < _towerCount; i++) { Vector2 v = _towers[i].at - new Vector2(_camera.x, _camera.z) * 0.001f; if (v.magnitude < best) { best = v.magnitude; way = v; } }
        return _towerCount > 0;
    }
    public float CpuMs { get; private set; }             // this module's Tick, averaged

    static readonly int kRain = Shader.PropertyToID("_SkyRain"), kWet = Shader.PropertyToID("_SkyWet"), kWetAt = Shader.PropertyToID("_SkyWetAt"), kWetArea = Shader.PropertyToID("_SkyWetArea"), kWetMap = Shader.PropertyToID("_SkyWetMap");
    static readonly Vector2[] s_stormAt = { new(8f, 19f), new(35.3f, -17.7f), new(-45.7f, 74.3f) };     // SkyClouds.Pack: the tower's place in its 80 km tile, by SkyClouds.Home
    const float kTowerLift = 0.7f;     // km
    const float kTile = 80f, kSeen = 110f;
    const float kClockJump = 120f, kCameraJump = 200f;     // s, m in one frame
    const int kRowsPerFrame = 2;

    readonly SkyWeatherGrid _grid = new SkyWeatherGrid();
    readonly SkyPrecip _precip;
    readonly SkyLightning _lightning = new SkyLightning();
    readonly SkyStrike _close;
    readonly SkyDeck[] _decks = new SkyDeck[SkyClouds.LayerCount];
    readonly bool[] _stands = new bool[SkyClouds.LayerCount];
    readonly Vector2[] _windWanted = new Vector2[SkyClouds.LayerCount];
    readonly SkyTowers _storms = new SkyTowers();
    readonly SkyLightning.Tower[] _towers = new SkyLightning.Tower[9];
    readonly System.Diagnostics.Stopwatch _watch = new System.Diagnostics.Stopwatch();
    bool _first = true, _on, _hadModel, _jump, _go;
    float _hurry;
    int _towerCount;
    readonly Texture2D[] _cloudMaps = new Texture2D[2], _airMaps = new Texture2D[2];
    int _shown;
    Vector3 _camera;
    float _windIn, _speed, _seaLevel, _dim, _swept, _stormShown, _own, _sheet = 0.62f;
    int _windTurn;
    Action<CommandBuffer> _made;
    bool _byPlace;       // towers stand where the weather has them; else, weather by hand, one in every 80 km
    Vector2 _anvils;     // the wind up there

    public SkyWeather(ComputeShader compute, Shader drops, Shader strike = null)
    {
        _close = new SkyStrike(strike);
        _precip = new SkyPrecip(compute, drops);
        s_active = this;
        RenderPipelineManager.beginContextRendering += LightOn;
        RenderPipelineManager.endContextRendering += LightOff;
    }

    public void Dispose()
    {
        RenderPipelineManager.beginContextRendering -= LightOn;
        RenderPipelineManager.endContextRendering -= LightOff;
        Off();
        _precip.Dispose(); _close.Dispose();
        CoreUtils.Destroy(_cloudMaps[0]); CoreUtils.Destroy(_cloudMaps[1]); CoreUtils.Destroy(_airMaps[0]); CoreUtils.Destroy(_airMaps[1]); CoreUtils.Destroy(_groundMap); CoreUtils.Destroy(_kindMap); _groundMap = _kindMap = null; _cloudMaps[0] = _cloudMaps[1] = _airMaps[0] = _airMaps[1] = null;
        if (s_active == this) { s_active = null; Wetness = 0f; }
    }

    void Off()
    {
        SkyLightning.Clear(); _close.Off();
        Clouds.Release();
        Shader.SetGlobalVector(kRain, Vector4.zero); Shader.SetGlobalVector(kWet, Vector4.zero); Shader.SetGlobalVector(kWetArea, Vector4.zero);
        _precip.Off();
        _flash = Vector3.zero; _dim = 0f;
        if (SkySystem.Active != null) SkySystem.Active.Overcast = 0f;
        _on = false; _first = true; _go = _jump = false; Through = 1f; _hadModel = false; _towerCount = 0; _storms.Clear();
        if (s_active == this) Wetness = 0f;
    }

    // ---- frame --------------------------------------------------------------------------------------------------------

    public void Tick(in SkyFrame frame, CommandBuffer cmd)
    {
        SkyFrame f = frame;
        var s = f.settings.weather;
        if (!s.enabled) { if (_on) Off(); return; }
        _watch.Restart();
        _on = true;
        _seaLevel = f.seaLevel;
        // only the world's own clock and long ways count: a lab that turns the sun fast must not start the weather afresh in every frame
        var input = Read(f);
        bool found = input.model != null && !_hadModel;     // the wind's first answer comes some frames after the start: its weather at once, not eased in
        _hadModel = input.model != null;
        bool fresh = _first || found || _jump || Mathf.Abs(f.worldDt) > kClockJump, cut = f.jumped = fresh || (f.camera - _camera).sqrMagnitude > kCameraJump * kCameraJump, over = false;
        if (cut) { _jump = _go = false; _hurry = 0f; Through = 1f; }
        else if (_go) { Through = Mathf.MoveTowards(Through, 0f, f.dt / 0.3f); if (Through <= 0f) { _go = false; over = true; _hurry = 4f; } }
        else { _hurry = Mathf.Max(0f, _hurry - f.dt); if (Through < 1f && !Clouds.Making) Through = Mathf.MoveTowards(Through, 1f, f.dt / 1f); }
        bool now = cut || over, quick = _hurry > 0f;      // over: the maps and the kinds of cloud are the new ones; what is eased in the picture is still eased, only faster
        _camera = f.camera;
        var here = new Vector2(f.camera.x, f.camera.z) * 0.001f;
        Clouds.Find();
        // without a wind and without a word in the settings the clouds' own layers stay
        Hand = SkyHandWeather.Of(s);
        bool drive = input.model != null || s.cloudiness >= 0f || s.storminess > 0f || Hand.Any;

        // towers by the weather's own map, or, by hand and without a world, the pattern of one in 80 km. From one to the other through none.
        bool byPlace = input.model != null && Hand.storm < 0f;
        if (now) { _byPlace = byPlace; _stormShown = 1f; _own = byPlace ? 1f : 0f; }
        float fade = f.dt / Mathf.Max(0.1f, s.changeSeconds);
        _stormShown = Mathf.MoveTowards(_stormShown, byPlace == _byPlace ? 1f : 0f, fade);
        if (_stormShown <= 0f && byPlace != _byPlace) { _byPlace = byPlace; _storms.Clear(); }
        _own = Mathf.MoveTowards(_own, byPlace ? 1f : 0f, fade);
        _grid.TowersOwn = _own; _grid.SheetCover = _sheet;

        // a hand on the weather is eased, on the faster of the two clocks
        _swept += Mathf.Max(f.dt, Mathf.Abs(f.worldDt));
        _grid.Share = _swept / Mathf.Max(0.1f, s.changeSeconds);
        if (_grid.Step(input, s, here, kRowsPerFrame, now) || RainMap == null)
        {
            _swept = 0f; Upload();
            if (_byPlace) _storms.Read(_grid.Cloud, _grid.Corner, _grid.Size, _grid.Stormiest, now);
            for (int k = 0; k < _stands.Length; k++) _stands[k] = _grid.Shows(k) > (_stands[k] ? 0.001f : 0.01f);
        }
        Here = _grid.At(here);

        // drift: the wind at the layers' heights, eased
        _windIn -= f.dt;
        if (now) for (int k = 0; k < _decks.Length; k++) ReadWind(k, f, s);
        else if (_windIn <= 0f) { _windIn = 0.03f; _windTurn = (_windTurn + 1) % _decks.Length; ReadWind(_windTurn, f, s); }
        float ease = now ? 1f : 1f - Mathf.Exp(-f.dt / Mathf.Max(0.01f, s.windEase));
        for (int k = 0; k < _decks.Length; k++)
        {
            if (k == SkyClouds.StormLayer) _anvils = now ? _windWanted[k] : Vector2.Lerp(_anvils, _windWanted[k], 1f - Mathf.Exp(-f.dt / 60f));
            _decks[k].wind = Vector2.Lerp(_decks[k].wind, _windWanted[k], ease);
            _decks[k].Follow(SkyDeck.Wanted(k, now ? 0 : _decks[k].kind, Here, _speed), f.dt, s.changeSeconds, now);
        }
        if (_byPlace) { _storms.Tick(_decks[2].wind / Mathf.Max(0.01f, s.driftGain), f.dt, f.worldDt); if (_storms.Count > 0) _decks[SkyClouds.StormLayer].wind = _storms.Velocity; }
        float sheet = _decks[1].kind == 3 ? 0.50f : 0.62f;
        _sheet = now ? sheet : Mathf.MoveTowards(_sheet, sheet, 0.12f * fade);
        Clouds.Send(this, drive, f.latitude, fresh, over, f.settings);
        float cover = drive && Clouds.On ? s.overcastDims * SkyCelestial.Smooth(0.60f, 0.95f, Here.saturation) : 0f;
        _dim = cut ? cover : Mathf.Lerp(_dim, cover, 1f - Mathf.Exp(-f.dt / (quick ? 0.5f : 4f)));
        if (SkySystem.Active != null) SkySystem.Active.Overcast = _dim;

        int towers = _towerCount = FindTowers(f, here);
        var cam = Camera.main;
        float pixel = cam != null ? 1.04f * Mathf.Tan(0.5f * cam.fieldOfView * Mathf.Deg2Rad) / Mathf.Max(1, cam.pixelHeight) : 0.0006f;
        _lightning.Look(cam);
        if (_lightning.Tick(f, s, _towers, towers, pixel, _close, Mathf.Max(_precip.Rain, _precip.Snow)))
        {
            var k = _lightning.Now;
            Struck?.Invoke(_lightning.Where(f.seaLevel), k.strength);
        }
        _flash = s.lightScene && !s.reducedFlashes ? _lightning.Ground * f.exposure : Vector3.zero;

        _precip.Tick(f, s, this, cmd, now, cut);
        float degrees = Here.temperature - 6.5f * f.cameraKm, falls = Mathf.Max(_precip.Rain, 0.35f * _precip.Snow * Mathf.Clamp01(0.5f * degrees));     // snow wets where it melts
        Wetness = cut ? WetIn(falls) : quick ? Mathf.MoveTowards(Wetness, WetIn(falls), f.dt / 1.5f) : Wet(Wetness, falls, f.dt, f.worldDt);
        Shader.SetGlobalVector(kRain, new Vector4(_precip.Rain, _precip.Snow, Wetness, degrees));
        // above the height where it freezes nothing is wet; where it rains it does not freeze
        float freezes = f.camera.y + Mathf.Max(degrees / 0.0065f, _precip.Rain > 0.02f ? 150f : -1e5f);
        Shader.SetGlobalVector(kWet, new Vector4(Wetness * s.wetness, s.wetDarkening, s.wetGloss, s.puddles));
        // far off the ground is as wet as the weather has it there; rain by hand falls everywhere
        bool places = input.state != null && input.state.weather != null && Hand.Falls < 0f;
        _wetPlaces = cut ? (places ? 1f : 0f) : Mathf.MoveTowards(_wetPlaces, places ? 1f : 0f, fade);
        bool wet = Wetness > 0f || _grid.Soaked > 0.01f || SnowSystem.Lies;     // snow too stays out of caves
        float open = wet ? Open(f, s, now) : 1f, perM = SkyWeatherGrid.N / Mathf.Max(1f, 1000f * _grid.Size);
        Shader.SetGlobalVector(kWetAt, new Vector4(freezes, open, s.wetness, _roof));
        Shader.SetGlobalTexture(kWetMap, GroundMap);
        Shader.SetGlobalVector(kWetArea, new Vector4(-1000f * _grid.Corner.x * perM - 0.5f, -1000f * _grid.Corner.y * perM - 0.5f, perM, wet && s.wetness > 0f ? _wetPlaces : 0f));

        _first = false;
        _watch.Stop();
        CpuMs = Mathf.Lerp(CpuMs, (float)_watch.Elapsed.TotalMilliseconds, 0.02f);
    }

    // How wet rain of this strength makes things in the end, and a frame of getting there or drying. On the world's clock, but a clock that runs very fast or
    // stands still must not flicker or stop it.
    public static float WetIn(float falls) => falls > 0.02f ? Mathf.Clamp01(0.35f + 1.3f * falls) : 0f;
    public static float Wet(float wet, float falls, float dt, float worldDt)
    {
        float t = Mathf.Clamp(worldDt, dt, 8f * dt), end = WetIn(falls);
        return Mathf.MoveTowards(wet, end, t * (wet < end ? Mathf.Clamp01(0.4f + falls) / 30f : 1f / 240f));
    }

    // 0 where the camera has rock over it on all sides, 1 under the sky: shaders that do not know about caves (creatures, plants, props) take it from here.
    float _open = 1f, _openWanted = 1f, _openIn, _wetPlaces;
    float _roof;      // m that roof reaches: a hut dries what is under it, not the meadow; a cave everything
    static readonly float[] s_rings = { 3f, 8f, 20f, 60f, 150f };
    static readonly Vector3[] s_up = { new(0f, 1f, 0f), new(0.7f, 0.7f, 0f), new(-0.7f, 0.7f, 0f), new(0f, 0.7f, 0.7f), new(0f, 0.7f, -0.7f) };
    float Open(in SkyFrame f, SkyWeatherSettings s, bool now)
    {
        _openIn -= f.dt;
        if (now || _openIn <= 0f)
        {
            _openIn = 0.5f;
            int hits = 0;
            foreach (var up in s_up) if (Physics.Raycast(f.camera, up, 300f, s.shelter, QueryTriggerInteraction.Ignore)) hits++;
            _openWanted = Mathf.Clamp01((s_up.Length - hits) * 0.5f);
            if (_openWanted < 1f)
            {
                // from high above, down to the camera's height: what is met on the way lies over that place
                float reach = 1e5f;
                for (int r = 0; r < s_rings.Length && reach > 1e4f; r++)
                {
                    int over = 0;
                    for (int i = 0; i < 4; i++)
                    {
                        var side = new Vector3(i == 0 ? s_rings[r] : i == 1 ? -s_rings[r] : 0f, 300f, i == 2 ? s_rings[r] : i == 3 ? -s_rings[r] : 0f);
                        if (Physics.Raycast(f.camera + side, Vector3.down, 299.5f, s.shelter, QueryTriggerInteraction.Ignore)) over++;
                    }
                    if (over < 3) reach = r == 0 ? 2f : s_rings[r - 1];
                }
                _roof = reach;
            }
        }
        return _open = now ? _openWanted : Mathf.MoveTowards(_open, _openWanted, 0.7f * f.dt);
    }

    public void Record(RenderGraph graph, ContextContainer frameData, in SkyFrame f)
    {
        if (_on) _precip.Record(graph, frameData, f);
    }

    static SkyWeatherGrid.Input Read(in SkyFrame f)
    {
        var i = new SkyWeatherGrid.Input { latitude = f.latitude, day = f.dayOfYear, hour = f.hour };
        var w = WindSystem.Active;
        if (w == null || w.Model == null || w.Latest == null || w.Latest.state == null) return i;
        i.model = w.Model; i.state = w.Latest.state; i.originX = w.OriginX; i.originZ = w.OriginZ;
        return i;
    }

    void Upload()
    {
        if (RainMap == null)
        {
            for (int i = 0; i < 2; i++) { _cloudMaps[i] = NewMap("Sky weather, clouds"); _airMaps[i] = NewMap("Sky weather, rain"); }
        }
        _shown ^= 1;    // SkyClouds still reads the other ones, with their own area
        CloudMap.SetPixelData(_grid.Cloud, 0); CloudMap.Apply(false);
        RainMap.SetPixelData(_grid.Rain, 0); RainMap.Apply(false);
        if (_groundMap != null) { _groundMap.SetPixelData(_grid.Ground, 0); _groundMap.Apply(false); }
        if (_kindMap != null) { _kindMap.SetPixelData(_grid.Kinds, 0); _kindMap.Apply(false); }
    }
    static Texture2D NewMap(string name) => new Texture2D(SkyWeatherGrid.N, SkyWeatherGrid.N, TextureFormat.RGBAFloat, false, true)
    {
        name = name, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.HideAndDontSave,
    };

    void ReadWind(int k, in SkyFrame f, SkyWeatherSettings s)
    {
        var w = WindSystem.Active;
        Vector2 v = s.wind;
        float km = 2f;
        int kind = _decks[k].kind > 0 ? _decks[k].kind : SkyDeck.Wanted(k, 0, default, 0f);
        Vector2 h = SkyClouds.DefaultHeights(kind, f.latitude); km = h.x + 0.4f * Mathf.Min(h.y, 4f);
        if (w != null && w.Sample(f.camera, km * 1000f, out WindSample a)) v = new Vector2(a.velocity.x, a.velocity.z);
        if (k == 0) _speed = v.magnitude;
        _windWanted[k] = Aloft(v, km, f.latitude, s) * (0.001f * s.driftGain);
    }
    // The wind system's own top is about 1 km up; above that the wind grows and turns.
    public static Vector2 Aloft(Vector2 v, float km, float latitude, SkyWeatherSettings s)
    {
        float up = Mathf.Clamp(km - 1f, 0f, 10f), a = -Mathf.Sign(latitude) * s.veerPerKm * up * Mathf.Deg2Rad, c = Mathf.Cos(a), n = Mathf.Sin(a);
        v *= 1f + s.shearPerKm * up;
        return new Vector2(v.x * c - v.y * n, v.x * n + v.y * c);
    }

    // The storm towers that stand within sight, for the lightning: the weather's own, or, by hand and from the settings, one in every 80 km tile as
    // SkyCloudDensity.hlsl has them.
    int FindTowers(in SkyFrame f, Vector2 here)
    {
        int k = 0;
        while (k < SkyClouds.LayerCount && (Clouds.Layer(k).kind != 6 || Clouds.Layer(k).coverage < 0.1f)) k++;
        if (k == SkyClouds.LayerCount || !Clouds.On) return 0;
        SkyCloudLayer l = Clouds.Layer(k);
        if (Clouds.Driven && _byPlace)
        {
            int m = 0;
            for (int i = 0; i < _storms.Count; i++)
            {
                var t = _storms[i];
                float b = Mathf.Clamp01((t.thunder - 0.05f) / 0.4f) * SkyCelestial.Smooth(0.4f, 0.8f, t.grown);
                if (b > 0.05f && (t.at - here).magnitude < kSeen) _towers[m++] = new SkyLightning.Tower { at = t.at, baseKm = l.baseKm, thickKm = l.thicknessKm * Mathf.Lerp(0.22f, 1f, t.grown), scale = l.scale, strength = b };
            }
            return m;
        }
        Vector2 at = Clouds.Displacement(k) + s_stormAt[SkyClouds.Home(k)] - here;
        at = here + new Vector2(at.x - kTile * Mathf.Round(at.x / kTile), at.y - kTile * Mathf.Round(at.y / kTile));
        int n = 0;
        for (int j = -1; j <= 1; j++)
            for (int i = -1; i <= 1; i++)
            {
                Vector2 p = at + new Vector2(i, j) * kTile;
                if ((p - here).magnitude > kSeen) continue;
                float b = (Clouds.Driven ? Mathf.Clamp01((_grid.At(p).storm - 0.05f) / 0.4f) : 1f) * Mathf.Clamp01(l.coverage * 2f);
                if (b > 0.05f) _towers[n++] = new SkyLightning.Tower { at = p, baseKm = l.baseKm, thickKm = l.thicknessKm, scale = l.scale, strength = b };
            }
        return n;
    }

    // ---- a strike's light on the scene --------------------------------------------------------------------------------

    // In the ambient light, for the one frame: a second directional light would switch every shader to another variant.
    Vector3 _flash;
    SphericalHarmonicsL2 _probe;
    bool _lit;

    void LightOn(ScriptableRenderContext context, System.Collections.Generic.List<Camera> cameras)
    {
        if (_lit || _flash.x + _flash.y + _flash.z < 1e-5f) return;
        _probe = RenderSettings.ambientProbe; _lit = true;
        var p = _probe;
        var c = new Color(_flash.x, _flash.y, _flash.z);
        p.AddAmbientLight(c * 0.35f);
        p.AddDirectionalLight(new Vector3(_lightning.ToFlash.x, Mathf.Max(0.35f, _lightning.ToFlash.y), _lightning.ToFlash.z).normalized, c, 0.65f);
        RenderSettings.ambientProbe = p;
    }
    void LightOff(ScriptableRenderContext context, System.Collections.Generic.List<Camera> cameras)
    {
        if (!_lit) return;
        _lit = false;
        RenderSettings.ambientProbe = _probe;
    }

    // ---- the clouds ---------------------------------------------------------------------------------------------------

    // The only place that knows SkyClouds. Its Tick runs after this one and takes what is sent here in the same frame.
    internal static class Clouds
    {
        static SkyClouds s_clouds;
        static bool s_soon;      // they come in this frame
        public static bool On => s_clouds != null && (s_clouds.Visible || s_soon);
        public static bool Making => s_clouds != null && s_clouds.Making;
        public static bool Driven => s_clouds != null && s_clouds.LayersDriven;
        public static SkyCloudLayer Layer(int k) => s_clouds != null ? s_clouds.Layers[k] : default;
        public static Vector2 Displacement(int k) => s_clouds != null ? s_clouds.Displacement(k) : Vector2.zero;

        public static void Find() => s_clouds = SkySystem.Active != null ? SkySystem.Active.Get<SkyClouds>() : null;

        public static void Send(SkyWeather w, bool drive, float latitude, bool fresh, bool over, SkySettings settings)
        {
            s_soon = false;
            if (s_clouds == null) return;
            s_clouds.Fresh |= fresh; s_clouds.Dissolve |= over; s_clouds.Made = w._made ??= w._precip.CloudsMade;
            s_clouds.LayersDriven = drive;
            s_clouds.WeatherInput = drive ? w.CloudMap : null;
            s_clouds.WeatherInputArea = drive ? new Vector4(w._grid.Corner.x, w._grid.Corner.y, w._grid.Size, 1f) : Vector4.zero;
            s_clouds.WeatherAir = drive ? w.RainMap : null;
            s_clouds.TowerCount = -1; s_clouds.StormHeading = float.NaN;
            if (!drive) return;
            s_clouds.SheetCover = w._sheet; s_clouds.TowersOwn = w._own;
            if (w._byPlace)
            {
                s_clouds.TowerCount = w._storms.Count; s_clouds.StormHeading = Mathf.Atan2(w._anvils.x, w._anvils.y) * Mathf.Rad2Deg;
                for (int i = 0; i < w._storms.Count; i++) { var t = w._storms[i]; s_clouds.Towers[i] = new Vector4(t.at.x, t.at.y, t.grown, t.seed); }
            }
            for (int k = 0; k < SkyClouds.LayerCount; k++)
            {
                SkyDeck d = w._decks[k];
                bool storm = k == SkyClouds.StormLayer, stands = storm && w._byPlace ? w._storms.Count > 0 : w._stands[k];     // a kind that is nowhere costs nothing
                Vector2 h = SkyClouds.DefaultHeights(d.kind, latitude);
                if (storm && w._byPlace) { h.x += kTowerLift; h.y -= kTowerLift; }      // seen from far off its dark foot and the rain under it stand over the horizon
                s_clouds.Layers[k] = new SkyCloudLayer
                {
                    kind = d.kind, baseKm = h.x, thicknessKm = h.y, coverage = stands ? d.Coverage : 0f, density = d.Density * (storm ? w._stormShown : 1f), scale = d.Scale, windKmPerS = d.wind,
                };
                s_soon |= s_clouds.Layers[k].coverage > 0f && s_clouds.Layers[k].density > 0f && settings.clouds.enabled && settings.air.enabled;
            }
            // SkyAir takes the height of a covered sky from the first layer: without rain clouds it is that of the low ones there are
            if (!w._stands[0]) s_clouds.Layers[0].baseKm = Mathf.Lerp(s_clouds.Layers[2].baseKm, s_clouds.Layers[1].baseKm, SkyCelestial.Smooth(w._sheet - 0.1f, w._sheet + 0.1f, w.Here.saturation));
        }
        public static void Release()
        {
            s_soon = false;
            if (s_clouds == null) return;
            s_clouds.Made = null;
            s_clouds.LayersDriven = false; s_clouds.WeatherInput = s_clouds.WeatherAir = null; s_clouds.TowerCount = -1; s_clouds.StormHeading = float.NaN; s_clouds.WeatherInputArea = Vector4.zero;
            s_clouds = null;
        }
    }
}
