using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

// One lump or grain on its way and at rest. The same 80 bytes in Shaders/Break/GroundClods.hlsl.
[StructLayout(LayoutKind.Sequential)]
public struct GroundClod
{
    public Vector3 from; public float start;        // leaves the ground here, so many seconds after the blast
    public Vector3 speed; public float size;        // m across
    public Vector3 rest; public float land;         // seconds after the blast
    public Quaternion turn;                         // as it lies
    public Vector3 colour; public float stay;       // linear; 1 lies there for good, 0 is gone when it lands; + 2 a stone (sharp). land below 0: lies there already
    public const int Stride = 80;
}

// The hole a blast (or a heavy fall) makes, and where its dirt ends up. Plain maths on the density field, all of it on a worker: Plan, Write, Throw.
// The hole is worked out as a height above a plane laid on the ground (u, v along it, s out of it), so it works on slopes and walls as well.
public sealed class GroundCrater
{
    public const int N = 128;                       // the map of the hole and its surroundings
    public const float kAround = 5f, kRaised = 3f;  // in radii: how far the map goes, how far the ground itself is raised
    const int M = 41;                               // places where the old ground is looked up

    // asked for
    public Vector3 at, up = Vector3.up; public float energy, size = 1f, now, gravity = 9.81f; public int seed = 1; public GroundStuff stuff;
    public DensityField field; public TerrainModificationCache edits; public float cell = 0.5f; public bool dent; public float width, heave;      // heave: 0 a sudden charge (dynamite), 1 a slow one (powder): it lifts more and throws less far; dent: a heavy thing this wide, with this energy

    // found
    public Vector3 foot, n, u, v; public float buried, radius, depth, half, low, high;
    public float grown;     // 0 a small hole, 1 a big one (about 1000 sticks). Big ones are not small ones blown up: flatter, with steps and slumped blocks, bigger lumps and longer rays
    public int Lumps => (int)(700f * (1f + 1.1f * grown)); public int Grains => (int)(500f * (1f + 0.8f * grown));
    float Raised => Mathf.Lerp(kRaised, 2.4f, grown); bool Holds => stuff.kind == GroundKind.Soil || stuff.kind == GroundKind.Clay || stuff.kind == GroundKind.Rock;
    public float[] old, height, dirt, scorch;      // made by Plan, so that the main thread does not have to
    float[] _g, _steep, _is; bool[] _ok;      // _is: 1 where _ok
    public float volumeOut, volumeLying, volumeClods; public int voxels, looks; public Bounds changed;
    public GroundClod[] clods = Array.Empty<GroundClod>(); public int staying, big, slabs; public float lastLands;      // first those that stay, biggest first, then what is seen only in the air, last the slabs
    public byte[] cracks; public float used; public Bounds seen;         // rock only; how far from the middle anything is painted; all the clods with their ways
    public bool waits; public Vector3Int from, count; public float[] totals;     // waits: Write only works out the voxels, for GroundTell.Set
    float[] _coming; Vector3 _probe; float _probeTotal;
    public double msPlan, msWrite, msThrow; public Exception error;

    float D(Vector3 p) { looks++; return field.Sample(p, cell) - field.isoLevel + (_coming != null ? Coming(p) : 0f); }
    // What is worked out but not in the edits yet; between voxels as they do it
    float Coming(Vector3 p)
    {
        p /= edits.voxelSize; int x = Mathf.FloorToInt(p.x), y = Mathf.FloorToInt(p.y), z = Mathf.FloorToInt(p.z); float a = p.x - x, b = p.y - y, c = p.z - z, s = 0f; x -= from.x; y -= from.y; z -= from.z; if (x < -1 || y < -1 || z < -1 || x >= count.x || y >= count.y || z >= count.z) return 0f;
        for (int k = 0; k < 8; k++) { int i = x + (k & 1), j = y + (k >> 1 & 1), l = z + (k >> 2); if (i < 0 || j < 0 || l < 0 || i >= count.x || j >= count.y || l >= count.z) continue; s += _coming[(l * count.y + j) * count.x + i] * ((k & 1) != 0 ? a : 1f - a) * ((k & 2) != 0 ? b : 1f - b) * ((k & 4) != 0 ? c : 1f - c); } return s;
    }
    internal Vector3 Out(Vector3 p, float e) { Vector3 g = _coming == null ? field.Gradient(p, e, cell) : new Vector3(D(p + Vector3.right * e) - D(p - Vector3.right * e), D(p + Vector3.up * e) - D(p - Vector3.up * e), D(p + Vector3.forward * e) - D(p - Vector3.forward * e)); return g.sqrMagnitude > 1e-12f ? -g.normalized : up; }
    // Has it arrived in the edits?
    public bool Landed => !waits || voxels == 0 || Mathf.Abs(edits.SampleDelta(_probe) - _probeTotal) < 1e-3f;
    float Texel => 2f * half / N;
    public Vector3 World(float a, float b, float s) => foot + u * a + v * b + n * s;

    // ---- chance and noise --------------------------------------------------------------------------------

