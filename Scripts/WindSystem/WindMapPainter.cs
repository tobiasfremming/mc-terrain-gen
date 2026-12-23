using System;
using UnityEngine;

public enum WindMapView { Speed, Pressure, Storms, Moisture, Elevation, Turbulence, Shelter, Valleys, Updraft, Roughness, StrongWind, TreeSuitability,
    Weather, Temperature, Humidity, Instability, Fronts, Cover, Rain, Thunder, Fog, SnowDepth, Dust, StormGust }

// Asks the worker to paint its grid too (Result.pixels). scale 0: no picture.
public struct WindMapPaint
{
    public int scale;              // pixels per cell
    public WindMapView view;
    public int arrowSpacing;       // pixels; 0: no arrows
    public float arrowFull;        // m/s of a full-length arrow
    public float maxWind, softness;
}

// Draws wind grids into a pixel buffer (row 0 = south): the Wind Maps window and WindLab's map.
public static class WindMapPainter
{
    static readonly Color[] kWind = { C(0x20, 0x2A, 0x4C), C(0x2B, 0x6C, 0x8F), C(0x3F, 0xA6, 0x8A), C(0xC7, 0xD3, 0x5B), C(0xF0, 0x8A, 0x3C), C(0xC8, 0x2E, 0x3A) };
    static readonly Color[] kGrey = { C(0x18, 0x1C, 0x24), C(0xE8, 0xE6, 0xDC) };
    static readonly Color[] kLand = { C(0x3E, 0x6B, 0x45), C(0x9A, 0x9A, 0x5C), C(0x8C, 0x6A, 0x4A), C(0xF2, 0xF2, 0xF2) };
    static readonly Color[] kSigned = { C(0x2E, 0x5E, 0xA8), C(0xEC, 0xEC, 0xE6), C(0xB8, 0x3A, 0x32) };
    static readonly Color[] kTrees = { C(0xB4, 0x6A, 0x3C), C(0xD8, 0xC8, 0x7A), C(0x2F, 0x7A, 0x3C) };
    static readonly Color[] kHeat = { C(0x5A, 0x2E, 0x8C), C(0x2E, 0x5E, 0xC8), C(0x58, 0xB8, 0xD8), C(0x5A, 0xB0, 0x5A), C(0xF0, 0xD0, 0x50), C(0xE0, 0x70, 0x30), C(0xA8, 0x20, 0x20) };
    static readonly Color[] kWater = { C(0x1C, 0x22, 0x2C), C(0x2A, 0x5C, 0xA8), C(0x6A, 0xC8, 0xF0) };
    static readonly Color[] kThunder = { C(0x1C, 0x1C, 0x24), C(0xA8, 0x30, 0x28), C(0xFF, 0xE0, 0x70) };
    static readonly Color[] kFog = { C(0x1C, 0x1E, 0x26), C(0xC0, 0xA8, 0xDC) };
    static readonly Color[] kDust = { C(0x1E, 0x1C, 0x1A), C(0x8A, 0x5A, 0x2C), C(0xF0, 0xC0, 0x70) };
    static readonly Color kSea = C(0x27, 0x45, 0x66);

    static Color C(int r, int g, int b) => new Color(r / 255f, g / 255f, b / 255f, 1f);

    static Color Ramp(Color[] c, float t)
    {
        t = Mathf.Clamp01(t) * (c.Length - 1);
        int i = Mathf.Min((int)t, c.Length - 2);
        return Color.LerpUnclamped(c[i], c[i + 1], t - i);
    }

