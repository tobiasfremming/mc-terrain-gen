using System;
using UnityEngine;
using Object = UnityEngine.Object;

// Trails further off than the soft surface (SnowField): how much of the snow is trodden, half a metre a texel, 512 m wide round the viewer. Drawn on the CPU from the
// remembered prints (SnowPrints), so a trail one sees from the hill is the one that is there when one comes to it. Read by SnowTrail in Shaders/Sky/SnowDepth.hlsl:
// darker snow, grass that lies. Texels belong to places in the world. All prints fade alike, so one number for all of them does it, and now and then a pass over the texels.
public sealed class SnowTrail : IDisposable
{
    public const int N = 1024, Step = 64;
    public const float Texel = 0.5f, Reach = 0.5f * (N - 2 * Step) * Texel;      // m
    const float kEvery = 0.5f;          // s between uploads

    static readonly int kAt = Shader.PropertyToID("_SnowTrailAt"), kTex = Shader.PropertyToID("_SnowTrail");
    static SnowTrail s_active;
    readonly SnowPrints _prints;
    readonly byte[] _v = new byte[N * N];
    readonly bool[] _row = new bool[N];     // there is something in it
    readonly int[] _found = new int[SnowPrints.Most];
    Texture2D _tex;
    Vector2Int _at;             // world texel of the window's corner
    double _ref;                // SnowPrints.Fill the texels are meant for
    int _next;                  // the first print not drawn yet
    float _wait;
    bool _has, _dirty;

    public SnowTrail(SnowPrints prints) { _prints = prints; s_active = this; }
    public void Dispose()
    {
        if (s_active == this) s_active = null;
        Shader.SetGlobalVector(kAt, Vector4.zero);
        if (_tex != null) { if (Application.isPlaying) Object.Destroy(_tex); else Object.DestroyImmediate(_tex); } _tex = null; _has = false;
    }
    static Vector4 s_at;
    // For compute shaders, which want every texture they know bound.
    public static Vector4 At => s_active != null && s_active._tex != null ? s_at : Vector4.zero;
    public static Texture Texture => s_active != null && s_active._tex != null ? s_active._tex : Texture2D.blackTexture;

    static int Wrap(int t) => t & (N - 1);
    // 0..1 at a place, as shown
    public float Get(float x, float z) => _v[Wrap(Mathf.FloorToInt(z / Texel)) * N + Wrap(Mathf.FloorToInt(x / Texel))] / 255f * Left;
    float Left => Mathf.Exp((float)(_ref - _prints.Fill) / SnowField.FadeOver);

    public void Tick(Vector3 viewer, float dt)
    {
        if (!_has && _prints.Count == 0) return;
        var at = new Vector2Int(Corner(viewer.x, _at.x), Corner(viewer.z, _at.y)); Vector2Int by = at - _at;
        if (!_has || Mathf.Abs(by.x) >= N || Mathf.Abs(by.y) >= N)
        {
            Array.Clear(_v, 0, _v.Length); Array.Clear(_row, 0, N); _at = at; _ref = _prints.Fill; _has = _dirty = true;
            for (int i = _prints.Oldest; i <= _prints.Newest; i++) if (_prints.Get(i, out var p)) Splat(p, at.x, at.y, N, N);
            _next = _prints.Newest + 1;
        }
        else
        {
            float left = Left;
            if (left < 0.8f) { int k = Mathf.RoundToInt(256f * left); for (int j = 0; j < N; j++) if (_row[j]) for (int i = j * N; i < (j + 1) * N; i++) _v[i] = (byte)(_v[i] * k >> 8); _ref = _prints.Fill; _dirty = true; }
            if (by != Vector2Int.zero)
            {
                _at = at;
                if (by.x != 0) Enter(by.x > 0 ? at.x + N - by.x : at.x, at.y, Mathf.Abs(by.x), N);
                if (by.y != 0) Enter(at.x, by.y > 0 ? at.y + N - by.y : at.y, N, Mathf.Abs(by.y));
            }
            for (_next = Mathf.Max(_next, _prints.Oldest); _next <= _prints.Newest; _next++) if (_prints.Get(_next, out var p)) Splat(p, at.x, at.y, N, N);
        }
        _wait -= dt;
        if (_dirty && _wait <= 0f)
        {
            if (_tex == null) _tex = new Texture2D(N, N, TextureFormat.R8, false, true) { name = "Snow, trails far off", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
            _tex.SetPixelData(_v, 0); _tex.Apply(false); _dirty = false; _wait = kEvery;
            Shader.SetGlobalTexture(kTex, _tex);
        }
        s_at = _tex != null ? new Vector4(1f / Texel, N, Left, Reach) : Vector4.zero;
        Shader.SetGlobalVector(kAt, s_at);
    }

    int Corner(float x, int was)
    {
        int want = Mathf.RoundToInt((x / Texel - N / 2) / Step) * Step;
        return _has && Mathf.Abs(x / Texel - N / 2 - was) < 0.75f * Step ? was : want;      // not to and fro over a line
    }

    // A part of the window that is new: empty, and then the prints that lie there.
    void Enter(int x, int z, int w, int h)
    {
        for (int j = 0; j < h; j++) for (int i = 0; i < w; i++) _v[Wrap(z + j) * N + Wrap(x + i)] = 0;
        if (w == N) for (int j = 0; j < h; j++) _row[Wrap(z + j)] = false;
        int n = _prints.Gather(new Vector2(x, z) * Texel, new Vector2(x + w, z + h) * Texel, _found);
        for (int i = 0; i < n; i++) if (_found[i] < _next && _prints.Get(_found[i], out var p)) Splat(p, x, z, w, h);
        _dirty = true;
    }

    void Splat(in SnowPrint p, int x, int z, int w, int h)
    {
        float left = Mathf.Exp((float)(p.fill - _ref) / SnowField.FadeOver) * Mathf.Clamp01(p.depth / 0.06f) * Mathf.Clamp01((p.radius + 0.3f * p.along.magnitude) / 0.11f) * 0.75f;
        if (left < 0.01f) return;
        float len = p.along.magnitude, r = Mathf.Max(0.6f, p.radius + 0.35f); int n = 1 + (int)(2f * len / r);       // a long one: some round ones along it
        for (int k = 0; k < n; k++)
        {
            float t = n > 1 ? 2f * k / (n - 1f) - 1f : 0f, cx = p.under.x + t * p.along.x, cz = p.under.z + t * p.along.y;
            int x0 = Mathf.Max(x, Mathf.FloorToInt((cx - r) / Texel)), x1 = Mathf.Min(x + w - 1, Mathf.FloorToInt((cx + r) / Texel));
            int z0 = Mathf.Max(z, Mathf.FloorToInt((cz - r) / Texel)), z1 = Mathf.Min(z + h - 1, Mathf.FloorToInt((cz + r) / Texel));
            for (int j = z0; j <= z1; j++)
                for (int i = x0; i <= x1; i++)
                {
                    float dx = (i + 0.5f) * Texel - cx, dz = (j + 0.5f) * Texel - cz, a = 1f - (dx * dx + dz * dz) / (r * r);
                    if (a <= 0f) continue;
                    ref byte v = ref _v[Wrap(j) * N + Wrap(i)]; int now = v + (int)((255 - v) * a * left + 0.5f);
                    if (now != v) { v = (byte)Mathf.Min(now, 255); _dirty = _row[Wrap(j)] = true; }
                }
        }
    }
}
