using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

// The last part of the sky: puts the air, the clouds, the aurora, god rays, optics, lightning and rain over the opaque picture in one pass (SkyComposite.shader,
// maths in SkyAir.hlsl), and has the clouds' shadow made that every lit shader reads (SkyShadow.cs), the ground fog (SkyFog.cs), dust storms (SkyDust.cs) and the beams between leaves (SkyLeafRays.cs).
// The sun's glare (SkyGlare.hlsl) is the composite's too; how much of the sun is seen is worked out into one pixel before it.
// Unity's fog is off while this runs. Made by SkySystem.
[UnityEngine.Scripting.Preserve]     // SkySystem finds it by name
public sealed class SkyAir : ISkyModule
{
    static readonly int HazeId = Shader.PropertyToID("_SkyHaze"), GainId = Shader.PropertyToID("_SkyOpticsGain"), DropId = Shader.PropertyToID("_SkyOpticsDrop"),
        CloudLightId = Shader.PropertyToID("_SkyCloudLight"), RightId = Shader.PropertyToID("_AirRight"), UpId = Shader.PropertyToID("_AirUp"), ForwardId = Shader.PropertyToID("_AirForward"),
        SizeId = Shader.PropertyToID("_AirSize"), DepthParamsId = Shader.PropertyToID("_AirDepthParams"), EyeId = Shader.PropertyToID("_AirEye"), RaysId = Shader.PropertyToID("_AirRays"), RaysBId = Shader.PropertyToID("_AirRaysB"),
        PartsId = Shader.PropertyToID("_AirParts"), DepthId = Shader.PropertyToID("_AirDepth"), SceneId = Shader.PropertyToID("_AirScene"),
        RaysTexId = Shader.PropertyToID("_AirRaysTex"), MoonTexId = Shader.PropertyToID("_AirMoonTex"), RaysOutId = Shader.PropertyToID("_AirRaysOut"), MoonOutId = Shader.PropertyToID("_AirMoonOut"),
        FogOnId = Shader.PropertyToID("_SkyFogOn"), FogId = Shader.PropertyToID("_SkyFogVolume"),
        GlareId = Shader.PropertyToID("_SkyGlareOn"), SeenId = Shader.PropertyToID("_SkyGlareSeen");
    static readonly int NightEyeId = Shader.PropertyToID("_SkyNightEye"), CoverId = Shader.PropertyToID("_SkyCover"), CoverDriftId = Shader.PropertyToID("_SkyCoverDrift");
    static readonly MaterialPropertyBlock s_block = new MaterialPropertyBlock();

    readonly ComputeShader _air;
    readonly Material _composite;
    readonly SkyShadow _shadow;
    readonly SkyFog _fog;
    readonly SkyDust _dust;
    readonly SkyLeafRays _leaves;
    readonly int _kRays, _kFilter;
    MCChunkManager _chunks; float _nextLook;
    bool _on, _clouds, _aurora, _hooked, _tookFog;
    bool _drawn; int _recorded = -1000;
    Scene _fogScene;
    Vector4 _haze, _rays, _raysB;

    [UnityEngine.Scripting.Preserve]
    public SkyAir(ComputeShader air, Shader composite, ComputeShader shadow, ComputeShader fog = null, ComputeShader leafRays = null, ComputeShader dust = null)
    {
        _air = air;
        _kRays = air.FindKernel("CSRays"); _kFilter = air.FindKernel("CSFilter");
        _composite = CoreUtils.CreateEngineMaterial(composite); _shadow = new SkyShadow(shadow); _fog = new SkyFog(fog); _dust = new SkyDust(dust, fog); _leaves = new SkyLeafRays(leafRays);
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
            RenderPipelineManager.beginCameraRendering += SkyboxSun;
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
        float through = SkyWeather.Through, lunar = through * (s.rays ? MoonPower(f.toSun.y, f.toMoon.y, f.moonLit, s.moonGain) : 0f);
        bool solar = f.toSun.y >= -0.13f && (s.rayStrength > 0f || s.beamLift > 0f);
        _rays = new Vector4(through * s.rayStrength, through * s.beamLift, through * s.shaftContrast, s.rays && _clouds && (solar || lunar > 0f) ? 1f : 0f);
        _raysB = new Vector4(s.rayDistanceKm, lunar, s.raySteps, 0f);

        Shader.SetGlobalVector(HazeId, _haze);
        Light light = sky == null ? null : sky.sunLight != null ? sky.sunLight : RenderSettings.sun;
        Vector3 cloudLight = Shader.GetGlobalVector(CloudLightId);
        _shadow.Tick(f, cmd, _clouds ? sky.Get<SkyClouds>() : null, cloudLight, light != null ? -light.transform.forward : cloudLight, s.cloudShadows);
        _fog.Tick(f, cmd, sky, s, new Vector2(_haze.z, _haze.w), Night(f.toSun.y));
        _dust.Tick(f, cmd, sky, s, Night(f.toSun.y));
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

    // The skybox draws the sun, but for the cameras Record comes to: there the composite does (_SkyDiscs.w), it knows what stands before it.
    static readonly int DiscsId = Shader.PropertyToID("_SkyDiscs");
    static void SkyboxSun(ScriptableRenderContext context, Camera camera) => DrawSun(false);
    static void DrawSun(bool inComposite) { var v = Shader.GetGlobalVector(DiscsId); v.w = inComposite ? 1f : 0f; Shader.SetGlobalVector(DiscsId, v); }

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
        float places = _clouds && clouds != null && clouds.WeatherAir != null ? Mathf.Max(0.001f, SkyWeather.Through) * Mathf.Clamp01(f.settings.weather.overcastDims / 0.75f) : 0f;      // never 0: that is another way to colour it; a front is grey from far off too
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
        _shadow.Off(); _fog.Off(); _dust.Off();
        GiveFogBack();
        foreach (int id in s_globals) Shader.SetGlobalVector(id, Vector4.zero);
        if (!_hooked) return;
        RenderPipelineManager.beginContextRendering -= Watch;
        RenderPipelineManager.beginCameraRendering -= SkyboxSun;
        _hooked = false;
    }
    static readonly int[] s_globals = { HazeId, GainId, DropId, NightEyeId, CoverId, CoverDriftId };

