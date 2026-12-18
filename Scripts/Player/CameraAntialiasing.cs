using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

// Anti-aliasing defaults for every camera the project creates or configures (2026-12-17, the grass / fur / far
// foliage / Frost sparkle: sub-pixel blades, strands and leaves plus sub-pixel shading detail, with no temporal AA).
//
//   view cameras    (the player camera, the lab scenes' cameras, SampleScene's Main Camera): TAA, High quality,
//                   with its prerequisites on the camera: MSAA and dynamic resolution off, post-processing on (URP
//                   silently skips TAA otherwise). The pipeline asset
//                   (PC_RPAsset) already has MSAA off and the renderer is Forward+, which supports TAA; URP turns its
//                   motion-vector pass on by itself for a TAA camera.
//   helper cameras  (the water's planar reflection, render harnesses, anything with a target texture): NO TAA. They
//                   render once per request with no history to accumulate, and the jitter would only blur and
//                   shimmer what they draw.
//
// Where it is applied: the lab scene builders (SampleSceneCopy.CopyRoots -> ConfigureViewCameras), PlayerBootstrap,
// WaterSystem's reflection camera, and at runtime every loaded scene's MainCamera-tagged camera that still has
// no anti-aliasing at all (an explicit FXAA / SMAA choice on a camera is kept).
//
// Bloom: a runtime global volume (priority 1000) overrides only Bloom.clamp, so one very bright HDR pixel (a sun
// glint on a sub-pixel blade) cannot flash a bloom blob for a frame. Everything else comes from the scene's own
// volume; with no bloom in the scene it does nothing. (The cleaner home is SampleSceneProfile's Bloom.clamp in the
// main project, which this submodule does not own.)
public static class CameraAntialiasing
{
    // Set false before a scene loads to keep scene cameras and bloom exactly as authored.
    public static bool autoApply = true;

    public const float BloomClamp = 10f;

    const string kBloomClampName = "Bloom Clamp (anti-sparkle)";
    static GameObject _bloomClamp;

    // A camera that renders the game view: TAA (High), MSAA off. keepExplicitChoice: leave a camera that already
    // has FXAA, SMAA or TAA alone (only None is upgraded).
    public static void ConfigureMain(Camera cam, bool keepExplicitChoice = false)
    {
        if (cam == null) return;
        var data = cam.GetUniversalAdditionalCameraData();
        if (keepExplicitChoice && data.antialiasing != AntialiasingMode.None) return;
        // URP runs TAA only with post-processing on, MSAA off and no dynamic resolution (UniversalCameraData.IsTemporalAAEnabled)
        cam.allowMSAA = false;
        cam.allowDynamicResolution = false;
        data.renderPostProcessing = true;
        if (data.antialiasing != AntialiasingMode.TemporalAntiAliasing)
        {
            data.antialiasing = AntialiasingMode.TemporalAntiAliasing;
            data.taaSettings.quality = TemporalAAQuality.High;
        }
    }

    // A camera that renders on request into a texture (reflection, bake, test harness): no anti-aliasing.
    public static void ConfigureHelper(Camera cam)
    {
        if (cam == null) return;
        var data = cam.GetUniversalAdditionalCameraData();
        data.antialiasing = AntialiasingMode.None;
    }

    // Every camera under `root`: a view camera (no target texture) gets ConfigureMain, one with a target texture
    // ConfigureHelper. Used by the lab scene builders on the copied Player.
    public static void ConfigureViewCameras(GameObject root)
    {
        if (root == null) return;
        foreach (var cam in root.GetComponentsInChildren<Camera>(true))
        {
            if (cam.targetTexture == null) ConfigureMain(cam);
            else ConfigureHelper(cam);
        }
    }

    public static bool IsTemporal(Camera cam) =>
        cam != null && cam.TryGetComponent(out UniversalAdditionalCameraData d) && d.antialiasing == AntialiasingMode.TemporalAntiAliasing;

    // No anti-aliasing (a missing additional-camera-data component counts: URP's default is None).
    public static bool IsNone(Camera cam) =>
        cam != null && (!cam.TryGetComponent(out UniversalAdditionalCameraData d) || d.antialiasing == AntialiasingMode.None);

    // --- runtime: every scene that loads --------------------------------------------------------------------

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        SceneManager.sceneLoaded -= OnSceneLoaded;   // domain reload may be off: never twice
        SceneManager.sceneLoaded += OnSceneLoaded;
        ApplyToLoadedScenes();
    }

    static void OnSceneLoaded(Scene scene, LoadSceneMode mode) => ApplyToLoadedScenes();

    static void ApplyToLoadedScenes()
    {
        if (!autoApply) return;
        foreach (var cam in Object.FindObjectsByType<Camera>(FindObjectsInactive.Exclude, FindObjectsSortMode.None))
            if (cam.CompareTag("MainCamera") && cam.targetTexture == null && cam.cameraType == CameraType.Game)
                ConfigureMain(cam, keepExplicitChoice: true);
        EnsureBloomClamp();
    }

    static void EnsureBloomClamp()
    {
        if (_bloomClamp != null) return;
        _bloomClamp = new GameObject(kBloomClampName);
        Object.DontDestroyOnLoad(_bloomClamp);
        var volume = _bloomClamp.AddComponent<Volume>();
        volume.isGlobal = true;
        volume.priority = 1000f;
        volume.weight = 1f;
        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        profile.name = kBloomClampName;
        profile.hideFlags = HideFlags.DontSave;
        var bloom = profile.Add<Bloom>(false);
        bloom.clamp.Override(BloomClamp);
        volume.sharedProfile = profile;
    }
}
