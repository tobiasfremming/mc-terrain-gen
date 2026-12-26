using System;
using System.Collections.Generic;
using UnityEngine;

// Water over other water: a canal over the roof of a cave, a stream with a tunnel under it. The big map of GemsWater has one bed for each place; there it keeps the lower one, and the upper one is here,
// in a small map of its own with a GemsFlow of its own. All round it the two are joined: what runs off this one's edge is given to the big map, and the other way round. In the big map no water goes through the
// rock between the two storeys. Plain maths, no Unity objects.
public sealed class GemsStorey
{
    public const int N = 256; const int kPad = 8, kRound = 3, kSkirt = 14; const float kEnd = 3f, kWall = 1e3f, kStill = 1e-4f;   // cells: kept free at the map's edge; taken in round what lies over a cave; seen past the edge when looking for falls. m2/s that is as good as nothing
    public int x0 { get; private set; } public int z0 { get; private set; } public readonly GemsFlow flow; GemsFlow _low; readonly float[] _raw, _roof;
    public readonly bool[] own; readonly bool[] _past, _seam; public int own0x, own0z, own1x = -1, own1z = -1; public bool Any => own1x >= own0x;   // the cells it has, and the square they lie in
    struct Side { public int mine, rim, at; public bool z; public float sign; } readonly List<Side> _sides = new List<Side>(); readonly List<int> _rim = new List<int>(), _skirt = new List<int>(); readonly HashSet<int> _blocks = new HashSet<int>(), _lowBlocks = new HashSet<int>();
    float _calm; public bool Moving { get; private set; }
    public int Version { get; private set; }   // goes up when it has other cells

    public GemsStorey(GemsFlow low, int x, int z)   // round that cell of the big map
    {
        _low = low; x0 = Mathf.Clamp(x - N / 2, 0, low.n - N); z0 = Mathf.Clamp(z - N / 2, 0, low.n - N); var g = new float[N * N]; var s = new float[N * N]; Array.Fill(g, kWall); Array.Fill(s, float.NaN);
        flow = new GemsFlow(N, low.cell, g, s); own = new bool[N * N]; _past = new bool[N * N]; _seam = new bool[N * N]; _raw = new float[N * N]; _roof = new float[N * N]; Array.Fill(_raw, float.NaN); Array.Fill(_roof, float.NaN);
    }
    public int Big(int w) => (z0 + w / N) * _low.n + x0 + w % N;
    public bool Holds(GemsRebed r) => r.x0 >= x0 + kPad && r.z0 >= z0 + kPad && r.x0 + r.w <= x0 + N - kPad && r.z0 + r.h <= z0 + N - kPad;
    // The same, but only where the big map is to show this water as its own. SeamBlocks: the big map's blocks with such cells.
    public int Seam(int q) { int c = Any ? Cell(q) : -1; return c >= 0 && _seam[c] ? c : -1; }
    public readonly HashSet<int> SeamBlocks = new HashSet<int>();
    // How much of this surface is seen at each cell, 0..1: where both maps show the same water it fades from the one into the other, or the edge would be a line of squares. shares[2 w + 1], beside own at 2 w; both 0..255
    public void Shares(byte[] shares)
    {
        const int r = 8; Array.Clear(shares, 0, shares.Length); if (!Any) return;
        for (int z = Mathf.Max(own0z - 1, 0); z <= Mathf.Min(own1z + 1, N - 1); z++)
            for (int x = Mathf.Max(own0x - 1, 0); x <= Mathf.Min(own1x + 1, N - 1); x++)
            {
                int w = z * N + x; if (own[w]) shares[2 * w] = 255; if (own[w] && !_seam[w]) { shares[2 * w + 1] = 255; continue; }
                int out_ = r + 1, in_ = r + 1;   // cells to where it ends, and to where it is alone
                for (int v = -r; v <= r; v++) for (int u = -r; u <= r; u++) { int i = x + u, j = z + v; if (i < 0 || j < 0 || i >= N || j >= N) continue; int o = j * N + i, d = Mathf.Max(Mathf.Abs(u), Mathf.Abs(v)); if (!own[o]) out_ = Mathf.Min(out_, d); else if (!_seam[o]) in_ = Mathf.Min(in_, d); }
                shares[2 * w + 1] = (byte)(255f * (own[w] ? in_ > r ? 0f : (out_ - 0.5f) / (out_ + in_ - 1f) : in_ <= 1 && (_past[w] || _roof[w] < kWall) ? 1f : 0f));   // at the lip of a fall, and against the cave's roof, it goes on to the end; where the big map has the same water beside it, it does not
            }
    }
    // The cell of this map, -1: that place is not on this storey.
    public int Cell(int q) { int i = q % _low.n - x0, j = q / _low.n - z0; return i < 0 || j < 0 || i >= N || j >= N || !own[j * N + i] ? -1 : j * N + i; }

