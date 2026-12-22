using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

// The aurora of the V10 sky. Tick decides how strong it is and where it stands (the prototype's magneticFrame), Record draws it per camera
// (SkyAurora.compute): a half resolution picture (fine rays are lost below that), of which one pixel in sixteen is traced each
// frame and the rest carried over and kept up to date in brightness.
// Out: _SkyAuroraTex, _SkyAuroraGlow (read them through SkyAurora.hlsl). By day, too far from the oval, on a dead quiet night or switched
// off nothing is dispatched, both are black and the textures are freed.
public sealed class SkyAurora : ISkyModule
{
    const float ClockWrap = 7200f;   // s; the shader's sines and noise lose precision beyond
    const float FadeSeconds = 1.5f, ActivityPerSecond = 0.05f;

    static readonly int TexId = Shader.PropertyToID("_SkyAuroraTex"), GlowId = Shader.PropertyToID("_SkyAuroraGlow"),
        TransmittanceId = Shader.PropertyToID("_SkyTransmittance"),
        OutId = Shader.PropertyToID("_AurOut"), StepId = Shader.PropertyToID("_AurStep"), RayXId = Shader.PropertyToID("_AurRayX"),
        RayYId = Shader.PropertyToID("_AurRayY"), RayZId = Shader.PropertyToID("_AurRayZ"), AxisId = Shader.PropertyToID("_AurAxis"),
        FrameXId = Shader.PropertyToID("_AurFrameX"), FrameYId = Shader.PropertyToID("_AurFrameY"), SunId = Shader.PropertyToID("_AurSun"),
        ObserverId = Shader.PropertyToID("_AurObserver"), ShapeId = Shader.PropertyToID("_AurShape"), FadeId = Shader.PropertyToID("_AurFade"),
        FormId = Shader.PropertyToID("_AurForm"), StepsId = Shader.PropertyToID("_AurSteps"), TableId = Shader.PropertyToID("_AurTable"),
        TracedId = Shader.PropertyToID("_AurTraced"), HistoryId = Shader.PropertyToID("_AurHistory"), ResultId = Shader.PropertyToID("_AurResult"),
        PrevId = Shader.PropertyToID("_AurPrevViewProj"), ValidId = Shader.PropertyToID("_AurHistoryValid");

    // Everything about one moment, before any camera.
    public struct Moment
    {
        public Vector3 axis, x, y;          // magnetic frame in local coordinates
        public Vector2 sun;                 // to the sun in the plane of x and y
        public Vector3 observer;            // longitude (rad), latitude (deg) of the foot of the camera's field line, radius of its parallel (km)
        public float kp, storm, clock;
        public float strength;              // 0 = cannot be seen; about 0.5 on a normal night
        public Vector3 glow;                // light on the ground
        public int form;
    }

    sealed class View
    {
        public readonly RenderTexture[] rt = new RenderTexture[2];
        public readonly RTHandle[] handle = new RTHandle[2];
        public int w, h, frame;
        public bool valid;
        public Matrix4x4 viewProj;
        public void Release()
        {
            for (int i = 0; i < 2; i++)
            {
                handle[i]?.Release(); handle[i] = null;
                if (rt[i] != null) { rt[i].Release(); CoreUtils.Destroy(rt[i]); rt[i] = null; }
            }
            valid = false;
        }
    }

    sealed class PassData
    {
        public ComputeShader cs;
        public int bake, trace, resolve;
        public TextureHandle table, traced, history, result;
        public Vector4 traceOut, step, rayX, rayY, rayZ, axis, frameX, frameY, sun, observer, shape, fade;
        public Matrix4x4 prev;
        public float valid;
        public int form, steps, tw, th, w, h;
    }

    // Order inside a 4x4 block: each new pixel far from the last ones.
    const int Block = 4, TableWidth = 4096, TableRows = 5;
    static readonly int[] s_phaseX = { 0, 1, 1, 0 }, s_phaseY = { 0, 1, 0, 1 };

