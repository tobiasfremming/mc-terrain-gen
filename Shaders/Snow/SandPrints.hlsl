// Prints in sand, for whoever draws the ground they are in (SandPrints.shader): the maps of Scripts/Snow/SandField.cs, and where the eye meets the sand they have moved.
// The ground's own triangles stay; heights are over the plane that touches them at the pixel. Lengths in m. Include after URP's Core.hlsl.
#ifndef MC_SAND_PRINTS_INCLUDED
#define MC_SAND_PRINTS_INCLUDED

Texture2D<float> _SandNear, _SandWide, _SandWears; Texture2D<uint> _SandRaw;
StructuredBuffer<float> _SandCells;     // 256 x 256 of 0.25 m: how high the ground is that has prints there (world y), or far below: none. Then 64 x 64 of 1 m: 1 if there are any in it or beside it
float4 _SandOrigin;     // xyz: the maps' places are seen from here
float4 _SandViewer;     // xz the viewer from there, y the wear since the maps' own time, w 1: walls stand in the depth
float4 _SandNearAt, _SandWideAt;        // x m a texel, y texels a side, z how far from the viewer it shows, w over how many m it goes
#define kSandTop 0.055
#define kSandLow 0.060

struct SandHere { float amount, near, far; };   // of the heights, 0..1; how much of the fine map; m from the eye
bool SandCell(float2 p, float y) { int2 c = (int2)floor(p * 4.0) & 255; return abs(y - _SandCells[c.y * 256 + c.x]) < 1.5; }
SandHere SandHereAt(float3 rel, float3 positionWS, float3 n)
{
    SandHere h; float away = distance(rel.xz, _SandViewer.xz); h.far = distance(positionWS, _WorldSpaceCameraPos);
    h.amount = saturate((_SandWideAt.z - away) / _SandWideAt.w); h.near = saturate((_SandNearAt.z - away) / _SandNearAt.w);
    // a wall may stand between here and the eye: also asked where the sight comes down to its height, and half way
    float3 d = (positionWS - _WorldSpaceCameraPos) / h.far; float2 back = d.xz * min(kSandTop / max(-dot(d, n) / n.y, 0.05), 0.5);
    if (!(SandCell(rel.xz, positionWS.y) || SandCell(rel.xz - 0.5 * back, positionWS.y) || SandCell(rel.xz - back, positionWS.y))) h.amount = 0.0;
    return h;
}
// For the vertices. The ground's triangles are at most 1 m long where prints are seen: one with a corner here has none, and a corner that is no number drops it
bool SandNone(float3 rel) { int2 c = (int2)floor(rel.xz) & 63; return _SandCells[65536 + c.y * 64 + c.x] < 0.5; }
// what the wind has left of it, and the fading out with the distance
void SandWorn(inout SandHere h, float3 rel) { h.amount *= exp(-_SandWears.SampleLevel(sampler_LinearRepeat, (0.5 * rel.xz + 0.5) / 32.0, 0) * _SandViewer.y); }

// Straight between texels: enough to find the way. The light needs SandSmooth: a sampler blends in 256 steps, which shows as lines along a slope
float SandRough(SandHere w, float2 p)
{
    float h = 0.0;
    [branch] if (w.near > 0.0) h = w.near * _SandNear.SampleLevel(sampler_LinearRepeat, p / (_SandNearAt.x * _SandNearAt.y), 0);
    [branch] if (w.near < 1.0) h += (1.0 - w.near) * _SandWide.SampleLevel(sampler_LinearRepeat, p / (_SandWideAt.x * _SandWideAt.y), 0);
    return h * w.amount;
}
// x height, yz how it rises
float3 SandCubic(Texture2D<float> map, float2 p, float4 at)
{
    float2 t = p / at.x - 0.5, f = frac(t), g = 1.0 - f; int2 i = (int2)floor(t); int last = (int)at.y - 1; float3 a = 0.0;
    float2 w0 = g * g * g / 6.0, w3 = f * f * f / 6.0, w1 = 2.0 / 3.0 - f * f * (1.0 - 0.5 * f), w2 = 1.0 - w0 - w1 - w3;
    float2 d0 = -0.5 * g * g, d3 = 0.5 * f * f, d1 = f * (1.5 * f - 2.0), d2 = -d0 - d1 - d3;
    float4 wx = float4(w0.x, w1.x, w2.x, w3.x), wy = float4(w0.y, w1.y, w2.y, w3.y), dx = float4(d0.x, d1.x, d2.x, d3.x), dy = float4(d0.y, d1.y, d2.y, d3.y);
    [unroll] for (int y = 0; y < 4; y++) [unroll] for (int x = 0; x < 4; x++) a += float3(wx[x] * wy[y], dx[x] * wy[y], wx[x] * dy[y]) * map.Load(int3((i + int2(x, y) - 1) & last, 0));
    return float3(a.x, a.yz / at.x);
}
float3 SandSmooth(SandHere w, float2 p)
{
    float3 h = 0.0;
    [branch] if (w.near > 0.0) h = w.near * SandCubic(_SandNear, p, _SandNearAt);
    [branch] if (w.near < 1.0) h += (1.0 - w.near) * SandCubic(_SandWide, p, _SandWideAt);
    return h * w.amount;
}
// How much it has been dug over, 0..1: crumbs instead of ripples. Close by only
float SandDug(SandHere w, float2 p)
{
    float2 t = p / _SandNearAt.x - 0.5, f = frac(t); int2 i = (int2)floor(t); int last = (int)_SandNearAt.y - 1; float4 a;
    [unroll] for (int k = 0; k < 4; k++) a[k] = ((_SandRaw.Load(int3((i + int2(k & 1, k >> 1)) & last, 0)) >> 16) & 0xff) / 255.0;
    return lerp(lerp(a.x, a.y, f.x), lerp(a.z, a.w, f.x), f.y) * w.near * w.amount;
}

