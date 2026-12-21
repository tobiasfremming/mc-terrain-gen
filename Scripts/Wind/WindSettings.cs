using UnityEngine;

// The wind field's tuning (Scripts/Wind/WIND.md). Shared by every WindField user: grass now, trees, water and the gust
// particles later. Units are metres, seconds and m/s.
[CreateAssetMenu(fileName = "WindSettings", menuName = "Marching Cubes/Wind Settings")]
public class WindSettings : ScriptableObject
{
    [Header("Global vector")]
    [Tooltip("World direction the wind blows toward (y ignored). TODO(world-domain): WorldDomainSimulator.Wind at the target's map uv replaces this.")]
    public Vector3 globalDirection = new Vector3(1f, 0f, 0.3f);
    [Tooltip("m/s. Also the speed grass normalises by: wind / globalSpeed is the blade's lean before the soft clamp.")]
    public float globalSpeed = 4f;
    [Tooltip("Blade-height lean per unit of global wind speed: grass tip push = wind / globalSpeed x this, then the soft clamp. 0.4 keeps the old system's lean (0.45 at full gust).")]
    public float grassLeanPerGlobal = 0.4f;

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

    [Header("Interaction spring")]
    public float springK = 40f;
    public float springDamping = 6f;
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
        springK = Mathf.Max(0f, springK);
        springDamping = Mathf.Max(0f, springDamping);
        maxDisplacement = Mathf.Max(0.01f, maxDisplacement);
    }
}
