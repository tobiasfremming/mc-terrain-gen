using System;
using Unity.Burst;
using UnityEngine;

// The solver of Scripts/Break: rigid cells held by springs over their shared faces, at rest under a load. BREAK.md says how it works.

// One shared face, a joint between two parts, or a cell standing on the ground (b = -1).
public struct BreakLink
{
    public int a, b;
    public Vector3 at, n, u, v;             // its middle; n from a to b, u and v in the face
    public Vector3 ra, rb;                  // from the cells' middles to `at`
    public float pull, slide;               // N/m along n, N/m in the face
    public float twist, bendU, bendV;       // N m per radian about n, u, v
    public int gone;
}

// A sparse Cholesky factor in blocks of 6 x 6, column by column, the diagonal block first (kept as its inverse).
public sealed class BreakFactor
{
    public int n; public int[] order, place;            // order[k]: the cell eliminated as number k; place: the other way round
    public int[] start, row; public double[] val; public int[] aa, bb, ab;      // where each link's blocks go; ab below 0: ~position, stored turned over
    internal int[] first, next, at, map;
}

[BurstCompile]
public static unsafe class BreakFast
{
    // The stiffness of all links that still hold, factored. False: something hangs loose. `soft` (N/m) holds every cell a little: for a piece in the air.
    public static bool Factor(BreakFactor f, BreakLink[] links, int count, float soft)
    {
        int n = f.n; if (links.Length < count || f.aa.Length < count || f.bb.Length < count || f.ab.Length < count || f.start.Length < n + 1 || f.val.Length < 36 * f.start[n] || f.row.Length < f.start[n]) throw new ArgumentException("BreakFast.Factor: arrays too short");
        if (f.first == null || f.first.Length < n) { f.first = new int[n]; f.next = new int[n]; f.at = new int[n]; f.map = new int[n]; }
        fixed (BreakLink* l = links) fixed (int* aa = f.aa, bb = f.bb, ab = f.ab, start = f.start, row = f.row, first = f.first, next = f.next, at = f.at, map = f.map) fixed (double* val = f.val)
            return Assemble(l, count, aa, bb, ab, n, start, val, soft) != 0 && Cholesky(n, start, row, val, first, next, at, map) != 0;
    }

    // Conjugate gradients on the links as they are now, with an older factor as the guess: each link broken since then costs an iteration or two at most.
    // x: start value in, answer out (6 a cell: move, turn). off: cells that are no longer there. room: 30 n numbers. Returns the iterations.
    public static int Solve(BreakFactor f, BreakLink[] links, int count, byte[] off, double[] load, double[] x, double[] room, float soft, double close, int most)
    {
        int n = f.n; if (links.Length < count || off.Length < n || load.Length < 6 * n || x.Length < 6 * n || room.Length < 30 * n) throw new ArgumentException("BreakFast.Solve: arrays too short");
        for (int i = 0; i < count; i++) if ((uint)links[i].a >= (uint)n || links[i].b >= n) throw new ArgumentException("BreakFast.Solve: a link to no cell");
        fixed (BreakLink* l = links) fixed (int* place = f.place, start = f.start, row = f.row) fixed (byte* o = off) fixed (double* val = f.val, b = load, px = x, w = room) return Gradients(n, place, start, row, val, l, count, o, b, px, w, soft, close, most);
    }

    // ---- a rough crack -------------------------------------------------------------------------------------------------------

