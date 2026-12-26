// The map of still water: one description of where all water lies and how it runs, read by the water, its foam and the ground under it alike.
// Because everything is worked out from the place (x, z) alone, a pool, a stream and the sea have no edges between them. Written by GemsWater.cs.
#ifndef MC_GEMS_STILL_INCLUDED
#define MC_GEMS_STILL_INCLUDED

Texture2D _GemsLevels;       // R height of the water, G height of the water on the upper storey (above a fall), far below the ground = none
Texture2D _GemsFlow;         // RG the current (world x, z; m/s), B white water 0..1, A how far the ground has been dug down (m)
SamplerState gems_linear_clamp_sampler;
float4 _GemsGroundRect;      // xy the lowest corner of these maps and of the ground texture (world x, z), z 1 / their size in metres
float4 _GemsLip;             // xy where the upper storey ends, zw the unit vector back up from there

Texture2D _GemsStir;         // R how far bodies in the water have raised it (m), G how fast that rises (m/s), B the foam they beat up 0..1; a square round the camera
float4 _GemsStirRect;        // xy its lowest corner, z 1 / its size, w one texel (uv)

// What bodies have stirred up: height (m), and slopes along x and z.
float3 GemsStirred(float2 p)
{
    float2 uv = (p - _GemsStirRect.xy) * _GemsStirRect.z, rim = abs(uv - 0.5); float e = _GemsStirRect.w, keep = smoothstep(0.49, 0.40, max(rim.x, rim.y));
    if (keep <= 0.0 || e <= 0.0) return 0.0;
    #define GEMS_STIR(o) _GemsStir.SampleLevel(gems_linear_clamp_sampler, uv + (o), 0).r
    float l = GEMS_STIR(float2(-e, 0)), r = GEMS_STIR(float2(e, 0)), d = GEMS_STIR(float2(0, -e)), u = GEMS_STIR(float2(0, e));
    return float3(GEMS_STIR(0.0), float2(r - l, u - d) * (0.5 * _GemsStirRect.z / e)) * keep;
}
float GemsChurned(float2 p)
{
    float2 uv = (p - _GemsStirRect.xy) * _GemsStirRect.z, rim = abs(uv - 0.5); if (_GemsStirRect.w <= 0.0) return 0.0;
    return _GemsStir.SampleLevel(gems_linear_clamp_sampler, uv, 0).b * smoothstep(0.49, 0.40, max(rim.x, rim.y));
}
float2 GemsUv(float2 p) { return (p - _GemsGroundRect.xy) * _GemsGroundRect.z; }
float2 GemsLevels(float2 p) { return _GemsLevels.SampleLevel(gems_linear_clamp_sampler, GemsUv(p), 0).rg; }
// Where two waters lie over each other, a canal over a cave, the maps above have the lower one: these are the upper one's.
Texture2D _GemsAboveLevels, _GemsAboveGround, _GemsAboveOwn, _GemsAboveFlow; float4 _GemsAbove;   // xy their lowest corner, z 1 / their size (m), w 0 = there is none
// Does ground at p (a point on it, not only x and z) lie under the upper one, or beside it at its height? Then its level and its current.
bool GemsUnderAbove(float3 p, out float level, out float2 flow, out float share)   // share: 0..1, how much of the ground round here does, to fade by
{
    share = 0.0; level = 0.0; flow = 0.0; bool is_ = false; float2 uv = (p.xz - _GemsAbove.xy) * _GemsAbove.z, off = abs(uv - 0.5);
    [branch] if (_GemsAbove.w > 0.5 && max(off.x, off.y) < 0.49)
    {
        // Only from cells that have water, or would with a hand more: round them the maps go on with heights that mean nothing
        float2 cell = uv * 256.0 - 0.5, part = frac(cell); int2 c = int2(floor(cell)); float high = -1e3;
        [unroll] for (int k = 0; k < 4; k++) { int3 at = int3(c + int2(k & 1, k >> 1), 0); float l = _GemsAboveLevels.Load(at).r, bed = _GemsAboveGround.Load(at).r; if (l > bed - 0.3 && p.y > bed - 0.6) { high = max(high, l); share += (k & 1 ? part.x : 1.0 - part.x) * (k >> 1 ? part.y : 1.0 - part.y); } }
        is_ = high > p.y - 0.5;   // beside its own cells too: there the big map's level already sags towards the cave
        level = min(_GemsAboveLevels.SampleLevel(gems_linear_clamp_sampler, uv, 0).r, high); flow = _GemsAboveFlow.SampleLevel(gems_linear_clamp_sampler, uv, 0).rg;
    }
    if (!is_) share = 0.0; return is_;
}
bool GemsUnderAbove(float3 p, out float level, out float2 flow) { float share; return GemsUnderAbove(p, level, flow, share); }
// The height of the uppermost water at p over that ground.
bool GemsUpper(float2 p, float2 levels, float ground) { return dot(p - _GemsLip.xy, _GemsLip.zw) > 0.0 && levels.y > ground && levels.y > levels.x; }
float GemsTop(float2 p, float2 levels, float ground) { return GemsUpper(p, levels, ground) ? levels.y : levels.x; }
float4 GemsFlow(float2 p) { return _GemsFlow.SampleLevel(gems_linear_clamp_sampler, GemsUv(p), 0); }
// How deep the water counts for the waves: a dug hole is no open sea, the waves stay as they were before it.
float GemsWaveDepth(float2 p, float level, float ground) { return level - ground - GemsFlow(p).w; }
// 1 = the open sea with its waves and wind, 0 = inland water; streams change from one into the other as they come down to the sea.
// Water well below the sea's level is inland water too: a lake in a hollow, a cave.
float _GemsSea;   // height of the sea (m, world)
float GemsOpen(float level) { float over = level - _GemsSea; return smoothstep(0.45, 0.0, over) * smoothstep(-2.0, -1.0, over); }

// The real wind round the camera (Scripts/Wind/WindField.cs), gusts, swirls and shock waves and all: xy m/s, z how much it counts, 0 = nobody knows: no WindField
// here, past the edge of its map, or water that the wind does not reach.
#ifndef MC_WIND_COMMON_INCLUDED
Texture2D _WindTex; float4 _WindOrigin, _WindGlobal;
#endif
float _GemsWindy;   // how much the wind does to the small waves
float3 GemsWindAt(float2 p)
{
    float2 uv = (p - _WindOrigin.xy) / max(_WindOrigin.w, 1e-3), rim = abs(uv - 0.5); float known = smoothstep(0.495, 0.42, max(rim.x, rim.y)) * step(1e-3, _WindOrigin.w) * saturate(_GemsWindy);
    float3 wind = 0.0;
    [branch] if (known > 0.0) wind = float3(_WindTex.SampleLevel(gems_linear_clamp_sampler, uv, 0).rg, known);
    return wind;
}

// Patterns that ride a current: two takes, each carried along for GEMS_CARRY seconds and then set back while the other one shows.
#define GEMS_CARRY 2.0
void GemsCarry(float2 p, float2 flow, float seconds, out float2 a, out float2 b, out float mixing)
{
    float t = seconds / GEMS_CARRY + GemsNoise(p * 0.13), f0 = frac(t), f1 = frac(t + 0.5);
    a = p - flow * GEMS_CARRY * (f0 - 0.5); b = p - flow * GEMS_CARRY * (f1 - 0.5) + float2(3.7, 1.9);
    mixing = abs(1.0 - 2.0 * f0);
}

#endif
