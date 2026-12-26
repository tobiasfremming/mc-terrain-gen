// Where the wind drops the sand of a storm (CSSand of SnowField.compute; Scripts/Snow/SandCover.cs, SNOW.md). Open ground keeps a film; what is swept off it lies where the air is slow: in the
// lee of stones, banks and trunks, in hollows, and wherever the averaged wind of the fluid is well under the free one. It goes towards that a little every time, so it turns with the wind.
#ifndef MC_SAND_DRIFT_INCLUDED
#define MC_SAND_DRIFT_INCLUDED

RWTexture2D<float> _SandOut;    // how high its surface stands over the ground (m), below 0 where the ground is too steep for it: so the surface goes on under a wall. A texel is 2 x 2 of the field's, and repeats with it
Texture2D<float> _SandSlow;     // the wind near the ground over that of its surroundings, averaged over half a minute; repeats
float4 _SandWay;            // xy the way the storm blows (1 long), z how deep it can get (m), w how much of the open ground is in streaks 0..1
float4 _SandGoes;           // x how much of what is missing comes now, y how much of what is too much goes, 0..1; z 1: _SandSlow counts, w 1 / its side (m)
float4 _SandMore;           // x how far a tongue reaches, times the height of what it lies behind; y how far the streaks have moved (m); z 1: only slump; w how much of the top is sand
float4 _Posts[48], _PostsHigh[48]; int _PostCount;      // trunks, and stones without a collider: xy world x / z, z radius, w height of the foot; x of the other how high it can lie behind it
#define SAND_REPOSE 0.65    // it stands no steeper: 33 degrees

float SandUp(int2 t, float2 off, float g) { return max(SnGroundOr(t + (int2)round(off / _SnowField.x), g) - g, 0.0); }