    readonly ComputeShader _cs;
    readonly int _kTable, _kTrace, _kResolve;
    readonly Dictionary<Camera, View> _views = new();
    readonly List<Camera> _dead = new();
    Moment _now;
    bool _jumped = true;
    float _clock, _activity, _fade = 1f;
    int _form;

    public SkyAurora(ComputeShader compute)
    {
        _cs = compute;
        if (compute == null) return;
        _kTable = compute.FindKernel("CSTable");
        _kTrace = compute.FindKernel("CSTrace");
        _kResolve = compute.FindKernel("CSResolve");
    }

    public bool Visible { get; private set; }
    public Moment Now => _now;

    // ---- how active: a function of the date alone ----

    static float Hash(int n, int seed)
    {
        unchecked
        {
            uint h = (uint)n * 0x9E3779B1u ^ (uint)seed * 0x85EBCA77u;
            h = (h ^ (h >> 15)) * 0x2C1B3C6Du; h = (h ^ (h >> 12)) * 0x297A2D39u; h ^= h >> 15;
            return h / 4294967296f;
        }
    }

    // Peak of the night around midnight n: seven in ten quiet, one in twelve a storm.
    static float Peak(int n, int seed)
    {
        float h = Hash(n, seed), v = Hash(n, seed + 101);
        return h < 0.70f ? Mathf.Lerp(0.02f, 0.30f, v) : h < 0.917f ? Mathf.Lerp(0.30f, 0.60f, v) : Mathf.Lerp(0.75f, 1f, v);
    }

    // Days of the world clock, whole at local midnight. SkyFrame.dayOfYear will not do: it turns at UTC midnight and leaps in a short year.
    // An hour set by hand wins over the clock's.
    public static double Days(double clock, double daySeconds, float hour)
    {
        double days = clock / daySeconds, n = System.Math.Floor(days);
        return System.Math.Abs((days - n) * 24.0 - hour) < 0.01 ? days : n + hour / 24.0;
    }

    static double DaySeconds(SkySettings s)   // as SkySystem has it
    {
        var wind = WindSystem.Active;
        if (wind != null && wind.settings != null) return (wind.Model != null ? wind.Model.p : wind.settings.wind).DaySeconds;
        return System.Math.Max(0.1, s.atmosphere.dayMinutes) * 60.0;
    }

    // days: see Days. Each night has its own peak, with slow swells of a few hours in it.
    public static float Activity(double days, int seed)
    {
        int n = (int)System.Math.Floor(days);
        float t = (float)(days - n);
        float peak = Mathf.Lerp(Peak(n, seed), Peak(n + 1, seed), Mathf.SmoothStep(0f, 1f, (t - 0.4f) / 0.2f));
        double s = days * 8.0;
        int k = (int)System.Math.Floor(s);
        float swell = Mathf.Lerp(Hash(k, seed + 202), Hash(k + 1, seed + 202), Mathf.SmoothStep(0f, 1f, (float)(s - k)));
        return Mathf.Clamp01(peak * (0.6f + 0.4f * swell));
    }

    // The form of the night nearest to this moment; it changes at noon.
    public static int NightForm(double days, int seed)
    {
        int n = (int)System.Math.Floor(days + 0.5);
        float peak = Peak(n, seed), v = Hash(n, seed + 303);
        if (peak > 0.7f) return 4;
        if (peak > 0.3f) return v < 0.5f ? 2 : v < 0.75f ? 5 : 0;
        return v < 0.4f ? 1 : v < 0.85f ? 0 : 3;
    }

    // ---- where it stands: magneticFrame, aurOvalVisibility and aurGround of the prototype ----

    static float Step(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }   // GLSL smoothstep

    public static float Night(float sunY) => 1f - Step(-0.22f, -0.075f, sunY);