    // The big map's square has moved over the land. False: this storey is no longer inside it. (Its own cells stay where they are in the world.)
    public bool Follow(GemsFlow low, GemsMove m)
    {
        int x = x0 - m.dx, z = z0 - m.dz; if (x < 0 || z < 0 || x + N > low.n || z + N > low.n) return false;
        for (int w = 0; w < own.Length; w++) if (own[w] && !m.Kept(x + w % N, z + w / N)) return false;
        bool moving = Moving; float calm = _calm; x0 = x; z0 = z; _low = low; Join(); Moving = moving; _calm = calm; return true;
    }

    // Before the big map gets its new ground: is a second storey wanted here? Gives the ground that was there. Where there is no room for one the upper water keeps its bed, and the lower has none.
    public static float[] Before(GemsRebed r, GemsFlow low, ref GemsStorey s)
    {
        var was = new float[r.floor.Length]; for (int k = 0; k < was.Length; k++) was[k] = low.ground[(r.z0 + k / r.w) * r.n + r.x0 + k % r.w];
        bool wanted = r.Both; for (int k = 0; k < was.Length && !wanted; k++) wanted = k % r.w < r.w - 1 && Apart(k, k + 1) || k + r.w < was.Length && Apart(k, k + r.w);
        bool Apart(int a, int b) => r.floor[b] > r.roof[a] || r.floor[a] > r.roof[b];
        if (wanted && (s == null || !s.Any && !s.Holds(r))) { low.shut = Array.Empty<int>(); s = new GemsStorey(low, r.x0 + r.w / 2, r.z0 + r.h / 2); }
        if (r.Both) { if (s == null || !s.Holds(r)) r.Flat(); else for (int k = 0; k < was.Length; k++) if (s.Fixed((r.z0 + k / r.w) * r.n + r.x0 + k % r.w, r.upper[k])) r.Flat(k); }
        return was;
    }

    // The rock has been read again (the big map has its new ground by now). was: the ground there before.
    public void Take(GemsRebed r, float[] was)
    {
        for (int k = 0; k < r.floor.Length; k++)
        {
            int i = k % r.w, j = k / r.w, w = (r.z0 + j - z0) * N + r.x0 + i - x0; _roof[w] = r.roof[k];
            if (i > 0 && j > 0 && i < r.w - 1 && j < r.h - 1) _raw[w] = r.upper[k]; else if (float.IsNaN(r.upper[k])) _raw[w] = float.NaN;   // of the outermost ones it is not known what lies beside them
        }
        // round what lies over a cave the canal itself goes on a few cells: so that the step from one storey to the other lies inside the rock
        var now = new bool[N * N]; var bed = new float[N * N]; var under = new float[N * N]; var open = new List<int>();
        for (int w = 0; w < now.Length; w++) if (!float.IsNaN(_raw[w])) { now[w] = true; bed[w] = _raw[w]; under[w] = _roof[w]; open.Add(w); }
        for (int turn = 0; turn < kRound; turn++)
            for (int k = 0, last = open.Count; k < last; k++)
                for (int v = -1; v <= 1; v++) for (int u = -1; u <= 1; u++)
                {
                    int w = open[k], o = w + v * N + u, q = Big(o); if (now[o] || !float.IsPositiveInfinity(_roof[o]) || float.IsNaN(_roof[o - 1] + _roof[o + 1] + _roof[o - N] + _roof[o + N]) || Fixed(q, _low.ground[q]) || !(_low.ground[q] > under[w])) continue;
                    now[o] = true; bed[o] = _low.ground[q]; under[o] = under[w]; open.Add(o);
                }
        for (int w = 0; w < now.Length; w++)
        {
            int q = Big(w); if (!now[w] && !own[w]) continue;
            if (now[w] && !own[w])   // the water that was there goes with its bed
            {
                int i = x0 + w % N - r.x0, j = z0 + w / N - r.z0; bool inside = i >= 0 && j >= 0 && i < r.w && j < r.h; float had = inside ? was[j * r.w + i] : _low.ground[q];
                if (Mathf.Abs(had - bed[w]) <= Mathf.Abs(had - _low.ground[q])) { flow.depth[w] = _low.depth[q]; _low.depth[q] = 0f; } else flow.depth[w] = 0f;
            }
            else if (!now[w]) { if (!_low.IsSource(q)) _low.depth[q] += flow.depth[w]; flow.depth[w] = 0f; }
            own[w] = now[w]; flow.ground[w] = now[w] ? bed[w] : kWall; flow.source[w] = float.NaN; flow.rough[w] = _low.rough[q];
        }
        Join(); Version++;
    }
    // A pond or the sea stands on that bed: it stays in the big map, which keeps it full.
    public bool Fixed(int q, float bed) => _low.source[q] > bed || _low.hold[q] > bed;   // (never for NaN)

