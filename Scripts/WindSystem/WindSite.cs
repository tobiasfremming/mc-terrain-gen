using System;
using UnityEngine;

// Finds places worth standing in: hilly temperate land for the lab, and gentle ground in a terrain field.
public static class WindSite
{
    // Map metres of a place given as a share of the map (0..1 east, north), so it survives another map size. (0, 0): a hilly place is chosen.
    public static Vector2 Place(Vector2 share, WindParams wind, WindMapData map)
    {
        if (share == Vector2.zero) return HillyLand(new WindModel(map, wind));
        var f = new WorldMapFrame(wind.MapHeightM, map.Aspect);
        return new Vector2((float)(share.x * f.WidthM), (float)(share.y * f.HeightM));
    }

    // Map metres of a breezy, non-coastal spot at mid latitude with hills round it but gentle ground (of the map) underfoot, where grass can
    // stand. Falls back to the highest land.
    public static Vector2 HillyLand(WindModel m)
    {
        Vector2 best = default, high = default; float bestScore = 0f, highest = float.MinValue;
        double w = m.frame.WidthM, h = m.frame.HeightM, d = h * 0.013;
        var s = m.NewState(); var windy = new float[m.world.w * m.world.h];
        for (int k = 0; k < 8; k++)
        {
            m.world.Evaluate((k + 0.5) / 8.0 * m.p.yearDays * m.p.DaySeconds, s);
            for (int c = 0; c < windy.Length; c++) windy[c] += s.wind[c].magnitude / 8f;
        }
        for (int j = 0; j < 60; j++)
            for (int i = 0; i < 100; i++)
            {
                double x = (0.08 + 0.84 * i / 100.0) * w, z = (0.6 + 0.25 * j / 60.0) * h;
                float e = m.MapElevation(x, z);
                if (e > highest) { highest = e; high = new Vector2((float)x, (float)z); }
                if (e < 80f || e > 1200f || m.CoastDistance(x, z) < h * 0.01) continue;
                float score = Mathf.Abs(m.MapElevation(x + d, z) - m.MapElevation(x - d, z)) + Mathf.Abs(m.MapElevation(x, z + d) - m.MapElevation(x, z - d));
                score *= Mathf.Clamp(WindMapData.Bilinear(windy, m.world.w, m.world.h, m.frame.UV(x, z)) - 5f, 0.5f, 12f);
                float under = MapSlope(m, x, z) / 0.1f;
                score /= 1f + under * under * under * under;
                if (score > bestScore) { bestScore = score; best = new Vector2((float)x, (float)z); }
            }
        return bestScore > 0f ? best : high;
    }

    // Rise / run of the map's own elevation across a grass field.
    public static float MapSlope(WindModel m, double x, double z)
    {
        const double d = 100.0;
        float gx = m.MapElevation(x + d, z) - m.MapElevation(x - d, z), gz = m.MapElevation(x, z + d) - m.MapElevation(x, z - d);
        return Mathf.Sqrt(gx * gx + gz * gz) / (float)(2.0 * d);
    }

    // The offset, spiralling out from 0, whose surroundings (radius m) are the flattest: worst slope at most maxSlope, else the best found.
    public static Vector2 GentleOffset(Func<float, float, float> height, float radius, float maxSlope)
    {
        Vector2 best = default; float bestSlope = float.MaxValue;
        for (int k = 0; k < 400; k++)
        {
            float a = k * 2.39996323f, r = Mathf.Sqrt(k) * radius * 1.2f;
            var o = new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r);
            float slope = 0f, s = radius / 7f;
            for (int j = -7; j <= 7 && slope < bestSlope; j++)
                for (int i = -7; i <= 7; i++)
                {
                    float y = height(o.x + i * s, o.y + j * s);
                    slope = Mathf.Max(slope, Mathf.Abs(height(o.x + (i + 1) * s, o.y + j * s) - y) / s, Mathf.Abs(height(o.x + i * s, o.y + (j + 1) * s) - y) / s);
                }
            if (slope < bestSlope) { bestSlope = slope; best = o; }
            if (slope <= maxSlope) break;
        }
        return best;
    }
}
