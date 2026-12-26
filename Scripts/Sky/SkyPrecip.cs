using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// Rain and snow (SkyWeather owns it). Far: what falls out of the clouds is a map seen from above (SkyPrecip.compute CSSource, renewed in strips), out of which
// the curtains of every camera are marched at a quarter of its size and read back for the ground near the camera (RainAt). Near: drops and flakes in a box round
// the camera, carried by _WindTex; in a dust storm no rain falls and the same box holds sand. When nothing can fall nothing is dispatched, drawn or kept.
public sealed class SkyPrecip
{
    public const int MapSize = 1024, Strip = 64, Ground = 32, Cover = 32;
    const float kMapKm = 172f, kGroundCell = 0.5f, kCoverCell = 1.5f, kFull = 0.28f;   // kFull: extinction per km that counts as pouring
    const int kRays = 12;

    internal static Func<float, float, float> groundHeight;

    static readonly int
        kSource = Id("_PrSource"), kWeatherArea = Id("_PrWeatherArea"), kWeather = Id("_PrWeather"), kSourceOut = Id("_PrSourceOut"), kGround = Id("_PrGround"), kGroundAt = Id("_PrGroundAt"),
        kRight = Id("_PrRight"), kUp = Id("_PrUp"), kForward = Id("_PrForward"), kSize = Id("_PrSize"), kEye = Id("_PrEye"), kDepthParams = Id("_PrDepthParams"), kDepth = Id("_PrDepth"),
        kColorIn = Id("_PrColorIn"), kSunIn = Id("_PrSunIn"), kColorOut = Id("_PrColorOut"), kSunOut = Id("_PrSunOut"), kCloudData = Id("_SkyCloudData"),
        kDrops = Id("_PrDrops"), kCover = Id("_PrCover"), kBoxMin = Id("_PrBoxMin"), kBoxSize = Id("_PrBoxSize"), kMove = Id("_PrMove"), kWind = Id("_PrWind"), kWindTex = Id("_WindTex"),
        kDraw = Id("_PrDraw"), kWhite = Id("_PrWhite"), kCamera = Id("_PrCamera"), kBox = Id("_PrBox"), kLightGain = Id("_PrLight"), kSunGain = Id("_PrSunLight"), kUpLight = Id("_PrUpLight"), kSideLight = Id("_PrSideLight"), kSand = Id("_PrSand"), kSandLight = Id("_PrSandLight"), kSandRun = Id("_PrSandRun"), kNear = Id("_PrNear"), kStorm = Id("_PrStorm"), kDevils = Id("_PrDevils"), kAhead = Id("_PrAhead"), kVeil = Id("_SnowVeil"), kVeilRun = Id("_SnowVeilRun"), kVeilLight = Id("_SnowVeilLight"),
        kL = Id("_SkyFallL"), kG = Id("_SkyFallG"), kD = Id("_SkyFallD"), kN = Id("_SkyFallN"), kFall = Id("_SkyRainFall"), kLook = Id("_SkyRainLook"), kArea = Id("_SkyRainArea"), kMap = Id("_SkyRainMap"),
        kOutTex = Id("_SkyPrecipTex"), kOutSun = Id("_SkyPrecipSun"), kOutSize = Id("_SkyPrecipSize");
    static int Id(string s) => Shader.PropertyToID(s);

    readonly ComputeShader _cs;
    readonly Material _material;
    readonly int _reset, _source, _ground, _curtain, _blur, _particles;

    public float Rain { get; private set; }      // at the camera, 0..1, eased
    public float Snow { get; private set; }
    public bool Curtains { get; private set; }   // something falls within sight
    public int Particles { get; private set; }

    public SkyPrecip(ComputeShader compute, Shader drops)
    {
        if (drops != null) _material = new Material(drops) { hideFlags = HideFlags.HideAndDontSave };
        _onRead = OnRead;
        Shader.SetGlobalVector(kOutSize, Vector4.zero);
        if (compute == null || !SystemInfo.supportsComputeShaders) return;
        _cs = UnityEngine.Object.Instantiate(compute); _cs.hideFlags = HideFlags.HideAndDontSave;
        _reset = _cs.FindKernel("CSReset"); _source = _cs.FindKernel("CSSource"); _ground = _cs.FindKernel("CSGround");
        _curtain = _cs.FindKernel("CSCurtain"); _blur = _cs.FindKernel("CSBlur"); _particles = _cs.FindKernel("CSParticles");
    }

    public void Dispose()
    {
        Off();
        CoreUtils.Destroy(_material); CoreUtils.Destroy(_cs);
    }

    // Free everything: there is no rain.
    public void Off()
    {
        FreeMaps(); FreeDrops();
        Rain = Snow = _fallsRain = _fallsSnow = 0f; Curtains = false;
        Shader.SetGlobalVector(kOutSize, Vector4.zero);
    }

