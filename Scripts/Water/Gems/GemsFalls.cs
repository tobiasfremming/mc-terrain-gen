using System.Collections.Generic;
using UnityEngine;

// Finds where running water goes over an edge: there it leaves the ground and falls, and GemsFall draws that. Plain maths on GemsFlow, no Unity objects.
// Edges are kept per block of the simulation; a block is only looked at again while its water changes.
public sealed class GemsFalls
{
    // gives: m3/s that go over it. row: Columns places from the one side to the other: metres further out and up than the lip, speed there (m/s), share of the most water (0..1)
    public struct Fall { public Vector3 lip; public Vector2 outward; public float width, drop, speed, gives; public Vector4[] row; }
    public const int Columns = 15;
    const float kDrop = 1.2f, kLeast = 0.03f, kDeep = 0.02f, kQuick = 3f;   // m it must fall; m3/s and m of water that count; m/s no fall leaves its edge faster

    readonly GemsFlow _f; readonly Vector2 _corner; readonly Dictionary<int, List<int>> _edges = new Dictionary<int, List<int>>();
    readonly List<int> _open = new List<int>(), _one = new List<int>(); readonly HashSet<int> _left = new HashSet<int>();
    struct Strip { public float out_, up, fast, gives, drop; } readonly Strip[] _strips = new Strip[64];
    public readonly List<Fall> found = new List<Fall>();

    public GemsFalls(GemsFlow flow, Vector2 corner) { _f = flow; _corner = corner; }
    Vector2 At(int q) => _corner + new Vector2(q % _f.n + 0.5f, q / _f.n + 0.5f) * _f.cell;
    float Top(int q) => _f.ground[q] + _f.depth[q];

    public void Forget(int block) => _edges.Remove(block);
    // Look at one block again.
    public void Look(int block)
    {
        const int s = GemsFlow.Block; int n = _f.n, x0 = Mathf.Max(block % _f.blocks * s, 5), z0 = Mathf.Max(block / _f.blocks * s, 5), x1 = Mathf.Min(block % _f.blocks * s + s, n - 5), z1 = Mathf.Min(block / _f.blocks * s + s, n - 5);
        _edges.TryGetValue(block, out var list); list?.Clear();
        for (int z = z0; z < z1; z++)
            for (int x = x0; x < x1; x++)
            {
                int q = z * n + x; if (_f.depth[q] < kDeep || _f.IsSource(q)) continue;
                Vector2 run = _f.Current(q); float fast = run.magnitude; if (fast < 0.25f) continue;
                run /= fast; int on = Mathf.RoundToInt(run.y * 3f) * n + Mathf.RoundToInt(run.x * 3f), back = Mathf.RoundToInt(run.y * 2f) * n + Mathf.RoundToInt(run.x * 2f);
                if (Top(q) - Top(q + on) < 0.9f || Top(q - back) - Top(q) > 0.6f) continue;
                if (list == null) _edges[block] = list = new List<int>(); list.Add(q);
            }
        if (list != null && list.Count == 0) _edges.Remove(block);
    }

    // Edges that lie together are one fall.
    public void Gather()
    {
        found.Clear(); _left.Clear(); foreach (var l in _edges.Values) foreach (int q in l) _left.Add(q);
        while (_left.Count > 0)
        {
            int first = 0; foreach (int q in _left) { first = q; break; }
            _open.Clear(); _one.Clear(); _open.Add(first); _left.Remove(first);
            while (_open.Count > 0)
            {
                int q = _open[_open.Count - 1]; _open.RemoveAt(_open.Count - 1); _one.Add(q);
                for (int v = -2; v <= 2; v++) for (int u = -2; u <= 2; u++) { int o = q + v * _f.n + u; if (_left.Remove(o)) _open.Add(o); }
            }
            if (Measure(out Fall fall)) found.Add(fall);
        }
    }

