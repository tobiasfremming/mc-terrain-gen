// Dust devils: whirls that stand on the ground and wander with a sandstorm's wind (Scripts/Wind/WindStorm.cs, WIND.md "Storms"). WindField.cs sets both
// globals every frame; without a sandstorm, and without a WindField, everything here is 0.
//   _WindStorm      x how many devils (0..8), y storm 0..1 (any kind), z sandstorm 0..1, w 0; all at the viewer
//   _WindDevils     3 per devil:
//     [3i]          x, y foot (world x / z); z radius of the core, m: it turns fastest there; w speed there, m/s, + = counter-clockwise seen from above
//     [3i + 1]      x, y lean: m along world x / z per m of height; z height, m; w height of the ground under it, world y
//     [3i + 2]      x lift, m/s, at its strongest; y age 0..1; z a number of its own 0..1; w 0
//   Speed and lift hold the fade at both ends of a devil's life, so nothing pops.
// _WindTex already has the devils' sideways wind at WIND_DEVIL_LOW above the ground. For things in the air:
//   wind = WindSample(pos).xyz + WindDevilExtra(pos)
// WindDevilVelocity(pos) is a devil's whole wind by itself, WindDevilDust(pos) 0..1 how thick the dust it holds is there.
// Plain HLSL, no textures: any stage. A compute shader whose uniforms are set by hand: WindStorm.Now, WindStorm.Devils (C#).
#ifndef MC_WIND_DEVILS_INCLUDED
#define MC_WIND_DEVILS_INCLUDED

#define WIND_MAX_DEVILS 8
#define WIND_DEVIL_LOW 1.5     // m
#define WIND_DEVIL_REACH 6.0   // core radii: no wind of it past this

float4 _WindStorm;
float4 _WindDevils[3 * WIND_MAX_DEVILS];

// Offset from the devil's middle at height h over its foot, in core radii, and the core's radius there: it widens and bends over upwards.
float3 WindDevilAt(int i, float2 xz, float h)
{
    float4 a = _WindDevils[3 * i], b = _WindDevils[3 * i + 1];
    float up = saturate(h / max(b.z, 1.0)), r = max(a.z, 0.1) * (1.0 + 1.2 * up);
    return float3((xz - a.xy - b.xy * (h * (0.5 + 0.5 * up))) / r, r);
}

// m/s, y up. h: m above the ground under the devil.
float3 WindDevilOne(int i, float2 xz, float h)
{
    float4 a = _WindDevils[3 * i], b = _WindDevils[3 * i + 1], c = _WindDevils[3 * i + 2];
    float2 q = WindDevilAt(i, xz, h).xy; float q2 = dot(q, q);
    if (q2 >= WIND_DEVIL_REACH * WIND_DEVIL_REACH || a.w == 0.0) return 0.0;
    float edge = 1.0 - q2 / (WIND_DEVIL_REACH * WIND_DEVIL_REACH); edge *= edge;
    float top = 1.0 - smoothstep(0.7, 1.0, h / max(b.z, 1.0));
    float ring = 2.0 / (1.0 + q2) * edge * top;            // x q: 1 at the core's edge, 0 in the eye, dying off as 1 / q
    float pull = -0.35 * exp(-max(h, 0.0) / 3.0) + 0.06;   // air runs in along the ground, and a little outward above
    float2 flat = (float2(-q.y, q.x) * a.w + q * (pull * abs(a.w))) * ring;
    return float3(flat.x, c.x * exp(-0.6 * q2) * top * saturate(0.25 + h / 2.0), flat.y);
}

float3 WindDevilVelocity(float3 pos)
{
    float3 v = 0.0;
    int n = min((int)_WindStorm.x, WIND_MAX_DEVILS);
    for (int i = 0; i < n; i++) v += WindDevilOne(i, pos.xz, pos.y - _WindDevils[3 * i + 1].w);
    return v;
}

// The sideways part near the ground: what _WindTex holds.
float2 WindDevilFlat(float2 xz)
{
    float2 v = 0.0;
    int n = min((int)_WindStorm.x, WIND_MAX_DEVILS);
    for (int i = 0; i < n; i++) v += WindDevilOne(i, xz, WIND_DEVIL_LOW).xz;
    return v;
}

float3 WindDevilExtra(float3 pos)
{
    float2 low = WindDevilFlat(pos.xz);
    return WindDevilVelocity(pos) - float3(low.x, 0.0, low.y);
}

// A column: thickest in a ring at the core's edge, a wider skirt at its foot, thinning out at the top.
float WindDevilDust(float3 pos)
{
    float d = 0.0;
    int n = min((int)_WindStorm.x, WIND_MAX_DEVILS);
    for (int i = 0; i < n; i++)
    {
        float4 a = _WindDevils[3 * i], b = _WindDevils[3 * i + 1];
        float h = pos.y - b.w, r = length(WindDevilAt(i, pos.xz, h).xy);
        float wall = exp(-3.0 * (r - 0.9) * (r - 0.9)) + 0.35 * exp(-r * r), skirt = exp(-max(h, 0.0) / 1.5) * exp(-0.35 * r * r);
        d = max(d, saturate(abs(a.w) / 9.0) * saturate(wall * (1.0 - smoothstep(0.35, 1.0, h / max(b.z, 1.0))) + 0.7 * skirt) * step(-1.0, h));
    }
    return d;
}

#endif
