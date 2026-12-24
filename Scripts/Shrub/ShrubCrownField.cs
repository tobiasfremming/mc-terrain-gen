using System;
using System.Collections.Generic;
using LSystems;
using UnityEngine;

// The oak's merged irregular crown (GPU trees plan 2026-12-23 Task 7c; design docs/research/2026-12-23-foliage-redo-design.md
// §3 option B). One metaball field over the whole crown instead of one ellipsoid per pad:
//   f(p) = (sum of Wyvill kernels w (1 - d^2)^3: every pad's ellipsoid at PadShrink x its radii, weight PadWeight, plus a
//           lumpy blob at every volume-twig end) x (1 + noise x n(p)), n = 2 octaves of value noise (2.2 m + 0.9 m cells)
// on a Cell grid; the crown surface is f = Iso. Multiplying the noise in (not adding) gives bumps and sky holes inside the
// crown and never a floater away from the wood. Neighbouring pads closer than about their radius merge into one lobe and
// the outline follows the twig ends. The crown normal is the gradient of f blurred by BlurSigma (on a 2x coarser grid):
// one smooth normal for the whole mass, so lobes still shade but the crown lights as one body; the blurred value is the
// crown depth (AO). Built once per variant (ShrubBuild), managed maths only (the offline harness runs it), seeded.
public sealed class ShrubCrownField
{
    public const float Cell = 0.25f;        // grid step, m
    public const float Iso = 0.3f;          // the crown surface
    public const float BlurSigma = 1.5f;    // m: the crown normal's blur
    public const float PadShrink = 0.8f, PadWeight = 0.9f;
    const float NoiseCellA = 2.2f, NoiseCellB = 0.9f;

    // under (Task 7m, cloudFlatBase): > 0 = the blob's vertical radius below its centre (its local -y) is under x radii.y:
    // a flat underside. 0 = a plain ellipsoid (every older field).
    public struct Blob { public Vector3 centre; public Quaternion rot; public Vector3 radii; public float weight; public float under; }

    Vector3 _lo; int _nx, _ny, _nz; float[] _f;
    Vector3 _blo; int _bx, _by, _bz; float[] _fb;
    readonly List<int> _surface = new List<int>();
    public float BlurMax { get; private set; }
    public float Area { get; private set; }            // the iso surface's area estimate, m^2 (exposed voxel faces / 1.5)
    public int SurfaceVoxels => _surface.Count;

