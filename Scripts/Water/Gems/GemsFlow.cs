using System;
using UnityEngine;

// Water that runs where the ground has been changed: one layer of shallow water on a square grid (Bates et al. 2010, "local inertial": each side between two
// cells has its own flow, pushed by the difference in water level and held back by the bed's roughness). Plain maths, no Unity objects.
// The sea is a SOURCE: its level never changes, whatever runs out of it or into it. Streams are water like any other, fed by springs: they can be led away.
// A pond HOLDS its level: what runs out of it comes back in, so it can feed a channel but never runs empty. It can still rise.
// The three loops over the cells are in GemsFlowFast.cs, compiled by Burst.
// Water that runs evenly needs no working out: a block sleeps, still running, until the water at its edge or its ground changes. A sleeping block keeps account of what
// runs into it and out of it (Account); when that no longer evens out it wakes and gets what it is owed. So water is never lost in one, and a large pool fills however slowly.
public sealed class GemsFlow
{
    public const int Block = 16;
    public const float Film = 0.002f;     // m: less water than this is damp ground
    public const float Sand = 0.025f;   // Manning's n for sand. The rest of the constants: GemsFlowFast. kCalm there: m/s of change that keeps a block awake, and wakes the one next door. One and the same: what goes through the side of a sleeping block is frozen, and would run on for ever beside one that changes slowly

    public readonly int n, blocks; public readonly float cell;
    public readonly float[] ground, source, depth;     // m; source: the level that never changes, NaN = none
    readonly float[] _qx, _qz, _keep;                  // m2/s through the side towards the next cell in x and in z; the share of its outflow a cell can pay for
    readonly bool[] _awake, _wanted; readonly float[] _dry, _calm;   // per block: seconds without water, seconds since anything changed
    public bool Moving { get; private set; }
public struct Spring { public int cell; public float gives; }   // m3/s
    Spring[] _springs = Array.Empty<Spring>(); readonly float[] _fed, _fedTo;   // m/s that springs raise a cell; the sum of that over a block
    public Spring[] springs
    {
        get => _springs;
        set { _springs = value; Array.Clear(_fed, 0, _fed.Length); Array.Clear(_fedTo, 0, _fedTo.Length); foreach (var f in value) { float by = f.gives / (cell * cell); _fed[f.cell] += by; _fedTo[BlockOf(f.cell)] += by; } _known = false; }
    }
    public readonly float[] hold;    // the level (m) a pond never sinks below, NaN = none
    int BlockOf(int q) => q / n / Block * blocks + q % n / Block;
    public readonly float[] rough;   // Manning's n of the bed
    public int[] shut = Array.Empty<int>();   // sides nothing goes through, though the ground on both would let it: there is rock between (GemsStorey). 2 x the cell, + 1 for its side in z
    public bool Awake(int block) => _awake[block];
    public Vector2 Side(int q) => new Vector2(_qx[q], _qz[q]);
    // What goes through a side (m2/s), and the current in a cell (m/s).
    public float RunX(int q) => Real(_qx[q], q, q + 1);
    public float RunZ(int q) => Real(_qz[q], q, q + n);
    public Vector2 Current(int q) => 0.5f * new Vector2(_qx[q] + _qx[q - 1], _qz[q] + _qz[q - n]) / Mathf.Max(depth[q], 0.05f);
    public void Stir(int block) => Wake(block % blocks, block / blocks);   // its ground has changed a little: go on

    public GemsFlow(int n, float cell, float[] ground, float[] source)
    {
        this.n = n; this.cell = cell; this.ground = ground; this.source = source; blocks = (n + Block - 1) / Block;
        depth = new float[n * n]; _qx = new float[n * n]; _qz = new float[n * n]; _keep = new float[n * n];
        _awake = new bool[blocks * blocks]; _wanted = new bool[blocks * blocks]; _dry = new float[blocks * blocks]; _calm = new float[blocks * blocks]; rough = new float[n * n]; Array.Fill(rough, Sand);
        _fed = new float[n * n]; hold = new float[n * n]; Array.Fill(hold, float.NaN); int m = blocks * blocks; _fedTo = new float[m]; _held = new float[m]; _even = new float[m]; _rate = new float[m]; _owed = new float[m]; _wet = new int[m]; _sea = new bool[m]; _stale = new bool[m];
        for (int q = 0; q < depth.Length; q++) if (IsSource(q)) depth[q] = source[q] - ground[q];
    }