    // Metres from a rough, slightly bent crack through `at` with normal n, for every point of a grid that lies within `near` of the solid f; elsewhere the plain plane.
    public static void Crack(float[] to, float[] f, float near, int nx, int ny, int nz, Vector3 lo, float h, Vector3 at, Vector3 n, float size, float rough, int seed)
    {
        if (to.Length < nx * ny * nz || f.Length < nx * ny * nz) throw new ArgumentException("BreakFast.Crack: arrays too short"); fixed (float* o = to, g = f) CrackField(o, g, near, nx, ny, nz, &lo, h, &at, &n, size, rough, seed);
    }
    [BurstCompile]
    static void CrackField(float* o, float* f, float near, int nx, int ny, int nz, Vector3* lo, float h, Vector3* at, Vector3* n, float size, float rough, int seed)
    {
        float wide = 0.2f * size + 3f * rough + 2f * h, a = 1.5f / size, b = 4.5f / size, c = 13f / size, zero = 0.10f * size * Noise(at->x * a, at->y * a, at->z * a, seed) + rough * (Noise(at->x * b, at->y * b, at->z * b, seed + 1) + 0.45f * Noise(at->x * c, at->y * c, at->z * c, seed + 2)); int i = 0;
        for (int z = 0; z < nz; z++) for (int y = 0; y < ny; y++) for (int x = 0; x < nx; x++, i++)
        {
            float px = lo->x + x * h, py = lo->y + y * h, pz = lo->z + z * h, d = (px - at->x) * n->x + (py - at->y) * n->y + (pz - at->z) * n->z; if (f[i] < near && d < wide && d > -wide) d += 0.10f * size * Noise(px * a, py * a, pz * a, seed) + rough * (Noise(px * b, py * b, pz * b, seed + 1) + 0.45f * Noise(px * c, py * c, pz * c, seed + 2)) - zero; o[i] = d;
        }
    }
    static float Corner(int x, int y, int z, int k) { uint h = (uint)(x * 73856093 ^ y * 19349663 ^ z * 83492791) + (uint)k * 2654435761u; h ^= h >> 15; h *= 2246822519u; h ^= h >> 13; h *= 3266489917u; h ^= h >> 16; return (h & 0xffffff) * (2f / 16777215f) - 1f; }
    static float Noise(float px, float py, float pz, int k)
    {
        int x = (int)px, y = (int)py, z = (int)pz; if (px < x) x--; if (py < y) y--; if (pz < z) z--; float u = px - x, v = py - y, w = pz - z; u *= u * (3f - 2f * u); v *= v * (3f - 2f * v); w *= w * (3f - 2f * w);
        float a = Corner(x, y, z, k), b = Corner(x, y + 1, z, k), c = Corner(x, y, z + 1, k), d = Corner(x, y + 1, z + 1, k); a += (Corner(x + 1, y, z, k) - a) * u; b += (Corner(x + 1, y + 1, z, k) - b) * u; c += (Corner(x + 1, y, z + 1, k) - c) * u; d += (Corner(x + 1, y + 1, z + 1, k) - d) * u; a += (b - a) * v; c += (d - c) * v; return a + (c - a) * w;
    }

    // ---- assembling ----------------------------------------------------------------------------------------------------------

    [BurstCompile]
    static int Assemble(BreakLink* links, int count, int* aa, int* bb, int* ab, int n, int* start, double* val, float soft)
    {
        for (int i = 0; i < 36 * start[n]; i++) val[i] = 0; for (int k = 0; k < n; k++) for (int i = 0; i < 6; i++) val[36 * start[k] + 7 * i] = i < 3 ? soft : 0.05 * soft;
        double* ga = stackalloc double[6]; double* gb = stackalloc double[6];
        for (int q = 0; q < count; q++)
        {
            BreakLink* l = links + q; if (l->gone != 0) continue; double* A = val + 36L * aa[q]; double* B = l->b >= 0 ? val + 36L * bb[q] : null; bool turned = ab[q] < 0; double* C = l->b >= 0 ? val + 36L * (turned ? ~ab[q] : ab[q]) : null;
            for (int m = 0; m < 6; m++)
            {
                Vector3 e = m % 3 == 0 ? l->n : m % 3 == 1 ? l->u : l->v; double k = m == 0 ? l->pull : m < 3 ? l->slide : m == 3 ? l->twist : m == 4 ? l->bendU : l->bendV;
                if (m < 3) { Row(ga, e, l->ra); Row(gb, e, l->rb); } else { ga[0] = ga[1] = ga[2] = gb[0] = gb[1] = gb[2] = 0; ga[3] = gb[3] = e.x; ga[4] = gb[4] = e.y; ga[5] = gb[5] = e.z; }
                for (int c = 0; c < 6; c++) { double s = k * ga[c]; for (int r = 0; r < 6; r++) A[6 * c + r] += s * ga[r]; }
                if (B == null) continue; for (int c = 0; c < 6; c++) { double s = k * gb[c]; for (int r = 0; r < 6; r++) B[6 * c + r] += s * gb[r]; }
                // rows a, columns b; turned: rows b, columns a
                if (!turned) for (int c = 0; c < 6; c++) { double s = k * gb[c]; for (int r = 0; r < 6; r++) C[6 * c + r] -= s * ga[r]; } else for (int c = 0; c < 6; c++) { double s = k * ga[c]; for (int r = 0; r < 6; r++) C[6 * c + r] -= s * gb[r]; }
            }
        }
        for (int k = 0; k < n; k++) { double* d = val + 36L * start[k]; if (d[0] == 0) for (int i = 0; i < 6; i++) d[7 * i] = 1; }      // a cell that is gone
        return 1;
    }
    static void Row(double* g, Vector3 e, Vector3 r) { g[0] = e.x; g[1] = e.y; g[2] = e.z; g[3] = (double)r.y * e.z - (double)r.z * e.y; g[4] = (double)r.z * e.x - (double)r.x * e.z; g[5] = (double)r.x * e.y - (double)r.y * e.x; }

