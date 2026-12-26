// Dust storms (Scripts/Sky/SkyDust.cs, SKY.md): what SkyDust.compute and the composite share, and the laying-on of the dust in the composite. A storm stands in the
// frame of its front: along it, up, and behind it. A snowstorm is the same with snow for dust (_DustSnow): other colours, light and gusts, nothing more to do. After SkyAir.hlsl with SKY_COMPOSE. Without dust it is one test (_SkyDustOn.x).
#ifndef MC_SKY_DUST_INCLUDED
#define MC_SKY_DUST_INCLUDED

float4 _SkyDustOn;       // x 1 = there is dust
float4 _DustFront;       // xy which way the storm runs (world x, z), z where its front stands along that (m), w its usual height (m)
float4 _DustLook;        // x extinction at the ground (1 / m), y s since it began, z wind (m/s), w 1 = there is a storm, not haze alone
float4 _DustHaze;        // x extinction of the haze, y its height (m), z share of light deep inside, w 0..1 the camera is inside
float4 _DustBox, _DustBoxInv;       // x m along the front at the volume's middle, y its length, z depth, w height; 1 / length, height, depth, and how far the storm has still to rise out of the ground (m)
float4 _DustWind;        // xy the way it blows, z streamers over the ground 0..1 (the grains are SkyPrecip's)
float4 _DustEye;         // the camera, m; w height of the ground under the storm
float4 _DustToLight, _DustSun, _DustSky;     // to the sun or moon; its light on a surface facing it, mean light of the sky, scene brightness
float4 _DustSmall;       // xy size of the march, zw of the air
Texture2D<float2> _DustLine; Texture3D<float2> _DustVol; Texture3D<float4> _DustAir; Texture2D<float4> _DustFar; Texture2D<float> _DustFarKm;
Texture3D<float> _DustNoise; SamplerState dust_linear_repeat_sampler;
static const float DUST_AHEAD = 700.0, DUST_AIR = 300.0, DUST_SLICES = 48.0;     // m of the box before the front; m the air volume reaches along the camera's axis
float _DustSnow;         // 1 = it is snow, 0 = sand
#define DUST_OF(sand, snow) (_DustSnow > 0.5 ? (snow) : (sand))
#define DUST_KDISC DUST_OF(float3(0.50, 1.75, 3.2), float3(1.30, 1.25, 1.20))
#define DUST_K DUST_OF(float3(0.62, 1.0, 1.75), float3(1.0, 1.0, 1.0))     // what dust takes of the sun's light; of what is seen through it
#define DUST_KSEEN DUST_OF(float3(0.95, 1.0, 1.16), float3(1.0, 1.0, 1.0))
#define DUST_BODY DUST_OF(float3(1.0, 0.655, 0.335), float3(0.80, 0.83, 0.86))
#define DUST_SKIN DUST_OF(float3(0.62, 0.385, 0.175), float3(0.50, 0.52, 0.55))
// The wind's own picture (Scripts/Wind): rg m/s near the ground; where it lies: xy corner, w size (m), 0 = there is none. Only read here
#ifndef MC_WIND_COMMON_INCLUDED
Texture2D<float4> _WindTex; float4 _WindOrigin;
#endif
float4 _DustDevilsOn; float4 _DustDevils[24];      // x how many whirls stand on the ground; three rows each as _WindDevils of the wind has them
float DustNoise(float3 p) { return _DustNoise.SampleLevel(dust_linear_repeat_sampler, p, 0.0); }
float DustPuff(float3 p) { float v = 2.0 * DustNoise(p) - 1.0; return sqrt(v * v + 0.012) - 0.44; }
float DustHG(float mu, float g) { float q = 1.0 + g * g - 2.0 * g * mu; return (1.0 - g * g) / (12.566371 * q * sqrt(q)); }
float DustSigma(float e, float h) { h = max(h, 0.0); return smoothstep(0.0, lerp(70.0, 170.0, saturate(h / 160.0)) * DUST_OF(1.0, 2.6), e) * (0.62 * exp(-h / 55.0) + 0.38 * exp(-h / (0.8 * _DustFront.w))); }
// x how deep in the dust (m, < 0 outside), y way of the light through dust, z height factor
#define DUST_BAKED 0.11     // the extinction the light is baked with
// The light that is left for things on the ground. Dust scatters forward, so it goes slowly and never quite: one still sees one's feet
float3 DustLit(float tau) { return max(DUST_OF(float3(0.30, 0.235, 0.16), float3(0.50, 0.50, 0.50)), 1.0 / (1.0 + 0.14 * DUST_OF(float3(0.70, 1.0, 1.45), float3(0.80, 0.78, 0.76)) * tau)); }
// The sky's light within dust has gone from grain to grain: hardly blue any more, or brown dust in its own shade would be grey
float3 DustSkyIn() { return lerp(dot(_DustSky.rgb, float3(0.2126, 0.7152, 0.0722)), _DustSky.rgb, DUST_OF(0.25, 0.42)); }
// 1 = the front is here, 0 = it is still far. How thick the thickest storms are: they are darker
float DustNear() { return 1.0 - smoothstep(350.0, 1300.0, dot(_DustEye.xz, _DustFront.xy) - _DustFront.z); }
float DustDark() { return _DustLook.x > 0.12 ? lerp(1.0, DUST_OF(0.55, 0.85), saturate((_DustLook.x - 0.12) / 0.28)) : 1.0; }
float DustDense() { return saturate((_DustLook.x - 0.08) / 0.32); }
float3 DustVol(float3 p)
{
    float2 F = _DustFront.xy; float l = (dot(p.xz, float2(-F.y, F.x)) - _DustBox.x) * _DustBoxInv.x + 0.5; float2 line2 = _DustLine.SampleLevel(sky_linear_clamp_sampler, float2(l, 0.5), 0.0);
    float x = _DustFront.z - dot(p.xz, F) + line2.x, w = (x + DUST_AHEAD) * _DustBoxInv.z; p.y += _DustBoxInv.w; float2 v = _DustVol.SampleLevel(sky_linear_clamp_sampler, float3(l, p.y * _DustBoxInv.y, w), 0.0);
    return float3(v.x - max(0.0, -(x + DUST_AHEAD)) * 0.75 - max(0.0, p.y - _DustBox.w), v.y * min(_DustLook.x / DUST_BAKED, 1.5), x);
}
void DustRay(float2 at, out float3 eye, out float3 d, out float len) { float3 ray = at.x * _AirRight.xyz + at.y * _AirUp.xyz + _AirForward.xyz; len = length(ray); d = ray / len; eye = _DustEye.xyz - float3(0.0, _DustEye.w, 0.0); }
float DustMetres(float z, float len) { return z > 0.0 ? len / (_AirDepthParams.x * z + _AirDepthParams.y) : 45000.0; }
float DustHash(float2 p) { return frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715)))); }

