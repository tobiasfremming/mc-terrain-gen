using System;
using UnityEngine;

// Wet ground from the water field (Shaders/Water/Field/WaterFieldWet.compute). Water under 1 cm is not drawn as water: it
// darkens the terrain. A window-sized RGBA8 texture (one texel per column, one channel per layer) holds
// saturate(depth / 1 cm) with a drying memory (Decay seconds to dry), and an RGBAHalf texture the layers' floors (relative
// to the window's origin y). Both are bound as globals with _WaterFieldWetRect = (origin x, origin z, size, origin y);
// WaterWetness() in WaterCaustics.hlsl takes max(its own, the field's) while the rect's z > 0. Two wet textures ping-pong
// (the kernel reads the previous one).
//
// Caustics (Task F): the same pass writes each layer's water surface (_WaterFieldSurf, RGBAHalf, relative to origin y,
// -6e4 where under 1 cm) and its sky flag and speed (_WaterFieldFlow: (Sky ? 1 : -1) * (1 + m/s)). WaterCaustics.hlsl
// reads them for the underwater caustics on field water and the caustics the water reflects onto rock above and beside
// it (WaterReflectedCaustics). PublishCaustics (every frame, from WaterField.Tick) sets their tunables and, with no
// WaterSystem in the scene, the caustic flipbook and the shore/caustic parameters WaterSystem would publish.
public sealed class WaterFieldWetness : IDisposable
{
    public const float WetDepth = 0.01f;
    public const float DrySeconds = 60f;

    static readonly int WetId = Shader.PropertyToID("_WaterFieldWet");
    static readonly int FloorId = Shader.PropertyToID("_WaterFieldFloor");
    static readonly int RectId = Shader.PropertyToID("_WaterFieldWetRect");
    static readonly int SurfId = Shader.PropertyToID("_WaterFieldSurf");
    static readonly int FlowId = Shader.PropertyToID("_WaterFieldFlow");
    static readonly int CausticsId = Shader.PropertyToID("_WaterFieldCaustics");
    static readonly int Caustics2Id = Shader.PropertyToID("_WaterFieldCaustics2");
    static readonly int Caustics3Id = Shader.PropertyToID("_WaterFieldCaustics3");
    static readonly int CausticTexId = Shader.PropertyToID("_WaterCausticTex");
    static readonly int CausticInfoId = Shader.PropertyToID("_WaterCausticInfo");
    static readonly int CausticInfo2Id = Shader.PropertyToID("_WaterCausticInfo2");
    static readonly int CausticParamsId = Shader.PropertyToID("_WaterCausticParams");
    static readonly int ShoreParamsId = Shader.PropertyToID("_WaterShoreParams");

    // The reflected caustics' gates (mirror of WaterFieldReflectGate in WaterCaustics.hlsl; keep the two identical):
    // none under DeepMin (0.05 m) of water, full from DeepFull (0.3 m), both from _WaterFieldCaustics2.zw; none on faces pointing
    // straight up (normal y over 0.97: flat shores stay plain), full from y 0.5 down (MC_REFLECT_FACING_*: slopes catch some).
    public const float DeepMin = 0.05f, DeepFull = 0.3f, UnderwaterRamp = 0.15f, CaveUnderwaterStrength = 0.5f;   // defaults; published each frame (WaterField), the shader falls back to 0.3 / 0.8 / 0.45 when unset
    public const float FacingFull = 0.5f, FacingNone = 0.97f;
    // The field water's underwater caustics with depth (mirror of WaterFieldDepthResponse): full from the ramp down to
    // UnderwaterFullDepth (MC_FIELD_CAUSTIC_FULL), then e-folding over UnderwaterDepthFade (_WaterFieldCaustics3.w).
    public const float UnderwaterFullDepth = 2.5f, UnderwaterDepthFade = 6f;
    // A pixel more than this under its column's floor is in another cavity (MC_FIELD_CAUSTIC_WALL); within it, an underwater wall.
    public const float UnderwaterWallReach = 4f;
    static readonly float[] BakedDepths = WaterCausticsBake.Settings.Default.depths;   // the flipbook's layout (no per-frame allocation)
    static readonly int WaterCountId = Shader.PropertyToID("_WaterCount");

    readonly ComputeShader _cs;
    readonly int _k;
    RenderTexture _a, _b, _floor, _surf, _flow;
    bool _flip;
    int _n;

    public RenderTexture Wet => _flip ? _b : _a;
    public RenderTexture Floor => _floor;
    public RenderTexture Surf => _surf;
    public RenderTexture Flow => _flow;

    // Smoothstep as HLSL's.
    static float Smooth(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }

