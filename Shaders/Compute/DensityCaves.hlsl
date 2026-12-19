#ifndef MC_DENSITY_CAVES_INCLUDED
#define MC_DENSITY_CAVES_INCLUDED

// GPU port of the cave carve (Task 4): CaveNetwork.CarveWith and CaveSdf,
// one to one. Keep them in lockstep: CPU and GPU must agree to 1e-4.
//
// The primitives are NOT derived from the lattice here. The CPU lists them
// per neighbourhood key (CaveGpuAtlas, from CaveNetwork.GpuPrimsForKey: the
// same 3x3x3 cells and explicit basins that CaveNetwork.Carve uses) and
// this file finds the key's list in an open-addressing hash table. That keeps
// the code inlined at every density call site small -- TerrainMesh.compute's
// FXC compile time is the budget (see track-rules "Compute-shader compile
// time"): [loop] over primitives and octaves, never [unroll]; no dynamically
// indexed local arrays.
//
// The carve is split in two so the crown gate's (cliff mouths') second base evaluation
// shares the one inlined copy of the biome code (EvaluateWorldDensity in
// DensityPlanet.hlsl evaluates the base for both points in one [loop]; no
// cave code sits in that loop):
//   MC_CavePrepare(p, fw)                      -- before the base: no dBase needed
//   MC_CaveCarve(dBase, roofScale, crown, pre) -- after it
// Together they are the plan's MC_CaveCarve(p, dBase, fw).
//
// Origin-relative (Task 4c, as CaveNetwork): after the key lookup every
// position is taken relative to the key's cell centre O = (key + 0.5) *
// cellSize, so p - O is exact and the primitives (stored relative to O by the
// CPU) are subtracted at small magnitudes. The warp and wall-detail noise read
// the key's channels (_CaveNoise): the world part of each noise input was
// split into an integer lattice base and a fraction in double on the CPU, so
// the float part stays a few units. `precise` keeps FXC from fusing the few
// multiply-adds whose rounding must match the CPU's (the origin, the noise
// coordinates, the crown point).

#include "TerrainNoiseGPU.hlsl"

#define MC_CAVE_TUNNEL 0
#define MC_CAVE_CAVERN 1
#define MC_CAVE_GROUP  2   // group header (Task 5b): bounding capsule (a, b, r) of the next `groove` primitives
#define MC_CAVE_SKY    3
#define MC_CAVE_BASIN  4   // lake basin (Task 4c)
#define MC_CAVE_MOUTH  5   // cliff mouth segment (Task 5); kinds >= MC_CAVE_SKY are evaluated above the band too
#define MC_CAVE_GROTTO 6   // a grotto's cavern (Task 5c): main-gated, evaluated above the band too
#define MC_CAVE_CHANNEL 7  // a river channel (water Task 13): open, unwarped, joined like a basin
#define MC_CAVE_SOLID 8    // rock added back: a rounded box (CaveNetwork.EvalSolid): dams, ledges, islands
#define MC_CAVE_GOUR 9     // round 7: a gour pool's rim (CaveNetwork.EvalGour), rock
#define MC_CAVE_FLOORSEG 10 // round 7: a stretch of a terrace's floor height field (CaveNetwork.EvalFloorSeg), rock
#define MC_CAVE_CAVERNIC 11 // a Cavernic hall under a fault rift (CavernicMath): open air, unwarped, joined like a basin
#define MC_CAVE_MOUTH_FADE 6.0   // CaveNetwork.kMouthFade
#define MC_CAVE_CHANS  10  // CaveNetwork.kNoiseChans
#define MC_CAVE_FAR    1e4

// Mirrors CaveGpuParams (GpuTerrainTypes.cs) field for field.
struct CaveParams
{
    int enabled;
    int planet;
    float3 center;
    float radius;
    float invCell;
    float shellAlt;
    float bandLo, bandHi, skyHi;
    int hasSky;
    float airCap, lbAll, lbMain, warpBound;
    float roofMin, roofBand, gateLift, carveBlend;
    float warpAmp, warpFreq, wallDetailAmp;
    uint warpSeed, detailSeed, radiusSeed;
    uint slotMask;
    float dpm0, dpm1, dpm2, dpm3, dpm4, dpm5, dpm6, dpm7;
    float cellSize;
    float basinWarp;
    int basinNoise;
    float warpGain;   // Task 5b: octave gain of the warp
    float speleoCell, speleoDensity, pStalagmite, pBoulder;   // Task 6
    float rockBlocks, rockCell, rockInv, rockBevel;           // 2026-12-18: rock blocks
    int rockN;
    uint rockSeed;
};

// Mirrors CavePrimGpu.
struct CavePrim
{
    float3 a, b, up, e1, e2, radii, lake;
    float floorY, s0, len, n1, n2, r, y1;
    int kind, groove;
};

#include "CaveCavernic.hlsl"

float MC_CaveEvalCavernic(CavePrim P, float3 q, float fw)
{
    float3 d = q - P.a;
    return MC_CavHallAir(dot(d, P.e1), dot(d, P.up), dot(d, P.e2), fw, P.lake.x, P.radii.x, P.radii.y, P.radii.z, P.lake.y, P.r, P.lake.z);
}

float MC_CaveCavernicOuter(CavePrim P, float3 p)
{
    float3 d = p - P.a;
    return MC_CavOuter(dot(d, P.e1), dot(d, P.up), dot(d, P.e2), P.lake.x, P.radii.x, P.radii.y, P.radii.z, P.lake.y);
}

// Mirrors CaveSlotGpu.
struct CaveSlot
{
    int kx, ky, kz;
    uint start, count, used;
};

StructuredBuffer<CaveParams> _CaveBuf;  // [1]
StructuredBuffer<CaveSlot> _CaveSlots;  // [slotMask + 1]
StructuredBuffer<uint> _CaveItems;
StructuredBuffer<CavePrim> _CavePrims;

// Mirrors CaveNoiseGpu: a key's noise channel (0..5 warp, 6..8 detail, 9 the
// planet frame), at (slot start / 16) * MC_CAVE_CHANS + channel.
struct CaveNoise
{
    int ix, iy, iz;
    float fx, fy, fz;
    float k;
    float pad;
};
StructuredBuffer<CaveNoise> _CaveNoise;

// ---- roofScale: BiomeDensityField.DensityPerMetre ----

float MC_CaveDpm(CaveParams C, int i)
{
    return i == 0 ? C.dpm0 : i == 1 ? C.dpm1 : i == 2 ? C.dpm2 : i == 3 ? C.dpm3
         : i == 4 ? C.dpm4 : i == 5 ? C.dpm5 : i == 6 ? C.dpm6 : C.dpm7;
}

// Unrolled on purpose: 8 multiply-adds, and it keeps w[] statically indexed.
// dpm <= 0 marks an empty biome slot (CaveGpuAtlas.Dpm writes 0 for a null
// biome; BiomeDensityField.DensityPerMetre skips null biomes). A real biome
// is never <= 0 only because Biome.densityPerMetre is [Min(0.1f)]: relax
// that and this test must become an explicit empty-slot flag, or CPU and GPU
// roofScale diverge.
float MC_CaveRoofScale(float w[MC_MAX_BIOMES], int n)
{
    CaveParams C = _CaveBuf[0];
    float s = 0.0, sw = 0.0;
    [unroll] for (int i = 0; i < MC_MAX_BIOMES; i++)
    {
        float dpm = MC_CaveDpm(C, i);
        if (i < n && dpm > 0.0)
        {
            s += w[i] * dpm;
            sw += w[i];
        }
    }
    return sw > 0.0 ? s / sw : 1.0;
}

// ---- CaveSdf ----

