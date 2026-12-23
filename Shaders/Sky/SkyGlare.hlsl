// The sun as the eye sees it: a soft glow and a few fine uneven rays over everything, as strong as the sun is seen (Scripts/Sky/SkyAir.cs, SKY.md). A faint glow
// round the moon. SkyGlareLook runs once a camera, into one pixel; SkyGlare in the composite. After SkyAir.hlsl (SKY_COMPOSE), SkyFog.hlsl and SkyDust.hlsl.
#ifndef MC_SKY_GLARE_INCLUDED
#define MC_SKY_GLARE_INCLUDED

float4 _SkyGlareOn;                  // x strength of the sun's, y of the moon's, 0 = none; z how much of the new look is taken (1 = all), w 1: there is a look to read
Texture2D<float4> _SkyGlareSeen;     // one pixel, eased: how much of the sun, of the moon is seen, 0..1; how far under the horizon the land below the sun ends (radians)

// Where a direction is in the picture, -1..1 inside it; z: before the camera
float3 SkyGlareAt(float3 e)
{
    float z = dot(e, _AirForward.xyz) / dot(_AirForward.xyz, _AirForward.xyz);
    return float3(float2(dot(e, _AirRight.xyz) / dot(_AirRight.xyz, _AirRight.xyz), dot(e, _AirUp.xyz) / dot(_AirUp.xyz, _AirUp.xyz)) / max(1e-3, z) - float2(dot(_AirForward.xyz, _AirRight.xyz) / dot(_AirRight.xyz, _AirRight.xyz), dot(_AirForward.xyz, _AirUp.xyz) / dot(_AirUp.xyz, _AirUp.xyz)), z);
}
// 1 where there is sky, or land so far that it has become the sky
float SkyGlareFree(float2 uv)
{
    float depth = _AirDepth[min((uint2)(uv * _AirSize.xy), (uint2)_AirSize.xy - 1)]; float3 ray = AirRay(uv);
    return depth == _AirDepthParams.w ? 1.0 : AirSunFree(AirGone(ray, AirKm(depth, ray)));
}
// How far under the horizon the land below the sun ends: five lines down from the horizon, 4 degrees. 0: it stands higher, or there is none (the sea). Less than 0: not in the picture.
float SkyGlareDrop()
{
    float low = SkyHorizon(_AirEye.x), sum = 0.0, n = 0.0; float2 to = SkyHorizontal(_SkySun.xyz);
    [loop] for (int i = -2; i <= 2; i++)
    {
        float2 at = normalize(to + 0.025 * i * float2(-to.y, to.x)); float drop = 0.0; bool known = true;
        [loop] for (int k = 0; k < 48; k++)
        {
            float y = low - 0.07 * (k + 0.5) / 48.0; float3 q = SkyGlareAt(float3(at * sqrt(1.0 - y * y), y).xzy);
            if (q.z <= 0.0 || max(abs(q.x), abs(q.y)) >= 1.0) { known = false; break; }
            if (SkyGlareFree(q.xy * 0.5 + 0.5) < 0.5) { drop = 0.07 * k / 48.0; break; }
        }
        if (known) { sum += drop; n += 1.0; }
    }
    return n > 0.0 ? sum / n : -1.0;
}
// The share of a disc that no thing, cloud, fog or horizon hides. Out of the picture nothing is known: what stands at its edge goes for it, and it fades out.
float SkyGlareShare(float3 c, float radius)
{
    c = normalize(c); float3 q = SkyGlareAt(c); float2 out2 = abs(q.xy) - 1.0; float out1 = max(out2.x, out2.y);
    float inside = q.z > 0.0 ? 1.0 - smoothstep(0.0, 0.3, out1) : 0.0;
    [branch] if (inside <= 0.0) return 0.0;
    float3 u = normalize(cross(abs(c.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0), c)), v = cross(c, u);
    float sum = 0.0, low = SkyHorizon(_AirEye.x) - s_SkySunDrop;
    [loop] for (int i = 0; i < 48; i++)
    {
        float2 w; sincos(2.39996323 * i, w.y, w.x); w *= sqrt((i + 0.5) / 48.0) * radius;
        float3 e = c + u * w.x + v * w.y; if (e.y < low) continue;
        float2 uv = saturate(SkyGlareAt(e).xy * 0.5 + 0.5);
        float free = SkyGlareFree(uv); if (free <= 0.0) continue;
        sum += free * (_AirParts.x > 0.5 ? _SkyCloudData.SampleLevel(sky_linear_clamp_sampler, uv, 0.0).x : 1.0);
    }
    [branch] if (_SkyFogOn.x > 0.5) sum *= SkyFogAt(saturate(q.xy * 0.5 + 0.5), 1e9).a;
    [branch] if (_SkyDustOn.x > 0.5) sum *= pow(SkyDustThrough(saturate(q.xy * 0.5 + 0.5), 1e9), 1.75);      // of the sun's own light dust takes more
    return inside * sum / 48.0;
}
float4 SkyGlareLook()
{
    float4 now = 0.0, old = 0.0; bool known = _SkyGlareOn.z < 1.0;
    [branch] if (known) old = _SkyGlareSeen[uint2(0, 0)];
    [branch] if (abs(_SkySun.y) < 0.35) { now.z = SkyGlareDrop(); if (now.z < 0.0) now.z = old.z; }
    // the place of the sun must not jump when a tree passes under it: slower than how much is seen
    now.z = known ? lerp(old.z, now.z, 0.1 * _SkyGlareOn.z) : now.z;
    s_SkySunDrop = now.z;
    if (_SkySun.y > -0.06) now.x = SkyGlareShare(SkySunSeen(), SkySunSeenRadius());
    s_SkySunDrop = 0.0;
    [branch] if (_SkyGlareOn.y > 0.0) now.y = SkyGlareShare(_SkyMoon.xyz, SkyMoonSeenRadius());
    [branch] if (known) now.xy = lerp(old.xy, now.xy, _SkyGlareOn.z);
    return now;
}

