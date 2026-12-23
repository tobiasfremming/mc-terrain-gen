using System;
using System.Diagnostics;
using UnityEngine;
using UnityEngine.Rendering;

// How high the land is round the camera, for the sand that runs over it (DustStreamsOn in SkyDust.hlsl): 128 x 128 cells that are fixed to the world and wrap, so walking on only asks for the
// rows that come in. It fills from the camera outwards, for so long a frame as Budget says. What is not known yet is marked so, never 0 and never another place's: there no sand runs. SKY.md.
public sealed class DustGround : IDisposable
{
    public const int N = 128, Half = N / 2; public const float Cell = 2.7f;     // to 170 m; the streamers end at 165
    public const float Budget = 0.04f;      // ms a frame for asking, whatever one answer costs; one at least
    const float kEvery = 0.1f, kLook = 0.25f, kNone = 1e9f;

    readonly float[] _data = new float[2 * N * N];      // m, and when it became known (s of _time), kNone: not
    readonly bool[] _asked = new bool[N * N];
    readonly Vector2Int[] _order = new Vector2Int[N * N];
    Func<float, float, float> _from; object _of; double _x, _z; int _version, _next; Vector2Int _corner; bool _any, _dirty, _moved; float _time, _wait, _look; Texture2D _tex;

    public int Left { get; private set; }                // cells still to be asked for
    public Texture Texture => _tex != null ? _tex : Texture2D.blackTexture;
    public Vector4 At { get; private set; }              // of what the texture holds: xy its first cell, z 1 / Cell, 0: there is none
    public Vector4 Now => new Vector4(At.x, At.y, At.z, _time);

    public DustGround()
    {
        // ring after ring round the middle
        int n = 0; _order[n++] = Vector2Int.zero;
        for (int r = 1; r <= Half; r++)
            for (int j = -r; j <= r; j++)
                for (int i = -r; i <= r; i += j == -r || j == r ? 1 : 2 * r)
                    if (i < Half && j < Half) _order[n++] = new Vector2Int(i, j);
    }

