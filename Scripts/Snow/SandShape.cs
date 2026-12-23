using System;
using UnityEngine;

// What a print does to the sand round it. How it looks stands in Shaders/Snow/SandField.hlsl; here only as much of it, without its grain, as it takes to find out how high the wall
// round it has to be so that what has been pushed away lies there again: sand is not porous. The heights that takes are kept in a coarse map of its own. Main thread, no garbage.
public sealed class SandShape
{
    public const float Cell = 1f / 24f;     // m
    public const float Lowest = -0.055f, Highest = 0.05f;       // m: the eye looks for the sand between 6 below and 5.5 above the ground
    const int Tile = 32, Slots = 32, Most = 32, Fine = 28;       // cells a side; 32 x 32 of them; at most, a side, a print is worked out on; and across a paw

    readonly float[] _height = new float[Slots * Slots * Tile * Tile], _dug = new float[Slots * Slots * Tile * Tile];
    readonly Vector2Int[] _place = new Vector2Int[Slots * Slots]; readonly double[] _when = new double[Slots * Slots]; readonly bool[] _has = new bool[Slots * Slots];
    readonly float[] _h = new float[Most * Most], _w = new float[Most * Most], _s = new float[Most * Most], _cut = new float[Most * Most], _heap = new float[Most * Most], _k = new float[Most * Most]; readonly int[] _of = new int[Most * Most];
    struct Known { public int key; public float wall; }
    readonly Known[] _paws = new Known[256];

    public struct Print
    {
        public Vector2 at, along; public float radius;      // m; along as SnowPrint has it, of what is dragged the way since the last one
        public SnowShape shape; public int side, toes;
        public float wet, sink;         // 0..1; how deep it goes: a foot from where the sand is now, what is dragged from the ground as it lay
        public float bottom, wall, round;       // what comes out: its lowest place and the ground round it as it was, over the ground as it lay; how high its wall is
    }

    public static float Slope(float wet) => Mathf.Lerp(0.62f, 1.15f, wet);
    static float Broad(float wet) => Mathf.Lerp(0.13f, 0.10f, wet);
    static float Edge(float wet) => Mathf.Lerp(0.014f, 0.009f, wet);
    static float Step(float a, float b, float x) { x = (x - a) / (b - a); if (x <= 0f) return 0f; if (x >= 1f) return 1f; return x * x * (3f - 2f * x); }
    static float Min(float a, float b, float k) { float h = k - Math.Abs(a - b); return h <= 0f ? Math.Min(a, b) : Math.Min(a, b) - 0.25f * h * h / k; }
    static float Root(float x) => (float)Math.Sqrt(x);
    static float Cone(float x, float y, float ax, float ay, float ar, float bx, float by, float br)
    {
        float dx = bx - ax, dy = by - ay, t = ((x - ax) * dx + (y - ay) * dy) / (dx * dx + dy * dy); t = t < 0f ? 0f : t > 1f ? 1f : t;
        float ex = x - ax - dx * t, ey = y - ay - dy * t; return Root(ex * ex + ey * ey) - ar - (br - ar) * t;
    }
    static float Boot(float x, float y, float size)
    {
        x /= size; y /= size;
        return Min(Min(Cone(x, y, -0.103f, 0f, 0.036f, -0.084f, 0f, 0.036f), Cone(x, y, -0.022f, 0.005f, 0.030f, 0.055f, 0.006f, 0.047f), 0.03f), Cone(x, y, 0.055f, 0.006f, 0.047f, 0.106f, -0.006f, 0.034f), 0.02f) * size;
    }

