// The look of the soft snow near the viewer: shape from the field's textures, light from SkyWet.hlsl, so it is the same snow as on everything else.
// SnowSurface.shader draws with it, Tools~/SkyHarness/snow_field_picture.compute makes pictures of it without the Editor.
#ifndef MC_SNOW_SURFACE_INCLUDED
#define MC_SNOW_SURFACE_INCLUDED

#include "SnowField.hlsl"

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

// Below this there is no surface: the ground shows, with the snow of SkyWet.hlsl on it. In the grain of the snow, so its edge is no line.
#define SNOW_THIN 0.004
float SnowKeep(float2 xz) { return SnowThickAt(xz) - SNOW_THIN * (0.6 + 2.0 * SkySnowGrainAt(xz / 24.0 * 5.0, 0).y); }

struct SnowShape { float3 normalWS; float pressed; float occlusion; };

SnowShape SnowShapeAt(float3 p, float away)
{
    SnowShape s; float near = SnowFineNear(p.xz);
    float2 e = float2(max(lerp(_SnowField.x, 1.4 * _SnowFine.x, near), 0.0025 * away), 0.0);
    float l = SnowTopAt(p.xz - e.xy, near), r = SnowTopAt(p.xz + e.xy, near), d = SnowTopAt(p.xz - e.yx, near), u = SnowTopAt(p.xz + e.yx, near);
    float3 n = float3(l - r, 2.0 * e.x, d - u);
    s.pressed = 0.0; s.occlusion = 1.0;
    [branch] if (away < 30.0)
    {
        float2 w = float2(3.2 * _SnowField.x, 0.0), k = float2(0.7071 * w.x, -0.7071 * w.x);
        float l2 = SnowTopFar(p.xz - k.xx), r2 = SnowTopFar(p.xz + k.xx), d2 = SnowTopFar(p.xz + k.xy), u2 = SnowTopFar(p.xz + k.yx);
        float here = SnowTopAt(p.xz, near), fade = saturate(3.0 - 0.1 * away), press = _SnowPress.SampleLevel(sampler_LinearRepeat, p.xz * _SnowField.z, 0);
        [branch] if (near > 0.0) press = lerp(press, _SnowFinePress.SampleLevel(sampler_LinearRepeat, p.xz * _SnowFine.z, 0), near);
        // the light inside a print comes from the sky above it only
        s.occlusion = 1.0 - fade * (1.0 - 1.0 / (1.0 + 22.0 * max(0.0, 0.25 * (l2 + r2 + d2 + u2) - here - 0.0035)));
        s.pressed = fade * saturate(-press * 16.0);
        // the grain of the snow: crumbs, more of them where it was broken
        [branch] if (away < 9.0)
        {
            float2 q = mul(float2x2(0.8, 0.6, -0.6, 0.8), p.xz) * (4.0 / 24.0) + 0.17; const float2 o = float2(2.0 / 512.0, 0.0);
            float2 g = float2(SkySnowGrainAt(q - o.xy, 0).y - SkySnowGrainAt(q + o.xy, 0).y, SkySnowGrainAt(q - o.yx, 0).y - SkySnowGrainAt(q + o.yx, 0).y);
            n.xz += mul(g, float2x2(0.8, 0.6, -0.6, 0.8)) * ((0.09 + 0.16 * s.pressed) * saturate(1.5 - away / 6.0) * 2.0 * e.x);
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
        lit = 1.0 - saturate(over) * saturate(2.75 - away / 8.0);
    }
    return lit;
}
#endif
