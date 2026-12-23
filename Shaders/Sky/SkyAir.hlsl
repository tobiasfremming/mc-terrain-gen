// The air between the camera and things (Scripts/Sky/SkyAir.cs, SKY.md): haze by real distance, and with SKY_COMPOSE
// defined the maths of the one composite pass. Ported from ShadertoyV9_9/Image.glsl: terrainAir, applySolarAir, compositeCloud, scene().
//
// For a transparent shader, on its final colour, instead of MixFog (needs URP's Core.hlsl before it; does nothing in scenes without this sky):
//     #include "Assets/TerrainGen/Shaders/Sky/SkyAir.hlsl"
//     col.rgb = SkyApplyAir(col.rgb, positionWS);          // alpha blended: the alpha stays as it is
//     col.rgb *= SkyAirTransmittance(positionWS);          // additive
#ifndef MC_SKY_AIR_INCLUDED
#define MC_SKY_AIR_INCLUDED
#include "SkyCelestial.hlsl"
#include "SkyCloudDensity.hlsl"

float4 _SkyHaze;        // x how much more air there is than in reality (hazeDistanceScale; 0 = no haze), y share of the haze's light on near things, zw where the world fades into the sky, m

struct SkyHaze { float3 light, T; };   // radiance before exposure; what is left of the light from behind

// Sunlight at a point in the air, the disc partly set at the edge of the Earth's shadow (as SkyAtmosphere.compute).
float3 SkySunAt(float z, float mu)
{
    float m = SkyHorizon(z), edge = mu - m;
    bool rim = abs(edge) < SKY_SUN_RADIUS;
    return SkyLightT(z, rim ? max(mu, m + 0.00001) : mu) * (rim ? smoothstep(-SKY_SUN_RADIUS, SKY_SUN_RADIUS, edge) : 1.0);
}
// The haze's phase averaged over the sun's disc.
float SkyPhaseMDisc(float3 d, float3 s)
{
    float g = _SkyAirA.z, q = (1.0 - g) * (1.0 - g) + g * dot(d - s, d - s), variance = 0.5 * SKY_SUN_RADIUS * SKY_SUN_RADIUS, k = q / (q + g * variance);
    return SkyPhaseM(d, s) * sqrt(1.0 + g * variance / ((1.0 - g) * (1.0 - g))) * k * sqrt(k);
}
// The faint light of the night air, as SkyRadiance has it at the end of a ray.
float3 SkyNightAir(float3 d)
{
    float dark = 1.0 - smoothstep(-0.19, -0.055, _SkySun.y), y = max(d.y, 0.0);
    return dark * float3(0.00017, 0.00034, 0.00052) * (1.4 - y)
        + max(0.0, _SkyMoon.y) * _SkyMoon.w * float3(0.00085, 0.0012, 0.0019) * (0.35 + 0.65 * (1.0 - y)) / (1.1 - 0.78 * dot(d, _SkyMoon.xyz));
}

// terrainAir: from altitude alt (km) along d for km kilometres, scale times as much air.
SkyHaze SkyHazeAlong(float alt, float3 d, float km, float scale, const int steps)
{
    float3 s = _SkySun.xyz, T = 1.0, sum = 0.0;
    float mu = clamp(dot(d, s), -1.0, 1.0), pr = SkyPhaseR(mu), pm = SkyPhaseMDisc(d, s), prev = 0.0;
    km = min(km, SkyExitDist(alt, d.y));
    [unroll] for (int i = 0; i < steps; i++)
    {
        float u = (i + 1.0) / steps, end = km * u * (0.38 + 0.62 * u), ds = end - prev, t = prev + 0.5 * ds, z = min(SkyAltitudeAlong(alt, d.y, t), SKY_TOP);
        float3 den = SkyDensity(z) * (ds * scale);
        float3 ext = SKY_BETA_R * den.x + SKY_EXT_M * den.y + SKY_BETA_O * den.z, tr = exp(-ext);
        float sy = ((SKY_R + alt) * s.y + t * mu) / (SKY_R + z);
        float3 source = SkySunAt(z, sy) * (SKY_BETA_R * den.x * pr + SKY_BETA_M * den.y * pm) + SkyIndirect(z, sy) * (SKY_BETA_R * den.x + SKY_BETA_M * den.y);
        sum += T * source * (1.0 - tr) / max(ext, 1e-7);
        T *= tr;
        prev = end;
    }
    SkyHaze a;
    a.light = SKY_SUN_POWER * sum + SkyNightAir(d) * (1.0 - T);
    a.T = T;
    return a;
}
// Haze in front of a thing. The prototype gives its mountains 0.7 of the haze's light; where the haze closes it must be the sky, so there it gets all.
SkyHaze SkyHazeTo(float alt, float3 d, float km)
{
    SkyHaze a = SkyHazeAlong(alt, d, km, _SkyHaze.x, 4);
    a.light *= lerp(_SkyHaze.y, 1.0, smoothstep(0.5, 1.0, 1.0 - a.T.g));
    return a;
}
float SkyCameraAltitude(float y) { return max(0.002, (y - _SkyWorld.w) * 0.001); }