    // 0..1: how much of the water's reflected caustic light a surface receives: `depth` m of water, the surface `h` m
    // above the water surface and `dist` m horizontally from the water column, its normal's y `ny`. CPU mirror of
    // WaterFieldReflectGate (WaterCaustics.hlsl).
    public static float ReflectGate(float depth, float h, float dist, float ny, float heightFade, float distFade,
                                    float deepMin = DeepMin, float deepFull = DeepFull)
    {
        if (h <= 0f) return 0f;
        float deep = Smooth(deepMin, deepFull, depth);
        float facing = 1f - Smooth(FacingFull, FacingNone, ny);
        float height = 1f - Smooth(0f, Mathf.Max(heightFade, 0.01f), h);
        float graze = Mathf.Exp(-dist / Mathf.Max(distFade, 0.01f));
        return deep * facing * height * graze;
    }

    // 0..1: the weight of the lamp-lit caustics under CAVE water (mirror of the underwater gate in WaterReflectedCaustics):
    // `columnDepth` the water column's depth, `below` m under its surface (none at the surface, in over `ramp`). Needs a
    // lamp in range as well (shader only).
    public static float CaveUnderwaterGate(float columnDepth, float below, float ramp = UnderwaterRamp,
                                           float deepMin = DeepMin, float deepFull = DeepFull)
    {
        if (below <= 1e-4f) return 0f;
        return Smooth(deepMin, Mathf.Max(deepFull, deepMin + 1e-3f), columnDepth) * Smooth(0f, ramp, below);
    }

    // 0..1: the depth response of the field water's underwater caustics `depth` m under the surface (CPU mirror of
    // WaterFieldDepthResponse in WaterCaustics.hlsl; keep the two identical).
    public static float UnderwaterDepthResponse(float depth, float ramp = UnderwaterRamp, float fade = UnderwaterDepthFade)
        => Smooth(0f, ramp, depth) * Mathf.Exp(-Mathf.Max(depth - UnderwaterFullDepth, 0f) / Mathf.Max(fade, 1e-3f));

    public WaterFieldWetness(ComputeShader cs)
    {
        _cs = cs;
        _k = cs.FindKernel("CSWet");
    }

    static RenderTexture Make(int n, RenderTextureFormat f)
    {
        var rt = new RenderTexture(n, n, 0, f, RenderTextureReadWrite.Linear)
        {
            enableRandomWrite = true, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "WaterFieldWet"
        };
        rt.Create();
        return rt;
    }

    // One pass: dt = seconds since the last pass (the drying).
    public void Run(WaterFieldSim sim, WaterGrid g, float dt)
    {
        int n = g.N;
        if (_a == null || _n != n)
        {
            ReleaseTextures();
            _a = Make(n, RenderTextureFormat.ARGB32);
            _b = Make(n, RenderTextureFormat.ARGB32);
            _floor = Make(n, RenderTextureFormat.ARGBFloat);
            _floor.filterMode = FilterMode.Point;
            _surf = Make(n, RenderTextureFormat.ARGBFloat);
            _surf.filterMode = FilterMode.Point;
            _flow = Make(n, RenderTextureFormat.ARGBHalf);
            _flow.filterMode = FilterMode.Point;
            _n = n; _flip = false;
            Clear(_a); Clear(_b);
        }
        var prev = Wet;
        var next = _flip ? _a : _b;
        _cs.SetBuffer(_k, "_Floor", sim.FloorBuffer);
        _cs.SetBuffer(_k, "_Ceil", sim.CeilBuffer);
        _cs.SetBuffer(_k, "_Flags", sim.FlagsBuffer);
        _cs.SetBuffer(_k, "_Depth", sim.DepthBuffer);
        _cs.SetBuffer(_k, "_Vel", sim.VelocityBuffer);
        _cs.SetTexture(_k, "_Prev", prev);
        _cs.SetTexture(_k, "_Wet", next);
        _cs.SetTexture(_k, "_FloorTex", _floor);
        _cs.SetTexture(_k, "_SurfTex", _surf);
        _cs.SetTexture(_k, "_FlowTex", _flow);
        _cs.SetInt("_N", n); _cs.SetInt("_L", WaterColumns.Layers);
        _cs.SetFloat("_WetDepth", WetDepth);
        _cs.SetFloat("_Decay", Mathf.Max(0f, dt) / DrySeconds);
        _cs.SetFloat("_OriginY", g.Origin.y);
        _cs.Dispatch(_k, (n + 7) / 8, (n + 7) / 8, 1);
        _flip = !_flip;
        Shader.SetGlobalTexture(WetId, next);
        Shader.SetGlobalTexture(FloorId, _floor);
        Shader.SetGlobalTexture(SurfId, _surf);
        Shader.SetGlobalTexture(FlowId, _flow);
        Shader.SetGlobalVector(RectId, new Vector4(g.Origin.x, g.Origin.z, n * g.Cell, g.Origin.y));
    }

    static void Clear(RenderTexture rt)
    {
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        GL.Clear(false, true, Color.clear);
        RenderTexture.active = prev;
    }