float MC_CaveSmoothMin(float a, float b, float k)
{
    if (k <= 0.0) return min(a, b);
    float h = max(k - abs(a - b), 0.0) / k;
    return min(a, b) - h * h * k * 0.25;
}

float MC_CaveCapsule(float3 p, float3 a, float3 b, float r)
{
    float3 ab = b - a;
    float len2 = dot(ab, ab);
    float t = len2 > 1e-12 ? saturate(dot(p - a, ab) / len2) : 0.0;
    return length(p - (a + ab * t)) - r;
}

float MC_CaveEllipsoid(float3 q, float3 r)
{
    float ux = q.x / r.x, uy = q.y / r.y, uz = q.z / r.z;
    float k0 = sqrt(ux * ux + uy * uy + uz * uz);
    float vx = ux / r.x, vy = uy / r.y, vz = uz / r.z;
    float k1 = sqrt(vx * vx + vy * vy + vz * vz);
    float maxR = max(r.x, max(r.y, r.z));
    float ratio = k1 > 1e-12 ? k0 / k1 : maxR;
    return max((k0 - 1.0) * ratio, length(q) - maxR);
}

float MC_CaveCylinder(float radial, float y, float y0, float y1, float r)
{
    float dx = radial - r;
    float dy = max(y0 - y, y - y1);
    float ox = max(dx, 0.0), oy = max(dy, 0.0);
    return min(max(dx, dy), 0.0) + sqrt(ox * ox + oy * oy);
}

// CaveSdf.VNoise3Split: MC_VNoise3 at the point I + l (integer base, small
// float part). Same corner hashes and interpolation.
float MC_CaveVNoise3Split(int3 I, float3 l, uint seed)
{
    float3 fl = floor(l);
    int3 c = I + (int3)fl;
    float3 t = l - fl;
    float3 u = t * t * (3.0 - 2.0 * t);

    float n000 = MC_H3(c.x, c.y, c.z, seed),             n100 = MC_H3(c.x + 1, c.y, c.z, seed);
    float n010 = MC_H3(c.x, c.y + 1, c.z, seed),         n110 = MC_H3(c.x + 1, c.y + 1, c.z, seed);
    float n001 = MC_H3(c.x, c.y, c.z + 1, seed),         n101 = MC_H3(c.x + 1, c.y, c.z + 1, seed);
    float n011 = MC_H3(c.x, c.y + 1, c.z + 1, seed),     n111 = MC_H3(c.x + 1, c.y + 1, c.z + 1, seed);

    float nx00 = n000 + u.x * (n100 - n000), nx10 = n010 + u.x * (n110 - n010);
    float nx01 = n001 + u.x * (n101 - n001), nx11 = n011 + u.x * (n111 - n011);
    float ny0 = nx00 + u.y * (nx10 - nx00), ny1 = nx01 + u.y * (nx11 - nx01);
    return ny0 + u.z * (ny1 - ny0);
}

// CaveNetwork.FbmSplit: the signed fBm of channels ch0.. at the key-relative
// point x. The band-limit fade is MC_DetailFade, as on the CPU.
float MC_CaveFbmSplit(uint ch0, int octaves, float3 x, uint seed, float fw, float gain, int ridgeOctave)
{
    float s = 0.0, amp = 0.5, norm = 0.0;
    [loop] for (int o = 0; o < octaves; o++)
    {
        norm += amp;
        CaveNoise c = _CaveNoise[ch0 + (uint)o];
        float w = MC_DetailFade(fw * c.k, 1.0);
        if (w > 0.0)
        {
            precise float3 l = float3(c.fx, c.fy, c.fz) + x * c.k;
            float n = 2.0 * MC_CaveVNoise3Split(int3(c.ix, c.iy, c.iz), l, seed + (uint)(o * 131)) - 1.0;
            if (o == ridgeOctave) n = 1.6 - 2.0 * sqrt(n * n + 0.09);   // Task 5d: scallops (a soft crest, CaveNetwork.FbmSplit)
            s += amp * w * n;
        }
        amp *= gain;
    }
    return s / norm;
}

// ---- frame and lookup ----

void MC_CaveUpAlt(float3 p, CaveParams C, out float3 up, out float alt)
{
    up = float3(0.0, 1.0, 0.0);
    alt = p.y;
    if (C.planet != 0)
    {
        float3 rel = p - C.center;
        float m = length(rel);
        if (m >= 1e-9) up = rel / m;
        alt = m - C.radius;
    }
}

// Same hash as CaveGpuAtlas.SlotHash.
bool MC_CaveFindKey(int3 key, uint mask, out uint start, out uint count)
{
    start = 0u;
    count = 0u;
    bool found = false;
    uint h = MC_Hash((uint)key.x, MC_Hash((uint)key.y, (uint)key.z, 0x9E3779B9u), 0x85EBCA6Bu) & mask;
    [loop] for (uint i = 0u; i <= mask; i++)
    {
        CaveSlot sl = _CaveSlots[h];
        if (sl.used == 0u) break;
        if (sl.kx == key.x && sl.ky == key.y && sl.kz == key.z)
        {
            start = sl.start;
            count = sl.count;
            found = true;
            break;
        }
        h = (h + 1u) & mask;
    }
    return found;
}

// ---- primitives (CaveNetwork.EvalTunnel / EvalCavern / EvalSky / EvalMouth) ----

// CaveNetwork.SectionEllipse: one section ellipse with an ellipsoidal cap.
float MC_CaveSectionEllipse(float dw, float dv, float da2, float cy, float rw, float rh)
{
    float y = dv - cy;
    float rmn = min(rw, rh), rmx = max(rw, rh);
    float x0 = dw / rw, y0 = y / rh;
    float g = sqrt(x0 * x0 + y0 * y0 + da2 / (rmn * rmn));
    return max((g - 1.0) * rmn, sqrt(dw * dw + y * y + da2) - rmx);
}

// CaveNetwork.EvalTunnel (Task 5b): the section, scaled by the radius at this
// arc length (two noise channels in ONE [loop], so MC_VNoise3 is inlined
// once), over a sediment floor, plus the river groove. rr: the radius.
float MC_CaveEvalTunnel(CavePrim P, float3 q, uint radiusSeed, out float rr)
{
    float3 ab = P.b - P.a;
    float len2 = dot(ab, ab);
    float t = len2 > 1e-12 ? saturate(dot(q - P.a, ab) / len2) : 0.0;
    float3 c = P.a + ab * t;
    precise float s = P.s0 + t * P.len;
    float v1 = 0.0, v2 = 0.0;
    [loop] for (uint o = 0u; o < 2u; o++)
    {
        precise float x = s * (o == 0u ? 0.05555556 : 0.01818182);
        float v = MC_VNoise3(x, o == 0u ? P.n1 : P.n2, o == 0u ? P.n2 : P.n1, radiusSeed + o);
        if (o == 0u) v1 = v; else v2 = v;
    }
    float m = clamp((2.0 * v1 - 1.0) * 1.6, -1.0, 1.0);
    float sm = MC_Smoothstep(0.65, 0.9, v2);
    precise float rb = P.r * (1.0 + P.lake.y * m + P.lake.z * sm);
    float r = max(max(P.floorY, 0.6 * P.r), rb);   // floorY: the walkable minimum radius (Task 5d)
    rr = r;
    float3 d = q - c;
    float dv = dot(d, P.up), dw = dot(d, P.e1);
    float da2 = max(dot(d, d) - dv * dv - dw * dw, 0.0);
    float f = min(MC_CaveSectionEllipse(dw, dv, da2, P.e2.x * r, P.e2.y * r, P.e2.z * r),
                  MC_CaveSectionEllipse(dw, dv, da2, P.radii.x * r, P.radii.y * r, P.radii.z * r));
    float floorH = P.lake.x * r;
    f = -MC_CaveSmoothMin(-f, -(floorH - dv), min(1.5, 0.4 * r));   // CaveSdf.SmoothMax
    if (P.groove != 0)
    {
        float3 g = c + P.up * (floorH + 0.4);
        f = min(f, length(q - g) - 1.2);
    }
    return f;
}

