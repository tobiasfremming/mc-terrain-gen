// The drawn-leaf record (GPU trees plan 2026-12-23, Task 7d; design docs/research/2026-12-23-fast-many-leaves.md #1):
// ShrubSystem.compute CSLeafCullTree does a tree leaf's / card's per-leaf work ONCE per camera cull (segment frames, the
// merged-crown offset, wind stream / press / flutter, the billboard turn, thinning grow, the volume / mass normal and
// AO) and writes this 64-byte record into a pool (_ShrubDrawn); the list entry (_ShrubPartList) holds its index. Every
// pass of Shrub.shader _SHRUB_TREELEAF + _SHRUB_INSTANCED (Forward, ShadowCaster, DepthOnly, DepthNormals, MotionVectors)
// reads the same record and only places corners (ShrubDrawnVertex): the per-leaf part cannot differ between passes.
//
// Everything is WORLD space (the instance transform is applied in the cull), lengths x the instance scale:
//   a.xyz  base: leaf petiole base / clump-card centre / frond base        a.w  L: blade length / card side / frond length
//   b.x    T (oct snorm16 x2): leaf tip / card up / frond spine            b.y  N (oct): the face normal (after the billboard turn)
//   b.z    the volume / mass normal (oct)                                  b.w  hash16 | ao unorm8 << 16 | far shading unorm8 << 24
//   c.x    f16 s0 (leaf: petiole length; clump card: 2 x bend) | f16 debug (wind response) << 16
//   c.y    the leaf's fold / cup / arch hashes, unorm8 x 3 (bits 0-23)
//   c.z    frond: f16 droop.x | f16 droop.y << 16   c.w  f16 droop.z      (droop = world up x the frond's sag factor)
//   d.x    PREVIOUS frame: f16 (base - base now).x | .y << 16   d.y  f16 .z
//   d.z    previous T (oct)                                    d.w  previous N (oct)
// Motion vectors read the stored previous basis (decided Task 7d: one path for every pass; the cull runs the per-leaf
// chain twice, now and last frame, as the old vertex shader did for MotionVectors). Grow / thinning lengths do not
// depend on the frame, so the previous corner = prev base + prev frame x the same lengths.
#ifndef MC_SHRUB_LEAF_PREP_INCLUDED
#define MC_SHRUB_LEAF_PREP_INCLUDED

struct ShrubDrawnLeaf
{
    uint4 a, b, c, d;
};
#define SHRUB_DRAWN_STRIDE 64   // = ShrubSystem.DrawnLeafStride

// Octahedral snorm16 x2 (the inverse of ShrubCommon.hlsl ShrubOctDecode)
uint ShrubOctEncode(float3 n)
{
    n /= max(abs(n.x) + abs(n.y) + abs(n.z), 1e-20);
    float2 e = n.z >= 0.0 ? n.xy : (1.0 - abs(n.yx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.y >= 0.0 ? 1.0 : -1.0);
    int2 s = (int2)round(clamp(e, -1.0, 1.0) * 32767.0);
    return ((uint)s.x & 0xFFFFu) | ((uint)s.y << 16);
}

uint ShrubPackHalf2(float x, float y) { return (f32tof16(x) & 0xFFFFu) | (f32tof16(y) << 16); }
uint ShrubUnorm8(float x) { return (uint)round(saturate(x) * 255.0); }

#endif
