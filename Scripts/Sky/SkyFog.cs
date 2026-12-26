using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Ground fog where the weather has it (SkyWeatherGrid.Ground), owned and ticked by SkyAir. The land under it is the grid the WindSystem has anyway: 4 km of
// ground heights round the camera; no terrain work, no readback. SkyFog.compute makes a volume of it for each camera; the composite puts it over the picture and
// transparent things can look it up (SkyFog.hlsl). Without fog near the camera nothing is dispatched and the textures are freed.
public sealed class SkyFog : IDisposable
{
    public const int Map = WindSystem.GridSize, Weather = SkyWeatherGrid.N, Slices = 64, Pixels = 8;
    const float kSeconds = 45f, kQuick = 3.5f;      // from nothing to the thickest; when the weather was set by hand
    const float kThick = 0.045f;          // 1 / m at the floor of the thickest fog: sight of some 90 m
    const float kNone = 0.01f, kReach = 2200f, kFastest = 2.5f;

    static readonly int s_on = Id("_SkyFogOn"), s_volume = Id("_SkyFogVolume"), s_noiseOut = Id("_FogNoiseOut"), s_noise = Id("_FogNoise"), s_ground = Id("_FogGround"), s_lowIn = Id("_FogLowIn"), s_lowOut = Id("_FogLowOut"),
        s_low = Id("_FogLow"), s_weather = Id("_FogWeather"), s_mapOut = Id("_FogMapOut"), s_shadeOut = Id("_FogShadeOut"), s_area = Id("_FogArea"), s_weatherArea = Id("_FogWeatherArea"), s_look = Id("_FogLook"),
        s_drift = Id("_FogDrift"), s_sunDir = Id("_FogSunDir"), s_map = Id("_FogMap"), s_shade = Id("_FogShade"), s_volumeOut = Id("_FogVolumeOut"), s_sunOut = Id("_FogSunOut"), s_right = Id("_FogRight"), s_up = Id("_FogUp"), s_forward = Id("_FogForward"),
        s_eye = Id("_FogEye"), s_size = Id("_FogSize"), s_edge = Id("_FogEdge"), s_sun = Id("_FogSun"), s_sky = Id("_FogSky"), s_trees = Id("_FogShadow"), s_treesOn = Id("_FogShadowOn"), s_cloudShadow = Id("_SkyShadowMap");
    static int Id(string s) => Shader.PropertyToID(s);

    readonly ComputeShader _cs;
    readonly int _kNoise, _kLow, _kBlur, _kMap, _kVolume;
    RenderTexture _noise, _lowRaw, _low, _map, _shade;
    Texture2D _groundTex, _weatherTex;
    readonly float[] _fog = new float[Weather * Weather];
    float[] _moved;
    Vector2[] _pixels;
    float[] _ground;
    Vector2 _corner; float _size; bool _hasFog, _hooked;
    float _wait, _clear, _in; bool _moving;
    // what the ground was made of
    object _of; double _ofX = double.NaN, _ofZ, _ofOriginX, _ofOriginZ; int _ofRevision = -1;
    Vector4 _area, _look, _drift, _sunDir, _edge, _sun, _sky;

    public bool On { get; private set; }     // there is fog near the camera

    public SkyFog(ComputeShader cs)
    {
        _cs = cs;
        Shader.SetGlobalVector(s_on, Vector4.zero);
        if (cs == null) return;
        _kNoise = cs.FindKernel("CSNoise"); _kLow = cs.FindKernel("CSLow"); _kBlur = cs.FindKernel("CSLowBlur"); _kMap = cs.FindKernel("CSMap"); _kVolume = cs.FindKernel("CSVolume");
    }