// Where the wind near the camera has bent the sand to: round what stands in the way and into the whirls. here: thick where the air is fast, thin behind a stone
float2 DustBent(float2 p, float much, out float here)
{
    here = 1.0;
    [branch] if (_WindOrigin.w > 0.0)
    {
        float2 uv = (p - _WindOrigin.xy) / _WindOrigin.w, e = min(uv, 1.0 - uv); float in_ = smoothstep(0.02, 0.15, min(e.x, e.y));
        [branch] if (in_ > 0.0)
        {
            float mean = max(_DustWind.w, 1.0); float2 w = _WindTex.SampleLevel(sky_linear_clamp_sampler, uv, 0.0).rg;
            p -= clamp(0.6 * min(1.0, 16.0 / mean) * (w - _DustWind.xy * mean), -9.0, 9.0) * in_ * much; here = lerp(1.0, clamp(length(w) / mean, 0.15, 1.5), in_);
        }
    }
    return p;
}
// Ribbons of sand that race past the camera, low over the ground, at four distances; before all else, in the colour the dust there has
float3 DustRibbons(float3 x, float3 eye, float3 d, float most, float2 uv)
{
    static const float at[4] = { 20.0, 10.0, 4.8, 2.3 }; float strong = saturate(_DustLook.x / 0.10) * _DustHaze.w, run = _DustLook.y * _DustLook.z * 1.1;
    float4 air = _DustAir.SampleLevel(sky_linear_clamp_sampler, float3(uv, pow(60.0 / DUST_AIR, 1.0 / 3.0) - 0.5 / DUST_SLICES), 0.0); float3 own = air.rgb / max(1.0 - air.a, 0.03);      // as the dust 60 m on: there is always enough of it
    [unroll] for (int k = 0; k < 4; k++)
    {
        float r = at[k], before = saturate((most - r) / (0.4 * r)) * (1.0 - smoothstep(0.15, 0.50, -d.y));      // not at one's feet: there they would be rings, and the ground has its streamers
        [branch] if (before > 0.0)
        {
            float3 p = eye + d * r; float here; float2 b = DustBent(p.xz, 0.5, here), q = float2(dot(b, _DustWind.xy) - run, dot(b, float2(-_DustWind.y, _DustWind.x))); float h = p.y - eye.y + 1.7;
            float gap = DustNoise(float3(q.x / 44.0, 0.21 * k, q.y / 26.0)); h += 1.1 * (gap - 0.5);
            float n = DustNoise(float3(q.x / (15.0 + 1.6 * r), h / (2.6 + 0.24 * r), q.y / (9.0 + 0.8 * r)) + 0.37 * k), f = DustNoise(float3(q.x / (5.5 + 0.6 * r), h / (0.8 + 0.09 * r), q.y / (3.0 + 0.3 * r)) + 0.61 * k);
            float a = smoothstep(0.42, 0.84, 0.6 * n + 0.4 * f) * smoothstep(0.30, 0.62, gap) * (0.06 + 0.94 * exp(-max(h, 0.0) / 1.2)) * here * before * strong * lerp(0.75, 0.85, DustDense()) * exp(-0.5 * min(_DustLook.x, 0.11) * r);
            x = lerp(x, own * lerp(DUST_OF(0.62, 0.84), DUST_OF(lerp(1.55, 1.75, DustDense()), 1.42), f), saturate(a));
        }
    }
    return x;
}

