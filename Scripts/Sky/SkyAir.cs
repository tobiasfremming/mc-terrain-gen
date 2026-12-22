using System.Reflection;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

// The last part of the sky: puts the air, the clouds, the aurora, god rays, optics, lightning and rain over the opaque picture in one pass (SkyComposite.shader,
// maths in SkyAir.hlsl), and the clouds' shadow into URP's screen-space shadow texture, which every shader with _MAIN_LIGHT_SHADOWS_SCREEN reads.
// Unity's fog is off while this runs. Made by SkySystem.
public sealed class SkyAir : ISkyModule
{
    static readonly int HazeId = Shader.PropertyToID("_SkyHaze"), ShadowingId = Shader.PropertyToID("_SkyShadowing"), GainId = Shader.PropertyToID("_SkyOpticsGain"), DropId = Shader.PropertyToID("_SkyOpticsDrop"),
        CloudLightId = Shader.PropertyToID("_SkyCloudLight"), RightId = Shader.PropertyToID("_AirRight"), UpId = Shader.PropertyToID("_AirUp"), ForwardId = Shader.PropertyToID("_AirForward"),
        SizeId = Shader.PropertyToID("_AirSize"), DepthParamsId = Shader.PropertyToID("_AirDepthParams"), EyeId = Shader.PropertyToID("_AirEye"), RaysId = Shader.PropertyToID("_AirRays"), RaysBId = Shader.PropertyToID("_AirRaysB"),
        PartsId = Shader.PropertyToID("_AirParts"), LightId = Shader.PropertyToID("_AirLight"), DepthId = Shader.PropertyToID("_AirDepth"), SceneId = Shader.PropertyToID("_AirScene"),
        RaysTexId = Shader.PropertyToID("_AirRaysTex"), MoonTexId = Shader.PropertyToID("_AirMoonTex"), RaysOutId = Shader.PropertyToID("_AirRaysOut"), MoonOutId = Shader.PropertyToID("_AirMoonOut"),
        ShadowMapId = Shader.PropertyToID("_ScreenSpaceShadowmapTexture"), ShadowParamsId = Shader.PropertyToID("_MainLightShadowParams");
    static readonly GlobalKeyword s_shadows = GlobalKeyword.Create("_MAIN_LIGHT_SHADOWS"), s_cascades = GlobalKeyword.Create("_MAIN_LIGHT_SHADOWS_CASCADE"), s_screen = GlobalKeyword.Create("_MAIN_LIGHT_SHADOWS_SCREEN");
    static readonly MaterialPropertyBlock s_block = new MaterialPropertyBlock();

    readonly ComputeShader _air;
    readonly Material _composite, _shadow;
    readonly int _kRays, _kFilter;
    readonly ShadowPass _pass; readonly ShadowEndPass _endPass;
    MCChunkManager _chunks; float _nextLook;
    bool _on, _clouds, _aurora, _hooked, _tookFog;
    Scene _fogScene;
    Vector4 _haze, _rays, _raysB;
    bool _shadowed;         // the opaque things of this camera are drawn with our shadow texture

    public SkyAir(ComputeShader air, Shader composite, Shader cloudShadow)
    {
        _air = air;
        _kRays = air.FindKernel("CSRays"); _kFilter = air.FindKernel("CSFilter");
        _composite = CoreUtils.CreateEngineMaterial(composite); _shadow = CoreUtils.CreateEngineMaterial(cloudShadow);
        _pass = new ShadowPass { owner = this }; _endPass = new ShadowEndPass { owner = this };
    }

    // ---- once a frame -------------------------------------------------------------------------------------------------

