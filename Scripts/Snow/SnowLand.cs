using System;
using System.Threading;
using UnityEngine;

// Where on the land the wind leaves the snow: a share of what has fallen for every place, thin on windward slopes and crests, deep in the lee, in hollows and at the
// foot of steep faces. How sheltered a place is follows from the steepest way up against the wind (Winstral's index), over 16 m cells and, further off, 64 m ones.
// Worked out on a thread of its own from the wind of hours, not gusts; shown slowly (SnowSystem, CSLand of SnowField.compute). SNOW.md.
public sealed class SnowLand : IDisposable
{
    public const int N = 256, WindN = 33;
    public const float Cell = 16f, Far = 4f * Cell, WindCell = 128f;

    public delegate float Ground(float x, float z, float filter);       // m, scene metres; from another thread

    // The wind that has blown, on a coarse grid that is fixed to the world. xz: its direction x how much snow it moves (m/s)
    public struct Wind
    {
        public Vector2[] grid; public Vector2Int at;        // cell of the first
        public Vector2 At(float x, float z)
        {
            float fx = Mathf.Clamp(x / WindCell - at.x, 0f, WindN - 1.001f), fz = Mathf.Clamp(z / WindCell - at.y, 0f, WindN - 1.001f); int i = (int)fx, j = (int)fz, k = j * WindN + i; fx -= i; fz -= j;
            return Vector2.LerpUnclamped(Vector2.LerpUnclamped(grid[k], grid[k + 1], fx), Vector2.LerpUnclamped(grid[k + WindN], grid[k + WindN + 1], fx), fz);
        }
    }

    // One state: first the near level, then the far one round the same middle. share: of the snow; open: 0..1 how freely it blows there
    public sealed class State
    {
        public Vector2Int middle;       // in far cells
        public readonly float[] share = new float[2 * N * N], open = new float[2 * N * N];
        public State before;          // the one shown until now, round this middle
        public Vector2[] crests = new Vector2[0];       // places on the crests the most snow blows off, the strongest first
        public float[] crestHeight = new float[0], crestBlow = new float[0];

        public float Share(float x, float z)
        {
            float qx = x / Cell - 4f * middle.x + 127.5f, qz = z / Cell - 4f * middle.y + 127.5f, mx = qx - 127.5f, mz = qz - 127.5f, a = Mathf.Max(Mathf.Abs(mx), Mathf.Abs(mz));
            float far = Smooth(100f, 124f, a), gone = Smooth(400f, 500f, a), s = far < 1f ? At(share, 0, qx, qz) : 1f;
            if (far > 0f && gone < 1f) s = Mathf.Lerp(s, At(share, N * N, mx * 0.25f + 127.5f, mz * 0.25f + 127.5f), far);
            return Mathf.Lerp(s, 1f, gone);
        }
        static float At(float[] v, int first, float x, float z)
        {
            x = Mathf.Clamp(x, 0f, 254.999f); z = Mathf.Clamp(z, 0f, 254.999f); int i = (int)x, j = (int)z, k = first + j * N + i; x -= i; z -= j;
            return Mathf.Lerp(Mathf.Lerp(v[k], v[k + 1], x), Mathf.Lerp(v[k + N], v[k + N + 1], x), z);
        }
        public float Open(float x, float z) => At(open, 0, x / Cell - 4f * middle.x + 127.5f, z / Cell - 4f * middle.y + 127.5f);
        // As _SnowLandAt of SnowDepth.hlsl
        public Vector4 Where => new Vector4(127.5f - 4f * middle.x, 127.5f - 4f * middle.y, 1f / Cell, 1f);
    }
    public static float Smooth(float a, float b, float x) { x = Mathf.Clamp01((x - a) / (b - a)); return x * x * (3f - 2f * x); }

    // h: heights of n x n cells (m); wind at each place. Pure.
    public static void Lay(float[] h, float cell, Func<int, int, Vector2> wind, float[] share, float[] open, int first)
    {
        const int m = SnowLayFast.Margin, w = N + 2 * m; var blows = _blows ??= new Vector2[w * w];
        for (int j = 0; j < w; j++) for (int i = 0; i < w; i++) blows[j * w + i] = wind(i - m, j - m);
        SnowLayFast.Lay(h, cell, cell > 2f * Cell, blows, share, open, first, N);   // the rules are there
    }
    [ThreadStatic] static Vector2[] _blows;

    // ---- the thread ---------------------------------------------------------------------------------------------------

    readonly object _gate = new object();
    Thread _thread;
    bool _has, _busy, _quit; Ground _ground; Wind _wind; Vector2Int _middle; State _before, _done; Exception _error;
    readonly float[][] _h = { new float[N * N], new float[N * N] }, _old = { new float[N * N], new float[N * N] };
    Vector2Int _hMiddle; Ground _hOf;
    public float LastMs { get; private set; }
    public readonly ushort[] Pixels = new ushort[8 * N * N];    // of the state TryTake gave last, until the next Post: before's share, its own, how open before, now; 65535 is 4

    public bool Idle { get { lock (_gate) return !_has && !_busy && _done == null && _error == null; } }
    public void Post(Ground ground, in Wind wind, Vector2Int middle, State before)
    {
        lock (_gate) { _ground = ground; _wind = wind; _middle = middle; _before = before; _has = true; Monitor.Pulse(_gate); }
        if (_thread == null) { _thread = new Thread(Loop) { IsBackground = true, Name = "Snow on the land", Priority = System.Threading.ThreadPriority.Lowest }; _thread.Start(); }
    }
    public bool TryTake(out State s)
    {
        lock (_gate)
        {
            if (_error != null) { var e = _error; _error = null; s = null; throw new InvalidOperationException("Snow on the land: " + e.Message, e); }
            s = _done; _done = null; return s != null;
        }
    }
    public void Dispose() { lock (_gate) { _quit = true; Monitor.Pulse(_gate); } }

