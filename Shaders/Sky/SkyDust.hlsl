// Dust storms (Scripts/Sky/SkyDust.cs, SKY.md): what SkyDust.compute and the composite share, and the laying-on of the dust in the composite. A storm stands in the
// frame of its front: along it, up, and behind it. After SkyAir.hlsl with SKY_COMPOSE. Without dust it is one test (_SkyDustOn.x).
#ifndef MC_SKY_DUST_INCLUDED
#define MC_SKY_DUST_INCLUDED

float4 _SkyDustOn;       // x 1 = there is dust
float4 _DustFront;       // xy which way the storm runs (world x, z), z where its front stands along that (m), w its usual height (m)
float4 _DustLook;        // x extinction at the ground (1 / m), y s since it began, z wind (m/s), w 1 = there is a storm, not haze alone
float4 _DustHaze;        // x extinction of the haze, y its height (m), z share of light deep inside, w 0..1 the camera is inside
float4 _DustBox, _DustBoxInv;       // x m along the front at the volume's middle, y its length, z depth, w height; 1 / length, height, depth
float4 _DustWind;        // xy the way it blows, z streamers over the ground 0..1 (the grains are SkyPrecip's)
float4 _DustEye;         // the camera, m; w height of the ground under the storm
float4 _DustToLight, _DustSun, _DustSky;     // to the sun or moon; its light on a surface facing it, mean light of the sky, scene brightness
float4 _DustSmall;       // xy size of the march, zw of the air
Texture2D<float2> _DustLine; Texture3D<float2> _DustVol; Texture3D<float4> _DustAir; Texture2D<float4> _DustFar; Texture2D<float> _DustFarKm;
Texture3D<float> _DustNoise; SamplerState dust_linear_repeat_sampler;
static const float DUST_AHEAD = 700.0, DUST_AIR = 300.0, DUST_SLICES = 48.0;     // m of the box before the front; m the air volume reaches along the camera's axis
static const float3 DUST_KDISC = float3(0.50, 1.75, 3.2), DUST_K = float3(0.62, 1.0, 1.75), DUST_KSEEN = float3(0.95, 1.0, 1.16);     // what dust takes of the sun's light; of what is seen through it
static const float3 DUST_BODY = float3(1.0, 0.655, 0.335), DUST_SKIN = float3(0.62, 0.385, 0.175);
float DustNoise(float3 p) { return _DustNoise.SampleLevel(dust_linear_repeat_sampler, p, 0.0); }
float DustPuff(float3 p) { float v = 2.0 * DustNoise(p) - 1.0; return sqrt(v * v + 0.012) - 0.44; }
float DustHG(float mu, float g) { float q = 1.0 + g * g - 2.0 * g * mu; return (1.0 - g * g) / (12.566371 * q * sqrt(q)); }
float DustSigma(float e, float h) { h = max(h, 0.0); return smoothstep(0.0, lerp(70.0, 170.0, saturate(h / 160.0)), e) * (0.62 * exp(-h / 55.0) + 0.38 * exp(-h / (0.8 * _DustFront.w))); }
// x how deep in the dust (m, < 0 outside), y way of the light through dust, z height factor
#define DUST_BAKED 0.11     // the extinction the light is baked with
// The light that is left for things on the ground. Dust scatters forward, so it goes slowly and never quite: one still sees one's feet
float3 DustLit(float tau) { return max(float3(0.30, 0.235, 0.16), 1.0 / (1.0 + 0.14 * float3(0.70, 1.0, 1.45) * tau)); }
// The sky's light within dust has gone from grain to grain: hardly blue any more, or brown dust in its own shade would be grey
float3 DustSkyIn() { return lerp(dot(_DustSky.rgb, float3(0.2126, 0.7152, 0.0722)), _DustSky.rgb, 0.25); }
// 1 = the front is here, 0 = it is still far. How thick the thickest storms are: they are darker
float DustNear() { return 1.0 - smoothstep(350.0, 1300.0, dot(_DustEye.xz, _DustFront.xy) - _DustFront.z); }
float DustDark() { return _DustLook.x > 0.12 ? lerp(1.0, 0.55, saturate((_DustLook.x - 0.12) / 0.28)) : 1.0; }
float DustDense() { return saturate((_DustLook.x - 0.08) / 0.32); }
float3 DustVol(float3 p)
{
    float2 F = _DustFront.xy; float l = (dot(p.xz, float2(-F.y, F.x)) - _DustBox.x) * _DustBoxInv.x + 0.5; float2 line2 = _DustLine.SampleLevel(sky_linear_clamp_sampler, float2(l, 0.5), 0.0);
    float x = _DustFront.z - dot(p.xz, F) + line2.x, w = (x + DUST_AHEAD) * _DustBoxInv.z; float2 v = _DustVol.SampleLevel(sky_linear_clamp_sampler, float3(l, p.y * _DustBoxInv.y, w), 0.0);
    return float3(v.x - max(0.0, -(x + DUST_AHEAD)) * 0.75 - max(0.0, p.y - _DustBox.w), v.y * min(_DustLook.x / DUST_BAKED, 1.5), x);
}
void DustRay(float2 at, out float3 eye, out float3 d, out float len) { float3 ray = at.x * _AirRight.xyz + at.y * _AirUp.xyz + _AirForward.xyz; len = length(ray); d = ray / len; eye = _DustEye.xyz - float3(0.0, _DustEye.w, 0.0); }
float DustMetres(float z, float len) { return z > 0.0 ? len / (_AirDepthParams.x * z + _AirDepthParams.y) : 45000.0; }
float DustHash(float2 p) { return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715)))); }