// CaveNetwork.LakeCentreLocal / LakeCentreWorld: the lake bowl's centre (moved by (s0, len) in great caverns: n2 > 0)
float3 MC_CaveLakeCentreLocal(CavePrim P)
{
    return float3(P.n2 > 0.5 ? P.s0 : 0.0, P.floorY + 0.375 * P.lake.y, P.n2 > 0.5 ? P.len : 0.0);
}

float3 MC_CaveLakeCentreWorld(CavePrim P)
{
    float3 l = MC_CaveLakeCentreLocal(P);
    return P.a + P.e1 * l.x + P.up * l.y + P.e2 * l.z;
}

// CaveNetwork.EvalRift (round 4): a fault rift's wedge - vertical wall, leaning wall meeting it at the top, ends
// closing in above the ledge level, a bottom far down; the max of its half-spaces.
float MC_CaveEvalRift(CavePrim P, float3 l)
{
    float3 sl = P.b - P.a;
    float yL = sl.x, H = sl.y, D = sl.z, w = P.radii.z, rx = P.radii.x;
    float z = l.z * P.r;
    float y = l.y - yL;
    float v = max(-(z + w), z - w);
    float k1 = 0.6 * w / (0.7 * H), k2 = 1.4 * w / (0.3 * H);
    v = max(v, (z - w + y * k1) / sqrt(1.0 + k1 * k1));
    v = max(v, (z - 0.4 * w + (y - 0.7 * H) * k2) / sqrt(1.0 + k2 * k2));
    float kb = (2.0 * w - 6.0) / D;
    v = max(v, (z - w - y * kb) / sqrt(1.0 + kb * kb));
    float ax = abs(l.x) - rx;
    v = max(v, max((ax + y * 0.25) / sqrt(1.0 + 0.25 * 0.25), (ax - y * 0.35) / sqrt(1.0 + 0.35 * 0.35)));
    v = max(v, P.floorY - l.y);
    return max(v, length(l) - 1.1 * max(rx, max(P.radii.y, w)));
}

float MC_CaveEvalCavern(CavePrim P, float3 q)
{
    float3 d = q - P.a;
    float3 l = float3(dot(d, P.e1), dot(d, P.up), dot(d, P.e2));
    if (P.n2 > 1.5) return max(MC_CaveEvalRift(P, l), -45.0);   // round 4: a fault rift (CaveNetwork.EvalCavern)
    // Task 5d (CaveNetwork.CavernShape): between an ellipse and a squircle in
    // plan, flat floor, slab ceiling at b - a (x)
    float3 r = P.radii;
    float ux = l.x / r.x, uy = l.y / r.y, uz = l.z / r.z;
    float a2 = ux * ux, c2 = uz * uz;
    float g2 = sqrt(a2 + c2), g4 = sqrt(sqrt(a2 * a2 + c2 * c2));
    float gh = 0.5 * (g2 + g4);
    float G = sqrt(gh * gh + uy * uy);
    // first-order distance (G - 1) / |grad G| (CaveNetwork.CavernShape)
    float g2s = max(g2, 1e-6), g4s = max(g4, 1e-6), g43 = g4s * g4s * g4s;
    float dux = 0.5 * (ux / g2s + ux * a2 / g43), duz = 0.5 * (uz / g2s + uz * c2 / g43);
    float gx = gh * dux / r.x, gy = uy / r.y, gz = gh * duz / r.z;
    float grad = sqrt(gx * gx + gy * gy + gz * gz) / max(G, 1e-6);
    float shape = max((G - 1.0) / max(grad, 1e-6), length(l) - 1.1 * max(r.x, max(r.y, r.z)));
    float3 sl = P.b - P.a;   // (slab ceiling, floor slopes along e1, e2): Task 8B tilted floors
    float flo = P.floorY + sl.y * l.x + sl.z * l.z;
    float v = max(max(shape, (flo - l.y) / sqrt(1.0 + sl.y * sl.y + sl.z * sl.z)), l.y - sl.x);
    if (P.lake.y > 0.0)
        v = MC_CaveSmoothMin(v, max(MC_CaveEllipsoid(l - MC_CaveLakeCentreLocal(P), P.lake), l.y - (P.floorY + 0.3 * P.radii.y)), 1.5);   // smooth lake rim; the bowl only below the floor (CaveNetwork.EvalCavern)
    return max(v, -45.0);   // Task 7C: clamped at -kCavernRxzMax (great caverns), as CaveNetwork.EvalCavern
}

// CaveNetwork.EvalSolid: a rounded box of added rock.
float MC_CaveEvalSolid(CavePrim P, float3 q)
{
    float3 d = q - P.a;
    float3 l = float3(dot(d, P.e1), dot(d, P.up), dot(d, P.e2));
    float rr = min(P.r, min(P.radii.x, min(P.radii.y, P.radii.z)));
    float3 qb = abs(l) - (P.radii - rr);
    return length(max(qb, 0.0)) + min(max(qb.x, max(qb.y, qb.z)), 0.0) - rr;
}

// CaveNetwork.EvalGour: a gour's lobed rim, from 3 m under its water to its crest (a notch on the downhill side).
float MC_CaveEvalGour(CavePrim P, float3 q)
{
    float3 d = q - P.a;
    float x = dot(d, P.e1), z = dot(d, P.e2) / P.radii.y, y = dot(d, P.up);
    float th = atan2(z, x), rr = sqrt(x * x + z * z);
    float R = P.radii.x * (1.0 + P.r * sin(P.n1 * th + P.n2) + 0.5 * P.r * sin((P.n1 + 3.0) * th + 2.0 * P.n2));
    float ht = P.radii.z * (1.0 + 0.3 * sin(3.0 * th + P.n2));
    float lip = sqrt(1.0 + 2.25 * P.r * P.r * P.n1 * P.n1);
    float px = abs(rr - R) / lip * min(1.0, P.radii.y);
    float t2 = th - P.s0 + 3.14159265;
    float dn = t2 - floor(t2 / 6.28318531) * 6.28318531 - 3.14159265;
    float top = P.len - (P.len + 0.02) * exp(-dn * dn * 16.0);
    float rc = 0.8 * ht, cy = 0.5 * (top - 3.0), hy = 0.5 * (top + 3.0);   // a rounded cross-section (CaveNetwork.EvalGour)
    float dx = px - (ht - rc), dy = abs(y - cy) - (hy - rc);
    return length(max(float2(dx, dy), 0.0)) + min(max(dx, dy), 0.0) - rc;
}

// CaveNetwork.FloorLateral / PathU / StreamU.
float MC_CaveFloorLateral(float psi, float a, float u)
{
    float pathU = 6.0 * sin(0.07 * a + psi) + 2.5 * sin(0.19 * a + 1.7 * psi);
    float streamU = 7.0 * sin(0.05 * a + 2.3 * psi) + 1.5 * sin(0.23 * a + 0.7 * psi);
    float d = u - pathU;
    float side = d < 0.0 ? 1.6 * sin(0.11 * a + 3.1 * psi) : 1.6 * sin(0.13 * a + 4.3 * psi) + 0.4;
    float xx = saturate((abs(d) - 3.0) / 6.0), w = xx * xx * (3.0 - 2.0 * xx);
    float n = 0.22 * sin(0.9 * a + 5.3 * psi) * sin(0.8 * u + 1.1 * psi) + 0.12 * sin(1.7 * a - 2.9 * psi + 1.3 * u);
    float ds = u - streamU;
    return side * w + n * (0.4 + 0.6 * w) - 0.35 * exp(-ds * ds * 0.5);
}