    public void Tick(in SkyFrame f, CommandBuffer cmd)
    {
        var s = f.settings.air;
        _on = s.enabled;
        if (!_on) { Off(); return; }
        if (!_hooked)
        {
            RenderPipelineManager.beginContextRendering += Watch;
            RenderPipelineManager.beginCameraRendering += AddShadowPass;
            _hooked = true;
        }
        TakeFog();

        // the clouds tick before this and set the light their shadow volume was made for
        var sky = SkySystem.Active;
        _clouds = sky != null && sky.Has("SkyClouds") && Shader.GetGlobalVector(CloudLightId).w > 0.5f;
        var aurora = sky != null ? sky.Get<SkyAurora>() : null;
        _aurora = aurora != null && aurora.Visible;

        _haze = new Vector4(s.hazeDistanceScale, s.hazeGain, 0f, 0f);
        if (s.fadeWorldEdge) { float end = s.worldEnd > 0f ? s.worldEnd : ChunkWorldEnd(); _haze.z = EdgeStart * end; _haze.w = end; }
        float lunar = s.rays ? MoonPower(f.toSun.y, f.toMoon.y, f.moonLit, s.moonGain) : 0f;
        bool solar = f.toSun.y >= -0.13f && (s.rayStrength > 0f || s.beamLift > 0f);
        _rays = new Vector4(s.rayStrength, s.beamLift, s.shaftContrast, s.rays && _clouds && (solar || lunar > 0f) ? 1f : 0f);
        _raysB = new Vector4(s.rayDistanceKm, lunar, s.raySteps, 0f);

        Shader.SetGlobalVector(HazeId, _haze);
        Shader.SetGlobalVector(ShadowingId, new Vector4(_clouds ? s.cloudShadows : 0f, 0f, 0f, 0f));
        Shader.SetGlobalVector(GainId, s.optics ? new Vector4(s.halo, s.sunDogs, s.corona, s.rainbow) : Vector4.zero);
        Shader.SetGlobalVector(DropId, new Vector4(s.dropRadius, s.dropSpread, s.alexanderBand, s.moon));
    }

    // integrateSolarAir: how bright a moon with moonLit of its disc lit makes the air.
    public static float MoonPower(float sunY, float moonY, float moonLit, float gain)
    {
        float p = SkyAirTable.Power * 0.00006f * Mathf.Max(0f, gain) * Mathf.Pow(Mathf.Clamp01(moonLit), 1.8f)
            * SkyCelestial.Smooth(-0.02f, 0.075f, moonY) * (1f - SkyCelestial.Smooth(-0.12f, 0.015f, sunY));
        return p > 1e-8f ? p : 0f;
    }

    const float EdgeStart = 0.65f;
    // The rings move in steps of their largest chunks, so the nearest edge can be half such a chunk closer than half their width.
    public static float WorldEnd(float chunk, int levels, int perLevel)
    {
        float largest = chunk * (1 << (levels - 1));
        return largest * perLevel * 0.5f - largest * 0.5f;
    }
    float ChunkWorldEnd()
    {
        if (_chunks == null && Time.unscaledTime >= _nextLook)
        {
            _nextLook = Time.unscaledTime + 1f;
            _chunks = Object.FindFirstObjectByType<MCChunkManager>();
        }
        var w = _chunks != null ? _chunks.worldConfig : null;
        return w != null ? WorldEnd(w.cellsPerChunk.x * w.cellSize, Mathf.Clamp(w.clipmapLevels, 1, 12), Mathf.Max(6, w.chunksPerLevel & ~1)) : 0f;
    }

    // ---- fog ----------------------------------------------------------------------------------------------------------

    // Other scripts may switch it on at any time: it goes off again, and is on when this ends.
    void TakeFog()
    {
        var scene = SceneManager.GetActiveScene();
        if (scene != _fogScene) { _tookFog = false; _fogScene = scene; }   // RenderSettings are the active scene's
        if (!RenderSettings.fog) return;
        _tookFog = true;
        RenderSettings.fog = false;
    }
    void GiveFogBack()
    {
        if (_tookFog && SceneManager.GetActiveScene() == _fogScene) RenderSettings.fog = true;
        _tookFog = false;
    }

    // SkySystem can stop without disposing its parts.
    void Watch(ScriptableRenderContext context, System.Collections.Generic.List<Camera> cameras)
    {
        if (SkySystem.Active == null || !SkySystem.Active.Running) Off();
    }

