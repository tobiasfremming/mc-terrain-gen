using UnityEngine;
using UnityEngine.Experimental.Rendering;

// Asks SnowLand for the snow the wind has laid round the viewer, from the WindSystem's wind over the land and its ground, and goes over to a new answer slowly.
// Without a WindSystem all snow lies as it fell. Keeps the texture of _SnowMap: the weather's depths in its first 64 rows, this under them (SnowDepth.hlsl).
public sealed class SnowLandView
{
    const float Hours = 3f, Slow = 40f, Quick = 4f, Hour = 60f;       // the wind of so many hours counts; s to go over; an hour of the game in s of its clock
    const int Rows = 64 + 2 * SnowLand.N, Asked = 6, Soon = 64;       // of the wind's places, a frame; until all are known

    static readonly int kOut = Shader.PropertyToID("_LandOut"), kPair = Shader.PropertyToID("_LandPair"), kBlend = Shader.PropertyToID("_LandBlend");
    readonly ComputeShader _cs; readonly int _kernel;
    readonly SnowLand _work = new SnowLand();
    readonly Vector2[] _blown = new Vector2[SnowLand.WindN * SnowLand.WindN], _was = new Vector2[SnowLand.WindN * SnowLand.WindN];     // speed x velocity
    readonly bool[] _known = new bool[SnowLand.WindN * SnowLand.WindN];
    Vector2Int _windAt; int _next, _missing = 1; float _clock, _sweep, _pace, _asked; bool _windOn, _stale = true, _hurry, _quick;
    RenderTexture _map; Texture2D _pair, _depths;
    SnowLand.State _state; SnowLand.Ground _ground; WindModel _model;
    float _blend = 1f, _drawn = -1f;

    public Texture Texture => _map;
    public Vector4 Where => _state != null ? _state.Where : Vector4.zero;
    public SnowLand.State State => _state;       // where it is going to
    public int Version { get; private set; }      // a new State
    public int Step { get; private set; }         // the snow lies otherwise than before
    public bool Quickly => _quick;                // and much so
    public float LastMs => _work.LastMs;
    public float Share(float x, float z) => _state == null ? 1f : _state.before == null || _blend >= 1f ? _state.Share(x, z) : Mathf.Lerp(_state.before.Share(x, z), _state.Share(x, z), Eased);
    float Eased => _blend * _blend * (3f - 2f * _blend);

    public SnowLandView(ComputeShader cs) { _cs = cs; _kernel = cs.FindKernel("CSLand"); }
    public void Dispose()
    {
        _work.Dispose();
        if (_map != null) { _map.Release(); Object.Destroy(_map); } if (_pair != null) Object.Destroy(_pair); if (_depths != null) Object.Destroy(_depths);
        _map = null; _pair = _depths = null; _state = null;
    }

