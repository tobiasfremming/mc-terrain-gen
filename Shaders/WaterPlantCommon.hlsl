// The water plants' shared code (WaterPlant.shader, SeaBed.shader): records, how the water moves the plants, and the light
// left under water. C# side: Scripts/Flora/WaterPlantSystem.cs, SeaLight.cs, SeaSurge.cs. Needs URP Core.hlsl first.
// The water itself is GemsWater; its maps and waves come in with GemsWater.FillGround and SeaSurge.
#ifndef MC_WATER_PLANT_COMMON_INCLUDED
#define MC_WATER_PLANT_COMMON_INCLUDED

#include "Water/Gems/GemsWaves.hlsl"
#include "Water/Gems/GemsStill.hlsl"

// 32 bytes = WaterPlantSystem.Plant; Compute/WaterPlant.compute holds the same.
struct WPPlant { float3 pos; float height; uint up; uint yawSize; uint seed; uint pad; };
// 96 bytes = WaterPlantMeshes.Vertex
struct WPVertex { float3 pos; float at; float3 normal; float phase; float3 side; float flex; float2 uv; float part; float stem; float3 foot; float pad0; float3 axis; float pad1; };

// ---- the pose of a plant: how the water has it this frame, worked out once a frame per plant in sight (CSPose) and read by
// every vertex of every pass. Per frame of time _PoseHow.z words of 16 bytes (first now, then last frame's):
//   0  xy the flow at the foot, zw at the top          (what floats: xyz how the pond moved it, w its slope along x)
//   1  xy how sharply it bends at the foot, zw the top (what floats: x the slope along z)
//   2  xy where a low plant lies over at the surface, z the water's height over its root
//   then per strand (a stem of a tall plant, a forked frond of a low one) a head and _PoseHow.w points along it, on a stem closer
//   together towards the top, where it turns over (SeaStemAt):
//      head   a stem: xy where it lies over, z its share of the plant's height; a frond: x the way it grows, y the way across it, z its length
//      point  xyz from the root, w the direction there (WPOct)
float4 _PoseHow;         // x strands, y 1 = tall: stems, 2 = low: fronds, 0 = neither, z words, w points along a strand
float SeaStemAt(float x) { return x * (1.7 - 0.7 * x); }                       // 0..1 along the points -> along the stem, and back (WaterPlantMeshes.StemAt)
float SeaStemOf(float f) { return (1.7 - sqrt(max(2.89 - 2.8 * f, 0.0))) / 1.4; }

float4 _SeaTime;         // x now, y last frame (s)
float4 _SeaLevels;       // x the sea's flat level, y the pond's, z 1 = there is water (0: no water, plain light)
float4 _SeaPond;         // xy the pond's centre (x, z), zw 1 / its half axes, bank included
float4 _SeaAbsorb, _SeaAbsorbPond;     // rgb what goes of the light per metre down, sea and pond. 0 seen from the air: there GemsWater's surface takes it
float4 _SeaScatter, _SeaScatterPond;   // rgb the colour of the light the water itself gives back

