using System;
using UnityEngine;

// Bars, posts, rods, rails: a line of nodes that turns for good where the bending load passes what the section stands. The load of a blow is held up by what stands behind the bar, by the ground it is
// fixed in, or in the air by its own weight; the most loaded place gives first, hardens, and hands the bending on to its neighbours. No finite elements.
// Never longer or shorter: only the angles between the nodes change. Plain sums, any thread, no allocation after the constructor.
public sealed class MetalBar
{
    public readonly int n; public readonly float length, step, high, wide, wall, mass; public readonly bool round; public readonly MetalStuff stuff;     // m; high along y, wide along z; wall 0: solid
    public readonly Vector3[] p; public readonly Quaternion[] q; public readonly float[] strain, turned;      // nodes: place and turn (x along the bar); the piece i..i+1: how far it has been stretched in all, how far turned in all (rad)
    public readonly bool[] fast; public readonly float[] gap;           // fast: held by the ground or a frame, place and turn. gap: m of free way behind each node, along the blow; set it before Blow, Blast, Weigh
    public float worst; public const float Touch = 0.02f;               // worst: strain / bends, 1 is where it tears. Touch: m, nearer than this it lies on it
    public float[] soft;                                               // share of its strength that is left at each node (heat); null: cold
    readonly float[] _ky, _kz, _over; readonly Vector3[] _was, _load, _moment; readonly float _zy, _zz, _iy, _iz;

    public MetalBar(float length, float high, float wide, float wall, bool round, MetalStuff stuff, int nodes = 0)
    {
        this.length = length; this.high = high; this.wide = wide; this.wall = wall; this.round = round; this.stuff = stuff; n = nodes > 1 ? nodes : Mathf.Clamp(Mathf.CeilToInt(length / Mathf.Max(0.8f * Mathf.Max(high, wide), 0.012f)) + 1, 17, 65); step = length / (n - 1);
        p = new Vector3[n]; q = new Quaternion[n]; strain = new float[n]; turned = new float[n]; fast = new bool[n]; gap = new float[n]; _ky = new float[n]; _kz = new float[n]; _over = new float[n]; _was = new Vector3[n]; _load = new Vector3[n]; _moment = new Vector3[n];
        float a = high, b = wide, c = wall > 0f ? Mathf.Max(high - 2f * wall, 0f) : 0f, d = wall > 0f ? Mathf.Max(wide - 2f * wall, 0f) : 0f, area;
        if (round) { _zy = _zz = (a * a * a - c * c * c) / 6f; _iy = _iz = Mathf.PI * (a * a * a * a - c * c * c * c) / 64f; area = Mathf.PI * (a * a - c * c) / 4f; }
        else { _zz = (b * a * a - d * c * c) / 4f; _zy = (a * b * b - c * d * d) / 4f; _iz = (b * a * a * a - d * c * c * c) / 12f; _iy = (a * b * b * b - c * d * d * d) / 12f; area = a * b - c * d; }
        mass = area * length * stuff.density; for (int i = 0; i < n; i++) { p[i] = new Vector3((i - 0.5f * (n - 1)) * step, 0f, 0f); q[i] = new Quaternion(0f, 0f, 0f, 1f); }
    }

    // ---- shape --------------------------------------------------------------------------------------------------

    // From one node outwards, along an arc in each piece.
    void Shape(int root)
    {
        Vector3 x = new Vector3(step, 0f, 0f);
        for (int i = root; i < n - 1; i++) { var w = new Vector3(0f, _ky[i], _kz[i]) * step; p[i + 1] = p[i] + ItemMath.Unit(q[i] * MetalMath.Small(0.5f * w)) * x; q[i + 1] = ItemMath.Unit(q[i] * MetalMath.Small(w)); }
        for (int i = root - 1; i >= 0; i--) { var w = new Vector3(0f, _ky[i], _kz[i]) * -step; p[i] = p[i + 1] - ItemMath.Unit(q[i + 1] * MetalMath.Small(0.5f * w)) * x; q[i] = ItemMath.Unit(q[i + 1] * MetalMath.Small(w)); }
    }
    void Rigid(Quaternion r, Vector3 from, Vector3 to) { for (int i = 0; i < n; i++) { p[i] = to + r * (p[i] - from); q[i] = ItemMath.Unit(r * q[i]); } }
    float Part(int i) => (i == 0 || i == n - 1 ? 0.5f : 1f) / (n - 1);
    public Vector3 Centre() { Vector3 c = default; for (int i = 0; i < n; i++) c += p[i] * Part(i); return c; }
    // After the angles have changed: what it lies on keeps it where it was, else the middle of its weight stays and the whole does not turn.
    void Settle()
    {
        if (_fixA || _fixB) return; if (_a >= 0 && _b >= 0) { Rigid(MetalMath.FromTo(p[_b] - p[_a], _was[_b] - _was[_a]), 0.5f * (p[_a] + p[_b]), 0.5f * (_was[_a] + _was[_b])); return; }
        for (int t = 0; t < 2; t++)
        {
            Vector3 c = Centre(), o = default, L = default; for (int i = 0; i < n; i++) o += _was[i] * Part(i); float J = 0f; for (int i = 0; i < n; i++) { L += Vector3.Cross(p[i] - c, _was[i] - o) * Part(i); J += (p[i] - c).sqrMagnitude * Part(i); } Rigid(MetalMath.Small(L / Mathf.Max(J, 1e-9f)), c, o);
        }
    }
    public int Nearest(Vector3 at) { int k = 0; float d = float.MaxValue; for (int i = 0; i < n; i++) { float e = (p[i] - at).sqrMagnitude; if (e < d) { d = e; k = i; } } return k; }
    public float Length() { float l = 0f; for (int i = 0; i < n - 1; i++) l += (p[i + 1] - p[i]).magnitude; return l; }