float SandWants(int2 t, float2 p, float g)
{
    static const int2 ring[8] = { int2(34, 0), int2(-34, 0), int2(0, 34), int2(0, -34), int2(24, 24), int2(-24, -24), int2(-24, 24), int2(24, -24) };
    float2 way = _SandWay.xy, side = float2(-way.y, way.x); float lee = 0.0, arm = 0.0, swept = 0.0, hollow = 0.0, falls = 1.0 / _SandMore.x; int i;
    // in the lee of what stands up the wind: under a line that falls from its top. The lines beside it have to meet it too, the further off the wider: so a tongue narrows to a point.
    // Where only one of them does, the place lies beside the tongue: a thin arm, round both sides of a stone
    [loop] for (i = 0; i < 24; i++)
    {
        float s = 0.12 * pow(1.185, i), o = 0.06 + 0.06 * s, all = 0.0, least = 1e3; float2 back = -way * s; float2 ends = 0.0;
        [loop] for (int k = -2; k <= 2; k++) { float h = SandUp(t, back + side * (o * k), g); all += 0.2 * h; least = min(least, h); if (k == -2) ends.x = h; if (k == 2) ends.y = h; }
        lee = max(lee, 0.35 * least + 0.65 * all - falls * s); arm = max(arm, max(ends.x, ends.y) - 1.6 * falls * s);
    }
    [loop] for (i = 0; i < 4; i++) { float s = 0.14 * exp2(0.8 * i); swept = max(swept, smoothstep(0.4, 1.3, SandUp(t, way * s, g) / s) * (1.0 - 0.7 * smoothstep(0.35, 0.8, s))); }
    // a hollow or a gully: it rises on both sides. One stone nearby is none
    [loop] for (i = 0; i < 8; i += 2) hollow += clamp(min(SnGroundOr(t + ring[i], g), SnGroundOr(t + ring[i + 1], g)) - g, -0.5, 0.5) / 4.0;
    float hollows = 0.6 * max(hollow - 0.02, 0.0); hollow = 0.0;
    // and dips some metres wide: as far as the ground is known outside the window
    [loop] for (i = 0; i < 8; i += 2) hollow += clamp(min(SnGroundOr(t + ring[i] * 9 / 4, g), SnGroundOr(t + ring[i + 1] * 9 / 4, g)) - g, -0.8, 0.8) / 4.0;
    hollows = max(hollows, 1.1 * max(hollow - 0.05, 0.0));
    float foot = 0.0;
    [loop] for (i = 0; i < _PostCount; i++)
    {
        float4 o = _Posts[i]; float2 q = p - o.xy; float r = o.z, high = _PostsHigh[i].x, far = high * _SandMore.x + r, away = dot(q, q), rise = g - o.w;
        [branch] if (away < (far + 0.5) * (far + 0.5) && rise > -2.5 && rise < 2.5)
        {
            // a tongue: as wide as the thing at its foot, to a point; under a line that falls from the top. And a thin band where the wind meets it
            // its outline wanders, a hand here and half a metre there, and it runs out low and wide
            float bay = (SnNoise(p * 0.55, 0, 57) - 0.5) * 1.1 + (SnNoise(p * 1.9, 0, 58) - 0.5) * 0.45;
            float along = dot(q, way), across = abs(dot(q, side)) + bay * min(0.8 * r, 0.7), x = saturate(along / far), wide = (r + 0.06) * sqrt(1.0 - x) + 0.02; away = sqrt(away);
            float stands = smoothstep(-2.5, -1.2, rise), below = max(high * (1.0 - x) - 0.7 * max(rise, 0.0), 0.0);
            lee = max(lee, stands * below * pow(smoothstep(1.55 * wide + 0.35 * min(r, 1.0), 0.25 * wide, across), 1.25) * smoothstep(-0.7 * r, 0.5 * r, along));
            arm = max(arm, stands * 0.8 * high * saturate(1.0 - along / (0.6 * far)) * smoothstep(-0.5 * r, 0.8 * r, along) * saturate(1.0 - abs(across - 1.4 * r - 0.08 * along) / (0.6 * r + 0.06)));
            foot = max(foot, stands * 0.24 * high * smoothstep(0.35, -0.35, along / max(away, 1e-3)) * saturate(1.0 - (away - r) / (0.8 * high + 0.25)));
        }
    }
    lee = max(lee, foot);
    float open = 1.0;
    [branch] if (_SandGoes.z > 0.0)
    {
        float2 q = p * _SandGoes.w * 128.0 - 0.5, f = frac(q); int2 a = (int2)floor(q), b = (a + 1) & 127; a &= 127;
        float slow = lerp(lerp(_SandSlow.Load(int3(a, 0)), _SandSlow.Load(int3(b.x, a.y, 0)), f.x), lerp(_SandSlow.Load(int3(a.x, b.y, 0)), _SandSlow.Load(int3(b, 0)), f.x), f.y);
        lee += 0.30 * smoothstep(0.80, 0.30, slow); open = smoothstep(1.4, 1.05, slow);
    }
    lee = max(lee, 0.16 * min(arm, 0.8)) + hollows;
    float most = _SandWay.z, want = lee * (0.8 + 0.4 * SnNoise(p * 0.9, 0, 51)); want = want * most / sqrt(want * want + most * most + 1e-6);
    want *= want / (want + 0.13);       // it thins out over half a metre, no edge anywhere
    // thin streaks on open ground, that wander and come and go
    float2 l = float2(dot(p, way) - _SandMore.y, dot(p, side)); l.y += 0.9 * SnNoise(l * 0.23, 0, 52) + 0.25 * SnNoise(l * 0.8, 0, 55);
    float streak = 0.7 * SnNoise(l * float2(0.30, 2.1), 0, 53) + 0.3 * SnNoise(l * float2(0.9, 6.0), 0, 54), part = SnNoise(float2(l.x + 2.0 * _SandMore.y, l.y) * 0.17, 0, 56);
    want += 0.010 * _SandWay.w * smoothstep(0.52, 0.85, streak) * smoothstep(0.30, 0.75, part);
    return want * open * (1.0 - swept);
}