// CaveNetwork.EvalFloorSeg: rock under a stretch of the floor height field (divided by its slope bound 2.2).
float MC_CaveEvalFloorSeg(CavePrim P, float3 q)
{
    float3 d = q - P.a;
    float la = dot(d, P.e1), u = dot(d, P.e2), y = dot(d, P.up);
    float L = P.radii.x, drop = P.radii.y;
    float lac = clamp(la, 0.0, L);
    float F = -drop * lac / L + MC_CaveFloorLateral(P.n2, P.s0 + lac, u);
    float v = (y - F) / 2.2;
    float box = max(max(-la, la - L), max(abs(u) - P.radii.z, -(drop + 8.0) - y));
    return max(v, box);
}

// CaveNetwork.EvalRock: any added rock.
float MC_CaveEvalRock(CavePrim P, float3 q, float detail)
{
    if (P.kind == MC_CAVE_GOUR) return MC_CaveEvalGour(P, q);
    if (P.kind == MC_CAVE_FLOORSEG) return MC_CaveEvalFloorSeg(P, q);
    return MC_CaveEvalSolid(P, q) - P.n1 * detail;
}

float MC_CaveEvalSky(CavePrim P, float3 q)
{
    float3 d = q - P.a;
    float y = dot(d, P.up);
    float radial = length(d - P.up * y);
    return MC_CaveCylinder(radial, y, 0.0, P.y1, P.r);
}

// CaveNetwork.EvalBasin: open air above the cut surface (bed inside the rim,
// 30-degree bank outside it, out to rhoMax = len), up to y1; a 1-Lipschitz
// bound.
float MC_CaveEvalBasin(CavePrim P, float3 q, out float rho)
{
    float3 d = q - P.a;
    float x = dot(d, P.e1), y = dot(d, P.up), z = dot(d, P.e2);
    float ux = x / P.radii.x, uz = z / P.radii.z;
    float3 ph = P.b - P.a;   // (lobe phase 2, lobe phase 3, shore height): Task 5c
    float th = atan2(uz, ux);
    float L = 1.0 + P.lake.y * cos(2.0 * th + ph.x) + P.lake.z * cos(3.0 * th + ph.y) + 0.03 * cos(5.0 * th + ph.x + ph.y);
    rho = sqrt(ux * ux + uz * uz) / L;
    float ts = saturate((rho - 1.0) * (1.0 / 0.8));
    float fa = (float)P.groove * 0.0174532924;   // the fall direction (degrees, basin frame): review I3
    float bx = ux - P.lake.x * cos(fa), bz = uz - P.lake.x * sin(fa);
    float rhoB = sqrt(bx * bx + bz * bz);   // no lobes (CaveNetwork.EvalBasin)
    float tb = saturate((rhoB - P.floorY) / (1.0 - P.floorY));
    float tc = saturate((rho * 0.85 - P.floorY) / (1.0 - P.floorY));
    float bed = -P.radii.y * min(1.0 - tb * tb * tb * (tb * (tb * 6.0 - 15.0) + 10.0), 1.0 - tc * tc * tc * (tc * (tc * 6.0 - 15.0) + 10.0))
              + ph.z * ts * ts;
    float v = max(bed - y, y - P.y1) * P.s0;
    float outside = max((rho - P.len) * P.n1, sqrt(x * x + z * z) - P.len * P.n2);
    return max(v, outside);
}

// CaveNetwork.EvalChannel (water Task 13): a river segment's cut. a / b = the bed at the ends, radii.x / .z the
// half widths, lake.x / .z the depths, lake.y the bank slope (m per m), y1 the column top, floorY the bank profile's width,
// len its end plus the band (in half widths).
float MC_CaveEvalChannel(CavePrim P, float3 q)
{
    float3 ab = P.b - P.a, d = q - P.a;
    float3 abH = ab - P.up * dot(ab, P.up), dH = d - P.up * dot(d, P.up);
    float l2 = dot(abH, abH);
    float t = l2 > 1e-12 ? saturate(dot(dH, abH) / l2) : 0.0;
    float3 lat = d - ab * t;
    float y = dot(lat, P.up);
    float3 latH = lat - P.up * y;
    float r = length(latH);
    float hw = P.radii.x + (P.radii.z - P.radii.x) * t;
    float dep = P.lake.x + (P.lake.z - P.lake.x) * t;
    float rho = r / hw;
    float u = saturate(rho / P.floorY);
    float cut = dep * (u * u * u * (u * (u * 6.0 - 15.0) + 10.0)) + P.lake.y * max(0.0, r - P.floorY * hw);
    float v = max(cut - y, y - (cut + P.y1)) * P.s0;   // the column rides on the cut surface
    return max(v, r - hw * P.len);
}

// CaveNetwork.EvalMouth: a tapered flat-floored capsule (radius r at a ->
// y1 at b) at the point warped by a share of the warp running n1 at a -> n2
// at b (by the unwarped point's projection). rr: the radius there (the crown
// gate's), arc: the arc length from the mouth.
float MC_CaveEvalMouth(CavePrim P, float3 pr, float3 q, float detail, out float rr, out float arc)
{
    float3 ab = P.b - P.a;
    float len2 = dot(ab, ab);
    float t0 = len2 > 1e-12 ? saturate(dot(pr - P.a, ab) / len2) : 0.0;
    float share = P.n1 + (P.n2 - P.n1) * t0;
    precise float3 qm = pr + (q - pr) * share;   // the CPU rounds twice: no mad
    float t = len2 > 1e-12 ? saturate(dot(qm - P.a, ab) / len2) : 0.0;
    float3 c = P.a + ab * t;
    // precise: no mad, as the CPU rounds (arc feeds a 6 m smoothstep times
    // gateLift, ~15 per m; rr moves the crown point)
    precise float rrp = P.r + (P.y1 - P.r) * t;
    precise float arcp = P.s0 + t * P.len;
    rr = rrp;
    arc = arcp;
    float3 d = qm - c;
    float dv = dot(d, P.up);
    float f;
    if (P.lake.y > 1.0)
    {
        // a grotto's opening (Task 5c): a wide ellipse (rr * wf by rr) over the flat floor
        float dw = dot(d, P.e1);
        float da2 = max(dot(d, d) - dv * dv - dw * dw, 0.0);
        f = max(MC_CaveSectionEllipse(dw, dv, da2, 0.0, rr * P.lake.y, rr), -(0.6 * rr) - dv);
    }
    else f = max(length(d) - rr, -(0.6 * rr) - dv);   // CaveSdf.FlatCapsule
    // cut at the cliff face plane, in the unwarped point (CaveNetwork.EvalMouth)
    if (P.radii.y > 0.0) f = max(f, dot(pr - P.a, P.e2) + P.radii.x - detail);   // the plane ignores the wall detail
    return f;
}

// Tunnels, caverns and skylights (basins and mouths are taken separately).
float MC_CaveEval(CavePrim P, float3 q, uint radiusSeed)
{
    float v;
    float rr;
    [branch] if (P.kind == MC_CAVE_TUNNEL) v = MC_CaveEvalTunnel(P, q, radiusSeed, rr);
    else if (P.kind == MC_CAVE_CAVERN || P.kind == MC_CAVE_GROTTO) v = MC_CaveEvalCavern(P, q);
    else v = MC_CaveEvalSky(P, q);
    return v;
}

