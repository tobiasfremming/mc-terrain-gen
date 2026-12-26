using System;
using Unity.Burst;
using Unity.Mathematics;
using static Unity.Mathematics.math;
using V3 = UnityEngine.Vector3;

// Breaking small stones (Scripts/Stone/STONE.md). A stone is a grid of distances to its old skin and a list of cracks, each a formula; the shape is what all of them leave over.
// Because the cracks stay formulas, the mesher finds the sharp line where two of them meet exactly, also where the stone is thinner there than a cell.
public struct StoneCrack
{
    public V3 p, a, o, w;           // place struck; down the face, out of the stone, across: right-angled, unit
    public float length, depth;     // m the flake runs down the face; m from the place struck to that face
    public float bulb, across;      // m the swelling under the blow; m radius of the hollow across
    public float ripple, seed;      // m height of the rings round the blow
    public float sign;              // 1: the stone that lost the flake, -1: the flake
    public float born;              // how worn the stone was when it came
    public V3 up;                   // out of the place struck; 0: none
    public float taper;             // 0..1: how much narrower it gets towards its end
    public float sag;               // m it swells out half way, to follow a round face
    public int pit;                 // 1: a crumbled hollow of radius `length` round p instead
}
public struct StoneLook { public V3 platform, face, edge; public float depth, angle; }       // angle: deg between the place struck and the face the flake will come off

public sealed class StoneField
{
    public int nx, ny, nz; public float h; public V3 o; public float[] f, raw; public byte[] own; public StoneCrack[] cracks = new StoneCrack[16]; public int count;      // f < 0 inside; own: 0 the old skin, k the crack k - 1
    public const int MostCracks = 250;
    public StoneField(V3 lo, V3 hi, float h) { this.h = h; o = lo; nx = Cells(hi.x - lo.x, h); ny = Cells(hi.y - lo.y, h); nz = Cells(hi.z - lo.z, h); long n = (long)nx * ny * nz; if (n > 6000000) throw new ArgumentException("StoneField: too fine for its size"); f = new float[n]; raw = new float[n]; own = new byte[n]; }
    static int Cells(float l, float h) => Math.Max(4, (int)Math.Ceiling(l / h) + 1);
    public void Add(in StoneCrack c) { if (count == cracks.Length) Array.Resize(ref cracks, 2 * count); cracks[count++] = c; }
}
// What StoneFast.Mesh fills. Its arrays grow and are used again.
public sealed class StoneMesh
{
    public V3[] v = new V3[4096], n = new V3[4096]; public UnityEngine.Vector4[] at = new UnityEngine.Vector4[4096];    // at: xyz place in the stone's grid, w m below the old skin (0 on it)
    public byte[] own = new byte[4096]; public int[] t = new int[24576]; public int verts, tris;                         // tris: numbers in t
    public StoneRim[] rim = new StoneRim[1024]; public int rims;
}
public struct StoneRim { public V3 a, b, way; public int from, to; public float angle, born; }      // a piece of a line where two faces meet: its ends (numbered), outwards, deg between the faces, how worn the stone was when it came

[BurstCompile]
public static unsafe class StoneFast
{
    struct G { public int nx, ny, nz, count; public float h; public float3 o; public float* f; public float* raw; public byte* own; public StoneCrack* c; }
    static void Check(StoneField s) { long n = (long)s.nx * s.ny * s.nz; if (s.nx < 4 || s.ny < 4 || s.nz < 4 || s.f.Length < n || s.raw.Length < n || s.own.Length < n || s.cracks.Length < s.count || s.count > StoneField.MostCracks + 1) throw new IndexOutOfRangeException("StoneFast: the stone's arrays do not fit its size."); }
    static G Of(StoneField s, float* f, float* raw, byte* own, StoneCrack* c) => new G { nx = s.nx, ny = s.ny, nz = s.nz, count = s.count, h = s.h, o = s.o, f = f, raw = raw, own = own, c = c };

    // ---- reading ----------------------------------------------------------------------------------------------------------------
    static float3 P(in G g, int x, int y, int z) => g.o + float3(x, y, z) * g.h;
    static float At(in G g, float* f, float3 p)
    {
        float3 q = (p - g.o) / g.h; if (!(q.x >= 0f && q.y >= 0f && q.z >= 0f && q.x < g.nx - 1 && q.y < g.ny - 1 && q.z < g.nz - 1)) return 4f * g.h;
        int x = min((int)q.x, g.nx - 2), y = min((int)q.y, g.ny - 2), z = min((int)q.z, g.nz - 2), i = x + g.nx * (y + g.ny * z), a = g.nx, b = g.nx * g.ny; float u = q.x - x, v = q.y - y, w = q.z - z;
        float c00 = lerp(f[i], f[i + 1], u), c10 = lerp(f[i + a], f[i + a + 1], u), c01 = lerp(f[i + b], f[i + b + 1], u), c11 = lerp(f[i + a + b], f[i + a + b + 1], u); return lerp(lerp(c00, c10, v), lerp(c01, c11, v), w);
    }
    static float3 Slope(in G g, float* f, float3 p, float e) => float3(At(g, f, p + float3(e, 0, 0)) - At(g, f, p - float3(e, 0, 0)), At(g, f, p + float3(0, e, 0)) - At(g, f, p - float3(0, e, 0)), At(g, f, p + float3(0, 0, e)) - At(g, f, p - float3(0, 0, e))) / (2f * e);
    static float3 Unit(float3 v, float3 or) { float l = lengthsq(v); return l > 1e-14f ? v / sqrt(l) : or; }

    // The crack: how far out it lies, a down the face and w across. Beyond it (> 0) is the flake.
    static float Side(in StoneCrack c, float3 q)
    {
        q -= (float3)c.p;
        if (c.pit != 0) { float d = length(q); return c.length - d + c.ripple * (sin(q.x * 1900f + c.seed) * sin(q.y * 2100f + 2f * c.seed) + sin(q.z * 1700f - c.seed) * sin(q.x * 1150f + q.y * 900f)); }
        float x = dot(q, c.a), y = dot(q, c.w), z = dot(q, c.o), t = x / c.length, r = sqrt(x * x + y * y), b = x - 0.13f * c.length;
        float s = (x > 0f ? c.depth * t * t : 0f) + y * y / (2f * c.across) * (1f + c.taper * (2f * saturate(t) - 0.6f)) - c.bulb * exp(-(b * b + y * y) / (0.02f * c.length * c.length));
        s += c.ripple * sin(sqrt(r) * 190f + 0.35f * sin(y * 90f + c.seed) + c.seed) * saturate((r - 0.006f) / 0.01f);
        if (c.sag > 0f && x > 0f && x < c.length) { float u = t * (1f - t); s += c.sag * 16f * u * u; }
        float past = sqrt(max(x, 0f) * max(x, 0f) + 2f * y * y) - 1.1f * c.length; if (past > 0f) s += past * past * 12f / c.length + 0.3f * past;       // beyond its length it comes out steeply: a flake ends, it does not split the stone
        float high = dot(q, c.up); if (high > 0.002f) s += 2f * (high - 0.002f);       // and nothing breaks that stands above the place struck, behind it
        return z - s;
    }
    static float Value(in G g, int own, float3 p) => own == 0 ? At(g, g.raw, p) : g.c[own - 1].sign * Side(g.c[own - 1], p);
    static float3 Grad(in G g, int own, float3 p)
    {
        if (own == 0) return Slope(g, g.raw, p, 1.3f * g.h); const float e = 2e-4f; ref StoneCrack c = ref g.c[own - 1]; float s = c.sign / (2f * e);
        return s * float3(Side(c, p + float3(e, 0, 0)) - Side(c, p - float3(e, 0, 0)), Side(c, p + float3(0, e, 0)) - Side(c, p - float3(0, e, 0)), Side(c, p + float3(0, 0, e)) - Side(c, p - float3(0, 0, e)));
    }