    void Join()
    {
        foreach (int w in _rim) if (!own[w]) { flow.ground[w] = kWall; flow.source[w] = float.NaN; flow.depth[w] = 0f; }
        _rim.Clear(); _sides.Clear(); _skirt.Clear(); _blocks.Clear(); _lowBlocks.Clear(); own0x = own0z = N; own1x = own1z = -1; var seen = new HashSet<int>(); var shut = new List<int>();
        for (int w = N + 1; w < N * N - N - 1; w++)
        {
            for (int d = 0; d < 2; d++)
            {
                int o = w + (d == 0 ? 1 : N), a = Big(w), b = Big(o); bool rock;
                if (own[w] != own[o]) { int mine = own[w] ? w : o, not = own[w] ? o : w; rock = float.IsPositiveInfinity(_roof[mine]) || _low.ground[Big(not)] > _roof[mine] - 0.05f; Add(mine, not, w, d == 1, own[w] ? 1f : -1f); }
                else rock = _low.ground[b] > _roof[w] - 0.05f || _low.ground[a] > _roof[o] - 0.05f;   // (never for NaN)
                if (rock) shut.Add(2 * a + d);
            }
            if (!own[w]) continue; int x = w % N, z = w / N; own0x = Mathf.Min(own0x, x); own1x = Mathf.Max(own1x, x); own0z = Mathf.Min(own0z, z); own1z = Mathf.Max(own1z, z); _blocks.Add(BlockOf(w, N, flow.blocks));
        }
        void Add(int mine, int not, int at, bool z, float sign)
        {
            if (_roof[not] < flow.ground[mine] + 0.1f) return;   // a cave under rock: nothing of this storey goes there
            _sides.Add(new Side { mine = mine, rim = not, at = at, z = z, sign = sign }); if (!seen.Add(not)) return; _rim.Add(not); _blocks.Add(BlockOf(not, N, flow.blocks)); _lowBlocks.Add(BlockOf(Big(not), _low.n, _low.blocks));
        }
        if (Any) for (int z = Mathf.Max(own0z - kSkirt, 0); z <= Mathf.Min(own1z + kSkirt, N - 1); z++) for (int x = Mathf.Max(own0x - kSkirt, 0); x <= Mathf.Min(own1x + kSkirt, N - 1); x++) { int w = z * N + x; if (!own[w] && !seen.Contains(w) && !(_roof[w] < kWall)) _skirt.Add(w); }
        // what lies past the edge that its water falls over: the surface ends there, the fall is drawn by GemsFall
        Array.Clear(_past, 0, _past.Length);
        if (Any) for (int z = own0z - 3; z <= own1z + 3; z++) for (int x = own0x - 3; x <= own1x + 3; x++)
        {
            int w = z * N + x, q = Big(w); if (own[w] || _roof[w] < kWall) continue; float least = float.PositiveInfinity; for (int v = -3; v <= 3; v++) for (int u = -3; u <= 3; u++) { int o = w + v * N + u; if (o >= 0 && o < own.Length && own[o]) least = Mathf.Min(least, flow.ground[o]); }
            _past[w] = least < kWall && _low.ground[q] + _low.depth[q] < least - 0.7f;
        }
        // where it and the big map share a bed, up to a cell from the cave: there the big map shows this water too, so that neither surface ends where the other begins
        Array.Clear(_seam, 0, _seam.Length); SeamBlocks.Clear();
        if (Any) for (int z = own0z; z <= own1z; z++) for (int x = own0x; x <= own1x; x++)
        {
            int w = z * N + x; bool all = true; for (int v = -1; v <= 1 && all; v++) for (int u = -1; u <= 1; u++) all &= !(_roof[w + v * N + u] < kWall); if (!own[w] || !all) continue;
            _seam[w] = true; SeamBlocks.Add(BlockOf(Big(w), _low.n, _low.blocks));
        }
        _low.shut = shut.ToArray(); _calm = 0f; Moving = Any;
    }
    static int BlockOf(int q, int n, int blocks) => q / n / GemsFlow.Block * blocks + q % n / GemsFlow.Block;