    // Legend: the value range a view's colours span, and its unit.
    public static (float lo, float hi, string unit) Range(WindMapView v, WindLayer layer) => v switch
    {
        WindMapView.Speed => (0f, layer == WindLayer.World ? 20f : 15f, "m/s"),
        WindMapView.Pressure => layer == WindLayer.World ? (0.1f, 0.9f, "low to high") : (-0.8f, 0.8f, "this level's own lows and highs"),
        WindMapView.Elevation => (0f, 3000f, "m"),
        WindMapView.Updraft => (-4f, 4f, "m/s"),
        WindMapView.StrongWind => (0f, 25f, "m/s"),
        WindMapView.Roughness => (0f, 1f, "bare to wooded"),
        WindMapView.Temperature => (-30f, 36f, "deg C at sea level"),
        WindMapView.Fronts => (-1f, 1f, "cold front, warm front"),
        WindMapView.SnowDepth => (0f, 100f, "cm"),
        WindMapView.Weather => (0f, 1f, "white cloud, blue rain, cyan snowfall, red thunder, violet fog, white ground snow, orange dust"),
        _ => (0f, 1f, ""),
    };

    public static Color LegendColor(WindMapView v, float t) => v switch
    {
        WindMapView.Speed or WindMapView.StrongWind => Ramp(kWind, t),
        WindMapView.Pressure or WindMapView.Updraft or WindMapView.Fronts => Ramp(kSigned, t),
        WindMapView.Temperature => Ramp(kHeat, t),
        WindMapView.Rain or WindMapView.Humidity => Ramp(kWater, t),
        WindMapView.Thunder or WindMapView.Instability => Ramp(kThunder, t),
        WindMapView.Fog => Ramp(kFog, t),
        WindMapView.Dust => Ramp(kDust, t),
        WindMapView.Elevation => Ramp(kLand, t),
        WindMapView.TreeSuitability => Ramp(kTrees, t),
        _ => Ramp(kGrey, t),
    };

    public static float Value(WindMapView v, in WindSample s, Vector2 longTerm, float maxWind, float softness) => v switch
    {
        WindMapView.Speed => s.Speed,
        WindMapView.Pressure => s.pressure,
        WindMapView.Storms => s.storm,
        WindMapView.Moisture => s.moisture,
        WindMapView.Elevation => s.ground,
        WindMapView.Turbulence => s.turbulence,
        WindMapView.Shelter => s.shelter,
        WindMapView.Valleys => s.valley.magnitude,
        WindMapView.Updraft => s.velocity.y,
        WindMapView.Roughness => s.roughness,
        WindMapView.StrongWind => longTerm.x,
        _ => WindModel.Suitability(longTerm.x, maxWind, softness),
    };

    static float[] Field(WindMapView v, WeatherMap m) => v switch
    {
        WindMapView.Temperature => m.temperature, WindMapView.Humidity => m.humidity, WindMapView.Instability => m.instability, WindMapView.Fronts => m.front, WindMapView.Cover => m.cover,
        WindMapView.Rain => m.rain, WindMapView.Thunder => m.thunder, WindMapView.Fog => m.fog, WindMapView.SnowDepth => m.snow, WindMapView.Dust => m.dust, WindMapView.StormGust => m.gust, _ => null,
    };

    // What a satellite and a rain radar would show together.
    static Color Weather(WeatherMap m, in WeatherMap.Spot p, in WindSample s)
    {
        Color c = s.roughness < -0.5f ? kSea : Ramp(kLand, s.ground / 3000f);
        c = Color.LerpUnclamped(c, new Color(0.92f, 0.95f, 1f), 0.8f * Mathf.Clamp01(m.Read(m.snow, p) / 15f));
        c = Color.LerpUnclamped(c, new Color(0.80f, 0.82f, 0.85f), 0.85f * WeatherRules.Smooth(0.2f, 0.85f, m.Read(m.cover, p)));
        c = Color.LerpUnclamped(c, new Color(0.72f, 0.60f, 0.86f), 0.8f * m.Read(m.fog, p));
        c = Color.LerpUnclamped(c, new Color(0.86f, 0.52f, 0.20f), 0.9f * WeatherRules.Smooth(0.03f, 0.6f, m.Read(m.dust, p)));
        float share = WeatherRules.SnowShare(m.Read(m.temperature, p) - 0.0065f * Mathf.Max(0f, s.ground));
        c = Color.LerpUnclamped(c, Color.LerpUnclamped(new Color(0.10f, 0.32f, 0.85f), new Color(0.35f, 0.82f, 0.95f), share), Mathf.Clamp01(1.3f * m.Read(m.rain, p)));
        return Color.LerpUnclamped(c, new Color(0.92f, 0.15f, 0.10f), m.Read(m.thunder, p));
    }

