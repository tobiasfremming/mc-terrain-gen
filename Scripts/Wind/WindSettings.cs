using UnityEngine;
using UnityEngine.Serialization;

// The wind field's tuning (Scripts/Wind/WIND.md). Shared by every WindField user: grass now, trees, water and the gust
// particles later. Units are metres, seconds and m/s.
[CreateAssetMenu(fileName = "WindSettings", menuName = "Marching Cubes/Wind Settings")]
public class WindSettings : ScriptableObject
{
    [Header("Global vector")]
    [Tooltip("World direction the wind blows toward (y ignored). TODO(world-domain): WorldDomainSimulator.Wind at the target's map uv replaces this.")]
    public Vector3 globalDirection = new Vector3(1f, 0f, 0.3f);
    [Tooltip("m/s. The base wind; the local speed varies with the pressure noise and the gusts (at 4 m/s: ~2.2 / 4.8 / 8.7 m/s at the 5th / 50th / 95th percentile, leaning ~5 / 20 / 45 deg).")]
    public float globalSpeed = 4f;

    [Header("Texture (camera-centred, snapped to texels)")]
    public int resolution = 128;
    [Tooltip("m covered by the wind texture.")]
    public float extent = 160f;
    [Tooltip("Interaction (trample, impulses) texture: finer and smaller than the wind's, so a 1 m trample is resolved.")]
    public int interactResolution = 256;
    public float interactExtent = 64f;

    [Header("Pressure noise (World Domain Buffer C formula on a living field, three layers)")]
    [Tooltip("m. The large layer (domain-warped by pressureWarp).")]
    public float pressureScaleLarge = 60f;
    [Tooltip("m. The mid layer.")]
    public float pressureScaleMid = 24f;
    [Tooltip("m. The small layer. Each layer is a 3-octave fBm; sub-octaves finer than 2.5 wind texels (3.1 m at 1.25 m texels) are dropped.")]
    public float pressureScaleSmall = 10f;
    [Tooltip("Weights of the large, mid and small layer's pressure gradient.")]
    public Vector3 pressureWeights = new Vector3(1f, 0.6f, 0.4f);
    [Tooltip("Each layer scrolls downwind at this x the global speed and evolves at this x pressureEvolve (small layers faster: chaos).")]
    public Vector3 pressureScroll = new Vector3(1f, 1.6f, 2.4f);
    [Tooltip("Domain warp of the large layer, noise units (x its scale): bends the pressure ridges so they are not blobs.")]
    public float pressureWarp = 0.3f;
    [Tooltip("How fast the pressure field changes shape (noise units per second, x pressureScroll per layer), on top of drifting with the wind.")]
    public float pressureEvolve = 0.15f;
    [Tooltip("Contrast: wind = -grad p x this (World Domain uses 0.4; 1 swings the direction and speed much more).")]
    public float pressureGain = 1f;
    [Tooltip("Coriolis turn: + rot90(grad p) x this. World Domain uses sin(latitude) x 2; one constant here.")]
    public float coriolis = 0.35f;
    [Tooltip("The noise wind is v / (1 + this x |v|) x globalSpeed: 0.5 lets it reach up to 2x the global speed, World Domain's 1 up to 1x.")]
    public float pressureSoftness = 0.5f;

    [Header("Gust layer (GoT: scrolled noise magnitude, fronts blowing through)")]
    [Tooltip("Wind x (1 + this x gust). 0.8: a full gust takes 4 m/s to 7.2 m/s, a lean of ~36 deg (at leanMaxDeg 65, leanU0 8).")]
    public float gustStrength = 0.8f;
    [Tooltip("Shifts the gust noise by (this - 0.5). 0.36: gust > 0.55 on ~17 % of the field, gust-free (< 0.05) on ~60 %; +-0.01 moves the > 0.55 share by ~2.5 points.")]
    public float gustCoverage = 0.36f;
    [Tooltip("Width of the smoothstep band on the gust noise (centre 0.57). Narrower = harder gust edges, calmer gaps; 0.5 is the soft first version.")]
    public float gustBand = 0.2f;
    [Tooltip("m. Size of the gusts across the wind (the coarse noise cell); the fine layer is 2.13x smaller.")]
    public float gustScale = 25f;
    [Tooltip("Gust cell length along the wind / across it. 0.5: bands across the wind (walls that travel, 12.5 m deep, 25 m wide cells); > 1 streaks along it.")]
    public float gustStretch = 0.5f;
    [Tooltip("Tail: distance of the two look-ahead taps, in along-wind cells (0.8 x 25 m x 0.5 = 10 m, 20 m). 0 = no tail.")]
    public float gustTail = 0.8f;
    [Tooltip("How fast the gust pattern changes shape (noise units per second), on top of scrolling with the wind. 0.02: a gust lives ~50 s, longer than it takes to cross the 160 m field at 4 m/s.")]
    public float gustEvolve = 0.02f;

    [Header("Gust fronts (only with a WindSystem in the scene): swells and lulls that carry the gusts")]
    [Tooltip("m. Width of a front across the wind; its depth is this x gustStretch (70 m: ~17 s to pass at 4 m/s).")]
    [Min(10f)] public float frontScale = 140f;
    [Tooltip("Wind x (1 - this) in a lull .. (1 + this) in a front. The layered wind's turbulence takes it from 0.7 to 1.3 of this.")]
    [Range(0f, 0.75f)] public float frontStrength = 0.5f;

