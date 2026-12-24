using System;
using UnityEngine;

// Which contributions are switched on (the Wind Maps window and WindLab toggle them to compare).
[Flags]
public enum WindTerms
{
    None = 0,
    TerrainFlow = 1,   // the solved flow over and round terrain
    Shelter = 2,
    Valley = 4,
    Coast = 8,
    Slope = 16,
    Roughness = 32,
    Updraft = 64,
    Turbulence = 128,
    Season = 256,
    Weather = 512,
    Eddies = 1024,     // the live highs, lows and gusts of the region and local levels
    All = 2047,
}

// Every tunable of the layered wind, plain data (the worker thread reads a clone). Asset: WindSystemSettings.
// Units: metres, seconds, m/s. Design: docs/superpowers/specs/2026-12-22-layered-wind-system-design.md.
[Serializable]
public class WindParams
{
    [Header("Map size")]
    [Tooltip("Pole to pole, km. Winds stay in m/s at any size; storms scale with the map and keep the same rhythm.")]
    [Min(1f)] public float mapHeightKm = 314f;
    [Tooltip("Metres per unit of World Domain height (land relief is about 0.3 units, so 10000 gives ~3 km mountains).")]
    [Min(1f)] public float elevationMetresPerUnit = 10000f;
    [Tooltip("Scale mountain heights with the map size (relative to 314 km). Off: a smaller map has the same mountains, steeper.")]
    public bool scaleElevationWithMap = false;

    [Header("Clock")]
    [Min(1f)] public float dayMinutes = 24f;
    [Min(1f)] public float yearDays = 48f;

    [Header("World wind (pressure)")]
    [Tooltip("World Domain Buffer C raw velocity to m/s, high above the ground.")]
    public float metresPerSecondPerUnit = 10f;
    [Tooltip("Soft ceiling of the world wind, m/s.")]
    public float maxWorldWind = 30f;
    public float pressureForce = 0.4f;
    public float coriolisStrength = 2f;
    [Tooltip("Swing of the land/sea pressure contrast over the year (pressure units).")]
    public float seasonStrength = 0.10f;

    [Header("Weather (moving highs and lows)")]
    public int seed = 1;
    [Range(0, 64)] public int stormSlots = 24;
    [Tooltip("Storm radius as a share of the map height.")]
    public float stormRadius = 0.11f;
    [Tooltip("Pressure depth of a full-grown system (World Domain pressure units, 0..1).")]
    public float stormDepth = 0.2f;
    [Tooltip("Minutes a system takes to travel its own radius.")]
    [Min(0.1f)] public float stormCrossMinutes = 12f;
    [Tooltip("Life of a system, in radii travelled.")]
    public float stormLifeRadii = 6f;
    [Tooltip("Typical storm wind at mid latitudes, m/s: only used for the long-term wind trees react to.")]
    public float climateStormWind = 8f;

    [Header("Dust storms (only over dry, bare ground)")]
    [Tooltip("Wind aloft that starts to raise dust, m/s. Lower: wide blows come more often (WEATHER.md has the table).")]
    [Min(1f)] public float dustWind = 11f;
    [Tooltip("How much dust the gust of a thunderstorm raises (haboobs). 0: none. Thunder itself stays as it is.")]
    [Range(0f, 2f)] public float haboobs = 1f;
    [Tooltip("The most the cold air that runs out from under a thunderstorm adds to the wind near the ground, m/s. Nothing without thunder. 0: off.")]
    [Range(0f, 15f)] public float stormGust = 7f;

    [Header("Live levels (each level's own highs, lows and gusts, drifting with the wind)")]
    [Tooltip("Metres across one high or low: region (32 km map), local (4 km map).")]
    public Vector2 eddySize = new Vector2(3000f, 380f);
    [Tooltip("How strongly a level's own pressure bends the wind it is given: region, local. 0 = the level only follows the one above.")]
    public Vector2 eddyStrength = new Vector2(0.6f, 0.8f);

