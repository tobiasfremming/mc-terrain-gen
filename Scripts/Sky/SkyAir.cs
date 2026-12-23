using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

// The last part of the sky: puts the air, the clouds, the aurora, god rays, optics, lightning and rain over the opaque picture in one pass (SkyComposite.shader,
// maths in SkyAir.hlsl), and has the clouds' shadow made that every lit shader reads (SkyShadow.cs), the ground fog (SkyFog.cs) and the beams between leaves (SkyLeafRays.cs).
// Unity's fog is off while this runs. Made by SkySystem.
[UnityEngine.Scripting.Preserve]     // SkySystem finds it by name
public sealed class SkyAir : ISkyModule
{
    static readonly int HazeId = Shader.PropertyToID("_SkyHaze"), GainId = Shader.PropertyToID("_SkyOpticsGain"), DropId = Shader.PropertyToID("_SkyOpticsDrop"),
        CloudLightId = Shader.PropertyToID("_SkyCloudLight"), RightId = Shader.PropertyToID("_AirRight"), UpId = Shader.PropertyToID("_AirUp"), ForwardId = Shader.PropertyToID("_AirForward"),
        SizeId = Shader.PropertyToID("_AirSize"), DepthParamsId = Shader.PropertyToID("_AirDepthParams"), EyeId = Shader.PropertyToID("_AirEye"), RaysId = Shader.PropertyToID("_AirRays"), RaysBId = Shader.PropertyToID("_AirRaysB"),
        PartsId = Shader.PropertyToID("_AirParts"), DepthId = Shader.PropertyToID("_AirDepth"), SceneId = Shader.PropertyToID("_AirScene"),
        RaysTexId = Shader.PropertyToID("_AirRaysTex"), MoonTexId = Shader.PropertyToID("_AirMoonTex"), RaysOutId = Shader.PropertyToID("_AirRaysOut"), MoonOutId = Shader.PropertyToID("_AirMoonOut"),
        FogOnId = Shader.PropertyToID("_SkyFogOn"), FogId = Shader.PropertyToID("_SkyFogVolume");
    static readonly int NightEyeId = Shader.PropertyToID("_SkyNightEye"), CoverId = Shader.PropertyToID("_SkyCover"), CoverDriftId = Shader.PropertyToID("_SkyCoverDrift");
    static readonly MaterialPropertyBlock s_block = new MaterialPropertyBlock();

    readonly ComputeShader _air;
    readonly Material _composite;
    readonly SkyShadow _shadow;
    readonly SkyFog _fog;
    readonly SkyLeafRays _leaves;
    readonly int _kRays, _kFilter;
    MCChunkManager _chunks; float _nextLook;
    bool _on, _clouds, _aurora, _hooked, _tookFog;
    bool _drawn; int _recorded = -1000;
    Scene _fogScene;
    Vector4 _haze, _rays, _raysB;

    [UnityEngine.Scripting.Preserve]
    public SkyAir(ComputeShader air, Shader composite, ComputeShader shadow, ComputeShader fog = null, ComputeShader leafRays = null)
    {
        _air = air;
        _kRays = air.FindKernel("CSRays"); _kFilter = air.FindKernel("CSFilter");
        _composite = CoreUtils.CreateEngineMaterial(composite); _shadow = new SkyShadow(shadow); _fog = new SkyFog(fog); _leaves = new SkyLeafRays(leafRays);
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
            _hooked = true;
        }
        // without the renderer feature nothing puts the haze on: then the fog stays
        _drawn = Time.frameCount - _recorded < 10;
        if (_drawn) TakeFog(); else GiveFogBack();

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
        Light light = sky == null ? null : sky.sunLight != null ? sky.sunLight : RenderSettings.sun;
        Vector3 cloudLight = Shader.GetGlobalVector(CloudLightId);
        _shadow.Tick(f, cmd, _clouds ? sky.Get<SkyClouds>() : null, cloudLight, light != null ? -light.transform.forward : cloudLight, s.cloudShadows);
        _fog.Tick(f, cmd, sky, s, new Vector2(_haze.z, _haze.w), Night(f.toSun.y));
        _leaves.Tick(f, sky, s, _fog, light, Night(f.toSun.y));
        Shader.SetGlobalVector(GainId, s.optics ? new Vector4(s.halo, s.sunDogs, s.corona, s.rainbow) : Vector4.zero);
        Grade(f, s, sky);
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
    internal void GiveFogBack()
    {
        if (_tookFog && SceneManager.GetActiveScene() == _fogScene) RenderSettings.fog = true;
        _tookFog = false;
    }

    // SkySystem can stop without disposing its parts.
    void Watch(ScriptableRenderContext context, System.Collections.Generic.List<Camera> cameras)
    {
        if (SkySystem.Active == null || !SkySystem.Active.Running) Off();
    }

