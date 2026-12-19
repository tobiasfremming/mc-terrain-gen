using System;
using UnityEngine;

// Wet ground from the water field (Shaders/Water/Field/WaterFieldWet.compute). Water under 1 cm is not drawn as water: it
// darkens the terrain. A window-sized RGBA8 texture (one texel per column, one channel per published layer: up to four
// of the column's WaterColumns.Layers, in their order - PickLayers; the drying memory follows its layer) holds
// saturate(depth / 1 cm) with a drying memory (Decay seconds to dry), and an RGBAHalf texture the layers' floors (relative
// to the window's origin y). Both are bound as globals with _WaterFieldWetRect = (origin x, origin z, size, origin y);
// WaterWetness() in WaterCaustics.hlsl takes max(its own, the field's) while the rect's z > 0. Two wet textures ping-pong
// (the kernel reads the previous one).
//
// Caustics (Task F): the same pass writes each layer's water surface (_WaterFieldSurf, RGBAFloat, relative to origin y:
// floor + depth, a dry layer its floor, -6e4 with no layer; read bilinearly over four columns, WaterFieldAt) and its sky flag and speed (_WaterFieldFlow: (Sky ? 1 : -1) * (1 + m/s)). WaterCaustics.hlsl
// reads them for the underwater caustics on field water and the caustics the water reflects onto rock above and beside
// it (WaterReflectedCaustics). PublishCaustics (every frame, from WaterField.Tick) sets their tunables and, with no
// WaterSystem in the scene, the caustic flipbook and the shore/caustic parameters WaterSystem would publish.
//
// Water nearby (2026-12-19): two more passes (CSNearRow, CSNearCol) write _WaterFieldNear, per column the offset in cells
// to the nearest column with deep-enough water within NearEnd m (an exact Euclidean nearest, in two separable passes).
// WaterReflectedCaustics fetches it once: dry terrain stops there, and the gate gets the true distance to the water (no
// contour bands at probe distances).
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
    static readonly int NearId = Shader.PropertyToID("_WaterFieldNear");
    static readonly int NearInfoId = Shader.PropertyToID("_WaterFieldNearInfo");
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
    // The near texture's reach and the gate's taper to it (MC_REFLECT_NEAR_TAPER / _END): the distance weight goes to 0
    // from NearTaper to NearEnd m, so the reach ends without a hard cut.
    public const float NearTaper = 7.25f, NearEnd = 8.5f;
    public const float NearNone = 1e4f;   // the near texture's "no deep water in reach" (x)
    const int NearMaxCells = 40;
    // The near passes' radius in cells: every column within NearEnd m (to its nearest edge) of the pixel's column.
    public static int NearRadiusCells(float cell) => Mathf.Clamp(Mathf.CeilToInt(NearEnd / Mathf.Max(cell, 1e-3f) + 0.5f), 1, NearMaxCells);
    // The field water's underwater caustics with depth (mirror of WaterFieldDepthResponse): full from the ramp down to
    // UnderwaterFullDepth (MC_FIELD_CAUSTIC_FULL), then e-folding over UnderwaterDepthFade (_WaterFieldCaustics3.w).
    public const float UnderwaterFullDepth = 2.5f, UnderwaterDepthFade = 6f;
    // A column's layer for a pixel: the highest floor at most this far over it (MC_FIELD_CAUSTIC_UNDER; UnderwaterLayer).
    public const float UnderwaterBelowFloor = 1f;
    static readonly float[] BakedDepths = WaterCausticsBake.Settings.Default.depths;   // the flipbook's layout (no per-frame allocation)
    static readonly int WaterCountId = Shader.PropertyToID("_WaterCount");

    readonly ComputeShader _cs;
    readonly int _k, _kRow, _kCol;
    RenderTexture _a, _b, _floor, _surf, _flow, _row, _near;
    ComputeBuffer _pick;   // per column: the layers the last pass published (CSWet's _Pick)
    bool _flip;
    int _n;

    public RenderTexture Wet => _flip ? _b : _a;
    public RenderTexture Floor => _floor;
    public RenderTexture Surf => _surf;
    public RenderTexture Flow => _flow;
    public RenderTexture Near => _near;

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
        float graze = Mathf.Exp(-dist / Mathf.Max(distFade, 0.01f)) * (1f - Smooth(NearTaper, NearEnd, dist));
        return deep * facing * height * graze;
    }

    // The layer one column brings to a pixel at height `py` (relative to the window's origin y): the one with the highest
    // floor at or under py + UnderwaterBelowFloor; -1 = none (the column takes no part, the others are renormalised).
    // CPU mirror of WaterFieldAt's channel choice (WaterCaustics.hlsl), per column of its four bilinear taps.
    public static int UnderwaterLayer(float py, params float[] floors)
    {
        int best = -1;
        for (int c = 0; c < floors.Length; c++)
            if (floors[c] <= py + UnderwaterBelowFloor && (best < 0 || floors[c] > floors[best])) best = c;
        return best;
    }

    // CPU mirror of CSNearRow + CSNearCol: per column (row-major, j * n + i) the offset in cells to the nearest column
    // with a layer of surface - floor >= deepMin within `radius` cells, (NearNone, NearNone) where none. `surf` / `floor`
    // as the textures (channel = layer).
    public static Vector2[] NearestDeepReference(Color[] surf, Color[] floor, int n, int radius, float deepMin)
    {
        var deep = new bool[n * n];
        for (int q = 0; q < n * n; q++)
            for (int c = 0; c < 4; c++)
                if (surf[q][c] - floor[q][c] >= deepMin) { deep[q] = true; break; }
        var row = new float[n * n];
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                float best = NearNone;
                for (int dx = -radius; dx <= radius; dx++)
                {
                    int x = i + dx;
                    if (x < 0 || x >= n) continue;
                    if (Mathf.Abs(dx) < Mathf.Abs(best) && deep[j * n + x]) best = dx;
                }
                row[j * n + i] = best;
            }
        var near = new Vector2[n * n];
        for (int j = 0; j < n; j++)
            for (int i = 0; i < n; i++)
            {
                var best = new Vector2(NearNone, NearNone);
                float bestD2 = radius * radius + 0.5f;
                for (int dz = -radius; dz <= radius; dz++)
                {
                    int z = j + dz;
                    if (z < 0 || z >= n) continue;
                    float dx = row[z * n + i];
                    if (dx > 1e3f) continue;
                    float d2 = dx * dx + dz * dz;
                    if (d2 < bestD2) { bestD2 = d2; best = new Vector2(dx, dz); }
                }
                near[j * n + i] = best;
            }
        return near;
    }

    // 0..1: how much of the water a face sees by its horizontal direction (mirror of the shader's `aim`): `toWater` from
    // the pixel to the water column's centre (xz), `normalXZ` the face normal's xz, `dist` the distance to the column.
    // Faces pointing (nearly) down and pixels over the water's own column: all; a face turned away from the water: none.
    public static float AimAtWater(Vector2 toWater, Vector2 normalXZ, float dist)
    {
        float lenH = normalXZ.magnitude;
        if (lenH <= 0.15f || dist <= 0f) return 1f;
        return Smooth(-0.25f, 0.5f, Vector2.Dot(toWater, normalXZ) / Mathf.Max(toWater.magnitude * lenH, 1e-4f));
    }

    // The reflected caustics' true horizontal distance (m) from a point `p` (xz, relative to the window's origin) to
    // column (ci, cj)'s square (mirror of the shader's `dist`).
    public static float DistanceToColumn(Vector2 p, int ci, int cj, float cell)
    {
        float dx = Mathf.Max(Mathf.Abs((ci + 0.5f) * cell - p.x) - 0.5f * cell, 0f);
        float dz = Mathf.Max(Mathf.Abs((cj + 0.5f) * cell - p.y) - 0.5f * cell, 0f);
        return Mathf.Sqrt(dx * dx + dz * dz);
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
        _kRow = cs.FindKernel("CSNearRow");
        _kCol = cs.FindKernel("CSNearCol");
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
            _row = Make(n, RenderTextureFormat.RFloat);
            _row.filterMode = FilterMode.Point;
            _near = Make(n, RenderTextureFormat.RGHalf);
            _near.filterMode = FilterMode.Point;
            _pick = new ComputeBuffer(n * n, sizeof(uint));
            _pick.SetData(new uint[n * n]);   // no previous set: the cleared memory maps to no layer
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
        _cs.SetBuffer(_k, "_Pick", _pick);
        _cs.SetTexture(_k, "_Wet", next);
        _cs.SetTexture(_k, "_FloorTex", _floor);
        _cs.SetTexture(_k, "_SurfTex", _surf);
        _cs.SetTexture(_k, "_FlowTex", _flow);
        _cs.SetInt("_N", n); _cs.SetInt("_L", WaterColumns.Layers);
        _cs.SetFloat("_WetDepth", WetDepth);
        _cs.SetFloat("_Decay", Mathf.Max(0f, dt) / DrySeconds);
        _cs.SetFloat("_OriginY", g.Origin.y);
        _cs.Dispatch(_k, (n + 7) / 8, (n + 7) / 8, 1);

        // water nearby: the reflected gate's depth minimum (published by PublishCaustics; the shader's 0.3 when unset)
        var c2 = Shader.GetGlobalVector(Caustics2Id);
        int radius = NearRadiusCells(g.Cell);
        _cs.SetInt("_NearR", radius);
        _cs.SetFloat("_DeepMin", c2.w > 0f ? c2.z : 0.3f);
        _cs.SetTexture(_kRow, "_SurfIn", _surf);
        _cs.SetTexture(_kRow, "_FloorIn", _floor);
        _cs.SetTexture(_kRow, "_RowOut", _row);
        _cs.Dispatch(_kRow, (n + 7) / 8, (n + 7) / 8, 1);
        _cs.SetTexture(_kCol, "_RowIn", _row);
        _cs.SetTexture(_kCol, "_NearOut", _near);
        _cs.Dispatch(_kCol, (n + 7) / 8, (n + 7) / 8, 1);
        _flip = !_flip;
        Shader.SetGlobalTexture(WetId, next);
        Shader.SetGlobalTexture(FloorId, _floor);
        Shader.SetGlobalTexture(SurfId, _surf);
        Shader.SetGlobalTexture(FlowId, _flow);
        Shader.SetGlobalTexture(NearId, _near);
        Shader.SetGlobalVector(NearInfoId, new Vector4(g.Cell, n, 1f, 1f / n));
        Shader.SetGlobalVector(RectId, new Vector4(g.Origin.x, g.Origin.z, n * g.Cell, g.Origin.y));
    }

    static void Clear(RenderTexture rt)
    {
        var prev = RenderTexture.active;
        RenderTexture.active = rt;
        GL.Clear(false, true, Color.clear);
        RenderTexture.active = prev;
    }

    // Tests: the current wet texture (0..255; channel c = the c-th layer of the column's published set, ReadPickNow).
    public Color32[] ReadWetNow() => Read(Wet, TextureFormat.RGBA32).GetPixels32();
    // Tests: the surface / floor / flow textures (channels as the wet texture's; heights relative to the window's origin y).
    public Color[] ReadSurfNow() => Read(_surf, TextureFormat.RGBAFloat).GetPixels();
    public Color[] ReadFloorNow() => Read(_floor, TextureFormat.RGBAFloat).GetPixels();
    public Color[] ReadFlowNow() => Read(_flow, TextureFormat.RGBAHalf).GetPixels();
    // Tests: the near texture (r, g = the offset in cells to the nearest deep column; r = NearNone where none).
    public Color[] ReadNearNow() => Read(_near, TextureFormat.RGBAFloat).GetPixels();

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
        foreach (var rt in new[] { _a, _b, _floor, _surf, _flow, _row, _near }) if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
        _a = _b = _floor = _surf = _flow = _row = _near = null;
        _pick?.Release(); _pick = null;
    }

    // Tests: each column's published layers (bit l), as the last pass left them.
    public uint[] ReadPickNow() { var a = new uint[_n * _n]; _pick.GetData(a); return a; }

    // CPU mirror of CSWet's WFPick (WaterFieldWet.compute; keep the two identical): the layers (bit l) a column with
    // `valid` layers, `wet` of them wet (water, or drying memory), publishes in the four channels, in layer order. Four
    // or fewer valid: all. More: the wet ones top down, then the layer just above each published wet one (the cavity
    // over the water, so its own floor is published), then the rest top down, up to four.
    public static uint PickLayers(uint valid, uint wet)
    {
        int nv = 0;
        for (int a = 0; a < 32; a++) if ((valid & (1u << a)) != 0) nv++;
        if (nv <= 4) return valid;
        uint pick = 0u; int taken = 0;
        for (int a = kPickMax - 1; a >= 0; a--)
            if ((wet & valid & (1u << a)) != 0 && taken < 4) { pick |= 1u << a; taken++; }
        for (int b = kPickMax - 2; b >= 0; b--)
            if ((pick & (1u << b)) != 0 && (valid & ~pick & (2u << b)) != 0 && taken < 4) { pick |= 2u << b; taken++; }
        for (int c = kPickMax - 1; c >= 0; c--)
            if ((valid & ~pick & (1u << c)) != 0 && taken < 4) { pick |= 1u << c; taken++; }
        return pick;
    }
    const int kPickMax = 8;   // WF_LMAX

    public void Dispose()
    {
        ReleaseTextures();
        Shader.SetGlobalVector(RectId, Vector4.zero);   // the terrain shader's branch off
        Shader.SetGlobalVector(CausticsId, Vector4.zero);
        Shader.SetGlobalVector(Caustics2Id, Vector4.zero);
        Shader.SetGlobalVector(NearInfoId, Vector4.zero);
    }
}