    // ---- load ---------------------------------------------------------------------------------------------------

    int _a, _b, _root; bool _fixA, _fixB; bool Held(int i) => fast[i] || gap[i] < Touch;
    // What holds it when it is pushed at this node: the nearest hold on each side. With one that lets it turn it swings away, as good as in the air.
    bool Holds(int hit)
    {
        _a = _b = -1; for (int i = hit; i >= 0 && _a < 0; i--) if (Held(i)) _a = i; for (int i = hit; i < n && _b < 0; i++) if (Held(i)) _b = i; _fixA = _a >= 0 && fast[_a]; _fixB = _b >= 0 && fast[_b];
        if (_a < 0 && !_fixB) _b = -1; if (_b < 0 && !_fixA) _a = -1; _root = _fixA ? _a : _fixB ? _b : hit; return _a >= 0 || _b >= 0;
    }
    // The bending that _load (N at each node) puts on each piece, as the turn it gives the far side.
    void Moments()
    {
        Array.Clear(_moment, 0, n); Vector3 F = default, T = default;
        if (_a >= 0 && _b >= 0)
        {   // between two holds, like a beam; what sticks out beyond them bends about the hold
            Vector3 c = p[_b] - p[_a], onA = default, onB = default, endA = default, endB = default; float l2 = Mathf.Max(c.sqrMagnitude, 1e-9f);
            for (int i = 0; i < n; i++) { if (_load[i] == Vector3.zero) continue; float t = Vector3.Dot(p[i] - p[_a], c) / l2; onA -= _load[i] * (1f - t); onB -= _load[i] * t; if (t > 0f && t < 1f) { Vector3 m = Vector3.Cross(c, _load[i]) * (t * (1f - t)); endA += m * (1f - t); endB += m * t; } }
            _load[_a] += onA; _load[_b] += onB; if (!_fixA) endA = default; if (!_fixB) endB = default; if (_fixA != _fixB) { endA *= 1.5f; endB *= 1.5f; }
            for (int i = n - 1; i > 0; i--) { F += _load[i]; T += Vector3.Cross(p[i], _load[i]); Vector3 at = 0.5f * (p[i] + p[i - 1]); _moment[i - 1] = T - Vector3.Cross(at, F); if (i <= _b && i > _a) { float t = Vector3.Dot(at - p[_a], c) / l2; _moment[i - 1] += endA * (1f - t) + endB * t; } }
            return;
        }
        if (_a >= 0 || _b >= 0)
        {   // fixed at one place: bends both ways from there
            for (int i = n - 1; i > _root; i--) { F += _load[i]; T += Vector3.Cross(p[i], _load[i]); _moment[i - 1] = T - Vector3.Cross(0.5f * (p[i] + p[i - 1]), F); } F = T = default; for (int i = 0; i < _root; i++) { F += _load[i]; T += Vector3.Cross(p[i], _load[i]); _moment[i] = Vector3.Cross(0.5f * (p[i] + p[i + 1]), F) - T; }
            return;
        }
        // in the air: its own weight holds against it
        Vector3 mid = Centre(), sum = default, L = default; float J = 0f; for (int i = 0; i < n; i++) { sum += _load[i]; L += Vector3.Cross(p[i] - mid, _load[i]); J += (p[i] - mid).sqrMagnitude * Part(i); } Vector3 spin = L / Mathf.Max(J, 1e-9f); for (int i = 0; i < n; i++) _load[i] -= (sum + Vector3.Cross(spin, p[i] - mid)) * Part(i);
        for (int i = n - 1; i > 0; i--) { F += _load[i]; T += Vector3.Cross(p[i], _load[i]); _moment[i - 1] = T - Vector3.Cross(0.5f * (p[i] + p[i - 1]), F); }
    }
    float Strong(int i) => stuff.Holds(strain[i]) * (soft == null ? 1f : Mathf.Max(0.5f * (soft[i] + soft[i + 1]), 0.003f));
    // How much of what this piece can stand its load is; y, z: the way it turns then, unit, in its own axes.
    float Share(int i, out float y, out float z)
    {
        Vector3 m = BreakMath.Back(q[i]) * _moment[i]; float s = Strong(i); y = m.y / (s * _zy); z = m.z / (s * _zz); float r = Mathf.Sqrt(y * y + z * z); if (r > 1e-12f) { y /= _zy; z /= _zz; float l = Mathf.Sqrt(y * y + z * z); y /= l; z /= l; } return r;
    }
    float Work(int i, float y, float z) => Strong(i) * Mathf.Sqrt(y * y * _zy * _zy + z * z * _zz * _zz);      // J a rad
    float Most(out int at) { float r = 0f; at = 0; for (int i = 0; i < n - 1; i++) { _over[i] = Share(i, out _, out _); if (_over[i] > r) { r = _over[i]; at = i; } } return r; }
    // Turns the most loaded pieces by `turn` rad in all. The J it took.
    float Give(float most, float turn)
    {
        float sum = 0f, J = 0f; for (int i = 0; i < n - 1; i++) { _over[i] = Mathf.Max(0f, _over[i] / most - 0.97f); sum += _over[i]; } if (sum <= 0f) return 0f;
        for (int i = 0; i < n - 1; i++)
        {
            if (_over[i] <= 0f) continue; Share(i, out float y, out float z); float d = turn * _over[i] / sum; J += d * Work(i, y, z); _ky[i] += y * d / step; _kz[i] += z * d / step; turned[i] += d; strain[i] += d / step * 0.5f * (Mathf.Abs(y) * wide + Mathf.Abs(z) * high); worst = Mathf.Max(worst, strain[i] / Mathf.Max(stuff.bends, 1e-3f));
        }
        Shape(_root); Settle(); return J;
    }
    bool Down(Vector3 way) { for (int i = 0; i < n; i++) if (!fast[i] && Vector3.Dot(p[i] - _was[i], way) > Mathf.Max(gap[i], Touch)) return true; return false; }

