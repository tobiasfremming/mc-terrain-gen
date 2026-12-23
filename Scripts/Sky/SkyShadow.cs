using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

// The clouds' shadow on the world, for every lit shader through Shaders/Sky/SkyShadow.hlsl: a texture of the light that comes through to a level plane
// at the camera's height, made anew each frame from the clouds' sun-depth volume (SkyShadow.compute). A lookup follows the light from a point to that
// plane. No keyword, so no variants to compile or to lose in a build. Owned and ticked by SkyAir; without a tick _SkyShadowOn is 0 and nothing is shaded.
public sealed class SkyShadow : IDisposable
{
    public const int Size = 512;
    public const float TexelKm = 0.064f;      // the volume has a texel of 0.45 km: at 0.064 a lookup is within 0.003 of it on average, and 16 km each way are covered
    // Below this height of the light (0.6 degrees) the shadow of a hill's top no longer moves away from it, or it would fly off to the horizon.
    const float LowestLight = 0.01f;

    static readonly int s_x = Shader.PropertyToID("_SkyShadowX"), s_y = Shader.PropertyToID("_SkyShadowY"), s_on = Shader.PropertyToID("_SkyShadowOn"), s_map = Shader.PropertyToID("_SkyShadowMap"),
        s_centre = Shader.PropertyToID("_SsCentre"), s_size = Shader.PropertyToID("_SsSize"), s_mapOut = Shader.PropertyToID("_SsMapOut"), s_meanOut = Shader.PropertyToID("_SsMeanOut"), s_mean = Shader.PropertyToID("_SsMean");

    readonly ComputeShader _cs;
    readonly int _kMean, _kMap;
    RenderTexture _map, _mean;
    bool _on;

    public SkyShadow(ComputeShader cs)
    {
        _cs = cs;
        if (cs != null) { _kMean = cs.FindKernel("CSMean"); _kMap = cs.FindKernel("CSMap"); }
        Clear();
    }

    // After the clouds' own tick. cloudLight: _SkyCloudLight, the direction their volume was made for; sceneLight: toward the light that shades the scene;
    // strength 0..1: SkyAirSettings.cloudShadows.
    public void Tick(in SkyFrame f, CommandBuffer cmd, SkyClouds clouds, Vector3 cloudLight, Vector3 sceneLight, float strength)
    {
        strength *= Same(sceneLight, cloudLight) * SkyWeather.Through;
        if (_cs == null || clouds == null || !clouds.Visible || strength <= 0f) { Off(); return; }
        float low = float.MaxValue, top = 0f;
        foreach (var l in clouds.Layers)
        {
            if (l.coverage <= 0f || l.density <= 0f) continue;
            low = Mathf.Min(low, l.baseKm); top = Mathf.Max(top, l.baseKm + l.thicknessKm);
        }
        if (top <= 0f) { Off(); return; }
        Textures();

        float plane = Mathf.Clamp(f.cameraKm, 0f, 0.5f * low);
        Project(cloudLight, f.camera, f.seaLevel + 1000f * plane, out Vector4 x, out Vector4 y, out Vector2 centre);
        cmd.SetComputeVectorParam(_cs, s_centre, new Vector4(centre.x, plane, centre.y, strength));
        cmd.SetComputeVectorParam(_cs, s_size, new Vector4(TexelKm, 0.5f * Size * TexelKm, 0f, 0f));
        cmd.SetComputeTextureParam(_cs, _kMean, s_meanOut, _mean);
        cmd.DispatchCompute(_cs, _kMean, 1, 1, 1);
        cmd.SetComputeTextureParam(_cs, _kMap, s_mean, _mean); cmd.SetComputeTextureParam(_cs, _kMap, s_mapOut, _map);
        cmd.DispatchCompute(_cs, _kMap, Size / 8, Size / 8, 1);
        cmd.SetGlobalTexture(s_map, _map);
        cmd.SetGlobalVector(s_x, x); cmd.SetGlobalVector(s_y, y);
        cmd.SetGlobalVector(s_on, new Vector4(f.seaLevel + 1000f * low, 0.001f / Mathf.Max(0.1f, top - low), Size - 1, 1f));
        _on = true;
    }

    // While the scene's light changes over from the sun to the moon the clouds may still have the other one: then no shadow.
    public static float Same(Vector3 sceneLight, Vector3 cloudLight) => SkyCelestial.Smooth(0.98f, 0.995f, Vector3.Dot(sceneLight.normalized, cloudLight));

    // dot(float4(world position, 1), x or y) = texel, whole numbers at the centres. camera and planeY in m; centre: middle of the map, km east and north of
    // the camera. The texels are fixed to the world, so nothing swims when the camera moves.
    public static void Project(Vector3 light, Vector3 camera, float planeY, out Vector4 x, out Vector4 y, out Vector2 centre)
    {
        const double texel = 1000.0 * TexelKm;
        double cx = Math.Floor(camera.x / texel + 0.5), cz = Math.Floor(camera.z / texel + 0.5);
        double up = Math.Max(light.y, LowestLight), sx = light.x / up / texel, sz = light.z / up / texel, middle = 0.5 * Size - 0.5;
        x = new Vector4((float)(1.0 / texel), (float)-sx, 0f, (float)(middle - cx + sx * planeY));
        y = new Vector4(0f, (float)-sz, (float)(1.0 / texel), (float)(middle - cz + sz * planeY));
        centre = new Vector2((float)((cx * texel - camera.x) * 0.001), (float)((cz * texel - camera.z) * 0.001));
    }

    // No shadows, no cost. The textures stay for the next cloud.
    public void Off() { if (_on) Clear(); }
    void Clear() { Shader.SetGlobalVector(s_on, Vector4.zero); _on = false; }

    public void Dispose()
    {
        Clear();
        Shader.SetGlobalTexture(s_map, Texture2D.whiteTexture);
        Release(ref _map); Release(ref _mean);
    }

    void Textures()
    {
        if (_map != null && _map.IsCreated() && _mean.IsCreated()) return;
        Release(ref _map); Release(ref _mean);
        _map = Make("Sky cloud shadow", Size, GraphicsFormat.R16_UNorm, GraphicsFormat.R16_SFloat);
        _mean = Make("Sky cloud shadow, mean", 1, GraphicsFormat.R32_SFloat, GraphicsFormat.R32_SFloat);
    }
    static RenderTexture Make(string name, int size, GraphicsFormat format, GraphicsFormat other)
    {
        if (!SystemInfo.IsFormatSupported(format, GraphicsFormatUsage.LoadStore)) format = other;
        var t = new RenderTexture(new RenderTextureDescriptor(size, size, format, 0) { enableRandomWrite = true, msaaSamples = 1, useMipMap = false })
        {
            name = name, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
        };
        t.Create();
        return t;
    }
    static void Release(ref RenderTexture t)
    {
        if (t != null) { t.Release(); CoreUtils.Destroy(t); }
        t = null;
    }
}