// colour: scene brightness. eye, positionWS: metres.
float3 SkyApplyAirFrom(float3 colour, float3 eye, float3 positionWS)
{
    [branch] if (_SkyHaze.x > 0.0 && _SkyViewSize.x > 1.5)
    {
        float3 v = positionWS - eye;
        float m = max(length(v), 1e-3);
        SkyHaze a = SkyHazeTo(SkyCameraAltitude(eye.y), v / m, m * 0.001);
        colour = colour * a.T + a.light * _SkyExposure.x;
    }
    return colour;
}
float3 SkyAirTransmittanceFrom(float3 eye, float3 positionWS)
{
    float km = length(positionWS - eye) * 0.001;
    float3 d = SkyDensity(max(0.0, (0.5 * (positionWS.y + eye.y) - _SkyWorld.w) * 0.001)) * (km * _SkyHaze.x);
    return _SkyHaze.x > 0.0 ? SkyTransmission(d) : 1.0;
}
#ifdef UNIVERSAL_SHADER_VARIABLES_INCLUDED
float3 SkyApplyAir(float3 colour, float3 positionWS) { return SkyApplyAirFrom(colour, _WorldSpaceCameraPos, positionWS); }
float3 SkyAirTransmittance(float3 positionWS) { return SkyAirTransmittanceFrom(_WorldSpaceCameraPos, positionWS); }
#endif

#ifdef SKY_COMPOSE
// ---- shared by SkyAir.compute and SkyComposite.shader ------------------------------------------------------------------------------------------------
#include "SkyAurora.hlsl"
#include "SkyOptics.hlsl"
// 1 once the weather's file is there
#define SKY_AIR_LIGHTNING 1
#define SKY_AIR_PRECIP 1
float4 _AirEye;                          // x altitude (km), yz world x / z (km) of this camera, w radians of one pixel
#define SKY_FLASH_EYE _AirEye.yzx
#if SKY_AIR_LIGHTNING
#include "SkyLightning.hlsl"
#endif
#if SKY_AIR_PRECIP
#include "SkyPrecip.hlsl"
#endif

float4 _AirRight, _AirUp, _AirForward;   // the view ray of (x, y) in -1..1 is x right + y up + forward, one long along the camera's axis; w: right and up: from..to where the far plane fades, m
float4 _AirSize;                         // xy size of the picture, zw size of the rays' picture (a quarter)
float4 _AirDepthParams;                  // 1 / (x * depth + y) = distance along forward in m, w the depth of the sky
float4 _AirRays;                         // strength, beam lift, shaft contrast, 1 = on
float4 _AirRaysB;                        // x range (km), y the moon's power (0 = no moonbeams), z steps
float4 _AirParts;                        // x clouds, y optics, z aurora, w dither
Texture2D<float> _AirDepth;
Texture2D<float4> _SkyCloudColor;        // half size: radiance, the air in front included
Texture2D<float4> _SkyCloudData;         // half size: transmittance, mean distance (km)
Texture2D<float4> _AirRaysTex;           // light missing in shadowed air, light there is (luminance), distance they were made for (km)
Texture2D<float4> _AirMoonTex;