    // One grid cell = scale x scale pixels, colours interpolated; hills shaded, coasts drawn. dst: nx*scale x nz*scale.
    public static void Paint(WindWorker.Result r, WindMapView view, int scale, Color32[] dst, float maxWind = 12f, float softness = 4f)
    {
        int nx = r.req.nx, nz = r.req.nz, w = nx * scale, h = nz * scale;
        var (lo, hi, _) = Range(view, r.req.layer);
        var cell = new Color[nx * nz];
        float shade = 1.1f / (float)Math.Max(1.0, r.req.cell) * (r.req.layer == WindLayer.World ? 6f : 1.5f);
        var weather = (r.req.given ?? r.state).weather; var field = weather != null ? Field(view, weather) : null;
        bool sea = view == WindMapView.Elevation || view == WindMapView.StrongWind || view == WindMapView.TreeSuitability || view == WindMapView.Roughness;
        for (int j = 0; j < nz; j++)
            for (int i = 0; i < nx; i++)
            {
                int c = j * nx + i;
                float v = view == WindMapView.Pressure && r.req.layer != WindLayer.World ? r.samples[c].ownPressure
                    : Value(view, r.samples[c], r.longTerm != null ? r.longTerm[c] : default, maxWind, softness);
                WeatherMap.Spot at = default;
                if (weather != null && (field != null || view == WindMapView.Weather)) at = weather.At(r.req.model.frame.UV(r.req.x0 + (i + 0.5) * r.req.cell, r.req.z0 + (j + 0.5) * r.req.cell));
                if (field != null) v = weather.Read(field, at);
                Color o = view == WindMapView.Weather ? weather != null ? Weather(weather, at, r.samples[c]) : kSea : sea && r.samples[c].roughness < -0.5f ? kSea : LegendColor(view, (v - lo) / (hi - lo));
                float gx = r.samples[j * nx + Math.Min(i + 1, nx - 1)].ground - r.samples[j * nx + Math.Max(i - 1, 0)].ground;
                float gz = r.samples[Math.Min(j + 1, nz - 1) * nx + i].ground - r.samples[Math.Max(j - 1, 0) * nx + i].ground;
                float light = Mathf.Clamp(1f + 0.35f * (float)Math.Tanh((gx - gz) * shade), 0.6f, 1.3f);   // lit from the north-west
                cell[c] = new Color(o.r * light, o.g * light, o.b * light, 1f);
            }
        for (int y = 0; y < h; y++)
        {
            float fz = Mathf.Clamp((y + 0.5f) / scale - 0.5f, 0f, nz - 1.001f); int j = (int)fz; float tz = fz - j;
            for (int x = 0; x < w; x++)
            {
                float fx = Mathf.Clamp((x + 0.5f) / scale - 0.5f, 0f, nx - 1.001f); int i = (int)fx; float tx = fx - i;
                int c = j * nx + i;
                Color o = Color.LerpUnclamped(Color.LerpUnclamped(cell[c], cell[c + 1], tx), Color.LerpUnclamped(cell[c + nx], cell[c + nx + 1], tx), tz);
                float ro = Mathf.Lerp(Mathf.Lerp(r.samples[c].roughness, r.samples[c + 1].roughness, tx), Mathf.Lerp(r.samples[c + nx].roughness, r.samples[c + nx + 1].roughness, tx), tz);
                float coast = Mathf.Clamp01(1f - Mathf.Abs(ro + 0.5f) * 6f);
                dst[y * w + x] = Pack(Color.LerpUnclamped(o, Color.white, 0.6f * coast));
            }
        }
    }

    static Color32 Pack(Color c) => new Color32((byte)(Mathf.Clamp01(c.r) * 255f), (byte)(Mathf.Clamp01(c.g) * 255f), (byte)(Mathf.Clamp01(c.b) * 255f), 255);