    bool Measure(out Fall fall)
    {
        fall = default; Vector2 way = Vector2.zero, mid = Vector2.zero; float much = 0f;
        foreach (int q in _one) { Vector2 run = _f.Current(q); float m = _f.depth[q]; way += run * m; mid += At(q) * (run.magnitude * m); much += run.magnitude * m; }
        if (much < 1e-4f || way.sqrMagnitude < 1e-6f) return false;
        mid /= much; way.Normalize(); var side = new Vector2(-way.y, way.x); float c = _f.cell; int half = _strips.Length / 2, k0 = half, k1 = -half; float near = 1e9f, far = -1e9f;
        foreach (int q in _one) { Vector2 d = At(q) - mid; int k = Mathf.RoundToInt(Vector2.Dot(d, side) / c); k0 = Mathf.Min(k0, k); k1 = Mathf.Max(k1, k); float o = Vector2.Dot(d, way); near = Mathf.Min(near, o); far = Mathf.Max(far, o); }
        k0 = Mathf.Max(k0 - 2, -half); k1 = Mathf.Min(k1 + 2, half - 1);
        // strip by strip along the water: where does it leave the ground?
        float sum = 0f, most = 0f, out_ = 0f, high = 0f; for (int k = k0; k <= k1; k++) { _strips[k + half] = Leaves(mid + side * (k * c), way, near - 1.2f, far + 0.3f); sum += _strips[k + half].gives; out_ += _strips[k + half].gives * _strips[k + half].out_; high += _strips[k + half].gives * _strips[k + half].up; }
        if (sum <= 0f) return false;
        out_ /= sum; high /= sum; sum = 0f; float up = 0f, fast = 0f, drop = 0f, o1 = 0f; int a = half, b = -half;
        for (int k = k0; k <= k1; k++)
        {
            ref var t = ref _strips[k + half]; if (Mathf.Abs(t.out_ - out_) > 1.5f || Mathf.Abs(t.up - high) > 0.9f) t.gives = 0f; if (t.gives <= 0f) continue;
            a = Mathf.Min(a, k); b = Mathf.Max(b, k); sum += t.gives; most = Mathf.Max(most, t.gives); o1 += t.gives * t.out_; up += t.gives * t.up; fast += t.gives * t.fast;
        }
        if (sum * c < kLeast) return false;
        o1 /= sum; up /= sum; fall.outward = way; fall.gives = sum * c; fall.speed = fast / sum; for (int k = a; k <= b; k++) if (_strips[k + half].gives > 0.3f * most) drop = Mathf.Max(drop, _strips[k + half].drop - _strips[k + half].up + up); fall.drop = drop;   // all the way down: what lands higher goes into the ground
        fall.width = (b - a + 1) * c;
        Vector2 lip = mid + side * (0.5f * (a + b) * c) + way * o1; fall.lip = new Vector3(lip.x, up, lip.y); fall.row = new Vector4[Columns];
        for (int k = a, last = a; k <= b; k++) { if (_strips[k + half].gives > 0f) { last = k; continue; } float g = 0f; _strips[k + half] = _strips[last + half]; _strips[k + half].gives = g; }   // a dry place between: nothing falls there, but the sheet goes on
        for (int i = 0; i < Columns; i++)
        {
            // seen from the lip along `outward`, the shader's side is the other way round
            float x = b + 0.5f - (b - a + 1) * i / (Columns - 1f); Vector4 r = Vector4.zero; float w = 0f;
            for (int k = a; k <= b; k++) { float g = Mathf.Max(1.25f - Mathf.Abs(k - x), 0f); if (g <= 0f) continue; var t = _strips[k + half]; w += g; r += g * new Vector4(t.out_ - o1, t.up - up, t.fast, t.gives / most); }
            fall.row[i] = r / w;
        }
        return true;
    }

    // Down one strip of water from `from`, between s0 and s1 metres on: the first place where what jumps off it falls free for kDrop. gives 0: there is none.
    Strip Leaves(Vector2 from, Vector2 way, float s0, float s1)
    {
        for (float s = s0; s <= s1; s += 0.5f * _f.cell)
        {
            Vector2 p = from + way * s; if (!Cell(p, out int q) || _f.depth[q] < kDeep || !Cell(p + way * 0.6f, out int on) || Top(q) - Top(on) < 0.45f) continue;
            // what is over the edge already runs faster than the jump ever starts: at the edge itself water is as fast as its own waves (critical flow), hardly more
            Vector2 run = _f.Current(q); float much = Mathf.Max(Vector2.Dot(run, way), 0f) * _f.depth[q], fast = Mathf.Clamp(Mathf.Min(run.magnitude, 1.15f * Mathf.Pow(9.81f * much, 1f / 3f)), 0.4f, 1.9f), up = Top(q); if (much < 0.004f) continue;
            for (float t = 0.06f; t < 3f; t += 0.02f)
            {
                if (!Cell(p + way * (fast * 0.9f * t), out int o)) break;
                float y = up - 4.905f * t * t, top = Top(o); if (y > top || t < 0.3f && y > top - 0.4f) continue;   // still skimming the edge
                // In a hole it lands on the slope of the wall first, and shoots on down that: the same fall, that leaves the edge a little faster, or it would end on a ledge in mid-air
                float low = top, quick = fast; int steps = 0;
                for (float a = fast * 0.9f * t + _f.cell; steps < 24; a += _f.cell, steps++)
                {
                    int shelf = 0, down = 0; while (shelf < 3 && Cell(p + way * (a + shelf * _f.cell), out down) && Top(down) >= low - 1.2f * _f.cell) shelf++;   // it shoots over a narrow shelf
                    if (shelf == 3 || Top(down) >= low - 1.2f * _f.cell) break; a += shelf * _f.cell; low = Top(down); quick = Mathf.Max(quick, a / Mathf.Sqrt((up - low) / 4.905f));
                }
                if (steps > 0 && quick < kQuick && up - low >= kDrop) return new Strip { out_ = s, up = up, fast = quick, gives = much, drop = up - low };
                if (up - top >= kDrop) return new Strip { out_ = s, up = up, fast = fast, gives = much, drop = up - top };
                if (y > top - 0.7f && Cell(p + way * (fast * 0.9f * t + 0.6f), out int next) && Top(next) < y - 0.45f) continue;   // only grazes a step in the wall
                break;
            }
        }
        return default;
    }
    bool Cell(Vector2 p, out int q)
    {
        int x = Mathf.FloorToInt((p.x - _corner.x) / _f.cell), z = Mathf.FloorToInt((p.y - _corner.y) / _f.cell); q = z * _f.n + x; return x >= 1 && z >= 1 && x < _f.n - 1 && z < _f.n - 1;
    }
}
