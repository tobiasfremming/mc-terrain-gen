using System.Collections.Generic;
using UnityEngine;

// Poles, beams and sticks cut from trees: a walk of uneven, kinked bits from one place to another, thick here and thin there (.claude/skills/crooked-branches). As a mesh, and as capsules for ClothFast.
// Any thread, the same for the same seed
public sealed class Branches
{
    public sealed class Limb { public Vector3[] p; public float[] r; public uint seed; public bool cut = true, holds = true; public int look; }       // look: 0 bark, 1 cord; holds: a cloth can lie on it
    public readonly List<Limb> limbs = new List<Limb>();
    public static float U(uint a, uint b, uint c) => (TerrainNoise.Hash(a, b, c) >> 8) * (1f / 16777216f);

    // From a to b. crook: how far it strays from the straight way, share of its length. through: places on the way it has to pass
    public Limb Grow(Vector3 a, Vector3 b, float ra, float rb, float crook, uint seed, params Vector3[] through)
    {
        var p = new List<Vector3> { a }; var by = new List<Vector3>(through) { b }; float whole = 0f, been = 0f; { var q = a; foreach (var t in by) { whole += (t - q).magnitude; q = t; } } uint k = 0; var r = new List<float> { ra }; var from = a; foreach (var to in by) { Leg(from, to); from = to; }
        void Leg(Vector3 s, Vector3 e)
        {
            var d = e - s; float len = d.magnitude; if (len < 1e-4f) return; var way = d / len; var u = Across(way); var w = Vector3.Cross(way, u); var bits = new List<float>(); float sum = 0f; while (sum < len) { float l = Mathf.Lerp(0.6f, 1.4f, U(seed, k++, 1)) * Mathf.Clamp(0.11f * whole + 0.05f, 0.1f, 0.3f); bits.Add(l); sum += l; }
            // each bit goes off its own way, now and then with a sharp bend; then the whole is turned back to where it has to end
            var off = new Vector2[bits.Count + 1]; Vector2 lean = Vector2.zero; for (int i = 0; i < bits.Count; i++) { bool sharp = U(seed, k, 2) < 0.25f; float turn = 6.2832f * U(seed, k, 3), much = Mathf.Tan(Mathf.Deg2Rad * (sharp ? Mathf.Lerp(20f, 34f, U(seed, k, 4)) : 15f * U(seed, k, 4))); k++; lean = 0.55f * lean + much * new Vector2(Mathf.Cos(turn), Mathf.Sin(turn)); off[i + 1] = off[i] + lean * bits[i]; }
            var end = off[bits.Count]; float most = 1e-4f, at = 0f; for (int i = 1; i <= bits.Count; i++) { at += bits[i - 1]; off[i] -= end * (at / sum); most = Mathf.Max(most, off[i].magnitude); } float fit = Mathf.Min(1f, crook * len / most); at = 0f;
            for (int i = 1; i <= bits.Count; i++) { at += bits[i - 1]; float t = at / sum; p.Add(i == bits.Count ? e : s + d * t + fit * (off[i].x * u + off[i].y * w)); r.Add(Mathf.Lerp(ra, rb, (been + t * len) / whole) * Mathf.Lerp(0.84f, 1.2f, U(seed, k++, 5))); } been += len;
        }
        r[r.Count - 1] = rb; var o = new Limb { p = p.ToArray(), r = r.ToArray(), seed = seed }; limbs.Add(o); return o;
    }
    // Short ends of twigs that were hacked off
    public void Stubs(Limb of, float share, uint seed)
    {
        for (int i = 1; i + 1 < of.p.Length; i++) { uint n = (uint)i; if (U(seed, n, 11) > share) continue; var way = (of.p[i + 1] - of.p[i - 1]).normalized; var u = Across(way); var w = Vector3.Cross(way, u); float a = 6.2832f * U(seed, n, 12), len = Mathf.Lerp(0.05f, 0.16f, U(seed, n, 13)), r = of.r[i] * Mathf.Lerp(0.3f, 0.5f, U(seed, n, 14)); var side = Mathf.Cos(a) * u + Mathf.Sin(a) * w; Grow(of.p[i], of.p[i] + side * (of.r[i] + len) + way * (0.9f * len), r, 0.7f * r, 0.12f, TerrainNoise.Hash(seed, n, 15u)).holds = false; }
    }
    // A pole that was cut just over where it forks: something can lie in it. top: the bottom of the fork. along: the way what lies in it goes
    public Limb Fork(Vector3 foot, Vector3 top, float r, Vector3 along, float crook, uint seed)
    {
        var o = Grow(foot, top, r, 0.78f * r, crook, seed); o.cut = false; var up = (top - o.p[o.p.Length - 2]).normalized; var side = Vector3.Cross(along, Vector3.up).normalized; for (int k = 0; k < 2; k++) { uint n = (uint)k; float s = k == 0 ? 1f : -1f, len = Mathf.Lerp(0.16f, 0.3f, U(seed, n, 21)); Grow(top - 0.03f * up, top + s * side * (0.055f + 0.3f * len) + Vector3.up * len, 0.62f * r, 0.42f * r, 0.1f, TerrainNoise.Hash(seed, n, 22u)).holds = false; } return o;
    }
    // Cord wound round where two limbs cross
    public void Lash(Vector3 at, Vector3 one, Vector3 other, float ra, float rb, uint seed)
    {
        one.Normalize(); other.Normalize(); var n = Vector3.Cross(one, other); if (n.sqrMagnitude < 0.01f) n = Across(one); n.Normalize(); float deep = ra + rb; for (int k = 0; k < 2; k++) for (int t = 0; t < 3; t++)
        {
            // round both, slantwise over the crossing, first one way and then the other
            var way = (k == 0 ? one + other : one - other).normalized; var over = Vector3.Cross(way, n).normalized; float r = 0.0055f, wide = 1.25f * Mathf.Max(ra, rb); var ring = new Vector3[11]; var thick = new float[11]; for (int i = 0; i < 11; i++) { float a = 6.2832f * i / 10f + 0.2f, c = Mathf.Cos(a), s = Mathf.Sin(a), wob = 1f + 0.06f * (U(seed, (uint)(i % 10 + 10 * t + 40 * k), 31) - 0.5f); ring[i] = at + way * ((t - 1) * 0.0125f) + (over * (wide * c) + n * ((deep + r) * s)) * wob; thick[i] = r; } limbs.Add(new Limb { p = ring, r = thick, seed = seed, cut = false, look = 1 });
        }
    }
    // Turns of cord round one limb
    public void Loop(Vector3 at, Vector3 way, float r, int turns, uint seed)
    {
        way.Normalize(); var u = Across(way); var w = Vector3.Cross(way, u); for (int t = 0; t < turns; t++) { var ring = new Vector3[11]; var thick = new float[11]; for (int i = 0; i < 11; i++) { float a = 6.2832f * i / 10f; ring[i] = at + way * ((t - 0.5f * (turns - 1)) * 0.012f + 0.004f * Mathf.Sin(a + t)) + (Mathf.Cos(a) * u + Mathf.Sin(a) * w) * (r + 0.004f); thick[i] = 0.0055f; } limbs.Add(new Limb { p = ring, r = thick, seed = seed, cut = false, look = 1 }); }
    }
    public void Cord(Vector3 a, Vector3 b, float sag, uint seed) { var p = new Vector3[6]; var r = new float[6]; for (int i = 0; i < 6; i++) { float t = i / 5f; p[i] = Vector3.Lerp(a, b, t) + Vector3.down * (4f * sag * t * (1f - t)); r[i] = 0.0055f; } limbs.Add(new Limb { p = p, r = r, seed = seed, look = 1 }); }

