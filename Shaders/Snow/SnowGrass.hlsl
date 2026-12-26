// What snow does to a blade of grass, from its record and its place alone, and smooth in the depth, so nothing pops while it snows, melts or somebody treads there.
// GrassScatter.compute (CSCull) works it out once for every blade it keeps, drops those under the snow and leaves the rest in _BladeSnow, one word a blade;
// Grass.shader, up to 15 vertices a blade in four passes, only reads that (SnowOnGrassRead) and bends the blade (SnowBends).
// Needs Compute/GrassCommon.hlsl. Ask _SnowHere.w > 0 first: without snow none of this is run.
#ifndef MC_SNOW_GRASS_INCLUDED
#define MC_SNOW_GRASS_INCLUDED

#include "SnowField.hlsl"
#include "SnowBlade.hlsl"

struct SnowOnGrass
{
    float height;    // x the blade's. 0: it is under the snow, do not draw it
    float bow;       // 0..1 the load pulls its upper half over and down
    float lie;       // 0..1 it lies down altogether
    float stiff;     // 0..1 one of the few that stay standing, frozen
    float trod;      // 0..1 because somebody trod here
    float2 away;     // from him
    float lift;      // 0..1 of the blade's height: so far up it is buried in a drift, and its root stands there
};
uint SnowOnGrassPack(SnowOnGrass s)
{
    float a = dot(s.away, s.away) > 1e-12 ? atan2(s.away.y, s.away.x) / 6.2831853 + 0.5 : 0.0; if (s.trod * 15.0 + 0.5 < 1.0) a = floor(s.lift * 31.0 + 0.01) / 32.0;      // nobody trod there: the way is not needed
    return (uint)(saturate(s.height / 1.6) * 127.0 + 0.5) | (uint)(s.bow * 63.0 + 0.5) << 7 | (uint)(s.lie * 127.0 + 0.5) << 13 | (uint)(s.stiff * 7.0 + 0.5) << 20 | (uint)(s.trod * 15.0 + 0.5) << 23 | ((uint)(a * 32.0 + 0.5) & 31u) << 27;
}
SnowOnGrass SnowOnGrassRead(uint w)
{
    SnowOnGrass s; float a = ((w >> 27) / 32.0 - 0.5) * 6.2831853;
    s.lift = (w >> 23 & 15u) == 0u ? (w >> 27) / 31.0 : 0.0;
    s.height = (w & 127u) * (1.6 / 127.0); s.bow = (w >> 7 & 63u) / 63.0; s.lie = (w >> 13 & 127u) / 127.0; s.stiff = (w >> 20 & 7u) / 7.0; s.trod = (w >> 23 & 15u) / 15.0; s.away = float2(cos(a), sin(a));
    if (abs(s.height - 1.0) < 0.007) s.height = 1.0;
    return s;
}

float _SnowGrassSand;       // 0..1 how much of what lies here is sand, below 0: the drifts of a snowstorm, 0..-1. Only CSCull knows it
float SnowGrassHash(int2 c, uint seed) { return GrassHash01((uint)c.x * 0x8da6b343u ^ (uint)c.y * 0xd8163841u ^ seed); }

