using System;
using System.Collections.Generic;
using UnityEngine;

// The visible surface of a metal thing, in its own axes, and the dents in it: the points are moved for good along the blow, as deep as its energy goes into stretching and bending the sheet, with a soft
// rim. A dent that is there already is stretched further, so each blow adds less. The mesh is made finer round a hit first. Any thread; only making it finer allocates.
public sealed class MetalSkin
{
    public Vector3[] p, dir, rest; public Color32[] look; public int[] tri; public int count, tris;      // look: r bare metal (paint off), g worked (creases), b heat
    public float thin = 0.0012f, deepest = 0.2f, finest = 0.007f; public MetalStuff stuff; public Vector3 lo, hi; public const int Most = 14000;       // thin: of the sheet, m; deepest: no dent goes deeper
    Vector3[] _dir0, _sum, _core; int[] _same, _cut; readonly Vector3 _lo0, _hi0; int _tears; float _holeAt; Vector3 _hole; public float soft = 1f; public const int Tears = 3;      // soft: share of its strength that heat has left; _cut: which torn flap a point belongs to, 0: none
         // _core: the middle of the sheet at each point, now; both sides move by it, so they never cross and no edge opens

    public MetalSkin(List<Vector3> at, List<Vector3> n, List<int> t, MetalStuff stuff, float thin = 0f, bool two = false) { if (thin > 0f) this.thin = thin; this.stuff = stuff; count = at.Count; tris = t.Count; p = at.ToArray(); rest = at.ToArray(); dir = n.ToArray(); _dir0 = n.ToArray(); look = new Color32[count]; _cut = new int[count]; tri = t.ToArray(); Together(); Box(); _lo0 = lo; _hi0 = hi; _core = at.ToArray(); if (two) Middle(); }

