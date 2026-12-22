using System;
using UnityEngine;

// Moisture carried by the world wind: the one part of the wind with memory. Steps with the clock, starts from the settled World Domain
// vapour and drifts back to it, picks up water over sea, loses it in storms. Trees and climate never read it.
// (Semi-Lagrangian transport as in World Domain's Buffer D, after David A. Roberts, https://davidar.io/post/sim-glsl.)
public sealed class WindMoisture
{
    readonly WindModel model;
    readonly float[] settled, sea;
    float[] now, next;
    double time = double.NaN;

    public WindMoisture(WindModel m)
    {
        model = m;
        int w = m.world.w, h = m.world.h;
        settled = new float[w * h]; sea = new float[w * h];
        for (int j = 0; j < h; j++)
            for (int i = 0; i < w; i++)
            {
                var uv = new Vector2((i + 0.5f) / w, (j + 0.5f) / h);
                settled[j * w + i] = m.map.Bilinear(m.map.vapour, uv);
                sea[j * w + i] = m.map.Bilinear(m.map.elevation, uv) < m.map.seaLevel ? 1f : 0f;
            }
        now = (float[])settled.Clone(); next = new float[w * h];
    }

    // Advances to s.time and gives s its own copy. A jump (backwards, or more than two crossings) starts over from the climate.
    public void Advance(WindWorldState s)
    {
        double cross = model.p.stormCrossMinutes * 60.0, dt = s.time - time;
        if (double.IsNaN(dt) || dt < 0.0 || dt > 2.0 * cross) { Array.Copy(settled, now, now.Length); dt = 0.0; }
        time = s.time;
        if (dt > 0.0)
        {
            int w = s.w, h = s.h;
            // moisture keeps pace with the storms: a 10 m/s wind crosses a storm radius in stormCrossMinutes
            float perSecond = model.p.stormRadius * h / (float)cross / 10f;
            int steps = Mathf.Clamp((int)Math.Ceiling(dt / (0.05 * cross)), 1, 40);
            float step = (float)(dt / steps), relax = 1f - Mathf.Exp(-step / (float)(3.0 * cross)), gain = 1f - Mathf.Exp(-step / (float)cross);
            for (int k = 0; k < steps; k++)
            {
                for (int j = 0; j < h; j++)
                    for (int i = 0; i < w; i++)
                    {
                        int c = j * w + i;
                        Vector2 v = s.wind[c] * (perSecond * step);
                        float a = WindMapData.Bilinear(now, w, h, new Vector2((i + 0.5f - v.x) / w, (j + 0.5f - v.y) / h));
                        a += (settled[c] - a) * relax;
                        a += (1f - a) * sea[c] * gain * 0.5f;
                        a -= a * s.storm[c] * gain * 0.6f;
                        next[c] = Mathf.Clamp01(a);
                    }
                (now, next) = (next, now);
            }
        }
        s.moisture ??= new float[now.Length];
        Array.Copy(now, s.moisture, now.Length);
    }
}
