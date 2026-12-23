using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Beams of the sun or the moon between leaves, owned and ticked by SkyAir: what the main light's shadow map shades of the thin haze near the camera, and of the
// ground fog where there is some (then the fog's own coarse shadow of the trees stays off, so no light counts twice). SkyLeafRays.compute, put on by the composite.
// No light, no shadow map, nothing that casts a shadow, a closed cover or strength 0: no passes. Open land: the first one finds that out, the others do nothing.
public sealed class SkyLeafRays
{
    public const int Pixels = 4, Steps = 12;
    const int kColumns = 256, kSlices = 16;     // as in SkyLeafRays.compute
    const float kAir = 0.012f;            // 1 / m, the haze of damp air under a low sun: much more than there is, over 50 m
    const float kGap = 0.35f, kWhole = 0.7f;     // the share of light where a gap begins and where it is whole: higher = fewer and narrower beams
    const float kAbove = 3f;              // m up the light where there must be shade too: more = less haze in and before the crowns
    const float kShade = 0.2f, kDeep = 0.7f;     // the share of shade round about where a beam begins to show and where it is whole
    const float kEven = 3f;               // how much of the even light round a beam is taken off it: more = less glow, thinner beams
    const float kNone = 0.02f;

    static readonly int s_depth = Id("_LeafDepth"), s_shadow = Id("_LeafShadow"), s_in = Id("_LeafIn"), s_lostIn = Id("_LeafLostIn"), s_any = Id("_LeafAny"), s_anyOut = Id("_LeafAnyOut"), s_through = Id("_LeafLight"), s_throughOut = Id("_LeafLightOut"), s_wide = Id("_LeafWide"), s_mean = Id("_LeafMean"), s_meanOut = Id("_LeafMeanOut"), s_out = Id("_LeafOut"), s_lostOut = Id("_LeafLostOut"),
        s_size = Id("_LeafSize"), s_depthParams = Id("_LeafDepthParams"), s_right = Id("_LeafRight"), s_up = Id("_LeafUp"), s_forward = Id("_LeafForward"), s_eye = Id("_LeafEye"),
        s_toLight = Id("_LeafToLight"), s_air = Id("_LeafAir"), s_aim = Id("_LeafAim"), s_aim2 = Id("_LeafAim2"), s_map = Id("_LeafMap"), s_fogSun = Id("_SkyFogSun"), s_fog = Id("_LeafFog"), s_clouds = Id("_SkyShadowMap"),
        s_tex = Id("_SkyLeafTex"), s_lost = Id("_SkyLeafLost"), s_some = Id("_SkyLeafAny"), s_on = Id("_SkyLeafOn"), s_sun = Id("_SkyLeafSun"), s_sunInFog = Id("_SkyLeafFogSun");
    static int Id(string s) => Shader.PropertyToID(s);

    readonly ComputeShader _cs;
    readonly int _kAny, _kLight, _kWide, _kMarch, _kMean, _kFilter;
    readonly int[] _readAny;
    Vector4 _light, _fogSun, _toLight, _aim;
    float _haze, _reach;

    public bool On { get; private set; }

    public SkyLeafRays(ComputeShader cs)
    {
        _cs = cs;
        if (cs == null) return;
        _kMarch = cs.FindKernel("CSMarch"); _kMean = cs.FindKernel("CSMean"); _kAny = cs.FindKernel("CSAny"); _kLight = cs.FindKernel("CSLight"); _kWide = cs.FindKernel("CSWide"); _kFilter = cs.FindKernel("CSFilter"); _readAny = new[] { _kLight, _kWide, _kMarch, _kMean, _kFilter };
    }

    // How much haze there is, x that of dry air by day under a high sun. humidity, wet ground, fog near the camera: 0..1; matters: SkyAirSettings.leafDamp.
    public static float Haze(float humidity, float wet, float fog, float matters, float lightY)
    {
        float damp = Mathf.Max(SkyCelestial.Smooth(0.5f, 0.95f, humidity), Mathf.Max(0.8f * Mathf.Clamp01(wet), Mathf.Clamp01(2f * fog)));
        return (0.55f + 0.85f * damp * matters) * (1f + 1.2f * (1f - SkyCelestial.Smooth(0.2f, 0.7f, lightY)));
    }

