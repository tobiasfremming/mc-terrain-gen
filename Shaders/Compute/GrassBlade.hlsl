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

// ------------------------------------------------------------------ straws (straws/thatch/ground pass Task 4)
// A straw is the same record drawn as a round, stiff stem (Grass.shader's _GRASS_STRAW variant; GrassSettings straw
// knobs, the kind's GrassType straw fields): near-constant width (a slight taper over the stem's top 30 %), a
// camera-facing strip whose normals roll +-_GrassStraw.x across it (a tube), straight below and bending in its top third
// (the wind pushes p3 fully and p2 only by the layer's share), 1-2 nodes where the stem kinks (a vertex row sits on each
// node, GrassStrawRowT), an optional seed head over the top headLength (an ear or a cylinder, headWidth x the stem) and,
// for broken straws, one node that folds the stem over outward. Mirrored in GrassBladeCpu (Straw*).
#define GRASS_STRAW_P1 0.3333       // p1 / p2 sit on the straight stem axis at these fractions of h
#define GRASS_STRAW_P2 0.6667
#define GRASS_STRAW_NOD_P2 0.12     // the nod (record bend): p2 / p3 move along the tilt direction by this x bend x h
#define GRASS_STRAW_NOD_P3 0.35
#define GRASS_STRAW_HEAD_SEGS 4u    // a headed stem's head segments (strips of 8+ segments; 1 below that)
#define GRASS_STRAW_LOW_HEAD_SEGS 2u // ... of 4-7 segment strips (meadow pass Task 6: a meadowLod layer's low / far stem)
#define GRASS_STRAW_NODE_SOFT 0.01  // t either side of a node over which its turn eases in
#define GRASS_STRAW_NODE_BAND 0.012 // t half-width of a node's widen / darken bump (only the node's own row reaches 1)
#define GRASS_STRAW_SIDE_BIAS 0.1   // the strip's across direction leans this much toward the record's sideDir (stable
                                    // when the camera looks along the stem)

struct GrassStrawShape
{
    float top;        // t where the stem ends and the head begins (1 = no head)
    float headWidth;  // the head's widest x the stem's width
    float headShape;  // 0 ear (spindle: widens fast, narrows to the top) .. 1 cylinder (foxtail)
    float tipTaper;   // the stem narrows by this over its top 30 % (the neck under a head)
    float nodeWiden;  // a node is this much wider than the stem
    float nodeA;      // t of the lower node (the break node of a broken straw)
    float nodeB;      // t of the upper node
    float angA;       // radians the stem turns at node A (0 = straight)
    float angB;
    float3 axisA;     // unit rotation axes (perpendicular to up): each turns the stem above its node
    float3 axisB;
};

// = GrassControlPoints for a stiff stem: p1, p2 on the straight axis (up tilted by the record's tilt), the nod (bend)
// toward tiltDir at the top, the wind fully on p3 and by midShare on p2, then the same length normalisation.
void GrassStrawControlPoints(GrassBladeParams b, float3 windVec, float3 sway, float midShare,
                             out float3 p0, out float3 p1, out float3 p2, out float3 p3)
{
    float h = b.height;
    float3 dir = b.up * cos(b.tilt) + b.tiltDir * sin(b.tilt);
    float3 nod = b.tiltDir * (b.bend * h);
    p0 = b.root;
    p1 = p0 + dir * (h * GRASS_STRAW_P1);
    p2 = p0 + dir * (h * GRASS_STRAW_P2) + nod * GRASS_STRAW_NOD_P2;
    p3 = p0 + dir * h + nod * GRASS_STRAW_NOD_P3;

    float3 push = (windVec + sway) * h;
    p3 += push;
    p2 += push * midShare;

    float L0 = length(p3 - p0);
    float L1 = length(p1 - p0) + length(p2 - p1) + length(p3 - p2);
    float s = h / max((2.0 * L0 + L1) * (1.0 / 3.0), 1e-5);
    p1 = p0 + (p1 - p0) * s;
    p2 = p0 + (p2 - p0) * s;
    p3 = p0 + (p3 - p0) * s;
}

// Row -> t on a straw: the head's GRASS_STRAW_HEAD_SEGS segments evenly over [top, 1]; the stem's rows piecewise linear
// through 0, nodeA, nodeB, top, so a vertex row sits exactly on each node (a crisp kink). Short strips (the 3-segment
// shadow caster) keep one row on node A; 4-7 segment strips (meadow LOD's low / far stems) give the head 2 segments.
uint GrassStrawHeadSegsOf(uint segs, float top)
{
    return top < 1.0 ? (segs >= 8u ? GRASS_STRAW_HEAD_SEGS : (segs >= 4u ? GRASS_STRAW_LOW_HEAD_SEGS : 1u)) : 0u;
}

