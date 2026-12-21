using UnityEngine;

// CPU mirror of Shaders/Compute/GrassBlade.hlsl + GrassCommon.hlsl's GrassBezier (the Ghost of Tsushima blade curve),
// for the tests and for Task 6's LOD morph checks. Same constants, same order of operations; keep the two in sync.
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

    // = GrassRoundedNormal
    public static Vector3 RoundedNormal(Vector3 N, Vector3 B, float side)
    {
        float a = side * RoundNormal;
        return N * Mathf.Cos(a) + B * Mathf.Sin(a);
    }
}