    public static Moment Solve(SkyAuroraSettings s, float latitude, Vector3 toSun, float cameraKm, float activity, int form, float clock)
    {
        const float r = 6371f;
        float lat = latitude * Mathf.Deg2Rad, dl = (-72.7f - s.longitude) * Mathf.Deg2Rad, pole = 80.6f * Mathf.Deg2Rad;
        var m = new Moment { form = form, clock = clock };
        m.axis = new Vector3(Mathf.Cos(pole) * Mathf.Sin(dl),
            Mathf.Sin(lat) * Mathf.Sin(pole) + Mathf.Cos(lat) * Mathf.Cos(pole) * Mathf.Cos(dl),
            Mathf.Cos(lat) * Mathf.Sin(pole) - Mathf.Sin(lat) * Mathf.Cos(pole) * Mathf.Cos(dl)).normalized;
        var geo = new Vector3(0f, Mathf.Sin(lat), Mathf.Cos(lat));
        m.x = (geo - m.axis * Vector3.Dot(geo, m.axis)).normalized;
        m.y = Vector3.Cross(m.axis, m.x);   // the component formula, the same in either handedness
        var solar = new Vector2(Vector3.Dot(toSun, m.x), Vector3.Dot(toSun, m.y));
        m.sun = solar / Mathf.Max(solar.magnitude, 0.001f);

        m.kp = Mathf.Clamp(s.kp >= 0f ? s.kp : 0.3f + 5.2f * activity, 0f, 9f);
        float phase = Mathf.Repeat(clock / 94f + 0.10f, 1f);   // a substorm grows, breaks and dies down
        m.storm = Step(0.05f, 0.48f, phase) * (1f - Step(0.57f, 0.96f, phase)) * Step(1f, 6f, m.kp);
        if (form == 4) m.storm = Mathf.Max(m.storm, 0.38f);

        float foot = Mathf.Acos(Mathf.Sqrt(Mathf.Clamp01((r + 110f) / (r + cameraKm) * (1f - m.axis.y * m.axis.y))));
        m.observer = new Vector3(Mathf.Atan2(m.y.y, m.x.y + 1e-9f), foot * Mathf.Rad2Deg, Mathf.Max(500f, (r + 110f) * Mathf.Cos(foot)));

        float viewLat = Mathf.Asin(Mathf.Clamp01(Mathf.Abs(m.axis.y))) * Mathf.Rad2Deg;
        float center = 70f - 1.25f * m.kp - 1.6f * m.storm, off = Mathf.Abs(viewLat - center);
        float night = Night(toSun.y), seen = 1f - (form == 6 ? Step(2f, 5f, off) : Step(21f, 25f, off));
        float gain = Mathf.Max(0f, s.gain) * Step(0f, 0.12f, activity);   // nothing at all at activity 0
        m.strength = night * seen * (0.43f + 0.105f * m.kp + 0.15f * m.storm) * (form == 4 ? s.stormGain : form == 6 ? 0.94f : 1f) * gain;
        if (s.ground)
            m.glow = new Vector3(0.07f, 1f, 0.38f) * ((0.00032f + 0.0006f * m.storm) * Mathf.Exp(-(viewLat - center) * (viewLat - center) / 36f) * night * gain);
        return m;
    }

    // ---- frame ----

    public void Tick(in SkyFrame f, CommandBuffer cmd)
    {
        var s = f.settings != null ? f.settings.aurora : null;
        Visible = false;
        if (s != null && s.enabled && _cs != null)
        {
            double days = Days(f.clock, DaySeconds(f.settings), f.hour);
            float activity = s.overrideActivity ? s.activity : Activity(days, s.seed);
            int form = s.form == SkyAuroraSettings.Form.PerNight ? NightForm(days, s.seed) : (int)s.form;
            bool cut = f.jumped || _jumped || _now.strength <= 0f;   // nobody is looking: no need to ease
            _activity = cut || s.overrideActivity ? activity : Mathf.MoveTowards(_activity, activity, ActivityPerSecond * f.dt);
            _clock += f.dt * s.speed;
            // Another form, or a clock that must start again, only while it is faded out.
            bool swap = form != _form || _clock > ClockWrap;
            if (cut || (swap && _fade <= 0f))
            {
                if (cut && _now.strength <= 0f || _clock > ClockWrap) _clock = 0f;
                _form = form; swap = false;
                if (cut) _fade = 1f;
            }
            _fade = Mathf.MoveTowards(_fade, swap ? 0f : 1f, f.dt / FadeSeconds);
            _now = Solve(s, f.latitude, f.toSun, f.cameraKm, _activity, _form, _clock);
            Visible = _now.strength > s.threshold;
        }
        else _now = default;
        if (!Visible) ReleaseViews();
        else if (f.jumped) foreach (var v in _views.Values) v.valid = false;
        _jumped = false;
        cmd.SetGlobalTexture(TexId, Texture2D.blackTexture);
        cmd.SetGlobalVector(GlowId, Visible ? (Vector4)(_now.glow * _fade) : Vector4.zero);
    }

