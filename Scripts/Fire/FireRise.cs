using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

// The smoke over a near fire as a fluid: a second box, coarser and much higher than the flames' (FireFluid3D), laid along the way the smoke goes. Kernels: Shaders/Fire/FireRise.hlsl.
// It takes over the flames' box's own speed, warmth and fading smoke where they overlap, and hands its smoke on to a SmokeColumn at its far end. FireSite owns it, for the nearest fires only.
public sealed class FireRise : IDisposable
{
    // So many fires, the nearest ones, have one, up to so many metres off.
    public static int Most = 2; public static float Near = 45f;
    // Steps a second; the picture carries the smoke on in between.
    public static float Rate = 20f;
    // 11 m high, 4.5 m wide; the smoke in cells of 7 cm
    static readonly Vector3Int kCells = new Vector3Int(32, 80, 32); const float kCell = 0.14f, kPhase = 2f; const int kFine = 2;

    public static float Swirl = 5f, Lift = 45f, Stir = 0.35f, Cools = 0.04f, Loss = 0.02f, Bite = 1f, Shade = 2.5f;
    const int kStart = 0, kAdvect = 1, kCurl = 2, kForces = 3, kDiv = 4, kPressure = 5, kProject = 6, kRest = 7, kPredict = 8, kCorrect = 9, kSeen = 10, kLight = 11, kMeasure = 12, kClear = 13;
    static readonly string[] s_names = { "CSRiseStart", "CSRiseAdvect", "CSRiseCurl", "CSRiseForces", "CSRiseDivergence", "CSRisePressure", "CSRiseProject", "CSRiseRest", "CSRisePredict", "CSRiseCorrect", "CSRiseSeen", "CSRiseLight", "CSRiseMeasure", "CSRiseMeasureClear" };
    static readonly int[] s_kernels = new int[14]; static ComputeShader s_of;

    readonly ComputeShader _cs; readonly GraphicsBuffer _measure; readonly RenderTexture _curl, _new, _p, _div, _seen, _lit;
    readonly RenderTexture[] _vel = new RenderTexture[2], _gas = new RenderTexture[2], _rest0 = new RenderTexture[2], _rest1 = new RenderTexture[2];
    struct Pose { public Vector3 at, x, y, z; }
    Pose _now, _was; Vector3 _way; Vector2 _phase = new Vector2(0f, 0.5f); bool _fresh = true;
    public static Vector3 Size => (Vector3)kCells * kCell;
    public Vector3 Middle => _now.at + 0.5f * (_now.x * Size.x + _now.y * Size.y + _now.z * Size.z); public Vector3 Way => _now.y;
    public float Late;          // s since the last step
    public GraphicsBuffer Measured => _measure; public const int Words = 6;

    static int Id(string s) => Shader.PropertyToID(s);
    static readonly int s_vel = Id("_RiseVel"), s_curl = Id("_RiseCurl"), s_rest = Id("_RiseRest"), s_gas = Id("_RiseGas"), s_new = Id("_RiseNew"), s_p = Id("_RiseP"), s_div = Id("_RiseDiv"), s_seen = Id("_RiseSeen"), s_n = Id("_RiseN"), s_fine = Id("_RiseFine"), s_cell = Id("_RiseCell"), s_how = Id("_RiseHow"), s_how2 = Id("_RiseHow2"), s_sun = Id("_RiseSun"),
        s_at = Id("_RiseAt"), s_x = Id("_RiseX"), s_y = Id("_RiseY"), s_z = Id("_RiseZ"), s_atWas = Id("_RiseAtWas"), s_xWas = Id("_RiseXWas"), s_yWas = Id("_RiseYWas"), s_zWas = Id("_RiseZWas"), s_emit = Id("_RiseEmit"), s_emit2 = Id("_RiseEmit2"), s_dt = Id("_Dt"), s_colour = Id("_Colour"), s_over = Id("_Over"), s_fill = Id("_ShiftFill"),
        s_out4 = Id("_Out4"), s_out2 = Id("_Out2"), s_out1 = Id("_Out1"), s_lowVel = Id("_Vel"), s_lowGas = Id("_Gas"), s_measure = Id("_Measure"),
        s_rest0 = Id("_RiseRest0"), s_rest1 = Id("_RiseRest1"), s_lit = Id("_RiseLit"), s_box = Id("_RiseBox"), s_look = Id("_RiseLook"), s_late = Id("_RiseLate"), s_kind = Id("_RiseColour"), s_lamp = Id("_RiseLamp"), s_lampLight = Id("_RiseLampLight");

