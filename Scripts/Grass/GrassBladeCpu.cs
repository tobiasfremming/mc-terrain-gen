using UnityEngine;

// CPU mirror of Shaders/Compute/GrassBlade.hlsl + GrassCommon.hlsl's GrassBezier (the Ghost of Tsushima blade curve),
// for the tests and for Task 6's LOD morph checks. Same constants, same order of operations; keep the two in sync.
// The LOD half (far thinning, morph, second blade) mirrors GrassCommon.hlsl and Grass.shader's BuildBladeAt.
public static class GrassBladeCpu
{
    public const float BendArch = 0.25f;
    public const float SideCurveP1 = 0.12f;
    public const float SideCurveP2 = 0.18f;
    public const float WindMid = 0.5f;
    public const float BobAmplitude = 0.08f;
    public const float BobLag = 1.2f;
    public const float RoundNormal = 0.4f;
    public const float GlanceWiden = 0.8f;
    const float TwoPi = 6.2831853f;

    // = GrassBladeParams
    public struct Params
    {
        public Vector3 root;
        public Vector3 up;         // unit
        public Vector3 facingDir;  // unit, perpendicular to up: the lean direction (face normal at rest)
        public Vector3 sideDir;    // unit, across the blade
        public float height;       // metres
        public float tilt;         // radians
        public float bend;         // 0..1
        public float sideCurve;    // -1..1
    }

    // = GrassBezier: position and d pos / d t.
    public static void Bezier(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t, out Vector3 pos, out Vector3 tangent)
    {
        float u = 1f - t;
        pos = p0 * (u * u * u) + p1 * (3f * u * u * t) + p2 * (3f * u * t * t) + p3 * (t * t * t);
        tangent = (p1 - p0) * (3f * u * u) + (p2 - p1) * (6f * u * t) + (p3 - p2) * (3f * t * t);
    }

    // = GrassBob
    public static float Bob(float time, float hash01, float t, float windMag) =>
        Mathf.Sin(time * (1.8f + 1.4f * hash01) + hash01 * TwoPi - t * BobLag) * BobAmplitude * (0.3f + windMag);

    // = GrassControlPoints
    public static void ControlPoints(in Params b, Vector3 windVec, float bob,
                                     out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3)
    {
        float h = b.height;
        p0 = b.root;
        p3 = p0 + b.up * (h * Mathf.Cos(b.tilt)) + b.facingDir * (h * Mathf.Sin(b.tilt));
        Vector3 arch = b.up * (b.bend * h * BendArch);
        p1 = Vector3.LerpUnclamped(p0, p3, 0.33f) + arch + b.sideDir * (b.sideCurve * h * SideCurveP1);
        p2 = Vector3.LerpUnclamped(p0, p3, 0.66f) + arch + b.sideDir * (b.sideCurve * h * SideCurveP2);

        Vector3 push = (windVec + b.facingDir * bob) * h;
        p3 += push;
        p2 += push * WindMid;

        float L0 = (p3 - p0).magnitude;
        float L1 = (p1 - p0).magnitude + (p2 - p1).magnitude + (p3 - p2).magnitude;
        float s = h / Mathf.Max((2f * L0 + L1) * (1f / 3f), 1e-5f);
        p1 = p0 + (p1 - p0) * s;
        p2 = p0 + (p2 - p0) * s;
        p3 = p0 + (p3 - p0) * s;
    }

    // The centre-line point at t (what the shader does before widening).
    public static Vector3 Evaluate(in Params b, Vector3 windVec, float bob, float t)
    {
        ControlPoints(b, windVec, bob, out var p0, out var p1, out var p2, out var p3);
        Bezier(p0, p1, p2, p3, t, out var pos, out _);
        return pos;
    }

    // Length of the centre line as a polyline through `samples` evenly spaced t (the tests use 15).
    public static float PolylineLength(in Params b, Vector3 windVec, float bob, int samples)
    {
        ControlPoints(b, windVec, bob, out var p0, out var p1, out var p2, out var p3);
        int n = Mathf.Max(2, samples);
        Bezier(p0, p1, p2, p3, 0f, out var prev, out _);
        float len = 0f;
        for (int i = 1; i < n; i++)
        {
            Bezier(p0, p1, p2, p3, i / (float)(n - 1), out var q, out _);
            len += (q - prev).magnitude;
            prev = q;
        }
        return len;
    }

    // = GrassGlancingWiden
    public static float GlancingWiden(Vector3 V, Vector3 N)
    {
        float g = 1f - Mathf.Abs(Vector3.Dot(V, N));
        return 1f + GlanceWiden * g * g * g;
    }

    // ------------------------------------------------------------------ LOD (Task 6)
    public const int HighSegments = GrassSystem.HighSegments, LowSegments = GrassSystem.LowSegments;
    public const float SecondOffset = 0.06f;   // = GRASS_SECOND_OFFSET