[numthreads(8, 8, 1)]
void CSSand(uint3 id : SV_DispatchThreadID)
{
    int last = (int)_SnowField.y / 2 - 1; if (any((int2)id.xy * 2 >= _Rect.zw)) return;
    int2 t = _Rect.xy + 2 * (int2)id.xy + 1, c = (t >> 1) & last; float g = SnGroundOr(t, -1e6), was = _SandOut[c]; if (g < -1e5) { _SandOut[c] = 0.0; return; }
    if (was < 0.0) was *= 0.8;      // from under a wall it comes up again when that has gone, also without wind
    [branch] if (_SandMore.z < 0.5) { float want = SandWants(t, t * _SnowField.x, g); if (was >= 0.0 || _SandGoes.x > 0.99) was += (want - was) * (want > was ? _SandGoes.x : _SandGoes.y); else if (_SandGoes.x > 0.0) was = max(was, min(was + _SandGoes.x * (want - was), _SandGoes.x * want)); }
    // what stands too steep slumps. Beside level ground it rests on that; only where the ground itself falls off too steeply does its surface go on underneath
    [loop] for (int j = -1; j <= 1; j++) [loop] for (int i = -1; i <= 1; i++) if (i != 0 || j != 0)
    {
        float down = SnGroundOr(t + 2 * int2(i, j), g) - g, there = _SandOut[((t >> 1) + int2(i, j)) & last], may = SAND_REPOSE * 2.0 * _SnowField.x * length(float2(i, j));
        was = min(was, down + (down < -may ? there : max(there, 0.0)) + may);
    }
    _SandOut[c] = max(was, -3.0);
}

// How slow the air is near the ground, a value every 56 cm of the window, averaged: a gust or a swirl on its way must not leave a mark
Texture2D<float4> _WindTex; float4 _WindOrigin;     // WindCommon.hlsl: xy its corner, w its side (m)
RWTexture2D<float> _SlowOut;
float4 _SlowAt, _SlowHow;       // the window's corner now xy and the last time zw (m); x how much of the new value, z the window's side (m)
[numthreads(8, 8, 1)]
void CSSlow(uint3 id : SV_DispatchThreadID)
{
    float cell = _SlowHow.z / 128.0; int2 first = (int2)round(_SlowAt.xy / cell); float2 p = (first + ((int2)id.xy - first & 127) + 0.5) * cell, q = (p - _WindOrigin.xy) / _WindOrigin.w, u = p - _SlowAt.zw;
    float now = 1.0;
    [branch] if (all(q > 0.02) && all(q < 0.98))
    {
        // against the mean of what is round it, 14 and 28 m away: a storm raises the whole texture, and a fixed speed would call everything fast
        float mean = 0.0; [loop] for (int i = 0; i < 16; i++) { float a = 0.3927 * i; mean += length(_WindTex.SampleLevel(sampler_LinearClamp, clamp(q + float2(cos(a), sin(a)) * ((i & 1 ? 28.0 : 14.0) / _WindOrigin.w), 0.01, 0.99), 0).xy) / 16.0; }
        if (mean > 1.0) now = min(length(_WindTex.SampleLevel(sampler_LinearClamp, q, 0).xy) / mean, 2.0);
    }
    _SlowOut[id.xy] = lerp(all(u >= 0.0) && all(u < _SlowHow.z) ? _SlowOut[id.xy] : 1.0, now, _SlowHow.x);
}

Texture2D<float> _SandLies;     // the same, to be read
// How much of it lies on the ground g at p: its surface, through a curve without a kink, cut by the ground
float SandLies(float2 p, float g)
{
    int last = (int)_SnowField.y / 2 - 1; float2 q = p / (2.0 * _SnowField.x) - 0.5, c = floor(q + 0.5), f = q - c, s = 0.0; float most = 0.0;
    float2 w[3] = { 0.5 * (0.5 - f) * (0.5 - f), 0.75 - f * f, 0.5 * (0.5 + f) * (0.5 + f) };
    [unroll] for (int j = 0; j < 3; j++) [unroll] for (int i = 0; i < 3; i++)
    {
        int2 a = (int2)c + int2(i - 1, j - 1); float h = _SandLies.Load(int3(a & last, 0));
        s += w[i].x * w[j].y * float2(h == 0.0 ? 0.0 : h + SnGroundOr(2 * a + 1, g) - g, 0.0); most = max(most, h);
    }
    return max(s.x, 0.0) * saturate(100.0 * most);
}
#endif
