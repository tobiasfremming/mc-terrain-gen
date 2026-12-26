using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

// A landform whose large shape is laid out once as a map of itself, when somebody first comes near. It takes seconds, so one that is in use keeps it: beyond a few, those that nobody asked in the last minute lose theirs, and can make the same map again from the seed
public abstract class Tabled : RockForm
{
    protected sealed class Map { public int n; public float cell, from; public float[] a, b, c; public float At(float[] t, float x, float z) { float u = Mathf.Clamp((x - from) / cell, 0, n - 1.01f), v = Mathf.Clamp((z - from) / cell, 0, n - 1.01f); int i = (int)u, j = (int)v, k = j * n + i; u -= i; v -= j; float p = t[k] + (t[k + 1] - t[k]) * u, q = t[k + n] + (t[k + n + 1] - t[k + n]) * u; return p + (q - p) * v; } }
    volatile Map _map; int _used; static readonly List<Tabled> s_kept = new List<Tabled>(); const int kIdle = 60000; public static int Keeps = 12;      // the ten of the world, some 15 MB each: none is made twice
    protected Tabled(int seed) : base(seed) { }
    protected abstract Map Lay();
    protected Map Laid()
    {
        int now = Environment.TickCount; var m = _map; if (m != null) { if (now - _used > 250) { _used = now; if (s_kept.Count > Keeps) Trim(null); } return m; }      // you stand on it, or it is being drawn
        lock (this) { if (_map != null) return _map; m = Lay(); _used = Environment.TickCount; _map = m; }
        Trim(this); return m;
    }
    static void Trim(Tabled made)
    {
        lock (s_kept)
        {
            if (made != null) { s_kept.Remove(made); s_kept.Add(made); } int now = Environment.TickCount; while (s_kept.Count > Keeps) { int old = 0; for (int i = 1; i < s_kept.Count; i++) if (now - s_kept[i]._used > now - s_kept[old]._used) old = i; if (now - s_kept[old]._used < kIdle) break; s_kept[old]._map = null; s_kept.RemoveAt(old); }
        }
    }
    // Rows of a map on a few threads of its own
    protected static void Rows(int n, Action<int> row) { int next = -1; Exception wrong = null; void Go() { try { int j; while ((j = Interlocked.Increment(ref next)) < n) row(j); } catch (Exception e) { wrong = e; } } var t = new Thread[3]; for (int i = 0; i < t.Length; i++) { t[i] = new Thread(Go) { IsBackground = true, Name = "Landform" }; t[i].Start(); } Go(); foreach (var k in t) k.Join(); if (wrong != null) throw new Exception("landform: " + wrong.Message, wrong); }
    protected static void Slopes(Map m, float[] h, float[] o, float least) { int n = m.n; Rows(n, j => { for (int i = 0; i < n; i++) { int l = Math.Max(i - 1, 0), r = Math.Min(i + 1, n - 1), u = Math.Max(j - 1, 0), v = Math.Min(j + 1, n - 1); float a = (h[j * n + r] - h[j * n + l]) / ((r - l) * m.cell), b = (h[v * n + i] - h[u * n + i]) / ((v - u) * m.cell); o[j * n + i] = Mathf.Max(least, Mathf.Sqrt(a * a + b * b)); } }); }
}