    // ---- a stone from a closed mesh -----------------------------------------------------------------------------------------------
    // n: numbers in t. The mesh has to lie inside the grid.
    public static void FromMesh(V3[] v, int count, int[] t, int n, StoneField s, int smooth)
    {
        Check(s); if (v.Length < count || t.Length < n) throw new IndexOutOfRangeException("StoneFast.FromMesh"); for (int i = 0; i < n; i++) if ((uint)t[i] >= (uint)count) throw new IndexOutOfRangeException("StoneFast.FromMesh: corner " + t[i]);
        var keep = new float[s.f.Length]; fixed (V3* a = v) fixed (int* b = t) fixed (float* f = s.f, r = s.raw, k = keep) fixed (byte* o = s.own) fixed (StoneCrack* c = s.cracks) { var g = Of(s, f, r, o, c); Fill((float3*)a, b, n / 3, ref g, k, smooth); }
    }
    [BurstCompile] static void Fill([NoAlias] float3* v, [NoAlias] int* t, int tris, ref G g, [NoAlias] float* other, int smooth)
    {
        int n = g.nx * g.ny * g.nz, sy = g.nx, sz = g.nx * g.ny; float band = 4f * g.h; float* f = g.raw; byte* turn = g.own; for (int i = 0; i < n; i++) { f[i] = band * band; turn[i] = 0; }
        for (int k = 0; k < tris; k++)
        {
            float3 a = v[t[3 * k]], b = v[t[3 * k + 1]], c = v[t[3 * k + 2]], lo = (min(a, min(b, c)) - g.o - band) / g.h, hi = (max(a, max(b, c)) - g.o + band) / g.h; int3 i0 = clamp((int3)ceil(lo), 0, int3(g.nx, g.ny, g.nz) - 1), i1 = clamp((int3)floor(hi), 0, int3(g.nx, g.ny, g.nz) - 1);
            for (int z = i0.z; z <= i1.z; z++) for (int y = i0.y; y <= i1.y; y++) for (int x = i0.x; x <= i1.x; x++) { int i = x + sy * y + sz * z; f[i] = min(f[i], ToTriangle(P(g, x, y, z), a, b, c)); }
            // the row of points along x goes in or out where it meets the triangle; a little beside the points, so that it never meets an edge exactly
            double ay = a.y, az = a.z, by = b.y, bz = b.z, cy = c.y, cz = c.z, area = (by - ay) * (cz - az) - (bz - az) * (cy - ay); if (area == 0) continue; int y0 = clamp((int)floor((min(a.y, min(b.y, c.y)) - g.o.y) / g.h), 0, g.ny - 1), y1 = clamp((int)ceil((max(a.y, max(b.y, c.y)) - g.o.y) / g.h), 0, g.ny - 1), z0 = clamp((int)floor((min(a.z, min(b.z, c.z)) - g.o.z) / g.h), 0, g.nz - 1), z1 = clamp((int)ceil((max(a.z, max(b.z, c.z)) - g.o.z) / g.h), 0, g.nz - 1);
            for (int z = z0; z <= z1; z++) for (int y = y0; y <= y1; y++)
            {
                double py = g.o.y + y * (double)g.h + 1.37e-6, pz = g.o.z + z * (double)g.h + 0.91e-6; bool s0 = Left(ay, az, by, bz, py, pz), s1 = Left(by, bz, cy, cz, py, pz), s2 = Left(cy, cz, ay, az, py, pz); if (s0 != s1 || s1 != s2) continue;
                double u = ((by - py) * (cz - pz) - (bz - pz) * (cy - py)) / area, w = ((cy - py) * (az - pz) - (cz - pz) * (ay - py)) / area, x = (u * a.x + w * b.x + (1 - u - w) * c.x - g.o.x) / g.h; int i = (int)ceil(x); if (i < g.nx) turn[max(i, 0) + sy * y + sz * z] += (byte)(area > 0 ? 1 : 255);
            }
        }
        for (int z = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) { int inside = 0, i = sy * y + sz * z; for (int x = 0; x < g.nx; x++, i++) { inside += (sbyte)turn[i]; f[i] = (inside != 0 ? -1f : 1f) * sqrt(f[i]); } }
        // the flat facets of the mesh go
        for (int p = 0; p < smooth; p++) for (int axis = 0; axis < 3; axis++) { int s = axis == 0 ? 1 : axis == 1 ? sy : sz; for (int i = 0; i < n; i++) other[i] = f[i]; for (int i = s; i < n - s; i++) f[i] = 0.25f * (other[i - s] + other[i + s]) + 0.5f * other[i]; }
        for (int i = 0; i < n; i++) { g.f[i] = f[i]; g.own[i] = 0; } Border(ref g);
    }
    static void Border(ref G g) { for (int z = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) for (int x = 0; x < g.nx; x++) if (x == 0 || y == 0 || z == 0 || x == g.nx - 1 || y == g.ny - 1 || z == g.nz - 1) { int i = x + g.nx * (y + g.ny * z); g.f[i] = max(g.f[i], 0.3f * g.h); } }
    // the same answer for the two triangles on either side of an edge
    static bool Left(double ay, double az, double by, double bz, double py, double pz) { bool turned = ay > by || ay == by && az > bz; double s = turned ? (ay - by) * (pz - bz) - (az - bz) * (py - by) : (by - ay) * (pz - az) - (bz - az) * (py - ay); return s > 0 != turned; }
    static float ToTriangle(float3 p, float3 a, float3 b, float3 c)
    {
        float3 ab = b - a, ac = c - a, ap = p - a; float d1 = dot(ab, ap), d2 = dot(ac, ap); if (d1 <= 0f && d2 <= 0f) return lengthsq(ap);
        float3 bp = p - b; float d3 = dot(ab, bp), d4 = dot(ac, bp); if (d3 >= 0f && d4 <= d3) return lengthsq(bp); float vc = d1 * d4 - d3 * d2; if (vc <= 0f && d1 >= 0f && d3 <= 0f) return lengthsq(ap - ab * (d1 / max(d1 - d3, 1e-20f)));
        float3 cp = p - c; float d5 = dot(ab, cp), d6 = dot(ac, cp); if (d6 >= 0f && d5 <= d6) return lengthsq(cp); float vb = d5 * d2 - d1 * d6; if (vb <= 0f && d2 >= 0f && d6 <= 0f) return lengthsq(ap - ac * (d2 / max(d2 - d6, 1e-20f)));
        float va = d3 * d6 - d5 * d4; if (va <= 0f && d4 - d3 >= 0f && d5 - d6 >= 0f) return lengthsq(bp - (c - b) * ((d4 - d3) / max(d4 - d3 + d5 - d6, 1e-20f))); float s = 1f / max(va + vb + vc, 1e-20f); return lengthsq(ap - ab * (vb * s) - ac * (vc * s));
    }