    // SandPrint of SandField.hlsl with every noise at its middle. h: shaken already when it comes out; the new height is then Min(h + heap * wall, cut, k)
    static void At(in Print p, float x, float y, float len, float wayX, float wayY, ref float h, float dug, out float cut, out float heap, out float k)
    {
        float lx = x * wayX + y * wayY, ly = (x * wayY - y * wayX) * p.side, r = p.radius, s = Math.Max(p.round - p.bottom, 0f), wide = Broad(p.wet), steep = 0.81f * Slope(p.wet), d;
        if (p.shape == SnowShape.Drag)
        {
            float along = 1f - Math.Abs(lx) / Math.Max(len, 1e-3f), side = Math.Abs(ly), u = side / r; d = side - r; heap = 0f; cut = 1f; k = 0.0008f;
            if (along <= 0f) return;
            cut = p.round - s * (1f - Math.Min(u * u, 1f)) + Math.Max(d, 0f) * steep;
            float t = d / (Math.Min(wide, 3f * r) * 1.25f); heap = Step(-0.30f, 0.28f, t) * (1f - Step(0.15f, 1.15f, t)) * along; return;
        }
        float away = Root(lx * lx + ly * ly), dx = away > 1e-4f ? lx / away : 0f, dy = away > 1e-4f ? ly / away : 0f, more;
        if (p.shape == SnowShape.Paw)
        {
            float px = 1.25f * lx + 0.30f * r, e = Root(px * px + ly * ly) - 0.52f * r; d = e; int n = Math.Min(p.toes, 6);
            cut = 0.25f * s * Mathf.Clamp01(1f + e / (0.5f * r)) + Math.Max(e, 0f) * steep;
            for (int i = 0; i < n; i++)
            {
                float a = (n > 1 ? i / (n - 1f) - 0.5f : 0f) * 1.9f, qx = r * (float)Math.Cos(a), qy = r * (float)Math.Sin(a);
                float toe = Cone(lx, ly, 0.72f * qx, 0.72f * qy, 0.15f * r, 1.25f * qx, 1.25f * qy, 0.12f * r), claw = Cone(lx, ly, 1.42f * qx, 1.42f * qy, 0.07f * r, 1.75f * qx, 1.75f * qy, 0.03f * r);
                cut = Math.Min(cut, Math.Min(0.50f * s + Math.Max(toe, 0f) * steep, 0.62f * s + Math.Max(claw, 0f) * steep)); d = Math.Min(d, Math.Min(toe, claw));
            }
            cut += p.bottom; more = 1f - Step(-0.8f, 0.35f, dx) + 0.12f; wide *= 0.55f; float o = lx + 0.3f * r; d = Math.Max(d, Root(o * o + ly * ly) - 0.62f * r);
        }
        else
        {
            bool boot = p.shape == SnowShape.Boot; float c = lx - Mathf.Clamp(lx, -len, len);
            d = Root(c * c + ly * ly) - r; if (boot) d = d > 0.05f ? d + 0.009f : Boot(lx, ly, (len + r) / 0.14f);      // from further off it is as good as round
            float inside = Mathf.Clamp01(1f + d / Mathf.Clamp(r, 0.01f, 0.07f)); cut = p.bottom + s * (boot ? 0.18f : 0.45f) * inside * inside + Math.Max(d, 0f) * steep;
            if (boot) cut += 0.22f * s * Step(-0.07f, -0.045f, lx) * (1f - Step(-0.025f, 0f, lx)) - 0.10f * s * Step(0.03f, 0.11f, lx);
            more = boot ? 1f - 0.35f * dx + 0.30f * dy : 1f - 0.35f * dx;
        }
        h += (p.round - h) * 0.45f * (1f - Step(0f, 0.16f, d)) * dug;
        float v = (d - 0.6f * s / steep) / wide; heap = Step(-0.35f, 0.22f, v) * (1f - Step(0.10f, 1.25f, v)) * Math.Max(more, 0f); k = Math.Min(Edge(p.wet), 0.25f * s + 0.001f);
    }
    static float Far(in Print p, float len) => p.shape == SnowShape.Paw ? 1.9f * p.radius + 0.10f : p.shape == SnowShape.Drag ? len + 0.02f : len + p.radius + 0.24f;
    static float FarSide(in Print p, float len) => p.shape == SnowShape.Drag ? p.radius + 1.45f * Math.Min(Broad(p.wet), 3f * p.radius) : Far(p, len);

