// Shared between GrassScatter.compute and Grass.shader: the blade record,
// hashing, and the packing helpers. Keep in sync with GrassSystem.Blade.
#ifndef MC_GRASS_COMMON_INCLUDED
#define MC_GRASS_COMMON_INCLUDED

// Two LODs (grass-ghost Task 6, Ghost of Tsushima): 0 = 7 segments / 15 vertices, morphing toward the low shape over
// the last morphRange metres; 1 = 3 segments / 7 vertices. Short blades near the camera draw twice in bin 1 (the
// second with GRASS_SECOND_BLADE in its visible-list entry). The old 1-triangle LOD is gone.
// Meadow pass Task 6: a third bin (2 = far), filled only by a meadowLod layer (straws, stands, flowers, weeds: full / low /
// far strips); grass never bins into it.
#define GRASS_LOD_COUNT 3u
#define GRASS_LOD_DITHER_SALT 0x7A3D91C5u   // the per-blade hash that dithers a meadowLod layer's LOD switches (CSCull, Grass.shader)
#define GRASS_HIGH_SEGMENTS 7u
#define GRASS_LOW_SEGMENTS 3u
#define GRASS_SECOND_BLADE 0x80000000u   // visible-list flag: draw the short blade's second blade
#define GRASS_SECOND_OFFSET 0.06         // metres along sideDir
// Shadow casters (look pass 1 Task 7): a third visible-list region / indirect draw after the LOD bins, 3 segments,
// drawn ShadowsOnly. Blades within shadowDistance, culled by distance and a light-swept frustum test only (no camera
// frustum, no Hi-Z: an off-screen or hidden blade can still throw its shadow into view). Short blades near the camera
// go in as twins, exactly as in bin 1, so caster and receiver are the same shape.
#define GRASS_SHADOW_BIN GRASS_LOD_COUNT
#define GRASS_BIN_COUNT (GRASS_LOD_COUNT + 1u)
// _VisibleSlots.z: which lists a slot feeds (the CPU slot tests).
#define GRASS_SLOT_MAIN 1u
#define GRASS_SLOT_SHADOW 2u

// 32 bytes (GrassSystem.BladeStride). Every field is written by CSScatter
// from world-keyed hashes, so a rebuilt chunk gets the same blades back.
struct Blade
{
    float3 pos;       // world-space root
    uint upOct;       // oct-encoded blade up (2 x 16 bit)
    uint facingTilt;  // facing 9 bit (0..2pi) | tilt azimuth 7 bit (0..2pi) << 9 | tilt 8 bit (sin of the static
                      // lean, 0..1) << 16 | bend 8 bit (0..1) << 24. Facing turns the blade's face about up; the azimuth
                      // is the way the static tilt leans (random blended away from the clump centre, plus downhill),
                      // both measured in GrassTangentFrame(up). (grass look pass 1 Task 1: was facing 16 | tilt | bend.)
    uint sizeCurve;   // height as half (metres) | width 8 bit << 16 (x bladeWidth * 2 / 255) | side curve 8 bit signed << 24 (-1..1)
    uint seed;        // 16 bit hash | 8 bit type << 16 (GrassSettings.types index, 0 = meadow; look pass 1 Task 2) |
                      // 8 bit baked AO << 24
    uint colors;      // RGB565 base colour (low 16) | RGB565 tip colour (high 16), biome-blended at scatter time
                      // (the tip carries the clump/dryness tint); sRGB, decoded in Grass.shader
};

#define GRASS_TYPE_GRASS 0u   // the first entry of GrassSettings.types (meadow); also the fallback type