    // After the clouds' shadow was made. edge: xy where the world fades into the sky, m; night 0..1.
    public void Tick(in SkyFrame f, CommandBuffer cmd, SkySystem sky, SkyAirSettings s, Vector2 edge, float night)
    {
        var weather = sky != null ? sky.Get<SkyWeather>() : null; var grid = weather != null ? weather.Grid : null;
        if (_cs == null || grid == null || grid.Size <= 0f || s.fogAmount <= 0f) { Off(); return; }
        // the weather's fog comes and goes slowly: looked at a few times a second, but followed in every frame while it changes, or the picture steps
        _wait -= f.dt; _clear += f.dt;
        if (f.jumped || !_hasFog) { Follow(grid.Ground, grid.Corner, grid.Size, 1f); _hasFog = true; _wait = 0f; _moving = false; }
        bool quick = weather.Hurried, renew = _wait <= 0f || _moving || quick;
        if (renew) { _moving = Follow(grid.Ground, grid.Corner, grid.Size, f.dt / (quick ? kQuick : kSeconds)); if (_wait <= 0f) _wait = 0.25f; }
        float near = Near(f.camera) * s.fogAmount;
        On = near > kNone && TakeGround(f, cmd);
        // the last of it goes softly, too: below kNone nothing is drawn
        float there = Mathf.Clamp01((near - kNone) / (2f * kNone)); if (there != _in) { _in = there; renew = true; }
        if (!On) { Hook(false); if (_clear > 10f) Free(); return; }
        _clear = 0f; Hook(true);

        Textures(cmd, ref renew);
        if (renew)
        {
            if (_pixels == null) _pixels = new Vector2[Weather * Weather];
            for (int i = 0; i < _fog.Length; i++) _pixels[i] = new Vector2(_fog[i] * s.fogAmount * _in, WeatherRules.FogHeight(_fog[i]));
            _weatherTex.SetPixelData(_pixels, 0); _weatherTex.Apply(false);
        }
        Vector3 wind = Vector3.ClampMagnitude(weather.Wind(0), kFastest) * s.fogDrift;
        _drift += new Vector4(wind.x, 0.06f * s.fogDrift, wind.z, 0.6f * s.fogDrift) * f.dt;
        Sunlight(f, sky, night, out _sun, out _sunDir); _sunDir.w = 1f; _sky = Skylight(f, night);
        _look = new Vector4(kThick, s.fogHeight, 1f, 0.8f); _edge = new Vector4(edge.x, edge.y, 0f, 0f);

        cmd.SetComputeVectorParam(_cs, s_area, _area); cmd.SetComputeVectorParam(_cs, s_weatherArea, new Vector4(_corner.x * 1000f, _corner.y * 1000f, _size * 1000f, 0f));
        cmd.SetComputeVectorParam(_cs, s_look, _look); cmd.SetComputeVectorParam(_cs, s_drift, _drift); cmd.SetComputeVectorParam(_cs, s_sunDir, _sunDir);
        cmd.SetComputeTextureParam(_cs, _kMap, s_low, _low); cmd.SetComputeTextureParam(_cs, _kMap, s_weather, _weatherTex); cmd.SetComputeTextureParam(_cs, _kMap, s_noise, _noise);
        cmd.SetComputeTextureParam(_cs, _kMap, s_ground, _groundTex); cmd.SetComputeTextureParam(_cs, _kMap, s_mapOut, _map); cmd.SetComputeTextureParam(_cs, _kMap, s_shadeOut, _shade);
        Texture clouds = Shader.GetGlobalTexture(s_cloudShadow);
        cmd.SetComputeTextureParam(_cs, _kMap, s_cloudShadow, clouds != null ? clouds : Texture2D.whiteTexture);
        cmd.DispatchCompute(_cs, _kMap, Map / 8, Map / 8, 1);
        _cs.SetTexture(_kVolume, s_map, _map); _cs.SetTexture(_kVolume, s_shade, _shade); _cs.SetTexture(_kVolume, s_noise, _noise);     // a graph's pass takes only its own textures
    }

    // ---- where there is fog -------------------------------------------------------------------------------------------

