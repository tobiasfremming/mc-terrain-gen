using System;
using System.Collections.Generic;

// Takes away pieces of ground that hang in the air. Works on one chunk's points (positive: solid) and follows a piece out of the chunk when it has to, so chunks next to each other always agree.
// A piece of `most` points or more counts as ground. Any thread.
public static class LoosePieces
{
    [ThreadStatic] static int[] _mark; [ThreadStatic] static Stack<int> _todo; [ThreadStatic] static List<int> _piece; [ThreadStatic] static Queue<(int, int, int)> _out; [ThreadStatic] static HashSet<(int, int, int)> _seen;
    // ask: how solid the ground is at a point of the same lattice outside the chunk. Returns how many points were taken away
    public static int Drop(float[] d, int nx, int ny, int nz, int most, Func<int, int, int, float> ask)
    {
        int all = nx * ny * nz, taken = 0; if (_mark == null || _mark.Length < all) _mark = new int[all]; else Array.Clear(_mark, 0, all); _todo ??= new Stack<int>(); _piece ??= new List<int>(); _out ??= new Queue<(int, int, int)>(); _seen ??= new HashSet<(int, int, int)>();
        for (int s = 0; s < all; s++)
        {
            if (d[s] <= 0f || _mark[s] != 0) continue; _piece.Clear(); _todo.Clear(); _mark[s] = 1; _todo.Push(s); int count = 0; bool edge = false;
            while (_todo.Count > 0)
            {
                int i = _todo.Pop(), x = i % nx, y = i / nx % ny, z = i / nx / ny; count++; if (count < most) _piece.Add(i); if (x == 0 || y == 0 || z == 0 || x == nx - 1 || y == ny - 1 || z == nz - 1) edge = true;
                if (x > 0) To(d, i - 1); if (x < nx - 1) To(d, i + 1); if (y > 0) To(d, i - nx); if (y < ny - 1) To(d, i + nx); if (z > 0) To(d, i - nx * ny); if (z < nz - 1) To(d, i + nx * ny);
            }
            if (count >= most || edge && Goes(d, nx, ny, nz, most, ask)) continue; foreach (int i in _piece) d[i] = -Math.Max(1e-3f, Math.Min(d[i], 0.25f)); taken += count;
        }
        return taken;
    }
    static void To(float[] d, int i) { if (d[i] > 0f && _mark[i] == 0) { _mark[i] = 1; _todo.Push(i); } }
    // Follows the piece over the edge, and back in again elsewhere; true when it is part of the ground
    static bool Goes(float[] d, int nx, int ny, int nz, int most, Func<int, int, int, float> ask)
    {
        _out.Clear(); _seen.Clear(); foreach (int i in _piece) { var p = (i % nx, i / nx % ny, i / nx / ny); _seen.Add(p); _out.Enqueue(p); }
        while (_out.Count > 0) { var (x, y, z) = _out.Dequeue(); for (int n = 0; n < 6; n++) { int a = x + (n == 0 ? 1 : n == 1 ? -1 : 0), b = y + (n == 2 ? 1 : n == 3 ? -1 : 0), c = z + (n == 4 ? 1 : n == 5 ? -1 : 0); if (_seen.Contains((a, b, c))) continue; bool inside = a >= 0 && b >= 0 && c >= 0 && a < nx && b < ny && c < nz; if ((inside ? d[(c * ny + b) * nx + a] : ask(a, b, c)) <= 0f) continue; _seen.Add((a, b, c)); if (_seen.Count >= most) return true; _out.Enqueue((a, b, c)); } }
        return false;
    }
}
