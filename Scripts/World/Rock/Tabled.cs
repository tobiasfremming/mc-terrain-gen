using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// A landform whose large shape is laid out once as a map of itself, when somebody first comes near. Only the last few keep theirs: the same map can be made again from the seed
public abstract class Tabled : RockForm
{
    protected sealed class Map { public int n; public float cell, from; public float[] a, b, c; public float At(float[] t, float x, float z) { float u = Mathf.Clamp((x - from) / cell, 0, n - 1.01f), v = Mathf.Clamp((z - from) / cell, 0, n - 1.01f); int i = (int)u, j = (int)v, k = j * n + i; u -= i; v -= j; float p = t[k] + (t[k + 1] - t[k]) * u, q = t[k + n] + (t[k + n + 1] - t[k + n]) * u; return p + (q - p) * v; } }
    volatile Map _map; static readonly Queue<Tabled> s_kept = new Queue<Tabled>(); const int kKeep = 3;
    protected Tabled(int seed) : base(seed) { }
    protected abstract Map Lay();
    protected Map Laid()
    {
        var m = _map; if (m != null) return m; lock (this) { if (_map != null) return _map; m = Lay(); _map = m; } lock (s_kept) { s_kept.Enqueue(this); if (s_kept.Count > kKeep) s_kept.Dequeue()._map = null; } return m;
    }
    // Rows of a map on a few threads of its own
    protected static void Rows(int n, Action<int> row) { int next = -1; Exception wrong = null; void Go() { try { int j; while ((j = Interlocked.Increment(ref next)) < n) row(j); } catch (Exception e) { wrong = e; } } var t = new Thread[3]; for (int i = 0; i < t.Length; i++) { t[i] = new Thread(Go) { IsBackground = true, Name = "Landform" }; t[i].Start(); } Go(); foreach (var k in t) k.Join(); if (wrong != null) throw new Exception("landform: " + wrong.Message, wrong); }
    protected static void Slopes(Map m, float[] h, float[] o, float least) { int n = m.n; Rows(n, j => { for (int i = 0; i < n; i++) { int l = Math.Max(i - 1, 0), r = Math.Min(i + 1, n - 1), u = Math.Max(j - 1, 0), v = Math.Min(j + 1, n - 1); float a = (h[j * n + r] - h[j * n + l]) / ((r - l) * m.cell), b = (h[v * n + i] - h[u * n + i]) / ((v - u) * m.cell); o[j * n + i] = Mathf.Max(least, Mathf.Sqrt(a * a + b * b)); } }); }
}
