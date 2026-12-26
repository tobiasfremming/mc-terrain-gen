using System;
using System.Collections.Generic;
using UnityEngine;

// Water that wears its bed away: a stream let out over open ground cuts its own channel. Works on the ground and the water of GemsFlow, where that is awake.
//   wear     by the force of the water, not by how much soil is in it already: a thin sheet does little, gathered water much, so it digs itself in where it is deepest
//            and draws the rest to it. Soft and hard patches make it wander, and the deeper it has cut the harder the ground gets
//   carry    the soil goes with the water, and settles where that slows down: in hollows, and as a fan where the stream reaches the sea
//   banks    a bank that has been undercut slides in, so a channel gets wider as well as deeper
// The beds of the water that was always there are left alone, apart from what settles on them. No soil is made, and only the sea takes some away. Plain maths, no Unity objects.
public sealed class GemsErosion
{
    public const float Tick = 1f / 30f;
    const float kHold = 0.03f, kDrop = 0.3f, kWear = 0.07f, kSettle = 0.03f, kDeep = 1.8f, kRepose = 0.75f, kHeap = 0.3f, kClear = 0.15f, kAway = 0.15f;
    // kHold: the force of water (depth x speed^2, m3/s2) that the ground stands up to; kWear: m/s it loses for each unit over that; kDrop: soil begins to settle at (1 + this) x kHold.
    // Then: m/s the soil sinks at; m the ground is worn out at; the steepest bank; m soil may pile up; m of water left over it in the sea; share the sea takes away in 1 s.

    readonly GemsFlow _f; readonly float[] _bare, _dug, _soft, _next; readonly bool[] _due, _bank; int _turn;   // _bank: the banks of the old streams, which hold wherever nobody has dug them open
    public readonly float[] load, worn;   // m of soil in the water over a cell; m the water has taken from it
    public readonly List<int> changed = new List<int>();   // blocks whose ground changed in the last Step

    // bare: the ground before anything was dug. dug: how far down it is now, before smoothing (shared with whoever digs). soft: 0 rock .. 1 sand.
    public GemsErosion(GemsFlow flow, float[] bare, float[] dug, float[] soft, bool[] bed = null)
    {
        _f = flow; _bare = bare; _dug = dug; _soft = soft; load = new float[dug.Length]; worn = new float[dug.Length]; _next = new float[dug.Length]; _due = new bool[flow.blocks * flow.blocks];
        _bank = new bool[dug.Length];
        for (int n = flow.n, z = 3; z < n - 3; z++)
            for (int x = 3; x < n - 3; x++) if (bed != null && bed[z * n + x]) for (int v = -3; v <= 3; v++) for (int u = -3; u <= 3; u++) _bank[(z + v) * n + x + u] = true;
        for (int n = flow.n, z = 1; z < n - 1; z++)   // what stands steep by nature is rock
            for (int x = 1; x < n - 1; x++)
            {
                int q = z * n + x; float a = bare[q + 1] - bare[q - 1], b = bare[q + n] - bare[q - n]; soft[q] *= Mathf.Clamp01((0.8f - 0.5f * Mathf.Sqrt(a * a + b * b) / flow.cell) / 0.3f);
            }
    }

    // The square has moved over the land (GemsFlow.Follow comes first). bare is already that of the new square, soft and bed are only read where nothing is carried over.
    public void Follow(GemsErosion was, GemsMove m, float[] soft, bool[] bed)
    {
        int n = _f.n; Array.Clear(load, 0, load.Length); Array.Clear(worn, 0, worn.Length); Array.Clear(_next, 0, _next.Length); Array.Clear(_bank, 0, _bank.Length); Array.Clear(_due, 0, _due.Length); changed.Clear(); _turn = was._turn;
        m.Take(was.load, load); m.Take(was.worn, worn); m.Take(was._bank, _bank); m.Take(was._soft, _soft); for (int k = 0; k < _due.Length; k++) _due[k] = m.KeptBlock(k) && was._due[m.WasBlock(k)];
        for (int z = 0; z < n; z++) for (int x = 0; x < n; x++)
        {
            if (m.Kept(x, z)) { x = m.x1 - 1; continue; } int q = z * n + x; float by = 1f;
            if (x > 0 && z > 0 && x < n - 1 && z < n - 1) { float a = _bare[q + 1] - _bare[q - 1], b = _bare[q + n] - _bare[q - n]; by = Mathf.Clamp01((0.8f - 0.5f * Mathf.Sqrt(a * a + b * b) / _f.cell) / 0.3f); }
            _soft[q] = soft[q] * by; if (bed[q] && x > 2 && z > 2 && x < n - 3 && z < n - 3) for (int v = -3; v <= 3; v++) for (int u = -3; u <= 3; u++) _bank[q + v * n + u] = true;
        }
    }