    public static Vector3 Across(Vector3 d) => Vector3.Cross(d, Mathf.Abs(d.y) < 0.8f ? Vector3.up : Vector3.right).normalized;
    // What a cloth can lie on
    public ClothPole[] Poles() { var o = new List<ClothPole>(); foreach (var l in limbs) if (l.look == 0 && l.holds) for (int i = 0; i + 1 < l.p.Length; i++) o.Add(new ClothPole { a = l.p[i], b = l.p[i + 1], ra = l.r[i], rb = l.r[i + 1] }); return o.ToArray(); }
    // The highest bark over a spot, going along a limb
    public static Vector3 On(Limb l, float t, out float r) { float whole = 0f; for (int i = 0; i + 1 < l.p.Length; i++) whole += (l.p[i + 1] - l.p[i]).magnitude; float left = Mathf.Clamp01(t) * whole; for (int i = 0; i + 1 < l.p.Length; i++) { float d = (l.p[i + 1] - l.p[i]).magnitude; if (left <= d || i + 2 == l.p.Length) { float s = Mathf.Clamp01(left / Mathf.Max(d, 1e-6f)); r = Mathf.Lerp(l.r[i], l.r[i + 1], s); return Vector3.Lerp(l.p[i], l.p[i + 1], s); } left -= d; } r = l.r[0]; return l.p[0]; }