    // Brings the fog shown nearer to the weather's by a share of the whole; false: it is there. The weather's map moves by whole cells with the camera: what was shown
    // stays in its place. By the root of it: the first fog fills a view much faster than the last.
    public bool Follow(Vector4[] want, Vector2 corner, float size, float step)
    {
        float cell = size / Weather; bool still = true;
        if (size != _size || !_hasFog) step = 1f;
        else if (corner != _corner)
        {
            int dx = Mathf.RoundToInt((corner.x - _corner.x) / cell), dz = Mathf.RoundToInt((corner.y - _corner.y) / cell);
            if (_moved == null) _moved = new float[_fog.Length];
            for (int j = 0; j < Weather; j++)
                for (int i = 0; i < Weather; i++)
                {
                    int x = i + dx, z = j + dz, c = j * Weather + i;
                    _moved[c] = x >= 0 && z >= 0 && x < Weather && z < Weather ? _fog[z * Weather + x] : Mathf.Clamp01(want[c].x);
                }
            Array.Copy(_moved, _fog, _fog.Length); still = false;
        }
        _corner = corner; _size = size;
        for (int i = 0; i < _fog.Length; i++)
        {
            float to = Mathf.Clamp01(want[i].x), now = _fog[i]; if (now == to) continue;
            float a = Mathf.Sqrt(now), b = Mathf.Sqrt(to); still = false;
            if (Mathf.Abs(b - a) <= step) _fog[i] = to; else { a += b > a ? step : -step; _fog[i] = a * a; }
        }
        _hasFog = true;
        return !still;
    }

    // The thickest of the cells that can be seen as fog from here.
    public float Near(Vector3 camera)
    {
        if (_size <= 0f) return 0f;
        float cell = _size / Weather; int r = Mathf.CeilToInt(0.001f * kReach / cell) + 1;
        int x = Mathf.FloorToInt((camera.x * 0.001f - _corner.x) / cell), z = Mathf.FloorToInt((camera.z * 0.001f - _corner.y) / cell);
        float most = 0f;
        for (int j = Mathf.Max(0, z - r); j <= Mathf.Min(Weather - 1, z + r); j++)
            for (int i = Mathf.Max(0, x - r); i <= Mathf.Min(Weather - 1, x + r); i++) most = Mathf.Max(most, _fog[j * Weather + i]);
        return most;
    }

    // ---- the land under it --------------------------------------------------------------------------------------------