    // Finds bottom, wall and round, and presses it into the map here. keep: how much of what is pushed away lies there again. False: the sand is that deep there already.
    // fill: SnowPrints.Fill, wears: how fast the place wears
    public bool Press(ref Print p, float keep, double fill, float wears)
    {
        float len = p.along.magnitude, wayX = len > 1e-4f ? p.along.x / len : 0f, wayY = len > 1e-4f ? p.along.y / len : 1f; bool drag = p.shape == SnowShape.Drag;
        float reach = drag ? Math.Max(Far(p, len), FarSide(p, len)) : Far(p, len); int step = Math.Max(1, Mathf.CeilToInt((2f * reach / Cell + 2f) / 28f));
        float cell = step * Cell; int x0 = Mathf.FloorToInt((p.at.x - reach) / cell), z0 = Mathf.FloorToInt((p.at.y - reach) / cell), n = Math.Min(Most, Mathf.FloorToInt((p.at.x + reach) / cell) - x0 + 1), m = Math.Min(Most, Mathf.FloorToInt((p.at.y + reach) / cell) - z0 + 1);
        double ox = ((double)x0 + 0.5) * cell - p.at.x, oz = ((double)z0 + 0.5) * cell - p.at.y;
        Read(x0, z0, n, m, step, fill, wears);

        // how the sand lies under it, and just round it
        float under = 0f, ring = 0f, dug = 0f, best = 1e9f, nearest = 0f; int a = 0, b = 0, c = 0;
        for (int j = 0, i = 0; j < m; j++) for (int e = 0; e < n; e++, i++)
        {
            float x = (float)ox + e * cell, y = (float)oz + j * cell, t = Mathf.Clamp(x * wayX + y * wayY, -len, len), d = Root((x - t * wayX) * (x - t * wayX) + (y - t * wayY) * (y - t * wayY)) - p.radius;
            if (d < best) { best = d; nearest = _h[i]; }
            if (d < 0f) { under += _h[i]; a++; } else if (d < 0.05f) { ring += _h[i]; b++; }
            if (d < 0.05f) { dug += _w[i]; c++; }
        }
        under = a > 0 ? under / a : nearest; dug = c > 0 ? dug / c : 0f; keep += (0.98f - keep) * dug;
        p.bottom = Math.Max(drag ? -p.sink : under - p.sink, Lowest);
        if (p.bottom >= under - 0.001f && !(drag && p.bottom < nearest - 0.001f)) return false;
        p.round = Math.Max(b > 0 ? ring / b : under, p.bottom);
        if (drag) p.round = Math.Max(p.round, 0f);

        // what it does to each place, once; beyond the last grain of its wall nothing
        int active = 0; float gone = 0f, beyond = (drag ? 0f : 0.75f * (p.round - p.bottom) / Slope(p.wet)) + 1.25f * Broad(p.wet) + 0.005f;
        for (int j = 0, i = 0; j < m; j++) for (int e = 0; e < n; e++, i++)
        {
            float x = (float)ox + e * cell, y = (float)oz + j * cell, l = x * wayX + y * wayY, q = x * wayY - y * wayX, t = l < -len ? l + len : l > len ? l - len : 0f; if (t * t + q * q > (p.radius + beyond) * (p.radius + beyond) && p.shape != SnowShape.Paw) continue;
            float h = _h[i]; At(p, x, y, len, wayX, wayY, ref h, _w[i], out float cut, out float heap, out float k);
            if (heap <= 0f && h + k < cut && h == _h[i]) continue;
            gone += _h[i] - Min(h, cut, k); _of[active] = i; _s[active] = h - _h[i]; _cut[active] = cut - _h[i]; _heap[active] = heap; _k[active++] = k;
        }
        if (drag) p.wall = Trail(p, keep, len, wayX, wayY, fill, wears);
        else p.wall = p.shape == SnowShape.Paw ? Paw(p, keep) : Solve(_s, _cut, _heap, _k, active, -(1f - keep) * gone);
        // its grain makes a wall broader and lumpier than it is reckoned here: measured on what the shader lays. And no higher than the eye looks for it
        p.wall = Math.Min(p.wall * (p.shape == SnowShape.Boot ? 0.66f + 0.24f * dug : 0.94f), p.shape == SnowShape.Round ? 0.026f : 0.034f);
        for (int j = 0; j < active; j++)
        {
            int i = _of[j]; float heap = _heap[j] * p.wall; _w[i] = Math.Max(_w[i], Mathf.Clamp01(Math.Max((heap - _cut[j]) / 0.004f, heap / 0.008f)) * (drag ? 0.65f : 1f)); _h[i] += Min(_s[j] + heap, _cut[j], _k[j]);
        }
        Write(x0, z0, n, m, step);
        return true;
    }
    // The wall with which all the places together come to that much. More wall is never less sand, so a chord from either side closes in on it
    static float Solve(float[] s, float[] cut, float[] heap, float[] k, int count, float want)
    {
        float lo = 0f, hi = 0.10f, atLo = Sum(s, cut, heap, k, count, lo) - want, atHi = Sum(s, cut, heap, k, count, 0.03f) - want; if (atLo >= 0f) return 0f;
        if (atHi >= 0f) hi = 0.03f; else { lo = 0.03f; atLo = atHi; atHi = Sum(s, cut, heap, k, count, hi) - want; if (atHi <= 0f) return hi; }
        float at = lo;
        for (int t = 0; t < 4; t++)
        {
            at = lo + (hi - lo) * atLo / (atLo - atHi); float o = Sum(s, cut, heap, k, count, at) - want; if (Math.Abs(o) < 0.004f * Math.Abs(want)) break;
            if (o < 0f) { lo = at; atLo = o; atHi *= 0.6f; } else { hi = at; atHi = o; atLo *= 0.6f; }
        }
        return at;
    }
    static float Sum(float[] s, float[] cut, float[] heap, float[] k, int count, float wall)
    {
        float sum = 0f; for (int i = 0; i < count; i++) { float a = s[i] + heap[i] * wall, b = cut[i], h = k[i] - Math.Abs(a - b), l = a < b ? a : b; sum += h <= 0f ? l : l - 0.25f * h * h / k[i]; }
        return sum;
    }
    readonly float[] _s1 = new float[Most * Most], _cut1 = new float[Most * Most], _heap1 = new float[Most * Most], _k1 = new float[Most * Most];
    // A trail is the same all along: only across it, at its front end, where the ones before have not been yet. Their heaps add up to one.
    float Trail(Print p, float keep, float len, float wayX, float wayY, double fill, float wears)
    {
        const int half = 20; float far = FarSide(p, len), d = far / half, gone = 0f; int count = 0;
        for (int i = -half; i <= half; i++)
        {
            float x = wayX * len + wayY * i * d, y = wayY * len - wayX * i * d, was = HeightAt(p.at.x + x, p.at.y + y, fill, wears), h = was; At(p, i * d * wayY, -i * d * wayX, len, wayX, wayY, ref h, 0f, out float cut, out float heap, out float k);
            gone += was - Min(was, cut, k); _s1[count] = 0f; _cut1[count] = cut - was; _heap1[count] = heap; _k1[count++] = k;
        }
        return Solve(_s1, _cut1, _heap1, _k1, count, -(1f - keep) * gone);
    }
    // Toes are finer than the cells here. A paw is the same every time: worked out once on level sand, finely, for each size and depth.
    float Paw(Print p, float keep)
    {
        float s = p.round - p.bottom; int rq = Mathf.RoundToInt(p.radius * 400f), sq = Mathf.RoundToInt(s * 300f), wq = Mathf.RoundToInt(p.wet * 4f), kq = Mathf.RoundToInt(keep * 40f); if (sq <= 0) return 0f;
        int key = 1 + p.toes + 8 * wq + 64 * kq + 4096 * sq + 262144 * Mathf.Min(rq, 4000); ref var known = ref _paws[(int)((uint)key * 2654435769u >> 24)];
        if (known.key == key) return known.wall;
        p.radius = rq / 400f; p.bottom = -sq / 300f; p.round = 0f; p.wet = wq / 4f; p.side = 1; float reach = Far(p, 0f), d = 2f * reach / Fine, gone = 0f; int count = 0;
        for (int j = 0; j < Fine / 2; j++) for (int i = 0; i < Fine; i++)       // one side is as the other
        {
            float h = 0f; At(p, (j + 0.5f) * d, (i + 0.5f) * d - reach, 0f, 0f, 1f, ref h, 0f, out float cut, out float heap, out float k);
            gone -= Min(0f, cut, k); if (heap <= 0f && cut > k) continue;
            _s1[count] = 0f; _cut1[count] = cut; _heap1[count] = heap; _k1[count++] = k;
        }
        known.key = key; return known.wall = Solve(_s1, _cut1, _heap1, _k1, count, -(1f - keep) * gone);
    }