static const float AIR_FAR = 2000.0;     // km, "nothing there"
static const float3 AIR_LUM = float3(0.2126, 0.7152, 0.0722);

float3 AirRay(float2 uv) { float2 q = uv * 2.0 - 1.0; return q.x * _AirRight.xyz + q.y * _AirUp.xyz + _AirForward.xyz; }
float AirKm(float depth, float3 ray) { return depth == _AirDepthParams.w ? AIR_FAR : min(AIR_FAR, 0.001 * length(ray) / max(1e-7, _AirDepthParams.x * depth + _AirDepthParams.y)); }
// Where the air along the ray ends: at the thing, at the ground of the empty world, or at the top of the air.
float AirEnd(float km, float3 d)
{
    float2 earth = ClRoots(_AirEye.x, d.y, 0.0);
    return km < AIR_FAR ? km : max(1e-3, earth.x >= 0.0 && earth.y > earth.x ? earth.x : SkyExitDist(_AirEye.x, d.y));
}

// Where in the picture the direction with this azimuth (unit) and height is.
float2 AirUv(float2 flat, float y)
{
    y = min(0.95, y);
    float3 e = float3(flat * sqrt(1.0 - y * y), y).xzy;
    float2 q = float2(dot(e, _AirRight.xyz) / dot(_AirRight.xyz, _AirRight.xyz), dot(e, _AirUp.xyz) / dot(_AirUp.xyz, _AirUp.xyz)) / max(1e-3, dot(e, _AirForward.xyz) / dot(_AirForward.xyz, _AirForward.xyz));
    return saturate(q * 0.5 + 0.5);
}
// 0 open sky, 1 a near thing (what lies behind it is not known), 2 land that fades into the sky or is about to
int AirWhat(float2 uv)
{
    float z = _AirDepth[min((uint2)(uv * _AirSize.xy), (uint2)_AirSize.xy - 1)];
    return z == _AirDepthParams.w ? 0 : (_AirDepthParams.x * z + _AirDepthParams.y) * 0.5 * (_SkyHaze.w > 0.0 ? _SkyHaze.z : _AirRight.w) < 1.0 ? 2 : 1;
}
// The clouds before the sky just over direction d, where there is land or the empty world's ground in the way: from the first open sky above it.
float3 AirBehind(float3 sky, float3 d, out float3 at)      // at: where in the picture that open sky is, and how much of it was taken
{
    at = 0.0;
    [branch] if (_AirParts.x < 0.5) return sky;
    // only seen from well below the clouds: from above them the horizon's clouds are not behind the ground
    float base = 1e9;
    [unroll] for (int k = 0; k < CL_LAYERS; k++) { float4 a = _SkyCloudL[k * 4]; base = min(base, a.z * a.w > 0.0 ? a.x : 1e9); }
    float share = 1.0 - smoothstep(0.35, 0.75, _AirEye.x / base);
    [branch] if (share <= 0.0) return sky;
    static const float up[5] = { 0.003, 0.015, 0.04, 0.09, 0.18 };
    float2 flat = SkyHorizontal(d);
    float low = max(d.y, SkyHorizon(_AirEye.x)), shut = 0.0, open = -1.0, near = -1.0;
    [loop] for (int i = 0; i < 5 && open < 0.0; i++)
    {
        int what = AirWhat(AirUv(flat, low + up[i]));
        if (what == 0) open = up[i]; else if (what == 2) { shut = up[i]; near = -1.0; } else if (near < 0.0) near = up[i];
    }
    if (open < 0.0) open = near;        // a tree up to the picture's edge: the ridge is somewhere before it
    [branch] if (open < 0.0) return sky;
    // the ridge itself: all that lies under it takes the same sky. With the steps above alone it showed again some pixels lower
    [loop] for (i = 0; i < 6; i++)
    {
        float mid = 0.5 * (shut + open);
        if (AirWhat(AirUv(flat, low + mid)) < 2) open = mid; else shut = mid;
    }
    // land under the horizon has the horizon's sky, not that of a ridge high over it
    share *= 1.0 - smoothstep(0.0, 0.006, low - d.y) * smoothstep(0.002, 0.012, open);
    // the mean of the open sky in a fan over the ridge, the wider the farther down this is: one place would hang under the ridge as a curtain, and a leaf in front
    // of that place would show on the mountain
    static const float3 fan[8] = { float3(0.0, 0.0, 1.0), float3(-0.13, 0.10, 1.0), float3(0.16, 0.16, 1.0), float3(-0.34, 0.24, 1.0), float3(0.40, 0.30, 1.0), float3(-0.08, 0.38, 1.0), float3(0.62, 0.12, 0.6), float3(-0.66, 0.16, 0.6) };
    float y = low + open + _AirEye.w;
    float2 uv = AirUv(flat, y), up1 = AirUv(flat, y + open) - uv, side = float2(up1.y, -up1.x) * float2(_AirSize.y / _AirSize.x, _AirSize.x / _AirSize.y);
    float4 sum = 0.0; float all = 1e-4;
    [loop] for (i = 0; i < 8; i++)
    {
        float2 q = uv + side * fan[i].x + up1 * fan[i].y;
        float4 c = _SkyCloudData.SampleLevel(sky_linear_clamp_sampler, q, 0.0);
        float w = fan[i].z * (saturate(c.z * 0.001 - 0.5) + 1e-4);
        sum += w * float4(_SkyCloudColor.SampleLevel(sky_linear_clamp_sampler, q, 0.0).rgb, c.x); all += w;
    }
    sum = (sum + 1e-4 * float4(0.0, 0.0, 0.0, 1.0)) / all;
    at = float3(uv, share);
    return lerp(sky, sky * sum.a + sum.rgb, share);
}

