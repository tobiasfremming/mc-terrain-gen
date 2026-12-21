// The Ghost of Tsushima blade (grass-ghost Task 3): a cubic Bezier whose control points the wind moves, plus the
// rounded normal and the glancing-angle widen. Included by Grass.shader; mirrored in Scripts/Grass/GrassBladeCpu.cs
// for the tests (keep the two in sync -- same constants, same order of operations).
//
//   p0 root
//   p3 root + up h cos(tilt) + tiltDir h sin(tilt)                    (tilt in radians; tiltDir = the record's azimuth)
//   p1 lerp(p0, p3, 0.33) + up bend h 0.25 + side sideCurve h 0.12
//   p2 lerp(p0, p3, 0.66) + up bend h 0.25 + side sideCurve h 0.18
//   wind: p3 += (wind + sway) h, p2 += (wind + sway) h 0.5 (the middle lags the tip); sway = facing bob + side flutter.
//         On the curve that push weighs 1.5 t^2 - 0.5 t^3 (Bernstein), so it is already tip-weighted by about t^2.
//   then every point is scaled about p0 so the arc length estimate (2 chord + control polygon) / 3 is h again
#ifndef MC_GRASS_BLADE_INCLUDED
#define MC_GRASS_BLADE_INCLUDED

#include "GrassCommon.hlsl"

#define GRASS_BEND_ARCH 0.25        // bend lifts p1/p2 by this x bend x h
#define GRASS_SIDE_CURVE_P1 0.12    // side curve moves p1/p2 sideways by this x sideCurve x h
#define GRASS_SIDE_CURVE_P2 0.18
#define GRASS_WIND_MID 0.5          // share of the tip's wind push that p2 gets
#define GRASS_BOB_LAG 0.25          // radians of phase from root to tip: a whip, not a travelling wave (was 1.2: kelp)
#define GRASS_BOB_HZ_VAR 0.2        // per-blade bob frequency spread, +- (hash)
#define GRASS_FLUTTER_HZ_VAR 0.3    // per-blade flutter frequency spread, +-
#define GRASS_SWAY_PERIOD 256.0     // s: the sway clock (_WindSwayTime) wraps by this; every sway frequency is snapped to a
                                    // whole number of cycles per period (GrassSwayHz), so the wrap is seamless
#define GRASS_ROUND_NORMAL 0.4      // radians the normal turns at the blade's edges
#define GRASS_GLANCE_WIDEN 0.8      // extra width (x the blade's) when seen exactly edge-on

struct GrassBladeParams
{
    float3 root;
    float3 up;         // unit, the blade's up
    float3 facingDir;  // unit, perpendicular to up: the face normal at rest (the bob pushes along it)
    float3 tiltDir;    // unit, perpendicular to up: the way the static tilt leans (record azimuth, separate from facing)
    float3 sideDir;    // unit, perpendicular to up and facingDir: across the blade
    float height;      // metres
    float tilt;        // radians from up toward tiltDir
    float bend;        // 0..1, how much the blade arches
    float sideCurve;   // -1..1, sideways curl
};

// A sway frequency snapped to k / GRASS_SWAY_PERIOD (k whole; steps of 0.004 Hz, invisible): sin(2 pi hz t) then has
// period GRASS_SWAY_PERIOD in t, so the wrapped clock (WindField: time mod 256 s, now and last frame) gives the same
// phase as the unwrapped one, and hz x time stays small (float-exact) in sessions of any length.
float GrassSwayHz(float hz)
{
    return round(hz * GRASS_SWAY_PERIOD) * (1.0 / GRASS_SWAY_PERIOD);
}

// Per-vertex bob along facingDir, in blade heights (look pass 1, research 4 + 8): bobHz (2.2) +-20 % per blade, the
// tip trailing the root by GRASS_BOB_LAG x t (t: the vertex's mapped 0..1 along the blade); amplitude bobAmp (0.02) +
// bobWindAmp (0.06) x wind01, wind01 = saturate(U / U0) of the local wind speed. k = (bobHz, bobAmp, bobWindAmp, -).
float GrassBob(float time, float hash01, float t, float wind01, float4 k)
{
    float hz = GrassSwayHz(k.x * (1.0 + GRASS_BOB_HZ_VAR * (2.0 * hash01 - 1.0)));
    return sin(GRASS_TWO_PI * frac(hz * time) + hash01 * GRASS_TWO_PI - t * GRASS_BOB_LAG) * (k.y + k.z * wind01);
}

// Flutter along sideDir, blade heights: flutterHz (4.5) +-30 % per blade (its own hash), amplitude flutterAmp (0.015)
// + flutterGustAmp (0.05) x gust (the wind texture's b channel). Whole-blade (no phase along t): the curve weighs it
// toward the tip (see the header), and the twist that goes with it is weighted by t^2 (GrassFlutterTwist).
float GrassFlutter(float time, float hash01, float gust, float flutterHz, float flutterAmp, float flutterGustAmp)
{
    float hz = GrassSwayHz(flutterHz * (1.0 + GRASS_FLUTTER_HZ_VAR * (2.0 * hash01 - 1.0)));
    return sin(GRASS_TWO_PI * frac(hz * time) + hash01 * GRASS_TWO_PI) * (flutterAmp + flutterGustAmp * saturate(gust));
}

