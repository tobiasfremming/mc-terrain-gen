using System.Collections.Generic;
using UnityEngine;

// Where the bark lies on wood that was broken off a tree: x metres round, y metres along from the thick end, z 1 bark (0 the torn wood inside), w girth in metres. No Unity calls: tested offline.
public static class BarkMap
{
    // Triangles across the seam get points of their own a girth further on.
    public static void Lay(List<Vector3> v, List<Vector3> n, List<Color> c, List<int> t, List<Vector4> u, List<ItemCapsule> chain)
    {
        int links = chain.Count; var x = new Vector3[links]; var from = new float[links]; float along = 0f; float round = 6.28319f * chain[0].ra;
        for (int i = 0; i < links; i++)
        {
            Vector3 d = (chain[i].b - chain[i].a).normalized, w = i == 0 ? (Mathf.Abs(d.x) < 0.8f ? Vector3.right : Vector3.forward) : x[i - 1]; x[i] = (w - d * Vector3.Dot(w, d)).normalized; from[i] = along; along += (chain[i].b - chain[i].a).magnitude;
        }
        u.Clear();
        for (int k = 0; k < v.Count; k++)
        {
            int at = 0; float best = 1e9f, share = 0f;
            for (int i = 0; i < links; i++) { Vector3 e = chain[i].b - chain[i].a; float s = Mathf.Clamp01(Vector3.Dot(v[k] - chain[i].a, e) / Mathf.Max(e.sqrMagnitude, 1e-9f)), far = (v[k] - chain[i].a - e * s).sqrMagnitude; if (far < best) { best = far; at = i; share = s; } }
            Vector3 axis = chain[at].b - chain[at].a, y = axis.normalized, r = v[k] - chain[at].a; float h = Vector3.Dot(r, y); r -= y * h; float thick = Mathf.Lerp(chain[at].ra, chain[at].rb, share), off = r.magnitude;
            bool skin = off > 0.72f * thick && Vector3.Dot(n[k], r) > 0.6f * off; if (!skin) { u.Add(Vector4.zero); continue; }
            float a = Mathf.Atan2(Vector3.Dot(r, Vector3.Cross(y, x[at])), Vector3.Dot(r, x[at])) / 6.28319f; u.Add(new Vector4((a < 0f ? a + 1f : a) * round, from[at] + h, 1f, round));
        }
        var beyond = new Dictionary<int, int>();
        for (int k = 0; k < t.Count; k += 3)
        {
            float lo = 1e9f, hi = -1e9f; for (int j = 0; j < 3; j++) { var q = u[t[k + j]]; if (q.z == 0f) continue; lo = Mathf.Min(lo, q.x); hi = Mathf.Max(hi, q.x); } if (hi - lo < 0.5f * round) continue;
            for (int j = 0; j < 3; j++) { int p = t[k + j]; if (u[p].z == 0f || u[p].x > 0.5f * round) continue; if (!beyond.TryGetValue(p, out int q)) { q = v.Count; beyond[p] = q; v.Add(v[p]); n.Add(n[p]); c.Add(c[p]); u.Add(u[p] + new Vector4(round, 0f, 0f, 0f)); } t[k + j] = q; }
        }
    }
}
