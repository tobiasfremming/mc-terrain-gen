using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

// The plaster of a clay house as one mesh, made from its shape (BuiltHouse.Skin): a point in each cell the surface goes through, moved onto it, joined where cells meet (surface nets). In the house's own frame. Any thread
public sealed class ClaySkin
{
    // light: how much sky it sees; flaked: 0.5 where the plaster ends, above it the bricks' mortar; stain: 0..1 where water runs down from the roof; damp: how near the ground
    [StructLayout(LayoutKind.Sequential)] public struct Corner { public Vector3 p; public sbyte nx, ny, nz, nw; public byte light, flaked, stain, damp; }
    public Corner[] corners; public int[] tris; public Bounds box;

    // cell: metres; ground: how high the land is there, from the floor
    public static ClaySkin Make(BuiltHouse h, Func<float, float, float> ground, float cell)
    {
        var box = h.Box; float low = 0f; for (int k = 0; k < 16; k++) { float a = k * 0.3927f; low = Mathf.Min(low, ground(1.2f * h.half.x * Mathf.Cos(a), 1.2f * h.half.y * Mathf.Sin(a))); } low = Mathf.Max(low - 0.35f, -1.6f); var min = new Vector3(-h.half.x - 0.45f, low - 0.5f * cell, -h.half.y - 0.45f); var max = new Vector3(h.half.x + 0.45f, h.high + 0.35f, h.half.y + 0.45f);
        const int B = 5; int bx = Mathf.CeilToInt((max.x - min.x) / cell / B), by = Mathf.CeilToInt((max.y - min.y) / cell / B), bz = Mathf.CeilToInt((max.z - min.z) / cell / B), nx = bx * B + 1, ny = by * B + 1, nz = bz * B + 1; var f = new float[nx * ny * nz]; var fl = new float[f.Length]; for (int i = 0; i < f.Length; i++) f[i] = float.NaN;
        Vector3 P(int x, int y, int z) => min + new Vector3(x, y, z) * cell; float F(Vector3 p, out float flaked) => Mathf.Min(h.Skin(p, out flaked, out _), 9f); float reach = 0.87f * B * cell * 1.25f + 0.05f;
        for (int k = 0; k < bz; k++) for (int j = 0; j < by; j++) for (int i = 0; i < bx; i++)      // only near the surface
        {
            float d = h.Clay(P(i * B, j * B, k * B) + Vector3.one * (0.5f * B * cell)); if (Mathf.Abs(d) > reach + 0.12f) continue; for (int z = k * B; z <= (k + 1) * B; z++) for (int y = j * B; y <= (j + 1) * B; y++) for (int x = i * B; x <= (i + 1) * B; x++) { int q = (z * ny + y) * nx + x; if (float.IsNaN(f[q])) f[q] = F(P(x, y, z), out fl[q]); }
        }
        var o = new ClaySkin(); var c = new List<Corner>(); var t = new List<int>(); var at = new Dictionary<int, int>(); int sx = 1, sy = nx, sz = nx * ny; var step = new[] { sx, sy, sz }; var lo = Vector3.one * 1e9f; var hi = -lo;
        for (int z = 0; z < nz - 1; z++) for (int y = 0; y < ny - 1; y++) for (int x = 0; x < nx - 1; x++)
        {
            int q = (z * ny + y) * nx + x, inside = 0; bool all = true; for (int e = 0; e < 8; e++) { float d = f[q + (e & 1) + (e >> 1 & 1) * sy + (e >> 2) * sz]; if (float.IsNaN(d)) { all = false; break; } if (d > 0f) inside |= 1 << e; } if (!all || inside == 0 || inside == 255) continue;
            var m = Vector3.zero; int n = 0; float flaked = 0f; for (int e = 0; e < 8; e++) for (int a = 0; a < 3; a++) { int g = e | 1 << a; if (g == e || (inside >> e & 1) == (inside >> g & 1)) continue; int u = q + (e & 1) + (e >> 1 & 1) * sy + (e >> 2) * sz, v = u + step[a]; float s = f[u] / (f[u] - f[v]); var w = new Vector3(e & 1, e >> 1 & 1, e >> 2); w[a] += s; m += w; flaked += Mathf.Lerp(fl[u], fl[v], s); n++; }
            var p = P(x, y, z) + m * (cell / n); flaked /= n; at[q] = c.Count; c.Add(Dress(h, ground, p, flaked, cell)); lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p);
        }
        // a quad round every edge that goes through the surface
        for (int z = 1; z < nz - 1; z++) for (int y = 1; y < ny - 1; y++) for (int x = 1; x < nx - 1; x++) { int q = (z * ny + y) * nx + x; for (int a = 0; a < 3; a++) { float d = f[q], e = f[q + step[a]]; if (float.IsNaN(d) || float.IsNaN(e) || d > 0f == e > 0f) continue; int u = step[(a + 1) % 3], v = step[(a + 2) % 3]; if (!at.TryGetValue(q, out int i0) || !at.TryGetValue(q - u, out int i1) || !at.TryGetValue(q - u - v, out int i2) || !at.TryGetValue(q - v, out int i3)) continue; if (d > 0f) { t.Add(i0); t.Add(i1); t.Add(i2); t.Add(i0); t.Add(i2); t.Add(i3); } else { t.Add(i0); t.Add(i2); t.Add(i1); t.Add(i0); t.Add(i3); t.Add(i2); } } }
        o.corners = c.ToArray(); o.tris = t.ToArray(); o.box = c.Count > 0 ? new Bounds(0.5f * (lo + hi), hi - lo) : default; return o;
    }
    static Corner Dress(BuiltHouse h, Func<float, float, float> ground, Vector3 p, float flaked, float cell)
    {
        float e = Mathf.Max(0.02f, 0.4f * cell); float S(Vector3 q) => h.Skin(q, out _, out _); var n = new Vector3(S(p - new Vector3(e, 0f, 0f)) - S(p + new Vector3(e, 0f, 0f)), S(p - new Vector3(0f, e, 0f)) - S(p + new Vector3(0f, e, 0f)), S(p - new Vector3(0f, 0f, e)) - S(p + new Vector3(0f, 0f, e))); n = n.sqrMagnitude > 1e-10f ? n.normalized : Vector3.up;
        byte B(float v) => (byte)(255f * Mathf.Clamp01(v) + 0.5f); sbyte Y(float v) => (sbyte)Mathf.RoundToInt(127f * Mathf.Clamp(v, -1f, 1f)); float room = SiteRules.Smooth(-0.16f, 0.02f, h.Room(p)), door = SiteRules.Smooth(3.2f, 0.6f, (p - new Vector3(h.DoorX, 0.9f, h.Face(0))).magnitude), light = Mathf.Lerp(1f, 0.17f + 0.5f * door, room);
        float stain = 0f; if (room < 0.5f) { float top = -9f; foreach (var b in h.blocks) if (b.dome <= 0f && Mathf.Abs(p.x - b.at.x) < b.half.x + 0.2f && Mathf.Abs(p.z - b.at.y) < b.half.y + 0.2f) top = Mathf.Max(top, b.high + h.rim); if (top > 0f) stain = 0.55f * SiteRules.Smooth(0.95f, 0.05f, top - p.y); foreach (var q in h.Beams) { var m = p.z > 0.5f * (q.a.z + q.b.z) ? q.b : q.a; float under = m.y - p.y; if (!q.through) m = 0.5f * (q.a + q.b); float side = q.through ? Mathf.Abs(p.x - m.x) : new Vector2(p.x - m.x, p.z - m.z).magnitude; if (under > -0.02f && side < 0.2f) stain = Mathf.Max(stain, SiteRules.Smooth(0.19f, 0.03f, side) * SiteRules.Smooth(1.5f, 0.1f, under)); } }
        return new Corner { p = p, nx = Y(n.x), ny = Y(n.y), nz = Y(n.z), light = B(light), flaked = B(0.5f + 2.5f * flaked), stain = B(stain), damp = B(SiteRules.Smooth(0.9f, 0f, p.y - ground(p.x, p.z)) * (1f - room)) };
    }
}