    void Off()
    {
        _on = _clouds = false;
        GiveFogBack();
        foreach (int id in s_globals) Shader.SetGlobalVector(id, Vector4.zero);
        if (!_hooked) return;
        RenderPipelineManager.beginContextRendering -= Watch;
        RenderPipelineManager.beginCameraRendering -= AddShadowPass;
        _hooked = false;
    }
    static readonly int[] s_globals = { HazeId, ShadowingId, GainId, DropId };

    public void Dispose()
    {
        Off();
        CoreUtils.Destroy(_composite); CoreUtils.Destroy(_shadow);
    }

    // ---- a camera -----------------------------------------------------------------------------------------------------

    struct View
    {
        public Vector4 right, up, forward, size, depth, eye;
        public void Set(MaterialPropertyBlock b)
        {
            b.SetVector(RightId, right); b.SetVector(UpId, up); b.SetVector(ForwardId, forward); b.SetVector(SizeId, size); b.SetVector(DepthParamsId, depth); b.SetVector(EyeId, eye);
        }
        public void Set(ComputeCommandBuffer cmd, ComputeShader cs)
        {
            cmd.SetComputeVectorParam(cs, RightId, right); cmd.SetComputeVectorParam(cs, UpId, up); cmd.SetComputeVectorParam(cs, ForwardId, forward);
            cmd.SetComputeVectorParam(cs, SizeId, size); cmd.SetComputeVectorParam(cs, DepthParamsId, depth); cmd.SetComputeVectorParam(cs, EyeId, eye);
        }
    }

    // 1 / (x * depth + y) = metres along the camera's axis; w the depth of nothing.
    public static Vector4 DepthParams(float near, float far, bool reversed) => reversed
        ? new Vector4(1f / near - 1f / far, 1f / far, 0f, 0f)
        : new Vector4(1f / far - 1f / near, 1f / near, 0f, 1f);

    static View ViewOf(UniversalCameraData cd, float seaLevel, bool fadeFar)
    {
        Camera cam = cd.camera;
        int w = cd.cameraTargetDescriptor.width, h = cd.cameraTargetDescriptor.height;
        Matrix4x4 p = cam.projectionMatrix, c = cam.cameraToWorldMatrix;     // camera space looks along -z
        Vector3 right = c.GetColumn(0), up = c.GetColumn(1), back = c.GetColumn(2), at = c.GetColumn(3);
        View v;
        v.right = right / p.m00; v.up = up / p.m11;
        v.forward = right * (p.m02 / p.m00) + up * (p.m12 / p.m11) - back;
        if (fadeFar) { v.right.w = 0.8f * cam.farClipPlane; v.up.w = 0.99f * cam.farClipPlane; }
        v.size = new Vector4(w, h, (w + 3) / 4, (h + 3) / 4);
        v.depth = DepthParams(cam.nearClipPlane, cam.farClipPlane, SystemInfo.usesReversedZBuffer);
        v.eye = new Vector4(Mathf.Max(0.002f, (at.y - seaLevel) * 0.001f), at.x * 0.001f, at.z * 0.001f, 0.52f * 2f / (p.m11 * h));
        return v;
    }

    sealed class RaysData { public ComputeShader cs; public int rays, filter; public View view; public Vector4 set, setB, parts; public TextureHandle depth, a, b, moonA, moonB; }
    sealed class CompositeData { public Material mat; public View view; public Vector4 haze, set, setB, parts; public TextureHandle scene, depth, rays, moon; }