    // ---- the factor -----------------------------------------------------------------------------------------------------------

    [BurstCompile]
    static int Cholesky(int n, int* start, int* row, double* val, int* first, int* next, int* at, int* map)
    {
        for (int k = 0; k < n; k++) first[k] = -1; double* t = stackalloc double[36];
        for (int k = 0; k < n; k++)
        {
            int from = start[k], to = start[k + 1]; for (int p = from; p < to; p++) map[row[p]] = p;
            // every earlier column that reaches this row takes its share
            for (int j = first[k]; j >= 0;)
            {
                int after = next[j], p0 = at[j], end = start[j + 1]; double* w = val + 36L * p0; for (int p = p0; p < end; p++) Take(val + 36L * map[row[p]], val + 36L * p, w);
                if (++at[j] < end) { int r = row[at[j]]; next[j] = first[r]; first[r] = j; } j = after;
            }
            double* d = val + 36L * from; if (Inverse(d) == 0) return 0;
            for (int p = from + 1; p < to; p++) { double* a = val + 36L * p; for (int i = 0; i < 36; i++) { t[i] = a[i]; a[i] = 0; } for (int c = 0; c < 6; c++) for (int m = 0; m <= c; m++) { double s = d[6 * m + c]; for (int r = 0; r < 6; r++) a[6 * c + r] += t[6 * m + r] * s; } }     // a * (L^-1)^T
            if (from + 1 < to) { at[k] = from + 1; int r = row[from + 1]; next[k] = first[r]; first[r] = k; }
        }
        return 1;
    }
    // c -= a * b^T
    static void Take(double* c, double* a, double* b) { for (int j = 0; j < 6; j++) for (int m = 0; m < 6; m++) { double s = b[6 * m + j]; for (int i = 0; i < 6; i++) c[6 * j + i] -= a[6 * m + i] * s; } }
    // A symmetric block becomes the inverse of its lower Cholesky factor.
    static int Inverse(double* a)
    {
        double* l = stackalloc double[36]; for (int i = 0; i < 36; i++) l[i] = 0;
        for (int j = 0; j < 6; j++)
        {
            double s = a[7 * j], full = s; for (int k = 0; k < j; k++) s -= l[6 * k + j] * l[6 * k + j]; if (!(s > 1e-13 * full) || !(full > 0)) return 0; double d = Math.Sqrt(s); l[7 * j] = d;
            for (int i = j + 1; i < 6; i++) { double q = a[6 * j + i]; for (int k = 0; k < j; k++) q -= l[6 * k + i] * l[6 * k + j]; l[6 * j + i] = q / d; }
        }
        for (int i = 0; i < 36; i++) a[i] = 0; for (int c = 0; c < 6; c++) { a[7 * c] = 1 / l[7 * c]; for (int r = c + 1; r < 6; r++) { double q = 0; for (int k = c; k < r; k++) q -= l[6 * k + r] * a[6 * c + k]; a[6 * c + r] = q / l[7 * r]; } }
        return 1;
    }

    // ---- solving -----------------------------------------------------------------------------------------------------------------