SnowOnGrass SnowOnGrassAt(Blade b, float3 eye)
{
    SnowOnGrass o; o.height = 1.0; o.bow = 0.0; o.lie = 0.0; o.stiff = 0.0; o.trod = 0.0; o.away = 0.0; o.lift = 0.0;
    float cm = SkySnowDepth(b.pos, eye.xz);
    [branch] if (cm > 0.2)
    {
        float2 xz = b.pos.xz; float h = GrassBladeHeight(b), own = GrassHash01(GrassBladeHash(b) ^ 0x71C9D3A5u);
        // the load differs from tuft to tuft and a little from blade to blade; tall ones give in first
        float2 q = xz * SNOW_TUFTS, f = frac(q); int2 c = (int2)floor(q); f = f * f * (3.0 - 2.0 * f);
        float tuft = lerp(lerp(SnowGrassHash(c, 7u), SnowGrassHash(c + int2(1, 0), 7u), f.x), lerp(SnowGrassHash(c + int2(0, 1), 7u), SnowGrassHash(c + 1, 7u), f.x), f.y);
        float load = SnowBladeLoad(cm, h, tuft, own);
        o.bow = SnowBladeBow(load); o.lie = SnowBladeLie(load);

        // now and then a tuft stays: one in 35 m2
        q = xz / 2.4; c = (int2)floor(q);
        [branch] if (SnowGrassHash(c, 21u) < 0.16)
        {
            float2 m = 0.25 + 0.5 * float2(SnowGrassHash(c, 22u), SnowGrassHash(c, 23u)); float r = 0.20 + 0.20 * SnowGrassHash(c, 24u);
            o.stiff = smoothstep(r, 0.6 * r, distance(q - c, m) * 2.4 + 0.10 * (own - 0.5)) * smoothstep(1.0, 6.0, cm);
        }

        float layer = SnowLayer(cm), near = SnowFieldNear(xz), cover = layer;
        [branch] if (near > 0.0)
        {
            static const float2 ring[8] = { float2(0.24, 0.07), float2(-0.07, 0.24), float2(-0.24, -0.07), float2(0.07, -0.24), float2(0.34, -0.34), float2(0.34, 0.34), float2(-0.34, 0.34), float2(-0.34, -0.34) };     // the outer four count less: those lean over a trail's edge
            int n = (int)_SnowField.y; int3 t = int3(SnowWrap((int2)floor(xz / _SnowField.x), n), 0);
            float deep = max(-_SnowPress.Load(t), 0.0), thick = _SnowThick.Load(t);
            [unroll] for (int i = 0; i < 8; i++)
            {
                float p = max(-_SnowPress.Load(int3(SnowWrap((int2)floor((xz + ring[i]) / _SnowField.x), n), 0)), 0.0) * (i < 4 ? 1.0 : 0.45);
                deep = max(deep, p); o.away -= ring[i] * p;
            }
            o.trod = near * saturate(deep / max(0.4 * min(layer, 0.25), 0.012)); cover = lerp(layer, thick, near);
        }
        [branch] if (near < 1.0 && _SnowTrailAt.w > 0.0) o.trod = max(o.trod, (1.0 - near) * smoothstep(0.15, 0.45, SnowTrailOnce(xz + 0.3 * (float2(own, tuft) - 0.5), eye.xz)));
        o.stiff *= 1.0 - o.trod;
        // a drift of sand: it weighs them down as it comes up, and none stays standing out of it
        float dust = 0.0, into = 0.0, heap = 0.0;
        [branch] if (_SnowGrassSand != 0.0)
        {
            heap = max(cover - layer - (_SnowGrassSand < 0.0 ? 0.5 * layer + 0.01 : 0.0), 0.0) * abs(_SnowGrassSand); o.stiff *= 1.0 - max(_SnowGrassSand, saturate(20.0 * heap) * abs(_SnowGrassSand));
            into = smoothstep(0.0, 0.05, heap); dust = smoothstep(0.002, 0.04, heap);
            o.bow *= 1.0 - into * (_SnowGrassSand < 0.0 ? 0.5 : 1.0); o.lie *= 1.0 - into;      // the drift holds them upright; in snow they nod like the rest
        }
        o.lie = max(o.lie * (1.0 - o.stiff), o.trod); o.bow = max(o.bow * (1.0 - 0.8 * o.stiff), o.trod);

        // What of it shows. A frozen tuft is one that was high enough.
        float grows = lerp(1.0, clamp((cover + 0.10 + 0.14 * own) / max(h, 0.05), 1.0, 1.6), o.stiff);
        o.height = grows * SnowBladeShows(SnowBladeStands(grows * h, o.bow, o.lie), cover);
        // In a drift: what is buried is not drawn, the rest is a shorter blade with its root in the surface. The deeper it lies, the fewer reach out: tuft by tuft, no line. Nobody's foot leaves one standing
        [branch] if (into > 0.0)
        {
            float g = _SnowTop.Load(int3(SnowWrap((int2)floor(xz / _SnowField.x), (int)_SnowField.y), 0)) - b.pos.y; o.lift = floor(saturate(into * max(g - 0.015, 0.0) / max(h, 0.05)) * 31.0) / 31.0;
            float rest = (1.0 - o.lift) * h, need = 0.03 + (0.55 * own + 0.45 * tuft) * (0.05 + 0.75 * h * smoothstep(0.01, 0.24, heap));
            o.height = lerp(o.height, (1.0 - o.lift) * smoothstep(need, need + 0.05, rest), into) * (1.0 - into * smoothstep(0.05, 0.45, o.trod)); o.trod *= 1.0 - into; if (o.trod * 15.0 >= 0.5) o.lift = 0.0;
        }
        o.stiff = max(o.stiff, 0.43 * dust);      // 3 of 7: in sand it says how dusty the blade is (Grass.shader)
    }
    return o;
}

// The blade's own shape under it: the lean and arch of its record, the push at its tip (blade heights, as the wind's), and how much of the wind still moves it.
void SnowBends(SnowOnGrass s, float3 up, inout float3 tiltDir, inout float tilt, inout float bend, out float4 pushAndCalm)
{
    float3 way = float3(s.away.x, 0.0, s.away.y); way -= up * dot(way, up); float l = length(way);
    [branch] if (l > 1e-4 && s.trod > 0.0) tiltDir = normalize(lerp(tiltDir, way / l, 0.85 * s.trod) + 1e-4 * tiltDir);
    tilt = lerp(tilt, 1.50, s.lie); bend *= 1.0 - 0.9 * s.lie;
    pushAndCalm = float4((tiltDir * 0.55 - up * 0.80) * (s.bow * (1.0 - s.lie)), (1.0 - 0.55 * s.bow) * (1.0 - 0.8 * s.lie) * (1.0 - 0.85 * s.stiff));
}
#endif