    // After the clouds' shadow and the fog. light: the scene's main light, null = none.
    public void Tick(in SkyFrame f, SkySystem sky, SkyAirSettings s, SkyFog fog, Light light, float night)
    {
        On = false;
        if (_cs == null || sky == null || light == null || !light.isActiveAndEnabled || light.intensity <= 0f || light.shadows == LightShadows.None || s.leafRays <= 0f) return;
        // a closed cover lets no beams through; single clouds take theirs with their shadow
        float strength = s.leafRays * (1f - SkyCelestial.Smooth(0.5f, 0.95f, sky.Overcast));
        SkyFog.Sunlight(f, sky, night, out _fogSun, out Vector4 to);
        if (strength < kNone || Mathf.Max(_fogSun.x, Mathf.Max(_fogSun.y, _fogSun.z)) < 1e-5f) return;
        Vector3 toLight = -light.transform.forward;
        if (Vector3.Dot(toLight, to) < 0.9f) return;                    // the scene's light is not (or not yet) the sky's
        var weather = sky.Get<SkyWeather>();
        float humidity = weather != null && weather.Grid != null ? weather.Here.saturation : 0.5f;
        _haze = kAir * strength * Haze(humidity, SkyWeather.Wetness, fog.On ? fog.Near(f.camera) : 0f, s.leafDamp, toLight.y);
        _light = _fogSun * (to.w > 0.5f ? 1f : 1.5f);
        Texture clouds = Shader.GetGlobalTexture(s_clouds);
        _toLight = new Vector4(toLight.x, toLight.y, toLight.z, clouds != null ? 1f : 0f); _aim = new Vector4(kGap, kWhole, kAbove, Mathf.Min(0.95f, 1f - s.cloudShadows));
        _cs.SetTexture(_kMarch, s_clouds, clouds != null ? clouds : Texture2D.whiteTexture);     // a graph's pass takes only its own textures
        _reach = s.leafReach;
        On = true;
    }

    // Whether this camera gets beams: SkyFog asks before it draws the trees' shadow itself.
    public bool For(ContextContainer frameData)
    {
        if (!On) return false;
        var cd = frameData.Get<UniversalCameraData>(); var res = frameData.Get<UniversalResourceData>(); var lights = frameData.Get<UniversalLightData>();
        return frameData.Get<UniversalShadowData>().supportsMainLightShadows && res.mainShadowsTexture.IsValid() && cd.maxShadowDistance > 1f && lights.mainLightIndex >= 0
            && frameData.Get<UniversalRenderingData>().cullResults.GetShadowCasterBounds(lights.mainLightIndex, out _);
    }

    public struct Result
    {
        public TextureHandle light, lost, some; public Vector4 on, sun, sunInFog;
        public void Use(IBaseRenderGraphBuilder b) { if (!light.IsValid()) return; b.UseTexture(light); b.UseTexture(lost); b.UseTexture(some); }
        public void Set(MaterialPropertyBlock m)
        {
            m.SetVector(s_on, on);
            if (!light.IsValid()) return;
            m.SetVector(s_sun, sun); m.SetVector(s_sunInFog, sunInFog); m.SetTexture(s_tex, (RTHandle)light); m.SetTexture(s_lost, (RTHandle)lost); m.SetTexture(s_some, (RTHandle)some);
        }
    }
    sealed class Data { public SkyLeafRays own; public Vector4 size, right, up, forward, eye, depthParams, air, fog, toLight, aim, map; public TextureHandle depth, shadow, fogSun, some, through, wide, mean, raw, lostRaw, light, lost; }