// CaveNetwork.LowerBound: from the unwarped point, valid for any warped q.
float MC_CaveLowerBound(CavePrim P, float3 p, float warpBound, float basinWarp)
{
    float lo;
    if (P.kind == MC_CAVE_TUNNEL) lo = MC_CaveCapsule(p, P.a, P.b, P.y1) - warpBound;
    else if (P.kind == MC_CAVE_GROUP) lo = MC_CAVE_FAR;
    else if (P.kind == MC_CAVE_MOUTH) lo = MC_CaveCapsule(p, P.a, P.b, max(P.r, P.y1) * max(1.0, P.lake.y)) - warpBound;
    else if (P.kind == MC_CAVE_SKY) lo = MC_CaveEvalSky(P, p) - warpBound;
    else if (P.kind == MC_CAVE_BASIN) { float rb; lo = MC_CaveEvalBasin(P, p, rb) - basinWarp * warpBound - P.r; }
    else if (P.kind == MC_CAVE_CHANNEL) lo = MC_CaveEvalChannel(P, p);
    else if (P.kind == MC_CAVE_SOLID) lo = MC_CaveEvalSolid(P, p) - warpBound;
    else if (P.kind == MC_CAVE_GOUR) lo = MC_CaveEvalGour(P, p) - warpBound;
    else if (P.kind == MC_CAVE_FLOORSEG) lo = MC_CaveEvalFloorSeg(P, p) - warpBound;
    else if (P.kind == MC_CAVE_CAVERNIC) lo = MC_CaveCavernicOuter(P, p);
    else if (P.n2 > 1.5) { float3 d = p - P.a; lo = MC_CaveEvalRift(P, float3(dot(d, P.e1), dot(d, P.up), dot(d, P.e2))) - warpBound; }   // a rift: its wedge (CaveNetwork.LowerBound)
    else
    {
        lo = (length(p - P.a) - warpBound) - 1.1 * max(P.radii.x, max(P.radii.y, P.radii.z));
        if (P.lake.y > 0.0)
        {
            float3 lc = MC_CaveLakeCentreWorld(P);
            lo = min(lo, (length(p - lc) - warpBound) - max(P.lake.x, max(P.lake.y, P.lake.z))) - 0.375;
        }
    }
    return lo;
}

// CaveNetwork.LowerBoundAt (main primitives, at the warped point).
float MC_CaveLowerBoundAt(CavePrim P, float3 q)
{
    if (P.kind == MC_CAVE_TUNNEL) return MC_CaveCapsule(q, P.a, P.b, P.y1);
    if (P.kind >= MC_CAVE_SOLID) return MC_CaveEvalRock(P, q, 0.0) - (P.kind == MC_CAVE_SOLID ? P.n1 * 2.5 : 0.0);
    if (P.kind == MC_CAVE_CAVERN && P.n2 > 1.5) { float3 d = q - P.a; return MC_CaveEvalRift(P, float3(dot(d, P.e1), dot(d, P.up), dot(d, P.e2))); }
    float lo = length(q - P.a) - 1.1 * max(P.radii.x, max(P.radii.y, P.radii.z));
    if (P.lake.y > 0.0) lo = min(lo, length(q - MC_CaveLakeCentreWorld(P)) - max(P.lake.x, max(P.lake.y, P.lake.z))) - 0.375;
    return lo;
}

// Warp (3 axes) and the detail fBm in ONE loop, so MC_CaveFbmSplit is
// inlined once. Iteration 3 needs the warped point, built after 0..2. pr is
// key-relative; nb the key's first noise channel. dn: the raw detail fBm in
// [-1, 1] (0 when neither the walls nor a basin bed use it).
void MC_CaveWarpDetail(float3 pr, float3 up, float fw, CaveParams C, uint nb, out float3 q, out float dn)
{
    float3 w = float3(0.0, 0.0, 0.0);
    q = pr;
    dn = 0.0;
    [loop] for (uint j = 0u; j < 4u; j++)
    {
        if (j == 3u)
        {
            if (C.warpAmp > 0.0)
            {
                float3 wv = w * C.warpAmp;
                precise float3 qw = pr + wv - up * dot(wv, up);
                q = qw;
            }
            if (C.wallDetailAmp <= 0.0 && C.basinNoise == 0) break;
        }
        else if (C.warpAmp <= 0.0) continue;

        float v = MC_CaveFbmSplit(nb + (j == 3u ? 6u : 2u * j), j == 3u ? 3 : 2, j == 3u ? q : pr,
                                  j == 3u ? C.detailSeed : C.warpSeed + 17u * j, fw, j == 3u ? 0.3 : C.warpGain, j == 3u ? 1 : -1);
        if (j == 0u) w.x = v;
        else if (j == 1u) w.y = v;
        else if (j == 2u) w.z = v;
        else dn = v;
    }
}

// CaveNetwork.WallDetail (Task 5d): lumps and scallops plus bedding ledges
// (a sawtooth on the altitude, phase tilted by the lumps).
// CaveNetwork.RockUnit / RockFeature / RockBlocks (2026-12-18).
float3 MC_CaveRockUnit(uint h)
{
    return float3((float)(h & 1023u), (float)((h >> 10) & 1023u), (float)((h >> 20) & 1023u)) * (1.0 / 1023.0);
}

float3 MC_CaveRockFeature(int3 k, int3 c, float3 f, uint seed)
{
    uint h = MC_Hash((uint)(k.x + c.x), (uint)(k.y + c.y + (k.z + c.z) * 157), seed);
    float3 j = MC_CaveRockUnit(h);
    precise float3 r = (float3)c + 0.5 + 0.7 * (j - 0.5) - f;
    return r;
}

float MC_CaveRockBlocks(CaveParams C, float3 q, int3 key)
{
    float hc = 0.5 * C.cellSize;
    precise float3 l = (q + hc) * C.rockInv;
    float3 fl = floor(l);
    float3 f = l - fl;
    int3 k = key * C.rockN + (int3)fl;

    float best = 1e9;
    int3 n = int3(0, 0, 0);
    float3 mr = float3(0.0, 0.0, 0.0);
    [loop] for (int i = 0; i < 27; i++)
    {
        int3 c = int3(i % 3 - 1, (i / 3) % 3 - 1, i / 9 - 1);
        float3 r = MC_CaveRockFeature(k, c, f, C.rockSeed);
        float d2 = r.x * r.x + r.y * r.y + r.z * r.z;
        if (d2 < best) { best = d2; n = c; mr = r; }
    }
    float e = 1e9;
    [loop] for (int i2 = 0; i2 < 27; i2++)
    {
        if (i2 == 13) continue;
        int3 c2 = n + int3(i2 % 3 - 1, (i2 / 3) % 3 - 1, i2 / 9 - 1);
        float3 r2 = MC_CaveRockFeature(k, c2, f, C.rockSeed);
        float3 d = r2 - mr;
        float l2 = dot(d, d);
        if (l2 > 1e-6) e = min(e, dot(0.5 * (mr + r2), d) / sqrt(l2));
    }
    float cr = saturate(e * C.rockCell / C.rockBevel);
    uint h2 = MC_Hash((uint)(k.x + n.x), (uint)(k.y + n.y + (k.z + n.z) * 157), C.rockSeed + 1u);
    float3 g = MC_CaveRockUnit(h2) * 2.0 - 1.0;
    float tilt = clamp(-dot(mr, g), -1.0, 1.0);
    float hv = (float)(h2 >> 30) * (1.0 / 3.0);
    float u = cr * (0.6 + 0.4 * hv + 0.3 * tilt);
    return clamp(u * 1.5384616 - 1.0, -1.0, 1.0);
}

