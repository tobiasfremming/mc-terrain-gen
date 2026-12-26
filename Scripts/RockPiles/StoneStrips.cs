using System.Collections.Generic;

// The triangles of a stone as one strip, corner after corner: each next corner makes a triangle with the two before it. Stones have different triangles, so they cannot share an index buffer; but strips can, 0 1 2, 2 1 3, 2 3 4 ..: a corner is then worked out once and not for each of its triangles.
// Where a strip ends the next begins behind a corner or two that come twice: those triangles have no area. Any thread
public static class StoneStrips
{
    public const int Sorts = 4;      // stones of about the same length are drawn together: the shorter ones of a draw end on one spot

    public static int[] Pattern(int corners) { var o = new int[3 * System.Math.Max(0, corners - 2)]; for (int k = 0; k + 2 < corners; k++) { bool odd = (k & 1) == 1; o[3 * k] = odd ? k + 1 : k; o[3 * k + 1] = odd ? k : k + 1; o[3 * k + 2] = k + 2; } return o; }

    // from, count: which of the triangles' corners
    public static List<uint> Of(uint[] tris, int from, int count)
    {
        var o = new List<uint>(count / 2); int n = 0; while (n < count / 3 && !(tris[from + 3 * n] == tris[from + 3 * n + 1] && tris[from + 3 * n] == tris[from + 3 * n + 2])) n++;
        var next = new Dictionary<ulong, int>(3 * n); for (int t = 0; t < n; t++) for (int e = 0; e < 3; e++) next[Key(tris[from + 3 * t + e], tris[from + 3 * t + (e + 1) % 3])] = t;      // each edge the way its triangle goes round
        var done = new bool[n]; int left = n; var way = new List<uint>(64); var best = new List<uint>(64); var on = new List<int>(64); var bestOn = new List<int>(64); var beside = new int[3 * n]; for (int t = 0; t < n; t++) for (int e = 0; e < 3; e++) beside[3 * t + e] = next.TryGetValue(Key(tris[from + 3 * t + (e + 1) % 3], tris[from + 3 * t + e]), out int q) ? q : -1; int Free(int t) { int f = 0; for (int e = 3 * t; e < 3 * t + 3; e++) if (beside[e] >= 0 && !done[beside[e]]) f++; return f; }
        while (left > 0)
        {
            // go on at the corner where the last strip ended if one of its triangles is left, else at a triangle with few neighbours left
            int start = -1, least = 9; for (int t = 0; t < n; t++) { if (done[t]) continue; int f = Free(t); if (o.Count > 0) { uint l = o[o.Count - 1]; if (tris[from + 3 * t] == l || tris[from + 3 * t + 1] == l || tris[from + 3 * t + 2] == l) f -= 4; } if (f < least) { least = f; start = t; } }
            best.Clear(); float most = -1e9f; for (int r = 0; r < 3; r++)
            {
                uint a = tris[from + 3 * start + r], b = tris[from + 3 * start + (r + 1) % 3], c = tris[from + 3 * start + (r + 2) % 3]; for (int swap = 0; swap < 2; swap++)      // it begins at an even place as a b c, at an odd one as b a c
                {
                    way.Clear(); on.Clear(); int at = o.Count; uint first = swap == 0 ? a : b; if (at == 0) { if (swap == 1) continue; way.Add(first); }
                    else { if (o[at - 1] != first) { way.Add(o[at - 1]); way.Add(first); } way.Add(first); if (((at + way.Count - 1) & 1) != swap) way.Add(first); }
                    way.Add(swap == 0 ? b : a); way.Add(c); int extra = way.Count - 3; on.Add(start); done[start] = true;
                    while (true) { uint p = way[way.Count - 2], q = way[way.Count - 1]; bool odd = ((at + way.Count - 2) & 1) == 1; if (!next.TryGetValue(odd ? Key(q, p) : Key(p, q), out int t) || done[t]) break; uint x = tris[from + 3 * t], y = tris[from + 3 * t + 1], z = tris[from + 3 * t + 2]; way.Add(x != p && x != q ? x : y != p && y != q ? y : z); on.Add(t); done[t] = true; }
                    foreach (int t in on) done[t] = false; float good = on.Count - 1.5f * extra; if (good > most) { most = good; best.Clear(); best.AddRange(way); bestOn.Clear(); bestOn.AddRange(on); }
                }
            }
            o.AddRange(best); foreach (int t in bestOn) done[t] = true; left -= bestOn.Count;
        } return o;
    }
    static ulong Key(uint a, uint b) => (ulong)a << 32 | b;

    // Fills strips, runs and sort of a look
    public static void Lay(StoneSet.Look l, int stones)
    {
        var all = new List<uint>[stones]; var long_ = new int[stones]; for (int i = 0; i < stones; i++) long_[i] = (all[i] = Of(l.tris, i * l.each, l.each)).Count; var by = (int[])long_.Clone(); System.Array.Sort(by);
        // where to part them so that least is drawn for nothing: tried at 24 lengths
        const int steps = 24; int L(int k) => by[(k * stones + steps - 1) / steps - 1]; int N(int k) => (k * stones + steps - 1) / steps; l.runs = new int[Sorts]; long least = long.MaxValue; for (int a = 1; a < steps; a++) for (int b = a; b < steps; b++) for (int c = b; c < steps; c++) { long cost = (long)N(a) * L(a) + (long)(N(b) - N(a)) * L(b) + (long)(N(c) - N(b)) * L(c) + (long)(stones - N(c)) * by[stones - 1]; if (cost < least) { least = cost; l.runs[0] = L(a); l.runs[1] = L(b); l.runs[2] = L(c); l.runs[3] = by[stones - 1]; } }
        int most = l.runs[Sorts - 1]; l.sort = new byte[stones]; l.strips = new uint[stones * most]; for (int i = 0; i < stones; i++) { int s = 0; while (long_[i] > l.runs[s]) s++; l.sort[i] = (byte)s; for (int k = 0; k < most; k++) l.strips[i * most + k] = all[i][System.Math.Min(k, long_[i] - 1)]; }
    }
}