    [Header("Vorticles (local events and particles; the gust layer carries the gusts)")]
    [Tooltip("Ambient straight-gust vorticles spawned upwind of the target, per second.")]
    [FormerlySerializedAs("gustSpawnPerSecond")]
    public float vorticleSpawnPerSecond = 0.1f;
    [Tooltip("m, random range.")]
    [FormerlySerializedAs("gustRadius")]
    public Vector2 vorticleRadius = new Vector2(6f, 18f);
    [Tooltip("m/s at the vorticle's centre, random range.")]
    public Vector2 vorticleStrength = new Vector2(3f, 7f);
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
    [Tooltip("Hz. Per-vertex bob along the blade's facing, +-20 % per blade.\nEach blade's value snaps to 1/256 Hz steps (seamless 256 s sway clock).")]
    public float bobHz = 2.2f;
    [Tooltip("Blade heights. Bob amplitude in calm air.")]
    public float bobAmp = 0.02f;
    [Tooltip("Blade heights. Extra bob amplitude x saturate(U / leanU0).")]
    public float bobWindAmp = 0.06f;
    [Tooltip("Hz. Flutter (sideways, with a twist of the facing), +-30 % per blade.\nEach blade's value snaps to 1/256 Hz steps (seamless 256 s sway clock).")]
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
    [Tooltip("Blade heights of extra push along the local wind at noise +-1, x the lean fraction 1 - exp(-U^2 / leanU0^2) (almost none in calm air).")]
    public float fineNoiseAmp = 0.15f;

    [Header("Interaction (trample, impulses; the same spring)")]
    [Tooltip("Blade heights of push at the trample's centre (the old trample's 1.5).")]
    public float tramplePush = 1.5f;
    [Tooltip("Largest displacement, blade heights.")]
    public float maxDisplacement = 2.5f;
    [Tooltip("s. A moving GrassBender's splat stretches back along its path by velocity x this (at most benderTrailMaxRadii radii): the motion trail.")]
    public float benderTrailSeconds = 0.25f;
    [Tooltip("The motion trail is at most this many bender radii long.")]
    public float benderTrailMaxRadii = 2f;
    [Tooltip("The splat's push at the trail's far end, as a share of the push at the bender (1 = no taper).")]
    public float benderTrailTaper = 0.5f;
    [Tooltip("A moving bender pushes harder: push x (1 + this x saturate(speed / benderSpeedRef)).")]
    public float benderSpeedBoost = 0.5f;
    [Tooltip("m/s. The speed at which a bender's trail boost and drag are full.")]
    public float benderSpeedRef = 4f;
    [Tooltip("Share of a bender's push along its motion, x saturate(speed / benderSpeedRef): blades are combed the way it moves.")]
    public float benderDrag = 0.4f;

    public ComputeShader compute;

    [Header("Round things (WIND.md, Fluid mode)")]
    [Tooltip("What a scene uses unless it says otherwise (WindField.mode).")]
    public WindMode mode = WindMode.Cheap;
    public WindFluidSettings fluid = new WindFluidSettings();
    [Tooltip("Shaders/Compute/WindFluid.compute")]
    public ComputeShader windFluidCompute;
    [Tooltip("Shaders/Compute/Fluid2D.compute")]
    public ComputeShader fluidCompute;

    [Header("Storms (WIND.md, Storms): only while the weather, or a sky set by hand, has one")]
    public WindStormSettings storm = new WindStormSettings();

    [Header("Gust particles (WindGustParticles)")]
    [Tooltip("Shaders/Compute/WindParticles.compute")]
    public ComputeShader particleCompute;
    [Tooltip("Materials/WindParticle.mat (Shaders/WindParticle.shader); the component makes its leaf and ribbon copies.")]
    public Material particleMaterial;

    void OnValidate()
    {
        globalSpeed = Mathf.Max(0.01f, globalSpeed);
        resolution = Mathf.Clamp(resolution, 8, 1024);
        interactResolution = Mathf.Clamp(interactResolution, 8, 2048);
        extent = Mathf.Max(1f, extent);
        interactExtent = Mathf.Max(1f, interactExtent);
        pressureScaleLarge = Mathf.Max(0.01f, pressureScaleLarge);
        pressureScaleMid = Mathf.Max(0.01f, pressureScaleMid);
        pressureScaleSmall = Mathf.Max(0.01f, pressureScaleSmall);
        pressureWeights = Vector3.Max(pressureWeights, Vector3.zero);
        pressureScroll = Vector3.Max(pressureScroll, Vector3.zero);
        pressureWarp = Mathf.Max(0f, pressureWarp);
        pressureSoftness = Mathf.Max(0f, pressureSoftness);
        gustStrength = Mathf.Max(0f, gustStrength);
        gustCoverage = Mathf.Clamp01(gustCoverage);
        gustScale = Mathf.Max(0.5f, gustScale);
        gustStretch = Mathf.Max(0.1f, gustStretch);
        gustBand = Mathf.Clamp(gustBand, 0.02f, 1f);
        gustTail = Mathf.Max(0f, gustTail);
        gustEvolve = Mathf.Max(0f, gustEvolve);
        vorticleSpawnPerSecond = Mathf.Max(0f, vorticleSpawnPerSecond);
        leanMaxDeg = Mathf.Clamp(leanMaxDeg, 0f, 85f);
        leanU0 = Mathf.Max(0.1f, leanU0);
        responseHz = Mathf.Clamp(responseHz, 0.05f, 10f);
        responseDamping = Mathf.Clamp(responseDamping, 0f, 4f);
        benderTrailSeconds = Mathf.Max(0f, benderTrailSeconds);
        benderTrailMaxRadii = Mathf.Max(0f, benderTrailMaxRadii);
        benderTrailTaper = Mathf.Clamp01(benderTrailTaper);
        benderSpeedBoost = Mathf.Max(0f, benderSpeedBoost);
        benderSpeedRef = Mathf.Max(0.1f, benderSpeedRef);
        benderDrag = Mathf.Max(0f, benderDrag);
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