    public void Record(RenderGraph graph, ContextContainer frameData, in SkyFrame f)
    {
        var cd = frameData.Get<UniversalCameraData>();
        var res = frameData.Get<UniversalResourceData>();
        if (!_on || cd.camera.orthographic || res.isActiveTargetBackBuffer || !res.cameraDepthTexture.IsValid()) return;

        var s = f.settings.air;
        View view = ViewOf(cd, f.seaLevel, s.fadeWorldEdge);
        var desc = cd.cameraTargetDescriptor;
        desc.depthStencilFormat = GraphicsFormat.None; desc.msaaSamples = 1;
        var parts = new Vector4(_clouds ? 1f : 0f, s.optics ? 1f : 0f, _aurora ? 1f : 0f, desc.graphicsFormat == GraphicsFormat.B10G11R11_UFloatPack32 ? 1f : 0f);
        TextureHandle rays = TextureHandle.nullHandle, moon = TextureHandle.nullHandle;

        if (_rays.w > 0.5f)
        {
            using var b = graph.AddComputePass<RaysData>("Sky god rays", out var d);
            var t = new TextureDesc((int)view.size.z, (int)view.size.w)
            {
                format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
            };
            t.name = "Sky rays, raw"; d.a = b.CreateTransientTexture(t);
            t.name = "Sky moonbeams, raw"; d.moonA = b.CreateTransientTexture(t);
            t.name = "Sky rays"; d.b = rays = graph.CreateTexture(t);
            t.name = "Sky moonbeams"; d.moonB = moon = graph.CreateTexture(t);
            d.cs = _air; d.rays = _kRays; d.filter = _kFilter; d.view = view; d.set = _rays; d.setB = _raysB; d.parts = parts; d.depth = res.cameraDepthTexture;
            b.UseTexture(d.depth); b.UseTexture(d.b, AccessFlags.WriteAll); b.UseTexture(d.moonB, AccessFlags.WriteAll);
            b.UseAllGlobalTextures(true);     // the clouds' picture and volumes, the tables of the air
            b.SetRenderFunc(static (RaysData r, ComputeGraphContext ctx) =>
            {
                var cmd = ctx.cmd; var cs = r.cs;
                r.view.Set(cmd, cs);
                cmd.SetComputeVectorParam(cs, RaysId, r.set); cmd.SetComputeVectorParam(cs, RaysBId, r.setB); cmd.SetComputeVectorParam(cs, PartsId, r.parts);
                int x = ((int)r.view.size.z + 7) / 8, y = ((int)r.view.size.w + 7) / 8;
                cmd.SetComputeTextureParam(cs, r.rays, DepthId, r.depth);
                cmd.SetComputeTextureParam(cs, r.rays, RaysOutId, r.a); cmd.SetComputeTextureParam(cs, r.rays, MoonOutId, r.moonA);
                cmd.DispatchCompute(cs, r.rays, x, y, 1);
                cmd.SetComputeTextureParam(cs, r.filter, RaysTexId, r.a); cmd.SetComputeTextureParam(cs, r.filter, MoonTexId, r.moonA);
                cmd.SetComputeTextureParam(cs, r.filter, RaysOutId, r.b); cmd.SetComputeTextureParam(cs, r.filter, MoonOutId, r.moonB);
                cmd.DispatchCompute(cs, r.filter, x, y, 1);
            });
        }

        TextureHandle from = res.activeColorTexture, to = UniversalRenderer.CreateRenderGraphTexture(graph, desc, "_SkyComposite", false, FilterMode.Bilinear);
        using (var b = graph.AddRasterRenderPass<CompositeData>("Sky composite", out var d))
        {
            d.mat = _composite; d.view = view; d.haze = _haze; d.set = _rays; d.setB = _raysB; d.parts = parts;
            d.scene = from; d.depth = res.cameraDepthTexture; d.rays = rays; d.moon = moon;
            b.UseTexture(from); b.UseTexture(d.depth);
            if (rays.IsValid()) { b.UseTexture(rays); b.UseTexture(moon); }
            b.UseAllGlobalTextures(true);
            b.SetRenderAttachment(to, 0, AccessFlags.WriteAll);
            b.SetRenderFunc(static (CompositeData c, RasterGraphContext ctx) =>
            {
                var m = s_block;
                m.Clear();
                c.view.Set(m);
                m.SetVector(HazeId, c.haze); m.SetVector(RaysId, c.set); m.SetVector(RaysBId, c.setB); m.SetVector(PartsId, c.parts);
                m.SetTexture(SceneId, (RTHandle)c.scene); m.SetTexture(DepthId, (RTHandle)c.depth);
                if (c.rays.IsValid()) { m.SetTexture(RaysTexId, (RTHandle)c.rays); m.SetTexture(MoonTexId, (RTHandle)c.moon); }
                ctx.cmd.DrawProcedural(Matrix4x4.identity, c.mat, 0, MeshTopology.Triangles, 3, 1, m);
            });
        }
        // The last camera of a stack may go on in the new picture; the others hand theirs to the next one.
        if (cd.resolveFinalTarget) res.cameraColor = to;
        else graph.AddCopyPass(to, from, "Sky composite, back");
    }