    // One step, after that of the big map.
    public void Step(float dt)
    {
        if (!Any) { Moving = false; return; }
        if (_calm > 3f) { bool wakes = false; foreach (int b in _lowBlocks) wakes |= _low.Awake(b); if (!wakes) { Moving = false; return; } }
        // along its edge it sees the big map's water: that stands as it stands, whatever runs in or out of it here
        foreach (int w in _rim) { int q = Big(w); float d = _low.depth[q]; flow.ground[w] = _low.ground[q]; flow.depth[w] = d; flow.source[w] = d > GemsFlow.Film ? _low.ground[q] + d : float.NaN; if (d <= GemsFlow.Film) flow.depth[w] = 0f; }
        foreach (int b in _blocks) flow.Stir(b);
        flow.Step(dt); float by = dt / _low.cell, most = 0f;
        foreach (var s in _sides)
        {
            float run = s.sign * (s.z ? flow.RunZ(s.at) : flow.RunX(s.at)); if (run == 0f) continue; int q = Big(s.rim); most = Mathf.Max(most, Mathf.Abs(run)); if (_low.IsSource(q)) continue;
            float d = _low.depth[q] + run * by; if (d < 0f) { flow.depth[s.mine] = Mathf.Max(flow.depth[s.mine] + d, 0f); d = 0f; } _low.depth[q] = d; if (Mathf.Abs(run) > kStill) _low.Stir(BlockOf(q, _low.n, _low.blocks));
        }
        foreach (int w in _rim) if (float.IsNaN(flow.source[w])) flow.depth[w] = 0f;   // the big map has it now
        bool rests = most <= kStill; if (rests) foreach (int b in _lowBlocks) rests &= !_low.Awake(b);
        _calm = rests ? _calm + dt : 0f; Moving = true;
    }

    // Where its water falls over an edge: for that it must see the land beyond.
    public void Look(GemsFalls falls)
    {
        if (!Any) return; foreach (int w in _skirt) { int q = Big(w); flow.ground[w] = _low.ground[q]; flow.depth[w] = _low.depth[q]; } foreach (int w in _rim) flow.depth[w] = _low.depth[Big(w)];
        for (int b = 0; b < flow.blocks * flow.blocks; b++) if (_blocks.Contains(b)) falls.Look(b); else falls.Forget(b);
        _late = falls;
    }
    GemsFalls _late;
    public void Looked() { if (_late == null) return; _late = null; foreach (int w in _skirt) { flow.ground[w] = kWall; flow.depth[w] = 0f; } }   // once the falls have been measured

    // The maps the surface is drawn from: ground, level, and flow (x, z, white, dug) of each cell in the square. Past its own water it goes on as the big map's does, and sinks into the ground where there is none.
    public void Draw(Vector2[] ground, Vector2[] level, ushort[] run, float share)
    {
        const int r = 3; if (!Any) return; int a = own0x - r, b = own1x + r, c = own0z - r, d = own1z + r;
        for (int z = c; z <= d; z++)
            for (int x = a; x <= b; x++)
            {
                int w = z * N + x; bool mine = own[w], roofed = !mine && (_roof[w] < kWall || _past[w]); float g = mine ? flow.ground[w] : roofed ? float.NaN : _low.ground[Big(w)], deep = Deep(w), l;
                if (float.IsNaN(g)) { g = -1e9f; for (int v = -r; v <= r; v++) for (int u = -r; u <= r; u++) { int o = w + v * N + u; if (own[o]) g = Mathf.Max(g, flow.ground[o]); } g = g < -1e8f ? kWall : _past[w] ? g + kEnd : g; }   // past the edge the level goes straight on and the ground stands high over it: the surface is cut off at the lip
                float full = Mathf.SmoothStep(0f, 1f, (deep - GemsFlow.Film) / 0.004f); l = g + deep;
                if (full < 1f)
                {
                    float sum = 0f, of = 0f;
                    for (int v = -r; v <= r; v++) for (int u = -r; u <= r; u++) { int o = w + v * N + u; float e = Deep(o), top = (own[o] ? flow.ground[o] : _low.ground[Big(o)]) + e; if (e <= GemsFlow.Film || !own[o] && top < g - 1.5f) continue; float k = 1f / (0.5f + u * u + v * v); k *= k * Mathf.SmoothStep(0f, 1f, e / 0.006f); sum += k * top; of += k; }
                    float dry = of > 1e-5f ? Mathf.Min(sum / of, g - 0.02f - 0.16f * Mathf.Max(Mathf.Pow(of, -0.25f) - 1f, 0f)) : g - 0.5f; l = Mathf.Lerp(dry, l, full);
                }
                bool had = level[w].y < -1f; if (had) l = Mathf.Lerp(level[w].x, l, share); ground[w] = new Vector2(g, g); level[w] = new Vector2(l, -1e3f);
                Vector2 go = deep <= GemsFlow.Film ? Vector2.zero : mine ? flow.Current(w) : _low.Current(Big(w)); float white = (mine ? flow.White(w) : deep <= GemsFlow.Film ? 0f : _low.White(Big(w))) * full;
                Ease(w * 4, go.x); Ease(w * 4 + 1, go.y); Ease(w * 4 + 2, white);
            }
        float Deep(int w) => own[w] ? flow.depth[w] : _roof[w] < kWall || _past[w] ? 0f : _low.depth[Big(w)];
        void Ease(int k, float to) => run[k] = Mathf.FloatToHalf(Mathf.Lerp(Mathf.HalfToFloat(run[k]), to, share));
    }
}
