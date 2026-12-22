using System;
using UnityEngine;

// The aurora's settings (SkyAurora.cs). Defaults are the prototype's constants (AURORA_* in Common.glsl).
[Serializable]
public class SkyAuroraSettings
{
    // PerNight: each night gets its form from its activity. The rest are the prototype's; Automatic goes from arcs to curtains with kp.
    // The overhead corona only shows within a few degrees of the oval, so no night picks it by itself.
    public enum Form { PerNight = -1, Automatic = 0, QuietArcs = 1, Curtains = 2, Diffuse = 3, Substorm = 4, SpiralFolds = 5, OverheadCorona = 6 }

    public bool enabled = true;
    public Form form = Form.PerNight;
    [Tooltip("Which nights are stormy.")] public int seed = 7;

    [Header("By hand (lab)")]
    [Tooltip("Use the activity below instead of the night's own.")] public bool overrideActivity;
    [Range(0f, 1f)] public float activity = 0.2f;
    [Tooltip("Planetary index 0..9; below 0: from the activity.")] public float kp = -1f;

    [Header("Look")]
    [Min(0f)] public float speed = 1.65f;
    [Range(0f, 2f)] public float turbulence = 0.65f;
    [Range(0f, 1f)] public float pulsation = 0.62f;
    [Range(0f, 1f)] public float softness = 0.68f;
    [Range(0f, 1f)] public float patchiness = 0.72f;
    [Min(0f)] public float gain = 1f;
    [Min(0f)] public float diffuseGain = 0.68f, stormGain = 0.70f;
    [Tooltip("Range of visibility (km); 0 = no limit.")] [Min(0f)] public float distanceKm = 900f;
    [Range(0f, 1f)] public float fadeDepth = 0.90f;
    [Min(0.1f)] public float fadePeriod = 12f;
    [Tooltip("Its light on the land.")] public bool ground = true;

    [Header("Place")]
    [Tooltip("Longitude (deg east) that places the magnetic pole. At 18.96 magnetic latitude is about latitude - 2 at the oval, in the north and in the south.")]
    public float longitude = 18.96f;

    [Header("Cost")]
    [Tooltip("Steps of the march. The prototype took 100; the difference at 28 is a little grain.")] [Range(16, 100)] public int steps = 28;
    [Tooltip("Not drawn below this share of a normal aurora's brightness.")] [Range(0f, 0.2f)] public float threshold = 0.01f;
}