// Dryness (grass map G x the clump's colourVar): the tip goes toward this dry yellow (sRGB, like the biome colours).
// One copy for CSScatter (per blade) and GrassFarColor.hlsl (the far ground, at the mean clump colourVar 0.5), so
// blades and ground agree.
#define GRASS_DRY_TIP_SRGB float3(0.86, 0.78, 0.38)
// typeTipYellow: the blade's grass type's tipYellow (GrassType), added to the lerp amount.
float3 GrassDryTipSrgb(float3 tipSrgb, float mapDryness, float colourVar, float typeTipYellow)
{
    return lerp(tipSrgb, GRASS_DRY_TIP_SRGB, saturate(mapDryness * colourVar * 0.6 + typeTipYellow));
}
float3 GrassDryTipSrgb(float3 tipSrgb, float mapDryness, float colourVar)
{
    return GrassDryTipSrgb(tipSrgb, mapDryness, colourVar, 0.0);
}

// ------------------------------------------------------------------ hashing
uint GrassHash(uint x)
{
    x ^= x >> 16; x *= 0x7FEB352Du;
    x ^= x >> 15; x *= 0x846CA68Bu;
    x ^= x >> 16;
    return x;
}

uint GrassHashInt3(int3 p)
{
    uint h = (uint)p.x * 0x8DA6B343u ^ (uint)p.y * 0xD8163841u ^ (uint)p.z * 0xCB1AB31Fu;
    return GrassHash(h);
}

float GrassHash01(uint x) { return (float)(GrassHash(x) & 0x00FFFFFFu) * (1.0 / 16777216.0); }

// Byte k of a word, as 0..1 (seed: 0, 1 = the two hash bytes, 2 = type, 3 = AO).
float GrassSeedByte(uint seed, uint k) { return (float)((seed >> (8u * k)) & 0xFFu) * (1.0 / 255.0); }

// ------------------------------------------------------------------ packing
float2 GrassOctWrap(float2 v) { return (1.0 - abs(v.yx)) * (v.xy >= 0.0 ? 1.0 : -1.0); }

uint GrassPackOct(float3 n)
{
    n /= (abs(n.x) + abs(n.y) + abs(n.z));
    float2 e = n.z >= 0.0 ? n.xy : GrassOctWrap(n.xy);
    e = saturate(e * 0.5 + 0.5);
    uint2 q = (uint2)(e * 65535.0 + 0.5);
    return q.x | (q.y << 16);
}

float3 GrassUnpackOct(uint p)
{
    float2 e = float2(p & 0xFFFFu, p >> 16) * (2.0 / 65535.0) - 1.0;
    float3 n = float3(e.xy, 1.0 - abs(e.x) - abs(e.y));
    float t = saturate(-n.z);
    n.xy += n.xy >= 0.0 ? -t : t;
    return normalize(n);
}

// ------------------------------------------------------------ blade fields
#define GRASS_TWO_PI 6.2831853
#define GRASS_FACING_MASK 0x1FFu     // facingTilt bits 0..8: facing, 512 steps (0.7 deg)
#define GRASS_AZIMUTH_SHIFT 9u       // facingTilt bits 9..15: tilt azimuth, 128 steps (2.8 deg)
#define GRASS_AZIMUTH_MASK 0x7Fu

// The blade's tangent frame: ta, tb perpendicular to up (and each other). Facing and tilt azimuth are angles in it
// (Grass.shader's GrassSideDir and CSScatter's azimuth both go through here).
void GrassTangentFrame(float3 up, out float3 ta, out float3 tb)
{
    float3 refAxis = abs(up.z) < 0.9 ? float3(0, 0, 1) : float3(1, 0, 0);
    ta = normalize(cross(up, refAxis));
    tb = cross(up, ta);
}

float3 GrassTangentDir(float3 up, float ang)
{
    float3 ta, tb;
    GrassTangentFrame(up, ta, tb);
    return cos(ang) * ta + sin(ang) * tb;
}

uint GrassQuantAngle(float rad, float steps)
{
    return (uint)(frac(rad * (1.0 / GRASS_TWO_PI)) * steps + 0.5) & ((uint)steps - 1u);
}

// tiltSin: sin of the static tilt (0..1), the tip's sideways lean in blade heights.
uint GrassPackFacingTilt(float facingRad, float azimuthRad, float tiltSin, float bend01)
{
    uint qf = GrassQuantAngle(facingRad, 512.0);
    uint qa = GrassQuantAngle(azimuthRad, 128.0);
    uint qt = (uint)(saturate(tiltSin) * 255.0 + 0.5);
    uint qb = (uint)(saturate(bend01) * 255.0 + 0.5);
    return qf | (qa << GRASS_AZIMUTH_SHIFT) | (qt << 16) | (qb << 24);
}

