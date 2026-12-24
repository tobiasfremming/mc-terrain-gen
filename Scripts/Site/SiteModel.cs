using System;
using UnityEngine;

// What a place is like for whatever grows, burns or lies there
public struct SiteConditions
{
    public bool water;                          // sea, lake or river: the numbers below are those of its bed
    public float height;                        // m above the sea
    public float degrees; public Vector2 rise;  // the slope, and the ground's rise over run east and north
    public float hollow;                        // -1 a ridge or top .. 1 a hollow
    public float mean, summer, winter;          // deg C: the year, its warmest and coldest season
    public float rain;                          // mm a year
    public float sun;                           // the midday sun against level ground: under 1 a shady slope
    public LongWind wind;                       // of the years: strong, mean, toward
    public GroundMix grounds; public SiteGround ground;    // the shares, and the one there is most of
    public float moisture, soilDepth, richness; // 0 dry .. 1 waterlogged; m; 0..1
    public float toFresh, toSea, salt;          // m; m; 0..1
}

public interface ISiteClimate
{
    void Temperature(double mx, double mz, out float meanAtSea, out float swing);      // deg C; swing: from the year's mean to its warmest season
    float Latitude(double mz);                  // -1 south .. 1 north
    LongWind Wind(double mx, double mz);
}

// The weather's own temperatures and the wind of the years. broad: for maps of the whole world, see WindModel.LongTermBroad
public sealed class SiteClimate : ISiteClimate
{
    readonly WindModel _m; readonly bool _broad;
    public SiteClimate(WindModel m, bool broad) { _m = m; _broad = broad; }
    public float Latitude(double mz) => _m.frame.Latitude(mz);
    public LongWind Wind(double mx, double mz) => _broad ? _m.LongTermBroad(mx, mz) : _m.LongTerm(mx, mz);
    public void Temperature(double mx, double mz, out float meanAtSea, out float swing)
    {
        var c = _m.weather; var uv = _m.frame.UV(mx, mz); float x = Mathf.Clamp(uv.x * c.w - 0.5f, 0f, c.w - 1.001f), y = Mathf.Clamp(uv.y * c.h - 0.5f, 0f, c.h - 1.001f); int i = (int)x, j = (int)y, k = j * c.w + i; x -= i; y -= j;
        ref var a = ref c.cells[k]; ref var b = ref c.cells[k + 1]; ref var d = ref c.cells[k + c.w]; ref var e = ref c.cells[k + c.w + 1];
        meanAtSea = Mathf.Lerp(Mathf.Lerp(a.warm, b.warm, x), Mathf.Lerp(d.warm, e.warm, x), y); swing = Mathf.Abs(Mathf.Lerp(Mathf.Lerp(a.season, b.season, x), Mathf.Lerp(d.season, e.season, x), y));
    }
}

// Asks the saved world, its water, its climate and the grounds: what is this place like? Any thread; the same place always has the same answer.
public sealed class SiteModel
{
    public readonly WorldData world; public readonly SiteWater water; public readonly SiteParams p; readonly ISiteClimate _climate; readonly SoilTraits[] _soils; readonly float[] _steepest; readonly Func<int, float> _cellHeight;

    // soils, steepest: in the order of SiteGround. world: loaded forSites
    public SiteModel(WorldData world, SiteWater water, ISiteClimate climate, SoilTraits[] soils, float[] steepest, SiteParams p)
    {
        if (world == null || water == null) throw new ArgumentNullException(world == null ? nameof(world) : nameof(water)); if (world.width != water.width || world.depth != water.depth) throw new ArgumentException("the water file is not this world's");
        if (soils.Length != GroundMix.Count || steepest.Length != GroundMix.Count) throw new ArgumentException("one soil and one steepest angle for every SiteGround");
        this.world = world; this.water = water; this.p = p; _climate = climate; _soils = soils; _steepest = steepest; _cellHeight = world.CellHeight; _rain = WideRain(world, out _rw, out _rh);
    }

    // The map's rain has spots a kilometre wide: fine for weather that passes, but forests and deserts would be islands of that size. So: the mean over some kilometres
    readonly float[] _rain; readonly int _rw, _rh; const int kCoarse = 8;       // cells of the file to one here
    static float[] WideRain(WorldData w, out int rw, out int rh)
    {
        rw = Math.Max(2, w.width / kCoarse); rh = Math.Max(2, w.depth / kCoarse); var o = new float[rw * rh]; double sx = w.SizeX / rw, sz = w.SizeZ / rh;
        for (int j = 0; j < rh; j++) for (int i = 0; i < rw; i++) { float sum = 0f; for (int k = 0; k < 16; k++) sum += w.Layer(WorldData.Kind.Rain, (i + (k % 4 + 0.5) / 4) * sx, (j + (k / 4 + 0.5) / 4) * sz); o[j * rw + i] = sum / 16f; }
        int r = Mathf.Max(1, Mathf.RoundToInt(1500f / (kCoarse * w.cell))); for (int k = 0; k < 3; k++) WindWorldLayer.Blur(o, rw, rh, r); return o;
    }
    float Rain(double mx, double mz)
    {
        float x = Mathf.Clamp((float)(mx / world.SizeX * _rw - 0.5), 0f, _rw - 1.001f), z = Mathf.Clamp((float)(mz / world.SizeZ * _rh - 0.5), 0f, _rh - 1.001f); int i = (int)x, j = (int)z, c = j * _rw + i; x -= i; z -= j;
        return Mathf.Lerp(Mathf.Lerp(_rain[c], _rain[c + 1], x), Mathf.Lerp(_rain[c + _rw], _rain[c + _rw + 1], x), z);
    }