    // Tests: the current wet texture (channel = layer, 0..255).
    public Color32[] ReadWetNow() => Read(Wet, TextureFormat.RGBA32).GetPixels32();
    // Tests: the surface / floor / flow textures (channel = layer; heights relative to the window's origin y).
    public Color[] ReadSurfNow() => Read(_surf, TextureFormat.RGBAFloat).GetPixels();
    public Color[] ReadFloorNow() => Read(_floor, TextureFormat.RGBAFloat).GetPixels();
    public Color[] ReadFlowNow() => Read(_flow, TextureFormat.RGBAHalf).GetPixels();

    // The caustics' globals, every frame (WaterField.Tick). `strength` the reflected caustics' (0 = off), `heightFade` m
    // above the water by which they are gone, `distFade` m (e-folding) horizontally from the water, `scale` the pattern's
    // size as a multiple of the underwater tile, `underwater` the field water's underwater caustic strength, `flowSpeedup`
    // how much faster the pattern runs on fast water (0.5 = 1.5x at 2 m/s and above). `flipbook` is published (with
    // WaterSystem's default parameters) only when no WaterSystem is enabled; else WaterSystem's own values stand.
    public static void PublishCaustics(float strength, float heightFade, float distFade, float scale, float underwater,
                                       float flowSpeedup, Texture2DArray flipbook,
                                       float deepMin = DeepMin, float deepFull = DeepFull, float underwaterRamp = UnderwaterRamp, float caveUnderwater = CaveUnderwaterStrength, bool caveWater = true,
                                       float underwaterDepthFade = UnderwaterDepthFade)
    {
        var ws = WaterSystem.Instance;
        bool own = ws == null || !ws.isActiveAndEnabled;
        float speed = own ? 1f : ws.causticSpeed, loop = own ? 12f : ws.causticLoopSeconds;
        var tex = own ? flipbook : ws.causticTexture;
        int depths = BakedDepths.Length;
        float frames = tex != null && tex.depth >= depths ? tex.depth / depths : 0f;
        float loops = Time.timeSinceLevelLoad * speed / Mathf.Max(0.1f, loop);
        float fast = Mathf.Repeat(loops * (1f + Mathf.Max(0f, flowSpeedup)), 1f) * frames;
        if (own)
        {
            if (frames > 0f)
            {
                var d = BakedDepths;
                float f1 = Mathf.Repeat(loops, 1f) * frames, f2 = Mathf.Repeat(loops * 0.77f + 0.33f, 1f) * frames;
                Shader.SetGlobalTexture(CausticTexId, tex);
                Shader.SetGlobalVector(CausticInfoId, new Vector4(frames, f1, f2, tex.width));
                Shader.SetGlobalVector(CausticInfo2Id, new Vector4(d[0], d[1], 1f, 0f));
            }
            else Shader.SetGlobalVector(CausticInfo2Id, Vector4.zero);
            // WaterSystem's defaults (causticScale, causticSpeed, causticStrength, causticDepthFade; wetBandHeight, wetDarkening)
            Shader.SetGlobalVector(CausticParamsId, new Vector4(4.5f, 1f, 0.9f, 2.5f));
            Shader.SetGlobalVector(ShoreParamsId, new Vector4(0.45f, 0.62f, 0f, 0f));
            Shader.SetGlobalFloat(WaterCountId, 0f);
        }
        Shader.SetGlobalVector(CausticsId, new Vector4(Mathf.Max(0f, strength), Mathf.Max(0.01f, heightFade), Mathf.Max(0.01f, distFade), Mathf.Max(0.05f, scale)));
        Shader.SetGlobalVector(Caustics2Id, new Vector4(fast, Mathf.Max(0f, underwater), Mathf.Max(0f, deepMin), Mathf.Max(deepMin + 0.01f, deepFull)));
        Shader.SetGlobalVector(Caustics3Id, new Vector4(Mathf.Max(0.02f, underwaterRamp), Mathf.Max(0f, caveUnderwater), caveWater ? 1f : 0f, Mathf.Max(0.1f, underwaterDepthFade)));
    }

    static Texture2D Read(RenderTexture rt, TextureFormat f)
    {
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        var t = new Texture2D(rt.width, rt.height, f, false, true);
        t.ReadPixels(new Rect(0, 0, rt.width, rt.height), 0, 0);
        t.Apply();
        RenderTexture.active = prev;
        return t;
    }

    void ReleaseTextures()
    {
        foreach (var rt in new[] { _a, _b, _floor, _surf, _flow }) if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
        _a = _b = _floor = _surf = _flow = null;
    }

    public void Dispose()
    {
        ReleaseTextures();
        Shader.SetGlobalVector(RectId, Vector4.zero);   // the terrain shader's branch off
        Shader.SetGlobalVector(CausticsId, Vector4.zero);
        Shader.SetGlobalVector(Caustics2Id, Vector4.zero);
    }
}