    // One tick. strength: 0 nothing .. 1 as meant.
    public void Step(float strength)
    {
        changed.Clear(); if (strength <= 0f || !_f.Moving) return;
        int all = _due.Length;
        for (int k = 0; k < all; k++) if (_f.Awake(k)) Wear(k, strength);
        for (int k = 0; k < all; k++) if (_f.Awake(k)) Carry(k);
        for (int k = 0; k < all; k++) if (_f.Awake(k)) Land(k);
        if (++_turn % 4 != 0) return;
        for (int k = 0; k < all; k++) if (_due[k]) { _due[k] = false; if (Lay(k)) changed.Add(k); }
        foreach (int k in changed) _f.Stir(k);
    }

    void Span(int k, out int x0, out int z0, out int x1, out int z1)
    {
        const int s = GemsFlow.Block; x0 = Mathf.Max(k % _f.blocks * s, 2); z0 = Mathf.Max(k / _f.blocks * s, 2); x1 = Mathf.Min(k % _f.blocks * s + s, _f.n - 3); z1 = Mathf.Min(k / _f.blocks * s + s, _f.n - 3);
    }
    bool Holds(int q) => _bank[q] && _dug[q] < 0.12f;
    int BlockOf(int q) => q / _f.n / GemsFlow.Block * _f.blocks + q % _f.n / GemsFlow.Block;
    void Due(int q)   // smoothing reaches one cell on, perhaps into the next block
    {
        int n = _f.n; _due[BlockOf(q - n - 1)] = _due[BlockOf(q - n + 1)] = _due[BlockOf(q + n - 1)] = _due[BlockOf(q + n + 1)] = true;
    }

    void Wear(int k, float strength)
    {
        Span(k, out int x0, out int z0, out int x1, out int z1); int n = _f.n;
        for (int z = z0; z < z1; z++)
            for (int x = x0; x < x1; x++)
            {
                int q = z * n + x; float d = _f.depth[q]; if (d <= GemsFlow.Film) continue;
                bool source = _f.IsSource(q); float can = 0f;
                if (!source)
                {
                    float v2 = Mathf.Min(_f.Current(q).sqrMagnitude, 9f);
                    float force = d * v2; can = load[q] * Mathf.Clamp01(force / kHold - kDrop);
                    float e = Mathf.Min(force - kHold, 0.5f) * kWear * strength * Tick * _soft[q] * Mathf.Clamp01(1f - worn[q] / kDeep);
                    if (e > 1e-7f && !Holds(q)) { _dug[q] += e; worn[q] += e; load[q] += e; Due(q); }
                    if (v2 > 0.06f) { Bank(q, q + 1, strength); Bank(q, q - 1, strength); Bank(q, q + n, strength); Bank(q, q - n, strength); }
                }
                else load[q] *= 1f - kAway * Tick;
                if (load[q] - can <= 1e-6f) continue;
                float s = Mathf.Min((load[q] - can) * Mathf.Min(1f, kSettle * Tick / Mathf.Max(d, 0.05f)), Mathf.Min(_dug[q] + kHeap, source ? d - kClear : 0.5f * d)); if (s <= 0f) continue;
                _dug[q] -= s; load[q] -= s; worn[q] = Mathf.Max(worn[q] - s, 0f); Due(q);
            }
        // banks that have begun to slide go on sliding, away from the water too
        for (int z = z0; z < z1; z++) for (int x = x0; x < x1; x++) { int q = z * n + x; if (worn[q] > 0.03f && _f.depth[q] <= GemsFlow.Film) { Bank(q, q + 1, strength); Bank(q, q - 1, strength); Bank(q, q + n, strength); Bank(q, q - n, strength); } }
    }
    // Soil slides from b down to a where it is too steep between them.
    void Bank(int a, int b, float strength)
    {
        float over = _f.ground[b] - _f.ground[a] - kRepose * _f.cell; if (over <= 0f || _f.IsSource(b) || Holds(b)) return;
        float m = over * Mathf.Min(1.5f * Tick * strength, 0.2f) * _soft[b] * Mathf.Clamp01(1.5f - worn[b] / kDeep); if (m < 1e-6f || _dug[a] < -kHeap && _f.depth[a] <= GemsFlow.Film) return;
        _dug[b] += m; worn[b] += m; Due(b); if (_f.depth[a] > GemsFlow.Film) load[a] += m; else { _dug[a] -= m; worn[a] = Mathf.Max(worn[a] - m, 0f); Due(a); }
    }

