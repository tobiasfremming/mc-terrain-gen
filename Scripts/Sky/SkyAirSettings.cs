using System;
using UnityEngine;

// SkySettings: air between the camera and the world, god rays, the clouds' shadow, halo and rainbow (Scripts/Sky/SkyAir.cs). Constants of the look are the
// prototype's (Common.glsl).
[Serializable]
public class SkyAirSettings
{
    public bool enabled = true;

    [Header("Haze")]
    [Tooltip("How much more air there is than in reality. 1 = physical: a mountain 3 km away is hardly paler. A world of 1.5 km that should look large needs about 8.")]
    [Range(0f, 30f)] public float hazeDistanceScale = 1f;
    [Tooltip("TERRAIN_HAZE_GAIN: share of the haze's light on things it does not hide yet. Where it hides them it is always the sky.")]
    [Range(0f, 1.5f)] public float hazeGain = 0.70f;
    [Tooltip("Let the world dissolve into the sky before it ends.")]
    public bool fadeWorldEdge = true;
    [Tooltip("m from the camera to the end of the world. 0: from the chunk manager's rings.")]
    [Min(0f)] public float worldEnd;

    [Header("God rays")]
    public bool rays = true;
    [Range(0f, 2f)] public float rayStrength = 1f;
    [Tooltip("Extra light in air that is partly in shadow.")]
    [Range(0f, 1f)] public float beamLift = 0.12f;
    [Tooltip("Stronger shafts toward the sun than there are in reality.")]
    [Range(0f, 1f)] public float shaftContrast;
    [Range(4f, 200f)] public float rayDistanceKm = 90f;
    [Tooltip("Moonbeams; 0 = none.")]
    [Range(0f, 5f)] public float moonGain = 1f;
    [Tooltip("Samples along a ray; every 4 x 4 pixels share theirs, so 12 are 192.")]
    [Range(6, 32)] public int raySteps = 12;

    [Header("Ground fog")]
    [Tooltip("How thick the fog is where the weather has some. 1: sight of about 90 m in the thickest. 0 = none, and no cost.")]
    [Range(0f, 2f)] public float fogAmount = 1f;
    [Tooltip("How high it stands in the valleys: x the weather's 30 to 180 m. Where the hills are low it is lower by itself, so that they look out of it.")]
    [Range(0.2f, 3f)] public float fogHeight = 1f;
    [Tooltip("How fast it drifts and changes shape. 1: with the wind, at most 2.5 m/s. 0 = it stands still.")]
    [Range(0f, 3f)] public float fogDrift = 1f;

    [Header("Dust storms")]
    [Tooltip("How thick the dust is where the weather has some (WindSettings: Dust storms say how often). 1: sight of some 20 m in the worst. 0 = none, and no cost.")]
    [Range(0f, 2f)] public float dustAmount = 1f;
    [Tooltip("Most steps along a ray through the storm. Fewer are cheaper; the heads of the wall get coarser.")]
    [Range(24, 96)] public int dustSteps = 64;

    [Header("Beams between leaves")]
    [Tooltip("Light of the sun or the moon in the air under trees, where their shadow breaks it into beams. 0 = none, and no cost; the fog then has its own coarser shafts.")]
    [Range(0f, 3f)] public float leafRays = 1f;
    [Tooltip("How much more there is in damp air: high humidity, after rain, near fog. 0 = the same faint haze always.")]
    [Range(0f, 3f)] public float leafDamp = 1f;
    [Tooltip("How far from the camera, m. Never farther than the scene's shadows (50).")]
    [Range(10f, 150f)] public float leafReach = 50f;

    [Header("Glare")]
    [Tooltip("Glow and fine rays round the sun as the eye sees them, as far as clouds, fog, leaves and hills let it through; much fainter round the moon. 0 = none, and no cost.")]
    [Range(0f, 2f)] public float sunGlare = 1f;

    [Header("Shadow of the clouds")]
    [Tooltip("TERRAIN_CLOUD_SHADOWS: how much of the sunlight or moonlight a cloud takes from the ground; 0 = no shadows and no cost.")]
    [Range(0f, 1f)] public float cloudShadows = 0.85f;

    [Header("Under a closed cover")]
    [Tooltip("How much of its colour the sky loses under a closed cover: at 0 it is the blue of the air below the clouds.")]
    [Range(0f, 1f)] public float coverGrey = 0.75f;
    [Tooltip("Darker and lighter parts in the base of the cover, which is one even light without.")]
    [Range(0f, 1f)] public float coverStructure = 0.6f;

    [Header("Light in ice and drops")]
    public bool optics = true;
    [Range(0f, 3f)] public float halo = 1f, sunDogs = 1f, corona = 1f, rainbow = 1f, moon = 1f;
    [Tooltip("Micrometres: smaller drops make a wider corona.")]
    [Range(2f, 25f)] public float dropRadius = 8f;
    [Range(0f, 0.45f)] public float dropSpread = 0.10f;
    [Tooltip("The dark band between the two rainbows.")]
    [Range(0f, 1f)] public float alexanderBand = 0.32f;
}
