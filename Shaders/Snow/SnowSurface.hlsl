// The look of the soft snow near the viewer: shape from the field's textures, light from SkyWet.hlsl, so it is the same snow as on everything else.
// SnowSurface.shader draws with it, Tools~/SkyHarness/snow_field_picture.compute makes pictures of it without the Editor.
#ifndef MC_SNOW_SURFACE_INCLUDED
#define MC_SNOW_SURFACE_INCLUDED

#include "SnowField.hlsl"
#include "SnowThin.hlsl"

float SnowTopFar(float2 xz) { return _SnowTop.SampleLevel(sampler_LinearRepeat, xz * _SnowField.z, 0); }
// near: SnowFineNear of the place, 0 where only the coarse one counts
float SnowTopAt(float2 xz, float near)
{
    [branch] if (near >= 1.0) return _SnowFineTop.SampleLevel(sampler_LinearRepeat, xz * _SnowFine.z, 0);
    float y = SnowTopFar(xz);
    [branch] if (near > 0.0) y = lerp(y, _SnowFineTop.SampleLevel(sampler_LinearRepeat, xz * _SnowFine.z, 0), near);
    return y;
}
float SnowTopAt(float2 xz) { return SnowTopAt(xz, SnowFineNear(xz)); }
float SnowThickAt(float2 xz) { return _SnowThick.SampleLevel(sampler_LinearRepeat, xz * _SnowField.z, 0); }

// How deep it lay before anybody trod on it: what is packed under a foot covers as well
float SnowFreshAt(float2 xz) { return SnowThickAt(xz) - min(_SnowPress.SampleLevel(sampler_LinearRepeat, xz * _SnowField.z, 0), 0.0); }

// Below 0 there is no surface: the ground shows, with its own snow on it (SnowThin.hlsl). In the grain of the snow, so its edge is no line.
#define SNOW_THIN 0.004
float SnowKeep(float3 p)
{
    float keep = SnowThickAt(p.xz) - SNOW_THIN, cm = 100.0 * SnowFreshAt(p.xz), melts = SnowMelts(float3(0.0, 1.0, 0.0));
    [branch] if (cm - melts < 1.25 * _SnowLook.w) cm = max(cm, SkySnowDepth(p)) - melts; else cm = 1e3;
    [branch] if (cm < 1.25 * _SnowLook.w) keep = min(keep, 0.05 * (SnowCovers(cm, SkySnowGrain(p, distance(_WorldSpaceCameraPos, p)).x) - 0.9));
    return keep;
}

// A little snow has no edge of its own: up to 3.5 cm its light goes over into that of the ground with the prints in it (0..1: how much of the surface's own shape shows)
float SnowBody(float2 xz) { return smoothstep(0.012, 0.035, SnowFreshAt(xz)); }
float SnDive(float thick) { return 0.03 * (1.0 - smoothstep(0.0, 0.02, thick)); }     // SnowField.compute has the same
float SnowUnder(float2 xz, float near)
{
    float t = SnowThickAt(xz), press = _SnowPress.SampleLevel(sampler_LinearRepeat, xz * _SnowField.z, 0);
    [branch] if (near > 0.0) press = lerp(press, _SnowFinePress.SampleLevel(sampler_LinearRepeat, xz * _SnowFine.z, 0), near);
    return SnowTopFar(xz) + SnDive(t) - t + press;
}

struct SnowShape { float3 normalWS; float pressed; float occlusion; };

