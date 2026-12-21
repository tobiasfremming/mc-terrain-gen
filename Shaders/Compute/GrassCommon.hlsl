// Shared between GrassScatter.compute and Grass.shader: the blade record,
// hashing, and the packing helpers. Keep in sync with GrassSystem.Blade.
#ifndef MC_GRASS_COMMON_INCLUDED
#define MC_GRASS_COMMON_INCLUDED

// Two LODs (grass-ghost Task 6, Ghost of Tsushima): 0 = 7 segments / 15 vertices, morphing toward the low shape over
// the last morphRange metres; 1 = 3 segments / 7 vertices. Short blades near the camera draw twice in bin 1 (the
// second with GRASS_SECOND_BLADE in its visible-list entry). The old 1-triangle LOD is gone.
#define GRASS_LOD_COUNT 2u
#define GRASS_HIGH_SEGMENTS 7u
#define GRASS_LOW_SEGMENTS 3u
#define GRASS_SECOND_BLADE 0x80000000u   // visible-list flag: draw the short blade's second blade
#define GRASS_SECOND_OFFSET 0.06         // metres along sideDir

// 32 bytes (GrassSystem.BladeStride). Every field is written by CSScatter
// from world-keyed hashes, so a rebuilt chunk gets the same blades back.
struct Blade
{
    float3 pos;       // world-space root
    uint upOct;       // oct-encoded blade up (2 x 16 bit)
    uint facingTilt;  // facing angle 16 bit (0..2pi) | tilt 8 bit (0..1) << 16 | bend 8 bit (0..1) << 24
    uint sizeCurve;   // height as half (metres) | width 8 bit << 16 (x bladeWidth * 2 / 255) | side curve 8 bit signed << 24 (-1..1)
    uint seed;        // 16 bit hash | 8 bit type << 16 (0 = grass) | 8 bit baked AO << 24
    uint colors;      // RGB565 base colour (low 16) | RGB565 tip colour (high 16), biome-blended at scatter time
                      // (the tip carries the clump/dryness tint); sRGB, decoded in Grass.shader
};

#define GRASS_TYPE_GRASS 0u

// Dryness (grass map G x the clump's colourVar): the tip goes toward this dry yellow (sRGB, like the biome colours).
// One copy for CSScatter (per blade) and GrassFarColor.hlsl (the far ground, at the mean clump colourVar 0.5), so
// blades and ground agree.
#define GRASS_DRY_TIP_SRGB float3(0.86, 0.78, 0.38)
float3 GrassDryTipSrgb(float3 tipSrgb, float mapDryness, float colourVar)
{
    return lerp(tipSrgb, GRASS_DRY_TIP_SRGB, saturate(mapDryness * colourVar * 0.6));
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

uint GrassPackFacingTilt(float facingRad, float tilt01, float bend01)
{
    float f = frac(facingRad * (1.0 / GRASS_TWO_PI));
    uint qf = min((uint)(f * 65536.0), 65535u);
    uint qt = (uint)(saturate(tilt01) * 255.0 + 0.5);
    uint qb = (uint)(saturate(bend01) * 255.0 + 0.5);
    return qf | (qt << 16) | (qb << 24);
}

float GrassBladeFacing(Blade b) { return (float)(b.facingTilt & 0xFFFFu) * (GRASS_TWO_PI / 65536.0); }
float GrassBladeTilt(Blade b)   { return GrassSeedByte(b.facingTilt, 2u); }
float GrassBladeBend(Blade b)   { return GrassSeedByte(b.facingTilt, 3u); }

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

// 0 nearer than highLodDistance - morphRange .. 1 at highLodDistance (where bin 0 hands over to bin 1).
float GrassLodMorph(float d, float highLodDistance, float morphRange)
{
    return saturate((d - (highLodDistance - morphRange)) / max(morphRange, 1e-4));
}

// The short blade's second blade: hash' = GrassHash(seed) gives its own facing (low 16 bits) and its own 16-bit hash
// (high 16); the root moves GRASS_SECOND_OFFSET along the first blade's sideDir (the caller does that).
Blade GrassSecondBlade(Blade b)
{
    uint h = GrassHash(b.seed);
    Blade o = b;
    o.facingTilt = (b.facingTilt & 0xFFFF0000u) | (h & 0xFFFFu);
    o.seed = (b.seed & 0xFFFF0000u) | (h >> 16);
    return o;
}

// ------------------------------------------------------------------ clumps
// GoT's clumps: a 2D Voronoi over a world grid. On a flat world the grid is
// XZ; on a planet it lies on the dominant axis pair of `up` (the gravity up,
// not the blade normal, so neighbours agree). The cell points and every
// attribute come from GrassHashInt3(cell, axis), so two chunks evaluating the
// same point get the same clump. Mirrored bit-for-bit in GrassClumpCpu.cs.
struct GrassClump
{
    float2 centre;      // clump point in grid-plane metres (GrassClumpPlane)
    uint id;            // hash of the winning cell
    float heightScale;  // unit 0..1; the scatter maps it to 1 +- clumpHeightVariation
    float facing;       // radians, 0..2pi
    float bend;         // 0..1
    float colourVar;    // 0..1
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

GrassClump GrassClumpAt(float3 worldPos, float3 up, float cellSize)
{
    uint axis = GrassClumpAxis(up);
    float cs = max(cellSize, 1e-3);
    float2 q = GrassClumpPlane(worldPos, axis) / cs;
    int2 c = (int2)floor(q);
    float best = 1e30;
    uint bestH = 0u;
    float2 bestP = 0.0;
    [unroll] for (int j = -1; j <= 1; j++)
    [unroll] for (int i = -1; i <= 1; i++)
    {
        int2 cell = c + int2(i, j);
        uint h = GrassHashInt3(int3(cell.x, cell.y, (int)axis));
        float2 pt = (float2)cell + float2(h & 0xFFFFu, h >> 16) * (1.0 / 65536.0);
        float2 d = pt - q;
        float d2 = dot(d, d);
        if (d2 < best) { best = d2; bestH = h; bestP = pt; }
    }
    GrassClump o;
    o.centre = bestP * cs;
    o.id = bestH;
    o.heightScale = GrassHash01(bestH ^ 0xA511E9B3u);
    o.facing = GrassHash01(bestH ^ 0x63D83595u) * GRASS_TWO_PI;
    o.bend = GrassHash01(bestH ^ 0x1B873593u);
    o.colourVar = GrassHash01(bestH ^ 0xCC9E2D51u);
    return o;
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
