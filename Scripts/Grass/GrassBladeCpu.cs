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
    public const float BobLag = 0.25f;        // = GRASS_BOB_LAG
    public const float BobHzVar = 0.2f;       // = GRASS_BOB_HZ_VAR
    public const float FlutterHzVar = 0.3f;   // = GRASS_FLUTTER_HZ_VAR
    public const float SwayPeriod = 256f;     // = GRASS_SWAY_PERIOD = WindField.SwayPeriod
    public const float RoundNormal = 0.4f;
    public const float GlanceWiden = 0.8f;
    const float TwoPi = 6.2831853f;

    // = GrassBladeParams
    public struct Params
    {
        public Vector3 root;
        public Vector3 up;         // unit
        public Vector3 facingDir;  // unit, perpendicular to up: the face normal at rest (the bob pushes along it)
        public Vector3 tiltDir;    // unit, perpendicular to up: the static tilt's direction (record azimuth)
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

    // = Grass.shader's GrassSway plus the knobs it reads from the wind globals (_WindGrassBob, _WindGrassFlutter);
    // the knob defaults are Config/WindSettings.asset's.
    public struct Sway
    {
        public float time, hashBob, hashFlut;
        public float wind01;   // saturate(U / leanU0)
        public float gust;     // wind texture b, 0..1
        public float bobHz, bobAmp, bobWindAmp, flutterHz, flutterAmp, flutterGustAmp, flutterTwist;

        public static Sway Default(float time, float hashBob, float hashFlut, float wind01, float gust) => new Sway
        {
            time = time, hashBob = hashBob, hashFlut = hashFlut, wind01 = wind01, gust = gust,
            bobHz = 2.2f, bobAmp = 0.02f, bobWindAmp = 0.06f,
            flutterHz = 4.5f, flutterAmp = 0.015f, flutterGustAmp = 0.05f, flutterTwist = 4f,
        };
    }

    // = GrassSwayHz: snapped to whole cycles per SwayPeriod (HLSL round = half away from zero; hz is positive)
    public static float SwayHz(float hz) => Mathf.Floor(hz * SwayPeriod + 0.5f) * (1f / SwayPeriod);

    // = HLSL frac (x - floor(x)): keeps the sin argument small
    static float Frac(float x) => x - Mathf.Floor(x);

    // = GrassBob (k = bobHz, bobAmp, bobWindAmp)
    public static float Bob(float time, float hash01, float t, float wind01, float bobHz, float bobAmp, float bobWindAmp)
    {
        float hz = SwayHz(bobHz * (1f + BobHzVar * (2f * hash01 - 1f)));
        return Mathf.Sin(TwoPi * Frac(hz * time) + hash01 * TwoPi - t * BobLag) * (bobAmp + bobWindAmp * wind01);
    }

    // = GrassFlutter
    public static float Flutter(float time, float hash01, float gust, float flutterHz, float flutterAmp, float flutterGustAmp)
    {
        float hz = SwayHz(flutterHz * (1f + FlutterHzVar * (2f * hash01 - 1f)));
        return Mathf.Sin(TwoPi * Frac(hz * time) + hash01 * TwoPi) * (flutterAmp + flutterGustAmp * Mathf.Clamp01(gust));
    }

    // = GrassFlutterTwist
    public static Vector3 FlutterTwist(Vector3 sideDir, Vector3 facingDir, float flutter, float twistPerHeight, float t)
    {
        float a = flutter * twistPerHeight * (t * t);
        return sideDir * Mathf.Cos(a) + facingDir * Mathf.Sin(a);
    }

    // = GrassControlPoints with a facing-only sway (bob blade heights along facingDir).
    public static void ControlPoints(in Params b, Vector3 windVec, float bob,
                                     out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3) =>
        ControlPoints(b, windVec, b.facingDir * bob, out p0, out p1, out p2, out p3);

    // = GrassControlPoints (sway: facingDir x bob + sideDir x flutter, blade heights)
    public static void ControlPoints(in Params b, Vector3 windVec, Vector3 sway,
                                     out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3)
    {
        float h = b.height;
        p0 = b.root;
        p3 = p0 + b.up * (h * Mathf.Cos(b.tilt)) + b.tiltDir * (h * Mathf.Sin(b.tilt));
        Vector3 arch = b.up * (b.bend * h * BendArch);
        p1 = Vector3.LerpUnclamped(p0, p3, 0.33f) + arch + b.sideDir * (b.sideCurve * h * SideCurveP1);
        p2 = Vector3.LerpUnclamped(p0, p3, 0.66f) + arch + b.sideDir * (b.sideCurve * h * SideCurveP2);

        Vector3 push = (windVec + sway) * h;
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

    // = GrassTipT: row fraction u -> true arc parameter, more rows toward the tip (bias <= 1 = even spacing).
    public const float DefaultTipBias = 1.6f;
    public static float TipT(float u, float bias) => 1f - Mathf.Pow(Mathf.Clamp01(1f - u), Mathf.Max(bias, 1f));
    public static float TipU(float t, float bias) => 1f - Mathf.Pow(Mathf.Clamp01(1f - t), 1f / Mathf.Max(bias, 1f));
    public static float RowT(int row, int segments, float bias) => TipT(row / (float)segments, bias);

    // = GrassLodMorph
    public static float LodMorph(float d, float highLodDistance, float morphRange) =>
        Mathf.Clamp01((d - (highLodDistance - morphRange)) / Mathf.Max(morphRange, 1e-4f));

    // = GrassSecondBlade on the two words it changes: own facing (bits 0..8 of hash'), the tilt azimuth turned by
    // -16..+15 steps (bits 9..13), own 16-bit hash (high 16); tilt and bend kept.
    public static void SecondBlade(uint facingTilt, uint seed, out uint facingTilt2, out uint seed2)
    {
        uint h = GrassClumpCpu.Hash(seed);
        uint az = ((facingTilt >> AzimuthShift) + ((h >> 9) & 0x1Fu) + 112u) & AzimuthMask;
        facingTilt2 = (facingTilt & 0xFFFF0000u) | (az << AzimuthShift) | (h & FacingMask);
        seed2 = (seed & 0xFFFF0000u) | (h >> 16);
    }

    // ------------------------------------------------------------------ record facingTilt (= GrassCommon.hlsl)
    public const uint FacingMask = 0x1FFu, AzimuthMask = 0x7Fu;
    public const int AzimuthShift = 9;

    static uint QuantAngle(float rad, float steps)
    {
        float f = rad * (1f / TwoPi);
        f -= Mathf.Floor(f);   // = HLSL frac
        return (uint)(f * steps + 0.5f) & ((uint)steps - 1u);
    }

    // = GrassPackFacingTilt (tiltSin: sin of the static tilt)
    public static uint PackFacingTilt(float facingRad, float azimuthRad, float tiltSin, float bend01)
    {
        uint qf = QuantAngle(facingRad, 512f), qa = QuantAngle(azimuthRad, 128f);
        uint qt = (uint)(Mathf.Clamp01(tiltSin) * 255f + 0.5f), qb = (uint)(Mathf.Clamp01(bend01) * 255f + 0.5f);
        return qf | (qa << AzimuthShift) | (qt << 16) | (qb << 24);
    }

    public static float Facing(uint facingTilt) => (facingTilt & FacingMask) * (TwoPi / 512f);
    public static float TiltAzimuth(uint facingTilt) => ((facingTilt >> AzimuthShift) & AzimuthMask) * (TwoPi / 128f);
    public static float TiltSin(uint facingTilt) => ((facingTilt >> 16) & 0xFFu) * (1f / 255f);

    // = GrassTangentFrame / GrassTangentDir
    public static void TangentFrame(Vector3 up, out Vector3 ta, out Vector3 tb)
    {
        var refAxis = Mathf.Abs(up.z) < 0.9f ? new Vector3(0f, 0f, 1f) : new Vector3(1f, 0f, 0f);
        ta = Vector3.Cross(up, refAxis).normalized;
        tb = Vector3.Cross(up, ta);
    }

    public static Vector3 TangentDir(Vector3 up, float ang)
    {
        TangentFrame(up, out var ta, out var tb);
        return Mathf.Cos(ang) * ta + Mathf.Sin(ang) * tb;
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
    // point, so it changes nothing about which points the morph lands on): curve at t with the per-vertex bob and
    // flutter, widened by side x halfWidth x taper along the (flutter-twisted) binormal.
    public static Vector3 Point(in Params b, Vector3 windVec, in Sway sw, float halfWidth, float t, float side)
    {
        float bob = Bob(sw.time, sw.hashBob, t, sw.wind01, sw.bobHz, sw.bobAmp, sw.bobWindAmp);
        float flutter = Flutter(sw.time, sw.hashFlut, sw.gust, sw.flutterHz, sw.flutterAmp, sw.flutterGustAmp);
        ControlPoints(b, windVec, b.facingDir * bob + b.sideDir * flutter, out var p0, out var p1, out var p2, out var p3);
        Bezier(p0, p1, p2, p3, t, out var pos, out var tangent);
        Frame(tangent, FlutterTwist(b.sideDir, b.facingDir, flutter, sw.flutterTwist, t), b.up, out _, out var B, out _);
        float taper = 1f - t * (0.4f + 0.6f * t);
        return pos + B * (side * (halfWidth * taper));
    }

    // The low (3-segment) blade's straight edge at t: what the rasteriser draws between its rows. side is the edge;
    // the low tip row has one vertex (side 0).
    public static Vector3 LowPolyline(in Params b, Vector3 windVec, in Sway sw, float halfWidth, float t, float side, float tipBias = DefaultTipBias)
    {
        float lt = TipU(t, tipBias) * LowSegments;
        float k = Mathf.Min(Mathf.Floor(lt), LowSegments - 1f);
        float k1 = k + 1f;
        float tA = TipT(k / LowSegments, tipBias), tB = TipT(k1 / LowSegments, tipBias);
        float f = (t - tA) / Mathf.Max(tB - tA, 1e-5f);
        float side1 = k1 >= LowSegments ? 0f : side;
        var a = Point(b, windVec, sw, halfWidth, tA, side);
        var c = Point(b, windVec, sw, halfWidth, tB, side1);
        return Vector3.LerpUnclamped(a, c, f);
    }

    // = the high draw's vertex: row 0..HighSegments (HighSegments = the tip, side 0), morphed by 'morph' (LodMorph).
    public static Vector3 HighVertex(in Params b, Vector3 windVec, in Sway sw, float halfWidth, int row, float side, float morph, float tipBias = DefaultTipBias)
    {
        float t = RowT(row, HighSegments, tipBias);
        var own = Point(b, windVec, sw, halfWidth, t, side);
        if (morph <= 0f) return own;
        return Vector3.LerpUnclamped(own, LowPolyline(b, windVec, sw, halfWidth, t, side, tipBias), morph);
    }

    // = GrassRoundedNormal
    public static Vector3 RoundedNormal(Vector3 N, Vector3 B, float side)
    {
        float a = side * RoundNormal;
        return N * Mathf.Cos(a) + B * Mathf.Sin(a);
    }
}