    uint _r; internal void Chance(int s) => _r = (uint)s * 2654435761u | 1u; internal float Rnd() { _r ^= _r << 13; _r ^= _r >> 17; _r ^= _r << 5; return (_r & 0xFFFFFF) / 16777216f; }
    static float Hash(int x, int y, int k) { unchecked { uint h = (uint)(x * 374761393 + y * 668265263 + k * 1442695041); h = (h ^ (h >> 13)) * 1274126177u; h ^= h >> 16; return (h & 0xFFFFFF) / 16777216f; } }
    static float Noise(float x, float y, int k)     // -1 .. 1
    {
        int i = Mathf.FloorToInt(x), j = Mathf.FloorToInt(y); float a = x - i, b = y - j; a = a * a * (3f - 2f * a); b = b * b * (3f - 2f * b);
        return 2f * Mathf.Lerp(Mathf.Lerp(Hash(i, j, k), Hash(i + 1, j, k), a), Mathf.Lerp(Hash(i, j + 1, k), Hash(i + 1, j + 1, k), a), b) - 1f;
    }
    static float Smooth(float a, float b, float x) { float t = Mathf.Clamp01((x - a) / (b - a)); return t * t * (3f - 2f * t); }
    // more is thrown in some directions than in others: 0.25 .. 2.2, about 1 on the whole
    float Ray(float c, float s) { float a = 0.5f + 0.5f * Noise(2.6f * c + 7f, 2.6f * s, seed), b = 0.5f + 0.5f * Noise(7f * c, 7f * s + 3f, seed + 5); float t = 0.55f * a + 0.45f * b; return Mathf.Lerp(0.25f - 0.17f * grown, Longest, Smooth(0.32f, 0.78f, t)); }
    float Longest => 2.2f + 0.9f * grown;

    // ---- where the ground is -----------------------------------------------------------------------------