    public bool IsSource(int q) => source[q] > ground[q];   // false for NaN
    public float Level(int q) => ground[q] + depth[q];
    // How white the water runs, 0..0.8: where it is fast, and where it comes down steeply, though it is thin and slow there: what it loses in height goes into bubbles.
    public float White(int q)
    {
        if (depth[q] <= Film) return 0f; float fast = Current(q).magnitude, here = Level(q); float L(int o) => depth[o] > Film ? Level(o) : here;
        float x = L(q + 1) - L(q - 1), z = L(q + n) - L(q - n), falls = fast * Mathf.Sqrt(x * x + z * z) / (2f * cell);
        return 0.8f * Mathf.Max(Mathf.Clamp01((fast - 0.9f) / 1.6f), Mathf.Clamp01((falls - 0.06f) / 0.3f));
    }

    // The ground in cells x0..x1, z0..z1 has changed: water stays on top of it, and starts to move.
    public void Changed(int x0, int z0, int x1, int z1)
    {
        x0 = Mathf.Max(x0, 0); z0 = Mathf.Max(z0, 0); x1 = Mathf.Min(x1, n - 1); z1 = Mathf.Min(z1, n - 1);
        for (int z = z0; z <= z1; z++) for (int x = x0; x <= x1; x++) { int q = z * n + x; if (IsSource(q)) depth[q] = source[q] - ground[q]; }
        for (int b = Mathf.Max(z0 - 1, 0) / Block; b <= Mathf.Min(z1 + 1, n - 1) / Block; b++)
            for (int a = Mathf.Max(x0 - 1, 0) / Block; a <= Mathf.Min(x1 + 1, n - 1) / Block; a++) Wake(a, b);
    }
    void Wake(int a, int b)
    {
        if (a < 0 || b < 0 || a >= blocks || b >= blocks) return;
        int k = b * blocks + a; if (!_awake[k]) Repay(k); _awake[k] = true; _dry[k] = _calm[k] = 0f; Moving = true;
    }

    // Water that is there from the beginning, already running. It sleeps until something near it changes.
    public void Begin(int q, float deep, Vector2 run) { if (IsSource(q)) return; depth[q] = deep; _qx[q] = run.x * deep; _qz[q] = run.y * deep; _keep[q] = 1f; }

    // The square has moved over the land: this one, whose ground and sources are already those of the new square, goes on where `was` is now. What was not in both starts dry, for Begin. Then Settle.
    public void Follow(GemsFlow was, GemsMove m)
    {
        Array.Clear(depth, 0, depth.Length); Array.Clear(_qx, 0, _qx.Length); Array.Clear(_qz, 0, _qz.Length); Array.Clear(_keep, 0, _keep.Length); Array.Fill(rough, Sand); Array.Fill(hold, float.NaN); shut = Array.Empty<int>();
        m.Take(was.ground, ground); m.Take(was.source, source); m.Take(was.depth, depth); m.Take(was._qx, _qx); m.Take(was._qz, _qz); m.Take(was._keep, _keep); m.Take(was.rough, rough); m.Take(was.hold, hold);
        for (int q = 0; q < depth.Length; q++) if (IsSource(q) && !m.Kept(q % n, q / n)) depth[q] = source[q] - ground[q];
        var on = new System.Collections.Generic.List<Spring>(); foreach (var f in was._springs) { int i = f.cell % n - m.dx, j = f.cell / n - m.dz; if (m.Kept(i, j)) on.Add(new Spring { cell = j * n + i, gives = f.gives }); } springs = on.ToArray();
        for (int k = 0; k < _awake.Length; k++)
        {
            bool kept = m.KeptBlock(k); int o = kept ? m.WasBlock(k) : 0; _awake[k] = kept && was._awake[o]; _wanted[k] = false; _dry[k] = kept ? was._dry[o] : 0f; _calm[k] = kept ? was._calm[o] : 0f;
            _held[k] = kept ? was._held[o] : 0f; _even[k] = kept ? was._even[o] : 0f; _rate[k] = kept ? was._rate[o] : 0f; _owed[k] = kept ? was._owed[o] : 0f; _wet[k] = kept ? was._wet[o] : 0; _sea[k] = kept && was._sea[o]; _stale[k] = kept && was._stale[o];
        }
        _known = was._known; Moving = was.Moving;
    }
    // The new water has been laid out: as it runs is even. So is what runs between it and the water that was there.
    public void Settle(GemsMove m)
    {
        if (!_known) return;
        for (int k = 0; k < _awake.Length; k++)
        {
            if (_awake[k]) continue; if (!m.KeptBlock(k)) { Count(k); _even[k] = Net(k); _rate[k] = 0f; continue; }
            int a = k % blocks, b = k / blocks; if (a > 0 && !m.KeptBlock(k - 1) || a < blocks - 1 && !m.KeptBlock(k + 1) || b > 0 && !m.KeptBlock(k - blocks) || b < blocks - 1 && !m.KeptBlock(k + blocks)) _even[k] = Net(k) - _rate[k];
        }
    }

