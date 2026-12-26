using UnityEngine;

// What a thing in the hand would hit: the nearest wood to a short line. Asks only: nothing wakes, nothing is allocated.
public sealed partial class WoodWorld
{
    // a - b: the thing now, world space. True if wood (standing, falling or lying; from about 1.2 cm radius) is within radius of it. point lies on the bark, normal points from the wood to the thing. Then Strike(tree, point, impulse).
    public bool Sweep(Vector3 a, Vector3 b, float radius, out int tree, out int rod, out Vector3 point, out Vector3 normal)
    {
        tree = rod = -1; point = default; normal = Vector3.up; float best = radius; Vector3 lo = Vector3.Min(a, b), hi = Vector3.Max(a, b);
        for (int k = 0; k < _stands.Count; k++)
        {
            var s = _stands[k]; if (s.gone) continue; var t = s.tree; float far = (t != null && t.harmed ? 60f : s.shape.height + 12f) * s.scale + radius;   // broken limbs may lie far off
            if (s.foot.x - far > hi.x || s.foot.x + far < lo.x || s.foot.z - far > hi.z || s.foot.z + far < lo.z) continue;
            if (t != null) { for (int i = 0; i < t.count; i++) if (t.rods[i].mass > 0f) { Vector3 o = t.ShownAt(i, 0f); Rod(k, i, o, t.ShownAt(i, 1f) - o, t.rods[i].radius, t.rods[i].tipRadius, a, b, lo, hi, ref best, ref tree, ref rod, ref point, ref normal); } continue; }
            // at rest: the thing is brought into the tree's own space, not every rod into the world
            Quaternion q = s.tip > 0f ? WoodMath.FromRotVec(s.tipAxis * s.tip) * s.turn : s.turn, back = WoodMath.Conj(q); var h = s.shape; float inv = 1f / s.scale; Vector3 a1 = back * (a - s.foot) * inv, b1 = back * (b - s.foot) * inv, l1 = Vector3.Min(a1, b1), h1 = Vector3.Max(a1, b1), p1 = default, n1 = default; float best1 = best * inv; int had = tree; tree = -1; bool snowy = Laden(s);
            for (int i = 0; i < h.count; i++) Rod(k, i, snowy ? s.hungAt[i] : h.still[i].at, snowy ? s.hungTurn[i] * h.rods[i].end : h.rods[i].end, h.rods[i].radius, h.rods[i].tipRadius, a1, b1, l1, h1, ref best1, ref tree, ref rod, ref p1, ref n1);
            if (tree < 0) tree = had; else { best = best1 * s.scale; point = s.foot + q * (p1 * s.scale); normal = q * n1; }
        }
        return tree >= 0;
    }

    static void Rod(int tree, int i, in Vector3 p, in Vector3 d, float r0, float r1, in Vector3 a, in Vector3 b, in Vector3 lo, in Vector3 hi, ref float best, ref int hit, ref int rod, ref Vector3 point, ref Vector3 normal)
    {
        float m = best + r0; if (Mathf.Min(p.x, p.x + d.x) - m > hi.x || Mathf.Max(p.x, p.x + d.x) + m < lo.x || Mathf.Min(p.y, p.y + d.y) - m > hi.y || Mathf.Max(p.y, p.y + d.y) + m < lo.y || Mathf.Min(p.z, p.z + d.z) - m > hi.z || Mathf.Max(p.z, p.z + d.z) + m < lo.z) return;
        // the nearest points of the two lines: u along the wood, v along a - b
        Vector3 e = b - a, w = p - a; float dd = Mathf.Max(d.sqrMagnitude, 1e-12f), ee = e.sqrMagnitude, de = Vector3.Dot(d, e), dw = Vector3.Dot(d, w), ew = Vector3.Dot(e, w), den = dd * ee - de * de, u, v;
        u = den > 1e-9f * dd * ee ? Mathf.Clamp01((de * ew - ee * dw) / den) : 0f; v = ee > 1e-12f ? Mathf.Clamp01((u * de + ew) / ee) : 0f; u = Mathf.Clamp01((v * de - dw) / dd);
        Vector3 on = p + d * u, gap = a + e * v - on; float l = gap.magnitude, r = Mathf.Lerp(r0, r1, u), clear = l - r; if (clear >= best) return;
        best = clear; hit = tree; rod = i; normal = l > 1e-5f ? gap / l : WoodMath.Side(d.normalized); point = on + normal * r;
    }
}