    // A blow. The rad it has bent in all; 0: it only sprang.
    public float Blow(in MetalHit h) { int at = Nearest(h.at); if (at == 0) at = 1; if (at == n - 1) at = n - 2; bool held = Holds(at); return Take(h.way, at, h.energy * (held ? 0.8f : 0.3f * mass / Mathf.Max(mass + h.mass, 1e-3f))); }        // held, nearly all of it goes into bending; in the air it mostly flies off
    float Take(Vector3 way, int hit, float J)
    {
        if (Held(hit)) return 0f; Array.Copy(p, _was, n); float bent = 0f;
        for (int t = 0; t < 300 && J > 0f; t++)
        {
            Array.Clear(_load, 0, n); _load[hit] = way; Moments(); float most = Most(out int weak); if (!(most > 0f)) break; if (t == 0 && (J -= Springs(most)) <= 0f) break;       // so much it takes without staying bent
            Share(weak, out float y, out float z); float turn = Mathf.Min(0.02f, J / Work(weak, y, z)); J -= Mathf.Max(Give(most, turn), 1e-4f); bent += turn; if (Down(way)) break;
        }
        return bent;
    }
    // M^2 / 2EI along the bar when the weakest place is just about to give.
    float Springs(float most) { float sum = 0f; for (int i = 0; i < n - 1; i++) { Vector3 m = BreakMath.Back(q[i]) * _moment[i] / most; sum += (m.y * m.y / _iy + m.z * m.z / _iz) * step; } return sum / (2e9f * stuff.stiff); }