// Sand that snakes over the ground in bands along the wind. The bend is soft, or the bands curl up; there are no mips, so the fine layer goes out before it flickers
float DustStreams(float2 p, float far)
{
    float run = _DustLook.y * _DustLook.z, here; p = DustBent(p, 1.0, here);
    float2 q = float2(dot(p, _DustWind.xy), dot(p, float2(-_DustWind.y, _DustWind.x)));
    q.y += 7.0 * (DustNoise(float3((q.x - 0.45 * run) / 170.0, q.y / 130.0, 0.2)) - 0.5);
    float gust = smoothstep(0.36, 0.64, DustNoise(float3((q.x - 0.8 * run) / 230.0, q.y / 150.0, 0.8)));
    float wide = DustNoise(float3((q.x - 0.6 * run) / 95.0, q.y / 15.0, 0.5)), fine = lerp(0.5, DustNoise(float3((q.x - 0.75 * run) / 38.0, q.y / 5.0, 0.1)), exp(-far / 45.0));
    float much = saturate(3.0 * _DustLook.x / DUST_BAKED - 0.3);      // a full storm: thick, and little ground between them
    return here * smoothstep(0.55 - 0.10 * gust - 0.12 * much, 0.74 - 0.06 * much, 0.58 * wide + 0.42 * fine) * lerp(0.25 + 0.75 * gust, 0.6 + 0.9 * gust, much);
}
// The land round the camera (Scripts/Sky/DustGround.cs): x m, y since when that is known. 128 x 128, wraps. At: xy its first cell, z 1 / cell, 0: none, w now
Texture2D<float2> _DustGroundMap; float4 _DustGroundAt;
// 1 on the ground .. 0 half a metre over it (more where it is steep: the cells are 2.7 m), 0 too where the land is not known. p: world, most: m from the camera
float DustOnGround(float3 p, float most)
{
    float2 q = p.xz * _DustGroundAt.z - 0.5, c = floor(q), f = q - c; int2 i = (int2)c, e = i - (int2)_DustGroundAt.xy;
    [branch] if (_DustGroundAt.z <= 0.0 || any(e < 0) || any(e > 126)) return 0.0;
    float2 a = _DustGroundMap.Load(int3(i & 127, 0)), b = _DustGroundMap.Load(int3((i + int2(1, 0)) & 127, 0)), g = _DustGroundMap.Load(int3((i + int2(0, 1)) & 127, 0)), h = _DustGroundMap.Load(int3((i + 1) & 127, 0));
    float4 y = float4(a.x, b.x, g.x, h.x), w = float4((1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y) * saturate((_DustGroundAt.w - float4(a.y, b.y, g.y, h.y)) / 1.5);
    float known = dot(w, 1.0), over = p.y - dot(w, y) / max(known, 1e-5), steep = 0.5 * _DustGroundAt.z * length(float2(y.y - y.x + y.w - y.z, y.z - y.x + y.w - y.y)), more = 0.35 * min(steep, 1.5) * known * known + 0.003 * most;
    return known * (1.0 - smoothstep(0.10 + more, 0.50 + more, over)) * smoothstep(-6.0, -3.0, over);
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
            // only on the ground, and the feet of what stands on it: not on leaves, stones and backs
            float a = DustOnGround(p + float3(0.0, _DustEye.w, 0.0), most) * smoothstep(1.5, 6.0, most) * (1.0 - smoothstep(80.0, 165.0, most));
            [branch] if (a > 0.004)
            {
                a = 1.0 - exp(-1.2 * a * _DustWind.z * DustStreams(p.xz, most) * clamp(0.35 / max(abs(d.y), 0.08), 0.7, 2.6));
                // it is the sand of the ground it runs over: its hue, a little brighter. Over what is not sand (grass, snow, grey rock) it keeps the dust's own
                float3 c = (_DustSun.rgb * 0.045 + DustSkyIn() * 0.16) * lerp(DUST_BODY, 0.7, 0.35) * lit, grey = float3(0.2126, 0.7152, 0.0722); float under = dot(x, grey);
                [branch] if (_DustSnow > 0.5) c *= max(1.0, 1.15 * under / max(dot(c, grey), 1e-5));      // snow over snow: a little lighter than what it runs over, or it is not seen
                else c = lerp(c, x * (max(dot(c, grey), 1.2 * under) / max(under, 1e-5)), 0.85 * saturate(4.0 * (x.r - x.g) / max(x.r, 1e-5)));
                x = lerp(x, c, lerp(0.8, 0.95, saturate(_DustLook.x / DUST_BAKED)) * a);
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
    float s = pow(saturate(most / len / DUST_AIR), 1.0 / 3.0) * DUST_SLICES; float4 air = lerp(float4(0.0, 0.0, 0.0, 1.0), _DustAir.SampleLevel(sky_linear_clamp_sampler, float3(uv, (s - 0.5) / DUST_SLICES), 0.0), saturate(s));
    float clear = smoothstep(0.04, 0.35, far.a * air.a);      // in thick dust the sun has no disc of its own colour: it would be a dark spot in its glow
    float disc = z <= 0.0 ? 1.0 - smoothstep(0.75, 1.10, length(d - SkySunSeen()) / SkySunSeenRadius()) : 0.0; float gone = 1.0 - far.a; if (z <= 0.0) x = lerp(x, dot(x, float3(0.2126, 0.7152, 0.0722)) * DUST_OF(float3(1.08, 1.0, 0.80), float3(0.97, 1.0, 1.05)), 0.75 * gone * (1.0 - disc)); x = lerp(x, min(x, 3.2), disc * saturate(3.0 * gone)); x = x * pow(max(far.a, 1e-5), lerp(DUST_KSEEN, DUST_KDISC, disc * clear)) + far.rgb * (1.0 - 0.85 * disc * clear * smoothstep(0.3, 0.8, gone) * saturate(1.0 - _DustLook.w * _DustLook.x / 0.002));
    x = x * pow(max(air.a, 1e-5), lerp(DUST_KSEEN, DUST_KDISC, disc * clear)) + air.rgb;
    [branch] if (_DustLook.w > 0.5 && _DustLook.x * _DustHaze.w > 0.004) x = DustRibbons(x, eye, d, most, uv);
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
