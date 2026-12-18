using System;
using UnityEngine;

// Climate for terrain MATERIALS (terrain material stack plan, Task 4): snow,
// moss and dust are driven by temperature and humidity, never by biome
// identity. Today the climate is biome-weighted (each Biome carries a sea-level
// temperature and a humidity); later a world climate map (latitude, altitude,
// humidity, hydrothermal areas) plugs in HERE and in MC_ClimateAt (HLSL) --
// the only two places that compute it.

// Which texture layers a biome's style uses for its rock, scree and ground.
[Serializable]
public class BiomeLayerSet
{
    public TerrainLayerId rock = TerrainLayerId.Granite;
    public TerrainLayerId scree = TerrainLayerId.Scree;
    public TerrainLayerId ground = TerrainLayerId.Turf;
}

[Serializable]
public class BiomeClimate
{
    [Tooltip("Degrees C at sea level (the world's edge height).")]
    public float temperature = 15f;
    [Range(0f, 1f)] public float humidity = 0.5f;
}

[Serializable]
public class TerrainClimateSettings
{
    [Tooltip("Degrees C lost per metre of altitude. Game-scale relief, not Earth's 0.0065.")]
    public float lapseRate = 0.04f;
    [Tooltip("Degrees C colder at the poles than at the equator (planet mode only).")]
    public float latitudeRange = 0f;
    [Tooltip("Degrees C over which snow fades in around freezing.")]
    public float snowSoftness = 1.5f;
    [Tooltip("Moss colour (sRGB) on humid, shaded rock and in wet gullies.")]
    public Color mossColor = new Color(0.24f, 0.32f, 0.12f);
}

public static class TerrainClimate
{
    // Temperature at an altitude above sea level and a latitude (0 equator,
    // 1 pole). The CPU twin of MC_ClimateAt.
    public static float TemperatureAt(BiomeClimate c, float altitudeAboveSea, float latitude01, TerrainClimateSettings s)
    {
        if (c == null) c = new BiomeClimate();
        if (s == null) s = new TerrainClimateSettings();
        return c.temperature - s.lapseRate * altitudeAboveSea - s.latitudeRange * latitude01;
    }

    // Altitude above sea level where the temperature crosses 0 C (at the
    // equator). +infinity for a zero lapse rate with a warm biome.
    public static float FreezingAltitude(BiomeClimate c, TerrainClimateSettings s)
    {
        if (c == null) c = new BiomeClimate();
        if (s == null) s = new TerrainClimateSettings();
        if (Mathf.Abs(s.lapseRate) < 1e-9f) return c.temperature > 0f ? float.PositiveInfinity : float.NegativeInfinity;
        return c.temperature / s.lapseRate;
    }
}