SnowShape SnowShapeAt(float3 p, float away)
{
    SnowShape s; float near = SnowFineNear(p.xz);
    // each window over steps of its own: over less than a texel the slope jumps from texel to texel, which shows as a grid
    float2 e = float2(max(_SnowField.x, 0.0025 * away), 0.0), f = float2(max(1.4 * _SnowFine.x, 0.0025 * away), 0.0); float3 n = float3(0.0, 1.0, 0.0);
    [branch] if (near < 1.0) n.xz = float2(SnowTopFar(p.xz - e.xy) - SnowTopFar(p.xz + e.xy), SnowTopFar(p.xz - e.yx) - SnowTopFar(p.xz + e.yx)) * ((1.0 - near) / (2.0 * e.x));
    [branch] if (near > 0.0) n.xz += float2(SnowTopAt(p.xz - f.xy, 1.0) - SnowTopAt(p.xz + f.xy, 1.0), SnowTopAt(p.xz - f.yx, 1.0) - SnowTopAt(p.xz + f.yx, 1.0)) * (near / (2.0 * f.x));
    float body = SnowBody(p.xz);
    [branch] if (body < 1.0) n.xz = lerp(float2(SnowUnder(p.xz - e.xy, near) - SnowUnder(p.xz + e.xy, near), SnowUnder(p.xz - e.yx, near) - SnowUnder(p.xz + e.yx, near)) / (2.0 * e.x), n.xz, body);
    s.pressed = 0.0; s.occlusion = 1.0;
    [branch] if (away < 30.0)
    {
        float2 w = float2(3.2 * _SnowField.x, 0.0), k = float2(0.7071 * w.x, -0.7071 * w.x);
        float l2 = SnowTopFar(p.xz - k.xx), r2 = SnowTopFar(p.xz + k.xx), d2 = SnowTopFar(p.xz + k.xy), u2 = SnowTopFar(p.xz + k.yx);
        float here = SnowTopAt(p.xz, near), fade = saturate(3.0 - 0.1 * away), press = _SnowPress.SampleLevel(sampler_LinearRepeat, p.xz * _SnowField.z, 0);
        [branch] if (near > 0.0) press = lerp(press, _SnowFinePress.SampleLevel(sampler_LinearRepeat, p.xz * _SnowFine.z, 0), near);
        // the light inside a print comes from the sky above it only
        s.occlusion = 1.0 - fade * body * (1.0 - 1.0 / (1.0 + 22.0 * max(0.0, 0.25 * (l2 + r2 + d2 + u2) - here - 0.0035)));
        s.pressed = fade * body * saturate(-press * 16.0);
        // the grain of the snow: crumbs, more of them where it was broken
        [branch] if (away < 9.0)
        {
            float2 q = mul(float2x2(0.8, 0.6, -0.6, 0.8), p.xz) * (4.0 / 24.0) + 0.17; const float2 o = float2(2.0 / 512.0, 0.0);
            float2 g = float2(SkySnowGrainAt(q - o.xy, 0).y - SkySnowGrainAt(q + o.xy, 0).y, SkySnowGrainAt(q - o.yx, 0).y - SkySnowGrainAt(q + o.yx, 0).y);
            n.xz += mul(g, float2x2(0.8, 0.6, -0.6, 0.8)) * ((0.09 + 0.16 * s.pressed) * saturate(1.5 - away / 6.0));
        }
    }
    n = normalize(n);
    n.xz -= SkySnowDrift(p.xz, away, SnowThickAt(p.xz)) * (n.y * smoothstep(0.93, 0.97, n.y));      // the same drifts as further off
    s.normalWS = normalize(n);
    return s;
}

// What the snow itself keeps the sun from: a low sun leaves a print in the shade.
float SnowOwnShade(float3 p, float3 light, float away)
{
    float lit = 1.0;
    [branch] if (away < 22.0 && light.y > 0.02)
    {
        float near = SnowFineNear(p.xz), y = SnowTopAt(p.xz, near);      // not the mesh's height: that is coarser than a print
        float2 way = light.xz / max(length(light.xz), 1e-3); float rise = light.y / max(length(light.xz), 1e-3), over = 0.0;
        [unroll] for (int i = 1; i <= 6; i++) { float t = 0.020 * i * (1.0 + 0.45 * i); over = max(over, (SnowTopAt(p.xz + way * t, near) - y - rise * t) / (0.008 + 0.22 * t)); }
        lit = 1.0 - saturate(over) * saturate(2.75 - away / 8.0) * SnowBody(p.xz);
    }
    return lit;
}
#endif