// The empty world's ground below the horizon is part of the sky, seen through as much air as there is in reality. With more air on the scene it
// needs the same, or the world would end in front of a band that is clearer than the haze.
float3 AirBelow(float3 sky, float3 d, out float3 at)
{
    at = 0.0;
    [branch] if (_SkyHaze.x > 1.0 && d.y < SkyHorizon(_AirEye.x))
    {
        float3 extra = SkyTransmission(SkyDensity(0.5 * _AirEye.x) * (AirEnd(AIR_FAR, d) * (_SkyHaze.x - 1.0)));
        // at night that ground is black, a dark band between the land's end and the sky: there the land ends in the sky's colour
        extra *= 1.0 - (1.0 - smoothstep(-0.19, -0.055, _SkySun.y)) * (1.0 - smoothstep(0.05, 0.3, SkyHorizon(_AirEye.x) - d.y));
        float y = SkyHorizon(_AirEye.x) + 1e-4;
        sky = lerp(AirBehind(SkyRadiance(float3(SkyHorizontal(d) * sqrt(1.0 - y * y), y).xzy, _AirEye.w, false), d, at), sky, extra);
    }
    return sky;
}

struct AirCloud { float3 light; float T, dist; };
// The clouds in front of a thing km away. On the sky: filtered. On things: of the four rays around, those that ended at about the same distance; if there
// are none (a branch against the sky), only the cloud that is nearer than the thing.
AirCloud AirClouds(float2 uv, float km, float dy)
{
    AirCloud c;
    c.light = 0.0; c.T = 1.0; c.dist = 0.0;
    [branch] if (_AirParts.x > 0.5)
    {
        [branch] if (km >= AIR_FAR)
        {
            float4 e = _SkyCloudData.SampleLevel(sky_linear_clamp_sampler, uv, 0.0);
            c.light = _SkyCloudColor.SampleLevel(sky_linear_clamp_sampler, uv, 0.0).rgb; c.T = e.x; c.dist = e.y;
        }
        else
        {
            // from below all clouds to a thing below all clouds there is none on the way
            float low = 1e9, high = max(_AirEye.x, SkyAltitudeAlong(_AirEye.x, dy, km));
            [unroll] for (int k = 0; k < CL_LAYERS; k++) { float4 a = _SkyCloudL[k * 4]; low = min(low, a.z * a.w > 0.0 ? a.x : 1e9); }
            [branch] if (high < low) return c;
            float2 size;
            _SkyCloudData.GetDimensions(size.x, size.y);
            float2 p = uv * size - 0.5, f = frac(p);
            float sum = 0.0;
            c.T = 0.0;
            [unroll] for (int i = 0; i < 4; i++)
            {
                int2 o = int2(i & 1, i >> 1), q = clamp((int2)floor(p) + o, 0, (int2)size - 1);
                float4 e = _SkyCloudData[q];
                float same = 1.0 - smoothstep(0.05, 0.15, abs(e.z - km) / km);
                float front = max(same, smoothstep(0.8, 1.2, km / max(1e-4, e.y)));
                float w = (o.x ? f.x : 1.0 - f.x) * (o.y ? f.y : 1.0 - f.y) * (same + 0.01) + 1e-6;
                c.light += w * front * _SkyCloudColor[q].rgb; c.T += w * lerp(1.0, e.x, front); c.dist += w * e.y;
                sum += w;
            }
            c.light /= sum; c.T /= sum; c.dist /= sum;
        }
    }
    return c;
}

