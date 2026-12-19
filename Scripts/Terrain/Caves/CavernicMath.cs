using UnityEngine;

// Leon Denise's "Cavernic" (shadertoy, 2023-01-17: "a noise designed cavern
// with rock and water"), as a cave hall of the CaveNetwork: CaveNetwork.
// CavernicPrim puts one under each fault rift, its abyss dropping into it.
// GPU twin: Shaders/Compute/CaveCavernic.hlsl (same op order). Prototype and
// floater checks: scratchpad cavernic/hall.py.
//
// Changes from his map(), all for a bounded, meshable cave (rework 2026-12-19:
// his structure untouched, after "it doesn't look like the shader"):
// - every gyroid octave fades out by the sample spacing (full strength down to
//   16 samples per wavelength, gone at 4), so coarse LODs do not alias; an
//   octave of his abs() noises (noise2, noise4) fades to its mean (E|gyroid| =
//   0.7546) instead of to 0, so a coarse sample keeps his rock-to-air balance
//   (fading to 0 opened the cave up: 46 % air instead of his 42 % at 1 m);
// - the hall closes in to rock over its edge (his field deflated by up to 2
//   units, more than it can ever reach), and a lake bed lies 1.5-10 m under the
//   water (his water plane is our water: CaveLab fills it).
// No height fades, no bend: 0 floaters at 2 and 4 m in a 440 m hall (prototype
// scratchpad cav2/floaters.py). His water noise, colours and reflections are
// not part of the field.
// At LOD0's 0.5 m spacing the octaves between 0.5 and 2 m came back and broke
// off specks (18 floaters, 12 under 1 m, in six 64 x 40 x 64 m boxes), so the
// band-limit width never goes under MinFeature: the mesh carries nothing finer
// than 1 m (1 floater left, a 6.4 m piece; docs/terrain-research/
// 2026-12-19-floater-diagnosis.md 2.4, model fwfloor.py).
public static class CavernicMath
{
    const float Tau = 6.2831853f;

    static float Gyr(float x, float y, float z)
        => Mathf.Sin(x) * Mathf.Cos(y) + Mathf.Sin(y) * Mathf.Cos(z) + Mathf.Sin(z) * Mathf.Cos(x);

    static float Ss(float e0, float e1, float v)
    {
        float t = (v - e0) / (e1 - e0);
        t = t < 0f ? 0f : (t > 1f ? 1f : t);
        return t * t * (3f - 2f * t);
    }

    // an octave of wavelength lam (units) at sample spacing fwU (units)
    static float Fd(float fwU, float lam)
    {
        float t = (fwU / lam - 0.0625f) / 0.1875f;
        t = t < 0f ? 0f : (t > 1f ? 1f : t);
        return 1f - t * t * (3f - 2f * t);
    }

    static float Mod(float x, float m) => x - m * Mathf.Floor(x / m);

    const float GyrAbsMean = 0.7546f;   // E|gyroid|: where a faded abs() octave goes

    // Floor (metres) on the sample spacing HallAir band-limits by. HLSL twin: MC_CAV_MIN_FEATURE.
    public const float MinFeature = 1f;