    // ---- aiming -------------------------------------------------------------------------------------------------------------------
    // Where a line meets the stone.
    public static bool Ray(StoneField s, V3 from, V3 way, float far, out V3 hit)
    {
        Check(s); float3 p; bool any; fixed (float* f = s.f, r = s.raw) fixed (byte* o = s.own) fixed (StoneCrack* c = s.cracks) { var g = Of(s, f, r, o, c); float3 a = from, d = way; any = Meets(ref g, ref a, ref d, far, &p) != 0; } hit = p; return any;
    }
    [BurstCompile] static int Meets(ref G g, ref float3 from, ref float3 way, float far, float3* hit)
    {
        float3 lo = g.o, hi = P(g, g.nx - 1, g.ny - 1, g.nz - 1), inv = 1f / select(way, 1e-9f, abs(way) < 1e-9f), a = (lo - from) * inv, b = (hi - from) * inv; float t = max(0f, cmax(min(a, b))), end = min(far, cmin(max(a, b))), last = t; *hit = from;
        for (int k = 0; k < 2000 && t < end; k++)
        {
            float f = At(g, g.f, from + way * t); if (f < 0f) { float l = last, h = t; for (int i = 0; i < 9; i++) { float m = 0.5f * (l + h); if (At(g, g.f, from + way * m) < 0f) h = m; else l = m; } *hit = from + way * h; return 1; }
            last = t; t += max(0.4f * g.h, 0.7f * f);
        }
        return 0;
    }
    public static bool Inside(StoneField s, V3 p) { Check(s); fixed (float* f = s.f, r = s.raw) fixed (byte* o = s.own) fixed (StoneCrack* c = s.cracks) return At(Of(s, f, r, o, c), f, p) < 0f; }
    // The nearest edge round a place on the stone, and the face beyond it. False: too far away.
    public static bool Look(StoneField s, V3 p, out StoneLook look)
    {
        Check(s); StoneLook l = default; bool any; fixed (float* f = s.f, r = s.raw) fixed (byte* o = s.own) fixed (StoneCrack* c = s.cracks) { var g = Of(s, f, r, o, c); float3 a = p; any = Looks(ref g, ref a, &l) != 0; } look = l; return any;
    }
    [BurstCompile] static int Looks(ref G g, ref float3 p, StoneLook* r)
    {
        float3 up = Unit(Slope(g, g.f, p, 0.004f), float3(0, 1, 0)), a = normalize(cross(up, abs(up.x) < 0.8f ? float3(1, 0, 0) : float3(0, 0, 1))), b = cross(up, a), face = up, edge = p; float best = 1e9f;
        for (int i = 0; i < 32; i++)
        {
            float t = i * PI / 16f; float3 go = a * cos(t) + b * sin(t), q = p, n = up; float end = min(best, 0.045f);
            for (float s = 0f; s < end; s += 0.001f)
            {
                q += go * 0.001f; n = Unit(Slope(g, g.f, q, 0.003f), n); q -= n * At(g, g.f, q); go = Unit(go - n * dot(go, n), go); if (dot(n, up) > 0.64f) continue;      // turned by 50 degrees: over the edge
                best = s; edge = q; float3 sum = 0f; for (int k = 0; k < 14; k++) { q += go * 0.001f; n = Unit(Slope(g, g.f, q, 0.004f), n); q -= n * At(g, g.f, q); go = Unit(go - n * dot(go, n), go); if (k > 3) sum += n; } face = Unit(sum, n); break;
            }
        }
        if (best > 1f) return 0; r->platform = up; r->face = face; r->edge = edge; r->depth = max(best, 0.0015f); r->angle = 180f - degrees(acos(clamp(dot(up, face), -1f, 1f))); return 1;
    }
    // Where a crack from `at` comes out again: down the face from the edge, `far` m at most. under: how deep under the skin the straight way there comes.
    public static bool End(StoneField s, V3 at, in StoneLook look, float far, out V3 end, out float under)
    {
        Check(s); StoneLook l = look; float3 e; float d; bool any; fixed (float* f = s.f, r = s.raw) fixed (byte* o = s.own) fixed (StoneCrack* c = s.cracks) { var g = Of(s, f, r, o, c); float3 p = at; any = Ends(ref g, ref p, &l, far, &e, &d) != 0; } end = e; under = d; return any;
    }
    [BurstCompile] static int Ends(ref G g, ref float3 p, StoneLook* l, float far, float3* end, float* deep)
    {
        const int most = 130; float3* way = stackalloc float3[most]; float3 up = l->platform, n = l->face, across = Unit(cross(n, up), float3(1, 0, 0)), q = l->edge, go = Unit(-up + n * dot(up, n), -up); int count = 0; *end = q; *deep = l->depth;
        for (; count < most && count * 0.001f < far; count++)
        {
            q += go * 0.001f; n = Unit(Slope(g, g.f, q, 0.003f), n); q -= n * clamp(At(g, g.f, q), -0.002f, 0.002f); float3 to = go - n * dot(go, n); to -= across * dot(to, across); to = Unit(to, go); if (dot(to, go) < 0.3f) break; go = to; way[count] = q;       // a sharp corner ends the face
            float3 d = q - p; float len = length(d); if (len < 1e-4f) continue; d /= len; float under = 0f; for (int i = 0; i <= count; i++) { float3 k = way[i] - p; under = max(under, length(k - d * dot(k, d))); } if (count > 5 && (under > 0.3f * len + 0.004f || dot(d, -up) < 0.56f)) break; *end = q; *deep = under;       // nor flatter than 34 degrees under the place struck: that leaves a shell with holes
        }
        return count > 3 ? 1 : 0;
    }
    // The line round the flake that would come off, `to.Length` points. A point is the place struck where the crack meets nothing.
    public static void Outline(StoneField s, in StoneCrack crack, V3[] to)
    {
        Check(s); var k = crack; fixed (float* f = s.f, r = s.raw) fixed (byte* o = s.own) fixed (StoneCrack* c = s.cracks) fixed (V3* t = to) { var g = Of(s, f, r, o, c); Outlines(ref g, ref k, (float3*)t, to.Length); }
    }
    static float3 On(in StoneCrack c, float x, float y) { float3 q = (float3)c.p + (float3)c.a * x + (float3)c.w * y; return q - (float3)c.o * Side(c, q); }
    [BurstCompile] static void Outlines(ref G g, ref StoneCrack c, float3* to, int n)
    {
        float x0 = min(0.15f * c.length, 0.01f); bool none = At(g, g.f, On(c, x0, 0f)) >= 0f;
        for (int i = 0; i < n; i++)
        {
            to[i] = c.p; if (none) continue; float t = 2f * PI * i / n, dx = cos(t), dy = sin(t), r = 0f; const float step = 0.0008f; while (r < 0.14f && At(g, g.f, On(c, x0 + dx * r, dy * r)) < 0f) r += step;
            float lo = r - step, hi = r; for (int j = 0; j < 6; j++) { float m = 0.5f * (lo + hi); if (At(g, g.f, On(c, x0 + dx * m, dy * m)) < 0f) lo = m; else hi = m; } to[i] = On(c, x0 + dx * hi, dy * hi);
        }
    }