    // The nearest point of the other side.
    void Middle()
    {
        float cell = 2f * thin; Vector3Int C(Vector3 v) => new Vector3Int(Mathf.FloorToInt(v.x / cell), Mathf.FloorToInt(v.y / cell), Mathf.FloorToInt(v.z / cell)); var by = new Dictionary<Vector3Int, List<int>>(); for (int i = 0; i < count; i++) { var k = C(rest[i]); if (!by.TryGetValue(k, out var l)) by[k] = l = new List<int>(); l.Add(i); }
        for (int i = 0; i < count; i++) { var k = C(rest[i]); float best = 1.7f * thin; int o = -1; for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++) if (by.TryGetValue(k + new Vector3Int(x, y, z), out var l)) foreach (int j in l) { float d = (rest[j] - rest[i]).magnitude; if (d > 0.3f * thin && d < best - 1e-7f) { best = d; o = j; } } _core[i] = o >= 0 ? 0.5f * (rest[i] + rest[o]) : rest[i] - _dir0[i] * (0.5f * thin); }
    }
    void Box() { lo = hi = p[0]; for (int i = 1; i < count; i++) { lo = Vector3.Min(lo, p[i]); hi = Vector3.Max(hi, p[i]); } }
    // Points that share one normal: at the same place, and smooth there when it was whole.
    void Together()
    {
        _same = new int[count]; _sum = new Vector3[count]; var by = new Dictionary<Vector3Int, List<int>>(); for (int i = 0; i < count; i++) { var k = new Vector3Int(Mathf.RoundToInt(rest[i].x * 1e4f), Mathf.RoundToInt(rest[i].y * 1e4f), Mathf.RoundToInt(rest[i].z * 1e4f)); if (!by.TryGetValue(k, out var l)) by[k] = l = new List<int>(2); int of = i; foreach (int o in l) if (_cut[o] == _cut[i] && Vector3.Dot(_dir0[o], _dir0[i]) > 0.75f) { of = _same[o]; break; } _same[i] = of; l.Add(i); }
    }
    public void Normals()
    {
        Array.Clear(_sum, 0, count); for (int t = 0; t < tris; t += 3) { int a = tri[t], b = tri[t + 1], c = tri[t + 2]; Vector3 m = Vector3.Cross(p[b] - p[a], p[c] - p[a]); _sum[_same[a]] += m; _sum[_same[b]] += m; _sum[_same[c]] += m; } for (int i = 0; i < count; i++) { Vector3 m = _sum[_same[i]]; float l = m.magnitude; if (l > 1e-14f) dir[i] = m / l; }
    }

    // Splits every edge that is too long for its place. An edge is judged by its two ends alone, so neighbours always agree and no gap opens.
    public bool Finer(Vector3 at, float reach, float edge)
    {
        bool any = false; for (int pass = 0; pass < 6 && count < Most; pass++)
        {
            bool Long(int i, int j) { Vector3 a = p[i], b = p[j]; float l = (a - b).magnitude; if (l <= edge) return false; Vector3 d = (b - a) / l; float t = Mathf.Clamp(Vector3.Dot(at - a, d), 0f, l), far = (a + d * t - at).magnitude; return far < reach && l > edge * (1f + 1.5f * far / reach); }
            bool some = false; for (int t = 0; t < tris && !some; t += 3) some = Long(tri[t], tri[t + 1]) || Long(tri[t + 1], tri[t + 2]) || Long(tri[t + 2], tri[t]); if (!some) break; any = true;
            var mid = new Dictionary<long, int>(); var np = new List<Vector3>(p.Length + 256); for (int i = 0; i < count; i++) np.Add(p[i]); var nr = new List<Vector3>(rest); var nn = new List<Vector3>(_dir0); var nc = new List<Vector3>(_core); var nd = new List<Vector3>(dir); var nl = new List<Color32>(look); var nk = new List<int>(_cut); var nt = new List<int>(tris * 2);
            int Mid(int i, int j) { if (!Long(i, j)) return -1; long k = i < j ? (long)i << 32 | (uint)j : (long)j << 32 | (uint)i; if (mid.TryGetValue(k, out int m)) return m; m = np.Count; mid[k] = m; np.Add(0.5f * (p[i] + p[j])); nr.Add(0.5f * (rest[i] + rest[j])); nn.Add((_dir0[i] + _dir0[j]).normalized); nc.Add(0.5f * (_core[i] + _core[j])); nd.Add((dir[i] + dir[j]).normalized); nl.Add(Color32.Lerp(look[i], look[j], 0.5f)); nk.Add(Mathf.Max(_cut[i], _cut[j])); return m; }
            void T(int a, int b, int c) { nt.Add(a); nt.Add(b); nt.Add(c); }
            for (int t = 0; t < tris; t += 3)
            {
                int a = tri[t], b = tri[t + 1], c = tri[t + 2], x = Mid(a, b), y = Mid(b, c), z = Mid(c, a); while (x < 0 && (y >= 0 || z >= 0) || x >= 0 && y < 0 && z >= 0) { int o = a; a = b; b = c; c = o; o = x; x = y; y = z; z = o; }
                if (x < 0) T(a, b, c); else if (y < 0) { T(a, x, c); T(x, b, c); } else if (z < 0) { T(x, b, y); T(a, x, y); T(a, y, c); } else { T(a, x, z); T(x, b, y); T(z, y, c); T(x, y, z); }
            }
            p = np.ToArray(); rest = nr.ToArray(); _dir0 = nn.ToArray(); _core = nc.ToArray(); dir = nd.ToArray(); look = nl.ToArray(); _cut = nk.ToArray(); tri = nt.ToArray(); count = p.Length; tris = tri.Length;
        }
        if (any) Together(); return any;
    }

    // Where a line meets the surface next to `at`, and how far that place has been pushed along the line already.
    bool Meets(Vector3 at, Vector3 way, out Vector3 place, out float pushed)
    {
        float best = 0.35f; place = at; pushed = 0f; for (int t = 0; t < tris; t += 3)
        {
            Vector3 a = p[tri[t]], u = p[tri[t + 1]] - a, v = p[tri[t + 2]] - a, h = Vector3.Cross(way, v); float d = Vector3.Dot(u, h); if (d > -1e-12f && d < 1e-12f) continue; Vector3 s = at - a, k = Vector3.Cross(s, u); float x = Vector3.Dot(s, h) / d, y = Vector3.Dot(way, k) / d; if (x < -1e-3f || y < -1e-3f || x + y > 1.001f) continue; float l = Vector3.Dot(v, k) / d; if (Mathf.Abs(l) + (d < 0f ? 0f : 0.002f) >= best) continue;
            best = Mathf.Abs(l); place = at + way * l; int i = tri[t], j = tri[t + 1], m = tri[t + 2]; pushed = Vector3.Dot((p[i] - rest[i]) * (1f - x - y) + (p[j] - rest[j]) * x + (p[m] - rest[m]) * y, way);
        }
        return best < 0.35f;
    }

    // m, for a sheet that has been pushed in by `had` already: E = 0.6 s t d^2 (stretching; its edges are drawn in, or it would be more) + pi s t^2 d (bending).
    public static float Deep(float energy, float thin, float holds, float had) { float a = 0.6f * holds * thin, b = Mathf.PI * holds * thin * thin, c = a * had * had + b * had + energy; return (Mathf.Sqrt(b * b + 4f * a * c) - b) / (2f * a); }
    // How deep the dent is now, m (0: it only sprang back). share: of the energy that goes into the sheet.
    public float Dent(in MetalHit h, float share, uint seed)
    {
        if (!Meets(h.at, h.way, out Vector3 at, out float had)) return 0f; had = Mathf.Max(had, 0f); float s = stuff.Holds(0f) * Mathf.Max(soft, 0.02f), r = Mathf.Clamp(h.radius, 0.004f, 0.2f), wide = r + 0.05f + 8f * thin, E = h.energy * share - s * s / (2e9f * stuff.stiff) * Mathf.PI * wide * wide * thin; if (E <= 0f) return 0f;
        float would = Deep(E, thin, s, had), deep = Mathf.Min(would, Mathf.Min(Mathf.Max(deepest, had), had + h.room)); if (deep - had < 1e-5f) return 0f; float a = 0.8f * r + 8f * thin + 4f * deep; Finer(at, 1.2f * a, Mathf.Max(0.13f * a, finest)); float flat = 0.35f * r;
        for (int i = 0; i < count; i++)
        {
            Vector3 d = _core[i] - at; float along = Vector3.Dot(d, h.way); if (along > 1.6f * a || along < -1.6f * a) continue; Vector3 o = d - h.way * along; float far = o.magnitude; if (far > 1.5f * a) continue; Vector3 u = far > 1e-6f ? o / far : default;
            // no two rims are alike: it runs further here than there, in a few blunt corners
            float x = (far - flat) / (a * (1f + 0.22f * BreakMath.Noise(u * 1.9f, (int)seed)) - flat); if (x >= 1f) continue; x = Mathf.Max(x, 0f); float f = (1f - x) * (1f - x) * (1f + 2f * x) * Mathf.Clamp01((1.6f * a - Mathf.Abs(along)) / (0.7f * a)), more = deep * f - Vector3.Dot(p[i] - rest[i], h.way); if (more <= 0f) continue; p[i] += h.way * more; _core[i] += h.way * more;
            var c = look[i]; float worked = 6f * x * (1f - x) * deep / a; c.r = (byte)Mathf.Max(c.r, 255f * Mathf.Clamp01(1.25f - far / Mathf.Max(0.9f * r, 0.006f))); c.g = (byte)Mathf.Max(c.g, 255f * Mathf.Clamp01(1.6f * worked)); look[i] = c;
        }
        if (thin < 0.004f && h.room > 0.05f && would > (2.8f * r + 28f * thin) * Mathf.Sqrt(stuff.bends / 0.25f)) Tear(at + h.way * (deep - had), h.way, 1.6f * r + 0.025f, (int)seed); Normals(); Box(); return deep;
    }

    // ---- a blast: it buckles ----------------------------------------------------------------------------------------------------------------------

    // push: N s a square metre at the middle of the thing; share: how much of it bends (a loose thing flies off with the rest). A sheet bulges away from the charge and its edges flap; a barrel or a pan is pushed
    // in on the near side and swells a little at its sides. With sharp folds, for thin metal buckles and does not flow. As deep as sheets go in blast tests: push x size / (thickness x root of density x strength)
    // (after Nurick and Martin 1989). The m it went; too far, and it tears.
    public float Buckle(Vector3 from, float push, float share, uint seed)
    {
        Vector3 size = _hi0 - _lo0, half = 0.5f * size, mid = 0.5f * (_lo0 + _hi0), to = mid - from; float away = Mathf.Max(to.magnitude, 0.02f); to = to.sqrMagnitude > 1e-6f ? to.normalized : Vector3.up; int k = (int)(seed & 1023);
        int a = size.x <= size.y && size.x <= size.z ? 0 : size.y <= size.z ? 1 : 2; Vector3 axis = default; axis[a] = 1f; float wide = 0.5f * (half.x + half.y + half.z - half[a]); bool flat = half[a] < 0.14f * wide; float R = flat ? wide : Mathf.Max(half[a], 0.5f * wide); if (thin > 0.12f * R) return 0f;
        float s = stuff.yield * 1.3e6f * Mathf.Max(soft, 0.02f), would = (flat ? 0.85f : 0.8f) * share * push * R / (thin * Mathf.Sqrt(stuff.density * s)); if (flat) would *= Mathf.Max(0.3f, Mathf.Abs(Vector3.Dot(to, axis))); if (would < 1.5f * thin) return 0f;
        float rips = (flat ? 1f : 1.5f) * R * Mathf.Sqrt(stuff.bends / 2.6f), D = Mathf.Min(would, (flat ? 0.45f : 0.85f) * R); Vector3 way = flat ? axis * (Vector3.Dot(to, axis) < 0f ? -1f : 1f) : to, near = flat ? from : mid - way * (0.9f * R); if (!flat) near += Vector3.ClampMagnitude(Vector3.ProjectOnPlane(from - mid, way), 0.4f * R);
        for (int i = 0; i < 3; i++) near[i] = Mathf.Clamp(near[i], mid[i] - 0.75f * half[i], mid[i] + 0.75f * half[i]); if (flat) near[a] = mid[a]; Finer(mid + 0.5f * D * way, 1.3f * half.magnitude + D, Mathf.Max(0.075f * R, 1.5f * finest)); int longest = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2; float middle = away * away;
        for (int i = 0; i < count; i++)
        {
            Vector3 v = rest[i] - mid, by, q = rest[i]; q = new Vector3(0.64f * q.x + 0.60f * q.y - 0.48f * q.z, -0.77f * q.x + 0.50f * q.y - 0.40f * q.z, 0.62f * q.y + 0.78f * q.z); float n1 = BreakMath.Noise(q * (1.6f / R), k), n2 = BreakMath.Noise(q * (3.1f / R), k + 7), fold = 0.7f * (1f - 3.2f * Mathf.Abs(n1)) + 0.4f * (1f - 3.2f * Mathf.Abs(n2)), here, close = Mathf.Clamp(middle / Mathf.Max((rest[i] - from).sqrMagnitude, 0.04f), 0.4f, 1.6f);
            if (flat) { float r = Vector3.ProjectOnPlane(rest[i] - near, axis).magnitude / R; here = D * (1.15f / (1f + 1.7f * r * r) - 0.12f + 0.20f * Mathf.Clamp(fold, -1f, 1f) * Mathf.Clamp01(0.3f + r)); by = way * Mathf.Min(here, 0.62f * R - Vector3.Dot(p[i] - rest[i], way)); }
            else
            {
                float t = -Vector3.Dot(v, way) / R, e = 1f - Mathf.Abs(v[longest]) / half[longest], g = Mathf.Clamp01((t + 0.25f) / 1.15f); g = g * g * (3f - 2f * g); float lid = Mathf.Lerp(0.28f, 1f, Mathf.Clamp01(e / 0.4f)); Vector3 side = v - way * Vector3.Dot(v, way); side[longest] = 0f;
                here = D * g * lid * close * (1f + 0.28f * Mathf.Clamp(fold, -1f, 1f)); here = Mathf.Max(Mathf.Min(here, 0.62f * R - Vector3.Dot(p[i] - mid, way)), 0f); by = way * here + side * (0.16f * D / R * Mathf.Clamp01(1f - t * t) * lid);
            }
            p[i] += by; _core[i] += by; var c = look[i]; float crease = Mathf.Clamp01(1f - 5f * Mathf.Min(Mathf.Abs(n1), Mathf.Abs(n2))) * Mathf.Clamp01(5f * Mathf.Abs(here) / R); c.g = (byte)Mathf.Max(c.g, 130f * crease * crease); look[i] = c;
        }
        if (would > rips) { Vector3 at = near; float best = float.MaxValue; for (int i = 0; i < count; i++) { float d = (rest[i] - near).sqrMagnitude; if (d < best) { best = d; at = _core[i]; } } Tear(at, way, R * Mathf.Clamp(0.32f + 0.3f * (would / rips - 1f), 0.32f, 0.7f), k); } Normals(); Box(); return D;
    }

    // ---- past its stretch it rips ---------------------------------------------------------------------------------------------------------------------

    // The hole's size, m (0: none came or it was there already), and where; for the scrap that comes off.
    public float Ripped(out Vector3 at) { at = _hole; float a = _holeAt; _holeAt = 0f; return a; }
    // A star of cracks runs out from the place; the flaps between them are bent along the blow and curl, a piece in the middle comes off.
    void Tear(Vector3 at, Vector3 way, float a, int seed)
    {
        if (_tears >= Tears || count > Most || _cut != null && Array.Exists(_cut, c => c != 0) && Near(at) < 1.2f * a) return; _tears++; Finer(at, 1.25f * a, Mathf.Max(0.075f * a, 0.6f * finest)); Vector3 u = Vector3.Cross(way, Mathf.Abs(way.y) < 0.8f ? Vector3.up : Vector3.right).normalized, v = Vector3.Cross(way, u);
        float H(int i) { float x = Mathf.Sin(seed * 12.9898f + i * 78.233f) * 43758.55f; return x - Mathf.Floor(x); } int flaps = 4 + (int)(3.99f * H(0)); float turn = 6.2831853f * H(1); var edge = new float[flaps]; var far = new float[flaps]; var curl = new float[flaps]; for (int i = 0; i < flaps; i++) { edge[i] = (i + 0.55f * (H(i + 10) - 0.5f)) / flaps; far[i] = a * Mathf.Lerp(0.72f, 1.12f, H(i + 20)); curl[i] = Mathf.Lerp(1.1f, 2.7f, H(i + 30)) / a; }
        bool In(Vector3 q, out float r, out float w) { Vector3 d = q - at; float along = Vector3.Dot(d, way), x = Vector3.Dot(d, u), y = Vector3.Dot(d, v); r = Mathf.Sqrt(x * x + y * y); w = (Mathf.Atan2(y, x) + turn) / 6.2831853f; w -= Mathf.Floor(w); return Mathf.Abs(along) < 0.9f * a && r < 1.2f * a; }
        int Flap(float r, float w) { w += 0.05f * BreakMath.Noise(new Vector3(7f * r / a, 3f * w, 0.5f), seed) + 0.025f * BreakMath.Noise(new Vector3(23f * r / a, 0f, 4f * w), seed + 3); w -= Mathf.Floor(w); int k = flaps - 1; for (int i = 0; i < flaps; i++) if (w >= edge[i]) k = i; return k; }
        var nt = new List<int>(tris); var own = new Dictionary<long, int>(); var from = new List<int>(); var flap = new List<int>(); int before = count;
        for (int t = 0; t < tris; t += 3)
        {
            int i0 = tri[t], i1 = tri[t + 1], i2 = tri[t + 2]; if (!In((_core[i0] + _core[i1] + _core[i2]) / 3f, out float r, out float w)) { nt.Add(i0); nt.Add(i1); nt.Add(i2); continue; } if (r < a * (0.20f + 0.07f * BreakMath.Noise(new Vector3(Mathf.Cos(6.2831853f * w), Mathf.Sin(6.2831853f * w), 0f) * 2.7f, seed + 5))) continue; int k = Flap(r, w);
            for (int c = 0; c < 3; c++) { int i = tri[t + c]; if (!In(_core[i], out float ri, out _) || ri >= far[k]) { nt.Add(i); continue; } long key = (long)i << 8 | (uint)k; if (!own.TryGetValue(key, out int m)) { own[key] = m = before + from.Count; from.Add(i); flap.Add(k); } nt.Add(m); }
        }
        int add = from.Count; if (add == 0) return; int all = before + add; Array.Resize(ref p, all); Array.Resize(ref rest, all); Array.Resize(ref dir, all); Array.Resize(ref _dir0, all); Array.Resize(ref _core, all); Array.Resize(ref look, all); Array.Resize(ref _cut, all); tri = nt.ToArray(); tris = tri.Length; count = all;
        for (int j = 0; j < add; j++)
        {
            int i = from[j], m = before + j, k = flap[j]; In(_core[i], out float r, out _); float mean = ((k + 1 < flaps ? edge[k + 1] : 1f + edge[0]) + edge[k]) * 0.5f * 6.2831853f - turn, x = far[k] - r, c = curl[k]; Vector3 e = u * Mathf.Cos(mean) + v * Mathf.Sin(mean), by = e * (x - Mathf.Sin(c * x) / c) + way * ((1f - Mathf.Cos(c * x)) / c), off = p[i] - _core[i]; Quaternion q = MetalMath.Small(Vector3.Cross(-e, way).normalized * (c * x));
            rest[m] = rest[i]; _dir0[m] = _dir0[i]; dir[m] = q * dir[i]; _core[m] = _core[i] + by; p[m] = _core[m] + q * off; _cut[m] = _tears * 16 + k + 1; var l = look[i]; l.g = (byte)Mathf.Max(l.g, 200f * Mathf.Clamp01(c * x * 0.6f)); if (r < 0.34f * a) l.r = 255; look[m] = l;
        }
        Together(); _hole = at; _holeAt = a;
    }
    float Near(Vector3 at) { float d = float.MaxValue; for (int i = 0; i < count; i++) if (_cut[i] != 0) d = Mathf.Min(d, (_core[i] - at).magnitude); return d; }

    // Glow: degrees C at some places (rest axes); each point takes from the places near it. True: something has changed.
    public bool Heat(Vector3[] at, float[] hot, int n)
    {
        bool any = false; for (int i = 0; i < count; i++) { float sum = 0f, all = 0f; for (int k = 0; k < n; k++) { float w = 1f / ((rest[i] - at[k]).sqrMagnitude + 4e-4f); w *= w; sum += w * hot[k]; all += w; } byte b = (byte)(255f * Mathf.Clamp01(sum / Mathf.Max(all, 1e-9f) / 1200f)); if (b != look[i].b) { look[i].b = b; any = true; } } return any;
    }

    // What a tool leaves on something too thick to dent: a bright scar.
    public void Scar(Vector3 at, float radius) { float r = Mathf.Max(radius, 0.008f); Finer(at, r, Mathf.Max(0.4f * r, finest)); for (int i = 0; i < count; i++) { float x = (p[i] - at).magnitude / r; if (x < 1f) { var c = look[i]; c.r = (byte)Mathf.Max(c.r, 255f * Mathf.Clamp01(1.4f * (1f - x))); look[i] = c; } } }

    // Follows a bar. The scars come along: they belong to the points.
    public void Follow(MetalBar b) { for (int i = 0; i < count; i++) { b.At(rest[i], out p[i], out var q); dir[i] = q * _dir0[i]; float f = Mathf.Clamp(rest[i].x / b.step + 0.5f * (b.n - 1), 0f, b.n - 2); look[i].g = (byte)(255f * Mathf.Clamp01(2.5f * b.strain[(int)f])); } Box(); }

    // ---- colliders: the outermost points of each cell of a grid -----------------------------------------------------------------------------------

    static readonly Vector3[] s_ways = Ways(); static Vector3[] Ways() { var l = new Vector3[42]; for (int i = 0; i < l.Length; i++) { float y = 1f - 2f * (i + 0.5f) / l.Length, r = Mathf.Sqrt(1f - y * y), a = i * 2.39996f; l[i] = new Vector3(r * Mathf.Cos(a), y, r * Mathf.Sin(a)); } return l; }
    public static int Corners => s_ways.Length;
    // A few mm fatter than a thin sheet is: hulls want a body. cells: how many along x, y, z; at: Corners points for each cell; any: which cells hold something. By where the triangles were at first, so that a cell stays the same part of the thing.
    public void Hulls(Vector3Int cells, Vector3 lo0, Vector3 hi0, Vector3[] at, float[] far, bool[] any)
    {
        int w = s_ways.Length; float pad = Mathf.Max(0f, 0.003f - 0.5f * thin); Array.Clear(any, 0, any.Length); for (int i = 0; i < far.Length; i++) far[i] = float.MinValue; Vector3 size = Vector3.Max(hi0 - lo0, Vector3.one * 1e-4f);
        for (int t = 0; t < tris; t += 3)
        {
            Vector3 m = (rest[tri[t]] + rest[tri[t + 1]] + rest[tri[t + 2]]) / 3f - lo0; int c = Mathf.Clamp((int)(m.x / size.x * cells.x), 0, cells.x - 1) + cells.x * (Mathf.Clamp((int)(m.y / size.y * cells.y), 0, cells.y - 1) + cells.y * Mathf.Clamp((int)(m.z / size.z * cells.z), 0, cells.z - 1)); any[c] = true;
            for (int k = 0; k < 3; k++) { Vector3 v = p[tri[t + k]] + dir[tri[t + k]] * pad; for (int d = 0; d < w; d++) { float e = Vector3.Dot(v, s_ways[d]); if (e > far[c * w + d]) { far[c * w + d] = e; at[c * w + d] = v; } } }
        }
    }
}