    // ---- the coarse map: tiles of 1.3 m, the last to be stepped on at 32 x 32 places ----

    static int Slot(int tx, int tz) => (tz & Slots - 1) * Slots + (tx & Slots - 1);
    void Fresh(int slot, int tx, int tz, double fill, float wears)
    {
        int o = slot * Tile * Tile;
        if (!_has[slot] || _place[slot].x != tx || _place[slot].y != tz) { Array.Clear(_height, o, Tile * Tile); Array.Clear(_dug, o, Tile * Tile); _has[slot] = true; _place[slot] = new Vector2Int(tx, tz); }
        else
        {
            float left = Mathf.Exp((float)((_when[slot] - fill) * wears)); if (left > 0.995f) return;
            for (int i = o; i < o + Tile * Tile; i++) { _height[i] *= left; _dug[i] *= left; }
        }
        _when[slot] = fill;
    }
    public float HeightAt(float x, float z, double fill, float wears)
    {
        int cx = Mathf.FloorToInt(x / Cell), cz = Mathf.FloorToInt(z / Cell), tx = cx >> 5, tz = cz >> 5, slot = Slot(tx, tz);
        if (!_has[slot] || _place[slot].x != tx || _place[slot].y != tz) return 0f;
        return _height[slot * Tile * Tile + (cz & Tile - 1) * Tile + (cx & Tile - 1)] * Mathf.Exp((float)((_when[slot] - fill) * wears));
    }
    void Read(int x0, int z0, int n, int m, int step, double fill, float wears)
    {
        for (int tz = z0 * step >> 5; tz <= (z0 + m) * step - 1 >> 5; tz++) for (int tx = x0 * step >> 5; tx <= (x0 + n) * step - 1 >> 5; tx++) Fresh(Slot(tx, tz), tx, tz, fill, wears);
        for (int j = 0, i = 0; j < m; j++) for (int e = 0; e < n; e++, i++)
        {
            int cx = (x0 + e) * step + step / 2, cz = (z0 + j) * step + step / 2, o = Slot(cx >> 5, cz >> 5) * Tile * Tile + (cz & Tile - 1) * Tile + (cx & Tile - 1);
            _h[i] = _height[o]; _w[i] = _dug[o];
        }
    }
    void Write(int x0, int z0, int n, int m, int step)
    {
        for (int j = 0; j < m * step; j++) for (int e = 0; e < n * step; e++)
        {
            int cx = x0 * step + e, cz = z0 * step + j, o = Slot(cx >> 5, cz >> 5) * Tile * Tile + (cz & Tile - 1) * Tile + (cx & Tile - 1), i = j / step * n + e / step;
            _height[o] = _h[i]; _dug[o] = _w[i];
        }
    }
    public void Clear() => Array.Clear(_has, 0, _has.Length);
}