    // = HLSL smoothstep (not Mathf.SmoothStep, which interpolates between its first two arguments).
    public static float SmoothStep(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    // = GrassFarWiden: max(pixel widen, 1 / kept fraction), the kept fraction falling 1 -> 0.25 over thinStart..fadeEnd.
    public static float FarWiden(float d, float thinStart, float fadeEnd, float pixelWiden)
    {
        float keep = Mathf.Lerp(1f, 0.25f, SmoothStep(thinStart, fadeEnd, d));
        return Mathf.Max(pixelWiden, Mathf.Min(1f / keep, 4f));
    }

    // = CSCull's keep test.
    public static bool Kept(float keepHash01, float widen) => keepHash01 * widen < 1f;

    // = GrassFarShrink
    public static float FarShrink(float keepHash01, float widen) =>
        Mathf.Clamp01((1f - keepHash01 * widen) / Mathf.Max(0.1f * (widen - 1f), 1e-6f));

    // = GrassEdgeFade: survivors shrink to zero over the last 10% of thinStart..fadeEnd (the keep test is unchanged).
    public static float EdgeFade(float d, float thinStart, float fadeEnd) =>
        1f - SmoothStep(fadeEnd - 0.1f * (fadeEnd - thinStart), fadeEnd, d);

    // = GrassLodMorph
    public static float LodMorph(float d, float highLodDistance, float morphRange) =>
        Mathf.Clamp01((d - (highLodDistance - morphRange)) / Mathf.Max(morphRange, 1e-4f));

    // = GrassSecondBlade on the two words it changes: own facing (low 16 bits of hash') and own 16-bit hash (high 16).
    public static void SecondBlade(uint facingTilt, uint seed, out uint facingTilt2, out uint seed2)
    {
        uint h = GrassClumpCpu.Hash(seed);
        facingTilt2 = (facingTilt & 0xFFFF0000u) | (h & 0xFFFFu);
        seed2 = (seed & 0xFFFF0000u) | (h >> 16);
    }

    // = GrassBladeFrame
    public static void Frame(Vector3 tangent, Vector3 sideDir, Vector3 up, out Vector3 T, out Vector3 B, out Vector3 N)
    {
        T = (tangent + up * 1e-6f).normalized;
        B = sideDir - T * Vector3.Dot(sideDir, T);
        float bl = B.magnitude;
        B = bl > 1e-5f ? B / bl : Vector3.Cross(T, Mathf.Abs(T.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        N = Vector3.Cross(T, B);
    }

    // = Grass.shader's GrassBladePoint without the glancing extra (it needs a camera; it is a function of the same
    // point, so it changes nothing about which points the morph lands on): curve at t with the per-vertex bob, widened
    // by side x halfWidth x taper along the binormal.
    public static Vector3 Point(in Params b, Vector3 windVec, float windMag, float hash01, float time, float halfWidth, float t, float side)
    {
        float bob = Bob(time, hash01, t, windMag);
        ControlPoints(b, windVec, bob, out var p0, out var p1, out var p2, out var p3);
        Bezier(p0, p1, p2, p3, t, out var pos, out var tangent);
        Frame(tangent, b.sideDir, b.up, out _, out var B, out _);
        float taper = 1f - t * (0.4f + 0.6f * t);
        return pos + B * (side * (halfWidth * taper));
    }

    // The low (3-segment) blade's straight edge at t: what the rasteriser draws between its rows. side is the edge;
    // the low tip row has one vertex (side 0).
    public static Vector3 LowPolyline(in Params b, Vector3 windVec, float windMag, float hash01, float time, float halfWidth, float t, float side)
    {
        float lt = t * LowSegments;
        float k = Mathf.Min(Mathf.Floor(lt), LowSegments - 1f);
        float f = lt - k;
        float k1 = k + 1f;
        float side1 = k1 >= LowSegments ? 0f : side;
        var a = Point(b, windVec, windMag, hash01, time, halfWidth, k / LowSegments, side);
        var c = Point(b, windVec, windMag, hash01, time, halfWidth, k1 / LowSegments, side1);
        return Vector3.LerpUnclamped(a, c, f);
    }

    // = the high draw's vertex: row 0..HighSegments (HighSegments = the tip, side 0), morphed by 'morph' (LodMorph).
    public static Vector3 HighVertex(in Params b, Vector3 windVec, float windMag, float hash01, float time, float halfWidth, int row, float side, float morph)
    {
        float t = row / (float)HighSegments;
        var own = Point(b, windVec, windMag, hash01, time, halfWidth, t, side);
        if (morph <= 0f) return own;
        return Vector3.LerpUnclamped(own, LowPolyline(b, windVec, windMag, hash01, time, halfWidth, t, side), morph);
    }

    // = GrassRoundedNormal
    public static Vector3 RoundedNormal(Vector3 N, Vector3 B, float side)
    {
        float a = side * RoundNormal;
        return N * Mathf.Cos(a) + B * Mathf.Sin(a);
    }
}