float GrassBladeFacing(Blade b)  { return (float)(b.facingTilt & GRASS_FACING_MASK) * (GRASS_TWO_PI / 512.0); }
float GrassBladeTiltAzimuth(Blade b) { return (float)((b.facingTilt >> GRASS_AZIMUTH_SHIFT) & GRASS_AZIMUTH_MASK) * (GRASS_TWO_PI / 128.0); }
float GrassBladeTilt(Blade b)    { return GrassSeedByte(b.facingTilt, 2u); }   // sin of the static tilt
float GrassBladeBend(Blade b)    { return GrassSeedByte(b.facingTilt, 3u); }

// width is quantised against twice the settings' mean width: 0 .. 2 x bladeWidth in 255 steps.
uint GrassPackSizeCurve(float height, float width, float bladeWidth, float sideCurve)
{
    uint qh = f32tof16(max(height, 0.0)) & 0xFFFFu;
    uint qw = (uint)(saturate(width / max(2.0 * bladeWidth, 1e-6)) * 255.0 + 0.5);
    int qs = (int)round(clamp(sideCurve, -1.0, 1.0) * 127.0);
    return qh | (qw << 16) | (((uint)qs & 0xFFu) << 24);
}

float GrassBladeHeight(Blade b) { return f16tof32(b.sizeCurve & 0xFFFFu); }
float GrassBladeWidth(Blade b, float bladeWidth) { return (float)((b.sizeCurve >> 16) & 0xFFu) * (2.0 * bladeWidth / 255.0); }
float GrassBladeSideCurve(Blade b)
{
    int s = (int)(b.sizeCurve >> 24);
    s = s >= 128 ? s - 256 : s;
    return clamp((float)s * (1.0 / 127.0), -1.0, 1.0);
}

uint GrassPackSeed(uint hash, uint type, float ao)
{
    return (hash & 0xFFFFu) | ((type & 0xFFu) << 16) | ((uint)(saturate(ao) * 255.0 + 0.5) << 24);
}

uint GrassBladeHash(Blade b)  { return b.seed & 0xFFFFu; }
uint GrassBladeType(Blade b)  { return (b.seed >> 16) & 0xFFu; }
float GrassBladeAO(Blade b)   { return GrassSeedByte(b.seed, 3u); }

// ------------------------------------------------------- far density (LOD)
// The per-blade keep threshold (CSCull and Grass.shader read the same one): 0..1 from the 16-bit hash.
float GrassKeepHash01(Blade b) { return GrassHash01(GrassBladeHash(b)); }

// GoT far thinning merged with the pixel floor (AntiAliasing.hlsl MC_PixelWidenFactor, passed in): from thinStart to
// fadeEnd the kept fraction falls 1 -> 0.25 (3 of 4 blades go), and the survivors widen by 1 / kept (capped 4).
// Combined widen = max(pixel widen, thin widen); the kept fraction = 1 / that = min(both keeps). A blade is kept
// while keepHash x widen < 1.
float GrassFarWiden(float d, float thinStart, float fadeEnd, float pixelWiden)
{
    float keep = lerp(1.0, 0.25, smoothstep(thinStart, fadeEnd, d));
    return max(pixelWiden, min(1.0 / keep, 4.0));
}

// Height scale of a kept blade: it shrinks to zero over the last 10% of its hash margin, so a blade whose threshold
// the distance crosses vanishes smoothly instead of popping. The margin is the kept fraction's way from 1 down to this
// blade's hash (keep = 1 / widen): the blade is full height until keep - hash < 0.1 (1 - keep), 0 at keep = hash.
// widen 1 (no thinning yet) is always full height.
float GrassFarShrink(float keepHash01, float widen)
{
    return saturate((1.0 - keepHash01 * widen) / max(0.1 * (widen - 1.0), 1e-6));
}