float MC_CaveWallDetail(CaveParams C, float dn, float alt, float3 q, int3 key)
{
    if (C.wallDetailAmp <= 0.0) return 0.0;
    float x = alt * 0.71428573 + 0.3 * dn;
    float t = x - floor(x);
    float st = t < 0.55 ? t * 1.8181819 : (1.0 - t) * 2.2222223;
    float n = 0.85 * dn + 0.15 * (2.0 * st - 1.0);
    if (C.rockBlocks > 0.0) n = (1.0 - C.rockBlocks) * n + C.rockBlocks * MC_CaveRockBlocks(C, q, key);
    return C.wallDetailAmp * n;
}

// ---- speleothems (Task 6): CaveNetwork.FormationAt / Spike / Formations ----

float MC_CaveU01(uint h) { return (float)(h >> 8) * (1.0 / 16777216.0); }

float MC_CaveSpike(float dx, float dz, float y, float y0, float L, float rb, bool down, float tipR)
{
    float s = saturate((down ? y0 - y : y - y0) / L);
    float u = 1.0 - s;
    float r = max(rb * u * (0.6 + 0.4 * u), min(tipR, rb));
    float k = 1.4 * rb / L;
    float v = (sqrt(dx * dx + dz * dz) - r) / sqrt(1.0 + k * k);
    return down ? max(v, max(y0 - L - y, y - y0)) : max(v, max(y0 - y, y - y0 - L));
}

// The 3 x 3 speleothem cells round the point in the host cavern's plan, in
// ONE [loop] (one inlined copy of the formation code).
float MC_CaveFormations(CavePrim P, float3 q, float dn, float fw, CaveParams C)
{
    if (C.speleoDensity <= 0.0 && C.pBoulder <= 0.0) return MC_CAVE_FAR;
    float3 d = q - P.a;
    float x = dot(d, P.e1), y = dot(d, P.up), z = dot(d, P.e2);
    float cs = C.speleoCell;
    float inv = 1.0 / cs;
    int cx = (int)floor(x * inv), cz = (int)floor(z * inv);
    float best = MC_CAVE_FAR, embed = C.wallDetailAmp + 1.5, tipR = max(0.35, 0.75 * fw);
    bool bareAll = P.n1 >= 1024.0;   // no stalagmites or boulders (CaveNetwork.FloorSafeSeed)
    uint s0 = C.detailSeed ^ (uint)(bareAll ? P.n1 - 1024.0 : P.n1);
    uint4 bareList = uint4((uint)P.s0, (uint)P.len, (uint)P.r, (uint)P.y1);   // CaveNetwork.BareCell: two 12-bit cell codes each
    float3 r = P.radii;
    float ceil = P.b.x - P.a.x;
    [loop] for (int k = 0; k < 9; k++)
    {
        int ix = cx + k % 3 - 1, iz = cz + k / 3 - 1;
        uint h = MC_Hash((uint)ix, (uint)iz, s0);
        uint code = (uint)(1 + (ix + 31) + 63 * (iz + 31));
        bool bare = bareAll || any((bareList & 4095u) == code) || any((bareList >> 12) == code);
        uint h2 = MC_Hash(h, 1u, s0);   // two hashes per cell, sliced (CaveNetwork.FormationAt)
        float fx = ((float)ix + 0.2 + 0.6 * ((float)(h & 1023u) * 0.0009765625)) * cs;
        float fz = ((float)iz + 0.2 + 0.6 * ((float)((h >> 10) & 1023u) * 0.0009765625)) * cs;
        if (abs(fz) < 3.5 || fx * fx + fz * fz < 36.0) continue;
        float ux = fx / r.x, uz = fz / r.z, a2 = ux * ux, c2 = uz * uz;
        float gh = 0.5 * (sqrt(a2 + c2) + sqrt(sqrt(a2 * a2 + c2 * c2)));
        if (gh >= 0.92) continue;
        if (P.lake.y > 0.0)
        {
            float lx = fx / P.lake.x, lz = fz / P.lake.z;
            if (lx * lx + lz * lz < 1.44) continue;
        }
        float top = min(r.y * sqrt(1.0 - gh * gh), ceil), flo = P.floorY + (P.b.y - P.a.y) * fx + (P.b.z - P.a.z) * fz;   // Task 8B: tilted floor
        float H = top - flo;
        if (H < 4.0) continue;
        float u3 = (float)(h >> 20) * 0.00024414062;
        float xc = fz * 0.11111111 + 0.37;
        float crack = 1.0 - saturate(abs(xc - floor(xc) - 0.5) * 4.0);
        float pres = min(0.9, C.speleoDensity * (0.6 + 1.2 * crack) * (P.kind == MC_CAVE_GROTTO ? 1.8 : 1.0));
        float dx = x - fx, dz = z - fz;
        if (u3 >= pres)
        {
            // Task 8B: a breakdown block sunk into the floor, or a slab hanging from the ceiling (CaveNetwork.FormationAt)
            if (u3 - pres >= C.pBoulder) continue;
            bool slab = ((h2 >> 20) & 3u) == 0u;
            if (bare && !slab) continue;
            float rB = 2.5 + 2.0 * ((float)(h2 & 1023u) * 0.0009765625);   // feedback C3: larger blocks
            if (fw > 0.0) rB *= saturate((rB - 1.5 * fw) / (1.5 * fw));
            if (rB <= 0.0) continue;
            float a1 = (float)((h2 >> 10) & 31u) * 0.032258064, a2 = (float)((h2 >> 15) & 31u) * 0.032258064;
            float yaw = (float)((h2 >> 22) & 1023u) * 0.0030709952;
            float cyaw = cos(yaw), syaw = sin(yaw);
            float hx = 0.9 * rB, hz = rB * (0.5 + 0.4 * a1), hy, cy;
            if (slab)
            {
                float embedS = C.wallDetailAmp + 1.5;
                float drop = min(0.6 + 1.6 * a2, H - 3.2);
                if (drop < 0.3) continue;
                hy = 0.5 * (embedS + drop);
                cy = top + embedS - hy;
            }
            else
            {
                hy = rB * (0.35 + 0.35 * a2);
                cy = flo - C.wallDetailAmp - 0.5 + 0.9 * hy;
            }
            float bx = dx * cyaw + dz * syaw, bz = dz * cyaw - dx * syaw;
            float rr = 0.35 * min(hx, min(hy, hz));
            float3 qb = abs(float3(bx, y - cy, bz)) - (float3(hx, hy, hz) - rr);
            best = min(best, length(max(qb, 0.0)) + min(max(qb.x, max(qb.y, qb.z)), 0.0) - rr);
            continue;
        }
        float Lt = max(1.5, (0.15 + 0.45 * ((float)(h2 & 1023u) * 0.0009765625)) * H);
        float rb = min(0.4 * cs, 0.12 * Lt + 0.5);
        bool mite = !bare && (float)((h2 >> 10) & 1023u) * 0.0009765625 < C.pStalagmite;
        float Lm = mite ? (0.1 + 0.3 * ((float)(h2 >> 20) * 0.00024414062)) * H : 0.0;
        if (mite && Lt + Lm >= H - 1.0) { Lt = 0.6 * H; Lm = 0.5 * H; }
        if (fw > 0.0)
        {
            float w = saturate((rb - 1.5 * fw) / (1.5 * fw));   // retract, never thin (CaveNetwork.FormationAt)
            if (w <= 0.0) continue;
            Lt *= w;
            Lm *= w;
        }
        best = min(best, MC_CaveSpike(dx, dz, y, top + embed, Lt + embed, rb, true, tipR));
        if (mite) best = min(best, MC_CaveSpike(dx, dz, y, flo - C.wallDetailAmp - 0.5, Lm + C.wallDetailAmp + 0.5, 1.1 * rb, false, tipR));
    }
    return best;
}

