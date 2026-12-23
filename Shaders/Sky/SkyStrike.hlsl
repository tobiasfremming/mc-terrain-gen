// A strike close to the camera (Scripts/Sky/SkyStrike.cs): one draw of quads, in this order: puff, halo, glow of the channel, channel and branches, sparks; and the
// light on the land. Metres; brightness as the scene has it (0.3 is about white in the picture), so nothing here grows with the eye's exposure at night.
// Only the channel itself is over white: STRIKE_HALO, STRIKE_GLOW and STRIKE_LIGHT are the caps.
#ifndef MC_SKY_STRIKE_INCLUDED
#define MC_SKY_STRIKE_INCLUDED
#define STRIKE_MAIN 128
#define STRIKE_BRANCHES 14
#define STRIKE_TWIGS 16
#define STRIKE_PUFFS 14
#define STRIKE_GLOWS 32
#define STRIKE_LINES 352        // 128 + 14 * 16
#define STRIKE_CORE 5.0
#define STRIKE_GLOW 0.05
#define STRIKE_HALO 0.11
#define STRIKE_LIGHT 0.5        // light at the foot, as much as a bright noon
#define STRIKE_REACH 55.0
float4 _StrikeAt;       // xyz foot, w s since the light came, below 0 while the leader comes down
float4 _StrikeNow;      // x flash, y channel, z how far the leader is, w how red the channel has gone
float4 _StrikeLook;     // x dice, y ground: 0 soil, 1 sand, 2 snow, z rain, w how much is seen through the fog
float4 _StrikeWind;     // m/s
float4 _StrikeMore;     // x which stroke this is, y s since it began, z what is left of the branches
float4 _StrikePath[367];
float _StrikeFirst, _StrikePart;

struct StrikeV { float3 at; float2 q; float4 a; float3 color; int kind; };      // kind: 0 none, 1 puff, 2 halo, 3 line, 4 spark; a: by kind

float StrikeRand(float n) { return frac(sin(n * 12.9898 + _StrikeLook.x * 0.3137) * 43758.5453); }
float StrikeNoise(float2 p)
{
    float2 i = floor(p), f = p - i; f = f * f * (3.0 - 2.0 * f);
    float4 h = frac(sin(float4(dot(i, float2(127.1, 311.7)), dot(i + float2(1, 0), float2(127.1, 311.7)), dot(i + float2(0, 1), float2(127.1, 311.7)), dot(i + 1.0, float2(127.1, 311.7)))) * 43758.5453);
    return lerp(lerp(h.x, h.y, f.x), lerp(h.z, h.w, f.x), f.y);
}
float3 StrikeHot(float warm) { return lerp(float3(0.80, 0.90, 1.15), float3(1.10, 0.55, 0.22), warm); }

// Light that comes to a place with this normal, before its albedo
float3 StrikeLight(float3 p, float3 n)
{
    float3 to = _StrikeAt.xyz + float3(0.0, 2.5, 0.0) - p; float r2 = dot(to, to), r = sqrt(r2), end = saturate(1.0 - r2 * r2 / (STRIKE_REACH * STRIKE_REACH * STRIKE_REACH * STRIKE_REACH));
    return StrikeHot(0.0) * (STRIKE_LIGHT * min(1.0, _StrikeNow.x) * end * end / (1.0 + r2 / 100.0) * (0.3 + 0.7 * saturate(dot(n, to) / max(r, 0.01))));
}

// Where a point of the channel is now, from the foot: every later stroke goes its own way over the last metres; the wind carries what glows
float3 StrikeMoved(float3 p)
{
    float up = p.y / 2.0, k = _StrikeMore.x;
    if (k > 0.5) p.xz += (float2(StrikeNoise(float2(p.y * 0.55 + 31.0 * k, k)), StrikeNoise(float2(p.y * 0.55 + 77.0 * k, k + 5.0))) - 0.5) * (2.2 * up * exp(1.0 - up));
    return p + float3(_StrikeWind.x, 0.0, _StrikeWind.z) * (0.4 * max(0.0, _StrikeAt.w) * p.y / (p.y + 5.0));
}
// Light along the channel, w: 0 at the cloud, 1 at the foot
float StrikeLife(float w)
{
    if (_StrikeAt.w < 0.0) return 0.3 + 2.2 * exp(-22.0 * max(0.0, _StrikeNow.z - w));        // the leader is brightest at its tips
    float t = _StrikeMore.y, v = StrikeNoise(float2(w * 26.0 - t * 22.0, 3.0 + 9.0 * _StrikeMore.x)), bead = StrikeNoise(float2(w * 90.0, _StrikeLook.x)), patch = StrikeNoise(float2(w * 11.0, _StrikeLook.x + 4.0));
    float risen = _StrikeMore.x > 0.5 ? 1.0 : smoothstep(0.0, 0.12, t / 0.024 * 1.12 - (1.0 - w));       // the first stroke runs up from the ground
    return lerp(0.12, 1.0, risen) * (0.65 + 0.7 * v) * lerp(1.0, saturate(2.2 * bead - 0.3) * saturate(1.7 * patch + 0.15), _StrikeNow.w);
}