// Edge fade: every survivor shrinks to zero height over the last 10% of thinStart..fadeEnd, so the blades left at
// the fade end leave smoothly instead of popping at the cut (CSCull culls at d >= fadeEnd; the kept count is unchanged).
float GrassEdgeFade(float d, float thinStart, float fadeEnd)
{
    return 1.0 - smoothstep(fadeEnd - 0.1 * (fadeEnd - thinStart), fadeEnd, d);
}

// Vertex row fraction u = row / segments -> the true arc parameter t = 1 - (1 - u)^bias (GoT: more rows toward the tip,
// a smoother bend there). bias <= 1 is the old even spacing. Taper, colour, AO and the wind all use the returned t.
float GrassTipT(float u, float bias)
{
    return 1.0 - pow(saturate(1.0 - u), max(bias, 1.0));
}

// 0 nearer than highLodDistance - morphRange .. 1 at highLodDistance (where bin 0 hands over to bin 1).
float GrassLodMorph(float d, float highLodDistance, float morphRange)
{
    return saturate((d - (highLodDistance - morphRange)) / max(morphRange, 1e-4));
}

// The short blade's second blade: hash' = GrassHash(seed) gives its own facing (bits 0..8), its tilt azimuth turned
// by -16..+15 steps (+-45 deg: it keeps the first blade's away-from-clump / downhill lean, loosely) from bits 9..13,
// and its own 16-bit hash (high 16); tilt and bend are kept. The root moves GRASS_SECOND_OFFSET along the first
// blade's sideDir (the caller does that).
Blade GrassSecondBlade(Blade b)
{
    uint h = GrassHash(b.seed);
    Blade o = b;
    uint az = ((b.facingTilt >> GRASS_AZIMUTH_SHIFT) + ((h >> 9) & 0x1Fu) + 112u) & GRASS_AZIMUTH_MASK;   // + (0..31) - 16
    o.facingTilt = (b.facingTilt & 0xFFFF0000u) | (az << GRASS_AZIMUTH_SHIFT) | (h & GRASS_FACING_MASK);
    o.seed = (b.seed & 0xFFFF0000u) | (h >> 16);
    return o;
}

// ------------------------------------------------------------------ clumps
// GoT's clumps: a 2D Voronoi over a world grid. On a flat world the grid is
// XZ; on a planet it lies on the dominant axis pair of `up` (the gravity up,
// not the blade normal, so neighbours agree). The cell points and every
// attribute come from GrassHashInt3(cell, axis), so two chunks evaluating the
// same point get the same clump. Mirrored in GrassClumpCpu.cs (same integer
// hashes, same float order).
//
// Look pass 1 (Task 1): the lookup is domain-warped by a low-frequency value noise (warp x cell, lattice
// GRASS_CLUMP_WARP_PERIOD cells) so borders are not straight; F2 - F1 (gap) is returned and drives the
// border-aware pull, the height feather and the short outskirts. Distances are in warped metres (the warp's
// gradient stays under 1, so they are within a small factor of the real ones).
#define GRASS_CLUMP_WARP_PERIOD 1.5   // cells per warp-noise lattice step
#define GRASS_CLUMP_PULL_BAND 0.35    // x cell: the pull fades in over gap 0 .. this
#define GRASS_CLUMP_FEATHER 0.35      // x cell: clump height blends to the border mean over gap 0 .. this
struct GrassClump
{
    float2 centre;      // clump point in warped grid-plane metres
    float2 offset;      // the blade's warped grid-plane position minus centre (m): "away from the centre"
    float gap;          // F2 - F1 (m): 0 on a Voronoi border
    float2 second;      // second-nearest clump point in warped grid-plane metres (GrassGroundCoverage: the gap gradient)
    uint id;            // hash of the winning cell
    float heightScale;  // unit 0..1; the scatter maps it to 1 +- clumpHeightVariation
    float heightFeathered; // unit 0..1: heightScale blended over every 3x3 neighbour near the border (GrassClumpHeightUnit)
    float facing;       // radians, 0..2pi
    float bend;         // 0..1
    float colourVar;    // 0..1
    float pullVar;      // 0..1, hash cubed: most clumps barely pull, a few pull fully
};