    void FreeMaps()
    {
        _generation++;      // answers on their way are for a map that is gone
        for (int i = 0; i < 2; i++) if (_maps[i] != null) { _handles[i]?.Release(); _handles[i] = null; _maps[i].Release(); CoreUtils.Destroy(_maps[i]); _maps[i] = null; }
        _groundBuffer?.Release(); _groundBuffer = null;
        _strip = 0; _mapReady = _answered = false; Curtains = false;
    }

    // ---- frame --------------------------------------------------------------------------------------------------------

    double _seconds;
    float _idle, _seaLevel, _fallsRain, _fallsSnow, _sandRun;

    internal void Tick(in SkyFrame f, SkyWeatherSettings s, SkyWeather w, CommandBuffer cmd, bool now, bool cut)
    {
        _seconds += f.dt; _seaLevel = f.seaLevel;
        bool can = s.precipitation && s.strength > 0f && w.Grid.Wettest > 0.02f;
        if (can && _cs != null && SkyWeather.Clouds.On) { Constants(f, s, w); Sweep(f, w, cmd, now); }
        else if (_maps[0] != null) FreeMaps();
        if (!Curtains || !_mapReady) Shader.SetGlobalVector(kOutSize, Vector4.zero);

        Vector2 want = s.precipitation ? Falling(f.camera, w.Grid) : Vector2.zero;
        if (s.precipitation && SkyWeather.Clouds.On && w.Hand.Falls >= 0f) want = new Vector2(Mathf.Max(0f, w.Hand.rain), Mathf.Max(0f, w.Hand.snow));
        float ease = cut ? 1f : 1f - Mathf.Exp(-f.dt / (w.Hurried ? 0.5f : 1.5f));
        _fallsRain = Settle(_fallsRain, want.x, ease); _fallsSnow = Settle(_fallsSnow, want.y, ease);
        float left = SkyDust.RainLeft(f.camera); Rain = _fallsRain * left; Snow = _fallsSnow * left;      // by hand too: none in thick dust
        float storm = s.precipitation ? SkyDust.SnowAt(f.camera) : 0f; if (storm > 0f) { Rain *= 1f - SkyDust.AnyCover; Snow = Mathf.Max(Snow, storm); }      // a snowstorm brings its own, whatever the clouds do
        Drops(f, s, w, cmd, cut);
    }
    static float Settle(float a, float b, float t) { a = Mathf.Lerp(a, b, t); return a < 0.002f && b <= 0f ? 0f : a; }

    // ---- what falls, seen from above ------------------------------------------------------------------------------------

    readonly RenderTexture[] _maps = new RenderTexture[2];
    readonly RTHandle[] _handles = new RTHandle[2];
    readonly Vector4[] _areas = new Vector4[2];
    readonly Vector4[] _l = new Vector4[SkyClouds.LayerCount], _g = new Vector4[kRains], _d = new Vector4[kRains], _n = new Vector4[2 * kRains];
    // Falls together: out of the low clouds, the high, the middle ones, the storm (CL_RAIN_OF of SkyPrecip.hlsl). Each is carried by one of its layers.
    const int kRains = 4;
    static readonly int[] s_rainOf = { 0, 0, 0, 2, 2, 3, 1, 1 }, s_by = { 0, 7, 4, SkyClouds.StormLayer }, s_byFixed = { 0, 6, 3, SkyClouds.StormLayer };
    GraphicsBuffer _groundBuffer;
    readonly Action<AsyncGPUReadbackRequest> _onRead;
    int _strip, _back, _generation;
    bool _mapReady, _reading, _answered, _whole;
    readonly float[] _base = new float[kRains];
    float _lowest = 100f;      // km, the lowest cloud that is not ice
    readonly float[] _groundData = new float[2 * Ground * Ground + 1];
    int _askedOf;
    Vector4 _askedAt, _groundPlace;      // xy first cell (world km), z cell, w altitude

    // PRECIP_MODE 1: who rains, by kind
    public static float Eligible(int kind) => kind switch { 6 => 1f, 10 => 1f, 7 => 0.65f, 2 => 0.34f, 3 => 0.34f, 4 => 0.30f, 5 => 0.08f, 8 => 0.08f, 9 => 0.08f, _ => 0.26f };
    static bool Ice(int kind) => kind == 5 || kind == 8 || kind == 9;
    static float Frac(double x) => (float)(x - Math.Floor(x));

