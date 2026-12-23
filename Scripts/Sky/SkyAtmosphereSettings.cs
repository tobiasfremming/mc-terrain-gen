using System;
using UnityEngine;

public enum SkyAirProfile { Custom, Snow, Summer, Humid, Desert, Highland, Maritime, Urban }

// SkySettings: atmosphere, sun, moon, stars, exposure, clock (task B of docs/superpowers/plans/2026-12-22-sky-and-weather.md).
// Defaults are the prototype's (Common.glsl, PROFILE 2).
[Serializable]
public class SkyAtmosphereSettings
{
    public bool enabled = true;
    [Tooltip("Shaders/Sky/SkyAtmosphere.compute.")]
    public ComputeShader compute;
    [Tooltip("Shaders/Sky/SkyBackground.shader.")]
    public Shader background;

    [Header("Air")]
    [Tooltip("Amount of haze (HAZE).")]
    [Range(0f, 10f)] public float haze = 1.25f;
    [Tooltip("Height over which the haze thins out, km (HM).")]
    [Range(0.2f, 8f)] public float hazeHeight = 1.5f;
    [Tooltip("How much haze scatters forward: the glow round the sun (MIE_G).")]
    [Range(0f, 0.99f)] public float hazeForward = 0.82f;
    [Tooltip("Blue air (0.78: thin highland air).")]
    [Range(0.1f, 3f)] public float air = 1f;
    [Range(0f, 3f)] public float ozone = 1f;
    [Tooltip("The ground's colour, linear: light it throws back into the air, and what is seen below the horizon.")]
    public Vector3 groundAlbedo = new Vector3(0.12f, 0.13f, 0.10f);

    [Header("Sun and moon")]
    [Tooltip("How large the sun is drawn, times its real size (half a degree). Only what is seen: light, dusk and dawn stay as they are.")]
    [Range(1f, 10f)] public float sunSize = 3f;
    [Tooltip("How large the moon is drawn, times its real size (half a degree). From about 2 on its face shows.")]
    [Range(1f, 10f)] public float moonSize = 4f;

    [Header("Night")]
    [Range(0f, 8f)] public float starBrightness = 1f;
    [Range(0f, 3f)] public float starDensity = 1f;
    [Range(0f, 1f)] public float starTwinkle = 0.48f;
    [Tooltip("Meteors (SHOWER_RATE; 0 = none).")]
    [Range(0f, 4f)] public float meteorRate = 1f;

    [Header("Exposure (the eye)")]
    [Tooltip("Brightness of the sunlight at a clear noon, before dayOnScene; everything else follows. 1.4 as in WindLab.")]
    [Min(0f)] public float noonSun = 1.4f;
    [Tooltip("The eye's gain by day, added at dusk, added at night (meter()).")]
    public Vector3 gain = new Vector3(0.84f, 1.6f, 32f);
    [Tooltip("How fast the eye adapts, 1/s.")]
    [Range(0.05f, 20f)] public float adaptSpeed = 3f;

    [Header("Light on the scene")]
    [Tooltip("Share of the sun and sky light the scene's materials get by day. Their colours are lighter than real grass and rock, and the sky has the exposure: at 1 the grass burns out under the right sky. The prototype gives its own mountains 0.32 (TERRAIN_ROCK_GAIN).")]
    [Range(0f, 4f)] public float dayOnScene = 0.22f;
    [Tooltip("The same for the light of the sky by day: what the shade gets. More of it against the sun: softer shade.")]
    [Range(0f, 4f)] public float daySkyOnScene = 0.65f;
    [Tooltip("How much of its blue the sky's light on the land loses by day: the shade keeps the land's own muted colours.")]
    [Range(0f, 1f)] public float dayShadeNeutral = 0.4f;
    [Tooltip("How much colour the land's shade loses in the finished picture by day. The film curve makes dark colours stronger than they were painted.")]
    [Range(0f, 1f)] public float dayShadeMuted = 0.15f;
    [Tooltip("The same for the moon and the sky from sunset on: more than 1 keeps the ground readable.")]
    [Range(0f, 8f)] public float nightOnScene = 4f;
    [Tooltip("The eye hardly sees colour by moonlight: how much the dark land loses of it when the sun is well down. Lamps, glowing plants and lightning keep theirs; the sky is not touched.")]
    [Range(0f, 1f)] public float nightColourLoss = 0.7f;
    [Tooltip("Dims what is brighter than a dark tree by night, grass above all; trees stay as they are.")]
    [Range(0f, 1f)] public float nightLandDim = 0.35f;
    [Tooltip("The directional light follows the sun, at night the moon.")]
    public bool driveLight = true;
    [Tooltip("Light of a full moon overhead, linear, before exposure (the prototype's terrain).")]
    public Vector3 moonlight = new Vector3(0.00065f, 0.00094f, 0.00145f);
    public bool driveAmbient = true;
    [Tooltip("The scene has no bounced light of its own: a little over 1 stands in for it.")]
    [Range(0f, 3f)] public float ambientStrength = 1.6f;
    [Tooltip("While Unity's fog is on, it takes the colour of the sky at the horizon.")]
    public bool driveFogColor = true;
    [Tooltip("The sky in reflections: a small cubemap, one face a frame, only when the light has changed.")]
    public bool driveReflections = true;

    [Header("Clock without a WindSystem")]
    [Min(0.1f)] public float dayMinutes = 24f;
    [Min(1f)] public float yearDays = 48f;
    [Range(0f, 24f)] public float startHour = 11f;

    [Header("Place")]
    [Tooltip("Degrees north, where there is no world map to tell.")]
    [Range(-90f, 90f)] public float latitude = 59.9139f;
    [Tooltip("Degrees east and hours ahead of UTC: 0 and 0 put the sun highest at 12.")]
    [Range(-180f, 180f)] public float longitude = 0f;
    [Range(-14f, 14f)] public float utcOffset = 0f;

    // The prototype's air profiles (PROFILE 0..7).
    public void Apply(SkyAirProfile p)
    {
        int i = (int)p;
        haze = new[] { 4f, 0.32f, 1.25f, 3f, 5f, 0.22f, 2.4f, 4.6f }[i];
        hazeHeight = i == 0 ? 3f : 1.5f;
        hazeForward = i == 0 ? 0.99f : i == 4 ? 0.74f : 0.82f;
        air = i == 5 ? 0.78f : 1f;
        ozone = i == 1 ? 1.2f : 1f;
        groundAlbedo = i == 1 ? new Vector3(0.79f, 0.83f, 0.88f) : i == 4 ? new Vector3(0.41f, 0.28f, 0.15f) : new Vector3(0.12f, 0.13f, 0.10f);
    }
}