// 0 = x, 1 = y, 2 = z: the axis the grid plane is perpendicular to.
uint GrassClumpAxis(float3 up)
{
    float3 a = abs(up);
    return (a.y >= a.x && a.y >= a.z) ? 1u : (a.x >= a.z ? 0u : 2u);
}

// World position -> grid-plane coordinates (metres) for that axis.
float2 GrassClumpPlane(float3 p, uint axis)
{
    return axis == 1u ? p.xz : (axis == 0u ? p.yz : p.xy);
}

// Grid-plane vector -> world (the inverse of GrassClumpPlane on directions).
float3 GrassClumpPlaneToWorld(float2 v, uint axis)
{
    return axis == 1u ? float3(v.x, 0.0, v.y) : (axis == 0u ? float3(0.0, v.x, v.y) : float3(v.x, v.y, 0.0));
}

float GrassLattice01(int x, int y, int salt)
{
    return (float)(GrassHashInt3(int3(x, y, salt)) & 0x00FFFFFFu) * (1.0 / 16777216.0);
}

// Value noise, -1..1, smoothstep-interpolated, lattice spacing 1.
float GrassValueNoise(float2 p, int salt)
{
    float2 fl = floor(p);
    int x = (int)fl.x, y = (int)fl.y;
    float2 f = p - fl;
    float2 u = f * f * (3.0 - 2.0 * f);
    float a = GrassLattice01(x, y, salt), b = GrassLattice01(x + 1, y, salt);
    float c = GrassLattice01(x, y + 1, salt), d = GrassLattice01(x + 1, y + 1, salt);
    float v = lerp(lerp(a, b, u.x), lerp(c, d, u.x), u.y);
    return v * 2.0 - 1.0;
}

// warp: the clumpWarp knob, cells (0.35 = borders wander up to about a third of a cell).
GrassClump GrassClumpAt(float3 worldPos, float3 up, float cellSize, float warp)
{
    uint axis = GrassClumpAxis(up);
    float cs = max(cellSize, 1e-3);
    float2 q = GrassClumpPlane(worldPos, axis) / cs;
    float2 wq = q * (1.0 / GRASS_CLUMP_WARP_PERIOD);
    q += warp * float2(GrassValueNoise(wq, (int)axis + 0x100), GrassValueNoise(wq, (int)axis + 0x200));
    int2 c = (int2)floor(q);
    float best = 1e30, second = 1e30;
    uint bestH = 0u;
    float2 bestP = 0.0, secondP = 0.0;
    float dd[9];
    uint hh[9];
    [unroll] for (int j = -1; j <= 1; j++)
    [unroll] for (int i = -1; i <= 1; i++)
    {
        int2 cell = c + int2(i, j);
        uint h = GrassHashInt3(int3(cell.x, cell.y, (int)axis));
        float2 pt = (float2)cell + float2(h & 0xFFFFu, h >> 16) * (1.0 / 65536.0);
        float2 d = pt - q;
        float d2 = dot(d, d);
        dd[(j + 1) * 3 + (i + 1)] = d2;
        hh[(j + 1) * 3 + (i + 1)] = h;
        if (d2 < best) { second = best; secondP = bestP; best = d2; bestH = h; bestP = pt; }
        else if (d2 < second) { second = d2; secondP = pt; }
    }
    // Height feather (look pass 1 Task 2 review fix): a gap-weighted mean over ALL 3x3 neighbours, neighbour k weighted
    // 1 - smoothstep(0, feather, d_k - F1) (the nearest has weight 1). Only the nearest counts once every other point is
    // a feather band farther, so the interior keeps its own height; unlike "the mean with the second-nearest" there is
    // no switch B -> C along a bisector where three clumps meet, so no straight height step. Cell units here.
    float f1 = sqrt(best);
    float wSum = 0.0, hSum = 0.0;
    [unroll] for (int k = 0; k < 9; k++)
    {
        float wk = 1.0 - smoothstep(0.0, GRASS_CLUMP_FEATHER, sqrt(dd[k]) - f1);
        wSum += wk;
        hSum += wk * GrassHash01(hh[k] ^ 0xA511E9B3u);
    }
    GrassClump o;
    o.centre = bestP * cs;
    o.offset = (q - bestP) * cs;
    o.gap = (sqrt(second) - sqrt(best)) * cs;
    o.second = secondP * cs;
    o.id = bestH;
    o.heightScale = GrassHash01(bestH ^ 0xA511E9B3u);
    o.heightFeathered = hSum / wSum;
    o.facing = GrassHash01(bestH ^ 0x63D83595u) * GRASS_TWO_PI;
    o.bend = GrassHash01(bestH ^ 0x1B873593u);
    o.colourVar = GrassHash01(bestH ^ 0xCC9E2D51u);
    float pv = GrassHash01(bestH ^ 0x85EBCA6Bu);
    o.pullVar = pv * pv * pv;
    return o;
}