    // mul (Task 7m, cloudLayerGap): the field x mul(p) after the noise (null = none: every older field)
    public static ShrubCrownField Build(List<Blob> blobs, float noise, uint seed, Func<Vector3, float> mul = null)
    {
        var cf = new ShrubCrownField();
        if (blobs == null || blobs.Count == 0) return cf;
        Vector3 lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), hi = -lo;
        foreach (Blob b in blobs) { Vector3 e = Extent(b); lo = Vector3.Min(lo, b.centre - e); hi = Vector3.Max(hi, b.centre + e); }
        lo -= Vector3.one * (2f * Cell); hi += Vector3.one * (2f * Cell);
        cf._lo = lo;
        cf._nx = Mathf.Max(2, Mathf.CeilToInt((hi.x - lo.x) / Cell) + 1);
        cf._ny = Mathf.Max(2, Mathf.CeilToInt((hi.y - lo.y) / Cell) + 1);
        cf._nz = Mathf.Max(2, Mathf.CeilToInt((hi.z - lo.z) / Cell) + 1);
        int nx = cf._nx, ny = cf._ny, nz = cf._nz;
        var f = cf._f = new float[nx * ny * nz];
        foreach (Blob b in blobs)
        {
            Vector3 e = Extent(b);
            int x0 = Mathf.Max(0, Mathf.FloorToInt((b.centre.x - e.x - lo.x) / Cell)), x1 = Mathf.Min(nx - 1, Mathf.CeilToInt((b.centre.x + e.x - lo.x) / Cell));
            int y0 = Mathf.Max(0, Mathf.FloorToInt((b.centre.y - e.y - lo.y) / Cell)), y1 = Mathf.Min(ny - 1, Mathf.CeilToInt((b.centre.y + e.y - lo.y) / Cell));
            int z0 = Mathf.Max(0, Mathf.FloorToInt((b.centre.z - e.z - lo.z) / Cell)), z1 = Mathf.Min(nz - 1, Mathf.CeilToInt((b.centre.z + e.z - lo.z) / Cell));
            Quaternion inv = new Quaternion(-b.rot.x, -b.rot.y, -b.rot.z, b.rot.w);
            Vector3 ir = new Vector3(1f / Mathf.Max(b.radii.x, 1e-3f), 1f / Mathf.Max(b.radii.y, 1e-3f), 1f / Mathf.Max(b.radii.z, 1e-3f));
            float irDown = b.under > 0f ? ir.y / Mathf.Max(b.under, 0.05f) : ir.y;
            for (int z = z0; z <= z1; z++)
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        Vector3 p = lo + new Vector3(x, y, z) * Cell;
                        Vector3 l = inv * (p - b.centre);
                        float iy = l.y < 0f ? irDown : ir.y;
                        float d2 = l.x * l.x * ir.x * ir.x + l.y * l.y * iy * iy + l.z * l.z * ir.z * ir.z;
                        if (d2 >= 1f) continue;
                        float k = 1f - d2;
                        f[(z * ny + y) * nx + x] += b.weight * k * k * k;
                    }
        }
        // the noise, multiplied in (bumps and holes; nothing appears where the kernels are zero)
        if (noise > 0f)
        {
            uint sa = ShrubCore.Hash(seed, 0xC20A1u), sb = ShrubCore.Hash(seed, 0xC20B2u);
            for (int z = 0; z < nz; z++)
                for (int y = 0; y < ny; y++)
                    for (int x = 0; x < nx; x++)
                    {
                        int i = (z * ny + y) * nx + x;
                        if (f[i] <= 0f) continue;
                        Vector3 p = lo + new Vector3(x, y, z) * Cell;
                        float n = 0.7f * ValueNoise(p / NoiseCellA, sa) + 0.3f * ValueNoise(p / NoiseCellB, sb);
                        f[i] *= Mathf.Max(0f, 1f + noise * n);
                    }
        }
        if (mul != null)
            for (int z = 0; z < nz; z++)
                for (int y = 0; y < ny; y++)
                    for (int x = 0; x < nx; x++)
                    {
                        int i = (z * ny + y) * nx + x;
                        if (f[i] <= 0f) continue;
                        f[i] *= Mathf.Max(0f, mul(lo + new Vector3(x, y, z) * Cell));
                    }
        cf.FindSurface();
        cf.BuildBlur();
        return cf;
    }

    // Task 7m (cloudLayerGap): horizontal sky gaps through a crown spanning heights lo..hi, about `gap` metres apart (the
    // first 0.5-1 gap above lo, then x0.75-1.25 each), seeded. A gap's top is a plane (tilted up to 6 deg toward a seeded
    // azimuth): the mass above it gets a flat underside. Its bottom hangs 0.35 x gap lower, minus billows (value noise,
    // 1.8 m cells, up to 0.25 x gap) so the mass below keeps a lumpy top. A gap is open only where a 2D value noise (3 m
    // cells) is above -0.25 (about 60 % of the crown), so it breaks up and never slices the whole crown at once. Returns
    // the field multiplier: 1 - 0.97 x (inside a gap, smoothed over 0.15 m at each edge) x open.
    public static Func<Vector3, float> LayerGaps(float lo, float hi, float gap, uint seed)
    {
        var hs = new List<float>(); var tilt = new List<Vector2>();
        float h = lo + gap * (0.5f + 0.5f * Hash01(seed, 1u));
        for (uint k = 0; h < hi - 0.3f * gap && k < 64; k++)
        {
            hs.Add(h);
            float a = 2f * Mathf.PI * Hash01(seed, 100u + k), t = Mathf.Tan(6f * Mathf.Deg2Rad) * Hash01(seed, 200u + k);
            tilt.Add(new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * t);
            h += gap * (0.75f + 0.5f * Hash01(seed, 300u + k));
        }
        float thick = 0.35f * gap, billow = 0.25f * gap, soft = 0.15f;
        uint sb = ShrubCore.Hash(seed, 0x6A9B1u), so = ShrubCore.Hash(seed, 0x6A9B2u);
        return p =>
        {
            float m = 1f;
            for (int k = 0; k < hs.Count; k++)
            {
                float top = hs[k] + tilt[k].x * p.x + tilt[k].y * p.z;
                if (p.y > top + soft || p.y < top - thick - billow - soft) continue;
                float open = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((ValueNoise(new Vector3(p.x / 3f, 7.31f * k, p.z / 3f), so) + 0.25f) / 0.2f));
                if (open <= 0f) continue;
                float bot = top - thick - billow * (0.5f + 0.5f * ValueNoise(p / 1.8f, sb));
                float inside = Mathf.Clamp01((top + soft - p.y) / (2f * soft)) * Mathf.Clamp01((p.y - bot + soft) / (2f * soft));
                m *= 1f - 0.97f * inside * open;
            }
            return m;
        };
    }

    static float Hash01(uint seed, uint k) => (ShrubCore.Hash(seed, k) >> 8) * (1f / 16777216f);

    static Vector3 Extent(in Blob b)
    {
        Vector3 ex = b.rot * new Vector3(b.radii.x, 0f, 0f), ey = b.rot * new Vector3(0f, b.radii.y, 0f), ez = b.rot * new Vector3(0f, 0f, b.radii.z);
        return new Vector3(Mathf.Sqrt(ex.x * ex.x + ey.x * ey.x + ez.x * ez.x), Mathf.Sqrt(ex.y * ex.y + ey.y * ey.y + ez.y * ez.y),
                           Mathf.Sqrt(ex.z * ex.z + ey.z * ey.z + ez.z * ez.z));
    }

    // inside voxels with an outside 6-neighbour; the area from the exposed faces (a face count over-reads a tilted
    // surface by ~1.5 on average)
    void FindSurface()
    {
        int nx = _nx, ny = _ny, nz = _nz, faces = 0;
        for (int z = 0; z < nz; z++)
            for (int y = 0; y < ny; y++)
                for (int x = 0; x < nx; x++)
                {
                    int i = (z * ny + y) * nx + x;
                    if (_f[i] < Iso) continue;
                    int out6 = 0;
                    if (x == 0 || _f[i - 1] < Iso) out6++;
                    if (x == nx - 1 || _f[i + 1] < Iso) out6++;
                    if (y == 0 || _f[i - nx] < Iso) out6++;
                    if (y == ny - 1 || _f[i + nx] < Iso) out6++;
                    if (z == 0 || _f[i - nx * ny] < Iso) out6++;
                    if (z == nz - 1 || _f[i + nx * ny] < Iso) out6++;
                    if (out6 == 0) continue;
                    faces += out6;
                    _surface.Add(i);
                }
        Area = faces * Cell * Cell / 1.5f;
    }

    // the field averaged onto a 2x coarser grid, then a separable Gaussian of BlurSigma
    void BuildBlur()
    {
        float c2 = 2f * Cell;
        _blo = _lo;
        _bx = (_nx + 1) / 2; _by = (_ny + 1) / 2; _bz = (_nz + 1) / 2;
        var a = new float[_bx * _by * _bz];
        for (int z = 0; z < _nz; z++)
            for (int y = 0; y < _ny; y++)
                for (int x = 0; x < _nx; x++)
                    a[((z >> 1) * _by + (y >> 1)) * _bx + (x >> 1)] += 0.125f * _f[(z * _ny + y) * _nx + x];
        _blo = _lo + Vector3.one * (0.5f * Cell);   // a coarse cell's centre
        float sig = BlurSigma / c2;
        int rad = Mathf.CeilToInt(3f * sig);
        var k = new float[2 * rad + 1];
        float ks = 0f;
        for (int i = -rad; i <= rad; i++) { k[i + rad] = Mathf.Exp(-0.5f * i * i / (sig * sig)); ks += k[i + rad]; }
        for (int i = 0; i < k.Length; i++) k[i] /= ks;
        var b = new float[a.Length];
        Blur(a, b, k, rad, 1, _bx, 0);
        Blur(b, a, k, rad, _bx, _by, 1);
        Blur(a, b, k, rad, _bx * _by, _bz, 2);
        _fb = b;
        float m = 0f;
        foreach (float v in _fb) m = Mathf.Max(m, v);
        BlurMax = m;
    }

    void Blur(float[] src, float[] dst, float[] k, int rad, int stride, int n, int axis)
    {
        for (int z = 0; z < _bz; z++)
            for (int y = 0; y < _by; y++)
                for (int x = 0; x < _bx; x++)
                {
                    int i = (z * _by + y) * _bx + x;
                    int c = axis == 0 ? x : axis == 1 ? y : z;
                    float acc = 0f;
                    for (int j = -rad; j <= rad; j++)
                    {
                        int cj = c + j;
                        if (cj < 0 || cj >= n) continue;
                        acc += k[j + rad] * src[i + j * stride];
                    }
                    dst[i] = acc;
                }
    }

    // trilinear samples (clamped to the grid)
    public float Sample(Vector3 p) => Tri(_f, _lo, Cell, _nx, _ny, _nz, p);
    public float SampleBlur(Vector3 p) => Tri(_fb, _blo, 2f * Cell, _bx, _by, _bz, p);

    static float Tri(float[] g, Vector3 lo, float h, int nx, int ny, int nz, Vector3 p)
    {
        if (g == null || g.Length == 0) return 0f;
        Vector3 q = (p - lo) / h;
        float fx = Mathf.Clamp(q.x, 0f, nx - 1.001f), fy = Mathf.Clamp(q.y, 0f, ny - 1.001f), fz = Mathf.Clamp(q.z, 0f, nz - 1.001f);
        int x = (int)fx, y = (int)fy, z = (int)fz;
        float tx = fx - x, ty = fy - y, tz = fz - z;
        int i = (z * ny + y) * nx + x, sy = nx, sz = nx * ny;
        float c00 = Mathf.Lerp(g[i], g[i + 1], tx), c10 = Mathf.Lerp(g[i + sy], g[i + sy + 1], tx);
        float c01 = Mathf.Lerp(g[i + sz], g[i + sz + 1], tx), c11 = Mathf.Lerp(g[i + sz + sy], g[i + sz + sy + 1], tx);
        return Mathf.Lerp(Mathf.Lerp(c00, c10, ty), Mathf.Lerp(c01, c11, ty), tz);
    }

    public Vector3 Gradient(Vector3 p)
    {
        const float e = 0.5f * Cell;
        return new Vector3(Sample(p + new Vector3(e, 0f, 0f)) - Sample(p - new Vector3(e, 0f, 0f)),
                           Sample(p + new Vector3(0f, e, 0f)) - Sample(p - new Vector3(0f, e, 0f)),
                           Sample(p + new Vector3(0f, 0f, e)) - Sample(p - new Vector3(0f, 0f, e))) / (2f * e);
    }

    // the blurred crown normal (outward = down the blurred field's gradient); up where it is flat
    public Vector3 CrownNormal(Vector3 p)
    {
        const float e = Cell;
        var g = new Vector3(SampleBlur(p + new Vector3(e, 0f, 0f)) - SampleBlur(p - new Vector3(e, 0f, 0f)),
                            SampleBlur(p + new Vector3(0f, e, 0f)) - SampleBlur(p - new Vector3(0f, e, 0f)),
                            SampleBlur(p + new Vector3(0f, 0f, e)) - SampleBlur(p - new Vector3(0f, 0f, e)));
        float m = g.magnitude;
        return m > 1e-7f ? -g / m : Vector3.up;
    }

    // Crown AO at p: 1 at the crown's skin .. 1 - 0.55 deep inside (the blurred field's depth)
    public float CrownAo(Vector3 p) => 1f - 0.55f * Mathf.Clamp01(SampleBlur(p) / Mathf.Max(0.6f * BlurMax, 1e-6f));

    // A uniformly picked point of the crown surface (a surface voxel, jittered, three Newton steps onto f = Iso along the
    // gradient) and the field's own outward normal there. False if the step failed (no surface, a flat spot).
    public bool SurfacePoint(ref LRandom rng, out Vector3 p, out Vector3 n)
    {
        p = n = Vector3.up;
        if (_surface.Count == 0) return false;
        int k = Mathf.Min(_surface.Count - 1, (int)(rng.NextFloat() * _surface.Count));
        int i = _surface[k], x = i % _nx, y = (i / _nx) % _ny, z = i / (_nx * _ny);
        p = _lo + new Vector3(x + rng.Range(-0.5f, 0.5f), y + rng.Range(-0.5f, 0.5f), z + rng.Range(-0.5f, 0.5f)) * Cell;
        for (int it = 0; it < 3; it++)
        {
            Vector3 g = Gradient(p);
            float gg = g.sqrMagnitude;
            if (gg < 1e-8f) return false;
            Vector3 step = g * ((Sample(p) - Iso) / gg);
            if (step.sqrMagnitude > Cell * Cell * 4f) step = step.normalized * (2f * Cell);
            p -= step;
        }
        Vector3 gn = Gradient(p);
        float m = gn.magnitude;
        if (m < 1e-6f || float.IsNaN(p.x + p.y + p.z)) return false;
        n = -gn / m;
        return true;
    }

    // smooth 3D value noise in -1..1 (hashed lattice, smoothstep weights)
    static float ValueNoise(Vector3 p, uint seed)
    {
        float fx = Mathf.Floor(p.x), fy = Mathf.Floor(p.y), fz = Mathf.Floor(p.z);
        int x = (int)fx, y = (int)fy, z = (int)fz;
        float tx = p.x - fx, ty = p.y - fy, tz = p.z - fz;
        tx = tx * tx * (3f - 2f * tx); ty = ty * ty * (3f - 2f * ty); tz = tz * tz * (3f - 2f * tz);
        float L(int a, int b, int c) => ((ShrubCore.Hash(seed ^ (uint)(a * 73856093), (uint)(b * 19349663) ^ (uint)(c * 83492791)) >> 8) * (1f / 16777216f)) * 2f - 1f;
        float c00 = Mathf.Lerp(L(x, y, z), L(x + 1, y, z), tx), c10 = Mathf.Lerp(L(x, y + 1, z), L(x + 1, y + 1, z), tx);
        float c01 = Mathf.Lerp(L(x, y, z + 1), L(x + 1, y, z + 1), tx), c11 = Mathf.Lerp(L(x, y + 1, z + 1), L(x + 1, y + 1, z + 1), tx);
        return Mathf.Lerp(Mathf.Lerp(c00, c10, ty), Mathf.Lerp(c01, c11, ty), tz);
    }
}