// From the place on the ground that the pixel shows, along the sight: the way to where it meets the sand. n: the ground's normal, d: the sight
float3 SandMeets(SandHere w, float3 rel, float3 n, float3 d)
{
    float2 rise = -n.xz / n.y; float top = kSandTop * w.amount, low = kSandLow * w.amount, sinks = max(dot(d.xz, rise) - d.y, 0.05);     // how fast the sight goes down against the ground
    float from = -min(top / sinks, 0.7), span = min((top + low) / sinks, 1.2), at = 0.0, was = 0.0, over = top, before = top; bool hit = false; int most = w.near > 0.0 ? 40 : 16; float least = max(max(0.004, 0.003 * w.far), span / most);
    // sand hardly stands steeper than 45 degrees: from high over it one can go far at once, close to it only a little, or a thin crest is passed by
    [loop] for (int i = 0; i < most; i++)
    {
        was = at; before = over; at += max(over / (sinks + 0.75), least); float3 x = d * (from + at); over = x.y - dot(x.xz, rise) - SandRough(w, rel.xz + x.xz);
        if (over < 0.0) { hit = true; break; }
    }
    if (!hit) return 0.0; float m = at;
    [loop] for (int j = 0; j < 4; j++)
    {
        m = lerp(was, at, saturate(before / max(before - over, 1e-6))); float3 x = d * (from + m); float o = x.y - dot(x.xz, rise) - SandRough(w, rel.xz + x.xz);
        if (o < 0.0) { at = m; over = o; } else { was = m; before = o; }
    }
    return d * (from + m);
}

struct SandSeen
{
    float3 off;         // from the pixel's place on the ground to the sand it shows
    float3 normal;      // the ground's, tilted as the sand is
    float height;       // over the ground
    float dug, open;    // dug over; how much sky it sees, 1 all
};
SandSeen SandSee(SandHere w, float3 positionWS, float3 rel, float3 n)
{
    SandSeen s; float2 rise = -n.xz / n.y; s.off = SandMeets(w, rel, n, normalize(positionWS - _WorldSpaceCameraPos));
    float2 p = rel.xz + s.off.xz; float3 h = SandSmooth(w, p); s.height = h.x; s.off.y = h.x + dot(s.off.xz, rise); s.normal = normalize(float3(-rise.x - h.y, 1.0, -rise.y - h.z));
    s.dug = 0.0; [branch] if (w.near > 0.0) s.dug = SandDug(w, p);
    float shut = 0.0; [branch] if (w.far < 14.0) { [unroll] for (int j = 0; j < 8; j++) { float a = 0.785398 * j, r = j & 1 ? 0.03 : 0.09; shut += saturate((SandRough(w, p + r * float2(cos(a), sin(a))) - h.x) / r); } }
    s.open = 1.0 - 0.75 * saturate(shut / 5.0) * saturate(3.0 - 0.21428 * w.far); return s;
}
// The shade its own walls throw. sun: the way to it
float SandShade(SandHere w, float3 rel, float3 n, SandSeen s, float3 sun)
{
    float climbs = sun.y + dot(sun.xz, n.xz) / n.y, light = 1.0; if (climbs <= 0.0) return 1.0;      // turned away: dark as it is
    [loop] for (int m = 1; m <= 10; m++)
    {
        float r = 0.009 * m + 0.0032 * m * m, y = s.height + climbs * r; if (y > kSandTop * w.amount) break;
        light = min(light, 1.0 - saturate((SandRough(w, rel.xz + s.off.xz + sun.xz * r) - y + 0.001) / (0.045 * r + 0.0015)));
    }
    return light;
}
// Where the sun's ray to a place in a hollow comes through the ground, which throws a shadow of its own: there one has to ask for the shadows of others
float3 SandLitAt(float3 positionWS, float3 n, SandSeen s, float3 sun) { return positionWS + s.off + sun * (max(-s.height, 0.0) * n.y / max(dot(sun, n), 0.12)); }

// Walls stand nearer than the ground: the prepass writes them, so that they hide what stands behind them, and the picture is drawn onto just that depth. Hollows cannot be
// written: the chunks have laid their own depth there already, which is nearer.
float SandDepth(float3 positionWS, SandSeen s) { float4 c = TransformWorldToHClip(positionWS + s.off); return c.z / c.w; }
#define kSandWall 0.002
#define kSandWallFar 12.0       // further off a wall is a few pixels high
#endif
