using System;
using System.Threading;
using UnityEngine;

// A square of the world with its svaberg worked out: heights, soil and a picture to lay over it. Any thread; what it gives depends on the place only
public sealed class SvabergPatch
{
    public readonly int n; public readonly float cell; public readonly double x, z; public readonly float[] height; public readonly Svaberg.Shape[] shape; public float Most { get; private set; }       // Most: how washed the most washed spot is
    readonly float _site; readonly int _m; readonly Svaberg.Place[] _places; readonly Vector3[] _ground; readonly SiteModel _sites;

    // detail: the land's height where there is no svaberg; ground: the colour of a place that is neither svaberg nor shore
    public SvabergPatch(SiteModel sites, Func<double, double, float> detail, Func<SiteConditions, Color32> ground, double x, double z, float size, float cell, float site = 4f)      // site: m between the places looked at
    {
        _site = site; _sites = sites; this.x = x; this.z = z; this.cell = cell; n = Mathf.RoundToInt(size / cell) + 1; _m = Mathf.CeilToInt(size / _site) + 1; _places = new Svaberg.Place[_m * _m]; _ground = new Vector3[_m * _m]; height = new float[n * n]; shape = new Svaberg.Shape[n * n];
        Rows(_m, j => { for (int i = 0; i < _m; i++) { var s = sites.At(x + i * _site, z + j * _site); var g = ground(s); _ground[j * _m + i] = new Vector3(g.r, g.g, g.b) / 255f; _places[j * _m + i] = new Svaberg.Place { height = s.height, degrees = s.degrees, hollow = s.hollow, washed = s.raised.washed, clay = s.raised.clay, spacing = sites.p.crackSpacing, ice = s.raised.ice }; } });
        foreach (var p in _places) Most = Mathf.Max(Most, p.washed);
        Rows(n, j => { for (int i = 0; i < n; i++) { double a = x + i * cell, b = z + j * cell; var p = At(a, b); int k = j * n + i; shape[k] = Svaberg.At(a, b, p); float land = p.washed < 1f ? Mathf.Lerp(detail(a, b), p.height, p.washed) : p.height; height[k] = land + shape[k].surface; } });
    }

    public Svaberg.Place At(double a, double b)
    {
        float u = Mathf.Clamp((float)(a - x) / _site, 0f, _m - 1f), v = Mathf.Clamp((float)(b - z) / _site, 0f, _m - 1f); int i = Mathf.Min((int)u, _m - 2), j = Mathf.Min((int)v, _m - 2), k = j * _m + i; u -= i; v -= j; return Mix(Mix(_places[k], _places[k + 1], u), Mix(_places[k + _m], _places[k + _m + 1], u), v);
    }
    internal static Svaberg.Place Mix(in Svaberg.Place a, in Svaberg.Place b, float t) => new Svaberg.Place { height = Mathf.Lerp(a.height, b.height, t), degrees = Mathf.Lerp(a.degrees, b.degrees, t), hollow = Mathf.Lerp(a.hollow, b.hollow, t), washed = Mathf.Lerp(a.washed, b.washed, t), clay = Mathf.Lerp(a.clay, b.clay, t), spacing = a.spacing, ice = a.ice };

    public float Height(double a, double b) => On(a, b, out _, out _);
    float On(double a, double b, out float dx, out float dz)
    {
        float u = Mathf.Clamp((float)(a - x) / cell, 0f, n - 1f), v = Mathf.Clamp((float)(b - z) / cell, 0f, n - 1f); int i = Mathf.Min((int)u, n - 2), j = Mathf.Min((int)v, n - 2), k = j * n + i; u -= i; v -= j; float h00 = height[k], h10 = height[k + 1], h01 = height[k + n], h11 = height[k + n + 1]; dx = Mathf.Lerp(h10 - h00, h11 - h01, v) / cell; dz = Mathf.Lerp(h01 - h00, h11 - h10, u) / cell; return Mathf.Lerp(Mathf.Lerp(h00, h10, u), Mathf.Lerp(h01, h11, u), v);
    }

    Vector3 Ground(double a, double b)
    {
        float u = Mathf.Clamp((float)(a - x) / _site, 0f, _m - 1f), v = Mathf.Clamp((float)(b - z) / _site, 0f, _m - 1f); int i = Mathf.Min((int)u, _m - 2), j = Mathf.Min((int)v, _m - 2), k = j * _m + i; u -= i; v -= j; return Vector3.Lerp(Vector3.Lerp(_ground[k], _ground[k + 1], u), Vector3.Lerp(_ground[k + _m], _ground[k + _m + 1], u), v);
    }

    // A picture of size * size over it
    public Color32[] Picture(int size)
    {
        var o = new Color32[size * size]; double step = (n - 1) * cell / size; Rows(size, j =>
        {
            for (int i = 0; i < size; i++)
            {
                double a = x + (i + 0.5) * step, b = z + (j + 0.5) * step; var p = At(a, b); var c = Vector3.zero; float h = On(a, b, out float dx, out float dz), up = 1f / Mathf.Sqrt(1f + dx * dx + dz * dz); if (p.washed > 0f) c = Svaberg.Colour(a, b, Svaberg.At(a, b, p), p.ice, h, up);
                if (p.washed < 1f) { var q = Ground(a, b); if (_sites.world.shores != null) q = Shores.Colour(a, b, _sites.world.ShoreAt(a, b), h, up, q); c = Vector3.Lerp(q, c, p.washed); } o[j * size + i] = new Color32(B(c.x), B(c.y), B(c.z), 255);
            }
        }); return o;
    }
    static byte B(float v) => (byte)(255f * Mathf.Clamp01(v) + 0.5f);

    // Rows on a few threads of their own (Task workers have crashed the Editor)
    internal static void Rows(int count, Action<int> row)
    {
        int next = -1; Exception wrong = null; var t = new Thread[Mathf.Clamp(Environment.ProcessorCount / 2, 1, 6)]; for (int i = 0; i < t.Length; i++) { t[i] = new Thread(() => { try { int j; while ((j = Interlocked.Increment(ref next)) < count) row(j); } catch (Exception e) { wrong = e; } }) { IsBackground = true, Name = "Svaberg" }; t[i].Start(); }
        foreach (var k in t) k.Join(); if (wrong != null) throw new Exception("svaberg: " + wrong.Message, wrong);
    }
}