    public static bool Ready(ComputeShader cs)
    {
        if (cs == null || !cs.HasKernel("CSRiseMeasureClear")) return false; if (s_of != cs) { for (int i = 0; i < s_names.Length; i++) s_kernels[i] = cs.FindKernel(s_names[i]); s_of = cs; }
        for (int i = 0; i < s_kernels.Length; i++) if (!cs.IsSupported(s_kernels[i])) return false; return true;
    }

    // heart: the middle of what burns; wind there, m/s
    public FireRise(ComputeShader cs, Vector3 heart, Vector3 wind)
    {
        _cs = cs; var g = kCells * kFine; const GraphicsFormat four = GraphicsFormat.R16G16B16A16_SFloat, two = GraphicsFormat.R16G16_SFloat, one = GraphicsFormat.R32_SFloat;
        for (int i = 0; i < 2; i++) { _vel[i] = Make("Smoke velocity", kCells, four); _gas[i] = Make("Smoke", g, two); _rest0[i] = Make("Smoke detail places", kCells, four); _rest1[i] = Make("Smoke detail places", kCells, four); }
        _curl = Make("Smoke curl", kCells, four); _new = Make("Smoke, carried", g, two); _p = Make("Smoke pressure", kCells, one); _div = Make("Smoke divergence", kCells, one);
        _seen = Make("Smoke blocks", new Vector3Int(g.x / 4, g.y / 4, g.z / 4), one); _lit = Make("Smoke light", kCells, two); _measure = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Words, 4);
        _way = Direction(wind); Place(heart); _was = _now;
    }
    static RenderTexture Make(string name, Vector3Int n, GraphicsFormat format)
    {
        var t = new RenderTexture(new RenderTextureDescriptor(n.x, n.y, format, 0) { dimension = TextureDimension.Tex3D, volumeDepth = n.z, enableRandomWrite = true, useMipMap = false, msaaSamples = 1 }) { name = name, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        t.Create(); return t;
    }
    public bool Lost => !_gas[0].IsCreated() || !_gas[1].IsCreated() || !_vel[0].IsCreated() || !_vel[1].IsCreated() || !_rest0[0].IsCreated();
    public void Dispose()
    {
        foreach (var t in new[] { _vel[0], _vel[1], _gas[0], _gas[1], _rest0[0], _rest0[1], _rest1[0], _rest1[1], _curl, _new, _p, _div, _seen, _lit }) if (t != null) { t.Release(); CoreUtils.Destroy(t); }
        _measure.Dispose();
    }

    // The smoke of a small fire climbs at 1 to 2 m/s.
    public static Vector3 Direction(Vector3 wind) { wind.y = 0f; return (Vector3.up * 1.7f + Vector3.ClampMagnitude(wind, 12f)).normalized; }
    void Place(Vector3 heart)
    {
        Vector3 y = _way, x = Vector3.Cross(y, Mathf.Abs(y.z) < 0.9f ? Vector3.forward : Vector3.right).normalized;
        if (!_fresh) x = (_now.x - y * Vector3.Dot(_now.x, y)).normalized;        // the sides turn as little as possible
        Vector3 z = Vector3.Cross(x, y), box = Size; _now = new Pose { x = x, y = y, z = z, at = heart + y * 0.35f - x * (0.5f * box.x) - z * (0.5f * box.z) };
    }

    // share: how much of the smoke that leaves the flames' box comes in here, 0..1. fumes: m^2 of smoke a second straight from hot wood round 'heart'. hiding: 1/m of smoke 1 (FireLook.smoke).
    public void Step(CommandBuffer cmd, FireFluid3D low, float dt, Vector3 heart, Vector3 wind, float share, float fumes, float hiding, Vector3 toSun)
    {
        Vector3 foot = _now.at + _now.x * (0.5f * Size.x) + _now.z * (0.5f * Size.z) - _now.y * 0.35f; _was = _now; _way = Vector3.Slerp(_way, Direction(wind), 1f - Mathf.Exp(-dt / 1.2f)).normalized; Place(Vector3.Lerp(foot, heart, 1f - Mathf.Exp(-dt / 0.6f))); if (_fresh) _was = _now;
        low.Lend(cmd, dt); Consts(cmd, dt, share, hiding, toSun); const float r = 0.28f;
        cmd.SetComputeVectorParam(_cs, s_emit, new Vector4(heart.x, heart.y + 0.12f, heart.z, r)); cmd.SetComputeVectorParam(_cs, s_emit2, new Vector4(fumes / (Mathf.Max(0.1f, hiding) * 5.57f * r * r * r), 0.035f * Mathf.Clamp01(4f * fumes), 0f, 0f));
        if (_fresh) { Start(cmd, low, _vel[0], 1); Start(cmd, low, _rest0[0], 0); Start(cmd, low, _rest1[0], 0); Empty(cmd, _gas[0]); Empty(cmd, _p); Empty(cmd, _seen); _fresh = false; }

        int k = Kernel(cmd, kAdvect, _vel[0], _vel[1]); low.LendWind(cmd, k); Run(cmd, k); Swap(_vel);
        k = Kernel(cmd, kCurl, _vel[0], _curl); Run(cmd, k);
        k = Kernel(cmd, kForces, _vel[0], _vel[1]); low.LendWind(cmd, k); Low(cmd, k, low); cmd.SetComputeTextureParam(_cs, k, s_curl, _curl); cmd.SetComputeTextureParam(_cs, k, s_gas, _gas[0]); Run(cmd, k); Swap(_vel);
        k = s_kernels[kDiv]; cmd.SetComputeTextureParam(_cs, k, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, k, s_out1, _div); Run(cmd, k);
        k = s_kernels[kPressure]; cmd.SetComputeTextureParam(_cs, k, s_div, _div); cmd.SetComputeTextureParam(_cs, k, s_out1, _p);
        for (int i = 0; i < 12; i++) { cmd.SetComputeIntParam(_cs, s_colour, i & 1); cmd.DispatchCompute(_cs, k, (kCells.x / 2 + 3) / 4, kCells.y / 4, kCells.z / 4); }
        k = Kernel(cmd, kProject, _vel[0], _vel[1]); cmd.SetComputeTextureParam(_cs, k, s_p, _p); Run(cmd, k); Swap(_vel);

        Places(cmd, low, _rest0, ref _phase.x, dt); Places(cmd, low, _rest1, ref _phase.y, dt);
        k = s_kernels[kPredict]; Gas(cmd, k, _new); Fine(cmd, k);
        k = s_kernels[kCorrect]; Gas(cmd, k, _gas[1]); Low(cmd, k, low); low.LendWind(cmd, k); cmd.SetComputeTextureParam(_cs, k, s_new, _new); Fine(cmd, k); Swap(_gas);
        k = s_kernels[kSeen]; cmd.SetComputeTextureParam(_cs, k, s_gas, _gas[0]); cmd.SetComputeTextureParam(_cs, k, s_out1, _seen); cmd.DispatchCompute(_cs, k, (_seen.width + 3) / 4, (_seen.height + 3) / 4, (_seen.volumeDepth + 3) / 4);
        k = s_kernels[kLight]; cmd.SetComputeTextureParam(_cs, k, s_gas, _gas[0]); cmd.SetComputeTextureParam(_cs, k, s_out2, _lit); Run(cmd, k); Late = 0f;
    }
    // The smoke that leaves at the far end, into Measured. After Step, in the same buffer.
    public void Measure(CommandBuffer cmd, FireFluid3D low)
    {
        int k = s_kernels[kClear]; cmd.SetComputeBufferParam(_cs, k, s_measure, _measure); cmd.DispatchCompute(_cs, k, 1, 1, 1);
        k = s_kernels[kMeasure]; low.LendWind(cmd, k); cmd.SetComputeTextureParam(_cs, k, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, k, s_gas, _gas[0]); cmd.SetComputeBufferParam(_cs, k, s_measure, _measure); Run(cmd, k);
    }
    // From what Measure wrote: m^2 of smoke a second, where it begins to leave (world), how wide.
    public float Leaves(Unity.Collections.NativeArray<uint> d, float hiding, out Vector3 at, out float wide)
    {
        Vector3 box = Size; at = Middle + Way * (0.3f * box.y); wide = 1f; if (d.Length < Words || d[0] == 0) return 0f;
        float all = d[0]; Vector3 u = new Vector3(d[1], d[2], d[3]) / all, p = Vector3.Scale(u, box); float dx = p.x - 0.5f * box.x, dz = p.z - 0.5f * box.z, along = Mathf.Sqrt(Mathf.Max(0f, d[5] / all - u.y * u.y)) * box.y;
        p.y -= along; at = _now.at + _now.x * p.x + _now.y * p.y + _now.z * p.z; wide = Mathf.Sqrt(Mathf.Max(0.04f, 0.5f * (d[4] / all - dx * dx - dz * dz))); return all / 1024f * kCell * kCell * kCell * hiding;
    }

    void Consts(CommandBuffer cmd, float dt, float share, float hiding, Vector3 toSun)
    {
        cmd.SetComputeFloatParam(_cs, s_dt, dt); cmd.SetComputeFloatParam(_cs, s_over, 1.7f); FireFluid3D.Ints(cmd, _cs, s_n, kCells); cmd.SetComputeIntParam(_cs, s_fine, kFine); cmd.SetComputeVectorParam(_cs, s_cell, new Vector4(kCell, 0f, 0f, 0f));
        cmd.SetComputeVectorParam(_cs, s_at, _now.at); cmd.SetComputeVectorParam(_cs, s_x, _now.x); cmd.SetComputeVectorParam(_cs, s_y, _now.y); cmd.SetComputeVectorParam(_cs, s_z, _now.z);
        cmd.SetComputeVectorParam(_cs, s_atWas, _was.at); cmd.SetComputeVectorParam(_cs, s_xWas, _was.x); cmd.SetComputeVectorParam(_cs, s_yWas, _was.y); cmd.SetComputeVectorParam(_cs, s_zWas, _was.z);
        cmd.SetComputeVectorParam(_cs, s_how, new Vector4(Lift, Swirl, Cools, share)); cmd.SetComputeVectorParam(_cs, s_how2, new Vector4(Stir, Loss, 0.45f, 0f)); cmd.SetComputeVectorParam(_cs, s_sun, new Vector4(toSun.x, toSun.y, toSun.z, hiding * Shade));
    }
    int Kernel(CommandBuffer cmd, int which, RenderTexture vel, RenderTexture to) { int k = s_kernels[which]; cmd.SetComputeTextureParam(_cs, k, s_vel, vel); cmd.SetComputeTextureParam(_cs, k, s_out4, to); return k; }
    void Low(CommandBuffer cmd, int k, FireFluid3D low) { cmd.SetComputeTextureParam(_cs, k, s_lowVel, low.Velocity); cmd.SetComputeTextureParam(_cs, k, s_lowGas, low.Gas); }
    void Gas(CommandBuffer cmd, int k, RenderTexture to) { cmd.SetComputeTextureParam(_cs, k, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, k, s_gas, _gas[0]); cmd.SetComputeTextureParam(_cs, k, s_seen, _seen); cmd.SetComputeTextureParam(_cs, k, s_out2, to); }
    void Run(CommandBuffer cmd, int k) => cmd.DispatchCompute(_cs, k, kCells.x / 4, kCells.y / 4, kCells.z / 4);
    void Fine(CommandBuffer cmd, int k) => cmd.DispatchCompute(_cs, k, kCells.x * kFine / 4, kCells.y * kFine / 4, kCells.z * kFine / 4);
    void Start(CommandBuffer cmd, FireFluid3D low, RenderTexture t, int fill) { int k = s_kernels[kStart]; low.LendWind(cmd, k); cmd.SetComputeIntParam(_cs, s_fill, fill); cmd.SetComputeTextureParam(_cs, k, s_out4, t); Run(cmd, k); }
    static void Empty(CommandBuffer cmd, RenderTexture t) { cmd.SetRenderTarget(t, 0, CubemapFace.Unknown, RenderTargetIdentifier.AllDepthSlices); cmd.ClearRenderTarget(false, true, Color.clear); }
    void Places(CommandBuffer cmd, FireFluid3D low, RenderTexture[] pair, ref float phase, float dt)
    {
        phase += dt / kPhase; if (phase >= 1f) { phase -= 1f; Start(cmd, low, pair[0], 0); return; }
        int k = s_kernels[kRest]; cmd.SetComputeTextureParam(_cs, k, s_vel, _vel[0]); cmd.SetComputeTextureParam(_cs, k, s_rest, pair[0]); cmd.SetComputeTextureParam(_cs, k, s_out4, pair[1]); Run(cmd, k); Swap(pair);
    }
    static void Swap(RenderTexture[] p) => (p[0], p[1]) = (p[1], p[0]);

    // For the picture (Resources/Fire/FireRiseLook.hlsl). colour: of the smoke; lamp and glow: the fire's own light.
    public void Bind(MaterialPropertyBlock m, float hiding, Vector3 colour, Vector3 lamp, Vector3 glow)
    {
        m.SetTexture(s_vel, _vel[0]); m.SetTexture(s_gas, _gas[0]); m.SetTexture(s_rest0, _rest0[0]); m.SetTexture(s_rest1, _rest1[0]); m.SetTexture(s_lit, _lit); m.SetTexture(s_seen, _seen); Vector3 b = Size;
        m.SetVector(s_at, _now.at); m.SetVector(s_x, _now.x); m.SetVector(s_y, _now.y); m.SetVector(s_z, _now.z); m.SetVector(s_box, new Vector4(b.x, b.y, b.z, kCell / kFine));
        float p = 1f - Mathf.Abs(2f * _phase.x - 1f), q = 1f - Mathf.Abs(2f * _phase.y - 1f), n = 1f / Mathf.Max(0.1f, Mathf.Sqrt(p * p + q * q)); m.SetVector(s_look, new Vector4(hiding, Bite, p * n, q * n)); m.SetVector(s_late, new Vector4(Mathf.Min(Late, 0.1f), 0f, 0f, 0f));
        m.SetVector(s_kind, colour); m.SetVector(s_lamp, lamp); m.SetVector(s_lampLight, glow);
    }
}