    // from: scene x / z -> m, null: nobody knows, so there is none. of, x, z, version: whose land it is and where the scene lies on it; another place and all is forgotten, another version and it is asked again
    public void Tick(Func<float, float, float> from, object of, double x, double z, int version, Vector2 camera, float dt, float budget = Budget)
    {
        if (from == null) { Clear(); return; }
        _time += dt; _wait -= dt;
        var corner = new Vector2Int(Mathf.FloorToInt(camera.x / Cell) - Half, Mathf.FloorToInt(camera.y / Cell) - Half);
        // now and then the cell under the camera once more: a scene may be set on other land without a word
        float other = 0f; if (_any && (_look -= dt) <= 0f && from == _from) { _look = kLook; other = Off(camera); }
        if (!_any || from != _from || of != _of || x != _x || z != _z || other > 1f || Mathf.Abs((float)corner.x - _corner.x) >= N || Mathf.Abs((float)corner.y - _corner.y) >= N)
        {
            _any = true; _from = from; _of = of; _x = x; _z = z; _version = version; _look = kLook; _corner = corner; _next = 0; Left = N * N; _moved = true;
            for (int i = 0; i < N * N; i++) Forget(i);
        }
        else
        {
            if (corner != _corner) Move(corner);
            // the land has changed a little: ask again, and show what was known until the answer comes
            if (version != _version || other > 0.02f) { _version = version; _next = 0; Left = N * N; Array.Clear(_asked, 0, N * N); }
        }
        if (Left > 0) Ask(budget);
        if (_moved || _dirty && (_wait <= 0f || Left == 0)) { _moved = _dirty = false; _wait = kEvery; Send(); }
    }
    float Off(Vector2 camera)
    {
        int x = Mathf.FloorToInt(camera.x / Cell), z = Mathf.FloorToInt(camera.y / Cell), i = Index(x, z); if (x < _corner.x || z < _corner.y || x >= _corner.x + N || z >= _corner.y + N || !_asked[i] || _data[2 * i + 1] >= kNone) return 0f;
        float y = _from((x + 0.5f) * Cell, (z + 0.5f) * Cell); return Mathf.Abs(y) < 1e5f ? Mathf.Abs(y - _data[2 * i]) : 2f;
    }
    void Forget(int i, bool asked = false) { _asked[i] = asked; _data[2 * i] = 0f; _data[2 * i + 1] = kNone; }
    void Move(Vector2Int to)
    {
        int dx = to.x - _corner.x, dz = to.y - _corner.y, far = Mathf.Max(Mathf.Abs(dx), Mathf.Abs(dz));
        for (int k = 0; k < Mathf.Abs(dx); k++) { int x = dx > 0 ? to.x + N - 1 - k : to.x + k; for (int j = 0; j < N; j++) Out(Index(x, j)); }
        for (int k = 0; k < Mathf.Abs(dz); k++) { int z = dz > 0 ? to.y + N - 1 - k : to.y + k; for (int i = 0; i < N; i++) Out(Index(i, z)); }
        _corner = to; _moved = true;
        int ring = Mathf.Min((int)(0.5f * (Mathf.Sqrt(_next) - 1f)), Half - 1) - far - 1; _next = ring > 0 ? (2 * ring - 1) * (2 * ring - 1) : 0;      // what is not known yet lies in that ring or further out
    }
    void Out(int i) { if (_asked[i]) Left++; Forget(i); }
    static int Index(int x, int z) => (z & (N - 1)) * N + (x & (N - 1));
    void Ask(float budget)
    {
        long end = Stopwatch.GetTimestamp() + (long)(budget * 1e-3 * Stopwatch.Frequency);
        for (int seen = 0; _next < N * N; _next++)
        {
            var o = _order[_next]; int x = _corner.x + Half + o.x, z = _corner.y + Half + o.y, i = Index(x, z);
            if (_asked[i]) { if ((++seen & 255) == 0 && Stopwatch.GetTimestamp() >= end) return; continue; }
            float y = _from((x + 0.5f) * Cell, (z + 0.5f) * Cell);
            _asked[i] = true; Left--; _dirty = true;
            if (Mathf.Abs(y) < 1e5f) { _data[2 * i] = y; if (_data[2 * i + 1] >= kNone) _data[2 * i + 1] = _time + kEvery; }
            else Forget(i, true);      // not a number is not known either
            if (Stopwatch.GetTimestamp() >= end) { _next++; return; }
        }
        if (Left > 0) _next = 0;
    }
    void Send()
    {
        At = new Vector4(_corner.x, _corner.y, 1f / Cell, 0f);
        if (Upload == null) return;
        Upload();
    }
    internal Action Upload;      // what puts it on the card; tests have none
    public void UseCard() => Upload = () =>
    {
        if (_tex == null) _tex = new Texture2D(N, N, TextureFormat.RGFloat, false, true) { name = "Sky dust, ground", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat, hideFlags = HideFlags.HideAndDontSave };
        _tex.SetPixelData(_data, 0); _tex.Apply(false);
    };

    // As DustGroundAt of SkyDust.hlsl: height, how well known 0..1
    public Vector2 Read(float x, float z)
    {
        float qx = x / Cell - 0.5f, qz = z / Cell - 0.5f; int i = Mathf.FloorToInt(qx), j = Mathf.FloorToInt(qz); qx -= i; qz -= j; float h = 0f, sum = 0f;
        if (At.z <= 0f || i < At.x || j < At.y || i > At.x + N - 2 || j > At.y + N - 2) return Vector2.zero;
        for (int k = 0; k < 4; k++)
        {
            int a = k & 1, b = k >> 1, c = Index(i + a, j + b); float w = (a == 1 ? qx : 1f - qx) * (b == 1 ? qz : 1f - qz) * Mathf.Clamp01((_time - _data[2 * c + 1]) / 1.5f);
            h += w * _data[2 * c]; sum += w;
        }
        return new Vector2(sum > 0f ? h / sum : 0f, sum);
    }

    public void Clear() { _any = false; At = Vector4.zero; Left = 0; _from = null; _of = null; }
    public void Dispose() { Clear(); if (_tex != null) CoreUtils.Destroy(_tex); _tex = null; }
}
