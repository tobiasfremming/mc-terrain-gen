// Creature kit: SurfaceNets - the surface-nets core shared by SculptMesher (a rigid Sculpt head) and SkinMesher (the
// ImplicitSkin body), factored out of SculptMesher unchanged (SculptMesher's output is bit-identical:
// CreatureImplicitSkinTests.SculptMesher_Unchanged). Over any ISdfField (Gibson 1998):
//   1. the grid covers the solid's bounds plus two cells; it is cut into 4^3-cell blocks, and each block keeps only the
//      shapes that can change the field near it (bounds grown by the shape's blend and three cells) - a block outside
//      an Intersect shape is outside the solid. Corners are evaluated at most once, over their block's list; a corner
//      a nearby value rules the surface out of keeps only its sign until a crossed cell needs its value.
//   2. a vertex for every cell the surface crosses: the mean of its edge crossings, moved onto the surface by one Newton
//      step (the cell's trilinear gradient) and kept within a quarter cell of its cell; its normal is the field's
//      tetrahedral gradient there (smooth shading, no faceted glow).
//   3. a quad round every grid edge with a sign change, wound so cross(b - a, c - a) points out of the solid (the inside
//      corner's side), split along the diagonal whose triangles agree best with the vertex normals - none inverted.
// The mesh is closed (every edge in an even number of triangles). Build-time only: it allocates; main thread.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace CreatureKit
{
    // A signed-distance field the surface-nets core can polygonise: negative inside, shapes combined in order, each a
    // Union or a Subtract (or an Intersect) of the ones before it, with per-shape bounds for the mesher's block lists.
    // A list entry is (shape index << 2 | copies): bit 1 the shape, bit 2 its mirror image (x -> -x).
    public interface ISdfField
    {
        int Count { get; }
        // which copies of shape i can change the field near the box lo..hi grown by margin (0 = none)
        int Touches(int i, Vector3 lo, Vector3 hi, float margin);
        SculptOp Op(int i);
        bool Mirrored(int i);
        // how far shape i's value can overstate the distance to its surface inside it (1 = never)
        float InsideOverstatement(int i);
        float Eval(float x, float y, float z, int[] list, int count);
        float Eval(Vector3 p, int[] list, int count);
        // the tetrahedral gradient (unnormalised): the vertex normals
        Vector3 Tetra(Vector3 p, float e, int[] list, int count);
    }

    public static class SurfaceNets
    {
        const int B = 4;                         // block edge, cells

        // Surface nets over the field f inside fLo..fHi (the solid's bounds); positions and normals in the field's frame.
        // maxCorners: the grid coarsens (x 1.25 per try) past this many corners.
        public static void Polygonise<TF>(TF f, Vector3 fLo, Vector3 fHi, float cell, int maxCorners, List<Vector3> pos, List<Vector3> nrm, List<int> tris)
            where TF : ISdfField
            => Polygonise(f, fLo, fHi, cell, maxCorners, pos, nrm, tris, out _, false);

        static bool Finite(Vector3 v) => Math.Abs(v.x) < float.MaxValue && Math.Abs(v.y) < float.MaxValue && Math.Abs(v.z) < float.MaxValue;

        // usedCell: the grid's cell (cell, coarsened past maxCorners). manifold: resolve every saddle face (ManifoldFaces)
        // so every mesh edge is in exactly two triangles (SkinMesher; off for SculptMesher, whose output stays as it was).
        public static void Polygonise<TF>(TF f, Vector3 fLo, Vector3 fHi, float cell, int maxCorners, List<Vector3> pos, List<Vector3> nrm, List<int> tris,
                                          out float usedCell, bool manifold)
            where TF : ISdfField
        {
            usedCell = cell;
            if (!(fHi.x > fLo.x)) return;
            // guard: a non-finite box or cell (a NaN radius upstream) meshes nothing instead of sizing a grid from garbage
            if (!Finite(fLo) || !Finite(fHi) || !(Math.Abs(cell) < float.MaxValue))
            {
                Debug.LogWarning($"SurfaceNets: non-finite grid (box {fLo} .. {fHi}, cell {cell}): empty mesh");
                return;
            }
            float h = Mathf.Max(Sculpt.MinCell, cell);
            Vector3 lo = default;
            int nx = 0, ny = 0, nz = 0;
            bool fits = false;
            for (int guard = 0; guard < 32; guard++)
            {
                float pad = 2f * h;
                lo = fLo - new Vector3(pad, pad, pad);
                Vector3 hi = fHi + new Vector3(pad, pad, pad);
                // the corner count in double first: a huge box must not overflow the int axis counts
                double ex = (double)(hi.x - lo.x) / h + 2.0, ey = (double)(hi.y - lo.y) / h + 2.0, ez = (double)(hi.z - lo.z) / h + 2.0;
                if (ex * ey * ez > 4.0 * maxCorners + 64.0) { h *= 1.25f; continue; }
                nx = Mathf.CeilToInt((hi.x - lo.x) / h) + 1; ny = Mathf.CeilToInt((hi.y - lo.y) / h) + 1; nz = Mathf.CeilToInt((hi.z - lo.z) / h) + 1;
                if ((long)nx * ny * nz <= maxCorners) { fits = true; break; }
                h *= 1.25f;
            }
            usedCell = h;
            if (!fits)
            {
                Debug.LogWarning($"SurfaceNets: the box {fLo} .. {fHi} needs more than {maxCorners} corners even at a {h} m cell: empty mesh");
                return;
            }
            int cx = nx - 1, cy = ny - 1, cz = nz - 1;            // cells per axis
            int bx = (cx + B - 1) / B, by = (cy + B - 1) / B, bz = (cz + B - 1) / B;

            // 1. per-block shape lists
            int shapes = f.Count;
            var lists = new int[bx * by * bz][];
            var listCount = new int[lists.Length];
            var fill = new float[lists.Length];   // a block the surface is far from: every corner gets this (0 = evaluate)
            var scratch = new int[shapes];
            var steepIn = new float[lists.Length];    // how far the block's field may overstate a distance inside the solid
            var steepOut = new float[lists.Length];   // ... and outside it (x 1.5, the slack the block fill allows the slope)
            float margin = 3f * h;
            for (int k = 0; k < bz; k++)
                for (int j = 0; j < by; j++)
                    for (int i = 0; i < bx; i++)
                    {
                        Vector3 a = lo + new Vector3(i * B, j * B, k * B) * h;
                        Vector3 b = lo + new Vector3(Mathf.Min(i * B + B, cx), Mathf.Min(j * B + B, cy), Mathf.Min(k * B + B, cz)) * h;
                        int n = 0;
                        bool outside = false, solid = false;
                        for (int q = 0; q < shapes; q++)
                        {
                            int copies = f.Touches(q, a, b, margin);
                            if (f.Op(q) == SculptOp.Intersect && f.Mirrored(q) && copies != 3) copies = 0;   // outside one of its images
                            if (copies != 0) { scratch[n++] = q << 2 | copies; if (f.Op(q) == SculptOp.Union) solid = true; }
                            else if (f.Op(q) == SculptOp.Intersect) { outside = true; break; }
                        }
                        int bi = (k * by + j) * bx + i;
                        if (outside || !solid) { lists[bi] = null; fill[bi] = SculptField.Far; continue; }
                        var l = new int[n];
                        Array.Copy(scratch, l, n);
                        lists[bi] = l; listCount[bi] = n;
                        // a negative value can be overstated inside a union (or intersect) shape, a positive one inside a
                        // subtracted shape (the solid's outside there)
                        float sIn = 1f, sOut = 1f;
                        for (int q = 0; q < n; q++)
                        {
                            float o = f.InsideOverstatement(l[q] >> 2);
                            if (f.Op(l[q] >> 2) == SculptOp.Subtract) sOut = Mathf.Max(sOut, o); else sIn = Mathf.Max(sIn, o);
                        }
                        steepIn[bi] = 1.5f * sIn; steepOut[bi] = 1.5f * sOut;
                        // far from the surface (with a 1.5 x slack on the field's slope): no corner of it is on a crossed cell
                        float fc = f.Eval(0.5f * (a + b), l, n);
                        if (Mathf.Abs(fc) > 1.5f * (0.5f * (b - a).magnitude + 2f * h)) fill[bi] = fc > 0f ? SculptField.Far : -SculptField.Far;
                    }

            int Block(int i, int j, int k) => (Mathf.Min(k / B, bz - 1) * by + Mathf.Min(j / B, by - 1)) * bx + Mathf.Min(i / B, bx - 1);

            // corner values, over its block's list (a corner belongs to block min(i / B, bx - 1) per axis). Inside a block an
            // evaluated corner's |value| bounds how near the surface can be (slope <= 1.5 as for the block fill, times how
            // far the block's ellipsoids can overstate a distance): the corners it puts out of reach get only their sign
            // (+-Far, signOnly), and a crossed cell asks for the value of any such corner later (Exact). Within one block
            // only: its list holds every shape that can change the sign of its corners.
            var val = new float[checked((int)((long)nx * ny * nz))];
            var done = new bool[val.Length];
            var signOnly = new bool[val.Length];   // a corner whose sign is known (+-Far) but not yet its value
            void Exact(int i, int j, int k, int c)
            {
                int bi = Block(i, j, k);
                float v = f.Eval(lo.x + i * h, lo.y + j * h, lo.z + k * h, lists[bi], listCount[bi]);
                val[c] = v; signOnly[c] = false;
            }
            for (int kb = 0; kb < bz; kb++)
                for (int jb = 0; jb < by; jb++)
                    for (int ib = 0; ib < bx; ib++)
                    {
                        int bi = (kb * by + jb) * bx + ib;
                        int i0 = ib * B, j0 = jb * B, k0 = kb * B;
                        int i1 = ib == bx - 1 ? nx : i0 + B, j1 = jb == by - 1 ? ny : j0 + B, k1 = kb == bz - 1 ? nz : k0 + B;
                        float fb = fill[bi];
                        if (fb != 0f)
                        {
                            for (int k = k0; k < k1; k++) for (int j = j0; j < j1; j++) for (int i = i0; i < i1; i++) val[(k * ny + j) * nx + i] = fb;
                            continue;
                        }
                        int[] l = lists[bi]; int ln = listCount[bi];
                        float reachIn = steepIn[bi] * h, reachOut = steepOut[bi] * h;
                        // the corner nearest the block's middle first (it rules out the most), then the rest in order
                        int ic = Mathf.Min(i0 + B / 2, i1 - 1), jc = Mathf.Min(j0 + B / 2, j1 - 1), kc = Mathf.Min(k0 + B / 2, k1 - 1);
                        Corner(f, val, done, signOnly, lo, h, l, ln, ic, jc, kc, i0, i1, j0, j1, k0, k1, nx, ny, reachIn, reachOut);
                        for (int k = k0; k < k1; k++)
                            for (int j = j0; j < j1; j++)
                                for (int i = i0; i < i1; i++)
                                    if (!done[(k * ny + j) * nx + i]) Corner(f, val, done, signOnly, lo, h, l, ln, i, j, k, i0, i1, j0, j1, k0, k1, nx, ny, reachIn, reachOut);
                    }

            if (manifold) Flips = ManifoldFaces(val, signOnly, nx, ny, nz, h);

            // 2. a vertex per crossed cell (kept inside its cell: no two vertices meet, no sliver triangles)
            var cellVert = new int[cx * cy * cz];
            int nxy = nx * ny;
            var c8 = new float[8];
            float eps = 0.02f * h;
            for (int k = 0; k < cz; k++)
                for (int j = 0; j < cy; j++)
                    for (int i = 0; i < cx; i++)
                    {
                        int ci = (k * cy + j) * cx + i;
                        cellVert[ci] = -1;
                        // the sign mask first, straight from the corner array (most cells are not crossed)
                        int c0 = (k * ny + j) * nx + i, c2 = c0 + nx, c4 = c0 + nxy, c6 = c4 + nx;
                        int mask = (val[c0] < 0f ? 1 : 0) | (val[c0 + 1] < 0f ? 2 : 0) | (val[c2] < 0f ? 4 : 0) | (val[c2 + 1] < 0f ? 8 : 0)
                                 | (val[c4] < 0f ? 16 : 0) | (val[c4 + 1] < 0f ? 32 : 0) | (val[c6] < 0f ? 64 : 0) | (val[c6 + 1] < 0f ? 128 : 0);
                        if (mask == 0 || mask == 255) continue;
                        // a crossed cell needs its corners' values: those known by sign only are evaluated now, over their
                        // own block's list (the value the full pass would have given them)
                        if (signOnly[c0]) Exact(i, j, k, c0); if (signOnly[c0 + 1]) Exact(i + 1, j, k, c0 + 1);
                        if (signOnly[c2]) Exact(i, j + 1, k, c2); if (signOnly[c2 + 1]) Exact(i + 1, j + 1, k, c2 + 1);
                        if (signOnly[c4]) Exact(i, j, k + 1, c4); if (signOnly[c4 + 1]) Exact(i + 1, j, k + 1, c4 + 1);
                        if (signOnly[c6]) Exact(i, j + 1, k + 1, c6); if (signOnly[c6 + 1]) Exact(i + 1, j + 1, k + 1, c6 + 1);
                        c8[0] = val[c0]; c8[1] = val[c0 + 1]; c8[2] = val[c2]; c8[3] = val[c2 + 1];
                        c8[4] = val[c4]; c8[5] = val[c4 + 1]; c8[6] = val[c6]; c8[7] = val[c6 + 1];
                        // mean of the edge crossings (local 0..1 coordinates)
                        Vector3 sum = Vector3.zero;
                        int cnt = 0;
                        for (int c = 0; c < 8; c++)
                            for (int axis = 0; axis < 3; axis++)
                            {
                                int d = c | (1 << axis);
                                if (d == c) continue;
                                float v0 = c8[c], v1 = c8[d];
                                if ((v0 < 0f) == (v1 < 0f)) continue;
                                float t = v0 / (v0 - v1);
                                Vector3 p0 = new Vector3(axis == 0 ? t : c & 1, axis == 1 ? t : (c >> 1) & 1, axis == 2 ? t : c >> 2);
                                sum += p0; cnt++;
                            }
                        Vector3 u = sum / cnt;
                        Vector3 origin = lo + new Vector3(i, j, k) * h;
                        Vector3 p = origin + u * h;
                        int bi = Block(i, j, k);
                        int[] l = lists[bi];
                        int ln = listCount[bi];
                        // two Newton steps along the trilinear gradient, kept inside the cell
                        Vector3 g = Trilinear(c8, u) / h;
                        if (l != null)
                        {
                            Vector3 mn = origin + new Vector3(0.02f, 0.02f, 0.02f) * h, mx = origin + new Vector3(0.98f, 0.98f, 0.98f) * h;
                            for (int it = 0; it < 2; it++)
                            {
                                Vector3 gi = it == 0 ? g : Trilinear(c8, (p - origin) / h) / h;
                                float g2 = gi.sqrMagnitude;
                                if (!(g2 > 1e-12f)) break;
                                p -= gi * (f.Eval(p, l, ln) / g2);
                                p = Vector3.Max(mn, Vector3.Min(mx, p));
                            }
                        }
                        Vector3 n = l == null ? g : f.Tetra(p, eps, l, ln);
                        n = PartMeshEmitter.Unit(n, PartMeshEmitter.Unit(g, Vector3.up));
                        cellVert[ci] = pos.Count;
                        pos.Add(p); nrm.Add(n);
                    }

            // 3. quads round the crossed edges
            int Cell(int i, int j, int k) => (i < 0 || j < 0 || k < 0 || i >= cx || j >= cy || k >= cz) ? -1 : cellVert[(k * cy + j) * cx + i];
            for (int k = 0; k < nz; k++)
                for (int j = 0; j < ny; j++)
                    for (int i = 0; i < nx; i++)
                    {
                        float v0 = val[(k * ny + j) * nx + i];
                        bool in0 = v0 < 0f;
                        for (int axis = 0; axis < 3; axis++)
                        {
                            int i1 = i + (axis == 0 ? 1 : 0), j1 = j + (axis == 1 ? 1 : 0), k1 = k + (axis == 2 ? 1 : 0);
                            if (i1 >= nx || j1 >= ny || k1 >= nz) continue;
                            bool in1 = val[(k1 * ny + j1) * nx + i1] < 0f;
                            if (in0 == in1) continue;
                            int a, b, c, d;
                            if (axis == 0) { a = Cell(i, j - 1, k - 1); b = Cell(i, j, k - 1); c = Cell(i, j, k); d = Cell(i, j - 1, k); }
                            else if (axis == 1) { a = Cell(i - 1, j, k - 1); b = Cell(i, j, k - 1); c = Cell(i, j, k); d = Cell(i - 1, j, k); }
                            else { a = Cell(i - 1, j - 1, k); b = Cell(i, j - 1, k); c = Cell(i, j, k); d = Cell(i - 1, j, k); }
                            if (a < 0 || b < 0 || c < 0 || d < 0) continue;   // cannot happen inside the padded grid
                            float sg = in0 ? 1f : -1f;
                            Vector3 outward = new Vector3(axis == 0 ? sg : 0f, axis == 1 ? sg : 0f, axis == 2 ? sg : 0f);
                            Quad(pos, nrm, tris, a, b, c, d, outward);
                        }
                    }
        }

        // Corners turned from outside to inside by the last manifold build (tests).
        public static int Flips { get; private set; }

        // A saddle face - its four corners alternate in sign - has all four grid edges crossed, so the mesh edge between
        // the two cells on it is in four triangles (two sheets of surface pass through one cell: a slit or a neck finer
        // than a cell). Close it: the face's outside corner with the smaller value turns inside (a thousandth of a cell
        // in), which fills the slit by under a cell; the corner's other faces are checked again (a worklist; every flip
        // turns a corner inside, so it ends). After it no face is a saddle and every mesh edge is in exactly two triangles
        // (a diagonal edge of a quad is only that quad's). Returns the corners turned.
        static int ManifoldFaces(float[] val, bool[] signOnly, int nx, int ny, int nz, float h)
        {
            int nxy = nx * ny, flips = 0;
            float inside = -Mathf.Max(1e-7f, 1e-3f * h);
            var work = new Stack<int>();
            // faces by their lowest corner and their normal axis (0: the yz face, 1: xz, 2: xy)
            void Push(int c, int i, int j, int k)
            {
                for (int axis = 0; axis < 3; axis++)
                    for (int du = 0; du < 2; du++)
                        for (int dv = 0; dv < 2; dv++)
                        {
                            // the face of this axis that has corner c at (du, dv) in its plane
                            int ii = i, jj = j, kk = k;
                            if (axis == 0) { jj -= du; kk -= dv; } else if (axis == 1) { ii -= du; kk -= dv; } else { ii -= du; jj -= dv; }
                            if (ii < 0 || jj < 0 || kk < 0) continue;
                            if ((axis != 0 && ii + 1 >= nx) || (axis != 1 && jj + 1 >= ny) || (axis != 2 && kk + 1 >= nz)) continue;
                            work.Push(((kk * ny + jj) * nx + ii) * 3 + axis);
                        }
            }
            for (int k = 0; k < nz; k++)
                for (int j = 0; j < ny; j++)
                    for (int i = 0; i < nx; i++)
                        for (int axis = 0; axis < 3; axis++)
                        {
                            if ((axis != 0 && i + 1 >= nx) || (axis != 1 && j + 1 >= ny) || (axis != 2 && k + 1 >= nz)) continue;
                            work.Push(((k * ny + j) * nx + i) * 3 + axis);
                            while (work.Count > 0)
                            {
                                int face = work.Pop(), ax = face % 3, c0 = face / 3;
                                int su = ax == 0 ? nx : 1, sv = ax == 2 ? nx : nxy;   // the face's two in-plane steps
                                if (ax == 0) { su = nx; sv = nxy; } else if (ax == 1) { su = 1; sv = nxy; } else { su = 1; sv = nx; }
                                int c1 = c0 + su, c2 = c0 + sv, c3 = c0 + su + sv;
                                bool i0 = val[c0] < 0f, i1 = val[c1] < 0f, i2 = val[c2] < 0f, i3 = val[c3] < 0f;
                                if (!(i0 == i3 && i1 == i2 && i0 != i1)) continue;   // not a saddle
                                // the outside pair: c0 & c3, or c1 & c2
                                int a = i0 ? c1 : c0, b = i0 ? c2 : c3;
                                int pick = val[a] <= val[b] ? a : b;
                                val[pick] = inside; signOnly[pick] = false; flips++;
                                int pk = pick / nxy, pj = (pick - pk * nxy) / nx, pi = pick - pk * nxy - pj * nx;
                                Push(pick, pi, pj, pk);
                            }
                        }
            return flips;
        }

        // Evaluates corner i, j, k of a block and marks the block's corners its value puts out of the surface's reach:
        // their sign is the same (+-Far, signOnly). Reach: metres of value per cell, inside and outside the solid.
        static void Corner<TF>(TF f, float[] val, bool[] done, bool[] signOnly, Vector3 lo, float h, int[] l, int ln, int i, int j, int k,
                           int i0, int i1, int j0, int j1, int k0, int k1, int nx, int ny, float reachIn, float reachOut)
            where TF : ISdfField
        {
            int ci = (k * ny + j) * nx + i;
            float v = f.Eval(lo.x + i * h, lo.y + j * h, lo.z + k * h, l, ln);   // = lo + new Vector3(i, j, k) * h
            val[ci] = v; done[ci] = true;
            float r = v < 0f ? -v / reachIn : v / reachOut;   // cells: no surface within r of this corner
            if (!(r > 1f)) return;
            float r2 = r * r, sv = v > 0f ? SculptField.Far : -SculptField.Far;
            int ri = (int)r;
            int ia = Math.Max(i0, i - ri), ib = Math.Min(i1, i + ri + 1), ja = Math.Max(j0, j - ri), jb = Math.Min(j1, j + ri + 1), ka = Math.Max(k0, k - ri), kb = Math.Min(k1, k + ri + 1);
            for (int kk = ka; kk < kb; kk++)
            {
                int dk = kk - k;
                for (int jj = ja; jj < jb; jj++)
                {
                    int dj = jj - j, row = (kk * ny + jj) * nx, djk = dj * dj + dk * dk;
                    for (int ii = ia; ii < ib; ii++)
                    {
                        int di = ii - i;
                        if (!done[row + ii] && di * di + djk < r2) { val[row + ii] = sv; done[row + ii] = signOnly[row + ii] = true; }
                    }
                }
            }
        }

        // A crest finer than a cell can fold a quad over (its face against its vertex normals): turn such triangles to
        // face the way their normals do (they shade and cull as the surface round them). Returns how many.
        internal static int Unfold(List<Vector3> pos, List<Vector3> nrm, List<int> tris)
        {
            int n = 0;
            for (int t = 0; t < tris.Count; t += 3)
            {
                int a = tris[t], b = tris[t + 1], c = tris[t + 2];
                if (Vector3.Dot(Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]), nrm[a] + nrm[b] + nrm[c]) > 0f) continue;
                tris[t + 1] = c; tris[t + 2] = b; n++;
            }
            return n;
        }

        // d field / d local coordinate (per cell) at u in 0..1^3 from the 8 corner values (corner c = x | y << 1 | z << 2).
        static Vector3 Trilinear(float[] c, Vector3 u)
        {
            float x = u.x, y = u.y, z = u.z;
            float gx = (1 - y) * (1 - z) * (c[1] - c[0]) + y * (1 - z) * (c[3] - c[2]) + (1 - y) * z * (c[5] - c[4]) + y * z * (c[7] - c[6]);
            float gy = (1 - x) * (1 - z) * (c[2] - c[0]) + x * (1 - z) * (c[3] - c[1]) + (1 - x) * z * (c[6] - c[4]) + x * z * (c[7] - c[5]);
            float gz = (1 - x) * (1 - y) * (c[4] - c[0]) + x * (1 - y) * (c[5] - c[1]) + (1 - x) * y * (c[6] - c[2]) + x * y * (c[7] - c[3]);
            return new Vector3(gx, gy, gz);
        }

        // One quad a-b-c-d round an edge (cyclic in the plane across it), wound outward, split on the better diagonal.
        static void Quad(List<Vector3> pos, List<Vector3> nrm, List<int> tris, int a, int b, int c, int d, Vector3 outward)
        {
            Vector3 pa = pos[a], pb = pos[b], pc = pos[c], pd = pos[d];
            // the side the solid's gradient points to: the vertex normals (exact), the edge's direction breaking a tie
            Vector3 side = nrm[a] + nrm[b] + nrm[c] + nrm[d] + outward * 0.01f;
            if (Vector3.Dot(Vector3.Cross(pc - pa, pd - pb), side) < 0f) { int t = b; b = d; d = t; }
            float s1 = Mathf.Min(Score(pos, nrm, a, b, c, outward), Score(pos, nrm, a, c, d, outward));
            float s2 = Mathf.Min(Score(pos, nrm, a, b, d, outward), Score(pos, nrm, b, c, d, outward));
            if (s1 >= s2) { tris.Add(a); tris.Add(b); tris.Add(c); tris.Add(a); tris.Add(c); tris.Add(d); }
            else { tris.Add(a); tris.Add(b); tris.Add(d); tris.Add(b); tris.Add(c); tris.Add(d); }
        }

        // How well a triangle agrees with its vertex normals and the edge's outward side (-1 .. 1; degenerate: -2).
        static float Score(List<Vector3> pos, List<Vector3> nrm, int a, int b, int c, Vector3 outward)
        {
            Vector3 n = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
            float m = n.magnitude;
            if (!(m > 1e-14f)) return -2f;
            n /= m;
            return Mathf.Min(Mathf.Min(Vector3.Dot(n, nrm[a]), Vector3.Dot(n, nrm[b])), Mathf.Min(Vector3.Dot(n, nrm[c]), Vector3.Dot(n, outward) + 1f));
        }
    }
}
