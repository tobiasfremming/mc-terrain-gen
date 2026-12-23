// What the composite does to the picture besides air and clouds (SkyComposite.shader; globals set by Scripts/Sky/SkyAir.cs, all 0 = nothing changes):
// colours by moonlight on the land, and the base of a closed rain cover, which the cloud march shows as one even light.
#ifndef MC_SKY_GRADE_INCLUDED
#define MC_SKY_GRADE_INCLUDED

float4 _SkyNightEye;     // x colour lost by night, y how much the brighter land is dimmed, both 0 by day; z scene brightness of a dark tree; w colour lost in the shade by day
float4 _SkyCover;        // x how closed the cover is, y share of its colour lost, z depth of its structure, w altitude of its base over the camera, km
float4 _SkyCoverDrift;   // xz km the base has drifted, y above 0: the cover is by place, and how much of it shows

// Land only, scene brightness. Rods: hardly any colour, blind to red, a little blue to the mind. Lit things keep their colour.
float3 SkyNightEye(float3 c)
{
    float rods = dot(c, float3(0.06, 0.60, 0.34)), dark = 1.0 - smoothstep(6.0, 30.0, max(c.r, max(c.g, c.b)) / max(1e-6, _SkyNightEye.z));
    float dim = 1.0 / (1.0 + _SkyNightEye.y * max(0.0, rods / max(1e-6, _SkyNightEye.z) - 1.0));     // what is as dark as a tree stays as it is
    return lerp(c, lerp(c, rods * float3(0.86, 0.98, 1.22), _SkyNightEye.x) * dim, dark);
}

// Land in the shade by day: the film curve makes dark colours stronger than they were painted.
float3 SkyDayShade(float3 c)
{
    float l = dot(c, float3(0.2126, 0.7152, 0.0722));
    return lerp(c, l.xxx, _SkyNightEye.w * (1.0 - smoothstep(0.012, 0.048, l)));
}

float SkyCoverNoise(float2 p)
{
    float2 i = floor(p), f = frac(p); f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(SkyHash21(i), SkyHash21(i + float2(1, 0)), f.x), lerp(SkyHash21(i + float2(0, 1)), SkyHash21(i + 1.0), f.x), f.y);
}
#ifdef MC_SKY_CLOUD_DENSITY_INCLUDED
// How closed the cover is where the cloud on this ray stands: a front is grey from far off, and the fair clouds seen from under it are not. dist: km to the cloud.
// The same limits as SkyWeather.Tick has for the camera's place, so weather by hand looks as with that alone; the world's own turns grey a little sooner, for
// the front edge of a rain field is thick and stood dark blue against the rain behind it. Thunder towers keep their light.
float SkyCoverAt(float3 d, float dist)
{
    float2 uv = (_AirEye.yz + d.xz * dist - _SkyCloudInputArea.xy) / _SkyCloudInputArea.z;
    float thunder = _SkyCloudInput.SampleLevel(sky_linear_clamp_sampler, uv, 0.0).b, cover = _SkyCloudAir.SampleLevel(sky_linear_clamp_sampler, uv, 0.0).z;
    return smoothstep(lerp(0.60, 0.48, _SkyTowerCount.z), lerp(0.95, 0.80, _SkyTowerCount.z), cover * (1.0 - 0.50 * smoothstep(0.0, 0.25, thunder) * _SkyTowerCount.z)) * _SkyCoverDrift.y;
}
#endif
// The finished picture; w: how much of the cover's look it takes.
float3 SkyCoverBase(float3 c, float3 d, float w)
{
    float up = max(d.y, 0.0), shade = 1.0;
    [branch] if (w * _SkyCover.z > 0.0 && up > 0.015)
    {
        float2 p = _SkyCoverDrift.xz + d.xz * (_SkyCover.w / (up + 0.06));      // + : no crowding at the horizon
        float2 bend = float2(SkyCoverNoise(p * 0.55 + 7.3), SkyCoverNoise(p * 0.55 + 31.7)) - 0.5;
        float2 q = p + 1.5 * bend;
        float n = 0.52 * SkyCoverNoise(q * 0.60) + 0.27 * SkyCoverNoise(q * 1.37 + 3.1) + 0.14 * SkyCoverNoise(q * 3.1 + 9.4) + 0.07 * SkyCoverNoise(q * 6.7 + 1.7);
        shade = 1.0 + _SkyCover.z * smoothstep(0.015, 0.16, up) * (lerp(-0.62, 0.42, smoothstep(0.22, 0.78, n)));
    }
    float grey = dot(c, float3(0.2126, 0.7152, 0.0722));
    return lerp(c, lerp(c, grey * float3(0.97, 1.0, 1.05), _SkyCover.y) * shade, w);
}
#endif