    [BurstCompile]
    static int Gradients(int n, int* place, int* start, int* row, double* val, BreakLink* links, int count, byte* off, double* b, double* x, double* room, float soft, double close, int most)
    {
        int N = 6 * n; double* r = room, z = room + N, p = room + 2 * N, q = room + 3 * N, y = room + 4 * N; for (int c = 0; c < n; c++) if (off[c] != 0) for (int i = 0; i < 6; i++) x[6 * c + i] = 0;
        Times(links, count, n, off, x, q, soft); for (int c = 0; c < n; c++) for (int i = 6 * c; i < 6 * c + 6; i++) r[i] = off[c] != 0 ? 0 : b[i] - q[i];
        Guess(n, place, start, row, val, off, b, z, y); double goal = 0; for (int i = 0; i < N; i++) goal += b[i] * z[i]; goal *= close * close;     // the load's own work as the measure
        Guess(n, place, start, row, val, off, r, z, y); double rz = 0; for (int i = 0; i < N; i++) { p[i] = z[i]; rz += r[i] * z[i]; } int it = 0;
        for (; it < most && rz > goal && rz > 1e-30; it++)
        {
            Times(links, count, n, off, p, q, soft); double pq = 0; for (int i = 0; i < N; i++) pq += p[i] * q[i]; if (!(pq > 0)) break; double s = rz / pq; for (int i = 0; i < N; i++) { x[i] += s * p[i]; r[i] -= s * q[i]; }
            Guess(n, place, start, row, val, off, r, z, y); double now = 0; for (int i = 0; i < N; i++) now += r[i] * z[i]; double t = now / rz; rz = now; for (int i = 0; i < N; i++) p[i] = z[i] + t * p[i];
        }
        return it;
    }
    // z = the old factor's answer to r. y: scratch, 6 n.
    static void Guess(int n, int* place, int* start, int* row, double* val, byte* off, double* r, double* z, double* y)
    {
        double* t = stackalloc double[6];
        for (int c = 0; c < n; c++) { double* to = y + 6 * place[c]; bool no = off[c] != 0; for (int i = 0; i < 6; i++) to[i] = no ? 0 : r[6 * c + i]; }
        for (int k = 0; k < n; k++)
        {
            double* d = val + 36L * start[k]; double* v = y + 6 * k; for (int i = 0; i < 6; i++) t[i] = 0; for (int c = 0; c < 6; c++) { double s = v[c]; for (int i = c; i < 6; i++) t[i] += d[6 * c + i] * s; } for (int i = 0; i < 6; i++) v[i] = t[i];
            for (int p = start[k] + 1; p < start[k + 1]; p++) { double* a = val + 36L * p; double* o = y + 6 * row[p]; for (int c = 0; c < 6; c++) { double s = t[c]; for (int i = 0; i < 6; i++) o[i] -= a[6 * c + i] * s; } }
        }
        for (int k = n - 1; k >= 0; k--)
        {
            double* v = y + 6 * k; for (int p = start[k] + 1; p < start[k + 1]; p++) { double* a = val + 36L * p; double* o = y + 6 * row[p]; for (int c = 0; c < 6; c++) { double s = 0; for (int i = 0; i < 6; i++) s += a[6 * c + i] * o[i]; v[c] -= s; } }
            double* d = val + 36L * start[k]; for (int c = 0; c < 6; c++) { double s = 0; for (int i = c; i < 6; i++) s += d[6 * c + i] * v[i]; v[c] = s; }
        }
        for (int c = 0; c < n; c++) { double* from = y + 6 * place[c]; bool no = off[c] != 0; for (int i = 0; i < 6; i++) z[6 * c + i] = no ? 0 : from[i]; }
    }
    static void Times(BreakLink* links, int count, int n, byte* off, double* v, double* o, float soft)
    {
        for (int c = 0; c < n; c++) for (int i = 0; i < 6; i++) o[6 * c + i] = (i < 3 ? soft : 0.05 * soft) * v[6 * c + i];
        for (int k = 0; k < count; k++)
        {
            BreakLink* l = links + k; if (l->gone != 0) continue; double* a = v + 6 * l->a; double* p = o + 6 * l->a; double x = -a[0] - (a[4] * l->ra.z - a[5] * l->ra.y), y = -a[1] - (a[5] * l->ra.x - a[3] * l->ra.z), z = -a[2] - (a[3] * l->ra.y - a[4] * l->ra.x), wx = -a[3], wy = -a[4], wz = -a[5];
            if (l->b >= 0) { double* b = v + 6 * l->b; x += b[0] + b[4] * l->rb.z - b[5] * l->rb.y; y += b[1] + b[5] * l->rb.x - b[3] * l->rb.z; z += b[2] + b[3] * l->rb.y - b[4] * l->rb.x; wx += b[3]; wy += b[4]; wz += b[5]; }
            double dn = (l->pull - (double)l->slide) * (x * l->n.x + y * l->n.y + z * l->n.z), fx = l->slide * x + dn * l->n.x, fy = l->slide * y + dn * l->n.y, fz = l->slide * z + dn * l->n.z;
            double tn = l->twist * (wx * l->n.x + wy * l->n.y + wz * l->n.z), tu = l->bendU * (wx * l->u.x + wy * l->u.y + wz * l->u.z), tv = l->bendV * (wx * l->v.x + wy * l->v.y + wz * l->v.z);
            double mx = tn * l->n.x + tu * l->u.x + tv * l->v.x, my = tn * l->n.y + tu * l->u.y + tv * l->v.y, mz = tn * l->n.z + tu * l->u.z + tv * l->v.z;
            p[0] -= fx; p[1] -= fy; p[2] -= fz; p[3] -= l->ra.y * fz - l->ra.z * fy + mx; p[4] -= l->ra.z * fx - l->ra.x * fz + my; p[5] -= l->ra.x * fy - l->ra.y * fx + mz;
            if (l->b < 0) continue; p = o + 6 * l->b; p[0] += fx; p[1] += fy; p[2] += fz; p[3] += l->rb.y * fz - l->rb.z * fy + mx; p[4] += l->rb.z * fx - l->rb.x * fz + my; p[5] += l->rb.x * fy - l->rb.y * fx + mz;
        }
        for (int c = 0; c < n; c++) if (off[c] != 0) for (int i = 0; i < 6; i++) o[6 * c + i] = 0;
    }
}