// The flutter's twist of the facing at t: sideDir turned toward facingDir by flutter x twistPerHeight x t^2 radians
// (both unit and perpendicular to up, so the result stays unit). Only the frame (width and normals) uses it.
float3 GrassFlutterTwist(float3 sideDir, float3 facingDir, float flutter, float twistPerHeight, float t)
{
    float a = flutter * twistPerHeight * (t * t);
    return sideDir * cos(a) + facingDir * sin(a);
}

// windVec: tip push in blade heights (world space, perpendicular to up); sway: the per-vertex bob + flutter vector
// (facingDir x GrassBob + sideDir x GrassFlutter), blade heights.
void GrassControlPoints(GrassBladeParams b, float3 windVec, float3 sway,
                        out float3 p0, out float3 p1, out float3 p2, out float3 p3)
{
    float h = b.height;
    p0 = b.root;
    p3 = p0 + b.up * (h * cos(b.tilt)) + b.tiltDir * (h * sin(b.tilt));
    float3 arch = b.up * (b.bend * h * GRASS_BEND_ARCH);
    p1 = lerp(p0, p3, 0.33) + arch + b.sideDir * (b.sideCurve * h * GRASS_SIDE_CURVE_P1);
    p2 = lerp(p0, p3, 0.66) + arch + b.sideDir * (b.sideCurve * h * GRASS_SIDE_CURVE_P2);

    float3 push = (windVec + sway) * h;
    p3 += push;
    p2 += push * GRASS_WIND_MID;

    // Keep the length: AMD's estimate of a cubic's arc length, L = (2 chord + control polygon) / 3.
    float L0 = length(p3 - p0);
    float L1 = length(p1 - p0) + length(p2 - p1) + length(p3 - p2);
    float s = h / max((2.0 * L0 + L1) * (1.0 / 3.0), 1e-5);
    p1 = p0 + (p1 - p0) * s;
    p2 = p0 + (p2 - p0) * s;
    p3 = p0 + (p3 - p0) * s;
}

// The blade's frame at a point on the curve: T unit tangent, B unit binormal (sideDir made perpendicular to T),
// N = cross(T, B) the flat face normal.
void GrassBladeFrame(float3 tangent, float3 sideDir, float3 up, out float3 T, out float3 B, out float3 N)
{
    T = normalize(tangent + up * 1e-6);
    B = sideDir - T * dot(sideDir, T);
    float bl = length(B);
    B = bl > 1e-5 ? B / bl : normalize(cross(T, abs(T.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
    N = cross(T, B);
}

// Rounded normal: the flat normal turned about the tangent by side x 0.4 rad (side -1 .. 1 across the blade), so
// the light rolls across the width as if the blade were a shallow half-cylinder bulging toward N.
// Split into its face part (N cos a) and its across part (B sin a) so a two-sided draw can mirror it: the back face's
// normal is -face + across, the same bulge seen from behind (convex on both sides), not -(face + across) (concave).
void GrassRoundedNormalParts(float3 N, float3 B, float side, out float3 faceNPart, out float3 acrossPart)
{
    float a = side * GRASS_ROUND_NORMAL;
    faceNPart = N * cos(a);
    acrossPart = B * sin(a);
}

float3 GrassRoundedNormal(float3 N, float3 B, float side)
{
    float3 f, c;
    GrassRoundedNormalParts(N, B, side, f, c);
    return f + c;
}

// Glancing-angle widen (replaces _ViewThicken): 1 face-on .. 1.8 edge-on, with a cubic falloff.
float GrassGlancingWiden(float3 V, float3 N)
{
    float g = 1.0 - abs(dot(V, N));
    return 1.0 + GRASS_GLANCE_WIDEN * g * g * g;
}

#define GRASS_GLANCE_SIGN_BAND 0.1   // |dot(V, N)| over which the glancing widen's side fades through zero

// The direction the glancing widen pushes along: across the blade as the camera sees it (perpendicular to the view
// ray and the tangent), on the same side as B. Falls back to B when the camera looks along the blade.
// dot(cross(V, T), B) = dot(V, N), so "the same side as B" flips where the blade turns exactly edge-on; on a curved
// blade that happens part-way up, and a hard flip there crossed the strip over itself (a bow-tie pinch). The sign
// is blended through zero over |dot(V, N)| < 0.1 instead, so the extra width fades out and back in continuously.
float3 GrassGlancingDir(float3 V, float3 T, float3 B, float3 N)
{
    float3 g = cross(V, T);
    float gl = length(g);
    float s = smoothstep(-GRASS_GLANCE_SIGN_BAND, GRASS_GLANCE_SIGN_BAND, dot(V, N)) * 2.0 - 1.0;
    return gl > 1e-4 ? g * (s / gl) : B;
}

#endif
