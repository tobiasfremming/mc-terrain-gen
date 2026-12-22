using System;
using UnityEngine;

// SkySettings: clouds. Defaults are the prototype's; heights in km.
[Serializable]
public class SkyCloudSettings
{
    public enum Kind { Custom, Cumulus, Stratocumulus, Stratus, Altocumulus, Cirrus, Cumulonimbus, Altostratus, Cirrocumulus, Cirrostratus, Nimbostratus }
    public enum Weather { Off, Regional, WarmFront, ColdFront, Convective }

    [Serializable]
    public class Layer
    {
        public Kind kind;
        [Range(0f, 1f)] public float coverage;
        [Range(0f, 4f)] public float density;
        [Tooltip("Size of the shapes. Changing it (or the kind) while it plays makes the layer jump.")]
        [Range(0.15f, 4f)] public float scale = 1f;
        [Tooltip("Base and thickness of the kind in nature, higher near the equator. Not for Custom.")]
        public bool autoHeight = true;
        [Min(0.05f)] public float baseKm = 1.6f;
        [Min(0.1f)] public float thicknessKm = 3.2f;
        [Tooltip("Compass direction the shapes are drawn out along, degrees. The wind can blow another way.")]
        [Range(0f, 360f)] public float heading = 70f;
        [Tooltip("Drift along the heading, km/s, while no weather drives the layer.")]
        public float wind = 0.025f;
    }

    public bool enabled = true;

    [Header("Layers (while no weather drives them)")]
    public Layer low = new Layer { kind = Kind.Custom, coverage = 0.25f, density = 1.25f, scale = 0.75f };
    public Layer high = new Layer { kind = Kind.Cirrus, coverage = 0.24f, density = 0.44f, scale = 1.1f, baseKm = 7f, thicknessKm = 1.1f, heading = 100f, wind = 0.035f };
    public Layer third = new Layer { kind = Kind.Altocumulus, coverage = 0f, density = 0.85f, scale = 0.95f, baseKm = 3.8f, thicknessKm = 1f, heading = 40f, wind = 0.02f };

    [Header("Shape")]
    [Range(0f, 1.5f)] public float billow = 0.75f;
    [Range(0f, 1.5f)] public float erosion = 0.65f;
    [Range(0f, 1.5f)] public float detail = 0.72f;
    [Range(0f, 1.5f)] public float turbulence = 0.48f;
    [Range(0f, 1f)] public float topVariation = 0.72f;

    [Header("Light")]
    [Range(0f, 2f)] public float lightGain = 0.82f;
    [Range(0f, 1f)] public float silver = 0.8f;
    [Range(0f, 1f)] public float glow = 0.72f;
    [Range(0f, 2f)] public float skyLight = 0.85f;

    [Header("Clouds come and go")]
    [Range(0f, 1f)] public float lifeAmount = 0.42f;
    [Tooltip("Seconds of the world's clock in which a cloud grows, dissolves and comes again. The original's time-lapse used 48: there a lone cloud blinks.")]
    [Min(3f)] public float lifePeriod = 360f;
    [Min(8f)] public float lifeScaleKm = 48f;
    [Range(0f, 1f)] public float lifeGrowth = 0.72f;
    [Range(0f, 1f)] public float lifeErosion = 0.7f;

    [Header("The prototype's own regional weather")]
    public Weather weather = Weather.Off;
    [Range(0f, 1f)] public float weatherStrength = 0.88f;
    [Range(0f, 1f)] public float humidity = 0.56f;
    [Range(0f, 1f)] public float instability = 0.45f;
    [Min(30f)] public float mapSizeKm = 180f;
    public float seed = 3f;
    [Range(0f, 360f)] public float weatherHeading = 90f;
    [Tooltip("km/s")] public float weatherSpeed = 0.12f;
    [Tooltip("km ahead of the world's origin at the start")] public float frontDistance = 12f;
    [Min(5f)] public float frontWidth = 24f;
    [Range(0f, 1f)] public float frontStrength = 0.85f;

    [Header("Speed")]
    [Tooltip("Samples along a ray at most, a third more with three layers. Fewer is faster and noisier.")]
    [Range(24, 100)] public int steps = 48;
    [Tooltip("Frames in which the clouds' shadow volume is made anew.")]
    [Range(8, 240)] public int shadowFrames = 96;
    [Tooltip("Every pixel, every frame, nothing cached: 10 to 50 times slower. Only to compare with.")]
    public bool reference;

    public Layer this[int i] => i == 0 ? low : i == 1 ? high : third;
}
