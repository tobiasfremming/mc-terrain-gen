// CPU copy of the settled World Domain maps (WorldDomainSimulator.ReadBack), sampled by map uv (0..1, y = north).
// Sampling matches the GPU's linear/clamp filtering of the Shadertoy buffers. Channel meanings: WORLD_DOMAIN.md.
using System;
using UnityEngine;

public struct WorldDomainSample
{
    // Buffer A
    public float height;              // 0..~1.1, ocean below seaLevel
    public float volcanism;           // 0..1
    public float rawPressure;         // 0..1
    // Buffer B
    public float slope;               // 0..1 (1 - exp(-0.35 |grad|))
    public float relief;              // 0..1 local height std-dev, ruggedness
    public float coastDistance;       // 0..1 of maxCoastDistance, on either side of the coast
    public float pressure;            // 0..1 smoothed (drives the wind)
    // Buffer C
    public Vector2 wind;              // -1..1 map-space velocity, |wind| < 1
    public float flow;                // flow accumulation (runoff-weighted share of map area draining here)
    public float filledElevation;     // drainage surface (height with depressions filled); 2 = unresolved
    public int downstreamDir;         // -1 none, else D8 index (0 = +x, counter-clockwise)
    public float sediment;            // transported sediment
    public float deposition;          // sediment dropped here
    public float lakeDepth;           // filled - height on land
    // Buffer D
    public float temperature;         // 0..1
    public float precipitation;       // 0..1 final
    public float vapor;               // 0..1 atmospheric moisture
    public float precipitationDifference; // -1 drier .. +1 wetter than the baseline belts
    // derived
    public float moistureAvailability;    // precipitation / (precipitation + evaporative demand(temperature))
    public bool isOcean;
}

[Serializable]
public sealed class WorldDomainMaps
{
    public int width, height, hydroWidth, hydroHeight, frames;
    public float seaLevel;
    public Vector4[] world, terrain, climate;
    public Vector2[] wind, hydro0, hydro1, hydro2;

    static void Bilinear(Vector2 uv, int w, int h, out int x0, out int y0, out int x1, out int y1, out float fx, out float fy)
    {
        float x = Mathf.Clamp01(uv.x) * w - 0.5f, y = Mathf.Clamp01(uv.y) * h - 0.5f;
        x0 = Mathf.FloorToInt(x); y0 = Mathf.FloorToInt(y);
        fx = x - x0; fy = y - y0;
        x1 = Mathf.Clamp(x0 + 1, 0, w - 1); y1 = Mathf.Clamp(y0 + 1, 0, h - 1);
        x0 = Mathf.Clamp(x0, 0, w - 1); y0 = Mathf.Clamp(y0, 0, h - 1);
    }

    static Vector4 Sample(Vector4[] a, int w, int h, Vector2 uv)
    {
        Bilinear(uv, w, h, out int x0, out int y0, out int x1, out int y1, out float fx, out float fy);
        var b = Vector4.Lerp(a[y0 * w + x0], a[y0 * w + x1], fx);
        var t = Vector4.Lerp(a[y1 * w + x0], a[y1 * w + x1], fx);
        return Vector4.Lerp(b, t, fy);
    }

    static Vector2 Sample(Vector2[] a, int w, int h, Vector2 uv)
    {
        Bilinear(uv, w, h, out int x0, out int y0, out int x1, out int y1, out float fx, out float fy);
        var b = Vector2.Lerp(a[y0 * w + x0], a[y0 * w + x1], fx);
        var t = Vector2.Lerp(a[y1 * w + x0], a[y1 * w + x1], fx);
        return Vector2.Lerp(b, t, fy);
    }

    public WorldDomainSample Sample(Vector2 uv)
    {
        var s = new WorldDomainSample();
        var a = Sample(world, width, height, uv);
        var b = Sample(terrain, width, height, uv);
        var d = Sample(climate, width, height, uv);
        s.height = a.x; s.volcanism = a.y; s.rawPressure = a.z;
        s.slope = b.x; s.relief = b.y; s.coastDistance = b.z; s.pressure = b.w;
        s.wind = Sample(wind, width, height, uv);
        s.temperature = d.x; s.precipitation = d.y; s.vapor = d.z; s.precipitationDifference = d.w * 2f - 1f;
        s.moistureAvailability = s.precipitation / Mathf.Max(1e-6f, s.precipitation + Mathf.Lerp(0.20f, 0.6f, s.temperature));
        s.isOcean = s.height < seaLevel;

        var h0 = Sample(hydro0, hydroWidth, hydroHeight, uv);
        var h1 = Sample(hydro1, hydroWidth, hydroHeight, uv);
        var h2 = Sample(hydro2, hydroWidth, hydroHeight, uv);
        s.flow = h0.x; s.filledElevation = h0.y; s.sediment = h1.y; s.deposition = h2.x; s.lakeDepth = h2.y;
        int cx = Mathf.Clamp((int)(uv.x * hydroWidth), 0, hydroWidth - 1);
        int cy = Mathf.Clamp((int)(uv.y * hydroHeight), 0, hydroHeight - 1);
        s.downstreamDir = Mathf.RoundToInt(hydro1[cy * hydroWidth + cx].x * 8f) - 1;   // discrete: nearest cell
        return s;
    }
}