    public void Dispose()
    {
        Off();
        foreach (var v in _eyes.Values) v.Release();
        _eyes.Clear();
        CoreUtils.Destroy(_composite); _shadow.Dispose(); _fog.Dispose(); _dust.Dispose();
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
    // ---- the sun's glare: how much of the sun and the moon each camera sees, eased -----------------------------------------

    sealed class Eye
    {
        public readonly RenderTexture[] rt = new RenderTexture[2]; public readonly RTHandle[] handle = new RTHandle[2];
        public int now, frame = -1000;
        public void Release() { for (int i = 0; i < 2; i++) { handle[i]?.Release(); CoreUtils.Destroy(rt[i]); handle[i] = null; rt[i] = null; } }
    }
    readonly System.Collections.Generic.Dictionary<Camera, Eye> _eyes = new();
    readonly System.Collections.Generic.List<Camera> _dead = new();
    const float SeenEase = 0.08f;     // s: leaves twinkle, a branch does not switch the sun off
    const float MoonGlare = 1f;       // the moon's own share is in SkyGlare.hlsl

    // x how strong the glare of the sun is, y of the moon; 0 where it cannot be in or near the picture.
    public static Vector2 Glare(float amount, Vector3 toSun, Vector3 toMoon, float moonLit, Vector3 forward, float halfDiagonal)
    {
        if (amount <= 0f) return Vector2.zero;
        float near = Mathf.Cos(Mathf.Min(1.55f, Mathf.Atan(1.5f * Mathf.Tan(halfDiagonal)) + 0.1f));      // it fades out over 0.3 of half the picture beyond its edge
        float sun = toSun.y > -0.045f && Vector3.Dot(forward, toSun) > near ? amount : 0f;
        float moon = toMoon.y > -0.05f && Vector3.Dot(forward, toMoon) > near ? amount * MoonGlare * moonLit * (1f - SkyCelestial.Smooth(-0.19f, -0.055f, toSun.y)) : 0f;
        return new Vector2(sun, moon > 0.001f ? moon : 0f);
    }

    Eye EyeOf(Camera cam)
    {
        if (!_eyes.TryGetValue(cam, out var v))
        {
            _dead.Clear();
            foreach (var c in _eyes.Keys) if (c == null) _dead.Add(c);
            foreach (var c in _dead) { _eyes[c].Release(); _eyes.Remove(c); }
            _eyes.Add(cam, v = new Eye());
        }
        if (v.rt[0] != null && v.rt[0].IsCreated() && v.rt[1] != null && v.rt[1].IsCreated()) return v;
        v.Release(); v.frame = -1000;
        for (int i = 0; i < 2; i++)
        {
            v.rt[i] = new RenderTexture(1, 1, GraphicsFormat.R16G16B16A16_SFloat, GraphicsFormat.None) { name = "Sky glare, seen", filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            v.rt[i].Create(); v.handle[i] = RTHandles.Alloc(v.rt[i]);
        }
        return v;
    }

    sealed class SeenData { public Material mat; public View view; public Vector4 parts, fogOn, glare; public TextureHandle depth, fog, before; public SkyDust.Result dust; }
    TextureHandle RecordSeen(RenderGraph graph, Camera cam, TextureHandle depth, TextureHandle fog, in View view, Vector4 parts, Vector4 fogOn, SkyDust.Result dust, in SkyFrame f, ref Vector4 glare)
    {
        var eye = EyeOf(cam);
        bool known = !f.jumped && Time.frameCount - eye.frame <= 2;
        eye.frame = Time.frameCount; eye.now ^= 1;
        glare.z = known ? 1f - Mathf.Exp(-Mathf.Max(0f, f.dt) / SeenEase) : 1f;
        using var b = graph.AddRasterRenderPass<SeenData>("Sky glare", out var d);
        TextureHandle to = graph.ImportTexture(eye.handle[eye.now]);
        d.mat = _composite; d.view = view; d.parts = parts; d.fogOn = fogOn; d.glare = glare; d.depth = depth; d.fog = fog; d.before = graph.ImportTexture(eye.handle[eye.now ^ 1]);
        d.dust = dust; b.UseTexture(depth); b.UseTexture(d.before); if (fog.IsValid()) b.UseTexture(fog); dust.Use(b);
        b.UseAllGlobalTextures(true);     // the clouds' picture
        b.SetRenderAttachment(to, 0, AccessFlags.WriteAll);
        b.SetRenderFunc(static (SeenData c, RasterGraphContext ctx) =>
        {
            var m = s_block;
            m.Clear();
            c.view.Set(m);
            m.SetVector(PartsId, c.parts); m.SetVector(FogOnId, c.fogOn); m.SetVector(GlareId, c.glare);
            m.SetTexture(DepthId, (RTHandle)c.depth); m.SetTexture(SeenId, (RTHandle)c.before);
            if (c.fog.IsValid()) m.SetTexture(FogId, (RTHandle)c.fog);
            c.dust.Set(m);
            ctx.cmd.DrawProcedural(Matrix4x4.identity, c.mat, 1, MeshTopology.Triangles, 3, 1, m);
        });
        return to;
    }

    sealed class CompositeData { public Material mat; public View view; public Vector4 haze, set, setB, parts, fogOn, glare; public TextureHandle scene, depth, rays, moon, fog, seen; public SkyLeafRays.Result leaves; public SkyDust.Result dust; }

    public void Record(RenderGraph graph, ContextContainer frameData, in SkyFrame f)
    {
        var cd = frameData.Get<UniversalCameraData>();
        var res = frameData.Get<UniversalResourceData>();
        if (!_on || cd.camera.orthographic || res.isActiveTargetBackBuffer || !res.cameraDepthTexture.IsValid()) return;
        _recorded = Time.frameCount;
        DrawSun(true);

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

        SkyDust.Result dust = _dust.Record(graph, frameData, view.right, view.up, view.forward, view.size, view.depth, view.eye);

        Vector3 r3 = view.right, u3 = view.up;
        float half = Mathf.Atan(Mathf.Sqrt(r3.sqrMagnitude + u3.sqrMagnitude));
        Vector4 glare = Glare(s.sunGlare, f.toSun, f.toMoon, f.moonLit, cd.camera.transform.forward, half);
        // a low sun is looked at without glare too: where it sets
        bool look = glare.x + glare.y > 0f || f.toSun.y < 0.35f && Glare(1f, f.toSun, f.toMoon, 0f, cd.camera.transform.forward, half).x > 0f;
        TextureHandle seen = look ? RecordSeen(graph, cd.camera, res.cameraDepthTexture, fog, view, parts, fogOn, dust, f, ref glare) : TextureHandle.nullHandle;
        glare.w = look ? 1f : 0f;

        TextureHandle from = res.activeColorTexture, to = UniversalRenderer.CreateRenderGraphTexture(graph, desc, "_SkyComposite", false, FilterMode.Bilinear);
        using (var b = graph.AddRasterRenderPass<CompositeData>("Sky composite", out var d))
        {
            d.mat = _composite; d.view = view; d.haze = _haze; d.set = _rays; d.setB = _raysB; d.parts = parts;
            d.scene = from; d.depth = res.cameraDepthTexture; d.rays = rays; d.moon = moon; d.fog = fog; d.fogOn = fogOn; d.leaves = leaves; d.dust = dust; d.glare = glare; d.seen = seen;
            b.UseTexture(from); b.UseTexture(d.depth);
            if (rays.IsValid()) { b.UseTexture(rays); b.UseTexture(moon); }
            if (fog.IsValid()) b.UseTexture(fog);
            leaves.Use(b); dust.Use(b);
            if (seen.IsValid()) b.UseTexture(seen);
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
                c.leaves.Set(m); c.dust.Set(m);
                m.SetVector(GlareId, c.glare); if (c.seen.IsValid()) m.SetTexture(SeenId, (RTHandle)c.seen);
                ctx.cmd.DrawProcedural(Matrix4x4.identity, c.mat, 0, MeshTopology.Triangles, 3, 1, m);
            });
        }
        // The last camera of a stack may go on in the new picture; the others hand theirs to the next one.
        if (cd.resolveFinalTarget) res.cameraColor = to;
        else graph.AddCopyPass(to, from, "Sky composite, back");
    }
}
