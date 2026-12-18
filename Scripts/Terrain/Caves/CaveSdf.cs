using UnityEngine;

// Pure static SDF maths for the cave carve. Negative = inside the shape (air,
// when the shape is a cave primitive). Kept branch-light and free of Unity
// helpers beyond Vector3 so DensityCaves.hlsl can mirror it line for line.
public static class CaveSdf
{
    // Polynomial smooth minimum (IQ). Exactly min(a, b) once |a - b| >= k,
    // so a far-away term leaves the other bit-identical.
    public static float SmoothMin(float a, float b, float k)
    {
        if (k <= 0f) return Mathf.Min(a, b);
        float h = Mathf.Max(k - Mathf.Abs(a - b), 0f) / k;
        return Mathf.Min(a, b) - h * h * k * 0.25f;
    }

    public static float SmoothMax(float a, float b, float k) => -SmoothMin(-a, -b, k);

    // Distance to segment ab; t is the clamped projection parameter.
    public static float SegmentDistance(Vector3 p, Vector3 a, Vector3 b, out float t)
    {
        Vector3 ab = b - a;
        float len2 = Vector3.Dot(ab, ab);
        t = len2 > 1e-12f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / len2) : 0f;
        return (p - (a + ab * t)).magnitude;
    }

    public static float Capsule(Vector3 p, Vector3 a, Vector3 b, float r)
        => SegmentDistance(p, a, b, out _) - r;

    // Capsule whose air is cut off below a floor plane `floorDepth` under the
    // axis (along `up`): max(capsule, floor plane). c is the axis point
    // closest to p, r the radius there.
    public static float FlatCapsule(Vector3 p, Vector3 c, float r, Vector3 up, float floorDepth)
    {
        Vector3 d = p - c;
        float capsule = d.magnitude - r;
        float floor = -floorDepth - Vector3.Dot(d, up);
        return Mathf.Max(capsule, floor);
    }

    // Ellipsoid "distance": IQ's (k0 - 1) * k0 / k1, which is close to the
    // Euclidean distance near the surface, maxed with |q| - max(r) (the
    // bounding sphere), because the IQ form badly underestimates far from a
    // flat ellipsoid. Same zero set; the value is >= -max(r) everywhere
    // (k0 / k1 lies in [min(r), max(r)]) and >= |q| - max(r). Local point q,
    // semi-axes r.
    public static float Ellipsoid(Vector3 q, Vector3 r)
    {
        float ux = q.x / r.x, uy = q.y / r.y, uz = q.z / r.z;
        float k0 = Mathf.Sqrt(ux * ux + uy * uy + uz * uz);
        float vx = ux / r.x, vy = uy / r.y, vz = uz / r.z;
        float k1 = Mathf.Sqrt(vx * vx + vy * vy + vz * vz);
        float maxR = Mathf.Max(r.x, Mathf.Max(r.y, r.z));
        float ratio = k1 > 1e-12f ? k0 / k1 : maxR;
        return Mathf.Max((k0 - 1f) * ratio, q.magnitude - maxR);
    }

    // Ellipsoid with a flat floor: air only above local y = floorY.
    public static float EllipsoidWithFloor(Vector3 q, Vector3 r, float floorY)
        => Mathf.Max(Ellipsoid(q, r), floorY - q.y);

    // Capped cylinder along local y: radial distance `radial` from the axis,
    // height y, caps at y0 < y1, radius r. Exact.
    public static float Cylinder(float radial, float y, float y0, float y1, float r)
    {
        float dx = radial - r;
        float dy = Mathf.Max(y0 - y, y - y1);
        float ox = Mathf.Max(dx, 0f), oy = Mathf.Max(dy, 0f);
        return Mathf.Min(Mathf.Max(dx, dy), 0f) + Mathf.Sqrt(ox * ox + oy * oy);
    }

    // Capped cone along local y, base radius rb at y = 0, tip at y = h (h may
    // be negative: tip down). radial = distance from the axis. A bound, not
    // exact; used by speleothems (Task 6).
    public static float Cone(float radial, float y, float h, float rb)
    {
        float ah = Mathf.Abs(h);
        float s = h >= 0f ? y : -y;               // height along the cone, 0 at the base
        float rr = rb * (1f - Mathf.Clamp01(s / Mathf.Max(ah, 1e-6f)));
        float side = (radial - rr) * ah / Mathf.Sqrt(ah * ah + rb * rb);
        float caps = Mathf.Max(-s, s - ah);
        return Mathf.Max(side, caps);
    }

    // Signed fBm of the project's 3D value noise in [-1, 1]: each octave is
    // centred (2 n - 1) and faded by DetailFade on its own wavelength, so a
    // faded octave vanishes instead of shifting the mean. Same octave offsets
    // and frequency step as TerrainNoise.Fbm3.
    public static float SignedFbm3(Vector3 p, int octaves, uint seed, float filterWidth)
    {
        float s = 0f, amp = 0.5f, f = 1f, norm = 0f;
        for (int o = 0; o < octaves; o++)
        {
            norm += amp;
            float w = TerrainNoise.DetailFade(filterWidth * f, 1f);
            if (w > 0f)
                s += amp * w * (2f * TerrainNoise.VNoise3(p.x * f + o * 13.1f, p.y * f + o * 7.7f, p.z * f - o * 5.3f,
                                                          seed + (uint)(o * 131)) - 1f);
            amp *= 0.5f;
            f *= 2.02f;
        }
        return s / norm;
    }

    // Smootherstep (Perlin's quintic): 0 at x <= e0, 1 at x >= e1, flat ends.
    public static float Smootherstep(float e0, float e1, float x)
    {
        float t = Mathf.Clamp01((x - e0) / (e1 - e0));
        return t * t * t * (t * (t * 6f - 15f) + 10f);
    }

    // TerrainNoise.VNoise3 at the point (ix + fx, iy + fy, iz + fz): an
    // integer lattice base plus a small float part, so the noise keeps full
    // float precision far from the origin (CaveNetwork's key frames). Same
    // corner hashes and cubic interpolation, so it is the same noise field.
    public static float VNoise3Split(int ix, int iy, int iz, float fx, float fy, float fz, uint seed)
    {
        float flx = Mathf.Floor(fx), fly = Mathf.Floor(fy), flz = Mathf.Floor(fz);
        int cx = ix + (int)flx, cy = iy + (int)fly, cz = iz + (int)flz;
        float tx = fx - flx, ty = fy - fly, tz = fz - flz;
        float ux = tx * tx * (3f - 2f * tx);
        float uy = ty * ty * (3f - 2f * ty);
        float uz = tz * tz * (3f - 2f * tz);

        float n000 = H3(cx, cy, cz, seed),         n100 = H3(cx + 1, cy, cz, seed);
        float n010 = H3(cx, cy + 1, cz, seed),     n110 = H3(cx + 1, cy + 1, cz, seed);
        float n001 = H3(cx, cy, cz + 1, seed),     n101 = H3(cx + 1, cy, cz + 1, seed);
        float n011 = H3(cx, cy + 1, cz + 1, seed), n111 = H3(cx + 1, cy + 1, cz + 1, seed);

        float nx00 = n000 + ux * (n100 - n000), nx10 = n010 + ux * (n110 - n010);
        float nx01 = n001 + ux * (n101 - n001), nx11 = n011 + ux * (n111 - n011);
        float ny0 = nx00 + uy * (nx10 - nx00), ny1 = nx01 + uy * (nx11 - nx01);
        return ny0 + uz * (ny1 - ny0);
    }

    // TerrainNoise's 3D corner hash (x + (y + 157 z)), as MC_H3 on the GPU.
    static float H3(int ix, int iy, int iz, uint seed)
        => TerrainNoise.Hash(unchecked((uint)ix), unchecked((uint)(iy + iz * 157)), seed) * (1f / 4294967296f);

    // Orthonormal tangent basis (e1, e2) for a unit normal n (Duff et al.
    // 2017, "Building an orthonormal basis, revisited"). For n = +Y it gives
    // e1 = +X, e2 = -Z.
    public static void Basis(Vector3 n, out Vector3 e1, out Vector3 e2)
    {
        float sign = n.z >= 0f ? 1f : -1f;
        float a = -1f / (sign + n.z);
        float b = n.x * n.y * a;
        e1 = new Vector3(1f + sign * n.x * n.x * a, sign * b, -sign * n.x);
        e2 = new Vector3(b, sign + n.y * n.y * a, -n.y);
    }
}