float GrassStrawRowT(uint row, uint segs, GrassStrawShape sh)
{
    uint H = GrassStrawHeadSegsOf(segs, sh.top);
    uint S = segs - min(H, segs - 1u);
    if (row >= S) return H == 0u ? 1.0 : lerp(sh.top, 1.0, (float)(row - S) / (float)(segs - S));
    float fr = (float)row, fs = (float)S;
    if (S >= 4u)
    {
        float rA = clamp(round(fs * sh.nodeA / sh.top), 1.0, fs - 2.0);
        float rB = clamp(round(fs * sh.nodeB / sh.top), rA + 1.0, fs - 1.0);
        if (fr <= rA) return sh.nodeA * (fr / rA);
        if (fr <= rB) return lerp(sh.nodeA, sh.nodeB, (fr - rA) / (rB - rA));
        return lerp(sh.nodeB, sh.top, (fr - rB) / (fs - rB));
    }
    if (S >= 2u) return fr <= 1.0 ? sh.nodeA * fr : lerp(sh.nodeA, sh.top, (fr - 1.0) / (fs - 1.0));
    return sh.top * fr / fs;
}

// Rodrigues: v turned about the unit axis by ang.
float3 GrassRotateAbout(float3 v, float3 axis, float ang)
{
    float c = cos(ang), s = sin(ang);
    return v * c + cross(axis, v) * s + axis * (dot(axis, v) * (1.0 - c));
}

// A node: the stem above tNode turns about the pivot (the unturned curve's point at tNode) by ang, eased in over
// +-GRASS_STRAW_NODE_SOFT. Apply the upper node first, then the lower (whose turn carries the upper part with it).
void GrassStrawNode(float3 pivot, float3 axis, float ang, float tNode, float t, inout float3 pos, inout float3 tangent)
{
    float a = ang * smoothstep(tNode - GRASS_STRAW_NODE_SOFT, tNode + GRASS_STRAW_NODE_SOFT, t);
    pos = pivot + GrassRotateAbout(pos - pivot, axis, a);
    tangent = GrassRotateAbout(tangent, axis, a);
}

// 0..1: how close t is to a node (1 on the node's own row).
float GrassStrawNodeBump(float t, GrassStrawShape sh)
{
    return saturate(1.0 - abs(t - sh.nodeA) / GRASS_STRAW_NODE_BAND) + saturate(1.0 - abs(t - sh.nodeB) / GRASS_STRAW_NODE_BAND);
}

// The head's width profile at s (0 at the head's base .. 1 at its top), 0..1.
float GrassStrawHeadProfile(float s, float shape)
{
    float ear = smoothstep(0.0, 0.3, s) * (1.0 - 0.35 * smoothstep(0.5, 1.0, s));
    float cyl = smoothstep(0.0, 0.12, s) * (1.0 - 0.25 * smoothstep(0.7, 1.0, s));
    return lerp(ear, cyl, shape);
}

// The straw's width at t, x the record's width: ~1 along the stem (the slight top taper, the node bumps), then the
// head from the neck's width up to headWidth.
float GrassStrawWidth(float t, GrassStrawShape sh)
{
    float neck = 1.0 - sh.tipTaper;
    float w = 1.0 - sh.tipTaper * smoothstep(0.7, 1.0, saturate(t / sh.top));
    w *= 1.0 + sh.nodeWiden * GrassStrawNodeBump(t, sh);
    if (t > sh.top)
        w = lerp(neck, sh.headWidth, GrassStrawHeadProfile(saturate((t - sh.top) / max(1.0 - sh.top, 1e-4)), sh.headShape));
    return w;
}

// The straw's frame: T the unit tangent, B across the strip facing V (perpendicular to T and the view ray, leaning
// GRASS_STRAW_SIDE_BIAS toward sideDir so it stays put when V runs along the stem), N = cross(B, T) toward V.
void GrassStrawFrame(float3 tangent, float3 V, float3 sideDir, float3 up, out float3 T, out float3 B, out float3 N)
{
    T = normalize(tangent + up * 1e-6);
    float3 s = sideDir - T * dot(sideDir, T);
    B = cross(T, V) + s * GRASS_STRAW_SIDE_BIAS;
    float bl = length(B);
    B = bl > 1e-5 ? B / bl : normalize(cross(T, abs(T.y) < 0.9 ? float3(0, 1, 0) : float3(1, 0, 0)));
    N = cross(B, T);
}

#endif