    // The wind that the land makes of the weather's. Under the clouds, 300 m over the ground, km/s: half of what the curtains lean with. It is the camera's for
    // all of them, so it goes there in half a minute and nothing swings when the camera moves. _lift: up or down at the camera, m/s, for drops and flakes.
    Vector2 _under, _underWanted;
    float _underShare, _lift, _liftWanted;
    int _windIn;
    bool _hasUnder;
    void TerrainWind(in SkyFrame f)
    {
        if (--_windIn <= 0)
        {
            _windIn = 8;
            var wind = WindSystem.Active;
            WindSample high = default;
            _hasUnder = wind != null && wind.Sample(f.camera, 300f, out high);
            if (_hasUnder)
            {
                _underWanted = new Vector2(high.velocity.x, high.velocity.z) * 0.001f;
                if (_underShare <= 0f) _under = _underWanted;
                wind.Sample(f.camera, 10f, out WindSample low); _liftWanted = Mathf.Clamp(low.velocity.y, -4f, 4f);
            }
            else _liftWanted = 0f;
        }
        _under = Vector2.Lerp(_under, _underWanted, 1f - Mathf.Exp(-f.dt / 25f));
        _underShare = Mathf.MoveTowards(_underShare, _hasUnder ? 0.5f : 0f, f.dt / 40f);
        _lift = Mathf.Lerp(_lift, _liftWanted, 1f - Mathf.Exp(-f.dt));
    }
    void Constants(in SkyFrame f, SkyWeatherSettings s, SkyWeather w)
    {
        TerrainWind(f);
        double x = f.camera.x * 0.001, y = f.camera.z * 0.001, inv = 1.0 / Mathf.Max(0.2f, s.snowFlurryScale);
        _lowest = 100f;
        for (int k = 0; k < kRains; k++) _g[k] = new Vector4(0f, 0f, 100f, 0f);
        for (int k = 0; k < SkyClouds.LayerCount; k++)
        {
            SkyCloudLayer d = SkyWeather.Clouds.Layer(k);
            bool on = d.coverage > 0f && d.density > 0f, ice = Ice(d.kind);
            _l[k] = new Vector4(on ? Eligible(d.kind) : 0f, 0f, ice ? 0.35f : 1f, ice ? 0.28f : 0.25f);
            if (!on) continue;
            ref Vector4 g = ref _g[s_rainOf[k]];
            g.x = 1f; g.z = Mathf.Min(g.z, d.baseKm); if (ice) g.y = s.virgaKm;
            if (!ice) _lowest = Mathf.Min(_lowest, d.baseKm);
        }
        float ease = 1f - Mathf.Exp(-f.dt / 6f);
        for (int k = 0; k < kRains; k++)
        {
            // a lower cloud that comes in brings the top of the curtains down slowly
            if (_g[k].x <= 0f) { _base[k] = 0f; _g[k].z = 0f; }
            else _g[k].z = _base[k] = _base[k] > 0f && !f.jumped ? Mathf.Lerp(_base[k], _g[k].z, ease) : _g[k].z;
            int by = SkyWeather.Clouds.Driven ? s_by[k] : s_byFixed[k];
            SkyCloudLayer d = SkyWeather.Clouds.Layer(by);
            // it falls behind the cloud: the prototype's 0.34 km a km, for a wind of 12 m/s
            Vector2 carry = Vector2.Lerp(d.windKmPerS, _under, _underShare);
            float speed = carry.magnitude;
            Vector2 lean = speed > 1e-6f ? carry / speed * (0.34f * Mathf.Clamp(speed / 0.012f, 0f, 2f)) : Vector2.zero;
            _d[k] = new Vector4(lean.x, lean.y, 1f, 0f);
            Vector2 moved = SkyWeather.Clouds.Displacement(by);
            double a = x - moved.x, b = y - moved.y;
            _n[2 * k] = new Vector4(Frac(a / 4.8), Frac(b / 4.8), Frac(a * inv / 14.0), Frac(b * inv / 14.0));
            _n[2 * k + 1] = new Vector4(Frac(a * inv / 6.8), Frac(b * inv / 6.8), Frac(a * inv / 2.2), Frac(b * inv / 2.2));
        }
        double fall = _seconds * s.fallSpeed;
        Shader.SetGlobalVectorArray(kL, _l); Shader.SetGlobalVectorArray(kG, _g); Shader.SetGlobalVectorArray(kD, _d); Shader.SetGlobalVectorArray(kN, _n);
        Shader.SetGlobalVector(kFall, new Vector4(Frac(fall / 17.0), Frac(fall / 8.1), Frac(fall / 6.5), s.evaporation));
        // the curtains and the ground near the camera read the temperature where they are
        Shader.SetGlobalTexture(kWeather, w.RainMap); Shader.SetGlobalVector(kWeatherArea, new Vector4(w.Grid.Corner.x, w.Grid.Corner.y, w.Grid.Size, 0f));
        Shader.SetGlobalVector(kLook, new Vector4(s.strength * SkyWeather.Through, s.snowPatchiness, s.snowFlurryScale, s.readiness));
    }

