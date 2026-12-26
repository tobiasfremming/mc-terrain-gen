using System;
using UnityEngine;

// SkySettings: weather (Scripts/Sky/SkyWeather.cs): which clouds stand where, rain and snow, lightning. The WindSystem's highs, lows, moisture and mountains
// drive it; the fields under "Without a WindSystem" are what a scene without one gets. Constants of the look are the prototype's (Common.glsl).
[Serializable]
public class SkyWeatherSettings
{
    public bool enabled = true;

    [Header("Clouds from the weather")]
    [Tooltip("km across the weather round the camera (at most two thirds of the wind's map).")]
    [Range(40f, 400f)] public float areaKm = 200f;
    [Tooltip("Wetter (+) or drier (-) than the world says, everywhere.")]
    [Range(-0.5f, 0.5f)] public float moistureBias;
    [Tooltip("How strongly air rising against a mountain makes cloud, and sinking behind it clears the sky.")]
    [Range(0f, 2f)] public float mountainEffect = 1f;
    [Tooltip("x coverage, y density of every layer.")]
    public Vector2 cloudGain = Vector2.one;
    [Tooltip("Seconds a cloud layer takes to fade out before another kind takes its place, and to fade in again.")]
    [Range(1f, 60f)] public float changeSeconds = 12f;
    [Tooltip("The clouds drift this much faster than the wind blows.")]
    [Range(0f, 20f)] public float driftGain = 1f;
    [Tooltip("How much a full cover of cloud dims and greys the light the sky gives the land.")]
    [Range(0f, 1f)] public float overcastDims = 0.75f;
    [Tooltip("Seconds a layer's drift takes to follow the wind.")]
    [Range(0.5f, 60f)] public float windEase = 8f;
    [Tooltip("The wind above the mountains grows by this share per km, and turns by veer degrees per km (right in the north): layers slide over each other.")]
    [Range(0f, 0.3f)] public float shearPerKm = 0.09f;
    [Range(0f, 10f)] public float veerPerKm = 3f;

    [Header("Rain and snow")]
    public bool precipitation = true;
    [Tooltip("PRECIP_STRENGTH, PRECIP_COVERAGE, PRECIP_EVAPORATION of the prototype.")]
    [Range(0f, 3f)] public float strength = 1f;
    [Range(0f, 1f)] public float readiness = 0.72f;
    [Range(0f, 1f)] public float evaporation = 0.35f;
    [Tooltip("km: how far rain from high, dry layers gets before it is gone.")]
    public float virgaKm = 1.8f;
    [Tooltip("km a second the curtains stream down.")]
    public float fallSpeed = 0.006f;
    [Range(0f, 1f)] public float snowPatchiness = 0.90f;
    public float snowFlurryScale = 1f;
    [Tooltip("Added to the world's temperature, deg C.")]
    [Range(-30f, 30f)] public float warmer;

    [Header("Drops and flakes round the camera")]
    [Range(0, 32768)] public int drops = 14000;
    [Tooltip("Times 2.75: two fifths are flakes seen one by one, the rest sheets of some ten each, as far as 30 m. Beyond that a veil hides the distance.")]
    [Range(0, 32768)] public int flakes = 14000;
    [Tooltip("More single flakes within 12 m of the camera, of many sizes. They start at a snowfall of 0.05; in light snow they fall slowly.")]
    [Range(0, 32768)] public int nearFlakes = 22000;
    [Range(0f, 2f)] public float dropOpacity = 1f;
    [Tooltip("Half the width of the box they fill, m.")]
    [Range(6f, 30f)] public float reach = 15f;
    [Tooltip("In a dust storm the same box holds sand: grains that fly past in gusts and hop over the ground (a fifth of the particles are sheets of some twenty fine ones; twice this many in the worst storm, fewer in a weaker one), and puffs torn off crests and stones.")]
    [Range(0, 100000)] public int sandGrains = 60000;
    [Range(0, 600)] public int sandPuffs = 200;
    [Range(0.5f, 3f)] public float sandSize = 1f;
    [Tooltip("What keeps the rain off: roofs, rock over a cave.")]
    public LayerMask shelter = ~0;

    [Header("Wet ground and things")]
    [Tooltip("How wet rain makes everything, 0 off.")]
    [Range(0f, 1f)] public float wetness = 1f;
    [Tooltip("How much darker wet soil, bark and stone get.")]
    [Range(0f, 1.5f)] public float wetDarkening = 0.9f;
    [Tooltip("How strongly the film of water mirrors the sky.")]
    [Range(0f, 2f)] public float wetGloss = 0.6f;
    [Tooltip("Shallow puddles on flat ground after a while of rain, 0 none.")]
    [Range(0f, 1f)] public float puddles = 0.35f;

    [Header("Lightning")]
    public bool lightning = true;
    [Range(0f, 3f)] public float lightningIntensity = 1f;
    [Tooltip("Seconds on the world's clock between strikes when a storm is at its strongest.")]
    [Min(1f)] public float lightningInterval = 9f;
    [Range(0.018f, 0.1f)] public float flashDuration = 0.045f;
    [Tooltip("Seconds the channel can be seen: it strikes once or twice more, weaker, and glows out. The land and the clouds are lit by the short flashes only.")]
    [Range(0.2f, 1f)] public float boltSeconds = 0.55f;
    [Tooltip("Share of the strikes to the ground that come down 15 to 150 m from the camera while the storm is over it. 0 none.")]
    [Range(0f, 1f)] public float nearStrikes = 0.125f;
    public float cloudGlow = 1.1f, airGlow = 1f, boltBrightness = 1f, wideFlash = 1.25f;
    [Tooltip("For people whom flashes harm: a slow, weak swell of light in the cloud instead of a flash, no light on the scene, no flicker.")]
    public bool reducedFlashes;
    [Tooltip("Strikes light the ground for a moment (through the ambient light: no second light, no other shader variants).")]
    public bool lightScene = true;

    [Header("Without a WindSystem")]
    [Tooltip("-1: the layers of the cloud settings, as they are there. 0 clear .. 1 overcast.")]
    [Range(-1f, 1f)] public float cloudiness = -1f;
    [Range(0f, 1f)] public float storminess;
    [Tooltip("m/s, east and north.")]
    public Vector2 wind = new Vector2(8f, 3f);

    public enum Choice { World, Clear, Cloudy, Rain, Storm, Snow, Fog, Dust }
    [Header("By hand (labs)")]
    [Tooltip("World: the world's own weather. Anything else sets cover, thunder, rain, snow, fog and dust together; the values below only adjust it.")]
    public Choice choice = Choice.World;
    [Tooltip("-1: as chosen. 0 clear .. 1 overcast. Rain, snow and storms keep the cloud they need.")]
    [Range(-1f, 1f)] public float overrideCoverage = -1f;
    [Range(-1f, 1f)] public float overrideStorm = -1f;
    [Tooltip("-1: as chosen. 0..1: this much.")]
    [Range(-1f, 1f)] public float overrideRain = -1f;
    [Range(-1f, 1f)] public float overrideSnow = -1f;
    [Range(-1f, 1f)] public float overrideFog = -1f;
    [Tooltip("-1: as chosen. A storm of dust or sand; its wall comes from 2.5 km away.")]
    [Range(-1f, 1f)] public float overrideDust = -1f;
    [Tooltip("-1: as chosen. A snowstorm, the way the storm of sand is one. If both are set, the one that blows already stays.")]
    [Range(-1f, 1f)] public float overrideBlizzard = -1f;
}
