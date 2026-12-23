using UnityEngine;

// Which parts of a window of the soft snow (SnowField) are done. A window repeats over the world and moves with the viewer; what comes in lies there unknown until it
// has been laid and every remembered print pressed into it, in one go. Until then nothing may show it: Clear says how far from the viewer all is done.
public sealed class SnowTiles
{
    struct Tile { public bool ready, again; public float lay, from; public double fill; }      // lay: the depth it was last laid for (m); from: and when its prints were last pressed

    public readonly int N, Size, Side;      // texels a side, texels a tile, tiles a side
    public readonly float Texel;
    readonly Tile[] _t;
    Vector2Int _at;                         // world texel of the corner: whole tiles
    bool _has;
    int _turn;

    public int Open { get; private set; }       // not known yet
    public int Again { get; private set; }      // to be pressed again, but good to look at
    public Vector2Int At => _at;

    public SnowTiles(int n, int size, float texel) { N = n; Size = size; Side = n / size; Texel = texel; _t = new Tile[Side * Side]; Open = _t.Length; }

    static int Mod(int a, int n) { a %= n; return a < 0 ? a + n : a; }
    // World texel of a tile's corner.
    public Vector2Int Corner(int i) { int x = _at.x / Size, z = _at.y / Size; return new Vector2Int(x + Mod(i % Side - x, Side), z + Mod(i / Side - z, Side)) * Size; }

    public void Lost() { for (int i = 0; i < _t.Length; i++) _t[i] = default; Open = _t.Length; Again = 0; }
    public void MoveTo(Vector2Int at)
    {
        if (_has && at == _at) return;
        var was = _at; bool all = !_has || Mathf.Abs(at.x - was.x) >= N || Mathf.Abs(at.y - was.y) >= N; _at = at; _has = true;
        if (all) { Lost(); return; }
        for (int i = 0; i < _t.Length; i++)
        {
            var c = Corner(i);
            if (c.x >= was.x && c.x < was.x + N && c.y >= was.y && c.y < was.y + N) continue;
            if (_t[i].ready) { if (_t[i].again) Again--; Open++; }
            _t[i] = default;
        }
    }

    public bool Ready(int i) => _t[i].ready;
    public double Fill(int i) => _t[i].fill;
    public float Lay(int i) => _t[i].lay;
    public void Aged(int i, double fill) => _t[i].fill = fill;
    public void Laid(int i, float depth, bool pressAgain)
    {
        ref var t = ref _t[i]; t.lay = depth;
        if (t.ready && (pressAgain || Mathf.Abs(t.from - depth) > 0.01f)) { if (!t.again) Again++; t.again = true; }
    }
    public void Done(int i, float depth, double fill)
    {
        ref var t = ref _t[i]; if (!t.ready) Open--; else if (t.again) Again--;
        t = new Tile { ready = true, lay = depth, from = depth, fill = fill };
    }
    float Away(int i, Vector2 v)
    {
        var c = Corner(i); float s = Size * Texel, x = c.x * Texel, z = c.y * Texel;
        return new Vector2(Mathf.Max(0f, Mathf.Max(x - v.x, v.x - x - s)), Mathf.Max(0f, Mathf.Max(z - v.y, v.y - z - s))).magnitude;
    }
    // How far round the viewer everything is known (m), the window's own edge counted.
    public float Clear(Vector2 v)
    {
        float x = _at.x * Texel, z = _at.y * Texel, s = N * Texel, d = Mathf.Max(0f, Mathf.Min(Mathf.Min(v.x - x, x + s - v.x), Mathf.Min(v.y - z, z + s - v.y)));
        if (Open > 0) for (int i = 0; i < _t.Length; i++) if (!_t[i].ready) d = Mathf.Min(d, Away(i, v));
        return d;
    }
    public const float Later = 1000f;
    // The next to do: the nearest unknown one, then the nearest to press again (how: its distance, + Later). -1: none.
    public int Next(Vector2 v, out float how)
    {
        int best = -1; how = float.MaxValue;
        if (Open + Again > 0)
            for (int i = 0; i < _t.Length; i++)
            {
                if (_t[i].ready && !_t[i].again) continue;
                float a = Away(i, v) + (_t[i].ready ? Later : 0f);
                if (a < how) { how = a; best = i; }
            }
        return best;
    }
    // Round and round over those that are known.
    public int Turn() { _turn = (_turn + 1) % _t.Length; return _turn; }
    public int Count => _t.Length;
}