    // ---- the blow --------------------------------------------------------------------------------------------------------------------
    // Marks what comes off. Returns the number of cells; box: the first and last cell of it, x y z.
    public static int Loosen(StoneField s, in StoneCrack crack, byte[] mark, int[] stack, int[] box)
    {
        Check(s); int n = s.nx * s.ny * s.nz; if (mark.Length < n || stack.Length < n || box.Length < 6) throw new IndexOutOfRangeException("StoneFast.Loosen"); var k = crack;
        fixed (float* f = s.f, r = s.raw) fixed (byte* o = s.own, m = mark) fixed (StoneCrack* c = s.cracks) fixed (int* st = stack, b = box) { var g = Of(s, f, r, o, c); return Loose(ref g, ref k, m, st, b); }
    }
    [BurstCompile] static int Loose(ref G g, ref StoneCrack c, [NoAlias] byte* mark, [NoAlias] int* st, [NoAlias] int* box)
    {
        int n = g.nx * g.ny * g.nz, sy = g.nx, sz = g.nx * g.ny, top = 0, count = 0; for (int i = 0; i < n; i++) mark[i] = 0; box[0] = g.nx; box[1] = g.ny; box[2] = g.nz; box[3] = box[4] = box[5] = 0;
        float3 s0 = c.pit != 0 ? (float3)c.p : (float3)c.p + (float3)c.o * (0.3f * c.depth) + (float3)c.a * min(0.12f * c.length, 0.012f); int3 m = (int3)((s0 - g.o) / g.h); for (int z = -2; z <= 3; z++) for (int y = -2; y <= 3; y++) for (int x = -2; x <= 3; x++) Try(g, c, mark, st, ref top, m.x + x, m.y + y, m.z + z);
        while (top > 0)
        {
            int i = st[--top], z = i / sz, y = (i - z * sz) / sy, x = i - z * sz - y * sy; count++; box[0] = min(box[0], x); box[1] = min(box[1], y); box[2] = min(box[2], z); box[3] = max(box[3], x); box[4] = max(box[4], y); box[5] = max(box[5], z);
            Try(g, c, mark, st, ref top, x - 1, y, z); Try(g, c, mark, st, ref top, x + 1, y, z); Try(g, c, mark, st, ref top, x, y - 1, z); Try(g, c, mark, st, ref top, x, y + 1, z); Try(g, c, mark, st, ref top, x, y, z - 1); Try(g, c, mark, st, ref top, x, y, z + 1);
        }
        return count;
    }
    static void Try(in G g, in StoneCrack c, byte* mark, int* st, ref int top, int x, int y, int z) { if (x < 1 || y < 1 || z < 1 || x >= g.nx - 1 || y >= g.ny - 1 || z >= g.nz - 1) return; int i = x + g.nx * (y + g.ny * z); if (mark[i] != 0 || g.f[i] >= 0f || Side(c, P(g, x, y, z)) <= 0f) return; mark[i] = 1; st[top++] = i; }