float3 StrikeAcross(float3 along, float3 view) { float3 s = cross(along, view); float l = length(s); return l > 1e-5 ? s / l : float3(1.0, 0.0, 0.0); }

// eye, right, up: the camera. pixel: angle of one (rad). It leaves o as it is, kind 0, where there is nothing; that must hold for all corners of a quad or for none.
void StrikeCorner(inout StrikeV o, uint id, uint n, float3 eye, float3 right, float3 up, float pixel)
{
    uint c = id < 3u ? id : (id == 3u ? 2u : (id == 4u ? 1u : 3u)); float2 q = float2((c & 1u) ? 1.0 : -1.0, (c & 2u) ? 1.0 : -1.0); o.q = q;
    float3 foot = _StrikeAt.xyz; float age = _StrikeAt.w; int k = (int)n;
    [branch] if (k < STRIKE_PUFFS)
    {
        float a = StrikeRand(k + 1.0), b = StrikeRand(k + 31.0), life = lerp(1.6, 4.4, StrikeRand(k + 61.0)), t = age / life, out1 = 1.0 - exp(-4.0 * age);
        if (t <= 0.0 || t >= 1.0) return;
        float ground = _StrikeLook.y, flat = ground > 0.5 ? 1.0 : 0.9;
        float3 dir = float3(cos(6.2832 * a), 0.0, sin(6.2832 * a));
        float size = lerp(0.35, 0.8, b) * (0.5 + 3.0 * sqrt(t));
        float3 p = foot + dir * (1.7 * flat * b * out1) + float3(0.0, 0.25 * size + (ground > 0.5 ? 2.0 : 2.1) * StrikeRand(k + 91.0) * out1 + (ground > 0.5 ? 0.1 : 0.45) * age, 0.0) + _StrikeWind.xyz * (0.35 * age * out1);
        float turn = 6.2832 * StrikeRand(k + 121.0) + 0.3 * age; float2 s = float2(q.x * cos(turn) - q.y * sin(turn), q.x * sin(turn) + q.y * cos(turn)) * size;
        o.at = p + right * s.x + up * s.y; o.kind = 1; o.a = float4(StrikeRand(k + 151.0) * 40.0, t, size, (ground > 0.5 ? 0.85 : 0.55) * _StrikeLook.w * smoothstep(0.0, 0.05, t) * (1.0 - t) * (1.0 - t));
        o.color = ground > 1.5 ? float3(0.80, 0.83, 0.88) : ground > 0.5 ? float3(0.50, 0.40, 0.28) : lerp(float3(0.34, 0.31, 0.28), 0.62, saturate(2.0 * b));
        return;
    }
    k -= STRIKE_PUFFS;
    [branch] if (k == 0)
    {
        float size = lerp(5.0, 9.0, _StrikeLook.z);
        o.at = foot + float3(0.0, 0.8, 0.0) + (right * q.x + up * q.y) * size; o.kind = 2; o.a.z = size;
        o.color = StrikeHot(0.6 * _StrikeNow.w) * (STRIKE_HALO * lerp(0.6, 1.0, _StrikeLook.z) * min(1.0, _StrikeNow.x + 0.25 * _StrikeNow.y)); return;
    }
    k -= 1;
    [branch] if (k < STRIKE_GLOWS + STRIKE_LINES)
    {
        if (_StrikeNow.y < 0.0015) return;
        bool glow = k < STRIKE_GLOWS; int i, first, last, step = glow ? 4 : 1; float thin = 1.0, dim = 1.0;
        if (glow) { i = k * 4; first = 0; last = STRIKE_MAIN; }
        else
        {
            k -= STRIKE_GLOWS;
            if (k < STRIKE_MAIN) { i = k; first = 0; last = STRIKE_MAIN; }
            else { k -= STRIKE_MAIN; int b = (int)((uint)k / STRIKE_TWIGS); first = STRIKE_MAIN + 1 + b * (STRIKE_TWIGS + 1); last = first + STRIKE_TWIGS; i = first + k - b * STRIKE_TWIGS; }
        }
        bool main = first == 0;
        i += q.y > 0.0 ? step : 0;
        float4 at = _StrikePath[i]; if (_StrikePath[i - (q.y > 0.0 ? step : 0)].w >= _StrikeNow.z && _StrikeNow.z < 1.0) return;
        float3 p = StrikeMoved(at.xyz), along = StrikeMoved(_StrikePath[min(i + step, last)].xyz) - StrikeMoved(_StrikePath[max(i - step, first)].xyz), view = foot + p - eye; float far = length(view), px = far * pixel;
        if (!main && _StrikeMore.z < 0.007) return;
        if (!main) { float t = (i - first) / (float)STRIKE_TWIGS; thin = lerp(0.55, 0.15, t); dim = lerp(0.6, 0.2, t) * _StrikeMore.z; }
        float r = 0.045 * thin * lerp(1.0, 0.6, _StrikeNow.w), seen = max(r, 0.65 * px), wide = glow ? max(1.3, 5.0 * px) : max(5.0 * seen, 2.5 * px);
        // under the cloud it comes out of a haze
        dim *= saturate(4.0 * (1.0 - at.y / _StrikePath[0].y)) * exp(-far / 2500.0) * StrikeLife(at.w);
        if (glow && _StrikeAt.w < 0.0) dim *= saturate(12.0 * (_StrikeNow.z - at.w));
        o.at = foot + p + StrikeAcross(along, view) * (q.x * wide); o.kind = 3; o.a = float4(wide, seen, glow ? 1.0 : 0.0, 0.0);
        o.color = StrikeHot(_StrikeNow.w) * (min(1.2, _StrikeNow.y) * dim * (glow ? STRIKE_GLOW * lerp(0.7, 1.6, _StrikeLook.z) : STRIKE_CORE * pow(saturate(r / seen), 0.7)));
        return;
    }
    k -= STRIKE_GLOWS + STRIKE_LINES;
    float life = lerp(0.3, 1.1, StrikeRand(k + 301.0)), t = age / life;
    if (t <= 0.0 || t >= 1.0) return;
    float turn = 6.2832 * StrikeRand(k + 361.0), rise = lerp(0.15, 1.0, StrikeRand(k + 421.0)), fast = lerp(3.0, 13.0, StrikeRand(k + 481.0) * StrikeRand(k + 541.0));
    float3 v = float3(cos(turn) * sqrt(1.0 - rise * rise * 0.9), rise, sin(turn) * sqrt(1.0 - rise * rise * 0.9)) * fast;
    float t0 = max(0.0, age - 0.022); float3 p0 = v * (1.0 - exp(-1.5 * t0)) / 1.5 - float3(0.0, 4.9 * t0 * t0, 0.0), p1 = v * (1.0 - exp(-1.5 * age)) / 1.5 - float3(0.0, 4.9 * age * age, 0.0);
    if (p1.y < -0.3) return;
    float3 view = foot + p1 - eye; float px = length(view) * pixel, wide = max(0.007, 0.7 * px);
    o.at = foot + (q.y > 0.0 ? p1 : p0) + StrikeAcross(p1 - p0 + 1e-4, view) * (q.x * wide); o.kind = 4;
    o.color = lerp(float3(1.6, 1.15, 0.7), float3(1.2, 0.35, 0.08), saturate(1.5 * t)) * (1.4 * _StrikeLook.w * (1.0 - t) * (1.0 - t) * sqrt(0.007 / wide));
}
StrikeV StrikeVertex(uint id, uint n, float3 eye, float3 right, float3 up, float pixel)
{
    StrikeV o = (StrikeV)0; o.at = eye;
    StrikeCorner(o, id, n, eye, right, up, pixel); return o;
}