    // The graph's own black 3D texture is never made under URP (TextureXR.Initialize is HDRP's): bound, it was a texture without a name, and an error in every Play.
    static Texture3D s_noFog; static RTHandle s_noFogHandle;
    static RTHandle NoFog()
    {
        if (s_noFog != null && s_noFogHandle != null) return s_noFogHandle;
        s_noFogHandle?.Release();
        s_noFog = new Texture3D(1, 1, 1, TextureFormat.RGBAHalf, false) { name = "Leaf rays, no fog", hideFlags = HideFlags.HideAndDontSave };
        s_noFog.SetPixel(0, 0, 0, new Color(0f, 1f, 0f, 0f)); s_noFog.Apply(false, true);      // no light, all of it left
        return s_noFogHandle = RTHandles.Alloc(s_noFog);
    }

    // The view's rays and depth as SkyAir has them; fogOn and fogSun of SkyFog.Record.
    public Result Record(RenderGraph graph, ContextContainer frameData, Vector4 right, Vector4 up, Vector4 forward, Vector4 depthParams, TextureHandle fogSun, Vector4 fogOn)
    {
        var cd = frameData.Get<UniversalCameraData>(); var res = frameData.Get<UniversalResourceData>(); var shadows = frameData.Get<UniversalShadowData>();
        int fw = cd.cameraTargetDescriptor.width, fh = cd.cameraTargetDescriptor.height, w = (fw + Pixels - 1) / Pixels, h = (fh + Pixels - 1) / Pixels;
        bool fog = fogOn.x > 0.5f && fogSun.IsValid();
        using var b = graph.AddComputePass<Data>("Sky leaf rays", out var d);
        TextureDesc T(string name, int x, int y, GraphicsFormat format) => new TextureDesc(x, y) { name = name, format = format, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        d.raw = b.CreateTransientTexture(T("Leaf rays, raw", w, h, GraphicsFormat.R16G16B16A16_SFloat)); d.lostRaw = b.CreateTransientTexture(T("Leaf rays, fog raw", w, h, GraphicsFormat.R16G16_SFloat));
        TextureDesc V(string name, int x, int y) { var t = T(name, x, y, GraphicsFormat.R8_UNorm); t.dimension = TextureDimension.Tex3D; t.slices = kSlices; return t; }
        d.through = b.CreateTransientTexture(V("Leaf rays, light", kColumns, kColumns)); d.wide = b.CreateTransientTexture(V("Leaf rays, wide", kColumns / 16, kColumns / 16));
        d.mean = b.CreateTransientTexture(T("Leaf rays, mean", (w + 7) / 8, (h + 7) / 8, GraphicsFormat.R16_SFloat));
        d.some = graph.CreateTexture(T("Leaf rays, any", 1, 1, GraphicsFormat.R16_SFloat));
        // URP: one, two side by side in half the height, or four
        int cascades = Mathf.Max(1, shadows.mainLightShadowCascadesCount), mw = shadows.mainLightShadowmapWidth, mh = shadows.mainLightShadowmapHeight;
        d.map = new Vector4(mw, cascades == 2 ? mh >> 1 : mh, ShadowUtils.GetMaxTileResolutionInAtlas(mw, mh, cascades), cascades);
        d.light = graph.CreateTexture(T("Leaf rays", w, h, GraphicsFormat.R16G16B16A16_SFloat)); d.lost = graph.CreateTexture(T("Leaf rays, fog", w, h, GraphicsFormat.R16G16_SFloat));
        Vector3 at = cd.camera.transform.position; float reach = Mathf.Min(_reach, cd.maxShadowDistance);
        d.own = this; d.size = new Vector4(w, h, fw, fh); d.right = right; d.up = up; d.forward = forward; d.eye = new Vector4(at.x, at.y, at.z, Steps); d.depthParams = depthParams;
        d.air = new Vector4(_haze, reach, 0.6f * reach, 1f / 60f); d.fog = fog ? fogOn : Vector4.zero; d.toLight = _toLight; d.aim = _aim;
        d.depth = res.cameraDepthTexture; d.shadow = res.mainShadowsTexture; d.fogSun = fog ? fogSun : graph.ImportTexture(NoFog());
        b.UseTexture(d.depth); b.UseTexture(d.shadow); b.UseTexture(d.fogSun); b.UseTexture(d.light, AccessFlags.WriteAll); b.UseTexture(d.lost, AccessFlags.WriteAll); b.UseTexture(d.some, AccessFlags.WriteAll);
        b.SetRenderFunc(static (Data r, ComputeGraphContext ctx) =>
        {
            var cmd = ctx.cmd; var o = r.own; var cs = o._cs; int k = o._kMarch, x = ((int)r.size.x + 7) / 8, y = ((int)r.size.y + 7) / 8;
            cmd.SetComputeVectorParam(cs, s_size, r.size); cmd.SetComputeVectorParam(cs, s_right, r.right); cmd.SetComputeVectorParam(cs, s_up, r.up); cmd.SetComputeVectorParam(cs, s_forward, r.forward);
            cmd.SetComputeVectorParam(cs, s_eye, r.eye); cmd.SetComputeVectorParam(cs, s_depthParams, r.depthParams); cmd.SetComputeVectorParam(cs, s_air, r.air); cmd.SetComputeVectorParam(cs, s_fog, r.fog);
            cmd.SetComputeVectorParam(cs, s_toLight, r.toLight); cmd.SetComputeVectorParam(cs, s_aim, r.aim); cmd.SetComputeVectorParam(cs, s_aim2, new Vector4(kShade, kDeep, kEven, 0f)); cmd.SetComputeVectorParam(cs, s_map, r.map);
            cmd.SetComputeTextureParam(cs, o._kAny, s_shadow, r.shadow); cmd.SetComputeTextureParam(cs, o._kAny, s_anyOut, r.some);
            cmd.DispatchCompute(cs, o._kAny, 1, 1, 1);
            foreach (int all in o._readAny) cmd.SetComputeTextureParam(cs, all, s_any, r.some);
            cmd.SetComputeTextureParam(cs, o._kLight, s_shadow, r.shadow); cmd.SetComputeTextureParam(cs, o._kLight, s_throughOut, r.through);
            cmd.DispatchCompute(cs, o._kLight, kColumns / 8, kColumns / 8, 1);
            cmd.SetComputeTextureParam(cs, o._kWide, s_through, r.through); cmd.SetComputeTextureParam(cs, o._kWide, s_throughOut, r.wide);
            cmd.DispatchCompute(cs, o._kWide, kColumns / 64, kColumns / 64, kSlices / 4);
            cmd.SetComputeTextureParam(cs, k, s_depth, r.depth); cmd.SetComputeTextureParam(cs, k, s_through, r.through); cmd.SetComputeTextureParam(cs, k, s_wide, r.wide); cmd.SetComputeTextureParam(cs, k, s_fogSun, r.fogSun);
            cmd.SetComputeTextureParam(cs, k, s_out, r.raw); cmd.SetComputeTextureParam(cs, k, s_lostOut, r.lostRaw);
            cmd.DispatchCompute(cs, k, x, y, 1);
            k = o._kMean;
            cmd.SetComputeTextureParam(cs, k, s_in, r.raw); cmd.SetComputeTextureParam(cs, k, s_meanOut, r.mean);
            cmd.DispatchCompute(cs, k, (x + 7) / 8, (y + 7) / 8, 1);
            k = o._kFilter;
            cmd.SetComputeTextureParam(cs, k, s_mean, r.mean); cmd.SetComputeTextureParam(cs, k, s_in, r.raw); cmd.SetComputeTextureParam(cs, k, s_lostIn, r.lostRaw);
            cmd.SetComputeTextureParam(cs, k, s_out, r.light); cmd.SetComputeTextureParam(cs, k, s_lostOut, r.lost);
            cmd.DispatchCompute(cs, k, x, y, 1);
        });
        return new Result { light = d.light, lost = d.lost, some = d.some, on = new Vector4(1f, fog ? 1f : 0f, w, h), sun = _light, sunInFog = _fogSun };
    }
}