    public void Record(RenderGraph graph, ContextContainer frameData, in SkyFrame f)
    {
        if (!Visible || _cs == null || Shader.GetGlobalTexture(TransmittanceId) == null) return;
        var cd = frameData.Get<UniversalCameraData>();
        Camera cam = cd.camera;
        if (cam == null || cam.orthographic) return;
        int w = (cd.cameraTargetDescriptor.width + 1) / 2, h = (cd.cameraTargetDescriptor.height + 1) / 2;
        if (w < 2 || h < 2) return;
        var s = f.settings.aurora;
        View v = Acquire(cam, w, h);

        using var builder = graph.AddComputePass<PassData>("Sky aurora", out var d);
        int phase = v.frame & 15, write = v.frame & 1;
        d.cs = _cs; d.bake = _kTable; d.trace = _kTrace; d.resolve = _kResolve;
        d.w = w; d.h = h; d.tw = (w + Block - 1) / Block; d.th = (h + Block - 1) / Block;
        d.traceOut = new Vector4(d.tw, d.th, w, h);
        d.step = new Vector4(Block, s_phaseX[phase & 3] * 2 + s_phaseX[phase >> 2], s_phaseY[phase & 3] * 2 + s_phaseY[phase >> 2], s.steps / 100f);
        Matrix4x4 p = cam.projectionMatrix, c = cam.cameraToWorldMatrix;   // camera space looks along -z
        Vector3 right = c.GetColumn(0), up = c.GetColumn(1), back = c.GetColumn(2);
        d.rayX = right / p.m00; d.rayX.w = 0.66f * 2f / (p.m11 * h);
        d.rayY = up / p.m11;
        d.rayZ = right * (p.m02 / p.m00) + up * (p.m12 / p.m11) - back;
        d.axis = _now.axis; d.axis.w = f.cameraKm;
        d.frameX = _now.x; d.frameX.w = _now.kp;
        d.frameY = _now.y; d.frameY.w = _now.storm;
        d.sun = new Vector4(_now.sun.x, _now.sun.y, _now.clock, 0.0026f * _now.strength * _fade);
        d.observer = _now.observer;
        d.shape = new Vector4(Mathf.Clamp(s.turbulence, 0f, 2f), Mathf.Clamp01(s.pulsation), Mathf.Clamp01(s.softness), Mathf.Clamp01(s.patchiness));
        d.fade = new Vector4(s.distanceKm, Mathf.Clamp01(s.fadeDepth), s.fadePeriod, s.diffuseGain);
        d.form = _now.form; d.steps = s.steps;
        d.prev = v.viewProj; d.valid = v.valid ? 1f : 0f;

        d.table = builder.CreateTransientTexture(new TextureDesc(TableWidth, TableRows)
        {
            name = "Sky aurora table", format = GraphicsFormat.R32G32B32A32_SFloat, enableRandomWrite = true,
            filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
        });
        d.traced = builder.CreateTransientTexture(new TextureDesc(d.tw, d.th)
        {
            name = "Sky aurora trace", format = GraphicsFormat.R16G16B16A16_SFloat, enableRandomWrite = true,
            filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
        });
        d.history = graph.ImportTexture(v.handle[1 - write]);
        d.result = graph.ImportTexture(v.handle[write]);
        builder.UseTexture(d.history, AccessFlags.Read);
        builder.UseTexture(d.result, AccessFlags.Write);
        builder.SetGlobalTextureAfterPass(d.result, TexId);
        builder.AllowPassCulling(false);
        builder.SetRenderFunc((PassData data, ComputeGraphContext ctx) => Execute(data, ctx.cmd));

        // Directions only (the aurora is too far away for the camera's movement to show): the view without its translation.
        Matrix4x4 view = cam.worldToCameraMatrix;
        view.SetColumn(3, new Vector4(0f, 0f, 0f, 1f));
        v.viewProj = p * view;
        v.valid = true;
        v.frame++;
    }