// Premultiplied. behind: m from this place to what is solid behind it. around: the light on the land there
float4 StrikePixel(StrikeV i, float behind, float3 around)
{
    float2 q = i.q; float4 c = 0.0;
    if (i.kind == 1)
    {
        float r = length(q), n = 0.6 * StrikeNoise(q * 2.2 + i.a.x) + 0.4 * StrikeNoise(q * 5.1 + i.a.x + 9.0);
        float a = i.a.w * saturate((1.0 - r) * 1.7 - (0.9 + 1.6 * i.a.y) * n + 0.25 - 0.15 * i.a.y) * saturate(1.0 - r) * 2.0 * saturate(behind / (0.5 * i.a.z));
        a = saturate(a); c = float4(i.color * around * a, a);
    }
    else if (i.kind == 2) { float r2 = dot(q, q), e = saturate(1.0 - r2); c.rgb = i.color * (e * e / (1.0 + 30.0 * r2) * saturate(behind / 2.0 + 0.3)); }
    else if (i.kind == 3)
    {
        float x = abs(q.x) * i.a.x, e = saturate(1.0 - q.x * q.x);
        c.rgb = i.color * (i.a.z > 0.5 ? e * e * e : exp(-x * x / (i.a.y * i.a.y)) + 0.035 * e * e);
    }
    else c.rgb = i.color * (1.0 - q.x * q.x);
    return c;
}
#endif