    void Loop()
    {
        while (true)
        {
            Ground g; Wind w; Vector2Int m; State b;
            lock (_gate) { _busy = false; while (!_has && !_quit) Monitor.Wait(_gate); if (_quit) return; g = _ground; w = _wind; m = _middle; b = _before; _before = null; _has = false; _busy = true; }
            try { var watch = System.Diagnostics.Stopwatch.StartNew(); var s = Make(g, w, m); if (!_quit) Pair(s, b, Pixels); LastMs = (float)watch.Elapsed.TotalMilliseconds; lock (_gate) if (!_quit) _done = s; }
            catch (Exception e) { lock (_gate) _error = e; }
        }
    }

    public State Make(Ground ground, Wind wind, Vector2Int middle)
    {
        var s = new State { middle = middle };
        for (int l = 0; l < 2 && !_quit; l++)
        {
            // heights once for every place: when the middle moves only what is new is asked for
            float cell = l == 0 ? Cell : Far; int first = l * N * N, step = l == 0 ? 4 : 1; var move = (middle - _hMiddle) * step; bool keep = _hOf == ground;
            (_h[l], _old[l]) = (_old[l], _h[l]);
            for (int j = 0; j < N && !_quit; j++)
                for (int i = 0; i < N; i++)
                {
                    int x = i + move.x, z = j + move.y;
                    _h[l][j * N + i] = keep && x >= 0 && z >= 0 && x < N && z < N ? _old[l][z * N + x] : ground(X(i, middle.x, cell, step), X(j, middle.y, cell, step), cell);
                }
            Lay(_h[l], cell, (i, j) => wind.At(X(i, middle.x, cell, step), X(j, middle.y, cell, step)), s.share, s.open, first);
        }
        if (_quit) { _hOf = null; return s; }
        _hMiddle = middle; _hOf = ground;
        Crests(s, wind, _h[0]);
        return s;
    }
    static ushort Pixel(float v) => (ushort)(v * 16383.75f + 0.5f);
    // The state before, as it was at the places of this one, and both for the graphics card
    public static void Pair(State s, State before, ushort[] p)
    {
        const int n = N * N; var b = before == null ? new State { middle = s.middle } : before;
        if (before == null) { for (int k = 0; k < 2 * n; k++) b.share[k] = 1f; }
        else if (before.middle != s.middle)
        {
            b = new State { middle = s.middle };
            for (int k = 0; k < 2 * n; k++)
            {
                int i = k % N, j = k % n / N, step = k < n ? 4 : 1; float cell = k < n ? Cell : Far, x = X(i, s.middle.x, cell, step), z = X(j, s.middle.y, cell, step);
                float at = Mathf.Max(Mathf.Abs(x / Cell - 4f * before.middle.x), Mathf.Abs(z / Cell - 4f * before.middle.y));
                b.share[k] = Mathf.Lerp(before.Share(x, z), s.share[k], Smooth(400f, 500f, at)); b.open[k] = s.open[k];      // where nothing was known, as it is now
            }
        }
        b.before = null; s.before = b;
        for (int k = 0; k < 2 * n; k++) { p[4 * k] = Pixel(b.share[k]); p[4 * k + 1] = Pixel(s.share[k]); p[4 * k + 2] = Pixel(b.open[k]); p[4 * k + 3] = Pixel(s.open[k]); }
    }
    static float X(int i, int middle, float cell, int step) => (i - 127.5f + middle * step) * cell;

    public const int Block = 5, MaxCrests = 48;
    // The best of every block of 5 x 5 near cells
    static void Crests(State s, Wind wind, float[] h)
    {
        var at = new System.Collections.Generic.List<(float blow, int k)>();
        for (int b = 1; b < N / Block - 1; b++) for (int a = 1; a < N / Block - 1; a++)
        {
            float best = 0f; int bk = -1;
            for (int j = Block * b; j < Block * b + Block; j++) for (int i = Block * a; i < Block * a + Block; i++)
            {
                int k = j * N + i; var v = wind.At(X(i, s.middle.x, Cell, 4), X(j, s.middle.y, Cell, 4)); float sp = v.magnitude; if (sp < 1f) continue; v /= sp;
                int di = Mathf.RoundToInt(3f * v.x), dj = Mathf.RoundToInt(3f * v.y);
                int far = 2 * (dj * N + di), ri = 2 * Mathf.Abs(di), rj = 2 * Mathf.Abs(dj); if (i < ri || j < rj || i + ri >= N || j + rj >= N) continue;
                float before = (h[k] - h[k - dj * N - di]) / (3f * Cell), after = (h[k] - h[k + dj * N + di]) / (3f * Cell), wide = (2f * h[k] - h[k - far] - h[k + far]) / (12f * Cell);     // it rises to here and falls behind
                float blow = before > 0.02f && after > 0.08f ? s.open[k] * Mathf.Clamp(wide - 0.05f, 0f, 1f) : 0f; if (blow > best) { best = blow; bk = k; }
            }
            if (bk >= 0 && best > 0.06f) at.Add((best, bk));
        }
        at.Sort((p, q) => q.blow != p.blow ? q.blow.CompareTo(p.blow) : p.k.CompareTo(q.k));
        int n = Mathf.Min(at.Count, MaxCrests); s.crests = new Vector2[n]; s.crestHeight = new float[n]; s.crestBlow = new float[n];
        for (int c = 0; c < n; c++) { int k = at[c].k; s.crests[c] = new Vector2(X(k % N, s.middle.x, Cell, 4), X(k / N, s.middle.y, Cell, 4)); s.crestHeight[c] = h[k]; s.crestBlow[c] = at[c].blow; }
    }
}