// ---- the carve ----
//
// Split around the base evaluation (see the header): MC_CavePrepare does
// everything that does not need dBase -- the key lookup, the warp, the wall
// detail and the primitive loop -- and MC_CaveCarve the few scalar steps
// that do. Every skip CarveWith makes depends on thr = min(dBase + k, airCap)
// <= airCap and on liftMain >= 0, so testing against airCap with no lift
// here skips a SUBSET of what the CPU skips; and a term the CPU skipped is
// >= thr, which leaves SmoothMin(dBase, air, k) == dBase either way. The
// result is the CPU's, term for term.

struct MCCavePre
{
    bool active;     // false: the result is dBase, bit for bit
    bool needCrown;  // a cliff mouth may reach: the uncarved density at crownPos is needed
    bool inBand;
    float3 crownPos;
    float sSky, sMain, sMouth, sBasin, sGrotto, detail;
    float sForm;     // Task 6: speleothems and boulders (a solid distance bound), MC_CAVE_FAR if none
    float sSolid;    // round 4: added rock (dams, ledges, islands), MC_CAVE_FAR if none
    float twilight;  // Task 7A: CaveLight's twilight near openings
};

// Task 7A (CaveLight.cs): side values of the last EvaluateWorldDensity, for
// the mesher's sky visibility (vertex colour G). Only MC_VertexColor reads
// them; other kernels never do, so the compiler drops the writes there.
static float g_MCCaveDepth = -1e4;
static float g_MCCaveTwilight = 0.0;

float MC_CaveSkyVisibility(float depth, float twilight)
{
    return max(1.0 - MC_Smoothstep(1.0, 6.0, depth), twilight);
}

MCCavePre MC_CavePrepare(float3 p, float fw)
{
    MCCavePre c;
    c.active = false;
    c.needCrown = false;
    c.inBand = false;
    c.crownPos = p;
    c.sSky = MC_CAVE_FAR;
    c.sMain = MC_CAVE_FAR;
    c.sMouth = MC_CAVE_FAR;
    c.sBasin = MC_CAVE_FAR;
    c.sGrotto = MC_CAVE_FAR;
    c.sForm = MC_CAVE_FAR;
    c.sSolid = MC_CAVE_FAR;
    c.detail = 0.0;
    c.twilight = 0.0;

    CaveParams C = _CaveBuf[0];
    if (C.enabled == 0) return c;

    // World-space frame, only to find the key (as CaveNetwork.NeighbourhoodKey).
    float3 up;
    float alt;
    MC_CaveUpAlt(p, C, up, alt);
    if (alt < C.bandLo || alt > C.skyHi) return c;

    int3 key = (int3)floor((p + up * (C.shellAlt - alt)) * C.invCell);
    uint start, count;
    if (!MC_CaveFindKey(key, C.slotMask, start, count)) return c;

    // Everything below is key-relative. O is exact for integer cellSize; pr
    // is one correctly rounded subtraction, as on the CPU (exact whenever
    // |p| >= |O|, e.g. everywhere on the planet).
    precise float3 O = ((float3)key + 0.5) * C.cellSize;
    precise float3 pr = p - O;
    uint nb = (start >> 4) * MC_CAVE_CHANS;
    if (C.planet != 0)
    {
        // up and altitude from the key's frame: v = (O - centre) + pr, and
        // alt = (|O - centre|^2 - R^2 + 2 (O - centre).pr + |pr|^2) / (|v| + R),
        // whose large terms were formed in double on the CPU (mm -> ~1e-5 m).
        CaveNoise f = _CaveNoise[nb + 9u];
        float3 oc = float3(f.fx, f.fy, f.fz);
        float3 v = oc + pr;
        float m = length(v);
        if (m >= 1e-9) up = v / m;
        alt = (f.k + 2.0 * dot(oc, pr) + dot(pr, pr)) / (m + C.radius);
    }
    bool inBand = alt <= C.bandHi;
    if (!inBand && C.hasSky == 0) return c;

    // Pass 1, unwarped: can anything reach below airCap? (exact skip)
    bool any = false;
    [loop] for (uint i = 0u; i < count; i++)
    {
        CavePrim P = _CavePrims[_CaveItems[start + i]];
        if (!inBand && P.kind < MC_CAVE_SKY) continue;
        if (P.kind == MC_CAVE_GROUP)
        {
            // a far edge: skip its members in one test (Task 5b)
            if (MC_CaveCapsule(pr, P.a, P.b, P.r) - C.warpBound - C.wallDetailAmp >= C.airCap) i += (uint)P.groove;
            continue;
        }
        if (MC_CaveLowerBound(P, pr, C.warpBound, C.basinWarp) - C.wallDetailAmp < C.airCap) { any = true; break; }
    }
    if (!any) return c;

    // Pass 2, warped.
    float3 q;
    float dn;
    MC_CaveWarpDetail(pr, up, fw, C, nb, q, dn);
    float detail = MC_CaveWallDetail(C, dn, alt, q, key);
    precise float3 qb = pr + (q - pr) * C.basinWarp;   // the CPU rounds twice: no mad
    float sMain = MC_CAVE_FAR, sMouth = MC_CAVE_FAR, mouthR = 0.0, sSky = MC_CAVE_FAR, sBasin = MC_CAVE_FAR, sGrotto = MC_CAVE_FAR;
    float hostV = MC_CAVE_FAR, anyV = MC_CAVE_FAR, sCav = MC_CAVE_FAR, sTun = MC_CAVE_FAR;   // Task 6: the main cavern hosting speleothems; any cavern's air
    float twilight = 0.0, sSkyLight = MC_CAVE_FAR;   // Task 7A
    float sSolidAcc = MC_CAVE_FAR;
    uint host = 0xFFFFFFFFu;
    [loop] for (uint k = 0u; k < count; k++)
    {
        CavePrim P = _CavePrims[_CaveItems[start + k]];
        if (P.kind == MC_CAVE_CAVERNIC) { sBasin = min(sBasin, MC_CaveEvalCavernic(P, pr, fw)); continue; }   // CaveNetwork.CarveWith: open, unwarped, a plain min
        if (P.kind >= MC_CAVE_SOLID) { if (inBand) sSolidAcc = min(sSolidAcc, MC_CaveEvalRock(P, q, detail)); continue; }   // added rock (CaveNetwork.EvalRock)
        if (P.kind == MC_CAVE_SKY) { float vs = MC_CaveEvalSky(P, q); sSky = min(sSky, vs); sSkyLight = min(sSkyLight, vs); continue; }
        if (P.kind == MC_CAVE_CHANNEL) { sBasin = min(sBasin, MC_CaveEvalChannel(P, pr)); continue; }
        if (P.kind == MC_CAVE_BASIN)
        {
            float rb;
            float vb = MC_CaveEvalBasin(P, qb, rb);
            sBasin = min(sBasin, vb + P.r * dn * (1.0 - MC_Smoothstep(0.85, 1.0, rb)));   // bed noise inside the rim only
            continue;
        }
        if (P.kind == MC_CAVE_MOUTH)
        {
            // crown-gated (sMouth), and open (g = 1) on the mouth stretch, as CaveNetwork.CarveWith
            float rr, arc;
            float v = MC_CaveEvalMouth(P, pr, q, detail, rr, arc);
            if (v < sMouth) { sMouth = v; mouthR = rr; }
            if (P.lake.x > 0.0) sSky = min(sSky, v + MC_Smoothstep(P.lake.x, P.lake.x + MC_CAVE_MOUTH_FADE, arc) * C.gateLift);
            if (v < 2.0) twilight = max(twilight, 1.0 - MC_Smoothstep(4.0, 35.0, arc));
            continue;
        }
        bool grotto = P.kind == MC_CAVE_GROTTO;
        if (!grotto && !inBand) continue;
        if (P.kind == MC_CAVE_GROUP)
        {
            if (MC_CaveCapsule(q, P.a, P.b, P.r) + min(detail, 0.0) >= C.airCap + 1.5) k += (uint)P.groove;
            continue;
        }
        // cheap bound first (saves the tunnel radius noise); a tunnel's
        // detail is scaled by <= 1, hence min(detail, 0); main terms skip at
        // airCap + the cavern/tunnel blend (as the CPU), grotto caverns at airCap
        if (MC_CaveLowerBoundAt(P, q) + (grotto ? detail : min(detail, 0.0)) >= C.airCap + (grotto ? 0.0 : 1.5)) continue;
        if (P.kind == MC_CAVE_TUNNEL)
        {
            float rr;
            float v = MC_CaveEvalTunnel(P, q, C.radiusSeed, rr);
            sTun = min(sTun, v + detail * (min(1.0, rr * 0.16666667) - 1.0));
        }
        else
        {
            // caverns and grotto caverns share ONE inlined MC_CaveEvalCavern
            float vc = MC_CaveEvalCavern(P, q);
            if (grotto) sGrotto = min(sGrotto, vc); else sCav = min(sCav, vc);
            anyV = min(anyV, vc);
            if (vc < hostV && (grotto || P.n2 == 0.0)) { hostV = vc; host = k; }   // lobes (n2 = 1) never host
        }
    }

    sMain = MC_CaveSmoothMin(sCav, sTun, 1.5);   // caverns and tunnels join smoothly (CaveNetwork.CarveWith)
    c.twilight = max(twilight, 1.0 - MC_Smoothstep(0.0, 20.0, sSkyLight));
    c.sSolid = sSolidAcc;
    c.active = true;
    c.inBand = inBand;
    c.sSky = sSky;
    c.sMain = sMain;
    c.sMouth = sMouth;
    c.sBasin = sBasin;
    c.sGrotto = sGrotto;
    if (host != 0xFFFFFFFFu && min(anyV, sMain) + detail < 0.0)
        c.sForm = MC_CaveFormations(_CavePrims[_CaveItems[start + host]], q, dn, fw, C);
    c.detail = detail;
    if (sMouth + detail < C.airCap)
    {
        // Crown gate point: rock above the mouth tunnel's crown (roofMin
        // unscaled, as on the CPU). World space: the base field takes world positions.
        // precise: the CPU rounds up * h and p + that separately, and the
        // narrow crown gate amplifies a base difference ~20x.
        c.needCrown = true;
        precise float3 cp = p + up * (mouthR + C.roofMin);
        c.crownPos = cp;
    }
    return c;
}