    // World y of the ground on the WindSystem's grid, made again when that grid moves or the terrain changes. Without a WindSystem: level, at the ground
    // under the camera.
    bool TakeGround(in SkyFrame f, CommandBuffer cmd)
    {
        var w = WindSystem.Active;
        if (w != null && w.Model != null)
        {
            var r = w.Latest;
            if (r == null) return false;                // a second after the start
            var q = r.req;
            if (_groundTex != null && _low != null && _low.IsCreated() && ReferenceEquals(_of, q.model) && _ofX == q.x0 && _ofZ == q.z0 && _ofRevision == q.terrainRevision && _ofOriginX == q.originX && _ofOriginZ == q.originZ) return true;
            _of = q.model; _ofX = q.x0; _ofZ = q.z0; _ofRevision = q.terrainRevision; _ofOriginX = q.originX; _ofOriginZ = q.originZ;
            if (_ground == null) _ground = new float[Map * Map];
            float width = (float)(q.cell * q.nx);
            _area = new Vector4((float)(q.x0 - q.originX), (float)(q.z0 - q.originZ), width, Map);
            var own = WindField.Instance != null ? WindField.Instance.ground : null;     // a lab whose scene lies lower than the world by one number
            float cx = _area.x + 0.5f * width, cz = _area.y + 0.5f * width, down = own != null ? w.Ground(cx, cz) - own(cx, cz) : 0f;
            for (int i = 0; i < _ground.Length; i++) _ground[i] = r.samples[i].ground - down;
            if (own == null) TakeOffMap(q.model, q.x0, q.z0, q.cell);
        }
        else
        {
            const float cell = 32f, half = 0.5f * cell * Map;
            if (_groundTex != null && _low != null && _low.IsCreated() && ReferenceEquals(_of, this) && Mathf.Max(Mathf.Abs(f.camera.x - _area.x - half), Mathf.Abs(f.camera.z - _area.y - half)) < 0.25f * half) return true;
            _of = this;
            _area = new Vector4(Mathf.Round(f.camera.x / cell) * cell - half, Mathf.Round(f.camera.z / cell) * cell - half, 2f * half, Map);
            float y = Physics.Raycast(f.camera + Vector3.up, Vector3.down, out RaycastHit hit, 1000f, ~0, QueryTriggerInteraction.Ignore) ? hit.point.y : f.seaLevel;
            if (_ground == null) _ground = new float[Map * Map];
            for (int i = 0; i < _ground.Length; i++) _ground[i] = y;
        }
        if (_groundTex == null) _groundTex = new Texture2D(Map, Map, TextureFormat.RFloat, false, true) { name = "Sky fog, ground", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        _groundTex.SetPixelData(_ground, 0); _groundTex.Apply(false);
        Make(ref _lowRaw, "Sky fog, low 1", GraphicsFormat.R32G32_SFloat); Make(ref _low, "Sky fog, low", GraphicsFormat.R32G32_SFloat);
        cmd.SetComputeTextureParam(_cs, _kLow, s_ground, _groundTex); cmd.SetComputeTextureParam(_cs, _kLow, s_lowOut, _lowRaw);
        cmd.DispatchCompute(_cs, _kLow, Map / 8, Map / 8, 1);
        cmd.SetComputeTextureParam(_cs, _kBlur, s_lowIn, _lowRaw); cmd.SetComputeTextureParam(_cs, _kBlur, s_lowOut, _low);
        cmd.DispatchCompute(_cs, _kBlur, Map / 8, Map / 8, 1);
        return true;
    }

    // In the game the terrain stands at its own height, without the world map's. That is smooth: every eighth cell and a blend between.
    void TakeOffMap(WindModel m, double x0, double z0, double cell)
    {
        const int step = 8, n = Map / step + 1;
        var map = new float[n * n];
        for (int j = 0; j < n; j++) for (int i = 0; i < n; i++) map[j * n + i] = m.MapElevation(x0 + i * step * cell, z0 + j * step * cell);
        for (int j = 0; j < Map; j++)
            for (int i = 0; i < Map; i++)
            {
                float x = (i + 0.5f) / step, z = (j + 0.5f) / step; int a = (int)x, b = (int)z, c = b * n + a; x -= a; z -= b;
                _ground[j * Map + i] -= (map[c] * (1f - x) + map[c + 1] * x) * (1f - z) + (map[c + n] * (1f - x) + map[c + n + 1] * x) * z;
            }
    }

    // ---- its light ----------------------------------------------------------------------------------------------------

    // The sun's or the moon's on the air near the ground, scene brightness, and the way to it, w 1 = the sun; SkyLeafRays has the same.
    internal static void Sunlight(in SkyFrame f, SkySystem sky, float night, out Vector4 light, out Vector4 dir)
    {
        float dip = SkyAirTable.Horizon(Mathf.Min(f.cameraKm, 4f)) - SkyAirTable.Horizon(0.002f);
        bool sun = SkyCelestial.PickLight(sky.SunIrradiance, sky.MoonIrradiance, f.toSun.y - dip, out Vector3 l);
        Vector3 to = f.toMoon;
        if (sun) { to = f.toSun; to.y = SkyCelestial.Apparent(to.y, dip); to.Normalize(); }
        dir = new Vector4(to.x, to.y, to.z, sun ? 1f : 0f);
        l *= f.exposure * Mathf.PI * (sun ? 0.6f : 4f);              // like the land: less of the sun than there is, more of the moon
        light = Grey(l, 0.3f * night);
    }
    internal static Vector4 Skylight(in SkyFrame f, float night)
    {
        var a = f.settings.atmosphere;
        // the mean light of the sky, without the share of it that the land gets
        var p = RenderSettings.ambientProbe; float k = 1.2f * (1f + 1.4f * night);
        if (a.driveAmbient) k /= Mathf.Max(1e-4f, a.ambientStrength * SkySystem.SkyOnScene(a, f.toSun.y));
        return Grey(new Vector3(p[0, 0], p[1, 0], p[2, 0]) * k, 0.3f * night);
    }
    static Vector4 Grey(Vector3 c, float share) { float g = 0.2126f * c.x + 0.7152f * c.y + 0.0722f * c.z; return Vector3.Lerp(c, new Vector3(g, g, g), share); }

    // ---- a camera -----------------------------------------------------------------------------------------------------

    sealed class Data { public SkyFog fog; public ComputeShader cs; public int kernel, x, y; public Vector4 right, up, forward, eye, size, edge, sun, sky, trees, on; public TextureHandle volume, sunVolume, shadow; }

    // The view's rays as SkyAir has them. beams: SkyLeafRays puts the trees' shadow in, from sunVolume. on: what the composite gets as _SkyFogOn.
    public TextureHandle Record(RenderGraph graph, ContextContainer frameData, Vector4 right, Vector4 up, Vector4 forward, bool beams, out Vector4 on, out TextureHandle sunVolume)
    {
        on = Vector4.zero; sunVolume = TextureHandle.nullHandle;
        if (!On || _map == null || !_map.IsCreated()) return TextureHandle.nullHandle;
        var cd = frameData.Get<UniversalCameraData>(); var res = frameData.Get<UniversalResourceData>(); var shadows = frameData.Get<UniversalShadowData>();
        int w = (cd.cameraTargetDescriptor.width + Pixels - 1) / Pixels, h = (cd.cameraTargetDescriptor.height + Pixels - 1) / Pixels;
        // to the world's end on its diagonal
        float far = Mathf.Min(cd.camera.farClipPlane, _edge.y > 0f ? Mathf.Min(1.25f * _edge.y, 4000f) : 4000f);
        using var b = graph.AddComputePass<Data>("Sky fog", out var d);
        var desc = new TextureDesc(w, h)
        {
            name = "Sky fog", dimension = TextureDimension.Tex3D, slices = Slices, format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
        };
        var volume = graph.CreateTexture(desc);
        desc.name = "Sky fog, sun"; desc.format = GraphicsFormat.R16G16_SFloat;
        d.sunVolume = sunVolume = graph.CreateTexture(desc);
        Vector3 at = cd.camera.transform.position;
        d.fog = this; d.cs = _cs; d.kernel = _kVolume; d.x = (w + 7) / 8; d.y = (h + 7) / 8; d.volume = volume;
        d.right = right; d.up = up; d.forward = forward; d.eye = new Vector4(at.x, at.y, at.z, far); d.size = new Vector4(w, h, Slices, 0f); d.edge = _edge; d.sun = _sun; d.sky = _sky;
        d.on = on = new Vector4(1f, 1f / far, Slices, 1f / Slices);
        // the scene's shadow map, where there is one: trees throw their shadow into the fog
        bool trees = !beams && shadows.supportsMainLightShadows && res.mainShadowsTexture.IsValid() && cd.maxShadowDistance > 0f;
        d.shadow = trees ? res.mainShadowsTexture : graph.defaultResources.blackTexture;
        d.trees = trees ? new Vector4(1f, cd.maxShadowDistance, shadows.mainLightShadowmapWidth, shadows.mainLightShadowmapHeight) : Vector4.zero;
        b.UseTexture(d.shadow); b.UseTexture(volume, AccessFlags.WriteAll); b.UseTexture(sunVolume, AccessFlags.WriteAll);
        b.AllowGlobalStateModification(true); b.SetGlobalTextureAfterPass(volume, s_volume);
        b.SetRenderFunc(static (Data r, ComputeGraphContext ctx) =>
        {
            var cmd = ctx.cmd; var cs = r.cs; int k = r.kernel; var g = r.fog;
            cmd.SetComputeVectorParam(cs, s_area, g._area); cmd.SetComputeVectorParam(cs, s_look, g._look); cmd.SetComputeVectorParam(cs, s_drift, g._drift); cmd.SetComputeVectorParam(cs, s_sunDir, g._sunDir);
            cmd.SetComputeVectorParam(cs, s_right, r.right); cmd.SetComputeVectorParam(cs, s_up, r.up); cmd.SetComputeVectorParam(cs, s_forward, r.forward); cmd.SetComputeVectorParam(cs, s_eye, r.eye); cmd.SetComputeVectorParam(cs, s_size, r.size);
            cmd.SetComputeVectorParam(cs, s_edge, r.edge); cmd.SetComputeVectorParam(cs, s_sun, r.sun); cmd.SetComputeVectorParam(cs, s_sky, r.sky); cmd.SetComputeVectorParam(cs, s_treesOn, r.trees);
            cmd.SetComputeTextureParam(cs, k, s_trees, r.shadow); cmd.SetComputeTextureParam(cs, k, s_volumeOut, r.volume); cmd.SetComputeTextureParam(cs, k, s_sunOut, r.sunVolume);
            cmd.DispatchCompute(cs, k, r.x, r.y, 1);
            cmd.SetGlobalVector(s_on, r.on);                 // for this camera's transparent things
        });
        return volume;
    }

    // Another camera, one without the sky's passes, must not see this one's fog.
    static void Forget(ScriptableRenderContext context, Camera camera) => Shader.SetGlobalVector(s_on, Vector4.zero);
    void Hook(bool on)
    {
        if (on == _hooked) return;
        _hooked = on;
        if (on) RenderPipelineManager.beginCameraRendering += Forget;
        else { RenderPipelineManager.beginCameraRendering -= Forget; Shader.SetGlobalVector(s_on, Vector4.zero); }
    }

    // ---- life ---------------------------------------------------------------------------------------------------------

    void Textures(CommandBuffer cmd, ref bool renew)
    {
        Make(ref _map, "Sky fog, map", GraphicsFormat.R32G32B32A32_SFloat); Make(ref _shade, "Sky fog, shade", GraphicsFormat.R16G16_SFloat);
        if (_weatherTex == null) { _weatherTex = new Texture2D(Weather, Weather, TextureFormat.RGFloat, false, true) { name = "Sky fog, weather", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave }; renew = true; }
        if (_noise != null && _noise.IsCreated()) return;
        if (_noise == null)
            _noise = new RenderTexture(new RenderTextureDescriptor(64, 64, GraphicsFormat.R16_SFloat, 0) { dimension = TextureDimension.Tex3D, volumeDepth = 64, enableRandomWrite = true, msaaSamples = 1 })
                { name = "Sky fog, noise", filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
        _noise.Create();
        cmd.SetComputeTextureParam(_cs, _kNoise, s_noiseOut, _noise);
        cmd.DispatchCompute(_cs, _kNoise, 16, 16, 16);
    }
    static void Make(ref RenderTexture t, string name, GraphicsFormat format)
    {
        if (t != null && t.IsCreated()) return;
        if (t == null)
            t = new RenderTexture(new RenderTextureDescriptor(Map, Map, format, 0) { enableRandomWrite = true, msaaSamples = 1, useMipMap = false }) { name = name, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        t.Create();
    }

    public void Off() { On = false; _hasFog = false; Hook(false); Free(); }
    void Free()
    {
        if (_noise == null && _groundTex == null) return;
        foreach (var t in new[] { _noise, _lowRaw, _low, _map, _shade }) if (t != null) { t.Release(); CoreUtils.Destroy(t); }
        _noise = _lowRaw = _low = _map = _shade = null;
        CoreUtils.Destroy(_groundTex); CoreUtils.Destroy(_weatherTex); _groundTex = _weatherTex = null; _of = null;
    }
    public void Dispose() => Off();
}