// One fine ray in each of n sectors, each with its own place, length and strength. Lashes and tears in the eye make them: they come and go as one looks
// elsewhere and as leaves pass (change), one by one. a: distance from the light, turn: 0..1 round it.
float SkyGlareRays(float a, float turn, float n, float seed, float reach, float change)
{
    float s = turn * n, id = floor(s), t = s - id; float2 h = float2(SkyHash21(float2(id, seed)), SkyHash21(float2(id, seed + 7.0))), k = float2(SkyHash21(float2(id, seed + 13.0)), SkyHash21(float2(id, seed + 29.0)));
    float comes = 0.5 + 0.5 * sin(change * (0.6 + 1.4 * k.x) + 6.2831853 * k.y), sways = 0.12 * sin(change * (0.4 + 0.5 * h.y) + 9.0 * h.x);
    float side = (t - 0.3 - 0.4 * h.x - sways) * a * 6.2831853 / n, wide = max(0.0007 + 0.010 * a, 1.0 * _AirEye.w);
    return 4.0 * t * (1.0 - t) * comes * comes * (0.35 + 0.65 * h.y) * exp(-side * side / (wide * wide) - a / (reach * (0.7 + 0.45 * k.x) * (0.75 + 0.25 * comes)));
}
// What of it is the same in the whole picture: worked out at the corners of the composite's triangle. s_SkySunDrop has to be set.
// at: xyz the middle of the sun, w radius of its disc; sun: rgb its light in the eye, 0: no glare, w how much it blinds; more: x the rays' change, y how much of the moon
struct SkyGlareIn { float4 at, sun, more; };
SkyGlareIn SkyGlareOnce()
{
    float4 at = 0.0, sun = 0.0; float change = 0.0;
    float2 seen = _SkyGlareSeen[uint2(0, 0)].xy * _SkyGlareOn.xy; float3 ahead = normalize(_AirForward.xyz);
    [branch] if (seen.x > 0.001)
    {
        float3 c = SkySunSeen(), T = SkyLightT(_AirEye.x, max(c.y, SkyHorizon(_AirEye.x) + 0.002)), hue = SkySunBright(T, 0.0); hue /= max(1e-4, max(hue.r, max(hue.g, hue.b)));
        // more when one looks at it. A small gap between leaves still blinds
        float amount = _SkyGlareOn.x * pow(saturate(seen.x / _SkyGlareOn.x), 0.6) * lerp(0.35, 1.0, smoothstep(0.72, 0.995, dot(ahead, normalize(c)))) * lerp(0.3, 1.0, saturate(1.4 * T.g));
        float burst = 1.0 - SkySunLow();        // a low sun does not blind: a glow, hardly a ray
        at = float4(c, SkySunSeenRadius()); sun = float4(lerp(hue, 1.0, 0.4 * burst) * amount, burst);
        change = 9.0 * ahead.x + 13.0 * ahead.y + 7.0 * ahead.z + 4.0 * seen.x / _SkyGlareOn.x + 0.25 * _SkyTime.x;
    }
    SkyGlareIn o; o.at = at; o.sun = sun; o.more = float4(change, seen.y > 0.001 ? seen.y : 0.0, 0.0, 0.0);
    return o;
}
float3 SkyGlare(float3 d, SkyGlareIn once)
{
    float3 light = 0.0;
    [branch] if (once.sun.r > 0.0)
    {
        float3 e = d - once.at.xyz; float a = length(e), burst = once.sun.w;
        [branch] if (a < 0.8)
        {
            float off = max(0.0, a - once.at.w);
            float glow = 0.22 / (1.0 + off * off / 0.0007) + 0.05 / (1.0 + off * off / 0.016);
            float rays = 0.0;
            [branch] if (burst > 0.0 && a < 0.17)
            {
                float turn = atan2(dot(e, normalize(_AirUp.xyz)), dot(e, normalize(_AirRight.xyz))) / 6.2831853 + 0.5;
                float change = once.more.x;
                rays = SkyGlareRays(a, turn, 23.0, 3.0, 0.050, change) + SkyGlareRays(a, frac(turn + 0.013), 37.0, 57.0, 0.042, change + 2.0) + SkyGlareRays(a, frac(turn + 0.031), 61.0, 91.0, 0.032, change + 4.0);
            }
            light = once.sun.rgb * ((glow * lerp(0.6, 1.0, burst) + 0.50 * burst * rays * smoothstep(0.17, 0.03, a)) * smoothstep(0.8, 0.35, a));
        }
    }
    [branch] if (once.more.y > 0.0)
    {
        float a = max(0.0, length(d - _SkyMoon.xyz) - SkyMoonSeenRadius());
        light += float3(0.80, 0.90, 1.0) * (once.more.y * (0.012 / (1.0 + a * a / 0.0006) + 0.003 / (1.0 + a * a / 0.018)) * smoothstep(0.7, 0.2, a));
    }
    return light;
}
#endif
