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
    // ------------------------------------------------------------------ straws (straws/thatch/ground pass Task 4)
    // = GrassBlade.hlsl's straw half (GrassStrawShape and friends).
    public const float StrawP1 = 0.3333f, StrawP2 = 0.6667f;       // = GRASS_STRAW_P1 / P2
    public const float StrawNodP2 = 0.12f, StrawNodP3 = 0.35f;     // = GRASS_STRAW_NOD_P2 / P3
    public const int StrawHeadSegs = 4;                            // = GRASS_STRAW_HEAD_SEGS
    public const int StrawLowHeadSegs = 2;                         // = GRASS_STRAW_LOW_HEAD_SEGS (4-7 segment strips)
    public const float StrawNodeSoft = 0.01f, StrawNodeBand = 0.012f;

    public struct StrawShape
    {
        public float top, headWidth, headShape, tipTaper, nodeWiden;
        public float nodeA, nodeB, angA, angB;
        public Vector3 axisA, axisB;
    }

    // = GrassStrawControlPoints
    public static void StrawControlPoints(in Params b, Vector3 windVec, Vector3 sway, float midShare,
                                          out Vector3 p0, out Vector3 p1, out Vector3 p2, out Vector3 p3)
    {
        float h = b.height;
        Vector3 dir = b.up * Mathf.Cos(b.tilt) + b.tiltDir * Mathf.Sin(b.tilt);
        Vector3 nod = b.tiltDir * (b.bend * h);
        p0 = b.root;
        p1 = p0 + dir * (h * StrawP1);
        p2 = p0 + dir * (h * StrawP2) + nod * StrawNodP2;
        p3 = p0 + dir * h + nod * StrawNodP3;
        Vector3 push = (windVec + sway) * h;
        p3 += push;
        p2 += push * midShare;
        float L0 = (p3 - p0).magnitude;
        float L1 = (p1 - p0).magnitude + (p2 - p1).magnitude + (p3 - p2).magnitude;
        float s = h / Mathf.Max((2f * L0 + L1) * (1f / 3f), 1e-5f);
        p1 = p0 + (p1 - p0) * s;
        p2 = p0 + (p2 - p0) * s;
        p3 = p0 + (p3 - p0) * s;
    }

    // = GrassStrawHeadSegsOf
    public static int StrawHeadSegsOf(int segs, float top) => top < 1f ? (segs >= 8 ? StrawHeadSegs : (segs >= 4 ? StrawLowHeadSegs : 1)) : 0;

    // = Grass.shader GrassStrawHeadNodeP (meadow LOD, Task 6 fix round 1): the head profile an H-row head draws at s, piecewise
    // linear through its rows; a 2-row head's middle row is raised so its profile area is the 4-row head's.
    public static float StrawHeadNodeP(float s, int H, float shape)
    {
        float p0 = StrawHeadProfile(0f, shape), p1 = StrawHeadProfile(1f, shape);
        if (H >= 4)
        {
            float x = Mathf.Clamp01(s) * 4f;
            int i = Mathf.Min((int)x, 3);
            return Mathf.Lerp(StrawHeadProfile(i * 0.25f, shape), StrawHeadProfile((i + 1) * 0.25f, shape), x - i);
        }
        if (H == 2)
        {
            float a4 = 0.25f * (0.5f * p0 + StrawHeadProfile(0.25f, shape) + StrawHeadProfile(0.5f, shape) + StrawHeadProfile(0.75f, shape) + 0.5f * p1);
            float mid = 2f * a4 - 0.5f * (p0 + p1);
            return s < 0.5f ? Mathf.Lerp(p0, mid, s * 2f) : Mathf.Lerp(mid, p1, s * 2f - 1f);
        }
        return Mathf.Lerp(p0, p1, Mathf.Clamp01(s));
    }

    // = GrassStrawRowT (HLSL round = half away from zero; the arguments here are positive)
    public static float StrawRowT(int row, int segs, in StrawShape sh)
    {
        int H = StrawHeadSegsOf(segs, sh.top);
        int S = segs - Mathf.Min(H, segs - 1);
        if (row >= S) return H == 0 ? 1f : Mathf.Lerp(sh.top, 1f, (row - S) / (float)(segs - S));
        float fr = row, fs = S;
        if (S >= 4)
        {
            float rA = Mathf.Clamp(Mathf.Floor(fs * sh.nodeA / sh.top + 0.5f), 1f, fs - 2f);
            float rB = Mathf.Clamp(Mathf.Floor(fs * sh.nodeB / sh.top + 0.5f), rA + 1f, fs - 1f);
            if (fr <= rA) return sh.nodeA * (fr / rA);
            if (fr <= rB) return Mathf.Lerp(sh.nodeA, sh.nodeB, (fr - rA) / (rB - rA));
            return Mathf.Lerp(sh.nodeB, sh.top, (fr - rB) / (fs - rB));
        }
        if (S >= 2) return fr <= 1f ? sh.nodeA * fr : Mathf.Lerp(sh.nodeA, sh.top, (fr - 1f) / (fs - 1f));
        return sh.top * fr / fs;
    }

    // = GrassRotateAbout (Rodrigues)
    public static Vector3 RotateAbout(Vector3 v, Vector3 axis, float ang)
    {
        float c = Mathf.Cos(ang), s = Mathf.Sin(ang);
        return v * c + Vector3.Cross(axis, v) * s + axis * (Vector3.Dot(axis, v) * (1f - c));
    }

    // = GrassStrawNode
    public static void StrawNode(Vector3 pivot, Vector3 axis, float ang, float tNode, float t, ref Vector3 pos, ref Vector3 tangent)
    {
        float a = ang * SmoothStep(tNode - StrawNodeSoft, tNode + StrawNodeSoft, t);
        pos = pivot + RotateAbout(pos - pivot, axis, a);
        tangent = RotateAbout(tangent, axis, a);
    }

    // = GrassStrawNodeBump
    public static float StrawNodeBump(float t, in StrawShape sh) =>
        Mathf.Clamp01(1f - Mathf.Abs(t - sh.nodeA) / StrawNodeBand) + Mathf.Clamp01(1f - Mathf.Abs(t - sh.nodeB) / StrawNodeBand);

    // = GrassStrawHeadProfile
    public static float StrawHeadProfile(float s, float shape)
    {
        float ear = SmoothStep(0f, 0.3f, s) * (1f - 0.35f * SmoothStep(0.5f, 1f, s));
        float cyl = SmoothStep(0f, 0.12f, s) * (1f - 0.25f * SmoothStep(0.7f, 1f, s));
        return Mathf.Lerp(ear, cyl, shape);
    }

    // = GrassStrawWidth
    public static float StrawWidth(float t, in StrawShape sh)
    {
        float neck = 1f - sh.tipTaper;
        float w = 1f - sh.tipTaper * SmoothStep(0.7f, 1f, Mathf.Clamp01(t / sh.top));
        w *= 1f + sh.nodeWiden * StrawNodeBump(t, sh);
        if (t > sh.top)
            w = Mathf.Lerp(neck, sh.headWidth, StrawHeadProfile(Mathf.Clamp01((t - sh.top) / Mathf.Max(1f - sh.top, 1e-4f)), sh.headShape));
        return w;
    }

    // The straw's centre line at t (= GrassStrawPoint before the strip is widened): the stiff curve, then its nodes,
    // the upper one first.
    public static Vector3 StrawCenter(in Params b, in StrawShape sh, Vector3 windVec, Vector3 sway, float midShare, float t)
    {
        StrawControlPoints(b, windVec, sway, midShare, out var p0, out var p1, out var p2, out var p3);
        Bezier(p0, p1, p2, p3, t, out var pos, out var tangent);
        if (sh.angB != 0f)
        {
            Bezier(p0, p1, p2, p3, sh.nodeB, out var pv, out _);
            StrawNode(pv, sh.axisB, sh.angB, sh.nodeB, t, ref pos, ref tangent);
        }
        if (sh.angA != 0f)
        {
            Bezier(p0, p1, p2, p3, sh.nodeA, out var pv, out _);
            StrawNode(pv, sh.axisA, sh.angA, sh.nodeA, t, ref pos, ref tangent);
        }
        return pos;
    }

    // ------------------------------------------------------------------ straw pendants (meadow pass Task 2)
    // = Grass.shader's GrassStrawPiecePoint, the piece's centre line (no strip widening, no camera): row k (0..4) of piece
    // idx. kp / kp2 / kp3 = _GrassKindPendant / 2 / 3 of the kind (GrassSystem.StrawUniforms); h the record's hash;
    // windSway = the stem's wind push + sway at the attachment (blade heights; zero at rest); fl the flutter (0 at rest);
    // G gravity up. Returns the point; attach = the attachment on the stem (= StrawCenter at the piece's t).
    public const float StrawPieceTop = 0.985f;   // = GRASS_STRAW_PIECE_TOP
    static readonly float[] kPieceS = { 0f, 0f, 0.35f, 0.72f, 1f };   // = kGrassStrawPieceS

    // room: the pieces the strip has room for (GrassSystem.StrawPiecesOf)
    public static float StrawPieceT(uint h, int idx, Vector4 kp, int room = 10)
    {
        uint ph = GrassClumpCpu.Hash(h ^ ((uint)idx * 0x9E3779B9u + 0x5851F42Du));
        float j0 = GrassClumpCpu.Hash01(ph);
        float n = Mathf.Max(Mathf.Min(kp.x, room), 1f);
        return Mathf.Lerp(Mathf.Clamp01(kp.y), StrawPieceTop, Mathf.Clamp01((idx + 0.5f + (j0 - 0.5f) * 0.6f) / n));
    }

    // = StrawCenter, with the tangent
    public static Vector3 StrawCenterTangent(in Params b, in StrawShape sh, Vector3 windVec, Vector3 sway, float midShare, float t, out Vector3 tangent)
    {
        StrawControlPoints(b, windVec, sway, midShare, out var p0, out var p1, out var p2, out var p3);
        Bezier(p0, p1, p2, p3, t, out var pos, out tangent);
        if (sh.angB != 0f)
        {
            Bezier(p0, p1, p2, p3, sh.nodeB, out var pv, out _);
            StrawNode(pv, sh.axisB, sh.angB, sh.nodeB, t, ref pos, ref tangent);
        }
        if (sh.angA != 0f)
        {
            Bezier(p0, p1, p2, p3, sh.nodeA, out var pv, out _);
            StrawNode(pv, sh.axisA, sh.angA, sh.nodeA, t, ref pos, ref tangent);
        }
        return pos;
    }

    public static Vector3 StrawPiecePoint(in Params b, in StrawShape sh, Vector4 kp, Vector4 kp2, Vector4 kp3, uint h, int idx, int k,
                                          float midShare, Vector3 windSway, float fl, Vector3 G, float lenScale, out Vector3 attach, int room = 10)
    {
        uint ph = GrassClumpCpu.Hash(h ^ ((uint)idx * 0x9E3779B9u + 0x5851F42Du));
        float j1 = GrassClumpCpu.Hash01(ph ^ 0x68E31DA4u), j2 = GrassClumpCpu.Hash01(ph ^ 0xB5297A4Du), j3 = GrassClumpCpu.Hash01(ph ^ 0x1B56C4E9u);
        float ta = StrawPieceT(h, idx, kp, room);
        attach = StrawCenterTangent(b, sh, windSway, Vector3.zero, midShare, ta, out var tangent);
        Vector3 A = attach;
        Vector3 T = (tangent + b.up * 1e-6f).normalized;
        Vector3 D = b.tiltDir - T * Vector3.Dot(b.tiltDir, T);
        D = D.magnitude > 1e-4f ? D.normalized : Vector3.Cross(T, Mathf.Abs(T.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        Vector3 E2 = Vector3.Cross(T, D);
        float phi = (Frac(idx * 0.618034f + j1 * 0.2f + GrassClumpCpu.Hash01(h ^ 0x3E5F7A91u)) - 0.5f) * TwoPi * Mathf.Clamp01(kp2.w);
        Vector3 outDir = D * Mathf.Cos(phi) + E2 * Mathf.Sin(phi);
        float alpha = kp.z * Mathf.Lerp(0.8f, 1.2f, j2);
        Vector3 d0 = T * Mathf.Cos(alpha) + outDir * Mathf.Sin(alpha);
        float js = Mathf.Lerp(0.85f, 1.15f, j3);
        float Lp = kp2.x * lenScale * js, Ls = kp2.y * lenScale * js;
        Vector3 hang = (Vector3.LerpUnclamped(d0, -G, Mathf.Clamp01(kp.w)) + outDir * 1e-3f).normalized;
        Vector3 fDir = Vector3.Cross(G, hang);
        fDir = fDir.magnitude > 1e-4f ? fDir.normalized : E2;
        Vector3 swing = windSway * kp3.x + fDir * fl;
        Vector3 dP = (d0 - G * (Mathf.Clamp01(kp.w) * (Mathf.Max(Vector3.Dot(d0, G), 0f) + 0.6f)) + swing * 0.35f + G * 1e-5f).normalized;
        Vector3 hdir = (hang + swing + G * 1e-5f).normalized;
        Vector3 E = A + dP * Lp;
        float sk = kPieceS[k];
        return k == 0 ? A : E + (hdir * sk + (dP - hdir) * (sk * (1f - sk) * kp3.z)) * Ls;
    }
}