    static readonly Vector3[] s_ways = Ways();
    static Vector3[] Ways() { var l = new List<Vector3>(); for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++) if (x != 0 || y != 0 || z != 0) l.Add(new Vector3(x, y, z).normalized); return l.ToArray(); }

    bool FindGround(float reach)
    {
        float d0 = D(at), step = Mathf.Clamp(reach / 16f, 0.05f, 0.5f), best = reach; bool solid = d0 > 0f; Vector3 way = Vector3.zero;
        foreach (var w in s_ways) for (float t = step; t < best + step; t += step) if (D(at + w * t) > 0f != solid)
        {
            float a = t - step, b = t; for (int i = 0; i < 6; i++) { float m = 0.5f * (a + b); if (D(at + w * m) > 0f != solid) b = m; else a = m; }
            b = 0.5f * (a + b); if (b < best) { best = b; way = w; } break;
        }
        if (way == Vector3.zero) return false; foot = at + way * best; buried = solid ? best : -best; return true;
    }

    // Along n from a guess to the surface. How fast the density changes there comes along.
    internal bool Surface(float a, float b, float guess, out float s, out float steep)
    {
        float step = 0.5f * cell, s0 = guess, d0 = D(World(a, b, s0)); bool solid = d0 > 0f; s = guess; steep = 1f;
        for (int i = 0; i < 9; i++)
        {
            float s1 = s0 + (solid ? step : -step), d1 = D(World(a, b, s1));
            if (d1 > 0f == solid) { s0 = s1; d0 = d1; step *= 1.35f; continue; }
            steep = Mathf.Clamp(Mathf.Abs(d1 - d0) / Mathf.Abs(s1 - s0), 0.1f, 20f); for (int k = 0; k < 3; k++) { float m = Mathf.Lerp(s0, s1, Mathf.Clamp(d0 / (d0 - d1), 0.05f, 0.95f)), dm = D(World(a, b, m)); if (dm > 0f == solid) { s0 = m; d0 = dm; } else { s1 = m; d1 = dm; } }
            s = Mathf.Lerp(s0, s1, d0 / (d0 - d1)); return true;
        }
        return false;
    }

    static float Bilinear(float[] f, int n, float x, float y)      // in cells, clamped
    {
        x = Mathf.Clamp(x, 0f, n - 1.001f); y = Mathf.Clamp(y, 0f, n - 1.001f); int i = (int)x, j = (int)y; float a = x - i, b = y - j; int k = j * n + i;
        return (f[k] * (1f - a) + f[k + 1] * a) * (1f - b) + (f[k + n] * (1f - a) + f[k + n + 1] * a) * b;
    }
    public float On(float[] map, float a, float b) => Bilinear(map, N, (a / half * 0.5f + 0.5f) * N - 0.5f, (b / half * 0.5f + 0.5f) * N - 0.5f);

    // ---- 1: the shape ------------------------------------------------------------------------------------

    public bool Plan()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew(); old = new float[N * N]; height = new float[N * N]; dirt = new float[N * N]; scorch = new float[N * N]; _g = new float[M * M]; _steep = new float[M * M]; _ok = new bool[M * M]; _is = new float[M * M]; _r = (uint)seed * 2654435761u | 1u; float e = energy * size * size * size;
        float reach = dent ? Mathf.Max(width, 2f * cell) : 1.2f * GroundSize.CubeRoot(e); if (!FindGround(reach + 0.1f)) return false;
        if (dent)
        {
            radius = 0.6f * width; float r2 = Mathf.PI * radius * radius; depth = Mathf.Min(2f * (energy / stuff.strength) / r2, 0.7f * radius); if (depth < 0.03f) return false;
        }
        else { GroundSize.Hole(e, buried, stuff, out radius, out depth); if (radius < 0.12f) return false; grown = Smooth(1.2f, 5.5f, radius / stuff.wide); radius *= Mathf.Lerp(1f, buried > 0f ? 1.08f : 0.85f, heave); depth *= stuff.kind == GroundKind.Rock ? 1f + 0.5f * grown : 1f / (1f + 0.25f * grown); }
        half = kAround * radius;

        float eps = Mathf.Max(0.5f * cell, 0.35f * radius); n = -field.Gradient(foot, eps, cell); n = n.sqrMagnitude > 1e-12f ? n.normalized : up;
        u = Vector3.Cross(n, Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right).normalized; v = Vector3.Cross(u, n);

        // the old ground, from the middle outwards: each place begins at the height of the one further in
        int c = M / 2; for (int ring = 0; ring <= c; ring++) for (int j = c - ring; j <= c + ring; j++) for (int i = c - ring; i <= c + ring; i++)
        {
            if (Mathf.Max(Mathf.Abs(i - c), Mathf.Abs(j - c)) != ring) continue; int k = j * M + i, q = (j - Math.Sign(j - c)) * M + i - Math.Sign(i - c); float g0 = ring == 0 ? 0f : _g[q];
            _ok[k] = Surface(((i + 0.5f) / M * 2f - 1f) * half, ((j + 0.5f) / M * 2f - 1f) * half, g0, out _g[k], out _steep[k]); if (!_ok[k]) { _g[k] = g0; _steep[k] = ring == 0 ? 1f : _steep[q]; } else _is[k] = 1f;
        }

        float tex = Texel, cosUp = Vector3.Dot(n, up), rock = stuff.kind == GroundKind.Rock ? 1f : 0f; Vector3 down = -(up - n * cosUp); float du = Vector3.Dot(down, u), dv = Vector3.Dot(down, v);
        float restTan = Mathf.Tan(Mathf.Min(stuff.rest + (Holds ? 24f * grown : 0f), 80f) * Mathf.Deg2Rad), tall = Mathf.Clamp(0.34f * depth, 0.9f, 1.6f), sharp = (stuff.kind == GroundKind.Sand ? 1.7f : 2.4f) + (Holds ? 0.5f : 0.6f) * grown; var lies = new float[N * N]; var bowl = new float[N * N];
        for (int j = 0; j < N; j++) for (int i = 0; i < N; i++)
        {
            int k = j * N + i; float a = ((i + 0.5f) / N * 2f - 1f) * half, b = ((j + 0.5f) / N * 2f - 1f) * half, r = Mathf.Sqrt(a * a + b * b), co = r > 1e-4f ? a / r : 1f, si = r > 1e-4f ? b / r : 0f;
            float gx = (i + 0.5f) / N * M - 0.5f, gy = (j + 0.5f) / N * M - 0.5f; old[k] = Bilinear(_g, M, gx, gy); bool there = _ok[Mathf.Clamp(Mathf.RoundToInt(gy), 0, M - 1) * M + Mathf.Clamp(Mathf.RoundToInt(gx), 0, M - 1)];
            float edge = radius * (1f + (0.05f + 0.13f * stuff.rough) * Noise(1.4f * co + 11f, 1.4f * si + 5f, seed + 1) + 0.09f * stuff.rough * Noise(4f * co, 4f * si + 9f, seed + 2) + (Holds ? 0.07f * grown * Noise(8f * co + 2f, 8f * si, seed + 9) : 0f)), rho = r / edge;
            // the bowl
            float x = a / radius, y = b / radius, bumps = stuff.rough * (0.10f * Noise(2.3f * x + 31f, 2.3f * y, seed + 3) + 0.05f * Noise(5f * x, 5f * y + 17f, seed + 4)); if (rock > 0f) bumps += 0.35f * (Hash(Mathf.FloorToInt(3.2f * x + 0.4f * y + 40f), Mathf.FloorToInt(3.2f * y - 0.3f * x + 40f), seed) - 0.5f);
            bowl[k] = rho < 1f ? -depth * (1f - Mathf.Pow(rho, sharp)) * (1f + 1.3f * bumps) : 0f;
            // ground that holds together breaks off in steps, here and there
            if (Holds && grown > 0.02f && rho < 1f) { float q = -bowl[k] / tall + 0.8f * Noise(1.3f * x + 8f, 1.3f * y, seed + 10), f = Mathf.Floor(q); float some = grown * Smooth(-0.5f, 0.05f, Noise(1.7f * co + 4f, 1.7f * si, seed + 8)) * Smooth(0.3f, 0.55f, rho); bowl[k] = Mathf.Min(bowl[k] + some * (q - f - Smooth(0.62f, 0.98f, q - f)) * tall, 0f); }
            // what lies there, for a height of 1 at the edge
            float thick = rho < 1f ? Mathf.Pow(rho, 4f) : 1f / (rho * rho * rho * Mathf.Pow(rho, heave)); thick *= Mathf.Lerp(1f, Ray(co, si), Smooth(0.7f, 2.2f, rho)) * (1f + 0.45f * stuff.rough * Noise(3.1f * x, 3.1f * y + 50f, seed + 6)) * (1f + 1.4f * (du * co + dv * si));
            if (dent) thick *= Smooth(1.9f, 1.1f, rho);
            float sx = (Bilinear(_g, M, gx + 0.7f, gy) - Bilinear(_g, M, gx - 0.7f, gy)) / (1.4f * 2f * half / M), sy = (Bilinear(_g, M, gx, gy + 0.7f) - Bilinear(_g, M, gx, gy - 0.7f)) / (1.4f * 2f * half / M);
            Vector3 face = (n - u * sx - v * sy).normalized; float level = Vector3.Dot(face, up); thick *= Smooth(0.5f, 1f, Bilinear(_is, M, gx, gy)) * Smooth(Mathf.Cos(Mathf.Min(stuff.kind == GroundKind.Rock ? 45f : stuff.rest + 4f, 88f) * Mathf.Deg2Rad), Mathf.Cos(Mathf.Max(Mathf.Min(stuff.rest, 42f) - 8f, 5f) * Mathf.Deg2Rad), level);
            lies[k] = Mathf.Max(thick, 0f); if (!there) bowl[k] = Mathf.Min(bowl[k], 0f) * (rho < 0.8f ? 1f : 0f);
            float burn = dent ? 0f : Mathf.Exp(-r * r / ((0.3f + 0.25f * heave) * radius * radius)) * Mathf.Clamp01(1f - 0.8f * buried / (GroundSize.BestDepth * GroundSize.CubeRoot(e) + 1e-4f)); scorch[k] = Mathf.Clamp01(burn * (1f + 0.6f * Noise(4f * x + 3f, 4f * y, seed + 7)));
        }

        // As much lies there as came out: loose it takes more room, a tenth is dust that blows away, the lumps are counted apart. The far part of the blanket is beyond the map
        float share = 0f, edgeHigh = 0.1f * radius; const float kRim = 0.3f;
        for (int turn = 0; turn < 5; turn++)
        {
            float cut = 0f, fill = 0f; for (int k = 0; k < N * N; k++) { float h = bowl[k] + edgeHigh * lies[k]; if (h < 0f) cut -= h; else fill += h; }
            volumeOut = cut * tex * tex; share = dent ? 0.35f : stuff.swell * 0.9f * 0.88f * (1f - LumpShare); edgeHigh = Mathf.Min(edgeHigh * Mathf.Clamp(share * cut / Mathf.Max(fill, 1e-6f), 0.3f, 3f), kRim * radius);
        }
        for (int j = 0; j < N; j++) for (int i = 0; i < N; i++)
        {
            int k = j * N + i; float a = ((i + 0.5f) / N * 2f - 1f) * half, b = ((j + 0.5f) / N * 2f - 1f) * half, r = Mathf.Sqrt(a * a + b * b) / radius, t = edgeHigh * lies[k];
            height[k] = bowl[k] + t * Smooth(Raised, 0.75f * Raised, r); dirt[k] = t;
        }
        Slump(restTan, cosUp, Vector3.Dot(u, up), Vector3.Dot(v, up)); low = high = 0f; float outOf = 0f, lying = 0f;
        for (int k = 0; k < N * N; k++)
        {
            float h = height[k]; if (h < 0f) outOf -= h; else lying += Mathf.Max(h, dirt[k]); dirt[k] = Mathf.Max(dirt[k], h < 0f ? 0.03f : h);     // loose stuff in the hole too, so that nothing of the old ground shows at its edge
            height[k] = old[k] + h; if (dirt[k] > 0.0008f || scorch[k] > 0.01f) used = Mathf.Max(used, Mathf.Max(Mathf.Abs((k % N + 0.5f) / N * 2f - 1f), Mathf.Abs((k / N + 0.5f) / N * 2f - 1f)) * half + tex); low = Mathf.Min(low, height[k]); high = Mathf.Max(high, height[k]);
        }
        volumeOut = outOf * tex * tex; volumeLying = lying * tex * tex; if (rock > 0f && !dent) { cracks = GroundCracks.Map(seed); used = Mathf.Max(used, GroundCracks.Around * radius); } used = Mathf.Min(used, half); msPlan = watch.Elapsed.TotalMilliseconds; return true;
    }

    // How plainly the layers of the ground show in the wall
    public float Layers => (stuff.kind == GroundKind.Rock ? 0f : stuff.kind == GroundKind.Sand ? 0.3f : 1f) * Smooth(1f, 2.6f, radius);

    // What the lumps can carry: there are only so many, and the biggest is only so big
    float Biggest => Mathf.Min(stuff.lump * radius * 2f * (1f + 0.35f * heave), Mathf.Lerp(0.9f, stuff.kind == GroundKind.Rock ? 1.7f : 1.3f, grown));
    float LumpShare { get { float all = Mathf.Max(volumeOut * stuff.swell * 0.9f, 1e-6f), b = Biggest; return Mathf.Min(stuff.lumps, 1.5f * b * b * b / all); } }

    // Loose ground slides until nothing is steeper than its angle of rest. What was steeper before the blast may stay so. `height` is the change so far
    void Slump(float tan, float cosUp, float uUp, float vUp)
    {
        if (tan > 5f || cosUp < 0.3f) return; float tex = Texel; int r = Mathf.CeilToInt(1.9f * radius / tex), a = Mathf.Max(N / 2 - r, 0), b = Mathf.Min(N / 2 + r, N - 1);
        int[] di = { 1, 0, 1, 1 }, dj = { 0, 1, 1, -1 };
        for (int turn = 0; turn < 120; turn++)
        {
            float worst = 0f;
            for (int w = 0; w < 4; w++)
            {
                int ex = di[w], ey = dj[w], o = ey * N + ex; float far = tex * (w < 2 ? 1f : 1.41421356f), level = far * Mathf.Sqrt(Mathf.Max(1f - (ex * uUp + ey * vUp) * (ex * uUp + ey * vUp) / (ex * ex + ey * ey), 0.05f)), tilt = tex * (ex * uUp + ey * vUp);
                for (int j = a + 1; j < b; j++) for (int i = a; i < b; i++)
                {
                    int k = j * N + i, q = k + o; float was = (old[q] - old[k]) * cosUp + tilt, d = was + (height[q] - height[k]) * cosUp, lim = Mathf.Max(tan * level * 0.93f, Mathf.Abs(was)), over = Mathf.Abs(d) - lim;
                    if (over <= 0f) continue; if (over > worst) worst = over; float move = 0.36f * over / cosUp * (d > 0f ? 1f : -1f); height[k] += move; height[q] -= move;
                }
            }
            if (worst < 0.02f * tex) break;
        }
    }

    // ---- 2: into the ground ------------------------------------------------------------------------------

    // Adds the change to the layer of edits, voxel by voxel. The layer has no call for "this much in this voxel", but a stamp of no width is one.
    public void Write()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew(); float vs = edits.voxelSize, reach = Raised * radius + vs, band = 3f * vs, tex = Texel; const int T = 8; var was = new float[T * T * T]; var add = new float[T * T * T]; var place = new Vector3[T * T * T]; var fit = new Vector2[T * T * T];
        Vector3 ext = new Vector3(Mathf.Abs(u.x) + Mathf.Abs(v.x), Mathf.Abs(u.y) + Mathf.Abs(v.y), Mathf.Abs(u.z) + Mathf.Abs(v.z)) * reach, lo = foot - ext, hi = foot + ext, a0 = n * (low - band), a1 = n * (high + band);
        lo += Vector3.Min(a0, a1); hi += Vector3.Max(a0, a1); Vector3Int first = Vector3Int.FloorToInt(lo / (vs * T)), to = Vector3Int.FloorToInt(hi / (vs * T)); bool any = false; Vector3 most = Vector3.zero, least = Vector3.zero; float wide = 0.3f * vs, m = 0.3f * vs;
        var moves = new List<KeyValuePair<Vector3Int, float>>(); for (int tz = first.z; tz <= to.z; tz++) for (int ty = first.y; ty <= to.y; ty++) for (int tx = first.x; tx <= to.x; tx++)
        {
            var tile = new Vector3Int(tx, ty, tz) * T; Vector3 mid = ((Vector3)tile + Vector3.one * (0.5f * (T - 1))) * vs - foot; float round = 0.87f * T * vs;
            if (Mathf.Abs(Vector3.Dot(mid, u)) > reach + round || Mathf.Abs(Vector3.Dot(mid, v)) > reach + round || Vector3.Dot(mid, n) < low - band - round || Vector3.Dot(mid, n) > high + band + round) continue;
            bool some = false; int k = 0;
            for (int z = 0; z < T; z++) for (int y = 0; y < T; y++) for (int x = 0; x < T; x++, k++)
            {
                add[k] = 0f; Vector3 p = (Vector3)(tile + new Vector3Int(x, y, z)) * vs, d = p - foot; float a = Vector3.Dot(d, u), b = Vector3.Dot(d, v), s = Vector3.Dot(d, n); if (a * a + b * b > reach * reach) continue;
                float g = On(old, a, b), h = 0f; if (vs < 2f * tex) h = On(height, a, b) - g; else for (int q = 0; q < 9; q++) { float e = a + (q % 3 - 1) * wide, f = b + (q / 3 - 1) * wide; h += (On(height, e, f) - On(old, e, f)) / 9f; }
                if (Mathf.Abs(h) < 0.004f + 0.016f * grown || s < Mathf.Min(g, g + h) - band || s > Mathf.Max(g, g + h) + band) continue;
                float steep = Bilinear(_steep, M, (a / half * 0.5f + 0.5f) * M - 0.5f, (b / half * 0.5f + 0.5f) * M - 0.5f); add[k] = h; fit[k] = new Vector2(steep, (g + h - s) * steep); some = true;
            }
            if (!some) continue; field.SampleGrid((Vector3)tile * vs, T, T, T, vs, was); looks += T * T * T; k = 0; float iso = field.isoLevel;
            for (int z = 0; z < T; z++) for (int y = 0; y < T; y++) for (int x = 0; x < T; x++, k++)
            {
                float h = add[k]; if (h == 0f) continue; float w = was[k] - iso, t = w + h * fit[k].x;      // the surface moves by h where the density goes on as it does at the surface
                if (Mathf.Abs(h) > m) t = Mathf.Clamp(t, fit[k].y - m * fit[k].x, fit[k].y + m * fit[k].x);   // and where it does not, the shape itself says what is inside
                t = h < 0f ? Mathf.Min(t, w) : Mathf.Max(t, w); if (Mathf.Abs(t - w) < 1e-4f) continue;
                Vector3 p = (Vector3)(tile + new Vector3Int(x, y, z)) * vs; moves.Add(new KeyValuePair<Vector3Int, float>(tile + new Vector3Int(x, y, z), t - w)); voxels++; if (!any) { most = least = p; any = true; } else { most = Vector3.Max(most, p); least = Vector3.Min(least, p); }
            }
        }
        changed = new Bounds((most + least) * 0.5f, most - least);
        if (!waits) foreach (var o in moves) edits.Stamp((Vector3)o.Key * vs, 1e-9f, -o.Value, 1e9f, now);
        else if (any)
        {
            from = Vector3Int.RoundToInt(least / vs); count = Vector3Int.RoundToInt(most / vs) - from + Vector3Int.one; var add2 = new float[count.x * count.y * count.z]; totals = new float[add2.Length]; for (int i = 0; i < totals.Length; i++) totals[i] = float.NaN; float top = 0f;
            foreach (var o in moves) { Vector3Int q = o.Key - from; int i = (q.z * count.y + q.y) * count.x + q.x; add2[i] = o.Value; Vector3 p = (Vector3)o.Key * vs; totals[i] = edits.SampleDelta(p) + o.Value; if (Mathf.Abs(o.Value) > top) { top = Mathf.Abs(o.Value); _probe = p; _probeTotal = totals[i]; } } _coming = add2;
        }
        msWrite = watch.Elapsed.TotalMilliseconds;
    }

    // ---- 3: what flies -----------------------------------------------------------------------------------

    public static Vector3 Linear(Color c) { float L(float x) => x <= 0.04045f ? x / 12.92f : Mathf.Pow((x + 0.055f) / 1.055f, 2.4f); return new Vector3(L(c.r), L(c.g), L(c.b)); }

    // After Write: they come to rest on the ground as it is now. most: lumps that stay; grains: small stuff seen only in the air; bodies: how many of the biggest get a body
    public void Throw(int most, int grains, int bodies)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew(); var stay = new List<GroundClod>(most); var gone = new List<GroundClod>(grains); bool rock = stuff.kind == GroundKind.Rock, sand = stuff.kind == GroundKind.Sand;
        float budget = volumeOut * stuff.swell * 0.9f * LumpShare, biggest = Biggest, least = Mathf.Max(0.012f, 0.012f * radius); volumeClods = 0f;
        Vector3 dry = Linear(stuff.dry), damp = Linear(stuff.damp), grey = new Vector3(0.17f, 0.16f, 0.14f); float slip = Mathf.Cos(stuff.rest * Mathf.Deg2Rad), longest = Mathf.Min(16f * radius, 50f + 60f * grown) * (1f - 0.5f * heave);
        for (int i = 0; i < most + grains; i++)
        {
            bool grain = i >= most; float s = grain ? Mathf.Lerp(0.008f, 0.02f, Rnd()) * Mathf.Clamp(radius, 0.7f, 2f) : biggest * Mathf.Pow(i + 1f, -1f / 2.6f) * Mathf.Lerp(0.8f, 1.15f, Rnd());
            if (!grain) { if (s < least) { s = least * Mathf.Lerp(0.8f, 1.6f, Rnd()); if (stay.Count > most * 3 / 4 && sand) continue; } float vol = 0.4f * s * s * s; if (volumeClods + vol > budget && s > 2.5f * least) continue; }
            // a way out: more along the rays
            float co = 1f, si = 0f; for (int q = 0; q < 6; q++) { float w = 6.2831853f * Rnd(); co = Mathf.Cos(w); si = Mathf.Sin(w); if (Rnd() * Longest < Ray(co, si)) break; }
            float r0 = 0.75f * radius * Mathf.Sqrt(Rnd()), near = i < 12 ? 0.95f * radius : rock ? (Rnd() < 0.3f * grown ? 0.12f : 0.35f) * radius : !grain && Rnd() < 0.12f ? 0.2f * radius : 1.1f * radius, end = grain ? 4f * radius : longest, far = 1f / Mathf.Lerp(1f / near, 1f / end, Rnd()); if (!grain && s > 0.4f * biggest) far = Mathf.Min(far, 7f * radius);
            float rise = Mathf.Lerp(42f, 74f, Mathf.Sqrt(Rnd())) * Mathf.Deg2Rad, fly = Mathf.Max(Mathf.Abs(far - r0), 0.3f * radius), pace = Mathf.Sqrt(gravity * fly / Mathf.Sin(2f * rise)); if (far < r0) { co = -co; si = -si; }
            var c = new GroundClod { from = World(co * r0, si * r0, On(old, co * r0, si * r0) + 0.5f * s), start = 0.05f * Rnd() + 0.03f * r0 / radius, size = s, stay = grain ? 0f : 1f };
            if (far < r0) { c.from = World(-co * r0, -si * r0, On(old, -co * r0, -si * r0) + 0.5f * s); } c.speed = (u * co + v * si) * (pace * Mathf.Cos(rise)) + n * (pace * Mathf.Sin(rise));
            float pale = Rnd(), shade = Mathf.Lerp(0.8f, 1.12f, Rnd()); c.colour = Vector3.Lerp(damp, dry, 0.35f + 0.6f * pale) * shade; if (rock || (stuff.kind == GroundKind.Gravel && !grain) || (!sand && !grain && Rnd() < 0.1f)) { c.stay += 2f; if (!rock) c.colour = Vector3.Lerp(grey, dry, 0.4f * Rnd()) * shade; }
            if (!Fly(ref c, grain, slip, rock ? 0.35f : sand ? 0.1f : 0.22f)) { if (grain) gone.Add(c); continue; }
            var turn = new Quaternion(Rnd() - 0.5f, Rnd() - 0.5f, Rnd() - 0.5f, Rnd() - 0.5f); float len = Mathf.Sqrt(turn.x * turn.x + turn.y * turn.y + turn.z * turn.z + turn.w * turn.w) + 1e-5f; c.turn = new Quaternion(turn.x / len, turn.y / len, turn.z / len, turn.w / len);
            if (grain) gone.Add(c); else { if ((c.rest - foot).sqrMagnitude < 0.4f * radius * radius && !rock) c.colour = Vector3.Lerp(c.colour, damp, 0.5f); stay.Add(c); volumeClods += 0.4f * s * s * s; } lastLands = Mathf.Max(lastLands, c.land + 1f);
        }
        stay.Sort((a, b) => b.size.CompareTo(a.size)); staying = stay.Count; big = 0; while (big < Mathf.Min(bodies, staying) && stay[big].size > 0.12f) big++;
        stay.AddRange(gone); if (!dent && (rock || Holds && grown > 0.08f)) Slabs(stay, rock ? dry : Vector3.Lerp(damp, dry, 0.7f), rock); clods = stay.ToArray();
        seen = new Bounds(foot, Vector3.zero); float top = 0f; foreach (var o in clods) { seen.Encapsulate(o.rest); float rise = Vector3.Dot(o.speed, up); top = Mathf.Max(top, rise * rise / (2f * gravity)); } seen.Encapsulate(foot + up * (top + 1f)); seen.Expand(biggest); _coming = null; msThrow = watch.Elapsed.TotalMilliseconds;
    }

    // Rock round the scar that has come loose but not away: plates in the ground with the side towards the hole pushed up. Some lie next to each other, much of the edge has none.
    // Soil and clay round a big hole: blocks that have slid down a little and leaned back
    void Slabs(List<GroundClod> to, Vector3 dry, bool rock)
    {
        float at = 6.2831853f * Rnd(); int most = rock ? 6 + (int)(4f * Rnd() + 10f * grown) : (int)(24f * grown * Mathf.Lerp(0.8f, 1.2f, Rnd()));
        for (int i = 0; i < most; i++)
        {
            at += Rnd() < 0.6f ? Mathf.Lerp(0.35f, 0.6f, Rnd()) : Mathf.Lerp(1f, 2f, Rnd()); float r = radius * (rock ? Mathf.Lerp(0.85f, 1.35f, Rnd()) : Mathf.Lerp(0.68f, 1.08f, Rnd())), co = Mathf.Cos(at), si = Mathf.Sin(at), s = rock ? Mathf.Min(radius * Mathf.Lerp(0.28f, 0.62f, Rnd() * Rnd()), 2.4f) : Mathf.Lerp(0.45f, 1.7f, Rnd() * Rnd()) * Mathf.Lerp(0.6f, 1f, grown), tilt = Mathf.Lerp(7f, 27f, Rnd()) * Mathf.Deg2Rad; Vector3 p = World(co * r, si * r, On(height, co * r, si * r)); if (!Down(ref p)) continue;
            Vector3 face = Out(p, cell), outward = u * co + v * si; outward = (outward - face * Vector3.Dot(outward, face)).normalized; Vector3 y = face * Mathf.Cos(tilt) + outward * Mathf.Sin(tilt), x = Vector3.Cross(y, outward).normalized; float w = Mathf.Lerp(-0.5f, 0.5f, Rnd()); x = x * Mathf.Cos(w) + Vector3.Cross(y, x) * Mathf.Sin(w);
            to.Add(new GroundClod { from = p, rest = p + face * ((rock ? 0.02f : 0.04f) * s), size = s, land = -1f, stay = 3f, turn = Turn(x, y, Vector3.Cross(x, y)), colour = dry * Mathf.Lerp(0.62f, 0.85f, Rnd()) }); slabs++;
        }
    }
    internal static Quaternion Turn(Vector3 x, Vector3 y, Vector3 z)      // of three axes; Quaternion.LookRotation is the engine's own
    {
        float t = x.x + y.y + z.z, s; if (t > 0f) { s = Mathf.Sqrt(t + 1f) * 2f; return new Quaternion((y.z - z.y) / s, (z.x - x.z) / s, (x.y - y.x) / s, 0.25f * s); }
        if (x.x > y.y && x.x > z.z) { s = Mathf.Sqrt(1f + x.x - y.y - z.z) * 2f; return new Quaternion(0.25f * s, (y.x + x.y) / s, (z.x + x.z) / s, (y.z - z.y) / s); }
        if (y.y > z.z) { s = Mathf.Sqrt(1f + y.y - x.x - z.z) * 2f; return new Quaternion((y.x + x.y) / s, 0.25f * s, (z.y + y.z) / s, (z.x - x.z) / s); }
        s = Mathf.Sqrt(1f + z.z - x.x - y.y) * 2f; return new Quaternion((z.x + x.z) / s, (z.y + y.z) / s, 0.25f * s, (x.y - y.x) / s);
    }

    // The arc down to the ground, a short roll, and down any slope too steep to lie on. False: it fell out of sight
    internal bool Fly(ref GroundClod c, bool grain, float slip, float roll)
    {
        Vector3 g = -up * gravity; float t = 0f; Vector3 p = c.from; bool left = false;
        while (true)
        {
            Vector3 vel = c.speed + g * t; float dt = Mathf.Clamp(0.35f * Mathf.Max(radius, 0.4f) / Mathf.Max(vel.magnitude, 1f), 0.02f, 0.12f); t += dt; if (t > 9f) { c.land = c.start + 9f; c.rest = p; c.stay = 0f; c.turn = new Quaternion(0f, 0f, 0f, 1f); return false; }
            Vector3 q = c.from + c.speed * t + g * (0.5f * t * t), d = q - foot; float a = Vector3.Dot(d, u), b = Vector3.Dot(d, v); bool inside = Mathf.Abs(a) < 0.95f * half && Mathf.Abs(b) < 0.95f * half; bool under = inside ? Vector3.Dot(d, n) < On(height, a, b) : D(q) > 0f;
            if (!under) { left = true; p = q; continue; } if (!left && t < 0.15f) { p = q; continue; }
            float t0 = t - dt; for (int k = 0; k < 4; k++) { float m = 0.5f * (t0 + t); q = c.from + c.speed * m + g * (0.5f * m * m); d = q - foot; under = inside ? Vector3.Dot(d, n) < On(height, Vector3.Dot(d, u), Vector3.Dot(d, v)) : D(q) > 0f; if (under) t = m; else t0 = m; }
            p = c.from + c.speed * t + g * (0.5f * t * t); break;
        }
        c.land = c.start + t; c.rest = p; if (grain) { c.turn = new Quaternion(0f, 0f, 0f, 1f); return true; }
        Vector3 side = c.speed - up * Vector3.Dot(c.speed, up); p += side * (roll * Rnd() * 0.25f);
        for (int k = 0; k < 24; k++)
        {
            if (!Down(ref p)) break; if (k == 23) break; Vector3 face = Out(p, 0.5f * cell); looks += 6; float lev = Vector3.Dot(face, up); if (lev > slip - 0.02f) break;
            Vector3 way = face - up * lev; if (way.sqrMagnitude < 1e-6f) break; p += way.normalized * Mathf.Max(0.3f, 0.5f * cell) + up * 0.1f;
        }
        c.rest = p + up * (0.22f * c.size); return true;
    }

    // Straight up or down to the ground as it is now
    internal bool Down(ref Vector3 p)
    {
        float step = 0.25f * cell, d0 = D(p); bool solid = d0 > 0f; Vector3 a = p; for (int i = 0; i < 40; i++)
        {
            Vector3 b = a + up * (solid ? step : -step); float d1 = D(b); if (d1 > 0f == solid) { a = b; d0 = d1; step *= 1.15f; continue; }
            for (int k = 0; k < 3; k++) { Vector3 m = Vector3.Lerp(a, b, Mathf.Clamp(d0 / (d0 - d1), 0.05f, 0.95f)); float dm = D(m); if (dm > 0f == solid) { a = m; d0 = dm; } else { b = m; d1 = dm; } } p = Vector3.Lerp(a, b, d0 / (d0 - d1)); return true;
        }
        return false;
    }

    // ---- the map for the shader: height, dirt, how deep under the old ground, burnt. Half floats --------------------------------

    public ushort[] Pixels()
    {
        var px = new ushort[N * N * 4]; for (int k = 0; k < N * N; k++) { px[4 * k] = Half(height[k]); px[4 * k + 1] = Half(dirt[k]); px[4 * k + 2] = Half(Mathf.Max(old[k] - height[k], 0f)); px[4 * k + 3] = Half(scorch[k]); } return px;
    }
    public static ushort Half(float f)
    {
        int b = BitConverter.SingleToInt32Bits(f), sign = (b >> 16) & 0x8000, e = ((b >> 23) & 0xFF) - 112, m = b & 0x7FFFFF; if (e >= 31) return (ushort)(sign | 0x7BFF); if (e <= 0) { if (e < -10) return (ushort)sign; m |= 0x800000; int s = 14 - e; return (ushort)(sign | ((m + (1 << (s - 1))) >> s)); }
        int r = sign | (e << 10) | (m >> 13); return (ushort)((m & 0x1000) != 0 ? r + 1 : r);
    }
}