    // SkyGrade.hlsl: the land by moonlight, the base of a closed cover.
    double _driftX, _driftZ;
    // How far (km) the base has been carried. Never wrapped: the noise does not repeat, and Mathf.Repeat turned a small step below 0 into 0, 4096, 0, 4096: another cover every frame.
    public static double Carried(double at, float wind, float dt) => at - wind * 0.001 * dt;
    public static float Night(float sunY) => 1f - SkyCelestial.Smooth(-0.139f, -0.035f, sunY);      // the sun 8 and 2 degrees down
    void Grade(in SkyFrame f, SkyAirSettings s, SkySystem sky)
    {
        var a = f.settings.atmosphere;
        float night = Night(f.toSun.y);
        Shader.SetGlobalVector(NightEyeId, new Vector4(night * a.nightColourLoss, night * a.nightLandDim, s_darkTree, a.dayShadeMuted * SkyCelestial.Smooth(0.05f, 0.35f, f.toSun.y)));
        var clouds = sky != null ? sky.Get<SkyClouds>() : null; var weather = sky != null ? sky.Get<SkyWeather>() : null;
        float cover = _clouds && clouds != null ? Mathf.Clamp01(sky.Overcast / 0.75f) : 0f, height = 1f;
        float places = _clouds && clouds != null && clouds.WeatherAir != null ? Mathf.Clamp01(f.settings.weather.overcastDims / 0.75f) : 0f;      // a front is grey from far off too
        if (cover + places > 0f && weather != null)
        {
            Vector3 v = weather.Wind(0);
            _driftX = Carried(_driftX, v.x, f.dt); _driftZ = Carried(_driftZ, v.z, f.dt);
            height = Mathf.Max(0.3f, clouds.Layers[0].baseKm - f.cameraKm);
            float below = SkyCelestial.Smooth(0.3f, 0.6f, clouds.Layers[0].baseKm - f.cameraKm);        // not from inside or above it
            cover *= below; places *= below;
        }
        Shader.SetGlobalVector(CoverId, new Vector4(cover, s.coverGrey, s.coverStructure, height));
        Shader.SetGlobalVector(CoverDriftId, new Vector4((float)(_driftX + f.camera.x * 0.001), places, (float)(_driftZ + f.camera.z * 0.001), 0f));
    }
    static readonly float s_darkTree = 0.004f;     // scene brightness of a tree's crown under a full moon

    void Off()
    {
        _on = _clouds = false;
        _shadow.Off(); _fog.Off();
        GiveFogBack();
        foreach (int id in s_globals) Shader.SetGlobalVector(id, Vector4.zero);
        if (!_hooked) return;
        RenderPipelineManager.beginContextRendering -= Watch;
        _hooked = false;
    }
    static readonly int[] s_globals = { HazeId, GainId, DropId, NightEyeId, CoverId, CoverDriftId };

    public void Dispose()
    {
        Off();
        CoreUtils.Destroy(_composite); _shadow.Dispose(); _fog.Dispose();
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
    sealed class CompositeData { public Material mat; public View view; public Vector4 haze, set, setB, parts, fogOn; public TextureHandle scene, depth, rays, moon, fog; public SkyLeafRays.Result leaves; }

    public void Record(RenderGraph graph, ContextContainer frameData, in SkyFrame f)
    {
        var cd = frameData.Get<UniversalCameraData>();
        var res = frameData.Get<UniversalResourceData>();
        if (!_on || cd.camera.orthographic || res.isActiveTargetBackBuffer || !res.cameraDepthTexture.IsValid()) return;
        _recorded = Time.frameCount;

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

        bool beams = _leaves.For(frameData);
        TextureHandle fog = _fog.Record(graph, frameData, view.right, view.up, view.forward, beams, out Vector4 fogOn, out TextureHandle fogSun);
        SkyLeafRays.Result leaves = beams ? _leaves.Record(graph, frameData, view.right, view.up, view.forward, view.depth, fogSun, fogOn) : default;

        TextureHandle from = res.activeColorTexture, to = UniversalRenderer.CreateRenderGraphTexture(graph, desc, "_SkyComposite", false, FilterMode.Bilinear);
        using (var b = graph.AddRasterRenderPass<CompositeData>("Sky composite", out var d))
        {
            d.mat = _composite; d.view = view; d.haze = _haze; d.set = _rays; d.setB = _raysB; d.parts = parts;
            d.scene = from; d.depth = res.cameraDepthTexture; d.rays = rays; d.moon = moon; d.fog = fog; d.fogOn = fogOn; d.leaves = leaves;
            b.UseTexture(from); b.UseTexture(d.depth);
            if (rays.IsValid()) { b.UseTexture(rays); b.UseTexture(moon); }
            if (fog.IsValid()) b.UseTexture(fog);
            leaves.Use(b);
            b.UseAllGlobalTextures(true);
            b.SetRenderAttachment(to, 0, AccessFlags.WriteAll);
            b.SetRenderFunc(static (CompositeData c, RasterGraphContext ctx) =>
            {
                var m = s_block;
                m.Clear();
                c.view.Set(m);
                m.SetVector(HazeId, c.haze); m.SetVector(RaysId, c.set); m.SetVector(RaysBId, c.setB); m.SetVector(PartsId, c.parts); m.SetVector(FogOnId, c.fogOn);
                m.SetTexture(SceneId, (RTHandle)c.scene); m.SetTexture(DepthId, (RTHandle)c.depth);
                if (c.rays.IsValid()) { m.SetTexture(RaysTexId, (RTHandle)c.rays); m.SetTexture(MoonTexId, (RTHandle)c.moon); }
                if (c.fog.IsValid()) m.SetTexture(FogId, (RTHandle)c.fog);
                c.leaves.Set(m);
                ctx.cmd.DrawProcedural(Matrix4x4.identity, c.mat, 0, MeshTopology.Triangles, 3, 1, m);
            });
        }
        // The last camera of a stack may go on in the new picture; the others hand theirs to the next one.
        if (cd.resolveFinalTarget) res.cameraColor = to;
        else graph.AddCopyPass(to, from, "Sky composite, back");
    }
}