    // The flake as a stone of its own: `to` has its size and place already, and the parent's cracks with the new one (sign -1) last.
    public static void Flake(StoneField from, byte[] mark, StoneField to, int[] stack)
    {
        Check(from); Check(to); int n = from.nx * from.ny * from.nz, m = to.nx * to.ny * to.nz; if (mark.Length < n || stack.Length < m || to.count != from.count + 1) throw new IndexOutOfRangeException("StoneFast.Flake"); var label = new int[m];
        fixed (float* f = from.f, r = from.raw, f2 = to.f, r2 = to.raw) fixed (byte* o = from.own, k = mark, o2 = to.own) fixed (StoneCrack* c = from.cracks, c2 = to.cracks) fixed (int* st = stack, l = label) { var a = Of(from, f, r, o, c); var b = Of(to, f2, r2, o2, c2); Flakes(ref a, ref b, k); Crumbs(ref b, st, l); }
    }
    [BurstCompile] static void Flakes(ref G g, ref G to, [NoAlias] byte* mark)
    {
        int sy = g.nx, sz = g.nx * g.ny, id = to.count; float far = 3f * max(g.h, to.h); int* own = stackalloc int[8];
        for (int z = 0; z < to.nz; z++) for (int y = 0; y < to.ny; y++) for (int x = 0; x < to.nx; x++)
        {
            int i = x + to.nx * (y + to.ny * z); float3 p = P(to, x, y, z), q = (p - g.o) / g.h; float r = At(g, g.raw, p), f = At(g, g.f, p); to.raw[i] = r; int3 c = clamp((int3)q, 0, int3(g.nx, g.ny, g.nz) - 2); int k = c.x + sy * c.y + sz * c.z, at = g.own[k]; to.own[i] = (byte)at; if (f > far) { to.f[i] = f; continue; }
            // which faces are near: they are asked themselves, the grid would round the edges off
            if (f > -far) { int n = 0; f = -1f; for (int j = 0; j < 8; j++) { int w = g.own[k + (j & 1) + sy * ((j >> 1) & 1) + sz * (j >> 2)]; bool old = false; for (int e = 0; e < n; e++) old |= own[e] == w; if (old) continue; own[n++] = w; float v = Value(g, w, p); if (v > f) { f = v; at = w; } } }
            float s = -Side(to.c[id - 1], p); bool thin = Thin(to, f, s) && dot(Unit(Grad(g, at, p), 0f), Unit(Grad(to, id, p), 0f)) < -0.8f; float gap = f + s + 0.9f * to.h; if (s > f) { f = s; at = id; } if (thin) f = max(gap, 1e-3f * to.h);
            if (f < 0f && (mark[k] | mark[k + 1] | mark[k + sy] | mark[k + sy + 1] | mark[k + sz] | mark[k + sz + 1] | mark[k + sz + sy] | mark[k + sz + sy + 1]) == 0) f = 0.3f * to.h;
            to.f[i] = f; to.own[i] = (byte)at;
        }
        Border(ref to);
    }
    // Two faces less than a cell apart: there is nothing left between them. Without this the grid would leave teeth and holes there.
    static bool Thin(in G g, float f, float s) => f < 0f && s < 0f && f + s > -0.9f * g.h;
    // The stone loses what is marked. The crack is the last in its list (sign 1).
    public static void Cut(StoneField s, byte[] mark, int[] stack, int[] box)
    {
        Check(s); int n = s.nx * s.ny * s.nz; if (mark.Length < n || stack.Length < n || box.Length < 6 || s.count < 1) throw new IndexOutOfRangeException("StoneFast.Cut"); var label = new int[n];
        fixed (float* f = s.f, r = s.raw) fixed (byte* o = s.own, m = mark) fixed (StoneCrack* c = s.cracks) fixed (int* st = stack, l = label, b = box) { var g = Of(s, f, r, o, c); Cuts(ref g, m, st, b); Crumbs(ref g, st, l); }
    }
    [BurstCompile] static void Cuts(ref G g, [NoAlias] byte* mark, [NoAlias] int* st, [NoAlias] int* box)
    {
        const int beside = 4; for (int z = max(box[2] - beside, 1); z <= min(box[5] + beside, g.nz - 2); z++) for (int y = max(box[1] - beside, 1); y <= min(box[4] + beside, g.ny - 2); y++) for (int x = max(box[0] - beside, 1); x <= min(box[3] + beside, g.nx - 2); x++)
        {
            int i = x + g.nx * (y + g.ny * z); if (g.f[i] >= 0f || g.f[i] < -0.9f * g.h) continue; float3 p = P(g, x, y, z); float s = Side(g.c[g.count - 1], p); if (Thin(g, g.f[i], s) && dot(Unit(Grad(g, g.own[i], p), 0f), Unit(Grad(g, g.count, p), 0f)) < -0.8f) g.f[i] = max(g.f[i] + s + 0.9f * g.h, 1e-3f * g.h);
        }
        // a flake runs out thinner than a cell: from what is marked on, the crack is followed as long as it lies just under the skin
        int sy = g.nx, sz = g.nx * g.ny, id = g.count, top = 0, n = g.nx * g.ny * g.nz; float thin = 1.8f * g.h; for (int i = 0; i < n; i++) if (mark[i] != 0) { st[top++] = i; Take(ref g, id, i, sy, sz); }
        while (top > 0)
        {
            int i = st[--top], z = i / sz, y = (i - z * sz) / sy, x = i - z * sz - y * sy;
            for (int c = -1; c <= 1; c++) for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++)
            {
                int u = x + a, v = y + b, w = z + c; if (u < 1 || v < 1 || w < 1 || u > g.nx - 2 || v > g.ny - 2 || w > g.nz - 2) continue; int j = u + sy * v + sz * w; if (mark[j] != 0) continue; float s = Side(g.c[id - 1], P(g, u, v, w)), f = g.f[j]; if (s <= f || s > thin || f > thin || f < -thin) continue; float3 at = P(g, u, v, w); if (dot(Unit(Grad(g, g.own[j], at), 0f), Unit(Grad(g, id, at), 0f)) < 0.75f) continue;        // only along the skin: where it crosses it, it would cut a groove
                mark[j] = 2; st[top++] = j; g.f[j] = s; g.own[j] = (byte)id;
            }
        }
    }
    static void Take(ref G g, int id, int i, int sy, int sz) { int z = i / sz, y = (i - z * sz) / sy, x = i - z * sz - y * sy; float s = Side(g.c[id - 1], P(g, x, y, z)); if (s > g.f[i]) { g.f[i] = s; g.own[i] = (byte)id; } }
    // Only the largest piece that hangs together stays.
    [BurstCompile] static void Crumbs(ref G g, [NoAlias] int* st, [NoAlias] int* label)
    {
        int n = g.nx * g.ny * g.nz, sy = g.nx, sz = g.nx * g.ny, id = 0, best = 0, most = 0; float* f = g.f; int* go = stackalloc int[6]; go[0] = -1; go[1] = 1; go[2] = -sy; go[3] = sy; go[4] = -sz; go[5] = sz;
        for (int i = 0; i < n; i++) { if (f[i] >= 0f || label[i] != 0) continue; id++; int top = 0, c = 0; st[top++] = i; label[i] = id; while (top > 0) { int k = st[--top]; c++; for (int d = 0; d < 6; d++) { int j = k + go[d]; if (j >= 0 && j < n && f[j] < 0f && label[j] == 0) { label[j] = id; st[top++] = j; } } } if (c > most) { most = c; best = id; } }
        if (id > 1) for (int i = 0; i < n; i++) if (label[i] != 0 && label[i] != best) f[i] = 0.3f * g.h;
    }

    // How many holes go through a stone that hangs together (Euler's count over its cells).
    public static int Holes(StoneField s) { Check(s); fixed (float* f = s.f, r = s.raw) fixed (byte* o = s.own) fixed (StoneCrack* c = s.cracks) { var g = Of(s, f, r, o, c); return 1 - Euler(ref g); } }
    [BurstCompile] static int Euler(ref G g)
    {
        int sy = g.nx, sz = g.nx * g.ny, sum = 0; float* f = g.f;       // the grid's border is always outside
        for (int z = 1; z < g.nz; z++) for (int y = 1; y < g.ny; y++) for (int x = 1; x < g.nx; x++)
        {
            int i = x + sy * y + sz * z; bool a = f[i] < 0f, b = f[i - 1] < 0f, c = f[i - sy] < 0f, d = f[i - 1 - sy] < 0f, e = f[i - sz] < 0f, h = f[i - 1 - sz] < 0f, k = f[i - sy - sz] < 0f, l = f[i - 1 - sy - sz] < 0f;
            sum += math.select(0, 1, a | b | c | d | e | h | k | l) - math.select(0, 1, a | c | e | k) - math.select(0, 1, a | b | e | h) - math.select(0, 1, a | b | c | d) + math.select(0, 1, a | e) + math.select(0, 1, a | c) + math.select(0, 1, a | b) - math.select(0, 1, a);
        }
        return sum;
    }
    // A wall too thin to hold: what lies more than `reach` cells from the body of the stone, or hangs on it by a thin neck only. The body is where it is thicker than 2 `thin` cells. below: only parts of fewer cells, to go through them by size. The largest such part is marked, with the place and the way out for the break; number of cells, 0: none.
    public static int Weak(StoneField s, byte[] mark, int[] stack, int[] box, float thin, int reach, int below, out V3 at, out V3 way)
    {
        Check(s); int n = s.nx * s.ny * s.nz; if (mark.Length < n || stack.Length < n || box.Length < 6) throw new IndexOutOfRangeException("StoneFast.Weak"); var label = new int[n]; float3* r = stackalloc float3[2]; int got;
        fixed (float* f = s.f, raw = s.raw) fixed (byte* o = s.own, m = mark) fixed (StoneCrack* c = s.cracks) fixed (int* st = stack, l = label, b = box) { var g = Of(s, f, raw, o, c); got = Weaks(ref g, m, st, l, b, thin, reach, below, r); } at = r[0]; way = r[1]; return got;
    }
    [BurstCompile] static int Weaks(ref G g, [NoAlias] byte* mark, [NoAlias] int* st, [NoAlias] int* label, [NoAlias] int* box, float thin, int reach, int below, float3* to)
    {
        int n = g.nx * g.ny * g.nz, sy = g.nx, sz = g.nx * g.ny, id = 0, best = 0, most = 0; float* f = g.f; float core = -thin * g.h; int* go = stackalloc int[6]; go[0] = -1; go[1] = 1; go[2] = -sy; go[3] = sy; go[4] = -sz; go[5] = sz; for (int i = 0; i < n; i++) mark[i] = 0;
        for (int i = 0; i < n; i++) { if (f[i] >= core || label[i] != 0) continue; id++; int top = 0, c = 0; st[top++] = i; label[i] = id; while (top > 0) { int k = st[--top]; c++; for (int d = 0; d < 6; d++) { int j = k + go[d]; if (j >= 0 && j < n && f[j] < core && label[j] == 0) { label[j] = id; st[top++] = j; } } } if (c > most) { most = c; best = id; } }
        if (most < 40) return 0;        // thin all over
        // what the body holds: some cells round it
        int from = 0, end = 0; for (int i = 0; i < n; i++) { if (label[i] == best) { label[i] = -1; st[end++] = i; } else label[i] = 0; }
        for (int step = 0; step < reach; step++) { int stop = end; for (; from < stop; from++) for (int d = 0; d < 6; d++) { int j = st[from] + go[d]; if (j >= 0 && j < n && f[j] < 0f && label[j] == 0) { label[j] = -1; st[end++] = j; } } }
        id = most = best = 0; for (int i = 0; i < n; i++) { if (f[i] >= 0f || label[i] != 0) continue; id++; int top = 0, c = 0; st[top++] = i; label[i] = id; while (top > 0) { int k = st[--top]; c++; for (int d = 0; d < 6; d++) { int j = k + go[d]; if (j >= 0 && j < n && f[j] < 0f && label[j] == 0) { label[j] = id; st[top++] = j; } } } if (c > most && c < below) { most = c; best = id; } }
        if (most < 12) return 0;
        box[0] = g.nx; box[1] = g.ny; box[2] = g.nz; box[3] = box[4] = box[5] = 0; float3 seam = 0f, middle = 0f; float seams = 0f;
        for (int i = 0; i < n; i++)
        {
            if (label[i] != best) continue; mark[i] = 1; int z = i / sz, y = (i - z * sz) / sy, x = i - z * sz - y * sy; box[0] = min(box[0], x); box[1] = min(box[1], y); box[2] = min(box[2], z); box[3] = max(box[3], x); box[4] = max(box[4], y); box[5] = max(box[5], z);
            float3 q = P(g, x, y, z); middle += q; for (int d = 0; d < 6; d++) { int j = i + go[d]; if (j >= 0 && j < n && label[j] == -1) { seam += q; seams++; break; } }
        }
        if (seams == 0f) { to[0] = middle / most; to[1] = float3(0, 1, 0); return most; } to[0] = seam / seams; to[1] = Unit(middle / most - to[0], float3(0, 1, 0)); to[0] -= to[1] * g.h; return most;
    }

    // ---- the skin -----------------------------------------------------------------------------------------------------------------------
    struct Corner { public float3 p, far; public int first; public int sharp; /* 2: a thin rim */ }                             // one for each cell the skin goes through; first: its corners in the mesh, one for each face it belongs to
    struct Cross { public float3 p; public int own; }                                                  // where the skin meets a grid line
    [ThreadStatic] static int[] s_cell, s_line, s_next; [ThreadStatic] static Corner[] s_corner; [ThreadStatic] static Cross[] s_cross;
    static void Room<T>(ref T[] a, int n) { if (a == null || a.Length < n) a = new T[Math.Max(n + n / 4, 1024)]; }

    // Dual contouring: a corner in every cell the skin goes through, drawn onto the line where faces meet. Faces do not share corners, so edges stay crisp.
    public static void Mesh(StoneField s, StoneMesh to)
    {
        Check(s); int n = s.nx * s.ny * s.nz; Room(ref s_cell, n); Room(ref s_line, 3 * n); int cells, lines;
        fixed (float* f = s.f, r = s.raw) fixed (byte* o = s.own) fixed (StoneCrack* c = s.cracks) fixed (int* cell = s_cell, line = s_line)
        {
            var g = Of(s, f, r, o, c); int* got = stackalloc int[4]; Count(ref g, got); lines = got[0]; cells = got[1]; Room(ref s_cross, lines); Room(ref s_corner, cells); Room(ref to.v, 4 * cells); Room(ref to.n, 4 * cells); Room(ref to.at, 4 * cells); Room(ref to.own, 4 * cells); Room(ref s_next, 4 * cells); Room(ref to.t, 6 * lines); Room(ref to.rim, 3 * cells);
            fixed (Cross* x = s_cross) fixed (Corner* k = s_corner) fixed (V3* v = to.v, m = to.n) fixed (UnityEngine.Vector4* a = to.at) fixed (byte* w = to.own) fixed (int* next = s_next, t = to.t) fixed (StoneRim* rim = to.rim)
            { Lines(ref g, line, x); Corners(ref g, cell, line, x, k); Even(ref g, cell, k, next, 4 * cells); Faces(ref g, cell, line, x, k, (float3*)v, (float3*)m, (float4*)a, w, next, 4 * cells, t, got); to.verts = got[0]; to.tris = got[1]; Rims(ref g, cell, line, x, k, rim, 3 * cells, got); to.rims = got[0]; }
        }
    }
    static int Mask(float* f, int i, int sy, int sz) { int m = 0; if (f[i] < 0f) m |= 1; if (f[i + 1] < 0f) m |= 2; if (f[i + sy] < 0f) m |= 4; if (f[i + sy + 1] < 0f) m |= 8; if (f[i + sz] < 0f) m |= 16; if (f[i + sz + 1] < 0f) m |= 32; if (f[i + sz + sy] < 0f) m |= 64; if (f[i + sz + sy + 1] < 0f) m |= 128; return m; }
    [BurstCompile] static void Count(ref G g, int* got)
    {
        int sy = g.nx, sz = g.nx * g.ny, lines = 0, cells = 0; float* f = g.f;
        for (int z = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) { int i = sy * y + sz * z; for (int x = 0; x < g.nx; x++, i++) { bool a = f[i] < 0f; if (x < g.nx - 1 && a != f[i + 1] < 0f) lines++; if (y < g.ny - 1 && a != f[i + sy] < 0f) lines++; if (z < g.nz - 1 && a != f[i + sz] < 0f) lines++; if (x < g.nx - 1 && y < g.ny - 1 && z < g.nz - 1) { int m = Mask(f, i, sy, sz); if (m != 0 && m != 255) cells++; } } }
        got[0] = lines; got[1] = cells;
    }
    [BurstCompile] static void Lines(ref G g, [NoAlias] int* line, [NoAlias] Cross* to)
    {
        int sy = g.nx, sz = g.nx * g.ny, n = 0; float* f = g.f; int* step = stackalloc int[3]; step[0] = 1; step[1] = sy; step[2] = sz;
        for (int z = 0; z < g.nz; z++) for (int y = 0; y < g.ny; y++) for (int x = 0; x < g.nx; x++)
        {
            int i = x + sy * y + sz * z; bool a = f[i] < 0f;
            for (int d = 0; d < 3; d++)
            {
                if ((d == 0 ? x == g.nx - 1 : d == 1 ? y == g.ny - 1 : z == g.nz - 1) || a == f[i + step[d]] < 0f) continue; int j = i + step[d], ka = g.own[i], kb = g.own[j]; float3 pa = P(g, x, y, z), pb = pa + float3(d == 0 ? g.h : 0f, d == 1 ? g.h : 0f, d == 2 ? g.h : 0f);
                // of the two faces near, the one the stone ends at first
                float t = Root(g, ka, pa, pb, a); int own = ka; if (kb != ka) { float u = Root(g, kb, pa, pb, a); if (a ? u < t : u > t) { t = u; own = kb; } } if (t < 0f || t > 1f) { t = Worn(g, i, j, pa, pb, out own); }
                float3 p = lerp(pa, pb, clamp(t, 0f, 1f)); line[3 * i + d] = n; to[n++] = new Cross { p = p, own = own };
            }
        }
    }
    // Neither face ends it: it was too thin there (Thin). The line where the two are 0.9 cells apart.
    static float Worn(in G g, int i, int j, float3 pa, float3 pb, out int own)
    {
        int sy = g.nx, sz = g.nx * g.ny, n = g.nx * g.ny * g.nz, k = g.own[i], o = g.own[j]; own = k; int* go = stackalloc int[6]; go[0] = -1; go[1] = 1; go[2] = -sy; go[3] = sy; go[4] = -sz; go[5] = sz;
        for (int d = 0; d < 6 && o == k; d++) { int a = i + go[d], b = j + go[d]; if (a >= 0 && a < n && g.own[a] != k) o = g.own[a]; else if (b >= 0 && b < n && g.own[b] != k) o = g.own[b]; }
        float t = g.f[i] / (g.f[i] - g.f[j]); if (o == k) return t; float u = Value(g, k, pa) + Value(g, o, pa) + 0.9f * g.h, v = Value(g, k, pb) + Value(g, o, pb) + 0.9f * g.h; if (u < 0f != v < 0f) t = u / (u - v); if (Value(g, o, lerp(pa, pb, t)) > Value(g, k, lerp(pa, pb, t))) own = o; return t;
    }
    // Where along a..b a face goes through 0, 0..1. Outside that: it does not (then the stone does not end at it here).
    static float Root(in G g, int own, float3 a, float3 b, bool inA)
    {
        float u = Value(g, own, a), v = Value(g, own, b), lo = 0f, hi = 1f, none = inA ? 2f : -1f; if (u < 0f == v < 0f) return none; float t = u / (u - v); if (own == 0) return t;
        for (int k = 0; k < 3; k++) { float m = Value(g, own, lerp(a, b, t)); if (m < 0f == u < 0f) { lo = t; u = m; } else { hi = t; v = m; } t = u == v ? 0.5f * (lo + hi) : lerp(lo, hi, u / (u - v)); } return t;
    }
    [BurstCompile] static void Corners(ref G g, [NoAlias] int* cell, [NoAlias] int* line, [NoAlias] Cross* cross, [NoAlias] Corner* to)
    {
        int sy = g.nx, sz = g.nx * g.ny, count = 0; float* f = g.f; int* who = stackalloc int[12]; float3* ns = stackalloc float3[12];
        for (int z = 0; z < g.nz - 1; z++) for (int y = 0; y < g.ny - 1; y++) for (int x = 0; x < g.nx - 1; x++)
        {
            int i = x + sy * y + sz * z, m = Mask(f, i, sy, sz); if (m == 0 || m == 255) continue; float3 mid = 0f; int n = 0, kinds = 0;
            for (int k = 0; k < 8; k++) for (int d = 0; d < 3; d++)
            {
                if ((k >> d & 1) != 0) continue; int j = k | 1 << d; if ((m >> k & 1) == (m >> j & 1)) continue; Cross c = cross[line[3 * (i + (k & 1) + sy * (k >> 1 & 1) + sz * (k >> 2)) + d]]; mid += c.p; n++;
                int e = 0; while (e < kinds && who[e] != c.own) e++; if (e == kinds) { who[kinds] = c.own; ns[kinds++] = c.p; } 
            }
            mid /= n; float3 p = mid; float least = 1f; if (kinds > 1) for (int a = 0; a < kinds; a++) ns[a] = Unit(Grad(g, who[a], ns[a]), 0f); for (int a = 0; a < kinds; a++) for (int b = 0; b < a; b++) least = min(least, dot(ns[a], ns[b]));
            bool sharp = least < 0.94f; float reach = (least < -0.2f ? 2.6f : 0.9f) * g.h;
            // onto the faces, all of them at once where they meet: least steps that bring every one to 0
            for (int step = 0; step < (sharp ? 5 : 1); step++)
            {
                float3x3 A = float3x3(1e-2f, 0, 0, 0, 1e-2f, 0, 0, 0, 1e-2f); float3 r = 0f; for (int e = 0; e < kinds; e++) { float3 s = Grad(g, who[e], p); float l = length(s); if (l < 1e-3f) continue; s /= l; float v = clamp(Value(g, who[e], p) / l, -g.h, g.h); A.c0 += s * s.x; A.c1 += s * s.y; A.c2 += s * s.z; r -= s * v; }
                p += Solve(A, r); float3 off = p - mid; float far = length(off); if (far > reach) p = mid + off * (reach / far);
            }
            if (!all(isfinite(p))) p = mid; cell[i] = count; to[count++] = new Corner { p = p, first = -1, sharp = least < -0.8f ? 2 : sharp ? 1 : 0 };
        }
    }
    // Thin rims end where the grid happens to find them: even the line out along itself.
    [BurstCompile] static void Even(ref G g, [NoAlias] int* cell, [NoAlias] Corner* k, [NoAlias] int* list, int room)
    {
        int sy = g.nx, sz = g.nx * g.ny, n = 0; float* f = g.f;
        for (int z = 1; z < g.nz - 2; z++) for (int y = 1; y < g.ny - 2; y++) for (int x = 1; x < g.nx - 2; x++) { int i = x + sy * y + sz * z, m = Mask(f, i, sy, sz); if (m != 0 && m != 255 && k[cell[i]].sharp == 2 && n < room) list[n++] = i; }
        for (int pass = 0; pass < 6; pass++)
        {
            for (int e = 0; e < n; e++)
            {
                float3 sum = 0f; float w = 0f; for (int c = -1; c <= 1; c++) for (int b = -1; b <= 1; b++) for (int a = -1; a <= 1; a++) { int j = list[e] + a + sy * b + sz * c, m = Mask(f, j, sy, sz); if (m == 0 || m == 255 || k[cell[j]].sharp != 2) continue; sum += k[cell[j]].p; w += 1f; }
                k[cell[list[e]]].far = sum / w;
            }
            for (int e = 0; e < n; e++) { Corner* c = k + cell[list[e]]; c->p = lerp(c->p, c->far, 0.6f); }
        }
    }
    static float3 Solve(float3x3 A, float3 r) { float3 a = cross(A.c1, A.c2), b = cross(A.c2, A.c0), c = cross(A.c0, A.c1); float d = dot(A.c0, a); return abs(d) > 1e-12f ? (a * r.x + b * r.y + c * r.z) / d : 0f; }

    [BurstCompile] static void Faces(ref G g, [NoAlias] int* cell, [NoAlias] int* line, [NoAlias] Cross* cross, [NoAlias] Corner* k, [NoAlias] float3* v, [NoAlias] float3* n, [NoAlias] float4* at, [NoAlias] byte* own, [NoAlias] int* next, int room, [NoAlias] int* t, int* got)
    {
        int sy = g.nx, sz = g.nx * g.ny, verts = 0, tris = 0; float* f = g.f; int* q = stackalloc int[4];
        for (int z = 0; z < g.nz - 1; z++) for (int y = 0; y < g.ny - 1; y++) for (int x = 0; x < g.nx - 1; x++) for (int d = 0; d < 3; d++)
        {
            int i = x + sy * y + sz * z, s = d == 0 ? 1 : d == 1 ? sy : sz, u = d == 0 ? sy : d == 1 ? sz : 1, w = d == 0 ? sz : d == 1 ? 1 : sy; if (d == 0 ? y == 0 || z == 0 : d == 1 ? z == 0 || x == 0 : x == 0 || y == 0) continue; bool a = f[i] < 0f; if (a == f[i + s] < 0f) continue;
            Cross c = cross[line[3 * i + d]]; int c0 = cell[i - u - w], c1 = cell[i - w], c2 = cell[i], c3 = cell[i - u]; if (!a) { int e = c1; c1 = c3; c3 = e; }
            q[0] = Vertex(g, k, c0, c.own, v, n, at, own, next, ref verts, room); q[1] = Vertex(g, k, c1, c.own, v, n, at, own, next, ref verts, room); q[2] = Vertex(g, k, c2, c.own, v, n, at, own, next, ref verts, room); q[3] = Vertex(g, k, c3, c.own, v, n, at, own, next, ref verts, room);
            // the diagonal that leaves both halves facing outwards best
            float3 up = n[q[0]] + n[q[1]] + n[q[2]] + n[q[3]];
            float one = min(Facing(v[q[0]], v[q[1]], v[q[2]], up), Facing(v[q[0]], v[q[2]], v[q[3]], up)), two = min(Facing(v[q[1]], v[q[2]], v[q[3]], up), Facing(v[q[1]], v[q[3]], v[q[0]], up)); int r = one >= two ? 0 : 1;
            t[tris++] = q[r]; t[tris++] = q[r + 1]; t[tris++] = q[r + 2]; t[tris++] = q[r]; t[tris++] = q[r + 2]; t[tris++] = q[(r + 3) & 3];
        }
        got[0] = verts; got[1] = tris;
    }
    static float Facing(float3 a, float3 b, float3 c, float3 n) { float3 m = cross(b - a, c - a); float l = length(m); return l > 1e-12f ? dot(m / l, n) : 0f; }
    static int Vertex(in G g, Corner* k, int c, int who, float3* v, float3* n, float4* at, byte* own, int* next, ref int verts, int room)
    {
        int last = -1; for (int i = k[c].first; i >= 0; i = next[i]) { if (own[i] == who) return i; last = i; } if (verts >= room) return max(last, 0);
        float3 p = k[c].p; v[verts] = p; n[verts] = Unit(Grad(g, who, p), float3(0, 1, 0)); at[verts] = float4(p, who == 0 ? 0f : max(0f, -At(g, g.raw, p))); own[verts] = (byte)who; next[verts] = -1; if (last < 0) k[c].first = verts; else next[last] = verts; return verts++;
    }

    // ---- the edges ------------------------------------------------------------------------------------------------------------------------
    // Pieces of line between neighbouring cells where two faces of the stone meet at less than 100 degrees.
    [BurstCompile] static void Rims(ref G g, [NoAlias] int* cell, [NoAlias] int* line, [NoAlias] Cross* cross, [NoAlias] Corner* k, [NoAlias] StoneRim* to, int room, int* got)
    {
        int sy = g.nx, sz = g.nx * g.ny, n = 0; float* f = g.f; int* step = stackalloc int[3]; step[0] = 1; step[1] = sy; step[2] = sz; int* e = stackalloc int[4];
        for (int z = 1; z < g.nz - 2; z++) for (int y = 1; y < g.ny - 2; y++) for (int x = 1; x < g.nx - 2; x++) for (int d = 0; d < 3; d++)
        {
            int i = x + sy * y + sz * z, j = i + step[d], b = (d + 1) % 3, c = (d + 2) % 3, u = step[b], w = step[c]; bool s0 = f[j] < 0f, s1 = f[j + u] < 0f, s2 = f[j + w] < 0f, s3 = f[j + u + w] < 0f; if (s0 == s1 && s1 == s2 && s2 == s3) continue;
            int m = 0; if (s0 != s1) e[m++] = line[3 * j + b]; if (s2 != s3) e[m++] = line[3 * (j + w) + b]; if (s0 != s2) e[m++] = line[3 * j + c]; if (s1 != s3) e[m++] = line[3 * (j + u) + c];
            int o0 = cross[e[0]].own, o1 = -1; for (int h = 1; h < m; h++) if (cross[e[h]].own != o0) o1 = cross[e[h]].own; if (o1 < 0) continue; Corner p = k[cell[i]], q = k[cell[j]]; if (p.sharp == 0 || q.sharp == 0 || n >= room) continue;
            float3 mid = 0.5f * (p.p + q.p), n0 = Unit(Grad(g, o0, mid), 0f), n1 = Unit(Grad(g, o1, mid), 0f); float angle = 180f - degrees(acos(clamp(dot(n0, n1), -1f, 1f))); if (angle > 100f) continue; float3 outer = Unit(n0 + n1, 0f), flat = Unit(n0 - n1, 0f);
            // how thick the stone is 4 mm behind it: what one feels of an edge
            const float back = 0.004f; float3 behind = mid - outer * back; float thick = 0f; for (int side = -1; side <= 1; side += 2) for (float r = 0f; r < 0.012f; r += 0.0004f) { if (At(g, g.f, behind + flat * (side * r)) >= 0f) break; thick += 0.0004f; }
            angle = max(angle, 2f * degrees(atan(0.5f * thick / back))); int young = max(o0, o1); to[n++] = new StoneRim { a = p.p, b = q.p, way = outer, from = cell[i], to = cell[j], angle = angle, born = young > 0 ? g.c[young - 1].born : 0f };
        }
        got[0] = n;
    }

    // ---- weight ---------------------------------------------------------------------------------------------------------------------------
    // to: volume (m3), middle x y z, then the spread about it xx yy zz xy yz zx (m2).
    public static void Weigh(StoneMesh m, float[] to) { if (to.Length < 10 || m.v.Length < m.verts || m.t.Length < m.tris) throw new IndexOutOfRangeException("StoneFast.Weigh"); fixed (V3* v = m.v) fixed (int* t = m.t) fixed (float* o = to) Weighs((float3*)v, t, m.tris, o); }
    [BurstCompile] static void Weighs([NoAlias] float3* v, [NoAlias] int* t, int n, [NoAlias] float* to)
    {
        double V = 0; double3 mid = 0, sq = 0, mix = 0, at = n > 0 ? (double3)v[t[0]] : 0;
        for (int i = 0; i < n; i += 3) { double3 a = (double3)v[t[i]] - at, b = (double3)v[t[i + 1]] - at, c = (double3)v[t[i + 2]] - at, s = a + b + c; double d = dot(a, cross(b, c)) / 6; V += d; mid += d * s / 4; sq += d / 20 * (a * a + b * b + c * c + s * s); mix += d / 20 * (a * a.yzx + b * b.yzx + c * c.yzx + s * s.yzx); }
        if (V < 1e-12) { for (int i = 0; i < 10; i++) to[i] = 0f; return; } mid /= V; sq = sq / V - mid * mid; mix = mix / V - mid * mid.yzx; double3 m = mid + at; to[0] = (float)V; to[1] = (float)m.x; to[2] = (float)m.y; to[3] = (float)m.z; to[4] = (float)sq.x; to[5] = (float)sq.y; to[6] = (float)sq.z; to[7] = (float)mix.x; to[8] = (float)mix.y; to[9] = (float)mix.z;
    }
}