// CaveNetwork.Carve / CarveWith from dBase on. crown: the uncarved density
// at c.crownPos (only read when c.needCrown).
float MC_CaveCarve(float dBase, float roofScale, float crown, MCCavePre c)
{
    if (!c.active) return dBase;
    CaveParams C = _CaveBuf[0];
    float k = C.carveBlend;
    float thr = min(dBase + k, C.airCap);
    if (thr <= C.lbAll) return dBase;

    float gLo = C.roofMin * roofScale, gHi = (C.roofMin + C.roofBand) * roofScale;
    float g = MC_Smoothstep(gLo, gHi, dBase);
    float liftMain = (1.0 - g) * C.gateLift;
    bool needMain = c.inBand && C.lbMain - C.wallDetailAmp + liftMain < thr;

    float air = c.sSky + c.detail;                               // skylights: g = 1
    if (needMain) air = min(air, c.sMain + c.detail + liftMain);
    if (C.lbMain - C.wallDetailAmp + liftMain < thr) air = min(air, c.sGrotto + c.detail + liftMain);   // grotto caverns (Task 5c)
    if (c.needCrown && c.sMouth + c.detail < thr)
    {
        float gR = MC_Smoothstep(gLo, gHi, crown);
        air = min(air, c.sMouth + c.detail + (1.0 - gR) * C.gateLift);
    }
    float d = air < C.airCap ? MC_CaveSmoothMin(dBase, air, k) : dBase;
    // lake basins (g = 1): a plain min, as CaveNetwork.CarveWith
    if (c.sBasin < C.airCap) d = min(d, c.sBasin);
    if (c.sForm < MC_CAVE_FAR) d = -MC_CaveSmoothMin(-d, c.sForm, 0.6);   // Task 6: SmoothMax(d, -formations, 0.6)
    if (c.sSolid < 0.4) d = -MC_CaveSmoothMin(-d, c.sSolid, 0.4);          // round 4: SmoothMax(d, -solids, 0.4) (CaveNetwork.CarveWith)
    return d;
}

// CaveNetwork.AirSdf: the ungated union of the air primitives (warp, wall
// detail and basin bed noise included), clipped to airCap. Not used by the
// terrain kernels.
float MC_CaveAirSdf(float3 p, float fw)
{
    CaveParams C = _CaveBuf[0];
    if (C.enabled == 0) return 1e4;
    float3 up;
    float alt;
    MC_CaveUpAlt(p, C, up, alt);
    if (alt < C.bandLo || alt > C.skyHi) return C.airCap;
    bool inBand = alt <= C.bandHi;
    if (!inBand && C.hasSky == 0) return C.airCap;
    int3 key = (int3)floor((p + up * (C.shellAlt - alt)) * C.invCell);
    uint start, count;
    if (!MC_CaveFindKey(key, C.slotMask, start, count)) return C.airCap;
    precise float3 O = ((float3)key + 0.5) * C.cellSize;
    precise float3 pr = p - O;
    uint nb = (start >> 4) * MC_CAVE_CHANS;
    float3 q;
    float dn;
    MC_CaveWarpDetail(pr, up, fw, C, nb, q, dn);
    float detail = MC_CaveWallDetail(C, dn, alt, q, key);
    precise float3 qb = pr + (q - pr) * C.basinWarp;   // the CPU rounds twice: no mad
    float s = MC_CAVE_FAR, sb = MC_CAVE_FAR;
    [loop] for (uint i = 0u; i < count; i++)
    {
        CavePrim P = _CavePrims[_CaveItems[start + i]];
        if (!inBand && P.kind < MC_CAVE_SKY) continue;
        if (P.kind == MC_CAVE_CAVERNIC) { sb = min(sb, MC_CaveEvalCavernic(P, pr, fw)); continue; }
        if (P.kind == MC_CAVE_GROUP || P.kind >= MC_CAVE_SOLID) continue;   // (solids add rock: no air)
        if (P.kind == MC_CAVE_CHANNEL) sb = min(sb, MC_CaveEvalChannel(P, pr));
        else if (P.kind == MC_CAVE_BASIN) { float rb; float vb = MC_CaveEvalBasin(P, qb, rb); sb = min(sb, vb + P.r * dn * (1.0 - MC_Smoothstep(0.85, 1.0, rb))); }
        else if (P.kind == MC_CAVE_MOUTH) { float rr, arc; s = min(s, MC_CaveEvalMouth(P, pr, q, detail, rr, arc)); }
        else if (P.kind == MC_CAVE_TUNNEL) { float rr; float v = MC_CaveEvalTunnel(P, q, C.radiusSeed, rr); s = min(s, v + detail * (min(1.0, rr * 0.16666667) - 1.0)); }
        else s = min(s, MC_CaveEval(P, q, C.radiusSeed));
    }
    float v = s + detail;
    if (sb < MC_CAVE_FAR) v = min(v, sb);
    return min(v, C.airCap);
}

#endif