    // What the weather has by place (SnowSystem.ReadMap)
    // sand: x how much of the top of that is sand, right of it in the texture (SkySandShare)
    readonly Vector2[] _both = new Vector2[128 * 64];
    public void Depths(Vector2[] cm, Vector2[] sand)
    {
        for (int j = 0; j < 64; j++) { System.Array.Copy(cm, 64 * j, _both, 128 * j, 64); System.Array.Copy(sand, 64 * j, _both, 128 * j + 64, 64); }
        if (_depths == null) _depths = new Texture2D(128, 64, TextureFormat.RGFloat, false, true) { name = "Snow by place", hideFlags = HideFlags.HideAndDontSave };
        _depths.SetPixelData(_both, 0); _depths.Apply(false); if (Made()) Graphics.CopyTexture(_depths, 0, 0, 0, 0, 128, 64, _map, 0, 0, 0, 0);
    }
    // True: it was there already
    bool Made()
    {
        if (_map != null && _map.IsCreated()) return true;
        if (_map == null) _map = new RenderTexture(SnowLand.N, Rows, 0, GraphicsFormat.R32G32_SFloat) { name = "Snow by place, and as the wind has laid it", enableRandomWrite = true, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
        _map.Create(); _drawn = -1f; if (_depths != null) Graphics.CopyTexture(_depths, 0, 0, 0, 0, 128, 64, _map, 0, 0, 0, 0);
        return false;
    }

    // t: s of the world's clock; jumped: it was set forward, or the place is new
    public void Tick(Vector3 viewer, float dt, float t, bool jumped)
    {
        Made(); _clock += t;
        var wind = WindSystem.Active;
        // Elsewhere the wind blows over a made-up country that is not the one on the screen
        if (wind == null || !wind.Ready || wind.Model == null || MCChunkManager.Instance == null && wind.placer == null) { if (_state != null) { _state = null; _quick = true; Step++; Version++; } _model = null; _windOn = false; return; }
        if (wind.Model != _model)
        {
            _model = wind.Model; var m = _model; double ox = wind.OriginX, oz = wind.OriginZ;
            _ground = (x, z, filter) => m.Ground(ox + x, oz + z, filter); _stale = true;
        }
        if (jumped) { _stale = _hurry = true; _windOn = false; }
        Listen(wind, viewer); _waited += dt;

        if (_work.TryTake(out var s))
        {
            _quick = _posted || _state == null && _waited < 3f;       // later than that it would be seen to happen
            _state = s; _blend = 0f; _drawn = -1f; Version++;
            if (_pair == null) _pair = new Texture2D(SnowLand.N, 2 * SnowLand.N, TextureFormat.RGBA64, false, true) { name = "Snow the wind has laid, before and after", filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            _pair.SetPixelData(_work.Pixels, 0); _pair.Apply(false);
        }
        if (_state != null)
        {
            _blend = Mathf.Min(1f, _blend + dt / (_quick ? Quick : Slow));
            if (_drawn < 0f || _blend != _drawn && (_blend >= 1f || _blend - _drawn >= (_quick ? 0.03f : 0.01f)))
            {
                _cs.SetTexture(_kernel, kPair, _pair); _cs.SetTexture(_kernel, kOut, _map); _cs.SetFloat(kBlend, Eased); _cs.Dispatch(_kernel, SnowLand.N / 8, 2 * SnowLand.N / 8, 1);
                _drawn = _blend; Step++;
            }
        }

        var middle = new Vector2Int(4 * Mathf.RoundToInt(viewer.x / (4f * SnowLand.Far)), 4 * Mathf.RoundToInt(viewer.z / (4f * SnowLand.Far)));
        if (_missing > 0 || _blend < 1f || !_work.Idle || !(_stale || _state == null || _state.middle != middle || _next < Asked && _clock - _asked > Hour && Turned())) return;
        _asked = _clock; _posted = _hurry; _stale = _hurry = false; System.Array.Copy(_blown, _was, _blown.Length);
        var grid = new Vector2[_blown.Length]; for (int i = 0; i < grid.Length; i++) grid[i] = _blown[i] / Mathf.Max(1e-3f, Mathf.Sqrt(_blown[i].magnitude));
        _work.Post(_ground, new SnowLand.Wind { grid = grid, at = _windAt }, middle, _state);
    }
    float _waited; bool _posted;      // what is being worked out was asked for in a hurry

    // The wind over the land, 10 m up, a few places a frame
    void Listen(WindSystem wind, Vector3 viewer)
    {
        const int n = SnowLand.WindN; var at = new Vector2Int(Mathf.RoundToInt(viewer.x / SnowLand.WindCell) - n / 2, Mathf.RoundToInt(viewer.z / SnowLand.WindCell) - n / 2);
        if (!_windOn || Mathf.Abs(at.x - _windAt.x) > 4 || Mathf.Abs(at.y - _windAt.y) > 4)
        {
            var d = at - _windAt; System.Array.Copy(_blown, _oldBlown, _blown.Length); System.Array.Copy(_known, _oldKnown, _known.Length); _missing = 0;
            for (int j = 0; j < n; j++) for (int i = 0; i < n; i++)
            {
                int x = i + d.x, z = j + d.y, k = j * n + i; bool had = _windOn && x >= 0 && z >= 0 && x < n && z < n && _oldKnown[z * n + x];
                _known[k] = had; _blown[k] = had ? _oldBlown[z * n + x] : Vector2.zero; if (!had) _missing++;
            }
            _windAt = at; _windOn = true;
        }
        for (int c = _missing > 0 ? Soon : Asked; c > 0; c--)
        {
            int k = _next; _next = (_next + 1) % _blown.Length;
            if (_next == 0) { _pace = 1f - Mathf.Exp((_sweep - _clock) / (Hours * Hour)); _sweep = _clock; }      // one round counts as much as the last one took
            if (_missing > 0 && _known[k]) continue;
            if (!wind.Sample(new Vector3((_windAt.x + k % n) * SnowLand.WindCell, 0f, (_windAt.y + k / n) * SnowLand.WindCell), 10f, out var w)) continue;
            var v = new Vector2(w.velocity.x, w.velocity.z); v *= v.magnitude;
            if (_known[k]) _blown[k] = Vector2.LerpUnclamped(_blown[k], v, _pace); else { _blown[k] = v; _known[k] = true; _missing--; }
        }
    }
    readonly Vector2[] _oldBlown = new Vector2[SnowLand.WindN * SnowLand.WindN]; readonly bool[] _oldKnown = new bool[SnowLand.WindN * SnowLand.WindN];

    bool Turned()
    {
        float d = 0f, m = 1f; for (int i = 0; i < _blown.Length; i++) { d += (_blown[i] - _was[i]).magnitude; m += _blown[i].magnitude; }
        return d > 0.12f * m;
    }
}