// Fraction of the way the root moves toward the clump centre: clumpPull x pullVar x smoothstep(0, 0.35 cell, gap), so
// it is 0 on the border (density there stays the field's) and the bald rings stay soft and rare.
float GrassClumpPull(GrassClump cl, float clumpPull, float cellSize)
{
    return clumpPull * cl.pullVar * smoothstep(0.0, GRASS_CLUMP_PULL_BAND * cellSize, cl.gap);
}

// The clump's unit height (0..1), feathered: the gap-weighted mean of every clump within the feather band of the
// nearest (GrassClumpAt), so a neighbour's height step is blended across the border instead of a hard edge, and the
// blend never switches between neighbours along a line.
float GrassClumpHeightUnit(GrassClump cl)
{
    return cl.heightFeathered;
}

// Short outskirts: x edgeHeight on the border .. 1 from edgeBand cells of gap (F2-F1) inward.
float GrassClumpEdgeScale(GrassClump cl, float cellSize, float edgeHeight, float edgeBand)
{
    return lerp(edgeHeight, 1.0, smoothstep(0.0, edgeBand * cellSize, cl.gap));
}

// ------------------------------------------------------------- grass types
// Look pass 1 Task 2 (Ghost of Tsushima): every blade picks a grass type (GrassSettings.types: per-type height, width,
// tilt, bend, tip yellow, clump cell and density) from a world-space type map. The map is RGBA weights (channel t =
// type t's weight, so 4 map types); CSScatter loads the 4 texels around the root (a manual gather, wrap repeat),
// blends them with the bilinear weights and picks one type at random by the blade hash, weighted by weight x the
// type's density, so a border between types dithers blade by blade instead of cutting a line. Types 4..7 exist in the
// settings but no map channel reaches them yet. TODO(flora): flowers / wheat / pampas reuse the type id.
// Mirrored in GrassTypeCpu.cs.
#define GRASS_MAX_TYPES 8          // = GrassSettings.MaxTypes
#define GRASS_MAP_TYPES 4u         // = GrassSettings.MapTypes (RGBA)
#define GRASS_TYPE_PICK_SALT 0x7A3D1F29u   // the pick's hash: GrassHash01(blade s ^ this)

// The 4 texels around a sample, blended with the bilinear weights f (0..1 in x and y).
float4 GrassTypeBilinear(float4 t00, float4 t10, float4 t01, float4 t11, float2 f)
{
    float4 a = t00 + (t10 - t00) * f.x;
    float4 b = t01 + (t11 - t01) * f.x;
    return a + (b - a) * f.y;
}