    // The free node farthest from a hold.
    int Middle() { int free = -1; float far = 0f; for (int i = 0; i < n; i++) { if (Held(i)) continue; float a = 1e3f, b = 1e3f; for (int k = i; k >= 0; k--) if (Held(k)) { a = i - k; break; } for (int k = i; k < n; k++) if (Held(k)) { b = k - i; break; } if (Mathf.Min(a, b) > far) { far = Mathf.Min(a, b); free = i; } } return free; }
    // A blast on what is held: N s a square metre start it moving, the bending has to stop it.
    public float Blast(Vector3 way, float push)
    {
        int mid = Middle(); if (mid < 0 || !Holds(mid)) return 0f; float m = mass / (n - 1), J = 0f; for (int i = _a >= 0 ? _a : 0; i <= (_b >= 0 ? _b : n - 1); i++) { if (fast[i]) continue; Vector3 w = BreakMath.Back(q[i]) * way; float I = push * step * (Mathf.Abs(w.y) * wide + Mathf.Abs(w.z) * high); J += I * I / (2f * m); } return Take(way, mid, 0.6f * J);
    }
    // What it carries: its own weight and `more` kg at each node (may be null). Gives at most `most` rad now; 0: it stands.
    public float Weigh(Vector3 down, float[] more, float most)
    {
        int mid = Middle(); if (mid < 0 || !Holds(mid)) return 0f; Array.Copy(p, _was, n); float bent = 0f;
        while (bent < most) { for (int i = 0; i < n; i++) _load[i] = down * (9.81f * (mass * Part(i) + (more != null ? more[i] : 0f))); Moments(); float r = Most(out _); if (!(r > 1f)) break; float turn = Mathf.Min(0.01f, most - bent + 1e-5f); Give(r, turn); bent += turn; if (Down(down)) break; }
        return bent;
    }

    // ---- where it has torn ------------------------------------------------------------------------------------------------------------

    // The piece that has been stretched past what the metal stands, -1: none. Not at the very ends: a crumb is no part.
    public int Torn() { int k = -1; float most = stuff.bends; for (int i = 2; i < n - 3; i++) if (strain[i] > most) { most = strain[i]; k = i; } return k; }
    // One of the two that are left when it parts there; everything stays where it is.
    public MetalBar Rest(int torn, bool low)
    {
        int from = low ? 0 : torn + 1, m = low ? torn + 1 : n - torn - 1; var b = new MetalBar(step * (m - 1), high, wide, wall, round, stuff, m);
        for (int i = 0; i < m; i++) { int k = from + i; b.p[i] = p[k]; b.q[i] = q[k]; b.fast[i] = fast[k]; b.gap[i] = gap[k]; if (i == m - 1) break; b._ky[i] = _ky[k]; b._kz[i] = _kz[k]; b.strain[i] = strain[k]; b.turned[i] = turned[k]; b.worst = Mathf.Max(b.worst, strain[k] / Mathf.Max(stuff.bends, 1e-3f)); } return b;
    }
    public bool Fast { get { foreach (bool f in fast) if (f) return true; return false; } }

    // ---- for the skin and the colliders ------------------------------------------------------------------------------------------

    // Where a point of the straight bar is now, and how it is turned.
    public void At(Vector3 rest, out Vector3 at, out Quaternion turn)
    {
        float f = Mathf.Clamp(rest.x / step + 0.5f * (n - 1), 0f, n - 1); int i = Mathf.Min((int)f, n - 2); float t = f - i, y = rest.y, z = rest.z; Quaternion a = q[i], b = q[i + 1]; if (a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w < 0f) b = new Quaternion(-b.x, -b.y, -b.z, -b.w); turn = ItemMath.Unit(new Quaternion(a.x + (b.x - a.x) * t, a.y + (b.y - a.y) * t, a.z + (b.z - a.z) * t, a.w + (b.w - a.w) * t));
        if (wall > 0f)
        {   // a pipe goes flat where it is bent
            float ky = _ky[i], kz = _kz[i], l = Mathf.Sqrt(ky * ky + kz * kz); if (l > 1e-4f) { float flat = Mathf.Min(0.5f, 0.06f * strain[i] * high / wall), bend = (y * kz - z * ky) / l, side = (y * ky + z * kz) / l; bend *= -flat; side *= 0.4f * flat; y += (bend * kz + side * ky) / l; z += (side * kz - bend * ky) / l; }
        }
        Vector3 ta = a * new Vector3(step, 0f, 0f), tb = b * new Vector3(step, 0f, 0f); float t2 = t * t, t3 = t2 * t; at = p[i] + (p[i + 1] - p[i]) * (3f * t2 - 2f * t3) + ta * (t3 - 2f * t2 + t) + tb * (t3 - t2) + turn * new Vector3(rest.x - (f - 0.5f * (n - 1)) * step, y, z);
    }
    // The fewest straight pieces that stay within `off` m of it: their first nodes, and the last node after them. How many.
    public int Straights(int[] first, float off)
    {
        int count = 0, a = 0; while (a < n - 1 && count < first.Length - 1) { int b = n - 1; if (count < first.Length - 2) for (; b > a + 1; b--) { Vector3 c = (p[b] - p[a]).normalized; bool ok = true; for (int i = a + 1; i < b && ok; i++) { Vector3 e = p[i] - p[a]; ok = (e - c * Vector3.Dot(e, c)).sqrMagnitude < off * off; } if (ok) break; } first[count++] = a; a = b; } first[count] = n - 1; return count;
    }
}