    // One step; dt up to 1/60 s holds for water 3 m deep in cells of 0.3 m.
    public void Step(float dt)
    {
        if (!Moving) return;
        if (!_known) Know();
        var on = new GemsFlowFast.Grid { n = n, blocks = blocks, cell = cell, dt = dt };
        GemsFlowFast.Run(on, ground, source, depth, rough, _qx, _qz, _keep, _awake, shut);
        Array.Clear(_wanted, 0, _wanted.Length); bool drifts = Account(dt);
        GemsFlowFast.Pour(on, ground, source, depth, hold, _fed, _qx, _qz, _keep, _awake, _wanted, _dry, _calm, _held);
        Moving = drifts;
        for (int k = 0; k < _awake.Length; k++)
        {
            if (_wanted[k] && !_awake[k]) { Repay(k); _awake[k] = true; _calm[k] = _dry[k] = 0f; }
            else if (_awake[k] && !(_calm[k] < 3f && (_wanted[k] || _dry[k] < 1f))) { _awake[k] = false; _even[k] = 0f; Quiet(k); Count(k); Moving = true; }
            Moving |= _awake[k];
        }
    }

    // ---- the account of the sleeping blocks, in metres of water over one cell
    readonly float[] _held, _even, _rate, _owed; readonly int[] _wet; readonly bool[] _sea, _stale; bool _known;   // held: what topping up a pond gives, now; even: what counts as evened out
    const float kOwed = 0.002f, kStill = 1e-5f, kSlow = 0.02f;   // m of water over the wet part of a block that wakes it; m/s that is as good as nothing; m/s of current that is as good as none
    // Water laid out at the start and never worked out: as it runs then is taken to be even.
    void Know() { _known = true; for (int k = 0; k < _awake.Length; k++) { if (_awake[k]) continue; Count(k); _even[k] = Net(k); } }
    void Count(int k)
    {
        Span(k, out int x0, out int z0, out int x1, out int z1); int wet = 0; bool sea = false; _owed[k] = 0f; _stale[k] = true;
        for (int z = z0; z < z1; z++) for (int x = x0; x < x1; x++) { int q = z * n + x; if (depth[q] > Film) wet++; sea |= IsSource(q); }
        _wet[k] = Mathf.Max(wet, 8); _sea[k] = sea;   // what runs into the sea is gone
    }
    // Water that hardly moves falls asleep at rest: the last of a wave that was caught halfway would otherwise count as a current that never ends.
    void Quiet(int k)
    {
        Span(k, out int x0, out int z0, out int x1, out int z1);
        for (int z = z0; z < z1; z++) for (int x = x0; x < x1; x++) { int q = z * n + x; float most = kSlow * Mathf.Max(depth[q], 0.1f); if (Mathf.Abs(_qx[q]) > most || Mathf.Abs(_qz[q]) > most) return; }
        for (int z = z0; z < z1; z++) for (int x = x0; x < x1; x++) { int q = z * n + x; _qx[q] = _qz[q] = 0f; }
        if (x0 > 0 && !_awake[k - 1]) { for (int z = z0; z < z1; z++) { int q = z * n + x0 - 1; if (Mathf.Abs(_qx[q]) <= kSlow * Mathf.Max(depth[q + 1], 0.1f)) _qx[q] = 0f; } _stale[k - 1] = true; }
        if (z0 > 0 && !_awake[k - blocks]) { for (int x = x0; x < x1; x++) { int q = (z0 - 1) * n + x; if (Mathf.Abs(_qz[q]) <= kSlow * Mathf.Max(depth[q + n], 0.1f)) _qz[q] = 0f; } _stale[k - blocks] = true; }
        _held[k] = 0f; if (k % blocks < blocks - 1) _stale[k + 1] = true; if (k + blocks < _stale.Length) _stale[k + blocks] = true;   // the next ones share those sides
    }
    // What comes into a block through its four sides and from springs, less what goes out.
    float Net(int k)
    {
        Span(k, out int x0, out int z0, out int x1, out int z1); if (x1 <= x0 || z1 <= z0) return 0f; float into = 0f;
        for (int z = z0; z < z1; z++) { int a = z * n + x0, b = z * n + x1 - 1; if (x0 > 0) into += RunX(a - 1); into -= RunX(b); }
        for (int x = x0; x < x1; x++) { int a = z0 * n + x, b = (z1 - 1) * n + x; if (z0 > 0) into += RunZ(a - n); into -= RunZ(b); }
        return into / cell + _fedTo[k] + _held[k];
    }
    bool Account(float dt)
    {
        bool drifts = false;
        for (int k = 0; k < _awake.Length; k++)
        {
            if (_awake[k] || _sea[k]) continue; int a = k % blocks, b = k / blocks;
            if (_stale[k] || a > 0 && _awake[k - 1] || a < blocks - 1 && _awake[k + 1] || b > 0 && _awake[k - blocks] || b < blocks - 1 && _awake[k + blocks]) { _rate[k] = Net(k) - _even[k]; _stale[k] = false; }
            _owed[k] += _rate[k] * dt; if (Mathf.Abs(_owed[k]) > kOwed * _wet[k]) _wanted[k] = true;
            drifts |= Mathf.Abs(_rate[k]) > kStill * _wet[k];
        }
        return drifts;
    }
    // A block that wakes gets what it is owed: over its water, or, if it is dry, where the water came in.
    void Repay(int k)
    {
        float owed = _owed[k]; _owed[k] = 0f; if (owed == 0f || !_known || _sea[k]) return;
        Span(k, out int x0, out int z0, out int x1, out int z1); int wet = 0; for (int z = z0; z < z1; z++) for (int x = x0; x < x1; x++) if (depth[z * n + x] > Film) wet++;
        if (wet > 0) { float by = owed / wet; for (int z = z0; z < z1; z++) for (int x = x0; x < x1; x++) { int q = z * n + x; if (depth[q] > Film) depth[q] = Mathf.Max(depth[q] + by, 0f); } return; }
        if (owed < 0f) return; float sum = 0f;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int z = z0; z < z1; z++) { In(z * n + x0, x0 > 0 ? RunX(z * n + x0 - 1) : 0f); In(z * n + x1 - 1, -RunX(z * n + x1 - 1)); }
            for (int x = x0; x < x1; x++) { In(z0 * n + x, z0 > 0 ? RunZ(z0 * n + x - n) : 0f); In((z1 - 1) * n + x, -RunZ((z1 - 1) * n + x)); }
            if (sum <= 0f) return;
            void In(int q, float run) { if (run <= 0f) return; if (pass == 0) sum += run; else depth[q] += owed * run / sum; }
        }
    }

    void Span(int k, out int x0, out int z0, out int x1, out int z1)
    {
        x0 = k % blocks * Block; z0 = k / blocks * Block; x1 = Mathf.Min(x0 + Block, n - 1); z1 = Mathf.Min(z0 + Block, n - 1);
    }

    // What really goes through a side: as much as the cell it comes from can pay for.
    float Real(float q, int from, int to) => q > 0f ? q * Share(from) : q * Share(to);
    float Share(int q) => IsSource(q) ? 1f : _keep[q];
}
