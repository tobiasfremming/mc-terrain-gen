using UnityEngine;

// The wind field's tuning (Scripts/Wind/WIND.md). Shared by every WindField user: grass now, trees, water and the gust
// particles later. Units are metres, seconds and m/s.
[CreateAssetMenu(fileName = "WindSettings", menuName = "Marching Cubes/Wind Settings")]
public class WindSettings : ScriptableObject
{
    [Header("Global vector")]
    [Tooltip("World direction the wind blows toward (y ignored). TODO(world-domain): WorldDomainSimulator.Wind at the target's map uv replaces this.")]
    public Vector3 globalDirection = new Vector3(1f, 0f, 0.3f);
    [Tooltip("m/s. Grass leans from the absolute local speed (leanMaxDeg, leanU0), so 4 m/s is a light breeze (~15 deg).")]
    public float globalSpeed = 4f;

    [Header("Texture (camera-centred, snapped to texels)")]
    public int resolution = 128;
    [Tooltip("m covered by the wind texture.")]
    public float extent = 160f;
    [Tooltip("Interaction (trample, impulses) texture: finer and smaller than the wind's, so a 1 m trample is resolved.")]
    public int interactResolution = 256;
    public float interactExtent = 64f;

    [Header("Pressure noise (World Domain Buffer C formula on a living field)")]
    [Tooltip("m. The large gust scale (first pressure octave).")]
    public float pressureScaleLarge = 60f;
    [Tooltip("m. The small gust scale (second pressure octave, half weight).")]
    public float pressureScaleSmall = 12f;
    [Tooltip("How fast the pressure field changes shape (noise units per second), on top of drifting with the wind.")]
    public float pressureEvolve = 0.15f;
    [Tooltip("World Domain's 0.4: wind = -grad p x this.")]
    public float pressureGain = 0.4f;
    [Tooltip("Coriolis turn: + rot90(grad p) x this. World Domain uses sin(latitude) x 2; one constant here.")]
    public float coriolis = 0.35f;

    [Header("Gust vorticles")]
    public float gustSpawnPerSecond = 0.6f;
    [Tooltip("m, random range.")]
    public Vector2 gustRadius = new Vector2(6f, 18f);
    [Tooltip("m/s at the gust's centre, random range.")]
    public Vector2 gustStrength = new Vector2(3f, 7f);
    public int seed = 1;

    [Header("Grass response (lean, spring, bob, flutter)")]
    [Tooltip("Degrees. The lean strong wind saturates at: lean = leanMaxDeg x (1 - exp(-U^2 / leanU0^2)), U the local wind speed.")]
    public float leanMaxDeg = 65f;
    [Tooltip("m/s. The speed scale of the lean: 2 m/s leans 4 deg, 4 m/s 14 deg, 8 m/s 41 deg, 12 m/s 58 deg (at 65 / 8). Also the speed the bob amplitude saturates at.")]
    public float leanU0 = 8f;
    [Tooltip("Hz. Natural frequency of the grass spring (wind lean + trample, interaction texture): gusts overshoot and settle at about this rate.")]
    public float responseHz = 1.2f;
    [Tooltip("Damping ratio of the grass spring (< 1 underdamped: 0.35 overshoots a step by ~31 %).")]
    public float responseDamping = 0.35f;
    [Tooltip("Hz. Per-vertex bob along the blade's facing, +-20 % per blade.")]
    public float bobHz = 2.2f;
    [Tooltip("Blade heights. Bob amplitude in calm air.")]
    public float bobAmp = 0.02f;
    [Tooltip("Blade heights. Extra bob amplitude x saturate(U / leanU0).")]
    public float bobWindAmp = 0.06f;
    [Tooltip("Hz. Flutter (sideways, with a twist of the facing), +-30 % per blade.")]
    public float flutterHz = 4.5f;
    [Tooltip("Blade heights. Flutter amplitude outside gusts.")]
    public float flutterAmp = 0.015f;
    [Tooltip("Blade heights. Extra flutter amplitude x the gust channel (wind texture b, 0..1).")]
    public float flutterGustAmp = 0.05f;
    [Tooltip("Radians of facing twist per blade height of flutter, x t^2 toward the tip (4: ~0.26 rad at full gust).")]
    public float flutterTwist = 4f;
    [Tooltip("m. Cell size of the per-blade fine wind noise (analytic, in the grass shader).")]
    public float fineNoiseScale = 1.5f;
    [Tooltip("The fine noise scrolls at this x the global wind velocity.")]
    public float fineNoiseSpeed = 3f;
    [Tooltip("Blade heights of extra push along the local wind at noise +-1, x saturate(U / leanU0) (none in calm air).")]
    public float fineNoiseAmp = 0.15f;

    [Header("Interaction (trample, impulses; the same spring)")]
    [Tooltip("Blade heights of push at the trample's centre (the old trample's 1.5).")]
    public float tramplePush = 1.5f;
    [Tooltip("Largest displacement, blade heights.")]
    public float maxDisplacement = 2.5f;

    public ComputeShader compute;

    [Header("Gust particles (WindGustParticles)")]
    [Tooltip("Shaders/Compute/WindParticles.compute")]
    public ComputeShader particleCompute;
    [Tooltip("Materials/WindParticle.mat (Shaders/WindParticle.shader); the component makes its leaf and streak copies.")]
    public Material particleMaterial;

    void OnValidate()
    {
        globalSpeed = Mathf.Max(0.01f, globalSpeed);
        resolution = Mathf.Clamp(resolution, 8, 1024);
        interactResolution = Mathf.Clamp(interactResolution, 8, 2048);
        extent = Mathf.Max(1f, extent);
        interactExtent = Mathf.Max(1f, interactExtent);
        pressureScaleLarge = Mathf.Max(0.01f, pressureScaleLarge);
        pressureScaleSmall = Mathf.Max(0.01f, pressureScaleSmall);
        gustSpawnPerSecond = Mathf.Max(0f, gustSpawnPerSecond);
        leanMaxDeg = Mathf.Clamp(leanMaxDeg, 0f, 85f);
        leanU0 = Mathf.Max(0.1f, leanU0);
        responseHz = Mathf.Clamp(responseHz, 0.05f, 10f);
        responseDamping = Mathf.Clamp(responseDamping, 0f, 4f);
        bobHz = Mathf.Max(0f, bobHz);
        bobAmp = Mathf.Max(0f, bobAmp);
        bobWindAmp = Mathf.Max(0f, bobWindAmp);
        flutterHz = Mathf.Max(0f, flutterHz);
        flutterAmp = Mathf.Max(0f, flutterAmp);
        flutterGustAmp = Mathf.Max(0f, flutterGustAmp);
        flutterTwist = Mathf.Max(0f, flutterTwist);
        fineNoiseScale = Mathf.Max(0.05f, fineNoiseScale);
        fineNoiseSpeed = Mathf.Max(0f, fineNoiseSpeed);
        fineNoiseAmp = Mathf.Max(0f, fineNoiseAmp);
        maxDisplacement = Mathf.Max(0.01f, maxDisplacement);
    }
}
