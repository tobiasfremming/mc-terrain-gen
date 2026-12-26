using System;
using UnityEngine;

// What grows low at a place: how much of the ground is covered, and by which kinds. All of it depends on the place and the seed only. SITE.md, "Grass"
public struct GrassMix { public float cover; public int a, b, c, d; public Vector4 shares; public int Kind(int i) => i == 0 ? a : i == 1 ? b : i == 2 ? c : d; }

[Serializable] public class GrassParams
{
    [Min(1)] public uint seed = 1;
    [Range(8f, 200f), Tooltip("Metres across a field that one kind leads.")] public float fieldSize = 45f;
    [Range(0.02f, 1f), Tooltip("How wide the border between two fields is, as a part of a field.")] public float border = 0.18f;
    [Range(0.5f, 3f), Tooltip("How much one kind leads: low is a mixture everywhere.")] public float leading = 1.5f;
    [Tooltip("Soil moisture where the first tufts come, and where the ground is covered.")] public Vector2 moisture = new Vector2(0.05f, 0.4f);
    [Min(0.3f), Tooltip("Metres across a tuft or a bare patch where it does not cover.")] public float patch = 1.6f;
    public GrassParams Copy() => (GrassParams)MemberwiseClone();
}

public sealed class GrassSolver
{
    readonly PlantKind[] _k; readonly GrassParams _p;
    public GrassSolver(PlantKind[] kinds, GrassParams p) { _k = kinds; _p = p; }
    uint H(long x, long z, uint what) => TerrainNoise.Hash(unchecked((uint)x), unchecked((uint)z), _p.seed * 1597u + what);
    static float U(uint h) => ((h >> 8) + 0.5f) * (1f / 16777216f);

    // shade: 0 in the open .. 1, from the trees and shrubs over it. calm: 1 in the open, less behind trees
    public GrassMix At(double x, double z, in SiteConditions s, float shade, float calm = 1f)
    {
        var m = new GrassMix { a = -1, b = -1, c = -1, d = -1 }; if (s.water && s.salt > 0.5f) return m; var here = s; here.wind.strong *= calm;
        // the fields round it, the nearest most: borders are soft
        double c = _p.fieldSize, wx = x + c * 0.35 * Wave(x, z, c * 0.8, 1u), wz = z + c * 0.35 * Wave(x, z, c * 0.8, 2u); long cx = (long)Math.Floor(wx / c), cz = (long)Math.Floor(wz / c); Span<float> near = stackalloc float[9]; float least = 1e9f, all = 0f;
        for (int i = 0; i < 9; i++) { long ix = cx + i % 3 - 1, iz = cz + i / 3 - 1; double dx = (ix + 0.15 + 0.7 * U(H(ix, iz, 3u))) * c - wx, dz = (iz + 0.15 + 0.7 * U(H(ix, iz, 4u))) * c - wz; near[i] = (float)(Math.Sqrt(dx * dx + dz * dz) / c); least = Mathf.Min(least, near[i]); }
        for (int i = 0; i < 9; i++) all += near[i] = Mathf.Exp(-(near[i] - least) / Mathf.Max(0.01f, 0.5f * _p.border));
        float best = 0f, sum = 0f; Span<float> fit = stackalloc float[_k.Length], share = stackalloc float[_k.Length], own = stackalloc float[_k.Length];
        for (int k = 0; k < _k.Length; k++) { float f = PlantFit.Of(_k[k].asks, _k[k].wind, here, out _) * (1f - SiteRules.Smooth(_k[k].form.stands, _k[k].form.stands + 0.45f, shade)); if (f < PlantFit.kGrows) f = 0f; best = Mathf.Max(best, f); fit[k] = f * f * _k[k].leads; share[k] = 0f; }
        if (best <= 0f) return m;
        for (int i = 0; i < 9; i++)      // the mixture of each field by itself, then blended
        {
            if (near[i] < 0.004f * all) continue; float whole = 0f; for (int k = 0; k < _k.Length; k++) whole += own[k] = fit[k] <= 0f ? 0f : fit[k] * Mathf.Pow(-1f / Mathf.Log(U(H(cx + i % 3 - 1, cz + i / 3 - 1, 100u + (uint)k))), _p.leading);
            if (whole > 0f) for (int k = 0; k < _k.Length; k++) share[k] += near[i] / all * own[k] / whole;
        }
        for (int k = 0; k < _k.Length; k++) if (share[k] > 0f) Put(ref m, k, share[k]);
        for (int i = 0; i < 4; i++) sum += m.shares[i]; if (sum <= 0f) return m; m.shares /= sum;
        m.cover = SiteRules.Smooth(_p.moisture.x, _p.moisture.y, s.moisture) * SiteRules.Smooth(PlantFit.kGrows, 0.45f, best); return m;
    }
    static void Put(ref GrassMix m, int k, float w)
    {
        if (w > m.shares.x) { m.d = m.c; m.c = m.b; m.b = m.a; m.a = k; m.shares = new Vector4(w, m.shares.x, m.shares.y, m.shares.z); } else if (w > m.shares.y) { m.d = m.c; m.c = m.b; m.b = k; m.shares = new Vector4(m.shares.x, w, m.shares.y, m.shares.z); }
        else if (w > m.shares.z) { m.d = m.c; m.c = k; m.shares = new Vector4(m.shares.x, m.shares.y, w, m.shares.z); } else if (w > m.shares.w) { m.d = k; m.shares.w = w; }
    }

    // The kind on this very spot, -1 for bare ground: tufts where the cover is not full, and each kind in small clumps
    public int On(double x, double z, in GrassMix m)
    {
        if (m.a < 0 || m.cover <= 0.01f || Even(Wave(x, z, _p.patch, 11u)) > m.cover * 1.02f) return -1; float u = Even(Wave(x, z, 1.1 * _p.patch, 12u)); for (int i = 0; i < 3; i++) { u -= m.shares[i]; if (u <= 0f) return m.Kind(i); } return m.d >= 0 ? m.d : m.a;
    }
    // Two sizes of value noise, about normal: -1..1. Even makes every value as likely, so that a cover of 0.3 covers 0.3
    float Wave(double x, double z, double size, uint what) => 0.65f * Value(x / size, z / size, what * 7u + 20u) + 0.35f * Value(x * 2.3 / size + 17.3, z * 2.3 / size - 9.1, what * 7u + 21u);
    float Value(double x, double z, uint what)
    {
        long i = (long)Math.Floor(x), j = (long)Math.Floor(z); float u = (float)(x - i), v = (float)(z - j); u = u * u * (3f - 2f * u); v = v * v * (3f - 2f * v); return 2f * Mathf.Lerp(Mathf.Lerp(U(H(i, j, what)), U(H(i + 1, j, what)), u), Mathf.Lerp(U(H(i, j + 1, what)), U(H(i + 1, j + 1, what)), u), v) - 1f;
    }
    static float Even(float w) => 1f / (1f + Mathf.Exp(-w * 5.9f));
}