    // ---- the clouds' shadow -------------------------------------------------------------------------------------------

    sealed class ShadowPass : ScriptableRenderPass
    {
        public SkyAir owner;
        // where URP's own ScreenSpaceShadows has it: the depth of the opaque things is there, they are not drawn yet
        public ShadowPass() { renderPassEvent = RenderPassEvent.AfterRenderingPrePasses + 1; }
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData) => owner.RecordShadows(graph, frameData);
    }

    sealed class ShadowEndPass : ScriptableRenderPass
    {
        public SkyAir owner;
        public ShadowEndPass() { renderPassEvent = RenderPassEvent.BeforeRenderingTransparents; }
        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData) { if (owner._shadowed) owner.RestoreShadows(graph, frameData); owner._shadowed = false; }
    }

    // Its own two passes, not Record(): that comes after the opaque things.
    void AddShadowPass(ScriptableRenderContext context, Camera cam)
    {
        _shadowed = false;
        if (!_on || !_clouds || Shader.GetGlobalVector(ShadowingId).x <= 0f || cam.orthographic || cam.cameraType != CameraType.Game && cam.cameraType != CameraType.SceneView) return;
        ScriptableRenderer renderer;
        if (cam.TryGetComponent(out UniversalAdditionalCameraData data))
        {
            if (data.renderType != CameraRenderType.Base) return;
            renderer = data.scriptableRenderer;
        }
        else renderer = UniversalRenderPipeline.asset != null ? UniversalRenderPipeline.asset.scriptableRenderer : null;
        if (renderer == null) return;
        _pass.ConfigureInput(ScriptableRenderPassInput.Depth);
        renderer.EnqueuePass(_pass); renderer.EnqueuePass(_endPass);
    }

    sealed class ShadowData { public Material mat; public View view; public Vector4 light, haze; public TextureHandle target, depth; public Vector4 shadowParams; public bool shadows, cascades; }

    void RecordShadows(RenderGraph graph, ContextContainer frameData)
    {
        var cd = frameData.Get<UniversalCameraData>();
        var res = frameData.Get<UniversalResourceData>();
        var lights = frameData.Get<UniversalLightData>();
        var sky = SkySystem.Active;
        if (sky == null || lights.mainLightIndex < 0 || !res.cameraDepthTexture.IsValid()) return;
        VisibleLight main = lights.visibleLights[lights.mainLightIndex];
        var desc = cd.cameraTargetDescriptor;
        desc.depthStencilFormat = GraphicsFormat.None; desc.msaaSamples = 1; desc.graphicsFormat = GraphicsFormat.R8_UNorm;
        TextureHandle target = UniversalRenderer.CreateRenderGraphTexture(graph, desc, "_ScreenSpaceShadowmapTexture", true);
        using var b = graph.AddUnsafePass<ShadowData>("Sky cloud shadow", out var d);
        d.mat = _shadow; d.view = ViewOf(cd, sky.Frame.seaLevel, false); d.light = -main.localToWorldMatrix.GetColumn(2); d.target = target; d.depth = res.cameraDepthTexture;
        d.shadowParams = ShadowParams(main.light, cd, frameData.Get<UniversalShadowData>());
        b.UseTexture(target, AccessFlags.WriteAll); b.UseTexture(d.depth);
        b.UseAllGlobalTextures(true);     // the shadow map of the cascades
        b.AllowGlobalStateModification(true);
        b.SetGlobalTextureAfterPass(target, ShadowMapId);
        b.SetRenderFunc(static (ShadowData s, UnsafeGraphContext ctx) =>
        {
            var cmd = ctx.cmd; var m = s_block;
            m.Clear();
            s.view.Set(m);
            m.SetVector(LightId, s.light); m.SetTexture(DepthId, (RTHandle)s.depth);
            cmd.SetRenderTarget(s.target, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.Store);
            cmd.DrawProcedural(Matrix4x4.identity, s.mat, 0, MeshTopology.Triangles, 3, 1, m);
            cmd.SetKeyword(s_shadows, false); cmd.SetKeyword(s_cascades, false); cmd.SetKeyword(s_screen, true);
            // the picture has the fade at the shadow distance in it: no second one, or the clouds' shadow would end there
            var p = s.shadowParams; p.z = p.w = 0f;
            cmd.SetGlobalVector(ShadowParamsId, p);
        });
        _shadowed = true;
    }

    // Before the transparent things, which are not in the depth texture: URP's own shadows again.
    void RestoreShadows(RenderGraph graph, ContextContainer frameData)
    {
        var lights = frameData.Get<UniversalLightData>(); var shadows = frameData.Get<UniversalShadowData>();
        using var b = graph.AddUnsafePass<ShadowData>("Sky cloud shadow, end", out var d);
        d.shadows = shadows.supportsMainLightShadows && shadows.mainLightShadowCascadesCount == 1; d.cascades = shadows.supportsMainLightShadows && shadows.mainLightShadowCascadesCount > 1;
        d.shadowParams = ShadowParams(lights.visibleLights[lights.mainLightIndex].light, frameData.Get<UniversalCameraData>(), shadows);
        b.AllowPassCulling(false); b.AllowGlobalStateModification(true);
        b.SetRenderFunc(static (ShadowData s, UnsafeGraphContext ctx) =>
        {
            ctx.cmd.SetKeyword(s_screen, false); ctx.cmd.SetKeyword(s_shadows, s.shadows); ctx.cmd.SetKeyword(s_cascades, s.cascades);
            ctx.cmd.SetGlobalVector(ShadowParamsId, s.shadowParams);
        });
    }

    // _MainLightShadowParams as MainLightShadowCasterPass sets it: strength, soft shadow quality, scale and bias of the fade.
    static Vector4 ShadowParams(Light light, UniversalCameraData cd, UniversalShadowData shadows)
    {
        float soft = 0f;
        if (light.shadows == LightShadows.Soft && shadows.supportsSoftShadows)
        {
            var quality = light.TryGetComponent(out UniversalAdditionalLightData extra) ? extra.softShadowQuality : SoftShadowQuality.Low;
            soft = Mathf.Max(1, (int)(quality == SoftShadowQuality.UsePipelineSettings ? PipelineQuality() : quality));
        }
        Vector2 fade = ShadowFade(cd.maxShadowDistance, shadows.mainLightShadowCascadeBorder);
        return new Vector4(light.shadowStrength, soft, fade.x, fade.y);
    }
    // ShadowUtils.GetScaleAndBiasForLinearDistanceFade (internal), of the squared distance.
    public static Vector2 ShadowFade(float distance, float border)
    {
        float far = distance * distance;
        if (border < 0.0001f) return new Vector2(1000f, -far * 1000f);
        float near = (1f - border) * (1f - border) * far;
        return new Vector2(1f / (far - near), -near / (far - near));
    }

    static UniversalRenderPipelineAsset s_asset; static SoftShadowQuality s_quality;
    static SoftShadowQuality PipelineQuality()
    {
        var asset = UniversalRenderPipeline.asset;
        if (asset == s_asset) return s_quality;
        var p = typeof(UniversalRenderPipelineAsset).GetProperty("softShadowQuality", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);   // internal
        s_asset = asset; s_quality = p != null && asset != null ? (SoftShadowQuality)p.GetValue(asset) : SoftShadowQuality.Medium;
        return s_quality;
    }
}