// Weighted random pick: the first type t < count whose cumulative weight passes hash01 x total. Negative weights and
// channels at or past count are 0; a zero total gives type 0. Always < max(count, 1), never 255.
uint GrassPickType(float4 w, float hash01, uint count)
{
    float4 m = float4(count > 0u ? 1.0 : 0.0, count > 1u ? 1.0 : 0.0, count > 2u ? 1.0 : 0.0, count > 3u ? 1.0 : 0.0);
    w = max(w, 0.0) * m;
    float total = w.x + w.y + w.z + w.w;
    if (!(total > 0.0)) return GRASS_TYPE_GRASS;
    float r = hash01 * total;
    uint pick = GRASS_TYPE_GRASS;
    bool done = false;
    float acc = 0.0;
    [unroll] for (uint i = 0u; i < 4u; i++)
    {
        acc += w[i];
        if (!done && w[i] > 0.0) { pick = i; done = r < acc; }   // past the end (rounding): the last positive type
    }
    return pick;
}

// The blade-count multiplier at a point: the map-weighted mean type density (CSMeasure / CSScatter, per triangle at
// its centroid). With the pick weighted by weight x density, each type's local blade density is weight x its density.
float GrassTypeDensityMul(float4 w, float4 density, uint count)
{
    float4 m = float4(count > 0u ? 1.0 : 0.0, count > 1u ? 1.0 : 0.0, count > 2u ? 1.0 : 0.0, count > 3u ? 1.0 : 0.0);
    w = max(w, 0.0) * m;
    float total = w.x + w.y + w.z + w.w;
    return total > 0.0 ? dot(w, density) / total : density.x;
}

// The type-map weights at a grid-plane point (metres): the 4 texels around it (Load, wrap repeat done here), blended
// with the bilinear weights. mapParams = _GrassTypeMapParams (x 1 / metres per repeat, yz size in texels). CSScatter's
// GrassTypeWeights and the lab ground both call this. Mirrored in GrassTypeCpu.Weights.
float4 GrassTypeWeightsLoad(Texture2D<float4> map, float4 mapParams, float2 q)
{
    float2 size = max(mapParams.yz, 1.0);
    float2 t = q * mapParams.x * size - 0.5;
    float2 fl = floor(t);
    float2 f = t - fl;
    // Wrap repeat in float (whole numbers, exact): a = fl mod size in 0..size-1, b the next texel.
    float2 a = fl - size * floor(fl / size);
    float2 b = a + 1.0;
    b = b >= size ? 0.0 : b;
    uint2 ia = (uint2)a, ib = (uint2)b;
    return GrassTypeBilinear(map.Load(int3(ia.x, ia.y, 0)), map.Load(int3(ib.x, ia.y, 0)),
                             map.Load(int3(ia.x, ib.y, 0)), map.Load(int3(ib.x, ib.y, 0)), f);
}

