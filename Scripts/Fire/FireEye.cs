using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// How far the eye has opened to a fire, once a frame for all of them.
//   A flame is about a thousand times as bright as the ground a metre from it. A screen shows it only a few times as bright as white paper, so a lamp with just the light
//   of the flame in the picture leaves the ground black. At night the lamp gets what the picture took from the flame; by day next to nothing, as beside the sun.
public static class FireEye
{
    public const float Dark = 360f, Half = 0.05f;       // x the flame's own light in full darkness; the scene's light (on white) at which it is half of that
    // Light of the scene without the fires. Below 0: worked out from sun, sky and exposure. A cave by day must set it (0: dark).
    public static float sceneLight = -1f;
    public static float Exposure { get; private set; } = 1f;        // what the picture's own exposure multiplies everything by
    public static float Scene { get; private set; }
    static int s_frame = -1; static float s_eased = -1f; static readonly Vector3[] s_up = { Vector3.up, Vector3.forward, Vector3.back }; static readonly Color[] s_sky = new Color[3];

    // x light sent out: a small fire in the dark opens the eye further than a big one. sent: W/sr as shown.
    public static float Opens(float scene, float sent) => Dark / (1f + Mathf.Max(0f, scene) / Half) * Mathf.Pow(Mathf.Clamp(sent, 0.003f, 3f) / 0.33f, -0.25f);

    public static void Look()
    {
        if (s_frame == Time.frameCount) return; bool first = s_eased < 0f || Time.frameCount - s_frame > 30; s_frame = Time.frameCount;
        var stack = VolumeManager.instance.isInitialized ? VolumeManager.instance.stack : null; var c = stack?.GetComponent<ColorAdjustments>(); Exposure = c != null ? Mathf.Clamp(Mathf.Pow(2f, c.postExposure.value), 0.01f, 100f) : 1f;
        float now = (sceneLight >= 0f ? sceneLight : Around()) * Exposure; s_eased = first ? now : Mathf.Lerp(s_eased, now, 1f - Mathf.Exp(-Time.unscaledDeltaTime / 0.6f)); Scene = s_eased;
    }
    static float Around()
    {
        var sun = RenderSettings.sun; float l = 0f; if (sun != null && sun.isActiveAndEnabled) l = sun.intensity * Grey(sun.color.linear);
        switch (RenderSettings.ambientMode)
        {
            case AmbientMode.Flat: return l + Grey(RenderSettings.ambientLight.linear);
            case AmbientMode.Trilight: return l + (Grey(RenderSettings.ambientSkyColor.linear) + Grey(RenderSettings.ambientEquatorColor.linear)) * 0.5f;
            default: RenderSettings.ambientProbe.Evaluate(s_up, s_sky); return l + Mathf.Max(0f, (Grey(s_sky[0]) + Grey(s_sky[1]) + Grey(s_sky[2])) / 3f);
        }
    }
    static float Grey(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;
}