    void Sweep(in SkyFrame f, SkyWeather w, CommandBuffer cmd, bool now)
    {
        if (_maps[0] == null)
        {
            for (int i = 0; i < 2; i++)
            {
                _maps[i] = new RenderTexture(MapSize, MapSize, 0, GraphicsFormat.R16G16B16A16_SFloat)
                {
                    name = "Sky rain map", enableRandomWrite = true, useMipMap = false, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
                };
                _maps[i].Create(); _handles[i] = RTHandles.Alloc(_maps[i]);
            }
            _groundBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 2 * Ground * Ground + 1, 4);
            _strip = 0; _mapReady = false;
        }
        // The clouds make their maps later in the frame than this. After a jump the map waits for them: made at once it rained out of the clouds from before, or
        // out of all of the sky, until the strips had been round again.
        if (now) { _strip = 0; _mapReady = false; _whole = true; _wholeFrame = f; _wholeOf = w; return; }
        now = _whole; _whole = false; _wholeOf = null;
        int strips = MapSize / Strip, n = now ? strips : 1;
        // Until the answer is there the curtains are drawn even if there should be none: without them a storm was a third as bright for two frames
        if (now) Curtains = true;
        cmd.SetComputeBufferParam(_cs, _reset, kGround, _groundBuffer);
        cmd.SetComputeBufferParam(_cs, _source, kGround, _groundBuffer);
        cmd.SetComputeBufferParam(_cs, _ground, kGround, _groundBuffer);
        for (; n > 0; n--)
        {
            // the answer of the last map is copied out when it is asked for, in this order on the GPU: the buffer may be used again at once
            if (_strip == 0)
            {
                float texel = kMapKm / MapSize, x = Mathf.Round(f.camera.x * 0.001f / texel) * texel, y = Mathf.Round(f.camera.z * 0.001f / texel) * texel;
                _areas[_back] = new Vector4(x - 0.5f * kMapKm, y - 0.5f * kMapKm, kMapKm, 0f);
                cmd.DispatchCompute(_cs, _reset, 1, 1, 1);
            }
            cmd.SetComputeVectorParam(_cs, kArea, _areas[_back]);
            cmd.SetComputeVectorParam(_cs, kSource, new Vector4(MapSize, _strip * Strip, 0f, 0f));
            cmd.SetComputeTextureParam(_cs, _source, kSourceOut, _maps[_back]);
            cmd.DispatchCompute(_cs, _source, MapSize / 8, Strip / 8, 1);
            if (++_strip < strips) continue;
            _strip = 0; _mapReady = true;
            int front = _back; _back ^= 1;
            cmd.SetComputeVectorParam(_cs, kArea, _areas[front]);
            float km = Mathf.Clamp(f.cameraKm, 0.003f, Mathf.Max(0.05f, 0.85f * _lowest));
            var at = new Vector4(Mathf.Round(f.camera.x * 0.001f / kGroundCell) * kGroundCell - 0.5f * (Ground - 1) * kGroundCell,
                Mathf.Round(f.camera.z * 0.001f / kGroundCell) * kGroundCell - 0.5f * (Ground - 1) * kGroundCell, kGroundCell, km);
            cmd.SetComputeVectorParam(_cs, kGroundAt, at);
            cmd.SetComputeTextureParam(_cs, _ground, kMap, _maps[front]);
            cmd.DispatchCompute(_cs, _ground, Ground / 8, Ground / 8, 1);
            if (_reading) continue;
            _reading = true; _askedAt = at; _askedOf = _generation;
            cmd.RequestAsyncReadback(_groundBuffer, _onRead);
        }
        // the curtains of this frame read the finished map
        if (_mapReady) cmd.SetComputeVectorParam(_cs, kArea, _areas[_back ^ 1]);
    }

    SkyFrame _wholeFrame; SkyWeather _wholeOf;
    // The clouds have their maps, later in the frame than Tick: a map that waits for them is made at once.
    internal void CloudsMade(CommandBuffer cmd) { if (_whole && _wholeOf != null && _maps[0] != null) Sweep(_wholeFrame, _wholeOf, cmd, false); }

    void OnRead(AsyncGPUReadbackRequest r)
    {
        _reading = false;
        if (r.hasError || _askedOf != _generation) return;
        r.GetData<float>().CopyTo(_groundData);
        _groundPlace = _askedAt; _answered = true;
        Curtains = _groundData[2 * Ground * Ground] > 0.001f;
    }

    // x rain, y snow, 0..1
    internal Vector2 At(Vector3 world, SkyWeatherGrid grid)
    {
        Vector2 v = SkyDust.RainLeft(world) * Falling(world, grid); float storm = SkyDust.SnowAt(world);
        return storm > 0f ? new Vector2(v.x * (1f - SkyDust.BlowsAt(world)), Mathf.Max(v.y, storm)) : v;
    }
    Vector2 Falling(Vector3 world, SkyWeatherGrid grid)      // without the dust that keeps it off
    {
        if (!SkyWeather.Clouds.On || _cs == null) return Vector2.zero;     // no rain out of a clear sky
        var km = new Vector2(world.x, world.z) * 0.001f;
        if (_answered)
        {
            float x = (km.x - _groundPlace.x) / _groundPlace.z, y = (km.y - _groundPlace.y) / _groundPlace.z;
            if (x > -2f && y > -2f && x < Ground + 1f && y < Ground + 1f)
            {
                x = Mathf.Clamp(x, 0f, Ground - 1.001f); y = Mathf.Clamp(y, 0f, Ground - 1.001f);
                int i = (int)x, j = (int)y, c = 2 * (j * Ground + i); x -= i; y -= j;
                const int row = 2 * Ground;
                Vector2 v = Cell(c) * ((1f - x) * (1f - y)) + Cell(c + 2) * (x * (1f - y)) + Cell(c + row) * ((1f - x) * y) + Cell(c + row + 2) * (x * y);
                return new Vector2(Mathf.Clamp01(v.x / kFull), Mathf.Clamp01(v.y / (0.5f * kFull)));
            }
        }
        // far away: a guess from the weather
        if (!_answered) return Vector2.zero;
        var p = grid.At(km);
        float much = Mathf.Clamp01((p.rain - 0.3f) / 0.7f) * 0.7f, snow = SkyWeatherGrid.SnowShare(p.temperature, Mathf.Max(0f, (world.y - _seaLevel) * 0.001f));
        return new Vector2(much * (1f - snow), much * snow);
    }
    Vector2 Cell(int c) => new Vector2(_groundData[c], _groundData[c + 1]);

    // ---- curtains, per camera -------------------------------------------------------------------------------------------

    sealed class PassData
    {
        public ComputeShader cs;
        public int curtain, blur, w, h;
        public Vector4 right, up, forward, size, eye, depthParams, outSize, area;
        public TextureHandle map, depth, a, b, color, sun;
    }

    internal void Record(RenderGraph graph, ContextContainer frameData, in SkyFrame f)
    {
        if (!Curtains || !_mapReady || _cs == null) return;
        var cd = frameData.Get<UniversalCameraData>(); var res = frameData.Get<UniversalResourceData>();
        Camera cam = cd.camera;
        if (cam == null || cam.orthographic || !res.cameraDepthTexture.IsValid()) return;
        int fw = cd.cameraTargetDescriptor.width, fh = cd.cameraTargetDescriptor.height, w = Mathf.Max(1, (fw + 3) / 4), h = Mathf.Max(1, (fh + 3) / 4);

        using var builder = graph.AddComputePass<PassData>("Sky rain", out var d);
        d.cs = _cs; d.curtain = _curtain; d.blur = _blur; d.w = w; d.h = h; d.map = graph.ImportTexture(_handles[_back ^ 1]); d.area = _areas[_back ^ 1];
        Matrix4x4 p = cam.projectionMatrix, c = cam.cameraToWorldMatrix;
        Vector3 right = c.GetColumn(0), up = c.GetColumn(1), back = c.GetColumn(2), at = cam.transform.position;
        d.right = right / p.m00; d.up = up / p.m11; d.forward = right * (p.m02 / p.m00) + up * (p.m12 / p.m11) - back;
        d.size = new Vector4(w, h, fw, fh);
        d.outSize = new Vector4(w, h, 1f / w, 1f / h);
        d.eye = new Vector4(Mathf.Max(0.002f, (at.y - f.seaLevel) * 0.001f), (at.x - f.camera.x) * 0.001f, (at.z - f.camera.z) * 0.001f, 1f);
        float near = cam.nearClipPlane, far = cam.farClipPlane;     // 1 / eye depth = x * depth + y
        d.depthParams = SystemInfo.usesReversedZBuffer ? new Vector4(1f / near - 1f / far, 1f / far, 1f, 0f) : new Vector4(1f / far - 1f / near, 1f / near, 1f, 1f);

        d.depth = res.cameraDepthTexture;
        builder.UseTexture(d.depth, AccessFlags.Read); builder.UseTexture(d.map, AccessFlags.Read);
        var desc = new TextureDesc(w, h) { name = "Sky rain a", format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        d.a = builder.CreateTransientTexture(desc);
        desc.name = "Sky rain b"; d.b = builder.CreateTransientTexture(desc);
        desc.name = "Sky rain"; d.color = graph.CreateTexture(desc);
        desc.name = "Sky rain sun"; d.sun = graph.CreateTexture(desc);
        builder.UseTexture(d.color, AccessFlags.WriteAll); builder.UseTexture(d.sun, AccessFlags.WriteAll);
        builder.UseAllGlobalTextures(true);     // air, clouds
        builder.SetGlobalTextureAfterPass(d.color, kOutTex); builder.SetGlobalTextureAfterPass(d.sun, kOutSun);
        builder.AllowGlobalStateModification(true);
        builder.AllowPassCulling(false);
        builder.SetRenderFunc(static (PassData data, ComputeGraphContext ctx) => Execute(data, ctx.cmd));
    }

    static void Execute(PassData d, ComputeCommandBuffer cmd)
    {
        var cs = d.cs;
        cmd.SetComputeVectorParam(cs, kRight, d.right); cmd.SetComputeVectorParam(cs, kUp, d.up); cmd.SetComputeVectorParam(cs, kForward, d.forward);
        cmd.SetComputeVectorParam(cs, kSize, d.size); cmd.SetComputeVectorParam(cs, kEye, d.eye); cmd.SetComputeVectorParam(cs, kDepthParams, d.depthParams);
        cmd.SetComputeVectorParam(cs, kArea, d.area);
        cmd.SetComputeTextureParam(cs, d.curtain, kMap, d.map);
        cmd.SetComputeTextureParam(cs, d.curtain, kDepth, d.depth);
        cmd.SetComputeTextureParam(cs, d.curtain, kColorOut, d.a); cmd.SetComputeTextureParam(cs, d.curtain, kSunOut, d.b);
        cmd.DispatchCompute(cs, d.curtain, (d.w + 7) / 8, (d.h + 7) / 8, 1);
        cmd.SetComputeTextureParam(cs, d.blur, kColorIn, d.a); cmd.SetComputeTextureParam(cs, d.blur, kSunIn, d.b);
        cmd.SetComputeTextureParam(cs, d.blur, kColorOut, d.color); cmd.SetComputeTextureParam(cs, d.blur, kSunOut, d.sun);
        cmd.DispatchCompute(cs, d.blur, (d.w + 7) / 8, (d.h + 7) / 8, 1);
        cmd.SetGlobalVector(kOutSize, d.outSize);
    }

    // ---- drops and flakes round the camera ------------------------------------------------------------------------------

    const float kBelow = 5f, kHigh = 14f;     // the box reaches from 5 m under the camera to 9 m over it
    GraphicsBuffer _drops, _coverBuffer;
    readonly float[] _cover = new float[Cover * Cover];
    readonly Vector2Int[] _coverOf = new Vector2Int[Cover * Cover];
    int _coverNext, _pool;
    bool _fresh;
    float _share;
    Vector3 _lastCamera, _velocity;
    static readonly Vector3[] s_dirs = { Vector3.up, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
    readonly Color[] _around = new Color[5];

    void FreeDrops()
    {
        Shader.SetGlobalVector(kVeil, Vector4.zero);
        _drops?.Release(); _drops = null; _coverBuffer?.Release(); _coverBuffer = null;
        Particles = 0; _idle = 0f;
    }

    void Drops(in SkyFrame f, SkyWeatherSettings s, SkyWeather w, CommandBuffer cmd, bool now)
    {
        float under = Mathf.Clamp01((_lowest - f.cameraKm) * 10f);     // none above the clouds
        float rain = s.drops * Rain * (_lowest < 50f ? under : 1f), rest = kSnow * s.flakes * Mathf.Pow(Snow, 1.4f), near = s.nearFlakes * Snow * Mathf.SmoothStep(0f, 1f, (Snow - 0.05f) / 0.28f), snow = (rest + near) * (_lowest < 50f ? under : 1f);      // near: from the lightest snow on
        int grains = kGrains * s.sandGrains, puffs = s.sandPuffs; float cover = SkyDust.AnyCover; bool white = cover > 0f && SkyDust.Cover <= 0f; if (white) grains = 0;      // a snowstorm: its grains are the flakes
        float sand = cover > 0f ? cover * Mathf.Lerp(0.4f, 1f, Mathf.Clamp01(1.3f * SkyDust.Strength)) * grains + cover * puffs : 0f;
        // the buffer has room for the sand all the time, but without dust only the drops and flakes are moved
        int falls = Mathf.Max(s.drops, Mathf.CeilToInt(kSnow * s.flakes) + s.nearFlakes), pool = Mathf.Max(falls, kGrains * s.sandGrains + puffs), used = sand > 0f && !white ? pool : falls, count = Mathf.Min(used, Mathf.CeilToInt(rain + snow + sand));
        if (count < 8 || _cs == null || _material == null || s.dropOpacity <= 0f && sand <= 0f)
        {
            Particles = 0; _open = -1f; Shader.SetGlobalVector(kVeil, Vector4.zero);
            if (_drops != null && (_idle += f.dt) > 10f) FreeDrops();
            return;
        }
        _idle = 0f;
        if (_drops == null || _pool != pool)
        {
            FreeDrops();
            _pool = pool;
            _drops = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pool, 32); _drops.SetData(new byte[32 * pool]);      // seed 0: a particle that has not been
            _coverBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Cover * Cover, 4);
            _fresh = true;
        }
        bool restart = _fresh || now || Particles == 0;
        if (restart)
        {
            for (int i = 0; i < _cover.Length; i++) { _cover[i] = -1e9f; _coverOf[i] = new Vector2Int(int.MinValue, 0); }
            _velocity = Vector3.zero; _fresh = false;
        }
        else if (f.dt > 1e-4f) _velocity = Vector3.Lerp(_velocity, (f.camera - _lastCamera) / f.dt, 0.35f);
        _lastCamera = f.camera;
        Particles = count;
        _share = snow / Mathf.Max(1e-3f, rain + snow);

        // ahead of the camera more than behind it
        var cam = Camera.main;
        Vector3 ahead = cam != null ? cam.transform.forward : Vector3.zero; ahead.y = 0f;
        Vector3 mid = f.camera + ahead * (0.35f * s.reach);
        var min = new Vector3(mid.x - s.reach, f.camera.y - kBelow, mid.z - s.reach);
        FindCover(f, s, mid, restart ? 256 : kRays);
        cmd.SetBufferData(_coverBuffer, _cover);
        Open(f);

        var field = WindField.Instance;
        Vector3 wind = w.Wind(0) * 0.4f; bool tex = false;
        if (field != null)
        {
            tex = field.WindTexture != null && field.Origin.w > 0f;
            Vector4 g = field.GlobalVector; wind = new Vector3(g.x, 0f, g.y);
        }
        wind.y = _lift;
        // a storm may stand in a light wind (by hand, or where nothing makes the wind stronger): its sand still flies at 16 m/s. In a gale it goes as the wind does
        var share = new Vector4(sand / Mathf.Max(1e-3f, rain + snow + sand), Mathf.Clamp(16f * cover / Mathf.Max(1f, new Vector2(wind.x, wind.z).magnitude), 1f, 3f), puffs / Mathf.Max(1f, grains + puffs), s.sandSize);
        var devils = sand > 0f ? SkyDust.Devils(s_devils) : Vector4.zero; if (white) devils.y = Mathf.Lerp(1f, share.y, cover);
        _material.SetVector(kWhite, white ? new Vector4(cover, SkyDust.GrainLight.w, 0f, 0f) : Vector4.zero);
        cmd.SetComputeVectorParam(_cs, kStorm, devils); cmd.SetComputeVectorArrayParam(_cs, kDevils, s_devils);
        cmd.SetComputeVectorParam(_cs, kSand, share); _material.SetVector(kSand, share); _material.SetVector(kSandLight, SkyDust.GrainLight);
        float blows = new Vector2(wind.x, wind.z).magnitude; _sandRun = Mathf.Repeat(_sandRun + 0.93f * blows * share.y * Mathf.Min(f.dt, 0.05f), 100000f); _material.SetVector(kSandRun, new Vector4(blows > 0.1f ? wind.x / blows : 1f, blows > 0.1f ? wind.z / blows : 0f, _sandRun, blows * share.y));
        cmd.SetComputeVectorParam(_cs, kBoxMin, min);
        cmd.SetComputeVectorParam(_cs, kBoxSize, new Vector4(2f * s.reach, kHigh, 2f * s.reach, restart ? 1f : 0f));
        cmd.SetComputeVectorParam(_cs, kMove, new Vector4(Mathf.Min(f.dt, 0.05f), _share, used, (float)(_seconds % 600.0)));
        var eye = new Vector4(f.camera.x, f.camera.y, f.camera.z, _open); var push = new Vector4(0.35f * ahead.x, Mathf.Lerp(1.1f, 2.2f, 2f * Snow - 0.4f), 0.35f * ahead.z, near / Mathf.Max(1e-3f, rest + near));
        cmd.SetComputeVectorParam(_cs, kNear, eye); cmd.SetComputeVectorParam(_cs, kAhead, push); _material.SetVector(kNear, eye); _material.SetVector(kAhead, push);
        cmd.SetComputeVectorParam(_cs, kWind, new Vector4(wind.x, wind.y, wind.z, kCoverCell));
        cmd.SetComputeTextureParam(_cs, _particles, kWindTex, tex ? field.WindTexture : Texture2D.blackTexture);
        cmd.SetComputeBufferParam(_cs, _particles, kDrops, _drops);
        cmd.SetComputeBufferParam(_cs, _particles, kCover, _coverBuffer);
        cmd.DispatchCompute(_cs, _particles, (used + 63) / 64, 1, 1);

        _material.SetBuffer(kDrops, _drops);
        _material.SetVector(kDraw, new Vector4(count, _share, 1f / 32f, (float)(_seconds % 600.0)));
        _material.SetVector(kCamera, new Vector4(_velocity.x, _velocity.y, _velocity.z, s.dropOpacity));
        var a = f.settings.atmosphere;
        _material.SetFloat(kLightGain, 1f / Mathf.Max(0.05f, SkySystem.SkyOnScene(a, f.toSun.y)));     // drops get the whole light: SkySystem.LightScene
        _material.SetFloat(kSunGain, 1f / Mathf.Max(0.05f, SkySystem.Active != null ? SkySystem.Active.LightOnScene : 1f));
        // the ambient light as colours: a strike's flash is in the probe while the cameras draw, and the shader adds it itself
        RenderSettings.ambientProbe.Evaluate(s_dirs, _around);
        _material.SetVector(kUpLight, _around[0]); _material.SetVector(kSideLight, 0.25f * (_around[1] + _around[2] + _around[3] + _around[4]));
        Veil(Snow * (_lowest < 50f ? under : 1f) * _open, wind, f.dt, white ? 1f - cover : 1f);
        _material.SetVector(kBox, new Vector4(mid.x, f.camera.y, mid.z, s.reach));
        var rp = new RenderParams(_material) { worldBounds = new Bounds(snow > 0f ? f.camera : mid, snow > 0f ? new Vector3(112f, 72f, 112f) : new Vector3(2f * s.reach + 4f, 2f * kHigh, 2f * s.reach + 4f)), shadowCastingMode = ShadowCastingMode.Off, receiveShadows = false };
        Graphics.RenderPrimitives(rp, MeshTopology.Triangles, 6, count);
    }

    // For cameras with temporal anti-aliasing: tells it to keep no history where flakes, grains and drops are seen, or they are as good as gone (FragMark in SkyPrecip.shader).
    // SkyFeature records it after all that is transparent and before the post-processing; it needs the motion vectors of the camera.
    sealed class MarkData { public Material mat; public int count; }
    internal bool Marks => Particles > 0 && _material != null && _drops != null;
    internal void Mark(RenderGraph graph, ContextContainer frameData)
    {
        var res = frameData.Get<UniversalResourceData>();
        if (!Marks || !res.motionVectorColor.IsValid() || !res.cameraDepthTexture.IsValid()) return;
        using var b = graph.AddRasterRenderPass<MarkData>("Sky flakes without history", out var d);
        d.mat = _material; d.count = Particles;
        b.UseTexture(res.cameraDepthTexture);
        b.SetRenderAttachment(res.motionVectorColor, 0, AccessFlags.ReadWrite);
        b.AllowPassCulling(false);
        b.SetRenderFunc(static (MarkData x, RasterGraphContext ctx) => ctx.cmd.DrawProcedural(Matrix4x4.identity, x.mat, 1, MeshTopology.Triangles, 6, x.count));
    }

    // How much of the sky over the camera is open, 0..1: the snow of the distance is not seen in a cave.
    float _open = -1f;
    const int kGrains = 2;        // grains per grain of the settings
    static readonly Vector4[] s_devils = new Vector4[24];
    void Open(in SkyFrame f)
    {
        int x0 = Mathf.FloorToInt(f.camera.x / kCoverCell), z0 = Mathf.FloorToInt(f.camera.z / kCoverCell), n = 0;
        for (int z = -4; z <= 4; z++) for (int x = -4; x <= 4; x++) if (_cover[((z0 + z) & (Cover - 1)) * Cover + ((x0 + x) & (Cover - 1))] < f.camera.y + 2.5f) n++;
        float to = Mathf.Clamp01(n / 81f / 0.35f); _open = _open < 0f ? to : Mathf.MoveTowards(_open, to, 0.7f * f.dt);
    }
    // The veil behind the flakes (SkySnowOver of SkyPrecip.hlsl): at the heaviest one sees some 200 m, at 0.5 two kilometres.
    const float kSnow = 2.75f;  // particles per flake of the settings: one is seen alone, the others are sheets
    Vector2 _veilRun;
    void Veil(float snow, Vector3 wind, float dt, float left)      // left: in a snowstorm it goes, or its even grey would hide the gusts
    {
        if (snow <= 0.01f) { Shader.SetGlobalVector(kVeil, Vector4.zero); return; }
        float blows = new Vector2(wind.x, wind.z).magnitude; _veilRun += dt * new Vector2(blows, 1.1f); _veilRun.x = Mathf.Repeat(_veilRun.x, 20000f); _veilRun.y = Mathf.Repeat(_veilRun.y, 20000f);
        Shader.SetGlobalVector(kVeil, new Vector4(0.020f * snow * snow * snow * left, blows > 0.1f ? wind.x / blows : 1f, blows > 0.1f ? wind.z / blows : 0f, snow)); Shader.SetGlobalVector(kVeilRun, _veilRun);

        Vector4 c = _material.GetFloat(kLightGain) * (0.6f * _material.GetVector(kUpLight) + 0.4f * _material.GetVector(kSideLight)); float grey = 0.2126f * c.x + 0.7152f * c.y + 0.0722f * c.z;
        Shader.SetGlobalVector(kVeilLight, 1.05f * Vector4.Lerp(c, new Vector4(grey, grey, grey, 0f), 0.6f));      // snow is white, not the blue of the sky
    }

    // The height of whatever keeps the rain off, for every cell of the box: new cells first, then one after the other again and again.
    void FindCover(in SkyFrame f, SkyWeatherSettings s, Vector3 mid, int rays)
    {
        int x0 = Mathf.FloorToInt(mid.x / kCoverCell) - Cover / 2, z0 = Mathf.FloorToInt(mid.z / kCoverCell) - Cover / 2;
        int left = rays;
        for (int pass = 0; pass < 2 && left > 0; pass++)
            for (int n = 0; n < Cover * Cover && left > 0; n++)
            {
                int i = pass == 0 ? n : (_coverNext + n) % (Cover * Cover);
                int x = x0 + ((i % Cover - x0) & (Cover - 1)), z = z0 + ((i / Cover - z0) & (Cover - 1));
                var cell = new Vector2Int(x, z);
                if (pass == 0 && _coverOf[i] == cell) continue;
                float wx = (x + 0.5f) * kCoverCell, wz = (z + 0.5f) * kCoverCell, h = -1e9f;
                if (Physics.Raycast(new Vector3(wx, f.camera.y + 500f, wz), Vector3.down, out RaycastHit hit, 600f, s.shelter, QueryTriggerInteraction.Ignore)) h = hit.point.y;
                else if (groundHeight != null) { float g = groundHeight(wx, wz); if (!float.IsNaN(g)) h = g; }
                _cover[i] = h; _coverOf[i] = cell;
                left--;
                if (pass == 1 && left == 0) { _coverNext = (i + 1) % (Cover * Cover); return; }
            }
    }
}
