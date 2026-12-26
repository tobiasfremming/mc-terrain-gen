using System;
using UnityEngine;

// A box of the terrain's voxels, and the ground in it as the chunks show it: straight lines between the voxels. Plain maths, any thread.
public sealed class GemsVoxels
{
    public delegate void Fill(Vector3 origin, int nx, int ny, int nz, float step, float[] into);   // DensityField.SampleGrid: above 0 in rock
    readonly float[] _d; readonly Vector3 _from; readonly int _nx, _ny, _nz; readonly float _step;

    // buffer: used again if it is large enough.
    public GemsVoxels(Fill rock, Vector3 min, Vector3 max, float step, ref float[] buffer)
    {
        _step = step; int x = Mathf.FloorToInt(min.x / step), y = Mathf.FloorToInt(min.y / step), z = Mathf.FloorToInt(min.z / step); _from = new Vector3(x, y, z) * step;
        _nx = Mathf.Max(Mathf.CeilToInt(max.x / step) - x, 1) + 1; _ny = Mathf.Max(Mathf.CeilToInt(max.y / step) - y, 1) + 1; _nz = Mathf.Max(Mathf.CeilToInt(max.z / step) - z, 1) + 1;
        int n = _nx * _ny * _nz; if (buffer == null || buffer.Length < n) buffer = new float[n]; _d = buffer; rock(_from, _nx, _ny, _nz, step, _d);
    }

    struct Column { public int q; public float a, b; }
    Column At(float x, float z)
    {
        x = Mathf.Clamp((x - _from.x) / _step, 0f, _nx - 1f); z = Mathf.Clamp((z - _from.z) / _step, 0f, _nz - 1f); int i = Mathf.Min((int)x, _nx - 2), j = Mathf.Min((int)z, _nz - 2);
        return new Column { q = j * _ny * _nx + i, a = x - i, b = z - j };
    }
    float Value(in Column c, int y)
    {
        int q = c.q + y * _nx, r = q + _ny * _nx; float u = _d[q] + (_d[q + 1] - _d[q]) * c.a, v = _d[r] + (_d[r + 1] - _d[r]) * c.a; return u + (v - u) * c.b;
    }
    public float Sample(Vector3 p)
    {
        var c = At(p.x, p.z); float y = Mathf.Clamp((p.y - _from.y) / _step, 0f, _ny - 1f); int k = Mathf.Min((int)y, _ny - 2); float a = Value(c, k); return a + (Value(c, k + 1) - a) * (y - k);
    }

    // The ground of the storey that `from` stands in: down from there to the first rock, or, inside rock, up out of it.
    public float Floor(float x, float z, float from)
    {
        var c = At(x, z); float y = Mathf.Clamp((from - _from.y) / _step, 0f, _ny - 1f); int k = Mathf.Min((int)y, _ny - 2); float below = Value(c, k), above = Value(c, k + 1);
        if (below + (above - below) * (y - k) > 0f) { while (above > 0f) { if (++k > _ny - 2) return _from.y + (_ny - 1) * _step; below = above; above = Value(c, k + 1); } }
        else while (below <= 0f) { if (--k < 0) return _from.y; above = below; below = Value(c, k); }
        return _from.y + (k + below / Mathf.Max(below - above, 1e-6f)) * _step;
    }
}

// The bed of the water (GemsWater wants one height at each place), read out of terrain that has more than one: in each place the ground of the storey the water lies on.
public sealed class GemsBed
{
    readonly float[] _h; readonly int _n; readonly float _cell; readonly Vector2 _first;

    // storey: a height just over the water at a place, or over where it would be. n: cells a side; as many as the water's own maps have, so that these are read exactly.
    public GemsBed(GemsVoxels.Fill rock, Func<Vector2, float> storey, Vector2 middle, float size, int n, float low, float high, float step, Action<int, Action<int>> rows)
    {
        const int s = 32; _n = n; _cell = size / n; _first = middle - Vector2.one * (0.5f * size - 0.5f * _cell); _h = new float[n * n]; int tiles = (n + s - 1) / s; var buffers = new System.Threading.ThreadLocal<float[]>();
        rows(tiles * tiles, t =>
        {
            int x0 = t % tiles * s, z0 = t / tiles * s, x1 = Mathf.Min(x0 + s, n) - 1, z1 = Mathf.Min(z0 + s, n) - 1; Vector2 a = Middle(x0, z0), b = Middle(x1, z1); var mine = buffers.Value;
            var v = new GemsVoxels(rock, new Vector3(a.x, low, a.y), new Vector3(b.x, high, b.y), step, ref mine); buffers.Value = mine;
            for (int j = z0; j <= z1; j++) for (int i = x0; i <= x1; i++) { var p = Middle(i, j); _h[j * n + i] = v.Floor(p.x, p.y, storey(p)); }
        });
    }
    Vector2 Middle(int i, int j) => _first + new Vector2(i, j) * _cell;

    public float Height(Vector2 p)
    {
        float x = Mathf.Clamp((p.x - _first.x) / _cell, 0f, _n - 1f), z = Mathf.Clamp((p.y - _first.y) / _cell, 0f, _n - 1f); int i = Mathf.Min((int)x, _n - 2), j = Mathf.Min((int)z, _n - 2), q = j * _n + i; x -= i; z -= j;
        return Mathf.Lerp(Mathf.Lerp(_h[q], _h[q + 1], x), Mathf.Lerp(_h[q + _n], _h[q + _n + 1], x), z);
    }
}
