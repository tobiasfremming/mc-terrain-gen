// The Ghost of Tsushima blade (grass-ghost Task 3): a cubic Bezier whose control points the wind moves, plus the
// rounded normal and the glancing-angle widen. Included by Grass.shader; mirrored in Scripts/Grass/GrassBladeCpu.cs
// for the tests (keep the two in sync -- same constants, same order of operations).
//
//   p0 root
//   p3 root + up h cos(tilt) + tiltDir h sin(tilt)                    (tilt in radians; tiltDir = the record's azimuth)
//   p1 lerp(p0, p3, 0.33) + up bend h 0.25 + side sideCurve h 0.12
//   p2 lerp(p0, p3, 0.66) + up bend h 0.25 + side sideCurve h 0.18
//   wind: p3 += (wind + facing bob) h, p2 += (wind + facing bob) h 0.5 (the middle lags the tip)
//   then every point is scaled about p0 so the arc length estimate (2 chord + control polygon) / 3 is h again
#ifndef MC_GRASS_BLADE_INCLUDED
#define MC_GRASS_BLADE_INCLUDED

#include "GrassCommon.hlsl"

#define GRASS_BEND_ARCH 0.25        // bend lifts p1/p2 by this x bend x h
#define GRASS_SIDE_CURVE_P1 0.12    // side curve moves p1/p2 sideways by this x sideCurve x h
#define GRASS_SIDE_CURVE_P2 0.18
#define GRASS_WIND_MID 0.5          // share of the tip's wind push that p2 gets
#define GRASS_BOB_AMPLITUDE 0.08    // blade heights, x (0.3 + |wind|)
#define GRASS_BOB_LAG 1.2           // radians of phase from root to tip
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

// Per-vertex bob along facingDir, in blade heights. t is the vertex's 0..1 along the blade: the - t x lag makes the
// tip trail the root. windMag = |wind| (the same units as the wind vector).
float GrassBob(float time, float hash01, float t, float windMag)
{
    return sin(time * (1.8 + 1.4 * hash01) + hash01 * GRASS_TWO_PI - t * GRASS_BOB_LAG)
         * GRASS_BOB_AMPLITUDE * (0.3 + windMag);
}

// windVec: tip push in blade heights (world space, perpendicular to up); bob: GrassBob.
void GrassControlPoints(GrassBladeParams b, float3 windVec, float bob,
                        out float3 p0, out float3 p1, out float3 p2, out float3 p3)
{
    float h = b.height;
    p0 = b.root;
    p3 = p0 + b.up * (h * cos(b.tilt)) + b.tiltDir * (h * sin(b.tilt));
    float3 arch = b.up * (b.bend * h * GRASS_BEND_ARCH);
    p1 = lerp(p0, p3, 0.33) + arch + b.sideDir * (b.sideCurve * h * GRASS_SIDE_CURVE_P1);
    p2 = lerp(p0, p3, 0.66) + arch + b.sideDir * (b.sideCurve * h * GRASS_SIDE_CURVE_P2);

    float3 push = (windVec + b.facingDir * bob) * h;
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
