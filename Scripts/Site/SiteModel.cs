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
    public float warm, boils;                   // 0..1: heat from below that melts the snow; ground too hot for anything
    public RaisedLand.Traces raised;             // what the sea left where it stood after the ice age
    public Shores.Shape shore;                  // beach, cliff, reef or basalt; on 0: none
    public float toFresh, toSea, salt;          // m; m; 0..1

    // What the ground looks like from some way off; colours: in the order of SiteGround
    public Color32 Colour(Color32[] colours)
    {
        if (water) return new Color32(40, 62, 82, 255); float r = 0f, g = 0f, b = 0f; for (int i = 0; i < GroundMix.Count && i < colours.Length; i++) { float k = grounds[i]; r += k * colours[i].r; g += k * colours[i].g; b += k * colours[i].b; } return new Color32((byte)Mathf.Min(r, 255f), (byte)Mathf.Min(g, 255f), (byte)Mathf.Min(b, 255f), 255);
    }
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
        this.world = world; this.water = water; this.p = p; _climate = climate; _soils = soils; _steepest = steepest; warmth = new WarmGround(world, water, p.oases); _cellHeight = world.CellHeight; _rain = WideRain(world, out _rw, out _rh);
    }

    // The three files of a world with its coasts and islands. Any thread; stamps from SiteSettings.Stamps. broad: the wind without what hills do to it, a hundred times faster
    public static SiteModel Read(byte[] world, byte[] water, byte[] weather, SoilTraits[] soils, float[] steepest, SiteParams numbers, IslandStamp[] stamps, Action<string> doing = null, bool broad = false)
    {
        doing?.Invoke("reading the world"); var d = WorldData.Load(world, true); var wat = SiteWater.Load(water); var map = WindMapData.FromBytes(weather); if (d == null || wat == null || map == null) throw new Exception("a file of the world is damaged");
        var w = new WindParams { mapHeightKm = d.SizeZ / 1000f, elevationMetresPerUnit = 10000f, scaleElevationWithMap = false }; var wide = new WindModel(map, w); var warmth = new SiteClimate(wide, true); doing?.Invoke("making coasts and islands"); Shores.Add(ref d, wat, warmth, numbers); Islands.Add(ref d, ref wat, warmth, numbers, stamps); d = d.With(wat.rivers);       // last: a river cuts through what the coast is made of
        return new SiteModel(d, wat, broad ? warmth : new SiteClimate(new WindModel(map, w, new WorldWindGround(d, wide)), false), soils, steepest, numbers);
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

    public readonly WarmGround warmth;

    // What water is here, 0 none (SiteWater.kind)
    public byte WaterAt(double mx, double mz) => WaterAt(water.At(mx, mz), mx, mz, float.NaN);
    // Where no coast of the file is near there may still be new land in the sea, or a bay a shore cut
    byte WaterAt(in SiteWater.Spot spot, double mx, double mz, float height)
    {
        byte k = water.KindAt(spot), sea = water.Coast(spot); if (sea == 0) { if (k > 2 || !(world.islands != null && world.islands.Any(mx, mz) || world.shores != null && world.shores.Any(mx, mz))) return k; sea = k == 0 ? (byte)1 : k; } if (float.IsNaN(height)) height = world.Height(mx, mz, kOctaves); return height < 0f ? sea : k == 1 || k == 2 ? (byte)0 : k;
    }

    // Deg C in summer if there were no heat from below: tells an oasis in the ice from one that is warm anyway
    public float SummerWithoutWarmth(double mx, double mz) { _climate.Temperature(mx, mz, out float atSea, out float swing); return atSea + swing - WeatherRules.Lapse * 0.001f * Mathf.Max(0f, world.Height(mx, mz, kOctaves)); }

    // How the ground lies: its slope, and whether it is a ridge or a hollow
    void Lie(double mx, double mz, float here, out Vector2 rise, out float degrees, out float hollow)
    {
        float H(double x, double z) => world.Height(x, z, kOctaves); rise = new Vector2(H(mx + kStep, mz) - H(mx - kStep, mz), H(mx, mz + kStep) - H(mx, mz - kStep)) / (2f * kStep); degrees = Mathf.Atan(rise.magnitude) * Mathf.Rad2Deg;
        float bend = 0f; for (int r = 0; r < kRings.Length; r++) { double d = kRings[r], e = (r & 1) == 0 ? 0.0 : d * 0.7071; if (e > 0.0) bend += (0.25f * (H(mx + e, mz + e) + H(mx - e, mz + e) + H(mx + e, mz - e) + H(mx - e, mz - e)) - here) / kRings[r]; else bend += (0.25f * (H(mx + d, mz) + H(mx - d, mz) + H(mx, mz + d) + H(mx, mz - d)) - here) / kRings[r]; }
        hollow = (float)Math.Tanh(bend / kRings.Length * 10f);
    }

    // Only what Svaberg needs to know of a place: the same numbers as in At, for a tenth of the work
    public Svaberg.Place RockAt(double mx, double mz)
    {
        float here = world.Height(mx, mz, kOctaves); var q = new Svaberg.Place { height = here, spacing = p.crackSpacing }; _climate.Temperature(mx, mz, out float atSea, out _); var ice = world.islands != null ? world.islands.Ice(mx, mz) : Vector2.zero; float toSea = water.SaltMetres(water.At(mx, mz));
        if (RaisedLand.At(mx, mz, here, atSea, 0f, 0f, p, ice, toSea).washed <= 0f) return q;        // how washed it is does not depend on how the ground lies
        Lie(mx, mz, here, out _, out q.degrees, out q.hollow); var t = RaisedLand.At(mx, mz, here, atSea, q.hollow, q.degrees, p, ice, toSea); q.washed = t.washed; q.clay = t.clay; q.ice = t.ice; return q;
    }

    public SiteConditions At(double mx, double mz)
    {
        var s = new SiteConditions(); var spot = water.At(mx, mz); float here = world.Height(mx, mz, kOctaves); s.height = here; s.water = WaterAt(spot, mx, mz, here) != 0; Lie(mx, mz, here, out s.rise, out s.degrees, out s.hollow); float slope = s.rise.magnitude;

        _climate.Temperature(mx, mz, out float atSea, out float swing); s.mean = atSea - WeatherRules.Lapse * 0.001f * Mathf.Max(0f, here); s.summer = s.mean + swing; s.winter = s.mean - swing;
        s.warm = warmth.At(mx, mz, here, out s.boils); if (s.warm > 0f) { s.summer += s.warm * Mathf.Max(0f, p.oasisSummer - s.summer); s.winter += s.warm * Mathf.Max(0f, p.oasisWinter - s.winter); s.mean = 0.5f * (s.summer + s.winter); swing = 0.5f * (s.summer - s.winter); }
        s.wind = _climate.Wind(mx, mz); s.sun = SiteRules.Sun(s.rise.x, s.rise.y, _climate.Latitude(mz)); s.rain = SiteRules.Millimetres(Rain(mx, mz), p);
        float rain = SiteRules.RainMoisture(s.rain, SiteRules.Drying(s.mean, swing, s.sun, s.wind.mean));

        s.toFresh = water.FreshMetres(spot); s.toSea = water.SaltMetres(spot); s.salt = SiteRules.Salt(s.toSea, here, s.wind.strong, p);
        float seep = water.Seep(spot, _cellHeight, here - world.Base(mx, mz).x, p.seepReach, p.seepRise), near = Mathf.Max(Mathf.Max(seep, Stream(mx, mz, slope) * Mathf.Lerp(0.3f, 0.8f, rain)), 0.45f * s.warm), floor = seep * (1f - SiteRules.Smooth(2f, 9f, s.degrees));
        float volcanism = world.Layer(WorldData.Kind.Volcanism, mx, mz);
        s.grounds = SiteRules.Grounds(new SiteRules.Place
        {
            degrees = s.degrees, damp = 1f - (1f - rain) * (1f - 0.9f * near), summer = s.summer, sand = world.Layer(WorldData.Kind.Sand, mx, mz), canyon = world.Layer(WorldData.Kind.Canyon, mx, mz), dolomite = world.Layer(WorldData.Kind.Dolomite, mx, mz),
            volcanism = volcanism, patch = TerrainNoise.Fbm((float)(mx / 2600.0), (float)(mz / 2600.0), 3, 71u),
        }, p); if (s.boils > 0f) { for (int i = 0; i < GroundMix.Count; i++) s.grounds[i] *= 1f - s.boils; s.grounds[SiteGround.Sulfur] += s.boils; }
        s.raised = RaisedLand.At(mx, mz, here, atSea, s.hollow, s.degrees, p, world.islands != null ? world.islands.Ice(mx, mz) : Vector2.zero, s.toSea); if (s.raised.bare > 0f)
        {
            float off = 0f; for (int i = 0; i < GroundMix.Count; i++) { if (i == (int)SiteGround.Ice || i == (int)SiteGround.Sulfur) continue; float k = s.grounds[i] * s.raised.bare; s.grounds[i] -= k; off += k; } float dolomite = world.Layer(WorldData.Kind.Dolomite, mx, mz), canyon = (1f - dolomite) * world.Layer(WorldData.Kind.Canyon, mx, mz); s.grounds[SiteGround.Dolomite] += off * dolomite; s.grounds[SiteGround.Sandstone] += off * canyon; s.grounds[SiteGround.Granite] += off * (1f - dolomite - canyon);
        }
        s.shore = world.ShoreAt(mx, mz); if (s.shore.on > 0f)
        {
            float sand = s.shore.on * s.shore.sand, rock = s.shore.on * s.shore.rock; for (int i = 0; i < GroundMix.Count; i++) s.grounds[i] *= 1f - Mathf.Min(1f, sand + rock); s.grounds[SiteGround.Sand] += sand; s.grounds[SiteGround.Granite] += rock; s.salt = Mathf.Max(s.salt, s.shore.on * SiteRules.Smooth(2.8f, 1f, here));
        }
        s.ground = s.grounds.Main; near = Mathf.Max(near, 0.35f * s.raised.crack * rain);      // rain runs off the rock into its cracks

        float holds = 0f, rich = 0f, noise = TerrainNoise.Fbm((float)(mx / 45.0), (float)(mz / 45.0), 3, 72u) * 1.6f;
        for (int i = 0; i < GroundMix.Count; i++)
        {
            float k = s.grounds[i]; if (k <= 0f) continue; ref var t = ref _soils[i]; holds += k * t.holds; rich += k * t.rich; s.soilDepth += k * SiteRules.Depth(t.depth, s.hollow, s.degrees, _steepest[i], floor, noise, p);
        }
        s.soilDepth *= 1f - 0.45f * s.raised.washed * (1f - s.raised.clay); rich = Mathf.Min(1f, rich + 0.15f * s.raised.clay); holds = Mathf.Lerp(holds, 0.95f, s.raised.clay);
        s.moisture = SiteRules.Moisture(rain, near, s.hollow, s.degrees, holds, s.soilDepth); s.richness = SiteRules.Richness(rich, s.moisture, s.mean, floor, volcanism) * (1f - s.grounds[SiteGround.Ice]);
        return s;
    }
}
