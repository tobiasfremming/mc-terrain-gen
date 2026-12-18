using UnityEngine;

// The recipe of one rock family (one per biome). RockMeshBuilder turns (style, seed) into a mesh:
// plane cuts give the flat fracture faces, chips take the corners off, strata step the sides,
// rounding and noise soften it. Tune the assets in Config/Rocks/Styles; the builder reads these only.
[CreateAssetMenu(menuName = "Marching Cubes/Rock Style", fileName = "RockStyle")]
public class RockStyle : ScriptableObject
{
    [Header("Fracture")]
    [Min(0)] public int cutsMin = 5;
    [Min(0)] public int cutsMax = 7;
    [Min(0)] public int chipsMin = 2;
    [Min(0)] public int chipsMax = 2;
    [Tooltip("Cut normals snap to the six axes, jittered by orthoJitterDeg (Blocky).")]
    public bool orthogonalCuts = false;
    [Range(0f, 45f)] public float orthoJitterDeg = 20f;

    [Header("Softening")]
    [Min(0)] public int roundingPasses = 1;
    public float noiseAmp = 0.04f;
    public float noiseFreq = 2.2f;

    [Header("Shape")]
    [Tooltip("1 = none. Stretches the rock along one horizontal axis.")]
    [Min(1f)] public float elongation = 1f;
    [Tooltip("Axis from the seed (wind direction); off = along x.")]
    public bool elongationAxisHashed = false;
    [Tooltip("Flattens the rock along up by this fraction (0.5 = half height).")]
    [Range(0f, 0.9f)] public float upFlatten = 0f;
    [Tooltip("Fraction of the rock's height that is cut flat at the bottom.")]
    [Range(0f, 0.5f)] public float baseFlatten = 0.18f;

    [Header("Strata")]
    [Tooltip("Bands along up (0 = off). The count is hashed between strataSteps and strataStepsMax.")]
    [Min(0)] public int strataSteps = 0;
    [Min(0)] public int strataStepsMax = 0;
    [Tooltip("Largest inward step of a band, as a fraction of the radius (each band takes 35-100 % of it).")]
    [Range(0f, 0.3f)] public float strataInset = 0f;
}
