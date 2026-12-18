using System;
using UnityEngine;

// Wet ground from the water field (Shaders/Water/Field/WaterFieldWet.compute). Water under 1 cm is not drawn as water: it
// darkens the terrain. A window-sized RGBA8 texture (one texel per column, one channel per layer) holds
// saturate(depth / 1 cm) with a drying memory (Decay seconds to dry), and an RGBAHalf texture the layers' floors (relative
// to the window's origin y). Both are bound as globals with _WaterFieldWetRect = (origin x, origin z, size, origin y);
// WaterWetness() in WaterCaustics.hlsl takes max(its own, the field's) while the rect's z > 0. Two wet textures ping-pong
// (the kernel reads the previous one).
public sealed class WaterFieldWetness : IDisposable
{
    public const float WetDepth = 0.01f;
    public const float DrySeconds = 60f;

    static readonly int WetId = Shader.PropertyToID("_WaterFieldWet");
    static readonly int FloorId = Shader.PropertyToID("_WaterFieldFloor");
    static readonly int RectId = Shader.PropertyToID("_WaterFieldWetRect");

    readonly ComputeShader _cs;
    readonly int _k;
    RenderTexture _a, _b, _floor;
    bool _flip;
    int _n;

    public RenderTexture Wet => _flip ? _b : _a;
    public RenderTexture Floor => _floor;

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
            _floor = Make(n, RenderTextureFormat.ARGBHalf);
            _floor.filterMode = FilterMode.Point;
            _n = n; _flip = false;
            Clear(_a); Clear(_b);
        }
        var prev = Wet;
        var next = _flip ? _a : _b;
        _cs.SetBuffer(_k, "_Floor", sim.FloorBuffer);
        _cs.SetBuffer(_k, "_Ceil", sim.CeilBuffer);
        _cs.SetBuffer(_k, "_Flags", sim.FlagsBuffer);
        _cs.SetBuffer(_k, "_Depth", sim.DepthBuffer);
        _cs.SetTexture(_k, "_Prev", prev);
        _cs.SetTexture(_k, "_Wet", next);
        _cs.SetTexture(_k, "_FloorTex", _floor);
        _cs.SetInt("_N", n); _cs.SetInt("_L", WaterColumns.Layers);
        _cs.SetFloat("_WetDepth", WetDepth);
        _cs.SetFloat("_Decay", Mathf.Max(0f, dt) / DrySeconds);
        _cs.SetFloat("_OriginY", g.Origin.y);
        _cs.Dispatch(_k, (n + 7) / 8, (n + 7) / 8, 1);
        _flip = !_flip;
        Shader.SetGlobalTexture(WetId, next);
        Shader.SetGlobalTexture(FloorId, _floor);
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
        foreach (var rt in new[] { _a, _b, _floor }) if (rt != null) { rt.Release(); UnityEngine.Object.DestroyImmediate(rt); }
        _a = _b = _floor = null;
    }

    public void Dispose()
    {
        ReleaseTextures();
        Shader.SetGlobalVector(RectId, Vector4.zero);   // the terrain shader's branch off
    }
}