// ------------------------------------------------------------ ground coverage
// Grass ground pass Task 1: the expected local blade cover at a ground point, 0..1, for the lab ground (and the thatch
// layer's scatter, Task 2). The same clump field CSScatter uses, as an expectation instead of blades, so it is smooth:
//   coverage = saturate(pull density x type density x outskirts height scale)
// - pull density: CSScatter moves each root y = x - offset x pull(x) toward its clump centre. The blade density after
//   that is 1 / det(J), J = (1 - p) I - offset (grad p)^T, so det = (1 - p)(1 - p - offset . grad p), with
//   grad p = clumpPull x pullVar x smoothstep'(gap) x grad(F2 - F1) and grad(F2 - F1) = u2 - u1 (unit vectors from the
//   second-nearest and the nearest point). Inside the band (p rising from 0 on the border) det > 1: the soft bald ring;
//   in the clump core det = (1 - p)^2 < 1: denser. Evaluated at the ground point itself (the root before the pull is
//   at most clumpPull of the offset away) and with the warp's Jacobian taken as identity (its gradient stays < 1).
// - type density: GrassTypeDensityMul, the same map-weighted mean the triangle count uses (1 = meadow).
// - outskirts: GrassClumpEdgeScale (shorter blades on the border cover less).
// One 3x3 clump lookup, at the clump cell of the locally dominant type (largest weight x density): a per-type lookup
// would cost one 3x3 evaluation per type. 1 = the undisturbed field; the core saturates at 1.
// clumpParams / clumpParams2 = _GrassClumpParams / _GrassClumpParams2 (cell size, -, pull, - / warp, edge height, -,
// edge band); typeCellScale / typeDensity = _GrassTypeParams2[0..3].y / .z. Mirrored in GrassClumpCpu.GroundCoverage.
float GrassGroundCoverage(float3 worldPos, float3 up, float4 clumpParams, float4 clumpParams2,
                          float4 typeW, float4 typeDensity, float4 typeCellScale, uint typeCount)
{
    float4 m = float4(typeCount > 0u ? 1.0 : 0.0, typeCount > 1u ? 1.0 : 0.0, typeCount > 2u ? 1.0 : 0.0, typeCount > 3u ? 1.0 : 0.0);
    float4 wd = max(typeW, 0.0) * m * typeDensity;
    float cellScale = typeCellScale.x;
    float bestW = wd.x;
    [unroll] for (uint i = 1u; i < 4u; i++)
    {
        if (wd[i] > bestW) { bestW = wd[i]; cellScale = typeCellScale[i]; }
    }
    float cs = clumpParams.x * cellScale;
    GrassClump cl = GrassClumpAt(worldPos, up, cs, clumpParams2.x);

    float pull = GrassClumpPull(cl, clumpParams.z, cs);
    float band = GRASS_CLUMP_PULL_BAND * cs;
    float t = saturate(cl.gap / band);
    float dPull = clumpParams.z * cl.pullVar * 6.0 * t * (1.0 - t) / band;   // d pull / d gap
    float r = length(cl.offset);
    float2 toPoint2 = cl.centre + cl.offset - cl.second;
    float l2 = length(toPoint2);
    float oDotGradGap = (l2 > 1e-5 ? dot(cl.offset, toPoint2) / l2 : 0.0) - r;   // offset . (u2 - u1)
    float a = 1.0 - pull;
    float det = a * (a - dPull * oDotGradGap);
    float pullDensity = 1.0 / max(det, 0.05);

    float typeMul = GrassTypeDensityMul(typeW, typeDensity, typeCount);
    float edge = GrassClumpEdgeScale(cl, cs, clumpParams2.y, clumpParams2.w);
    return saturate(pullDensity * typeMul * edge);
}

// ------------------------------------------------------------------ Bezier
// Cubic Bezier position and derivative (d pos / d t, not normalised). Mirrored in GrassBladeCpu.Bezier.
void GrassBezier(float3 p0, float3 p1, float3 p2, float3 p3, float t, out float3 pos, out float3 tangent)
{
    float u = 1.0 - t;
    pos = p0 * (u * u * u) + p1 * (3.0 * u * u * t) + p2 * (3.0 * u * t * t) + p3 * (t * t * t);
    tangent = (p1 - p0) * (3.0 * u * u) + (p2 - p1) * (6.0 * u * t) + (p3 - p2) * (3.0 * t * t);
}

// Two RGB565 colours in one word: 5/6/5 bits is plenty for grass that gets
// a +-20% random tint per blade anyway, and it keeps the blade record at
// 32 bytes without caring how many biomes exist.
uint GrassPack565(float3 c)
{
    uint3 q = (uint3)(saturate(c) * float3(31.0, 63.0, 31.0) + 0.5);
    return q.x | (q.y << 5) | (q.z << 11);
}

float3 GrassUnpack565(uint p)
{
    return float3(p & 31u, (p >> 5) & 63u, (p >> 11) & 31u) * float3(1.0 / 31.0, 1.0 / 63.0, 1.0 / 31.0);
}

uint GrassPackUnorm4x8(float4 v)
{
    uint4 q = (uint4)(saturate(v) * 255.0 + 0.5);
    return q.x | (q.y << 8) | (q.z << 16) | (q.w << 24);
}

float4 GrassUnpackUnorm4x8(uint p)
{
    return float4(p & 0xFFu, (p >> 8) & 0xFFu, (p >> 16) & 0xFFu, p >> 24) * (1.0 / 255.0);
}

#endif