    void Carry(int k)
    {
        Span(k, out int x0, out int z0, out int x1, out int z1); int n = _f.n;
        for (int z = z0; z < z1; z++) for (int x = x0; x < x1; x++) { int q = z * n + x; Pass(q, q + 1, _f.RunX(q)); Pass(q, q + n, _f.RunZ(q)); }
    }
    void Pass(int a, int b, float run)
    {
        float la = load[a], lb = load[b]; if (la <= 0f && lb <= 0f || !_f.Awake(BlockOf(b))) return;
        float m;
        if (_f.IsSource(a) && _f.IsSource(b)) m = 0.12f * (la - lb);   // there the simulation has no current: it spreads
        else { int from = run > 0f ? a : b; m = load[from] * Mathf.Clamp(run * Tick / (_f.cell * Mathf.Max(_f.depth[from], 0.02f)), -0.24f, 0.24f); }
        _next[a] -= m; _next[b] += m;
    }
    void Land(int k)
    {
        Span(k, out int x0, out int z0, out int x1, out int z1); int n = _f.n;
        for (int z = z0; z < z1; z++)
            for (int x = x0; x < x1; x++)
            {
                int q = z * n + x; load[q] = Mathf.Max(load[q] + _next[q], 0f); _next[q] = 0f;
                if (load[q] <= 0f || _f.depth[q] > GemsFlow.Film) continue;   // the water has gone: what it carried stays, as far as there is room
                float s = Mathf.Min(load[q], Mathf.Max(_dug[q] + kHeap, 0f) * 0.2f); _dug[q] -= s; worn[q] = Mathf.Max(worn[q] - s, 0f); load[q] -= s; Due(q);
            }
    }

    // The ground of a block from what has been taken out of it, smoothed. False if it is as good as the same.
    bool Lay(int k)
    {
        Span(k, out int x0, out int z0, out int x1, out int z1); int n = _f.n; float most = 0f;
        for (int z = z0; z < z1; z++)
            for (int x = x0; x < x1; x++)
            {
                int q = z * n + x; float g = _bare[q] - Smoothed(q), by = Mathf.Abs(g - _f.ground[q]); if (by > most) most = by;
            }
        if (most < 0.0015f) { _due[k] = most > 0f; return false; }
        for (int z = z0; z < z1; z++)
            for (int x = x0; x < x1; x++)
            {
                int q = z * n + x; float g = _bare[q] - Smoothed(q); if (g == _f.ground[q]) continue;
                bool source = _f.IsSource(q); _f.ground[q] = g; if (source || _f.IsSource(q)) _f.depth[q] = Mathf.Max(_f.source[q] - g, 0f);
            }
        return true;
    }
    float Smoothed(int q)
    {
        int n = _f.n; var d = _dug;
        return 0.5625f * d[q] + 0.09375f * (d[q - 1] + d[q + 1] + d[q - n] + d[q + n]) + 0.015625f * (d[q - n - 1] + d[q - n + 1] + d[q + n - 1] + d[q + n + 1]);
    }
}