    // skin: x round it and y along it, m; z its radius, m; w what it is: 0 bark, 1 cut wood, 2 cord, and behind the point a number of its own
    public sealed class Shape { public Vector3[] p, n; public Vector4[] skin; public int[] tris; public Vector3 low, high; }
    public Shape Done(bool far = false)
    {
        var p = new List<Vector3>(); var n = new List<Vector3>(); var skin = new List<Vector4>(); var t = new List<int>(); foreach (var l in limbs)
        {
            if (far && (l.look == 1 || l.r[0] < 0.012f)) continue; int m = l.p.Length, sides = l.look == 1 ? 4 : far ? 4 : l.r[0] > 0.03f ? 9 : 6, first = p.Count; float own = 0.05f + 0.9f * U(l.seed, 41, 1), along = 0f; var u = Across((l.p[1] - l.p[0]).normalized); bool ring = l.look == 1 && (l.p[0] - l.p[m - 1]).sqrMagnitude < 1e-6f;
            for (int i = 0; i < m; i++)
            {
                var way = i == 0 ? l.p[1] - l.p[0] : i == m - 1 ? l.p[m - 1] - l.p[m - 2] : (l.p[i + 1] - l.p[i]).normalized + (l.p[i] - l.p[i - 1]).normalized; way.Normalize(); u = (u - way * Vector3.Dot(u, way)).normalized; var w = Vector3.Cross(way, u); if (i > 0) along += (l.p[i] - l.p[i - 1]).magnitude;
                for (int k = 0; k <= sides; k++) { float a = 6.2832f * k / sides, lump = l.look == 1 ? 1f : Mathf.Lerp(0.88f, 1.12f, U(l.seed, (uint)(i * 32 + k % sides), 42)); var d = Mathf.Cos(a) * u + Mathf.Sin(a) * w; p.Add(l.p[i] + d * (l.r[i] * lump)); n.Add(d); skin.Add(new Vector4(l.r[i] * a, along, l.r[i], (l.look == 1 ? 2f : 0f) + own)); }
                if (i > 0) for (int k = 0; k < sides; k++) { int q = first + (i - 1) * (sides + 1) + k, s = q + sides + 1; t.Add(q); t.Add(q + 1); t.Add(s); t.Add(s); t.Add(q + 1); t.Add(s + 1); }
            }
            if (!l.cut || ring || l.look == 1) continue; for (int e = 0; e < 2; e++) { int i = e == 0 ? 0 : m - 1; var way = (e == 0 ? l.p[0] - l.p[1] : l.p[m - 1] - l.p[m - 2]).normalized; int c = p.Count; p.Add(l.p[i] + way * (0.25f * l.r[i])); n.Add(way); skin.Add(new Vector4(0f, 0f, l.r[i], 1f + own)); for (int k = 0; k <= sides; k++) { p.Add(p[first + i * (sides + 1) + k]); n.Add(way); skin.Add(new Vector4(l.r[i], 0f, l.r[i], 1f + own)); } for (int k = 0; k < sides; k++) { t.Add(c); if (e == 0) { t.Add(c + 2 + k); t.Add(c + 1 + k); } else { t.Add(c + 1 + k); t.Add(c + 2 + k); } } }
        }
        var o = new Shape { p = p.ToArray(), n = n.ToArray(), skin = skin.ToArray(), tris = t.ToArray(), low = Vector3.one * 1e9f, high = Vector3.one * -1e9f }; foreach (var q in p) { o.low = Vector3.Min(o.low, q); o.high = Vector3.Max(o.high, q); } return o;
    }
}