    // The horizontal wind at a pixel, m/s.
    public static Vector2 WindAt(WindWorker.Result r, int scale, float px, float py)
    {
        int nx = r.req.nx, nz = r.req.nz;
        float fx = Mathf.Clamp(px / scale - 0.5f, 0f, nx - 1.001f), fz = Mathf.Clamp(py / scale - 0.5f, 0f, nz - 1.001f);
        int i = (int)fx, j = (int)fz, c = j * nx + i; float tx = fx - i, tz = fz - j;
        return Vector2.LerpUnclamped(Vector2.LerpUnclamped(r.samples[c].Horizontal, r.samples[c + 1].Horizontal, tx),
                                     Vector2.LerpUnclamped(r.samples[c + nx].Horizontal, r.samples[c + nx + 1].Horizontal, tx), tz);
    }

    public static void Arrows(WindWorker.Result r, int scale, Color32[] dst, int spacing, float full)
    {
        int w = r.req.nx * scale, h = r.req.nz * scale;
        for (int y = spacing / 2; y < h; y += spacing)
            for (int x = spacing / 2; x < w; x += spacing)
            {
                Vector2 v = WindAt(r, scale, x, y);
                float s = v.magnitude;
                if (s < 0.15f) continue;
                Vector2 d = v / s; float len = spacing * Mathf.Lerp(0.25f, 0.9f, Mathf.Clamp01(s / full));
                Vector2 a = new Vector2(x, y) - d * len * 0.5f, b = a + d * len, side = new Vector2(-d.y, d.x) * len * 0.18f;
                Line(dst, w, h, a, b, Color.black, 0.75f);
                Line(dst, w, h, b, b - d * len * 0.32f + side, Color.black, 0.75f);
                Line(dst, w, h, b, b - d * len * 0.32f - side, Color.black, 0.75f);
            }
    }

    public static void Line(Color32[] dst, int w, int h, Vector2 a, Vector2 b, Color c, float alpha)
    {
        int n = Mathf.Max(1, (int)Mathf.Ceil(Mathf.Max(Mathf.Abs(b.x - a.x), Mathf.Abs(b.y - a.y))));
        for (int k = 0; k <= n; k++)
        {
            float t = (float)k / n;
            int x = (int)(a.x + (b.x - a.x) * t), y = (int)(a.y + (b.y - a.y) * t);
            if (x < 0 || y < 0 || x >= w || y >= h) continue;
            Color32 o = dst[y * w + x];
            dst[y * w + x] = new Color32((byte)(o.r + (c.r * 255f - o.r) * alpha), (byte)(o.g + (c.g * 255f - o.g) * alpha), (byte)(o.b + (c.b * 255f - o.b) * alpha), (byte)(o.a + (255 - o.a) * alpha));
        }
    }
}

// Streaks that drift with a wind grid: what makes a map read as moving air. dst: the picture's size.
public sealed class WindStreaks
{
    readonly Vector3[] parts;   // xy pixels, z life left
    readonly System.Random rng = new System.Random(3);

    public WindStreaks(int count) { parts = new Vector3[count]; }

    // pixelsPerMs: pixels per second of a 1 m/s wind.
    public void Draw(WindWorker.Result r, int scale, float dt, float pixelsPerMs, Color32[] dst, Color colour)
    {
        int w = r.req.nx * scale, h = r.req.nz * scale;
        for (int i = 0; i < parts.Length; i++)
        {
            var p = parts[i];
            if (p.z <= 0f || p.x < 0f || p.y < 0f || p.x >= w || p.y >= h) p = new Vector3((float)rng.NextDouble() * w, (float)rng.NextDouble() * h, 0.5f + 2.5f * (float)rng.NextDouble());
            Vector2 v = WindMapPainter.WindAt(r, scale, p.x, p.y) * pixelsPerMs;
            p.x += v.x * dt; p.y += v.y * dt; p.z -= dt;
            parts[i] = p;
            WindMapPainter.Line(dst, w, h, new Vector2(p.x, p.y) - v * 0.22f, p, colour, 0.55f * Mathf.Clamp01(p.z * 2f));
        }
    }
}