    [Header("Terrain response")]
    [Tooltip("Region cell, m (tiles are 128 cells).")]
    [Min(1f)] public float regionCell = 250f;
    [Tooltip("Local cell, m (tiles are 128 cells).")]
    [Min(1f)] public float localCell = 32f;
    [Tooltip("Depth of the air layer each scale squeezes over its terrain, m: world, region, local.")]
    public Vector3 layerDepth = new Vector3(3500f, 1500f, 400f);
    [Tooltip("Thinnest the layer gets over high ground, share of its depth. Lower = mountains block more.")]
    [Range(0.1f, 1f)] public float minLayer = 0.3f;
    [Tooltip("Most the terrain can speed the wind up in one layer / over all layers.")]
    public float layerSpeedUp = 1.8f, totalSpeedUp = 2.5f;
    [Range(0f, 1f)] public float shelterStrength = 1f;
    [Tooltip("Least wind left at full shelter, over all layers.")]
    [Range(0f, 1f)] public float shelterFloor = 0.2f;
    [Tooltip("Upwind slope (rise / run) where shelter starts and where it is full.")]
    public Vector2 shelterSlope = new Vector2(0.08f, 0.6f);
    [Tooltip("How much of the wind across a valley is turned away (the solve already turns it too).")]
    [Range(0f, 1f)] public float valleyStrength = 0.6f;
    [Tooltip("Share of the speed a valley-crossing wind keeps.")]
    [Range(0f, 1f)] public float valleyKeep = 0.6f;

    [Header("Small ground (every wind near the ground, local layer)")]
    [Tooltip("How much more wind ridges and windward slopes get, and how much less closed hollows and lee slopes. 0: off.")]
    [Range(0f, 10f)] public float reliefWind = 5f;
    [Tooltip("Least and most of the wind a hollow or a ridge can make of it.")]
    public Vector2 reliefRange = new Vector2(0.4f, 1.6f);
    [Tooltip("The most a ridge adds, m/s: storms are strong enough.")]
    [Min(0f)] public float reliefMost = 6f;

    [Header("Heat")]
    [Tooltip("Strongest sea / land breeze, m/s.")]
    public float coastWind = 4f;
    [Tooltip("Reach of the breeze either side of the coast, m.")]
    public float coastRange = 12000f;
    [Tooltip("Strongest upslope (day) / downslope (night) wind, m/s.")]
    public float slopeWind = 3.5f;
    [Tooltip("Heat winds fade as the wind passes this speed, m/s.")]
    public float heatFadeWind = 7f;
    [Tooltip("Hour the land starts heating faster than it cools. After sunrise: the ground lags the sun.")]
    public float heatingStartHour = 8.5f;

    [Header("Near the ground")]
    [Tooltip("Share of the wind left near the ground over sea, bare land, and wet wooded land.")]
    public Vector3 groundWind = new Vector3(0.75f, 0.55f, 0.36f);
    [Tooltip("Heights over which ground drag, local terrain and region terrain fade out, m.")]
    public Vector3 influenceHeights = new Vector3(120f, 300f, 800f);
    [Tooltip("Updraft limit, m/s.")]
    public float maxUpdraft = 6f;
    [Range(0f, 2f)] public float turbulenceStrength = 1f;

    [Header("Update")]
    [Tooltip("Seconds between updates of the layers (interpolated in between).")]
    [Range(0.1f, 5f)] public float tickSeconds = 1f;
    [Tooltip("Baked tiles kept per layer.")]
    [Range(9, 256)] public int maxTiles = 64;

    public float MapHeightM => Mathf.Max(1f, mapHeightKm) * 1000f;
    public float ElevationScale => scaleElevationWithMap ? elevationMetresPerUnit * mapHeightKm / 314f : elevationMetresPerUnit;
    public double DaySeconds => Math.Max(1.0, dayMinutes * 60.0);
    public WindParams Clone() => (WindParams)MemberwiseClone();
}