float3 WPOct(uint p)
{
    float2 e = float2(p & 0xFFFFu, p >> 16) / 65535.0 * 2.0 - 1.0;
    float3 n = float3(e.x, 1.0 - abs(e.x) - abs(e.y), e.y);
    if (n.y < 0.0) n.xz = (1.0 - abs(n.zx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.z >= 0.0 ? 1.0 : -1.0);
    return normalize(n);
}

uint WPOctPack(float3 n)
{
    n /= abs(n.x) + abs(n.y) + abs(n.z);
    float2 e = n.xz;
    if (n.y < 0.0) e = (1.0 - abs(n.zx)) * float2(n.x >= 0.0 ? 1.0 : -1.0, n.z >= 0.0 ? 1.0 : -1.0);
    uint2 q = (uint2)round(saturate(e * 0.5 + 0.5) * 65535.0);
    return q.x | (q.y << 16);
}

float WPHash(uint s) { s ^= s >> 16; s *= 0x7feb352du; s ^= s >> 15; s *= 0x846ca68bu; s ^= s >> 16; return (s & 0xFFFFFFu) / 16777216.0; }

// ---- how the water moves (SeaSurge.cs): no wind under water, but a slow surge that rolls through a stand
#define SEA_WAVES 12     // = GEMS_BIG
#define SEA_LONG 9       // from this one on they are GemsWater's three longest waves
float4 _SeaWaveA[SEA_WAVES], _SeaWaveB[SEA_WAVES], _SeaWaveD[SEA_WAVES];                 // the surface's own big waves, as _GemsWaveA, B, D
float4 _SeaWaveAPrev[SEA_WAVES], _SeaWaveBPrev[SEA_WAVES], _SeaWaveDPrev[SEA_WAVES];     // last frame's
float4 _SeaLakeA[SEA_WAVES], _SeaLakeB[SEA_WAVES], _SeaLakeD[SEA_WAVES];                 // the pond's
float4 _SeaLakeAPrev[SEA_WAVES], _SeaLakeBPrev[SEA_WAVES], _SeaLakeDPrev[SEA_WAVES];
float4 _SeaBlow, _SeaBlowPrev;         // as _GemsBlow
float4 _SeaSurge;        // the long swell: x its phase now, y last frame's (both run evenly, whatever the wind does), z 2 pi / length, w 2 pi / period
float4 _SeaSurgeDir;     // xy where it goes (world x, z), zw the point it is counted from
float4 _SeaMove;         // x amplitude, y the surface waves' share, z drift, w weaker per metre down
float4 _SeaMove2;        // x what is left deep down, y 1 / the wind of a full surge, z push of bodies, w the pond's share
float4 _SeaBody, _SeaBodyPrev;         // xyz the middle of the swimmer
Texture2D _SeaWindMap, _SeaWindMapPrev;   // rg the wind over the water, slowed and smoothed (m/s)
Texture2D _SeaPushMap, _SeaPushMapPrev;   // rg the push of bodies going through (the wind field's trampling without its wind)
float4 _SeaWindRect, _SeaPushRect, _SeaPushRectPrev;   // xy lowest corner, z 1 / size
Texture2D _SeaSurf, _SeaSurfPrev;      // r the height of the water as GemsWater draws it, waves, surf and wakes and all (CSSurface)
float4 _SeaSurfRect, _SeaSurfRectPrev; // as the others, w 1 = the map is there

// The height of the water at xz. Past the map, further off than one sees a leaf: a little under the still level.
float SeaSurface(float2 xz, float level, bool prev)
{
    float4 r = prev ? _SeaSurfRectPrev : _SeaSurfRect;
    float2 uv = (xz - r.xy) * r.z, rim = abs(uv - 0.5);
    float y;
    if (prev) y = _SeaSurfPrev.SampleLevel(gems_linear_clamp_sampler, uv, 0).r;
    else y = _SeaSurf.SampleLevel(gems_linear_clamp_sampler, uv, 0).r;
    return lerp(level - 0.35, y, smoothstep(0.495, 0.45, max(rim.x, rim.y)) * r.w);
}

float2 SeaWind(float2 xz, bool prev)
{
    float2 uv = (xz - _SeaWindRect.xy) * _SeaWindRect.z;
    if (prev) return _SeaWindMapPrev.SampleLevel(gems_linear_clamp_sampler, uv, 0).rg;
    return _SeaWindMap.SampleLevel(gems_linear_clamp_sampler, uv, 0).rg;
}

// The push at height y. Near the swimmer only at its own height: one swims over the eelgrass and past the kelp's middle.
float2 SeaPush(float2 xz, float y, bool prev)
{
    float4 r = prev ? _SeaPushRectPrev : _SeaPushRect, body = prev ? _SeaBodyPrev : _SeaBody;
    float2 uv = (xz - r.xy) * r.z, rim = abs(uv - 0.5), p;
    if (prev) p = _SeaPushMapPrev.SampleLevel(gems_linear_clamp_sampler, uv, 0).rg;
    else p = _SeaPushMap.SampleLevel(gems_linear_clamp_sampler, uv, 0).rg;
    float l = length(p), near = smoothstep(6.0, 4.0, distance(xz, body.xz));
    // below 0.2 it is what the gusts leave in the grass's spring, no body
    return p * (max(l - 0.2, 0.0) / max(l, 1e-4) * smoothstep(0.5, 0.42, max(rim.x, rim.y)) * _SeaMove2.z * lerp(1.0, smoothstep(2.6, 1.0, abs(y - body.y)), near));
}

// Where the water has carried a thing at (xz, y), in strong surges (length 1; never over SEA_MOST). It goes to and fro along the
// waves: the long swell rolls through the stand, near the surface in step with the waves one sees overhead, which fade below
// as in real water (exp(-k d)). The wind sets how far, never how fast. late (s): how far behind the water the plant is there.
#define SEA_MOST 3.4
float2 SeaFlow(float2 xz, float y, float bed, float level, float late, bool prev)
{
    float d = max(level - y, 0.0), sea = saturate(1.5 - 5.0 * (level - _SeaLevels.x)), wet = saturate(2.0 * (level - bed));
    float2 wind = SeaWind(xz, prev) * _SeaMove2.y;
    float much = lerp(0.2, 2.6, smoothstep(0.0, 1.0, length(wind))), keep = max(exp(-_SeaMove.w * d), _SeaMove2.x);
    float a = dot(xz - _SeaSurgeDir.zw, _SeaSurgeDir.xy) * _SeaSurge.z + 0.8 * sin(xz.x * 0.09 + 1.3) - (prev ? _SeaSurge.y : _SeaSurge.x) + late * _SeaSurge.w;
    float2 flow = (_SeaSurgeDir.xy * ((0.70 * sin(a) + 0.10 * cos(2.0 * a)) * much) + wind / max(1.0, length(wind)) * _SeaMove.z) * keep;
    float2 own = 0.0;
    [unroll] for (int i = SEA_LONG; i < SEA_WAVES; i++)
    {
        float4 A = prev ? _SeaWaveAPrev[i] : _SeaWaveA[i], B = prev ? _SeaWaveBPrev[i] : _SeaWaveB[i], D = prev ? _SeaWaveDPrev[i] : _SeaWaveD[i];
        float along = dot(A.xy, xz), across = dot(float2(-A.y, A.x), xz);
        float g = 1.0 - GEMS_GROUP_DEPTH + GEMS_GROUP_DEPTH * sin(A.z * GEMS_GROUP_ALONG * along + D.x) * sin(A.z * GEMS_GROUP_ACROSS * across + D.y);
        own += A.xy * (B.x * g * exp(-A.z * d) * cos(A.z * along + A.w + late * sqrt(9.81 * A.z)));   // forward and back as the surface itself moves
    }
    flow = (flow + own * (1.6 * _SeaMove.y * sea)) * (_SeaMove.x * wet * lerp(_SeaMove2.w, 1.0, sea));
    return flow / sqrt(1.0 + dot(flow, flow) / (SEA_MOST * SEA_MOST));
}

// The turn that brings the unit vector a onto b, by the shortest way, done to v.
float3 SeaTurn(float3 a, float3 b, float3 v)
{
    float3 m = a + b;
    return v - m * (dot(m, v) / max(1.0 + dot(a, b), 0.02)) + b * (2.0 * dot(a, v));
}

struct SeaStalk
{
    float2 k0, k1;       // how sharply it bends (radians per metre, towards world x, z) at its foot and at the far end
    float len;           // metres to that end
    float under, turn;   // it stays this far under the surface; from this far below that it bends over
    float2 way;          // where it goes there if it stood upright
    float3 bed;          // the bed's normal, 0 = no bed in the way
    float3 edge;         // a ribbon: the way across it, about which alone it bends, 0 = it bends to all sides
};

// A stalk of length s that starts at 'at' in direction e, bent by the water: at its end, and the direction there. It is walked
// along, so it bends and never stretches. near: where it would come out of the water it turns over in a round bow and goes on
// along just under the surface, up and down with the waves, and it keeps off the bed. Not near either (SeaNear) three points
// along it (Gauss) give the same end.
// SeaLean: the direction of one that stands at foot, t metres along it, where it has come to p and goes on for ds.
static const float SEA_AT[4] = { 0.1127017, 0.5, 0.8872983, 1.0 }, SEA_SHARE[4] = { 0.2777778, 0.4444444, 0.2777778, 0.0 };
float3 SeaLean(float3 p, float3 foot, float3 e, float t, float ds, SeaStalk k, float2 way, bool near, float level, bool prev)
{
    float2 phi = k.k0 * t + (k.k1 - k.k0) * (0.5 * t * t / k.len);
    float3 side = float3(phi.x, 0, phi.y);
    side -= e * dot(e, side);
    float a = sqrt(dot(side, side) + 1e-10), sa, ca;
    sincos(a, sa, ca);
    precise float3 T = e * ca + side * (sa / a);
    [branch] if (near)
    {
        // not down into the bed
        float low = 0.02 - 0.5 * saturate(dot(p - foot, k.bed) / (0.3 * k.len)), down = max(low - dot(T, k.bed), 0.0) * dot(k.bed, k.bed);
        T += k.bed * down;
        T = normalize(T - k.edge * dot(T, k.edge));
        // not up into the air
        float room = SeaSurface(p.xz, level, prev) - k.under - p.y, u = saturate(room / k.turn);
        // near the surface it only leans the way it will lie over, so it never flips from one side to the other
        T.xz -= way * (min(dot(T.xz, way), 0.0) * saturate(2.0 - room / k.turn) * saturate(1.0 + 4.0 * T.y));
        T = normalize(T + float3(0, 1e-4, 0));
        float most = room > 0.0 ? min(sqrt(u * (2.0 - u)), room / max(ds, 1e-4)) : max(room / max(ds, 1e-4), -0.9), over = T.y - most;
        if (over > 0.0)
        {
            float2 h = T.xz + k.way * (2.2 * over);
            h *= sqrt(max(1.0 - most * most, 0.0) / max(dot(h, h), 1e-8));
            T = float3(h.x, most, h.y);
        }
    }
    return T;
}
void SeaWalk(inout float3 at, float3 e, float s, SeaStalk k, uint steps, bool near, float level, bool prev, out float3 dir)
{
    precise float3 p = at, T = e;
    float3 foot = at;
    if (!near) steps = 3u;
    float ds = s / steps;
    float2 way = k.way / max(length(k.way), 1e-3);
    [loop] for (uint i = 0u; i <= steps; i++)
    {
        T = SeaLean(p, foot, e, near ? min((i + 0.5) * ds, s) : s * SEA_AT[min(i, 3u)], ds, k, way, near, level, prev);
        if (i < steps) p += T * (near ? ds : s * SEA_SHARE[min(i, 3u)]);
    }
    at = p;
    dir = T;
}
// Whether a stalk of length s with that much water over its foot can come near the surface, or lean down to the bed.
bool SeaNear(float3 e, float s, SeaStalk k, float water)
{
    float a = length(k.k0) * s + length(k.k1 - k.k0) * (0.5 * s * s / k.len), c = dot(e, k.bed);
    return water - k.under - 1.3 * s - 0.05 < 2.0 * k.turn || (dot(k.bed, k.bed) > 0.5 && c * cos(min(a, 1.6)) - sqrt(saturate(1.0 - c * c)) * sin(min(a, 1.6)) < 0.02);
}

// The pond's surface at p against its flat level: how a thing that floats there has moved (xyz) and leans (slopes along x, z).
// The waves are GemsWater.shader's own (LakePeak there: keep in step), so that a lily pad lies on the water that is drawn.
Texture2D _GemsGround;
float SeaLakePeak(float2 p, float2 to, float grow)
{
    float level = GemsLevels(p).x, deep = level - _GemsGround.SampleLevel(gems_linear_clamp_sampler, GemsUv(p), 0).r;
    const float at[5] = { 1.0, 2.5, 5.0, 10.0, 20.0 };
    float fetch = 0.0, wet = 1.0, was = 0.0;
    [unroll] for (int i = 0; i < 5; i++)
    {
        float2 o = p - to * at[i];
        float there = GemsLevels(o).x;
        wet *= smoothstep(0.02, 0.4, there - _GemsGround.SampleLevel(gems_linear_clamp_sampler, GemsUv(o), 0).r) * smoothstep(0.5, 0.2, abs(there - level));
        fetch += wet * (at[i] - was);
        was = at[i];
    }
    return min(grow * sqrt(fetch), max(deep, 0.0) * 5.0);
}
float3 SeaLake(float2 p, bool prev, out float2 slope)
{
    float4 blow = prev ? _SeaBlowPrev : _SeaBlow;
    float peak = SeaLakePeak(p, blow.xy, blow.z);
    float3 B, T, at;
    if (prev) at = GemsSum(_SeaLakeAPrev, _SeaLakeBPrev, _SeaLakeDPrev, p, 1.0, 0.3, max(peak, 0.0), B, T);
    else at = GemsSum(_SeaLakeA, _SeaLakeB, _SeaLakeD, p, 1.0, 0.3, max(peak, 0.0), B, T);
    float there = step(0.3, peak);
    float3 stir = GemsStirred(p);
    slope = float2(B.y, T.y) * there + stir.yz;
    return float3(at.x - p.x, at.y, at.z - p.y) * there + float3(0.0, stir.x, 0.0);
}

// Metres of water straight over a point (0 in the air), and what goes of the light per metre there. The garden's lawn lies over the sea's level.
float SeaDepth(float3 p, out float3 ext, out float3 glow)
{
    float2 e = (p.xz - _SeaPond.xy) * _SeaPond.zw;
    bool pond = dot(e, e) < 1.0;
    ext = pond ? _SeaAbsorbPond.rgb : _SeaAbsorb.rgb;
    glow = pond ? _SeaScatterPond.rgb : _SeaScatter.rgb;
    return _SeaLevels.z * max((pond ? _SeaLevels.y : _SeaLevels.x) - p.y, 0.0);
}

// What the water over p leaves of the sun and of the sky, as GemsUnder.hlsl darkens its own colour going down (GemsDeepColour),
// and the light the water itself throws in.
void SeaLightAt(float3 p, out float3 left, out float3 own)
{
    float3 ext, glow;
    float d = SeaDepth(p, ext, glow);
    left = exp(-ext * d);
    own = glow * (1.0 - left) * sqrt(left);
}
#endif