    // His map() without the water: > 0 in air (shader units; y = -1 is his water).
    public static float Leon(float x, float y, float z, float fwU)
    {
        x += 0.7f;
        float qy = y, qz = z;
        // global structure: noise(p), p = (x, y, z / 2)
        float dist = 0f, a = 0.5f;
        for (int i = 0; i < 3; i++) { dist += Gyr(x / a, y / a, z * 0.5f / a) * a * Fd(fwU, Tau * a); a *= 0.5f; }
        // subtract medium holes
        float g = 0.5f;
        float rx = Mod(x, g) - 0.5f * g, ry = Mod(y, g) - 0.5f * g, rz = Mod(z * 0.5f, g) - 0.5f * g;
        float shape = Mathf.Sqrt(rx * rx + ry * ry + rz * rz) - g / 1.5f;
        shape = Mathf.Max(dist, Mathf.Abs(shape) - 0.1f);
        dist = Mathf.Max(dist, -Mathf.Abs(shape) * 0.5f);
        // intermediate structure: noise(5x, 1.5y, 5z)
        float n = 0f;
        a = 0.5f;
        for (int i = 0; i < 3; i++) { n += Gyr(5f * x / a, 1.5f * y / a, 5f * z / a) * a * Fd(fwU, Tau * a / 5f); a *= 0.5f; }
        dist += Mathf.Abs(n) * 0.2f;
        // medium vertical details: noise(10x, 2y, 10z)
        n = 0f;
        a = 0.5f;
        for (int i = 0; i < 3; i++) { n += Gyr(10f * x / a, 2f * y / a, 10f * z / a) * a * Fd(fwU, Tau * a / 10f); a *= 0.5f; }
        float n2 = n * n;
        dist += n2 * n2 * 0.1f;
        // extra medium horizontal details: noise4(10 (0.3x, y + cos(2z) 0.05, 0.3z))
        float px = 3f * x, py = 10f * (y + Mathf.Cos(z * 2f) * 0.05f), pz = 3f * z;
        float r = 0f;
        a = 0.5f;
        for (int i = 0; i < 3; i++) { py += r * 0.5f; float f = Fd(fwU, Tau * a / 10f); r += Mathf.Abs(Gyr(px / a, py / a, pz / a) * a) * f + (1f - f) * GyrAbsMean * a; a *= 0.5f; }
        float r2 = r * r;
        dist -= r2 * r2 * 0.03f;
        // surface details: noise2(10x, 10y, 20z)
        px = 10f * x; py = 10f * y; pz = 20f * z;
        r = 0f;
        a = 0.5f;
        for (int i = 0; i < 6; i++) { pz += r * 0.5f; float f = Fd(fwU, Tau * a / 20f); r += Mathf.Abs(Gyr(px / a, py / a, pz / a) * a) * f + (1f - f) * GyrAbsMean * a; a *= 0.5f; }
        dist -= r * 0.05f;
        // inflate / deflate along z, and the ceiling
        dist -= 0.1f + 0.1f * Mathf.Sin(qz);
        dist -= Mathf.Max(0f, qy * 10f) * 0.02f;
        return dist;
    }

    // The hall's outer box (local metres: x along the hall, y up from the water, z across): a lower bound of HallAir.
    public static float Outer(float lx, float ly, float lz, float S, float hx, float top, float hz, float W)
    {
        float ox = Mathf.Abs(lx) - (hx + W), oz = Mathf.Abs(lz) - (hz + W);
        float oy = Mathf.Max(ly - (top + W), -(ly + S * 0.36f));
        float mx = Mathf.Max(ox, 0f), my = Mathf.Max(oy, 0f), mz = Mathf.Max(oz, 0f);
        return Mathf.Sqrt(mx * mx + my * my + mz * mz) + Mathf.Min(Mathf.Max(ox, Mathf.Max(oz, oy)), 0f);
    }

    // The hall's air (metres, < 0 in air), local metres from the water point on the lane.
    // S: metres per unit; (hx, top, hz): the inner box; W: the closing edge; z0: phase along the hall (his travel).
    // minFeature: the floor on fw (tests pass 0 to see the unfloored field; the GPU always uses MinFeature).
    public static float HallAir(float lx, float ly, float lz, float fw, float S, float hx, float top, float hz, float W, float z0,
                                float minFeature = MinFeature)
    {
        float inv = 1f / S;
        float sx = lz * inv, sy = -1f + ly * inv, sz = z0 + lx * inv;
        float d = Leon(sx, sy, sz, Mathf.Max(fw, minFeature) * inv);
        float ex = Mathf.Max(Mathf.Abs(lx) - hx, 0f), ez = Mathf.Max(Mathf.Abs(lz) - hz, 0f), et = Mathf.Max(ly - top, 0f);
        d -= 2f * Ss(0f, 1f, Mathf.Sqrt(ex * ex + ez * ez + et * et) / W);
        float air = -S * d;
        // the lake bed, 1.5 - 10.5 m under the water
        float depth = S * (0.2f + 0.1f * (Mathf.Sin(sx * 1.7f) * Mathf.Cos(sz * 0.6f) + 0.5f * Mathf.Sin(sz * 1.1f + 1f)));
        air = Mathf.Max(air, -depth - ly);
        air = Mathf.Max(air, Outer(lx, ly, lz, S, hx, top, hz, W));
        return Mathf.Max(air, -45f);   // (CaveNetwork.lbAll: only the sign and the surface matter)
    }
}