// Sand that snakes over the ground in bands along the wind. The bend is soft, or the bands curl up; there are no mips, so the fine layer goes out before it flickers
float DustStreams(float2 p, float far)
{
    float2 q = float2(dot(p, _DustWind.xy), dot(p, float2(-_DustWind.y, _DustWind.x))); float run = _DustLook.y * _DustLook.z;
    q.y += 7.0 * (DustNoise(float3((q.x - 0.45 * run) / 170.0, q.y / 130.0, 0.2)) - 0.5);
    float gust = smoothstep(0.36, 0.64, DustNoise(float3((q.x - 0.8 * run) / 230.0, q.y / 150.0, 0.8)));
    float wide = DustNoise(float3((q.x - 0.6 * run) / 95.0, q.y / 15.0, 0.5)), fine = lerp(0.5, DustNoise(float3((q.x - 0.75 * run) / 38.0, q.y / 5.0, 0.1)), exp(-far / 45.0));
    return smoothstep(0.55 - 0.10 * gust, 0.74, 0.58 * wide + 0.42 * fine) * (0.25 + 0.75 * gust);
}
// Dust over the picture so far. uv 0..1; z: the depth there
float3 SkyDustOver(float3 x, float2 uv, float z)
{
    float2 at = uv * 2.0 - 1.0; float3 eye, d; float len; DustRay(at, eye, d, len); float most = DustMetres(z, len);
    [branch] if (z > 0.0)
    {
        float3 p = eye + d * most; float tau = _DustHaze.x * _DustHaze.y / max(_DustToLight.y, 0.06); if (_DustLook.w > 0.5) tau += DustVol(p + float3(0.0, 2.0, 0.0)).y;
        float3 lit = DustLit(tau) * lerp(0.85, 1.0, exp(-0.12 * tau)); x *= lit;
        [branch] if (_DustWind.z > 0.0 && most < 170.0)
        {
            // only on what lies flat and low: not on blades, trunks and crowns
            int2 px = int2(uv * _AirSize.xy); float2 one = 2.0 / _AirSize.xy; float3 e1, d1, e2, d2; float l1, l2; DustRay(at + float2(one.x, 0.0), e1, d1, l1); DustRay(at + float2(0.0, one.y), e2, d2, l2);
            float3 n = cross(e1 + d1 * DustMetres(_AirDepth[px + int2(1, 0)], l1) - p, e2 + d2 * DustMetres(_AirDepth[px + int2(0, 1)], l2) - p); float up = abs(n.y) / max(length(n), 1e-9);
            float a = smoothstep(0.5, 0.9, up) * (1.0 - smoothstep(0.0, 1.5, p.y - 1.0 - 0.08 * most)) * smoothstep(1.5, 6.0, most) * (1.0 - smoothstep(80.0, 165.0, most));
            [branch] if (a > 0.004)
            {
                a = 1.0 - exp(-1.2 * a * _DustWind.z * DustStreams(p.xz, most) * clamp(0.35 / max(abs(d.y), 0.08), 0.7, 2.6));
                x = lerp(x, (_DustSun.rgb * 0.045 + DustSkyIn() * 0.16) * lerp(DUST_BODY, 0.7, 0.35) * lit, 0.8 * a);
            }
        }
    }
    // the far dust, a quarter of the picture's size: of four texels those that saw as far
    float2 f = uv * _DustSmall.xy - 0.5, c = floor(f); f -= c; float4 far = 0.0; float sum = 0.0, lost = 9.0, lz = log2(min(most, 45000.0) * 0.001 + 0.05);
    [unroll] for (int i = 0; i < 4; i++) { int2 o = int2(i & 1, i >> 1), e = clamp((int2)c + o, 0, (int2)_DustSmall.xy - 1); float off = abs(lz - log2(_DustFarKm[e] + 0.05)), w = ((o.x ? f.x : 1.0 - f.x) * (o.y ? f.y : 1.0 - f.y) + 0.001) / (0.03 + off); lost = min(lost, off); far += w * _DustFar[e]; sum += w; }
    far /= sum;
    // sky between the branches of near things, which none of the four saw: the nearest one that did, or bright dots glint in the trees
    [branch] if (z <= 0.0 && lost > 0.6)
    {
        [loop] for (int j = 0; j < 24; j++)
        {
            float2 o; sincos(j * 2.399963, o.y, o.x); int2 e = clamp((int2)(uv * _DustSmall.xy + o * (1.5 + 0.55 * j)), 0, (int2)_DustSmall.xy - 1);
            if (_DustFarKm[e] > 40.0) { far = _DustFar[e]; lost = 0.0; break; }
        }
    }
    far = lerp(float4(0.0, 0.0, 0.0, 1.0), far, saturate((most / len - DUST_AIR) / 60.0));
    [branch] if (z <= 0.0 && far.a < 0.98) x = lerp(x, far.rgb / (1.0 - far.a), saturate(lost - 0.6));      // a gap between far trees that no texel saw: dust, not bare sky
    float disc = z <= 0.0 ? 1.0 - smoothstep(0.75, 1.10, length(d - SkySunSeen()) / SkySunSeenRadius()) : 0.0; float gone = 1.0 - far.a; if (z <= 0.0) x = lerp(x, dot(x, float3(0.2126, 0.7152, 0.0722)) * float3(1.08, 1.0, 0.80), 0.75 * gone * (1.0 - disc)); x = lerp(x, min(x, 3.2), disc * saturate(3.0 * gone)); x = x * pow(max(far.a, 1e-5), lerp(DUST_KSEEN, DUST_KDISC, disc)) + far.rgb * (1.0 - 0.85 * disc * smoothstep(0.3, 0.8, gone) * (_DustLook.w < 0.5));
    float s = pow(saturate(most / len / DUST_AIR), 1.0 / 3.0) * DUST_SLICES; float4 air = lerp(float4(0.0, 0.0, 0.0, 1.0), _DustAir.SampleLevel(sky_linear_clamp_sampler, float3(uv, (s - 0.5) / DUST_SLICES), 0.0), saturate(s));
    x = x * pow(max(air.a, 1e-5), lerp(DUST_KSEEN, DUST_KDISC, disc)) + air.rgb;
    return x;
}
// What dust leaves of the light of a thing so many metres off along the camera's axis: for what shines (the sun's glare, beams, additive transparents)
float SkyDustThrough(float2 uv, float metres)
{
    float s = pow(saturate(metres / DUST_AIR), 1.0 / 3.0) * DUST_SLICES, T = lerp(1.0, _DustAir.SampleLevel(sky_linear_clamp_sampler, float3(uv, (s - 0.5) / DUST_SLICES), 0.0).a, saturate(s));
    [branch] if (metres > DUST_AIR) T *= _DustFar.SampleLevel(sky_linear_clamp_sampler, uv, 0.0).a;
    return T;
}
#endif
