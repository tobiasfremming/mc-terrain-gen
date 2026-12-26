using System;
using UnityEngine;

// Geometry of items: capsules, and turns made without Unity's native Quaternion calls (so it runs in tests outside Unity and on any thread).
[Serializable] public struct ItemCapsule
{
    public Vector3 a, b; public float ra, rb;
    public ItemCapsule(Vector3 a, Vector3 b, float ra, float rb) { this.a = a; this.b = b; this.ra = ra; this.rb = rb; }
    public float Radius => 0.5f * (ra + rb);
    public ItemCapsule Moved(Vector3 p, Quaternion q) => new ItemCapsule(p + q * a, p + q * b, ra, rb);
}

public static class ItemMath
{
    public static Quaternion Unit(Quaternion q) { float l = 1f / Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w); return new Quaternion(q.x * l, q.y * l, q.z * l, q.w * l); }
    public static Quaternion Turn(Vector3 unitAxis, float degrees) { float h = degrees * Mathf.Deg2Rad * 0.5f, s = Mathf.Sin(h); return new Quaternion(unitAxis.x * s, unitAxis.y * s, unitAxis.z * s, Mathf.Cos(h)); }
    // The turn that brings x, y, z onto these three (right-angled, unit).
    public static Quaternion Frame(Vector3 x, Vector3 y, Vector3 z)
    {
        float t = x.x + y.y + z.z; Quaternion q;
        if (t > 0f) { float s = Mathf.Sqrt(t + 1f) * 2f; q = new Quaternion((y.z - z.y) / s, (z.x - x.z) / s, (x.y - y.x) / s, 0.25f * s); }
        else if (x.x > y.y && x.x > z.z) { float s = Mathf.Sqrt(1f + x.x - y.y - z.z) * 2f; q = new Quaternion(0.25f * s, (y.x + x.y) / s, (z.x + x.z) / s, (y.z - z.y) / s); }
        else if (y.y > z.z) { float s = Mathf.Sqrt(1f + y.y - x.x - z.z) * 2f; q = new Quaternion((y.x + x.y) / s, 0.25f * s, (z.y + y.z) / s, (z.x - x.z) / s); }
        else { float s = Mathf.Sqrt(1f + z.z - x.x - y.y) * 2f; q = new Quaternion((z.x + x.z) / s, (z.y + y.z) / s, 0.25f * s, (x.y - y.x) / s); }
        return Unit(q);
    }
    // Wood lies along +Y: turns +Y onto `along`; +X (the way a crooked piece bends, after `roll`) ends up level, so that it lies flat.
    public static Quaternion Along(Vector3 along, float roll, float yaw)
    {
        Vector3 y = along.normalized, x = Vector3.Cross(y, Vector3.up);
        x = x.sqrMagnitude < 1e-6f ? new Vector3(Mathf.Cos(yaw * Mathf.Deg2Rad), 0f, -Mathf.Sin(yaw * Mathf.Deg2Rad)) : x.normalized;
        return Frame(x, y, Vector3.Cross(x, y)) * Turn(Vector3.up, -roll);
    }
    public static Vector3 Ahead(float yaw) => new Vector3(Mathf.Sin(yaw * Mathf.Deg2Rad), 0f, Mathf.Cos(yaw * Mathf.Deg2Rad));

    // Air between two capsules, m; below 0 they are inside each other.
    public static float Gap(in ItemCapsule p, in ItemCapsule q)
    {
        Vector3 d1 = p.b - p.a, d2 = q.b - q.a, r = p.a - q.a; float a = Vector3.Dot(d1, d1), e = Vector3.Dot(d2, d2), f = Vector3.Dot(d2, r), s, t;
        if (a < 1e-9f && e < 1e-9f) { s = t = 0f; }
        else if (a < 1e-9f) { s = 0f; t = Mathf.Clamp01(f / e); }
        else
        {
            float c = Vector3.Dot(d1, r);
            if (e < 1e-9f) { t = 0f; s = Mathf.Clamp01(-c / a); }
            else
            {
                float b = Vector3.Dot(d1, d2), den = a * e - b * b; s = den > 1e-9f * a * e ? Mathf.Clamp01((b * f - c * e) / den) : 0.5f; t = (b * s + f) / e;
                if (t < 0f) { t = 0f; s = Mathf.Clamp01(-c / a); } else if (t > 1f) { t = 1f; s = Mathf.Clamp01((b - c) / a); }
            }
        }
        return (p.a + d1 * s - q.a - d2 * t).magnitude - Mathf.LerpUnclamped(p.ra, p.rb, s) - Mathf.LerpUnclamped(q.ra, q.rb, t);
    }

    // Lowest height at which the middle of a ball of radius r over (x, z) clears the capsule from above. False: they never meet there.
    public static bool Over(in ItemCapsule c, float x, float z, float r, out float y)
    {
        y = 0f; float qx = x - c.a.x, qz = z - c.a.z, dx = c.b.x - c.a.x, dz = c.b.z - c.a.z, dy = c.b.y - c.a.y, A = dx * dx + dz * dz, R = r + Mathf.Max(c.ra, c.rb), t;
        if (A < 1e-8f) { t = dy > 0f ? 1f : 0f; }
        else
        {
            float t0 = (qx * dx + qz * dz) / A, K = R * R - (qx * qx + qz * qz - t0 * t0 * A); if (K <= 0f) return false;
            float w = Mathf.Sqrt(K / A), lo = Mathf.Max(0f, t0 - w), hi = Mathf.Min(1f, t0 + w); if (lo > hi) return false;
            t = Mathf.Clamp(t0 + dy * Mathf.Sqrt(K / (A * (A + dy * dy))), lo, hi);
        }
        R = r + Mathf.LerpUnclamped(c.ra, c.rb, t); float ex = qx - dx * t, ez = qz - dz * t, left = R * R - ex * ex - ez * ez; if (left < 0f) return false;
        y = c.a.y + dy * t + Mathf.Sqrt(left); return true;
    }
    public static float Hash01(uint n, uint k) { uint h = n * 0x9E3779B1u ^ (k + 1u) * 0x85EBCA77u; h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15; return (h >> 8) * (1f / 16777216f); }
}