    static void Execute(PassData d, ComputeCommandBuffer cmd)
    {
        var cs = d.cs;
        cmd.SetComputeVectorParam(cs, OutId, d.traceOut);
        cmd.SetComputeVectorParam(cs, StepId, d.step);
        cmd.SetComputeVectorParam(cs, RayXId, d.rayX);
        cmd.SetComputeVectorParam(cs, RayYId, d.rayY);
        cmd.SetComputeVectorParam(cs, RayZId, d.rayZ);
        cmd.SetComputeVectorParam(cs, AxisId, d.axis);
        cmd.SetComputeVectorParam(cs, FrameXId, d.frameX);
        cmd.SetComputeVectorParam(cs, FrameYId, d.frameY);
        cmd.SetComputeVectorParam(cs, SunId, d.sun);
        cmd.SetComputeVectorParam(cs, ObserverId, d.observer);
        cmd.SetComputeVectorParam(cs, ShapeId, d.shape);
        cmd.SetComputeVectorParam(cs, FadeId, d.fade);
        cmd.SetComputeIntParam(cs, FormId, d.form);
        cmd.SetComputeIntParam(cs, StepsId, d.steps);
        cmd.SetComputeMatrixParam(cs, PrevId, d.prev);
        cmd.SetComputeFloatParam(cs, ValidId, d.valid);
        cmd.SetComputeTextureParam(cs, d.bake, ResultId, d.table);
        cmd.DispatchCompute(cs, d.bake, TableWidth / 64, TableRows, 1);

        cmd.SetComputeTextureParam(cs, d.trace, TableId, d.table);
        cmd.SetComputeTextureParam(cs, d.trace, HistoryId, d.history);
        cmd.SetComputeTextureParam(cs, d.trace, ResultId, d.traced);
        cmd.DispatchCompute(cs, d.trace, (d.tw + 7) / 8, (d.th + 7) / 8, 1);

        cmd.SetComputeTextureParam(cs, d.resolve, TracedId, d.traced);
        cmd.SetComputeTextureParam(cs, d.resolve, HistoryId, d.history);
        cmd.SetComputeTextureParam(cs, d.resolve, ResultId, d.result);
        cmd.DispatchCompute(cs, d.resolve, (d.w + 7) / 8, (d.h + 7) / 8, 1);
    }

    View Acquire(Camera cam, int w, int h)
    {
        if (!_views.TryGetValue(cam, out var v))
        {
            _dead.Clear();
            foreach (var c in _views.Keys) if (c == null) _dead.Add(c);
            foreach (var c in _dead) { _views[c].Release(); _views.Remove(c); }
            _views.Add(cam, v = new View());
        }
        if (v.w == w && v.h == h && v.rt[0] != null && v.rt[0].IsCreated() && v.rt[1].IsCreated()) return v;
        v.Release();
        v.w = w; v.h = h;
        for (int i = 0; i < 2; i++)
        {
            v.rt[i] = new RenderTexture(w, h, 0, GraphicsFormat.R16G16B16A16_SFloat)
            {
                name = "SkyAurora", enableRandomWrite = true, useMipMap = false,
                filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
            };
            v.rt[i].Create();
            v.handle[i] = RTHandles.Alloc(v.rt[i]);
        }
        return v;
    }

    void ReleaseViews()
    {
        if (_views.Count == 0) return;
        foreach (var v in _views.Values) v.Release();
        _views.Clear();
    }

    public void Dispose()
    {
        ReleaseViews();
        Visible = false;
        Shader.SetGlobalTexture(TexId, Texture2D.blackTexture);
        Shader.SetGlobalVector(GlowId, Vector4.zero);
    }
}