    // 0..1: the strongest stream within a cell and a half. The mean of the cells would make dashes of a stream that runs aslant
    float Stream(double mx, double mz, float slope)
    {
        double tx = mx / world.cell - 0.5, tz = mz / world.cell - 0.5; int x0 = (int)Math.Floor(tx), z0 = (int)Math.Floor(tz); float best = 0f;
        for (int z = z0 - 1; z <= z0 + 2; z++) for (int x = x0 - 1; x <= x0 + 2; x++) { float dx = (float)(tx - x), dz = (float)(tz - z), k = SiteRules.Smooth(1.6f, 0.5f, Mathf.Sqrt(dx * dx + dz * dz)); if (k > 0f) best = Mathf.Max(best, k * SiteRules.Collects(world.Layer(WorldData.Kind.Flow, (x + 0.5) * world.cell, (z + 0.5) * world.cell), slope)); }
        return best;
    }

    static readonly float[] kRings = { 40f, 120f, 300f }; const float kStep = 10f; const int kOctaves = 4;

    public SiteConditions At(double mx, double mz)
    {
        var s = new SiteConditions(); var spot = water.At(mx, mz); byte kind = water.KindAt(spot); s.water = kind != 0;
        float H(double x, double z) => world.Height(x, z, kOctaves); float here = H(mx, mz); s.height = here;
        s.rise = new Vector2(H(mx + kStep, mz) - H(mx - kStep, mz), H(mx, mz + kStep) - H(mx, mz - kStep)) / (2f * kStep); float slope = s.rise.magnitude; s.degrees = Mathf.Atan(slope) * Mathf.Rad2Deg;
        float bend = 0f; for (int r = 0; r < kRings.Length; r++) { double d = kRings[r], e = (r & 1) == 0 ? 0.0 : d * 0.7071; if (e > 0.0) bend += (0.25f * (H(mx + e, mz + e) + H(mx - e, mz + e) + H(mx + e, mz - e) + H(mx - e, mz - e)) - here) / kRings[r]; else bend += (0.25f * (H(mx + d, mz) + H(mx - d, mz) + H(mx, mz + d) + H(mx, mz - d)) - here) / kRings[r]; }
        s.hollow = (float)Math.Tanh(bend / kRings.Length * 10f);

        _climate.Temperature(mx, mz, out float atSea, out float swing); s.mean = atSea - WeatherRules.Lapse * 0.001f * Mathf.Max(0f, here); s.summer = s.mean + swing; s.winter = s.mean - swing;
        s.wind = _climate.Wind(mx, mz); s.sun = SiteRules.Sun(s.rise.x, s.rise.y, _climate.Latitude(mz)); s.rain = SiteRules.Millimetres(Rain(mx, mz), p);
        float rain = SiteRules.RainMoisture(s.rain, SiteRules.Drying(s.mean, swing, s.sun, s.wind.mean));

        s.toFresh = water.FreshMetres(spot); s.toSea = water.SaltMetres(spot); s.salt = SiteRules.Salt(s.toSea, here, s.wind.strong, p);
        float seep = water.Seep(spot, _cellHeight, here - world.Base(mx, mz).x, p.seepReach, p.seepRise), near = Mathf.Max(seep, Stream(mx, mz, slope) * Mathf.Lerp(0.3f, 0.8f, rain)), floor = seep * (1f - SiteRules.Smooth(2f, 9f, s.degrees));
        float volcanism = world.Layer(WorldData.Kind.Volcanism, mx, mz);
        s.grounds = SiteRules.Grounds(new SiteRules.Place
        {
            degrees = s.degrees, damp = 1f - (1f - rain) * (1f - 0.9f * near), summer = s.summer, sand = world.Layer(WorldData.Kind.Sand, mx, mz), canyon = world.Layer(WorldData.Kind.Canyon, mx, mz), dolomite = world.Layer(WorldData.Kind.Dolomite, mx, mz),
            volcanism = volcanism, patch = TerrainNoise.Fbm((float)(mx / 2600.0), (float)(mz / 2600.0), 3, 71u),
        }, p); s.ground = s.grounds.Main;

        float holds = 0f, rich = 0f, noise = TerrainNoise.Fbm((float)(mx / 45.0), (float)(mz / 45.0), 3, 72u) * 1.6f;
        for (int i = 0; i < GroundMix.Count; i++)
        {
            float k = s.grounds[i]; if (k <= 0f) continue; ref var t = ref _soils[i]; holds += k * t.holds; rich += k * t.rich; s.soilDepth += k * SiteRules.Depth(t.depth, s.hollow, s.degrees, _steepest[i], floor, noise, p);
        }
        s.moisture = SiteRules.Moisture(rain, near, s.hollow, s.degrees, holds, s.soilDepth); s.richness = SiteRules.Richness(rich, s.moisture, s.mean, floor, volcanism) * (1f - s.grounds[SiteGround.Ice]);
        return s;
    }
}