// Halo, sun dogs and corona with one look at the clouds' mean distance; see SKY_OPTICS_IN_CLOUDS.
float3 AirOptics(float3 d, AirCloud c)
{
    float3 light = 0.0;
#if !SKY_OPTICS_IN_CLOUDS
    [branch] if (_AirParts.y > 0.5 && c.T < 0.9995)
    {
        float aa = SkyOpticsAA(degrees(_AirEye.w));
        SkyOptics sun = SkyOpticsCloud(d, _SkySun.xyz, aa), moon = SkyOpticsMoon(d, aa);
        [branch] if (dot(sun.ice + sun.drops + moon.ice + moon.drops, 1.0) > 1e-5)
        {
            float3 p = float3(0.0, _AirEye.x, 0.0) + d * c.dist, up = SkyUp(p);
            float h = SkyAltitude(p), ice = 0.0, near = 1e-9;
            [unroll] for (int k = 0; k < CL_LAYERS; k++)       // the ice of the layers it is in or near: the mean distance of two clouds lies between them
            {
                float4 a = _SkyCloudL[k * 4];
                float away = a.z * a.w > 0.0 ? max(0.0, max(a.x - h, h - a.x - a.y)) : 1e8;
                float w = 1.0 / ((away + 0.3) * (away + 0.3));
                ice += w * _SkyCloudL[k * 4 + 1].z; near += w;
            }
            ice /= near;
            bool day = dot(_SkyCloudLight.xyz, _SkySun.xyz) > 0.999;
            float my = dot(up, _SkyMoon.xyz), moonVisible = smoothstep(-0.03, 0.08, my) * _SkyMoon.w;
            float3 source = day ? SKY_SUN_POWER * SkySunAt(h, dot(up, _SkySun.xyz)) * SkyOpticsPhase(sun, ice) : 0.0036 * moonVisible * SkyLightT(h, my) * SkyOpticsPhase(moon, ice);
            float3 viewT = saturate(SkyLightT(_AirEye.x, d.y) / max(1e-7, SkyLightT(h, ((SKY_R + _AirEye.x) * d.y + c.dist) / (SKY_R + h))));
            light = 0.82 * (1.0 - c.T) * viewT * source * SkyCloudSunT(float3(p.x + _AirEye.y, h, p.z + _AirEye.z));
        }
    }
#endif
    return light;
}

// applySolarAir: takes out the light of the air that lies in the clouds' shadow, adds moonlight in the air.
float3 AirBeams(float3 x, float3 d, float2 uv, float km, float cloudT)
{
    [branch] if (_AirRays.w > 0.5)
    {
        // the 4 x 4 filter's middle lies half a texel on
        float2 p = uv * _AirSize.zw - 1.0, f = frac(p), light = 0.0;
        float3 moon = 0.0;
        float end = AirEnd(km, d);
        float4 z = _AirRaysTex.GatherBlue(sky_linear_clamp_sampler, (floor(p) + 1.0) / _AirSize.zw).wzxy;     // (0, 0) (1, 0) (0, 1) (1, 1)
        [branch] if (all(abs(z - end) < 0.1 * end))
        {
            light = _AirRaysTex.SampleLevel(sky_linear_clamp_sampler, (p + 0.5) / _AirSize.zw, 0.0).xy;
            [branch] if (_AirRaysB.y > 0.0) moon = _AirMoonTex.SampleLevel(sky_linear_clamp_sampler, (p + 0.5) / _AirSize.zw, 0.0).rgb;
        }
        else
        {
            float4 w = float4((1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y) / (0.02 + abs(z - end) / max(z, end)) + 1e-6;
            w *= saturate(end / max(1e-4, z)) / dot(w, 1.0);       // a thing nearer than where the ray ended has less air in front of it
            [unroll] for (int i = 0; i < 4; i++)
            {
                int2 q = clamp((int2)floor(p) + int2(i & 1, i >> 1), 0, (int2)_AirSize.zw - 1);
                light += w[i] * _AirRaysTex[q].xy;
                [branch] if (_AirRaysB.y > 0.0) moon += w[i] * _AirMoonTex[q].rgb;
            }
        }
        float amount = light.x + light.y, visibility = amount > 1e-7 ? saturate(light.y / amount) : 1.0;
        float mixed = 4.0 * visibility * (1.0 - visibility), gain = km < AIR_FAR ? _SkyHaze.y : 1.0;
        float l = max(0.00001, dot(max(x, 0.0), AIR_LUM));
        float shadow = clamp(light.x * _AirRays.x * gain / l, 0.0, 0.46);
        float boost = clamp(light.y * _AirRays.y * mixed * gain / l, 0.0, 0.15);
        float extra = saturate(_AirRays.z) * smoothstep(0.025, 0.20, amount) * lerp(0.72, 1.0, cloudT) * pow(max(0.0, dot(d, _SkySun.xyz)), 6.0);
        shadow = lerp(shadow, max(shadow, 0.86 * pow(1.0 - visibility, 0.8)), extra);
        boost += 0.15 * extra * mixed;
        x = max(0.0, x * (1.0 - shadow + boost) + moon * gain);
    }
    return x;
}

// Stars go out in fog long before the moon does: they are points, brighter than the picture holds. Only dimmed as the fog dims they stood in it at full strength.
// x: the open sky of the scene, fogT: what the fog on the way lets through.
float3 AirStars(float3 x, float3 d, float fogT)
{
    [branch] if (fogT < 0.995 && _SkySun.y < -0.055)
    {
        float3 points = max(0.0, x - SkyRadiance(d, _AirEye.w, false) * _SkyExposure.x);
        float keep = smoothstep(0.35, 1.0, fogT);
        x -= points * (1.0 - max(keep * keep * fogT, smoothstep(0.10, 0.02, length(d - _SkyMoon.xyz) - SkyMoonSeenRadius() + SKY_MOON_RADIUS)));
    }
    return x;
}

// How much of a thing km away has become the sky behind it, where the world ends.
float AirGone(float3 ray, float km)
{
    float2 flat = abs(ray.xz) / length(ray) * km * 1000.0; float gone = smoothstep(_SkyHaze.z, _SkyHaze.w, max(flat.x, flat.y));
    return max(_SkyHaze.w > 0.0 ? gone : 0.0, _AirUp.w > 0.0 ? smoothstep(_AirRight.w, _AirUp.w, km * 1000.0 / length(ray)) : 0.0);
}
// The sun shines through land only where nothing is left of it to see.
float AirSunFree(float gone) { return smoothstep(0.8, 1.0, gone); }

static const float2 AIR_BOW_LAND = float2(1.0, 6.0);      // km: before land nearer than x there is no rainbow, from y on all of it

// scene(): x is the picture so far (scene brightness: the opaque things and the sky with sun, moon and stars), depth the raw depth there.
float3 AirCompose(float2 uv, float3 x, float depth)
{
    float3 ray = AirRay(uv), d = normalize(ray);
    float km = AirKm(depth, ray), exposure = max(_SkyExposure.x, 1e-6), gone = 0.0;
    float3 open = 0.0;
    x /= exposure;
    [branch] if (km >= AIR_FAR) { float3 none; x = AirBelow(x, d, none); if (_SkyDiscs.w > 0.5) x = SkySunOn(x, d, _AirEye.w, 1.0); if (_AirParts.z > 0.5) x += SkyAurora(uv); }
    else
    {
        [branch] if (_AirParts.z > 0.5) x += SkyAuroraGround(d, _SkyAirB.xyz);
        [branch] if (_SkyHaze.x > 0.0) { SkyHaze a = SkyHazeTo(_AirEye.x, d, km); x = x * a.T + a.light; }
        // where the world ends it has become the sky behind it
        gone = AirGone(ray, km);
        [branch] if (gone > 0.0)
        {
            float3 sky = SkyRadiance(d, _AirEye.w, false);
            if (_AirParts.z > 0.5) sky += SkyAurora(uv);
            [branch] if (d.y < SkyHorizon(_AirEye.x)) sky = AirBelow(sky, d, open); else sky = AirBehind(sky, d, open);
            [branch] if (_SkyDiscs.w > 0.5) sky = SkySunOn(sky, d, _AirEye.w, AirSunFree(gone));       // the sun sets behind land one still sees
            // under the horizon the open sky beside it has the rays and the rain of its own direction, and so has the land
            open.z *= smoothstep(-0.003, 0.0, d.y - SkyHorizon(_AirEye.x));
#if SKY_AIR_PRECIP
            // and the rain that falls behind it: what is before it comes last, over everything
            [branch] if (_SkyPrecipSize.x > 0.0 && open.z > 0.0)
            {
                float3 far, near, sun; float farT, nearT;
                SkyPrecipAt(open.xy, AIR_FAR, far, farT, sun); SkyPrecipAt(uv, km, near, nearT, sun);
                sky = lerp(sky, sky * min(1.0, farT / max(nearT, 0.001)) + max(0.0, far - near) / max(nearT, 0.05), open.z);
            }
#endif
            x = lerp(x, sky, gone);
        }
    }
    AirCloud c = AirClouds(uv, km, d.y);
    x = x * c.T + c.light + AirOptics(d, c);
    [branch] if (gone * open.z > 0.0)       // the sky's rays with the sky, or the ridge shows again as the end of its shorter ones
    {
        float3 r = normalize(AirRay(open.xy)); r = normalize(r + float3(0.0, 12.0 * _AirEye.w, 0.0));      // clear of the quarter size texels that saw the land
        float3 all = AirBeams(x, r, AirUv(SkyHorizontal(r), r.y), AIR_FAR, c.T);
        [branch] if (gone * open.z < 1.0) all = lerp(AirBeams(x, d, uv, km, c.T), all, gone * open.z);
        x = all;
    }
    else x = AirBeams(x, d, uv, km, c.T);
#if SKY_AIR_LIGHTNING
    x += SkyLightningAll(d, km, c.T, c.dist, _AirEye.w);
#endif
#if SKY_AIR_PRECIP
    [branch] if (_SkyPrecipSize.x > 0.0)
    {
        float3 rain, onRain;
        float rainT, dark;
        SkyPrecipAt(uv, km, rain, rainT, onRain);
        x = x * rainT + rain;
        [branch] if (_AirParts.y > 0.5 && dot(onRain, 1.0) > 1e-7)
        {
            float3 bow = SkyOpticsRainbow(d, _SkySun.xyz, SkyOpticsAA(degrees(_AirEye.w)), dark);
            // before land the bow only adds, and goes out towards the near ground: there its foot stood as dark red and green on the trees
            float sky = km >= AIR_FAR ? 1.0 : gone;
            bow *= lerp(smoothstep(AIR_BOW_LAND.x, AIR_BOW_LAND.y, km), 1.0, sky); dark *= sky;
            x = max(0.0, x + onRain * (bow - 0.66 * SkyRainPhase(dot(d, _SkySun.xyz)) * dark));
        }
    }
#endif
    return x * exposure;
}
#endif
#endif
